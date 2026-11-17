# -*- coding: utf-8 -*-
"""从静态 index/ch4.json 定位 lead 点名的 4 个对象所在房间。"""
import json

TARGETS = ["obj_ch4_PDC14A_noelle", "obj_frozennpc", "obj_lancergotchi",
           "obj_room_town_hospital"]
p = "index/ch4.json"
d = json.load(open(p, encoding="utf-8"))
rooms = d.get("rooms") or []
print("index/ch4 房间数 =", len(rooms))
for t in TARGETS:
    hits = [(r.get("idx"), r.get("name")) for r in rooms
            if any((o.get("name") or "") == t for o in (r.get("objects") or []))]
    print("%-30s -> %s" % (t, hits if hits else "（无）"))
print("")
# 也查名字里带 hospital / noelle / gotchi 的房间
for kw in ("hospital", "noelle", "gotchi", "frozen"):
    hits = [(r.get("idx"), r.get("name")) for r in rooms if kw in (r.get("name") or "").lower()]
    print("%-10s -> %s" % (kw, hits[:12]))
