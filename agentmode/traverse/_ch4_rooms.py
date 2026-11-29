# -*- coding: utf-8 -*-
"""Locate, in the live ch4 collected data, the rooms holding the 4 sideb-related objects named by the lead, and pick town/shop rooms."""
import json
import os

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
TARGETS = ["obj_ch4_PDC14A_noelle", "obj_frozennpc", "obj_lancergotchi",
           "obj_room_town_hospital"]
recs = {}
for line in open(os.path.join(DATA, "ch4-normal.jsonl"), encoding="utf-8"):
    line = line.strip()
    if not line:
        continue
    r = json.loads(line)
    if r.get("ok"):
        recs[int(r["idx"])] = r

print("== rooms containing the target objects ==")
for t in TARGETS:
    hits = [(i, r.get("name")) for i, r in sorted(recs.items())
            if t in {o for o, c in (r.get("objs") or [])}]
    print("%-28s -> %s" % (t, hits if hits else "(none)"))

print("")
print("== town / shop rooms (ok) ==")
for i, r in sorted(recs.items()):
    n = r.get("name") or ""
    if n.startswith("room_town") or n.startswith("room_shop"):
        print("  #%-4s %-34s plot=%-4s objs=%d" % (i, n, r.get("plot"), len(r.get("objs") or [])))
