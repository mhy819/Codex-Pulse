"""Independent P2 replay for the invoking Codex thread and local model cohorts.

Python 3.11 and zstd on PATH. No conversation, title, arguments, or tool results
are printed or copied. Only complete lines up to the reported ordinal are used.
"""
from collections import defaultdict
from datetime import datetime
from math import ceil, isclose
from pathlib import Path
import json
import os
import statistics as stats
import sqlite3
import subprocess
import sys
from scan_lines import complete_lines

ROOT = Path(__file__).resolve().parents[1]
HOME = Path(os.environ.get("CODEX_HOME", Path.home() / ".codex"))
CURRENT = os.environ["CODEX_THREAD_ID"]
EXE = ROOT / ("build/stage/CodexPulse.exe" if "--stage" in sys.argv
              else "plugins/codex-pulse/bin/CodexPulse.exe")


def report(*args):
    r = subprocess.run([EXE, "--report", "--thread", "current", "--diagnostics",
                        "--cache-dir", ROOT / "build/p2cache", *args], check=True, capture_output=True)
    data = json.loads(r.stdout)
    assert data["failed"] == data["ignoredLines"] == 0 and data["live"]["current"]["id"] == CURRENT
    return data


def ms(iso):
    return round(datetime.fromisoformat(iso.replace("Z", "+00:00")).timestamp()*1000)


def close(x, y):
    assert x == y or (x is not None and y is not None and isclose(x, y, rel_tol=1e-10)), (x, y)


def merged_duration(intervals):
    # Sorted merge, independent of the application's active-event counters.
    length = end = 0
    for left, right in sorted(intervals):
        length += max(0, right-max(end, left))
        end = max(end, right)
    return length


def records(stop):
    items = {}
    for f in (HOME/"sessions").rglob("*"+CURRENT+"*.jsonl"):
        for raw in f.open("rb"):
            if not raw.endswith(b"\n"):
                break
            r = json.loads(raw)
            if r.get("ordinal", -1) > stop:
                break
            if r.get("ordinal", -1) >= 0:
                items[r["ordinal"]] = (ms(r["timestamp"]), r["type"], r["payload"])
    assert stop in items, "A modern uncompressed thread with ordinal numbers is required"
    return [items[o] for o in sorted(items)]


def compare_turns(data, rows):
    diag = data["diagnostics"]
    by_id = {p["TurnId"]: p for p in diag["turns"]}
    starts = [n for n, (t, typ, p) in enumerate(rows)
              if typ == "event_msg" and p.get("type") in ("task_started", "turn_started")]
    seen, samples, markers = set(), [], []
    assert len(starts) == len(by_id)
    for number, (i, j) in enumerate(zip(starts, starts[1:]+[len(rows)]), 1):
        start, _, meta = rows[i]
        tid = meta["turn_id"]
        profile = by_id[tid]
        model = effort = ttft = elapsed = end = None
        tools, gen, comp, open_calls = [], [], [], {}
        request_start = 0
        boundary = start
        output = nreq = 0
        for t, typ, p in rows[i:j]:
            kind = p.get("type")
            if typ == "turn_context":
                model, effort = p["model"], p.get("effort")
            elif typ == "response_item":
                if kind in ("function_call", "custom_tool_call"):
                    created = round(p["internal_chat_message_metadata_passthrough"]["create_time"]*1000)
                    if 0 < t-created <= 600000:
                        gen.append((created, t))
                    open_calls[p["call_id"]] = (t, p["name"])
                elif kind in ("function_call_output", "custom_tool_call_output"):
                    a, name = open_calls.pop(p["call_id"])
                    tools.append((a, t, name))
            elif typ == "event_msg" and kind == "item_completed":
                a, b = p.get("started_at_ms"), p.get("completed_at_ms")
                if not a or not b or b <= a:
                    continue
                if p["item"]["type"] == "ContextCompaction":
                    comp.append((a, b))
                if p["item"]["type"] in ("Reasoning", "AgentMessage") and b-a <= 600000:
                    gen.append((a, b))
            elif typ == "event_msg" and kind in ("task_complete", "turn_complete", "turn_aborted", "turn_failed"):
                end, ttft, elapsed = t, p.get("time_to_first_token_ms"), p.get("duration_ms")
            elif typ == "token_usage_record" and p["response_id"] not in seen:
                u = p["usage"]
                nreq += 1
                output += u["output_tokens"]
                span = merged_duration(gen[request_start:]) if u["output_tokens"] > 0 else 0
                samples.append((t, p["response_id"], u["input_tokens"], u["cached_input_tokens"],
                                u["total_tokens"], u["output_tokens"], span, t-boundary))
                boundary = t
                seen.add(p["response_id"])
                request_start = len(gen)
            elif typ == "compacted":
                markers.append((t, p.get("compaction_response_id")))
                boundary = t
        assert (profile["Start"], profile["FirstMs"], profile["ReportedMs"], profile["Model"], profile["Effort"]) == (
            start, ttft, elapsed, model, effort)
        if end:
            assert profile["End"] == end
        stop = end or ms(data["asOf"])
        assert abs(profile["End"]-stop) <= 1
        assert (profile["Output"], profile["Requests"], profile["Matched"], profile["Calls"]) == (
            output, nreq, len(tools), len(tools)+len(open_calls))
        expected = sorted(tools, key=lambda x: (x[0]-x[1], x[0]))[:10]
        assert [(x["Start"], x["End"], x["Name"]) for x in profile["Slowest"]] == expected

        def covered(segments):
            return merged_duration([(max(a, start), min(b, stop)) for a, b in segments])
        c, cm = covered(comp), covered(comp+gen)
        total = covered(comp+gen+[(a, b) for a, b, _ in tools])
        actual = [profile[k] for k in ("ModelMs", "ToolMs", "CompactMs", "OtherMs")]
        assert actual[:3] == [cm-c, total-cm, c], (actual, cm, total, c)
        assert profile["WallMs"] == sum(actual) and abs(actual[-1]-(stop-start-total)) <= 1
        if profile["Segments"]:
            seg = profile["Segments"]
            assert seg[0]["Start"] == start and seg[-1]["End"] == profile["End"]
            assert all(a["End"] == b["Start"] for a, b in zip(seg, seg[1:]))
            assert sum(x["Ms"] for x in seg) == profile["WallMs"]
            assert len(diag["steps"]) == len(gen)+len(tools)+len(open_calls)+len(comp)
        print("turn", number, "ttft", ttft, "wall", profile["WallMs"], "split", actual,
              "calls", len(tools), "slowest", max((b-a for a, b, n in tools), default=None))
    return samples, markers


def compare_cache(data, samples, markers):
    d = data["diagnostics"]["context"]
    history = data["insights"]["current"]["History"]
    assert sorted(x["Event"]["AtMs"] for x in history) == [t for t, _ in markers]
    ids = set(token for _, token in markers)
    normal = [s for s in samples if s[2] and s[1] not in ids]
    points = [(x["AtMs"], x["Used"]) for x in d["Points"] if not x["Reset"]]
    assert points == [(s[0], s[4]) for s in normal]
    observed = d["Recoveries"]
    cycle = [0] + [x[0] for x in markers] + [10**16]

    def test_change(group, reported):
        ms_gen = sum(x[6] for x in group)
        out = sum(x[5] for x in group if x[6])
        assert (ms_gen, out) == (reported["MeasuredMs"], reported["MeasuredOutput"])
        close(1000*out/ms_gen if ms_gen else None, reported["Rate"])
        wall = sum(x[7] for x in group if x[7] > 0)
        close(1000*sum(x[5] for x in group if x[7] > 0)/wall if wall else None, reported["Throughput"])
        close(stats.mean(x[2]-x[3] for x in group) if group else None, reported["MeanUncached"])

    def hit(x):
        return 100*x[3]/x[2]

    def check(index, row, at, base, rest):
        recovered = next((x for x in rest if hit(x) >= 90), None)
        stop = rest.index(recovered)+1 if recovered else len(rest)
        assert row["Requests"] == stop
        close(base, row["Baseline"])
        close(hit(rest[0]) if rest else None, row["FirstHit"])
        close(hit(recovered) if recovered else None, row["RecoveredHit"])
        close(recovered[0]-at if recovered else None, row["ElapsedMs"])
        print("recovery", index, "first", row["FirstHit"], "requests", stop, "ms", row["ElapsedMs"])
        return stop

    count = 0
    for i in range(len(cycle)-1):
        batch = [s for s in normal if cycle[i] < s[0] < cycle[i+1]]
        consumed = 0
        if i:
            h = history[-i]
            before = [s for s in normal if cycle[i-1] < s[0] <= h["Event"]["BeforeMs"]][-5:]
            test_change(before, h["Before"])
            test_change(batch[:5], h["After"])
            r = next(x for x in observed if x["AtMs"] == cycle[i])
            consumed = check(i, r, cycle[i], h["Before"]["Hit"], batch)
            print("  estimate_tps", h["Before"]["Rate"], h["After"]["Rate"],
                  "throughput", h["Before"]["Throughput"], h["After"]["Throughput"],
                  "mean_uncached", h["Before"]["MeanUncached"], h["After"]["MeanUncached"])
            count += 1
        for j, s in enumerate(batch):
            if j < max(consumed, 3):
                continue
            prior = batch[max(0,j-5):j]
            baseline = 100*sum(x[3] for x in prior)/sum(x[2] for x in prior)
            if baseline >= 90 and baseline-hit(s) >= 20:
                row = next(x for x in observed if x["AtMs"] == s[0])
                assert row["GapMs"] == s[0]-batch[j-1][0] and row["Drop"]
                consumed = j+check("drop", row, s[0], baseline, batch[j:])
                count += 1
    assert len(observed) == count
    return normal


def local_history(until):
    histories = []
    groups = defaultdict(list)
    statuses = {}
    state = HOME / "thread_history_1.sqlite"
    if state.is_file():
        with sqlite3.connect(state.as_uri()+"?mode=ro", uri=True) as db:
            statuses = {(thread, turn): status for thread, turn, status in
                        db.execute("select thread_id,turn_id,status from thread_turns")}
    totals = defaultdict(int)
    for d in ("sessions", "archived_sessions"):
        for path in (HOME/d).rglob("*.jsonl*"):
            if not path.name.endswith((".jsonl", ".jsonl.zst")):
                continue
            owner = model = level = None
            root = None
            first = window = last = 0
            start = None
            turn = None
            cycle = []
            for raw in complete_lines(path):
                head = raw[:320]
                if not any(k in head for k in [b'"token_count"', b'"session_meta"', b'"turn_context"',
                                                b'"task_started"', b'"task_complete"', b'"compacted"',
                                                b'"turn_aborted"', b'"token_usage_record"']):
                    continue
                r = json.loads(raw)
                p, kind = r["payload"], r["type"]
                if kind == "session_meta" and owner is None:
                    owner = p.get("id")
                    root = p.get("session_id") or owner
                    first = p.get("subagent_history_start_ordinal") or 0
                if not owner or r.get("ordinal", 0) < first or p.get("thread_id", owner) != owner:
                    continue
                stamp = ms(r["timestamp"])
                if stamp > until:
                    continue
                k = p.get("type")
                if kind == "turn_context":
                    model, level = p.get("model"), p.get("effort")
                elif kind == "token_usage_record":
                    root = p.get("session_id") or root
                    model = model or p.get("model")
                    if p["usage"]["input_tokens"] > 0:
                        cycle.append((stamp, p["response_id"], p["usage"]["total_tokens"], model, window))
                elif kind == "event_msg" and k == "task_started":
                    start = stamp
                    model, level = None, None
                    turn = p.get("turn_id")
                    window = p.get("model_context_window") or window
                elif kind == "event_msg" and k == "task_complete":
                    status = "failed" if p.get("error") is not None or p.get("status") == "failed" else "completed"
                    if (owner, turn) in statuses and turn == p.get("turn_id"):
                        assert statuses[owner, turn] == status, (statuses[owner, turn], status)
                        totals[status] += 1
                    if status == "completed" and owner == root and start and model and model != "codex-auto-review" and turn == p.get("turn_id"):
                        groups[model, level].append((stamp-start, p.get("time_to_first_token_ms")))
                    start = None
                elif kind == "event_msg" and k == "turn_aborted":
                    if (owner, turn) in statuses and turn == p.get("turn_id"):
                        assert statuses[owner, turn] == "interrupted"
                        totals["interrupted"] += 1
                    start = None
                elif kind == "event_msg" and k == "token_count":
                    info = p.get("info") or {}
                    window = info.get("model_context_window") or window
                    last = (info.get("last_token_usage") or {}).get("total_tokens") or last
                elif kind == "compacted":
                    if window and last and .8*window <= last <= 1.1*window and p.get("trigger") != "manual":
                        ordinary = [s for s in cycle if s[1] != p.get("compaction_response_id")]
                        histories.append((stamp, owner, model, window, last, ordinary))
                    cycle, last = [], 0
    print("verified against thread_turns", dict(totals))
    return sorted(histories), groups


def compare_models(data, groups):
    reported = {(r["Model"], r["Effort"]): r for r in data["diagnostics"]["models"]}
    assert set(groups) == set(reported), (set(groups)-set(reported), set(reported)-set(groups))
    for key, rows in groups.items():
        r = reported[key]
        first = [f for _, f in rows if f is not None]
        assert (len(rows), len(first)) == (r["Turns"], r["FirstCount"]), (key, len(rows), r["Turns"])
        close(stats.median(first) if first else None, r["MedianFirstMs"])
        close(stats.median(a for a, _ in rows), r["MedianWallMs"])
    print("model/effort groups", len(reported), "complete main turns", sum(map(len, groups.values())))


def estimate(ordinary, histories, model, window, at, used):
    targets = [c[4] for c in histories if c[0] < at and c[2] == model and c[3] == window]
    anchor = stats.median(targets) if len(targets) >= 3 else window*.95
    deltas = []
    for left, right in reversed(list(zip(ordinary, ordinary[1:]))):
        if left[3:] != (model, window) or right[3:] != (model, window) or right[2] < left[2]:
            break
        deltas.append(right[2]-left[2])
        if len(deltas) == 24:
            break
    answer = dict(Historical=len(targets), Target=anchor, Samples=len(deltas),
                  PerRequest=None, Requests=0 if used >= anchor else None, Low=None, High=None)
    if len(deltas) < 4 or not sum(deltas):
        return answer
    rate = stats.mean(deltas)
    width = min(4, len(deltas)//4)
    blocks = [stats.mean(deltas[j:j+width]) for j in range(len(deltas)-width+1)]
    rates = stats.quantiles(blocks, n=20, method="inclusive")
    fast = max(rate, rates[16])
    slow = min(rate, rates[2])
    early, late = window*.9, window
    if len(targets) >= 3:
        cuts = stats.quantiles(targets, n=10, method="inclusive")
        early, late = cuts[0], cuts[-1]
    answer.update(PerRequest=rate, Requests=max(0, ceil((anchor-used)/rate)),
                  Low=max(0, ceil((early-used)/fast)), High=max(0, ceil((late-used)/slow)) if slow else None)
    return answer


def forecast(data, histories):
    context = data["diagnostics"]["context"]
    f = context["Forecast"]
    model = data["diagnostics"]["turns"][0]["Model"]
    points = context["Points"]
    last = max([j for j, p in enumerate(points) if p["Reset"]] or [-1])
    series = [(p["AtMs"], None, p["Used"], p["Model"], p["Window"]) for p in points[last+1:]]
    live = data["live"]["current"]["context"]
    if live is None:
        assert not f["Target"]
        return
    assert (live["used"], live["capacity"], live["atMs"]) == (f["Used"], f["Window"], f["AtMs"])
    calc = estimate(series, histories, model, f["Window"], f["AtMs"], f["Used"])
    for k in calc:
        close(calc[k], f[k])
    print("context", f["Used"], "/", f["Window"], calc)


def replay(histories):
    # Forward-only replay at the first crossing in each completed window.
    for threshold in (.8, .90, .925, .94):
        errors, included, width = [], [], []
        for stamp, owner, model, window, prior, cycle in histories:
            first = next((i for i, x in enumerate(cycle) if x[2] >= threshold*window), None)
            if first is None:
                continue
            row = cycle[first]
            f = estimate(cycle[:first+1], histories, model, window, row[0], row[2])
            if f["PerRequest"] is None or f["High"] is None:
                continue
            actual = len(cycle)-first-1
            errors.append(abs(f["Requests"]-actual))
            included.append(f["Low"] <= actual <= f["High"])
            width.append(f["High"]-f["Low"])
            if owner == CURRENT:
                print("  this thread", datetime.fromtimestamp(stamp/1000), "threshold", threshold,
                      "prior", row[2], "target", f["Target"], "prediction", f["Requests"],
                      "interval", (f["Low"], f["High"]), "actual", actual)
        if errors:
            print("backtest", threshold, "N", len(errors), "median_abs", stats.median(errors),
                  "MAE", round(stats.mean(errors), 3), "inside", sum(included),
                  "median width", stats.median(width))


def main():
    data = report()
    here = data["live"]["current"]
    print(data["asOf"], "ordinal", here["lastOrdinal"], "files", data["files"], "cache", data["fromCache"])
    rows = records(here["lastOrdinal"])
    samples, markers = compare_turns(data, rows)
    compare_cache(data, samples, markers)
    done = next((p for p in data["diagnostics"]["turns"] if p["CompactMs"] and not p["Running"]), None)
    if done:
        older = report("--turn", done["TurnId"])["diagnostics"]
        assert older["selected"] == done["TurnId"]
        picked = next(p for p in older["turns"] if p["TurnId"] == done["TurnId"])
        assert sum(r["Ms"] for r in picked["Segments"]) == done["WallMs"]
        print("historical timeline segments", len(picked["Segments"]), "steps", len(older["steps"]))
    if "--quick" not in sys.argv:
        histories, groups = local_history(ms(data["asOf"]))
        print("usable markers", len(histories))
        compare_models(data, groups)
        forecast(data, histories)
        replay(histories)
    print("OK. Diagnostics independently verified.")


if __name__ == "__main__":
    main()
