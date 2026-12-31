using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse {
    internal static class ProjectPath {
        public static string Normalize(string path) {
            if (String.IsNullOrWhiteSpace(path)) return null;
            string name=path.Trim().Replace('\\','/');
            if (name.StartsWith("//?/UNC/",StringComparison.OrdinalIgnoreCase)) name="//"+name.Substring(8);
            else if (name.StartsWith("//?/",StringComparison.Ordinal)) name=name.Substring(4);
            string prefix=name.StartsWith("//",StringComparison.Ordinal)?"//":name.StartsWith("/",StringComparison.Ordinal)?"/":"";
            int floor=prefix=="//"?2:name.Length>1 && name[1]==':'?1:0;
            var parts=new List<string>();
            foreach(string item in name.Split('/')) {
                if (item.Length==0 || item==".") continue;
                if (item==".." && parts.Count>floor && parts.Last()!="..") parts.RemoveAt(parts.Count-1);
                else if (item!=".." || (prefix=="" && floor==0)) parts.Add(item);
            }
            string clean=prefix+String.Join("/",parts);
            return clean.Length==0?null:clean;
        }
        public static string Key(string normalized) {
            if (normalized==null) return null;
            bool windows=normalized.StartsWith("//",StringComparison.Ordinal) || (normalized.Length>1 && normalized[1]==':');
            return Locations.Key(windows?normalized.ToUpperInvariant():normalized);
        }
    }

    internal sealed class ProjectSource {
        public string Id, Label;
        public List<ThreadStats> Threads=new List<ThreadStats>();
    }

    internal sealed class Projects {
        public List<ProjectSource> All;
        public Dictionary<string,string> ThreadKeys=new Dictionary<string,string>();
        public Projects(Snapshot data) {
            var map=new Dictionary<string,ProjectSource>();
            foreach (var t in data.Threads.Values.OrderBy(x=>x.Id,StringComparer.Ordinal)) {
                ThreadStats origin;
                if (t.Root==null || !data.Threads.TryGetValue(t.Root,out origin) || origin.ProjectKey==null) origin=t;
                string key=origin.ProjectKey??"unknown";
                ProjectSource group;
                if (!map.TryGetValue(key,out group)) {
                    var name=String.IsNullOrWhiteSpace(origin.Project)?(key=="unknown"?"未归属项目":"根目录"):origin.Project;
                    map.Add(key,group=new ProjectSource{Id=key,Label=name});
                }
                group.Threads.Add(t);
                ThreadKeys[t.Id]=key;
            }
            var same=map.Values.GroupBy(x=>x.Label,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).ToArray();
            foreach(var group in same) foreach(var item in group) item.Label+="  ·  "+item.Id.Substring(0,6);
            All=map.Values.OrderBy(g=>g.Label,StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        public IEnumerable<ProjectSource> Filter(string key) {
            return key==null?All:All.Where(s=>String.Equals(s.Id,key,StringComparison.OrdinalIgnoreCase));
        }
    }

    internal static class LocalRange {
        public static long Epoch(DateTime t) {
            if (t==DateTime.MinValue) return 0;
            if (t==DateTime.MaxValue) return long.MaxValue;
            return new DateTimeOffset(DateTime.SpecifyKind(t,DateTimeKind.Unspecified)).ToUnixTimeMilliseconds();
        }
        public static DateTime Month(DateTime day) {return new DateTime(day.Year,day.Month,1);}
        public static DateTime Begin(DateTime day,string period) {
            return period=="all"?DateTime.MinValue:period=="month"?Month(day):
                period=="week"?Clock.Monday(day):day.Date;
        }
        public static DateTime End(DateTime from,string period) {
            return period=="all"?DateTime.MaxValue:period=="month"?from.AddMonths(1):
                from.AddDays(period=="week"?7:1);
        }
        public static string Date(DateTime value) {return value.ToString("yyyy-MM-dd",Ui.En);}
        public static long Union(IEnumerable<TimeSlice> spans) {
            long end=0,ms=0;
            foreach (var s in spans.OrderBy(x=>x.Start)) {
                if (s.End<=end) continue;
                ms+=s.End-Math.Max(end,s.Start);
                end=s.End;
            }
            return ms;
        }
    }

    internal sealed class ProjectThread {
        public string Id,Model;
        internal string Name;
        public Usage Count;
        public long ActiveMs;
    }
    internal sealed class ProjectSession {
        public string Id;
        internal string Name;
        public Usage Count=new Usage(), Children=new Usage();
        public long ActiveMs;
        public int ChildCount;
        public List<ProjectThread> Threads=new List<ProjectThread>();
        public long Uncached {get{return Math.Max(0,Count.Input-Count.Cached);}}
        public double? Hit {get{return Count.Input>0?(double?)(100.0*Count.Cached/Count.Input):null;}}
        public double? ChildPercent {get{return Count.Total>0?(double?)(100.0*Children.Total/Count.Total):null;}}
    }

    internal sealed class ProjectRow {
        public string Id,Label;
        public Usage Count=new Usage(), Children=new Usage();
        public long ActiveMs;
        public double Share;
        public List<ProjectSession> Sessions=new List<ProjectSession>();
        public long Uncached {get{return Math.Max(0,Count.Input-Count.Cached);}}
        public double? Hit {get{return Count.Input>0?(double?)(100.0*Count.Cached/Count.Input):null;}}
        public double? ChildPercent {get{return Count.Total>0?(double?)(100.0*Children.Total/Count.Total):null;}}
    }

    internal sealed class ProjectReport {
        public string From,Through;
        public Usage Count=new Usage();
        public long ActiveMs;
        public List<ProjectRow> Rows=new List<ProjectRow>();
        public int Sessions {get{return Rows.Sum(x=>x.Sessions.Count);}}
        public long Uncached {get{return Math.Max(0,Count.Input-Count.Cached);}}
        public static ProjectReport Build(Projects projects,DateTime from,DateTime until,long asOfMs,string key=null) {
            var result=new ProjectReport {From=from==DateTime.MinValue?null:LocalRange.Date(from),
                Through=until==DateTime.MaxValue?null:LocalRange.Date(until.AddDays(-1))};
            var all=new List<TimeSlice>();
            long lo=LocalRange.Epoch(from),hi=Math.Min(LocalRange.Epoch(until),asOfMs);
            foreach (var project in projects.Filter(key)) {
                var row=new ProjectRow{Id=project.Id,Label=project.Label};
                var projectTimes=new List<TimeSlice>();
                foreach (var group in project.Threads.GroupBy(x=>x.Root??x.Id)) {
                    var main=group.FirstOrDefault(x=>x.Id==group.Key);
                    var session=new ProjectSession{Id=group.Key,Name=main==null?"主会话记录缺失":main.Name};
                    var sessionTimes=new List<TimeSlice>();
                    foreach(var thread in group) {
                        var count=thread.Between(from,until);
                        var spans=new List<TimeSlice>();
                        session.Count.Add(count);
                        if (thread.Id!=group.Key && count.Requests>0) {
                            session.Children.Add(count);session.ChildCount++;
                        }
                        foreach (var trace in thread.Traces) {
                            var r=trace.Reading;
                            if (!r.HasStart || r.StartedMs>=hi) continue;
                            long last=r.Running?(r.Stale(asOfMs/1000)?r.UpdatedMs:asOfMs):r.EndedMs;
                            long a=Math.Max(lo,r.StartedMs),b=Math.Min(hi,last);
                            if (b>a) spans.Add(new TimeSlice{Start=a,End=b});
                        }
                        if (spans.Count==0 && count.Requests==0) continue;
                        sessionTimes.AddRange(spans);
                        session.Threads.Add(new ProjectThread{Id=thread.Id,Name=thread.Name,Model=thread.Model,
                            Count=count,ActiveMs=LocalRange.Union(spans)});
                    }
                    session.ActiveMs=LocalRange.Union(sessionTimes);
                    if (session.Count.Requests==0 && session.ActiveMs==0) continue;
                    projectTimes.AddRange(sessionTimes);
                    row.Count.Add(session.Count);row.Children.Add(session.Children);
                    row.Sessions.Add(session);
                }
                if (row.Sessions.Count==0) continue;
                row.Sessions=row.Sessions.OrderByDescending(x=>x.Count.Total).ThenBy(x=>x.Id).ToList();
                row.ActiveMs=LocalRange.Union(projectTimes);
                all.AddRange(projectTimes);
                result.Rows.Add(row);result.Count.Add(row.Count);
            }
            result.ActiveMs=LocalRange.Union(all);
            if (result.Count.Total>0)
                foreach(var row in result.Rows) row.Share=row.Count.Total*100.0/result.Count.Total;
            result.Rows=result.Rows.OrderByDescending(r=>r.Count.Total).ThenBy(r=>r.Id).ToList();
            return result;
        }
    }

    internal sealed class DayUsage {
        public string Date;
        public Usage Count;
        public int Level;
        public long Value;
    }
    internal sealed class CalendarReport {
        public string Metric,Month,PeakDate;
        public long Peak,MetricTotal;
        public int ActiveDays;
        public Usage MonthUsage=new Usage();
        public List<DayUsage> Days=new List<DayUsage>();
        public static long Amount(Usage usage,string metric) {
            return metric=="uncached"?Math.Max(0,usage.Input-usage.Cached):metric=="output"?usage.Output:
                metric=="requests"?usage.Requests:usage.Total;
        }
        public static int Intensity(long amount,long peak) {
            if (peak<=0 || amount<=0) return 0;
            double relative=amount/(double)peak;
            return relative<=.05?1:relative<=.2?2:relative<=.45?3:relative<=.75?4:5;
        }
        public static CalendarReport Build(Projects projects,DateTime anchor,DateTime today,string key,string metric) {
            var month=LocalRange.Month(anchor);
            var end=month.AddMonths(1);
            var result=new CalendarReport {Metric=metric,Month=month.ToString("yyyy-MM",Ui.En)};
            var values=new SortedDictionary<DateTime,Usage>();
            foreach(var p in projects.Filter(key)) foreach(var t in p.Threads) foreach(var day in t.Days) {
                if (day.Key>today.Date) continue;
                Usage amount;
                if (!values.TryGetValue(day.Key,out amount)) values[day.Key]=amount=new Usage();
                amount.Add(day.Value);
            }
            foreach(var pair in values) {
                var day=new DayUsage { Date=LocalRange.Date(pair.Key),Count=pair.Value,Value=Amount(pair.Value,metric) };
                result.Days.Add(day);
                if (pair.Key<month || pair.Key>=end) continue;
                result.MonthUsage.Add(day.Count);result.MetricTotal+=day.Value;
                if (day.Count.Requests>0) result.ActiveDays++;
                if (day.Value>result.Peak) {result.Peak=day.Value;result.PeakDate=day.Date;}
            }
            foreach(var day in result.Days)
                if (day.Date.StartsWith(result.Month+"-",StringComparison.Ordinal)) day.Level=Intensity(day.Value,result.Peak);
            return result;
        }
    }
}
