using System;
using System.Windows;
using System.Windows.Media;
using System.IO;
using System.Linq;

namespace Pulse {
    internal sealed partial class Widget {
        SettingsCenter center;
        Brush Accent { get {return Ui.Color(prefs.Accent=="blue"?"Blue":prefs.Accent=="violet"?"Violet":
            prefs.Accent=="amber"?"Amber":"Mint");} }
        void Colors() {
            Win.Text("Speed").Foreground=Accent;
            foreach(string name in new[]{"ReviewLink","LiveSessions","MiniLive"}) Win.Btn(name).Foreground=Accent;
            flatWidth=0;barKey=limitsKey=null;
        }
        internal Draft CopySettings() {
            bool startup=LoginStart.Enabled();
            return new Draft(prefs,smart){Top=Win.Topmost,Band=bandEnabled,Span=seconds,Muted=alerts.Muted,
                Background=alerts.BackgroundOnly,Forced=forceLocal,Login=startup,WasLogin=startup};
        }
        void OpenSettings(int page) {
            if(center!=null) {center.Win.Activate();center.Go(page);return;}
            center=new SettingsCenter(CopySettings(),Health,AcceptSettings,()=>Reindex(),page);
            center.Win.Topmost=Win.Topmost;
            try {center.Win.ShowDialog();}
            finally {center=null;}
        }
        void Persist(PulseOptions p,SmartSettings view,bool top,int span,string thread,bool bar,bool muted,bool background) {
            Directory.CreateDirectory(Locations.Data);
            var body=Json.Codec.Serialize(new {x=(int)Math.Round(Win.Left),y=(int)Math.Round(Win.Top),pinned=top,
                mini=flyout.Mini,smart=view,preferences=p,seconds=span,selected=thread,taskbar=bar,muted=muted,backgroundOnly=background});
            string tmp=settings+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(tmp,body);
                if(File.Exists(settings)) File.Replace(tmp,settings,null);
                else File.Move(tmp,settings);
            } finally {if(File.Exists(tmp)) File.Delete(tmp);}
        }
        string ApplyShortcut(SmartSettings proposed) {
            var previous=smart;
            smart=proposed;Shortcut();
            if(!rejected) return null;
            int code=keyError;
            proposed.Shortcut=true;smart=previous;Shortcut();
            return (code==1409?"快捷键已被占用":"快捷键注册失败（"+code+"）")+
                (hot?"，已恢复原组合。请选择其他组合。":"，请选择其他组合或关闭快捷键。");
        }
        internal string AcceptSettings(Draft edit) {
            bool switched=!String.Equals(edit.Options.Root(),LogRoot,StringComparison.OrdinalIgnoreCase);
            if(switched && scanning) return "正在读取原目录，请在本次扫描完成后保存。";
            if(switched && edit.Options.CustomRoot!=null && !new[]{"sessions","archived_sessions"}.Any(
                sub=>Directory.Exists(Path.Combine(edit.Options.Root(),sub)))) return "目录已不可用，请重新选择。";
            var previous=smart;
            bool wasOffline=offline;
            bool keyChanged=previous.Shortcut!=edit.Smart.Shortcut || previous.ShortcutName()!=edit.Smart.ShortcutName();
            if(keyChanged) {
                string error=ApplyShortcut(edit.Smart);
                if(error!=null) return error;
            }
            bool changedLogin=false;
            try {
                if(edit.WasLogin!=edit.Login) {LoginStart.Change(edit.Login);changedLogin=true;}
                Persist(edit.Options,edit.Smart,edit.Top,edit.Span,switched?null:selected,edit.Band,edit.Muted,edit.Background);
            } catch(Exception ex) {
                smart=previous;if(keyChanged) Shortcut();
                if(changedLogin) LoginStart.Change(edit.WasLogin);
                return "保存失败 · "+ex.Message;
            }
            smart=edit.Smart;prefs=edit.Options;seconds=edit.Span;
            alerts.Options=prefs;
            if(alerts.Muted!=edit.Muted || alerts.BackgroundOnly!=edit.Background) alerts.Settings(edit.Muted,edit.Background);
            if(inspector!=null) inspector.SetRules(prefs);
            if(previous.Monitor!=smart.Monitor) {display=null;spot=null;}
            Pin(edit.Top);bandEnabled=edit.Band;
            if(band!=null) {band.Anchor=prefs.Placement;band.Enable(bandEnabled);}
            if(inspector!=null) inspector.Win.Topmost=edit.Top;
            Colors();Appearance();
            if(offline) account=null;
            else if(wasOffline) nextQuery=0;
            else if(queryAt>0) nextQuery=queryAt+Cadence.Choose(prefs,!pace.Idle,OnBattery(),false,watchers.Count>0).Query;
            if(switched) {
                alerts.DiscardSource();
                if(inspector!=null) {inspector.Release();inspector=null;}
                Reindex(true);
            } else {
                lastCheck=0;Tick();
            }
            return null;
        }
    }
}
