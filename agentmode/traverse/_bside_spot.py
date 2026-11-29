# -*- coding: utf-8 -*-
"""Re-verify, with alternating A/B/A runs, the rooms that showed instance differences in the B'/C' comparison (raw mode, within one game session)."""
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from traverse import Traverser  # noqa

ROOMS = [("room_dw_city_savepoint", 121), ("room_dw_mansion_east_4f_b", 194)]


def main():
    t = Traverser(2, "bside", raw=True)
    if not t.boot_if_needed():
        print("boot failed")
        return
    if not t.goto_chapter():
        print("goto failed")
        return
    print("scope=%s" % t.in_chapter())
    res = []
    for name, idx in ROOMS:
        for flag in (0, 20, 0, 20):
            t.pre_warp = ["setflag 915 %d" % flag, "setflag 916 0"]
            t.n.cmd("warp PLACE_MENU raw")
            time.sleep(0.45)
            rec = t.visit(idx, name, time.time())
            objs = rec.get("objs") or []
            od = dict(objs)
            res.append({"room": name, "idx": idx, "flag915": flag,
                        "ok": rec.get("ok"), "reason": rec.get("reason"),
                        "room_now": rec.get("room"), "roomIdx": rec.get("roomIdx"),
                        "plot": rec.get("plot"), "inst_n": rec.get("inst_n"),
                        "f915": (rec.get("flags") or {}).get("915"),
                        "musicer": od.get("obj_musicer_room"),
                        "soliddark": od.get("obj_soliddark"),
                        "marker": od.get("obj_marker"),
                        "n_obj_kinds": len(od)})
            r = res[-1]
            print("  %-28s 915=%-3s ok=%-5s room=%-28s inst=%-4s plot=%-3s f915=%-4s "
                  "musicer=%s soliddark=%s marker=%s" % (
                      name, flag, r["ok"], r["room_now"], r["inst_n"], r["plot"], r["f915"],
                      r["musicer"], r["soliddark"], r["marker"]))
    json.dump(res, open("agentmode/traverse/data/ch2-bside-spot.json", "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)
    print("-> data/ch2-bside-spot.json")


if __name__ == "__main__":
    main()
