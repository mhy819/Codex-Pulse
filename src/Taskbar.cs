using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using Forms=System.Windows.Forms;
using Box=System.Drawing.Rectangle;

namespace Pulse {
    internal sealed class BandLocation {
        public Box Bounds, Shell;
        public bool Inside;
        public string HiddenReason;
        public bool Suppress {get{return HiddenReason!=null;}}
        public int Buttons;
    }

    // A separate no-activate window over unused space. Never reparent or move
    // Explorer controls. Read control bounds only, on a background MTA thread.
    internal static class TaskbarSpace {
        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect {
            public int Left,Top,Right,Bottom;
            public Box Box {get {return System.Drawing.Rectangle.FromLTRB(Left,Top,Right,Bottom);}}
        }
        [StructLayout(LayoutKind.Sequential)]
        struct AppBar {
            public int Size;
            public IntPtr Handle;
            public uint Message,Edge;
            public NativeRect Area;
            public IntPtr Param;
        }
        [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint op,ref AppBar data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string name,string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out NativeRect rect);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int length);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr order,int x,int y,int w,int height,uint flags);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr handle,int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr handle,int index,int value);
        public static Box RectOf(IntPtr window) {
            NativeRect rect;
            return window!=IntPtr.Zero && GetWindowRect(window,out rect)?rect.Box:Box.Empty;
        }
        public static void Passive(IntPtr h) {
            const int extended=-20, toolWindow=0x80, noActivate=0x08000000;
            SetWindowLong(h,extended,GetWindowLong(h,extended)|toolWindow|noActivate);
        }
        public static bool AtFront(IntPtr h,Box bounds) {
            return h!=IntPtr.Zero && !bounds.IsEmpty &&
                WindowFromPoint(new System.Drawing.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2))==h;
        }
        public static void Position(IntPtr window,Box box) {
            SetWindowPos(window,new IntPtr(-1),box.X,box.Y,box.Width,box.Height,0x0010|0x0200);
        }
        static bool Fullscreen(Box screen,IntPtr bar) {
            var h=GetForegroundWindow();
            if (h==IntPtr.Zero || h==bar || h==GetShellWindow() || !RectOf(h).Contains(screen)) return false;
            var cls=new System.Text.StringBuilder(64);
            GetClassName(h,cls,cls.Capacity);
            return cls.ToString()!="WorkerW" && cls.ToString()!="Progman";
        }
        static List<Box> Occupied(IntPtr shell,Box bar) {
            var result=new List<Box>();
            var root=AutomationElement.FromHandle(shell);
            var request=new CacheRequest { AutomationElementMode=AutomationElementMode.None,TreeScope=TreeScope.Element };
            request.Add(AutomationElement.BoundingRectangleProperty);
            request.Add(AutomationElement.ControlTypeProperty);
            using(request.Activate()) {
                var elements=root.FindAll(TreeScope.Descendants,Automation.ControlViewCondition);
                foreach(AutomationElement item in elements) {
                    var rect=item.Cached.BoundingRectangle;
                    var type=item.Cached.ControlType;
                    if (rect.IsEmpty || rect.Width<3 || rect.Height<3 || rect.Width>=bar.Width*0.75) continue;
                    if (type==ControlType.Pane || type==ControlType.ToolBar || type==ControlType.Group ||
                        type==ControlType.List || type==ControlType.Window || type==ControlType.MenuBar) continue;
                    var box=Box.FromLTRB((int)Math.Floor(rect.Left),(int)Math.Floor(rect.Top),
                        (int)Math.Ceiling(rect.Right),(int)Math.Ceiling(rect.Bottom));
                    if (box.IntersectsWith(bar)) result.Add(box);
                }
            }
            return result;
        }
        internal static BandLocation Choose(Box screen,Box work,Box bar,List<Box> occupied,double scale,string placement="auto") {
            int width=(int)Math.Ceiling(186*scale),height=(int)Math.Ceiling(36*scale);
            int gap=(int)Math.Ceiling(6*scale);
            var loc=new BandLocation {Shell=bar,Buttons=occupied.Count};
            if (placement=="auto" && bar.Width>bar.Height && bar.Height>=30*scale && occupied.Count>=2) {
                // Leave room around the system tray, Start, search and widgets,
                // even when a particular shell version hides them from UIA.
                int left=bar.Left+(int)(180*scale), right=bar.Right-(int)(210*scale);
                foreach(int slotWidth in new[]{width,(int)Math.Ceiling(158*scale)}) {
                    int end=right;
                    foreach(var block in occupied.OrderByDescending(b=>b.Right)) {
                        if (block.Left>=end) continue;
                        if (block.Right+gap<=end-slotWidth) break;
                        end=Math.Min(end,block.Left-gap);
                    }
                    if (end-slotWidth<left) continue;
                    int h=Math.Min(height,bar.Height-2);
                    var candidate=new Box(end-slotWidth,bar.Top+(bar.Height-h)/2,slotWidth,h);
                    if (!bar.Contains(candidate) || occupied.Any(b=>candidate.IntersectsWith(b))) continue;
                    loc.Bounds=candidate; loc.Inside=true;
                    return loc;
                }
            }
            // If the bar is full, use the adjoining edge of the work area.
            bool top=bar.Width>bar.Height && bar.Top<=screen.Top;
            bool leftSide=bar.Height>bar.Width && bar.Left<=screen.Left;
            loc.Bounds=new Box(placement=="left" || (placement=="auto" && leftSide)?work.Left+gap:work.Right-gap-width,
                top?work.Top+gap:work.Bottom-height-gap,width,height);
            return loc;
        }
        internal static string WhyHidden(bool fullscreen,bool hideWhenFull,bool autoHide,Box visible) {
            if (autoHide && (visible.Width<12 || visible.Height<12)) return "跟随系统自动隐藏";
            return fullscreen && hideWhenFull?"全屏应用在前台，暂时收起":null;
        }
        public static BandLocation Measure(double scale,bool hideWhenFull=true,string placement="auto") {
            var display=Forms.Screen.PrimaryScreen;
            Box screen=display.Bounds, work=display.WorkingArea;
            IntPtr tray=FindWindow("Shell_TrayWnd",null);
            var data=new AppBar { Size=Marshal.SizeOf(typeof(AppBar)) };
            Box bar=SHAppBarMessage(5,ref data)!=UIntPtr.Zero?data.Area.Box:RectOf(tray);
            bool auto=(SHAppBarMessage(4,ref data).ToUInt64()&1)!=0;
            var visible=Box.Intersect(screen,RectOf(tray));
            string reason=WhyHidden(Fullscreen(screen,tray),hideWhenFull,auto,visible);
            if (reason!=null) return new BandLocation {HiddenReason=reason,Shell=bar};
            if (auto) bar=visible;
            var occupied=new List<Box>();
            if (placement=="auto" && tray!=IntPtr.Zero && bar.Width>bar.Height) {
                try {occupied=Occupied(tray,bar);} catch (Exception) { /* Unknown shell. Keep clear of its controls. */ }
            }
            return Choose(screen,work,bar,occupied,scale,placement);
        }
    }

    internal sealed class TaskbarBand {
        public readonly Window Win=Ui.Load<Window>("Band.xaml");
        IntPtr handle;
        BandLocation position;
        bool measuring, enabled, closed;
        public bool HideInFullscreen=true;
        public int CheckSeconds=3;
        public string Anchor="auto";
        long next;
        public string Summary {get; private set;}
        public string Placement {
            get {
                if (!enabled) return "已关闭";
                if (position==null) return "定位中";
                if (position.Suppress) return position.HiddenReason;
                var box=TaskbarSpace.RectOf(handle);
                return (position.Inside && position.Shell.Contains(box)?"任务栏内":"紧邻任务栏")+
                    "  ·  "+box.Width+" × "+box.Height+(TaskbarSpace.AtFront(handle,box)?"  ·  可见":"  ·  暂被遮挡");
            }
        }
        public TaskbarBand(Action toggle,ContextMenu menu) {
            Win.SourceInitialized+=(s,e)=>{
                handle=new WindowInteropHelper(Win).Handle;
                TaskbarSpace.Passive(handle);
            };
            Win.MouseLeftButtonUp+=(s,e)=>toggle();
            Win.ContextMenu=menu;
            Win.Closing+=(s,e)=>{ if (!closed && !Win.Dispatcher.HasShutdownStarted) {e.Cancel=true;Win.Hide();next=0;} };
        }
        public void Close() {closed=true;Win.Hide();}
        public void Enable(bool on) {
            enabled=on; next=0;
            if (!on) Win.Hide();
        }
        public static string QuotaLabel(Limit w,long now) {
            return w==null || w.Expired(now)?"—":w.Remaining.ToString("0.#",Ui.En)+"%";
        }
        public static Limit Select(Quota q,long now) {
            return q==null?null:q.Windows.Where(w=>!w.Expired(now)).OrderBy(w=>w.Remaining).FirstOrDefault();
        }
        public void Draw(Quota q,ThreadStats target,int active,long now,Notice alert=null,int unread=0,
                         string mode="auto",DesktopMetric right=null,ThreadStats waiting=null) {
            var w=Select(q,now);
            var live=target==null?new ThreadLive():target.Live;
            string quota=QuotaLabel(w,now);
            var signal=SpeedSignal.Read(waiting??target,SpeedSignal.Stamp(now),mode);
            if (right==null) right=DesktopMetric.Read("context",live,null,null,0,30,active);
            bool other=waiting!=null && waiting!=target;
            bool attention=signal.Source=="wait";
            string speed=signal.Number+(signal.Timer || !signal.Value.HasValue?"":" t/s");
            string label=w==null || w.Minutes<=0?"额度剩余":w.Label().Replace(" ","")+"余";
            Win.Text("BandLabel").Text=label;
            Win.Text("BandQuota").Text=quota;
            Win.Text("BandQuota").Foreground=w==null || now-q.Time>600?Ui.Color("Quiet"):w.Remaining<=15?Ui.Hex("#FFBC67"):Ui.Color("Mint");
            Win.Text("BandSpeed").Text=speed;
            Win.Text("BandSpeed").FontSize=speed.Length>=10?10:12;
            Win.Text("BandSpeed").Foreground=Ui.Color(signal.Tone);
            bool badge=alert!=null && !signal.Timer;
            string normal=signal.Timer?signal.Caption:signal.Source=="waiting"?signal.Caption:
                live.Turn!=null && !live.Turn.Running?(signal.Source=="raw"?"上轮生成":signal.Source=="whole"?"上轮吞吐":"30s 吞吐"):
                (signal.Source=="raw"?"生成":signal.Source=="rolling"?"30s":"整轮")+" · "+signal.Level;
            Win.Text("BandState").Text=other?"另有待确认":badge?(alert.Important?alert.Kind:"通知 "+unread):
                normal+(signal.Timer && unread>0?" •":"");
            Win.Text("BandState").Foreground=Ui.Color(badge?NoticeStyle.Tint(alert):attention?"Amber":"Quiet");
            Win.Text("BandRight").Text=right.Label;
            Win.Text("BandContext").Text=right.Number;
            Win.Text("BandContext").Foreground=right.Label=="上下文"?LiveText.ContextTint(live):Ui.Color("Blue");
            Summary=label+" "+quota+"  ·  "+active+" 运行  ·  "+normal+" "+speed+"  ·  "+right.Label+" "+right.Number;
            Win.ToolTip=Summary+"\n"+signal.Note+"\n"+right.Tip+
                (w!=null && now-q.Time>600?"  ·  额度快照较旧":"")+(attention?"\n"+(other?"另一会话 ":"当前会话 ")+
                NoticeStyle.Suffix((waiting??target).Id)+"  ·  单击返回 Codex 确认":alert==null?"\n单击显示或收起仪表盘，右键设置":
                "\n"+alert.Kind+"  ·  "+unread+" 条未读，单击打开通知中心");
        }
        public void Update(Quota q,ThreadStats target,int active,long now,Notice alert=null,int unread=0,
                           string mode="auto",DesktopMetric right=null,ThreadStats waiting=null) {
            if (!enabled || closed) return;
            Draw(q,target,active,now,alert,unread,mode,right,waiting);
            if (!measuring && now>=next) {next=now+CheckSeconds; Measure();}
        }
        async void Measure() {
            measuring=true;
            try {
                double scale=SystemParameters.PrimaryScreenWidth>0 ?
                    Forms.Screen.PrimaryScreen.Bounds.Width/SystemParameters.PrimaryScreenWidth : 1;
                bool hide=HideInFullscreen;
                var slot=Anchor;
                var loc=await Task.Run(()=>TaskbarSpace.Measure(scale,hide,slot));
                if (!enabled || closed || Win.Dispatcher.HasShutdownStarted) return;
                if (hide!=HideInFullscreen || slot!=Anchor) {next=0;return;}
                position=loc;
                if (loc.Suppress) { Win.Hide(); return; }
                var b=loc.Bounds;
                if (!Win.IsVisible) {
                    Win.Left=b.Left/scale;Win.Top=b.Top/scale;
                    Win.Width=b.Width/scale;Win.Height=b.Height/scale;Win.Show();
                }
                if (TaskbarSpace.RectOf(handle)!=b || !TaskbarSpace.AtFront(handle,b)) TaskbarSpace.Position(handle,b);
            } catch(Exception ex) {
                Ui.Log("任务栏定位失败 "+ex.GetType().Name);next=Clock.Now+30;
            } finally { measuring=false; }
        }
    }
}
