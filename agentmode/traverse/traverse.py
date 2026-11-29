# -*- coding: utf-8 -*-
"""traverse.py — Neutraled real-game room traverser (normal route / B-side, ch1-ch5).

Capabilities:
  · Take over the game (start it if needed) → go to the target chapter → advance room by room via warp
  · Collect per room: state (incl. non-zero flag table) / instances / current dialogue / snapshot presence
  · Judge real-game reachability: room id matches + frame counter advancing + no crash
  · Write JSONL (one line per room), resumable (existing lines skipped)
  · On crash (Code Error / hang) automatically restart the game and continue

Usage:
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
    """Grab window titles / child control text of the DELTARUNE process — used to attribute Code Errors."""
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


# ch1 rooms that crash on a bare warp (from the 2026-11-17 full traversal; see the crash-attribution section of docs/SURVEY_FULL.md)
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
    """Extract the four elements object/event/variable/script from GameMaker Code Error text."""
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
    """If the process is stuck on the GameMaker "Code Error" dialog: click Copy to get the raw error text, return an attribution dict.

    Returns {} when there is no dialog (process exited or healthy). Fields: pid/title/err_text/parsed.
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
        # Prefer WM_GETTEXT to read the Edit control directly (works across processes, no clipboard contamination); fall back to Copy→clipboard only if that fails
        res = CT.error_text(pid, dlg)
        txt = (res.get("text") or "").strip()
        return {"alive": True, "pid": pid, "dialog": CT.W.text(dlg),
                "how": res.get("source"), "err_text": txt[:3000],
                "parsed": parse_gml_error(txt)}
    except Exception as e:
        return {"alive": True, "pid": pid, "err": str(e)[:120]}


def load_done(path: str, max_attempts: int, retry: bool) -> dict:
    """Read existing JSONL: return {(idx,name): attempts}."""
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
            # ok rooms are skipped forever; failed rooms are counted by attempts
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
    """Fold instances.json into [[obj, count], ...], sorted by object name."""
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
        self.fresh_snap = fresh_snap        # before running, move snap/ch<N>/ to snap/ch<N>.pre-<timestamp>/
        self.snap_policy = "keep"           # keep | fresh-snap (written into every record)
        self.raw = raw                      # do not apply the story snapshot on warp (B-side must keep flag[915])
        self.pre_warp = list(pre_warp or [])   # sent before every warp (e.g. setflag 915 20)
        self.post_warp = list(post_warp or [])  # sent again after warp
        # Actions to run after entering the chapter / after crash recovery (B-side: pick save slot + force flag[915]).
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

    # ---------------- Snapshot policy ----------------
    def snap_dir(self, d: str) -> str:
        """Per-chapter isolated snapshot directory: <agent>/snap/ch<N>/"""
        return os.path.join(d, "snap", "ch%d" % self.chapter)

    def _log_snap_policy(self, detail: str):
        """Append a line to logs/snap-policy.log so later you can see under which snapshot environment some data was collected."""
        try:
            os.makedirs(LOG_DIR, exist_ok=True)
            p = os.path.join(LOG_DIR, "snap-policy.log")
            with open(p, "a", encoding="utf-8") as f:
                f.write("%s chapter%d %s %s %s\n" % (
                    time.strftime("%Y-%m-%d %H:%M:%S"), self.chapter, self.mode,
                    self.snap_policy, detail))
        except Exception as e:
            log("failed to write snap-policy.log: %s" % e)

    def apply_fresh_snap(self) -> str:
        """--fresh-snap: move the whole snap/ch<N>/ to snap/ch<N>.pre-<timestamp>/ (no deletion).

        Why it exists: after the per-chapter snapshot migration, old files from the "contamination" period
        can still be mixed in (the chapter number matches but the room does not, and the chapter check
        cannot catch that) ⇒ before re-running a chapter, clear its snapshot directory so every record of this round is collected with no old snapshots.
        """
        if not self.fresh_snap:
            self.snap_policy = "keep"
            self._log_snap_policy("reuse existing snapshots")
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
                # Keep only the most recent isolated directory so snap/ does not pile up dozens of ch<N>.pre-<timestamp> (lead's note);
                # only delete auto-named ones (ch<N>.pre-YYYYmmdd-HHMMSS), never touch manually named ones like ch1.pre-snapfix.
                snaproot = os.path.join(d, "snap")
                try:
                    pat = re.compile(r"^ch%d\.pre-\d{8}-\d{6}$" % self.chapter)
                    olds = [x for x in os.listdir(snaproot)
                            if pat.match(x) and x != os.path.basename(dst)]
                    for old in olds:
                        try:
                            shutil.rmtree(os.path.join(snaproot, old))
                            moved.append("removed old isolated directory snap/%s" % old)
                        except Exception:
                            pass
                except Exception:
                    pass
            except Exception as e:
                log("fresh-snap move failed %s: %s" % (src, e))
        self.snap_policy = "fresh-snap"
        detail = ("; ".join(moved) if moved
                  else "snap/ch%d does not exist (already empty)" % self.chapter)
        log("snapshot policy: fresh-snap — %s" % detail)
        self._log_snap_policy(detail)
        return detail

    # ---------------- Session ----------------
    def wait_alive(self, timeout: float = 120.0) -> bool:
        """Wait until state.stamp is fresh and the frame counter advances (used right after game start / chapter switch)."""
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
            log("game not running, starting DELTARUNE.exe")
            self.n.start_game()
            time.sleep(3.0)
        self.n.ensure()
        if self.wait_alive(60.0):
            return True
        # Process alive but the heartbeat is frozen — typically stuck in GameMaker's Code Error dialog after
        # a crash (the dialog blocks the main thread, state.stamp stops updating, yet the process has not exited); only killing and restarting works.
        log("heartbeat did not recover (most likely stuck in the Code Error dialog), killing and restarting")
        try:
            self.n.kill_game()
        except Exception as e:
            log("kill failed: %s" % e)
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
        # First wait until the game really runs and has left the root boot stage — commands sent too early are skipped by the inbox as history (AGENT_PROTOCOL §8)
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
            log("pre-switch wait failed: the game did not start ticking or is still on root")
            return False
        if self.in_chapter() == want and self._state_chapter() == self.chapter:
            return True
        log("switching chapter -> %d (current %s, global.chapter=%s)" % (self.chapter, self.in_chapter(), self._state_chapter()))
        self.n.cmd("goto %d" % self.chapter, timeout=10.0)
        end = time.time() + timeout
        while time.time() < end:
            self.n.heartbeat()
            if self.in_chapter() == want:
                if not self.wait_alive(60.0):
                    return False
                if self._state_chapter() == self.chapter:
                    return True
                log("scope is already %s but global.chapter=%s, keep waiting" % (want, self._state_chapter()))
            time.sleep(0.6)
        return False

    def recover(self) -> bool:
        """Crash recovery: kill process → restart → enter chapter."""
        self.stats["restart"] += 1
        log("recovery: killing the game and restarting")
        self.n.kill_game()
        time.sleep(1.5)
        if not self.boot_if_needed():
            log("recovery failed: the game is not responding")
            return False
        if not self.goto_chapter():
            log("recovery failed: could not get back to chapter%d" % self.chapter)
            return False
        log("recovery complete, current scope=%s room=%s" % (self.in_chapter(), self._room_name()))
        if not self.apply_entry():
            log("recovery failed: entry actions did not succeed")
            return False
        return True

    def _flag(self, i: int):
        try:
            fl = self.n.state().get("flags") or []
            return fl[i] if len(fl) > i else None
        except Exception:
            return None

    def apply_entry(self) -> bool:
        """Run entry_cmds after entering the chapter / after recovery (B-side: pick save slot + force flag[915]).

        Idempotent: if already in the target mode (not in a menu and flag[915] >= 7) it is skipped, so an
        extra z press does not trigger an interaction during gameplay.
        """
        if not self.entry_cmds:
            return True
        room = self._room_name()
        v = self._flag(915)
        in_menu = room in ("PLACE_MENU", "ROOM_INITIALIZE", "PLACE_CONTACT", "")
        if not in_menu and (v or 0) >= 7:
            log("already in target mode (room=%s flag915=%s), skipping entry actions" % (room, v))
            return True
        for c in self.entry_cmds:
            log("  entry action: %s" % c)
            try:
                self.n.cmd(c, timeout=12.0)
            except Exception as e:
                log("  entry action failed: %s" % e)
            time.sleep(1.5)
        time.sleep(2.0)
        self.n.ensure()
        log("  after entry: room=%s flag915=%s" % (self._room_name(), self._flag(915)))
        return True

    def _room_name(self) -> str:
        try:
            return str(self.n.state().get("room") or "")
        except Exception:
            return "?"

    # ---------------- Room list ----------------
    def get_rooms(self) -> list:
        t0 = time.time() - 1.0
        self.n.cmd("rooms", timeout=10.0)
        time.sleep(0.3)
        rj = self.n.read_json_newest("rooms.json", min_mtime=t0)
        if not rj:
            rj = self.n.read_json_newest("rooms.json")
        if not rj:
            raise RuntimeError("cannot get rooms.json")
        items = rj.get("items") or []
        return items

    # ---------------- Single-room collection ----------------
    def visit(self, idx: int, name: str, t_begin: float) -> dict:
        """Warp into the room and collect. Returns the record (not written to disk)."""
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

        # Wait for the room to arrive; also detect Code Error as early as possible — decide as soon as the dialog appears instead of waiting out warp_timeout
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
            # The room id must really have changed (not still sitting in the previous room) before redirect detection starts
            if cur is not None and cur != start_idx:
                changed = True
            if cur is not None and cur != prev_cur:
                prev_cur = cur
                stable_since = time.time()
            elif changed and stable_since and cur != idx and (time.time() - stable_since) > 0.9:
                # Settled on a different room for 0.9 s ⇒ treat as creation_code_redirect, do not wait out warp_timeout
                break
            if time.time() - t_w > 2.0 and not self.n.alive(max_age=3.0):
                break
            time.sleep(0.12)
        if not st or int(st.get("roomIdx", -1)) != idx:
            # Did not reach the target room: either hung or the warp was swallowed
            if not self.n.alive(max_age=4.0):
                rec["reason"] = "crash_on_warp"
            else:
                rec["reason"] = "room_mismatch:%s" % (st.get("room") if st else "?")
            # Capture the scene: when stuck on the "Code Error" dialog click Copy to get the raw error text (only alive=False if the process already exited)
            try:
                rec["crash"] = probe_error_dialog()
            except Exception as e:
                rec["crash"] = {"err": str(e)[:120]}
            return rec

        # Let the room run for a moment (Create/Alarm/Step) to verify it does not crash on the first frame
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

        # Force-write a fresh state (incl. the full flags table)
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
        # Chapter check: cross-chapter snapshots used to overwrite global.chapter unconditionally, so fail right here (otherwise bogus data would be recorded as ok)
        try:
            _chv = int(st.get("chapter"))
        except Exception:
            _chv = None
        if _chv is not None and _chv != self.chapter:
            rec["reason"] = "wrong_chapter:%s" % _chv
            return rec

        # Instance list
        t_inst = time.time() - 0.5
        self.n.cmd("instances", timeout=4.0)
        inst = self.n.read_json_newest("instances.json", min_mtime=t_inst)
        rec["objs"] = room_objs(inst)
        rec["inst_listed"] = inst.get("n") if inst else None

        # Snapshot (auto collection writes room_<idx>.json when the room changes and no snapshot exists)
        rec["snap"] = any(
            os.path.exists(os.path.join(self.snap_dir(d), "room_%d.json" % idx))
            or os.path.exists(os.path.join(d, "snap", "room_%d.json" % idx))
            for d in agent_dir_candidates()
        )
        rec["snap_policy"] = self.snap_policy
        rec["ok"] = True
        return rec

    # ---------------- Main loop ----------------
    def run(self, only_rooms=None, limit=None):
        ensure_dirs()
        path = data_path(self.chapter, self.mode)
        done = load_done(path, self.max_attempts, retry=self.retry)
        t_begin = time.time()

        if not self.boot_if_needed():
            log("start/takeover failed")
            return 1
        if not self.goto_chapter():
            log("failed to enter chapter")
            return 1
        if not self.apply_entry():
            log("entry actions failed")
            return 1

        # The snapshot policy must be fixed before the first warp (fresh-snap moves snap/ch<N>/ away)
        self.apply_fresh_snap()

        rooms = self.get_rooms()
        log("chapter%d rooms=%d, already done=%d" % (self.chapter, len(rooms), len(done)))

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
        log("%d rooms to run this round" % len(todo))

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
                    log("       reason: %s" % json.dumps(c["parsed"], ensure_ascii=False))
                if str(rec.get("reason", "")).startswith("wrong_chapter"):
                    # Wrong chapter ⇒ process is alive but the state is wrong; restart straight back to the target chapter, record nothing beyond the crash
                    self.stats["crash"] += 1
                    self.consecutive_crash += 1
                    if self.restart:
                        if not self.recover():
                            log("recovery failed, aborting")
                            break
                    continue
                if rec.get("reason", "").startswith(("crash", "frame_stalled", "room_mismatch")):
                    if not self.n.alive(max_age=5.0):
                        self.stats["crash"] += 1
                        self.consecutive_crash += 1
                        if self.restart:
                            if not self.recover():
                                log("recovery failed, aborting")
                                break
                        else:
                            log("crash detected, aborting under --no-restart")
                            break
            if k % 10 == 0 or k == len(todo):
                log("[%d/%d] ok=%d fail=%d skip=%d crash=%d rate=%.2fs/room" % (
                    k, len(todo), self.stats["ok"], self.stats["fail"],
                    self.stats["skip"], self.stats["crash"],
                    (time.time() - t_begin) / max(1, k)))
        log("finished: %s" % json.dumps(self.stats, ensure_ascii=False))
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
                    help="commands to run after entering the chapter, separated by |, e.g. 'input tap z|setflag 915 20'")
    ap.add_argument("--slot", type=int, default=-1, help="B-side: press down N times to select the N-th save slot, then press z")
    ap.add_argument("--raw", action="store_true", help="do not apply the story snapshot on warp")
    ap.add_argument("--pre-warp", default="", help="commands to run before every warp, separated by |")
    ap.add_argument("--post-warp", default="", help="commands to run after every warp, separated by |")
    ap.add_argument("--fresh-snap", action="store_true",
                    help="before running, move the whole snap/ch<N>/ to snap/ch<N>.pre-<timestamp>/ (no deletion) so this round has no old snapshots")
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
            log("start/takeover failed"); return 1
        if not t.goto_chapter():
            log("failed to enter chapter"); return 1
        for it in t.get_rooms():
            print("%5d  %s" % (int(it.get("idx", 0)), it.get("name")))
        return 0
    only = [s for s in a.rooms.split(",") if s.strip()] if a.rooms else None
    return t.run(only_rooms=only, limit=a.limit)


if __name__ == "__main__":
    sys.exit(main(sys.argv))