# -*- coding: utf-8 -*-
import io, json, re, sys
TEST_RE = re.compile(r"(?i)(test|debug|failsafe|dummy)")
p = sys.argv[1] if len(sys.argv) > 1 else "agentmode/traverse/data/ch4-normal.jsonl"
rows = [json.loads(l) for l in io.open(p, encoding="utf-8") if l.strip()]
seen = {}
for r in rows: seen[r["idx"]] = r
print("rows %d / distinct rooms %d" % (len(rows), len(seen)))
hit_test, hit_real = [], []
for r in seen.values():
    c = r.get("crash") or {}
    pz = c.get("parsed") or {}
    v = (pz.get("var") or "") + " " + (pz.get("obj") or "")
    if "tower_shake_xoffset" in v:
        (hit_test if TEST_RE.search(r["name"]) else hit_real).append((r["idx"], r["name"]))
print("tower_shake hits: %d test/debug rooms, %d official rooms" % (len(hit_test), len(hit_real)))
print("  test :", ", ".join("%d:%s" % x for x in sorted(hit_test)))
print("  official :", ", ".join("%d:%s" % x for x in sorted(hit_real)))
from collections import Counter
cc = Counter()
for r in seen.values():
    if r.get("ok"): cc["ok"] += 1
    else:
        c = r.get("crash") or {}; pz = c.get("parsed") or {}
        cc["crash:" + (pz.get("var") or pz.get("obj") or (r.get("reason") or "?")[:20])] += 1
for k, v in cc.most_common(12): print("  %-46s %d" % (k, v))