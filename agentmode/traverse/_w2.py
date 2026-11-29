# -*- coding: utf-8 -*-
"""Diagnosis: warp from PLACE_MENU vs warp from another room."""
import json, sys, time
from ntl import Ntl

n = Ntl()
n.ensure()
time.sleep(0.5)
target = sys.argv[1] if len(sys.argv) > 1 else "room_dw_mansion_east_4f_b"

def dump(tag, s):
    print("%s room=%s idx=%s frame=%s ch=%s plot=%s dz=%s" % (
        tag, s.get("room"), s.get("roomIdx"), s.get("frame"), s.get("chapter"),
        s.get("plot"), s.get("darkzone")))

print("=== step1: back to PLACE_MENU ===")
o = n.cmd("warp PLACE_MENU", timeout=10)
print("out:", " ".join((o or "").split())[:200])
time.sleep(2)
dump("menu:", n.state())

print("=== step2: warp %s ===" % target)
o = n.cmd("warp " + target, timeout=10)
print("out:", " ".join((o or "").split())[:250])
for i in range(10):
    time.sleep(0.4)
    s = n.state()
    dump("  +%.1fs" % ((i+1)*0.4), s)
    if str(s.get("room")) == target:
        break
print("=== step3: warp once more (if it failed) ===")
o = n.cmd("warp " + target, timeout=10)
print("out:", " ".join((o or "").split())[:250])
time.sleep(2.5)
dump("final:", n.state())
