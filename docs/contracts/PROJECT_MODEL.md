# Project Model 契约（project.json v1 草案）

| 字段 | 值 |
|---|---|
| 文档 ID | T2 契约候选：Project Model（对应 Task117-A） |
| 状态 | **Proposed — Not Approved — Not Frozen** |
| 契约版本 | `nls-project-model/0.2.9-proposed` |
| Schema 版本 | `project.schema/1.0-proposed`（`urn:neutraled:project.schema:1.0-proposed`） |
| 基线 commit | `8c9aca443d239e6017cd280d48a5ae1dff8bd869`（origin/main，2026-12-08 核对）；本修订承接远端分支 `task/p2-r6-task117a-hardening` 的提交 `ea82bd3`（P2-R6：C-02 候选终路径去重 + `JsonText` pointer 转义测试），其前序为 `c84b5ca`（P2-R5）与 `fa9d6e1`（P2-R4）。P2-R7 在 `ea82bd3` 之上修订 C-02 终止语义（方案 B，未裁定）、路径词法规范化边界与项目文件编码/BOM 读取层边界。本轮（P2-R8）承接 `task/p2-r7-task117a-contract-closure` 的 `0bbe34b`，只做两项术语与语义修补（A1 单候选失败不终止枚举的显式措辞、A2 词法规范化键/最终候选路径/真实文件系统路径三术语统一），不构成任何裁定。本轮（P2-R9）以 `task/p2-r8-project-model-language-resource-implementation` 的 `b711b68` 为基线，实现生产读取管线、真实 Schema 校验、路径安全校验、ProjectContext/迁移核心与 NLS 前端/IR 切片，并只补三个实现诊断码与实现层说明，仍不构成任何裁定。本轮（P2-R10）承接 P2-R9 末端 `d83b8cc`，按本轮 A1–A5 实现事实同步 §6.2.2 缺失叶子真实路径检查、§6.4 不可验证路径、§7.3 severity 与 Fatal 及退出码分层、§10.3 第 13–14 条，并交叉引用 B/C/D 实现契约（`NLS_SEMANTICS.md`/`NLS_CONVERSION.md`/`NLS_WRITEBACK_PLAN.md`），仍不构成任何裁定；来源可复核性见 §1.3 |
| 依赖 | Task118 LanguageUnit（117-B）、Task120 ProjectContext（117-C）、Task121 Validation（版本判定/装载器） |
| 引用来源 | 见 §1.3：`NLS_LANGUAGE_UNIT.md` / `ROADMAP.md` / `PROJECT_DEFINITION.md` 均**不能从公开远端复核**，仅作设计输入，不表述为已核实事实 |
| 效力 | 本文件是 Task117-A 的设计草案。它**不**构成批准、冻结、实现授权，也**不**改变任何 Gate；所有条目在被 Owner 书面批准并去掉 `-proposed` 之前均无约束力。 |

> 本文件不写生产 C#、不修改 `csproj`、不实现装载器、不触碰任何游戏文件。示例路径 `D:/Games/DELTARUNE` 为虚构占位，不代表任何真实机器布局。

## 1. 范围与非目标

### 1.1 本契约定义什么（117-A）

1. `project.json` 的**位置与发现规则**、顶层字段集合、每个字段的类型/必填性/默认值/约束/空值与非法输入处理。
2. **版本兼容策略（语法与语义分两层）**：JSON Schema 只校验 `schemaVersion` 的语法形态；缺失版本的宽容读、主版本支持范围、可接受次版本与写回规则属装载器语义（阶段 3）。`"2.0"` 必须先通过 Schema，再由语义层以 `nls-proj-version-unsupported` 拒绝。
3. **路径与数据源语义**：三类路径字段（`gameRoot`/`dataWin`/`mods[].path`）的基准与允许根、绝对/UNC/设备/盘符相对路径、`..` 文本级拒绝、重解析点、不存在/不可读/类型不符、外部 `data.win` 引用、项目根与 `.ntl/` 职责。自动探测边界（C-02）见 §6.5：默认关闭；允许检查集合是**有限、预先枚举**的候选列表（Steam 客户端安装目录 + `libraryfolders.vdf` 声明的全部库根）；候选集合在**检查任何候选之前**一次性确定，检查过程中不追加、不删除、不重排；集合内每个候选逐一只读检查，**全部检查完毕后才判定**——恰一个命中即采用，两个或更多不同词法规范化键命中时采用顺序第一个并报 `nls-proj-datasource-probe-multiple`，全部未命中即终止；不扫描未声明位置、不重试、不扩大；`--project-check` 始终不探测。
4. **Task117-A/B/C 的内容边界**与字段级依赖表。
5. **Project / EditorDocument / GameData 的所有权与生命周期**提案。
6. **诊断类别与诊断码**（复用 `nls-diagnostic/1.0.0-proposed` 信封）。
7. 与 Schema、示例、未来测试的**字段追溯表**。

### 1.2 本契约不定义什么（非目标）

| 不做 | 归属 |
|---|---|
| `languageUnits` 元素的稳定身份、排序、指纹、状态机 | Task118（117-B 集成） |
| ProjectContext 的完整视图模型、Session 管理、多项目编排 | Task120（117-C 接口边界） |
| 校验器的完整规则集、重复 id / 环检测、版本判定唯一实现 | Task121 |
| 迁移器、`--project-migrate` | Task122 |
| 生产类型、程序集、`csproj`、CLI 入口 | T2-1/T2-2（未排期） |
| 源文件写回、IR 序列化、运行时行为 | Phase 3+ |
| 游戏文件、存档、`dr.ini`、Mods 目录的任何写入 | 永久非目标（部署走既有事务协议） |

### 1.3 引用来源与可复核性（P2-R3 新增）

本草案引用四类本地来源。它们在本文写作时**不在 `origin/main` 的树中**，因此不能作为「已核实的公开基线」；其中的行号只是本地快照的定位提示，冲突时以文件实际内容为准。

| 来源 | 本修订使用的版本 | 公开远端可读 | 可复核凭据 | 复核条件 |
|---|---|---|---|---|
| `docs/contracts/NLS_LANGUAGE_UNIT.md` | 本地未跟踪文件（不在任何分支）；44,991 B / 427 行；SHA-256 `3c44f70e290bcc7251d09208561fab84c9787b51e18d679e60bbc64c49251899` | 否 | 本地文件哈希 | 该文件被提交并推送到公开分支后，按 blob 复核 |
| `docs/ROADMAP.md` | 本地分支 `task/p1-r2-r3` @ `ed73aeaa8c9eeb91df6d03304c0799d580c41814` 的 blob `2d1f5af1ca8a94094700187f19c9203c10f4dc64`；87,380 B / 959 行 | 否（分支未推送） | 本地 Git 对象 | 分支推送后按 blob 复核 |
| `docs/PROJECT_DEFINITION.md` | 本地未跟踪文件；12,001 B / 164 行；SHA-256 `e3e49916d3bcea44c511f5052ceed2c79f1892802da23ee14c882d5bddd95959` | 否 | 本地文件哈希 | 该文件被提交并推送到公开分支后，按 blob 复核 |
| `reports/*.md`（P2/RV 系列） | 本地 `reports/`；按仓库策略不提交 | 否 | — | 不适用，仅作背景，不作为事实来源 |

**结论**：本契约只把这些内容当作设计输入与行号定位。任何依赖这些来源的规则若与本契约、Schema 或示例冲突，以本契约的显式规则为准，并登记为 B/C 类待复核项。

## 2. 术语

| 术语 | 定义 |
|---|---|
| **Project** | 一个 `project.json` 所描述的翻译/Mod 工作单元；拥有数据源引用、语言单元声明与工具设置。 |
| **项目根（project root）** | 包含 `project.json` 的目录。相对路径一律以它为基准（§6.1）。 |
| **`.ntl/`** | 项目根下的**运行数据**目录（缓存、审计、锁、临时产物）。它不是项目文件的组成部分，`project.json` 不引用它，工具不得把它写入项目文件。 |
| **ProjectFile** | `project.json` 的内存表示（不可变快照）；不持有资源、不持有游戏数据。 |
| **EditorDocument** | Studio 打开项目后的编辑上下文；**借用** ProjectFile 与 GameData，不拥有它们。 |
| **GameData** | 从 `data.win` 解析出的只读游戏数据视图；由宿主加载并在进程级缓存。 |
| **ProjectHost** | 打开项目、持有写锁并提供 Session 的宿主抽象（本契约暂用名；NLU BL-02 定义 Project/ProjectSnapshot/ProjectSession/ProjectContext 四型，命名冲突与取舍见 B-10）。 |
| **Session** | 一次打开/检查/关闭的生命周期边界；借用视图，不负责释放被借用的对象。 |

## 3. 项目文件位置与发现

| 规则 | 提案 | 依据/状态 |
|---|---|---|
| 文件名 | 固定 `project.json`（小写，无变体） | A-01（实施者可定） |
| 位置 | 项目根下的 `project.json`；**不向上搜索**，不读父目录同名文件 | A-01 |
| 显式优先 | 调用方显式给路径时以显式路径为准；未给时以「当前目录是否存在 `project.json`」判定，不递归探测 | A-05 的延伸 |
| 多项目 | 一个进程可打开多个项目，每个项目独立；不共享可变对象 | 117-C |
| `index/` | `index/*.json` 不是项目文件的真相来源；装载项目**不得**依赖或写回它（NLU BL-07，本地不可复核，见 §1.3） | 既有 Proposed 基线 |

`.ntl/` 的写入内容与格式不属于本契约（属于锁/审计/缓存各自契约）。本契约只规定：**`project.json` 不声明、不引用 `.ntl/` 的路径；`.ntl/` 不出现在提交的仓库文件中。**

### 3.1 项目文件编码与 BOM 读取层边界（P2-R7 新增）

`project.json` 的规范编码是 **UTF-8（无 BOM）**。读取分为两层，职责不得混入 `JsonText`：

| 层 | 职责 | 失败诊断 |
|---|---|---|
| 文件字节读取层（装载器实现） | 打开文件、读取字节、按 UTF-8 解码、**剥离开头单个 BOM（U+FEFF）**、把纯 `string` 交给文本解析层 | 打不开 → `nls-proj-io-read`；非法 UTF-8 字节序列 → `nls-proj-file-encoding`（error，exit 3） |
| 文本解析层（`JsonText.Read`） | 只接受 `string`；不读文件、不检测/不剥离 BOM；按严格 JSON 语法解析（C-08） | 文本以 U+FEFF 开头 → `nls-proj-json-malformed`（error，exit 3）；不得在文本层静默剥离 |

- **规范写入**：UTF-8、无 BOM、LF 换行。写回必须保证文件开头不出现 BOM；读取时剥离过 BOM 的文件在写回后 BOM 消失，属预期差异（编辑器应在保存前提示，而不是静默改写语义）。
- **读取宽容度**：允许读取「UTF-8 + 开头一个 BOM」的文件，因为编辑器与第三方工具可能写入 BOM；**只在文件开头剥离一次**。U+FEFF 出现在文件其它位置属于非法 JSON 文本，由文本层报 `nls-proj-json-malformed`。
- **不进入 `JsonText`**：`JsonText.Read(string?)` 保持纯文本函数（当前实现如此），不新增 `Read(byte[])`/`ReadFile`；BOM 处理属装载器读取层。若未来需要合并读取与解析，必须另立接口决策，不得改变本函数语义。
- **读取层接口设计建议（不构成批准）**：字节读取层的最小接口（输入/输出/解码/IO 失败映射）见 `PROJECT_MODEL_DECISIONS.md` C-08「建议的字节读取层接口」；本契约不规定类型名与签名，待实现评审。
- **实测（2026-12-08；.NET 9.0.320；临时控制台程序链接 `builder/JsonText.cs` 源码，`JsonText.Read` 未修改）**：

| # | 输入 | 实际结果 |
|---|---|---|
| T1 | 普通 UTF-8 文本 `{ "a": 1 }` | `OK`（通过） |
| T2 | 解码后字符串 = U+FEFF + `{"a":1}`（BOM 后紧跟合法 JSON） | `json-syntax`，行列 1:1；消息 `'0xEF' is an invalid start of a value. LineNumber: 0, BytePositionInLine: 0.` |
| T3 | 字符串仅含 U+FEFF | `json-syntax`，行列 1:1（**不是** `json-empty-text`：`Trim()` 不剥离 U+FEFF） |
| T4 | 空字符串 | `json-empty-text` |
| T5 | `{ ` + U+FEFF + `"a": 1}`（U+FEFF 出现在属性名之前） | `json-syntax`，行列 1:3；消息 `'0xEF' is an invalid start of a property name. Expected a '"'. LineNumber: 0, BytePositionInLine: 2.` |
| T6 | 两个空格 + U+FEFF + `{}` | `json-syntax`，行列 1:3（前导空白不会使 U+FEFF 变成合法） |
| T7 | 带 UTF-8 BOM 的文件经 `File.ReadAllText(path)` 读取后传入 | `OK`（首字符为 `{`；.NET 文件读取已剥离 BOM） |
| T8 | 同一文件经 `Encoding.UTF8.GetString(File.ReadAllBytes(path))` 解码后传入 | `json-syntax`，行列 1:1（首字符为 U+FEFF） |
| T9 | 同一文件经 `new UTF8Encoding(false, true).GetString(...)` 严格解码后传入 | `json-syntax`，行列 1:1（严格解码不剥离 BOM） |
| T10 | 无 BOM 文件经 `File.ReadAllText` 读取 | `OK`（通过） |

**结论**：BOM 是否进入 `JsonText` 只取决于字节读取层用 `File.ReadAllText`（剥离）还是手工解码（不剥离）；因此契约要求**读取层负责剥离**，文本层对「以 U+FEFF 开头」的输入保持拒绝，不静默宽容。

- **对编辑器/迁移器/第三方工具的影响**：
  - 编辑器保存应写 UTF-8 无 BOM；打开带 BOM 的旧文件必须成功（读取层剥离）；保存后 BOM 消失应在保存前提示。
  - 迁移器（Task122）读写旧文件时同样走读取层；BOM 不得作为文本内容参与 diff 或哈希。
  - 第三方工具写出 BOM 仍可读；写出 UTF-16/ANSI 等非 UTF-8 编码时应报 `nls-proj-file-encoding`（读取层），而不是让文本层报 `json-syntax`。
- **未决**：读取层是否应接受 UTF-16 BOM（`FF FE`/`FE FF`）尚未裁定；本轮实测只覆盖 UTF-8，推荐拒绝 UTF-16。该问题登记在 DECISIONS C-08，**C-08 仍为 Proposed、未裁定**。

## 4. 顶层结构与字段

### 4.1 字段总表

S = Schema 结构校验（`project.schema.json`，阶段 2），L = 装载器语义校验（Task 121 实现，阶段 3），— = 不适用。阶段顺序见 §5.2。

| 字段 | JSON 类型 | 必填 | 默认值 | S 约束 | L 语义 | 缺失/空值/非法 | 诊断码 | 依据/待裁定 |
|---|---|---|---|---|---|---|---|---|
| `schemaVersion` | string | 读：否；写：是 | 缺失→`"1.0"` + warning | `^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$`，1–16 字符（**仅语法**） | 主版本必须为 1；缺失宽容读；minor 未知只 warning（阶段 3） | 缺失=宽容读；非字符串/语法非法=拒绝；major≠1=拒绝 | `nls-proj-version-{missing,legacy,minor-unknown,unsupported,malformed}` | §5；B-01/C-01 |
| `id` | string | 是 | 无 | `^[a-z0-9][a-z0-9._-]*$`，1–64 | 稳定身份；跨项目唯一性由 121 检查 | 缺失=拒绝；大写/空格/Unicode=拒绝 | `nls-proj-id-invalid` | A-08；C-05 |
| `displayName` | string | 是 | 无 | 1–128 字符 | 非空白，无控制字符；可本地化 | 缺失/空串/纯空白=拒绝 | `nls-proj-field-invalid` | A-09 |
| `dataSource` | object | 是 | 无 | 见 §4.5 | 见 §6 | 缺失=拒绝；`kind` 非法=拒绝 | `nls-proj-datasource-unresolved`（`kind` 非法→`nls-proj-field-invalid`） | C-02 |
| `languageUnits` | array | 否 | `[]` | 元素为 opaque object（117-A） | 117-B 定义元素语义；117-A 只保留 | 非数组=拒绝；元素非 object=拒绝 | `nls-proj-field-type` | 117-B；C-06 |
| `mods` | array | 否 | `[]` | 元素 `{path, enabled?}`，`path` 为项目相对路径 | `enabled` 缺省 true（不因此回写）；mod 加载语义不属本契约 | 非数组/元素缺 path=拒绝；绝对路径/穿越=拒绝 | `nls-proj-mod-path-absolute` / `nls-proj-path-escape` / `nls-proj-path-missing` | §6.1/§6.3；C-02；Task 83 属 Phase 3 |
| `settings` | object | 否 | `{}` | 已知键：`autoDetectDataSource` boolean | 未知键保留；不因默认值回写 | 非 object=拒绝 | `nls-proj-field-type` | A-03、A-12；C-02 |

**Schema 附加上限（防滥用，实现可保留）**：`languageUnits`/`mods` 的 `maxItems: 100000`；`dataWin`/`mods[].path` 的 `maxLength: 512`；`dataWinPath` 的 `minLength: 5`；`dataSource`/`settings` 层 `additionalProperties: true`（未知子键保留）。JSON Schema 的 `default` 是注释性关键字，默认值属装载器语义，不构成回写。

顶层未知字段：**允许**（`additionalProperties: true`），读取保留、写回不丢弃（§4.9）。这保证向前兼容：较新工具写入的新字段在旧工具打开后不会被静默删除。

### 4.2 `schemaVersion`

- `schemaVersion` 的校验被明确拆为两层，两层不得互相替代：

- **语法层（JSON Schema，阶段 2）**：只检查「出现时」是否为 JSON 字符串、长度 1–16、是否匹配 `^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$`（`major.minor`，无前导零、无第三段、无 `v` 前缀、非空）。Schema **不**判断主版本是否受支持：`"2.0"`、`"0.9"` 都能通过 Schema。
- **语义层（装载器，阶段 3）**：判断缺失宽容读、`major` 是否等于 1、`minor` 是否大于已知次版本、写回形态。

规则：

- 类型：规范形态为字符串 `"major.minor"`（例 `"1.0"`）。不使用 JSON 数字作为规范写入形态：数字无法区分 `1.10` 与 `1.1`，浮点解析在跨语言实现中不稳定（B-01、C-01）。
- 当前支持：`major = 1`、`minor = 0`（本草案唯一已知次版本）。
- 写入：新建项目写 `"1.0"`；保存既有项目时保留其未知 minor（不静默降级，见 §5.4）。
- 旧整数 `1`：仅读层接受，视为 `"1.0"` 并记录 `legacyIntegerVersion = true`。归一在 Schema 校验**之前**完成（§5.2 阶段 1）；Schema 本身仍声明 `type: string`，因此「raw 整数 1 直接跑 Schema 会 `type` 失败、阶段 1 归一后通过」是**预期次序**，不是契约矛盾。整数 1 的例外仅限读层；新写入必须是字符串。
- 更高主版本（`"2.0"`、`"0.9"`）：Schema 通过；阶段 3 拒绝，不猜测迁移，`nls-proj-version-unsupported`（error，exit 3）。
- 非法形态：在 Schema 层被拒绝（`pattern`/`minLength`/`maxLength`/`type`），诊断 `nls-proj-version-malformed`（error，exit 3）。至少包括 `"1.0.0"`、`"v1"`、`""`、`"01.0"`、`"1."`、`".1"`、`"1.00"`、字符串 `"1"`、`1.5`、`true`、`null`、`[]`、`{}`，以及长度超过 16 的版本串。

### 4.3 `id`

- 稳定身份：从创建那一刻起不变；`displayName`、目录名、时间戳都不是 id 的来源，也不得在重命名时改变实体。
- 约束：小写 ASCII、首字符为字母或数字、允许 `.` `_` `-`、长度 1–64。不接受 Unicode、空格、路径分隔符、控制字符（A-08）。
- 唯一性：同一进程内打开的两个项目不得有相同 `id`（Task 121 检查，schema 无法表达）；跨机器/跨仓库的全局唯一性**不**保证（C-05）。

### 4.4 `displayName`

- 必填、非空、≤128 字符；允许 Unicode；不允许纯空白或含控制字符（装载器校验；A-09）。
- 仅用于显示；不得作为路径、锁名、缓存键或身份的一部分。

### 4.5 `dataSource`

| 子字段 | 类型 | 必填 | 约束 |
|---|---|---|---|
| `kind` | string | 是 | `"steam"` 或 `"custom"`；1.x 不新增取值 |
| `gameRoot` | string | 条件必填（`custom` 时与 `dataWin` 至少一个；`steam` 可省略） | 项目根相对或绝对路径；**游戏安装目录允许位于项目根之外**（显式绝对路径，标记 `portabilityRisk`）；禁 UNC/设备前缀、盘符相对、任何含 `..` 的文本；长度 ≤512；规则见 §6.1 |
| `dataWin` | string | 否 | 显式 `data.win` 路径（项目根相对或绝对；绝对允许指向项目根之外的安装）；末段必须以 `.win` 结尾；禁 UNC/设备前缀、盘符相对、任何含 `..` 的文本；缺省时解析 `<gameRoot>/data.win` |

- `kind = "steam"`：`gameRoot` 缺省时，**仅当 `settings.autoDetectDataSource = true`** 才允许按标准 Steam 库布局推导 `gameRoot`（Steam 启动 URI `rungameid/1671210`，App ID 1671210，即 `steamapps/common/DELTARUNE`）；推导**只读**，不写注册表、不改游戏目录；不探测任意磁盘或用户目录，失败不得扩大范围。允许检查的候选集合（Steam 客户端安装目录 + `libraryfolders.vdf` 声明的全部库根）、枚举顺序、最终路径去重与终止条件见 §6.5 第 3–6 条。
- `kind = "custom"`：必须至少给出 `gameRoot` 或 `dataWin` 之一（Schema 条件约束，见 §10.1）；装载器验证路径存在、可读与类型，并在缺省 `dataWin` 时解析 `<gameRoot>/data.win`。
- 绝对路径的语义：它声明「游戏安装位于项目根之外」，因此**不**要求最终路径在项目根内；只读、禁 `..` 文本、禁 UNC/设备前缀。相对路径的最终路径必须在项目根内（§6.1）。
- 两者都不复制游戏文件进项目；项目文件只保存引用（与「vanilla 永不修改」一致）。
- 安全取舍与产品取舍分开表述：**安全性** = 禁 `..` 文本、禁 UNC/设备前缀、相对路径不得逃出项目根、只读不写；**产品行为** = 是否允许绝对路径（本草案允许，游戏安装可在项目根外）、是否自动探测（C-02）。

### 4.6 `languageUnits`

- 117-A：只保证它是一个数组、元素是不透明对象，读取后原样保留（写回不得丢失）。
- 117-B：元素结构（`unitId`、`kind`、来源、排序、指纹）由 Task118 契约拥有；本文件中的 `{"unitId","kind"}` 示例仅是**占位演示**，不是已定义的正式字段。
- 空数组与字段缺失等价（均视为「未声明语言单元」）。

### 4.7 `mods`

- 每项：`path`（必填，项目相对路径，指向 `mods/` 下的目录或 `.ntlmod`）+ `enabled`（可选，缺省 true）。
- 本契约**不**定义 mod manifest 校验、加载顺序、依赖解析、启用/禁用副作用；那些属于 Task 83 / Phase 3。
- `enabled` 缺省为 true 是**读取语义**；装载器不得因为「默认了 true」就回写文件（避免无意义 diff）。

### 4.8 `settings`

- 对象；已知键 `autoDetectDataSource`（boolean，默认 false）（A-12；C-02）。
- 未知键必须保留（A-03）。设置变更必须显式保存，不在装载时回写。
- `autoDetectDataSource` 只对 `kind = "steam"` 且 `dataSource.gameRoot` 缺省时生效；默认 false；即使为 true，探测范围也仅限 §6.5 定义的有限允许检查集合（Steam 客户端安装目录 + `libraryfolders.vdf` 声明的全部库根，按词法规范化键（§6.2.1）去重后检查；允许检查集合不等于扩大搜索），不扫描任意磁盘或用户目录，失败不扩大范围。
- `--project-check` **始终不探测**（即使该键为 true，无例外）、不写盘；探测只允许在显式加载路径中只读执行（§6.4/§6.5）。

### 4.9 未知字段的保留与写回

1. 读取：未知字段进入「保留集合」，装载器不得因其存在而失败（`nls-proj-unknown-field`，severity `hint`）。
2. 写回：保留集合原样写回（同名字段更新值，未知字段不动）。写回策略（逐字段更新 vs 完全重写）属 C-04，本契约推荐前者。
3. 拒绝：未知字段**不能**用于绕过已知字段校验（例如用 `"dataSource2"` 规避 `dataSource` 校验）；未知字段不参与装载决策。
4. 冲突：若未来版本把某个保留字段提升为正式字段，写回时以正式字段规则为准，并在 `nls-proj-unknown-field` 的 `relatedInformation` 中记录一次提示。

## 5. 版本兼容策略

### 5.1 判定表

| 输入形态 | Schema（阶段 2） | 装载器（阶段 3） | 读行为 | 写行为 | 诊断 | 退出码 |
|---|---|---|---|---|---|---|
| `schemaVersion` 缺失 | 通过（Schema 不 required） | 宽容读 | 视为 `"1.0"`，继续 | 写入 `"1.0"` | `nls-proj-version-missing`（warning） | 0 |
| `"1.0"`（当前） | 通过 | 接受 | 正常 | 写 `"1.0"` | 无 | 0 |
| `"1.<minor>"`，未知 minor > 0 | 通过 | warning | 按 v1 规则读 | 保留原 minor，不降级 | `nls-proj-version-minor-unknown`（warning） | 0 |
| 整数 `1`（旧提案形态） | raw 为 `type` 失败；阶段 1 归一后通过（§5.2） | 接受 | 视为 `"1.0"`，记录 legacy 标记 | 写 `"1.0"`（字符串） | `nls-proj-version-legacy`（info） | 0 |
| 更高主版本（`"2.0"`、`"0.9"`） | **通过**（仅语法） | **拒绝**，不猜测迁移 | 拒绝 | 不写 | `nls-proj-version-unsupported`（error） | 3 |
| 非法形态（`"1.0.0"`、`"v1"`、`""`、`"01.0"`、`"1."`、`".1"`、`"1.00"`、字符串 `"1"`、`1.5`、`true`、`null`、`[]`、`{}`） | **拒绝**（`pattern`/`minLength`/`maxLength`/`type`） | 不执行 | 拒绝 | 不写 | `nls-proj-version-malformed`（error） | 3 |

退出码映射复用 `nls-diagnostic/1.0.0-proposed` §6.3（NLU，本地不可复核，见 §1.3）：`error > 0 → 2`（可加载但有问题）／契约/IO/锁失败 → 3。版本拒绝属于「无法安全加载」，故为 3（B-02）。

### 5.2 校验阶段与调用顺序（P2-R3 新增）

读取一个项目文件时，实现必须按以下固定顺序执行；任何阶段失败都不得跳到下一阶段：

| 阶段 | 动作 | 失败诊断/出口 |
|---|---|---|
| 0 | 读取文件并解析 JSON 文本 | `nls-proj-json-malformed`（error，exit 3）或 `nls-proj-io-read`（error，exit 3） |
| 1 | **legacy 归一**：仅当 `schemaVersion` 是 JSON 整数 `1` 时，改写为字符串 `"1.0"` 并记录 `legacyIntegerVersion = true`、`nls-proj-version-legacy`（info） | 无法归一的形态不在此阶段处理 |
| 2 | **Schema 结构校验**（`project.schema.json`，Draft 2020-12）：`schemaVersion` 在此只做**语法/类型/长度**；`"2.0"`、`"0.9"` 通过本阶段进入阶段 3；raw 整数 `1` 已在阶段 1 归一 | 结构/语法错误映射为 `nls-proj-field-type` / `nls-proj-field-invalid` / `nls-proj-version-malformed` / `nls-proj-required-field-missing` 等（exit 3） |
| 3 | **装载器语义校验**（Task 121）：版本语义（缺失宽容读、minor warning、**`major ≠ 1` → `nls-proj-version-unsupported`**）、id 唯一性、路径规范化/包含/重解析点、数据源解析、mods 包含性 | 对应 `nls-proj-*`（error → exit 3） |
| 4 | **写回规则**：写入必含 `"1.0"`；未知 minor 保留；默认值不回写；未知字段保留 | 写失败 → `nls-proj-io-*` |

**为什么阶段 1 必须在阶段 2 之前**：Schema 把 `schemaVersion` 声明为 `type: string`；若先跑 Schema，旧提案的整数 `1` 会在结构层被拒绝，legacy 兼容就无法实现。阶段 1 是一次**只针对 `schemaVersion` 一个字段**的归一化，不得推广到其他字段（其他字段的整数/字符串差异仍按 Schema/装载器判定）。**`"2.0"` 不需要任何归一**：它本来就是合法字符串，通过 Schema 后由阶段 3 判定为 unsupported——这是本轮 R3-A 修复的核心次序。

**Schema 与装载器的分工**：Schema 只表达可机器判定的结构约束与版本**语法**；缺失版本的宽容读、minor 语义、**主版本支持范围**、路径存在性/可读性/重解析点、唯一性等由阶段 3 负责（§10.3）。实现不得用「Schema 通过」代替阶段 3，也不得把「Schema 接受 `2.0`」误读为版本可用。

### 5.3 缺失版本的宽容读与 Schema 的关系

Schema 允许省略 `schemaVersion`（只约束「出现时」的形态），也**不**限制主版本号（`^1\.` 这类前缀约束会把 `2.0` 变成语法错误，与本契约的语义分层矛盾）。宽容读与主版本支持范围都是**装载器语义**；把缺失写成 Schema 必填、或把 `^1\.` 写进 Schema，都会让「宽容读」和「`2.0` → unsupported」与机器校验互相矛盾。写入形态由装载器保证必含 `"1.0"`——这是 Schema 表达不了的「写时规则」，列为实现验证项（§10.3）。

### 5.4 写回不降级

读取 `"1.3"` 的项目，保存时保留 `"1.3"`（同时写回保留字段），不得静默改写成 `"1.0"`——降级写回会让较新工具写入的语义丢失，且用户无法看出文件被改写。若必须降级（例如用户显式选择「导出为 v1.0」），那是 Task122 迁移器的显式操作，不是 117-A 的默认行为。逐字段更新 vs 完全重写的取舍属 C-04（见 §4.9）。

### 5.5 `schemaVersion` 三种形态的兼容影响（供 C-01 裁定）

| 方案 | 规范写入 | 读取兼容 | 优点 | 兼容影响 | 受影响 Task |
|---|---|---|---|---|---|
| **A. 字符串 + 整数 1 legacy（当前草案推荐）** | `"1.0"`（`major.minor`） | 整数 `1` → 视为 `"1.0"`（§5.2 阶段 1） | 可表达未知 minor；可与 NLU §7 的「保留未知 minor」衔接；旧提案文件可直接打开；Schema 只做语法，`2.0` 的语义拒绝不依赖 Schema | Schema 必须允许阶段 1 先归一（Schema 本身仍声明 `type: string`）；写回会把整数 1 改写为字符串（文件差异需提示）；`2.0` 由阶段 3 拒绝，错误层需可区分 | 117-A（读层）、121（判定函数）、122（迁移器会把旧形态规整为字符串） |
| **B. 纯整数 1** | `1` | 只接受整数 1 | 与 NLU §7 现行表述（`project.json schemaVersion = 1`）字面一致 | 无法表达次版本；未来兼容只能新增字段或提升主版本；与「未知 minor 保留」策略冲突 | 121（版本函数改为整数）、122（迁移语义）、Schema 与全部示例（当前 11 个）重写 |
| **C. 纯字符串（拒绝整数 1）** | `"1.0"` | 只接受字符串；整数 1 视为 malformed | 实现最简单、Schema 无需阶段 1 | 旧提案文件（整数 1）会被拒绝，需要迁移器或用户手工改文件；与「宽容读」承诺冲突 | 117-A、122（迁移入口必须存在） |

**结论**：本草案仍推荐 A，但 **C-01 未裁定**。本轮已把「版本语法」与「版本语义」在 Schema/装载器之间分层，这是 A 方案下也必须成立的实现次序；它**不**等于批准 A，也不预设 B/C 被否决。在 Owner 书面裁定前，Schema、阶段 1 归一、本表与 §5.6 矩阵均视为暂定实现，任何选择都必须同步修改 §5.1/§5.2/§5.6、Schema 与示例，并登记到 Task 121/122。

### 5.6 版本矩阵：Schema 语法失败 vs 装载器语义拒绝（P2-R3 第二轮新增）

本表是本轮修复的验收核心：同一份 `schemaVersion` 输入，必须能明确判定它失败在哪一层。矩阵共 **22 个用例**，由校验脚本逐条断言（§10.4）。「Schema」列取阶段 2 的结果；「装载器」列取阶段 3 的语义结果；整数 `1` 的 Schema 结果区分「raw」与「阶段 1 归一后」。

| # | 输入 | Schema（阶段 2） | 装载器（阶段 3） | 诊断 / 严重度 / 退出码 |
|---|---|---|---|---|
| 1 | 缺失 | 通过 | 宽容读 | `nls-proj-version-missing` / warning / 0 |
| 2 | `"1.0"` | 通过 | 接受 | 无 / — / 0 |
| 3 | `"1.3"` | 通过 | minor warning | `nls-proj-version-minor-unknown` / warning / 0 |
| 4 | `"1.10"` | 通过 | minor warning | 同上 / warning / 0 |
| 5 | 整数 `1` | raw `type` 失败；阶段 1 归一后通过 | legacy 接受 | `nls-proj-version-legacy` / info / 0 |
| 6 | `"2.0"` | **通过** | **unsupported 拒绝** | `nls-proj-version-unsupported` / error / 3 |
| 7 | `"0.9"` | **通过** | **unsupported 拒绝** | 同上 / error / 3 |
| 8 | `"1.0.0"` | `pattern` 失败 | 不执行 | `nls-proj-version-malformed` / error / 3 |
| 9 | `"v1"` | `pattern` 失败 | 不执行 | 同上 |
| 10 | `""` | `minLength`（或 `pattern`）失败 | 不执行 | 同上 |
| 11 | `"01.0"` | `pattern` 失败 | 不执行 | 同上 |
| 12 | `"1."` | `pattern` 失败 | 不执行 | 同上 |
| 13 | `".1"` | `pattern` 失败 | 不执行 | 同上 |
| 14 | `"1.00"` | `pattern` 失败 | 不执行 | 同上 |
| 15 | 字符串 `"1"` | `pattern` 失败 | 不执行 | 同上 |
| 16 | `2`（整数） | `type` 失败 | 不执行 | 同上 |
| 17 | `1.5`（数字） | `type` 失败 | 不执行 | 同上 |
| 18 | `true` | `type` 失败 | 不执行 | 同上 |
| 19 | `null` | `type` 失败 | 不执行 | 同上 |
| 20 | `[]` | `type` 失败 | 不执行 | 同上 |
| 21 | `{}` | `type` 失败 | 不执行 | 同上 |
| 22 | `"1.0000000000000000"`（19 字符） | `maxLength` 失败 | 不执行 | 同上 |

**判定纪律**：第 6/7 行是本轮修复目标——若某实现对 `"2.0"` 报 `malformed`（Schema 或语法错误），即为**实现错误**，不是契约允许的变体。第 5 行的 raw `type` 失败同样不是矛盾：契约规定阶段 1 在阶段 2 之前（§5.2）。C-01 若改选其他版本形态，本表与 Schema、示例必须整体重写，届时不得把本表当作已批准事实。

## 6. 路径、数据源与安全边界

### 6.1 三类路径字段的基准、允许根与绝对路径规则

`project.json` 中有三类路径字段，规则不同，不得用一条含混规则统一处理：

| 字段 | 相对路径基准 | 允许绝对路径 | 允许根（最终解析后的路径必须满足） | 越界判定 |
|---|---|---|---|---|
| `dataSource.gameRoot` | 项目根 | **允许**（游戏安装可在项目根之外） | 相对：项目根内；绝对：**该绝对路径自身**（不在项目根内是合法用例） | 相对路径解析后逃出项目根 = `nls-proj-path-escape`；绝对路径不做项目根包含检查，但必须通过结构规则与存在/类型/可读检查 |
| `dataSource.dataWin` | 项目根 | **允许**（外部安装的显式 `data.win`） | 相对：项目根内；绝对：该绝对路径自身 | 同 `gameRoot`；另需末段 `.win`、必须是文件 |
| `mods[].path` | 项目根 | **禁止** | 项目根内（目录或 `.ntlmod` 容器） | 绝对路径 = `nls-proj-mod-path-absolute`；解析后逃出项目根 = `nls-proj-path-escape` |

规则说明：

1. **「游戏安装目录必须在项目根内」是错误规则**：项目可以位于任意工作目录，而游戏安装在 Steam 库或用户自选目录；因此 `gameRoot`/`dataWin` 的**绝对路径**允许指向项目根之外。这是产品语义，不是安全漏洞——它们是**只读输入**（§6.4）。
2. `mods[].path` 必须是项目根内相对路径：mod 是项目资产，允许项目根外路径会让项目无法自包含，也会扩大写入/部署影响面。
3. 相对路径一律以项目根为基准，不以进程当前目录或仓库根为基准。
4. 任何路径字段都禁止：UNC 前缀（`\\server\share`）、设备前缀（`\\?\`、`\\.\`）、盘符相对（`C:foo`）、以及任何包含连续两个点 `..` 的文本（§6.3）。
5. `dataSource.kind = "custom"` 时，`gameRoot` 与 `dataWin` 至少给出一个（Schema 条件，见 §10.1）；`kind = "steam"` 时 `gameRoot` 可缺省（按 §6.4 探测）。

### 6.2 规范化路径、最终路径、真实路径与重解析点

路径处理分三层实现，且**安全判定只认真实路径**。C-02 探测去重使用的是另一套更窄的**词法规范化键**（§6.2.1），它不访问文件系统，也不得用于安全判定。

| 阶段 | 定义 | 实现要求 |
|---|---|---|
| 规范化路径（文本层） | 将分隔符统一为 `/`、删除空段与 `.` 段、保留盘符与前导 `/`；不访问文件系统 | 读入接受 `\`，写回统一 `/`；`..` 在文本层直接拒绝（§6.3），不进入解析 |
| 最终路径（解析层） | 以项目根（相对路径）或原样（绝对路径）为基准调用 `Path.GetFullPath` 得到的绝对路径 | 必须检查结果不越过允许根（相对路径用「带分隔符边界 + 大小写按宿主文件系统」比较，不能只用 `StartsWith`） |
| 真实路径（文件系统层） | 对已存在的目标解析 junction/symlink 后的实际路径（`GetFinalPathNameByHandle` 或逐段检查 `FileAttributes.ReparsePoint`） | 相对路径：真实路径必须仍在**项目根的真实路径**内；否则 `nls-proj-path-escape`。绝对 `gameRoot`/`dataWin`：允许本身是重解析点（用户显式声明），但必须报告 `nls-proj-path-reparse`（info），且不得因重解析点改变「只读」语义 |

#### 6.2.1 C-02 去重用的词法规范化键（P2-R7 新增）

C-02 的候选去重（§6.5 第 4 条）只使用**词法规范化键**。它与上表的「规范化路径 / 最终路径 / 真实路径」都不同：不访问文件系统、不展开 junction/symlink/reparse point、不做 `Path.GetFullPath`，只把候选文本转换为可比较字符串。

| 规则 | 行为 | 例 |
|---|---|---|
| R1 分隔符统一 | `\` 与 `/` 均视为分隔符，统一为 `/` | `<drive>:\Steam\steamapps` → `<drive>:/Steam/steamapps` |
| R2 大小写不敏感 | 比较键按不区分大小写处理（Windows 上 Steam 库路径通常不区分大小写） | `<drive>:/STEAM/...` 与 `<drive>:/steam/...` 同键 |
| R3 重复分隔符折叠 | 连续分隔符合并为一个 | `<drive>:/Steam//steamapps///common` → `<drive>:/Steam/steamapps/common` |
| R4 空段与 `.` 段删除 | 删除空段与 `.` 段 | `<drive>:/Steam/./steamapps` → `<drive>:/Steam/steamapps` |
| R5 尾部分隔符去除 | 去掉末尾 `/`（根除外） | `<drive>:/Steam/steamapps/common/DELTARUNE/` → `<drive>:/Steam/steamapps/common/DELTARUNE` |
| R6 盘符处理 | 保留盘符字母与冒号，盘符大小写归一 | `d:/Games` → `D:/Games` |
| R7 相对/非绝对候选拒绝 | 不是「盘符 + `/`」或「以 `/` 开头的绝对形态」的候选不参与去重，直接判为无效候选（不检查、不追加） | `steamapps/common/DELTARUNE` → 无效候选 |

**边界声明**：

- 词法规范化**只**用于「同一候选是否重复」与稳定顺序，**不是**路径解析、**不是**存在性检查、**不是**路径安全判定；不得用它替代 §6.1–6.3 的允许根/真实路径检查（§6.5 第 12 条仍适用），也**不得以词法去重代替路径安全检查**。
- 不解析 junction/symlink/reparse point，也不因词法规范化改变探测范围：两个词法键不同的路径即使真实指向同一目录，仍视为两个候选（各自只读检查、多命中按不同词法规范化键计）；两个词法键相同的候选只检查一次。
- 不把网络路径纳入候选（UNC 候选按 §6.1 已被拒绝，不进入候选集合）。
- **未决（不虚构平台保证）**：词法键在大小写敏感文件系统上是否仍按不区分大小写比较，属平台行为问题；本契约只声明它用于 Steam 库场景的确定性去重，不声称跨平台语义一致。若未来支持其它平台，需在 Task121 重新裁定。

**重解析点规则**：

- 相对路径（含 `mods[].path`）：文本解析 + 最终路径检查之后，还要在打开前/打开时确认没有经 junction/symlink 跳出项目根真实路径；检测到跳出 = 拒绝（`nls-proj-path-escape`），不得只依赖文本中的 `..`。
- 绝对路径（`gameRoot`/`dataWin`）：不要求位于项目根内，因此「跳出项目根」不是错误；但仍必须报告实际重解析情况，供用户判断是否指向预期安装。
- 本契约**不**实现上述检查；它们是 Task 121 装载器的实现验证项（§10.3）。本文件只定义判定语义与诊断码。

#### 6.2.2 缺失叶子的真实路径检查（P2-R10 实现事实）

当目标路径的**叶子不存在**（`mods[].path` 指向的 mod 目录或文件缺失、`gameRoot`/`dataWin` 缺失）时，真实路径解析无法对叶子本身取句柄。实现必须遵守：

1. **交出最深已解析前缀**：真实路径解析对不存在的叶子不返回「未解析」，而是返回已解析到的最深**已存在**前缀（父目录）及其句柄解析结果；调用方据此继续做包含检查，不得把「叶子缺失」当作跳过安全检查的理由。
2. **父目录逃逸仍拒绝**：父目录的真实路径若不在项目根真实路径内（经 junction/symlink/reparse point 跳出），仍必须拒绝为 `nls-proj-path-escape`（error，fatal，exit 3），即使叶子本身缺失。
3. **缺失与访问失败区分**：叶子缺失且父目录安全 → `nls-proj-path-missing`（`mods[].path` 缺失记 info，见 §7.2；`gameRoot`/`dataWin` 缺失记 error）；父目录或路径链上任一段**无法解析**（句柄/属性读取失败、权限拒绝、reparse 目标不可解析、IO 错误）→ `nls-proj-path-unreadable`（error，fatal），不得降级为 `missing`，也不得视为通过。
4. **不得用词法键作安全判据**：§6.2.1 的词法规范化键只用于 C-02 候选去重，不参与本小节的包含判定；包含判定必须使用真实文件系统路径（§6.2 第三行）。
5. **无法判定即拒绝**：宿主不提供可靠的真实路径或重解析信息时，按「不可验证」失败关闭（fatal），不得回退到纯文本判定。
6. **缺失目标的最近已存在前缀必须是目录**（P3-R1 Task121 修复项，Proposed，未冻结）：叶子缺失时，返回的最深已存在前缀本身必须是**目录**。若路径上的某个已存在前缀是**普通文件**（即路径「穿过」一个普通文件），则不属「缺失叶子」，而是独立的不可解析条件 → `nls-proj-path-parent-not-directory`（error，fatal，exit 3）；该判定对全部角色一致，`mods[].path` 也不得降级为 info。理由：普通文件没有子项，这类路径在任何机器上都不可能解析成功；若当作「缺失可接受」，契约就会接受一个永远无法指向 mod 的位置。

实现落点（P2-R10，P3-R1 修订）：`builder/ProjectPathValidation.cs` 的 `ResolveReal`/`ValidateOne` 与本小节一致；第 6 条由 `RealPathStatus.ParentNotDirectory` 实现。以上只记录本轮实现事实，不构成本契约任何条目的批准。
### 6.3 `..` 的策略：文本级拒绝（更严格）

本契约选择**「拒绝任何包含连续两个点 `..` 的文本」**（文本级），而不是「只拒绝 `..` 路径段」（段级）。

理由：

1. 文本级规则可以在 JSON Schema 中完整表达，Schema 与装载器语义一致，不会出现「Schema 通过、装载器拒绝」的分歧；
2. 跨平台/跨工具实现（Windows 反斜杠、POSIX 斜杠、URL 编码、大小写与 Unicode 归一）中，「哪些字符构成一个路径段」的判定容易产生绕过；文本级规则没有解释空间；
3. 诊断是确定性的：同一字符串在任何实现中都得到同一结论。

**产品影响（必须接受）**：合法但包含连续两个点的文件名/目录名（例如 `a..b`、`notes..txt`）会被拒绝，即使它并不构成路径穿越。用户需要重命名后再加入项目；这是为换取确定性与可复核性而付出的保守代价。若 Owner 认为该代价不可接受，替代方案是段级规则（`..` 作为完整段才拒绝），但必须同时修改 Schema（改为段级正则）、装载器与全部测试，并重新评估跨平台绕过风险；该替代**不在本草案中采用**。

**绝对路径同样适用**：`D:/Games/../Other` 被拒绝；用户应写规范化后的绝对路径。

### 6.4 数据源解析顺序与 `--project-check` 的只读语义

`dataSource` 是**必填字段**（Schema `required`），它声明项目的数据来源；`settings.autoDetectDataSource` **不能替代** `dataSource`，只控制 `kind = "steam"` 且 `gameRoot` 缺省时是否允许探测。解析顺序：

| 步骤 | 条件 | 行为 | 失败 |
|---|---|---|---|
| 1 | 显式 `dataSource.dataWin` 存在 | 校验路径（§6.1/§6.2）后直接使用 | `nls-proj-path-*` / `nls-proj-datasource-unresolved` |
| 2 | 否则 `dataSource.gameRoot` 存在 | 解析 `<gameRoot>/data.win` | 同上 |
| 3 | `kind = "steam"` 且 `gameRoot` 缺省，且 `settings.autoDetectDataSource = true`，且处于显式加载路径（非 `--project-check`） | 仅在 §6.5 定义的有限允许检查集合内探测：**先枚举并去重**（§6.5 第 3–4 条、§6.2.1），再对集合内每个候选逐一只读检查，**全部检查完毕后判定**（§6.5 第 6 条 6a–6c）；不遍历任意磁盘/用户目录 | `nls-proj-datasource-unresolved`（error） |
| 4 | 步骤 1–3 均未解析出 `data.win` | **不扩大探测范围**、不回退到任意磁盘/用户目录/未声明位置；§6.5 的候选集合在步骤 3 检查前已经固定并检查完毕，本步骤不新增候选（§6.5 6e/6g）；报告失败并终止解析 | `nls-proj-datasource-unresolved`（error） |
| 5 | 找到 `data.win` | 只读打开；不复制、不写回、不改名 | 不可读 = `nls-proj-path-unreadable` |

**字段缺失、结构非法、不可读、无法解析的区别**（必须分别诊断，不得合并为一条）：

| 情形 | 阶段 | 诊断 | 退出码 |
|---|---|---|---|
| `dataSource` 缺失 | 2（Schema required） | `nls-proj-required-field-missing` | 3 |
| `dataSource` 非对象 / `kind` 缺失或非法 / 路径字段类型错 | 2（Schema） | `nls-proj-field-type` / `nls-proj-field-invalid` | 3 |
| 路径存在但不可读（权限、占用、IO） | 3（装载器） | `nls-proj-path-unreadable`（不可读）/ `nls-proj-io-read`（读取失败） | 3 |
| 路径结构或包含关系非法 | 3（装载器） | `nls-proj-path-invalid` / `nls-proj-path-escape` / `nls-proj-path-drive-relative` | 3 |
| 路径不存在 / 类型不符 | 3 | `nls-proj-path-missing` / `nls-proj-path-not-file` / `nls-proj-path-not-directory` | 3 |
| 路径穿过普通文件（最近已存在前缀不是目录，见 §6.2.2 第 6 条） | 3（装载器） | `nls-proj-path-parent-not-directory`（P3-R1 Task121 修复项，Proposed） | 3 |
| 路径合法但解析不出 `data.win` | 3 | `nls-proj-datasource-unresolved` | 3 |
| 真实路径包含检查所需信息不可得（父目录/路径链不可解析、属性读取失败、权限拒绝） | 3（装载器） | `nls-proj-path-unreadable`（fatal） | 3 |

**`--project-check` 的只读契约**：

1. 不写项目文件、不写 `.ntl/`、不写注册表、不建缓存、不改游戏目录；
2. **始终不执行数据源探测**（即使 `settings.autoDetectDataSource = true`，且 `kind = "steam"` + `gameRoot` 缺省时也无例外）；也不枚举探测候选；只验证文件里**显式给出**的路径与缺省 `<gameRoot>/data.win`；
3. 不取项目写锁（只读命令不取写锁）；
4. 运行前后项目树与游戏目录的文件清单/哈希应保持一致（测试要求，见 §10.3）。

### 6.5 自动探测的产品与安全边界（C-02，Proposed）

本节给出**唯一**的探测范围口径；契约其它位置（§4.5、§4.8、§6.4、Schema、DECISIONS）必须与此一致，不得出现「扩大范围」类表述。

1. **默认关闭**：`settings.autoDetectDataSource` 默认 `false`。
2. **触发条件（全部满足才探测）**：`dataSource.kind = "steam"`、`dataSource.gameRoot` 缺省、`settings.autoDetectDataSource = true`、处于显式加载路径（非 `--project-check`）。
3. **允许检查集合（有限、可枚举、预先确定）**：只允许检查下面两类来源形成的**有限候选列表**；候选在探测开始前一次性枚举完成，探测过程中不得新增候选。
   - **3a Steam 客户端安装目录候选**：`<steamClientDir>/steamapps/common/DELTARUNE`（Steam 客户端自身安装目录的同一相对布局）。`<steamClientDir>` 只按下列顺序确定（**只读，不扫描磁盘**）：① 只读查询注册表 `HKCU\Software\Valve\Steam` 的 `SteamPath` 值（不写注册表）；② ① 不可用时使用约定默认位置 `<ProgramFiles(x86)>\Steam`（`ProgramFiles(x86)` 环境变量缺失或值非绝对路径 → 该候选不存在）；①② 均不可用 = 该候选不存在，不是错误。
   - **3b 已声明库根候选**：只读解析 `<steamClientDir>/steamapps/libraryfolders.vdf`，取 `libraryfolders`（或 `libraries`）节点下每个条目的 `path` 值作为库根，候选为 `<libRoot>/steamapps/common/DELTARUNE`。**多个已声明库根全部属于允许检查集合**，按 VDF 中的声明顺序排列；只接受绝对 `path`，含 `..` 或网络/非绝对形态的条目跳过并记入 `relatedInformation`。
4. **候选枚举与顺序**：先构造 3a 候选，再按 `libraryfolders.vdf` 声明顺序构造 3b 候选；随后对每个候选的**最终游戏目录路径文本**（而不是库根）计算 §6.2.1 的**词法规范化键**并按键去重，**保留首次出现的候选及其顺序**，同一词法键只检查一次；保留下来的候选路径文本称**最终候选路径**（多个来源产生同一词法键时只保留一个候选）。去重只做文本比较，不调用 `Path.GetFullPath`、不解析 junction/symlink/reparse point、不访问文件系统，也不构成路径安全检查（§6.2.1）。**候选总数 = 去重后的词法键数量（即最终候选路径数量）**，因此天然有界，且不随失败增长；不得用「1 + 库根数量」之类未经去重的公式代替。
5. **单个候选的检查内容**：只检查 `<candidate>/data.win` 是否存在、是否为普通文件、当前进程是否可读（只读 stat/open）；不遍历候选目录树、不按文件名递归搜索、不检查候选的兄弟目录或其它磁盘。候选目录不存在或无 `data.win` = 该候选**未命中**，不是错误。
6. **终止与判定（方案 B：预先枚举后逐候选检查；P2-R7 修订，C-02 仍 Proposed 未裁定）**：
   - **6a 预先枚举（检查前固定集合）**：在检查任何候选之前完成第 3–4 条的候选构造、按 §6.2.1 计算**词法规范化键**并去重，得到唯一有序候选列表；候选总数 = 去重后的词法键数量。去重是文本层操作，不调用 `Path.GetFullPath`、不解析 junction/symlink/reparse point、不访问文件系统，也不得据此声称完成了真实路径解析或路径安全判定。集合一旦确定，检查过程中**不得**追加、删除、重排或重新去重。
   - **6b 逐候选只读检查**：按顺序对集合内**每个**候选只检查 `<candidate>/data.win` 是否存在、是否为普通文件、当前进程是否可只读打开。每个候选的结果是四态之一：`hit`（存在 + 普通文件 + 只读打开成功）、`miss`（不存在或非普通文件）、`unreadable`（存在但只读打开失败：权限/占用/IO）、`invalid-candidate`（候选文本本身不合规，如非绝对、含 `..`、网络形态；按第 3 条跳过并记入 `relatedInformation`）。不递归、不遍历目录树、不按文件名搜索。单个候选的 `miss` 或 `unreadable` **都不终止整个枚举**：其余候选仍按本条各检查一次，整体结论只在 6c 全部检查完毕后产生；不得把单个候选失败当成整个候选集合失败。
   - **6c 检查完毕后判定**：**全部候选检查完毕后才判定**（这是与旧「检查到第一个命中就停止」的关键区别）：无 `hit` → `nls-proj-datasource-unresolved`（error，exit 3），`relatedInformation` 记录候选总数与每个候选的结果；恰一个 `hit` → 采用该候选；**两个或更多不同词法规范化键**为 `hit` → 采用顺序上的第一个，并报告 `nls-proj-datasource-probe-multiple`（info），其余命中列入 `relatedInformation`；同一词法键的重复来源已在第 4 条去重，不构成多候选，不得据此报告该诊断。探测结果不写回。
   - **6d 权限拒绝与不存在必须区分**：`unreadable` 与 `miss` 分别记录；`unreadable` 不视为命中、不中断枚举、不改变候选集合、不触发额外搜索。若后续候选有 `hit`，仍按 6c 采用该命中。若全部候选无 `hit` 且至少一个 `unreadable`，`unresolved` 的 `relatedInformation` 必须明确列出该候选为不可读，并可附 `nls-proj-datasource-probe-candidate-unreadable`（warning），不得把它报告为「不存在」。
   - **6e 不重试、不追加、不扩大**：判定后不得以任何方式重试或追加候选（包括改变大小写、尝试其它盘符、扫描用户目录、按 `data.win` 文件名递归搜索）。
   - **6f 元数据失败不补充候选**：`libraryfolders.vdf` 缺失、不可读、格式非法或无任何库根条目时，3b 候选为空或部分为空，探测按现有候选继续；不得因此改用磁盘遍历、注册表搜索或其它启发式补充候选。
   - **6g 检查完全部候选不是扩大搜索**：事先固定的集合内「每个候选都检查一次」是完成已声明枚举，不是范围扩大；只有「枚举完成后新增候选」才构成扩大，本契约禁止后者。
7. **允许检查集合 ≠ 扩大搜索**：在既定候选集合内检查每一个已声明库根，是「完成已声明的枚举」，不是失败后的范围扩大；只有「枚举完成后新增候选」才构成扩大，本契约禁止后者。
8. **不扫描未声明位置**：不得因 `kind = "steam"` 就去遍历磁盘、扫描用户目录/桌面/文档、环境变量指向的未声明位置，或以文件名递归搜索 `data.win`。除 3a/3b 的候选外，范围**不含**：任意磁盘根、其它游戏目录、用户主目录/文档/桌面、环境变量指向的未声明位置、递归文件名搜索。
9. **失败不扩大**：见 6b–6d；首次失败（含任一候选）不得自动扩大范围；只报告 `nls-proj-datasource-unresolved`（error）并终止解析。
10. **`--project-check` 始终不探测**：即使 `autoDetectDataSource = true` 也无例外；它只验证显式路径与缺省 `<gameRoot>/data.win`（§6.4），且不枚举探测候选。
11. **只读**：探测只读取目录与文件元数据/内容（含只读查询注册表 `SteamPath`、只读解析 `libraryfolders.vdf`）；不得复制、写入、修改或删除游戏文件、项目文件、`.ntl/` 或注册表；探测结果不得写回 `project.json`。
12. 探测命中的路径若用于后续读写，仍受 §6.1–§6.3 的路径规则与诊断约束；探测不是路径校验的替代。

**明确禁止的表述**：「扩大只读探测范围」「扩大探测范围」「按需扩大搜索」「找不到就继续搜索其它磁盘/用户目录」。出现这类表述即视为与本节冲突，必须在冻结前修正。此外，作为**终止条件**的「命中即停」表述也已被本轮修订废止：现行语义是 6a–6c 的「预先枚举 + 检查完毕后判定」；变更记录中的旧表述只作历史记录，不构成现行规则。

### 6.6 路径测试设计（Schema 可测 vs 装载器待测）

| 用例 | 形态 | 期望 | 可测层 |
|---|---|---|---|
| 正常相对路径 | `data/…`、`mods/example.ntlmod` | 通过 | Schema |
| 正常绝对路径（项目外游戏根） | `D:/Games/DELTARUNE` | 通过，装载器给 `nls-proj-path-absolute`（info） | Schema + 装载器 |
| 穿越文本 | `..\..\Windows\System32` | 拒绝（`nls-proj-path-escape` / Schema `pattern`） | Schema + 装载器 |
| UNC 前缀 | `\\server\share\DELTARUNE` | 拒绝（`nls-proj-path-invalid`） | Schema + 装载器 |
| 设备前缀 | `\\?\D:\Games` | 拒绝（`nls-proj-path-invalid`） | Schema + 装载器 |
| 盘符相对 | `C:Games`（无分隔符） | 拒绝（`nls-proj-path-drive-relative`） | Schema + 装载器 |
| `mods[].path` 绝对路径 | `C:/mods/tw` | 拒绝（`nls-proj-mod-path-absolute`） | Schema + 装载器 |
| 相对路径经 junction 逃出项目根 | 项目内 link → 项目外目录 | 拒绝（`nls-proj-path-escape`） | **仅装载器**（§10.3） |
| 绝对 `gameRoot` 本身是 junction | `D:/Games` → 另一磁盘 | 允许但报告 `nls-proj-path-reparse`（info） | **仅装载器** |
| 目标不存在/不可读/类型不符 | 任意 | `nls-proj-path-missing` / `unreadable` / `not-file` / `not-directory` | **仅装载器** |
| 自动探测在标准 Steam 库根命中 | 仅 `steamapps/common/DELTARUNE` | 允许，但仅 `autoDetectDataSource=true` 且非 `--project-check`；检查全部候选后取顺序第一个命中（§6.5 6b/6c） | **仅装载器**（§6.5、§10.3） |
| 自动探测：第一库根无目标、第二库根有目标 | `libraryfolders.vdf` 声明库根 A、B；A 无 `data.win`，B 有 | 检查 A（`miss`）后继续检查 B（`hit`），全部检查完毕后采用 B；B 仍属既定允许检查集合，不是扩大 | **仅装载器**（§6.5 3b/6b/6c、§10.3） |
| 自动探测所有候选失败 | 所有已声明库根与 Steam 客户端目录均无 `data.win` | 全部检查完毕后终止；`nls-proj-datasource-unresolved`；`relatedInformation` 含候选总数与逐候选结果；不搜索未声明磁盘/用户目录 | **仅装载器**（§6.5 6c/6e、§10.3） |
| 自动探测多候选同时命中 | 两个库根都有可读 `data.win` | 检查完全部候选后取顺序第一个；报 `nls-proj-datasource-probe-multiple`（info）；不写回 | **仅装载器**（§6.5 6b/6c、§10.3） |
| 自动探测：客户端目录与默认库根指向同一游戏目录 | 3a 与 3b 解析出同一规范化最终路径 | 去重后只保留一个候选，只检查一次；不构成多候选 | **仅装载器**（§6.5 第 4 条、§10.3） |
| 自动探测：两个不同库根规范化后指向同一路径 | `libraryfolders.vdf` 中两个条目规范化后相同 | 保留首次出现的候选，只检查一次；不报多候选诊断 | **仅装载器**（§6.5 第 4 条、§10.3） |
| 自动探测：多命中只统计不同词法规范化键 | 两个不同词法规范化键（即两个最终候选路径）都可读 `data.win` | `nls-proj-datasource-probe-multiple` 只按不同词法键计数；同一词法键的重复来源不计入 | **仅装载器**（§6.5 6c、§10.3） |
| 自动探测：首候选命中且后续候选也命中（方案 B 核心） | 候选 1 与候选 2 为不同最终路径且都有可读 `data.win` | 仍检查完全部候选（不提前结束）；采用候选 1；报 `nls-proj-datasource-probe-multiple`（info）；候选 2 记入 `relatedInformation` | **仅装载器**（§6.5 6b/6c） |
| 自动探测：首候选命中、后续候选全失败或不可读 | 候选 1 `hit`；候选 2 `miss`；候选 3 `unreadable` | 检查完全部候选；采用候选 1；不报 `probe-multiple`；候选 3 的 `unreadable` 记入 `relatedInformation`，不与 `miss` 合并 | **仅装载器**（§6.5 6b/6c/6d） |
| 自动探测：首候选失败、第二候选命中 | 候选 1 `miss`；候选 2 `hit` | 采用候选 2；不报 `probe-multiple` | **仅装载器**（§6.5 6b/6c） |
| 自动探测：两个不同最终路径命中 | 候选 1、候选 3 为不同路径且均可读 | 采用候选 1；报 `probe-multiple`；候选 3 记入 `relatedInformation` | **仅装载器**（§6.5 6c） |
| 自动探测：多来源去重为同一路径 | 3a 与两个库根词法规范化后同键 | 去重后仅 1 个候选、只检查一次；不报 `probe-multiple` | **仅装载器**（§6.5 第 4 条/6a） |
| 自动探测：全部候选失败 | 全部 `miss` | `unresolved`（error，exit 3）；`relatedInformation` 含候选总数与逐候选 `miss` | **仅装载器**（§6.5 6c） |
| 自动探测：`--project-check` 不枚举 | 探测开关为 true 但命令为 `--project-check` | 枚举与检查次数均为 0；不产生探测诊断 | **仅装载器**（§6.5 第 10 条） |
| 自动探测：失败不扩大（检查次数有界） | 候选集合 N 个、全部失败 | 检查次数恰为 N；不追加候选、不重试、不扫描未声明位置 | **仅装载器**（§6.5 6a/6e/6g） |
| 自动探测：权限拒绝与不存在区分 | 候选 1 `unreadable`；候选 2 `miss`；全部无 `hit` | `unresolved` 的 `relatedInformation` 分别记录 `unreadable` 与 `miss`；可附 `nls-proj-datasource-probe-candidate-unreadable`（warning）；不得把不可读报告为不存在 | **仅装载器**（§6.5 6b/6d） |
| `--project-check` + `autoDetectDataSource=true` | 探测开关开启 | 不探测、不枚举候选，仅验证显式路径 | **仅装载器**（§6.5、§10.3） |

**声明边界**：上表「Schema + 装载器」的用例由 §10.4 的校验脚本覆盖；「仅装载器」的用例**尚未实现、尚未测试**，只能作为 Task 121 的验收项，不能据本契约声称已通过安全测试。

### 6.7 路径规则逐项复核（P2-R3 第二轮）

本节记录 R3-B 对 §6.1/§6.3 与 Schema `$defs` 的逐项复核。**Schema 列是本轮真实执行的断言结果**（13 项探针，全部 PASS，见 §10.4 路径探针行）；「装载器」列仍属未来实现项，本契约不声称已测试。

| # | 用例 | 契约要求 | Schema 实测 | 装载器待测 |
|---|---|---|---|---|
| 1 | `gameRoot` 为项目外绝对路径 `D:/Games/DELTARUNE` | 允许（游戏安装可在项目根外） | 通过 | `path-absolute`（info）、存在/可读 |
| 2 | `dataWin` 为项目外绝对路径 | 允许 | 通过 | `dataWin` 解析、`not-file` |
| 3 | `mods[].path` 绝对 `C:/mods/tw` | 拒绝 | 失败 `/mods/0/path` · `pattern` | `mod-path-absolute` |
| 4 | `mods[].path` 盘符相对 `C:tw` | 拒绝 | 失败同上 | `path-drive-relative` |
| 5 | `mods[].path` 前导分隔符 `/abs` | 拒绝 | 失败同上 | 同上 |
| 6 | `mods[].path` 含 `..` 文本 `mods/a..b` | 拒绝（文本级） | 失败同上 | `path-escape` |
| 7 | `mods[].path` 穿越 `mods/../tw` | 拒绝 | 失败同上 | `path-escape` |
| 8 | `mods[].path` 正常 `mods/example.ntlmod` | 允许 | 通过 | 项目内包含性 |
| 9 | UNC `\\server\share\DELTARUNE` | 拒绝 | 失败 `/dataSource/gameRoot` · `pattern` | `path-invalid` |
| 10 | 设备前缀 `\\?\D:\Games` | 拒绝 | 失败同上 | `path-invalid` |
| 11 | `kind = "custom"` 且无 `gameRoot`/`dataWin` | 拒绝 | 失败 `/dataSource` · `anyOf` | `datasource-unresolved` |
| 12 | 顶层未知字段 | 允许并保留 | 通过 | `unknown-field`（hint）、写回保留 |
| 13 | `gameRoot` 空串 | 拒绝 | 失败 `minLength`/`pattern` | `path-invalid` |

**复核结论**：本轮**未发现** Schema 路径规则的确定性错误；第 3–7、9–11、13 行的拒绝均由本轮脚本断言实际命中预期位置与关键字。路径安全（规范化、真实路径、重解析点逃逸、`mods` 包含性）**仍只有设计、没有实现与测试**，不得据本节声称安全已通过（§6.6 声明边界、§10.3）。

## 7. 诊断契约（project.json 相关）

### 7.1 信封与 location

复用 `nls-diagnostic/1.0.0-proposed`（NLU §6，本地不可复核，见 §1.3）：

- `category` = `project`（枚举已有值）。
- 诊断来自 §5.2 的阶段 0/1/2/3；Schema 层与装载器层使用同一信封，但实现必须能区分来源（建议在 `relatedInformation` 或等价字段标注 `stage`），不得把 Schema 错误伪装成装载器错误。
- `location` 使用 `file + pointer`（JSON Pointer，如 `/dataSource/gameRoot`）；缺失字段用父对象 pointer 或 `""`（根）。
- `message` 为模型层英文，不含时间戳、绝对路径、GUID、pid、行号。
- `code` 使用 kebab-case `nls-proj-*`，与既有 `nls-lu-*`、`nls-io-*` 前缀体系一致。
- 排序：`(file, pointer, code, message)`。NLU 信封 §6.2 的全序为 `(file, span.start ?? 0, code, message)`（`docs/contracts/NLS_LANGUAGE_UNIT.md:365`），而 `docs/contracts/NLS_LANGUAGE_UNIT.md:359` 又写 `span.start ?? pointer ?? ""`，NLU 自身两处不一致；project.json 无 span，本契约暂以 pointer 作次键。差异与取舍登记为 B-11，待 Task121 裁定（本地不可复核，见 §1.3）。

### 7.2 诊断码表（草案）

| 码 | severity | 触发 | location 示例 |
|---|---|---|---|
| `nls-proj-version-missing` | warning | 文件无 `schemaVersion`（Schema 不 required；阶段 3 宽容读） | `""` |
| `nls-proj-version-legacy` | info | 读到旧的整数 `1`（阶段 1 归一） | `/schemaVersion` |
| `nls-proj-version-minor-unknown` | warning | `1.x` 且 x > 当前 minor（阶段 3） | `/schemaVersion` |
| `nls-proj-version-unsupported` | error | 主版本 ≠ 1（如 `"2.0"`、`"0.9"`）；Schema 通过后由阶段 3 拒绝 | `/schemaVersion` |
| `nls-proj-version-malformed` | error | Schema 语法/类型失败（`pattern`/`minLength`/`maxLength`/`type`），或阶段 1 未能归一的非字符串形态；整数 1 除外 | `/schemaVersion` |
| `nls-proj-required-field-missing` | error | `id`/`displayName`/`dataSource` 缺失 | `""` |
| `nls-proj-field-type` | error | 已知字段类型不符 | 字段 pointer |
| `nls-proj-field-invalid` | error | 已知字段值非法（空 displayName 等；`id` 专用码见下一行） | 字段 pointer |
| `nls-proj-id-invalid` | error | `id` 字符集或长度非法 | `/id` |
| `nls-proj-id-duplicate` | error | 同进程内两个项目 `id` 相同 | `/id` |
| `nls-proj-path-invalid` | error | 结构性非法路径（UNC/设备/空串/非法形态） | 字段 pointer |
| `nls-proj-path-escape` | error | 含 `..` 或解析后出根 | 字段 pointer |
| `nls-proj-path-missing` | error | 目标不存在；`mods[].path` 缺失在本轮生产切片中记 **info**（mod 存在性不是 117-A 的阻断项，文本层已拒绝绝对路径与 `..`），`gameRoot`/`dataWin` 缺失仍为 error | 字段 pointer |
| `nls-proj-path-unreadable` | error | 目标不可读 | 字段 pointer |
| `nls-proj-path-not-file` | error | `dataWin` 指向目录 | 字段 pointer |
| `nls-proj-path-not-directory` | error | `gameRoot` 指向文件 | 字段 pointer |
| `nls-proj-path-parent-not-directory` | error | 目标不存在且最深已存在前缀是普通文件（路径穿过文件，见 §6.2.2 第 6 条）；对所有角色 fatal，exit 3。**Proposed**（P3-R1 Task121 修复项，未冻结；命名与 severity 待 Owner 确认，见 DECISIONS C-09） | 字段 pointer |
| `nls-proj-path-absolute` | info | 使用了绝对路径（`portabilityRisk`） | 字段 pointer |
| `nls-proj-datasource-unresolved` | error | `kind`/`gameRoot` 组合无法解析出 `data.win`；或探测的允许检查集合全部未命中（§6.5 6c；`relatedInformation` 区分 `miss` 与 `unreadable`） | `/dataSource` |
| `nls-proj-datasource-probe-multiple` | info | 全部候选检查完毕后，两个或更多**不同的词法规范化键**（§6.2.1；即两个最终候选路径）均有可读 `data.win`；采用顺序第一个（§6.5 6c）；同一词法键的重复来源已去重，不计入 | `/dataSource` |
| `nls-proj-datasource-probe-metadata-missing` | info | `libraryfolders.vdf` 缺失或不可读，3b 类候选为空（§6.5 6f） | `/dataSource` |
| `nls-proj-datasource-probe-metadata-invalid` | warning | `libraryfolders.vdf` 格式非法，或含 `..`/网络/非绝对的库根条目被跳过（§6.5 3b/6f） | `/dataSource` |
| `nls-proj-datasource-probe-candidate-unreadable` | warning | 候选 `data.win` 存在但只读打开失败（权限/占用/IO）；不中断枚举、不视为命中、不改变候选集合（§6.5 6b/6d） | `/dataSource` |
| `nls-proj-file-encoding` | error | 项目文件字节无法按 UTF-8 解码（非 UTF-8 编码或非法字节序列）；BOM 剥离属字节读取层（§3.1） | `""` |
| `nls-proj-file-bom-only` | error | 项目文件仅含开头 UTF-8 BOM，剥离后没有有效字节；与空文件（`json-malformed`）、非法编码（`file-encoding`）保持区分（§3.1） | `""` |
| `nls-proj-schema-violation` | error | 阶段 2 按 Draft 2020-12 校验 `project.schema.json` 失败；`pointer` 为违例 JSON Pointer，message 含 keyword；非 fatal，可加载 → exit 2（§5.2、§10.3 第 12 条） | 违例 pointer |
| `nls-proj-schema-unavailable` | error（fatal） | Schema 校验器或内嵌 `project.schema.json` 资源不可用；或 Draft 2020-12 元校验失败、Schema 编译失败（如非法 `pattern`）、校验返回 `Valid=false` 但无任何 issue（防御性兜底）；必须 fail-closed，不得静默跳过 Schema 层或用手写字段检查冒充（§10.3 第 12–13 条） | `""` |
| `nls-proj-mod-path-absolute` | error | `mods[].path` 为绝对路径 | `/mods/<i>/path` |
| `nls-proj-unknown-field` | hint | 未知字段（保留，不失败） | 未知字段 pointer |
| `nls-proj-io-read` | error | 文件读取失败（IO） | `""` |
| `nls-proj-io-locked` | error | 写锁被占（writer 场景） | `""` |
| `nls-proj-json-malformed` | error | JSON 文本无法解析（阶段 0） | `""` |
| `nls-proj-path-drive-relative` | error | 盘符相对路径（如 `C:Games`） | 字段 pointer |
| `nls-proj-path-reparse` | info | 绝对路径经重解析点（junction/symlink）实际指向别处 | 字段 pointer |

严重度纪律（沿用既有 Proposed）：启发式判断一律 warning，未实现/契约缺失记 info；结构性失败可以是 error，但必须是确定性的，不得基于猜测。

### 7.3 退出码

| 结果 | 退出码 |
|---|---|
| 无 error 诊断（warning/info/hint 可存在） | 0 |
| 可加载，但存在 error 诊断（非 fatal） | 2 |
| 无法加载（存在 fatal 诊断：版本拒绝、必需字段缺失、IO/锁失败、路径结构非法/真实路径逃逸/目标类型不符/目标不可读、Schema 校验器不可用） | 3 |

**severity 与 Fatal 的对应（P2-R10 逐项核对）**：路径结构非法、真实路径逃逸、`gameRoot` 非目录、`dataWin` 非文件、`gameRoot`/`dataWin` 缺失、目标不可读、真实路径链不可验证均为 error 且 Fatal → exit 3（结构性不可加载）；Schema `nls-proj-schema-violation` 为 error 但非 Fatal → exit 2（项目可加载，但内容不合规、可展示并修正）；`nls-proj-schema-unavailable` 为 fatal → exit 3（校验层不可用即不能宣称通过）。`mods[].path` 缺失为 info → 不影响退出码。实现必须由同一份诊断的 `severity` 与 `Fatal` 推导退出码，不得在调用点另写一套判断。

## 8. Task117-A/B/C 边界与字段依赖

### 8.1 边界

| 子任务 | 内容 | 明确不做 |
|---|---|---|
| **117-A** | Project 容器 + `project.json` 读写；字段结构；版本读层；路径解析；未知字段保留 | 不决定 `languageUnits` 身份/排序/指纹；不实现完整校验器；不做 Session 编排 |
| **117-B** | 在 Task118 契约明确后集成 `languageUnits` 正式语义 | 不改 117-A 的容器结构，只填元素语义 |
| **117-C** | 定义与 Task120/121 的接口边界（视图、借用、校验入口） | 不提前实现 Session 系统、不做 UI |

### 8.2 字段级依赖表

| 字段/规则 | 117-A 可定 | 等 118 | 等 120 | 等 121 |
|---|---|---|---|---|
| `schemaVersion` 形态与读层判定 | ✅（Schema 语法 + 语义分层草案） | | | 版本语义判定唯一实现归 121（B-02）；22 用例矩阵见 §5.6 |
| `id` / `displayName` | ✅ | | | 唯一性检查归 121 |
| `dataSource.kind/gameRoot/dataWin` | ✅（结构与解析顺序） | | | 解析实现/错误码归 121 |
| `mods[]` | ✅（结构） | | | mod 加载语义属 Task 83/Phase 3 |
| `settings` | ✅（默认值/保留） | | | 写回策略归 121 |
| `languageUnits` 元素 | 只做占位 | ✅ 元素语义、排序、指纹 | | |
| ProjectContext 视图 / Session 借用 | 只给概念边界 | | ✅ | |
| 路径规范化/三类允许根/重解析点/包含性 | 只给语义与测试设计 | | | ✅ 实现与测试 |
| 数据源探测顺序 / `--project-check` 禁探测 | 只给顺序与只读契约 | | | ✅ 实现与测试 |
| 校验入口与诊断排序 | 给码表草案 | | | ✅ 完整规则与排序实现 |

## 9. Project / EditorDocument / GameData 所有权与生命周期（Proposed）

### 9.1 所有权表

| 对象 | 创建者 | 所有者 | 生命周期 | 释放者 | 禁止 |
|---|---|---|---|---|---|
| `ProjectFile`（不可变快照） | 装载器 | 打开它的调用方 | Load → 丢弃/GC | GC（无资源） | 不缓存游戏数据；不被多线程修改 |
| `Project`（会话容器，持有写锁；NLU BL-02 定义 Project/ProjectSnapshot/ProjectSession/ProjectContext 四型，本表为简名，见 B-10） | ProjectHost | ProjectHost | Open → Close | ProjectHost（释放锁） | EditorDocument 不得直接释放 |
| `EditorDocument` | Studio | Studio/Session | 打开 → 关闭 | 创建者 Dispose | **不** Dispose `GameData`/`ProjectFile` |
| `GameData`（只读视图） | GameDataLoader | 宿主（进程级缓存；NLU BL-01 称 v1 中 EditorDocument 保留 GameData 所有权与 Dispose 责任，差异见 B-10） | 首次加载 → 进程退出/显式驱逐 | 宿主 | Session/Document 不得释放；不得由项目关闭触发驱逐 |
| `Session` | 宿主 | 宿主 | Open → Close | 宿主 | 借用视图，不拥有底层对象 |

### 9.2 失败与释放行为

| 场景 | 行为 |
|---|---|
| 加载失败（版本/IO/路径） | 不返回半初始化对象；已打开的资源在异常路径释放；写锁若已获取则立即释放 |
| 保存失败 | 原文件保持可读；采用「写临时文件 + 替换」的原子替换语义（实现细节属 117-A 范围但不属本契约硬性规定）；失败返回诊断，不静默吞掉 |
| Dispose 期间异常 | 记录一次内部诊断（`internal`），继续释放剩余资源；不向上抛二次异常 |
| 重复 Dispose | 幂等：第二次为空操作，不抛异常、不重复释放 |
| 共享对象被重复释放 | 由「单一所有者 + 借用不释放」规则防住；引用计数**不**作为方案（容易引入环） |

这些均为 Proposed，**不能**声称现有源码已实现或验证。

## 10. Schema、示例与校验追溯

### 10.1 文件清单

共 **11 个**示例：3 个 Schema 有效（`project-minimal`、`project-complete`、`project-valid-external-game-root`）+ 1 个 Schema 有效但语义层必须拒绝（`project-semantic-version-unsupported`）+ 7 个 Schema 无效。

| 文件 | 作用 |
|---|---|
| `docs/contracts/schemas/project.schema.json` | Draft 2020-12 结构 Schema（`urn:neutraled:project.schema:1.0-proposed`）；`schemaVersion` 只做语法校验 |
| `docs/contracts/examples/project-minimal.json` | 最小有效示例（必填字段 + 推荐显式写出的 `schemaVersion`） |
| `docs/contracts/examples/project-complete.json` | 完整有效示例（含 `languageUnits` 占位、mods、settings、未知字段保留演示） |
| `docs/contracts/examples/project-invalid-version.json` | 版本**语法**无效示例（`"v1"`，应在 `/schemaVersion` 的 `pattern` 失败） |
| `docs/contracts/examples/project-invalid-path.json` | 路径无效示例（`..` 穿越，应在 `/dataSource/gameRoot` 的 `pattern` 失败） |
| `docs/contracts/examples/project-valid-external-game-root.json` | 有效示例：`kind = "custom"` + 项目根之外的绝对 `gameRoot`（验证「游戏安装可在项目根外」） |
| `docs/contracts/examples/project-invalid-unc.json` | UNC 前缀（应在 `/dataSource/gameRoot` 的 `pattern` 失败） |
| `docs/contracts/examples/project-invalid-drive-relative.json` | 盘符相对 `C:Games`（应在 `/dataSource/gameRoot` 的 `pattern` 失败） |
| `docs/contracts/examples/project-invalid-mod-absolute.json` | `mods[0].path` 绝对路径（应在 `/mods/0/path` 的 `pattern` 失败） |
| `docs/contracts/examples/project-invalid-mod-leading-slash.json` | `mods[0].path` 单前导分隔符 `/abs`（应在 `/mods/0/path` 的 `pattern` 失败） |
| `docs/contracts/examples/project-invalid-custom-missing.json` | `kind = "custom"` 且无 `gameRoot`/`dataWin`（应在 `/dataSource` 的 `allOf.if.then.anyOf` 失败） |
| `docs/contracts/examples/project-semantic-version-unsupported.json` | Schema 语法有效、语义层必须拒绝的示例（`"2.0"`；Schema 应通过，阶段 3 必须给 `nls-proj-version-unsupported`，exit 3） |

### 10.2 字段追溯表

| 字段 | Schema 位置 | 示例 | 未来测试（T2-2/T2-3） |
|---|---|---|---|
| `schemaVersion` | `properties.schemaVersion.pattern` | minimal/complete/semantic-version-unsupported/invalid-version | 22 用例矩阵（§5.6）：Schema 语法失败 vs 阶段 3 语义拒绝 |
| `id` | `properties.id.pattern` | minimal/complete | 非法 id、重复 id |
| `displayName` | `properties.displayName` | minimal/complete | 空串、纯空白、超长 |
| `dataSource` | `properties.dataSource` | minimal/complete/invalid-path | 缺 `kind`、非法 `kind`、路径穿越 |
| `languageUnits` | `properties.languageUnits` | complete | 非数组、元素非对象、写回保留 |
| `mods` | `properties.mods` / `$defs/relativePath` | complete、invalid-mod-absolute、invalid-mod-leading-slash | 绝对路径、单前导分隔符、缺 `path`、`enabled` 默认不回写 |
| `settings` | `properties.settings` | complete | 未知键保留、默认值不回写 |
| 项目外绝对 `gameRoot` | `$defs/path`（允许盘符） | valid-external-game-root | 装载器 info `path-absolute`、存在/可读 |
| UNC/设备/盘符相对 | `$defs/path` 的 `pattern` | invalid-unc / invalid-drive-relative | 装载器 reparse/存在性 |
| `mods[].path` 绝对路径 / 单前导分隔符 | `$defs/relativePath` 的 `pattern` | invalid-mod-absolute / invalid-mod-leading-slash | 装载器包含性 |
| custom 缺路径 | `dataSource.allOf.if.then.anyOf` | invalid-custom-missing | 装载器数据源解析 |
| 未知字段 | `additionalProperties: true` | complete（`x-unknown-field`） | load→save→load 等值 |

### 10.3 JSON Schema 无法表达的语义（实现验证项）

1. 缺失 `schemaVersion` 的宽容读（Schema 只约束出现时的形态与语法）。
2. 写时必填与「写回不降级」。
3. 未知字段的写回保留（Schema 只允许，不保证保留）。
4. 项目根解析、绝对/相对允许根、`..` 文本级拒绝、盘符相对、UNC/设备、重解析点逃逸与绝对路径 reparse 报告（§6.1–6.3/§6.6）。
5. `data.win` 的解析顺序、探测开关语义（有限候选集合 = Steam 客户端安装目录 + `libraryfolders.vdf` 声明的全部库根；候选在**检查前**按 §6.2.1 的**词法规范化键**去重、保留首次出现；集合内每个候选逐一只读检查，**全部检查完毕后判定**：恰一个命中即采用，多个不同词法键（即多个最终候选路径）命中时取顺序第一个并报 `probe-multiple`，全部失败即以 `unresolved` 终止且不追加候选；仅标准 Steam 库布局、失败不扩大、不扫描任意磁盘/用户目录；权限拒绝与不存在必须区分）与 `--project-check` 始终禁探测（§6.4/§6.5）。
6. `id` 跨项目唯一性、`mods[].path` 的项目内包含性。
7. 诊断码选择、严重度与排序、退出码映射。
8. 原子保存与失败回滚。
9. Schema 的防滥用上限（`maxItems: 100000`、`maxLength: 512`、`dataWinPath minLength: 5`）与 `additionalProperties: true` 的保留语义（§4.1 附注）；`default` 是注释性关键字，不构成写回。
10. **Schema 通过但语义拒绝的路径**：`"2.0"`/`"0.9"` 必须到达阶段 3 并产生 `nls-proj-version-unsupported`（exit 3）；实现不得让 Schema 提前把更高主版本判成 `malformed`（§5.6）。
11. **项目文件编码与 BOM**：UTF-8 解码、开头单个 BOM 的剥离、非法 UTF-8 字节的 `nls-proj-file-encoding` 诊断都在文件字节读取层，Schema 与 `JsonText.Read` 都不表达；文本层对以 U+FEFF 开头的字符串保持拒绝（§3.1）。
12. **真实 Schema 校验（P2-R9 实现）**：实现必须调用 Draft 2020-12 校验器（本轮为 `JsonSchema.Net` 9.7.1），Schema 由程序集内嵌资源提供并在运行时解析；校验器或资源不可用时以 `nls-proj-schema-unavailable` fail-closed，不得退化为手写字段检查冒充 Schema。阶段顺序保持「阶段 1 legacy 归一 → 阶段 2 Schema」，整数 `1` 不得被 Schema 提前拒绝。Schema 只产生 `nls-proj-schema-violation`（非 fatal，exit 2）；结构性/版本语义拒绝仍归阶段 0/1/3。契约仍为 Proposed，本条只记录本轮实现事实，不构成批准。
13. **Schema 元校验与校验器边界（P2-R10 实现）**：实现必须用 Draft 2020-12 元 Schema 校验嵌入 `project.schema.json` 自身的合法性（本轮为 `JsonSchema.Net` 9.7.1：`MetaSchemas.Draft202012` 与 `JsonSchema.Evaluate`，`$schema` 必须解析为该 dialect）；元校验失败、Schema 编译失败（如非法 `pattern`）、校验结果 `Valid=false` 但无任何 issue 均按 `nls-proj-schema-unavailable`（fatal，exit 3）失败关闭；拒绝缺失 `$schema` 或非 Draft 2020-12 的 `$schema`；Schema 从程序集内嵌资源读取，不联网、不落盘；元校验与业务校验各用独立 `SchemaRegistry`（同一 `$id` 不得二次注册）。本条只记录实现事实，不构成批准。
14. **真实路径链与宿主大小写（P2-R10 实现）**：`mods[].path` 的包含检查在叶子缺失时仍解析父目录真实路径（§6.2.2）；`gameRoot` 必须是可访问目录、`dataWin` 必须是普通可读文件（按 §6.1 规则判定，不能只看后缀或 `File.Exists`）；大小写比较按宿主文件系统语义：Windows 默认不区分，但目录可启用 `FILE_CS_FLAG_CASE_SENSITIVE_DIR`（大小写敏感目录）时该目录内按区分处理，属性不可读时回退不区分并在 `relatedInformation` 记录限制；非 Windows 按区分处理。实现不得用卷级 `FILE_CASE_SENSITIVE_SEARCH` 推断目录行为，也不得声称在未实测平台上具备完整语义。本条只记录实现事实，不构成批准。

### 10.4 实际校验记录

校验器：`jsonschema 4.23.0`（Draft 2020-12 实现），Python 3.12.14；依赖安装在临时目录（`PYTHONPATH` 指向，未修改系统环境、未写入仓库）。Schema 元校验 `Draft202012Validator.check_schema` → OK（Draft 2020-12）。

**表 1：示例（11 个）**

| 示例 | 预期 | 实际 | 错误数 | 错误位置（path）与 keyword |
|---|---|---|---|---|
| project-minimal.json | VALID | VALID | 0 | — |
| project-complete.json | VALID | VALID | 0 | — |
| project-valid-external-game-root.json | VALID | VALID | 0 | — |
| project-semantic-version-unsupported.json | VALID（Schema） | VALID | 0 | —（语义拒绝在阶段 3，不在 Schema） |
| project-invalid-version.json | INVALID | INVALID | 1 | `/schemaVersion` · `pattern` |
| project-invalid-path.json | INVALID | INVALID | 1 | `/dataSource/gameRoot` · `pattern` |
| project-invalid-unc.json | INVALID | INVALID | 1 | `/dataSource/gameRoot` · `pattern` |
| project-invalid-drive-relative.json | INVALID | INVALID | 1 | `/dataSource/gameRoot` · `pattern` |
| project-invalid-mod-absolute.json | INVALID | INVALID | 1 | `/mods/0/path` · `pattern` |
| project-invalid-mod-leading-slash.json | INVALID | INVALID | 1 | `/mods/0/path` · `pattern` |
| project-invalid-custom-missing.json | INVALID | INVALID | 1 | `/dataSource` · `anyOf` |

**表 2：版本矩阵（22 用例，逐条见 §5.6）**

| 层 | 用例数 | 实际结果 |
|---|---|---|
| 阶段 2（Schema）通过 | 6 | 缺失、`"1.0"`、`"1.3"`、`"1.10"`、`"2.0"`、`"0.9"`——全部通过 |
| 阶段 2（Schema）拒绝 | 16 | `"1.0.0"`、`"v1"`、`""`、`"01.0"`、`"1."`、`".1"`、`"1.00"`、字符串 `"1"`、整数 `1`（raw）、`2`、`1.5`、`true`、`null`、`[]`、`{}`、19 字符版本串——全部按预期在 `pattern`/`minLength`/`maxLength`/`type` 失败 |
| 阶段 3（语义） | 22 | 全部符合 §5.6 的 code / severity / exit code：`"2.0"`/`"0.9"` → `unsupported`/error/3；`"1.3"`/`"1.10"` → `minor-unknown`/warning/0；整数 1 → `legacy`/info/0；其余非法形态 → `malformed`/error/3 |
| 阶段 1 归一后通过（契约规则） | 1 | **未被脚本执行**：脚本只断言 raw 整数 `1` 在 Schema 为 `type` 失败；把整数 `1` 归一为 `"1.0"` 属装载器实现（阶段 1），本轮无装载器，故「归一后通过」只是契约规定（§5.2），**不作为机器验证结果** |

**表 3：路径探针（13 项，对应 §6.7）**：13/13 PASS。拒绝类 10 项均命中预期位置与 keyword：`mods[0].path` 绝对/盘符相对/前导分隔符/`..` 文本/穿越 → `/mods/0/path` · `pattern`；UNC/设备前缀/空串 → `/dataSource/gameRoot` · `pattern`（空串为 `minLength`）；custom 缺路径 → `/dataSource` · `anyOf`。允许类 3 项（项目外绝对 `gameRoot`、项目外绝对 `dataWin`、未知字段）均通过。

> 表 4–表 7 记录 P2-R4–P2-R6 的历史口径；其中涉及 C-02 终止条件的旧表述（「命中即停」「枚举即止」）已在 P2-R7 被表 8 取代。保留这些表只为可追溯，不代表当前契约口径。

**表 4：文档一致性（17 项）**：17 项 = 示例清单 3 项（§10.1 中 11 个文件均出现、计数一致）、Schema 版本 pattern 在文档中出现 1 项、`"2.0"` 与 `nls-proj-version-unsupported` 同现 1 项、DECISIONS 的 A/B/C 计数 1 项、C-01..C-08 小节各 1 项（8 项，P2-R6 起含 C-08）、「阻塞契约冻结 / 阻塞生产实现 / 批准措辞」关键词各 1 项（3 项）。全部 PASS。

**表 5：C-02 探测边界一致性（24 项，P2-R4 新增）**：24/24 PASS。覆盖：§6.5 标题与唯一口径声明 1 项；默认关闭 / 触发四条件 / 范围仅标准库 / 范围排除项 / 不扫描未声明位置 / 失败不扩大 / `--project-check` 始终不探测 / 只读 8 项；禁止表述清单与禁用短语计数（2 次：§6.5 清单 + §13 变更记录）2 项；§6.4 步骤 3–4 与 `--project-check` 契约 2 项；§4.5/§4.8/§10.3 同步 3 项；DECISIONS 的 C-02 七条边界、A-05 门控、未裁定声明 3 项；Schema 两处 description 2 项；版本标记一致与无陈旧版本遗漏（仅历史变更记录保留）2 项；B-03/B-10/B-11 阻塞保留 1 项。全部 PASS。

**表 6：C-02 有限候选集合与终止条件（35 项，P2-R5 新增）**：35/35 PASS。其中 29 项为文本级一致性断言（`r5_*`），6 项为候选枚举模拟（`r5_sim_*`）。
- 文本级（29 项）：§6.5 允许检查集合定义/两类声明来源/Steam 客户端目录解析（`HKCU\Software\Valve\Steam` 的 `SteamPath` 或 `<ProgramFiles(x86)>\Steam`）/多个已声明库根全部属于集合/候选总数公式/顺序与去重/单候选只检查 `data.win` 不递归/命中即停与 `probe-multiple`/枚举即止与 `unresolved`/元数据失败不补充候选/不重试不追加/「允许检查集合 ≠ 扩大搜索」12 项；§6.6 第一库根未命中第二库根命中、所有候选失败、多候选同时命中、`--project-check` 不探测不枚举 4 项；§6.4 步骤 3–4 与 `--project-check` 契约 3 项；§10.3 有限候选语义 1 项；诊断码 ≥3 个 1 项；DECISIONS 十条边界/「当前状态」列/A-05/未裁定声明 4 项；Schema 三处英文描述 3 项；B-03/B-10/B-11 阻塞保留 1 项。
- 候选枚举模拟（6 项，纯函数、不读注册表与文件系统）：候选总数（R5 模型按库根计；R6 起改为按最终游戏目录路径去重，见表 7）；第一库根未命中、第二库根命中即停；重复库根去重；全部候选失败返回 `unresolved`；未声明库根永不成为候选（失败后不扩大）；`--project-check` 在探测前短路返回不探测。

**表 7：C-02 候选终路径去重（27 项，P2-R6 新增）**：27/27 PASS。其中 21 项为文本级一致性断言（`r6_*`），覆盖 §6.5 第 4 条/6a（去重对象 = 最终游戏目录候选路径、保留首次出现、候选总数 = 最终去重后的候选路径数量、多命中只计不同路径、不构成多候选）、§6.6 三行、§7.2、§10.3、§4.5/§4.8/§6.4 引用、DECISIONS A-05/C-02/C-08、Schema 两处英文描述、§11 C 类计数与 §13 变更记录；6 项为最终路径去重模拟（`r6_sim_*`，纯函数、不读注册表与文件系统）：①客户端目录与默认库根指向同一最终目录只保留 1 个候选；②两个不同库根规范化到同一路径保留首次出现；③不同候选按既定顺序；④两个不同候选均命中时只计 2 条不同路径并报 `probe-multiple`；⑤全部失败返回 `unresolved` 且候选集合不含未声明路径；⑥`--project-check` 在枚举前短路（枚举调用计数为 0）。全部 PASS。

**表 8：C-02 探测终止语义（方案 A vs 方案 B，24 项，P2-R7 新增）**：24/24 PASS。其中 12 项文本一致性断言（`r7_c02_*`、`r7_model_65_*`、`r7_model_66_nine_cases`）覆盖：DECISIONS 的「冲突说明」与逻辑矛盾陈述、方案 A（First-hit-stop）8 条与方案 B（Bounded-full-enumeration）8 条完整定义、6 维比较表 6 行、推荐方案 B 与批准措辞、「C-02 仍为 Proposed / 不构成裁定」；MODEL §6.5 的 6a 预先枚举 / 6b 逐候选只读检查 / 6c 检查完毕后判定、四态（`hit`/`miss`/`unreadable`/`invalid-candidate`）、`unreadable` 与 `miss` 分别记录、§6.6 新增 9 行测试。3 项 Schema 英文描述断言（`r7_schema_*`）。9 项探测模拟（`r7_sim_*`，纯函数、不读注册表与文件系统）：

| # | 场景 | 期望 | 结果 |
|---|---|---|---|
| 1 | 首候选命中、后续候选也命中 | 全部检查完毕后判定：≥2 个不同最终路径命中 → 取第一 + `probe-multiple` | PASS |
| 2 | 首候选命中、后续候选不可读 | 仅 1 个 `hit`；`unreadable` 不触发 `probe-multiple` | PASS |
| 3 | 首候选未命中、第二候选命中 | 采用第二候选（不因首候选失败而中止） | PASS |
| 4 | 两个不同最终路径命中 | `probe-multiple`，采用顺序第一个，另 1 条列入 relatedInformation | PASS |
| 5 | 多来源词法去重为同一路径 | 去重后 1 个候选、只检查 1 次、不报 `probe-multiple` | PASS |
| 6 | 全部候选未命中 | `unresolved`（error，exit 3），relatedInformation 记全部候选结果 | PASS |
| 7 | `--project-check` + `autoDetectDataSource=true` | 枚举调用 0 次、不探测 | PASS |
| 8 | 全部失败 | 检查次数 = 固定候选数 N，不含未声明路径（失败不扩大） | PASS |
| 9 | 权限拒绝与不存在区分 | `unreadable` 与 `miss` 分别记录，探针不合并 | PASS |

**表 9：项目文件编码与 BOM 边界（15 项，P2-R7 新增；其中 10 项为 .NET 实测）**：v7 的 5 项文档一致性断言（`r7_model_bom_*`、`r7_model_10_3_bom`）PASS；`tools/json-text-test.ps1` 实测 61/61 PASS（R6 的 51 项 + R7 新增 10 项），真实退出码 0。实测环境：.NET 9.0.320（`dotnet run -c Release`），临时控制台项目仅链接 `builder/JsonText.cs` + 探针 `Program.cs`，未修改生产源码；BOM 字节 `EF BB BF`。

| 编号 | 输入 | 实测结果 |
|---|---|---|
| T1 | 普通 UTF-8 解码串 `{ "a": 1 }` | OK（解析成功） |
| T2 | 开头 U+FEFF + `{"a":1}` | `json-syntax` 1:1（`0xEF` 非法起始） |
| T3 | 仅 U+FEFF | `json-syntax` 1:1（**不是** `json-empty-text`） |
| T4 | 空文本 | `json-empty-text` |
| T5 | 对象内 U+FEFF（`{ ` + U+FEFF + `"a": 1}`） | `json-syntax` 1:3 |
| T6 | 前导空白 + U+FEFF + `{}` | `json-syntax` 1:3 |
| T7 | 带 BOM 文件 `File.ReadAllText` | OK（BOM 被读取层剥离） |
| T8 | `Encoding.UTF8.GetString(ReadAllBytes)`（手工解码） | `json-syntax` 1:1（BOM 保留） |
| T9 | `new UTF8Encoding(false, true)` 严格解码 | `json-syntax` 1:1 |
| T10 | 无 BOM 文件 | OK |

结论：BOM 是否进入 `JsonText.Read` 取决于字节读取层；契约要求读取层剥离一次、文本层对开头 U+FEFF 保持拒绝（§3.1）。

**表 10：词法规范化键（R1–R7，11 项，P2-R7 新增）**：11/11 PASS。4 项文本断言（`r7_model_lexical_*`）覆盖 §6.2.1 存在性、R1–R7 七条规则、它不是路径解析/安全检查、不解析 junction/symlink/reparse point；7 项模拟（`r7_lex_*`，纯函数）：分隔符统一、大小写不敏感、尾部分隔符、重复分隔符折叠、空段与 `.` 删除、盘符归一、相对/网络/`..` 候选拒绝。

**表 11（补充）：一致性杂项（6 项，P2-R7）**：`r7_dec_duplicate_key_boundary`（重复键最终语义归 Task121、`JsonText` 不自造诊断）、`r7_dec_layer_separation`（文本解析 → Schema → 装载器语义三层分离）、`r7_diag_candidate_unreadable`（新码在 MODEL 与 DECISIONS 一致）、`r7_model_changelog_ordered` / `r7_dec_changelog_ordered`（两份变更记录按 0.1.0→0.2.6 单调）、`r7_blockers_kept`（B-03、B-10、B-11 保持阻塞）。全部 PASS。

**表 12：P2-R8 A1 单候选失败语义与 A2 术语统一（21 项，P2-R8 新增）**：21/21 PASS。7 项 A1 断言（`r8_a1_*`）：§6.5 6b 显式写明单个候选 `miss`/`unreadable` 都不终止整个枚举、其余候选仍各检查一次、整体结论只在 6c 全部检查完毕后产生、不得把单个候选失败当成整个候选集合失败；DECISIONS C-02 第 6/7 条同步；§6.5 6d 的「`unreadable` 不视为命中、不中断枚举」；Schema 两处 description 均含「a single candidate's miss or unreadable result never terminates the enumeration」；§6.6 保留「首候选命中、后续候选全失败或不可读」行。13 项 A2 断言（`r8_a2_*`）：§6.2.1 词法规范化键小节存在且术语统一；「最终候选路径」定义句；「安全判定只认真实路径」；MODEL 与 DECISIONS 的旧术语（「不同最终候选路径」「最终游戏目录候选路径」）只出现在历史段（MODEL > `:660`、DECISIONS > `:270`）；词法去重「不调用 `Path.GetFullPath`、不解析 junction/symlink/reparse point、不访问文件系统」「不构成路径安全检查」「不代替路径安全检查」；§6.5 6c、§7.2 `probe-multiple`、§10.3 第 5 条均改为「词法规范化键」；DECISIONS 第 4/7 条改为词法键；Schema 含 lexical normalization key 且不含旧表述。1 项版本断言（`r8_a2_version_0_2_7`）。

**表 13：P2-R10 A 流实现测试（实测，2026-12-09）**

| 脚本/命令 | 断言数 | 结果 | 真实退出码 |
|---|---|---|---|
| `tools/project-path-test.ps1` | 45 | 0 失败 / 0 跳过 | 0 |
| `tools/project-schema-test.ps1` | 58 | 0 失败 | 0 |
| `tools/project-check-e2e.ps1` | 19 | 0 失败 / 0 跳过 | 0 |
| `dotnet build builder/Neutraled.Builder.csproj -c Release` | — | 0 错误（39 条基线警告） | 0 |

> 表 13 只证明上列脚本在所述环境下的断言结果；`project-check-e2e.ps1` 使用隔离临时项目树，不访问正式游戏安装。

**表 13-P3-R1：Task121 修复后的复测（实测，2026-12-09）**——同一 worktree、同一环境，`tools/project-path-test.ps1` **50** 项（新增 5 项 P3-R1 场景）、`tools/project-check-e2e.ps1` **20** 项（新增 case 20）、`tools/project-context-test.ps1` 32 项、`tools/project-schema-test.ps1` 58 项，全部 0 失败 / 0 跳过、真实退出码 0；`gui Release` 构建 0 错误（57 条基线警告）。新增断言覆盖：路径穿过项目根内普通文件 → `nls-proj-path-parent-not-directory`（error/fatal，不得降级为 `missing`）、普通目录下的缺失子目录仍为 info、junction 逃逸路径上的缺失叶子仍报 `nls-proj-path-escape` 而非新码。

**表 14：P2-R10 B/C/D 实现契约交叉引用（各自 Proposed，未批准）**

| 能力 | 独立契约（Proposed） | 测试与实测 |
|---|---|---|
| Task129/130 IR 语义分析与统一诊断 | `docs/contracts/NLS_SEMANTICS.md` | `tools/nls-semantics-test.ps1` 130 项 / 0 失败 / exit 0 |
| Task131–133 转换接口、GML↔Lua 有界转换、Dialogue 保真边界 | `docs/contracts/NLS_CONVERSION.md` | `tools/nls-conversion-test.ps1` 91 项 / 0 失败 / exit 0；回归 `tools/nls-ir-test.ps1` 61 项、`tools/nls-frontend-test.ps1` 88 项均 0 失败 |
| Task134 内存写回计划（写盘部分 BLOCKED） | `docs/contracts/NLS_WRITEBACK_PLAN.md` | `tools/nls-writeback-test.ps1` 85 项 / 0 失败 / exit 0；写盘仍因 B-03/C-04 未批而阻塞 |
| Task135 兼容性验证（验证性任务，不新增生产契约） | 无独立契约；验证上述三份契约与 117-A CLI 行为 | `tools/nls-compat-test.ps1` 75 项 / 0 失败 / exit 0（72 项 NLS 链 + 3 项 117-A CLI） |

> 表 14 的契约与本契约相互独立；本契约不因这些实现而扩展 117-A 字段语义。
**P2-R7 计数口径**：v7 共 **221** 项 = v6 的 175 项（其中 12 项断言按本轮改写后的实际文本更新，数量不变）+ P2-R7 新增 **46** 项（表 8 的 24 + 表 9 的 5 + 表 10 的 11 + 表 11 的 6）。

**P2-R8 计数口径**：v8 共 **242** 项 = v7 的 221 项（其中 **12** 项断言按 A2 术语修订后的实际文本更新：`r5_dec_ten_bounds`、`r6_65_multiple_distinct_only`、`r6_66_multiple_counts_distinct`、`r6_72_probe_multiple_distinct`、`r6_10_3_final_path`、`r6_4_8_final_dedup`、`r6_dec_a05_final_path`、`r6_dec_c02_final_path`、`r6_schema_final_path_dedup`、`r7_model_changelog_ordered`、`r7_dec_changelog_ordered`、`c02_version_0_2_7_everywhere`；数量不变）+ P2-R8 新增 **21** 项（表 12）。
命令（临时脚本，未入库）：`$env:PYTHONPATH="<临时 pylib>"; python validate_v8.py <worktree>`；原始输出 `RESULT: OK checks=242 failures=0`，**真实退出码 0**。脚本对每个 INVALID 用例断言「预期错误位置 + keyword」实际出现，而非只看文件是否失败；矩阵逐条断言 Schema 结果与语义结果，而非只看示例通过。**边界**：C-02 的 24 项文本级断言、表 6 的 29 项文本级断言与 6 项候选枚举模拟、表 8–表 10 的方案 B/词法/BOM 断言与模拟均为**契约级验证**——它们检查文档/Schema/决策登记的一致性，以及按 §6.5 规则实现的纯函数模型；不证明生产装载器的注册表读取、VDF 解析或真实文件系统探测行为（尚无生产装载器）。

**迭代记录（如实保留）**：首次运行（DECISIONS 尚未补 C 字段时）输出 `RESULT: FAIL cases=56 failures=3`（当时脚本用硬编码 `cases=56` 口径，现已改为动态 `checks` 计数）、退出码 1，3 个失败均为 `decision_pack_keyword:*` 计数为 0；补写 C 决策摘要与各小节字段后复跑为 0 失败、退出码 0。Schema/矩阵/路径探针在两次运行中均全部通过。P2-R4 首跑 v4 输出 `RESULT: FAIL checks=111 failures=2`、退出码 1：`c02_decisions_not_ratified`（断言词只在 MODEL 出现，DECISIONS 的表述是「探测范围口径已在 §6.5 统一，但裁定本身未发生」）与 `c02_no_stale_0_2_2_proposed`（历史变更记录合法保留旧版本标记，断言过严）；修正断言后复跑 `RESULT: OK checks=111 failures=0`、退出码 0。失败未被弱化规则掩盖，只修正断言的证据定位。P2-R5 首跑 v5（此时仅含文本级断言）输出 `RESULT: OK checks=141 failures=0`、退出码 0；随后追加 6 项候选枚举模拟，复跑 `RESULT: OK checks=147 failures=0`、退出码 0。P2-R6 首跑 v6 输出 `RESULT: FAIL checks=175 failures=2`、退出码 1：`r6_10_3_final_path`（断言串跨过了 §10.3 的 Markdown 加粗标记 `**`，导致实际文本不连续）与 `r6_dec_c02_final_path`（同一原因，DECISIONS 第 7 条中的 `**不同最终候选路径**` 被加粗分隔）；修正断言为不含加粗标记的连续片段后复跑 `RESULT: OK checks=175 failures=0`、退出码 0。失败未被弱化规则掩盖，只修正断言的证据定位。**P2-R7 首跑 v7**（内容与 v6 一致，仅更新版本与终止语义锚点）输出 `RESULT: FAIL checks=175 failures=10`、退出码 1：10 项均为旧断言锚点与 R7 改写后的实际文本不一致（版本号、`notratified` 新句、R5 终止语义、步骤 3/§10.3/A-05/Schema 描述、R6 的 multiple/§10.3/§6.4 锚点），不是契约缺陷；逐条按实际文本修正后二跑 `RESULT: OK checks=175 failures=0`。追加 R7 的 46 项后**三跑** `RESULT: FAIL checks=221 failures=5`、退出码 1：`r7_model_66_nine_cases`（断言写「多来源同路径去重」，实际文本为「多来源去重为同一路径」）、`r7_model_lexical_not_security`（缺「不得以词法去重代替路径安全检查」一句，已补入 §6.2.1）、`r7_diag_candidate_unreadable`（DECISIONS 只写短码，已改为全码）、`r7_dec_changelog_ordered`（DECISIONS 变更记录用反引号 `0.2.x` 无 `-proposed` 后缀，旧正则匹配为空）、`r7_blockers_kept`（DECISIONS 写作 `B-03/B-10/B-11` 斜杠形式）；修正断言与两处文档文本后**四跑** `RESULT: OK checks=221 failures=0`、退出码 0。另 `tools/json-text-test.ps1` 首跑编译失败：断言误用 `JsonTextErrors.Empty`，实际常量为 `JsonTextErrors.EmptyText`（`builder/JsonText.cs`），修正后 61/61 PASS、真实退出码 0。失败未被弱化规则掩盖，只修正断言的证据定位或补齐契约中本应存在的声明。 **P2-R8 首跑 v8**（v7 内容未改，直接对 A1/A2 修订后的文档运行）输出 `RESULT: FAIL checks=221 failures=11`、退出码 1：11 项均为旧断言仍指向 A2 修订前的术语/版本（`r5_dec_ten_bounds` 的候选总数措辞、`r6_65_multiple_distinct_only`/`r6_66_multiple_counts_distinct`/`r6_72_probe_multiple_distinct`/`r6_10_3_final_path`/`r6_4_8_final_dedup`/`r6_dec_a05_final_path`/`r6_dec_c02_final_path`/`r6_schema_final_path_dedup` 的「最终候选路径」旧口径、`r7_*_changelog_ordered` 的 0..6 期望、`c02_version_0_2_6_everywhere` 的旧版本号），不是契约缺陷；逐条按 A2 新术语修正断言后加 R8 组 21 项，复跑 `RESULT: OK checks=242 failures=0`、退出码 0。失败未被弱化规则掩盖，只更新断言的证据锚点并补新增断言。

**行数统计口径（P2-R3 修正，P2-R4/P2-R5 更新）**：上一份交付报告用 PowerShell 5.1 `Get-Content` 统计行数，得到 `PROJECT_MODEL.md` 275 行、`PROJECT_MODEL_DECISIONS.md` 67 行；实测（Python 按 LF `splitlines()`、.NET `File.ReadAllLines`、`git show | wc -l` 一致）0.1.0 版本为 364/115 行，0.2.1 版本为 500/123/161 行。本节写入前的 **0.2.3 主体实测：MODEL 601 行 / DECISIONS 193 行 / Schema 162 行**；字节数 62,625 / 25,874 / 9,400；SHA-256 前 16 位 `3FC99D62775EF305` / `BE6950E63F8D06F1` / `32CFDCB6119C605B`（文件不能包含自身哈希，写入本记录后的最终行数与 SHA 以交付报告与 `git show` 为准）。**0.2.4 主体实测（P2-R5，本节写入前）：MODEL 621 行 / DECISIONS 197 行 / Schema 162 行；字节 70,136 / 28,346 / 10,002；SHA-256 前 16 位 `18AD4157D1F594FA` / `980F8669EAD10E80` / `D88395EC5726A1C2`。**上一版 0.2.2 主体为 MODEL 566 行 / DECISIONS 184 行 / Schema 162 行（字节 55,979 / 24,077 / 9,110），其交付提交对象为 MODEL 586 行 / DECISIONS 184 行 / Schema 162 行。差异原因：PS 5.1 对无 BOM 的 UTF-8 文件按 ANSI/GBK 解码，行数被误算；本次以 LF 行数为准。GitHub 网页本次仍未成功读取（本机 HTTPS 探测超时），因此不引用网页行数。**0.2.5 主体实测（P2-R6，本节写入前）：MODEL 634 行 / DECISIONS 213 行 / Schema 162 行；字节 74,927 / 33,159 / 10,281；SHA-256 前 16 位 `1485FB0B9B8212C7` / `3F16A61CBEC525CA` / `CD432DE8420A75A4`。**0.2.6 主体实测（P2-R7，本节写入前）：MODEL 708 行 / DECISIONS 278 行 / Schema 163 行；字节 89,771 / 45,300 / 10,716；SHA-256 前 16 位 `0E4D278F247F953E` / `B495109783E449B0` / `ED3B892728D6A20C`。****0.2.7 主体实测（P2-R8，本节写入前）：MODEL 752 行 / DECISIONS 286 行 / Schema 163 行；字节 99,858 / 48,103 / 11,127；SHA-256 前 16 位 `5E039B752EE6397A` / `3B328750E402C24E` / `DDECD467CB982BF5`。**

**P2-R10 契约校验计数口径**：v10 共 **276** 项 = v9 的 252 项（P2-R9 时实测 `RESULT: OK checks=252 failures=0`）+ P2-R10 新增 **24** 项（`r10_*`，覆盖 §6.2.2、§6.4 不可验证路径、§7.2 fatal 标注、§7.3 severity/Fatal/退出码分层、§10.3 第 13–14 条、表 13–14、§11 与两份变更记录、版本 0.2.9 一致性、C-02 未实现生产探测声明、B-03/B-10/B-11 阻塞保留）。其中 5 项旧版本断言按 0.2.9 更新（`r8_a2_version_now_current`、`r9_versions_all_current`、`r7_model_changelog_ordered`、`r7_dec_changelog_ordered`、`c02_version_current_everywhere`），数量不变。命令（临时脚本，未入库）：`$env:PYTHONPATH="<临时 pylib>"; python validate_v10.py <worktree>`；原始输出 `RESULT: OK checks=276 failures=0`，**真实退出码 0**。本段只证明文档/Schema/决策登记的一致性，不证明生产装载器、真实文件系统探测或 §6.2.2 的运行时行为。另：D 流独立脚本（`tools/nls-writeback-test.ps1` 85 项、`tools/nls-compat-test.ps1` 75 项）为真实运行结果，独立于 v10 的 276 项，不计入该计数。

**0.2.9 主体实测（P2-R10，本节写入前）**：MODEL 801 行 / DECISIONS 287 行 / Schema 162 行；字节 113,701 / 49,409 / 11,127；SHA-256 前 16 位 `50C4105CA2B10A34` / `09F5BA91FCF7F580` / `F9C0DF533BA5297B`（文件不能包含自身哈希，写入本记录后的最终行数与 SHA 以交付报告与 `git show` 为准）。
**机器验证的边界**：以上全部是 **Schema 与测试模型** 的验证。当前没有生产装载器，因此 `nls-proj-version-unsupported` 的**真实实现**、路径规范化/真实路径/重解析点逃逸/`mods` 包含性、原子写回与失败回滚**均未实现、未测试**；不得把本节当作这些能力的通过证据（§6.6、§10.3）。人工阅读不算机器校验通过。
> 原始输出由本轮校验脚本现场生成（脚本与日志在仓库外临时目录，不提交）；上表为脚本实际运行结果。

## 11. 未决事项

见 `docs/contracts/PROJECT_MODEL_DECISIONS.md`：A 类 **12** 项（实施者可定；仅为推荐，待实现评审确认）、B 类 **11** 项（与既有契约协调；逐项状态与证据等级见该文件「B 类逐项状态」表）、C 类 **8** 项（需 Owner 裁定，**全部未裁定**；C-01..C-08 均影响本契约冻结或实现范围，C-04 影响写回实现，C-08 影响读取宽容度与调用边界）。本轮把版本语法/语义分层实现为 C-01 下的**暂定分支**，不构成对 C-01 的裁定。本契约冻结前必须关闭或显式降级 C 类与 B 类阻塞项。

本轮（P2-R4）只统一 C-02 的探测边界表述（§6.5），**不构成对 C-02 的裁定**；C-02 仍为 Proposed。B-03、B-10、B-11 保持阻塞，未因本轮文档修订关闭。

本轮（P2-R5）补齐 C-02 的允许检查候选集合（Steam 客户端安装目录 + 已声明库根的有限列表，§6.5 第 3–4 条）与终止条件（命中即停、枚举即止、不重试不扩大，§6.5 第 6 条；该终止条件已在 P2-R7 被方案 B 取代，见下段），**仍不构成对 C-02 的裁定**；C-02 仍为 Proposed。B-03、B-10、B-11 保持阻塞，未因本轮文档修订关闭。

本轮（P2-R6）把 C-02 的去重对象从「库根」修正为「最终游戏目录候选路径」：候选按最终路径规范化去重、保留首次出现顺序，多命中只统计不同最终候选路径（§6.5 第 4 条/6a、§6.6、§7.2、§10.3）。**仍不构成对 C-02 的裁定**；C-02 仍为 Proposed。B-03、B-10、B-11 保持阻塞，未因本轮文档修订关闭。

本轮（P2-R6）新增 C-08（JSON 输入宽容度：严格 RFC 8259 vs 宽松注释/尾逗号），状态 Proposed、未裁定；`JsonText` 与 `ConfigFile` 的差异与最小接口边界见 DECISIONS C-08。

本轮（P2-R7）处理 C-02 的「多命中」与「命中即停」逻辑矛盾：DECISIONS C-02 下新增专门冲突说明、两个完整方案（A First-hit-stop / B Bounded-full-enumeration）、6 维比较、推荐（方案 B）与批准措辞；MODEL §6.5 终止条件改为 6a 预先枚举 → 6b 逐候选只读检查 → 6c 全部检查完毕后判定，区分 `hit`/`miss`/`unreadable`/`invalid-candidate`，并新增 `nls-proj-datasource-probe-candidate-unreadable`（warning）。**仍不构成对 C-02 的裁定**；C-02 仍为 Proposed。另新增 §6.2.1 词法规范化键（R1–R7，明确不是真实路径解析、不得代替路径安全检查）与 §3.1 编码/BOM 读取层边界（T1–T10 实测；写入统一 UTF-8 无 BOM + LF，读取层剥离一次，文本层拒绝开头 U+FEFF），后者并入 C-08 的编码分支；C-08 仍为 Proposed、未裁定。B-03、B-10、B-11 保持阻塞，未因本轮文档修订关闭。

本轮（P2-R8）只做两项修补，**均不构成对 C-02 的裁定**：A1 在 §6.5 6b 显式写明单个候选的 `miss`/`unreadable` 都不终止整个枚举（其余候选仍各检查一次，整体结论只在 6c 全部检查完毕后产生），DECISIONS C-02 第 6/7 条同步；A2 把 C-02 的去重与多命中计数统一为「**词法规范化键**」（§6.2.1），保留下来的候选路径文本称「**最终候选路径**」，路径安全判定仍只认「**真实文件系统路径**」，并声明词法去重不访问文件系统、不调用 `Path.GetFullPath`、不解析 junction/symlink/reparse point、不代替路径安全检查。C-02 仍为 Proposed；B-03、B-10、B-11 保持阻塞，未因本轮文档修订关闭。

本轮（P2-R9）在基线 `b711b68` 上实现生产读取管线（严格 UTF-8 字节解码、开头单个 BOM 剥离、空文件/BOM-only/非法编码三者区分、版本比较不使用 `int.Parse`、缺失与显式 null 逐字段区分）、真实 Draft 2020-12 Schema 校验（内嵌资源，fail-closed）、路径安全校验（文本规则与真实路径解析分层，reparse point 逃逸 fail-closed、访问失败不当通过）、`ProjectContext`/`ProjectMigration` 核心（迁移不写文件，B-03 未批）、LanguageUnit/ResourceIdentity 加固与 NLS 前端/IR 切片。契约只补三个实现诊断码（`nls-proj-file-bom-only`、`nls-proj-schema-violation`、`nls-proj-schema-unavailable`）与 §10.3 第 12 条。**不构成对 C-01..C-08 中任何一项的裁定**；C-02/C-08 仍为 Proposed；B-03、B-10、B-11 保持阻塞，未因本轮实现关闭；B-09 仍为非阻塞的仓库卫生缺口。

本轮（P2-R10）在 A 流修复并实测路径安全（缺失叶子父目录包含检查、父目录逃逸与不可读区分、`gameRoot` 目录/`dataWin` 文件类型判定）、severity 与 Fatal 及退出码一致性、Schema 元校验 fail-closed（§6.2.2、§6.4、§7.2、§7.3、§10.3 第 13–14 条）；B/C/D 流的实现事实记录在各自独立契约（`NLS_SEMANTICS.md`、`NLS_CONVERSION.md`、`NLS_WRITEBACK_PLAN.md`），本契约只交叉引用（§10.4 表 14）。**不构成对 C-01..C-08 中任何一项的裁定**；C-02 仍为 Proposed 且本轮未实现生产自动探测；C-08 仍为 Proposed；B-03、B-10、B-11 保持阻塞；B-09 仍为非阻塞的仓库卫生缺口。


## 12. 参考

| 参考 | 用途 | 可复核性 |
|---|---|---|
| `docs/contracts/NLS_LANGUAGE_UNIT.md`（本地未跟踪；哈希见 §1.3） | 诊断信封、版本政策（Proposed）、Gate 三态 | **不可从公开远端复核** |
| `docs/ROADMAP.md`（本地 `task/p1-r2-r3` @ `ed73aea`；blob 见 §1.3） | T2-2/T2-3、Phase 2 交付门 | **不可从公开远端复核** |
| `docs/PROJECT_DEFINITION.md`（本地未跟踪；哈希见 §1.3） | 契约目录规划、版本号、证据分级 | **不可从公开远端复核** |
| `reports/P2_R_I1_GATE_BLOCKED_TASK117A.md`（本地 `reports/`，不提交） | Task 117 的 13 项门禁与字段缺口 | 仅背景，不作事实来源 |
| `docs/contracts/PROJECT_MODEL_DECISIONS.md`（本分支） | A/B/C 决策登记 | 可复核（本分支） |

## 13. 变更记录

| 日期 | 变更 |
| 2026-12-07 | 初稿（`0.1.0-proposed`）：字段语义、版本策略、路径规则、117-A/B/C 边界、所有权提案、诊断码草案、Schema + 4 示例及实际校验记录。状态 Proposed，未批准、未冻结。 |
| 2026-12-07 | P2-R3 修订（`0.2.0-proposed`）：新增 §1.3 来源可复核性；重写 §6（三类路径基准/允许根/绝对路径、文本级 `..`、重解析点、数据源顺序、`--project-check` 禁探测、测试设计）；新增 §5.2 校验阶段与 §5.5 三形态兼容影响；修正决策引用（A-08/A-09/C-05/C-06）与 A 类计数 12；Schema 增加盘符相对拒绝与 custom 条件；新增 5 个边界示例（共 9 个）并重跑校验；修正行数统计口径。仍为 Proposed，未批准、未冻结。 |
| 2026-12-07 | P2-R3 审计修补（`0.2.1-proposed`）：§4.1 通配码族改为具体码、§7.2 增 `nls-proj-id-invalid`；Schema 三 pattern 收紧单前导分隔符并新增第 10 个示例；§3 引用改为 NLU BL-07；§7.1 排序键与 NLU 的冲突登记 B-11；GameData 所有权/Project 命名与 NLU 的差异登记 B-10；§10.1/10.2/10.4 同步 10 例；§11 B 类 11 项、C 类全部未裁定（含 C-04）；来源路径与行数口径修正。 |
| 2026-12-08 | P2-R3 第二轮（`0.2.2-proposed`）：修复版本兼容与 Schema 的确定性矛盾——Schema 的 `schemaVersion` 由 `^1\.[0-9]+$` 改为纯语法 `^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$`，使 `"2.0"`/`"0.9"` 通过 Schema 后由阶段 3 以 `nls-proj-version-unsupported` 拒绝；`project-invalid-version.json` 改为 `"v1"`，新增 `project-semantic-version-unsupported.json`（共 11 个示例）；重写 §4.2/§5.1/§5.2/§5.3/§5.5，新增 §5.6 版本矩阵；新增 §6.7 路径规则逐项复核；§7.2/§8.2/§10/§11 同步；DECISIONS 增加 Owner 决策包与 B 类状态表。仍为 Proposed，未批准、未冻结。 |
| 2026-12-08 | P2-R4 C-02 探测边界一致性（`0.2.3-proposed`）：§6.5 重写为唯一探测口径（默认 false / 仅 `kind=steam` 且 `gameRoot` 缺省且显式开启 / 仅标准 Steam 库布局 / 不扫描任意磁盘与用户目录 / 失败不扩大 / `--project-check` 始终不探测 / 只读）；§4.5、§4.8、§6.4 步骤 3–4、§6.6、§10.3、§11 同步，删除「扩大只读探测范围」；DECISIONS C-02 与 A-05、Schema description 同步。C-02 仍未裁定。 |
| 2026-12-08 | P2-R5 候选集合与终止条件（`0.2.4-proposed`）：§6.5 增加有限允许检查集合（3a Steam 客户端安装目录候选、3b `libraryfolders.vdf` 声明的全部库根候选）、候选枚举与去重顺序、单候选检查内容、终止条件 6a–6d（命中即停、枚举即止、元数据失败不补充候选、不重试）与「既定集合 ≠ 范围扩大」；§4.5、§4.8、§6.4、§6.6、§7.2（新增 3 个探测诊断码）、§10.3、§11 同步；DECISIONS C-02/A-05 与 Schema description 同步。C-02 仍未裁定。 |
| 2026-12-08 | P2-R6 候选终路径去重（`0.2.5-proposed`）：§6.5 第 4 条的去重对象由库根改为**最终游戏目录候选路径**（保留首次出现及顺序），候选总数改为最终去重后的候选路径数量；§6.5 6a、§6.6、§7.2、§10.3、§4.5、§4.8 同步；DECISIONS C-02/A-05 同步；新增 C-08（JSON 输入宽容度）与 `JsonText` 最小接口边界。C-02/C-08 均未裁定。 |
| 2026-12-08 | P2-R7 终止语义与编码边界（`0.2.6-proposed`）：C-02 终止条件由「命中即停」改为方案 B「检查前预先枚举并去重 → 逐候选只读检查 → 全部检查完毕后判定」（§6.5 6a–6g），区分 `hit`/`miss`/`unreadable`/`invalid-candidate`，新增 `nls-proj-datasource-probe-candidate-unreadable`（warning）；§6.2 新增 §6.2.1 词法规范化键（7 条规则）并声明它不是路径解析/安全检查；新增 §3.1 编码与 BOM 读取层边界（含 T1–T10 实测）、诊断码 `nls-proj-file-encoding`；§1.1/§4.5/§4.8/§6.4/§6.6（新增 9 类探测测试）/§7.2/§10.3/§11 同步；变更记录按版本号重排（0.1.0→0.2.0→0.2.1→0.2.2→0.2.3→0.2.4→0.2.5→0.2.6）。C-02/C-08 仍为 Proposed、未裁定。 |
| 2026-12-08 | P2-R8 A1/A2 术语与语义修补（`0.2.7-proposed`）：§6.5 6b 显式写明单个候选 `miss`/`unreadable` 不终止整个枚举、整体结论只在全部候选检查完毕后产生；C-02 去重与多命中计数统一为 §6.2.1 的**词法规范化键**、保留路径文本称**最终候选路径**、安全判定保留**真实文件系统路径**；§4.8/§6.2.1/§6.5 6a/6c/§6.6/§7.2/§10.3/§11 与 DECISIONS A-05/C-02、Schema 两处 description 同步；声明词法去重不访问文件系统、不调用 `Path.GetFullPath`、不解析 junction/symlink、不代替路径安全检查。C-02/C-08 仍为 Proposed、未裁定。 |
| 2026-12-09 | P2-R9 实现层同步（`0.2.8-proposed`）：新增 `nls-proj-file-bom-only`（error，仅 BOM 无有效字节）、`nls-proj-schema-violation`（error，阶段 2 Schema 违例、非 fatal）、`nls-proj-schema-unavailable`（error，校验器/内嵌 Schema 不可用、fail-closed）；§10.3 新增第 12 条真实 Schema 校验；`nls-proj-path-missing` 补注 `mods[].path` 缺失在本轮记 info；§11 追加 P2-R9 段。C-01..C-08 仍未裁定，B-03/B-10/B-11 保持阻塞。 |
| 2026-12-09 | P2-R10 A 流实现同步（`0.2.9-proposed`）：新增 §6.2.2 缺失叶子真实路径检查（父目录逃逸仍拒绝、缺失与不可读区分、词法键不得作安全判据）；§6.4 失败表补「真实路径链不可验证」；§7.2 `schema-unavailable` 覆盖元校验/编译/无 issue 兜底；§7.3 明确 severity、Fatal 与退出码的分层及三态核对；§10.3 新增第 13–14 条；§10.4 新增表 13（A 流实测）与表 14（B/C/D 实现契约交叉引用）；§11 追加 P2-R10 段。C-01..C-08 仍未裁定；C-02 未实现生产探测；B-03/B-10/B-11 保持阻塞。 |
| 2026-12-09 | P3-R1 Task121 修复项（契约版本保持 `0.2.9-proposed`）：新增 `nls-proj-path-parent-not-directory`（error，fatal，**Proposed 不冻结**，见 DECISIONS C-09）；§6.2.2 增加第 6 条「缺失目标的最近已存在前缀必须是目录」，明确路径穿过普通文件不属「缺失叶子」；§6.4 失败表同步；实现落点由 `TryResolveReal` 更正为 `ResolveReal`。C-01..C-08 与新增 C-09 均未裁定。 |
