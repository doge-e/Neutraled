"""Compare asset_get_index("room_cc_throneroom") on ch1 / ch2:
If ch2 returns -1 while ch1 returns a valid room id, that supports the claim that in ch2 these names are variable names rather than room assets.
Usage: python _asset_check.py [--chapter N] [--no-boot]
"""
import argparse
import sys
import time

from ntl import Ntl

NAMES = [
    "room_cc_throneroom",
    "room_cc_1f",
    "room_krisroom",
    "PLACE_MENU",
]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--chapter", type=int, default=0)
    ap.add_argument("--no-boot", action="store_true")
    a = ap.parse_args()
    n = Ntl()
    n.ensure()
    if a.chapter and not a.no_boot:
        st = n.state()
        want = "chapter%d" % a.chapter
        if st.get("scope") != want:
            print("switching chapter -> %d (currently %s)" % (a.chapter, st.get("scope")))
            n.cmd("goto %d" % a.chapter, timeout=6.0)
            t0 = time.time()
            while time.time() - t0 < 90:
                time.sleep(1.0)
                s = n.state()
                if s.get("scope") == want:
                    break
    st = n.state()
    print("scope=%s room=%s idx=%s" % (st.get("scope"), st.get("room"), st.get("roomIdx")))
    for nm in NAMES:
        out = n.cmd('eval asset_get_index("%s")' % nm, timeout=8.0)
        print("%-24s -> %s" % (nm, (out or "").strip().replace("\n", " | ")[:200]))


if __name__ == "__main__":
    main()