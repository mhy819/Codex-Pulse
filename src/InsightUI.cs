using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Pulse {
    internal static class InsightText {
        public static string Percent(double? n) {return n.HasValue?n.Value.ToString("0.##",Ui.En)+"%":"—";}
        public static string Time(long seconds) {return seconds>0?Clock.Local(seconds).ToString("MM/dd HH:mm",Ui.En):"—";}
        public static string Pace(Forecast f) {return f.Pace.HasValue?f.Pace.Value.ToString("0.00",Ui.En)+"×":"—";}
        public static string Short(Forecast f) {
            if (!f.Pace.HasValue) return f.Status;
            if (f.Sensitive) return "周期均速 "+Pace(f)+"  ·  接近临界，查看预测";
            if (f.EmptyAt.HasValue) return "周期均速 "+Pace(f)+"  ·  预计 "+Time(f.EmptyAt.Value)+" 用完";
            return "周期均速 "+Pace(f)+"  ·  预计重置前余 "+Percent(100-f.ProjectedUsed);
        }
        public static string Summary(CacheTotals c) {
            return c==null?"暂无输入记录":Ui.Full(c.Cached)+" / "+Ui.Full(c.Input)+" 输入 Token  ·  "+Ui.Full(c.Requests)+" 次请求";
        }
    }

    internal sealed class CompressionEntry {
        public CompressionRow Row;
        public string Owner {get;set;}
        public Visibility OwnerVisible {get{return Owner==null?Visibility.Collapsed:Visibility.Visible;}}
        public string Stamp { get { return Clock.Local(Row.Event.AtMs/1000).ToString("MM/dd HH:mm:ss",Ui.En); } }
        public string Prior {get{return Row.Event.Before>0?Ui.Full(Row.Event.Before):"—";}}
        public string Next {get{return Row.Event.After>0?Ui.Full(Row.Event.After):"—";}}
        public string Released {get{return Row.Event.Released.HasValue?Ui.Full(Row.Event.Released.Value):"—";}}
        public string Reduction {get{return InsightText.Percent(Row.Event.Reduction);}}
        public string Earlier {get{return InsightText.Percent(Row.Before.Hit);}}
        public string Later {get{return InsightText.Percent(Row.After.Hit);}}
        public string Tip {get{return (Owner==null?"":Owner+"\n"+Row.ThreadId+"\n")+"压缩前  "+InsightText.Summary(Row.Before)+"\n压缩后  "+InsightText.Summary(Row.After);}}
    }

    internal sealed partial class Inspector {
        string insightTab, cacheId, forecastKey;
        Quota currentQuota;
        TaskbarBand taskBand;
        bool taskEnabled;
        bool machineCache;
        Snapshot analyzed;
        string analyzedId;
        DateTime analyzedDay;
        ListBox compList;
        void PrepareInsights(Action toggleBand) {
            PrepareTrends();
            PrepareAttribution();
            Win.Btn("ForecastTab").Click+=(s,e)=>ShowInsights("Forecast",null);
            Win.Btn("CacheTab").Click+=(s,e)=>ShowInsights("Cache",null);
            Win.Btn("RowCache").Click+=(s,e)=>ShowInsights("Cache",currentId);
            Win.Btn("LiveCache").Click+=(s,e)=>{
                var row=liveList.SelectedItem as LiveEntry;
                if (row!=null) ShowInsights("Cache",row.Data.Id);
            };
            Win.Btn("FollowCache").Click+=(s,e)=>ShowInsights("Cache",null);
            Win.Btn("AllComp").Click+=(s,e)=>{machineCache=!machineCache;RenderCache();};
            Win.Btn("OpenComp").Click+=(s,e)=>OpenCompression();
            Win.Btn("ToggleBand").Click+=(s,e)=>{if(toggleBand!=null) toggleBand();};
            compList=Win.El<ListBox>("CompressionList");
            compList.SelectionChanged+=(s,e)=>SelectedCompression();
            compList.MouseDoubleClick+=(s,e)=>{
                if (ItemsControl.ContainerFromElement(compList,e.OriginalSource as DependencyObject) is ListBoxItem) OpenCompression();
            };
        }
        void OpenCompression() {
            var row=compList.SelectedItem as CompressionEntry;
            if (!machineCache || row==null) return;
            ShowInsights("Cache",row.Row.ThreadId);
            var item=compList.Items.Cast<CompressionEntry>().FirstOrDefault(c=>c.Row.Event.AtMs==row.Row.Event.AtMs);
            if (item!=null) {compList.SelectedItem=item;compList.ScrollIntoView(item);}
        }
        void HideInsights() {
            Win.El<Popup>("CMenu").IsOpen=false;
            insightTab=null;
            foreach(string name in new[]{"Cache","Forecast","Review","Alerts","Projects","Calendar","Attribution"}) {
                Ui.Active(Win.Btn(name+"Tab"),false);
                Win.El<Grid>(name).Visibility=Visibility.Collapsed;
            }
        }
        public void ShowInsights(string tab,string id) {
            HideInsights();
            accountTab=liveTab=false;
            foreach(string name in new[]{"Sessions","Account","Live"}) {
                Ui.Active(Win.Btn(name+"Tab"),false);
                Win.El<Grid>(name).Visibility=Visibility.Collapsed;
            }
            insightTab=tab;cacheId=id;analyzed=null;machineCache=false;
            reviewData=null;
            trendsKey=null;
            noticeRevision=-1;
            Ui.Active(Win.Btn(tab+"Tab"),true);
            Win.El<Grid>(tab).Visibility=Visibility.Visible;
            RenderInsights();
        }
        void RenderInsights() {
            if(data==null) return;
            if (insightTab=="Forecast") RenderForecast();
            else if (insightTab=="Cache") RenderCache();
            else if (insightTab=="Review") RenderReview();
            else if (insightTab=="Alerts") RenderNotices();
            else if (insightTab=="Attribution") RenderAttribution();
            else if (insightTab=="Projects" || insightTab=="Calendar") RenderTrends();
        }
        static StackPanel Metric(string title,string number,string color,string hint=null) {
            var cell=new StackPanel {VerticalAlignment=VerticalAlignment.Center,ToolTip=hint};
            cell.Children.Add(Ui.Label(title,12,"Quiet"));
            var n=Ui.Label(number,21,color);
            n.FontFamily=new FontFamily("Segoe UI Semibold, Microsoft YaHei UI");
            cell.Children.Add(n);
            return cell;
        }
        void RenderForecast() {
            Ui.Active(Win.Btn("ToggleBand"),taskEnabled);
            Win.Btn("ToggleBand").Content=taskEnabled?"✓  常驻任务栏":"开启任务栏显示";
            Win.Text("BandPosition").Text="任务栏显示    ·    "+(taskBand==null?"预览":taskBand.Placement);
            Win.Text("BandMetrics").Text=taskEnabled && taskBand!=null ? taskBand.Summary:"常驻条可独立显示，单击可收起或恢复仪表盘。";
            var predictions=Forecast.All(currentQuota,now);
            string key=(currentQuota==null?"":currentQuota.Source+currentQuota.Time)+"/"+data.BadLines+"/"+data.Unreadable+"/"+data.Quotas.Count+"/"+data.Scanning+
                string.Join("|",predictions.Select(f=>f.Minutes+"/"+f.Remaining+"/"+f.Reset+"/"+f.Status));
            string displayKey=key+busy+(access==AccountAccess.Online);
            if (displayKey==forecastKey) return;
            forecastKey=displayKey;
            var personal=Estimate(key);
            var cards=Win.El<StackPanel>("ForecastWindows");
            cards.Children.Clear();
            Win.Text("ForecastSource").Text=currentQuota==null?(access!=AccountAccess.Online?"离线监控  ·  等待本机日志中的额度快照":
                busy?"正在同步额度…":"暂无有效额度，可刷新重试"):
                currentQuota.Source+"  ·  "+Clock.Local(currentQuota.Time).ToString("MM/dd HH:mm:ss",Ui.En)+" 快照  ·  "+WarningText()+"按额度百分比变化推算，随新快照更新";
            for(int i=0;i<predictions.Length;i++) {
                var f=predictions[i];
                var w=currentQuota.Windows[i];
                var panel=new StackPanel();
                cards.Children.Add(new Border {Child=panel,Background=Ui.Color("Surface"),Padding=new Thickness(15,12,15,13),
                    Margin=new Thickness(0,0,4,10),CornerRadius=new CornerRadius(12)});
                var heading=new DockPanel();
                var flag=Ui.Label(f.Status,13,"Mint");
                if (f.EmptyAt.HasValue || f.Remaining==0) flag.Foreground=Ui.Hex("#FFBC67");
                else if (!f.Pace.HasValue) flag.Foreground=Ui.Color("Quiet");
                DockPanel.SetDock(flag,Dock.Right);heading.Children.Add(flag);
                var header=Ui.Label(w.Label()+"额度    ·    剩余 "+InsightText.Percent(f.Remaining)+"    ·    "+InsightText.Time(f.Reset)+" 重置",14,"Ink");
                header.FontWeight=FontWeights.SemiBold;
                heading.Children.Add(header);panel.Children.Add(heading);
                if(!data.Scanning) {
                    if(personal!=null && personal.Length<=i) panel.Children.Add(Ui.Label("回测暂不可用，请查看监控自检",12,"Amber"));
                    else DrawPersonal(panel,personal==null?null:personal[i]);
                }
                var tiles=new UniformGrid {Columns=4,Margin=new Thickness(0,10,0,8)};
                tiles.Children.Add(Metric("周期已过",InsightText.Percent(f.ElapsedPercent),"Blue"));
                tiles.Children.Add(Metric("额度已用",InsightText.Percent(100-f.Remaining),"Ink"));
                tiles.Children.Add(Metric("消耗倍速",InsightText.Pace(f),"Ink"));
                bool partial=f.Unit=="剩余时段";
                tiles.Children.Add(Metric(partial?"剩余时段预算":"建议每"+f.Unit+"预算",InsightText.Percent(f.Budget),"Mint",
                    partial?"剩余时间已不足一个预算单位，直接显示重置前可用的比例。":"按剩余时间平均分配，每"+f.Unit+"可消耗整个窗口额度的比例。"));
                panel.Children.Add(tiles);
                var track=new Grid {Height=12};
                track.Children.Add(new Border {CornerRadius=new CornerRadius(3),Background=Ui.Color("Stroke"),Height=6});
                var fill=new Border {Height=6,CornerRadius=new CornerRadius(3),Background=f.EmptyAt.HasValue?Ui.Hex("#FFBC67"):Ui.Color("Mint"),HorizontalAlignment=HorizontalAlignment.Left};
                var tick=new Border {Width=3,CornerRadius=new CornerRadius(1),Background=Ui.Color("Blue"),HorizontalAlignment=HorizontalAlignment.Left};
                track.Children.Add(fill);track.Children.Add(tick);
                if (!f.ElapsedPercent.HasValue) tick.Visibility=Visibility.Hidden;
                track.SizeChanged+=(s,e)=>{
                    fill.Width=e.NewSize.Width*(100-(f.Remaining??100))/100;
                    tick.Margin=new Thickness(Math.Max(0,e.NewSize.Width*(f.ElapsedPercent??0)/100-1.5),0,0,0);
                };
                track.ToolTip="色条为额度已用比例，蓝线为周期已过比例";
                panel.Children.Add(track);
                string scenario=f.EmptyAt.HasValue ? "照此速度约 "+InsightText.Time(f.EmptyAt.Value)+" 用完，早于重置 "+
                    ((f.Reset-f.EmptyAt.Value)/3600.0).ToString("0.#",Ui.En)+" 小时" :
                    f.ProjectedUsed.HasValue?"按此速度，重置时预计还剩 "+InsightText.Percent(100-f.ProjectedUsed):f.Status+"，暂不推算耗尽时间";
                var note=Ui.Label("周期均速    "+scenario+(f.Sensitive?"  ·  仅 1 个百分点的变化就可能改变结论":""),12,"Quiet");
                note.Margin=new Thickness(0,8,0,0);
                panel.Children.Add(note);
                if (!data.Scanning) DrawScenarios(panel,ScenarioReport.Compute(currentQuota,w,data.Quotas,now));
            }
        }
        void RenderCache() {
            var focus=FocusInfo.Resolve(data,now,routeId,cacheId??lockedId);
            var t=focus.Thread;
            var today=Clock.Local(now).Date;
            string id=machineCache?"*":t==null?null:t.Id;
            Win.Btn("FollowCache").IsEnabled=machineCache || cacheId!=null;
            Ui.Active(Win.Btn("AllComp"),machineCache);
            Win.Text("CacheTitle").Text=machineCache?"本机全部压缩历史":LiveText.Title(focus);
            Win.Text("CacheTitle").ToolTip=machineCache?null:id;
            Win.Text("CacheSource").Text=machineCache?"包含本机归档和子会话  ·  每次压缩只比较同一线程的相邻请求":
                (cacheId==null?focus.Source:"选定会话")+"  ·  仅当前线程，独立统计子会话"+
                (t==null?"":"  ·  "+t.Project+"  ·  "+t.Model+"  ·  "+id.Substring(Math.Max(0,id.Length-8)));
            if (analyzed==data && analyzedId==id && analyzedDay==today) return;
            bool same=analyzedId==id;
            analyzed=data; analyzedId=id; analyzedDay=today;
            var a=machineCache?Analysis.ForMachine(data):Analysis.Build(t)??new Analysis{All=new CacheTotals(),Recent=new CacheTotals()};
            var monday=Clock.Monday(today);
            var kpis=Win.El<UniformGrid>("CacheKpis");
            kpis.Children.Clear();
            Action<string,CacheTotals,string> rate=(heading,c,color)=>{
                kpis.Children.Add(Metric(heading,c==null?"—":InsightText.Percent(c.Hit),color,InsightText.Summary(c)));
            };
            rate(machineCache?"累计命中率":"会话命中率",a.All,"Mint");
            if (machineCache) kpis.Children.Add(Metric("有压缩的线程",a.History.Select(h=>h.ThreadId).Distinct().Count().ToString(Ui.En),"Ink"));
            else rate("本轮命中率",a.Turn,"Ink");
            rate("最近 20 次",a.Recent,"Ink");
            rate("今日全机",CacheTotals.From(data.Between(today,today.AddDays(1))),"Blue");
            rate("本周全机",CacheTotals.From(data.Between(monday,monday.AddDays(7))),"Blue");
            Win.Text("CacheBreakdown").Text="输入 "+Ui.Full(a.All.Input)+" Token    ·    "+Ui.Full(a.All.Requests)+" 次请求";
            Win.Text("CacheNumbers").Text="命中 "+Ui.Full(a.All.Cached)+"    ·    非缓存 "+Ui.Full(a.All.Uncached);
            var cols=Win.El<Grid>("CacheBar").ColumnDefinitions;
            double pct=Math.Min(100,a.All.Hit??0);
            cols[0].Width=new GridLength(pct,GridUnitType.Star);
            cols[1].Width=new GridLength(100-pct,GridUnitType.Star);
            var bars=Win.El<UniformGrid>("CacheTrail");
            bars.Children.Clear();
            Win.Text("TrailLabel").Text=a.Trail.Count==0?"暂无请求":"最近 "+a.Trail.Count+" 次的命中率    ·    右侧最新";
            bars.Columns=Math.Max(a.Trail.Count,1);
            for(int i=0;i<a.Trail.Count;i++) {
                var c=a.Trail[i];
                var cell=new Grid {Background=Brushes.Transparent,ToolTip="倒数第 "+(a.Trail.Count-i)+" 次    ·    "+
                    InsightText.Percent(c.Hit)+"\n"+InsightText.Summary(c)};
                cell.Children.Add(new Border {VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(2,2,0,0),
                    Margin=new Thickness(2,0,2,0),Height=Math.Min(42,Math.Max(2,42*(c.Hit??0)/100)),
                    Background=!c.Hit.HasValue?Ui.Color("Stroke"):c.Hit>=80?Ui.Color("Mint"):Ui.Color("Blue")});
                bars.Children.Add(cell);
            }
            var old=same?compList.SelectedItem as CompressionEntry:null;
            var entries=a.History.Select(r=>new CompressionEntry{Row=r,Owner=machineCache?data.Threads[r.ThreadId].Name:null}).ToList();
            Win.Text("CompressionCount").Text="压缩历史  ·  "+entries.Count+" 次";
            Win.Text("CacheEmpty").Visibility=entries.Count==0?Visibility.Visible:Visibility.Hidden;
            if (!same || !compList.Items.Cast<CompressionEntry>().Select(EntryKey).SequenceEqual(entries.Select(EntryKey))) {
                compList.ItemsSource=entries;
                compList.SelectedItem=(old==null?null:entries.FirstOrDefault(c=>c.Row.ThreadId==old.Row.ThreadId &&
                    c.Row.Event.AtMs==old.Row.Event.AtMs))??entries.FirstOrDefault();
            }
            SelectedCompression();
        }
        static string EntryKey(CompressionEntry c) {
            var r=c.Row;
            return string.Join("/",r.ThreadId,c.Owner,r.Event.AtMs,r.Event.DurationMs,r.Event.Trigger,r.Event.Before,r.Event.After,
                r.Before.Input,r.Before.Cached,r.Before.Requests,r.After.Input,r.After.Cached,r.After.Requests,
                r.FirstAfter==null?"":InsightText.Summary(r.FirstAfter));
        }
        void SelectedCompression() {
            var c=compList.SelectedItem as CompressionEntry;
            Win.Btn("RecoveryLink").Visibility=c!=null?Visibility.Visible:Visibility.Collapsed;
            Win.Btn("OpenComp").Visibility=machineCache && c!=null?Visibility.Visible:Visibility.Collapsed;
            if(c==null) {
                Win.Text("CompTitle").Text="等待压缩记录";
                Win.Text("CompDetail").Text="检测到压缩事件后在此展示前后快照、释放量和缓存变化。";
                Win.Text("CompNote").Text="普通请求的上下文变化不会被当作压缩。";
                return;
            }
            var row=c.Row;
            string kind=row.Event.Trigger==null?"上下文压缩":row.Event.Trigger=="manual"?"手动压缩":"自动压缩";
            string duration=row.Event.DurationMs>0?"  ·  耗时 "+(row.Event.DurationMs/1000.0).ToString("0.###",Ui.En)+" 秒":"";
            string impact=row.DeltaPoints.HasValue?"  ·  命中率变化 "+row.DeltaPoints.Value.ToString("+0.##;-0.##;0",Ui.En)+" 个百分点":"";
            Win.Text("CompTitle").Text=c.Stamp+"  ·  "+kind+duration+impact;
            Win.Text("CompDetail").Text="压缩前 "+row.Before.Requests+" 次  "+c.Earlier+"     →     压缩后 "+row.After.Requests+" 次  "+c.Later+
                "     ·     压缩后首次  "+(row.FirstAfter==null?"—":InsightText.Percent(row.FirstAfter.Hit));
            Win.Text("CompNote").Text="缓存输入 / 总输入    前  "+Ui.Full(row.Before.Cached)+" / "+Ui.Full(row.Before.Input)+
                "    ·    后  "+Ui.Full(row.After.Cached)+" / "+Ui.Full(row.After.Input)+"    ·    仅比较相邻请求，不能据此推断因果";
        }
    }
}
