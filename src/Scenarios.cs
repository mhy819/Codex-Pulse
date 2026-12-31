using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse {
    internal sealed class UsageScenario {
        public string Label;
        public double Rate,FirstRate,NextUse,ActiveHours,ProjectedUse,Remaining;
        public long? EmptyAt;
    }

    internal sealed class Reading {
        public long At;
        public double Used;
    }

    // Percentages come from actual allowance snapshots, never token counts.
    // All datetimes fed to the projection are seconds since Unix epoch.
    internal sealed class ScenarioReport {
        public int Minutes,Samples;
        public int NearSamples;
        public long NextThrough;
        public long At,Reset,RecentFrom,HistoryFrom,BudgetStart,BudgetEnd;
        public double? Remaining,CycleRate,RecentRate,HistoryRate,NearRate,Budget,Spent,MinRemaining,MaxRemaining;
        public long? EarliestEmpty,LatestEmpty;
        public string Status,Unit;
        public bool Over,Revised,PartialBudget,RecentFallback;
        public List<UsageScenario> Cases=new List<UsageScenario>();
        public static ScenarioReport[] All(Quota q,IEnumerable<Quota> history,long now) {
            if (q==null) return new ScenarioReport[0];
            return q.Windows.Select(w=>Compute(q,w,history,now)).ToArray();
        }
        public static List<Reading> History(Quota q,Limit w,IEnumerable<Quota> history) {
            long start=w.Reset-w.Minutes*60L;
            var points=new Dictionary<long,double>();
            foreach (var old in history) {
                if (old.Time<start || old.Time>=q.Time || old.Time>=w.Reset ||
                    !String.Equals(old.Plan??"",q.Plan??"",StringComparison.OrdinalIgnoreCase)) continue;
                foreach(var line in old.Windows) {
                    if (line.Minutes!=w.Minutes || Math.Abs(line.Reset-w.Reset)>5 || line.Expired(old.Time)) continue;
                    double seen;
                    if (!points.TryGetValue(old.Time,out seen) || seen<100-line.Remaining) points[old.Time]=100-line.Remaining;
                }
            }
            points[q.Time]=100-w.Remaining;
            return points.OrderBy(p=>p.Key).Select(p=>new Reading{At=p.Key,Used=p.Value}).ToList();
        }
        static long Stamp(DateTime date) {return LocalRange.Epoch(date)/1000;}
        static Reading Anchor(List<Reading> history,long at,long duration,long tolerance) {
            long target=at-duration;
            int l=0,r=history.Count;
            while(l<r) {int mid=(l+r)/2;if(history[mid].At<target) l=mid+1;else r=mid;}
            Reading best=null;
            for(int i=Math.Max(0,l-1);i<=l && i<history.Count;i++) {
                var p=history[i];
                if(p.At<at && Math.Abs(p.At-target)<=tolerance &&
                    (best==null || Math.Abs(p.At-target)<Math.Abs(best.At-target))) best=p;
            }
            return best;
        }
        static double? Rate(Reading a,Reading b) {
            if (a==null || b.At<=a.At || b.Used<a.Used) return null;
            return (b.Used-a.Used)*3600.0/(b.At-a.At);
        }
        static void AddBlock(UsageScenario item,long start,long end,double remaining,long boundary) {
            if (start>=end) return;
            if (start<boundary && end>boundary) {
                AddBlock(item,start,boundary,remaining,boundary);
                AddBlock(item,boundary,end,remaining,boundary);
                return;
            }
            double rate=start<boundary?item.FirstRate:item.Rate;
            double hours=(end-start)/3600.0;
            item.ActiveHours+=hours;
            double gap=remaining-item.ProjectedUse;
            if (gap>0 && gap<=hours*rate && !item.EmptyAt.HasValue)
                item.EmptyAt=start+(long)Math.Ceiling(gap*3600/rate);
            item.ProjectedUse+=hours*rate;
            if (start<boundary) item.NextUse=Math.Min(remaining,item.ProjectedUse);
        }
        internal static UsageScenario Project(string label,double rate,long at,long reset,double remaining,bool light,double? first=null) {
            var item=new UsageScenario {Label=label,Rate=rate,FirstRate=first??rate};
            long boundary=Math.Min(at+3600,reset);
            if (!light) AddBlock(item,at,reset,remaining,boundary);
            else {
                DateTime last=Clock.Local(reset).Date;
                for (DateTime d=Clock.Local(at).Date;d<=last;d=d.AddDays(1)) {
                    if (d.DayOfWeek==DayOfWeek.Saturday || d.DayOfWeek==DayOfWeek.Sunday) continue;
                    AddBlock(item,Math.Max(at,Stamp(d.AddHours(9))),Math.Min(reset,Stamp(d.AddHours(12))),remaining,boundary);
                    AddBlock(item,Math.Max(at,Stamp(d.AddHours(14))),Math.Min(reset,Stamp(d.AddHours(19))),remaining,boundary);
                }
            }
            if (item.EmptyAt>=reset) item.EmptyAt=null;
            item.Remaining=Math.Max(0,remaining-item.ProjectedUse);
            return item;
        }
        public static ScenarioReport Compute(Quota q,Limit w,IEnumerable<Quota> history,long now,List<Reading> ordered=null) {
            var baseCase=Forecast.Calculate(q,w,now);
            var result=new ScenarioReport {Minutes=w.Minutes,At=q.Time,Reset=w.Reset,Remaining=baseCase.Remaining,
                Status=baseCase.Status,Unit=w.Minutes>=1440?"日":"小时"};
            if (w.Minutes<=0 || w.Minutes>527040 || w.Reset<=0 || w.Expired(now) || q.Time>now+5 ||
                baseCase.Stale || !baseCase.ElapsedPercent.HasValue) return result;
            long start=w.Reset-w.Minutes*60L,span=w.Minutes*60L;
            long elapsed=q.Time-start;
            var seq=ordered??History(q,w,history);
            int offset=0;
            for (int i=1;i<seq.Count;i++)
                if (seq[i-1].Used-seq[i].Used>1.00001) offset=i;
            if (offset>0) {
                seq=seq.Skip(offset).ToList();
                result.Revised=true;
            }
            result.Samples=seq.Count;
            var last=seq.Last();
            // Reserve a daily (hourly for short windows) share at a known
            // boundary. After missing observations use a later, explicit anchor.
            var local=Clock.Local(q.Time);
            DateTime floor=w.Minutes>=1440?local.Date:local.Date.AddHours(local.Hour);
            long boundary=Math.Max(start,Stamp(floor));
            long next=w.Minutes>=1440?Stamp(floor.AddDays(1)):Stamp(floor.AddHours(1));
            if (w.Minutes<1440 && next-q.Time>3600) next=Stamp(floor)+3600;
            result.BudgetEnd=Math.Min(w.Reset,next);
            var initial=boundary==start && !result.Revised?new Reading{At=start,Used=0}:seq.FirstOrDefault(p=>p.At>=boundary);
            if (initial!=null && initial.At<result.BudgetEnd) {
                result.BudgetStart=initial.At;
                result.PartialBudget=initial.At>boundary;
                result.Budget=(100-initial.Used)*(result.BudgetEnd-initial.At)/(double)(w.Reset-initial.At);
                result.Spent=Math.Max(0,last.Used-initial.Used);
                result.Over=result.Spent>result.Budget+.5;
            }
            if (!baseCase.Pace.HasValue || w.Remaining<=0 || elapsed<=0) return result;
            result.CycleRate=last.Used*3600.0/elapsed;
            long recent=Math.Min(7200,span/5);
            long historical=Math.Min(86400,span/2);
            var recentStart=Anchor(seq,q.Time,recent,recent/2);
            var usualStart=Anchor(seq,q.Time,historical,historical/4);
            result.RecentRate=Rate(recentStart,last);
            result.HistoryRate=Rate(usualStart,last);
            result.RecentFrom=recentStart==null?0:recentStart.At;
            result.HistoryFrom=usualStart==null?0:usualStart.At;
            double normal=result.HistoryRate.HasValue?(result.HistoryRate.Value+result.CycleRate.Value)/2:result.CycleRate.Value;
            // The next hour can follow the latest workload. Robustly combine
            // half-, one-, and two-hour slopes with the longer baseline. Never
            // count one sparse observation as two independent rates.
            var slopes=new List<double>{normal};
            var anchors=new HashSet<long>();
            if (result.HistoryRate.HasValue) anchors.Add(usualStart.At);
            foreach (long length in new long[]{1800,3600,7200}) {
                if (length>span/2) continue;
                var anchor=Anchor(seq,q.Time,length,length/3);
                var slope=Rate(anchor,last);
                if (slope.HasValue && anchors.Add(anchor.At)) slopes.Add(slope.Value);
            }
            slopes.Sort();
            double near=(slopes[(slopes.Count-1)/2]+slopes[slopes.Count/2])/2;
            result.NearSamples=slopes.Count-1;
            result.NearRate=near;
            result.NextThrough=Math.Min(q.Time+3600,w.Reset);
            double heavy=Math.Max(Math.Max(normal,near),result.RecentRate??0);
            // Sustain the highest observed short-window consumption during the
            // last six hours. Endpoints are spaced to avoid extrapolating one
            // rounded percentage jump over a few seconds.
            int j=0;
            long horizon=Math.Min(21600,span/2);
            long window=Math.Min(3600,span/6);
            foreach(var end in seq) {
                if (end.At<q.Time-horizon) continue;
                while(j+1<seq.Count && seq[j+1].At<=end.At-window) j++;
                long gap=end.At-seq[j].At;
                if (gap<window || gap>window*1.5) continue;
                var r=Rate(seq[j],end);
                if (!r.HasValue) continue;
                if (r.Value>heavy) heavy=r.Value;
            }
            result.RecentFallback=heavy<=normal && !result.RecentRate.HasValue && result.NearSamples==0;
            result.Cases.Add(Project("保守",heavy,q.Time,w.Reset,w.Remaining,false));
            result.Cases.Add(Project("正常",normal,q.Time,w.Reset,w.Remaining,false,near));
            result.Cases.Add(Project("轻度",normal,q.Time,w.Reset,w.Remaining,true,Math.Min(near,normal)));
            result.MinRemaining=result.Cases.Min(c=>c.Remaining);
            result.MaxRemaining=result.Cases.Max(c=>c.Remaining);
            result.EarliestEmpty=result.Cases.Min(c=>c.EmptyAt);
            if (result.Cases.All(c=>c.EmptyAt.HasValue)) result.LatestEmpty=result.Cases.Max(c=>c.EmptyAt);
            result.Status=result.HistoryRate.HasValue?"历史与周期平均":"长期按周期均速";
            return result;
        }
    }
}
