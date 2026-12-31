using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pulse {
    // Retain only the event type, short tool identifier and timestamps. In particular
    // neither tool arguments nor the conversation contents enter the profile.
    public sealed class PhaseSpan {
        public const int Other=0, Tool=1, Model=2, Compact=3;
        public long Start, End;
        public int Kind;
        public string Name;
        public long Ms { get {return Math.Max(0,End-Start);} }
        public PhaseSpan Copy() {return (PhaseSpan)MemberwiseClone();}
    }

    public sealed class TurnTrace {
        public TurnReading Reading;
        public string Model, Effort;
        public long? FirstMs, ReportedMs;
        // Frozen timeline rows are only expanded by the selected turn view.
        struct Packed { internal long Start,End;internal string Name;internal int Kind; }
        Packed[] history;
        List<PhaseSpan> steps=new List<PhaseSpan>();
        internal int StepCount {get{return history==null?steps.Count:history.Length;}}
        internal List<PhaseSpan> ForStorage() {
            return steps??history.Select(p=>new PhaseSpan{Start=p.Start,End=p.End,Name=p.Name,Kind=p.Kind}).ToList();
        }
        public List<PhaseSpan> Steps {get{return steps??(steps=ForStorage());}}
        internal void Seal() {
            if(steps==null || steps.Count==0) return;
            history=steps.Select(p=>new Packed{Start=p.Start,End=p.End,Name=p.Name,Kind=p.Kind}).ToArray();
            steps=null;
        }
        public static string Label(string s) {
            return !String.IsNullOrEmpty(s) && s.Length<=96 && Regex.IsMatch(s,@"\A[\w.:-]+\z") ? s : null;
        }
        public int Add(long a,long b,int kind,string name) {
            Steps.Add(new PhaseSpan {Start=a,End=b,Kind=kind,Name=name});
            return Steps.Count-1;
        }
        public TurnTrace Freeze(TurnReading reading) {
            var result=(TurnTrace)MemberwiseClone();
            result.Reading=reading.Copy();
            result.steps=Steps.Select(s=>s.Copy()).ToList();
            return result;
        }
    }

    internal static class Statistics {
        public static double Percentile(IEnumerable<long> source,double p) {
            var items=source.OrderBy(x=>x).ToArray();
            if (items.Length==0) return 0;
            double position=(items.Length-1)*p;
            int i=(int)position;
            return items[i]+(items[(int)Math.Ceiling(position)]-items[i])*(position-i);
        }
    }

    internal sealed class TurnProfile {
        public string TurnId, Phase, Model, Effort;
        public long Start, End, WallMs, ModelMs, ToolMs, CompactMs, OtherMs, OverlapMs;
        public long? FirstMs, ReportedMs;
        public long Output, MeasuredOutput, PairedMs, Requests;
        public double? Rate;
        public bool Running;
        public int Calls, Matched, Fallbacks;
        public List<PhaseSpan> Segments=new List<PhaseSpan>();
        public List<PhaseSpan> Slowest;
        public double Share(long ms) {return WallMs<=0 ? 0 : ms*100.0/WallMs;}
        // Partition elapsed time at every boundary. A tool may still be running
        // during generation. Prefer a recorded compression, then model, then tool.
        // Individual tool durations remain independently inspectable.
        public static TurnProfile Build(TurnTrace trace,long nowMs) {
            var r=trace.Reading;
            long start=r.StartedMs, end=Math.Max(start,r.Running?(r.Stale(nowMs/1000)?r.UpdatedMs:nowMs):r.EndedMs);
            var f=new TurnProfile {TurnId=r.TurnId,Phase=r.State(nowMs/1000),Model=trace.Model,Effort=trace.Effort,
                Start=start,End=end,WallMs=end-start,Running=r.Running,FirstMs=trace.FirstMs,ReportedMs=trace.ReportedMs,
                Output=r.Output,Rate=r.Rate,MeasuredOutput=r.MeasuredOutput,PairedMs=r.ModelMs,Requests=r.Responses,
                Calls=r.Calls,Fallbacks=r.Fallbacks};
            var edges=new SortedDictionary<long,int[]>();
            edges[start]=new int[4]; edges[end]=new int[4];
            var matched=new List<PhaseSpan>();
            foreach (var s in trace.Steps) {
                if (s.Kind<1 || s.Kind>3 || s.End<s.Start || s.Start<1) continue;
                long a=Math.Max(start,s.Start), b=Math.Min(end,s.End);
                if (b<a) continue;
                if (s.Kind==PhaseSpan.Tool) matched.Add(s);
                if (b==a) continue;
                if (!edges.ContainsKey(a)) edges.Add(a,new int[4]);
                if (!edges.ContainsKey(b)) edges.Add(b,new int[4]);
                edges[a][s.Kind]++;edges[b][s.Kind]--;
            }
            f.Matched=matched.Count;
            f.Slowest=matched.OrderByDescending(s=>s.Ms).ThenBy(s=>s.Start).Take(10).ToList();
            long at=start;
            int[] active=new int[4];
            long[] totals=new long[4];
            PhaseSpan tail=null;
            foreach (var pair in edges) {
                long delta=pair.Key-at;
                if (delta>0) {
                    int kind=active[3]>0?3:active[2]>0?2:active[1]>0?1:0;
                    totals[kind]+=delta;
                    if (active[1]+active[2]+active[3]>1) f.OverlapMs+=delta;
                    if (tail==null || tail.Kind!=kind) {
                        tail=new PhaseSpan {Start=at,Kind=kind};
                        f.Segments.Add(tail);
                    }
                    tail.End=pair.Key;
                }
                for(int i=1;i<=3;i++) active[i]+=pair.Value[i];
                at=pair.Key;
            }
            f.ModelMs=totals[2];f.ToolMs=totals[1];f.CompactMs=totals[3];f.OtherMs=totals[0];
            return f;
        }
    }

    internal sealed class ModelRow {
        public string Model, Effort;
        public int Turns, FirstCount, SpeedCount;
        public double? MedianFirstMs, Rate, Throughput;
        public double MedianWallMs;
        public static List<ModelRow> Compare(Snapshot snapshot) {
            var traces=snapshot.Threads.Values.Where(t=>t.Id==t.Root).SelectMany(t=>t.Traces)
                .Where(x=>x.Reading.HasStart && x.Reading.Phase=="已完成" && x.Reading.EndedMs>=x.Reading.StartedMs &&
                          x.Model!="codex-auto-review" && x.Model!=null);
            var list=new List<ModelRow>();
            foreach (var group in traces.GroupBy(t=>new {t.Model,t.Effort})) {
                var first=group.Where(t=>t.FirstMs.HasValue).Select(t=>t.FirstMs.Value).ToList();
                var measured=group.Where(t=>t.Reading.Rate.HasValue).ToList();
                var ms=measured.Sum(t=>t.Reading.ModelMs);
                var total=group.Sum(t=>t.Reading.EndedMs-t.Reading.StartedMs);
                list.Add(new ModelRow { Model=group.Key.Model,Effort=group.Key.Effort,Turns=group.Count(),
                    FirstCount=first.Count,SpeedCount=measured.Count,
                    MedianFirstMs=first.Count>0?(double?)Statistics.Percentile(first,.5):null,
                    MedianWallMs=Statistics.Percentile(group.Select(t=>t.Reading.EndedMs-t.Reading.StartedMs),.5),
                    Throughput=total>0?(double?)(group.Sum(t=>t.Reading.Output)*1000.0/total):null,
                    Rate=ms>0?(double?)(measured.Sum(t=>t.Reading.MeasuredOutput)*1000.0/ms):null });
            }
            return list.OrderByDescending(r=>r.Turns).ThenBy(r=>r.Model).ThenBy(r=>r.Effort).ToList();
        }
    }
}
