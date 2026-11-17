# MER ↔ Lönn 功能对齐盘点

> 目标：以 Lönn（Celeste 地图编辑器）的**交互规范与功能完整度**为基准，逐条盘点 MER（本仓库 mapedit/src/ntl-mapedit）的现状，产出可执行的差距清单与实现要点。只做盘点，不改代码。

## 0. 摘要

**结论先行**：MER 的骨架已经对了——工具集合（选择/放置/瓦片/矩形/直线/圆/椭圆/油漆桶）、房间与图层面板、属性面板、撤销重做、右键实体编辑都具备；`EditorForm.cs:326` 的关于框自己写着「仿 Loenn 的 DELTARUNE 房间编辑器」。

差距集中在三类：

1. **「地图」层面缺失**：MER 实际是**单房间编辑器**，没有 Lönn 那种地图级的房间画布（在地图视野里直接拖房间、缩放房间、房间之间看相对位置）。房间只能通过列表 + 属性面板数字框操作。
2. **键盘流与批量操作缺失**：Lönn 的「选中即变换」体系（Q/E/A/D 改尺寸、L/R 旋转、V/H 翻转、方向键移动 + Ctrl 精细步进 + Shift 轴锁定、中键克隆、Shift+双击全选相似）在 MER 里几乎没有对应；MER 只能拖放 + 属性面板改数字。
3. **瓦片工作流缺自动化**：没有自动拼接（adjacency/autotile）、没有 8 邻接补邻居、没有瓦片翻转/旋转标志写回、取材质用 Alt+点击而非中键。

此外还有一档「体验规范」差距：Lönn 的**可配置热键 + Settings 窗口**、**任何菜单/字段都有 tooltip**、**周期性自动备份**、**Recent 列表**、**Debug 重载菜单**、**Save Map Image**，MER 只有零散实现（部分 tooltip、保存时 .bak、启动时恢复上次文件）。

**证据方法**：本盘点不靠印象。Lönn 一侧来自①发行版 `README.md`（`C:\Users\doge_e\Desktop\aiwork\in\Loenn\README.md`，191 行）②**Lönn.exe 解包出的未编译 Lua 源码**（见 §0.1）。MER 一侧来自源码逐行 grep/read，每条都给出 `文件:行号`；「没有」的判定方式是在 `mapedit/src/ntl-mapedit/` 全目录按关键词 grep 得到 **0 命中**，并核对菜单枚举 `BuildMenu()`（`mapedit/src/ntl-mapedit/EditorForm.cs:202-337`）与键盘枚举 `ProcessCmdKey`（`mapedit/src/ntl-mapedit/EditorForm.cs:3342-3428`）。
> **行号约定**：本文行号基于盘点时的源码快照（2026-11-17 校正，实测 `EditorForm.cs` 4380 行 210 KB、`CanvasPanel.cs` 1454 行 58 KB、`EditorDocument.cs` 1309 行）。`mapedit/` 正在并行开发（盘点期间 `EditorForm.cs` 就新增了约 7 行，`BuildCanvasContextMenu` 之后的行号整体下移），行号会继续漂移；**每条引用同时给出符号名**（如 `RebuildInspector`、`ProcessCmdKey`、`PickInstance`），行号对不上时以符号名为准，用 grep 定位即可。

### 0.3 实现进度（2026-11-18 更新，正文写于盘点当天）

> 本盘点写于 2026-11-17，当时 P0 十一项**全部未实现**。此后分七批落地，`mapedit mapedit-test` 的自测基线从 89 PASS 涨到 **587 PASS**（每个条目都带断言）。下表只记状态与落点，具体实现要点仍看正文。

| # | 差距 | 状态 | 落点 |
| --- | --- | --- | --- |
| P0-1 | 键盘变换（Q/E/A/D/L/R/V/H、Shift 轴锁定、Ctrl 1px） | ✅ | `8ad2378`：`Keymap.cs` + `EditorDocument.ApplySelectionTransform` |
| P0-2 | 中键克隆 | ✅ | `8ad2378`：`CanvasPanel.CloneMiddlePick`（按下记候选，抬起位移 <3px 才克隆，拖动仍是平移） |
| P0-3 | 重叠对象循环穿透 | ✅ | `8ad2378`：`RoomGeometry.PickAll` + `NextInCycle` |
| P0-4 | 选中所有相似对象 | ✅ | `8ad2378`：Shift+双击 / `Ctrl+Shift+I`，`RoomEdit.SameObjectInstances` |
| P0-5 | 多选批量属性 | ✅ | `8ad2378`：X/Y/缩放/旋转/颜色/图层七字段，混合值显示「(多个值)」 |
| P0-6 | 自动拼接 | ✅ | `fc4576b` 一期（规则 + 落笔补邻域）+ `6fae042` 二期（**从选区学习规则**）；规则 JSON 存 `Neutraled/editor/autotile/` |
| P0-7 | 瓦片翻转/旋转标志写回 | ✅ | `8ad2378`：`TileFlags.Toggle`（bit30/29/28，与渲染侧反向映射一致）+ `Shift+R/V/H` |
| P0-8 | 键位硬编码 / 无设置窗口 | ✅ | `8ad2378`：`Keymap.cs` + `KeymapDialog`（双击改键、恢复默认、Esc 回滚），存 `%APPDATA%\Neutraled\mapedit-keys.json` |
| P0-9 | 放置工具拖动连续放置 | ✅ | `8ad2378`：`PlaceDragTracker`（同格去重、整次拖动一条 undo） |
| P0-10 | 属性面板「右键即开」路由 | ✅ | `8ad2378`：右键菜单首项「属性…」（`ShowInstanceProperties`），并有「目标：obj_x #id」行 |
| P0-11 | 自动备份轮转 | ✅ | `8ad2378`：`.bak` 轮转（300 秒节流、保留 10 份、修正 mtime） |
| P1-1 | 图层锁定 | ✅ | `6fae042`：`EditorDocument` 每文档内存态（**不写 data.win 的 IsVisible**） |
| P1-2 | 按类型批量显隐 | ✅ | `6fae042`：视图菜单「显示全部图块层 / 实例层」 |
| P1-3 | File → Recent | ✅ | `6fae042`：`RecentFiles`，8 条，`Neutraled/editor/recent.json` |
| P1-4 | F11 全屏 | ✅ | `6fae042` |
| P1-5 | Ctrl+= / Ctrl+- 缩放 | ✅ | `6fae042` |
| P1-6 | 房间列表多选/拖拽排序 | ✅ | `7f273a3`：`SelectionMode=MultiExtended` + 拖拽重排（`RoomOrder`）/ 按名称排序 / 批量删除（列引用者、至少留一间）/ 批量导出 PNG；筛选态、流程排序、基线会话下禁用重排并说明原因 |
| P1-7 | 房间列表缩略图 | ✅ | `e42ac6e`：`RoomRender.RoomThumbnail(32)` 保持比例绝不放大 + 内容 hash 懒渲染（只画正在绘制的行） |
| P1-8 | 撤销栈上限 + 历史描述 | ✅ | `6fae042`：默认 100（可设 10–1000），撤销菜单显示具体命令 |
| P1-9 | 操作反馈队列 | ✅ | `e42ac6e`：`FeedbackBar`（同文本合并、按时间淡出、点击展开非模态记录窗口），画布 `Hint` 与保存/备份/自动拼接结果都进队列 |
| P1-10 | 导出房间图片 | ✅ | `6fae042`：PNG，**默认只导出干净图片**（网格/辅助需显式勾选） |
| P1-11 | 选择集反馈 | ✅ | `6fae042`：状态栏「已选 N 个实例 / M 块瓦片」+ `Ctrl+Shift+A` |
| P1-12 | 菜单/字段 tooltip | ✅ | `e42ac6e`：`MenuHelp` 71 条说明表（只补空值），主菜单 + 三个右键菜单 + Inspector 复杂字段全覆盖 |
| P1-13 | 笔刷预览 / 最近 8 个 | ✅ | `e42ac6e`：`BrushBar` 用真图显示当前笔刷 + 8 格可点历史（`BrushHistory` 去重插首） |
| P1-14 | FitToView 按内容包围盒 | ✅ | `6fae042` |
| P1-15 | 瓦片中键吸管 | ✅ | `6fae042`（仅瓦片工具；其它工具中键仍是平移/克隆） |

**P2 八项里三项已做**：P2-7 批量替换（`7f273a3`：`房间 → 批量替换图块 / 实例…`，图块/实例按房间或按章节替换、实时预览命中数、全章节替换前强制 `.bak` 且不可撤销）、P2-2 分类过滤与上色（`6b9a5fa`：八类判定 + 对象列表分类下拉 + 画布描边上色 + 只显示所选分类）、P2-8 章节统计与质检（`6b9a5fa`：`房间 → 章节统计与质检…`，8 列统计 + 7 条规则 + 双击跳房间）。其余五项未做（属性字段数据驱动、依赖检查、多语言、主题、GUI 控制台）。三条硬「不做」的判定（地图级房间画布、Stylegrounds、调试菜单）见 §4，理由未变。

**Lönn 清单之外补的一项（有真实数据支撑）**：`28ca363` 的**房间引用扫描**。删除/重排房间时提示「谁引用了它」，原来只扫房间创建代码，看不到 DR 实际写法 —— ch4 的门 **96% 写成 `doorRoom = <数字>`**（实测 408 处）、ch1 全是 `room_goto(数字)`（98 处）、另有一批 `room_next()/room_previous()` 相对跳转（ch1 的 obj_doorC/D/E/F 是三层嵌套）。现在覆盖房间 PreCreate / 实例 CreationCode / 对象全部事件 / 脚本 / 孤儿代码，并把「按名引用了 data.win 里不存在的房间」（ch4 实测 13 个名字 / 23 处，原版数据本来如此）单独分档，不混进正常引用。Lönn 也没有这个能力（它不需要 —— 它按房间名做引用，而 DR 的门用数字索引）。

**一处判定需要修正**：§4.4「autotiler 不做」的理由是「DR 的 data.win 不含 autotile 元数据」——这一点仍然成立（没有官方邻接表可还原），但结论已改为**换一种做法**：不猜官方语义，而是让用户定义规则、并能从现有地图**学习**规则（`AutoTileLearn`）。所以 P0-6 是「用可学习规则代替官方元数据」，不是「照搬 Lönn 的 autotiler」。

### 0.1 Lönn 源码从哪来（本次解包，可复现）

`Lönn.exe` 是 LÖVE 11 的 fused 可执行文件，尾部拼接了 zip（LÖVE 的 .love 包）。手工解包（不依赖仓库，不 clone 大仓库）：

- 读 EOCD：central directory 偏移 **689503**、大小 **59405**；EOCD 自报偏移 1155948。
- 真实 zip 数据起点 = 689503 + 59405 - 630(文件名区) 推算得 **文件偏移 407040**（`Lönn.exe` 总长 1,155,970 字节）。
- 从偏移 407040 切片成 zip → 630 个 entry → 全量解压到 `C:\Users\doge_e\AppData\Local\Temp\lonn_src\`，得到完整 **Lua 源码**（不是编译字节码）。

下文所有 `tools/*.lua`、`ui/**/*.lua`、`defaults/config/*.lua`、`ui/lang/en_gb.lang` 的行号/行为都来自这份解包源码。

### 0.2 两边规模对比（先建立直觉）

| 维度 | Lönn | MER |
| --- | --- | --- |
| 语言/框架 | Lua + LÖVE 11 | C# / WinForms + UndertaleModLib |
| 工具数 | 9（room/placement/selection/brush/rectangle/bucket/line/circle/ellipse） | 11（多数为瓦片形状变体，无 room 工具） |
| 工具实现规模 | `tools/selection.lua` 49942 B、`tools/room.lua` 18197 B、`tools/placement.lua` 19582 B | `CanvasPanel.cs` 1454 行 58 KB（全部画布交互） |
| 属性系统 | 数据驱动：`ui/forms/` 15 种 widget + entity/styler 元数据自动生成表单 | 手写 `RebuildInspector`（`EditorForm.cs:1563-1847`，五态面板） |
| 主窗口 | `main.lua` + `ui/windows/` 多个窗口模块（`ui/menubar.lua` 13262 B、`ui/widgets/`、`ui/forms/`） | `EditorForm.cs` 4380 行 210 KB |
| 撤销 | `history.lua`（1002 B）只做快照压栈 | `EditorDocument.cs:28` `Stack<RoomSnapshot>` |
| 关键差异 | 有**地图级房间画布** + 地图级数据（stylegrounds/metadata/dependencies） | 有**data.win 整包读写** + 战斗/对话/剧情/原版覆盖（Lönn 完全没有） |

> 注：MER 在「DELTARUNE 游戏数据落地」上明显强于 Lönn（战斗/对话/剧情/原版基线覆盖/mod 生成），这不是本次对齐的对象；本次对齐的是**编辑器交互与地图编辑能力**。

---

## 1. Lönn 交互规范全表

来源标注：`README` = 发行版 README.md 行号；`源码` = 解包 Lua 文件:行号。**「快捷键」一列即 Lönn 默认值**（全部可在 Settings 窗口或 `defaults/config/hotkeys.lua` 改）。

### 1.1 General Controls（文件 / 视图 / 全局）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| G1 | 新建地图 | `Ctrl+N` | README L58 |
| G2 | 打开地图 | `Ctrl+O` | README L59 |
| G3 | 拖放地图文件到主窗口即打开 | 拖放 | README L60；源码 `main.lua` 的 drop 处理 |
| G4 | 保存 | `Ctrl+S` | README L61 |
| G5 | 另存为 | `Ctrl+Shift+S` | README L62 |
| G6 | 新建房间 | `Ctrl+T` | README L63 |
| G7 | 配置当前房间（房间属性窗） | `Ctrl+Shift+T` | README L64；`ui/windows/room_window.lua` |
| G8 | 移动房间（8 px 步长） | `Alt+方向键` | README L66；源码 hotkeys 另有 precise 版 |
| G9 | 移动房间（1 px 精确） | `Ctrl+Alt+方向键` | 源码 `defaults/config/hotkeys.lua`（README 未列） |
| G10 | 删除房间 | `Alt+Delete` | README L67 |
| G11 | 撤销 | `Ctrl+Z` | README L68；`Edit→Undo` |
| G12 | 重做 | `Ctrl+Shift+Z` | README L69；`Edit→Redo` |
| G13 | 缩放 | 滚轮 | README L70；`cameraZoomIn/Out` 另有键位 |
| G14 | 放大 / 缩小 | `Ctrl+加号` / `Ctrl+减号` | README L71 |
| G15 | 缩放到**地图范围**（全部房间） | 双击中键 | README L72；`Map→Zoom to Extents` 同功能 |
| G16 | 全屏 | `F11` | README L73；`toggleFullscreen` |
| G17 | 列表内导航 | 方向键 | README L74 |
| G18 | 所有 keybind 可改 | Settings 窗口 / 配置文件 | README L48；`Edit→Settings`；`ui/windows/settings.lua`（22986 B）+ `ui/forms/*keyboard_hotkey*` |
| G19 | 菜单悬停即显示详细 tooltip | 悬停 | README L47；`ui/tooltip.lua`、`menu.ShowItemToolTips` |

### 1.2 工具与工具切换

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| T1 | 工具面板竖排在**窗口右侧**，选中即生效 | 点击 | README L45；`ui/windows/tools.lua`（21353 B） |
| T2 | 数字键直接选工具 | `1`=room `2`=placement `3`=selection `4`=brush `5`=rectangle `6`=bucket `7`=line `8`=circle `9`=ellipse | 源码 `defaults/config/hotkeys.lua`；`tools.lua:addHotkeyScopes` |
| T3 | 工具自身带 **layer** 概念（如 placement 可选 entities/triggers/decalsFg/decalsBg；brush 可选 fg/bg tiles），切工具时恢复上次用过的 layer | 工具面板下拉 | 源码 `tools.lua:getLayers/setLayers`、`tools/placement.lua:20-56` |
| T4 | 工具自身带 **mode** 概念（同一工具的不同行为，如 room 的 placement/selection），切工具时恢复上次 mode | 工具面板 | 源码 `tools.lua:getModes/setModes`、`tools/room.lua:18-29` |
| T5 | 工具在 settings 里可整体重载 | `F7` | README L128 |

### 1.3 Placements（放置工具，对应 MER「放置」B）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| P1 | 左键在光标处放置当前对象 | 左键 | README L77 |
| P2 | **精细放置**（步长 1 而不是 8） | `Ctrl+左键` | README L78 |
| P3 | **右键=打开光标下对象的属性窗** | 右键 | README L79；`ui/windows/selection_context_window.lua` |
| P4 | 放置时**左键拖动**调整可缩放对象（trigger 等）的尺寸 | 左键拖动 | README L80；`tools/placement.lua:20-56` placementResizeKeys |
| P5 | **中键=克隆光标下对象** | 中键 | README L81 |
| P6 | 加宽 / 收窄（宽 +8 / -8） | `E` / `Q` | README L82 |
| P7 | 加高 / 收高 | `D` / `A` | README L83 |
| P8 | 逆时针 / 顺时针旋转 | `L` / `R` | README L84 |
| P9 | 垂直 / 水平翻转 | `V` / `H` | README L84-85 |

### 1.4 Selections（选择工具，对应 MER「选择」V）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| S1 | 左键选择光标下对象 | 左键 | README L89 |
| S2 | 左键点已有选择时，在光标下对象间**循环**（小→大，穿透重叠） | 左键（重复点击） | README L90；`selections.lua:orderSelectionsByScore` |
| S3 | 框选 | 左键拖动 | README L91 |
| S4 | 框选加入现有选择 | `Shift`+拖动 | README L92 |
| S5 | 选中所有相似对象 | `Shift`+双击 | README L93 |
| S6 | 更严格的相似选择 | `Ctrl+Shift`+双击 | README L94 |
| S7 | 全选 | `Ctrl+A` | README L95 |
| S8 | 清空选择 | `Ctrl+Shift+A` | README L96 |
| S9 | 右键选择=打开选中对象属性窗 | 右键 | README L89,97 |
| S10 | 在选中物上按住左键拖动=移动选择 | 左键拖动 | README L98 |
| S11 | **轴锁定拖动**（只沿一个轴移动） | `Shift`+按住左键拖动 | README L99 |
| S12 | 方向键移动选择 | 方向键 | README L100 |
| S13 | 改尺寸 | `Q`/`E`（宽）/ `A`/`D`（高） | README L101 |
| S14 | 上述移动/缩放/旋转全部改成 **1 px 精细步长** | 按住 `Ctrl` + 任一变换键 | README L102 |
| S15 | 旋转 | `L` / `R` | README L103 |
| S16 | 翻转单个对象 | `V` / `H` | README L104 |
| S17 | **翻转整个选区**（镜像选区内所有对象） | `Shift+V` / `Shift+H` | README L105 |
| S18 | **给 entity/trigger 加节点** / 在当前节点后插入节点 | `N` | README L106-108 |
| S19 | 删除选择 | `Delete` | README L109 |
| S20 | 复制 / 剪切 / 粘贴 | `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | README L110 |

### 1.5 Brushes（笔刷工具，对应 MER「瓦片」T）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| B1 | 左键放瓦片 | 左键 | README L115；`tools/brush.lua` |
| B2 | 拖动=连续刷 | 左键拖动 | README L116 |
| B3 | **中键=把材质切换成光标下的瓦片**（吸管） | 中键 | README L117；`brushes.lua:getTile` |
| B4 | 8 邻接**自动补邻居**（放一块，周围缺的自动补） | 自动 | 源码 `brushes.lua:addNeighborIfMissing/addMissingNeighbors` |
| B5 | 基于 tileset 元数据的**自动拼接**（掩码查表出四象限 quad） | 自动 | 源码 `autotiler.lua`：`checkMaskFromTilesWithBitmask` / `getAdjacencyBitmask` / `maskToBitmask`（位序 7..0）/ `maskToIgnoreBitmask` |

### 1.6 形状工具（rectangle / bucket / line / circle / ellipse）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| F1 | 矩形：拖出矩形填充 | 左键拖动 | `tools/rectangle.lua` |
| F2 | 油漆桶：填充连通同类区域 | 左键 | `tools/bucket.lua` |
| F3 | 直线：拖出直线 | 左键拖动 | `tools/line.lua` |
| F4 | 圆形：从圆心拖半径 | 左键拖动 | `tools/circle.lua` |
| F5 | 椭圆：拖包围盒 | 左键拖动 | `tools/ellipse.lua` |
| F6 | 删除/擦除模式 | 右键（各形状工具一致） | README L50「右键通常是删除/取消」；MER 亦同 |

### 1.7 Rooms（房间工具，MER 无对应工具）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| R1 | 在地图视野中**放置新房间** | 工具 mode=placement，左键拖出矩形 | 源码 `tools/room.lua:18-29`、`manualRoomLogic=true` |
| R2 | 在地图视野中**选择/拖动房间**、直接改房间尺寸 | 工具 mode=selection | 同上 |
| R3 | 房间缩放（Grow/Shrink ×4 边） | 8 个 hotkey，默认**不绑定** | 源码 `standard_hotkeys.lua`：`roomResize{Left,Right,Up,Down}{Grow,Shrink}` |
| R4 | 房间列表（多选、拖拽、双击进入） | 方向键导航 | `ui/windows/room_list.lua`；README L162 房间过渡靠「房间相邻 + 各一个 Player spawn」 |

### 1.8 Stylegrounds（只对 Celeste 有意义，见 §4）

| # | 行为 | 快捷键 / 手势 | 来源与备注 |
| --- | --- | --- | --- |
| ST1 | 方向键在样式地面列表导航 | 方向键 | README L121 |
| ST2 | 重排列表顺序（深度即列表顺序） | `Alt+方向键` | README L122 |
| ST3 | 页面级参数：视差循环 x/y、speed、颜色、alpha、fadeIn 等 | 表单 | `ui/windows/stylegrounds_window.lua`（27663 B） |

### 1.9 菜单与窗口（源码 `ui/lang/en_gb.lang:219-281` / `ui/menubar.lua`）

| 菜单 | 条目 | MER 是否有对应 |
| --- | --- | --- |
| File | New / Open / Recent / Save / Save as / Exit | 部分（无 Recent 菜单） |
| Edit | Undo / Redo / Settings | 部分（有 Undo/Redo，无 Settings） |
| View | Layers；Foreground Tiles / Background Tiles / Entities / Triggers / Foreground Decals / Background Decals 可见性开关；Trigger Categories（General/Camera/Audio/Visual）；Dependencies Only（Entities/Triggers/Decals）；Zoom to Extents | 部分（图层可见性靠左侧圆点；无分类/依赖过滤；无 Zoom to Extents） |
| Map | Stylegrounds / Dependencies / Metadata / Save Map Image | 无（见 §4） |
| Room | Add / Edit(configure current) / Delete | 部分（都在「房间」菜单，但无地图视野内的房间操作） |
| Debug | Reload Everything / Scenes / Tools / Entities / Triggers / Effects / User Interface / Language Files；Redraw Map；Test Console | 无（MER 只有 F5 重新渲染） |
| Help | About / Check For Updates / Open Config Directory | 部分（只有「快捷键…」「关于」） |

### 1.10 Debug / 重载（README L126-130）

| # | 行为 | 快捷键 | 备注 |
| --- | --- | --- | --- |
| D1 | 重载 entities/triggers（改 Lua 定义后热重载） | `F5` | 数据驱动场景专有 |
| D2 | 清渲染缓存并重绘 | `F6` | 对应 MER 的「重新渲染」 |
| D3 | 重载 tools | `F7` | |
| D4 | 全部重载 | `Ctrl+F5` | |
| D5 | 重启 Lönn | `Ctrl+Shift+F5` | |

### 1.11 非快捷键、但属于「完整度」的规范

| # | 规范 | Lönn 实现 | 为什么算完整度 |
| --- | --- | --- | --- |
| N1 | 键位可视化配置 | `ui/windows/settings.lua` + `keyboard_hotkey` widget 捕获按键 | 用户可把编辑器改成自己的肌肉记忆 |
| N2 | 属性窗是**独立可停靠窗口**，不是固定侧栏 | `ui/windows/tabbed_window.lua`、`selection_context_window.lua` | 多对象对比、边画边看 |
| N3 | 属性字段由元数据**自动生成**（15 种 widget） | `ui/forms/*` | 加一个 entity 字段不需要改编辑器 UI |
| N4 | 周期性自动备份 + 保留上限 | `backups.lua`：`backupRate` / `maximumFiles` / `createBackup` / `cleanupBackups` | 崩溃/误操作可回滚 |
| N5 | 地图级内容（stylegrounds/metadata/dependencies）有专门窗口 | `stylegrounds_window.lua` / `metadata.lua` / `dependency_window.lua` | 地图 ≠ 房间集合 |
| N6 | 通知系统（保存成功/失败/自动备份） | `ui/windows/event_notifications.lua`（10423 B）、`notification.lua` | 操作反馈 |
| N7 | 保存地图预览图 | `map_image.lua`、`Map→Save Map Image` | 文档/分享 |

### 1.12 Undo / Redo 语义（Lönn，源码实证）

撤销「有没有」只是一半，另一半是**粒度与可配置性**。Lönn 的实现在 `history.lua`（1002 B）+ `structs/timeline.lua` + `snapshot_utils.lua`（6733 B）：

| # | 语义 | Lönn 实现 | 含义 |
| --- | --- | --- | --- |
| U1 | 快照粒度 = **单个房间的单个图层**，不是整房间/整地图 | `snapshot_utils.lua:32-63` `getRoomLayerSnapshot(room, layer, description, itemsBefore, itemsAfter)`；`snapshotUtils.roomLayerSnapshot(callback, room, layer, description)` 先 `deepcopy` 该层 items → `callback()` → 再 `deepcopy` | 只改一个图层时，撤销不会顺带回滚别的层 |
| U2 | 每个快照带**描述文本** | `structs/snapshot.lua:5` `res.description` | 撤销提示可显示「移动 3 个对象」这类标签 |
| U3 | 栈**可配置上限**，默认无限 | `defaults/config/editor.lua` `historyEntryLimit = false`；`structs/timeline.lua:78-83` 超出即 `table.remove(self.snapshots, 1)` 丢最旧 | 用户可在 Settings 里限制内存 |
| U4 | 撤销/重做会标记「有未保存改动」并刷新时间戳 | `history.lua:19-40`：`history.madeChanges = true`、`history.lastChange = os.time()` | 标题栏 `*` 与自动备份（`backups.lua`）都依赖它 |
| U5 | 空栈时**发事件**而不是静默失败 | `history.lua:24` `sendEvent("editorHistoryUndoEmpty")`、`:33` `"editorHistoryRedoEmpty"` | 用户知道「没得撤销了」 |
| U6 | 快照提交点在**工具动作结束时** | `tools/selection.lua` 11 处（`729/754/774/794/813/830/945/1003/1138/1171/1237`）、`tools/placement.lua:77`、`utils/brush_tool.lua:146`、`input_devices/room_resizer.lua:219,224`、`ui/windows/room_window.lua:229` | 拖动过程中不产生中间快照 |

---

## 2. MER 现状对照表

图例：**有** = 行为等价（快捷键可不同，会在备注写差异）；**部分** = 能力存在但缺关键一环或入口不同；**无** = 源码里找不到等价能力；**不适用** = Celeste/Lönn 特有的数据结构或概念，在 DELTARUNE/GMS2 下没有对应物（详见 §4）。

MER 侧统一前缀 `mapedit/src/ntl-mapedit/`，表中省略该前缀。核心证据文件：`EditorForm.cs`（主窗体 4380 行）、`CanvasPanel.cs`（画布交互 1454 行）、`EditorDocument.cs`（文档/撤销/选择 1309 行）。

### 2.1 General Controls 对照

| Lönn 项 | Lönn 键 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- | --- |
| G1 新建地图 | Ctrl+N | 不适用 | MER 编辑的是 `data.win` 整包（无「新地图」概念）。`Ctrl+N` 被占用为「新建房间（复制当前）」，`EditorForm.cs:3342-3428` ProcessCmdKey + `BuildMenu` 房间菜单 |
| G2 打开地图 | Ctrl+O | 有 | 菜单「文件 → 打开 data.win…」Ctrl+O；`EditorForm.cs:1251-1243` `OpenDialog()` / `OpenPath` |
| G3 拖放打开 | 拖放 | 有（限 .win） | `EditorForm.cs:1203-1234` `WireFileDrop` → `IsDroppedWin` 只认 `*.win` / `data.win`；`OnFileDragDrop` 调 `OpenPath(files[0], false)` |
| G4 保存 | Ctrl+S | 有 | 菜单 + ProcessCmdKey；保存同时自动生成 mod（`ShowHelp` 文案 `EditorForm.cs:3277-3314`） |
| G5 另存为 | Ctrl+Shift+S | 有 | 菜单「另存为」Ctrl+Shift+S |
| G6 新建房间 | Ctrl+T | 部分 | MER 是 `Ctrl+N`「新建房间（复制当前）」与 `Ctrl+Shift+N`「新建空白房间」；`Ctrl+Shift+T` 被「新建瓦片层」占用（`EditorForm.cs:202-337`） |
| G7 配置当前房间 | Ctrl+Shift+T | 部分 | 无独立房间属性窗；房间属性在**无选中**时显示于右侧 Inspector（`EditorForm.cs:1778-1847`：名称只读/宽/高/背景色/图层列表/原版房间只读字段/统计）。`Ctrl+Shift+T` 反而是新建瓦片层 |
| G8 移动房间 8px | Alt+方向键 | 不适用 | GMS2 房间**没有世界坐标**（房间独立、靠 `room_goto` 切换），「在地图上移动房间」无对应物。MER 的对应物是「房间按剧情流程排序」视图（`EditorForm.cs:202-337` 视图菜单 + `ShowHelp` L3277-3314） |
| G9 移动房间 1px | Ctrl+Alt+方向键 | 不适用 | 同上 |
| G10 删除房间 | Alt+Delete | 有（键不同） | 「房间 → 删除房间」`Ctrl+Delete`；`ProcessCmdKey` 放行 `Ctrl+Delete`（`EditorForm.cs:3360-3394`） |
| G11 撤销 | Ctrl+Z | 有 | `EditorDocument.cs:28` `Stack<RoomSnapshot> _undo`；`PushUndo` 676 / `Undo` 695 / `Redo` 704；菜单「编辑 → 撤销」 |
| G12 重做 | Ctrl+Shift+Z | 有 | 双键位兼容：`Ctrl+Y` 与 `Ctrl+Shift+Z`（`ProcessCmdKey` 3360-3394）；`EditorDocument.cs:704` |
| G13 滚轮缩放 | 滚轮 | 有 | `CanvasPanel.cs` 滚轮缩放（`ShowHelp` L3247「滚轮 以光标为中心缩放」） |
| G14 Ctrl+加号/减号 缩放 | Ctrl+= / Ctrl+- | 部分 | 有缩放按钮「＋/－」与「放大/缩小」菜单项（`EditorForm.cs:419-481`、`EditorForm.cs:202-337`），但**未见 Ctrl+加号/减号 键位**（`ProcessCmdKey` 未列） |
| G15 缩放到地图范围 | 双击中键 | 无 / 不适用 | `CanvasPanel.cs:146` 只有 `FitToView()`（适应**当前房间**），菜单「视图 → 适应窗口」`EditorForm.cs:202-337`；无「全部房间范围」概念（GMS2 无房间坐标） |
| G16 全屏 | F11 | 无 | `ProcessCmdKey`（3342-3428）与菜单均无全屏 |
| G17 列表方向键导航 | 方向键 | 有 | 房间/对象/图层均为 WinForms `ListBox`（`EditorForm.cs:17,21,541-579`），原生方向键导航 |
| G18 keybind 可配置 | Settings 窗口 | 无 | 无 Settings 窗口，无键位配置文件；`帮助 → 快捷键…` 只是 `MessageBox`（`EditorForm.cs:3277-3314` `ShowHelp`）。键位硬编码在 `ProcessCmdKey`（3342-3428） |
| G19 菜单项 tooltip | 悬停 | 部分 | 有 ToolTip 基础设施（`EditorForm.cs:36,83,423`），右键菜单 `ShowItemToolTips = true`（2746）；但主菜单项无 tooltip，无统一的 `ui/tooltip.lua` 式悬停帮助 |

### 2.2 工具与工具切换 对照

| Lönn 项 | Lönn 键/机制 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- | --- |
| T1 工具面板在右侧竖排、点选即用 | 点击 | 部分 | MER 工具栏在**顶部横排**（`EditorForm.cs:419-481`，11 个按钮），点选即用；位置/形态不同 |
| T2 数字键选工具 | 1-9 | 无（键不同） | MER 是**字母键**：`V`选择 `H`平移 `B`放置 `X`擦除 `T`瓦片 `R`矩形 `L`直线 `C`圆 `E`椭圆 `K`油漆桶 `S`瓦片选择（`EditorForm.cs:3395-3426`）；无数字键 |
| T3 工具自带 layer（placement 可选 entities/triggers/decal 层，切工具记忆） | 工具面板下拉 | 部分 | MER 是**全局** `_canvas.TargetLayer` + 图层列表选择（`EditorForm.cs:606-610`、`1419-1425`），不随工具记忆 |
| T4 工具自带 mode（room 的 placement/selection） | 工具面板 | 无 | 工具是扁平枚举 `EditorTool`（`CanvasPanel.cs:9-22`：Select/Pan/Place/Erase/Tile/TileRect/TileLine/TileCircle/TileEllipse/TileFill/TileSelect），无 mode 层 |
| T5 F7 重载 tools | F7 | 不适用 | 工具是编译进 C# 的，无运行时重载 |

### 2.3 Placements 对照（MER「放置」B 工具）

| Lönn 项 | Lönn 键 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- | --- |
| P1 左键放置 | 左键 | 部分 | `CanvasPanel.cs:1392-1418` `PlaceAt`：**要求先在右侧对象列表选中 `PlaceObject`**，再左键放置；放完保留放置工具可连续点击，但**没有「按住拖动连续放置」** |
| P2 Ctrl+左键 精细放置（1px） | Ctrl+左键 | 无 | `OnMouseDown`（`CanvasPanel.cs:1121-1195`）无修饰键分支；`SnapPoint()` 只在吸附网格时对齐，无 1px/8px 粒度概念 |
| P3 右键开光标下对象属性 | 右键 | 部分 | 右键会 `Pick` 并 `SelectOnly`（`CanvasPanel.cs:1171-1180`），随后右侧 Inspector 更新（`EditorForm.cs:1563-1847`）；但右键弹出的是**战斗/对话/剧情**菜单（`EditorForm.cs:2753-2819` `BuildCanvasContextMenu`），不是通用属性窗 |
| P4 放置时左键拖动定尺寸 | 左键拖动 | 无 | `PlaceAt` 只做 `RoomEdit.AddInstance`（固定尺寸），无拖拽定尺寸分支 |
| P5 中键克隆光标下对象 | 中键 | 无 | **中键被平移占用**：`CanvasPanel.cs:1130` `panStart = e.Button == MouseButtons.Middle \|\| ...` |
| P6/P7 Q/E/A/D 改宽高 | Q E A D | 无 | `ProcessCmdKey`（3342-3428）无 Q/E/A/D；`Q`/`A`/`D` 未绑定 |
| P8 L/R 旋转 | L R | 无 | `L` 被「直线」占用、`R` 被「矩形」占用；无旋转命令（`EditorForm.cs` grep `Rotate\|Flip` **0 命中**） |
| P9 V/H 翻转 | V H | 无 | `V` 被「选择」占用、`H` 被「平移」占用；无翻转命令 |

### 2.4 Selections 对照（MER「选择」V 工具）

| Lönn 项 | Lönn 键 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- | --- |
| S1 左键选择 | 左键 | 有 | `CanvasPanel.cs:1197-1241` `StartSelect`；按 `Math.Min(实例深度, 原生tile 深度, sprite 深度)` 决定选中谁（1202-1221） |
| S2 重复点击循环穿透（小→大） | 左键连点 | 无 | `RoomGeometry.cs:48-65` `Pick` 按 `LayerDepth` 升序遍历可见层、层内**从后往前取第一个 Bounds 命中**即返回，取到就停，无循环列表 |
| S3 框选 | 左键拖动 | 有 | 空处拖动 → `Rubber` 橡皮筋；`OnMouseUp`（1342-1386）取相交实例 `SelectMany(hits, shift)` |
| S4 Shift 框选加选 | Shift+拖动 | 有 | 同上 `SelectMany(hits, shift)`；实例上 Shift+左键为 `ToggleSelection`（`CanvasPanel.cs:1224`） |
| S5 选中所有相似对象 | Shift+双击 | 无 | grep `SelectAllSimilar` / `SelectSimilar` / `相似` 全目录 **0 命中** |
| S6 严格相似选择 | Ctrl+Shift+双击 | 无 | 同上 |
| S7 全选 | Ctrl+A | 有 | 菜单「编辑 → 全选实例」Ctrl+A；`ProcessCmdKey` 3360-3394；仅对**实例**选择集，瓦片选择另有 `S` 工具自己的 Ctrl+A（`ShowHelp` L3277-3314） |
| S8 清空选择 | Ctrl+Shift+A | 无（键不同） | MER 是 `Esc` 取消选择（`ProcessCmdKey` 3360-3394）；无 Ctrl+Shift+A |
| S9 右键开属性 | 右键 | 部分 | 同 P3：右键先 `Pick`+`SelectOnly` 再弹战斗/对话菜单（`EditorForm.cs:2753-2819`） |
| S10 拖动移动选择 | 左键拖动 | 有 | `CanvasPanel.cs:1300-1326` `MoveDrag`；首次移动 `PushUndo` |
| S11 Shift 轴锁定拖动 | Shift+拖动 | 无 | `MoveDrag` 无修饰键分支（`CanvasPanel.cs:1300-1326`） |
| S12 方向键移动 | 方向键 | 有（步长不同） | `EditorForm.cs:3421-3424`：默认 **1px**，按住 `Shift` **8px** |
| S13 Q/E/A/D 改尺寸 | Q E A D | 无 | 未绑定；改尺寸只能右侧 Inspector 数字框（`EditorForm.cs:1563-1847`） |
| S14 Ctrl 精细步进 | Ctrl+任一变换 | 部分（反向） | MER 的方向键**默认就是 1px**、Shift 才是 8px（3379-3382），等于缺「默认 8px 对齐步进」这一档 |
| S15 L/R 旋转 | L R | 无 | L/R 被直线/矩形工具占用；`grep Rotate` / `grep Flip` 在 `EditorForm.cs` 0 命中 |
| S16 单对象 V/H 翻转 | V H | 无 | V/H 被选择/平移工具占用 |
| S17 Shift+V/H 翻转选区 | Shift+V H | 无 | 同上 |
| S18 N 加节点 | N | 不适用 | Celeste entity/trigger 的节点列表；GMS2 无节点概念（原版 path 层是独立资源，MER Inspector 只读展示路径层，`EditorForm.cs:1817-1838`） |
| S19 删除 | Delete | 有 | 菜单「编辑 → 删除选中」Del；`ProcessCmdKey`；`EditorDocument.cs:642` `DeleteSelectedInstances` |
| S20 复制/剪切/粘贴 | Ctrl+C/X/V | 有 | 菜单 + `ProcessCmdKey`；`EditorDocument.cs:587` 剪贴板 `_clipboard.Add((RoomEdit.Clone(inst), ...))`；另支持 `Ctrl+D` 再制、`Ctrl+I` 反选 |

### 2.5 Brushes 对照（MER「瓦片」T / 瓦片选择 S）

| Lönn 项 | Lönn 键 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- | --- |
| B1 左键放瓦片 | 左键 | 有 | `CanvasPanel.cs:1121-1195` 瓦片工具左键画、右键擦；`ShowHelp` L3239「左键拖动连续绘制、右键拖动连续擦除」 |
| B2 拖动连续刷 | 左键拖动 | 有 | 同上（`TilePaint` 状态机） |
| B3 中键把材质切成光标下瓦片（吸管） | 中键 | 部分（键不同） | MER 用 **`Alt`+左键** `PickTileAsBrush` 拾取（`ShowHelp` L3239、`CanvasPanel.cs:1121-1195`）；中键是平移 |
| B4 8 邻接自动补邻居 | 自动 | 无 | grep `addNeighborIfMissing` / `addMissingNeighbors` / `邻接` MER 全目录 **0 命中** |
| B5 自动拼接（掩码查表） | 自动 | 无 | grep `AutoTile` / `autotile` / `自动瓦片` / `自动拼接` **0 命中**；`TilePaletteDialog.cs` 只做「tileset 切格选 tile」（`TilePaletteDialog.cs:238-242` `PickedNative`、`:302` 缩放档位） |
| — | — | **MER 独有** | 「瓦片选择」`S` 工具：框选多块 tile、拖动移动、`Ctrl+C/V/D` 复制粘贴、右键删单块（`ShowHelp` L3277-3314；`EditorDocument.cs:178` `TileSelectionCount`、`:339` `NativeSelectionCount`） |

### 2.6 形状工具对照

| Lönn 项 | Lönn 键 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- | --- |
| F1 矩形 | 工具 5 | 有 | `EditorTool.TileRect`（`CanvasPanel.cs:9-22`），`R` 键（`EditorForm.cs:3395-3426`）；右键整片擦 |
| F2 油漆桶 | 工具 6 | 有 | `TileFill`，`K` 键；`ShowHelp` L3246「左键替换连通同图块区域，右键整片擦除」 |
| F3 直线 | 工具 7 | 有 | `TileLine`，`L` 键 |
| F4 圆 | 工具 8 | 有 | `TileCircle`，`C` 键（从圆心拖半径） |
| F5 椭圆 | 工具 9 | 有 | `TileEllipse`，`E` 键 |
| F6 形状工具的擦除模式 | 右键 | 有 | 各形状工具右键整片擦（`ShowHelp` L3243-3246） |

### 2.7 Rooms / Stylegrounds 对照

| Lönn 项 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- |
| R1 地图视野中放置新房间 | 不适用 | GMS2 房间无坐标，不存在房间级放置（§4.1）；MER 的对应物是「房间 → 新建房间/新建空白房间」（`EditorForm.cs:202-337`） |
| R2 地图视野中选择/拖动房间、改尺寸 | 不适用 | 同上；改房间尺寸在 Inspector 房间属性区数字框（`EditorForm.cs:1778-1810` 区间） |
| R3 房间缩放 8 向 hotkey | 不适用 | 同上 |
| R4 房间列表（多选/拖拽/双击进入） | 部分 | 房间列表是 `ListBox`（`EditorForm.cs:17,541-579`）：有**筛选框**（`_roomFilter`，571）、**按剧情流程排序**（`ShowHelp` L3277-3314）、**右键菜单**（`BuildRoomContextMenu`，572）；但 WinForms `ListBox` **不支持多选/拖拽排序** |
| ST1/ST2 Stylegrounds 列表与重排 | 不适用 | MER 无 styleground 概念（§4.2）；背景由层的 background 属性承担（`EditorForm.cs:1778-1847` 背景层精灵+水平/垂直平铺+拉伸+背景色） |
| ST3 Stylegrounds 参数表单 | 不适用 | 同上 |

### 2.8 菜单 / Debug / 体验规范 对照

| Lönn 项 | MER 状态 | MER 证据 / 差异说明 |
| --- | --- | --- |
| File → Recent 列表 | 无（有底层能力） | 最近文件只用于**启动时恢复上次打开的文件**：`StartupTarget.cs:9` `RecentStore`、`EditorForm.cs:1325` `RecentStore.Record(path)`、`EditorForm.cs:3321` 启动解析；菜单里没有 Recent 子菜单 |
| Edit → Settings | 无 | 无编辑器设置窗口；`SettingsEditDialog.cs` 是 **mod 设置项**（游戏内 Neutraled 设置面板的项），不是编辑器设置 |
| View → 各层可见性开关 / Trigger Categories / Dependencies Only | 部分 | 层可见性靠左侧图层列表的圆点（`ShowHelp` L3277-3314）与 Inspector「图层可见」勾选（`EditorForm.cs:1796-1802`）；**无层锁定**（grep `Locked` / `锁定` 0 命中）；无分类/依赖过滤 |
| View → Zoom to Extents | 无 / 不适用 | 只有 `FitToView()`（`CanvasPanel.cs:146`，当前房间） |
| Map → Stylegrounds / Dependencies / Metadata / Save Map Image | 无 | 见 §4；MER 的 mods 依赖体现在「战斗 → mods 清单（mods.json）…」（`ModsManifestDialog.cs:13`） |
| Room → Add / Configure / Delete | 有 | 「房间」菜单（`EditorForm.cs:202-337`）：新建房间（复制当前）Ctrl+N / 新建空白房间 Ctrl+Shift+N / 复制当前房间 Ctrl+Shift+D / 重命名 F2 / 删除房间 Ctrl+Delete / 恢复房间到流程顺序；**没有独立「配置当前房间」窗口**（属性在 Inspector） |
| Debug → Reload Everything / Scenes / Tools / Entities / Triggers / Effects / UI / Language | 无 | 只有 `F5`「重新渲染」（`EditorForm.cs:3395-3426` + 视图菜单），对应 Lönn 的 F6 Redraw，而非重载数据定义 |
| Debug → Test Console | 无（能力在别处） | GUI 里没有控制台窗口；同等能力在 **agent 模式的命令行**里（`Program.cs` 1949 行，66 条控制台命令，见 `docs/AGENT_PROTOCOL.md`） |
| Help → Check For Updates / Open Config Directory | 无 | 只有「快捷键…」（MessageBox）与「关于」 |
| N1 键位可视化配置 | 无 | 同 G18 |
| N2 属性窗为独立可停靠窗口 | 部分 | 右侧固定 Inspector 面板（`EditorForm.cs:1563-1847`），无停靠/浮动/tab |
| N3 属性字段元数据自动生成 | 不适用（架构不同） | 手写 `RebuildInspector` 五态：瓦片 / 原生 GMS2 tile / 精灵实例 / 多选 / 单选实例 / 房间；新增字段要改 C# |
| N4 周期性自动备份 + 保留上限 | 部分 | 只有保存时**一次性** `.bak`：`EditorDocument.cs:1271-1273` `var bak = path + ".bak"; if (!File.Exists(bak)) File.Copy(path, bak);`（只留第一份、不轮转、不按间隔）；grep `AutoSave` / `自动保存` 0 命中 |
| N5 地图级内容有专门窗口 | 部分 | 有 mods 清单（`ModsManifestDialog.cs`）、Mod 设置项（`SettingsEditDialog.cs`）；无 metadata / dependency / stylegrounds 窗口 |
| N6 通知系统 | 部分 | 状态栏 + 长文本挂 ToolTip：`SetStatusLine`（`EditorForm.cs:1528-1534`）、`_statusTip`（`EditorForm.cs:36`）；无通知队列/历史 |
| N7 保存地图预览图 | 无 | 无导出房间/地图 PNG 能力（`RoomRender.cs` 只用于画布渲染） |

### 2.9 MER 相比 Lönn 的领先项（对齐时不要丢掉）

| 能力 | MER 实现 | Lönn 是否有 |
| --- | --- | --- |
| 直接读写 `data.win` 整包（GMS2 资源树/精灵/纹理页/对象/房间） | `UndertaleModLib`；`EditorDocument.cs` 1309 行 | 无（只读 .bin 地图 + 外置素材） |
| 编辑原版地图 | 打开原版基线（只读）→ 改动写 `Neutraled/editor/` 覆盖 + 生成 mod（`ShowHelp` L3251-3253） | 无（要求先复制地图到 mod 目录） |
| 战斗 / 对话 / 剧情编辑器 | `BattleEditDialog.cs`(980) / `DialogueEditDialog.cs` / `CutsceneEditDialog.cs`(626) / `BattleRuntimeTemplates.cs`(2089) | 无 |
| 原版对话文本覆盖（按 lang key） | `VanillaDialogueEditDialog.cs`、`Ctrl+Shift+E` | 无 |
| 原版事件代码引用/反编译查看 | `VanillaCodeDialog.cs`、`VanillaCode.cs`(1388)、`DumpCode.cs`(513) | 无 |
| 资源浏览器（房间/对象/精灵/背景/字体/音效/脚本/着色器/序列/时间线/纹理页/路径） | `ResourceBrowserDialog.cs`、`F4` | 部分（Lönn 只有 entity/trigger 列表） |
| 一键生成 mod + mods.json 清单 + .ntlmod 导出/安装 | 战斗菜单（`EditorForm.cs:202-337`）、`ModsManifestDialog.cs` | 无 |
| 房间差异/补丁（room patch） | `RoomDiff.cs`(472)、`RoomPatchApply.cs`(503) | 无 |
| 瓦片调色板（tileset 切格点选，非模态） | `TilePaletteDialog.cs`(440)：`:238-242` `PickedNative`、`:302` 缩放档位 | 部分（Lönn 靠 tileset 元数据 + 笔刷面板） |
| 自带自检（无 GUI 跑编辑逻辑） | `MapeditSelfTest.cs`、`BattleSelfTest.cs`(773)、`NativeTilesSelfTest.cs`(544) | 无 |
| 深色主题统一 | `Theme`（`EditorForm.cs` 大量 `Theme.*`） | 有（三套主题 light/lighter/dark） |

### 2.10 Undo / Redo 语义对照（对应 §1.12）

| # | Lönn | MER | 判断 |
| --- | --- | --- | --- |
| U1 | 快照 = 单房间**单图层**前后态深拷贝 | 快照 = **整个房间**（`EditorDocument.cs:28` `Stack<RoomSnapshot>`、`PushUndo` 676） | **部分**：撤销结果正确，但粒度粗——改一个 tile 也要整房间回滚 + 整房间驻留内存 |
| U2 | 快照带 `description` | `UndoLabel` 只给房间名（`EditorDocument.cs:672`） | **无**：菜单/提示只能写「撤销（房间名）」，说不清撤销的是什么 |
| U3 | `historyEntryLimit` 可配置（默认无上限） | 无上限也无配置（grep `UndoLimit`/`MaxUndo`/`撤销上限` **0 命中**） | **无**（P1-8） |
| U4 | `madeChanges` + `lastChange` 驱动未保存标记与自动备份 | 有完整 `Dirty`（`EditorDocument.cs:23`，`MarkDirty` 20+ 处；标题栏 `*` `EditorForm.cs:1551`、状态栏 `1522`、关闭确认 `3162`） | **有**（只是没有自动备份这一消费者，见 P0-11） |
| U5 | 空栈发事件 | 空栈静默返回 false，按钮置灰（`EditorForm.cs:1557`、`447/451`） | **部分**：能看到按钮灰，但点不动时无提示 |
| U6 | 工具动作结束提交快照 | 动作前 `PushUndo()`（`EditorDocument.cs:243/260/276/294/316/409/435/499/606/627/646` 等 20+ 处），`DiscardLastUndo` 处理「这一笔什么都没改」（688） | **有**（语义等价，MER 是「先记再改」，Lönn 是「改完对比」） |

---

## 3. 差距清单（按用户可感知价值排序）

排序原则：**P0 = 不做就不像地图编辑器**（基本编辑动作缺失或只能用数字框代替鼠标）；**P1 = 高频效率**（每天都会用，但绕一下也能做）；**P2 = 进阶/完善度**（锦上添花或规模化之后才有价值）。

工作量估计：S ≈ 半天内、M ≈ 1–2 天、L ≈ 3 天以上（按单人熟悉代码后的速度）。

### 3.1 P0 — 影响基本编辑

> **实现状态（2026-11-18 更新）**：P0-1 … P0-11 **全部已实现并自测通过**（`mapedit mapedit-test` 341 PASS / 0 FAIL）。下表是本轮落地的位置与提交，原缺口描述保留在下面各小节，用于复盘「为什么当初缺」。
>
> | 条目 | 落地点 | 提交 |
> | --- | --- | --- |
> | P0-1 键盘变换 | `EditorDocument.ApplySelectionTransform` / `EditorForm.TransformSelection`、`Keymap.cs` | 8ad2378 |
> | P0-2 中键克隆 | `CanvasPanel.CloneMiddlePick` / `EditorDocument.CloneInstance` | 8ad2378 |
> | P0-3 重叠循环穿透 | `RoomGeometry.PickAll` / `NextInCycle` / `CanvasPanel.CycleOverlappingPick` | 8ad2378 |
> | P0-4 选同类 | `RoomEdit.SameObjectInstances` / `CanvasPanel.SelectSimilarUnderCursor` / `EditorForm.SelectSimilarFromSelection` | 8ad2378 |
> | P0-5 多选批量属性 | `EditorDocument.TryGetUniform` / `SetAll` / `MoveSelectionToLayer`、`EditorForm` 七字段批量区 | 8ad2378 |
> | P0-6 自动拼接 | `AutoTile.cs` / `AutoTileRuleDialog.cs` / `EditorDocument.FixAutoTileNeighbors`（第一期：规则+邻域补空） | fc4576b |
> | P0-7 瓦片翻转写回 | `TileFlags.cs` / `EditorDocument.ApplyTileFlags` / `EditorForm.ApplyNativeTileFlags` | 8ad2378 |
> | P0-8 键位系统 | `Keymap.cs` / `KeymapDialog.cs`（`%APPDATA%\Neutraled\mapedit-keys.json`） | 8ad2378 |
> | P0-9 拖动连续放置 | `PlaceDragTracker.cs` / `CanvasPanel.PlaceAt(…, pushUndo)` | 8ad2378 |
> | P0-10 右键属性路由 | `CanvasMenuTarget.cs` / `EditorForm.WithMenuTarget` / `ShowInstanceProperties` | 8ad2378 |
> | P0-11 备份轮转 | `EditorDocument.BackupWithRotation` / `RotateBackups` / `CleanupStaleBackups`（300s 节流、保留 10 份） | 8ad2378 |
>
> 已知未覆盖：自动拼接不接桶填充、无「自动学习」；4×4 角映射保守；备份峰值约 187MB/章。

#### P0-1 选中对象没有键盘变换体系（改尺寸/旋转/翻转/轴锁定/精细步进全缺）

- **Lönn 规范**：S13/S14/S15/S16/S17 + P6-P9 —— `Q/E/A/D` 改宽高、`L/R` 旋转、`V/H` 翻转、`Shift+V/H` 翻转整个选区、按住 `Ctrl` 变 1px 精细步进；`Shift`+拖动=轴锁定（S11）。
- **MER 现状**：`ProcessCmdKey`（`EditorForm.cs:3342-3428`）无 Q/E/A/D/L/R 的变换分支（L/R 还被直线/矩形工具占着）；`MoveDrag`（`CanvasPanel.cs:1300-1326`）无 Shift/Ctrl 分支；`grep Rotate`、`grep Flip` 在 `EditorForm.cs` **0 命中**。变换只能：拖动（吸附网格）+ 属性面板数字框（`EditorForm.cs:1563-1847`）。
- **用户可感知**：摆一排砖/对齐一个物件要反复「拖 → 点属性框 → 输入数字 → 回车」，批量摆放基本没法做。
- **实现要点**：
  1. `EditorDocument` 新增 `TransformSelection(int dx, int dy, int dw, int dh, int rotateDeg, bool flipH, bool flipV)`：遍历 `RoomEdit.Instance` 选择集，实例改 `X/Y + ScaleX/ScaleY + Rotation`（GMS2 实例没有独立宽高，宽高=精灵尺寸×缩放），原生 tile 改 `X/Y + Width/Height/Flags`。统一 `PushUndo` + `MarkDirty` + `RefreshRoom`。
  2. `EditorForm.ProcessCmdKey` 的 `_canvas` 分支（`EditorForm.cs:3395-3426`）里加：`Q/E` → `dw=∓8`（`Ctrl` 时 ∓1）、`A/D` → `dh`、`R/L` → `rotateDeg=±90`、`V/H` → flip；`Shift+V/H` → 镜像整个选区（把每个对象的 X 关于选区中心翻转）。**注意与现有工具字母键冲突**：`V/H/L/R/E` 已被工具占用（`EditorForm.cs:3395-3426`），建议改成「选中集非空时优先变换、为空时切工具」或把工具键改成数字键（见 P0-8）。
  3. `CanvasPanel.MoveDrag`：`Shift` 时比较 `Math.Abs(dx)` 与 `Math.Abs(dy)` 只保留较大的轴（轴锁定）；`Ctrl` 时不做网格吸附、按 1px 计。
- **工作量**：M（难点是键位冲突与「宽高」语义映射，不在逻辑本身）

#### P0-2 没有「中键克隆」（复制一个对象得先 Ctrl+C/Ctrl+V 或 Ctrl+D）

- **Lönn 规范**：P5 —— 中键直接克隆光标下对象。
- **MER 现状**：中键 = 平移，`CanvasPanel.cs:1130` `panStart = e.Button == MouseButtons.Middle || ...`。复制只能 `Ctrl+D`（菜单「再制」）/ `Ctrl+C`+`Ctrl+V`（`EditorForm.cs:3360-3394`、`EditorDocument.cs:587`）。
- **用户可感知**：铺一排同样的物件（DELTARUNE 地图里最常见：栅栏/箱子/火炬/存档点）每一步都要三次按键或切到菜单。
- **实现要点**：`CanvasPanel.OnMouseDown`（1118-1195）中键分支加命中测试：`Pick(...)` 命中实例 → 走 `EditorDocument` 现有的再制逻辑（`Ctrl+D` 对应方法）后 `SelectOnly(新实例)` 并进入拖动状态；未命中（或中键拖动超过 3px）才平移。也可保留「中键拖=平移、中键单击=克隆」的判定，避免破坏现有平移手感。
- **工作量**：S

#### P0-3 重叠对象选不中下层（没有「重复点击循环穿透」）

- **Lönn 规范**：S2 —— 左键连续点击同一位置，在选择集里按「小→大」循环。
- **MER 现状**：`Pick`（`RoomGeometry.cs:48-65`）按层深度遍历、命中第一个就 `return`，永远只能选最上面那个。
- **用户可感知**：原版地图大量「物件叠在物件上」（NPC 在墙边、门在装饰后），下层对象**无法用鼠标选中**，只能靠属性面板/资源浏览器找实例 id——这是硬伤。
- **实现要点**：把 `Pick` 拆成 `PickAll(x,y) → List<Instance|NativeTile|Sprite>`（按 `Math.Min(...)` 同一套深度比较，全部命中按从大到小排序）；`StartSelect`（1197-1241）缓存 `_pickCycle` + `_pickCycleIndex` + `_pickCycleAnchor`，同一锚点（±2px）再次点击时 index++ 取模。注意与「拖动」区分：按下后移动超过阈值才算拖动，否则抬键后保留循环上下文。
- **工作量**：M

#### P0-4 没有「选中所有相似对象」（批量改同种 tile / 同种对象）

- **Lönn 规范**：S5/S6 —— `Shift`+双击选中所有相似，`Ctrl+Shift`+双击更严格。
- **MER 现状**：grep `SelectAllSimilar` / `SelectSimilar` / `相似` 全目录 **0 命中**。只有 `Ctrl+A` 全选、`Ctrl+I` 反选。
- **用户可感知**：想「把这个房间里所有 obj_xxx 一起挪 8px」「把这一批草地图块统一换掉」——做不到，只能一个个点或全选（会把别的也带走）。
- **实现要点**：`CanvasPanel` 加 `MouseDoubleClick`（或在 `OnMouseDown` 判 `e.Clicks == 2`）；命中对象后按「相似键」遍历当前房间：实例 = `(ObjectIndex, ScaleX, ScaleY, Rotation, 图层)`；原生 tile = `(TileID, Flags, 图层)`；瓦片笔刷 = `(源矩形, tileset)`。`Ctrl+Shift` 版本忽略「旋转/缩放/图层」只比对象类型。命中集走 `SelectMany(hits, shift)`（`CanvasPanel.cs:1327-1372` 已有）。
- **工作量**：M

#### P0-5 多选时属性面板不能编辑（只能删除 + 对齐）

- **Lönn 规范**：S13/S14 + N2 —— 多选后直接改属性、键盘变换；属性窗独立。
- **MER 现状**：`RebuildInspector`（`EditorForm.cs:1563-1847`）多选态只有「删除 + 8 个对齐按钮（左/居中X/右/顶/居中Y/底/分布X/分布Y）」。
- **用户可感知**：选中 20 个物件想把它们宽度统一、或者把旋转归零——只能一个个改。
- **实现要点**：`RebuildInspector` 多选态里加一组「批量字段」：X/Y/缩放X/缩放Y/旋转/颜色/图层。取值规则：所有对象值相同就显示该值，不同就显示空并在输入框加占位提示；写入时只改用户改过的字段（避免把不同值抹平）。底层在 `EditorDocument` 加 `TryGetUniform<T>` / `SetAll<T>` 辅助方法。
- **工作量**：M

#### P0-6 瓦片没有自动拼接 / 邻接补全（画 tileset 主流程）

- **Lönn 规范**：B4/B5 —— 放一块即自动补 8 邻接邻居；基于 tileset 掩码自动出四象限。
- **MER 现状**：`AutoTile`/`autotile`/`自动瓦片`/`自动拼接` 全目录 **0 命中**；`addNeighborIfMissing`/`addMissingNeighbors`/`邻接` **0 命中**。落笔即写单块，`CanvasPanel` 的 `TilePaint` 只做刷子重复。
- **用户可感知**：DELTARUNE 原版地图的草地/水面/砖墙都是**边缘成套**的，手工一块块挑变体画一条边几乎不可行——这是「画得出像样的地图」与「只能改现有地图」的分水岭。
- **实现要点**（**不建议照搬 Celeste 的 tileset 掩码数据格式**，DELTARUNE tileset 没有那份元数据，见 §4.5）：
  1. 新增 `mapedit/src/ntl-mapedit/AutoTile.cs`：规则 = 「目标 tile → 8 邻域应出现的 tile 集合（或 3×3/4×4 拼接块）」；规则存 `Neutraled/editor/autotile/<tileset>.json`。
  2. **规则来源 A（自动学习，DELTARUNE 特有优势）**：扫描 data.win 里所有原版房间，统计 `(tileId, 方向) → 邻居 tileId` 频次，取高频组合生成候选规则，再由用户在 `TilePaletteDialog` 里确认/删减。原版房间就是现成的训练集，这是 Lönn 做不到的。
  3. **规则来源 B（手工）**：在 `TilePaletteDialog`（`TilePaletteDialog.cs:238-242` `PickedNative`）里加「设为 3×3 拼接块」入口，用户框选一批 tile 标注中心/边缘。
  4. 落笔后调用 `FixNeighbors(room, x, y, layer)`：只重算受影响格与其 8 邻域，若该格有规则则替换成匹配的变体；重复直到稳定（限深 2 层）。
  5. 开关：编辑器菜单「视图 → 自动拼接」（默认关，避免误改原版地图）。
- **工作量**：L（规则学习 + 落笔重算 + UI 标注，可分两期：先手工规则表，再自动学习）
- **实现状态（2026-11-18）**：第一期（P0-6a）已落地 —— `AutoTile.cs`（规则纯逻辑 + JSON 读写 + 邻域补空 BFS 限深 2）、`AutoTileRuleDialog.cs`、`TilePaletteDialog` 右键拖框选 3×3/4×4 后「设为拼接块…」、视图菜单「自动拼接（落笔后按规则补邻域空格）」默认关、`EditorDocument.FixAutoTileNeighbors`（与落笔共用一条 undo）。提交 fc4576b。
- **仍缺（P0-6b，下一批）**：①**规则来源 A 未实现** —— `Neutraled/editor/autotile/` 目录当前不存在、零规则文件，所以默认状态下打开「自动拼接」实际什么都不做，等于空功能；②桶填充（`BeginTileFill`）未接自动拼接；③4×4 角映射保守（只取紧邻中心一圈）。
- **P0-6b 方案建议**：实现「从房间选区学习规则」—— 用户在**原版已画好**的地图上框选一块区域，扫描区域内每个 `(中心 tile, 8 邻接)` 组合、按频次聚合成规则（邻域取众数、剔除低频噪声），写进 `<tileset>.json`。这条路径不需要猜 tileset 元数据，完全以原版美术为证据，与 §4.4 的谨慎原则一致。

#### P0-7 瓦片的翻转/旋转标志不能编辑（只读）

- **Lönn 规范**：P9/S16 —— `V`/`H` 翻转（Celeste tile 也有旋转翻转）。
- **MER 现状**：渲染侧支持（`GameData.cs:203-225` `FlagsToRotateFlip`），Inspector 里原生 GMS2 tile 只**显示** `Flags`（`EditorForm.cs:1610-1616` 起的原生 tile 态），没有写入口；`grep Rotate`/`Flip` 在 `EditorForm.cs` 0 命中。
- **用户可感知**：GMS2 的 tileset 里很多块是靠「翻转/旋转复用」的（省图）。MER 只能复制原 tile 现有 flags，不能把一块普通砖翻成镜像砖——想改边角只能去原版地图里找一块已经翻好的复制过来。
- **实现要点**：`RoomEdit` 的原生 tile 结构加 `Flags` 读写（现有代码已能读，补 setter + `MarkDirty`）；`RebuildInspector` 原生 tile 态加 3 个切换按钮（水平镜像/垂直镜像/90°旋转）；`CanvasPanel` 加键位（与工具键冲突，建议 `Shift+R`/`Shift+V`/`Shift+H` 或 P0-8 重构键位后给 `V/H/R`）；写回时按 GMS2 tile flags 位（bit 30 mirror / bit 29 flip / bit 28 rotate 的组合，参照 `GameData.cs:203-225` 的反向映射）。
- **工作量**：S–M

#### P0-8 键位硬编码、无设置窗口、无数字键选工具（键盘流用户的第一道墙）

- **Lönn 规范**：G18/N1/T2 —— 所有 keybind 可在 Settings 窗口或配置文件改；工具用 `1-9`。
- **MER 现状**：键位写死在 `ProcessCmdKey`（`EditorForm.cs:3342-3428`）与工具按钮 `Keys` 参数（`EditorForm.cs:419-481`）；`帮助 → 快捷键…` 只是 `MessageBox`（`ShowHelp`，`EditorForm.cs:3277-3314`）；工具键是字母（V/H/B/X/T/R/L/C/E/K/S）。
- **用户可感知**：从 Lönn/Tiled 迁移过来的人手指完全不听使唤；而且字母键已经和「变换键」（P0-1）冲突，不改键位体系 P0-1 也做不干净。
- **实现要点**：
  1. 新增 `mapedit/src/ntl-mapedit/MapeditKeymap.cs`：`Dictionary<Command, Keys>`，默认表内同时内置「字母工具键」与「数字 1-9 工具键」，读写 `Neutraled/editor/keymap.json`。
  2. `ProcessCmdKey` 改成「查表 → 派发到 `Command` 枚举 → switch」，把现有 3342-3428 的硬编码搬进 `ExecuteCommand()`。
  3. 新增 `EditorSettingsDialog`（WinForms 表格，双击单元格按键捕获），含：工具键、步长（8/1）、自动备份间隔、自动拼接开关、默认章节。
  4. 菜单「编辑 → 编辑器设置…」+ 「帮助 → 快捷键…」改为打开该窗口的快捷键页。
- **工作量**：M

#### P0-9 放置工具不能拖动连续放置（只能一格一点击）

- **Lönn 规范**：P1/P4 —— 左键放置、按住可拖出多个/或拖出尺寸。
- **MER 现状**：`PlaceAt`（`CanvasPanel.cs:1392-1418`）只在 `MouseDown` 调用一次；`MouseMove` 无 `Placing` 状态。
- **用户可感知**：摆一排椅子/栅栏要连点 N 次，且每次都要确认没放歪。
- **实现要点**：`CanvasPanel` 加 `_placing` 状态：`Place` 工具左键按下 → `PlaceAt` 并置位；`OnMouseMove` 里若置位且跨过 `GridSize` 阈值 → 再 `PlaceAt` 一次（去重：同一格只放一次，用 `HashSet<(int,int)>` 记录本次拖动已放格）；抬键清位。单次点击仍是单个放置，兼容现有行为。
- **工作量**：S

#### P0-10 属性面板「右键即开」的路由被战斗/对话菜单占用

- **Lönn 规范**：P3/S9 —— 右键=打开光标下对象属性窗。
- **MER 现状**：右键先 `Pick`+`SelectOnly`（`CanvasPanel.cs:1171-1180`），再弹**战斗/对话/剧情**菜单（`EditorForm.cs:2753-2819`）。属性在右侧固定面板里出现。
- **用户可感知**：右键弹出的不是「这个东西有哪些字段」，而是「你要给它挂什么 mod 内容」——**mod 概念被摆在通用编辑动作之前**。老用户能适应，新用户会以为右键只能编辑战斗/对话。
- **实现要点**：调整 `BuildCanvasContextMenu`（2753-2819）结构：顶部加「属性…」（选中对象 → 聚焦右面板对应字段或弹轻量属性浮窗），然后是「编辑战斗/对话/剧情」「高级 ▸ 强制添加」；把「编辑本房间原版对话」移到房间级分组（它不属于实体）。纯菜单重排 + 焦点管理，不动能力逻辑。
- **工作量**：S
- **注（2026-11-17，并行任务 task-1 之后复核）**：「右键作用于光标下实体」这部分**已修好**：`CanvasPanel.cs:1171-1180` 把命中实例作为 `hitRight` 传给 `ContextRequested`；`BuildCanvasContextMenu`（`EditorForm.cs:2753-2819`）用 `_canvasMenuTarget` 快照、在每次 `Opening` 重新 `Resolve`（见 `EditorForm.cs:2748-2751` 注释、`2825` `WithMenuTarget`），菜单打开期间选择变化也不会改错目标。**本条剩的问题是「菜单里没有属性入口」**，按纯菜单重排估即可。

#### P0-11 没有自动备份轮转（只有首次保存留一个 .bak）

- **Lönn 规范**：N4 —— `backups.lua` 按 `backupRate` 定时备份、按 `maximumFiles` 轮转。
- **MER 现状**：`EditorDocument.cs:1271-1273`：只在保存时写一次 `.bak`，且 `if (!File.Exists(bak))` 意味着**第二份备份永远不会产生**。grep `AutoSave`/`自动保存` 0 命中。
- **用户可感知**：一旦误操作+保存，`.bak` 内容还是第一次保存前的老状态（甚至可能是空的/不同版本），等于没有救援。而 MER 是直接写 `data.win` 整包的编辑器，一次错误保存的代价很高。
- **实现要点**：`EditorDocument.Save` 里把单份 `.bak` 改成 `backup/<文件名>.<yyyyMMdd-HHmmss>.bin` 轮转 + `maximumFiles`（默认 20）裁剪；再加 `System.Windows.Forms.Timer` 按「N 分钟内有改动」触发定时快照（对应 Lönn 的 `backupRate`）；菜单「文件 → 打开备份目录」。

### 3.2 P1 — 常用效率

| # | 差距 | Lönn 依据 | 实现要点（文件:行 + 做法） | 量 |
| --- | --- | --- | --- | --- |
| P1-1 | **无图层锁定**（只能隐藏，不能锁） | View 的层开关隐含「锁一层防误改」 | grep `Locked` / `锁定` 全目录 0 命中。给 `RoomEdit` 层结构加 `IsLocked`；`CanvasPanel.Pick` / `EraseAt` / 框选（`RoomGeometry.cs:48-65`、`CanvasPanel.cs:1327-1372`）跳过锁定层；左侧图层列表加锁图标（`EditorForm.cs:600-625` 图层列表 + 与 `DrawRoomRow` 同款 owner draw） | S |
| P1-2 | 无「按类型批量显示/隐藏」 | View 菜单 Foreground Tiles / Background Tiles / Entities / Triggers / Decals 六组开关 | 视图菜单加两个复选：「全部图块层」「全部实例层」，遍历 `room.Layers` 批量设 `IsVisible`。改动点 `EditorForm.cs:202-337`（菜单）+ 图层列表重建 | S |
| P1-3 | 菜单里没有 Recent | File → Recent | 底层已有 `RecentStore`（`StartupTarget.cs:9`，`EditorForm.cs:1325` 记录）。文件菜单顶部加「最近打开 ▸」（**对齐 Lönn 默认 8 条**：`defaults/config/editor.lua` `recentFilesEntryLimit = 8`；存 `Neutraled/editor/recent.json`），点即 `OpenPath` | S |
| P1-4 | 无全屏 | F11 | `EditorForm`：`FormBorderStyle=None` + `WindowState=Maximized` 切换，`F11` 进 `ProcessCmdKey`（3342-3428） | S |
| P1-5 | 无 Ctrl+加号/减号缩放键 | Ctrl+= / Ctrl+- | `ProcessCmdKey` 加 `Ctrl+Oemplus` / `Ctrl+OemMinus` → `_canvas` 缩放（按钮逻辑已有，`EditorForm.cs:419-481`） | S |
| P1-6 | 房间列表不能多选/拖拽排序 | R4 房间列表 | `ListBox`（`EditorForm.cs:17`）改 `SelectionMode=MultiExtended` 先支持多选 + 批量删除/复制；拖拽排序改的是 `data.win` 里 room 的**顺序**（会影响默认起始房间），需先核对 `RoomEdit` 写回路径，**建议后置** | M |
| P1-7 | 房间列表没有缩略图 | R4 | `DrawRoomRow` 已是 owner-draw（`EditorForm.cs:557`）；加一列 32×32 缩略图，用 `RoomRender.cs` 渲染并缓存 | M |
| P1-8 | 撤销栈无上限、无历史列表 | Edit→Undo/Redo | `EditorDocument.cs:28` `Stack<RoomSnapshot>` 无限增长（每次整房间快照，大房间吃内存）。对齐 Lönn：给快照加 `description`（Lönn 有，见 §1.12 U2；MER 的 `UndoLabel` 只有房间名，`EditorDocument.cs:672`）、加可配置上限（Lönn `historyEntryLimit` 默认 false 但可配）、菜单「编辑 → 撤销历史…」列最近 N 条 | S |
| P1-9 | 没有操作反馈队列 | N6 通知系统 | 目前只有状态栏一行（`EditorForm.cs:1528-1534`）。保存/生成 mod/导出完成给轻量 toast 或状态栏 3 秒高亮；失败明细仍走 ToolTip（`EditorForm.cs:4205` 已有） | S |
| P1-10 | 不能导出房间/选区为图片 | Map → Save Map Image | `RoomRender` 已能把房间画到位图；加「房间 → 导出房间图片…」PNG（含网格/辅助对象开关）。纯复用渲染路径 | S |
| P1-11 | 选择集缺少可见反馈 | S8 + 状态栏 | 状态栏显示「已选 N 个实例 / M 块瓦片」；`Ctrl+Shift+A` 清空选择进 `ProcessCmdKey`（3360-3394）。改动 `EditorForm.cs:1528-1534` | S |
| P1-12 | 主菜单/字段缺 tooltip | G19 | 已有 ToolTip 基础（`EditorForm.cs:36,83`）；给 `BuildMenu`（202-337）生成的 `ToolStripMenuItem` 统一挂 `ToolTipText`；Inspector（1563-1847）每个字段挂说明 | M |
| P1-13 | 无「当前笔刷预览 / 最近使用」 | B3 + Lönn 工具面板显示当前材质 | 主工具条末尾（`EditorForm.cs:419-481`）加 32×32 当前笔刷缩略图 + 最近 8 个；`TilePaletteDialog`（440 行，非模态）选中即更新 | S |
| P1-14 | 「适应窗口」只按房间尺寸，不按内容 | G15（Lönn 的缩放是内容驱动） | `CanvasPanel.cs:146 FitToView()` 改为按「当前房间可见图层的实例/tile 包围盒 ∪ 房间矩形」计算，空内容退回房间矩形 | S |
| P1-15 | 瓦片吸管藏在 Alt+左键 | B3 中键吸管 | `CanvasPanel.cs:1121-1195`：中键在**瓦片工具**下=吸管（`PickTileAsBrush`），其它工具=平移；或保留 Alt+左键并加提示文案 | S |

### 3.3 P2 — 进阶 / 完善度

| # | 差距 | Lönn 依据 | 实现要点 | 量 |
| --- | --- | --- | --- | --- |
| P2-1 | 属性字段手写，加字段要改 C# | N3（`ui/forms/` 15 种 widget 自动生成） | 不做全量数据驱动；折中：把 Inspector 控件抽成 `AddField(...)` 工厂（`EditorForm.cs:1563-1847` 已有 `AddReadonly`/`AddHint` 雏形），字段定义收敛成表，为将来「从 data.win 的 object var definitions 生成属性」铺路 | M |
| P2-2 | 没有按分类过滤实体 | View → Trigger Categories | 对应 DELTARUNE：按对象名前缀/功能分类（战斗/对话/过场/机关…），对象列表（`EditorForm.cs:822` `_objFilter` 已有筛选框）加分类下拉；画布按分类上色标 | M |
| P2-3 | 没有依赖检查 | Map → Dependencies | 对应物是 mod 的 `mods.json` 依赖（`ModsManifestDialog.cs`）：检查「引用了别的 mod 的资源但没声明依赖」并在保存时警告 | M |
| P2-4 | 无多语言 | `ui/lang/en_gb.lang`（11527 B）+ 语言热重载 | MER 全硬编码中文。分两步：先把界面字符串抽到 `Strings.cs`（不改行为），再考虑 en 语言包 | L |
| P2-5 | 只有深色主题 | themes light/lighter/dark | `Theme` 已集中（`EditorForm.cs` 大量 `Theme.*`），抽 `Theme.Load(path)` 读 json；`docs/THEMES-LANGS.md` 已有主题文档可复用 | M |
| P2-6 | GUI 内没有控制台 | Debug → Test Console | 把 agent 模式的 66 条命令（`Program.cs`，见 `docs/AGENT_PROTOCOL.md`）接成底部面板；价值中等（外部 agent 已能驱动，GUI 控制台主要方便现场调试） | M |
| P2-7 | 没有按内容批量替换 | —（Lönn 也没有，但 GMS2 场景很需要） | 「房间 → 批量替换图块…」：指定源/目标 tile 或对象，全房间或全章节替换；先配合 P0-4 相似选择再替换 | M |
| P2-8 | 房间级统计只在 Inspector 底部 | — | 已有「实例数/图块数/图层数」（`EditorForm.cs:1842-1844`）；可扩成「章节统计」窗口（空房间、实例数异常、未使用图层），属于数据质检 | M |

---

## 4. 不建议照搬的项（Celeste 概念在 DELTARUNE/GMS2 下没有对应物）

这一节是本盘点最重要的判断。用户的要求是「功能完整度对齐 Loenn」，但**多数 Lönn 功能是建立在 Celeste 的 map 数据结构上的**（地图 = 按世界坐标摆放的房间数组 + tileset 元数据 + Lua 定义的 entity/trigger）。DELTARUNE 是 GameMaker Studio 2 项目，房间是**互不相关的独立资源**，tileset 没有邻接元数据，实体行为写在 GML 事件里。照搬形状而没有数据支撑，只会做出一个点不动的按钮。

### 4.1 地图视野与「房间坐标」（最容易被误判为「MER 缺失」的一项）

| 项 | Celeste / Lönn | DELTARUNE / GMS2 |
| --- | --- | --- |
| 房间的位置 | 每个 Room 有 `x,y`，同一世界坐标系 | Room 是独立资源，**没有 x/y** |
| 房间过渡 | 房间直接相邻 + 各有一个 Player spawn（README L162） | `room_goto` / 转场脚本 / 事件决定 |
| 地图视野 | 把所有房间按坐标画在同一画布，可拖、可缩放（`tools/room.lua:18-29` 的 placement/selection 两模式、`Alt+方向键` 8px 移动、`Zoom to Extents`） | 无对应概念 |
| MER 现状 | — | 房间列表 + 按剧情流程排序（`ShowHelp` L3277-3314）+ 缩略图缺失 |

**结论**：**不做「地图画布」**。硬做只能画一排缩略图，不是 Lönn 那个东西。

**替代方案（推荐按此顺序）**：
1. **房间列表升级**（P1-6/P1-7）：缩略图 + 多选 + 章节分组，这是「看得见地图全貌」的可行形态。
2. **房间转移图**（新建议，价值高）：MER 已经能反编译原版事件代码（`VanillaCode.cs` 1388 行、`VanillaCodeDialog.cs`、`DumpCode.cs` 513 行）。扫描所有房间的事件代码里 `room_goto(` / `room_goto_next(` 的目标，做成「房间流转图」（谁通向谁），这才是 Lönn 地图视野真正提供的**信息**——「我从哪来、能去哪」。
3. 章节总览：把「主线顺序」可视化成一条流程条（已有排序逻辑可复用）。

### 4.2 Stylegrounds（视差背景）

- **Lönn**：`ui/windows/stylegrounds_window.lua`（27663 B）；列表顺序即深度，`Alt+方向键` 重排；每层 texture / scroll x/y / speed / color / alpha / fade。
- **GMS2 对应物**：Room 的 **background layer**——有 sprite、`tile x/y`、`stretch`、`hspeed/vspeed`（自动滚动）、平铺、blend 颜色、可见性。MER 已经支持其中大部分：背景层精灵 + 可见 + 水平/垂直平铺 + 拉伸铺满 + 背景色（`EditorForm.cs:1778-1847` 房间属性区）。
- **结论**：**不要发明 stylegrounds 概念**（GMS2 引擎会忽略它）。要做的是把「背景层」在 MER 里升级成一等公民：多背景层列表（可拖动排序=深度）、每层参数表单、画布内的视差预览（滚动时按 `hspeed/vspeed` 偏移）。这才是同一件事的 GMS2 表达。

### 4.3 Entities / Triggers / Decals 的数据驱动层

- **Lönn**：placement 工具有 4 个 layer：`entities` / `triggers` / `decalsFg` / `decalsBg`（`tools/placement.lua:20-56`）；entity/trigger 的定义在 `entities.lua`（45268 B）与 `triggers.lua`（25865 B）里，属性表单由元数据自动生成（`ui/forms/`）；trigger 有**节点列表**（`N` 加节点，S18）。
- **GMS2 对应物**：房间里的「实体」= object instance；「属性」来自 object 的 variable definitions，但 DELTARUNE 大量行为写在 GML 事件里，没有可枚举 schema；「trigger」≈ 一个带范围判定的 object；「decal」≈ 不参与碰撞的实例或 tile 层。
- **结论**：**不做「Lua 定义 + 自动表单 + 节点」这一整套**。理由：① 没有可靠 schema 可自动生成表单（代价极高、收益低）② 引入 Lua 运行时与 MER 的纯 C# 架构冲突 ③ 用户诉求是改地图，不是搭 entity 框架。
- **值得吸收的两点**：
  1. **工具自带 layer 记忆**（T3）：MER 已有全局 `TargetLayer`（`EditorForm.cs:606-610`），把它按工具记忆（放实例记住实例层、画瓦片记住瓦片层）成本极低、体验提升明显。
  2. **「选中即改属性」**（P0-5/P0-10）：Lönn 的核心不是数据驱动，而是**选中后立刻能改**。这个必须吸收。

### 4.4 autotiler（自动拼接）——最需要谨慎的一项

- **Lönn**：`autotiler.lua`（12236 B）依赖 Celeste tileset 的 **mask 元数据**：每个 tile 带 8 位邻接掩码与中心/边缘 quad 信息，`checkMaskFromTilesWithBitmask` 直接查表出块。这是 Celeste 引擎/Tiled 生态的约定，数据在 tileset 资源里。
- **GMS2 现实**：tileset 只是「一张图 + tile 尺寸」；tile 只有 id + 3 个变换位，**没有任何邻接元数据**。DELTARUNE 原版的草地/水面边缘是美术手绘的成套图块，不存在「mask」可查。
- **结论**：**不照搬 autotiler 的数据模型**（没有数据源，纯照搬等于空实现）。但「放一块自动配邻居」这个**用户价值**必须给。自研路线（对应 P0-6）：
  1. **从原版地图挖掘规则**：data.win 里有几百个原版房间，tile 的 8 邻接关系是现成的标注样本。统计 `(tileId, 方向) → 邻居 tileId` 的频次，取高频组合作为候选规则。这是 MER **比 Lönn 更强**的地方——规则不是人配的，是从游戏自身学出来的。
  2. **手工规则表**：用户在 `TilePaletteDialog` 里框选 3×3 / 4×4 拼接块，标注中心/边缘，存 `Neutraled/editor/autotile/<tileset>.json`。
  3. **落笔后局部重算**：只重算受影响格 + 8 邻域，限深 2 层，可随时关闭。
- **风险与约束**：DELTARUNE 有些 tile 用随机变体（同 id 不同视觉），自动替换会破坏原版观感 ⇒ 规则必须是**白名单制**（只有用户确认过的 tile 才参与自动拼接），且默认关闭、改动前后可撤销（一次落笔一个 undo 单元）。

### 4.5 Everest / Ahorn 插件与 mod 生态

- **Lönn**：README L150 明确「**不支持 Ahorn 插件**」；L166 建议装 Everest，地图放 `Mods/<mod>/Maps`；`mods.lua`（17760 B）管理 mod 加载。
- **MER**：有 `api/` + `.ntlmod` 包 + `mods.json` + 66 条 agent 命令（`Program.cs`）——扩展点是「数据包 + 外部进程驱动」，不是「编辑器内热加载 Lua」。
- **结论**：**不做编辑器插件系统**（Lua 热重载是 LÖVE 架构的特权，WinForms 里做要自建脚本宿主 + 安全边界，收益远低于成本）。借用它的「清单 + 版本兼容检查」思想，做 **mod 依赖/版本校验**（P2-3）。Ahorn 插件兼容明确不做（Lönn 自己也不做）。

### 4.6 Metadata / Dependencies / Save Map Image

| Lönn 功能 | 数据宿主 | DELTARUNE 对应 | 建议 |
| --- | --- | --- | --- |
| `metadata.lua`（地图 <meta>：作者/版本/依赖/可选 mod） | Celeste map 文件的 `<meta>` 元素 | data.win 里没有等价物；MER 有 `mods.json`（`ModsManifestDialog.cs`）与房间 patch（`RoomPatchApply.cs`） | **不做 metadata 编辑器**；把 mod 清单做扎实（版本/依赖/兼容章节） |
| `dependency_window.lua`（依赖扫描） | entity/trigger 定义引用的资源 | MER 的资源引用在 data.win 与 mod 覆盖里 | 做「依赖校验」（P2-3），不做独立窗口 |
| `map_image.lua` + `Save Map Image` | 地图预览图 | 无 | **值得做**（P1-10）：导出房间/选区 PNG |

### 4.7 Debug 菜单 / Test Console

- **Lönn**：`F5` 重载 entities/triggers、`F7` 重载 tools、`Ctrl+F5` 全部重载、`Ctrl+Shift+F5` 重启 Lönn；`Test Console` 可执行 Lua（`debug_utils.lua` 6286 B）。这些全是**数据/脚本驱动架构**的调试需求。
- **MER**：工具是编译进 C# 的，没有热重载对象；同等能力是 `F5` 重新渲染（`EditorForm.cs:3395-3426`）。
- **结论**：**不照搬 Debug 菜单与 Lua 控制台**。若要做，做「命令面板」（复用 `Program.cs` 的命令分派，P2-6），而不是 Lua REPL。

### 4.8 其它明确不做的

| 项 | 原因 |
| --- | --- |
| `mapcoder.lua` 的地图 `.bin` 编解码 / Tiled 格式兼容 | MER 用 UndertaleModLib 直接读写 data.win，没有中间格式的必要 |
| Ahorn 地图/插件兼容 | Lönn 自己明确不支持（README L150） |
| `mods.lua` 的 mod 运行时加载 | MER 的 mod 是游戏侧概念，编辑器不执行 mod |
| 语言热重载（`Debug → Language Files`） | C# 界面字符串编译期固化；P2-4 的静态语言包足够 |
| 房间 `.bin` 级「99% 保真保存」焦虑（Lönn README L158） | MER 走的是「写回 data.win 整包」路线，不存在只保存 99% 的问题（代价是必须整包写回） |

---

## 5. 建议路线图（按依赖关系排，不是按重要性）

### 第一批：键盘与变换（让编辑器「手感」先动起来）

顺序：**P0-8（键位表 + 设置窗）→ P0-1（选中变换）→ P0-3（点击循环穿透）→ P0-9（拖动放置）→ P0-2（中键克隆）→ P0-10（右键菜单重排）**。

- 必须先做 P0-8：不先把键位抽象出来，P0-1 的 Q/E/A/D/L/R/V/H 会和现有工具字母键正面冲突，做一半会退化成组合键凑合。
- P0-3 独立（`Pick` 拆分），可以并行。

### 第二批：瓦片工作流（本仓库主战场）

顺序：**P0-7（tile 翻转写回，S）→ P0-6a（手工拼接规则表）→ P0-4（相似选择）→ P0-6b（原版地图挖掘规则）**。

- P0-7 是 P0-6 的前置：自动拼接出的变体经常需要翻转，没有写回能力就等于少了半套瓦片。
- P0-6b 依赖 P0-4（先能找出同种 tile，才能验证规则），也依赖 P0-6a 的规则存储格式。

### 第三批：可靠性与边缘体验

顺序：**P0-11（备份轮转）→ P0-5（多选批量属性）→ P1-1/2/3/4/5/8/11/14/15（均 S，可一天内清完）→ P1-6/7（房间列表升级）**。

### 验收方式

MER 自带自检基础设施：`MapeditSelfTest.cs` / `BattleSelfTest.cs`（773 行）/ `NativeTilesSelfTest.cs`（544 行）。建议**每一条 P0 都配一条自检**（无 GUI 跑逻辑），尤其是 P0-1（变换矩阵）、P0-3（命中排序）、P0-6（规则匹配）——这三项纯逻辑，最适合自检锁定。




---

## 附录 A. Lönn 源码证据清单（解包自 Lönn.exe）

路径：`C:\Users\doge_e\AppData\Local\Temp\lonn_src\`。大小用于说明证据规模。

### A.1 工具层（`tools/`）

| 文件 | 大小 | 关键符号 | 证明了什么 |
| --- | --- | --- | --- |
| `tools.lua` | 7208 B | 工具表字段 `name/group/image/layer/validLayers/modes`；可选 `getMaterials/setMaterial/getLayers/setLayer/getModes/setMode`；`addHotkeyScopes` 把 `tools` 与 `tools.<name>` 加进 hotkey scope | 工具是「带 layer/mode 的数据表」而非硬编码分支；每个工具有独立热键作用域 |
| `tools/placement.lua` | 19582 B | `layer=entities`；`validLayers={entities,triggers,decalsFg,decalsBg}`；`placementResizeKeys`（4 组 grow/shrink）；`placementFlipKeys`（itemFlipHorizontal/Vertical） | 放置工具支持 4 个数据层；**放置前后都能键盘改尺寸/翻转** |
| `tools/selection.lua` | 49942 B | 选中变换、吸附、节点、相似选择等；全仓最大的工具文件 | 选择工具是交互主战场（MER 对应物在 `CanvasPanel.cs` + `EditorDocument.cs`） |
| `tools/room.lua` | 18197 B | `tool.name=room`；`manualRoomLogic=true`；`validLayers={}`；`mode=selection`；`modes={placement,selection}` | 房间工具自带「放置/选择」两模式，可在地图层面摆房间 |
| `tools/brush.lua` / `bucket.lua` / `rectangle.lua` / `line.lua` / `circle.lua` / `ellipse.lua` | 2561 / 6113 / 5306 / 5222 / 5500 / 5550 B | 各形状的落笔算法 | 形状工具独立实现（MER 对应 `CanvasPanel.cs:746` `BeginTileShape`、`780` `ShapeCells`、`807` `TileLineCells`） |

### A.2 窗口与表单（`ui/`）

| 文件 | 大小 | 证明了什么 |
| --- | --- | --- |
| `ui/windows/settings.lua` | 22986 B | 有完整 Settings 窗口（键位/编辑器/图形/备份/更新分组） |
| `ui/windows/tools.lua` | 21353 B | 工具面板（右侧竖排 + 当前材质预览） |
| `ui/windows/stylegrounds_window.lua` | 27663 B | Stylegrounds 独立窗口（列表=深度，每层 texture/scroll/speed/color/alpha/fade） |
| `ui/windows/room_list.lua` / `room_window.lua` | 6713 / 12524 B | 房间列表 + 房间配置窗口 |
| `ui/windows/dependency_window.lua` / `metadata.lua` | 14083 / 10620 B | 依赖扫描 / 地图 metadata 编辑 |
| `ui/windows/selection_context_window.lua` | 6492 B | 选区上下文面板 |
| `ui/windows/event_notifications.lua` / `ui/notification.lua` | 10423 / 5044 B | 通知队列（对应 P1-9） |
| `ui/menubar.lua` / `ui/context_menu.lua` / `ui/tooltip.lua` | 13262 / 4102 / 1902 B | 菜单 / 右键菜单 / tooltip 三件套独立实现 |
| `ui/forms/`（boolean/color/decal_texture/hex_color/integer/keyboard_hotkey/keyboard_modifier/list/mouse_button/nil/nodes/number/path/room_name_unique/spacer/string 共 15 种字段 widget） | — | entity/trigger 属性表单是**由数据生成**的 |
| `ui/widgets/`（color_picker/lists/dropdown/field_dropdown/grid/collapsable/separator/tabbed_window/simple_docks） | 16323 / 25147 / — | 通用控件 |

### A.3 核心逻辑（根目录）

| 文件 | 大小 | 关键符号 | 用途 |
| --- | --- | --- | --- |
| `autotiler.lua` | 12236 B | `convertMaskString` / `checkMask` / `checkMaskFromTiles` / `checkMaskFromTilesWithBitmask(tilemask,bitmask,ignoremask,bxor,band)` / `getPaddingOrCenterQuad` / `getMaskQuads` / `getAdjacencyBitmask` / `maskToBitmask` / `maskToIgnoreBitmask` | Celeste tileset 的 8 邻接掩码查表（§4.4 说明为何不能照搬） |
| `backups.lua` | 4947 B | `configs.backups.backupMode/backupRate/maximumFiles`；`createBackup(side,lastChange)`；`cleanupBackups(side)`；`createBackupDevice()` 用 `device.deltaTimeAcc >= device.backupRate` 定时触发 | 周期性自动备份 + 保留上限（P0-11） |
| `brushes.lua` | 9108 B | `placeTileRaw` / `placeTile` / `getTile` / `getTilerMeta` / `getValidTiles` / `cleanMaterialPath` / `getMaterialLookup` / `addNeighborIfMissing` / `addMissingNeighbors` / `updateRender` | 材质制放瓦片 + 8 邻接补邻居（MER 无对应） |
| `selections.lua` | 6634 B | `getSelectionsForItem` / `getSelectionsForRoomInRectangle` / `getContextSelections(room,layer,x,y,selections)` / `orderSelectionsByScore` / `sendContextMenuEvent(selections,bestSelection,room)` | 右键按「分数」挑最佳命中（MER 是 `RoomGeometry.cs:48-65` 直接返回第一个） |
| `entities.lua` / `triggers.lua` / `decals.lua` | 45268 / 25865 / 12561 B | entity/trigger/decal 定义与表单元数据 | 数据驱动实体层（§4.3 说明不照搬） |
| `mods.lua` | 17760 B | mod 加载与依赖 | Everest 生态（§4.5） |
| `celeste_render.lua` | 34817 B | 渲染管线 | 渲染与编辑分离 |
| `tiles.lua` / `map_image.lua` / `mapcoder.lua` | 9106 / 2275 / 7248 B | tile 工具 / 导出地图图片 / .bin 编解码 | 导出图片值得做（P1-10） |
| `snapshot_utils.lua` / `history.lua` | 6733 / 1002 B | 快照与撤销历史 | 与 MER 的 `EditorDocument.PushUndo`（整房间快照）思路一致 |
| `room_hotkey_utils.lua` / `placement_utils.lua` / `tool_utils.lua` / `viewport_handler.lua` / `debug_utils.lua` | 1922 / 5547 / 4654 / 4346 / 6286 B | 房间热键 / 放置工具函数 / 工具函数 / 视口 / 调试 | 支撑模块 |
| `defaults/config/hotkeys.lua` + `standard_hotkeys.lua` | — | 工具数字键 **1=room 2=placement 3=selection 4=brush 5=rectangle 6=bucket 7=line 8=circle 9=ellipse**；房间移动 8 向 ×2 套（8 格 / 1px 精细）；roomResize 8 键默认全不绑定 | §1 快捷键的来源 |
| `lang/en_gb.lang`（L219-281） | 11527 B | File/Edit/View/Map/Room/Debug/Help 菜单项文本 | §1.9 菜单表的来源 |

---

## 附录 B. MER 证据索引（能力 → 符号 + 行号）

均在 `mapedit/src/ntl-mapedit/` 下（行号为盘点时快照，见 §0 行号约定）：

### B.1 界面骨架

| 能力 | 位置 |
| --- | --- |
| 主菜单 | `EditorForm.cs:202-337` `BuildMenu()` |
| 工具栏（11 个工具 + 撤销/重做/保存/适应/缩放） | `EditorForm.cs:419-481` `BuildToolbar()` |
| 左侧面板（房间列表 / 图层 / 对象 / 瓦片 4 个列表 + 筛选框） | `EditorForm.cs:539-625` `BuildLeftPanel()` |
| 右侧属性面板容器 | `EditorForm.cs:733-898` `BuildRightPanel()` |
| 状态栏 | `EditorForm.cs:1134-1178` `BuildStatusBar()`；`SetStatusLine` `EditorForm.cs:1528-1534` |
| 属性面板（五态：瓦片 / 原生 tile / 精灵 / 多选 / 单选 / 无选中=房间属性） | `EditorForm.cs:1563-1847` `RebuildInspector()` |
| 属性面板分区 | 只看选中实体 1576、图块 1584、原生图块 1610、多选批量调整 1659、实例 1689、Mod 战斗 1695、Mod 剧情 1717、Mod 对话 1738、房间 1778、目标图层 1790、背景层 1806、原版房间只读 1817、统计 1839 |
| 快捷键帮助（MessageBox 文本） | `EditorForm.cs:3277-3314` `ShowHelp()` |

### B.2 画布与工具

| 能力 | 位置 |
| --- | --- |
| 工具枚举（11 个） | `CanvasPanel.cs:9` `enum EditorTool` |
| 鼠标按下分发 | `CanvasPanel.cs:1121` `OnMouseDown` |
| 选择（左键 / 框选 / Shift 追加） | `CanvasPanel.cs:1197` `StartSelect`；`1224` `ToggleSelection` |
| 命中（单选，委托 RoomGeometry） | `CanvasPanel.cs:1244` `Pick` → `RoomGeometry.cs:48-65` `PickInstance` |
| 拖动移动（吸附按 GridSize） | `CanvasPanel.cs:1300-1326` `MoveDrag`（吸附 `1307-1308`） |
| 鼠标抬起提交 | `CanvasPanel.cs:1327-1372` `OnMouseUp` |
| 放置 | `CanvasPanel.cs:1392-1418` `PlaceAt` |
| 擦除 | `CanvasPanel.cs:1419` `EraseAt` |
| 平移 | `CanvasPanel.cs:1130` `panStart = e.Button == MouseButtons.Middle ...`；`SpaceHeld` `CanvasPanel.cs:43` |
| 缩放 / 适应 | `CanvasPanel.cs:146` `FitToView`；`167` `SetZoom`；`179` `ZoomBy` |
| 瓦片笔刷落笔 | `CanvasPanel.cs:701` `BeginTilePaint`、`732` `TilePaintDrag`、`673` `CommitTileCells` |
| 形状（矩形 / 圆 / 椭圆 / 直线） | `CanvasPanel.cs:746` `BeginTileShape`、`780` `ShapeCells`、`807` `TileLineCells`、`816` `CommitTileShape` |
| 油漆桶 | `CanvasPanel.cs:831` `BeginTileFill` |
| 瓦片吸管（Alt+左键） | `CanvasPanel.cs:884` `PickTileAsBrush` |
| 瓦片选择工具 | `CanvasPanel.cs:915` `BeginTileSelect` |
| 画布右键菜单 + 条目可用性 | `EditorForm.cs:2753-2819` `BuildCanvasContextMenu`；`EditorForm.cs:2845-2862` `ApplyCanvasEntry` |

### B.3 文档模型

| 能力 | 位置 |
| --- | --- |
| 撤销栈（整房间快照，无上限） | `EditorDocument.cs:28` `Stack<RoomSnapshot> _undo`；`PushUndo` 676；`Undo` 695-702；`Redo` 704；`CanUndo/CanRedo` 670-671；`UndoLabel` 672 |
| 选择集与删除 | `EditorDocument.cs:178` `TileSelectionCount`、`:339` `NativeSelectionCount`、`642` `DeleteSelectedInstances` |
| 剪贴板（实例克隆） | `EditorDocument.cs:587` `_clipboard.Add((RoomEdit.Clone(inst), ...))` |
| 保存备份（单份 .bak，只写一次） | `EditorDocument.cs:1271-1273` |
| 最近文件（仅启动恢复，菜单无 Recent） | `StartupTarget.cs:9` `RecentStore`；`EditorForm.cs:1325` `RecentStore.Record(path)`；`EditorForm.cs:3321` `StartupSettings.ResolveTarget(...)` |

### B.4 输入

| 能力 | 位置 |
| --- | --- |
| 键盘总入口 | `EditorForm.cs:3342-3428` `ProcessCmdKey` |
| 文本框内仍放行的全局键 | `EditorForm.cs:3340-3351` |
| 全局编辑键（撤销 / 保存 / 剪贴板 / 房间 / 图层） | `EditorForm.cs:3360-3394` |
| 画布键（工具字母 / 适应 / 网格 / F5 / 方向键） | `EditorForm.cs:3395-3426`；工具字母 `3399-3409`；Nudge `3421-3424`（默认 ±1，Shift ±8） |
| 空格临时平移 | `EditorForm.cs:3430-3452` `OnKeyDown/OnKeyUp` |

---

## 附录 C. 「没有」的判定记录（grep 0 命中）

判定方法：在 `mapedit/src/ntl-mapedit/`（必要时限定单文件）按关键词 grep，命中数为 0 才写「无」；有命中时逐条读上下文，确认是否真是同名能力。

| 关键词 | 范围 | 命中 | 结论 |
| --- | --- | --- | --- |
| `AutoTile\|autotile\|自动瓦片\|自动拼接` | 全目录 | **0** | 无自动拼接/邻接塌陷（§2.5 B5、P0-6） |
| `SelectAllSimilar\|SelectSimilar\|相似` | 全目录 | **0** | 无「选中所有相似对象」（§2.4 S14/S15、P0-4） |
| `AutoSave\|自动保存\|自动备份` | 全目录 | **0** | 无周期性自动备份（P0-11）；只有保存时单份 `.bak`（`EditorDocument.cs:1271-1273`） |
| `Flip\|Rotate` | `EditorForm.cs` | **0** | 界面无翻转/旋转命令（§2.4 S13/S16、P0-1）；渲染侧有 `GameData.cs:203` `FlagsToRotateFlip` |
| `Clone` | `CanvasPanel.cs` | **0** | 画布无克隆动作（P0-2）；克隆只在 `EditorDocument.cs:587` 的剪贴板里 |
| `UndoLimit\|MaxUndo\|撤销上限` | 全目录 | **0** | 撤销栈无上限（`EditorDocument.cs:28`） |
| `中键\|Middle` | `CanvasPanel.cs` | 1（`1130` `panStart`） | 中键唯一用途是平移（§2.3 P4、P0-2） |
| `Locked\|锁定` | 全目录 | 9 | **均非层锁定**：`EditorForm.cs:41/187/2751/2815/3532`、`CanvasPanel.cs:1174`、`MapeditSelfTest.cs:383/416/429` 全是「右键目标锁定」（菜单作用对象）⇒ 层锁定仍为**无**（§2.8、P1-1） |
| `GridSize` | `CanvasPanel.cs` | 5（`37` 定义默认 8、`267`、`1113` 吸附、`1307-1308` 拖动吸附） | 网格吸附存在，但无「Ctrl 精细步进」（§2.4 S12、P0-1） |

**反向核对**：凡是写「有」的条目，§2 表里都给了菜单项文本或函数名，可点击/可调用复现，不是只看字符串存在。


