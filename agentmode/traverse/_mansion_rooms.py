# -*- coding: utf-8 -*-
"""List the mansion rooms in ch2 (the hit surface of weirdroute_manipulator's phase==3 custom branch)."""
import json
import os

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
recs = {}
for line in open(os.path.join(DATA, "ch2-normal.jsonl"), encoding="utf-8"):
    line = line.strip()
    if not line:
        continue
    r = json.loads(line)
    if r.get("ok"):
        recs[int(r["idx"])] = r
out = []
for i, r in sorted(recs.items()):
    n = r.get("name") or ""
    if "mansion" in n or "dining" in n or "acid" in n or "teacup" in n:
        out.append((i, n))
print("mansion-ish rooms: %d" % len(out))
print(",".join(str(i) for i, n in out))
print("")
for i, n in out:
    print("  #%-4s %s" % (i, n))
