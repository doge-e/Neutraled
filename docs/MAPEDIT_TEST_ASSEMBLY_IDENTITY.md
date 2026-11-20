# MER 自测程序集身份校验（任务 10）

日期：2026-11-20　基线提交：`12669bb`（`main`，`origin/main` ahead 13）　环境：Windows + .NET 9（`C:\Users\doge_e\.dotnet`）

## 0. 一句话结论

`ntl-gui.exe mapedit mapedit-test` 实际加载的是 `gui\bin\Release\net9.0-windows\ntl-mapedit.dll`，而不是源码本身。
只构建 `ntl-mapedit.csproj` 不会更新 GUI 目录里的这份副本，于是「新写的断言一条都没跑」和「MAPEDIT-TEST PASS」可以同时成立。
任务 10 在 GUI 侧加了**不可绕过的门卫**（覆盖度 + 路径），在 mapedit 侧加了**身份与新鲜度诊断 + 契约下限**：加载的 DLL 不具备自测身份、路径与预期不符、或源码比 DLL 新时，一律**拒绝运行并返回退出码 3**，绝不输出 PASS。

## 1. 问题：静默加载旧 DLL 会输出假 PASS

任务 09 现场：`gui\bin\Release\net9.0-windows\ntl-mapedit.dll` 是 17:27 的旧构建，
而 `MapeditSelfTest.cs` 里新加的 15 条 `dpiplace:` 断言只存在于更新的源码里。跑 `--filter ui-feedback` 仍然打印 `MAPEDIT-TEST PASS` 并返回 0。

复现证据（本轮实测，2026-11-20）：

1. 从上一提交 `127d9b9` 用 `git archive --format=tar` 解包，`$env:NTL_UTMT_DIR='<游戏根>\UTMT'`，构建得到**旧** `ntl-mapedit.dll`（1,489,920 B，`FileVersion 1.2.1.0`、`ProductVersion 1.2.1` 无 commit 后缀）。
2. 把 `gui\bin\Release\net9.0-windows` 整目录复制到隔离 harness，用旧 DLL 覆盖其中的 `ntl-mapedit.dll`。
3. 跑 `ntl-gui.exe mapedit mapedit-test <游戏根>\chapter1_windows\data.win <临时 work> --filter ui-feedback`：
   **`exit=0`、`PASS=81`、`FAIL=0`、`dpiplace:` 出现 0 次、末尾 `MAPEDIT-TEST PASS`**。
   同一命令换成新 DLL（1,508,352 B）是 **96 PASS**（含 15 条 `dpiplace:`）。旧 DLL 静默吃掉了任务 09 全部新增断言。

排除掉的两条伪判据：

- 「DLL 比 exe 新即可疑」——apphost `ntl-gui.exe` 只在首次生成后不更新，增量构建里 DLL 比它新是正常现象。
- 「`ProductVersion` 里的 commit 必须等于 HEAD」——本轮三个 DLL 都写着 `1.2.1+127d9b9…`，而 HEAD 早就是 `12669bb`；构建发生在提交之前，内容其实是新的，用它做拒绝条件会稳定误报。

## 2. 基线核实（改动前）

- 仓库：`C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`；分支 `main` @ `12669bb`；`origin/main..HEAD` = 13，`HEAD..origin/main` = 0；remote `git@github.com:doge-e/Neutraled.git`。
- 工作区只有两个**用户未跟踪文件**：`docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json` —— 本轮全程只读、未改动、未提交。
- 自测入口：`mapedit/src/ntl-mapedit/Program.cs` 的 `mapedit-test` 分支（`--list-groups` / `--filter` / `--print-contract` / `--allow-stale` / `--expect-assembly`），最终转发到 `MapeditSelfTest.Run(src, workDir, filter)`。
- 分组表：`MapeditSelfTest.Groups`（20 组，`GroupSpec(Id, Title, MinChecks)`），`ListGroups()` 打印；末尾统一 `MAPEDIT-TEST PASS` / `MAPEDIT-TEST FAIL (n)` + `return fails == 0 ? 0 : 1`。
- 构建链：`gui/Neutraled.Gui.csproj` 通过 `ProjectReference` 把 `ntl-mapedit` 输出复制到 `gui\bin\...` —— **只构建 mapedit 项目不会更新 GUI 目录里的副本**，这是问题根源。
- `tools/verify-fast.ps1` 原本只跑 3 项（脚本语法、缓存 asset 根指纹、缓存 build 指纹），**不跑 mapedit 自测**。

## 3. 机制设计

### 3.1 门卫必须放在 GUI 侧

`mapedit` 内部的任何防护代码都来自被加载的那份 DLL。如果门卫写在 `MapeditSelfTest` 里，旧 DLL 里的旧代码根本不认识新开关，仍会静默 PASS。
因此新增 `gui/SelfTestGuard.cs`（97 行），在 `gui/Program.cs` 把 `mapedit-test` 转发给 `NtlMapEdit.Program.Main` **之前**执行：

```csharp
if (rest.Length > 0 && rest[0].Equals('mapedit-test', StringComparison.OrdinalIgnoreCase))
{
    int guard = SelfTestGuard.Ensure(rest);
    if (guard != 0) return guard;
}
```

`SelfTestGuard.Ensure` 做两件不需要信任被测 DLL 逻辑的事：

1. **覆盖度**：`typeof(NtlMapEdit.Program).Assembly.GetType('NtlMapEdit.SelfTestIdentity', false) == null` → 说明这是旧构建或被替换的副本，拒绝。
2. **路径**：`asm.Location` 必须等于 `Path.Combine(AppContext.BaseDirectory, 'ntl-mapedit.dll')`（OrdinalIgnoreCase）→ 防止「预期的目录里是新的、实际加载的是别处的」。

拒绝时打印 `GUARD problem: …` + `MAPEDIT-TEST FAIL: 拒绝运行自测（加载的 ntl-mapedit.dll 与当前源码不一致）` + 修法，返回 `3`，**不出现** `MAPEDIT-TEST PASS`。

### 3.2 mapedit 侧的身份与新鲜度（`mapedit/src/ntl-mapedit/SelfTestIdentity.cs`，203 行）

- `DescribeAssembly()`：路径、字节数、SHA256、mtime、FileVersion、ProductVersion，输出单行 `ASSEMBLY …`（字段固定顺序，供脚本解析）。**路径是唯一权威，时间与大小只作诊断**。
- `FindSourceRoot(startDir)`：从起点向上最多 8 层找含 `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` 的目录；找不到返回 `null`（必须与「过期」区分）。
- `NewestSource(repoRoot)`：扫该目录下 `*.cs` / `*.csproj`（排除 `bin/`、`obj/`），取最新 mtime，输出 `SOURCE root=… files=… newest=…@…`。
- `Evaluate(…)`：四态 —— `Fresh`（源码不新于程序集）、`Stale`（源码更新，必须拒绝）、`NoSourceTree`（找不到源码树，降级）、`NoAssemblyFile`（单文件发布/内存加载，降级）；容差 2 s 只吸收文件系统时间精度。
- `MatchesExpectation(actual, expect)`：`--expect-assembly` 传入的期望产物路径与实际加载路径的**全名比对**（不比较时间）。

`CheckAssemblyIdentity` 在 `Run` 开头执行，输出 `ASSEMBLY` / `SOURCE` / `IDENTITY freshness=…` 三行，然后：

| 条件 | 行为 | 退出码 |
| --- | --- | --- |
| `--expect-assembly` 与实际路径不符 | 打印 `MAPEDIT-TEST FAIL: --expect-assembly 不一致…` | 3 |
| `freshness=stale` 且无 `--allow-stale` | 打印 `MAPEDIT-TEST FAIL: 加载的 ntl-mapedit.dll 比源码旧，拒绝运行（否则会输出假 PASS）` + 修法 | 3 |
| `freshness=stale` 且有 `--allow-stale` | 打印 `STALE-OVERRIDE 已用 --allow-stale 强制执行：结果可能缺少源码里的新断言，不能当作通过证据。` | 继续（0/1） |
| `fresh` / `no-source-tree` / `no-assembly-file` | 继续 | 0/1 |

退出码语义统一为：**0 全部通过 / 1 有断言失败 / 2 参数或环境错误 / 3 身份或新鲜度不满足（拒绝运行）**。

### 3.3 契约下限（防止「零条发现也算通过」）

`Groups` 表每组新增 `MinChecks`，取实测断言数的约 80%（file-safety 28 / doc-roundtrip 16 / live-save 9 / mod-startup 12 / canvas-target 27 / backup-rotate 13 / clone-instance 12 / backup-save 4 / keymap-transform 68 / tiles-place 51 / autotile 35 / layers 42 / pipette 11 / editor-files 36 / selection-learn 20 / ui-feedback 76 / roomrefs 106 / shortcuts 33 / catalog-static 109 / codews 20 / identity 14）。
组内实际执行数低于下限时**记为 FAIL 并写明**，而不是静默通过；`--print-contract` 会输出 `CONTRACT-ACTUAL <组>=<实测数>` 与 `CONTRACT group=… checks=… min=…`，方便新增或删除测试后回填。
实测（本轮）：`ui-feedback=96`、`roomrefs=133`、`identity=18`、全量 **939 PASS / 0 FAIL**。

### 3.4 关键决策与理由

- **门卫在 GUI 侧**：如前所述，mapedit 内部代码属于被测对象，不可信。
- **不用时间戳或 commit 做唯一拒绝判据**：增量构建（DLL 比 apphost 新）、提交前构建（ProductVersion 落后 HEAD）都会误报；改为「覆盖度 + 路径」必须过、时间只做 `stale` 诊断。
- **源码树只从 `AppContext.BaseDirectory` 向上找**：本轮回归脚本一开始把 `Environment.CurrentDirectory` 作为回退，结果隔离 harness 里的当前目录仍指向真实仓库，导致「仓库外/发布目录运行」被误判成 `stale`（实测 2 条 FAIL）。去掉回退后，`no-source-tree` 才真正代表「这份 DLL 不在源码树里」。
- **拒绝要能定位问题**：失败输出同时给出实际加载路径、字节数、SHA256、源码最新文件与时间差，以及一条可直接执行的修法命令。

## 4. 实际改动（`git diff --numstat` 实测）

| 文件 | 变更 | 说明 |
| --- | --- | --- |
| `gui/Program.cs` | +7 / −0 | mapedit-test 分支前置门卫 |
| `gui/SelfTestGuard.cs` | 新文件 97 行 | 覆盖度 + 路径检查，`ExitRefused = 3` |
| `mapedit/src/ntl-mapedit/SelfTestIdentity.cs` | 新文件 203 行 | 身份、源码树、新鲜度、期望路径比对 |
| `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | +189 / −23 | 三行身份输出 + 拒绝策略 + 契约下限 + identity 组 18 条断言 |
| `mapedit/src/ntl-mapedit/Program.cs` | +23 / −3 | `--print-contract` / `--allow-stale` / `--expect-assembly` 解析与用法串 |
| `tools/selftest-identity-test.ps1` | 新文件 148 行 | 6 场景回归（隔离副本） |
| `tools/verify-fast.ps1` | +4 / −2 | 新增第 4 项「自测程序集身份回归」，`-IncludePackage` 时第 5 项 |

行尾与编码：`.cs` 一律 LF + UTF-8 无 BOM，`.ps1` 保持仓库既有 CRLF + UTF-8 BOM，`.md` LF。

## 5. 验证结果（全部实测）

| 场景 | 命令要点 | 退出码 | 关键输出 | 日志 |
| --- | --- | --- | --- | --- |
| 仓库内正常 | `--filter identity` | 0 | `GUARD ok`、`freshness=fresh`、`MAPEDIT-TEST PASS` | `run1-identity.log` |
| **旧 DLL（任务 09 现场）** | 隔离 harness + 1,489,920 B 旧 DLL、`--filter ui-feedback` | **3** | `GUARD problem: 加载的 ntl-mapedit.dll 里没有 NtlMapEdit.SelfTestIdentity…`，**无 PASS** | `harness-old-dll.log` |
| 新 DLL 在仓库外 | 隔离 harness、无源码树 | 0 | `SOURCE root=none`、`freshness=no-source-tree`、PASS | `harness-new-dll.log` |
| 源码比 DLL 新 | harness 内造源码 mtime = DLL + 5 min | **3** | `IDENTITY freshness=stale … 源码新 300 s` + 拒绝运行 | `harness-stale.log` |
| `--allow-stale` | 同上加开关 | 0 | `STALE-OVERRIDE … 不能当作通过证据` | `harness-stale-override.log` |
| `--expect-assembly` 不符 | 指向不存在路径 | **3** | `--expect-assembly 不一致` | `expect-wrong.log` |
| `--filter ui-feedback` | 仓库内 | 0 | 96 PASS，`dpiplace:` 15 条 | `filter-ui-feedback.log` |
| `--filter roomrefs` | 仓库内 | 0 | 133 PASS，`dpiplace:` 0 条 | `filter-roomrefs.log` |
| 全量 | `--print-contract` | 0 | **939 PASS / 0 FAIL**，`CONTRACT-ACTUAL identity=18` | `full3-with-contract.log` |
| 回归脚本 | `tools\selftest-identity-test.ps1` | 0 | **6/6 PASS**（含 `-OldAssembly`） | `%TEMP%\ntl-selftest-identity-*` |
| `verify-fast` | 4 项 | 0 | **4/4 PASS**，总耗时 **10.7 s** | `verify-fast-after.log` |

构建耗时（Release，已暖 `obj`）：`ntl-mapedit.csproj` 2.7–3.2 s，`Neutraled.Gui.csproj` 1.4–1.7 s，均 0 错误。
自测开销：每次运行多做一次 SHA256（约 1.5 MB，毫秒级）与一次源码树扫描（95 个文件），`--filter identity` 仍是秒级。

### 5.1 回归脚本 `tools/selftest-identity-test.ps1`

6 个场景全部在 `%TEMP%\ntl-selftest-identity-<pid>` 的**隔离副本**上跑，不碰仓库构建产物、不改真实时间戳、不重命名仓库目录：

1. 仓库内正常放行（fresh + PASS）
2. harness 造「源码比 DLL 新」→ 3 且不出现 PASS
3. 同 harness 加 `--allow-stale` → 0 + `STALE-OVERRIDE`
4. 删掉 harness 里的源码树 → 0 + `no-source-tree`（发布版与仓库外不误报）
5. `--expect-assembly` 指向不存在路径 → 3
6. `-OldAssembly` 指定旧程序集 → 3 + `GUARD problem`（未提供时打印 `[SKIP]`）

实测：`pwsh` 与 **Windows PowerShell 5.1** 双环境均通过；接进 `verify-fast` 时默认不传 `-OldAssembly`，所以 verify-fast 里是 5 个 PASS + 1 个 SKIP，仍判为通过。

## 6. 维护成本与兼容性

- **新增或删除断言后要回填 `MinChecks`**：跑一次 `--print-contract` 拿到 `CONTRACT-ACTUAL`，按约 80% 更新对应组的数字即可；这是唯一需要人工跟进的维护点。
- **发布包与仓库外运行**：找不到源码树 → `no-source-tree` 降级放行（不会误报），覆盖度与路径检查仍然生效。
- **单文件发布与内存加载**：`asm.Location` 可能为空 → `NoAssemblyFile`，只依赖覆盖度检查，不做新鲜度判断。
- **对正常构建与 MER 运行零影响**：门卫只在 `mapedit-test` 子命令路径上执行；GUI 与编辑器启动路径一行未改。
- **CI 与脚本可解析**：`GUARD …`、`ASSEMBLY …`、`SOURCE …`、`IDENTITY freshness=…`、`STALE-OVERRIDE`、`CONTRACT-ACTUAL …` 都是固定前缀的单行文本。

## 7. 未解决风险

1. **内容等价的重新构建会触发 `stale`**：只要源码 mtime 比 DLL 新就拒绝，即使内容等价（例如仅做 `git checkout` 恢复文件）。可用 `--allow-stale` 显式放行，但那会把「证据」降级为「声明」。
2. **时间戳判据可被绕过**：把源码 mtime 改旧，或在时间精度较差、时钟漂移的文件系统上读写，可能漏判 `stale`；此时仍靠覆盖度检查兜底，但它只能发现「旧 DLL 缺少新类」，发现不了「有类但断言更少」。
3. **`--allow-stale` 的存在本身**：CI 里若误加该开关会重新出现假 PASS；脚本必须显式检查日志中是否含 `STALE-OVERRIDE`（本仓库的 `verify-fast` 不加）。
4. **契约下限只保证数量**：断言写得弱、或把一条断言拆成两条，都能骗过 `MinChecks`，仍需 code review。
5. **Windows 专属**：路径比较、apphost、PowerShell 回归脚本都按 Windows 编写；跨平台需要另做。

## 8. 下一项最值得投入的项目级改进

把「新鲜度」从 **mtime** 换成**源码树内容哈希**：对 `mapedit/src/ntl-mapedit` 下参与构建的 `*.cs` / `*.csproj`（排除 `bin/`、`obj/`）按相对路径排序后做 SHA256，把该哈希写进程序集（`AssemblyMetadata`）或随构建产物落一个 `.identity.json`。

理由：

- 消除风险 1（内容等价的重建不再误报）；
- 消除风险 2（改 mtime 无法绕过身份检查）；
- 跨机器与跨目录可比，发布包可以携带「这份 DLL 由哪份源码构建」的证据；
- 与门卫的「路径唯一权威」并不冲突：路径证明「加载的是它」，哈希证明「它是当前源码的产物」。

次选：把 `--expect-assembly` 的自动推算（`AppContext.BaseDirectory` 下的 `ntl-mapedit.dll`）与全量自测一起接进 `tools\package.ps1` 的发布前检查，避免「发布包里躺着旧 DLL」这类问题流到用户侧。

