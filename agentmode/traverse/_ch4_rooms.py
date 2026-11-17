# -*- coding: utf-8 -*-
"""在 ch4 真机采集数据里定位 lead 点名的 4 个 sideb 相关对象所在房间，并挑城镇/商店房间。"""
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

print("== 含 target 对象的房间 ==")
for t in TARGETS:
    hits = [(i, r.get("name")) for i, r in sorted(recs.items())
            if t in {o for o, c in (r.get("objs") or [])}]
    print("%-28s -> %s" % (t, hits if hits else "（无）"))

print("")
print("== 城镇 / 商店房间（ok）==")
for i, r in sorted(recs.items()):
    n = r.get("name") or ""
    if n.startswith("room_town") or n.startswith("room_shop"):
        print("  #%-4s %-34s plot=%-4s objs=%d" % (i, n, r.get("plot"), len(r.get("objs") or [])))
