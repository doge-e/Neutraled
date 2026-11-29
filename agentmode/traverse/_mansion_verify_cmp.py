# -*- coding: utf-8 -*-
"""Analyse ch2-mansion-verify.json: two-round consistency of the independent per-room re-verification."""
import json
import os

NOISE = {"obj_astream", "obj_animation", "obj_time", "obj_ntl_core", "obj_roomcontroller",
         "obj_gamecontroller", "obj_loadscreen", "obj_debugcontroller", "obj_event_manager",
         "obj_event_manager_debug", "obj_writer", "obj_overworldc", "obj_overworldheart"}
CUM_FLAGS = {"346", "340", "396", "362", "395"}
P = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data", "ch2-mansion-verify.json")


def objs(rec):
    return {o: c for o, c in (rec.get("objs") or []) if o not in NOISE}


def main():
    data = json.load(open(P, encoding="utf-8"))
    by = {}
    for r in data:
        by.setdefault((r["idx"], r["room"]), []).append(r)
    print("| idx | Room | Valid samples | 915=0 instances | 915=7 instances | Instance diff (consistent across rounds) | plot | Verdict |")
    print("|---|---|---|---|---|---|---|---|")
    rows = []
    for (idx, room), lst in sorted(by.items()):
        valid = [r for r in lst if r.get("ok") and int(r.get("chapter_flag") or -1) == 2
                 and int(r.get("f915") or 0) == int(r.get("want915") or 0)]
        g0 = [r for r in valid if r["want915"] == 0]
        g7 = [r for r in valid if r["want915"] == 7]
        if not g0 or not g7:
            print("| %s | %s | %d/4 | — | — | — | — | **No evidence** (insufficient valid samples) |" % (idx, room, len(valid)))
            continue
        # Baseline per round: the instance set of the first sample
        o0 = objs(g0[0])
        o7 = objs(g7[0])
        diff = sorted(set(o0) ^ set(o7))
        cnt = [(o, o0[o], o7[o]) for o in set(o0) & set(o7) if o0[o] != o7[o]]
        # Cross-round consistency
        def sig(rec):
            return sorted("%s=%s" % (o, c) for o, c in objs(rec).items())
        cons = True
        if len(g0) >= 2 and sig(g0[0]) != sig(g0[1]):
            cons = False
        if len(g7) >= 2 and sig(g7[0]) != sig(g7[1]):
            cons = False
        cum = sorted(k for k in (g7[0].get("flags") or {}) if k in CUM_FLAGS)
        plotv = (g0[0].get("plot"), g7[0].get("plot"))
        verdict = "**Deterministic difference**" if (diff or cnt) and cons and len(g0) >= 2 and len(g7) >= 2 else (
            "Observed difference (not stably reproduced)" if (diff or cnt) else "No difference")
        print("| %s | %s | %d/4 | %d | %d | %s | %s→%s | %s |" % (
            idx, room, len(valid), len(o0), len(o7),
            ("obj:" + ",".join(diff[:6]) if diff else "") + ("; cnt:" + ",".join("%s=%s/%s" % x for x in cnt[:4]) if cnt else "") or "—",
            plotv[0], plotv[1], verdict))
        rows.append({"idx": idx, "room": room, "valid": len(valid), "diff": diff, "cnt": cnt,
                     "consistent": cons, "plot": plotv, "cum_flags": cum, "verdict": verdict})
    print("")
    det = [r for r in rows if r["verdict"] == "**Deterministic difference**"]
    print("deterministic difference: %d rooms; observed difference not reproduced: %d rooms; no difference: %d rooms" % (
        len(det), len([r for r in rows if r["verdict"] == "Observed difference (not stably reproduced)"]),
        len([r for r in rows if r["verdict"] == "No difference"])))
    print("")
    print("rooms where the cumulative flags (346/340/396/362/395) still appear from an independent start:")
    for r in rows:
        if r["cum_flags"]:
            print("  #%s %s -> %s" % (r["idx"], r["room"], r["cum_flags"]))
    json.dump(rows, open(os.path.join(os.path.dirname(P), "ch2-mansion-verify-summary.json"), "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
