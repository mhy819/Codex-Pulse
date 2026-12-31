using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    internal sealed class PulseOptions {
        public bool Offline,StartHidden;
        public bool Battery=true,Maintain=true;
        public bool Notify50,Notify20=true,Notify10=true,Notify5=true;
        public int Spike=3,Drop=15,Cooldown=30;
        public int ActiveSeconds=1,IdleSeconds=10,QueryMinutes=5;
        public string Power="auto",Placement="auto",Accent="green",Language="zh";
        public string CustomRoot;
        public string Root() {return String.IsNullOrEmpty(CustomRoot)?Locations.Home:CustomRoot;}
        public bool Threshold(int at) {
            return at==50?Notify50:at==20?Notify20:at==10?Notify10:at==5 && Notify5;
        }
        public static string ParseDirectory(string folder) {
            if(string.IsNullOrWhiteSpace(folder)) return null;
            string path=Path.GetFullPath(folder.Trim()).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            if(String.Equals(Path.GetFileName(path),"sessions",StringComparison.OrdinalIgnoreCase) ||
               String.Equals(Path.GetFileName(path),"archived_sessions",StringComparison.OrdinalIgnoreCase))
                path=Path.GetDirectoryName(path);
            return String.Equals(path,Locations.Home,StringComparison.OrdinalIgnoreCase)?null:path;
        }
        static int Check(int n,int fallback,params int[] valid) {return valid.Contains(n)?n:fallback;}
        public static PulseOptions Load(Map map) {
            PulseOptions p;
            try {p=map==null?new PulseOptions():Json.Codec.ConvertToType<PulseOptions>(map);}
            catch(Exception) {return new PulseOptions();}
            if(p==null) return new PulseOptions();
            if(!new[]{"auto","fast","eco"}.Contains(p.Power)) p.Power="auto";
            if(!new[]{"auto","left","right"}.Contains(p.Placement)) p.Placement="auto";
            if(!new[]{"green","blue","violet","amber"}.Contains(p.Accent)) p.Accent="green";
            if(p.Language!="en") p.Language="zh";
            p.Spike=Check(p.Spike,3,2,3,4,5,8);
            p.Drop=Check(p.Drop,15,5,10,15,20,30);
            p.Cooldown=Check(p.Cooldown,30,5,15,30,60,120);
            p.ActiveSeconds=Check(p.ActiveSeconds,1,1,2,3,5);
            p.IdleSeconds=Check(p.IdleSeconds,10,5,10,15,30);
            p.QueryMinutes=Check(p.QueryMinutes,5,5,10,15,30);
            try {p.CustomRoot=ParseDirectory(p.CustomRoot);} catch(Exception){p.CustomRoot=null;p.Offline=true;}
            return p;
        }
    }

    internal sealed class Cadence {
        public int Seconds,Discovery,Query,Bar,Route,Workers;
        public bool Reduced,Idle,Paused;
        public string Name;
        internal static Cadence Choose(PulseOptions p,bool active,bool battery,bool paused,bool watching) {
            bool reduced=p.Power=="eco" || (p.Battery && battery);
            bool idle=!active && (p.Power!="fast" || reduced);
            int tick=paused?60:idle?Math.Max(reduced?20:5,p.IdleSeconds):Math.Max(reduced?3:1,p.ActiveSeconds);
            int check=watching?(reduced?90:idle?60:30):(reduced?8:3);
            if(!watching && !paused) tick=Math.Min(tick,check);
            return new Cadence{
                Seconds=tick,Discovery=check,Idle=idle,Paused=paused,Reduced=reduced,
                Query=60*Math.Max(p.QueryMinutes,reduced?20:idle?15:5),
                Bar=idle?Math.Max(tick,10):reduced?6:3,Route=idle?tick:reduced?5:1,Workers=reduced?1:3,
                Name=paused?"已暂停":reduced?(battery?"电池节能":"低功耗"):idle?"空闲降频":p.Power=="fast"?"实时优先":"自适应"
            };
        }
    }
    // Startup belongs to the current Windows user and is only written after an
    // explicit change to the checkbox in the settings window.
    internal static class LoginStart {
        const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run",Name="CodexPulse";
        static string Value {get{return "\""+System.Reflection.Assembly.GetExecutingAssembly().Location+"\"";}}
        public static bool Enabled() {
            try {
                using(var root=Registry.CurrentUser.OpenSubKey(Key))
                    return root!=null && String.Equals(root.GetValue(Name) as string,Value,StringComparison.OrdinalIgnoreCase);
            } catch(Exception){return false;}
        }
        public static void Change(bool enable) {
            using(var root=Registry.CurrentUser.CreateSubKey(Key)) {
                string val=root.GetValue(Name) as string;
                if(val!=null && !String.Equals(val,Value,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("存在另一份 Pulse 的启动项，未覆盖。");
                if(enable) root.SetValue(Name,Value,RegistryValueKind.String);
                else if(val!=null) root.DeleteValue(Name,false);
            }
        }
    }
}
