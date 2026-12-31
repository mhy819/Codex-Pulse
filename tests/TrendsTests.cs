using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Pulse {
    internal partial class Tests {
        // The audit sends only elapsed times and percentages, one reset window
        // per line. Feed the production estimator exactly the prior prefix.
        static void ReplayScenarios() {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            var serializer=new System.Web.Script.Serialization.JavaScriptSerializer {MaxJsonLength=67108864};
            string line;
            while((line=Console.ReadLine())!=null) {
                var payload=Json.Parse(line);
                var limits=(object[])payload["values"];
                var probes=new HashSet<long>(((object[])payload["anchors"]).Select(x=>Convert.ToInt64(x)));
                var history=new List<Quota>();
                var output=new List<ScenarioReport>();
                int minutes=(int)payload.Num("minutes");
                foreach(object[] entry in limits) {
                    var window=new Limit {Minutes=minutes,Reset=Convert.ToInt64(entry[1]),Remaining=100-Convert.ToDouble(entry[2])};
                    var q=new Quota{Time=Convert.ToInt64(entry[0]),Windows=new List<Limit>{window}};
                    if (probes.Contains(q.Time)) output.Add(ScenarioReport.Compute(q,window,history,q.Time));
                    history.Add(q);
                }
                Console.WriteLine(serializer.Serialize(output));
            }
        }

        static readonly DateTime trendDate=new DateTime(2024,9,30,16,30,0,DateTimeKind.Local);
        static ThreadStats TrendThread(Snapshot snap,string id,string parent,string path,long now) {
            var normalized=ProjectPath.Normalize(path);
            var thread=new ThreadStats {Id=id,Root=parent,Name="会话 "+id,Project=normalized==null?null:normalized.Split('/').Last(),
                Model="test",ProjectKey=ProjectPath.Key(normalized)};
            snap.Threads.Add(id,thread);
            return thread;
        }
        static void TrendSample(ThreadStats thread,long at,long total) {
            thread.Append(new Sample{At=at,Count=new Usage{Input=total*9/10,Cached=total*3/10,
                Output=total/10,Total=total,Requests=1}},at);
        }
        static void TrendInterval(ThreadStats thread,long start,long end,long updated=0) {
            thread.Traces.Add(new TurnTrace{Reading=new TurnReading{StartedMs=start,EndedMs=end,UpdatedMs=updated==0?end:updated,
                HasStart=true,Phase=end==0?"处理中":"已完成",TurnId="range"+start}});
        }
        const string TestDrive="D:";
        static Snapshot ProjectFixture() {
            var snap=new Snapshot();
            long now=Stamp(trendDate),midnight=Stamp(trendDate.Date);
            var first=TrendThread(snap,"m","m",@"\\?\"+TestDrive+@"\one\demo\",now);
            var child=TrendThread(snap,"c","m",TestDrive+@"\tools\agent",now);
            var second=TrendThread(snap,"other","other",TestDrive.ToLowerInvariant()+"/two/Demo",now);
            var same=TrendThread(snap,"same","same",TestDrive+"/ONE/Demo/.",now);
            var spare=TrendThread(snap,"lost","lost",null,now);
            TrendSample(first,now-8,100);
            TrendSample(first,midnight,100);
            TrendSample(first,midnight-1,800);
            TrendSample(first,Stamp(new DateTime(2024,2,29,23,59,59,DateTimeKind.Local)),400);
            TrendSample(child,now-6,200);
            TrendSample(second,now,150);
            TrendSample(same,now-10,50);
            TrendSample(spare,Stamp(new DateTime(2024,8,24,11,0,0,DateTimeKind.Local)),100);
            TrendInterval(first,(now-60)*1000,(now-30)*1000);
            TrendInterval(child,(now-40)*1000,(now-20)*1000);
            TrendInterval(first,(midnight-100)*1000,(midnight+5)*1000);
            TrendInterval(second,(now-15)*1000,0,(now-2)*1000);
            TrendInterval(same,(now-50)*1000,(now-35)*1000);
            return snap;
        }
        static void TrendChecks() {
            long now=Stamp(trendDate);var d=trendDate.Date;
            Check(ProjectPath.Normalize(@"\\?\UNC\server\share\..\sub\.\path\")=="//server/share/sub/path","UNC ceiling and long prefix");
            Check(ProjectPath.Normalize(@"\\?\"+TestDrive+@"\test\..\a\.\")==TestDrive+"/a","long path normalization");
            Check(ProjectPath.Key(TestDrive.ToLowerInvariant()+"/PROJECT/one")==ProjectPath.Key(TestDrive+"/project/ONE") &&
                ProjectPath.Key("/example/Test")!=ProjectPath.Key("/example/test"),"platform case rules");
            Check(ProjectPath.Normalize(null)==null && ProjectPath.Key(null)==null,"unknown project");
            var snap=ProjectFixture();
            var g=new Projects(snap);
            var k=g.ThreadKeys["m"];
            Check(k==g.ThreadKeys["c"] && k==g.ThreadKeys["same"] && k!=g.ThreadKeys["other"],"root has priority over child path");
            Check(g.All.Count==3 && g.All.Select(r=>r.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count()==3,"same leaf disambiguation");
            Check(g.Filter("unknown").Single().Threads.Single().Id=="lost","unknown workdir retained");
            var result=ProjectReport.Build(g,d,d.AddDays(1),now*1000);
            var top=result.Rows.First();
            Check(result.Rows.Count==2 && result.Sessions==3 && result.Count.Total==600,"daily project rank");
            Check(top.Id==k && top.Count.Total==450 && top.Share==75 && top.Uncached==270 && top.Hit>33,"project share and input");
            Check(result.ActiveMs==60000 && top.ActiveMs==45000 && result.Rows.Last().ActiveMs==15000,"overlap union and cross-midnight clipping");
            Check(top.Children.Total==200 && top.Sessions[0].Count.Total==400 &&
                top.Sessions[0].ChildPercent==50 && top.Sessions[0].ChildCount==1,"root children counted once");
            Check(top.Sessions[0].Threads.Count==2 && top.Sessions[0].Threads.Sum(x=>x.Count.Total)==400,"expand into individual threads");
            Check(top.Sessions[0].Threads.Sum(x=>x.ActiveMs)>top.Sessions[0].ActiveMs,"activity is not sum of overlapping children");
            var week=LocalRange.Begin(d,"week");
            var weekReport=ProjectReport.Build(g,week,LocalRange.End(week,"week"),now*1000);
            Check(weekReport.From=="2024-09-30" && weekReport.Through=="2024-10-06" && weekReport.Count.Total==600,"ISO week across month");
            var recent=ProjectReport.Build(g,LocalRange.Month(d),d.AddDays(1),now*1000,k.ToLowerInvariant());
            Check(recent.Rows.Single().Share==100 && recent.Count.Total==1250 && recent.ActiveMs==145000,"filtered project monthly amounts");
            Check(ProjectReport.Build(g,DateTime.MinValue,DateTime.MaxValue,now*1000).Count.Total==1900,"all periods aligned");
            Check(ProjectReport.Build(g,d.AddDays(1),d.AddDays(2),now*1000).Rows.Count==0,"future period empty");
            var json=Json.Codec.Serialize(result);
            Check(!json.Contains("会话 m") && !json.Contains("D:") && !json.Contains("\"Name\""),"no titles or paths in trends export");
            var cal=CalendarReport.Build(g,d,d,null,"total");
            Check(cal.ActiveDays==2 && cal.MetricTotal==1400 && cal.Peak==800 && cal.PeakDate=="2024-09-29","heatmap monthly leader");
            Check(cal.Days.Count==4 && cal.Days.Last().Level==4 && cal.Days.First().Level==0,"retained days with current month scale only");
            var leap=CalendarReport.Build(g,new DateTime(2024,2,10),d,k,"requests");
            Check(leap.PeakDate=="2024-02-29" && leap.MetricTotal==1 && leap.ActiveDays==1,"observed leap day");
            Check(CalendarReport.Build(g,d,d,k,"uncached").MetricTotal==750 && CalendarReport.Build(g,d,d,k,"output").MetricTotal==125,"project metrics");
            Check(CalendarReport.Build(g,d,d.AddDays(-1),k,"total").MonthUsage.Total==800,"no future cells");
            Check(CalendarReport.Build(g,d.AddMonths(-2),d,null,"total").PeakDate==null,"empty month");
            Check(new long[]{0,5,6,20,21,45,46,75,76,100}.Select(v=>CalendarReport.Intensity(v,100))
                .SequenceEqual(new[]{0,1,2,2,3,3,4,4,5,5}),"five heat levels and boundaries");
            TrendInterval(snap.Threads["lost"],(now-1200)*1000,0,(now-1000)*1000);
            Check(ProjectReport.Build(g,d,d.AddDays(1),now*1000,"unknown").ActiveMs==200000,"stale activity ends at last signal");
            ScenarioChecks(now);
            Console.WriteLine("Passed "+checks+" checks through projects, calendar and scenarios.");
        }
        static Quota PercentSnapshot(long at,long reset,double used,int duration=10080,string plan="example") {
            return new Quota{Time=at,Plan=plan,Source="本地测试",
                Windows=new List<Limit>{new Limit{Reset=reset,Minutes=duration,Remaining=100-used}}};
        }
        static void ScenarioChecks(long now) {
            long reset=now+5*86400,mid=Stamp(trendDate.Date);
            var current=PercentSnapshot(now,reset,30);
            var history=new[]{
                PercentSnapshot(now-86400,reset,6),PercentSnapshot(mid+60,reset,9),
                PercentSnapshot(now-7200,reset,19),PercentSnapshot(now-3600,reset-4,24),
                PercentSnapshot(now-1800,reset,28),PercentSnapshot(now-1800,reset,27),
                PercentSnapshot(now-3600,reset+60,80),PercentSnapshot(now-1200,reset,98,10080,"other"),
                PercentSnapshot(now-55,reset,99,300),PercentSnapshot(now+100,reset,100)};
            var q=ScenarioReport.All(current,history,now).Single();
            Check(q.Samples==6 && !q.Revised,"unique history per second, correct reset, plan, duration, past only");
            Check(q.Cases.Count==3 && q.Cases[0].Label=="保守" && q.Cases[2].Label=="轻度","three cases");
            Check(q.CycleRate==.625 && q.HistoryRate==1 && q.RecentRate==5.5 && q.Cases[1].Rate==.8125,"cycle and history");
            Check(q.NearSamples==3 && q.NearRate==4.75 && q.Cases[1].NextUse==4.75,"median next-hour estimate");
            Check(q.Cases[0].Rate==6 && q.Cases[2].FirstRate==.8125 && q.Cases[2].ActiveHours==34.5,"peak rate and work schedule");
            Check(q.Cases[0].EmptyAt<q.Cases[1].EmptyAt && q.Cases[2].EmptyAt==null && q.LatestEmpty==null
                && q.MinRemaining==0 && q.MaxRemaining>0,"ordered range allows survival through reset");
            Check(q.PartialBudget && q.BudgetStart==mid+60 && q.BudgetEnd==mid+86400 &&
                q.Spent==21 && q.Over && Math.Abs(q.Budget.Value-91*86340.0/(reset-mid-60))<1e-8,"budget from known anchor");
            var revised=ScenarioReport.All(current,history.Concat(new[]{PercentSnapshot(now-1500,reset,5)}),now)[0];
            Check(revised.Revised && revised.BudgetStart==now-1500 && revised.Samples==2 && revised.HistoryRate==null,"discontinuity drops pre-revision readings");
            var none=ScenarioReport.All(current,new Quota[0],now)[0];
            Check(none.RecentFallback && none.NearSamples==0 && none.Spent==0 && none.Cases[1].Rate==.625,"sparse quota falls back and marks missing budget");
            Check(ScenarioReport.All(null,history,now).Length==0,"missing quota");
            var stale=ScenarioReport.All(current,history,now+1801)[0];
            Check(stale.Cases.Count==0 && stale.Budget==null,"stale snapshot has no scenarios");
            Check(ScenarioReport.All(current,history,reset)[0].Remaining==null,"expired cycle suppressed");
            Check(ScenarioReport.All(PercentSnapshot(now,0,4),history,now)[0].Cases.Count==0,"unknown reset suppressed");
            Check(ScenarioReport.All(PercentSnapshot(now,now+7*86400-15,13),history,now)[0].Cases.Count==0,"young cycle suppressed");
            Check(ScenarioReport.All(PercentSnapshot(now,reset,100),history,now)[0].Cases.Count==0,"depleted cannot imply future consumption");
            var shortQ=ScenarioReport.All(PercentSnapshot(now,now+900,70,300),new[]{PercentSnapshot(now-120,now+900,69,300)},now)[0];
            Check(shortQ.Unit=="小时" && shortQ.NextThrough==now+900 && shortQ.Budget==31 && shortQ.Cases.All(c=>c.NextUse==c.ProjectedUse),"short window clamps hourly budget and projection");
            var friday=Stamp(new DateTime(2024,10,4,18,30,0,DateTimeKind.Local));
            var monday=Stamp(new DateTime(2024,10,7,9,0,0,DateTimeKind.Local));
            var light=ScenarioReport.Project("light",2,friday,monday+7200,2,true);
            Check(light.ActiveHours==2.5 && light.EmptyAt==monday+1800 && light.NextUse==1,"skip nights and weekends");
            var pause=ScenarioReport.Project("light",2,friday+3600,monday,2,true);
            Check(pause.Remaining==2 && pause.EmptyAt==null && pause.ActiveHours==0,"inactive window consumes nothing");
            var lunch=Stamp(trendDate.Date.AddHours(11.5));
            var split=ScenarioReport.Project("light",2,lunch,lunch+4*3600,5,true,4);
            Check(split.NextUse==2 && split.ProjectedUse==5 && split.EmptyAt==null,"lunch gap and exact reset are handled");
            var limited=ScenarioReport.Project("test",2,now,reset,1,false,4);
            Check(limited.EmptyAt==now+900 && limited.NextUse==1 && limited.Remaining==0,"first hour capped by remaining quota");
            var idle=ScenarioReport.Project("test",2,now,reset,1,false,0);
            Check(idle.EmptyAt==now+5400 && idle.NextUse==0,"zero near rate can recover later");
            BudgetChecks(now);
        }
        static ScenarioReport BudgetRow(long at,bool over) {
            return new ScenarioReport {Minutes=10080,At=at,Reset=Stamp(trendDate.Date.AddDays(4)),Unit="日",
                BudgetStart=Stamp(trendDate.Date),BudgetEnd=Stamp(trendDate.Date.AddDays(1)),Budget=12,Spent=over?14:10,Over=over};
        }
        static NoticeHub BudgetCrossing(long now,bool foreground=false,bool muted=false) {
            var hub=new NoticeHub((now-10)*1000);
            hub.Settings(muted,true);
            hub.ObserveBudget(BudgetRow(now-6,false),"plan",(now-6)*1000,foreground);
            hub.ObserveBudget(BudgetRow(now,true),"plan",now*1000,foreground);
            return hub;
        }
        static void BudgetChecks(long now) {
            var h=BudgetCrossing(now);
            Check(h.Unread==1 && h.Highlight.Budget && h.Highlight.ThreadId==null,"budget notification is global");
            var later=BudgetRow(now+3,true);later.Reset+=3;
            h.ObserveBudget(later,"plan",(now+3)*1000,false);
            h.ObserveBudget(BudgetRow(now+4,false),"plan",(now+4)*1000,false);
            h.ObserveBudget(BudgetRow(now+6,true),"plan",(now+6)*1000,false);
            Check(h.Items.Count==1 && h.Take((now+7)*1000,null,false).Single().Budget,"one crossing per day despite jitter");
            var silent=BudgetCrossing(now,true);
            Check(silent.Unread==0 && silent.Items.Single().Quiet && BudgetCrossing(now,false,true).Unread==0,"foreground and mute filters");
            var startup=new NoticeHub((now-50)*1000);
            startup.ObserveBudget(BudgetRow(now,true),"plan",now*1000,false);
            startup.ObserveBudget(BudgetRow(now+2,true),"plan",(now+2)*1000,false);
            Check(startup.Items.Count==0,"no replay of startup overrun");
            var next=BudgetRow(now+86400,false);
            next.BudgetStart+=86400;next.BudgetEnd+=86400;
            h.ObserveBudget(next,"plan",next.At*1000,false);
            next.At+=1;next.Spent=15;next.Over=true;
            h.ObserveBudget(next,"plan",next.At*1000,false);
            Check(h.Items.Count==2,"new budget can alert again");
        }

        static void TrendLayout() {
            var data=ProjectFixture();
            var now=Stamp(trendDate);
            var notices=BudgetCrossing(now);
            var detail=new Inspector(()=>{},null,null,notices);
            var w=detail.Win;
            var quota=PercentSnapshot(now,now+5*86400,30);
            detail.Set(data,now,null,false,30,null,"m",quota);
            Action<string> click=name=>w.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            click("ProjectsTab");
            var ranks=w.El<ListBox>("ProjectRows");
            var list=w.El<ListBox>("ProjectSessions");
            Check(ranks.Items.Count==2 && list.Items.Count==2 && w.Text("PChildren").Text.Contains("200"),"week list and summary");
            click("PSplit");
            Check(list.Items.Count==3 && list.Items.Cast<Contribution>().Sum(x=>x.Value)==450,"split only affects list");
            var previous=ranks.SelectedItem;
            list.SelectedIndex=1;
            var contribution=list.SelectedItem;
            detail.Set(data,now+15,null,false,30,null,"m",quota);
            Check(previous==ranks.SelectedItem && contribution==list.SelectedItem,"live tick keeps project and thread selection");
            click("RankTime");click("RankNew");click("RankCount");
            Check(w.Btn("RankCount").Content.ToString().Contains("↓"),"ranking metric");
            click("Pmonth");click("PPrev");
            Check(ranks.Items.Count==1 && w.Text("PDate").Text.Contains("8 月"),"historical projects");
            click("PNext");click("Pday");click("PReset");click("PCurrent");
            Check(ranks.Items.Count==2 && w.Text("PTitle").Text.Contains("demo"),"locate focused project");
            click("PToCalendar");
            var heat=w.El<UniformGrid>("Heatmap");
            Check(heat.Rows==6 && heat.Children.Count==42,"six-week calendar");
            Check(w.El<ListBox>("CDaily").Items.Count==2 && w.Text("CScope").Text.Contains("demo"),"selected scope");
            Check(detail.CalendarOptions(true).Count==2 && detail.CalendarOptions(false).Count==4,"jump months and projects");
            click("CClear");click("Crequests");click("CPeak");
            Check(w.Text("CAmount").Text=="5 次","peak by request count");
            click("Ctotal");click("CPeak");
            Check(w.Text("CAmount").Text=="800 Token","peak by tokens");
            var lastCell=heat.Children.OfType<Border>().Select(x=>x.Child as Button)
                .Single(x=>x!=null && ((DateTime)x.Tag).Day==30);
            lastCell.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(w.Text("CAmount").Text=="600 Token","click date updates amount");
            click("Cuncached");
            Check(w.Text("CAmount").Text=="360 Token","uncached total in day card");
            click("Coutput");
            Check(w.Text("CAmount").Text=="60 Token","output total in day card");
            click("COpen");
            Check(w.El<Grid>("Projects").Visibility==Visibility.Visible && w.Btn("Pday").Foreground==Ui.Color("Mint")
                && w.Text("PDate").Text.Contains("30"),"open project day");
            click("PReview");
            Check(w.El<Grid>("Review").Visibility==Visibility.Visible,"project to review");
            click("CalendarTab");detail.OpenMonth(new DateTime(2024,2,1));click("Ctotal");
            Check(w.Text("CAmount").Text=="400 Token" && w.Text("CSelected").Text.Contains("29"),"month picker to leap day");
            click("CNext");
            Check(!w.Btn("COpen").IsEnabled && w.Text("CEmpty").Visibility==Visibility.Visible,"blank month");
            click("CToday");
            Check(!w.Btn("CNext").IsEnabled,"block future month");
            w.Height=480;click("CalendarTab");
            Ui.SaveImage(w,"build/short-calendar.png");
            Check(w.El<ListBox>("CDaily").ActualHeight>=42,"short daily list still scrollable");
            click("ProjectsTab");
            Ui.SaveImage(w,"build/short-projects.png");
            Check(list.ActualHeight>=42,"short project list still scrollable");
            var right=w.Btn("AlertsTab").TranslatePoint(new Point(w.Btn("AlertsTab").ActualWidth,0),w.El<Grid>("Header"));
            var refresh=w.Btn("Refresh").TranslatePoint(new Point(0,0),w.El<Grid>("Header"));
            Check(right.X<=refresh.X,"tabs must not overlap refresh");
            w.Height=636;
            click("AlertsTab");
            Check(w.Btn("ReviewNotice").Content.ToString()=="查看预测" && w.Btn("OpenThread").Visibility==Visibility.Collapsed,
                "budget notification does not target a thread");
            click("ReviewNotice");
            Check(w.El<Grid>("Forecast").Visibility==Visibility.Visible && notices.Unread==0,"notice opens forecast");
            click("CalendarTab");
            detail.Set(new Snapshot(),now,null,false);
            Check(!w.Btn("CPeak").IsEnabled && !w.Btn("CMonthPick").IsEnabled,"empty heatmap");
            click("ProjectsTab");
            Check(ranks.Items.Count==0 && w.El<Grid>("ProjectSide").Visibility==Visibility.Hidden,"empty project list");
        }
        static void LiveTrends() {
            var app=new Application();
            app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
            var data=new UsageIndex(Locations.Home,Path.GetFullPath(@"build\p3cache")).Scan();
            string id=Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
            var current=data.Threads[id];
            ReplayCurrentBudget(data);
            var grouping=new Projects(data);
            string project=grouping.ThreadKeys[id];
            long now=Clock.Now;
            var day=Clock.Local(now).Date;
            int n=0;
            foreach (var group in grouping.All) {
                string label=group.Id==project?"当前项目":"项目 "+(++n).ToString("00");
                foreach(var thread in group.Threads) {
                    thread.Project=label;
                    thread.Name=thread.Id==id?"Codex Pulse  ·  本次会话":thread.Id==thread.Root?"本地主会话":"子会话";
                }
            }
            var preview=new Widget(true);
            preview.SetPreview(data,null,now);
            Ui.SaveImage(preview.Win,"build/actual-dashboard.png");
            var detail=new Inspector(()=>{});
            var win=detail.Win;
            detail.Set(data,now,null,false,30,null,id);
            Action<string> click=name=>win.Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            click("ProjectsTab");click("PCurrent");
            var ranks=win.El<ListBox>("ProjectRows");
            var items=win.El<ListBox>("ProjectSessions");
            var selected=(ProjectEntry)ranks.SelectedItem;
            Check(selected.Row.Id==project,"current project lookup");
            Check(ranks.Items.Cast<ProjectEntry>().Sum(x=>x.Row.Count.Total)==data.Between(Clock.Monday(day),day.AddDays(1)).Total,"real weekly project ranking");
            var session=selected.Row.Sessions.Single(x=>x.Id==id);
            Check(session.Count.Total-session.Children.Total==current.Between(Clock.Monday(day),day.AddDays(1)).Total,"current session exclusive subtotal");
            Check(items.Items.Cast<Contribution>().Sum(x=>x.Value)==selected.Row.Count.Total,"real contributions");
            Ui.SaveImage(win,"build/actual-projects.png");
            click("PSplit");
            Check(items.Items.Cast<Contribution>().Sum(x=>x.Value)==selected.Row.Count.Total,"split contribution sum");
            click("PToCalendar");
            Check(win.Text("CScope").Text=="当前项目","project calendar scope");
            Check(win.El<ListBox>("CDaily").Items.Cast<Contribution>().Sum(x=>x.Value)==
                grouping.Filter(project).Single().Threads.Sum(t=>t.Between(day,day.AddDays(1)).Total),"project daily contributions");
            Ui.SaveImage(win,"build/actual-project-calendar.png");
            click("CClear");click("CToday");
            Check(win.El<ListBox>("CDaily").Items.Cast<Contribution>().Sum(x=>x.Value)==data.Days[day].Total,"all project calendar");
            Ui.SaveImage(win,"build/actual-calendar.png");
            click("Cuncached");click("CPeak");
            Ui.SaveImage(win,"build/actual-uncached.png");
            click("ForecastTab");
            Check(win.El<StackPanel>("ForecastWindows").Children.Count==data.LocalQuota.Windows.Count,"real forecast cards");
            Ui.SaveImage(win,"build/actual-scenarios.png");
            Console.WriteLine("Live WPF at "+Clock.Local(now).ToString("s")+" | "+checks+" checks. Total projects "+grouping.All.Count+
                ", week "+ranks.Items.Count+", current project week "+selected.Row.Count.Total+
                ", root "+session.Count.Total+", of which children "+session.Children.Total+", today full "+data.Days[day].Total+
                ", active "+selected.Row.ActiveMs+" ms, today project "+grouping.Filter(project).Single().Threads.Sum(t=>t.Between(day,day.AddDays(1)).Total));
        }
        static void ReplayCurrentBudget(Snapshot data) {
            var q=data.LocalQuota;
            if (q==null) return;
            foreach (var w in q.Windows) {
                var report=ScenarioReport.Compute(q,w,data.Quotas,q.Time);
                if (!report.Budget.HasValue || report.Revised) continue;
                var series=ScenarioReport.History(q,w,data.Quotas).Where(p=>p.At>=report.BudgetStart).ToList();
                if (series.Count<2) continue;
                var hub=new NoticeHub((report.BudgetStart-1)*1000);
                double? previous=null;
                long? crossing=null;
                foreach (var point in series) {
                    if (previous==point.Used) continue;
                    previous=point.Used;
                    var frame=PercentSnapshot(point.At,w.Reset,point.Used,w.Minutes,q.Plan);
                    var output=ScenarioReport.Compute(frame,frame.Windows[0],data.Quotas,point.At);
                    if (output.Over && !crossing.HasValue) crossing=point.At;
                    hub.ObserveBudget(output,q.Plan,point.At*1000,false);
                }
                if (!crossing.HasValue || crossing==series[0].At) continue;
                Check(hub.Items.Count==1 && hub.Items.Single().AtMs==crossing.Value*1000,"actual budget crossing once");
                Console.WriteLine("Silent budget replay "+series.Count+" snapshots | first over "+Clock.Local(crossing.Value).ToString("s")+
                    " | warnings "+hub.Items.Count);
            }
        }
    }
}
