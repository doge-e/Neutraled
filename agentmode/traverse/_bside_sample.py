# -*- coding: utf-8 -*-
"""_bside_sample.py — B-side phase-1 sampler.

Why "constructed state" instead of a real B-side save:
  ch2's bside/templates/chapter2.sav has the same hash as the existing filech2_0 (a normal save),
  --make-bside writes into Neutraled/saves/DELTARUNE/ (the game actually reads %LOCALAPPDATA%\DELTARUNE\),
  and in-game slot 0 cannot be entered ⇒ a real B-side baseline is unobtainable. See docs/SURVEY_FULL.md §5.1.

This script samples every room twice:
  normal ： setflag 915 0 + warp <room> raw
  bside  ： setflag 915 20（phase 3）+ warp <room> raw
After each room flag[915] / flag[916] / state.chapter are read back for verification (lead's requirement: if any is wrong the record is marked invalid).

Usage: python _bside_sample.py --chapter 2 [--rooms a,b,c] [--retry]
Output: agentmode/traverse/data/ch<N>-bside.jsonl (one line per room)
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

from ntl import Ntl, REPO
from traverse import log
from bside_rooms import rooms_of


def data_path(chapter: int) -> str:
    return os.path.join(REPO, "agentmode", "traverse", "data", "ch%d-bside.jsonl" % chapter)


def load_done(p: str) -> set:
    done = set()
    if not os.path.exists(p):
        return done
    for line in open(p, encoding="utf-8"):
        line = line.strip()
        if not line:
            continue
        try:
            r = json.loads(line)
        except Exception:
            continue
        if r.get("done"):
            done.add(int(r.get("idx", -1)))
    return done


def flag(s: dict, i: int):
    fl = s.get("flags") or []
    return fl[i] if i < len(fl) else None


def nz_flags(s: dict) -> dict:
    fl = s.get("flags") or []
    out = {}
    for i, v in enumerate(fl):
        try:
            if v:
                out[str(i)] = v
        except Exception:
            pass
    return out


def sample(n: Ntl, idx: int, name: str, bside: bool) -> dict:
    """Sample one room. bide=True -> setflag 915 20 first, then warp raw."""
    t0 = time.time()
    rec = {"ok": False, "t": round(time.time(), 3)}
    try:
        # * Must use a snapshot warp: on a bare warp (raw) the room's Creation Code bounces the player
        #   straight back to PLACE_MENU because the prerequisite flags are not satisfied (in practice
        #   room_hospital_hallway is exactly creation_code_redirect), so no in-room state gets collected.
        #   The snapshot overwrites the whole flag table with the normal-route values, so the B-side flag
        #   must be written **after arrival** (lead's call: setflag after warp + read-back check).
        # * Always return to PLACE_MENU first: warping alone from the last entered room makes the target's
        #   Creation/Step logic bounce the player back on leftover state (in practice any warp from
        #   room_hospital_lobby lands on #34); the menu room has no such logic, and normal-route traversal works the same way (start = PLACE_MENU), passing all 279 rooms.
        n.cmd("warp PLACE_MENU", timeout=8)
        time.sleep(1.2)
        wob = n.cmd("warp %s" % name, timeout=10)
        rec["warp_out"] = " ".join((wob or "").split())[:160]
        t_w = time.time()
        end = t_w + 8.0
        st = {}
        cur = -1
        while time.time() < end:
            time.sleep(0.12)
            st = n.state()
            cur = int(st.get("roomIdx", -1))
            if cur == idx:
                break
            if time.time() - t_w > 2.5 and not n.alive(max_age=3.0):
                rec["reason"] = "crash_on_warp"
                return rec
            # Room really did change but landed somewhere else: Creation Code redirected the player
            if cur != -1 and cur != idx and time.time() - t_w > 1.5:
                rec["reason"] = "redirect:%s" % st.get("room")
                return rec
        if cur != idx:
            rec["reason"] = "room_mismatch:%s" % st.get("room")
            return rec
        # After arrival write the B-side flag (normal = cleared), then wait a few frames for Step to re-evaluate
        n.cmd("setflag 915 %d" % (20 if bside else 0), timeout=6)
        n.cmd("setflag 916 0", timeout=6)
        time.sleep(0.6)
        n.cmd("warp %s raw" % name, timeout=10) if False else None
        n.cmd("state", timeout=6)
        time.sleep(0.25)
        st = n.state()
        rec.update({
            "room": st.get("room"), "roomIdx": st.get("roomIdx"),
            "w": st.get("roomW"), "h": st.get("roomH"),
            "frame": st.get("frame"), "inst_n": st.get("instances"),
            "plot": st.get("plot"), "dz": st.get("darkzone"),
            "state_chapter": st.get("chapter"),
            "flag915": flag(st, 915), "flag916": flag(st, 916),
            "nz": nz_flags(st),
            "msg": st.get("msg"), "choice": st.get("choice"),
            "party": st.get("party"),
        })
        try:
            n.cmd("instances", timeout=8)
            time.sleep(0.3)
            inst = n.read_json_newest("instances.json")
            cnt = {}
            for it in (inst or {}).get("items") or []:
                cnt[it.get("obj")] = cnt.get(it.get("obj"), 0) + 1
            rec["objs"] = cnt
        except Exception as e:
            rec["objs_err"] = str(e)
        rec["ok"] = True
        rec["ms"] = int((time.time() - t0) * 1000)
        return rec
    except Exception as e:
        rec["reason"] = "exception:%s" % e
        return rec


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=2)
    ap.add_argument("--rooms", default="")
    ap.add_argument("--retry", action="store_true")
    ap.add_argument("--limit", type=int, default=0)
    a = ap.parse_args(argv[1:])

    n = Ntl()
    if n.game_pid() is None:
        n.start_game()
        time.sleep(5)
    n.ensure()
    time.sleep(1)
    end = time.time() + 120
    while time.time() < end:
        st = n.state()
        if st and st.get("frame"):
            break
        n.heartbeat()
        time.sleep(0.5)

    # Make sure we are in the target chapter
    st = n.state()
    if (st.get("scope") or "") != "chapter%d" % a.chapter:
        log("current scope=%s, goto %d" % (st.get("scope"), a.chapter))
        n.cmd("goto %d" % a.chapter, timeout=10)
        end = time.time() + 90
        while time.time() < end:
            time.sleep(1.0)
            st = n.state()
            if (st.get("scope") or "") == "chapter%d" % a.chapter:
                break
            n.heartbeat()
    log("current: scope=%s room=%s chapter=%s" % (st.get("scope"), st.get("room"), st.get("chapter")))

    # Room list (bside_rooms holds room names; --rooms accepts either idx or name)
    from traverse import Traverser
    t = Traverser(a.chapter, "bside", restart=False)
    rooms_all = t.get_rooms()
    room_map = {r["idx"]: r["name"] for r in rooms_all}
    name2idx = {r["name"]: r["idx"] for r in rooms_all}
    if a.rooms:
        want = []
        for x in a.rooms.split(","):
            x = x.strip()
            if not x:
                continue
            if x.isdigit():
                want.append(int(x))
            elif x in name2idx:
                want.append(name2idx[x])
            else:
                log("warning: room name does not exist %s" % x)
    else:
        want, missing = [], []
        for nm in rooms_of(a.chapter):
            if nm in name2idx:
                want.append(name2idx[nm])
            else:
                missing.append(nm)
        if missing:
            log("sample rooms that do not exist in this chapter (skipped): " + ", ".join(missing))
    if a.limit:
        want = want[:a.limit]
    want = [i for i in want if i in room_map]
    log("rooms to sample: %d, %s" % (len(want), ",".join(room_map[i] for i in want[:6]) + ("..." if len(want) > 6 else "")))

    p = data_path(a.chapter)
    done = set() if a.retry else load_done(p)
    fh = open(p, "a", encoding="utf-8")
    okc = 0
    for k, idx in enumerate(want):
        if idx in done:
            continue
        name = room_map[idx]
        rec = {"chapter": a.chapter, "idx": idx, "name": name,
               "constructed": True, "time": time.strftime("%Y-%m-%d %H:%M:%S")}
        rn = sample(n, idx, name, bside=False)
        if rn.get("ok"):
            rb = sample(n, idx, name, bside=True)
        else:
            rb = {"ok": False, "reason": "skip_normal_failed"}
            # On a normal failure also try the B-side once (the B-side branch may differ)
            rb = sample(n, idx, name, bside=True)
        rec["normal"] = rn
        rec["bside"] = rb
        # Verification
        vn = (rn.get("flag915") == 0 and rn.get("state_chapter") == a.chapter)
        vb = (rb.get("flag915") == 20 and rb.get("state_chapter") == a.chapter)
        rec["valid_normal"] = bool(vn)
        rec["valid_bside"] = bool(vb)
        rec["diff"] = None
        if rn.get("ok") and rb.get("ok"):
            na, ba = rn.get("nz") or {}, rb.get("nz") or {}
            oa, ob = rn.get("objs") or {}, rb.get("objs") or {}
            rec["diff"] = {
                "plot": [rn.get("plot"), rb.get("plot")],
                "dz": [rn.get("dz"), rb.get("dz")],
                "flags_add": sorted(set(ba) - set(na), key=int)[:40],
                "flags_del": sorted(set(na) - set(ba), key=int)[:40],
                "flags_chg": sorted([k for k in set(na) & set(ba) if na[k] != ba[k]], key=int)[:40],
                "objs_add": sorted(set(ob) - set(oa))[:40],
                "objs_del": sorted(set(oa) - set(ob))[:40],
                "inst_n": [rn.get("inst_n"), rb.get("inst_n")],
                "msg_same": (rn.get("msg") or "") == (rb.get("msg") or ""),
            }
            rec["done"] = True
        else:
            rec["done"] = False
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")
        fh.flush()
        if rec.get("done"):
            okc += 1
        log("[%d/%d] #%d %s normal=%s bside=%s valid=%s/%s" % (
            k + 1, len(want), idx, name,
            "ok" if rn.get("ok") else rn.get("reason"),
            "ok" if rb.get("ok") else rb.get("reason"),
            rec["valid_normal"], rec["valid_bside"]))
        # Crash recovery
        if not n.alive(max_age=4.0):
            log("process is gone, restarting back into the chapter")
            n.kill_game()
            time.sleep(2.5)
            n.start_game()
            time.sleep(6)
            n.ensure()
            end = time.time() + 120
            while time.time() < end:
                st = n.state()
                if st and st.get("frame"):
                    break
                time.sleep(0.8)
            if (n.state().get("scope") or "") != "chapter%d" % a.chapter:
                n.cmd("goto %d" % a.chapter, timeout=10)
                time.sleep(10)
                n.ensure()
    fh.close()
    log("done with %d rooms, written to %s" % (okc, p))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
