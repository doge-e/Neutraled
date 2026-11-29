import json, os, collections
p = "agentmode/traverse/data/ch3-normal.jsonl"
seen = {}
for line in open(p, encoding="utf-8"):
    line=line.strip()
    if not line: continue
    r=json.loads(line)
    seen[(r.get("idx"), r.get("name"))]=r
fails=[r for r in seen.values() if not r.get("ok")]
print("total",len(seen),"fails",len(fails))
g=collections.Counter()
for r in fails:
    rz=(r.get("reason") or "").split(":")[0]
    c=r.get("crash") or {}
    pp=c.get("parsed") or {}
    key=(rz, pp.get("obj") or "-", (pp.get("var") or "-").split(".")[-1], pp.get("event") or "-")
    g[key]+=1
for k,v in g.most_common():
    print(v, k)
print("--- raw crash samples ---")
for r in fails[:3]:
    c=r.get("crash") or {}
    print(r.get("idx"), r.get("name"), (c.get("err_text") or "")[:160].replace("\n"," / "))