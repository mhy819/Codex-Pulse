using System;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Pulse {
    internal static class Report {
        public static string Arg(string[] args,string name,string fallback=null) {
            int pos = Array.IndexOf(args,name);
            return pos>=0 && pos+1<args.Length ? args[pos+1] : fallback;
        }
        public static int Run(string[] args) {
            if(args.Contains("--runtime")) {
                try {
                    Print(args,StatusProbe.Read(Locations.Key(Locations.Home)));
                    return 0;
                } catch(Exception ex) {
                    Print(args,Json.Codec.Serialize(new {error="无法读取常驻进程，请检查是否已启动 Codex Pulse",reason=ex.GetType().Name}));
                    return 3;
                }
            }
            var sw=Stopwatch.StartNew();
            string cache=args.Contains("--no-cache") ? null : Arg(args,"--cache-dir",Locations.Data);
            UsageIndex db = new UsageIndex(Locations.Home,cache);
            var s=db.Scan();
            long ms=sw.ElapsedMilliseconds;
            var account=args.Contains("--online") ? AccountClient.Read(true) : null;
            var stamp=DateTimeOffset.Now;
            long now=stamp.ToUnixTimeSeconds();
            var today=Clock.Local(now).Date;
            var week=Clock.Monday(today);
            var quota=Quota.Newer(account==null?null:account.Limit,s.LocalQuota);
            var details = new Dictionary<string,object> {
                {"asOf",stamp.ToString("o")}, {"weekStart",week.ToString("yyyy-MM-dd")},
                {"files",s.Files}, {"failed",s.Unreadable}, {"ignoredLines",s.BadLines}, {"duplicates",s.Duplicates},
                {"scanMs",ms}, {"fromCache",db.WarmReads}, {"fileReads",db.DiskReads},
                {"sessions",s.Rows(DateTime.MinValue,DateTime.MaxValue,false,now).Count},
                {"today",s.Between(today,today.AddDays(1))},{"week",s.Between(week,week.AddDays(7))},
                {"outputTokensPerSecond30s", Math.Round(Snapshot.Speed(s.Recent,now),2)},
                {"outputTokensPerSecond10s", Math.Round(Snapshot.Speed(s.Recent,now,10),2)},
                {"outputTokensPerSecond1s", Snapshot.Speed(s.Recent,now,1)},
                {"quota",quota == null ? null : new { source=quota.Source, time=quota.Time, plan=quota.Plan,
                    windows=quota.Windows.Select(w=>new { minutes=w.Minutes, remaining=w.Expired(now)?(double?)null:w.Remaining, reset=w.Reset }) }},
                {"account",account}
            };
            if (args.Contains("--audit-offsets")) details.Add("readOffsets",db.ReadOffsets());
            if (args.Contains("--attribution") || args.Contains("--minutes") || args.Contains("--until-ms")) {
                int minutes;
                long end;
                if (!int.TryParse(Arg(args,"--minutes",args.Contains("--minutes")?"":"15"),out minutes) || minutes<1 || minutes>1440 ||
                    !long.TryParse(Arg(args,"--until-ms",args.Contains("--until-ms")?"":stamp.ToUnixTimeMilliseconds().ToString(Ui.En)),out end)
                    || end<1 || end>stamp.ToUnixTimeMilliseconds())
                    throw new ArgumentException("Use --minutes 1..1440 and --until-ms UTC epoch milliseconds through now.");
                details.Add("attribution",Attribution.Build(s,end,minutes));
            }
            bool trends=args.Contains("--trends") || args.Contains("--project") || args.Contains("--metric");
            CalendarReport calendar=null;
            if (trends || args.Contains("--sessions")) {
                DateTime anchor;
                string period=Arg(args,"--period",trends?"month":args.Contains("--date")?"day":"all");
                string metric=Arg(args,"--metric","total");
                if (period=="today") period="day";
                string project=Arg(args,"--project");
                if (!DateTime.TryParseExact(Arg(args,"--date",LocalRange.Date(today)),"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out anchor) || anchor.Year<1970 || anchor.Year>9998 ||
                    !new[]{"day","week","month","all"}.Contains(period) ||
                    !new[]{"total","uncached","requests","output"}.Contains(metric))
                    throw new ArgumentException("Expected --date yyyy-MM-dd, --period day|week|month|all and --metric total|uncached|output|requests");
                var groups=trends?new Projects(s):null;
                if (args.Contains("--project") && (String.IsNullOrWhiteSpace(project) || project.StartsWith("--",StringComparison.Ordinal)))
                    throw new ArgumentException("Missing project ID.");
                if (project=="current") {
                    string current=Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
                    if (current==null || !groups.ThreadKeys.TryGetValue(current,out project))
                        throw new ArgumentException("Current thread not found; pass a project ID.");
                }
                var selected=project==null?null:groups.Filter(project).FirstOrDefault();
                if (project!=null && selected==null) throw new ArgumentException("Project not found.");
                if (selected!=null) project=selected.Id;
                var from=LocalRange.Begin(anchor,period);
                var end=LocalRange.End(from,period);
                if (args.Contains("--sessions")) {
                    var view=selected==null?s:new Snapshot{Threads=selected.Threads.ToDictionary(t=>t.Id)};
                    var rows=view.Rows(from,end,args.Contains("--split"),now);
                    details.Add("bySession",rows.OrderByDescending(r=>r.Count.Total).ToList());
                }
                if (trends) {
                    calendar=CalendarReport.Build(groups,anchor,today,project,metric);
                    details.Add("trends",new {
                        period=period,anchor=LocalRange.Date(anchor),project=project,
                        projects=ProjectReport.Build(groups,from,end,stamp.ToUnixTimeMilliseconds(),project),
                        calendar=calendar
                    });
                }
            }
            if (args.Contains("--days")) details.Add("byDay",calendar==null?
                s.Days.ToDictionary(x=>LocalRange.Date(x.Key),x=>x.Value):calendar.Days.ToDictionary(x=>x.Date,x=>x.Count));
            if(args.Contains("--personal"))
                details.Add("personal",PersonalForecast.All(s,quota,now,args.Contains("--audit-offsets")));
            if (args.Contains("--insights") || args.Contains("--diagnostics") || args.Contains("--turn") || trends || args.Contains("--scenarios") || args.Contains("--personal"))
                details.Add("scenarios",ScenarioReport.All(quota,s.Quotas,now));
            bool diagnostics=args.Contains("--diagnostics") || args.Contains("--turn");
            if (args.Contains("--live") || args.Contains("--thread") || args.Contains("--insights") || diagnostics) {
                string desktop=DesktopRoute.Read(Locations.Home);
                string pin=Arg(args,"--thread");
                if (pin=="current") pin=Environment.GetEnvironmentVariable("CODEX_THREAD_ID")??"missing";
                var focus=FocusInfo.Resolve(s,now,desktop,pin);
                if (args.Contains("--insights") || diagnostics) {
                    var history=Analysis.Build(focus.Thread);
                    if (diagnostics) {
                        var thread=focus.Thread;
                        var traces=thread==null?new List<TurnTrace>():thread.Traces;
                        var chosen=Arg(args,"--turn");
                        var selected=traces.FirstOrDefault(x=>chosen==null || x.Reading.TurnId==chosen);
                        long at=stamp.ToUnixTimeMilliseconds();
                        details.Add("diagnostics",new {
                            context=ContextAnalysis.Build(s,thread,history),
                            models=ModelRow.Compare(s),
                            signals=traces.Select(x=>new { id=x.Reading.TurnId,
                                signal=SpeedSignal.Read(thread,x.Reading.Running?at:x.Reading.EndedMs,"auto",x.Reading) }).ToList(),
                            turns=traces.Select(t=>{
                                var p=TurnProfile.Build(t,at);
                                if (t!=selected) p.Segments=null;
                                return p;
                            }).ToList(),
                            selected=selected==null?null:selected.Reading.TurnId,
                            steps=selected==null?null:selected.Steps
                        });
                    }
                    details.Add("insights",new {
                        forecasts=Forecast.All(quota,now),
                        current=history,
                        today=CacheTotals.From(s.Between(today,today.AddDays(1))),
                        week=CacheTotals.From(s.Between(week,week.AddDays(7))),
                        compressions=s.Threads.Values.Sum(t=>t.Compressions.Count)
                    });
                }
                details.Add("live",new {
                    source=focus.Source, desktopThread=desktop, requested=focus.Requested,
                    current=LiveReport.Summary(focus.Thread,stamp.ToUnixTimeMilliseconds(),Snapshot.Span,true),
                    active=s.Threads.Values.Where(t=>!t.Archived && t.Live.Active(now) &&
                        (t.Id==t.Root || args.Contains("--split"))).OrderByDescending(t=>t.Live.Activity)
                        .Select(t=>LiveReport.Summary(t,stamp.ToUnixTimeMilliseconds(),Snapshot.Span,false)).ToArray()
                });
            }
            var codec=new System.Web.Script.Serialization.JavaScriptSerializer {MaxJsonLength=67108864};
            if(args.Contains("--health")) {
                string id=Arg(args,"--thread");
                if(id=="current") id=Environment.GetEnvironmentVariable("CODEX_THREAD_ID")??"missing";
                var target=FocusInfo.Resolve(s,now,DesktopRoute.Read(Locations.Home),id);
                details.Add("health",MonitorHealth.Build(s,quota,account,target,now,db,ReadOnlyRpc.Current.Snapshot(),new ResourceMeter(),
                    account==null,Locations.Home,null));
            }
            Print(args,codec.Serialize(details));
            return s.Unreadable>0 ? 2 : 0;
        }
        static void Print(string[] args,string text) {
            string target=Arg(args,"--out");
            if (target!=null) File.WriteAllText(target,text,new System.Text.UTF8Encoding(false));
            else {
                using (var stream=Console.OpenStandardOutput())
                using (var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(false))) writer.WriteLine(text);
            }
        }
    }
}
