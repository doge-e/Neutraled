# -*- coding: utf-8 -*-
"""取 room_dw_mansion_east_4f_b 在 phase 0 / phase 3 下的 instances.json 原文并 diff（给 lead 反查 obj_soliddark）。"""
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from traverse import Traverser  # noqa

ROOM = "room_dw_mansion_east_4f_b"
IDX = 194
OUT = "agentmode/traverse/data"


def main():
    t = Traverser(2, "bside", raw=True)
    if not t.boot_if_needed() or not t.goto_chapter():
        print("启动/进章失败")
        return
    dump = {}
    for flag in (0, 20):
        t.pre_warp = ["setflag 915 %d" % flag, "setflag 916 0"]
        t.n.cmd("warp PLACE_MENU raw")
        time.sleep(0.5)
        t0 = time.time()
        # pre_warp 只在 visit() 里生效，手动 warp 必须自己发
        t.n.cmd("setflag 915 %d" % flag)
        t.n.cmd("setflag 916 0")
        time.sleep(0.15)
        t.n.cmd("warp %s raw" % ROOM)
        time.sleep(1.2)
        t.n.cmd("instances")
        time.sleep(0.5)
        d = t.n.read_json_newest("instances.json", min_mtime=t0)
        dump[flag] = d or {}
        items = (d or {}).get("items") or []
        print("phase915=%d: n=%d room=%s" % (flag, len(items), (d or {}).get("room")))
        json.dump(d, open(os.path.join(OUT, "4fb-inst-915-%d.json" % flag), "w", encoding="utf-8"),
                  ensure_ascii=False, indent=1)
    a = {(x.get("obj"), x.get("x"), x.get("y"), x.get("idx")) for x in (dump[0].get("items") or [])}
    b = {(x.get("obj"), x.get("x"), x.get("y"), x.get("idx")) for x in (dump[20].get("items") or [])}
    print("")
    print("== 只在 phase0 (915=0) 里有 ==")
    for x in sorted(a - b, key=lambda z: str(z)):
        print("  ", x)
    print("== 只在 phase3 (915=20) 里有 ==")
    for x in sorted(b - a, key=lambda z: str(z)):
        print("  ", x)
    # 按对象名计数对比
    def cnt(items):
        c = {}
        for x in items:
            c[x.get("obj")] = c.get(x.get("obj"), 0) + 1
        return c
    ca, cb = cnt(dump[0].get("items") or []), cnt(dump[20].get("items") or [])
    print("")
    print("== 对象计数差异 ==")
    for k in sorted(set(ca) | set(cb)):
        if ca.get(k) != cb.get(k):
            print("  %-30s phase0=%s phase3=%s" % (k, ca.get(k), cb.get(k)))


if __name__ == "__main__":
    main()
