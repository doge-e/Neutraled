# -*- coding: utf-8 -*-
"""B 面阶段一采样房间清单。

lead 定的口径（m01363）：B 面**不是换房间、是同一批房间换行为**，改动是间接的
（`scr_sideb_active()` 在 ch4 被 107 个文件调用），所以**逐房间比对实例清单很可能看不出差异**，
要比**运行时状态**（非零 flag 差集 / plot / 对白槽 / 队伍敌人配置）。因此只挑 20–30 间代表性房间，
不跑全部 200+ 间。

选样依据：
  · 含 sideb 场景对象的房间（差异最直接；ch2 只有 3 间：35 / 194 / 200）
  · 城镇 NPC、商店、存档点、一个 boss
  · 有 `scr_sideb_active()` 分支的常去场景

注意：**ch1 不做 B 面**（dump/ch1 全目录 sideb 0 命中，且 bside/templates 没有 chapter1.sav）。
ch4/ch5 没有 B 面存档模板，只能构造状态（`setflag 915 20`），报告里必须标 `constructed: true`。
"""

BSIDE_ROOMS = {
    2: [
        # 含 sideb 场景对象的 3 间（必选）
        "room_hospital_hallway",
        "room_dw_mansion_east_4f_b",
        "room_dw_mansion_fountain",
        # 城镇 NPC / 商店
        "room_town_south", "room_town_north", "room_townhall",
        "room_shop1", "room_shop_ch2_music", "room_shop_ch2_swatch", "room_shop_ch2_spamton",
        # 存档点（scr_sideb_active 常用于存档点 UI）
        "room_dw_cyber_savepoint", "room_dw_city_savepoint",
        # 城堡 / 暗世界主场景
        "room_castle_town", "room_dw_castle_area_2", "room_dw_cyber_intro_connector",
        "room_dw_cyber_musical_shop", "room_dw_city_entrance",
        # mansion 内部 + boss
        "room_dw_mansion_kitchen", "room_dw_mansion_noelle_room", "room_dw_mansion_gigaqueen",
    ],
    3: [
        # 城镇（B 面里 NPC 对白变体最多的地方）
        "room_town_krisyard", "room_town_northwest", "room_town_north", "room_town_mid",
        "room_town_south", "room_town_school", "room_town_church", "room_town_shelter",
        "room_townhall", "room_flowershop_1f", "room_flowershop_2f",
        # 医院 / 学校
        "room_hospital_lobby", "room_hospital_hallway", "room_hospital_rudy", "room_schoollobby",
        # 暗世界
        "room_castle_tutorial", "room_dw_castle_west_cliff", "room_dw_castle_area_1",
        "room_dw_castle_town", "room_dw_ralsei_castle_front", "room_dw_castle_cafe",
        "room_shop1", "room_shop_music",
        # boss / 特殊
        "room_town_krisyard_dark", "room_dw_b3bs_rouxls_boss", "room_dw_b3bs_shop",
    ],
    4: [
        # ch4 无模板 -> 构造状态；只取少量关键房间做「有无差异」的初筛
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
        print("ch%d: %d 间" % (ch, len(rs)))
        print("  " + ", ".join(rs))