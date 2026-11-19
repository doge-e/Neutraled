# MER 的「说人话」改造（2026-11-19）

目标（用户 m09525 的产品定位）：**MER 要比 UTMT 更偏零基础编辑，但代码编辑能力要保留**。
UTMT 是给懂引擎的人用的：满屏 `obj_npc_room`、`Other_10`、`depth 0`、`gml_Object_...`。
MER 把它们翻成人话，专业名词收进可展开的「技术细节」，需要对照 UTMT 时一键看得到。

## 1. 属性面板：一句话卡 + 玩家怎么触发

选中实体后「原版交互」区最上面是一句话卡，回答四个问题：

```
这是什么：可交互实体（会说话） · 玩家按交互键时 · 有对白 824 行（可阅读 785 行） · 可加 Neutraled 对话 · 可加 Neutraled 剧情。
```

- **主体类型**（第一个词）按「它跟玩家怎么打交道」说，而不是按引擎分类：
  `可战斗` → 「战斗单位」；有对白 → 「可交互实体（会说话）」；否则退回分类名。
  （例：`obj_npc_room` 的父链是 `obj_interactablesolid → obj_solidblock`，分类规则判它「碰撞」，
  但它会说 824 行话——说「碰撞」只会让零基础用户困惑，所以主体类型优先用能力判定。）
- **触发方式**：`玩家按交互键时`（= 原版 `Other_10`）。
- **对白规模**：总行数 / 可阅读行数。
- **能在 MER 里加什么**：Neutraled 侧车允许加的对话 / 剧情 / 战斗（来自 `EntityCapabilities.CanXxx`）。

下面一行「玩家怎么触发」用人话 + 引擎原名并列：`玩家按交互键时 · Other_10`。

## 2. 技术细节（`技术细节 ▸` / `▾`）

默认折叠。展开后显示（专业用户/对照 UTMT 时用）：

| 行 | 内容 |
|---|---|
| 引擎分类 | `碰撞` / `对话` / `过场` / `触发器` …（`ObjectCategoryRules.Classify`） |
| 父对象链 | `obj_interactablesolid → obj_solidblock` |
| 事件引擎原名 | `Other_10` |
| 文本来源 | `lang: <章节>/lang/lang_en.json（12660 条）` |
| 文本统计 | msc 旧式文本 / 含参数替换 / 未知条件 行数 |

开关是 `EditorForm._showTech`，点按钮后 `RebuildInspector()`，不写任何文件。

## 3. 事件名的人话映射（`HumanText.Event`）

| 引擎名 | 人话 |
|---|---|
| `Create_0` | 实例被创建时 |
| `PreCreate_0` | 实例创建前 |
| `Destroy_0` | 实例被销毁时 |
| `Step_0/1/2` | 每帧（Step）/（在 obj_time 之后）/（物理之后） |
| `Draw_0` | 每帧绘制 |
| `Draw_64` | 绘制界面（GUI）时 |
| `Alarm_N` | 计时器 N 到点时 |
| `KeyPress_N` | 按下 <键名> 时（90 → Z） |
| `Collision_x` | 碰到 x 时 |
| `Other_10` | **玩家按交互键时**（DELTARUNE 约定） |
| 其它 `Other_N` | 用户事件 N（对象自定义）；0/1/2/3/4/5/6/7/8/9/11 各有专名 |
| `RoomStart/RoomEnd/GameStart/GameEnd` | 进入房间时 / 离开房间时 / 游戏开始时 / 游戏结束时 |

认不出的事件名**原样返回**（绝不返回空），所以任何新事件都不会在 UI 上消失。

接线位置：
- 属性面板「玩家怎么触发」与一句话卡；
- `VanillaCodeDialog` 事件列表（`玩家按交互键时  (Other_10)  ·  824 行（可达 4）`，人话在前、原名在后）；
- `VanillaDialogueEditDialog` 的「事件」列（`Row.EventHuman`，筛选时人话与原名都能搜到）；
- `StoryScriptDialog` 段标题（`obj_town_mid_sans_w · 每帧（Step）`）。

## 4. 代码框：默认折行（可读优先）+ 元数据条

反编译文本本身是「一条语句一行、4 空格缩进」，但**一条语句可能很长**
（`global.msg[0] = stringsetloc("* …", "obj_npc_room_slash_Other_10_gml_13_0");` 就有 100+ 字符）。
关掉折行、只给横向滚动条时，窗口里看到的是**从字符串中间开始的一截残行**，读起来还是「一坨」——
所以默认改成折行：

- `CodeEditor._wordWrap = true`（默认折行），`ScrollBars = Vertical`；行号仍只标逻辑行首。
- 「自动换行」勾选框默认勾上。取消勾选才切成 UTMT 那种不折行视图（此时给 `ScrollBars.Both`，
  否则长行会被硬裁掉）。
- 反编译文本本身与 UTMT **逐字相同**：同一个 `Underanalyzer`（`VanillaCode.Decompile`），
  一条语句一行、行尾 `;`、Allman 大括号、每层 4 空格缩进、保留原空行。MER 不做二次排版。

代码框顶部元数据条（对应 UTMT 的 Name / Locals count / Arguments count / Offset）：

```
gml_Object_obj_npc_room_Other_10　·　指令 8239　·　局部变量 6　·　参数 0　·　字节 46152　　｜　　属于 obj_npc_room · 玩家按交互键时
```

- 「字节」用 `UndertaleCode.Length` 而不是 UTMT 的 `Offset`（偏移是文件内部位置，对编辑没有意义；
  字节数能反映这段代码的编译体积）。
- 右半边永远回答「这条代码属于哪个对象的哪个事件」，不必回头猜左边列表选中了谁。

## 5. 自测

`MapeditSelfTest` 新增 11 条 `human:` 断言（Other_10 / Create_0 / Step_0 / Alarm_3 / KeyPress_90 /
未编号 Other / 空串 / 认不出的名字 / EventShort / ObjectShort / Depth），基线 807 → **818 PASS / 0 FAIL**。

## 6. 还没做的

- **反汇编 tab**（UTMT 的 `Disassembly`）：需要确认 UndertaleModLib/Underanalyzer 是否暴露反汇编器，
  未验证，暂不承诺。
- 代码框里的**语法高亮**（UTMT 有）：MER 用原生 TextBox，只有等宽字体与行号栏。
