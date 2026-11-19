# 任务 03 验证报告：发布目录替换失败时的回滚保护

- 日期：2026-11-19
- 对象：`tools/package.ps1`（发布打包器）
- 结论：**已修复并验证通过（28/28 断言 PASS）。替换失败时能自动恢复原正式目录并校验一致性；恢复也失败时保留全部可恢复内容并明确报告三处路径与状态。改动仅限 `tools/package.ps1` + 新增测试脚本 + 本报告；未覆盖 `bin\ntl-gui.exe`、未替换正式发布目录、未打 tag、未推送。**

## 1. 起止状态

| 项 | 值 |
| --- | --- |
| 分支 | `main` |
| 任务 02 提交（起点） | `237a9f4` fix(tools): 发布脚本读项目版本 + 原子 staging 发布，失败不损坏旧产物（任务 02） |
| 本任务改动 | `M tools/package.ps1`、`?? tools/package-swap-rollback-test.ps1`、`?? docs/RELEASE_VERIFY_03.md` |
| 未纳入提交的既有未跟踪文件 | `?? index/entities.json`（任务前既有，保持未跟踪） |

## 2. 修复前的缺陷

替换段（改前 226 行版本的第 197–206 行）为：

```powershell
if (Test-Path -LiteralPath $rel) {
    $backup = $rel + '.bak-' + $stamp
    Move-Item -LiteralPath $rel -Destination $backup
    Write-Host ('  [swap] 旧产物已保留为: ' + $backup)
}
Move-Item -LiteralPath $stage -Destination $rel
$ok = $true
```

失败路径：第一个 `Move-Item` 成功（正式目录已变成 `.bak-<stamp>`）后，第二个 `Move-Item`（staging → 正式目录）失败 ⇒ catch 只调用 `Fail` 打印后 `exit 1`，`finally` 又因 `-not $ok` 删除 staging ⇒ **正式目录缺失，备份在原地但无人恢复**。

## 3. 修改清单（`tools/package.ps1`，226 → 284 行，UTF-8 BOM 保留）

1. 新增参数：`[ValidateSet('none','swap','restore')][string]$FailAt = 'none'`（仅测试注入，正式发布保持 `none`）。
2. 新增辅助函数 `Get-DirFingerprint([string]$path)`：返回 `Files`（递归文件数）与 `ExeLen`（`install\ntl-gui.exe` 字节数），用于恢复后一致性校验。
3. 新增 `$protectStage = $false`；`finally` 改为 `if ($KeepStage -or $protectStage)` 才保留 staging —— 恢复失败时 staging 必须留下作为人工恢复素材。
4. **替换段整体重写**：
   - 备份名冲突时追加 8 位 guid 后缀（同一秒重跑不会把旧目录塞进已存在的备份目录）。
   - 用实际文件系统状态判定「是否已移走」：`$relMoved = -not (Test-Path -LiteralPath $rel)`，不依赖异常类型。
   - staging 移入失败时：
     - 若正式目录还在原地 → 直接失败，不动物任何东西；
     - 若已移走 → 立即把备份移回，并用 `Get-DirFingerprint` 与替换前指纹比对（文件数 + 安装器字节数），一致才声明「已恢复」；
     - 恢复动作本身失败（或恢复后校验不一致）→ 设置 `$protectStage = $true`，失败消息中给出三个绝对路径与各自状态（正式目录：不存在 / 存在但未覆盖；备份：是否存在；staging：保留），并说明两个失败原因。
   - 只有成功路径才执行原有的「只保留最近一份 `.bak-*`」清理，失败路径不删备份。

## 4. 替换/恢复状态机

| 场景 | 正式目录 | 备份 | staging | 退出码 | 报告 |
| --- | --- | --- | --- | --- | --- |
| 正常 | 新产物 | `.bak-*`（保留 1 份） | 已删 | 0 | 成功路径既有输出 |
| 构建阶段失败（`-NoPublish`） | 原位不动（未被移动） | 不产生 | 已删 | 1 | 失败原因 |
| staging 移入失败，恢复成功 | 备份移回，指纹与替换前一致 | 已移回（无残留） | 已删 | 1 | 「替换失败，已恢复原正式目录（文件数与安装器大小校验一致）」+ 原因 |
| staging 移入失败，恢复也失败 | 不存在（或未覆盖） | 保留，指纹完整 | 保留 | 1 | 「自动恢复失败，需人工处理（未删除任何内容）」+ 三处路径与状态 + 两个原因 |

## 5. 测试脚本与证据

### 5.1 脚本

新增 `tools/package-swap-rollback-test.ps1`（165 行，BOM，0 语法错误）。全部输出写入 `-Work` 指定目录，不触碰仓库、`bin\`、正式发布目录。

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package-swap-rollback-test.ps1 [-Base <已有 Neutraled-1.2.1 目录>] [-Work <工作根>]
```

若不传 `-Base`，先在工作根内正常打包一次作为基线。

### 5.2 四个用例

- **A 正常打包**：退出码 0；旧产物转备份；新产物就位；无 staging 残留。
- **B 构建阶段失败（`-NoPublish`）**：退出码 1；正式目录文件数、总字节、安装器 SHA-256、目录 mtime 全不变；不产生备份；无 staging 残留。
- **C 模拟 staging 移入失败（`-FailAt swap`）**：退出码 1；消息声明已恢复；正式目录存在且文件数/总字节/SHA-256/mtime 与替换前一致；备份已移回（无 `.bak-*` 残留）；staging 已清理。
- **D 模拟恢复也失败（`-FailAt restore`）**：退出码 1；消息声明自动恢复失败并含三处路径；正式目录不存在；`.bak-*` 保留 1 个且内容指纹 = 替换前；`.staging-*` 保留 1 个。

### 5.3 实跑记录（三次，均为真实执行）

| 轮次 | 工作根 | 退出码 | 断言 | 耗时 | 说明 |
| --- | --- | --- | --- | --- | --- |
| 1 | `Desktop\aiwork\out\Neutraled2\rollback-03` | 1 | 中途脚本自中断 | 321.2 s | 测试脚本自身缺陷：`$ErrorActionPreference='Stop'` 下子进程 exit 1 的 stderr 变成 `NativeCommandError` 终止断言流程 → 在 `Pkg` 内局部改为 `Continue` |
| 2 | `…\rollback-03b` | 1 | 23/28 PASS，5 FAIL | 55.4 s | `-FailAt restore` 单独使用不会先触发替换失败，D 用例实际走成正常打包 ⇒ 注入条件改为 `swap` 与 `restore` 都先制造替换失败 |
| 3 | `…\rollback-03c` | **0** | **28/28 PASS，0 FAIL** | **54.2 s** | 通过 |

第 3 轮命令与原样数值：

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\package-swap-rollback-test.ps1 ^
  -Base C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\candidate-02\release\Neutraled-1.2.1 ^
  -Work C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\rollback-03c
```

- 基线：`files=1025 bytes=92,306,778 exe=64,185,262 sha=FD3F08DF6E554895…`
- A：exit 0，`files=1027`，`bak=1`，`staging=0`
- B：exit 1，`1025 -> 1025`、`92,306,778 -> 92,306,778`、SHA 不变、mtime 不变（23:09:00）、`bak=0`、`staging=0`
- C：exit 1，消息 `[package] 替换失败，已恢复原正式目录（文件数与安装器大小校验一致）: …\rollback-03c\C\r…`；文件数/总字节/SHA/mtime（23:09:02）全一致；`bak=0`、`staging=0`
- D：exit 1，正式目录不存在，`bak=1`（指纹 = 替换前），`staging=1`，消息含三处路径

## 6. 未触碰的证据

| 对象 | 状态 |
| --- | --- |
| `bin\ntl-gui.exe` | 64,185,267 B / 2026-11-19 22:05:20 / SHA-256 `2CFC206B17B7786D…`（时间戳早于本任务，未改动） |
| 正式发布目录 `…\Neutraled2\release\Neutraled-1.2.1` | 1021 files / 92,629,435 B / exe 64,123,791 B / SHA-256 `A6C94F73A20D765C…` / mtime 2026-11-18 17:50:34（与任务 02 报告一致） |
| `mods/`、`mods.off/`、存档、`index/` | 未改动 |
| tag / 远端 | 未创建、未推送 |

## 7. 已知限制

1. `-FailAt` 是**故障注入开关**，只为验证回滚路径存在；正式发布请保持默认 `none`。
2. 恢复成功的一致性校验是「递归文件数 + 安装器字节数」，不是逐文件 SHA-256 全量比对（全量比对 1025 个文件在测试中会显著拖长时长，且目录是整体 rename 移回，内容不会变）。
3. 时间戳校验依赖「目录被整体 rename 移回」这一事实；若将来改为复制式恢复，需要同步调整断言。
4. publish 冷启动较慢（第 1 轮 A 阶段约 5 分钟，热身后 8.3 s），测试总时长取决于编译缓存状态。
5. 测试只在单个 `-Work` 目录内进行，不验证真实发布目录上的回滚（按任务要求未替换正式目录）。

## 8. 待批下一步（不擅自执行）

1. 覆盖 `bin\ntl-gui.exe`（最小、可回滚）。
2. 用候选包替换正式发布目录 `release\Neutraled-1.2.1`（替换前先处理示例 mod 差异）。
3. 打 tag / 推送远端。
