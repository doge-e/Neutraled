# -*- coding: utf-8 -*-
"""sweep.py —— 批量驱动：逐章（或逐模式）跑 traverse，带存档槽进入与 B 面校验。

用法：
  python sweep.py --chapters 2,3,4,5 --mode normal
  python sweep.py --chapters 2,3 --mode bside --slot 0

行为：
  · 每个章节前 ensure/goto，B 面模式还要从存档槽菜单真正进入游戏（tap z / 上下选槽）
  · 逐房间遍历交给 traverse.Traverser，数据照常落 data/ch<N>-<mode>.jsonl（断点续跑）
  · 每章结束打印统计；一章彻底失败不影响后续章节
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

from ntl import Ntl
from traverse import Traverser, log, data_path, DATA

MENU_ROOMS = {"PLACE_MENU", "ROOM_INITIALIZE", "PLACE_SAVE", "room_battletest"}


def room_of(n: Ntl) -> str:
    try:
        return str(n.state().get("room") or "")
    except Exception:
        return "?"


def enter_game(t: Traverser, slot: int = 0, tries: int = 4) -> bool:
    """从存档槽菜单进入游戏（先按 down slot 次选槽，再 tap z）。返回是否进去了。"""
    n = t.n
    if room_of(n) not in MENU_ROOMS:
        log("已在游戏内：%s" % room_of(n))
        return True
    for _ in range(max(0, slot)):
        n.cmd("input tap down", timeout=5.0)
        time.sleep(0.45)
    for i in range(tries):
        n.cmd("input tap z", timeout=5.0)
        time.sleep(1.4)
        r = room_of(n)
        if r not in MENU_ROOMS:
            log("进入成功（slot=%d，第 %d 次 tap z）：%s" % (slot, i + 1, r))
            return True
        log("tap z 后仍在 %s，按 down 换下一个槽" % r)
        n.cmd("input tap down", timeout=5.0)
        time.sleep(0.5)
    log("进入失败：taps 用尽，仍在 %s" % room_of(n))
    return False


def keyflags(n: Ntl, keys=(900, 901, 902, 903, 905, 907, 909, 910, 911, 913, 915, 916, 917, 920)):
    st = n.state()
    fl = st.get("flags") or []
    return {str(k): fl[k] for k in keys if k < len(fl) and fl[k]}


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapters", required=True, help="逗号分隔，例如 2,3,4,5")
    ap.add_argument("--mode", required=True, choices=["normal", "bside"])
    ap.add_argument("--slot", type=int, default=0)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--retry", action="store_true")
    ap.add_argument("--no-enter", action="store_true", help="不做存档槽进入（直接从菜单 warp）")
    ap.add_argument("--rooms", default="", help="逗号分隔房间名，只跑这些（B 面抽样用）")
    ap.add_argument("--fresh-snap", action="store_true", help="跑前把 snap/ch<N>/ 整个移走（裸跳）")
    a = ap.parse_args(argv[1:])

    chapters = [int(x) for x in a.chapters.split(",") if x.strip()]
    results = []
    for ch in chapters:
        log("=" * 60)
        log("开始 chapter%d / %s" % (ch, a.mode))
        # B 面：warp 不能应用剧情快照（快照会整表覆盖 flags，flag[915] 当场丢失）
        t = Traverser(ch, a.mode, retry=a.retry, raw=(a.mode == "bside"), fresh_snap=a.fresh_snap)
        try:
            if not t.boot_if_needed() or not t.goto_chapter():
                log("chapter%d 准备失败，跳过" % ch)
                results.append({"chapter": ch, "error": "boot"})
                continue
            if not a.no_enter:
                if not enter_game(t, a.slot):
                    log("chapter%d 没能进游戏，仍尝试继续（warp 可能仍可用）" % ch)
            kf = keyflags(t.n)
            log("进入后关键 flag：%s" % json.dumps(kf, ensure_ascii=False))
            meta = {"chapter": ch, "mode": a.mode, "slot": a.slot,
                    "time": time.strftime("%Y-%m-%d %H:%M:%S"), "keyflags": kf}
            if a.mode == "bside":
                f915 = (t.n.state().get("flags") or [])[915] if len(t.n.state().get("flags") or []) > 915 else None
                phase = 3 if (f915 or 0) >= 7 else (2 if (f915 or 0) >= 4 else (1 if (f915 or 0) >= 1.5 else 0))
                meta.update({"flag915": f915, "phase_before": phase})
                if phase < 3:
                    # 存档不是真 B 面 / 模板缺失 -> 构造状态，报告里必须标注
                    log("flag[915]=%s -> phase=%d（非 B 面），强制 setflag 915 20 构造 phase3" % (f915, phase))
                    t.n.cmd("setflag 915 20", timeout=5.0)
                    meta["constructed"] = True
                else:
                    log("flag[915]=%s -> phase=%d（真 B 面存档）" % (f915, phase))
                    meta["constructed"] = False
                meta["keyflags_after"] = keyflags(t.n)
                with open(os.path.join(DATA, "ch%d-bside-meta.json" % ch), "w", encoding="utf-8") as f:
                    json.dump(meta, f, ensure_ascii=False, indent=2)
                # 每个房间 warp 后补一次 flag[915]（raw 模式已不应用快照，但有些房间 Create 会改 flag）
                t.pre_warp = ["setflag 915 20"] if meta["constructed"] else []
            log("meta：%s" % json.dumps(meta, ensure_ascii=False))
            rooms = [x.strip() for x in a.rooms.split(",") if x.strip()] or None
            if rooms:
                log("只跑指定房间（%d 间）：%s" % (len(rooms), ", ".join(rooms)))
            rc = t.run(only_rooms=rooms, limit=a.limit or None)
            results.append({"chapter": ch, "rc": rc, "stats": dict(t.stats)})
        except Exception as e:
            log("chapter%d 异常：%s" % (ch, e))
            results.append({"chapter": ch, "error": str(e)[:200]})
        log("chapter%d / %s 结束：%s" % (ch, a.mode, json.dumps(results[-1], ensure_ascii=False)))
    log("=" * 60)
    log("全部结束：" + json.dumps(results, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
