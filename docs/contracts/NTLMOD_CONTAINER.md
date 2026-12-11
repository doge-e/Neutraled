# NTLMOD 容器契约（草案）

| 字段 | 值 |
|---|---|
| 文档 ID | P3-R1 契约候选：NTLMOD 容器（Task136） |
| 状态 | **Proposed — Not Approved — Not Frozen** |
| 契约版本 | ntlmod-container/0.1-proposed |
| 基线 commit | f211f4e43bf001424ef52f4d1f15d25d99ffa683（分支 task/p3-r1-ntlmod-manifest-schema） |
| 依赖 | P2 docs/contracts/PROJECT_MODEL.md（路径、诊断码、退出码）、docs/contracts/RESOURCE_IDENTITY.md（资源身份）；Task137/138 Manifest 契约（工作区并行产物，未冻结，见 §1.4） |
| 原型 | tools/ntlmod-container-test.ps1（Windows PowerShell 5.1，本轮实际运行） |
| 效力 | 设计草案。不构成批准、冻结或实现授权；在 Owner 书面批准并去掉 -proposed 之前没有约束力。 |

> 本文件不写生产 C#、不修改 csproj、不触碰游戏文件与用户 Mods。所有阈值、文件名与映射均为 Proposed，不是已冻结事实。

## 1. 范围、现状与事实基线

> 状态：Proposed — Not Approved — Not Frozen

### 1.1 本契约定义什么

1. `.ntlmod` 的**物理容器格式**候选、推荐方案与不采用方案的理由。
2. **Manifest 的位置与读取顺序**：根 manifest 固定文件名、旧清单共存与优先级、缺失与重复处理、禁止依赖 ZIP entry 顺序。
3. **资源文件组织与 entry 路径规则**：相对路径、分隔符、大小写、绝对路径与盘符与 UNC、点段、尾随分隔符、重复路径、大小写冲突、元数据与内容边界。
4. **版本轴**：`manifestVersion`（整数，本轮支持 `2`）标识清单契约版本；独立的 `containerVersion` 字段列入 D-11 未决，本轮不进入机读契约、不写入、不读取；未知版本拒绝策略；未知字段 read + preserve。
5. **压缩策略与资源限额**：文件数、单文件解压大小、总解压大小、压缩比、清单大小、路径长度。
6. **威胁模型与 fail-closed 规则**：zip slip、重解析点、重复路径、大小写冲突、ZIP bomb、中央目录伪造、部分损坏、CRC 失败、覆盖用户文件、TOCTOU。
7. **读取失败与部分损坏语义**及与 P2 一致的退出码建议（0 / 2 / 3）。
8. **Task139–142 的稳定候选接口依赖**：只写输入输出契约，不实现。
9. **未决决策 D-01..D-11** 与建议批准措辞。

### 1.2 本契约不定义什么（非目标）

| 不做 | 归属 |
|---|---|
| ntlmod.json 的完整字段语义、兼容范围、可选依赖、冲突声明 | Task137 / Task138（Manifest 契约，工作区并行产物未冻结） |
| 资源索引的构建算法与缓存布局 | Task139 |
| 签名、摘要清单、防篡改的密码学实现 | Task140 |
| v1 目录/manifest 到 v2 的迁移流程与写回 | Task141 |
| 生产打包/解包实现、CLI 入口、部署事务 | Task142 |
| 游戏文件、data.win、存档、用户 Mods 的任何写入 | 永久非目标 |
| 运行时加载器如何消费资源 | Phase 3+，不在本轮 |

### 1.3 现状（已核实的仓库事实）

| 位置 | 事实 | 与本契约相关的缺陷 |
|---|---|---|
| builder/Program.cs:2593-2634 | `Pack()` 定位章节目录后调用 `ZipFile.CreateFromDirectory(modDir, outFile, CompressionLevel.Optimal, false)` | 不注入 manifest、无确定性排序、无任何校验、entry 顺序依赖文件系统 |
| builder/Mods.cs:500-533 | `ScanMods` 遍历 mods 树下 `*.ntlmod`，逐个调用 `UnpackIfNeeded`，失败只记日志 | 单个坏包不阻断，错误不可诊断；chapter 由文件名/目录名猜测 |
| builder/Mods.cs:589-606 | `UnpackIfNeeded` 先 `Directory.Delete(target,true)`，再 `ZipFile.ExtractToDirectory(..., overwrite:true)` | 无 entry 数/大小/路径/大小写/重解析点校验；先删后解，失败会留下半包；stamp 只含 size + mtime |
| builder/Mods.cs:303-361 | `ModEntry` 为 Kristal 风格字段集合 | 无 manifestVersion、无兼容范围、无可选依赖、无冲突声明 |
| builder/ModScanner.cs:24-84 | 目录布局唯一扫描规则（三种 leaf 布局） | 容器解包后必须落成该布局，契约需规定 manifest 与 leaf 的关系 |
| builder/PackageRouter.cs:104-176 | `ProbeFile` / `TryProbeZip` 用 `ZipFile.OpenRead` 只读探测 | 仅探测类型，不做安全校验 |
| builder/ModInstall.cs:39-120 | 解包到 `%TEMP%/ntl-install-<8hex>` 后按 mod.json 推导 leaf | 任意层级 mod.json、无路径校验、无限额 |
| builder/ModdingImport.cs:191 | `ZipFile.ExtractToDirectory(input, temp, true)` | 直接信任外部 zip |

**结论**：现有 `.ntlmod` 只是“把目录压成 zip”，安全边界为零；Task136 的容器契约必须先于 Task139–142 落地。

### 1.4 事实基线与已知偏差（必须显式记录）

1. 任务书称 Task137/138 已交付 `docs/contracts/NTLMOD_MANIFEST.md` 与 `builder/NtlmodManifest*.cs`。起草时 `git log --all` 未见相关提交；截至本轮收尾，工作区已出现**未跟踪**的 `builder/NtlmodManifest.cs`、`builder/NtlmodManifestValidation.cs`、`builder/NtlmodVersion.cs`、`docs/contracts/schemas/ntlmod-manifest.schema.json` 与 `tools/ntlmod-manifest-test.ps1`（并行 Task137/138 产物，未提交、未冻结），但 `docs/contracts/NTLMOD_MANIFEST.md` 仍不存在。因此本文仍只把 Manifest 当作**候选依赖**，不引用未落定的字段/类型，也不宣称其已批准。
2. `PROJECT_MODEL.md` §6.3 写“文本级拒绝任何包含连续两个点的文本”，但 `builder/ProjectPathValidation.cs:415` 只检查段等于 `..`（段级），`ProjectPathValidation.cs:397` 只做 Trim 与控制字符检查。容器 entry 规则必须二选一；本文推荐**文本级**（更严），并在 §5.3 标注与现有实现的差异。
3. 任务书给出的行号与实测略有偏移（`Pack()` 方法体 2593-2634、签名在 2594；`Mods.cs` 总行数大于 606）。引用时以文件实际内容为准。

## 2. 术语与两级版本模型

> 状态：Proposed — Not Approved — Not Frozen

| 术语 | 定义 |
|---|---|
| 容器（container） | 单个 `.ntlmod` 文件的物理载体；本轮推荐 ZIP。 |
| entry | ZIP 中央目录中的一条记录，含 name、压缩/解压大小、CRC、method、offset。 |
| entry path | entry 的 name，UTF-8，逻辑分隔符固定为 `/`。 |
| 规范化 entry 路径 | 未做文件系统解析的词法形式：`/` 分隔、无空段、无 `.`/`..`、无盘符、无前导/尾随分隔符。 |
| 根 manifest | 容器根部的 `ntlmod.json`（v2）。 |
| 旧清单 | 容器根部的 `mod.json`（v1 / Kristal 兼容）。 |
| payload | 除根 manifest 外的全部 entry；其中可含资源、代码、房间等。 |
| 目录 entry | name 以 `/` 结尾、解压大小为 0 的 entry。 |
| 逻辑解包 | 只读中央目录与逐 entry 流式计数，不落盘。 |

**两级版本必须正交**，任何实现不得用一个字段同时表达两者：

| 版本轴 | 载体 | 值形态 | 语义 | 未知时（Proposed） |
|---|---|---|---|---|
| containerVersion | 根 manifest 的可选整数字段（D-11 未决） | 正整数 | 物理布局、entry 规则、限额、压缩算法集合 | 本轮不写入、不读取、不校验；启用时缺失按 `1`，大于支持值 fatal |
| manifestVersion | 根 manifest 的整数字段 | 当前支持 `2` | 清单字段集合与语义 | 缺失或大于支持值：整包拒绝（fatal）；本轮无次版本/补丁协商 |
| 旧清单版本 | 无字段；由“只有 mod.json”推断 | — | v1 兼容读取 | 不参与 v2 决策 |

## 3. 容器实现方案比较

> 状态：Proposed — Not Approved — Not Frozen

### 3.1 候选方案

- **方案 A（推荐）**：单个 ZIP，根固定 `ntlmod.json`，payload 与清单同包；签名/摘要作为独立旁路文件（分发时并排存放），不塞进同一个 ZIP。
- **方案 B**：ZIP + 独立 index（例如 `ntlmod.index.json` 重复列出 entry 与摘要），或分卷（`payload.zip` + `manifest.json` sidecar，外层再包一层）。
- **方案 C**：目录式 `.ntlmod/`（目录即容器），分发时可选外层 zip；读取端直接按目录访问。
- **方案 D**：tar + zstd（或 zip 外层再套 zstd），追求更高压缩率与单遍流式。

### 3.2 逐项比较

| 维度 | A 单 ZIP + 根 manifest | B ZIP + 独立 index / 分卷 | C 目录式 | D tar + zstd |
|---|---|---|---|---|
| 物理格式 | ZIP（deflate/store），单文件 | ZIP + 额外 JSON；分卷则多文件/外层包 | 目录树 | tar 流 + zstd 帧 |
| 可流式读取 | 中央目录在尾部，需先取 EOCD；payload 可按 entry 流式 | 同 A，index 可前置但增加一致性负担 | 天然随机访问，无中央目录 | tar 顺序读最好，但随机访问需索引 |
| 确定性 | 可做到（固定时间戳、排序、无 extra）；当前实现不满足 | 多文件/多段易出现顺序与时间戳漂移 | 依赖文件系统，难确定 | tar 头可确定，zstd 参数需固定 |
| 工具兼容 | 极高：资源管理器、7-Zip、CI、杀软均识别 | 较低：分卷/双层包易被误判 | 低：分发需再打包 | 中：Windows 原生不支持，需自带实现 |
| 签名/完整性扩展 | 旁路 detached 签名最自然；包内签名会被截断/替换攻击削弱 | index 可携带摘要，但 index 本身需签名，形成递归 | 需对每个文件签名或外部清单 | 可在 tar 后追加签名块，但解析复杂 |
| 迁移成本 | 最低：现有 Pack/Unpack 已是 ZIP | 中：需新增 index 生成/校验与一致性规则 | 高：改变分发与部署模型 | 高：新增压缩依赖与格式 |
| Windows 路径语义风险 | 中：entry 名可用反斜杠、绝对路径、大小写冲突，需逐条拒绝 | 同 A，且 index 与真实 entry 可能不一致（双源） | 高：直接暴露 NTFS 大小写/重解析点/设备名 | 中：tar 名同样可恶意，需同一套规则 |
| 结论 | **推荐** | 不推荐（当前阶段） | 仅作为开发期布局，不作分发格式 | 备选，需 containerVersion 新值 |

### 3.3 推荐（Proposed）

采用 **方案 A：单个 ZIP + 根 `ntlmod.json`**。理由：

1. 与现有 `.ntlmod` 和现有工具链完全兼容，迁移成本最低；本轮不改变扩展名。
2. 清单只读一次即可完成版本协商与限额预检，随后逐 entry 流式校验，符合“先验证、后解包”。
3. 签名/摘要作为分发时旁路文件（Task140），避免“包内签名保护不了包本身”的伪安全；容器格式无需为密码学预留可变区。
4. 代价是 ZIP 的中央目录在尾部，严格流式需要两遍；对本项目单包体量可接受，且可先读 EOCD 再决定是否继续。

### 3.4 不采用 B/C/D 的当前理由

- B 的双源（index 与真实 entry）会引入一致性漏洞：攻击者可以让 index 看起来合法而 payload 不同；若 index 与 entry 都校验，成本接近重新实现 ZIP。
- C 把 NTFS 语义直接暴露给加载器（大小写、8.3 名、重解析点、设备名），与 P2 的“真实路径逐段解析”目标冲突，且分发体验差。
- D 需要新增 zstd 依赖与跨平台实现，收益主要是压缩率；在限额与签名问题解决前不引入第二套物理格式。

## 4. Manifest 位置与读取顺序

> 状态：Proposed — Not Approved — Not Frozen

### 4.1 位置规则

1. v2 根 manifest 的固定文件名是 `ntlmod.json`，必须位于 archive 根（entry path 恰为 `ntlmod.json`，无目录前缀）。
2. 大小写：写入端必须使用全小写；读取端对候选做大小写不敏感匹配，若匹配到但拼写不是全小写，报 `CONT-MANIFEST-CASE`（warning），不改变其“根 manifest”身份。
3. 嵌套的 `xxx/ntlmod.json` 不是 manifest；若根部没有任何候选而存在嵌套候选，报 `CONT-MANIFEST-NOT-ROOT`（fatal）。
4. v1 旧清单固定为根 `mod.json`，只读兼容；v2 写入端不得再写 `mod.json` 作为主清单。

### 4.2 读取顺序（强制）

1. 以只读方式打开文件，先读 EOCD/中央目录；不得解压任何 payload。
2. 枚举 entry，记录 name、通用标志位（flags）、压缩大小、解压大小、method、CRC；做 entry 数与路径词法预检（§5）。
3. **结构闸门**：中央目录解析、entry 校验、本地头/字段一致性、范围与重叠校验（§7.3、§7.4）中出现任何 fatal 时**立即停止**，不得进入第 4 步及以后的清单层。此时 `Manifest=null`、`ManifestEntryName=null`、`Ok=false`、`ExitCode=3`；已解析的 entry 可保留用于诊断，但整份结果标记为不可用（§9.1）。
4. 在**全部** entry 中查找根 manifest 候选（大小写不敏感、path 恰为根名）。
5. 候选数为 0：回退查找根 `mod.json`；仍为 0 则 fatal `CONT-MANIFEST-MISSING`。
6. 候选数大于 1：fatal `CONT-MANIFEST-DUPLICATE`，不做“取第一个”。（注：候选名完全相同时 L1 的 `CONT-DUP-PATH`、仅大小写不同时 `CONT-CASE-COLLISION` 已先拒绝，因此当前读取器不产生本码；见 §11 与 `NTLMOD_READER.md` §5.4。）
7. 有 `ntlmod.json` 且有 `mod.json`：以 v2 为准，`mod.json` 忽略并记 `CONT-MANIFEST-PRIORITY`（warning）。
8. 读取根清单：流式读取并在 `MaxManifestBytes` 处截断；超限 fatal `CONT-MANIFEST-SIZE`；非 UTF-8 或非 JSON object 报 `CONT-MANIFEST-JSON`（fatal）。
9. 校验 `manifestVersion`（整数，必须为 `2`）；未知或缺失 fatal `CONT-MANIFEST-VERSION`。可选的 `containerVersion` 按 D-11 未决处理，未批准前不得实现。
10. 只有此步之后才允许进入 payload 校验与解包。

> 第 3 步的结构闸门是 P3-R3 补强的语义：结构非法的容器**不得**返回“可用清单”。早期原型在出现 fatal 后仍继续定位并读取清单，可能给出 `Ok=true` 的假象，该行为已废止。

### 4.3 不得依赖 entry 顺序

ZIP 允许 manifest 出现在任意位置，工具也可能重排 entry。读取端必须按**名字**随机访问，禁止“第一条就是 manifest”“manifest 必须最后写”等假设；写入端可以为了压缩率/确定性排序，但排序不是语义的一部分。

### 4.4 缺失、重复与冲突矩阵

| 根部情况 | v2 读取 | v1 兼容模式 | 诊断 |
|---|---|---|---|
| 仅 `ntlmod.json` | 是 | 否 | 无 |
| 仅 `mod.json` | 否 | 是（Proposed：允许到迁移完成） | `CONT-LEGACY-MODJSON`（warning） |
| 两者都有 | 是 | 否（mod.json 忽略） | `CONT-MANIFEST-PRIORITY`（warning） |
| 两个及以上 `ntlmod.json`（含大小写变体） | 拒绝 | 否 | L1 先拒：`CONT-DUP-PATH`（同名）或 `CONT-CASE-COLLISION`（大小写变体）；`CONT-MANIFEST-DUPLICATE` 为保留码，当前读取器不产生 |
| 都没有 | 拒绝 | 否 | `CONT-MANIFEST-MISSING`（fatal） |

## 5. 资源文件组织与 entry 路径规则

> 状态：Proposed — Not Approved — Not Frozen

### 5.1 entry path 文法（Proposed）

```text
entry-path  = segment *( "/" segment ) [ "/" ]   ; 末尾 "/" 仅用于目录 entry
segment     = 1*( UTF-8 字符，排除控制字符与 Windows 保留字符 )
```

1. 必须是**相对路径**；不得以 `/`、盘符（`X:`）、UNC 前缀（`//` 或反斜杠）开头。
2. 分隔符只允许 `/`；出现反斜杠一律 fatal `CONT-NAME-BACKSLASH`。
3. 禁止空段（`a//b`）、`.` 段；禁止 `..`；推荐采用**文本级**检查：name 中任意位置出现连续两个点即 `CONT-NAME-TRAVERSAL`（比 P2 实现更严，见 §1.4 偏差 2）。
4. 禁止 NUL 与全部 C0 控制字符（含 TAB、换行）及 DEL → `CONT-NAME-CONTROL`；禁止 Windows 保留字符 `< > : " | ? *` → `CONT-NAME-RESERVED-CHAR`；禁止尾部空格 → `CONT-NAME-TRAILING-SPACE`、尾部点 → `CONT-NAME-TRAILING-DOT`（均为 fatal）。
5. **NTFS 备用数据流**：冒号在 Windows 上把 `assets/file.txt:payload` 解释为文件 `assets/file.txt` 的 ADS，会绕过“按文件名消费”的直觉，必须与其它保留字符同等拒绝。该检查作用于**整条 name**（含首段），因此 `C:/x` 会同时产生 `CONT-NAME-DRIVE` 与 `CONT-NAME-RESERVED-CHAR`；库实现与原型脚本的诊断集合都允许这种叠加，不要求互斥。
6. 名称必须按**严格 UTF-8** 解码，非法字节 → `CONT-NAME-ENCODING`；名称含非 ASCII 字节时必须置通用标志位 bit 11（UTF-8 名称），否则同样 `CONT-NAME-ENCODING`（见 §7.3）。
7. 禁止绝对路径与盘符：`/etc/x` 报 `CONT-NAME-ABSOLUTE`，`C:/x` 报 `CONT-NAME-DRIVE`，`//server/share` 报 `CONT-NAME-UNC`。
8. 路径总长建议不超过 240 字符（为解包前缀留余量），超限 `CONT-NAME-TOO-LONG`；段数超过 `MaxPathSegments` → `CONT-NAME-SEGMENTS`。
9. 目录 entry：仅当解压大小为 0 时允许尾随 `/`；有内容则 `CONT-DIR-NONEMPTY`。

### 5.2 大小写与重复

1. 容器内部比较采用**顺序无关的序数比较 + 大小写折叠**（近似 OrdinalIgnoreCase）；不得使用受区域设置影响的比较。
2. 完全相同的 entry path 出现两次：fatal `CONT-DUP-PATH`。
3. 仅大小写不同的两个 path（`A.txt` / `a.txt`）：fatal `CONT-CASE-COLLISION`；Windows 解包会把它们映射到同一文件，属于静默覆盖。
4. 规范化后相同的路径（如尾随点/空格差异，若未在词法层拒绝）也按重复处理。
5. 推荐写入端把容器内路径统一为小写，读取端仍必须检测冲突，不能假设“上游已规范”。

### 5.3 与现有路径规则的关系

本节的 entry 规则是 P2 `PROJECT_MODEL.md` §6 的**容器扩展**：容器 entry 不是文件系统路径，但必须满足同一套“相对、无点段、无绝对、无控制字符”的约束。差异点：文本级 `..` 检查、大小写冲突检测、目录 entry 限制。若 Owner 选择与现有实现一致的段级检查，则 §5.1 第 3 条须改为“段等于 `..`”，并接受 `a..b` 合法；本文推荐文本级。

### 5.4 元数据与内容边界

| 类别 | 内容 | 允许位置 | 读取端行为 |
|---|---|---|---|
| 主元数据 | `ntlmod.json` | 仅根部 | 必须读取、校验版本后使用 |
| 旧元数据 | `mod.json` | 仅根部 | 仅 v1 兼容模式读取 |
| payload | 资源、代码、房间、补丁等 | 任意合法相对路径 | 只按 manifest/索引声明消费 |
| 未来保留名 | 如完整性清单/签名（Task140 提案） | 待定 | 本轮**不保留**；若将来保留须提升 containerVersion |

边界规则：payload 内出现名为 `ntlmod.json` 的非根 entry，不作为 manifest；其是否合法由 manifest 字段决定，容器层不赋予元数据语义。

## 6. 版本协商与未知字段保留

> 状态：Proposed — Not Approved — Not Frozen

1. **manifestVersion**（整数）：读取端只支持 `2`。大于 2 或缺失 → fatal `CONT-MANIFEST-VERSION`，整包拒绝；本轮不定义次版本/补丁协商（与 `docs/contracts/NTLMOD_MANIFEST.md` §3 一致）。
2. **containerVersion**（可选整数，D-11 未决）：本轮不写入、不读取、不校验；若将来启用，缺失按 `1`、大于支持值 fatal。两级版本不得合用一个字段。
3. **未知字段**：与 P2 A-03 一致，read + preserve：读入内存、原样保留、**不参与任何决策**；迁移/重写时逐字段复制，不因未知而丢弃，也不因未知而拒绝。
4. 未知 entry 的压缩方法（非 0/8）：fatal `CONT-ENTRY-METHOD`；不得尝试用其它算法猜测。
5. 任何“宽容读取”都只适用于字段层与次版本层；路径、限额、重复、大小写冲突**没有宽容模式**。

## 7. 压缩策略、确定性与限额

> 状态：Proposed — Not Approved — Not Frozen

### 7.1 压缩策略

| 项 | 建议（Proposed） | 理由 |
|---|---|---|
| 允许 method | 0（store）、8（deflate） | ZIP 通用；避免实现多解压器 |
| 写入端等级 | Optimal | 与现有行为一致，压缩率优先 |
| 加密 | 禁止（ZIP 传统加密与 AES 均不接受） | 密码学边界留给 Task140，避免伪安全 |
| Zip64 | **当前实验性行为：读取端显式拒绝**（`CONT-ZIP64-UNSUPPORTED`，fail-closed，不降级猜测、不按截断值处理）；写入端不生成。是否支持为未决 D-12 | 拒绝比误读安全；ZIP64 的偏移/尺寸字段、extra 结构与 0xFFFF/0xFFFFFFFF 哨兵都需要独立验证，当前原型无真实大包证据 |
| 确定性写入 | 固定时间戳（1980-01-01）、无 extra、按 path 序数排序、无目录 entry、UTF-8 标志 | 同输入同输出，便于签名与缓存 |
| 重复文件 | 不去重；重复 path 直接 fatal | 去重会让“内容相同”与“身份相同”混淆 |

当前 `CreateFromDirectory` 不满足确定性（文件系统顺序、mtime 进入 ZIP），Task142 必须替换为自建 entry 写入器；本文只给契约。

### 7.2 限额（Proposed，可配置但有硬上限）

| 限额 | 建议值 | 理由 |
|---|---|---|
| `MaxEntries` | 4096 | 单章节 mod 通常远小于此；防中央目录耗尽 |
| `MaxEntryUncompressedBytes` | 64 MiB | 单个资源/代码文件上限；超出多为打包错误或 bomb |
| `MaxTotalUncompressedBytes` | 512 MiB | 整包解压上限；与分发体积和磁盘预算匹配 |
| `MaxCompressionRatio` | 100:1，且仅对解压大小 ≥ 64 KiB 的 entry 生效 | 避免小文件误报；正常文本/图片远低于此 |
| `MaxManifestBytes` | 1 MiB | 清单是元数据，不应接近资源体量 |
| `MaxEntryPathLength` | 240 字符 | 给解包根前缀留出 MAX_PATH 余量 |
| `MaxPathSegments` | 32 | 防止超深目录与解析开销 |

限额在**解压前**用中央目录声明值预检，并在流式读取时用实际计数复核；两者任一超限都 fatal。声明值小于实际值时，以实际计数为准并报 `CONT-SIZE-MISMATCH`。

### 7.3 通用标志位、名称编码与本地头（Proposed，P3-R3 A2）

读取端保存中央目录的 General Purpose Bit Flags，并逐 entry 检查；违反即 fatal，诊断同时挂在该 entry 上（以传播到资源索引记录）：

| 检查 | 触发条件 | 诊断码 |
|---|---|---|
| 数据描述符 | bit 3 置位 | `CONT-ENTRY-DATA-DESCRIPTOR` |
| 强加密 | bit 6 置位 | `CONT-ENTRY-STRONG-ENCRYPT` |
| 掩码本地头 | bit 13 置位（受保护中央目录 / masked local header） | `CONT-ENTRY-MASKED-HEADER` |
| 传统加密 | bit 0 置位 | `CONT-ENTRY-ENCRYPTED` |
| 未知/保留位 | bit 5（patched data）或 `0x286F` 掩码之外的位 | `CONT-ENTRY-FLAGS` |
| 压缩选项位 | method 不是 8（deflate）时 bits 1–2 非零 | `CONT-ENTRY-FLAGS` |
| UTF-8 名称标志 | 名称含 >0x7F 字符但 bit 11 未置位 | `CONT-NAME-ENCODING` |

- **data descriptor（bit 3）本轮显式拒绝、不解析**：既不做“无签名”也不做“带签名（`0x08074b50`）”形态的验证。理由是描述符需要额外的边界与签名歧义处理，而写入端不生成 bit 3，拒绝不影响自产容器；`ReadEntryData` 对 bit 3 entry 同样返回拒绝。
- **UTF-8 名称规则**：中央目录与本地头的名称都用**严格 UTF-8** 解码，非法字节 → `CONT-NAME-ENCODING`。纯 ASCII 名称置不置 bit 11 都合法；含非 ASCII 字节必须置位。**不使用系统码页/ANSI 回退**——回退会让同一容器在不同机器上解出不同路径。
- **本地头一致性**（对无 bit 3 的 entry）：读取本地头固定 30 字节，比较签名、本地名称（严格 UTF-8 解码后与中央目录名序数相等）、通用标志位、压缩方法、CRC-32、压缩尺寸、未压缩尺寸。映射：名称/标志/方法不一致 → `CONT-CENTRAL-MISMATCH`；CRC 不一致 → `CONT-CRC-MISMATCH`；尺寸不一致 → `CONT-SIZE-MISMATCH`；本地名称解码失败 → `CONT-NAME-ENCODING`。

### 7.4 结构范围、EOCD 边界与重叠（Proposed，P3-R3 A3）

- **EOCD 实际位置**：读取 EOCD 时保存其真实文件偏移（`EocdOffset`），不只依赖扫描窗口。合法布局要求 `cdOffset + cdSize == EocdOffset`。
- **不支持的中间结构**：archive extra data record、中央目录与 EOCD 之间的非标准间隙、或 `cdSize` 与 EOCD 位置不一致 → fatal `CONT-CENTRAL-GAP`；不跳过、不猜测。
- **entry 范围**：逐 entry 计算三段范围——本地头 `[offset, offset+30+localNameLen+localExtraLen)`、压缩数据 `[dataOffset, dataOffset+compressedLength)`、bit 3 存在时的描述符预留 `[dataEnd, dataEnd+16)`。每段必须位于中央目录起点之前（`< cdOffset`），负值或越界 → `CONT-ENTRY-RANGE`。
- **重叠**：所有 entry 范围按起点排序，相邻若 `prev.End > cur.Start` → 两侧各报 `CONT-ENTRY-OVERLAP`。本地偏移落在中央目录/EOCD/其它 entry 数据区，按 `CONT-ENTRY-RANGE` 或 `CONT-ENTRY-OVERLAP` 拒绝。
- **整数安全**：范围运算统一用 64 位整数。输入字段最宽 32 位无符号，任何 `offset + length` 都不溢出；不使用可能溢出的 16/32 位中间量。
- **验证证据**：合成 fixture 覆盖“合法边界通过、EOCD 前存在间隙、`cdSize` 夸大、entry 数据区互相重叠、本地偏移越界”五种布局，见 `NTLMOD_READER.md` §12。

### 7.5 ZIP64 结构判定与 extra field（Proposed，P3-R4 A1/A2）

> 状态：Proposed — Not Approved — Not Frozen

**判定只看结构位置与经典字段**，不在文件任意位置搜索签名：

| 证据 | 判定 |
|---|---|
| classic EOCD 的任一经典字段等于 ZIP64 哨兵（`entries this disk`/`entries total` = `0xFFFF`，`cd size`/`cd offset` = `0xFFFFFFFF`，`disk number`/`cd start disk` = `0xFFFF`） | ZIP64 |
| classic EOCD 起始偏移 − 20 处存在 ZIP64 locator 签名 `PK\x06\x07`（`0x07064b50`），且该 locator 结构可解析 | ZIP64 |
| 两处均不成立 | 按经典 ZIP 解析 |

- **locator 结构校验**（locator 存在时）：`total disks` 必须为 1、`disk with ZIP64 EOCD` 必须为 0；`zip64Offset` 必须落在文件内、`zip64Offset + 56 <= locatorOffset`；该偏移的 4 字节签名必须是 ZIP64 EOCD `PK\x06\x06`（`0x06064b50`）；记录声明的 `sizeOfRecord >= 44`，且记录不越过 locator。任一不满足 → fatal `CONT-ZIP64-STRUCTURE`（L0，容器不可用）；**不得**退化为“当作经典 ZIP 继续解析”。
- **签名不是孤立证据**：ZIP 注释、payload、entry 数据或中央目录名称中出现与 ZIP64 记录相同的字节序列，不触发任何 ZIP64 判定（`reader/zip64-comment-signature-ignored`、`reader/zip64-payload-signature-ignored`）。
- **extra field 遍历**（中央目录与本地头各自独立）：按 `HeaderID(2) + DataSize(2) + Data` 逐字段前进直到字段区末尾；字段头不足 4 字节、`DataSize` 超出字段区、末尾残留不足 4 字节 → fatal `CONT-EXTRA-FIELD`（挂该 entry，L1）。未知但结构完整的 HeaderID 可忽略，不改变接受面。
- **ZIP64 extra（`0x0001`）**：存在即 `CONT-ZIP64-UNSUPPORTED`（entry 级 fatal）；`DataSize < 8` 同时视为结构错误 → `CONT-EXTRA-FIELD`。
- **中央目录与本地头一致性**：两侧 ZIP64 extra 存在性不一致 → 追加 `CONT-ZIP64-EXTRA-MISMATCH`（L1 fatal）。两侧都存在时各产生 `CONT-ZIP64-UNSUPPORTED`；不从中解码 64 位尺寸/偏移，不实现“部分 ZIP64”读取。
- 以上不改变 D-12 的未决性质：本轮是**更精确的显式拒绝规则**，不构成 Owner 批准拒绝或支持 ZIP64。

### 7.6 单卷磁盘号（Proposed，P3-R4 A3）

> 状态：Proposed — Not Approved — Not Frozen

- classic EOCD 的 `disk number` 或 `cd start disk` 非 0 → fatal `CONT-CENTRAL-MISMATCH`（L0）。
- 每条中央目录记录的 `disk number start`（相对记录起点 +34，2 字节）非 0 → fatal `CONT-ENTRY-DISK`（挂该 entry，L1）。
- 不能只依赖 EOCD 的 `entries this disk` 与 `entries total` 相等：计数一致但某条目来自其它磁盘的容器同样必须整体拒绝。
- 结果：容器不可用（`Ok=false`、`ExitCode=3`）、`Manifest=null`；`NtlmodResourceIndex` 不得返回 `IsUsable=true`，也不得把该容器解析为有效 Manifest 模型。

## 8. 威胁模型（fail-closed）

> 状态：Proposed — Not Approved — Not Frozen

| 编号 | 攻击/故障 | 影响 | 检测点 | 失败策略 | 本轮原型 |
|---|---|---|---|---|---|
| T-01 | Zip slip：`../evil`、`a/../../evil` | 写出解包根，覆盖任意文件 | entry path 文本级/段级检查 | 解压前 fatal，整包拒绝 | 覆盖 |
| T-02 | 符号链接/重解析点 entry | 解包时跟随链接写到别处 | 检查 external attributes 的 Unix mode / 解包目标父链 reparse point | 拒绝 link entry；目标目录逐段校验 | 未覆盖（原型未实现；Unix mode 可读 ExternalAttributes 高 16 位，Windows 重解析点仍需 Task140/142 专项） |
| T-03 | 重复 entry path | 后写覆盖前写，校验与消费不一致 | 中央目录全量枚举 + 集合 | fatal，不取最后一条 | 覆盖 |
| T-04 | 大小写冲突 `A.txt`/`a.txt` | Windows 上互相覆盖 | 大小写折叠集合 | fatal | 覆盖 |
| T-05 | ZIP bomb（高压缩比/超大解压） | 磁盘/内存耗尽 | 声明大小预检 + 流式计数 + 压缩比 | 超限立即停止读取并 fatal | 覆盖（比率、单文件、总量、entry 数） |
| T-06 | 中央目录伪造（计数/offset 不一致） | 解析器与消费端看到不同 entry | EOCD 声明计数 vs 实际解析计数；打开失败 | fatal `CONT-UNREADABLE` / `CONT-CENTRAL-MISMATCH` | 覆盖（计数伪造、截断） |
| T-07 | 部分损坏/截断 | 半包被当成完整包安装 | 打开与逐 entry 读取异常 | fatal，清理临时目录，不动既有安装 | 覆盖（截断） |
| T-08 | CRC 失败/数据篡改 | 资源损坏或注入 | 逐 entry 流式读取触发 CRC 校验 | fatal `CONT-ENTRY-READ`，不采用已读部分 | 覆盖（篡改存储字节） |
| T-09 | 解包覆盖用户文件/旧版本 | 用户数据丢失 | 先解包到唯一临时目录；校验通过后原子替换；不 `overwrite:true` 到目标 | 任一步失败保留旧目录 | 部分（原型不落盘） |
| T-10 | TOCTOU：校验后文件被替换 | 校验的是 A、安装的是 B | 打开句柄全程持有；替换前复核 size/mtime/哈希 | 复核失败 fatal | 未覆盖 |
| T-11 | 非法 entry 名（NUL/控制字符/保留名） | 解析歧义、API 异常、设备名写入 | 逐字符检查 + 解析计数一致性 | fatal | 覆盖（空名、NUL、控制字符、绝对路径） |

## 9. 失败处理、诊断码与退出码

> 状态：Proposed — Not Approved — Not Frozen

### 9.1 分层失败语义

| 层 | 情形 | severity | 结果 | 退出码 |
|---|---|---|---|---|
| L0 | 文件不存在/不可读/非 ZIP/EOCD 无法定位/ZIP64 结构证据非法（`CONT-ZIP64-STRUCTURE`） | fatal | 容器不可用 | 3 |
| L1 | 中央目录可读，但 entry 数、路径、重复、大小写、限额、标志位、本地头不一致、扩展字段结构、ZIP64 extra、单卷磁盘号、范围/重叠违规 | fatal | 容器不可用**且不进入 L2**：`Manifest=null`、`EntryCount` 保留仅供诊断 | 3 |
| L2 | 根 manifest 缺失/重复/非根/超限/JSON 非法/版本不支持 | fatal | 容器不可用（`Manifest=null`） | 3 |
| L3 | 仅 v1 `mod.json`、manifest 拼写非小写、v2/v1 并存（v2 胜） | 当前原型：warning（仍可加载） | 可加载但带诊断 | 0（生产候选为 2，见 D-09） |
| L4 | payload entry 读取失败/CRC 失败/声明大小不符 | fatal | 不产生部分安装 | 3 |
| L5 | 全部通过 | 无 | 可加载 | 0 |

与 P2 `PROJECT_MODEL.md` §7.3 一致：0 = 无 error；2 = 可加载但存在非 fatal error；3 = 不可加载的 fatal。容器诊断码统一 `nls-cont-*` 前缀，与 `nls-proj-*` 并列，不混用。

### 9.2 关键规则

1. **先验证、后解包**：L0–L2 全部通过前，不得创建目标目录、不得删除既有解包结果。
2. **不产生部分安装**：payload 校验失败时删除本次临时目录；既有可用版本保持不变。
3. **不静默降级**：任何 fatal 不得降级为 warning；任何 warning 不得被忽略而不记录。
4. **诊断可复核**：每条 finding 至少含 code、severity、entry、message；聚合输出按 code 去重，但保留首个 entry 作为定位。
5. **结构 fatal 不产生“可用清单”**：L1 出现任何 fatal 后，读取器不得继续定位/读取 manifest，`Manifest` 与 `ManifestEntryName` 均为 `null`、`Ok=false`、`ExitCode=3`。部分 entry 仍可返回，但调用者必须依据 `Ok`/`ExitCode` 判断可用性，不得“有 Manifest 就加载”。
6. **清单优先级**：v2 根 `ntlmod.json` 与 legacy 根 `mod.json` 并存时，v2 胜并产生 `CONT-MANIFEST-PRIORITY`（warning）；仅 legacy 时进入只读兼容模式（`ManifestIsLegacy=true`、`Manifest=null`），**不**投影为 v2 Manifest，也不视为失败。
7. **索引不得掩盖错误**：容器级诊断进入 `NtlmodResourceIndex.Diagnostics`；entry 级 fatal 必须落到对应记录的 `DiagnosticCodes` 且 `Status=Rejected`；容器整体无效时 `IsUsable=false`，未读取内容的记录 `ContentVerified=false`。
8. **ZIP64 是结构判定，不是猜测**：只在 classic EOCD 经典字段出现哨兵值、或 classic EOCD 前 20 字节的结构化 locator 完整校验通过时判定 ZIP64；注释、payload、名称中的同签字节不构成证据。locator 存在但校验失败 → `CONT-ZIP64-STRUCTURE`（fatal），不得当作可忽略的前缀数据或经典 ZIP。

### 9.3 原型覆盖的退出码

`tools/ntlmod-container-test.ps1` 只验证读取边界，退出码 0（全部用例符合预期）、1（存在不符合预期的用例）、2（PowerShell 压缩程序集不可用等环境问题），不代表生产 CLI 的 0/2/3 语义；生产 CLI 的映射见 §9.1。

## 10. Task139–142 稳定候选接口

> 状态：Proposed — Not Approved — Not Frozen

以下只定义输入/输出，不实现；全部接口以 Task137/138 的 `NtlmodManifest` 类型为前提。截至本轮，工作区存在未跟踪的 `builder/NtlmodManifest.cs` 等实现与 `docs/contracts/schemas/ntlmod-manifest.schema.json`，但 Manifest 契约文档尚未落定、字段未冻结，因此以下仍只是候选接口。

| 接口 | 输入 | 输出 | 失败 | 约束 |
|---|---|---|---|---|
| I-139 资源索引输入 | 已通过 §4–§8 校验的容器 entry 列表（path、解压大小、method、CRC）；已解析的 manifest | 资源记录流：entry path → 资源身份（source/kind/name，复用 RESOURCE_IDENTITY） | 任一路径/身份冲突即整包失败 | 只读；索引不得改变 entry 顺序语义；不落盘解包 |
| I-140 完整性清单输入 | 容器字节流或路径；规范化 entry 列表；摘要算法标识 | 完整性清单（entry path → digest）与验证结果 | 摘要不符/清单缺失（若要求）fatal | 清单在容器外或按 containerVersion 规定的位置；算法可协商但须固定默认 |
| I-141 迁移输入 | v1 解包目录（含 mod.json）或 v1 目录布局；目标 containerVersion/manifestVersion | v2 `ntlmod.json` 候选 + 迁移报告 | 无法映射字段/版本不支持 fatal | 保留未知字段；不覆盖原目录；产物仍需通过 §5 路径校验 |
| I-142 打包输入 | 源目录树；manifest 对象；打包选项（压缩等级、确定性开关） | 确定性 `.ntlmod`（固定时间戳、排序、根 manifest） | 源路径非法/大小写冲突/超限 fatal | 写入前做与读取端相同的路径/限额校验；不得依赖文件系统顺序 |
| I-142 解包输入 | `.ntlmod` 路径；目标根；限额；覆盖策略 | 解包结果（临时目录 → 原子替换） | 任一校验失败 fatal，目标不变 | 禁止 `overwrite:true` 直接解到目标；禁止先删后解 |

依赖顺序：Task139/140/141/142 **必须**建立在本轮最终 Manifest 接口之上；本轮不实现它们，也不得让容器契约反向依赖未交付的 Manifest 细节。

## 11. 未决决策（D-01..D-12）

> 状态：Proposed — Not Approved — Not Frozen

| 编号 | 问题 | 推荐 | 替代 | 影响 Task | 阻塞 | 建议批准措辞 |
|---|---|---|---|---|---|---|
| D-01 | 物理容器选哪种 | A：单 ZIP + 根 `ntlmod.json` | B 独立 index/分卷；C 目录式；D tar+zstd | 139–142 | 冻结物理格式 | “批准方案 A 作为 v2 容器物理格式，签名采用旁路文件。” |
| D-02 | 主清单文件名 | 固定 `ntlmod.json`（全小写） | 复用 `mod.json`；双名并存 | 137/138/141 | 冻结读取顺序 | “批准 v2 主清单为根 `ntlmod.json`，`mod.json` 仅 v1 只读兼容。” |
| D-03 | 版本拒绝粒度 | manifestVersion 整数只接受 `2`，其余 fatal；不引入次版本协商 | 全部版本严格相等；全部向前兼容 | 137/138/142 | 冻结版本协商 | “批准 §6 的版本协商与未知字段 read+preserve 规则。” |
| D-04 | 大小写语义 | 写入小写；读取检测冲突并 fatal | 大小写敏感（Linux 风格）；首见优先 | 139/142 | 冻结路径规则 | “批准容器路径大小写冲突为 fatal，写入端统一小写。” |
| D-05 | 限额数值 | §7.2 的 4096 / 64 MiB / 512 MiB / 100:1 / 1 MiB / 240 | 更宽松/更严格的一组 | 139/140/142 | 冻结解包实现 | “批准 §7.2 限额作为 v2 默认值，允许后续以次版本调整。” |
| D-06 | 目录 entry 是否允许 | 允许但必须为零长度；写入端不生成 | 一律禁止；一律允许 | 142 | 冻结打包器 | “批准目录 entry 仅零长度允许，v2 写入端不生成。” |
| D-07 | 压缩方法集合 | 0/8；禁止加密 | 增加 zstd/bzip2；允许 AES | 140/142 | 冻结读取器 | “批准 v2 仅接受 store/deflate 且拒绝加密。” |
| D-08 | 完整性/签名位置 | 旁路 detached（Task140 设计） | 包内 `ntlmod.sig`；包内摘要清单 | 140 | 影响 containerVersion 预留 | “批准签名/摘要不进入 v2 容器本体，作为分发旁路文件。” |
| D-09 | v1 兼容窗口 | 至少保留一个发布周期；迁移完成后仅告警不拒绝 | 立即拒绝纯 `mod.json`；永久兼容 | 141 | 影响发布节奏 | “批准 v1 只读兼容到 Task141 迁移可用后的下一个发布周期。” |
| D-10 | 解包事务 | 临时目录 + 校验 + 原子替换；禁止先删后解 | 直接解到目标 + overwrite | 142 | 阻塞安全修复 | “批准解包事务模型，废止现有先删后解路径。” |
| D-12 | Zip64 是否支持（拒绝 vs 未来支持） | 维持当前实验性行为：读取端显式拒绝（`CONT-ZIP64-UNSUPPORTED`），写入端不生成 | 完整支持 Zip64（EOCD64/Zip64 extra/16 位额外字段/偏移 64 位）或“只读降级解码” | 139/142 | 影响大包兼容与读取器实现范围 | 未决；若支持须同时定义兼容性（旧读取器拒绝新包）、实现成本（哨兵/extra/偏移验证）、测试成本（需 >4 GiB 合成包或等价伪造）三项证据 |
| D-11 | `containerVersion` 是否进入 v2 机读契约 | 不进入：容器版本由 `manifestVersion` 整数承载，`containerVersion` 本轮不写入、不读取、不校验；若将来需要独立轴，须单独登记并提升版本 | 立即引入 `containerVersion: 2` 与 `manifestVersion` 双轴 | 137/139/142 | 冻结物理格式 | “批准 v2 不以 containerVersion 为机读字段，容器版本由 manifestVersion 承载；若未来引入独立轴须单独登记并提升版本。” |

## 12. 原型脚本说明

> 状态：Proposed — Not Approved — Not Frozen

`tools/ntlmod-container-test.ps1` 是本契约读取边界的**最小可执行原型**，只依赖 PowerShell 5.1 与 .NET 的 `System.IO.Compression`，不依赖 builder 编译、不联网。

- 工作目录：`$env:TEMP/ntl-nlmod-container-test-<guid>`，默认结束清理，`-Keep` 保留。
- 只读中央目录并逐 entry 流式计数，**不解压到磁盘**；manifest 只读入内存校验大小与 JSON。
- 函数 `Test-NtlmodArchive -Path <file> [-Limits <hashtable>]` 返回 findings（Code/Severity/Entry/Message）与汇总。
- 用例覆盖（65 项 + 1 SKIP）：合法容器（含 UTF-8 名称置位 bit 11）、重复 path、大小写冲突、路径穿越、绝对路径、盘符、UNC、反斜杠、空 entry 名、NUL/控制字符、保留字符与 NTFS ADS（`< > : " | ? *`）、设备名、尾空格/尾点、data descriptor/强加密/掩码本地头/未知标志位、非 ASCII 名称缺 bit 11、重复 manifest、entry 数/单文件/总量/压缩比超限、CRC 篡改、截断、EOCD 计数伪造、ZIP64 显式拒绝。
- 命名一致性：脚本改用读取器当前的统一码表（`CONT-NAME-RESERVED-CHAR`/`-DEVICE`/`-TRAILING-SPACE`/`-TRAILING-DOT`、`CONT-ENTRY-SYMLINK`、`CONT-ZIP64-UNSUPPORTED`、`CONT-MANIFEST-MISSING`、`CONT-UNREADABLE`）；旧码 `CONT-NAME-RESERVED`、`CONT-ENTRY-LINK`、`CONT-ZIP64`、`CONT-NO-ENTRIES`、`CONTAINER-UNREADABLE` 已废止，不得再被测试或文档引用。
- 输出每个 case 的 PASS/FAIL 与末尾 `RESULT: OK checks=N failures=N`；退出码 0 通过、1 失败、2 环境不满足。
- R3 遗留的 65 项原型用例保持通过；ZIP64 结构判定、extra field、单卷磁盘号与索引目录语义由 C# 读取器测试覆盖（`tools/ntlmod-reader-test.ps1`，176 项，见 `NTLMOD_READER.md` §12）。
- 打包（`NtlmodPack`）与隔离解包（`NtlmodExtract`）原型及其 `PACK-*`/`EXT-*` 诊断码见 `NTLMOD_PACK_EXTRACT.md`（P3-R4）。
- 已知局限：不测符号链接/重解析点（Windows 创建链接需权限；Unix mode 虽可由 `ExternalAttributes` 读出，原型未映射，唯一 SKIP = `windows-reparse-entry`）、不测 TOCTOU、不测签名；本地头/范围/重叠由 C# 读取器与其测试断言，原型只负责 ZIP framing 与名称/标志位（见下一条）。
- **原型不承担结构范围验证**：`System.IO.Compression` 负责 EOCD/中央目录 framing，本地头字段比较、EOCD 实际位置、entry 范围与重叠由 `builder/NtlmodContainer.cs` 及其测试（`tools/ntlmod-reader-test.ps1`）断言，原型不复刻这套逻辑。

本轮实测（Windows PowerShell 5.1）确认的 .NET 行为：

1. `ZipArchive.CreateEntry` 接受 `../evil`、`/etc/x`、`C:/x`、反斜杠、尾随 `/`、重复名与大小写冲突名；对空串与含控制字符的名字抛异常。
2. 空 entry 名可由手写 ZIP 生成，`ZipFile.OpenRead` 会解析为 1 条 name 为空的 entry。历史 Windows PowerShell 5.1/.NET Framework 运行记录中，含 NUL 的 entry 名被静默丢弃；本次 P3-R7 在 PowerShell 7.7/.NET 9 重跑时，ZipArchive 保留了该名称并可检测为 `CONT-NAME-CONTROL`。原型现在直接从严格 UTF-8 解码后的原始中央目录名称检查 C0/DEL（含 NUL），因此诊断不依赖运行时是否保留该 entry；若运行时另行丢弃条目，EOCD 计数不一致仍会作为独立结构诊断出现。
3. 存储型 entry 数据被篡改后，读取流抛 `InvalidDataException`（“Unknown block type. Stream might be corrupted.”）；截断文件打开时抛“End of Central Directory record could not be found.”。
4. 中央目录中存在名称含 `<`、`>`、`"` 或 `|` 的 entry 时，`ZipFile.OpenRead` **不抛异常但把整个目录表解析为 0 条**（`Entries.Count == 0`），于是“看似损坏”而非“名称非法”。含 `?`、`:`、`*` 的名称可正常解析。这是原型必须额外扫描**原始中央目录名称字节**才能断言保留字符的原因。
5. 读取中央目录 flags=0x0000 的非 ASCII 名称时，.NET 会按系统码页解码，并在内部把该 entry 的 flags **改写为 0x0800**；反射读到的已是改写后的值。因此“非 ASCII 未置 bit 11”只能由原始中央目录字节判定（`Get-RawCentralName`）。
6. 保留字符和编码错误继续从原始中央目录名称诊断。原型也在 raw name probe 中检查 C0/DEL，以保证 NUL 与其他控制字符稳定产生 `CONT-NAME-CONTROL`；C# 读取器以同一契约码拒绝这些名称。运行时丢弃 entry 时，EOCD 计数差异可以额外产生 `CONT-CENTRAL-MISMATCH`，不替代精确名称诊断。
7. 本次 R7 将原型的 `declared-size-mismatch` fixture 核实为中央目录 uncompressed size 从 20 改为 5、本地头仍为 20。ZipArchive 因随后的 CRC 校验在首个 Read 返回字节前抛出 `InvalidDataException`，所以把任意 Read/CRC 异常映射为尺寸错误并不安全。原型现在仅对原始本地头与中央目录 size 字段的精确不一致报告 `CONT-SIZE-MISMATCH`；其他解压/CRC/read 故障仍为 `CONT-ENTRY-READ`。C# reader 对本地头尺寸的正式检查规则不变。

## 13. 变更记录与待办

> 状态：Proposed — Not Approved — Not Frozen

| 日期 | 变更 | 备注 |
|---|---|---|
| 本轮 | 初稿：方案比较、读取顺序、路径规则、版本模型、限额、威胁模型、接口候选、D-01..D-11 | 未批准、未冻结 |
| P3-R3（本轮） | 补强 §4.2 结构闸门、§5.1 保留字符与 ADS/UTF-8 规则、§7.1 Zip64 改为“当前实验性行为：拒绝”、新增 §7.3 标志位/本地头、§7.4 范围与重叠、§9.1/§9.2 fatal 与优先级语义、D-12；§12 更新原型证据（65 项 + 1 SKIP）与 .NET 行为第 4–6 条 | 仍为 Proposed — Not Approved — Not Frozen；ZIP64 支持与否未决（D-12），不得据此宣称 Owner 批准 |
| P3-R4（本轮） | 新增 §7.5 ZIP64 结构判定与 extra field、§7.6 单卷磁盘号；§9.1 L0/L1 补 `CONT-ZIP64-STRUCTURE`/`CONT-EXTRA-FIELD`/`CONT-ENTRY-DISK`/`CONT-ZIP64-EXTRA-MISMATCH`；§9.2 第 8 条；§12 注记 C# 读取器 176 项测试 | 仍为 Proposed — Not Approved — Not Frozen；D-12 未决性质不变 |
| P3-R7（本轮） | 原型 raw central-directory 检查稳定拒绝 NUL/C0/DEL 为 `CONT-NAME-CONTROL`；只对本地头与中央目录 size 字段的明确不一致报 `CONT-SIZE-MISMATCH`；其他 CRC/read 异常保持 `CONT-ENTRY-READ` | 仍为 Proposed — Not Approved — Not Frozen；这是原型分类一致性修复，不批准或冻结格式 |
| 待办 | Owner 裁定 D-01..D-12；Task137/138 交付后回填 Manifest 引用；Task140/142 落实签名与事务 | 不得在裁定前实现生产格式 |
