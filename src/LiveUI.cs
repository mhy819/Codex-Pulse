using System;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;

namespace Pulse {
    internal static class LiveText {
        public static string Title(FocusInfo f) {
            return f.Thread!=null ? f.Thread.Name : f.Requested!=null?"未找到对应的本机记录":"暂无本机会话";
        }
        public static string At(long ms) {
            return ms<=0?"—":Clock.Local(ms/1000).ToString("HH:mm:ss",Ui.En);
        }
        public static string Percent(ThreadLive l) {
            return l.HasContext ? l.Percent.Value.ToString("0.0",Ui.En)+"%":"—";
        }
        public static Brush Tint(string state) {
            switch (state) {
                case "等待确认": case "状态待确认": return Ui.Hex("#FFBC67");
                case "失败": case "已中断": case "连接失败": case "额度耗尽": case "请求限速": return Ui.Hex("#FF938A");
                case "生成中": return Ui.Color("Mint");
                case "处理中": case "工具执行中": case "压缩上下文": return Ui.Color("Blue");
                default: return Ui.Color("Quiet");
            }
        }
        public static Brush ContextTint(ThreadLive l) {
            return l.Percent>=85 ? Ui.Hex("#FFBC67"):Ui.Color("Blue");
        }
        public static string Rate(TurnReading t) {
            return t!=null && t.Rate.HasValue?"≈"+Ui.Speed(t.Rate.Value):"—";
        }
        public static string Generation(TurnReading t) {
            if (t==null) return "暂无本轮计时";
            if (!t.Rate.HasValue)
                return t.Responses==0?"等待首个输出样本":"没有可配对的生成计时  ·  已记录输出 "+Ui.Full(t.Output)+" Token";
            return "生成估算  "+Ui.Full(t.MeasuredOutput)+" 输出 Token  /  "+(t.ModelMs/1000.0).ToString("0.000",Ui.En)+
                " 秒  "+Rate(t)+" tok/s  ·  "+At(t.SampleMs)+" 采样"+
                (t.SparseTiming?"  ·  生成计时占比不足 10%，建议参考总吞吐":"");
        }
        public static string Samples(TurnReading t) {
            if (t==null) return "";
            return "本轮输出 "+Ui.Full(t.Output)+" Token  ·  "+t.Responses+" 次请求  ·  "+t.Pending+" 个工具待返回"+
                (t.Missing>0?"  ·  "+t.Missing+" 次缺计时，未纳入估算":"")+
                (t.Fallbacks>0?"  ·  "+t.Fallbacks+" 段按事件间隔估算":"");
        }
        public static string Context(ThreadLive l) {
            if (!l.HasContext) return l.Compactions>0?"压缩后等待新快照":"等待有效的上下文快照";
            return "上下文  "+Ui.Full(l.Context)+" / "+Ui.Full(l.Window)+"  ·  已用 "+Percent(l)+"  ·  剩余 "+
                Ui.Full(Math.Max(0,l.Window-l.Context))+"  ·  "+At(l.ContextAt)+" "+l.ContextSource;
        }
    }

    internal sealed partial class Widget {
        string desktop, selected;
        bool readingRoute;
        async void ReadRoute() {
            readingRoute=true;
            try {
                string folder=LogRoot;
                var route=await Task.Run(()=>DesktopRoute.Read(folder));
                if (route==desktop || quitting || folder!=LogRoot) return;
                desktop=route;
                UpdateDisplays(Clock.Now);
            } finally { readingRoute=false; }
        }
        void SelectThread(string id) {
            selected=id; Save();
            RenderFocus(Clock.Now);
        }
        void RenderFocus(long now) {
            var focus=FocusInfo.Resolve(data,now,desktop,selected);
            var thread=focus.Thread;
            var live=thread==null ? new ThreadLive() : thread.Live;
            var t=live.Turn;
            int count=data.Threads.Values.Count(x=>!x.Archived && x.Id==x.Root && x.Live.Active(now));
            string state=thread==null?"等待数据":live.Status(now);
            string label=thread==null && data.Scanning?"正在识别会话…":LiveText.Title(focus);
            Win.Text("FocusTitle").Text=label;
            var usage=thread==null?null:thread.Between(DateTime.MinValue,DateTime.MaxValue);
            Win.Btn("CacheLink").Content=thread==null?"压缩与缓存  ›":"压缩 "+thread.Compressions.Count+" 次   ·   缓存命中 "+Ui.Rate(usage)+"  ›";
            Win.Text("FocusTitle").ToolTip=label+(thread==null?"":"\n"+thread.Id+"\n"+thread.Project+" · "+thread.Model);
            Win.Text("FocusSource").Text=focus.Source;
            Win.Text("FocusSource").ToolTip="优先跟随 Codex 桌面保存的本地会话，无法读取时显示最近活跃的主会话。\n点击实时会话可手动锁定。";
            Win.Text("FocusState").Text=state+(thread==null?"":"  ·  "+
                (string.IsNullOrWhiteSpace(thread.Project) || thread.Project==label?"":thread.Project+"  ·  ")+(thread.Model??"Codex"));
            Win.Text("FocusState").Foreground=Win.Text("MiniState").Foreground=LiveText.Tint(state);
            Win.Text("MiniState").Text=state;
            Win.Btn("LiveSessions").Content="实时会话  "+count+"  ›";
            var signal=SpeedSignal.Read(thread,SpeedSignal.Stamp(now),smart.Mode);
            if (signal.Status=="压缩后待采样") {
                Win.Text("MiniState").Text=focus.Source;
                Win.Text("FocusState").Text=signal.Status;
            }
            string description=signal.Note+"\n"+LiveText.Generation(t)+"\n"+LiveText.Samples(t);
            Win.Text("GenLabel").Text=signal.Timer?signal.Caption+(signal.Source=="tools"?" · 最长":""):
                signal.Caption+(signal.Source=="waiting"?"":(smart.Mode=="auto"?" · 计时":" · 手动 ")+signal.Level);
            Win.Text("GenSpeed").Foreground=signal.Tone=="Mint"?Accent:Ui.Color(signal.Tone);
            Win.Text("GenSpeed").Text=signal.Number;
            Win.Text("GenUnit").Text=signal.Timer?(signal.Source=="wait"?"去确认 ›":"已用"):signal.Value.HasValue?"tok/s":"";
            Win.Text("GenSpeed").FontSize=signal.Number.Length>6?19:22;
            double? avg=signal.Whole;
            Win.Text("ThreadThroughput").Text=(signal.Source=="whole" && signal.Coverage.HasValue?
                "生成计时占比 "+signal.Coverage.Value.ToString("0.#",Ui.En)+"%":
                "本轮吞吐  "+(avg.HasValue?Ui.Speed(avg.Value):"—")+" tok/s")+"   ·   近 "+seconds+" 秒  "+
                (thread==null?"—":Ui.Speed(Snapshot.Speed(thread.Recent,now,seconds)))+" tok/s";
            if (signal.Timer) Win.Text("MiniState").Text=focus.Source;
            Win.Text("MiniGen").Text=signal.Timer?(signal.Source=="tools"?"最长用时":signal.Source=="wait"?"需要操作":"处理中"):signal.Value.HasValue?
                (smart.Mode=="auto"?"计时":"手动 · ")+signal.Level+" · tok/s":"等待新样本";
            Win.Text("MiniGen").Foreground=signal.Tone=="Mint"?Accent:Ui.Color(signal.Tone);
            Win.Text("MiniSpan").Text=signal.Caption;
            Win.Text("MiniSpeed").Text=signal.Number;
            Win.Text("MiniSpeed").Foreground=signal.Tone=="Mint"?Accent:Ui.Color(signal.Tone);
            Win.Btn("MiniLive").Content=signal.Source=="wait"?"去确认 ›":count+" 活跃  ›";
            Win.El<StackPanel>("GenerationBlock").ToolTip=description+
                (signal.Source=="wait"?"\n点击返回需要确认的 Codex 会话。":"\n生成估算含推理、回复及工具参数。右键切换速度，单击查看复盘。");
            Win.Text("MiniSpeed").ToolTip=description;
            Win.Text("ContextPct").Text=LiveText.Percent(live);
            Win.Text("MiniContext").Text="上下文 "+LiveText.Percent(live);
            Win.Text("ContextSize").Text=live.HasContext ? Ui.Short(live.Context)+" / "+Ui.Short(live.Window)+" Token":"等待上下文快照";
            Win.Text("ContextPct").Foreground=Win.Text("MiniContext").Foreground=
                Win.El<Border>("ContextFill").Background=LiveText.ContextTint(live);
            Win.El<StackPanel>("ContextBlock").ToolTip=LiveText.Context(live)+"\n单击查看增长趋势、预计压缩位置和缓存恢复记录。";
            var cols=Win.El<Grid>("ContextBar").ColumnDefinitions;
            double pct=Math.Min(100,live.Percent??0);
            cols[0].Width=new GridLength(pct,GridUnitType.Star);
            cols[1].Width=new GridLength(100-pct,GridUnitType.Star);
        }
    }

    internal sealed class LiveEntry : INotifyPropertyChanged {
        public ThreadStats Data { get; private set; }
        public string Title { get; private set; }
        public string State { get; private set; }
        public string Subtitle { get {
            string id=Data.Id;
            return (Data.Id==Data.Root?"":"子会话 · ")+(Data.Project??"本地")+" / "+(Data.Model??"Codex")+" · "+id.Substring(Math.Max(0,id.Length-8));
        } }
        public SpeedSignal Signal {get;private set;}
        public string Rate { get {return Signal.Timer?Signal.Time:
            (Signal.Source=="whole"?"整轮 ":Signal.Source=="rolling"?"30s ":"")+Signal.Number;} }
        public Brush SignalTint {get{return Ui.Color(Signal.Tone);}}
        public string Speed { get; private set; }
        public string Time { get; private set; }
        public string Percentage { get { return LiveText.Percent(Data.Live); } }
        public Brush Tint { get { return LiveText.Tint(State); } }
        public Brush ContextTint { get { return LiveText.ContextTint(Data.Live); } }
        public string Tip { get { return Data.Name+"\n"+Data.Id+"\n"+Signal.Note+"\n"+LiveText.Generation(Data.Live.Turn)+"\n"+LiveText.Context(Data.Live); } }
        public event PropertyChangedEventHandler PropertyChanged;
        public void Change(ThreadStats t,ThreadStats focus,long stamp,int span) {
            string speed=Ui.Speed(Snapshot.Speed(t.Recent,stamp,span));
            string title=(focus==t?"●  ":"")+t.Name;
            string state=t.Live.Status(stamp);
            var date=Clock.Local(t.Live.Activity/1000);
            string when=date.Date==Clock.Local(stamp).Date?date.ToString("HH:mm:ss",Ui.En):date.ToString("MM/dd HH:mm",Ui.En);
            var next=SpeedSignal.Read(t,SpeedSignal.Stamp(stamp));
            if (Data==t && Speed==speed && Title==title && State==state && Time==when &&
                Signal.Source==next.Source && Signal.Number==next.Number && Signal.Note==next.Note) return;
            Signal=next;
            Data=t; Speed=speed; State=state; Title=title; Time=when;
            if (PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs(""));
        }
    }

    internal sealed partial class Inspector {
        string routeId, lockedId;
        ListBox liveList;
        bool liveTab, withChildren, onlyRunning, changingLive;
        List<LiveEntry> liveEntries=new List<LiveEntry>();
        void PrepareLive(Action<string> onSelect) {
            liveList=Win.El<ListBox>("LiveRows");
            Win.Btn("LiveTab").Click+=(s,e)=>ShowLive();
            Win.Btn("LiveSplit").Click+=(s,e)=>{withChildren=!withChildren; RenderLive();};
            Win.Btn("RunningOnly").Click+=(s,e)=>{onlyRunning=!onlyRunning; RenderLive();};
            Win.Btn("LockThread").Click+=(s,e)=>{
                var row=liveList.SelectedItem as LiveEntry;
                if (row==null) return;
                lockedId=row.Data.Id;
                if (onSelect!=null) onSelect(lockedId);
                RenderLive();
            };
            Win.Btn("FollowDesktop").Click+=(s,e)=>{
                lockedId=null;
                if (onSelect!=null) onSelect(null);
                RenderLive(true);
            };
            liveList.SelectionChanged+=(s,e)=>{ if (!changingLive) SelectedLive(); };
        }
        public void ShowLive() {
            HideInsights();
            liveTab=true; accountTab=false;
            Ui.Active(Win.Btn("SessionsTab"),false);
            Ui.Active(Win.Btn("AccountTab"),false);
            Ui.Active(Win.Btn("LiveTab"),true);
            Win.El<Grid>("Account").Visibility=Win.El<Grid>("Sessions").Visibility=Visibility.Collapsed;
            Win.El<Grid>("Live").Visibility=Visibility.Visible;
            RenderLive(true);
        }
        public void SelectLive(string id) {
            onlyRunning=false;
            ThreadStats t;
            if (data!=null && data.Threads.TryGetValue(id,out t) && t.Id!=t.Root) withChildren=true;
            RenderLive();
            var row=liveEntries.FirstOrDefault(x=>x.Data.Id==id);
            if (row!=null) {liveList.SelectedItem=row;liveList.ScrollIntoView(row);}
        }
        void RenderLive(bool reset=false) {
            if (data==null) return;
            var focus=FocusInfo.Resolve(data,now,routeId,lockedId);
            var included=data.Threads.Values.Where(t=>!t.Archived && (withChildren || t.Id==t.Root) && t.Live.Turn!=null).ToList();
            int active=included.Count(t=>t.Live.Active(now));
            if (focus.Thread!=null && !included.Contains(focus.Thread)) included.Add(focus.Thread);
            var rows=included.Where(x=>!onlyRunning || (x.Live.Active(now) && !x.Archived))
                .OrderByDescending(x=>x.Live.Active(now) && !x.Archived).ThenByDescending(x=>x==focus.Thread)
                .ThenByDescending(x=>x.Live.Activity).ThenBy(x=>x.Id).ToList();
            Ui.Active(Win.Btn("LiveSplit"),withChildren);
            Ui.Active(Win.Btn("RunningOnly"),onlyRunning);
            Win.Btn("FollowDesktop").IsEnabled=!string.IsNullOrEmpty(lockedId);
            Win.Text("LiveSummary").Text=active+" 个"+(withChildren?"线程":"主会话")+"运行中"+(data.Scanning?"  ·  正在索引":"");
            Win.Text("Following").Text=focus.Source+"  ·  "+LiveText.Title(focus);
            Win.Text("LiveRateHeader").Text=seconds+" 秒吞吐";
            Win.Text("LiveEmpty").Visibility=rows.Count==0?Visibility.Visible:Visibility.Hidden;
            Win.Text("LiveFoot").Text="● 当前监控  ·  ≈ 生成估算，30s 或整轮为输出吞吐（tok/s）  ·  工具显示最长等待，15 分钟无活动转为待确认";
            var old=liveList.SelectedItem as LiveEntry;
            bool changed=!rows.Select(r=>r.Id).SequenceEqual(liveEntries.Select(e=>e.Data.Id));
            changingLive=true;
            if (changed) liveEntries=rows.Select(r=>new LiveEntry()).ToList();
            for (int i=0;i<rows.Count;i++) liveEntries[i].Change(rows[i],focus.Thread,now,seconds);
            if (changed) liveList.ItemsSource=liveEntries;
            if (changed || reset) {
                liveList.SelectedItem=(reset || old==null?null:liveEntries.FirstOrDefault(r=>r.Data.Id==old.Data.Id))
                    ??liveEntries.FirstOrDefault(r=>r.Data==focus.Thread)??liveEntries.FirstOrDefault();
                if (reset && liveList.SelectedItem!=null) liveList.ScrollIntoView(liveList.SelectedItem);
            }
            changingLive=false;
            SelectedLive();
        }
        void SelectedLive() {
            var row=liveList.SelectedItem as LiveEntry;
            bool locked=row!=null && row.Data.Id==lockedId;
            Win.Btn("LockThread").IsEnabled=row!=null && !locked;
            Win.Btn("LiveCache").IsEnabled=row!=null;
            Win.Btn("LiveReview").IsEnabled=row!=null;
            Win.Btn("LockThread").Content=locked?"已锁定":"锁定到桌面";
            var live=row!=null ? row.Data.Live : null;
            var turn=live==null ? null : live.Turn;
            Win.Text("LiveSelection").Text=row==null?"选择一条会话查看实时数据":row.Data.Name+"   ·   "+row.State;
            Win.Text("LiveGeneration").Text=row==null?"":LiveText.Generation(turn);
            Win.Text("LiveContext").Text=row==null?"":LiveText.Context(live);
            Win.Text("LiveNote").Text=row==null?"":row.Signal.Note+(turn==null?"":"   ·   输出 "+Ui.Full(turn.Output)+"  /  "+turn.Responses+" 次请求");
            Win.Text("LiveNote").ToolTip=Win.Text("LiveNote").Text+"\n"+LiveText.Samples(turn);
        }
    }
}
