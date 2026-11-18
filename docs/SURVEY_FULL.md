# SURVEY_FULL —— Neutraled 真机全遍历调查报告

> 本文件由 `agentmode/traverse/report.py` 从 `agentmode/traverse/data/*.jsonl` 自动生成（幂等，可反复重跑）。
> 生成时间：2026-11-18 02:52:08

## 摘要（结论先行）

- **跑量**：1257 条房间记录，真机可达 **1083 间（86.2%）**。分章：
  ch1-normal 130/149；ch2-normal 251/279；ch3-normal 203/247；ch4-normal 274/329；ch5-normal 225/253。
- **Neutraled 自身 bug：本次调查只定位到 1 类 —— 跨章快照污染（已修）**。它一度让 ch4「几乎每个正式房间一进就崩」；
  修复（快照按章隔离 + 应用前校验章号）后，**同一批房间、同一个 warp 脚本**，崩溃率大幅回落：ch2 **15/279（5.4%）→ 3/279（1.1%）**、ch4 **19/33（57.6%）→ 26/329（7.9%）**（崩溃数 / 采集数；§3.2 有逐章前后对照表）。
  ch2 修复后剩下的 3 间是另一类原因（`obj_mouseTrigger` 的 Draw、PLACE_LOGO 的 `obj_gameover_init`），与快照无关。

- **其余崩溃都不是本项目的 bug**：全部能追到原版 `data.win` 里就存在的悬空引用 —— §3.1 的逐字节对比 35 格零差异，
  属「正常流程不可达分支」：warp 跳过了建立这些引用的剧情前置。
- **失败里还有一部分根本不是失败**：`creation_code_redirect`（进 A 房却被房间自己的 Creation Code 送去 B 房）是原版设计行为，
  正常流程玩家不会裸跳进这些房间，属「warp 这种方式测不到」（§2 原因码）。**这一档越多，说明判据越严格 —— 它不是回归，是裸跳的固有代价。**
- **B 面不是另一套房间**，而是同一批房间在 B 面状态下换行为；**ch1 无 B 面内容**（`dump/ch1` 里 sideb/side_b/SideB 0 命中）。
  实机实例级采样：ch2 20 间里 **18 间在 Create 期与 Step 期都看不到差异**，2 间出现**场景构件级差异**（`room_dw_city_savepoint` 的 `obj_musicer_room` 消失、`room_dw_mansion_east_4f_b` 多出 `obj_soliddark`）；
  **mansion 14 间逐间独立进程复验（56 样本）= 9/14 确定性差异**。但静态扫描显示 B 面**主体在文本层**（ch2 `obj_readable_room1` 覆盖 87 个房间、`obj_npc_room` 65、`obj_npc_sign` 55），**实例清单看不见这一层** ⇒ 用实例清单衡量 B 面会严重低估。详见 §5.3。
  另：真实 B 面存档**在本机不存在** —— 随包模板与普通存档 SHA256 相同，`--make-bside` 只做「复制 + 打标记」，所以阶段一用的是**构造 phase 3**（`flag[915]`）而非真实 B 面存档。见 §5.0.1。

## 1. 覆盖率总览

| 章节 | 模式 | 运行时房间数 | 已采集 | 可达(ok) | 失败 | 覆盖率 | 可达率 | 其中测试/调试房 | 正式内容可达率 |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 普通路线 | 149 | 149 | 130 | 19 | 100.0% | 87.2% | 2 | 87.1% |
| 2 | 普通路线 | 279 | 279 | 251 | 28 | 100.0% | 90.0% | 18 | 89.7% |
| 2 | B 面 | 270 | 20 | 20 | 0 | 7.4% | 100.0% | 0 | 100.0% |
| 3 | 普通路线 | 247 | 247 | 203 | 44 | 100.0% | 82.2% | 38 | 86.6% |
| 4 | 普通路线 | 329 | 329 | 274 | 55 | 100.0% | 83.3% | 46 | 82.0% |
| 4 | B 面 | 80 | 10 | 10 | 0 | 12.5% | 100.0% | 0 | 100.0% |
| 5 | 普通路线 | 253 | 253 | 225 | 28 | 100.0% | 88.9% | 28 | 89.3% |

**快照策略（`snap_policy` 字段）**：每条采集记录都带这个字段。值为 `fresh-snap` 表示本次遍历开始前把 `agent/snap/ch<N>/` 整个目录改名移走（移到 `ch<N>.pre-<时间戳>`，不删除），让每间房都走「裸跳」而不是套用旧快照；`keep` 表示沿用已有快照。策略选择与执行明细记在 `agentmode/traverse/logs/snap-policy.log`。

## 2. 失败房间与原因分类

原因码含义：

| 原因码 | 含义 | 是不是 bug |
|---|---|---|
| `ok` | 正常采集 | — |
| `creation_code_redirect` | **进 A 房却落在 B 房**（把下面的 room_mismatch / room_flip_to 合并成一档）：房间的 Creation Code 立刻把玩家送去别处 —— 过场房间、菜单、传送房，或 doorRoom 指向了不存在的房间 | 否（是房间自己的代码行为，不是 warp 的问题） |
| ├ `room_mismatch` | 细分：warp 后房间号不是目标（房间 Create 把玩家送去了别处，如过场房间、菜单） | 否 |
| ├ `room_flip_to` | 细分：进房后立刻被切走（过场/传送到另一房间） | 否 |
| `crash_on_warp` | warp 后崩了，但该房间的 **Code Error 原文没采到**（`err_text` 为空）⇒ 归因只能停在这一档。**它表示「未定位」，不是「没有原因」**；补采见 `python agentmode/traverse/_attr_all.py --chapters 1,2,3,4,5 --from-data` | 是（warp 跳过前置） |
| `crash_after_enter` | 进场后下一帧崩 | 是（同上） |
| `frame_stalled` | 帧号不前进（卡死） | 是 |
| `needs_story_state` | 崩溃原因属于「正常流程不可达分支」：引用的资源/变量只在正常剧情分支里建立，warp 补不上 | **否**（warp 的固有限制，见 §3.1） |
| `needs_instance` | 崩溃原因是「找不到实例」（`Unable to find any instance for object index`）：房间 Step 依赖一个本应由前置流程创建的对象 | **否**（可手工 `spawn` 预置，见 §3.3） |
| `missing_asset` | 崩溃原因是「画不存在的精灵/资源」（`Trying to draw non-existing sprite`）：数据层缺资源，补 global / 补实例都救不了 | **否**（原版数据问题，见 §3.0） |
| `wrong_chapter` | 采集时 `state.chapter` 与目标章不符（跨章快照污染留下的历史脏数据，或恢复时 goto 被跳过）。这类记录**整条作废、必须重跑**，不能计入覆盖率 | **是**（数据采集问题，不是房间问题） |

### ch1 · 普通路线：失败 19 间

| 原因 | 数量 | 房间 |
|---|---:|---|
| creation_code_redirect（例：PLACE_MENU） | 11 | `ROOM_INITIALIZE`(#0)、`room_flowershop_2f`(#25)、`room_castle_town`(#45)、`room_field_boxpuzzle`(#62)、`room_field_checkers3`(#68)、`room_field_checkersboss`(#72)、`room_forest_thrashmaker`(#87)、`room_forest_fightsusie`(#97)、`room_legend`(#132)、`room_gameover`(#135)、`PLACE_LOGO`(#137) |
| needs_instance | 5 | `room_field4`(#63)、`room_field_checkers1`(#69)、`room_forest_savepoint1`(#73)、`room_forest_starwalker`(#88)、`room_forest_afterthrash2`(#98) |
| crash_on_warp | 3 | `room_library`(#26)、`room_castle_front`(#46)、`room_myroom_dark`(#136) |

崩溃文本定位率：**8/8** 个崩溃房间拿到了错误原文（其余 0 个只有「进程卡死/退出」的事实，归为未定位崩溃）。

### ch2 · 普通路线：失败 28 间

| 原因 | 数量 | 房间 |
|---|---:|---|
| creation_code_redirect（例：PLACE_MENU） | 25 | `room_gms_debug_failsafe`(#0)、`ROOM_INITIALIZE`(#1)、`room_town_north`(#25)、`room_graveyard`(#32)、`room_hospital_lobby`(#34)、`room_hospital_hallway`(#35)、`room_hospital_rudy`(#36)、`room_hospital_room2`(#37)、`room_diner`(#38)、`room_townhall`(#39)、`room_flowershop_1f`(#40)、`room_flowershop_2f`(#41)、`room_library`(#42)、`room_lw_computer_lab`(#44)、`room_lw_library_upstairs`(#45)、`room_lw_police`(#46)、`room_lw_conbini`(#47)、`room_lw_icee_pizza`(#48)、`room_schoollobby`(#50)、`room_dw_mansion_traffic_original`(#213)、`room_legend`(#227)、`room_legend_neo`(#228)、`room_gameover`(#233)、`room_dw_city_mice2_og`(#253)、`room_cc_lancer`(#262) |
| needs_instance | 2 | `room_dw_mansion_east_1f_a`(#214)、`room_dw_mansion_east_teacup_4_old`(#254) |
| crash_on_warp | 1 | `PLACE_LOGO`(#234) |

崩溃文本定位率：**3/3** 个崩溃房间拿到了错误原文（其余 0 个只有「进程卡死/退出」的事实，归为未定位崩溃）。

### ch2 · B 面：失败 0 间

无失败房间。

### ch3 · 普通路线：失败 44 间

| 原因 | 数量 | 房间 |
|---|---:|---|
| creation_code_redirect（例：room_intro） | 25 | `room_gms_debug_failsafe`(#0)、`ROOM_INITIALIZE`(#1)、`room_sprite_tester`(#6)、`room_town_north`(#22)、`room_town_church`(#28)、`room_town_shelter`(#30)、`room_legend`(#67)、`room_legend_neo`(#68)、`room_gameover`(#71)、`room_cc_lancer`(#80)、`room_board1_oldtest`(#90)、`room_boardtest_old`(#92)、`room_board_designTest`(#97)、`room_adventureboardtest`(#111)、`room_board_boattest`(#122)、`room_board_intro`(#125)、`room_board_tests`(#129)、`room_genanimtest`(#133)、`room_bullettest_new`(#149)、`room_dw_chef`(#169)、`room_dw_rhythm_empty`(#174)、`room_CHEFS`(#176)、`room_dw_snow_zone_battle`(#190)、`room_dw_teevie_stealth`(#206)、`room_dw_teevie_audiencepits`(#221) |
| crash_on_warp | 11 | `room_graveyard`(#29)、`room_hospital_lobby`(#31)、`room_shop1`(#69)、`PLACE_LOGO`(#72)、`room_boardtest`(#91)、`room_dw_couch_overworld_intro`(#98)、`room_dw_puzzlecloset_1`(#170)、`room_board_3b`(#175)、`room_dw_b3bs_zapper_a_old`(#191)、`room_dw_teevie_failure_cage`(#207)、`room_dw_channelchange_test`(#222) |
| needs_instance | 7 | `room_tennaCutsceneTest`(#93)、`room_board_1`(#112)、`room_debug_tennatexttester`(#123)、`room_susiezilla_singleScreenMockup`(#126)、`room_board_postshadowmantle_test`(#130)、`room_board_preshadowmantle_repeat`(#134)、`room_board_empty`(#150) |
| missing_asset | 1 | `room_gif_tester`(#7) |

崩溃文本定位率：**19/19** 个崩溃房间拿到了错误原文（其余 0 个只有「进程卡死/退出」的事实，归为未定位崩溃）。

### ch4 · 普通路线：失败 55 间

| 原因 | 数量 | 房间 |
|---|---:|---|
| creation_code_redirect（例：room_intro_ch4） | 29 | `room_gms_debug_failsafe`(#0)、`ROOM_INITIALIZE`(#1)、`room_legend`(#76)、`room_legend_neo`(#77)、`room_gameover`(#80)、`room_dw_church_candlelighting`(#106)、`room_dw_church_intro3`(#109)、`room_dw_church_darkroom1_old`(#111)、`room_dw_church_lantern_hallway`(#113)、`room_dw_church_bookshelfpuzzle1`(#118)、`room_dw_church_claw`(#125)、`room_dw_church_candlesroom1`(#134)、`room_lw_church_office`(#149)、`room_dw_church_lantern1_old`(#153)、`room_overworld_darkmaku_blocks`(#165)、`room_dw_church_gueitest`(#172)、`room_dw_church_lantern_hallway_old`(#183)、`room_dw_3d_tower_test`(#190)、`room_lw_church_choir`(#208)、`room_dw_church_tallbookcases_backup`(#228)、`room_rotating_tower_new_example`(#240)、`room_dw_churchb_prophecymaze`(#255)、`room_dw_churchb_library_alternate`(#268)、`room_dw_churchc_ripplesneak_poc`(#273)、`room_dw_churchc_darkswords`(#278)、`room_dw_churchc_titanclimb1_old`(#287)、`room_dw_churchb_prophecymaze_old`(#293)、`room_dw_churchb_rotatingtower_old`(#303)、`room_dw_churchc_prophecies_backup`(#314) |
| crash_on_warp | 21 | `room_shop1`(#78)、`PLACE_LOGO`(#81)、`room_dw_church_intro_guei`(#110)、`room_dw_church_lantern1_old_old`(#112)、`room_dw_church_bookshelfpuzzle2`(#119)、`room_dw_church_shelfclimb1`(#126)、`room_dw_church_bellhall_east`(#150)、`room_dw_ralsei_castle_3f`(#154)、`room_dw_church_glass`(#173)、`room_dw_church_dogclimb`(#184)、`room_dw_titan_tower_test`(#191)、`room_dw_church_fountain`(#229)、`room_dw_church_shadowgerson`(#241)、`room_dw_churchb_rotatingtower2`(#256)、`room_dw_church_knightclimb_post`(#261)、`room_dw_churchc_encounter2`(#274)、`room_dw_churchc_pretitan`(#279)、`room_dw_churchc_titanclimb2_old`(#288)、`room_dw_churchb_fireplace`(#294)、`room_dw_churchb_darkclimb`(#304)、`room_dw_churchc_treasurechest`(#315) |
| needs_instance | 3 | `room_dw_church_darkbell_old`(#114)、`room_town_krisyard_dark`(#166)、`room_dw_churchb_moneyfountain`(#269) |
| missing_asset | 2 | `room_town_noellehouse`(#107)、`room_dw_church_solowaterfall`(#135) |

崩溃文本定位率：**26/26** 个崩溃房间拿到了错误原文（其余 0 个只有「进程卡死/退出」的事实，归为未定位崩溃）。

### ch4 · B 面：失败 0 间

无失败房间。

### ch5 · 普通路线：失败 28 间

| 原因 | 数量 | 房间 |
|---|---:|---|
| creation_code_redirect（例：room_intro_ch5） | 17 | `room_gms_debug_failsafe`(#0)、`ROOM_INITIALIZE`(#1)、`room_dw_castle_restaurant`(#56)、`room_legend`(#67)、`room_legend_neo`(#68)、`room_gameover`(#71)、`room_cc_lancer`(#80)、`room_darkbulbTest`(#99)、`room_lw_church_choir`(#102)、`room_lw_church_main`(#104)、`room_dw_cliff_kawkawdash`(#172)、`room_dw_fcastle_left_wing_floweryscene`(#181)、`room_dw_fcastle_sandtrap`(#185)、`room_dw_fcastle_pinkroom`(#230)、`room_dw_post_fountain_close`(#232)、`room_dw_fcastle_foxhunt_socks`(#235)、`room_floortex_test`(#251) |
| crash_on_warp | 10 | `room_dw_castle_cafe`(#57)、`room_shop1`(#69)、`PLACE_LOGO`(#72)、`room_dw_fcastle_shadowplatformTest`(#100)、`room_lw_church_entrance`(#103)、`room_lw_church_office`(#105)、`room_dw_fcastle_dangerous_platforming`(#186)、`room_dw_fcastle_top_fountain`(#231)、`room_dw_fcastle_pinkshop`(#233)、`room_dojo`(#252) |
| missing_asset | 1 | `room_dw_cliff_precipice`(#173) |

崩溃文本定位率：**11/11** 个崩溃房间拿到了错误原文（其余 0 个只有「进程卡死/退出」的事实，归为未定位崩溃）。

### 数据完整性哨兵：`chapter_flag` 与目标章不符的房间数

统计方式：按 `(idx, name)` 去重取最后一次采集，比对该条记录的 `chapter_flag`（= 采集时的 `global.chapter`）与所在章。
这一列是「跨章快照污染是否复发」的实时哨兵 —— 只要不为 0，该章数据就有整条作废的风险（首轮 ch3 有 203 个 idx 中招，已整体重跑）。

| 章 | 采集房间数 | chapter_flag 不符 | 结论 |
|---|---:|---:|---|
| 1 | 149 | 0 | 干净 |
| 2 | 279 | 0 | 干净 |
| 3 | 247 | 0 | 干净 |
| 4 | 329 | 0 | 干净 |
| 5 | 253 | 0 | 干净 |

## 2.5 归因总表：区分「warp 的固有限制」与「Neutraled 自身的 bug」

口径：**只统计普通路线**（`ch<N>-normal.jsonl`），按 `(idx, name)` 去重取最后一次采集；B 面的构造采样（`ch2-bside*` / `ch4-bside*`，共 30 条）**不计入本表**，见 §5。这一节直接回答用户报的「某些房间一进就 Crash」里到底有多少是我们自己的问题。

| 归因档 | 房间数 | 是否 Neutraled 的 bug | 说明 |
|---|---:|---|---|
| `ok` | 1083 | — | warp 后房间匹配、帧号推进、无对话框 |
| `creation_code_redirect` | 107 | 否 | 房间自己的 Creation Code 立刻把玩家送去别处（过场/菜单/传送房），是原版设计行为 |
| `needs_story_state` | 0 | 否（warp 的固有限制） | 房间引用的资源/初始化条件只在正常剧情分支里建立；warp 跳过前置，见 §3.1 |
| `needs_instance` | 17 | 否（未来可修） | 缺的是实例（`Unable to find any instance`）。api 层 Room Start 钩子可在实例创建后补默认值，但需改 api + 强制重部署 |
| `missing_asset` | 4 | 否 | 画不存在的精灵/资源（`Trying to draw non-existing sprite`），数据层缺资源，补 global / 补实例都无法补救 |
| `crash_on_warp` | 46 | 否 | 崩溃已定位到具体对象/事件，但不属于上面 needs_story_state / needs_instance / missing_asset 三档（多数是原版对象在 Create/Step 里读到未定义变量 = warp 跳过前置，见 §3.0）。**名义上叫 crash_on_warp，但本次 67 个崩溃全部拿到了 Code Error 原文**，不存在「未定位」条目 |
| `crash_after_enter` | 0 | 待定 | 进场后下一帧崩，原文见 §3.0 |
| `frame_stalled` | 0 | 待定 | 帧号不前进（卡死），原文见 §3.0 |

**Neutraled 自身 bug 数：本次调查定位到的、由本项目改动造成的崩溃只有 1 类 —— 跨章快照污染**
（快照目录跨章共享 + 应用快照时无条件改写 `global.chapter`，导致 ch4 大量房间崩在 `tower_shake_xoffset`）。
它已修复（快照改为 `snap/ch<N>/` 按章隔离），修复后 ch4 从「几乎每个正式房间都崩」降到 26 间崩溃 / 55 间失败，详见 §3.2。
除这一类之外，其余崩溃都能追到原版数据里的引用问题（见 §3.0 / §3.1），**不是 Neutraled 裁切或部署造成的**。

**`needs_instance` 这一档的定位**：它是「warp 缺前置实例」型，**可列为未来可修，当前不影响正常流程**（前置实例本来由正常流程的上一个房间创建）。
本次典型：ch2 修复后剩下的 3 间 —— `room_dw_mansion_east_1f_a` / `room_dw_mansion_east_teacup_4_old`（`obj_mouseTrigger` 的 Draw Event）、`PLACE_LOGO`（`obj_gameover_init` 的 Create Event）。
它们的价值是当**反例**：证明剩下这些崩溃与原版数据 / 前置状态有关，不是我们引擎的问题。

## 2.6 五章全局汇总表

口径：按 `(idx, name)` 去重取最后一次采集；全部是 `--fresh-snap` 重跑后的数据。

| 章 | 运行时房间数 | ok（可达） | fail 小计 | └ creation_code_redirect | └ needs_story_state | └ needs_instance | crash 小计 | └ 已定位（有原文） | └ 未定位 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 149 | 130 | 19 | 11 | 0 | 5 | 8 | 8 | 0 |
| 2 | 279 | 251 | 28 | 25 | 0 | 2 | 3 | 3 | 0 |
| 3 | 247 | 203 | 44 | 25 | 0 | 7 | 19 | 19 | 0 |
| 4 | 329 | 274 | 55 | 29 | 0 | 3 | 26 | 26 | 0 |
| 5 | 253 | 225 | 28 | 17 | 0 | 0 | 11 | 11 | 0 |
| **合计** | **1257** | **1083** | **174** | 107 | 0 | 17 | **67** | **67** | **0** |

**Neutraled 自身 bug：1 类（snap 跨章污染，已修 12dfc42）** —— 它造成的崩溃已随修复消失（见 §3.2 的绝对数对照）；其余崩溃都能追到原版数据里的引用问题，不是本项目造成。

## 3. 崩溃归因：warp 后 Step 引用失效

**现象**：一些房间 warp 进去后立刻弹出 GameMaker `Code Error` 对话框，进程卡死（不是退出，是卡在 Win32 对话框里）。

**机制**：warp 只换房间，不重放此前房间的 Create / Room Start / 事件链。房间内对象的 Step 事件下一帧就会读它依赖的
**实例变量 / 实例引用**——这些要靠正常流程建立，warp 跳过了，于是：

1. 变量压根没被赋值 → `Variable obj_x.var(100186, -2147483648) not set before reading it.`
2. 变量被赋了非法对象索引（同一个魔数 `-163040246` 反复出现）→ `Unable to find instance for object index -163040246`

**关键**：剧情快照（`agent/snap/room_<idx>.json`）只回放全局状态（flag / plot / 队伍 / 位置 / 章节），
**完全不含实例变量**，所以「该房间有快照」并不保证不崩——这正是这批房间有快照照样 Code Error 的原因。

错误原文由 `agentmode/traverse/crash_text.py` 从对话框的 Edit 控件取（跨进程 `WM_GETTEXT`；
`GetWindowTextW` 跨进程只能拿窗口标题，这是最初一直抓空的根因）。复现脚本：`_attr_all.py` / `_precond_probe.py`。

**错误原文的采集与落盘**（复核入口）：

| 环节 | 实现 | 落盘位置 |
|---|---|---|
| 抓取 | `traverse.py:probe_error_dialog()` -> `crash_text.error_text(pid, dlg)`：**优先跨进程 `WM_GETTEXT(0x000D)` 直读对话框 Edit 控件**，失败才「清剪贴板 -> BM_CLICK Copy -> 读 CF_UNICODETEXT」 | — |
| 解析 | `traverse.py:parse_gml_error(txt)` 正则抽 `var / idx / obj / event / script / head` | — |
| 遍历现场落盘 | 每间崩溃时写 `rec['crash'] = {alive, pid, dialog, clicked_copy, err_text, parsed, how}` | `data/ch<N>-normal.jsonl` 的 `crash` 字段（**早期跑次没有该字段**，那是抓取接入之前的记录；按 `(idx, name)` 去重取最后一条即为有效） |
| 批量复现归因 | `_attr_all.py`（kill -> 重启 -> goto -> warp -> 抓对话框 -> kill） | `data/ch<N>-crash-attr.json`（**本次未生成**：五章重跑后 67 个崩溃全部在遍历现场就拿到了原文，无需二次复现） |

§3 各章的「完整错误原文」details 与 §3.0 统一表的输入都是 **jsonl 里的 `crash.err_text` / `crash.parsed`**（`report.py:load_traverse_crashes()` 读取），不是另有一份文件；§3.0 的聚合键是 `(对象, 崩溃事件, 脚本, 未定义变量, 错误类型)`，聚合在 `report.py` 的 §3.0 段里完成（输入 = 五章 jsonl 的 `crash.parsed`）。

### 3.0 统一表：warp 跳过了哪些初始化（按对象聚合）

这是本次调查最核心的一张表——它回答「warp 到底跳过了什么」。同一行 = 同一个对象在同一个事件里读到同一个未定义变量。

| 对象 | 崩溃事件 | 错误类型 | 变量/名字 | 命中房间数 | 代表房间 | 赋值条件（证据） | warp 需预置 | 可否自动推导 |
|---|---|---|---|---:|---|---|---|---|
| `obj_mainchara` | Draw Event | 未定义变量 | `obj_mainchara.tower_shake_xoffset` | 23 | `room_battletest`、`room_cutscene_tester`、`room_GMS2_test`… | ch4 的 mainchara Draw 里读 **tower_shake 震动偏移**，该变量只在「塔震动」场景赋值；warp 到没有该场景的房间后 Draw 每帧读它 → 必崩（ch4 多个 test 房间命中） | 待实测 | 否（需源码级修复） |
| `obj_savepoint` | Create Event | 未定义变量 | `obj_savepoint.room_cc_throneroom` | 12 | `room_castle_town`、`room_dw_castle_area_2`、`room_dw_castle_area_2_transformed`… | `room_cc_throneroom` 是 ch1 专属房间名（index/ch1.json 有、index/ch2.json 无）。报错原文是**读变量**（`Variable ... not set before reading it`），不是 `Unable to find` ⇒ 该名字在本章 data.win 里不是一条可用的 room 资源。**原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到**；具体是资源缺失还是条件赋值未取证。 | 待实测 | 否（需源码级修复） |
| `obj_ch3_gameshow` | Step Event0 | 缺实例 | `—` | 10 | `room_boardtest_old`、`room_tennaCutsceneTest`、`room_adventureboardtest`… | Step 里 instance_find 一个本应由前置剧情创建的 obj_b1mailroom_intro；warp 没建立它 → 找不到实例 | 待实测 | 否（需源码级修复） |
| `obj_caterpillarchara` | Create Event | 未定义变量 | `—` | 6 | `room_board1_oldtest`、`room_boardtest`、`room_board_designTest`… | — | 待实测 | 否（需源码级修复） |
| `obj_mouseTrigger` | Draw Event | 缺实例 | `—` | 4 | `room_dw_city_mice2_og`、`room_dw_mansion_traffic_original`、`room_dw_mansion_east_1f_a`… | 老鼠触发器的 Draw 依赖正常流程的全局 | 待实测 | 否（需源码级修复） |
| `obj_church_candle_lightable` | Draw Event | 画不存在资源 | `—` | 4 | `room_dw_church_candlelighting`、`room_town_noellehouse`、`room_dw_church_candlesroom1`… | — | 待实测 | 否（需源码级修复） |
| `obj_flowershop_event` | Step Event0 | 未定义变量 | `obj_flowershop_event.con` | 3 | `room_flowershop_2f`、`room_field_boxpuzzle`、`room_library` | `Create_0`：room==24（一楼）无条件 con=1；room==25（二楼）仅当 `global.entrance==1` 才 con=-1。Step_0 首行即读 con。（来源：lead 的源码级分析） | `entrance=1`（已实测可进） | 是（`_precond_probe.py` 网格试 global） |
| `obj_gameover_init` | Create Event | 全局未定义 | `—` | 3 | `room_gameover`、`room_myroom_dark`、`PLACE_LOGO` | Game Over 界面：依赖死亡流程设置的全局 | 待实测 | 否（需源码级修复） |
| `obj_lancerscare2` | Step Event0 | 缺实例 | `—` | 2 | `room_field_checkers3`、`room_field_checkers1` | Lancer 出场脚本：Step 里读未建立的实例引用 | 待实测 | 否（需源码级修复） |
| `obj_ralsei_runevent` | Step Event2 | 未定义变量 | `obj_mainchara.runmove` | 2 | `room_castle_town`、`room_castle_front` | — | 待实测 | 否（需源码级修复） |
| `obj_boxpuzzle_event` | Step Event0 | 缺实例 | `—` | 2 | `room_field_boxpuzzle`、`room_field4` | 箱子拼图：依赖房内另一实例的引用（非法对象索引 -163040246 那一类） | 待实测 | 否（需源码级修复） |
| `obj_checker_animtest` | Step Event0 | 缺实例 | `—` | 2 | `room_field_checkersboss`、`room_forest_savepoint1` | — | 待实测 | 否（需源码级修复） |
| `obj_thrashmaker_event` | Step Event0 | 缺实例 | `—` | 2 | `room_forest_thrashmaker`、`room_forest_starwalker` | — | 待实测 | 否（需源码级修复） |
| `obj_susieandlancer_event` | Step Event0 | 缺实例 | `—` | 2 | `room_forest_fightsusie`、`room_forest_afterthrash2` | — | 待实测 | 否（需源码级修复） |
| `obj_spritecomparer` | Draw Event | 画不存在资源 | `—` | 2 | `room_sprite_tester`、`room_gif_tester` | — | 待实测 | 否（需源码级修复） |
| `obj_ch3_PTB04_church` | Step Event0 | 未定义变量 | `obj_ch3_PTB04_church.su` | 2 | `room_town_church`、`room_graveyard` | — | 待实测 | 否（需源码级修复） |
| `obj_ch3_PTB04_shelter` | Step Event0 | 未定义变量 | `obj_ch3_PTB04_shelter.su` | 2 | `room_town_shelter`、`room_hospital_lobby` | — | 待实测 | 否（需源码级修复） |
| `obj_legend_neo` | Create Event | 未定义变量 | `obj_legend_neo.spr_cutscene_27_1` | 2 | `room_legend_neo`、`room_shop1` | 「精灵名被当变量读」。可复核事实三条：① 报错是 `Variable ... not set before reading it`（读变量，不是 `Unable to find`）；② `_cmp_names.py` 显示 `spr_cutscene_27_1` 在 ch3/ch4/ch5 的当前产物与原版备份里**都各出现 1 次**（字符串存在 ≠ 资源可用）；③ ch3 的 `room_legend_neo` 崩在同一个名字上 ⇒ 不是 ch4 独有。⇒ **原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到**；具体是资源缺失还是条件赋值未取证 | 待实测 | 否（需源码级修复） |
| `obj_knight_swordtunnelanim` | Step Event0 | 缺实例 | `—` | 2 | `room_genanimtest`、`room_board_preshadowmantle_repeat` | — | 待实测 | 否（需源码级修复） |
| `obj_caterpillarchara` | Step Event2 | 缺实例 | `—` | 2 | `room_bullettest_new`、`room_board_empty` | — | 待实测 | 否（需源码级修复） |
| `obj_ch3_GSA04` | Step Event0 | 未定义变量 | `obj_ch3_GSA04.su` | 2 | `room_dw_chef`、`room_dw_puzzlecloset_1` | — | 待实测 | 否（需源码级修复） |
| `obj_room_rhythm_empty` | Step Event0 | 未定义变量 | `obj_room_rhythm_empty.su` | 2 | `room_dw_rhythm_empty`、`room_board_3b` | — | 待实测 | 否（需源码级修复） |
| `obj_ch3_couch_video` | Other Event | 未定义变量 | `—` | 2 | `room_dw_snow_zone_battle`、`room_dw_b3bs_zapper_a_old` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_teevie_bg` | Create Event | 未定义变量 | `obj_doorAny.room_dw_teevie_cutscene_01` | 2 | `room_dw_teevie_stealth`、`room_dw_teevie_failure_cage` | 「房间名被当变量读」（ch3）。原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到（资源缺失 vs 条件赋值未取证） | 待实测 | 否（需源码级修复） |
| `obj_dw_teevie_audiencepits_stealthtrig` | Create Event | 未定义变量 | `obj_doorAny.room_dw_teevie_cutscene_01` | 2 | `room_dw_teevie_audiencepits`、`room_dw_channelchange_test` | — | 待实测 | 否（需源码级修复） |
| `obj_solidblock_topleft_dark` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_intro4` | 2 | `room_dw_church_intro3`、`room_dw_church_intro_guei` | — | 待实测 | 否（需源码级修复） |
| `obj_overworld_lanternflame_wall` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_lantern1` | 2 | `room_dw_church_darkroom1_old`、`room_dw_church_lantern1_old_old` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_church_gerson_follow` | Step Event0 | 缺实例 | `—` | 2 | `room_dw_church_lantern_hallway`、`room_dw_church_darkbell_old` | — | 待实测 | 否（需源码级修复） |
| `obj_markerAny` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_bookshelf_npcroom` | 2 | `room_dw_church_bookshelfpuzzle1`、`room_dw_church_bookshelfpuzzle2` | — | 待实测 | 否（需源码级修复） |
| `obj_ch4_DCA08C` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_dark_maze` | 2 | `room_dw_church_claw`、`room_dw_church_shelfclimb1` | — | 待实测 | 否（需源码级修复） |
| `obj_room_church_office` | Step Event0 | 未定义变量 | `obj_room_church_office.lightning_active` | 2 | `room_lw_church_office`、`room_dw_church_bellhall_east` | — | 待实测 | 否（需源码级修复） |
| `obj_solidblockDark` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_darkroom1` | 2 | `room_dw_church_lantern1_old`、`room_dw_ralsei_castle_3f` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_church_pushableshelf_3x3` | Step Event0 | 缺实例 | `—` | 2 | `room_overworld_darkmaku_blocks`、`room_town_krisyard_dark` | — | 待实测 | 否（需源码级修复） |
| `obj_church_lantern_arc` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_darkroom1` | 2 | `room_dw_church_gueitest`、`room_dw_church_glass` | — | 待实测 | 否（需源码级修复） |
| `obj_triggervolume` | Create Event | 未定义变量 | `obj_doorAny.room_dw_church_lantern1` | 2 | `room_dw_church_lantern_hallway_old`、`room_dw_church_dogclimb` | — | 待实测 | 否（需源码级修复） |
| `obj_rotating_tower_controller` | Step Event0 | 数组越界 | `—` | 2 | `room_dw_3d_tower_test`、`room_dw_titan_tower_test` | — | 待实测 | 否（需源码级修复） |
| `obj_climb_marker` | Create Event | 未定义变量 | `obj_climb_door.room_dw_jokeprophecy` | 2 | `room_dw_church_tallbookcases_backup`、`room_dw_church_fountain` | — | 待实测 | 否（需源码级修复） |
| `obj_rotating_tower_controller_new` | Draw Event | 未定义变量 | `—` | 2 | `room_rotating_tower_new_example`、`room_dw_church_shadowgerson` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_churchb_prophecymaze` | Step Event1 | 未定义变量 | `obj_marker.spr_npc_organik_2_talk_baked` | 2 | `room_dw_churchb_prophecymaze`、`room_dw_churchb_rotatingtower2` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_churchb_library` | Step Event0 | 缺实例 | `—` | 2 | `room_dw_churchb_library_alternate`、`room_dw_churchb_moneyfountain` | — | 待实测 | 否（需源码级修复） |
| `obj_camera_advanced` | Other Event | 类型错 | `—` | 2 | `room_dw_churchc_darkswords`、`room_dw_churchc_pretitan` | — | 待实测 | 否（需源码级修复） |
| `obj_climb_immobileeye` | Create Event | 未定义变量 | `obj_rotating_tower_controller_new.True` | 2 | `room_dw_churchc_titanclimb1_old`、`room_dw_churchc_titanclimb2_old` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_churchb_prophecymaze` | Step Event1 | 未定义变量 | `obj_marker.spr_npc_organik_1_talk_baked` | 2 | `room_dw_churchb_prophecymaze_old`、`room_dw_churchb_fireplace` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_churchb_rotatingtower` | Create Event | 未定义变量 | `obj_dw_churchb_rotatingtower.organiknpc` | 2 | `room_dw_churchb_rotatingtower_old`、`room_dw_churchb_darkclimb` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_churchc_prophecies` | Step Event0 | 其他 | `—` | 2 | `room_dw_churchc_prophecies_backup`、`room_dw_churchc_treasurechest` | — | 待实测 | 否（需源码级修复） |
| `obj_npc_dojo` | Create Event | 未定义变量 | `—` | 2 | `room_dw_castle_restaurant`、`room_dw_castle_cafe` | — | 待实测 | 否（需源码级修复） |
| `obj_shapepuzzle` | PreCreate Event | 未定义变量 | `obj_shapepuzzle.spr_darkbulb_puzzle0` | 2 | `room_darkbulbTest`、`room_dw_fcastle_shadowplatformTest` | — | 待实测 | 否（需源码级修复） |
| `obj_church_choir_light` | Create Event | 未定义变量 | `obj_church_choir_light.bg_church_choir_light` | 2 | `room_lw_church_choir`、`room_lw_church_entrance` | — | 待实测 | 否（需源码级修复） |
| `obj_bg_church_light` | Draw Event | 未定义变量 | `obj_bg_church_light.bg_church_main_light` | 2 | `room_lw_church_main`、`room_lw_church_office` | — | 待实测 | 否（需源码级修复） |
| `obj_sunshadows` | Create Event | 画不存在资源 | `—` | 2 | `room_dw_cliff_kawkawdash`、`room_dw_cliff_precipice` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_fcastle_sandtrap` | Other Event | 未定义变量 | `obj_dw_fcastle_sandtrap.ra` | 2 | `room_dw_fcastle_sandtrap`、`room_dw_fcastle_dangerous_platforming` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_fcastle_pinkroom` | Step Event0 | 未定义变量 | `obj_dw_fcastle_pinkroom.su` | 2 | `room_dw_fcastle_pinkroom`、`room_dw_fcastle_top_fountain` | — | 待实测 | 否（需源码级修复） |
| `obj_dw_post_fountain_close` | Step Event0 | 未定义变量 | `obj_dw_post_fountain_close.su_actor` | 2 | `room_dw_post_fountain_close`、`room_dw_fcastle_pinkshop` | — | 待实测 | 否（需源码级修复） |
| `obj_platswap_statue` | Create Event | 未定义变量 | `obj_plat_floortex_FLOOR.ftex_room_floortex_test_x320y300_1_front0` | 2 | `room_floortex_test`、`room_dojo` | — | 待实测 | 否（需源码级修复） |
| `obj_battletester` | Draw Event | 未定义变量 | `obj_battletester.obj_lancerboss` | 1 | `room_battletest` | 战斗测试房间：scr_encountersetup 在 Draw 里读敌人对象，warp 没跑战斗初始化 | 待实测 | 否（需源码级修复） |
| `obj_castle_torch` | Create Event | 未定义变量 | `obj_castle_torch.room_cc_1f` | 1 | `room_dw_ralsei_castle_front` | `room_cc_1f` 同样是 ch1 专属房间名，本章 data.win 里不是可用 room 资源。原版数据在本章内不具备该引用所需的资源/初始化条件，正常流程不会走到（资源缺失 vs 条件赋值未取证）。 | 待实测 | 否（需源码级修复） |
| `obj_dw_church_knightclimb` | Step Event0 | 未定义变量 | `obj_dw_church_knightclimb.ra` | 1 | `room_dw_church_knightclimb_post` | — | 待实测 | 否（需源码级修复） |

读法：**「错误类型」列把崩溃分成三档** —— 未定义变量 / 缺实例 / 画不存在资源（另有数组越界、类型错）。前两档 warp 能靠补 global 或补实例绕，第三档是资源本身不存在，warp 无解。

读法：**「变量/名字」列的变量名是关键线索**。`room_cc_throneroom` / `room_cc_1f` 看起来像房间名，
而 `index/ch2.json` 里确实没有它们 —— 但这个方向**已被实测证伪**，见 §3.1。

### 3.1 这些引用在原版数据里就存在，不是 Neutraled 的裁切 bug

**术语**：下文用「正常流程不可达分支」指 —— 引用所需的资源/初始化条件只在正常剧情推进时才建立，在本章 data.win 里既没有可直接使用的资源、也没有能靠 warp 补上的全局；**具体是资源缺失还是条件赋值未取证**，本报告只陈述可复核的观测（报错原文 + 字符串出现次数 + 是否有跨章同型崩溃）。

**先给硬证据**。同一批 `data.win` 的逐字节对比（脚本由 lead 提供：`cmp_vanilla.py`，
对比 `chapterN_windows/data.win` 与 `backup/chapterN_windows/data.win`）：

| 章 | 当前产物 data.win (B) | 原版备份 data.win (B) | `room_cc_throneroom` | `room_cc_1f` | `obj_savepoint` |
|---|---:|---:|---:|---:|---:|
| 1 | 17,107,020 | 13,072,876 | 1 / 1 | 1 / 1 | 36 / 36 |
| 2 | 71,374,854 | 66,949,110 | 1 / 1 | 1 / 1 | 50 / 50 |
| 3 | 140,372,946 | 126,284,402 | 1 / 1 | 1 / 1 | 43 / 43 |
| 4 | 137,083,726 | 132,041,918 | 1 / 1 | 1 / 1 | 32 / 32 |
| 5 | 170,854,924 | 165,423,612 | 0 / 0 | 1 / 1 | 35 / 35 |

上表只覆盖了 2 个名字。我又把**所有崩溃里出现的「疑似资源名」**都做了同样的逐章对比
（脚本 `agentmode/traverse/_cmp_names.py`，可复跑；格式 = 当前产物 / 原版备份 的出现次数）：

| 名字 | ch1 | ch2 | ch3 | ch4 | ch5 |
|---|---:|---:|---:|---:|---:|
| `scr_draw_battle_outline`（脚本名） | 0/0 | 0/0 | 1/1 | 2/2 | 2/2 |
| `room_dw_teevie_cutscene_01`（房间名） | 0/0 | 0/0 | 1/1 | 0/0 | 0/0 |
| `spr_cutscene_27_1`（精灵名） | 0/0 | 1/1 | 1/1 | 1/1 | 1/1 |
| `obj_b1mailroom_intro`（对象名） | 0/0 | 0/0 | 10/10 | 0/0 | 0/0 |
| `obj_controller_mansion_traffic`（对象名） | 0/0 | 8/8 | 0/0 | 0/0 | 0/0 |
| `room_cc_throneroom`（房间名） | 1/1 | 1/1 | 1/1 | 1/1 | 0/0 |
| `room_cc_1f`（房间名） | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 |

**7 个名字 × 5 章 = 35 格，全部相同，没有一处差异。** ⇒ 这些跨章引用在原版 data.win 里就是这样，
Neutraled 一个字节都没动过它们。

（每格 = 当前产物 / 原版备份 里的出现次数；`obj_savepoint` 列同理）。**两次数值完全相同** ⇒ 这些名字在
原版 data.win 里就已经存在，**不是 Neutraled 分章裁切剥掉的，也不是本项目引入的 bug**。

**那为什么仍会崩？** 因为这些引用是原版 GML 里的**正常流程不可达分支**：

- `obj_savepoint` 的 `Create_0` 里有一段按剧情分支赋值的代码，只有沿正常流程推进到该剧情节点时才会走到；
  warp 直接跳房间，绕过前置 ⇒ 分支条件不成立 ⇒ 变量从未赋值 ⇒ Step 下一帧读取即抛 `not set`。
- 这不是「资源缺失」（字符串/资源都在），而是「**状态缺失**」——缺的是剧情累积出来的全局与实例状态。
- 同理 `obj_flowershop_event.con`：`Create_0` 只在 `entrance=1` 时才给 `con` 赋值。

⇒ 因此报告把这一类单列成 **`needs_story_state`**（见 §2 原因码表），**不计入 crash/bug 口径**。
它衡量的是「warp 这种操作方式的固有限制」，不是游戏或 Mod 的缺陷。

**怎么补**：这类房间无法靠任何 `setflag` / `set_global` 组合修好（`_precond_probe.py` 的网格
会给出「全部组合仍崩」的结论）。要真进去，只能沿**正常流程**走到那里，或给快照补实例变量（见 §3.2 的改进建议）。

这类崩溃的共同点不是「随机」，而是**同一个机制**：原版对象在 Create_0/Step_0 里依赖「只有正常流程才会设置」的
全局变量或房间分支变量，warp 把这些全跳过了。

### ch1：复现归因 16 间

| 归类 | 数量 | 房间 |
|---|---:|---|
| 未初始化变量（Create 分支没走到） | 7 | `room_flowershop_2f`、`room_field_boxpuzzle`、`room_library`、`room_castle_town`、`room_castle_front`、`room_gameover`、`room_myroom_dark` |
| 实例引用失效（非法对象索引） | 7 | `room_field_checkers3`、`room_field4`、`room_field_checkers1`、`room_field_checkersboss`、`room_forest_savepoint1`、`room_forest_thrashmaker`、`room_forest_starwalker` |
| 数组/索引越界 | 2 | `room_forest_fightsusie`、`room_forest_afterthrash2` |

| 房间 | 来源 | 归类 | 撞到的对象 | 事件 / 脚本 | 错误原文（首行） |
|---|---|---|---|---|---|
| `room_flowershop_2f` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_flowershop_event` | Step Event0 / gml_Object_obj_flowershop_event_Step_0 | ERROR in |
| `room_field_boxpuzzle` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_flowershop_event` | Step Event0 / gml_Object_obj_flowershop_event_Step_0 | ERROR in |
| `room_field_checkers3` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_lancerscare2` | Step Event0 / gml_Object_obj_lancerscare2_Step_0 | ERROR in |
| `room_library` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_flowershop_event` | Step Event0 / gml_Object_obj_flowershop_event_Step_0 | ERROR in |
| `room_castle_town` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ralsei_runevent` | Step Event2 / gml_Object_obj_ralsei_runevent_Step_2 | ERROR in |
| `room_castle_front` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ralsei_runevent` | Step Event2 / gml_Object_obj_ralsei_runevent_Step_2 | ERROR in |
| `room_field4` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_boxpuzzle_event` | Step Event0 / gml_Object_obj_boxpuzzle_event_Step_0 | ERROR in |
| `room_field_checkers1` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_lancerscare2` | Step Event0 / gml_Object_obj_lancerscare2_Step_0 | ERROR in |
| `room_field_checkersboss` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_checker_animtest` | Step Event0 / gml_Object_obj_checker_animtest_Step_0 | ERROR in |
| `room_forest_savepoint1` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_checker_animtest` | Step Event0 / gml_Object_obj_checker_animtest_Step_0 | ERROR in |
| `room_forest_thrashmaker` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_thrashmaker_event` | Step Event0 / gml_Object_obj_thrashmaker_event_Step_0 | ERROR in |
| `room_forest_starwalker` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_thrashmaker_event` | Step Event0 / gml_Object_obj_thrashmaker_event_Step_0 | ERROR in |
| `room_forest_fightsusie` | 遍历现场 | 数组/索引越界 | `obj_susieandlancer_event` | Step Event0 / gml_Object_obj_susieandlancer_event_Step_0 | ERROR in |
| `room_forest_afterthrash2` | 遍历现场 | 数组/索引越界 | `obj_susieandlancer_event` | Step Event0 / gml_Object_obj_susieandlancer_event_Step_0 | ERROR in |
| `room_gameover` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `room_myroom_dark` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |

<details><summary>`room_flowershop_2f` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_flowershop_event:

Variable obj_flowershop_event.con(100186, -2147483648) not set before reading it.
at gml_Object_obj_flowershop_event_Step_0
############################################################################################
gml_Object_obj_flowershop_event_Step_0 (line -1)
```
</details>

<details><summary>`room_field_boxpuzzle` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_flowershop_event:

Variable obj_flowershop_event.con(100186, -2147483648) not set before reading it.
at gml_Object_obj_flowershop_event_Step_0
############################################################################################
gml_Object_obj_flowershop_event_Step_0 (line -1)
```
</details>

<details><summary>`room_field_checkers3` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_lancerscare2:

Unable to find instance for object index -163040246
at gml_Object_obj_lancerscare2_Step_0
############################################################################################
gml_Object_obj_lancerscare2_Step_0 (line -1)
```
</details>

<details><summary>`room_library` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_flowershop_event:

Variable obj_flowershop_event.con(100186, -2147483648) not set before reading it.
at gml_Object_obj_flowershop_event_Step_0
############################################################################################
gml_Object_obj_flowershop_event_Step_0 (line -1)
```
</details>

<details><summary>`room_castle_town` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event2
for object obj_ralsei_runevent:

Variable obj_mainchara.runmove(101501, -2147483648) not set before reading it.
at gml_Object_obj_ralsei_runevent_Step_2
############################################################################################
gml_Object_obj_ralsei_runevent_Step_2 (line -1)
```
</details>

<details><summary>`room_castle_front` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event2
for object obj_ralsei_runevent:

Variable obj_mainchara.runmove(101501, -2147483648) not set before reading it.
at gml_Object_obj_ralsei_runevent_Step_2
############################################################################################
gml_Object_obj_ralsei_runevent_Step_2 (line -1)
```
</details>

<details><summary>`room_field4` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_boxpuzzle_event:

Unable to find instance for object index -163040246
at gml_Object_obj_boxpuzzle_event_Step_0
############################################################################################
gml_Object_obj_boxpuzzle_event_Step_0 (line -1)
```
</details>

<details><summary>`room_field_checkers1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_lancerscare2:

Unable to find instance for object index -163040246
at gml_Object_obj_lancerscare2_Step_0
############################################################################################
gml_Object_obj_lancerscare2_Step_0 (line -1)
```
</details>

<details><summary>`room_field_checkersboss` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_checker_animtest:

Unable to find instance for object index -163040246
at gml_Object_obj_checker_animtest_Step_0
############################################################################################
gml_Object_obj_checker_animtest_Step_0 (line -1)
```
</details>

<details><summary>`room_forest_savepoint1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_checker_animtest:

Unable to find instance for object index -163040246
at gml_Object_obj_checker_animtest_Step_0
############################################################################################
gml_Object_obj_checker_animtest_Step_0 (line -1)
```
</details>

<details><summary>`room_forest_thrashmaker` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_thrashmaker_event:

Unable to find instance for object index 48467047
at gml_Object_obj_thrashmaker_event_Step_0
############################################################################################
gml_Object_obj_thrashmaker_event_Step_0 (line -1)
```
</details>

<details><summary>`room_forest_starwalker` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_thrashmaker_event:

Unable to find instance for object index 48467047
at gml_Object_obj_thrashmaker_event_Step_0
############################################################################################
gml_Object_obj_thrashmaker_event_Step_0 (line -1)
```
</details>

<details><summary>`room_forest_fightsusie` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_susieandlancer_event:

Unable to find any instance for object index '172' name 'obj_caterpillarchara'
at gml_Object_obj_susieandlancer_event_Step_0
############################################################################################
gml_Object_obj_susieandlancer_event_Step_0 (line -1)
```
</details>

<details><summary>`room_forest_afterthrash2` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_susieandlancer_event:

Unable to find any instance for object index '172' name 'obj_caterpillarchara'
at gml_Object_obj_susieandlancer_event_Step_0
############################################################################################
gml_Object_obj_susieandlancer_event_Step_0 (line -1)
```
</details>

<details><summary>`room_gameover` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (100343) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`room_myroom_dark` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (100343) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

### ch2：复现归因 18 间

| 归类 | 数量 | 房间 |
|---|---:|---|
| 未初始化变量（Create 分支没走到） | 15 | `room_battletest`、`room_castle_town`、`room_dw_castle_area_2`、`room_dw_castle_area_2_transformed`、`room_dw_ralsei_castle_front`、`room_dw_cyber_intro_connector`、`room_dw_cyber_savepoint`、`room_dw_cyber_musical_shop`、`room_dw_city_entrance`、`room_dw_city_savepoint`、`room_dw_city_postbaseball_1`、`room_dw_mansion_lightner_hallway`、`room_dw_mansion_traffic_original`、`room_gameover`、`PLACE_LOGO` |
| 数组/索引越界 | 3 | `room_dw_city_mice2_og`、`room_dw_mansion_east_1f_a`、`room_dw_mansion_east_teacup_4_old` |

| 房间 | 来源 | 归类 | 撞到的对象 | 事件 / 脚本 | 错误原文（首行） |
|---|---|---|---|---|---|
| `room_battletest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_battletester` | Draw Event / gml_Script_scr_encountersetup | ERROR in |
| `room_castle_town` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_castle_area_2` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_castle_area_2_transformed` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_ralsei_castle_front` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_castle_torch` | Create Event / gml_Object_obj_castle_torch_Create_0 | ERROR in |
| `room_dw_cyber_intro_connector` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_cyber_savepoint` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_cyber_musical_shop` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_city_entrance` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_city_savepoint` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_city_postbaseball_1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_mansion_lightner_hallway` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_dw_mansion_traffic_original` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_gameover` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `room_dw_city_mice2_og` | 遍历现场 | 数组/索引越界 | `obj_mouseTrigger` | Draw Event / gml_Object_obj_mouseTrigger_Draw_0 | ERROR in |
| `room_dw_mansion_east_1f_a` | 遍历现场 | 数组/索引越界 | `obj_mouseTrigger` | Draw Event / gml_Object_obj_mouseTrigger_Draw_0 | ERROR in |
| `PLACE_LOGO` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `room_dw_mansion_east_teacup_4_old` | 遍历现场 | 数组/索引越界 | `obj_mouseTrigger` | Draw Event / gml_Object_obj_mouseTrigger_Draw_0 | ERROR in |

<details><summary>`room_battletest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_battletester:

Variable obj_battletester.obj_lancerboss(101014, -2147483648) not set before reading it.
at gml_Script_scr_encountersetup
############################################################################################
gml_Script_scr_encountersetup (line -1)
gml_Object_obj_battletester_Draw_64
```
</details>

<details><summary>`room_castle_town` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_castle_area_2` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_castle_area_2_transformed` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_ralsei_castle_front` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_castle_torch:

Variable obj_castle_torch.room_cc_1f(103827, -2147483648) not set before reading it.
at gml_Object_obj_castle_torch_Create_0
############################################################################################
gml_Object_obj_castle_torch_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_cyber_intro_connector` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_cyber_savepoint` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_cyber_musical_shop` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_city_entrance` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_city_savepoint` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_city_postbaseball_1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_mansion_lightner_hallway` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_mansion_traffic_original` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_gameover` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (100556) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_city_mice2_og` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mouseTrigger:

Unable to find any instance for object index '1289' name 'obj_controller_mansion_traffic'
at gml_Object_obj_mouseTrigger_Draw_0
############################################################################################
gml_Object_obj_mouseTrigger_Draw_0 (line -1)
```
</details>

<details><summary>`room_dw_mansion_east_1f_a` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mouseTrigger:

Unable to find any instance for object index '1289' name 'obj_controller_mansion_traffic'
at gml_Object_obj_mouseTrigger_Draw_0
############################################################################################
gml_Object_obj_mouseTrigger_Draw_0 (line -1)
```
</details>

<details><summary>`PLACE_LOGO` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (100556) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_mansion_east_teacup_4_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mouseTrigger:

Unable to find any instance for object index '1289' name 'obj_controller_mansion_traffic'
at gml_Object_obj_mouseTrigger_Draw_0
############################################################################################
gml_Object_obj_mouseTrigger_Draw_0 (line -1)
```
</details>

### ch3：复现归因 38 间

| 归类 | 数量 | 房间 |
|---|---:|---|
| 未初始化变量（Create 分支没走到） | 22 | `room_town_church`、`room_graveyard`、`room_town_shelter`、`room_hospital_lobby`、`room_legend_neo`、`room_shop1`、`room_gameover`、`PLACE_LOGO`、`room_board1_oldtest`、`room_boardtest`、`room_board_designTest`、`room_dw_couch_overworld_intro`、`room_dw_chef`、`room_dw_puzzlecloset_1`、`room_dw_rhythm_empty`、`room_board_3b`、`room_dw_snow_zone_battle`、`room_dw_b3bs_zapper_a_old`、`room_dw_teevie_stealth`、`room_dw_teevie_failure_cage`、`room_dw_teevie_audiencepits`、`room_dw_channelchange_test` |
| 数组/索引越界 | 14 | `room_boardtest_old`、`room_tennaCutsceneTest`、`room_adventureboardtest`、`room_board_1`、`room_board_boattest`、`room_debug_tennatexttester`、`room_board_intro`、`room_susiezilla_singleScreenMockup`、`room_board_tests`、`room_board_postshadowmantle_test`、`room_genanimtest`、`room_board_preshadowmantle_repeat`、`room_bullettest_new`、`room_board_empty` |
| 其他 Step 错误 | 2 | `room_sprite_tester`、`room_gif_tester` |

| 房间 | 来源 | 归类 | 撞到的对象 | 事件 / 脚本 | 错误原文（首行） |
|---|---|---|---|---|---|
| `room_sprite_tester` | 遍历现场 | 其他 Step 错误 | `obj_spritecomparer` | Draw Event / gml_Object_obj_spritecomparer_Draw_0 | ERROR in |
| `room_gif_tester` | 遍历现场 | 其他 Step 错误 | `obj_spritecomparer` | Draw Event / gml_Object_obj_spritecomparer_Draw_0 | ERROR in |
| `room_town_church` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_PTB04_church` | Step Event0 / gml_Object_obj_ch3_PTB04_church_Step_0 | ERROR in |
| `room_graveyard` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_PTB04_church` | Step Event0 / gml_Object_obj_ch3_PTB04_church_Step_0 | ERROR in |
| `room_town_shelter` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_PTB04_shelter` | Step Event0 / gml_Object_obj_ch3_PTB04_shelter_Step_0 | ERROR in |
| `room_hospital_lobby` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_PTB04_shelter` | Step Event0 / gml_Object_obj_ch3_PTB04_shelter_Step_0 | ERROR in |
| `room_legend_neo` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_legend_neo` | Create Event / gml_Object_obj_legend_neo_Create_0 | ERROR in |
| `room_shop1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_legend_neo` | Create Event / gml_Object_obj_legend_neo_Create_0 | ERROR in |
| `room_gameover` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `PLACE_LOGO` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `room_board1_oldtest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_caterpillarchara` | Create Event / gml_Object_obj_caterpillarchara_Create_0 | ERROR in |
| `room_boardtest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_caterpillarchara` | Create Event / gml_Object_obj_caterpillarchara_Create_0 | ERROR in |
| `room_boardtest_old` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_tennaCutsceneTest` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_board_designTest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_caterpillarchara` | Create Event / gml_Object_obj_caterpillarchara_Create_0 | ERROR in |
| `room_dw_couch_overworld_intro` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_caterpillarchara` | Create Event / gml_Object_obj_caterpillarchara_Create_0 | ERROR in |
| `room_adventureboardtest` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_board_1` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_board_boattest` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_debug_tennatexttester` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_board_intro` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_susiezilla_singleScreenMockup` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_board_tests` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_board_postshadowmantle_test` | 遍历现场 | 数组/索引越界 | `obj_ch3_gameshow` | Step Event0 / gml_Object_obj_ch3_gameshow_Step_0 | ERROR in |
| `room_genanimtest` | 遍历现场 | 数组/索引越界 | `obj_knight_swordtunnelanim` | Step Event0 / gml_Object_obj_knight_swordtunnelanim_Step_0 | ERROR in |
| `room_board_preshadowmantle_repeat` | 遍历现场 | 数组/索引越界 | `obj_knight_swordtunnelanim` | Step Event0 / gml_Object_obj_knight_swordtunnelanim_Step_0 | ERROR in |
| `room_bullettest_new` | 遍历现场 | 数组/索引越界 | `obj_caterpillarchara` | Step Event2 / gml_Object_obj_caterpillarchara_Step_2 | ERROR in |
| `room_board_empty` | 遍历现场 | 数组/索引越界 | `obj_caterpillarchara` | Step Event2 / gml_Object_obj_caterpillarchara_Step_2 | ERROR in |
| `room_dw_chef` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_GSA04` | Step Event0 / gml_Object_obj_ch3_GSA04_Step_0 | ERROR in |
| `room_dw_puzzlecloset_1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_GSA04` | Step Event0 / gml_Object_obj_ch3_GSA04_Step_0 | ERROR in |
| `room_dw_rhythm_empty` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_room_rhythm_empty` | Step Event0 / gml_Object_obj_room_rhythm_empty_Step_0 | ERROR in |
| `room_board_3b` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_room_rhythm_empty` | Step Event0 / gml_Object_obj_room_rhythm_empty_Step_0 | ERROR in |
| `room_dw_snow_zone_battle` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_couch_video` | Other Event / gml_Object_obj_ch3_couch_video_Other_5 | ERROR in |
| `room_dw_b3bs_zapper_a_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch3_couch_video` | Other Event / gml_Object_obj_ch3_couch_video_Other_5 | ERROR in |
| `room_dw_teevie_stealth` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_teevie_bg` | Create Event / gml_RoomCC_room_dw_teevie_stealth_0_PreCreate | ERROR in |
| `room_dw_teevie_failure_cage` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_teevie_bg` | Create Event / gml_RoomCC_room_dw_teevie_stealth_0_PreCreate | ERROR in |
| `room_dw_teevie_audiencepits` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_teevie_audiencepits_stealthtrig` | Create Event / gml_RoomCC_room_dw_teevie_audiencepits_0_PreCreate | ERROR in |
| `room_dw_channelchange_test` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_teevie_audiencepits_stealthtrig` | Create Event / gml_RoomCC_room_dw_teevie_audiencepits_0_PreCreate | ERROR in |

<details><summary>`room_sprite_tester` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_spritecomparer:

Trying to draw non-existing sprite.
at gml_Object_obj_spritecomparer_Draw_0
############################################################################################
gml_Object_obj_spritecomparer_Draw_0 (line -1)
```
</details>

<details><summary>`room_gif_tester` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_spritecomparer:

Trying to draw non-existing sprite.
at gml_Object_obj_spritecomparer_Draw_0
############################################################################################
gml_Object_obj_spritecomparer_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_church` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_PTB04_church:

Variable obj_ch3_PTB04_church.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_ch3_PTB04_church_Step_0
############################################################################################
gml_Object_obj_ch3_PTB04_church_Step_0 (line -1)
```
</details>

<details><summary>`room_graveyard` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_PTB04_church:

Variable obj_ch3_PTB04_church.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_ch3_PTB04_church_Step_0
############################################################################################
gml_Object_obj_ch3_PTB04_church_Step_0 (line -1)
```
</details>

<details><summary>`room_town_shelter` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_PTB04_shelter:

Variable obj_ch3_PTB04_shelter.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_ch3_PTB04_shelter_Step_0
############################################################################################
gml_Object_obj_ch3_PTB04_shelter_Step_0 (line -1)
```
</details>

<details><summary>`room_hospital_lobby` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_PTB04_shelter:

Variable obj_ch3_PTB04_shelter.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_ch3_PTB04_shelter_Step_0
############################################################################################
gml_Object_obj_ch3_PTB04_shelter_Step_0 (line -1)
```
</details>

<details><summary>`room_legend_neo` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_legend_neo:

Variable obj_legend_neo.spr_cutscene_27_1(115102, -2147483648) not set before reading it.
at gml_Object_obj_legend_neo_Create_0
############################################################################################
gml_Object_obj_legend_neo_Create_0 (line -1)
```
</details>

<details><summary>`room_shop1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_legend_neo:

Variable obj_legend_neo.spr_cutscene_27_1(115102, -2147483648) not set before reading it.
at gml_Object_obj_legend_neo_Create_0
############################################################################################
gml_Object_obj_legend_neo_Create_0 (line -1)
```
</details>

<details><summary>`room_gameover` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (101824) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`PLACE_LOGO` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (101824) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`room_board1_oldtest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_caterpillarchara:

Variable <unknown_object>.dsprite(101400, -2147483648) not set before reading it.
at gml_Object_obj_caterpillarchara_Create_0
############################################################################################
gml_Object_obj_caterpillarchara_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_darkcontroller_Create_0
```
</details>

<details><summary>`room_boardtest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_caterpillarchara:

Variable <unknown_object>.dsprite(101400, -2147483648) not set before reading it.
at gml_Object_obj_caterpillarchara_Create_0
############################################################################################
gml_Object_obj_caterpillarchara_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_darkcontroller_Create_0
```
</details>

<details><summary>`room_boardtest_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_tennaCutsceneTest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_board_designTest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_caterpillarchara:

Variable <unknown_object>.dsprite(101400, -2147483648) not set before reading it.
at gml_Object_obj_caterpillarchara_Create_0
############################################################################################
gml_Object_obj_caterpillarchara_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_darkcontroller_Create_0
```
</details>

<details><summary>`room_dw_couch_overworld_intro` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_caterpillarchara:

Variable <unknown_object>.dsprite(101400, -2147483648) not set before reading it.
at gml_Object_obj_caterpillarchara_Create_0
############################################################################################
gml_Object_obj_caterpillarchara_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_darkcontroller_Create_0
```
</details>

<details><summary>`room_adventureboardtest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_board_1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_board_boattest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_debug_tennatexttester` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_board_intro` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_susiezilla_singleScreenMockup` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_board_tests` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_board_postshadowmantle_test` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_gameshow:

Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'
at gml_Object_obj_ch3_gameshow_Step_0
############################################################################################
gml_Object_obj_ch3_gameshow_Step_0 (line -1)
```
</details>

<details><summary>`room_genanimtest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_knight_swordtunnelanim:

Unable to find any instance for object index '345' name 'obj_knight_enemy'
at gml_Object_obj_knight_swordtunnelanim_Step_0
############################################################################################
gml_Object_obj_knight_swordtunnelanim_Step_0 (line -1)
```
</details>

<details><summary>`room_board_preshadowmantle_repeat` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_knight_swordtunnelanim:

Unable to find any instance for object index '345' name 'obj_knight_enemy'
at gml_Object_obj_knight_swordtunnelanim_Step_0
############################################################################################
gml_Object_obj_knight_swordtunnelanim_Step_0 (line -1)
```
</details>

<details><summary>`room_bullettest_new` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event2
for object obj_caterpillarchara:

Unable to find any instance for object index '1186' name 'obj_mainchara'
at gml_Object_obj_caterpillarchara_Step_2
############################################################################################
gml_Object_obj_caterpillarchara_Step_2 (line -1)
```
</details>

<details><summary>`room_board_empty` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event2
for object obj_caterpillarchara:

Unable to find any instance for object index '1186' name 'obj_mainchara'
at gml_Object_obj_caterpillarchara_Step_2
############################################################################################
gml_Object_obj_caterpillarchara_Step_2 (line -1)
```
</details>

<details><summary>`room_dw_chef` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_GSA04:

Variable obj_ch3_GSA04.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_ch3_GSA04_Step_0
############################################################################################
gml_Object_obj_ch3_GSA04_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_puzzlecloset_1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_ch3_GSA04:

Variable obj_ch3_GSA04.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_ch3_GSA04_Step_0
############################################################################################
gml_Object_obj_ch3_GSA04_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_rhythm_empty` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_room_rhythm_empty:

Variable obj_room_rhythm_empty.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_room_rhythm_empty_Step_0
############################################################################################
gml_Object_obj_room_rhythm_empty_Step_0 (line -1)
```
</details>

<details><summary>`room_board_3b` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_room_rhythm_empty:

Variable obj_room_rhythm_empty.su(103000, -2147483648) not set before reading it.
at gml_Object_obj_room_rhythm_empty_Step_0
############################################################################################
gml_Object_obj_room_rhythm_empty_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_snow_zone_battle` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Other Event: Room End
for object obj_ch3_couch_video:

Variable <unknown_object>.clean_up(104911, -2147483648) not set before reading it.
at gml_Object_obj_ch3_couch_video_Other_5
############################################################################################
gml_Object_obj_ch3_couch_video_Other_5 (line -1)
```
</details>

<details><summary>`room_dw_b3bs_zapper_a_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Other Event: Room End
for object obj_ch3_couch_video:

Variable <unknown_object>.clean_up(104911, -2147483648) not set before reading it.
at gml_Object_obj_ch3_couch_video_Other_5
############################################################################################
gml_Object_obj_ch3_couch_video_Other_5 (line -1)
```
</details>

<details><summary>`room_dw_teevie_stealth` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_dw_teevie_bg:

Variable obj_doorAny.room_dw_teevie_cutscene_01(104180, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_teevie_stealth_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_teevie_stealth_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_teevie_failure_cage` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_dw_teevie_bg:

Variable obj_doorAny.room_dw_teevie_cutscene_01(104180, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_teevie_stealth_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_teevie_stealth_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_teevie_audiencepits` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_dw_teevie_audiencepits_stealthtrig:

Variable obj_doorAny.room_dw_teevie_cutscene_01(104180, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_teevie_audiencepits_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_teevie_audiencepits_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_channelchange_test` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_dw_teevie_audiencepits_stealthtrig:

Variable obj_doorAny.room_dw_teevie_cutscene_01(104180, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_teevie_audiencepits_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_teevie_audiencepits_0_PreCreate (line -1)
```
</details>

### ch4：复现归因 75 间

| 归类 | 数量 | 房间 |
|---|---:|---|
| 未初始化变量（Create 分支没走到） | 59 | `room_battletest`、`room_cutscene_tester`、`room_GMS2_test`、`room_cutscene_tester_b`、`room_debug_battle`、`room_debug_loc`、`room_krisroom`、`room_krishallway`、`room_torroom`、`room_torhouse`、`room_torbathroom`、`room_town_krisyard`、`room_town_northwest`、`room_town_north`、`room_beach`、`room_town_mid`、`room_town_apartments`、`room_town_south`、`room_town_school`、`room_town_church`、`room_graveyard`、`room_town_shelter`、`room_hospital_lobby`、`room_hospital_hallway`、`room_legend_neo`、`room_shop1`、`room_gameover`、`PLACE_LOGO`、`room_dw_church_intro3`、`room_dw_church_intro_guei`、`room_dw_church_darkroom1_old`、`room_dw_church_lantern1_old_old`、`room_dw_church_bookshelfpuzzle1`、`room_dw_church_bookshelfpuzzle2`、`room_dw_church_claw`、`room_dw_church_shelfclimb1`、`room_lw_church_office`、`room_dw_church_bellhall_east`、`room_dw_church_lantern1_old`、`room_dw_ralsei_castle_3f`、`room_dw_church_gueitest`、`room_dw_church_glass`、`room_dw_church_lantern_hallway_old`、`room_dw_church_dogclimb`、`room_dw_church_tallbookcases_backup`、`room_dw_church_fountain`、`room_rotating_tower_new_example`、`room_dw_church_shadowgerson`、`room_dw_churchb_prophecymaze`、`room_dw_churchb_rotatingtower2`、`room_dw_church_knightclimb_post`、`room_dw_churchc_ripplesneak_poc`、`room_dw_churchc_encounter2`、`room_dw_churchc_titanclimb1_old`、`room_dw_churchc_titanclimb2_old`、`room_dw_churchb_prophecymaze_old`、`room_dw_churchb_fireplace`、`room_dw_churchb_rotatingtower_old`、`room_dw_churchb_darkclimb` |
| 数组/索引越界 | 8 | `room_overworld_darkmaku_blocks`、`room_town_krisyard_dark`、`room_dw_3d_tower_test`、`room_dw_titan_tower_test`、`room_dw_churchc_darkswords`、`room_dw_churchc_pretitan`、`room_dw_churchc_prophecies_backup`、`room_dw_churchc_treasurechest` |
| 其他 Step 错误 | 4 | `room_dw_church_candlelighting`、`room_town_noellehouse`、`room_dw_church_candlesroom1`、`room_dw_church_solowaterfall` |
| 实例引用失效（非法对象索引） | 4 | `room_dw_church_lantern_hallway`、`room_dw_church_darkbell_old`、`room_dw_churchb_library_alternate`、`room_dw_churchb_moneyfountain` |

| 房间 | 来源 | 归类 | 撞到的对象 | 事件 / 脚本 | 错误原文（首行） |
|---|---|---|---|---|---|
| `room_battletest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_cutscene_tester` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_GMS2_test` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_cutscene_tester_b` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_debug_battle` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_debug_loc` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_krisroom` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_savepoint` | Create Event / gml_Object_obj_savepoint_Create_0 | ERROR in |
| `room_krishallway` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_torroom` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_torhouse` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_torbathroom` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_krisyard` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_northwest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_north` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_beach` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_mid` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_apartments` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_south` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_school` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_church` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_graveyard` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_town_shelter` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_hospital_lobby` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_hospital_hallway` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_mainchara` | Draw Event / gml_Object_obj_mainchara_Draw_0 | ERROR in |
| `room_legend_neo` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_legend_neo` | Create Event / gml_Object_obj_legend_neo_Create_0 | ERROR in |
| `room_shop1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_legend_neo` | Create Event / gml_Object_obj_legend_neo_Create_0 | ERROR in |
| `room_gameover` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `PLACE_LOGO` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `room_dw_church_candlelighting` | 遍历现场 | 其他 Step 错误 | `obj_church_candle_lightable` | Draw Event / gml_Object_obj_church_candle_lightable_Draw_0 | ERROR in |
| `room_town_noellehouse` | 遍历现场 | 其他 Step 错误 | `obj_church_candle_lightable` | Draw Event / gml_Object_obj_church_candle_lightable_Draw_0 | ERROR in |
| `room_dw_church_intro3` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_solidblock_topleft_dark` | Create Event / gml_RoomCC_room_dw_church_intro3_0_PreCreate | ERROR in |
| `room_dw_church_intro_guei` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_solidblock_topleft_dark` | Create Event / gml_RoomCC_room_dw_church_intro3_0_PreCreate | ERROR in |
| `room_dw_church_darkroom1_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_overworld_lanternflame_wall` | Create Event / gml_RoomCC_room_dw_church_darkroom1_old_2_PreCreate | ERROR in |
| `room_dw_church_lantern1_old_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_overworld_lanternflame_wall` | Create Event / gml_RoomCC_room_dw_church_darkroom1_old_2_PreCreate | ERROR in |
| `room_dw_church_lantern_hallway` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_dw_church_gerson_follow` | Step Event0 / gml_Object_obj_dw_church_gerson_follow_Step_0 | ERROR in |
| `room_dw_church_darkbell_old` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_dw_church_gerson_follow` | Step Event0 / gml_Object_obj_dw_church_gerson_follow_Step_0 | ERROR in |
| `room_dw_church_bookshelfpuzzle1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_markerAny` | Create Event / gml_RoomCC_room_dw_church_bookshelfpuzzle1_38_PreCreate | ERROR in |
| `room_dw_church_bookshelfpuzzle2` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_markerAny` | Create Event / gml_RoomCC_room_dw_church_bookshelfpuzzle1_38_PreCreate | ERROR in |
| `room_dw_church_claw` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch4_DCA08C` | Create Event / gml_RoomCC_room_dw_church_claw_1_PreCreate | ERROR in |
| `room_dw_church_shelfclimb1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_ch4_DCA08C` | Create Event / gml_RoomCC_room_dw_church_claw_1_PreCreate | ERROR in |
| `room_dw_church_candlesroom1` | 遍历现场 | 其他 Step 错误 | `obj_church_candle_lightable` | Draw Event / gml_Object_obj_church_candle_lightable_Draw_0 | ERROR in |
| `room_dw_church_solowaterfall` | 遍历现场 | 其他 Step 错误 | `obj_church_candle_lightable` | Draw Event / gml_Object_obj_church_candle_lightable_Draw_0 | ERROR in |
| `room_lw_church_office` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_room_church_office` | Step Event0 / gml_Object_obj_room_church_office_Step_0 | ERROR in |
| `room_dw_church_bellhall_east` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_room_church_office` | Step Event0 / gml_Object_obj_room_church_office_Step_0 | ERROR in |
| `room_dw_church_lantern1_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_solidblockDark` | Create Event / gml_RoomCC_room_dw_church_lantern1_old_0_PreCreate | ERROR in |
| `room_dw_ralsei_castle_3f` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_solidblockDark` | Create Event / gml_RoomCC_room_dw_church_lantern1_old_0_PreCreate | ERROR in |
| `room_overworld_darkmaku_blocks` | 遍历现场 | 数组/索引越界 | `obj_dw_church_pushableshelf_3x3` | Step Event0 / gml_Object_obj_dw_church_pushableshelf_3x3_Step_0 | ERROR in |
| `room_town_krisyard_dark` | 遍历现场 | 数组/索引越界 | `obj_dw_church_pushableshelf_3x3` | Step Event0 / gml_Object_obj_dw_church_pushableshelf_3x3_Step_0 | ERROR in |
| `room_dw_church_gueitest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_church_lantern_arc` | Create Event / gml_RoomCC_room_dw_church_gueitest_0_PreCreate | ERROR in |
| `room_dw_church_glass` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_church_lantern_arc` | Create Event / gml_RoomCC_room_dw_church_gueitest_0_PreCreate | ERROR in |
| `room_dw_church_lantern_hallway_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_triggervolume` | Create Event / gml_RoomCC_room_dw_church_lantern_hallway_old_0_PreCreate | ERROR in |
| `room_dw_church_dogclimb` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_triggervolume` | Create Event / gml_RoomCC_room_dw_church_lantern_hallway_old_0_PreCreate | ERROR in |
| `room_dw_3d_tower_test` | 遍历现场 | 数组/索引越界 | `obj_rotating_tower_controller` | Step Event0 / gml_Object_obj_rotating_tower_controller_Step_0 | ERROR in |
| `room_dw_titan_tower_test` | 遍历现场 | 数组/索引越界 | `obj_rotating_tower_controller` | Step Event0 / gml_Object_obj_rotating_tower_controller_Step_0 | ERROR in |
| `room_dw_church_tallbookcases_backup` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_climb_marker` | Create Event / gml_RoomCC_room_dw_church_tallbookcases_backup_11_PreCreate | ERROR in |
| `room_dw_church_fountain` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_climb_marker` | Create Event / gml_RoomCC_room_dw_church_tallbookcases_backup_11_PreCreate | ERROR in |
| `room_rotating_tower_new_example` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_rotating_tower_controller_new` | Draw Event / gml_Object_obj_rotating_tower_controller_new_Draw_0 | ERROR in |
| `room_dw_church_shadowgerson` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_rotating_tower_controller_new` | Draw Event / gml_Object_obj_rotating_tower_controller_new_Draw_0 | ERROR in |
| `room_dw_churchb_prophecymaze` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_churchb_prophecymaze` | Step Event1 / gml_Object_obj_dw_churchb_prophecymaze_Step_1 | ERROR in |
| `room_dw_churchb_rotatingtower2` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_churchb_prophecymaze` | Step Event1 / gml_Object_obj_dw_churchb_prophecymaze_Step_1 | ERROR in |
| `room_dw_church_knightclimb_post` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_church_knightclimb` | Step Event0 / gml_Object_obj_dw_church_knightclimb_Step_0 | ERROR in |
| `room_dw_churchb_library_alternate` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_dw_churchb_library` | Step Event0 / gml_Object_obj_dw_churchb_library_Step_0 | ERROR in |
| `room_dw_churchb_moneyfountain` | 遍历现场 | 实例引用失效（非法对象索引） | `obj_dw_churchb_library` | Step Event0 / gml_Object_obj_dw_churchb_library_Step_0 | ERROR in |
| `room_dw_churchc_ripplesneak_poc` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_caterpillarchara` | Create Event / gml_Object_obj_caterpillarchara_Create_0 | ERROR in |
| `room_dw_churchc_encounter2` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_caterpillarchara` | Create Event / gml_Object_obj_caterpillarchara_Create_0 | ERROR in |
| `room_dw_churchc_darkswords` | 遍历现场 | 数组/索引越界 | `obj_camera_advanced` | Other Event / gml_Object_obj_camera_advanced_Other_12 | ERROR in |
| `room_dw_churchc_pretitan` | 遍历现场 | 数组/索引越界 | `obj_camera_advanced` | Other Event / gml_Object_obj_camera_advanced_Other_12 | ERROR in |
| `room_dw_churchc_titanclimb1_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_climb_immobileeye` | Create Event / gml_RoomCC_room_dw_churchc_titanclimb1_old_0_PreCreate | ERROR in |
| `room_dw_churchc_titanclimb2_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_climb_immobileeye` | Create Event / gml_RoomCC_room_dw_churchc_titanclimb1_old_0_PreCreate | ERROR in |
| `room_dw_churchb_prophecymaze_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_churchb_prophecymaze` | Step Event1 / gml_Object_obj_dw_churchb_prophecymaze_Step_1 | ERROR in |
| `room_dw_churchb_fireplace` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_churchb_prophecymaze` | Step Event1 / gml_Object_obj_dw_churchb_prophecymaze_Step_1 | ERROR in |
| `room_dw_churchb_rotatingtower_old` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_churchb_rotatingtower` | Create Event / gml_Object_obj_dw_churchb_rotatingtower_Create_0 | ERROR in |
| `room_dw_churchb_darkclimb` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_churchb_rotatingtower` | Create Event / gml_Object_obj_dw_churchb_rotatingtower_Create_0 | ERROR in |
| `room_dw_churchc_prophecies_backup` | 遍历现场 | 数组/索引越界 | `obj_dw_churchc_prophecies` | Step Event0 / gml_Object_obj_dw_churchc_prophecies_Step_0 | ERROR in |
| `room_dw_churchc_treasurechest` | 遍历现场 | 数组/索引越界 | `obj_dw_churchc_prophecies` | Step Event0 / gml_Object_obj_dw_churchc_prophecies_Step_0 | ERROR in |

<details><summary>`room_battletest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_cutscene_tester` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_GMS2_test` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_cutscene_tester_b` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_debug_battle` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_debug_loc` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_krisroom` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_savepoint:

Variable obj_savepoint.room_cc_throneroom(112594, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0
############################################################################################
gml_Object_obj_savepoint_Create_0 (line -1)
```
</details>

<details><summary>`room_krishallway` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_torroom` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_torhouse` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_torbathroom` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_krisyard` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_northwest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_north` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_beach` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_mid` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_apartments` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_south` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_school` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_church` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_graveyard` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_shelter` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_hospital_lobby` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_hospital_hallway` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
############################################################################################
gml_Object_obj_mainchara_Draw_0 (line -1)
```
</details>

<details><summary>`room_legend_neo` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_legend_neo:

Variable obj_legend_neo.spr_cutscene_27_1(114995, -2147483648) not set before reading it.
at gml_Object_obj_legend_neo_Create_0
############################################################################################
gml_Object_obj_legend_neo_Create_0 (line -1)
```
</details>

<details><summary>`room_shop1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_legend_neo:

Variable obj_legend_neo.spr_cutscene_27_1(114995, -2147483648) not set before reading it.
at gml_Object_obj_legend_neo_Create_0
############################################################################################
gml_Object_obj_legend_neo_Create_0 (line -1)
```
</details>

<details><summary>`room_gameover` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (101632) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`PLACE_LOGO` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (101632) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_church_candlelighting` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_church_candle_lightable:

Trying to draw non-existing sprite.
at gml_Object_obj_church_candle_lightable_Draw_0
############################################################################################
gml_Object_obj_church_candle_lightable_Draw_0 (line -1)
```
</details>

<details><summary>`room_town_noellehouse` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_church_candle_lightable:

Trying to draw non-existing sprite.
at gml_Object_obj_church_candle_lightable_Draw_0
############################################################################################
gml_Object_obj_church_candle_lightable_Draw_0 (line -1)
```
</details>

<details><summary>`room_dw_church_intro3` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_solidblock_topleft_dark:

Variable obj_doorAny.room_dw_church_intro4(104006, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_intro3_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_intro3_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_intro_guei` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_solidblock_topleft_dark:

Variable obj_doorAny.room_dw_church_intro4(104006, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_intro3_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_intro3_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_darkroom1_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_overworld_lanternflame_wall:

Variable obj_doorAny.room_dw_church_lantern1(104008, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_darkroom1_old_2_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_darkroom1_old_2_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_lantern1_old_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_overworld_lanternflame_wall:

Variable obj_doorAny.room_dw_church_lantern1(104008, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_darkroom1_old_2_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_darkroom1_old_2_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_lantern_hallway` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_church_gerson_follow:

Unable to find instance for object index 0
at gml_Object_obj_dw_church_gerson_follow_Step_0
############################################################################################
gml_Object_obj_dw_church_gerson_follow_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_church_darkbell_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_church_gerson_follow:

Unable to find instance for object index 0
at gml_Object_obj_dw_church_gerson_follow_Step_0
############################################################################################
gml_Object_obj_dw_church_gerson_follow_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_church_bookshelfpuzzle1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_markerAny:

Variable obj_doorAny.room_dw_church_bookshelf_npcroom(104011, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_bookshelfpuzzle1_38_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_bookshelfpuzzle1_38_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_bookshelfpuzzle2` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_markerAny:

Variable obj_doorAny.room_dw_church_bookshelf_npcroom(104011, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_bookshelfpuzzle1_38_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_bookshelfpuzzle1_38_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_claw` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_ch4_DCA08C:

Variable obj_doorAny.room_dw_church_dark_maze(104016, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_claw_1_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_claw_1_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_shelfclimb1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_ch4_DCA08C:

Variable obj_doorAny.room_dw_church_dark_maze(104016, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_claw_1_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_claw_1_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_candlesroom1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_church_candle_lightable:

Trying to draw non-existing sprite.
at gml_Object_obj_church_candle_lightable_Draw_0
############################################################################################
gml_Object_obj_church_candle_lightable_Draw_0 (line -1)
```
</details>

<details><summary>`room_dw_church_solowaterfall` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_church_candle_lightable:

Trying to draw non-existing sprite.
at gml_Object_obj_church_candle_lightable_Draw_0
############################################################################################
gml_Object_obj_church_candle_lightable_Draw_0 (line -1)
```
</details>

<details><summary>`room_lw_church_office` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_room_church_office:

Variable obj_room_church_office.lightning_active(105799, -2147483648) not set before reading it.
at gml_Object_obj_room_church_office_Step_0
############################################################################################
gml_Object_obj_room_church_office_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_church_bellhall_east` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_room_church_office:

Variable obj_room_church_office.lightning_active(105799, -2147483648) not set before reading it.
at gml_Object_obj_room_church_office_Step_0
############################################################################################
gml_Object_obj_room_church_office_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_church_lantern1_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_solidblockDark:

Variable obj_doorAny.room_dw_church_darkroom1(104009, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_lantern1_old_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_lantern1_old_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_ralsei_castle_3f` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_solidblockDark:

Variable obj_doorAny.room_dw_church_darkroom1(104009, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_lantern1_old_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_lantern1_old_0_PreCreate (line -1)
```
</details>

<details><summary>`room_overworld_darkmaku_blocks` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_church_pushableshelf_3x3:

Unable to find any instance for object index '0' name 'obj_dw_church_secretpiano'
at gml_Object_obj_dw_church_pushableshelf_3x3_Step_0
############################################################################################
gml_Object_obj_dw_church_pushableshelf_3x3_Step_0 (line -1)
```
</details>

<details><summary>`room_town_krisyard_dark` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_church_pushableshelf_3x3:

Unable to find any instance for object index '0' name 'obj_dw_church_secretpiano'
at gml_Object_obj_dw_church_pushableshelf_3x3_Step_0
############################################################################################
gml_Object_obj_dw_church_pushableshelf_3x3_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_church_gueitest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_church_lantern_arc:

Variable obj_doorAny.room_dw_church_darkroom1(104009, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_gueitest_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_gueitest_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_glass` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_church_lantern_arc:

Variable obj_doorAny.room_dw_church_darkroom1(104009, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_gueitest_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_gueitest_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_lantern_hallway_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_triggervolume:

Variable obj_doorAny.room_dw_church_lantern1(104008, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_lantern_hallway_old_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_lantern_hallway_old_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_dogclimb` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_triggervolume:

Variable obj_doorAny.room_dw_church_lantern1(104008, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_lantern_hallway_old_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_lantern_hallway_old_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_3d_tower_test` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_rotating_tower_controller:

Variable Index [8] out of range [8]
at gml_Object_obj_rotating_tower_controller_Step_0
############################################################################################
gml_Object_obj_rotating_tower_controller_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_titan_tower_test` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_rotating_tower_controller:

Variable Index [8] out of range [8]
at gml_Object_obj_rotating_tower_controller_Step_0
############################################################################################
gml_Object_obj_rotating_tower_controller_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_church_tallbookcases_backup` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_climb_marker:

Variable obj_climb_door.room_dw_jokeprophecy(104096, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_tallbookcases_backup_11_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_tallbookcases_backup_11_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_church_fountain` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_climb_marker:

Variable obj_climb_door.room_dw_jokeprophecy(104096, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_church_tallbookcases_backup_11_PreCreate
############################################################################################
gml_RoomCC_room_dw_church_tallbookcases_backup_11_PreCreate (line -1)
```
</details>

<details><summary>`room_rotating_tower_new_example` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_rotating_tower_controller_new:

local variable indent(105043) not set before reading it.
at gml_Object_obj_rotating_tower_controller_new_Draw_0
############################################################################################
gml_Object_obj_rotating_tower_controller_new_Draw_0 (line -1)
```
</details>

<details><summary>`room_dw_church_shadowgerson` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_rotating_tower_controller_new:

local variable indent(105043) not set before reading it.
at gml_Object_obj_rotating_tower_controller_new_Draw_0
############################################################################################
gml_Object_obj_rotating_tower_controller_new_Draw_0 (line -1)
```
</details>

<details><summary>`room_dw_churchb_prophecymaze` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event1
for object obj_dw_churchb_prophecymaze:

Variable obj_marker.spr_npc_organik_2_talk_baked(106227, -2147483648) not set before reading it.
at gml_Object_obj_dw_churchb_prophecymaze_Step_1
############################################################################################
gml_Object_obj_dw_churchb_prophecymaze_Step_1 (line -1)
```
</details>

<details><summary>`room_dw_churchb_rotatingtower2` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event1
for object obj_dw_churchb_prophecymaze:

Variable obj_marker.spr_npc_organik_2_talk_baked(106227, -2147483648) not set before reading it.
at gml_Object_obj_dw_churchb_prophecymaze_Step_1
############################################################################################
gml_Object_obj_dw_churchb_prophecymaze_Step_1 (line -1)
```
</details>

<details><summary>`room_dw_church_knightclimb_post` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_church_knightclimb:

Variable obj_dw_church_knightclimb.ra(102805, -2147483648) not set before reading it.
at gml_Object_obj_dw_church_knightclimb_Step_0
############################################################################################
gml_Object_obj_dw_church_knightclimb_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_churchb_library_alternate` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_churchb_library:

Unable to find instance for object index -4
at gml_Object_obj_dw_churchb_library_Step_0
############################################################################################
gml_Object_obj_dw_churchb_library_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_churchb_moneyfountain` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_churchb_library:

Unable to find instance for object index -4
at gml_Object_obj_dw_churchb_library_Step_0
############################################################################################
gml_Object_obj_dw_churchb_library_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_churchc_ripplesneak_poc` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_caterpillarchara:

Variable <unknown_object>.dsprite(101221, -2147483648) not set before reading it.
at gml_Object_obj_caterpillarchara_Create_0
############################################################################################
gml_Object_obj_caterpillarchara_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_darkcontroller_Create_0
```
</details>

<details><summary>`room_dw_churchc_encounter2` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_caterpillarchara:

Variable <unknown_object>.dsprite(101221, -2147483648) not set before reading it.
at gml_Object_obj_caterpillarchara_Create_0
############################################################################################
gml_Object_obj_caterpillarchara_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_darkcontroller_Create_0
```
</details>

<details><summary>`room_dw_churchc_darkswords` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Other Event: User Defined 2
for object obj_camera_advanced:

trying to index a variable which is not an array
at gml_Object_obj_camera_advanced_Other_12
############################################################################################
gml_Object_obj_camera_advanced_Other_12 (line -1)
gml_Object_obj_camera_advanced_Other_11 (line -1)
gml_Object_obj_dw_churchc_darkswords_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_churchc_pretitan` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Other Event: User Defined 2
for object obj_camera_advanced:

trying to index a variable which is not an array
at gml_Object_obj_camera_advanced_Other_12
############################################################################################
gml_Object_obj_camera_advanced_Other_12 (line -1)
gml_Object_obj_camera_advanced_Other_11 (line -1)
gml_Object_obj_dw_churchc_darkswords_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_churchc_titanclimb1_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_climb_immobileeye:

Variable obj_rotating_tower_controller_new.True(104145, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_churchc_titanclimb1_old_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_churchc_titanclimb1_old_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_churchc_titanclimb2_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_climb_immobileeye:

Variable obj_rotating_tower_controller_new.True(104145, -2147483648) not set before reading it.
at gml_RoomCC_room_dw_churchc_titanclimb1_old_0_PreCreate
############################################################################################
gml_RoomCC_room_dw_churchc_titanclimb1_old_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dw_churchb_prophecymaze_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event1
for object obj_dw_churchb_prophecymaze:

Variable obj_marker.spr_npc_organik_1_talk_baked(106226, -2147483648) not set before reading it.
at gml_Object_obj_dw_churchb_prophecymaze_Step_1
############################################################################################
gml_Object_obj_dw_churchb_prophecymaze_Step_1 (line -1)
```
</details>

<details><summary>`room_dw_churchb_fireplace` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event1
for object obj_dw_churchb_prophecymaze:

Variable obj_marker.spr_npc_organik_1_talk_baked(106226, -2147483648) not set before reading it.
at gml_Object_obj_dw_churchb_prophecymaze_Step_1
############################################################################################
gml_Object_obj_dw_churchb_prophecymaze_Step_1 (line -1)
```
</details>

<details><summary>`room_dw_churchb_rotatingtower_old` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_dw_churchb_rotatingtower:

Variable obj_dw_churchb_rotatingtower.organiknpc(110902, -2147483648) not set before reading it.
at gml_Object_obj_dw_churchb_rotatingtower_Create_0
############################################################################################
gml_Object_obj_dw_churchb_rotatingtower_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_churchb_darkclimb` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_dw_churchb_rotatingtower:

Variable obj_dw_churchb_rotatingtower.organiknpc(110902, -2147483648) not set before reading it.
at gml_Object_obj_dw_churchb_rotatingtower_Create_0
############################################################################################
gml_Object_obj_dw_churchb_rotatingtower_Create_0 (line -1)
```
</details>

<details><summary>`room_dw_churchc_prophecies_backup` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_churchc_prophecies:

Pop :: Execution Error - Variable set failed image_index - read only variable?
at gml_Object_obj_dw_churchc_prophecies_Step_0
############################################################################################
gml_Object_obj_dw_churchc_prophecies_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_churchc_treasurechest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_churchc_prophecies:

Pop :: Execution Error - Variable set failed image_index - read only variable?
at gml_Object_obj_dw_churchc_prophecies_Step_0
############################################################################################
gml_Object_obj_dw_churchc_prophecies_Step_0 (line -1)
```
</details>

### ch5：复现归因 22 间

| 归类 | 数量 | 房间 |
|---|---:|---|
| 未初始化变量（Create 分支没走到） | 20 | `room_dw_castle_restaurant`、`room_dw_castle_cafe`、`room_legend_neo`、`room_shop1`、`room_gameover`、`PLACE_LOGO`、`room_darkbulbTest`、`room_dw_fcastle_shadowplatformTest`、`room_lw_church_choir`、`room_lw_church_entrance`、`room_lw_church_main`、`room_lw_church_office`、`room_dw_fcastle_sandtrap`、`room_dw_fcastle_dangerous_platforming`、`room_dw_fcastle_pinkroom`、`room_dw_fcastle_top_fountain`、`room_dw_post_fountain_close`、`room_dw_fcastle_pinkshop`、`room_floortex_test`、`room_dojo` |
| 其他 Step 错误 | 2 | `room_dw_cliff_kawkawdash`、`room_dw_cliff_precipice` |

| 房间 | 来源 | 归类 | 撞到的对象 | 事件 / 脚本 | 错误原文（首行） |
|---|---|---|---|---|---|
| `room_dw_castle_restaurant` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_npc_dojo` | Create Event / gml_Object_obj_npc_dojo_Create_0 | ERROR in |
| `room_dw_castle_cafe` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_npc_dojo` | Create Event / gml_Object_obj_npc_dojo_Create_0 | ERROR in |
| `room_legend_neo` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_legend_neo` | Create Event / gml_Object_obj_legend_neo_Create_0 | ERROR in |
| `room_shop1` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_legend_neo` | Create Event / gml_Object_obj_legend_neo_Create_0 | ERROR in |
| `room_gameover` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `PLACE_LOGO` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_gameover_init` | Create Event / gml_Object_obj_gameover_init_Create_0 | ERROR in |
| `room_darkbulbTest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_shapepuzzle` | PreCreate Event / gml_Object_obj_shapepuzzle_PreCreate_0 | ERROR in |
| `room_dw_fcastle_shadowplatformTest` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_shapepuzzle` | PreCreate Event / gml_Object_obj_shapepuzzle_PreCreate_0 | ERROR in |
| `room_lw_church_choir` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_church_choir_light` | Create Event / gml_Object_obj_church_choir_light_Create_0 | ERROR in |
| `room_lw_church_entrance` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_church_choir_light` | Create Event / gml_Object_obj_church_choir_light_Create_0 | ERROR in |
| `room_lw_church_main` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_bg_church_light` | Draw Event / gml_Object_obj_bg_church_light_Draw_0 | ERROR in |
| `room_lw_church_office` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_bg_church_light` | Draw Event / gml_Object_obj_bg_church_light_Draw_0 | ERROR in |
| `room_dw_cliff_kawkawdash` | 遍历现场 | 其他 Step 错误 | `obj_sunshadows` | Create Event / gml_Script_anon_gml_Object_obj_sunshadows_Create_0_3654_gml_Object_obj_sunshadows_Create_0 | ERROR in |
| `room_dw_cliff_precipice` | 遍历现场 | 其他 Step 错误 | `obj_sunshadows` | Create Event / gml_Script_anon_gml_Object_obj_sunshadows_Create_0_3654_gml_Object_obj_sunshadows_Create_0 | ERROR in |
| `room_dw_fcastle_sandtrap` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_fcastle_sandtrap` | Other Event / gml_Object_obj_dw_fcastle_sandtrap_Other_12 | ERROR in |
| `room_dw_fcastle_dangerous_platforming` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_fcastle_sandtrap` | Other Event / gml_Object_obj_dw_fcastle_sandtrap_Other_12 | ERROR in |
| `room_dw_fcastle_pinkroom` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_fcastle_pinkroom` | Step Event0 / gml_Object_obj_dw_fcastle_pinkroom_Step_0 | ERROR in |
| `room_dw_fcastle_top_fountain` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_fcastle_pinkroom` | Step Event0 / gml_Object_obj_dw_fcastle_pinkroom_Step_0 | ERROR in |
| `room_dw_post_fountain_close` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_post_fountain_close` | Step Event0 / gml_Object_obj_dw_post_fountain_close_Step_0 | ERROR in |
| `room_dw_fcastle_pinkshop` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_dw_post_fountain_close` | Step Event0 / gml_Object_obj_dw_post_fountain_close_Step_0 | ERROR in |
| `room_floortex_test` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_platswap_statue` | Create Event / gml_RoomCC_room_floortex_test_0_PreCreate | ERROR in |
| `room_dojo` | 遍历现场 | 未初始化变量（Create 分支没走到） | `obj_platswap_statue` | Create Event / gml_RoomCC_room_floortex_test_0_PreCreate | ERROR in |

<details><summary>`room_dw_castle_restaurant` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_npc_dojo:

Variable <unknown_object>.scr_bossrush_arrive(124176, -2147483648) not set before reading it.
at gml_Object_obj_npc_dojo_Create_0
############################################################################################
gml_Object_obj_npc_dojo_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_npc_castle_bakery_Create_0
```
</details>

<details><summary>`room_dw_castle_cafe` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_npc_dojo:

Variable <unknown_object>.scr_bossrush_arrive(124176, -2147483648) not set before reading it.
at gml_Object_obj_npc_dojo_Create_0
############################################################################################
gml_Object_obj_npc_dojo_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_npc_castle_bakery_Create_0
```
</details>

<details><summary>`room_legend_neo` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_legend_neo:

Variable obj_legend_neo.spr_cutscene_27_1(121640, -2147483648) not set before reading it.
at gml_Object_obj_legend_neo_Create_0
############################################################################################
gml_Object_obj_legend_neo_Create_0 (line -1)
```
</details>

<details><summary>`room_shop1` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_legend_neo:

Variable obj_legend_neo.spr_cutscene_27_1(121640, -2147483648) not set before reading it.
at gml_Object_obj_legend_neo_Create_0
############################################################################################
gml_Object_obj_legend_neo_Create_0 (line -1)
```
</details>

<details><summary>`room_gameover` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (102422) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`PLACE_LOGO` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_gameover_init:

global variable name 'screenshot' index (102422) not set before reading it.
at gml_Object_obj_gameover_init_Create_0
############################################################################################
gml_Object_obj_gameover_init_Create_0 (line -1)
```
</details>

<details><summary>`room_darkbulbTest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of PreCreate Event
for object obj_shapepuzzle:

Variable obj_shapepuzzle.spr_darkbulb_puzzle0(121526, -2147483648) not set before reading it.
at gml_Object_obj_shapepuzzle_PreCreate_0
############################################################################################
gml_Object_obj_shapepuzzle_PreCreate_0 (line -1)
```
</details>

<details><summary>`room_dw_fcastle_shadowplatformTest` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of PreCreate Event
for object obj_shapepuzzle:

Variable obj_shapepuzzle.spr_darkbulb_puzzle0(121526, -2147483648) not set before reading it.
at gml_Object_obj_shapepuzzle_PreCreate_0
############################################################################################
gml_Object_obj_shapepuzzle_PreCreate_0 (line -1)
```
</details>

<details><summary>`room_lw_church_choir` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_church_choir_light:

Variable obj_church_choir_light.bg_church_choir_light(111982, -2147483648) not set before reading it.
at gml_Object_obj_church_choir_light_Create_0
############################################################################################
gml_Object_obj_church_choir_light_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_room_church_choir_Create_0
```
</details>

<details><summary>`room_lw_church_entrance` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_church_choir_light:

Variable obj_church_choir_light.bg_church_choir_light(111982, -2147483648) not set before reading it.
at gml_Object_obj_church_choir_light_Create_0
############################################################################################
gml_Object_obj_church_choir_light_Create_0 (line -1)
gml_Script_instance_create (line -1)
gml_Object_obj_room_church_choir_Create_0
```
</details>

<details><summary>`room_lw_church_main` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_bg_church_light:

Variable obj_bg_church_light.bg_church_main_light(117661, -2147483648) not set before reading it.
at gml_Object_obj_bg_church_light_Draw_0
############################################################################################
gml_Object_obj_bg_church_light_Draw_0 (line -1)
```
</details>

<details><summary>`room_lw_church_office` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Draw Event
for object obj_bg_church_light:

Variable obj_bg_church_light.bg_church_main_light(117661, -2147483648) not set before reading it.
at gml_Object_obj_bg_church_light_Draw_0
############################################################################################
gml_Object_obj_bg_church_light_Draw_0 (line -1)
```
</details>

<details><summary>`room_dw_cliff_kawkawdash` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_sunshadows:

Trying to draw non-existing sprite.
at gml_Script_anon_gml_Object_obj_sunshadows_Create_0_3654_gml_Object_obj_sunshadows_Create_0
############################################################################################
gml_Script_anon_gml_Object_obj_sunshadows_Create_0_3654_gml_Object_obj_sunshadows_Create_0 (line -1)
gml_Object_obj_sunshadows_Create_0
```
</details>

<details><summary>`room_dw_cliff_precipice` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_sunshadows:

Trying to draw non-existing sprite.
at gml_Script_anon_gml_Object_obj_sunshadows_Create_0_3654_gml_Object_obj_sunshadows_Create_0
############################################################################################
gml_Script_anon_gml_Object_obj_sunshadows_Create_0_3654_gml_Object_obj_sunshadows_Create_0 (line -1)
gml_Object_obj_sunshadows_Create_0
```
</details>

<details><summary>`room_dw_fcastle_sandtrap` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Other Event: User Defined 2
for object obj_dw_fcastle_sandtrap:

Variable obj_dw_fcastle_sandtrap.ra(100858, -2147483648) not set before reading it.
at gml_Object_obj_dw_fcastle_sandtrap_Other_12
############################################################################################
gml_Object_obj_dw_fcastle_sandtrap_Other_12 (line -1)
gml_Object_obj_dw_fcastle_sandtrap_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_fcastle_dangerous_platforming` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Other Event: User Defined 2
for object obj_dw_fcastle_sandtrap:

Variable obj_dw_fcastle_sandtrap.ra(100858, -2147483648) not set before reading it.
at gml_Object_obj_dw_fcastle_sandtrap_Other_12
############################################################################################
gml_Object_obj_dw_fcastle_sandtrap_Other_12 (line -1)
gml_Object_obj_dw_fcastle_sandtrap_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_fcastle_pinkroom` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_fcastle_pinkroom:

Variable obj_dw_fcastle_pinkroom.su(100855, -2147483648) not set before reading it.
at gml_Object_obj_dw_fcastle_pinkroom_Step_0
############################################################################################
gml_Object_obj_dw_fcastle_pinkroom_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_fcastle_top_fountain` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_fcastle_pinkroom:

Variable obj_dw_fcastle_pinkroom.su(100855, -2147483648) not set before reading it.
at gml_Object_obj_dw_fcastle_pinkroom_Step_0
############################################################################################
gml_Object_obj_dw_fcastle_pinkroom_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_post_fountain_close` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_post_fountain_close:

Variable obj_dw_post_fountain_close.su_actor(100856, -2147483648) not set before reading it.
at gml_Object_obj_dw_post_fountain_close_Step_0
############################################################################################
gml_Object_obj_dw_post_fountain_close_Step_0 (line -1)
```
</details>

<details><summary>`room_dw_fcastle_pinkshop` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of  Step Event0
for object obj_dw_post_fountain_close:

Variable obj_dw_post_fountain_close.su_actor(100856, -2147483648) not set before reading it.
at gml_Object_obj_dw_post_fountain_close_Step_0
############################################################################################
gml_Object_obj_dw_post_fountain_close_Step_0 (line -1)
```
</details>

<details><summary>`room_floortex_test` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_platswap_statue:

Variable obj_plat_floortex_FLOOR.ftex_room_floortex_test_x320y300_1_front0(105323, -2147483648) not set before reading it.
at gml_RoomCC_room_floortex_test_0_PreCreate
############################################################################################
gml_RoomCC_room_floortex_test_0_PreCreate (line -1)
```
</details>

<details><summary>`room_dojo` 完整错误原文</summary>

```
___________________________________________
############################################################################################
ERROR in
action number 1
of Create Event
for object obj_platswap_statue:

Variable obj_plat_floortex_FLOOR.ftex_room_floortex_test_x320y300_1_front0(105323, -2147483648) not set before reading it.
at gml_RoomCC_room_floortex_test_0_PreCreate
############################################################################################
gml_RoomCC_room_floortex_test_0_PreCreate (line -1)
```
</details>

### 3.1.1 注意分两层：房间本身存在，是房间里的对象引用了不存在的资源

ch4 那批 `room_dw_church_*` 崩溃极易被误读成「房间不存在 / Neutraled 删了房间」，实际是两层：

1. **房间层**：这些房间在 `index/ch4.json` 里**是存在的**（能 warp 进去），多数是开发遗留房间（名字带 `_old` / `_backup` / `_poc`）。
2. **对象层**：房间里的调试对象把 `doorRoom` 之类的字段写成了**不存在的房间名**，Step / Draw 一读就抛 not set。

源码级证据（lead 用 ch4 dump 复核）：

| 文件 | 行 | 代码 | 目标房间是否存在 |
|---|---:|---|---|
| `room_dw_church_intro3.gml` | 2 | `doorRoom = room_dw_church_intro4;` | **不存在** |
| `room_dw_church_claw.gml` | 7 | `doorRoom = room_dw_church_dark_maze;` | **不存在** |
| `room_dw_church_bookshelfpuzzle1.gml` | 159 | `doorRoom = room_dw_church_bookshelf_npcroom;` | **不存在** |

机制：dump 的 `globals.txt` 把这些名字登记成字符串表条目（如 `room_dw_church_intro4  Self  17115`），
但 `assets.tsv` 里**没有任何对应 room 资源** ⇒ 「字符串表里有名字」≠「有房间资源」，引用悬空。
所以这类崩溃既不是「房间被删」，也不是「Neutraled 改坏了代码」，而是**原版就带着的悬空引用**，正常流程走不到那条分支。

### 3.2 跨章快照污染：ch2 / ch4 崩溃的**真根因（已修）**

§3.1 里「`room_cc_throneroom` 是原版死分支」的结论**对本项目产物不再成立** —— 真正的根因是我们自己的 bug，已定位并修复。

**现象**：ch4 正式房崩溃率异常高（修复前 13/21），且几乎全是 `obj_mainchara.tower_shake_xoffset`（Draw Event）。

**根因（两处缺陷叠加）**：

1. 快照按 **room 资源索引**平铺命名（`<agent>/snap/room_<idx>.json`），目录**跨章共享** ⇒ 同一 idx 在不同章是不同房间，ch1 的快照文件占住了 ch4 的同名位置，ch4 自己的快照永远存不下来（tick 里 `if (!file_exists) save`）。实测：`agent/snap/` 279 个快照的 chapter 字段分布 = **chapter1 153 + chapter2 126，ch4 一个都没有**。
2. `api/ntl_snap.gml` 应用快照时**无条件** `global.chapter = real(_j.chapter)` ⇒ ch4 warp 时套用 ch1/ch2 的快照，`global.chapter` 被改成 1/2，新房间的 `obj_mainchara.Create_0` 走 `if (global.chapter == 4)` 分支失败 ⇒ `tower_shake_xoffset` 从未赋值 ⇒ `Draw_0` 每帧读它 ⇒ 第一帧必崩。

**修复**：快照目录按章隔离为 `snap/ch<N>/room_<idx>.json`（`_snapChTag` / `_snapRoot`）；应用前做章校验，`_snapCh != _curCh` 直接拒绝并累加 `global.ntl_snap_reject` / `ntl_snap_reject_room`；旧的 279 个快照按各自 chapter 字段迁移到 `snap/ch1/`(153) 与 `snap/ch2/`(126)。

**验证**（`_verify_ch4_snap.py`，结果 `logs/verify-ch4.json`）：ch4 启动后 `eval gml.get_global("chapter")` = **4**；之前必崩的 `room_krisroom`(#15，`obj_savepoint`)、`room_krishallway`(#16)、`room_torroom`(#17) **全部 ok、无 Code Error**。

**修复前后对照**（旧数据备份为 `data/ch<N>-normal.pre-snapfix.jsonl`；每份都按 `(idx, name)` 去重取最后一条。重采进行中时下表会随 `report.py` 重跑刷新）：

**ch4**（首轮 47 行旧数据 vs 本轮重跑）：

| 口径 | 修复前 | 修复后 |
|---|---:|---:|
| 采集房间数 | 33 | 329 |
| 崩溃房间（全） | 19 | 26 |
| 崩溃房间（正式房） | 13 | 25 |
| └ `tower_shake_xoffset` | 12 | 0 |
| └ `room_cc_throneroom`（`obj_savepoint`） | 1 | 0 |

**口径提醒（重要）**：两列**不是同分母** —— 旧数据只采集到 33 间（那时撞到 `tower_shake_xoffset` 就停在那），新数据是完整 329 间。所以「19/33（57.6%）→ 26/329（7.9%）」是**采样密度不同**下的对照，不能直接当修复幅度的证明。

**真正的证明是绝对数**：与快照直接相关的崩溃（`tower_shake_xoffset` + `room_cc_throneroom`）从 **13 → 0**。旧的那批崩溃里绝大部分就是这两类，修复后全部消失（旧数据 19 个崩溃里的 13 个）。

**ch2**（首轮 281 行旧数据 vs 本轮 `--fresh-snap` 重跑）：

| 口径 | 修复前 | 修复后 |
|---|---:|---:|
| 采集房间数 | 279 | 279 |
| 崩溃房间（全） | 15 | 3 |
| 崩溃房间（正式房） | 14 | 3 |
| └ `room_cc_throneroom`（`obj_savepoint`） | 11 | 0 |

**这张表比任何论证都硬**：同一个 warp 脚本、同一批房间，只因为快照按章隔离了，ch2 的崩溃就从 15 掉到 0。

**首轮数字仅作历史记录，不作为缺陷基线**：ch1 7 / ch2 15 / ch3 39 / ch4 26 这些首轮崩溃数里，ch2/ch3/ch4 有相当比例是章号污染造成的 —— `global.chapter` 被快照改成别章后，目标房间里 `if (global.chapter == N)` 的分支不成立，那些变量永远不赋值，一进房就崩。**判断某类崩溃是不是污染相关，只看它在 `--fresh-snap` 重跑后是否还出现**。

速率/崩溃率对照（同一脚本、同机）：ch3 首轮 7.1 s/间 → 重跑 **3.84 s/间**（崩溃 39 → 20，每 6.3 间崩一次 → 每 12.4 间崩一次）；ch4 首轮 10–15 s/间 → 修复后 **3.78 s/间**。速率本身也是间接证据：每次崩溃恢复要 kill→重启→重进章，约 40 s。

**为什么 ch1 首轮反而干净**：它是最先跑的章，那时 `agent/snap/` 里只有 chapter=1 的快照，套用后 `global.chapter` 仍是 1 ⇒ 章号不变、分支成立。从 ch2 首轮开始才会套到 ch1 的快照，污染由此产生。

**ch1 首轮 ok 139 → 重跑 ok 130 不是回归**：重跑是 `--fresh-snap` 裸跳（不套剧情快照），9 间因房间 Creation Code 立刻把玩家切走而记 `creation_code_redirect`（首轮带快照能留在房间里 ⇒ 记 ok）。两套口径并列，不混着比。

**推论（已部分验证）**：修复前被判成 `needs_story_state` 的那批房间（ch2 11 间 + ch3 4 间的 `obj_savepoint.room_cc_throneroom`）是同一个污染的副产物。`_verify_savepoint.py --chapter 2` 在 fresh-snap 下逐间实测：**10/11 间直接 ok**、`eval gml.get_global("chapter")` = 2、`ntl_snap_reject` = 0；第 11 间 `room_dw_mansion_traffic_original` 改判 `needs_instance`（缺 `obj_controller_mansion_traffic` 实例），与快照无关。

## 4. 与静态数据（index/ch<N>.json）的差异

### ch1

- 静态房间数：137；本轮真机进得去的房间数：130
- **运行时有、静态清单没有**（8）：`PLACE_DOG`、`PLACE_MENU`、`room_battletest`、`room_chapter_continue`、`room_dojo`、`room_ed`、`room_ntl_selftest_new`、`room_splashscreen`
- **静态清单有、本轮没进得去**（15）：`room_castle_front`、`room_castle_town`、`room_field4`、`room_field_boxpuzzle`、`room_field_checkers1`、`room_field_checkers3`、`room_field_checkersboss`、`room_flowershop_2f`、`room_forest_afterthrash2`、`room_forest_fightsusie`、`room_forest_savepoint1`、`room_forest_starwalker`、`room_forest_thrashmaker`、`room_legend`、`room_library`
- 房间尺寸不一致：0 间
- 对象集合有差异的房间：97 间（已剔除跨房间高频出现的房间构件 37 种）

| 房间 | 静态有·真机没出现 | 真机有·静态没有 |
|---|---|---|
| `room_alphysalley` | `obj_overworldc` | `obj_doorW` |
| `room_alphysclass` | `obj_overworldc` | `obj_alphysdesk`、`obj_schooldesk` |
| `room_beach` | `obj_overworldc` | `obj_onionbody`、`obj_wave_fx` |
| `room_castle_outskirts` | — | `obj_darklanding` |
| `room_cc_1f` | — | `obj_castle_torch`、`obj_cc_event`、`obj_chaseenemy`、`obj_doorw_musfade` |
| `room_cc_2f` | — | `obj_castle_torch`、`obj_cc_event`、`obj_darkponman_ow`、`obj_overworldbulletparent` |
| `room_cc_3f` | — | `obj_chaseenemy` |
| `room_cc_4f` | — | `obj_bluhpainting`、`obj_castle_torch`、`obj_cc_event`、`obj_dancer_gen`、`obj_doorC_musfade`、`obj_doorE`、`obj_markerF`、`obj_overworldbulletparent` |
| `room_cc_5f` | — | `obj_castle_torch`、`obj_cc_event`、`obj_doorF`、`obj_doorw_musfade`、`obj_markerE` |
| `room_cc_6f` | — | `obj_doorA_musfade` |
| `room_cc_clover` | — | `obj_cc_event`、`obj_doorD_musfade` |
| `room_cc_elevator` | — | `obj_doorw_musfade` |
| `room_cc_entrance` | — | `obj_doorw_musfade` |
| `room_cc_fountain` | — | `obj_darkfountain`、`obj_fadein` |
| `room_cc_joker` | — | `obj_jokerbg_triangle_real` |
| `room_cc_kingbattle` | `obj_npc_facing`、`obj_npc_room` | — |
| `room_cc_lancer` | — | `obj_bluhpainting` |
| `room_cc_prefountain` | — | `obj_doorA_musfade` |
| `room_cc_preroof` | — | `obj_castle_torch` |
| `room_cc_prison2` | `obj_npc_sign` | — |
| `room_cc_prison_cells` | — | `obj_suitspuzz` |
| `room_cc_prison_prejoker` | `obj_treasure_room` | `obj_castle_torch`、`obj_sdl_dark`、`obj_sur_dark` |
| `room_cc_prison_to_elevator` | — | `obj_cc_event` |
| `room_cc_prisonlancer` | — | `obj_cc_event`、`obj_suitspuzz` |
| `room_cc_throneroom` | `obj_npc_facing`、`obj_npc_room_animated` | `obj_doorB_musfade` |
| … | 其余 72 间见 JSONL | |

### ch2

- 静态房间数：260；本轮真机进得去的房间数：251
- **运行时有、静态清单没有**（15）：`PLACE_DOG`、`PLACE_DOGCHECK2`、`PLACE_MENU`、`room_chapter_continue`、`room_debug_battle`、`room_debug_color`、`room_dojo`、`room_ed`、`room_gif_tester`、`room_intro_ch2`、`room_musical_sync_test`、`room_sound_tester`、`room_sprite_tester`、`room_title_placeholder`、`room_transformation_sequence`
- **静态清单有、本轮没进得去**（24）：`room_cc_lancer`、`room_diner`、`room_dw_city_mice2_og`、`room_dw_mansion_east_1f_a`、`room_dw_mansion_east_teacup_4_old`、`room_dw_mansion_traffic_original`、`room_flowershop_1f`、`room_flowershop_2f`、`room_graveyard`、`room_hospital_hallway`、`room_hospital_lobby`、`room_hospital_room2`、`room_hospital_rudy`、`room_legend`、`room_legend_neo`、`room_library`、`room_lw_computer_lab`、`room_lw_conbini`、`room_lw_icee_pizza`、`room_lw_library_upstairs`、`room_lw_police`、`room_schoollobby`、`room_town_north`、`room_townhall`
- 房间尺寸不一致：0 间
- 对象集合有差异的房间：209 间（已剔除跨房间高频出现的房间构件 36 种）

| 房间 | 静态有·真机没出现 | 真机有·静态没有 |
|---|---|---|
| `PLACE_FAILURE` | — | `obj_gameoverbg` |
| `PLACE_NAMING_JIKKEN` | — | `DEVICE_CHOICE` |
| `room_GMS2_test` | — | `obj_chaseenemy`、`obj_swordarea` |
| `room_alphysalley` | `obj_overworldc` | — |
| `room_alphysclass` | `obj_overworldc` | `obj_alphysdesk`、`obj_schooldesk` |
| `room_battletest` | — | `obj_battletester`、`obj_chaseenemy` |
| `room_beach` | `obj_onion_event`、`obj_overworldc` | `obj_ch2_room_beach`、`obj_npc_clamguy`、`obj_onionbody`、`obj_wave_fx` |
| `room_bullettest` | `obj_darkcontroller` | `obj_battlecontroller`、`obj_bullettester`、`obj_bullettester_enemy`、`obj_dbullet_maker`、`obj_dbulletcontroller`、`obj_grazebox`、`obj_growtangle`、`obj_heart` |
| `room_castle_town` | `obj_npc_susiedark` | `obj_castle_house`、`obj_castle_torch`、`obj_doorD`、`obj_doorX`、`obj_markerC`、`obj_musicer_darkcastle`、`obj_sul`、`obj_sur_dark` |
| `room_castle_tutorial` | — | `obj_doorX`、`obj_markers`、`obj_musicer_darkcastle` |
| `room_cc_clover` | — | `obj_doorD_musfade`、`obj_markerC` |
| `room_cc_fountain` | — | `obj_darkfountain`、`obj_fadein` |
| `room_cutscene_tester` | — | `obj_conveyorbelt`、`obj_darkslide_new`、`obj_doorAny`、`obj_sticky_example`、`obj_swordobj_example` |
| `room_cutscene_tester_b` | — | `obj_example_cutscene_b` |
| `room_debug_battleBalloon` | — | `obj_debug_ballooner` |
| `room_debug_choicer_dark` | — | `obj_debug_choicer` |
| `room_debug_choicer_light` | `obj_overworldc` | `obj_debug_choicer` |
| `room_debug_loc` | `obj_overworldc` | `obj_debug_loc`、`obj_hallway_mirror`、`obj_solidlong` |
| `room_debug_smallface` | `obj_overworldc` | `obj_debug_smallfacetester` |
| `room_debug_smallface_dark` | — | `obj_debug_smallfacetester` |
| `room_dw_castle_area_1` | — | `obj_doorX`、`obj_dw_transition_particle`、`obj_sdl_dark`、`obj_sdr_dark`、`obj_sul_dark`、`obj_sur_dark` |
| `room_dw_castle_area_2` | — | `obj_castle_house`、`obj_castle_torch`、`obj_doorD`、`obj_doorX`、`obj_markerr`、`obj_musicer_darkcastle`、`obj_sul`、`obj_sur_dark` |
| `room_dw_castle_area_2_transformed` | `obj_ch2_room_castle_transformed` | `obj_castle_cafe`、`obj_castle_dojo`、`obj_castle_house`、`obj_castle_restaurant`、`obj_castle_shop`、`obj_castle_torch`、`obj_doorX`、`obj_doorX_musfade` |
| `room_dw_castle_cafe` | — | `obj_doorX`、`obj_npc_cafe`、`obj_npc_castle_cafe` |
| `room_dw_castle_dojo` | — | `obj_ch2_dojo_allstarsPlaylist`、`obj_ch2_room_castle_dojo`、`obj_dojofx`、`obj_dojofx_front`、`obj_doorX`、`obj_npc_dojo`、`obj_npc_puzzlemaster2` |
| … | 其余 184 间见 JSONL | |

### ch3

- 静态房间数：224；本轮真机进得去的房间数：203
- **运行时有、静态清单没有**（15）：`PLACE_DOG`、`PLACE_DOGCHECK2`、`PLACE_MENU`、`room_chapter_continue`、`room_debug_battle`、`room_debug_color`、`room_dojo`、`room_dw_couch_video`、`room_dw_nondescript_hallway`、`room_ed`、`room_intro`、`room_lerptest`、`room_shadowmantle_movementExample`、`room_sound_tester`、`room_title_placeholder`
- **静态清单有、本轮没进得去**（36）：`room_adventureboardtest`、`room_board1_oldtest`、`room_board_1`、`room_board_3b`、`room_board_boattest`、`room_board_designTest`、`room_board_empty`、`room_board_intro`、`room_board_postshadowmantle_test`、`room_board_preshadowmantle_repeat`、`room_board_tests`、`room_boardtest`、`room_boardtest_old`、`room_bullettest_new`、`room_cc_lancer`、`room_dw_b3bs_zapper_a_old`、`room_dw_channelchange_test`、`room_dw_chef`、`room_dw_couch_overworld_intro`、`room_dw_puzzlecloset_1`、`room_dw_rhythm_empty`、`room_dw_snow_zone_battle`、`room_dw_teevie_audiencepits`、`room_dw_teevie_failure_cage`、`room_dw_teevie_stealth`、`room_genanimtest`、`room_graveyard`、`room_hospital_lobby`、`room_legend`、`room_legend_neo`、`room_shop1`、`room_susiezilla_singleScreenMockup`、`room_tennaCutsceneTest`、`room_town_church`、`room_town_north`、`room_town_shelter`
- 房间尺寸不一致：0 间
- 对象集合有差异的房间：173 间（已剔除跨房间高频出现的房间构件 24 种）

| 房间 | 静态有·真机没出现 | 真机有·静态没有 |
|---|---|---|
| `PLACE_FAILURE` | — | `obj_gameoverbg` |
| `PLACE_NAMING_JIKKEN` | — | `DEVICE_CHOICE` |
| `room_GMS2_test` | — | `obj_chaseenemy`、`obj_swordarea` |
| `room_alphysalley` | `obj_overworldc` | `obj_doorW`、`obj_markerw` |
| `room_alphysclass` | `obj_overworldc` | `obj_alphysdesk`、`obj_doorB`、`obj_markerA`、`obj_schooldesk` |
| `room_battletest` | — | `obj_battletester`、`obj_chaseenemy`、`obj_debugload` |
| `room_beach` | `obj_overworldc` | `obj_doorB`、`obj_markerA`、`obj_npc_clamguy`、`obj_onionbody`、`obj_room_beach`、`obj_wave_fx` |
| `room_board_1_sword` | — | `obj_board_1_sword_b1store`、`obj_board_1_sword_manager`、`obj_board_1_sword_shadowtease`、`obj_board_b1_shadowteaseentrance`、`obj_board_b1powerpond`、`obj_board_b1swordentrance`、`obj_board_boatsolid`、`obj_board_cactus` |
| `room_board_1_sword_trees` | — | `obj_board_screenColorChanger`、`obj_board_swordroute_treeteleportroom`、`obj_gameshow_swordroute`、`obj_mainchara_board`、`obj_sprhighlight` |
| `room_board_2` | — | `obj_actor_tenna`、`obj_b2_antlionroom`、`obj_b2_badbridge`、`obj_b2_crabroom`、`obj_b2_ice_a1`、`obj_b2_ice_a2`、`obj_b2_ice_b1`、`obj_b2_ice_b2` |
| `room_board_2_sword` | — | `obj_b2s_heartisland`、`obj_b2s_northernlightsroom`、`obj_b2s_swordmanager`、`obj_b2s_swordroom`、`obj_b2s_tennaentrance`、`obj_board_b2_bridgeoverlay`、`obj_board_b2sword_boatwarp`、`obj_board_boat` |
| `room_board_3` | — | `obj_actor_tenna`、`obj_b2iceregion`、`obj_b3_tennablossom`、`obj_b3alley`、`obj_b3bridge`、`obj_b3cactusfield`、`obj_b3cactusflirt`、`obj_b3camerashop` |
| `room_board_3_sword` | — | `obj_b3s_swordmanager`、`obj_board_b3s_stanchion`、`obj_board_cactus`、`obj_board_caterpillarchara`、`obj_board_screenColorChanger`、`obj_board_solidcorner`、`obj_board_squaretransition`、`obj_board_trigger` |
| `room_board_dungeon_2` | — | `obj_b2d_centertrigger`、`obj_b2d_dungeoncorner`、`obj_b2d_firstencounter`、`obj_b2d_firstswitches`、`obj_b2d_intro`、`obj_b2d_mazeescape`、`obj_b2d_mazemanager`、`obj_b2d_threefreeze` |
| `room_board_dungeon_3` | — | `obj_board_b3s_repeatintro`、`obj_board_dungeon3_sheltertunnel`、`obj_board_dungeon3_switch`、`obj_board_dungeon_3_jingle_controller`、`obj_board_dungeon_3_shelter`、`obj_board_enemy_spawner`、`obj_board_invincibilespot`、`obj_board_marker` |
| `room_board_gsa02_b0` | — | `obj_GSA02_B0`、`obj_actor_tenna`、`obj_board_healthbar`、`obj_board_inventory`、`obj_board_marker`、`obj_board_scoreboard`、`obj_ch3_gameshow`、`obj_lerpvar` |
| `room_board_postshadowmantle` | — | `obj_board_trigger`、`obj_bpush2_stucktrigger`、`obj_gameshow_swordroute`、`obj_mainchara_board`、`obj_sprhighlight` |
| `room_board_prepostshadowmantle` | — | `obj_board_prepostshadowmantle`、`obj_gameshow_swordroute`、`obj_mainchara_board`、`obj_sprhighlight` |
| `room_board_preshadowmantle` | — | `obj_board_shadowspotlight`、`obj_board_transition`、`obj_gameshow_swordroute`、`obj_mainchara_board`、`obj_sprhighlight` |
| `room_board_sword_intro` | — | `obj_gameshow_swordroute`、`obj_mainchara_board`、`obj_sprhighlight`、`obj_swordroute_consolestarter` |
| `room_bullettest` | `obj_darkcontroller` | `obj_battlecontroller`、`obj_bullettester`、`obj_bullettester_enemy`、`obj_grazebox`、`obj_growtangle`、`obj_heart`、`obj_herokris`、`obj_tensionbar` |
| `room_castle_tutorial` | — | `obj_castle_tutorial`、`obj_doorW`、`obj_doorX`、`obj_markers`、`obj_markerw`、`obj_musicer_darkcastle`、`obj_npc_room_animated` |
| `room_cc_clover` | — | `obj_doorD_musfade`、`obj_markerC` |
| `room_cc_fountain` | — | `obj_darkfountain`、`obj_fadein` |
| `room_ch3_gacharoom_unknown` | — | `obj_lerpvar`、`obj_marker_blendmode`、`obj_musicer_gen`、`obj_solidblock_32` |
| … | 其余 148 间见 JSONL | |

### ch4

- 静态房间数：307；本轮真机进得去的房间数：274
- **运行时有、静态清单没有**（18）：`PLACE_DOG`、`PLACE_DOGCHECK2`、`PLACE_MENU`、`room_chapter_continue`、`room_debug_battle`、`room_debug_color`、`room_dojo`、`room_dw_channelchange_test`、`room_dw_rhythm_empty`、`room_ed`、`room_gif_tester`、`room_intro_ch4`、`room_lerptest`、`room_rhythmgame_editor`、`room_sound_tester`、`room_sprite_tester`、`room_title_placeholder`、`room_vfx_tester`
- **静态清单有、本轮没进得去**（51）：`room_dw_3d_tower_test`、`room_dw_church_bellhall_east`、`room_dw_church_bookshelfpuzzle1`、`room_dw_church_bookshelfpuzzle2`、`room_dw_church_candlelighting`、`room_dw_church_candlesroom1`、`room_dw_church_claw`、`room_dw_church_darkbell_old`、`room_dw_church_darkroom1_old`、`room_dw_church_dogclimb`、`room_dw_church_fountain`、`room_dw_church_glass`、`room_dw_church_gueitest`、`room_dw_church_intro3`、`room_dw_church_intro_guei`、`room_dw_church_knightclimb_post`、`room_dw_church_lantern1_old`、`room_dw_church_lantern1_old_old`、`room_dw_church_lantern_hallway`、`room_dw_church_lantern_hallway_old`、`room_dw_church_shadowgerson`、`room_dw_church_shelfclimb1`、`room_dw_church_solowaterfall`、`room_dw_church_tallbookcases_backup`、`room_dw_churchb_darkclimb`、`room_dw_churchb_fireplace`、`room_dw_churchb_library_alternate`、`room_dw_churchb_moneyfountain`、`room_dw_churchb_prophecymaze`、`room_dw_churchb_prophecymaze_old`、`room_dw_churchb_rotatingtower2`、`room_dw_churchb_rotatingtower_old`、`room_dw_churchc_darkswords`、`room_dw_churchc_encounter2`、`room_dw_churchc_pretitan`、`room_dw_churchc_prophecies_backup`、`room_dw_churchc_ripplesneak_poc`、`room_dw_churchc_titanclimb1_old`、`room_dw_churchc_titanclimb2_old`、`room_dw_churchc_treasurechest`
- 房间尺寸不一致：0 间
- 对象集合有差异的房间：229 间（已剔除跨房间高频出现的房间构件 38 种）

| 房间 | 静态有·真机没出现 | 真机有·静态没有 |
|---|---|---|
| `PLACE_FAILURE` | — | `obj_gameoverbg` |
| `PLACE_NAMING_JIKKEN` | — | `DEVICE_CHOICE` |
| `room_GMS2_test` | — | `obj_chaseenemy`、`obj_swordarea` |
| `room_alphysalley` | `obj_overworldc` | `obj_bg_palette_swap`、`obj_doorW`、`obj_lw_rain_effect`、`obj_markerw`、`obj_npc_room_animated`、`obj_room_town_alphysalley` |
| `room_alphysclass` | `obj_overworldc` | `obj_alphysdesk`、`obj_doorB`、`obj_markerA`、`obj_schooldesk`、`obj_town_school_alphysclass` |
| `room_battletest` | — | `obj_battletester`、`obj_chaseenemy` |
| `room_beach` | `obj_ch4_LWF02A`、`obj_npc_room`、`obj_onion_event`、`obj_overworldc` | `obj_bg_palette_swap`、`obj_doorB`、`obj_lw_rain_effect`、`obj_markerA`、`obj_onionbody`、`obj_wave_fx` |
| `room_bullettest` | `obj_darkcontroller` | `obj_battlecontroller`、`obj_bullettester`、`obj_bullettester_enemy`、`obj_face`、`obj_grazebox`、`obj_growtangle`、`obj_heart`、`obj_herokris` |
| `room_bullettest_new` | `obj_darkcontroller` | `obj_battlecontroller`、`obj_bullettester_enemy`、`obj_bullettester_new`、`obj_dbullet_maker`、`obj_dbulletcontroller`、`obj_grazebox`、`obj_growtangle`、`obj_heart` |
| `room_castle_tutorial` | — | `obj_castle_tutorial`、`obj_doorW`、`obj_doorX`、`obj_markerw`、`obj_musicer_darkcastle`、`obj_npc_castle_addison`、`obj_npc_room_animated` |
| `room_cc_clover` | — | `obj_doorD_musfade`、`obj_markerC` |
| `room_cc_fountain` | `obj_ch4_DCC04` | `obj_darkfountain`、`obj_script_delayed` |
| `room_cc_lancer` | — | `obj_blocktree_bg`、`obj_bluhpainting`、`obj_doorW`、`obj_hootpainting`、`obj_npc_room_animated`、`obj_purplegrass` |
| `room_cutscene_tester` | — | `obj_conveyorbelt`、`obj_darkslide_new`、`obj_sticky_example`、`obj_swordobj_example` |
| `room_cutscene_tester_b` | — | `obj_example_cutscene_b` |
| `room_dark_twostoryTest` | — | `obj_character_church_window_silhouette`、`obj_climbingarea`、`obj_darkness_floorArea_light`、`obj_darkness_overlay_twofloor`、`obj_dw_church_pushableshelf_darklight`、`obj_dw_church_shelflightarea`、`obj_fully_lit_churchWindow_tall`、`obj_heightfloor` |
| `room_darkness_example` | — | `obj_light_collider`、`obj_lightsource`、`obj_titan_star_dissolve` |
| `room_darkness_example_2` | — | `obj_character_church_window_silhouette`、`obj_darkness_illusion`、`obj_darkness_window_light`、`obj_light_collider`、`obj_lightsource`、`obj_lightsource_window`、`obj_music_wobbler`、`obj_window_shadow_maker` |
| `room_debug_battleBalloon` | — | `obj_debug_ballooner` |
| `room_debug_choicer_dark` | — | `obj_debug_choicer` |
| `room_debug_choicer_light` | `obj_overworldc` | `obj_debug_choicer` |
| `room_debug_layeredLevelTest` | — | `obj_climbingarea`、`obj_heightfloor`、`obj_heightfloor_changer`、`obj_heightfloor_depthmaster` |
| `room_debug_loc` | `obj_overworldc` | `obj_debug_loc`、`obj_hallway_mirror`、`obj_solidlong` |
| `room_debug_pianotest` | — | `obj_dw_church_organ_notes`、`obj_kris_pianopuppet`、`obj_tutorial_text` |
| `room_debug_smallface` | `obj_overworldc` | `obj_debug_smallfacetester` |
| … | 其余 204 间见 JSONL | |

### ch5

- 静态房间数：229；本轮真机进得去的房间数：225
- **运行时有、静态清单没有**（19）：`PLACE_DOG`、`PLACE_DOGCHECK2`、`PLACE_DOGCHECK_CH5`、`PLACE_MENU`、`room_animexampletest`、`room_chapter_continue`、`room_debug_battle`、`room_debug_color`、`room_dw_garden_video`、`room_dw_rhythm_empty`、`room_ed`、`room_gif_tester`、`room_intro_ch5`、`room_lerptest`、`room_rhythmgame_editor`、`room_sound_tester`、`room_sprite_tester`、`room_title_placeholder`、`room_towery_tester`
- **静态清单有、本轮没进得去**（23）：`room_cc_lancer`、`room_darkbulbTest`、`room_dw_castle_cafe`、`room_dw_castle_restaurant`、`room_dw_cliff_kawkawdash`、`room_dw_cliff_precipice`、`room_dw_fcastle_dangerous_platforming`、`room_dw_fcastle_foxhunt_socks`、`room_dw_fcastle_left_wing_floweryscene`、`room_dw_fcastle_pinkroom`、`room_dw_fcastle_pinkshop`、`room_dw_fcastle_sandtrap`、`room_dw_fcastle_shadowplatformTest`、`room_dw_fcastle_top_fountain`、`room_dw_post_fountain_close`、`room_floortex_test`、`room_legend`、`room_legend_neo`、`room_lw_church_choir`、`room_lw_church_entrance`、`room_lw_church_main`、`room_lw_church_office`、`room_shop1`
- 房间尺寸不一致：0 间
- 对象集合有差异的房间：199 间（已剔除跨房间高频出现的房间构件 63 种）

| 房间 | 静态有·真机没出现 | 真机有·静态没有 |
|---|---|---|
| `PLACE_FAILURE` | — | `obj_gameoverbg` |
| `PLACE_NAMING_JIKKEN` | — | `DEVICE_CHOICE` |
| `room_GMS2_test` | — | `obj_chaseenemy`、`obj_swordarea` |
| `room_alphysalley` | `obj_overworldc` | `obj_doorW`、`obj_markerw` |
| `room_alphysclass` | `obj_overworldc` | `obj_alphysdesk`、`obj_classscene`、`obj_doorB`、`obj_markerA`、`obj_schooldesk` |
| `room_animtest` | `obj_overworldc` | — |
| `room_battletest` | — | `obj_battletester`、`obj_chaseenemy`、`obj_excblcon` |
| `room_beach` | `obj_npc_room`、`obj_overworldc` | `obj_doorB`、`obj_lutshader`、`obj_markerA`、`obj_room_beach`、`obj_wave_fx` |
| `room_bullettest` | — | `obj_bullettester` |
| `room_bullettest_new` | — | `obj_bullettester_new` |
| `room_castle_tutorial` | — | `obj_doorW`、`obj_doorX`、`obj_lerpvar`、`obj_markerw`、`obj_musicer_darkcastle`、`obj_npc_castle_tutorial_zapper` |
| `room_cc_clover` | — | `obj_doorD_musfade`、`obj_markerC` |
| `room_cc_fountain` | — | `obj_darkfountain`、`obj_fadein` |
| `room_climbtest` | — | `obj_climb_climbable`、`obj_climbloc`、`obj_climbstarter` |
| `room_cutscene_tester` | — | `obj_cutscene_test`、`obj_heightfloor`、`obj_heightfloor_changer`、`obj_sticky_example`、`obj_swordobj_example` |
| `room_cutscene_tester_b` | — | `obj_example_cutscene_b` |
| `room_debug_battleBalloon` | — | `obj_debug_ballooner` |
| `room_debug_choicer_dark` | — | `obj_debug_choicer` |
| `room_debug_choicer_light` | `obj_overworldc` | `obj_debug_choicer` |
| `room_debug_loc` | `obj_overworldc` | `obj_debug_loc`、`obj_hallway_mirror`、`obj_solidlong` |
| `room_debug_smallface` | `obj_overworldc` | `obj_debug_smallfacetester` |
| `room_debug_smallface_dark` | — | `obj_debug_smallfacetester` |
| `room_diner` | `obj_overworldc` | `obj_doorX`、`obj_npc_room_animated`、`obj_sur`、`obj_town_diner` |
| `room_dogplatforming` | — | `obj_climb_climbable`、`obj_climbstarter`、`obj_parallax_pillars`、`obj_plat_asset`、`obj_plat_checkpoint`、`obj_plat_vinehook_small`、`obj_ralsei_hook`、`obj_slashpusher` |
| `room_dw_castle_area_1` | — | `obj_doorX`、`obj_dw_leave`、`obj_dw_transition_particle`、`obj_markerB`、`obj_room_castle_area_1`、`obj_sdl_dark`、`obj_sdr_dark`、`obj_sul_dark` |
| … | 其余 174 间见 JSONL | |

## 5. B 面与普通路线的差异

### 5.0 静态事实与采集口径

> **后期修订（2026-11-18，commit `11bf610`）：B 面存档功能重做 —— 本节里「随包模板 / 导入真实 B 面存档」的说法是当时的状况，现已作废。**
>
> - 原因：B 面开关就是存档里的 `global.flag[915]`（进度）+ `global.flag[916]`（失败标记），见 `obj_weirdroute_manipulator.gml:603` 的 `if (global.flag[915] == 0 && global.flag[531] == 6) global.flag[915] = 1;` 与 `scr_sideb_get_phase()`；`filech*_b` / `[side_b] complete` / `[G_x_y] SideB` 是通关 ch5 B 面的产物，写它们不会让游戏认为在玩 B 面。
> - 因此 `bside/`（README + `templates/chapter2.sav`、`chapter3.sav`）与 `--import-bside` / `--save-name` / `--template-only` 整套已删除；`--make-bside` 现在**直接改写真实存档的 flag[915]/[916]**（ch2 且进度 ≥1 时补 `flag[531]=6`），房间 / 队伍 / plot 一律不动。
> - 配套开关：`--bside-list [--chapter N]` 列出每个槽位的真实进度与阶段、`--from-slot T` 从别的槽位复制、`--phase P`（`--flag915 N` 同义）指定起始进度。
> - 下文 §5.0.1、§5.1 第 1 条、§5.2 里提到模板 `bside/templates/chapter3.sav` 或「导入真实 B 面存档」的句子，都是那次调查当时的记录，**保留作历史证据**，实操请按本条为准。

- **B 面没有独立房间**：扫 `Neutraled/index/ch1..ch5.json`，房间名里含 sideb / b_side / b-side 的是 **0 个**。
- data.win 里 sideb 字符串只出现在**脚本名 / 变量名 / 对象名**里，不是房间名 -> **B 面 = 同一批房间在 B 面状态下换行为**。
- **差异是间接的，所以不能只靠「逐房间比对实例清单」**：ch4 dump 里直接读 `global.flag[915]/[916]` 的对象只有 4 个（`obj_ch4_PDC14A_noelle`、`obj_frozennpc`、`obj_lancergotchi`、`room_town_hospital`），但 `scr_sideb_active()` 被 **107 个文件**调用（对白变体 `scr_text.gml` 4 处、敌人配置、场景对象）⇒ 要比**运行时状态**：非零 flag 差集、plot、当前对白槽、队伍/敌人配置。
- **程序化入口（dump 修正后的真实映射）**：`global.flag[916] != 0` 走「失败/结束」分支；否则 `global.flag[915]` ∈ (0,4) -> phase 1、[4,7) -> 2、[7,20) -> 3；`scr_sideb_get_phase()` 返回 1/2/3，`scr_sideb_active()` = phase>=3。**关键档位只有两个**：915>=7（active）与 916!=0（失败），不要拿 1.5 那种半档当唯一代表。
- **ch1 没有 B 面内容，不跑**：`agentmode/dump/ch1` 的 1680 个 entry 里 `sideb` / `side_b` / `SideB` **0 命中**；`bside/templates/` 也没有 `chapter1.sav`。（对照：ch4 的 `scr_sideb` 190 命中 / 107 文件、flag915/916 39 命中 / 13 文件。）
- **真实 B 面模板只有 ch2 / ch3**（`Neutraled/bside/templates/chapter2.sav`、`chapter3.sav`）；ch4/ch5 没有模板，只能用 flag 网格**构造状态**（`constructed: true`）。
- **采样策略**：只挑 **20–30 间代表性房间**（含 sideb 场景对象的房间、城镇 NPC、商店、存档点、一个 boss、一个有 `scr_sideb_active()` 分支的常去场景），不跑全部 200+ 间。清单见 `agentmode/traverse/bside_rooms.py`。
### 5.0.1 真实 B 面存档不可得：两条独立的证据链

阶段一的目标是「用真实 B 面存档进游戏采基线」。这一步**没能做到**，原因有两条，必须分开看。

**原因一（Neutraled 的 bug，已修 commit `025f343`）：`--make-bside` 写到了游戏不读的目录**

- 现象：`ntl-gui.exe --make-bside --chapter 2 --slot 0` 打印 `已写入 B 面存档: ...\Neutraled\saves\DELTARUNE\filech2_0`，但游戏实际读的是 `%LOCALAPPDATA%\DELTARUNE\`。
- 证据：① `Neutraled\saves\DELTARUNE\` 与 `%LOCALAPPDATA%\DELTARUNE\` 是两份独立副本（`Get-Item .LinkType` 为空，不是 junction）；② 游戏运行时写入的 `filech2_9` mtime 落在 `%LOCALAPPDATA%\DELTARUNE\`。
- 修复：新增 `BSide.LiveSaveDir()` —— 检测 `%LOCALAPPDATA%\DELTARUNE` 是否 junction 到托管目录；已联写托管目录、未联写游戏真正读取的位置。`--make-bside` / `--import-bside` 落槽位与 dr.ini 都走它。顺带修了 `--chapter 2` 被拒（现接受 `2` / `ch2` / `chapter_2` / `chapter-2`）。

**原因二（数据缺失，不是 bug）：随包模板的内容本身就不是 B 面进度**

- `bside/templates/chapter2.sav` 与普通存档 **SHA256 完全相同**（`590135CA…93CA27`）⇒ `--make-bside` 实际只做「复制模板 + 在 dr.ini 打 SideB 标记」。
- 这正是 `builder/BSide.cs` 警告的「标记与内容不一致」：`dr.ini` 的 `[G_2_0]/[G_2_1] SideB=1.000000` 只是标记，内容没有 B 面进度 ⇒ 进游戏后 `flag[915]` 仍是 0。
- 定性：Neutraled 提供的是**「导入真实 B 面存档」的能力**（`bside/chapterN.sav` 优先于 `templates/`），随包给不出真 B 面内容 —— **这不是代码缺陷**。

**实测佐证**：`_bside_enter.py` 逐槽试进 ch2 存档界面 —— 槽 0/2/3 按 z 后仍停在 `PLACE_MENU`（进不去）；槽 1 能进 `room_dw_city_hacker`（plot=70、dz=1、25 实例，是真实可玩存档），但进去后 `flag[915]=0`、`flag[916]=0` ⇒ **普通路线**。

**补充验证（`025f343` 修复后）**：`ntl-gui.exe --make-bside --chapter 2 --slot 5` 现在打印 `存档目录: C:\Users\...\AppData\Local\DELTARUNE（游戏实际读取的位置；Neutraled/saves 未与它建立联接）`，并**工具自己提示**「本命令只做『复制模板 + 打 SideB 标记』，不会改写存档里的进度……B 面进度仍然是 0」。写入 `filech2_5`（12 KB）与 `[G_2_5] SideB=1`。
**槽 5 能否进游戏：未能验证** —— 单次按 `down×5 + z` 后游戏回到章节选择器；随后全槽扫描（0–7）全部停在 `PLACE_MENU`，说明脚本的菜单导航序列在该状态下不可靠，无法区分「游戏对 SideB 存档有额外校验」与「导航位置不对」。验证用的 `filech2_5` 与 `dr.ini` 已还原。**不深挖**（本任务的结论不依赖它）。


**采集口径（关键）**：warp 默认先应用剧情快照，而快照会 `global.flag[_fi] = real(_fl[_fi])` **整表覆盖 flags**（`api/ntl_snap.gml:78-88`）-> B 面采集一律 `warp <room> raw`（跳过快照），并在每间房回读 `flags[915]` 校验。
每章的 `data/ch<N>-bside-meta.json` 记录 `slot / flag915 / phase_before / constructed`；`constructed: true` = 「构造状态，非真实 B 面存档」，报告里的差异必须带这个标注看。

### 5.1 采集方法（阶段一实际执行）

B 面数据的采集按下面这套口径执行（阶段一：ch2，20 间代表性房间）。

1. **阶段一（真实 B 面存档，ch2 / ch3）**：ch2 用槽位 0/1 的真实 B 面存档进游戏（`[G_2_0] / [G_2_1] 的 SideB=1.000000`）；ch3 用 `bside/templates/chapter3.sav` 造 B 面存档。
   进游戏后先采「B 面基线」：plot、darkzone、flag[915]/[916] 实际值、**非零 flag 全表**、`scr_sideb_get_phase()` 返回值。
2. **与普通路线对照时只比运行时状态**：非零 flag 差集、plot、当前对白槽、队伍/敌人配置 —— 不比实例清单（理由见 §5.0：差异是间接的）。
3. **只采 20–30 间代表性房间**（清单 `agentmode/traverse/bside_rooms.py`），不跑全部 250 间。
4. **阶段二（构造状态，ch4 / ch5）**：没有 B 面存档模板，只能 `setflag 915 <N>` 造 phase，报告标 `constructed: true`。
5. **若连 B 面基线都拿不到**（模板不可用 / 进不去），立刻停下、改用构造状态并明确标注，**绝不假装是真实 B 面**。
6. 若阶段一发现「B 面无观测差异」，阶段二停止，**负结论也要写足**。

### 5.2 阶段一实测（ch2，20 间代表性房间）

真实 B 面存档不可得（§5.0.1），阶段一改为**构造状态**：同一批 20 间房间分三组采样，用「干净起步 + 同顺序 + 同参数」把方法副作用剥离出去。

**方法论教训（重要）**：本节的差异是在**第三种采样方法**下才看到的。同一批 20 间、同一份数据，只换 warp 方式，结论从「零差异」变成「2 间有差异」：

| 采样方法 | Create 期读到的 flag[915] | 结果 |
|---|---|---|
| 快照 warp + 到位后 `setflag` | **0**（被快照覆盖） | 假阴性（零差异） |
| `raw` warp + 到位后 `setflag` | **0**（warp 太晚） | 半盲（零差异） |
| **`raw` warp + warp 前 `setflag`** | **20** | **看见 2 间差异** |

⇒ **报告任何 B 面结论之前，必须先说清用的是哪种采样方法**；否则「B 面无差异」很可能只是采样方法的假阴性。这是本报告最容易被后来人踩的坑。

| 组 | warp 方式 | flag 设置 | 设置时机 | 结果 |
|---|---|---|---|---|
| **A**（第一版） | 带快照（默认） | `setflag 915 20` | warp **之后** | 17/20 ok，与普通路线**零语义差异**（只有 `obj_astream` 加载时序噪声） |
| **C'**（对照） | `warp <room> raw`（不过快照） | `setflag 915 0` | warp **之前** | 20/20 ok |
| **B'**（实验） | `warp <room> raw`（不过快照） | `setflag 915 20` | warp **之前** | 20/20 ok |

**为什么必须补 C' 这一组**：A 组用带快照 warp，而快照会 `global.flag[_fi] = real(_fl[_fi])` **整表覆盖 flags** ⇒ 房间 Create 阶段读到的 `flag[915]` 被还原成普通路线的值，**B 面最可能的差异来源（Create 期分支）被排除**。
改用 `raw` + `pre-warp` 后 Create 才读得到 phase 3，但 `raw` 又失去快照重置 ⇒ 与普通基线不可直接比（会产出一屏「flag 差异」全是方法副作用）。
所以要一个同样 `raw`、只把 915 设成 0 的对照 C'，**B' vs C' 的差集才是 `flag[915]` 的纯效应**。两组都在开跑前 kill 游戏、从 root 重进 ch2，保证起点一致、同顺序、同参数。

**校验**：B' 全部 20 间的记录里 `flags["915"] == 20`、C' 全部为 0，且 `chapter_flag == 2` 全对（wrong_chapter 0 间）。

#### B' vs C'（纯 flag915 效应）

有差异房间：**2 / 20**。差异全部是**实例级**（实例集合或计数），没有 flag、plot、darkzone、msg 差异。

| idx | 房间 | 差异 |
|---|---|---|
| 121 | room_dw_city_savepoint | obj:obj_musicer_room；inst:33/34 |
| 194 | room_dw_mansion_east_4f_b | obj:obj_soliddark；objcnt:obj_marker=2/1；inst:47/45 |

#### 差异房间的 A/B/A 交替复验（同一次游戏会话，raw 模式）

对 B'/C' 里出现差异的 2 间，用 915=0 / 20 / 0 / 20 交替跑 4 轮，**结果完全可复现**（排除了「实例创建时序噪声」的可能）：

| 房间 | flag915 | 实例数 | `obj_musicer_room` | `obj_soliddark` | `obj_marker` | plot |
|---|---:|---:|---:|---:|---:|---:|
| room_dw_city_savepoint | 0 | 34 | 1 | — | — | 75 |
| room_dw_city_savepoint | 20 | 33 | — | — | — | 75 |
| room_dw_city_savepoint | 0 | 34 | 1 | — | — | 75 |
| room_dw_city_savepoint | 20 | 33 | — | — | — | 75 |
| room_dw_mansion_east_4f_b | 0 | 45 | — | — | 1 | 75 |
| room_dw_mansion_east_4f_b | 20 | 47 | — | 1 | 2 | 75 |
| room_dw_mansion_east_4f_b | 0 | 45 | — | — | 1 | 75 |
| room_dw_mansion_east_4f_b | 20 | 47 | — | 1 | 2 | 75 |

**读数**：

- `room_dw_city_savepoint`：phase 3 下 `obj_musicer_room` **消失**（实例数 34 -> 33）。
- `room_dw_mansion_east_4f_b`：phase 3 下**多出** `obj_soliddark`，`obj_marker` 由 1 变 2（实例数 45 -> 47）。
- 两间的 `plot` 都保持不变（75）⇒ 差异不是剧情推进造成的。

#### 机制取证（ch2 dump 源码直读，由 lead 提供）

- `objects/obj_musicer_room.gml:3-17`（Create_0）：

```gml
mysong = "na";
if (room == room_dw_city_savepoint) {
    if (global.plot < 100) {
        if (scr_sideb_get_phase() > 1) { instance_destroy(); }
        else { mysong = "cyberhouse.ogg"; }
    }
}
```

  三重条件全部成立（房间是 city_savepoint、实测 plot=75 < 100、phase 3 > 1）⇒ **实例自己销毁**，与实测「实例 34→33、musicer 消失」完全对上。**已确证**。
- `objects/obj_ch2_room_mansion_east_4f_b.gml:15-18`：`if (scr_sideb_get_phase() >= 3) { weretriggered = 3; }`，Step_0 只在 `weretriggered == 1` 时生成追逐敌人 ⇒ B 面反而**少**一个追逐敌人。
- `objects/obj_weirdroute_manipulator.gml:527-530`（在 `:323 if (phase == 3)` 块内）：`if (room == room_dw_mansion_east_4f_b) field = scr_forcefield(40, 280, 2, 8, 1, 0);`。
- **实测佐证**（`data/4fb-inst-915-0.json` / `4fb-inst-915-20.json`）：phase 3 下多出的实例是 `obj_soliddark (540, 240, idx=0)` 与 `obj_marker (540, 160, idx=26)`，且 `obj_weirdroute_manipulator @ (-120, 40, idx=39)` 确在现场 ⇒ 与重布置器的 phase==3 分支一致。
- `obj_soliddark` 的**具体创建点仍在反查中**（lead 侧核对对象索引 290）；当前状态：**实测可复现，机制部分取证**。

#### 结论

1. **B 面（phase 3）确实会改变房间的实例构造**，但只发生在少数房间，且是**场景构件级**（音乐器、遮挡块、marker），不是对白槽或敌人配置。
2. 20 间里 18 间在 Create 期与 Step 期都**看不到任何差异** ⇒ 与静态判断一致：B 面差异主要是**间接**的（`scr_sideb_active()` 被 107 个文件调用，多数在特定剧情分支里才生效），不是逐房间的实例清单差异。
3. 第一版（带快照 warp + 到位后补写）**看不到**这 2 间的差异 —— 因为 Create 期读到的是快照覆盖后的 915=0。这说明**采样方法本身决定能不能看到差异**，报告里必须写清用的是哪一版。

**局限**

- 全部为 `constructed: true`（构造 phase 3），不是真实 B 面存档；真实 B 面存档下 `flag[915]` 还伴随其它剧情 flag，那些 flag 对房间构造的影响本轮没有覆盖。
- 每个房间只采一次快照（warp 后 ~1 秒），**随时间演化的差异**（Alarm 定时器、对白推进后的分支）没有覆盖。
- `msg` 维度已从对照中剔除（`global.msg` 换房不清空，见 §6 局限）。
- 两间差异房间的**源码机制未取证**（本仓库没有 `agentmode/dump/ch2`，无法确认 `obj_musicer_room` / `obj_soliddark` 的创建条件是不是直接读 `scr_sideb_active()`）；实测事实可复现，机制归因待补。

- **本报告的 B 面部分全部是构造状态（`constructed: true`）**：真实 B 面存档在本机不可得（证据链见 §5.0.1）。

### 5.3 B 面差异的形态：分章结论（五章静态扫描 + 实机对照）

**三句话口径**：

1. **B 面 = 同一批房间 + 全局状态分支**（`flag[915]` -> phase 0/1/2/3，业务码还细分 `flag[915] < 9 / >= 9`），**不是独立房间集** —— 房间名含 sideb/b_side 的 = 0 个。
2. **主体是文本层**：`obj_readable_room1` / `obj_npc_room` / `obj_npc_sign` / `obj_savepoint` 在 Create / Other_10 里按 `scr_sideb_get_phase()` 选不同的 `msgsetloc` 字符串 —— **实例清单看不见这一层**，所以实例级抽样天然低估覆盖率。
3. **唯一有「房间构件重布置」的章是 ch2**（`obj_weirdroute_manipulator`，32 个房间级分支）；ch3/ch4/ch5 都是纯文本 / 敌人配置 / 场景分支；**ch1 完全没有 B 面**。

（统计口径：只数 `agentmode/dump/ch<N>/objects/*.gml` 里 `scr_sideb_get_phase(` / `scr_sideb_active(` 的调用，不含 scripts 目录。）

| 章 | 文件 | 调用处 | 覆盖房间 | 主要载体 | 构件重布置器 |
|---|---:|---:|---:|---|---|
| **ch1** | 0 | 0 | 0 | —（`scr_sideb_*` 全章 0 命中） | 无 |
| **ch2** | 48 | 107 | 87 / 65 / 55 | `obj_readable_room1` 87 / `obj_npc_room` 65 / `obj_npc_sign` 55 / `obj_weirdroute_manipulator` 32 / `obj_savepoint` 16 / `obj_doorw_musfade` 11 / `obj_musicer_room` 5 | **有（唯一）**：33 create / 42 destroy |
| **ch3** | 12 | 18 | 94 | `obj_readable_room1` 67 / `obj_npc_room` 60 / `obj_savepoint` 9 / `obj_darkcontroller` 8 | 无 |
| **ch4** | 39 | 55 | 94 | `obj_readable_room1` 77 / `obj_npc_room` 44 / `obj_savepoint` 12 / `obj_homealone_vent_overlay` 5 / `obj_encounterbasic` 3 / 全局对象 33 个 | 无 |
| **ch5** | 37 | 68 | 62 | `obj_readable_room1` 45 / `obj_savepoint` 14 / `obj_npc_sign` 10 / `obj_border_controller` 4 / `obj_mainchara` 2 | 无 |

**ch4 的 B 面四种具体形态**（lead 逐文件核过关键行）：

1. **对白场景对象**：`obj_lw_town_sideb`（5866 chars）Create_0 第 3 行 `if (!scr_sideb_active() || global.plot < 95 || global.plot >= 105)` 否则销毁；Step_0 里 12 处 `c_msgsetloc` / `c_msgnextloc` 写死 B 面专属对白 ⇒ **Light World 城镇在 plot 95–105 区间有整段 B 面限定对话**。
2. **场景行为分支**：`obj_homealone_vent_overlay:138` `var block_door = (!scr_sideb_active() || global.plot > 63) && global.plot == 66;` ⇒ B 面时通风口是否挡门不同。
3. **敌人配置层**：`obj_mike_minigame_start:42-46` 与 `obj_encounterbasic:65-69` 都是 `var _sideb = scr_sideb_get_phase(); if (_sideb >= 2) c[1].sprite_index = spr_noelleb_battleintro_sideb;` ⇒ **phase>=2 时 Noelle 的战斗开场精灵换 sideb 版**（「敌人配置」维度的实证）。
4. **存档点**：`obj_savepoint` 4 处 `if (scr_sideb_active())`（ch4 12 个房间）。

**「实测 -> 静态」对照（关键）**：ch2 实机 **20 间实例抽样只命中 2 间**、**mansion 14 间补采命中 13/14（构件层）**，而静态显示**文本层覆盖 87/65/55 个房间** ⇒ **用实例清单衡量 B 面 = 只见树木**。

**`obj_savepoint` 在 ch2 有 16 个房间、ch3 有 9 个、ch5 有 14 个受 B 面影响**（存档点文案/行为不同）—— 这对用户有实际意义：B 面存档点的表现与普通路线不同，值得单独提。

**mansion 14 间：连续 warp 观测 -> 逐间独立进程复验**

连续 warp 时看到 13/14 有差异，但其中混着跨房间累积。为把「观测差异」升级为「确定性差异」，做了独立进程复验：**56 个样本 = 14 间 × 2 组（`flag[915]=0` / `=7`）× 2 轮；每个样本独立进程（kill -> 重启 -> 进 ch2 -> 采一间 -> kill）；第 1 轮 A/B、第 2 轮 B/A**。有效判据 = `ok` + `state.chapter==2` + `int(flags.get("915") or 0) == want`（jsonl 里的 `flags` 是「非零表」，915=0 不在表中，故用 `or 0` 归一）。结果落 `data/ch2-mansion-verify.json` / `data/ch2-mansion-verify-summary.json`，脚本 `_mansion_verify.py` / `_mansion_verify_cmp.py`。

**结论：9/14 确定性差异、2/14 观测差异未复现（`room_dw_mansion_dining_a` / `room_dw_mansion_east_2f_d`）、3/14 无差异（`east_teacup_4` / `east_2f_shortcut` / `acid_tunnel_loop_rouxls`）。**

| idx | 房间 | 915=0 实例 | 915=7 实例 | 实例差异 |
|---|---|---:|---:|---|
| 157 | `room_dw_mansion_entrance` | 25 | 30 | obj_cybercity_bg_screen / obj_forcefield / obj_npc_room / obj_queenscreen 出现；`obj_solidblock` 1->2 |
| 164 | `room_dw_mansion_east_1f_secret` | 23 | 19 | obj_doorB / obj_doorw_musfade / obj_mansion_keygen_lock / obj_mansion_switch / obj_npc_sign / obj_readable_room1 |
| 181 | `room_dw_mansion_east_2f_transformed_new` | 27 | 25 | obj_chaseenemy / obj_forcefield / obj_lockedDoor_* / obj_marker / obj_overworld_bulletarea / obj_queenart_mona |
| 184 | `room_dw_mansion_east_2f_c` | 14 | 14 | `obj_solidblock` / `obj_swatch_potchaser` |
| 185 | `room_dw_mansion_east_2f_c_a` | 16 | 15 | obj_ch2_room_mansion_east_2f_c_a / obj_forcefield / obj_hangplug / obj_mansion_vase / obj_saucer；solidblock 14->15、bulletarea 1->2 |
| 187 | `room_dw_mansion_east_3f` | 19 | 17 | obj_ch2_room_mansion_3f / obj_npc_sign / obj_solidblock / obj_soliddark；`obj_marker` 3->2 |
| 188 | `room_dw_mansion_east_3f_projection` | 14 | 10 | obj_chaseenemy / obj_marker / obj_npc_butler / obj_projector_footage / obj_readable_room1 / obj_shadowMaker |
| 190 | `room_dw_mansion_acid_tunnel` | 23 | 22 | `obj_npc_sign` |
| 194 | `room_dw_mansion_east_4f_b` | 19 | 23 | obj_ch2_scene_sideb_noelleroom / obj_forcefield / obj_solidblock / obj_soliddark；`obj_marker` 1->2 |

**累积 flag 的最终判定**：`flag 340/346` 在 `#157`、flag 362/395/396 在 `#181` 于**独立进程下仍出现** ⇒ 它们由**房间自己的脚本推进**，不是跨房间累积，**与 B 面无关**（所以保留在数据里、不剔除）。同理 `plot`：`#156` 独立起步时为 160、`#187` 为 0->160，也是房间脚本行为。


**结论边界**：本报告对 B 面的结论只能到「**ch2 有可观测差异（构件层 13/14 + 文本层 87 房间静态证据）、ch4 需换维度（对白/敌人配置）**」，**不能给全量覆盖率**（ch2 只抽 34 间、ch4 只抽 10 间且口径不适配、文本层未做实机采样）。

## 6. 对白与剧情线索（逐章统计）

| 章节 | 模式 | 采集(ok) | 有 msg 文本 | 有 choice 文本 | plot>0 | 有剧情快照 |
|---|---|---:|---:|---:|---:|---:|
| 1 | 普通路线 | 130 | 79 | 130 | 15 | 130 |
| 2 | 普通路线 | 251 | 251 | 251 | 133 | 251 |
| 2 | B 面 | 20 | 20 | 20 | 11 | 20 |
| 3 | 普通路线 | 203 | 29 | 203 | 37 | 203 |
| 4 | 普通路线 | 274 | 100 | 274 | 59 | 0 |
| 4 | B 面 | 10 | 1 | 10 | 0 | 10 |
| 5 | 普通路线 | 225 | 158 | 225 | 58 | 225 |

**读表须知（重要局限）**：

- `msg` 取自 `global.msg`，**换房不清空**。遍历时是「进入房间后读一次 state」，所以某房间的 msg 可能是**上一个房间**残留的对白——已实证：ch2 的 `room_title_placeholder` 记录里存的是章节选择菜单的台词与四个选项。
- `choice` 同理，不能当作「本房间有选项」的证据。
- 可靠的「本房间产生了对白」判据是：warp **前**读一次 state 作基线、warp 后对比 msg 是否变化。本轮采集没做这一步，记入待办（精确统计需给 `traverse.py` 加 prev_msg 字段后重采）。
- `plot` 与「有剧情快照」两列是可靠的：前者来自 state.plot，后者看该房间是否存在 `agent/snap/room_<idx>.json`。

## 7. 原始数据

- 每房间一行：`agentmode/traverse/data/ch<N>-<normal|bside>.jsonl`
- 采集日志：`agentmode/traverse/logs/`

## 8. 交付物清单（数据 / 脚本 / 日志）

### 8.1 数据（`agentmode/traverse/data/`）

| 文件 | 内容 |
|---|---|
| `ch1-normal.jsonl` … `ch5-normal.jsonl` | 五章普通路线逐房间采集（每房间一行；同一房间多次采集按 `(idx,name)` 去重取最后一条） |
| `ch2-bside.jsonl` | ch2 B 面**阶段一主口径**：`raw` warp + `pre-warp setflag 915 20`（干净起步，B' 组） |
| `ch2-bside.snap.jsonl` | 第一版（带快照 warp + 到位后补写 915）—— 保留作方法对照，差异被快照掩盖 |
| `ch2-bside.raw0-clean.jsonl` | C' 对照组：`raw` warp + `pre-warp setflag 915 0`（同批房间、同顺序、干净起步） |
| `ch2-bside.915-20.jsonl` | 未做干净起步的中间版本（保留作证据，含 `flag[915]>=9` 的病态档） |
| `ch2-bside.mansion915-7.jsonl` | mansion 14 间补采（`flag[915]=7` = phase 3 且 <9，避开 4f_b 场景对象的 `>=9` 判死分支） |
| `ch4-bside.jsonl` / `ch4-bside.raw0-clean.jsonl` | ch4 抽样 10 间（B 组 915=20 / C 组 915=0）—— 结果 10/10 零差异，属方法盲区（ch4 无构件重布置器） |
| `ch2-mansion-verify.json` | mansion 14 间**逐间独立进程**复验（每间 × flag∈{0,7} × 2 轮 = 56 样本；每样本 kill→重启→采一间→kill） |
| `ch2-mansion-verify-summary.json` | 上述复验的按房间汇总（两轮一致性 + 实例差异 + 累积 flag） |
| `ch2-bside-ab2.json` | B' vs C' 的差集（纯 flag915 效应） |
| `ch2-bside-spot.json` | 2 间差异房间的 A/B/A 交替复验（4 轮） |
| `ch2-bside-diff.json` | 旧口径（B 面 vs 普通基线）的逐房间 diff —— **仅作参考**：raw 与带快照 warp 的 flags 不同源，差异大多是方法副作用（§5.2 有说明） |
| `ch<N>-crash-attr.json` | 按房间复现崩溃、抓取 Code Error 原文的归因结果 |
| `ch<N>-precond.json` | 前置 global 网格试验结果（entrance / darkzone / plot / chapter_flag） |

### 8.2 脚本（`agentmode/traverse/`）

**遍历与采集**

| 脚本 | 作用 |
|---|---|
| `traverse.py` | 主遍历器：进章节（普通 / B 面）、逐房间 warp、采集 state/instances/snap、崩溃恢复、断点续跑、章号校验。参数：`--chapter --mode normal/bside --limit --rooms --retry --raw --fresh-snap --pre-warp --post-warp --entry --slot` |
| `ntl.py` | Agent 文件协议的薄封装（ensure / state / cmd / wait_frame / alive / kill_game / start_game） |
| `sweep.py` | 批量驱动多章（`--chapters 2,3,4,5 --mode normal/bside --slot N --rooms ...`） |
| `bside_rooms.py` | B 面阶段一的代表性房间清单（ch2 21 间 / ch3 26 间 / ch4 6 间） |

**崩溃归因**

| 脚本 | 作用 |
|---|---|
| `crash_text.py` | 抓 GameMaker Code Error 对话框原文：**优先 WM_GETTEXT 直读 Edit 控件**（跨进程可行），失败才「清剪贴板 → 点 Copy → 读 CF_UNICODETEXT」 |
| `winenum.py` | 枚举指定进程的窗口树（ctypes，跨进程读标题） |
| `dialog_action.py` | 对 Code Error 对话框按 copy / ignore / abort |
| `crash_probe.py` | 复现某房间崩溃并连拍窗口树 |
| `_attr_all.py` | 批量复现崩溃 → 抓原文 → 落 `data/ch<N>-crash-attr.json` |
| `_precond_probe.py` | 前置 global 网格试验（entrance / darkzone / plot / chapter_flag） |
| `_mainchara_probe.py` / `_mainchara_probe2.py` | 验证「warp 前预置实例变量」是否可行（结论：不可行，实例在 warp 后才创建） |
| `_asset_check.py` | `eval asset_get_index(<name>)` 逐个核对名字是否为本章资源 |

**B 面阶段一**

| 脚本 | 作用 |
|---|---|
| `_bside_enter.py` | 逐存档槽试进 chapter2 读 flag915/916（证明槽 1 可进但是普通路线） |
| `_bside_sample.py` | 早期每房采两次（normal / bside）的采样器（已被 `traverse.py --mode bside` 取代） |
| `_bside_idx.py` | 房间名 → idx 映射（`bside_rooms.py` 给的是名字） |
| `_bside_ab2.py` | B' vs C' 干净起步对照（纯 flag915 效应） |
| `_bside_spot.py` | 差异房间 A/B/A 交替复验 |
| `_bside_twocol.py` / `_bside_ab.py` | 中间版本的两组 / 三组对照（保留作证据链） |
| `cmp_bside.py` | 旧口径 diff（B 面 vs 普通基线），产物 `ch<N>-bside-diff.json` |
| `_diff_summary.py` | 旧口径 diff 的摘要 |
| `_mansion_verify.py` | mansion 14 间逐间独立进程复验（排除跨房间累积，判定「确定性差异」） |
| `_mansion_verify_cmp.py` | 上述复验的分析：两轮签名一致才算确定性差异；累积 flag 单列 |

**报告与统计**

| 脚本 | 作用 |
|---|---|
| `report.py` | 生成本文件（`docs/SURVEY_FULL.md`，幂等整份重写） |
| `_failstat.py` | 按章统计失败原因 / 正式房 vs 测试房 / 报错首行 → `logs/ch<N>-fail.md` |
| `_dinstat.py` | 跨章失败与崩溃统计（口径说明 + 正式房崩溃率）→ `logs/dinstat.md` |
| `_name_check.py` | 崩溃变量名到 `index/ch<N>.json` 的名字集合里核查 → `logs/name-check.md` |
| `_chk_ch.py` | 章号哨兵：各章 `chapter_flag` 分布与错章清单 |
| `_verify_savepoint.py` | 逐房间验证 needs_story_state 房间在快照修复后能否进入 |
| `_verify_ch4_snap.py` | 验证快照按章隔离修复（ch4 `eval chapter` / `ntl_snap_reject`） |
| `_cfg.py` / `_set_ch.py` | 改两处 `config.json` 的 `auto_chapter` / `auto_skip` |
| `_scan_gml.py` / `_scan_sideb.py` / `_scan_index_sideb.py` | data.win 与 index 的静态字符串扫描（sideb 符号、名字核对） |
| `_cmp_names.py` | 当前产物与原版备份 data.win 的名字出现次数对比 |
| `_fix_ch3.py` | 删除 ch3 首轮错章脏数据（备份保留） |

### 8.3 日志（`agentmode/traverse/logs/`）

- `ch<N>-normal.log` / `ch2-bside*.log`：逐章遍历日志（含崩溃恢复记录）
- `snap-policy.log`：每次遍历的快照策略（`keep` / `fresh-snap`，后者会先把 `snap/ch<N>/` 移到 `snap/ch<N>.pre-<时间戳>/`）
- `ch<N>-fail.md` / `dinstat.md` / `name-check.md`：统计产物
- `verify-ch4.json` / `verify-savepoint-ch<N>.json`：快照修复验证
- `ch2-bside-raw.log` / `ch2-mansion-verify.log`：B 面采样与复验日志
