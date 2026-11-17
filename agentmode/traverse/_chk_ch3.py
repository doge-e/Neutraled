# -*- coding: utf-8 -*-
import json, collections
p = "agentmode/traverse/data/ch3-normal.jsonl"
rows = [json.loads(l) for l in open(p, encoding="utf-8") if l.strip()]
print("total", len(rows))
c = collections.Counter(str(r.get("chapter_flag")) for r in rows)
print("chapter_flag dist:", dict(c))
bad = [r for r in rows if r.get("chapter_flag") not in (3, None)]
print("bad(ch!=3):", len(bad))
for r in bad:
    print("  ", r.get("idx"), r.get("name"), "ch=", r.get("chapter_flag"), "ok=", r.get("ok"))
print("max idx", max(r.get("idx", -1) for r in rows))
