# NTLMOD Legacy v1 → Manifest v2 迁移候选契约（草案）

| 字段 | 值 |
|---|---|
| 文档 ID | P3-R3 Workstream B：Task141 legacy v1 → Manifest v2 迁移候选生成器 |
| 状态 | **Proposed — Not Approved — Not Frozen** |
| 契约版本 | ntlmod-migration/0.2.0-proposed |
| 实现基线 | 4b023d8b084c036bdddf379ce537e8b7ed33836a（分支 task/p3-r4-b-migration-atomic；R3 基线 32751ebcf90289308e420098de5cb8ae9c8b6a4f） |
| 实现文件 | builder/NtlmodLegacyMigration.cs（1335 行）；tools/ntlmod-migration-test.ps1（190 checks） |
| 依赖 | docs/contracts/NTLMOD_CONTAINER.md（容器读取，Task136–139）、docs/contracts/NTLMOD_MANIFEST.md（Manifest v2，Task137–138）、docs/contracts/NTLMOD_READER.md（读取器退出码与诊断） |
| 效力 | 设计草案。不构成批准、冻结或实现授权；在 Owner 书面批准并去掉 -proposed 之前没有约束力。 |

> 本文件只描述「旧 v1 容器 + 根 mod.json」到「ntlmod.json v2 候选字节」的内存内转换。不重打包容器、不安装、不替换任何现有文件、不启动游戏、不修改用户 Mods 目录。所有映射与诊断码均为 Proposed，不是已冻结事实。

## 1. 范围与边界

### 1.1 本契约定义什么

1. 迁移候选生成器的**输入形态**：已经被 Task139 容器读取器成功读取、且被判定为 legacy（根 mod.json、无根 ntlmod.json）的容器，加上该 mod.json 的原始字节或文本。
2. **字段映射表**：哪些 legacy 字段映射到 Manifest v2 的哪个位置，哪些字段**不映射**、只保留在旧 mod.json 中。
3. **四态**（Appliable / Warning / Blocked / Failed）的判定规则与诊断分层。
4. **校验顺序**：容器 → 字节 → JSON → 映射 → 资源 → 候选写出 → 真实读取器 + Schema 重验证。
5. **只读与确定性约束**：源容器不被改写、SHA-256 前后一致、同一输入两次生成相同字节、候选 UTF-8 无 BOM、诊断与候选不含绝对本机路径。
6. **写入守卫与原子发布**：候选文件只能写入显式指定、且不是源容器、不是既有文件、不穿过符号链接/重解析点的路径；发布采用同目录临时文件 + 非覆盖重命名（§7）。
7. 未决决策 M-01..M-12 与建议批准措辞。

### 1.2 本契约不定义什么（非目标）

| 不做 | 归属 |
|---|---|
| 把 v2 候选**打包**回 .ntlmod、替换或新增 payload、重算 CRC | Task142（打包/写回），本轮不做 |
| 把候选**安装**到用户 Mods 目录、写 install.json、注册章节、处理启用/禁用 | Task142 与安装器，本轮不做 |
| 在游戏里**验证**迁移结果的实际加载行为 | 游戏验证阶段，本轮不做 |
| 修改旧 mod.json、删除 legacy 字段、把 legacy 字段改写进 v2 `extra` | 本契约明确禁止（§5、§6） |
| legacy `chapter` 到游戏兼容范围的解释、legacy `loadAfter/loadBefore` 到依赖语义的偷换 | 本契约明确禁止（§5.2、§5.3） |
| 自动修复非法 ID / 非法 SemVer / 非法依赖串（截断、重命名、猜测补全） | 明确禁止，一律阻塞（§6.3） |
| 多语言、description/URL 的启发式补全、资源内容识别 | 不属于本轮 |

## 2. 输入与输出

### 2.1 公开 API（builder/NtlmodLegacyMigration.cs）

| 签名 | 用途 |
|---|---|
| `NtlmodLegacyManifestMigrator.FromContainer(NtlmodContainerResult? container, byte[]? legacyManifestBytes, string? sourceLabel = null)` | 输入端已读容器 + 根 mod.json 原始字节；可对字节做 SHA-256 与字节长度记录 |
| `NtlmodLegacyManifestMigrator.FromContainerText(NtlmodContainerResult? container, string? legacyManifestText, string? sourceLabel = null)` | 同上，输入已解码文本（无法声明字节 SHA-256，`LegacyManifestSha256` 为 null） |
| `NtlmodLegacyManifestMigrator.FromContainerFile(string? path, NtlmodContainerLimits? limits = null)` | 便捷入口：以 `FileShare.Read` 只读打开、用容器读取器定位并读取根 mod.json、记录容器 SHA-256 前后值 |
| `NtlmodLegacyManifestMigrator.WriteCandidate(NtlmodMigrationPlan? plan, string? targetPath)` | 把可应用候选以原子、无覆盖方式发布到显式目标路径；返回 `NtlmodMigrationWriteResult` |
| `NtlmodLegacyManifestMigrator.TryWriteCandidate(plan, targetPath, out string? error)` | 同上，bool 形式 |
| 常量 `CandidateSourceLabel = "ntlmod.json (migration candidate)"` | 候选重验证时使用的固定 source label（不含本机路径） |

`NtlmodMigrationPlan` 只读结果：`Status`、`StatusText`、`IsAppliable`（仅 Appliable/Warning 为 true）、`CandidateBytes?`、`CandidateText?`、`CandidateByteLength`、`Manifest?`（映射出的 v2 模型，用于诊断，不代表可安装）、`CandidateValidation?`（真实 `NtlmodManifestReadResult`）、`Diagnostics`、`UnmappedFields`、`ResourcePaths`、`DependencyIds`、`LegacyManifestSha256?`、`LegacyManifestByteLength`、`LegacyManifestEntryName?`、`SourceContainerFileName?`、`SourceContainerPath?`（仅写盘守卫使用，不进入候选）、`SourceContainerSha256Before/After?`、`SourceContainerUnchanged`、`ErrorCount/WarningCount/InfoCount`、`HasCode(code)`。

### 2.2 输入前置条件

1. `container.Opened == true`、`container.HasFatal == false`、`container.ErrorCount == 0`（容器层诊断由 Task139 读取器负责；迁移器不重新实现 ZIP 校验）。
2. `container.ManifestIsLegacy == true`：根无 `ntlmod.json`、根有唯一 `mod.json`（builder/NtlmodContainer.cs:272-291、:845-858）。v2 容器与无清单容器不是迁移输入。
3. 迁移器自行用 `NtlmodContainerReader.ReadEntryData`（builder/NtlmodContainer.cs:297-340，有界、校验声明大小与 CRC）读取根 mod.json 字节；容器读取器本身**不解析** mod.json 内容（legacy 分支只发 Warning `CONT-LEGACY-MODJSON`）。

### 2.3 输出

1. `CandidateBytes`：`NtlmodManifestWriter.SerializeToUtf8Bytes(manifest, indented: true)` 的 UTF-8 无 BOM 字节；仅在 Status 为 Appliable/Warning 且映射/资源/候选重验证均无错误时存在。
2. `CandidateText`：上述字节的 UTF-8 文本（同为空/同存在）。
3. 结构化计划：四态、诊断、未映射字段、资源路径、依赖 ID、源容器与 legacy 清单的 SHA-256/长度。
4. 默认**不写任何文件**；文件落盘只发生在调用方显式调用 `WriteCandidate` 且通过 §7 守卫时。

## 3. 四态

| 状态 | 判定 | 是否可应用 | 典型原因 |
|---|---|---|---|
| `Appliable`（0） | 无 Error 级诊断，且无 Warning 级诊断 | 是 | 完整映射、候选重验证通过、无未映射字段 |
| `Warning`（1） | 无 Error 级诊断，至少一个 Warning | 是（候选字节存在） | 未映射 legacy 字段、version 缺失按 1.0.0 默认、author 类型不支持而省略、空白依赖被跳过、字段大小写变体 |
| `Blocked`（2） | 至少一个 Error，且其 Layer 属于映射/资源/候选（`mapping`、`resources`、`candidate`） | 否（`CandidateBytes == null`） | 缺失/非法 id、非法 SemVer、重复/自依赖、依赖串不可迁移、资源路径非法、候选未通过 v2 Schema/语义 |
| `Failed`（3） | 至少一个 Error，且其 Layer 属于 `container`、`bytes` 或 `json` | 否 | 容器不可读/非 legacy、mod.json 条目缺失或不可读、非 UTF-8、空文件、JSON 损坏、根不是对象、源容器 SHA-256 前后不一致 |

判定依据 builder/NtlmodLegacyMigration.cs:935-957。状态与错误计数是**同一组诊断的纯函数**：不因调用顺序、路径写法、时间或本机环境而改变。

## 4. 校验顺序

迁移器严格按下列顺序执行，**先失败先返回**，不在已失败的输入上继续猜测：

1. `container == null` → `container-null`（Failed）。
2. `container.Opened == false` → `container-not-opened`（Failed）。
3. `container.HasFatal || container.ErrorCount > 0` → `container-rejected`（Failed）；容器诊断原样复制进计划。
4. `container.ManifestIsLegacy == false` → `not-legacy`（Failed）。
5. 定位 `Kind == File` 且 `RawName == "mod.json"`（Ordinal）的条目 → 缺失则 `manifest-entry-missing`（Failed）。
6. 有界读取 + 声明大小/CRC 校验 → 失败则 `manifest-entry-unreadable`（Failed）。
7. UTF-8 严格解码（`ProjectFileReader.Decode`，去一个 BOM）→ 失败 `manifest-encoding`（Failed）；全空白 `manifest-empty`（Failed）。
8. 宽容 JSON 解析：`System.Text.Json` 的 `AllowTrailingCommas = true`、`CommentHandling = Skip`、`MaxDepth = 64`（与 legacy 读取方一致，见 §5.1 依据）→ 失败 `manifest-json-malformed`（Failed）；根不是对象 `manifest-root-not-object`（Failed）。
9. 字段映射（§5）与未映射字段报告（§5.4）；映射错误为 Blocked。
10. 资源生成（§5.3）；资源路径非法为 Blocked。注意：P3-R3 A1 后容器名规则已先拒绝 `<>:"|?*`/ADS/控制字符等明显非法名，因此第 3 步 `container-rejected`（Failed）通常先于本步生效；本步保留为 v2 规则的纵深防御，可达差异为容器允许而 v2 拒绝的 C1 控制字符 `0x80–0x9F`（容器只拒 `0x7F`）。
11. 仅当无 Error 时构造 `NtlmodManifest`（ManifestVersion=2）→ Writer 序列化 → **真实** `NtlmodManifestReader.FromBytes(candidateBytes, CandidateSourceLabel)` 重验证（schema + semantics，builder/NtlmodManifest.cs:442-479、:259-384）。
12. 候选重验证有 Error → `candidate-schema-violation` / `candidate-semantic-violation` / `candidate-rejected`（Blocked，`DetailCode` 保留原 manifest 诊断码），`CandidateBytes` 置空；有 Warning → `candidate-warning`（状态 Warning）。
13. 算状态（§3）。源容器 SHA-256 前后不一致（仅 `FromContainerFile`）为 `source-container-changed`（Failed），在状态判定阶段统一生效。

## 5. 映射表

### 5.1 兼容性依据（先核查真实读取方，再定义规则）

legacy mod.json 在真实程序里被两处读取，二者都**宽容**且带兜底，迁移器**不复用**这些兜底，只复用它们的 JSON 宽容度与字段名：

| 依据 | 事实 | 对迁移器的含义 |
|---|---|---|
| builder/Mods.cs:303-361（`ModEntry`） | `Id/Name/Author` 为 string，`Version` 默认 `"1.0.0"`（:308），`Dependencies` 为 `List<string>`（:360），另有 `Chapter?/LoadAfter/LoadBefore/Patches/FindReplace/Objects/Rooms/RoomPatches/CodeOverrides/References/HooksRaw/Api/Adapt/External` | 只映射有 v2 对应物的字段；其余全部列为未映射 |
| builder/Paths.cs:162-166 + builder/Mods.cs:480-587（`ScanMods`） | `PropertyNameCaseInsensitive = true`、`ReadCommentHandling = Skip`、`AllowTrailingCommas = true`；反序列化失败只记日志并 `continue`；`Name` 空→目录名、`Author` 空→目录作者段、`Id` 空→`Sanitize(name)+Sanitize(author)` | 迁移器接受注释/尾逗号与大小写不敏感字段名，但**不合成 id/name**，缺失即 Blocked |
| builder/ModInstall.cs:85-86 | `JsonDocument.Parse` 同样 `AllowTrailingCommas` + `CommentHandling.Skip` | 迁移器的 JSON 选项以此为准 |
| builder/ModInstall.cs:91-92 | `authors` 数组的**首元素**覆盖 `author` 字符串 | `authors[0]` 优先于 `author` |
| builder/ModInstall.cs:81、:94-95 | 默认 `id=目录名/name=id/author="unknown"/version="1.0.0"`；数字 `chapter` → `"chapter"+raw` | 迁移器不采用这些兜底；仅 version 缺失时按 `"1.0.0"` 显式默认并给 Warning |
| builder/ModInstall.cs:55-97 | `ZipFile.ExtractToDirectory` 解包后再找 mod.json，整体 `try/catch` 吞异常 | 说明旧路径不做安全校验；迁移器不得走这条路径，只走 Task139 读取器 |
| builder/Mods.cs:589-606（`UnpackIfNeeded`） | 旧行为直接解包，无路径安全检查 | 同上 |
| builder/Program.cs:3051-3115 | 依赖消费：按 `>=`、`<=`、`==`、`>`、`<` 顺序 `IndexOf(o) > 0` 拆分 id/版本；`Split(' ')` 取值；整段 `try/catch` 吞掉畸形串 | 迁移器按**同一运算符集合与顺序**拆分，但畸形/多界/空 id **不吞掉**，一律 Blocked |
| builder/AutoEnable.cs:39-44 | `dep.Split(' ')[0]` 取 id 自动启用 | 说明 id 与版本之间以单个空格分隔是既成事实 |
| builder/Mods.cs:608-665（`SortByDependencies`） | 拓扑排序使用 `LoadAfter/LoadBefore`，与 `Dependencies` 无关 | `loadAfter/loadBefore` **不得**映射成 v2 `dependencies`；它们是未映射字段 |
| builder/NtlmodManifestValidation.cs:293-354（`TryNormalize`） | 资源路径规则：相对、非盘符/UNC、无空段/点段/控制字符（`c < 0x20` 或 `0x7F–0x9F`）/Windows 非法字符/保留设备名、段尾无空格或点、`\`→`/`、≤512 | 资源路径以 v2 规则为唯一准绳。P3-R3 A1 后容器名规则（NtlmodContainer.cs:703-810）同样拒绝 `<>:"|?*`（含 NTFS ADS 冒号），两套规则仍不互替：容器更严于长度（≤240 vs ≤512）与段数（≤32），v2 更严于 C1 控制字符（`0x7F–0x9F`，容器仅拒 `0x7F`）且把 `\` 归一为 `/`（容器直接拒绝）；差异条带由 §4 第 10 步资源层纵深防御覆盖 |
| builder/NtlmodVersion.cs:212-356 | 版本范围按空格切 token、拒绝 `||` 与逗号、`==` 不是合法比较符（`=` 或裸版本才等价） | legacy `>= 1.0.0` 必须写成 `>=1.0.0`；`== 2.0.0` 必须写成 `2.0.0` |

### 5.2 映射表

| legacy mod.json | Manifest v2 | 规则 | 依据 |
|---|---|---|---|
| `id` | `id` | 精确键优先；缺失时大小写不敏感匹配并加 `field-case-variant` Warning；同名字段多值→`id-ambiguous`（Blocked）；非字符串→`id-not-string`；空白→`id-empty`；缺失→`id-missing`（Blocked） | Mods.cs:303-361；Paths.cs:162-166；NtlmodManifestValidation.cs:370+（`IsValidModId` :643） |
| `name` | `name` | 同上（`name-missing/name-not-string/name-empty/name-ambiguous`）；不截断、不取目录名 | Mods.cs:480-587；NtlmodManifest.cs |
| `author`（字符串） | `author.name` | `authors` 数组存在且首元素为非空字符串时优先；否则取 `author` 字符串；两者都无→不写 `author`（v2 可选） | ModInstall.cs:91-92 |
| `authors`（数组） | `author.name` | 只取首元素；首元素非字符串→`author-type-unsupported` Warning + 省略 author；空 `authors` 回退 `author` | ModInstall.cs:91-92 |
| `version` | `version` | 原样映射，不补齐、不改写；缺失→`"1.0.0"` + `version-defaulted` Warning（显式可见）；非字符串→`version-not-string`；空白→`version-empty`；重复→`version-ambiguous` | Mods.cs:308；ModInstall.cs:81 |
| `dependencies`（字符串数组） | `dependencies`（对象数组） | 元素必须是字符串，否则 `dependency-not-string`（Blocked）；空白元素→`dependency-empty-skipped` Warning；纯 id→`{ "id": ... }`；`id op version`→按 `>=`、`<=`、`==`、`>`、`<` 顺序拆分；`==`→`{ id, version: "<ver>" }`；其它 op→`{ id, version: "<op><ver>" }`（无空格）；无法无歧义拆分→`dependency-not-migratable`（Blocked） | Program.cs:3051-3115；AutoEnable.cs:39-44；NtlmodVersion.cs:212-356 |
| 容器文件条目 | `resources[]` | 仅 `Kind == File`、排除目录项、排除根 mod.json 自身与任何 `IsManifest` 条目；`TryNormalize(RawName)` 失败→`resource-path-invalid`（Blocked）；成功按 Ordinal 排序；不改写 payload、不重算 CRC | NtlmodContainer.cs:272-291、:562、:297-340；NtlmodManifestValidation.cs:293-354 |
| `manifestVersion` | 固定 `2` | 由迁移器写入，不接受 legacy 输入覆盖 | NtlmodManifest.cs |

### 5.3 明确**不映射**的字段

以下字段**只保留在旧 mod.json 中**，迁移器不复制、不改写、不删除、不塞进 v2 `extra`：

`chapter`、`loadAfter`、`loadBefore`、`patches`、`findReplace`、`objects`、`rooms`、`roomPatches`、`codeOverrides`、`references`、`hooks`、`api`、`ntl_adapt`、`kristal_external`。

泛化规则：**任何**不在 `{ id, name, author, authors, version, dependencies }` 内的顶层字段都按未映射处理（`unmapped-field` Warning），避免未列出的 legacy 字段被静默丢弃。已知 legacy 字段（上表加 `chapters`、`main`、`enabled`、`refSource`、`refAssets`、`patchSkip` 等）在诊断消息中使用专门措辞。

理由与禁止项：

1. `chapter`、`chapters` 是安装章节/目录归属，**不是**游戏兼容范围；不得推导 `compatibility.game.versions`。
2. `loadAfter/loadBefore` 是加载顺序（Mods.cs:608-665），**不是**依赖声明；不得映射为 `dependencies`，否则会把顺序约束升级为硬依赖并改变缺失依赖时的行为。
3. `patches/findReplace/objects/rooms/roomPatches/codeOverrides` 是旧加载器的执行语义，v2 Manifest 没有对应物；迁移到 `extra` 会制造「看起来支持」的假象。
4. `hooks/api/ntl_adapt/kristal_external` 需要运行期适配层，v2 本轮不定义。
5. `references/refSource/refAssets` 的资源身份语义未冻结（见 RESOURCE_IDENTITY.md），本轮不冒险映射。

### 5.4 未映射字段报告

`UnmappedFields` 按 legacy JSON 的**文档顺序**列出所有未映射顶层字段名（原样大小写），每条对应一个 `unmapped-field` Warning。报告不改变 Status 的 Appliable→Warning 归属（即「有未映射字段」本身就是 Warning 级）。

## 6. 安全、只读与确定性

### 6.1 只读

1. `FromContainerFile` 以 `FileMode.Open, FileAccess.Read, FileShare.Read` 打开容器，只调用 `ReadEntryData` 读根 mod.json；不写、不解包、不重打包、不删除。
2. 不覆盖现有 `ntlmod.json`：`WriteCandidate` 见 `output-exists` 即拒绝。
3. 不产生默认输出路径：迁移器在内存返回字节；落盘必须显式 `targetPath`。
4. 拒绝把候选写到源容器：`OutputSameAsSource`（OrdinalIgnoreCase 比较，与 `SourceContainerPath` 比较）。
5. 不修改旧 mod.json：迁移器对 legacy 字节只解码/解析，输入数组不被写回；不提供任何重写 legacy 清单的 API。
6. 不创建父目录：目标父目录不存在时 `OutputWriteFailed`，不隐式建目录。
7. 不写入 `reports/`、不写游戏目录、不启动游戏。
8. 不穿过重解析点：目标路径本身是符号链接 / junction / 悬空重解析点，或目标父目录链上存在重解析点 → `output-reparse-link`，不创建临时文件、不写入（§7.4）。

### 6.2 源容器不变性

`FromContainerFile` 在读取前与读取后各算一次 SHA-256（`SHA256.HashData`，小写 hex），`SourceContainerUnchanged` 仅在两次均非空且 Ordinal 相等时为 true。前后不一致→`source-container-changed`（Failed）；仅后值不可得→`source-container-hash-unavailable` Warning。测试同时用**外部独立** SHA-256 复核文件在磁盘上未变。

### 6.3 不猜测、不静默修复

| 禁止 | 实际行为 |
|---|---|
| 截断超长 name/id/version | 不截断，交给 v2 Schema 拒绝（Blocked）并保留原值用于诊断 |
| 重命名非法 id（大小写、空格、非法字符） | 不改写，Schema 拒绝（Blocked） |
| 用目录名/包名补 id/name | 不补，`id-missing/name-missing`（Blocked） |
| 猜测版本意图（`1.0`→`1.0.0`） | 不猜，Schema 拒绝（Blocked） |
| 猜测依赖串切分（多运算符、无运算符却含空格） | 不猜，`dependency-not-migratable`（Blocked） |
| 用 `extra` 兜底未知字段 | 不写 extra，只报告 |
| legacy 字段解析失败时跳过整包 | 不跳过，失败即 Failed/Blocked 并列出诊断 |

### 6.4 确定性

1. 候选由 `NtlmodManifestWriter` 固定键序序列化，资源按 Ordinal 排序，依赖保持 legacy 顺序（顺序是语义，不排序）。
2. 同一输入两次生成**逐字节相同**的候选（测试覆盖最小样例与多字段样例）。
3. 诊断顺序为处理顺序（容器 → 字节 → JSON → 映射文档序 → 资源排序后 → 候选），不含时间戳、随机数、机器名。
4. 候选与诊断**不含绝对本机路径**：容器只保留文件名 label（`SourceContainerFileName`），候选重验证使用常量 `CandidateSourceLabel`；写盘失败消息只含异常类型名与目标文件名。
5. 候选 UTF-8 **无 BOM**（`UTF8Encoding(false)`），测试断言前 3 字节不是 EF BB BF。

## 7. 写入守卫与原子发布（`WriteCandidate`）

> 状态：Proposed（P3-R4 增量）。本节 10 条原子发布规则、失败清理语义、重解析点拒绝策略与故障注入入口均为草案，不构成批准、冻结或生产就绪声明。

### 7.1 守卫顺序

顺序固定，先拒绝先返回；第 1–6 步只读检查，不产生任何文件（临时产物尚未创建）：

1. `plan == null` 或 `!IsAppliable` 或 `CandidateBytes` 空 → `output-not-appliable`。
2. 空白路径 / `Path.GetFullPath` 抛异常 → `output-path-invalid`。
3. 目标本身或目标父目录链上存在重解析点（符号链接、junction、挂载点、悬空链接）→ `output-reparse-link`（§7.4）。
4. 目标是已存在目录 → `output-is-directory`。
5. 目标等于 `SourceContainerPath`（OrdinalIgnoreCase）→ `output-same-as-source`。
6. 目标已存在文件 → `output-exists`（**永不覆盖**）。
7. 原子发布（§7.2）：任一阶段失败 → `output-write-failed`；发布时目标被并发创建 → `output-exists`。
8. 成功：`Ok=true`、`TargetFileName`（仅文件名）、`ByteLength`；落盘字节必须与 `CandidateBytes` 完全一致。

### 7.2 原子发布流程（Proposed，10 条规则）

| # | 规则 | 实现与验证 |
|---|---|---|
| A-01 | 在目标**同目录**创建唯一全新临时文件，`FileMode.CreateNew`（存在即失败，不覆盖）；名为 `.<目标文件名>.<guid>.tmp` | `NtlmodMigrationIo.CreateNew`；测试断言临时文件与目标同目录且符合命名 |
| A-02 | 完整写入全部候选字节 | `stream.Write(candidateBytes, 0, candidateBytes.Length)` |
| A-03 | `Flush(flushToDisk: true)`，落盘后才允许发布 | `NtlmodMigrationIo.Flush` 默认 `stream.Flush(true)` |
| A-04 | 校验写入长度等于候选字节长度；不等即失败且不发布 | `stream.Length != candidateBytes.Length` → `IOException` |
| A-05 | 仅当临时文件完整后发布：`File.Move(temp, target)`；.NET 在 Windows 上映射为不带 `REPLACE_EXISTING` 的 `MoveFileEx`，同目录保证同卷原子 | `NtlmodMigrationIo.Publish` 默认 `File.Move(temp, target)` |
| A-06 | 目标已存在（守卫阶段）→ `output-exists`，不进入发布 | §7.1 第 6 步 |
| A-07 | 发布期间目标被并发创建 → 发布失败，绝不覆盖；返回 `output-exists` | 捕获发布异常后 `File.Exists(target)` 为真即判定并发 |
| A-08 | 发布本身失败（权限、目录消失等）→ `output-write-failed`，不覆盖目标 | 发布异常且目标不存在 |
| A-09 | 任何阶段失败都尽力删除本次临时产物；清理失败不得掩盖原错误；**不删除既有目标** | `finally` 调用 `NtlmodMigrationIo.Cleanup`，外层 try/catch 吞掉清理异常 |
| A-10 | 不创建缺失父目录；不写源容器本身；结果只报告文件名与字节长度 | 父目录缺失时临时文件创建失败 → `output-write-failed`；`output-same-as-source` |

规则 A-01..A-10 的测试标签见 §11（`atomic:` 与 `reparse:` 系列）。

### 7.3 失败清理语义

1. 守卫阶段（§7.1 第 1–6 步）返回的拒绝在临时文件创建之前完成，因此不留下任何临时产物。
2. 进入发布后，无论临时文件创建、写入、flush、长度校验、发布哪一步失败，`finally` 都会以本次生成的临时路径调用 `NtlmodMigrationIo.Cleanup`。
3. 默认清理为 `File.Delete`（尽力而为，内部吞掉异常）；调用方还会额外包一层 try/catch，因此**清理钩子自身抛异常也不会掩盖原始错误码/消息**。
4. 清理只针对本次调用生成的临时路径（含新 GUID）；不删除目标、源容器或任何既有文件。
5. 测试用注入的 `Cleanup` 抛异常验证：结果仍是原始的 `output-write-failed`，目标不存在，残留的临时文件正是本次调用的那个。

### 7.4 符号链接 / 重解析点拒绝策略

1. 检查目标路径本身与目标父目录链上的每一级已存在目录。
2. 判定用 `File.GetAttributes(path) & FileAttributes.ReparsePoint`。**不能用 `File.Exists`/`Directory.Exists` 作为唯一依据**：悬空链接两者都返回 false，但属性仍报告 `ReparsePoint`。
3. 属性探测抛异常时，再以 `File.ResolveLinkTarget(path, returnFinalTarget: false)` 兜底（异常按「非链接」处理，后续守卫仍会覆盖）。
4. 命中 → `output-reparse-link`，不创建临时文件，不写入目标；目录 junction 即使 `Directory.Exists` 为 true 也先于 `output-is-directory` 返回该码。
5. 缺失的父目录不视为重解析点：该路径稍后由临时文件创建失败（`output-write-failed`）拒绝，且**不隐式建目录**。
6. 向上遍历到盘符根/UNC 根为止，不追随链接目标到其他位置。

### 7.5 故障注入入口（测试专用）

`builder/NtlmodLegacyMigration.cs` 末尾的 `internal static class NtlmodMigrationIo` 提供可替换委托；默认实现即真实 I/O，生产路径从不替换：

| 钩子 | 签名 | 默认实现 | 注入用途 |
|---|---|---|---|
| `CreateNew` | `Func<string, FileStream>` | `new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)` | 临时文件创建失败 |
| `BeforeFlush` | `Action<FileStream>` | 空操作 | 写入中途失败（钩子抛异常） |
| `Flush` | `Action<FileStream>` | `stream.Flush(flushToDisk: true)` | flush 失败 |
| `Publish` | `Action<string, string>` | `File.Move(temp, target)` | 发布失败、发布期间并发创建 |
| `Cleanup` | `Action<string>` | `File.Delete`（尽力而为） | 清理失败不得掩盖原错误 |

测试项目用 `BindingFlags.NonPublic | BindingFlags.Static` 反射读取/替换委托，每个用例结束恢复默认实现；生产行为不变。

## 8. 与 Task142 的边界

| 维度 | 本契约（Task141 / Workstream B） | Task142（后续） |
|---|---|---|
| 容器打包 | 不做。不生成 .ntlmod，不改 ZIP 结构、不改 CRC、不新增/替换 payload | 负责把候选 ntlmod.json 与既有 payload 打成合法 .ntlmod |
| 安装 | 不做。不写 Mods 目录、不写 install.json、不注册章节、不改启用状态 | 负责安装/升级/回滚与 Mods 目录布局 |
| 游戏验证 | 不做。不启动 DELTARUNE、不验证关卡加载 | 负责游戏内验证 |
| 旧清单处理 | 只读、不删、不改、不迁移字段值 | 决定是否随包保留 deprecation notice |
| 输出 | 内存字节 + 可选显式路径写入（单文件 ntlmod.json） | 整包产物与安装副作用 |

即：本契约的产物**不是可安装包**，只是「候选 ntlmod.json 字节 + 结构化计划」；任何把候选直接放进 Mods 或替换源容器的行为都不在本契约授权范围内。

## 9. 未决决策（Proposed，待批准）

| ID | 决策点 | 当前实现 | 备选 |
|---|---|---|---|
| M-01 | version 缺失时是否允许默认 `"1.0.0"` | 允许，`version-defaulted` Warning（依据 Mods.cs:308 的真实默认） | 改为 Blocked，要求作者显式补版本 |
| M-02 | `author` 非字符串时是否允许省略 author | 允许，`author-type-unsupported` Warning，候选仍可应用 | 改为 Blocked |
| M-03 | `authors` 数组取首元素是否足够 | 取首元素（与 ModInstall.cs:91-92 一致） | 拼接多个作者或逐个映射 |
| M-04 | `==` 映射为裸版本（等价 `=`） | 裸版本，重验证通过 | 保留 `==` 并扩充 v2 范围语法（需改 Manifest 契约） |
| M-05 | 未映射字段是否写入 `extra` 以保信息 | 不写，只报告 | 写入 `extra` 并标注来源（会改变 v2 语义） |
| M-06 | 未映射字段是 Warning 还是仅 Info | Warning（导致 Status=Warning） | Info（Status 可保持 Appliable） |
| M-07 | 资源是否包含容器中所有文件（含 `README`、`LICENSE`） | 包含所有合法路径的 File 条目 | 仅包含被 legacy 清单声明的资源 |
| M-08 | 是否允许 `FromContainerFile` 之外的 CLI 入口 | 无 CLI，仅库 API | 增加 builder 命令（需另立契约） |
| M-09 | ID/资源大小写归一化策略 | 不改写（容器与 v2 规则分别判定） | 统一小写（会改身份） |
| M-10 | 重复键（同一字段两种大小写） | `*-ambiguous` Blocked | 取第一个（与 `ScanMods` 覆盖行为一致但会静默） |
| M-11 | legacy 依赖顺序是否保留 | 保留（顺序是加载意图的一部分） | 排序以稳定字节（会改语义） |
| M-12 | 候选重验证 Warning 是否降级 Appliable | 不降级，保持 Warning | 忽略 v2 Warning |

## 10. 诊断码表（`ntlmod-migration-*`）

| 组 | 码 |
|---|---|
| 容器 | `container-null`、`container-not-opened`、`container-rejected`、`not-legacy` |
| 清单入口/字节 | `manifest-entry-missing`、`manifest-entry-unreadable`、`legacy-bytes-missing`、`manifest-encoding`、`manifest-empty`、`source-container-unreadable`、`source-container-changed`、`source-container-hash-unavailable` |
| JSON | `manifest-json-malformed`、`manifest-root-not-object` |
| 字段映射 | `id-missing`、`id-not-string`、`id-empty`、`id-ambiguous`、`name-missing`、`name-not-string`、`name-empty`、`name-ambiguous`、`version-defaulted`、`version-not-string`、`version-empty`、`version-ambiguous`、`author-type-unsupported`、`author-empty`、`author-ambiguous`、`dependencies-type-unsupported`、`dependencies-ambiguous`、`dependency-not-string`、`dependency-empty-skipped`、`dependency-not-migratable`、`dependency-version-mapped`、`field-case-variant` |
| 未映射 | `unmapped-field` |
| 资源 | `resource-path-invalid` |
| 候选 | `candidate-schema-violation`、`candidate-semantic-violation`、`candidate-rejected`、`candidate-warning` |
| 写出 | `output-not-appliable`、`output-path-invalid`、`output-same-as-source`、`output-is-directory`、`output-exists`、`output-reparse-link`、`output-write-failed` |

每条诊断含 `Code`、`Severity`（Info/Warning/Error）、`Layer`（`container`/`bytes`/`json`/`mapping`/`resources`/`candidate`/`output`）、`Message`（不含绝对路径），可选 `Pointer`、`Entry`、`Field`、`DetailCode`（候选失败时保留原 `ntlmod-manifest-*` 码）。

## 11. 测试证据（Proposed）

`tools/ntlmod-migration-test.ps1`（Windows PowerShell 5.1，临时 csproj + `dotnet run`，fixture 用 `System.IO.Compression.ZipArchive` 在测试程序内构造，不落仓库）。

### 11.1 基线覆盖（R3，保持不变）

- 覆盖：最小合法、作者/版本/依赖/多 payload、缺失/非法/重复/自依赖 ID 与依赖、非法 SemVer、未支持的 author 类型、宽容 JSON 与损坏 JSON、根非对象、非法资源路径、Manifest 限额（name>128、dependencies>256）、未映射字段 Warning、候选 Schema/语义失败、重验证通过、源容器 SHA-256 不变（计划内 + 外部独立）、失败时不产生可安装输出、写盘守卫（同源/已存在/目录/父目录缺失）、同输入两次字节相同、`FromContainer`/`FromContainerText`、v2 容器与无清单容器拒绝、非 UTF-8/空 mod.json、目录条目排除、诊断不含绝对路径。
- 被本轮扩展后仍全部通过。

### 11.2 P3-R4 新增矩阵（原子发布 / 故障注入 / 重解析点）

| 组 | 真实断言 |
|---|---|
| 原子成功 | 新目标成功；目标字节/长度/SHA-256 与候选一致；无临时文件残留 |
| 已存在目标 | `output-exists`；原字节完全不变；不产生临时文件 |
| 源容器 | `output-same-as-source`；源容器 SHA-256 前后不变；源目录无临时文件 |
| 目录 / 缺父目录 | 目录 → `output-is-directory`；缺失父目录 → `output-write-failed`，父目录未被创建 |
| 写入中途失败 | `BeforeFlush` 钩子抛异常 → `output-write-failed`；目标不存在；临时文件已清理；清理回调收到且仅收到本次临时路径 |
| flush 失败 | `Flush` 钩子抛异常 → 无部分目标、无临时残留 |
| 临时创建失败 | `CreateNew` 钩子抛异常 → `output-write-failed`；既有旁路文件与源容器不变；无目标/无临时 |
| 清理失败 | `Cleanup` 钩子抛异常 → 原始错误码不被掩盖；目标不存在；残留仅是本次临时文件 |
| 发布竞态 | `Publish` 钩子先创建目标再执行真实发布 → `output-exists`；并发内容原样保留；临时文件被清理 |
| 发布失败 | `Publish` 钩子抛异常 → `output-write-failed`；无目标/无临时 |
| 重复写 | 第一次成功；第二次 `output-exists`；第一次结果字节与 SHA-256 不变 |
| 不可写计划 | Blocked / Failed / `CandidateBytes` 为 null 或空 → `output-not-appliable`，无输出文件 |
| 候选资格 | Warning 计划仍带真实 Reader/Schema 重验证通过的字节并可发布；被真实重验拒绝的计划 `CandidateBytes == null` 且不可写 |
| 重解析点 | 目标本身为 junction → `output-reparse-link`；悬空 junction（`File.Exists` 为 false）→ 同码；父目录链含 junction → 同码且未穿透写入；普通兄弟路径仍可写 |

### 11.3 实测结果（2026-12-10，本工作流）

- `tools/ntlmod-migration-test.ps1`：`RESULT: OK checks=190 failures=0`，exit 0。
- `tools/ntlmod-container-test.ps1`：`RESULT: OK checks=65 failures=0 skips=1`，exit 0（未受本轮改动影响）。
- `tools/ntlmod-reader-test.ps1`：`RESULT: OK checks=141 failures=0`，exit 0（未受本轮改动影响）。
- `dotnet build builder/Neutraled.Builder.csproj -c Debug --no-incremental`：0 错误、39 警告（均为既有文件）。

### 11.4 环境限制（不宣称已验证）

本机无符号链接创建权限（非管理员、未开开发者模式），测试用 **junction** 覆盖重解析点家族：目标本身、悬空目标、父目录链三种场景均为真实断言。符号链接与 junction 在 `File.GetAttributes` 下同为 `ReparsePoint`，走同一拒绝码；文件符号链接未能在本机实测，属未验证项。

## 12. 变更记录

| 契约版本 | 日期 | 摘要 |
|---|---|---|
| ntlmod-migration/0.1.0-proposed | 2026-12-10 | 初稿：输入/输出、映射表与不映射字段、四态、校验顺序、只读与确定性、写入守卫、Task142 边界、M-01..M-12 未决 |
| ntlmod-migration/0.2.0-proposed | 2026-12-10 | P3-R4 B1–B3：WriteCandidate 改为原子无覆盖发布（同目录 CreateNew 临时文件 + Flush(true) + 长度校验 + 非覆盖 File.Move）；失败清理与清理失败不掩盖原错误；新增 `output-reparse-link` 与目标/父链重解析点拒绝；新增 internal `NtlmodMigrationIo` 故障注入钩子；测试 190 checks / 0 failures / exit 0 |
