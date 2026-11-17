# -*- coding: utf-8 -*-
"""_try_crash.py —— 复现一个房间崩溃并用 WM_GETTEXT 抓错误原文（验证 crash_text 新版）。"""
import json
import sys
import time

import crash_text
import winenum as W
from traverse import Traverser


def main(argv):
    room = argv[1] if len(argv) > 1 else "room_flowershop_2f"
    t = Traverser(1, "normal")
    if not t.boot_if_needed() or not t.goto_chapter():
        print("prepare failed")
        return 1
    n = t.n
    print("before warp: room=%s" % (n.state().get("room")))
    n.cmd("warp %s" % room, timeout=20.0)
    time.sleep(2.5)
    pid = W.find_pid("DELTARUNE")
    out = {"room": room, "pid": pid, "alive": bool(pid)}
    if pid:
        dlg = crash_text.error_dialog(pid)
        out["dialog"] = W.text(dlg) if dlg else None
        if dlg:
            r = crash_text.error_text(pid, dlg)
            out["source"] = r["source"]
            out["text"] = r["text"][:3000]
        else:
            out["titles"] = [W.text(h) for h in W.top_windows(pid)]
    print(json.dumps(out, ensure_ascii=False, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
