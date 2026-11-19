# DSH 任务 02 · 发布链路修复与 1.2.1 候选包验证报告

- 任务：DSH 任务 02（依据 `docs/AUDIT_01.md`，只修发布链路，不做全面重构）
- 执行时间：2026-11-19（Asia/Shanghai）
- 结论：**候选包验证全部通过；正式发布目录与 `bin\ntl-gui.exe` 均未被改动；改动仅限 `tools/package.ps1` + 本报告；已提交本地 commit，未推送、未打 tag。**
- 环境：Windows NT 10.0.26300.0 / Windows PowerShell 5.1.26100.9818 / .NET SDK 9.0.320（`C:\Users\doge_e\.dotnet\dotnet.exe`，需 `DOTNET_ROOT` + `DOTNET_MULTILEVEL_LOOKUP=0`）

---

## 1. 起始与结束的 Git 状态

| 时点 | 分支 | HEAD | 工作区 |
| --- | --- | --- | --- |
| 任务开始时 | `main`（`## main...origin/main`） | `ffd23e1` | `?? index/entities.json`（未追踪生成物，未动） |
| 任务结束时 | `main` | 本报告的提交（父提交 `ffd23e1`） | 只剩 `?? index/entities.json` |

与审计报告写入的基线 `5f2fe7c` 相差一个提交：就是审计报告自身（`ffd23e1`），**源码未变化**，故按审计结论继续执行，无需另报差异。

提交历史（任务开始时）：

    ffd23e1 docs(audit): 任务 01 现状审计报告（T1-T7 核实 / H1-H3 风险 / D1-D6 待决策 / 任务 A-C 建议）
    5f2fe7c docs(handoff): 同步推送结果与发布包状态，重排后续待办优先级
    17e7f24 docs(handoff): 新增面向 AI 协作的项目交接报告

## 2. 修改文件清单

| 文件 | 变化 | 说明 |
| --- | --- | --- |
| `tools/package.ps1` | 226 行（+226 / −122） | 版本来源改为项目文件、四项目版本交叉校验、显式 `-Version` 校验、路径护栏、staging + swap 原子发布、失败回滚、`--version` 自检、新增 `-NoVerify` / `-KeepStage` |
| `docs/RELEASE_VERIFY_02.md` | 新增（本文件） | 验证报告 |

**未改动**：任何业务代码（api / builder / gui / mapedit / studio 的源码）、`bin\ntl-gui.exe`、`release\Neutraled-1.2.1`、存档与 `mods/ mods.off/`、git tag。

## 3. 打包命令与实际结果

统一调用方式（全部在 Windows PowerShell 5.1 下实跑）：

    powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1 -Out <输出根> [其余参数]

候选包输出根：`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\candidate-02\release`（**独立目录，非正式发布目录**）。

| # | 命令 | 退出码 | 结果 |
| --- | --- | --- | --- |
| 1 | `-Out <候选>` | 0 | 首次成功，22.3 s（含增量 publish） |
| 2 | `-Out <候选>` | 0 | 成功，输出 `[swap] 旧产物已保留为: ...\Neutraled-1.2.1.bak-20261119-225025`，14.5 s |
| 3 | `-Out <候选>` | 0 | 成功，旧 `.bak` 自动清理为最新一份，14.5 s |
| 4 | `-Out <候选> -Version 1.1.0` | 1 | 拒绝打包，未写入任何文件（详见 §8 测试 A/B） |
| 5 | `-Out <候选> -NoPublish` | 1 | 构建失败路径，旧产物未动、staging 自动清理（§8 测试 C） |

候选包目录在结束后包含：`Neutraled-1.2.1`（有效产物）与 `Neutraled-1.2.1.bak-20261119-225131`（上一次的备份目录）。无 `.staging-*` 残留。

## 4. 版本一致性验证

**项目声明（默认版本来源）**：`gui\Neutraled.Gui.csproj`、`builder\Neutraled.Builder.csproj`、`studio\Neutraled.Studio.csproj`、`mapedit\src\ntl-mapedit\ntl-mapedit.csproj` 的 `<Version>` 均为 **1.2.1**，脚本强制四者一致，否则拒绝打包。

- 不传 `-Version` 时脚本打印：`version : 1.2.1   [项目文件（gui\Neutraled.Gui.csproj，四个项目一致）]`
- 显式传 `-Version 1.1.0`：`[package] -Version 1.1.0 与项目声明版本 1.2.1 不一致（拒绝打包，未改动任何文件）`，exit 1。
- `sdk\Neutraled.PluginSdk\*.csproj` 为 `1.0.1`（不同产品线）与 `builder` 的 `AssemblyVersion`（`1.0.1.0`，历史特例）**不参与**校验，属预期。
- 候选包 `README.txt` 版本行为 `Neutraled 1.2.1 —— …`。

**候选 exe 实际运行版本查询**（`install\ntl-gui.exe --version`，exit 0）：

    游戏根: <候选 install 目录>
    Neutraled 1.2.1  （API 1.1.1）
      未检测到游戏目录：可用 --game "<游戏目录>" 指定后再查看游戏版本

打包脚本内部还会自动执行同一条查询，并以**整行正则** `^\s*Neutraled\s+1\.2\.1(\s|$)` 断言，输出 `[verify] --version OK: Neutraled 1.2.1  （API 1.1.1）`；不匹配即整包失败（防止路径里含版本号造成的假通过）。

## 5. 构建产物一致性与 `bin\ntl-gui.exe` 差异成因

| 对象 | 长度 | SHA256 | ProductVersion（内嵌 commit） | mtime |
| --- | --- | --- | --- | --- |
| 候选包 exe（三次构建均此值） | 64,185,262 | `FD3F08DF6E5548950930B265F10326C2AB6AFC1A5912F24C6CD0BC8590380DB7` | `1.2.1+ffd23e186f84bb76a6b1110a93d8f574acedf109` | 打包时 |
| 当前 `bin\ntl-gui.exe` | 64,185,267 | `2CFC206B17B7786D855D04E0C86336CAF99C309FA38CE3D8C22561DED0E71848` | `1.2.1+fe833641772a033424849ec7e816888fd5a73611` | 2026-11-19 22:05:20 |
| 正式 `release\Neutraled-1.2.1\install\ntl-gui.exe` | 64,123,791 | `A6C94F73A20D765CAB27AFC6B797D163370739D87D6DA7D68EF0DB783E9D4CAF` | `1.2.1+8b44d43687b07e4685e7574e12a964c0b9c45456` | 2026-11-18 17:50:31 |

**结论：三者不是同一次构建，差异可解释、非随机。**

1. **同一 HEAD 的构建是确定性的**：同一份源码连续打包三次，候选 exe 长度与 SHA256 完全一致（`FD3F08DF…`），说明差异不来自构建随机性。
2. **ProductVersion 后缀是 git commit（SourceRevisionId）**：候选 = `ffd23e1`（当前 HEAD）；`bin` = `fe83364`（更早的提交，即「代码工作区」那次）；正式包 = `8b44d43`（更早）。⇒ `bin\ntl-gui.exe` 是**旧提交的产物**，与当前源码不是同一构建；5 字节差（64,185,267 vs 64,185,262）来自内嵌版本串与单文件 bundle 压缩差异。
3. 正式包与候选包差 61,471 字节：正式包内嵌更早的 commit，且源码少 23 个文件、多 19 个示例 mod（见 §6），尺寸不可直接对比。

> 依据任务要求「不得仅凭大小相同认定一致」：此处判定依据是 SHA256 + ProductVersion 内嵌 commit，不是文件大小。

## 6. 候选包完整性、清单与差异

候选包结构（`Neutraled-1.2.1\`）：

- `install\`：**4 files / 61.25 MB** — `ntl-gui.exe` 64,185,262 + `web\app.js` 31,766 + `web\index.html` 1,273 + `web\style.css` 6,872
- `src\`：**1020 files / 26.78 MB**（api 414 files / 409 个 `.gml`、docs 31、mapedit 91、builder 122、gui 9、studio 6、tools 24、lang 4 等）
- 根 `README.txt`
- 目录总计 **92,306,680 B**

与正式 `release\Neutraled-1.2.1`（1021 files / 92,629,435 B）的**逐文件清单差异**：

- **多 23 个**：api 5 个（`ntl_agent_walk.gml`、`ntl_agent_walk_tick.gml`、`ntl_face_draw.gml`、`ntl_face_read.gml`、`ntl_face_scan.gml`）、docs 7 个（`AUDIT_01.md`、`CODE_OVERRIDE.md`、`FACE_OVERRIDE.md`、`HANDOFF_AI.md`、`MER_CODE_WORKSPACE.md`、`MER_PLAINLANG.md`、`MER_TRANSLATION.md`）、mapedit 11 个（`CodeEditor.cs`、`CodeSyntax.cs`、`CodeTextEditor.cs`、`CodeWorkspace.cs`、`FaceMap.cs`、`FaceOverrides.cs`、`FacePickerDialog.cs`、`HumanText.cs`、`SpawnIndex.cs`、`StoryScript.cs`、`StoryScriptDialog.cs`）—— 都是正式包之后新增的源码/文档，符合预期。
- **少 19 个**：全部是 `src\mods\{ExampleMod,HookExample,InteropA,InteropB}\...` 示例 mod。原因：`tools/package.ps1` 只复制这 4 个示例目录，而仓库 `Neutraled\mods\` 当前只剩 1 个子目录（其余 39 个在 `mods.off\`）。⇒ **若日后直接用候选包替换正式包，正式包里现存的示例 mod 会消失**（见 §8 第 5 条）。
- 两包都**不含** `index\` 与 `agentmode\`（`$copyDirs` 从未包含，属既定设计，不是本次缺失）。

## 7. 正式发布目录保持不变（证据）

三次打包 + 两次失败测试之后复核正式目录（全程只读）：

    official exe  len=64123791  sha=A6C94F73A20D765C…  mtime=2026-11-18 17:50:31
    official PV   1.2.1+8b44d43687b07e4685e7574e12a964c0b9c45456
    official files=1021  bytes=92629435  root mtime=2026-11-18 17:50:34

与任务开始时的基线**完全一致**（长度、SHA256、ProductVersion、文件数、总字节、目录时间戳全部未变）。`bin\ntl-gui.exe` 也仍是 2026-11-19 22:05:20 的 `2CFC206B…`，未被覆盖。

## 8. 安全路径回归测试（每条均为实跑）

| 编号 | 场景 | 构造 | 期望 | 实际 |
| --- | --- | --- | --- | --- |
| A | 目标目录**已存在**时传错误版本 | `-Version 1.1.0`（候选 `Neutraled-1.2.1` 已存在） | 先在删改之前失败 | exit 1；消息 `[package] -Version 1.1.0 与项目声明版本 1.2.1 不一致（拒绝打包，未改动任何文件）`；候选 exe SHA 与目录 mtime 均未变；`.staging-*` 残留 0 |
| B | 目标目录**不存在**时传错误版本 | 与 A 同，但候选根为空 | 不创建任何目录 | exit 1；候选根未被创建 |
| C | 构建失败 | `-NoPublish`（install 不产出 exe） | 失败并清理，旧产物不动 | exit 1；`[package] installer not found: <stage>\install\ntl-gui.exe`；候选 exe SHA 未变；`.staging-*` 残留 0（`-KeepStage` 才保留） |
| D | 原子替换与备份 | 连续打包两次 | 旧产物改名保留，不删除 | `[swap] 旧产物已保留为: ...\Neutraled-1.2.1.bak-20261119-225025`；第三次后只保留最新一份 `.bak-20261119-225131` |
| E | 版本自检防伪 | staging 路径名含 `1.2.1` | 不能用「路径里出现版本号」蒙混 | 使用整行正则匹配 `--version` 的第一行版本行，输出 `[verify] --version OK` |
| F | UTF-8 BOM 与语法 | 修改后写回 BOM | 目标 PowerShell 可解析执行 | 文件头 `EF BB BF`；`[Parser]::ParseFile` 解析错误 0；全部测试均在 Windows PowerShell 5.1 下执行成功 |

## 9. 已知问题与未验证项

1. **`.bak` 只保留最新一份**：这是「可安全重复执行」的折中（避免发布根无限膨胀），不是缺陷；如需更长历史应另设归档目录。
2. **`--version` 自检会把 staging 目录当游戏根**：该命令当前无副作用，故安全；若将来该命令写文件（如缓存），会污染 staging，需要在验证前加 `--game` 指向真实游戏目录或改为纯内存校验。
3. **未验证 `-Flavor trim`**：trim 会裁掉 `System.Text.Json` 反射依赖，历史上已被判定不可用，脚本保留警告文案，本次未实跑。
4. **未在干净 checkout 复验**：构建依赖 `<游戏根>\UTMT\UndertaleModLib.dll` 等外部 DLL（可用 `NTL_UTMT_DIR` 覆盖），当前只在既有工作区验证。
5. **示例 mod 会在替换正式包时丢失**（§6）：替换前需先把正式包里的 `src\mods\` 示例复制回来，或把 `mods.off\` 中的示例恢复进仓库。
6. **install 内 web 资源仅 3 个文件**：与正式包一致，属当前 GUI 的实际依赖，不是缺漏。

## 10. 下一步（等待负责人确认后才做）

按任务「暂停条件」，以下动作**尚未执行**：

1. 用候选包 `install\ntl-gui.exe` 覆盖 `Neutraled\bin\ntl-gui.exe`（当前仍是旧提交 `fe83364` 的产物）。
2. 用候选包替换正式发布目录 `release\Neutraled-1.2.1`（替换前处理 §9 第 5 条的示例 mod）。
3. 创建并推送 `v1.2.1` tag、推送提交到远端。

建议顺序：先确认本报告 → 再覆盖 `bin`（最小、可回滚）→ 再替换正式目录并补示例 mod → 最后打 tag。
