# -*- coding: utf-8 -*-
import os, io, sys
base = os.path.join(os.environ.get("LOCALAPPDATA", ""), "DELTARUNE")
print("base:", base, os.path.isdir(base))
files = []
for f in sorted(os.listdir(base)):
    p = os.path.join(base, f)
    if os.path.isfile(p) and f.startswith("filech"):
        files.append((f, os.path.getsize(p), int(os.path.getmtime(p))))
for f, sz, mt in files:
    import time
    print("  ", f, sz, time.strftime("%m-%d %H:%M", time.localtime(mt)))
ini = os.path.join(base, "dr.ini")
txt = io.open(ini, encoding="utf-8", errors="replace").read()
cur = None
print("--- ini SideB/Name ---")
for line in txt.splitlines():
    s = line.strip()
    if s.startswith("["):
        cur = s
    elif cur and (s.startswith("SideB") or s.startswith("Name")):
        print("  ", cur, s)
