# -*- coding: utf-8 -*-
"""_precond_probe.py — automatic derivation of the entry preconditions of crashing rooms.

Idea (where lead's 23:18 hint landed): a failed warp = some branch of the room's Create_0 was not taken,
so Step_0 reads a variable that was never assigned. Those branches usually depend on **global variables** (e.g. global.entrance).
For each room, try several (global variable, value) combinations to find the minimal precondition under which it "does not crash after warp".

Usage: python _precond_probe.py [--chapter 1] [--rooms a,b] [--force]
Output: agentmode/traverse/data/ch<N>-precond.json
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

import crash_text
import winenum as W
from traverse import CRASH_ROOMS_CH1, Traverser, log, parse_gml_error

OUT = "agentmode/traverse/data/ch%d-precond.json"

# Candidate preconditions: baseline (None) first, then one global at a time.
# Ordered by empirical likelihood (entrance is already verified to work on flowershop_2f).
TRIALS = [
    ("__baseline__", None, None),
    ("entrance=1", "entrance", 1),
    ("entrance=0", "entrance", 0),
    ("entrance=2", "entrance", 2),
    ("entrance=3", "entrance", 3),
    ("darkzone=1", "darkzone", 1),
    ("darkzone=0", "darkzone", 0),
    ("darkzone=2", "darkzone", 2),
    ("darkzone=3", "darkzone", 3),
    ("plot=1", "plot", 1),
    ("plot=2", "plot", 2),
    ("plot=0", "plot", 0),
    ("plot=3", "plot", 3),
    ("chapter_flag=1", "chapter_flag", 1),
    ("chapter_flag=0", "chapter_flag", 0),
]

def rooms_from_data(chapter: int) -> list:
    """Take failed rooms from the traversal data (reason starting with crash/frame_stalled)."""
    p = "agentmode/traverse/data/ch%d-normal.jsonl" % chapter
    if not os.path.exists(p):
        return []
    out = []
    with open(p, encoding="utf-8") as f:
        for ln in f:
            ln = ln.strip()
            if not ln:
                continue
            try:
                r = json.loads(ln)
            except Exception:
                continue
            if r.get("ok"):
                continue
            if str(r.get("reason") or "").startswith(("crash", "frame_stalled")):
                nm = r.get("name")
                if nm and nm not in out:
                    out.append(nm)
    return out


def warp_and_check(t: Traverser, room: str, gvar, gval) -> dict:
    n = t.n
    rec = {"gvar": gvar, "gval": gval}
    if gvar:
        try:
            n.cmd('exec gml.set_global("%s", %d)' % (gvar, gval), timeout=8.0)
        except Exception as e:
            rec["set_err"] = str(e)[:80]
    cur = ""
    try:
        cur = str(n.state().get("room") or "")
    except Exception:
        pass
    rec["before"] = cur
    try:
        n.cmd("warp %s" % room, timeout=20.0)
    except Exception as e:
        rec["warp_err"] = str(e)[:100]
    time.sleep(2.2)
    pid = W.find_pid("DELTARUNE")
    rec["alive"] = bool(pid)
    if not pid:
        rec["outcome"] = "process_died"
        return rec
    dlg = crash_text.error_dialog(pid)
    if dlg:
        r = crash_text.error_text(pid, dlg)
        rec["outcome"] = "code_error"
        rec["parsed"] = parse_gml_error(r["text"])
        rec["err_text"] = (r["text"] or "").replace("\r\n", "\n")[:1500]
        return rec
    try:
        rec["now"] = str(n.state().get("room") or "")
        rec["roomIdx"] = int(n.state().get("roomIdx") or -1)
    except Exception:
        pass
    rec["outcome"] = "ok"
    return rec


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=1)
    ap.add_argument("--rooms", default="")
    ap.add_argument("--force", action="store_true", help="re-test rooms that were already tested")
    ap.add_argument("--from-data", action="store_true", help="take failed rooms from data/ch<N>-normal.jsonl")
    a = ap.parse_args(argv[1:])
    rooms = [x.strip() for x in a.rooms.split(",") if x.strip()]
    if not rooms:
        rooms = rooms_from_data(a.chapter) if a.from_data else list(CRASH_ROOMS_CH1)
    if not rooms:
        log("no rooms to probe (ch%d)" % a.chapter)
        return 1
    out = OUT % a.chapter
    os.makedirs(os.path.dirname(out), exist_ok=True)
    results = []
    if os.path.exists(out):
        try:
            results = json.load(open(out, encoding="utf-8"))
        except Exception:
            results = []
    got = {}
    for r in results:
        got.setdefault(r.get("room"), set()).add(r.get("gvar") or "__baseline__")

    for room in rooms:
        log("=" * 56)
        log("room %s" % room)
        room_recs = [r for r in results if r.get("room") == room]
        # skip if an ok conclusion already exists
        if not a.force and any(r.get("outcome") == "ok" for r in room_recs):
            log("  a working precondition already exists, skipping")
            continue
        for label, gvar, gval in TRIALS:
            if not a.force and (gvar or "__baseline__") in got.get(room, set()):
                log("  skipping already tested %s" % label)
                continue
            log("  trying %s" % label)
            t = Traverser(a.chapter, "normal")
            try:
                if not t.boot_if_needed() or not t.goto_chapter():
                    log("    preparation failed")
                    break
                rec = warp_and_check(t, room, gvar, gval)
            except Exception as e:
                rec = {"outcome": "exception", "error": str(e)[:200]}
            rec["room"] = room
            rec["label"] = label
            log("    -> %s %s" % (rec.get("outcome"), json.dumps(rec.get("parsed") or {}, ensure_ascii=False)[:200]))
            results = [r for r in results if not (r.get("room") == room and (r.get("gvar") or "__baseline__") == (gvar or "__baseline__"))] + [rec]
            json.dump(results, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
            if rec.get("outcome") == "ok":
                log("    ✓ precondition found: %s" % label)
                try:
                    t.n.kill_game()
                except Exception:
                    pass
                break
            try:
                t.n.kill_game()
            except Exception:
                pass
            time.sleep(1.5)
    log("=" * 56)
    log("precondition probe complete -> %s" % out)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
