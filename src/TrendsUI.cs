using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Pulse {
    internal sealed class ProjectEntry : INotifyPropertyChanged {
        public ProjectRow Row;
        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh(ProjectRow row) {
            Row=row;
            if (PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs(""));
        }
        public string Title { get {return Row.Label;} }
        public string Amount { get {return Ui.Short(Row.Count.Total);} }
        public string NewInput { get {return Ui.Short(Row.Uncached);} }
        public string Sessions { get {return Row.Sessions.Count.ToString();} }
        public string Time { get {return Inspector.ElapsedLabel(Row.ActiveMs);} }
        public double Bar { get {return Row.Share==0?0:Math.Max(1,94*Row.Share/100);} }
        public string Share { get {return Row.Share>0 && Row.Share<0.1?"<0.1%":Row.Share.ToString("0.#",Ui.En)+"%";} }
        public string Tip { get {return Title+"\n"+Ui.Tip(Row.Count)+"\n非缓存输入  "+Ui.Full(Row.Uncached)+
            "  ·  命中率  "+Ui.Rate(Row.Count)+"\n活跃  "+Inspector.Duration(Row.ActiveMs)+"  ·  "+Sessions+
            " 个主会话  ·  占总 Token "+Share+"\n项目 ID  "+Row.Id;} }
    }
    internal sealed class Contribution : INotifyPropertyChanged {
        public string Id;
        public long Value;
        public string Title {get;set;}
        public string Hint {get;set;}
        public string Detail {get;set;}
        public string Amount {get{return Ui.Short(Value);}}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh(Contribution other) {
            if (Value==other.Value && Title==other.Title && Detail==other.Detail && Hint==other.Hint) return;
            Value=other.Value;Title=other.Title;Detail=other.Detail;Hint=other.Hint;
            if (PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs(""));
        }
    }

    internal sealed partial class Inspector {
        string projectPeriod="week",projectId,rankBy="Total",trendsKey;
        string calendarMetric="total",calendarId;
        DateTime? projectAnchor,calendarAnchor;
        Snapshot trendData;
        Projects allProjects;
        ListBox projectRows,projectSessions,dayRows,projectPicker;
        bool drawingTrends,splitProjects,choosingMonth;
        CalendarReport calendar;
        DateTime trendToday {get{return Clock.Local(now).Date;}}
        DateTime projectDay {get{return projectAnchor??trendToday;}}
        DateTime calendarDay {get{return calendarAnchor??trendToday;}}
        static readonly string[] heatColors={"#1C2632","#1D3A40","#205451","#27786B","#49B89A","#7FE6BD"};
        static readonly string[] periods={"day","week","month","all"};
        static readonly string[] metrics={"total","uncached","output","requests"};
        static readonly string[] rankFields={"Total","New","Time","Count"};
        static readonly string[] rankLabels={"Token","非缓存输入","活跃时长","会话"};
        static readonly string[] metricLabels={"总 Token","非缓存输入","输出","请求数"};
        string metricLabel {get{return metricLabels[Array.IndexOf(metrics,calendarMetric)];}}
        internal static string ElapsedLabel(long ms) {
            return ms>=3600000?(ms/3600000d).ToString("0.##",Ui.En)+" 时":
                ms>=60000?(ms/60000d).ToString("0.#",Ui.En)+" 分":ms>0 && ms<1000?"<1 秒":(ms/1000)+" 秒";
        }
        static string Tail(string id) {return id==null?"":id.Substring(Math.Max(0,id.Length-8));}
        static void DoubleClick(ListBox list,Action action) {
            list.MouseDoubleClick+=(s,e)=>{
                if (ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem) action();
            };
            list.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){action();e.Handled=true;}};
        }
        string CurrentProject() {
            var focus=FocusInfo.Resolve(data,now,routeId,lockedId).Thread;
            string key;
            return focus!=null && allProjects.ThreadKeys.TryGetValue(focus.Id,out key)?key:null;
        }
        void PrepareTrends() {
            projectRows=Win.El<ListBox>("ProjectRows");
            projectSessions=Win.El<ListBox>("ProjectSessions");
            dayRows=Win.El<ListBox>("CDaily");
            projectPicker=Win.El<ListBox>("COptions");
            Win.Btn("ProjectsTab").Click+=(s,e)=>ShowInsights("Projects",null);
            Win.Btn("CalendarTab").Click+=(s,e)=>ShowInsights("Calendar",null);
            foreach(string p in periods) Win.Btn("P"+p).Click+=(s,e)=>{projectPeriod=p;RenderTrends();};
            foreach(string r in rankFields) Win.Btn("Rank"+r).Click+=(s,e)=>{rankBy=r;RenderTrends();};
            Win.Btn("PPrev").Click+=(s,e)=>MovePeriod(-1);
            Win.Btn("PNext").Click+=(s,e)=>MovePeriod(1);
            Win.Btn("PReset").Click+=(s,e)=>{projectAnchor=null;RenderTrends();};
            Win.Btn("PCurrent").Click+=(s,e)=>{
                projectId=CurrentProject();
                if (!projectRows.Items.Cast<ProjectEntry>().Any(x=>x.Row.Id==projectId)) {
                    projectAnchor=null;projectPeriod="all";
                }
                trendsKey=null;RenderTrends();
                if (projectRows.SelectedItem!=null) projectRows.ScrollIntoView(projectRows.SelectedItem);
            };
            Win.Btn("PSplit").Click+=(s,e)=>{splitProjects=!splitProjects;DrawProjectSide();};
            Win.Btn("PReview").Click+=(s,e)=>ReviewProject();
            Win.Btn("PToCalendar").Click+=(s,e)=>OpenProjectCalendar(null);
            projectRows.SelectionChanged+=(s,e)=>{if(!drawingTrends) DrawProjectSide();};
            projectSessions.SelectionChanged+=(s,e)=>{if(!drawingTrends) SessionSummary();};
            DoubleClick(projectSessions,ReviewProject);
            DoubleClick(projectRows,()=>OpenProjectCalendar(null));
            Win.Btn("CPrev").Click+=(s,e)=>MoveMonth(-1);
            Win.Btn("CNext").Click+=(s,e)=>MoveMonth(1);
            Win.Btn("CToday").Click+=(s,e)=>{calendarAnchor=null;RenderTrends();};
            Win.Btn("CPeak").Click+=(s,e)=>{
                if (calendar!=null && calendar.PeakDate!=null) PickDay(DateTime.ParseExact(calendar.PeakDate,"yyyy-MM-dd",Ui.En));
            };
            Win.Btn("CClear").Click+=(s,e)=>{calendarId=null;RenderTrends();};
            Win.Btn("COpen").Click+=(s,e)=>OpenDay();
            DoubleClick(dayRows,OpenDay);
            Win.Btn("CFilter").Click+=(s,e)=>ShowCalendarPicker(false);
            Win.Btn("CMonthPick").Click+=(s,e)=>ShowCalendarPicker(true);
            projectPicker.PreviewMouseLeftButtonUp+=(s,e)=>{
                if (ItemsControl.ContainerFromElement(projectPicker,e.OriginalSource as DependencyObject) is ListBoxItem)
                    ApplyCalendarFilter();
            };
            projectPicker.KeyDown+=(s,e)=>{
                if (e.Key==Key.Enter) {ApplyCalendarFilter();e.Handled=true;}
                else if(e.Key==Key.Escape) {Win.El<Popup>("CMenu").IsOpen=false;e.Handled=true;}
            };
            foreach (string metric in metrics) Win.Btn("C"+metric).Click+=(s,e)=>{calendarMetric=metric;RenderTrends();};
            var legend=Win.El<StackPanel>("CLegend");
            legend.Children.Add(Ui.Label("低  ",11,"Muted"));
            for (int i=1;i<heatColors.Length;++i)
                legend.Children.Add(new Border{Width=15,Height=12,Background=Ui.Hex(heatColors[i]),CornerRadius=new CornerRadius(3),Margin=new Thickness(2,0,2,0)});
            legend.Children.Add(Ui.Label("  高     ·     按当月峰值分级",11,"Muted"));
            legend.ToolTip="按选定指标与本月最高值的比例，依次为 ≤5%、≤20%、≤45%、≤75% 和 >75%。灰色为无记录或零用量。";
        }
        void MovePeriod(int sign) {
            var from=LocalRange.Begin(projectDay,projectPeriod);
            var next=projectPeriod=="month"?from.AddMonths(sign):from.AddDays(sign*(projectPeriod=="week"?7:1));
            if(next<=trendToday && next.Year>=1970) {projectAnchor=next;RenderTrends();}
        }
        void ReviewProject() {
            var selected=projectSessions.SelectedItem as Contribution;
            if (selected!=null) ReviewPeriod(selected.Id,projectDay,projectPeriod);
        }
        void ReviewPeriod(string id,DateTime day,string period) {
            ThreadStats target;
            if (!data.Threads.TryGetValue(id,out target)) return;
            var from=LocalRange.Begin(day,period);
            long start=LocalRange.Epoch(from),end=LocalRange.Epoch(LocalRange.End(from,period));
            var match=target.Traces.Select(t=>t.Reading).FirstOrDefault(t=>t.StartedMs<end &&
                (t.Running?(t.Stale(now)?t.UpdatedMs:now*1000):t.EndedMs)>start);
            ShowReview(id,"Time",match==null?null:match.TurnId);
        }
        void OpenProjectCalendar(DateTime? when) {
            var selected=projectRows.SelectedItem as ProjectEntry;
            if(selected==null) return;
            calendarId=selected.Row.Id;
            calendarAnchor=when??ProjectEnd();
            ShowInsights("Calendar",null);
        }
        DateTime ProjectEnd() {
            if (projectPeriod=="all") return trendToday;
            var end=LocalRange.End(LocalRange.Begin(projectDay,projectPeriod),projectPeriod);
            return end>trendToday?trendToday:end.AddDays(-1);
        }
        internal List<Contribution> CalendarOptions(bool months) {
            if(months) return calendar.Days.GroupBy(x=>x.Date.Substring(0,7)).Reverse()
                .Select(g=>new Contribution{Id=g.Key,Title=g.Key.Replace('-','/')+"     ·     "+g.Count()+
                    " 天     ·     "+Ui.Short(g.Sum(x=>x.Value))+(calendarMetric=="requests"?" 次":" Token")}).ToList();
            var options=new List<Contribution>{new Contribution {Title="全部项目"}};
            options.AddRange(allProjects.All.Select(g=>new Contribution{Title=g.Label,Id=g.Id}));
            return options;
        }
        void ShowCalendarPicker(bool months) {
            if(calendar==null || allProjects==null) return;
            var popup=Win.El<Popup>("CMenu");
            choosingMonth=months;
            var options=CalendarOptions(months);
            popup.PlacementTarget=Win.Btn(months?"CMonthPick":"CFilter");
            projectPicker.ItemsSource=options;
            projectPicker.SelectedItem=options.FirstOrDefault(g=>g.Id==(months?calendar.Month:calendarId));
            popup.IsOpen=true;
            projectPicker.Focus();
            if(projectPicker.SelectedItem!=null) projectPicker.ScrollIntoView(projectPicker.SelectedItem);
        }
        void ApplyCalendarFilter() {
            var item=projectPicker.SelectedItem as Contribution;
            Win.El<Popup>("CMenu").IsOpen=false;
            if (item==null) return;
            if (choosingMonth) OpenMonth(DateTime.ParseExact(item.Id+"-01","yyyy-MM-dd",Ui.En));
            else {calendarId=item.Id;RenderTrends();}
        }
        void MoveMonth(int change) {
            OpenMonth(LocalRange.Month(calendarDay).AddMonths(change));
        }
        internal void OpenMonth(DateTime d) {
            if (d>trendToday || d.Year<1970) return;
            var days=calendar.Days.Where(x=>x.Date.StartsWith(d.ToString("yyyy-MM-",Ui.En),StringComparison.Ordinal));
            PickDay(d==LocalRange.Month(trendToday)?trendToday:days.Any()?DateTime.ParseExact(days.Last().Date,"yyyy-MM-dd",Ui.En):d);
        }
        void PickDay(DateTime day) {
            if (day>trendToday) return;
            calendarAnchor=day;
            RenderTrends();
        }
        void OpenDay() {
            var selected=dayRows.SelectedItem as Contribution;
            if (calendarId!=null && selected!=null && data.Threads.ContainsKey(selected.Id)) {
                ReviewPeriod(selected.Id,calendarDay,"day"); return;
            }
            projectId=calendarId??(selected==null?null:selected.Id);
            projectPeriod="day"; projectAnchor=calendarDay;
            ShowInsights("Projects",null);
            if (projectRows.SelectedItem!=null) projectRows.ScrollIntoView(projectRows.SelectedItem);
        }
        void RenderTrends() {
            if(data==null || (insightTab!="Calendar" && insightTab!="Projects")) return;
            string key=insightTab+"/"+trendToday.Ticks+"/"+projectDay.Ticks+"/"+projectPeriod+"/"+rankBy+
                "/"+calendarId+"/"+calendarDay.Ticks+"/"+calendarMetric;
            if (insightTab=="Projects") key+="/"+lockedId+"/"+routeId+"/"+(now/10);
            if (data==trendData && key==trendsKey) return;
            if (data!=trendData) {allProjects=new Projects(data);trendData=data;}
            trendsKey=key;
            if (insightTab=="Projects") DrawProjects();
            else DrawCalendar();
        }
        string WarningText() {
            return data.Scanning?"索引中，当前为部分数据  ·  ":data.BadLines+data.Unreadable>0?"部分记录不可读  ·  ":"";
        }
        void DrawProjects() {
            var heights=Win.Height<550?new[]{27,21,21,0,21,28,0,26}:new[]{29,24,24,48,25,32,0,30};
            var layout=Win.El<Grid>("ProjectSide");
            for (int i=0;i<heights.Length;i++) if (i!=6) layout.RowDefinitions[i].Height=new GridLength(heights[i]);
            Win.El<UniformGrid>("ProjectChart").Visibility=Win.Height<550?Visibility.Collapsed:Visibility.Visible;
            var from=LocalRange.Begin(projectDay,projectPeriod);
            var end=LocalRange.End(from,projectPeriod);
            var result=ProjectReport.Build(allProjects,from,end,now*1000);
            foreach (var period in periods) Ui.Active(Win.Btn("P"+period),period==projectPeriod);
            Win.El<StackPanel>("ProjectPaging").Visibility=projectPeriod=="all"?Visibility.Hidden:Visibility.Visible;
            Win.Btn("PPrev").IsEnabled=from.Year>1970 || from.Month>1;
            Win.Btn("PNext").IsEnabled=end<=trendToday;
            Win.Text("PDate").Text=projectPeriod=="week"?from.ToString("MM/dd",Ui.En)+" — "+end.AddDays(-1).ToString("MM/dd",Ui.En):
                from.ToString(projectPeriod=="month"?"yyyy 年 M 月":"yyyy / MM / dd",Ui.En);
            Win.Text("PDate").ToolTip=result.From+" 至 "+result.Through;
            Win.Btn("PCurrent").IsEnabled=CurrentProject()!=null;
            var kpis=Win.El<UniformGrid>("ProjectKpis"); kpis.Children.Clear();
            kpis.Children.Add(Metric("总 Token",Ui.Short(result.Count.Total),"Mint",Ui.Tip(result.Count)));
            kpis.Children.Add(Metric("非缓存输入",Ui.Short(result.Uncached),"Blue",Ui.Full(result.Uncached)+" Token"));
            kpis.Children.Add(Metric("活跃时长",ElapsedLabel(result.ActiveMs),"Ink","任务起止时间的并集，含工具及确认等待。\n全机并行时间只计一次，共 "+Ui.Full(result.ActiveMs)+" 毫秒"));
            kpis.Children.Add(Metric("主会话",result.Sessions.ToString(),"Ink","有消耗或活跃时间的主会话数，子会话归入主会话。"));
            kpis.Children.Add(Metric("项目",result.Rows.Count.ToString(),"Violet","按主会话启动时的工作目录归类，同名目录用项目 ID 前 6 位区分。"));
            for(int i=0;i<rankFields.Length;i++) {
                var b=Win.Btn("Rank"+rankFields[i]);
                b.Content=rankLabels[i]+(rankBy==rankFields[i]?" ↓":"");
                b.Foreground=Ui.Color(rankBy==rankFields[i]?"Mint":"Quiet");
            }
            var rows=result.Rows.OrderByDescending(r=>rankBy=="New"?r.Uncached:rankBy=="Time"?r.ActiveMs:
                rankBy=="Count"?r.Sessions.Count:r.Count.Total).Select(r=>new ProjectEntry{Row=r}).ToList();
            drawingTrends=true;
            var existing=projectRows.ItemsSource as List<ProjectEntry>;
            if (existing!=null && existing.Select(e=>e.Row.Id).SequenceEqual(rows.Select(e=>e.Row.Id))) {
                for(int i=0;i<rows.Count;i++) existing[i].Refresh(rows[i].Row);
                rows=existing;
            } else projectRows.ItemsSource=rows;
            projectRows.SelectedItem=rows.FirstOrDefault(r=>r.Row.Id==projectId)??rows.FirstOrDefault();
            drawingTrends=false;
            Win.Text("ProjectEmpty").Text=rows.Count!=0?"":data.Scanning?"正在索引项目…":"该时段没有本机记录";
            Win.Text("ProjectFoot").Text=WarningText()+"按主会话工作目录归类  ·  占比按总 Token 计算  ·  活跃时长合并并行任务  ·  选择项目查看贡献，双击打开日历";
            DrawProjectSide();
        }
        static Contribution SessionEntry(string id,string title,Usage usage,long active,string desc,string metric="total") {
            return new Contribution{Id=id,Title=String.IsNullOrWhiteSpace(title)?Tail(id):title,Value=CalendarReport.Amount(usage,metric),
                Detail=desc+"  ·  "+ElapsedLabel(active)+"  ·  "+Tail(id),
                Hint=title+"\n"+id+"\n"+Ui.Tip(usage)+"\n非缓存输入 "+Ui.Full(Math.Max(0,usage.Input-usage.Cached))+
                   "  ·  活跃 "+Duration(active)+"\n双击打开会话复盘"};
        }
        static void SetContributions(ListBox list,List<Contribution> items) {
            var before=list.SelectedItem as Contribution;
            var existing=list.ItemsSource as List<Contribution>;
            if (existing!=null && existing.Select(e=>e.Id).SequenceEqual(items.Select(e=>e.Id))) {
                for(int i=0;i<items.Count;i++) existing[i].Refresh(items[i]);
                return;
            }
            list.ItemsSource=items;
            list.SelectedItem=(before==null?null:items.FirstOrDefault(x=>x.Id==before.Id))??items.FirstOrDefault();
        }
        void DrawProjectSide() {
            var selected=projectRows.SelectedItem as ProjectEntry;
            Win.El<Grid>("ProjectSide").Visibility=selected==null?Visibility.Hidden:Visibility.Visible;
            if (selected==null) return;
            var row=selected.Row;
            projectId=row.Id;
            Win.Text("PTitle").Text=row.Label;Win.Text("PTitle").ToolTip=selected.Tip;
            Win.Text("PMeta").Text=Ui.Full(row.Count.Total)+" Token  ·  命中 "+Ui.Rate(row.Count);
            Win.Text("PMeta").ToolTip=Ui.Tip(row.Count);
            var last=ProjectEnd();
            var series=CalendarReport.Build(allProjects,last,trendToday,projectId,"total").Days.ToDictionary(d=>d.Date);
            var days=Enumerable.Range(-13,14).Select(i=>last.AddDays(i)).ToArray();
            var values=days.Select(d=>series.ContainsKey(LocalRange.Date(d))?series[LocalRange.Date(d)].Value:0).ToArray();
            long peak=Math.Max(1,values.Max()),before=values.Take(7).Sum(),after=values.Skip(7).Sum();
            string trend=before==0?(after>0?"前 7 天无用量":"暂无变化"):
                "较前 7 天 "+((after-before)*100.0/before).ToString("+0.#;-0.#;0",Ui.En)+"%";
            Win.Text("PTrend").Text=days.First().ToString("MM/dd",Ui.En)+" — "+last.ToString("MM/dd",Ui.En)+"    后 7 天 "+Ui.Short(after)+"  ·  "+trend;
            Win.Text("PTrend").ToolTip="截至所选时段末日的 14 天总 Token\n前 7 天  "+Ui.Full(before)+"\n后 7 天  "+Ui.Full(after)+"\n单击柱形查看当天项目日历";
            var chart=Win.El<UniformGrid>("ProjectChart");
            chart.Children.Clear();
            for (int i=0;i<days.Length;i++) {
                DateTime day=days[i];
                var bar=new Border {Height=values[i]==0?2:Math.Max(3,40.0*values[i]/peak),VerticalAlignment=VerticalAlignment.Bottom,
                    CornerRadius=new CornerRadius(3),Background=Ui.Color(values[i]==0?"Stroke":i<7?"Blue":"Mint")};
                var cell=new Grid {Margin=new Thickness(2,0,2,0),Background=Brushes.Transparent,Cursor=Cursors.Hand,
                    ToolTip=LocalRange.Date(day)+"\n"+(series.ContainsKey(LocalRange.Date(day))?Ui.Tip(series[LocalRange.Date(day)].Count):"无用量记录")};
                cell.Children.Add(bar);
                cell.MouseLeftButtonUp+=(s,e)=>OpenProjectCalendar(day);
                chart.Children.Add(cell);
            }
            int children=row.Sessions.Sum(r=>r.ChildCount);
            Win.Text("PChildren").Text="子会话 "+children+"  ·  "+Ui.Short(row.Children.Total)+" Token  ·  占 "+InsightText.Percent(row.ChildPercent);
            Win.Text("PChildren").ToolTip="有用量的子会话（含自动审查）\n"+Ui.Tip(row.Children);
            var contributions=new List<Contribution>();
            foreach (var s in row.Sessions) {
                if (!splitProjects) {
                    contributions.Add(SessionEntry(s.Id,s.Name,s.Count,s.ActiveMs,s.ChildCount>0?"子会话 "+Ui.Short(s.Children.Total):"主会话"));
                } else foreach (var t in s.Threads) {
                    string kind=t.Id==s.Id?"主会话":t.Model=="codex-auto-review"?"自动审查":"子会话";
                    var entry=SessionEntry(t.Id,t.Name,t.Count,t.ActiveMs,kind);
                    if (t.Id!=s.Id) entry.Hint+="\n所属主会话  "+s.Id;
                    contributions.Add(entry);
                }
            }
            Ui.Active(Win.Btn("PSplit"),splitProjects);
            Win.Btn("PSplit").Content=splitProjects?"✓ 已拆分":"拆分子会话";
            Win.Text("PSessionCount").Text=(splitProjects?"线程贡献":"会话贡献")+"  ·  "+contributions.Count;
            drawingTrends=true;
            SetContributions(projectSessions,contributions.OrderByDescending(x=>x.Value).ToList());
            drawingTrends=false;
            SessionSummary();
        }
        void SessionSummary() {
            var row=projectSessions.SelectedItem as Contribution;
            Win.Btn("PReview").IsEnabled=row!=null && data.Threads.ContainsKey(row.Id);
            Win.Text("PSummary").Text=row==null?"":Ui.Full(row.Value)+" Token";
        }
        void DrawCalendar() {
            var heights=Win.Height<550?new[]{25,32,20,20,25,0,27}:new[]{26,38,24,24,34,0,32};
            var layout=Win.El<Grid>("CalendarSide");
            for (int i=0;i<heights.Length;i++) if(i!=5) layout.RowDefinitions[i].Height=new GridLength(heights[i]);
            var chosen=calendarDay;
            var first=LocalRange.Month(chosen);
            var group=calendarId==null?null:allProjects.Filter(calendarId).FirstOrDefault();
            if(group==null && !data.Scanning) calendarId=null;
            Win.Text("CScope").Text=group==null?"全部项目":group.Label;
            Win.Btn("CFilter").ToolTip=group==null?"筛选项目":group.Label+"  ·  "+group.Id;
            Win.Text("CMonth").Text=first.ToString("yyyy 年 M 月",Ui.En);
            Win.Btn("CNext").IsEnabled=first.AddMonths(1)<=trendToday;
            Win.Btn("CPrev").IsEnabled=first.Year>1970 || first.Month>1;
            Ui.Active(Win.Btn("CToday"),chosen==trendToday);
            foreach(var name in metrics) Ui.Active(Win.Btn("C"+name),calendarMetric==name);
            calendar=CalendarReport.Build(allProjects,chosen,trendToday,calendarId,calendarMetric);
            Win.Btn("CMonthPick").IsEnabled=calendar.Days.Count>0;
            Win.Btn("CPeak").IsEnabled=calendar.PeakDate!=null;
            var kpis=Win.El<UniformGrid>("CalendarKpis"); kpis.Children.Clear();
            kpis.Children.Add(Metric("当月"+metricLabel,Ui.Short(calendar.MetricTotal),"Mint",Ui.Full(calendar.MetricTotal)+"\n"+Ui.Tip(calendar.MonthUsage)));
            kpis.Children.Add(Metric("活跃天数",calendar.ActiveDays+" 天","Ink","有请求记录的本机日期数，包含归档会话。"));
            kpis.Children.Add(Metric("活跃日均",calendar.ActiveDays==0?"—":Ui.Short((long)Math.Round((double)calendar.MetricTotal/calendar.ActiveDays)),"Blue","当月"+metricLabel+" ÷ 有记录的天数"));
            kpis.Children.Add(Metric("峰值日",calendar.PeakDate==null?"—":calendar.PeakDate.Substring(5).Replace('-','/'),"Ink","所选指标并列最高时取最早一天。"));
            kpis.Children.Add(Metric("单日最高",calendar.Peak==0?"—":Ui.Short(calendar.Peak),"Violet",Ui.Full(calendar.Peak)));
            var grid=Win.El<UniformGrid>("Heatmap");
            var values=calendar.Days.ToDictionary(d=>d.Date);
            var monday=Clock.Monday(first);
            int size=DateTime.DaysInMonth(first.Year,first.Month);
            int offset=(first-monday).Days;
            grid.Rows=(offset+size+6)/7;
            grid.Children.Clear();
            for(int i=0;i<grid.Rows*7;i++) {
                DateTime d=monday.AddDays(i);
                if (i<offset || i>=offset+size) {grid.Children.Add(new Border());continue;}
                DayUsage day;
                values.TryGetValue(LocalRange.Date(d),out day);
                bool future=d>trendToday,selected=d==chosen;
                int level=day==null?0:day.Level;
                string tip=LocalRange.Date(d)+"\n"+(future?"尚未到达":day==null?"当日无本机用量记录":metricLabel+"  "+
                    Ui.Full(day.Value)+"\n"+Ui.Tip(day.Count)+"\n非缓存输入  "+Ui.Full(day.Count.Input-day.Count.Cached)+"   ·   "+Ui.Full(day.Count.Requests)+" 次请求");
                var cell=new Button {Padding=new Thickness(0),Margin=new Thickness(2),IsEnabled=!future,
                    Background=Ui.Hex(future?"#171E29":heatColors[level]),Tag=d,ToolTip=tip};
                System.Windows.Automation.AutomationProperties.SetName(cell,tip);
                string color=level>=4?"#09281E":level==0?"#ABBBCE":"#EEFFF7";
                var content=new StackPanel();
                var number=Ui.Label(d==trendToday?"今天":d.Day.ToString(),12,"Ink");
                number.Foreground=Ui.Hex(color);number.HorizontalAlignment=HorizontalAlignment.Center;
                if (selected || d==trendToday) number.FontWeight=FontWeights.Bold;
                content.Children.Add(number);
                if ((Win.Height>=563 || grid.Rows<=5 && Win.Height>=529) && !future) {
                    var amount=Ui.Label(day==null?"—":Ui.Short(day.Value),11,"Ink");
                    amount.HorizontalAlignment=HorizontalAlignment.Center;
                    amount.Foreground=Ui.Hex(color);content.Children.Add(amount);
                }
                cell.Content=content;
                cell.Click+=(s,e)=>PickDay(d);
                cell.MouseEnter+=(s,e)=>{foreach(TextBlock line in content.Children) line.Foreground=Ui.Color("Ink");};
                cell.MouseLeave+=(s,e)=>{foreach(TextBlock line in content.Children) line.Foreground=Ui.Hex(color);};
                var outer=new Border {Margin=new Thickness(0),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1.5),
                    BorderBrush=selected?Ui.Color("Mint"):Brushes.Transparent,Child=cell};
                grid.Children.Add(outer);
            }
            DayUsage current;
            values.TryGetValue(LocalRange.Date(chosen),out current);
            var u=current==null?new Usage():current.Count;
            var result=ProjectReport.Build(allProjects,chosen,chosen.AddDays(1),now*1000,calendarId);
            Win.Text("CSelected").Text=chosen.ToString("MM 月 dd 日",Ui.En)+"   ·   周"+"日一二三四五六"[(int)chosen.DayOfWeek];
            Win.Text("CAmount").Text=current==null?"无用量记录":Ui.Full(current.Value)+(calendarMetric=="requests"?" 次":" Token");
            Win.Text("CAmount").ToolTip=Ui.Tip(u);
            Win.Text("CDetail").Text="非缓存输入 "+Ui.Short(u.Input-u.Cached)+"   ·   输出 "+Ui.Short(u.Output);
            Win.Text("CDetail2").Text=Ui.Full(u.Requests)+" 次请求  ·  缓存命中 "+Ui.Rate(u);
            Win.Text("CDetail").ToolTip=Win.Text("CDetail2").ToolTip=Ui.Tip(u);
            var rows=new List<Contribution>();
            foreach(var r in result.Rows) {
                if (r.Count.Requests==0) continue;
                if (calendarId==null) {
                    rows.Add(new Contribution{Id=r.Id,Title=r.Label,Value=CalendarReport.Amount(r.Count,calendarMetric),
                        Detail=r.Sessions.Count+" 个主会话  ·  非缓存输入 "+Ui.Short(r.Uncached),
                        Hint=new ProjectEntry{Row=r}.Tip+"\n双击查看当天的项目详情"});
                } else foreach (var session in r.Sessions.Where(x=>x.Count.Requests>0))
                    rows.Add(SessionEntry(session.Id,session.Name,session.Count,session.ActiveMs,
                        session.ChildCount>0?"含子会话 "+session.ChildCount:"主会话",calendarMetric));
            }
            Win.Text("CRanking").Text=(calendarId==null?"项目":"会话")+"贡献   ·   "+metricLabel;
            Win.Text("CEmpty").Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
            Win.Btn("CClear").Visibility=calendarId!=null?Visibility.Visible:Visibility.Collapsed;
            Win.Btn("COpen").Content=calendarId==null?"查看当日项目  ›":"任务复盘  ›";
            Win.Btn("COpen").IsEnabled=rows.Count>0;
            SetContributions(dayRows,rows.OrderByDescending(x=>x.Value).ToList());
            Win.Text("CalendarFoot").Text=WarningText()+"本机时间  ·  含归档与子会话  ·  点年月跳到有记录的月份，点日期查看当天贡献，悬停查看精确值";
        }
    }
}
