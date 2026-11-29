# -*- coding: utf-8 -*-
"""_attr_all.py — batch attribution of ch1 crashing rooms: reproduce room by room, capture the exact error text via WM_GETTEXT, write JSON.

Usage: python _attr_all.py [--chapter 1] [--rooms a,b,c]
Output: agentmode/traverse/data/ch1-crash-attr.json
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import time

import crash_text
import winenum as W
from ntl import Ntl
from traverse import CRASH_ROOMS_CH1, DATA, Traverser, log, parse_gml_error

OUT = "agentmode/traverse/data/ch%d-crash-attr.json"


def clean(txt: str) -> str:
    if not txt:
        return ""
    t = txt.replace("\r\n", "\n")
    t = re.sub(r"^#+\n?", "", t)
    t = re.sub(r"\n#+\n?", "\n", t)
    return t.strip()


def attr_room(t: Traverser, room: str) -> dict:
    n = t.n
    rec = {"room": room}
    pid = n.game_pid()
    if not pid:
        if not n.ensure():
            rec["error"] = "agent_off"
            return rec
        pid = n.game_pid()
    before = ""
    try:
        before = str(n.state().get("room") or "")
    except Exception:
        pass
    rec["before_room"] = before
    try:
        n.cmd("warp %s" % room, timeout=20.0)
    except Exception as e:
        rec["warp_err"] = str(e)[:120]
    time.sleep(2.5)
    pid = W.find_pid("DELTARUNE")
    rec["pid"] = pid
    rec["alive"] = bool(pid)
    if not pid:
        rec["outcome"] = "process_died"
        return rec
    dlg = crash_text.error_dialog(pid)
    if not dlg:
        # no crash: look at the current room
        try:
            rec["outcome"] = "no_crash"
            rec["now_room"] = str(n.state().get("room") or "")
        except Exception:
            rec["outcome"] = "unknown"
        return rec
    r = crash_text.error_text(pid, dlg)
    rec["outcome"] = "code_error"
    rec["source"] = r["source"]
    rec["err_text"] = clean(r["text"])
    rec["parsed"] = parse_gml_error(rec["err_text"])
    return rec


def rooms_from_data(ch, only_missing_text=True):
    """Take crashing rooms from data/ch<N>-normal.jsonl (by default only those without the raw error text yet)."""
    p = os.path.join(DATA, "ch%d-normal.jsonl" % ch)
    rows = []
    if os.path.exists(p):
        with open(p, encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if line:
                    try:
                        rows.append(json.loads(line))
                    except Exception:
                        pass
    latest = {}
    for r in rows:
        latest[r.get("idx")] = r
    out = []
    for r in latest.values():
        if r.get("ok"):
            continue
        if not str(r.get("reason") or "").startswith("crash"):
            continue
        txt = ((r.get("crash") or {}).get("err_text") or "").strip()
        if only_missing_text and txt:
            continue
        out.append(r.get("name"))
    return out


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=1)
    ap.add_argument("--chapters", default="", help="comma-separated, batch supplemental collection")
    ap.add_argument("--rooms", default="")
    ap.add_argument("--from-data", action="store_true", help="take crashing rooms from the jsonl")
    ap.add_argument("--all-text", action="store_true", help="re-collect rooms that already have err_text too")
    a = ap.parse_args(argv[1:])
    chs = [int(x) for x in a.chapters.split(",") if x.strip()] or [a.chapter]
    grand = 0
    for ch in chs:
        if a.rooms:
            rooms = [x.strip() for x in a.rooms.split(",") if x.strip()]
        elif a.from_data:
            rooms = rooms_from_data(ch, only_missing_text=not a.all_text)
        else:
            rooms = list(CRASH_ROOMS_CH1)
        out = OUT % ch
        os.makedirs(os.path.dirname(out), exist_ok=True)
        results = []
        if os.path.exists(out):
            try:
                results = json.load(open(out, encoding="utf-8"))
            except Exception:
                results = []
        done = {r.get("room") for r in results if r.get("outcome") in ("code_error", "no_crash", "process_died")}
        rooms = [r for r in rooms if r not in done]
        if not rooms:
            log("ch%d: no rooms to attribute" % ch)
            continue
        log("ch%d: %d rooms to attribute -> %s" % (ch, len(rooms), ",".join(rooms[:8])))
        for room in rooms:
            log("=" * 50)
            log("attributing ch%d / %s" % (ch, room))
            t = Traverser(ch, "normal")
            try:
                if not t.boot_if_needed() or not t.goto_chapter():
                    log("  preparation failed, skipping")
                    continue
                rec = attr_room(t, room)
            except Exception as e:
                rec = {"room": room, "outcome": "exception", "error": str(e)[:200]}
            log("  -> %s" % json.dumps(rec, ensure_ascii=False)[:700])
            results = [r for r in results if r.get("room") != room] + [rec]
            json.dump(results, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
            try:
                t.n.kill_game()
            except Exception:
                pass
            time.sleep(2.0)
        log("ch%d attribution done: %d records -> %s" % (ch, len(results), out))
        grand += len(results)
    log("=" * 50)
    log("all done, %d records in total" % grand)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
