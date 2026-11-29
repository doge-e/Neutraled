# -*- coding: utf-8 -*-
"""_bside_enter.py — find how to enter a real ch2 B-side save.

Flow:
  1. goto the target chapter from the root chapter selector
  2. wait until we are in the save-slot menu (PLACE_MENU / PLACE_SAVE etc.)
  3. try "slot 0 / slot 1 / slot 2 / slot 3" in turn: reset back to the menu -> tap down N times -> tap z -> read state
  4. record, for each slot, the resulting room / flag915 / flag916 / scr_sideb_get_phase()
Output: logs/bside-enter-ch<N>.json

Usage: python _bside_enter.py --chapter 2 [--slots 0,1,2,3]
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

from ntl import Ntl, REPO
from traverse import log

MENUISH = ("PLACE_MENU", "PLACE_SAVE", "PLACE_SAVEMENU", "PLACE_FILE")
ROOTISH = ("PLACE_CHAPTER_SELECT_2x", "PLACE_CHAPTER_SELECT")


def st(n: Ntl) -> dict:
    try:
        return n.state()
    except Exception:
        return {}


def flag(s: dict, i: int):
    fl = s.get("flags") or []
    return fl[i] if i < len(fl) else None


def brief(s: dict) -> dict:
    return {
        "scope": s.get("scope"), "room": s.get("room"), "roomIdx": s.get("roomIdx"),
        "frame": s.get("frame"), "plot": s.get("plot"), "dz": s.get("darkzone"),
        "instances": s.get("instances"),
        "flag915": flag(s, 915), "flag916": flag(s, 916), "flag900": flag(s, 900),
    }


def evalv(n: Ntl, expr: str):
    try:
        n.cmd('eval ' + expr, timeout=8)
        time.sleep(0.5)
        r = n.read_json_newest("eval.json")
        return (r or {}).get("result") if isinstance(r, dict) else None
    except Exception as e:
        return "ERR:%s" % e


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=2)
    ap.add_argument("--slots", default="0,1,2,3")
    ap.add_argument("--no-boot", action="store_true")
    a = ap.parse_args(argv[1:])

    n = Ntl()
    if not a.no_boot:
        if n.game_pid() is None:
            log("starting the game")
            n.start_game()
            time.sleep(5)
        n.ensure()
        time.sleep(1)
    end = time.time() + 90
    while time.time() < end:
        s = st(n)
        if s and (s.get("scope") or "") and s.get("frame"):
            break
        n.heartbeat()
        time.sleep(0.5)

    s = st(n)
    log("initial: " + json.dumps(brief(s), ensure_ascii=False))

    # Switch chapter from the root chapter selector
    if (s.get("scope") or "") == "root":
        log("in the root chapter selector, goto %d" % a.chapter)
        n.cmd("goto %d" % a.chapter, timeout=10)
        end = time.time() + 90
        while time.time() < end:
            time.sleep(1.0)
            s = st(n)
            if (s.get("scope") or "") == "chapter%d" % a.chapter:
                break
            n.heartbeat()
        log("after the chapter switch: " + json.dumps(brief(s), ensure_ascii=False))

    out = {"chapter": a.chapter, "initial": brief(st(n)), "slots": []}
    for slot in [int(x) for x in a.slots.split(",") if x.strip()]:
        s = st(n)
        # If not in the menu, try to get back: goto the chapter again
        if s.get("room") not in MENUISH:
            log("currently not in the menu (%s), goto %d again" % (s.get("room"), a.chapter))
            n.cmd("goto %d" % a.chapter, timeout=10)
            end = time.time() + 60
            while time.time() < end:
                time.sleep(1.0)
                s = st(n)
                if s.get("room") in MENUISH or (s.get("scope") or "") == "chapter%d" % a.chapter:
                    break
        before = brief(st(n))
        log("slot %d: menu state %s" % (slot, json.dumps(before, ensure_ascii=False)))
        for _ in range(slot):
            n.cmd("input tap down", timeout=5)
            time.sleep(0.6)
        n.cmd("input tap z", timeout=5)
        time.sleep(4.0)
        n.ensure()
        time.sleep(0.6)
        after = brief(st(n))
        phase = evalv(n, 'gml.call("scr_sideb_get_phase")')
        act = evalv(n, 'gml.call("scr_sideb_active")')
        rec = {"slot": slot, "before": before, "after": after,
               "phase": phase, "active": act}
        log("slot %d: after entry %s phase=%s active=%s" % (
            slot, json.dumps(after, ensure_ascii=False), phase, act))
        out["slots"].append(rec)

    p = os.path.join(REPO, "agentmode", "traverse", "logs", "bside-enter-ch%d.json" % a.chapter)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    json.dump(out, open(p, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    log("written to " + p)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
