# -*- coding: utf-8 -*-
"""_failstat.py — tally the failure-reason distribution of a chapter's jsonl (official/test rooms separated), with a representative room and the first error line.

Usage: python _failstat.py --chapter 4
Output: logs/ch<N>-fail.md
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
from collections import Counter, OrderedDict

HERE = os.path.dirname(os.path.abspath(__file__))
D = os.path.join(HERE, "data")
L = os.path.join(HERE, "logs")
TEST_RE = re.compile(r"(?i)(test|debug|failsafe|dummy)")


def load(p):
    recs = {}
    if not os.path.exists(p):
        return recs
    with open(p, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            recs[int(r.get("idx", -1))] = r
    return recs


def key(r):
    reason = str(r.get("reason") or "")
    p = ((r.get("crash") or {}).get("parsed") or {})
    if p.get("var"):
        return "%s.%s" % (p.get("obj") or "?", str(p["var"]).split(".")[-1])
    if p.get("obj"):
        return "<%s> %s" % (p.get("obj"), (p.get("event") or "?").strip() or "?")
    return reason.split(":")[0] or "(empty)"


def first_line(r):
    t = ((r.get("crash") or {}).get("err_text") or "").strip()
    if not t:
        return ""
    for ln in t.splitlines():
        ln = ln.strip()
        if not ln:
            continue
        if ln.startswith("___") or ln.startswith("###"):
            continue
        if ln == "ERROR in" or ln.startswith("action number") or ln.startswith("of ") \
                or ln.startswith("for object") or ln.startswith("at gml_") or ln.startswith("gml_"):
            continue
        return ln[:180]
    return ""


def summarize(ch, tag=""):
    p = os.path.join(D, "ch%d-normal.jsonl" % ch)
    recs = load(p)
    fails = [r for r in recs.values() if not r.get("ok")]
    cnt = Counter()
    rep = OrderedDict()
    for r in fails:
        k = key(r)
        cnt[k] += 1
        if k not in rep:
            rep[k] = r
    formal = [r for r in fails if not TEST_RE.search(str(r.get("name") or ""))]
    out = []
    out.append("## chapter%d%s" % (ch, tag))
    out.append("collected %d rooms / failed %d (official rooms %d / test-debug rooms %d)" % (
        len(recs), len(fails), len(formal), len(fails) - len(formal)))
    out.append("")
    out.append("| Reason key | Hits | Of which official rooms | Representative room | First error line |")
    out.append("|---|---:|---:|---|---|")
    for k, n in cnt.most_common():
        rf = [r for r in fails if key(r) == k and not TEST_RE.search(str(r.get("name") or ""))]
        r0 = (rf[0] if rf else rep[k])
        out.append("| %s | %d | %d | #%s %s | %s |" % (
            k, n, len(rf), r0.get("idx"), r0.get("name"), first_line(r0).replace("|", "/")))
    return out, recs, fails


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, required=True)
    a = ap.parse_args()
    os.makedirs(L, exist_ok=True)
    lines, recs, fails = summarize(a.chapter)
    # Before/after comparison of the fix (only ch4 has a pre-snapfix backup)
    pre = os.path.join(D, "ch%d-normal.pre-snapfix.jsonl" % a.chapter)
    if os.path.exists(pre):
        pr = load(pre)
        pf = [r for r in pr.values() if not r.get("ok")]
        lines.append("")
        lines.append("### Before/after the fix (pre-snapfix %d records vs this round's %d)" % (len(pr), len(recs)))
        lines.append("")
        lines.append("| | Collected | Failed | Crash-type |")
        lines.append("|---|---:|---:|---:|")
        lines.append("| Before fix | %d | %d | %d |" % (len(pr), len(pf), sum(1 for r in pf if str(r.get("reason") or "").startswith("crash"))))
        lines.append("| After fix | %d | %d | %d |" % (len(recs), len(fails), sum(1 for r in fails if str(r.get("reason") or "").startswith("crash"))))
    txt = "\n".join(lines)
    print(txt)
    with open(os.path.join(L, "ch%d-fail.md" % a.chapter), "w", encoding="utf-8") as f:
        f.write(txt + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
