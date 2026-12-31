"""Read-only independent validation of modern, uncompressed local Codex threads.

Run from Codex with Python 3.11+. This script never copies the transcript to disk.
The report's last ordinal bounds the replay even if more events arrive mid-check.
"""
from collections import defaultdict
from datetime import datetime
import json
import math
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
from urllib.parse import unquote

ROOT = Path(__file__).resolve().parents[1]
HOME = Path(os.environ.get("CODEX_HOME", Path.home() / ".codex"))
EXE = ROOT / ("build/stage/CodexPulse.exe" if "--stage" in sys.argv
              else "plugins/codex-pulse/bin/CodexPulse.exe")
SID = os.environ["CODEX_THREAD_ID"]


def stamp(s):
    return int(datetime.fromisoformat(s.replace("Z", "+00:00")).timestamp() * 1000 + 0.0001)


def query(db, sql, *values):
    with sqlite3.connect((HOME / db).as_uri() + "?mode=ro", uri=True) as connection:
        return connection.execute(sql, values).fetchall()


def route():
    rows = query(".codex-global-state.sqlite",
                 "select value from settings where key=?", "desktop-last-route-v1")
    if not rows:
        return None
    path = json.loads(rows[0][0]).get("route", "").split("?")[0].split("#")[0].split("/")
    if path[:2] != ["", "local"] or len(path) < 3:
        return None
    thread_id = unquote(path[2])
    if thread_id.startswith("client-new-thread:"):
        bindings = query(".codex-global-state.sqlite",
                         "select value from settings where key=?", "client-thread-bindings-v1")
        return json.loads(bindings[0][0]).get(thread_id) if bindings else None
    return thread_id


def report(*args):
    r = subprocess.run([EXE, "--report", "--cache-dir", ROOT / "build/livecache", *args],
                       check=True, capture_output=True)
    snap = json.loads(r.stdout)
    assert snap["failed"] == snap["ignoredLines"] == 0
    return snap


def events(thread_id, stop):
    records = {}
    for path in (HOME / "sessions").rglob("*" + thread_id + "*.jsonl"):
        with path.open("rb") as reader:
            for line in reader:
                if not line.endswith(b"\n"):
                    break
                row = json.loads(line)
                seq = row.get("ordinal", -1)
                if seq > stop:
                    break
                if seq >= 0:
                    records[seq] = row
    assert stop in records, "Need a local uncompressed rollout with ordinal numbers"
    for seq in sorted(records):
        row = records[seq]
        yield stamp(row["timestamp"]), row["type"], row["payload"]


def duration(spans):
    # Sweep endpoints, counting each covered millisecond once.
    edges = defaultdict(int)
    for a, b in spans:
        if 0 < b - a <= 600000:
            edges[a] += 1
            edges[b] -= 1
    last = depth = total = 0
    for point in sorted(edges):
        if depth:
            total += point - last
        depth += edges[point]
        last = point
    return total


def compare(thread, as_of, history):
    thread_id = thread["id"]
    rows = list(events(thread_id, thread["lastOrdinal"]))
    starts = [i for i, (_, _, p) in enumerate(rows) if p.get("type") in ("task_started", "turn_started")]
    turns = [thread["turn"]] + (thread["previous"] or [] if history else [])
    assert starts and len(turns) <= len(starts)
    timed = {}
    context = window = 0
    for ts, typ, p in rows:
        if typ == "token_usage_record" and p.get("thread_id") == thread_id:
            timed.setdefault(p["response_id"], (ts // 1000, p["usage"]["output_tokens"]))
            context = p["usage"]["total_tokens"]
        if typ == "compacted":
            context = 0
        if p.get("type") in ("task_started", "turn_started"):
            window = p.get("model_context_window") or window
        if p.get("type") == "token_count" and p.get("info"):
            info = p["info"]
            window = info.get("model_context_window") or window
            context = (info.get("last_token_usage") or {}).get("total_tokens") or context
    ctx = thread["context"]
    if context and window:
        assert (ctx["used"], ctx["capacity"], ctx["remaining"]) == (context, window, max(0, window-context))
        assert math.isclose(ctx["percent"], 100*context/window)
    else:
        assert ctx is None
    rates = []
    for span, key in [(1, "outputPerSecond1s"), (10, "outputPerSecond10s"), (30, "outputPerSecond")]:
        tokens = sum(n for t, n in timed.values() if as_of // 1000 - span < t <= as_of // 1000)
        assert math.isclose(tokens / span, thread[key]), (span, tokens, thread[key])
        rates.append(round(tokens / span, 4))
    print(f"{thread_id[:8]} cutoff={thread['lastOrdinal']} context={context}/{window} throughput(1,10,30)={rates}")
    for i, turn in enumerate(turns):
        offset = starts[-1-i]
        stop = len(rows) if i == 0 else starts[-i]
        start, _, meta = rows[offset]
        assert (meta["turn_id"], start) == (turn["TurnId"], turn["StartedMs"])
        samples, calls, results, spans, accepted = {}, set(), set(), [], []
        end = missing = measured = 0
        for ts, typ, p in rows[offset:stop]:
            kind = p.get("type")
            if typ == "event_msg" and kind == "item_completed":
                if p["item"]["type"] in ("Reasoning", "AgentMessage"):
                    spans.append((p["started_at_ms"], p["completed_at_ms"]))
            if typ == "response_item" and kind in ("function_call", "custom_tool_call"):
                calls.add(p["call_id"])
                created = p["internal_chat_message_metadata_passthrough"]["create_time"]
                spans.append((round(created * 1000), ts))
            if typ == "response_item" and kind in ("function_call_output", "custom_tool_call_output"):
                results.add(p["call_id"])
            if typ == "token_usage_record" and p["turn_id"] == meta["turn_id"]:
                key = p["response_id"]
                if key in samples:
                    continue
                samples[key] = amount = p["usage"]["output_tokens"]
                if amount and duration(spans) > 0:
                    measured += amount
                    accepted.extend(spans)
                elif amount:
                    missing += 1
                spans = []
            if kind in ("task_complete", "turn_complete", "turn_aborted", "turn_failed"):
                end = ts
        ms = duration(accepted)
        expected = (sum(samples.values()), measured, ms, len(samples), len(calls), missing, end)
        actual = tuple(turn[x] for x in ("Output","MeasuredOutput","ModelMs","Responses","Calls","Missing","EndedMs"))
        assert expected == actual, (expected, actual)
        assert turn["Running"] == (not end)
        pending = 0 if end else len(calls-results)
        assert pending == turn["Pending"]
        if ms >= 100 and measured:
            assert math.isclose(measured*1000/ms, turn["Rate"], rel_tol=1e-10)
        else:
            assert turn["Rate"] is None
        if i == 0:
            wall = (end or as_of) - start
            if wall > 100 and thread["turnThroughput"] is not None:
                assert math.isclose(1000*sum(samples.values())/wall, thread["turnThroughput"], rel_tol=1e-10)
            if not end and pending:
                assert thread["status"] in ("工具执行中", "等待确认")
            if end:
                assert not thread["active"]
        status = query("thread_history_1.sqlite",
                       "select status from thread_turns where thread_id=? and turn_id=?",
                       thread_id, turn["TurnId"])
        if status:
            assert (status[0][0] == "inProgress") == (not end), "State changed during verification, retry"
        print(f"  {'current' if not i else 'previous'} output={sum(samples.values())} paired={measured}/{ms}ms "
              f"rate={turn['Rate']} wall={sum(samples.values())*1000/((end or as_of)-start):.4f} "
              f"responses={len(samples)} omitted={missing} pending={pending} db={status}")


def check():
    before = route()
    auto = report("--live")["live"]
    after = route()
    if before == after and before:
        assert auto["desktopThread"] == before == auto["current"]["id"]
    print("desktop:", (auto["desktopThread"] or "fallback")[:8], "stable route:", before == after)
    snap = report("--thread", "current")
    print("as of", snap["asOf"], "files", snap["files"])
    live = snap["live"]
    assert live["current"]["id"] == SID
    at = stamp(snap["asOf"])
    compare(live["current"], at, True)
    if live["current"]["active"] and live["current"]["root"] == SID:
        assert SID in [t["id"] for t in live["active"]]
    for thread in live["active"]:
        if thread["id"] != SID:
            compare(thread, at, False)
    print("OK. Active main threads:", len(live["active"]))


if __name__ == "__main__":
    check()
