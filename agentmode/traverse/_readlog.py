# -*- coding: utf-8 -*-
"""读日志文件，自动判编码（PowerShell Tee-Object 默认写 UTF-16LE）。
用法： python _readlog.py <file> [tail_chars]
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
# 折叠 party 大数组
txt = re.sub(r'\{"id": \d+, "hp": \d+, "maxhp": \d+\},?\s*', "", txt)
sys.stdout.write(txt[-tail:])
