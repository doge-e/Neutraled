# -*- coding: utf-8 -*-
"""crash_probe.py — reproduce a room's crash and capture the scene (window title / child control text), without restarting; observe only.

Usage: python crash_probe.py <roomName> [chapter] [--no-boot]
"""
from __future__ import annotations

import json
import sys
import time

from traverse import Traverser, log
import winenum


def main(argv):
    args = [a for a in argv[1:] if not a.startswith("--")]
    no_boot = "--no-boot" in argv
    room = args[0]
    ch = int(args[1]) if len(args) > 1 else 1

    t = Traverser(ch, "normal", retry=True)
    if not no_boot:
        if not t.boot_if_needed():
            log("boot failed")
            return 1
        if not t.goto_chapter():
            log("goto failed")
            return 1
    pid = t.n.game_pid()
    try:
        st = t.n.state()
    except Exception as e:
        st = {"err": str(e)[:80]}
    log("starting pid=%s room=%s stamp_age=%.1f" % (pid, (st or {}).get("room"), t.n.stamp_age()))

    out = t.n.cmd("warp " + room, timeout=8.0)
    log("warp %s -> %s" % (room, json.dumps(out, ensure_ascii=False)[:200]))

    for i in range(8):
        time.sleep(1.0)
        pid = t.n.game_pid()
        age = t.n.stamp_age()
        try:
            st = t.n.state()
        except Exception as e:
            st = {"err": str(e)[:60]}
        log("t+%d pid=%s stamp_age=%.1f room=%s idx=%s" %
            (i + 1, pid, age, (st or {}).get("room"), (st or {}).get("roomIdx")))
        if pid:
            snap = winenum.snapshot(pid)
            brief = [{"cls": w["cls"], "title": w["title"], "vis": w["visible"],
                      "n": len(w["children"])} for w in snap["windows"]]
            log("   windows: " + json.dumps(brief, ensure_ascii=False))
            for w in snap["windows"]:
                if w["children"]:
                    log("   kids[%s]: %s" % (w["cls"], json.dumps(w["children"][:20], ensure_ascii=False)[:900]))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
