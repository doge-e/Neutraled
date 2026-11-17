import json, collections
p = "agentmode/traverse/data/ch3-normal.jsonl"
seen = {}
for line in open(p, encoding="utf-8"):
    line=line.strip()
    if not line: continue
    r=json.loads(line)
    seen[(r.get("idx"), r.get("name"))]=r
want = {"obj_ch3_gameshow", "obj_ch3_PTB04_shelter", "obj_mainchara", "obj_dw_teevie_bg", "obj_legend_neo", "obj_ch3_GSB02"}
shown = collections.Counter()
for r in seen.values():
    c = r.get("crash") or {}
    pp = c.get("parsed") or {}
    o = pp.get("obj")
    if o in want and shown[o] < 2:
        shown[o]+=1
        print("="*8, r.get("idx"), r.get("name"), "|", o, pp.get("event"), pp.get("script"))
        print((c.get("err_text") or "").strip()[:420])
        print()