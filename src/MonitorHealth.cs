using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Pulse {
    internal sealed class ResourceMeter {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint GetActiveProcessorCount(ushort group);
        internal static int SystemCount() {
            try {
                uint all=GetActiveProcessorCount(0xffff);
                if(all>0) return (int)all;
            } catch(EntryPointNotFoundException) {} catch(DllNotFoundException) {}
            return Environment.ProcessorCount;
        }
        readonly Stopwatch watch=Stopwatch.StartNew();
        double at,cpu;
        internal double? Percent;
        internal double Working,Private;
        internal readonly int Logical=SystemCount();
        internal double? CorePercent;
        public ResourceMeter() {Read();}
        internal void Read() {
            using(var process=Process.GetCurrentProcess()) {
                double elapsed=watch.Elapsed.TotalSeconds;
                double seconds=process.TotalProcessorTime.TotalSeconds;
                Working=Math.Round(process.WorkingSet64/1048576.0,2);
                Private=Math.Round(process.PrivateMemorySize64/1048576.0,2);
                if(at>0 && elapsed-at<3) return;
                if(at>0) {
                    double load=100*(seconds-cpu)/(elapsed-at);
                    CorePercent=Math.Round(load,3);
                    Percent=Math.Round(load/Math.Max(1,Logical),3);
                }
                at=elapsed;cpu=seconds;
            }
        }
    }
    internal sealed class HealthLine {
        public string Name,State,Detail;
        public bool Warn;
    }
    // Safe for diagnostics export: no project paths, names, session IDs,
    // prompt/response data, tool parameters, account details, or credentials.
    internal sealed class MonitorHealth {
        public string Version,Mode;
        public long At,LastScanMs,LastIncrementMs,LastIncrementAt,StartupMs;
        public int Files,Target,Errors,BadLines,Duplicates,FromCache,Reads,LastRead,Changes,Incremental,Invalid,Pruned,WriteErrors;
        public int TickSeconds,DiscoverySeconds,Watchers,QuerySeconds,LogicalProcessors,Incomplete;
        public bool Matched,Offline,Paused,Scanning;
        public double? CpuPercent,CorePercent;
        public double WorkingMB,PrivateMB;
        public string Position;
        public Traffic Traffic;
        public List<HealthLine> Checks=new List<HealthLine>();
        internal void Line(string key,string state,string detail,bool warn=false) {
            Checks.Add(new HealthLine{Name=key,State=state,Detail=detail,Warn=warn});
        }
        internal static MonitorHealth Build(Snapshot s,Quota q,Account account,FocusInfo focus,long now,
            UsageIndex index,Traffic traffic,ResourceMeter meter,bool offline,string home,string position,
            Cadence pace=null,int watchers=0,bool scanning=false,string failure=null,bool querying=false,string mode="auto") {
            meter.Read();
            var h=new MonitorHealth{
                Version=typeof(MonitorHealth).Assembly.GetName().Version.ToString(),At=now,
                Files=s.Files,Target=s.Target,Errors=s.Unreadable,BadLines=s.BadLines,Duplicates=s.Duplicates,
                Matched=focus!=null && focus.Thread!=null,Offline=offline,Paused=pace!=null && pace.Paused,
                Mode=pace==null?"本地报告":pace.Name,TickSeconds=pace==null || pace.Paused?0:pace.Seconds,DiscoverySeconds=pace==null || pace.Paused?0:pace.Discovery,
                QuerySeconds=pace==null || offline || pace.Paused?0:pace.Query,Watchers=watchers,LogicalProcessors=meter.Logical,
                CpuPercent=meter.Percent,CorePercent=meter.CorePercent,WorkingMB=meter.Working,PrivateMB=meter.Private,Position=position,Traffic=traffic,
                Scanning=scanning || s.Scanning
            };
            if(index!=null) {
                h.StartupMs=index.StartupMs;h.FromCache=index.WarmReads;h.Reads=index.DiskReads;h.LastRead=index.LastRead;
                h.Incomplete=index.Incomplete;
                h.LastScanMs=index.LastMs;h.LastIncrementMs=index.LastIncrementMs;h.LastIncrementAt=index.LastIncrementAt;
                h.Changes=index.Changes;h.Incremental=index.Incremental;h.Invalid=index.Invalid;h.Pruned=index.Pruned;h.WriteErrors=index.WriteErrors;
            }
            var thread=h.Matched?focus.Thread:null;
            bool dir=Directory.Exists(Path.Combine(home,"sessions")) || Directory.Exists(Path.Combine(home,"archived_sessions"));
            bool error=failure!=null || s.Unreadable+s.BadLines>0;
            h.Line("会话日志",failure!=null?"索引失败":!dir?"目录缺失":h.Scanning?"正在扫描":error?"部分异常":s.Files==0?"等待会话":"可读取",
                failure??(!dir?"检查日志位置，或先完成一次本地对话":
                    s.Files+" 份文件   ·   "+s.Unreadable+" 份不可读   ·   "+s.BadLines+" 行异常   ·   "+s.Duplicates+" 条重复"+
                    (h.Incomplete==0?"":"   ·   "+h.Incomplete+" 份待写完")),!dir || error);
            string status=thread==null?"等待匹配":thread.Live.Active(now)?"会话活跃":"暂无新事件";
            h.Line("当前会话",focus==null?"暂无会话":focus.Source,status+
                (thread!=null && thread.Live.Activity>0?"   ·   最新活动 "+InsightText.Time(thread.Live.Activity/1000):""),!h.Matched);
            string source=offline?"仅本机":querying?"正在查询":account==null?"等待同步":account.Error==null?"连接正常":"查询失败";
            string remote=offline?"未发起新的账户查询，使用本地记录或最近快照":account==null?"等待 Codex 只读接口响应":
                account.Error??account.DaysError??("额度已同步   ·   "+account.Days.Count+" 天用量");
            bool cli=AccountClient.Available(now);
            h.Line("账户接口",source,(cli?"已找到 CLI":"未找到 CLI")+"   ·   "+remote,
                !offline && (!cli || account!=null && (account.Error!=null || account.DaysError!=null)));
            var forecasts=Forecast.All(q,now);
            bool expired=q!=null && q.Windows.Any(w=>w.Expired(now));
            bool old=forecasts.Any(f=>f.Stale) || (q!=null && now-q.Time>600);
            bool invalid=q!=null && (q.Time>now+5 || q.Windows.Any(w=>w.Reset<=0 || w.Minutes<=0 || q.Time<w.Reset-w.Minutes*60L));
            h.Line("额度快照",q==null?"暂无快照":expired?"等待重置后数据":invalid?"周期异常":old?"更新较早":"有效",
                q==null?"需产生额度记录或允许账户同步":q.Source+"   ·   "+InsightText.Time(q.Time)+"   ·   "+q.Windows.Count+" 个窗口",
                q==null || expired || invalid || old);
            var signal=SpeedSignal.Read(thread,SpeedSignal.Stamp(now),mode);
            h.Line("速度可信度",signal.Level,signal.Reason??signal.Status,signal.Level=="低");
            if(pace!=null) {
                h.Line("任务栏",position==null?"已关闭":"定位状态",position??"在外观中开启常驻条",
                    position!=null && (position.Contains("遮挡") || position.Contains("失败")));
                h.Line("后台更新",h.Mode,pace.Paused?"暂停采集，解锁或唤醒后补扫":
                    "刷新 "+pace.Seconds+" 秒   ·   复查 "+pace.Discovery+" 秒   ·   "+watchers+" 个监听目录"+
                    (offline?"":"   ·   账户 "+pace.Query/60+" 分钟"),watchers==0 && dir);
            }
            h.Line("本地索引",h.WriteErrors>0?"写入失败":h.Invalid>0?"已回读日志":"正常",
                "缓存命中 "+h.FromCache+"   ·   损坏 "+h.Invalid+"   ·   清理 "+h.Pruned+"   ·   写入失败 "+h.WriteErrors,h.WriteErrors>0);
            h.Line("模型调用",traffic.ModelRequests==0?"只读":"需检查",
                "生成请求 "+traffic.ModelRequests+"   ·   拦截 "+traffic.Blocked+"   ·   "+(traffic.ModelTokens.HasValue?"0":"未知")+" Token",
                traffic.ModelRequests!=0 || traffic.Blocked>0);
            return h;
        }
    }

    // Diagnostic readback is local to the Windows login session, on demand.
    // A probe never wakes the indexer or schedules an online refresh.
    internal sealed class StatusProbe : IDisposable {
        const int Capacity=32768;
        readonly EventWaitHandle request,ready;
        readonly MemoryMappedFile shared;
        readonly RegisteredWaitHandle listener;
        bool stopped;
        public StatusProbe(string suffix,System.Windows.Threading.Dispatcher dispatcher,Func<MonitorHealth> read) {
            var prefix=@"Local\CodexPulse-Health-"+suffix;
            request=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"-request");
            ready=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"-ready");
            shared=MemoryMappedFile.CreateNew(prefix,Capacity);
            listener=ThreadPool.RegisterWaitForSingleObject(request,(s,b)=>{
                if(dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(new Action(()=>{
                    if(stopped) return;
                    try {
                        byte[] bytes=Encoding.UTF8.GetBytes(Json.Codec.Serialize(read()));
                        if(bytes.Length>Capacity-4) return;
                        using(var view=shared.CreateViewAccessor()) {
                            view.Write(0,bytes.Length);view.WriteArray(4,bytes,0,bytes.Length);
                        }
                        ready.Set();
                    } catch(Exception e) {Ui.Log("状态读取失败 "+e.GetType().Name);}
                }));
            },null,Timeout.Infinite,false);
        }
        public static string Read(string suffix) {
            var prefix=@"Local\CodexPulse-Health-"+suffix;
            using(var mutex=new Mutex(false,prefix+"-read")) {
                try {if(!mutex.WaitOne(5000)) throw new TimeoutException("诊断通道忙");} catch(AbandonedMutexException){}
                try {
                    using(var request=EventWaitHandle.OpenExisting(prefix+"-request"))
                    using(var ready=EventWaitHandle.OpenExisting(prefix+"-ready"))
                    using(var shared=MemoryMappedFile.OpenExisting(prefix,MemoryMappedFileRights.Read)) {
                        ready.Reset();request.Set();
                        if(!ready.WaitOne(5000)) throw new TimeoutException("运行中的 Pulse 未回应");
                        using(var view=shared.CreateViewAccessor(0,Capacity,MemoryMappedFileAccess.Read)) {
                            int count=view.ReadInt32(0);
                            if(count<=0 || count>Capacity-4) throw new InvalidDataException();
                            var bytes=new byte[count];view.ReadArray(4,bytes,0,count);
                            return Encoding.UTF8.GetString(bytes);
                        }
                    }
                } finally {mutex.ReleaseMutex();}
            }
        }
        public void Dispose() {
            stopped=true;listener.Unregister(null);ready.Dispose();request.Dispose();shared.Dispose();
        }
    }
}
