# -*- coding: utf-8 -*-
"""Dump the raw instances.json of room_dw_mansion_east_4f_b under phase 0 / phase 3 and diff them (for the lead to trace back obj_soliddark)."""
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from traverse import Traverser  # noqa

ROOM = "room_dw_mansion_east_4f_b"
IDX = 194
OUT = "agentmode/traverse/data"


def main():
    t = Traverser(2, "bside", raw=True)
    if not t.boot_if_needed() or not t.goto_chapter():
        print("start / chapter entry failed")
        return
    dump = {}
    for flag in (0, 20):
        t.pre_warp = ["setflag 915 %d" % flag, "setflag 916 0"]
        t.n.cmd("warp PLACE_MENU raw")
        time.sleep(0.5)
        t0 = time.time()
        # pre_warp only takes effect inside visit(); a manual warp must send it itself
        t.n.cmd("setflag 915 %d" % flag)
        t.n.cmd("setflag 916 0")
        time.sleep(0.15)
        t.n.cmd("warp %s raw" % ROOM)
        time.sleep(1.2)
        t.n.cmd("instances")
        time.sleep(0.5)
        d = t.n.read_json_newest("instances.json", min_mtime=t0)
        dump[flag] = d or {}
        items = (d or {}).get("items") or []
        print("phase915=%d: n=%d room=%s" % (flag, len(items), (d or {}).get("room")))
        json.dump(d, open(os.path.join(OUT, "4fb-inst-915-%d.json" % flag), "w", encoding="utf-8"),
                  ensure_ascii=False, indent=1)
    a = {(x.get("obj"), x.get("x"), x.get("y"), x.get("idx")) for x in (dump[0].get("items") or [])}
    b = {(x.get("obj"), x.get("x"), x.get("y"), x.get("idx")) for x in (dump[20].get("items") or [])}
    print("")
    print("== only present in phase0 (915=0) ==")
    for x in sorted(a - b, key=lambda z: str(z)):
        print("  ", x)
    print("== only present in phase3 (915=20) ==")
    for x in sorted(b - a, key=lambda z: str(z)):
        print("  ", x)
    # compare counts by object name
    def cnt(items):
        c = {}
        for x in items:
            c[x.get("obj")] = c.get(x.get("obj"), 0) + 1
        return c
    ca, cb = cnt(dump[0].get("items") or []), cnt(dump[20].get("items") or [])
    print("")
    print("== object count differences ==")
    for k in sorted(set(ca) | set(cb)):
        if ca.get(k) != cb.get(k):
            print("  %-30s phase0=%s phase3=%s" % (k, ca.get(k), cb.get(k)))


if __name__ == "__main__":
    main()
