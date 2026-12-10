# NTLMOD Workspace、Resource Index 与 Dependency Resolver 契约（草案）

> 状态：**Proposed — Not Approved — Not Frozen**
> 契约版本：`ntlmod-workspace/0.1.0-proposed`
> 基线：P3-R4 `b917311`（Task142 打包/解包原型）；本轮 P3-R5 新增 Task143/144/145 原型实现
> 适用范围：`builder/NtlmodWorkspaceModel.cs`（共享模型）、`builder/NtlmodWorkspace.cs`（Task143）、`builder/NtlmodResourceManager.cs`（Task144）、`builder/NtlmodDependencyResolver.cs`（Task145）
> 本文档与实现同轮产出，未经 Owner 裁定。任何“必须/禁止”在此仅为 Proposed 规则；G0 决策登记与 Owner 批准流程不受本文档影响。

---

## 1. 范围与非目标

### 1.1 范围

- **Task143 Mod Workspace**：工作区创建、打开、验证、关闭与元数据版本迁移入口；`mods/` 扫描与 `ntlmod.json` 解析；结构是否可用判定。
- **Task144 资源管理**：工作区资源索引的构建、缓存加载/重建、查询、元数据、以及 Add/Replace/Delete/Move 四类有界变更。
- **Task145 依赖**：以已安装 mod 的 manifest 为输入，做存在性、版本、重复、自依赖、循环、多层依赖解析，并提供图查询与确定性拓扑序。

### 1.2 非目标（本轮明确不做）

- 不接入生产安装链：`Mods.cs`、`ModInstall.cs`、`ModdingImport.cs` 等既有部署/安装代码未改动，本轮仅提供可独立测试的原型服务。
- 不探测、创建、修改或校验真实游戏目录与 `data.win`；游戏引用只按字面量存储与词法检查。
- 不实现 Task146–150（Mod 工作区 UI、项目/资源图集成、NLS 侧联动等）。
- 不做跨卷、网络共享或非 NTFS 文件系统的承诺；不解决符号链接（symlink）在无权限环境下的全部路径。
- 不冻结任何 JSON 格式为官方稳定格式；索引与工作区元数据均可在后续轮次修订。

### 1.3 单一模型原则

所有工作区/资源/依赖视图只允许来自 `NtlmodWorkspaceModel.cs`；三个服务不得各自复制 mod 模型或重新定义路径规范化。新增字段必须扩展共享模型，禁止在服务文件中另建同名记录类型（Task144 的 `NtlmodWorkspaceResourceIndex`、`NtlmodResourceMetadata`、`NtlmodResourceOperationResult` 属于服务结果类型，不是 mod/resource 视图模型的替代）。

## 2. 共享模型

### 2.1 布局常量（`NtlmodWorkspaceLayout`）

| 常量 | 值 | 说明 |
|---|---|---|
| `MetadataFileName` | `workspace.json` | 工作区元数据文件名 |
| `ModsDirectoryName` | `mods` | mod 根目录名 |
| `ModManifestFileName` | `ntlmod.json` | 每个 mod 目录内的清单名 |
| `CacheDirectoryName` | `.ntl` | 工作区私有状态目录根 |
| `CacheSubdirectoryName` | `cache` | 索引缓存目录 |
| `TempSubdirectoryName` | `tmp` | 临时目录（本轮未使用） |
| `DiagnosticsSubdirectoryName` | `diagnostics` | 诊断输出目录（本轮未使用） |
| `ReportsDirectoryName` | `reports` | 报告目录名（未知顶层条目，按 Info 处理） |
| `ResourceIndexFileName` | `resource-index.json` | 缓存索引文件名 |
| `TemporaryFilePrefix` | `.ntl-tmp-` | 原子写临时文件前缀 |
| `MetadataSchemaVersion` | `1` | `workspace.json` 的当前版本 |

### 2.2 诊断与严重度

`NtlmodWorkspaceDiagnostic{Code, Severity, Message, Path, ModId, Fatal}`；`NtlmodWorkspaceSeverity{Info, Warning, Error, Fatal}`。`Path` 一律为工作区相对路径（`/` 分隔），非路径诊断可为 null。码是稳定 ASCII 字符串，不本地化、不随消息变化。

### 2.3 码表（共享模型常量化，服务只引用）

**Task143（`WS-*`，32 个）**：`WS-ROOT-MISSING`、`WS-ROOT-NOT-DIRECTORY`、`WS-ROOT-REPARSE`、`WS-METADATA-MISSING`、`WS-METADATA-UNREADABLE`、`WS-METADATA-JSON`、`WS-METADATA-VERSION`、`WS-METADATA-INVALID`、`WS-MODS-DIRECTORY-MISSING`、`WS-MODS-DIRECTORY-REPARSE`、`WS-MOD-DIRECTORY-INVALID`、`WS-MOD-DIRECTORY-REPARSE`、`WS-MOD-MANIFEST-MISSING`、`WS-MOD-MANIFEST-INVALID`、`WS-MOD-ID-DUPLICATE`、`WS-MOD-ID-MISMATCH`、`WS-CASE-COLLISION`、`WS-INVALID-PATH`、`WS-PATH-ESCAPE`、`WS-REPARSE-POINT`、`WS-FILE-DIRECTORY-CONFLICT`、`WS-UNKNOWN-ENTRY`、`WS-CREATE-EXISTS`、`WS-CREATE-FAILED`、`WS-CREATE-LAYOUT-CONFLICT`、`WS-CREATE-ROLLBACK-FAILED`、`WS-WRITE-FAILED`、`WS-READ-FAILED`、`WS-CLEANUP-FAILED`、`WS-MIGRATION-UNAVAILABLE`、`WS-GAME-REFERENCE-UNVERIFIED`、`WS-INVALID-ARGUMENT`。

**Task144（`RES-*`，22 个）**：`RES-INDEX-REBUILT`、`RES-INDEX-STALE`、`RES-INDEX-CORRUPT`、`RES-INDEX-UNREADABLE`、`RES-INDEX-WRITE-FAILED`、`RES-DECLARED-MISSING`、`RES-DECLARED-DIRECTORY`、`RES-DECLARED-CASE`、`RES-UNDECLARED`、`RES-DUPLICATE-DECLARED`、`RES-CASE-COLLISION`、`RES-PATH-ESCAPE`、`RES-INVALID-PATH`、`RES-REPARSE-POINT`、`RES-FILE-DIRECTORY-CONFLICT`、`RES-READ-FAILED`、`RES-WRITE-FAILED`、`RES-TARGET-EXISTS`、`RES-TARGET-MISSING`、`RES-MANIFEST-UPDATE-REQUIRED`、`RES-CLEANUP-FAILED`、`RES-INVALID-ARGUMENT`。

**Task145（`DEP-*`，11 个）**：`DEP-RESOLVED`、`DEP-MISSING`、`DEP-VERSION-MISMATCH`、`DEP-INVALID-CONSTRAINT`、`DEP-DUPLICATE`、`DEP-SELF`、`DEP-CYCLE`、`DEP-OPTIONAL-MISSING`、`DEP-DUPLICATE-MOD-ID`、`DEP-INVALID-INPUT`、`DEP-NOT-INSTALLED`。

### 2.4 路径规范化

- 工作区根：`Path.GetFullPath` 后去掉尾部分隔符（根如 `C:\` 保留 3 字符）；输入为空或抛异常返回 null。
- 相对路径：`/` 分隔、拒绝绝对路径、盘符、UNC、`.`/`..` 段、空段与尾随分隔符；委托 `NtlmodArchivePaths.TryNormalizeEntryPath`，不另写一套规则。
- 包含检查：`NtlmodArchivePaths.IsWithinRoot`（大小写不敏感）。

## 3. Task143：Mod Workspace

### 3.1 `workspace.json`

顶层键（渲染顺序固定）：`schemaVersion`（整数，必须为 1）、`workspaceId`、`displayName`、`createdBy`（可选）、`game`（可选）。`game` 内为 `kind`（`"steam"` 或 `"custom"`）、`gameRoot`（可选）、`dataWin`（可选）。

- 读取使用 `JsonText.Read`（严格 JSON），重复键 → `WS-METADATA-JSON`；UTF-16/非法编码 → `WS-METADATA-UNREADABLE`。
- `schemaVersion` 缺失/非整数/不为 1 → `WS-METADATA-VERSION`（不可用，exit 3）；当前不迁移，只提供入口。
- **未知顶层字段原样保留**：以该字段的原始紧凑 JSON 文本存入 `Metadata.UnknownFields`，保存时按字典序写回，保证对象/数组/字符串往返不失真。
- `workspaceId` 非空、`displayName` 非空；`game.kind` 只接受两个枚举值；`gameRoot`/`dataWin` 只做词法检查（绝对路径、无 `..`、无控制字符、无尾随点/空格）与 reparse 检查；**不要求路径存在**，不存在仅 `WS-GAME-REFERENCE-UNVERIFIED`（Info/Warning），绝不创建或扫描。

### 3.2 创建 `Create(root, metadata)`（P3-R6 A1：创建顺序与失败回滚）

- 前置检查（磁盘零改动）：根已存在则必须是普通目录（`WS-ROOT-NOT-DIRECTORY`/`WS-ROOT-REPARSE`）；`workspace.json` 已存在 → `WS-CREATE-EXISTS`，不覆盖；元数据非法 → `WS-METADATA-INVALID`。
- 步骤 1：确保根存在。根缺失时逐级独占创建（Windows 用 `CreateDirectoryW` 单层结果区分「本次创建」与「已存在」，`ERROR_PATH_NOT_FOUND` 不可能出现，因为父链先行）；缺失的祖先逐级由本次调用创建并记录，**已存在的祖先不认领、不检查、不删除**。
- 步骤 2：依次独占创建固定布局 `mods/`、`.ntl/`、`.ntl/cache/`、`.ntl/cache/tmp/`、`.ntl/cache/diagnostics/`、`reports/`。已存在的条目必须仍是普通目录（reparse point 或文件 → `WS-CREATE-LAYOUT-CONFLICT`），且**不视为本次创建**。
- 步骤 3：在根被创建/布局目录创建之后各复查一次根（`WS-ROOT-MISSING`/`WS-ROOT-REPARSE`/`WS-ROOT-NOT-DIRECTORY`），缩小「根在操作期间被替换」的窗口。
- 步骤 4：原子发布 `workspace.json`（根内 `.ntl-tmp-<guid>`、`FileMode.CreateNew`、`FileShare.None`、`Flush(true)`、长度校验、`File.Move(overwrite:false)`）；临时文件任何情况下都尝试删除，删除失败报 `WS-CLEANUP-FAILED`。目标在发布瞬间已存在 → `WS-CREATE-EXISTS`，并发内容保留。
- 步骤 5：只读复检（等价 `Open`）；`Created=true` 时返回的 `Open` 即真实读取结果，不允许用内存模型宣称成功。
- 失败保证：任何失败（含注入的目录创建、发布、并发冲突）都回滚本次创建的全部目录，逆序执行，只删除「仍是普通目录且仍为空」的路径；预存在内容、被替换为文件/reparse 的路径、非空目录一律保留。
- 回滚本身失败 → 追加 `WS-CREATE-ROLLBACK-FAILED`（Error，fatal），消息含原始失败、最多 8 条回滚问题与残余路径，绝不掩盖原始失败。
- 剩余窗口（不消除）：目录创建与后续复查之间存在替换窗口，复查只缩小不关闭 TOCTOU；创建成功后调用方仍应自行验证。
- 成功返回 `NtlmodWorkspaceCreateResult{Open, Created=true, AlreadyExisted}`；`Created=true` 时 `Open.ExitCode=0`。

### 3.3 打开/验证/关闭

- `Open(root)` 与 `Validate(root)` 共用同一只读检查路径；`Load(root)` 返回实例（`IsOpen` 表示结果结构可用）。**任何入口都不创建 `.ntl/`、不写索引、不改 mods/**。
- 根检查：缺失 → `WS-ROOT-MISSING`；非目录 → `WS-ROOT-NOT-DIRECTORY`；reparse point → `WS-ROOT-REPARSE`（一律 exit 3，不跟随）。
- `mods/`：缺失 → `WS-MODS-DIRECTORY-MISSING`（warning，`StructureValid=false` 但元数据可用时仍可 exit 2）；为文件或 reparse → `WS-MODS-DIRECTORY-REPARSE`/`WS-MOD-DIRECTORY-INVALID`。
- 每个 mod 目录：reparse point 不跟随（`WS-MOD-DIRECTORY-REPARSE`）；缺 `ntlmod.json` → `WS-MOD-MANIFEST-MISSING`；JSON/版本/Schema/语义错误 → `WS-MOD-MANIFEST-INVALID`（映射清单读取器的诊断）。
- 重复 `Id`：两处都置 `Ok=false` 并报 `WS-MOD-ID-DUPLICATE`（依赖解析会因此歧义，不能只废后出现者）。
- 仅大小写不同的 mod 目录 → `WS-CASE-COLLISION`（大小写不敏感卷上不可能共存，测试用 `fsutil file setCaseSensitiveInfo` 构造）。
- 未知顶层文件/目录 → `WS-UNKNOWN-ENTRY`（Info，可枚举、排序稳定、不读写内容）；`reports/` 与 `.ntl/` 不列为未知。
- `StructureValid = 元数据可用 && mods 目录可用`；单个 mod 错误不改 `StructureValid`，但 Error/Fatal 使 exit=3。
- `Close()` 只清空内存状态并返回是否确实关闭，不触碰磁盘。`TryMigrateMetadata(fromVersion)`：`1 → 1` 为 no-op；其它值 → `WS-MIGRATION-UNAVAILABLE`（exit 3），**不写盘**。

### 3.4 退出码

| 退出码 | 含义 |
|---|---|
| 0 | 结构可用且无诊断 |
| 2 | 可用但有 Info/Warning |
| 3 | 不可用（任一 Error/Fatal，或根/元数据不可用） |

## 4. Task144：资源管理与索引

### 4.1 索引模型

索引 JSON（确定性渲染：固定键序、两空格缩进、LF、无 BOM、记录按 `Path` Ordinal 排序、文件末尾带换行）：

```json
{
  "schemaVersion": 1,
  "root": "<工作区根的绝对路径>",
  "cacheStale": false,
  "staleCount": 0,
  "records": [
    {"path": "mods/a/assets/x.png", "kind": "file", "length": 123, "lastWriteUtcTicks": 0, "declared": true, "caseOnlyMatch": false, "cacheStale": false, "sha256": "<64 hex>"}
  ],
  "diagnostics": [
    {"code": "RES-UNDECLARED", "severity": "info", "path": "...", "modId": null, "message": "...", "fatal": false}
  ]
}
```

- `kind` 取值：`file`、`directory`、`missing`、`reparse-point`、`conflict`。
- `lastWriteUtcTicks` 仅在 `to` 缓存渲染时使用（内部旁挂字典），不是共享模型字段。
- `sha256` 惰性计算并缓存于内存；未读取前为 null，不声称已校验。

### 4.2 严格解析与缓存语义

- 读取用 `JsonText.Read`；BOM（`U+FEFF`）、重复键、非法 UTF-8、缺 `schemaVersion`/`root`/`records` → **视为损坏**（`RES-INDEX-CORRUPT`，Error）并重建。
- `schemaVersion` 不符或 `root` 标记不匹配 → `RES-INDEX-REBUILT`（Info），重建。
- `records` 内容与磁盘真值不一致 → `RES-INDEX-STALE`（Warning），受影响记录 `CacheStale=true`；`LoadOrRebuild` **每次都先扫盘作为真值**再比对，不把缓存当权威。
- IO 类失败（被锁、不可读）→ `RES-INDEX-UNREADABLE`（Warning），不删除原文件。
- 写缓存用原子写（同目录 `.ntl-tmp-*`、`CreateNew`、`WriteThrough`、`Flush(true)`、长度校验、`File.Move(overwrite:true)`）；失败 → `RES-INDEX-WRITE-FAILED`。
- 写盘只写“新鲜”结果（诊断进内存列表），因此磁盘文本恒等于 `BuildIndex().ToJson()`；同一工作区两次构建字节相同（已断言）。

### 4.3 声明匹配（manifest.resources）

| 情形 | 诊断 | 记录 |
|---|---|---|
| manifest 声明文件，容器存在同名文件 | 无（`DeclaredByManifest=true`） | File |
| 声明文件但只有同名目录 | `RES-DECLARED-DIRECTORY`（不得降级为大小写问题） | Directory，不生成文件记录 |
| 声明路径仅大小写与磁盘不同 | `RES-DECLARED-CASE` | 命中记录 `CaseOnlyMatch=true` |
| 声明路径不存在 | `RES-DECLARED-MISSING` | `Missing` 记录（`Exists=false`） |
| 同一 manifest 重复声明 | `RES-DUPLICATE-DECLARED`（另带 `WS-MOD-MANIFEST-INVALID`） | 每处一条 |
| 磁盘有、manifest 未声明 | `RES-UNDECLARED`（Info） | File |
| 跨 mod 同路径 | 每 mod 一条 `DUPLICATE` | 均保留 |
| 跨 mod 仅大小写不同 | `RES-CASE-COLLISION` | 均保留 |

三类诊断不得互相替代：缺文件、仅大小写、声明为目录必须分别可区分。

### 4.4 有界变更（Add/Replace/Delete/Move）

- 输入路径先归一（反斜杠→斜杠）并拒绝根、`..`、盘符、UNC、绝对路径与空段（`RES-INVALID-PATH`/`RES-PATH-ESCAPE`）。
- 目标父链逐段、目标自身与 `MoveFile` 源均拒绝 reparse point（`RES-REPARSE-POINT`）；文件/目录同名冲突 → `RES-FILE-DIRECTORY-CONFLICT`。目标是文件级链接时 `ReplaceFile`/`DeleteFile` 一律拒绝，绝不透过链接写或删。
- `AddFile`：目标已存在 → `RES-TARGET-EXISTS`（不覆盖）；`ReplaceFile`：目标不存在 → `RES-TARGET-MISSING`。
- `DeleteFile`：只删文件，不删目录；`MoveFile`：源存在、目标不存在、不跨 mod。
- 写盘一律“同目录临时文件 + 发布”：Add/Move `File.Move(overwrite:false)`、Replace `File.Move(overwrite:true)`；失败清理临时产物，清理失败 → `RES-CLEANUP-FAILED`（不吞）。
- **覆盖语义**：`ReplaceFile` 是显式覆盖——同卷 `Move(overwrite:true)` 原子替换，会覆盖发布瞬间出现的并发写入，**不提供 CAS**；`AddFile`/`MoveFile` 用 `overwrite:false`，目标在发布瞬间出现 → `RES-TARGET-EXISTS` 且并发内容保留。
- **失败不改目标**：发布前的任何失败（写临时文件、`Flush(true)`、长度校验、注入钩子异常）只影响临时文件；被锁/权限失败 → `RES-WRITE-FAILED`，目标字节不变。
- **无多文件事务**：一次变更只发布一个文件，索引只是内存快照/可重建缓存，不参与发布的原子性（见 §8 第 5 条）。
- **故障注入**：`internal static Action<string>? OnBeforePublish` / `OnBeforeCleanup` 仅同程序集可见，生产恒为 `null`，供测试在发布/清理窗口注入并发与 I/O 失败（不构成对外 API）。
- 成功后只对受影响 mod 做增量刷新（`RefreshMod`），不写缓存、不改 manifest；需要 manifest 同步时返回 `RES-MANIFEST-UPDATE-REQUIRED`（调用方决定）。
- 操作结果 `NtlmodResourceOperationResult{Ok, Path, SourcePath, Length, Sha256, Diagnostics, HasError}`；资源层不定义进程退出码，由调用方按 `Diagnostics` 严重度决定。

### 4.5 可用性

`NtlmodResourceManager.IsUsable` 以根探测为准（根缺失/非目录/reparse → 不可用）；索引诊断不使管理器不可用，但 `HasError` 可为 true。

## 5. Task145：依赖解析

### 5.1 输入与可用集合

- 输入 `IReadOnlyList<NtlmodWorkspaceMod>?`（来自 Task143 的扫描结果）。
- 可用集合 = `manifest.Id` 非空的 mod；同 id 按 `(Id, DirectoryName, Version)` 全序取首个，**输入顺序无关**；空 id 或 manifest 缺失 → `DEP-INVALID-INPUT` 并跳过。
- 约束解析顺序：`NtlmodDependency.Range` 非空 → `Range.Allows`；否则 `VersionText` 非空 → `NtlmodVersionRange.TryParse` 回退；两者皆空 → 任意版本。解析失败 → `DEP-INVALID-CONSTRAINT`。不复制版本解析代码。

### 5.2 判定与诊断

| 情形 | 诊断 | 结果字段 |
|---|---|---|
| 依赖存在且版本满足 | `DEP-RESOLVED`（Info） | `ResolvedCount` |
| 依赖缺失（非 optional） | `DEP-MISSING`（Error） | `Missing[id] → 需求方` |
| 依赖缺失（optional） | `DEP-OPTIONAL-MISSING`（Info，exit 2） | `OptionalMissing` |
| 版本不满足（含 optional） | `DEP-VERSION-MISMATCH`（Error；optional 不豁免） | `VersionMismatches` |
| 约束非法 | `DEP-INVALID-CONSTRAINT`（Error） | `InvalidConstraints` |
| 同一 mod 重复声明同一依赖 | `DEP-DUPLICATE`（Warning，边折叠为 1） | `DuplicateDependencies` |
| 自依赖 | `DEP-SELF`（Error，不建自环边） | `SelfDependencies` |
| 循环 | `DEP-CYCLE`（Error，每个环一条） | `Cycles` |
| 输入重复 mod id | `DEP-DUPLICATE-MOD-ID`（Error） | 诊断 |

缺失目标不入图，但保留 `HasTarget=false` 的边以便查询可见。

### 5.3 图查询

`NtlmodDependencyGraph`：`Nodes`（`SortedDictionary` Ordinal）、`Edges`、`Count`、`Contains`、`GetDirect`、`GetTransitive`（排除起点，BFS 稳定排序）、`GetReverse`、`GetTransitiveReverse`、`FindCycles()`（DFS 回边；路径旋转到最小 id 开头、首尾闭合、去重排序）、`TopologicalOrder()`（Kahn；同层 `SortedSet` Ordinal 破平；有环返回 null）。所有返回值确定性，重复调用签名相同。

`FindCycles()` 的语义边界（A4）：报告的是**由 DFS 回边闭合的**环，每条路径都是真实简单环且去重；它**不是**全部简单环的枚举——某个简单环若没有回边闭合则不会被列出（例如 `a→b, b→c, c→a, a→c` 只报 `a→b→c→a`，不报 `a→c→a`）。保证的契约是「非空 ⟺ 图有环」，`TopologicalOrder()` 返回 `null` 也恰好在此情形；判环结论不受漏报影响。输入顺序无关：`Resolve` 先按 `(Id, DirectoryName, Version, 原索引)` 排序，`Edges`/诊断顺序由排序后的键决定。

### 5.4 结果与退出码

`NtlmodDependencyResolutionResult{ExitCode, Ok, Graph（恒非 null）, Missing, OptionalMissing, VersionMismatches, InvalidConstraints, DuplicateDependencies, SelfDependencies, Cycles, Diagnostics, ResolvedCount, UnresolvedCount, ErrorCount, WarningCount, InfoCount}`；`ResolvedCount + UnresolvedCount = Nodes.Count`（直接依赖视角）。

退出码：任意 Error → 3；仅 Warning/Info → 2；全满足 → 0。

## 6. 测试证据

| 脚本 | checks | failures | SKIP | 说明 |
|---|---|---|---|---|
| `tools/workspace-test.ps1` | 231 | 0 | 0 | Task143：创建/打开/验证/迁移、元数据严格读取、mods 扫描、junction、大小写冲突、只读性（前后递归 SHA 相等）；P3-R6 A1 创建失败回滚 7 组 27 断言 |
| `tools/resource-manager-test.ps1` | 280 | 0 | 1 | Task144：索引构建/重建/损坏、声明匹配、CRUD、reparse、大小写、原子写；P3-R6 A3 注入并发发布/清理失败/钩子异常，文件级 reparse 用例因无 `SeCreateSymbolicLinkPrivilege` SKIP |
| `tools/dependency-resolver-test.ps1` | 248 | 0 | 0 | Task145：21 组场景，含环/菱形/自依赖/重复/拓扑确定性；P3-R6 A4 回边边界与环路径合法性 |
| `tools/ntlmod-extract-test.ps1` | 221 | 0 | 1 | P3-R5 A 流（staging 所有权/清理）+ P3-R6 A2（非 Windows 显式拒绝的平台断言）+ 既有结构 |
| `tools/ntlmod-container-test.ps1` | 65 | 0 | 1 | 容器加固回归 |
| `tools/ntlmod-reader-test.ps1` | 176 | 0 | 0 | 读取器/ZIP64/索引回归 |
| `tools/ntlmod-manifest-test.ps1` | 270 | 0 | 0 | 清单回归 |
| `tools/ntlmod-migration-test.ps1` | 190 | 0 | 0 | 迁移回归 |
| `tools/ntlmod-integrity-test.ps1` | 122 | 0 | 0 | 完整性回归 |
| `tools/ntlmod-pack-test.ps1` | 138 | 0 | 2 | 打包回归 |

合计 1,941 checks / 0 failures / 5 SKIP。SKIP 原因：目录符号链接权限不足（extract 1）、NTFS reparse tag 无经典 ZIP 表示（container 1）、文件符号链接/目录符号链接权限（pack 2）、文件符号链接权限（resource-manager 1）；对应 junction 场景真实执行。

## 7. 构建

| 项目 | 配置 | 结果 |
|---|---|---|
| `builder/Neutraled.Builder.csproj` | Debug | 0 错误 / 39 警告（全部既有 CA1416） |
| `builder/Neutraled.Builder.csproj` | Release | 0 错误 / 39 警告 |

## 8. 安全边界与已知限制

1. **不触碰游戏**：不读/写 `data.win`、存档、`dr.ini`、用户 Mods；`game` 引用只存不探测。
2. **不跟随 reparse**：工作区根、mod 目录、资源父链、缓存写入路径均拒绝 reparse point；测试用真实 junction 执行。
3. **不越界写**：所有写路径经归一与根内包含检查；移动只允许工作区内。
4. **只读默认**：Open/Validate/Load 零写盘；只有显式 Create/CRUD/缓存写才写盘。
5. **原子性**：单文件写用同目录临时文件 + 不覆盖/覆盖发布；`ReplaceFile` 的覆盖窗口不提供 CAS（见 §4.4）；不保证多文件事务（索引与资源文件可能短暂不一致，由 `CacheStale` 暴露）。
6. **大小写**：依赖卷的大小写敏感性差异；跨平台行为未承诺，仅本机 Windows NTFS 实测。
7. **未接生产链**：三个服务尚无 CLI/安装器消费者，接口可能随集成调整（P3-R6 D 流补只读 CLI）。
8. **非 Windows 独占创建**：`Create` 的非 Windows 后备是「预检 + `Directory.CreateDirectory`」，**不提供严格独占保证**，代码注释与本文档都不宣称独占；Windows 路径用 `CreateDirectoryW` 保持独占语义。
9. **创建窗口**：根/布局目录的创建后替换窗口只被复查缩小，未被消除（见 §3.2）。

## 9. 未决（D-01..D-07）

| ID | 问题 | 本轮取向 | 替代 | 影响 |
|---|---|---|---|---|
| D-01 | `workspace.json` 版本迁移策略 | 只留入口，`1→1` no-op，其它拒绝 | 实现 0→1 迁移 | Task121/122 |
| D-02 | 索引缓存是否应作为权威 | 每次扫盘为真值，缓存仅加速 | 缓存优先 + 失效标记 | Task144 生产化 |
| D-03 | CRUD 成功后的 manifest 同步 | 返回 `RES-MANIFEST-UPDATE-REQUIRED`，不自动改 | 自动重写 manifest | Task146/128 |
| D-04 | 依赖解析是否应拒绝对缺失 optional 的 exit 2 | 保持 Info + exit 2 | 视为成功 exit 0 | Gate 口径 |
| D-05 | 索引 JSON 是否为稳定对外格式 | 仅内部缓存，格式可改 | 冻结 schema | Task140/142 |
| D-06 | 服务是否合并为单一 facade 并接 CLI | 三服务独立、无 CLI | 统一入口 | Task146 |
| D-07 | 大小写冲突检测依赖 `setCaseSensitiveInfo` | 测试在支持的卷上真实执行，否则 SKIP | 词法模拟 | 跨卷可测性 |

## 10. 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| 0.1.0-proposed | 2026-12-10 | P3-R5 初稿：共享模型、Task143/144/145 规则、码表、测试证据、未决 D-01..D-07 |
| 0.2.0-proposed | 2026-12-11 | P3-R6 A1：`Create` 创建顺序、逐级独占创建、失败回滚与 `WS-CREATE-LAYOUT-CONFLICT`/`WS-CREATE-ROLLBACK-FAILED` |
| 0.2.1-proposed | 2026-12-11 | P3-R6 A3：CRUD 目标/源自身 reparse 拒绝、Replace 覆盖与无 CAS 语义、失败不改目标、无多文件事务、故障注入钩子；§6 回归计数（workspace 231 / resource-manager 280 / extract 221，合计 1,930） |
| 0.2.2-proposed | 2026-12-11 | P3-R6 A4：`FindCycles()` 语义边界澄清（回边闭合的环，非全部简单环枚举；非空 ⟺ 有环），补反例断言与确定性用例；§6 计数 dependency 237→248，合计 1,941 |