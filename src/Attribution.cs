using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace Pulse {
    // All ranges use (start, end] in UTC milliseconds. A response belongs
    // to exactly one project, session, thread and turn at its recorded time.
    internal class Spend {
        public Usage Count=new Usage();
        public long Uncached {get{return Math.Max(0,Count.Input-Count.Cached);}}
        public double? Hit {get{return Count.Input>0?(double?)(100.0*Count.Cached/Count.Input):null;}}
    }
    internal sealed class Slice : Spend {
        public long StartMs,EndMs;
    }
    internal sealed class AfterCompact {
        public long AtMs;
        public Usage Before=new Usage(),After=new Usage();
        public double? Difference {get {
            if (Before.Requests==0 || After.Requests==0) return null;
            return Math.Max(0,After.Input-After.Cached)-
                (double)Math.Max(0,Before.Input-Before.Cached)*After.Requests/Before.Requests;
        }}
    }
    internal class SpendRow : Spend {
        public string Id,Role,ThreadId,TurnId;
        public long FirstMs,LastMs;
        public Usage Children=new Usage(),Reviews=new Usage();
        public int ChildCount,MaxParallel;
        public int Compactions;
        public List<AfterCompact> Comparisons=new List<AfterCompact>();
        public List<SpendRow> Rows=new List<SpendRow>();
        public double? PostDifference {get {
            return Comparisons.Any(x=>x.Difference.HasValue)?(double?)Comparisons.Sum(x=>x.Difference??0):null;
        }}
        [ScriptIgnore] public string Title;
        public string ProjectName {get{return Role=="项目"?Title:null;}}
        [ScriptIgnore] public bool Trace;
        public void Record(Sample e) {
            Count.Add(e.Count);
            FirstMs=FirstMs==0?e.Ms:Math.Min(FirstMs,e.Ms);
            LastMs=Math.Max(LastMs,e.Ms);
        }
        public void Include(SpendRow child) {
            Rows.Add(child);Count.Add(child.Count);
            FirstMs=FirstMs==0?child.FirstMs:Math.Min(FirstMs,child.FirstMs);
            LastMs=Math.Max(LastMs,child.LastMs);
            Children.Add(child.Children);Reviews.Add(child.Reviews);
            ChildCount+=child.ChildCount;
            Compactions+=child.Compactions;
            Comparisons.AddRange(child.Comparisons);
        }
        public void Sort() {
            Rows=Rows.OrderByDescending(x=>x.Uncached).ThenByDescending(x=>x.Count.Total)
                .ThenBy(x=>x.Id,StringComparer.Ordinal).ToList();
        }
    }

    internal sealed class Pressure {
        public string ProjectId,Root,ThreadId,TurnId;
        public long LatestMs;
        public Spend Recent=new Spend(),Prior=new Spend();
        public bool Spike,CacheDrop,LowOutput;
        public string LowThread,LowTurn;
        public double? Ratio {get{return Baseline && Prior.Uncached>0?(double?)(Recent.Uncached*6.0/Prior.Uncached):null;}}
        public double? DropPoints {get{return Prior.Hit-Recent.Hit;}}
        public bool Baseline {get{return Prior.Count.Requests>=6 && Prior.Count.Input>=30000;}}
        public bool Alert {get{return Spike || CacheDrop || LowOutput;}}
        public string Kind {get{return Spike?"非缓存突增":CacheDrop?"命中率下降":LowOutput?"持续低输出":Baseline?"未见异常":"基线不足";}}
        public string Detail {
            get {
                string ratio=Ratio.HasValue?Ratio.Value.ToString("0.##",Ui.En)+"×":"—";
                return "近 10 分钟非缓存 "+Ui.Short(Recent.Uncached)+"  ·  "+
                    (Baseline?"较前 60 分钟均速 "+ratio:"前 60 分钟样本不足")+
                    (CacheDrop?"  ·  命中率降 "+DropPoints.Value.ToString("0.#",Ui.En)+" 个百分点":"")+
                    (LowOutput?"  ·  持续高输入低输出":"");
            }
        }
        public static Pressure Measure(ProjectSource project,long end,PulseOptions prefs=null) {
            var p=new Pressure {ProjectId=project.Id};
            long top=-1,low=-1;
            string lowRoot=null;
            foreach (var t in project.Threads) {
                if (t.Last<(end-4200000)/1000 && t.Last>0) continue;
                var recent=new List<Sample>();
                foreach (var e in t.Samples) {
                    if (e.Ms>end || e.Ms<=end-4200000) continue;
                    if (e.Ms<=end-600000) {p.Prior.Count.Add(e.Count);continue;}
                    p.Recent.Count.Add(e.Count);recent.Add(e);p.LatestMs=Math.Max(p.LatestMs,e.Ms);
                }
                foreach (var group in recent.GroupBy(x=>x.TurnId)) {
                    long fresh=group.Sum(x=>Math.Max(0,x.Count.Input-x.Count.Cached));
                    if (fresh>top) {
                        top=fresh;p.ThreadId=t.Id;p.Root=t.Root??t.Id;p.TurnId=group.Key;
                    }
                    // A large single request or the start of a new turn is not
                    // persistent. Require independent, substantial minute bins.
                    if (group.Key==null || fresh<50000 || fresh<=low || group.Count()<4 ||
                        group.Max(e=>e.Ms)-group.Min(e=>e.Ms)<120000 || group.Sum(x=>x.Count.Output)*100.0>=fresh) continue;
                    if (group.GroupBy(x=>(end-x.Ms)/60000).Count(bin=>bin.Sum(x=>Math.Max(0,x.Count.Input-x.Count.Cached))>=5000)<3)
                        continue;
                    low=fresh;p.LowOutput=true;p.LowThread=t.Id;p.LowTurn=group.Key;lowRoot=t.Root??t.Id;
                }
            }
            if (p.Recent.Count.Requests>=3 && p.Recent.Uncached>=30000 && p.Baseline) {
                p.Spike=p.Ratio>=(prefs==null?3:prefs.Spike);
                p.CacheDrop=p.DropPoints>=(prefs==null?15:prefs.Drop) && p.Prior.Hit>=50;
            }
            if (!p.Spike && !p.CacheDrop && p.LowOutput) {
                p.ThreadId=p.LowThread;p.TurnId=p.LowTurn;p.Root=lowRoot;
            }
            return p;
        }
    }

    internal sealed class Attribution : Spend {
        public long StartMs,EndMs;
        public int Minutes;
        public Usage Children=new Usage(),Reviews=new Usage();
        public List<SpendRow> Projects=new List<SpendRow>();
        public List<Pressure> Checks=new List<Pressure>();
        public List<Slice> Bins=new List<Slice>();
        public int MaxParallel,ChildCount,Compactions;
        public int Alerts {get{return Checks.Count(p=>p.Alert);}}
        public int Sessions {get{return Projects.Sum(p=>p.Rows.Count);}}
        public int Turns {get{return Projects.Sum(p=>p.Rows.Sum(x=>x.Rows.Count));}}
        public long? PeakEndMs {get{return Count.Requests==0 && !Bins.Any(b=>b.Count.Requests>0)?null:
            Bins.Where(b=>b.Count.Requests>0).OrderByDescending(b=>b.Uncached).ThenByDescending(b=>b.Count.Total)
                .Select(x=>(long?)x.EndMs).FirstOrDefault();}}
        public static List<Pressure> Detect(Snapshot s,long end,PulseOptions prefs=null) {
            return new Projects(s).All.Select(p=>Pressure.Measure(p,end,prefs)).Where(p=>p.Recent.Count.Requests>0)
                .OrderByDescending(p=>p.Alert).ThenByDescending(p=>p.Recent.Uncached).ThenBy(p=>p.ProjectId,StringComparer.Ordinal).ToList();
        }
        // Intersect explicitly timed worker turns. A shared time bucket alone is
        // not evidence that two workers actually ran together.
        static int Parallel(IEnumerable<ThreadStats> threads,long lo,long hi) {
            var changes=new SortedDictionary<long,int>();
            foreach (var t in threads.Where(t=>t.Id!=t.Root)) {
                long cursor=lo;
                foreach(var trace in t.Traces.OrderBy(x=>x.Reading.StartedMs)) {
                    var r=trace.Reading;
                    if (!r.HasStart || r.StartedMs>=hi) continue;
                    long a=Math.Max(cursor,r.StartedMs),b=Math.Min(hi,r.Running?
                        (r.Stale(hi/1000)?r.UpdatedMs:hi):r.EndedMs);
                    if (b<=a) continue;
                    cursor=b;
                    int n;
                    changes.TryGetValue(a,out n);changes[a]=n+1;
                    changes.TryGetValue(b,out n);changes[b]=n-1;
                }
            }
            int max=0,current=0;
            foreach (var n in changes.Values) {current+=n;max=Math.Max(max,current);}
            return max;
        }
        static void Compaction(ThreadStats t,long lo,long hi,Dictionary<Sample,SpendRow> owners,SpendRow session) {
            var events=t.Compressions.Where(c=>c.AtMs<=hi).OrderBy(c=>c.AtMs).ToList();
            if (events.Count==0) return;
            var summaries=new HashSet<string>(events.Where(c=>c.ResponseId!=null).Select(c=>c.ResponseId));
            var normal=t.Samples.Where(s=>s.Ms<=hi && s.Count.Input>0 && !summaries.Contains(s.Key))
                .OrderBy(s=>s.Ms).ToList();
            int at=0;
            for(int i=0;i<events.Count;i++) {
                var c=events[i];
                long lower=i==0?0:events[i-1].AtMs;
                long upper=i+1==events.Count?long.MaxValue:events[i+1].AtMs;
                while(at<normal.Count && normal[at].Ms<=c.AtMs) at++;
                if (c.AtMs>lo) {
                    // Missing response identifiers do not justify guessing a
                    // turn from the nearest request (it could be hours away).
                    var owner=owners.Where(k=>k.Key.Key==c.ResponseId && c.ResponseId!=null).Select(k=>k.Value).FirstOrDefault();
                    if (owner!=null) owner.Compactions++;else session.Compactions++;
                }
                var baseline=new Usage();
                long before=c.BeforeMs>0?c.BeforeMs:c.AtMs-1;
                for(int j=at-1;j>=0 && normal[j].Ms>lower && baseline.Requests<5;j--)
                    if (normal[j].Ms<=before) baseline.Add(normal[j].Count);
                // Compare at most the next five ordinary requests. Only rows
                // actually inside the selected window contribute to the result.
                var seen=new Dictionary<SpendRow,AfterCompact>();
                for(int j=at;j<Math.Min(normal.Count,at+5) && normal[j].Ms<upper;j++) {
                    SpendRow row;
                    if (!owners.TryGetValue(normal[j],out row)) continue;
                    AfterCompact entry;
                    if (!seen.TryGetValue(row,out entry)) {
                        entry=new AfterCompact {AtMs=c.AtMs,Before=baseline};
                        row.Comparisons.Add(entry);seen[row]=entry;
                    }
                    entry.After.Add(normal[j].Count);
                }
            }
        }
        static void AddThread(ThreadStats t,SpendRow session,List<Sample> selected,long lo,long hi) {
            var owners=new Dictionary<Sample,SpendRow>();
            bool child=t.Id!=(t.Root??t.Id);
            if (child) session.ChildCount++;
            foreach (var g in selected.GroupBy(e=>new {e.TurnId,Review=(e.Model??t.Model)=="codex-auto-review"})) {
                string role=g.Key.Review?"自动审查":child?"子任务":"主线程";
                string turn=g.Key.TurnId;
                var trace=turn==null?null:t.Traces.FirstOrDefault(x=>x.Reading.TurnId==turn);
                var row=new SpendRow {Id=t.Id+"/"+(turn??"?")+"/"+role,ThreadId=t.Id,TurnId=turn,
                    Role=role,Title=t.Name,Trace=trace!=null};
                foreach (var e in g) {row.Record(e);owners.Add(e,row);}
                if (child) row.Children.Add(row.Count);
                if (g.Key.Review) row.Reviews.Add(row.Count);
            }
            Compaction(t,lo,hi,owners,session);
            foreach (var row in owners.Values.Distinct()) session.Include(row);
        }
        public static Attribution Build(Snapshot data,long end,int minutes=15,PulseOptions prefs=null) {
            if (minutes<1 || minutes>1440) throw new ArgumentOutOfRangeException("minutes");
            var a=new Attribution {StartMs=end-minutes*60000L,EndMs=end,Minutes=minutes};
            long lo=a.StartMs,chart=end-3600000L;
            for (int i=0;i<12;i++) a.Bins.Add(new Slice{StartMs=chart+i*300000L,EndMs=chart+(i+1)*300000L});
            var workers=new List<ThreadStats>();
            foreach (var p in new Projects(data).All) {
                var check=Pressure.Measure(p,end,prefs);
                if (check.Recent.Count.Requests>0) a.Checks.Add(check);
                var project=new SpendRow {Id=p.Id,Role="项目",Title=p.Label};
                var included=new List<ThreadStats>();
                foreach (var g in p.Threads.GroupBy(t=>t.Root??t.Id)) {
                    var main=g.FirstOrDefault(t=>t.Id==g.Key);
                    var session=new SpendRow {Id=g.Key,ThreadId=g.Key,Role="会话",
                        Title=main==null?"主会话已缺失":main.Name};
                    var group=new List<ThreadStats>();
                    foreach (var t in g) {
                        if (t.Last>0 && t.Last<Math.Min(lo,chart)/1000) continue;
                        var selected=new List<Sample>();
                        foreach (var s in t.Samples) {
                            if (s.Ms>end) continue;
                            if (s.Ms>chart) a.Bins[(int)((s.Ms-chart-1)/300000)].Count.Add(s.Count);
                            if (s.Ms>lo) selected.Add(s);
                        }
                        if (selected.Count==0) continue;
                        AddThread(t,session,selected,lo,end);
                        group.Add(t);
                    }
                    if (group.Count==0) continue;
                    included.AddRange(group);
                    session.MaxParallel=Parallel(group,lo,end);session.Sort();
                    project.Include(session);
                }
                if (included.Count==0) continue;
                workers.AddRange(included);
                project.MaxParallel=Parallel(included,lo,end);project.Sort();
                a.Count.Add(project.Count);a.Children.Add(project.Children);a.Reviews.Add(project.Reviews);
                a.ChildCount+=project.ChildCount;a.Compactions+=project.Compactions;
                a.Projects.Add(project);
            }
            a.MaxParallel=Parallel(workers,lo,end);
            a.Projects=a.Projects.OrderByDescending(p=>p.Uncached).ThenByDescending(p=>p.Count.Total)
                .ThenBy(p=>p.Id,StringComparer.Ordinal).ToList();
            a.Checks=a.Checks.OrderByDescending(p=>p.Alert).ThenByDescending(p=>p.Recent.Uncached)
                .ThenBy(p=>p.ProjectId,StringComparer.Ordinal).ToList();
            return a;
        }
    }
}
