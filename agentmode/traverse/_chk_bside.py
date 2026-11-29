# -*- coding: utf-8 -*-
import json, os, sys
p = "agentmode/traverse/data/ch2-bside.jsonl"
rows = []
for line in open(p, encoding="utf-8"):
    line = line.strip()
    if line:
        rows.append(json.loads(line))
last = {}
for r in rows:
    last[r["idx"]] = r
print("rows=%d unique=%d" % (len(rows), len(last)))
ok = [r for r in last.values() if r.get("ok")]
print("ok=%d fail=%d" % (len(ok), len(last) - len(ok)))
fl = [r.get("flags") or [] for r in ok]
f915 = [ (len(f) > 915 and f[915]) or 0 for f in fl]
print("flag915 distribution:", {v: f915.count(v) for v in set(f915)})
f916 = [ (len(f) > 916 and f[916]) or 0 for f in fl]
print("flag916 distribution:", {v: f916.count(v) for v in set(f916)})
print("chapter distribution:", {r.get("chapter_flag"): sum(1 for x in ok if x.get("chapter_flag") == r.get("chapter_flag")) for r in ok})
for r in list(ok)[:3]:
    f = r.get("flags") or []
    print("  #%s %s plot=%s dz=%s f915=%s objs=%d msg=%s" % (
        r["idx"], r["name"], r.get("plot"), r.get("dz"),
        (f[915] if len(f) > 915 else None), len(r.get("objs") or {}), (r.get("msg") or [])[:1]))
