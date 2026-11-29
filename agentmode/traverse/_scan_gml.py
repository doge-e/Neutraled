# -*- coding: utf-8 -*-
"""_scan_gml.py — find, in data.win's string table, the variable/resource names that occur in GML."""
import sys, re

def scan(path, needles, ctx=60):
    data = open(path, "rb").read()
    print("==", path, len(data), "bytes")
    for nd in needles:
        b = nd.encode("ascii")
        hits = []
        i = 0
        while True:
            i = data.find(b, i)
            if i < 0: break
            hits.append(i)
            i += 1
            if len(hits) > 40: break
        print("%-28s hits=%d" % (nd, len(hits)))
        for h in hits[:6]:
            seg = data[max(0,h-ctx):h+len(b)+ctx]
            try:
                txt = seg.decode("latin-1")
            except Exception:
                txt = "?"
            txt = re.sub(r"[^ -~]", ".", txt)
            print("   @%08x  %s" % (h, txt))

if __name__ == "__main__":
    p = sys.argv[1]
    needles = sys.argv[2:]
    scan(p, needles)
