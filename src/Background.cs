using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace Pulse {
    internal sealed partial class Widget {
        readonly bool forceLocal;
        bool offline {get{return forceLocal || prefs.Offline || prefs.CustomRoot!=null;}}
        internal PulseOptions prefs=new PulseOptions();
        readonly ResourceMeter meter=new ResourceMeter();
        readonly ReadOnlyRpc traffic=new ReadOnlyRpc(null,Path.Combine(Locations.Data,"reads-"+Locations.Key(Locations.Home)+".json"));
        readonly HashSet<string> changedFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        volatile Cadence pace=Cadence.Choose(new PulseOptions(),true,false,false,true);
        long routeAt,latestWrite,nextWatch,queryAt;
        bool suspended,locked,watchingLive;
        volatile bool watchFailed;
        int wakeQueued;
        StatusProbe probe;
        string LogRoot {get{return prefs.Root();}}
        internal MonitorHealth Health() {
            long now=Clock.Now;
            return MonitorHealth.Build(data,Quota.Newer(remote,data.LocalQuota),account,FocusInfo.Resolve(data,now,desktop,selected),now,
                index,traffic.Snapshot(),meter,offline,LogRoot,bandEnabled && band!=null?band.Placement:null,
                pace,watchers.Count,scanning,failure,busy,smart.Mode);
        }
        static bool OnBattery() {
            try {return Forms.SystemInformation.PowerStatus.PowerLineStatus==Forms.PowerLineStatus.Offline;}
            catch(Exception){return false;}
        }
        void Tune(long now) {
            bool active=firstScan || now-latestWrite<90 || (inspector!=null && inspector.Win.IsVisible) ||
                (data.Recent.Count>0 && data.Recent.Any(s=>now-s.At<90)) ||
                data.Threads.Values.Any(t=>!t.Archived && t.Live.Active(now) && now-t.Live.Activity/1000<=90);
            var previous=pace;
            pace=Cadence.Choose(prefs,active,OnBattery(),locked || suspended,watchingLive);
            if(timer.Interval.TotalSeconds!=pace.Seconds) timer.Interval=TimeSpan.FromSeconds(pace.Seconds);
            if(queryAt!=0 && nextQuery!=0 && previous.Query!=pace.Query) nextQuery=queryAt+pace.Query;
            if(band!=null) {band.CheckSeconds=pace.Bar;band.Anchor=prefs.Placement;}
        }
        void Signal(string path,bool reset=false) {
            lock(changedFiles) {
                if(reset) {watchFailed=true;changedFiles.Clear();}
                if(path!=null && changedFiles.Count<128) changedFiles.Add(path);
                else Interlocked.Exchange(ref dirty,1);
            }
            var prior=pace;
            if(prior.Paused || !prior.Idle || Interlocked.Exchange(ref wakeQueued,1)!=0) return;
            if(!Win.Dispatcher.HasShutdownStarted) Win.Dispatcher.BeginInvoke(new Action(()=>{
                Interlocked.Exchange(ref wakeQueued,0);
                if(!quitting && !locked && !suspended && pace.Idle) {
                    latestWrite=Clock.Now;Tick();
                }
            }));
        }
        void Watch() {
            foreach(var old in watchers) old.Dispose();
            watchers.Clear();
            watchingLive=false;
            nextWatch=Clock.Now+60;
            lock(changedFiles) {changedFiles.Clear();watchFailed=false;}
            foreach(string folder in new[]{"sessions","archived_sessions"}) {
                FileSystemWatcher watcher=null;
                try {
                    string path=Path.Combine(LogRoot,folder);
                    if(!Directory.Exists(path)) continue;
                    watcher=new FileSystemWatcher(path,"*.jsonl*");
                    watcher.IncludeSubdirectories=true;
                    watcher.NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName|NotifyFilters.DirectoryName;
                    watcher.Changed+=(s,e)=>Signal(e.FullPath);
                    watcher.Created+=(s,e)=>Signal(null);
                    watcher.Deleted+=(s,e)=>Signal(null);
                    watcher.Renamed+=(s,e)=>Signal(null);
                    watcher.Error+=(s,e)=>Signal(null,true);
                    watcher.EnableRaisingEvents=true;
                    watchers.Add(watcher);
                    if(folder=="sessions") watchingLive=true;
                } catch(Exception) {if(watcher!=null) watcher.Dispose();}
            }
            Interlocked.Exchange(ref dirty,1);
        }
        void Discover(long now) {
            if(scanning) return;
            if(watchFailed || (now>=nextWatch && watchers.Count!=new[]{"sessions","archived_sessions"}.Count(
                   d=>Directory.Exists(Path.Combine(LogRoot,d))))) Watch();
            if(now>=nextWatch) nextWatch=now+60;
            string[] paths;
            lock(changedFiles) {
                bool all=Interlocked.Exchange(ref dirty,0)!=0 || now<scanned || now-scanned>=pace.Discovery || failure!=null;
                if(!all && changedFiles.Count==0) return;
                if(changedFiles.Count>0) latestWrite=now;
                paths=all?null:changedFiles.ToArray();
                changedFiles.Clear();
                if(all) scanned=now;
            }
            index.Workers=pace.Workers;index.Maintain=prefs.Maintain;
            scanning=true;Scan(paths);
        }
        void PrepareBackground() {
            alerts.Options=prefs;
            if(prefs.CustomRoot!=null) remote=null;
            index=new UsageIndex(LogRoot,Locations.Data);
            Watch();
            try {
                SystemEvents.SessionSwitch+=SessionSwitched;
                SystemEvents.PowerModeChanged+=PowerChanged;
                SystemEvents.TimeChanged+=ClockChanged;
            } catch(Exception ex){Ui.Log("电源或会话事件不可用 "+ex.GetType().Name);}
            try {probe=new StatusProbe(Locations.Key(Locations.Home),Win.Dispatcher,Health);}
            catch(Exception ex){Ui.Log("本机自检通道不可用 "+ex.GetType().Name);}
        }
        void StopBackground() {
            SystemEvents.SessionSwitch-=SessionSwitched;
            SystemEvents.PowerModeChanged-=PowerChanged;
            SystemEvents.TimeChanged-=ClockChanged;
            if(probe!=null) probe.Dispose();
        }
        void Recheck(Action update) {
            if(Win.Dispatcher.HasShutdownStarted) return;
            Win.Dispatcher.BeginInvoke(new Action(()=>{
                if(quitting) return;
                update();
                if(!suspended && !locked) {
                    latestWrite=Clock.Now;routeAt=0;
                    Interlocked.Exchange(ref dirty,1);
                    if(band!=null) band.Enable(bandEnabled);
                }
                Tick();
            }));
        }
        void SessionSwitched(object sender,SessionSwitchEventArgs e) {
            if(e.Reason==SessionSwitchReason.SessionLock) Recheck(()=>locked=true);
            if(e.Reason==SessionSwitchReason.SessionUnlock) Recheck(()=>locked=false);
        }
        void PowerChanged(object sender,PowerModeChangedEventArgs e) {
            Recheck(()=>{
                if(e.Mode==PowerModes.Suspend) suspended=true;
                else if(e.Mode==PowerModes.Resume) suspended=false;
            });
        }
        void ClockChanged(object sender,EventArgs e) {
            Recheck(()=>{queryAt=0;nextQuery=0;lastCheck=0;TimeZoneInfo.ClearCachedData();});
        }
        void BeginDisplay() {
            if(!prefs.StartHidden) Show();
            else new WindowInteropHelper(Win).EnsureHandle();
        }
        string Reindex(bool changeRoot=false) {
            if(scanning) return "正在扫描，请在扫描结束后重试";
            if(changeRoot) {
                selected=desktop=null;
                remote=null;account=null;budgetQuota=null;budgetRows=new ScenarioReport[0];
                limitsKey=null;barKey=null;routeAt=0;
                index=new UsageIndex(LogRoot,Locations.Data);
                Watch();
            } else index=index.Rebuild(Locations.Data);
            firstScan=true;
            data=new Snapshot{Scanning=true};failure=null;
            Interlocked.Exchange(ref dirty,1);Tick();
            return changeRoot?"已切换本机日志目录":"正在重建本地索引，原始日志保持不变";
        }
    }
}
