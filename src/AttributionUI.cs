using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Pulse {
    internal sealed partial class Widget {
        void FlowBadge(List<Pressure> checks) {
            var button=Win.Btn("FlowLink");
            var hits=checks.Where(p=>p.Alert).ToArray();
            button.Foreground=Ui.Color(hits.Length==0?"Blue":"Amber");
            button.Content=hits.Length==0?"消耗归因 ›":"异常 "+hits.Length+" 项 ›";
            button.ToolTip=hits.Length==0?"查看近 15 分钟 Token 消耗与峰值":hits[0].Detail+"\n点击查看项目级归因";
        }
    }

    internal sealed class FlowEntry {
        public SpendRow Row;
        public string Title {get {
            if (Row.Role=="项目" || Row.Role=="会话") return Row.Title;
            return Row.Role+"  ·  "+(Row.TurnId==null?"轮次未知":LiveText.At(Row.FirstMs)+" — "+LiveText.At(Row.LastMs));
        }}
        public string Sub {get {
            if (Row.Role=="项目") return Row.Rows.Count+" 个会话  ·  "+Row.ChildCount+" 个子任务  ·  "+Row.Compactions+" 次压缩";
            if (Row.Role=="会话") return NoticeStyle.Suffix(Row.Id)+"   ·   "+Row.Rows.Count+" 条轮次记录   ·   "+Row.ChildCount+" 个子任务";
            return "线程 "+NoticeStyle.Suffix(Row.ThreadId)+(Row.TurnId==null?"":"   ·   轮次 "+NoticeStyle.Suffix(Row.TurnId));
        }}
        public string Requests {get{return Ui.Full(Row.Count.Requests);}}
        public string Fresh {get{return Ui.Short(Row.Uncached);}}
        public string Hit {get{return Ui.Rate(Row.Count);}}
        public string Output {get{return Ui.Short(Row.Count.Output);}}
        public string Total {get{return Ui.Short(Row.Count.Total);}}
        public string Hint {get{return Title+"\n"+Sub+"\n"+Ui.Tip(Row.Count)+"\n非缓存输入 "+Ui.Full(Row.Uncached)+
            (Row.TurnId==null?"":"\n"+Row.TurnId);}}
    }

    internal sealed partial class Inspector {
        internal PulseOptions AlertOptions=new PulseOptions();
        internal void SetRules(PulseOptions value) {AlertOptions=value;flowKey=null;}
        int flowMinutes=15;
        long flowAnchor,graphEnd,flowUpdate;
        string flowProject,flowRoot,flowMetric="uncached";
        Attribution flow;
        Snapshot flowData;
        ListBox flowList;
        List<Slice> graph;
        bool bindingFlow;
        string flowKey;
        Pressure[] flowWarnings;
        static readonly int[] FlowRanges={10,15,60,1440};
        static readonly string[] FlowMetrics={"uncached","total","output","requests"};
        static readonly string[] MetricTitles={"非缓存输入","总 Token","输出","请求"};
        static string FlowTime(long ms) {return Clock.Local(ms/1000).ToString("HH:mm:ss",Ui.En);}
        static string Difference(double? diff) {
            if (!diff.HasValue) return "—";
            long n=(long)Math.Round(diff.Value);
            return (n>0?"+":n<0?"−":"")+Ui.Short(Math.Abs(n));
        }
        static string Comparison(List<AfterCompact> rows) {
            if (rows.Count==0) return "本时段无可比较的压缩后请求";
            return "压缩后 "+rows.Sum(r=>r.After.Requests)+" 次普通请求，"+rows.Count(r=>r.Difference.HasValue)+" 组有基线\n"+
                String.Join("\n",rows.Take(6).Select(x=>LiveText.At(x.AtMs)+"  前 "+x.Before.Requests+" 次 · 后 "+x.After.Requests+
                    " 次   差值 "+Difference(x.Difference)))+
                "\n对照同线程前 5 次内的平均非缓存输入，按后续请求数折算。\n观测差值不计入总量，也不等同于压缩引起的消耗。";
        }
        void PrepareAttribution() {
            flowList=Win.El<ListBox>("FlowRows");
            Win.Btn("AttributionTab").Click+=(s,e)=>{
                if (flow==null) ShowAttribution();else ShowInsights("Attribution",null);
            };
            foreach(var n in FlowRanges)
                Win.Btn("Flow"+n).Click+=(s,e)=>{flowMinutes=n;flowAnchor=graphEnd=0;flowProject=flowRoot=null;RenderAttribution(true);};
            Win.Btn("FlowLive").Click+=(s,e)=>ShowAttribution();
            Win.Btn("FlowBack").Click+=(s,e)=>{
                if (flowRoot!=null) flowRoot=null;else flowProject=null;
                RenderAttribution(true);
            };
            Win.Btn("FlowMetric").Click+=(s,e)=>{
                flowMetric=FlowMetrics[(Array.IndexOf(FlowMetrics,flowMetric)+1)%FlowMetrics.Length];RenderAttribution(true);
            };
            Win.Btn("FlowPeak").Click+=(s,e)=>{
                var peak=graph.OrderByDescending(b=>CalendarReport.Amount(b.Count,flowMetric)).ThenByDescending(b=>b.Count.Total).First();
                DrillBin(peak);
            };
            Win.Btn("FlowOpen").Click+=(s,e)=>OpenFlow();
            Win.Btn("FlowNext").Click+=(s,e)=>{
                if (flowWarnings==null || flowWarnings.Length==0) return;
                int pos=Array.FindIndex(flowWarnings,x=>x.ProjectId==flowProject);
                var next=flowWarnings[(pos+1)%flowWarnings.Length];
                flowMinutes=10;flowAnchor=flow.EndMs;graphEnd=0;flowProject=next.ProjectId;flowRoot=null;
                RenderAttribution(true);
            };
            flowList.SelectionChanged+=(s,e)=>{if (!bindingFlow) FlowSelection();};
            flowList.MouseDoubleClick+=(s,e)=>{
                if (ItemsControl.ContainerFromElement(flowList,e.OriginalSource as DependencyObject) is ListBoxItem) OpenFlow();
            };
            // Preserve table space on a short display.
            if (Win.Height<565) {
                var grid=Win.El<Grid>("Attribution");
                grid.RowDefinitions[2].Height=new GridLength(55);
                Win.El<Grid>("FlowChart").RowDefinitions[0].Height=new GridLength(26);
            }
        }
        public void ShowAttribution(long stamp=0,string project=null) {
            flowAnchor=stamp;flowProject=project;flowRoot=null;graphEnd=0;
            flowMinutes=stamp==0?15:10;flowKey=null;
            ShowInsights("Attribution",null);
        }
        void DrillBin(Slice bin) {
            if (bin.Count.Requests==0) return;
            graphEnd=graph.Last().EndMs;
            flowAnchor=bin.EndMs;flowMinutes=5;flowProject=flowRoot=null;
            RenderAttribution(true);
        }
        void OpenFlow() {
            var item=flowList.SelectedItem as FlowEntry;
            if (item==null) return;
            var row=item.Row;
            if (flowProject==null) flowProject=row.Id;
            else if (flowRoot==null) flowRoot=row.Id;
            else {
                if (row.Trace) ShowReview(row.ThreadId,"Time",row.TurnId);
                else if (data.Threads.ContainsKey(row.ThreadId)) ShowInsights("Cache",row.ThreadId);
                return;
            }
            RenderAttribution(true);
        }
        static string When(long ms) {
            return Clock.Local(ms/1000).ToString("MM/dd HH:mm:ss",Ui.En);
        }
        void FlowGraph() {
            var panel=Win.El<UniformGrid>("FlowBins");
            panel.Children.Clear();
            string title=MetricTitles[Array.IndexOf(FlowMetrics,flowMetric)];
            Win.Btn("FlowMetric").Content=title+"  ⇄";
            long peak=graph.Max(x=>CalendarReport.Amount(x.Count,flowMetric));
            Win.Btn("FlowPeak").IsEnabled=peak>0;
            bool small=Win.Height<565;
            Win.Text("FlowChartHint").Text="全机  ·  "+FlowTime(graph[0].StartMs)+" — "+FlowTime(graph.Last().EndMs)+
                "   /   每格 5 分钟    峰值 "+Ui.Short(peak);
            double h=small?20:33;
            foreach (var x in graph) {
                long n=CalendarReport.Amount(x.Count,flowMetric);
                bool selected=flowMinutes==5 && flowAnchor==x.EndMs;
                string accent=selected?"Blue":n==peak && peak>0?"Mint":n==0?"Stroke":"Quiet";
                var g=new Grid{Width=55,Height=small?23:69,Background=Brushes.Transparent};
                var bar=new Border {Height=peak==0 || n==0?2:Math.Max(3,h*n/peak),Width=27,CornerRadius=new CornerRadius(4,4,1,1),
                    Background=accent=="Quiet"?Ui.Hex("#567BA3"):Ui.Color(accent),VerticalAlignment=VerticalAlignment.Bottom,
                    Margin=new Thickness(0,0,0,small?1:18)};
                g.Children.Add(bar);
                if (!small) {
                    var label=Ui.Label(n==0?"":Ui.Short(n),11,accent);
                    label.VerticalAlignment=VerticalAlignment.Bottom;label.HorizontalAlignment=HorizontalAlignment.Center;
                    label.Margin=new Thickness(0,0,0,bar.Height+19);g.Children.Add(label);
                    var time=Ui.Label(Clock.Local(x.EndMs/1000).ToString("HH:mm",Ui.En),10,selected?"Blue":"Muted");
                    time.VerticalAlignment=VerticalAlignment.Bottom;time.HorizontalAlignment=HorizontalAlignment.Center;g.Children.Add(time);
                }
                var b=new Button {Content=g,Padding=new Thickness(0),IsEnabled=x.Count.Requests>0,
                    ToolTip=When(x.StartMs)+" — "+FlowTime(x.EndMs)+"\n非缓存输入 "+Ui.Full(x.Uncached)+"\n"+Ui.Tip(x.Count)+
                        "\n单击查看这五分钟的全机用量"};
                b.Click+=(s,e)=>DrillBin(x);
                if (selected) b.Background=Ui.Hex("#233650");
                panel.Children.Add(b);
            }
        }

        void RenderAttribution(bool force=false) {
            if (data==null || insightTab!="Attribution") return;
            string key=flowAnchor+"/"+flowMinutes+"/"+flowProject+"/"+flowRoot+"/"+graphEnd+"/"+flowMetric;
            if (!force && flowKey==key && (flowAnchor>0 && flowData==data || flowData==data && now-flowUpdate<5)) return;
            flowData=data;flowUpdate=now;flowKey=key;
            flow=Attribution.Build(data,flowAnchor>0?flowAnchor:SpeedSignal.Stamp(now),flowMinutes,AlertOptions);
            graph=graphEnd==0 || graphEnd==flow.EndMs?flow.Bins:Attribution.Build(data,graphEnd,60).Bins;
            flowWarnings=flow.Checks.Where(c=>c.Alert).ToArray();
            var project=flow.Projects.FirstOrDefault(x=>x.Id==flowProject);
            var session=project==null?null:project.Rows.FirstOrDefault(x=>x.Id==flowRoot);
            if (project==null) flowProject=null;
            if (session==null) flowRoot=null;
            var rows=session!=null?session.Rows:project!=null?project.Rows:flow.Projects;
            string group=session!=null?"线程 / 轮次":project!=null?"会话":"项目";
            foreach (var n in FlowRanges) Ui.Active(Win.Btn("Flow"+n),flowMinutes==n);
            Win.Text("FlowHeading").Text=flowAnchor>0?"回看 "+flowMinutes+" 分钟":"最近 "+(flowMinutes<60?flowMinutes+" 分钟":flowMinutes/60+" 小时");
            Win.Text("FlowRange").Text=(flowAnchor>0 || flowMinutes>=1440?When(flow.StartMs):FlowTime(flow.StartMs))+" — "+FlowTime(flow.EndMs);
            Win.Text("FlowRange").ToolTip=When(flow.StartMs)+" — "+When(flow.EndMs)+"\n按请求记入时间，左开右闭，统计本机全部线程。";
            Win.Btn("FlowLive").IsEnabled=flowAnchor>0 || flowProject!=null || flowMinutes!=15;
            Win.Text("FlowFresh").Text=Ui.Short(flow.Uncached);
            Win.Text("FlowFresh").ToolTip="全机非缓存输入 "+Ui.Full(flow.Uncached)+" Token\n等于输入减去缓存输入，不能用于换算账户额度。";
            Win.Text("FlowTotal").Text=Ui.Short(flow.Count.Total);Win.Text("FlowTotal").ToolTip=Ui.Tip(flow.Count);
            Win.Text("FlowHit").Text=Ui.Rate(flow.Count);
            Win.Text("FlowHit").ToolTip=Ui.Full(flow.Count.Cached)+" / "+Ui.Full(flow.Count.Input)+" 输入 Token";
            Win.Text("FlowChildren").Text=flow.Count.Total==0?"—":InsightText.Percent(flow.Children.Total*100.0/flow.Count.Total);
            Win.Text("FlowChildren").ToolTip=flow.ChildCount+" 个子线程  ·  子线程峰值并发 "+flow.MaxParallel+
                "\n子任务 "+Ui.Full(flow.Children.Total)+" Token  ·  自动审查 "+Ui.Full(flow.Reviews.Total)+
                "\n子任务和自动审查均含在总量中，分类可重叠。\n峰值只统计本时段有用量且有明确起止计时的子线程。";
            var comp=flow.Projects.SelectMany(x=>x.Comparisons).ToList();
            var delta=comp.Any(x=>x.Difference.HasValue)?(double?)comp.Sum(x=>x.Difference??0):null;
            Win.Text("FlowDelta").Text=Difference(delta);
            Win.Text("FlowDelta").Foreground=Ui.Color(delta>0?"Amber":delta<0?"Mint":"Quiet");
            Win.Text("FlowDelta").ToolTip=Comparison(comp);
            FlowGraph();
            Win.Btn("FlowBack").Visibility=project==null?Visibility.Collapsed:Visibility.Visible;
            Win.Text("FlowColumn").Text=group+"  ·  按"+MetricTitles[Array.IndexOf(FlowMetrics,flowMetric)]+"排序";
            Win.Text("FlowPath").Text="全机"+(project==null?"":"  /  "+project.Title)+(session==null?"":"  /  "+session.Title)+
                "    ·    "+rows.Count+" "+group;
            Win.Text("FlowPath").ToolTip=Win.Text("FlowPath").Text;
            var old=flowList.SelectedItem as FlowEntry;
            var list=rows.OrderByDescending(x=>CalendarReport.Amount(x.Count,flowMetric))
                .ThenByDescending(x=>x.Count.Total).Select(x=>new FlowEntry{Row=x}).ToList();
            bindingFlow=true;
            flowList.ItemsSource=list;
            flowList.SelectedItem=(!force && old!=null?list.FirstOrDefault(x=>x.Row.Id==old.Row.Id):null)??list.FirstOrDefault();
            bindingFlow=false;
            if (force && list.Count>0) flowList.ScrollIntoView(list[0]);
            Win.Text("FlowEmpty").Visibility=list.Count==0?Visibility.Visible:Visibility.Collapsed;
            Win.Text("FlowEmpty").Text=data.Scanning?"正在读取本机记录…":"所选时段没有请求，试试更长的时间范围";
            FlowSelection();
        }
        void FlowSelection() {
            if (flow==null) return;
            var item=flowList.SelectedItem as FlowEntry;
            var row=item==null?null:item.Row;
            var check=flow.Checks.FirstOrDefault(c=>c.ProjectId==(flowProject??(row==null?null:row.Id)));
            bool partial=data.Scanning || data.Unreadable>0 || data.BadLines>0;
            bool hit=check!=null && check.Alert;
            Win.Text("FlowFlag").Text=partial?"数据不全":check==null?"所选项目":!hit && check.Baseline?"本项目正常":check.Kind;
            Win.Text("FlowFlag").Foreground=Ui.Color(partial || hit?"Amber":"Blue");
            Win.Text("FlowReason").Text=partial?"索引未完整，当前数值仅供参考，暂停异常提醒":check==null?
                "截至所选时间，近 10 分钟无该项目请求":check.Detail;
            Win.El<Border>("FlowBanner").Background=Ui.Hex(hit && !partial?"#332A21":"#1A2935");
            Win.El<Border>("FlowBanner").ToolTip=(check==null?"":check.Detail+
                "\n近 10 分钟 "+Ui.Full(check.Recent.Uncached)+" 非缓存输入 · 命中 "+Ui.Rate(check.Recent.Count)+
                "\n前 60 分钟 "+Ui.Full(check.Prior.Uncached)+" 非缓存输入 · 命中 "+Ui.Rate(check.Prior.Count)+"\n")+
                "项目级比较按截至时间回看，与上方所选时长独立。\n近 10 分钟至少 3 次请求、3 万非缓存输入，且前 60 分钟至少 6 次请求和 3 万输入。\n均速达 "+AlertOptions.Spike+" 倍或命中率从至少 50% 下降 "+AlertOptions.Drop+" 个百分点时提示。\n持续低输出按同一轮独立判断，信号仅供排查。";
            Win.Btn("FlowNext").IsEnabled=!partial && flowWarnings.Length>0;
            Win.Btn("FlowNext").Content=flowWarnings.Length==0?"全机无提示":"全机 "+flowWarnings.Length+" 项异常  ›";
            Win.Btn("FlowNext").ToolTip="依次定位触发信号的项目，并回看当时的 10 分钟";
            Win.Btn("FlowOpen").IsEnabled=row!=null;
            Win.Btn("FlowOpen").Content=flowProject==null?"展开会话  ›":flowRoot==null?"展开轮次  ›":row!=null && row.Trace?"任务复盘  ›":"线程缓存  ›";
            Win.Text("FlowDetail").Text=row==null?"选择一行查看贡献与各项计数":Ui.Exact(row.Count);
            Win.Text("FlowWhy").Text=row==null?"":(flowRoot==null?
                "子任务 "+Ui.Short(row.Children.Total)+" Token  ·  子任务并发峰值 "+row.MaxParallel+"  ·  自动审查 "+Ui.Short(row.Reviews.Total):
                row.Role+"  ·  "+Ui.Full(row.Count.Total)+" Token")+"   ·   全机非缓存占比 "+
                (flow.Uncached==0?"—":InsightText.Percent(100.0*row.Uncached/flow.Uncached))+"   ·   压缩后差值 "+Difference(row.PostDifference);
            Win.Text("FlowWhy").ToolTip=row==null?null:Comparison(row.Comparisons);
            Win.Text("FlowNote").Text="上方汇总为全机，异常按项目判断。子任务和审查已含在总量中。压缩前后差值仅供比较，Token 不等于额度。";
            Win.Text("FlowDetail").ToolTip=item==null?"":item.Hint;
        }
    }
}
