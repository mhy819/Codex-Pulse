"""Read-only reconciliation of v1.5 with local Codex rollouts, never copying chat text.

Python 3.11+, zstd CLI. Use --stage for the candidate binary and optionally
--verify-ms EPOCH_MS to replay a specific spike in addition to the live checks.
"""
from collections import defaultdict, namedtuple, Counter
from datetime import datetime
from itertools import groupby
from pathlib import Path
import json
import os
import subprocess
import sys

import audit_p3 as old
from audit_p3 import HOME, ROOT, EXE, CURRENT, equal, add, counter, millis, digest
from audit_live import events, duration

Row = namedtuple('Row','at owner root project tid review val uid')
cache = {}
paths = {}
traces = {}
archive = {}
markers = {}


def report(*args):
    cmd = [EXE, '--report', '--cache-dir', ROOT/'build/p4cache', '--attribution', '--audit-offsets', *args]
    r = json.loads(subprocess.run(cmd, capture_output=True,check=True).stdout)
    assert r['failed']==r['ignoredLines']==0
    return r


def local(t):
    return datetime.fromtimestamp(t/1000).isoformat(timespec='milliseconds')


def decode(path, limit):
    # The existing independent Python replay reconstructs response counters
    # (including old-style mirrored token_count, forks and zstd). Read the
    # additional turn, auto-review and compression evidence directly from disk.
    owner,root,key,ledger,turns,_=old.read_file(path,limit)
    meta, compact={},{}
    floor=0
    started=False
    for line in old.prefix_lines(path,limit):
        if not any(x in line[:260] for x in (b'"token_usage_record"', b'"session_meta"',b'"compacted"',b'"context_compacted"',b'"ContextCompaction"')):
            continue
        item=json.loads(line)
        kind,p=item['type'],item['payload']
        if kind=='session_meta' and not started:
            started=True
            floor=p.get('subagent_history_start_ordinal',0) or 0
            continue
        if item.get('ordinal',floor)<floor or (p.get('thread_id') and p['thread_id']!=owner):
            continue
        if kind=='token_usage_record':
            meta[p.get('response_id')]=(p.get('turn_id'),p.get('model')=='codex-auto-review')
        elif kind=='compacted' or (kind=='event_msg' and p.get('type')=='context_compacted'):
            t=millis(datetime.fromisoformat(item['timestamp'].replace('Z','+00:00')))
            compact[t]=p.get('compaction_response_id')
    return owner,root,key,ledger,turns,meta,compact


def population(r):
    global traces,markers
    cuts=r['readOffsets']
    if not paths or set(cuts)-paths.keys():
        paths.update({digest(str(p).upper()):p for folder in ('sessions','archived_sessions')
                for p in (HOME/folder).rglob('*.jsonl*') if p.name.endswith(('.jsonl','.jsonl.zst'))})
    equal(len(cuts), r['files'], 'same complete prefix for every log')
    roots,keys,entries={}, {}, {}
    traces,markers=defaultdict(dict),defaultdict(dict)
    for h,n in cuts.items():
        if (h,n) not in cache:
            cache[h,n]=decode(paths[h],n)
        owner,root,key,events1,turns,meta,cs=cache[h,n]
        roots.setdefault(owner,root)
        keys.setdefault(owner,key)
        markers[owner].update(cs)
        for tid,a,b,c in turns:
            before=traces[owner].get(tid or a)
            if not before or before[2]<c:
                traces[owner][tid or a]=(a,b,c)
        for stamp,uid,values in events1:
            tid,review=meta.get(uid,(None,False))
            entries.setdefault(uid,(stamp,owner,tid,review,values))
    return sorted((Row(ts,who,roots[who],keys.get(roots[who],keys[who]),tid,review,u,uid)
                  for uid,(ts,who,tid,review,u) in entries.items()),key=lambda x:x.at)


def summed(rows):
    return add(r.val for r in rows)


def fresh(values):
    return max(0,values[0]-values[1])


def hit(values):
    return 100.0*values[1]/values[0] if values[0] else None


def group(rows,field):
    result=defaultdict(list)
    for row in rows:
        result[field(row)].append(row)
    return result


def compare_base(g,pop):
    expected=summed(pop)
    counter(g['Count'],expected,'all counters')
    equal(g['Uncached'],fresh(expected),'noncached')
    equal(g['Hit'],hit(expected),'cache percent')


def overlap(rows,left,right):
    # Count distinct active worker IDs. Touching intervals are not concurrent.
    edges=defaultdict(Counter)
    for sid in {r.owner for r in rows if r.owner!=r.root}:
        for start,finish,recent in traces[sid].values():
            a=max(left,start)
            b=min(right,finish or (recent if right//1000-recent//1000>=900 else right))
            if b>a:
                edges[a][sid]+=1
                edges[b][sid]-=1
    peak=0;running=Counter()
    for ts in sorted(edges):
        running.update(edges[ts])
        peak=max(peak,sum(x>0 for x in running.values()))
    return peak


def compare_totals(g,pop,left,right,level=0):
    compare_base(g,pop)
    children=[x for x in pop if x.owner!=x.root]
    counter(g['Children'],summed(children),'subthreads')
    counter(g['Reviews'],summed(x for x in pop if x.review),'auto reviews')
    if level>0:
        equal(g['FirstMs'],min(x.at for x in pop),'first sample in row')
        equal(g['LastMs'],max(x.at for x in pop),'last sample in row')
    if level<3:
        equal(g['ChildCount'],len({x.owner for x in children}),'dedup workers')
        equal(g['MaxParallel'],overlap(pop,left,right),'actual parallelism')
        k=[lambda x:x.project, lambda x:x.root,
           lambda x:(x.owner,x.tid,'自动审查' if x.review else '主线程' if x.owner==x.root else '子任务')][level]
        expected=group(pop,k)
        rows=g['Projects' if level==0 else 'Rows']
        actual={(x['Id'] if level<2 else (x['ThreadId'],x['TurnId'],x['Role'])):x for x in rows}
        equal(len(rows),len(actual),'rows unique')
        assert set(actual)==set(expected),(level, len(actual),len(expected),list(set(actual)^set(expected))[:2])
        for key in actual:
            compare_totals(actual[key],expected[key],left,right,level+1)


def compare_compactions(a,events2):
    lo,hi=a['StartMs'],a['EndMs']
    compared=0
    rows={r['Id']:r for r in a['Projects']}
    for pid,proj in group([e for e in events2 if lo<e.at<=hi],lambda x:x.project).items():
        expected=[]
        for who in {r.owner for r in proj}:
            ts=sorted(t for t in markers[who] if t<=hi)
            if not ts:continue
            summaries=set(markers[who].values())
            normal=[r for r in events2 if r.owner==who and r.at<=hi and r.uid not in summaries and r.val[0]>0]
            for prev,t,nxt in zip([0]+ts,ts,ts[1:]+[hi+1]):
                before=summed([x for x in normal if prev<x.at<t][-5:])
                after=[x for x in normal if t<x.at<nxt][:5]
                after=[x for x in after if x.at>lo]
                for _,values in group(after,lambda x:(x.tid,x.review)).items():
                    expected.append((t,before,summed(values)))
        actual=sorted(rows[pid]['Comparisons'],key=lambda x:(x['AtMs'],x['After']['Total']))
        equal(len(actual),len(expected),'comparison length')
        total=0;any_diff=False
        for got,(at,b,c) in zip(actual,sorted(expected,key=lambda x:(x[0],x[2][4]))):
            equal(got['AtMs'],at,'compression timestamp')
            counter(got['Before'],b,'before');counter(got['After'],c,'after')
            diff=fresh(c)-fresh(b)/b[5]*c[5] if b[5] else None
            equal(got['Difference'],diff,'scaled change')
            if diff is not None:
                total+=diff;any_diff=True
            compared+=1
        equal(rows[pid]['PostDifference'],total if any_diff else None,'project post difference')
    return compared


def low_output(rows,end):
    for (owner,tid),values in group(rows,lambda x:(x.owner,x.tid)).items():
        v=summed(values)
        if tid and v[5]>=4 and values[-1].at-values[0].at>=120000 and fresh(v)>=50000 and v[2]/fresh(v)<.01:
            bins=group(values,lambda x:(end-x.at)//60000)
            if sum(fresh(summed(b))>=5000 for b in bins.values())>=3:
                return True
    return False


def conditions(rows,end):
    recent=[r for r in rows if end-600000<r.at<=end]
    prior=[r for r in rows if end-4200000<r.at<=end-600000]
    new,old=summed(recent),summed(prior)
    valid=old[5]>=6 and old[0]>=30000
    rate=(fresh(new)/10)/(fresh(old)/60) if valid and fresh(old)>0 else None
    delta=hit(old)-hit(new) if old[0] and new[0] else None
    size=valid and new[5]>=3 and fresh(new)>=30000
    high=bool(size and rate is not None and rate>=3)
    drop=bool(size and delta is not None and delta>=15 and hit(old)>=50)
    return recent,prior,dict(Baseline=valid,Ratio=rate,DropPoints=delta,Spike=high,CacheDrop=drop,LowOutput=low_output(recent,end))


def reconcile(r,rows):
    a=r['attribution']
    lo,hi=a['StartMs'],a['EndMs']
    equal(hi-lo,a['Minutes']*60000,'time window')
    selected=[x for x in rows if lo<x.at<=hi]
    compare_totals(a,selected,lo,hi)
    n=compare_compactions(a,rows)
    equal(len(a['Bins']),12,'chart length')
    for i,bin in enumerate(a['Bins']):
        b=hi-300000*(11-i)
        equal(bin['EndMs'],b,'bin end')
        equal(bin['StartMs'],b-300000,'bin start')
        compare_base(bin,[x for x in rows if b-300000<x.at<=b])
    checks={x['ProjectId']:x for x in a['Checks']}
    equal(set(checks),{x.project for x in rows if hi-600000<x.at<=hi},'projects observed')
    for pid,g in checks.items():
        recent,prior,flags=conditions([x for x in rows if x.project==pid],hi)
        compare_base(g['Recent'],recent);compare_base(g['Prior'],prior)
        for key,v in flags.items():equal(g[key],v,'anomaly',key)
        equal(g['Alert'],any(flags[k] for k in ('Spike','CacheDrop','LowOutput')),'alert')
        equal(g['LatestMs'],max(x.at for x in recent),'last observed')
    own=summed(x for x in selected if x.owner==CURRENT)
    family=summed(x for x in selected if x.root==CURRENT)
    total=summed(selected)
    print(f"At {local(hi)} / {a['Minutes']}m | {len(selected)} requests {len(a['Projects'])} projects {a['Sessions']} sessions {a['Turns']} turns |",
        f"all={total[4]} cached={total[1]} fresh={fresh(total)} out={total[2]} main={own[4]} family={family[4]}",
        f"children={a['Children']['Total']} reviews={a['Reviews']['Total']} max_parallel={a['MaxParallel']} comparisons={n}",
        f"alerts={a['Alerts']}")
    for p in a['Checks']:
        if p['Alert']:
            name='here' if any(x.project==p['ProjectId'] and x.root==CURRENT for x in rows) else 'other'
            print('   ',name,p['Kind'],p['Recent']['Uncached'],p['Prior']['Uncached'],p['Ratio'],p['DropPoints'])


def speed(r):
    current=r['live']['current']
    now=millis(datetime.fromisoformat(r['asOf']))
    items=list(events(CURRENT,current['lastOrdinal']))
    starts=[i for i,(_,event,p) in enumerate(items) if event=='event_msg' and p.get('type') in ('turn_started','task_started')]
    signals={entry['id']:entry['signal'] for entry in r['diagnostics']['signals']}
    equal(len(signals),len(starts),'trace completeness')
    counts=Counter()
    for index,(i,j) in enumerate(zip(starts,starts[1:]+[len(items)]),1):
        start,_,begin=items[i]
        tid=begin['turn_id'];sig=signals[tid]
        spans=[]; accepted=[];out={};pending={}
        measured=missed=end=0
        for ts,kind,p in items[i+1:j]:
            event=p.get('type')
            if kind=='event_msg' and event=='item_completed' and p['item']['type'] in ('Reasoning','AgentMessage'):
                a=p.get('started_at_ms');b=p.get('completed_at_ms')
                if a and b and 0<b-a<=600000:
                    spans.append((a,b))
            if kind=='response_item' and event in ('function_call','custom_tool_call'):
                pending[p['call_id']]=ts
                created=round(p['internal_chat_message_metadata_passthrough']['create_time']*1000)
                if 0<ts-created<=600000:spans.append((created,ts))
            if kind=='response_item' and event in ('function_call_output','custom_tool_call_output'):
                pending.pop(p.get('call_id'),None)
            if kind=='token_usage_record' and p.get('turn_id')==tid and p['response_id'] not in out:
                val=p['usage']['output_tokens']
                out[p['response_id']]=(ts,val)
                if val>0:
                    if duration(spans):
                        accepted.extend(spans);measured+=val
                    else:missed+=1
                spans=[]
            if kind=='event_msg' and event in ('task_complete','turn_complete','turn_aborted','turn_failed'):
                end=ts
                pending.clear()
        ms=duration(accepted)
        total=sum(n for _,n in out.values())
        wall=(end or now)-start
        raw=measured*1000/ms if ms>=100 and measured else None
        whole=total*1000/wall if wall>=100 else None
        pct=ms*100/wall if wall>0 else None
        paired=measured*100/total if total else None
        recent=[n for t,n in out.values() if not end and now-30000<t<=now and n>0]
        rolling=sum(recent)/30 if recent else None
        for k,v in dict(Raw=raw,Whole=whole,Coverage=pct,Paired=paired,Rolling=rolling,Samples=len(recent),Pending=len(pending)).items():
            equal(sig[k],v,'speed',index,k)
        if index==len(starts):
            equal(sig,current['signal'],'live reading matches diagnostics')
        level='无';source='waiting';value=None
        if total and out and wall>=100:
            age=(end or now)-max(t for t,v in out.values())
            if (raw is None or raw>300 or (wall>=30000 and pct<10) or pct>105 or paired<70 or
                (not end and age>30000) or ms<500):
                level='低';source='whole';value=whole
            elif missed or paired<99.9 or ms<2000 or pct<35 or pct>100 or (not end and age>15000):
                if len(recent)>=2 and rolling<=300:
                    level='中';source='rolling';value=rolling
                else:
                    level='低';source='whole';value=whole
            else:
                level='高';source='raw';value=raw
        if source=='whole' and value is not None and value>300:
            source='waiting';value=None
        if pending:
            source='tools';value=None
            equal(sig['ElapsedMs'],now-min(pending.values()),'longest running tool')
        equal(sig['Level'],level,'level',index)
        equal(sig['Source'],source,'source',index)
        equal(sig['Value'],value,'visible value',index)
        counts[level]+=1
        print('Turn',index,level,'timed',measured,ms,'whole',total,wall,'rates',raw,whole,'display',source,value)
    print('Signal levels',dict(counts))


def main():
    r=report('--thread','current','--diagnostics')
    pop=population(r)
    now=r['attribution']['EndMs']
    print('Checked prefixes',r['files'],'distinct usage records',len(pop),'main and child threads',len({x.owner for x in pop}))
    reconcile(r,pop)
    speed(r)
    targets=[(now,1440),(now,60)]
    own=[x for x in pop if x.owner==CURRENT]
    project=own[-1].project
    mine=[x for x in pop if x.project==project]
    # Select actual historical peaks from the raw ledger, not the monitor.
    peak=max((now-300000*i for i in range(12)),
             key=lambda t:fresh(summed(x for x in pop if t-300000<x.at<=t)))
    targets.append((peak,5))
    peaks=[]
    for at in sorted({x.at for x in mine if now-86400000<x.at<=now}):
        _,_,v=conditions(mine,at)
        if v['Spike']:
            peaks.append((v['Ratio'],at))
    if peaks:targets.append((max(peaks)[1],10))
    if '--verify-ms' in sys.argv:targets.append((int(sys.argv[sys.argv.index('--verify-ms')+1]),15))
    for end,minutes in targets:
        again=report('--until-ms',str(end),'--minutes',str(minutes))
        pop=population(again)
        reconcile(again,pop)
    print('PASS independent attribution, anomaly and speed checks:',old.checked)

if __name__=='__main__':
    main()
