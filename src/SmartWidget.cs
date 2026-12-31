using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace Pulse {
    internal sealed partial class Widget {
        internal SmartSettings smart=new SmartSettings();
        readonly FlyoutState flyout=new FlyoutState();
        readonly DispatcherTimer hoverClock=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
        string display;
        Rect work;
        SavedSpot spot;
        bool dragging, hot, rejected, preventHover;
        int keyError;
        IntPtr hwnd;
        HwndSource source;
        const int ShortcutId=0x4c50;
        [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
        static long Millis { get {return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();} }
        IntPtr Hotkey(IntPtr handle,int msg,IntPtr key,IntPtr param,ref bool handled) {
            if (msg==0x312 && key.ToInt32()==ShortcutId && hot) {
                handled=true;
                if (Win.IsVisible) Hide();else Show();
            }
            return IntPtr.Zero;
        }
        void Shortcut() {
            if (hwnd==IntPtr.Zero) return;
            if (hot) UnregisterHotKey(hwnd,ShortcutId);
            int index=smart.ShortcutKey;
            uint flags=new uint[]{3,7,3,6}[index];
            if(smart.CustomKey!=0) flags=(uint)smart.Modifiers;
            hot=smart.Shortcut && RegisterHotKey(hwnd,ShortcutId,0x4000u|flags,smart.CustomKey!=0?(uint)smart.CustomKey:index<2?0x50u:0x78u);
            rejected=smart.Shortcut && !hot;
            keyError=rejected?Marshal.GetLastWin32Error():0;
            if (rejected) smart.Shortcut=false;
        }
        void StopSmart() {
            hoverClock.Stop();
            if (source!=null && !source.IsDisposed) {
                if (hot) UnregisterHotKey(hwnd,ShortcutId);
                source.RemoveHook(Hotkey);
            }
            hot=false;
        }
        void StartSmart() {
            Win.SourceInitialized+=(s,e)=>{
                hwnd=new WindowInteropHelper(Win).Handle;
                source=HwndSource.FromHwnd(hwnd);
                source.AddHook(Hotkey);
                Shortcut();
            };
            Win.MouseEnter+=(s,e)=>{if(!quitting) {Hover();hoverClock.Start();}};
            Win.MouseLeave+=(s,e)=>{preventHover=false;Hover();};
            hoverClock.Tick+=(s,e)=>{
                Hover();
                if (!Win.IsVisible || (!Win.IsMouseOver && !flyout.Preview && !dragging)) hoverClock.Stop();
            };
            Appearance();
        }
        void Hover() {
            if (quitting || !Win.IsVisible || locked || suspended) return;
            bool over=Win.IsMouseOver;
            bool blocked=dragging || (Win.ContextMenu!=null && Win.ContextMenu.IsOpen) ||
                (over && (preventHover || Mouse.LeftButton==MouseButtonState.Pressed));
            long now=Clock.Now;
            bool working=firstScan || data.Scanning || (data.Threads.Values.Any(t=>!t.Archived && t.Live.Active(now)));
            flyout.Tick(Millis,over,blocked,working,smart);
            if (!blocked && folded!=flyout.Small) ChangeSize(flyout.Small);
        }
        void Appearance() {
            double scale=smart.Scale/100.0;
            Win.Width=362*scale;
            ((FrameworkElement)Win.Content).LayoutTransform=new ScaleTransform(scale,scale);
            Win.Opacity=smart.Alpha/100.0;
            if (Win.IsVisible) {Win.UpdateLayout();Fit();}
        }
        static Forms.Screen Named(string name) {
            return name==null?null:Forms.Screen.AllScreens.FirstOrDefault(x=>x.DeviceName==name);
        }
        Rect WorkArea(Forms.Screen screen) {
            var raw=screen.WorkingArea;
            var scale=PresentationSource.FromVisual(Win).CompositionTarget.TransformToDevice;
            return new Rect(raw.Left/scale.M11,raw.Top/scale.M22,raw.Width/scale.M11,raw.Height/scale.M22);
        }
        void Remember() {
            if (spot!=null && display!=null) smart.Spots[display]=spot;
        }
        void SwitchScreen(Forms.Screen screen) {
            Remember();
            smart.Monitor=screen.DeviceName;
            display=null;spot=null;
            if (!Win.IsVisible) Show();
            Fit();Save();
        }
        void FinishDrag() {
            dragging=false;
            if (!Win.IsVisible || hwnd==IntPtr.Zero) return;
            var screen=Forms.Screen.FromHandle(hwnd);
            display=smart.Monitor=screen.DeviceName;
            work=WorkArea(screen);
            spot=SavedSpot.From(work,new Rect(Win.Left,Win.Top,Win.ActualWidth,Win.ActualHeight),smart.Snap?14:0);
            Remember();Fit();Save();
        }
        void Fit() {
            if (!Win.IsVisible || dragging || hwnd==IntPtr.Zero || quitting) return;
            var screen=Named(smart.Monitor)??(smart.Monitor==null?Forms.Screen.FromHandle(hwnd):Forms.Screen.PrimaryScreen);
            var area=WorkArea(screen);
            if (display!=screen.DeviceName || spot==null) {
                display=screen.DeviceName;
                if (smart.Monitor==null) smart.Monitor=display;
                if (!smart.Spots.TryGetValue(display,out spot) || spot==null) {
                    spot=smart.Monitor==display?
                        SavedSpot.From(area,new Rect(Win.Left,Win.Top,Win.ActualWidth,Win.ActualHeight),0):
                        new SavedSpot {X=1,Y=.1};
                }
                Remember();
            }
            work=area;
            var bars=Win.El<System.Windows.Controls.Primitives.UniformGrid>("Bars");
            if (!folded) {
                var factor=smart.Scale/100.0;
                var root=(FrameworkElement)Win.Content;
                // Measure unscaled height, suppress the secondary chart first,
                // then constrain the whole card to the current working area.
                double natural=root.ActualHeight+root.Margin.Top+root.Margin.Bottom;
                double withBars=natural+(bars.Visibility==Visibility.Collapsed?103:0);
                var wanted=withBars*factor>area.Height?Visibility.Collapsed:Visibility.Visible;
                if (bars.Visibility!=wanted) {bars.Visibility=wanted;Win.UpdateLayout();}
            }
            var content=(FrameworkElement)Win.Content;
            double available=Math.Min(area.Width/362.0,Math.Max(1,area.Height-12)/Math.Max(1,content.ActualHeight));
            double chosen=Math.Min(smart.Scale/100.0,available);
            if (Math.Abs(Win.Width-362*chosen)>0.75) {
                Win.Width=362*chosen;
                content.LayoutTransform=new ScaleTransform(chosen,chosen);
                Win.UpdateLayout();
            }
            var xy=spot.Layout(area,new Size(Win.ActualWidth,Win.ActualHeight),folded);
            if (Math.Abs(Win.Left-xy.X)>.5) Win.Left=xy.X;
            if (Math.Abs(Win.Top-xy.Y)>.5) Win.Top=xy.Y;
        }
        void CheckDisplay() {
            if (display==null || !Win.IsVisible || dragging) return;
            var screen=Named(smart.Monitor)??Forms.Screen.PrimaryScreen;
            if (screen.DeviceName!=display || WorkArea(screen)!=work) Fit();
        }
        void ResetPreview() {
            flyout.Select(flyout.Mini,Millis);
            if (folded!=flyout.Small) ChangeSize(flyout.Small);
        }
        void RefreshSettings(bool appearance=false) {
            flyout.Touched=Millis;
            if (appearance) Appearance();
            Hover();UpdateDisplays(Clock.Now);Save();
        }
        void SmartMenu(ContextMenu menu) {
            var panel=new MenuItem {Header="悬浮窗与任务栏设置"};
            // WPF only opens a submenu if the parent already has children.
            panel.Items.Add(new MenuItem {Header="设置",IsEnabled=false});
            menu.Items.Add(panel);
            panel.SubmenuOpened+=(s,e)=>{
                if (e.OriginalSource!=panel) return;
                panel.Items.Clear();
                Action<MenuItem,string,bool,Action> option=(parent,caption,on,go)=>{
                    var item=new MenuItem {Header=caption,IsCheckable=true,IsChecked=on};
                    item.Click+=(a,b)=>go();
                    parent.Items.Add(item);
                };
                Func<string,MenuItem> group=title=>{
                    var item=new MenuItem {Header=title};panel.Items.Add(item);return item;
                };
                var rate=group("速度口径");
                string[] modes={"auto","raw","rolling","whole"};
                string[] choices={"智能选择（默认）","原始生成估算","本轮近 30 秒吞吐","整轮吞吐"};
                foreach (var x in modes)
                    option(rate,choices[Array.IndexOf(modes,x)],smart.Mode==x,()=>{smart.Mode=x;RefreshSettings();});
                Action<string,string,Action<string>> metric=(title,initial,set)=>{
                    var node=group(title);
                    foreach (var x in SmartSettings.Choices)
                        option(node,SmartSettings.Titles[Array.IndexOf(SmartSettings.Choices,x)],initial==x,()=>{set(x);RefreshSettings();});
                };
                metric("悬浮条第三列",smart.SlotA,x=>smart.SlotA=x);
                metric("悬浮条第四列",smart.SlotB,x=>smart.SlotB=x);
                metric("任务栏右侧",smart.Band,x=>smart.Band=x);
                panel.Items.Add(new Separator());
                var font=group("字体与窗口缩放");
                foreach (var x in new[]{85,100,115,130})
                    option(font,x+"%",smart.Scale==x,()=>{smart.Scale=x;RefreshSettings(true);});
                var opacity=group("不透明度");
                foreach (var x in new[]{65,80,90,100})
                    option(opacity,x+"%",smart.Alpha==x,()=>{smart.Alpha=x;RefreshSettings(true);});
                var idle=group("空闲后收起");
                foreach (var x in new[]{0,60,120,300})
                    option(idle,x==0?"从不":x/60+" 分钟",smart.Idle==x,()=>{smart.Idle=x;RefreshSettings();});
                var screens=group("移到显示器");
                int n=0;
                foreach (var x in Forms.Screen.AllScreens)
                    option(screens,(++n)+"   "+x.Bounds.Width+" × "+x.Bounds.Height+(x.Primary?"  主屏":""),display==x.DeviceName,()=>SwitchScreen(x));
                option(panel,"悬停展开，移开收起",smart.Hover,()=>{smart.Hover=!smart.Hover;RefreshSettings();});
                option(panel,"拖动靠近边缘时吸附",smart.Snap,()=>{smart.Snap=!smart.Snap;RefreshSettings();});
                option(panel,"全屏时收起任务栏条",smart.HideInFullscreen,()=>{
                    smart.HideInFullscreen=!smart.HideInFullscreen;
                    if (band!=null) band.Enable(bandEnabled);
                    RefreshSettings();
                });
                var keys=group("全局显隐快捷键"+(rejected?"（注册失败）":smart.Shortcut?"  ✓":""));
                option(keys,"关闭",!smart.Shortcut,()=>{smart.Shortcut=false;Shortcut();RefreshSettings();});
                foreach (int x in Enumerable.Range(0,SmartSettings.Shortcuts.Length))
                    option(keys,SmartSettings.Shortcuts[x],smart.Shortcut && smart.CustomKey==0 && x==smart.ShortcutKey,()=>{
                        bool restore=smart.Shortcut;
                        int old=smart.ShortcutKey;
                        int codeBefore=smart.CustomKey;
                        smart.CustomKey=0;
                        smart.Shortcut=true;smart.ShortcutKey=x;Shortcut();
                        if (rejected) {
                            int code=keyError;
                            smart.CustomKey=codeBefore;
                            if (restore) {smart.Shortcut=true;smart.ShortcutKey=old;Shortcut();}
                            MessageBox.Show(SmartSettings.Shortcuts[x]+(code==1409?" 已被占用":" 注册失败（"+code+"）")+
                                "，请选另一个组合。"+(hot?"原有快捷键已恢复。":"仍可单击托盘图标显隐。"),"Codex Pulse");
                        }
                        RefreshSettings();
                    });
            };
            menu.Opened+=(s,e)=>{if (Win.IsMouseOver) preventHover=true;};
        }
        ThreadStats PendingConfirmation(long now,ThreadStats focus) {
            Func<ThreadStats,bool> wait=t=>t!=null && !t.Archived && t.Live.Active(now) &&
                t.Live.WaitAt>0 && t.Live.Turn.Phase=="等待确认";
            return wait(focus)?focus:data.Threads.Values.Where(t=>t.Id==t.Root && wait(t)).OrderBy(t=>t.Live.WaitAt).FirstOrDefault();
        }
        void ActOnStatus(bool fromBand,string otherwise) {
            var focus=FocusInfo.Resolve(data,Clock.Now,desktop,selected).Thread;
            var waiting=PendingConfirmation(Clock.Now,focus);
            if (waiting!=null && (fromBand || waiting==focus)) {
                if (DesktopLink.Open(waiting.Id)) return;
                ShowInspector("Live",null);
                inspector.SelectLive(waiting.Id);
                return;
            }
            if (!fromBand) {ShowInspector(otherwise,null);return;}
            if (alerts.Unread>0) ShowInspector("Alerts",null);
            else if (Win.IsVisible) Hide();else Show();
        }
        void Metrics(long now,Usage day,Usage week) {
            var focus=FocusInfo.Resolve(data,now,desktop,selected).Thread;
            var live=focus==null?new ThreadLive():focus.Live;
            int active=data.Threads.Values.Count(t=>t.Root==t.Id && !t.Archived && t.Live.Active(now));
            double machine=Snapshot.Speed(data.Recent,now,seconds);
            bool ready=data.Files>0;
            for (int i=0;i<2;i++) {
                var m=DesktopMetric.Read(i==0?smart.SlotA:smart.SlotB,live,ready?day:null,ready?week:null,machine,seconds,active);
                var value=Win.Text(i==0?"MiniToday":"MiniWeek");
                Win.Text(i==0?"MiniALabel":"MiniBLabel").Text=m.Label;
                value.Text=m.Number;value.ToolTip=m.Tip;
            }
        }
    }
}
