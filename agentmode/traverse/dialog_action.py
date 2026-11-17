# -*- coding: utf-8 -*-
"""dialog_action.py —— 对 GameMaker "Code Error" 对话框执行动作：copy / ignore / abort / close。

用法： python dialog_action.py ignore    （点 Ignore，让游戏继续跑，可能反复弹窗）
       python dialog_action.py copy      （点 Copy 并打印剪贴板里的错误原文）
"""
from __future__ import annotations

import json
import sys
import time

import winenum as W
import crash_text as CT

ACTIONS = {"copy": "Copy", "ignore": "Ignore", "abort": "Abort", "clear": "Clear"}


def press(hdlg, label) -> bool:
    for c in W.children(hdlg):
        if W.cls(c) == "Button" and W.text(c).strip().lower() == label.lower():
            CT.user32.SendMessageW(c, CT.BM_CLICK, 0, 0)
            return True
    return False


def main(argv):
    act = (argv[1] if len(argv) > 1 else "copy").lower()
    pid = W.find_pid("DELTARUNE")
    if not pid:
        print(json.dumps({"alive": False}, ensure_ascii=False))
        return 1
    dlg = CT.error_dialog(pid)
    if not dlg:
        print(json.dumps({"alive": True, "pid": pid, "dialog": None}, ensure_ascii=False))
        return 0
    res = {"alive": True, "pid": pid, "action": act, "pressed": False}
    if act == "close":
        CT.user32.PostMessageW(dlg, CT.WM_CLOSE, 0, 0)
        res["pressed"] = True
    else:
        res["pressed"] = press(dlg, ACTIONS.get(act, "Copy"))
    time.sleep(0.5)
    if act == "copy":
        res["text"] = CT.clipboard_text().strip()[:2000]
    res["dialog_still"] = bool(CT.error_dialog(pid))
    print(json.dumps(res, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
