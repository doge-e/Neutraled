# -*- coding: utf-8 -*-
import json, os, sys
ch = int(sys.argv[1])
for cp in ("config.json", r"C:\Users\doge_e\AppData\Local\DELTARUNE\Neutraled\config.json"):
    if not os.path.exists(cp):
        print("missing", cp); continue
    cfg = json.load(open(cp, encoding="utf-8"))
    old = cfg.get("auto_chapter")
    cfg["auto_chapter"] = ch
    json.dump(cfg, open(cp, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    print("%s auto_chapter %s -> %d" % (cp, old, ch))
