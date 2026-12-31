"""Validate Codex Pulse P1 independently against the invoking modern Codex thread.

Python 3.11+. No transcript, titles, credentials or account identifiers written.
"""
import json
from datetime import datetime
from math import isclose
from pathlib import Path
import os
from statistics import mean
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
HOME = Path(os.environ.get("CODEX_HOME", Path.home()/".codex"))
SID = os.environ["CODEX_THREAD_ID"]


def snapshot():
    exe = ROOT / ("build/stage/CodexPulse.exe" if "--stage" in sys.argv else "plugins/codex-pulse/bin/CodexPulse.exe")
    cmd = [exe, "--report", "--insights", "--thread",
           "current", "--cache-dir", ROOT/"build/p1cache"]
    r = json.loads(subprocess.run(cmd, capture_output=True, check=True).stdout)
    assert r["failed"] == r["ignoredLines"] == 0
    assert r["live"]["current"]["id"] == r["insights"]["current"]["ThreadId"] == SID
    return r


def equal(x, y):
    assert x == y or (x is not None and y is not None and isclose(x, y, rel_tol=1e-10)), (x, y)


def verify_cache(events, reported):
    total = sum(e[1]["usage"]["input_tokens"] for e in events)
    cached = sum(e[1]["usage"]["cached_input_tokens"] for e in events)
    rate = 100*cached/total if total else None
    if not events and reported is None:
        return None
    assert (total, cached, total-cached, len(events)) == tuple(
        reported[k] for k in ("Input", "Cached", "Uncached", "Requests"))
    equal(rate, reported["Hit"])
    return rate


def forecast(q, f):
    assert q["time"] == f["At"] and q["source"] == f["Source"]
    w = next(x for x in q["windows"] if x["minutes"] == f["Minutes"] and x["reset"] == f["Reset"])
    at, rem, mins, reset = q["time"], w["remaining"], w["minutes"], w["reset"]
    equal(rem, f["Remaining"])
    if not rem or not mins or not reset or f["Stale"]:
        print("Forecast suppressed or depleted", f["Status"])
        return
    window = mins*60
    start = reset-window
    elapsed = at-start
    equal(100*elapsed/window, f["ElapsedPercent"])
    unit = 86400 if mins >= 1440 else 3600
    equal(rem/max(1, (reset-at)/unit), f["Budget"])
    if elapsed < max(300, window//50) or rem == 100:
        assert f["Pace"] is None and f["EmptyAt"] is None
        return
    used_per_second = (100-rem)/elapsed
    depletion = start+100/used_per_second
    equal(window*used_per_second, f["ProjectedUsed"])
    equal(window/(depletion-start), f["Pace"])
    if depletion < reset-0.5:
        assert abs(f["EmptyAt"] - depletion) <= 0.501
    else:
        assert f["EmptyAt"] is None or abs(f["EmptyAt"]-reset) <= 1
    print("Forecast", datetime.fromtimestamp(at), "window_minutes", mins, "remaining", rem,
          "elapsed_pct", f["ElapsedPercent"], "pace", f["Pace"], "budget", f["Budget"],
          "empty_at", datetime.fromtimestamp(f["EmptyAt"]) if f["EmptyAt"] else None,
          "reset", datetime.fromtimestamp(reset), "sensitive", f["Sensitive"])


def backtest(values, f):
    # Walk forward on the same allowance cycle. Server reset times here can
    # alternate by a second. Do not mix windows of different lengths.
    same = sorted({(at, used, reset) for at, used, mins, reset in values if
                   mins == f["Minutes"] and abs(reset-f["Reset"])<=2 and at<=f["At"]})
    if not same:
        print("No matching historical local quota snapshots.")
        return
    print("Thread quota samples", len(same), "last", same[-1])
    if same[-1][0] == f["At"]:
        equal(100-same[-1][1], f["Remaining"])
    period = f["Minutes"]*60
    errors = []
    for i,(t0, used, reset) in enumerate(same):
        if used<=0 or t0-reset+period<max(300, period//50):
            continue
        future = next((r for r in same[i+1:] if r[0]-t0>=3600),None)
        if not future or future[0]-t0>3780:
            continue
        t1, observed, _ = future
        predicted = min(100, used*(1+(t1-t0)/(period-reset+t0)))
        if not errors:
            print("First one-hour projection", datetime.fromtimestamp(t0), used,
                  "->", datetime.fromtimestamp(t1), "predicted", predicted, "observed", observed)
        errors.append(abs(predicted-observed))
    if errors:
        print("Overlapping 60-63 min checks", len(errors), "MAE percentage points", mean(errors),
              "max", max(errors))


def check():
    r = snapshot()
    a = r["insights"]["current"]
    print("Snapshot", r["asOf"], "cutoff", a["LastOrdinal"], "files", r["files"])
    files = sorted((HOME/"sessions").rglob("*"+SID+"*.jsonl"))
    assert files, "Needs a local uncompressed session with ordinals."
    ledger, contexts, markers, items, allowances = {}, [], [], [], []
    for path in files:
        with path.open("rb") as reader:
            for line in reader:
                if not line.endswith(b"\n"):
                    break
                row = json.loads(line)
                ord_ = row["ordinal"]
                if ord_>a["LastOrdinal"]:
                    break
                ts = datetime.fromisoformat(row["timestamp"].replace("Z","+00:00")).timestamp()
                p, typ = row["payload"], row["type"]
                if typ=="token_usage_record" and p["thread_id"]==SID:
                    ledger.setdefault(p["response_id"],(ord_,p))
                if typ=="compacted":
                    markers.append((ord_,p.get("compaction_response_id"),int(ts*1000)))
                if typ=="event_msg" and p.get("type")=="item_completed" and p["item"]["type"]=="ContextCompaction":
                    items.append((ord_,p["completed_at_ms"]-p["started_at_ms"]))
                if typ=="event_msg" and p.get("type")=="token_count":
                    info = p.get("info") or {}
                    last = (info.get("last_token_usage") or {}).get("total_tokens")
                    if last:
                        contexts.append((ord_, last))
                    q = p.get("rate_limits") or {}
                    if q.get("limit_id") in (None, "codex"):
                        for k in ("primary", "secondary"):
                            w = q.get(k)
                            if w and w.get("resets_at") and w.get("window_minutes"):
                                allowances.append((int(ts),w["used_percent"],w["window_minutes"],w["resets_at"]))
    data = sorted(ledger.values(), key=lambda x:x[0])
    tid = r["live"]["current"]["turn"]["TurnId"]
    current_turn = [e for e in data if e[1]["turn_id"]==tid]
    print("All", len(data), a["All"]["Input"], a["All"]["Cached"], verify_cache(data,a["All"]),
          "turn", verify_cache(current_turn,a["Turn"]), "last 20", verify_cache(data[-20:],a["Recent"]))
    for e, bar in zip(data[-20:], a["Trail"],strict=True):
        verify_cache([e], bar)
    for k in ("today","week"):
        q = r[k]
        equal(100*q["Cached"]/q["Input"] if q["Input"] else None, r["insights"][k]["Hit"])
    assert len(markers)==len(a["History"])
    for i, (ordinal, request, ms) in enumerate(markers):
        item = next(x for x in a["History"] if x["Event"]["Ordinal"]==ordinal)
        comp = item["Event"]
        assert abs(ms-comp["AtMs"])<=1
        left = markers[i-1][0] if i else -1
        right = markers[i+1][0] if i+1<len(markers) else float("inf")
        pre = [amt for o,amt in contexts if left<o<ordinal]
        post = [amt for o,amt in contexts if ordinal<o<right]
        if pre and post:
            released = pre[-1]-post[0]
            assert (pre[-1],post[0],released)==(comp["Before"],comp["After"],comp["Released"])
            equal(100*released/pre[-1],comp["Reduction"])
        if items:
            timing = next((delta for o,delta in items if ordinal<=o<right),None)
            if timing:
                assert timing==comp["DurationMs"]
        before = [e for e in data if left<e[0]<ordinal and e[1]["response_id"]!=request and e[1]["usage"]["input_tokens"]][-5:]
        after = [e for e in data if ordinal<e[0]<right and e[1]["usage"]["input_tokens"]][:5]
        hit1,hit2 = verify_cache(before,item["Before"]),verify_cache(after,item["After"])
        first = verify_cache(after[:1],item["FirstAfter"])
        if hit1 is not None and hit2 is not None:
            equal(hit2-hit1,item["DeltaPoints"])
        print("Compaction", ordinal, comp["Before"], comp["After"], comp["Released"], comp["Reduction"],
              comp["DurationMs"], "cache before/first/after",hit1,first,hit2)
    assert len(r["insights"]["forecasts"])==len((r["quota"] or {}).get("windows",[]))
    for f in r["insights"]["forecasts"]:
        forecast(r["quota"],f)
        backtest(allowances,f)
    print("P1 calculation checks passed.")


if __name__=="__main__":
    check()
