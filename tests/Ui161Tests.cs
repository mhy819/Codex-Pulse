using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Pulse {
    internal partial class Tests {
        static void Ui161Checks() {
            long now=Stamp(new DateTime(2024,4,18,13,20,0,DateTimeKind.Local));
            var main=new FileState{Id="main",Root="main",Project="示例项目",Model="codex-test"};
            var child=new FileState{Id="child",Root="main",Project="示例项目",Model="codex-test"};
            for(int i=0;i<2;i++) {
                long at=Stamp(Clock.Local(now).AddDays(i-1).AddSeconds(-10));
                foreach(var f in new[]{main,child}) f.Events.Add(new Sample{Key=f.Id+i,At=at,
                    Count=new Usage{Total=500,Input=450,Cached=i==0?405:45,Output=50,Reasoning=i*10,Requests=1}});
            }
            for(int i=8;i>0;i--) {
                long at=(now-i*60)*1000;
                main.Tracking.History.Events.Add(new Compression{
                    AtMs=at,BeforeMs=at-1200,AfterMs=at+1000,Before=200000+i*5000,After=30000+i*1000,DurationMs=1200});
            }
            var snap=Snapshot.Build(new[]{main,child},new Dictionary<string,string>{{"main","用量与缓存示例"}},now);
            CheckHistory161(snap,now);
            CheckCompact161(snap,now);
            CheckQuota161(snap,now);
            CheckOffline161(snap,now);
        }

        static void CheckHistory161(Snapshot snap,long now) {
            // Keep the timestamp and total fixed so a date change cannot mask a missing notification.
            Func<int,Row> row=c=>new Row{Id="root",Name="示例",Last=now,
                Count=new Usage{Input=900,Cached=c,Output=100,Total=1000,Requests=1}};
            var entry=new Entry(row(90));
            var cache=new TextBlock();cache.SetBinding(TextBlock.TextProperty,new Binding("Cache"){Source=entry});
            var tip=new TextBlock();tip.SetBinding(TextBlock.TextProperty,new Binding("Tip"){Source=entry});
            entry.Change(row(810));
            Check(cache.Text=="90%" && tip.Text.Contains("缓存  810"),"same total updates cache and tooltip bindings");
            var next=row(810);next.Count.Reasoning=32;entry.Change(next);
            Check(tip.Text.Contains("推理  32"),"reasoning-only change refreshes tooltip");
            var detail=new Inspector(()=>{});
            var w=detail.Win;detail.Set(snap,now,null,false);
            var list=w.El<ListBox>("Rows");
            var today=(Entry)list.Items[0];
            Check(today.Cache=="10%" && today.Data.Children==1,"merged current day");
            cache.SetBinding(TextBlock.TextProperty,new Binding("Cache"){Source=today});
            w.Btn("Back").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(list.Items[0]==today && cache.Text=="90%" && w.Text("Cached").Text=="810" &&
                w.Text("Breakdown").Text.Contains("810"),"previous day summary and merged row agree");
            w.Btn("Next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(cache.Text=="10%" && w.Text("Cached").Text=="90","return to current date");
            w.Btn("Split").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.Btn("Back").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(list.Items.Count==2 && ((Entry)list.Items[0]).Cache=="90%" && ((Entry)list.Items[1]).Cache=="90%",
                "split rows agree with historical totals");
        }

        static void CheckCompact161(Snapshot snap,long now) {
            foreach(int height in new[]{464,496,516,536,560,652}) {
                int width=height==516?704:1024;
                var detail=new Inspector(()=>{},workArea:new Rect(0,0,width,height));
                detail.Set(snap,now,null,false,locked:"main");
                var w=detail.Win;
                w.Btn("CacheTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Ui.SaveImage(w,"build/compact-cache-"+height+".png");
                var list=w.El<ListBox>("CompressionList");
                Check(w.Width<=width && w.Height<=height && list.Items.Count==8 && list.ActualHeight>=42,
                    "history fits work area "+height);
                var first=w.Text("CompTitle").Text;
                list.SelectedIndex=list.Items.Count-1;
                list.ScrollIntoView(list.SelectedItem);list.UpdateLayout();
                Check(w.Text("CompTitle").Text!=first && list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex)!=null,
                    "last compression selectable and realized at "+height);
            }
        }

        static void CheckQuota161(Snapshot snap,long now) {
            var w=new Widget(true);w.Fold(true);
            var band=new TaskbarBand(()=>{},null);
            var q=new Quota{Source="会话记录",Time=now-10};
            var first=new Limit{Minutes=300,Remaining=91,Reset=now+1};
            q.Windows.Add(first);q.Windows.Add(new Limit{Minutes=10080,Remaining=4,Reset=now+8000});
            var account=new Account{Limit=q,Time=q.Time};
            Action<long,string,string> compare=(t,label,value)=>{
                w.RenderAgain(t);band.Draw(q,null,0,t);
                Check(w.Win.Text("MiniLabel").Text==label && w.Win.Text("MiniLimit").Text==value &&
                    band.Win.Text("BandQuota").Text==value &&
                    w.Win.Text("MiniLimit").Foreground.ToString()==band.Win.Text("BandQuota").Foreground.ToString(),
                    "compact and taskbar quota "+label+" "+value);
            };
            w.SetPreview(snap,account,now);
            compare(now,"7 天剩余","4%");
            first.Remaining=1;w.SetPreview(snap,account,now);
            compare(now,"5 小时剩余","1%");
            compare(now+1,"7 天剩余","4%");
            compare(now+650,"7 天剩余","4%");
            compare(now+8000,"额度剩余","—");
            w.SetPreview(snap,null,now);
            Check(w.Win.Text("MiniLimit").Text=="—","no stale compact reading without a snapshot");
        }

        static void CheckOffline161(Snapshot snap,long now) {
            int refresh=0,page=-1;
            var detail=new Inspector(()=>refresh++,openSettings:i=>page=i);
            var w=detail.Win;
            Action<string> click=name=>w.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var widget=new Widget(false);
            var account=new Account{Time=now};
            account.Days["2024-04-18"]=123;
            detail.Set(snap,now,account,false,mode:widget.AccountMode);
            click("AccountTab");
            Check(w.El<StackPanel>("OfficialRows").Children.Count==1,"online daily account rows");
            widget.prefs.Offline=true;
            detail.Set(snap,now,account,true,mode:widget.AccountMode);
            click("AccountTab");click("AccountSettings");
            Check(refresh==0 && page==0 && w.Text("OfficialInfo").Text.Contains("离线") &&
                w.El<StackPanel>("OfficialRows").Children.Count==0,"offline ignores stale account and opens general settings");
            click("Refresh");
            Check(refresh==1 && w.Btn("Refresh").ToolTip.ToString().Contains("本机记录"),"local refresh remains available");
            click("AccountLocal");
            Check(w.El<Grid>("Sessions").Visibility==Visibility.Visible && w.Text("Dates").Text=="2024/04/18",
                "local link opens today");
            widget.prefs.CustomRoot="example";
            detail.Set(snap,now,null,false,mode:widget.AccountMode);
            click("AccountTab");click("AccountSettings");
            Check(refresh==1 && page==4 && w.Text("AccountReason").Text.Contains("自选"),"custom directory opens privacy settings");
            detail.Set(snap,now,null,false,mode:new Widget(true).AccountMode);
            click("AccountTab");
            Check(refresh==1 && w.Text("AccountReason").Text.Contains("--offline") &&
                w.Btn("AccountSettings").Visibility==Visibility.Collapsed,"forced offline explains startup flag");
            click("ForecastTab");
            Check(w.Text("ForecastSource").Text.Contains("离线"),"offline forecast explains missing quota");
            detail.Set(snap,now,null,false);
            Check(!w.Text("ForecastSource").Text.Contains("离线"),"forecast follows mode change");
            click("AccountTab");
            Check(refresh==2 && w.El<Border>("AccountOffline").Visibility==Visibility.Collapsed,
                "online account tab resumes automatic reads");
        }
    }
}
