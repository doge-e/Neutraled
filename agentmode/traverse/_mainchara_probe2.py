# -*- coding: utf-8 -*-
import os, sys, time
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ntl import Ntl

def wait_alive(n, timeout=150.0):
    end = time.time() + timeout
    while time.time() < end:
        if n.stamp_age() < 3.0:
            f0 = n.frame(); time.sleep(0.6); f1 = n.frame()
            if f0 is not None and f1 is not None and f1 > f0: return True
        n.heartbeat(); time.sleep(0.4)
    return False

def ev(n, expr, timeout=8):
    return n.cmd("eval " + expr, timeout=timeout).strip()

n = Ntl(); n.ensure()
st = n.state()
print("A scope=%s room=%s frame=%s age=%.1f pid=%s" % (st.get("scope"), st.get("room"), st.get("frame"), n.stamp_age(), n.game_pid()))
if n.game_pid() is None:
    n.start_game(); time.sleep(3.0); print("started")
print("alive:", wait_alive(n, 150))
t0=time.time()
while time.time()-t0 < 120:
    st = n.state()
    if str(st.get("scope"))=="chapter4" and st.get("room"): break
    time.sleep(0.5)
print("B scope=%s room=%s frame=%s" % (st.get("scope"), st.get("room"), st.get("frame")))
print("mainchara inst_count=%s first=%s" % (ev(n, 'gml.inst_count("obj_mainchara")'), ev(n, 'gml.inst_first("obj_mainchara")')))
print("--- warp to room_cutscene_tester (crashes)")
print(n.cmd("warp room_cutscene_tester", timeout=25).strip()[:120])
time.sleep(3.0)
st = n.state()
print("C room=%s frame=%s age=%.1f" % (st.get("room"), st.get("frame"), n.stamp_age()))
print("D dialog:", n.cmd("state", timeout=6).strip()[:80])
# find the Code Error window
import subprocess
print("--- current game room (judge from state.stamp whether it refreshed)")
print("E age=%.1f" % n.stamp_age())