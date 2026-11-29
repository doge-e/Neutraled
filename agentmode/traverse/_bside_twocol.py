# -*- coding: utf-8 -*-
"""Side-by-side comparison of the two B-side samplings:
   snapshot+post-warp (ch2-bside.snap.jsonl)  vs  raw+pre-warp (ch2-bside.jsonl)
  Both use the normal route ch2-normal.jsonl (fresh-snap rerun) as baseline.
"""
import json
import os

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
# engine/loading-timing objects: not treated as B-side semantic differences
NOISE = {"obj_astream", "obj_animation", "obj_time", "obj_ntl_core", "obj_roomcontroller",
         "obj_gamecontroller", "obj_loadscreen", "obj_debugcontroller", "obj_event_manager",
         "obj_event_manager_debug", "obj_writer", "obj_overworldc", "obj_overworldheart"}
SKIP_FLAGS = {"915", "916"}


def load(name):
    p = os.path.join(DATA, name)
    out = {}
    if not os.path.exists(p):
        return out
    for line in open(p, encoding="utf-8"):
        line = line.strip()
        if not line:
            continue
        r = json.loads(line)
        out[int(r.get("idx", -1))] = r
    return out


def diff_one(base, other):
    """Return (flag_extra, plot_changed, obj_delta, inst_delta)."""
    if not base or not other or not base.get("ok") or not other.get("ok"):
        return None
    fb = base.get("flags") or {}
    fo = other.get("flags") or {}
    flag_extra = []
    for k in set(fb) | set(fo):
        if str(k) in SKIP_FLAGS:
            continue
        if fb.get(k) != fo.get(k):
            flag_extra.append((k, fb.get(k), fo.get(k)))
    plot_changed = (base.get("plot") != other.get("plot"))
    ob = {o: c for o, c in (base.get("objs") or []) if o not in NOISE}
    oo = {o: c for o, c in (other.get("objs") or []) if o not in NOISE}
    obj_delta = sorted(set(ob) ^ set(oo))
    inst = base.get("inst_n") != other.get("inst_n")
    return flag_extra, plot_changed, obj_delta, inst, fb.get("915"), fo.get("915")


def main():
    base = load("ch2-normal.jsonl")
    snap = load("ch2-bside.snap.jsonl")
    raw = load("ch2-bside.jsonl")
    idxs = sorted(set(snap) | set(raw))
    print("normal=%d snap version=%d raw version=%d" % (len(base), len(snap), len(raw)))
    print("")
    print("| idx | Room | snap version status | raw version status | snap diff | raw diff |")
    print("|---|---|---|---|---|---|")
    stat = {"snap_ok": 0, "raw_ok": 0, "snap_diff": 0, "raw_diff": 0}
    rows = []
    for i in idxs:
        name = (snap.get(i) or raw.get(i) or {}).get("name") or "?"
        b = base.get(i)
        row = {"idx": i, "name": name, "snap": {}, "raw": {}}
        for tag, src in (("snap", snap.get(i)), ("raw", raw.get(i))):
            d = diff_one(b, src)
            if src is None:
                row[tag] = {"st": "not sampled"}
                continue
            if not src.get("ok"):
                row[tag] = {"st": "fail:" + str(src.get("reason") or "")[:28]}
                continue
            stat[tag + "_ok"] += 1
            if d is None:
                row[tag] = {"st": "baseline missing"}
                continue
            fe, pc, od, inst, f915b, f915o = d
            msgs = []
            if fe:
                msgs.append("flag:" + ",".join("%s=%s->%s" % x for x in fe[:4]))
            if pc:
                msgs.append("plot")
            if od:
                msgs.append("obj:" + ",".join(od[:4]))
            row[tag] = {"st": "ok", "f915": f915o, "msgs": msgs}
            if fe or pc or od:
                stat[tag + "_diff"] += 1
        rows.append(row)
        a = row["snap"].get("msgs") or []
        r = row["raw"].get("msgs") or []
        print("| %s | %s | %s | %s | %s | %s |" % (
            i, name,
            row["snap"].get("st") + ("(915=%s)" % row["snap"].get("f915") if row["snap"].get("f915") is not None else ""),
            row["raw"].get("st") + ("(915=%s)" % row["raw"].get("f915") if row["raw"].get("f915") is not None else ""),
            "; ".join(a) or "—", "; ".join(r) or "—"))
    print("")
    print("snap version ok=%d semantic diffs=%d | raw version ok=%d semantic diffs=%d" % (
        stat["snap_ok"], stat["snap_diff"], stat["raw_ok"], stat["raw_diff"]))
    json.dump({"stat": stat, "rows": rows},
              open(os.path.join(DATA, "ch2-bside-twocol.json"), "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)
    print("-> data/ch2-bside-twocol.json")


if __name__ == "__main__":
    main()
