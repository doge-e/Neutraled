# -*- coding: utf-8 -*-
"""_verify_savepoint.py — verify the effect of the cross-chapter snapshot contamination fix on needs_story_state rooms.

For the rooms of the given chapter that crash after warp on obj_savepoint.room_cc_throneroom / obj_castle_torch.room_cc_1f,
warp into each one in turn and record:
  · eval gml.get_global("chapter")     — if it equals this chapter's number, no other chapter's snapshot was applied
  · eval gml.get_global("ntl_snap_reject") — >0 means cross-chapter snapshots are still being rejected (the snapshot directory was not cleaned up)
  · whether the Code Error dialog appeared, and whether the current room is the target room
Usage:
  python _verify_savepoint.py --chapter 2 [--fresh-snap] [--no-boot]
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import crash_text as CT  # noqa: E402
import winenum as W  # noqa: E402
from traverse import Traverser, log  # noqa: E402

# needs_story_state rooms (from the unified table in report §3.0: obj_savepoint.room_cc_throneroom / obj_castle_torch.room_cc_1f)
ROOMS = {
    1: ["room_flowershop_2f"],
    2: ["room_castle_town", "room_dw_castle_area_2", "room_dw_castle_area_2_transformed",
        "room_dw_cyber_intro_connector", "room_dw_cyber_savepoint", "room_dw_cyber_musical_shop",
        "room_dw_city_entrance", "room_dw_city_savepoint", "room_dw_city_postbaseball_1",
        "room_dw_mansion_lightner_hallway", "room_dw_mansion_traffic_original",
        "room_dw_ralsei_castle_front"],
    3: ["room_town_church", "room_dw_castle_west_cliff", "room_dw_castle_town",
        "room_dw_ralsei_castle_front", "room_dw_backstage"],
    4: ["room_krisroom", "room_krishallway", "room_torroom", "room_torhouse",
        "room_torbathroom", "room_town_krisyard", "room_town_northwest"],
    5: [],
}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, required=True)
    ap.add_argument("--fresh-snap", action="store_true")
    ap.add_argument("--no-boot", action="store_true")
    a = ap.parse_args()
    rooms = ROOMS.get(a.chapter) or []
    out = {"chapter": a.chapter, "fresh_snap": bool(a.fresh_snap), "stages": []}
    t = Traverser(a.chapter, "normal", fresh_snap=a.fresh_snap)
    if not a.no_boot:
        if not t.boot_if_needed() or not t.goto_chapter():
            out["error"] = "boot_or_goto_failed"
            print(json.dumps(out, ensure_ascii=False, indent=1))
            return 1
    t.apply_fresh_snap()
    st = t.n.state()
    out["scope"] = st.get("scope")
    out["chapter_state_before"] = st.get("chapter")
    try:
        out["eval_chapter_idle"] = t.n.cmd('eval gml.get_global("chapter")', timeout=10.0)
    except Exception as e:
        out["eval_chapter_idle"] = "ERR " + str(e)[:100]
    for room in rooms:
        rec = {"room": room}
        try:
            rec["warp_out"] = (t.n.cmd("warp %s" % room, timeout=25.0) or "")[:200]
        except Exception as e:
            rec["warp_err"] = str(e)[:120]
        time.sleep(2.6)
        pid = W.find_pid("DELTARUNE")
        rec["pid"] = pid
        if not pid:
            rec["result"] = "process_dead"
            out["stages"].append(rec)
            break
        dlg = CT.error_dialog(pid)
        rec["dialog"] = bool(dlg)
        s = t.n.state()
        rec["room_now"] = str(s.get("room") or "")
        rec["roomIdx"] = s.get("roomIdx")
        rec["chapter_state"] = s.get("chapter")
        for key, expr in (("eval_chapter", 'eval gml.get_global("chapter")'),
                          ("eval_reject", 'eval gml.get_global("ntl_snap_reject")')):
            try:
                rec[key] = (t.n.cmd(expr, timeout=8.0) or "").strip()
            except Exception as e:
                rec[key] = "ERR " + str(e)[:80]
        if dlg:
            r = CT.error_text(pid, dlg)
            rec["err_text"] = (r.get("text") or "")[:400]
            rec["result"] = "code_error"
            out["stages"].append(rec)
            log("%-46s CODE ERROR" % room)
            break
        rec["result"] = "ok" if rec["room_now"] == room else "room_mismatch"
        out["stages"].append(rec)
        log("%-46s %-14s chapter=%s reject=%s" % (room, rec["result"],
                                                 rec.get("eval_chapter"), rec.get("eval_reject")))
    print(json.dumps(out, ensure_ascii=False, indent=1))
    p = os.path.join(HERE, "logs", "verify-savepoint-ch%d.json" % a.chapter)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
    return 0


if __name__ == "__main__":
    sys.exit(main())
