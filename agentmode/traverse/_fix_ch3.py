# -*- coding: utf-8 -*-
"""Delete the records in ch3 polluted by a cross-chapter snapshot (any idx whose chapter_flag is neither 3 nor None; the whole group is deleted)."""
import json, os, shutil, time
p = "agentmode/traverse/data/ch3-normal.jsonl"
bak = p + ".pre-chfix-" + time.strftime("%Y%m%d-%H%M%S")
shutil.copy2(p, bak)
rows = [json.loads(l) for l in open(p, encoding="utf-8") if l.strip()]
bad_idx = set()
for r in rows:
    cf = r.get("chapter_flag")
    if cf not in (3, None):
        bad_idx.add(r.get("idx"))
keep = [r for r in rows if r.get("idx") not in bad_idx]
with open(p, "w", encoding="utf-8") as f:
    for r in keep:
        f.write(json.dumps(r, ensure_ascii=False) + "\n")
print("original=%d kept=%d removed=%d bad_idx=%d" % (len(rows), len(keep), len(rows) - len(keep), len(bad_idx)))
print("backup:", bak)
# also set auto_chapter to 3 in the two config files
for cp in ("config.json", r"C:\Users\doge_e\AppData\Local\DELTARUNE\Neutraled\config.json"):
    if not os.path.exists(cp):
        print("missing", cp)
        continue
    try:
        cfg = json.load(open(cp, encoding="utf-8"))
    except Exception as e:
        print("parse fail", cp, e)
        continue
    old = cfg.get("auto_chapter")
    cfg["auto_chapter"] = 3
    json.dump(cfg, open(cp, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    print("config %s auto_chapter %s -> 3" % (cp, old))
