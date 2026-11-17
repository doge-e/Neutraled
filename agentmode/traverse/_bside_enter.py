# -*- coding: utf-8 -*-
"""_bside_enter.py —— 找到 ch2 真实 B 面存档的进法。

流程：
  1. 从 root 章节选择器 goto 到目标章
  2. 等进入存档槽菜单（PLACE_MENU / PLACE_SAVE 之类）
  3. 依次试「槽 0 / 槽 1 / 槽 2 / 槽 3」：reset 回菜单 -> tap down N 次 -> tap z -> 读 state
  4. 记录每个槽进入后的 room / flag915 / flag916 / scr_sideb_get_phase() 结果
输出： logs/bside-enter-ch<N>.json

用法： python _bside_enter.py --chapter 2 [--slots 0,1,2,3]
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

from ntl import Ntl, REPO
from traverse import log

MENUISH = ("PLACE_MENU", "PLACE_SAVE", "PLACE_SAVEMENU", "PLACE_FILE")
ROOTISH = ("PLACE_CHAPTER_SELECT_2x", "PLACE_CHAPTER_SELECT")


def st(n: Ntl) -> dict:
    try:
        return n.state()
    except Exception:
        return {}


def flag(s: dict, i: int):
    fl = s.get("flags") or []
    return fl[i] if i < len(fl) else None


def brief(s: dict) -> dict:
    return {
        "scope": s.get("scope"), "room": s.get("room"), "roomIdx": s.get("roomIdx"),
        "frame": s.get("frame"), "plot": s.get("plot"), "dz": s.get("darkzone"),
        "instances": s.get("instances"),
        "flag915": flag(s, 915), "flag916": flag(s, 916), "flag900": flag(s, 900),
    }


def evalv(n: Ntl, expr: str):
    try:
        n.cmd('eval ' + expr, timeout=8)
        time.sleep(0.5)
        r = n.read_json_newest("eval.json")
        return (r or {}).get("result") if isinstance(r, dict) else None
    except Exception as e:
        return "ERR:%s" % e


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=2)
    ap.add_argument("--slots", default="0,1,2,3")
    ap.add_argument("--no-boot", action="store_true")
    a = ap.parse_args(argv[1:])

    n = Ntl()
    if not a.no_boot:
        if n.game_pid() is None:
            log("启动游戏")
            n.start_game()
            time.sleep(5)
        n.ensure()
        time.sleep(1)
    end = time.time() + 90
    while time.time() < end:
        s = st(n)
        if s and (s.get("scope") or "") and s.get("frame"):
            break
        n.heartbeat()
        time.sleep(0.5)

    s = st(n)
    log("初始: " + json.dumps(brief(s), ensure_ascii=False))

    # 从 root 章节选择器切章
    if (s.get("scope") or "") == "root":
        log("在 root 章节选择器，goto %d" % a.chapter)
        n.cmd("goto %d" % a.chapter, timeout=10)
        end = time.time() + 90
        while time.time() < end:
            time.sleep(1.0)
            s = st(n)
            if (s.get("scope") or "") == "chapter%d" % a.chapter:
                break
            n.heartbeat()
        log("切章后: " + json.dumps(brief(s), ensure_ascii=False))

    out = {"chapter": a.chapter, "initial": brief(st(n)), "slots": []}
    for slot in [int(x) for x in a.slots.split(",") if x.strip()]:
        s = st(n)
        # 若不在菜单，尝试回菜单：重新 goto 章节
        if s.get("room") not in MENUISH:
            log("当前不在菜单(%s)，重新 goto %d" % (s.get("room"), a.chapter))
            n.cmd("goto %d" % a.chapter, timeout=10)
            end = time.time() + 60
            while time.time() < end:
                time.sleep(1.0)
                s = st(n)
                if s.get("room") in MENUISH or (s.get("scope") or "") == "chapter%d" % a.chapter:
                    break
        before = brief(st(n))
        log("槽 %d: 菜单态 %s" % (slot, json.dumps(before, ensure_ascii=False)))
        for _ in range(slot):
            n.cmd("input tap down", timeout=5)
            time.sleep(0.6)
        n.cmd("input tap z", timeout=5)
        time.sleep(4.0)
        n.ensure()
        time.sleep(0.6)
        after = brief(st(n))
        phase = evalv(n, 'gml.call("scr_sideb_get_phase")')
        act = evalv(n, 'gml.call("scr_sideb_active")')
        rec = {"slot": slot, "before": before, "after": after,
               "phase": phase, "active": act}
        log("槽 %d: 进入后 %s phase=%s active=%s" % (
            slot, json.dumps(after, ensure_ascii=False), phase, act))
        out["slots"].append(rec)

    p = os.path.join(REPO, "agentmode", "traverse", "logs", "bside-enter-ch%d.json" % a.chapter)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    json.dump(out, open(p, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    log("写出 " + p)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
