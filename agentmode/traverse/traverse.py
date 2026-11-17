# -*- coding: utf-8 -*-
"""traverse.py —— Neutraled 真机房间遍历器（普通路线 / B 面，ch1-ch5）。

能力：
  · 接管游戏（必要时启动）→ 定位到目标章节 → 逐房间 warp 推进
  · 每个房间采集：state（含非零 flag 表）/ instances / 当前对白 / 快照存在性
  · 判定真机可达：房间号匹配 + 帧号在推进 + 无崩溃
  · 落 JSONL（每房间一行），断点续跑（已有行跳过）
  · 崩溃（Code Error / 卡死）自动重启游戏并继续

用法：
  python traverse.py --chapter 1 --mode normal [--limit 10] [--retry]
  python traverse.py --chapter 1 --mode normal --rooms room_krisroom,room_torroom
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from ntl import Ntl, agent_dir_candidates, newest_of  # noqa: E402

DATA_DIR = os.path.join(HERE, "data")
LOG_DIR = os.path.join(HERE, "logs")


def log(msg: str):
    line = "[%s] %s" % (time.strftime("%H:%M:%S"), msg)
    print(line, flush=True)


def ensure_dirs():
    os.makedirs(DATA_DIR, exist_ok=True)
    os.makedirs(LOG_DIR, exist_ok=True)


def data_path(chapter: int, mode: str) -> str:
    return os.path.join(DATA_DIR, "ch%d-%s.jsonl" % (chapter, mode))


PS = r"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"
_GRAB_PS = os.path.join(HERE, "grab_crash.ps1")


def grab_window():
    """抓 DELTARUNE 进程的窗口标题/子控件文本 —— 用于给 Code Error 归因。"""
    if not os.path.exists(_GRAB_PS):
        return {"err": "no grab_crash.ps1"}
    tmp = os.path.join(HERE, "_crashwin.json")
    try:
        os.remove(tmp)
    except OSError:
        pass
    subprocess.run([PS, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", _GRAB_PS, "-Out", tmp],
                   cwd=HERE, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=20)
    if not os.path.exists(tmp):
        return {"err": "grab failed"}
    try:
        with open(tmp, "r", encoding="utf-8-sig") as f:
            d = json.load(f)
    except Exception as e:
        return {"err": "bad json: %s" % str(e)[:80]}
    texts = []
    for w in d.get("windows") or []:
        for c in w.get("children") or []:
            t = (c.get("text") or "").strip()
            if t and t not in texts:
                texts.append(t)
    return {"alive": d.get("alive"), "title": (d.get("windows") or [{}])[0].get("title") if d.get("windows") else None,
            "texts": texts[:40]}


# ch1 会在 warp 裸跳时崩溃的房间（2026-11-17 全量遍历得到；见 docs/SURVEY_FULL.md 崩溃归因一节）
CRASH_ROOMS_CH1 = [
    "room_flowershop_2f",          # 25
    "room_castle_town",            # 45
    "room_field_boxpuzzle",        # 62
    "room_field_checkers3",        # 68
    "room_field_checkersboss",     # 72
    "room_forest_thrashmaker",     # 87
    "room_forest_fightsusie",      # 97
    "room_gameover",               # 135
]

_RE_VAR = re.compile(r"Variable ([\w.$]+)\(?([^)\n]*)\)? not set before reading")
_RE_OBJ = re.compile(r"for object ([\w$]+):")
_RE_EVENT = re.compile(r"of\s+([A-Za-z]+ ?Event\d*)")
_RE_SCRIPT = re.compile(r"at (gml_\w+)")


def parse_gml_error(txt: str) -> dict:
    """从 GameMaker Code Error 文本里抽 对象/事件/变量/脚本 四要素。"""
    out = {}
    m = _RE_VAR.search(txt or "")
    if m:
        out["var"] = m.group(1)
        out["idx"] = (m.group(2) or "").strip()
    m = _RE_OBJ.search(txt or "")
    if m:
        out["obj"] = m.group(1)
    m = _RE_EVENT.search(txt or "")
    if m:
        out["event"] = m.group(1).strip()
    m = _RE_SCRIPT.search(txt or "")
    if m:
        out["script"] = m.group(1)
    first = [ln.strip() for ln in (txt or "").splitlines() if ln.strip() and not ln.startswith("#")]
    if first:
        out["head"] = first[0][:160]
    return out


def probe_error_dialog(timeout: float = 3.0) -> dict:
    """进程若卡在 GameMaker "Code Error" 对话框：点 Copy 取错误原文，返回归因字典。

    返回 {} 表示没有对话框（进程已退出或正常）。字段：pid/title/err_text/parsed。
    """
    try:
        import winenum
        import crash_text as CT
    except Exception as e:
        return {"err": "import failed: %s" % str(e)[:80]}
    end = time.time() + timeout
    pid = None
    while time.time() < end:
        pid = winenum.find_pid("DELTARUNE")
        if not pid:
            return {"alive": False, "pid": None}
        dlg = CT.error_dialog(pid)
        if dlg:
            break
        time.sleep(0.25)
    else:
        return {"alive": bool(pid), "pid": pid, "dialog": None}
    try:
        # 优先 WM_GETTEXT 直接读 Edit 控件（跨进程可行、无串味）；失败才 Copy→剪贴板
        res = CT.error_text(pid, dlg)
        txt = (res.get("text") or "").strip()
        return {"alive": True, "pid": pid, "dialog": CT.W.text(dlg),
                "how": res.get("source"), "err_text": txt[:3000],
                "parsed": parse_gml_error(txt)}
    except Exception as e:
        return {"alive": True, "pid": pid, "err": str(e)[:120]}


def load_done(path: str, max_attempts: int, retry: bool) -> dict:
    """读已有 JSONL：返回 {(idx,name): attempts}。"""
    done = {}
    if not os.path.exists(path):
        return done
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                rec = json.loads(line)
            except json.JSONDecodeError:
                continue
            key = (rec.get("idx"), rec.get("name"))
            prev = done.get(key, 0)
            # ok 的房间永久跳过；失败房间按 attempts 计
            if rec.get("ok"):
                done[key] = max_prev = 99
            else:
                done[key] = prev + 1
    if retry:
        return {}
    return {k: v for k, v in done.items() if v < max_attempts}


def append_rec(path: str, rec: dict):
    with open(path, "a", encoding="utf-8") as f:
        f.write(json.dumps(rec, ensure_ascii=False, separators=(",", ":")) + "\n")


def room_objs(inst: dict | None) -> list:
    """把 instances.json 折叠成 [[obj, count], ...]，按对象名排序。"""
    if not inst:
        return []
    cnt = {}
    for it in inst.get("items") or []:
        o = it.get("obj")
        cnt[o] = cnt.get(o, 0) + 1
    return sorted(cnt.items())


def nonzero_flags(flags: list | None) -> dict:
    if not flags:
        return {}
    out = {}
    for i, v in enumerate(flags):
        if v:
            out[str(i)] = v
    return out


class Traverser:
    def __init__(self, chapter: int, mode: str, max_attempts: int = 2,
                 settle_frames: int = 20, warp_timeout: float = 8.0,
                 restart: bool = True, retry: bool = False,
                 entry_cmds=None, raw: bool = False,
                 pre_warp=None, post_warp=None,
                 fresh_snap: bool = False):
        self.retry = retry
        self.fresh_snap = fresh_snap        # 跑之前把 snap/ch<N>/ 移到 snap/ch<N>.pre-<时间戳>/
        self.snap_policy = "keep"           # keep | fresh-snap（写进每条记录）
        self.raw = raw                      # warp 时不应用剧情快照（B 面要保留 flag[915]）
        self.pre_warp = list(pre_warp or [])   # 每次 warp 前发送（如 setflag 915 20）
        self.post_warp = list(post_warp or [])  # warp 后补发
        # 进章节后 / 崩溃恢复后要执行的动作（B 面：选存档槽 + 强制 flag[915]）。
        self.entry_cmds = [c for c in (entry_cmds or []) if c and c.strip()]
        self.chapter = chapter
        self.mode = mode
        self.max_attempts = max_attempts
        self.settle_frames = settle_frames
        self.warp_timeout = warp_timeout
        self.restart = restart
        self.n = Ntl()
        self.stats = {"ok": 0, "fail": 0, "skip": 0, "crash": 0, "restart": 0}
        self.consecutive_crash = 0

    # ---------------- 快照策略 ----------------
    def snap_dir(self, d: str) -> str:
        """按章隔离后的快照目录：<agent>/snap/ch<N>/"""
        return os.path.join(d, "snap", "ch%d" % self.chapter)

    def _log_snap_policy(self, detail: str):
        """在 logs/snap-policy.log 追加一行，便于回看某次数据是在什么快照环境下采的。"""
        try:
            os.makedirs(LOG_DIR, exist_ok=True)
            p = os.path.join(LOG_DIR, "snap-policy.log")
            with open(p, "a", encoding="utf-8") as f:
                f.write("%s chapter%d %s %s %s\n" % (
                    time.strftime("%Y-%m-%d %H:%M:%S"), self.chapter, self.mode,
                    self.snap_policy, detail))
        except Exception as e:
            log("写 snap-policy.log 失败: %s" % e)

    def apply_fresh_snap(self) -> str:
        """--fresh-snap：把 snap/ch<N>/ 整个移到 snap/ch<N>.pre-<时间戳>/（不删）。

        为什么要它：快照按章迁移后仍可能混入「污染期」采的旧文件（章号对得上、
        房间对不上，章程校验挡不住）⇒ 重跑某章前清空该章快照目录，保证本轮的
        每一条记录都是在「无旧快照」的干净环境里采的。
        """
        if not self.fresh_snap:
            self.snap_policy = "keep"
            self._log_snap_policy("沿用现有快照")
            return "keep"
        ts = time.strftime("%Y%m%d-%H%M%S")
        moved = []
        for d in agent_dir_candidates():
            src = self.snap_dir(d)
            if not os.path.isdir(src):
                continue
            dst = src + ".pre-" + ts
            try:
                os.replace(src, dst)
                moved.append("%s -> snap/ch%d.pre-%s" % (d, self.chapter, ts))
                # 只保留最近 1 份隔离目录，避免 snap/ 里堆几十个 ch<N>.pre-<时间戳>（lead 提醒）；
                # 只删自动命名的（ch<N>.pre-YYYYmmdd-HHMMSS），不碰人工命名的 ch1.pre-snapfix 之类。
                snaproot = os.path.join(d, "snap")
                try:
                    pat = re.compile(r"^ch%d\.pre-\d{8}-\d{6}$" % self.chapter)
                    olds = [x for x in os.listdir(snaproot)
                            if pat.match(x) and x != os.path.basename(dst)]
                    for old in olds:
                        try:
                            shutil.rmtree(os.path.join(snaproot, old))
                            moved.append("清掉旧隔离目录 snap/%s" % old)
                        except Exception:
                            pass
                except Exception:
                    pass
            except Exception as e:
                log("fresh-snap 移动失败 %s: %s" % (src, e))
        self.snap_policy = "fresh-snap"
        detail = ("; ".join(moved) if moved
                  else "snap/ch%d 不存在（本来就是空的）" % self.chapter)
        log("快照策略：fresh-snap —— %s" % detail)
        self._log_snap_policy(detail)
        return detail

    # ---------------- 会话 ----------------
    def wait_alive(self, timeout: float = 120.0) -> bool:
        """等 state.stamp 变新鲜且帧号前进（游戏刚启动/切章节时用）。"""
        end = time.time() + timeout
        while time.time() < end:
            if self.n.stamp_age() < 3.0:
                f0 = self.n.frame()
                time.sleep(0.6)
                f1 = self.n.frame()
                if f0 is not None and f1 is not None and f1 > f0:
                    return True
            self.n.heartbeat()
            time.sleep(0.4)
        return False

    def boot_if_needed(self) -> bool:
        if self.n.game_pid() is None:
            log("游戏未运行，启动 DELTARUNE.exe")
            self.n.start_game()
            time.sleep(3.0)
        self.n.ensure()
        if self.wait_alive(60.0):
            return True
        # 进程在但心跳不动 —— 典型是上一轮崩溃后卡在 GameMaker 的 Code Error 对话框里
        # （对话框会挂住主线程，state.stamp 不再更新，而进程并未退出）。只能杀掉重来。
        log("心跳未恢复（多半卡在 Code Error 对话框），杀掉进程重启")
        try:
            self.n.kill_game()
        except Exception as e:
            log("kill 失败: %s" % e)
        time.sleep(2.5)
        self.n.start_game()
        time.sleep(3.0)
        self.n.ensure()
        return self.wait_alive(150.0)

    def in_chapter(self) -> str:
        try:
            return str(self.n.state().get("scope") or "")
        except Exception:
            return "?"

    def _state_chapter(self):
        try:
            v = self.n.state().get("chapter")
            return int(v) if v is not None else None
        except Exception:
            return None

    def goto_chapter(self, timeout: float = 120.0) -> bool:
        want = "chapter%d" % self.chapter
        # 先等游戏真的跑起来、且已离开 root 启动阶段 —— 早发的命令会被 inbox 当历史跳过（AGENT_PROTOCOL §8）
        end = time.time() + 75.0
        booted = False
        while time.time() < end:
            self.n.heartbeat()
            try:
                f0 = self.n.frame()
                time.sleep(0.35)
                f1 = self.n.frame()
            except Exception:
                time.sleep(0.4)
                continue
            if f1 > f0 and self.in_chapter() != "root":
                booted = True
                break
            time.sleep(0.4)
        if not booted:
            log("切章前等待失败：游戏没有开始跳动或仍停在 root")
            return False
        if self.in_chapter() == want and self._state_chapter() == self.chapter:
            return True
        log("切章节 -> %d（当前 %s, global.chapter=%s）" % (self.chapter, self.in_chapter(), self._state_chapter()))
        self.n.cmd("goto %d" % self.chapter, timeout=10.0)
        end = time.time() + timeout
        while time.time() < end:
            self.n.heartbeat()
            if self.in_chapter() == want:
                if not self.wait_alive(60.0):
                    return False
                if self._state_chapter() == self.chapter:
                    return True
                log("scope 已是 %s 但 global.chapter=%s，继续等" % (want, self._state_chapter()))
            time.sleep(0.6)
        return False

    def recover(self) -> bool:
        """崩溃恢复：杀进程 → 重启 → 进章节。"""
        self.stats["restart"] += 1
        log("恢复：杀掉游戏并重启")
        self.n.kill_game()
        time.sleep(1.5)
        if not self.boot_if_needed():
            log("恢复失败：游戏没有响应")
            return False
        if not self.goto_chapter():
            log("恢复失败：没能回到 chapter%d" % self.chapter)
            return False
        log("恢复完成，当前 scope=%s room=%s" % (self.in_chapter(), self._room_name()))
        if not self.apply_entry():
            log("恢复失败：进入动作没成功")
            return False
        return True

    def _flag(self, i: int):
        try:
            fl = self.n.state().get("flags") or []
            return fl[i] if len(fl) > i else None
        except Exception:
            return None

    def apply_entry(self) -> bool:
        """进章节后/恢复后执行 entry_cmds（B 面：选存档槽 + 强制 flag[915]）。

        幂等：若已处于目标模式（不在菜单且 flag[915] >= 7）则跳过，避免在游玩中
        多按一次 z 触发交互。
        """
        if not self.entry_cmds:
            return True
        room = self._room_name()
        v = self._flag(915)
        in_menu = room in ("PLACE_MENU", "ROOM_INITIALIZE", "PLACE_CONTACT", "")
        if not in_menu and (v or 0) >= 7:
            log("已在目标模式（room=%s flag915=%s），跳过进入动作" % (room, v))
            return True
        for c in self.entry_cmds:
            log("  进入动作: %s" % c)
            try:
                self.n.cmd(c, timeout=12.0)
            except Exception as e:
                log("  进入动作失败: %s" % e)
            time.sleep(1.5)
        time.sleep(2.0)
        self.n.ensure()
        log("  进入后: room=%s flag915=%s" % (self._room_name(), self._flag(915)))
        return True

    def _room_name(self) -> str:
        try:
            return str(self.n.state().get("room") or "")
        except Exception:
            return "?"

    # ---------------- 房间列表 ----------------
    def get_rooms(self) -> list:
        t0 = time.time() - 1.0
        self.n.cmd("rooms", timeout=10.0)
        time.sleep(0.3)
        rj = self.n.read_json_newest("rooms.json", min_mtime=t0)
        if not rj:
            rj = self.n.read_json_newest("rooms.json")
        if not rj:
            raise RuntimeError("拿不到 rooms.json")
        items = rj.get("items") or []
        return items

    # ---------------- 单房间采集 ----------------
    def visit(self, idx: int, name: str, t_begin: float) -> dict:
        """warp 进房间并采集。返回记录（未落盘）。"""
        rec = {
            "chapter": self.chapter, "mode": self.mode,
            "idx": idx, "name": name,
            "t": round(time.time() - t_begin, 1),
            "ok": False, "reason": "",
        }
        f0 = self.n.frame()
        try:
            start_idx = int(self.n.state().get("roomIdx", -1))
        except Exception:
            start_idx = -1
        if self.pre_warp:
            for c in self.pre_warp:
                try:
                    self.n.cmd(c, timeout=6.0)
                except Exception:
                    pass
        out = self.n.cmd("warp " + name + (" raw" if self.raw else ""), timeout=self.warp_timeout)
        rec["warp_out"] = re.sub(r"\s+", " ", out or "")[:200]
        if self.post_warp:
            for c in self.post_warp:
                try:
                    self.n.cmd(c, timeout=6.0)
                except Exception:
                    pass

        # 等房间到位；同时尽早发现 Code Error，对话框一出现就判定，不必等满 warp_timeout
        st = None
        t_w = time.time()
        end = t_w + self.warp_timeout
        prev_cur = None
        stable_since = None
        changed = False
        while time.time() < end:
            try:
                st = self.n.state()
            except Exception:
                st = None
            if st and int(st.get("roomIdx", -1)) == idx:
                break
            cur = int(st.get("roomIdx", -1)) if st else None
            # 房间号真的变过（不是还停在上一个房间）才算 redirect 判定的起点
            if cur is not None and cur != start_idx:
                changed = True
            if cur is not None and cur != prev_cur:
                prev_cur = cur
                stable_since = time.time()
            elif changed and stable_since and cur != idx and (time.time() - stable_since) > 0.9:
                # 已经稳定落在别的房间上 0.9 秒 ⇒ 判定 creation_code_redirect，不等满 warp_timeout
                break
            if time.time() - t_w > 2.0 and not self.n.alive(max_age=3.0):
                break
            time.sleep(0.12)
        if not st or int(st.get("roomIdx", -1)) != idx:
            # 没进到目标房间：要么卡死，要么 warp 被吞
            if not self.n.alive(max_age=4.0):
                rec["reason"] = "crash_on_warp"
            else:
                rec["reason"] = "room_mismatch:%s" % (st.get("room") if st else "?")
            # 抓现场：卡在 "Code Error" 对话框时点 Copy 取错误原文（进程已退出则只有 alive=False）
            try:
                rec["crash"] = probe_error_dialog()
            except Exception as e:
                rec["crash"] = {"err": str(e)[:120]}
            return rec

        # 让房间跑一会儿（Create/Alarm/Step），验证它没在首帧崩
        time.sleep(0.15)
        f1 = self.n.frame()
        if f0 is not None and f1 is not None and f1 <= f0:
            rec["reason"] = "frame_stalled"
            return rec
        if not self.n.alive(max_age=4.0):
            rec["reason"] = "crash_after_enter"
            try:
                rec["crash"] = probe_error_dialog()
            except Exception as e:
                rec["crash"] = {"err": str(e)[:120]}
            return rec

        # 强制写一份最新 state（含 flags 全表）
        self.n.cmd("state", timeout=4.0)
        time.sleep(0.1)
        st = self.n.state()
        if int(st.get("roomIdx", -1)) != idx:
            rec["reason"] = "room_flip_to:%s" % st.get("room")
            return rec

        rec.update({
            "room": st.get("room"), "roomIdx": st.get("roomIdx"),
            "w": st.get("roomW"), "h": st.get("roomH"),
            "frame": st.get("frame"),
            "inst_n": st.get("instances"),
            "plot": st.get("plot"), "dz": st.get("darkzone"),
            "chapter_flag": st.get("chapter"),
            "player": st.get("player"),
            "party": [p.get("hp") for p in (st.get("party") or [])],
            "msg": [m for m in (st.get("msg") or []) if m and m.strip()][:2],
            "choice": st.get("choice"),
            "flags": nonzero_flags(st.get("flags")),
        })
        # 章号校验：跨章快照曾无条件改写 global.chapter，必须当场判失败（否则会记成 ok 的假数据）
        try:
            _chv = int(st.get("chapter"))
        except Exception:
            _chv = None
        if _chv is not None and _chv != self.chapter:
            rec["reason"] = "wrong_chapter:%s" % _chv
            return rec

        # 实例清单
        t_inst = time.time() - 0.5
        self.n.cmd("instances", timeout=4.0)
        inst = self.n.read_json_newest("instances.json", min_mtime=t_inst)
        rec["objs"] = room_objs(inst)
        rec["inst_listed"] = inst.get("n") if inst else None

        # 快照（自动采集会在房间变化且无快照时写 room_<idx>.json）
        rec["snap"] = any(
            os.path.exists(os.path.join(self.snap_dir(d), "room_%d.json" % idx))
            or os.path.exists(os.path.join(d, "snap", "room_%d.json" % idx))
            for d in agent_dir_candidates()
        )
        rec["snap_policy"] = self.snap_policy
        rec["ok"] = True
        return rec

    # ---------------- 主循环 ----------------
    def run(self, only_rooms=None, limit=None):
        ensure_dirs()
        path = data_path(self.chapter, self.mode)
        done = load_done(path, self.max_attempts, retry=self.retry)
        t_begin = time.time()

        if not self.boot_if_needed():
            log("启动/接管失败")
            return 1
        if not self.goto_chapter():
            log("进章节失败")
            return 1
        if not self.apply_entry():
            log("进入动作失败")
            return 1

        # 快照策略要在第一次 warp 之前定下来（fresh-snap 会移走 snap/ch<N>/）
        self.apply_fresh_snap()

        rooms = self.get_rooms()
        log("chapter%d 房间数=%d，已完成=%d" % (self.chapter, len(rooms), len(done)))

        todo = []
        for it in sorted(rooms, key=lambda x: int(x.get("idx", 0))):
            idx, name = int(it.get("idx", 0)), it.get("name")
            if only_rooms and name not in only_rooms and str(idx) not in only_rooms:
                continue
            if (idx, name) in done:
                self.stats["skip"] += 1
                continue
            todo.append((idx, name))
        if limit:
            todo = todo[:limit]
        log("本轮待跑 %d 个房间" % len(todo))

        for k, (idx, name) in enumerate(todo, 1):
            try:
                rec = self.visit(idx, name, t_begin)
            except Exception as e:
                rec = {"chapter": self.chapter, "mode": self.mode, "idx": idx,
                       "name": name, "ok": False, "reason": "exception:%s" % e,
                       "tb": traceback.format_exc()[-600:]}
            append_rec(path, rec)
            if rec.get("ok"):
                self.stats["ok"] += 1
                self.consecutive_crash = 0
            else:
                self.stats["fail"] += 1
                log("  FAIL %d %s -> %s" % (idx, name, rec.get("reason")))
                c = rec.get("crash") or {}
                if c.get("parsed"):
                    log("       原因: %s" % json.dumps(c["parsed"], ensure_ascii=False))
                if str(rec.get("reason", "")).startswith("wrong_chapter"):
                    # 章号错乱 ⇒ 进程还活着但状态不对，直接重启回目标章，不记 crash 之外的东西
                    self.stats["crash"] += 1
                    self.consecutive_crash += 1
                    if self.restart:
                        if not self.recover():
                            log("恢复失败，中止")
                            break
                    continue
                if rec.get("reason", "").startswith(("crash", "frame_stalled", "room_mismatch")):
                    if not self.n.alive(max_age=5.0):
                        self.stats["crash"] += 1
                        self.consecutive_crash += 1
                        if self.restart:
                            if not self.recover():
                                log("恢复失败，中止")
                                break
                        else:
                            log("检测到崩溃，--no-restart 下中止")
                            break
            if k % 10 == 0 or k == len(todo):
                log("[%d/%d] ok=%d fail=%d skip=%d crash=%d 速率=%.2fs/房间" % (
                    k, len(todo), self.stats["ok"], self.stats["fail"],
                    self.stats["skip"], self.stats["crash"],
                    (time.time() - t_begin) / max(1, k)))
        log("结束：%s" % json.dumps(self.stats, ensure_ascii=False))
        return 0 if self.stats["fail"] == 0 else 2


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, required=True)
    ap.add_argument("--mode", default="normal", choices=["normal", "bside"])
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--rooms", default="")
    ap.add_argument("--retry", action="store_true")
    ap.add_argument("--no-restart", action="store_true")
    ap.add_argument("--list-rooms", action="store_true")
    ap.add_argument("--entry", default="",
                    help="进章节后要执行的命令，用 | 分隔，如 'input tap z|setflag 915 20'")
    ap.add_argument("--slot", type=int, default=-1, help="B 面：先按 down N 次选中第 N 个存档槽再按 z")
    ap.add_argument("--raw", action="store_true", help="warp 时不应用剧情快照")
    ap.add_argument("--pre-warp", default="", help="每次 warp 前执行的命令，用 | 分隔")
    ap.add_argument("--post-warp", default="", help="每次 warp 后执行的命令，用 | 分隔")
    ap.add_argument("--fresh-snap", action="store_true",
                    help="跑之前把 snap/ch<N>/ 整个移到 snap/ch<N>.pre-<时间戳>/（不删），保证本轮无旧快照")
    a = ap.parse_args(argv[1:])

    entry = [c for c in a.entry.split("|") if c.strip()]
    if a.slot >= 0:
        entry = ["input tap down"] * a.slot + ["input tap z", "setflag 915 20"]

    pre = [c for c in (a.pre_warp or "").split("|") if c.strip()]
    post = [c for c in (a.post_warp or "").split("|") if c.strip()]
    t = Traverser(a.chapter, a.mode, restart=not a.no_restart, retry=a.retry,
                  entry_cmds=entry, raw=a.raw, pre_warp=pre, post_warp=post,
                  fresh_snap=a.fresh_snap)
    if a.list_rooms:
        if not t.boot_if_needed():
            log("启动/接管失败"); return 1
        if not t.goto_chapter():
            log("进章节失败"); return 1
        for it in t.get_rooms():
            print("%5d  %s" % (int(it.get("idx", 0)), it.get("name")))
        return 0
    only = [s for s in a.rooms.split(",") if s.strip()] if a.rooms else None
    return t.run(only_rooms=only, limit=a.limit)


if __name__ == "__main__":
    sys.exit(main(sys.argv))