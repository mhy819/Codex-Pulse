using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse {
    internal sealed class ForecastTrial {
        public long At,End,Reset;
        public int Roots,Segment;
        public double Used,Actual,Baseline,Personal,Applied;
        public bool Ready,Chosen;
        public double? Low,High;
        public bool Covered {get{return Low.HasValue && Actual>=Low-1e-9 && Actual<=High+1e-9;}}
        internal double Rate {get{return Actual*3600.0/(End-At);}}
        internal double StartRate;
        internal double Error {get{return Math.Abs(Actual-Applied);}}
    }
    internal sealed class ForecastScore {
        public int Days,Hours,Comparable,Selected,Intervals,Hits;
        public double? Baseline,Personal,Applied,Gain,Coverage,GainSE;
        public static ForecastScore Sum(IEnumerable<ForecastTrial> history,long at,int days) {
            var past=history.Where(p=>p.At>=at-86400L*days && p.End<=at).ToList();
            var paired=past.Where(p=>p.Ready).ToList();
            var s=new ForecastScore {Days=days,Hours=past.Count,Comparable=paired.Count,Selected=past.Count(p=>p.Chosen),
                Intervals=past.Count(p=>p.Low.HasValue),Hits=past.Count(p=>p.Covered)};
            if(s.Hours>0) {
                s.Baseline=past.Average(p=>Math.Abs(p.Actual-p.Baseline));
                s.Personal=past.Average(p=>Math.Abs(p.Actual-p.Personal));
                s.Applied=past.Average(p=>p.Error);
            }
            if(paired.Count>0) {
                var gains=paired.Select(p=>Math.Abs(p.Actual-p.Baseline)-Math.Abs(p.Actual-p.Personal)).ToArray();
                s.Gain=gains.Average();
                if(paired.Count>1) s.GainSE=Math.Sqrt(gains.Sum(x=>Math.Pow(x-s.Gain.Value,2))/(paired.Count-1)/paired.Count);
            }
            if(s.Intervals>0) s.Coverage=s.Hits*100.0/s.Intervals;
            return s;
        }
    }
    internal sealed class PersonalForecast {
        public int Minutes,Roots,Segment,SameSegment;
        public long At,Reset,Through;
        public double? Next,Low,High,Normal,Personal,RemainingAtReset,Budget,Spent;
        public long BudgetStart,BudgetEnd;
        public bool PartialBudget,Over;
        public long? EmptyAt;
        public int HistoryHours;
        public string Method="暂不预测",Reason,Confidence="不足";
        public ForecastScore Week,Month;
        public List<ForecastTrial> Trials;
        internal static int Slot(long at) {
            var d=Clock.Local(at);
            return d.Hour/6+((d.DayOfWeek==DayOfWeek.Sunday || d.DayOfWeek==DayOfWeek.Saturday)?4:0);
        }
        internal static string SlotText(int k) {
            return (k>=4?"周末":"工作日")+new[]{"凌晨","上午","下午","晚间"}[k%4];
        }
        sealed class Activity {
            readonly List<KeyValuePair<long,string>> points=new List<KeyValuePair<long,string>>();
            public Activity(Snapshot data,long at) {
                foreach(var t in data.Threads.Values) foreach(var s in t.Samples) {
                    if(s.At<=at && s.At>at-61L*86400) points.Add(new KeyValuePair<long,string>(s.At,t.Root??t.Id));
                }
                points.Sort((a,b)=>a.Key.CompareTo(b.Key));
            }
            public int Roots(long at) {
                int l=0,r=points.Count;
                while(l<r) {
                    int i=(l+r)/2;
                    if(points[i].Key>at) r=i;else l=i+1;
                }
                var active=new HashSet<string>();
                for(int j=l-1;j>=0 && points[j].Key>at-600;j--) active.Add(points[j].Value);
                return active.Count;
            }
        }
        // Only the presence of a recent request is used. Never multiply token
        // volume by a guessed conversion rate. The target is quota points.
        static double Candidate(List<ForecastTrial> past,long at,int roots,double normal) {
            if(past.Count<4) return normal;
            int slot=Slot(at);
            var items=past.Select(x=>new {x.Rate,Weight=
                Math.Pow(.5,(at-x.End)/864000.0)*(x.Segment%4==slot%4?3:1)*(x.Segment/4==slot/4?1.5:1)*
                (Math.Min(2,roots)==Math.Min(2,x.Roots)?2:1)*
                Math.Pow((1+Math.Min(x.StartRate,normal))/(1+Math.Max(x.StartRate,normal)),2)}).OrderBy(x=>x.Rate).ToList();
            double half=items.Sum(x=>x.Weight)*.5;
            foreach(var p in items) {
                half-=p.Weight;
                if(half<=0) return (normal+p.Rate)/2;
            }
            return normal;
        }
        internal static bool Prefer(ForecastScore week,ForecastScore month) {
            // Do not switch on one lucky sample or a rounding tie.
            return month.Comparable>=8 && month.Gain>=.05 && month.Gain>month.GainSE && (week.Comparable<4 || week.Gain>=0);
        }
        static double? Radius(List<ForecastTrial> past) {
            if(past.Count<8) return null;
            var errors=past.Select(p=>p.Error).OrderBy(e=>e).ToArray();
            return Math.Max(.5,errors[Math.Min(errors.Length,(int)Math.Ceiling((errors.Length+1)*.8))-1]);
        }
        static List<ForecastTrial> Recent(List<ForecastTrial> trials,long at) {
            return trials.Where(p=>p.At>=at-30L*86400 && p.End<=at).ToList();
        }
        sealed class Point {
            public long At,Reset;
            public double Used;
            public Quota Quota;
            public Limit Limit;
        }
        sealed class Period {
            public long Reset;
            public Dictionary<long,Point> Points=new Dictionary<long,Point>();
            public Point[] Ordered;
        }
        static List<Period> Periods(Snapshot data,Quota q,Limit w) {
            var groups=new List<Period>();
            foreach(var old in data.Quotas.Where(p=>p.Time<=q.Time && p.Time>=q.Time-60L*86400-w.Minutes*60L &&
                    String.Equals(q.Plan??"",p.Plan??"",StringComparison.OrdinalIgnoreCase)).OrderBy(p=>p.Time)) {
                foreach(var l in old.Windows) {
                    if(l.Minutes!=w.Minutes || old.Time>=l.Reset || old.Time<l.Reset-l.Minutes*60L) continue;
                    var cycle=groups.FirstOrDefault(g=>Math.Abs(g.Reset-l.Reset)<=5);
                    if(cycle==null) {cycle=new Period {Reset=l.Reset};groups.Add(cycle);}
                    Point previous;
                    if(!cycle.Points.TryGetValue(old.Time,out previous) || previous.Used<100-l.Remaining)
                        cycle.Points[old.Time]=new Point {At=old.Time,Reset=l.Reset,Used=100-l.Remaining,Quota=old,Limit=l};
                }
            }
            return groups;
        }
        // Reconstruct forecasts at the original observation time. A label may
        // enter training only AFTER the corresponding measurement has closed.
        static List<ForecastTrial> Replay(Snapshot data,Quota q,Limit w,Activity activity) {
            var result=new List<ForecastTrial>();
            var probes=new List<Tuple<Point,Point,Period>>();
            foreach(var g in Periods(data,q,w)) {
                var rows=g.Ordered=g.Points.Values.OrderBy(s=>s.At).ToArray();
                int j=0,lastRevision=-1;
                var cuts=new int[rows.Length];
                for(int k=1;k<rows.Length;k++) {
                    if(rows[k-1].Used>rows[k].Used+1.00001) lastRevision=k;
                    cuts[k]=lastRevision;
                }
                for(int i=0;i<rows.Length;i++) {
                    var a=rows[i];
                    if(a.At<q.Time-60L*86400 || a.Used<=0 || a.Used>=100 ||
                        a.At<a.Reset-w.Minutes*60L+Math.Max(300,w.Minutes*60L/50)) continue;
                    while(j<rows.Length && rows[j].At<a.At+3600) j++;
                    if(j>=rows.Length) break;
                    var b=rows[j];
                    if(b.At-a.At>3780 || b.At>=a.Reset || Math.Abs(a.Reset-b.Reset)>5 || b.Used<a.Used || cuts[j]>i) continue;
                    probes.Add(Tuple.Create(a,b,g));
                    i=j-1;
                }
            }
            long next=0;
            foreach(var pair in probes.OrderBy(p=>p.Item1.At)) {
                var a=pair.Item1;var b=pair.Item2;
                if(a.At<next) continue;
                var prefix=new List<Reading>();
                foreach(var row in pair.Item3.Ordered) {
                    if(row.At>a.At) break;
                    if(Math.Abs(row.Reset-a.Reset)<=5 && row.At>=a.Reset-w.Minutes*60L)
                        prefix.Add(new Reading{At=row.At,Used=row.Used});
                }
                var scenario=ScenarioReport.Compute(a.Quota,a.Limit,null,a.At,prefix);
                if(scenario.Cases.Count!=3) continue;
                next=b.At;
                var normal=scenario.Cases[1];
                var past=Recent(result,a.At);
                int roots=activity.Roots(a.At);
                var item=new ForecastTrial {At=a.At,End=b.At,Reset=a.Reset,Used=a.Used,Actual=b.Used-a.Used,
                    Segment=Slot(a.At),Roots=roots,Ready=past.Count>=4,StartRate=normal.FirstRate,
                    Chosen=Prefer(ForecastScore.Sum(past,a.At,7),ForecastScore.Sum(past,a.At,30))};
                // The measurement can be up to 3 minutes late. Both methods
                // use the same known long-run rate for that tail.
                double tail=normal.Rate*(b.At-a.At-3600)/3600.0;
                item.Baseline=Math.Min(100-a.Used,normal.FirstRate+tail);
                item.Personal=Math.Min(100-a.Used,Candidate(past,a.At,roots,normal.FirstRate)+tail);
                item.Applied=item.Chosen?item.Personal:item.Baseline;
                double? margin=Radius(past);
                if(margin.HasValue) {
                    item.Low=Math.Max(0,item.Applied-margin.Value);
                    item.High=Math.Min(100-a.Used,item.Applied+margin.Value);
                }
                result.Add(item);
            }
            return result;
        }

        // Preserve the normal long-term rate, then distribute it over the eight
        // local time bands. Sparse bands shrink towards a flat schedule.
        static double[] Schedule(List<ForecastTrial> past) {
            var scale=Enumerable.Repeat(1.0,8).ToArray();
            if(past.Count<8) return scale;
            double mean=past.Average(p=>p.Rate);
            if(mean<=0) return scale;
            foreach(var g in past.GroupBy(p=>p.Segment))
                scale[g.Key]=Math.Min(1.5,Math.Max(.5,(g.Sum(p=>p.Rate)/mean+6)/(g.Count()+6)));
            double average=(5*scale.Take(4).Sum()+2*scale.Skip(4).Sum())/28;
            return scale.Select(x=>x/average).ToArray();
        }
        void Project(Limit w,UsageScenario normal,List<ForecastTrial> past,bool chosen) {
            if(!chosen) {EmptyAt=normal.EmptyAt;RemainingAtReset=normal.Remaining;return;}
            double left=w.Remaining;
            var scale=Schedule(past);
            for(long t=At;t<Reset;) {
                long end=Math.Min(Reset,t+3600);
                double rate=t==At?Next.Value*3600/(end-t):normal.Rate*scale[Slot(t+(end-t)/2)];
                double cost=rate*(end-t)/3600;
                if(cost>=left && rate>0) {
                    long empty=t+(long)Math.Ceiling(left*3600/rate);
                    if(empty<Reset) EmptyAt=empty;
                    left=0;break;
                }
                left-=cost;
                t=end;
            }
            RemainingAtReset=Math.Max(0,left);
        }
        public static PersonalForecast[] All(Snapshot data,Quota q,long now,bool verbose=false) {
            if(q==null || q.Windows==null || q.Windows.Count==0) return new PersonalForecast[0];
            var activity=new Activity(data,q.Time);
            return q.Windows.Select(w=>Calculate(data,q,w,now,verbose,activity)).ToArray();
        }
        static PersonalForecast Calculate(Snapshot data,Quota q,Limit w,long now,bool verbose,Activity activity) {
            var f=new PersonalForecast {Minutes=w.Minutes,At=q.Time,Reset=w.Reset,Segment=Slot(q.Time),Roots=activity.Roots(q.Time)};
            var history=w.Minutes>=60 && w.Minutes<=527040 && q.Time<=now+5 ?
                Replay(data,q,w,activity):new List<ForecastTrial>();
            if(verbose) f.Trials=history;
            var past=Recent(history,q.Time);
            f.Week=ForecastScore.Sum(past,q.Time,7);
            f.Month=ForecastScore.Sum(past,q.Time,30);
            f.HistoryHours=past.Count;
            f.SameSegment=past.Count(p=>p.Segment==f.Segment);
            if(data.Scanning || data.BadLines+data.Unreadable>0) {
                f.Reason="索引不完整，暂停预测";return f;
            }
            var s=ScenarioReport.Compute(q,w,data.Quotas,now);
            f.Budget=s.Budget;f.Spent=s.Spent;f.BudgetStart=s.BudgetStart;f.BudgetEnd=s.BudgetEnd;
            f.PartialBudget=s.PartialBudget;f.Over=s.Over;
            if(s.Cases.Count!=3) {f.Reason=s.Status;return f;}
            var normal=s.Cases[1];
            f.Through=s.NextThrough;
            bool full=f.Through-f.At==3600;
            f.Normal=normal.NextUse;
            f.Personal=Math.Min(w.Remaining,Candidate(past,f.At,f.Roots,normal.FirstRate)*(f.Through-f.At)/3600);
            bool choose=full && Prefer(f.Week,f.Month);
            f.Method=choose?"个人习惯":"正常情景";
            f.Reason=!full?"即将重置，按剩余时段估算":f.Month.Comparable<8?"可比较样本不足，沿用正常情景":
                choose?"个人方案回测误差较低":f.Month.Gain<.05 || f.Month.Gain<=f.Month.GainSE?"个人方案尚未稳定优于基线":"近 7 天误差偏高，沿用正常情景";
            f.Next=choose?f.Personal:f.Normal;
            double? band=Radius(past);
            if(band.HasValue && full) {
                f.Low=Math.Max(0,f.Next.Value-band.Value);
                f.High=Math.Min(w.Remaining,f.Next.Value+band.Value);
                f.Confidence=f.Month.Intervals>=24 && f.Month.Coverage>=75 && f.SameSegment>=4 && band<=2?"较高":
                    f.Month.Intervals>=8 && f.Month.Coverage>=60 && f.SameSegment>=2?"中":"低";
            }
            f.Project(w,normal,past,choose);
            return f;
        }
    }
}
