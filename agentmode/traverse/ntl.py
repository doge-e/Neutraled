# -*- coding: utf-8 -*-
"""ntl.py — thin Agent wrapper used by traverse (reuses tools/agentctl.py, does not reimplement the protocol).

Usage:
    from ntl import Ntl
    n = Ntl()
    n.ensure()                 # create mode.flag + clear inbox + heartbeat
    n.state()                  # structured state (with the full flags table)
    n.cmd("warp room_krisroom")# send one command, return the output text
    n.alive()                  # whether state.stamp is still moving
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import time

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
GAME_ROOT = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE"
TOOLS = os.path.join(REPO, "tools")
if TOOLS not in sys.path:
    sys.path.insert(0, TOOLS)

from agentctl import Agent  # noqa: E402


def agent_dir_candidates():
    d = os.path.join(GAME_ROOT, "Neutraled", "agent")
    la = os.environ.get("LOCALAPPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Local")
    return [d, os.path.join(la, "DELTARUNE", "Neutraled", "agent")]


def newest_of(name: str) -> str | None:
    best, bt = None, -1.0
    for d in agent_dir_candidates():
        p = os.path.join(d, name)
        try:
            t = os.path.getmtime(p)
        except OSError:
            continue
        if t > bt:
            best, bt = p, t
    return best


class Ntl:
    def __init__(self, timeout: float = 6.0):
        self.a = Agent(timeout=timeout)
        self.timeout = timeout

    # ---------- lifecycle ----------
    def ensure(self):
        self.a.ensure()

    def release(self):
        self.a.release()

    def heartbeat(self):
        self.a.heartbeat()

    # ---------- reads ----------
    def state(self) -> dict:
        return self.a.state()

    def stamp_age(self) -> float:
        p = newest_of("state.stamp")
        if not p:
            return 1e9
        return time.time() - os.path.getmtime(p)

    def alive(self, max_age: float = 6.0) -> bool:
        return self.stamp_age() <= max_age

    def read_json_newest(self, name: str, min_mtime: float = 0.0) -> dict | None:
        p = newest_of(name)
        if not p or os.path.getmtime(p) < min_mtime:
            return None
        try:
            with open(p, "r", encoding="ascii", errors="replace") as f:
                return json.loads(f.read())
        except (OSError, json.JSONDecodeError):
            return None

    # ---------- writes ----------
    def cmd(self, *cmds: str, timeout: float | None = None) -> str:
        recs = self.a.send(*cmds, timeout=timeout or self.timeout)
        return "\n".join((r.get("out") or "") for r in recs)

    def frame(self) -> int | None:
        try:
            return int(self.state().get("frame", 0))
        except Exception:
            return None

    def wait_frame(self, inc: int = 5, timeout: float = 8.0) -> bool:
        try:
            self.a.wait_frame(inc, timeout)
            return True
        except Exception:
            return False

    def wait_for(self, pred, timeout: float = 8.0, poll: float = 0.12):
        """Poll state until pred(state) is true; return the state or None."""
        end = time.time() + timeout
        last = None
        while time.time() < end:
            try:
                st = self.state()
                last = st
                if pred(st):
                    return st
            except Exception:
                pass
            self.a.heartbeat()
            time.sleep(poll)
        return last

    # ---------- process ----------
    @staticmethod
    def game_pid():
        try:
            out = subprocess.run(
                ["tasklist", "/FI", "IMAGENAME eq DELTARUNE.exe", "/FO", "CSV", "/NH"],
                capture_output=True, text=True, timeout=15,
            ).stdout
        except Exception:
            return None
        for line in out.splitlines():
            parts = [p.strip('"') for p in line.split('","')]
            if len(parts) >= 2 and parts[0].lower().startswith("deltarune"):
                try:
                    return int(parts[1])
                except ValueError:
                    pass
        return None

    @staticmethod
    def kill_game():
        subprocess.run(["taskkill", "/F", "/IM", "DELTARUNE.exe"],
                       capture_output=True, text=True, timeout=20)
        time.sleep(1.0)

    @staticmethod
    def start_game():
        exe = os.path.join(GAME_ROOT, "DELTARUNE.exe")
        subprocess.Popen([exe], cwd=GAME_ROOT, close_fds=True)
        return exe


def main(argv):
    n = Ntl()
    if len(argv) >= 2 and argv[1] == "ensure":
        n.ensure()
        print("ensured; stamp_age=%.2f" % n.stamp_age())
        return 0
    if len(argv) >= 2 and argv[1] == "release":
        n.release()
        print("released")
        return 0
    if len(argv) >= 2 and argv[1] == "send":
        n.a.ensure()
        out = n.cmd(*argv[2:])
        print(out)
        return 0
    # default: print a compact state
    st = n.state()
    keys = ("frame", "scope", "room", "roomIdx", "instances", "paused", "exclusive",
            "chapter", "plot", "darkzone", "fps")
    print(json.dumps({k: st.get(k) for k in keys}, ensure_ascii=False))
    print("msg:", json.dumps(st.get("msg"), ensure_ascii=False)[:400])
    print("flagLen:", st.get("flagLen"), "stamp_age=%.2f" % n.stamp_age())
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
