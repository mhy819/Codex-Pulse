using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Pulse {
    internal sealed class RestoreEntry {
        public CacheRecovery Row;
        public string Stamp {get{return Clock.Local(Row.AtMs/1000).ToString("MM/dd  HH:mm:ss",Ui.En);}}
        public string Cause {get{return Row.Cause;}}
        public Brush Color {get{return Ui.Color(Cause=="压缩后"?"Violet":"Amber");}}
        public string Rates {get{return InsightText.Percent(Row.Baseline)+"   →   "+InsightText.Percent(Row.FirstHit)+
            (Row.Requests>1 && Row.RecoveredHit.HasValue?"   →   "+InsightText.Percent(Row.RecoveredHit):"");}}
        public string Status {get{return Row.RecoveredMs>0?(Row.Requests==1?"首次已达标":"第 "+Row.Requests+" 次恢复"):Row.State;}}
        public string Elapsed {get{return Inspector.Duration(Row.ElapsedMs);}}
        public string Hint {get{return "之前的加权命中率  →  首次命中率  →  恢复命中率\n"+Rates+"\n"+
            Row.State+"   ·   "+Row.Requests+" 次请求"+(Row.ElapsedMs.HasValue?"  ·  "+Ui.Full(Row.ElapsedMs.Value)+" ms":"");}}
    }

    internal sealed partial class Inspector {
        void DrawGrowth() {
            var f=contextAnalysis==null?new Growth():contextAnalysis.Forecast;
            string range=f.Low.HasValue ? f.Low.Value+" – "+(f.High.HasValue?f.High.Value.ToString(Ui.En):"未知"):"—";
            var cards=Win.El<UniformGrid>("GrowthMetrics");
            cards.Children.Clear();
            cards.Children.Add(Metric("上下文占用",f.Used>0 && f.Window>0?InsightText.Percent(f.Used*100.0/f.Window):Missing,
                f.Warn?"Amber":"Mint",Ui.Full(f.Used)+" / "+Ui.Full(f.Window)+" Token"));
            cards.Children.Add(Metric("增长  Token / 请求",f.PerRequest.HasValue?Ui.Full((long)Math.Round(f.PerRequest.Value)):Missing,"Ink",
                "当前区间最近 "+f.Samples+" 个请求的平均增量，包含大段工具返回带来的增长"));
            cards.Children.Add(Metric("预计距压缩  ·  请求数",f.Requests.HasValue?(f.Requests==0?"已接近":"约 "+Ui.Full(f.Requests.Value)):Missing,
                f.Warn?"Amber":"Blue",f.State+"。请求指一次模型响应，一个任务通常包含多次请求。"));
            cards.Children.Add(Metric("估计范围  ·  请求数",range,"Ink","结合连续请求的增长快慢与历史压缩位置推演，仅作参考"));
            Win.Text("GrowthCaption").Text=f.State+"   ·   "+f.Samples+" 个增量   ·   同模型同窗口 "+f.Historical+" 次参考压缩"+
                (f.Warn?"   ·   接近压缩，请留意上下文":"");
            Win.Text("GrowthCaption").Foreground=Ui.Color(f.Warn?"Amber":"Quiet");
            Win.Text("TargetLine").Text=f.Target.HasValue?"虚线  "+InsightText.Percent(f.Target*100/f.Window)+"  估计压缩位置":"";
            Win.Btn("ZoomGrowth").Content=zoom?"全部请求":"近 60 次";
            var all=contextAnalysis==null?new List<ContextPoint>():contextAnalysis.Points;
            int start=0;
            if (zoom) {
                int requests=0;
                for (int i=all.Count-1;i>=0;i--) {
                    if (!all[i].Reset && ++requests>60) {start=i+1;break;}
                }
            }
            chartPoints=all.Skip(start).ToList();
            Win.Btn("ZoomGrowth").IsEnabled=all.Count>60;
            Win.Text("GrowthEmpty").Visibility=chartPoints.Any(x=>x.Percent.HasValue)?Visibility.Collapsed:Visibility.Visible;
            GrowthChart(Win.El<Canvas>("GrowthPlot"));
            DescribePoint(-1);
        }
        void DescribePoint(int i) {
            if (chartPoints==null || i<0 || i>=chartPoints.Count) {
                Win.Text("PointInfo").Text="横轴按请求排列   ·   紫线为压缩   ·   悬停查看每次用量";
                return;
            }
            var x=chartPoints[i];
            Win.Text("PointInfo").Text=LiveText.At(x.AtMs)+"    "+(x.Reset?"压缩后快照":"普通请求")+"    "+
                (x.Used>0?Ui.Full(x.Used):Missing)+" / "+(x.Window>0?Ui.Full(x.Window):Missing)+" Token    ·    "+InsightText.Percent(x.Used>0?x.Percent:null);
        }
        void GrowthChart(Canvas canvas) {
            double w=canvas.ActualWidth,h=canvas.ActualHeight;
            if (chartPoints==null || w<1 || h<1) return;
            var image=new DrawingGroup();
            using(var dc=image.Open()) {
                dc.DrawRectangle(Ui.Hex("#17202A"),null,new Rect(0,0,w,h));
                var guide=new Pen(Ui.Color("Stroke"),1);
                for(int n=1;n<=3;n++) dc.DrawLine(guide,new Point(0,h*n/4),new Point(w,h*n/4));
                var f=contextAnalysis==null?null:contextAnalysis.Forecast;
                if (f!=null && f.Target.HasValue && f.Window>0) {
                    var rule=new Pen(Ui.Color("Amber"),1){DashStyle=DashStyles.Dash};
                    double top=Math.Max(1,h*(1-f.Target.Value/f.Window));
                    dc.DrawLine(rule,new Point(0,top),new Point(w,top));
                }
                Point? prior=null;
                var stroke=new Pen(Ui.Color("Mint"),2){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                var marker=new Pen(Ui.Color("Violet"),1.4){DashStyle=DashStyles.Dash};
                long window=0;
                for(int i=0;i<chartPoints.Count;i++) {
                    var p=chartPoints[i];
                    double x=2+(w-4)*i/Math.Max(1,chartPoints.Count-1);
                    if (p.Reset) {
                        dc.DrawLine(marker,new Point(x,0),new Point(x,h));
                        prior=null;
                    }
                    if (p.Window<=0 || p.Used<=0) {prior=null;continue;}
                    var pt=new Point(x,Math.Max(2,(h-4)*(1-p.Used/(double)p.Window)+2));
                    if (prior.HasValue && window==p.Window) dc.DrawLine(stroke,prior.Value,pt);
                    if (p.Reset || !prior.HasValue || i==chartPoints.Count-1 || chartPoints.Count<36)
                        dc.DrawEllipse(Ui.Color(p.Reset?"Violet":"Mint"),null,pt,2.8,2.8);
                    prior=pt;window=p.Window;
                }
            }
            image.Freeze();canvas.Background=new DrawingBrush(image);
        }
        void ShowRecoveries(bool reset) {
            var rows=contextAnalysis==null?new List<RestoreEntry>():
                contextAnalysis.Recoveries.Select(x=>new RestoreEntry{Row=x}).ToList();
            var chosen=rows.FirstOrDefault(x=>x.Row.AtMs==chosenRecovery)??rows.FirstOrDefault();
            Win.Text("RestoreCount").Text=rows.Count(x=>x.Row.Cause=="压缩后")+" 次压缩    ·    "+rows.Count(x=>x.Row.Drop)+" 次突降";
            Win.Text("RestoreEmpty").Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
            settingList=true;restoreList.ItemsSource=rows;restoreList.SelectedItem=chosen;settingList=false;
            if (reset && chosen!=null) restoreList.ScrollIntoView(chosen);
            DrawRecovery();
        }
        static string Uncached(CacheTotals c) {
            return c.MeanUncached.HasValue?Ui.Full((long)Math.Round(c.MeanUncached.Value)):Missing;
        }
        void DrawRecovery() {
            var entry=restoreList.SelectedItem as RestoreEntry;
            var title=Win.Text("RecoveryTitle");
            var change=Win.Text("RecoveryChanges");
            var note=Win.Text("RecoveryNote");
            if (entry==null) {
                title.Text="如何判断缓存突降";
                change.Text="之前至少 3 次请求的加权命中率达到 90%，单次下降 20 个百分点或更多。";
                note.Text="压缩后单独追踪。横轴是请求顺序，预测会随新增请求更新，实际压缩时间由客户端决定。";
                return;
            }
            var r=entry.Row;
            var row=reviewHistory.History.FirstOrDefault(y=>y.Event.AtMs==r.AtMs);
            title.Text=entry.Stamp+"    "+r.Cause+"  ·  "+entry.Status+"    "+
                (r.ElapsedMs.HasValue?entry.Elapsed+"    ":"")+(r.Loss>0?"首个请求下降 "+r.Loss.Value.ToString("0.##",Ui.En)+" 个百分点":"");
            if (row==null) {
                change.Text="与上一次请求间隔 "+Duration(r.GapMs)+"    ·    基线 → 首次 → 恢复     "+entry.Rates;
                note.Text="从突降请求开始计时，包含首次请求。长间隔为至少 30 分钟，先后关系不能确定原因。";
            } else {
                var a=row.Before;var b=row.After;
                change.Text="压缩前后    吞吐  "+Number(a.Throughput)+" → "+Number(b.Throughput)+" tok/s     ·     平均非缓存输入  "+
                    Uncached(a)+" → "+Uncached(b)+" Token / 请求";
                note.Text="前 "+a.Requests+" 次、后 "+b.Requests+" 次请求    ·    生成估算 "+Number(a.Rate)+" → "+Number(b.Rate)+
                    " tok/s（配对 "+a.MeasuredRequests+" / "+b.MeasuredRequests+" 次）    ·    日志计时过短可能高估速度";
                title.ToolTip="缓存恢复从压缩标记计时。吞吐含工具等待，剔除压缩耗时和跨轮空闲。\n前后可用于计算吞吐的请求数  "+
                    a.TimedRequests+" / "+b.TimedRequests;
            }
            change.ToolTip=change.Text;note.ToolTip=note.Text;
        }
    }
}
