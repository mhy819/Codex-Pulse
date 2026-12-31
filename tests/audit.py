"""Optional independent read-only cross-check. Requires Python 3.9+ and zstd on PATH."""
import collections
from datetime import datetime, timedelta
import json
import os
from pathlib import Path
import subprocess
import sys
from scan_lines import complete_lines

ROOT = Path(__file__).resolve().parents[1]
HOME = Path(os.environ.get("CODEX_HOME", Path.home() / ".codex"))
KEYS = ("input_tokens", "cached_input_tokens", "output_tokens", "reasoning_output_tokens", "total_tokens")
OUTPUT = ("Input","Cached","Output","Reasoning","Total")


def snapshot():
    exe = ROOT / ("build/stage/CodexPulse.exe" if "--stage" in sys.argv else "plugins/codex-pulse/bin/CodexPulse.exe")
    result = subprocess.run([exe, "--report", "--cache-dir",
                             ROOT / "build/cache", "--sessions", "--days", "--split"],
                            capture_output=True, check=True)
    return json.loads(result.stdout)


def events(path):
    owner, start, ledger, old = None, 0, [], []
    for raw in complete_lines(path):
        head = raw[:240]
        if not any(s in head for s in (b'"session_meta"', b'"token_usage_record"', b'"token_count"')):
            continue
        try:
            item = json.loads(raw)
        except ValueError:
            continue
        p = item["payload"]
        if item["type"] == "session_meta" and owner is None:
            owner = p["id"]
            start = p.get("subagent_history_start_ordinal",0) or 0
            continue
        if item.get("ordinal", start) < start:
            continue
        date = datetime.fromisoformat(item["timestamp"].replace("Z","+00:00")).astimezone().date().isoformat()
        if item["type"] == "token_usage_record" and p["thread_id"] == owner:
            ledger.append((date,owner,p["response_id"],p["usage"]))
        elif p.get("type") == "token_count" and p.get("info"):
            old.append((date,owner,item["timestamp"],p["info"]))
    if ledger:
        yield from ledger
        return
    prior = {}
    for date,thread,ts,info in old:
        current = info["total_token_usage"]
        if not prior and current["total_tokens"] > info["last_token_usage"]["total_tokens"]:
            prior = current
            continue
        if current["total_tokens"] and current["total_tokens"] != prior.get("total_tokens"):
            usage = (info["last_token_usage"] if current["total_tokens"] < prior.get("total_tokens",0)
                     else {k: max(0,current.get(k,0)-prior.get(k,0)) for k in KEYS})
            yield date,thread,thread+ts,usage
        prior = current


def check():
    before = snapshot()
    by_day, by_thread = (collections.defaultdict(collections.Counter) for _ in range(2))
    seen = set()
    paths = [p for folder in ("sessions","archived_sessions") for p in (HOME/folder).rglob("*.jsonl*")
             if p.name.endswith((".jsonl",".jsonl.zst"))]
    for path in paths:
        for day,thread,response_id,u in events(path):
            if response_id in seen:
                continue
            seen.add(response_id)
            for key, field in zip(KEYS,OUTPUT):
                by_day[day][field] += u.get(key,0)
                by_thread[thread][field] += u.get(key,0)
    after = snapshot()
    cases = exact = 0
    for mapping, a, b in [(by_day, before["byDay"],after["byDay"]),
                          (by_thread,{x["Id"]:x["Count"] for x in before["bySession"]},
                           {x["Id"]:x["Count"] for x in after["bySession"]})]:
        for key in set(mapping)|set(a)|set(b):
            for field in OUTPUT:
                lo, hi = a.get(key,{}).get(field,0), b.get(key,{}).get(field,0)
                assert lo <= mapping[key][field] <= hi, (key[-10:],field,lo,mapping[key][field],hi)
                exact += lo == hi
                cases += 1
    today = datetime.fromisoformat(before["asOf"]).date()
    assert today == datetime.fromisoformat(after["asOf"]).date(), "rerun across midnight"
    for label, start in (("today",today),("week",today-timedelta(days=today.weekday()))):
        for field in OUTPUT:
            value = sum(row[field] for day,row in by_day.items() if start.isoformat()<= day <= today.isoformat())
            assert before[label][field] <= value <= after[label][field], (label,field,value)
    print(f"OK: {len(paths)} files, {len(seen)} unique records, {len(by_day)} days, {len(by_thread)} active threads")
    print(f"Matched {cases} measurements: {exact} unchanged and exact, {cases-exact} within live append bounds. Today/week matched.")


if __name__ == "__main__":
    check()
