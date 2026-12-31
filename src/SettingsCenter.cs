using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace Pulse {
    internal sealed class Draft {
        internal PulseOptions Options;
        internal SmartSettings Smart;
        internal bool Top,Band,Muted,Background,Login,WasLogin,Forced;
        internal int Span;
        internal Draft(PulseOptions options,SmartSettings smart) {
            Options=PulseOptions.Load(Json.Parse(Json.Codec.Serialize(options)));
            Smart=SmartSettings.Load(Json.Parse(Json.Codec.Serialize(smart)));
        }
    }
    internal sealed class SettingsCenter {
        internal readonly Window Win=Ui.Load<Window>("Settings.xaml");
        internal readonly Draft Edit;
        internal readonly Dictionary<string,Button> Controls=new Dictionary<string,Button>();
        readonly StackPanel rows;
        readonly Func<MonitorHealth> health;
        readonly Func<Draft,string> accept;
        readonly Func<string> rebuild;
        readonly DispatcherTimer pulse=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        readonly PulseOptions options;
        readonly SmartSettings smart;
        readonly List<Action> selections=new List<Action>();
        int page;
        bool listening;
        static readonly string[] icons={"\uE713","\uE7F4","\uEA8F","\uE945","\uE8B7","\uE9D9"};
        internal SettingsCenter(Draft draft,Func<MonitorHealth> read,Func<Draft,string> save,Func<string> reindex,int current=0) {
            Edit=draft;options=draft.Options;smart=draft.Smart;
            health=read;accept=save;rebuild=reindex;
            rows=Win.El<StackPanel>("Rows");
            Ui.Drag(Win,"Drag");
            var area=SystemParameters.WorkArea;
            double scale=Math.Min(1,Math.Min((area.Width-10)/Win.Width,(area.Height-10)/Win.Height));
            if(scale<1 && scale>0) {
                ((FrameworkElement)Win.Content).LayoutTransform=new ScaleTransform(scale,scale);
                Win.Width*=scale;Win.Height*=scale;
            }
            Win.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            Win.Btn("Close").Click+=(s,e)=>Win.Close();
            Win.Btn("Cancel").Click+=(s,e)=>Win.Close();
            Win.Btn("Save").Click+=(s,e)=>{
                try {
                    string error=accept(Edit);
                    if(error==null) Win.Close();
                    else Status(error,true);
                } catch(Exception ex) { Status(T("未能保存设置","Unable to save")+" · "+ex.Message,true); }
            };
            Win.PreviewKeyDown+=KeyPressed;
            Win.Closed+=(s,e)=>pulse.Stop();
            Win.Loaded+=(s,e)=>pulse.Start();
            pulse.Tick+=(s,e)=>{if(page==5 && Win.IsVisible) Diagnostics();};
            Go(current);
        }
        string T(string zh,string en) {return options.Language=="en"?en:zh;}
        void Status(string s,bool warn=false) {
            Win.Text("Status").Text=s;Win.Text("Status").ToolTip=s;
            Win.Text("Status").Foreground=Ui.Color(warn?"Amber":"Quiet");
        }
        internal void Go(int next) {
            page=next;listening=false;
            var titles=options.Language=="en"?new[]{"General","Desktop","Notifications","Performance","Data & privacy","Health check"}:
                new[]{"常规","悬浮窗与任务栏","通知与预警","性能与低功耗","数据与隐私","监控自检"};
            var notes=options.Language=="en"?new[]{"Startup, account access and shortcuts","Set the size, opacity, metrics and taskbar position",
                "Thresholds are evaluated on the device","New log events wake the monitor from idle",
                "Logs stay on this computer. Exports contain no session names.","Live state, local resources and outbound method counts"}:
                new[]{"管理启动方式、账户同步和全局快捷键","调整外观、常驻位置和要查看的指标","所有判断都在本机完成。相同额度周期内，每一档只提醒一次。","空闲自动降频，收到日志变化时唤醒。锁屏和休眠时暂停采集。",
                "原始会话只读。导出的自检报告不含名称、目录、对话或凭据。","每 4 秒刷新。只读取运行状态，不会发起新的账户查询。"};
            Win.Text("Heading").Text=titles[page];Win.Text("Hint").Text=notes[page];
            Win.Text("Privacy").Text=T("本地分析  ·  无模型调用","Local · no AI calls");
            Win.Btn("Save").Content=T("保存设置","Save");
            Win.Btn("Cancel").Content=T("取消","Cancel");
            Win.Btn("Close").ToolTip=T("关闭","Close");
            Status(page==5?T("此处显示当前运行设置，保存后应用新选项。","Showing active settings, before changes."):
                T("设置保存在这台电脑上","Preferences are stored on this PC."));
            var nav=Win.El<StackPanel>("Nav");
            nav.Children.Clear();
            for(int i=0;i<titles.Length;i++) {
                int tab=i;
                var body=new StackPanel{Orientation=Orientation.Horizontal,Width=122};
                var icon=Ui.Label(icons[i],15,i==page?"Mint":"Quiet");
                icon.FontFamily=new FontFamily("Segoe MDL2 Assets");icon.Margin=new Thickness(0,0,10,0);
                body.Children.Add(icon);
                var text=Ui.Label(titles[i],13,i==page?"Mint":"Ink");
                body.Children.Add(text);
                var b=new Button{Content=body,Padding=new Thickness(9,12,9,12),Margin=new Thickness(0,2,0,2)};
                System.Windows.Automation.AutomationProperties.SetName(b,titles[i]);
                b.Click+=(s,e)=>Go(tab);Ui.Active(b,i==page);nav.Children.Add(b);
                if(i==3) nav.Children.Add(new Border{Height=1,Background=Ui.Color("Stroke"),Margin=new Thickness(7,11,7,11)});
            }
            rows.Children.Clear();Controls.Clear();selections.Clear();
            Win.El<ScrollViewer>("Scroll").ScrollToTop();
            switch(page) {
                case 0:General();break;
                case 1:Desktop();break;
                case 2:Alerts();break;
                case 3:Performance();break;
                case 4:Data();break;
                default:Diagnostics();break;
            }
        }
        void Row(string name,string hint,FrameworkElement control) {
            var panel=new DockPanel{LastChildFill=true};
            var right=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,Child=control,MaxWidth=342,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(right,Dock.Right);
            panel.Children.Add(right);
            var caption=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,11,0)};
            var label=Ui.Label(name,13,"Ink");label.FontWeight=FontWeights.SemiBold;label.ToolTip=name;
            caption.Children.Add(label);
            if(!String.IsNullOrWhiteSpace(hint)) {
                var note=Ui.Label(hint,11,"Quiet");note.Margin=new Thickness(0,3,0,0);
                note.TextWrapping=TextWrapping.Wrap;note.ToolTip=hint;caption.Children.Add(note);
            }
            panel.Children.Add(caption);
            rows.Children.Add(new Border{Child=panel,Background=Ui.Color("Surface"),CornerRadius=new CornerRadius(9),
                Padding=new Thickness(14,9,11,9),MinHeight=47,Margin=new Thickness(0,0,0,6)});
        }
        void Copy(string text) {
            var tip=Ui.Label(text,12,"Quiet");tip.TextWrapping=TextWrapping.Wrap;
            tip.Margin=new Thickness(5,6,4,9);tip.LineHeight=19;rows.Children.Add(tip);
        }
        Button Item(string key,string text,Action action) {
            var b=new Button{Content=text,Padding=new Thickness(10,7,10,7),Margin=new Thickness(2,0,0,0)};
            b.Click+=(s,e)=>action();
            Controls[key]=b;
            return b;
        }
        void Switch(string key,string label,bool current,Action<bool> update,string note=null,bool enabled=true) {
            bool active=current;
            var b=Item(key,"",()=>{active=!active;update(active);RefreshOptions();});
            b.MinWidth=66;b.IsEnabled=enabled;
            System.Windows.Automation.AutomationProperties.SetName(b,label);
            Action paint=()=>{b.Content=active?T("已开启","On"):T("已关闭","Off");Ui.Active(b,active);
                if(!active) b.Background=Ui.Hex("#283344");};
            selections.Add(paint);paint();Row(label,note,b);
        }
        void RefreshOptions() {foreach(var render in selections.ToArray()) render();}
        void Choose<T>(string key,string title,T value,T[] choices,string[] captions,Action<T> change,string hint=null) {
            var picker=new StackPanel{Orientation=Orientation.Horizontal};
            for(int i=0;i<choices.Length;i++) {
                T option=choices[i];
                var b=Item(key+"."+i,captions==null?option.ToString():captions[i],()=>{
                    value=option;change(option);RefreshOptions();
                });
                System.Windows.Automation.AutomationProperties.SetName(b,title+" "+b.Content);
                Action paint=()=>Ui.Active(b,object.Equals(option,value));
                selections.Add(paint);paint();
                picker.Children.Add(b);
            }
            Row(title,hint,picker);
        }
        void Metric(string key,string title,string value,Action<string> set) {
            var items=options.Language=="en"?new[]{"Today","This week","Throughput","Context","Active","Cache hit","Uncached"}:SmartSettings.Titles;
            var button=Item(key,"",()=>{});
            button.MinWidth=122;button.Foreground=Ui.Color("Mint");button.Background=Ui.Hex("#243C3D");
            button.Click+=(s,e)=>{
                var list=new ContextMenu();
                for(int i=0;i<items.Length;i++) {
                    int index=i;var item=new MenuItem{Header=items[index],IsCheckable=true,IsChecked=SmartSettings.Choices[index]==value};
                    item.Click+=(a,b)=>{value=SmartSettings.Choices[index];set(value);RefreshOptions();};list.Items.Add(item);
                }
                list.PlacementTarget=button;list.Placement=PlacementMode.Bottom;list.IsOpen=true;
            };
            Action render=()=>button.Content=items[Array.IndexOf(SmartSettings.Choices,value)]+"    ▾";
            selections.Add(render);render();Row(title,null,button);
        }
        void General() {
            Switch("login",T("登录 Windows 后启动","Start on sign in"),Edit.Login,x=>Edit.Login=x,
                T("仅当前用户，保存后生效","This Windows account only"));
            Switch("hidden",T("启动时收起到托盘","Start in tray"),Edit.Options.StartHidden,x=>options.StartHidden=x);
            Switch("offline",T("离线监控","Offline mode"),options.Offline || Edit.Forced || options.CustomRoot!=null,x=>options.Offline=x,
                Edit.Forced?T("本次使用 --offline 启动","Enforced by --offline"):options.CustomRoot!=null?
                T("自选目录仅使用本机记录","Custom directories always use local data"):
                T("停止新的账户查询。仍会读取日志内已有的额度快照。","Stop new account reads. Continue reading quota snapshots in logs."),
                !Edit.Forced && options.CustomRoot==null);
            Choose("lang",T("设置中心语言","Settings language"),options.Language,new[]{"zh","en"},new[]{"简体中文","English"},
                x=>{options.Language=x;Go(0);},T("仪表盘与日志诊断说明保留中文","Dashboard and diagnostic messages stay in Chinese."));
            var group=new StackPanel{Orientation=Orientation.Horizontal};
            var none=Item("noKey",T("关闭","Off"),()=>{listening=false;smart.Shortcut=false;RefreshOptions();});
            var preset=Item("keyDefault","Ctrl + Alt + Shift + P",()=>{listening=false;smart.Shortcut=true;smart.CustomKey=0;smart.ShortcutKey=1;RefreshOptions();});
            var custom=Item("custom","",()=>{listening=true;RefreshOptions();
                Status(T("按 Ctrl + Alt 或 Ctrl + Shift 搭配字母或 F1–F12。Esc 取消。","Press Ctrl + Alt or Ctrl + Shift and A–Z or F1–F12. Esc cancels."));});
            group.Children.Add(none);group.Children.Add(preset);group.Children.Add(custom);
            Action color=()=>{
                bool standard=smart.Shortcut && smart.CustomKey==0 && smart.ShortcutKey==1;
                Ui.Active(none,!smart.Shortcut);Ui.Active(preset,standard);Ui.Active(custom,listening || smart.Shortcut && !standard);
                custom.Content=listening?T("按下组合键…","Press keys…"):smart.Shortcut && !standard?smart.ShortcutName():T("自定义","Custom");
            };
            selections.Add(color);color();
            Row(T("全局显隐快捷键","Global shortcut"),T("保存时检测冲突，失败后恢复原组合","On conflict the old shortcut is restored."),group);
            Choose("seconds",T("全机吞吐时间窗","Throughput window"),Edit.Span,new[]{1,10,30},new[]{"1 s","10 s","30 s"},x=>Edit.Span=x);
            Copy(T("日常监控只做本地计算和只读查询。通过 Codex 对话请求分析时，对话仍会产生用量。",
                "The monitor is read-only. Asking Codex to analyze a report still uses conversation tokens."));
        }
        void KeyPressed(object sender,KeyEventArgs e) {
            if(!listening) {if(e.Key==Key.Escape) Win.Close();return;}
            e.Handled=true;
            if(e.Key==Key.Escape) {listening=false;RefreshOptions();Status(T("已取消录制","Canceled"));return;}
            int mods=(int)Keyboard.Modifiers;
            int key=KeyInterop.VirtualKeyFromKey(e.Key==Key.System?e.SystemKey:e.Key);
            if(!SmartSettings.ValidKey(key,mods)) return;
            smart.Modifiers=mods;smart.CustomKey=key;smart.Shortcut=true;
            listening=false;RefreshOptions();Status(T("保存时将尝试注册 ","Will register on save: ")+smart.ShortcutName());
        }

        void Desktop() {
            Switch("pin",T("保持置顶","Always on top"),Edit.Top,x=>Edit.Top=x);
            Choose("mode",T("速度口径","Speed display"),smart.Mode,new[]{"auto","raw","rolling","whole"},
                options.Language=="en"?new[]{"Auto","Raw","30 sec","Turn"}:new[]{"智能选择","原始生成","近 30 秒","整轮吞吐"},x=>smart.Mode=x);
            Choose("scale",T("字体和窗口缩放","Font and window size"),smart.Scale,new[]{85,100,115,130},new[]{"85%","100%","115%","130%"},x=>smart.Scale=x);
            Choose("alpha",T("窗口不透明度","Opacity"),smart.Alpha,new[]{65,80,90,100},new[]{"65%","80%","90%","100%"},x=>smart.Alpha=x);
            Choose("accent",T("悬浮窗强调色","Widget accent"),options.Accent,new[]{"green","blue","violet","amber"},
                options.Language=="en"?new[]{"Mint","Blue","Violet","Amber"}:new[]{"薄荷绿","天蓝","浅紫","琥珀"},x=>options.Accent=x);
            Choose("idle",T("空闲自动折叠","Collapse when idle"),smart.Idle,new[]{0,60,120,300},
                options.Language=="en"?new[]{"Off","1 min","2 min","5 min"}:new[]{"关闭","1 分钟","2 分钟","5 分钟"},x=>smart.Idle=x);
            Switch("hover",T("鼠标悬停展开","Expand on hover"),smart.Hover,x=>smart.Hover=x);
            Switch("snap",T("靠近屏幕边缘时吸附","Snap to edges"),smart.Snap,x=>smart.Snap=x);
            var screens=Forms.Screen.AllScreens;
            if(screens.Length>1) Choose("display",T("悬浮窗所在屏幕","Display"),smart.Monitor,screens.Select(x=>x.DeviceName).ToArray(),
                screens.Select((x,i)=>(i+1)+" · "+x.Bounds.Width+"×"+x.Bounds.Height).ToArray(),x=>smart.Monitor=x);
            Metric("a",T("悬浮条第三列","Compact · third field"),smart.SlotA,x=>smart.SlotA=x);
            Metric("b",T("悬浮条第四列","Compact · fourth field"),smart.SlotB,x=>smart.SlotB=x);
            Switch("bar",T("任务栏常驻显示","Taskbar strip"),Edit.Band,x=>Edit.Band=x);
            Metric("right",T("任务栏右侧指标","Taskbar · right field"),smart.Band,x=>smart.Band=x);
            Choose("place",T("任务栏位置","Strip position"),options.Placement,new[]{"auto","left","right"},
                options.Language=="en"?new[]{"Auto","Near left","Near right"}:new[]{"自动避让","紧邻左侧","紧邻右侧"},x=>options.Placement=x,
                T("自动寻找空位，空间不足时紧邻任务栏","Auto looks for free space before docking outside."));
            Switch("full",T("全屏时自动收起任务栏条","Hide strip in fullscreen"),smart.HideInFullscreen,x=>smart.HideInFullscreen=x);
        }
        void Alerts() {
            Switch("mute",T("通知静音","Mute notifications"),Edit.Muted,x=>Edit.Muted=x,T("静音后仍可在通知中心查看记录","Events stay in the inbox."));
            Switch("background",T("仅提醒后台任务","Background alerts only"),Edit.Background,x=>Edit.Background=x);
            var list=new StackPanel{Orientation=Orientation.Horizontal};
            foreach(int n in new[]{50,20,10,5}) {
                int value=n;
                var button=Item("quota."+n,n+"%",()=>{
                    if(value==50) options.Notify50=!options.Notify50;
                    if(value==20) options.Notify20=!options.Notify20;
                    if(value==10) options.Notify10=!options.Notify10;
                    if(value==5) options.Notify5=!options.Notify5;
                    RefreshOptions();
                });
                Action draw=()=>{Ui.Active(button,options.Threshold(value));button.Content=(options.Threshold(value)?"✓  ":"")+value+"%";};
                selections.Add(draw);draw();list.Children.Add(button);
            }
            Row(T("剩余额度提醒","Quota thresholds"),T("可多选。跨过多档只通知最低一档。","Multiple choices. One alert per crossing."),list);
            Choose("spike",T("非缓存消耗突增","Uncached input spike"),options.Spike,new[]{2,3,4,5,8},new[]{"2×","3×","4×","5×","8×"},x=>options.Spike=x,
                T("近 10 分钟均速与此前 60 分钟相比","Compare the latest 10 min to the prior 60 min."));
            Choose("drop",T("缓存命中率下降","Cache hit drop"),options.Drop,new[]{5,10,15,20,30},null,x=>options.Drop=x,
                T("单位为百分点，原命中率至少 50%","Percentage points, from at least 50%."));
            Choose("cooldown",T("同一项目异常提醒间隔","Alert cooldown"),options.Cooldown,new[]{5,15,30,60,120},null,x=>options.Cooldown=x,
                T("单位为分钟，持续异常不会重复提醒","Minutes. A persistent anomaly alerts only once."));
            Copy(T("项目异常仍需达到最低请求与输入量。快速消耗、低缓存和低输出提示均供排查，实际扣减请以账户额度为准。",
                "Minimum sample requirements still apply. Project warnings do not measure the account quota."));
        }
        void Performance() {
            Choose("power",T("后台模式","Background mode"),options.Power,new[]{"auto","fast","eco"},
                options.Language=="en"?new[]{"Adaptive","Live","Eco"}:new[]{"自适应","实时优先","低功耗"},x=>options.Power=x,
                T("默认在 90 秒没有活动后降频","Default slows down after 90 s without activity."));
            Switch("battery",T("使用电池时切换到低功耗","Use eco on battery"),options.Battery,x=>options.Battery=x,
                T("接通电源后恢复选定模式","Restores the selected mode when plugged in."));
            Choose("active",T("活跃时刷新","Active refresh"),options.ActiveSeconds,new[]{1,2,3,5},new[]{"1 s","2 s","3 s","5 s"},x=>options.ActiveSeconds=x);
            Choose("idlePoll",T("空闲时刷新","Idle refresh"),options.IdleSeconds,new[]{5,10,15,30},new[]{"5 s","10 s","15 s","30 s"},x=>options.IdleSeconds=x);
            Choose("query",T("账户同步间隔","Account read interval"),options.QueryMinutes,new[]{5,10,15,30},new[]{"5 min","10 min","15 min","30 min"},x=>options.QueryMinutes=x,
                T("仅在线时生效，手动刷新不受限制","Online only. Manual refresh is immediate."));
            Switch("maintenance",T("清理已移除会话的索引","Prune orphan indexes"),options.Maintain,x=>options.Maintain=x,
                T("仅处理本目录对应的 Pulse 缓存，保留原始日志。","Only verified cache entries for this directory."));
            Copy(T("低功耗模式使用单线程读取，活跃刷新不快于 3 秒，空闲不快于 20 秒，账户查询至少间隔 20 分钟。目录监听不可用时会缩短复查间隔。",
                "Eco reads files sequentially and refreshes at 3 s when active, 20 s when idle and 20 min for account data, or slower. Shorter polling is used when directory watching fails."));
        }
        void Data() {
            var select=new StackPanel{Orientation=Orientation.Horizontal};
            var browse=Item("folder",T("选择目录","Browse"),()=>{
                using(var dialog=new Forms.FolderBrowserDialog{ShowNewFolderButton=false,Description=T("选择 Codex 根目录或 sessions 目录","Choose a Codex home or sessions folder")}) {
                    if(dialog.ShowDialog()!=Forms.DialogResult.OK) return;
                    var path=PulseOptions.ParseDirectory(dialog.SelectedPath);
                    if(path!=null && !Directory.Exists(Path.Combine(path,"sessions")) && !Directory.Exists(Path.Combine(path,"archived_sessions"))) {
                        Status(T("未找到 sessions 或 archived_sessions","No sessions or archived_sessions directory."),true);return;
                    }
                    options.CustomRoot=path;Go(4);
                }
            });
            select.Children.Add(browse);
            select.Children.Add(Item("defaultRoot",T("恢复默认","Default"),()=>{options.CustomRoot=null;Go(4);}));
            Row(T("会话目录","Session location"),options.Root(),select);
            Copy(T("切换目录后会重新匹配会话。为避免把两个来源混在一起，自选目录只读取本机日志，不查询当前账户。",
                "Changing directory resets the session match. Custom directories disable account access to keep sources separate."));
            var reindex=Item("rebuild",T("重建索引","Rebuild index"),()=>Status(rebuild()));
            Row(T("重新读取原始日志","Rescan local files"),T("立即执行，只操作当前生效的目录","Immediate, uses the active directory."),reindex);
            Row(T("导出脱敏自检报告","Export diagnostics"),T("仅包含运行指标和状态，JSON 文件","JSON with status and counters only"),Item("export",T("导出 JSON","Export JSON"),Export));
            Copy(T("Pulse 不读取 auth.json，不发送会话正文、代码或工具参数。在线模式仅通过 Codex 客户端初始化和读取额度、按日用量。关闭账户同步后不会再发起新查询。",
                   "Pulse does not read auth.json or send prompts, code or tool arguments. The Codex client is used only to read quota and daily usage when enabled."));
        }
        void Export() {
            var dlg=new SaveFileDialog{Title=T("导出监控自检报告","Export monitor health"),Filter="JSON (*.json)|*.json",
                FileName="Pulse-health-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",Ui.En)+".json",OverwritePrompt=true};
            if(dlg.ShowDialog(Win)!=true) return;
            try {File.WriteAllText(dlg.FileName,Json.Codec.Serialize(health()),new System.Text.UTF8Encoding(false));Status(T("已导出脱敏报告","Report exported."));}
            catch(Exception ex) {Status(T("导出失败","Export failed")+" · "+ex.GetType().Name,true);}
        }

        void Diagnostics() {
            var h=health();
            rows.Children.Clear();
            var tiles=new UniformGrid{Columns=4,Margin=new Thickness(0,0,0,7)};
            Action<string,string,string> tile=(name,value,tint)=>{
                var stack=new StackPanel();
                stack.Children.Add(Ui.Label(name,11,"Quiet"));
                var label=Ui.Label(value,19,tint);
                label.Margin=new Thickness(0,3,0,0);label.FontWeight=FontWeights.SemiBold;stack.Children.Add(label);
                tiles.Children.Add(new Border{Background=Ui.Color("Surface"),Child=stack,CornerRadius=new CornerRadius(10),
                    Padding=new Thickness(12,9,8,10),Margin=new Thickness(0,0,5,0)});
            };
            tile(T("CPU · 整机占比","CPU · system"),h.CpuPercent.HasValue?h.CpuPercent.Value.ToString("0.###",Ui.En)+"%":T("采样中","Sampling"),"Blue");
            ((Border)tiles.Children[0]).ToolTip="整机 "+h.LogicalProcessors+" 个逻辑处理器   ·   单核口径 "+
                (h.CorePercent.HasValue?h.CorePercent.Value.ToString("0.###",Ui.En)+"%":"—");
            tile(T("工作集","Working set"),h.WorkingMB.ToString("0.#",Ui.En)+" MB","Ink");
            tile(T("上次增量扫描","Last update"),h.LastIncrementAt>0?h.LastIncrementMs+" ms":"—","Violet");
            tile(T("监控 Token","Monitor tokens"),h.Traffic.ModelTokens.HasValue?"0":"—","Mint");
            rows.Children.Add(tiles);
            var rpc=Ui.Label(T("今日账户读取    额度 ","Account reads today    Quota ")+h.Traffic.Limits+T(" 次    ·    按日用量 ","    ·    Daily usage ")+
                h.Traffic.Usage+T(" 次    ·    首次扫描 ","    ·    First scan ")+h.StartupMs+" ms",12,"Quiet");
            rpc.Margin=new Thickness(3,1,0,8);rows.Children.Add(rpc);
            var table=new StackPanel();
            int n=0;
            foreach(var line in h.Checks) {
                var grid=new Grid{MinHeight=36};
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(98)});
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(111)});
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var k=Ui.Label(line.Name,12,"Ink");k.FontWeight=FontWeights.SemiBold;grid.Children.Add(k);
                var s=Ui.Label(line.State,12,line.Warn?"Amber":"Mint");s.ToolTip=line.State;Grid.SetColumn(s,1);grid.Children.Add(s);
                var value=Ui.Label(line.Detail,11,"Quiet");value.ToolTip=line.Detail;value.TextWrapping=TextWrapping.Wrap;
                value.Margin=new Thickness(0,5,0,5);Grid.SetColumn(value,2);grid.Children.Add(value);
                table.Children.Add(new Border{Child=grid,BorderBrush=Ui.Color("Stroke"),BorderThickness=new Thickness(0,n++==0?0:1,0,0)});
            }
            rows.Children.Add(new Border{Child=table,Background=Ui.Color("Surface"),CornerRadius=new CornerRadius(10),Padding=new Thickness(13,3,10,3)});
            var foot=new DockPanel{Margin=new Thickness(1,7,0,0)};
            var button=Item("saveHealth",T("导出 JSON","Export JSON"),Export);Ui.Active(button,true);
            DockPanel.SetDock(button,Dock.Right);foot.Children.Add(button);
            var left=Ui.Label(Clock.Local(h.At).ToString("HH:mm:ss",Ui.En)+T(" 更新    ·    已处理 ","    ·    Updates ")+h.Changes+
                T(" 次变化    ·    私有内存 ","    ·    Private ")+h.PrivateMB.ToString("0.#",Ui.En)+" MB",11,"Muted");
            foot.Children.Add(left);rows.Children.Add(foot);
        }
    }
}
