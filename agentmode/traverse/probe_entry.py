# -*- coding: utf-8 -*-
"""probe_entry.py —— 探明「存档槽菜单 → 进入游戏」的按键流程，并可选 warp 一个房间看对象差异。

用法：
  python probe_entry.py --chapter 2 --slot 0 [--warp room_hospital_hallway]

槽位顺序：菜单里第一个槽位 = filech<N>_0，第二个 = _1 …（down 键往下走）。
脚本会：goto 章节 → 打印菜单状态 → 按 slot 次数 tap down → tap z → 每步 dump
        room/plot/flags 900-920/darkzone/party/slots → 成功后（可选）warp 目标房间并 dump 对象。
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

from ntl import Ntl, agent_dir_candidates
from traverse import Traverser, log, room_objs


def keyflags(st):
    fl = st.get("flags") or []
    out = {}
    for k in range(900, 921):
        if k < len(fl) and fl[k]:
            out[str(k)] = fl[k]
    return out


def dump(n, tag, objs=False):
    try:
        st = n.state()
    except Exception as e:
        log(json.dumps({"tag": tag, "err": str(e)[:120]}, ensure_ascii=False))
        return {}
    rec = {
        "tag": tag,
        "room": st.get("room"), "roomIdx": st.get("roomIdx"),
        "plot": st.get("plot"), "dz": st.get("darkzone"), "chapter": st.get("chapter"),
        "inst": st.get("instances"),
        "party": [p.get("hp") for p in (st.get("party") or [])],
        "flags": keyflags(st),
        "msg": [m for m in (st.get("msg") or []) if m and m.strip()][:1],
    }
    if objs:
        t0 = time.time() - 0.5
        n.cmd("instances", timeout=4.0)
        inst = n.read_json_newest("instances.json", min_mtime=t0)
        rec["objs"] = room_objs(inst)
    log(json.dumps(rec, ensure_ascii=False))
    return rec


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, required=True)
    ap.add_argument("--slot", type=int, default=0)
    ap.add_argument("--steps", type=int, default=3)
    ap.add_argument("--warp", default="")
    ap.add_argument("--no-boot", action="store_true")
    a = ap.parse_args(argv[1:])

    t = Traverser(a.chapter, "bside" if a.slot >= 0 else "normal")
    if not a.no_boot:
        if not t.boot_if_needed():
            log("boot 失败"); return 1
        if not t.goto_chapter():
            log("goto 失败"); return 1
    time.sleep(0.8)
    dump(t.n, "menu")

    if a.slot > 0:
        for i in range(a.slot):
            t.n.cmd("input tap down", timeout=5.0)
            time.sleep(0.5)
        dump(t.n, "after-down%d" % a.slot)

    for i in range(a.steps):
        t.n.cmd("input tap z", timeout=5.0)
        time.sleep(1.4)
        r = dump(t.n, "z#%d" % (i + 1), objs=False)
        if r.get("room") and r.get("room") not in ("PLACE_MENU", "ROOM_INITIALIZE"):
            log(">>> 进入成功：%s" % r.get("room"))
            break
        if i + 1 < a.steps:
            t.n.cmd("input tap down", timeout=5.0)
            time.sleep(0.5)

    if a.warp:
        time.sleep(1.0)
        out = t.n.cmd("warp " + a.warp, timeout=8.0)
        log("warp %s -> %s" % (a.warp, json.dumps(out, ensure_ascii=False)[:160]))
        time.sleep(1.2)
        dump(t.n, "after-warp:" + a.warp, objs=True)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
