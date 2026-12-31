using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse {
    internal partial class Tests {
        static void History161Checks() {
            var monday = new DateTime(2025,3,3,0,0,0,DateTimeKind.Local);
            long start=Stamp(monday), previous=Stamp(monday.AddDays(-1)), next=Stamp(monday.AddDays(1));
            long now=next+120;
            var main=new FileState{Id="root",Root="root"};
            var child=new FileState{Id="child",Root="root"};
            var second=new FileState{Id="another",Root="another"};
            var titles=new Dictionary<string,string>();
            Action<FileState,long,string> count=(file,at,key)=>file.Events.Add(new Sample {
                At=at,Key=key,Count=new Usage{Total=1000,Input=900,Cached=90,Output=100,Requests=1}
            });
            count(main,previous,"previous");
            count(main,start+100,"morning");
            count(main,start,"midnight"); // Log order can differ from event order.
            count(main,next,"tuesday");
            count(child,start+800,"child-mon");
            count(child,now-3,"child-tue");
            count(second,start+400,"second-mon");
            count(second,now,"second-tue");
            var snapshot=Snapshot.Build(new[]{main,child,second},titles,now);
            var merged=snapshot.Rows(monday,monday.AddDays(1),false,now).OrderByDescending(x=>x.Last).ToList();
            Check(merged.Count==2 && merged[0].Id=="root" && merged[0].Last==start+800 &&
                  merged[0].Count.Total==3000 && merged[1].Last==start+400,"sort by last usage in selected day, children included");
            var split=snapshot.Rows(monday,monday.AddDays(1),true,now).ToDictionary(x=>x.Id);
            Check(split["root"].Last==start+100 && split["child"].Last==start+800 &&
                  split["child"].Speed>0 && split["root"].Count.Total==2000,"historical activity and current rolling speed are independent");
            var priorWeek=snapshot.Rows(monday.AddDays(-7),monday,false,now).Single();
            Check(priorWeek.Last==previous && priorWeek.Count.Total==1000,"previous week excludes Monday midnight");
            Check(snapshot.Rows(monday,monday.AddDays(7),false,now).Single(x=>x.Id=="root").Last==now-3,
                  "merged week uses newest included child");
            Check(snapshot.Rows(DateTime.MinValue,DateTime.MaxValue,true,now).Single(x=>x.Id=="root").Last==next,
                  "all history uses the latest per-thread timestamp");
            count(main,start+900,"backfill");
            var refreshed=Snapshot.RefreshThread(main,snapshot.Threads["root"],titles,now);
            long newTime,oldTime;
            var amount=refreshed.Between(monday,monday.AddDays(1),out newTime);
            var before=snapshot.Threads["root"].Between(monday,monday.AddDays(1),out oldTime);
            Check(newTime==start+900 && oldTime==start+100 && amount.Total==3000 && before.Total==2000,
                  "incremental backfill updates the right day without mutating the previous snapshot");
            Check(refreshed.Between(monday.AddDays(1),monday.AddDays(2),out newTime).Total==1000 &&
                  newTime==next,"other days survive an incremental rebuild");
        }
    }
}
