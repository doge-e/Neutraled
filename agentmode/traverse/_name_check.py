# -*- coding: utf-8 -*-
"""_name_check.py — check whether names read as variables in crashes exist as rooms/objects in this chapter's index.

Usage: python _name_check.py [--chapters 4]
Output: logs/name-check.md
"""
from __future__ import annotations

import argparse
import json
import os
import sys
from collections import OrderedDict

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))  # Neutraled/
DATA = os.path.join(HERE, "data")
LOGS = os.path.join(HERE, "logs")


def idx_names(ch):
    p = os.path.join(REPO, "index", "ch%d.json" % ch)
    if not os.path.exists(p):
        return set(), set()
    with open(p, "r", encoding="utf-8") as f:
        d = json.load(f)
    rooms, objs = set(), set()
    for r in d.get("rooms", []):
        rooms.add(r.get("name"))
        for o in r.get("objects", []):
            objs.add(o.get("name"))
    return rooms, objs


def load(p):
    recs = {}
    if not os.path.exists(p):
        return recs
    with open(p, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            recs[int(r.get("idx", -1))] = r
    return recs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapters", default="1,2,3,4,5")
    a = ap.parse_args()
    out = ["# Existence, in this chapter's index, of names read as variables in crashes", ""]
    out.append("Criterion: take the part after the dot in crash.parsed.var of each record in data/ch<N>-normal.jsonl"
               " (e.g. obj_doorAny.room_dw_church_intro4 yields room_dw_church_intro4),"
               " then look it up in the room-name set / object-name set of index/ch<N>.json.")
    out.append("")
    out.append("| Ch | Name | Occurrences | Room in this chapter's index | Object in this chapter's index | Crash object | Representative room |")
    out.append("|---|---|---:|---|---|---|---|")
    summary = []
    for ch in [int(x) for x in a.chapters.split(",") if x.strip()]:
        rooms, objs = idx_names(ch)
        recs = load(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        agg = OrderedDict()
        for r in recs.values():
            if r.get("ok"):
                continue
            p = ((r.get("crash") or {}).get("parsed") or {})
            var = p.get("var")
            if not var:
                continue
            nm = str(var).split(".")[-1]
            key = (nm, p.get("obj"))
            e = agg.setdefault(key, {"n": 0, "room": None})
            e["n"] += 1
            if e["room"] is None:
                e["room"] = r.get("name")
        for (nm, obj), e in agg.items():
            out.append("| %d | %s | %d | %s | %s | %s | %s |" % (
                ch, nm, e["n"], "yes" if nm in rooms else "—",
                "yes" if nm in objs else "—", obj or "—", e["room"]))
        n_room = sum(1 for (nm, _o) in agg if nm in rooms)
        summary.append((ch, len(agg), n_room))
    out.insert(2, "Summary: " + "; ".join("ch%d %d names, of which %d are room names in this chapter's index" % s for s in summary))
    txt = "\n".join(out)
    print(txt)
    os.makedirs(LOGS, exist_ok=True)
    with open(os.path.join(LOGS, "name-check.md"), "w", encoding="utf-8") as f:
        f.write(txt + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())