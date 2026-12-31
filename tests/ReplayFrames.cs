using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace Pulse {
    internal partial class Tests {
        // Feed only timing, usage and tool boundary events to the live state
        // machine. Independently track open calls and per-turn output sums.
        static void ReplayFrames(string id) {
            var home=Path.Combine(Locations.Home,"sessions");
            var files=Directory.GetFiles(home,"*"+id+"*.jsonl",SearchOption.AllDirectories).OrderBy(x=>x).ToArray();
            var f=new FileState {Id=id,Root=id};
            var thread=new ThreadStats {Id=id,Root=id,Recent=f.Events};
            var calls=new Dictionary<string,long>();
            var ledger=new Dictionary<string,long[]>();
            var counts=new Dictionary<string,int>();
            int peak=0,frames=0;
            long start=0,ordinal=-1;
            string tid=null;
            var band=new TaskbarBand(()=>{},null);
            foreach (var file in files)
            using(var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream)) {
                string line;
                while((line=reader.ReadLine())!=null) {
                    if (!line.EndsWith("}")) continue;
                    var head=line.Substring(0,Math.Min(line.Length,300));
                    if (head.Contains("\"response_item\"") &&
                        !head.Contains("\"function_call") && !head.Contains("\"custom_tool_call")) continue;
                    if (head.Contains("\"response_item\"")) {
                        int cut=line.IndexOf(",\"output\":",StringComparison.Ordinal);
                        if (cut>=0 && cut<512 && line.Substring(0,cut).Contains("\"call_id\""))
                            line=line.Substring(0,cut)+"}}";
                    }
                    if (line.Length>4000000) continue;
                    var row=Json.Parse(line);
                    long seq=row.Num("ordinal",-1);
                    if (seq<0 || seq<=ordinal) continue;
                    ordinal=seq;
                    var p=row.Obj("payload");string type=row.Str("type"),kind=p.Str("type");
                    long stamp=LiveTrack.Ms(row.Str("timestamp"));
                    if (type=="event_msg" && (kind=="task_started" || kind=="turn_started")) {
                        tid=p.Str("turn_id");start=stamp;calls.Clear();ledger.Clear();
                    }
                    Rollout.Apply(f,row);
                    if (f.Tracking.Turn==null || !f.Tracking.Turn.Running || f.Tracking.Turn.TurnId!=tid) continue;
                    if (type=="token_usage_record") {
                        if (p.Str("turn_id")!=tid) continue;
                        ledger[p.Str("response_id")]=new[]{stamp,p.Obj("usage").Num("output_tokens")};
                    } else if (type=="response_item") {
                        if (kind=="function_call" || kind=="custom_tool_call") calls[p.Str("call_id")]=stamp;
                        else if (kind=="function_call_output" || kind=="custom_tool_call_output") calls.Remove(p.Str("call_id"));
                        else continue;
                    } else if (type!="event_msg" || (kind!="exec_approval_request" && kind!="apply_patch_approval_request" && kind!="request_user_input"))
                        continue;
                    thread.Live=f.Tracking.Freeze();
                    var signal=SpeedSignal.Read(thread,stamp);
                    frames++;
                    int count;
                    counts.TryGetValue(signal.Source,out count);counts[signal.Source]=count+1;
                    peak=Math.Max(peak,calls.Count);
                    Check(signal.Pending==calls.Count,"raw replay pending at ordinal "+seq);
                    if (signal.Source=="wait") {
                        Check(!signal.Value.HasValue && signal.ElapsedMs>=0,"explicit wait frame");
                    } else if (calls.Count>0) {
                        Check(signal.Source=="tools" && signal.ElapsedMs==stamp-calls.Values.Min() && !signal.Value.HasValue,
                            "real tool start/end and timer "+seq);
                    } else {
                        Check(!signal.Timer,"last tool releases timer");
                        if (signal.Source=="rolling") {
                            var recent=ledger.Values.Where(x=>x[0]>stamp-30000 && x[0]<=stamp && x[1]>0).ToList();
                            Check(recent.Count>=2 && signal.Value==recent.Sum(x=>x[1])/30.0,"real rolling fallback");
                        }
                        if (signal.Source=="whole")
                            Check(Math.Abs(signal.Value.Value-ledger.Values.Sum(x=>x[1])*1000.0/(stamp-start))<.000001,"wall denominator");
                    }
                    if (count==0 && signal.Source=="tools") {
                        band.Draw(null,thread,1,stamp/1000);
                        Check(band.Win.Text("BandState").Text.Contains("工具"),"real active tool band");
                    }
                }
            }
            Check(frames>0 && counts.ContainsKey("tools"),"replayed actual modern log");
            Console.WriteLine("Current thread event replay: "+frames+" frames / peak "+peak+" open calls | "+
                String.Join(", ",counts.Select(x=>x.Key+" "+x.Value)));
        }
    }
}
