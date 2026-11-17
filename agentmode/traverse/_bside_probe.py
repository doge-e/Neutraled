# -*- coding: utf-8 -*-
"""_bside_probe.py —— 摸清「B 面怎么进、怎么确认已激活」。

结论目标：
  1. 从 PLACE_MENU 用虚拟键进哪个存档槽会进 B 面（ch2 槽 0/1 的 dr.ini 有 SideB=1）
  2. 进去后 global.flag[915]（B 面进度）/ flag[916]（失败标记）的值
  3. scr_sideb_active() 是否真（= flag[915] >= 7）
  4. 该章含 sideb 场景对象的房间，在 B 面激活后 objs 是否真的变化

用法： python _bside_probe.py --chapter 2 [--slot 0] [--no-boot]
"""
from __future__ import annotations

import argparse
import json
import sys
import time

from ntl import Ntl
from traverse import log

MENU_ROOMS = {"PLACE_MENU", "ROOM_INITIALIZE", "PLACE_SAVE"}


def st(n: Ntl) -> dict:
    try:
        return n.state()
    except Exception:
        return {}


def brief(s: dict) -> dict:
    fl = s.get("flags") or []
    def f(i):
        return fl[i] if i < len(fl) else None
    return {
        "scope": s.get("scope"), "room": s.get("room"), "roomIdx": s.get("roomIdx"),
        "frame": s.get("frame"), "plot": s.get("plot"), "dz": s.get("darkzone"),
        "instances": s.get("instances"),
        "flag915": f(915), "flag916": f(916), "flag900": f(900), "flag909": f(909),
        "party": s.get("party"),
    }


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=2)
    ap.add_argument("--slot", type=int, default=0)
    ap.add_argument("--no-boot", action="store_true")
    ap.add_argument("--warp", default="", help="进游戏后 warp 到这些房间（逗号分隔）")
    a = ap.parse_args(argv[1:])

    n = Ntl()
    if not a.no_boot:
        if n.game_pid() is None:
            log("启动游戏")
            n.start_game()
            time.sleep(5)
        n.ensure()
        time.sleep(1)
    # 等帧跳动
    end = time.time() + 60
    while time.time() < end:
        s = st(n)
        if s and (s.get("scope") or "").startswith("chapter"):
            break
        n.heartbeat()
        time.sleep(0.5)

    s = st(n)
    log("初始: " + json.dumps(brief(s), ensure_ascii=False))
    if s.get("room") in MENU_ROOMS:
        log("在章节选择/菜单，切到 chapter%d" % a.chapter)
        if (s.get("scope") or "") != "chapter%d" % a.chapter:
            n.cmd("goto %d" % a.chapter, timeout=10)
            time.sleep(8)
            n.ensure()
        # 选槽：先 down slot 次，再 z
        for _ in range(a.slot):
            n.cmd("input tap down", timeout=5)
            time.sleep(0.7)
        n.cmd("input tap z", timeout=5)
        time.sleep(3.0)
        n.ensure()
        time.sleep(1.0)
    log("进入后: " + json.dumps(brief(st(n)), ensure_ascii=False))

    # 强制 B 面 phase 3（flag 915 >= 7）——如果当前不是
    s = st(n)
    fl = s.get("flags") or []
    v = fl[915] if len(fl) > 915 else 0
    log("flag[915] 当前 = %s" % v)
    if (v or 0) < 7:
        log("flag[915] < 7，setflag 915 20 强制 phase>=3")
        n.cmd("setflag 915 20", timeout=5)
        time.sleep(1.0)
        n.ensure()
        log("设置后: " + json.dumps(brief(st(n)), ensure_ascii=False))

    for room in [x.strip() for x in a.warp.split(",") if x.strip()]:
        log("warp %s" % room)
        n.cmd("warp %s" % room, timeout=20)
        time.sleep(2.0)
        n.ensure()
        s2 = st(n)
        log("  " + json.dumps(brief(s2), ensure_ascii=False))
        try:
            n.cmd("instances", timeout=10)
            time.sleep(0.4)
            inst = n.read_json_newest("instances.json")
            cnt = {}
            for it in (inst or {}).get("items") or []:
                cnt[it.get("obj")] = cnt.get(it.get("obj"), 0) + 1
            sb = {k: v for k, v in cnt.items() if "sideb" in (k or "").lower() or "newsb" in (k or "").lower()}
            log("  对象数=%d，其中 sideb 相关=%s" % (len(cnt), json.dumps(sb, ensure_ascii=False)))
        except Exception as e:
            log("  instances 失败: %s" % e)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
