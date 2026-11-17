# -*- coding: utf-8 -*-
import json, sys, collections
p = "agentmode/traverse/data/ch2-normal.jsonl"
best = {}
for ln in open(p, encoding="utf-8"):
    ln = ln.strip()
    if not ln: continue
    try: r = json.loads(ln)
    except Exception: continue
    k = (r.get("idx"), r.get("name"))
    if k not in best or (r.get("ok") and not best[k].get("ok")):
        best[k] = r
fails = [r for r in best.values() if not r.get("ok")]
print("unique rooms:", len(best), "fails:", len(fails))
for r in sorted(fails, key=lambda x: x.get("idx", 0)):
    c = r.get("crash") or {}
    pr = c.get("parsed") or {}
    print("%3s %-42s %-22s %s" % (r.get("idx"), r.get("name"), str(r.get("reason"))[:22],
        json.dumps({k: pr.get(k) for k in ("var","obj","event","script")}, ensure_ascii=False)[:180]))
