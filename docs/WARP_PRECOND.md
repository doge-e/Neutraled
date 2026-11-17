# WARP_PRECOND —— warp 到各房间的「进入前置条件」调查

> 目的：warp 会跳过正常流程（前一个房间的 Create / Room Start / 过场 / 事件链），
> 于是有些房间一进去就弹 GameMaker `Code Error`。本文件记录**每个失败房间缺的是哪个前置条件**，
> 以及怎么自动把条件补上。由 `agentmode/traverse/_precond_probe.py` 探测，结论回填到 `docs/SURVEY_FULL.md` §3。

## 0. 一句话结论

崩溃不是随机的，而是**四类**（按 ch1–ch4 共 149+279+247+329 间实测归纳）。
**前三类是 warp 的固有限制（不是项目 bug），第四类是我们自己的 bug（已修）**：
1. **房间分支初始化没走到**：对象 `Create_0` 按 `room` / `global.entrance` / `global.flag` 分支赋值，warp 时分支条件不成立 ⇒ 变量从未赋值 ⇒ `Step_0`/`Draw_0` 第一帧读它 ⇒ `Variable obj_x.var(...) not set before reading it.`
   典型：`obj_flowershop_event.con`（entrance≠1）、`obj_savepoint.room_cc_throneroom`（跨章资源名）、`obj_mainchara.tower_shake_xoffset`（ch4，Draw 事件每帧都跑）。
2. **场景角色引用没建立**：`Create_0` 里把 `.su` / `.ra` / `.su_actor` 赋成指向某个演出角色实例的引用，warp 时那个实例根本不存在 ⇒ 第一帧 Step 读 ⇒ 同样是 `not set`，但根子是**缺实例**不是缺变量。
   典型：ch3 的 `obj_ch3_GSA02.ra` / `obj_ch3_GSB02.su_actor` / `obj_ch3_PTB04_shelter.su`，以及 `obj_ch3_gameshow` 的 `Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'`。
3. **实例引用写成非法对象索引**：某个变量被赋成 `-163040246`（恒定的魔数，不是随机值）⇒ `Unable to find instance for object index -163040246`。
4. **跨章快照污染（Neutraled 自身 bug，已修）**：剧情快照按 room 资源索引平铺保存在**跨章共享**的目录里，应用时又**无条件改写** `global.chapter` ⇒ ch4 warp 套用了 ch1/ch2 的快照，`global.chapter` 被改成 1/2，新房间的 `obj_mainchara.Create_0` 走 `if (global.chapter == 4)` 分支失败 ⇒ `tower_shake_xoffset` 从未赋值 ⇒ `Draw_0` 第一帧必崩。
   表现：ch4 「几乎每个正式房间都崩」（修复前正式房崩溃率 61.9%）。修复：快照目录按章隔离为 `snap/ch<N>/`、应用前校验章号（`api/ntl_snap.gml`，由 lead 改并强制重部署）；验证脚本 `_verify_ch4_snap.py`：`room_krishallway` / `room_torroom` / `room_krisroom` 三间全部 ok、`eval gml.get_global("chapter")` = 4。
   **推论（已部分验证）**：ch2 的 11 间 `obj_savepoint.room_cc_throneroom` 也同源 —— `_verify_savepoint.py --chapter 2` 实测 **10/11 间在 fresh-snap（无旧快照）下直接 ok**、`eval chapter` = 2、`ntl_snap_reject` = 0。

分类与「能不能自动补」的对应关系（报告 `docs/SURVEY_FULL.md` §2 原因码）：①多半可补（找到那个 global 就行）、②③基本补不了（要补实例/资源）⇒ 归 `needs_story_state` / `needs_instance`，不计入 bug。

**关键教训**：在把某个崩溃归成「原版死分支 / warp 固有限制」之前，先确认**快照状态是否干净**。ch4 的 `tower_shake_xoffset` 一度被归为「正常流程不可达分支」，实际是我们自己的快照污染 —— 判据是「同一房间用 `--fresh-snap`（移走该章所有旧快照）重跑是否还崩」，见 §2.1。

## 1. 已定位源码级根因

### room_flowershop_2f（#25，chapter1）

错误原文：

```
ERROR in action number 1 of Step Event0 for object obj_flowershop_event:
Variable obj_flowershop_event.con(100186, -2147483648) not set before reading it.
at gml_Object_obj_flowershop_event_Step_0
```

`obj_flowershop_event` 的 `Create_0` 只在两种情况下给 `con` 赋值：

| 分支 | 条件 | 赋值 |
|---|---|---|
| 花店一楼 | `room == 24` | `con = 1`（无条件） |
| 花店二楼 | `room == 25` **且** `global.entrance == 1` | `con = -1`；否则 `visible = 0` 且 **不赋值** |

而 `Step_0` 第一行就是 `if (con > 0 && con < 50)` ⇒
**warp 到 room 25 时若 `global.entrance != 1`，`con` 永远未定义，第一帧必崩**。

这不是「实例被销毁」，也不需要快照修复——只要在 warp **前**把 `global.entrance` 设成 1 即可：

```
exec gml.set_global("entrance", 1)
warp room_flowershop_2f
```

（`gml.set_global` 见 `api/ntl_call_host.gml:213-216`；控制台 `exec` 走 Lua，见 `api/ntl_console_exec.gml:80`。）

### room_castle_town（#55，chapter2）等 11 间：obj_savepoint / obj_castle_torch 的 ch1 房间名

错误原文：

```
ERROR in action number 1 of Create Event for object obj_savepoint:
Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0 (line -1)
```

**变量名本身就是线索**：`room_cc_throneroom` 与 `room_cc_1f`（`obj_castle_torch` 崩在它上面）**都是 chapter1 的房间**。
核对结果：`index/ch1.json` 含 `room_cc_throneroom`，`index/ch2.json` **不含**。
于是 ch2 的 `data.win` 里根本没有这个 room 资源，GML 代码里对它（或对它的动态引用）在编译后**退化成实例变量读取**，
`Create_0` 一走到该分支就抛 not set。

⇒ 这一类**不是「缺一个 global」**，任何 `setflag` / `set_global` 都救不回来。

**但不是 Neutraled 的裁切 bug**——已用逐字节对比证伪（lead 的 `cmp_vanilla.py`）：

| 章 | 当前产物 (B) | 原版备份 (B) | `room_cc_throneroom` | `room_cc_1f` |
|---|---:|---:|---:|---:|
| 1 | 17,107,020 | 13,072,876 | 1 / 1 | 1 / 1 |
| 2 | 71,374,854 | 66,949,110 | 1 / 1 | 1 / 1 |
| 3 | 140,372,946 | 126,284,402 | 1 / 1 | 1 / 1 |
| 4 | 137,083,726 | 132,041,918 | 1 / 1 | 1 / 1 |
| 5 | 170,854,924 | 165,423,612 | 0 / 0 | 1 / 1 |

两次数值完全相同 ⇒ 这些名字在**原版 data.win 里就已存在**。

准确机制：Neutraled 是在原版 data.win 上打补丁、**不重新编译 GML**。所以 ch2 的 `obj_savepoint_Create_0` 里，
`room_cc_throneroom` 在原版 ch2 编译时**就已经不是 room 资源**（否则会编译成常量），编译器把它当成了实例变量；
那段代码是**原版 ch2 的正常流程不可达分支**——只有沿剧情推进到特定节点才会走到，而 warp 绕过了那个节点。

⇒ 结论：这是 **「原版死分支 + warp 绕过前置」**，属 warp 操作方式的固有限制，不是游戏/Mod 的 bug。
报告里单列为 `needs_story_state`，不计入 crash/bug 口径。

验证方法（已排队，见 §2）：用 `_precond_probe.py` 对这几个房间做 global 网格（entrance / darkzone / plot / chapter_flag）；
若**全部组合都崩**，即证伪「缺 global」、确认「缺资源」。

11 间命中房间：`room_castle_town`(#55)、`room_dw_castle_area_2`(#61)、`room_dw_castle_area_2_transformed`(#62)、
`room_dw_cyber_intro_connector`(#75)、`room_dw_cyber_savepoint`(#78)、`room_dw_cyber_musical_shop`(#89)、
`room_dw_city_entrance`(#112)、`room_dw_city_savepoint`(#121)、`room_dw_city_postbaseball_1`(#133)、
`room_dw_mansion_lightner_hallway`(#152)、`room_dw_mansion_traffic_original`(#213)。
（`room_dw_ralsei_castle_front`(#63) 是 `obj_castle_torch.room_cc_1f` 的同类。）

### chapter3：Step Event 读未初始化的「场景引用」变量（27/28 间已定位）

ch3 正式房崩溃 28 间，其中 27 间拿到了 Code Error 原文（1 间 `room_CHEFS` 只有进程级失败）。错误形态高度一致：`Create_0` 里按前序场景分支给 `<对象>.<变量>` 赋值，warp 进来时分支没走到 ⇒ 变量从未赋值 ⇒ 第一帧 `Step_0` 读它 ⇒ **`Variable obj_x.var(...) not set before reading it.`**

| 房间 | idx | 对象 | 未定义变量 | 事件 |
|---|---:|---|---|---|
| `room_town_church` | 28 | `obj_ch3_PTB04_church` | `.su` | Step Event0 |
| `room_town_shelter` | 30 | `obj_ch3_PTB04_shelter` | `.su` | Step Event0 |
| `room_dw_castle_west_cliff` | 54 | `obj_ch3_PTB04_shelter` | `.su` | Step Event0 |
| `room_dw_castle_town` | 56 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_dw_ralsei_castle_front` | 57 | `obj_castle_torch` | `.room_cc_1f` | Create Event |
| `room_legend_neo` | 68 | `obj_legend_neo` | `.spr_cutscene_27_1` | Create Event |
| `room_gameover` | 71 | `obj_gameover_init` | —（实例装配失败） | Create Event |
| `room_dw_rhythm` | 96 | `obj_ch3_GSB02` | `.su_actor` | Step Event0 |
| `room_dw_couch_overworld_intro` | 98 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_dw_backstage` | 108 | `obj_ch3_GSD02` | `.ra` | Step Event0 |
| `room_dw_snow_zone` | 109 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_board_1` / `_intro` / `_2` / `_3` / `_3b` / `room_board_gsa02_b0` | 112,125,141,144,175,193 | `obj_ch3_gameshow` | —（`Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'`） | Step Event0 |
| `room_ch3_gameshowroom` | 131 | `obj_ch3_GSA02` | `.ra` | Step Event0 |
| `room_dw_green_room` | 135 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_dw_susiezilla` | 166 | `obj_ch3_GSC05` | `.su_actor` | Step Event0 |
| `room_dw_chef` | 169 | `obj_ch3_GSA04` | `.su` | Step Event0 |
| `room_dw_rhythm_empty` | 174 | `obj_room_rhythm_empty` | `.su` | Step Event0 |
| `room_dw_snow_zone_battle` | 190 | `obj_ch3_couch_video` | — | Other Event |
| `room_dw_tv_curtain` | 194 | `obj_mainchara` | `.scr_draw_battle_outline`（函数名被当变量） | Draw Event |
| `room_dw_teevie_susiezilla` | 201 | `obj_dw_teevie_susiezilla` | — | Step Event0 |

看点：`.su` / `.ra` / `.su_actor` 都是**指向场景角色实例的引用**（GSA02/GSA04/GSB02/GSC05/GSD02 这些「赛博世界演出对象」）；`.room_cc_throneroom` / `.room_cc_1f` / `.spr_cutscene_27_1` 则是**跨章资源名被编译器当变量**（见 §1.2）。`room_dw_tv_curtain` 更典型：`Variable <unknown_object>.scr_draw_battle_outline(...) not set` —— 连**函数名**都被当成变量读，说明那段代码在 warp 路径上根本不该被执行。

⇒ 这些房间**不是「缺一个 global」能救的**：要救得补「场景角色实例」或补「资源」，只能走正常流程进（`needs_story_state` / `needs_instance` 两档），或靠 api 层钩子在 Room Start 里补默认值。

### chapter4：`obj_mainchara.tower_shake_xoffset`（Draw Event，正式房 12 间）

ch4 到目前为止的正式房崩溃**几乎全是同一个**：

```
ERROR in
action number 1
of  Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
```

- 命中房间（正式房）：`room_krishallway`(#16)、`room_torroom`(#17)、`room_torhouse`(#18)、`room_torbathroom`(#19)、`room_town_krisyard`(#20)、`room_town_northwest`(#21) …；另有 test/debug 房同样崩（`room_battletest`、`room_cutscene_tester(_b)`、`room_GMS2_test`、`room_debug_battle`、`room_debug_loc`）。
- 机制：`obj_mainchara` 的 `Draw_0` 读 `tower_shake_xoffset`，该变量本应在某个「tower/演出」流程里赋值；warp 直接进普通房间时从未赋值，而 **Draw 事件每帧都跑** ⇒ 第一帧就崩。
- **warp 前预置不可行（已实测证伪）**：在 `room_title_placeholder` 里 `eval gml.inst_first("obj_mainchara")` 返回 **-4（noone）** —— 该房间没有 mainchara 实例；`spawn` 只能建在**当前**房间，GameMaker 换房会销毁所有非 persistent 实例 ⇒「先 spawn 再 warp」活不过换房。实测链：warp `room_cutscene_tester` 后 `state.stamp` **138 秒不动**、frame 冻结在 430、进程卡在 Code Error 对话框 ⇒ 真崩溃。
- 解决路径：只能由 **api 层 Room Start / Begin Step 钩子**在实例创建后、Draw 之前补默认值（只补「变量不存在」的实例，正常玩家路径 Create 已赋值，不会被覆盖）。

## 2. 自动推导法

`_precond_probe.py` 对每个失败房间依次尝试：

| 试验 | 动作 |
|---|---|
| 基线 | 不设任何全局，直接 warp（复现） |
| entrance=0/1/2/3 | `exec gml.set_global("entrance", N)` 后再 warp |
| darkzone=0/1/2/3 | `exec gml.set_global("darkzone", N)` 后再 warp |
| plot=0/1/2/3 | `exec gml.set_global("plot", N)` 后再 warp |
| chapter_flag=0/1 | `exec gml.set_global("chapter_flag", N)` 后再 warp |

一次只改一个全局（不搞组合爆炸）；`--from-data` 可直接从遍历数据里取失败房间。

「warp 后 2.2 秒仍在同一房间号、进程存活、无 Code Error 对话框」即判定该前置可行。
结论落 `agentmode/traverse/data/ch<N>-precond.json`。

### 2.1 判据：先排除快照污染，再谈「原版死分支」

见 §0 第 4 类。流程：

1. 用 `traverse.py --chapter N --mode normal --fresh-snap`（或 `_verify_savepoint.py --chapter N --fresh-snap`）重跑。
   `--fresh-snap` 会把 `agent/snap/ch<N>/` 整个改名移走（移到 `ch<N>.pre-<时间戳>`，**不删除**），
   于是每间房在本轮的**第一次** warp 都是「裸跳」—— 没有旧快照可套用，tick 之后会重新生成干净快照。
2. 重跑后不崩了 ⇒ 之前的崩溃是**快照污染**（我们自己的 bug），不是原版问题。
3. 仍崩、且原文是 `not set before reading it` / `Unable to find instance` ⇒ 才是 warp 的固有限制。

策略选择记在 `agentmode/traverse/logs/snap-policy.log`；每条采集记录也带 `snap_policy` 字段（`fresh-snap` / `keep`）。

**副作用（实测）**：裸跳时缺少前置 flag，会让更多房间的 Creation Code 把玩家送去别处（`creation_code_redirect` 变多），
覆盖率看起来更低 —— 这是**更严格**的判据，不是回归。报告 §2 把这类单列，不算 bug。

## 3. 待办 / 已知未解决

- `-163040246` 这类「非法对象索引」目前只确认了触发条件（warp / 快照回放后），
  尚未定位到**具体是哪个变量**。下一步：对崩溃房间用 `eval` 遍历 `obj_*` 实例变量，找值等于 `-163040246` 的字段。
- ~~`snap` 快照目前只存 plot / flags / 队伍 / 位置~~ **快照已按章隔离（`snap/ch<N>/`），跨章污染已修**。
  快照仍**不存 `global.entrance` / `global.facing` / `global.interact` 这类「进入前值」**，也不存实例变量 ——
  这是 `obj_flowershop_event.con`（entrance≠1）这类崩溃仍然存在的原因，也是「有快照照样崩」的根因。
  建议（未实现，lead 在考虑扩展快照字段）：快照追加这些全局 + 必要的实例变量。
- ch2 `room_battletest` 的崩溃是 `obj_battletester.obj_lancerboss` 未设置（Draw Event / `scr_encountersetup`）——
  属同类的「战斗测试房间依赖初始化变量」，不是普通房间。
