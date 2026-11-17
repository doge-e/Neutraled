# -*- coding: utf-8 -*-
import json
p = "agentmode/traverse/data/ch2-bside.jsonl"
last = {}
for line in open(p, encoding="utf-8"):
    line = line.strip()
    if not line:
        continue
    r = json.loads(line)
    last[r["idx"]] = r
ok = [r for r in last.values() if r.get("ok")]
print("keys:", sorted(ok[0].keys()))
r = ok[0]
print("flags type:", type(r.get("flags")).__name__, "len:", len(r.get("flags") or {}))
fl = r.get("flags") or {}
print("flags 915:", fl.get("915"), " 916:", fl.get("916"), " 900:", fl.get("900"))
print("flagLen:", r.get("flagLen"))
for rr in ok[:17]:
    f = rr.get("flags") or {}
    print("  #%-4s %-30s plot=%-3s dz=%s f915=%-4s f916=%-3s objs=%d" % (
        rr["idx"], rr["name"], rr.get("plot"), rr.get("dz"), f.get("915"), f.get("916"), len(rr.get("objs") or {})))
