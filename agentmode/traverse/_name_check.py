# -*- coding: utf-8 -*-
"""_name_check.py —— 检查崩溃里被当变量读的名字，在本章 index 里是否存在房间/对象。

用法：python _name_check.py [--chapters 4]
产物：logs/name-check.md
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
    out = ["# 崩溃里「被当变量读的名字」在本章 index 里的存在性", ""]
    out.append("判据：从 data/ch<N>-normal.jsonl 每条的 crash.parsed.var 取 . 后部分"
               "（如 obj_doorAny.room_dw_church_intro4 得到 room_dw_church_intro4），"
               "再到 index/ch<N>.json 的房间名集合 / 对象名集合里查。")
    out.append("")
    out.append("| 章 | 名字 | 出现次数 | 在本章 index 房间 | 在本章 index 对象 | 崩溃对象 | 代表房间 |")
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
                ch, nm, e["n"], "有" if nm in rooms else "—",
                "有" if nm in objs else "—", obj or "—", e["room"]))
        n_room = sum(1 for (nm, _o) in agg if nm in rooms)
        summary.append((ch, len(agg), n_room))
    out.insert(2, "小结：" + "；".join("ch%d %d 个名字，其中 %d 个在本章 index 里是房间名" % s for s in summary))
    txt = "\n".join(out)
    print(txt)
    os.makedirs(LOGS, exist_ok=True)
    with open(os.path.join(LOGS, "name-check.md"), "w", encoding="utf-8") as f:
        f.write(txt + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())