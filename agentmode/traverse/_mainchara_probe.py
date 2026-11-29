# -*- coding: utf-8 -*-
"""_mainchara_probe.py — ch4 experiment: pre-setting obj_mainchara.tower_shake_xoffset

1. start and enter ch4; 2. read the obj_mainchara instance id and whether the variable exists; 3. set the variable;
4. warp to a safe room, then read the id/variable again (to tell whether mainchara is persistent);
5. if the variable is still there -> warp to the dangerous room and see whether it still crashes."""
import json, os, sys, time
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ntl import Ntl

def wait_alive(n, timeout=150.0):
    end = time.time() + timeout
    while time.time() < end:
        if n.stamp_age() < 3.0:
            f0 = n.frame(); time.sleep(0.6); f1 = n.frame()
            if f0 is not None and f1 is not None and f1 > f0:
                return True
        n.heartbeat(); time.sleep(0.4)
    return False

def ev(n, expr, timeout=8):
    return n.cmd("eval " + expr, timeout=timeout).strip()

n = Ntl()
n.ensure()
st = n.state()
print("initial scope=%s room=%s alive=%s" % (st.get("scope"), st.get("room"), n.alive(6)))
if n.game_pid() is None:
    print("starting the game")
    n.start_game()
    time.sleep(3.0)
print("waiting for the game to come up:", wait_alive(n, 150.0))
t0 = time.time()
while time.time() - t0 < 120:
    st = n.state()
    if str(st.get("scope")) == "chapter4" and st.get("room") not in (None, ""):
        break
    time.sleep(0.5)
print("scope=%s room=%s frame=%s" % (st.get("scope"), st.get("room"), st.get("frame")))

print("--- 1) read the mainchara instance")
print("inst_count:", ev(n, 'gml.inst_count("obj_mainchara")'))
print("inst_first:", ev(n, 'gml.inst_first("obj_mainchara")'))
print("var_get   :", ev(n, 'gml.var_get(gml.inst_first("obj_mainchara"), "tower_shake_xoffset")'))

print("--- 2) set tower_shake_xoffset=0")
print("inst_set:", ev(n, 'gml.inst_set(gml.inst_first("obj_mainchara"), "tower_shake_xoffset", 0)'))
print("var_get :", ev(n, 'gml.var_get(gml.inst_first("obj_mainchara"), "tower_shake_xoffset")'))

print("--- 3) warp to the safe room room_title_placeholder -> check persistence")
print(n.cmd("warp room_title_placeholder", timeout=25).strip()[:160])
ok = n.wait_for(lambda s: str(s.get("room")) == "room_title_placeholder", timeout=10)
print("arrived:", ok)
time.sleep(0.8)
print("inst_first:", ev(n, 'gml.inst_first("obj_mainchara")'))
print("var_get   :", ev(n, 'gml.var_get(gml.inst_first("obj_mainchara"), "tower_shake_xoffset")'))

print("--- 4) warp to the dangerous room room_cutscene_tester")
print("warp output:", n.cmd("warp room_cutscene_tester", timeout=25).strip()[:160])
time.sleep(3.0)
st2 = n.state()
print("after the crash: alive=%s room=%s frame=%s stamp_age=%.1f" % (n.alive(5), st2.get("room"), st2.get("frame"), n.stamp_age()))
print("done")