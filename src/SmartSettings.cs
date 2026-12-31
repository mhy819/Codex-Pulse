using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    public sealed class SavedSpot {
        public double X,Y,FullHeight;
        // Relative to the space in which the upper-left corner can travel.
        // A zero/one anchor keeps a snapped edge fixed across size changes.
        static double Clamp(double x) {return Double.IsNaN(x)?0:Math.Min(1,Math.Max(0,x));}
        public static SavedSpot From(Rect area,Rect window,double snap) {
            double w=area.Width-window.Width,h=area.Height-window.Height;
            double x=window.Left-area.Left,y=window.Top-area.Top;
            return new SavedSpot {X=w<=0||x<=snap?0:w-x<=snap?1:Clamp(x/w),Y=h<=0||y<=snap?0:h-y<=snap?1:Clamp(y/h)};
        }
        public Point Place(Rect area,Size size) {
            return new Point(area.Left+Math.Max(0,area.Width-size.Width)*Clamp(X),
                area.Top+Math.Max(0,area.Height-size.Height)*Clamp(Y));
        }
        public Point Layout(Rect area,Size size,bool small) {
            var xy=Place(area,size);
            if (small || size.Height<=130) return xy;
            // The account card arrives after the first measure. Retain the
            // original vertical position when its content grows or shrinks.
            // A bottom snap always follows the edge of the work area.
            if (FullHeight<=0 || Double.IsNaN(FullHeight) || Double.IsInfinity(FullHeight)) FullHeight=size.Height;
            if (Y<1) xy.Y=area.Top+Math.Max(0,Math.Min(area.Height-size.Height,
                (area.Height-FullHeight)*Clamp(Y)));
            return xy;
        }
    }

    internal sealed class SmartSettings {
        public int Scale=100, Alpha=100, Idle=120;
        public string Mode="auto", SlotA="today", SlotB="week", Band="context";
        public bool Hover=true, Snap=true, Shortcut;
        public bool HideInFullscreen=true;
        public int ShortcutKey=1;
        public int CustomKey,Modifiers;
        public static bool ValidKey(int code,int flags) {
            return ((code>=65 && code<=90) || (code>=112 && code<=123)) &&
                (flags==3 || flags==6 || flags==7);
        }
        internal string ShortcutName() {
            return CustomKey==0?Shortcuts[ShortcutKey]:"Ctrl + "+((Modifiers&1)!=0?"Alt + ":"")+
                ((Modifiers&4)!=0?"Shift + ":"")+(CustomKey>=112?"F"+(CustomKey-111):((char)CustomKey).ToString());
        }
        public static readonly string[] Shortcuts={"Ctrl + Alt + P","Ctrl + Alt + Shift + P","Ctrl + Alt + F9","Ctrl + Shift + F9"};
        public string Monitor;
        public Dictionary<string,SavedSpot> Spots=new Dictionary<string,SavedSpot>();
        public static readonly string[] Choices={"today","week","machine","context","active","cache","fresh"};
        public static readonly string[] Titles={"今日用量","本周用量","全机吞吐","上下文","活跃会话","今日命中率","今日非缓存"};
        public static SmartSettings Load(Map map) {
            if (map==null) return new SmartSettings();
            SmartSettings p;
            try { p=Json.Codec.ConvertToType<SmartSettings>(map); }
            catch(Exception) {return new SmartSettings();}
            if (!new[]{85,100,115,130}.Contains(p.Scale)) p.Scale=100;
            if (!new[]{65,80,90,100}.Contains(p.Alpha)) p.Alpha=100;
            if (!new[]{0,60,120,300}.Contains(p.Idle)) p.Idle=120;
            if (!SpeedSignal.Valid(p.Mode)) p.Mode="auto";
            if (p.ShortcutKey<0 || p.ShortcutKey>=Shortcuts.Length) p.ShortcutKey=1;
            if(!ValidKey(p.CustomKey,p.Modifiers)) p.CustomKey=p.Modifiers=0;
            if (!Choices.Contains(p.SlotA)) p.SlotA="today";
            if (!Choices.Contains(p.SlotB)) p.SlotB="week";
            if (!Choices.Contains(p.Band)) p.Band="context";
            if (p.Spots==null) p.Spots=new Dictionary<string,SavedSpot>();
            return p;
        }
    }

    internal sealed class DesktopMetric {
        public string Label,Number,Tip;
        public static DesktopMetric Read(string kind,ThreadLive live,Usage day,Usage week,double speed,int span,int active) {
            var m=new DesktopMetric();
            switch(kind) {
                case "context": m.Label="上下文";m.Number=live.HasContext?live.Percent.Value.ToString("0.#",Ui.En)+"%":"—";
                    m.Tip=LiveText.Context(live);break;
                case "active": m.Label="活跃";m.Number=active.ToString();m.Tip="本机运行中的主会话";break;
                case "machine": m.Label=span+"s 全机";m.Number=Ui.Speed(speed);m.Tip="本机全部线程近 "+span+" 秒输出吞吐（tok/s）";break;
                case "cache": m.Label="命中率";m.Number=day==null?"—":Ui.Rate(day);m.Tip="今日缓存输入 / 今日总输入";break;
                case "fresh": m.Label="非缓存";m.Number=day==null?"—":Ui.Short(Math.Max(0,day.Input-day.Cached));m.Tip="今日非缓存输入 Token";break;
                default: var u=kind=="today"?day:week;
                    m.Label=kind=="today"?"今日":"本周";m.Number=u==null?"—":Ui.Short(u.Total);
                    m.Tip=u==null?"等待本机记录":Ui.Tip(u);break;
            }
            return m;
        }
    }

    // User folding and transient hover/idle folding have separate state.
    internal sealed class FlyoutState {
        public bool Mini, Idle, Preview;
        public long Touched, Entered, Left;
        public bool Small {get{return (Mini || Idle) && !Preview;}}
        public void Select(bool mini,long ms) {
            Mini=mini;Idle=Preview=false;Entered=Left=0;Touched=ms;
        }
        public void Tick(long ms,bool over,bool held,bool working,SmartSettings prefs) {
            if (working || held || over || prefs.Idle==0) Touched=ms;
            if (working || prefs.Idle==0) Idle=false;
            if (held) return;
            if (over) {
                Left=0;
                if (Entered==0) Entered=ms;
                if (Small && prefs.Hover && ms-Entered>=400) Preview=true;
            } else {
                Entered=0;
                if (Left==0) Left=ms;
                if (ms-Left>=650) Preview=false;
                if (!Mini && prefs.Idle>0 && ms-Touched>=prefs.Idle*1000L) Idle=true;
            }
            if ((!Mini && !Idle) || !prefs.Hover) Preview=false;
        }
    }
}
