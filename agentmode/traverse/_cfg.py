# -*- coding: utf-8 -*-
"""Flip the auto-chapter / auto-skip switches in the two config.json files.
Usage: python _cfg.py --chapter 2 --auto-skip 0
"""
import argparse, json, os
ap = argparse.ArgumentParser()
ap.add_argument("--chapter", type=int, default=None)
ap.add_argument("--auto-skip", type=int, default=None)
a = ap.parse_args()
for cp in ("config.json", r"C:\Users\doge_e\AppData\Local\DELTARUNE\Neutraled\config.json"):
    if not os.path.exists(cp):
        print("missing", cp); continue
    cfg = json.load(open(cp, encoding="utf-8"))
    olds = dict(cfg)
    if a.chapter is not None:
        cfg["auto_chapter"] = a.chapter
    if a.auto_skip is not None:
        cfg["auto_skip"] = bool(a.auto_skip)
    json.dump(cfg, open(cp, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    print("%s: auto_chapter %s -> %s, auto_skip %s -> %s" % (
        cp, olds.get("auto_chapter"), cfg.get("auto_chapter"),
        olds.get("auto_skip"), cfg.get("auto_skip")))
