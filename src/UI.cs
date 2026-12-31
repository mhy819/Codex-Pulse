using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.ComponentModel;
using System.Collections.Generic;

namespace Pulse {
    internal static class Ui {
        public static T Load<T>(string file) {
            using (Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(file)) {
                return (T)XamlReader.Load(stream);
            }
        }
        public static T El<T>(this Window w,string name) { return (T)w.FindName(name); }
        public static TextBlock Text(this Window w,string name) { return w.El<TextBlock>(name); }
        public static Button Btn(this Window w,string name) { return w.El<Button>(name); }
        public static Brush Color(string key) { return (Brush)Application.Current.FindResource(key); }
        public static Brush Hex(string hex) {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();return b;
        }
        public static readonly CultureInfo En=CultureInfo.InvariantCulture;
        public static string Full(long n) { return n.ToString("N0",En); }
        public static string Short(long n) {
            if (n<1000) return n.ToString(En);
            string[] units={"","K","M","B","T","P","E"};
            int i=0;
            double d=n;
            while (d>=999.95 && i<units.Length-1) { d/=1000; i++; }
            return d.ToString(d<10?"0.##":"0.#",En)+units[i];
        }
        public static string Speed(double n) {
            if (n>=10000) return Short((long)n);
            return n.ToString(n>=1000?"0":n>0 && n<0.1?"0.00":"0.0",En);
        }
        public static string Exact(Usage u) {
            return "输入 "+Full(u.Input)+"   ·   其中缓存 "+Full(u.Cached)+"   ·   输出 "+Full(u.Output)+"   ·   其中推理 "+Full(u.Reasoning);
        }
        public static string Tip(Usage u) {
            return "总计  "+Full(u.Total)+" Token\n输入  "+Full(u.Input)+"   其中缓存  "+Full(u.Cached)+
                "\n输出  "+Full(u.Output)+"   其中推理  "+Full(u.Reasoning)+"\n按本机时间分日，含子会话与自动审查";
        }
        public static string Rate(Usage u) {
            return u.Input==0?"—":(100.0*u.Cached/u.Input).ToString("0.#",En)+"%";
        }
        public static TextBlock Label(string text,double size,string key) {
            return new TextBlock { Text=text,FontSize=size,Foreground=Color(key),VerticalAlignment=VerticalAlignment.Center };
        }
        public static void Active(Button b,bool active) {
            b.Background=active?Hex("#1F413C"):Brushes.Transparent;
            b.Foreground=Color(active?"Mint":"Quiet");
        }
        public static void Drag(Window w,string area,Action doubleClick=null,Action begin=null,Action finish=null) {
            w.El<FrameworkElement>(area).MouseLeftButtonDown += (s,e)=>{
                if (e.ClickCount==2 && doubleClick!=null) doubleClick();
                else if (e.LeftButton==MouseButtonState.Pressed) {
                    if (begin!=null) begin();
                    try { w.DragMove(); } catch (InvalidOperationException) {}
                    finally {if (finish!=null) finish();}
                }
            };
        }
        public static void SaveImage(Window w,string path) {
            FrameworkElement content=(FrameworkElement)w.Content;
            w.Content=null;
            var view=new Border {Child=content,UseLayoutRounding=true,SnapsToDevicePixels=true};
            System.Windows.Documents.TextElement.SetFontFamily(view,w.FontFamily);
            TextOptions.SetTextFormattingMode(view,TextFormattingMode.Display);
            bool auto=w.SizeToContent==SizeToContent.Height;
            view.Measure(new Size(w.Width,auto?double.PositiveInfinity:w.Height));
            var size=new Size(w.Width,auto?view.DesiredSize.Height:w.Height);
            view.Arrange(new Rect(size)); view.UpdateLayout();
            size=new Size(view.ActualWidth+view.Margin.Left+view.Margin.Right,view.ActualHeight+view.Margin.Top+view.Margin.Bottom);
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(size.Width*1.5),(int)Math.Ceiling(size.Height*1.5),144,144,PixelFormats.Pbgra32);
            bitmap.Render(view);
            view.Child=null;
            w.Content=content;
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output=File.Create(path)) encoder.Save(output);
        }
        public static void Log(string message) {
            try {
                Directory.CreateDirectory(Locations.Data);
                File.AppendAllText(System.IO.Path.Combine(Locations.Data,"status.log"),DateTime.Now.ToString("s")+" "+message+Environment.NewLine);
            } catch (Exception) {}
        }
    }

    internal sealed class Entry : INotifyPropertyChanged {
        public Row Data { get; private set; }
        public Entry(Row row) { Data=row; }
        public string Title { get { return Data.Name; } }
        public string Subtitle { get {
            return (Data.Child?"子会话  ·  ":"")+(Data.Project??"本地")+"  /  "+(Data.Model??"Codex")+
                "  ·  "+Data.Id.Substring(Math.Max(0,Data.Id.Length-8))+
                (Data.Children==0?"":"  ·  含 "+Data.Children+" 个子会话");
        } }
        public string Last { get { return Clock.Local(Data.Last).ToString("MM/dd HH:mm",Ui.En); } }
        public string Amount { get { return Ui.Full(Data.Count.Total); } }
        public string Speed { get { return Data.Speed>0?Ui.Speed(Data.Speed):"—"; } }
        public string Cache { get { return Ui.Rate(Data.Count); } }
        public string Tip { get { return Title.Substring(0,Math.Min(60,Title.Length))+"\n"+Data.Id+"\n"+Ui.Tip(Data.Count); } }
        public event PropertyChangedEventHandler PropertyChanged;
        public void Change(Row row) {
            var old=Data;
            Data=row;
            if (PropertyChanged!=null) {
                // Equal totals can hide different inputs, hit rates and tooltip values.
                var a=old.Count;var b=row.Count;
                if (a.Total!=b.Total || a.Input!=b.Input || a.Cached!=b.Cached || a.Output!=b.Output ||
                    a.Reasoning!=b.Reasoning || a.Requests!=b.Requests || old.Id!=row.Id || old.Name!=row.Name ||
                    old.Children!=row.Children || old.Child!=row.Child || old.Last!=row.Last ||
                    old.Model!=row.Model || old.Project!=row.Project)
                    PropertyChanged(this,new PropertyChangedEventArgs(""));
                else if (old.Speed!=row.Speed) PropertyChanged(this,new PropertyChangedEventArgs("Speed"));
            }
        }
    }

    internal enum AccountAccess { Online, Offline, CustomDirectory, ForcedOffline }

    internal sealed partial class Inspector {
        public readonly Window Win=Ui.Load<Window>("Details.xaml");
        readonly ListBox list;
        readonly TextBox query;
        readonly Action refresh;
        List<Entry> entries=new List<Entry>();
        bool split, byTime, accountTab, updating, released;
        string range="Day";
        DateTime? picked;
        Snapshot data;
        long now;
        Account official;
        AccountAccess access;
        bool busy;
        int seconds=Snapshot.Span;
        public Inspector(Action reload,Action<string> onSelect=null,Action toggleBand=null,
                         NoticeHub hub=null,Action saveSettings=null,Action testNotice=null,
                         Action<int> openSettings=null,Rect? workArea=null) {
            refresh=reload;
            Ui.Drag(Win,"Header");
            list=Win.El<ListBox>("Rows");
            query=Win.El<TextBox>("Search");
            // Keep room for the chart, scrollable rows and selection details.
            // Shrink the full layout only after reaching its usable height.
            Rect area=workArea??SystemParameters.WorkArea;
            double height=Math.Max(1,area.Height-16),width=Math.Max(1,area.Width-12);
            Win.Height=Math.Max(520,Math.Min(Win.Height,height));
            double factor=Math.Min(width/Win.Width,height/Win.Height);
            if (factor<1) {
                ((FrameworkElement)Win.Content).LayoutTransform=new ScaleTransform(factor,factor);
                Win.Width*=factor; Win.Height*=factor;
            }
            Win.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            Win.Btn("Close").Click+=(s,e)=>Win.Hide();
            Win.PreviewKeyDown+=(s,e)=>{ if (e.Key==Key.Escape) Win.Hide(); };
            Win.Closing+=(s,e)=>{ if (!released && !Win.Dispatcher.HasShutdownStarted) {e.Cancel=true;Win.Hide();} };
            Win.Btn("Refresh").Click+=(s,e)=>refresh();
            Win.Btn("SessionsTab").Click+=(s,e)=>Tab(false);
            PrepareLive(onSelect);
            PrepareInsights(toggleBand);
            PrepareReview();
            PrepareNotices(hub,saveSettings,testNotice);
            Win.Btn("AccountTab").Click+=(s,e)=>{
                Tab(true);
                if (access==AccountAccess.Online && official==null && !busy) refresh();
            };
            Win.Btn("AccountLocal").Click+=(s,e)=>Choose("Day",null);
            if(openSettings!=null) {
                Win.Btn("Settings").Click+=(s,e)=>openSettings(0);
                Win.Btn("AccountSettings").Click+=(s,e)=>openSettings(access==AccountAccess.CustomDirectory?4:0);
            }
            foreach (var label in new[]{"Day","Week","All"}) {
                Win.Btn(label).Click+=(s,e)=>Choose(label,null);
            }
            Win.Btn("Back").Click+=(s,e)=>Page(-1);
            Win.Btn("Next").Click+=(s,e)=>Page(1);
            Win.Btn("Split").Click+=(s,e)=>{split=!split; Render();};
            Win.Btn("SortTime").Click+=(s,e)=>{byTime=true;Render();};
            Win.Btn("SortUsage").Click+=(s,e)=>{byTime=false;Render();};
            query.TextChanged+=(s,e)=>Render();
            list.SelectionChanged+=(s,e)=>{if (!updating) Selected();};
            Win.Btn("CopyId").Click+=(s,e)=>{
                var row=list.SelectedItem as Entry;
                if (row==null) return;
                try {
                    Clipboard.SetText(row.Data.Id); Win.Btn("CopyId").Content="已复制";
                } catch (System.Runtime.InteropServices.COMException) { Win.Btn("CopyId").Content="重试"; }
            };
            Tab(false);
        }
        internal void Release() {
            // A change of source must also discard hidden search results,
            // model comparisons and any in-flight forecast for the old root.
            released=true;
            data=null;official=null;estimated=null;currentQuota=null;
            Win.Close();
        }
        public void Tab(bool account) {
            HideInsights();
            liveTab=false;
            Ui.Active(Win.Btn("LiveTab"),false);
            Win.El<Grid>("Live").Visibility=Visibility.Collapsed;
            accountTab=account;
            Ui.Active(Win.Btn("SessionsTab"),!account);
            Ui.Active(Win.Btn("AccountTab"),account);
            Win.El<Grid>("Account").Visibility=account?Visibility.Visible:Visibility.Collapsed;
            Win.El<Grid>("Sessions").Visibility=!account?Visibility.Visible:Visibility.Collapsed;
            if (account) RenderAccount(); else Render();
        }
        public void Choose(string mode, DateTime? date) {
            range=mode; picked=date; query.Clear(); Tab(false);
        }
        DateTime Start {
            get {
                var date=picked??Clock.Local(now).Date;
                return range=="Week"?Clock.Monday(date):range=="All"?DateTime.MinValue:date;
            }
        }
        void Page(int sign) {
            var d=Start.AddDays(sign*(range=="Week"?7:1));
            if (d<=Clock.Local(now).Date) {picked=d; Render();}
        }
        public void Set(Snapshot s,long stamp,Account acct,bool pending,int span=Snapshot.Span,string route=null,string locked=null,
            Quota synced=null,TaskbarBand strip=null,bool enabled=true,AccountAccess mode=AccountAccess.Online) {
            routeId=route; lockedId=locked;
            if(mode!=AccountAccess.Online) {acct=null;pending=false;}
            currentQuota=Quota.Newer(synced??(acct==null?null:acct.Limit),s.LocalQuota);
            taskBand=strip; taskEnabled=enabled;
            seconds=span;
            bool changed=acct!=official || pending!=busy || access!=mode;
            access=mode;
            data=s; now=stamp; official=acct; busy=pending;
            Win.Btn("Refresh").IsEnabled=!busy;
            Win.Btn("Refresh").ToolTip=access==AccountAccess.Online?"刷新账户额度与本机用量":"刷新本机记录";
            UpdateAlertTab();
            if (insightTab!=null) RenderInsights();
            else if (liveTab) RenderLive();
            else if (accountTab) { if (changed) RenderAccount(); }
            else Render();
        }
        void Render() {
            if (data==null) return;
            var start=Start;
            var end=range=="All"?DateTime.MaxValue:start.AddDays(range=="Week"?7:1);
            var today=Clock.Local(now).Date;
            foreach (string b in new[]{"Day","Week","All"}) Ui.Active(Win.Btn(b),b==range);
            Ui.Active(Win.Btn("Split"),split);
            Win.Btn("Split").Content=split?"✓ 已拆分子会话":"拆分子会话";
            Win.El<StackPanel>("Paging").Visibility=range=="All"?Visibility.Hidden:Visibility.Visible;
            Win.Btn("Next").IsEnabled=end<=today;
            Win.Btn("Day").Content=range=="Day" && start!=today?"按日":"今日";
            Win.Btn("Week").Content=range=="Week" && start!=Clock.Monday(today)?"按周":"本周";
            Win.Text("Dates").Text=range=="Week"?start.ToString("MM/dd",Ui.En)+" — "+end.AddDays(-1).ToString("MM/dd",Ui.En):start.ToString("yyyy/MM/dd",Ui.En);
            Win.Text("Dates").ToolTip=start.ToString("yyyy-MM-dd")+" 至 "+end.AddDays(-1).ToString("yyyy-MM-dd");
            string filter=query.Text.Trim();
            Win.Text("Hint").Visibility=filter.Length==0?Visibility.Visible:Visibility.Hidden;
            Win.Btn("SortUsage").Content=byTime?"总 Token":"总 Token ↓";
            Win.Btn("SortTime").Content=byTime?"最近活动 ↓":"最近活动";
            Win.Btn("SortUsage").Foreground=Ui.Color(byTime?"Quiet":"Mint");
            Win.Btn("SortTime").Foreground=Ui.Color(!byTime?"Quiet":"Mint");
            Win.Text("RateHeader").Text=seconds+"s tok/s";
            Win.Text("RateHeader").ToolTip="近 "+seconds+" 秒已记录的输出均值";
            var rows=data.Rows(start,end,split,now,seconds).Where(r=>
                (r.Name+" "+r.Project+" "+r.Id+" "+r.Model).IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)
                .OrderByDescending(r=>byTime?r.Last:r.Count.Total).ThenBy(r=>r.Id).ToList();
            var total=new Usage();
            foreach (Row r in rows) total.Add(r.Count);
            foreach (var kv in new Dictionary<string,long>{{"Total",total.Total},{"Input",total.Input},{"Cached",total.Cached},{"Output",total.Output},{"Reason",total.Reasoning}}) {
                var text=Win.Text(kv.Key); text.Text=Ui.Short(kv.Value); text.ToolTip=Ui.Full(kv.Value)+" Token";
            }
            Win.Text("TotalCaption").Text=filter.Length>0?"筛选结果 Token":"总 Token";
            Win.Text("Count").Text=string.Format("{0} 个{1}  ·  {2} 次记录",rows.Count,split?"线程":"会话",Ui.Full(total.Requests));
            Win.Text("Foot").Text=(data.Scanning?"正在索引，当前为部分数据  ·  ":data.BadLines+data.Unreadable>0?"部分记录不可读  ·  ":"")+
                "本机时间  ·  周一开始  ·  含自动审查  ·  缓存已计入输入，推理已计入输出  ·  速度为当前 "+seconds+" 秒均值";
            Win.Text("Empty").Visibility=rows.Count>0?Visibility.Hidden:Visibility.Visible;
            Win.Text("Empty").Text=filter.Length>0?"没有匹配的会话":data.Scanning?"正在索引本机记录…":"该时段没有用量记录";
            var previous=list.SelectedItem as Entry;
            updating=true;
            if (!rows.Select(x=>x.Id).SequenceEqual(entries.Select(x=>x.Data.Id))) {
                entries=rows.Select(r=>new Entry(r)).ToList();
                list.ItemsSource=entries;
                list.SelectedItem=(previous==null?null:entries.FirstOrDefault(r=>r.Data.Id==previous.Data.Id))??entries.FirstOrDefault();
            } else for (int i=0;i<rows.Count;i++) entries[i].Change(rows[i]);
            updating=false; Selected();
        }
        string currentId;
        void Selected() {
            Entry row=list.SelectedItem as Entry;
            if (currentId!=(row==null?null:row.Data.Id)) Win.Btn("CopyId").Content="复制 ID";
            currentId=row==null?null:row.Data.Id;
            Win.Btn("CopyId").Visibility=row==null?Visibility.Hidden:Visibility.Visible;
            Win.Btn("RowCache").Visibility=row==null?Visibility.Hidden:Visibility.Visible;
            Win.Btn("RowReview").Visibility=row==null?Visibility.Hidden:Visibility.Visible;
            Win.Text("Selection").Text=row==null?"选择会话查看明细":row.Title;
            Win.Text("Breakdown").Text=row==null?"":Ui.Exact(row.Data.Count);
            Win.Text("SelectedMeta").Text=row==null?"":row.Data.Id+"    ·    "+Ui.Full(row.Data.Count.Requests)+" 次记录    ·    "+
                "非缓存输入 "+Ui.Full(Math.Max(0,row.Data.Count.Input-row.Data.Count.Cached));
        }
        void RenderAccount() {
            var panel=Win.El<StackPanel>("OfficialRows");
            panel.Children.Clear();
            var info=Win.Text("OfficialInfo");
            bool local=access!=AccountAccess.Online;
            Win.El<Border>("AccountOffline").Visibility=local?Visibility.Visible:Visibility.Collapsed;
            Win.El<ScrollViewer>("AccountScroll").Visibility=local?Visibility.Collapsed:Visibility.Visible;
            Win.Text("AccountFooter").Visibility=local?Visibility.Collapsed:Visibility.Visible;
            if(local) {
                bool custom=access==AccountAccess.CustomDirectory,forced=access==AccountAccess.ForcedOffline;
                info.Text="离线监控  ·  账户同步已停用";
                Win.Text("AccountReason").Text=forced?
                    "本次以 --offline 启动。要允许账户同步，请先退出 Pulse，再移除 --offline 重新启动。":
                    custom?"当前使用自选会话目录。为避免混合来源，请在「数据与隐私」中恢复默认目录并保存。":
                    "要查看账户日统计，请在「常规」中关闭离线监控并保存设置。";
                Win.Btn("AccountSettings").Visibility=forced?Visibility.Collapsed:Visibility.Visible;
                Win.Btn("AccountSettings").Content=custom?"打开数据与隐私  ›":"打开常规设置  ›";
                return;
            }
            if (official==null || official.Days.Count==0) {
                info.Text=busy?"正在读取账户数据…":official==null?"请刷新以读取账户数据":official.DaysError??official.Error??"无账户统计";
                return;
            }
            info.Text="Codex 账户  ·  "+official.Days.Count+" 天  ·  "+Clock.Local(official.Time).ToString("MM/dd HH:mm:ss",Ui.En)+" 更新"+(busy?"  ·  刷新中":"");
            long max=Math.Max(1,official.Days.Values.Max());
            foreach (var kv in official.Days.Reverse()) {
                var g=new Grid { Height=32, Margin=new Thickness(0,0,10,0) };
                var date=Ui.Label(kv.Key,12,"Quiet");
                g.Children.Add(date);
                var bar=new Border { Background=Ui.Hex("#23313F"),Height=8,CornerRadius=new CornerRadius(4),Margin=new Thickness(117,0,154,0) };
                double ratio=(double)kv.Value/max;
                var fill=new Border { Background=Ui.Color("Mint"),CornerRadius=new CornerRadius(4),HorizontalAlignment=HorizontalAlignment.Left };
                bar.SizeChanged+=(s,e)=>fill.Width=bar.ActualWidth*ratio;
                bar.Child=fill; g.Children.Add(bar);
                var amount=Ui.Label(Ui.Full(kv.Value),13,"Ink");
                amount.HorizontalAlignment=HorizontalAlignment.Right;
                g.Children.Add(amount); panel.Children.Add(g);
            }
        }
    }
}
