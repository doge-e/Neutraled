# Neutraled 项目交接（面向 ChatGPT 协作）

> **最后核实**：2026-11-19 22:06（Asia/Shanghai），由 DSH 在本机实际代码 + git 状态上核实。
> **用途**：给 ChatGPT 做规划/架构判断的输入。不重复 README 基础介绍，只写「做规划必须知道、但散落在代码和提交历史里」的内容。
> **维护方式**：每轮任务结束由 DSH 追加到「§4 当前状态」与「§7 后续规划」，并更新文首时间；§1–§3 与 §5 只在方向改变时改。

标注约定：【完成】= 已实现且真机/自测验证过；【进行中】= 代码在但未收尾；【计划】= 已议定未开工；【待确认】= 需要用户拍板；【事实核实】= 本次实地查过（附命令或数据）。

## 0. 一句话现状

Neutraled 是 DELTARUNE 的 mod 工具链（不修改原版 data.win 的注入层 + 打包部署 + 三个编辑器合一的单一入口 `ntl-gui.exe` + 游戏内 Agent 自动化）。产品版本 **1.2.1**，HEAD `17e7f24`，`main` 与 `origin/main` **已同步**（2026-11-19 推送，此前积压的 62 个提交已全部上远端）。最近三轮的工作都在 MER（地图编辑器）上：实体信息「说人话」→ 代码工作区并入 → 原版代码只读入口。

## 1. 项目背景

### 1.1 要解决的问题

DELTARUNE 每章是一个 `chapterN_windows/data.win`（GameMaker 单一数据文件，含房间/对象/GML/贴图/字体/字符串）。原版 mod 生态要整份替换 data.win，导致：

- 多个 mod 无法共存；游戏一更新，mod 全废；
- 想改一句对白/一个房间，得会用 UTMT 直接改二进制；
- 测试改动要手玩到指定进度，几十小时起步。

Neutraled 的解法：把改动做成**可叠加的注入层 + 可增量部署**，并提供图形编辑器和游戏内自动化。

### 1.2 核心目标与主要功能（四块）

| 块 | 内容 | 关键产物 |
| --- | --- | --- |
| 注入与部署 | 把 `api/*.gml`（409 个运行时脚本）与 mod 编译进 data.win；多 mod 共存、增量部署、自动备份、自检 | `builder/*.cs` → `--deploy --chapter chapterN` |
| 编辑器 | 地图（房间/瓦片/实例/批处理）、战斗、剧情、对话/头像、代码（live 脚本 + 原版只读） | `mapedit/src/ntl-mapedit/`（88 个 .cs / 42,131 行） |
| 游戏内 Agent | 外部脚本通过文件 in/out 驱动游戏：按键、走路、warp、快照、跳剧情、读运行时状态 | `api/ntl_agent_*.gml` + `tools/agentctl.py` |
| 数据/反查 | 五章静态索引（房间/实例/对象/台词 key）、动态创建索引、台词反查 | `index/chN.json`、`%APPDATA%\Neutraled\mapedit\spawn-chN.json` |

### 1.3 当前整体方向

从「能改」转向「**让不懂引擎的人也能定位并改对**」。具体表现（近三周）：

1. MER 对齐 Lönn 的功能完整度，并把「引擎黑话」翻译成人话（实体卡片、事件名、错误提示）；
2. 汉化组级定位：只知道「谁说的 / 在哪个房间 / 大概在哪」就能找到那段文本并编辑；
3. 把所有工具收敛到一个 exe（builder/studio/mapedit 合并进 `ntl-gui.exe`）；
4. 代码能力进编辑器：既能改 Neutraled 的 live 脚本，也能**只读**看从 data.win 反编译的原版代码。

### 1.4 用户提出过的重要需求（按提出顺序，含当前状态）

| # | 需求（要点） | 状态 |
| --- | --- | --- |
| R1 | B 面（B-side）要能靠存档开启，且必须按**源码机制**而不是 `_b` 后缀 / `dr.ini` 的 `[side_b]`（后者是通关产物） | 【完成】`flag[915]`/`flag[916]` 改写；`--make-bside` 已重做并真机验证 |
| R2 | MER 右键必须编辑**该实体**；功能要对齐 Lönn；调查中缺什么就直接实现 | 【完成】右键目标捕获、P0 十一项、P1 十五项、P2 三项 |
| R3 | ch1–ch5 普通路线 + B 面全面遍历调查（时间不是问题），采到的信息要能让 MER 精准编辑 | 【进行中】普通 1257 间 ok1083（86.2%）；B 面 ch2 完成；**ch3–ch5 B 面未做** |
| R4 | 汉化组只知道「谁 + 房间 + 位置」也要能定位实体并翻译 | 【完成】台词反查 + 条件限定房间 + 上下文面板 + 动态创建点 |
| R5 | 对话头像要显示，且要可编辑/导入 | 【完成】`FaceMap` 从 data.win 还原 (fc, fe) → sprite；逐层换图 |
| R6 | 跨对象剧本聚合（Celeste 式卡片流） | 【完成】`StoryScriptDialog` |
| R7 | 把 studio 合并进 MER，代码编辑专做一个区块 | 【完成】`fe83364`，F8 切换 |
| R8 | 代码框排版要能读（长语句不再只剩残行） | 【完成】`30d9449`，默认折行 |
| R9 | 能只读查看从 data.win 反编译的原版代码（单独入口、Ctrl+S 不写盘、不参与 dirty、可搜索跳行） | 【完成】`256393f`，bin 已发布 |
| R10 | 实体属性要「说人话」，别只丢引擎术语 | 【完成】`50f5c3f` 一句话卡 + 技术细节折叠 |

## 2. 技术架构

### 2.1 技术栈【事实核实】

- **.NET 9 / WinForms**：四个工程都 `net9.0-windows`；`Nullable=enable`、`InvariantGlobalization=true`。
- **发布形态**：单文件自包含（`dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`），产物约 **64.2 MB**。
- **唯一入口** `gui/Neutraled.Gui.csproj`（`OutputType=Exe`，**控制台子系统**而非 WinExe —— 为了让 `& ntl-gui.exe lint 2>&1 | ...` 在 PowerShell 里同步等待并捕获输出；GUI 模式自己在 `Main` 里判断是否独占控制台）。
- **游戏数据层**：`mapedit` 是 **Library**，引用 UTMT 的 `UndertaleModLib.dll` / `Underanalyzer.dll` / `Newtonsoft.Json.dll` / `Magick.NET*`，路径 `<游戏根>\UTMT\`（可用环境变量 `NTL_UTMT_DIR` 覆盖）。**因此 mapedit 不能单独 `dotnet run`**（也没有 runtimeconfig），必须经 `ntl-gui.exe mapedit …` 或 `dotnet ntl-gui.dll mapedit …` 调用。
- **脚本层**：`api/*.gml` 409 个文件，由 Injector 注入到 data.win；外部自动化用 Python（`tools/agentctl.py`）。

### 2.2 进程与产物拓扑

```
用户双击 bin\ntl-gui.exe  (自包含单文件, 64.2 MB)
   |-- 无参数            -> GUI（部署页/模组页/存档页/工具页）
   |-- mapedit gui chN   -> MER 地图编辑器（打开 chapterN_windows\data.win）
   |-- mapedit dump-code-> 反编译到 %APPDATA%\Neutraled\mapedit\vanilla\chN\
   |-- --deploy ...      -> Injector 重写 data.win（含 api + mods）
   |-- --make-bside ...  -> 直接改存档 filechN_M 的 flag[915]/[916]
   `-- 其它 200+ 子命令  -> builder 的 CLI（帮助由 CliCatalog/CliCatalogDetails 单一真相源生成）

游戏 (DELTARUNE.exe, Steam appid 1671210)
   `-- 加载 data.win -> api/ 注入层接管控制台/agent/快照/跳过剧情
         `-- 文件协议: <agent dir>\inbox / outbox / state.json / instances.json
```

### 2.3 核心模块职责

| 模块 | 位置 | 职责 | 规模【事实核实】 |
| --- | --- | --- | --- |
| builder | `builder/*.cs` | CLI 主体、Injector（GML 重写 + 资源写回）、mod 安装/共存、字体、备份、自检、部署 | 121 个 .cs / 37,096 行 |
| gui | `gui/*.cs` | 唯一入口 `Program.Main` 分派；部署/模组/存档/工具四个页；`Localizer` 中英 | 8 个 .cs（`MainForm.cs` 107,860 B） |
| mapedit | `mapedit/src/ntl-mapedit/` | MER：房间/瓦片/实例/批量/战斗/剧情/对话头像/代码工作区 | 88 个 .cs / 42,131 行（`EditorForm.cs` 366,589 B、`MapeditSelfTest.cs` 235,059 B） |
| studio | `studio/*.cs` | 早期独立 live 脚本编辑器，能力已并入 MER，保留为入口 | 8 个 .cs |
| api | `api/*.gml` | 运行时层：控制台（66 命令）、agent、快照、跳剧情、脸/文本、mod 加载、i18n | 409 个 .gml |
| tools | `tools/agentctl.py`、`tools/package.ps1` | 外部驱动与打包 | — |
| index | `index/chN.json`、`index/entities.json` | 五章静态实体索引 + 跨章反查表 | ch1 1.99 MB / ch2 4.60 MB / ch3 2.13 MB / ch4 2.74 MB / ch5 0.67 MB / entities 4.98 MB |

### 2.4 主要数据流

**A. 部署流（改 api 或 mod 后唯一正确路径）**
```
api/*.gml + mods/<id>/ + config -> Injector 重写 data.win -> chapterN_windows\data.win
注意 1: 缓存 key 不含 api 源码，所以改 api 后必须 --force 重新 deploy
注意 2: 改 api 必须重启游戏；先 Stop-Process DELTARUNE
```

**B. 编辑流**
```
mapedit 打开 data.win（UndertaleModLib 解析）-> 编辑房间/实例/代码 -> 保存（原地，带 .bak 备份）
代码工作区另有两条独立通道：live/*.ntl（脚本，热重载写 reload.flag）/ vanilla/chN/*.gml（只读副本）
```

**C. Agent 流**
```
外部 python (agentctl.py) -> inbox 命令文件 -> 游戏内 ntl_agent_tick 解析 -> 操作实例/按键
游戏 -> state.json（帧/房间/plot/flags/玩家）+ instances.json（实例清单） -> 外部读取
按键必须走虚拟键层（ntl_vk_down）：对象事件里的 keyboard_check* 已被 Injector 重写成 ntl_kb_guard_*
```

**D. 反查流（汉化组用）**
```
台词文本 -> lang key（obj_x_slash_Step_0_gml_50_0）-> 反查对象/事件/行
-> 静态房间实例表命中 -> 直接在房间里打开
-> 未命中（运行时实例化）-> spawn 索引找创建者 -> 两跳定位到创建者的房间
```

### 2.5 关键依赖与外部环境

- UTMT 运行库在 `<游戏根>\UTMT\`：`UndertaleModLib.dll` 864,768 B、`Underanalyzer.dll` 445,440 B【事实核实】；
- 游戏根 `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE`（`DELTARUNE.exe` 7,179,264 B）；仓库是**游戏根下的 `Neutraled\`**（不是独立目录，打包脚本按相对路径找章节目录）；
- 开发机 dotnet 在 `C:\Users\doge_e\.dotnet\dotnet.exe`（**不在 PATH**），构建需 `$env:DOTNET_ROOT` + `$env:DOTNET_MULTILEVEL_LOOKUP=0`；
- 存档在 `%LOCALAPPDATA%\DELTARUNE`（`filechN_M` 文本 + `dr.ini`）；MER 缓存在 `%APPDATA%\Neutraled\mapedit`；
- 调查产物在仓库外：`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\`（dump / index / agentmode / release）。

## 3. 已完成的开发（按主题，不按时间）

### 3.1 注入与部署底层【完成】

- `builder/Injector.cs`：把 data.win 里对象/脚本事件中的 `keyboard_check*` 重写成 `ntl_kb_guard_check/pressed/released/direct`，跳过 `gml_Script_ntl_` 与 `gml_Object_obj_ntl_core_` 前缀；这层是 Agent 能「注入按键」的地基。
- 部署自检（9 项）、自动备份、增量与 `--force`；`--restore-chapter` 可整章还原；mod 共存（39 个 mod 已验证）。
- CLI 开关有**单一真相源**：`builder/CliCatalog.cs` + `CliCatalogDetails.cs`，`--help --audit` 强制「Known / Details / 默认视图」三处 224 个开关全部对齐。

### 3.2 B 面开启存档（重做过一次）【完成】

- 结论性事实：B 面开关是存档里的 `flag[915]`（进度）+ `flag[916]`（失败标记），判据 `scr_sideb_get_phase()`；`filech5_*_b`、`dr.ini` 的 `[side_b] complete`、`[G_x_y] SideB` 都是**通关产物**，写它们无效（用户纠正过）。
- 现实现 `builder/BSide.cs` + `builder/SaveFile.cs`：`--bside-list` 列出槽位真实状态；`--make-bside --chapter N [--slot S|--all-slots] [--from-slot T] [--phase P|--flag915 N]` 直接改写存档（只碰 915/916/ch2 的 531，不动位置与队伍），写前自动备份（保留 10 份）、写后读回校验。
- 旧实现（`bside/templates/*.sav` + `--import-bside` + `--save-name` + `--template-only`）已**整段删除**（提交 `11bf610`，-6620 行）。

### 3.3 MER 编辑器【完成】

- 右键目标捕获（`CanvasMenuTarget`，绝不回落到 Selection）、`BeginInvoke` 延迟弹菜单（修「第一次不弹」）；
- 对齐 Lönn：图层锁定/批量显隐（**内存态，不写 `Layer.IsVisible`**）、选择反馈、FitToView 包围盒、瓦片中键吸管、Recent/F11/缩放/撤销上限、导出 PNG、房间多选/拖拽/批量删、批量替换、自动拼接学习、分类过滤、章节质检统计；
- 「说人话」：实体一句话卡（这是什么 / 怎么触发 / 有几句对白）+ 技术细节折叠；事件名中文化；错误提示可读化；
- 台词反查（见 3.4）、代码工作区（见 3.5）。

### 3.4 对话 / 头像 / 台词反查【完成】

- 台词搜索对话框：跨章搜 lang 表，列出 对象 / 事件 / 行 / 条件限定房间 / 出现位置；
- 条件限定房间：正则提取 `room == N`，本房间绿字；「只看本房间」过滤；
- 上下文面板：同对象同事件按代码行排序，`▶` 标当前行，前后各若干句；
- 头像：`FaceMap.cs` 反编译 `obj_face`，按 `global.fc` / `global.fe` 分支还原 sprite；ch5 的说话人由命令流（`c_speaker` / `c_facenext`）指定，用 `FaceScript.Parse` 重放；无头像（fc=0）正确留空；
- 头像可编辑：逐层换 PNG（主脸 + 附加层），写进 mod 的覆盖目录；
- **动态创建实体定位**（关键能力）：`SpawnIndex` 从五章 dump 扫 `instance_create` 建反向索引；本房间对象列表把「脚本动态创建」的对象也列出来，标 `★ 动态创建 ← 创建者 · 条件`；台词命中但房间里没有实例时，两跳定位到创建者所在房间。已用于 ch5 B 面专属台词 `obj_town_mid_sans_w`（由 `obj_room_town_mid` 在 `if (scr_sideb_active())` 时创建）。

### 3.5 代码工作区（studio 合并 + 原版只读）【完成】

- `F8` 在地图/代码间切换；左树 `live` / `mods` / `docs` + 顶部 `原版代码（只读）· chN`；
- 编辑器：自绘行号 gutter、六条着色规则（注释→字符串→关键字→内置→限定名→数字）、默认折行、`Ctrl+Space/Ctrl+J` 补全（符号表来自 `api-registry.json`，实测 2373 个）、`Ctrl+滚轮` 字号、`Ctrl+S` 存脚本（不是 data.win）；
- 原版代码只读：`导出原版` 后台跑 `mapedit dump-code`，缓存到 `%APPDATA%\Neutraled\mapedit\vanilla\chN\`（ch2 实测 3559 文件 / 14.5 MB / 约 40 秒），树按需加载，按文件名过滤，`搜原版` 全文搜索（上限 800 处）并按 `文件:行` 列出、双击 `GoToLine` 跳转；`Ctrl+S` 不写盘、不计 dirty、不影响关闭确认。

### 3.6 Agent 与遍历调查【进行中】

- 控制台 66 命令 + `tools/agentctl.py`（心跳、冻结检测 `is_frozen`、`wait_room`、`relaunch`、`instances()` 竞态修复、`wait_control`）；
- 遍历结果：普通路线五章 1257 间，ok 1083（86.2%），crash 67 全部带 Code Error 原文；`docs/SURVEY_FULL.md`（230 KB）是完整报告，`agentmode/traverse/` 是脚本 + jsonl 原始数据；
- B 面 A/B 实测：ch2 mansion 47 间，**8 间有确定性差异**（`obj_forcefield`、marker 58→2、爪印 5→29、背景线条等），方法 = `warp raw` + 用 `eval` 读真值 + 快照不覆盖 Create 期；
- 已修的关键 bug：跨章快照污染（ch4 61.9% 房间崩 `tower_shake_xoffset not set`，根因是快照无条件改 `global.chapter`；改按章隔离后降到 7.9%）、walk 原语（只写 `input_held` 会被 `obj_time` 每帧清掉，必须同时写虚拟键层）、agentctl 读旧 `instances.json`。

### 3.7 文档与自测体系【完成】

- `docs/` 29 个 md（`MANAGE.md` 102 KB、`MER_Loenn_GAP.md` 88 KB、`PIPELINE.md` 79 KB、`SURVEY_FULL.md` 230 KB 是四份大部头）；
- 自测：`mapedit mapedit-test <data.win> <临时目录>` → **854 PASS / 0 FAIL**（MER 全套：编辑、瓦片、批量、对话、头像、代码、spawn 索引、原版树）；另有 `builder/MergeSelfTest.cs`、`api` 侧 `--selftest`；
- 纪律：自测基线**只增不降**，改 MER 必须跑一次并把新断言写进 `MapeditSelfTest.cs`。

## 4. 当前项目状态

### 4.1 正在开发 / 刚完成

- 【刚完成】原版代码只读入口（`256393f`）：功能、真机验证、自测 854、README + `docs/MER_CODE_WORKSPACE.md` 全部就位，`bin\ntl-gui.exe` 已于 **2026-11-19 22:05:20** 用新产物覆盖（64,185,267 B）。
- 【刚修掉的缺陷】焦点在代码工作区时按键被全局键位表抢走（在过滤框里 `Ctrl+A`/`Delete` 会「全选实例」「删除选中实体」，真机删掉过房间实例）：`ProcessCmdKey` 加 `_codeWorkspace.ContainsFocus` 直通，`editingText` 改用 `FocusedLeaf()`。
- 【进行中】ch3–ch5 的 B 面遍历（ch2 已完成，方法和脚本可复用）。

### 4.2 最近提交（HEAD 往早）

```
256393f feat(mapedit): 原版代码只读入口（导出 data.win 反编译树 / 按名过滤 / 全文搜索跳行 / Ctrl+S 不写盘）
fe83364 feat(mapedit): 代码工作区并入地图编辑器（F8 切换，语法着色/行号/补全/dr-api.log/热重载）
30d9449 feat(mapedit): 代码框默认折行（可读优先），长语句不再只剩横向滚动残行
44195fb feat(mapedit): 头像逐层换图（主脸/附加层可分别换 PNG，部署过的 data.win 同样识别）
50f5c3f feat(mapedit): 实体呈现改为说人话（一句话卡 / 技术细节折叠 / 事件人话名），代码框默认不折行+元数据条
```

### 4.3 尚未完成（明确清单）

| # | 事项 | 说明 |
| --- | --- | --- |
| T1 | ch3–ch5 的 B 面遍历 | 脚本齐全（`agentmode/traverse/_bside_ab*.py`），ch3/ch4 B 面入口与实际状态差异未知 |
| T2 | 台词反查的英文搜索 | 汉化包把 `lang_en.json` 换成了中文，搜英文 0 命中；英文原文在代码 `stringsetloc("英文", key)` 的第一个参数里，要支持得扫全章对象代码建索引 |
| T3 | ch1 的动态创建索引与原版代码可读性 | ch1 dump 缺 `assets.tsv`，`instance_create` 的数字索引无法还原成对象名 ⇒ spawn 索引 ch1 为 0 条，原版代码里仍是数字索引 |
| T4 | 原版代码导出没有增量 | 换 data.win 后要整章重导（覆盖）；ch2 已导过，ch1/ch3–ch5 未导 |
| T5 | `--make-bside` 不更新 `dr.ini` | 存档选择界面的名字/时间来自 `dr.ini` 的 `[G_ch_slot]`，与存档文件本身可能不一致（真机见过：界面 TORIEL / 文件里 KRIS）。是否同步待定 |
| T6 | ~~62 个提交未推送~~ | 【已解决】2026-11-19 已推送到 `origin/main`（`8879e76..17e7f24`），远端 main = `17e7f24` |
| T7 | 1.2.1 发布包是旧产物 | `release\Neutraled-1.2.1\install\ntl-gui.exe` 停在 2026-11-18，缺折行修复/代码工作区/原版代码入口；需重跑 `tools\package.ps1 -Version 1.2.1`（见 §7.1 ①） |

### 4.4 已知 Bug / 技术债

| 级别 | 事项 |
| --- | --- |
| 高 | `EditorForm.cs` 366 KB（约 7 千行）单文件：修一处要读全局，改错风险高；`MapeditSelfTest.cs` 235 KB 同理 |
| ~~高~~ | ~~62 个提交只在本地~~ 【已解决 2026-11-19】 |
| 中 | MER 的 GUI 无法用 `desktop_control` 稳定自动化（控件 rect 会漂、菜单需焦点、截图坐标与物理像素不是 1:1）⇒ 新功能必须人工验收或写断言 |
| 中 | 打包/构建环境脆弱：`package.ps1` 必须保留 UTF-8 BOM；构建前要杀 `ntl-gui`（dll 被锁）；VBCSCompiler 会锁 `ntl-mapedit.sourcelink.json`（需 `Stop-Process` 掉「.NET Host」） |
| 中 | `--deploy` 缓存 key 不含 api 源码 ⇒ 改 api 后普通启动会用旧缓存（必须 `--force`） |
| 低 | `index/README.md` 本身是合法 UTF-8（1,114 B，已核实），但在这台机器上 `pwsh Get-Content` 会按 ANSI 解码出乱码 —— 读仓库内中文文档请用 read 工具，别用 shell cat |
| 低 | `mods/` 现在只剩 1 个目录、`mods.off/` 39 个（上一轮测试时禁用过），当前状态是否符合预期【待确认】 |
| 低 | 台词「行」列显示的是**当前 data.win 反编译行号**，与 lang key 里的 `gml_50_0` 行号不同，用户可能混淆 |

### 4.5 运行与测试现状【事实核实】

```
# 构建（改 mapedit 也必须 build gui：自测与运行都走 gui 的 dll）
$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'; $env:DOTNET_MULTILEVEL_LOOKUP='0'
Get-Process ntl-gui -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build gui/Neutraled.Gui.csproj -c Release

# MER 自测（绝对路径；输出重定向后数 PASS 行，别信 $LASTEXITCODE）
dotnet gui/bin/Release/net9.0-windows/ntl-gui.dll mapedit mapedit-test "C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\chapter1_windows\data.win" C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-test
-> 854 PASS / 0 FAIL

# CLI 开关审计
bin/ntl-gui.exe --help --audit      -> CliCatalog.Known 224 / Details 224 / 覆盖 224/224

# 启动 MER / 部署
bin/ntl-gui.exe mapedit gui chapter2
bin/ntl-gui.exe --deploy --chapter chapter2 --force
```

- 当前没有 `ntl-gui` / `DELTARUNE` 进程在跑；
- 上一轮发布耗时约 5–6 分钟（后台跑，前台 120 s 会超时）；
- 产品版本 `1.2.1`（`AssemblyVersion` 仍是 `1.2.0.0`，`builder` 更特殊：`AssemblyVersion` 钉在 `1.0.1.0`，理由=插件 DLL 编译期绑定）。
## 5. 重要设计决策

### 5.1 已确认的架构方案（附理由，避免被重复推翻）

| 决策 | 理由 |
| --- | --- |
| **单一入口 `ntl-gui.exe`**（builder/studio/mapedit 都并进去，用子命令分派） | 用户只有一个双击入口；CLI 与 GUI 共享同一份代码路径，避免两份逻辑漂移；`OutputType=Exe` 而非 WinExe 是为了脚本管道 |
| **api 层以 GML 源码注入，而不是编译成 DLL** | 与游戏同语言、能在 data.win 内直接被调用；改一行就能热重载 |
| **改 api 必须 `--deploy --force` + 重启游戏** | 缓存 key 不含 api 源码（有意：避免每次启动都重算），代价是必须显式强部署 |
| **Agent 按键一律走虚拟键层 `ntl_vk_*`** | `obj_time` 每帧用 `keyboard_check` 重建 `input_pressed/held`，任何直写 `global.input_pressed[]` 的命令都会被清掉（真机验证过 `btn tap` 不可靠） |
| **快照按章隔离**（`snap/ch<N>/`，应用时校验 `global.chapter`） | 曾因跨章应用快照，让 ch4 61.9% 的房间崩在 `obj_mainchara.tower_shake_xoffset`；隔离后降到 7.9% |
| **B 面用 `flag[915]/[916]` 直接改写存档** | 源码判据就是这两个 flag；模板导入/`_b` 后缀/`dr.ini` 标记都被证明是通关产物或无关物 |
| **MER 的图层锁定只存在于内存** | 写 `Layer.IsVisible` 会改 data.win，与「锁定」这个纯编辑辅助语义冲突 |
| **右键菜单用 `BeginInvoke` 延迟弹出** | 画布 `Focus()` 会异步产生 `WM_SETFOCUS`，同步 `Show` 时窗口被当作失去激活而立即关闭（「第一次不弹」的真因） |
| **CLI 开关有单一真相源**（`CliCatalog` + `CliCatalogDetails`，`--help --audit` 强制对齐） | 历史上帮助文本、解析器、文档三处漂移过 |
| **`Paths.ApiVersion()` 故意停在 1.1.1** | 它是「API 兼容层版本」，一改会让五章全部标为需重新部署；产品版本走 `Paths.ProductVersion()`（AssemblyInformationalVersion） |
| **自测基线只增不降**（MER 854 PASS 为当前下限） | 编辑器改动密集，断言是唯一能防回归的手段 |
| **MER 工程纪律：只改 `mapedit/src/ntl-mapedit/`，不写 git、不用 GUI 自动化做验收** | 减少跨模块冲突；GUI 自动化在这台机器上不可靠（见 §4.4） |

### 5.2 曾经讨论但放弃/推翻的方案（重要，别回头重做）

| 方案 | 为什么放弃 |
| --- | --- |
| B 面带模板存档（`bside/templates/*.sav` + `--import-bside` + `--save-name` + `--template-only`） | 模板其实就是某个普通存档的副本（SHA256 与现存 `filech2_0` 完全相同），且不含真正的 B 面语义；已整段删除 |
| 用 `filechN_*_b` 后缀 / `dr.ini` 的 `[side_b] complete` 判断 B 面 | 那是通关 ch5 B 面后的产物，不是「开启」开关（用户纠正） |
| 地图级画布（像 Lönn 之外的独立地图视图） | GMS2 房间没有世界坐标，`Map` 概念不存在 ⇒ 判定不做 |
| 代码框默认不折行（对齐 UTMT） | 反编译语句很长（`stringsetloc` 带 key），不折行只能横向拖着读，用户反馈「排版没变」；已改回默认折行 |
| 用 dsh-pilot 桌面自动化作为 Agent 的主驱动 | 读不到内部状态、焦点依赖、像素脆弱、崩溃不可感知、一房 30–70 实例精度不够；只保留它当「眼睛」看画面/读崩溃框 |
| 让 Agent 真玩通 ch1–ch5 全收集来采信息 | 数百小时；MER 需要的实体信息 99% 在 data.win 静态数据里，改用「静态索引 + 动态创建索引 + 运行时抽样验证」，几小时完成 |
| 依赖 `instance_count()` 之类的运行时函数做 tick 判断 | 在本运行时抛异常（被 try/catch 吞掉，导致整段逻辑静默不执行）；改用 `global.ntl_frames` 计帧 |

### 5.3 尚待用户决定

1. `--make-bside` 是否同步 `dr.ini` 的 `[G_ch_slot]`（名字/时间/房间）？（会影响存档界面的显示一致性）
2. `mods.off/` 里 39 个 mod 是否恢复？`mods/` 现在只有 1 个目录是否是有意状态？
3. 是否给 ch1 重跑 dump（补 `assets.tsv`）以打通原版代码可读性与 spawn 索引？
4. 下一个功能优先级：翻译工作流（批量导出/回填台词）还是继续 MER 功能对齐？
5. 是否给 1.2.1 打 tag（仓库现有 tag 只到 v1.0.7，1.2.x 尚未打）？

## 6. 当前代码状态【事实核实，2026-11-19 22:25】

| 项 | 值 |
| --- | --- |
| 分支 | `main`，远端 `origin` = `git@github.com:doge-e/Neutraled.git` |
| HEAD | `17e7f24` docs(handoff): 新增面向 AI 协作的项目交接报告（上一提交 `256393f` 原版代码只读入口） |
| origin/main | `17e7f24`（与 HEAD 同步，2026-11-19 推送；推送前是 2026-11-08 的 `8879e76`，积压 62 个提交） |
| 未提交改动 | 无（工作区 `git status --porcelain` 只有 `?? index/entities.json`，4.98 MB 的旧产物，属故意不提交） |
| 产品版本 | `1.2.1`（gui / mapedit / builder / studio 四个 csproj） |
| bin 产物 | `bin\ntl-gui.exe` 64,185,267 B，mtime 2026-11-19 22:05:20（含本轮原版代码入口） |
| 发布包 | **落后**：`release\Neutraled-1.2.1\install\ntl-gui.exe` 是 2026-11-18 17:50 的旧产物（64,123,791 B），不含折行修复/代码工作区/原版代码入口；最新一次打包产物落在 `release\Neutraled-1.2.0\install\`（2026-11-19 20:23，64,166,576 B，目录名与版本号已不一致） |
| 源码规模 | mapedit 88 .cs / 42,131 行；builder 121 .cs / 37,096 行；gui 8；studio 8；api 409 .gml |
| 文档 | `docs/` 29 个 md；根 `README.md` 含 1.2.1 更新日志 |
| 缓存 | `%APPDATA%\Neutraled\mapedit\spawn-ch1..ch5.json` + `vanilla\ch2\`（已导出） |
| 进程 | 无 `ntl-gui` / `DELTARUNE` 在跑 |

**重要文件路径**

```
<游戏根>                                    C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE
  仓库（=游戏根下）                          ...\DELTARUNE\Neutraled
  用户入口                                  Neutraled\bin\ntl-gui.exe
  GML 运行时层                              Neutraled\api\*.gml（409）
  注入器                                    Neutraled\builder\Injector.cs
  编辑器主文件                              Neutraled\mapedit\src\ntl-mapedit\EditorForm.cs（366 KB）
  编辑器自测                                Neutraled\mapedit\src\ntl-mapedit\MapeditSelfTest.cs（235 KB，854 断言）
  代码工作区                                Neutraled\mapedit\src\ntl-mapedit\CodeWorkspace.cs + CodeTextEditor.cs + CodeSyntax.cs
  对话/头像                                 ...\VanillaDialogueEditDialog.cs + FaceMap.cs + DialogueSearchDialog.cs
  动态创建索引                              ...\SpawnIndex.cs（数据在 %APPDATA%\Neutraled\mapedit\spawn-chN.json）
  存档改写                                  Neutraled\builder\BSide.cs + SaveFile.cs
  Agent 外部驱动                            Neutraled\tools\agentctl.py
  打包                                      Neutraled\tools\package.ps1（**保留 UTF-8 BOM**）
  静态索引                                  Neutraled\index\ch1..ch5.json + entities.json
  调查产物（仓库外）                        C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\{agentmode,index,release,publish-tmp}
  存档                                      %LOCALAPPDATA%\DELTARUNE\filechN_M + dr.ini
```

## 7. 后续开发规划（建议）

### 7.1 三个最重要的待办

**① 重打包并发布 1.2.1 发布包**（代码已推送，但发布包还是旧的）
- 现状：`release\Neutraled-1.2.1\install\ntl-gui.exe` = 2026-11-18 的旧产物，不含「代码框默认折行」「代码工作区（F8）」「原版代码只读入口」三项；最近一次打包的产物错落在 `release\Neutraled-1.2.0\`（目录名与版本号不一致）。
- 做：`tools\package.ps1 -Version 1.2.1`（保留 BOM；打包前杀 `ntl-gui`、必要时杀 VBCSCompiler）→ 校验 `--version` = 1.2.1、install 里 exe 大小与 `bin\ntl-gui.exe` 一致 → 覆盖 `Neutraled\bin\ntl-gui.exe`。
- 价值：用户拿到的安装包才能反映已完成的全部功能；也顺手修掉「发布目录名与版本号漂移」。
- 依赖：无（约 10 分钟）。

**② ch3–ch5 的 B 面遍历 + 差异清单收口**
- 目标：把 R3 从「普通路线 + ch2 B 面」补成「五章 B 面全覆盖」，产出每章 B 面差异房间表。
- 做法：复用 `agentmode/traverse/_bside_ab*.py`（`warp raw` + `flag[915]=20`/`0` + `eval` 读真值 + 快照不覆盖 Create 期），每章 40–60 间。
- 价值：B 面存档改写（R1）的效果需要这份清单来证明；也是 MER 精准编辑 B 面内容的依据。
- 依赖：游戏可被 agent 接管（`--deploy` 当前产物 + 重启）；单章约 1–2 小时，可后台跑。

**③ 台词反查补「英文可搜 + 跨章建索引」（翻译工作流闭环）**
- 目标：汉化组拿到英文原文也能定位；ch1–ch5 任意一句台词都能定位到对象/事件/行/房间或创建者。
- 做法：扫每章对象代码的 `stringsetloc("英文", key)` 建 `key → 英文原文` 表（ch5 约 1700 对象，可后台跑一次缓存成 json），搜索时同时匹配 lang 表值与英文原文；ch1 另需重 dump 补 `assets.tsv`。
- 价值：这是用户 R4 需求的最后一块拼图（目前「能搜中文、不能搜英文」）。
- 依赖：需要一次全量扫描（可复用 `mapedit dump-code` 的产物，不必重新反编译）。

### 7.2 依赖关系（编号对应 §7.1）

```
①重打包 1.2.1  --(无依赖)-->  立即做（10 分钟）
②B 面遍历     --(需要游戏可启动 + agent 接管)--> 可与 ① 并行
③英文索引     --(需要 dump-code 产物；ch1 要先重 dump)--> 可与 ② 并行（磁盘/CPU 不冲突）
```

### 7.3 建议优先顺序

**先 ①，再 ②，最后 ③**。理由：① 成本最低（无需改代码，只是把已完成的成果打进发布包）；② 有现成脚本、纯执行、可与 ① 并行；③ 工程量最大且会牵动 `DialogueSearchDialog` 的索引结构（宜等 ② 的结论出来再一次性设计）。

## 8. 需要 ChatGPT 重点关注的事项

### 8.1 架构层

1. **`ntl-gui.exe` 单入口 + 四个 csproj 的边界是否合理**：`gui` 同时承担「入口分派」「部署 GUI」「镜像 builder 逻辑」；`builder` 同时是 CLI 库 + 注入器 + 各种功能（121 个文件已接近「一个大桶」）。是否值得抽一个 `Neutraled.Core`（数据/路径/日志/配置）出来？
2. **`EditorForm.cs` 366 KB / 约 7 千行的拆分优先级**：目前是所有编辑行为的汇合点（选择、批处理、对话、代码、注册菜单）。建议的切法（按用户操作面切：`RoomEditing` / `Selection` / `Menus` / `Commands` partial class）是否合适，以及拆分时如何保住 854 条自测？
3. **测试策略**：`MapeditSelfTest.cs` 235 KB 单文件、854 断言，一次全跑约 1–2 分钟。是否拆成多文件 + 分组（编辑/渲染/对话/代码/索引）并支持 `--filter`？
4. **索引数据的存放与版本**：`index/chN.json` 与 `entities.json` 已 15 MB 级别、且来自某次 dump（和当前 data.win 可能漂移）。是否需要「索引版本 = data.win 指纹」的机制（现在只靠人工重跑）？

### 8.2 需要结合整个项目判断的问题

1. **翻译工作流的产品形态**：只做「反查 + 就地编辑」，还是要做「导出待翻译清单（xlsx/csv）+ 回填」？后者会牵动 lang 表写回与多语言包（`lang_zh/en/ja`）的优先级规则（汉化包替换 `lang_en.json` 这件事说明语言选择不是简单按文件名）。
2. **B 面的内容编辑**：MER 目前能编辑 B 面房间里的东西，但没有「按 phase 预览」的能力（比如 `flag[915]=7` 时 mansion 长什么样）。要不要做「phase 预览」这种运行时联动编辑？
3. **Agent 的定位**：现在它是「DSH 内部的测试工具」。是否要产品化成用户可见的功能（游戏内控制台已有 66 命令，但入口藏在 API 里）？
4. **mod 生态与共存**：39 个 mod 的共存已验证，但版本升级（游戏 data.win 变更）时的迁移策略还没有产品化（`--game-update` 之类只有骨架？需核实）。

### 8.3 适合由 ChatGPT 制定计划、DSH 实施的事项

- 翻译工作流的完整产品设计（导出格式 → 冲突处理 → 回填 → 校验）；
- `EditorForm` 拆分方案 + 自测改造方案（这是重构，需要一次性计划，不适合边做边改）；
- 索引版本机制（data.win 指纹 + 自动失效 + 后台重建）；
- ch3–ch5 B 面遍历的验收标准与产出口径（哪些差异算「确定性」，如何与 ch2 的结论对齐）。

## 附录 A：术语表（给 ChatGPT）

| 术语 | 含义 |
| --- | --- |
| data.win | GameMaker 的单一数据文件（房间/对象/GML/贴图/字体/字符串），每章一个 |
| 注入层 / api | Neutraled 自己写进 data.win 的 GML 脚本集合（409 个），提供控制台/agent/快照等 |
| live 脚本 | `<仓库>\live\**\*.ntl`，运行时热重载，不需要重新部署 |
| 部署（deploy） | 把 api + mods 编译进 `chapterN_windows\data.win`，需要重启游戏 |
| B 面（B-side） | DELTARUNE 的替代路线；Neutraled 侧用 `flag[915]/[916]` 控制 |
| snap（快照） | 房间 + 坐标 + plot/flags/队伍的存档级快照，用于 agent 反复验证同一场景 |
| warp | 直接切到某房间（可选调用快照，`raw` 则不用） |
| spawn 索引 | 「谁在运行时创建了某对象」的反向索引（从 dump 的 `instance_create` 扫描得出） |
| MER | mapedit 的 GUI（`ntl-gui.exe mapedit gui chN`），本项目的核心产品界面 |
| fc / fe | `global.fc`（说话人编号）/ `global.fe`（表情编号），由对白文本 `\F` / `\E` 控制码或命令流设置 |
| phase（B 面） | `scr_sideb_get_phase()`：`flag[916]==0` 时按 `flag[915]` 分 1/2/3/4 档 |

## 附录 B：如何快速核实某结论

```
# 某条 CLI 开关是否存在、帮助文案是否对齐
bin/ntl-gui.exe --help --audit

# 某章某个房间有哪些实例（含旧式 GameObjects）
bin/ntl-gui.exe mapedit index-export <data.win> <out.json>      # 输出 rooms[].instances[]

# 某句台词出自哪个对象/事件/行
MER 代码视图 -> Ctrl+Shift+F -> 输入关键词（中文有效；英文需 ② 完成后支持）

# 某对象是否运行时创建、谁创建
%APPDATA%\Neutraled\mapedit\spawn-chN.json -> sites[].s / c / q / l

# 游戏当前运行时状态（需 agent 接管）
python tools/agentctl.py eval 'gml.get_global("plot")'
```

## 附录 C：本报告的证据来源

- `git log/status/branch/remote`（本条命令输出，见 §6）；
- `Get-ChildItem` 统计各目录文件数与体积（§2.3、§3、§6）；
- `gui/Neutraled.Gui.csproj`、`mapedit/src/ntl-mapedit/ntl-mapedit.csproj`（目标框架、依赖、版本）；
- 854 PASS 自测输出（`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-test\selftest.log`）；
- `bin\ntl-gui.exe` 的发布输出（`PUBLISH_EXIT=0`、`BIN=64185267 2026-11-19T22:05:20`）；
- `git push` 结果（`8879e76..17e7f24  main -> main`，`PUSH_EXIT=0`）与 `git ls-remote origin refs/heads/main` = `17e7f246ce4de311cfa1ee530203cc89b8b6f5a7`；
- `release\*\install\ntl-gui.exe` 的体积与 mtime 逐目录对比（§6 发布包一行）。

未核实、未写入的地方：`mods.off/` 各 mod 的具体清单、`SURVEY_FULL.md` 的逐房间数字、`dr.ini` 当前段内容。需要时可再查。
