# -*- coding: utf-8 -*-
"""_mainchara_probe.py —— ch4 的 obj_mainchara.tower_shake_xoffset 预置实验

1. 启动并进 ch4；2. 读 obj_mainchara 实例 id 与该变量是否存在；3. 设置变量；
4. warp 到安全房间，再读 id/变量（判断 mainchara 是否 persistent）；
5. 若变量还在 -> warp 危险房间看是否还崩。"""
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
print("初始 scope=%s room=%s alive=%s" % (st.get("scope"), st.get("room"), n.alive(6)))
if n.game_pid() is None:
    print("启动游戏")
    n.start_game()
    time.sleep(3.0)
print("等游戏上线:", wait_alive(n, 150.0))
t0 = time.time()
while time.time() - t0 < 120:
    st = n.state()
    if str(st.get("scope")) == "chapter4" and st.get("room") not in (None, ""):
        break
    time.sleep(0.5)
print("scope=%s room=%s frame=%s" % (st.get("scope"), st.get("room"), st.get("frame")))

print("--- 1) 读 mainchara 实例")
print("inst_count:", ev(n, 'gml.inst_count("obj_mainchara")'))
print("inst_first:", ev(n, 'gml.inst_first("obj_mainchara")'))
print("var_get   :", ev(n, 'gml.var_get(gml.inst_first("obj_mainchara"), "tower_shake_xoffset")'))

print("--- 2) 设置 tower_shake_xoffset=0")
print("inst_set:", ev(n, 'gml.inst_set(gml.inst_first("obj_mainchara"), "tower_shake_xoffset", 0)'))
print("var_get :", ev(n, 'gml.var_get(gml.inst_first("obj_mainchara"), "tower_shake_xoffset")'))

print("--- 3) warp 安全房间 room_title_placeholder -> 判断是否 persistent")
print(n.cmd("warp room_title_placeholder", timeout=25).strip()[:160])
ok = n.wait_for(lambda s: str(s.get("room")) == "room_title_placeholder", timeout=10)
print("到位:", ok)
time.sleep(0.8)
print("inst_first:", ev(n, 'gml.inst_first("obj_mainchara")'))
print("var_get   :", ev(n, 'gml.var_get(gml.inst_first("obj_mainchara"), "tower_shake_xoffset")'))

print("--- 4) warp 危险房间 room_cutscene_tester")
print("warp 输出:", n.cmd("warp room_cutscene_tester", timeout=25).strip()[:160])
time.sleep(3.0)
st2 = n.state()
print("崩溃后: alive=%s room=%s frame=%s stamp_age=%.1f" % (n.alive(5), st2.get("room"), st2.get("frame"), n.stamp_age()))
print("done")