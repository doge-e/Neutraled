# -*- coding: utf-8 -*-
import json, collections, os, sys
DATA = "agentmode/traverse/data"
for ch in (1, 2, 3, 4):
    p = os.path.join(DATA, "ch%d-normal.jsonl" % ch)
    if not os.path.exists(p):
        continue
    last = {}
    for line in open(p, encoding="utf-8"):
        line = line.strip()
        if not line:
            continue
        r = json.loads(line)
        last[r.get("idx")] = r
    c = collections.Counter(str(r.get("chapter_flag")) for r in last.values())
    print("ch%d: unique=%d chapter_flag=%s" % (ch, len(last), dict(c)))
    bad = [(i, r) for i, r in last.items() if r.get("chapter_flag") not in (ch, None)]
    print("     wrong-chapter (last): %d" % len(bad))
    for i, r in sorted(bad)[:12]:
        print("       idx=%s %s ch=%s ok=%s reason=%s" % (i, r.get("name"), r.get("chapter_flag"), r.get("ok"), str(r.get("reason"))[:50]))
    if len(bad) > 12:
        print("       ... %d more rooms" % (len(bad) - 12))
