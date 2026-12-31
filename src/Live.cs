using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    public class TimeSlice {
        public long Start, End;
    }

    // A turn can have many model responses and many simultaneous tools.
    // Only the measured prefix is published. An item still awaiting its usage
    // record must not dilute the previous reading.
    public class TurnReading {
        public string TurnId, Phase, FailureKind;
        public long StartedMs, UpdatedMs, SampleMs, EndedMs;
        public long Output, MeasuredOutput, ModelMs, Responses;
        public int Calls, Fallbacks, Missing, Pending;
        public bool HasStart;
        public double? Throughput(long asOfMs) {
            long elapsed=(Running?asOfMs:EndedMs)-StartedMs;
            if (!HasStart || elapsed<100 || Stale(asOfMs/1000)) return null;
            return Output*1000.0/elapsed;
        }
        public double? Rate {
            get {
                if (ModelMs<100 || MeasuredOutput<=0) return null;
                double rate=1000.0*MeasuredOutput/ModelMs;
                return rate>100000 ? null : (double?)rate;
            }
        }
        public TurnReading Copy() { return (TurnReading)MemberwiseClone(); }
        public bool Running { get { return EndedMs==0 && StartedMs>0; } }
        public bool SparseTiming {
            get {
                long elapsed=(EndedMs>0?EndedMs:SampleMs)-StartedMs;
                return HasStart && elapsed>=30000 && Rate.HasValue && ModelMs<elapsed*.1;
            }
        }
        public bool Stale(long now) { return Running && now-UpdatedMs/1000>=900; }
        public string State(long now) {
            if (Stale(now)) return "状态待确认";
            if (Running && Phase=="生成中" && now-UpdatedMs/1000>=20) return "处理中";
            return FailureKind??Phase??"暂无状态";
        }
    }

    public class LiveTrack {
        public TurnReading Turn;
        public TurnTrace Trace;
        public List<TurnTrace> Finished=new List<TurnTrace>();
        public List<int> ToolSteps=new List<int>();
        public long WaitAt, QuestionAt;
        public string WaitCall;
        public List<TurnReading> Previous = new List<TurnReading>();
        public long Window, Context, ContextAt, Activity, LastBoundary, LastOrdinal=-1, InvalidWindows;
        public string ContextSource;
        public int Compactions;
        public CompressionHistory History=new CompressionHistory();
        public List<TimeSlice> Intervals = new List<TimeSlice>();
        public List<string> OpenCalls = new List<string>();
        public HashSet<string> Counted = new HashSet<string>();
        public long UnionMs, SettledMs;
        public int Unmeasured;
        public bool ExplicitWait;

        public static long Ms(string iso) {
            DateTimeOffset dt;
            return DateTimeOffset.TryParse(iso,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out dt)
                ? dt.ToUnixTimeMilliseconds() : 0;
        }
        void Start(string id,long at,bool explicitStart) {
            if (Turn!=null && id!=null && Turn.TurnId==id) return;
            if (Turn!=null && Turn.EndedMs>0) {
                Previous.Insert(0,Turn.Copy());
                if (Previous.Count>6) Previous.RemoveAt(Previous.Count-1);
            }
            Turn=new TurnReading { TurnId=id,HasStart=explicitStart,StartedMs=at,UpdatedMs=at,Phase="处理中" };
            Trace=new TurnTrace();
            ToolSteps.Clear(); WaitAt=QuestionAt=0; WaitCall=null;
            Intervals.Clear(); OpenCalls.Clear(); Counted.Clear();
            UnionMs=SettledMs=0; InvalidWindows=0; Unmeasured=0;
            LastBoundary=explicitStart?at:0;
            ExplicitWait=false;
        }
        void Step(long t,string phase) {
            Activity=Math.Max(Activity,t);
            if (Turn==null || Turn.EndedMs!=0) return;
            Turn.UpdatedMs=Math.Max(Turn.UpdatedMs,t);
            Turn.Pending=OpenCalls.Count;
            Turn.Phase=ExplicitWait?"等待确认":Turn.Pending>0?"工具执行中":phase;
        }
        void Stop(long t,string state) {
            if (Turn==null) return;
            Turn.Phase=state;
            Turn.UpdatedMs=Turn.EndedMs=t; Turn.Pending=0;
            Activity=t; ExplicitWait=false;
            if (Trace!=null && Turn.HasStart) {
                Trace.Reading=Turn.Copy();
                Trace.Seal();
                Finished.Add(Trace);
            }
            Trace=null; ToolSteps.Clear(); WaitAt=0; WaitCall=null;
            OpenCalls.Clear(); Intervals.Clear(); Counted.Clear();
        }
        // Only classify explicit error codes. Never store the error message:
        // it can include sensitive command or network details.
        static string ErrorCode(Map payload) {
            Map error=payload.Obj("error")??payload;
            object info=error.Get("codex_error_info")??error.Get("codexErrorInfo");
            var fields=info as Map;
            string code=fields==null?info as string:fields.Keys.FirstOrDefault();
            return (code??"").Replace("_","").ToLowerInvariant();
        }
        void Fail(long at,Map payload) {
            switch (ErrorCode(payload)) {
                case "httpconnectionfailed":case "responsestreamconnectionfailed":
                case "responsestreamdisconnected": Turn.FailureKind="连接失败";break;
                case "usagelimitexceeded":Turn.FailureKind="额度耗尽";break;
                case "ratelimitexceeded":Turn.FailureKind="请求限速";break;
            }
            Stop(at,"失败");
        }
        void Union(long a,long b,string name) {
            // Keep a sorted, disjoint set. Appends normally touch just the tail.
            if (a<=0 || b<=a || b-a>600000) return;
            if (Trace!=null) Trace.Add(a,b,PhaseSpan.Model,name);
            int k=Intervals.Count;
            while (k>0 && Intervals[k-1].Start>b) k--;
            while (k>0 && Intervals[k-1].End>=a) {
                var prev=Intervals[--k];
                a=Math.Min(a,prev.Start); b=Math.Max(b,prev.End);
                UnionMs-=prev.End-prev.Start;
                Intervals.RemoveAt(k);
            }
            Intervals.Insert(k,new TimeSlice {Start=a,End=b});
            UnionMs+=b-a;
        }
        internal static long Created(Map p) {
            var meta=p.Obj("internal_chat_message_metadata_passthrough");
            object val=meta.Get("create_time");
            decimal ts;
            if(val is decimal) ts=(decimal)val;
            else if(val==null || !decimal.TryParse(val is double?((double)val).ToString("R",CultureInfo.InvariantCulture):
                Convert.ToString(val,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out ts)) return 0;
            if(ts<=0 || ts>=253402300800m) return 0;
            return (long)Math.Round(ts*1000m,MidpointRounding.ToEven);
        }
        void SetContext(long amount,long at,string source) {
            if (at<ContextAt) return;
            ContextAt=at; Context=amount; ContextSource=source;
        }
        internal void Observe(Map record,long at) {
            Map p=record.Obj("payload");
            string type=record.Str("type"), kind=p.Str("type");
            if (type!="response_item" && type!="event_msg" && type!="token_usage_record" &&
                type!="turn_context" && type!="compacted") return;
            long ordinal=record.Num("ordinal",-1);
            if (ordinal>=0) LastOrdinal=ordinal;
            string tid=p.Str("turn_id")??p.Obj("internal_chat_message_metadata_passthrough").Str("turn_id");
            if (type=="event_msg" && (kind=="task_started" || kind=="turn_started")) {
                Start(tid,at,true);
                long next=p.Num("model_context_window");
                History.Begin(next!=Window?next:0);
                if (next>0 && next!=Window) { Window=next; SetContext(0,at,null); }
                Step(at,"处理中");
                return;
            }
            if (type=="turn_context") {
                if (Trace!=null && (tid==null || tid==Turn.TurnId)) {
                    Trace.Model=TurnTrace.Label(p.Str("model"))??Trace.Model;
                    Trace.Effort=TurnTrace.Label(p.Str("effort")??p.Str("reasoning_effort"))??Trace.Effort;
                }
                return;
            }
            if (type=="token_usage_record") {
                if (Turn==null || (tid!=null && Turn.TurnId!=tid)) Start(tid,at,false);
                if (Trace!=null && Trace.Model==null) Trace.Model=TurnTrace.Label(p.Str("model"));
                long amount=p.Obj("usage").Num("total_tokens");
                if (amount>0) SetContext(amount,at,"请求记录");
                Step(at,"处理中");
                return;
            }
            if (tid!=null && Turn!=null && Turn.TurnId!=null && tid!=Turn.TurnId) return;
            bool completion=type=="event_msg" && kind=="item_completed" && p.Obj("item").Str("type")=="ContextCompaction";
            if (completion || type=="compacted" || (type=="event_msg" && kind=="context_compacted")) {
                long start=p.Num("started_at_ms"),end=p.Num("completed_at_ms");
                if (Trace!=null && start>0 && end>start)
                    Trace.Add(start,end,PhaseSpan.Compact,"ContextCompaction");
                if (History.Mark(record,at,Window,completion?"item":type)) {
                    Compactions++;
                    History.Events.Last().Model=Trace==null?null:Trace.Model;
                    if (History.Pending) SetContext(0,at,null);
                    Step(at,"压缩上下文");
                }
                return;
            }
            if (type=="event_msg" && kind=="token_count") {
                Map info=p.Obj("info");
                long capacity=info.Num("model_context_window");
                if (capacity>0) Window=capacity;
                long used=info.Obj("last_token_usage").Num("total_tokens");
                History.Snapshot(used,at);
                if (used>0) SetContext(used,at,"上下文快照");
                return;
            }
            if (Turn==null || !Turn.Running) return;
            if (type=="event_msg") {
                bool completed=kind=="task_complete" || kind=="turn_complete";
                bool cancelled=kind=="turn_aborted" || kind=="task_cancelled" || kind=="turn_cancelled";
                // New clients can also include duration_ms on aborted turns.
                // Keep that value separate from elapsed wall time and status.
                if (Trace!=null && (completed || cancelled || kind=="turn_failed")) {
                    long first=p.Num("time_to_first_token_ms",-1), duration=p.Num("duration_ms",-1);
                    if (first>=0) Trace.FirstMs=first;
                    if (duration>=0) Trace.ReportedMs=duration;
                }
                if (completed) {
                    string status=p.Str("status");
                    if (p.Get("error")!=null || status=="failed") Fail(at,p);
                    else Stop(at,status=="interrupted" || status=="cancelled"?"已中断":"已完成");
                } else if (cancelled) Stop(at,"已中断");
                else if (kind=="turn_failed") Fail(at,p);
                else if (kind=="error") {
                    string code=ErrorCode(p);
                    if (!object.Equals(p.Get("will_retry"),true) && !object.Equals(p.Get("willRetry"),true) &&
                        code!="threadrollbackfailed" && code!="activeturnnotsteerable") Fail(at,p);
                }
                else if (kind=="exec_approval_request" || kind=="apply_patch_approval_request" ||
                         kind=="request_user_input" || kind=="request_permissions") {
                    ExplicitWait=true; WaitAt=at; WaitCall=p.Str("call_id"); Step(at,"等待确认");
                } else if (kind=="approval_resolved" || kind=="user_input_response" || kind=="permissions_response") {
                    if (WaitCall==null || p.Str("call_id")==null || p.Str("call_id")==WaitCall) {
                        ExplicitWait=false; WaitAt=0; WaitCall=null; Step(at,"处理中");
                    }
                } else if (kind=="item_completed") {
                    string item=p.Obj("item").Str("type");
                    long a=p.Num("started_at_ms"),b=p.Num("completed_at_ms");
                    if (item=="AgentMessage" || item=="Reasoning") {
                        if (a>0 && b>a && b-a<=600000) Union(a,b,item);
                        else if (b!=a || a<=0) InvalidWindows++;
                        if (b>0 && b<=at+5000) LastBoundary=Math.Max(LastBoundary,b);
                        Step(at,"生成中");
                    }
                }
            }
            if (type!="response_item") return;
            string call=p.Str("call_id");
            if (kind=="function_call" || kind=="custom_tool_call") {
                if (call!=null && OpenCalls.Contains(call)) return;
                Turn.Calls++;
                long a=Created(p);
                if (a<=0 || a>=at || at-a>600000 || a<Turn.StartedMs-1000) {
                    a=LastBoundary;
                    // Never bridge a tool execution to estimate its own output.
                    if (a>0 && a<at && at-a<=600000 && OpenCalls.Count==0) Turn.Fallbacks++;
                    else { a=0; Unmeasured++; }
                }
                if (a>0) Union(a,at,"ToolArguments");
                LastBoundary=at;
                string name=TurnTrace.Label(p.Str("name"))??"tool";
                ToolSteps.Add(Trace==null?-1:Trace.Add(at,0,PhaseSpan.Tool,name));
                OpenCalls.Add(call??"");
                if (name=="request_user_input_async") QuestionAt=at;
                if (name=="request_user_input" || name=="request_permissions") {
                    ExplicitWait=true; WaitAt=at; WaitCall=call;
                }
                Step(at,"工具执行中");
            } else if (kind=="function_call_output" || kind=="custom_tool_call_output") {
                int pos=OpenCalls.IndexOf(call??"");
                if (pos<0 && OpenCalls.Count==1 && (call==null || OpenCalls[0]=="")) pos=0;
                if (pos>=0) {
                    if (Trace!=null && ToolSteps[pos]>=0) Trace.Steps[ToolSteps[pos]].End=at;
                    ToolSteps.RemoveAt(pos);OpenCalls.RemoveAt(pos);
                }
                if (WaitCall==call || (WaitCall==null && pos>=0 && OpenCalls.Count==0)) {
                    ExplicitWait=false; WaitAt=0; WaitCall=null;
                }
                LastBoundary=at;
                Step(at,"处理中");
            }
        }
        internal bool ReplaceMirror(string oldKey,string newKey,long at) {
            if (Turn==null || !Counted.Remove(oldKey)) return false;
            Counted.Add(newKey);
            Turn.SampleMs=at;
            return true;
        }
        internal void Count(Sample s,long at) {
            if (Turn==null || !Turn.Running || !Counted.Add(s.Key)) return;
            Turn.Output+=s.Count.Output;
            Turn.Responses++;
            // Compaction can emit a billed response with no generation timestamps.
            // Exclude both sides of incomplete pairs; keep the full ledger intact.
            long elapsed=UnionMs-SettledMs;
            if (s.Count.Output>0) {
                if (elapsed<=0 || InvalidWindows>0 || Unmeasured>0) Turn.Missing++;
                else {
                    Turn.ModelMs+=elapsed;
                    s.MeasureMs=elapsed;
                    Turn.MeasuredOutput+=s.Count.Output;
                }
            }
            SettledMs=UnionMs; Turn.SampleMs=at;
            Unmeasured=0; InvalidWindows=0;
            Step(at,"处理中");
        }
        public ThreadLive Freeze() {
            long since=Trace==null?0:ToolSteps.Where(i=>i>=0 && i<Trace.Steps.Count)
                .Select(i=>Trace.Steps[i].Start).DefaultIfEmpty(0).Min();
            return new ThreadLive { Turn=Turn==null?null:Turn.Copy(),Previous=Previous.Select(t=>t.Copy()).ToList(),
                WaitAt=WaitAt,QuestionAt=QuestionAt,ToolSince=since,
                Activity=Activity, Context=Context,Window=Window,ContextAt=ContextAt,ContextSource=ContextSource,
                Compactions=Compactions,LastOrdinal=LastOrdinal };
        }
    }

    public class ThreadLive {
        public long WaitAt, QuestionAt, ToolSince;
        public TurnReading Turn;
        public List<TurnReading> Previous;
        public long Activity,Context,Window,ContextAt,LastOrdinal;
        public int Compactions;
        public string ContextSource;
        public bool HasContext { get { return Context>0 && Window>0 && ContextSource!=null; } }
        public double? Percent { get { return HasContext ? (double?)(100.0*Context/Window) : null; } }
        public bool Active(long now) { return Turn!=null && Turn.Running && !Turn.Stale(now); }
        public string Status(long now) { return Turn==null?"无运行记录":Turn.State(now); }
    }

    public class FocusInfo {
        public ThreadStats Thread;
        public string Source;
        public string Requested;
        public static FocusInfo Resolve(Snapshot s,long now,string desktop,string pinned) {
            ThreadStats t;
            if (!string.IsNullOrEmpty(pinned)) {
                s.Threads.TryGetValue(pinned,out t);
                return new FocusInfo { Thread=t,Source=t==null?"锁定未找到":"已锁定",Requested=pinned };
            }
            if (!string.IsNullOrEmpty(desktop)) {
                s.Threads.TryGetValue(desktop,out t);
                return new FocusInfo { Thread=t,Source=t==null?"桌面未匹配":"桌面跟随",Requested=desktop };
            }
            t=s.Threads.Values.Where(x=>x.Id==x.Root && x.Live.Activity>0 && !x.Archived)
                .OrderByDescending(x=>x.Live.Active(now)).ThenByDescending(x=>x.Live.Activity).FirstOrDefault();
            return new FocusInfo { Thread=t,Source=t==null?"暂无会话":"最近活跃",Requested=null };
        }
    }
}
