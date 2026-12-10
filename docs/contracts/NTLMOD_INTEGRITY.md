# NTLMOD 内容完整性快照契约（实验性原型）

- **状态**：Proposed — Experimental — Not Approved — Not Frozen
- **契约版本**：`ntlmod-integrity/0.1-proposed`
- **基线**：`4b023d8`（P3-R3）+ P3-R4 增量（Task140）
- **实现落点**：`builder/NtlmodIntegrity.cs`
- **测试落点**：`tools/ntlmod-integrity-test.ps1`（122 项）
- **依赖契约**：`docs/contracts/NTLMOD_CONTAINER.md`（0.1.0-proposed）、`docs/contracts/NTLMOD_READER.md`（0.1.x-proposed）、`docs/contracts/NTLMOD_MANIFEST.md`（0.1.0-proposed）
- **关联任务**：Task139（只读读取器/资源索引）、Task140（SHA-256 完整性原型）

> 本契约描述的是**实验性原型**：库级 API 加脚本测试，不接入生产 CLI/GUI/部署链，不写入容器，不签名，不认证发布者，也未经真实游戏或真实 Mod 验证。任何生产接入都必须另立任务并重新评审本契约。
>
> **SHA-256 快照不是签名，也不是发布者认证。** 快照只回答“这些字节的摘要是不是这个值”；它不回答“是谁发布的”“基准本身是否可信”“这个快照有没有被替换”。见 §3。

## 1. 范围与非目标

### 1.1 范围

1. 对一个**已经成功 `Open`** 的 NTLMOD 容器（`NtlmodContainerResult`，或由路径/流内部调用 `NtlmodContainerReader.Open`）计算全部**文件条目**的 SHA-256 内容快照。
2. 在读取内容前，**自包含地**重新校验每个条目的本地文件头与中央目录一致（签名、名称长度、extra 长度、压缩方法、通用标志位、CRC-32、压缩/未压缩尺寸、数据区范围、本地名称）；不依赖“容器层已经校验过”这一假设。
3. 经容器层的有界读取入口（`NtlmodContainerReader.ReadEntryData`，显式 `maxBytes`）取得内容，复用其解压、长度与 CRC-32 校验，再计算 SHA-256。
4. 生成**确定性序列化**的快照（固定字段顺序、LF、UTF-8 无 BOM、无时间戳、无绝对路径）；同一输入两次构建/序列化得到相同字节。
5. 以 **fail-closed 严格解析**重读快照文本：拒绝未知/缺失字段、重复 JSON 键、类型错误、非法路径、不支持的算法、非法摘要、负数/超限长度、乱序与重复路径。
6. 与调用方提供的**基准快照**比较，输出 `Missing` / `Extra` / `SizeMismatch` / `DigestMismatch` 四类差异与汇总。

### 1.2 非目标

1. **不签名、不认证发布者、不建立信任根**；不实现证书、密钥、吊销、透明日志、时间戳。
2. **不新增正式 Manifest 字段**，**不新增正式保留 entry 名**，**不修改容器版本语义**（`manifestVersion` 仍只接受 `2`，见 NTLMOD_CONTAINER D-11）。
3. **不要求 `.ntlmod` 携带完整性文件**：快照缺失不改变容器读取结果，也**不自动解释为损坏**（见 §10、§11）。
4. 不写回容器、不落盘、不创建临时文件、不接入 CLI/GUI/部署链。
5. 不校验“清单 `resources[]` 声明与真实资源集合一致”——那是清单/索引层（NTLMOD_READER §9.3）的问题；本层只对实际存在的条目取摘要。
6. 不做防病毒、不做文件系统级重解析点/ADS 检查、不防本地攻击者同时替换容器与快照。

## 2. 术语

| 术语 | 含义 |
| --- | --- |
| 容器 | 单个 `.ntlmod`（ZIP）文件；本契约的唯一内容来源 |
| 条目 | 中央目录中的一项；本契约只处理 `Kind == File` |
| 显示路径 | 条目在中央目录中的原始相对名称（`/` 分隔），写入快照 `path` |
| 规范化路径 | 显示路径按不变区域性小写（与容器层 `NormalizedName` 同一规则），仅用于排序与比较 |
| 快照 | 由一次构建产生的 `schemaVersion` / `algorithm` / `files[]` 文档 |
| 基准（baseline） | 调用方另行保存、用于比较的快照 |
| 构建（build） | 读取真实内容并生成快照；成功时每条 `Verified=true` |
| 解析（parse） | 只把快照文本还原为对象；**不读取任何内容**，`Verified=false` |
| 验证（verify） | 构造上“读取字节 + 尺寸 + CRC-32 + SHA-256 全部通过” |

## 3. 四种信任层级（必须区分）

| 层级 | 回答的问题 | 本轮状态 | 依据 |
| --- | --- | --- | --- |
| L1 内容与已保存摘要一致 | 我读到的这些字节，摘要是否等于记录值？ | **已实现** | `NtlmodIntegrity.Build*`：读内容、校验长度与 CRC-32、计算 SHA-256 |
| L2 与可信基准摘要一致 | 当前内容是否等于调用方持有的基准？ | **已实现**（比较逻辑），但“基准是否可信”由调用方负责 | `NtlmodIntegrityComparison.Compare` |
| L3 快照本身来源可信 | 这份快照是否由可信方生成、传输中未被替换？ | **未实现** | 需要签名/外部信道/密钥管理；本原型无任何机制 |
| L4 数字签名与发布者认证 | 发布者身份是否可信？ | **未实现，不得宣称** | 未设计、未评审 |

结论性约束：

- L1/L2 只证明**字节一致性**，不证明来源、作者或意图。
- 只有 L1 的“与**已保存**摘要一致”是自足的（快照与容器同时由本进程读取）；L2 的可信度完全取决于基准从哪来。
- 任何文档、CLI 输出、UI 文案都**不得**把本原型描述为“签名”“已验证发布者”“安全可信”“生产就绪”。
- 快照存在而未被校验，不等于内容已验证；解析成功更不等于内容已验证（`Verified=false`，§7）。

## 4. 快照模型与规范序列化

### 4.1 模型

```
{
  "schemaVersion": "ntlmod-integrity/0.1-proposed",
  "algorithm": "sha256",
  "files": [
    {
      "path": "assets/a.png",
      "uncompressedLength": 4,
      "sha256": "9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a",
      "isManifest": false
    },
    {
      "path": "ntlmod.json",
      "uncompressedLength": 91,
      "sha256": "…",
      "isManifest": true
    }
  ]
}
```

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `schemaVersion` | string | 固定 `ntlmod-integrity/0.1-proposed`；其他值一律拒绝（本版本无兼容解析） |
| `algorithm` | string | 固定 `sha256`；其他值一律拒绝 |
| `files[]` | array | 每个**文件条目**一项；目录条目**不出现** |
| `files[].path` | string | 显示路径（容器原始相对路径，`/` 分隔）；不是规范化路径，也不是绝对路径 |
| `files[].uncompressedLength` | integer | 实际解压后字节数（已验证等于声明值与实际读取长度） |
| `files[].sha256` | string | 64 个小写十六进制字符 |
| `files[].isManifest` | boolean | 容器判定为**根 v2 清单**（`ntlmod.json`）时为 true；legacy `mod.json` 不标记 |

清单自身（`ntlmod.json`）**纳入**快照：快照覆盖容器的全部文件字节，不挑选“载荷”。清单字节变化（哪怕只是重新排版）会改变摘要——这是字节级内容完整的正确语义，不是缺陷。

### 4.2 排序

`files[]` 按**规范化路径** `StringComparer.Ordinal` 升序；规范化后相同的两条不可能同时出现（容器层已拒绝重复/大小写冲突，本层再做一次防御性拒绝，§5 步骤 4）。排序与中央目录顺序无关，因此同一容器无论条目在归档中的先后，序列化字节相同。

### 4.3 规范序列化

- 字段顺序固定：根为 `schemaVersion` → `algorithm` → `files`；每项为 `path` → `uncompressedLength` → `sha256` → `isManifest`。
- 换行只用 LF（`\n`，U+000A），不使用 CRLF；文件末尾有一个 LF。
- 两空格缩进；对象与数组按上述固定形态展开；空 `files` 写作 `"files": []`。
- UTF-8，**无 BOM**；`sha256` 小写；整数用不带前导零、不带正号、不带小数点的十进制。
- 字符串转义：`"`、`\`、控制字符按 JSON 转义（控制字符用 `\u00XX`）；其余字符（含非 ASCII）原样输出。
- **不包含**时间戳、主机名、绝对路径、容器文件名或任何运行期信息——快照只描述内容，使“同一输入两次序列化字节相同”成立。

### 4.4 确定性要求

对同一容器、同一组条目内容：

1. 两次 `NtlmodIntegrity.Build*` 得到的 `ToJson()` 字符串相同；
2. 同一 `NtlmodIntegritySnapshot` 两次 `ToJson()`/`ToUtf8Bytes()` 相同；
3. 快照文本与条目在归档中的顺序无关。

## 5. 构建流程（`NtlmodIntegrity`）

入口：

- `NtlmodIntegrity.BuildFromPath(string? path, NtlmodContainerLimits? containerLimits = null, NtlmodIntegrityLimits? limits = null)`：打开容器并构建。
- `NtlmodIntegrity.Build(NtlmodContainerResult? container, NtlmodIntegrityLimits? limits = null)`：复用已打开结果，按其 `SourcePath` 只读重开。
- `NtlmodIntegrity.BuildFromStream(Stream? stream, NtlmodContainerResult? container, NtlmodIntegrityLimits? limits = null)`：由调用方提供可读/可寻址流；本层不写、不关闭该流。

流程（任一失败即整体失败，**不产生快照**）：

1. **前置**：容器结果非空、`Opened=true`、`ExitCode=0`（无 fatal），流可读且可寻址；否则 `INT-CONTAINER-UNUSABLE` / `INT-ENTRY-READ` / `INT-NO-SOURCE`。
2. **条目集合**：仅 `Kind == File`；目录条目不读取、不计算、不出现在快照中。按规范化路径排序后再处理，保证诊断顺序确定。
3. **文件数与声明总量**：超过 `MaxFiles` → `INT-FILE-COUNT`；声明未压缩总长超 `MaxTotalUncompressedBytes` → `INT-TOTAL-TOO-LARGE`（读取前预检查）。
4. **防御性去重**：同一规范化路径第二次出现 → 该条 `INT-DUPLICATE-PATH`（容器层正常情况下已拒绝）。
5. **逐条**：
   1. 拒绝加密（bit 0 / bit 6 或 `Encrypted`）、data descriptor（bit 3）、符号链接、ZIP64、压缩方法不是 0/8、负尺寸：`INT-ENTRY-ENCRYPTED` / `INT-ENTRY-DATA-DESCRIPTOR` / `INT-LOCAL-MISMATCH` / `INT-UNSUPPORTED-METHOD`。
   2. 单项限额：声明未压缩 > `MaxEntryUncompressedBytes` 或声明压缩 > `MaxCompressedBytes` → `INT-ENTRY-TOO-LARGE`。
   3. **自包含本地头校验**：在 `entry.LocalHeaderOffset` 读 30 字节固定头；校验签名 `0x04034b50`、本地 `nameLength`/`extraLength` 不越界、压缩方法/通用标志位/CRC-32/压缩与未压缩尺寸与中央目录一致、数据区 `offset+30+nameLength+extraLength+compressedLength` 位于文件内、本地名称严格 UTF-8 且与中央目录名称逐字节一致；不符 → `INT-LOCAL-TRUNCATED` / `INT-LOCAL-SIGNATURE` / `INT-LOCAL-MISMATCH`。
   4. **有界读取**：`NtlmodContainerReader.ReadEntryData(stream, entry, MaxEntryUncompressedBytes, out error)`。该方法内部重新定位本地头、按 method 8 用 `DeflateStream` / method 0 直读、限制输出上限、校验实际长度与 CRC-32。错误文本映射为 `INT-CRC-MISMATCH` / `INT-SIZE-MISMATCH` / `INT-UNSUPPORTED-METHOD` / `INT-ENTRY-TOO-LARGE` / `INT-LOCAL-TRUNCATED` / `INT-LOCAL-MISMATCH` / `INT-ENTRY-READ`。
   5. **本层复核**：实际长度必须等于 `entry.UncompressedLength`（`INT-SIZE-MISMATCH`）；自实现 CRC-32 表（IEEE 802.3）计算值必须等于 `entry.Crc32`（`INT-CRC-MISMATCH`）；计算 SHA-256 并转 64 位小写 hex。
   6. 累计实际总量超 `MaxTotalUncompressedBytes` → `INT-TOTAL-TOO-LARGE`。
6. **失败语义**：`Ok=false`、`Snapshot=null`、`ToJson()` 返回 null；失败条目**不进入** `Entries`，只有真正读完并通过校验的条目留在 `Entries` 且 `Verified=true`——**任何未验证内容都不会被标为 verified**，也不会被序列化。
7. **成功**：`Snapshot.Verified=true`，`Entries` 与 `Snapshot.Files` 一一对应，全部 `Verified=true`。

CRC-32 是 ZIP 传输校验，不是密码学证明；本层同时记录 CRC 与 SHA-256 只为诊断便利（CRC 不进入快照文本）。

## 6. 比较（`NtlmodIntegrityComparison.Compare(current, baseline)`）

| 类型 | 条件 | `Path` 取值 |
| --- | --- | --- |
| `Missing` | 基准有、当前无该规范化路径 | 基准显示路径 |
| `Extra` | 当前有、基准无该规范化路径 | 当前显示路径 |
| `SizeMismatch` | 同规范化路径，`uncompressedLength` 不同 | 当前显示路径 |
| `DigestMismatch` | 同规范化路径、长度相同，`sha256` 不同 | 当前显示路径 |

- 路径比较使用**规范化路径**（ASCII 小写）。同一路径仅大小写不同 → **视为同一路径**：不产生差异条目，其当前显示路径记入 `CaseOnlyPaths`（信息性）。
- 长度不同时只报 `SizeMismatch`，不再报 `DigestMismatch`（摘要必然不同，避免重复噪音）。
- `Changes` 按（规范化路径 Ordinal，类型，显示路径 Ordinal）排序；四类子列表保持同一排序。
- 汇总：`TotalCount` / `MissingCount` / `ExtraCount` / `SizeMismatchCount` / `DigestMismatchCount` / `Identical`。
- 任一输入为 null → `IsValid=false`、`Error` 非空、不产生差异；不会抛异常。
- 比较可以作用于**解析得到的基准**（`Verified=false`）——这只说明“当前内容与这份文本声称的摘要不同/相同”，不提升基准的可信等级（§3 L2）。

## 7. 严格解析

`NtlmodIntegritySnapshot.TryParse(text, out snapshot, out failures, limits)` / `Parse(...)`：

| 规则 | 拒绝码 |
| --- | --- |
| 文本为 null / 非 JSON / 根不是对象 | `INT-SNAPSHOT-TEXT` |
| 文本 UTF-8 字节数 > `MaxSnapshotBytes` | `INT-SNAPSHOT-LIMIT` |
| 任意层级重复 JSON 键（`JsonText.DuplicateKeyPaths`） | `INT-SNAPSHOT-DUPLICATE-KEY` |
| 根缺字段 / 每项缺字段 | `INT-SNAPSHOT-FIELD-MISSING` |
| 根或每项出现白名单外字段 | `INT-SNAPSHOT-FIELD-UNKNOWN` |
| 字段类型错误（含长度不是整数、`files` 不是数组、`isManifest` 不是布尔、`sha256` 不是字符串） | `INT-SNAPSHOT-FIELD-TYPE` |
| `schemaVersion` 不是精确 `ntlmod-integrity/0.1-proposed` | `INT-SNAPSHOT-SCHEMA-VERSION` |
| `algorithm` 不是 `sha256` | `INT-SNAPSHOT-ALGORITHM` |
| `sha256` 不是 64 个小写十六进制字符 | `INT-SNAPSHOT-DIGEST` |
| `uncompressedLength` 为负 | `INT-SNAPSHOT-LENGTH` |
| 路径非法（空、绝对、盘符、UNC/反斜杠、`.`/`..` 段、空段、控制字符、Windows 保留字符/设备名、段尾空格或点、非规范形式） | `INT-SNAPSHOT-PATH` |
| `files[]` 未按规范化路径严格升序 | `INT-SNAPSHOT-ORDER` |
| 规范化路径重复 | `INT-SNAPSHOT-DUPLICATE-PATH` |
| 文件数 / 单项长度 / 总长度 / 路径长度超限 | `INT-SNAPSHOT-LIMIT` |

其他约定：

- **未知字段拒绝而不是忽略**：0.1-proposed 没有“扩展字段”策略；要保持前向兼容必须先升版本并重新评审。
- 空白与缩进不参与校验（语义等价文本可解析），但**输出**永远只有 §4.3 的一种规范形态；因此 `Parse(x).Snapshot.ToJson()` 是 `x` 的规范形，规范形的 round-trip 字节相同。
- 解析成功只证明“文本符合格式”，**不读取任何内容**；解析结果每条 `Verified=false`，快照对象 `Verified=false`。
- 路径复用清单/容器的词法规则（`NtlmodManifestPathRules.TryNormalize`）并要求结果与原文完全一致，因此不会把 `a\\b` 静默改写为 `a/b`。

## 8. 限额（`NtlmodIntegrityLimits`）

| 限额 | 默认值 | 适用位置 | 拒绝码 |
| --- | --- | --- | --- |
| `MaxFiles` | 4,096 | 快照/构建的文件条目数 | `INT-FILE-COUNT`（构建）/ `INT-SNAPSHOT-LIMIT`（解析） |
| `MaxEntryUncompressedBytes` | 64 MiB | 单条声明与实际解压字节数 | `INT-ENTRY-TOO-LARGE` / `INT-SNAPSHOT-LIMIT` |
| `MaxCompressedBytes` | 64 MiB | 单条压缩数据缓冲上限 | `INT-ENTRY-TOO-LARGE` |
| `MaxTotalUncompressedBytes` | 512 MiB | 全部条目实际/声明总量 | `INT-TOTAL-TOO-LARGE` / `INT-SNAPSHOT-LIMIT` |
| `MaxSnapshotBytes` | 8 MiB | 解析输入文本的 UTF-8 字节数 | `INT-SNAPSHOT-LIMIT` |
| `MaxPathLength` | 240 | 快照路径字符数 | `INT-SNAPSHOT-LIMIT` |

`NtlmodIntegrityLimits.FromContainer(containerLimits)` 把容器限额映射为完整性默认值；调用方可以传更小的值单独收紧（测试即如此）。完整性限额**独立于**容器限额：容器能打开不代表允许按同样上限做全量哈希。

所有内容读取都有显式上限；解压输出在 `ReadEntryData` 内部被逐块截断，不会因为声明尺寸很小而无限膨胀。

## 9. 失败码（`NtlmodIntegrityCodes`）

| 码 | 含义 |
| --- | --- |
| `INT-CONTAINER-UNUSABLE` | 容器未成功打开或存在 fatal 诊断 |
| `INT-NO-SOURCE` | 没有可读来源（空路径、结果无 `SourcePath`） |
| `INT-ENTRY-READ` | 读取异常（IO/流状态/其他未分类） |
| `INT-ENTRY-ENCRYPTED` | 条目加密（中央目录或本地头标记） |
| `INT-ENTRY-DATA-DESCRIPTOR` | 条目使用 data descriptor（bit 3） |
| `INT-UNSUPPORTED-METHOD` | 压缩方法不是 0/8，或 ZIP64 条目 |
| `INT-LOCAL-TRUNCATED` | 本地头/名称/数据区越界或截断 |
| `INT-LOCAL-SIGNATURE` | 本地头签名不是 `0x04034b50` |
| `INT-LOCAL-MISMATCH` | 本地头字段（名称/标志/方法/CRC/尺寸）、符号链接或尺寸溢出与中央目录不一致 |
| `INT-ENTRY-TOO-LARGE` | 单条声明/实际字节数超限 |
| `INT-TOTAL-TOO-LARGE` | 总字节数超限 |
| `INT-FILE-COUNT` | 文件条目数超限 |
| `INT-DUPLICATE-PATH` | 构建时规范化路径重复 |
| `INT-SIZE-MISMATCH` | 实际长度与声明不一致 |
| `INT-CRC-MISMATCH` | 内容 CRC-32 与声明不一致 |
| `INT-SNAPSHOT-*` | 解析侧：`TEXT` / `LIMIT` / `FIELD-MISSING` / `FIELD-UNKNOWN` / `FIELD-TYPE` / `DUPLICATE-KEY` / `SCHEMA-VERSION` / `ALGORITHM` / `DIGEST` / `PATH` / `LENGTH` / `ORDER` / `DUPLICATE-PATH` |

## 10. 承载方案对比（全部 Proposed，未选定）

本原型**不**把快照写进容器、**不**新增 Manifest 字段、**不**占用任何 entry 名；承载方式是未决项（§14 I-01）。三种候选：

### 方案 A：Manifest 内嵌字段（`ntlmod.json` 内新增对象）

| 维度 | 评估 |
| --- | --- |
| 兼容性 | 差。旧 schema（已知字段集之外的 `additionalProperties` 处理）会把它判为未知字段；旧读取器按 NTLMOD_MANIFEST §7 保留未知字段但仍会告警。需要升 `manifestVersion` 或扩 schema，属于**正式契约变更** |
| 篡改模型 | 摘要与被摘要内容同处一个（不受保护的）容器；同时改两者即可自洽。清单自身摘要无法自引用（需排除清单或使用固定点），语义复杂 |
| 部署成本 | 中。打包器要在写完内容后回填清单；清单大小随文件数线性增长 |
| 版本演进 | 与清单版本轴强耦合；任何摘要算法/字段调整都会推动 `manifestVersion` 演进 |

### 方案 B：容器内完整性清单 entry（如根下某保留文件名）

| 维度 | 评估 |
| --- | --- |
| 兼容性 | 差。需要**新增正式保留 entry 名**，与“不得新增正式保留名”的红线冲突；旧读取器会把它当普通资源（`CONT-INDEX-UNDECLARED` 之类的告警） |
| 篡改模型 | 同 A：同一容器内自洽即可伪造；且该 entry 自身也需被摘要覆盖（自引用） |
| 部署成本 | 低-中。打包器多写一个 entry；读取器需识别该名字 |
| 版本演进 | 需要定义 entry 名保留规则、内容格式版本与“缺失/损坏”语义，牵动容器契约 |

### 方案 C：Detached sidecar（独立文件/独立信道，容器外）

| 维度 | 评估 |
| --- | --- |
| 兼容性 | **最好**。容器字节完全不变；旧读取器零感知；不新增字段/保留名/版本语义。缺失 sidecar 不影响读取 |
| 篡改模型 | 摘要与内容**分离**：单独改容器不再自洽（这是优点），但攻击者仍可同时替换两者——除非 sidecar 经**独立可信信道**（签名、HTTPS、包管理器元数据）分发。**没有 L3/L4 时 sidecar 不比 A/B 更强** |
| 部署成本 | 低。打包器额外产出一个文件；分发/安装需要决定 sidecar 与容器的绑定关系（文件名、目录、清单引用） |
| 版本演进 | 独立版本轴（`ntlmod-integrity/0.1-proposed`），升级不影响容器/清单版本；可独立废弃 |

**本原型的取向**：数据模型按方案 C 设计（快照是独立文档，容器不变），但**不规定**文件命名、存放位置或分发方式——这些是未决项。方案 A/B 都不被采纳，也不被排除；任何采纳都需要新契约修订与兼容性评审。

## 11. 安全边界与已知限制

1. **摘要不是签名**：SHA-256 相同只说明字节相同；不证明发布者、不证明善意、不证明“官方”。
2. **快照缺失 ≠ 损坏**：容器没有配套快照、快照解析失败、快照与容器不匹配，都只说明“无法建立 L1/L2 结论”，不能自动判定容器恶意或损坏；反之亦然（匹配也不证明安全）。
3. **本地攻击者**可同时替换容器与快照；本层不防。需要 L3/L4 才能对抗。
4. **回滚**：旧容器 + 旧快照仍然自洽；本层不提供单调版本/新鲜度（无时间戳、无计数器）。
5. **哈希算法**：只实现 SHA-256；`algorithm` 其他值拒绝，不做“尽力而为”。SHA-256 的碰撞抗性不等同于签名抗否认。
6. **内存**：单条内容整体读入内存（上限 `MaxEntryUncompressedBytes`，默认 64 MiB）；总量上限 512 MiB，但内存峰值取决于最大单条与实际读取顺序。
7. **内容范围**：只覆盖容器内文件条目；容器外的伴生文件、安装后的落盘结果、游戏运行时行为都不在范围内。
8. **清单声明**：`resources[]` 与真实条目是否一致不在本层；声明缺失资源不会让快照失败，也不会被快照“补出来”。
9. **路径**：只做词法规范化与比较，不解析文件系统、不处理重解析点/ADS/短文件名。
10. **未接生产链**：无 CLI/GUI 调用点；未在真实 Steam/游戏环境或真实 Mod 上验证；测试全部为合成 ZIP fixture。

## 12. 与既有契约的关系

| 契约 | 关系 |
| --- | --- |
| `NTLMOD_CONTAINER.md` | 容器布局与版本语义；本契约不修改，只在已成功打开的容器上做内容哈希 |
| `NTLMOD_READER.md` | 只读读取器/资源索引；本契约复用 `Open` 与 `ReadEntryData`，并额外自包含校验本地头 |
| `NTLMOD_MANIFEST.md` | 清单 v2；本契约不新增字段、不解释 `resources[]`；清单条目只是普通文件（标记 `isManifest`） |
| `PROJECT_MODEL.md` | 项目级路径安全；本契约的快照路径规则**不能**替代它 |
| Task140 后续 | L3/L4（签名、发布者认证、分发可信）明确未实现，需另立契约 |

## 13. 测试证据

`tools/ntlmod-integrity-test.ps1`（临时 net9.0 console 工程，链接真实 builder 源文件；fixture 全部在 `%TEMP%` 内生成）：

| 组 | 覆盖 |
| --- | --- |
| `build/*` | 完整快照、条目数、每项 `Verified`、`isManifest` 标记、SHA-256 值、deflate 长度、总量、输入不变、不产生文件、JSON 头/LF/无 BOM/无时间戳/无绝对路径、字段值、两次构建与两次序列化字节相同、条目顺序无关（反转 `Entries` 仍同字节）、目录条目排除、排序确定性、清单声明缺失不影响且不臆造、未声明条目仍被纳入 |
| `failure/*` | payload 翻转（容器仍可打开，但内容 CRC 失败）、本地头方法/CRC 字段/尺寸不一致、签名错、越界、不支持压缩方法（容器层与完整性层双重拒绝） |
| `limits/*` | 单项、总量、文件数超限 |
| `invalid/*` | 非 ZIP、截断、null 容器、空路径 → 不产生快照 |
| `verified/*` | 部分失败时快照不发布、`Entries` 只含已读条目、`ToJson()` 为 null |
| `compare/*` | 相同、摘要不一致、长度不一致、额外、缺失、仅大小写重命名（记入 `CaseOnlyPaths`）、四类组合与顺序、null 输入、解析得到的基准 |
| `parse/*` | 规范文本 round-trip、紧凑输入归一化、空 `files`、缺失/未知字段（根与项）、重复 JSON 键、版本/算法/摘要/负数/类型/根类型/非 JSON、8 类非法路径、乱序、重复路径、5 类限额、解析结果 `Verified=false`、被篡改摘要仅作文本接受但不提升验证状态 |

实测（P3-R4，本 worktree）：`RESULT: OK checks=122 failures=0`，退出码 0。合成 fixture 不代表真实 Mod。

## 14. 未决事项

| ID | 事项 | 建议 | 阻塞 |
| --- | --- | --- | --- |
| I-01 | 快照承载方式（A 内嵌 / B 容器 entry / C sidecar） | 倾向 C（容器零改动），但需先定义分发信道与绑定关系 | 生产接入 |
| I-02 | 快照文件命名与存放位置 | 需与安装器/包管理器统一 | 生产接入 |
| I-03 | 快照是否覆盖清单自身 | 当前覆盖（字节完整优先）；若未来需要“清单可独立更新”需重新评审 | 否 |
| I-04 | 是否支持多算法（sha512/blake3）与算法迁移 | 先保持单算法拒绝；迁移需版本升级规则 | 否 |
| I-05 | L3/L4（签名、发布者认证、透明日志） | 独立契约与密钥管理设计 | 生产接入 |
| I-06 | 大文件的分块流式摘要（避免整条读入内存） | 需要与限额/进度/取消模型一起设计 | 否 |
| I-07 | 完整性是否纳入资源索引（`NtlmodResourceIndex`） | 需先定 Task140 语义与性能预算 | 否 |
| I-08 | 快照与容器绑定（防调包：快照 A + 容器 B） | 需要容器级稳定标识（如清单 id+version+容器摘要）；当前不绑定 | 生产接入 |

## 15. 变更记录

| 版本 | 日期 | 变更 |
| --- | --- | --- |
| 0.1.0-proposed | 2026-12-10 | P3-R4 Task140 初稿：SHA-256 快照（构建/规范序列化/严格解析/四类比较）、四种信任层级、三种承载方案对比、122 项测试 |
