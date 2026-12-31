using System;
using System.Linq;
using System.Globalization;

namespace Pulse {
    // Quality concerns the generation timing, not a statistical confidence
    // interval. Preserve both the numerator and denominator in TurnReading.
    internal sealed class SpeedSignal {
        public const int WindowSeconds=30;
        public const double Guard=300;
        public string Level="无", Reason, Source="waiting", Status, Mode="auto";
        public double? Value, Raw, Whole, Rolling, Coverage, Paired;
        public int Samples, Pending;
        public long? ElapsedMs;
        public long SampleAgeMs;
        public static bool Valid(string mode) {
            return mode=="auto" || mode=="raw" || mode=="rolling" || mode=="whole";
        }
        public static long Stamp(long now) {
            long ms=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return ms/1000==now?ms:now*1000;
        }
        public static SpeedSignal Read(ThreadStats thread,long at,string mode="auto",TurnReading turn=null) {
            var s=new SpeedSignal { Mode=Valid(mode)?mode:"auto" };
            var live=thread==null?new ThreadLive():thread.Live;
            var t=turn??live.Turn;
            s.Status=t==null?"等待数据":t.State(at/1000);
            if (t==null) {s.Reason="尚无本轮记录";return s;}
            s.Raw=t.Rate;
            s.Whole=t.Throughput(at);
            s.Pending=t.Pending;
            s.SampleAgeMs=t.SampleMs>0?Math.Max(0,at-t.SampleMs):-1;
            long end=t.Running?at:t.EndedMs;
            long length=end-t.StartedMs;
            if (t.HasStart && length>0) s.Coverage=100.0*t.ModelMs/length;
            if (t.Output>0) s.Paired=100.0*t.MeasuredOutput/t.Output;
            // Unlike the all-machine chart, the fallback window never includes
            // a previous turn or another worker, even in very short sessions.
            if (thread!=null && t.Running && t.StartedMs<=at && !t.Stale(at/1000)) {
                long sum=0;
                foreach (var e in thread.Recent) {
                    if (e.Ms<=at-WindowSeconds*1000 || e.Ms>at || e.Ms<t.StartedMs || e.Count.Output<=0 ||
                        (e.TurnId!=null && e.TurnId!=t.TurnId)) continue;
                    s.Samples++;sum+=e.Count.Output;
                }
                if (s.Samples>0) s.Rolling=sum/(double)WindowSeconds;
            }
            bool expired=t.Stale(at/1000);
            bool old=t.Running && s.SampleAgeMs>30000;
            bool sparse=t.HasStart && length>=30000 && s.Coverage<10;
            if (expired || t.StartedMs>at || t.SampleMs>at || t.EndedMs>at) {
                s.Reason=expired?"已超过 15 分钟无活动":"事件时间晚于采样时间";
                return s;
            }
            if (!t.HasStart || t.Output<=0 || t.SampleMs<=0 || length<100) {
                s.Reason=!t.HasStart?"缺少明确的开始时间":t.Output<=0?"等待本轮输出样本":"采样时间不足";
            } else if (!s.Raw.HasValue || s.Raw>Guard || sparse || s.Coverage>105 || s.Paired<70 || s.Paired>100 ||
                       old || t.ModelMs<500) {
                s.Level="低";
                s.Reason=!s.Raw.HasValue?"缺少可配对的生成计时":sparse?"生成计时不足整轮的 10%":
                    s.Raw>Guard?"原始估算超过 300 tok/s":s.Coverage>105?"计时超过整轮时长":
                    s.Paired<70 || s.Paired>100?"输出与计时配对不足或异常":old?"超过 30 秒没有新输出样本":"计时不足 0.5 秒";
                s.Value=s.Whole;
                if (s.Value.HasValue) s.Source="whole";
            } else if (t.Missing>0 || t.Fallbacks>0 || s.Paired<99.9 || t.ModelMs<2000 ||
                       s.Coverage<35 || s.Coverage>100 || (t.Running && s.SampleAgeMs>15000)) {
                s.Reason=t.Missing>0 || s.Paired<99.9?"有输出缺少配对计时":t.Fallbacks>0?"部分计时采用事件间隔":
                    t.ModelMs<2000?"计时不足 2 秒":s.Coverage<35?"生成计时占比较小":
                    s.Coverage>100?"计时略有偏差":"近期采样间隔较长";
                if (s.Samples>=2 && s.Rolling<=Guard && t.Running) {
                    s.Level="中";s.Value=s.Rolling;s.Source="rolling";
                } else {
                    s.Level="低";s.Value=s.Whole;
                    if (s.Value.HasValue) s.Source="whole";
                    s.Reason+=t.Running?"，滚动样本不足或过于集中":"，本轮已结束";
                }
            } else {
                s.Level="高";s.Reason="输出配对完整，计时与整轮时长相符";
                s.Source="raw";s.Value=s.Raw;
            }
            if (s.Source=="whole" && s.Value>Guard) {
                s.Value=null;s.Source="waiting";
                s.Reason+="，整轮读数也超出显示阈值";
            }
            if (s.Mode!="auto") {
                s.Source=s.Mode;
                s.Value=s.Mode=="raw"?s.Raw:s.Mode=="rolling"?s.Rolling:s.Whole;
            }
            // A blocking approval takes precedence over the tool requesting it.
            // Running asynchronous questions do not imply blocking the model.
            if (t.Running && t.Phase=="压缩上下文" && t.Pending==0) {
                // The marker is normally emitted after a compression. It does
                // not tell us when a still-running compression began.
                s.Source="waiting";s.Status="压缩后待采样";s.Value=null;
            }
            if (t.Running && (t.Phase=="等待确认" || t.Pending>0)) {
                bool wait=t.Phase=="等待确认";
                long start=wait?live.WaitAt:live.ToolSince;
                s.Source=wait?"wait":"tools";
                s.Status=wait?"等待确认":"工具执行中";
                s.ElapsedMs=start>=t.StartedMs && start>0 && start<=at?(long?)(at-start):null;
                s.Value=null;
            }
            return s;
        }
        public bool Timer {get{return Source=="tools" || Source=="wait";}}
        public string Time {
            get {
                if (!ElapsedMs.HasValue) return "—";
                long seconds=ElapsedMs.Value/1000;
                return seconds<3600?(seconds/60).ToString("00")+":"+(seconds%60).ToString("00"):
                    seconds/3600+"h"+(seconds/60%60).ToString("00")+"m";
            }
        }
        public string Caption {
            get {
                if (Timer) return Source=="tools"?"工具 ×"+Pending:"等待确认";
                if (Source=="waiting") return Status=="状态待确认" || Status=="压缩后待采样"?Status:"等待采样";
                return Source=="raw"?"生成估算":Source=="rolling"?"30s 吞吐":"整轮吞吐";
            }
        }
        public string Number {
            get {return Timer?Time:Value.HasValue?(Source=="raw"?"≈":"")+Ui.Speed(Value.Value):"—";}
        }
        public string Tone {get{return Source=="wait"?"Amber":Timer?"Blue":Level=="高"?"Mint":Level=="中"?"Blue":Level=="低"?"Amber":"Quiet";}}
        public string Note {
            get {
                string state=Timer?Caption+" "+Time+"  ·  ":"";
                return state+(Mode!="auto"?"手动  ·  ":"")+"生成计时可信度 "+Level+"  ·  "+Reason+
                    (Coverage.HasValue?"  ·  计时占比 "+Coverage.Value.ToString("0.#",CultureInfo.InvariantCulture)+"%":"");
            }
        }
    }
}
