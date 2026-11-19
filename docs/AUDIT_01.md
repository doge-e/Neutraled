# Neutraled 现状审计报告（AUDIT-01）

> 执行：DSH ｜ 时间：2026-11-19 22:30–22:50（Asia/Shanghai）｜ 基准：`main` @ `5f2fe7c`（与 `origin/main` 同步）
> 范围：只做现状审计与方案，不改业务代码、不重构、不动存档与 mod。本报告为第一阶段交付物。
> 与 `docs/HANDOFF_AI.md` 的关系：本报告**逐条核实**了交接文档中的待办与技术债，并纠正了其中 3 处与当前代码不符的说法（见 §3.2）。

## 1. 当前仓库与工作区状态【实测】

| 项 | 结果 |
| --- | --- |
| 分支 / HEAD | `main` @ `5f2fe7c`（docs(handoff): 同步推送结果与发布包状态…） |
| 远端 | `origin/main` = `5f2fe7c`，`git status -sb` 显示 `## main...origin/main`（无 ahead/behind） |
| 提交总数 | 101 |
| 未提交 | 仅 `?? index/entities.json`（4,976,971 B，旧生成物，未入库且未进 `.gitignore`） |
| tag | `v1.0.0 v1.0.1 v1.0.3 v1.0.4 v1.0.5 v1.0.6 v1.0.7`（**1.1.x / 1.2.x 无 tag**） |
| 产品版本 | `1.2.1`（gui / mapedit / builder / studio 四个 csproj）；`AssemblyVersion` 为 `1.2.0.0`，builder 特例 `1.0.1.0`（插件编译期绑定，注释已说明） |
| 工作树健康度 | 无冲突、无 stash、无被忽略的重要文件缺失；`bin/` 被 `.gitignore`（用户入口是手工覆盖的，见 §4/H1） |

## 2. 模块职责与依赖概览【实测】

```
bin\ntl-gui.exe  (单文件自包含 64.2 MB；Program.Main 决定进 GUI 还是 CLI)
   ├─ gui/        入口分派 + 部署/模组/存档/工具四个页       8 个 .cs（MainForm.cs 107,860 B）
   ├─ builder/    CLI 主体 + Injector + 缓存 + 备份 + 字体    121 个 .cs / 37,096 行
   ├─ mapedit/    MER 编辑器（Library，引用 UTMT 四个 dll）     88 个 .cs / 42,131 行
   ├─ studio/     早期独立编辑器（能力已并入 MER）             8 个 .cs
   └─ api/        运行时 GML 注入层（409 个 .gml）
```

- **工程引用**：`gui` → `builder` + `studio` + `mapedit`（单向）。`mapedit` 不引用 builder，靠 `FileRole` / `Paths` 独立定位游戏根。
- **外部依赖**：`<游戏根>\UTMT\{UndertaleModLib, Underanalyzer, Newtonsoft.Json, Magick.NET*}`（`NTL_UTMT_DIR` 可覆盖）；`mapedit` 是 Library，必须经 `ntl-gui.exe mapedit …` 调用（没有 apphost）。
- **运行时数据通道**：`<agent dir>\inbox|outbox|state.json|instances.json`；chapter scope 写游戏根 `Neutraled\agent`，root scope 写 `%LOCALAPPDATA%\DELTARUNE\Neutraled\agent`。
- **依赖倒置风险**：`mapedit` 的 `DumpCode` / `VanillaCode` 直接依赖 UTMT 的 `UndertaleData` 模型，若上游 UTMT 升级会连带影响编辑器；当前 UTMT 是固定版本目录（非 NuGet），无版本锁定文件。

## 3. 问题清单（对照交接文档逐条核实）

### 3.1 交接文档 §4.3（T1–T7）核实结果

| 编号 | 原描述 | 核实结论 | 证据 |
| --- | --- | --- | --- |
| T1 | ch3–ch5 的 B 面遍历未做 | **仍存在（范围需修正）**：仓库里 B 面会话数据只有 ch2（多份）与 ch4（3 份、13 KB 级，属局部探测）；**ch3 与 ch5 完全没有 B 面数据** | `agentmode/traverse/data/` 文件清单（`ch2-bside*.jsonl`、`ch4-bside*.jsonl`、无 ch3/ch5） |
| T2 | 台词英文搜索不可用，方案=扫 `stringsetloc` | **仍存在，但方案描述不准确**：英文原文确实在 dump 代码里，但**不只在 `stringsetloc`** —— ch5 有 `stringsetloc` 3,184 处，另有 `c_msgsetloc`/`c_msgnextloc` 1,306 处；目标台词就在 `obj_town_mid_sans_w.gml:81` 的 `c_msgsetloc(0, "\\E0* Hey^1, are you the ice cream stand?/", "…_gml_50_0")`。lang 表已被汉化覆盖（ch5 `lang_en.json` 16,141 条里 14,361 条含中文；`chapter5_windows` 全目录 json 搜 `ice cream stand` = **0 命中**） | grep + JSON 统计（§7） |
| T3 | ch1 缺 `assets.tsv` 导致 spawn 索引为 0、原版代码数字索引不可读 | **仍存在**：`dump/ch1` 无 `assets.tsv`（ch2–ch5 均有）；`%APPDATA%\Neutraled\mapedit\spawn-ch1.json` = 78 B 空表 | 目录检查 |
| T4 | 原版代码导出无增量 | **仍存在（设计如此）**：`vanilla/chN` 整章导出，换 data.win 需重导；当前只有 `vanilla/ch2` 已导出 | `%APPDATA%\Neutraled\mapedit\vanilla` 仅 ch2 |
| T5 | `--make-bside` 不同步 `dr.ini` | **仍存在（待决策，非缺陷）**：`BSide.cs` 明确不写 `dr.ini`；副作用是存档界面显示名/时间可能与本文件不一致 | `builder/BSide.cs` 注释与实现 |
| T6 | 62 个提交未推送 | **已解决**：已推送，远端 = `5f2fe7c` | `git ls-remote` |
| T7 | 1.2.1 发布包是旧产物 | **仍存在，且比文档描述更严重**（见 §4/H1）：`release\Neutraled-1.2.1\install\ntl-gui.exe` = 64,123,791 B / 2026-11-18 17:50；`release\Neutraled-1.2.0\install\ntl-gui.exe` = 64,166,576 B / 2026-11-19 20:23（**最新一次打包落进了 1.2.0 目录**）；`bin\ntl-gui.exe` = 64,185,267 B / 22:05:20（三者互不相同） | 目录对比 |

### 3.2 本轮**新发现**的问题（交接文档未记录或记错）

| # | 发现 | 依据 |
| --- | --- | --- |
| N1 | **「缓存 key 不含 api 源码」是错的**。`Cache.SignatureRaw` 已含 `api=ApiFingerprint()`、`fonts=`、`build=`（BuilderFingerprint）、`game=`（Steam buildid + depot + backup data.win）、`fast=`、`linebox=`、`extra=`，以及每个启用 mod 的 `Id@Version#ref/data.win(size@mtime)` ⇒ 改 api 正常情况下会自动失效。`--force` 的真实语义是 `skipAllowed=false`（强制重建，不看缓存） | `builder/Cache.cs:166-205`、`builder/Program.cs:2879` |
| N2 | **但 api 指纹用「文件名+大小+mtime」而非内容哈希** ⇒ `git checkout` 还原旧 mtime、或复制时保留时间戳、或改内容同时保留 size 与 mtime 时，会**静默复用旧部署产物** | `builder/Cache.cs:46-66`（`ApiFingerprint`） |
| N3 | **`tools/package.ps1` 默认 `-Version '1.1.0'`**（落后 2 个版本），且输出目录名完全由该参数决定、与 csproj 的 `<Version>` **无交叉校验** ⇒ 不带参数打包会生成 `Neutraled-1.1.0` 目录；带错版本号就出现 §4/H1 的目录漂移 | `tools/package.ps1:9-14, 36` |
| N4 | **发布脚本会先删除同名目录**：`if (Test-Path $rel) { Remove-Item -Recurse -Force }` ⇒ 若改错 `-Version`，上一次的同一目录产物被清空；若只想重打 install，也会连带删掉 src | `tools/package.ps1:45` |
| N5 | **索引/spawn/entities 三类数据在仓库内没有生成器**：`index/README.md` 指向 `p4/tools/build_room_index.py`（仓库内不存在）；`agentmode/traverse/spawnall.py`、`index/build_entities.py` 也只存在于仓库外的 `Desktop\aiwork\out\Neutraled2\` ⇒ 数据不可复现、也无法检测与 data.win 的漂移 | 文件存在性检查（`p4/tools/…`、`tools/…`、`agentmode/traverse/spawnall.py`、`index/build_entities.py` 全为 False） |
| N6 | **agent 调查脚本硬编码本机绝对路径**：`agentmode/traverse/ntl.py:21` `GAME_ROOT = r"C:\\Program Files (x86)\\Steam\\steamapps\\common\\DELTARUNE"`；`agentmode/traverse/_cfg.py:10` 写死 `C:\\Users\\doge_e\\AppData\\Local\\DELTARUNE\\Neutraled\\config.json` ⇒ 换机/换盘直接失效 | 源码 |
| N7 | **`MapeditSelfTest` 是单个 `Run()` 方法（3,156 行）**，没有分组、没有 `--filter`；虽然有内层 try/catch，但**无按主题运行/定位失败组**的能力；17 处 `Note("SKIP …")` 依赖 fixture 数据，本次实测只有 1 处 SKIP | `MapeditSelfTest.cs:15-3171`；本次自测日志 |
| N8 | **`index/entities.json` 与 `bin/` 的边界没有规则**：entities.json 未入库也未 ignore（`.gitignore` 只提到 `faces/index.json`）；`bin/ntl-gui.exe` 是用户唯一入口却被 ignore（发布后必须手工覆盖，容易忘） | `.gitignore`、`bin` 目录 |
| N9 | **1.2.x 没有 tag**，导致「发布包对应哪个提交」无法从 git 追溯（结合 H1 更危险） | `git tag` |
| N10 | **索引两套数据的房间口径不同**：`index/chN.json` 的 `rooms` 数组**只含有对白的房间**（137/260/224/307/229），比 `stats.rooms` 的全房间数（147/278/246/328/252）少 7–10 间；而 `entities.json` 与 `spawn-chN.json` 覆盖全房间实例/脚本。MER 里可能出现「房间里有这个实例，但台词索引里查不到那个房间」的错觉 | 实测 `index/ch1..ch5.json`（`rooms.length` 恰等于 `stats.withDialogue`）；`spawn-chN.json` 的 `rooms` 字段 279/247/329/253 |

### 3.3 交接文档其它结论复核

| 结论 | 复核 |
| --- | --- |
| MER 自测 854 PASS / 0 FAIL | **属实**（本次实跑：854 PASS、0 FAIL、`MAPEDIT-TEST PASS`、exit 0，日志 926 行） |
| 构建可复现（Release，0 错误） | **属实**（本次实跑：0 错误 / 57 警告 / 14.74 s 增量） |
| 快照会覆盖 Create 期差异（B 面 A/B 必须 `warp raw`） | **属实**：`api/ntl_snap.gml:101-111` 应用 `flags` 全表（长度不一致只填交集） |
| 存档有备份与恢复 | **属实**：`SaveGuard`（zip 备份，`MaxBackups = 10`）；`BSide` 有 `--link-saves` junction 与 `LiveSaveDir`/`IsSaveDirLinked` 判定 |
| 台词搜索/动态创建点/头像已交付 | **属实**（`SpawnIndex`、`FaceMap`、`DialogueSearchDialog` 均在 `mapedit` 内，自测含 spawn 断言） |

## 4. 风险分级（高 / 中 / 低）

### 高风险（用户可感知的产物错误或数据/回归事故）

| 编号 | 风险 | 具体依据 | 影响 |
| --- | --- | --- | --- |
| H1 | **发布产物不可追溯、易发错包** | 同一功能存在 3 个不同 exe：`bin` 64,185,267（22:05）、`release\Neutraled-1.2.0\install` 64,166,576（20:23）、`release\Neutraled-1.2.1\install` 64,123,791（11-18）。`package.ps1` 默认 `-Version 1.1.0`、目录名由参数决定且与 csproj 无校验、打包前先 `Remove-Item -Recurse` 目标目录；1.2.x 无 git tag | 用户可能拿到缺功能的旧包，且事后无法从 git 追溯对应提交；错误重打包会静默删除上一次产物 |
| H2 | **`EditorForm.cs` 单文件 7,137 行 / 246 方法 / 50 字段**（无 partial、无 region） | 最长方法 `RebuildInspector` 310 行、`BuildMenu` 305 行、`BuildRightPanel` 209 行；类同时承担 构建 UI、命令分派、选择、批处理、对话、代码工作区、菜单注册 | 任何跨功能改动都可能破坏无关行为；854 条自测只覆盖无 UI 逻辑，**UI 交互回归只能人工发现** |
| H3 | **三类索引数据在仓库内不可复现** | `index/chN.json`（房间→对象→台词 key）、`entities.json`（跨章反查）、`spawn-chN.json`（动态创建）均由仓库外脚本生成；`index/README.md` 指向的 `p4/tools/build_room_index.py` 不存在 | MER 的「精准定位」能力建立在可能过期的数据上；换机器/换 data.win 后无法重建，也无法自动检测漂移 |

### 中风险（维护成本、静默错误、结论不可复现）

| 编号 | 风险 | 依据 |
| --- | --- | --- |
| M1 | 自测无分组 / 无 `--filter`，全部塞在一个 3,156 行方法里 | `MapeditSelfTest.cs:15-3171`；失败时只能看最后一条，无法只跑某一主题 |
| M2 | 部署缓存指纹用 `size + mtime` 而非内容哈希 | `Cache.cs:46-66`（`ApiFingerprint`/`FontsFingerprint` 同）；`git checkout` 还原 mtime 或复制保留时间戳时「内容变了但签名不变」⇒ 静默复用旧产物 |
| M3 | Agent 调查脚本硬编码本机路径，调查结论不可复现 | `traverse/ntl.py:21`（GAME_ROOT 绝对路径）、`traverse/_cfg.py:10`（写死 `C:\Users\doge_e\...`） |
| M4 | 快照覆盖 `flag` 全表，会掩盖 Create 期差异 | `api/ntl_snap.gml:101-111`；正确用法（`warp raw` + `flag` 显式设置）只写在 `docs/BSIDE_AB_TEST.md`，未在命令帮助里强调 —— 误用会得出「A/B 无差异」的假结论 |
| M5 | 文档与代码不一致（3 处） | ①「缓存 key 不含 api 源码」与 `Cache.cs:170` 矛盾；②英文搜索方案只写 `stringsetloc`，实际还有 `c_msgsetloc`/`c_msgnextloc` 1,306 处；③`HANDOFF_AI.md` 的「854 为当前下限」有实测支持，但历史 PASS 数字（845/829/743）散落在旧文档/提交信息里，无单一基线文件 |

### 低风险（整洁度、可读性、可维护性）

| 编号 | 风险 | 依据 |
| --- | --- | --- |
| L1 | `index/entities.json`（4.98 MB）未入库也未 ignore | `.gitignore` 只覆盖 `faces/index.json`；误提交会把仓库撑大 |
| L2 | `docs/` 29 个 md 无索引页，四份 80–230 KB 大部头（MANAGE 102 KB / MER_Loenn_GAP 88 KB / PIPELINE 79 KB / SURVEY_FULL 230 KB） | 新人/AI 无法快速判断该读哪份 |
| L3 | ch1 dump 缺 `assets.tsv`，`spawn-ch1.json` 为空表 | `dump/ch1` 目录检查 |
| L4 | 1.2.x 无 tag | `git tag` 只到 `v1.0.7` |
| L5 | 构建 57 条警告（CA1416 平台分析、CS1998 async 无 await 等，多为既有） | 本次构建输出；不阻塞，但掩盖新警告 |

## 5. 建议改进顺序（含依赖、工作量、验证方式）

### P1 —— 发布链路可靠性（建议先做）
- **做什么**：`package.ps1` 增加「`-Version` 必须等于读出的 csproj `<Version>`」校验；默认值改为从 csproj 读；打包结束后自检 `install\ntl-gui.exe --version` 与 `bin\ntl-gui.exe` 字节数一致；重打 1.2.1（输出到 `release\Neutraled-1.2.1`）；覆盖 `bin\ntl-gui.exe`；给当前提交打 `v1.2.1`。
- **收益**：消除 H1；用户拿到的包与 `bin` 一致；发布可追溯。
- **风险**：低（只动工具脚本与产物，不动业务代码）；注意 `package.ps1` 必须保留 UTF-8 BOM，否则解析器报假语法错误（历史教训）。
- **工作量**：0.5–1 小时。
- **验证**：`release\Neutraled-1.2.1\install\ntl-gui.exe --version` 输出含 `1.2.1`；字节数与 `bin\ntl-gui.exe` 相同；`git tag --list v1.2.1` 有输出；`index`/`src` 文件数与上次一致（约 1012）。

### P2 —— 文档-代码一致性 + 索引可复现
- **做什么**：①修正 `HANDOFF_AI.md` §2.4（缓存签名已含 api 指纹，`--force` 语义是「禁止跳过」）与 §7.1③（英文原文还要扫 `c_msgsetloc`/`c_msgnextloc`）；②把三个生成器入库（`tools/index/build_room_index.py`、`tools/index/spawnall.py`、`tools/index/build_entities.py`），并在生成物头部写入 `sourceDataWin`（SHA256）与 `generatedAt`；③`index/README.md` 改为仓库内可执行命令；④`chN.json`/`spawn-chN.json`/`entities.json` 加漂移检查（MER 打开时比对 data.win 指纹，不一致在界面提示）。
- **收益**：消除 H3 与 M5；MER 的定位能力变成「可重建、可校验」。
- **风险**：中（新增数据字段与提示逻辑，触及 `SpawnIndex`/`index` 读取路径）；需保证旧数据仍能读（向后兼容）。
- **工作量**：2–3 小时。
- **验证**：脚本入库后从干净 checkout 重跑生成，逐项对齐现有值 —— `index/chN.json`：`stats.rooms` = 147/278/246/328/252、`rooms.length`（仅有对白房间）= 137/260/224/307/229；`spawn-chN.json`：`sites` = 0/2870/3337/3620/3526、`objects` = 0/1338/1738/1582/1741；`entities.json`：`objects` = 2394、`generatedAt` 更新且头部含 data.win sha；MER 打开旧数据不报错。

### P3 —— 自测可分组（H2 重构的前置）
- **做什么**：`mapedit-test` 增加 `--list-groups` 与 `--filter <group>`；把 `Run()` 按主题抽成 `static void Group_*`（编辑/瓦片/批处理/对话/头像/代码/索引），**断言内容不变**。
- **收益**：消除 M1；后续拆 `EditorForm` 时能快速验证单一主题；失败定位从「看 900 行输出」变成「跑一组」。
- **风险**：中（移动断言易漏作用域变量；必须以 854 PASS 为准逐组迁移）；不改任何生产代码。
- **工作量**：2–4 小时（机械迁移 + 逐组验证）。
- **验证**：默认全跑仍 854 PASS / 0 FAIL；`--filter codews` 只输出该组并 PASS；`--list-groups` 列出 7 组；每组单独跑合计 = 854。

### 依赖关系

```
P1（发布）      无依赖，可立即做
P2（文档+索引） 无依赖；但『漂移检查』若要读 data.win 指纹，最好在 P1 之后随新包一起发
P3（自测分组）  无依赖；是将来 H2 重构的前置，但不阻塞 P1/P2
```

## 6. 需要用户决策的事项

| # | 事项 | 选项 |
| --- | --- | --- |
| D1 | `mods.off/` 里 39 个 mod 是否恢复 | ①恢复到 `mods/`（会改变用户当前 mod 状态）②保持现状 ③只恢复指定几个 |
| D2 | `--make-bside` 是否同步 `dr.ini` 的 `[G_ch_slot]` | ①同步（存档界面显示一致）②不同步（保持「只改存档文件」）③加开关默认关 |
| D3 | 是否给 ch1 重跑 dump 补 `assets.tsv` | ①重跑（解锁 ch1 spawn 索引与原版代码可读性）②不做（ch1 保持现状） |
| D4 | tag 策略 | ①只打 `v1.2.1` ②补打 1.1.x/1.2.x 历史 tag ③都不打 |
| D5 | `index/entities.json` 与 `bin/ntl-gui.exe` 的版本管控 | ①entities 入库 + bin 加发布校验 ②entities 加 `.gitignore` ③维持现状 |
| D6 | 第二阶段是否授权拆 `EditorForm` / 自测分组 | ①只做 P1/P2 ②加 P3 ③再加 `EditorForm` 拆分（需单独方案） |

## 7. 本次实际执行过的命令、测试结果与证据

### 7.1 实际执行的命令（全部为只读或构建/测试，未改业务代码、未动存档与 mod）

```
git log --oneline -5 ; git status --porcelain ; git status -sb ; git tag --list ; git ls-remote origin refs/heads/main
dotnet build gui\Neutraled.Gui.csproj -c Release      # $env:DOTNET_ROOT=C:\Users\doge_e\.dotnet
dotnet gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <chapter1_windows\data.win> <mer-audit 临时目录>
grep: EditorForm.cs 结构 / MapeditSelfTest 结构 / Injector 缓存 / Cache 签名 / Program --force / BSide junction / ntl_snap flags
grep + Node JSON 统计: chapterN_windows\lang\*.json 语言构成；index\ch2.json 结构；dump/chN 目录完整性
文件存在性检查: p4/tools/build_room_index.py / tools/build_room_index.py / agentmode/traverse/spawnall.py / index/build_entities.py
目录对比: release\Neutraled-{1.2.0,1.2.1}\install\ntl-gui.exe 的字节数与 mtime
```

### 7.2 测试结果（本次实跑，不是历史数字）

| 项 | 结果 |
| --- | --- |
| Release 构建 | **exit 0**；0 错误 / 57 警告 / 14.74 s（增量） |
| MER 自测 | **854 PASS / 0 FAIL**；末行 `MAPEDIT-TEST PASS`；`TEST_EXIT=0`；输出 926 行；**SKIP=1**（`roomref14 ch4: 数据里没有 room_dw_church_darkbell，数字索引解析回房间的断言未执行`） |
| CLI 目录审计 | **通过**：`bin\ntl-gui.exe --help --audit` → `CliCatalog.Known: 224 个 / CliCatalogDetails: 224 条 / --help 默认视图覆盖 224/224 / 结果: 目录完整 ✓`，exit 0 |
| 发布包 | **未重打包**（按约束不动产物）；仅做目录对比 |

### 7.3 证据文件

```
自测日志   C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-audit-selftest.log（926 行）
自测临时   C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-audit\（测试结束已清理 fixture）
索引数据   Neutraled\index\{ch1..ch5,entities}.json
spawn 数据 %APPDATA%\Neutraled\mapedit\spawn-ch1..ch5.json
dump       C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\agentmode\dump\ch1..ch5
B 面数据   Neutraled\agentmode\traverse\data\*bside*
发布包     C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\release\Neutraled-{1.0.8..1.2.1}
```

### 7.4 本报告**未核实**的部分（明确标注，不当成事实）

- `docs/SURVEY_FULL.md`（230 KB）里的逐房间数字未复核，只采信「普通路线 1257 间、ok 1083」这一历史口径；
- `release\Neutraled-1.2.0\install` 里的 exe 是否真包含全部 1.2.1 特性，未逐项验证（只按体积/mtime 判断）；
- `mods.off/` 39 个 mod 各自内容与兼容性未检查；
- 全量 clean 构建（删 obj/bin 后）耗时未测（本轮为增量 14.74 s）。

## 8. 下一阶段建议实施的 1–3 个小任务

**任务 A：修好发布链路并出 1.2.1 正式包**（对应 P1）
- 交付：`package.ps1` 版本校验 + 参数默认从 csproj 读取 + 打完整输出；`release\Neutraled-1.2.1` 重打；`bin\ntl-gui.exe` 覆盖；`git tag v1.2.1` 并推送。
- 验收：`install\ntl-gui.exe --version` = 1.2.1；`install` 里 exe 字节数 = `bin` 里的；`git ls-remote --tags origin | Select-String v1.2.1` 命中。

**任务 B：索引生成器入库 + 数据自带 data.win 指纹**（对应 P2 前半）
- 交付：`tools/index/{build_room_index.py, spawnall.py, build_entities.py}`；生成物写 `sourceDataWin.sha256` 与 `generatedAt`；`index/README.md` 改为仓库内命令；`.gitignore` 明确 `index/entities.json` 策略（按 D5 决定）。
- 验收：从干净 checkout 重跑，`stats.rooms`（147/278/246/328/252）、`rooms.length`（137/260/224/307/229）、`spawn-ch5.sites`（3,526）、`entities.objects`（2,394）与现存数据一致；`entities.json` 头部含 data.win sha。

**任务 C：自测可分组**（对应 P3）
- 交付：`--list-groups` / `--filter <group>`；`Run()` 拆为 7 个 `Group_*` 方法（断言不变）。
- 验收：默认全跑 854 PASS / 0 FAIL；`--filter codews` 只跑该组并 PASS；各组之和 = 854。

> 三者互不阻塞，可按 A → B → C 顺序做；C 完成后才有条件讨论 `EditorForm` 拆分的方案（H2，需单独立项，本次不建议启动）。
