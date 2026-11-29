# -*- coding: utf-8 -*-
"""sweep.py — batch driver: run traverse chapter by chapter (or mode by mode), with save-slot entry and B-side verification.

Usage:
  python sweep.py --chapters 2,3,4,5 --mode normal
  python sweep.py --chapters 2,3 --mode bside --slot 0

Behaviour:
  · ensure/goto before every chapter; in B-side mode actually enter the game from the save-slot menu (tap z / move up and down)
  · the per-room traversal is delegated to traverse.Traverser and data still goes to data/ch<N>-<mode>.jsonl (resumable)
  · statistics are printed at the end of each chapter; a total failure of one chapter does not affect the following ones
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

from ntl import Ntl
from traverse import Traverser, log, data_path, DATA

MENU_ROOMS = {"PLACE_MENU", "ROOM_INITIALIZE", "PLACE_SAVE", "room_battletest"}


def room_of(n: Ntl) -> str:
    try:
        return str(n.state().get("room") or "")
    except Exception:
        return "?"


def enter_game(t: Traverser, slot: int = 0, tries: int = 4) -> bool:
    """Enter the game from the save-slot menu (press down slot times to pick the slot, then tap z). Returns whether we got in."""
    n = t.n
    if room_of(n) not in MENU_ROOMS:
        log("already in game: %s" % room_of(n))
        return True
    for _ in range(max(0, slot)):
        n.cmd("input tap down", timeout=5.0)
        time.sleep(0.45)
    for i in range(tries):
        n.cmd("input tap z", timeout=5.0)
        time.sleep(1.4)
        r = room_of(n)
        if r not in MENU_ROOMS:
            log("entered successfully (slot=%d, tap z #%d): %s" % (slot, i + 1, r))
            return True
        log("still on %s after tap z, pressing down for the next slot" % r)
        n.cmd("input tap down", timeout=5.0)
        time.sleep(0.5)
    log("entry failed: taps exhausted, still on %s" % room_of(n))
    return False


def keyflags(n: Ntl, keys=(900, 901, 902, 903, 905, 907, 909, 910, 911, 913, 915, 916, 917, 920)):
    st = n.state()
    fl = st.get("flags") or []
    return {str(k): fl[k] for k in keys if k < len(fl) and fl[k]}


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapters", required=True, help="comma-separated, e.g. 2,3,4,5")
    ap.add_argument("--mode", required=True, choices=["normal", "bside"])
    ap.add_argument("--slot", type=int, default=0)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--retry", action="store_true")
    ap.add_argument("--no-enter", action="store_true", help="skip save-slot entry (warp straight from the menu)")
    ap.add_argument("--rooms", default="", help="comma-separated room names, run only these (for B-side sampling)")
    ap.add_argument("--fresh-snap", action="store_true", help="move the whole snap/ch<N>/ away before running (bare warp)")
    a = ap.parse_args(argv[1:])

    chapters = [int(x) for x in a.chapters.split(",") if x.strip()]
    results = []
    for ch in chapters:
        log("=" * 60)
        log("starting chapter%d / %s" % (ch, a.mode))
        # B-side: warp must not apply the story snapshot (it overwrites the whole flag table and flag[915] is lost instantly)
        t = Traverser(ch, a.mode, retry=a.retry, raw=(a.mode == "bside"), fresh_snap=a.fresh_snap)
        try:
            if not t.boot_if_needed() or not t.goto_chapter():
                log("chapter%d preparation failed, skipping" % ch)
                results.append({"chapter": ch, "error": "boot"})
                continue
            if not a.no_enter:
                if not enter_game(t, a.slot):
                    log("chapter%d could not enter the game, trying to continue anyway (warp may still work)" % ch)
            kf = keyflags(t.n)
            log("key flags after entry: %s" % json.dumps(kf, ensure_ascii=False))
            meta = {"chapter": ch, "mode": a.mode, "slot": a.slot,
                    "time": time.strftime("%Y-%m-%d %H:%M:%S"), "keyflags": kf}
            if a.mode == "bside":
                f915 = (t.n.state().get("flags") or [])[915] if len(t.n.state().get("flags") or []) > 915 else None
                phase = 3 if (f915 or 0) >= 7 else (2 if (f915 or 0) >= 4 else (1 if (f915 or 0) >= 1.5 else 0))
                meta.update({"flag915": f915, "phase_before": phase})
                if phase < 3:
                    # Save is not a real B-side / template missing -> construct the state; this must be flagged in the report
                    log("flag[915]=%s -> phase=%d (not B-side), forcing setflag 915 20 to construct phase3" % (f915, phase))
                    t.n.cmd("setflag 915 20", timeout=5.0)
                    meta["constructed"] = True
                else:
                    log("flag[915]=%s -> phase=%d (real B-side save)" % (f915, phase))
                    meta["constructed"] = False
                meta["keyflags_after"] = keyflags(t.n)
                with open(os.path.join(DATA, "ch%d-bside-meta.json" % ch), "w", encoding="utf-8") as f:
                    json.dump(meta, f, ensure_ascii=False, indent=2)
                # Send flag[915] once more after each room's warp (raw mode no longer applies the snapshot, but some rooms' Create changes the flag)
                t.pre_warp = ["setflag 915 20"] if meta["constructed"] else []
            log("meta：%s" % json.dumps(meta, ensure_ascii=False))
            rooms = [x.strip() for x in a.rooms.split(",") if x.strip()] or None
            if rooms:
                log("running only the given rooms (%d rooms): %s" % (len(rooms), ", ".join(rooms)))
            rc = t.run(only_rooms=rooms, limit=a.limit or None)
            results.append({"chapter": ch, "rc": rc, "stats": dict(t.stats)})
        except Exception as e:
            log("chapter%d exception: %s" % (ch, e))
            results.append({"chapter": ch, "error": str(e)[:200]})
        log("chapter%d / %s finished: %s" % (ch, a.mode, json.dumps(results[-1], ensure_ascii=False)))
    log("=" * 60)
    log("all finished: " + json.dumps(results, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
