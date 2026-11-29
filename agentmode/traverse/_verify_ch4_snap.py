# -*- coding: utf-8 -*-
"""_verify_ch4_snap.py — verify the cross-chapter snapshot contamination fix: chapter should be 4, and the rooms that always crashed on tower_shake no longer crash."""
from __future__ import annotations

import json
import os
import sys
import time

import crash_text as CT
import winenum as W
from traverse import Traverser, log

ROOMS = ["room_krishallway", "room_torroom", "room_krisroom"]


def main():
    out = {"stages": []}
    t = Traverser(4, "normal")
    if not t.boot_if_needed() or not t.goto_chapter():
        out["error"] = "boot_or_goto_failed"
        print(json.dumps(out, ensure_ascii=False))
        return 1
    st = t.n.state()
    out["scope"] = st.get("scope")
    out["room0"] = st.get("room")
    out["chapter_state"] = st.get("chapter")
    try:
        out["eval_chapter"] = t.n.cmd('eval gml.get_global("chapter")', timeout=10.0)
    except Exception as e:
        out["eval_chapter"] = "ERR " + str(e)[:100]
    try:
        out["eval_reject"] = t.n.cmd('eval gml.get_global("ntl_snap_reject")', timeout=10.0)
    except Exception as e:
        out["eval_reject"] = "ERR " + str(e)[:100]
    for room in ROOMS:
        rec = {"room": room}
        try:
            rec["warp_out"] = t.n.cmd("warp %s" % room, timeout=25.0)
        except Exception as e:
            rec["warp_err"] = str(e)[:120]
        time.sleep(2.6)
        pid = W.find_pid("DELTARUNE")
        rec["pid"] = pid
        if not pid:
            rec["result"] = "process_dead"
            out["stages"].append(rec)
            break
        dlg = CT.error_dialog(pid)
        rec["dialog"] = bool(dlg)
        rec["room_now"] = str(t.n.state().get("room") or "")
        rec["roomIdx"] = t.n.state().get("roomIdx")
        if dlg:
            r = CT.error_text(pid, dlg)
            rec["err_text"] = (r.get("text") or "")[:400]
            rec["result"] = "code_error"
        else:
            rec["result"] = "ok" if rec["room_now"] == room else "room_mismatch"
        out["stages"].append(rec)
        if dlg:
            break
    print(json.dumps(out, ensure_ascii=False, indent=1))
    p = os.path.join(os.path.dirname(os.path.abspath(__file__)), "logs", "verify-ch4.json")
    with open(p, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
    return 0


if __name__ == "__main__":
    sys.exit(main())