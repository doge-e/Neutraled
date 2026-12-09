# NTLMOD 只读容器读取器与资源索引契约（实验性原型）

- **状态**：Proposed — Experimental — Not Approved — Not Frozen
- **契约版本**：`ntlmod-reader/0.1.0-proposed`
- **基线**：`05b1f93`（P3-R1）+ P3-R2 增量（Task139）
- **实现落点**：`builder/NtlmodContainer.cs`、`builder/NtlmodResourceIndex.cs`
- **测试落点**：`tools/ntlmod-reader-test.ps1`（100 项）、`tools/ntlmod-manifest-test.ps1`（254 项）、`tools/ntlmod-container-test.ps1`（22 项）
- **依赖契约**：`docs/contracts/NTLMOD_CONTAINER.md`（容器布局，0.1.0-proposed）、`docs/contracts/NTLMOD_MANIFEST.md`（清单 v2，0.1.0-proposed）
- **关联任务**：Task136（容器原型）、Task137/138（Manifest v2 与 Schema）、Task139（资源索引与只读读取器）

> 本契约描述的是**实验性原型**：只读、不落盘、不解压到磁盘、不接入生产 CLI/GUI/部署链，也未经真实游戏验证。任何生产接入都必须另立任务并重新评审本契约。

## 1. 范围与非目标

### 1.1 范围

1. 以只读方式打开单个 `.ntlmod`（ZIP）文件或可寻址流。
2. 解析 ZIP 中央目录，暴露条目元数据（名称、类型、压缩方式、加密、符号链接、声明尺寸、CRC-32、本地头偏移）。
3. 对条目名称与 ZIP 元数据执行安全校验，fail-closed 地给出稳定诊断码与进程退出码。
4. 复用 Task137/138 的 Manifest v2 读取器/Schema/语义层，读取根清单并映射为容器级诊断。
5. 从一次成功的容器读取重建**可确定性序列化**的资源索引。

### 1.2 非目标

1. 不解压任何条目到磁盘，不创建临时文件，不写回容器。
2. 不执行、加载、反序列化条目内容（清单除外）。
3. 不验证数字签名、发布者身份或内容哈希链（Task140 范围）。
4. 不提供 CLI 子命令、GUI 入口或部署链集成；原型仅为库级 API 加脚本测试。
5. 不实现 ZIP64、加密条目、多卷/分卷、符号链接、可执行权限位语义。
6. 不把索引结果写入项目或缓存目录；索引仅为内存对象与文本序列化。

## 2. 术语

| 术语 | 含义 |
| --- | --- |
| 容器 | 单个 ZIP 文件（`.ntlmod`），本契约的唯一输入单位 |
| EOCD | End of Central Directory，ZIP 尾部记录 |
| 中央目录 | ZIP 条目元数据表；读取器只信任该表，不使用本地头枚举 |
| 条目 | 中央目录中的一项，文件或目录 |
| 归一化路径 | 条目原始名经分隔符统一、去尾部 `/`、ASCII 小写化后的形式 |
| 根清单 | 容器根目录的 `ntlmod.json`（v2）；根 `mod.json` 仅为 legacy 只读兼容 |
| 声明（declared） | 清单 `resources[]` 中列出的路径 |
| 索引 | 由容器结果重建的资源记录集合，可序列化为文本 |

## 3. 打开与解析流程

读取器按固定顺序执行，任一步 fatal 即停止并返回结果（`Opened=false` 或已读到的部分条目）：

1. **输入**：路径为空/空白 → `CONT-NOT-FILE`；文件不存在 → `CONT-NOT-FILE`；打开失败（权限/占用）→ `CONT-UNREADABLE`。
2. **打开**：`FileStream(Open, Read, FileShare.Read)`，不写入、不加写锁。流输入要求可读且可寻址，否则 `CONT-UNREADABLE`。
3. **长度**：文件短于 EOCD 最小长度（22 字节）→ `CONT-NOT-ZIP`。
4. **EOCD 扫描**：从尾部向前搜索签名，最多回退 65,557 字节（ZIP 注释上限）；找不到 → `CONT-NOT-ZIP`；读取异常 → `CONT-UNREADABLE`。
5. **ZIP64**：EOCD 的条目数/目录尺寸/偏移出现 `0xFFFF`/`0xFFFFFFFF` 哨兵或存在 ZIP64 结束记录 → fatal `CONT-ZIP64-UNSUPPORTED`（显式拒绝，不做降级猜测）。
6. **多卷**：EOCD 声明的本卷条目数与总条目数不一致 → fatal `CONT-CENTRAL-MISMATCH`。
7. **目录尺寸上限**：大于 `MaxCentralDirectoryBytes`（64 MiB）→ fatal `CONT-CENTRAL-MISMATCH`。
8. **目录范围**：`cdOffset + cdSize > fileLength` 或负值 → fatal `CONT-TRUNCATED`。
9. **空容器**：`cdSize == 0 && totalEntries == 0` → fatal `CONT-MANIFEST-MISSING`（"container has no entries and no root manifest"）。
10. **读取中央目录**：按声明尺寸一次性读入内存；截断 → `CONT-TRUNCATED`；签名不符 → `CONT-CENTRAL-MISMATCH`；条目头截断 → `CONT-TRUNCATED`。
11. **名称解码**：严格 UTF-8；非法字节 → fatal `CONT-NAME-ENCODING` 并停止解析。
12. **ZIP64 extra**：条目 extra 中出现 `0x0001` → fatal `CONT-ZIP64-UNSUPPORTED`。
13. **目录尾部**：解析结束后仍有剩余字节 → fatal `CONT-CENTRAL-MISMATCH`；解析条目数与 EOCD 声明不一致 → fatal `CONT-ENTRY-COUNT`。
14. **条目校验**：见 §5；任一 fatal 后停止。
15. **重复/大小写冲突**：见 §5.3。
16. **本地头校验**：逐条目读取固定 30 字节头，校验签名、名称长度/内容、压缩方式、加密位、CRC、压缩/未压缩尺寸与中央目录一致；不一致 → fatal `CONT-CENTRAL-MISMATCH`（名称非法 UTF-8 → `CONT-NAME-ENCODING`）。
17. **清单定位与读取**：见 §6。
18. **结果**：计算退出码（§7）并返回 `NtlmodContainerResult`。

> 第 16 步只校验本地头字段，不读取条目数据；CRC 与尺寸的内容级校验只发生在 `ReadEntryData`（§8）。

## 4. 限额

| 限额 | 默认值 | 适用位置 | 超限诊断 |
| --- | --- | --- | --- |
| `MaxEntries` | 4,096 | 条目总数 | `CONT-ENTRY-COUNT` |
| `MaxEntryUncompressedBytes` | 64 MiB | 单条目声明未压缩尺寸 | `CONT-ENTRY-SIZE` |
| `MaxTotalUncompressedBytes` | 512 MiB | 全部条目声明未压缩尺寸之和 | `CONT-TOTAL-SIZE` |
| `MaxCompressionRatio` | 100.0 | 单条目（声明未压缩 ≥ `RatioMinBytes` 时） | `CONT-RATIO` |
| `RatioMinBytes` | 64 KiB | 压缩比检查的启用阈值 | — |
| `MaxManifestBytes` | 1 MiB | 清单条目声明尺寸与读取上限 | `CONT-MANIFEST-SIZE` |
| `MaxEntryPathLength` | 240 | 条目路径字符数 | `CONT-NAME-TOO-LONG` |
| `MaxPathSegments` | 32 | 条目路径段数 | `CONT-NAME-SEGMENTS` |
| `MaxCentralDirectoryBytes` | 64 MiB | 中央目录声明尺寸 | `CONT-CENTRAL-MISMATCH` |

所有限额都只依据**声明值**判断，不实际解压，因此不是 ZIP 炸弹防护的替代品；真正读取条目内容必须经 `ReadEntryData` 的显式 `maxBytes` 上限。

## 5. 条目校验矩阵

### 5.1 名称规则（每条独立诊断，均为 fatal）

| 规则 | 诊断码 |
| --- | --- |
| 名称为空 | `CONT-NAME-EMPTY` |
| 长度 > `MaxEntryPathLength` | `CONT-NAME-TOO-LONG` |
| 含反斜杠 | `CONT-NAME-BACKSLASH` |
| 含 `..` 段 | `CONT-NAME-TRAVERSAL` |
| 以 `//` 开头的 UNC 形态 | `CONT-NAME-UNC` |
| 以 `/` 开头（绝对路径） | `CONT-NAME-ABSOLUTE` |
| 盘符形态（`X:`/`X:/`） | `CONT-NAME-DRIVE` |
| 含控制字符（含 DEL） | `CONT-NAME-CONTROL` |
| 段数 > `MaxPathSegments` | `CONT-NAME-SEGMENTS` |
| 含空段（连续分隔符） | `CONT-NAME-EMPTY-SEGMENT` |
| 含 `.` 段 | `CONT-NAME-DOT-SEGMENT` |
| 任一段以空格结尾 | `CONT-NAME-TRAILING-SPACE` |
| 任一段以点结尾 | `CONT-NAME-TRAILING-DOT` |
| 任一段为 Windows 保留设备名（去扩展名后 CON/PRN/AUX/NUL/COM1-9/LPT1-9） | `CONT-NAME-DEVICE` |
| 名称非法 UTF-8 | `CONT-NAME-ENCODING` |

### 5.2 元数据规则（fatal）

| 规则 | 诊断码 |
| --- | --- |
| 目录条目声明非零数据 | `CONT-DIR-NONEMPTY` |
| 压缩方式不是 0（store）或 8（deflate） | `CONT-ENTRY-METHOD` |
| 通用标志位含加密位 | `CONT-ENTRY-ENCRYPTED` |
| Unix 模式位为符号链接（`0xA000`） | `CONT-ENTRY-SYMLINK` |
| 单条目声明尺寸超限 | `CONT-ENTRY-SIZE` |
| 总声明尺寸超限 | `CONT-TOTAL-SIZE` |
| 压缩比超限，或声明未压缩 > 0 而压缩为 0 | `CONT-RATIO` |

目录判定：名称以 `/` 结尾**或**外部属性 `0x10` 位为真。目录条目一律视为目录，不读取数据。

### 5.3 重复与大小写冲突

- 归一化：去掉尾部 `/`，其余字符按不变区域性 ASCII 小写化；不做 Unicode 归一化。
- **完全相同**的原始名称出现两次 → `CONT-DUP-PATH`（fatal）。
- 归一化后相同但原始字节不同（大小写变体）→ `CONT-CASE-COLLISION`（fatal）。
- 两者互相独立；一个条目可同时触发两条。

> `CONT-CASE-COLLISION` 在 0.1.0 早期实现中因归一化先于比较而不可达，P3-R2 已修复并新增可达性回归用例（`reader/case-collision-detected`）。

### 5.4 保留码（已定义但本版本不产生）

`CONT-DIR-MARKER`、`CONT-MANIFEST-PRIORITY`、`CONT-LIMIT-EXCEEDED`。它们为后续 Task（目录标记一致性、根清单优先级扩展、通用限额汇总）预留，调用者不得依赖其出现。

## 6. 清单集成（复用 Task137/138）

1. **定位**：仅接受根目录精确名 `ntlmod.json`（区分大小写比较原始名）。根目录存在大小写变体（如 `NTLMOD.JSON`）→ warning `CONT-MANIFEST-CASE` 并采用该条目；根目录存在多个清单候选（含大小写变体）→ fatal `CONT-MANIFEST-DUPLICATE`；仅存在嵌套（非根）的 `ntlmod.json` → fatal `CONT-MANIFEST-NOT-ROOT`。
2. **legacy**：无 v2 清单但根目录有精确 `mod.json` → warning `CONT-LEGACY-MODJSON`，`ManifestIsLegacy=true`，`Manifest=null`，不算失败（只读兼容模式）。
3. **缺失**：既无 v2 清单也无 legacy 清单 → fatal `CONT-MANIFEST-MISSING`。
4. **读取**：清单声明尺寸超限 → fatal `CONT-MANIFEST-SIZE`；读取失败 → fatal `CONT-MANIFEST-READ`；其余失败按清单层退出码映射。
5. **映射**：清单读取器返回非零退出码时，容器一律追加 fatal，且区分两类来源：
   - 版本层失败（`ntlmod-manifest-version-missing`、`-version-unsupported`、`manifestVersion` 类型错误）→ `CONT-MANIFEST-VERSION`；
   - 其余（文本/schema/语义）→ `CONT-MANIFEST-JSON`。
6. **不降级**：manifest 的 schema 失败在清单层是 fatal（exit 3），容器层同样 fatal；容器层不把任何清单错误降级为 warning，也不修改清单字节。
7. **版本轴**：只接受 `manifestVersion` 为整数 `2`；不读取、不校验 `containerVersion`（见 NTLMOD_CONTAINER D-11）。

## 7. 结果与退出码

`NtlmodContainerResult.ExitCode`：

| 退出码 | 含义 |
| --- | --- |
| `0` | 无 fatal 诊断；容器可读，清单（如有）通过 |
| `2` | 存在非 fatal 的 error 级诊断（当前实现不产生；保留语义） |
| `3` | 存在至少一条 fatal 诊断（打开失败、结构非法、条目非法、清单非法或缺失） |

诊断级别：`Info` / `Warning` / `Error`；`Fatal=true` 的 Error 决定退出码 3。warning 不改变退出码。

## 8. 条目数据读取（可选 API）

`ReadEntryData(stream, entry, maxBytes, out error)`：

- 拒绝目录、加密条目、非 0/8 压缩方式、`UncompressedLength > maxBytes`。
- 以本地头计算数据偏移，用有界子流读取，校验声明尺寸与 CRC-32；不一致 → 返回 null 与错误文本。
- 只读：不写流、不落盘；调用者负责流生命周期。
- CRC-32 是 ZIP 完整性校验，不是密码学证明（Task140）。

## 9. 资源索引（`NtlmodResourceIndex`）

### 9.1 构建

`NtlmodResourceIndex.Build(NtlmodContainerResult?)`：`null`、`Opened=false` 或容器含 fatal → `IsUsable=false`，仍保留已解析条目记录，但调用者不得据此部署。

### 9.2 记录

每条记录包含：原始路径、归一化路径、类型（文件/目录）、压缩方式、压缩/未压缩声明尺寸、CRC-32、是否清单、是否被清单声明、声明路径与类型、内容是否验证。排序：归一化路径（Ordinal），再原始路径（Ordinal），与容器条目顺序无关（确定性）。

### 9.3 声明匹配

- 清单 `resources[].path` 与条目归一化路径比较；大小写不同但归一化相同 → `CONT-INDEX-DECLARED-CASE`（warning）。
- 清单声明但容器缺失 → `CONT-INDEX-DECLARED-MISSING`（error，索引记录为 Rejected）。
- 容器存在但清单未声明 → `CONT-INDEX-UNDECLARED`（info）。
- 清单条目自身 → `CONT-INDEX-MANIFEST-ENTRY`（info），`ContentVerified` 仅在清单读取成功时为 true。
- 目录条目不参与内容验证；非清单条目 `ContentVerified=false`（未读取数据）。

### 9.4 文本序列化

`ToText()` 输出（LF 结尾）：

```
index-format: ntlmod-resource-index/0.1-proposed
container: <file name only>
container-exit: 0|2|3
records: <count>
<normalized>\t<raw>\t<file|dir>\t<method>\t<compressed>\t<uncompressed>\t<crc32>\t<manifest>\t<declared>\t<status>
diag: <code>\t<path>\t<message>
```

- `container` 只输出文件名，不输出绝对路径（避免泄漏本机目录结构）。
- 文本格式不稳定：0.1.0-proposed 仅供测试与人工检查，不构成跨版本兼容承诺。

## 10. 安全边界与已知限制

1. **不解压**：所有限额基于声明值；真实内容读取必须显式传入 `maxBytes`。
2. **不落盘**：读取器不写文件、不建临时目录、不改容器字节。
3. **不作为路径安全实现**：条目名校验只判断 ZIP 内名称形态，不等于文件系统落地检查；任何解压/部署实现必须另做真实路径与重解析点检查（见 PROJECT_MODEL §6）。
4. **符号链接**：只从外部属性 Unix 模式判定；不跟随、不解析目标。
5. **ZIP64**：显式拒绝而非截断处理。
6. **本地头与中央目录**：仅校验一致性，不枚举本地头发现隐藏条目；隐藏数据会因中央目录尾部剩余字节或尺寸不符被发现（部分情形）。
7. **不检测 ZIP 注释中的伪造内容**、不检测 NTFS 备用数据流、不做防病毒扫描。
8. **大小写**：归一化使用不变区域性小写，非 Unicode 完整大小写折叠。
9. **未接生产链**：无 CLI/GUI 调用点；未在真实游戏或真实 Mod 上验证。

## 11. 与既有契约的关系

| 契约 | 关系 |
| --- | --- |
| `NTLMOD_CONTAINER.md` | 定义容器布局、清单优先级、限额语义；本契约是其只读读取器实现语义 |
| `NTLMOD_MANIFEST.md` | 定义 `ntlmod.json` v2 五层校验与诊断码；本契约复用其读取器并按 §6.5 映射 |
| `PROJECT_MODEL.md` | 项目级路径安全；本契约的条目名称校验**不能**替代它 |
| Task140（计划） | 数字签名/内容完整性；本契约不涉及 |

## 12. 测试证据

| 脚本 | 覆盖 | 结果 |
| --- | --- | --- |
| `tools/ntlmod-reader-test.ps1` | 100 项：打开/版本轴/清单映射/路径矩阵 15 例/大小写冲突/限额/损坏/索引 20 例 | `RESULT: OK checks=100 failures=0`，exit 0 |
| `tools/ntlmod-manifest-test.ps1` | 254 项：Schema 元校验、21 fixtures、文本/字节边界、writer 确定性、SemVer 任意精度、路径规则 | `RESULT: OK checks=254 failures=0`，exit 0 |
| `tools/ntlmod-container-test.ps1` | 22 项：只读中央目录原型（R1 遗留） | `RESULT: OK checks=22 failures=0`，exit 0 |

均为合成 ZIP fixture（脚本内构造），**不是**真实 Steam/游戏环境测试。

## 13. 未决事项

| ID | 事项 | 建议 | 阻塞 |
| --- | --- | --- | --- |
| R-01 | 是否将读取器接入 CLI（如 `ntl pack --inspect`） | 先完成 Task140 与真实 Mod 验证 | 生产接入 |
| R-02 | 索引文本格式是否稳定化 | 稳定化需版本字段与兼容规则 | 生产接入 |
| R-03 | `CONT-CASE-COLLISION` 与 `CONT-DUP-PATH` 是否合并为一条诊断 | 建议保留两条（语义不同） | 否 |
| R-04 | 目录标记一致性（`CONT-DIR-MARKER`）实现 | 需先确认 ZIP 生产者矩阵 | 否 |
| R-05 | 签名/摘要验证 | Task140 | 生产接入 |
| R-06 | 是否支持 ZIP64 | 需真实大 Mod 证据 | 否 |
| R-07 | `ReadEntryData` 是否暴露到公共 API | 需确认调用方与配额策略 | 否 |
| R-08 | 索引是否包含内容哈希（SHA-256） | 与 Task140 一并设计 | 生产接入 |

## 14. 变更记录

| 版本 | 日期 | 变更 |
| --- | --- | --- |
| 0.1.0-proposed | 2026-12-09 | P3-R2 Task139 初稿：只读读取器、清单映射、资源索引、100 项测试 |
