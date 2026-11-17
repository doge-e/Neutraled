# -*- coding: utf-8 -*-
"""分析 ch2-mansion-verify.json：逐间独立复验的两轮一致性。"""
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
    print("| idx | 房间 | 有效样本 | 915=0 实例 | 915=7 实例 | 实例差异（两轮一致） | plot | 结论 |")
    print("|---|---|---|---|---|---|---|---|")
    rows = []
    for (idx, room), lst in sorted(by.items()):
        valid = [r for r in lst if r.get("ok") and int(r.get("chapter_flag") or -1) == 2
                 and int(r.get("f915") or 0) == int(r.get("want915") or 0)]
        g0 = [r for r in valid if r["want915"] == 0]
        g7 = [r for r in valid if r["want915"] == 7]
        if not g0 or not g7:
            print("| %s | %s | %d/4 | — | — | — | — | **未取证**（有效样本不足） |" % (idx, room, len(valid)))
            continue
        # 每轮基准：用第一个样本的实例集合
        o0 = objs(g0[0])
        o7 = objs(g7[0])
        diff = sorted(set(o0) ^ set(o7))
        cnt = [(o, o0[o], o7[o]) for o in set(o0) & set(o7) if o0[o] != o7[o]]
        # 两轮一致性
        def sig(rec):
            return sorted("%s=%s" % (o, c) for o, c in objs(rec).items())
        cons = True
        if len(g0) >= 2 and sig(g0[0]) != sig(g0[1]):
            cons = False
        if len(g7) >= 2 and sig(g7[0]) != sig(g7[1]):
            cons = False
        cum = sorted(k for k in (g7[0].get("flags") or {}) if k in CUM_FLAGS)
        plotv = (g0[0].get("plot"), g7[0].get("plot"))
        verdict = "**确定性差异**" if (diff or cnt) and cons and len(g0) >= 2 and len(g7) >= 2 else (
            "观测差异（未稳定复现）" if (diff or cnt) else "无差异")
        print("| %s | %s | %d/4 | %d | %d | %s | %s→%s | %s |" % (
            idx, room, len(valid), len(o0), len(o7),
            ("obj:" + ",".join(diff[:6]) if diff else "") + ("; cnt:" + ",".join("%s=%s/%s" % x for x in cnt[:4]) if cnt else "") or "—",
            plotv[0], plotv[1], verdict))
        rows.append({"idx": idx, "room": room, "valid": len(valid), "diff": diff, "cnt": cnt,
                     "consistent": cons, "plot": plotv, "cum_flags": cum, "verdict": verdict})
    print("")
    det = [r for r in rows if r["verdict"] == "**确定性差异**"]
    print("确定性差异：%d 间；观测差异未复现：%d 间；无差异：%d 间" % (
        len(det), len([r for r in rows if r["verdict"] == "观测差异（未稳定复现）"]),
        len([r for r in rows if r["verdict"] == "无差异"])))
    print("")
    print("累积 flag（346/340/396/362/395）在独立起步下仍出现的房间：")
    for r in rows:
        if r["cum_flags"]:
            print("  #%s %s -> %s" % (r["idx"], r["room"], r["cum_flags"]))
    json.dump(rows, open(os.path.join(os.path.dirname(P), "ch2-mansion-verify-summary.json"), "w", encoding="utf-8"),
              ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
