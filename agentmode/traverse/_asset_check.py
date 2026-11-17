"""对照 ch1 / ch2 的 asset_get_index("room_cc_throneroom")：
若 ch2 返回 -1 而 ch1 返回有效 room id，就佐证「这些名字在 ch2 里是变量名而非 room 资源」。
用法：python _asset_check.py [--chapter N] [--no-boot]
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
            print("切章节 -> %d（当前 %s）" % (a.chapter, st.get("scope")))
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