using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Pulse {
    internal sealed class Notice {
        public string Id, ThreadId, TurnId, Title, Kind, Message;
        public long AtMs;
        public string ProjectId;
        public bool Anomaly {get{return ProjectId!=null;}}
        public bool Read, Quiet;
        public bool Budget {get{return Kind=="预算超支" || Kind=="额度提醒";}}
        public bool Important {get{return Kind!="已完成";}}
    }

    internal sealed class NoticeHub {
        readonly long started;
        readonly Dictionary<string,long> seen=new Dictionary<string,long>();
        readonly Dictionary<string,long> cycles=new Dictionary<string,long>();
        readonly Dictionary<string,BudgetState> budgets=new Dictionary<string,BudgetState>();
        readonly Dictionary<string,long> lastAlert=new Dictionary<string,long>();
        HashSet<string> elevated;
        Dictionary<string,Pressure> pressure;
        long checkedAt;
        sealed class BudgetState {
            internal bool Warned;
            internal long At,Reset,End;
        }
        readonly List<Notice> pending=new List<Notice>();
        public readonly List<Notice> Items=new List<Notice>();
        public bool Muted, BackgroundOnly=true;
        public PulseOptions Options=new PulseOptions();
        sealed class ThresholdState {
            internal long At,Reset;
            internal double Low;
        }
        readonly Dictionary<string,ThresholdState> levels=new Dictionary<string,ThresholdState>();
        internal void ObserveLimit(Quota q,long now,bool foreground) {
            if(q==null || q.Time>now/1000+5) return;
            foreach(var w in q.Windows) {
                if(w.Minutes<=0 || w.Reset<=now/1000 || q.Time<w.Reset-60L*w.Minutes) continue;
                string key=(q.Plan??"").ToLowerInvariant()+"/"+w.Minutes;
                ThresholdState state;
                if(!levels.TryGetValue(key,out state) || Math.Abs(w.Reset-state.Reset)>5) {
                    levels[key]=new ThresholdState{At=q.Time,Reset=w.Reset,Low=w.Remaining};continue;
                }
                if(q.Time<=state.At) continue;
                int crossed=new[]{5,10,20,50}.FirstOrDefault(n=>Options.Threshold(n) && state.Low>n && w.Remaining<=n);
                state.Low=Math.Min(state.Low,w.Remaining);state.At=q.Time;
                if(crossed==0 || q.Time*1000<=started || q.Time*1000<now-120000) continue;
                bool quiet=Muted || (foreground && BackgroundOnly);
                Enqueue(new Notice{Id="limit/"+key+"/"+w.Reset+"/"+crossed,Kind="额度提醒",AtMs=q.Time*1000,
                    Title=w.Label()+"额度低至 "+crossed+"%",Message="实际剩余 "+InsightText.Percent(w.Remaining)+
                    "，"+InsightText.Time(w.Reset)+" 重置",Quiet=quiet,Read=quiet},now);
            }
            if(Items.Count>100) Items.RemoveRange(100,Items.Count-100);
            pending.RemoveAll(n=>!Items.Contains(n));
        }
        public int Revision;
        public string Delivery;
        long due, next;
        public NoticeHub(long at) {started=at;}
        internal void DiscardSource() {
            Items.Clear();seen.Clear();cycles.Clear();levels.Clear();budgets.Clear();lastAlert.Clear();
            elevated=null;pressure=null;pending.Clear();checkedAt=0;Revision++;
        }
        public int Unread {get{return Items.Count(x=>!x.Read);}}
        public Notice Highlight {get{return Items.FirstOrDefault(x=>x.Important && !x.Read)??Items.FirstOrDefault(x=>!x.Read);}}
        public void Settings(bool mute,bool background) {
            Muted=mute; BackgroundOnly=background;
            if (mute || background) pending.Clear();
            Revision++;
        }
        public void Acknowledge(Notice item=null) {
            foreach (var n in Items) if (item==null || n==item) n.Read=true;
            pending.RemoveAll(x=>x.Read);Revision++;
        }
        // Startup uses an absolute lower bound, not a replay of the last state.
        // Keep event time in the key for successive approvals in the same turn.
        void Add(ThreadStats thread,TurnReading turn,long at,string kind,string text,long now,bool foreground) {
            if (at<=started || at<now-120000 || at>now+5000) return;
            string key=thread.Id+"/"+(turn.TurnId??turn.StartedMs.ToString())+"/"+kind+"/"+at;
            if (seen.ContainsKey(key)) return;
            seen[key]=at;
            bool quiet=Muted || (foreground && BackgroundOnly);
            var n=new Notice {Id=key,ThreadId=thread.Id,TurnId=turn.TurnId,AtMs=at,Title=thread.Name,
                Kind=kind,Message=text,Read=quiet,Quiet=quiet};
            Enqueue(n,now);
        }
        void Enqueue(Notice n,long now) {
            Items.Insert(0,n);Revision++;
            if (!n.Quiet) {
                if (pending.Count==0) due=Math.Max(now+1800,next);
                pending.Add(n);
            }
        }
        // An overrun observed on startup is visible on the forecast card.
        // Only a new crossing should interrupt the user.
        public void ObserveBudget(ScenarioReport row,string plan,long now,bool foreground) {
            if (row==null || !row.Spent.HasValue || !row.Budget.HasValue || row.BudgetEnd<=now/1000 ||
                row.At>now/1000+5 || row.At<now/1000-120) return;
            string key=(plan??"").ToLowerInvariant()+"/"+row.Minutes;
            BudgetState prior;
            if (!budgets.TryGetValue(key,out prior) || Math.Abs(row.Reset-prior.Reset)>5 || Math.Abs(row.BudgetEnd-prior.End)>5) {
                budgets[key]=new BudgetState {At=row.At,End=row.BudgetEnd,Reset=row.Reset,Warned=row.Over};
                return;
            }
            if (row.At<=prior.At) return;
            prior.At=row.At;
            if (!row.Over || prior.Warned || row.At*1000<=started) return;
            prior.Warned=true;
            bool quiet=Muted || (foreground && BackgroundOnly);
            var limit=new Limit {Minutes=row.Minutes};
            var item=new Notice {Id="budget/"+key+"/"+prior.End,Kind="预算超支",AtMs=row.At*1000,
                Title=limit.Label()+"额度  ·  "+(row.Unit=="日"?"当日":"本小时")+"预算",
                Message="已用 "+InsightText.Percent(row.Spent)+"，预算 "+InsightText.Percent(row.Budget)+
                    "（"+Clock.Local(row.BudgetStart).ToString("HH:mm",Ui.En)+" 起）",Read=quiet,Quiet=quiet};
            Enqueue(item,now);
            if (Items.Count>100) Items.RemoveRange(100,Items.Count-100);
            pending.RemoveAll(n=>!Items.Contains(n));
        }
        internal void ObservePressure(List<Pressure> checks,long now,string foregroundId,bool appFront) {
            if (now<=checkedAt) return;
            var high=new HashSet<string>();
            foreach (var p in checks.Where(x=>x.Alert)) {
                high.Add(p.ProjectId);
                long last;
                Pressure prior;
                bool changed=pressure==null || !pressure.TryGetValue(p.ProjectId,out prior) ||
                    p.LatestMs>prior.LatestMs || p.Recent.Count.Requests>prior.Recent.Count.Requests ||
                    p.Recent.Uncached>prior.Recent.Uncached;
                if (elevated==null || elevated.Contains(p.ProjectId) || p.LatestMs<=started ||
                    !changed || p.LatestMs<now-120000 || p.LatestMs>now ||
                    (lastAlert.TryGetValue(p.ProjectId,out last) && now-last<Options.Cooldown*60000L)) continue;
                lastAlert[p.ProjectId]=now;
                bool quiet=Muted || (appFront && BackgroundOnly && (foregroundId==null || foregroundId==p.Root));
                var item=new Notice {AtMs=now,Id="usage/"+p.ProjectId+"/"+now,ProjectId=p.ProjectId,
                    ThreadId=p.Root,Kind=p.Kind,Title="项目用量  ·  "+p.Kind,
                    Message=p.Detail,Read=quiet,Quiet=quiet};
                Enqueue(item,now);
            }
            pressure=checks.ToDictionary(p=>p.ProjectId);elevated=high;checkedAt=now;
            if (Items.Count>100) Items.RemoveRange(100,Items.Count-100);
            pending.RemoveAll(n=>!Items.Contains(n));
        }
        public void Observe(Snapshot snap,long now,string foregroundId,bool appFront) {
            if (snap==null || snap.Scanning) return;
            foreach (var key in seen.Where(k=>k.Value<now-130000).Select(k=>k.Key).ToList()) seen.Remove(key);
            int before=Revision;
            foreach (var t in snap.Threads.Values) {
                if (t.Id!=t.Root || t.Archived || t.Model=="codex-auto-review") continue;
                bool visible=appFront && (foregroundId==null || foregroundId==t.Id);
                var live=t.Live;
                var r=live.Turn;
                if (r==null || !r.HasStart) continue;
                // A short task may already have been replaced at the next scan.
                foreach (var trace in t.Traces) {
                    var done=trace.Reading;
                    if (done.Running) continue;
                    if (done.EndedMs<now-120000 || done.EndedMs<=started) continue;
                    if (trace.Model=="codex-auto-review") continue;
                    Add(t,done,done.EndedMs,done.FailureKind??done.Phase,"用时 "+Math.Max(0,(done.EndedMs-done.StartedMs)/1000)+
                        " 秒  ·  "+done.Responses+" 次请求",now,visible);
                }
                if (!live.Active(now/1000)) continue;
                if (r.Phase=="等待确认" && live.WaitAt>0)
                    Add(t,r,live.WaitAt,"等待确认","收到明确的权限、审批或输入请求",now,visible);
                if (live.QuestionAt>0)
                    Add(t,r,live.QuestionAt,"需要答复","会话发来问题，任务仍可继续",now,visible);
                if (!live.HasContext || live.Percent<80) continue;
                long cycle=t.Compressions.Count==0?0:t.Compressions.Max(c=>c.AtMs);
                long prior;
                if (cycles.TryGetValue(t.Id,out prior) && prior==cycle) continue;
                var growth=ContextAnalysis.Build(snap,t).Forecast;
                if (!growth.Warn) continue;
                cycles[t.Id]=cycle;
                Add(t,r,live.ContextAt,"快要压缩","上下文已用 "+LiveText.Percent(live)+
                    (growth.Requests.HasValue?(growth.Requests==0?"  ·  已到估计区间":"  ·  估计还可请求 "+growth.Requests+" 次"):""),now,visible);
            }
            foreach(var n in Items.Where(x=>!x.Read && (x.Kind=="等待确认" || x.Kind=="快要压缩" || x.Kind=="需要答复"))) {
                ThreadStats t;
                if (!snap.Threads.TryGetValue(n.ThreadId,out t)) continue;
                var live=t.Live;
                if (n.Kind=="快要压缩" ? t.Compressions.Any(c=>c.AtMs>=n.AtMs) :
                    live.Turn==null || !live.Turn.Running || live.Turn.TurnId!=n.TurnId ||
                    (n.Kind=="等待确认" && live.WaitAt!=n.AtMs)) {
                    n.Read=true;Revision++;
                }
            }
            if (Revision!=before) {
                Items.Sort((a,b)=>b.AtMs.CompareTo(a.AtMs));
                if (Items.Count>100) Items.RemoveRange(100,Items.Count-100);
            }
            pending.RemoveAll(n=>n.Read || !Items.Contains(n));
        }
        public List<Notice> Take(long now,string foregroundId,bool appFront) {
            if (pending.Count==0 || due>now) return null;
            var batch=pending.Where(x=>!x.Read && now-x.AtMs<=120000 && !Muted &&
                !(BackgroundOnly && appFront && (x.Budget || foregroundId==null || x.ThreadId==foregroundId)))
                .OrderByDescending(x=>x.Important).ThenByDescending(x=>x.AtMs).ToList();
            pending.Clear();
            if (batch.Count==0) return null;
            next=now+8000;
            return batch;
        }
    }

    internal static class DesktopLink {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
        public static bool InFront() {
            try {
                uint id;
                GetWindowThreadProcessId(GetForegroundWindow(),out id);
                using(var p=Process.GetProcessById((int)id)) {
                    var name=p.ProcessName;
                    return name.Equals("Codex",StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase);
                }
            } catch(Exception) {return false;}
        }
        public static string UriFor(string id) {
            Guid uid;
            return Guid.TryParseExact(id,"D",out uid)?"codex://threads/"+uid.ToString("D"):null;
        }
        public static bool Open(string id) {
            var url=UriFor(id);
            if (url==null) return false;
            try {
                using(var reg=Registry.ClassesRoot.OpenSubKey("codex"))
                    if (reg==null || reg.GetValue("URL Protocol")==null) return false;
                using(Process.Start(new ProcessStartInfo(url){UseShellExecute=true})) {}
                return true;
            } catch(Exception) { return false; }
        }
    }
}
