# verify-fast 对自测证据的 fail-closed 门禁（任务 12）

## 0. 一句话结论

`tools/verify-fast.ps1` 原来只用子进程**退出码**判定「通过」，因此「日志被截断」「某组低于 MinChecks」「有 FAIL 却打印 MAPEDIT-TEST PASS」「用 --allow-stale 强跑」都可能被误判成功。

现在新增 `tools/selftest-gate.ps1`：真实跑一次全量自测，把输出当作**证据**逐条核对（退出码 / 权威组清单 / 每组契约下限 / 断言数自洽 / 结论行唯一且在最后 / 零 FAIL / 零 STALE-OVERRIDE / 必须出现 GUARD ok / 必须是全量），任一条不满足返回 1。

`verify-fast` 再把该门禁接成第 5 项，并新增「结论行断言」：子脚本退出码 0 但日志里没有 `SELFTEST-GATE PASS`（或身份回归没有 `SELFTEST-CONTENT-IDENTITY: N/N PASS`）同样判该项失败；每个子脚本输出独立落日志，身份回归的结论不会被后续步骤覆盖。

回归脚本 `tools/selftest-gate-test.ps1`：**38/38 PASS**（47.8 s，含 1 次真实全量自测 22.9 s）。

## 1. 原来为什么不够

改动前 `tools/verify-fast.ps1`（105 行）的四项子检查统一走：

```powershell
& powershell.exe @a
$code = $LASTEXITCODE
Report $name $code ''
```

即：**只看退出码，不落日志、不解析输出、也完全不跑全量自测**。能骗过它的三类情况：

| 情况 | 结果 |
|---|---|
| 自测日志被截断（例如写到一半被终止），但进程恰好返回 0 | 判通过 |
| `--allow-stale` 被误加（源码与 dll 不一致仍强跑），日志里有 `STALE-OVERRIDE` | 判通过 |
| 某组只跑了少数断言（低于 MinChecks），但结论行仍是 `MAPEDIT-TEST PASS` | 判通过 |

同时 `selftest-identity-test.ps1` 虽然自己会输出 `SELFTEST-CONTENT-IDENTITY: N/N PASS`，但那行只是**文本**，`verify-fast` 从不看它 —— 只要脚本退出码是 0 就算过。

## 2. 基线核实

| 项 | 实测值 |
|---|---|
| HEAD | `8a735ba`（任务 11 内容身份提交） |
| 分支 / 远端 | `main` / `origin/main`；改动前 ahead 15，未推送、未打 tag |
| 工作区 | 仅 `tools/verify-fast.ps1` 被改（+60/−14），新增 3 个未跟踪文件（2 脚本 + 1 文档）；用户未跟踪文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json` 未动 |
| 自测分组 | `--list-groups` 声明 **21 组**，`MapeditSelfTest.cs` 的 `Groups` 表给出每组 MinChecks（合计 755） |
| 全量基线 | 955 PASS / 0 FAIL / 0 SKIP / 21 组，约 21–23 s |
| 旧 verify-fast | 4 项（+`-IncludePackage` 时 5 项），约 18 s |

## 3. 门禁设计（`tools/selftest-gate.ps1`，250 行）

### 3.1 证据来源

1. `ntl-gui.exe mapedit mapedit-test --list-groups` → `groups.log`（**权威组清单**，不是从日志里猜）
2. `ntl-gui.exe mapedit mapedit-test <data.win> <fixture> --print-contract` → `full.log`（完整输出，含每条 `PASS/FAIL` 与 `CONTRACT` 行）
3. 二者的退出码分别记录

`data.win` 只读打开；fixture 目录建在 `%TEMP%` 下的 `LogDir\fixture`，不写仓库。

### 3.2 八项核对

| # | 核对项 | 失败即返回 1 的情形 |
|---|---|---|
| 1 | 退出码 | 自测 exit ≠ 0 |
| 2 | 日志基本完整性 | 日志缺失/为空/行数 < 组数×2+1（疑似截断） |
| 3 | 最终结论行 | 恰有 1 条 `MAPEDIT-TEST PASS` 且是最后一条 `MAPEDIT-TEST` 行；出现任何 `MAPEDIT-TEST FAIL` 即刻失败 |
| 4 | 契约行 | 声明的每组恰有 1 条 `CONTRACT group=<id> checks=<n> min=<m>` + 1 条 `CONTRACT-ACTUAL <id>=<n>`；重复、未声明组、无法解析都失败 |
| 5 | 每组合规 | `checks >= min`，且 `checks == CONTRACT-ACTUAL` |
| 6 | 断言统计自洽 | `^PASS ` 行数 == 各组 checks 之和；`^FAIL ` 行数为 0 |
| 7 | 放行标记与门卫 | `STALE-OVERRIDE` 必须 0 次；`GUARD problem` 必须 0 次；必须出现 `GUARD ok`（证明运行前真的做了程序集身份校验） |
| 8 | 必须全量 | 不得出现 `[filter]` 行 |

### 3.3 输出与退出码

```text
SELFTEST-GATE 组数=21 断言=955（各组下限合计 755）PASS 行=955 FAIL 行=0
  group=file-safety        checks=36 min=28
  …（21 行）
SELFTEST-GATE log=<full.log 路径>
SELFTEST-GATE PASS
```

失败时末尾为：

```text
SELFTEST-GATE FAIL（N 项证据不足）
  - <逐条诊断>
```

退出码：`0` 证据完整且通过；`1` 证据缺失/不完整/有失败；`2` 环境不满足（缺 exe 或 data.win）。

### 3.4 为什么不把 955 写死

完整性由「**组契约自洽**」判断：

- 组清单来自 `--list-groups`（权威），不是日志里出现过的组；
- 每组下限来自 `MapeditSelfTest.Groups` 的 `MinChecks`（编译期契约）；
- 断言总数由各组 checks 求和得到，再与 `^PASS ` 行数交叉核对。

因此新增/删除正常断言只要同步更新 `Groups` 的 `MinChecks`，门禁自动适配，不需要改脚本。

`-MinTotal` 是**可选兜底**（默认 0 = 关闭）：只在确认要守住某个已达成总量时启用，且遵循**只增不减** —— 新增断言后同步上调，不得为「让门禁通过」而下调。

### 3.5 replay 模式（回归测试用）

生产路径必须真实跑一次；`-ReplayLog <full.log> -ReplayGroups <groups.log> -ReplayExit <n>` 只解析既有证据，用于隔离回归构造各种失败场景（不跑自测进程）。

## 4. verify-fast 接线

### 4.1 五项 + 日志 + 结论行断言

| # | 检查 | 结论行要求 |
|---|---|---|
| 1 | `tools\*.ps1` 语法检查 | — |
| 2 | 缓存 asset 根指纹回归 | — |
| 3 | 缓存 build 指纹回归 | — |
| 4 | 自测程序集身份回归 | `SELFTEST-CONTENT-IDENTITY: N/N PASS`（正则要求分子等于分母） |
| 5 | **自测证据门禁（本任务新增）** | `SELFTEST-GATE PASS` |
| 6 | 发布目录替换回滚保护（仅 `-IncludePackage`） | — |

`$total` 由 4 改为 **5**（`-IncludePackage` 时 6）。

`Invoke-ChildScript` 新增两个参数：

- `-logName`：把子脚本 stdout+stderr 用 `Tee-Object` 落成 `$LogDir\NN-*.log`，同时照常打到控制台；
- `-require`：正则数组，全部必须在日志文本里匹配到，否则该项判失败（**即使子进程 exit 0**），诊断写成 `子脚本 exit=0，但证据不足: 未匹配结论行 /…/`。

日志文件名带步骤号（`02-cache-asset-root.log` … `06-package-swap-rollback.log`），互不覆盖。

### 4.2 身份回归不会被后续步骤覆盖

原来四项共用一份进程输出（甚至不落盘），身份回归的「9/9 PASS」结论只能靠退出码间接承载。现在它单独成文件 `04-selftest-identity.log`，`05-selftest-gate.log` 是另一个文件；`verify-fast` 结尾打印日志目录，事后可复核每一步的结论行。

## 5. 回归测试（`tools/selftest-gate-test.ps1`，38 项）

### 5.1 场景清单

| 组 | 场景 | 期望 |
|---|---|---|
| A | 真实全量：门禁 exit 0 + `SELFTEST-GATE PASS` + 摘要可解析 + 组数 ≥ 21 + 断言 ≥ 下限合计 + PASS 行 == 断言数 + 0 FAIL + 无 STALE-OVERRIDE + 边界不变 + 日志落盘（11 项） | 全 PASS |
| B | replay：baseline 复放 | exit 0 |
| B | 自测 exit=1 / exit=3（身份拒绝） | exit 1 |
| B | 含 `STALE-OVERRIDE`（另测诊断点名） | exit 1 |
| B | 截断末 3 行（缺最终 PASS） | exit 1 |
| B | 删除某组 `CONTRACT` 行（另测诊断点名该组） | exit 1 |
| B | 某组 `checks=10 < min=76`（另测诊断点名该组） | exit 1 |
| B | 把一条真实 `PASS ` 行改成 `FAIL `（另测诊断点名 FAIL） | exit 1 |
| B | 重复 `CONTRACT` 行 | exit 1 |
| B | `groups.log` 多声明一个组（另测诊断点名该组） | exit 1 |
| B | 日志缺失 / 空 / 垃圾字节 + 伪造 PASS | exit 1 |
| B | **不误报**：LF 行尾 + `/` 路径分隔符 + 合法附加诊断行（`note:`/`SOURCE`/`MTIME`/`FIXTURE`） | exit 0 |
| B | `-MinTotal 9999` / `-MinTotal 900` | exit 1 / exit 0 |
| C | verify-fast 桩：全绿 → 5/5 PASS；gate exit 0 但结论行 FAIL → 整体失败；identity 8/9 PASS → 整体失败；gate exit 1 → 该项 FAIL；身份与门禁日志各自独立可复核 | — |

### 5.2 实测结果

```text
===== 自测证据门禁回归（工作目录 %TEMP%\ntl-selftest-gate-test-<pid>） =====
--- A. 真实全量：门禁必须 PASS，保护边界不变 ---
  真实全量用时 22.9 s，exit=0
--- B. replay 场景：门禁必须 fail-closed ---
--- C. verify-fast 接线：结论行不足必须整体失败 ---
SELFTEST-GATE-TEST: 38/38 PASS
```

一次运行约 **48 s**（1 次真实全量自测 + 20 次 replay + 6 次 verify-fast 桩）。
保护边界快照（A 组）覆盖：`%LOCALAPPDATA%\DELTARUNE` 下的 `file*` 存档与 `*.ini`、`bin\ntl-gui.exe`、`index\entities.json`、`Mods`、`mods.off`、`release` —— 跑前跑后逐项比对，全部一致。

## 6. 验证结果（本任务实测）

证据目录：`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\verify-gate\final\${bt}

| 项 | 命令 | 结果 |
|---|---|---|
| mapedit Release 构建 | `dotnet build mapedit\src\ntl-mapedit\ntl-mapedit.csproj -c Release` | **exit=0**，0 error（32 warning 为既有），11.0 s |
| gui Release 构建 | `dotnet build gui\Neutraled.Gui.csproj -c Release` | **exit=0**，0 error（82 warning 为既有），9.32 s |
| 全量自测 | `ntl-gui.exe mapedit mapedit-test <ch1 data.win> <fixture> --print-contract` | **955 PASS / 0 FAIL / 0 SKIP / 21 组**，末行 `MAPEDIT-TEST PASS`，21.9 s |
| ui-feedback 组 | `--filter ui-feedback` | **96 PASS / 0 FAIL** |
| roomrefs 组 | `--filter roomrefs` | **133 PASS / 0 FAIL** |
| 身份回归 | `tools\selftest-identity-test.ps1`（Windows PowerShell 5.1） | **9/9 PASS**（另 2 项 SKIP：缺 `-OldAssembly` / `-NoContentAssembly` 样本） |
| 门禁单跑 | `tools\selftest-gate.ps1` | **exit=0**，21 组 / 955 断言 / 下限合计 755 / PASS 行 955 / FAIL 行 0，21.9 s |
| 门禁回归 | `tools\selftest-gate-test.ps1` | **38/38 PASS**，47.8 s |
| 快速验证 | `tools\verify-fast.ps1` | **5/5 PASS**，exit=0，**38.5 s**，日志目录 `…\final\vf-final` |
| **pwsh 7 双宿主** | `pwsh -File tools\selftest-identity-test.ps1` | **未验证** —— 本机无 `pwsh`（PATH、`C:\Program Files\PowerShell\7`、`WindowsApps` 均无；仅 Windows PowerShell 5.1.26100.9818）。任务 12 的「pwsh 7 + 5.1 双宿主」中的 pwsh 7 一项无法在本环境验证。 |

`verify-fast` 终态输出（节选）：

```text
SELFTEST-GATE 组数=21 断言=955（各组下限合计 755）PASS 行=955 FAIL 行=0
  group=file-safety        checks=36 min=28
  …
  group=identity           checks=34 min=27
SELFTEST-GATE PASS
verify-fast exit=0 elapsed_s=38.5
[PASS] 自测证据门禁（fail-closed）  exit=0  log=…\final\vf-final\05-selftest-gate.log
结果: 5/5 PASS
日志目录: …\final\vf-final
（未部署、未启动游戏、未修改 bin/ 与正式发布目录）
```

## 7. 未解决风险

1. **门禁依赖自测输出格式**：`CONTRACT` / `CONTRACT-ACTUAL` / `MAPEDIT-TEST PASS` 是 `MapeditSelfTest.cs` 的输出契约。格式若变更，门禁会以「无法解析契约行 / 摘要行」失败 —— 这是刻意的 fail-closed，改格式时须同步改本门禁与回归脚本。
2. **replay 模式不验证真实运行**：它只证明「同一份日志在门禁眼里是否 fail-closed」，真实证据由 A 组那一次全量跑提供。
3. **`--list-groups` 格式**：解析规则是「行首两空格 + 组 id + 两个以上空格 + 标题」，与 `MapeditSelfTest` 的 `PadRight(18)` 输出对齐；若改为别的列宽，解析会退化成「解析出 0 组」而失败（不会静默放过）。
4. **不覆盖进程被强杀**：门禁检查「已落盘的日志 + 退出码」；如果自测进程被 TaskKill 且退出码仍为 0（Windows 上少见），只能靠「断言数 == PASS 行数 + 结论行唯一」兜住大部分情形。
5. **不覆盖并发**：两次 `verify-fast` 同时跑会争用 `bin\Release` 下的程序集与 `%TEMP%` 证据目录；门禁用 `-LogDir` 隔开，但未做互斥锁。
6. **pwsh 7 未验证**（见第 6 章末行）。
7. **身份回归的 2 个 SKIP 场景**（旧格式程序集、无内容清单程序集）需外部样本，本环境未验证 —— 这是任务 11 既有的限制，非本次引入。

## 8. 维护成本与兼容性

- 新增两个脚本、改一个脚本，**不改任何生产代码**（`mapedit/src`、`gui`、`builder` 均无改动；`mapedit\README.md:296` 的基线数字不变）。
- 编码纪律：`.ps1` = CRLF + UTF-8 **BOM**（Windows PowerShell 5.1 读中文必需）；`.md` = LF + UTF-8 无 BOM。
- 兼容性：全部 5.1 兼容语法；`verify-fast` 用 `powershell.exe` 跑子脚本（与既有行为一致），回归测试同样用 `powershell.exe` 跑门禁。
- 耗时：`verify-fast` 从约 18 s 增至约 **38.5 s**（新增门禁含一次 21.9 s 全量自测）；回归脚本约 **48 s**。

## 9. 复现命令

```powershell
# 门禁单跑（真实全量自测）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\selftest-gate.ps1 -LogDir "$env:TEMP\gate-evidence"

# 只看既有证据（回归用）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\selftest-gate.ps1 -ReplayLog <evidence>\full.log -ReplayGroups <evidence>\groups.log -ReplayExit 0

# 门禁自身的隔离回归（38 项，约 48 s）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\selftest-gate-test.ps1 -Keep

# 完整快速验证（5 项，约 38.5 s）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```
