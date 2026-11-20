# 任务 02：缓存指纹回归测试加固 + 非破坏性验证入口

**范围**：只动 `tools/` 下两个既有回归测试脚本，新增 `tools/verify-fast.ps1`。
**未改动**：`builder/`、`gui/`、`mapedit/` 任何源码；`bin/ntl-gui.exe`；正式发布目录；存档 / `dr.ini` / `mods` / `mods.off` / `index`。

## 1. 结论摘要

| 项 | 结果 |
|---|---|
| 改造后 `cache-build-fp-test.ps1` | 不再触碰仓库构建产物（整套布局复制到 `%TEMP%`）；S1/S2/S2b/S3 全 PASS，耗时 2.3–2.5 s |
| 加固后 `cache-asset-root-test.ps1` | T1–T5 全 PASS；tmp 目录名带 PID；复制失败 → exit 2 且无残留（故障注入实测） |
| 新增 `tools/verify-fast.ps1` | 非破坏性入口（语法检查 + 两项缓存回归），3/3 PASS，约 5 s；明确不部署、不启动游戏 |
| 测试有效性证据 | 用正式包里的**修复前** `ntl-gui.exe` 复现 `api 指纹 = noapi`（T2 断言可区分）；build 缺陷在 `6f2ddce` 修复前的失败输出已留存 |
| 副作用证据 | 跑测试前后 6 个构建产物文件的 size+mtime 完全一致；`%TEMP%` 无新增残留 |

## 2. Phase 1 基线核实（实测）

- 分支 `main`，HEAD `e336528`（`6f2ddce` 的后续提交是 `e336528` 报告提交）；`origin/main..HEAD` = 4 个未推送提交。
- 工作区在任务开始时有 `?? docs/REVIEW_BUNDLE_CACHE_FP.md`、`?? index/entities.json`（均保留，未纳入本任务提交）。
- `tools\verify-all.ps1` 的副作用（决定了不能直接接入它）：每章会改 `mods\AutoTest\...\scr_root_auto.gml`、`Stop-Process DELTARUNE`、`ntl-gui.exe --deploy --chapter ...`、`Start-Process steam://rungameid/1671210`、读 `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`、写 `_test\verify_report.txt`。
  ⇒ **不修改 `verify-all.ps1` 的行为**，另建非破坏性入口。

## 3. Phase 2 改动

### 3.1 `tools/cache-build-fp-test.ps1`：改为 `%TEMP%` 副本布局（核心改动）

旧实现的副作用：直接改**仓库里** `gui\bin\Release\net9.0-windows\ntl-gui.dll` / `ntl-builder.dll` 的 mtime，靠 `try/finally` 还原。若进程被杀、断点、磁盘写入失败，仓库产物会留下被改过的 mtime，进而影响后续部署签名判断。

新实现：

1. 先把整套开发布局复制到 `%TEMP%\ntl-build-fp-<yyyyMMdd-HHmmss>-<PID>\Neutraled\`：
   - `bin` ← `gui\bin\Release\net9.0-windows\` 全量副本（308 files / 约 189 MB）
   - `api` ← 真实 `api/`（414 files / 879 KB）
   - `fonts` ← 真实 `fonts/`（15 files / 1.3 MB）
2. 只改**临时副本**的 mtime 复现缺陷；仓库产物只读。
3. `finally` 双保险恢复临时副本 mtime（即使断言抛异常）；`-Keep` 可保留 tmp 供排查；清理失败打印**警告**（不再静默）。
4. 断言意图不变：S1 基线签名可读 / S2 改 `ntl-gui.dll` mtime 指纹变 / S2b 改 `ntl-builder.dll` mtime 指纹变 / S3 恢复后回到基线。

> 为什么全量复制而不是最小程序集集合：实测只复制 4 个 `ntl-*.dll` + runtimeconfig + deps 会失败——
> `Could not load file or assembly 'UndertaleModLib, Version=0.8.3.0' ... at Neutraled.Builder.Injector..cctor()`。
> 全量复制保真度最高，实测复制+清理合计 ~2.4 s，可接受。

### 3.2 `tools/cache-asset-root-test.ps1`：健壮性与文档对齐

| 问题（旧） | 处理（新） |
|---|---|
| `New-PublishLayout` 在 `try` 之外调用，复制失败会抛裸异常、留下 tmp 目录 | 移入 `try`；异常 → 打印 `[错误]` + `exit 2`；`finally` 负责清理 |
| tmp 名 `yyyyMMdd-HHmmss`（无 PID），同秒并发可能撞车 | 追加 `-<PID>` |
| 清理用 `-ErrorAction SilentlyContinue`，失败静默 | 改为显式捕获并打印 `[警告] ... 请手动删除: <路径>` |
| T5 `Rename-Item api → api-away` 后若断言抛异常则不恢复 | 局部 `try/finally` 保证改名回滚 |
| T4 改动 api 文件 mtime 后不恢复（`-Keep` 时留下被改副本） | 局部 `try/finally` 恢复 |
| 头注释只说「复制真实 api/fonts」，与 `Cache.AssetRoot()` 实际判据（含 `api` 子目录 + 同层有 `builder`/`fonts`/`lang` 之一）不一致 | 头注释改为准确描述判据，并逐条映射到本脚本构造的布局 |
| 无耗时输出 | 增加耗时输出 |

**实现未改**（`Cache.AssetRoot()` 判据本身正确，只需文档对齐；本任务不改业务代码）。

## 4. Phase 3 验证入口

新建 `tools/verify-fast.ps1`（非破坏性）：

1. `tools\*.ps1` 语法检查（`Parser::ParseFile`，逐个报错）
2. `cache-asset-root-test.ps1`（T1–T5，全在 `%TEMP%` 副本上）
3. `cache-build-fp-test.ps1`（S1/S2/S2b/S3，全在 `%TEMP%` 副本上）
4. 可选 `-IncludePackage`：`package-swap-rollback-test.ps1`（发布目录替换回滚保护，输出也全在 `%TEMP%`；默认不跑，因为它会真实执行一次打包，较慢）

脚本内明确声明：**不部署、不启动游戏、不覆盖 `bin/ntl-gui.exe`、不替换正式发布目录、不改存档/Mods/索引**。
完整部署验证仍走 `tools/verify-all.ps1`（会启动游戏），未作任何修改。

## 5. Phase 4 验证记录（命令与真实输出）

### 5.1 语法检查

```
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
[PASS] 语法检查  exit=0  8 个 .ps1
```

### 5.2 两次缓存回归（改造后）

```
===== 缓存 build 指纹回归测试（临时副本布局） =====
PASS  S1 临时布局状态签名可读  sig=62dca1fa3ac48b79
PASS  S2 改 ntl-gui.dll mtime 后签名变化（修复前不变）  base=62dca1fa3ac48b79 touched=f8e9fc445e5376e6
PASS  S2b 改 ntl-builder.dll mtime 后签名变化（修复前不变）  base=62dca1fa3ac48b79 touched=cd5f1fb8eb455af7
PASS  S3 恢复 mtime 后签名回到基线  restored=62dca1fa3ac48b79 base=62dca1fa3ac48b79
耗时: 2476 ms   结果: 全部通过   （exit 0）

===== 部署缓存资产指纹回归测试 =====
PASS  T1 开发布局 api 指纹有效  api=685abc4d36f9cdfc
PASS  T2 模拟发布布局 api 指纹可解析（修复前为 noapi）  api=685abc4d36f9cdfc
PASS  T3 发布布局与开发布局 api 指纹一致  dev=685abc4d36f9cdfc pub=685abc4d36f9cdfc
PASS  T4 改动 api 文件后指纹变化（证明不是常量）  before=685abc4d36f9cdfc after=7b4c738a723fc2ea
PASS  T5 api 目录缺失时降级为 noapi 且正常退出  api=noapi
耗时: 2360 ms   结果: 全部通过   （exit 0）
```

`verify-fast.ps1` 汇总：`结果: 3/3 PASS`（exit 0），`（未部署、未启动游戏、未修改 bin/ 与正式发布目录）`。

### 5.3 测试确实能区分「修复前」（有效性证据）

用正式发布目录里**修复前**的单文件版跑同样的模拟发布布局：

```
old exe: 64123791 B   exit=0
游戏根: C:\Users\doge_e\AppData\Local\Temp\ntl-oldprobe-...\Neutraled
api 指纹    : noapi          ← 修复前恒为 noapi，正是 T2 断言的失败条件
```

`S2/S2b` 在修复前的失败输出（`base=686d78bbf434742d touched=686d78bbf434742d`）已在 `6f2ddce` 提交时实测留存；改造只更换了被测对象（仓库产物 → tmp 副本），断言口径未变。

### 5.4 副作用验证

- 跑 `verify-fast` 前后各取一次 `gui\bin\Release\net9.0-windows\` 下 6 个文件（`ntl-gui.dll`/`ntl-builder.dll`/`ntl-mapedit.dll`/`ntl-studio.dll`/deps/runtimeconfig）的 `size + LastWriteTimeUtc`：**全部一致**。
- `%TEMP%` 下 `ntl-*` 目录：跑测试**无新增残留**。
- 顺带清理一处历史残留 `%TEMP%\ntl-cache-fp-143726`（726 files / 190,924,826 B，2026-11-20T06:37:26Z 由旧版脚本留下）——已在确认路径位于 `%TEMP%` 后删除。

### 5.5 失败路径故障注入（带内测试）

把仓库 `api/` 临时改名，让 `New-PublishLayout` 的 `Copy-Item` 必然失败：

```
FAIL  T1 开发布局 api 指纹有效  api=noapi
[错误] Cannot find path '...\Neutraled\api' because it does not exist.
exit=2（期望 2）
临时目录: 无新增残留 ✓
api 恢复检查: True  文件数=414
恢复后 dev 指纹: api 指纹 = 685abc4d36f9cdfc，状态签名 = 4d3287733839446a
```

### 5.6 保护性基线（任务前后一致）

| 对象 | 实测 |
|---|---|
| `bin\ntl-gui.exe` | 64,185,267 B，mtime 2026-11-19T14:05:20.4175129Z，SHA256 前 16 = `2CFC206B17B7786D` |
| 正式发布目录 `release\Neutraled-1.2.1` | 1021 files / 92,629,435 B |
| `index\entities.json` | 4,976,971 B（未提交、未修改） |
| 存档 `filech*` | 36 files / 678,258 B |
| `mods` / `mods.off` | 1 / 39 个子目录 |

## 6. 未覆盖风险与已知限制

1. **成本**：每次 `cache-build-fp-test` 要复制约 190 MB 到 `%TEMP%`（本机 ~1 s，HDD/杀软环境下可能更慢）。用 `-Keep` 保留 tmp 便于排查，正常退出会自动删除。
2. **文本输出依赖**：两个脚本都靠 `--cache-check` 的标签文本（`状态签名`/`state signature`、`api 指纹`/`api fingerprint`）取值。若这些标签被改，测试会 FAIL（而非静默通过），是安全方向，但需要同步更新正则。
3. **与指纹口径耦合**：S2/S2b/T4 的前提是「当前指纹 = size+mtime」。若将来把指纹改成内容哈希（`docs/AUDIT_01.md` 的 N2/M2），这三个断言会失效或需要改写——这是有意的护栏：改口径必须同时改测试。
4. **未做真实故障注入的部分**：磁盘满、目标目录无写权限、清理阶段 `Remove-Item` 失败。代码路径已按 `try/catch/finally` + 警告实现，但只做了「源目录缺失」一种注入（`api/` 改名）。
5. **`verify-fast.ps1` 的语法检查**用当前宿主解析器（pwsh 7）解析，而 CI/实际运行多用 `powershell.exe` 5.1；脚本均写成 5.1 兼容语法，但两者若有解析差异不会被本入口捕获。
6. **`-IncludePackage` 未在本次运行**：`package-swap-rollback-test.ps1` 会真实执行一次 `package.ps1`（数分钟），本任务未跑，留给需要时手动执行。
7. **无 CI 接入**：仓库没有 CI 配置，本入口只解决「本地/手动可一键跑」，未接自动化流水线。

## 7. 回滚方式

```
git checkout -- tools/cache-asset-root-test.ps1 tools/cache-build-fp-test.ps1
Remove-Item tools/verify-fast.ps1
```
或 `git revert <本任务提交>`。两个测试脚本的重写不改变断言编号与语义，回滚后旧脚本仍可运行（会回到「直接改仓库产物 mtime」的旧行为）。

## 8. 最终工作区状态

```
 M tools/cache-asset-root-test.ps1      （+127/− 行，重写为健壮版）
 M tools/cache-build-fp-test.ps1        （重写为 %TEMP% 副本布局）
?? tools/verify-fast.ps1                （新增，非破坏性入口）
?? docs/TEST_HARDENING_02.md            （本报告）
?? docs/REVIEW_BUNDLE_CACHE_FP.md       （任务前既有，未纳入本任务提交）
?? index/entities.json                  （任务前既有，用户索引，只读）
```

本任务提交只包含前四项；未推送、未打 tag、未改动发布产物与用户数据。
