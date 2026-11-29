# -*- coding: utf-8 -*-
"""winenum.py — pure ctypes enumeration of a process's windows and child control text (Code Error attribution), without depending on PowerShell.

Usage:
  python winenum.py [process name or pid]
Output JSON: {alive, pid, windows:[{title, cls, visible, rect, children:[{cls, text}]}]}
"""
from __future__ import annotations

import ctypes
import ctypes.wintypes as wt
import json
import sys

user32 = ctypes.WinDLL("user32", use_last_error=True)
EnumProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)

user32.EnumWindows.argtypes = [EnumProc, wt.LPARAM]
user32.EnumWindows.restype = wt.BOOL
user32.EnumChildWindows.argtypes = [wt.HWND, EnumProc, wt.LPARAM]
user32.EnumChildWindows.restype = wt.BOOL
user32.GetWindowTextW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]
user32.GetWindowTextW.restype = ctypes.c_int
user32.GetClassNameW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]
user32.GetClassNameW.restype = ctypes.c_int
user32.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
user32.GetWindowThreadProcessId.restype = wt.DWORD
user32.IsWindowVisible.argtypes = [wt.HWND]
user32.IsWindowVisible.restype = wt.BOOL
user32.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
user32.GetWindowRect.restype = wt.BOOL
user32.GetParent.argtypes = [wt.HWND]
user32.GetParent.restype = wt.HWND


def text(h) -> str:
    buf = ctypes.create_unicode_buffer(8192)
    user32.GetWindowTextW(h, buf, 8192)
    return buf.value


def cls(h) -> str:
    buf = ctypes.create_unicode_buffer(512)
    user32.GetClassNameW(h, buf, 512)
    return buf.value


def pid_of(h) -> int:
    p = wt.DWORD(0)
    user32.GetWindowThreadProcessId(h, ctypes.byref(p))
    return int(p.value)


def rect(h):
    r = wt.RECT()
    if user32.GetWindowRect(h, ctypes.byref(r)):
        return [int(r.left), int(r.top), int(r.right), int(r.bottom)]
    return None


def top_windows(pid: int) -> list:
    out = []

    def cb(h, lp):
        if pid_of(h) == pid:
            out.append(h)
        return True

    user32.EnumWindows(EnumProc(cb), 0)
    return out


def children(h) -> list:
    out = []

    def cb(c, lp):
        out.append(c)
        return True

    user32.EnumChildWindows(h, EnumProc(cb), 0)
    return out


def snapshot(pid: int) -> dict:
    wins = []
    for h in top_windows(pid):
        kids = []
        for c in children(h):
            t = text(c)
            k = cls(c)
            if t or k in ("Edit", "Static", "Button", "#32770"):
                kids.append({"cls": k, "text": t[:800]})
        wins.append({
            "title": text(h),
            "cls": cls(h),
            "visible": bool(user32.IsWindowVisible(h)),
            "rect": rect(h),
            "children": kids[:60],
        })
    wins.sort(key=lambda w: (not w["visible"], w["cls"] == "YYGameMakerYY"))
    return {"alive": True, "pid": pid, "windows": wins}


def find_pid(name: str = "DELTARUNE"):
    try:
        from ntl import Ntl  # reuse the same pid probing
        return Ntl().game_pid()
    except Exception:
        pass
    import subprocess
    try:
        o = subprocess.run(["tasklist", "/FI", "IMAGENAME eq %s.exe" % name, "/FO", "CSV", "/NH"],
                           capture_output=True, text=True, timeout=10).stdout
        for line in o.splitlines():
            parts = [p.strip('"') for p in line.split('","')]
            if parts and parts[0].lower().startswith(name.lower()):
                return int(parts[1])
    except Exception:
        pass
    return None


def main(argv):
    arg = argv[1] if len(argv) > 1 else "DELTARUNE"
    pid = int(arg) if arg.isdigit() else find_pid(arg)
    if not pid:
        print(json.dumps({"alive": False, "pid": None, "windows": []}, ensure_ascii=False))
        return 1
    print(json.dumps(snapshot(pid), ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
