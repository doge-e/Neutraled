import os, sys
GAME = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE"
DEFAULT = ["scr_draw_battle_outline", "room_dw_teevie_cutscene_01", "spr_cutscene_27_1",
           "obj_b1mailroom_intro", "room_cc_throneroom", "room_cc_1f", "obj_controller_mansion_traffic"]
NEEDLES = sys.argv[1:] or DEFAULT
chapters = [int(x) for x in sys.argv[1:]] if False else (1,2,3,4,5)
for ch in chapters:
    cur = os.path.join(GAME, "chapter%d_windows" % ch, "data.win")
    bak = os.path.join(GAME, "backup", "chapter%d_windows" % ch, "data.win")
    if not (os.path.exists(cur) and os.path.exists(bak)):
        print("ch%d missing file" % ch); continue
    a = open(cur, "rb").read(); b = open(bak, "rb").read()
    print("ch%d (cur %d B / bak %d B):" % (ch, len(a), len(b)))
    for n in NEEDLES:
        na = a.count(n.encode()); nb = b.count(n.encode())
        mark = "" if na == nb else "  <<< DIFF"
        print("    %-42s %d/%d%s" % (n, na, nb, mark))