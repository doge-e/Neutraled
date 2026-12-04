# Core.Project 现状与设计（任务 59 产出）

本文件是任务 59 的规格交付：先记录 NTL 当前的项目/数据/资源模型，再给出最小可行的 Core.Project 设计，以及后续任务（60–66）的迁移顺序。它不是代码改动说明。

## 1. 边界

- 只做统一模型的技术基础，不重写 EditorForm，不改变用户目录布局。
- 现有 GameData / EditorDocument / FileRole 继续可用；新模型包装它们，不取代它们。
- 不引入数据库、后台服务或跨会话持久化。

## 2. 现状盘点（证据均为当前源码）

### 2.1 数据与文件身份

| 类 | 位置 | 职责 |
| --- | --- | --- |
| GameData | mapedit/src/ntl-mapedit/GameData.cs:13 | 持有 UndertaleData + SourcePath；纹理页/精灵帧/瓦片缓存；GmlReferences 懒加载（Task58） |
| FileRole / FileKind | mapedit/src/ntl-mapedit/FileRole.cs:6,29 | 依路径判定 Other/Baseline/LiveRoot/LiveChapter；FindGameRoot(forPath) 探测游戏根 |
| VanillaSource | mapedit/src/ntl-mapedit/VanillaSource.cs:69 | 原版快照新鲜度与内容校验（长度/mtime/SHA-1），区分 Baseline 与 live |
| SourceIdentity | mapedit/src/ntl-mapedit/SourceIdentity.cs:16 | 自测程序集的内容身份（manifest-sha256-v1），与资源无关 |

游戏根探测有两条对外入口但同一规则来源：

1. FileRole.FindGameRoot(string? forPath)：DELTARUNE_DIR 环境变量 → 从目标文件上溯（最多 12 层，要求 DELTARUNE.exe + chapterN_*）→ 从 AppContext.BaseDirectory 上溯 → Steam 常见路径。
2. builder 侧 Paths.DetectGameRoot：独立实现，规则相近（Task30 的部署审计使用它）。

### 2.2 文档与编辑状态

- EditorDocument（EditorDocument.cs:11）：持有 GameData 与 FilePath，当前 Room、选择集（对象/瓦片/原生瓦片/精灵实例）、Dirty、EditedRooms、LastBackupPath；事件 StateChanged / RoomChanged / SelectionChanged / RoomsChanged；Undo/Redo 与 DiscardLastUndo 语义集中在这里。
- CodeWorkspace（CodeWorkspace.cs:17）：live 脚本编辑，独立撤销栈；CodeFileText（CodeFileText.cs:21）负责 BOM/编码探测、换行还原与 SHA-256 外部修改检测。
- 两类文档的 Dirty/Undo 语义各自实现，没有共同基类。

### 2.3 资源目录与引用（全部只读）

| 组件 | 位置 | 输出 |
| --- | --- | --- |
| ResourceCatalog | ResourceCatalog.cs:12 | 静态分类目录（rooms/objects/sprites/...），Category + Entry，GUI 树与 CLI 共用 |
| ResourceWorkbenchIndex | ResourceWorkbenchModel.cs | RoomsUsingObject / ObjectsUsingSprite / RoomsUsingSprite / DescribeSprite / DescribeRoom / Summary / CoverageNote |
| RoomReferences | RoomReferences.cs:164 | 房间跳转、门索引、相对跳转、死引用等静态扫描 |
| ResourceUsage | ResourceUsage.cs:13 | 对象/房间引用统计 |
| GmlSpriteReferenceIndex | GmlSpriteReferences.cs:429 | Task58 的 GML 精灵引用（名字 + 资源表索引两种拼写，High/Low 置信度） |

三套引用结果结构互不相同（名字集合 / RoomReferenceScan / GmlSpriteScanReport），无法一次查询，也无法表达同名不同来源。

### 2.4 部署与来源目录

- 游戏根：DELTARUNE.exe + chapterN_windows/data.win，根 data.win 为 root 部署目标。
- Neutraled/：mods、api、backup、saves、scope.json、mods.json、deploy-session.json。
- 原版导出缓存：%APPDATA%/Neutraled/mapedit/vanilla/chN（只读导出，供搜索与反编译）。
- 便携验收根：临时目录下复制 DELTARUNE.exe 与 chapterN_windows/data.win，不触碰正式安装。

### 2.5 现状问题（本任务结论）

1. 项目根探测至少两处实现（FileRole、builder Paths），规则靠注释同步，容易漂移。
2. 没有「项目」对象：GameData 只有 SourcePath，FileRole 只给角色标签，二者没有共同载体。
3. 资源身份缺失：引用以名字字符串表达，重命名、删除、覆盖层都无法区分。
4. 缓存生命周期分散：GameData 内部字典、ResourceWorkbenchIndex、RoomThumbnailCache 各自管理。
5. 引用语义分裂：RoomReferences / ResourceUsage / GmlSpriteReferences 三套结构。
6. 文档语义分裂：EditorDocument 与 CodeWorkspace 各有一套 Dirty/Undo。

## 3. Core.Project 设计（最小可行）

### 3.1 类型

- DataSourceKind：Vanilla、Baseline、Mod、Live、Workspace；用于说明「这份数据从哪来」。
- DataSource：Id（稳定短标识）、Kind、RootPath（章节目录或 Neutraled 目录）、DataPath（data.win）、Label（UI 文案）、Layer（0=原版，1+=覆盖层）。
- ProjectContext：GameRoot、ChapterSlug（root/chapter1/...）、ActiveDataSource、DataSources、GameData（只读引用，不拥有）、Discover(forPath) 静态工厂。
- ResourceIdentity：Namespace（默认 ntl）、Family（sprite/object/room/script/...）、Name（资源名）、SourceKind；相等性按四元组，避免同名不同来源被合并。
- ResourceCatalog（新概念，与现有静态 ResourceCatalog 重名，落到代码时命名为 ResourceIndex）：按 Family 建立 Name → ResourceIdentity 映射，并提供 FromData(GameData)。
- ResourceReference：Source、Target（ResourceIdentity）、Kind（UsesSprite/UsesObject/PlacesInRoom/...）、AssetKind、Location（文件/行/房间坐标）、Confidence（High/Low）、Scanner（gml/model/asset）、Status（Scanned/Unscanned/Unresolved）。
- ManagedFile：Path、Role（FileKind）、Sha256（可空）、Owned（是否由 NTL 创建）。

### 3.2 生命周期

- ProjectContext 由 GUI 启动/打开文件时创建一次，跟随 GameData 生命周期；不跨会话持久化。
- ResourceIndex 与引用图缓存挂在 ProjectContext 上（不是 static），GameData 释放即失效。
- 资源重载（重新打开 data.win）后按 (Family, Name) 恢复身份；同名冲突加 #2 后缀并标记 Ambiguous，不静默合并。

### 3.3 与现有代码的关系

- 复用：GameData 仍是唯一 UndertaleData 持有者；FileRole.FindGameRoot 仍是唯一探测实现（builder 侧后续改为调用它）。
- 适配：ResourceWorkbenchIndex 与 GmlSpriteReferenceIndex 保留现有 API，内部改为可选的 ResourceReference 查询。
- 不替换：EditorDocument 保持房间编辑文档语义；CodeWorkspace 保持脚本编辑语义；统一 Dirty 语义留到 Task72。

## 4. 迁移顺序

1. Task60：实现 ProjectContext + DataSource，GUI 与 CLI 统一创建点；删除重复的探测调用（不改 builder 行为）。
2. Task61：ResourceIdentity + ResourceIndex，覆盖 sprites/objects/rooms/scripts；加冲突与重载测试。
3. Task62：ResourceReferenceGraph，把 Object→Sprite、Room Instance→Object、GML→Sprite 三条边收进来，保留旧查询接口。
4. Task63–65：补资产层 SpriteInstance、LegacyTiles、Background/Sequence 扫描器，全部通过统一图暴露。
5. Task66：覆盖声明、正/反向依赖、多跳查询、性能预算。
6. Task72：统一工作区再决定是否让 ProjectContext 承担文档注册表。

## 5. 风险与约束

- 不把数组下标当永久 ID：索引只用于解析 name，身份以 (Family, Name) 为准。
- 不把静态扫描说成运行时引用：ResourceReference.Status 必须能表达 Unscanned/Unresolved，UI 文案沿用 Task58 的免责措辞。
- 兼容优先：任何迁移都不能改变现有文件布局、Mod 目录与 data.win 字节。
- 测试要求：每个新类型至少一条定向断言，且不降低既有组的 checkpoint 数。