using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Pulse {
    internal partial class Tests {
        static double MedianMillis(IEnumerable<double> values) {
            var sorted=values.OrderBy(x=>x).ToArray();
            return (sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])/2;
        }
        // Isolate live managed index size from WPF resources, kernel page
        // reclamation and display changes. A new test process is used per
        // sample. Collection is only requested inside this measurement.
        static void HeapBenchmark(string path,bool noCache) {
            var subject=Assembly.LoadFrom(Path.GetFullPath(path));
            var kind=subject.GetType("Pulse.UsageIndex");
            var root=Locations.Home;
            var cache=noCache?null:Path.GetFullPath(@"build\heap-data");
            var scan=kind.GetMethod("Scan");
            var version=subject.GetName().Version;
            var db=Activator.CreateInstance(kind,new object[]{root,cache,null});
            long empty=GC.GetTotalMemory(true);
            var sw=new Stopwatch();
            object snapshot;
            double cpu;
            using(var process=Process.GetCurrentProcess()) {
                var before=process.TotalProcessorTime;
                sw.Start();
                snapshot=scan.Invoke(db,new object[]{null});
                sw.Stop();
                cpu=(process.TotalProcessorTime-before).TotalMilliseconds;
            }
            var type=snapshot.GetType();
            var aggregate=type.GetMethod("Between").Invoke(snapshot,new object[]{DateTime.MinValue,DateTime.MaxValue});
            var counts=aggregate.GetType();
            Check((int)type.GetField("Unreadable").GetValue(snapshot)==0 &&
                  (int)type.GetField("BadLines").GetValue(snapshot)==0,"complete scan for heap benchmark");
            long retained=GC.GetTotalMemory(true)-empty;
            Console.WriteLine("Managed index "+version+" files="+type.GetField("Files").GetValue(snapshot)+
                " hits="+kind.GetProperty("WarmReads").GetValue(db,null)+" requests="+counts.GetField("Requests").GetValue(aggregate)+
                " total="+counts.GetField("Total").GetValue(aggregate)+" bytes="+retained+
                " MiB="+(retained/1048576.0).ToString("0.000")+" ms="+sw.ElapsedMilliseconds+
                " CPU_ms="+cpu.ToString("0.00"));
            GC.KeepAlive(db);GC.KeepAlive(snapshot);
        }
        // Reproduce actual load per append without modifying the user's files.
        // Re-encode only counters and times. Replace all identifiers by ordinals.
        static void AppendBenchmark(string original) {
            var db=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p5cache"));
            var source=db.Scan();
            Check(source.BadLines==0 && source.Unreadable==0,"real sources available for benchmark");
            var current=source.Threads[Environment.GetEnvironmentVariable("CODEX_THREAD_ID")];
            const int tail=48;
            Check(current.Samples.Count>tail,"current request suffix");
            string folder=Path.GetFullPath("build/tests-"+Guid.NewGuid().ToString("N"));
            var logs=Directory.CreateDirectory(Path.Combine(folder,"sessions")).FullName;
            var suffix=new List<KeyValuePair<long,string>>();
            var encoding=new UTF8Encoding(false);
            string target=null;
            long total=0,record=0;
            int threads=0;
            foreach(var t in source.Threads.Values) {
                string id=(++threads).ToString();
                string file=Path.Combine(logs,id+".jsonl");
                bool mine=t.Id==current.Id;
                if(mine) target=file;
                using(var stream=new StreamWriter(file,false,encoding)) {
                    stream.Write(Envelope(Clock.Now,"session_meta",new {id=id,session_id=id}));
                    for(int i=0;i<t.Samples.Count;i++) {
                        var sample=t.Samples[i];var u=sample.Count;
                        string line=Envelope(sample.At,"token_usage_record",new {thread_id=id,session_id=id,response_id=(++record).ToString(),
                            usage=new {input_tokens=u.Input,output_tokens=u.Output,cached_input_tokens=u.Cached,
                                reasoning_output_tokens=u.Reasoning,total_tokens=u.Total}});
                        if(mine && i>=t.Samples.Count-tail) suffix.Add(new KeyValuePair<long,string>(u.Total,line));
                        else { stream.Write(line);total+=u.Total; }
                    }
                }
            }
            var old=Assembly.LoadFrom(Path.GetFullPath(original));
            var oldType=old.GetType("Pulse.UsageIndex");
            var before=Activator.CreateInstance(oldType,new object[]{folder,null,null});
            var scan=oldType.GetMethod("Scan");
            var changed=oldType.GetMethod("Changed");
            Func<bool,long> prior=append=>{
                var obj=append && changed!=null ? changed.Invoke(before,new object[]{new[]{target}}) : scan.Invoke(before,new object[]{null});
                var count=obj.GetType().GetMethod("Between").Invoke(obj,new object[]{DateTime.MinValue,DateTime.MaxValue});
                return (long)count.GetType().GetField("Total").GetValue(count);
            };
            var newer=new UsageIndex(folder,null);
            Check(prior(false)==total && newer.Scan().Between(DateTime.MinValue,DateTime.MaxValue).Total==total,"identical initial snapshots");
            var times=new List<double>[] {new List<double>(),new List<double>()};
            var cpu=new double[2];
            var collections=new int[2];
            using(var process=Process.GetCurrentProcess()) for(int i=0;i<tail;i++) {
                File.AppendAllText(target,suffix[i].Value,encoding);
                total+=suffix[i].Key;
                for(int j=0;j<2;j++) {
                    int test=(i+j)%2;
                    TimeSpan spent=process.TotalProcessorTime;
                    int gc=GC.CollectionCount(0);
                    var sw=Stopwatch.StartNew();
                    long n=test==0?prior(true):newer.Changed(new[]{target}).Between(DateTime.MinValue,DateTime.MaxValue).Total;
                    sw.Stop();
                    cpu[test]+=(process.TotalProcessorTime-spent).TotalMilliseconds;
                    collections[test]+=GC.CollectionCount(0)-gc;
                    Check(total==n,"append "+i+", baseline and candidate agree");
                    times[test].Add(sw.Elapsed.TotalMilliseconds);
                }
            }
            Check(newer.Changes==tail && newer.LastRead==1 && newer.Incremental>=tail-1,"one-file append path");
            if(changed!=null) {
                int oldAppends=(int)oldType.GetProperty("Incremental").GetValue(before,null);
                Check(oldAppends>=tail-1,"reference uses its incremental path");
                Console.WriteLine("Reference single-file updates: "+oldAppends+" / "+tail);
            } else Console.WriteLine("Reference version has no incremental method; using Scan().");
            long all=source.Between(DateTime.MinValue,DateTime.MaxValue).Total;
            Check(total==all,"all counters restored");
            Console.WriteLine("Counter-only real workload: "+record+" records, "+threads+" anonymized files, "+tail+
                " current-thread appends, "+newer.Incremental+" single-file updates, verified total "+total);
            for(int i=0;i<times.Length;i++)
                Console.WriteLine((i==0?"Original "+old.GetName().Version:"Candidate "+typeof(UsageIndex).Assembly.GetName().Version)+" median "+
                    MedianMillis(times[i]).ToString("0.000")+" ms, p95 "+times[i].OrderBy(x=>x).ElementAt((int)Math.Ceiling(tail*.95)-1).ToString("0.000")+
                    " ms, mean "+times[i].Average().ToString("0.000")+" ms, CPU total "+cpu[i].ToString("0.00")+
                    " ms, young collections "+collections[i]);
        }
        // Replay 10 minutes without new events in real WPF controls. Use identical
        // frozen snapshots and UI layout. External shell, network and sleep are
        // deliberately outside this microbenchmark.
        static void IdleReplay() {
            var app=new Application();app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            var db=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p5cache"));
            var s=db.Scan();
            string id=Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
            var w=new Widget(true);w.SelectPreview(id);
            var bar=new TaskbarBand(()=>{},null);
            var clock=Clock.Now+1800;
            var item=s.Threads[id];
            Check(!item.Live.Active(clock),"quiet time");
            w.SetPreview(s,null,clock);
            FrameworkElement layout=(FrameworkElement)w.Win.Content;
            layout.Measure(new Size(w.Win.Width,double.PositiveInfinity));
            layout.Arrange(new Rect(layout.DesiredSize));layout.UpdateLayout();
            Action<long> render=at=>{
                w.RenderAgain(at);
                bar.Draw(s.LocalQuota,item,0,at);
                layout.UpdateLayout();
            };
            render(clock);
            var all=new Dictionary<string,List<double>>();
            using(var self=Process.GetCurrentProcess()) {
                for(int rep=0;rep<3;rep++) {
                    var labels=new[]{"fast","auto","eco"};
                    for(int i=0;i<3;i++) {
                        string setting=labels[(i+rep)%3];
                        var plan=Cadence.Choose(new PulseOptions{Power=setting},false,false,false,true);
                        int ticks=0;
                        var spent=self.TotalProcessorTime;
                        var sw=Stopwatch.StartNew();
                        for(int j=0;j<600;j+=plan.Seconds) {render(clock+j);ticks++;}
                        sw.Stop();
                        double cpu=(self.TotalProcessorTime-spent).TotalMilliseconds;
                        if(!all.ContainsKey(setting)) all[setting]=new List<double>();
                        all[setting].Add(cpu);
                        Console.WriteLine(setting+" refresh="+ticks+" cpu_ms="+cpu.ToString("0.00")+" elapsed_ms="+sw.ElapsedMilliseconds);
                    }
                }
            }
            foreach(var row in all) Console.WriteLine(row.Key+" median CPU ms for 600s WPF render schedule="+MedianMillis(row.Value));
        }
        // Exercise real FileSystemWatcher callbacks and the WPF dispatcher.
        // Only the temporary anonymous counters are changed. No real sleep,
        // power change, tray, window, notification or login change is needed.
        static void WatchCheck() {
            var app=new Application();app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            string root=Path.GetFullPath("build/tests-"+Guid.NewGuid().ToString("N"));
            string folder=Directory.CreateDirectory(Path.Combine(root,"sessions")).FullName;
            string path=Path.Combine(folder,"probe.jsonl");
            var src=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p5cache")).Scan();
            var mine=src.Threads[Environment.GetEnvironmentVariable("CODEX_THREAD_ID")];
            var rows=mine.Samples.Where(x=>x.At<Clock.Now-900).OrderByDescending(x=>x.At).Take(4).Reverse().ToList();
            Check(rows.Count==4,"four historic requests");
            var lines=rows.Select((x,i)=>Record(x.At,"probe","record"+i,(int)x.Count.Input,(int)x.Count.Output,"probe")).ToArray();
            var totals=Enumerable.Range(1,4).Select(n=>rows.Take(n).Sum(x=>x.Count.Total)).ToArray();
            Check(rows.All(x=>x.Count.Total==x.Count.Input+x.Count.Output),"record counters round-trip");
            File.WriteAllText(path,Envelope(rows[0].At-20,"session_meta",new{id="probe",session_id="probe"})+lines[0]);
            new Widget(true).WatchWorkload(root,path,lines,totals);
        }
        static void RunningHealth() {
            var app=new Application();app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            var h=Json.Codec.Deserialize<MonitorHealth>(StatusProbe.Read(Locations.Key(Locations.Home)));
            Check(h.Files>0 && h.Errors==0 && h.BadLines==0 && h.Matched,"running process readback");
            Check(h.Traffic.ModelRequests==0 && h.Traffic.ModelTokens==0,"observed read methods only");
            var draft=new Draft(new PulseOptions(),new SmartSettings()){Span=30,Band=true};
            var ui=new SettingsCenter(draft,()=>h,x=>null,()=>"");
            ui.Go(5);Ui.SaveImage(ui.Win,"build/actual-running.png");
            Console.WriteLine("Resident health rendered: "+h.Mode+", files "+h.Files+", monitor calls "+h.Traffic.ModelRequests);
        }
    }
    internal sealed partial class Widget {
        internal void RenderAgain(long at) {Render(at);}
        static void PumpUntil(Func<bool> condition,string description) {
            var f=new DispatcherFrame();
            var stop=Stopwatch.StartNew();
            var check=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(10)};
            check.Tick+=(sender,e)=>{if(condition() || stop.ElapsedMilliseconds>12000) f.Continue=false;};
            check.Start();
            try { Dispatcher.PushFrame(f); } finally {check.Stop();}
            if(!condition()) throw new Exception("Timed out testing "+description);
        }
        internal void WatchWorkload(string root,string path,string[] lines,long[] totals) {
            prefs.CustomRoot=root;prefs.Battery=false;prefs.Power="eco";
            alerts.Settings(true,true);bandEnabled=false;
            index=new UsageIndex(root,Path.Combine(root,"cache"));
            Func<long> count=()=>data.Between(DateTime.MinValue,DateTime.MaxValue).Total;
            Action<int> verify=i=>{
                if(failure!=null || data.BadLines+data.Unreadable>0 || count()!=totals[i])
                    throw new Exception("Unexpected usage after event "+i);
            };
            Watch();
            try {
                Win.Dispatcher.BeginInvoke(new Action(Tick));
                PumpUntil(()=>!firstScan && !scanning,"first scan");
                verify(0);Tune(Clock.Now);
                if(!pace.Idle || pace.Seconds!=20 || !watchingLive) throw new Exception("Expected eco idle");
                var timer=Stopwatch.StartNew();
                File.AppendAllText(path,lines[1]);
                PumpUntil(()=>!scanning && count()==totals[1],"watcher wake without a polling tick");
                verify(1);
                if(pace.Idle || pace.Seconds!=3 || index.LastRead!=1) throw new Exception("Expected active eco");
                Console.WriteLine("Eco idle 20s -> active 3s, real append to refreshed usage in "+timer.ElapsedMilliseconds+" ms");
                SessionSwitched(null,new SessionSwitchEventArgs(SessionSwitchReason.SessionLock));
                PumpUntil(()=>pace.Paused,"simulated lock");
                File.AppendAllText(path,lines[2]);
                PumpUntil(()=>{lock(changedFiles) return changedFiles.Count>0 || dirty!=0;},"write during lock");
                Tick();verify(1);
                PowerChanged(null,new PowerModeChangedEventArgs(PowerModes.Suspend));
                SessionSwitched(null,new SessionSwitchEventArgs(SessionSwitchReason.SessionUnlock));
                PumpUntil(()=>suspended && !locked,"unlock while suspended");
                File.AppendAllText(path,lines[3]);Tick();verify(1);
                PowerChanged(null,new PowerModeChangedEventArgs(PowerModes.Resume));
                PumpUntil(()=>!pace.Paused && !scanning && count()==totals[3],"catch-up on resume");verify(3);
                prefs.Power="auto";latestWrite=0;Tune(Clock.Now);
                if(!pace.Idle || pace.Seconds!=10 || busy || !offline) throw new Exception("Expected offline adaptive idle");
                Console.WriteLine("Simulated lock + suspend pending writes coalesced, resume correct, adaptive idle 10s, verified "+count()+" tokens");
            } finally {
                quitting=true;
                foreach(var w in watchers) w.Dispose();
                timer.Stop();
            }
        }
    }
}
