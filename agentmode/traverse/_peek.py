# -*- coding: utf-8 -*-
import json, sys
p = "agentmode/traverse/data/ch2-normal.jsonl"
want = {"room_castle_town","room_dw_cyber_savepoint","room_dw_ralsei_castle_front","room_dw_city_mice2_og"}
best = {}
for ln in open(p, encoding="utf-8"):
    ln=ln.strip()
    if not ln: continue
    r=json.loads(ln)
    if r.get("name") in want:
        best[(r.get("idx"), r.get("name"))] = r
for k,r in sorted(best.items()):
    print("==", k, r.get("ok"), r.get("reason"))
    for f in ("warp_out","dz","plot","chapter_flag","inst_n","snap","msg","player","flags","crash"):
        v = r.get(f)
        if f=="flags" and isinstance(v,dict):
            v = {kk:vv for kk,vv in list(v.items())[:12]}
        if f=="crash" and v:
            v = {kk:vv for kk,vv in v.items() if kk in ("alive","parsed")}
        s = json.dumps(v, ensure_ascii=False)
        print("   %-12s %s" % (f, s[:260]))
