import json, os, re, collections
RE_VAR = re.compile(r"Variable (?:<[^>]+>|[A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\(")
RE_INST = re.compile(r"Unable to find any instance for object index '?(-?\d+)'? name '([A-Za-z0-9_]+)'")
RE_IDX = re.compile(r"Unable to find instance for object index (-?\d+)")
rows = []
names = collections.Counter()
for ch in (1,2,3,4,5):
    p = "agentmode/traverse/data/ch%d-normal.jsonl" % ch
    if not os.path.exists(p): continue
    seen = {}
    for line in open(p, encoding="utf-8"):
        line=line.strip()
        if not line: continue
        r=json.loads(line)
        seen[(r.get("idx"), r.get("name"))]=r
    for r in seen.values():
        c = r.get("crash") or {}
        t = c.get("err_text") or ""
        if not t: continue
        pp = c.get("parsed") or {}
        for m in RE_VAR.finditer(t):
            names[(ch, "var", m.group(1), pp.get("obj"), r.get("name"))] += 1
        for m in RE_INST.finditer(t):
            names[(ch, "inst0", m.group(2), pp.get("obj"), r.get("name"))] += 1
        for m in RE_IDX.finditer(t):
            names[(ch, "idx", m.group(1), pp.get("obj"), r.get("name"))] += 1
agg = collections.Counter()
for (ch, kind, nm, obj, room), n in names.items():
    agg[(kind, nm)] += 1
print("name-kind aggregation (cross-chapter):")
for (kind, nm), n in agg.most_common():
    chs = sorted({k[0] for k in names if k[1]==kind and k[2]==nm})
    print("  %-6s %-34s rooms=%d chapters=%s" % (kind, nm, n, chs))
print()
print("suspected \"resource name used as a variable\" cases (var names starting with room_/scr_/obj_/spr_):")
for (kind, nm), n in agg.most_common():
    if kind=="var" and re.match(r"^(room_|scr_|obj_|spr_|snd_|bgm_)", nm):
        print("   ", nm, n)