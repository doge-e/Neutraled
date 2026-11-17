# -*- coding: utf-8 -*-
import os, json
d = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled\agent\snap"
for n in (25, 45, 62, 135):
    p = os.path.join(d, "room_%d.json" % n)
    if not os.path.exists(p):
        print(n, "missing"); continue
    j = json.load(open(p, encoding="utf-8-sig"))
    print("=== room_%d keys=%s size=%d" % (n, list(j.keys()), os.path.getsize(p)))
    fl = j.get("flag") or j.get("flags") or []
    nz = {i: v for i, v in enumerate(fl) if v} if isinstance(fl, list) else {}
    print("   plot=%s dz=%s room=%s flagcount=%d nonzero=%s" % (
        j.get("plot"), j.get("darkzone"), j.get("room"), len(fl) if isinstance(fl, list) else -1,
        json.dumps(dict(list(nz.items())[:14]), ensure_ascii=False)))
    for k in j.keys():
        if k in ("flag", "flags", "plot", "darkzone", "room", "roomIdx"):
            continue
        v = j[k]
        s = json.dumps(v, ensure_ascii=False)
        print("   %s = %s" % (k, s[:220]))
