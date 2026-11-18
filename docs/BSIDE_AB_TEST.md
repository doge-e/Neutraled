# B 面 A/B 实例对比（ch2 mansion 47 间，agent 自动测试）

> 生成：2026-11-18 · 工具：Neutraled agent 模式（`tools/agentctl.py`）+ `--make-bside`
> 目的：验证「以 B 面开启存档」在游戏里**真的切换了房间内容**，而不只是改了个数字。
> 副产物：发现并修掉 `--make-bside` 的一个真缺陷（见 §4）。

## 1. 方法

对每个房间跑两遍（只动 flag，其余状态相同），读 `inst` 的对象计数：

```python
from agentctl import Agent
a = Agent(); a.ensure()

# 先把 19 个 A 面遭遇标记清成 0（否则 B 面会被判失败，见 §3）
for f in [531,532,533,534,535,538,553,554,555,556,559,560,561,562,563,564,565,566,567]:
    a.send("setflag %d 0" % f)

for tag, v915, f531 in (("A", 0, 0), ("B", 20, 6)):
    for room in rooms:
        a.send("setflag 531 %d" % f531)
        a.send("setflag 915 %d" % v915)
        a.send("setflag 916 0")
        a.send("warp %s raw" % room)
        a.wait_room(room)          # 内部每轮续心跳
        # 解析 inst 的 "obj_x x N" 行
```

三条**必须**遵守的约束（都是踩出来的）：

1. **`warp ... raw`**：普通 `warp` 会先 `snap applyroom` 应用该房间的剧情快照，快照里含整张
   `flags` 表 ⇒ 刚设的 915 被覆盖回去，测出来 A/B 毫无差别。
2. **A 面必须 `flag[531] = 0`**：`obj_weirdroute_manipulator.gml:603` 有
   `if (flag[915] == 0 && flag[531] == 6) flag[915] = 1;`，若 531 还是 6，A 面会被当场改成 B 面起点。
3. **读状态要用 `eval` 而不是 `state()`**：`state.json` 每秒整份覆写，`setflag` 之后立刻读会拿到旧值
   （`a.state()['flags']` 上读到的 916 一直是 1，游戏内其实已经是 0）。

## 2. 结果（47 间 mansion，8 间有差异）

| 房间 | A 面 | B 面 | 差异 |
|---|---|---|---|
| `room_dw_mansion_entrance` | 69 | 73 | **B 多 `obj_forcefield`**、`obj_npc_sign` 2→3、`obj_solidblock` 1→3、`obj_marker` 消失 |
| `room_dw_mansion_east_4f_b` | 44 | 46 | B 多 `obj_soliddark`；`obj_marker` 1→2 |
| `room_dw_mansion_dining3` | 90 | 34 | `obj_marker` **58 → 2**（B 面拆掉整厅的流程标记） |
| `room_dw_mansion_tasquePaintings` | 48 | 72 | `obj_tasquePawPrint` **5 → 29** |
| `room_dw_mansion_top` | 33 | 37 | `obj_anime_bg_line` 2→3、`obj_marker` 3→6 |
| `room_dw_mansion_east_teacup_2` | 68 | 69 | B 多 `obj_teacup_reverser` |
| `room_dw_mansion_acid_tunnel` | 97 | 95 | A 多 `obj_caterpillarchara`（跟随角色，疑为状态依赖） |
| `room_dw_mansion_east_2f_c` | 49 | 45 | A 多 `obj_swatch_potchaser`（同上） |

其余 39 间两遍完全一致（`b_central`/`b_east`/`b_west_1f(_b)`/`b_west_2f`/`bridges*`/`darkbulb_*`/
`dining_a`/`dininghall`/`east_1f_*`/`east_2f_*`/`east_3f`/`east_4f_c`/`east_teacup(_3/_4/_4_old)`/
`fire_paintings`/`hands`/`lightner_hallway`/`mouseLottery`/`potBalance`/`prefountain`/`traffic*`）。

结论：**B 面开关确实改变房间内容**，且形态与源码吻合 —— 例如
`room_dw_mansion_entrance.gml:6` 的两个 `obj_forcefield` 实例 Create 里写的是
`if (global.flag[916] != 0 || global.flag[915] < 6) instance_destroy();`，B 面（916=0、915≥6）正好保留它们。

## 3. B 面生效的完整条件链（重要）

`--make-bside` 早期只写 `flag[915]` / `flag[916]`（ch2 再补 `flag[531]=6`），**在真实存档上不成立**：

```gml
// obj_weirdroute_manipulator.gml:706-712（每帧）
if (global.flag[915] > 0 && global.flag[916] == 0)
{
    if (scr_sideb_checkencounters() >= 1) scr_sideb_fail();   // → global.flag[916] = 1
}
```

`scr_sideb_checkencounters()` 遍历 19 个「A 面遭遇战打过」的标记（531-535 / 538 / 553-556 / 559-567），
**值 ≠ 0 且 ≠ 6 就算一次失败**。实测某存档：531=2、532=2、533=2、534=3、535=2、538=2、559=3
⇒ 改完 915=20 进游戏后 916 立刻变 1、`scr_sideb_get_phase()` 变 0、房间内容与 A 面一模一样
（现象就是「改了存档但游戏里毫无变化」）。

清 19 个标记 + 531=6 之后：读存档进游戏 → 915=20 / **916 保持 0** / phase=4，
`warp room_dw_mansion_entrance raw` 得到 75 个实例、`obj_forcefield` ×2（A 面 67 个、无 forcefield）。

## 4. 对 --make-bside 的修复（2026-11-18）

`builder/BSide.cs`：

- 新增 `EncounterFlags`（19 个标记）与说明；
- `MakeBSide` 在写 915/916 的同时把 19 个标记清零，ch2 且 915≥1 再把 531 写成 6；
- 读回校验增加 `flag[531] == 6`；
- 日志打印清理条数，并在结尾说明「同时清掉了 19 个 A 面遭遇标记」。

实测（槽 2）：`flag[915] 0 → 20 / flag[916] = 0 / flag[531] = 6 / 清理 19 个 A 面遭遇标记 / phase 4`，
存档内 531=6、其余 18 个全 0、915=20、916=0、行数 3055 不变。

## 5. 局限

- 只覆盖 ch2 mansion 47 间；其他区域（city / hospital）未做 A/B 全量对比。
- 对比的是**实例集合**，不含变量值与 Step 期的行为差异；B 面对白/敌人分支不体现在实例数上。
- 「无差异」≠「B 面无效」：许多房间的 B 面差异在 Create 之后的 Step / Draw 里。
- ch1 存档是 10318 行旧格式（`flag[915]` 机制在 ch1 不存在），本对比只适用 ch2–ch5。

## 6. 复现

```bash
# 游戏需已在 agent 模式下接管（Agent.ensure() 写好 mode.flag）
python C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\agent-btest5.py
# 结果写到同目录 agent-btest5.json
```
