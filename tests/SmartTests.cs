using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Pulse {
    internal partial class Tests {
        const long FlowEnd=1798633800000L;
        static Sample UsageAt(long stamp,string key,long input,long cached,long output,string turn="one",string model="codex") {
            return new Sample {At=stamp/1000, AtMs=stamp,Key=key,TurnId=turn,Model=model,
                Count=new Usage { Input=input,Cached=cached,Output=output,Total=input+output,Requests=1 }};
        }
        static TurnReading TestTurn(long now) {
            return new TurnReading {HasStart=true,TurnId="one",StartedMs=now-60000,UpdatedMs=now-1500,
                SampleMs=now-1500,ModelMs=46000,MeasuredOutput=2300,Output=2300,Responses=3,Phase="生成中"};
        }
        static Snapshot FlowSet(long now) {
            var a=new FileState {Id="main",Root="main",Project="核心项目",ProjectKey="AAA"};
            var b=new FileState {Id="agent",Root="main",Project="外部目录",ProjectKey="BBB"};
            var c=new FileState {Id="review",Root="main",ProjectKey="AAA",Model="codex-auto-review"};
            var d=new FileState {Id="side",Root="side",Project="文档工具",ProjectKey="BBB"};
            for (int k=0;k<6;k++) a.Events.Add(UsageAt(now-600000L-k*600000,"base"+k,10000,9000,500,"before"));
            a.Events.Add(UsageAt(now-4200000,"exclusive",900000,0,10));
            a.Events.Add(UsageAt(now-540000,"early",40000,20200,90));
            a.Events.Add(UsageAt(now-481000,"early2",40000,20200,150));
            a.Events.Add(UsageAt(now-450000,"summary",40000,23000,20));
            a.Tracking.History.Events.Add(new Compression{AtMs=now-450000,BeforeMs=now-481000,ResponseId="summary"});
            a.Events.Add(UsageAt(now-420000,"later",50000,18000,100));
            a.Events.Add(UsageAt(now-360000,"later2",50000,18000,130));
            a.Events.Add(UsageAt(now-300000,"edge",50000,18000,50));
            a.Events.Add(UsageAt(now,"now",50000,18000,50));
            a.Events.Add(UsageAt(now+1,"future",600000,18000,50));
            a.Tracking.Turn=TestTurn(now);
            a.Tracking.Turn.StartedMs=now-560000;
            a.Tracking.Trace=new TurnTrace {Model="codex"};
            a.Tracking.Activity=now;
            a.Tracking.Context=106000;a.Tracking.Window=250000;a.Tracking.ContextSource="上下文快照";
            b.Events.Add(UsageAt(now-180000,"a",50000,49000,1600,"worker"));
            c.Events.Add(UsageAt(now-170000,"c",25000,24000,30,"review","codex-auto-review"));
            foreach(var f in new[]{b,c}) {
                f.Tracking.Finished.Add(new TurnTrace {Reading=new TurnReading {HasStart=true,StartedMs=now-200000,
                    EndedMs=now-90000,UpdatedMs=now-90000,TurnId=f.Events[0].TurnId,Phase="已完成"}});
            }
            d.Events.Add(UsageAt(now-300001,"d",5200,5000,1200,null));
            d.Events.Add(UsageAt(now-300001,"c",25000,100,30));
            return Snapshot.Build(new[]{a,b,c,d},new Dictionary<string,string>{{"main","本机用量统计"},{"side","文档构建"}},now/1000);
        }

        static void SmartChecks() {
            long now=FlowEnd;
            var thread=new ThreadStats {Id="x",Root="x"};
            var t=thread.Live.Turn=TestTurn(now);
            Func<SpeedSignal> read=()=>SpeedSignal.Read(thread,now);
            Check(read().Level=="高" && read().Value==50 && read().Source=="raw","strong complete speed reading");
            t.ModelMs=10000;t.Output=t.MeasuredOutput=20000;t.StartedMs=now-600000;t.EndedMs=now;
            Check(read().Level=="低" && read().Raw==2000 && Math.Abs(read().Value.Value-100.0/3)<.00001 &&
                read().Reason.Contains("10%"),"known sparse generation timestamps use whole turn");
            Check(SpeedSignal.Read(thread,now,"raw").Value==2000,"manual raw keeps diagnostic value");
            t=thread.Live.Turn=TestTurn(now);
            t.Fallbacks=1;
            thread.Append(UsageAt(now-30000,"boundary",1,0,19500),now/1000);
            thread.Append(UsageAt(now-28000,"oldTurn",1,0,9000,"old"),now/1000);
            thread.Append(UsageAt(now-11000,"inside",1,0,120),now/1000);
            thread.Append(UsageAt(now+1,"later",1,0,15000),now/1000);
            Check(read().Source=="whole" && read().Samples==1,"one recent output cannot establish cadence");
            thread.Append(UsageAt(now,"justIn",1,0,60),now/1000);
            Check(read().Source=="rolling" && read().Level=="中" && read().Value==6 && read().Samples==2,"rolling excludes previous turn and future");
            t.Fallbacks=0;t.MeasuredOutput=100;
            Check(read().Source=="whole" && read().Level=="低","poor pairing fallback");
            t.MeasuredOutput=2300;t.ModelMs=5500;
            Check(read().Source=="whole","implausible raw speed");
            t.ModelMs=46000;t.SampleMs=now-32000;
            Check(read().Source=="whole" && read().Reason.Contains("30"),"age drops confidence");
            t.SampleMs=now-5000;t.Pending=2;thread.Live.ToolSince=now-34000;
            Check(read().Time=="00:34" && read().Pending==2 && !read().Value.HasValue && read().Source=="tools","pending switches to active stopwatch");
            t.Phase="等待确认";thread.Live.WaitAt=now-4000;
            Check(SpeedSignal.Read(thread,now,"raw").Source=="wait" && read().Time=="00:04","permission precedes raw and tools");
            t.UpdatedMs=now-900000;
            Check(!read().Timer && !read().Value.HasValue && read().Source=="waiting","stale hides timer and rates");
            t=thread.Live.Turn=TestTurn(now);t.Output=0;t.MeasuredOutput=0;
            Check(!read().Value.HasValue && read().Source=="waiting","no first sample");
            t=thread.Live.Turn=TestTurn(now);t.Output=t.MeasuredOutput=120000;
            Check(!read().Value.HasValue && read().Reason.Contains("整轮读数"),"hide extreme gross number in auto mode");
            t=thread.Live.Turn=TestTurn(now);t.Phase="压缩上下文";
            Check(!read().Timer && read().Caption=="压缩后待采样" && !read().Value.HasValue,"compression completion is not a timer start");
            var f=new FileState{Id="live",Root="live"};
            Action<int,string,object> log=(n,k,v)=>Rollout.Apply(f,Json.Parse(Envelope(now/1000+n,k,v)));
            log(0,"event_msg",new{type="task_started",turn_id="t"});
            log(3,"response_item",new{type="function_call",name="run",call_id="A"});
            log(6,"response_item",new{type="custom_tool_call",name="run2",call_id="B"});
            var frozen=f.Tracking.Freeze();
            log(9,"response_item",new{type="function_call_output",call_id="A"});
            Check(frozen.ToolSince==now+3000 && frozen.Turn.Pending==2 &&
                f.Tracking.Freeze().ToolSince==now+6000 && f.Tracking.Turn.Pending==1,"longest active tool and immutable snapshot");
            log(10,"response_item",new{type="custom_tool_call_output",call_id="B"});
            log(11,"response_item",new{type="function_call",name="request_user_input_async",call_id="C"});
            Check(f.Tracking.WaitAt==0 && f.Tracking.QuestionAt==now+11000,"non-blocking async question");
            log(12,"event_msg",new{type="exec_approval_request",call_id="Q"});
            Check(f.Tracking.Freeze().WaitAt==now+12000,"approval timestamp");
            log(14,"event_msg",new{type="approval_resolved",call_id="Q"});
            Check(f.Tracking.WaitAt==0 && f.Tracking.Turn.Pending==1,"approval returns to running task");
            var g=new SmartSettings {Scale=115,Alpha=65,Mode="rolling",Monitor="screen",SlotB="fresh",Shortcut=true};
            var shell=new System.Drawing.Rectangle(0,1032,1920,48);
            Check(TaskbarSpace.WhyHidden(true,true,false,shell).Contains("全屏") &&
                TaskbarSpace.WhyHidden(true,false,false,shell)==null,"fullscreen suppression follows setting");
            Check(TaskbarSpace.WhyHidden(true,false,true,System.Drawing.Rectangle.Empty).Contains("自动隐藏") &&
                TaskbarSpace.WhyHidden(false,true,true,shell)==null,"auto-hide remains independent");
            var monitor=new Rect(-1920,-240,1920,1050);
            g.Spots["screen"]=SavedSpot.From(monitor,new Rect(-413,100,400,400),14);
            var p=SmartSettings.Load(Json.Parse(Json.Codec.Serialize(g)));
            Check(p.Scale==115 && p.Alpha==65 && p.Mode=="rolling" && p.SlotB=="fresh" && p.Shortcut,"all settings persist");
            Check(p.Spots["screen"].Place(monitor,new Size(330,90)).X==-330,"right snap on negative screen with new size");
            var low=SavedSpot.From(monitor,new Rect(-1918,719,330,90),14);
            Check(low.Place(monitor,new Size(330,510))==new Point(-1920,300),"bottom anchor stays while expanding");
            var initial=new Rect(0,0,2560,1392);
            var before=new Size(362,586);
            var after=new Size(362,666);
            var location=SavedSpot.From(initial,new Rect(2179,82,362,586),0);
            Check(location.Layout(initial,before,false)==new Point(2179,82) &&
                location.Layout(initial,after,false)==new Point(2179,82),"loading quota does not move the desktop window");
            Check(location.Layout(initial,new Size(362,100),true).Y>82 &&
                location.Layout(initial,after,false).Y==82,"compact preview does not mutate normal anchor");
            Check(low.Layout(monitor,new Size(330,300),false).Y==510 &&
                low.Layout(monitor,new Size(330,500),false).Y==310,"docked window follows bottom edge after card refresh");
            var bad=SmartSettings.Load(Json.Parse(@"{""Mode"":""none"",""Scale"":900,""Band"":""dupe"",""Alpha"":0}"));
            Check(bad.Mode=="auto" && bad.Scale==100 && bad.Alpha==100 && bad.Band=="context","preferences validated");
            var fly=new FlyoutState();
            fly.Select(false,now);
            fly.Tick(now+120001,false,false,false,g);
            Check(fly.Small && !fly.Mini && fly.Idle,"idle temporarily shrinks");
            fly.Tick(now+121000,true,false,false,g);
            fly.Tick(now+121420,true,false,false,g);
            Check(!fly.Small && fly.Preview,"hover delay expands");
            fly.Tick(now+121910,false,false,false,g);fly.Tick(now+122570,false,false,false,g);
            Check(fly.Small && !fly.Preview,"leaving reverts idle collapse");
            fly.Tick(now+123000,false,false,true,g);
            Check(!fly.Small && !fly.Idle,"resume automatically expands idle");
            fly.Select(true,now);
            fly.Tick(now+123100,true,true,true,g);fly.Tick(now+124000,true,true,true,g);
            Check(fly.Small && fly.Mini,"do not expand while dragging");
            var data=FlowSet(now);
            var a=Attribution.Build(data,now,10);
            var project=a.Projects.First();
            var main=project.Rows.Single();
            Check(a.Projects.Count==2 && a.Sessions==2 && a.Turns==4 && a.Count.Requests==10 && data.Duplicates==1,"time bounds, missing turn, deduplication");
            Check(project.Id=="AAA" && main.Children.Total==76630 && main.Reviews.Total==25030 &&
                project.Count.Total==main.Rows.Sum(x=>x.Count.Total),"child project inherits root and auto-review counted once");
            Check(main.MaxParallel==2 && a.MaxParallel==2 && main.ChildCount==2,"timed overlap not inferred from tokens");
            Check(a.Bins.Count==12 && a.Bins[11].Count.Requests==3 && a.Bins[10].Count.Requests==7,"adjacent bucket boundaries");
            Check(a.Compactions==1 && project.Comparisons.Single().After.Requests==4 &&
                project.Comparisons[0].Before.Requests==5 && project.Comparisons[0].After.Input==200000,"exclude summarizer and future requests");
            Check(Math.Abs(project.PostDifference.Value-(128000-(39600+3000)*4/5))<.01,"post comparison scales by observation count");
            var alarm=a.Checks.First();
            Check(alarm.Recent.Uncached==186600 && alarm.Prior.Uncached==6000 && alarm.Ratio==186.6 && alarm.Spike &&
                alarm.CacheDrop && alarm.LowOutput,"three signals and normalized prior window");
            Check(!a.Checks.Last().Alert && !a.Checks.Last().Baseline,"insufficient baseline");
            var hub=new NoticeHub(now-5000);
            hub.ObservePressure(a.Checks,now,null,false);
            Check(hub.Items.Count==0,"no startup anomaly bursts");
            hub.ObservePressure(new List<Pressure>(),now+1000,null,false);
            alarm.LatestMs=now+2000;
            hub.ObservePressure(a.Checks,now+2000,null,false);hub.ObservePressure(a.Checks,now+2001,null,false);
            Check(hub.Unread==1 && hub.Items.Single().Anomaly && hub.Items.Single().ProjectId=="AAA","notify new crossing once");
            hub.ObservePressure(new List<Pressure>(),now+3000,null,false);alarm.LatestMs=now+6000;
            hub.ObservePressure(a.Checks,now+6000,null,false);
            Check(hub.Items.Count==1,"project cooldown");
            hub.ObservePressure(new List<Pressure>(),now+1900000,null,false);
            alarm.LatestMs=now+1901000;hub.ObservePressure(a.Checks,now+1901000,"main",true);
            Check(hub.Items.Count==2 && hub.Items[0].Quiet,"background preference on anomalies");
            var delayed=new NoticeHub(now-10000);
            delayed.ObservePressure(new List<Pressure>(),now+1000,null,false);
            delayed.ObservePressure(Attribution.Detect(data,now),now+1500,null,false);
            Check(delayed.Items.Count==1,"newly written prior sample triggers crossing within freshness limit");
            Console.WriteLine("Passed "+checks+" checks through smart widget, attribution and speed.");
        }

        static void SmartLayout() {
            long now=FlowEnd/1000;
            var data=FlowSet(FlowEnd);
            var w=new Widget(true);
            var menu=w.TestSmartMenu();
            Check(menu.HasItems,"settings submenu has an initial child");
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent,menu));
            Check(menu.Items.Count>=11 && ((MenuItem)menu.Items[0]).Items.Count==4 &&
                ((MenuItem)menu.Items[1]).Items.Count==7 && ((MenuItem)menu.Items[2]).Items.Count==7 &&
                ((MenuItem)menu.Items[3]).Items.Count==7,"settings include speed, displays and hotkey");
            var t=data.Threads["main"];
            t.Live.Turn.Phase="工具执行中";t.Live.Turn.Pending=3;t.Live.ToolSince=FlowEnd-126000;
            w.smart.SlotA="machine";w.smart.SlotB="fresh";
            w.SetPreview(data,null,now);
            Check(w.Win.Text("GenSpeed").Text=="02:06" && w.Win.Text("MiniSpeed").Text=="02:06" &&
                w.Win.Text("MiniBLabel").Text=="非缓存","compact status and metric preferences");
            var band=new TaskbarBand(()=>{},null);
            var quota=new Quota {Source="会话记录",Time=now,Windows=new List<Limit>{new Limit{Minutes=300,Remaining=78.5,Reset=now+3600}}};
            band.Draw(quota,t,1,now);
            Check(band.Win.Text("BandSpeed").Text=="02:06" && band.Win.Text("BandState").Text.Contains("3"),"taskbar active tools");
            Ui.SaveImage(band.Win,"build/smart-tools.png");
            t.Live.Turn.Phase="等待确认";t.Live.WaitAt=FlowEnd-7000;
            band.Draw(quota,t,1,now,new Notice {Kind="已完成"},1);
            Check(band.Win.Text("BandSpeed").Text=="00:07" && band.Win.Text("BandState").Text.Contains("确认"),"approval overrides badge");
            Ui.SaveImage(band.Win,"build/smart-wait.png");
            w.SetPreview(data,new Account {Limit=quota},now);w.Fold(true);
            Check(w.Win.Btn("MiniLive").Content.ToString().Contains("确认"),"mini click target");
            Ui.SaveImage(w.Win,"build/smart-mini.png");
            w.smart.Scale=130;w.TestAppearance();
            Ui.SaveImage(w.Win,"build/smart-zoom.png");
            Check(Math.Abs(w.Win.Width-470.6)<.01,"large text size scales board width");
            var hub=new NoticeHub(FlowEnd-10000);
            hub.ObservePressure(new List<Pressure>(),FlowEnd-1000,null,false);
            hub.ObservePressure(Attribution.Detect(data,FlowEnd),FlowEnd,null,false);
            var panel=new Inspector(()=>{},null,null,hub);
            var win=panel.Win;
            panel.Set(data,now,null,false);
            Action<string> click=name=>win.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            click("AttributionTab");click("Flow10");
            var list=win.El<ListBox>("FlowRows");
            Check(list.Items.Count==2 && win.Text("FlowFlag").Text=="非缓存突增","project attribution and anomaly");
            Ui.SaveImage(win,"build/smart-attribution.png");
            click("FlowPeak");
            Check(win.Text("FlowHeading").Text.Contains("回看 5") && win.Btn("FlowLive").IsEnabled,"peak drill freezes chart");
            var interval=win.Text("FlowRange").Text;
            panel.Set(data,now+300,null,false);
            Check(interval==win.Text("FlowRange").Text,"peak stays selected");
            click("FlowLive");click("Flow10");click("FlowOpen");click("FlowOpen");
            Check(list.Items.Count==3 && win.Text("FlowColumn").Text.Contains("轮次"),"project to thread and turn");
            Ui.SaveImage(win,"build/smart-turns.png");
            click("FlowOpen");
            Check(win.El<Grid>("Review").IsVisible || win.El<Grid>("Review").Visibility==Visibility.Visible,"turn drill goes to review");
            click("AttributionTab");click("FlowBack");click("FlowBack");
            click("FlowMetric");
            Check(win.Btn("FlowMetric").Content.ToString().Contains("总"),"sortable chart and rows");
            click("AlertsTab");click("ReviewNotice");
            Check(win.Text("FlowHeading").Text=="回看 10 分钟" && win.Text("FlowPath").Text.Contains("核心项目") &&
                hub.Unread==0 && win.El<Grid>("Attribution").Visibility==Visibility.Visible,"anomaly deep-link replays correct project and timestamp");
            click("FlowLive");
            panel.Set(new Snapshot(),now+18000,null,false);
            Check(list.Items.Count==0 && !win.Btn("FlowOpen").IsEnabled && !win.Btn("FlowPeak").IsEnabled,"safe empty view");
        }
        static void LiveSmart() {
            var app=new Application();app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            var data=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p4cache")).Scan();
            string id=Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
            var current=data.Threads[id];
            var groups=new Projects(data);
            string key=groups.ThreadKeys[id];
            int n=0;
            foreach (var project in groups.All) {
                string label=project.Id==key?"当前项目":"本地项目 "+(++n).ToString("00");
                foreach(var thread in project.Threads) {
                    thread.Project=label;
                    thread.Name=thread.Id==id?"Codex Pulse  ·  本次会话":thread.Id==thread.Root?"本地主会话":"子会话";
                }
            }
            long now=Clock.Now-1,at=now*1000;
            var a=Attribution.Build(data,at,15);
            var all=data.Threads.Values.SelectMany(x=>x.Samples).Where(x=>x.Ms>at-900000 && x.Ms<=at).ToArray();
            Check(all.Sum(x=>x.Count.Total)==a.Count.Total && a.Projects.Sum(x=>x.Count.Total)==a.Count.Total,"actual aggregate");
            var row=a.Projects.Single(x=>x.Id==key).Rows.Single(x=>x.Id==id);
            Check(row.Count.Total-row.Children.Total==current.Samples.Where(x=>x.Ms>at-900000 && x.Ms<=at).Sum(x=>x.Count.Total),"current exclusive usage");
            var raw=SpeedSignal.Read(current,at);
            var band=new TaskbarBand(()=>{},null);
            band.Draw(data.LocalQuota,current,1,now);
            var board=new Widget(true);board.SelectPreview(id);board.SetPreview(data,null,now);
            Ui.SaveImage(board.Win,"build/actual-smart.png");
            board.SetPreview(data,null,now);Ui.SaveImage(board.Win,"build/actual-smart.png");
            board.Fold(true);Ui.SaveImage(board.Win,"build/actual-mini.png");
            Ui.SaveImage(band.Win,"build/actual-band.png");
            Check(board.Win.Text("MiniSpeed").Text==board.Win.Text("GenSpeed").Text,"dashboard and compact widget agree");
            var panel=new Inspector(()=>{});
            var w=panel.Win;
            panel.Set(data,now,null,false,30,null,id);
            panel.ShowAttribution(at);
            Action<string> click=name=>w.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var list=w.El<ListBox>("FlowRows");
            click("Flow15");
            Check(list.Items.Count>0 && w.El<UniformGrid>("FlowBins").Children.Count==12,"real chart ready");
            Ui.SaveImage(w,"build/actual-attribution.png");
            list.SelectedItem=list.Items.Cast<FlowEntry>().Single(x=>x.Row.Id==key);
            click("FlowOpen");
            list.SelectedItem=list.Items.Cast<FlowEntry>().Single(x=>x.Row.Id==id);
            click("FlowOpen");
            Check(list.Items.Cast<FlowEntry>().Sum(x=>x.Row.Count.Total)==row.Count.Total,"live turn list");
            Ui.SaveImage(w,"build/actual-turns.png");
            var trace=list.Items.Cast<FlowEntry>().First(x=>x.Row.ThreadId==id && x.Row.Trace);
            list.SelectedItem=trace;
            click("FlowOpen");
            Check(w.Text("TurnHeading").ToolTip.ToString().Contains(trace.Row.TurnId),"real turn target");
            panel.ShowLive();Ui.SaveImage(w,"build/actual-speed.png");
            var mark=w.El<ListBox>("LiveRows").SelectedItem as LiveEntry;
            Check(mark.Data.Id==id && mark.Signal.Source==raw.Source,"lock and speed fallback match");
            Check(board.Win.Text("GenSpeed").Text==raw.Number && band.Win.Text("BandSpeed").Text.StartsWith(raw.Number) &&
                mark.Signal.Number==raw.Number,"same visible reading at the same instant");
            Console.WriteLine("Live WPF "+Clock.Local(now).ToString("s")+" checks "+checks+" files "+data.Files+
                " | 15m "+a.Count.Requests+" requests / "+a.Count.Total+" total / "+a.Uncached+" fresh / "+a.Children.Total+" children / "+
                a.Reviews.Total+" reviews | root "+row.Count.Total+" children "+row.Children.Total+" | source "+raw.Source+
                " | displayed "+board.Win.Text("GenSpeed").Text+" / "+band.Win.Text("BandSpeed").Text+" / "+mark.Rate);
            var allTurns=current.Traces.Where(x=>x.Reading.EndedMs>0).ToArray();
            var oddest=allTurns.Where(x=>x.Reading.Rate>300).OrderByDescending(x=>x.Reading.Rate).FirstOrDefault();
            if (oddest!=null) {
                var hist=SpeedSignal.Read(current,oddest.Reading.EndedMs,"auto",oddest.Reading);
                Check(hist.Source=="whole","real extreme value demoted");
            }
            ReplayFrames(id);
            var hub=new NoticeHub(at-86400000);
            for(long time=at-86400000;time<=at;time+=60000) {
                var issues=Attribution.Detect(data,time);
                hub.ObservePressure(issues,time,null,false);
            }
            foreach(var x in hub.Items) {
                Check(Attribution.Build(data,x.AtMs,10).Checks.Any(z=>z.ProjectId==x.ProjectId && z.Kind==x.Kind),"actual notification replays exact window");
            }
            Check(hub.Items.Select(x=>x.Id).Distinct().Count()==hub.Items.Count,"actual warning replay deduplicated");
            if (hub.Items.Count>0) {
                var item=hub.Items.First();
                panel.ShowAttribution(item.AtMs,item.ProjectId);
                Check(w.Text("FlowFlag").Text==item.Kind,"warning click");
                Ui.SaveImage(w,"build/actual-signal.png");
            }
            Console.WriteLine("Silent 24h notification replay: "+hub.Items.Count+" items / "+checks+" checks incl. live evidence.");
        }
    }
    internal sealed partial class Widget {
        internal void SelectPreview(string id) {selected=id;}
        internal void TestAppearance() {Appearance();}
        internal MenuItem TestSmartMenu() {
            var menu=new ContextMenu();
            SmartMenu(menu);
            return (MenuItem)menu.Items[0];
        }
        internal void CheckRegistration() {
            StartSmart();
            var handle=new System.Windows.Interop.WindowInteropHelper(Win).EnsureHandle();
            if (handle==IntPtr.Zero || source==null || hot) throw new Exception("Unexpected shortcut on startup");
            try {
                Console.WriteLine("Displays: "+System.Windows.Forms.Screen.AllScreens.Length);
                for(int i=0;i<SmartSettings.Shortcuts.Length;i++) {
                    smart.ShortcutKey=i;smart.Shortcut=true;Shortcut();
                    if (hot==rejected || smart.Shortcut!=hot) throw new Exception("Hotkey state");
                    Console.WriteLine(SmartSettings.Shortcuts[i]+" registration: "+(hot?"OK":"not registered, Windows "+keyError));
                    smart.Shortcut=false;Shortcut();
                }
                smart.Shortcut=true;smart.CustomKey=0x76;smart.Modifiers=7;Shortcut();
                if(!hot) throw new Exception("The test shortcut Ctrl+Alt+Shift+F7 is already assigned");
                if(!RegisterHotKey(handle,ShortcutId+1,0x4007,0x77)) throw new Exception("The test shortcut Ctrl+Alt+Shift+F8 is already assigned");
                try {
                    var change=CopySettings();
                    change.Smart.CustomKey=0x77;
                    string reply=ApplyShortcut(change.Smart);
                    if(reply==null || !hot || smart.CustomKey!=0x76 || !reply.Contains("恢复原组合"))
                        throw new Exception("Custom shortcut conflict did not restore previous binding");
                    Console.WriteLine("Custom shortcut registration and conflict rollback OK");
                } finally {UnregisterHotKey(handle,ShortcutId+1);}
            } finally {
                smart.Shortcut=false;Shortcut();
                if (hot) throw new Exception("Shortcut retained");
                StopSmart();
            }
        }
    }
}
