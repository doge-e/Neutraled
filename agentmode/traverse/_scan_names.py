import sys, os
GAME = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE"
NEEDLES = ["scr_draw_battle_outline", "room_dw_teevie_cutscene_01", "spr_cutscene_27_1",
           "obj_b1mailroom_intro", "room_cc_throneroom", "room_cc_1f"]
for ch in (1,2,3,4,5):
    p = os.path.join(GAME, "chapter%d_windows" % ch, "data.win")
    if not os.path.exists(p):
        print("ch%d missing %s" % (ch, p)); continue
    data = open(p, "rb").read()
    out = []
    for n in NEEDLES:
        out.append("%s=%d" % (n, data.count(n.encode("utf-8")) if False else data.count(n.encode())))
    print("ch%d (%d B): %s" % (ch, len(data), "  ".join(out)))