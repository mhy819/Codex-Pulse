"""Measure a reference and a staged monitor on the same machine. No account calls.
Defaults expect the reference in the plugin folder and the candidate under build/stage.
After publishing, pass the absolute path of the previous executable as --old.
"""
import argparse
import json
from pathlib import Path
import statistics
import subprocess
import time
import uuid

ROOT=Path(__file__).resolve().parents[1]


def read(exe,cache,mode):
    args=[exe,'--report']
    args+=['--no-cache'] if cache is None else ['--cache-dir',cache]
    for attempt in range(3):
        start=time.perf_counter()
        process=subprocess.run(args,stdout=subprocess.PIPE)
        if process.returncode not in (0,2):process.check_returncode()
        result=json.loads(process.stdout)
        if result['ignoredLines']==result['failed']==0:break
        print("Rejected partial scan",exe.name,result['files'],result['failed'],result['ignoredLines'],flush=True)
        if mode=='cold':
            cache=cache.with_name(cache.name+'-retry')
            args[-1]=cache
    assert result['ignoredLines']==result['failed']==0
    elapsed=round(time.perf_counter()-start,3)
    return dict(scanMs=result['scanMs'],wallSec=elapsed,files=result['files'],reads=result['fileReads'],
                cached=result['fromCache'],requests=result['week']['Requests'],time=result['asOf']),cache


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--old',type=Path,default=ROOT/'plugins/codex-pulse/bin/CodexPulse.exe')
    parser.add_argument('--new',type=Path,default=ROOT/'build/stage/CodexPulse.exe')
    parser.add_argument('--runs',type=int,default=3)
    options=parser.parse_args()
    assert 1<=options.runs<=20 and options.old.resolve()!=options.new.resolve()
    run=ROOT/'build'/('compare-'+uuid.uuid4().hex)
    print('Workspace for isolated indexes',run.name)
    results={k:{'raw':[],'cold':[],'warm':[]} for k in ('ref','new')}
    for i in range(options.runs):
        order=[('ref',options.old),('new',options.new)]
        if i%2:order.reverse()
        for key,exe in order:
            folder=run/(key+str(i))
            for mode in ('raw','cold','warm'):
                entry,active=read(exe,None if mode=='raw' else folder,mode)
                if mode=='cold':folder=active
                print(key,i,mode,entry,flush=True)
                if mode=='warm':assert entry['cached']>=.95*entry['files'],entry
                else:assert entry['cached']==0
                results[key][mode].append(entry['scanMs'])
    for mode in ('raw','cold','warm'):
        a,b=(statistics.median(results[k][mode]) for k in ('ref','new'))
        print(mode,'median',a,'->',b,'change %',round((b/a-1)*100,2))
    print('PASS',json.dumps(results))


if __name__=='__main__':
    main()
