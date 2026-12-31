using System;
using System.Linq;
using System.Collections.Generic;

namespace Pulse {
    public sealed class ContextPoint {
        public long AtMs, Used, Window;
        public string Model;
        public bool Reset;
        public double? Percent { get {return Window>0?(double?)(Used*100.0/Window):null;} }
    }

    internal sealed class Growth {
        public long AtMs, Used, Window, CycleMs;
        public int Samples, Historical;
        public double? PerRequest, Target;
        public int? Requests, Low, High;
        public string State="暂无上下文";
        public bool Warn;
        static int Distance(double target,long used,double growth) {
            return (int)Math.Min(int.MaxValue,Math.Max(0,Math.Ceiling((target-used)/growth)));
        }
        // The target is empirical, not a declared token limit. Only observations
        // that precede the as-of time are eligible, including during replay.
        public static Growth Estimate(List<ContextPoint> points,ThreadLive live,string model,
                                      IEnumerable<Compression> history) {
            var result=new Growth {AtMs=live.ContextAt,Used=live.Context,Window=live.Window};
            if (!live.HasContext) return result;
            var targets=history.Where(x=>x.AtMs<live.ContextAt && x.Trigger!="manual" && x.Window==live.Window &&
                    x.Model!=null && x.Model==model && x.Before>=x.Window*.8 && x.Before<=x.Window*1.1)
                .Select(x=>x.Before).ToList();
            result.Historical=targets.Count;
            double threshold=targets.Count>=3 ? Statistics.Percentile(targets,.5):live.Window*.95;
            result.Target=threshold;
            var recent=new List<long>();
            int stop=0;
            for (int i=points.Count-1;i>=0;i--) {
                var x=points[i];
                if (x.Reset || x.Window!=live.Window || (model!=null && x.Model!=null && x.Model!=model)) {
                    result.CycleMs=x.AtMs;stop=i+1;break;
                }
            }
            for (int i=points.Count-1;i>stop && recent.Count<24;i--) {
                long delta=points[i].Used-points[i-1].Used;
                // A falling window invalidates the previous growth regime.
                if (delta<0) break;
                recent.Add(delta);
            }
            result.Samples=recent.Count;
            result.Warn=live.Context>=live.Window*.9;
            if (live.Context>=threshold) {
                result.State="已到估计压缩区间"; result.Requests=0;
            } else result.State="增长样本不足";
            if (recent.Count<4) return result;
            // Large tool results contribute real tokens. Dropping the largest
            // deltas made historical estimates too optimistic for long tasks.
            double rate=recent.Average();
            if (rate<=0) {
                if (result.Requests==null) result.State="近期无增长";
                return result;
            }
            result.PerRequest=rate;
            result.Requests=Distance(threshold,live.Context,rate);
            // Smooth bursts over adjacent requests before measuring variation.
            // This avoids letting a single very small step dominate the range.
            var blocks=new List<long>();
            int width=Math.Min(4,recent.Count/4);
            for (int i=0;i+width<=recent.Count;i++) blocks.Add(recent.Skip(i).Take(width).Sum());
            double fast=Math.Max(rate,Statistics.Percentile(blocks,.85)/width);
            double slow=Math.Min(rate,Statistics.Percentile(blocks,.15)/width);
            double early=targets.Count>=3 ? Statistics.Percentile(targets,.1):live.Window*.9;
            double late=targets.Count>=3 ? Statistics.Percentile(targets,.9):live.Window;
            result.Low=Distance(early,live.Context,fast);
            if (slow>0) result.High=Distance(late,live.Context,slow);
            if (result.Requests>0) result.State=targets.Count>=3?"按同模型历史推算":"按 95% 参考线推算";
            if (live.Context<live.Window*.8 && result.Requests>0) result.State+="，远期误差较大";
            result.Warn|=live.Context>=live.Window*.8 && result.Requests<=3;
            return result;
        }
    }

    internal sealed class CacheRecovery {
        public string Cause, State;
        public long AtMs, FirstMs, RecoveredMs, GapMs;
        public double? Baseline, FirstHit, RecoveredHit;
        public int Requests;
        public bool Drop;
        public long? ElapsedMs {get{return RecoveredMs>0?(long?)(RecoveredMs-AtMs):null;}}
        public double? Loss {get{return Baseline-FirstHit;}}
        public static double Hit(Sample s) {return 100.0*s.Count.Cached/s.Count.Input;}
        public void Read(Sample sample) {
            Requests++;
            double hit=Hit(sample);
            if (Requests==1) {
                FirstHit=hit;FirstMs=sample.Ms;
                Drop=Baseline>=90 && Loss>=20;
            }
            if (hit>=90) {
                RecoveredMs=sample.Ms;RecoveredHit=hit;
                State=Requests==1?"首个请求已达标":"已恢复";
            } else State="尚未恢复";
        }
    }

    internal sealed class ContextAnalysis {
        public Growth Forecast;
        public List<ContextPoint> Points=new List<ContextPoint>();
        public List<CacheRecovery> Recoveries=new List<CacheRecovery>();
        // Exclude the summarizer from request counts. The post-compression
        // snapshot is a reset marker, not another request.
        public static ContextAnalysis Build(Snapshot snapshot,ThreadStats thread,Analysis analysis=null) {
            if (thread==null) return null;
            var result=new ContextAnalysis();
            var history=(analysis??Analysis.Build(thread)).History.OrderBy(x=>x.Event.AtMs).ToList();
            var ids=new HashSet<string>(history.Select(e=>e.Event.ResponseId).Where(id=>id!=null));
            var samples=thread.Samples.Where(s=>s.Count.Input>0 && !ids.Contains(s.Key)).OrderBy(s=>s.Ms).ToList();
            int cursor=0;
            var recent=new Queue<Sample>();
            CacheRecovery tracking=null;
            for (int i=0;i<=history.Count;i++) {
                long boundary=i==history.Count?long.MaxValue:history[i].Event.AtMs;
                while (cursor<samples.Count && samples[cursor].Ms<boundary) {
                    var x=samples[cursor++];
                    result.Points.Add(new ContextPoint {AtMs=x.Ms,Used=x.Count.Total,Window=x.Window,Model=x.Model});
                    if (tracking==null && recent.Count>=3 && CacheRecovery.Hit(x)<=80) {
                        var previous=CacheTotals.Of(recent);
                        if (previous.Hit>=90 && previous.Hit-CacheRecovery.Hit(x)>=20) {
                            long gap=x.Ms-recent.Last().Ms;
                            tracking=new CacheRecovery { AtMs=x.Ms, Cause=gap>=1800000?"长间隔后":"请求间突降",
                                GapMs=gap,Baseline=previous.Hit };
                            result.Recoveries.Add(tracking);
                        }
                    }
                    if (tracking!=null) {
                        tracking.Read(x);
                        if (tracking.RecoveredMs>0) tracking=null;
                    }
                    recent.Enqueue(x);
                    if (recent.Count>5) recent.Dequeue();
                }
                if (i==history.Count) break;
                if (tracking!=null) tracking.State="下次压缩前未恢复";
                var row=history[i];var e=row.Event;
                result.Points.Add(new ContextPoint { AtMs=e.AfterMs>0?e.AfterMs:e.AtMs, Used=e.After,
                    Window=e.Window,Model=e.Model, Reset=true });
                recent.Clear();
                tracking=new CacheRecovery {AtMs=e.AtMs,Baseline=row.Before.Hit,Cause="压缩后",State="等待请求"};
                result.Recoveries.Add(tracking);
            }
            result.Recoveries.Reverse();
            var last=thread.Traces.FirstOrDefault();
            result.Forecast=Growth.Estimate(result.Points,thread.Live,(last==null?null:last.Model)??thread.Model,
                snapshot.Threads.Values.SelectMany(t=>t.Compressions));
            return result;
        }
    }
}
