#!/usr/bin/env python3
"""
agentctl.py —— Neutraled Agent 通道的客户端（游戏侧协议的另一半）

设计目标：让「另一个 AI / 脚本」在不看截图、不接键盘鼠标的前提下驱动 DELTARUNE：
读结构化状态、发指令、注入按键、暂停步进。

协议（全部是文件，Neutraled/agent/ 下）：
    mode.flag        存在 = 游戏进入 Agent 模式（默认独占：真实键全部吞掉）
    heartbeat.txt    客户端每 <30s 改写一次（内容任意变化）；游戏 30s 未变则自动解除独占
    inbox.txt        "#<seq>" + 每行一条命令；seq 必须单调递增
    outbox.ndjson    每行 {"seq","i","cmd","out"}；out 是命令的控制台输出（可能多行）
    state.json       游戏每 1s 覆写一次的状态快照（单行 JSON）
    event.log        游戏侧事件（on/off/f12/心跳超时/consume 记录）

★ 两个 agent 目录（重要）：GameMaker 的**文件沙箱**只影响写，不影响读。
    · chapter scope（进了某一章）：写落在**游戏根**/Neutraled/agent/
    · root scope（章节选择器）：写落在 %LOCALAPPDATA%/DELTARUNE/Neutraled/agent/
  所以本客户端**双目录都写、读最新的一份**：切 scope 也不会失联。

用法：
    from agentctl import Agent
    a = Agent()                  # 自动定位游戏根（可用环境变量 DELTARUNE_DIR 覆盖）
    a.ensure()                   # 建 mode.flag（进入 Agent 模式）
    print(a.state()["room"])
    print(a.send("warp room_krisroom"))
    print(a.send("input", "tap", "z"))
    a.release()                  # 删 mode.flag（彻底退出）

命令行：
    python agentctl.py state
    python agentctl.py send "warp room_krisroom"
    python agentctl.py watch 10          # 每 0.5s 打印一次房间/帧号
    python agentctl.py frozen 2.5        # state.json 2.5s 没更新 = frozen（Code Error/卡死）
    python agentctl.py restart 2 1       # 杀进程重启 -> 过章节选择 -> 选槽 1 -> 进游戏
"""
from __future__ import annotations

import json
import os
import sys
import time

# ★ Chinese output (console help / skip text / msg text are all Chinese): on Windows Python writes stdout with the
#   locale encoding (cp936) by default, which PowerShell / IDEs read as UTF-8 and turn into mojibake.
#   This forces UTF-8 so both players and scripts see proper Chinese (Python 3.7+).
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

DEFAULT_GAME = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE"


def game_root() -> str:
    return os.environ.get("DELTARUNE_DIR", DEFAULT_GAME)


def _sandbox_agent_dir() -> str:
    base = os.environ.get("LOCALAPPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Local")
    return os.path.join(base, "DELTARUNE", "Neutraled", "agent")


class Agent:
    def __init__(self, root: str | None = None, timeout: float = 8.0):
        self.root = root or game_root()
        self.dir = os.path.join(self.root, "Neutraled", "agent")
        # Two directories: game root (chapter scope) + sandbox (root scope)
        dirs = [self.dir, _sandbox_agent_dir()]
        self.dirs: list[str] = []
        for d in dirs:
            key = os.path.normcase(os.path.normpath(d))
            if key not in [os.path.normcase(os.path.normpath(x)) for x in self.dirs]:
                self.dirs.append(d)
        self.timeout = timeout
        # The sequence number must be monotonic across processes: the game only executes batches with seq > the previous one, so a client restarting from 1 is blocked by the old sequence number.
        # Use a "millisecond timestamp" as the base: naturally larger than any past run (and still far below the precision limit of GML real).
        self._seq = int(time.time() * 1000)
        # Outbox read position per directory (history is skipped at init)
        self._pos: dict[str, int] = {}
        for d in self.dirs:
            try:
                os.makedirs(d, exist_ok=True)
            except OSError:
                pass
            p = os.path.join(d, "outbox.ndjson")
            if os.path.exists(p):
                self._pos[p] = os.path.getsize(p)

    # ---------- Files ----------
    def _p(self, name: str) -> str:
        """主目录里的路径（兼容旧脚本；读写请用 _write/_read）。"""
        return os.path.join(self.dir, name)

    def _all_paths(self, name: str) -> list[str]:
        return [os.path.join(d, name) for d in self.dirs]

    def _write(self, name: str, text: str) -> None:
        """两处都写：哪个 scope 生效，另一边就当备份。"""
        for p in self._all_paths(name):
            try:
                os.makedirs(os.path.dirname(p), exist_ok=True)
                with open(p, "w", encoding="ascii", newline="\n") as f:
                    f.write(text)
            except OSError:
                pass

    def _latest(self, name: str) -> str | None:
        best, best_t = None, -1.0
        for p in self._all_paths(name):
            try:
                t = os.path.getmtime(p)
            except OSError:
                continue
            if t > best_t:
                best, best_t = p, t
        return best

    def _read(self, name: str) -> str:
        p = self._latest(name)
        if not p:
            return ""
        try:
            with open(p, "r", encoding="ascii", errors="replace") as f:
                return f.read()
        except OSError:
            return ""

    # ---------- Lifecycle ----------
    def ensure(self) -> None:
        # Clear the inbox left over from the previous round, otherwise the game replays the old commands as soon as it starts (clear both places)
        self._write("inbox.txt", "")
        self._write("mode.flag", "on")
        self.heartbeat()

    def release(self) -> None:
        for p in self._all_paths("mode.flag"):
            try:
                os.remove(p)
            except OSError:
                pass

    def heartbeat(self) -> None:
        self._write("heartbeat.txt", f"hb-{time.time():.3f}")

    def is_on(self) -> bool:
        alive = any(os.path.exists(p) for p in self._all_paths("mode.flag"))
        return alive and "on @" in self._read("event.log")

    # ---------- State ----------
    def state(self, retries: int = 20) -> dict:
        for _ in range(retries):
            raw = self._read("state.json")
            if raw.strip():
                try:
                    return json.loads(raw)
                except json.JSONDecodeError:
                    pass
            time.sleep(0.15)
        raise RuntimeError(f"state.json 不可解析（{self._all_paths('state.json')}）")

    def wait_frame(self, inc: int = 5, timeout: float | None = None) -> dict:
        """等到帧号至少前进 inc（确认游戏还在跑）。"""
        timeout = timeout or self.timeout
        start = self.state()["frame"]
        deadline = time.time() + timeout
        while time.time() < deadline:
            time.sleep(0.1)
            st = self.state()
            if st["frame"] >= start + inc:
                return st
        raise TimeoutError("游戏帧号没有前进（游戏卡死？）")

    # ---------- Commands ----------
    def send(self, *cmds: str, timeout: float | None = None) -> list[dict]:
        """发一批命令，返回这一批的 outbox 记录（可能为空 = 游戏暂停/未响应）。"""
        timeout = timeout or self.timeout
        self._seq += 1
        seq = self._seq
        lines = [f"#{seq}"] + [c for c in cmds if c.strip()]
        self._write("inbox.txt", "\n".join(lines))
        self.heartbeat()

        deadline = time.time() + timeout
        while time.time() < deadline:
            time.sleep(0.12)
            recs = self._drain_outbox()
            got = [r for r in recs if r.get("seq") == seq]
            if got:
                return got
            self.heartbeat()
        return []

    def _drain_outbox(self) -> list[dict]:
        out: list[dict] = []
        for d in self.dirs:
            p = os.path.join(d, "outbox.ndjson")
            if not os.path.exists(p):
                continue
            try:
                size = os.path.getsize(p)
            except OSError:
                continue
            pos = self._pos.get(p)
            if pos is None:
                self._pos[p] = size
                continue
            if size < pos:      # File was rebuilt/truncated (reopened after a scope switch)
                pos = 0
            try:
                with open(p, "r", encoding="ascii", errors="replace") as f:
                    f.seek(pos)
                    for line in f:
                        line = line.strip()
                        if not line:
                            continue
                        try:
                            out.append(json.loads(line))
                        except json.JSONDecodeError:
                            pass
                    self._pos[p] = f.tell()
            except OSError:
                continue
        return out

    def events(self) -> str:
        return self._read("event.log")

    # ---------- Liveness / crash recovery ----------
    # Background: when the game hits GameMaker's Code Error dialog, **the whole game loop stalls**,
    # state.json is no longer refreshed, but the old content is still in the file — reading state() alone yields a stale snapshot,
    # which is misread as "the game is still alive". So liveness must be judged by state.json's mtime, not its content.
    def state_mtime(self) -> float:
        """state.json 最近一次写入的 unix 时间（0 = 两个目录里都没有）。"""
        best = 0.0
        for p in self._all_paths("state.json"):
            try:
                best = max(best, os.path.getmtime(p))
            except OSError:
                pass
        return best

    # ---------- Live instance details ----------
    def instances(self, timeout: float = 12.0, settle: float = 3.0) -> dict:
        """房间里每个实例的明细：{n, room, items: [{obj, x, y, idx, depth, img}]}。

        ★ 坑（实测 2026-11-18）：instances.json 是 commands 侧异步写盘的，
        send("instances") 返回后**立刻读常常还是上一份文件**——读到 13 秒前的位置，
        于是把「角色在走」误判成「角色不动」。这里记 mtime 前后对比，等文件真的
        刷新才返回；超时返当前内容并置 stale=True。
        """
        def mtime() -> float:
            best: float = 0.0
            for q in self._all_paths("instances.json"):
                try:
                    best = max(best, os.path.getmtime(q))
                except OSError:
                    pass
            return best

        before = mtime()
        self.send("instances", timeout=timeout)
        deadline = time.time() + settle
        fresh = False
        while time.time() < deadline:
            self.heartbeat()          # Keep the heartbeat alive while waiting, otherwise the exclusive lock expires after 30s
            if mtime() > before + 1e-6:
                fresh = True
                break
            time.sleep(0.05)
        raw = self._read("instances.json")
        try:
            data = json.loads(raw) if raw.strip() else {}
        except json.JSONDecodeError:
            data = {}
        if not isinstance(data, dict):
            data = {}
        data.setdefault("n", 0)
        data.setdefault("room", "")
        data.setdefault("items", [])
        data["stale"] = not fresh
        return data

    def player(self) -> dict | None:
        """当前 obj_mainchara 实例（x/y/depth/img），不在房间里返回 None。"""
        for it in self.instances().get("items", []):
            if it.get("obj") == "obj_mainchara":
                return it
        return None

    def is_frozen(self, seconds: float = 2.5) -> bool:
        """state.json 超过 seconds 秒没更新 = 游戏停了（Code Error / 卡死 / 未启动）。"""
        mt = self.state_mtime()
        return mt <= 0 or (time.time() - mt) > seconds

    def wait_room(self, name: str | None = None, timeout: float = 60.0,
                  poll: float = 0.4) -> dict:
        """等到 room 变成 name（name=None = 等任意非 PLACE_* 的游戏内房间）。"""
        deadline = time.time() + timeout
        last: dict = {}
        while time.time() < deadline:
            try:
                st = self.state(retries=2)
            except RuntimeError:
                time.sleep(poll)
                continue
            last = st
            self.heartbeat()   # Even long waits must keep the heartbeat alive, otherwise the game releases the exclusive lock after 30s
            room = st.get("room") or ""
            if name is None:
                if room and not room.startswith("PLACE_"):
                    return st
            elif room == name:
                return st
            time.sleep(poll)
        return last

    def _eval_last(self, gml: str, timeout: float = 10.0) -> str:
        """执行 eval 并返回末行（成功时形如 '= 值'，失败时是命令回显）。"""
        try:
            res = self.send("eval " + gml, timeout=timeout)
        except RuntimeError:
            return ""
        text = "".join(x.get("out", "") for x in res)
        lines = [l.strip() for l in text.splitlines() if l.strip()]
        return lines[-1] if lines else ""

    def has_writer(self) -> bool:
        """房间里是否还有 obj_writer（有 = 对白还没推完）。"""
        return self._eval_last('gml.inst_first("obj_writer")') != "= -4"

    def wait_control(self, timeout: float = 45.0) -> dict:
        """等角色真正拿到操作权：反复推 Z，直到 obj_writer 消失。

        为什么需要：warp / snap restore 只还原剧情量（plot / flags / 队伍），
        不还原剧情控制器进度与对白队列 —— 跳进去常常停在对白框上，此时任何
        方向输入都被吞掉，walk 会误报「卡住」（2026-11-18 实测：warp 到
        room_krisroom 后按 45 次 Z 都不动，对白一推完立刻恢复）。

        返回 {"writer": 还有对白框, "pushed": 推了几轮, "player": {...}|None}。
        """
        deadline = time.time() + timeout
        pushed = 0
        while time.time() < deadline:
            if not self.has_writer():
                break
            try:
                self.send("input repeat z 30 8", timeout=6)
            except RuntimeError:
                pass
            pushed += 1
            time.sleep(0.65)
        return {"writer": self.has_writer(), "pushed": pushed, "player": self.player()}

    def relaunch(self, chapter: int = 2, slot: int = 0, timeout: float = 240.0,
                 restart: bool = True) -> dict:
        """（可选先杀进程）重启游戏，并自动过「章节选择 -> 存档槽」进游戏。

        返回最后一次读到的 state；`state["room"]` 不是 PLACE_* 就算成功。
        依赖 mode.flag 仍在（Agent 模式开机即接管），所以不会打断人工操作太久。
        """
        import subprocess

        if restart:
            subprocess.run(["taskkill", "/F", "/IM", "DELTARUNE.exe"], capture_output=True)
            t0 = time.time()
            while time.time() - t0 < 25:
                r = subprocess.run(["tasklist", "/FI", "IMAGENAME eq DELTARUNE.exe"],
                                   capture_output=True, text=True, errors="replace")
                if "DELTARUNE.exe" not in r.stdout:
                    break
                time.sleep(0.5)
            before = self.state_mtime()
            subprocess.run(["powershell", "-NoProfile", "-Command",
                            "Start-Process 'steam://rungameid/1671210'"], capture_output=True)
            t0 = time.time()
            while time.time() - t0 < timeout and self.state_mtime() <= before:
                time.sleep(1.0)

        self.ensure()        # Clear commands left over from the previous round, otherwise they are replayed on startup
        self._pos.clear()    # The outbox may be rewritten by a new instance, so the read position must be recomputed

        # Boot flow: PLACE_CHAPTER_SELECT_2x -> (chapter select) -> room_legend -> PLACE_MENU (save slot)
        #           -> (slot select) -> in-game room. legend is not "entering the game", so do not return at that step.
        deadline = time.time() + timeout
        tapped_chapter = False
        tapped_slot = False
        st: dict = {}
        while time.time() < deadline:
            try:
                st = self.state(retries=2)
            except RuntimeError:
                time.sleep(0.5)
                continue
            room = st.get("room") or ""
            up = room.upper()
            self.heartbeat()   # Same as above: the heartbeat must not be dropped during navigation
            if "CHAPTER_SELECT" in up and not tapped_chapter:
                for _ in range(max(0, chapter - 1)):
                    self.send("input tap down 8", timeout=15)
                    time.sleep(0.5)
                self.send("input tap enter 8", timeout=15)
                tapped_chapter = True
            elif up.startswith("PLACE_") and "CHAPTER_SELECT" not in up and not tapped_slot:
                for _ in range(max(0, slot)):
                    self.send("input tap down 8", timeout=15)
                    time.sleep(0.5)
                self.send("input tap enter 8", timeout=15)
                tapped_slot = True
            elif tapped_slot and room and not up.startswith("PLACE_") and "LEGEND" not in up:
                return st
            time.sleep(0.5)
        return st


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print(__doc__)
        return 1
    a = Agent()
    cmd = argv[1]
    if cmd == "state":
        st = a.state()
        slim = {k: st[k] for k in ("frame", "scope", "room", "roomIdx", "exclusive", "paused", "chapter", "plot") if k in st}
        print(json.dumps(slim, ensure_ascii=False, indent=2))
        return 0
    if cmd == "send":
        recs = a.send(" ".join(argv[2:]))
        for r in recs:
            print(r.get("out", ""))
        return 0 if recs else 2
    if cmd == "frozen":
        secs = float(argv[2]) if len(argv) > 2 else 2.5
        print("frozen" if a.is_frozen(secs) else "alive")
        return 0
    if cmd == "restart":
        ch = int(argv[2]) if len(argv) > 2 else 2
        sl = int(argv[3]) if len(argv) > 3 else 0
        st = a.relaunch(chapter=ch, slot=sl)
        print(json.dumps({k: st.get(k) for k in ("room", "chapter", "plot", "frame")},
                         ensure_ascii=False))
        return 0
    if cmd == "watch":
        n = int(argv[2]) if len(argv) > 2 else 10
        for _ in range(n):
            st = a.state()
            print(f"frame={st['frame']:5d} room={st['room']:<28s} exclusive={st['exclusive']} paused={st['paused']}")
            a.heartbeat()
            time.sleep(0.5)
        return 0
    print(f"未知命令: {cmd}")
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
