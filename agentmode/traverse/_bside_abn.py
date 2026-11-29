# -*- coding: utf-8 -*-
"""Generic A/B comparison: group B (phase 3) vs group C (phase 0), same batch of rooms, clean start, raw warp.
Usage: python _bside_abn.py --chapter 4
"""
import argparse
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
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, required=True)
    a = ap.parse_args()
    ch = a.chapter
    B = load("ch%d-bside.jsonl" % ch)
    C = load("ch%d-bside.raw0-clean.jsonl" % ch)
    idxs = sorted(set(B) | set(C))
    print("ch%d  B(phase3)=%d  C(phase0)=%d" % (ch, len(B), len(C)))
    print("")
    rows = []
    for i in idxs:
        b, c = B.get(i), C.get(i)
        if not b or not c or not b.get("ok") or not c.get("ok"):
            print("  #%-4s %-34s missing sample / failed" % (i, (b or c or {}).get("name")))
            continue
        fa, fc = b.get("flags") or {}, c.get("flags") or {}
        fd = [(k, fa.get(k), fc.get(k)) for k in set(fa) | set(fc)
              if str(k) not in SKIP and fa.get(k) != fc.get(k)]
        oa = {o: n for o, n in (b.get("objs") or []) if o not in NOISE}
        oc = {o: n for o, n in (c.get("objs") or []) if o not in NOISE}
        od = sorted(set(oa) ^ set(oc))
        ocd = [(o, oa[o], oc[o]) for o in set(oa) & set(oc) if oa[o] != oc[o]]
        plot = (b.get("plot"), c.get("plot"))
        msg = ((b.get("msg") or [])[:1], (c.get("msg") or [])[:1])
        choice = (b.get("choice"), c.get("choice"))
        parts = []
        if fd:
            parts.append("flag:" + ",".join("%s=%s/%s" % x for x in fd[:5]))
        if plot[0] != plot[1]:
            parts.append("plot:%s/%s" % plot)
        if od:
            parts.append("obj:" + ",".join(od[:5]))
        if ocd:
            parts.append("objcnt:" + ",".join("%s=%s/%s" % x for x in ocd[:4]))
        if msg[0] != msg[1]:
            parts.append("msg≠")
        if choice[0] != choice[1]:
            parts.append("choice≠")
        rows.append({"idx": i, "name": b.get("name"), "parts": parts,
                     "v915": (fa.get("915"), fc.get("915"))})
        print("  #%-4s %-34s %s" % (i, b.get("name"), "; ".join(parts) if parts else "—"))
    d = [r for r in rows if r["parts"]]
    print("")
    print("rooms with differences: %d / %d" % (len(d), len(rows)))
    json.dump({"chapter": ch, "n": len(rows), "diff": len(d), "rows": rows},
              open(os.path.join(DATA, "ch%d-bside-ab.json" % ch), "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
