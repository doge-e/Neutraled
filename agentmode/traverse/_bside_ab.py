# -*- coding: utf-8 -*-
"""Three-group B-side comparison (same 20 rooms, same warp order):
   A = snap + post-warp 915=20   (ch2-bside.snap.jsonl)
   B = raw  + pre-warp  915=20   (ch2-bside.raw915-20.jsonl)
   C = raw  + pre-warp  915=0    (ch2-bside.jsonl)   <- control, used to strip the side effects of "raw without snapshot reset"
   The B vs C difference set = the runtime difference caused purely by flag[915].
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


def cmp(a, b):
    """Return a list of difference descriptions when both a/b are ok."""
    if not a or not b or not a.get("ok") or not b.get("ok"):
        return None
    fa = a.get("flags") or {}
    fb = b.get("flags") or {}
    fd = []
    for k in set(fa) | set(fb):
        if str(k) in SKIP:
            continue
        if fa.get(k) != fb.get(k):
            fd.append((k, fa.get(k), fb.get(k)))
    od = sorted(set(o for o, c in (a.get("objs") or []) if o not in NOISE) ^
                set(o for o, c in (b.get("objs") or []) if o not in NOISE))
    oc = []
    oa = {o: c for o, c in (a.get("objs") or []) if o not in NOISE}
    ob = {o: c for o, c in (b.get("objs") or []) if o not in NOISE}
    for o in set(oa) & set(ob):
        if oa[o] != ob[o]:
            oc.append((o, oa[o], ob[o]))
    return {
        "flags": fd,
        "plot": a.get("plot") != b.get("plot"),
        "plot_v": (a.get("plot"), b.get("plot")),
        "objs": od,
        "obj_counts": oc,
        "inst": (a.get("inst_n"), b.get("inst_n")),
        "msg": (a.get("msg") or [])[:1] != (b.get("msg") or [])[:1],
    }


def main():
    A = load("ch2-bside.snap.jsonl")
    B = load("ch2-bside.raw915-20.jsonl")
    C = load("ch2-bside.jsonl")
    idxs = sorted(set(A) | set(B) | set(C))
    print("A(snap+post915=20)=%d B(raw+pre915=20)=%d C(raw+pre915=0)=%d" % (len(A), len(B), len(C)))
    print("")
    lines = []
    lines.append("| idx | Room | A vs normal | B vs normal | C vs normal | **B vs C (pure 915 effect)** |")
    lines.append("|---|---|---|---|---|---|")
    nB, nC, nBC = 0, 0, 0
    for i in idxs:
        a, b, c = A.get(i), B.get(i), C.get(i)
        name = (a or b or c or {}).get("name") or "?"
        dA, dB, dC = cmp(a, None), cmp(b, None), cmp(b, c)
        # A/B/C vs the normal baseline: use ch2-normal
        # here we only compare A/B/C against each other plus B vs C
        row = {"idx": i, "name": name}
        bc = cmp(b, c)
        if bc and (bc["flags"] or bc["plot"] or bc["objs"] or bc["obj_counts"]):
            nBC += 1
            desc = []
            if bc["flags"]:
                desc.append("flag:" + ",".join("%s=%s->%s" % x for x in bc["flags"][:5]))
            if bc["plot"]:
                desc.append("plot:%s->%s" % (bc["plot_v"][0], bc["plot_v"][1]))
            if bc["objs"]:
                desc.append("obj:" + ",".join(bc["objs"][:5]))
            if bc["obj_counts"]:
                desc.append("objcnt:" + ",".join("%s=%s->%s" % x for x in bc["obj_counts"][:4]))
            row["bc"] = "; ".join(desc)
        else:
            row["bc"] = "—"
        print("  #%-4s %-32s %s" % (i, name, row["bc"]))
    print("")
    print("rooms with a semantic B vs C difference: %d / %d" % (nBC, len(idxs)))
    print("")
    # write out the JSON
    json.dump({"n": len(idxs), "b_vs_c_diff": nBC},
              open(os.path.join(DATA, "ch2-bside-ab.json"), "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
