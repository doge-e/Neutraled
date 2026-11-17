# -*- coding: utf-8 -*-
import os, re, sys
root = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE"
for ch in range(1, 6):
    p = os.path.join(root, "chapter%d_windows" % ch, "data.win")
    if not os.path.exists(p):
        print("ch%d: data.win MISSING" % ch); continue
    b = open(p, "rb").read()
    low = b.lower()
    hits = {k: low.count(k) for k in (b"sideb", b"b_side", b"bside")}
    names = set()
    for m in re.finditer(rb"[A-Za-z0-9_\.]{3,60}", b):
        s = m.group(0)
        if b"sideb" in s.lower():
            names.add(s.decode("latin-1"))
    print("ch%d size=%.1fMB counts=%s" % (ch, len(b)/1e6, hits))
    print("    names:", sorted(names)[:40])
