# -*- coding: utf-8 -*-
"""crash_text.py — read the raw error text out of GameMaker's "Code Error" dialog.

Three techniques (ordered by reliability, each falling back to the next):
  1. Send WM_GETTEXT to the dialog's Edit control (works across processes; GetWindowTextW cannot read another process's control text — that was the root cause of the earlier empty captures)
  2. Click the Copy button (BM_CLICK); the game puts the full error stack on the clipboard, then read CF_UNICODETEXT
  3. Neither: return only the dialog title

Usage: python crash_text.py [--close]
"""
from __future__ import annotations

import ctypes
import ctypes.wintypes as wt
import json
import sys
import time

import winenum as W

user32 = W.user32
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

user32.SendMessageW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, ctypes.c_void_p]
user32.SendMessageW.restype = wt.LPARAM
user32.OpenClipboard.argtypes = [wt.HWND]
user32.OpenClipboard.restype = wt.BOOL
user32.EmptyClipboard.argtypes = []
user32.EmptyClipboard.restype = wt.BOOL
user32.CloseClipboard.argtypes = []
user32.CloseClipboard.restype = wt.BOOL
user32.GetClipboardData.argtypes = [wt.UINT]
user32.GetClipboardData.restype = wt.HANDLE
user32.IsClipboardFormatAvailable.argtypes = [wt.UINT]
user32.IsClipboardFormatAvailable.restype = wt.BOOL
user32.PostMessageW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
user32.PostMessageW.restype = wt.BOOL
kernel32.GlobalLock.argtypes = [wt.HANDLE]
kernel32.GlobalLock.restype = ctypes.c_void_p
kernel32.GlobalUnlock.argtypes = [wt.HANDLE]
kernel32.GlobalUnlock.restype = wt.BOOL

BM_CLICK = 0x00F5
WM_CLOSE = 0x0010
WM_GETTEXT = 0x000D
CF_UNICODETEXT = 13


def read_edit_text(h, cap: int = 65536) -> str:
    """Cross-process WM_GETTEXT (cross-process GetWindowTextW only gets the window title, not the control text)."""
    buf = ctypes.create_unicode_buffer(cap)
    try:
        user32.SendMessageW(h, WM_GETTEXT, cap, ctypes.cast(buf, ctypes.c_void_p))
    except Exception:
        return ""
    return buf.value or ""


def clipboard_text() -> str:
    for _ in range(10):
        if not user32.OpenClipboard(None):
            time.sleep(0.1)
            continue
        try:
            if not user32.IsClipboardFormatAvailable(CF_UNICODETEXT):
                return ""
            h = user32.GetClipboardData(CF_UNICODETEXT)
            if not h:
                return ""
            p = kernel32.GlobalLock(h)
            if not p:
                return ""
            try:
                return ctypes.wstring_at(p)
            finally:
                kernel32.GlobalUnlock(h)
        finally:
            user32.CloseClipboard()
    return ""


def clear_clipboard():
    if user32.OpenClipboard(None):
        try:
            user32.EmptyClipboard()
        finally:
            user32.CloseClipboard()


def error_dialog(pid: int):
    for w in W.top_windows(pid):
        if W.cls(w) == "#32770" and "error" in W.text(w).lower():
            return w
    return None


def click_copy(h) -> bool:
    for c in W.children(h):
        if W.cls(c) == "Button" and W.text(c).strip().lower() == "copy":
            try:
                user32.SendMessageW(c, BM_CLICK, 0, None)
            except Exception:
                return False
            return True
    return False


def error_text(pid: int, dlg=None) -> dict:
    """Get the raw error text: prefer the Edit control text, then Copy→clipboard. Returns {source, text}."""
    dlg = dlg or error_dialog(pid)
    if not dlg:
        return {"source": None, "text": ""}
    # 1) Edit control
    for c in W.children(dlg):
        if W.cls(c) in ("Edit", "RichEdit20W", "RICHEDIT50W"):
            t = read_edit_text(c)
            if t.strip():
                return {"source": "edit", "text": t}
    # 2) Copy → clipboard (clear it first so stale text from a previous round is not read)
    clear_clipboard()
    if click_copy(dlg):
        end = time.time() + 3.0
        while time.time() < end:
            t = clipboard_text()
            if t.strip():
                return {"source": "clipboard", "text": t}
            time.sleep(0.15)
    return {"source": "none", "text": ""}


def main(argv):
    pid = W.find_pid("DELTARUNE")
    if not pid:
        print(json.dumps({"alive": False, "pid": None}, ensure_ascii=False))
        return 1
    dlg = error_dialog(pid)
    if not dlg:
        print(json.dumps({"alive": True, "pid": pid, "dialog": None,
                          "titles": [W.text(h) for h in W.top_windows(pid)]}, ensure_ascii=False))
        return 0
    r = error_text(pid, dlg)
    print(json.dumps({"alive": True, "pid": pid, "dialog": W.text(dlg),
                      "source": r["source"], "len": len(r["text"]), "text": r["text"][:4000]},
                     ensure_ascii=False))
    if "--close" in argv:
        user32.PostMessageW(dlg, WM_CLOSE, 0, 0)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
