"""Independent real-prefix validation for Pulse v1.6+. No model or account calls.
Uses only timestamps, counters, identities and quota points, no saved prompts.
Python 3.11 and zstd on PATH. Run with --stage before installing.
"""
from bisect import bisect_right
from collections import defaultdict
from datetime import datetime
from math import ceil, isclose
import json
import statistics
import subprocess
import sys
import audit_p3 as raw

eq = raw.equal
DAY = 86400


def segment(t):
    local = datetime.fromtimestamp(t)
    return local.hour // 6 + 4 * (local.weekday() >= 5)


def mean(numbers):
    return statistics.fmean(numbers) if numbers else None


def scores(trials, now, days):
    keep = [p for p in trials if now - days * DAY <= p['At'] and p['End'] <= now]
    baseline = [abs(p['Baseline'] - p['Actual']) for p in keep]
    candidate = [abs(p['Personal'] - p['Actual']) for p in keep]
    errors = [abs(p['Applied'] - p['Actual']) for p in keep]
    gains = [x - y for x, y, p in zip(baseline, candidate, keep) if p['Ready']]
    intervals = [p for p in keep if p['Low'] is not None]
    hits = sum(p['Covered'] for p in intervals)
    return dict(Days=days, Hours=len(keep), Comparable=len(gains), Selected=sum(p['Chosen'] for p in keep),
                Intervals=len(intervals), Hits=hits, Baseline=mean(baseline), Personal=mean(candidate), Applied=mean(errors),
                Gain=mean(gains), Coverage=hits*100/len(intervals) if intervals else None,
                GainSE=statistics.stdev(gains)/len(gains)**.5 if len(gains)>1 else None)


def prior(values, start, near, active):
    rows = [p for p in values if start - 30 * DAY <= p['At'] and p['End'] <= start]
    w,m = scores(rows,start,7),scores(rows,start,30)
    use = (m['Comparable']>=8 and m['Gain']>=.05 and m['Gain']>m['GainSE'] and
           (w['Comparable']<4 or w['Gain']>=0))
    band = None
    if len(rows)>=8:
        errors = sorted(abs(p['Actual']-p['Applied']) for p in rows)
        band = max(.5,errors[min(len(errors),ceil(.8*(len(errors)+1)))-1])
    personal = near
    if len(rows)>=4:
        weights=[]
        for p in rows:
            earlier=p['Segment']
            slot=segment(start)
            wgt=2**((p['End']-start)/(10*DAY))
            if earlier%4==slot%4:wgt*=3
            if earlier//4==slot//4:wgt*=1.5
            if min(2,p['Roots'])==min(2,active):wgt*=2
            a,b=sorted((near,p['initial']))
            wgt*=((a+1)/(b+1))**2
            weights.append((p['Actual']*3600/(p['End']-p['At']),wgt))
        cum=0
        for v,weight in sorted(weights):
            cum+=weight
            if cum*2>=sum(wgt for _,wgt in weights):
                personal=(v+near)/2
                break
    return w,m,use,band,personal,len(rows),sum(p['Segment']==segment(start) for p in rows)


def windows(pop, q, mins):
    epochs={}
    for at,plan,length,reset,used,_ in sorted(pop.rates, key=lambda t:t[0]):
        if (at>q['time'] or at<q['time']-60*DAY-60*mins or not reset or
            (plan or '').casefold()!=(q['plan'] or '').casefold() or length!=mins or not reset-60*mins<=at<reset):
            continue
        match=next((r for r in epochs if abs(r-reset)<=5),reset)
        series=epochs.setdefault(match,{})
        if at not in series or used>series[at][0]:series[at]=used,reset
    # Keep the first observation 60-63 minutes later. Reject reversals, not
    # slow days or zero change. Greedily skip overlapping intervals.
    probes=[]
    rejected=0
    for series in epochs.values():
        ts=sorted(series)
        skip=0
        for i,start in enumerate(ts):
            used,reset=series[start]
            if (start<q['time']-60*DAY or start<skip or not 0<used<100 or
                start<reset-60*mins+max(300,60*mins//50)):continue
            j=bisect_right(ts,start+3599)
            if j==len(ts):break
            end=ts[j]
            if end>start+3780 or end>=reset or abs(series[end][1]-reset)>5 or series[end][0]<used:continue
            if any(series[ts[k]][0]-series[ts[k+1]][0]>1.00001 for k in range(i,j)):
                rejected+=1
                continue
            probes.append((start,end,series))
            skip=end
    return sorted(probes,key=lambda x:x[0]),rejected


def compare(d,e,place):
    for k,v in e.items():
        if k=='initial':continue
        eq(d[k],v,place,k)


def verify(pop,q,win,actual):
    length=win['minutes']
    activity=sorted((ts//1000, pop.root.get(owner,owner)) for owner,ts in pop.ledger.values())
    clock=[x[0] for x in activity]
    def roots(at):
        return len({x[1] for x in activity[bisect_right(clock,at-600):bisect_right(clock,at)]})
    pairs,skips=windows(pop,q,length)
    tests=[]
    matched={at for at,plan,mins,_,_,here in pop.rates if here and mins==length and plan==q['plan']}
    for at,end,series in pairs:
        if tests and at<tests[-1]['End']:continue
        used,reset=series[at]
        history={t:x for t,(x,r) in series.items() if abs(reset-r)<=5 and t<at}
        expected,cases=raw.forecast(at,100-used,length,reset,history)
        if not cases:continue
        near=expected['NearRate']
        active=roots(at)
        week,month,use,band,personal,count,same=prior(tests,at,near,active)
        spill=(end-at-3600)*cases[1]['Rate']/3600
        base=min(100-used,near+spill)
        alt=min(100-used,personal+spill)
        chosen=alt if use else base
        low=max(0,chosen-band) if band is not None else None
        high=min(100-used,chosen+band) if band is not None else None
        observed=series[end][0]-used
        row=dict(At=at,End=end,Reset=reset,Segment=segment(at),Roots=active,Used=used,Actual=observed,
                 Baseline=base,Personal=alt,Applied=chosen,Low=low,High=high,Ready=count>=4,Chosen=use,
                 Covered=low is not None and low-1e-9<=observed<=high+1e-9,initial=near)
        compare(actual['Trials'][len(tests)],row,at)
        tests.append(row)
    eq(len(tests),len(actual['Trials']),'independent hourly pairs')
    at=q['time'];remaining=win['remaining'];reset=win['reset']
    assert remaining is not None and 0<remaining<100 and at<reset
    hist=defaultdict(float)
    for t,plan,m,r,u,_ in pop.rates:
        if plan==q['plan'] and m==length and r and abs(r-reset)<=5 and t<at and t<r:
            hist[t]=max(hist[t],u)
    scenario,cases=raw.forecast(at,remaining,length,reset,hist)
    active=roots(at)
    week,month,use,band,personal,count,same=prior(tests,at,scenario['NearRate'],active)
    for title,value in (('Week',week),('Month',month)):compare(actual[title],value,title)
    thru=min(reset,at+3600)
    full=thru==at+3600
    selected=full and use
    base=cases[1]['NextUse']
    candidate=min(remaining,personal*(thru-at)/3600)
    point=candidate if selected else base
    low=max(0,point-band) if band is not None and full else None
    high=min(remaining,point+band) if band is not None and full else None
    confidence='不足'
    if low is not None:
        confidence=('较高' if month['Intervals']>=24 and month['Coverage']>=75 and same>=4 and band<=2
                    else '中' if month['Intervals']>=8 and month['Coverage']>=60 and same>=2 else '低')
    compare(actual,dict(At=at,Reset=reset,Minutes=length,Through=thru,Roots=active,SameSegment=same,
            Segment=segment(at),Next=point,Normal=base,Personal=candidate,Low=low,High=high,Confidence=confidence,
            Method='个人习惯' if selected else '正常情景',HistoryHours=count),'at snapshot')
    compare(actual,{k:scenario[k] for k in ['Spent','Budget','BudgetStart','BudgetEnd','Over','PartialBudget']},'budget')

    empty,remain=cases[1]['EmptyAt'],cases[1]['Remaining']
    if selected:
        rows=[p for p in tests if p['At']>=at-30*DAY]
        hourly=[p['Actual']*3600/(p['End']-p['At']) for p in rows]
        average=statistics.mean(hourly)
        weights=[1.]*8
        if average>0:
            for i in range(8):
                ratios=[x/average for p,x in zip(rows,hourly) if p['Segment']==i]
                weights[i]=min(1.5,max(.5,(6+sum(ratios))/(6+len(ratios))))
        normalizer=statistics.mean(weights[:4]*5+weights[4:]*2)
        remain,empty=remaining,None
        for t in range(at,reset,3600):
            stop=min(t+3600,reset)
            rate=point if t==at else cases[1]['Rate']*weights[segment((t+stop)//2)]/normalizer
            if rate*(stop-t)/3600>=remain and rate>0:
                exhausted=t+ceil(3600*remain/rate)
                if exhausted<reset:empty=exhausted
                remain=0
                break
            remain-=rate*(stop-t)/3600
    compare(actual,dict(RemainingAtReset=remain,EmptyAt=empty),'projection')
    same_thread=[p for p in tests if p['At'] in matched and p['End'] in matched]
    print('Forecast as of',datetime.fromtimestamp(at),'from this thread',at in matched,'minutes',length,'remaining',remaining,
        'reset',datetime.fromtimestamp(reset),'next',point,'interval',low,high,'confidence',confidence,'method',actual['Method'])
    print('Budget',scenario['Budget'],'partial',scenario['PartialBudget'],'spent',scenario['Spent'],'start',datetime.fromtimestamp(scenario['BudgetStart']))
    print('Historical windows',len(tests),'reversal candidates rejected',skips,'current-thread endpoints among non-overlapping pairs',len(same_thread))
    print('7 days',week)
    print('30 days',month)
    if same_thread:
        print('Matched current-thread pairs',scores(same_thread,at,30))


def check_activity(pop, report, first=None, end=None, split=True):
    def included(d):
        return first is None or first <= d < end
    last = defaultdict(int)
    totals = defaultdict(list)
    for thread, stamp in pop.ledger.values():
        if included(datetime.fromtimestamp(stamp / 1000).date()):
            key = thread if split else pop.root[thread]
            last[key] = max(last[key], stamp // 1000)
    for thread, records in pop.entries.items():
        for day, counters in records:
            if included(day):
                totals[thread if split else pop.root[thread]].append(counters)
    rows = report['bySession']
    eq(len(rows), len(last), 'filtered session count')
    eq(len({row['Id'] for row in rows}), len(rows), 'unique sessions')
    for row in rows:
        key = row['Id']
        eq(row['Last'], last[key], 'last usage inside selected interval')
        raw.counter(row['Count'], raw.add(totals[key]), 'filtered total')


def history(pop, cache):
    # Each report has its own list of byte offsets. Only changed logs are replayed.
    active_dates = sorted({d for items in pop.entries.values() for d, _ in items if d < pop.today})
    if not active_dates:
        print('No usage before today for historical checks')
        return
    historical = active_dates[-1]
    monday = pop.today - raw.timedelta(days=pop.today.weekday())
    for period, start, days in [('day', historical, 1), ('week', monday - raw.timedelta(days=7), 7)]:
        for split in (True, False):
            args=[raw.EXE,'--report','--audit-offsets','--sessions','--period',period,
                  '--date',start.isoformat(),'--cache-dir',cache]
            if split:
                args.append('--split')
            result=json.loads(subprocess.check_output(args))
            assert result['failed']==result['ignoredLines']==0
            pop.refresh(result)
            check_activity(pop,result,start,start+raw.timedelta(days=days),split)
            print('History',period,'split' if split else 'merged',len(result['bySession']),'rows OK')


def main():
    args=[raw.EXE,'--report','--personal','--health','--thread','current','--audit-offsets','--split','--sessions',
          '--days','--cache-dir',raw.ROOT/'build'/'p5cache']
    result=json.loads(subprocess.check_output(args))
    health=result['health']
    assert result['failed']==result['ignoredLines']==0 and health['Matched'] and health['Offline']
    assert health['Traffic']['Sent']=={} and health['Traffic']['ModelRequests']==health['Traffic']['ModelTokens']==0
    pop=raw.Replay()
    pop.refresh(result)
    eq(result['live']['current']['id'],raw.CURRENT,'requested session resolved')
    mine=next(row for row in result['bySession'] if row['Id']==raw.CURRENT)
    raw.counter(mine['Count'],raw.add(x for _,x in pop.entries[raw.CURRENT]),'current thread')
    all_dates=defaultdict(list)
    for items in pop.entries.values():
        for day,row in items:all_dates[day].append(row)
    monday=pop.today-raw.timedelta(days=pop.today.weekday())
    raw.counter(result['today'],raw.add(all_dates[pop.today]),'today')
    raw.counter(result['week'],raw.add(x for d,items in all_dates.items() if monday<=d<monday+raw.timedelta(days=7) for x in items),'week')
    for d,items in all_dates.items():
        raw.counter(result['byDay'][d.isoformat()],raw.add(items),'day',str(d))
    check_activity(pop,result)
    print('Report at',result['asOf'],'prefixes',len(result['readOffsets']),'unique records',len(pop.ledger),
          'sessions with usage',len(result['bySession']),'current',mine['Count'],'day',result['today']['Total'],'week',result['week']['Total'])
    q=result['quota']
    eq(q['time'],max(t for t,*_ in pop.rates),'freshest local allowance')
    for win,actual in zip(q['windows'],result['personal'],strict=True):
        assert any(t==q['time'] and m==win['minutes'] and exp==win['reset'] and 100-used==win['remaining'] and plan==q['plan']
            for t,plan,m,exp,used,_ in pop.rates)
        verify(pop,q,win,actual)
    if '--history' in sys.argv:
        history(pop,raw.ROOT/'build'/'p5cache')
    print('PASS independent audit checks',raw.checked)


if __name__=='__main__':
    main()
