# -*- coding: utf-8 -*-
"""_precond_probe.py —— 崩溃房间的「进入前置条件」自动推导。

思路（lead 23:18 提示的落地点）：warp 失败 = 房间 Create_0 的某个分支没走到，
于是 Step_0 读到一个从未赋值的变量。这些分支通常取决于**全局变量**（如 global.entrance）。
对每个房间试若干 (全局变量, 值) 组合，找出能让它「warp 后不崩」的最小前置条件。

用法： python _precond_probe.py [--chapter 1] [--rooms a,b] [--force]
输出： agentmode/traverse/data/ch<N>-precond.json
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

import crash_text
import winenum as W
from traverse import CRASH_ROOMS_CH1, Traverser, log, parse_gml_error

OUT = "agentmode/traverse/data/ch%d-precond.json"

# 候选前置：先基线(None)，再按「一次只改一个全局」逐个试。
# 顺序按经验概率排（entrance 已经在 flowershop_2f 上验证有效）。
TRIALS = [
    ("__baseline__", None, None),
    ("entrance=1", "entrance", 1),
    ("entrance=0", "entrance", 0),
    ("entrance=2", "entrance", 2),
    ("entrance=3", "entrance", 3),
    ("darkzone=1", "darkzone", 1),
    ("darkzone=0", "darkzone", 0),
    ("darkzone=2", "darkzone", 2),
    ("darkzone=3", "darkzone", 3),
    ("plot=1", "plot", 1),
    ("plot=2", "plot", 2),
    ("plot=0", "plot", 0),
    ("plot=3", "plot", 3),
    ("chapter_flag=1", "chapter_flag", 1),
    ("chapter_flag=0", "chapter_flag", 0),
]

def rooms_from_data(chapter: int) -> list:
    """从遍历数据里取失败房间（reason 以 crash/frame_stalled 开头）。"""
    p = "agentmode/traverse/data/ch%d-normal.jsonl" % chapter
    if not os.path.exists(p):
        return []
    out = []
    with open(p, encoding="utf-8") as f:
        for ln in f:
            ln = ln.strip()
            if not ln:
                continue
            try:
                r = json.loads(ln)
            except Exception:
                continue
            if r.get("ok"):
                continue
            if str(r.get("reason") or "").startswith(("crash", "frame_stalled")):
                nm = r.get("name")
                if nm and nm not in out:
                    out.append(nm)
    return out


def warp_and_check(t: Traverser, room: str, gvar, gval) -> dict:
    n = t.n
    rec = {"gvar": gvar, "gval": gval}
    if gvar:
        try:
            n.cmd('exec gml.set_global("%s", %d)' % (gvar, gval), timeout=8.0)
        except Exception as e:
            rec["set_err"] = str(e)[:80]
    cur = ""
    try:
        cur = str(n.state().get("room") or "")
    except Exception:
        pass
    rec["before"] = cur
    try:
        n.cmd("warp %s" % room, timeout=20.0)
    except Exception as e:
        rec["warp_err"] = str(e)[:100]
    time.sleep(2.2)
    pid = W.find_pid("DELTARUNE")
    rec["alive"] = bool(pid)
    if not pid:
        rec["outcome"] = "process_died"
        return rec
    dlg = crash_text.error_dialog(pid)
    if dlg:
        r = crash_text.error_text(pid, dlg)
        rec["outcome"] = "code_error"
        rec["parsed"] = parse_gml_error(r["text"])
        rec["err_text"] = (r["text"] or "").replace("\r\n", "\n")[:1500]
        return rec
    try:
        rec["now"] = str(n.state().get("room") or "")
        rec["roomIdx"] = int(n.state().get("roomIdx") or -1)
    except Exception:
        pass
    rec["outcome"] = "ok"
    return rec


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=1)
    ap.add_argument("--rooms", default="")
    ap.add_argument("--force", action="store_true", help="已测过的也重测")
    ap.add_argument("--from-data", action="store_true", help="从 data/ch<N>-normal.jsonl 取失败房间")
    a = ap.parse_args(argv[1:])
    rooms = [x.strip() for x in a.rooms.split(",") if x.strip()]
    if not rooms:
        rooms = rooms_from_data(a.chapter) if a.from_data else list(CRASH_ROOMS_CH1)
    if not rooms:
        log("没有要探测的房间（ch%d）" % a.chapter)
        return 1
    out = OUT % a.chapter
    os.makedirs(os.path.dirname(out), exist_ok=True)
    results = []
    if os.path.exists(out):
        try:
            results = json.load(open(out, encoding="utf-8"))
        except Exception:
            results = []
    got = {}
    for r in results:
        got.setdefault(r.get("room"), set()).add(r.get("gvar") or "__baseline__")

    for room in rooms:
        log("=" * 56)
        log("房间 %s" % room)
        room_recs = [r for r in results if r.get("room") == room]
        # 已经有 ok 结论就不用再试
        if not a.force and any(r.get("outcome") == "ok" for r in room_recs):
            log("  已有可行前置，跳过")
            continue
        for label, gvar, gval in TRIALS:
            if not a.force and (gvar or "__baseline__") in got.get(room, set()):
                log("  跳过已测 %s" % label)
                continue
            log("  试 %s" % label)
            t = Traverser(a.chapter, "normal")
            try:
                if not t.boot_if_needed() or not t.goto_chapter():
                    log("    准备失败")
                    break
                rec = warp_and_check(t, room, gvar, gval)
            except Exception as e:
                rec = {"outcome": "exception", "error": str(e)[:200]}
            rec["room"] = room
            rec["label"] = label
            log("    -> %s %s" % (rec.get("outcome"), json.dumps(rec.get("parsed") or {}, ensure_ascii=False)[:200]))
            results = [r for r in results if not (r.get("room") == room and (r.get("gvar") or "__baseline__") == (gvar or "__baseline__"))] + [rec]
            json.dump(results, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
            if rec.get("outcome") == "ok":
                log("    ✓ 找到前置：%s" % label)
                try:
                    t.n.kill_game()
                except Exception:
                    pass
                break
            try:
                t.n.kill_game()
            except Exception:
                pass
            time.sleep(1.5)
    log("=" * 56)
    log("前置条件探测完成 -> %s" % out)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
