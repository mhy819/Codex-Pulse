using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Pulse {
    internal sealed partial class Inspector {
        static void DrawScenarios(StackPanel panel,ScenarioReport row) {
            if (!row.Budget.HasValue && row.Cases.Count==0) return;
            panel.Children.Add(new Border {Height=1,Background=Ui.Color("Stroke"),Margin=new Thickness(0,10,0,8)});
            if (row.Budget.HasValue) {
                var text=(row.Unit=="日"?"当日":"本小时")+"预算  "+InsightText.Percent(row.Budget)+
                    "    ·    已用 "+InsightText.Percent(row.Spent)+"    ·    "+
                    (row.Over?"超出 "+(row.Spent-row.Budget).Value.ToString("0.##",Ui.En)+" 个百分点":
                    "可用 "+InsightText.Percent(Math.Max(0,row.Budget.Value-row.Spent.Value)));
                var info=new DockPanel();
                var time=Ui.Label(Clock.Local(row.BudgetStart).ToString("MM/dd HH:mm:ss",Ui.En)+" 起算"+
                    (row.PartialBudget?"  ·  部分时段":""),11,"Quiet");
                DockPanel.SetDock(time,Dock.Right);info.Children.Add(time);
                var status=Ui.Label(text,13,row.Over?"Amber":"Mint");status.FontWeight=FontWeights.SemiBold;
                info.Children.Add(status);
                info.ToolTip=InsightText.Time(row.BudgetStart)+" 至 "+InsightText.Time(row.BudgetEnd)+
                    "\n按起算时的可用额度和距重置时间均分，均以整个窗口为分母。"+
                    (row.PartialBudget?"\n未覆盖的时段不计入已用额度。":"");
                panel.Children.Add(info);
            }
            if (row.Cases.Count==0) return;
            var line=new DockPanel {Margin=new Thickness(0,11,0,5)};
            var span=Ui.Label("重置前剩余范围  "+InsightText.Percent(row.MinRemaining)+" – "+InsightText.Percent(row.MaxRemaining),12,"Mint");
            DockPanel.SetDock(span,Dock.Right);line.Children.Add(span);
            line.Children.Add(Ui.Label("三种使用情景    ·    "+Ui.Full(row.Samples)+" 个快照    ·    "+row.Status,12,"Ink"));
            panel.Children.Add(line);
            var grid=new UniformGrid {Columns=5};
            bool shortWindow=row.NextThrough<row.At+3600;
            foreach(var heading in new[]{"情景",shortWindow?"重置前消耗":"未来 1 小时消耗","后续每小时消耗","预计用完","重置前剩余"}) {
                var label=Ui.Label(heading,11,"Muted");
                label.Height=23; grid.Children.Add(label);
            }
            foreach (var c in row.Cases) {
                var tint=c.Label=="保守"?"Amber":c.Label=="正常"?"Blue":"Mint";
                var title=Ui.Label(c.Label,13,tint);title.FontWeight=FontWeights.SemiBold;
                title.Height=26;
                grid.Children.Add(title);
                title.ToolTip="到重置的计入时长  "+c.ActiveHours.ToString("0.##",Ui.En)+" 小时";
                grid.Children.Add(Ui.Label(InsightText.Percent(c.NextUse),13,"Ink"));
                grid.Children.Add(Ui.Label(shortWindow?"—":c.Rate.ToString("0.###",Ui.En)+" 个百分点",12,"Quiet"));
                grid.Children.Add(Ui.Label(c.EmptyAt.HasValue?InsightText.Time(c.EmptyAt.Value):"可用至重置",12,c.EmptyAt.HasValue?"Amber":"Mint"));
                grid.Children.Add(Ui.Label(InsightText.Percent(c.Remaining),13,"Ink"));
            }
            grid.ToolTip="正常情景按 "+row.NearSamples+" 个短期速率和长期均速的中位数估计首小时，之后用长期均速。"+
                "\n保守取正常、近期和短窗峰值的较高值。轻度只计工作时段且不超过正常均速。"+
                "\n悬停情景名称查看使用时长。消耗百分比均相对整个额度窗口。";
            panel.Children.Add(grid);
            var caption=Ui.Label((row.Revised?"已排除较大回退前的数据  ·  ":"")+
                (row.RecentFallback?"缺少近期速率，保守同正常  ·  ":"")+
                "轻度只计工作日 09–12、14–19 时    ·    范围表示情景差异",11,"Quiet");
            caption.Margin=new Thickness(0,6,0,0);
            panel.Children.Add(caption);
        }
    }
}
