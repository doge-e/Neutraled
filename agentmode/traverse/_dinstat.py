# -*- coding: utf-8 -*-
"""_dinstat.py —— 统计各章崩溃的「正式房间 / 测试房间」分布（回答 lead：值不值得做 Room Start 钩子）。

纯离线分析，不碰游戏。
"""
from __future__ import annotations

import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "data")
TEST_RE = re.compile(r"(?i)(test|debug|failsafe|dummy)")


def load(ch, mode="normal"):
    p = os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))
    rows = []
    if not os.path.exists(p):
        return None
    with open(p, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line:
                try:
                    rows.append(json.loads(line))
                except Exception:
                    pass
    latest = {}
    for r in rows:
        latest[r.get("idx")] = r
    return list(latest.values())


def key_of(r):
    c = r.get("crash") or {}
    p = c.get("parsed") or {}
    var = (p.get("var") or "").split(".")[-1]
    if var:
        return "%s.%s" % (p.get("obj") or "?", var)
    rs = str(r.get("reason") or "")
    return rs.split(":")[0]


def main():
    chapters = [int(x) for x in (sys.argv[1].split(",") if len(sys.argv) > 1 else ["1", "2", "3", "4", "5"])]
    print("## 口径说明（由 `_dinstat.py` 自动生成，随数据一起更新）")
    print("")
    print("- **采集**：`data/ch<N>-normal.jsonl` 里按 `idx` 去重后的记录数（同一房间多次尝试取最后一次）。")
    print("- **正式房 / 测试-调试房**：房间名匹配 `(?i)(test|debug|failsafe|dummy)` 的算测试/调试房（`room_battletest`、`room_debug_battle`、`room_GMS2_test`、`room_cutscene_tester(_b)`、`room_debug_loc` …），它们是开发者调试房间、不是游戏内容；其余算**正式房**。两者分列，避免测试房污染「正式内容崩溃率」。")
    print("- **失败** = `ok != true`；**崩溃** = 失败里 reason 以 `crash` 开头的那部分。")
    print("- **正式房崩溃率** = `崩溃:正式 / 正式房`（分母是正式房数，**不是**全部采集数）。")
    print("- **原因键**：优先取崩溃解析出的 `<对象>.<未定义变量短名>`（`obj_flowershop_event.con`、`obj_mainchara.tower_shake_xoffset` …）；解析不出变量时回退到 reason 前缀（`crash_on_warp` / `crash_after_enter` / `frame_stalled`）——**回退项表示没拿到 Code Error 对话框文本，不代表没有原因**，补采见 `_attr_all.py`。")
    print("- 非崩溃失败（`room_mismatch` / `room_flip_to`）不计入崩溃，它们是「进入即切走」的过场房间，属正常行为。")
    print("")
    print("生成时间：" + __import__("time").strftime("%Y-%m-%d %H:%M:%S") + "　脚本：`agentmode/traverse/_dinstat.py`")
    print("")
    print("| 章 | 采集 | 正式房 | 失败 | 崩溃 | 崩溃:正式 | 崩溃:测试 | 正式房崩溃率 | 崩溃 top1（正式） |")
    print("|---|---:|---:|---:|---:|---:|---:|---:|---|")
    for ch in chapters:
        rows = load(ch)
        if rows is None:
            continue
        formal = [r for r in rows if not TEST_RE.search(r.get("name") or "")]
        fails = [r for r in rows if not r.get("ok")]
        crash = [r for r in fails if str(r.get("reason") or "").startswith("crash")]
        cf = [r for r in crash if not TEST_RE.search(r.get("name") or "")]
        ct = [r for r in crash if TEST_RE.search(r.get("name") or "")]
        from collections import Counter
        cnt = Counter(key_of(r) for r in cf)
        top = cnt.most_common(1)
        top_s = "%s ×%d" % (top[0][0], top[0][1]) if top else "—"
        rate = "%.1f%%" % (100.0 * len(cf) / max(1, len(formal)))
        print("| %d | %d | %d | %d | %d | %d | %d | %s | %s |" % (ch, len(rows), len(formal), len(fails), len(crash), len(cf), len(ct), rate, top_s))
    print()
    print("### 崩溃原因 × 正式房间数（逐章）")
    for ch in chapters:
        rows = load(ch)
        if rows is None:
            continue
        from collections import Counter
        cf = [r for r in rows if not r.get("ok") and str(r.get("reason") or "").startswith("crash") and not TEST_RE.search(r.get("name") or "")]
        if not cf:
            continue
        cnt = Counter(key_of(r) for r in cf)
        print()
        print("**ch%d**（正式房间崩溃 %d 间）" % (ch, len(cf)))
        print()
        print("| 原因键 | 正式房间数 | 房间 |")
        print("|---|---:|---|")
        for k, v in cnt.most_common():
            names = [r.get("name") for r in cf if key_of(r) == k]
            print("| %s | %d | %s |" % (k, v, ", ".join(names[:6]) + (" …" if len(names) > 6 else "")))
    return 0


if __name__ == "__main__":
    import io
    _buf = io.StringIO()
    _old = sys.stdout
    sys.stdout = _buf
    try:
        main()
    finally:
        sys.stdout = _old
    _txt = _buf.getvalue()
    _out = os.path.join(HERE, "logs", "dinstat.md")
    os.makedirs(os.path.dirname(_out), exist_ok=True)
    with open(_out, "w", encoding="utf-8") as _f:
        _f.write(_txt)
    print("written " + _out)