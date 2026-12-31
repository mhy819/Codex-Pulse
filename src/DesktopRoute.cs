using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Pulse {
    // Read the desktop's saved navigation entry, never its prompt history.
    // Use the Windows SQLite library in read-only mode so WAL updates remain visible.
    internal static class DesktopRoute {
        const string Sqlite="winsqlite3.dll";
        [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
        static extern int sqlite3_open_v2(byte[] name,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
        static extern int sqlite3_close(IntPtr db);
        [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int sqlite3_prepare16_v2(IntPtr db,string query,int len,out IntPtr stmt,IntPtr tail);
        [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
        static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
        static extern IntPtr sqlite3_column_text16(IntPtr stmt,int index);
        [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
        static extern int sqlite3_finalize(IntPtr stmt);

        static string Scalar(IntPtr db,string sql) {
            IntPtr stmt;
            if (sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero)!=0) return null;
            try {
                string result=null;
                int code;
                while ((code=sqlite3_step(stmt))==100) {
                    string s=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0));
                    if (result!=null && s!=result) return null;
                    result=s;
                }
                return code==101?result:null;
            } finally { sqlite3_finalize(stmt); }
        }

        internal static string Parse(string value,Func<string,string> resolve) {
            if (String.IsNullOrEmpty(value)) return null;
            string route=Json.Parse(value).Str("route");
            if (route==null) return null;
            var match=Regex.Match(route,@"^/local/([^/?#]+)(?:[/?#]|$)");
            if (!match.Success) return null;
            string id=Uri.UnescapeDataString(match.Groups[1].Value);
            if (id.StartsWith("client-new-thread:",StringComparison.Ordinal)) id=resolve(id);
            Guid guid;
            return Guid.TryParseExact(id,"D",out guid)?guid.ToString("D"):null;
        }
        public static string Read(string home) {
            IntPtr db=IntPtr.Zero;
            try {
                string path=Path.Combine(home,".codex-global-state.sqlite");
                if (!File.Exists(path)) return null;
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero)!=0) return null;
                string route=Scalar(db,"SELECT value FROM settings WHERE key='desktop-last-route-v1' LIMIT 2");
                return Parse(route,id=>{
                    var bindings=Scalar(db,"SELECT value FROM settings WHERE key='client-thread-bindings-v1' LIMIT 2");
                    return bindings==null?null:Json.Parse(bindings).Str(id);
                });
            } catch (Exception) {
                // The GUI also works on CLI-only machines and unknown desktop versions.
                return null;
            } finally { if (db!=IntPtr.Zero) sqlite3_close(db); }
        }
    }

    internal static class LiveReport {
        public static object Summary(ThreadStats t,long asOfMs,int seconds,bool history) {
            if (t==null) return null;
            long now=asOfMs/1000;
            var live=t.Live;
            return new {
                id=t.Id, root=t.Root, model=t.Model, archived=t.Archived,
                status=live.Status(now), active=live.Active(now), lastOrdinal=live.LastOrdinal,
                lastActivityMs=live.Activity, context=live.HasContext?new {
                    used=live.Context, capacity=live.Window, remaining=Math.Max(0,live.Window-live.Context),
                    percent=live.Percent, source=live.ContextSource, atMs=live.ContextAt
                }:null,
                turn=live.Turn, turnThroughput=live.Turn==null?null:live.Turn.Throughput(asOfMs),
                signal=SpeedSignal.Read(t,asOfMs),
                previous=history?live.Previous:null,
                outputPerSecond=Snapshot.Speed(t.Recent,now,seconds),
                outputPerSecond10s=Snapshot.Speed(t.Recent,now,10),
                outputPerSecond1s=Snapshot.Speed(t.Recent,now,1)
            };
        }
    }
}
