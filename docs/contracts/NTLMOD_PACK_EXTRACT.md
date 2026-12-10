# NTLMOD 确定性打包与隔离解包契约（实验性原型）

> 状态：Proposed — Not Approved — Not Frozen
> 契约版本：ntlmod-pack-extract/0.2.1-proposed
> 基线：P3-R3 `4b023d8`（Task136/139/141 交付）；P3-R4 新增 Task142 原型；P3-R5 修订 staging 所有权与失败清理（A1/A2/A3）

## 1. 范围与非目标

### 1.1 本契约定义什么

- Task142 的**确定性打包**规则：输入/输出显式、清单前置校验、资源集合复检、确定性字节、临时文件 + 非覆盖发布。
- Task142 的**隔离解包**规则：reader 全量预检闸门、同卷唯一 staging、逐 entry 受限读取、staging 重扫、目标原子发布与失败清理。
- 打包/解包两侧的稳定诊断码（`PACK-*`/`EXT-*`）与测试边界。

### 1.2 非目标

- 不接入生产 CLI/GUI/安装链；不改 `Mods.cs`/`ModInstall.cs`/`ModdingImport.cs`。
- 不重新打包既有 `.ntlmod`，不替换任何已存在的目标目录（原型只发布到**不存在**的目标）。
- 不定义签名/发布者认证（Task140 信任层级 L3/L4 仍未实现，见 `NTLMOD_INTEGRITY.md`）。
- 不改变 `NTLMOD_CONTAINER.md`/`NTLMOD_READER.md`/`NTLMOD_MANIFEST.md` 已定义的读取语义。

## 2. 类型落点

| 文件 | 类型 | 作用 |
|---|---|---|
| `builder/NtlmodArchiveIo.cs` | `NtlmodArchiveCodes`、可替换文件操作委托 | 诊断码常量与故障注入入口 |
| `builder/NtlmodPack.cs` | `NtlmodPackRules`、`NtlmodPack`、`NtlmodPackResult` | 打包 |
| `builder/NtlmodExtract.cs` | `NtlmodExtractOptions`、`NtlmodExtractFile`、`NtlmodExtractResult`、`NtlmodExtractBaseline`、`NtlmodExtract` | 解包 |
| `builder/NtlmodIntegrity.cs` | `NtlmodIntegrity` | 可选 baseline 快照（Task140） |

两个原型都只依赖 builder 内既有 reader/manifest 组件，不新增第三方依赖，不联网。

## 3. 打包规则（D1）

### 3.1 输入与输出必须显式

- `NtlmodPack.Run(inputRoot, manifestPath, outputPath)`：三者均为显式绝对或可解析路径；不提供默认值、不从当前目录推断。
- `inputRoot` 必须是存在的目录、本身不是 reparse point。
- `manifestPath` 必须是 `inputRoot` 之下的**文件**，且在构建后复核仍在 `inputRoot` 内（`PACK-MANIFEST-OUTSIDE`）；文件名必须是 `ntlmod.json`（`PACK-MANIFEST-NAME`），不是 reparse point。
- `outputPath` 必须命名一个文件、不得位于 `inputRoot` 内（`PACK-OUTPUT-INSIDE`）、不得已存在（`PACK-OUTPUT-EXISTS`）；打包器**从不覆盖**。

### 3.2 清单前置校验

打包前用真实的 `NtlmodManifestReader` 执行五层校验（文本/字节/Schema/语义/版本），**不信任**调用方传入的对象或缓存结果。失败按 `PACK-MANIFEST-READ`/`-INVALID`/`-VERSION`/`-LIMIT` 拒绝，不产生输出。

### 3.3 资源集合

- 以清单 `resources[].path` 为**唯一**资源集合来源；不从目录树推断、不新增未声明文件。
- 每个路径逐项复检：相对、无 `..` 穿越、非绝对、非 UNC/盘符、无非法字符/设备名/尾随点或空格、无大小写冲突、无重复（`PACK-RESOURCE-PATH`/`-DUPLICATE`）。
- 每个路径逐段检查 reparse point（`PACK-RESOURCE-REPARSE`）；必须是普通文件（`PACK-RESOURCE-NOT-FILE`）；缺失报 `PACK-RESOURCE-MISSING`；读取失败报 `PACK-RESOURCE-READ`。
- 显式排除 `.ntl/`、`reports/`、`*.tmp`：命中即报 `PACK-RESOURCE-EXCLUDED`，**不静默跳过**（避免“以为打包了、实际没有”）。
- 限额沿用容器契约 §7.2（entry 数、单文件、总量）；超限报 `PACK-LIMIT-ENTRIES`/`PACK-LIMIT-TOTAL`。

### 3.4 确定性字节

- 条目按最终路径 `Ordinal` 排序，与文件系统枚举顺序无关。
- 时间戳固定为 `1980-01-01 00:00:00`（DOS epoch）；不写当前时间。
- 压缩方式固定 Deflate；不生成目录 entry、不生成 data descriptor（bit 3）、不写 ZIP 注释、不生成 ZIP64。
- 根清单 entry 名固定 `ntlmod.json`；路径分隔符统一 `/`。
- 相同输入在同一实现版本下必须产生逐字节相同输出；测试以两次打包的 SHA-256 相等断言。

### 3.5 写入与发布

- 输出先写入**同目录**唯一临时文件（`FileMode.CreateNew`），完整写入并 `Flush(flushToDisk:true)`。
- 落盘前用 `NtlmodContainerReader` 重开验证：`Ok=true`、`ExitCode=0`、无目录 entry、条目路径集合与清单一致、清单可读取（`PACK-VERIFY`）。
- 验证通过后用 `File.Move`（不覆盖语义）发布到 `outputPath`；发布中目标被并发创建 → `PACK-OUTPUT-EXISTS`，不覆盖。
- 任何失败路径都清理本次临时文件；不删除、不覆盖既有目标。

### 3.6 诊断码（稳定前缀）

`PACK-ARGUMENT`、`PACK-INPUT-ROOT-MISSING`、`PACK-INPUT-ROOT-REPARSE`、`PACK-MANIFEST-MISSING`、`PACK-MANIFEST-OUTSIDE`、`PACK-MANIFEST-NAME`、`PACK-MANIFEST-REPARSE`、`PACK-MANIFEST-READ`、`PACK-MANIFEST-INVALID`、`PACK-MANIFEST-VERSION`、`PACK-MANIFEST-LIMIT`、`PACK-OUTPUT-INSIDE`、`PACK-OUTPUT-EXISTS`、`PACK-OUTPUT-DIRECTORY`、`PACK-RESOURCE-PATH`、`PACK-RESOURCE-EXCLUDED`、`PACK-RESOURCE-DUPLICATE`、`PACK-RESOURCE-MISSING`、`PACK-RESOURCE-NOT-FILE`、`PACK-RESOURCE-REPARSE`、`PACK-RESOURCE-LIMIT`、`PACK-RESOURCE-READ`、`PACK-LIMIT-ENTRIES`、`PACK-LIMIT-TOTAL`、`PACK-VERIFY`、`PACK-IO`、`PACK-INTERNAL`。

`Ok` 当且仅当 `ExitCode==0`；诊断对象复用 `NtlmodArchiveDiagnostic`（Code/Severity/Entry/Message）。

## 4. 解包规则（D2/D3/D4）

### 4.1 预检闸门

以下全部通过前**不创建** staging 目录、不写任何文件：

1. `NtlmodContainerReader.Open` 成功（`Opened=true`、`ExitCode=0`、无 fatal）；
2. 容器有有效 v2 清单（`Manifest != null` 且清单层通过）；
3. 全部 entry 通过读取器校验（路径、标志位、方法、限额、重复/大小写、范围/重叠）；
4. 所有要解出的 entry 都能在预算内读取（后续逐条 `ReadEntryData` 仍会复核）。

失败 → `EXT-CONTAINER-NOT-OPENED`/`EXT-CONTAINER-REJECTED`/`EXT-MANIFEST-REJECTED`，staging 不存在。

### 4.2 staging 目录（A1：独占所有权）

- `stagingParent` 必须存在、是目录、本身不是 reparse point（`EXT-STAGE-PARENT`）。
- `stagingParent` 与 `targetDirectory` 必须同卷（`EXT-PUBLISH-CROSS-VOLUME`），否则目录移动不是原子操作，直接拒绝。
- 默认名 `stagingParent/.ntl-extract-<32 hex guid>`。测试可注入名字工厂（`NtlmodExtractOptions.StagingNameFactory`）；名字必须非空、≤128 字符、不是 `.` 或 `..`、不含目录分隔符与 `Path.GetInvalidFileNameChars()`、不以空格或点结尾，否则报 `EXT-ARGUMENT` 且**不创建任何目录**。
- **独占创建（仅 Windows）**：用 `CreateDirectoryW` 一次创建，`ERROR_ALREADY_EXISTS` 视为候选名已被占用；BCL `Directory.CreateDirectory` 的“目录已存在即成功”**不得**作为所有权证据。**非 Windows 显式拒绝**：`Directory.CreateDirectory` 对已存在空目录同样成功，所有权标记文件（`FileMode.CreateNew`）也无法区分“已存在空目录”与“本次创建”，因此该回退不能证明独占——平台不支持时报 `EXT-STAGE-PLATFORM-UNSUPPORTED` 并失败，绝不降级为无保证的创建（P3-R6 A2）。
- **已有目录绝不收养、复用或删除**：创建前先探测候选名，已存在（或创建返回已存在）即换下一候选名，最多 8 次；全部冲突报 `EXT-STAGE-CREATE`，并保留既有目录原样（消息明确“an existing directory is never reused or deleted”）。
- 创建成功后立即复查属性：目录缺失、不是目录或是 reparse point → `EXT-STAGE-REPARSE`，不写任何 payload。该复查在故障注入钩子 `OnStagingDirectoryCreated` **之后**执行，因此钩子把新目录替换为 junction 时会被拒绝。

### 4.3 逐 entry 写入

- 每个文件 entry 经 `ReadEntryData(maxBytes)` 有界读取；实际长度必须等于声明未压缩长度（`EXT-ENTRY-SIZE`），CRC-32 必须通过（`EXT-ENTRY-CRC`）。
- 目录 entry 不写数据；符号链接 entry 拒绝（`EXT-ENTRY-SYMLINK`）；加密/掩码/未知标志/非 0-8 方法拒绝（`EXT-ENTRY-FLAGS`/`-METHOD`）。
- 相对路径必须停留在 staging 内（`EXT-PATH-ESCAPE`）；父链逐段拒绝 reparse point（`EXT-PATH-REPARSE`）；文件/目录同名冲突拒绝（`EXT-PATH-CONFLICT`）。
- 每个文件用 `FileMode.CreateNew`（`EXT-PATH-CREATE`），永不覆盖 staging 内既有文件。

### 4.4 staging 重扫

全部 entry 写完后重扫 staging：

- 文件集合与容器文件 entry 集合必须一一对应，无多余文件（`EXT-STAGE-SCAN`/`EXT-STAGE-CONTENT`）；
- 任何 reparse point（含悬空 junction）→ `EXT-STAGE-REPARSE-FOUND`；
- 每个文件的实际长度等于声明值。

### 4.5 可选 baseline（Task140 集成）

- 仅当显式传入 baseline 时比较：缺失（`EXT-BASELINE-MISSING`）、摘要不符（`EXT-BASELINE-MISMATCH`）、baseline 有而 staging 无（`EXT-BASELINE-EXTRA`）。
- 不默认启用、不把 baseline 写入 staging、不把“未提供 baseline”当成已验证。

### 4.6 发布与失败清理（A3：默认清理、失败必报）

- 目标必须**不存在**（`EXT-PUBLISH-TARGET-EXISTS`）、父目录必须存在（`EXT-PUBLISH-PARENT`）、同卷（见 4.2）；原型不提供覆盖或替换模式。
- 发布 = `Directory.Move(staging, target)`；失败报 `EXT-PUBLISH-MOVE`。发布成功后不得再删除或改动目标。
- **默认清理**：除“已发布成功”外，所有路径（逐 entry 失败、重扫失败、baseline 失败、发布前复查失败、发布失败、内部异常）都必须删除本次创建的 staging 目录；目标目录保持完全不存在。
- 唯一例外是调用方显式设置 `KeepStagingOnFailure=true`：保留本次 staging 并追加 info `EXT-STAGING-RETAINED`，退出码保持原失败码不变；成功路径**不**保留 staging。
- **清理失败不得吞掉**：删除失败、清理前钩子失败、或删除后复查仍存在 → 追加 error `EXT-CLEANUP-FAILED`，结果 `StagingCleanupFailed=true`、`ExitCode=1`，并保留可诊断的 `StagingPath`。
- 清理不得跟随 junction/symlink：只删除 reparse point 本身，link 指向的外部目录与文件保持不变。
- `NtlmodArchivePaths.TryDeleteTree(path, out error)` 语义：路径**不存在** → 成功（`error=null`）；路径**无法检查**（权限/IO 等探测错误）→ 失败且 `error` 非空；绝不把“无法检查”当成“不存在”。清理后仍能观察到 staging 路径 → 视为清理失败。

### 4.7 诊断码（稳定前缀）

`EXT-ARGUMENT`、`EXT-CONTAINER-MISSING`、`EXT-CONTAINER-NOT-OPENED`、`EXT-CONTAINER-REJECTED`、`EXT-MANIFEST-REJECTED`、`EXT-ENTRY-DIRECTORY`、`EXT-ENTRY-SYMLINK`、`EXT-ENTRY-FLAGS`、`EXT-ENTRY-METHOD`、`EXT-ENTRY-PATH`、`EXT-ENTRY-DUPLICATE`、`EXT-ENTRY-LIMIT`、`EXT-ENTRY-READ`、`EXT-ENTRY-CRC`、`EXT-ENTRY-SIZE`、`EXT-STAGE-PARENT`、`EXT-STAGE-REPARSE`、`EXT-STAGE-CREATE`、`EXT-STAGE-PLATFORM-UNSUPPORTED`、`EXT-STAGE-SCAN`、`EXT-STAGE-CONTENT`、`EXT-STAGE-REPARSE-FOUND`、`EXT-STAGING-RETAINED`、`EXT-CLEANUP-FAILED`、`EXT-PATH-ESCAPE`、`EXT-PATH-REPARSE`、`EXT-PATH-CONFLICT`、`EXT-PATH-CREATE`、`EXT-BASELINE-MISSING`、`EXT-BASELINE-MISMATCH`、`EXT-BASELINE-EXTRA`、`EXT-PUBLISH-CROSS-VOLUME`、`EXT-PUBLISH-TARGET-EXISTS`、`EXT-PUBLISH-PARENT`、`EXT-PUBLISH-MOVE`、`EXT-HOOK`、`EXT-IO`、`EXT-INTERNAL`。

`EXT-HOOK` 仅由故障注入钩子产生，正常路径不出现；`EXT-STAGING-RETAINED` 是 info，仅在显式 `KeepStagingOnFailure=true` 时出现；`EXT-CLEANUP-FAILED` 是 error，同时置 `StagingCleanupFailed=true`。

## 5. 故障注入与测试证据

| 脚本 | 覆盖 | 结果 |
|---|---|---|
| `tools/ntlmod-pack-test.ps1` | 138 项：忽略调用方模型、真实清单校验、路径复检与排除、大小写冲突、限额、确定性字节（两次 SHA-256 相等）、临时文件与发布、并发目标、reparse 输入、失败清理；2 SKIP 为普通账户无法创建文件符号链接（已记录真实异常，junction 用例真实执行） | `RESULT: OK checks=138 failures=0`，exit 0 |
| `tools/ntlmod-extract-test.ps1` | 221 项：预检闸门、staging 唯一与同卷、逐 entry CRC/长度、路径逃逸/reparse/冲突、staging 重扫、baseline 三态、发布目标已存在/父缺失/跨卷、失败清理不跟随 junction、悬空 junction；P3-R5 新增 A1/A2/A3：既有同名目录不收养不删除、名字耗尽 `EXT-STAGE-CREATE`、非法/抛异常名字工厂 `EXT-ARGUMENT`、创建后被替换为 junction 拒绝且外部零写入、默认清理成功、锁住 staging 使清理失败（`EXT-CLEANUP-FAILED`/`StagingCleanupFailed`/exit 1/目录保留）、清理钩子异常、`KeepStagingOnFailure` 保留（`EXT-STAGING-RETAINED`）、成功路径不保留、`TryDeleteTree` 不存在 vs 无法检查、清理不跟随 reparse；P3-R6 A2 新增 `EXT-STAGE-PLATFORM-UNSUPPORTED` 稳定码断言（非 Windows 拒绝分支在 Windows 宿主不可执行，输出 OBSERVE 记录，未冒充已执行）；1 SKIP 为目录符号链接权限不足（junction 与悬空 junction 真实执行） | `RESULT: OK checks=221 failures=0`，exit 0 |

均为合成 fixture 与临时目录，**不是**真实 Steam/游戏环境或真实 Mod 包测试。

## 6. 安全边界与已知限制

1. **不是安装器**：原型只发布到不存在的目标目录，不提供覆盖/升级/回滚语义；生产安装需要单独的发布事务设计（未决 E-02）。
2. **TOCTOU**：预检与逐 entry 读取之间仍存在本地攻击者替换 staging 父目录/文件的窗口；本轮用逐段 reparse 检查与 `CreateNew` 缩小窗口，但不声称消除。
3. **无签名**：打包不签名，解包不验证发布者；完整性只有 CRC-32 与可选 SHA-256 baseline（L1/L2 信任层级）。
4. **不防资源耗尽**：依赖容器契约限额；原型不设额外磁盘配额。
5. **路径**：只处理 Windows 本机 NTFS；跨卷发布直接拒绝，不做回退复制。
6. **staging 所有权与清理**：A1 只保证本次创建的是“新目录且未被复用”，不消除 ETW/文件系统审计之外的外部进程在创建后立即替换目录的窗口（复查只缩小窗口）；A2/A3 保证清理失败不被吞掉，但清理失败时残留目录需要调用方/运维清理，契约不自动扩大删除范围。

## 7. 未决决策

| ID | 问题 | 推荐 | 替代 | 阻塞 |
|---|---|---|---|---|
| E-01 | 打包/解包是否接入 CLI（如 `ntl pack`/`ntl extract`） | Task142 稳定后接入，先只读 `--inspect` | 立即接入 | 生产接入 |
| E-02 | 目标已存在时的升级/替换语义 | 不覆盖；升级用版本目录 + 指针切换 | 原子替换 | Task142 生产化 |
| E-03 | baseline 是否默认生成/校验 | 打包默认生成 sidecar，解包默认校验需显式开关 | 默认关闭 | Task140 集成 |
| E-04 | staging 位置是否强制同卷 | 强制同卷；跨卷直接拒绝 | 跨卷复制到临时文件再发布 | 部署布局 |
| E-05 | 与 Task140 快照的绑定方式 | sidecar detached + 容器 SHA-256 绑定 | 容器内 entry | Task140 |
| E-06 | 清理失败（`EXT-CLEANUP-FAILED`）后的运维策略 | 保留 `StagingPath` 供诊断并报 error；由调用方决定重试/人工清理 | 自动扩大删除范围/强制重试 | Task142 生产化 |

全部为 Proposed，未获 Owner 批准；不得据本契约宣称 Task142 完成或格式冻结。

## 8. 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| 0.1.0-proposed | 2026-12-10 | P3-R4 初稿：打包（D1）与隔离解包（D2/D3/D4）原型规则、诊断码、测试证据与未决 E-01..E-05 |
| 0.2.0-proposed | 2026-12-10 | P3-R5：A1 staging 独占创建（CreateDirectoryW/所有权标记、不收养不删除、名字校验与重试）、A2 `TryDeleteTree` 区分不存在与无法检查、A3 默认清理/失败必报/`KeepStagingOnFailure`；新增 `EXT-STAGING-RETAINED`、`EXT-CLEANUP-FAILED`，测试 149→220，未决 E-06 |
| 0.2.1-proposed | 2026-12-11 | P3-R6 A2：删除非 Windows 的“Directory.CreateDirectory + 所有权标记”回退（不能证明独占），改为显式拒绝 `EXT-STAGE-PLATFORM-UNSUPPORTED`；新增稳定码断言，测试 220→221 |
