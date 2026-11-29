# -*- coding: utf-8 -*-
"""Independent re-verification of the 14 mansion rooms: each room x two flag values x two rounds, one separate process per sample (kill -> restart -> sample one room -> kill)."""
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from traverse import Traverser  # noqa

ROOMS = [(156, "room_dw_mansion_dining_a"), (157, "room_dw_mansion_entrance"),
         (164, "room_dw_mansion_east_1f_secret"), (166, "room_dw_mansion_east_teacup_4"),
         (181, "room_dw_mansion_east_2f_transformed_new"),
         (182, "room_dw_mansion_east_2f_shortcut"),
         (184, "room_dw_mansion_east_2f_c"), (185, "room_dw_mansion_east_2f_c_a"),
         (186, "room_dw_mansion_east_2f_d"), (187, "room_dw_mansion_east_3f"),
         (188, "room_dw_mansion_east_3f_projection"), (190, "room_dw_mansion_acid_tunnel"),
         (192, "room_dw_mansion_acid_tunnel_loop_rouxls"),
         (194, "room_dw_mansion_east_4f_b")]
OUT = "agentmode/traverse/data/ch2-mansion-verify.json"


def main():
    res = []
    for idx, name in ROOMS:
        for rnd, order in ((1, (0, 7)), (2, (7, 0))):
            for flag in order:
                t = Traverser(2, "bside", raw=True)
                if not t.boot_if_needed():
                    res.append({"idx": idx, "room": name, "rnd": rnd, "want915": flag, "ok": False, "err": "boot"})
                    print("[%s] #%s rnd%d 915=%d boot failed" % (time.strftime("%H:%M:%S"), idx, rnd, flag)); continue
                if not t.goto_chapter():
                    res.append({"idx": idx, "room": name, "rnd": rnd, "want915": flag, "ok": False, "err": "goto"})
                    print("[%s] #%s rnd%d 915=%d chapter entry failed" % (time.strftime("%H:%M:%S"), idx, rnd, flag)); t.n.kill_game(); continue
                t.pre_warp = ["setflag 915 %d" % flag, "setflag 916 0"]
                t.n.cmd("warp PLACE_MENU raw")
                time.sleep(0.4)
                rec = t.visit(idx, name, time.time())
                fl = (rec.get("flags") or {})
                # rec["flags"] is the "non-zero table" after traverse.visit() folds it; 915=0 is not in the table => normalize with or 0
                valid = (rec.get("ok") and int(rec.get("chapter_flag") or -1) == 2
                         and int(fl.get("915") or 0) == flag)
                res.append({"idx": idx, "room": name, "rnd": rnd, "want915": flag,
                            "ok": bool(rec.get("ok")), "valid": bool(valid),
                            "reason": rec.get("reason"), "chapter_flag": rec.get("chapter_flag"),
                            "f915": fl.get("915"), "plot": rec.get("plot"), "dz": rec.get("dz"),
                            "inst_n": rec.get("inst_n"), "objs": rec.get("objs") or [],
                            "flags": fl, "msg": (rec.get("msg") or [])[:1],
                            "choice": rec.get("choice")})
                print("[%s] #%s %s rnd%d 915=%d ok=%s valid=%s inst=%s plot=%s f915=%s" % (
                    time.strftime("%H:%M:%S"), idx, name, rnd, flag, rec.get("ok"), valid,
                    rec.get("inst_n"), rec.get("plot"), fl.get("915")))
                t.n.kill_game()
                time.sleep(1.5)
                json.dump(res, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("DONE %d samples -> %s" % (len(res), OUT))


if __name__ == "__main__":
    main()
