"""Replay real local Codex Pulse v1.4 data without saving logs or user text.

Run with Python 3.11+ and zstd on PATH, from the session being checked.
--stage checks the staged executable. Prefix offsets make the audit reproducible
while the current thread appends new events. No online requests are made.
"""
from bisect import bisect_right
from collections import defaultdict
from datetime import date, datetime, timedelta
import hashlib
import json
from math import ceil, isclose
import ntpath
import os
from pathlib import Path
import statistics
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
HOME = Path(os.environ.get('CODEX_HOME', Path.home()/'.codex'))
EXE = ROOT / ('build/stage/CodexPulse.exe' if '--stage' in sys.argv else 'plugins/codex-pulse/bin/CodexPulse.exe')
CURRENT = os.environ['CODEX_THREAD_ID']
KEYS = ['input_tokens','cached_input_tokens','output_tokens','reasoning_output_tokens','total_tokens']
FIELDS = ['Input','Cached','Output','Reasoning','Total','Requests']
ZERO = (0,0,0,0,0,0)
one_day = timedelta(days=1)
checked = 0


def equal(actual, expected, *label):
    global checked
    if actual != expected:
        if actual is None or expected is None or not isinstance(expected, float) or not isclose(actual, expected, rel_tol=1e-10, abs_tol=1e-7):
            raise AssertionError((label,actual,expected))
    checked += 1


def report(*args):
    command = [EXE, '--report', '--trends', '--audit-offsets', '--cache-dir', ROOT/'build/p3cache', *args]
    value = json.loads(subprocess.run(command, check=True, capture_output=True).stdout)
    assert value['failed'] == value['ignoredLines'] == 0
    return value


def digest(s):
    return hashlib.sha256(s.encode('utf8')).hexdigest()[:32].upper()


def project_key(cwd):
    if not cwd:
        return 'unknown'
    name = cwd.strip().replace('\\','/')
    if name[:8].lower() == '//?/unc/':
        name = '//' + name[8:]
    name = name.removeprefix('//?/')
    if name.startswith('//') or (len(name)>1 and name[1] == ':'):
        return digest(ntpath.normpath(name).replace('\\','/').rstrip('/').upper())
    import posixpath
    return digest(posixpath.normpath(name))


def millis(dt):
    return int(dt.timestamp()) * 1000 + dt.microsecond // 1000


def as_usage(d):
    return tuple(d.get(k,0) for k in KEYS)+(1,)


def add(rows):
    return tuple(map(sum, zip(ZERO, *rows)))


def counter(received, expected, *label):
    for key, value in zip(FIELDS, expected):
        equal(received[key],value,*label,key)


def union(spans):
    # Independent sweep with endpoint counts, including exact boundary ties.
    n = total = 0
    mark = None
    for t, sign in sorted((t,delta) for a,b in spans if b>a for t,delta in ((a,1),(b,-1))):
        if n == 0:
            mark = t
        n += sign
        if n == 0:
            total += t-mark
    return total


def prefix_lines(path,limit):
    """Read exactly the audited prefix; avoid multi-GB splitlines allocations."""
    if path.suffix == '.zst':
        assert path.stat().st_size == limit, 'archive changed during replay'
        with subprocess.Popen(['zstd','-qdc',path],stdout=subprocess.PIPE,bufsize=262144) as proc:
            for line in proc.stdout:
                yield line
            assert proc.wait()==0, 'compressed archive failed to decode'
    else:
        with path.open('rb') as stream:
            while limit>0:
                line=stream.readline(limit)
                assert line.endswith(b'\n'), 'truncated prefix during replay'
                limit-=len(line)
                yield line


def read_file(path, limit):
    owner = root = key = turn = previous = None
    floor = 0
    ledger, legacy, trials, rates = [], [], [], []
    # No titles, command arguments, or chat messages are retained.
    for line in prefix_lines(path,limit):
        # Validate complete records independently of Pulse's fast prefix filter.
        if not any(tok in line for tok in (b'"session_meta"',b'"token_usage_record"',b'"token_count"',
            b'"task_started"',b'"turn_started"',b'"turn_complete"',b'"task_complete"',b'"turn_aborted"',
            b'"task_cancelled"',b'"turn_cancelled"',b'"turn_failed"',b'"error"',b'"function_call',
            b'"custom_tool_call',b'"item_completed"',b'"compacted"',b'"context_compacted"')):
            continue
        obj = json.loads(line)
        p, kind = obj.get('payload') or {}, obj['type']
        if kind == 'session_meta' and not owner:
            owner=p.get('id') or p['thread_id']
            root=p.get('session_id') or owner
            floor=p.get('subagent_history_start_ordinal') or 0
            key=project_key(p.get('cwd'))
            fork = bool(p.get('parent_thread_id') or p.get('forked_from_id'))
            continue
        if obj.get('ordinal',floor) < floor or (p.get('thread_id') and p['thread_id'] != owner):
            continue
        t=millis(datetime.fromisoformat(obj['timestamp'].replace('Z','+00:00')))
        k = p.get('type')
        tid = p.get('turn_id') or (p.get('internal_chat_message_metadata_passthrough') or {}).get('turn_id')
        if kind=='token_usage_record':
            root=p.get('session_id') or root
            ledger.append((t,p.get('response_id') or (owner,t,obj.get('ordinal')),as_usage(p['usage'])))
            if turn and tid and turn[0]!=tid:
                turn=None
            if turn:
                turn[3]=t
        if kind=='event_msg' and k=='token_count':
            rl=p.get('rate_limits') or {}
            if (rl.get('limit_id') or 'codex').lower()=='codex':
                for win in (rl.get('primary'),rl.get('secondary')):
                    if win and win.get('used_percent') is not None:
                        rates.append((t//1000,rl.get('plan_type'),win.get('window_minutes'),win.get('resets_at'),
                                      float(win['used_percent']),owner==CURRENT))
            if not ledger and p.get('info'):
                info=p['info']
                current=info.get('total_token_usage')
                last=info.get('last_token_usage')
                if current:
                    prev, previous = previous,current
                    if not current['total_tokens'] or (prev and current['total_tokens']==prev['total_tokens']):
                        continue
                    if prev and current['total_tokens']>prev['total_tokens']:
                        last={k:max(0,current.get(k,0)-prev.get(k,0)) for k in KEYS}
                    if not prev and fork and (not last or current['total_tokens']>last['total_tokens']):
                        continue
                    last=last or current
                if last and last.get('total_tokens'):
                    legacy.append((t,(owner,t,(current or last)['total_tokens']),as_usage(last)))
        if kind=='event_msg' and k in ('task_started','turn_started'):
            if not turn or turn[0]!=tid:
                turn=[tid,t,0,t]
            continue
        if not turn or (tid and turn[0] and turn[0]!=tid):
            continue
        if kind=='event_msg' and k in ('task_complete','turn_complete','turn_aborted','turn_cancelled','task_cancelled','turn_failed','error'):
            if k=='error' and (p.get('will_retry') or p.get('willRetry')):
                continue
            turn[2]=turn[3]=t
            trials.append(turn)
            turn=None
        elif kind=='response_item' and k in ('function_call','function_call_output','custom_tool_call','custom_tool_call_output'):
            turn[3]=t
        elif kind=='compacted' or k=='context_compacted' or (k=='item_completed' and
              (p.get('item') or {}).get('type') in ('AgentMessage','Reasoning','ContextCompaction')):
            turn[3]=t
    if turn:
        trials.append(turn)
    return owner,root,key,ledger or legacy,trials,rates


class Replay:
    def __init__(self):
        self.memo={}

    def refresh(self, r):
        cut=r['readOffsets']
        paths={digest(str(p).upper()):p for folder in ('sessions','archived_sessions')
               for p in (HOME/folder).rglob('*.jsonl*') if p.name.endswith(('.jsonl','.jsonl.zst'))}
        equal(len(cut),r['files'],'cutoffs')
        self.ts=millis(datetime.fromisoformat(r['asOf']))
        self.today=date.fromisoformat(r['asOf'][:10])
        self.root, self.key, self.ledger, self.rates={},{},{},[]
        complete=defaultdict(dict)
        self.entries=defaultdict(list)
        self.archives=self.compressed=0
        for fid,length in cut.items():
            path = paths[fid]
            self.archives+=int('archived_sessions' in path.parts)
            self.compressed+=int(path.suffix=='.zst')
            if (fid,length) not in self.memo:
                self.memo[fid,length]=read_file(path,length)
            owner,root,key,events,turns,rates=self.memo[fid,length]
            self.root.setdefault(owner,root)
            self.key.setdefault(owner,key)
            self.rates.extend(rates)
            for t,uid,values in events:
                if uid in self.ledger:
                    continue
                self.ledger[uid]=(owner,t)
                self.entries[owner].append((datetime.fromtimestamp(t/1000).date(),values))
            for tid,start,end,last in turns:
                orig=complete[owner].get(tid or start)
                if orig is None or orig[2]<last:
                    complete[owner][tid or start]=start,end,last
        self.intervals=defaultdict(list)
        for owner,items in complete.items():
            for start,end,last in items.values():
                if not end:
                    end = last if self.ts//1000-last//1000>=900 else self.ts
                self.intervals[owner].append((start,end))
        self.pid={t: self.key.get(p,'unknown') if self.key.get(p,'unknown')!='unknown' else self.key[t] for t,p in self.root.items()}
        self.current=self.pid[CURRENT]
        return self

    def verify(self,r):
        self.refresh(r)
        t=r['trends']
        p=t['projects']
        scope=t['project']
        if scope:
            equal(scope.upper(),self.current,'scope')
        anchor=date.fromisoformat(t['anchor'])
        period=t['period']
        start={'day':anchor,'week':anchor-timedelta(days=anchor.weekday()),'month':anchor.replace(day=1),'all':date(1970,1,1)}[period]
        finish={'day':start+one_day,'week':start+7*one_day,'month':(start+32*one_day).replace(day=1),'all':date(9999,1,1)}[period]
        equal(p['From'],None if period=='all' else start.isoformat(),'range start')
        equal(p['Through'],None if period=='all' else (finish-one_day).isoformat(),'range end')
        lo=0 if period=='all' else millis(datetime.combine(start,datetime.min.time()))
        hi=self.ts if period=='all' else min(self.ts,millis(datetime.combine(finish,datetime.min.time())))
        projects=defaultdict(lambda:defaultdict(dict))
        days=defaultdict(list)
        for thread,root in self.root.items():
            key=self.pid[thread]
            if scope and scope.upper()!=key:
                continue
            ledger=self.entries[thread]
            for d,values in ledger:
                if d<=self.today:
                    days[d.isoformat()].append(values)
            val=add(u for d,u in ledger if start<=d<finish)
            windows=[(max(lo,a),min(hi,b)) for a,b in self.intervals[thread] if min(hi,b)>max(lo,a)]
            if val[-1] or windows:
                projects[key][root][thread]=val,windows
        equal(set(x['Id'] for x in p['Rows']),set(projects),'project ids')
        equal(len(p['Rows']),len(projects),'project count')
        equal(p['Sessions'],sum(len(s) for s in projects.values()),'session count')
        equal(len(set(row['Label'].casefold() for row in p['Rows'])),len(projects),'distinct labels')
        assert all('/' not in row['Label'] and '\\' not in row['Label'] for row in p['Rows'])
        total=[]
        spans=[]
        def group_test(received, values, children, active):
            counter(received['Count'],values,'group')
            counter(received['Children'],children,'group children')
            equal(received['ActiveMs'],union(active),'activity',received['Id'][-6:])
            equal(received['Uncached'],values[0]-values[1],'uncached')
            equal(received['Hit'],100*values[1]/values[0] if values[0] else None,'cache')
            equal(received['ChildPercent'],100*children[4]/values[4] if values[4] else None,'child percentage')
        for row in p['Rows']:
            roots=projects[row['Id']]
            equal(set(x['Id'] for x in row['Sessions']),set(roots),'session ids')
            vals=[]
            kids=[]
            pspans=[]
            for sess in row['Sessions']:
                root=sess['Id']
                threads=roots[root]
                equal(set(x['Id'] for x in sess['Threads']),set(threads),'thread ids')
                for entry in sess['Threads']:
                    tid=entry['Id']
                    usage,windows=threads[tid]
                    counter(entry['Count'],usage,'thread',tid[-6:])
                    equal(entry['ActiveMs'],union(windows),'thread time',tid[-6:])
                    assert 'Name' not in entry
                v=add(v for v,w in threads.values())
                c=add(v for tid,(v,w) in threads.items() if tid!=root)
                equal(sess['ChildCount'],sum(1 for tid,(v,w) in threads.items() if tid!=root and v[-1]),'subthread count')
                ss=[block for _,s in threads.values() for block in s]
                group_test(sess,v,c,ss)
                assert 'Name' not in sess
                vals.append(v)
                kids.append(c)
                pspans.extend(ss)
            group_test(row,add(vals),add(kids),pspans)
            total.extend(vals)
            spans.extend(pspans)
        u=add(total)
        counter(p['Count'],u,'all')
        equal(p['Uncached'],u[0]-u[1],'all uncached')
        equal(p['ActiveMs'],union(spans),'all time')
        for row in p['Rows']:
            equal(row['Share'],100*row['Count']['Total']/u[4] if u[4] else 0,'percent')
        if not scope and period in ('week','day') and anchor==self.today:
            counter(r['week' if period=='week' else 'today'],u,'main dashboard')
        calendar=t['calendar']
        monthly=anchor.strftime('%Y-%m')
        bydate={d:add(v) for d,v in days.items()}
        selected={d:u for d,u in bydate.items() if d.startswith(monthly)}
        def quantity(v):
            return {'total':v[4],'uncached':v[0]-v[1],'output':v[2],'requests':v[5]}[calendar['Metric']]
        peak=max([quantity(u) for u in selected.values()],default=0)
        equal(calendar['Month'],monthly,'month')
        equal(calendar['ActiveDays'],len(selected),'active days')
        equal(calendar['Peak'],peak,'peak value')
        equal(calendar['PeakDate'],min([d for d,u in selected.items() if quantity(u)==peak]) if peak else None,'peak day')
        equal(calendar['MetricTotal'],sum(map(quantity,selected.values())),'metric total')
        counter(calendar['MonthUsage'],add(selected.values()),'monthly amounts')
        equal([x['Date'] for x in calendar['Days']],sorted(bydate),'retained dates')
        for item in calendar['Days']:
            d=item['Date']
            values=bydate[d]
            counter(item['Count'],values,'calendar',d)
            value=quantity(values)
            equal(item['Value'],value,'calendar amount',d)
            level=0 if d not in selected or value==0 else 1+sum(value*100>peak*cutoff for cutoff in [5,20,45,75])
            equal(item['Level'],level,'color',d)
        print('OK',period,t['anchor'],'current' if scope else 'all',calendar['Metric'],'projects',len(projects),
              'sessions',p['Sessions'],'tokens',u[4],'uncached',p['Uncached'],'activity_ms',p['ActiveMs'],
              'active_days',len(selected),'peak',calendar['PeakDate'],peak,'month',calendar['MetricTotal'])
        return r


def dt(t):
    return datetime.fromtimestamp(t)


def midnight(d):
    return int(datetime.combine(d,datetime.min.time()).timestamp())


def forecast(at, remaining, mins, reset, pairs):
    length=mins*60
    start=reset-length
    used=100-remaining
    # Explicitly discard later samples before computing any reference rates.
    before={t:v for t,v in pairs.items() if start<=t<at}
    before[at]=used
    sequence=sorted(before.items())
    jump=max([i for i in range(1,len(sequence)) if sequence[i-1][1]-sequence[i][1]>1.00001], default=0)
    sequence=sequence[jump:]
    times=[t for t,u in sequence]
    day=dt(at)
    daystart=day.replace(hour=0 if mins>=1440 else day.hour,minute=0,second=0,microsecond=0)
    boundary=max(start,int(daystart.timestamp()))
    budget_end=min(reset,int((daystart+timedelta(hours=24 if mins>=1440 else 1)).timestamp()))
    base,baseline=(start,0) if boundary==start and not jump else next(p for p in sequence if p[0]>=boundary)
    budget=(budget_end-base)/(reset-base)*(100-baseline)
    spent=max(0,used-baseline)
    result=dict(At=at,Minutes=mins,Reset=reset,Samples=len(sequence),Revised=bool(jump),Remaining=remaining,
                BudgetStart=base,BudgetEnd=budget_end,Budget=budget,Spent=spent,PartialBudget=base>boundary,Over=spent>budget+0.5)
    if at-start<max(300,length//50) or not 0<remaining<100:
        return result,[]
    def nearest(interval,tolerance):
        choices=((abs((at-time)-interval),time,u) for time,u in sequence if time<at and abs((at-time)-interval)<=tolerance)
        best=min(choices,default=None)
        if best is None:
            return 0,None
        _,time,u=best
        return time, (used-u)/((at-time)/3600) if u<=used else None
    cycle=used/((at-start)/3600)
    recent=min(2*3600,length//5)
    past=min(24*3600,length//2)
    rt,r=nearest(recent,recent//2)
    ht,h=nearest(past,past//4)
    normal=statistics.mean([cycle,h]) if h is not None else cycle
    anchors={ht} if h is not None else set()
    slopes=[normal]
    for seconds in (1800,3600,7200):
        if seconds>length//2:
            continue
        p,s=nearest(seconds,seconds//3)
        if s is not None and p not in anchors:
            slopes.append(s)
            anchors.add(p)
    near=statistics.median(slopes)
    high=max(normal,near,r or 0)
    width=min(3600,length//6)
    for end,u in sequence:
        if end<at-min(length//2,21600):
            continue
        i=bisect_right(times,end-width)-1
        if i>=0 and (end-times[i])<=1.5*width:
            high=max(high,(u-sequence[i][1])*3600/(end-times[i]))
    pivot=min(at+3600,reset)
    result.update(CycleRate=cycle,RecentFrom=rt,HistoryFrom=ht,RecentRate=r,HistoryRate=h,
                  RecentFallback=high<=normal and r is None and len(slopes)==1,
                  NearSamples=len(slopes)-1,NearRate=near,NextThrough=pivot)
    cases=[]
    for label,rate in (('保守',high),('正常',normal),('轻度',normal)):
        if label=='轻度':
            d=day.date()
            spans=[]
            while d<=dt(reset).date():
                if d.weekday()<5:
                    for begin,finish in [(9,12),(14,19)]:
                        first=max(at,midnight(d)+begin*3600)
                        last=min(reset,midnight(d)+finish*3600)
                        if last>first:
                            spans.append((first,last))
                d+=one_day
        else:
            spans=[(at,reset)]
        first_rate={'轻度':min(near,normal),'正常':near,'保守':high}[label]
        seconds=sum(end-start for start,end in spans)
        first_seconds=sum(max(0,min(end,pivot)-start) for start,end in spans)
        first_value=first_seconds*first_rate/3600
        predicted=first_value+(seconds-first_seconds)*rate/3600
        to_empty=remaining*3600/first_rate if first_value>=remaining else first_seconds+(remaining-first_value)*3600/rate
        empty=None
        for first,last in spans:
            if to_empty<=last-first:
                value=first+ceil(to_empty)
                if value<reset:
                    empty=value
                break
            to_empty-=last-first
        cases.append(dict(Label=label,Rate=rate,FirstRate=first_rate,NextUse=min(remaining,first_value),
                          ActiveHours=seconds/3600,ProjectedUse=predicted,
                          Remaining=max(0,remaining-predicted),EmptyAt=empty))
    exhausted=[c['EmptyAt'] for c in cases if c['EmptyAt']]
    result.update(MinRemaining=min(c['Remaining'] for c in cases),MaxRemaining=max(c['Remaining'] for c in cases),
                  EarliestEmpty=min(exhausted,default=None),LatestEmpty=max(exhausted) if len(exhausted)==3 else None)
    return result,cases

def match_scenario(actual, expected, cases):
    for k,v in expected.items():
        if k in ('EarliestEmpty','LatestEmpty') and v:
            assert actual[k] and abs(actual[k]-v)<=1
        else:
            equal(actual[k],v,'scenario',k)
    equal(len(actual['Cases']),len(cases),'scenario count')
    for a,e in zip(actual['Cases'],cases):
        for k,v in e.items():
            if k=='EmptyAt' and v is not None:
                assert a[k] and abs(a[k]-v)<=1
            else:
                equal(a[k],v,'scenario',k)


def live_quota(a,r):
    q = r['quota']
    equal(q['time'],max(row[0] for row in a.rates),'latest snapshot')
    for w,scenario in zip(q['windows'],r['scenarios'],strict=True):
        mins,reset,at=w['minutes'],w['reset'],q['time']
        same=defaultdict(float)
        source=[]
        for t,plan,m,expiry,value,here in a.rates:
            if (plan or '')!=(q['plan'] or '') or m!=mins or not expiry or abs(expiry-reset)>5 or expiry<=t:
                continue
            same[t]=max(same[t],value)
            if t==at and expiry==reset:
                source.append((value,here))
        assert any(100-v==w['remaining'] for v,_ in source)
        estimates,cases=forecast(at,w['remaining'],mins,reset,same)
        match_scenario(scenario,estimates,cases)
        print('Verified quota', dt(at), 'current thread snapshot',any(here for _,here in source),'reset',dt(reset),
              'remaining',w['remaining'],'unique samples',estimates['Samples'],'budget',estimates['Budget'],
              'from',dt(estimates['BudgetStart']),'spent',estimates['Spent'],'over',estimates['Over'])
        for i,c in enumerate(cases):
            print(['heavy','normal','light'][i],'next pp',round(c['NextUse'],5),'then pp/h',round(c['Rate'],6),'hours',round(c['ActiveHours'],4),
                  'empty',dt(c['EmptyAt']) if c['EmptyAt'] else '-', 'remaining',round(c['Remaining'],5))


def light_hours(first,last):
    # Validate the hourly horizon by minute boundaries, not by the UI's
    # full-cycle projection. All schedule edges are on integer minutes.
    seconds=0
    while first<last:
        nxt=min(last,first-first%60+60)
        d=dt(first)
        if d.weekday()<5 and (9<=d.hour<12 or 14<=d.hour<19):
            seconds+=nxt-first
        first=nxt
    return seconds/3600


def backtest(a,r,current_only=False):
    # One anchor per non-overlapping hour in a matching plan and duration.
    # Do not condition on future load. Require a real reading 60-63 min later.
    plan=r['quota']['plan']
    duration=r['quota']['windows'][0]['minutes']
    groups={}
    session_times=defaultdict(set)
    for t,p,m,reset,u,local in sorted(a.rates,key=lambda v:v[0]):
        if p!=plan or m!=duration or not reset or not reset-m*60<=t<reset:
            continue
        base=next((x for x in groups if abs(x-reset)<=5),reset)
        groups.setdefault(base,{})
        if local:
            session_times[base].add(t)
        if t not in groups[base] or u>groups[base][t][1]:
            groups[base][t]=(reset,u)
    probes=[]
    for base,series in groups.items():
        # For the invoking thread check both endpoints against its own log,
        # retaining the same prior account-wide history as the production model.
        times=sorted(session_times[base] if current_only else series)
        anchors={}
        next_at=0
        for moment in times:
            reset,used=series[moment]
            if moment<next_at or not 0<used<100 or moment<reset-duration*60+max(300,duration*60//50):
                continue
            idx=bisect_right(times,moment+3599)
            if idx==len(times):
                break
            end=times[idx]
            if end-moment>3780 or end>=reset or abs(series[end][0]-reset)>5 or series[end][1]<used:
                continue
            anchors[moment]=end
            next_at=end
        if anchors:
            probes.append((series,anchors))
    if not probes:
        print('No eligible hourly pairs for', 'current thread' if current_only else 'this plan');return
    batch='\n'.join(json.dumps({'minutes':duration,'anchors':list(probeset),
                               'values':[[t,*pair] for t,pair in series.items()]})
                    for series,probeset in probes)+'\n'
    proc=subprocess.run([ROOT/'build/Tests.exe','--scenario-replay'],input=batch.encode('utf8'),capture_output=True)
    if proc.returncode:
        raise AssertionError(proc.stdout.decode('utf8')[:300])
    outputs=proc.stdout.decode('utf8').splitlines()
    errors=[[],[],[]]
    within=near=0
    before=[]
    for results,(series,anchors) in zip(outputs,probes,strict=True):
        returned=json.loads(results)
        equal(len(returned),len(anchors),'number of anchors')
        for actual,(at,end) in zip(returned,anchors.items()):
            reset,used=series[at]
            pairs={t:u for t,(expiry,u) in series.items() if abs(expiry-reset)<=5}
            expected,cases=forecast(at,100-used,duration,reset,pairs)
            match_scenario(actual,expected,cases)
            horizon=(end-at)/3600
            change=series[end][1]-used
            projected=[min(100-used,c['NextUse']+c['Rate']*(light_hours(at+3600,end) if i==2 else horizon-1))
                       for i,c in enumerate(actual['Cases'])]
            for vals,pred in zip(errors,projected):
                vals.append(abs(change-pred))
            before.append(abs(change-min(100-used,expected['CycleRate']*horizon)))
            within+=int(min(projected)-1e-8<=change<=max(projected)+1e-8)
            near+=int(min(projected)-1<=change<=max(projected)+1)
    print('Backtest', 'current thread endpoints' if current_only else 'same-plan windows',len(probes),'nonoverlapping hours',len(before),
          'MAE pp heavy/normal/light',[round(statistics.mean(err),4) for err in errors],
          'cycle only',round(statistics.mean(before),4),'normal median',round(statistics.median(errors[1]),4),
          'in range',within,'within +/-1 pp',near)


if __name__=='__main__':
    audit=Replay()
    full=audit.verify(report('--period','all'))
    print('Scanned',full['files'],'files, archived',audit.archives,'zstd',audit.compressed,'roots',len(set(audit.root.values())),
          'threads',len(audit.root),'directory IDs',len(set(audit.pid.values())),'requests',len(audit.ledger),
          'dates',len(full['trends']['calendar']['Days']),'tasks',sum(len(x) for x in audit.intervals.values()))
    first=full['trends']['calendar']['Days'][0]['Date']
    peak=full['trends']['calendar']['PeakDate']
    audit.verify(report('--period','month','--date',first,'--metric','requests'))
    if peak:
        audit.verify(report('--period','day','--date',peak,'--metric','uncached'))
    audit.verify(report('--period','month','--metric','output'))
    audit.verify(report('--period','week','--metric','total'))
    audit.verify(report('--period','day','--metric','requests'))
    current=audit.verify(report('--period','week','--project','current','--thread','current','--metric','uncached',
                                '--sessions','--split','--days'))
    equal(sum(x['Count']['Total'] for x in current['bySession']),current['trends']['projects']['Count']['Total'],'session scope')
    equal({d['Date']:d['Count'] for d in current['trends']['calendar']['Days']},current['byDay'],'day scope')
    equal(current['live']['current']['id'],CURRENT,'selected thread')
    found=next(x for x in current['trends']['projects']['Rows'][0]['Sessions'] if x['Id']==audit.root[CURRENT])
    own=next(t for t in found['Threads'] if t['Id']==CURRENT)
    print('Current audit',current['asOf'],'thread only',own['Count'],'children',found['Children']['Total'],
          'root with children',found['Count']['Total'],'subthreads',found['ChildCount'],'week',current['week']['Total'],
          'today',current['today']['Total'],'cache hit',round(found['Hit'],4))
    live_quota(audit,current)
    backtest(audit,current)
    backtest(audit,current,True)
    print('PASS',checked,'independent comparisons')
