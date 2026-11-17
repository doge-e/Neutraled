# -*- coding: utf-8 -*-
import os, json, glob
from ntl import agent_dir_candidates
for d in agent_dir_candidates():
    sd = os.path.join(d, "snap")
    print("=== ", sd, os.path.isdir(sd))
    if os.path.isdir(sd):
        fs = sorted(glob.glob(os.path.join(sd, "room_*.json")))
        print("   count:", len(fs))
        print("   idx:", [os.path.basename(f) for f in fs][:200])
