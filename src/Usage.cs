using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    internal static class Json {
        [ThreadStatic] static JavaScriptSerializer serializer;
        public static JavaScriptSerializer Codec {
            get { return serializer ?? (serializer = new JavaScriptSerializer { MaxJsonLength = 4194304, RecursionLimit = 128 }); }
        }
        public static Map Parse(string s) { return Codec.DeserializeObject(s) as Map; }
        public static object Get(this Map d, string k) {
            object o;
            return d != null && d.TryGetValue(k, out o) ? o : null;
        }
        public static Map Obj(this Map d, string k) { return d.Get(k) as Map; }
        public static string Str(this Map d, string k) { return d.Get(k) as string; }
        public static long Num(this Map d, string k, long fallback = 0) {
            object o = d.Get(k);
            if (o is int) return (int)o;
            if (o is long) return (long)o;
            long n;
            return o != null && long.TryParse(o.ToString(), out n) ? n : fallback;
        }
    }

    internal static class Clock {
        public static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }
        public static DateTime Local(long t) { return DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime; }
        public static DateTime Monday(DateTime date) { return date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7)); }
        public static long Seconds(string iso) {
            DateTimeOffset dt;
            return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt)
                ? dt.ToUnixTimeSeconds() : 0;
        }
    }

    public class Limit {
        public int Minutes;
        public double Remaining;
        public long Reset;
        public bool Expired(long t) { return Reset > 0 && Reset <= t; }
        public string Label() {
            if (Minutes <= 0) return "当前";
            if (Minutes % 1440 == 0) return (Minutes / 1440) + " 天";
            if (Minutes % 60 == 0) return (Minutes / 60) + " 小时";
            return Minutes + " 分钟";
        }
        internal static Limit Read(Map m) {
            object value = m.Get("usedPercent") ?? m.Get("used_percent");
            if (value == null || value is bool) return null;
            double used;
            if (!double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out used) || double.IsNaN(used) || double.IsInfinity(used)) return null;
            long reset = m.Num("resetsAt", m.Num("resets_at"));
            return new Limit { Minutes = (int)m.Num("windowDurationMins", m.Num("window_minutes")),
                Remaining = Math.Min(100, Math.Max(0, 100 - used)), Reset = reset < 253402300799L ? reset : 0 };
        }
    }

    public class Quota {
        public long Time;
        public string Plan;
        public string Source;
        public List<Limit> Windows = new List<Limit>();
        internal static Quota From(Map m, long ts, string source) {
            string id = m.Str("limitId") ?? m.Str("limit_id");
            if (!string.IsNullOrEmpty(id) && !id.Equals("codex", StringComparison.OrdinalIgnoreCase)) return null;
            Quota q = new Quota { Time = ts, Plan = m.Str("planType") ?? m.Str("plan_type"), Source = source };
            foreach (string key in new[] { "primary", "secondary" }) {
                Limit w = Limit.Read(m.Obj(key));
                if (w != null) q.Windows.Add(w);
            }
            return q.Windows.Count == 0 ? null : q;
        }
        internal static Quota FromRpc(Map result, long ts) {
            return From(result.Obj("rateLimitsByLimitId").Obj("codex") ?? result.Obj("rateLimits"), ts, "账户接口");
        }
        public static Quota Newer(Quota a, Quota b) {
            return a == null || (b != null && b.Time > a.Time) ? b : a;
        }
    }

    // Cached and reasoning tokens are subsets, never additional usage.
    public class Usage {
        public long Input, Cached, Output, Reasoning, Total, Requests;
        public void Add(Usage u) {
            Input += u.Input; Cached += u.Cached; Output += u.Output;
            Reasoning += u.Reasoning; Total += u.Total; Requests += u.Requests;
        }
        internal static Usage Read(Map d) {
            if (d == null) return null;
            long input = Math.Max(0, d.Num("input_tokens"));
            long output = Math.Max(0, d.Num("output_tokens"));
            return new Usage { Input = input, Cached = Math.Max(0, d.Num("cached_input_tokens")),
                Output = output, Reasoning = Math.Max(0, d.Num("reasoning_output_tokens")),
                Total = Math.Max(0, d.Num("total_tokens", input + output)), Requests = 1 };
        }
        public Usage Delta(Usage prior) {
            return new Usage { Input = Math.Max(0, Input - prior.Input), Cached = Math.Max(0, Cached - prior.Cached),
                Output = Math.Max(0, Output - prior.Output), Reasoning = Math.Max(0, Reasoning - prior.Reasoning),
                Total = Math.Max(0, Total - prior.Total), Requests = 1 };
        }
    }
    public class Sample {
        public long At, AtMs, MeasureMs, Window;
        public string Key, TurnId, Model;
        public long Ms { get {return AtMs>0?AtMs:At*1000;} }
        public Usage Count;
    }
    public class FileState {
        public const int Format=11;
        public int Schema=Format;
        internal long Created;
        internal string Signature;
        public LiveTrack Tracking = new LiveTrack();
        public bool Archived;
        public long Size, Modified, Offset, HistoryStart;
        public bool Metadata, Modern, Fork;
        public string Id, Root, Project, ProjectKey, Model;
        public Usage Last;
        public Quota Quota;
        public List<Quota> Quotas=new List<Quota>();
        public List<Sample> Events = new List<Sample>();
        public int BadLines;
        internal void ShareMetadata(int firstSample,int firstQuota) {
            // Only immutable payloads are shared. Preserve every timestamp,
            // response key and quota point used by the prediction backtest.
            for(int i=Math.Max(1,firstSample);i<Events.Count;i++) {
                var a=Events[i-1];var b=Events[i];
                if(a.TurnId==b.TurnId) b.TurnId=a.TurnId;
                if(a.Model==b.Model) b.Model=a.Model;
            }
            for(int i=Math.Max(1,firstQuota);i<Quotas.Count;i++) {
                var a=Quotas[i-1];var b=Quotas[i];
                if(a.Plan==b.Plan) b.Plan=a.Plan;
                if(a.Windows.Count!=b.Windows.Count) continue;
                bool same=true;
                for(int j=0;j<a.Windows.Count;j++) {
                    var x=a.Windows[j];var y=b.Windows[j];
                    if(x.Minutes!=y.Minutes || x.Remaining!=y.Remaining || x.Reset!=y.Reset) {same=false;break;}
                }
                if(same) b.Windows=a.Windows;
            }
        }
    }

    public class ThreadStats {
        public List<TurnTrace> Traces=new List<TurnTrace>();
        public ThreadLive Live = new ThreadLive();
        public List<Sample> Samples=new List<Sample>();
        public List<Compression> Compressions=new List<Compression>();
        public bool Archived;
        public string Id, Root, Name, Project, ProjectKey, Model;
        public long Last;
        public Dictionary<DateTime, Usage> Days = new Dictionary<DateTime, Usage>();
        // Match the local-day buckets used for totals without rescanning raw events.
        internal readonly Dictionary<DateTime,long> LastByDay = new Dictionary<DateTime,long>();
        public List<Sample> Recent = new List<Sample>();
        public Usage Between(DateTime start, DateTime end) {
            long ignored;
            return Between(start,end,out ignored);
        }
        internal Usage Between(DateTime start,DateTime end,out long last) {
            var u = new Usage();
            last=0;
            foreach (var day in Days) {
                if (day.Key < start || day.Key >= end) continue;
                u.Add(day.Value);
                long stamp;
                if (LastByDay.TryGetValue(day.Key,out stamp)) last=Math.Max(last,stamp);
            }
            return u;
        }
        public void Append(Sample s, long now) {
            Samples.Add(s);
            DateTime day = Clock.Local(s.At).Date;
            Usage u;
            if (!Days.TryGetValue(day, out u)) Days[day] = u = new Usage();
            u.Add(s.Count);
            long stamp;
            if (!LastByDay.TryGetValue(day,out stamp) || stamp<s.At) LastByDay[day]=s.At;
            Last = Math.Max(s.At, Last);
            if (s.At > now - Snapshot.Span - Snapshot.Chart) Recent.Add(s);
        }
    }

    public class Row {
        public string Id, Name, Project, Model;
        public Usage Count = new Usage();
        public long Last;
        public int Children;
        public double Speed;
        public bool Child;
    }

    public class Snapshot {
        public const int Span = 30, Chart = 60;
        public Dictionary<string, ThreadStats> Threads = new Dictionary<string,ThreadStats>();
        public Dictionary<DateTime,Usage> Days = new Dictionary<DateTime,Usage>();
        public List<Sample> Recent = new List<Sample>();
        public Quota LocalQuota;
        public List<Quota> Quotas=new List<Quota>();
        public int Files, Target, Unreadable, BadLines, Duplicates;
        public string Warning;
        public bool Scanning;
        public Usage Between(DateTime from, DateTime to) {
            Usage result = new Usage();
            foreach (var pair in Days) if (pair.Key >= from && pair.Key < to) result.Add(pair.Value);
            return result;
        }
        public static double Speed(IEnumerable<Sample> samples, long now, int seconds=Span) {
            long output = 0;
            foreach (var s in samples) if (s.At > now - seconds && s.At <= now) output += s.Count.Output;
            return output / (double)seconds;
        }
        public double[] Curve(long now, int seconds=Span) {
            var buckets = new long[Chart + seconds];
            foreach (var s in Recent) {
                long i = buckets.Length - 1 - (now - s.At);
                if (i >= 0 && i < buckets.Length) buckets[i] += s.Count.Output;
            }
            long total = 0;
            var curve = new double[Chart];
            for (int i=0; i<buckets.Length; ++i) {
                total += buckets[i];
                if (i >= seconds) { total -= buckets[i - seconds]; curve[i - seconds] = total / (double)seconds; }
            }
            return curve;
        }
        public List<Row> Rows(DateTime start, DateTime end, bool split, long now, int seconds=Span) {
            var rows = new Dictionary<string,Row>();
            foreach (ThreadStats t in Threads.Values) {
                long last;
                var amount = t.Between(start,end,out last);
                if (amount.Requests == 0) continue;
                string id = split ? t.Id : t.Root;
                Row r;
                if (!rows.TryGetValue(id, out r)) {
                    ThreadStats main;
                    if (!Threads.TryGetValue(id,out main)) main = t;
                    rows[id] = r = new Row { Name = main.Name, Id = id, Project = main.Project,
                        Model = main.Model, Child = split && t.Id != t.Root };
                }
                if (t.Id != id) r.Children++;
                r.Count.Add(amount);
                r.Last = Math.Max(r.Last,last);
                r.Speed += Speed(t.Recent,now,seconds);
            }
            return rows.Values.ToList();
        }

        static void SortHistory(ThreadStats t) {
            if (t.Traces.Count>1) t.Traces=t.Traces.GroupBy(p=>p.Reading.TurnId??p.Reading.StartedMs.ToString())
                .Select(g=>g.OrderByDescending(p=>p.Reading.UpdatedMs).ThenByDescending(p=>p.StepCount).First())
                .OrderByDescending(p=>p.Reading.StartedMs).ToList();
        }
        internal void Totals(long now) {
            foreach (var t in Threads.Values) {
                foreach(var s in t.Recent) if(s.At>now-Span-Chart) Recent.Add(s);
                foreach (var pair in t.Days) {
                    Usage amount;
                    if (!Days.TryGetValue(pair.Key,out amount)) Days[pair.Key]=amount=new Usage();
                    amount.Add(pair.Value);
                }
            }
        }
        // Only used for a verified append to a uniquely owned thread. Unchanged
        // samples and completed traces are immutable across snapshots.
        internal static ThreadStats RefreshThread(FileState f,ThreadStats previous,Dictionary<string,string> titles,long now) {
            string name;
            if(!titles.TryGetValue(f.Id,out name)) name=f.Id!=f.Root?"子会话":(f.Project??"未命名会话");
            var t=new ThreadStats {Id=f.Id,Root=f.Root??f.Id,Archived=f.Archived,Name=name,
                ProjectKey=f.ProjectKey,Project=f.Project,Model=f.Model,Live=f.Tracking.Freeze(),Last=previous.Last,
                Samples=new List<Sample>(f.Events.Count),Compressions=f.Tracking.History.Events.Select(c=>c.Copy()).ToList()};
            t.Samples.AddRange(previous.Samples);
            if(t.Compressions.Count>1) {
                var unique=new List<Compression>();
                foreach(var e in t.Compressions)
                    if(!unique.Any(c=>c.AtMs==e.AtMs || (e.ResponseId!=null && e.ResponseId==c.ResponseId))) unique.Add(e);
                t.Compressions=unique;
            }
            foreach(var day in previous.Days) {
                var u=new Usage();u.Add(day.Value);t.Days.Add(day.Key,u);
            }
            foreach(var day in previous.LastByDay) t.LastByDay.Add(day.Key,day.Value);
            foreach(var s in previous.Recent) if(s.At>now-Span-Chart) t.Recent.Add(s);
            for(int i=previous.Samples.Count;i<f.Events.Count;i++) t.Append(f.Events[i],now);
            t.Traces.AddRange(f.Tracking.Finished);
            if(f.Tracking.Trace!=null && f.Tracking.Turn!=null && f.Tracking.Turn.HasStart)
                t.Traces.Add(f.Tracking.Trace.Freeze(f.Tracking.Turn));
            SortHistory(t);
            return t;
        }
        public static Snapshot Build(IEnumerable<FileState> files, Dictionary<string,string> titles, long now) {
            var snap = new Snapshot();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (FileState f in files) {
                snap.Files++; snap.BadLines += f.BadLines;
                snap.LocalQuota = Quota.Newer(snap.LocalQuota, f.Quota);
                snap.Quotas.AddRange(f.Quotas);
                if (string.IsNullOrEmpty(f.Id)) continue;
                ThreadStats t;
                if (!snap.Threads.TryGetValue(f.Id,out t)) {
                    string name;
                    if (!titles.TryGetValue(f.Id, out name)) name = f.Id != f.Root ? "子会话" : (f.Project ?? "未命名会话");
                    snap.Threads[f.Id] = t = new ThreadStats { Id=f.Id, Root=f.Root ?? f.Id, Name=name, Archived=f.Archived,
                        Model=f.Model, Project=f.Project,ProjectKey=f.ProjectKey };
                }
                if (t.ProjectKey==null && f.ProjectKey!=null) { t.ProjectKey=f.ProjectKey;t.Project=f.Project; }
                t.Archived=t.Archived && f.Archived;
                t.Traces.AddRange(f.Tracking.Finished);
                if (f.Tracking.Trace!=null && f.Tracking.Turn!=null && f.Tracking.Turn.HasStart)
                    t.Traces.Add(f.Tracking.Trace.Freeze(f.Tracking.Turn));
                foreach (var e in f.Tracking.History.Events)
                    if (!t.Compressions.Any(c=>c.AtMs==e.AtMs || (e.ResponseId!=null && e.ResponseId==c.ResponseId)))
                        t.Compressions.Add(e.Copy());
                if (Math.Max(f.Tracking.Activity,f.Tracking.ContextAt)>=Math.Max(t.Live.Activity,t.Live.ContextAt))
                    t.Live=f.Tracking.Freeze();
                if (f.Events.Count != 0 && f.Events[f.Events.Count-1].At >= t.Last && f.Model != null) t.Model=f.Model;
                foreach (var s in f.Events) {
                    if (!seen.Add(s.Key)) { snap.Duplicates++; continue; }
                    t.Append(s, now);
                }
            }
            foreach (var t in snap.Threads.Values) SortHistory(t);
            snap.Totals(now);
            return snap;
        }
    }
}
