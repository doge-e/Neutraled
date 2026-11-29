# -*- coding: utf-8 -*-
import json, os
IDX = os.path.join(os.path.dirname(os.path.abspath(__file__)))
REPO = os.path.dirname(os.path.dirname(IDX))
for ch in (1,2,3,4,5):
    p = os.path.join(REPO, "index", "ch%d.json" % ch)
    if not os.path.exists(p): 
        print("ch%d: no index" % ch); continue
    d = json.load(open(p, "r", encoding="utf-8-sig"))
    rooms = d.get("rooms") or []
    hits = []
    for r in rooms:
        objs = [o.get("name") for o in (r.get("objects") or [])]
        sb = [o for o in objs if o and "sideb" in o.lower()]
        if sb:
            hits.append((r.get("idx"), r.get("name"), sb))
    print("ch%d rooms=%d  rooms containing sideb objects=%d" % (ch, len(rooms), len(hits)))
    for idx, name, sb in hits[:12]:
        print("   #%-4s %-32s %s" % (idx, name, ", ".join(sb[:6])))
    if len(hits) > 12:
        print("   ... remaining %d rooms" % (len(hits)-12))
