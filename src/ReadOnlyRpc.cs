using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace Pulse {
    internal sealed class Traffic {
        public string Day;
        public int Started,Limits,Usage,Blocked;
        // Counts describe successful writes by this process, not token usage
        // printed by Codex for unrelated user work.
        public Dictionary<string,int> Sent=new Dictionary<string,int>();
        public int ModelRequests {
            get {return Sent.Where(p=>p.Key!="initialize" && p.Key!="initialized" &&
                p.Key!="account/rateLimits/read" && p.Key!="account/usage/read").Sum(p=>p.Value);}
        }
        public int? ModelTokens {get{return ModelRequests==0?(int?)0:null;}}
    }
    // Sole write boundary for the child app-server. Only prebuilt messages can
    // cross it. No text, arbitrary method, thread identifier or params are accepted.
    internal sealed class ReadOnlyRpc {
        readonly object guard=new object();
        readonly Func<string> date;
        readonly string path;
        Traffic today=new Traffic();
        public static readonly ReadOnlyRpc Current=new ReadOnlyRpc();
        internal ReadOnlyRpc(Func<string> day=null,string dailyFile=null) {
            date=day??(()=>LocalRange.Date(DateTime.Now));path=dailyFile;
            if(path!=null) {
                try {
                    var last=Json.Codec.Deserialize<Traffic>(File.ReadAllText(path));
                    if(last!=null && last.Day==date() && last.Sent!=null) today=last;
                } catch(Exception) {}
            }
        }
        public Traffic Snapshot() {
            lock(guard) {
                Roll();
                return new Traffic{Day=today.Day,Started=today.Started,Limits=today.Limits,Usage=today.Usage,
                    Blocked=today.Blocked,Sent=new Dictionary<string,int>(today.Sent)};
            }
        }
        void Roll() {
            string day=date();
            if(today.Day!=day) today=new Traffic{Day=day};
        }
        public void Persist() {
            if(path==null) return;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,Json.Codec.Serialize(Snapshot()));
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal void Write(TextWriter destination,string method) {
            string packet;
            switch(method) {
                case "initialize": packet=@"{""method"":""initialize"",""id"":1,""params"":{""clientInfo"":{""name"":""codex_pulse"",""title"":""Codex Pulse"",""version"":""1.6.1""}}}";break;
                case "initialized": packet=@"{""method"":""initialized""}";break;
                case "account/rateLimits/read": packet=@"{""method"":""account/rateLimits/read"",""id"":2}";break;
                case "account/usage/read": packet=@"{""method"":""account/usage/read"",""id"":3}";break;
                default:
                    lock(guard){Roll();today.Blocked++;}
                    throw new InvalidOperationException("只允许握手和账户只读查询");
            }
            destination.WriteLine(packet);destination.Flush();
            lock(guard) {
                Roll();
                int count;
                today.Sent.TryGetValue(method,out count);today.Sent[method]=count+1;
                if(method=="initialize") today.Started++;
                if(method=="account/rateLimits/read") today.Limits++;
                if(method=="account/usage/read") today.Usage++;
            }
        }
    }
}
