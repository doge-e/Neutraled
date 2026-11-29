# -*- coding: utf-8 -*-
"""Read a log file, detecting the encoding automatically (PowerShell Tee-Object writes UTF-16LE by default).
Usage: python _readlog.py <file> [tail_chars]
"""
import re, sys

p = sys.argv[1]
tail = int(sys.argv[2]) if len(sys.argv) > 2 else 4000
raw = open(p, "rb").read()
cands = []
for enc in ("utf-8", "utf-16-le", "utf-16", "gbk"):
    try:
        cands.append(raw.decode(enc))
    except Exception:
        pass
if not cands:
    cands = [raw.decode("utf-8", errors="replace")]
txt = min(cands, key=lambda s: s.count("\ufffd"))
# collapse the large party array
txt = re.sub(r'\{"id": \d+, "hp": \d+, "maxhp": \d+\},?\s*', "", txt)
sys.stdout.write(txt[-tail:])
