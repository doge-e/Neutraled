# -*- coding: utf-8 -*-
"""Map the room names from bside_rooms to runtime idx values (using the name->idx mapping in ch<N>-normal.jsonl)."""
import json, os, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from bside_rooms import rooms_of

ch = int(sys.argv[1]) if len(sys.argv) > 1 else 2
p = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data", "ch%d-normal.jsonl" % ch)
m = {}
if os.path.exists(p):
    for line in open(p, encoding="utf-8"):
        line = line.strip()
        if not line:
            continue
        try:
            r = json.loads(line)
        except Exception:
            continue
        if r.get("name") and r.get("idx") is not None:
            m[r["name"]] = int(r["idx"])
out, miss = [], []
for nm in rooms_of(ch):
    if nm in m:
        out.append(m[nm])
    else:
        miss.append(nm)
print(",".join(str(i) for i in out))
if miss:
    sys.stderr.write("MISS: " + ",".join(miss) + "\n")
