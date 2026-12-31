using System;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    internal class Account {
        public Quota Limit;
        public string Error;
        public string DaysError;
        public long Time;
        public SortedDictionary<string,long> Days = new SortedDictionary<string,long>();
    }

    // Use an isolated stdio connection. Codex handles login and transport. This client
    // neither opens auth.json nor attaches to or stops the user's running Codex server.
    internal static class AccountClient {
        static long checkedAt;
        static bool available;
        internal static bool Available(long at) {
            if(checkedAt==0 || at<checkedAt || at-checkedAt>=60) {
                try {available=Installed().Any(File.Exists);} catch(Exception){available=false;}
                checkedAt=at;
            }
            return available;
        }
        static IEnumerable<string> Installed() {
            string store=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps") + "\\OpenAI.Codex_";
            var paths=new List<string>();
            foreach (var process in Process.GetProcessesByName("codex")) {
                using (process) {
                    try { paths.Add(process.MainModule.FileName); } catch (Exception) {}
                }
            }
            try {
                using (RegistryKey packages=Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")) {
                    if (packages != null) {
                        foreach (string name in packages.GetSubKeyNames().Where(x=>x.StartsWith("OpenAI.Codex_")).OrderByDescending(x=>x)) {
                            using (var pkg=packages.OpenSubKey(name)) {
                                var dir=pkg.GetValue("PackageRootFolder") as string;
                                if (!string.IsNullOrEmpty(dir)) paths.Add(Path.Combine(dir,"app","Codex.exe"));
                            }
                        }
                    }
                }
            } catch (Exception) {}
            foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase)) {
                if (!path.StartsWith(store,StringComparison.OrdinalIgnoreCase) || !path.Contains("__2p2nqsd0c76g0")) continue;
                if (path.EndsWith(@"\resources\codex.exe",StringComparison.OrdinalIgnoreCase)) yield return path;
                else yield return Path.Combine(Path.GetDirectoryName(path),"resources","codex.exe");
            }
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
                string root=dir.Trim().Trim('"');
                if (root.Length < 3 || root[1]!=':' || root[2]!='\\' ||
                    root.Equals(Environment.CurrentDirectory,StringComparison.OrdinalIgnoreCase)) continue;
                yield return Path.Combine(root,"codex.exe");
            }
        }
        static Map Call(Process p,Stopwatch watch,ReadOnlyRpc rpc,string method,int id) {
            rpc.Write(p.StandardInput,method);
            while (true) {
                int ms = 18000 - (int)watch.ElapsedMilliseconds;
                if (ms<=0) throw new TimeoutException();
                var pending=p.StandardOutput.ReadLineAsync();
                if (!pending.Wait(ms)) throw new TimeoutException();
                if (pending.Result == null) throw new EndOfStreamException();
                var packet=Json.Parse(pending.Result);
                if (packet.Num("id",-1)!=id) continue;
                return packet.Obj("result");
            }
        }

        public static Account Read(bool withDays,ReadOnlyRpc rpc=null) {
            rpc=rpc??ReadOnlyRpc.Current;
            var result=new Account();
            try {
                string exe=Installed().FirstOrDefault(File.Exists);
                if (exe==null) { result.Error="没有找到 Codex CLI"; return result; }
                var options=new ProcessStartInfo(exe,"-s read-only -a never app-server --stdio") {
                    CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,
                    RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                using (var process=Process.Start(options)) {
                    try {
                        process.BeginErrorReadLine();
                        var watch=Stopwatch.StartNew();
                        var init=Call(process,watch,rpc,"initialize",1);
                        if (init==null) { result.Error="CLI 初始化失败"; return result; }
                        rpc.Write(process.StandardInput,"initialized");
                        var r=Call(process,watch,rpc,"account/rateLimits/read",2);
                        result.Time=Clock.Now;
                        result.Limit=Quota.FromRpc(r,result.Time);
                        if (result.Limit==null) result.Error="账户未返回可用的额度窗口";
                        if (withDays) {
                            var a=Call(process,watch,rpc,"account/usage/read",3);
                            var days=a.Get("dailyUsageBuckets") as object[];
                            if (days != null) foreach (var entry in days.OfType<Map>()) {
                                string date=entry.Str("startDate");
                                if (!string.IsNullOrEmpty(date) && entry.Num("tokens",-1)>=0) result.Days[date]=entry.Num("tokens");
                            }
                            if (result.Days.Count==0) result.DaysError="账户未提供按日数据";
                        }
                    } finally {
                        try { process.StandardInput.Close(); } catch (IOException) {}
                        if (!process.WaitForExit(1800)) process.Kill();
                    }
                }
            } catch (Exception e) {
                string status=e is TimeoutException ? "账户查询超时" : "账户查询失败 · "+e.GetType().Name;
                if (result.Limit == null) result.Error=status; else result.DaysError=status;
            } finally {rpc.Persist();}
            return result;
        }
    }
}
