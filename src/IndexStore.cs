using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;
using System.IO.Compression;

namespace Pulse {
    // A versioned, typed stream. No arbitrary .NET objects or class names are
    // loaded from disk. String identifiers are scoped to one rollout.
    internal sealed class IndexStore {
        const int Magic=0x31495043;
        readonly BinaryReader input;
        readonly BinaryWriter output;
        readonly List<string> strings=new List<string>{null};
        readonly Dictionary<string,int> numbers=new Dictionary<string,int>(StringComparer.Ordinal);
        bool Loading {get{return input!=null;}}
        IndexStore(BinaryReader reader,BinaryWriter writer) {input=reader;output=writer;}
        void Int(ref int x) {if(Loading) x=input.ReadInt32();else output.Write(x);}
        void Long(ref long x) {if(Loading) x=input.ReadInt64();else output.Write(x);}
        void Flag(ref bool x) {if(Loading) x=input.ReadBoolean();else output.Write(x);}
        void Number(ref double x) {if(Loading) x=input.ReadDouble();else output.Write(x);}
        void Optional(ref long? x) {
            bool valid=x.HasValue;Flag(ref valid);
            if(!valid) return;
            long n=x??0;Long(ref n);x=n;
        }
        void Text(ref string value) {
            if(Loading) {
                int i=input.ReadInt32();
                if(i==strings.Count) {
                    int n=input.ReadInt32();
                    if(n<0 || n>1048576) throw new InvalidDataException();
                    var bytes=input.ReadBytes(n);
                    if(bytes.Length!=n) throw new EndOfStreamException();
                    strings.Add(Encoding.UTF8.GetString(bytes));
                }
                value=strings[i];
            } else {
                int i;
                if(value==null) output.Write(0);
                else if(numbers.TryGetValue(value,out i)) output.Write(i);
                else {
                    i=numbers.Count+1;numbers.Add(value,i);
                    output.Write(i);
                    byte[] bytes=Encoding.UTF8.GetBytes(value);
                    output.Write(bytes.Length);output.Write(bytes);
                }
            }
        }
        void Record<T>(ref T value,Action<T> body) where T:class,new() {
            bool present=value!=null;Flag(ref present);
            if(Loading) value=present?new T():null;
            if(present) body(value);
        }
        int Count(int n) {
            Int(ref n);
            if(n<0 || n>4000000) throw new InvalidDataException();
            return n;
        }
        void Many<T>(List<T> target,Action<T> body) where T:class,new() {
            if(Loading) {
                int n=Count(0);
                target.Capacity=Math.Min(32768,n);
                for(int i=0;i<n;i++) {var v=new T();body(v);target.Add(v);}
            } else {
                Count(target.Count);
                foreach(var v in target) body(v);
            }
        }
        void UsageFields(Usage u) {
            Long(ref u.Input);Long(ref u.Cached);Long(ref u.Output);Long(ref u.Reasoning);Long(ref u.Total);Long(ref u.Requests);
        }
        void SampleFields(Sample s) {
            Long(ref s.At);Long(ref s.AtMs);Long(ref s.MeasureMs);Long(ref s.Window);
            Text(ref s.Key);Text(ref s.TurnId);Text(ref s.Model);
            if(Loading) s.Count=new Usage();
            UsageFields(s.Count);
        }
        void QuotaFields(Quota q) {
            Long(ref q.Time);Text(ref q.Plan);Text(ref q.Source);
            Many(q.Windows,w=>{Int(ref w.Minutes); Number(ref w.Remaining);Long(ref w.Reset);});
        }
        void ReadingFields(TurnReading r) {
            Text(ref r.TurnId);Text(ref r.Phase);Text(ref r.FailureKind);
            Long(ref r.StartedMs);Long(ref r.UpdatedMs);Long(ref r.SampleMs);Long(ref r.EndedMs);
            Long(ref r.Output);Long(ref r.MeasuredOutput);Long(ref r.ModelMs);Long(ref r.Responses);
            Int(ref r.Calls);Int(ref r.Fallbacks);Int(ref r.Missing);Int(ref r.Pending);Flag(ref r.HasStart);
        }
        void TraceFields(TurnTrace t) {
            Record(ref t.Reading,ReadingFields);Text(ref t.Model);Text(ref t.Effort);Optional(ref t.FirstMs);Optional(ref t.ReportedMs);
            Many(t.ForStorage(),s=>{Long(ref s.Start);Long(ref s.End);Int(ref s.Kind);Text(ref s.Name);});
            if(Loading && t.Reading!=null && !t.Reading.Running) t.Seal();
        }
        void Events(Compression e) {
            Long(ref e.AtMs);Long(ref e.BeforeMs);Long(ref e.AfterMs);Long(ref e.Before);Long(ref e.After);
            Long(ref e.Window);Long(ref e.Ordinal);Long(ref e.DurationMs);
            Text(ref e.ResponseId);Text(ref e.Marker);Text(ref e.Trigger);Text(ref e.Model);
        }
        void LiveFields(LiveTrack l) {
            Record(ref l.Turn,ReadingFields);Record(ref l.Trace,TraceFields);Many(l.Finished,TraceFields);
            int tools=Count(l.ToolSteps.Count);
            if(Loading) {for(int i=0;i<tools;i++) l.ToolSteps.Add(input.ReadInt32());}
            else foreach(int i in l.ToolSteps) output.Write(i);
            Long(ref l.WaitAt);Long(ref l.QuestionAt);Text(ref l.WaitCall);Many(l.Previous,ReadingFields);
            Long(ref l.Window);Long(ref l.Context);Long(ref l.ContextAt);Long(ref l.Activity);
            Long(ref l.LastBoundary);Long(ref l.LastOrdinal);Long(ref l.InvalidWindows);
            Text(ref l.ContextSource);Int(ref l.Compactions);
            var h=l.History;
            Long(ref h.Last);Long(ref h.LastAt);Long(ref h.Previous);Long(ref h.PreviousAt);Flag(ref h.Pending);Many(h.Events,Events);
            Many(l.Intervals,s=>{Long(ref s.Start);Long(ref s.End);});
            int count=Count(l.OpenCalls.Count);
            if(Loading) {for(int i=0;i<count;i++){string call=null;Text(ref call);l.OpenCalls.Add(call);}}
            else {foreach(var id in l.OpenCalls){var call=id;Text(ref call);}}
            count=Count(l.Counted.Count);
            if(Loading) {for(int i=0;i<count;i++){string key=null;Text(ref key);l.Counted.Add(key);}}
            else {foreach(var id in l.Counted){var key=id; Text(ref key);}}
            Long(ref l.UnionMs);Long(ref l.SettledMs);Int(ref l.Unmeasured);Flag(ref l.ExplicitWait);
        }
        void Body(FileState f) {
            Int(ref f.Schema);if(Loading && f.Schema!=FileState.Format) throw new InvalidDataException();
            Flag(ref f.Archived);Long(ref f.Size);Long(ref f.Modified);Long(ref f.Offset);Long(ref f.HistoryStart);
            Long(ref f.Created);Text(ref f.Signature);
            Flag(ref f.Metadata);Flag(ref f.Modern);Flag(ref f.Fork);
            Text(ref f.Id);Text(ref f.Root);Text(ref f.Project);Text(ref f.ProjectKey);Text(ref f.Model);
            Int(ref f.BadLines);Record(ref f.Last,UsageFields);Record(ref f.Quota,QuotaFields);
            Many(f.Quotas,QuotaFields);Many(f.Events,SampleFields);LiveFields(f.Tracking);
            int marker=Magic;Int(ref marker);
            if(marker!=Magic) throw new InvalidDataException();
        }
        internal static void Write(Stream stream,string key,FileState f) {
            using(var bytes=new MemoryStream()) {
                using(var zip=new DeflateStream(bytes,CompressionLevel.Fastest,true))
                using(var buffer=new BufferedStream(zip,32768))
                using(var writer=new BinaryWriter(buffer)) new IndexStore(null,writer).Body(f);
                using(var target=new BinaryWriter(stream,Encoding.UTF8,true))
                using(var hash=SHA256.Create()) {
                    int n=(int)bytes.Length;
                    target.Write(Magic);target.Write(Encoding.ASCII.GetBytes(key));
                    target.Write(hash.ComputeHash(bytes.GetBuffer(),0,n));target.Write(bytes.GetBuffer(),0,n);
                }
            }
        }
        internal static bool Owned(BinaryReader reader,string key) {
            return reader.ReadInt32()==Magic && Encoding.ASCII.GetString(reader.ReadBytes(32))==key;
        }
        internal static FileState Read(Stream stream,string key) {
            using(var source=new BinaryReader(stream,Encoding.UTF8,true))
            using(var hash=SHA256.Create()) {
                if(!Owned(source,key) || stream.Length>67108864) throw new InvalidDataException();
                byte[] expected=source.ReadBytes(32),data=source.ReadBytes((int)(stream.Length-stream.Position));
                byte[] actual=hash.ComputeHash(data);
                if(expected.Length!=32) throw new InvalidDataException();
                for(int i=0;i<actual.Length;i++) if(expected[i]!=actual[i]) throw new InvalidDataException();
                using(var zip=new DeflateStream(new MemoryStream(data),CompressionMode.Decompress))
                using(var input=new BinaryReader(new BufferedStream(zip,32768))) {
                    var f=new FileState();
                    new IndexStore(input,null).Body(f);
                    return f;
                }
            }
        }
    }
}
