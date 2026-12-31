using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace Pulse {
    internal static class NoticeStyle {
        public static string Tint(Notice n) {
            return n.Kind=="已完成"?"Mint":n.Kind=="等待确认" || n.Kind=="快要压缩" || n.Kind=="需要答复"?"Amber":"Rose";
        }
        public static string Suffix(string id) {return id==null?"额度预测":id.Substring(Math.Max(0,id.Length-8));}
    }
    internal sealed partial class Widget {
        readonly NoticeHub alerts=new NoticeHub(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Notice lastBanner;
        bool ambiguous;
        void Mute() {
            alerts.Settings(!alerts.Muted,alerts.BackgroundOnly);
            Save(); UpdateDisplays(Clock.Now);
        }
        void RenderBell() {
            var b=Win.Btn("NoticeLink");
            var top=alerts.Highlight;
            b.Foreground=Ui.Color(top==null?(alerts.Muted?"Muted":"Quiet"):NoticeStyle.Tint(top));
            b.ToolTip="通知中心  ·  "+(alerts.Muted?"静音":alerts.BackgroundOnly?"只提醒后台":"全部主会话")+
                (top==null?"":"\n"+top.Kind+"    "+alerts.Unread+" 条未读");
            b.Content=alerts.Muted?"\uE7ED":"\uEA8F";
            b.Background=top==null?Brushes.Transparent:Ui.Hex("#294056");
        }
        void TestNotice() {
            lastBanner=null;
            if (alerts.Muted) {alerts.Delivery="静音中，未发送测试横幅";alerts.Revision++;return;}
            Banner("Codex Pulse  ·  测试通知","这是一条本机测试通知。单击返回通知中心。",false);
        }
        void Banner(string title,string body,bool important) {
            if (tray==null || quitting) return;
            try {
                tray.ShowBalloonTip(7000,title,body,important?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
                alerts.Delivery=DateTime.Now.ToString("HH:mm:ss",Ui.En)+" 已提交 Windows，系统勿扰或通知设置可能隐藏横幅";
            } catch (Exception) {
                alerts.Delivery="Windows 横幅不可用，请直接在此查看会话提醒";
            }
            alerts.Revision++;
        }
        void SendDueNotices() {
            if (alerts.Unread==0 || quitting || tray==null) return;
            var batch=alerts.Take(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),desktop,DesktopLink.InFront());
            if (batch==null) return;
            // NotifyIcon has no activation ID. Route ambiguous clicks to the
            // inbox rather than opening a different thread from an older toast.
            ambiguous=lastBanner!=null && !lastBanner.Read && (batch[0].ThreadId!=lastBanner.ThreadId ||
                batch[0].Anomaly || lastBanner.Anomaly);
            lastBanner=batch.Count==1?batch[0]:null;
            if (lastBanner!=null) {
                Banner("Codex Pulse  ·  "+lastBanner.Kind,
                    (lastBanner.Anomaly?"":(lastBanner.Budget?lastBanner.Title:"会话 "+NoticeStyle.Suffix(lastBanner.ThreadId))+"  ·  ")+lastBanner.Message+
                    (ambiguous?"\n单击查看通知中心":lastBanner.Anomaly?"\n单击回看消耗归因":lastBanner.Budget?"\n单击查看额度预测":"\n单击打开会话"),lastBanner.Important);
            } else {
                Banner("Codex Pulse  ·  "+batch.Count+" 条新通知",
                    String.Join("    ",batch.GroupBy(x=>x.Kind).Select(g=>g.Key+" "+g.Count()))+
                    "\n单击查看通知中心",batch.Any(x=>x.Important));
            }
        }
        void ActivateNotice() {
            if (quitting) return;
            var item=lastBanner;lastBanner=null;
            if (!ambiguous && item!=null && item.Anomaly && !item.Read) {
                alerts.Acknowledge(item);UpdateDisplays(Clock.Now);
                ShowInspector("Attribution",null);
                inspector.ShowAttribution(item.AtMs,item.ProjectId);return;
            }
            if (!ambiguous && item!=null && item.Budget && !item.Read) {
                alerts.Acknowledge(item);UpdateDisplays(Clock.Now);ShowInspector("Forecast",null);return;
            }
            if (!ambiguous && item!=null && !item.Read && data.Threads.ContainsKey(item.ThreadId) && DesktopLink.Open(item.ThreadId)) {
                alerts.Acknowledge(item);UpdateDisplays(Clock.Now);return;
            }
            ShowInspector("Alerts",null);
        }
    }

    internal sealed class NoticeEntry {
        public Notice Item;
        public string Title {get{return Item.Title??Item.ThreadId;}}
        public string Description {get{return Item.Message+"   ·   "+NoticeStyle.Suffix(Item.ThreadId);}}
        public string Status {get{return Item.Quiet?"静默记录":Item.Read?"已读":"未读";}}
        public string Kind {get{return (Item.Read?"":"●  ")+Item.Kind;}}
        public string Time {get{return LiveText.At(Item.AtMs);}}
        public Brush Color {get{return Ui.Color(Item.Read?"Quiet":NoticeStyle.Tint(Item));}}
        public string Hint {get{return Title+(Item.Budget?"":"\n"+Item.ThreadId)+"\n"+Item.Message;}}
    }

    internal sealed partial class Inspector {
        NoticeHub inbox;
        ListBox noticeList;
        int noticeRevision=-1;
        void PrepareNotices(NoticeHub hub,Action save,Action test) {
            inbox=hub??new NoticeHub(0);
            noticeList=Win.El<ListBox>("NoticeList");
            Win.Btn("AlertsTab").Click+=(s,e)=>ShowInsights("Alerts",null);
            Action<bool,bool> set=(mute,background)=>{
                inbox.Settings(mute,background);
                if (save!=null) save();
                RenderNotices();
            };
            Win.Btn("BackgroundNotice").Click+=(s,e)=>set(inbox.Muted,!inbox.BackgroundOnly);
            Win.Btn("MuteNotice").Click+=(s,e)=>set(!inbox.Muted,inbox.BackgroundOnly);
            Win.Btn("ReadAll").Click+=(s,e)=>{inbox.Acknowledge();RenderNotices();};
            Win.Btn("ReadNotice").Click+=(s,e)=>{
                var row=noticeList.SelectedItem as NoticeEntry;
                if (row==null) return;
                inbox.Acknowledge(row.Item); RenderNotices();
            };
            Win.Btn("ReviewNotice").Click+=(s,e)=>{
                var row=noticeList.SelectedItem as NoticeEntry;
                if (row==null) return;
                inbox.Acknowledge(row.Item);UpdateAlertTab();
                if (row.Item.Anomaly) {ShowAttribution(row.Item.AtMs,row.Item.ProjectId);return;}
                if (row.Item.Budget) {ShowInsights("Forecast",null);return;}
                ShowReview(row.Item.ThreadId,row.Item.Kind=="快要压缩"?"Growth":"Time",row.Item.TurnId);
            };
            Win.Btn("OpenThread").Click+=(s,e)=>OpenNotice();
            Win.Btn("TryNotice").Click+=(s,e)=>{if(test!=null) test(); RenderNotices();};
            noticeList.SelectionChanged+=(s,e)=>NoticeSelection();
            noticeList.MouseDoubleClick+=(s,e)=>{
                if (ItemsControl.ContainerFromElement(noticeList,e.OriginalSource as DependencyObject) is ListBoxItem) OpenNotice();
            };
        }
        void OpenNotice() {
            var row=noticeList.SelectedItem as NoticeEntry;
            if (row==null) return;
            if (row.Item.Anomaly) {
                inbox.Acknowledge(row.Item);UpdateAlertTab();ShowAttribution(row.Item.AtMs,row.Item.ProjectId);return;
            }
            if (row.Item.Budget) {
                inbox.Acknowledge(row.Item);UpdateAlertTab();ShowInsights("Forecast",null);return;
            }
            if (DesktopLink.Open(row.Item.ThreadId)) {inbox.Acknowledge(row.Item);RenderNotices();}
            else Win.Text("NoticeTarget").Text="未能打开 Codex 链接，可在此查看复盘";
        }
        void UpdateAlertTab() {
            if (inbox==null) return;
            var tab=Win.Btn("AlertsTab");
            tab.Content=inbox.Unread==0?"通知":"通知 "+inbox.Unread;
            if (insightTab!="Alerts") tab.Foreground=Ui.Color(inbox.Unread>0?"Amber":"Quiet");
        }
        void RenderNotices() {
            if (inbox==null || noticeRevision==inbox.Revision) return;
            noticeRevision=inbox.Revision;
            UpdateAlertTab();
            Ui.Active(Win.Btn("MuteNotice"),inbox.Muted);
            Ui.Active(Win.Btn("BackgroundNotice"),inbox.BackgroundOnly);
            Win.Btn("TryNotice").IsEnabled=!inbox.Muted;
            Win.Btn("BackgroundNotice").Content=(inbox.BackgroundOnly?"✓  ":"")+"只提醒后台";
            Win.Btn("MuteNotice").Content=inbox.Muted?"✓  已静音":"静音";
            Win.Text("NoticeState").Text=inbox.Muted?"已静音  ·  仅在本页记录新事件":
                (inbox.BackgroundOnly?"只提醒后台主会话":"提醒所有主会话")+"   ·   临近的多条通知会合并";
            Win.Text("NoticeHint").Text=inbox.Delivery??"系统横幅只显示短 ID 与状态，不含会话标题、对话正文或命令。点击测试可检查系统通知。";
            Win.Text("NoticeCount").Text="本次运行  "+inbox.Items.Count+" 条    ·    "+inbox.Unread+" 条未读";
            Win.Btn("ReadAll").IsEnabled=inbox.Unread>0;
            var old=noticeList.SelectedItem as NoticeEntry;
            var rows=inbox.Items.Select(x=>new NoticeEntry{Item=x}).ToList();
            noticeList.ItemsSource=rows;
            noticeList.SelectedItem=(old==null?null:rows.FirstOrDefault(x=>x.Item==old.Item))??rows.FirstOrDefault();
            Win.El<StackPanel>("NoticeEmpty").Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
            NoticeSelection();
        }
        void NoticeSelection() {
            var row=noticeList.SelectedItem as NoticeEntry;
            Win.Btn("ReadNotice").IsEnabled=row!=null && !row.Item.Read;
            Win.Btn("ReviewNotice").IsEnabled=row!=null;
            Win.Btn("ReviewNotice").Content=row!=null && row.Item.Anomaly?"回看归因":row!=null && row.Item.Budget?"查看预测":"查看复盘";
            Win.Btn("OpenThread").Visibility=row!=null && (row.Item.Budget || row.Item.Anomaly)?Visibility.Collapsed:Visibility.Visible;
            Win.Btn("OpenThread").IsEnabled=row!=null && DesktopLink.UriFor(row.Item.ThreadId)!=null;
            Win.Text("NoticeTarget").Text=row==null?"选中通知后可打开对应会话或复盘":row.Title;
        }
    }
}
