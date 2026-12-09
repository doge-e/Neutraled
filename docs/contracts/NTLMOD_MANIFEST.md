# NTLMOD Manifest v2 契约（草案）

> 状态：**Proposed — Not Approved — Not Frozen**
>
> 契约版本：`ntlmod-manifest/0.1.0-proposed`
> Schema：`docs/contracts/schemas/ntlmod-manifest.schema.json`（`urn:neutraled:ntlmod-manifest.schema:2.0-proposed`）
> 实现基线：`f211f4e43bf001424ef52f4d1f15d25d99ffa683`（P3-R1 worktree 起点）
> 关联契约：`docs/contracts/NTLMOD_CONTAINER.md`（容器物理格式，同为 Proposed）

本文件定义 NTLMOD 清单（manifest）v2 的字段、验证流水线、未知字段策略、确定性序列化与诊断契约。**它不是已批准的规范**：所有字段、规则和推荐值都是 P3-R1 的原型结论，供审查后由 Owner 批准或驳回。任何实现不得把本文件当作冻结契约或对外兼容承诺。

## 1. 范围与非目标

### 1.1 本契约定义什么

1. 清单的**版本轴**：`manifestVersion` 为整数 `2`，与容器布局版本正交（§3）。
2. 清单的**字段集合**、必填/可选、类型、长度与语法约束（§6）。
3. **五层验证流水线**：字节 → 文本 → 版本 → Schema → 语义，以及每层的失败语义（§4）。
4. **未知字段策略**：读取时保留、告警、不拒绝（§7）。
5. **确定性序列化**：键序、缩进、编码、BOM 与跨平台字节边界（§8）。
6. **Schema 的嵌入与本地可用性**、元校验要求（§5）。
7. **诊断码与退出码**（§9）。
8. 与容器契约（Task136）、Project Model 契约（Task117-A）的边界（§10）。

### 1.2 非目标

- 不定义容器 entry 路径规则、解包事务、压缩限额（属 `NTLMOD_CONTAINER.md`）。
- 不定义依赖解析算法（安装顺序、循环检测、可选依赖缺失的最终策略）；本契约只校验声明层的语法与自洽。
- 不定义签名/完整性的格式与放置（Task140）。
- 不定义 GUI/Studio 的表单模型。
- 不修改、不替代 `docs/contracts/PROJECT_MODEL.md`（Task117-A）或 `NLS_LANGUAGE_UNIT.md`。
- 不批准任何 P2/Phase 2 的 Owner 决策；B-03（项目锁）、B-10（所有权/命名）、B-11（排序键）仍然阻塞（§11）。

## 2. 术语

| 术语 | 定义 |
|---|---|
| manifest | 描述一个 Mod 的身份、版本、兼容性、资源与依赖的 JSON 文档；v2 固定为容器根 `ntlmod.json`。 |
| 清单版本 | `manifestVersion`，整数；当前唯一支持值 `2`。 |
| 字节层 | 从文件或字节数组得到“文本”的步骤；处理 BOM 与编码错误。 |
| 文本层 | JSON 语法解析与重复键检测；不做字段语义。 |
| 版本层 | 校验 `manifestVersion` 是否为支持的整数。 |
| Schema 层 | 用 Draft 2020-12 元 Schema 校验文档结构。 |
| 语义层 | Schema 通过后的跨字段规则（自依赖、重复、范围、保留名等）。 |
| 投影 | 把已通过 Schema 的 `JsonObject` 映射为 `NtlmodManifest` 类型。 |
| 未知字段 | 不在已知字段集合中的属性：顶层未知字段，或已知嵌套对象（§6.8.3）内部的未知属性；读取时保留并告警（P3-R2 起嵌套同样保留，M-01 仍未批准）。 |
| extra | 契约预留的顶层对象，用于第三方扩展；原样保留，不参与决策。 |

## 3. 版本模型

### 3.1 manifestVersion

| 输入 | 结果 | 诊断 | 退出码 |
|---|---|---|---|
| 整数 `2` | 接受 | 无 | 0（若其余层通过） |
| 整数 `3` 或更大 | 拒绝 | `ntlmod-manifest-version-unsupported` | 3 |
| 其他整数（`0`、`1`、负数） | 拒绝 | `ntlmod-manifest-version-unsupported` | 3 |
| 字符串、浮点、布尔、null、对象、数组 | 拒绝 | `ntlmod-manifest-version-unsupported` | 3 |
| 缺失 | 拒绝 | `ntlmod-manifest-version-missing` | 3 |

规则：

1. `manifestVersion` 必须是 JSON 整数字面量，不得是字符串 `"2"`、`2.0` 或 `2e0`。
2. 版本层在文本层之后、Schema 层之前执行：未知版本无需先把整个文档交给 Schema。
3. 本轮**没有**次版本/补丁协商：不存在 `2.1` 这类合法值。若未来需要，必须在 `manifestVersion` 之外新增独立整数版本轴，而不是放宽本字段。
4. 容器不得用一个字段同时表达“物理布局版本”和“清单版本”。独立的 `containerVersion` 字段在 `NTLMOD_CONTAINER.md` 中列为 D-11 未决，本轮机读契约不定义、不写入、不读取。

### 3.2 与 v1（`mod.json`）的关系

现有 `mod.json`（Kristal 风格）不迁移、不就地改写。v1 → v2 的迁移由 Task142 设计；本契约只规定迁移产物必须通过本文件全部五层。

## 4. 验证流水线（强制顺序）

```
bytes / text
  1 byte   : encoding, BOM, empty file
  2 text   : JSON syntax, duplicate keys, root object
  3 version: manifestVersion integer 2
  4 schema : Draft 2020-12 evaluation (embedded schema)
  5 semantics: cross-field rules, typed projection
```

| 层 | 输入 | 失败即停 | 典型诊断 |
|---|---|---|---|
| byte | 文件路径或字节数组 | 是 | `ntlmod-manifest-empty-file`、`ntlmod-manifest-encoding-invalid`、`ntlmod-manifest-io-read`、`ntlmod-manifest-io-locked` |
| text | 已解码字符串 | 是 | `ntlmod-manifest-null-text`、`ntlmod-manifest-empty-text`、`ntlmod-manifest-json-malformed`、`ntlmod-manifest-root-not-object`、`ntlmod-manifest-duplicate-key` |
| version | `JsonObject` | 是 | `ntlmod-manifest-version-missing`、`ntlmod-manifest-version-unsupported` |
| schema | `JsonObject` | 是 | `ntlmod-manifest-schema-unavailable`、`ntlmod-manifest-schema-violation` |
| semantics | `NtlmodManifest` | 汇总全部错误后返回 | `ntlmod-manifest-*-invalid`、`ntlmod-manifest-resource-duplicate`、`ntlmod-manifest-unknown-field` / `ntlmod-manifest-unknown-nested-field`（warning） |

硬性规则：

1. **不修复、不写回**：Reader 只读；Writer 只生成新文本。Validator 在任何情况下不得自动修复输入文件、不得“顺手”重排或补字段、不得把告警升级为静默接受。
2. **fail-closed**：任何层无法完成（Schema 不可用、求值异常、正则无法编译、编码不可判定）都返回错误码，不返回“尽力而为”的模型。
3. **Schema 不可用是 fatal**：嵌入资源缺失、$schema 不是 Draft 2020-12、元 Schema 校验失败、Schema 自身无法编译，均使装载失败（exit 3），不允许跳过 Schema 层继续。
4. **语义层错误不阻断 Schema 层结果**：Schema 通过但语义失败的文档仍产出类型化模型（供诊断/迁移参考），但 `ExitCode = 2`，调用方不得把它当作可安装清单。
5. 层标签（`text|version|schema|semantics`）写入每条诊断，供报告与测试使用；**层标签不是稳定机器 API**。

## 5. Schema：嵌入、本地性与元校验

1. Schema 以 `EmbeddedResource` 嵌入 `Neutraled.Builder` 程序集，逻辑名为 `Neutraled.Builder.Schemas.ntlmod-manifest.schema.json`；运行时从程序集读取，**不依赖网络、不依赖工作目录**。
2. 仓库路径为 `docs/contracts/schemas/ntlmod-manifest.schema.json`，与嵌入资源必须字节一致；修改一处必须同步另一处（由 `tools/ntlmod-manifest-test.ps1` 的 embedded/repo 双重断言覆盖）。
3. 计算前执行 Draft 2020-12 **元 Schema 校验**：`$schema` 必须是 `"https://json-schema.org/draft/2020-12/schema"`（允许尾部 `#`）；拒绝 Draft-07 等其他方言；拒绝非对象根、缺 `$schema`、非法 `type` 等。
4. 未知关键字（非 Draft 2020-12 词汇）**容忍**：允许作为扩展出现，不影响求值；但保留字/关键字形状错误（如 `type` 为数字）必须拒绝。
5. 无法编译的 Schema（例如非法正则）必须 **fail-closed**：`Available=false` 或求值结果不可用，不得当成“全部通过”。
6. Schema 中的 `additionalProperties: true` 与 §7 的未知字段策略一致：Schema 不因未知字段拒绝；未知字段的告警由语义层产生。

## 6. 字段

### 6.1 顶层总表

| 字段 | 必填 | 类型 | 约束 | 语义 |
|---|---|---|---|---|
| `manifestVersion` | 是 | integer | const `2` | 清单契约版本（§3） |
| `id` | 是 | string | `^[a-z0-9][a-z0-9._-]*$`，1–64 | 全局唯一 Mod 标识；小写 |
| `name` | 是 | string | 1–128，无控制字符 | 展示名 |
| `description` | 否 | string | ≤4096，允许 tab/CR/LF | 人类可读描述 |
| `author` | 否 | object | `name` 必填 1–128；`url` `^https?://` ≤2048；`contact` ≤256 | 作者信息 |
| `version` | 是 | string | SemVer 2.0.0；数值标识符无位数上限（§6.3） | Mod 版本 |
| `compatibility` | 否 | object | 见 §6.3 | 兼容范围 |
| `resources` | 否 | array | ≤5000；项见 §6.4 | 声明资源 |
| `dependencies` | 否 | array | ≤256；项见 §6.5 | 依赖声明 |
| `conflicts` | 否 | array | ≤256；项见 §6.6 | 冲突声明 |
| `environment` | 否 | object | 见 §6.7 | 运行环境要求 |
| `extra` | 否 | object | 任意 JSON 对象 | 第三方扩展；原样保留 |
| 其他顶层字段 | 否 | 任意 JSON | — | 未知字段：保留 + warning（§7） |

### 6.2 id

1. 只允许 ASCII 小写字母、数字、`.`、`_`、`-`；首字符必须是字母或数字。
2. 长度 1–64；不得为空；不得含空白、控制字符、路径分隔符或 Unicode。
3. 第一段（到第一个 `.` 之前）不得是 Windows 保留设备名（`con`、`prn`、`aux`、`nul`、`com1`–`com9`、`lpt1`–`lpt9`）。
4. 大小写变体在 Schema 层即被拒绝（pattern 只接受小写）；语义层的大小写不敏感去重只作为纵深防御存在，正常输入不会触发。

### 6.3 version 与 compatibility

1. `version` 必须能被严格 SemVer 2.0.0 解析（三段数字、可选 `-prerelease`、可选 `+build`；拒绝 `01` 前导零、两段 `1.2`、`v1.2.3`）。
2. 数值标识符**没有位数上限**：SemVer 2.0.0 本身不规定上界，实现使用任意精度整数（`System.Numerics.BigInteger`）存储与比较，`10` 位、`50` 位乃至更长都合法；唯一上界是 128 字符的版本字符串总长度。范围 `^` 与 `~` 的上界运算（`Major+1`、`Minor+1`、`Patch+1`）同样按任意精度计算，不得溢出回绕（P3-R2 B2）。
3. `parsedVersion` 由语义层填充；同一字符串必须稳定往返（写入端优先写原始 `version` 文本）。
4. `compatibility.neutraled` 与 `compatibility.game.versions` 都是 `{ "min": semver, "max": semver }` 的闭区间约束；`min > max` 为错误；只有 `max` 为告警（Proposed）。
5. `compatibility.game.appId` 为整数（Steam App ID，1–2147483647）；`chapters` 为 1–64 个非空字符串且不重复。
6. 约束里出现的版本字符串必须符合 §6.3 第 1 条；无法解析即语义错误。

### 6.4 resources

| 字段 | 必填 | 类型 | 约束 |
|---|---|---|---|
| `path` | 是 | string | 相对路径；§6.4.1 词法规则；≤512 |
| `kind` | 否 | string | `^[a-z][a-z0-9._-]{0,31}$` |
| `optional` | 否 | boolean | 默认 false |

#### 6.4.1 资源路径（词法，不做文件系统解析）

1. 分隔符统一为 `/`；反斜杠在读取时统一替换为 `/` 用于比较。
2. 必须相对：拒绝绝对路径、盘符（`C:`）、UNC/设备前缀、前导分隔符。
3. 拒绝空段、`.` 段、`..` 段；拒绝段尾空格或点；拒绝 `<>:"|?*` 与控制字符。
4. 拒绝 Windows 保留设备名作为任一段（`CON`、`NUL`、`COM1` 等）。
5. 去重比较：`/` 归一 + 大小写不敏感；重复资源路径为语义错误。
6. **本规则纯词法**：不解析 junction/symlink/reparse point，不访问磁盘，不代替容器层的真实路径安全检查。

### 6.5 dependencies

| 字段 | 必填 | 类型 | 约束 |
|---|---|---|---|
| `id` | 是 | string | §6.2 规则 |
| `version` | 否 | string | §6.5.1 范围文法 |
| `optional` | 否 | boolean | 默认 false |

#### 6.5.1 依赖范围文法（有界的子集）

1. `*` 表示任意版本。
2. 否则为 1–8 个空格分隔的 comparator，每个形如 `[<>=^~]{0,2}<major>[.<minor>[.<patch>]]`；comparator 中的数值部分与 §6.3 第 2 条一样没有位数上限（任意精度）。
3. 支持 `=<`、`>`、`>=`、`<`、`<=`、`^`、`~`；无前缀视为精确匹配。
4. `^` 遵循 SemVer 的上界规则（`^0.x` 上界为 `0.(x+1).0`，`^0.0.x` 上界为 `0.0.(x+1)`）；`~` 锁定行为。
5. **不支持** `||`、逗号列表、连字符区间、通配符 `1.x`、预发布标签匹配。遇到即 Schema 校验失败（而非静默忽略）。
6. 自依赖（依赖自己的 `id`）为语义错误；同一 `id` 重复声明为语义错误。

### 6.6 conflicts

字段与 dependencies 相同，另加 `reason`（≤512）。冲突项 `id` 可与自身相同（声明“与某版本不兼容”），但不得重复同一 `id` + 范围组合。

### 6.7 environment

| 字段 | 必填 | 类型 | 约束 |
|---|---|---|---|
| `os` | 否 | array | ≤8；每项 `windows|linux|macos`；不重复 |
| `requiresExternalExecutables` | 否 | boolean | 默认 false |
| `notes` | 否 | string | ≤512 |

### 6.8 author 与 extra

1. `author.name` 必填；`url` 只接受 `http`/`https`（拒绝 `file:`、`javascript:`）。
2. `extra` 只做类型约束（object）；内部结构不校验、不参与决策、写入时原样保留。
3. **嵌套未知字段保留（P3-R2 Proposed 实现方向，M-01 仍未批准）**：已知对象（`author`、`compatibility`、`compatibility.neutraled`、`compatibility.game`、`compatibility.game.versions`、`resources[]`、`dependencies[]`、`conflicts[]`、`environment`）内部的额外属性在 Schema 层允许（`additionalProperties: true`）；Reader 把它们逐层保留到对应模型的 `UnknownFields`（Ordinal），Writer 在每个对象内已知字段之后按 Ordinal 重写，语义层产生 `ntlmod-manifest-unknown-nested-field`（warning，见 §7 与 §9.2）。嵌套未知字段**不参与任何业务决策**。M-01 的“是否保留”仍是未决项：本轮实现不代表 Owner 已批准，也不排斥 `extra` 继续作为推荐的扩展位置；Schema 的 `additionalProperties` 策略未因此改变。

## 7. 未知字段策略

1. 已知顶层字段集合 = §6.1 表 + `manifestVersion/id/name/description/author/version/compatibility/resources/dependencies/conflicts/environment/extra`。
2. 任何其他顶层属性：读取时保留原始 `JsonNode`（深拷贝），产生 `ntlmod-manifest-unknown-field`（warning），**不拒绝**。
3. 写入时按 Ordinal 序把未知字段追加在已知字段之后；值逐字节语义保留（JSON 重新格式化除外）。
4. 未知字段**不参与任何决策**：不改变版本、Schema、语义结果，也不改变依赖解析输入。
5. **嵌套未知字段（P3-R2 Proposed 方向，M-01 未批准）**：§6.8.3 列出的每个已知嵌套对象各自维护 Ordinal 的 `UnknownFields`；Reader 保留，Writer 在对象内已知字段之后按 Ordinal 追加。语义层为每个未知属性产生 `ntlmod-manifest-unknown-nested-field`（warning），Pointer 指向具体属性（如 `/author/x-author`、`/resources/0/x-res`）。嵌套未知字段同样不参与任何决策；Writer 不允许未知字段覆盖或重复同名已知字段（已知字段优先）。
6. 本策略与 P2 A-03、`PROJECT_MODEL.md` 的未知字段策略同向；两者是独立契约，不得互相引用为“已批准依据”。
7. 未来若引入 `additionalProperties: false`，必须提升 `manifestVersion`，并给出迁移路径；本轮明确为 true，且 P3-R2 未改变 Schema 的 `additionalProperties` 策略（顶层与嵌套对象均保持 true）。

## 8. 确定性序列化

### 8.1 规则

1. 键序固定：`manifestVersion`、`id`、`name`、`description`、`author`、`version`、`compatibility`、`resources`、`dependencies`、`conflicts`、`environment`、`extra`，随后未知字段按 Ordinal 升序。
2. 子对象键序同样固定：author（name/url/contact）、compatibility（neutraled/game；game 内 appId/chapters/versions）、资源（path/kind/optional）、依赖（id/version/optional）、冲突（id/version/reason）、environment（os/requiresExternalExecutables/notes）。每个子对象在已知键之后追加该对象保留的未知字段（Ordinal 升序）；同名已知键优先，未知字段不得覆盖或重复已知键（P3-R2）。
3. 缩进两空格；对象/数组按 §8.1.1 的换行规则；不写尾随空格；不写尾随换行由调用方决定（当前 Writer 不追加）。
4. 编码：UTF-8，**无 BOM**；`SerializeToUtf8Bytes` 使用 `UTF8Encoding(false)`。
5. 数字：`appId` 以 JSON 整数写出；布尔值不写成字符串。
6. 不变式：同一运行时、同一输入、同一 `NtlmodManifest` → 字节完全一致（测试覆盖两次序列化 bytes 相等 + 往返再序列化文本相等）。

### 8.1.1 换行的真实边界（实测）

当前 Writer 通过 `JsonSerializerOptions { WriteIndented = true }` 输出，换行取 **`Environment.NewLine`**。在 Windows 上实测为 CRLF（`OBSERVE writer-newline-crlf=True crlf-count=65`）。因此：

- **同一平台内确定性成立**（同输入同字节）。
- **跨平台字节级稳定不成立**：Windows 产出 CRLF、Linux/macOS 产出 LF。
- 读取端对 LF/CRLF 均接受；比较“内容相等”时必须先归一化换行，或使用 JSON 语义比较。
- 若未来要求跨平台字节稳定，必须显式把换行固定为 `\n` 并提升契约版本；本轮不改，因为那会改变已交付 Writer 的字节输出且尚无消费者。

这是任务书 Task137 允许的“明确规定不保证字节级稳定的边界”。

### 8.2 写入端不校验

Writer 不做 Schema/语义校验；调用方必须先把文本交给 `NtlmodManifestReader` 并确认 `Ok`。Writer 对空 `id`、非法版本等不阻塞，属于“宁可写出、由 Reader 拒绝”的分工。

### 8.3 空对象与空数组的规范化（P3-R3 实测）

模型无法区分“显式空”与“缺席”：空版本约束投影为 `MinText`/`MaxText` 均为 `null` 的约束模型，空数组投影为空集合。Writer 因此把下列输入规范化为固定输出；规范化**不改变语义**，只消除表示差异：

| 输入 | 规范化输出 | 语义 |
|---|---|---|
| `compatibility: {}` | `"compatibility": {}` | 外层对象存在即保留 |
| `compatibility: {"neutraled": {}}` | `"compatibility": {}`（省略 `neutraled`） | 空约束 = 无约束 |
| `compatibility: {"game": {"versions": {}}}` | `"compatibility": {"game": {}}`（省略 `versions`） | 空约束 = 无约束 |
| `compatibility: {"game": {"chapters": []}}` | `"compatibility": {"game": {}}` | 空数组 = 无条目；`game` 存在即保留 |
| `resources: []` / `dependencies: []` / `conflicts: []` | 省略该键 | 空数组 = 无条目 |
| `environment: {}` / `environment: {"os": []}` | `"environment": {}` | 对象存在即保留；空数组省略 |
| `extra: {}` | `"extra": {}` | 扩展对象存在即保留 |
| `author: {}` | **Schema 拒绝**：exit 3，`ntlmod-manifest-schema-violation`，Pointer `/author` | `author.name` 必填且 1–128；不属于可规范化的空对象 |

规则：

1. 空数组（`resources`、`dependencies`、`conflicts`、`game.chapters`、`environment.os`）一律省略对应键；不得写成 `[]` 之外的填充值。
2. 空版本约束（`neutraled`、`game.versions`）省略；`compatibility` 与 `game` 只要在输入中出现就保留为对象（空则 `{}`）。
3. `environment`、`extra` 出现即保留，空则 `{}`。
4. 规范化幂等：Reader→Writer→Reader 后模型字段保持；再序列化字节不变（测试 `empty-nested-roundtrip-deterministic`）。
5. 语义等价：空约束表示无约束，空数组表示无条目；规范化不得引入默认值（不写 `os: ["windows"]`、不写 `appId`）。
6. 本节的“显式空被丢弃”是**有意设计**，不是隐式丢失：Reader 不暴露 presence 标志，Writer 无法区分。若未来要求字节层保留显式空，需提升 `manifestVersion` 或增加 presence 语义（见 M-10）。

实测样例（`OBSERVE empty-nested-serialized`）：

`{ "manifestVersion": 2, "id": "empty.nested", "name": "Empty nested", "version": "1.0.0", "compatibility": { "game": {} }, "environment": {}, "extra": {} }`

## 9. 诊断码与退出码

### 9.1 退出码

| 退出码 | 含义 |
|---|---|
| 0 | 全部层通过；模型可用 |
| 2 | Schema 通过，语义错误（模型存在但不可安装） |
| 3 | 字节/文本/版本/Schema 失败，或 Schema 不可用；无可用模型 |

### 9.2 诊断码表

| 码 | 层 | 严重度 | 触发 |
|---|---|---|---|
| `ntlmod-manifest-null-text` | text | error/fatal | 传入 null |
| `ntlmod-manifest-empty-text` | text | error/fatal | 空文本或仅 BOM |
| `ntlmod-manifest-json-malformed` | text | error/fatal | JSON 语法错误 |
| `ntlmod-manifest-root-not-object` | text | error/fatal | 根不是对象 |
| `ntlmod-manifest-duplicate-key` | text | error/fatal | 同一对象内重复键 |
| `ntlmod-manifest-encoding-invalid` | text | error/fatal | 非法 UTF-8/UTF-16 等非 UTF-8 编码 |
| `ntlmod-manifest-empty-file` | text | error/fatal | 0 字节文件 |
| `ntlmod-manifest-io-read` | text | error/fatal | 读取失败（不存在/权限） |
| `ntlmod-manifest-io-locked` | text | error/fatal | 文件被占用 |
| `ntlmod-manifest-version-missing` | version | error/fatal | 缺 `manifestVersion` |
| `ntlmod-manifest-version-unsupported` | version | error/fatal | 版本不是整数 2 |
| `ntlmod-manifest-schema-unavailable` | schema | error/fatal | Schema 缺失/损坏/编译失败 |
| `ntlmod-manifest-schema-violation` | schema | error/fatal | Schema 校验失败（每条违规一条诊断） |
| `ntlmod-manifest-required-field-missing` | schema | error | 必填字段缺失（预留：当前由 schema-violation 承载） |
| `ntlmod-manifest-field-type` | schema | error | 字段类型错误（预留） |
| `ntlmod-manifest-id-invalid` | semantics | error | id 规则/保留设备名 |
| `ntlmod-manifest-name-invalid` | semantics | error | name 长度/控制字符 |
| `ntlmod-manifest-description-invalid` | semantics | error | description 超长/控制字符 |
| `ntlmod-manifest-author-invalid` | semantics | error | author 子字段非法 |
| `ntlmod-manifest-version-invalid` | semantics | error | version 非合法 SemVer |
| `ntlmod-manifest-compatibility-invalid` | semantics | error | 兼容约束非法/min>max |
| `ntlmod-manifest-dependency-invalid` | semantics | error | 依赖 id/范围非法 |
| `ntlmod-manifest-dependency-duplicate` | semantics | error | 同一依赖 id 重复 |
| `ntlmod-manifest-dependency-self` | semantics | error | 依赖自身 |
| `ntlmod-manifest-conflict-invalid` | semantics | error | 冲突声明非法 |
| `ntlmod-manifest-conflict-duplicate` | semantics | error | 同一冲突 id 重复 |
| `ntlmod-manifest-resource-path-invalid` | semantics | error | 资源路径违反 §6.4.1 |
| `ntlmod-manifest-resource-duplicate` | semantics | error | 规范化后重复 |
| `ntlmod-manifest-resource-kind-invalid` | semantics | error | kind 不匹配 |
| `ntlmod-manifest-environment-invalid` | semantics | error | os 重复/未知值/notes 超长 |
| `ntlmod-manifest-unknown-field` | semantics | warning | 顶层未知字段 |
| `ntlmod-manifest-unknown-nested-field` | semantics | warning | 已知嵌套对象内部的未知属性；P3-R2 起保留，M-01 未批准 |

### 9.3 诊断对象

| 字段 | 说明 |
|---|---|
| Code | 上表字符串；稳定 |
| Severity | Info / Warning / Error |
| Layer | text / version / schema / semantics；工程提示，非稳定 API |
| Message | 人类可读英文；**不构成契约** |
| Pointer | RFC 6901 指针（如 `/resources/0/path`）；无对应节点时为 null |
| Fatal | true 仅当模型不可建立（exit 3） |

## 10. 与相邻契约的边界

| 事项 | 归属 | 说明 |
|---|---|---|
| 容器物理格式、entry 路径、解包事务、压缩限额 | Task136 `NTLMOD_CONTAINER.md` | 清单只在容器根被读取；清单层不再重复 entry 规则 |
| 清单字段、版本、Schema、未知字段、确定性序列化 | 本契约（Task137/138） | 不定义 entry |
| 项目文件 `project.json`、项目锁、项目路径安全 | Task117-A `PROJECT_MODEL.md` | 两个契约独立；不共享字段集合，不互相引用为批准依据 |
| NLS 语言单元/IR/转换/写回 | `NLS_*.md` | 本契约不涉及语言内容 |
| 签名/完整性 | Task140（未开始） | 本契约不定义 `ntlmod.sig` 或摘要清单 |
| 依赖解析算法/安装顺序 | Task139（候选） | 本契约只校验声明层 |

容器契约 §2 的版本轴已与本契约对齐：`manifestVersion` 为整数 2；独立 `containerVersion` 字段列为 D-11 未决，本轮不写入、不读取。

## 11. 未决事项

| ID | 事项 | 当前状态 | 影响 |
|---|---|---|---|
| M-01 | 嵌套未知字段是否保留 | P3-R2 已按 Proposed 方向实现“保留 + warning”（§6.8.3/§7），但**仍未获 Owner 批准**；若驳回需退回“仅 `extra`”并移除该诊断/模型字段 | 保留的数据在模型 `UnknownFields` 中，撤回成本低；`extra` 仍是推荐扩展位置 |
| M-02 | 依赖范围是否支持 `||` 与连字符区间 | 本轮不支持（Schema 拒绝） | 复杂依赖需要拆成多条或扩展文法 |
| M-03 | `compatibility.game.appId` 是否允许字符串（避免 JS 精度问题） | 本轮整数 | 与 Steam Web API 字符串形态的适配 |
| M-04 | 是否允许 `resources[].kind` 为空（当前可选） | 可选 | 资源分类与部署策略 |
| M-05 | 未知字段告警是否升级为错误（严格模式） | warning | 安全敏感分发场景 |
| M-06 | 跨平台字节稳定是否要求固定 LF | 当前不保证 | 签名/缓存键 |
| M-07 | v1 `mod.json` 的兼容期限 | 未定 | Task142 迁移 |
| M-08 | 容器 `containerVersion` 字段是否引入 | D-11 未决 | 两级版本正交 |
| M-09 | SemVer 数值标识符的表示与公开 API | P3-R2 采用任意精度 `BigInteger` 并移除 9 位上限；`NtlmodSemVer.Major/Minor/Patch` 由 `int` 改为 `BigInteger` 属公开 API 变更 | 仓库外消费者需重新编译；若必须保持 `int`，需退回位数上限或另提供字符串 API |
| M-10 | 显式空对象/空数组是否需在字节层保留 | 当前规范化为省略（§8.3）；Reader 不暴露 presence 标志 | 若未来要求“显式空”与“缺席”可区分，需提升 `manifestVersion` 或增加 presence 语义；当前无消费者依赖该区别 |

**阻塞项（不因本契约而关闭）**：B-03 项目锁、B-10 所有权/命名、B-11 排序键仍阻塞；本契约未批准任何 Owner 决策，也未冻结任何 P2 决策。

## 12. 测试证据（P3-R1 / P3-R2 / P3-R3 实测）

| 项 | 命令 | 结果 |
|---|---|---|
| 契约测试（P3-R1） | `powershell -ExecutionPolicy Bypass -File tools\ntlmod-manifest-test.ps1` | `RESULT: OK checks=194 failures=0`，exit 0 |
| 契约测试（P3-R2） | `powershell -ExecutionPolicy Bypass -File tools\ntlmod-manifest-test.ps1` | `RESULT: OK checks=254 failures=0`，exit 0 |
| 契约测试（P3-R3 当前） | `powershell -ExecutionPolicy Bypass -File tools\ntlmod-manifest-test.ps1` | `RESULT: OK checks=270 failures=0`，exit 0 |
| builder 构建（P3-R2） | `dotnet build builder\Neutraled.Builder.csproj -c Release`（`NTL_UTMT_DIR` 指向游戏 UTMT） | 39 个警告 / 0 个错误，exit 0；警告均在既有文件（Program.cs、Installer.cs 等），`Ntlmod*` 0 条 |
| 容器原型 | `powershell -ExecutionPolicy Bypass -File tools\ntlmod-container-test.ps1` | `RESULT: OK checks=22 failures=0`，exit 0 |

测试环境：Windows、PowerShell 5.1、.NET SDK 9.0.320（用户级）、JsonSchema.Net 9.7.1。测试项目只链接 `JsonText.cs`、`ProjectFileReader.cs`、`NtlmodVersion.cs`、`NtlmodManifest.cs`、`NtlmodManifestValidation.cs`，不接触游戏目录、真实项目树或用户文件。

覆盖清单：Schema available/dialect/元校验；11 个 Schema 有效示例；6 类拒绝；21 个 fixture 的 exit/code/layer；内联文本与字节边界；Writer 确定性与键序；嵌套未知字段逐层保留（模型/Writer/往返/重复往返稳定/已知字段优先）；SemVer 任意精度（10/50 位、int.MaxValue 边界、前导零、预发布/build、比较顺序、极值 `^` 与 `~` 不溢出、清单往返）；范围文法；18 项路径规则；不修改输入；字节长度；无静态污染；显式空嵌套对象与空数组的规范化（§8.3：空 compatibility/空版本约束/空 environment/空 extra/空数组省略/空 author 由 Schema 拒绝/往返幂等）。

## 13. 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| ntlmod-manifest/0.1.0-proposed | 2026-12-09 | P3-R1 初稿：五层流水线、Schema 嵌入、字段表、未知字段、确定性序列化、诊断码、测试证据。 |
| ntlmod-manifest/0.1.0-proposed (r2) | 2026-12-09 | P3-R2（仍为 **Proposed — Not Approved — Not Frozen**）：B1 嵌套未知字段按 Proposed 方向保留并新增 `ntlmod-manifest-unknown-nested-field`（§6.8.3/§7/§9.2，M-01 仍未批准）；B2 SemVer 数值标识符移除 9 位上限、改用任意精度且 `^` 与 `~` 上界不回绕（§6.3 第 2 条，M-09）；§11/§12 同步。Schema `additionalProperties` 策略未改变。 |
| ntlmod-manifest/0.1.0-proposed (r3) | 2026-12-10 | P3-R3（仍为 **Proposed — Not Approved — Not Frozen**）：新增 §8.3 空对象与空数组规范化（空版本约束/空数组省略；`compatibility`/`game`/`environment`/`extra` 存在即保留；空 `author` 由 Schema 拒绝）与 M-10；测试 254→270。SemVer、未知字段与 Schema 策略未变。 |
