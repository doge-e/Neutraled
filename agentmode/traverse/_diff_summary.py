# -*- coding: utf-8 -*-
"""Summarize ch2-bside-diff.json: separate "expected flag[915] differences" from "other real differences"."""
import json

d = json.load(open("agentmode/traverse/data/ch2-bside-diff.json", encoding="utf-8"))
rows = d.get("rows") or []
print("paired=%s both_ok=%s changed=%s" % (d.get("paired"), d.get("both_ok"), d.get("changed")))
other_f, other_o, pd, msgd, instd = [], [], [], [], []
for r in rows:
    fa = [x for x in (r.get("flags_added") or []) if str(x) != "915"]
    fd = r.get("flags_removed") or []
    fc = r.get("flags_changed") or []
    if fa or fd or fc:
        other_f.append((r["idx"], r.get("room"), fa, fd, fc))
    oa = r.get("objs_added") or []
    od = r.get("objs_removed") or []
    oc = r.get("objs_count_changed") or []
    if oa or od or oc:
        other_o.append((r["idx"], r.get("room"), oa, od, oc))
    p = r.get("plot") or []
    if isinstance(p, list) and len(p) == 2 and p[0] != p[1]:
        pd.append((r["idx"], r.get("room"), p))
    if r.get("msg_changed"):
        msgd.append((r["idx"], r.get("room")))
    n = r.get("inst_n") or []
    if isinstance(n, list) and len(n) == 2 and n[0] != n[1]:
        instd.append((r["idx"], r.get("room"), n[0], n[1]))
print("")
print("[flag differences other than flag[915]] %d rooms" % len(other_f))
for x in other_f:
    print("  ", x)
print("")
print("[instance object list differences] %d rooms" % len(other_o))
for x in other_o:
    print("  ", x)
print("")
print("[instance count changes] %d rooms" % len(instd))
for x in instd:
    print("   #%s %s %s -> %s" % x)
print("")
print("[plot changes] %d rooms" % len(pd))
for x in pd:
    print("  ", x)
print("")
print("[msg text changes] %d rooms (msg may come from the previous room, see the limitations in report §6)" % len(msgd))
for x in msgd:
    print("  ", x)
