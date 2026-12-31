using System;
using System.Collections.Generic;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    // Linear scenario over the actual quota window, evaluated at the snapshot's
    // timestamp. Never convert tokens into subscription percentage points.
    public sealed class Forecast {
        public int Minutes;
        public long At, Reset;
        public double? Remaining, ElapsedPercent, Pace, ProjectedUsed, Budget;
        public long? EmptyAt;
        public string Unit, Status, Source;
        public bool Sensitive, Stale;
        public static Forecast Calculate(Quota q,Limit w,long now) {
            var f=new Forecast { At=q.Time, Reset=w.Reset, Minutes=w.Minutes, Source=q.Source,
                Unit=w.Minutes>=1440?"天":"小时", Status="缺少周期信息" };
            if (w.Expired(now)) { f.Status="已重置，等待新快照"; return f; }
            f.Remaining=w.Remaining;
            long span=60L*w.Minutes;
            long elapsed=q.Time-(w.Reset-span);
            if (span<=0 || w.Reset<=0 || elapsed<0 || elapsed>=span || q.Time>now+5) return f;
            f.ElapsedPercent=100.0*elapsed/span;
            f.Stale=now-q.Time>Math.Min(1800,Math.Max(300,span/12));
            if (f.Stale) { f.Status="快照过旧，等待刷新"; return f; }
            if (w.Remaining<=0) { f.Status="额度已用完"; return f; }
            long unit=f.Unit=="天"?86400:3600;
            if (w.Reset-q.Time<unit) { f.Unit="剩余时段"; f.Budget=w.Remaining; }
            else f.Budget=w.Remaining*unit/(double)(w.Reset-q.Time);
            if (elapsed<Math.Max(300,span/50)) { f.Status="周期刚开始"; return f; }
            double used=100-w.Remaining;
            if (used<=0) { f.Status="尚无消耗"; return f; }
            f.Pace=used/f.ElapsedPercent.Value;
            f.ProjectedUsed=f.Pace*100;
            f.Sensitive=Math.Abs(used-f.ElapsedPercent.Value)<=1;
            if (f.Pace>1) {
                f.EmptyAt=Math.Min(w.Reset,q.Time+(long)Math.Round(elapsed*w.Remaining/used));
                f.Status=f.Sensitive?"略快，接近临界":"可能提前用完";
            } else f.Status=f.Sensitive?"接近均匀进度":"预计可用至重置";
            return f;
        }
        public static Forecast[] All(Quota q,long now) {
            if (q==null) return new Forecast[0];
            return q.Windows.Select(w=>Calculate(q,w,now)).ToArray();
        }
    }

    public sealed class Compression {
        public long AtMs, BeforeMs, AfterMs, Before, After, Window, Ordinal, DurationMs;
        public string ResponseId, Marker, Trigger, Model;
        public Compression Copy() { return (Compression)MemberwiseClone(); }
        public long? Released { get {return Before>0 && After>0 ? (long?)(Before-After):null;} }
        public double? Reduction { get {return Released*100.0/Before;} }
    }

    public sealed class CompressionHistory {
        public List<Compression> Events=new List<Compression>();
        public long Last, LastAt, Previous, PreviousAt;
        public bool Pending;
        public void Begin(long capacity) {
            Pending=false;
            if (capacity>0) Last=LastAt=Previous=PreviousAt=0;
        }
        public void Snapshot(long used,long at) {
            if (used<=0 || at<LastAt) return;
            Previous=Last; PreviousAt=LastAt; Last=used; LastAt=at;
            if (!Pending || Events.Count==0) return;
            var e=Events[Events.Count-1];
            if (at>=e.AtMs && at-e.AtMs<=120000) { e.After=used; e.AfterMs=at; }
            Pending=false;
        }
        public bool Mark(Map record,long at,long window,string marker) {
            var p=record.Obj("payload");
            long start=p.Num("started_at_ms"), end=p.Num("completed_at_ms");
            long ordinal=record.Num("ordinal",-1);
            string id=p.Str("compaction_response_id");
            var prev=Events.LastOrDefault();
            bool mirror=prev!=null && ((id!=null && prev.ResponseId==id) ||
                (at>=prev.AtMs && at-prev.AtMs<=5000 && (marker!=prev.Marker || at==prev.AtMs)));
            Compression e=prev;
            if (!mirror) {
                e=new Compression { Before=Last, BeforeMs=LastAt, AtMs=at, Ordinal=ordinal, Window=window, Marker=marker };
                // Clients which only emit the completion item can have the new
                // context snapshot already in the log when it arrives.
                bool paired=marker=="item" && start>0 && LastAt>=start && PreviousAt<=start;
                if (paired) {e.Before=Previous; e.BeforeMs=PreviousAt; e.After=Last; e.AfterMs=LastAt;}
                Events.Add(e);
                Pending=!paired;
                Last=e.After; LastAt=e.AfterMs;
            }
            if (id!=null) e.ResponseId=id;
            if (start>0 && end>start) e.DurationMs=end-start;
            string cause=p.Str("trigger")??p.Str("reason");
            if (cause=="manual" || cause=="auto" || cause=="automatic") e.Trigger=cause;
            return !mirror;
        }
    }

    internal sealed class CacheTotals {
        public long Input, Cached, Requests;
        public long MeasuredMs, MeasuredOutput, MeasuredRequests;
        public long WallMs, WallOutput, TimedRequests;
        public double? Throughput {get{return WallMs>0?(double?)(WallOutput*1000.0/WallMs):null;}}
        public double? Rate {get{return MeasuredMs>0?(double?)(MeasuredOutput*1000.0/MeasuredMs):null;}}
        public double? MeanUncached {get{return Requests>0?(double?)(Uncached/(double)Requests):null;}}
        public long Uncached { get {return Math.Max(0,Input-Cached);} }
        public double? Hit { get {return Input>0 ? (double?)(100.0*Cached/Input):null;} }
        public void Add(Usage u) {Input+=u.Input; Cached+=u.Cached; Requests+=u.Requests;}
        public void Add(Sample s) {
            Add(s.Count);
            if (s.MeasureMs>0 && s.Count.Output>0) {
                MeasuredMs+=s.MeasureMs; MeasuredOutput+=s.Count.Output; MeasuredRequests++;
            }
        }
        public void AddWindow(Sample s,long start) {
            Add(s);
            if (start<=0 || start>=s.Ms) return;
            WallMs+=s.Ms-start; WallOutput+=s.Count.Output; TimedRequests++;
        }
        public static CacheTotals Of(IEnumerable<Sample> samples) {
            var result=new CacheTotals();
            foreach(var r in samples) result.Add(r);
            return result;
        }
        public static CacheTotals From(Usage u) {
            var result=new CacheTotals();result.Add(u);return result;
        }
    }

    internal sealed class CompressionRow {
        public Compression Event;
        public string ThreadId;
        public CacheTotals Before,After,FirstAfter;
        public double? DeltaPoints {get{return After.Hit-Before.Hit;}}
    }
    internal sealed class Analysis {
        public string ThreadId;
        public long LastOrdinal;
        public CacheTotals All, Turn, Recent;
        public List<CompressionRow> History=new List<CompressionRow>();
        public List<CacheTotals> Trail=new List<CacheTotals>();
        public static Analysis ForMachine(Snapshot snapshot) {
            var result=new Analysis{All=CacheTotals.From(snapshot.Between(DateTime.MinValue,DateTime.MaxValue))};
            var latest=snapshot.Threads.Values.SelectMany(t=>t.Samples).OrderByDescending(s=>s.Ms)
                .Take(20).Reverse().ToList();
            result.Recent=CacheTotals.Of(latest);
            result.Trail=latest.Select(r=>CacheTotals.From(r.Count)).ToList();
            // Never compare a request in one thread with a compression in another.
            result.History=snapshot.Threads.Values.Where(t=>t.Compressions.Count>0)
                .SelectMany(t=>Build(t).History).OrderByDescending(r=>r.Event.AtMs).ThenBy(r=>r.ThreadId).ToList();
            return result;
        }
        public static Analysis Build(ThreadStats thread) {
            if (thread==null) return null;
            var live=thread.Live;
            var turn=live.Turn;
            var result=new Analysis { ThreadId=thread.Id,LastOrdinal=live.LastOrdinal };
            var samples=thread.Samples.OrderBy(x=>x.Ms).ToList();
            result.All=CacheTotals.Of(samples);
            if (turn!=null) result.Turn=CacheTotals.Of(samples.Where(x=>turn.TurnId!=null && x.TurnId!=null ?
                x.TurnId==turn.TurnId : x.Ms>=turn.StartedMs && (turn.Running || x.Ms<=turn.EndedMs)));
            var tail=samples.Skip(Math.Max(0,samples.Count-20)).ToList();
            result.Recent=CacheTotals.Of(tail);
            result.Trail=tail.Select(x=>CacheTotals.From(x.Count)).ToList();
            var events=thread.Compressions.OrderBy(x=>x.AtMs).ToList();
            var ids=new HashSet<string>(events.Where(c=>c.ResponseId!=null).Select(c=>c.ResponseId));
            var ordinary=samples.Where(x=>x.Count.Input>0 && !ids.Contains(x.Key)).ToList();
            // A request's elapsed time runs from the last response in this turn
            // (or its start). Never charge the idle gap between turns, or the
            // summarizer's duration, to the next ordinary request.
            if (events.Count==0) return result;
            var boundaries=new Dictionary<string,long>();
            foreach (var trace in thread.Traces) {
                var r=trace.Reading;
                if (r.HasStart && r.TurnId!=null) boundaries[r.TurnId]=r.StartedMs;
            }
            var from=new long[ordinary.Count];
            for(int k=0;k<ordinary.Count;k++) {
                var s=ordinary[k];
                if (s.TurnId==null) continue;
                boundaries.TryGetValue(s.TurnId,out from[k]);
                boundaries[s.TurnId]=s.Ms;
            }
            int cursor=0;
            for (int i=0;i<events.Count;i++) {
                var e=events[i];
                long lower=i==0?0:events[i-1].AtMs;
                long upper=i+1==events.Count?long.MaxValue:events[i+1].AtMs;
                long cutoff=e.BeforeMs>0?e.BeforeMs:e.AtMs-1;
                while(cursor<ordinary.Count && ordinary[cursor].Ms<=e.AtMs) cursor++;
                var before=new CacheTotals();
                for(int k=cursor-1;k>=0 && ordinary[k].Ms>lower && before.Requests<5;k--)
                    if (ordinary[k].Ms<=cutoff) before.AddWindow(ordinary[k],from[k]>0?Math.Max(lower,from[k]):0);
                var after=new CacheTotals();
                for (int k=cursor;k<ordinary.Count && ordinary[k].Ms<upper && after.Requests<5;k++)
                    after.AddWindow(ordinary[k],from[k]>0?Math.Max(e.AtMs,from[k]):0);
                result.History.Add(new CompressionRow { ThreadId=thread.Id,Event=e,Before=before, After=after,
                    FirstAfter=after.Requests==0?null:CacheTotals.From(ordinary[cursor].Count) });
            }
            result.History.Reverse();
            return result;
        }
    }
}
