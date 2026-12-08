# Resource Identity / Reference Graph 契约（Task119 草案）

| 字段 | 值 |
|---|---|
| 文档 ID | Task119 契约候选：Resource Identity / Reference Graph |
| 状态 | **Proposed — Not Approved — Not Frozen** |
| 契约版本 | `nls-resource-identity/0.1.0-proposed` |
| 基线 commit | `b711b68`（`task/p2-r9-lu-res-work` 的 R8 基线，2026-12-09 核对） |
| 依赖 | Task117（Project Model）、Task118（LanguageUnit）、Task121（Validation） |
| 引用来源 | 仓库内既有扫描源码（§4 逐条标注 file:line）；`docs/contracts/PROJECT_MODEL.md`（同为未批准草案）；`NLS_LANGUAGE_UNIT.md` 不在本 worktree，未引用 |
| 效力 | 本文件是 Task119 的设计草案，**不构成批准、冻结或实现授权**；除 §9 明确标注为实现事实的条目外，所有语义在被 Owner 书面批准并去掉 `-proposed` 之前均无约束力。 |

> 写法约定：§2–§6 区分「观察（既有源码可复核）」与「提案（本分支实现，未批准）」。行号是写作时的定位提示，冲突时以源码实际内容为准。本文件不读取、不写入游戏目录、存档、`data.win`、`index/*.json`。

## 1. 范围与非目标

### 1.1 本文件定义什么

1. 资源身份三元组的形状、相等性与来源文法；
2. 现有代码已观察到的 10 类资源 kind 与证据边界；
3. 现有扫描器已抽取的 3 类关系，以及每条关系的**生产调用方**证据；
4. 来源标识规则（vanilla / mod:<id>）；
5. 适配器输入 DTO 形状与 ResourceGraphAdapter 的输入校验/去重/自动注册/失败语义；
6. mapedit 侧桥接的形状与限制；
7. 未决定语义清单（§7）与 Task121 / Task117 边界（§8）。

### 1.2 非目标

| 不做 | 归属 |
|---|---|
| 跨 Mod 覆盖、冲突优先级、合并规则 | Task121 / 产品决策（未裁定） |
| 缓存或持久化（图、索引、编译产物） | 未排期 |
| 跨 data.win 身份等价 | 未排期 |
| 环检测、路径查询、传递闭包 | Task121 |
| 项目文件路径 / Schema / 装载器 | Task117（PROJECT_MODEL.md） |
| 语言单元指纹与序列化 | Task118（LanguageUnit） |
| GUI 呈现、浏览器行排序、缩略图 | 未排期 |
| 任何游戏文件、存档、data.win 写入 | 永久非目标 |

## 2. 资源身份三元组（提案）

### 2.1 形状

`(source, kind, name)`，位于 `Neutraled.Builder.ResourceIdentity`（builder/ResourceIdentity.cs:77-117）。构造顺序为 `(kind, name, source)`，相等性比较 kind/name/source 全序（:104-105），哈希用 `StringComparer.Ordinal`（:109-112），ToString 为 `source + "/" + kind + "/" + name`（:102）。

- **kind**：必须是 ResourceKinds 常量之一，大小写敏感，未知值抛 ArgumentException（:81-82）。
- **name**：必须非空（null/"" 拒绝，:83-84）；当前实现**不 trim**，纯空白名会被接受（实现事实，是否允许见 §7-②）。
- **source**：必须能由 ResourceSources.TryParse 解析并归一（:85-86）。

### 2.2 来源文法

- vanilla：唯一字面量 `vanilla`（:42, :52-56）。
- mod：`mod:` + modId（:44-46）；modId 长度 1..128，只允许 `a-z 0-9 . _ -`，大写/空格/`mod:` 前缀均非法（:64-74）。`mod:mod:x` 因第二段不是合法 id 被拒绝。
- 归一即等值：唯一合法写法就是归一形式（无大小写折叠、无 trim）；非法来源直接拒绝（:48-62）。

### 2.3 相等性与边

- 三元组任一不同即不相等；同名不同来源是**两个身份**（适配器测试 `adapter-multi-source-not-merged` 覆盖）。来源不包含 data.win 路径、游戏版本或文件哈希（§7-⑤）。
- 边 `ResourceReferenceEdge(from,to,relation)`：未知 relation 抛 ArgumentException（:139-146），相等性按 (from,to,relation)（:154-155）；P2-R9 补了 null 安全的 ==/!=（:161-164）。
- 图 `ResourceReferenceGraph`：节点是调用方显式登记的身份；`AddEdge` 允许端点未登记，未登记的 To 由 DanglingTargets 报告（:170-172 注释、:197、:245）。Outgoing/Incoming 返回内部 List 的 IReadOnlyList 视图，Nodes/Edges 返回 ToList 快照（:230-252）。

## 3. 资源种类（10 类）及证据

「现有代码中出现的 10 个常量，不是封闭全集」（builder/ResourceIdentity.cs:17-18 注释）。

| kind | 常量 | 既有扫描/写入代码证据 | 边界 |
|---|---|---|---|
| object | :19 | ResourceUsage.cs:34-41；builder/Injector.cs:50-76 | 只抽取「对象→精灵」「实例→对象」两类关系 |
| sprite | :20 | ResourceUsage.cs:38-41；builder/Injector.cs:54-58 | 未见 sprite→对象 的反向扫描器 |
| room | :21 | ResourceUsage.cs:45-59；RoomEdit.cs:12-43 | 只把 layer 实例计为引用 |
| script | :22 | ResourceCatalog.cs:85-119（Script→Code 归属）；builder/Find.cs:8-17 | 未观察到关系抽取；与 code 的区别未裁定（§7-⑫） |
| code | :23 | VanillaCode.cs:338-374；ObjectEvents.cs:62-63；Injector.cs:492-514 | 只有「对象事件→代码」 |
| sound / font / background / shader / timeline | :24-28 | ResourceCatalog.cs:21-79 的浏览器目录用 backgrounds/fonts/sounds/shaders/timelines 命名 | **没有**扫描器抽取与它们相关的关系；kind 存在 ≠ 已扫描 |

补充：ResourceKinds.IsKnown / KnownKinds 只认这 10 个（:35-37）；ResourceCatalog 的 12 类目录（:21-79）与本集合不一一对应（多了 sequences/paths/textures，且 script/code 的浏览器命名不同）。谁是对外权威枚举未裁定（§7-①）。

## 4. 已观察到的 3 类关系

每条关系给「读侧（扫描）」「写侧（产生该引用的代码）」证据；这是**观察**，不代表关系语义已批准。

### 4.1 object-to-sprite

- 读侧：mapedit/src/ntl-mapedit/ResourceUsage.cs:34-41 —— 遍历 data.GameObjects，取 obj.Sprite（:38），用 data.Sprites.Contains(spr) 校验（:40），缺失记入 ObjectsWithMissingSprite（:40），命中则计数（:41）。
- 写侧：builder/Injector.cs:54 —— data.Sprites.ByName 把 mod 声明的 Sprite 名解析为真实 sprite；:58 赋给新对象的 o.Sprite。
- 诊断消费：ResourceUsage.DescribeObject（:79）区分「有 sprite」与「缺失 sprite 时游戏不绘制」。
- 边界：只覆盖对象默认 sprite，不覆盖逐帧/子图像引用。

### 4.2 room-instance-to-object

- 读侧 A（ResourceUsage）：ResourceUsage.cs:45-59 —— 只走 room.Layers → layer.InstancesData.Instances（:48-52），room.Layers == null 时整房跳过（:47）；instance.ObjectDefinition 非空后到 data.GameObjects 校验（:56-58）。
- 读侧 B（ObjectUsage）：mapedit/src/ntl-mapedit/ObjectUsage.cs:18-37 —— 调 RoomEdit.AllInstancesWithLegacy（:27）遍历 layer + 旧式 room.GameObjects；RoomEdit.cs:29-43 说明两层来源、按实例的对象引用去重、layer 可为 null。
- 已知分歧：ResourceUsage 不扫旧式 room.GameObjects（MER 会把 layer 实例镜像进 GameObjects），ObjectUsage 扫；因此「房间实例」的权威集合未裁定（§7-⑧）。P2-R9 桥接选择「layers only」，与 ResourceUsage 对齐。
- 写侧：未在 builder 写入路径中找到创建房间实例的代码（编辑在 mapedit 编辑器中完成）。

### 4.3 object-event-to-code

- 读侧（own events）：VanillaCode.cs:338-374 —— obj.Events[i]（事件类型下标 i）→ sub[j] → 第一个非空 Actions[a].CodeId（:350-356）；EventType=i、EventSubtype=(int)ev.EventSubtype（:359）；代码名取 code.Name?.Content（:365）。
- 读侧（继承）：VanillaCode.cs:314-335 —— 沿 ParentId 到深度 < 12，子对象同名事件覆盖父对象（按 ev.Name 去重）。P2-R9 桥接**不**展开继承（§6.4、§7-⑦）。
- 写侧：builder/ObjectEvents.cs:62-63 生成 `gml_Object_<object>_<type>_<subtype>`；builder/Injector.cs:492-514 为该名字创建/复用 code（:507-508）并 LinkEvent 绑定事件。
- 边界：一个事件里多个 CodeId 只取第一个（:350-356 的 break）；「事件→代码」在图中按 (object,code,relation) 去重，EventType/Subtype 只是证据载荷（§6.2）。

## 5. 来源标识规则（提案）

- 文法与校验见 §2.2；来源进入身份，是三元组的第一等成员。
- 同一 (kind,name) 来自 vanilla 与 mod:<id> 是不同节点、不同边（适配器测试 `adapter-multi-source-not-merged`、`adapter-cross-source-endpoints`）。
- 端点可以跨来源：object 来自 `mod:m1`、sprite 来自 `vanilla` 的边合法且保留两侧来源（不是把 mod 引用重绑到 vanilla）。
- 不做：跨 Mod 覆盖/遮蔽/优先级、`mod:` 与 `vanilla` 的合并视图、把来源折叠为「有效来源」。这些属 Task121 / 产品决策。
- 不做：从 name 推断来源（`vanilla/` 只是 ToString 显示，不是输入文法）。

## 6. 适配器输入 DTO 与 ResourceGraphAdapter

### 6.1 DTO（builder/ResourceScanInput.cs，纯 BCL，无 UTMT 依赖）

| 类型 | 字段 | 语义 |
|---|---|---|
| ResourceScanInput | Nodes / Objects / ObjectSprites / RoomInstances / ObjectEventCodes | 五个 IReadOnlyList，默认 Array.Empty（:85-96）；null 列表是输入错误，不当作空集 |
| ResourceScanNode | Kind, Name, Source | 显式节点（:17-25） |
| ResourceScanObject | Name, Source | 显式 object 节点（:27-33） |
| ResourceScanObjectSpriteEdge | ObjectName/ObjectSource → SpriteName/SpriteSource | object-to-sprite（:35-45） |
| ResourceScanRoomInstanceEdge | RoomName/RoomSource → ObjectName/ObjectSource | room-instance-to-object（:47-57） |
| ResourceScanObjectEventCodeEdge | ObjectName/ObjectSource → CodeName/CodeSource + int? EventType, int? EventSubtype | object-event-to-code；事件号仅证据载荷（:59-78） |

### 6.2 Build 语义（builder/ResourceGraphAdapter.cs，提案）

- 入口：`ResourceGraphAdapter.Build(ResourceScanInput? input)`（:56）。
- 校验顺序：null input → `rg-null-input`（ErrorPath `input`，:59）；五个列表 null → `rg-list-null`（各自名字，:61-69）；元素 null → `rg-entry-null`（路径如 `nodes[0]`）；身份非法 → `rg-kind-unknown` / `rg-name-empty` / `rg-source-invalid`（:208-222）。
- 失败即无部分图：返回 Graph == null，ErrorPath 精确到字段（如 `objectSprites[1].from.name`）。
- 名称判定用 `string.IsNullOrWhiteSpace`：纯空白名与空/null 名一样被拒绝（rg-name-empty）。这与 ResourceIdentity 直接构造的行为不同（直接构造接受空白），差异记录在 §7-②。
- 节点：先加显式 Nodes，再加 Objects；边端点未声明时由 Ensure 自动登记（:76, :105-106），计入 AutoRegisteredNodes；重复登记不计入。
- 去重：AddEdge 返回 false 时计入 DuplicateEdges；同 (from,to,relation) 只留一条。因此两个事件指向同一 code 会折叠成一条边、DuplicateEdges 加一（测试 `adapter-object-event-code-edge-collapses-by-triple`）。
- 顺序：边按输入顺序进入图（组间顺序固定为 Nodes→Objects→ObjectSprites→RoomInstances→ObjectEventCodes）；不排序、不规范化名字。
- 三种关系映射：ObjectSprites→object-to-sprite、RoomInstances→room-instance-to-object、ObjectEventCodes→object-event-to-code（ResourceReferenceRelations，:123-125）。

### 6.3 结果形状（builder/ResourceGraphAdapter.cs:30-51）

Ok；ErrorCode / ErrorMessage / ErrorPath；Graph（失败为 null）；NodeCount / EdgeCount（由 Graph 派生）；AutoRegisteredNodes；DuplicateEdges。错误码常量在 :20-27。

### 6.4 mapedit 桥接（mapedit/src/ntl-mapedit/ResourceGraphBridge.cs，提案）

- 入口：`ResourceGraphBridge.FromData(UndertaleData data, string source, ResourceUsage.Report? usage = null)`（:36），返回 `Result(Input, Usage, ObjectSpriteEdges, RoomInstanceEdges, ObjectEventEdges, Skipped)`（:28-34）。
- data null → ArgumentNullException；source 非法 → ArgumentException（:37-40）。
- 节点：所有非空名的 object、sprite、被扫描到的 room 与 code；名字来自 UTMT 的 Name?.Content，null/空名跳过并记入 Skipped（不静默丢）。
- 扫描镜像：注释逐条标注证据（:13-20）——object→sprite 按 ResourceUsage.cs:34-41；room→object 只走 layers（与 ResourceUsage.cs:45-59 一致，:47 跳过无 layers 房间）；object-event→code 复刻 VanillaCode.cs:338-374 的 own-events（首个非空 CodeId，:350-356），不展开父类继承。
- 不读 index/*.json、不写盘、不改模型；usage 复用 ResourceUsage.Build(data) 的计数与缺失诊断。
- 构建接入：mapedit 不引用 builder 程序集，csproj 以共享源码链接引入 builder/ResourceIdentity.cs 与 builder/ResourceScanInput.cs（ntl-mapedit.csproj:39-46）；没有加 ProjectReference（避免反向依赖，GUI 才同时引用两者）。

### 6.5 与真实扫描的关系

- 桥接只把 UTMT 内存模型变成 DTO；图由 ResourceGraphAdapter 构建。真实 data.win 未在 P2-R9 运行（§9）。
- 未决定：桥接是否应为 index/浏览器提供缓存、是否暴露给 GUI（§7-④ / §7-⑪）。

## 7. 未决定语义清单（Not Decided）

1. 资源 kind 的权威/封闭全集（现 10 类只覆盖已观察扫描路径；ResourceCatalog 12 类目录与之不完全一致）。
2. name 词法：是否 trim、是否允许纯空白、大小写语义、Unicode 归一化。当前实现不一致：ResourceIdentity 接受空白且不 trim；ResourceGraphAdapter 拒绝空白。
3. 跨 Mod 覆盖、冲突优先级、遮蔽规则、同名资源合并（Task121 / 产品决策）。
4. 缓存/持久化：图或索引是否落盘、以什么键失效（未排期）。
5. 跨 data.win 身份等价：游戏版本、文件哈希、路径是否进入身份（现不进入；未裁定）。
6. 环检测、路径查询、传递闭包（Task121）。
7. 对象事件→代码是否包含父类继承事件（现桥接只 own events；EnumerateEvents 的继承视图未建模）。
8. 房间实例的权威集合：layers only vs layers + legacy room.GameObjects（ResourceUsage 与 ObjectUsage 现分歧）。
9. 事件边身份是否应含 EventType/EventSubtype（现按三元组折叠，元数据仅载荷）。
10. 未注册端点策略：适配器自动注册（实现事实）是否应改为诊断/拒绝（未裁定）。
11. 多来源同名资源在 GUI 的呈现、去重键与排序。
12. script 与 code 的边界：Script→Code 归属（ResourceCatalog.cs:85-119）如何映射到 kind=script/code。
13. 边是否应带权重/计数（现边无权重；ResourceUsage 有计数器但 DTO 不携带）。

## 8. 与 Task121 / Task117 的边界

| 主题 | 归属 | 本文件只说什么 |
|---|---|---|
| 项目文件位置/Schema/路径/装载器 | Task117 | 不定义；来源标识不是项目路径 |
| 校验规则、版本判定、冲突/覆盖、环检测 | Task121 | 不实现、不预设；适配器只做 DTO 形状校验 |
| 语言单元指纹/序列化 | Task118 | 不涉及 |
| 资源身份三元组与 3 类关系形状 | Task119（本文件） | 草案，未批准 |
| 真实 data.win 扫描运行、GUI 接入 | 未排期 | §9 如实标注未运行 |

## 9. 实现与验证状态（实现事实，不是契约）

- 源码：builder/ResourceIdentity.cs（基线已有；P2-R9 仅加边的 ==/!= 与注释）、builder/ResourceScanInput.cs（新）、builder/ResourceGraphAdapter.cs（新）、mapedit/src/ntl-mapedit/ResourceGraphBridge.cs（新）、mapedit/src/ntl-mapedit/ntl-mapedit.csproj（新增 2 条 Compile 链接）。
- 测试（fixture DTO，无 data.win）：tools/resource-graph-test.ps1 = 49 checks / exit 0；tools/resource-graph-adapter-test.ps1 = 26 checks / exit 0；Task118 tools/language-unit-test.ps1 = 81 checks / exit 0。
- 构建：builder Debug/Release 均 39 warnings / 0 errors；mapedit Release 16 warnings / 0 errors（与基线一致，桥接无新警告）。
- **未在真实 data.win 上运行桥接**：只做了编译验证；没有读取任何游戏文件或 index/*.json，也没有在任何真实数据上核对节点/边数量。
- 未做：GUI 接入、缓存/持久化、继承事件展开、legacy 房间实例去重策略、跨 Mod 冲突处理。

## 10. 变更记录

- P2-R9（本文件初稿）：提出身份三元组、10 类 kind 的证据边界、3 类关系及生产调用方、来源规则、DTO/适配器语义、桥接形状、未决定清单与 Task121/117 边界；明确 Not Approved / Not Frozen。
