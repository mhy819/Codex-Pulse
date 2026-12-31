using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Pulse {
    internal partial class Tests {
        // Keep all fixtures here synthetic, including titles, IDs and paths.
        static void Index161Checks() {
            int before=checks;
            long now=Stamp(new DateTime(2026,12,31,13,20,0,DateTimeKind.Local));
            var home=Path.GetFullPath(Path.Combine("build","tests-"+Guid.NewGuid().ToString("N")));
            var folder=Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName;
            var path=Path.Combine(folder,"one.jsonl");
            var cache=Path.Combine(home,"cache");
            var meta=Envelope(now-40,"session_meta",new{id="one",session_id="one"});
            string original=meta+Record(now-20,"one","old",101,10,"one");
            string replacement=meta+Record(now-20,"one","new",767,10,"one");
            string more=Record(now-5,"one","add",323,10,"one");
            Func<Snapshot,long> total=s=>s.Between(DateTime.MinValue,DateTime.MaxValue).Total;
            Func<UsageIndex> open=()=>new UsageIndex(home,cache,()=>now);
            File.WriteAllText(path,original);
            var resident=open();
            Check(total(resident.Scan())==111 && resident.LastIncrementAt==0,"initial scan is not an increment");
            var scanOnly=open();
            Check(total(scanOnly.Scan())==111 && scanOnly.WarmReads==1,"verified warm restore");
            File.WriteAllText(path,replacement+more);
            var restarted=open();
            var actual=restarted.Scan();
            Check(total(actual)==1110 && actual.BadLines==0 && restarted.WarmReads==0 &&
                restarted.LastRead==1,"replace with longer data rejects cached prefix");
            Check(total(scanOnly.Scan())==1110 && scanOnly.LastIncrementAt==0 &&
                scanOnly.Changes==1 && scanOnly.Incremental==0,"full discovery rechecks growth without updating increment timer");
            var updated=resident.Changed(new[]{path});
            Check(total(updated)==1110 && updated.Threads["one"].Samples.Select(x=>x.Key).SequenceEqual(new[]{"new","add"}) &&
                resident.Incremental==0 && resident.LastIncrementAt==0,"in-place rewrite replaces old events");
            var warm=open();
            Check(total(warm.Scan())==1110 && warm.WarmReads==1 && warm.DiskReads==0,"replacement cache healed");
            long tick=++now;
            var suffix=Record(now-1,"one","tail",33,11,"one");
            File.AppendAllText(path,suffix.Substring(0,15));
            var pending=resident.Changed(new[]{path});
            Check(total(pending)==1110 && resident.Incomplete==1 && resident.LastIncrementAt==tick,"preserve partial append");
            now++;
            File.AppendAllText(path,suffix.Substring(15));
            var complete=resident.Changed(new[]{path});
            Check(total(complete)==1154 && resident.Incomplete==0 && resident.LastIncrementAt==now && resident.Incremental==2,
                "complete pending suffix once on incremental path");
            long last=now++,elapsed=resident.LastIncrementMs;
            Check(resident.Changed(new[]{path})==complete && resident.Scan()==complete && resident.LastRead==0 &&
                resident.LastIncrementAt==last && resident.LastIncrementMs==elapsed,"duplicate notification and no-op scan preserve timing");
            File.WriteAllText(path,original);
            Check(total(resident.Changed(new[]{path}))==111 && resident.Incremental==2 && resident.LastIncrementAt==last &&
                resident.LastIncrementMs==elapsed,"truncation fallback preserves last incremental timing");

            var modified=File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path,replacement);
            File.SetLastWriteTimeUtc(path,modified);
            restarted=open();
            Check(total(restarted.Scan())==777 && restarted.WarmReads==0,"same-size warm restore validates contents");
            Check(total(resident.Changed(new[]{path}))==777 && resident.Incremental==2,"same size and timestamp change hint");
            string alternate=Path.Combine(home,"replacement.tmp");
            File.WriteAllText(alternate,replacement+more);
            File.Move(path,path+".saved");
            File.Move(alternate,path);
            Check(total(resident.Changed(new[]{path}))==1110 && resident.Incremental==2 &&
                resident.LastIncrementAt==last,"path now belongs to another file with unchanged prefix");

            string fill=Envelope(now-10,"response_item",new{type="message",content=new string('a',38000)});
            File.WriteAllText(path,fill+original+fill);
            resident=open();
            Check(total(resident.Scan())==111,"large rollout fixture");
            File.WriteAllText(path,fill+replacement+fill+more);
            Check(total(resident.Changed(new[]{path}))==1110 && resident.Incremental==0,
                "middle content changed despite same start and end");
            var stamp=DateTimeOffset.FromUnixTimeSeconds(now).ToString("o");
            var payload=new {thread_id="one",session_id="one",response_id="sorted",usage=Count(900,100),
                marker="response_item",extra=new string('x',512)};
            string reordered=Json.Codec.Serialize(new{ordinal=12,payload=payload,timestamp=stamp,type="token_usage_record"})+"\n";
            string many=Json.Codec.Serialize(new{payload=new{extra=new string('x',300000),thread_id="one",session_id="one",
                response_id="blocks",usage=Count(110,12)},ordinal=13,type="token_usage_record",timestamp=stamp})+"\n";
            Check(Encoding.UTF8.GetByteCount(reordered.Substring(0,reordered.IndexOf("token_usage_record",StringComparison.Ordinal)))>320,
                "late type marker fixture");
            File.WriteAllText(path,meta+reordered+many);
            resident=open();
            var sorted=resident.Scan();
            Check(total(sorted)==1122 && sorted.BadLines==0 && sorted.Threads["one"].Samples.Count==2,
                "payload-first JSON including a block boundary");
            File.AppendAllText(path,Envelope(now,"response_item",new {type="message",content=new string('m',2200000)})+
                Envelope(now,"event_msg",new {type="raw_response_completed",text=new string('r',2200000)})+
                Record(now,"one","after",22,11,"one"));
            var large=resident.Changed(new[]{path});
            Check(total(large)==1155 && large.BadLines==0 && resident.Incremental==1,
                "skip confirmed large irrelevant messages without dropping the next record");
            File.AppendAllText(path,"{\"payload\":{\"extra\":\""+new string('z',2200000)+"\"},\"type\":\"token_usage_record\"}\n");
            Check(resident.Changed(new[]{path}).BadLines==1,"unclassifiable oversize line is flagged rather than lost silently");
            // Cover both the fast Windows log layout and the structural fallback.
            var compact=Json.Codec.Serialize(new {timestamp=stamp,ordinal=14,type="token_usage_record",
                payload=new {thread_id="one",session_id="one",response_id="regular",usage=Count(20,2)}})+"\n";
            var spaced=compact.Replace("regular","spaced").Replace("\",\"ordinal\":14","\", \"ordinal\" : 15");
            var escaped=compact.Replace("regular","escaped").Replace("\"type\":","\"ty\\u0070e\":");
            var lateCounter=Json.Codec.Serialize(new {timestamp=stamp,ordinal=17,type="event_msg",
                payload=new {extra=new string('x',480),type="token_count",
                    rate_limits=new {limit_id="codex",primary=new {used_percent=18,window_minutes=300,resets_at=now+200}}}})+"\n";
            File.WriteAllText(path,meta+compact+spaced+escaped+lateCounter);
            var mixed=open().Scan();
            Check(total(mixed)==66 && mixed.BadLines==0,"compact, spaced and escaped root keys are equivalent");
            Check(mixed.LocalQuota!=null && mixed.LocalQuota.Windows.Single().Remaining==82,
                "late payload type is read without charging mirror usage");
            var nested=Encoding.UTF8.GetBytes(Json.Codec.Serialize(new {timestamp=stamp,ordinal=18,type="response_item",
                payload=new {type="message",content=new {type="token_usage_record"}}}));
            Check(EventReader.Probe(nested,0,nested.Length)==EventReader.Route.Ignore,
                "embedded type in a message cannot impersonate a usage event");
            Console.WriteLine("Passed "+(checks-before)+" v1.6.1 index and event checks.");
        }
    }
}
