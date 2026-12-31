using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Pulse {
    internal partial class Tests {
        static Quota Point16(long at,long reset,double used,int mins=10080,string plan="sample") {
            return new Quota{Time=at,Source="会话记录",Plan=plan,Windows=new List<Limit>{
                new Limit{Minutes=mins,Reset=reset,Remaining=100-used}}};
        }
        static void ForecastChecks16() {
            long at=Stamp(new DateTime(2026,12,30,18,0,0,DateTimeKind.Local)),reset=at+80*3600;
            var set=new Snapshot();
            var cases=new List<Quota>();
            for(int i=0;i<32;i++) cases.Add(Point16(at-3600*(31-i),reset,4+i*2));
            set.Quotas.AddRange(cases);
            var t=set.Threads["a"]=new ThreadStats{Id="a",Root="a"};
            var b=set.Threads["b"]=new ThreadStats{Id="b",Root="a"};
            var c=set.Threads["c"]=new ThreadStats{Id="c",Root="c"};
            foreach(var x in cases) {
                t.Samples.Add(new Sample{At=x.Time,Count=new Usage{Total=100}});
                b.Samples.Add(new Sample{At=x.Time,Count=new Usage{Total=40000}});
            }
            c.Samples.Add(new Sample{At=at-600,Count=new Usage{Total=123}});
            c.Samples.Add(new Sample{At=at+1,Count=new Usage{Total=123}});
            var q=cases.Last();
            var f=PersonalForecast.All(set,q,at,true).Single();
            Check(f.Roots==1 && f.Segment==3 && f.SameSegment>0,"recent roots merge child and exclude left boundary and future");
            Check(f.Month.Hours==31 && f.Month.Comparable==27 && f.Month.Intervals==23 && f.Month.Hits==23,"nonoverlap and honest calibration warmup");
            Check(f.Month.Baseline==f.Month.Personal && f.Month.Gain==0 && f.Method=="正常情景" && f.Month.Selected==0,"tie retains normal");
            Check(f.Next==2 && f.Low==1.5 && f.High==2.5 && f.Trials.Last().Actual==2,"quota points, calibrated range");
            Check(f.Trials.Take(8).All(x=>!x.Low.HasValue) && f.Trials.All(x=>x.End-x.At==3600),"no hindsight radius");
            string before=Json.Codec.Serialize(f);
            set.Quotas.Add(Point16(at+1,reset,97));
            set.Quotas.Add(Point16(at-8000,reset,90,10080,"other"));
            set.Quotas.Add(Point16(at-8000,reset,84,300));
            set.Quotas.Add(Point16(cases[7].Time,reset-1,11));
            set.Quotas.Reverse();
            foreach(var k in t.Samples) k.Count.Total*=600;
            Check(before==Json.Codec.Serialize(PersonalForecast.All(set,q,at,true).Single()),"plan, duration, duplicate, future events and token amounts do not leak");
            var prior=cases[19];
            var cut=PersonalForecast.All(set,prior,prior.Time,true)[0];
            Check(cut.Month.Hours==19 && f.Trials.Take(19).Select(x=>Json.Codec.Serialize(x)).SequenceEqual(cut.Trials.Select(x=>Json.Codec.Serialize(x))),
                "predictions unchanged when replay is truncated");
            var stale=PersonalForecast.All(set,q,at+1900)[0];
            Check(stale.Next==null && stale.Reason.Contains("过旧"),"stale forecast suppressed");
            Check(PersonalForecast.All(set,q,reset)[0].Next==null,"expired forecast suppressed");
            Check(!PersonalForecast.All(new Snapshot(),q,at)[0].Low.HasValue,"no intervals with missing data");
            Check(PersonalForecast.All(set,null,at).Length==0,"missing quota");
            var brief=PersonalForecast.All(set,Point16(at,at+1200,20),at)[0];
            Check(brief.Next.HasValue && brief.Through==at+1200 && !brief.Low.HasValue,"partial horizon before reset");
            var sparse=new Snapshot();
            sparse.Quotas.Add(Point16(at-3800,reset,20));sparse.Quotas.Add(q);
            Check(PersonalForecast.All(sparse,q,at)[0].Month.Hours==0,"sparse endpoint rejected");
            sparse.Quotas[0]=Point16(at-3650,reset,20);
            sparse.Quotas.Add(Point16(at-1000,reset,60));
            sparse.Quotas.Add(Point16(at-920,reset,30));
            Check(PersonalForecast.All(sparse,q,at)[0].Month.Hours==0,"revised readings excluded");
            sparse.Quotas.RemoveAt(3);
            Check(PersonalForecast.All(sparse,q,at)[0].Month.Hours==1,"allow 60-63 minute pairs");
            sparse.BadLines=1;
            Check(!PersonalForecast.All(sparse,q,at)[0].Next.HasValue,"incomplete index does not predict");
            var last=new ForecastScore{Comparable=8,Gain=.4,GainSE=.08};
            Check(PersonalForecast.Prefer(last,last),"select improved method");
            Check(!PersonalForecast.Prefer(new ForecastScore{Comparable=4,Gain=-.1},last),"recent degradation falls back");
            last.GainSE=.6;
            Check(!PersonalForecast.Prefer(last,last),"no change within one standard error");
            var train=new Snapshot();
            // Each day has an hour of activity after a slower overnight cycle.
            for(int i=24;i>=0;i--) {
                long a=at-i*86400;
                train.Quotas.Add(Point16(a,a+7200,2,300));
                train.Quotas.Add(Point16(a+3600,a+7200,10,300));
            }
            var learnt=PersonalForecast.All(train,train.Quotas[train.Quotas.Count-2],at,true)[0];
            Check(learnt.Method=="个人习惯" && learnt.Next>learnt.Normal && learnt.Month.Selected>0 &&
                learnt.Month.Applied<learnt.Month.Baseline && learnt.RemainingAtReset>=0,"walk-forward model wins on systematic usage");
            Check(learnt.Month.Hours==24 && learnt.Week.Hours==7 && learnt.Trials.First().Personal==learnt.Trials.First().Baseline,"7/30 windows and cold fallback");
        }
        static void PolicyChecks16() {
            var opts=new PulseOptions();
            var fast=Cadence.Choose(opts,true,false,false,true);
            var idle=Cadence.Choose(opts,false,false,false,true);
            Check(fast.Query==300 && fast.Seconds==1 && fast.Workers==3,"active update cadence");
            Check(idle.Query==900 && idle.Seconds==10 && idle.Discovery==60,"idle cadence");
            Check(Cadence.Choose(opts,false,true,false,true).Seconds==20 && Cadence.Choose(opts,true,true,false,true).Workers==1,"battery reduces frequency and workers");
            Check(Cadence.Choose(opts,true,true,true,true).Paused,"lock or suspend");
            opts.Power="fast";opts.Battery=false;
            Check(!Cadence.Choose(opts,false,true,false,true).Idle,"opt out on battery");
            opts.Power="eco";opts.IdleSeconds=30;
            Check(Cadence.Choose(opts,false,false,false,true).Seconds==30 && Cadence.Choose(opts,true,false,false,true).Query==1200,"force eco");
            Check(Cadence.Choose(opts,false,false,false,false).Seconds<=8,"fallback poll without watch");
            var bad=PulseOptions.Load(Json.Parse(@"{""Power"":""unknown"",""Drop"":0,""QueryMinutes"":-9,""IdleSeconds"":1,""Spike"":0}"));
            Check(bad.Power=="auto" && bad.Drop==15 && bad.QueryMinutes==5 && bad.IdleSeconds==10 && bad.Spike==3,"sane defaults for malformed preferences");
            Check(SmartSettings.ValidKey(75,3) && SmartSettings.ValidKey(123,6) && !SmartSettings.ValidKey(65,0) &&
                !SmartSettings.ValidKey(49,7),"shortcut modifiers and key range");
            var custom=new SmartSettings{Shortcut=true,CustomKey=75,Modifiers=3};
            Check(SmartSettings.Load(Json.Parse(Json.Codec.Serialize(custom))).ShortcutName()=="Ctrl + Alt + K","custom shortcut reloads");
            var band=new System.Drawing.Rectangle(0,1050,1920,30);
            var work=new System.Drawing.Rectangle(0,0,1920,1050);
            var screen=new System.Drawing.Rectangle(0,0,1920,1080);
            var left=TaskbarSpace.Choose(screen,work,band,new List<System.Drawing.Rectangle>(),1,"left");
            var right=TaskbarSpace.Choose(screen,work,band,new List<System.Drawing.Rectangle>(),1,"right");
            Check(left.Bounds.Left<right.Bounds.Left && !left.Inside && !right.Inside && work.Contains(left.Bounds) && work.Contains(right.Bounds),"safe edge positions");
            long now=FlowEnd/1000,reset=now+3600;
            var hub=new NoticeHub(now*1000-1);
            Action<int,double> level=(delta,remaining)=>hub.ObserveLimit(Point16(now+delta,reset,100-remaining),(now+delta)*1000,false);
            level(0,90);level(1,40);
            Check(hub.Items.Count==0,"quiet startup and disabled 50 percent");
            level(2,20);level(3,23);level(4,17);
            Check(hub.Items.Count==1 && hub.Items[0].Budget && hub.Items[0].Title.Contains("20%"),"one per crossing including rebound");
            level(5,4);level(6,0);
            Check(hub.Items.Count==2 && hub.Items[0].Title.Contains("5%"),"coalesce jumps");
            reset+=86400;level(7,70);level(8,9);
            Check(hub.Items.Count==3 && hub.Items[0].Title.Contains("10%"),"new cycle restarts thresholds");
            hub.DiscardSource();level(9,4);
            Check(hub.Items.Count==0,"switching source does not leak notifications");
            var data=FlowSet(FlowEnd);
            foreach(var rule in new[]{2,5,8}) {
                var o=new PulseOptions{Spike=rule,Drop=20};
                var check=Attribution.Detect(data,FlowEnd,o).First(p=>p.Baseline && p.Recent.Uncached>=30000);
                Check(check.Spike==(check.Ratio>=rule) && check.CacheDrop==(check.DropPoints>=20 && check.Prior.Hit>=50),"configured pressure thresholds");
            }
        }

        static void TrafficChecks16() {
            string day="2026-12-31";
            var rpc=new ReadOnlyRpc(()=>day);
            var output=new StringWriter();
            string[] allowed={"initialize","initialized","account/rateLimits/read","account/usage/read"};
            foreach(string method in allowed) rpc.Write(output,method);
            var packets=output.ToString().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            Check(packets.Select(p=>Json.Parse(p).Str("method")).SequenceEqual(allowed),"known read-only messages");
            Check(Json.Parse(packets[0]).Obj("params").Obj("clientInfo").Str("version")==typeof(ReadOnlyRpc).Assembly.GetName().Version.ToString(3) &&
                packets.Skip(1).All(p=>!Json.Parse(p).ContainsKey("params")),"no user text or arbitrary parameters");
            string sent=output.ToString();
            foreach(string method in new[]{"thread/start","turn/start","review/start","thread/compact/start","account/login/start",
                "account/rateLimits/read\n","initialized\"}",null,""}) {
                bool refused=false;
                try {rpc.Write(output,method);} catch(InvalidOperationException) {refused=true;}
                Check(refused && output.ToString()==sent,"fails closed before writing");
            }
            var stats=rpc.Snapshot();
            Check(stats.Blocked==9 && stats.Started==1 && stats.Usage==1 && stats.Limits==1 && stats.ModelRequests==0 && stats.ModelTokens==0,"audit counts");
            stats.Sent["other"]=1;
            Check(stats.ModelRequests==1 && stats.ModelTokens==null && rpc.Snapshot().ModelRequests==0,"fail unknown counts; immutable audit");
            day="2027-01-01";
            Check(rpc.Snapshot().Sent.Count==0 && rpc.Snapshot().Blocked==0,"midnight counter reset");
        }
        static void IndexChecks16() {
            string dir=Path.Combine("build","tests-"+Guid.NewGuid().ToString("N"));
            string home=Path.GetFullPath(dir), folder=Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName;
            string cache=Path.Combine(dir,"cache");
            string path=Path.Combine(folder,"one.jsonl"),two=Path.Combine(folder,"two.jsonl");
            long at=FlowEnd/1000;
            string a=Envelope(at-10,"session_meta",new {id="one",session_id="one",cwd="C:"+@"\项目组\abc"})+
                Envelope(at-9,"event_msg",new {type="task_started",turn_id="turn1"})+Record(at-8,"one","first",22,3,"one");
            string b=Record(at-7,"two","other",50,20,"two");
            File.WriteAllText(path,a);File.WriteAllText(two,b);
            var db=new UsageIndex(home,cache,()=>at);
            var old=db.Scan();
            string bin=Path.Combine(home,"cache","index-v"+FileState.Format,Locations.Key(home));
            Check(Directory.GetFiles(bin,"*.bin").Length==2 && db.Pruned==0 && db.WriteErrors==0,"relative cache paths not pruned");
            var restored=new UsageIndex(home,cache,()=>at);
            Check(restored.Scan().Threads["one"].Project=="abc" && restored.WarmReads==2 && restored.DiskReads==0,"warm full reuse");
            var extra=Record(at-6,"one","new",12,7,"one");
            File.AppendAllText(path,extra.Substring(0,12));
            var partial=db.Changed(new[]{path,path});
            Check(partial.Threads["one"].Samples.Count==1 && old.Threads["two"]==partial.Threads["two"],"unchanged threads shared and partial line deferred");
            File.AppendAllText(path,extra.Substring(12));
            var next=db.Changed(new[]{path});
            Check(next.Threads["one"].Samples.Count==2 && old.Threads["one"].Samples.Count==1 && next.Threads["two"]==old.Threads["two"] &&
                db.LastRead==1 && db.Changes==2,"incremental append with snapshot isolation");
            Check(next.Between(DateTime.MinValue,DateTime.MaxValue).Total==114 && Snapshot.Speed(next.Recent,at,30)==1,"incremental day and speed");
            Check(db.Changed(new[]{path})==next && db.LastRead==0,"duplicate watcher event no reread");
            File.AppendAllText(two,Record(at-4,"two","new",12,7,"two"));
            var dup=db.Changed(new[]{two});
            Check(dup.Duplicates==1 && dup.Between(DateTime.MinValue,DateTime.MaxValue).Total==114,"conflicting keys use canonical merge");
            File.WriteAllText(path,a);
            var shrink=db.Changed(new[]{path});
            Check(shrink.Duplicates==0 && shrink.Threads["two"].Samples.Count==2,"truncation promotes duplicates");
            string extraFile=Path.Combine(folder,"three.jsonl");
            File.WriteAllText(extraFile,Record(at-3,"three","last",6,1,"three"));
            Check(db.Changed(new[]{extraFile}).Files==3,"discover created file");
            string blob=Path.Combine(bin,Locations.Key(extraFile.ToUpperInvariant())+".bin");
            var stored=File.ReadAllBytes(blob);stored[stored.Length-1]^=9;File.WriteAllBytes(blob,stored);
            var recover=new UsageIndex(home,cache,()=>at);
            Check(recover.Scan().Files==3 && recover.Invalid==1 && recover.WriteErrors==0,"corrupt digest falls back to source");
            var fresh=new UsageIndex(home,cache,()=>at);fresh.Scan();
            Check(fresh.WarmReads==3 && fresh.Invalid==0,"healed index");
            string untouched=Path.Combine(bin,new string('A',32)+".bin");
            File.WriteAllText(untouched,"foreign content");
            File.Move(extraFile,extraFile+".saved");
            var off=new UsageIndex(home,cache,()=>at){Maintain=false};off.Scan();
            Check(off.Pruned==0 && File.Exists(blob),"maintenance opt out");
            var prune=new UsageIndex(home,cache,()=>at);prune.Scan();
            Check(prune.Pruned==1 && !File.Exists(blob) && File.ReadAllText(untouched)=="foreign content" &&
                File.ReadAllText(extraFile+".saved").Contains("last"),"only signed-format orphan index removed");
            var full=prune.Rebuild(cache);
            Check(full.Scan().Files==2 && full.WarmReads==0 && full.DiskReads==2,"manual rebuild bypasses cache");
            var text=Encoding.UTF8.GetBytes(Envelope(at,"event_msg",new {type="error",error=new {codex_error_info="rate_limit_exceeded"}}));
            Check(EventReader.Read(text,0,text.Length).Obj("payload").Obj("error").Str("codex_error_info")=="rate_limit_exceeded",
                "unusual error details decoded");
            string json=Envelope(at,"token_usage_record",new {thread_id="one",turn_id="T",response_id="id",other=new object[]{"abc",123,null},
                usage=Count(1234,45),session_id="one",input="secret",message="never cache me"});
            text=Encoding.UTF8.GetBytes("xxxx"+json+"tail");
            var decoded=EventReader.Read(text,4,text.Length-8);
            Check(decoded.Obj("payload").Obj("usage").Num("input_tokens")==1234 &&
                !decoded.Obj("payload").ContainsKey("message") && !decoded.Obj("payload").ContainsKey("input"),"bounded JSON projection drops text");
            foreach(string terminal in new[]{"turn_aborted","task_cancelled","turn_cancelled","turn_failed"}) {
                var track=new LiveTrack();
                track.Observe(Json.Parse(Envelope(at,"event_msg",new {type="task_started",turn_id="x"})),at*1000);
                track.Observe(Json.Parse(Envelope(at+5,"event_msg",new {type=terminal,turn_id="x",duration_ms=4992})),at*1000+5000);
                var stopped=track.Finished.Single();
                Check(stopped.ReportedMs==4992 && stopped.Reading.EndedMs-stopped.Reading.StartedMs==5000 &&
                    stopped.Reading.Phase==(terminal=="turn_failed"?"失败":"已中断"),"preserve duration and terminal status "+terminal);
            }
            foreach(var pair in new Dictionary<string,long>{{"1700000001.8494952",1700000001849},
                    {"1700000002.3274982",1700000002327},{"1700000000.111501",1700000000112},
                    {"1700000000.1185000",1700000000118},{"1.7000000023274982e9",1700000002327}}) {
                text=Encoding.UTF8.GetBytes("{\"payload\":{\"internal_chat_message_metadata_passthrough\":{\"create_time\":"+pair.Key+"}}}");
                var msg=EventReader.Read(text,0,text.Length).Obj("payload");
                Check(LiveTrack.Created(msg)==pair.Value,"preserve submillisecond values around midpoint "+pair.Key);
            }
        }
        static void Verify16() {
            ForecastChecks16();PolicyChecks16();TrafficChecks16();IndexChecks16();
            Console.WriteLine("Passed "+checks+" checks through local forecast, power and read-only contract.");
        }

        static void SettingsChecks16() {
            var opt=new PulseOptions();
            var draft=new Draft(opt,new SmartSettings()){Span=30,Top=true,Band=true,Background=true};
            var h=MonitorHealth.Build(new Snapshot(),null,null,null,Clock.Now,null,new Traffic(),new ResourceMeter(),
                true,"",null,Cadence.Choose(opt,false,false,false,true),2);
            Check(h.Checks.Any(x=>x.Name=="会话日志" && x.Warn) && !h.Matched && h.Traffic.ModelTokens==0,"empty directory self-check");
            var ui=new SettingsCenter(draft,()=>h,x=>"test-only",()=>"test-only");
            Action<string> hit=key=>ui.Controls[key].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hit("hidden");hit("offline");hit("seconds.1");
            Check(draft.Options.StartHidden && draft.Options.Offline && !opt.Offline && draft.Span==10,"draft does not change the running config");
            hit("lang.1");
            Check(ui.Win.Text("Heading").Text=="General","settings language change");
            hit("lang.0");ui.Go(1);hit("alpha.0");hit("place.2");hit("hover");hit("mode.2");hit("accent.1");
            Check(draft.Smart.Alpha==65 && draft.Options.Placement=="right" && !draft.Smart.Hover && draft.Smart.Mode=="rolling" &&
                draft.Options.Accent=="blue","appearance controls");
            ui.Go(2);hit("mute");hit("quota.50");hit("quota.5");hit("spike.2");hit("drop.0");hit("cooldown.4");
            Check(draft.Muted && draft.Options.Notify50 && !draft.Options.Notify5 && draft.Options.Spike==4 && draft.Options.Drop==5 &&
                draft.Options.Cooldown==120,"notification controls");
            ui.Go(3);hit("power.2");hit("battery");hit("idlePoll.3");hit("query.2");hit("maintenance");
            Check(draft.Options.Power=="eco" && !draft.Options.Battery && draft.Options.IdleSeconds==30 &&
                draft.Options.QueryMinutes==15 && !draft.Options.Maintain,"power controls");
            ui.Go(4);hit("rebuild");Check(ui.Win.Text("Status").Text=="test-only","index control");
            ui.Go(5);Check(ui.Win.Text("Heading").Text=="监控自检" && ui.Controls.ContainsKey("saveHealth"),"health navigation");
            var copy=PulseOptions.Load(Json.Parse(Json.Codec.Serialize(draft.Options)));
            Check(copy.Power=="eco" && copy.Notify50 && !copy.Notify5 && copy.Spike==4 && copy.StartHidden && copy.Offline,"options roundtrip");
            var text=Json.Codec.Serialize(h);
            Check(!text.Contains(Locations.Home) && !text.Contains("thread_id") && !text.Contains("selected"),"diagnostics redacted");
        }
        static void Live16() {
            var app=new Application();app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            string id=Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
            var idx=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p5cache"));
            var s=idx.Scan();
            Check(s.Threads.ContainsKey(id) && s.LocalQuota!=null && s.BadLines==0 && s.Unreadable==0,"real logs match");
            long now=Clock.Now;
            var focus=FocusInfo.Resolve(s,now,null,id);
            Check(focus.Thread.Id==id,"current conversation");
            var panel=new Inspector(()=>{});
            panel.Set(s,now,null,false,30,null,id);
            panel.ShowInsights("Forecast",null);
            Ui.SaveImage(panel.Win,"build/actual-personal.png");
            var p=PersonalForecast.All(s,s.LocalQuota,now)[0];
            Check(p.Month.Hours>0,"real data has completed hourly labels");
            var draft=new Draft(new PulseOptions(),new SmartSettings()){Span=30,Top=true,Band=true,Background=true};
            var h=MonitorHealth.Build(s,s.LocalQuota,null,focus,now,idx,new Traffic(),new ResourceMeter(),
                true,Locations.Home,null);
            var ui=new SettingsCenter(draft,()=>h,x=>null,()=>"");
            for(int i=0;i<6;i++) {
                if(i==4) continue;
                ui.Go(i);
                Ui.SaveImage(ui.Win,"build/actual-settings"+i+".png");
            }
            Console.WriteLine("Real session, WPF forecast & preferences, "+s.Files+" files / "+p.Month.Hours+" pairs, selected "+p.Method+
                " next="+p.Next+" range="+p.Low+".."+p.High+" at "+Clock.Local(s.LocalQuota.Time).ToString("s"));
        }
    }
}
