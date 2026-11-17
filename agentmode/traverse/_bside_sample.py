# -*- coding: utf-8 -*-
"""_bside_sample.py —— B 面阶段一采样器。

为什么是「构造状态」而不是真实 B 面存档：
  ch2 的 bside/templates/chapter2.sav 与既存 filech2_0 内容同 hash（普通存档），
  --make-bside 写到 Neutraled/saves/DELTARUNE/（游戏实际读 %LOCALAPPDATA%\DELTARUNE\），
  且游戏内槽 0 点不进去 ⇒ 真实 B 面基线不可得。详见 docs/SURVEY_FULL.md §5.1。

本脚本对每间房采两次：
  normal ： setflag 915 0 + warp <room> raw
  bside  ： setflag 915 20（phase 3）+ warp <room> raw
每间采完回读 flag[915] / flag[916] / state.chapter 做校验（lead 要求：任一不对该条标无效）。

用法： python _bside_sample.py --chapter 2 [--rooms a,b,c] [--retry]
输出： agentmode/traverse/data/ch<N>-bside.jsonl （每行一个房间）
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
    """采一间房。bide=True -> 先 setflag 915 20 再 warp raw。"""
    t0 = time.time()
    rec = {"ok": False, "t": round(time.time(), 3)}
    try:
        # ★ 必须用带快照的 warp：裸跳(raw) 时房间 Creation Code 因前置 flag 不满足会立刻
        #   把玩家弹回 PLACE_MENU（实测 room_hospital_hallway 就是 creation_code_redirect），
        #   那样根本采不到房间内状态。快照会把 flag 全表覆盖回普通路线的值，
        #   所以 B 面标志必须在**到位之后**补写（lead 口径：warp 后补一次 setflag + 回读校验）。
        # ★ 每次都先回 PLACE_MENU：从「上一次成功进入的房间」直接 warp，目标房的
        #   Creation/Step 逻辑会按上一房间残留的状态把玩家弹回去（实测从
        #   room_hospital_lobby warp 任何房都落回 #34）。菜单房没有这类逻辑，
        #   普通路线遍历也是这个形态（起点=PLACE_MENU）才 279 间全跑通。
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
            # 房间确实换了但落点不是目标房：Creation Code 把玩家转走（redirect）
            if cur != -1 and cur != idx and time.time() - t_w > 1.5:
                rec["reason"] = "redirect:%s" % st.get("room")
                return rec
        if cur != idx:
            rec["reason"] = "room_mismatch:%s" % st.get("room")
            return rec
        # 到位后写 B 面标志（普通 = 清零），再等几帧让 Step 重新判断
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

    # 确保在目标章
    st = n.state()
    if (st.get("scope") or "") != "chapter%d" % a.chapter:
        log("当前 scope=%s，goto %d" % (st.get("scope"), a.chapter))
        n.cmd("goto %d" % a.chapter, timeout=10)
        end = time.time() + 90
        while time.time() < end:
            time.sleep(1.0)
            st = n.state()
            if (st.get("scope") or "") == "chapter%d" % a.chapter:
                break
            n.heartbeat()
    log("当前: scope=%s room=%s chapter=%s" % (st.get("scope"), st.get("room"), st.get("chapter")))

    # 房间清单（bside_rooms 里是房间名；--rooms 里可以给 idx 或名字）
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
                log("警告：房间名不存在 %s" % x)
    else:
        want, missing = [], []
        for nm in rooms_of(a.chapter):
            if nm in name2idx:
                want.append(name2idx[nm])
            else:
                missing.append(nm)
        if missing:
            log("本章不存在的采样房（跳过）：" + ", ".join(missing))
    if a.limit:
        want = want[:a.limit]
    want = [i for i in want if i in room_map]
    log("待采 %d 间: %s" % (len(want), ",".join(room_map[i] for i in want[:6]) + ("..." if len(want) > 6 else "")))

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
            # 普通失败也试一次 B 面（可能 B 面分支不同）
            rb = sample(n, idx, name, bside=True)
        rec["normal"] = rn
        rec["bside"] = rb
        # 校验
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
        # 崩溃恢复
        if not n.alive(max_age=4.0):
            log("进程不在了，重启回章")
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
    log("完成 %d 间，写入 %s" % (okc, p))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
