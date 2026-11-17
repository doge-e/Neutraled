# -*- coding: utf-8 -*-
"""cmp_bside.py —— B 面 vs 普通路线逐房间对照（纯离线）。

读 data/ch<N>-normal.jsonl 与 data/ch<N>-bside.jsonl，按 idx 对齐，逐房间比较：
  plot / 非零 flags / 实例对象集合 / 实例数 / msg 文本 / roomW,H
输出：data/ch<N>-bside-diff.json（结构化）+ 控制台 markdown 摘要。

用法：python cmp_bside.py [--chapters 2,3,1,4,5]
"""
from __future__ import annotations

import argparse
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "data")


def load(ch, mode):
    p = os.path.join(DATA, "ch%d-%s.jsonl" % (ch, mode))
    if not os.path.exists(p):
        return {}
    latest = {}
    with open(p, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            latest[r.get("idx")] = r
    return latest


def objmap(rec):
    m = {}
    for it in (rec.get("objs") or []):
        if isinstance(it, (list, tuple)) and len(it) >= 2:
            m[str(it[0])] = it[1]
    return m


def flagmap(rec):
    f = rec.get("flags") or {}
    if isinstance(f, dict):
        return {str(k): v for k, v in f.items()}
    return {}


def diff_one(nr, br):
    d = {"idx": br.get("idx"), "room": br.get("name")}
    nf, bf = flagmap(nr), flagmap(br)
    add = {k: bf[k] for k in bf if k not in nf}
    rem = {k: nf[k] for k in nf if k not in bf}
    chg = {k: [nf[k], bf[k]] for k in bf if k in nf and nf[k] != bf[k]}
    no, bo = objmap(nr), objmap(br)
    oadd = sorted(k for k in bo if k not in no)
    orem = sorted(k for k in no if k not in bo)
    ocount = sorted(k for k in bo if k in no and bo[k] != no[k])
    d["plot"] = [nr.get("plot"), br.get("plot")]
    d["flags_added"] = add
    d["flags_removed"] = rem
    d["flags_changed"] = chg
    d["objs_added"] = oadd
    d["objs_removed"] = orem
    d["objs_count_changed"] = [[k, no[k], bo[k]] for k in ocount]
    d["inst_n"] = [nr.get("inst_n"), br.get("inst_n")]
    d["room_wh"] = [[nr.get("w"), nr.get("h")], [br.get("w"), br.get("h")]]
    nm = " | ".join(nr.get("msg") or [])
    bm = " | ".join(br.get("msg") or [])
    d["msg_changed"] = (nm != bm)
    d["msg_normal"] = nm[:160]
    d["msg_bside"] = bm[:160]
    d["meaningful"] = bool(add or rem or chg or oadd or orem or ocount
                           or d["plot"][0] != d["plot"][1] or d["msg_changed"])
    return d


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapters", default="1,2,3,4,5")
    a = ap.parse_args(argv[1:])
    chs = [int(x) for x in a.chapters.split(",") if x.strip()]
    out_lines = []
    for ch in chs:
        nb, bb = load(ch, "normal"), load(ch, "bside")
        if not nb or not bb:
            continue
        both = sorted(set(nb) & set(bb))
        only_n = sorted(set(nb) - set(bb))
        only_b = sorted(set(bb) - set(nb))
        rows = [diff_one(nb[i], bb[i]) for i in both
                if nb[i].get("ok") and bb[i].get("ok")]
        mean = [r for r in rows if r["meaningful"]]
        data = {"chapter": ch, "normal_n": len(nb), "bside_n": len(bb),
                "paired": len(both), "both_ok": len(rows),
                "only_normal": only_n, "only_bside": only_b,
                "changed": len(mean), "rows": rows}
        p = os.path.join(DATA, "ch%d-bside-diff.json" % ch)
        with open(p, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, indent=1)
        out_lines.append("ch%d: 配对 %d 间 / 双方 ok %d / **有差异 %d** -> %s" % (
            ch, len(both), len(rows), len(mean), os.path.basename(p)))
        for r in mean[:15]:
            bits = []
            if r["plot"][0] != r["plot"][1]:
                bits.append("plot %s->%s" % tuple(r["plot"]))
            if r["flags_added"]:
                bits.append("flag+%s" % ",".join(sorted(r["flags_added"])[:6]))
            if r["flags_removed"]:
                bits.append("flag-%s" % ",".join(sorted(r["flags_removed"])[:6]))
            if r["flags_changed"]:
                bits.append("flag~%s" % ",".join(sorted(r["flags_changed"])[:4]))
            if r["objs_added"]:
                bits.append("obj+%s" % ",".join(r["objs_added"][:5]))
            if r["objs_removed"]:
                bits.append("obj-%s" % ",".join(r["objs_removed"][:5]))
            if r["msg_changed"]:
                bits.append("msg≠")
            out_lines.append("  - #%s %s: %s" % (r["idx"], r["room"], "; ".join(bits) or "inst_n/wh"))
    txt = "\n".join(out_lines) if out_lines else "（没有可配对的 B 面数据）"
    print(txt)
    with open(os.path.join(DATA, "bside-diff.md"), "w", encoding="utf-8") as f:
        f.write(txt + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))