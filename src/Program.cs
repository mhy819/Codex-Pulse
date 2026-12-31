using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("Codex Pulse")]
[assembly: AssemblyDescription("Windows desktop monitor for local Codex usage")]
[assembly: AssemblyProduct("Codex Pulse")]
[assembly: AssemblyCompany("Hanyuan Ma")]
[assembly: AssemblyCopyright("© Hanyuan Ma")]
[assembly: AssemblyVersion("1.6.1.0")]
[assembly: AssemblyFileVersion("1.6.1.0")]
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.AssemblyDirectory | System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace Pulse {
    internal static class Program {
        [STAThread]
        static int Main(string[] args) {
            bool report=args.Contains("--report");
            try {
                if (report) return Report.Run(args);
                string suffix=Locations.Key(Locations.Home);
                if (args.Contains("--exit")) {
                    EventWaitHandle shutdown;
                    if (EventWaitHandle.TryOpenExisting(@"Local\CodexPulse-Exit-"+suffix,out shutdown))
                        using(shutdown) shutdown.Set();
                    return 0;
                }
                bool first;
                using (var mutex=new Mutex(true,@"Local\CodexPulse-"+suffix,out first))
                using (var quit=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CodexPulse-Exit-"+suffix))
                using (var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CodexPulse-Show-"+suffix)) {
                    if (!first) { show.Set();return 0; }
                    var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                    app.Resources=Ui.Load<ResourceDictionary>("Styles.xaml");
                    var board=new Widget(args.Contains("--offline"));
                    var handle=ThreadPool.RegisterWaitForSingleObject(show,(state,waited)=>{
                        app.Dispatcher.BeginInvoke(new Action(board.Show));
                    },null,Timeout.Infinite,false);
                    var shutdown=ThreadPool.RegisterWaitForSingleObject(quit,(state,waited)=>{
                        app.Dispatcher.BeginInvoke(new Action(board.Quit));
                    },null,Timeout.Infinite,true);
                    try {
                        app.Startup+=(s,e)=>board.Start();
                        return app.Run();
                    } finally {
                        handle.Unregister(null);shutdown.Unregister(null);board.Dispose();
                        mutex.ReleaseMutex();
                    }
                }
            } catch (Exception ex) {
                Ui.Log(ex.ToString());
                if (report) Console.Error.WriteLine(ex.ToString());
                else MessageBox.Show("Codex Pulse 无法运行。\n"+ex.Message+"\n诊断记录位于 "+Locations.Data,
                    "Codex Pulse",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
