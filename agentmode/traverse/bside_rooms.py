# -*- coding: utf-8 -*-
"""B-side phase-1 sampling room list.

Lead's definition (m01363): the B-side is **not a different set of rooms but different behaviour in the same rooms**, and the change is indirect
(`scr_sideb_active()` is called from 107 files in ch4), so **comparing instance lists room by room will very likely show no difference**;
what must be compared is **runtime state** (non-zero flag difference set / plot / dialogue slots / party and enemy setup). So only 20-30 representative rooms are picked,
not all 200+ rooms.

Selection criteria:
  · rooms containing sideb scene objects (the most direct difference; ch2 has only 3: 35 / 194 / 200)
  · town NPCs, shops, save points, one boss
  · frequently visited scenes with a `scr_sideb_active()` branch

Note: **ch1 has no B-side** (a sideb search over the whole dump/ch1 directory finds 0 hits, and bside/templates has no chapter1.sav).
ch4/ch5 have no B-side save template, so the state can only be constructed (`setflag 915 20`) and the report must mark `constructed: true`.
"""

BSIDE_ROOMS = {
    2: [
        # the 3 rooms containing sideb scene objects (mandatory)
        "room_hospital_hallway",
        "room_dw_mansion_east_4f_b",
        "room_dw_mansion_fountain",
        # town NPCs / shops
        "room_town_south", "room_town_north", "room_townhall",
        "room_shop1", "room_shop_ch2_music", "room_shop_ch2_swatch", "room_shop_ch2_spamton",
        # save points (scr_sideb_active is commonly used for save-point UI)
        "room_dw_cyber_savepoint", "room_dw_city_savepoint",
        # castle / main Dark World scenes
        "room_castle_town", "room_dw_castle_area_2", "room_dw_cyber_intro_connector",
        "room_dw_cyber_musical_shop", "room_dw_city_entrance",
        # mansion interior + boss
        "room_dw_mansion_kitchen", "room_dw_mansion_noelle_room", "room_dw_mansion_gigaqueen",
    ],
    3: [
        # town (where B-side NPC dialogue variants are the most numerous)
        "room_town_krisyard", "room_town_northwest", "room_town_north", "room_town_mid",
        "room_town_south", "room_town_school", "room_town_church", "room_town_shelter",
        "room_townhall", "room_flowershop_1f", "room_flowershop_2f",
        # hospital / school
        "room_hospital_lobby", "room_hospital_hallway", "room_hospital_rudy", "room_schoollobby",
        # Dark World
        "room_castle_tutorial", "room_dw_castle_west_cliff", "room_dw_castle_area_1",
        "room_dw_castle_town", "room_dw_ralsei_castle_front", "room_dw_castle_cafe",
        "room_shop1", "room_shop_music",
        # boss / special
        "room_town_krisyard_dark", "room_dw_b3bs_rouxls_boss", "room_dw_b3bs_shop",
    ],
    4: [
        # ch4 has no template -> constructed state; take only a few key rooms for a first "difference or not" screen
        "room_town_north", "room_town_mid", "room_town_church",
        "room_krisroom", "room_torroom", "room_torhouse",
    ],
    5: [],
}


def rooms_of(chapter: int):
    return list(BSIDE_ROOMS.get(chapter) or [])


if __name__ == "__main__":
    import sys
    for ch in (2, 3, 4):
        rs = rooms_of(ch)
        print("ch%d: %d rooms" % (ch, len(rs)))
        print("  " + ", ".join(rs))