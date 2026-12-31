using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Pulse {
    // The bundled x64 library is loaded from next to this executable only.
    internal static class Zstd {
        const string Lib = "libzstd.dll";
        [StructLayout(LayoutKind.Sequential)]
        struct Buffer { public IntPtr Data; public UIntPtr Size, Pos; }
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr ZSTD_createDStream();
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern UIntPtr ZSTD_initDStream(IntPtr p);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern UIntPtr ZSTD_freeDStream(IntPtr p);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern UIntPtr ZSTD_decompressStream(IntPtr p, ref Buffer output, ref Buffer input);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern uint ZSTD_isError(UIntPtr code);
        static void Check(UIntPtr result) {
            if (ZSTD_isError(result) != 0) throw new InvalidDataException("无法解压 zstd");
        }
        public static void Decode(Stream file, Action<byte[], int> receive) {
            if (!File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Lib))) throw new DllNotFoundException(Lib);
            IntPtr stream = ZSTD_createDStream();
            if (stream == IntPtr.Zero) throw new OutOfMemoryException();
            byte[] input = new byte[131072], output = new byte[131072];
            var a = GCHandle.Alloc(input,GCHandleType.Pinned);
            var b = GCHandle.Alloc(output,GCHandleType.Pinned);
            try {
                UIntPtr result = ZSTD_initDStream(stream);
                Check(result);
                int n;
                while ((n=file.Read(input,0,input.Length)) > 0) {
                    var src = new Buffer { Data=a.AddrOfPinnedObject(), Size=(UIntPtr)n };
                    while (src.Pos.ToUInt64() < (ulong)n) {
                        var dst = new Buffer { Data=b.AddrOfPinnedObject(), Size=(UIntPtr)output.Length };
                        result = ZSTD_decompressStream(stream, ref dst, ref src);
                        Check(result);
                        if (dst.Pos != UIntPtr.Zero) receive(output, (int)dst.Pos.ToUInt32());
                    }
                }
                if (result != UIntPtr.Zero) throw new InvalidDataException("压缩文件不完整");
            } finally {
                a.Free(); b.Free(); ZSTD_freeDStream(stream);
            }
        }
    }

    internal static class Rollout {
        static readonly Regex Identifier = new Regex(@"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");
        internal static string IdFromName(string path) {
            var name = Path.GetFileName(path);
            var match = Identifier.Match(name);
            return match.Success ? match.Value : name.Replace(".zst","").Replace(".jsonl","");
        }
        static string ProjectName(string cwd) {
            if (string.IsNullOrWhiteSpace(cwd)) return null;
            string path = cwd.Replace('\\','/').TrimEnd('/');
            return path.Substring(path.LastIndexOf('/')+1);
        }

        // A fork can contain the parent's session_meta and historical counters.
        // Only the first session_meta owns this file. A continuation can start at ordinal > 0.
        internal static void Apply(FileState f, Map item) {
            Map p = item.Obj("payload");
            string type = item.Str("type");
            if (p == null) return;
            if (type == "session_meta") {
                if (!f.Metadata) {
                    f.Metadata = true;
                    f.Id = p.Str("id") ?? p.Str("thread_id") ?? f.Id;
                    f.Root = p.Str("session_id") ?? f.Id;
                    f.Fork = p.Get("forked_from_id") != null || p.Get("parent_thread_id") != null;
                    f.HistoryStart = p.Num("subagent_history_start_ordinal");
                    string cwd=ProjectPath.Normalize(p.Str("cwd"));
                    f.Project = ProjectName(cwd);
                    f.ProjectKey = ProjectPath.Key(cwd);
                }
                return;
            }
            if (item.Num("ordinal",long.MaxValue) < f.HistoryStart) return;
            if (type == "turn_context") {
                f.Model=p.Str("model")??f.Model;
            }
            string iso = item.Str("timestamp");
            long ms=LiveTrack.Ms(iso),at=ms/1000;
            if (at <= 0) { f.BadLines++; return; }
            if (f.Metadata && p.Str("thread_id")!=null && p.Str("thread_id")!=f.Id) return;
            f.Tracking.Observe(item,ms);
            if (type == "token_usage_record") {
                var usage = Usage.Read(p.Obj("usage"));
                if (usage == null) return;
                string owner = p.Str("thread_id");
                if (!f.Metadata && !string.IsNullOrEmpty(owner)) f.Id = owner;
                if (owner != null && f.Id != owner) return;
                f.Root = p.Str("session_id") ?? f.Root ?? f.Id;
                f.Model = p.Str("model") ?? f.Model;
                string key = p.Str("response_id");
                if (string.IsNullOrEmpty(key)) key = f.Id + "/" + iso + "/" + item.Num("ordinal") + "/" + usage.Total;
                // Reconcile a mirror published before the first request record.
                long mirrorMs=0;
                if (!f.Modern && f.Events.Count > 0) {
                    var prev = f.Events[f.Events.Count-1];
                    var thread = p.Obj("thread_token_usage");
                    if (prev.Count.Total == usage.Total && prev.Count.Output==usage.Output && Math.Abs(prev.At-at) <= 5 &&
                        (thread == null || (f.Last != null && thread.Num("total_tokens") == f.Last.Total))) {
                        if (f.Tracking.ReplaceMirror(prev.Key,key,ms)) mirrorMs=prev.MeasureMs;
                        f.Events.RemoveAt(f.Events.Count-1);
                    }
                }
                f.Modern = true;
                var sample=new Sample { At=at, AtMs=ms, TurnId=p.Str("turn_id"), Key=key, Count=usage,
                    MeasureMs=mirrorMs,Window=f.Tracking.Window,Model=f.Model };
                f.Events.Add(sample);
                f.Tracking.Count(sample,ms);
                return;
            }
            if (type != "event_msg" || p.Str("type") != "token_count") return;
            var quota = Quota.From(p.Obj("rate_limits"),at,"会话记录");
            if (quota != null) {
                f.Quota = Quota.Newer(f.Quota,quota);
                f.Quotas.Add(quota);
            }
            // In current clients token_count is a second view of the same requests.
            if (f.Modern) return;
            var info = p.Obj("info");
            var current = Usage.Read(info.Obj("total_token_usage"));
            var last = Usage.Read(info.Obj("last_token_usage"));
            Usage amount = last;
            if (current != null) {
                Usage before = f.Last;
                f.Last=current;
                // Older clients can report a nonzero context estimate in last
                // with a zero cumulative usage and no input or output tokens.
                if (current.Total==0) return;
                if (before == null) {
                    if (f.Fork && (last == null || current.Total > last.Total)) return;
                    amount = last ?? current;
                } else if (current.Total == before.Total) {
                    return;
                } else if (current.Total > before.Total) {
                    amount = current.Delta(before);
                }
            }
            if (amount == null || amount.Total == 0) return;
            var legacy=new Sample { At=at, AtMs=ms, Key=f.Id + "/" + iso + "/" + (current ?? amount).Total, Count=amount,
                Model=f.Model,Window=f.Tracking.Window };
            f.Events.Add(legacy);
            f.Tracking.Count(legacy,ms);
        }

        // Read byte ranges, not StreamReader.Position. Incomplete UTF-8/JSON lines are
        // retried at the next append. Large tool outputs never become managed strings.
        sealed class Lines {
            const int Max = 2097152;
            readonly FileState state;
            byte[] line = new byte[2048];
            int used;
            bool skip, oversized;
            long position;
            public Lines(FileState f) { state=f; position=f.Offset; }
            static bool Contains(byte[] bytes,int start,int length,string fragment) {
                int end = start + Math.Min(length, 320) - fragment.Length;
                for (int i=start; i<=end; ++i) {
                    if (bytes[i] != (byte)fragment[0]) continue;
                    int j = 1;
                    while (j < fragment.Length && bytes[i+j] == (byte)fragment[j]) j++;
                    if (j == fragment.Length) return true;
                }
                return false;
            }
            // Discard long tool results before JSON deserialization. The event's
            // call_id is written before its output. Keep the timestamp and ordinal.
            bool HeaderOnly(byte[] bytes,int offset,int n,EventReader.Route route) {
                bool result=route==EventReader.Route.ToolResult;
                if (!result && route!=EventReader.Route.Compact) return false;
                string prefix=Encoding.UTF8.GetString(bytes,offset,Math.Min(n,768));
                int marker=prefix.IndexOf(result?",\"output\":" : "\"payload\":",StringComparison.Ordinal);
                if (marker<0 || (result && !prefix.Substring(0,marker).Contains("\"call_id\""))) return false;
                var header=Encoding.UTF8.GetBytes(prefix.Substring(0,marker)+(result?"}}":"\"payload\":{}}"));
                var record=EventReader.Read(header,0,header.Length);
                // Compacted records may contain a full replacement transcript.
                // Keep only the response id for excluding the summarizer from
                // the before/after comparison, without decoding the body.
                if (!result) {
                    const string tag="\"compaction_response_id\":\"";
                    for (int i=offset+n-tag.Length-1;i>=offset;i--) {
                        if (bytes[i]!='"' || bytes[i+1]!='c') continue;
                        int j=2;
                        while(j<tag.Length && bytes[i+j]==tag[j]) j++;
                        if (j!=tag.Length) continue;
                        int first=i+j, end=Array.IndexOf(bytes,(byte)'"',first,Math.Min(256,offset+n-first));
                        if (end>first) {
                            var value=Encoding.UTF8.GetString(bytes,first,end-first);
                            if (Regex.IsMatch(value,@"^[a-zA-Z0-9_.:-]+$")) record.Obj("payload")["compaction_response_id"]=value;
                        }
                        break;
                    }
                }
                Apply(state,record);
                return true;
            }
            void Process(byte[] bytes,int offset,int n) {
                try {
                    if(n==0) return;
                    var route=EventReader.Probe(bytes,offset,n);
                    if(route==EventReader.Route.Ignore || n>1024 && HeaderOnly(bytes,offset,n,route)) return;
                    var row=EventReader.Read(bytes,offset,n);
                    if(route!=EventReader.Route.Unknown || EventReader.Relevant(row)) Apply(state,row);
                }
                catch (ArgumentException) { state.BadLines++; }
                catch (InvalidOperationException) { state.BadLines++; }
                catch (FormatException) { state.BadLines++; }
                catch (OverflowException) { state.BadLines++; }
            }
            void FinishOversized() {
                if (!oversized) return;
                var route=EventReader.Probe(line,0,used);
                if(route==EventReader.Route.Ignore) return;
                try { if (!HeaderOnly(line,0,used,route)) state.BadLines++; }
                catch (ArgumentException) { state.BadLines++; }
                catch (InvalidOperationException) { state.BadLines++; }
            }
            static bool OutputPrefix(byte[] block,int start,int length) {
                if(length<1024) return false;
                int marker=Encoding.UTF8.GetString(block,start,768).IndexOf(",\"output\":",StringComparison.Ordinal);
                return marker>0 && Contains(block,start,marker,"\"call_id\"");
            }
            // Framework Array.IndexOf(byte[]) is expensive on multi-megabyte
            // tool responses. Search the pinned read buffer, never past length.
            [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl)]
            static extern IntPtr memchr(IntPtr data,int value,UIntPtr length);
            public void Push(byte[] bytes,int length) {
                var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
                try { Split(bytes,length,pin.AddrOfPinnedObject()); }
                finally { pin.Free(); }
            }
            void Split(byte[] bytes,int length,IntPtr address) {
                int start=0;
                while (start < length) {
                    var found=memchr(IntPtr.Add(address,start),10,(UIntPtr)(length-start));
                    int lf=found==IntPtr.Zero?-1:(int)(found.ToInt64()-address.ToInt64());
                    int n = (lf < 0 ? length : lf) - start;
                    if (!skip) {
                        if (used == 0 && lf >= 0) Process(bytes,start,n);
                        else {
                            var route=used==0 && n>=320?EventReader.Probe(bytes,start,n):EventReader.Route.Unknown;
                            if (route==EventReader.Route.Ignore) skip=true;
                            else if(route==EventReader.Route.ToolResult && OutputPrefix(bytes,start,n)) {
                                // Delay processing until the final LF. Only a small
                                // header is needed, even for a multi-MB tool result.
                                used=1024;
                                Buffer.BlockCopy(bytes,start,line,0,used);
                                skip=oversized=true;
                            }
                            else if (used + n > Max) {
                                skip=oversized=true;
                            }
                            else {
                                if (used+n > line.Length) Array.Resize(ref line,Math.Max(used+n,line.Length*2));
                                Buffer.BlockCopy(bytes,start,line,used,n);
                                used+=n;
                                if (lf >= 0) Process(line,0,used);
                            }
                        }
                    }
                    position += n;
                    if (lf < 0) break;
                    state.Offset = ++position;
                    FinishOversized();
                    used=0; skip=oversized=false;
                    start=lf+1;
                }
            }
            public void FinishArchive() { if (used > 0 && !skip) Process(line,0,used); else FinishOversized(); }
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileIdentity {
            public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out FileIdentity info);

        // Probe the same open handle we will parse. Include the old boundary,
        // not the end of today's file, and never persist source bytes. Read the
        // complete prefix up to 20 KiB and five evenly spaced blocks thereafter.
        static string Signature(FileStream file,FileIdentity info,long offset,byte[] scratch) {
            const int block=4096, probes=5;
            int used=0;
            foreach(uint word in new[]{info.Volume,info.IndexHigh,info.IndexLow,info.CreatedHigh,info.CreatedLow}) {
                for(int i=0;i<32;i+=8) scratch[used++]=(byte)(word>>i);
            }
            int count=offset<=block*probes?1:probes;
            for(int i=0;i<count;i++) {
                long at=count==1?0:(offset-block)/(probes-1)*i;
                if(i==probes-1) at=offset-block;
                file.Seek(at,SeekOrigin.Begin);
                int left=count==1?(int)offset:block;
                while(left>0) {
                    int n=file.Read(scratch,used,left);
                    if(n<=0) throw new EndOfStreamException();
                    used+=n;left-=n;
                }
            }
            using(var hash=new SHA256CryptoServiceProvider()) return Convert.ToBase64String(hash.ComputeHash(scratch,0,used));
        }
        public static FileState Read(FileInfo fi, FileState previous, byte[] buffer,out bool parsed) {
            bool compressed = fi.Extension.Equals(".zst",StringComparison.OrdinalIgnoreCase);
            long size=fi.Length, modified=fi.LastWriteTimeUtc.Ticks, created=fi.CreationTimeUtc.Ticks;
            var f=previous;
            parsed=false;
            using (var file = new FileStream(fi.FullName, FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,
                                            4096,previous==null?FileOptions.SequentialScan:FileOptions.None)) {
                FileIdentity info;
                if(GetFileInformationByHandle(file.SafeFileHandle,out info)) {
                    size=((long)info.SizeHigh<<32)|info.SizeLow;
                    created=DateTime.FromFileTimeUtc(((long)info.CreatedHigh<<32)|info.CreatedLow).Ticks;
                    modified=DateTime.FromFileTimeUtc(((long)info.WriteHigh<<32)|info.WriteLow).Ticks;
                }
                bool verified=f!=null && f.Size<=size && f.Modified<=modified && f.Created==created &&
                    f.Offset<=size && f.Signature!=null && Signature(file,info,f.Offset,buffer)==f.Signature;
                if(verified && f.Size==size && f.Modified==modified) return f;
                if(!verified || compressed || f.Size==size) {
                    string id=IdFromName(fi.Name);
                    f=new FileState { Id=id, Root=id };
                }
                parsed=true;
                int priorSample=f.Events.Count,priorQuota=f.Quotas.Count;
                var lines = new Lines(f);
                file.Seek(f.Offset,SeekOrigin.Begin);
                if (compressed) {
                    Zstd.Decode(file,lines.Push);
                    lines.FinishArchive();
                    f.Offset = size;
                } else {
                    long remaining = size - f.Offset;
                    while (remaining > 0) {
                        int n=file.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
                        if (n == 0) throw new EndOfStreamException();
                        lines.Push(buffer,n);
                        remaining -= n;
                    }
                }
                f.Signature=Signature(file,info,f.Offset,buffer);
                f.Modified=modified;f.Size=size;f.Created=created;
                f.ShareMetadata(priorSample,priorQuota);
            }
            return f;
        }
    }
}
