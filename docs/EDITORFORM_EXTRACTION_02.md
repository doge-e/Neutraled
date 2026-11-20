# EditorForm 第二阶段职责提取：笔刷缩略图缓存（P1-13）

- 仓库：`C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`
- 基线 HEAD：`257e500`（`257e500d3b11e288f5ef154911dcb71461dff3e8`），分支 `main`，`ahead 7`
- 本轮先审计第一阶段的 `RoomThumbCache`（发现无高风险缺陷，未改生产逻辑），再只提取一个职责：笔刷缩略图缓存（`BrushThumbCache`）。不批量拆分 `EditorForm`。

## 1. RoomThumbCache 审计结论与行为测试覆盖

### 1.1 与提取前的等价性（证据来自实际 diff）

`git show 257e500 -- mapedit/src/ntl-mapedit/EditorForm.cs` 显示提取是**逐行搬运**：`RoomContentHash`（39 行 FNV-1a）原样成为 `RoomThumbCache.ContentHash`，`RoomThumbFor` 的「hash 判等 → 渲染 → 超容量淘汰 → 释放旧图」整段原样进入 `Get`。唯一语义差异：新代码把淘汰条件写成 `if (_cache.Count > _capacity && aliveRooms != null)`，`aliveRooms == null` 时跳过淘汰；而 `EditorForm.RoomThumbFor` 恒传 `RoomThumbAliveRooms`（非 null，`EditorForm.cs:1186`），因此**界面路径行为完全等价**。

### 1.2 资源所有权是否成立

- `RoomRender.RoomThumbnail`（`mapedit/src/ntl-mapedit/RoomRender.cs:61-68`）每次都经 `RenderScaled` **新建 Bitmap**，不入缓存、不与别处共享 ⇒ 缓存 `Dispose` 不会误伤别人的位图。
- 判等键：反射 `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\UTMT\UndertaleModLib.dll` 的 `UndertaleModLib.Models.UndertaleRoom`，`Equals` / `GetHashCode` / `ToString` 均为 `NOT declared (inherited)` ⇒ 未重写。`Dictionary` 默认比较器即引用相等，与 `Trim` 里 `HashSet<UndertaleRoom>(ReferenceEqualityComparer.Instance)` 的判定一致，**不存在「缓存按值判等、淘汰按引用判等」的不一致缺陷**。
- `Clear()` 逐个 `Dispose` 后清空；`Dispose() => Clear()` 幂等；`Dispose` 后再 `Get` 仍可用（宽容语义，不会抛异常）。

### 1.3 三个已知但刻意的语义（只记录，不修）

| 语义 | 行为 | 为什么不改 |
| --- | --- | --- |
| 渲染失败缓存 `null` | `catch { bmp = null; }` 后写入 `(hash, null)`；内容不变时不再重试 | 防止每帧重试同一次失败；旧位图已释放，不泄漏 |
| 活跃房间 > 容量 | 容量只淘汰「不在 alive 集合里」的条目，活跃条目可超过 260 | 淘汰活跃条目 = 玩家看到缩略图反复消失重画；容量约束的是历史残留 |
| `aliveRooms == null` | 跳过淘汰，只增不清 | 无界面场景（自测/脚本）没有「房间列表」，这是设计意图 |

**结论：没有高风险资源生命周期缺陷，不修改 `RoomThumbCache` 生产逻辑。** 只补行为测试（见 1.4）。

### 1.4 新增行为测试（13 条，`thumbcache:`）

落在 `ui-feedback` 组（组范围 `mapedit/src/ntl-mapedit/MapeditSelfTest.cs:1953-2165`），插入点 `2035` 起，用 `using var cache = new RoomThumbCache(16, 2)` 构造小容量实例：

- 命中：首次生成并缓存、内容未变复用同一 `Bitmap`、替换后仍只占一条（`2057-2064`）；
- 失效与释放：内容变化重新生成、被替换的旧位图已释放（`2062-2063`）；
- 淘汰：超容量只淘汰不在活动列表里的房间、被淘汰位图已释放、淘汰后活动房间仍命中（`2071-2075`）；
- 边界：活跃房间超容量不驱逐（`2077-2082`）、`aliveRooms=null` 跳过淘汰（`2083-2088`）；
- 清理：`Clear` 释放并清空、`Dispose` 释放全部且可重复调用（`2067-2068`、`2090-2093`）。

判「已释放」用局部 `static bool Freed(Bitmap? bmp)`（`2048-2053`）：访问 `bmp.Width`，抛 `ArgumentException` 即视为已 Dispose。全部断言不依赖游戏窗口、不依赖消息循环，用 `GameData(liveWin)` + `RoomEdit.CreateBlankRoom` 构造隔离数据。

## 2. BrushThumbCache 的依赖边界与所有权分析

### 2.1 提取前的实际结构

| 元素 | 位置（改前） | 说明 |
| --- | --- | --- |
| `_brushThumbs` | `EditorForm.cs:28-29` | `Dictionary<string, Bitmap?>`，key = `BrushHistory.Entry.Key` |
| `BrushThumb(entry)` | `1652-1679` | 查缓存；未命中则 `MakeTileThumb(entry.Tile)` 或 `new Bitmap(_doc.Game.Tile(...))`；返回 null 也缓存 |
| `DisposeBrushThumbs()` | `1690-1698` | 换 `data.win` 时逐个 `Dispose` + 清历史 + `BrushBar.SetCurrent(null,null)` + `SetRecent(空)` |
| `MakeTileThumb(tile)` | `1469-1501` | 裁剪 tile 的 16×16 缩略图；**三个调用方所有权不同** |

### 2.2 `MakeTileThumb` 的三个调用方（所有权各不相同，不能统一）

1. `EditorForm.cs:1524` `Thumb = MakeTileThumb(tile)` —— 图块列表行的 `TileRow.` 持有，随行释放。
2. `EditorForm.cs:1637` `current = MakeTileThumb(tile)` —— 当前笔刷预览，交给 `BrushBar.SetCurrent`（**接管所有权**）。
3. 缓存 —— `BrushThumb` 的返回值归 `_brushThumbs` 所有，控件只借用。

### 2.3 `BrushBar` 的所有权契约（决定「先 Clear 再刷新」的顺序安全）

- `SetCurrent(Bitmap?, string?)`：接管所有权，先 `Dispose` 自己的旧 `_current`。
- `SetRecent(IEnumerable<(Bitmap?, string)>)`：只借用、不 `Dispose`。
- `Dispose(bool)`：只 `Dispose` `_current`，不碰 `_recent` 里的位图。

因此 `DisposeBrushThumbs` 中「先 `_brushThumbs.Clear()`，再 `SetCurrent(null,null)`、`SetRecent(空)`」在同一 UI 线程内无绘制间隙：缓存位图被释放后，没有任何控件还持有它们。

### 2.4 `BrushHistory.Entry` 生命周期

`BrushHistory`（`mapedit/src/ntl-mapedit/BrushTools.cs`）上限 8 条，`Record` 会移除最旧项；`Entry` 只保存 `Key`/`Label`/`Native`/`NativeBrush`/`Tile`，不持有 `Bitmap`。所以「缓存 key 是否还在历史里」= `_brushHistory.Find(key) != null`，是可靠的淘汰判据；`Entry` 本身不需要额外的释放逻辑。

### 2.5 提取边界结论

**可以安全提取**：渲染留在 `EditorForm`（它需要 `_doc.Game` 与 `MakeTileThumb`），缓存类只负责「按 key 复用 / 超量淘汰 / 统一释放」。注入 `Func<BrushHistory.Entry, Bitmap?>` 是真实调用关系的直接映射，不是为了与 `RoomThumbCache` 形式统一：

- `RoomThumbCache` 的键是 `UndertaleRoom` 引用 + 内容 hash（内容变化要重画）；
- `BrushThumbCache` 的键是 `string`（`BrushHistory.KeyOf` 已把 tileset/id/flags 编进 key，内容天然稳定）。
两者「什么时候该重画」的语义不同，因此**不强行合并成一个通用类**。

## 3. 实际实施的变更及理由

### 3.1 新增 `mapedit/src/ntl-mapedit/BrushThumbCache.cs`（72 行 / 2,856 B）

```
public sealed class BrushThumbCache : IDisposable
  BrushThumbCache(Func<BrushHistory.Entry, Bitmap?> render, int capacity = 64)
  int Count
  Bitmap? Get(BrushHistory.Entry entry, Func<string,bool>? alive = null)
  void Clear()
  void Dispose()   // => Clear()
```

- `Get`：命中直接返回；未命中调 `render`（异常吞掉返回 null），**先淘汰、后写入**（与旧 `BrushThumb` 的「超上限时清掉不存在的」顺序一致）；null 也缓存，避免每帧重试失败项。
- `Trim(alive)`：只删 `alive(key) == false` 的条目并 `Dispose` 其位图。
- `capacity = 64`：历史只有 8 条，64 是「同一文件内反复切换笔刷」的上限余量，同时保证换文件时 `Clear` 之前不会无界增长。

### 3.2 `EditorForm.cs` 改动（+11 / −18；7,071 → 7,064 行，364,009 → 363,950 B）

| 位置 | 改动 |
| --- | --- |
| `EditorForm.cs:29` | 字段 `Dictionary<string, Bitmap?> _brushThumbs` → `private readonly BrushThumbCache _brushThumbs;` |
| `204` | 构造函数首行 `_brushThumbs = new BrushThumbCache(MakeBrushThumb);`（字段初始化器不能引用 `this`，故放构造函数） |
| `1653` | `BrushThumb(entry)` 缩成一行转发：`_brushThumbs.Get(entry, key => _brushHistory.Find(key) != null)` |
| `1656-1673` | 新增 `MakeBrushThumb(entry)`：原生笔刷走 `_doc.Game.Tile(...)` 并 `new Bitmap(shared)` 复制（`GameData.Tile` 返回内部共享位图，缓存会 Dispose 自己那份，必须复制）；旧式图块走 `MakeTileThumb`；异常返回 null |
| `1685-1691` | `DisposeBrushThumbs` 的手动 `Dispose` 循环 → `_brushThumbs.Clear();`，其余（清历史、`SetCurrent(null,null)`、`SetRecent(空)`）保留 |

**未改动**：`MakeTileThumb` 本身、图块列表行 `TileRow`、`BrushBar` 的所有权契约、历史上限 8、缩略图尺寸与渲染参数、淘汰阈值常量（64 只在新类默认值里）。

### 3.3 测试新增（`MapeditSelfTest.cs` +100 行 / 0 删除）

都是 `ui-feedback` 组内的新断言，不删不改任何既有断言：

- `thumbcache:` 13 条（第 1 节 1.4）；
- `brushcache:` 6 条（`2128-2163`）：同一 key 只渲染一次（计数 `renders` 证明命中）、不同 key 各自渲染、超容量淘汰不在历史里的条目并保留仍在历史的、被淘汰位图已释放、`Clear` 释放并清空、`Dispose` 可重复调用。`Freed` 判定同上。

> 执行中发现并修正的问题：`brushcache` 块最初被插到 `ui-feedback` 组的闭合大括号之后（组外），导致 `--filter roomrefs` 等其它组会额外执行这 6 条、破坏「逐组合计 = 全量」。已把该块移入组内（`2128` 起，组闭合在 `2165`）；`roomrefs` 恢复为基线的 133 PASS，`ui-feedback` 仍 48。测试内容未变。

## 4. 完整测试结果与基线对比

基线：`c778d77` 全量 854 PASS / 0 FAIL / 1 SKIP；`ui-feedback` = 29 PASS；`roomrefs` = 133 PASS（`docs/TESTABILITY_SPRINT.md` 与 `out\Neutraled2\testability-sprint\groups-and-full.txt`）。

| 项目 | 基线 | 本次 | 结论 |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 29 PASS / 0 FAIL / exit 0 | **48 PASS / 0 FAIL / exit 0** | 29 + 19 新增 |
| `--filter roomrefs` | 133 PASS / 0 FAIL / exit 0 | **133 PASS / 0 FAIL / exit 0** | 不受影响（修正分组位置后复核） |
| 全量（无 `--filter`） | 854 PASS / 0 FAIL / 1 SKIP / exit 0 | **873 PASS / 0 FAIL / 1 SKIP / exit 0** | 854 + 19 |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 错误 | **0 错误 / 16 警告**（全为既有） | 一致 |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 错误 | **0 错误 / 2 警告 CS1998**（`gui/MainForm.cs:1233`、`1406`，既有） | 一致 |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS / exit 0** | 一致 |
| 断言删除 | — | **0 条**（`git diff --numstat`：`MapeditSelfTest.cs +100 / −0`） | 未削弱 |

- 唯一 SKIP 仍是 `  SKIP roomref14 ch4: 数据里没有 room_dw_church_darkbell…`（ch4 `data.win` 缺该房间，稳定跳过，与本次无关）。
- 全量日志：`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\extraction-02\full-selftest.log`；`verify-fast` 输出：`…\extraction-02\verify-fast.txt`；fixture workdir：`…\extraction-02-work\`。
- 命令：`$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`，`C:\Users\doge_e\.dotnet\dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <游戏根>\chapter1_windows\data.win <workDir> [--filter 组]`。

## 5. 新增维护成本、剩余风险与是否值得继续

**降低的复杂度**：
- `EditorForm` 不再持有「笔刷缩略图字典 + 何时淘汰 + 何时 Dispose」这三件事；渲染函数（`MakeBrushThumb`）与缓存策略分离。
- 「同一 key 只画一次」「null 也缓存防重试」「换文件统一释放」成为新类的显式契约，有 6 条测试锁定。

**新增成本**：多一个公开类型、一次跨文件跳转、一个 `Func` 回调参数；`MakeBrushThumb` 与 `MakeTileThumb` 分了两个方法（可读性略降，但所有权注释更清楚）。

**剩余风险**（均可接受）：
1. 渲染失败缓存 `null` ⇒ 同一笔刷在文件生命周期内不会重试（与旧行为一致；换文件时 `Clear` 重置）。
2. `BrushBar.SetRecent` 借用位图：若未来有人在 `SetRecent` 之后单独释放缓存位图而不刷新控件，会悬空 —— 当前唯一释放点是 `DisposeBrushThumbs`，且顺序是「先清缓存、再清控件」，顺序被注释与测试共同约束。
3. `capacity = 64` 是经验值（历史仅 8 条）；即使调小也不会正确性问题，只影响重画次数。

**是否值得继续**：值得，但**不建议再往 `EditorForm` 的核心编辑逻辑（Selection/撤销/命令分发）伸手**。剩余低风险候选：
- 候选 A（推荐）：对象缩略图缓存 `_thumbs` + `ThumbFor`（`EditorForm.cs:1923`、`7060` 两处 `Clear`），与本次同构。
- 候选 B：`OpenFeedbackLog` 的窗口位置夹取（`1162-1175`）→ 纯函数，最安全但收益小。
- 暂不建议：把 `MakeTileThumb` 也搬走 —— 它的三个调用方所有权不同，搬走反而要传递更多上下文。

## 6. 最终 Git 状态与本地提交信息

- 提交信息：`refactor(mapedit): 提取笔刷缩略图缓存为 BrushThumbCache（EditorForm 职责提取 02）`
- 提交内容（3 个文件，不含用户未跟踪文件）：
  - `mapedit/src/ntl-mapedit/BrushThumbCache.cs`（新增）
  - `mapedit/src/ntl-mapedit/EditorForm.cs`（+11 / −18）
  - `mapedit/src/ntl-mapedit/MapeditSelfTest.cs`（+100 / −0）
  - 以及本文档 `docs/EDITORFORM_EXTRACTION_02.md`
- 提交前工作区：`main`，基线 `257e500`，`ahead 7`；两个用户未跟踪文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json` 全程未动、未纳入提交。
- 未推送、未打 tag；未覆盖 `bin/ntl-gui.exe`、未改正式发布目录、未触碰存档 / `dr.ini` / 用户 Mods / `mods.off` / 用户索引。
