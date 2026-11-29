# -*- coding: utf-8 -*-
"""Locate the rooms of the 4 objects named by the lead from the static index/ch4.json."""
import json

TARGETS = ["obj_ch4_PDC14A_noelle", "obj_frozennpc", "obj_lancergotchi",
           "obj_room_town_hospital"]
p = "index/ch4.json"
d = json.load(open(p, encoding="utf-8"))
rooms = d.get("rooms") or []
print("index/ch4 room count =", len(rooms))
for t in TARGETS:
    hits = [(r.get("idx"), r.get("name")) for r in rooms
            if any((o.get("name") or "") == t for o in (r.get("objects") or []))]
    print("%-30s -> %s" % (t, hits if hits else "(none)"))
print("")
# also look for rooms whose names contain hospital / noelle / gotchi
for kw in ("hospital", "noelle", "gotchi", "frozen"):
    hits = [(r.get("idx"), r.get("name")) for r in rooms if kw in (r.get("name") or "").lower()]
    print("%-10s -> %s" % (kw, hits[:12]))
