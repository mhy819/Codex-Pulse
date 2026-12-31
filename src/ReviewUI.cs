using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Pulse {
    internal sealed class TurnItem {
        public TurnTrace Trace;
        public int Index;
        public string Heading {get{return "#"+Index+"    "+Clock.Local(Trace.Reading.StartedMs/1000).ToString("MM/dd  HH:mm:ss",Ui.En);}}
        public string Detail {get{
            var r=Trace.Reading;
            return (r.Running?"进行中":(r.FailureKind??r.Phase)+"   "+Inspector.Duration(r.EndedMs-r.StartedMs))+"  ·  "+(Trace.Effort??"—");
        }}
        public Brush Color {get{return LiveText.Tint(Trace.Reading.Phase);}}
        public string Hint {get{return Trace.Model+"  ·  "+Trace.Effort+"\n"+Trace.Reading.TurnId;}}
    }

    internal sealed partial class Inspector {
        const string Missing="—";
        static readonly string[] PhaseNames={"未归类","工具往返","模型生成","上下文压缩"};
        static readonly string[] PhaseColors={"Muted","Blue","Mint","Violet"};
        Snapshot reviewData;
        string reviewId,reviewPage="Time",chosenTurn;
        long chosenRecovery;
        ListBox turnList,phaseList,restoreList;
        bool settingList,timeline,zoom;
        TurnProfile profile;
        TurnTrace displayed;
        List<PhaseSpan> visibleSpans=new List<PhaseSpan>();
        PhaseSpan highlighted;
        List<ContextPoint> chartPoints;
        ContextAnalysis contextAnalysis;
        Analysis reviewHistory;
        static string Number(double? value) {return value.HasValue?Ui.Speed(value.Value):Missing;}
        internal static string Duration(double? ms) {
            if (!ms.HasValue) return Missing;
            double n=ms.Value;
            if (n<1000) return n.ToString("0.#",Ui.En)+" ms";
            if (n<60000) return (n/1000).ToString("0.###",Ui.En)+" s";
            var span=TimeSpan.FromMilliseconds(n);
            return n<3600000?((int)span.TotalMinutes)+"分"+span.Seconds+"秒":
                (int)span.TotalHours+"时"+span.Minutes+"分";
        }
        static string Timestamp(long ms) {
            return ms>0?DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("HH:mm:ss.fff",Ui.En):Missing;
        }
        void PrepareReview() {
            turnList=Win.El<ListBox>("TurnList");phaseList=Win.El<ListBox>("PhaseList");restoreList=Win.El<ListBox>("RestoreList");
            Win.Btn("ReviewTab").Click+=(s,e)=>ShowReview(null);
            Win.Btn("RowReview").Click+=(s,e)=>ShowReview(currentId);
            Win.Btn("LiveReview").Click+=(s,e)=>{
                var item=liveList.SelectedItem as LiveEntry;
                if (item!=null) ShowReview(item.Data.Id);
            };
            Win.Btn("RecoveryLink").Click+=(s,e)=>{
                var item=compList.SelectedItem as CompressionEntry;
                if (item!=null) ShowReview(item.Row.ThreadId,"Growth",null,item.Row.Event.AtMs);
            };
            Win.Btn("FollowReview").Click+=(s,e)=>ShowReview(null,reviewPage);
            foreach (var name in new[]{"Time","Growth","Model"})
                Win.Btn(name+"Page").Click+=(s,e)=>{reviewPage=name;reviewData=null;RenderReview();};
            turnList.SelectionChanged+=(s,e)=>{
                var item=turnList.SelectedItem as TurnItem;
                if (settingList || item==null) return;
                chosenTurn=item.Trace.Reading.TurnId;
                DrawProfile(item.Trace,true);
            };
            Win.Btn("TopTools").Click+=(s,e)=>{timeline=false;DrawCalls(true);};
            Win.Btn("Timeline").Click+=(s,e)=>{timeline=true;DrawCalls(true);};
            phaseList.SelectionChanged+=(s,e)=>{
                if (settingList) return;
                int index=phaseList.SelectedIndex;
                highlighted=index>=0 && index<visibleSpans.Count?visibleSpans[index]:null;
                DefaultSlice();TimeChart(Win.El<Canvas>("TimePlot"));
            };
            phaseList.MouseDoubleClick+=(s,e)=>{
                if (ItemsControl.ContainerFromElement(phaseList,e.OriginalSource as DependencyObject) is ListBoxItem)
                    LocateCall();
            };
            phaseList.KeyDown+=(s,e)=>{
                if (e.Key==System.Windows.Input.Key.Enter && !timeline) {LocateCall();e.Handled=true;}
            };
            restoreList.SelectionChanged+=(s,e)=>{
                if (settingList) return;
                var row=restoreList.SelectedItem as RestoreEntry;
                chosenRecovery=row==null?0:row.Row.AtMs;
                DrawRecovery();
            };
            Win.Btn("ZoomGrowth").Click+=(s,e)=>{zoom=!zoom;DrawGrowth();};
            var steps=Win.El<Canvas>("TimePlot");
            steps.SizeChanged+=(s,e)=>TimeChart(steps);
            steps.MouseMove+=(s,e)=>{
                if (profile==null || steps.ActualWidth<1) return;
                long x=profile.Start+(long)(profile.WallMs*e.GetPosition(steps).X/steps.ActualWidth);
                var span=profile.Segments.FirstOrDefault(a=>a.Start<=x && a.End>x);
                if (span!=null) Win.Text("SliceInfo").Text=PhaseNames[span.Kind]+"   "+Timestamp(span.Start)+" – "+Timestamp(span.End)+"  ·  "+Duration(span.Ms);
            };
            steps.MouseLeave+=(s,e)=>DefaultSlice();
            var plot=Win.El<Canvas>("GrowthPlot");
            plot.SizeChanged+=(s,e)=>GrowthChart(plot);
            plot.MouseMove+=(s,e)=>{
                if (chartPoints==null || chartPoints.Count==0 || plot.ActualWidth<1) return;
                int n=chartPoints.Count-1;
                DescribePoint(Math.Max(0,Math.Min(n,(int)Math.Round(n*e.GetPosition(plot).X/plot.ActualWidth))));
            };
            plot.MouseLeave+=(s,e)=>DescribePoint(-1);
        }
        public void ShowReview(string id,string page="Time",string turn=null,long recovery=0) {
            reviewId=id; reviewPage=page;chosenTurn=turn;chosenRecovery=recovery;timeline=false;zoom=false;
            ShowInsights("Review",id);
        }
        void RenderReview() {
            var focus=FocusInfo.Resolve(data,now,routeId,lockedId).Thread;
            string id=reviewId??(focus==null?null:focus.Id);
            ThreadStats t=null;
            if (id!=null) data.Threads.TryGetValue(id,out t);
            if (reviewData==data && id==renderedId) {
                if (reviewPage=="Time" && displayed!=null && displayed.Reading.Running && timeUpdated!=now)
                    DrawProfile(displayed,false);
                return;
            }
            bool switched=reviewData==null || id!=renderedId;
            reviewData=data;renderedId=id;
            foreach (string page in new[]{"Time","Growth","Model"}) {
                Ui.Active(Win.Btn(page+"Page"),page==reviewPage);
                Win.El<Grid>(page+"Pane").Visibility=page==reviewPage?Visibility.Visible:Visibility.Collapsed;
            }
            Win.Text("ReviewTitle").Text=reviewPage=="Model"?"全机  ·  模型与推理等级":t==null?"没有可用的本地会话":t.Name;
            Win.Text("ReviewTitle").ToolTip=t==null?null:t.Name+"\n"+t.Id;
            Win.Btn("FollowReview").Visibility=reviewId!=null && reviewPage!="Model"?Visibility.Visible:Visibility.Collapsed;
            if (reviewPage=="Model") { DrawModels(t);return; }
            if (reviewPage=="Growth") {
                reviewHistory=Analysis.Build(t);
                contextAnalysis=ContextAnalysis.Build(data,t,reviewHistory);
                DrawGrowth();
                ShowRecoveries(switched);
                return;
            }
            var traces=t==null?new List<TurnTrace>():t.Traces;
            var items=traces.Select((trace,i)=>new TurnItem {Trace=trace, Index=traces.Count-i}).ToList();
            Win.Text("TurnCount").Text="共 "+items.Count+" 轮  ·  最新在上";
            Win.El<Grid>("TimeBody").Visibility=items.Count>0?Visibility.Visible:Visibility.Collapsed;
            Win.Text("TurnEmpty").Visibility=items.Count==0?Visibility.Visible:Visibility.Collapsed;
            var selection=(chosenTurn==null?null:items.FirstOrDefault(i=>i.Trace.Reading.TurnId==chosenTurn))??items.FirstOrDefault();
            settingList=true;
            turnList.ItemsSource=items;turnList.SelectedItem=selection;
            settingList=false;
            if (selection==null) {profile=null;displayed=null;return;}
            if (switched) turnList.ScrollIntoView(selection);
            DrawProfile(selection.Trace,switched || displayed==null || displayed.Reading.StartedMs!=selection.Trace.Reading.StartedMs);
        }
        string renderedId;
        long timeUpdated;
        void DrawModels(ThreadStats current) {
            var rows=ModelRow.Compare(data);
            Win.Text("ModelCaption").Text=rows.Count+" 组模型与推理等级    ·    "+Ui.Full(rows.Sum(x=>x.Turns))+" 轮已完成任务    ·    不含子会话与自动审查";
            Win.Text("ModelEmpty").Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
            var top=current==null?null:current.Traces.FirstOrDefault();
            Win.El<ListBox>("ModelList").ItemsSource=rows.Select(r=>new {
                Model=r.Model,Effort=r.Effort??"未记录",N=r.Turns,First=Duration(r.MedianFirstMs),
                Total=Duration(r.MedianWallMs),Rate=Number(r.Rate),Throughput=Number(r.Throughput),
                Color=Ui.Color(top!=null && top.Model==r.Model && top.Effort==r.Effort?"Mint":"Ink"),
                Hint=r.Model+" / "+r.Effort+"\n首 Token 样本 "+r.FirstCount+" 轮  ·  生成速度样本 "+r.SpeedCount+" 轮\n"+
                    "总吞吐使用全部 "+r.Turns+" 轮的输出与耗时"
            }).ToList();
        }

        void DefaultSlice() {
            var a=highlighted;
            Win.Text("SliceInfo").Text=a==null?(timeline?"按实际时间排列   ·   移动鼠标查看区间":"悬停查看区间   ·   双击下方调用定位时间线"):
                StepName(a)+"   "+Timestamp(a.Start)+" – "+Timestamp(a.End)+(a.End>0?"  ·  "+Duration(a.Ms):"");
        }
        void DrawProfile(TurnTrace trace,bool reset) {
            bool update=reset || displayed!=trace;
            timeUpdated=now;displayed=trace;
            long stamp=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            profile=TurnProfile.Build(trace,stamp/1000==now?stamp:Math.Max(trace.Reading.UpdatedMs,now*1000));
            var p=profile;
            var title=Win.Text("TurnHeading");
            title.Text=Clock.Local(p.Start/1000).ToString("yyyy/MM/dd  HH:mm:ss",Ui.En)+"    ·    "+p.Phase+
                "    ·    "+(p.Model??"模型未记录")+"   /   "+(p.Effort??"等级未记录")+"    ·    "+p.Requests+" 次请求";
            title.ToolTip=p.TurnId+"\n"+Ui.Full(p.Output)+" 输出 Token  ·  "+p.Matched+" 个已返回工具";
            var cells=Win.El<UniformGrid>("TimeMetrics");
            cells.Children.Clear();
            cells.Children.Add(Metric("整轮耗时",Duration(p.WallMs),"Mint","按首尾时间戳  "+Ui.Full(p.WallMs)+" ms\n事件上报  "+
                (p.ReportedMs.HasValue?Ui.Full(p.ReportedMs.Value)+" ms":Missing)));
            cells.Children.Add(Metric("首 Token 延迟",Duration(p.FirstMs),"Ink","取自完成事件的 TTFT，已包含在整轮耗时中"));
            cells.Children.Add(Metric("总吞吐  t/s",p.WallMs<100?Missing:Ui.Speed(p.Output*1000.0/p.WallMs),"Blue","本轮输出 ÷ 整轮耗时，含工具与等待"));
            ThreadStats owner;
            data.Threads.TryGetValue(renderedId??"",out owner);
            var quality=SpeedSignal.Read(owner,trace.Reading.Running?stamp:trace.Reading.EndedMs,"auto",trace.Reading);
            cells.Children.Add(Metric("生成估算  t/s",Number(p.Rate),quality.Level=="低"?"Amber":"Ink",
                quality.Note+"\n"+LiveText.Generation(trace.Reading)));
            var legend=Win.El<UniformGrid>("TimeLegend");legend.Children.Clear();
            long[] durations={p.OtherMs,p.ToolMs,p.ModelMs,p.CompactMs};
            foreach(int k in new[]{2,1,3,0}) {
                long ms=durations[k];
                var panel=new StackPanel {VerticalAlignment=VerticalAlignment.Center,ToolTip=PhaseNames[k]+"  "+Ui.Full(ms)+" ms"};
                panel.Children.Add(Ui.Label("●  "+PhaseNames[k],11,PhaseColors[k]));
                panel.Children.Add(Ui.Label(Duration(ms)+"   "+p.Share(ms).ToString("0.#",Ui.En)+"%",12,"Ink"));
                legend.Children.Add(panel);
            }
            Win.Text("StartTime").Text=LiveText.At(p.Start);
            Win.Text("EndTime").Text=LiveText.At(p.End);
            var plot=Win.El<Canvas>("TimePlot");
            if (!plot.IsMouseOver) DefaultSlice();
            TimeChart(plot);
            Win.Text("ToolCount").Text="已返回 "+p.Matched+" / "+p.Calls+"  ·  重叠 "+Duration(p.OverlapMs);
            Win.Text("ToolCount").ToolTip="并发片段重叠的实际时长。上方耗时按压缩、生成、工具顺序计一次。";
            bool weak=p.WallMs>0 && p.OtherMs>.6*p.WallMs;
            var note=Win.Text("TimeNote");
            note.Foreground=Ui.Color(weak?"Amber":"Muted");
            note.Text=(weak?"未归类较多，生成速度可能偏高。":"工具耗时含往返。")+
                "并发时间只计一次，未归类含等待与缺失计时。"+(p.Fallbacks>0?"估算 "+p.Fallbacks+" 段。":"");
            if (update) DrawCalls(reset);
        }
        internal void LocateCall() {
            if (timeline || highlighted==null) return;
            var selected=highlighted;
            timeline=true;DrawCalls(true);
            int i=visibleSpans.IndexOf(selected);
            if (i<0) return;
            phaseList.SelectedIndex=i;
            phaseList.ScrollIntoView(phaseList.SelectedItem);
        }
        void TimeChart(Canvas canvas) {
            var p=profile;
            if (p==null || p.WallMs==0 || canvas.ActualWidth<1) {canvas.Background=Ui.Color("Stroke");return;}
            var picture=new DrawingGroup();
            using(var d=picture.Open()) {
                d.DrawRectangle(Ui.Hex("#455267"),null,new Rect(0,0,canvas.ActualWidth,16));
                foreach (var a in p.Segments) {
                    if (a.Kind==0) continue;
                    double x=(a.Start-p.Start)*canvas.ActualWidth/p.WallMs;
                    d.DrawRectangle(Ui.Color(PhaseColors[a.Kind]),null,new Rect(x,0,a.Ms*canvas.ActualWidth/p.WallMs,16));
                }
                if (highlighted!=null && highlighted.End>=highlighted.Start) {
                    double x=Math.Max(0,Math.Min(canvas.ActualWidth-2,(highlighted.Start-p.Start)*canvas.ActualWidth/p.WallMs));
                    double width=Math.Min(canvas.ActualWidth-x,Math.Max(2,highlighted.Ms*canvas.ActualWidth/p.WallMs));
                    d.DrawRectangle(null,new Pen(Ui.Color("Ink"),1.5),new Rect(x,1,width,14));
                }
            }
            picture.Freeze();canvas.Background=new DrawingBrush(picture);
        }
        static string StepName(PhaseSpan span) {
            if (span.Kind==PhaseSpan.Tool) return "工具  ·  "+span.Name;
            if (span.Name=="Reasoning") return "生成  ·  推理";
            if (span.Name=="AgentMessage") return "生成  ·  回复";
            if (span.Name=="ToolArguments") return "生成  ·  工具参数";
            return PhaseNames[span.Kind];
        }
        void DrawCalls(bool reset) {
            if (profile==null || displayed==null) return;
            Ui.Active(Win.Btn("TopTools"),!timeline);
            Ui.Active(Win.Btn("Timeline"),timeline);
            var spans=timeline?displayed.Steps.Concat(profile.Segments.Where(s=>s.Kind==0)).OrderBy(s=>s.Start).ToList():profile.Slowest;
            long longest=spans.Select(x=>x.Ms).DefaultIfEmpty(1).Max();
            var indices=displayed.Steps.Where(x=>x.Kind==PhaseSpan.Tool).Select((x,i)=>new {x,i})
                .ToDictionary(a=>a.x,a=>a.i+1);
            var rows=spans.Select((a,i)=>new {
                Position=(i+1).ToString("00",Ui.En),Start=Timestamp(a.Start),
                Name=StepName(a)+(a.Kind==PhaseSpan.Tool?"    #"+indices[a]:""),
                Duration=a.End>0?Duration(a.Ms):profile.Running?"待返回":"未配对",
                Width=longest>0?96.0*a.Ms/longest:0,Color=Ui.Color(PhaseColors[a.Kind]),
                Hint=StepName(a)+"\n"+Timestamp(a.Start)+" – "+Timestamp(a.End)+
                    (a.End>0?"  ·  "+Ui.Full(a.Ms)+" ms":"")+"\n距本轮开始 "+Duration(a.Start-profile.Start)+
                    (timeline?"":"\n双击定位到完整时间线")
            }).ToList();
            int idx=reset || highlighted==null?-1:spans.FindIndex(x=>x.Kind==highlighted.Kind && x.Start==highlighted.Start && x.Name==highlighted.Name);
            visibleSpans=spans;
            settingList=true;
            phaseList.ItemsSource=rows;
            if (reset && rows.Count>0) phaseList.ScrollIntoView(rows[0]);
            phaseList.SelectedIndex=idx;
            highlighted=idx<0?null:spans[idx];
            settingList=false;
            DefaultSlice();TimeChart(Win.El<Canvas>("TimePlot"));
            Win.Text("PhaseEmpty").Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
        }
    }
}
