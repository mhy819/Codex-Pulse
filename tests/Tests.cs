using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Pulse {
    internal partial class Tests {
        static int checks;
        static void Check(bool ok,string message) {
            if (!ok) throw new Exception("FAIL "+message);
            checks++;
        }
        static string Envelope(long at, string kind,object payload,int ordinal=10) {
            return Json.Codec.Serialize(new { timestamp=DateTimeOffset.FromUnixTimeSeconds(at).ToString("o"), type=kind, payload=payload,ordinal=ordinal })+"\n";
        }
        static object Count(int input,int output) {
            return new { input_tokens=input,cached_input_tokens=input/2,output_tokens=output,reasoning_output_tokens=output/2,total_tokens=input+output };
        }
        static string Record(long t,string id,string response,int input,int output,string parent="main") {
            return Envelope(t,"token_usage_record",new {thread_id=id, session_id=parent, usage=Count(input,output), response_id=response, model="codex-test"});
        }
        static string Counter(long t,int total,int last=100,int ord=10) {
            return Envelope(t,"event_msg",new { type="token_count", info=new{ total_token_usage=Count(total,0),last_token_usage=Count(last,0) },
                rate_limits=new { limit_id="codex", primary=new { used_percent=13.5, window_minutes=10080, resets_at=t+300 } } },ord);
        }
        static long Stamp(DateTime d) {return new DateTimeOffset(d).ToUnixTimeSeconds();}
        static void Verify() {
            long now=Stamp(new DateTime(2026,12,28,0,0,15,DateTimeKind.Local));
            DateTime date=Clock.Local(now).Date;
            Check(Clock.Monday(date.AddDays(6))==date,"Sunday ends week");
            Check(Clock.Monday(date.AddDays(-1))==date.AddDays(-7),"Monday boundary");
            var root=Path.GetFullPath(Path.Combine("build","tests-"+Guid.NewGuid().ToString("N")));
            string dir=Path.Combine(root,"sessions","day");
            string archive=Path.Combine(root,"archived_sessions");
            Directory.CreateDirectory(dir);Directory.CreateDirectory(archive);
            string p=Path.Combine(dir,"main.jsonl");
            string meta=Envelope(now-60,"session_meta",new{id="main",session_id="main",cwd="C:"+@"\测试"},0);
            string initial=meta+Record(now-20,"main","a",200,30)+Counter(now-20,230,230)+Counter(now-19,230,230)+
                Envelope(now-7,"response_item",new{type="message",content=new string('大',110000)+"token_count"})+
                Record(now-6,"main","b",400,60)+Counter(now-5,690,460);
            string tail=Record(now,"main","c",40,90);
            File.WriteAllText(p,initial+tail.Substring(0,21));
            File.WriteAllText(Path.Combine(archive,"child.jsonl"),
                Envelope(now-60,"session_meta",new{id="child",session_id="main",subagent_history_start_ordinal=5,parent_thread_id="main"},0)+
                meta+Counter(now-10,700,50,3)+Record(now-4,"child","d",30,30)+Counter(now-4,760,60));
            File.WriteAllText(Path.Combine(dir,"same.jsonl"),meta+Record(now-6,"main","b",400,60));
            File.WriteAllText(Path.Combine(root,"session_index.jsonl"),"{\"id\":\"main\",\"thread_name\":\"测试会话\"}\n");
            var db=new UsageIndex(root,Path.Combine(root,"cache"),()=>now);
            var s=db.Scan();
            Check(s.Files==3 && s.Duplicates==1,"one duplicate and archive");
            Check(s.Threads.Count==2 && s.Threads["main"].Name=="测试会话","title and thread identity");
            Check(s.Between(date,date.AddDays(1)).Total==520,"current day excludes previous day");
            Check(s.Between(date.AddDays(-1),date).Total==230,"previous day");
            Check(s.LocalQuota.Windows[0].Remaining==86.5 && s.LocalQuota.Windows[0].Label()=="7 天","weekly primary window");
            Check(!s.LocalQuota.Windows[0].Expired(now) && s.LocalQuota.Windows[0].Expired(now+300),"expiry");
            Check(s.Rows(date,date.AddDays(1),false,now).Count==1 && s.Rows(date,date.AddDays(1),true,now).Count==2,"grouping");
            Check(s.Rows(date,date.AddDays(1),true,now).Sum(x=>x.Count.Total)==520,"no inherited usage");
            File.AppendAllText(p,tail.Substring(21));
            s=db.Scan();
            Check(s.Between(date,date.AddDays(1)).Total==650,"partial line becomes complete");
            Check(s.Between(date,date.AddDays(1)).Cached==235 && s.Between(date,date.AddDays(1)).Reasoning==90,"subset counters");
            Check(Math.Abs(Snapshot.Speed(s.Recent,now)-7.0)<0.0001,"30 second speed");
            Check(s.Curve(now).Last()==7 && s.Curve(now+30).Last()==0,"speed decay");
            Check(s.Curve(now,1).Last()==90 && s.Curve(now,10).Last()==18,"switch metric window");
            var warm=new UsageIndex(root,Path.Combine(root,"cache"));
            Check(warm.Scan().Between(date,date.AddDays(1)).Total==650 && warm.WarmReads==3,"cache + unprocessed suffix");
            File.WriteAllText(p,meta+Record(now,"main","e",2,8));
            Check(db.Scan().Between(date,date.AddDays(1)).Total==530,"truncation and duplicate promotion");
            string legacy=Path.Combine(archive,"old.jsonl");
            File.WriteAllText(legacy,Counter(now,0,5445)+Counter(now,100)+Counter(now,100)+Counter(now,180,80)+Counter(now,15,15));
            Check(db.Scan().Threads["old"].Days[date].Total==195,"legacy duplicate and reset");
            File.AppendAllText(legacy,Counter(now,45,30)+Record(now,"old","mirror",30,0,"old"));
            Check(db.Scan().Threads["old"].Days[date].Total==225,"legacy to ledger migration");
            var q=Quota.FromRpc(Json.Parse(@"{""rateLimits"":{""primary"":{""usedPercent"":40}},""rateLimitsByLimitId"":{""codex"":{""primary"":{""usedPercent"":-5,""windowDurationMins"":300},""secondary"":{""usedPercent"":123,""windowDurationMins"":10080}}}}"),now);
            Check(q.Windows.Count==2 && q.Windows[0].Remaining==100 && q.Windows[1].Remaining==0,"windows clamped");
            Check(Quota.FromRpc(Json.Parse(@"{""rateLimits"":{""primary"":{""usedPercent"":null}}}"),now)==null,"missing is unknown");
            Check(Quota.FromRpc(Json.Parse(@"{""rateLimits"":{""limitId"":""other"",""primary"":{""usedPercent"":1}}}"),now)==null,"ignore unrelated pools");
            Check(Ui.Short(1234567890)=="1.23B","abbreviations");
            Console.WriteLine("Passed "+checks+" data checks.");
        }
        static void LiveChecks() {
            long t=Stamp(new DateTime(2026,12,31,10,50,0,DateTimeKind.Local)), m=t*1000;
            var file=new FileState {Id="live",Root="live",Metadata=true};
            int ordinal=0;
            Action<int,string,object> send=(offset,type,p)=>{
                Rollout.Apply(file,Json.Parse(Json.Codec.Serialize(new {timestamp=DateTimeOffset.FromUnixTimeMilliseconds(m+offset).ToString("o"),
                    type=type,payload=p,ordinal=ordinal++})));
            };
            Action<int,string> msg=(offset,type)=>send(offset,"event_msg",new{type=type});
            Action<int,int,string> segment=(a,b,kind)=>send(b,"event_msg",new{type="item_completed",started_at_ms=m+a,completed_at_ms=m+b,item=new{type=kind}});
            Action<int,string,int> bill=(b,key,n)=>send(b,"token_usage_record",new{response_id=key,usage=Count(500,n)});
            Action<int,string> call=(end,callId)=>send(end,"response_item",new{type="function_call",call_id=callId,
                internal_chat_message_metadata_passthrough=new{create_time=(m+end-1000)/1000.0}});
            send(0,"event_msg",new {type="task_started",turn_id="T",model_context_window=1000});
            var track=file.Tracking;
            Check(track.Turn.Running && !track.Turn.Rate.HasValue,"first sample unavailable");
            segment(500,2500,"Reasoning");
            segment(1500,3500,"AgentMessage");
            call(4000,"call-A");
            bill(4001,"a",175);
            Check(track.Turn.ModelMs==3500 && track.Turn.Rate==50 && track.Turn.Pending==1,"union of overlapping model events and arguments");
            bill(4002,"a",175);
            Check(track.Turn.Responses==1 && track.Turn.Output==175,"duplicate response id ignored");
            send(4010,"event_msg",new{type="token_count",info=new{last_token_usage=Count(480,170),total_token_usage=Count(10000,500),model_context_window=1000}});
            Check(track.Freeze().Percent==65 && track.Turn.Output==175,"use last context not cumulative usage");
            msg(4020,"exec_approval_request");
            Check(track.Turn.State(t+5)=="等待确认","only explicit approvals");
            msg(4500,"approval_resolved");
            Check(track.Turn.State(t+100)=="工具执行中" && track.Turn.State(t+905)=="状态待确认","stale turn not confused with approval");
            segment(4000,54000,"CommandExecution");
            send(54020,"response_item",new{type="function_call_output",call_id="call-A"});
            segment(54030,55030,"AgentMessage");
            Check(track.Turn.Pending==0 && track.Turn.ModelMs==3500 && track.Turn.State(t+56)=="生成中","rate frozen until matching usage");
            bill(55035,"b",50);
            Check(track.Turn.ModelMs==4500 && track.Turn.Rate==50,"exclude tool execution and idle time");
            Check(track.Turn.Throughput(m+60000)==3.75,"wall throughput includes tool wait");
            bill(70000,"compression",2000);
            send(70001,"compacted",new{});
            Check(track.Turn.Missing==1 && track.Turn.Output==2225 && track.Turn.MeasuredOutput==225 && track.Turn.Rate==50,"unpaired compaction excluded only from generation estimate");
            Check(!track.Freeze().HasContext,"invalidate old context after compaction");
            send(70002,"event_msg",new{type="token_count",info=new{last_token_usage=Count(100,20)}});
            Check(track.Freeze().Percent==12,"post-compaction snapshot");
            msg(70100,"task_complete");
            var frozen=track.Freeze();
            Check(frozen.Turn.Throughput(m+90000)==frozen.Turn.Throughput(m+180000),"closed turn throughput is frozen");
            send(71000,"event_msg",new{type="task_started",turn_id="T2"});
            Check(!frozen.Active(t+75) && frozen.Status(t+75)=="已完成" && track.Previous.Single().Rate==50,"completed reading preserved");
            call(73000,"A");call(74100,"B");
            send(75000,"response_item",new{type="function_call_output",call_id="B"});
            Check(track.Turn.Pending==1 && track.Turn.State(t+75)=="工具执行中","parallel tools independent");
            msg(76000,"turn_aborted");
            Check(track.Turn.State(t+80)=="已中断" && track.Turn.Pending==0,"abort cleanup");
            send(81000,"event_msg",new{type="task_started",turn_id="T3"});
            bill(82000,"d",30);
            Check(!track.Turn.Rate.HasValue,"missing timing is not a zero speed");
            msg(82500,"error");
            Check(track.Turn.State(t+83)=="失败","error");
            var s=new Snapshot();
            s.Threads["live"]=new ThreadStats{Id="live",Root="live",Live=track.Freeze()};
            s.Threads["recent"]=new ThreadStats{Id="recent",Root="recent",Live=new ThreadLive{Activity=m+90000}};
            s.Threads["child"]=new ThreadStats{Id="child",Root="live",Live=new ThreadLive{Activity=m+99000}};
            Check(FocusInfo.Resolve(s,t+99,null,null).Thread.Id=="recent","root fallback");
            Check(FocusInfo.Resolve(s,t+99,"live",null).Thread.Id=="live","desktop wins over last activity");
            Check(FocusInfo.Resolve(s,t+99,"recent","child").Thread.Id=="child","pinned thread wins");
            Check(FocusInfo.Resolve(s,t+99,"missing",null).Thread==null,"unmatched route never silently changes thread");
            string id=Guid.NewGuid().ToString();
            Check(DesktopRoute.Parse(Json.Codec.Serialize(new{route="/local/"+id+"?tab=test"}),k=>null)==id,"desktop route");
            Check(DesktopRoute.Parse(@"{""route"":""/local/client-new-thread%3A123""}",k=>k=="client-new-thread:123"?id:null)==id,"resolved client id");
            Check(DesktopRoute.Parse(@"{""route"":""/settings""}",k=>id)==null,"unrelated desktop routes");
            var migration=new FileState{Id="main",Root="main"};
            Rollout.Apply(migration,Json.Parse(Envelope(t,"event_msg",new{type="task_started",turn_id="A"})));
            Rollout.Apply(migration,Json.Parse(Envelope(t+1,"event_msg",new{type="token_count",info=new{last_token_usage=Count(30,10)}})));
            Rollout.Apply(migration,Json.Parse(Record(t+1,"main","r",30,10)));
            Check(migration.Tracking.Turn.Output==10 && migration.Events.Count==1,"mirror before ledger");
            var root=Path.GetFullPath(Path.Combine("build","tests-"+Guid.NewGuid().ToString("N")));
            var dir=Directory.CreateDirectory(Path.Combine(root,"sessions")).FullName;
            string path=Path.Combine(dir,"test.jsonl"), cache=Path.Combine(root,"cache");
            File.WriteAllText(path,Envelope(t,"event_msg",new{type="task_started",turn_id="A"})+
                Envelope(t+2,"response_item",new{type="custom_tool_call",call_id="c"})+
                Record(t+2,"test","first",500,100,"test"));
            var db=new UsageIndex(root,cache);
            var snap=db.Scan().Threads["test"].Live;
            Check(snap.Turn.Pending==1 && snap.Turn.Rate==50 && snap.Turn.Fallbacks==1,"fallback estimate labelled");
            string result=Envelope(t+3,"response_item",new{type="custom_tool_call_output",call_id="c",output=new string('x',2200000)});
            File.AppendAllText(path,result.TrimEnd());
            db=new UsageIndex(root,cache);
            Check(db.Scan().Threads["test"].Live.Turn.Pending==1 && db.WarmReads==1,"ignore incomplete oversized output after cache restore");
            File.AppendAllText(path,"\n");
            Check(db.Scan().Threads["test"].Live.Turn.Pending==0 && snap.Turn.Pending==1,"complete oversized output and immutable view");
        }
        static void InsightsChecks() {
            long t=Stamp(new DateTime(2026,12,31,10,52,18,DateTimeKind.Local));
            var q=new Quota{Time=t,Source="test"};
            var w=new Limit{Minutes=300,Remaining=60,Reset=t+14400};
            q.Windows.Add(w);
            var f=Forecast.Calculate(q,w,t);
            Check(f.Pace==2 && f.ElapsedPercent==20 && f.ProjectedUsed==200 && f.EmptyAt==t+5400 && f.Budget==15,"forecast speed, remaining budget and exhaustion");
            Check(Forecast.Calculate(q,w,t+30).EmptyAt==f.EmptyAt,"clock does not invent quota samples");
            Check(Forecast.Calculate(q,w,t+1600).Stale && Forecast.Calculate(q,w,t+1600).EmptyAt==null,"stale forecast suppressed");
            Check(Forecast.Calculate(q,w,w.Reset).Remaining==null,"expired window unknown");
            w.Remaining=90;
            f=Forecast.Calculate(q,w,t);
            Check(f.Pace==0.5 && f.EmptyAt==null && f.ProjectedUsed==50,"under pace");
            w.Remaining=80;
            Check(Forecast.Calculate(q,w,t).Sensitive && Forecast.Calculate(q,w,t).EmptyAt==null,"exact pace");
            w.Remaining=0;
            Check(Forecast.Calculate(q,w,t).Status=="额度已用完","depleted quota");
            w.Remaining=100;
            Check(!Forecast.Calculate(q,w,t).Pace.HasValue,"zero used");
            w.Reset=t+17990;
            Check(!Forecast.Calculate(q,w,t).Pace.HasValue,"insufficient observations");
            w.Reset=t+19000;
            Check(Forecast.Calculate(q,w,t).ElapsedPercent==null,"inconsistent time span");
            w.Reset=0;
            Check(!Forecast.Calculate(q,w,t).EmptyAt.HasValue,"no window");
            w.Reset=t-1;w.Remaining=4;
            var week=new Limit{Minutes=10080,Reset=t+6*86400,Remaining=84};
            q.Windows.Add(week);
            Check(TaskbarBand.Select(q,t)==week && Forecast.All(q,t)[1].Budget==14,"select valid windows and daily budget");
            w.Reset=t+600;
            Check(TaskbarBand.Select(q,t)==w,"most constrained quota");
            Check(Forecast.Calculate(q,w,t).Budget==w.Remaining && Forecast.Calculate(q,w,t).Unit=="剩余时段","short final budget does not exceed remaining quota");
            var screen=new System.Drawing.Rectangle(0,0,1920,1080);
            var work=new System.Drawing.Rectangle(0,0,1920,1032);
            var bar=new System.Drawing.Rectangle(0,1032,1920,48);
            var icons=new List<System.Drawing.Rectangle>{new System.Drawing.Rectangle(550,1032,810,48),new System.Drawing.Rectangle(1620,1032,300,48)};
            var slot=TaskbarSpace.Choose(screen,work,bar,icons,1);
            Check(slot.Inside && bar.Contains(slot.Bounds) && !icons.Any(b=>b.IntersectsWith(slot.Bounds)),"free taskbar slot");
            icons.Add(new System.Drawing.Rectangle(0,1032,1710,48));
            slot=TaskbarSpace.Choose(screen,work,bar,icons,1.5);
            Check(!slot.Inside && work.Contains(slot.Bounds) && !bar.IntersectsWith(slot.Bounds),"full taskbar fallback");
            Check(!TaskbarSpace.Choose(screen,work,bar,new List<System.Drawing.Rectangle>(),1).Inside,"unknown taskbar layout never covers icons");
            var root=Path.GetFullPath(Path.Combine("build","tests-"+Guid.NewGuid().ToString("N")));
            var dir=Directory.CreateDirectory(Path.Combine(root,"sessions")).FullName;
            string path=Path.Combine(dir,"test.jsonl"), cache=Path.Combine(root,"cache");
            Func<int,int,string> snap=(offset,amount)=>Envelope(t+offset,"event_msg",new{type="token_count",
                info=new {model_context_window=258400,last_token_usage=Count(amount,0)}});
            var marker=Envelope(t+4,"compacted",new{message=new string('x',3000),compaction_response_id="compact1"},54);
            File.WriteAllText(path,Envelope(t,"event_msg",new{type="task_started",turn_id="T"})+
                Record(t+1,"test","before",5000,200,"test")+snap(2,5200)+
                Record(t+3,"test","compact1",5201,499,"test")+marker);
            var db=new UsageIndex(root,cache);
            var thread=db.Scan().Threads["test"];
            Check(thread.Compressions.Single().Before==5200 && thread.Compressions[0].ResponseId=="compact1" &&
                !thread.Compressions[0].Released.HasValue,"no summarizer in before snapshot and no fabricated end");
            File.AppendAllText(path,snap(5,1100)+Envelope(t+5,"event_msg",new{type="item_completed",item=new{type="ContextCompaction"},
                started_at_ms=(t+2)*1000,completed_at_ms=(t+5)*1000})+
                Record(t+6,"test","after1",500,100,"test")+Record(t+6,"test","after1",500,100,"test")+
                Record(t+7,"test","after2",700,100,"test")+snap(8,800));
            db=new UsageIndex(root,cache);
            var after=db.Scan().Threads["test"];
            var a=Analysis.Build(after);
            Check(db.WarmReads==1 && a.History.Count==1 && thread.Compressions[0].After==0,"resume pending event once and keep previous snapshot immutable");
            var row=a.History.First();
            Check(row.Event.After==1100 && row.Event.Released==4100 && row.Event.DurationMs==3000,"compression timing and first post snapshot");
            Check(row.Before.Requests==1 && row.After.Requests==2 && row.FirstAfter.Input==500,"comparison isolates ordinary unique requests");
            Check(a.All.Input==11401 && a.All.Requests==4 && a.All.Cached==5700,"overall usage includes compaction");
            Check(!new CacheTotals().Hit.HasValue,"zero input cache is unknown");
            var totals=CacheTotals.Of(new[]{new Sample{Count=new Usage{Input=100,Cached=90}},new Sample{Count=new Usage{Input=900,Cached=0}}});
            Check(totals.Hit==9 && totals.Uncached==910,"weighted hit ratio");
            File.AppendAllText(path,Envelope(t+10,"compacted",new{message="small"},82)+snap(11,300)+Record(t+12,"test","after3",350,50,"test"));
            a=Analysis.Build(db.Scan().Threads["test"]);
            Check(a.History.Count==2 && a.History[0].After.Input==350 && a.History[1].After.Input==1200,"comparison stops at next compaction");
            Console.WriteLine("Passed "+checks+" checks through P1 data and placement.");
        }
        static void Layout() {
            var app=new Application();
            app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            // Published previews use a fixed fictional date and invented counters.
            long now=Stamp(new DateTime(2024,4,18,10,30,0,DateTimeKind.Local));
            var files=new List<FileState>();
            var titles=new Dictionary<string,string>();
            string[] labels={"Windows 桌面用量监控","编译并验证本地客户端","历史用量分析和对比","回归测试与文档整理","检查图表渲染","修复会话筛选行为","缓存一致性验证"};
            long[] days={180000,3400000,1100000,480000,1940000,2100000,780000};
            for(int j=0;j<7;j++) {
                string id="00000000-0000-0000-0000-00000000000"+j;
                var f=new FileState { Id=id,Root=id,Project="Workspace",Model="codex" };
                titles[id]=labels[j];
                long at=(now-j*24)*1000;
                f.Tracking.Turn=new TurnReading{TurnId="T"+j,HasStart=true,StartedMs=at-60000,UpdatedMs=at,SampleMs=at,EndedMs=j<2?0:at,
                    Output=4320,MeasuredOutput=4320,ModelMs=48000,Responses=8,Pending=j==1?1:0,
                    Phase=new[]{"生成中","工具执行中","已完成","已中断","失败","已完成","已完成"}[j]};
                f.Tracking.Window=258400; f.Tracking.Context=128000+j*17000; f.Tracking.ContextSource="上下文快照";
                f.Tracking.ContextAt=f.Tracking.Activity=at;
                for (int i=0;i<7;i++) {
                    long n=days[i]*(8-j);
                    f.Events.Add(new Sample { Key=id+i, At=now-(6-i)*86400-100-j*90, Count=new Usage {
                        Total=n, Input=n*9/10,Cached=n*7/10,Output=n/10,Reasoning=n/20,Requests=12 } });
                }
                files.Add(f);
            }
            for(int j=0;j<19;j++) {
                long n=new int[]{60,290,130,320,150,600,204,430,50,36,105,75,100,320,240,420,180,510,250}[j];
                files[0].Events.Add(new Sample { Key="s"+j, At=now-88+j*5,Count=new Usage{Total=n,Output=n,Requests=1} });
            }
            files[0].Tracking.History.Events.Add(new Compression{AtMs=(now-54)*1000,BeforeMs=(now-56)*1000,AfterMs=(now-53)*1000,Before=240000,After=36000,DurationMs=1234});
            for(int i=0;i<19;i++) {
                var sample=files[0].Events[7+i];
                sample.Count.Input=21000+i*1500;
                sample.Count.Total=sample.Count.Input+sample.Count.Output;
                sample.Count.Cached=sample.Count.Input*(i==7?38:i<7?99:Math.Min(99,69+i*2))/100;
            }
            var snap=Snapshot.Build(files,titles,now);
            var acct=new Account {Time=now,Limit=new Quota { Source="账户接口", Time=now-8,
                Windows=new List<Limit> { new Limit { Minutes=10080,Remaining=89, Reset=now+64*3600 } } }};
            for (int i=0;i<7;i++) acct.Days[Clock.Local(now-i*86400).ToString("yyyy-MM-dd")]=days[i];
            var board=new Widget(true);
            board.SetPreview(snap,acct,now);
            Ui.SaveImage(board.Win,"build/widget.png");
            board.SetPreview(snap,acct,now);
            Ui.SaveImage(board.Win,"build/widget.png");
            Check(board.Win.Text("MiniLimit").Text=="89%","mini quota binding");
            Check(board.Win.Text("FocusTitle").Text==labels[0] && board.Win.Text("ContextPct").Text=="49.5%" &&
                board.Win.Text("GenSpeed").Text=="≈90.0","live dashboard readings");
            board.Fold(true);
            Ui.SaveImage(board.Win,"build/mini.png");
            board.Fold(false);
            acct.Limit.Windows.Insert(0,new Limit{Minutes=300,Remaining=11,Reset=now+620});
            board.SetPreview(snap,acct,now);
            Ui.SaveImage(board.Win,"build/two-limits.png");
            string locked=null;
            var detail=new Inspector(()=>{},id=>locked=id);
            detail.Set(snap,now,acct,false);
            Ui.SaveImage(detail.Win,"build/inspector.png");
            Check(detail.Win.El<ListBox>("Rows").Items.Count==7,"sessions rendered");
            detail.Win.El<TextBox>("Search").Text="Windows";
            Check(detail.Win.El<ListBox>("Rows").Items.Count==1,"search");
            detail.Choose("Week",null);
            Check(detail.Win.El<ListBox>("Rows").Items.Count==7,"period switch");
            detail.Tab(true);
            Ui.SaveImage(detail.Win,"build/account.png");
            Check(detail.Win.El<StackPanel>("OfficialRows").Children.Count==7,"account dates");
            detail.Set(snap,now,acct,false,30,files[0].Id);
            detail.ShowLive();
            var rows=detail.Win.El<ListBox>("LiveRows");
            Check(rows.Items.Count==7 && detail.Win.Text("LiveSummary").Text.Contains("2 个"),"multi-session list and active count");
            Ui.SaveImage(detail.Win,"build/live.png");
            rows.SelectedIndex=1;
            Action<string> click=name=>detail.Win.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            click("LockThread");
            Check(locked==files[1].Id && detail.Win.Text("Following").Text.Contains(labels[1]),"lock selected thread");
            detail.Set(snap,now+2,acct,false,10,files[0].Id,locked);
            Check(((LiveEntry)rows.SelectedItem).Data.Id==locked && detail.Win.Text("LiveRateHeader").Text=="10 秒吞吐","stable selection during updates");
            click("FollowDesktop");
            Check(locked==null && ((LiveEntry)rows.SelectedItem).Data.Id==files[0].Id,"restore desktop follow");
            click("RunningOnly");
            Check(rows.Items.Count==2,"running filter");
            detail.Choose("Week",null);
            Check(detail.Win.El<Grid>("Live").Visibility==Visibility.Collapsed && detail.Win.El<Grid>("Sessions").Visibility==Visibility.Visible,"switch back to history");
            detail.ShowInsights("Cache",files[0].Id);
            Check(detail.Win.El<ListBox>("CompressionList").Items.Count==1 && detail.Win.Text("CompTitle").Text.Contains("1.234"),"compression detail rendered");
            Ui.SaveImage(detail.Win,"build/cache-analysis.png");
            detail.ShowInsights("Cache",files[3].Id);
            Check(detail.Win.El<ListBox>("CompressionList").Items.Count==0,"empty compression list");
            click("AllComp");
            Check(detail.Win.El<ListBox>("CompressionList").Items.Count==1 && detail.Win.Text("CacheTitle").Text.Contains("全部"),"global history view");
            click("OpenComp");
            Check(detail.Win.Text("CacheTitle").Text==labels[0] && detail.Win.Text("CompDetail").Text.Contains("38%"),"open originating thread");
            click("FollowCache");
            Check(!detail.Win.Btn("FollowCache").IsEnabled,"return to focus");
            detail.ShowInsights("Forecast",null);
            Check(detail.Win.El<StackPanel>("ForecastWindows").Children.Count==2,"separate forecast cards");
            Ui.SaveImage(detail.Win,"build/forecast.png");
            detail.ShowLive();
            Check(detail.Win.El<Grid>("Forecast").Visibility==Visibility.Collapsed,"leave insights");
            var band=new TaskbarBand(()=>{},null);
            band.Draw(acct.Limit,snap.Threads[files[0].Id],2,now);
            Check(band.Win.Text("BandQuota").Text=="11%" && band.Win.Text("BandContext").Text=="49.5%" && band.Win.Text("BandSpeed").Text.Contains("90.0"),"taskbar data");
            Ui.SaveImage(band.Win,"build/band.png");
            DiagnosticsLayout(snap,acct,now,files[0].Id,band);
            TrendLayout();
            SmartLayout();
            SettingsChecks16();
            Ui161Checks();
            Console.WriteLine("Passed "+checks+" checks including WPF rendering.");
        }
        [STAThread]
        static int Main(string[] args) {
            try {
                if (args.Contains("--notice-replay")) { ReplayNotices();return 0; }
                if (args.Contains("--live-layout")) { LiveLayout();return 0; }
                if (args.Contains("--live-trends")) { LiveTrends();return 0; }
                if (args.Contains("--live-smart")) { LiveSmart();return 0; }
                if (args.Contains("--live-pulse")) { Live16();return 0; }
                if (args.Contains("--running-health")) { RunningHealth();return 0; }
                if (args.Contains("--watch-check")) { WatchCheck();return 0; }
                if (args.Contains("--idle-replay")) { IdleReplay();return 0; }
                if (args.Contains("--bench-heap")) { HeapBenchmark(Report.Arg(args,"--bench-heap"),args.Contains("--no-cache"));return 0; }
                if (args.Contains("--bench-append")) { AppendBenchmark(Report.Arg(args,"--bench-append"));return 0; }
                if (args.Contains("--check-hotkey")) {
                    var app=new Application();
                    app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
                    new Widget(true).CheckRegistration();
                    return 0;
                }
                if (args.Contains("--scenario-replay")) { ReplayScenarios();return 0; }
                if (args.Contains("--test-notice")) { TestNativeNotice();return 0; }
                Verify(); LiveChecks(); InsightsChecks(); DiagnosticsChecks(); TrendChecks(); SmartChecks(); Verify16();
                History161Checks(); Index161Checks(); Layout(); return 0;
            }
            catch(Exception ex) {Console.WriteLine(ex);return 1;}
        }
    }
}
