import json,io,sys
p="agentmode/traverse/data/ch4-normal.jsonl"
rows=[json.loads(l) for l in io.open(p,encoding="utf-8") if l.strip()]
seen={}
for r in rows: seen[r["idx"]]=r
print("records",len(rows),"distinct rooms",len(seen))
from collections import Counter
c=Counter()
for r in seen.values():
    k="ok" if r.get("ok") else (r.get("reason") or "?").split(":")[0]
    c[k]+=1
print(dict(c))
for r in sorted(seen.values(),key=lambda x:x["idx"])[:20]:
    cr=(r.get("crash") or {}).get("parsed") or {}
    print(r["idx"], r["name"][:34], "ok" if r.get("ok") else (r.get("reason") or "")[:22], cr.get("var","")[:40], cr.get("script","")[:34])