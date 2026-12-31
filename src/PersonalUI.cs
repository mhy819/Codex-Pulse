using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Threading.Tasks;

namespace Pulse {
    internal sealed partial class Inspector {
        internal bool DeferForecast {get;set;}
        bool forecasting;
        string personalKey;
        PersonalForecast[] estimated;
        async void Learn(string key,Snapshot s,Quota q,long at) {
            forecasting=true;
            try {
                var result=await Task.Run(()=>PersonalForecast.All(s,q,at));
                if(released) return;
                estimated=result;
                personalKey=key;
            } catch(Exception ex) {
                estimated=new PersonalForecast[0];personalKey=key;
                Ui.Log("额度回测失败 "+ex.GetType().Name);
            } finally {
                forecasting=false;
                forecastKey=null;
                if(!released && insightTab=="Forecast" && Win.IsVisible && !Win.Dispatcher.HasShutdownStarted) RenderForecast();
            }
        }
        PersonalForecast[] Estimate(string key) {
            if(data.Scanning || currentQuota==null) return null;
            if(key==personalKey) return estimated;
            if(!DeferForecast) {
                estimated=PersonalForecast.All(data,currentQuota,now);
                personalKey=key;return estimated;
            }
            if(!forecasting) Learn(key,data,currentQuota,now);
            return null;
        }
        static string Points(double? v) {return v.HasValue?v.Value.ToString("0.##",Ui.En):"—";}
        static void DrawPersonal(StackPanel panel,PersonalForecast f) {
            var slab=new StackPanel();
            panel.Children.Add(new Border{Child=slab,Background=Ui.Hex("#131C27"),CornerRadius=new CornerRadius(10),
                Margin=new Thickness(0,10,0,2),Padding=new Thickness(13,10,13,10)});
            if(f==null) {
                slab.Children.Add(Ui.Label("正在本机回测历史额度…",12,"Quiet"));return;
            }
            var head=new DockPanel();
            var meta=Ui.Label(PersonalForecast.SlotText(f.Segment)+"   ·   近 10 分钟 "+f.Roots+" 个活跃会话   ·   可信度 "+f.Confidence,
                11,f.Confidence=="低"?"Amber":"Quiet");
            DockPanel.SetDock(meta,Dock.Right);head.Children.Add(meta);
            var main=Ui.Label("个性化预测    /    "+f.Method,13,"Mint");
            main.FontWeight=FontWeights.SemiBold;head.Children.Add(main);slab.Children.Add(head);
            if(f.Next.HasValue) {
                var row=new UniformGrid{Columns=3,Margin=new Thickness(0,9,0,7)};
                bool hour=f.Through==f.At+3600;
                row.Children.Add(Metric(hour?"下一小时消耗":"重置前消耗",Points(f.Next)+" 个百分点","Ink",
                    "正常情景  "+Points(f.Normal)+"\n个人习惯  "+Points(f.Personal)+"\n"+InsightText.Time(f.At)+" 起算"));
                row.Children.Add(Metric("经验范围 · 百分点",f.Low.HasValue?Points(f.Low)+" – "+Points(f.High):hour?"样本不足":"不足一小时","Blue",
                    "按先前实际采用方案的绝对误差估计，目标覆盖约 80%。短于 1 小时不显示。"));
                row.Children.Add(Metric(f.EmptyAt.HasValue?"预计提前 "+((f.Reset-f.EmptyAt.Value)/3600.0).ToString("0.#",Ui.En)+" 小时用完":"重置前可用",
                    f.EmptyAt.HasValue?InsightText.Time(f.EmptyAt.Value):"余 "+InsightText.Percent(f.RemainingAtReset),
                    f.EmptyAt.HasValue?"Amber":"Mint","长期推算会受工作量变化影响，区间与回测只针对首小时。"));
                slab.Children.Add(row);
            }
            var reason=Ui.Label(f.Reason+"    ·    近 30 天同一时段 "+f.SameSegment+" 个样本",11,"Quiet");
            reason.Margin=new Thickness(0,3,0,5);slab.Children.Add(reason);
            var table=new UniformGrid{Columns=6};
            foreach(var name in new[]{"回测窗口","独立小时","正常误差","个人误差","采用后误差","区间命中"}) table.Children.Add(Ui.Label(name,11,"Muted"));
            foreach(var s in new[]{f.Week,f.Month}) {
                int i=0;
                foreach(string v in new[]{s.Days+" 天",s.Hours.ToString(),Points(s.Baseline),Points(s.Personal),Points(s.Applied),
                    s.Intervals>0?s.Hits+"/"+s.Intervals+" · "+s.Coverage.Value.ToString("0",Ui.En)+"%":"—"}) {
                    var cell=Ui.Label(v,12,i==4?"Mint":"Ink");cell.Margin=new Thickness(0,3,0,0);
                    table.Children.Add(cell);i++;
                }
            }
            table.ToolTip="单位为百分点，数值越小越好。真实读数相隔 60–63 分钟，模型只看当时已知的数据。"+
                "\n近 30 天可比较 "+f.Month.Comparable+" 次，采用个人方案 "+f.Month.Selected+" 次。"+
                "\n本轮启用条件为至少 8 个可比时段，平均改善 ≥ 0.05 且超过 1 个标准误，近期样本充足时不退步。";
            slab.Children.Add(table);
            var foot=Ui.Label("平均绝对误差 · 百分点    /    仅回测有前后快照的小时，长期耗尽时间仅供参考",11,"Muted");
            foot.Margin=new Thickness(0,6,0,0);slab.Children.Add(foot);
        }
    }
}
