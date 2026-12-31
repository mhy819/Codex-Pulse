using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Pulse {
    // The native smoke test exercises Pulse's own TestNotice method. It only
    // creates a transient notification icon, never sends historical messages,
    // and does not interact with other applications.
    internal sealed partial class Widget {
        public void TestDelivery(Action shown) {
            tray=new System.Windows.Forms.NotifyIcon {Icon=System.Drawing.SystemIcons.Information,
                Text="Codex Pulse test",Visible=true};
            tray.BalloonTipShown+=(s,e)=>shown();
            TestNotice();
            Console.WriteLine(alerts.Delivery);
        }
    }
    internal partial class Tests {
        static void TestNativeNotice() {
            var app=new Application();
            app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            var widget=new Widget(true);
            var frame=new System.Windows.Threading.DispatcherFrame();
            var timeout=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromSeconds(8)};
            bool shown=false;
            timeout.Tick+=(s,e)=>{timeout.Stop();frame.Continue=false;};
            timeout.Start();
            try {
                widget.TestDelivery(()=>{shown=true;});
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            } finally { timeout.Stop();widget.Dispose(); }
            Console.WriteLine("Native BalloonTipShown: "+shown);
        }
        static void LiveLayout() {
            var app=new Application();
            app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            var db=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p2cache"));
            var data=db.Scan();
            string id=Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
            var t=data.Threads[id];
            // Keep the real counters, but exclude user-entered titles from QA images.
            t.Name="Codex Pulse  ·  本次会话";
            var board=new Widget(true);
            board.SetPreview(data,null,Clock.Now);
            // Render only the current thread. Avoid saving other titles even
            // temporarily if a different thread happens to be active.
            if (board.Win.Text("FocusTitle").Text==t.Name) Ui.SaveImage(board.Win,"build/actual-widget.png");
            var detail=new Inspector(()=>{});
            detail.Set(data,Clock.Now,null,false,30,null,id);
            detail.ShowReview(null);
            Check(detail.Win.El<ListBox>("TurnList").Items.Count==t.Traces.Count,"real task count");
            Ui.SaveImage(detail.Win,"build/actual-turn.png");
            var earlier=t.Traces.FirstOrDefault(x=>x.Steps.Any(a=>a.Kind==PhaseSpan.Compact) && !x.Reading.Running);
            if (earlier!=null) {
                detail.Win.El<ListBox>("TurnList").SelectedIndex=t.Traces.IndexOf(earlier);
                Ui.SaveImage(detail.Win,"build/actual-previous.png");
                detail.Win.Btn("Timeline").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(detail.Win.El<ListBox>("PhaseList").Items.Count>=earlier.Steps.Count,"full tool timeline");
            }
            detail.Win.Btn("GrowthPage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.SaveImage(detail.Win,"build/actual-growth.png");
            Console.WriteLine("UI snapshot "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",Ui.En)+
                " | used "+t.Live.Context+" | forecast "+ContextAnalysis.Build(data,t).Forecast.Requests);
            int recoveries=detail.Win.El<ListBox>("RestoreList").Items.Count;
            Check(recoveries>=t.Compressions.Count,"real cache recovery rows");
            detail.Win.Btn("ZoomGrowth").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(detail.Win.Btn("ZoomGrowth").Content.ToString()=="全部请求" || t.Samples.Count<=60,"zoom to recent requests");
            detail.Win.Btn("ModelPage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.SaveImage(detail.Win,"build/actual-models.png");
            detail.Win.Btn("AlertsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.SaveImage(detail.Win,"build/actual-inbox.png");
            Console.WriteLine("Live WPF render OK. Turns "+t.Traces.Count+" | recoveries "+recoveries+
                " | comparison groups "+detail.Win.El<ListBox>("ModelList").Items.Count+" | ordinal "+t.Live.LastOrdinal);
        }
        // Replay real end states against a virtual clock. This test does not
        // create a tray icon or deliver any historical system notifications.
        static void ReplayNotices() {
            var db=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p2cache"));
            var all=db.Scan();
            Check(all.Unreadable==0 && all.BadLines==0,"healthy live index");
            var counts=new Dictionary<string,int>();
            int ignored=0,here=0;
            foreach (var t in all.Threads.Values) {
                if (t.Archived) continue;
                foreach(var trace in t.Traces.Where(x=>!x.Reading.Running)) {
                    var r=trace.Reading;
                    var s=new Snapshot();
                    var thread=new ThreadStats { Id=t.Id,Root=t.Root,Model=trace.Model,Name="masked",
                        Live=new ThreadLive{Turn=r,Activity=r.EndedMs},Traces=new List<TurnTrace>{trace} };
                    s.Threads[t.Id]=thread;
                    var hub=new NoticeHub(r.StartedMs-1);
                    hub.Observe(s,r.EndedMs+10,null,false);
                    hub.Observe(s,r.EndedMs+100,null,false);
                    if (t.Id!=t.Root || trace.Model=="codex-auto-review") {
                        Check(hub.Items.Count==0,"suppress real child and review events");ignored++;continue;
                    }
                    Check(hub.Unread==1 && hub.Items.Single().Kind==(r.FailureKind??r.Phase),"correct terminal state");
                    var hit=hub.Take(r.EndedMs+2100,null,false).Single();
                    Check(hit.ThreadId==t.Id && hit.TurnId==r.TurnId && DesktopLink.UriFor(t.Id)!=null,"correct destination");
                    Check(hub.Take(r.EndedMs+12000,null,false)==null,"no duplicate");
                    if (!counts.ContainsKey(hit.Kind)) counts[hit.Kind]=0;
                    counts[hit.Kind]++;
                    if (t.Id==Environment.GetEnvironmentVariable("CODEX_THREAD_ID")) here++;
                }
            }
            Console.WriteLine("Verified terminal events "+Json.Codec.Serialize(counts)+
                " | this thread "+here+" | suppressed "+ignored+" | checks "+checks);
        }
        static void DiagnosticsChecks() {
            long now=Stamp(new DateTime(2026,12,31,11,0,0,DateTimeKind.Local));
            long m=now*1000;
            string id=Guid.NewGuid().ToString();
            var file=new FileState { Id=id,Root=id };
            Action<int,string,object> add=(delta,type,payload)=>Rollout.Apply(file,Json.Parse(Envelope(now+delta,type,payload,delta)));
            Action<int,string> msg=(delta,kind)=>add(delta,"event_msg",new{type=kind});
            Action<int,string> start=(delta,tid)=>add(delta,"event_msg",new {type="task_started",turn_id=tid,model_context_window=1000});
            Func<Snapshot> snap=()=>Snapshot.Build(new[]{file},new Dictionary<string,string>(),now);
            start(0,"one");
            add(0,"turn_context",new {turn_id="one",model="m1",effort="high",secret="never cache this"});
            add(1,"response_item",new {type="custom_tool_call",call_id="a",name="read",arguments="ignore this"});
            add(2,"response_item",new {type="function_call",call_id="b",name="write",
                internal_chat_message_metadata_passthrough=new{create_time=now+1.5}});
            var before=snap().Threads[id].Traces[0];
            add(4,"response_item",new {type="function_call_output",call_id="b"});
            add(5,"event_msg",new {type="item_completed",started_at_ms=m+3000,completed_at_ms=m+5000,item=new{type="Reasoning"}});
            add(5,"token_usage_record",new {response_id="gen",usage=Count(400,175)});
            add(7,"event_msg",new {type="item_completed",started_at_ms=m+4500,completed_at_ms=m+7000,item=new{type="ContextCompaction"}});
            add(8,"response_item",new {type="custom_tool_call_output",call_id="a"});
            add(10,"event_msg",new {type="task_complete",duration_ms=9999,time_to_first_token_ms=240});
            var t=snap().Threads[id];var p=TurnProfile.Build(t.Traces.Single(),m+40000);
            Check(p.FirstMs==240 && p.ReportedMs==9999 && p.WallMs==10000 && p.Model=="m1" && p.Effort=="high","TTFT is independent, model and effort");
            Check(p.CompactMs==2500 && p.ModelMs==3000 && p.ToolMs==2500 && p.OtherMs==2000,"priority partition under nested overlaps");
            Check(p.WallMs==p.Segments.Sum(x=>x.Ms) && p.Segments.Zip(p.Segments.Skip(1),(a,b)=>a.End==b.Start).All(x=>x),"continuous, disjoint timeline");
            Check(p.Slowest.First().Name=="read" && p.Slowest.First().Ms==7000 && p.Slowest.Last().Ms==2000,"reverse order tool pairing and raw ranking");
            Check(t.Samples.Single().MeasureMs==3500 && p.MeasuredOutput==175,"sample generation measurement");
            Check(before.Steps.Where(x=>x.Kind==1).All(x=>x.End==0) && before.Reading.Running,"published open profile is immutable");
            Check(!Json.Codec.Serialize(file).Contains("ignore this") && !Json.Codec.Serialize(file).Contains("never cache this"),"no arguments in index");
            var hub=new NoticeHub(m+500);
            var ready=snap();
            hub.Observe(ready,m+11000,null,false);hub.Observe(ready,m+11100,null,false);
            Check(hub.Items.Count==1 && hub.Unread==1 && hub.Highlight.Kind=="已完成","deduplicated notice");
            Check(hub.Take(m+12000,null,false)==null && hub.Take(m+13000,null,false).Count==1,"coalesce before showing");
            var startup=new NoticeHub(m+11000);
            startup.Observe(ready,m+13000,null,false);
            Check(startup.Items.Count==0,"no stale notice at startup");
            var active=new NoticeHub(m);active.Observe(ready,m+12000,id,true);
            Check(active.Unread==0 && active.Items.Single().Quiet && active.Take(m+15000,null,false)==null,"foreground filter still records");
            start(12,"two");
            add(13,"response_item",new {type="function_call",call_id="ask",name="request_user_input_async"});
            hub.Observe(snap(),m+13100,id,false);
            Check(hub.Highlight.Kind=="需要答复" && file.Tracking.Turn.Phase!="等待确认","async question is not a blocked task");
            add(14,"response_item",new {type="function_call_output",call_id="ask"});
            add(15,"event_msg",new{type="request_permissions",call_id="perm"});
            add(16,"response_item",new {type="function_call_output",call_id="other"});
            hub.Observe(snap(),m+16100,null,false);
            Check(hub.Highlight.Kind=="等待确认" && file.Tracking.ExplicitWait,"unrelated result does not clear approval");
            msg(17,"approval_resolved");msg(18,"turn_aborted");
            start(19,"three");msg(20,"turn_failed");
            hub.Observe(snap(),m+20100,null,false);
            var batch=hub.Take(m+24000,null,false);
            Check(batch.Count==2 && batch.Any(x=>x.Kind=="失败") && batch.Any(x=>x.Kind=="已中断"),"rapid transitions in one batch and cancel obsolete waits");
            Check(hub.Items.Single(x=>x.Kind=="等待确认").Read,"resolved confirmation cleared");
            hub.Acknowledge(); Check(hub.Unread==0,"read all");
            var child=new FileState{Root=id,Id="child",Tracking=file.Tracking};
            var other=Snapshot.Build(new[]{child},new Dictionary<string,string>(),now);
            var empty=new NoticeHub(m);
            empty.Observe(other,m+21000,null,false);
            Check(empty.Items.Count==0,"child notifications excluded");
            empty.Settings(true,false);empty.Observe(snap(),m+21000,null,false);
            Check(empty.Unread==0 && empty.Items.Count==3,"mute keeps history");
            Check(DesktopLink.UriFor(id)=="codex://threads/"+id && DesktopLink.UriFor(id+"/bad")==null && DesktopLink.UriFor("new")==null,"local thread URI restricted to UUIDs");
            start(21,"four");
            add(22,"event_msg",new{type="token_count",info=new{last_token_usage=Count(900,10)}});
            hub.Observe(snap(),m+22500,null,false);
            add(23,"event_msg",new{type="token_count",info=new{last_token_usage=Count(925,10)}});
            hub.Observe(snap(),m+23500,null,false);
            Check(hub.Unread==1 && hub.Highlight.Kind=="快要压缩","one warning while over threshold");
            add(24,"compacted",new{});hub.Observe(snap(),m+24500,null,false);
            Check(hub.Unread==0 && hub.Take(m+27000,null,false)==null,"stale compression notice retracted");
            add(25,"event_msg",new{type="token_count",info=new{last_token_usage=Count(920,10)}});
            hub.Observe(snap(),m+25500,null,false);
            Check(hub.Unread==1,"new warning after a new compression");
            for(int i=0;i<12;i++) {
                start(30+i*2,"turn-"+i);msg(31+i*2,"task_complete");
            }
            Check(snap().Threads[id].Traces.Count==15 && file.Tracking.Previous.Count==6,"full history independent of live buffer");
            start(57,"disconnect");
            add(58,"event_msg",new {type="error",will_retry=true,codex_error_info="http_connection_failed"});
            Check(file.Tracking.Turn.Running,"retrying connection is not a terminal failure");
            add(59,"event_msg",new {type="task_complete",error=new {codex_error_info=new {response_stream_disconnected=new {http_status_code=504}},message="private message"}});
            hub.Observe(snap(),m+59100,null,false);
            Check(hub.Highlight.Kind=="连接失败" && !Json.Codec.Serialize(file).Contains("private message"),"structured connection failure without raw text");
            start(60,"quota");
            add(61,"event_msg",new {type="task_complete",error=new {codex_error_info="usage_limit_exceeded"}});
            Check(file.Tracking.Turn.FailureKind=="额度耗尽","quota failure in task_complete");
            var folder=Path.GetFullPath(Path.Combine("build","tests-"+Guid.NewGuid().ToString("N")));
            string path=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"sessions")).FullName,"test.jsonl");
            File.WriteAllText(path,"");
            var cache=new LocalCache(Path.Combine(folder,"cache","index-v"+FileState.Format,Locations.Key(folder)));
            var fi=new FileInfo(path);file.Modified=fi.LastWriteTimeUtc.Ticks;file.Schema=0;
            cache.Save(path,file);Check(cache.Restore(fi)==null,"outdated cache rejected");
            file.Schema=FileState.Format;cache.Save(path,file);
            Check(cache.Restore(fi).Tracking.Finished.Last().Reading.FailureKind=="额度耗尽","error label survives a cache reload");
            var grouped=ModelRow.Compare(ready);
            Check(grouped.Single().MedianFirstMs==240 && grouped.Single().Throughput==17.5 && grouped[0].Rate==50,"model statistics use correct denominators");
            GrowthChecks(m);
            Console.WriteLine("Passed "+checks+" checks through diagnostics data and notifications.");
        }

        static void GrowthChecks(long m) {
            var live=new ThreadLive {Window=1000,Context=800,ContextAt=m,ContextSource="snapshot"};
            var points=Enumerable.Range(0,9).Select(i=>new ContextPoint{AtMs=m-8000+i*1000,Used=400+i*50,Window=1000,Model="model"}).ToList();
            var history=new List<Compression> {
                new Compression{AtMs=m-50000,Before=930,Window=1000,Model="model"},
                new Compression{AtMs=m-40000,Before=940,Window=1000,Model="model"},
                new Compression{AtMs=m-30000,Before=950,Window=1000,Model="model"},
                new Compression{AtMs=m+1000,Before=840,Window=1000,Model="model"},
                new Compression{AtMs=m-60000,Before=880,Window=1000,Model="other"},
                new Compression{AtMs=m-70000,Before=890,Window=1000,Model="model",Trigger="manual"}};
            var g=Growth.Estimate(points,live,"model",history);
            Check(g.Historical==3 && g.Target==940 && g.PerRequest==50 && g.Requests==3 && g.Warn,"historical target excludes future, manual, other model");
            Check(g.Low<=g.Requests && g.Requests<=g.High,"forecast interval order");
            var fallback=Growth.Estimate(points,live,"other",history);
            Check(fallback.Historical==1 && fallback.Target==950,"fallback threshold with sparse data");
            points[6].Reset=true;
            Check(!Growth.Estimate(points,live,"model",history).Requests.HasValue,"no growth crossing a reset");
            points[6].Reset=false;points[7].Used=500;
            Check(!Growth.Estimate(points,live,"model",history).Requests.HasValue,"falling context splits growth series");
            foreach (var x in points) x.Used=800;
            Check(Growth.Estimate(points,live,"model",history).PerRequest==null,"flat window");
            live.Context=970;
            Check(Growth.Estimate(points,live,"model",history).Requests==0,"over target but true compaction not assumed");
            var t=new ThreadStats{Id="thread",Root="thread",Model="m",Live=live};
            var snap=new Snapshot();snap.Threads[t.Id]=t;
            Action<long,int,string> sample=(at,cached,key)=>t.Samples.Add(new Sample{AtMs=m+at,Window=1000,Key=key,Model="m",MeasureMs=500,
                Count=new Usage{Input=100,Cached=cached,Total=110,Output=10,Requests=1}});
            for(int i=0;i<5;i++)sample(i*1000,98,"old"+i);
            sample(5000,98,"summary");
            t.Compressions.Add(new Compression {AtMs=m+5010,BeforeMs=m+4000,ResponseId="summary",Before=940,After=100,Window=1000});
            sample(7000,40,"first");sample(9000,85,"second");sample(11000,90,"third");
            var cache=Analysis.Build(t);var row=cache.History.Single();
            var c=ContextAnalysis.Build(snap,t,cache);
            var issue=c.Recoveries.Single();
            Check(row.Before.Rate==20 && row.Before.MeanUncached==2 && row.After.MeasuredRequests==3 && Math.Abs(row.After.MeanUncached.Value-85/3.0)<.001,"measured generation rate and uncached per request");
            Check(issue.Drop && issue.ElapsedMs==5990 && issue.Requests==3 && issue.FirstHit==40 && issue.RecoveredHit==90,"first recovery at 90 percent");
            Check(c.Points.Count==9 && c.Points.Count(x=>x.Reset)==1,"summarizer not a growth point");
            for(int i=0;i<5;i++) sample(13000+i*1000,99,"fresh"+i);
            sample(1900000,10,"idle");sample(1901000,93,"back");
            issue=ContextAnalysis.Build(snap,t).Recoveries.First();
            Check(issue.Cause=="长间隔后" && issue.ElapsedMs==1000 && issue.Requests==2,"idle recovery measured from low request");
            t.Compressions.Add(new Compression {AtMs=m+1902000});
            sample(1903000,60,"low");
            t.Compressions.Add(new Compression {AtMs=m+1904000});
            sample(1905000,95,"newCycle");
            c=ContextAnalysis.Build(snap,t);
            Check(c.Recoveries[1].ElapsedMs==null && c.Recoveries[1].State=="下次压缩前未恢复" && c.Recoveries[0].Requests==1,"recovery never crosses a new compression");
            Check(ContextAnalysis.Build(snap,null)==null && Growth.Estimate(points,new ThreadLive(),"model",history).Target==null,"missing data");
        }
        static void DiagnosticsLayout(Snapshot snap,Account acct,long now,string id,TaskbarBand band) {
            var t=snap.Threads[id];long m=now*1000;
            t.Traces=new List<TurnTrace>();
            for(int i=0;i<9;i++) {
                long at=m-130000-i*200000;
                var trace=new TurnTrace {Model=i%2==0?"codex-test":"codex-other",Effort=i<5?"high":"medium",FirstMs=2135+i,
                    Reading=new TurnReading{TurnId="review-"+i,UpdatedMs=at+128000,EndedMs=at+128000,StartedMs=at,HasStart=true,Phase="已完成",
                        Output=5500,ModelMs=62500,MeasuredOutput=5000,Calls=12,Responses=13}};
                for (int j=0;j<12;j++) {
                    trace.Add(at+1200+8000*j,at+5200+8000*j,PhaseSpan.Model,"Reasoning");
                    trace.Add(at+5200+8000*j,at+5800+8000*j+j*200,PhaseSpan.Tool,j%2==0?"exec":"wait");
                }
                trace.Add(at+96000,at+125000,PhaseSpan.Compact,"ContextCompaction");
                t.Traces.Add(trace);
            }
            t.Live.Turn=t.Traces[0].Reading;
            t.Compressions[0].Window=258400;
            foreach(var sample in t.Samples) {sample.Window=258400;sample.Model="codex-test";sample.MeasureMs=3000;}
            t.Live.Context=t.Samples.Last().Count.Total;
            var hub=new NoticeHub(m-160000);
            hub.Observe(snap,m,null,false);
            var detail=new Inspector(()=>{},null,null,hub);
            detail.Set(snap,now,acct,false,30,null,id);
            Action<string> click=name=>detail.Win.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            click("ReviewTab");
            Check(detail.Win.El<ListBox>("TurnList").Items.Count==9 && detail.Win.El<ListBox>("PhaseList").Items.Count==10,"turn list with top ten");
            Ui.SaveImage(detail.Win,"build/review.png");
            detail.Win.El<ListBox>("PhaseList").SelectedIndex=0;
            detail.LocateCall();
            Check(detail.Win.Text("SliceInfo").Text.Contains("wait") && detail.Win.El<ListBox>("PhaseList").SelectedIndex>10,"locate slow call inside timeline");
            Check(detail.Win.El<ListBox>("PhaseList").Items.Count>25,"show all steps including unknown time");
            Ui.SaveImage(detail.Win,"build/timeline.png");
            detail.Win.El<ListBox>("TurnList").SelectedIndex=3;
            Check(detail.Win.Text("TurnHeading").ToolTip.ToString().Contains("review-3"),"select prior task");
            click("GrowthPage");
            Check(detail.Win.El<ListBox>("RestoreList").Items.Count==1 && detail.Win.Text("RecoveryChanges").Text.Contains("非缓存输入"),"context reset details");
            Ui.SaveImage(detail.Win,"build/growth.png");
            click("ModelPage");
            Check(detail.Win.El<ListBox>("ModelList").Items.Count==4,"compare models");
            Ui.SaveImage(detail.Win,"build/models.png");
            click("AlertsTab");
            Check(detail.Win.El<ListBox>("NoticeList").Items.Count==1 && detail.Win.Btn("OpenThread").IsEnabled,"notice list and target");
            Ui.SaveImage(detail.Win,"build/notices.png");
            band.Draw(acct.Limit,t,1,now,hub.Highlight,hub.Unread);
            Check(band.Win.Text("BandState").Text=="通知 1","taskbar notice badge");
            click("ReviewNotice");
            Check(hub.Unread==0 && detail.Win.Text("TurnHeading").ToolTip.ToString().Contains("review-0"),"notice opens originating task");
            click("AlertsTab");click("MuteNotice");click("BackgroundNotice");
            Check(hub.Muted && !hub.BackgroundOnly && !detail.Win.Btn("TryNotice").IsEnabled,"mute and background controls");
            detail.ShowInsights("Cache",id);click("RecoveryLink");
            Check(detail.Win.El<Grid>("GrowthPane").Visibility==Visibility.Visible,"cache opens recovery chart");
            detail.Set(new Snapshot(),now,null,false);
            detail.ShowReview(null);click("GrowthPage");click("ModelPage");
            Check(detail.Win.Text("ModelEmpty").Visibility==Visibility.Visible,"empty diagnostics");
        }
    }
}
