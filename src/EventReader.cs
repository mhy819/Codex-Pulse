using System;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    // Narrow JSON projection for the high-volume rollout stream. Unknown property
    // values are traversed without constructing strings, arrays or subtrees.
    // Unusual escapes and formats use the framework JSON decoder.
    internal struct EventReader {
        readonly byte[] bytes;
        int pos;
        readonly int end;
        static readonly Dictionary<int,string> fields=Keys();
        static Dictionary<int,string> Keys() {
            var map=new Dictionary<int,string>();
            foreach(var s in ("timestamp ordinal type payload id thread_id turn_id session_id forked_from_id parent_thread_id "+
                 "subagent_history_start_ordinal cwd model response_id usage thread_token_usage info total_token_usage "+
                 "last_token_usage model_context_window input_tokens cached_input_tokens output_tokens reasoning_output_tokens total_tokens "+
                 "rate_limits primary secondary limitId limit_id planType plan_type usedPercent used_percent resetsAt resets_at "+
                 "windowDurationMins window_minutes internal_chat_message_metadata_passthrough create_time effort reasoning_effort "+
                 "item started_at_ms completed_at_ms time_to_first_token_ms duration_ms status error will_retry willRetry "+
                 "call_id name compaction_response_id trigger reason codex_error_info codexErrorInfo").Split(' ')) {
                int code=0;
                foreach(char c in s) code=unchecked(code*31+c);
                map.Add(code,s);
            }
            return map;
        }
        EventReader(byte[] data,int start,int length) {
            bytes=data;pos=start;end=start+length;
        }
        // Only skip a record when its actual type and any required nested
        // types are known. Reordered, escaped, or incomplete headers fall
        // through to the full bounded projection below.
        internal enum Route { Unknown, Read, Ignore, ToolResult, Compact }
        static Route Select(string root,string payload,string item) {
            if(root==null) return Route.Unknown;
            if(root=="response_item") {
                if(payload==null) return Route.Unknown;
                if(payload=="function_call_output" || payload=="custom_tool_call_output") return Route.ToolResult;
                return payload=="function_call" || payload=="custom_tool_call"?Route.Read:Route.Ignore;
            }
            if(root=="event_msg") {
                if(payload==null) return Route.Unknown;
                if(payload=="raw_response_completed" || payload=="thread_settings_applied") return Route.Ignore;
                if(payload!="item_completed") return Route.Read;
                if(item==null) return Route.Unknown;
                return item=="Reasoning" || item=="AgentMessage" || item=="ContextCompaction"?Route.Read:Route.Ignore;
            }
            if(root=="compacted") return Route.Compact;
            return root=="token_usage_record" || root=="session_meta" || root=="turn_context"?Route.Read:Route.Ignore;
        }
        internal static bool Relevant(Map row) {
            var payload=row.Obj("payload");
            return Select(row.Str("type"),payload.Str("type"),payload.Obj("item").Str("type"))!=Route.Ignore;
        }
        // Read scalar siblings until the requested field. Never jump over
        // an object, array or long string while deciding whether to skip it.
        string HeaderType(string child,ref bool stamped) {
            White();
            if(!Eat(child==null?(byte)'{':(byte)',')) return null;
            do {
                White();
                string key=Key(true);
                White();
                if(!Eat(58)) return null;
                White();
                if(child!=null && key==child) return HeaderType(null,ref stamped);
                if(child==null && key=="type") return Eat(34)?Text(true):null;
                if(pos>=end || bytes[pos]==123 || bytes[pos]==91 || key==null) return null;
                Value(false,0);
                if(key=="timestamp") stamped=true;
                White();
            } while(Eat(44));
            return null;
        }
        // Common compact envelope. Consume only exact field boundaries.
        // Alternate layouts still go through HeaderType or the full projection.
        bool Match(string expected) {
            if(end-pos<expected.Length) return false;
            for(int i=0;i<expected.Length;i++) if(bytes[pos+i]!=expected[i]) return false;
            pos+=expected.Length;
            return true;
        }
        string RootType(ref bool stamped) {
            int start=pos;
            if(Match("{\"timestamp\":\"")) {
                Text(false);
                if(Match(",\"ordinal\":")) Number(false);
                if(Match(",\"type\":\"")) {
                    stamped=true;
                    return Text(true);
                }
                pos=start;
            }
            return HeaderType(null,ref stamped);
        }
        internal static Route Probe(byte[] data,int start,int length) {
            var reader=new EventReader(data,start,Math.Min(length,320));
            try {
                bool stamped=false;
                string root=reader.RootType(ref stamped);
                string payload=null;
                if(root=="response_item" || root=="event_msg")
                    payload=reader.Match(",\"payload\":{\"type\":\"")?reader.Text(true):reader.HeaderType("payload",ref stamped);
                string item=payload=="item_completed"?reader.HeaderType("item",ref stamped):null;
                var route=Select(root,payload,item);
                return !stamped && (route==Route.ToolResult || route==Route.Compact)?Route.Unknown:route;
            } catch(FormatException) {return Route.Unknown;}
              catch(ArgumentException) {return Route.Unknown;}
              catch(InvalidOperationException) {return Route.Unknown;}
        }
        public static Map Read(byte[] data,int start,int length) {
            var reader=new EventReader(data,start,length);
            try {
                var result=reader.Value(true,0) as Map;
                reader.White();
                if (result!=null && reader.pos==reader.end) return result;
            } catch(FormatException) {} catch(OverflowException) {}
            return Json.Parse(Encoding.UTF8.GetString(data,start,length));
        }
        void White() {
            while(pos<end && (bytes[pos]==32 || bytes[pos]==9 || bytes[pos]==10 || bytes[pos]==13)) ++pos;
        }
        bool Eat(byte tag) {
            if (pos>=end || bytes[pos]!=tag) return false;
            ++pos;
            return true;
        }
        string Key(bool keep) {
            if (!Eat(34)) throw new FormatException();
            int start=pos,hash=0;
            while(pos<end && bytes[pos]!=34) {
                if (bytes[pos]==92 || bytes[pos]<32) throw new FormatException();
                hash=unchecked(hash*31+bytes[pos++]);
            }
            if (!Eat(34)) throw new FormatException();
            string name;
            if (!keep || !fields.TryGetValue(hash,out name) || name.Length!=pos-start-1) return null;
            for(int i=0;i<name.Length;i++) if (bytes[start+i]!=name[i]) return null;
            return name;
        }
        string Text(bool keep) {
            int first=pos;
            bool quoted=false;
            while(pos<end) {
                byte b=bytes[pos++];
                if(b==34) {
                    if (!keep) return null;
                    if (quoted) return Json.Codec.Deserialize<string>(Encoding.UTF8.GetString(bytes,first-1,pos-first+1));
                    return Encoding.UTF8.GetString(bytes,first,pos-first-1);
                }
                if (b<32) throw new FormatException();
                if (b==92) {
                    quoted=true;
                    if (pos>=end) throw new FormatException();
                    byte esc=bytes[pos++];
                    if (esc=='u') {
                        for(int j=0;j<4;j++) {
                            if(pos>=end || !Uri.IsHexDigit((char)bytes[pos++])) throw new FormatException();
                        }
                    } else if (esc!=34 && esc!=92 && esc!=47 && esc!='n' && esc!='r' && esc!='t' && esc!='b' && esc!='f')
                        throw new FormatException();
                }
            }
            throw new FormatException();
        }
        void Literal(string word) {
            for(int i=0;i<word.Length;i++) if (!Eat((byte)word[i])) throw new FormatException();
        }
        void Digits() {
            int start=pos;
            while(pos<end && bytes[pos]>=48 && bytes[pos]<=57) ++pos;
            if(start==pos) throw new FormatException();
        }
        object Number(bool keep) {
            int start=pos;
            bool neg=Eat(45);
            int first=pos;
            if(!Eat(48)) Digits();
            if(pos<end && (bytes[pos]==46 || bytes[pos]==69 || bytes[pos]==101)) {
                if(Eat(46)) Digits();
                if(Eat(69) || Eat(101)) {if (!Eat(43)) Eat(45); Digits();}
                if (!keep) return null;
                // Epoch seconds routinely carry more than 15 significant digits.
                // A Double -> default string round trip loses up to several us,
                // enough to shift the rounded start of a call by one millisecond.
                return decimal.Parse(Encoding.ASCII.GetString(bytes,start,pos-start),NumberStyles.Float,CultureInfo.InvariantCulture);
            }
            if (!keep) return null;
            long n=0;
            for (int i=first;i<pos;i++) n=checked(10*n+(bytes[i]-48));
            return neg?-n:n;
        }
        object Value(bool keep,int depth) {
            White();
            if(depth>100 || pos>=end) throw new FormatException();
            switch(bytes[pos]) {
                case 123:
                    ++pos;
                    var m=keep?new Map():null;
                    White();
                    if(Eat(125)) return m;
                    do {
                        White();
                        var key=Key(keep);
                        if (key=="codex_error_info" || key=="codexErrorInfo") throw new FormatException();
                        White();
                        if(!Eat(58)) throw new FormatException();
                        object v=Value(key!=null,depth+1);
                        if(key!=null) m[key]=v;
                        White();
                    } while(Eat(44));
                    if(!Eat(125)) throw new FormatException();
                    return m;
                case 91:
                    ++pos;
                    White();
                    if(!Eat(93)) {
                        do { Value(false,depth+1); White(); } while(Eat(44));
                        if(!Eat(93)) throw new FormatException();
                    }
                    return keep?(object)new object[0]:null;
                case 34: ++pos;return Text(keep);
                case 110: Literal("null");return null;
                case 116: Literal("true");return true;
                case 102: Literal("false");return false;
                default: return Number(keep);
            }
        }
    }
}
