# -*- coding: utf-8 -*-
import json, re, os, io, sys
HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "data")
TEST = re.compile(r"(?i)(test|debug|failsafe|dummy)")
buf = io.StringIO()
for ch in (3, 4):
    p = os.path.join(DATA, "ch%d-normal.jsonl" % ch)
    latest = {}
    for line in open(p, encoding="utf-8"):
        line = line.strip()
        if not line:
            continue
        r = json.loads(line)
        latest[r["idx"]] = r
    rs = [r for r in latest.values() if not r.get("ok") and str(r.get("reason") or "").startswith("crash")]
    rs = [r for r in rs if not TEST.search(r.get("name") or "")]
    buf.write("== ch%d official crashes: %d rooms\n" % (ch, len(rs)))
    for r in sorted(rs, key=lambda x: x["idx"]):
        c = r.get("crash") or {}
        pp = c.get("parsed") or {}
        t = (c.get("err_text") or "").strip()
        first = t.split("\n")[2] if t.count("\n") >= 2 else ""
        buf.write("  #%s %-40s %s\n" % (r["idx"], r.get("name"), (pp.get("obj") or "-") + " / " + (pp.get("var") or "-") + " / " + (pp.get("event") or "-")))
        buf.write("        %s\n" % (first[:120] if first else "(no text)"))
open(os.path.join(HERE, "logs", "_q.txt"), "w", encoding="utf-8").write(buf.getvalue())
print("ok")