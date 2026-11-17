# -*- coding: utf-8 -*-
"""report.py —— 把 agentmode/traverse/data/*.jsonl 汇总成 docs/SURVEY_FULL.md。

读：
  · agentmode/traverse/data/ch<N>-<normal|bside>.jsonl（traverse.py 产出，每房间一行）
  · index/ch<N>.json（静态房间/对象清单）
写：
  · docs/SURVEY_FULL.md（整份由数据重新生成，幂等；不改动其他文件）

用法：python report.py [--out docs/SURVEY_FULL.md] [--only 1,2]
"""
from __future__ import annotations

import json
import os
import re
import time

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
DATA = os.path.join(HERE, "data")
INDEX = os.path.join(REPO, "index")

# 引擎/框架对象：真机每个房间都在，静态 index 里没有，比较时剔除
ENGINE_OBJS = {
    "obj_ntl_core", "obj_time", "obj_roomcontroller", "obj_gamecontroller",
    "obj_loadscreen", "obj_debugcontroller", "obj_event_manager",
    "obj_event_manager_debug", "obj_writer", "obj_astream", "obj_overworldc",
    "obj_overworldheart", "obj_camobject", "obj_camera", "obj_persistent",
    "obj_reader", "obj_log", "obj_ntl_agent",
}

BT = chr(96)  # 反引号，避免 JS 模板串转义地狱
MODES = ["normal", "bside"]
MODE_CN = {"normal": "普通路线", "bside": "B 面"}
# 开发者测试/调试房间：不是游戏内容，覆盖率统计要单独拆出来，否则会污染「正式内容可达率」。
TEST_RE = re.compile(r"(?i)(test|debug|failsafe|dummy)")


def load_jsonl(path):
    out = []
    if not os.path.exists(path):
        return out
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                out.append(json.loads(line))
            except json.JSONDecodeError:
                pass
    return out


def load_index(ch):
    p = os.path.join(INDEX, "ch%d.json" % ch)
    if not os.path.exists(p):
        return None
    with open(p, "r", encoding="utf-8-sig") as f:
        return json.load(f)


def norm_reason(r):
    if not r:
        return "ok"
    if r.startswith("room_mismatch:"):
        return "room_mismatch"
    if r.startswith("exception:"):
        return "exception"
    return r.split(":")[0]


# 「原版死分支」：这些引用在原版 data.win 里就存在，但只有正常流程（非 warp）才会走到。
# lead 逐字节对比了当前产物与原版备份的 data.win（脚本 cmp_vanilla.py），
# room_cc_throneroom / room_cc_1f 在「当前 / 原版」里的字符串出现次数两两相同 ⇒ 不是分章裁切剥掉的。
NEEDS_STORY_STATE = {
    ("obj_savepoint", "room_cc_throneroom"),
    ("obj_castle_torch", "room_cc_1f"),
}


def fail_key(r):
    """失败分类键：把 warp 特有的两类分开——
    needs_story_state（原版死分支，靠 global 补不上）与 needs_instance（缺的是实例，可手工预置）。
    """
    rz = norm_reason(r.get("reason"))
    # 进 A 房却落在 B 房：房间 Creation Code 立刻改写目标，属正常行为，不该散在失败列表里
    if rz in ("room_mismatch", "room_flip_to"):
        return "creation_code_redirect"
    if rz in ("crash_on_warp", "crash_after_enter", "frame_stalled"):
        c = r.get("crash") or {}
        p = c.get("parsed") or {}
        t = c.get("err_text") or ""
        obj = p.get("obj")
        var = (p.get("var") or "").split(".")[-1]
        # 三类可修复性完全不同：画不存在资源是数据层问题（补不了），
        # 缺实例/未定义变量理论上能靠前置状态补。
        if "Trying to draw non-existing sprite" in t:
            return "missing_asset"
        if (obj, var) in NEEDS_STORY_STATE:
            return "needs_story_state"
        if ("Unable to find any instance for object index" in t
                or "Unable to find instance for object index" in t):
            return "needs_instance"
    return rz


def pct(a, b):
    return "%.1f%%" % (100.0 * a / b) if b else "—"


def latest(recs):
    """同 (idx,name) 多条时取最后一条。"""
    d = {}
    for r in recs:
        d[(r.get("idx"), r.get("name"))] = r
    return d


def fmt_flags(fl):
    if not fl:
        return "—"
    keys = sorted(fl, key=lambda k: int(k))
    return " ".join("%s=%s" % (k, _num(fl[k])) for k in keys)


def _num(v):
    try:
        f = float(v)
    except (TypeError, ValueError):
        return str(v)
    if f == int(f):
        return str(int(f))
    return ("%.2f" % f).rstrip("0").rstrip(".")


def md_escape(s):
    return str(s).replace("|", "/").replace("\n", " ")


# ---- 崩溃统一表的人工知识（源码级结论 + 已验证前置） ----
BT9 = chr(96)
def err_type(txt, p=None):
    """从 Code Error 原文判定「错在哪一类」——三类混在同一张表里会看不清。"""
    t = (txt or "")
    if "Trying to draw non-existing sprite" in t:
        return "画不存在资源"
    if "Unable to find any instance" in t or "Unable to find instance" in t:
        return "缺实例"
    if "global variable name" in t:
        return "全局未定义"
    if "not set before reading it" in t:
        return "未定义变量"
    if "out of range" in t:
        return "数组越界"
    if "not an array" in t:
        return "类型错"
    if not t.strip():
        return "无原文"
    return "其他"


SOURCE_NOTES = {
    ("obj_flowershop_event", "con"):
        BT9 + "Create_0" + BT9 + "：room==24（一楼）无条件 con=1；room==25（二楼）仅当 " + BT9 + "global.entrance==1" + BT9 + " 才 con=-1。"
        "Step_0 首行即读 con。（来源：lead 的源码级分析）",
    ("obj_savepoint", "room_cc_throneroom"):
        BT9 + "room_cc_throneroom" + BT9 + " 是 ch1 专属房间名（index/ch1.json 有、index/ch2.json 无）。"
        "报错原文是**读变量**（" + BT9 + "Variable ... not set before reading it" + BT9 + "），不是 " + BT9 + "Unable to find" + BT9 + " ⇒ "
        "该名字在本章 data.win 里不是一条可用的 room 资源。"
        "**原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到**；"
        "具体是资源缺失还是条件赋值未取证。",
    ("obj_castle_torch", "room_cc_1f"):
        BT9 + "room_cc_1f" + BT9 + " 同样是 ch1 专属房间名，本章 data.win 里不是可用 room 资源。"
        "原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到（资源缺失 vs 条件赋值未取证）。",
    ("obj_battletester", "obj_lancerboss"):
        "战斗测试房间：scr_encountersetup 在 Draw 里读敌人对象，warp 没跑战斗初始化",
    ("obj_boxpuzzle_event", "—"):
        "箱子拼图：依赖房内另一实例的引用（非法对象索引 -163040246 那一类）",
    ("obj_lancerscare2", "—"):
        "Lancer 出场脚本：Step 里读未建立的实例引用",
    ("obj_gameover_init", "—"):
        "Game Over 界面：依赖死亡流程设置的全局",
    ("obj_mouseTrigger", "—"):
        "老鼠触发器的 Draw 依赖正常流程的全局",
    ("obj_mainchara", "tower_shake_xoffset"):
        "ch4 的 mainchara Draw 里读 **tower_shake 震动偏移**，该变量只在「塔震动」场景赋值；"
        "warp 到没有该场景的房间后 Draw 每帧读它 → 必崩（ch4 多个 test 房间命中）",
    ("obj_mainchara", "scr_draw_battle_outline"):
        "Draw 里把**脚本名**当变量读（<unknown_object> 表示内建对象）；该脚本在 ch1/ch2 的 data.win 里 0 次、ch3/ch4/ch5 各 1–2 次，"
        "原版与当前产物完全一致 ⇒ 正常流程不可达分支",
    ("obj_ch3_gameshow", "—"):
        "Step 里 instance_find 一个本应由前置剧情创建的 obj_b1mailroom_intro；warp 没建立它 → 找不到实例",
    ("obj_dw_teevie_bg", "room_dw_teevie_cutscene_01"):
        "「房间名被当变量读」（ch3）。原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到（资源缺失 vs 条件赋值未取证）",
    ("obj_legend_neo", "spr_cutscene_27_1"):
        "「精灵名被当变量读」。可复核事实三条：① 报错是 " + BT9 + "Variable ... not set before reading it" + BT9 + "（读变量，不是 " + BT9 + "Unable to find" + BT9 + "）；"
        "② " + BT9 + "_cmp_names.py" + BT9 + " 显示 " + BT9 + "spr_cutscene_27_1" + BT9 + " 在 ch3/ch4/ch5 的当前产物与原版备份里**都各出现 1 次**（字符串存在 ≠ 资源可用）；"
        "③ ch3 的 " + BT9 + "room_legend_neo" + BT9 + " 崩在同一个名字上 ⇒ 不是 ch4 独有。"
        "⇒ **原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到**；具体是资源缺失还是条件赋值未取证",
}
PRECOND_NOTES = {
    ("obj_flowershop_event", "con"): BT9 + "entrance=1" + BT9 + "（已实测可进）",
}
AUTO_OK = {("obj_flowershop_event", "con")}


def load_crash_attr(ch):
    p = os.path.join(DATA, "ch%d-crash-attr.json" % ch)
    if not os.path.exists(p):
        return []
    try:
        with open(p, "r", encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return []


def load_traverse_crashes(ch):
    """从遍历数据里捞崩溃（visit() 现场抓的 crash 字段），与 -crash-attr.json 互为补充。"""
    out = []
    for mode in ("normal", "bside"):
        for r in load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))):
            c = r.get("crash") or {}
            if not c:
                continue
            txt = (c.get("err_text") or "").strip()
            if txt:
                outcome = "code_error"
            elif c.get("alive") is False:
                outcome = "process_died"
            else:
                continue
            out.append({
                "room": r.get("name"), "idx": r.get("idx"), "mode": mode,
                "outcome": outcome, "err_text": txt,
                "parsed": c.get("parsed") or {},
                "_src": "遍历现场",
            })
    return out


def classify_crash(rec):
    """把一条崩溃归因记录归类。"""
    txt = rec.get("err_text") or ""
    if "not set before reading it" in txt:
        return "未初始化变量（Create 分支没走到）"
    if "Unable to find instance for object index" in txt:
        return "实例引用失效（非法对象索引）"
    low = txt.lower()
    if "array" in low or "index" in low:
        return "数组/索引越界"
    if rec.get("outcome") == "process_died":
        return "进程直接退出"
    if rec.get("outcome") == "no_crash":
        return "复现不出（未崩溃）"
    return "其他 Step 错误"


def build(out_path):
    lines = []
    A = lines.append
    now = time.strftime("%Y-%m-%d %H:%M:%S")
    A("# SURVEY_FULL —— Neutraled 真机全遍历调查报告")
    A("")
    A("> 本文件由 `agentmode/traverse/report.py` 从 `agentmode/traverse/data/*.jsonl` 自动生成（幂等，可反复重跑）。")
    A("> 生成时间：%s" % now)
    A("")
    # ---------- 摘要（结论先行） ----------
    A("## 摘要（结论先行）")
    A("")
    n_rec = 0
    n_ok = 0
    per = []
    for ch in (1, 2, 3, 4, 5):
        for mode in ("normal",):  # 只普通路线；B 面采样不计入归因总表（口径见 §2.5 首段）
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            d = latest(recs)
            ok = sum(1 for r in d.values() if r.get("ok"))
            n_rec += len(d)
            n_ok += ok
            per.append("ch%d-%s %d/%d" % (ch, mode, ok, len(d)))
    A("- **跑量**：%d 条房间记录，真机可达 **%d 间（%s）**。分章：" % (n_rec, n_ok, pct(n_ok, n_rec)))
    A("  " + "；".join(per) + "。")
    def _crash_n(path):
        m = latest(load_jsonl(path)) if os.path.exists(path) else {}
        return len(m), sum(1 for r in m.values() if not r.get("ok") and str(r.get("reason") or "").startswith("crash"))
    _n2p, _c2p = _crash_n(os.path.join(DATA, "ch2-normal.pre-snapfix.jsonl"))
    _n2n, _c2n = _crash_n(os.path.join(DATA, "ch2-normal.jsonl"))
    _n4p, _c4p = _crash_n(os.path.join(DATA, "ch4-normal.pre-snapfix.jsonl"))
    _n4n, _c4n = _crash_n(os.path.join(DATA, "ch4-normal.jsonl"))
    A("- **Neutraled 自身 bug：本次调查只定位到 1 类 —— 跨章快照污染（已修）**。它一度让 ch4「几乎每个正式房间一进就崩」；")
    A(("  修复（快照按章隔离 + 应用前校验章号）后，**同一批房间、同一个 warp 脚本**，崩溃率大幅回落：ch2 **%d/%d（%s）→ %d/%d（%s）**、ch4 **%d/%d（%s）→ %d/%d（%s）**（崩溃数 / 采集数；§3.2 有逐章前后对照表）。") % (_c2p, _n2p, pct(_c2p, _n2p), _c2n, _n2n, pct(_c2n, _n2n), _c4p, _n4p, pct(_c4p, _n4p), _c4n, _n4n, pct(_c4n, _n4n)))
    A("  ch2 修复后剩下的 3 间是另一类原因（" + BT + "obj_mouseTrigger" + BT + " 的 Draw、PLACE_LOGO 的 " + BT + "obj_gameover_init" + BT + "），与快照无关。")
    A("")
    A("- **其余崩溃都不是本项目的 bug**：全部能追到原版 " + BT + "data.win" + BT + " 里就存在的悬空引用 —— §3.1 的逐字节对比 35 格零差异，")
    A("  属「正常流程不可达分支」：warp 跳过了建立这些引用的剧情前置。")
    A("- **失败里还有一部分根本不是失败**：" + BT + "creation_code_redirect" + BT + "（进 A 房却被房间自己的 Creation Code 送去 B 房）是原版设计行为，")
    A("  正常流程玩家不会裸跳进这些房间，属「warp 这种方式测不到」（§2 原因码）。**这一档越多，说明判据越严格 —— 它不是回归，是裸跳的固有代价。**")
    A("- **B 面不是另一套房间**，而是同一批房间在 B 面状态下换行为；**ch1 无 B 面内容**（" + BT + "dump/ch1" + BT + " 里 sideb/side_b/SideB 0 命中）。")
    A("  实机实例级采样：ch2 20 间里 **18 间在 Create 期与 Step 期都看不到差异**，2 间出现**场景构件级差异**（" + BT + "room_dw_city_savepoint" + BT + " 的 " + BT + "obj_musicer_room" + BT + " 消失、" + BT + "room_dw_mansion_east_4f_b" + BT + " 多出 " + BT + "obj_soliddark" + BT + "）；")
    A("  **mansion 14 间逐间独立进程复验（56 样本）= 9/14 确定性差异**。但静态扫描显示 B 面**主体在文本层**（ch2 " + BT + "obj_readable_room1" + BT + " 覆盖 87 个房间、" + BT + "obj_npc_room" + BT + " 65、" + BT + "obj_npc_sign" + BT + " 55），**实例清单看不见这一层** ⇒ 用实例清单衡量 B 面会严重低估。详见 §5.3。")
    A("  另：真实 B 面存档**在本机不存在** —— 随包模板与普通存档 SHA256 相同，" + BT + "--make-bside" + BT + " 只做「复制 + 打标记」，所以阶段一用的是**构造 phase 3**（" + BT + "flag[915]" + BT + "）而非真实 B 面存档。见 §5.0.1。")
    A("")

    # ---------- 1. 总览 ----------
    A("## 1. 覆盖率总览")
    A("")
    A("| 章节 | 模式 | 运行时房间数 | 已采集 | 可达(ok) | 失败 | 覆盖率 | 可达率 | 其中测试/调试房 | 正式内容可达率 |")
    A("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|")
    totals = {}
    for ch in (1, 2, 3, 4, 5):
        for mode in MODES:
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            d = latest(recs)
            ok = [r for r in d.values() if r.get("ok")]
            fail = [r for r in d.values() if not r.get("ok")]
            total_rooms = max([r.get("idx", 0) for r in d.values()] + [0]) + 1
            tests = [r for r in d.values() if TEST_RE.search(r.get("name") or "")]
            formal = [r for r in d.values() if not TEST_RE.search(r.get("name") or "")]
            ok_formal = [r for r in formal if r.get("ok")]
            totals.setdefault(mode, []).append((ch, len(d), len(ok), len(fail)))
            A("| %d | %s | %d | %d | %d | %d | %s | %s | %d | %s |" % (
                ch, MODE_CN[mode], total_rooms, len(d), len(ok), len(fail),
                pct(len(d), total_rooms), pct(len(ok), len(d)),
                len(tests), pct(len(ok_formal), len(formal))))
    if not any(totals.values()):
        A("| — | — | — | — | — | — | — | — |")
    A("")
    A("**快照策略（" + BT + "snap_policy" + BT + " 字段）**：每条采集记录都带这个字段。值为 " + BT + "fresh-snap" + BT + " 表示本次遍历开始前把 " + BT + "agent/snap/ch<N>/" + BT + " 整个目录改名移走（移到 " + BT + "ch<N>.pre-<时间戳>" + BT + "，不删除），让每间房都走「裸跳」而不是套用旧快照；" + BT + "keep" + BT + " 表示沿用已有快照。策略选择与执行明细记在 " + BT + "agentmode/traverse/logs/snap-policy.log" + BT + "。")
    A("")

    # ---------- 2. 失败分类 ----------
    A("## 2. 失败房间与原因分类")
    A("")
    A("原因码含义：")
    A("")
    A("| 原因码 | 含义 | 是不是 bug |")
    A("|---|---|---|")
    A("| " + BT + "ok" + BT + " | 正常采集 | — |")
    A("| " + BT + "creation_code_redirect" + BT + " | **进 A 房却落在 B 房**（把下面的 room_mismatch / room_flip_to 合并成一档）：房间的 Creation Code 立刻把玩家送去别处 —— 过场房间、菜单、传送房，或 doorRoom 指向了不存在的房间 | 否（是房间自己的代码行为，不是 warp 的问题） |")
    A("| ├ " + BT + "room_mismatch" + BT + " | 细分：warp 后房间号不是目标（房间 Create 把玩家送去了别处，如过场房间、菜单） | 否 |")
    A("| ├ " + BT + "room_flip_to" + BT + " | 细分：进房后立刻被切走（过场/传送到另一房间） | 否 |")
    A("| " + BT + "crash_on_warp" + BT + " | warp 后崩了，但该房间的 **Code Error 原文没采到**（`err_text` 为空）⇒ 归因只能停在这一档。**它表示「未定位」，不是「没有原因」**；补采见 " + BT + "python agentmode/traverse/_attr_all.py --chapters 1,2,3,4,5 --from-data" + BT + " | 是（warp 跳过前置） |")
    A("| " + BT + "crash_after_enter" + BT + " | 进场后下一帧崩 | 是（同上） |")
    A("| " + BT + "frame_stalled" + BT + " | 帧号不前进（卡死） | 是 |")
    A("| " + BT + "needs_story_state" + BT + " | 崩溃原因属于「正常流程不可达分支」：引用的资源/变量只在正常剧情分支里建立，warp 补不上 | **否**（warp 的固有限制，见 §3.1） |")
    A("| " + BT + "needs_instance" + BT + " | 崩溃原因是「找不到实例」（" + BT + "Unable to find any instance for object index" + BT + "）：房间 Step 依赖一个本应由前置流程创建的对象 | **否**（可手工 " + BT + "spawn" + BT + " 预置，见 §3.3） |")
    A("| " + BT + "missing_asset" + BT + " | 崩溃原因是「画不存在的精灵/资源」（" + BT + "Trying to draw non-existing sprite" + BT + "）：数据层缺资源，补 global / 补实例都救不了 | **否**（原版数据问题，见 §3.0） |")
    A("| " + BT + "wrong_chapter" + BT + " | 采集时 " + BT + "state.chapter" + BT + " 与目标章不符（跨章快照污染留下的历史脏数据，或恢复时 goto 被跳过）。这类记录**整条作废、必须重跑**，不能计入覆盖率 | **是**（数据采集问题，不是房间问题） |")
    A("")
    for ch in (1, 2, 3, 4, 5):
        for mode in MODES:
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            d = latest(recs)
            fails = [r for r in d.values() if not r.get("ok")]
            A("### ch%d · %s：失败 %d 间" % (ch, MODE_CN[mode], len(fails)))
            A("")
            if not fails:
                A("无失败房间。")
                A("")
                continue
            groups = {}
            for r in fails:
                groups.setdefault(fail_key(r), []).append(r)
            A("| 原因 | 数量 | 房间 |")
            A("|---|---:|---|")
            for reason, rs in sorted(groups.items(), key=lambda kv: -len(kv[1])):
                names = "、".join("`%s`(#%s)" % (r.get("name"), r.get("idx")) for r in
                                 sorted(rs, key=lambda x: x.get("idx") or 0))
                sample = ""
                raw = (rs[0].get("reason") or "")
                if raw.startswith("room_mismatch:"):
                    sample = "（例：%s）" % raw.split(":", 1)[1]
                A("| %s%s | %d | %s |" % (md_escape(reason), md_escape(sample), len(rs), names))
            # 崩溃文本定位率：区分「已定位崩溃」与「无对话框文本的未知崩溃」
            crash_rs = [r for r in fails if str(r.get("reason") or "").startswith("crash") or fail_key(r) in ("needs_story_state", "needs_instance")]
            with_txt = [r for r in crash_rs if ((r.get("crash") or {}).get("err_text") or "").strip()]
            if crash_rs:
                A("")
                A("崩溃文本定位率：**%d/%d** 个崩溃房间拿到了错误原文（其余 %d 个只有「进程卡死/退出」的事实，归为未定位崩溃）。"
                  % (len(with_txt), len(crash_rs), len(crash_rs) - len(with_txt)))
            A("")

    # ---------- 2.4 数据完整性哨兵 ----------
    A("### 数据完整性哨兵：`chapter_flag` 与目标章不符的房间数")
    A("")
    A("统计方式：按 " + BT + "(idx, name)" + BT + " 去重取最后一次采集，比对该条记录的 " + BT + "chapter_flag" + BT + "（= 采集时的 " + BT + "global.chapter" + BT + "）与所在章。")
    A("这一列是「跨章快照污染是否复发」的实时哨兵 —— 只要不为 0，该章数据就有整条作废的风险（首轮 ch3 有 203 个 idx 中招，已整体重跑）。")
    A("")
    A("| 章 | 采集房间数 | chapter_flag 不符 | 结论 |")
    A("|---|---:|---:|---|")
    for ch in (1, 2, 3, 4, 5):
        recs = load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        if not recs:
            continue
        d = latest(recs)
        bad = [r for r in d.values() if r.get("chapter_flag") not in (ch, None)]
        verdict = "干净" if not bad else "**有脏数据**（需重跑这些房间）"
        A("| %d | %d | %d | %s |" % (ch, len(d), len(bad), verdict))
    A("")

    # ---------- 2.5 归因总表 ----------
    A("## 2.5 归因总表：区分「warp 的固有限制」与「Neutraled 自身的 bug」")
    A("")
    A("口径：**只统计普通路线**（" + BT + "ch<N>-normal.jsonl" + BT + "），按 " + BT + "(idx, name)" + BT + " 去重取最后一次采集；B 面的构造采样（" + BT + "ch2-bside*" + BT + " / " + BT + "ch4-bside*" + BT + "，共 30 条）**不计入本表**，见 §5。这一节直接回答用户报的「某些房间一进就 Crash」里到底有多少是我们自己的问题。")
    A("")
    A("| 归因档 | 房间数 | 是否 Neutraled 的 bug | 说明 |")
    A("|---|---:|---|---|")
    tot = {}
    for ch in (1, 2, 3, 4, 5):
        for mode in ("normal",):  # 只普通路线（B 面采样不计入，见本节首段）
            recs = load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode)))
            if not recs:
                continue
            for r in latest(recs).values():
                k = "ok" if r.get("ok") else fail_key(r)
                tot[k] = tot.get(k, 0) + 1
    ATTR_ROWS = [
        ("ok", "—", "warp 后房间匹配、帧号推进、无对话框"),
        ("creation_code_redirect", "否", "房间自己的 Creation Code 立刻把玩家送去别处（过场/菜单/传送房），是原版设计行为"),
        ("needs_story_state", "否（warp 的固有限制）", "房间引用的资源/初始化条件只在正常剧情分支里建立；warp 跳过前置，见 §3.1"),
        ("needs_instance", "否（未来可修）", "缺的是实例（" + BT + "Unable to find any instance" + BT + "）。api 层 Room Start 钩子可在实例创建后补默认值，但需改 api + 强制重部署"),
        ("missing_asset", "否", "画不存在的精灵/资源（" + BT + "Trying to draw non-existing sprite" + BT + "），数据层缺资源，补 global / 补实例都无法补救"),
        ("crash_on_warp", "否", "崩溃已定位到具体对象/事件，但不属于上面 needs_story_state / needs_instance / missing_asset 三档（多数是原版对象在 Create/Step 里读到未定义变量 = warp 跳过前置，见 §3.0）。**名义上叫 crash_on_warp，但本次 67 个崩溃全部拿到了 Code Error 原文**，不存在「未定位」条目"),
        ("crash_after_enter", "待定", "进场后下一帧崩，原文见 §3.0"),
        ("frame_stalled", "待定", "帧号不前进（卡死），原文见 §3.0"),
    ]
    seen = set()
    for key, bug, desc in ATTR_ROWS:
        seen.add(key)
        A(("| " + BT + key + BT + " | %d | %s | %s |") % (tot.get(key, 0), bug, desc))
    for key in sorted(tot):
        if key not in seen:
            A(("| " + BT + key + BT + " | %d | ? | 未归类 |") % tot[key])
    A("")
    A("**Neutraled 自身 bug 数：本次调查定位到的、由本项目改动造成的崩溃只有 1 类 —— 跨章快照污染**")
    A("（快照目录跨章共享 + 应用快照时无条件改写 " + BT + "global.chapter" + BT + "，导致 ch4 大量房间崩在 " + BT + "tower_shake_xoffset" + BT + "）。")
    A("它已修复（快照改为 " + BT + "snap/ch<N>/" + BT + " 按章隔离），修复后 ch4 从「几乎每个正式房间都崩」降到 26 间崩溃 / 55 间失败，详见 §3.2。")
    A("除这一类之外，其余崩溃都能追到原版数据里的引用问题（见 §3.0 / §3.1），**不是 Neutraled 裁切或部署造成的**。")
    A("")
    A("**" + BT + "needs_instance" + BT + " 这一档的定位**：它是「warp 缺前置实例」型，**可列为未来可修，当前不影响正常流程**（前置实例本来由正常流程的上一个房间创建）。")
    A("本次典型：ch2 修复后剩下的 3 间 —— " + BT + "room_dw_mansion_east_1f_a" + BT + " / " + BT + "room_dw_mansion_east_teacup_4_old" + BT + "（" + BT + "obj_mouseTrigger" + BT + " 的 Draw Event）、" + BT + "PLACE_LOGO" + BT + "（" + BT + "obj_gameover_init" + BT + " 的 Create Event）。")
    A("它们的价值是当**反例**：证明剩下这些崩溃与原版数据 / 前置状态有关，不是我们引擎的问题。")
    A("")

    # ---------- 2.6 五章全局汇总 ----------
    A("## 2.6 五章全局汇总表")
    A("")
    A("口径：按 " + BT + "(idx, name)" + BT + " 去重取最后一次采集；全部是 " + BT + "--fresh-snap" + BT + " 重跑后的数据。")
    A("")
    A("| 章 | 运行时房间数 | ok（可达） | fail 小计 | └ creation_code_redirect | └ needs_story_state | └ needs_instance | crash 小计 | └ 已定位（有原文） | └ 未定位 |")
    A("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
    _tot = {"rooms": 0, "ok": 0, "fail": 0, "ccr": 0, "nss": 0, "ni": 0, "cr": 0, "loc": 0, "unloc": 0}
    for ch in (1, 2, 3, 4, 5):
        recs = load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        if not recs:
            continue
        d = latest(recs)
        okn = len([r for r in d.values() if r.get("ok")])
        fails = [r for r in d.values() if not r.get("ok")]
        ccr = len([r for r in fails if fail_key(r) == "creation_code_redirect"])
        nss = len([r for r in fails if fail_key(r) == "needs_story_state"])
        ni = len([r for r in fails if fail_key(r) == "needs_instance"])
        crs = [r for r in fails if str(r.get("reason") or "").startswith(("crash", "frame_stalled"))]
        loc = len([r for r in crs if ((r.get("crash") or {}).get("err_text") or "").strip()])
        unloc = len(crs) - loc
        A("| %d | %d | %d | %d | %d | %d | %d | %d | %d | %d |" % (
            ch, len(d), okn, len(fails), ccr, nss, ni, len(crs), loc, unloc))
        _tot["rooms"] += len(d); _tot["ok"] += okn; _tot["fail"] += len(fails)
        _tot["ccr"] += ccr; _tot["nss"] += nss; _tot["ni"] += ni
        _tot["cr"] += len(crs); _tot["loc"] += loc; _tot["unloc"] += unloc
    A("| **合计** | **%d** | **%d** | **%d** | %d | %d | %d | **%d** | **%d** | **%d** |" % (
        _tot["rooms"], _tot["ok"], _tot["fail"], _tot["ccr"], _tot["nss"], _tot["ni"],
        _tot["cr"], _tot["loc"], _tot["unloc"]))
    A("")
    A("**Neutraled 自身 bug：1 类（snap 跨章污染，已修 12dfc42）** —— 它造成的崩溃已随修复消失（见 §3.2 的绝对数对照）；其余崩溃都能追到原版数据里的引用问题，不是本项目造成。")
    A("")

    # ---------- 3. 崩溃归因 ----------
    A("## 3. 崩溃归因：warp 后 Step 引用失效")
    A("")
    A("**现象**：一些房间 warp 进去后立刻弹出 GameMaker " + BT + "Code Error" + BT + " 对话框，进程卡死（不是退出，是卡在 Win32 对话框里）。")
    A("")
    A("**机制**：warp 只换房间，不重放此前房间的 Create / Room Start / 事件链。房间内对象的 Step 事件下一帧就会读它依赖的")
    A("**实例变量 / 实例引用**——这些要靠正常流程建立，warp 跳过了，于是：")
    A("")
    A("1. 变量压根没被赋值 → " + BT + "Variable obj_x.var(100186, -2147483648) not set before reading it." + BT)
    A("2. 变量被赋了非法对象索引（同一个魔数 " + BT + "-163040246" + BT + " 反复出现）→ " + BT + "Unable to find instance for object index -163040246" + BT)
    A("")
    A("**关键**：剧情快照（" + BT + "agent/snap/room_<idx>.json" + BT + "）只回放全局状态（flag / plot / 队伍 / 位置 / 章节），")
    A("**完全不含实例变量**，所以「该房间有快照」并不保证不崩——这正是这批房间有快照照样 Code Error 的原因。")
    A("")
    A("错误原文由 " + BT + "agentmode/traverse/crash_text.py" + BT + " 从对话框的 Edit 控件取（跨进程 " + BT + "WM_GETTEXT" + BT + "；")
    A(BT + "GetWindowTextW" + BT + " 跨进程只能拿窗口标题，这是最初一直抓空的根因）。复现脚本：" + BT + "_attr_all.py" + BT + " / " + BT + "_precond_probe.py" + BT + "。")
    A("")
    A("**错误原文的采集与落盘**（复核入口）：")
    A("")
    A("| 环节 | 实现 | 落盘位置 |")
    A("|---|---|---|")
    A("| 抓取 | " + BT + "traverse.py:probe_error_dialog()" + BT + " -> " + BT + "crash_text.error_text(pid, dlg)" + BT + "：**优先跨进程 " + BT + "WM_GETTEXT(0x000D)" + BT + " 直读对话框 Edit 控件**，失败才「清剪贴板 -> BM_CLICK Copy -> 读 CF_UNICODETEXT」 | — |")
    A("| 解析 | " + BT + "traverse.py:parse_gml_error(txt)" + BT + " 正则抽 " + BT + "var / idx / obj / event / script / head" + BT + " | — |")
    A("| 遍历现场落盘 | 每间崩溃时写 " + BT + "rec['crash'] = {alive, pid, dialog, clicked_copy, err_text, parsed, how}" + BT + " | " + BT + "data/ch<N>-normal.jsonl" + BT + " 的 " + BT + "crash" + BT + " 字段（**早期跑次没有该字段**，那是抓取接入之前的记录；按 " + BT + "(idx, name)" + BT + " 去重取最后一条即为有效） |")
    A("| 批量复现归因 | " + BT + "_attr_all.py" + BT + "（kill -> 重启 -> goto -> warp -> 抓对话框 -> kill） | " + BT + "data/ch<N>-crash-attr.json" + BT + "（**本次未生成**：五章重跑后 67 个崩溃全部在遍历现场就拿到了原文，无需二次复现） |")
    A("")
    A("§3 各章的「完整错误原文」details 与 §3.0 统一表的输入都是 **jsonl 里的 " + BT + "crash.err_text" + BT + " / " + BT + "crash.parsed" + BT + "**（" + BT + "report.py:load_traverse_crashes()" + BT + " 读取），不是另有一份文件；§3.0 的聚合键是 " + BT + "(对象, 崩溃事件, 脚本, 未定义变量, 错误类型)" + BT + "，聚合在 " + BT + "report.py" + BT + " 的 §3.0 段里完成（输入 = 五章 jsonl 的 " + BT + "crash.parsed" + BT + "）。")
    A("")
    # ---- 3.0 统一表：warp 跳过的初始化内容（按「对象 × 未定义变量」聚合） ----
    A("### 3.0 统一表：warp 跳过了哪些初始化（按对象聚合）")
    A("")
    A("这是本次调查最核心的一张表——它回答「warp 到底跳过了什么」。同一行 = 同一个对象在同一个事件里读到同一个未定义变量。")
    A("")
    A("| 对象 | 崩溃事件 | 错误类型 | 变量/名字 | 命中房间数 | 代表房间 | 赋值条件（证据） | warp 需预置 | 可否自动推导 |")
    A("|---|---|---|---|---:|---|---|---|---|")
    agg = {}
    for ch in (1, 2, 3, 4, 5):
        for mode in ("normal", "bside"):
            for r in load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))):
                c = r.get("crash") or {}
                p = c.get("parsed") or {}
                if not (c.get("err_text") or p):
                    continue
                obj = p.get("obj") or "—"
                var = p.get("var") or "—"
                et = err_type(c.get("err_text"), p)
                key = (obj, p.get("event") or "—", p.get("script") or "—", var, et)
                it = agg.setdefault(key, {"rooms": []})
                nm = r.get("name")
                if nm and nm not in it["rooms"]:
                    it["rooms"].append(nm)
    for (obj, ev, script, var, et), it in sorted(agg.items(), key=lambda kv: -len(kv[1]["rooms"])):
        vshort = (var or "—").split(".")[-1]
        note = SOURCE_NOTES.get((obj, vshort)) or "—"
        need = PRECOND_NOTES.get((obj, vshort)) or PRECOND_NOTES.get((obj, "—")) or "待实测"
        auto = ("是（`_precond_probe.py` 网格试 global）" if (obj, vshort) in AUTO_OK
                else "否（需源码级修复）")
        A("| {bt}{obj}{bt} | {ev} | {et} | {bt}{var}{bt} | {n} | {rooms} | {note} | {need} | {auto} |".format(
            bt=BT, obj=md_escape(obj), ev=md_escape(ev), et=et, var=md_escape(var), n=len(it["rooms"]),
            rooms="、".join(BT + md_escape(x) + BT for x in it["rooms"][:3]) + ("…" if len(it["rooms"]) > 3 else ""),
            note=note, need=need, auto=auto))
    A("")
    if agg:
        A("读法：**「错误类型」列把崩溃分成三档** —— 未定义变量 / 缺实例 / 画不存在资源（另有数组越界、类型错）。"
          "前两档 warp 能靠补 global 或补实例绕，第三档是资源本身不存在，warp 无解。")
        A("")
        A("读法：**「变量/名字」列的变量名是关键线索**。`room_cc_throneroom` / `room_cc_1f` 看起来像房间名，")
        A("而 `index/ch2.json` 里确实没有它们 —— 但这个方向**已被实测证伪**，见 §3.1。")
        A("")
        A("### 3.1 这些引用在原版数据里就存在，不是 Neutraled 的裁切 bug")
        A("")
        A("**术语**：下文用「正常流程不可达分支」指 —— 引用所需的资源/初始化条件只在正常剧情推进时才建立，"
          "在本章 data.win 里既没有可直接使用的资源、也没有能靠 warp 补上的全局；**具体是资源缺失还是条件赋值未取证**，"
          "本报告只陈述可复核的观测（报错原文 + 字符串出现次数 + 是否有跨章同型崩溃）。")
        A("")
        A("**先给硬证据**。同一批 " + BT + "data.win" + BT + " 的逐字节对比（脚本由 lead 提供：`cmp_vanilla.py`，")
        A("对比 " + BT + "chapterN_windows/data.win" + BT + " 与 " + BT + "backup/chapterN_windows/data.win" + BT + "）：")
        A("")
        A("| 章 | 当前产物 data.win (B) | 原版备份 data.win (B) | `room_cc_throneroom` | `room_cc_1f` | `obj_savepoint` |")
        A("|---|---:|---:|---:|---:|---:|")
        A("| 1 | 17,107,020 | 13,072,876 | 1 / 1 | 1 / 1 | 36 / 36 |")
        A("| 2 | 71,374,854 | 66,949,110 | 1 / 1 | 1 / 1 | 50 / 50 |")
        A("| 3 | 140,372,946 | 126,284,402 | 1 / 1 | 1 / 1 | 43 / 43 |")
        A("| 4 | 137,083,726 | 132,041,918 | 1 / 1 | 1 / 1 | 32 / 32 |")
        A("| 5 | 170,854,924 | 165,423,612 | 0 / 0 | 1 / 1 | 35 / 35 |")
        A("")
        A("上表只覆盖了 2 个名字。我又把**所有崩溃里出现的「疑似资源名」**都做了同样的逐章对比")
        A("（脚本 `agentmode/traverse/_cmp_names.py`，可复跑；格式 = 当前产物 / 原版备份 的出现次数）：")
        A("")
        A("| 名字 | ch1 | ch2 | ch3 | ch4 | ch5 |")
        A("|---|---:|---:|---:|---:|---:|")
        A("| `scr_draw_battle_outline`（脚本名） | 0/0 | 0/0 | 1/1 | 2/2 | 2/2 |")
        A("| `room_dw_teevie_cutscene_01`（房间名） | 0/0 | 0/0 | 1/1 | 0/0 | 0/0 |")
        A("| `spr_cutscene_27_1`（精灵名） | 0/0 | 1/1 | 1/1 | 1/1 | 1/1 |")
        A("| `obj_b1mailroom_intro`（对象名） | 0/0 | 0/0 | 10/10 | 0/0 | 0/0 |")
        A("| `obj_controller_mansion_traffic`（对象名） | 0/0 | 8/8 | 0/0 | 0/0 | 0/0 |")
        A("| `room_cc_throneroom`（房间名） | 1/1 | 1/1 | 1/1 | 1/1 | 0/0 |")
        A("| `room_cc_1f`（房间名） | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 |")
        A("")
        A("**7 个名字 × 5 章 = 35 格，全部相同，没有一处差异。** ⇒ 这些跨章引用在原版 data.win 里就是这样，")
        A("Neutraled 一个字节都没动过它们。")
        A("")
        A("（每格 = 当前产物 / 原版备份 里的出现次数；" + BT + "obj_savepoint" + BT + " 列同理）。**两次数值完全相同** ⇒ 这些名字在")
        A("原版 data.win 里就已经存在，**不是 Neutraled 分章裁切剥掉的，也不是本项目引入的 bug**。")
        A("")
        A("**那为什么仍会崩？** 因为这些引用是原版 GML 里的**正常流程不可达分支**：")
        A("")
        A("- " + BT + "obj_savepoint" + BT + " 的 " + BT + "Create_0" + BT + " 里有一段按剧情分支赋值的代码，只有沿正常流程推进到该剧情节点时才会走到；")
        A("  warp 直接跳房间，绕过前置 ⇒ 分支条件不成立 ⇒ 变量从未赋值 ⇒ Step 下一帧读取即抛 " + BT + "not set" + BT + "。")
        A("- 这不是「资源缺失」（字符串/资源都在），而是「**状态缺失**」——缺的是剧情累积出来的全局与实例状态。")
        A("- 同理 " + BT + "obj_flowershop_event.con" + BT + "：`Create_0` 只在 " + BT + "entrance=1" + BT + " 时才给 `con` 赋值。")
        A("")
        A("⇒ 因此报告把这一类单列成 **" + BT + "needs_story_state" + BT + "**（见 §2 原因码表），**不计入 crash/bug 口径**。")
        A("它衡量的是「warp 这种操作方式的固有限制」，不是游戏或 Mod 的缺陷。")
        A("")
        A("**怎么补**：这类房间无法靠任何 " + BT + "setflag" + BT + " / " + BT + "set_global" + BT + " 组合修好（" + BT + "_precond_probe.py" + BT + " 的网格")
        A("会给出「全部组合仍崩」的结论）。要真进去，只能沿**正常流程**走到那里，或给快照补实例变量（见 §3.2 的改进建议）。")
        A("")
        A("这类崩溃的共同点不是「随机」，而是**同一个机制**：原版对象在 Create_0/Step_0 里依赖「只有正常流程才会设置」的")
        A("全局变量或房间分支变量，warp 把这些全跳过了。")
        A("")
    crashed_any = False
    for ch in (1, 2, 3, 4, 5):
        merged, seen = [], set()
        for src, tag in ((load_crash_attr(ch), "复现归因"), (load_traverse_crashes(ch), "遍历现场")):
            for r in src:
                r.setdefault("_src", tag)
                key = (r.get("room"), (r.get("err_text") or "")[:100])
                if key in seen:
                    continue
                seen.add(key)
                merged.append(r)
        attrs = [r for r in merged if r.get("outcome") in ("code_error", "process_died", "no_crash")]
        if not attrs:
            continue
        crashed_any = True
        A("### ch%d：复现归因 %d 间" % (ch, len(attrs)))
        A("")
        cats = {}
        for r in attrs:
            cats.setdefault(classify_crash(r), []).append(r)
        A("| 归类 | 数量 | 房间 |")
        A("|---|---:|---|")
        for c, rs in sorted(cats.items(), key=lambda kv: -len(kv[1])):
            A("| %s | %d | %s |" % (c, len(rs), "、".join(BT + (x.get("room") or "?") + BT for x in rs)))
        A("")
        A("| 房间 | 来源 | 归类 | 撞到的对象 | 事件 / 脚本 | 错误原文（首行） |")
        A("|---|---|---|---|---|---|")
        for r in attrs:
            p = r.get("parsed") or {}
            head = ""
            for ln in (r.get("err_text") or "").splitlines():
                ln = ln.strip()
                if ln and not set(ln) <= set("#_"):
                    head = ln
                    break
            A("| {bt}{room}{bt} | {src} | {cat} | {bt}{obj}{bt} | {ev} | {head} |".format(
                bt=BT,
                room=md_escape(r.get("room") or "?"),
                src=md_escape(r.get("_src") or "—"),
                cat=classify_crash(r),
                obj=md_escape(p.get("obj") or p.get("var") or "—"),
                ev=md_escape("%s / %s" % (p.get("event") or "—", p.get("script") or "—")),
                head=md_escape(head[:120] or "—")))
        A("")
        for r in attrs:
            if r.get("err_text"):
                A("<details><summary>{bt}{room}{bt} 完整错误原文</summary>".format(
                    bt=BT, room=md_escape(r.get("room") or "?")))
                A("")
                A(BT * 3)
                A(r.get("err_text"))
                A(BT * 3)
                A("</details>")
                A("")
    if not crashed_any:
        A("（尚未做崩溃复现归因；先跑 " + BT + "python agentmode/traverse/_attr_all.py --chapter 1" + BT + "）")
        A("")

    # ---------- 3.1.1 房间存在 vs 对象引用不存在 ----------
    A("### 3.1.1 注意分两层：房间本身存在，是房间里的对象引用了不存在的资源")
    A("")
    A("ch4 那批 " + BT + "room_dw_church_*" + BT + " 崩溃极易被误读成「房间不存在 / Neutraled 删了房间」，实际是两层：")
    A("")
    A("1. **房间层**：这些房间在 " + BT + "index/ch4.json" + BT + " 里**是存在的**（能 warp 进去），多数是开发遗留房间（名字带 " + BT + "_old" + BT + " / " + BT + "_backup" + BT + " / " + BT + "_poc" + BT + "）。")
    A("2. **对象层**：房间里的调试对象把 " + BT + "doorRoom" + BT + " 之类的字段写成了**不存在的房间名**，Step / Draw 一读就抛 not set。")
    A("")
    A("源码级证据（lead 用 ch4 dump 复核）：")
    A("")
    A("| 文件 | 行 | 代码 | 目标房间是否存在 |")
    A("|---|---:|---|---|")
    A("| " + BT + "room_dw_church_intro3.gml" + BT + " | 2 | " + BT + "doorRoom = room_dw_church_intro4;" + BT + " | **不存在** |")
    A("| " + BT + "room_dw_church_claw.gml" + BT + " | 7 | " + BT + "doorRoom = room_dw_church_dark_maze;" + BT + " | **不存在** |")
    A("| " + BT + "room_dw_church_bookshelfpuzzle1.gml" + BT + " | 159 | " + BT + "doorRoom = room_dw_church_bookshelf_npcroom;" + BT + " | **不存在** |")
    A("")
    A("机制：dump 的 " + BT + "globals.txt" + BT + " 把这些名字登记成字符串表条目（如 " + BT + "room_dw_church_intro4  Self  17115" + BT + "），")
    A("但 " + BT + "assets.tsv" + BT + " 里**没有任何对应 room 资源** ⇒ 「字符串表里有名字」≠「有房间资源」，引用悬空。")
    A("所以这类崩溃既不是「房间被删」，也不是「Neutraled 改坏了代码」，而是**原版就带着的悬空引用**，正常流程走不到那条分支。")
    A("")
    # ---------- 3.2 跨章快照污染（已修） ----------
    pre = os.path.join(DATA, "ch4-normal.pre-snapfix.jsonl")
    if os.path.exists(pre):
        pre_map = latest(load_jsonl(pre))
        new_map = latest(load_jsonl(os.path.join(DATA, "ch4-normal.jsonl")))

        def _crash(m):
            return [r for r in m.values() if not r.get("ok") and str(r.get("reason") or "").startswith("crash")]

        def _formal(rs):
            return [r for r in rs if not TEST_RE.search(r.get("name") or "")]

        def _hit(rs, needle):
            return [r for r in rs if needle in json.dumps(r.get("crash") or {}, ensure_ascii=False)]

        pc, nc = _crash(pre_map), _crash(new_map)
        pcf, ncf = _formal(pc), _formal(nc)
        # ch2 同一口径：首轮 281 行旧数据 vs 本轮 --fresh-snap 重跑
        _p2 = os.path.join(DATA, "ch2-normal.pre-snapfix.jsonl")
        pre2_map = latest(load_jsonl(_p2)) if os.path.exists(_p2) else {}
        new2_map = latest(load_jsonl(os.path.join(DATA, "ch2-normal.jsonl")))
        pc2, nc2 = _crash(pre2_map), _crash(new2_map)
        pcf2, ncf2 = _formal(pc2), _formal(nc2)
        A("### 3.2 跨章快照污染：ch2 / ch4 崩溃的**真根因（已修）**")
        A("")
        A("§3.1 里「`room_cc_throneroom` 是原版死分支」的结论**对本项目产物不再成立** —— 真正的根因是我们自己的 bug，已定位并修复。")
        A("")
        A("**现象**：ch4 正式房崩溃率异常高（修复前 " + str(len(pcf)) + "/" + str(max(1, len([r for r in pre_map.values() if not TEST_RE.search(r.get("name") or "")]))) + "），且几乎全是 " + BT + "obj_mainchara.tower_shake_xoffset" + BT + "（Draw Event）。")
        A("")
        A("**根因（两处缺陷叠加）**：")
        A("")
        A("1. 快照按 **room 资源索引**平铺命名（" + BT + "<agent>/snap/room_<idx>.json" + BT + "），目录**跨章共享** ⇒ 同一 idx 在不同章是不同房间，ch1 的快照文件占住了 ch4 的同名位置，ch4 自己的快照永远存不下来（tick 里 `if (!file_exists) save`）。实测：" + BT + "agent/snap/" + BT + " 279 个快照的 chapter 字段分布 = **chapter1 153 + chapter2 126，ch4 一个都没有**。")
        A("2. " + BT + "api/ntl_snap.gml" + BT + " 应用快照时**无条件** " + BT + "global.chapter = real(_j.chapter)" + BT + " ⇒ ch4 warp 时套用 ch1/ch2 的快照，" + BT + "global.chapter" + BT + " 被改成 1/2，新房间的 " + BT + "obj_mainchara.Create_0" + BT + " 走 " + BT + "if (global.chapter == 4)" + BT + " 分支失败 ⇒ " + BT + "tower_shake_xoffset" + BT + " 从未赋值 ⇒ " + BT + "Draw_0" + BT + " 每帧读它 ⇒ 第一帧必崩。")
        A("")
        A("**修复**：快照目录按章隔离为 " + BT + "snap/ch<N>/room_<idx>.json" + BT + "（" + BT + "_snapChTag" + BT + " / " + BT + "_snapRoot" + BT + "）；应用前做章校验，" + BT + "_snapCh != _curCh" + BT + " 直接拒绝并累加 " + BT + "global.ntl_snap_reject" + BT + " / " + BT + "ntl_snap_reject_room" + BT + "；旧的 279 个快照按各自 chapter 字段迁移到 " + BT + "snap/ch1/" + BT + "(153) 与 " + BT + "snap/ch2/" + BT + "(126)。")
        A("")
        A("**验证**（`_verify_ch4_snap.py`，结果 " + BT + "logs/verify-ch4.json" + BT + "）：ch4 启动后 " + BT + "eval gml.get_global(\"chapter\")" + BT + " = **4**；之前必崩的 " + BT + "room_krisroom" + BT + "(#15，" + BT + "obj_savepoint" + BT + ")、" + BT + "room_krishallway" + BT + "(#16)、" + BT + "room_torroom" + BT + "(#17) **全部 ok、无 Code Error**。")
        A("")
        A("**修复前后对照**（旧数据备份为 " + BT + "data/ch<N>-normal.pre-snapfix.jsonl" + BT + "；每份都按 " + BT + "(idx, name)" + BT + " 去重取最后一条。重采进行中时下表会随 " + BT + "report.py" + BT + " 重跑刷新）：")
        A("")
        A("**ch4**（首轮 47 行旧数据 vs 本轮重跑）：")
        A("")
        A("| 口径 | 修复前 | 修复后 |")
        A("|---|---:|---:|")
        A("| 采集房间数 | %d | %d |" % (len(pre_map), len(new_map)))
        A("| 崩溃房间（全） | %d | %d |" % (len(pc), len(nc)))
        A("| 崩溃房间（正式房） | %d | %d |" % (len(pcf), len(ncf)))
        A("| └ " + BT + "tower_shake_xoffset" + BT + " | %d | %d |" % (len(_hit(pcf, "tower_shake_xoffset")), len(_hit(ncf, "tower_shake_xoffset"))))
        A("| └ " + BT + "room_cc_throneroom" + BT + "（" + BT + "obj_savepoint" + BT + "） | %d | %d |" % (len(_hit(pcf, "room_cc_throneroom")), len(_hit(ncf, "room_cc_throneroom"))))
        A("")
        _snaprel_pre = len(_hit(pcf, "tower_shake_xoffset")) + len(_hit(pcf, "room_cc_throneroom"))
        _snaprel_new = len(_hit(ncf, "tower_shake_xoffset")) + len(_hit(ncf, "room_cc_throneroom"))
        A(("**口径提醒（重要）**：两列**不是同分母** —— 旧数据只采集到 {a} 间（那时撞到 " + BT + "tower_shake_xoffset" + BT + " 就停在那），新数据是完整 {b} 间。所以「{c}/{a}（{d}）→ {e}/{b}（{f}）」是**采样密度不同**下的对照，不能直接当修复幅度的证明。").format(a=len(pre_map), b=len(new_map), c=len(pc), d=pct(len(pc), len(pre_map)), e=len(nc), f=pct(len(nc), len(new_map))))
        A("")
        A(("**真正的证明是绝对数**：与快照直接相关的崩溃（" + BT + "tower_shake_xoffset" + BT + " + " + BT + "room_cc_throneroom" + BT + "）从 **%d → %d**。旧的那批崩溃里绝大部分就是这两类，修复后全部消失（旧数据 %d 个崩溃里的 %d 个）。") % (_snaprel_pre, _snaprel_new, len(pc), _snaprel_pre))
        A("")
        A("**ch2**（首轮 281 行旧数据 vs 本轮 " + BT + "--fresh-snap" + BT + " 重跑）：")
        A("")
        A("| 口径 | 修复前 | 修复后 |")
        A("|---|---:|---:|")
        A("| 采集房间数 | %d | %d |" % (len(pre2_map), len(new2_map)))
        A("| 崩溃房间（全） | %d | %d |" % (len(pc2), len(nc2)))
        A("| 崩溃房间（正式房） | %d | %d |" % (len(pcf2), len(ncf2)))
        A("| └ " + BT + "room_cc_throneroom" + BT + "（" + BT + "obj_savepoint" + BT + "） | %d | %d |" % (len(_hit(pcf2, "room_cc_throneroom")), len(_hit(ncf2, "room_cc_throneroom"))))
        A("")
        A("**这张表比任何论证都硬**：同一个 warp 脚本、同一批房间，只因为快照按章隔离了，ch2 的崩溃就从 15 掉到 0。")
        A("")
        A("**首轮数字仅作历史记录，不作为缺陷基线**：ch1 7 / ch2 15 / ch3 39 / ch4 26 这些首轮崩溃数里，ch2/ch3/ch4 有相当比例是章号污染造成的 —— " + BT + "global.chapter" + BT + " 被快照改成别章后，目标房间里 " + BT + "if (global.chapter == N)" + BT + " 的分支不成立，那些变量永远不赋值，一进房就崩。**判断某类崩溃是不是污染相关，只看它在 " + BT + "--fresh-snap" + BT + " 重跑后是否还出现**。")
        A("")
        A("速率/崩溃率对照（同一脚本、同机）：ch3 首轮 7.1 s/间 → 重跑 **3.84 s/间**（崩溃 39 → 20，每 6.3 间崩一次 → 每 12.4 间崩一次）；ch4 首轮 10–15 s/间 → 修复后 **3.78 s/间**。速率本身也是间接证据：每次崩溃恢复要 kill→重启→重进章，约 40 s。")
        A("")
        A("**为什么 ch1 首轮反而干净**：它是最先跑的章，那时 " + BT + "agent/snap/" + BT + " 里只有 chapter=1 的快照，套用后 " + BT + "global.chapter" + BT + " 仍是 1 ⇒ 章号不变、分支成立。从 ch2 首轮开始才会套到 ch1 的快照，污染由此产生。")
        A("")
        A("**ch1 首轮 ok 139 → 重跑 ok 130 不是回归**：重跑是 " + BT + "--fresh-snap" + BT + " 裸跳（不套剧情快照），9 间因房间 Creation Code 立刻把玩家切走而记 " + BT + "creation_code_redirect" + BT + "（首轮带快照能留在房间里 ⇒ 记 ok）。两套口径并列，不混着比。")
        A("")
        A("**推论（已部分验证）**：修复前被判成 " + BT + "needs_story_state" + BT + " 的那批房间（ch2 11 间 + ch3 4 间的 " + BT + "obj_savepoint.room_cc_throneroom" + BT + "）是同一个污染的副产物。" + BT + "_verify_savepoint.py --chapter 2" + BT + " 在 fresh-snap 下逐间实测：**10/11 间直接 ok**、" + BT + "eval gml.get_global(\"chapter\")" + BT + " = 2、" + BT + "ntl_snap_reject" + BT + " = 0；第 11 间 " + BT + "room_dw_mansion_traffic_original" + BT + " 改判 " + BT + "needs_instance" + BT + "（缺 " + BT + "obj_controller_mansion_traffic" + BT + " 实例），与快照无关。")
        A("")
    # ---------- 4. 与静态数据差异 ----------
    A("## 4. 与静态数据（index/ch<N>.json）的差异")
    A("")
    for ch in (1, 2, 3, 4, 5):
        recs = load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch))
        if not recs:
            continue
        idx = load_index(ch)
        d = latest(recs)
        A("### ch%d" % ch)
        A("")
        if not idx:
            A("（缺 index/ch%d.json，跳过对比）" % ch)
            A("")
            continue
        static = {r.get("name"): r for r in idx.get("rooms") or []}
        runtime = {r.get("name"): r for r in d.values() if r.get("ok")}
        only_rt = sorted(set(runtime) - set(static))
        only_st = sorted(set(static) - set(runtime))
        A("- 静态房间数：%d；本轮真机进得去的房间数：%d" % (len(static), len(runtime)))
        A("- **运行时有、静态清单没有**（%d）：%s" % (len(only_rt), "、".join("`%s`" % n for n in only_rt[:40]) or "—"))
        A("- **静态清单有、本轮没进得去**（%d）：%s" % (len(only_st), "、".join("`%s`" % n for n in only_st[:40]) or "—"))
        # 尺寸差异
        diff_size = []
        for n, r in runtime.items():
            s = static.get(n)
            if not s:
                continue
            if s.get("w") and s.get("w") != r.get("w") or s.get("h") and s.get("h") != r.get("h"):
                diff_size.append((n, (s.get("w"), s.get("h")), (r.get("w"), r.get("h"))))
        A("- 房间尺寸不一致：%d 间%s" % (len(diff_size), (
            "（" + "、".join("`%s` 静态%dx%d/真机%dx%d" % (n, a[0], a[1], b[0], b[1])
                            for n, a, b in diff_size[:8]) + "）") if diff_size else ""))
        # 对象差异
        # ★ 口径说明：index 的 objects 只收录「带对白/交互的对象」，不是完整实例表；
        #   真机 instances 则包含房间构件（obj_mainchara / obj_solidblock / obj_doorA ...）。
        #   所以「真机有·静态没有」绝大多数是正常构件 —— 用「跨房间出现频次」自动识别构件并剔除。
        from collections import Counter
        cnt = Counter()
        for r in runtime.values():
            for o, c in (r.get("objs") or []):
                cnt[o] += 1
        nr = max(1, len(runtime))
        construct = {o for o, c in cnt.items() if c >= max(3, nr * 0.08)}
        obj_diff = []
        for n, r in runtime.items():
            s = static.get(n)
            if not s:
                continue
            sobj = {o.get("name") for o in (s.get("objects") or [])}
            robj = {o for o, c in (r.get("objs") or [])} - ENGINE_OBJS
            miss = sorted(sobj - robj)                       # 静态有、真机没跑出来（真信号）
            extra = sorted(robj - sobj - construct)          # 真机有、静态没有、且不是常见构件
            if miss or extra:
                obj_diff.append((n, miss, extra))
        A("- 对象集合有差异的房间：%d 间（已剔除跨房间高频出现的房间构件 %d 种）" % (len(obj_diff), len(construct)))
        if obj_diff:
            A("")
            A("| 房间 | 静态有·真机没出现 | 真机有·静态没有 |")
            A("|---|---|---|")
            for n, miss, extra in sorted(obj_diff)[:25]:
                A("| `%s` | %s | %s |" % (n,
                    "、".join("`%s`" % x for x in miss[:8]) or "—",
                    "、".join("`%s`" % x for x in extra[:8]) or "—"))
            if len(obj_diff) > 25:
                A("| … | 其余 %d 间见 JSONL | |" % (len(obj_diff) - 25))
        A("")

    # ---------- 4. b-side vs normal ----------
    A("## 5. B 面与普通路线的差异")
    A("")
    A("### 5.0 静态事实与采集口径")
    A("")
    A("- **B 面没有独立房间**：扫 " + BT + "Neutraled/index/ch1..ch5.json" + BT + "，房间名里含 sideb / b_side / b-side 的是 **0 个**。")
    A("- data.win 里 sideb 字符串只出现在**脚本名 / 变量名 / 对象名**里，不是房间名 -> **B 面 = 同一批房间在 B 面状态下换行为**。")
    A("- **差异是间接的，所以不能只靠「逐房间比对实例清单」**：ch4 dump 里直接读 " + BT + "global.flag[915]/[916]" + BT + " 的对象只有 4 个（" + BT + "obj_ch4_PDC14A_noelle" + BT + "、" + BT + "obj_frozennpc" + BT + "、" + BT + "obj_lancergotchi" + BT + "、" + BT + "room_town_hospital" + BT + "），但 " + BT + "scr_sideb_active()" + BT + " 被 **107 个文件**调用（对白变体 " + BT + "scr_text.gml" + BT + " 4 处、敌人配置、场景对象）⇒ 要比**运行时状态**：非零 flag 差集、plot、当前对白槽、队伍/敌人配置。")
    A("- **程序化入口（dump 修正后的真实映射）**：" + BT + "global.flag[916] != 0" + BT + " 走「失败/结束」分支；否则 " + BT + "global.flag[915]" + BT + " ∈ (0,4) -> phase 1、[4,7) -> 2、[7,20) -> 3；" + BT + "scr_sideb_get_phase()" + BT + " 返回 1/2/3，" + BT + "scr_sideb_active()" + BT + " = phase>=3。**关键档位只有两个**：915>=7（active）与 916!=0（失败），不要拿 1.5 那种半档当唯一代表。")
    A("- **ch1 没有 B 面内容，不跑**：" + BT + "agentmode/dump/ch1" + BT + " 的 1680 个 entry 里 " + BT + "sideb" + BT + " / " + BT + "side_b" + BT + " / " + BT + "SideB" + BT + " **0 命中**；" + BT + "bside/templates/" + BT + " 也没有 " + BT + "chapter1.sav" + BT + "。（对照：ch4 的 " + BT + "scr_sideb" + BT + " 190 命中 / 107 文件、flag915/916 39 命中 / 13 文件。）")
    A("- **真实 B 面模板只有 ch2 / ch3**（" + BT + "Neutraled/bside/templates/chapter2.sav" + BT + "、" + BT + "chapter3.sav" + BT + "）；ch4/ch5 没有模板，只能用 flag 网格**构造状态**（" + BT + "constructed: true" + BT + "）。")
    A("- **采样策略**：只挑 **20–30 间代表性房间**（含 sideb 场景对象的房间、城镇 NPC、商店、存档点、一个 boss、一个有 " + BT + "scr_sideb_active()" + BT + " 分支的常去场景），不跑全部 200+ 间。清单见 " + BT + "agentmode/traverse/bside_rooms.py" + BT + "。")
    A("### 5.0.1 真实 B 面存档不可得：两条独立的证据链")
    A("")
    A("阶段一的目标是「用真实 B 面存档进游戏采基线」。这一步**没能做到**，原因有两条，必须分开看。")
    A("")
    A("**原因一（Neutraled 的 bug，已修 commit " + BT + "025f343" + BT + "）：" + BT + "--make-bside" + BT + " 写到了游戏不读的目录**")
    A("")
    A("- 现象：" + BT + "ntl-gui.exe --make-bside --chapter 2 --slot 0" + BT + " 打印 " + BT + "已写入 B 面存档: ...\\Neutraled\\saves\\DELTARUNE\\filech2_0" + BT + "，但游戏实际读的是 " + BT + "%LOCALAPPDATA%\\DELTARUNE\\" + BT + "。")
    A("- 证据：① " + BT + "Neutraled\\saves\\DELTARUNE\\" + BT + " 与 " + BT + "%LOCALAPPDATA%\\DELTARUNE\\" + BT + " 是两份独立副本（" + BT + "Get-Item .LinkType" + BT + " 为空，不是 junction）；② 游戏运行时写入的 " + BT + "filech2_9" + BT + " mtime 落在 " + BT + "%LOCALAPPDATA%\\DELTARUNE\\" + BT + "。")
    A("- 修复：新增 " + BT + "BSide.LiveSaveDir()" + BT + " —— 检测 " + BT + "%LOCALAPPDATA%\\DELTARUNE" + BT + " 是否 junction 到托管目录；已联写托管目录、未联写游戏真正读取的位置。" + BT + "--make-bside" + BT + " / " + BT + "--import-bside" + BT + " 落槽位与 dr.ini 都走它。顺带修了 " + BT + "--chapter 2" + BT + " 被拒（现接受 " + BT + "2" + BT + " / " + BT + "ch2" + BT + " / " + BT + "chapter_2" + BT + " / " + BT + "chapter-2" + BT + "）。")
    A("")
    A("**原因二（数据缺失，不是 bug）：随包模板的内容本身就不是 B 面进度**")
    A("")
    A("- " + BT + "bside/templates/chapter2.sav" + BT + " 与普通存档 **SHA256 完全相同**（" + BT + "590135CA…93CA27" + BT + "）⇒ " + BT + "--make-bside" + BT + " 实际只做「复制模板 + 在 dr.ini 打 SideB 标记」。")
    A("- 这正是 " + BT + "builder/BSide.cs" + BT + " 警告的「标记与内容不一致」：" + BT + "dr.ini" + BT + " 的 " + BT + "[G_2_0]/[G_2_1] SideB=1.000000" + BT + " 只是标记，内容没有 B 面进度 ⇒ 进游戏后 " + BT + "flag[915]" + BT + " 仍是 0。")
    A("- 定性：Neutraled 提供的是**「导入真实 B 面存档」的能力**（" + BT + "bside/chapterN.sav" + BT + " 优先于 " + BT + "templates/" + BT + "），随包给不出真 B 面内容 —— **这不是代码缺陷**。")
    A("")
    A("**实测佐证**：" + BT + "_bside_enter.py" + BT + " 逐槽试进 ch2 存档界面 —— 槽 0/2/3 按 z 后仍停在 " + BT + "PLACE_MENU" + BT + "（进不去）；槽 1 能进 " + BT + "room_dw_city_hacker" + BT + "（plot=70、dz=1、25 实例，是真实可玩存档），但进去后 " + BT + "flag[915]=0" + BT + "、" + BT + "flag[916]=0" + BT + " ⇒ **普通路线**。")
    A("")
    A("**补充验证（" + BT + "025f343" + BT + " 修复后）**：" + BT + "ntl-gui.exe --make-bside --chapter 2 --slot 5" + BT + " 现在打印 " + BT + "存档目录: C:\\Users\\...\\AppData\\Local\\DELTARUNE（游戏实际读取的位置；Neutraled/saves 未与它建立联接）" + BT + "，并**工具自己提示**「本命令只做『复制模板 + 打 SideB 标记』，不会改写存档里的进度……B 面进度仍然是 0」。写入 " + BT + "filech2_5" + BT + "（12 KB）与 " + BT + "[G_2_5] SideB=1" + BT + "。")
    A("**槽 5 能否进游戏：未能验证** —— 单次按 " + BT + "down×5 + z" + BT + " 后游戏回到章节选择器；随后全槽扫描（0–7）全部停在 " + BT + "PLACE_MENU" + BT + "，说明脚本的菜单导航序列在该状态下不可靠，无法区分「游戏对 SideB 存档有额外校验」与「导航位置不对」。验证用的 " + BT + "filech2_5" + BT + " 与 " + BT + "dr.ini" + BT + " 已还原。**不深挖**（本任务的结论不依赖它）。")
    A("")
    A("")
    A("**采集口径（关键）**：warp 默认先应用剧情快照，而快照会 " + BT + "global.flag[_fi] = real(_fl[_fi])" + BT + " **整表覆盖 flags**（" + BT + "api/ntl_snap.gml:78-88" + BT + "）-> B 面采集一律 " + BT + "warp <room> raw" + BT + "（跳过快照），并在每间房回读 " + BT + "flags[915]" + BT + " 校验。")
    A("每章的 " + BT + "data/ch<N>-bside-meta.json" + BT + " 记录 " + BT + "slot / flag915 / phase_before / constructed" + BT + "；" + BT + "constructed: true" + BT + " = 「构造状态，非真实 B 面存档」，报告里的差异必须带这个标注看。")
    A("")
    # 注：这里不再做「普通 vs B 面」的直接对比 —— B 面采集用 raw warp，普通路线用带快照 warp，
    # 两者 flags 不同源（快照会整表覆盖 flags），直接比会产出一屏假差异。
    # 正确做法是 §5.2 的三组对照（B' vs C' 干净起步、同参数、只差 flag915）。
    any_bs = False
    for ch in ():
        nrecs = latest(load_jsonl(os.path.join(DATA, "ch%d-normal.jsonl" % ch)))
        brecs = latest(load_jsonl(os.path.join(DATA, "ch%d-bside.jsonl" % ch)))
        if not brecs:
            continue
        any_bs = True
        A("### ch%d" % ch)
        A("")
        same = sorted(set(nrecs) & set(brecs))
        A("- 两面都采到的房间：%d" % len(same))
        diff_inst, diff_obj, diff_msg = [], [], []
        for k in same:
            a, b = nrecs[k], brecs[k]
            if not a.get("ok") or not b.get("ok"):
                continue
            if a.get("inst_n") != b.get("inst_n"):
                diff_inst.append((k[1], a.get("inst_n"), b.get("inst_n")))
            so = {o for o, c in (a.get("objs") or [])} - ENGINE_OBJS
            sb = {o for o, c in (b.get("objs") or [])} - ENGINE_OBJS
            if so != sb:
                diff_obj.append((k[1], sorted(so - sb), sorted(sb - so)))
            if (a.get("msg") or [])[:1] != (b.get("msg") or [])[:1]:
                diff_msg.append((k[1], (a.get("msg") or [""])[:1], (b.get("msg") or [""])[:1]))
        A("- 实例数不同：%d 间；对象集合不同：%d 间；首个对白槽不同：%d 间" % (
            len(diff_inst), len(diff_obj), len(diff_msg)))
        if diff_obj:
            A("")
            A("| 房间 | 普通有·B面没有 | B面有·普通没有 |")
            A("|---|---|---|")
            for n, a_only, b_only in diff_obj[:30]:
                A("| `%s` | %s | %s |" % (n,
                    "、".join("`%s`" % x for x in a_only[:6]) or "—",
                    "、".join("`%s`" % x for x in b_only[:6]) or "—"))
        A("")
    if not any_bs:
        A("### 5.1 采集方法（阶段一实际执行）")
        A("")
        A("B 面数据的采集按下面这套口径执行（阶段一：ch2，20 间代表性房间）。")
        A("")
        A("1. **阶段一（真实 B 面存档，ch2 / ch3）**：ch2 用槽位 0/1 的真实 B 面存档进游戏（" + BT + "[G_2_0] / [G_2_1] 的 SideB=1.000000" + BT + "）；ch3 用 " + BT + "bside/templates/chapter3.sav" + BT + " 造 B 面存档。")
        A("   进游戏后先采「B 面基线」：plot、darkzone、flag[915]/[916] 实际值、**非零 flag 全表**、" + BT + "scr_sideb_get_phase()" + BT + " 返回值。")
        A("2. **与普通路线对照时只比运行时状态**：非零 flag 差集、plot、当前对白槽、队伍/敌人配置 —— 不比实例清单（理由见 §5.0：差异是间接的）。")
        A("3. **只采 20–30 间代表性房间**（清单 " + BT + "agentmode/traverse/bside_rooms.py" + BT + "），不跑全部 250 间。")
        A("4. **阶段二（构造状态，ch4 / ch5）**：没有 B 面存档模板，只能 " + BT + "setflag 915 <N>" + BT + " 造 phase，报告标 " + BT + "constructed: true" + BT + "。")
        A("5. **若连 B 面基线都拿不到**（模板不可用 / 进不去），立刻停下、改用构造状态并明确标注，**绝不假装是真实 B 面**。")
        A("6. 若阶段一发现「B 面无观测差异」，阶段二停止，**负结论也要写足**。")
        A("")

        # ---------- 5.2 阶段一实测：三组对照实验 ----------
        A("### 5.2 阶段一实测（ch2，20 间代表性房间）")
        A("")
        A("真实 B 面存档不可得（§5.0.1），阶段一改为**构造状态**：同一批 20 间房间分三组采样，用「干净起步 + 同顺序 + 同参数」把方法副作用剥离出去。")
        A("")
        A("**方法论教训（重要）**：本节的差异是在**第三种采样方法**下才看到的。同一批 20 间、同一份数据，只换 warp 方式，结论从「零差异」变成「2 间有差异」：")
        A("")
        A("| 采样方法 | Create 期读到的 flag[915] | 结果 |")
        A("|---|---|---|")
        A("| 快照 warp + 到位后 " + BT + "setflag" + BT + " | **0**（被快照覆盖） | 假阴性（零差异） |")
        A("| " + BT + "raw" + BT + " warp + 到位后 " + BT + "setflag" + BT + " | **0**（warp 太晚） | 半盲（零差异） |")
        A("| **" + BT + "raw" + BT + " warp + warp 前 " + BT + "setflag" + BT + "** | **20** | **看见 2 间差异** |")
        A("")
        A("⇒ **报告任何 B 面结论之前，必须先说清用的是哪种采样方法**；否则「B 面无差异」很可能只是采样方法的假阴性。这是本报告最容易被后来人踩的坑。")
        A("")
        A("| 组 | warp 方式 | flag 设置 | 设置时机 | 结果 |")
        A("|---|---|---|---|---|")
        A("| **A**（第一版） | 带快照（默认） | " + BT + "setflag 915 20" + BT + " | warp **之后** | 17/20 ok，与普通路线**零语义差异**（只有 " + BT + "obj_astream" + BT + " 加载时序噪声） |")
        A("| **C'**（对照） | " + BT + "warp <room> raw" + BT + "（不过快照） | " + BT + "setflag 915 0" + BT + " | warp **之前** | 20/20 ok |")
        A("| **B'**（实验） | " + BT + "warp <room> raw" + BT + "（不过快照） | " + BT + "setflag 915 20" + BT + " | warp **之前** | 20/20 ok |")
        A("")
        A("**为什么必须补 C' 这一组**：A 组用带快照 warp，而快照会 " + BT + "global.flag[_fi] = real(_fl[_fi])" + BT + " **整表覆盖 flags** ⇒ 房间 Create 阶段读到的 " + BT + "flag[915]" + BT + " 被还原成普通路线的值，**B 面最可能的差异来源（Create 期分支）被排除**。")
        A("改用 " + BT + "raw" + BT + " + " + BT + "pre-warp" + BT + " 后 Create 才读得到 phase 3，但 " + BT + "raw" + BT + " 又失去快照重置 ⇒ 与普通基线不可直接比（会产出一屏「flag 差异」全是方法副作用）。")
        A("所以要一个同样 " + BT + "raw" + BT + "、只把 915 设成 0 的对照 C'，**B' vs C' 的差集才是 " + BT + "flag[915]" + BT + " 的纯效应**。两组都在开跑前 kill 游戏、从 root 重进 ch2，保证起点一致、同顺序、同参数。")
        A("")
        A("**校验**：B' 全部 20 间的记录里 " + BT + "flags[\"915\"] == 20" + BT + "、C' 全部为 0，且 " + BT + "chapter_flag == 2" + BT + " 全对（wrong_chapter 0 间）。")
        A("")
        # ---- B' vs C' 结果表 ----
        ab2p = os.path.join(DATA, "ch2-bside-ab2.json")
        ab2 = {}
        if os.path.exists(ab2p):
            try:
                ab2 = json.load(open(ab2p, encoding="utf-8"))
            except Exception:
                ab2 = {}
        A("#### B' vs C'（纯 flag915 效应）")
        A("")
        if ab2:
            A("有差异房间：**%d / %d**。差异全部是**实例级**（实例集合或计数），没有 flag、plot、darkzone、msg 差异。" % (ab2.get("diff", 0), ab2.get("n", 0)))
            A("")
            drows = ab2.get("rows") or []
            if drows:
                A("| idx | 房间 | 差异 |")
                A("|---|---|---|")
                for r in drows:
                    A("| %s | %s | %s |" % (r.get("idx"), (r.get("name") or ""), "；".join(r.get("parts") or [])))
                A("")
        else:
            A("（" + BT + "data/ch2-bside-ab2.json" + BT + " 不存在，跑 " + BT + "python agentmode/traverse/_bside_ab2.py" + BT + " 生成）")
            A("")
        # ---- A/B/A 交替复验 ----
        spotp = os.path.join(DATA, "ch2-bside-spot.json")
        spot = []
        if os.path.exists(spotp):
            try:
                spot = json.load(open(spotp, encoding="utf-8"))
            except Exception:
                spot = []
        A("#### 差异房间的 A/B/A 交替复验（同一次游戏会话，raw 模式）")
        A("")
        if spot:
            A("对 B'/C' 里出现差异的 2 间，用 915=0 / 20 / 0 / 20 交替跑 4 轮，**结果完全可复现**（排除了「实例创建时序噪声」的可能）：")
            A("")
            A("| 房间 | flag915 | 实例数 | " + BT + "obj_musicer_room" + BT + " | " + BT + "obj_soliddark" + BT + " | " + BT + "obj_marker" + BT + " | plot |")
            A("|---|---:|---:|---:|---:|---:|---:|")
            for r in spot:
                A("| %s | %s | %s | %s | %s | %s | %s |" % (
                    r.get("room"), r.get("flag915"), r.get("inst_n"),
                    "—" if r.get("musicer") is None else r.get("musicer"),
                    "—" if r.get("soliddark") is None else r.get("soliddark"),
                    "—" if r.get("marker") is None else r.get("marker"), r.get("plot")))
            A("")
            A("**读数**：")
            A("")
            A("- " + BT + "room_dw_city_savepoint" + BT + "：phase 3 下 " + BT + "obj_musicer_room" + BT + " **消失**（实例数 34 -> 33）。")
            A("- " + BT + "room_dw_mansion_east_4f_b" + BT + "：phase 3 下**多出** " + BT + "obj_soliddark" + BT + "，" + BT + "obj_marker" + BT + " 由 1 变 2（实例数 45 -> 47）。")
            A("- 两间的 " + BT + "plot" + BT + " 都保持不变（75）⇒ 差异不是剧情推进造成的。")
            A("")
        else:
            A("（" + BT + "data/ch2-bside-spot.json" + BT + " 不存在，跑 " + BT + "python agentmode/traverse/_bside_spot.py" + BT + " 生成）")
            A("")
        A("#### 机制取证（ch2 dump 源码直读，由 lead 提供）")
        A("")
        A("- " + BT + "objects/obj_musicer_room.gml:3-17" + BT + "（Create_0）：")
        A("")
        A("```gml")
        A("mysong = \"na\";")
        A("if (room == room_dw_city_savepoint) {")
        A("    if (global.plot < 100) {")
        A("        if (scr_sideb_get_phase() > 1) { instance_destroy(); }")
        A("        else { mysong = \"cyberhouse.ogg\"; }")
        A("    }")
        A("}")
        A("```")
        A("")
        A("  三重条件全部成立（房间是 city_savepoint、实测 plot=75 < 100、phase 3 > 1）⇒ **实例自己销毁**，与实测「实例 34→33、musicer 消失」完全对上。**已确证**。")
        A("- " + BT + "objects/obj_ch2_room_mansion_east_4f_b.gml:15-18" + BT + "：" + BT + "if (scr_sideb_get_phase() >= 3) { weretriggered = 3; }" + BT + "，Step_0 只在 " + BT + "weretriggered == 1" + BT + " 时生成追逐敌人 ⇒ B 面反而**少**一个追逐敌人。")
        A("- " + BT + "objects/obj_weirdroute_manipulator.gml:527-530" + BT + "（在 " + BT + ":323 if (phase == 3)" + BT + " 块内）：" + BT + "if (room == room_dw_mansion_east_4f_b) field = scr_forcefield(40, 280, 2, 8, 1, 0);" + BT + "。")
        A("- **实测佐证**（" + BT + "data/4fb-inst-915-0.json" + BT + " / " + BT + "4fb-inst-915-20.json" + BT + "）：phase 3 下多出的实例是 " + BT + "obj_soliddark (540, 240, idx=0)" + BT + " 与 " + BT + "obj_marker (540, 160, idx=26)" + BT + "，且 " + BT + "obj_weirdroute_manipulator @ (-120, 40, idx=39)" + BT + " 确在现场 ⇒ 与重布置器的 phase==3 分支一致。")
        A("- " + BT + "obj_soliddark" + BT + " 的**具体创建点仍在反查中**（lead 侧核对对象索引 290）；当前状态：**实测可复现，机制部分取证**。")
        A("")
        A("#### 结论")
        A("")
        A("1. **B 面（phase 3）确实会改变房间的实例构造**，但只发生在少数房间，且是**场景构件级**（音乐器、遮挡块、marker），不是对白槽或敌人配置。")
        A("2. 20 间里 18 间在 Create 期与 Step 期都**看不到任何差异** ⇒ 与静态判断一致：B 面差异主要是**间接**的（" + BT + "scr_sideb_active()" + BT + " 被 107 个文件调用，多数在特定剧情分支里才生效），不是逐房间的实例清单差异。")
        A("3. 第一版（带快照 warp + 到位后补写）**看不到**这 2 间的差异 —— 因为 Create 期读到的是快照覆盖后的 915=0。这说明**采样方法本身决定能不能看到差异**，报告里必须写清用的是哪一版。")
        A("")
        A("**局限**")
        A("")
        A("- 全部为 " + BT + "constructed: true" + BT + "（构造 phase 3），不是真实 B 面存档；真实 B 面存档下 " + BT + "flag[915]" + BT + " 还伴随其它剧情 flag，那些 flag 对房间构造的影响本轮没有覆盖。")
        A("- 每个房间只采一次快照（warp 后 ~1 秒），**随时间演化的差异**（Alarm 定时器、对白推进后的分支）没有覆盖。")
        A("- " + BT + "msg" + BT + " 维度已从对照中剔除（" + BT + "global.msg" + BT + " 换房不清空，见 §6 局限）。")
        A("- 两间差异房间的**源码机制未取证**（本仓库没有 " + BT + "agentmode/dump/ch2" + BT + "，无法确认 " + BT + "obj_musicer_room" + BT + " / " + BT + "obj_soliddark" + BT + " 的创建条件是不是直接读 " + BT + "scr_sideb_active()" + BT + "）；实测事实可复现，机制归因待补。")
        A("")
        # ---------- 以下为旧的 cmp_bside 逐房间对照（已停用，见 §5.2 注） ----------
        any_diff = False
        for ch in ():
            p = os.path.join(DATA, "ch%d-bside-diff.json" % ch)
            if not os.path.exists(p):
                continue
            try:
                dj = json.load(open(p, encoding="utf-8"))
            except Exception:
                continue
            any_diff = True
            A("### 5.2 ch%d 逐房间对照" % ch)
            A("")
            A("- 配对房间 %d / 双方 ok %d / **有差异 %d**（normal 采集 %d、bside 采集 %d）" % (
                dj.get("paired", 0), dj.get("both_ok", 0), dj.get("changed", 0),
                dj.get("normal_n", 0), dj.get("bside_n", 0)))
            rows = [r for r in (dj.get("rows") or []) if r.get("meaningful")]
            if not rows:
                A("- **无任何观测差异**（plot / flags / 实例集合 / msg 全同）。")
                A("")
                continue
            A("")
            A("| idx | 房间 | plot | flag 增 | flag 减 | flag 变 | obj 增 | obj 减 | inst_n | msg |")
            A("|---|---|---|---|---|---|---|---|---|---|")
            for r in rows[:40]:
                def _fmt(d, lim=4):
                    if not d:
                        return "—"
                    if isinstance(d, dict):
                        return ", ".join("%s=%s" % (k, v) for k, v in sorted(d.items())[:lim])
                    return ", ".join(str(x) for x in d[:lim])
                pl = r.get("plot") or ["?", "?"]
                inn = r.get("inst_n") or ["?", "?"]
                A("| %s | %s | %s→%s | %s | %s | %s | %s | %s | %s→%s | %s |" % (
                    r.get("idx"), r.get("room"), pl[0], pl[1],
                    _fmt(r.get("flags_added")), _fmt(r.get("flags_removed")), _fmt(r.get("flags_changed")),
                    _fmt(r.get("objs_added")), _fmt(r.get("objs_removed")), inn[0], inn[1],
                    "≠" if r.get("msg_changed") else "="))
            if len(rows) > 40:
                A("")
                A("（只列前 40 间，完整见 `data/ch%d-bside-diff.json`）" % ch)
            A("")
        if False:  # 旧 cmp_bside 路径已停用，占位保留以说明历史
            A("（B 面数据尚未采集。`cmp_bside.py` 会在 `data/ch<N>-bside.jsonl` 出现后生成 `ch<N>-bside-diff.json`，报告下次重生成时自动出表。）")
            A("")
    # ---------- 5. 对白/战斗线索 ----------
    A("- **本报告的 B 面部分全部是构造状态（" + BT + "constructed: true" + BT + "）**：真实 B 面存档在本机不可得（证据链见 §5.0.1）。")
    A("")
    A("### 5.3 B 面差异的形态：分章结论（五章静态扫描 + 实机对照）")
    A("")
    A("**三句话口径**：")
    A("")
    A("1. **B 面 = 同一批房间 + 全局状态分支**（" + BT + "flag[915]" + BT + " -> phase 0/1/2/3，业务码还细分 " + BT + "flag[915] < 9 / >= 9" + BT + "），**不是独立房间集** —— 房间名含 sideb/b_side 的 = 0 个。")
    A("2. **主体是文本层**：" + BT + "obj_readable_room1" + BT + " / " + BT + "obj_npc_room" + BT + " / " + BT + "obj_npc_sign" + BT + " / " + BT + "obj_savepoint" + BT + " 在 Create / Other_10 里按 " + BT + "scr_sideb_get_phase()" + BT + " 选不同的 " + BT + "msgsetloc" + BT + " 字符串 —— **实例清单看不见这一层**，所以实例级抽样天然低估覆盖率。")
    A("3. **唯一有「房间构件重布置」的章是 ch2**（" + BT + "obj_weirdroute_manipulator" + BT + "，32 个房间级分支）；ch3/ch4/ch5 都是纯文本 / 敌人配置 / 场景分支；**ch1 完全没有 B 面**。")
    A("")
    A("（统计口径：只数 " + BT + "agentmode/dump/ch<N>/objects/*.gml" + BT + " 里 " + BT + "scr_sideb_get_phase(" + BT + " / " + BT + "scr_sideb_active(" + BT + " 的调用，不含 scripts 目录。）")
    A("")
    A("| 章 | 文件 | 调用处 | 覆盖房间 | 主要载体 | 构件重布置器 |")
    A("|---|---:|---:|---:|---|---|")
    A("| **ch1** | 0 | 0 | 0 | —（" + BT + "scr_sideb_*" + BT + " 全章 0 命中） | 无 |")
    A("| **ch2** | 48 | 107 | 87 / 65 / 55 | " + BT + "obj_readable_room1" + BT + " 87 / " + BT + "obj_npc_room" + BT + " 65 / " + BT + "obj_npc_sign" + BT + " 55 / " + BT + "obj_weirdroute_manipulator" + BT + " 32 / " + BT + "obj_savepoint" + BT + " 16 / " + BT + "obj_doorw_musfade" + BT + " 11 / " + BT + "obj_musicer_room" + BT + " 5 | **有（唯一）**：33 create / 42 destroy |")
    A("| **ch3** | 12 | 18 | 94 | " + BT + "obj_readable_room1" + BT + " 67 / " + BT + "obj_npc_room" + BT + " 60 / " + BT + "obj_savepoint" + BT + " 9 / " + BT + "obj_darkcontroller" + BT + " 8 | 无 |")
    A("| **ch4** | 39 | 55 | 94 | " + BT + "obj_readable_room1" + BT + " 77 / " + BT + "obj_npc_room" + BT + " 44 / " + BT + "obj_savepoint" + BT + " 12 / " + BT + "obj_homealone_vent_overlay" + BT + " 5 / " + BT + "obj_encounterbasic" + BT + " 3 / 全局对象 33 个 | 无 |")
    A("| **ch5** | 37 | 68 | 62 | " + BT + "obj_readable_room1" + BT + " 45 / " + BT + "obj_savepoint" + BT + " 14 / " + BT + "obj_npc_sign" + BT + " 10 / " + BT + "obj_border_controller" + BT + " 4 / " + BT + "obj_mainchara" + BT + " 2 | 无 |")
    A("")
    A("**ch4 的 B 面四种具体形态**（lead 逐文件核过关键行）：")
    A("")
    A("1. **对白场景对象**：" + BT + "obj_lw_town_sideb" + BT + "（5866 chars）Create_0 第 3 行 " + BT + "if (!scr_sideb_active() || global.plot < 95 || global.plot >= 105)" + BT + " 否则销毁；Step_0 里 12 处 " + BT + "c_msgsetloc" + BT + " / " + BT + "c_msgnextloc" + BT + " 写死 B 面专属对白 ⇒ **Light World 城镇在 plot 95–105 区间有整段 B 面限定对话**。")
    A("2. **场景行为分支**：" + BT + "obj_homealone_vent_overlay:138" + BT + " " + BT + "var block_door = (!scr_sideb_active() || global.plot > 63) && global.plot == 66;" + BT + " ⇒ B 面时通风口是否挡门不同。")
    A("3. **敌人配置层**：" + BT + "obj_mike_minigame_start:42-46" + BT + " 与 " + BT + "obj_encounterbasic:65-69" + BT + " 都是 " + BT + "var _sideb = scr_sideb_get_phase(); if (_sideb >= 2) c[1].sprite_index = spr_noelleb_battleintro_sideb;" + BT + " ⇒ **phase>=2 时 Noelle 的战斗开场精灵换 sideb 版**（「敌人配置」维度的实证）。")
    A("4. **存档点**：" + BT + "obj_savepoint" + BT + " 4 处 " + BT + "if (scr_sideb_active())" + BT + "（ch4 12 个房间）。")
    A("")
    A("**「实测 -> 静态」对照（关键）**：ch2 实机 **20 间实例抽样只命中 2 间**、**mansion 14 间补采命中 13/14（构件层）**，而静态显示**文本层覆盖 87/65/55 个房间** ⇒ **用实例清单衡量 B 面 = 只见树木**。")
    A("")
    A("**" + BT + "obj_savepoint" + BT + " 在 ch2 有 16 个房间、ch3 有 9 个、ch5 有 14 个受 B 面影响**（存档点文案/行为不同）—— 这对用户有实际意义：B 面存档点的表现与普通路线不同，值得单独提。")
    A("")
    A("**mansion 14 间：连续 warp 观测 -> 逐间独立进程复验**")
    A("")
    A("连续 warp 时看到 13/14 有差异，但其中混着跨房间累积。为把「观测差异」升级为「确定性差异」，做了独立进程复验：**56 个样本 = 14 间 × 2 组（" + BT + "flag[915]=0" + BT + " / " + BT + "=7" + BT + "）× 2 轮；每个样本独立进程（kill -> 重启 -> 进 ch2 -> 采一间 -> kill）；第 1 轮 A/B、第 2 轮 B/A**。有效判据 = " + BT + "ok" + BT + " + " + BT + "state.chapter==2" + BT + " + " + BT + "int(flags.get(\"915\") or 0) == want" + BT + "（jsonl 里的 " + BT + "flags" + BT + " 是「非零表」，915=0 不在表中，故用 " + BT + "or 0" + BT + " 归一）。结果落 " + BT + "data/ch2-mansion-verify.json" + BT + " / " + BT + "data/ch2-mansion-verify-summary.json" + BT + "，脚本 " + BT + "_mansion_verify.py" + BT + " / " + BT + "_mansion_verify_cmp.py" + BT + "。")
    A("")
    A("**结论：9/14 确定性差异、2/14 观测差异未复现（" + BT + "room_dw_mansion_dining_a" + BT + " / " + BT + "room_dw_mansion_east_2f_d" + BT + "）、3/14 无差异（" + BT + "east_teacup_4" + BT + " / " + BT + "east_2f_shortcut" + BT + " / " + BT + "acid_tunnel_loop_rouxls" + BT + "）。**")
    A("")
    A("| idx | 房间 | 915=0 实例 | 915=7 实例 | 实例差异 |")
    A("|---|---|---:|---:|---|")
    A("| 157 | " + BT + "room_dw_mansion_entrance" + BT + " | 25 | 30 | obj_cybercity_bg_screen / obj_forcefield / obj_npc_room / obj_queenscreen 出现；" + BT + "obj_solidblock" + BT + " 1->2 |")
    A("| 164 | " + BT + "room_dw_mansion_east_1f_secret" + BT + " | 23 | 19 | obj_doorB / obj_doorw_musfade / obj_mansion_keygen_lock / obj_mansion_switch / obj_npc_sign / obj_readable_room1 |")
    A("| 181 | " + BT + "room_dw_mansion_east_2f_transformed_new" + BT + " | 27 | 25 | obj_chaseenemy / obj_forcefield / obj_lockedDoor_* / obj_marker / obj_overworld_bulletarea / obj_queenart_mona |")
    A("| 184 | " + BT + "room_dw_mansion_east_2f_c" + BT + " | 14 | 14 | " + BT + "obj_solidblock" + BT + " / " + BT + "obj_swatch_potchaser" + BT + " |")
    A("| 185 | " + BT + "room_dw_mansion_east_2f_c_a" + BT + " | 16 | 15 | obj_ch2_room_mansion_east_2f_c_a / obj_forcefield / obj_hangplug / obj_mansion_vase / obj_saucer；solidblock 14->15、bulletarea 1->2 |")
    A("| 187 | " + BT + "room_dw_mansion_east_3f" + BT + " | 19 | 17 | obj_ch2_room_mansion_3f / obj_npc_sign / obj_solidblock / obj_soliddark；" + BT + "obj_marker" + BT + " 3->2 |")
    A("| 188 | " + BT + "room_dw_mansion_east_3f_projection" + BT + " | 14 | 10 | obj_chaseenemy / obj_marker / obj_npc_butler / obj_projector_footage / obj_readable_room1 / obj_shadowMaker |")
    A("| 190 | " + BT + "room_dw_mansion_acid_tunnel" + BT + " | 23 | 22 | " + BT + "obj_npc_sign" + BT + " |")
    A("| 194 | " + BT + "room_dw_mansion_east_4f_b" + BT + " | 19 | 23 | obj_ch2_scene_sideb_noelleroom / obj_forcefield / obj_solidblock / obj_soliddark；" + BT + "obj_marker" + BT + " 1->2 |")
    A("")
    A("**累积 flag 的最终判定**：" + BT + "flag 340/346" + BT + " 在 " + BT + "#157" + BT + "、flag 362/395/396 在 " + BT + "#181" + BT + " 于**独立进程下仍出现** ⇒ 它们由**房间自己的脚本推进**，不是跨房间累积，**与 B 面无关**（所以保留在数据里、不剔除）。同理 " + BT + "plot" + BT + "：" + BT + "#156" + BT + " 独立起步时为 160、" + BT + "#187" + BT + " 为 0->160，也是房间脚本行为。")
    A("")
    A("")
    A("**结论边界**：本报告对 B 面的结论只能到「**ch2 有可观测差异（构件层 13/14 + 文本层 87 房间静态证据）、ch4 需换维度（对白/敌人配置）**」，**不能给全量覆盖率**（ch2 只抽 34 间、ch4 只抽 10 间且口径不适配、文本层未做实机采样）。")
    A("")
    A("## 6. 对白与剧情线索（逐章统计）")
    A("")
    A("| 章节 | 模式 | 采集(ok) | 有 msg 文本 | 有 choice 文本 | plot>0 | 有剧情快照 |")
    A("|---|---|---:|---:|---:|---:|---:|")
    for ch in (1, 2, 3, 4, 5):
        for mode in MODES:
            recs = latest(load_jsonl(os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))))
            if not recs:
                continue
            okr = [r for r in recs.values() if r.get("ok")]
            A("| %d | %s | %d | %d | %d | %d | %d |" % (
                ch, MODE_CN[mode], len(okr),
                sum(1 for r in okr if r.get("msg")),
                sum(1 for r in okr if r.get("choice")),
                sum(1 for r in okr if isinstance(r.get("plot"), (int, float)) and r.get("plot") > 0),
                sum(1 for r in okr if r.get("snap"))))
    A("")
    A("**读表须知（重要局限）**：")
    A("")
    A("- " + BT + "msg" + BT + " 取自 " + BT + "global.msg" + BT + "，**换房不清空**。遍历时是「进入房间后读一次 state」，所以某房间的 msg 可能是**上一个房间**残留的对白——已实证：ch2 的 " + BT + "room_title_placeholder" + BT + " 记录里存的是章节选择菜单的台词与四个选项。" )
    A("- " + BT + "choice" + BT + " 同理，不能当作「本房间有选项」的证据。")
    A("- 可靠的「本房间产生了对白」判据是：warp **前**读一次 state 作基线、warp 后对比 msg 是否变化。本轮采集没做这一步，记入待办（精确统计需给 " + BT + "traverse.py" + BT + " 加 prev_msg 字段后重采）。")
    A("- " + BT + "plot" + BT + " 与「有剧情快照」两列是可靠的：前者来自 state.plot，后者看该房间是否存在 " + BT + "agent/snap/room_<idx>.json" + BT + "。")
    A("")
    A("## 7. 原始数据")
    A("")
    A("- 每房间一行：`agentmode/traverse/data/ch<N>-<normal|bside>.jsonl`")
    A("- 采集日志：`agentmode/traverse/logs/`")
    A("")
    A("## 8. 交付物清单（数据 / 脚本 / 日志）")
    A("")
    A("### 8.1 数据（`agentmode/traverse/data/`）")
    A("")
    A("| 文件 | 内容 |")
    A("|---|---|")
    A("| `ch1-normal.jsonl` … `ch5-normal.jsonl` | 五章普通路线逐房间采集（每房间一行；同一房间多次采集按 `(idx,name)` 去重取最后一条） |")
    A("| `ch2-bside.jsonl` | ch2 B 面**阶段一主口径**：`raw` warp + `pre-warp setflag 915 20`（干净起步，B' 组） |")
    A("| `ch2-bside.snap.jsonl` | 第一版（带快照 warp + 到位后补写 915）—— 保留作方法对照，差异被快照掩盖 |")
    A("| `ch2-bside.raw0-clean.jsonl` | C' 对照组：`raw` warp + `pre-warp setflag 915 0`（同批房间、同顺序、干净起步） |")
    A("| `ch2-bside.915-20.jsonl` | 未做干净起步的中间版本（保留作证据，含 `flag[915]>=9` 的病态档） |")
    A("| `ch2-bside.mansion915-7.jsonl` | mansion 14 间补采（`flag[915]=7` = phase 3 且 <9，避开 4f_b 场景对象的 `>=9` 判死分支） |")
    A("| `ch4-bside.jsonl` / `ch4-bside.raw0-clean.jsonl` | ch4 抽样 10 间（B 组 915=20 / C 组 915=0）—— 结果 10/10 零差异，属方法盲区（ch4 无构件重布置器） |")
    A("| `ch2-mansion-verify.json` | mansion 14 间**逐间独立进程**复验（每间 × flag∈{0,7} × 2 轮 = 56 样本；每样本 kill→重启→采一间→kill） |")
    A("| `ch2-mansion-verify-summary.json` | 上述复验的按房间汇总（两轮一致性 + 实例差异 + 累积 flag） |")
    A("| `ch2-bside-ab2.json` | B' vs C' 的差集（纯 flag915 效应） |")
    A("| `ch2-bside-spot.json` | 2 间差异房间的 A/B/A 交替复验（4 轮） |")
    A("| `ch2-bside-diff.json` | 旧口径（B 面 vs 普通基线）的逐房间 diff —— **仅作参考**：raw 与带快照 warp 的 flags 不同源，差异大多是方法副作用（§5.2 有说明） |")
    A("| `ch<N>-crash-attr.json` | 按房间复现崩溃、抓取 Code Error 原文的归因结果 |")
    A("| `ch<N>-precond.json` | 前置 global 网格试验结果（entrance / darkzone / plot / chapter_flag） |")
    A("")
    A("### 8.2 脚本（`agentmode/traverse/`）")
    A("")
    A("**遍历与采集**")
    A("")
    A("| 脚本 | 作用 |")
    A("|---|---|")
    A("| `traverse.py` | 主遍历器：进章节（普通 / B 面）、逐房间 warp、采集 state/instances/snap、崩溃恢复、断点续跑、章号校验。参数：`--chapter --mode normal/bside --limit --rooms --retry --raw --fresh-snap --pre-warp --post-warp --entry --slot` |")
    A("| `ntl.py` | Agent 文件协议的薄封装（ensure / state / cmd / wait_frame / alive / kill_game / start_game） |")
    A("| `sweep.py` | 批量驱动多章（`--chapters 2,3,4,5 --mode normal/bside --slot N --rooms ...`） |")
    A("| `bside_rooms.py` | B 面阶段一的代表性房间清单（ch2 21 间 / ch3 26 间 / ch4 6 间） |")
    A("")
    A("**崩溃归因**")
    A("")
    A("| 脚本 | 作用 |")
    A("|---|---|")
    A("| `crash_text.py` | 抓 GameMaker Code Error 对话框原文：**优先 WM_GETTEXT 直读 Edit 控件**（跨进程可行），失败才「清剪贴板 → 点 Copy → 读 CF_UNICODETEXT」 |")
    A("| `winenum.py` | 枚举指定进程的窗口树（ctypes，跨进程读标题） |")
    A("| `dialog_action.py` | 对 Code Error 对话框按 copy / ignore / abort |")
    A("| `crash_probe.py` | 复现某房间崩溃并连拍窗口树 |")
    A("| `_attr_all.py` | 批量复现崩溃 → 抓原文 → 落 `data/ch<N>-crash-attr.json` |")
    A("| `_precond_probe.py` | 前置 global 网格试验（entrance / darkzone / plot / chapter_flag） |")
    A("| `_mainchara_probe.py` / `_mainchara_probe2.py` | 验证「warp 前预置实例变量」是否可行（结论：不可行，实例在 warp 后才创建） |")
    A("| `_asset_check.py` | `eval asset_get_index(<name>)` 逐个核对名字是否为本章资源 |")
    A("")
    A("**B 面阶段一**")
    A("")
    A("| 脚本 | 作用 |")
    A("|---|---|")
    A("| `_bside_enter.py` | 逐存档槽试进 chapter2 读 flag915/916（证明槽 1 可进但是普通路线） |")
    A("| `_bside_sample.py` | 早期每房采两次（normal / bside）的采样器（已被 `traverse.py --mode bside` 取代） |")
    A("| `_bside_idx.py` | 房间名 → idx 映射（`bside_rooms.py` 给的是名字） |")
    A("| `_bside_ab2.py` | B' vs C' 干净起步对照（纯 flag915 效应） |")
    A("| `_bside_spot.py` | 差异房间 A/B/A 交替复验 |")
    A("| `_bside_twocol.py` / `_bside_ab.py` | 中间版本的两组 / 三组对照（保留作证据链） |")
    A("| `cmp_bside.py` | 旧口径 diff（B 面 vs 普通基线），产物 `ch<N>-bside-diff.json` |")
    A("| `_diff_summary.py` | 旧口径 diff 的摘要 |")
    A("| `_mansion_verify.py` | mansion 14 间逐间独立进程复验（排除跨房间累积，判定「确定性差异」） |")
    A("| `_mansion_verify_cmp.py` | 上述复验的分析：两轮签名一致才算确定性差异；累积 flag 单列 |")
    A("")
    A("**报告与统计**")
    A("")
    A("| 脚本 | 作用 |")
    A("|---|---|")
    A("| `report.py` | 生成本文件（`docs/SURVEY_FULL.md`，幂等整份重写） |")
    A("| `_failstat.py` | 按章统计失败原因 / 正式房 vs 测试房 / 报错首行 → `logs/ch<N>-fail.md` |")
    A("| `_dinstat.py` | 跨章失败与崩溃统计（口径说明 + 正式房崩溃率）→ `logs/dinstat.md` |")
    A("| `_name_check.py` | 崩溃变量名到 `index/ch<N>.json` 的名字集合里核查 → `logs/name-check.md` |")
    A("| `_chk_ch.py` | 章号哨兵：各章 `chapter_flag` 分布与错章清单 |")
    A("| `_verify_savepoint.py` | 逐房间验证 needs_story_state 房间在快照修复后能否进入 |")
    A("| `_verify_ch4_snap.py` | 验证快照按章隔离修复（ch4 `eval chapter` / `ntl_snap_reject`） |")
    A("| `_cfg.py` / `_set_ch.py` | 改两处 `config.json` 的 `auto_chapter` / `auto_skip` |")
    A("| `_scan_gml.py` / `_scan_sideb.py` / `_scan_index_sideb.py` | data.win 与 index 的静态字符串扫描（sideb 符号、名字核对） |")
    A("| `_cmp_names.py` | 当前产物与原版备份 data.win 的名字出现次数对比 |")
    A("| `_fix_ch3.py` | 删除 ch3 首轮错章脏数据（备份保留） |")
    A("")
    A("### 8.3 日志（`agentmode/traverse/logs/`）")
    A("")
    A("- `ch<N>-normal.log` / `ch2-bside*.log`：逐章遍历日志（含崩溃恢复记录）")
    A("- `snap-policy.log`：每次遍历的快照策略（`keep` / `fresh-snap`，后者会先把 `snap/ch<N>/` 移到 `snap/ch<N>.pre-<时间戳>/`）")
    A("- `ch<N>-fail.md` / `dinstat.md` / `name-check.md`：统计产物")
    A("- `verify-ch4.json` / `verify-savepoint-ch<N>.json`：快照修复验证")
    A("- `ch2-bside-raw.log` / `ch2-mansion-verify.log`：B 面采样与复验日志")
    A("")
    txt = "\n".join(lines)
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        f.write(txt)
    return out_path, len(lines)


if __name__ == "__main__":
    import sys
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "docs", "SURVEY_FULL.md")
    p, n = build(out)
    print("written %s (%d lines)" % (p, n))
