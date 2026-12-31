using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Windows.Shell;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using FilePath = System.IO.Path;

namespace Pulse {
    internal sealed partial class Widget {
        public readonly Window Win=Ui.Load<Window>("Widget.xaml");
        Snapshot data=new Snapshot { Scanning=true };
        Account account;
        Quota remote;
        bool busy, folded, quitting;
        
        Inspector inspector;
        Forms.NotifyIcon tray;
        TaskbarBand band;
        bool bandEnabled=true;
        Drawing.Icon trayIcon;
        UsageIndex index;
        readonly DispatcherTimer timer=new DispatcherTimer();
        readonly List<FileSystemWatcher> watchers=new List<FileSystemWatcher>();
        bool scanning, firstScan=true;
        int dirty=1;
        int seconds=Snapshot.Span;
        long scanned, nextQuery;
        long lastCheck;
        string failure;
        readonly string settings=FilePath.Combine(Locations.Data,"window.json");
        readonly string quotaCache=FilePath.Combine(Locations.Data,"quota-"+Locations.Key(Locations.Home)+".json");
        string limitsKey, barKey;
        readonly string[] barNames={"周日","周一","周二","周三","周四","周五","周六"};

        public Widget(bool localOnly) {
            forceLocal=localOnly;
            Ui.Drag(Win,"Header",()=>Fold(true),()=>dragging=true,FinishDrag);
            Ui.Drag(Win,"Mini",()=>Fold(false),()=>dragging=true,FinishDrag);
            Win.Btn("Pin").Click+=(s,e)=>Pin(!Win.Topmost);
            Win.Btn("Refresh").Click+=(s,e)=>Refresh();
            Win.Btn("Settings").Click+=(s,e)=>OpenSettings(0);
            Win.Btn("Fold").Click+=(s,e)=>Fold(true);
            Win.Btn("Expand").Click+=(s,e)=>Fold(false);
            Win.Btn("Tray").Click+=(s,e)=>Hide();
            Win.StateChanged+=(s,e)=>{ if (Win.WindowState==WindowState.Minimized) Hide(); };
            Win.Btn("Details").Click+=(s,e)=>ShowInspector("Day",null);
            Win.Btn("ProjectLink").Click+=(s,e)=>ShowInspector("Projects",null);
            Win.Btn("FlowLink").Click+=(s,e)=>ShowInspector("Attribution",null);
            Win.Btn("CalendarLink").Click+=(s,e)=>ShowInspector("Calendar",null);
            Win.Btn("LiveSessions").Click+=(s,e)=>ShowInspector("Live",null);
            Win.Btn("MiniLive").Click+=(s,e)=>ActOnStatus(false,"Live");
            Win.Btn("CacheLink").Click+=(s,e)=>ShowInspector("Cache",null);
            Win.Btn("ReviewLink").Click+=(s,e)=>ShowInspector("Review",null);
            Win.Btn("NoticeLink").Click+=(s,e)=>ShowInspector("Alerts",null);
            Win.El<StackPanel>("GenerationBlock").MouseLeftButtonUp+=(s,e)=>ActOnStatus(false,"Review");
            Win.El<StackPanel>("ContextBlock").MouseLeftButtonUp+=(s,e)=>ShowInspector("Growth",null);
            Win.El<Border>("LimitBox").MouseLeftButtonUp+=(s,e)=>ShowInspector("Forecast",null);
            Win.TaskbarItemInfo=new TaskbarItemInfo();
            Win.El<StackPanel>("TodayArea").MouseLeftButtonUp+=(s,e)=>ShowInspector("Day",null);
            Win.El<StackPanel>("WeekArea").MouseLeftButtonUp+=(s,e)=>ShowInspector("Week",null);
            Win.PreviewKeyDown+=(s,e)=>{ if(e.Key==Key.Escape) Hide(); if (e.Key==Key.F5) Refresh(); };
            Win.Closing+=(s,e)=>{ if (!quitting) { e.Cancel=true; Hide(); } };
            Win.El<Canvas>("Spark").SizeChanged+=(s,e)=>Curve(data.Curve(Clock.Now,seconds));
            Win.El<Grid>("RateBlock").MouseLeftButtonUp+=(s,e)=>{
                seconds=seconds==30?1:seconds==1?10:30;
                UpdateDisplays(Clock.Now);
            };
            Pin(true);
        }
        void Pin(bool active) {
            Win.Topmost=active;
            var b=Win.Btn("Pin");
            b.Foreground=Ui.Color(active?"Mint":"Muted");
            b.ToolTip=active?"取消置顶":"保持置顶";
        }
        public void Fold(bool small) {
            flyout.Select(small,Millis);
            preventHover=Win.IsMouseOver;
            ChangeSize(small);
            if (hwnd!=IntPtr.Zero) Save();
        }
        void ChangeSize(bool small) {
            folded=small;
            Win.El<StackPanel>("Full").Visibility=small?Visibility.Collapsed:Visibility.Visible;
            Win.El<Grid>("Mini").Visibility=small?Visibility.Visible:Visibility.Collapsed;
            if (Win.IsVisible) { Win.UpdateLayout();Fit(); }
        }
        void Save() {
            Remember();
            try {Persist(prefs,smart,Win.Topmost,seconds,selected,bandEnabled,alerts.Muted,alerts.BackgroundOnly);}
            catch(Exception ex) {Ui.Log("保存设置失败 "+ex.GetType().Name);}
        }
        void Restore() {
            Rect area=SystemParameters.WorkArea;
            Win.Left=area.Right-Win.Width-16;
            Win.Top=area.Top+35;
            try {
                if (File.Exists(settings)) {
                    var p=Json.Parse(File.ReadAllText(settings));
                    Win.Left=p.Num("x",(int)Win.Left);Win.Top=p.Num("y",(int)Win.Top);
                    if (p.Num("seconds")==1 || p.Num("seconds")==10) seconds=(int)p.Num("seconds");
                    Pin(!object.Equals(p.Get("pinned"),false));
                    selected=p.Str("selected");
                    smart=SmartSettings.Load(p.Obj("smart"));
                    prefs=PulseOptions.Load(p.Obj("preferences"));
                    bandEnabled=!object.Equals(p.Get("taskbar"),false);
                    alerts.Settings(object.Equals(p.Get("muted"),true),!object.Equals(p.Get("backgroundOnly"),false));
                    Fold(object.Equals(p.Get("mini"),true));
                }
                if (File.Exists(quotaCache)) {
                    var q=Json.Codec.Deserialize<Quota>(File.ReadAllText(quotaCache));
                    if (q!=null && q.Windows!=null && q.Windows.Count>0 && q.Windows.All(w=>w!=null) && q.Time<=Clock.Now)
                        remote=q;
                }
            } catch (Exception) {}
        }
        void Tray() {
            var menu=new Forms.ContextMenuStrip();
            menu.Items.Add("显示仪表盘",null,(s,e)=>{Fold(false);Show();});
            menu.Items.Add("显示悬浮条",null,(s,e)=>{Fold(true);Show();});
            menu.Items.Add("实时会话",null,(s,e)=>ShowInspector("Live",null));
            menu.Items.Add("任务复盘",null,(s,e)=>ShowInspector("Review",null));
            menu.Items.Add("通知中心",null,(s,e)=>ShowInspector("Alerts",null));
            var mute=menu.Items.Add("通知静音",null,(s,e)=>Mute()) as Forms.ToolStripMenuItem;
            menu.Opening+=(s,e)=>mute.Checked=alerts.Muted;
            menu.Items.Add("会话明细",null,(s,e)=>ShowInspector("Day",null));
            menu.Items.Add("项目用量分析",null,(s,e)=>ShowInspector("Projects",null));
            menu.Items.Add("Token 消耗归因",null,(s,e)=>ShowInspector("Attribution",null));
            menu.Items.Add("用量日历热力图",null,(s,e)=>ShowInspector("Calendar",null));
            menu.Items.Add("压缩与缓存",null,(s,e)=>ShowInspector("Cache",null));
            menu.Items.Add("额度预测",null,(s,e)=>ShowInspector("Forecast",null));
            var dock=menu.Items.Add("常驻任务栏",null,(s,e)=>ToggleBand()) as Forms.ToolStripMenuItem;
            menu.Opening+=(s,e)=>dock.Checked=bandEnabled;
            var pin=menu.Items.Add("保持置顶",null,(s,e)=>Pin(!Win.Topmost)) as Forms.ToolStripMenuItem;
            menu.Opening+=(s,e)=>pin.Checked=Win.Topmost;
            menu.Items.Add("刷新用量",null,(s,e)=>Refresh());
            menu.Items.Add("设置中心",null,(s,e)=>OpenSettings(0));
            menu.Items.Add("监控自检",null,(s,e)=>OpenSettings(5));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出 Codex Pulse",null,(s,e)=>Quit());
            trayIcon=Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
            tray=new Forms.NotifyIcon { Icon=trayIcon, Text="Codex Pulse",ContextMenuStrip=menu, Visible=true };
            tray.BalloonTipClicked+=(s,e)=>ActivateNotice();
            tray.MouseClick+=(s,e)=>{ if(e.Button==Forms.MouseButtons.Left) { if(Win.IsVisible) Hide(); else Show(); } };
            var context=new ContextMenu();
            Action<string,Action> add=(label,click)=>{
                var item=new MenuItem { Header=label };
                item.Click+=(s,e)=>click(); context.Items.Add(item);
            };
            add("切换悬浮条 / 仪表盘",()=>Fold(!folded));
            add("设置中心",()=>OpenSettings(0));
            add("监控自检",()=>OpenSettings(5));
            SmartMenu(context);
            add("保持当前展开",()=>Fold(false));
            add("切换置顶",()=>Pin(!Win.Topmost));
            add("实时会话",()=>ShowInspector("Live",null));
            add("任务复盘",()=>ShowInspector("Review",null));
            add("通知中心",()=>ShowInspector("Alerts",null));
            var muteItem=new MenuItem {Header="通知静音",IsCheckable=true};
            muteItem.Click+=(s,e)=>Mute();
            context.Opened+=(s,e)=>muteItem.IsChecked=alerts.Muted;
            context.Items.Add(muteItem);
            add("会话明细",()=>ShowInspector("Day",null));
            add("项目用量分析",()=>ShowInspector("Projects",null));
            add("Token 消耗归因",()=>ShowInspector("Attribution",null));
            add("用量日历热力图",()=>ShowInspector("Calendar",null));
            add("压缩与缓存",()=>ShowInspector("Cache",null));
            add("额度预测",()=>ShowInspector("Forecast",null));
            var dockItem=new MenuItem { Header="常驻任务栏",IsCheckable=true };
            dockItem.Click+=(s,e)=>ToggleBand();
            context.Opened+=(s,e)=>dockItem.IsChecked=bandEnabled;
            context.Items.Add(dockItem);
            add("收起到托盘",()=>Hide());
            add("退出",()=>Quit());
            Win.ContextMenu=context;
            band=new TaskbarBand(()=>ActOnStatus(true,null),context);
            band.Enable(bandEnabled);
        }
        void ToggleBand() {
            bandEnabled=!bandEnabled;
            if (band!=null) band.Enable(bandEnabled);
            Save(); UpdateDisplays(Clock.Now);
        }
        public void Show() {
            if (Win.WindowState==WindowState.Minimized) Win.WindowState=WindowState.Normal;
            if (!Win.IsVisible) ResetPreview();
            Win.Show(); Win.Activate(); Fit(); UpdateDisplays(Clock.Now);
        }
        void Hide() { Save();Win.Hide(); }
        public void Quit() {
            quitting=true; Save(); if(band!=null) band.Close(); Application.Current.Shutdown();
        }
        public void Dispose() {
            timer.Stop();StopSmart();StopBackground();
            foreach (var watcher in watchers) watcher.Dispose();
            if (tray!=null) {tray.Visible=false; tray.Dispose();}
            if (trayIcon!=null) trayIcon.Dispose();
        }
        void ShowInspector(string range,DateTime? date) {
            if (inspector==null) {
                inspector=new Inspector(Refresh,SelectThread,ToggleBand,alerts,Save,TestNotice,OpenSettings){DeferForecast=true};
            }
            if(inspector.AlertOptions!=prefs) inspector.SetRules(prefs);
            SetInspector(Clock.Now);
            if (range=="Live") inspector.ShowLive();
            else if (range=="Attribution") inspector.ShowAttribution();
            else if (range=="Review" || range=="Growth") inspector.ShowReview(null,range=="Review"?"Time":"Growth");
            else if (range=="Cache" || range=="Forecast" || range=="Alerts" || range=="Projects" || range=="Calendar") inspector.ShowInsights(range,null);
            else inspector.Choose(range,date);
            inspector.Win.Topmost=Win.Topmost;
            inspector.Win.Show();
            inspector.Win.Activate();
        }
        internal AccountAccess AccountMode {
            get {return !offline?AccountAccess.Online:forceLocal?AccountAccess.ForcedOffline:
                prefs.CustomRoot!=null?AccountAccess.CustomDirectory:AccountAccess.Offline;}
        }
        void SetInspector(long now) {
            inspector.Set(data,now,account,busy,seconds,desktop,selected,remote,band,bandEnabled,AccountMode);
        }

        public void Start() {
            Restore();Colors();StartSmart();Tray();
            PrepareBackground();
            Win.SizeChanged+=(s,e)=>{if (Win.IsVisible) Win.Dispatcher.BeginInvoke(new Action(Fit));};
            BeginDisplay();
            if (spot!=null && (folded || spot.FullHeight>0)) Save();
            timer.Interval=TimeSpan.FromSeconds(1);
            timer.Tick+=(s,e)=>Tick();
            timer.Start(); Tick();
        }
        void Refresh() {
            nextQuery=0;
            Interlocked.Exchange(ref dirty,1);
            Tick();
        }
        void Tick() {
            if(quitting) return;
            long now=Clock.Now;
            Tune(now);
            if(pace.Paused) return;
            CheckDisplay();Hover();
            if (!firstScan && !scanning && failure==null && now-lastCheck>=(pace.Idle?60:15) && data.BadLines+data.Unreadable==0)
                CheckUsage(Millis,DesktopLink.InFront());
            if (!readingRoute && now>=routeAt && (alerts.BackgroundOnly || bandEnabled || Win.IsVisible || (inspector!=null && inspector.Win.IsVisible))) {
                routeAt=now+pace.Route;
                ReadRoute();
            }
            SendDueNotices();Discover(now);
            if (!offline && !busy && now>=nextQuery) {
                queryAt=now;nextQuery=now+pace.Query;busy=true;Query();
            }
            UpdateDisplays(now);
        }
        Quota budgetQuota;
        ScenarioReport[] budgetRows=new ScenarioReport[0];
        void UpdateDisplays(long now) {
            if (quitting) return;
            var quota=Quota.Newer(remote,data.LocalQuota);
            if (quota!=null && quota!=budgetQuota && !firstScan && !data.Scanning &&
                data.Unreadable==0 && data.BadLines==0 && failure==null) {
                budgetQuota=quota;
                bool front=DesktopLink.InFront();
                alerts.ObserveLimit(quota,now*1000,front);
                budgetRows=ScenarioReport.All(quota,data.Quotas,now);
                limitsKey=null;
                foreach (var result in budgetRows)
                    alerts.ObserveBudget(result,quota.Plan,now*1000,front);
            }
            UpdateTray(now);
            if (Win.IsVisible) Render(now);
            if (inspector!=null && inspector.Win.IsVisible) SetInspector(now);
        }
        void CheckUsage(long stamp,bool front) {
            var checks=Attribution.Detect(data,stamp,prefs);
            lastCheck=stamp/1000;
            alerts.ObservePressure(checks,stamp,desktop,front);
            FlowBadge(checks);
        }
        async void Scan(string[] paths) {
            try {
                Action<Snapshot> progress=null;
                if (firstScan) progress=s=>Win.Dispatcher.BeginInvoke(new Action(()=>{
                    if (firstScan) { data=s; UpdateDisplays(Clock.Now); }
                }));
                var next=await Task.Run(()=>paths==null?index.Scan(progress):index.Changed(paths));
                if(quitting) return;
                bool changed=next!=data || failure!=null;
                data=next;
                firstScan=false; failure=null;
                if (changed && !quitting) {
                    long stamp=Millis;
                    bool front=DesktopLink.InFront();
                    alerts.Observe(data,stamp,desktop,front);
                    if (data.BadLines==0 && data.Unreadable==0 && !data.Scanning) CheckUsage(stamp,front);
                    else FlowBadge(new List<Pressure>());
                }
                if (changed && !locked && !suspended) UpdateDisplays(Clock.Now);
            } catch (Exception ex) {
                failure="索引失败 · "+ex.GetType().Name;
                Ui.Log(failure);
            } finally { scanning=false; }
        }
        async void Query() {
            try {
                var reply=await Task.Run(()=>AccountClient.Read(true,traffic));
                if(offline || quitting) return;
                account=reply;
                if (account.Limit!=null) {
                    remote=account.Limit;
                    try {
                        Directory.CreateDirectory(Locations.Data);
                        File.WriteAllText(quotaCache,Json.Codec.Serialize(remote));
                    } catch (Exception) {}
                }
            } finally {
                busy=false; limitsKey=null;
                UpdateDisplays(Clock.Now);
            }
        }
        public void SetPreview(Snapshot s,Account acct,long stamp) {
            data=s; account=acct; remote=acct==null?null:acct.Limit;
            budgetQuota=Quota.Newer(remote,s.LocalQuota);
            budgetRows=ScenarioReport.All(budgetQuota,s.Quotas,stamp);
            FlowBadge(Attribution.Detect(s,stamp*1000));
            limitsKey=null;
            Render(stamp);
        }
        static string Percent(Limit w,long now) {
            return w==null || w.Expired(now)?"—":w.Remaining.ToString("0.#",Ui.En)+"%";
        }
        void UpdateTray(long now) {
            if (tray==null) return;
            var quota=Quota.Newer(remote,data.LocalQuota);
            var w=TaskbarBand.Select(quota,now);
            var task=Win.TaskbarItemInfo;
            task.ProgressValue=w==null?0:w.Remaining/100;
            task.ProgressState=!bandEnabled || w==null?TaskbarItemProgressState.None:
                w.Remaining<=5?TaskbarItemProgressState.Error:w.Remaining<=15?TaskbarItemProgressState.Paused:TaskbarItemProgressState.Normal;
            if (band!=null && bandEnabled) {
                band.HideInFullscreen=smart.HideInFullscreen;
                var focus=FocusInfo.Resolve(data,now,desktop,selected);
                var waiting=PendingConfirmation(now,focus.Thread);
                int running=data.Threads.Values.Count(t=>t.Root==t.Id && !t.Archived && t.Live.Active(now));
                var live=focus.Thread==null?new ThreadLive():focus.Thread.Live;
                var date=Clock.Local(now).Date;var monday=Clock.Monday(date);
                var metric=DesktopMetric.Read(smart.Band,live,data.Files==0?null:data.Between(date,date.AddDays(1)),
                    data.Files==0?null:data.Between(monday,monday.AddDays(7)),Snapshot.Speed(data.Recent,now,seconds),seconds,running);
                band.Update(quota,focus.Thread,running,now,alerts.Highlight,alerts.Unread,smart.Mode,metric,waiting);
                task.Description=band.Summary;
            } else task.Description="Codex Pulse";
            string value="Codex Pulse  ·  剩余 "+Percent(w,now)+"  ·  "+Ui.Speed(Snapshot.Speed(data.Recent,now,seconds))+" tok/s";
            if (tray.Text!=value) tray.Text=value;
        }
        void Render(long now) {
            RenderBell();
            var today=Clock.Local(now).Date;
            var monday=Clock.Monday(today);
            var day=data.Between(today,today.AddDays(1));
            var week=data.Between(monday,monday.AddDays(7));
            string speed=Ui.Speed(Snapshot.Speed(data.Recent,now,seconds));
            Win.Text("SpeedLabel").Text="  ·  "+seconds+" 秒均值";
            RenderFocus(now);
            Win.Text("Speed").Text=data.Files==0?"—":speed;
            Win.Text("Speed").FontSize=speed.Length>5?29:38;
            Win.Text("Today").Text=data.Files==0?"—":Ui.Short(day.Total);
            Win.Text("Week").Text=data.Files==0?"—":Ui.Short(week.Total);
            Metrics(now,day,week);
            Win.El<StackPanel>("TodayArea").ToolTip=today.ToString("yyyy/MM/dd",Ui.En)+"\n"+Ui.Tip(day);
            Win.El<StackPanel>("WeekArea").ToolTip=monday.ToString("MM/dd",Ui.En)+" — "+monday.AddDays(6).ToString("MM/dd",Ui.En)+"\n"+Ui.Tip(week);
            bool querying=busy && !offline;
            Win.Btn("Refresh").IsEnabled=!querying;
            Win.Btn("Refresh").ToolTip=querying?"正在查询额度…":offline?"刷新本机记录":"刷新账户额度与本机用量";
            var quota=Quota.Newer(remote,data.LocalQuota);
            DrawLimits(quota,now);
            if (!folded) {Curve(data.Curve(now,seconds)); Bars(today);}
            bool issue=failure!=null || data.Unreadable+data.BadLines>0;
            string status=failure??(data.Scanning?(data.Target>0?"索引中  "+data.Files+" / "+data.Target:"正在读取本机记录…"):
                issue?"部分数据不可读":data.Files==0?"等待本机会话":querying?"正在同步账户…":
                day.Requests+" 次记录  ·  本机今日");
            Win.Text("Status").Text=status;
            Win.El<System.Windows.Shapes.Ellipse>("Dot").Fill=issue?Ui.Hex("#FFBC67"):Ui.Color(data.Scanning?"Blue":"Mint");
            string info=status+"\n已读取 "+data.Files+" 个文件 · "+data.Unreadable+" 个不可读 · "+data.BadLines+" 行异常"+
                (data.Warning==null?"":"\n"+data.Warning)+"\n"+QuotaTip(quota,now);
            if (band!=null && bandEnabled) info+="\n任务栏  "+band.Placement+"\n"+band.Summary;
            if (Win.IsVisible) info+="\n悬浮窗位置  "+Math.Round(Win.Left)+", "+Math.Round(Win.Top)+"  ·  缩放 "+smart.Scale+"%";
            Win.El<StackPanel>("StatusBlock").ToolTip=info;
            System.Windows.Automation.AutomationProperties.SetHelpText(Win.Text("Status"),info);
            Win.El<Grid>("Mini").ToolTip=Win.Text("FocusTitle").Text+" · "+Win.Text("FocusSource").Text+"\n"+info+"\n"+Win.Text("MiniSpeed").ToolTip+"\n双击展开，右键设置";
        }
        string QuotaTip(Quota q,long now) {
            string s=q==null?"暂无额度数据":q.Source+" · "+Clock.Local(q.Time).ToString("MM/dd HH:mm:ss",Ui.En)+" 更新";
            if (q!=null && !string.IsNullOrEmpty(q.Plan)) s+=" · "+q.Plan;
            if (q!=null) foreach (var w in q.Windows) s+="\n"+w.Label()+"剩余 "+Percent(w,now)+
                (w.Reset<=0?"":" · "+Clock.Local(w.Reset).ToString("yyyy/MM/dd HH:mm",Ui.En)+" 重置");
            if (offline) s+="\n仅本机模式";
            else if (account!=null && account.Error!=null) s+="\n"+account.Error+"，使用最近的可用记录";
            return s;
        }
        void DrawLimits(Quota q,long now) {
            string tip=QuotaTip(q,now);
            string key=tip+busy+(q!=null && now-q.Time>600)+string.Join(",",Forecast.All(q,now).Select(f=>f.Status))+
                String.Join(",",budgetRows.Select(r=>r.BudgetEnd>now));
            if (limitsKey==key) return;
            limitsKey=key;
            var panel=Win.El<StackPanel>("Limits");
            panel.Children.Clear();
            Win.El<Border>("LimitBox").ToolTip=tip+"\n点击查看额度预测与剩余预算";
            Win.El<StackPanel>("MiniLimitArea").ToolTip=tip;
            var compact=TaskbarBand.Select(q,now);
            Win.Text("MiniLabel").Text=compact==null || compact.Minutes<=0?"额度剩余":compact.Label()+"剩余";
            Win.Text("MiniLimit").Text=TaskbarBand.QuotaLabel(compact,now);
            Win.Text("MiniLimit").Foreground=compact==null || now-q.Time>600?Ui.Color("Quiet"):
                Ui.Color(compact.Remaining<=15?"Amber":"Mint");
            if (q==null || q.Windows.Count==0) {
                panel.Children.Add(Ui.Label("额度剩余    —",15,"Ink"));
                panel.Children.Add(Ui.Label(offline?"仅本机监控 · 等待日志中的额度快照":
                    busy?"正在查询 Codex 账户…":"暂无有效额度 · 可点击刷新重试",12,"Quiet"));
                return;
            }
            foreach (var w in q.Windows) {
                bool expired=w.Expired(now), stale=now-q.Time>600;
                Brush tint=expired||stale?Ui.Color("Muted"):w.Remaining<=15?Ui.Hex("#FFBC67"):Ui.Color("Mint");
                var row=new DockPanel { Margin=new Thickness(0,panel.Children.Count==0?0:10,0,5) };
                var label=Ui.Label(w.Label()+"额度剩余",13,"Ink");
                DockPanel.SetDock(label,Dock.Left);
                row.Children.Add(label);
                var number=Ui.Label(Percent(w,now),21,"Mint");
                number.FontFamily=new FontFamily("Segoe UI Semibold");
                number.HorizontalAlignment=HorizontalAlignment.Right; number.Foreground=tint;
                DockPanel.SetDock(number,Dock.Right);
                row.Children.Add(number);
                var forecast=Forecast.Calculate(q,w,now);
                var budget=budgetRows.FirstOrDefault(r=>r.Minutes==w.Minutes && r.Reset==w.Reset);
                if (q==budgetQuota && !expired && !forecast.Stale && budget!=null && budget.Over && budget.BudgetEnd>now) {
                    var flag=Ui.Label("超预算 "+(budget.Spent-budget.Budget).Value.ToString("0.#",Ui.En)+" 个百分点",11,"Amber");
                    flag.HorizontalAlignment=HorizontalAlignment.Center;
                    flag.ToolTip=(budget.Unit=="日"?"当日":"本小时")+"预算 "+InsightText.Percent(budget.Budget)+
                        "  ·  已用 "+InsightText.Percent(budget.Spent)+"\n"+InsightText.Time(budget.BudgetStart)+" 起算，单击查看情景预测";
                    row.Children.Add(flag);
                }
                panel.Children.Add(row);
                var bar=new Border { CornerRadius=new CornerRadius(3), Background=Ui.Hex("#35404F"),Height=6 };
                var fill=new Border { CornerRadius=new CornerRadius(3), Background=tint,HorizontalAlignment=HorizontalAlignment.Left };
                bar.SizeChanged+=(s,e)=>fill.Width=expired?0:e.NewSize.Width*w.Remaining/100;
                bar.Child=fill;panel.Children.Add(bar);
                var note=new Grid { Margin=new Thickness(0,7,0,0) };
                string left=expired?"已到重置时间 · 待刷新":w.Reset>0?Clock.Local(w.Reset).ToString("MM/dd HH:mm",Ui.En)+" 重置":"未提供重置时间";
                note.Children.Add(Ui.Label(left,11,"Quiet"));
                string stamp=Clock.Local(q.Time).ToString(stale?"MM/dd HH:mm":"HH:mm:ss",Ui.En);
                var src=Ui.Label(stale?"快照 "+stamp:(q.Source=="账户接口"?"账户 ":"记录 ")+stamp,11,"Muted");
                src.HorizontalAlignment=HorizontalAlignment.Right;note.Children.Add(src);
                panel.Children.Add(note);
                var pace=Ui.Label(InsightText.Short(forecast)+"   ›",11,forecast.EmptyAt.HasValue?"Quiet":"Blue");
                if (forecast.EmptyAt.HasValue) pace.Foreground=Ui.Hex("#FFBC67");
                pace.Margin=new Thickness(0,4,0,0);
                panel.Children.Add(pace);
            }
        }
        double flatWidth,flatHeight;
        void Curve(double[] series) {
            var canvas=Win.El<Canvas>("Spark");
            double width=canvas.ActualWidth,height=canvas.ActualHeight;
            if (width<1 || height<1) return;
            if(series.All(s=>s==0) && flatWidth==width && flatHeight==height && canvas.Children.Count>0) return;
            flatWidth=series.All(s=>s==0)?width:0;flatHeight=height;
            canvas.Children.Clear();
            double peak=Math.Max(1,series.Max()*1.09);
            for (int i=0;i<3;i++) {
                double y=2+(height-5)*i/2;
                canvas.Children.Add(new Line {X1=0,Y1=y,X2=width,Y2=y,Stroke=Ui.Color("Stroke"),StrokeThickness=1,
                    StrokeDashArray=new DoubleCollection {3,4}});
            }
            var points=new PointCollection();
            double right=width-4;
            for (int i=0;i<series.Length;i++) points.Add(new Point(i*right/(series.Length-1),height-4-(height-6)*series[i]/peak));
            var area=points.Clone();
            area.Add(new Point(right,height));area.Add(new Point(0,height));
            canvas.Children.Add(new Polygon { Points=area, Fill=new LinearGradientBrush(System.Windows.Media.Color.FromArgb(105,72,221,175),
                System.Windows.Media.Color.FromArgb(0,72,221,175),90) });
            canvas.Children.Add(new Polyline { Points=points,Stroke=Accent,StrokeThickness=1.8, StrokeLineJoin=PenLineJoin.Round });
            var dot=new Ellipse { Fill=Accent,Width=6,Height=6 };
            Canvas.SetLeft(dot,right-3); Canvas.SetTop(dot,points[points.Count-1].Y-3);canvas.Children.Add(dot);
        }
        void Bars(DateTime today) {
            var panel=Win.El<UniformGrid>("Bars");
            var week=Enumerable.Range(-6,7).Select(i=>today.AddDays(i)).ToList();
            var amounts=week.Select(d=>data.Between(d,d.AddDays(1))).ToArray();
            string key=today.Ticks+"-"+string.Join("-",amounts.Select(x=>x.Total));
            if (key==barKey) return;
            barKey=key; panel.Children.Clear();
            long peak=Math.Max(1,amounts.Max(x=>x.Total));
            for (int i=0; i<7; i++) {
                DateTime date=week[i];
                Usage amount=amounts[i];
                var cell=new Grid { Background=Brushes.Transparent, Cursor=Cursors.Hand,
                    ToolTip=date.ToString("yyyy/MM/dd",Ui.En)+"\n"+Ui.Tip(amount)+"\n点击查看当天各会话" };
                var column=new Border { VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,0,22), Width=24,
                    Height=amount.Total==0?2:Math.Max(4,52.0*amount.Total/peak),
                    CornerRadius=new CornerRadius(4,4,2,2), Background=amount.Total==0?Ui.Color("Stroke"):i==6?Accent:Ui.Hex("#577598") };
                var label=Ui.Label(i==6?"今天":barNames[(int)date.DayOfWeek],11,i==6?"Mint":"Muted");
                label.HorizontalAlignment=HorizontalAlignment.Center;label.VerticalAlignment=VerticalAlignment.Bottom;
                cell.MouseEnter+=(s,e)=>column.Opacity=0.66;
                cell.MouseLeave+=(s,e)=>column.Opacity=1;
                cell.MouseLeftButtonUp+=(s,e)=>ShowInspector("Day",date);
                cell.Children.Add(column);cell.Children.Add(label);panel.Children.Add(cell);
            }
        }
    }
}
