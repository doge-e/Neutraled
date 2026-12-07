# Project Model 契约（project.json v1 草案）

| 字段 | 值 |
|---|---|
| 文档 ID | T2 契约候选：Project Model（对应 Task117-A） |
| 状态 | **Proposed — Not Approved — Not Frozen** |
| 契约版本 | `nls-project-model/0.1.0-proposed` |
| Schema 版本 | `project.schema/1.0-proposed`（`urn:neutraled:project.schema:1.0-proposed`） |
| 基线 commit | `8c9aca443d239e6017cd280d48a5ae1dff8bd869`（origin/main，2026-12-07 核对） |
| 依赖 | Task118 LanguageUnit（117-B）、Task120 ProjectContext（117-C）、Task121 Validation（版本判定/装载器） |
| 效力 | 本文件是 Task117-A 的设计草案。它**不**构成批准、冻结、实现授权，也**不**改变任何 Gate；所有条目在被 Owner 书面批准并去掉 `-proposed` 之前均无约束力。 |

> 本文件不写生产 C#、不修改 `csproj`、不实现装载器、不触碰任何游戏文件。示例路径 `D:/Games/DELTARUNE` 为虚构占位，不代表任何真实机器布局。

## 1. 范围与非目标

### 1.1 本契约定义什么（117-A）

1. `project.json` 的**位置与发现规则**、顶层字段集合、每个字段的类型/必填性/默认值/约束/空值与非法输入处理。
2. **版本兼容策略**：缺失版本、当前版本、可兼容次版本、更高主版本、非法形态、写回规则。
3. **路径与数据源语义**：相对路径基准、绝对/UNC/设备路径、`..` 穿越、不存在/不可读/类型不符、外部 `data.win` 引用、项目根与 `.ntl/` 职责。
4. **Task117-A/B/C 的内容边界**与字段级依赖表。
5. **Project / EditorDocument / GameData 的所有权与生命周期**提案。
6. **诊断类别与诊断码**（复用 `nls-diagnostic/1.0.0` 信封）。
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

## 2. 术语

| 术语 | 定义 |
|---|---|
| **Project** | 一个 `project.json` 所描述的翻译/Mod 工作单元；拥有数据源引用、语言单元声明与工具设置。 |
| **项目根（project root）** | 包含 `project.json` 的目录。相对路径一律以它为基准（§6.1）。 |
| **`.ntl/`** | 项目根下的**运行数据**目录（缓存、审计、锁、临时产物）。它不是项目文件的组成部分，`project.json` 不引用它，工具不得把它写入项目文件。 |
| **ProjectFile** | `project.json` 的内存表示（不可变快照）；不持有资源、不持有游戏数据。 |
| **EditorDocument** | Studio 打开项目后的编辑上下文；**借用** ProjectFile 与 GameData，不拥有它们。 |
| **GameData** | 从 `data.win` 解析出的只读游戏数据视图；由宿主加载并在进程级缓存。 |
| **Session** | 一次打开/检查/关闭的生命周期边界；借用视图，不负责释放被借用的对象。 |

## 3. 项目文件位置与发现

| 规则 | 提案 | 依据/状态 |
|---|---|---|
| 文件名 | 固定 `project.json`（小写，无变体） | A-01（实施者可定） |
| 位置 | 项目根下的 `project.json`；**不向上搜索**，不读父目录同名文件 | A-01 |
| 显式优先 | 调用方显式给路径时以显式路径为准；未给时以「当前目录是否存在 `project.json`」判定，不递归探测 | A-05 的延伸 |
| 多项目 | 一个进程可打开多个项目，每个项目独立；不共享可变对象 | 117-C |
| `index/` | `index/*.json` 不是项目文件的真相来源；装载项目**不得**依赖或写回它（与既有 BL-04 一致） | 既有 Proposed 基线 |

`.ntl/` 的写入内容与格式不属于本契约（属于锁/审计/缓存各自契约）。本契约只规定：**`project.json` 不声明、不引用 `.ntl/` 的路径；`.ntl/` 不出现在提交的仓库文件中。**

## 4. 顶层结构与字段

### 4.1 字段总表

S = Schema 结构校验（`project.schema.json`），L = 装载器语义校验（Task 121 实现），— = 不适用。

| 字段 | JSON 类型 | 必填 | 默认值 | S 约束 | L 语义 | 缺失/空值/非法 | 诊断码 | 依据/待裁定 |
|---|---|---|---|---|---|---|---|---|
| `schemaVersion` | string | 读：否；写：是 | 缺失→`"1.0"` + warning | `^1\.[0-9]+$`，≤16 字符 | 主版本 1 才接受 | 缺失=宽容读；非字符串/非法形态=拒绝；major>1=拒绝 | `nls-proj-version-*` | §5；B-01/C-01 |
| `id` | string | 是 | 无 | `^[a-z0-9][a-z0-9._-]*$`，1–64 | 稳定身份；跨项目唯一性由 121 检查 | 缺失=拒绝；大写/空格/Unicode=拒绝 | `nls-proj-id-invalid` | A-10；C-06 |
| `displayName` | string | 是 | 无 | 1–128 字符 | 非空白，无控制字符；可本地化 | 缺失/空串/纯空白=拒绝 | `nls-proj-field-invalid` | A-11 |
| `dataSource` | object | 是 | 无 | 见 §4.5 | 见 §6 | 缺失=拒绝；`kind` 非法=拒绝 | `nls-proj-datasource-*` | C-02 |
| `languageUnits` | array | 否 | `[]` | 元素为 opaque object（117-A） | 117-B 定义元素语义；117-A 只保留 | 非数组=拒绝；元素非 object=拒绝 | `nls-proj-field-type` | 117-B；C-04 |
| `mods` | array | 否 | `[]` | 元素 `{path, enabled?}`，`path` 为项目相对路径 | `enabled` 缺省 true（不因此回写）；mod 加载语义不属本契约 | 非数组/元素缺 path=拒绝；绝对路径/穿越=拒绝 | `nls-proj-mod-path-*` | 与 Task 83 无冲突 |
| `settings` | object | 否 | `{}` | 已知键：`autoDetectDataSource` boolean | 未知键保留；不因默认值回写 | 非 object=拒绝 | `nls-proj-field-type` | A-03 |

顶层未知字段：**允许**（`additionalProperties: true`），读取保留、写回不丢弃（§4.9）。这保证向前兼容：较新工具写入的新字段在旧工具打开后不会被静默删除。

### 4.2 `schemaVersion`

- 类型：**字符串** `"major.minor"`（例 `"1.0"`）。不使用 JSON 数字：数字无法区分 `1.10` 与 `1.1`，且浮点解析在跨语言实现中不稳定（B-01、C-01）。
- 当前支持：`major = 1`、`minor = 0`（本草案唯一已知次版本）。
- 写入：新建项目写 `"1.0"`；保存既有项目时**保留**其未知 minor（不静默降级，见 §5.3）。
- 兼容旧形态：读层接受旧提案中的**整数 `1`**（视为 `"1.0"`，写回统一为字符串），并在内部记录 `legacyIntegerVersion = true`。
- 非法形态：`1.5`（数字小数）、`1`（数字整数以外的数字？整数 1 例外）、`"1.0.0"`、`"v1"`、`null`、`""`、负数、布尔——一律拒绝（`nls-proj-version-malformed`）。整数 1 的例外**仅限**读层兼容；新写入必须是字符串。

### 4.3 `id`

- 稳定身份：从创建那一刻起不变；`displayName`、目录名、时间戳都不是 id 的来源，也不得在重命名时改变实体。
- 约束：小写 ASCII、首字符为字母或数字、允许 `.` `_` `-`、长度 1–64。不接受 Unicode、空格、路径分隔符、控制字符（A-10）。
- 唯一性：同一进程内打开的两个项目不得有相同 `id`（Task 121 检查，schema 无法表达）；跨机器/跨仓库的全局唯一性**不**保证（C-06）。

### 4.4 `displayName`

- 必填、非空、≤128 字符；允许 Unicode；不允许纯空白或含控制字符（装载器校验）。
- 仅用于显示；不得作为路径、锁名、缓存键或身份的一部分。

### 4.5 `dataSource`

| 子字段 | 类型 | 必填 | 约束 |
|---|---|---|---|
| `kind` | string | 是 | `"steam"` 或 `"custom"`；1.x 不新增取值 |
| `gameRoot` | string | 建议 | 项目根相对或绝对路径；禁 UNC/设备/双分隔符/ `..`；长度 ≤512 |
| `dataWin` | string | 否 | 显式 `data.win` 路径；末段必须以 `.win` 结尾；缺省时解析 `<gameRoot>/data.win` |

- `kind = "steam"`：`gameRoot` 缺省时可由 Steam 安装布局推导（`steam://rungameid/1671210` 对应的库）；推导**只读**，不写注册表、不改游戏目录。
- `kind = "custom"`：`gameRoot` 必填；装载器验证目录存在且包含可解析的 `data.win`。
- 两者都不复制游戏文件进项目；项目文件只保存引用（与「vanilla 永不修改」一致）。
- 安全取舍与产品取舍分开表述：**安全性**（不得穿越、不得通过路径逃出项目根/游戏根）是硬约束；**产品行为**（是否允许绝对路径、是否自动探测）是决策项（C-02）。

### 4.6 `languageUnits`

- 117-A：只保证它是一个数组、元素是不透明对象，读取后原样保留（写回不得丢失）。
- 117-B：元素结构（`unitId`、`kind`、来源、排序、指纹）由 Task118 契约拥有；本文件中的 `{"unitId","kind"}` 示例仅是**占位演示**，不是已定义的正式字段。
- 空数组与字段缺失等价（均视为「未声明语言单元」）。

### 4.7 `mods`

- 每项：`path`（必填，项目相对路径，指向 `mods/` 下的目录或 `.ntlmod`）+ `enabled`（可选，缺省 true）。
- 本契约**不**定义 mod manifest 校验、加载顺序、依赖解析、启用/禁用副作用；那些属于 Task 83 / Phase 3。
- `enabled` 缺省为 true 是**读取语义**；装载器不得因为「默认了 true」就回写文件（避免无意义 diff）。

### 4.8 `settings`

- 对象；已知键 `autoDetectDataSource`（boolean，默认 false）。
- 未知键必须保留（A-03）。设置变更必须显式保存，不在装载时回写。
- `autoDetectDataSource = true` 只允许在**显式加载/检查**时探测标准 Steam 布局；`--project-check` 默认不探测、不写盘（§6.4）。

### 4.9 未知字段的保留与写回

1. 读取：未知字段进入「保留集合」，装载器不得因其存在而失败（`nls-proj-unknown-field`，severity `hint`）。
2. 写回：保留集合原样写回（同名字段更新值，未知字段不动）。
3. 拒绝：未知字段**不能**用于绕过已知字段校验（例如用 `"dataSource2"` 规避 `dataSource` 校验）；未知字段不参与装载决策。
4. 冲突：若未来版本把某个保留字段提升为正式字段，写回时以正式字段规则为准，并在 `nls-proj-unknown-field` 的 `relatedInformation` 中记录一次提示。

## 5. 版本兼容策略

### 5.1 判定表

| 输入形态 | 读行为 | 写行为 | 诊断 | 退出码 |
|---|---|---|---|---|
| `schemaVersion` 缺失 | 视为 `"1.0"`，继续 | 写入 `"1.0"` | `nls-proj-version-missing`（warning） | 0 |
| `"1.0"`（当前） | 正常 | 写 `"1.0"` | 无 | 0 |
| `"1.<minor>"`，未知 minor > 0 | 按 v1 规则读；未知 minor 只 warning | 保留原 minor，不降级 | `nls-proj-version-minor-unknown`（warning） | 0 |
| 整数 `1`（旧提案形态） | 视为 `"1.0"`，记录 legacy 标记 | 写 `"1.0"`（字符串） | `nls-proj-version-legacy`（info） | 0 |
| 更高主版本（`"2.0"` 等） | **拒绝**，不猜测迁移 | 不写 | `nls-proj-version-unsupported`（error） | 3 |
| 非法形态（`"1.0.0"`、`1.5`、`"v1"`、`""`、`null`、负数、布尔） | **拒绝** | 不写 | `nls-proj-version-malformed`（error） | 3 |

退出码映射复用 `nls-diagnostic/1.0.0` §6.3：`error > 0 → 2`（可加载但有问题）／契约/IO/锁失败 → 3。版本拒绝属于「无法安全加载」，故为 3（B-02）。

### 5.2 缺失版本的宽容读与 Schema 的关系

Schema 允许省略 `schemaVersion`（只约束「出现时」的形态），因为宽容读是**装载器语义**；把缺失写成 Schema 必填会让「宽容读」与「机器校验」互相矛盾。写入形态由装载器保证必含 `"1.0"`——这是 Schema 表达不了的「写时规则」，列为实现验证项（§10.3）。

### 5.3 写回不降级

读取 `"1.3"` 的项目，保存时保留 `"1.3"`（同时写回保留字段），不得静默改写成 `"1.0"`——降级写回会让较新工具写入的语义丢失，且用户无法看出文件被改写。若必须降级（例如用户显式选择「导出为 v1.0」），那是 Task122 迁移器的显式操作，不是 117-A 的默认行为。

## 6. 路径与数据源语义

### 6.1 相对路径基准

- 所有相对路径以**项目根**（`project.json` 所在目录）为基准，不是进程当前目录，也不是仓库根。
- 规范化：内部统一为正斜杠 `/`；写回时按规范化形式写（A-04）。Windows 的反斜杠输入在读取时接受并归一。
- 大小写：路径比较遵守宿主文件系统语义（NTFS 默认不区分大小写）；项目文件中的写法保留用户输入大小写。

### 6.2 禁止形态（结构性硬约束）

| 形态 | 处理 | 诊断 |
|---|---|---|
| `..` 段（任何位置） | 拒绝（结构性），即使解析后仍在项目根内 | `nls-proj-path-escape` |
| 以两个分隔符开头（UNC 前缀 `\\server\share`、设备前缀 `\\?\`） | 拒绝 | `nls-proj-path-invalid` |
| 盘符相对（`C:foo`，无分隔符） | 拒绝 | `nls-proj-path-invalid` |
| 空串 / 纯空白 / NUL 字节 | 拒绝 | `nls-proj-path-invalid` |
| 绝对路径（`C:/...`，`dataSource` 用） | 允许，但标记 `portabilityRisk` | `nls-proj-path-absolute`（info） |
| `mods[].path` 的绝对路径 | 拒绝（mods 必须项目内） | `nls-proj-mod-path-absolute` |

### 6.3 解析后的验证（装载器，非 Schema）

1. 拼接项目根、`Path.GetFullPath` 解析，再确认结果仍在允许根内（字符串前缀比较必须带分隔符，不能只用 `StartsWith`）。
2. 目标存在性（`Directory.Exists`/`File.Exists`）；不存在 = `nls-proj-path-missing`（error）。
3. 可读性（打开一次只读句柄或访问检查）；不可读 = `nls-proj-path-unreadable`（error）。
4. 类型（`gameRoot` 必须是目录；`dataWin` 必须是文件）；类型不符 = `nls-proj-path-not-file`/`nls-proj-path-not-directory`。
5. 重解析点（junction/symlink）：装载器必须检测并拒绝「经重解析点跳出允许根」的组合；是否允许项目内部重解析点是实现策略（A 类），但**不得**因此暴露根外路径（安全硬约束）。
6. 路径长度：单段 ≤255，整条 ≤512（Schema 上限）；超限 = `nls-proj-path-invalid`。

### 6.4 数据源与 `data.win` 解析顺序

1. 显式 `dataSource.dataWin`（若给出）：直接使用；必须存在、可读、以 `.win` 结尾。
2. 否则 `<dataSource.gameRoot>/data.win`：存在则使用。
3. `kind = "steam"` 且 `gameRoot` 缺省：按标准 Steam 库布局探测（只读）；探测失败 = `nls-proj-datasource-unresolved`（error）。
4. `settings.autoDetectDataSource = true` 时允许在步骤 1/2 都失败后扩大探测范围；**默认关闭**，`--project-check` 不得写盘、不得修改项目文件、不得改注册表。
5. 找到的 `data.win` 是**只读输入**：本契约不授权任何写回、不复制进项目、不改名。

### 6.5 自动探测的产品 vs 安全边界

- 安全：探测只读；不得沿 `..`/UNC 进入系统目录；不得跟随重解析点出允许根。
- 产品：是否探测、探测哪些位置是 C-02（Owner 决策）；默认值是「关闭」，因为「打开项目」不应依赖机器状态。

## 7. 诊断契约（project.json 相关）

### 7.1 信封与 location

复用 `nls-diagnostic/1.0.0`（Task118 契约 §6）：

- `category` = `project`（枚举已有值）。
- `location` 使用 `file + pointer`（JSON Pointer，如 `/dataSource/gameRoot`）；缺失字段用父对象 pointer 或 `""`（根）。
- `message` 为模型层英文，不含时间戳、绝对路径、GUID、pid、行号。
- `code` 使用 kebab-case `nls-proj-*`，与既有 `nls-lu-*`、`nls-io-*` 前缀体系一致。
- 排序：`(file, pointer, code, message)`，与信封 §6.2 的全序兼容（project.json 的 `span.start` 用 0，pointer 作为次键）。

### 7.2 诊断码表（草案）

| 码 | severity | 触发 | location 示例 |
|---|---|---|---|
| `nls-proj-version-missing` | warning | 文件无 `schemaVersion` | `""` |
| `nls-proj-version-legacy` | info | 读到旧的整数 `1` | `/schemaVersion` |
| `nls-proj-version-minor-unknown` | warning | `1.x` 且 x > 当前 minor | `/schemaVersion` |
| `nls-proj-version-unsupported` | error | 主版本 > 1 | `/schemaVersion` |
| `nls-proj-version-malformed` | error | 非 `major.minor` 字符串（整数 1 除外） | `/schemaVersion` |
| `nls-proj-required-field-missing` | error | `id`/`displayName`/`dataSource` 缺失 | `""` |
| `nls-proj-field-type` | error | 已知字段类型不符 | 字段 pointer |
| `nls-proj-field-invalid` | error | 已知字段值非法（空 displayName、非法 id） | 字段 pointer |
| `nls-proj-id-duplicate` | error | 同进程内两个项目 `id` 相同 | `/id` |
| `nls-proj-path-invalid` | error | 结构性非法路径（UNC/设备/盘符相对/空串） | 字段 pointer |
| `nls-proj-path-escape` | error | 含 `..` 或解析后出根 | 字段 pointer |
| `nls-proj-path-missing` | error | 目标不存在 | 字段 pointer |
| `nls-proj-path-unreadable` | error | 目标不可读 | 字段 pointer |
| `nls-proj-path-not-file` | error | `dataWin` 指向目录 | 字段 pointer |
| `nls-proj-path-not-directory` | error | `gameRoot` 指向文件 | 字段 pointer |
| `nls-proj-path-absolute` | info | 使用了绝对路径（`portabilityRisk`） | 字段 pointer |
| `nls-proj-datasource-unresolved` | error | `kind`/`gameRoot` 组合无法解析出 `data.win` | `/dataSource` |
| `nls-proj-mod-path-absolute` | error | `mods[].path` 为绝对路径 | `/mods/<i>/path` |
| `nls-proj-unknown-field` | hint | 未知字段（保留，不失败） | 未知字段 pointer |
| `nls-proj-io-read` | error | 文件读取失败（IO） | `""` |
| `nls-proj-io-locked` | error | 写锁被占（writer 场景） | `""` |

严重度纪律（沿用既有 Proposed）：启发式判断一律 warning，未实现/契约缺失记 info；结构性失败可以是 error，但必须是确定性的，不得基于猜测。

### 7.3 退出码

| 结果 | 退出码 |
|---|---|
| 无 error 诊断（warning/info/hint 可存在） | 0 |
| 可加载，但存在 error 诊断 | 2 |
| 无法加载（版本拒绝、必需字段缺失、IO/锁失败） | 3 |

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
| `schemaVersion` 形态与读层判定 | ✅（草案） | | | 版本判定唯一实现归 121（B-02） |
| `id` / `displayName` | ✅ | | | 唯一性检查归 121 |
| `dataSource.kind/gameRoot/dataWin` | ✅（结构与解析顺序） | | | 解析实现/错误码归 121 |
| `mods[]` | ✅（结构） | | | mod 加载语义属 Task 83/Phase 3 |
| `settings` | ✅（默认值/保留） | | | 写回策略归 121 |
| `languageUnits` 元素 | 只做占位 | ✅ 元素语义、排序、指纹 | | |
| ProjectContext 视图 / Session 借用 | 只给概念边界 | | ✅ | |
| 校验入口与诊断排序 | 给码表草案 | | | ✅ 完整规则与排序实现 |

## 9. Project / EditorDocument / GameData 所有权与生命周期（Proposed）

### 9.1 所有权表

| 对象 | 创建者 | 所有者 | 生命周期 | 释放者 | 禁止 |
|---|---|---|---|---|---|
| `ProjectFile`（不可变快照） | 装载器 | 打开它的调用方 | Load → 丢弃/GC | GC（无资源） | 不缓存游戏数据；不被多线程修改 |
| `Project`（会话容器，持有写锁） | ProjectHost | ProjectHost | Open → Close | ProjectHost（释放锁） | EditorDocument 不得直接释放 |
| `EditorDocument` | Studio | Studio/Session | 打开 → 关闭 | 创建者 Dispose | **不** Dispose `GameData`/`ProjectFile` |
| `GameData`（只读视图） | GameDataLoader | 宿主（进程级缓存） | 首次加载 → 进程退出/显式驱逐 | 宿主 | Session/Document 不得释放；不得由项目关闭触发驱逐 |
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

| 文件 | 作用 |
|---|---|
| `docs/contracts/schemas/project.schema.json` | Draft 2020-12 结构 Schema（`urn:neutraled:project.schema:1.0-proposed`） |
| `docs/contracts/examples/project-minimal.json` | 最小有效示例（仅必填字段） |
| `docs/contracts/examples/project-complete.json` | 完整有效示例（含 `languageUnits` 占位、mods、settings、未知字段保留演示） |
| `docs/contracts/examples/project-invalid-version.json` | 版本无效示例（`"2.0"`，应在 `/schemaVersion` 的 `pattern` 失败） |
| `docs/contracts/examples/project-invalid-path.json` | 路径无效示例（`..` 穿越，应在 `/dataSource/gameRoot` 的 `pattern` 失败） |

### 10.2 字段追溯表

| 字段 | Schema 位置 | 示例 | 未来测试（T2-2/T2-3） |
|---|---|---|---|
| `schemaVersion` | `properties.schemaVersion.pattern` | minimal/complete/invalid-version | 版本矩阵：缺失/1.0/1.3/整数 1/2.0/非法形态 |
| `id` | `properties.id.pattern` | minimal/complete | 非法 id、重复 id |
| `displayName` | `properties.displayName` | minimal/complete | 空串、纯空白、超长 |
| `dataSource` | `properties.dataSource` | minimal/complete/invalid-path | 缺 `kind`、非法 `kind`、路径穿越 |
| `languageUnits` | `properties.languageUnits` | complete | 非数组、元素非对象、写回保留 |
| `mods` | `properties.mods` | complete | 绝对路径、缺 `path`、`enabled` 默认不回写 |
| `settings` | `properties.settings` | complete | 未知键保留、默认值不回写 |
| 未知字段 | `additionalProperties: true` | complete（`x-unknown-field`） | load→save→load 等值 |

### 10.3 JSON Schema 无法表达的语义（实现验证项）

1. 缺失 `schemaVersion` 的宽容读（Schema 只约束出现时的形态）。
2. 写时必填与「写回不降级」。
3. 未知字段的写回保留（Schema 只允许，不保证保留）。
4. 项目根解析、`.ntl/` 无关性、路径出根/重解析点检查。
5. `data.win` 的解析顺序与「只读输入」。
6. `id` 跨项目唯一性、`mods[].path` 的项目内包含性。
7. 诊断码选择、严重度与排序、退出码映射。
8. 原子保存与失败回滚。

### 10.4 实际校验记录

| 项 | 值 |
|---|---|
| 校验器 | `jsonschema 4.23.0`（`json-schema-validator` 实现，Draft 2020-12） |
| Python | 3.12.14 |
| 环境来源 | DSH bundled Python + `pip install --target` 临时目录（未修改系统环境、未写入仓库） |
| Schema 元校验 | `Draft202012Validator.check_schema` → OK |
| project-minimal.json | VALID（0 errors） |
| project-complete.json | VALID（0 errors） |
| project-invalid-version.json | INVALID，1 error：`keyword=pattern path=schemaVersion`（`'2.0' does not match '^1\\.[0-9]+$'`） |
| project-invalid-path.json | INVALID，1 error：`keyword=pattern path=dataSource/gameRoot`（`'..\\..\\Windows\\System32' does not match ...`） |
| 退出码 | 0（`RESULT: OK`） |

> 原始输出见本地报告 `reports/P2_R2_TASK117_PROJECT_MODEL_CONTRACT_REPORT.md`（不提交）。人工阅读不算机器校验通过——上表是实际运行结果。

## 11. 未决事项

见 `docs/contracts/PROJECT_MODEL_DECISIONS.md`：A 类 11 项（实施者可定）、B 类 9 项（与既有契约协调）、C 类 7 项（需 Owner 裁定）。本契约冻结前必须关闭或显式降级 C 类与 B 类阻塞项。

## 12. 参考

- `docs/contracts/NLS_LANGUAGE_UNIT.md` §6（诊断信封）、§7（版本政策，Proposed）、§8（Gate 三态）
- `docs/ROADMAP.md:209-210`（T2-2/T2-3）、`:242`、`:256`、`:270`
- `docs/PROJECT_DEFINITION.md` §6（契约目录规划）、§7（四个版本号）、§9（证据分级）
- `reports/P2_R_I1_GATE_BLOCKED_TASK117A.md`（本 Task 的 13 项门禁与字段缺口表）

## 13. 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-07 | 初稿（`0.1.0-proposed`）：字段语义、版本策略、路径规则、117-A/B/C 边界、所有权提案、诊断码草案、Schema + 4 示例及实际校验记录。状态 Proposed，未批准、未冻结。 |
