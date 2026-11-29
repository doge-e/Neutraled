# -*- coding: utf-8 -*-
import json, os, time, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ntl import Ntl, agent_dir_candidates
n = Ntl()
pid = n.game_pid()
print("pid:", pid, "stamp_age: %.1f" % n.stamp_age())
try:
    st = n.state()
    print("scope:", st.get("scope"), "room:", st.get("room"), "idx:", st.get("roomIdx"), "frame:", st.get("frame"))
except Exception as e:
    print("state err:", e)
# most recent outbox
for d in agent_dir_candidates():
    p = os.path.join(d, "outbox.ndjson")
    if os.path.exists(p):
        print("outbox:", p, os.path.getsize(p), time.strftime("%H:%M:%S", time.localtime(os.path.getmtime(p))))
    e = os.path.join(d, "event.log")
    if os.path.exists(e):
        tail = open(e, encoding="utf-8", errors="replace").readlines()[-3:]
        print("event tail:", [t.strip() for t in tail])
