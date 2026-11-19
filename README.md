# Neutraled (ntl)

> DELTARUNE 的 **Everest 式 mod 管理器 / API** —— 让所有 mod 平等叠加，**永不修改原版文件**。

```
                    ┌──────────────┐
   任意 mod  ──────▶ │  Neutraled   │ ──────▶  改动后的 data.win（可一键还原）
   （原生/传统/Kristal）│  注入 + 叠加  │
                    └──────────────┘
```

## 三条不可动摇的原则

1. **所有 mod 平等** —— 没有“主 mod”，没有特权
2. **不碰原版文件** —— 原版 `data.win` 备份到 `Neutraled/backup/`，卸载即完整还原
3. **保留 Steam 计时 / 云存档 / 成就** —— 启动始终走 Steam（`steam://rungameid/1671210`）

## 快速开始

```powershell
# 安装（自动检测 Steam 库；也可 --game "<游戏目录>" 手动指定）
ntl-gui.exe --install

# 部署（务必 root + 章节都做，否则游戏停在章节选择器跑的是旧代码）
ntl-gui.exe --deploy --chapter root
ntl-gui.exe --deploy --chapter chapter4

# 启动后游戏内按 F2 打开控制台：help / mods / hooks / profile / lang zh
# 游戏内「设置」菜单第 6 行多出「Mod 设置」（与官方项同款，打开后是原生二级菜单页）：章节 / 已加载模组 / 界面语言 / 重新部署并重启
ntl-gui.exe --uninstall      # 完整还原
```

## 更新日志（1.2.1 / 2026-11-18）

- **修 `--make-bside` 在真实存档上不生效**：B 面除了 `flag[915]`/`flag[916]`，还受 `scr_sideb_checkencounters()` 制约 —— `obj_weirdroute_manipulator.gml:706` 每帧检查 19 个「A 面遭遇战打过」的标记（531–535 / 538 / 553–556 / 559–567），值不是 0 也不是 6 就把 `flag[916]` 置 1，B 面当场作废（现象＝改完存档进游戏毫无变化）。现在 `--make-bside` 会把这 19 个标记一起清零，读回校验也检查 `flag[531]==6`。真机验证：改槽 2 → 读档进游戏 → `915=20 / 916=0 / phase=4`，豪宅入口重新出现 `obj_forcefield` ×2。详见 `docs/BSIDE_AB_TEST.md`。
- **Agent 模式（`tools/agentctl.py`）新增自动恢复能力**：`is_frozen()`（按 `state.json` 的 mtime 判崩溃，不看内容 —— 撞 Code Error 时旧内容还在）、`wait_room()`、`relaunch(chapter, slot)`（杀进程 → Steam 启动 → 选章 → 选槽 → 进游戏；实测从存档界面 15.5 s、崩溃后 111 s），CLI 增加 `frozen` / `restart`。`docs/AGENT_PROTOCOL.md` 补 §8 第 16–18 条（心跳 30 s 超时会让 `input` 静默失效；`state()` 的 `flags` 不是实时值，要用 `eval`）。
- **B 面 A/B 实测（ch2 mansion 47 间，agent 自动跑完）**：8 间有确定性差异 —— `room_dw_mansion_entrance` 的 `obj_forcefield`、`room_dw_mansion_dining3` 的 `obj_marker` 58→2、`room_dw_mansion_tasquePaintings` 的爪印 5→29、`room_dw_mansion_top` 的背景线条与 marker 等。方法（`warp raw` + A 面 `flag[531]=0` + 用 `eval` 读真值）与全部结果见 `docs/BSIDE_AB_TEST.md`。
- **代码工作区并入地图编辑器（MER）**：`F8`（或点画布上方「地图 | 代码」）把中心区切到代码视图 —— 左侧文件树（`live` / `mods` / `docs`）、中间带语法着色与行号的编辑器（默认折行；`Ctrl+S` 存脚本而不是 data.win；`Ctrl+Space` / `Ctrl+J` 补全，符号表来自 `api-registry.json`，实测 2373 个）、底部 `dr-api.log` 实时日志；工具栏含新建/打开/保存/刷新/补全/热重载（写 `reload.flag`）/打开目录/日志。着色顺序注释 → 字符串 → 关键字 → 内建函数 → 命名空间函数 → 数字（深色配色）。注意：**上色期间 RichTextBox 会触发 TextChanged**，已屏蔽，否则打开文件即被当成「未保存改动」。自测 `mapedit-test` 829 → **845 PASS**。详见 `docs/MER_CODE_WORKSPACE.md`。
- **原版代码只读入口（MER 代码工作区）**：代码视图左树顶部多一个 `原版代码（只读）· chN` 分支，与 `live` / `mods` / `docs` 分开并标橙。点「导出原版」把当前 data.win 用 `mapedit dump-code` 在后台反编译到 `%APPDATA%\Neutraled\mapedit\vanilla\chN\`（ch2 实测 3559 个文件 / 14.5 MB，约 40 秒，可复用；文件已存在就直接用），树按需展开（三千文件不预加载）；双击/Enter 打开后沿用同一套编辑器（着色、行号、折行、补全），但**只读**：`Ctrl+S` 只提示「原版代码是只读的」，不写盘也不改 data.win，且**不参与脚本 dirty 与 data.win dirty**（关闭窗口/切视图不会问「要不要保存」）。定位：顶部过滤框按文件名筛（懒加载 + 260 ms 防抖），工具栏「搜原版」扫全章 .gml 全文、结果按 `文件:行` 列在树里，双击直接跳到那一行。同时修掉一个真缺陷：焦点在代码工作区里时，`Ctrl+A`/`Delete` 曾被全局键位表抢成「全选实例」「删除选中实体」，在过滤框里打字就会误改 data.win —— 现在焦点在工作区里一律交给控件自己。自测 `mapedit-test` 845 → **854 PASS**。详见 `docs/MER_CODE_WORKSPACE.md`。
- **安装器 / 发布**：版本号 1.2.1（四个 csproj）。

## 更新日志（1.2.0 / 2026-11-18）

- **编辑器（MER / `ntl-gui.exe mapedit`）对齐 Lönn**：**P0 十一项 + P1 十五项全部落地** —— 可自定义键位、选中即变换（Q/E/A/D/L/R/V/H、Shift 锁轴）、中键克隆、重叠对象循环选中、Shift+双击选同类、多选批量属性、自动拼接（手工规则 + **从选区学习**）、瓦片翻转/旋转写回、拖动连续放置、右键「属性…」与目标锁定、自动备份轮转、图层锁定/批量显隐、最近打开、F11、`Ctrl±`、撤销历史上限与具体命令、导出房间 PNG（默认干净）、操作反馈队列、房间列表缩略图（+ 多选、拖拽重排、批量删除/导出）、菜单/字段 tooltip、笔刷预览与最近 8 个、按内容批量替换、按分类过滤与上色（八类，可只在画布显示某几类）、章节统计与数据质检（7 条规则、双击跳房间）；键位表成为单一真相源（菜单显示的快捷键跟着改绑变、改绑后旧键立刻失效）。自测 `mapedit-test` **89 → 734 PASS**。详见 `mapedit/README.md` 的 1.2.0 段与 `docs/MER_Loenn_GAP.md` 的实现进度表。
- **房间引用扫描（MER）**：删除/重排房间时提示「谁引用了它」，现在覆盖房间创建代码、房间 PreCreate、实例 CreationCode/PreCreateCode、对象全部事件、脚本、孤儿代码。关键补上了 **数字房间索引** —— DELTARUNE 的门 96% 写成 `doorRoom = <数字>`（ch4 实测 408 处），以前完全扫不到，拖拽重排会让这些门静默指向别的房间。另把「按名引用了 data.win 里不存在的房间」（ch4 实测 13 个名字 / 23 处）单独分档，标为原版数据本来如此。
- **B 面存档重做（按源码机制，不再用模板）**：B 面开关是存档里的 `flag[915]`（进度）+ `flag[916]`（失败标记）—— `obj_weirdroute_manipulator.gml:603` 的 `if (flag[915]==0 && flag[531]==6) flag[915]=1`，`scr_sideb_get_phase()` 按 915 分档（1–3 → phase 1，4–6 → phase 2，7–19 → phase 3，≥20 → phase 4）。所以 `--make-bside` 现在只做一件事：**把真实存档改写成 B 面状态**（写 915、清 916、ch2 补 `flag[531]=6`），房间/队伍/plot 一律不动，继续玩即按 B 面分支；`--bside-list` 列出每槽的 915/916、阶段与房间，`--from-slot` / `--phase` 指定从哪槽复制、从哪个阶段开始。删掉了随包模板（`bside/templates/`）、`--import-bside` / `--save-name` / `--template-only` 与 dr.ini 的 `SideB` 写入 —— 实测 `filech*_b`、`[side_b] complete`、`[G_x_y] SideB` 都是**通关 ch5 B 面之后**的产物，写它并不会让游戏认为你在玩 B 面。落盘按联接状态写到游戏真正读取的 `%LOCALAPPDATA%\DELTARUNE`；改写前先留一份 `filech<N>_<slot>.bak-<时间戳>`（保留最近 10 份，误改可直接用备份覆盖回去）。
- **剧情快照按章隔离（修 ch4 全章 Code Error）**：快照原来按 room 索引平铺在 `Neutraled/agent/snap/`、五章共用，内容和章号互相污染 —— 套用别章快照会把 `global.chapter` 改掉，`obj_mainchara` 的 `if (global.chapter == 4)` 分支不成立，`tower_shake_xoffset` 从未赋值，Draw 一进房就崩。现在快照落到 `snap/ch<N>/`，应用前校验章号、不匹配直接拒绝。真机对照（同脚本同房间）：ch2 崩溃 **15/279 → 3/279**、ch4 **57.6% → 7.9%**。详见 `docs/AGENT_PROTOCOL.md` §11.7。
- **Agent 模式**：新增 `skipstory`（整段跳过剧情：自动连按确认直到连续 5 秒无变化，遇内嵌选项即停）、`snap`（剧情快照，含 `snap status`）、`gml.set_global_elem`（写全局数组元素）；章节选择器支持虚拟键，agent 从 Steam 启动到进游戏可全程无人值守；`warp` 带快照回放与渲染。详见 `docs/AGENT_PROTOCOL.md` §10–§12。
- **CLI**：`ntl-gui.exe --version` 改为显示产品版本（`Neutraled 1.2.0  （API 1.1.1）`）—— 此前误把「API 兼容层版本 1.1.1」当成产品版本打印，会让人误判发布版本。
- **安装器 / 发布**：版本号 1.2.0，发布包 `release/Neutraled-1.2.0`（install 单文件 64.12 MB + src 1012 文件）。
- **全遍历调查（真机跑完 ch1–ch5 全部房间）**：普通路线 **1257 间可达 1083 间（86.2%）**，失败 174 间里 107 间是房间自己的 Creation Code 立刻把玩家送走（原版设计，不是失败）。67 间 warp 崩溃**全部采到了 Code Error 原文**，逐条归因到「原版数据引用 / 缺前置实例 / 画不存在资源」。**Neutraled 自身的问题只找到 1 类 —— 剧情快照跨章污染，已修**。B 面结论：它不是另一套房间，而是同一批房间换行为；**ch1 没有 B 面内容**；ch2 有房间构件重布置（独立复验 9/14 个房间有确定性差异）；ch3/ch4/ch5 是对白/敌人/场景分支。完整报告见 `docs/SURVEY_FULL.md`（含原始 jsonl 与复现脚本）。

## 更新日志（1.1.1 / 2026-11-10）

- **章节选择器**：选中行的 `→` 箭头换成像素红心（`spr_heart`，16px，与「Chapter N」留 3px 间隔；取不到精灵时自动退回箭头）。`api/ntl_root_draw.gml`。
- **编辑器（MER / ntl-gui.exe mapedit）**：右侧新增「只看选中」（无选中时只给一句提示，选中后只显示该实体信息）与对象列表「仅本房间」（默认开，只列本房间实例用到的对象）；战斗预览按弹幕 `type` 画示意形状；「回合 / 弹幕」页新增「原版弹幕信息…」（控制器反编译代码 + 原版弹幕素材）；新增只读 CLI `mapedit roomflow`；所有表格下拉列统一走 `GridSafety`，不再弹「DataGridView 默认错误 / ComboBoxCell 值无效」。
- **安装器 / 发布**：版本号 1.1.1（`builder/Paths.cs`、四个 csproj），发布包 `release/Neutraled-1.1.1`（install 61.06 MB 单文件 + src）。

## 导入传统 mod（自动转成 Neutraled 格式）

不需要管它是哪种生态，一条命令自动识别：

```powershell
ntl-gui.exe --import-mod <包目录 | zip | xdelta | data.win> [--dry-run]
```

支持 **Modding.xml / Deltamod(meta.toml) / mod_config.json / 裸 xdelta / 裸 data.win / Kristal / 原生 mod**。
详见 **[docs/PIPELINE.md](docs/PIPELINE.md)**。

## 共存规则（一句话）

> **一章只能有一个整包 data.win 基底；其余一切（Lua 脚本、hooks、GML patch、资源包、files 覆盖）都能任意叠加。**

多个 mod 抢基底时 Neutraled 会**响亮报告**（并写进 `conflicts.json`），不会静默丢弃：

```
[2/5] [警告] 4 个 mod 提供整包 data.win，本章只能用 1 个基底：
        ✔ 生效  converted.deltarune_60_fps.badartadventure
        ✘ 被忽略  converted.dojo.xanzo1        ← 它的脚本/资源/files 覆盖仍会生效
        → 想换基底：--base-mod <id>
```

## 能力一览

| 能力 | 说明 |
|---|---|
| 核心注入 | 引导 prepend + 控制器 + 事件总线（root 与各章都注入） |
| **函数 Hook** | pre / post / override；**多个 mod 可 hook 同一函数并共存** |
| **Lua 解释器** | 词法/语法/求值/元表/OOP/require/标准库 + **性能优化 ↓37–41%** |
| **mod 间联动** | 导出/导入符号、事件总线、共享总线、共享资源、独立存档（17/17 验收） |
| **Tiled 地图** | 转换 122/122 全部成功，运行时加载/绘制/碰撞/相机/玩家 |
| **Kristal 兼容层** | 类系统（22 个引擎基类）、对象/敌人、LOVE2D 桥接 |
| **传统 mod 导入** | 8 个真实 GameBanana mod 实测（见 docs/PIPELINE.md） |
| **一条龙下载转换** | `--install-id <gamebananaId>` / `--install-url <url>` 下载 + 自动探测包型并路由导入（xdelta / data.win / .ntlmod / Kristal / GM3P / 外部引擎）；旧名 `--fetch` / `--fetch-mod` 是可用别名 |
| 部署缓存 | 硬链接复用 21s → 0.8s，签名含 api 指纹自动失效 |
| 质量工具 | `--lint` / `--doctor` / `--smoke` / `--api-doc` / `--selftest` |
| 控制台 | **64 条命令** + 滚动/历史/宏/别名；输出中英双语（界面语言 zh/en 内置，另随包 4 种外部语言包） |
| **配置档 / 快照 / 恢复点** | `--profile-*`（启用集合 + `base_mod`；旧档里的游戏设置会继续套用）、`--snapshot-*`（每 mod 版本快照，真实复制）、`--restore-*`（整游戏恢复点，跨机导出/导入） |
| **GameBanana + 下载队列** | `--search` / `--gb-files` / `--install-id`（下载→识别→导入一条龙；旧名 `--gb-search` / `--gb-install` 是别名）、`--route-probe`（只读探测包型）、`--queue-*`（断点续传、黑名单） |
| **插件系统** | C# DLL 插件 + `plugin.json` 清单/权限，`AssemblyLoadContext` 可卸载加载（见 `sdk/`） |
| **主题** | 4 个内置主题 + 外部主题 JSON，`--theme-use` 直接改游戏内控制台配色 |
| **外部语言包** | `Neutraled/lang/lang_*.json`；内置 zh/en（100%），随包外部 4 种（de/es/fr/ja）当前覆盖率 69.2%（游戏内 82.3%），`--lang-coverage` 体检 |
| **游戏内 Mod 设置面板** | 设置菜单第 6 行（部署补丁注入，样式与官方项一致；原版 Return to Title / Back 顺移到第 7、8 行）：章节开关 / 已加载模组数 / 界面语言（6 种，即时切换；zh/en 完整，外部 4 种翻译进行中）/ 重新部署并重启 / mod 自注册项；打开后走游戏原生二级菜单页（`global.submenu == 51`），`↑↓` 选择、`Z`/`Enter` 确认、`X` 返回；字号用官方菜单字体（`mainbig`），菜单框保持原版尺寸、多加的行靠滚动条容纳（见 docs/MANAGE.md §11、§11.4、docs/MODMENU-API.md） |
| **内建字体补全** | 部署时按产物真正会用到的文本，自动把内置像素字体包的字形补进 `fnt_main` / `fnt_mainbig` / `fnt_small` / `fnt_legend`（只补真的缺的）；原版基底 + 中文 lang 包也不会再出现「整段文字空白」；译文本体由人工本地化组提供（见 docs/MANAGE.md §11.2、`--font-probe`） |
| **Web UI** | 零依赖 HttpListener 静态页（`--web`，跨平台；WinForms GUI 仍是 Windows 原生前端） |
| GUI / Studio | `ntl-gui.exe` 图形管理器、`ntl-gui.exe studio` 代码编辑器（**同一套 live 脚本编辑能力也已并入地图编辑器**，见下一行的「代码工作区」；studio 保留为独立入口） |
| **地图 / 战斗 / 剧情编辑器** | `mapedit/`（`ntl-gui.exe mapedit`）：直接打开原版 data 编辑房间/图层/实例/瓦片；原版对话改文（文本覆盖）、战斗与剧情编辑；保存即生成 Neutraled mod；左侧房间按剧情流程排序（支线缩进挂主线下）；**代码工作区**（`F8`）：中心区在「地图 / 代码」间切换，直接编辑 `live` / `mods` 脚本（语法着色、行号、补全、`dr-api.log` 实时日志、热重载），`Ctrl+S` 存脚本而不是 data.win |

> 术语：**mod** 与 **模组** 同义（本文档两种写法混用，指同一个对象）；**部署** = 由 builder 生成各章节 `data.win` 并切换产物，**安装** = 把 Neutraled 装进游戏目录、或把 mod 包导入 `mods/` —— 两者不是一回事。
## 文档

| 文档 | 内容 |
|---|---|
| [docs/GETTING-STARTED.md](docs/GETTING-STARTED.md) | **安装 / 卸载 / 30 分钟写第一个 mod** |
| [docs/CONSOLE.md](docs/CONSOLE.md) | 控制台：命令系统 + 交互（滚动/历史/补全）+ 强力指令 |
| [docs/MANAGE.md](docs/MANAGE.md) | 管理与扩展：配置档 / 单 mod 快照 / 整游戏恢复点 |
| [docs/THEMES-LANGS.md](docs/THEMES-LANGS.md) | 主题（配色）与多语言（中英双语 + 外部语言包） |
| [docs/SCRIPTING.md](docs/SCRIPTING.md) | 脚本与联动：Lua 开发指南 / Live 脚本 / 跨 mod 联动 API |
| [docs/PIPELINE.md](docs/PIPELINE.md) | 转换与部署管线：传统 mod 导入 / 共存规则 / 字体 / 缓存 / 性能 |
| [docs/PROJECT.md](docs/PROJECT.md) | 项目状态 + 测试指南（lint/doctor/smoke 各自抓什么） |
| [docs/API_REFERENCE.md](docs/API_REFERENCE.md) | 自动生成的 API 文档 |
| [docs/CHAPTER_DEV.md](docs/CHAPTER_DEV.md) | 从零做一个自己的章节 |
| [docs/ROOM_PATCHES.md](docs/ROOM_PATCHES.md) | 房间/地图差分：mod.json 的 `roomPatches` / `rooms` 全字段、改名 vs 摘除、验证清单 |
| [docs/GB.md](docs/GB.md) | GameBanana 浏览、下载队列、黑名单 |
| [docs/PLUGINS.md](docs/PLUGINS.md) | 插件开发（SDK、清单、权限、钩子） |
| [docs/WEBUI.md](docs/WEBUI.md) | Web 界面（接口、端口、自动停止） |
| [mapedit/README.md](mapedit/README.md) | 编辑器（mapedit/）：房间编辑 / 原版文本改写 / 战斗与剧情 / 启动方式 / 测试 |
| [docs/UPDATE.md](docs/UPDATE.md) | 游戏更新：检测 / 提示 / 采纳新基线（Steam 更新后不静默降级） |
| [docs/PORTABILITY.md](docs/PORTABILITY.md) | 换机 / 可移植性：新机器安装、自定位守候、DOTNET_ROOT、测试脚本路径 |

## 从源码构建

```powershell
# 需要 .NET 9 SDK；另需 UTMT 依赖库（UndertaleModLib.dll / Underanalyzer.dll / Newtonsoft.Json.dll /
# Magick.NET-Q8-AnyCPU.dll / Magick.NET.Core.dll）：默认读 <游戏根>\UTMT\，可用环境变量 NTL_UTMT_DIR 指到别处
# （缺依赖时构建会报「找不到 UTMT 依赖库」，见 docs/MANAGE.md）
# 唯一入口 ntl-gui.exe：builder CLI / 地图编辑器 / Studio 都已合并成它的库
# （1.1.0 起不再产出 ntl-builder.exe / ntl-mapedit.exe / ntl-studio.exe）
dotnet build gui\Neutraled.Gui.csproj -c Release   # → gui\bin\Release\net9.0-windows\ntl-gui.exe
# 运行：ntl-gui.exe（管理器） / ntl-gui.exe <builder 开关> / ntl-gui.exe mapedit / ntl-gui.exe studio
# 用户目录装的 SDK（%USERPROFILE%\.dotnet）：直接跑框架依赖的 apphost 前要设 DOTNET_ROOT，
# 否则报 "Failed to resolve hostfxr.dll"。发布包是 self-contained，无此要求。

# 一键测试（静态套件；不启动游戏）
test.bat                # = _test/fulltest-static.ps1：构建/lint/doctor/smoke/部署/验证/打包/安装往返
test.bat -SkipPackage   # 跳过打包与安装往返
test.bat -OutDir <目录>  # 结果目录（默认 E:\aiwork\out\Neutraled2\fulltest；E: 不存在时退到 %USERPROFILE%\Desktop\aiwork\out\...）
# 真机 / 外部章节 / 安装器套件：_test/fulltest-game.ps1、_test/fulltest-external.ps1、tools/verify-install.ps1
```

## 已知限制

- **Kristal 主引擎**（`src/kristal.lua` 状态机）未移植 —— 当前是兼容层；Kristal 项目的 Lua 逻辑需手工迁移（`--import-kristal` 会打印待迁移清单，资源已自动转换）
- **Kristal 插件型 mod**（只有 scripts/+assets/，无 mod.json）无法独立转换，必须挂在 Kristal 项目下
- Lua 未实现：coroutine 部分语义 / `goto` / 完整 `string.format`
- 解释器有执行预算（约 1 万次循环内安全）；重活建议用 GML
- 深度重编译 mod（dojo/LM）与汉化存在索引映射缺口
- **整包 data.win 型 mod 每章只能启用一个**（见 docs/PIPELINE.md 的共存规则）
- **游戏内控制台没有配置档/快照命令**：`profile` 是性能统计；这些功能走 CLI（`--profile-*` 等）与 Web 界面（能套用）；
  GUI 里只有【工具箱 → 配置档（只读）】：只显示有哪些档、各开了几个 mod（`--profile-list --json` 的同一份数据），不提供套用
- 控制台的**历史行不随语言切换重排**（已打印的行保持当时的语言，标题/提示/后续输出才是新语言）
- `--game <根>` 在功能开关（`--profile-*` 等）上同样生效；沙箱测试请务必带上，否则会写进真实游戏根

## 环境

| 项 | 值 |
|---|---|
| 游戏 | DELTARUNE（GameMaker 2023.6），Steam App **1671210** |
| 日志 | `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` |
| 自动测试 | `_test\autotest.ps1`（自动切英文输入法 + 合成按键 + 截图） |
