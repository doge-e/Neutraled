# -*- coding: utf-8 -*-
"""A/B comparison with a clean start:
   C' = raw + pre-warp 915=0   (ch2-bside.raw0-clean.jsonl)
   B' = raw + pre-warp 915=20  (ch2-bside.jsonl)
Both groups kill the game first and restart ch2 from root before running, with the same order and parameters; the only difference is flag[915].
=> The B' vs C' difference set is the pure effect of flag[915].
"""
import json
import os

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
NOISE = {"obj_astream", "obj_animation", "obj_time", "obj_ntl_core", "obj_roomcontroller",
         "obj_gamecontroller", "obj_loadscreen", "obj_debugcontroller", "obj_event_manager",
         "obj_event_manager_debug", "obj_writer", "obj_overworldc", "obj_overworldheart"}
SKIP = {"915", "916"}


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


def main():
    B = load("ch2-bside.jsonl")          # 915=20 clean
    C = load("ch2-bside.raw0-clean.jsonl")  # 915=0 clean
    N = load("ch2-normal.jsonl")
    idxs = sorted(set(B) | set(C))
    print("B'(raw+pre915=20, clean)=%d  C'(raw+pre915=0, clean)=%d  normal baseline=%d" % (len(B), len(C), len(N)))
    print("")
    diff = 0
    rows = []
    for i in idxs:
        b, c = B.get(i), C.get(i)
        if not b or not c or not b.get("ok") or not c.get("ok"):
            print("  #%-4s %-32s missing sample" % (i, (b or c or {}).get("name")))
            continue
        fa, fc = b.get("flags") or {}, c.get("flags") or {}
        fd = [(k, fa.get(k), fc.get(k)) for k in set(fa) | set(fc)
              if str(k) not in SKIP and fa.get(k) != fc.get(k)]
        oa = {o: n for o, n in (b.get("objs") or []) if o not in NOISE}
        oc = {o: n for o, n in (c.get("objs") or []) if o not in NOISE}
        od = sorted(set(oa) ^ set(oc))
        ocd = [(o, oa[o], oc[o]) for o in set(oa) & set(oc) if oa[o] != oc[o]]
        plot = (b.get("plot"), c.get("plot"))
        inst = (b.get("inst_n"), c.get("inst_n"))
        msg = ((b.get("msg") or [])[:1], (c.get("msg") or [])[:1])
        parts = []
        if fd:
            parts.append("flag:" + ",".join("%s=%s/%s" % x for x in fd[:5]))
        if plot[0] != plot[1]:
            parts.append("plot:%s/%s" % plot)
        if od:
            parts.append("obj:" + ",".join(od[:5]))
        if ocd:
            parts.append("objcnt:" + ",".join("%s=%s/%s" % x for x in ocd[:4]))
        if inst[0] != inst[1]:
            parts.append("inst:%s/%s" % inst)
        if msg[0] != msg[1]:
            parts.append("msg≠")
        # 915 check
        v915 = (fa.get("915"), fc.get("915"))
        tag = "" if v915 == (20, None) else " [915 check:%s]" % (v915,)
        if parts:
            diff += 1
            rows.append({"idx": i, "name": b.get("name"), "parts": parts, "v915": v915})
            print("  #%-4s %-32s %s" % (i, b.get("name"), "; ".join(parts) + tag))
        else:
            print("  #%-4s %-32s —" % (i, b.get("name")))
    print("")
    print("rooms with a B' vs C' difference: %d / %d" % (diff, len(idxs)))
    json.dump({"n": len(idxs), "diff": diff, "rows": rows},
              open(os.path.join(DATA, "ch2-bside-ab2.json"), "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
