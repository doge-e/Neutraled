# -*- coding: utf-8 -*-
"""Minimal check: whether warp works in the current state."""
import json, time
from ntl import Ntl

n = Ntl()
print("pid=", n.game_pid())
n.ensure()
time.sleep(0.5)
s = n.state()
print("before:", s.get("scope"), s.get("room"), s.get("roomIdx"), "ch=", s.get("chapter"))
out = n.cmd("warp room_hospital_hallway", timeout=10)
print("warp_out:", (out or "").strip()[:300])
for i in range(12):
    time.sleep(0.5)
    s = n.state()
    print("  +%.1fs room=%s idx=%s frame=%s" % ((i+1)*0.5, s.get("room"), s.get("roomIdx"), s.get("frame")))
    if int(s.get("roomIdx", -1)) == 35:
        break
print("final:", json.dumps({k: s.get(k) for k in ("scope","room","roomIdx","chapter","plot","darkzone")}, ensure_ascii=False))
