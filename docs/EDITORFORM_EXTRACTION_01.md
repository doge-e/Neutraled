# EditorForm 第一阶段职责提取：房间缩略图缓存（P1-7）

- 仓库：`C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`
- 基线 HEAD：`c778d77`（`c778d772f1489175c1f3f81aec428b648727b6b8`）
- 本次只提取一个职责；不重写 `EditorForm` 架构，不继续第二个职责。

## 1. 选择的职责与边界依据

### 1.1 `ui-feedback` 组覆盖的四块，生产代码实际在哪

| 职责 | 生产代码位置 | `EditorForm` 里还剩什么 |
| --- | --- | --- |
| 菜单说明 | `mapedit/src/ntl-mapedit/MenuHelp.cs`（120 行，静态表 + `Apply`） | 只有 `MenuHelp.Apply(ms.Items)` 一行接线（`EditorForm.cs:570`） |
| 反馈队列 | `mapedit/src/ntl-mapedit/FeedbackBar.cs`（270 行，独立控件） | `_feedbackBar` 字段、`PushFeedback` 1 行转发（`EditorForm.cs:1143-1147`）、`OpenFeedbackLog` 的窗口位置夹取（`1150-1175`） |
| 房间缩略图 | `RoomRender.RoomThumbnail`（渲染，独立静态方法） | **缓存 + 内容 hash + 容量淘汰 + 释放，约 80 行**（旧 `EditorForm.cs:1177-1257`） |
| 笔刷历史 | `mapedit/src/ntl-mapedit/BrushTools.cs`（`BrushHistory` / `NativeTileBrush`） | `_brushThumbs` 缓存 + `BrushThumb` + `DisposeBrushThumbs`，约 40 行 |

因此「按组名新建一个 ui-feedback 类」是错的：三块的主体早就在 `EditorForm` 之外，能提取的是仍然留在里面的**缓存/生命周期**逻辑。

### 1.2 为什么选「房间缩略图缓存」

- 它是四块里唯一「完整职责仍留在 `EditorForm` 内、且依赖面最小」的一块：输入只有 `GameData`、`UndertaleRoom`、以及「仍挂在线上的房间」集合；输出一张 `Bitmap`；不触碰 `Selection`、撤销栈、命令分发、文件角色判定。
- 笔刷缩略图缓存同理但更重：`BrushThumb` 依赖私有 `MakeTileThumb`（`EditorForm.cs:1469`），而后者同时被图块列表行使用（`1524`），提取需要注入渲染回调，协议面更大。
- 反馈队列剩余部分主要是窗口/屏幕坐标计算（`OpenFeedbackLog`），抽出去只是把 UI 编排搬个位置。
- 菜单说明只剩一行调用，没有可提取物。

**边界**：本次只搬「缩略图缓存」——不含 `RoomRender` 的渲染实现（仍留在 `RoomRender`），不含房间列表行模型（`RoomRow` / 拖拽 / 分组标题仍留在 `EditorForm`）。

## 2. 重构前后依赖关系

### 重构前

```
EditorForm
  ├─ _roomThumbs: Dictionary<UndertaleRoom, (long Hash, Bitmap? Bmp)>   // 私有字段
  ├─ RoomContentHash(room)      // 39 行 FNV-1a，尺寸/层/实例坐标
  ├─ RoomThumbFor(room)         // hash 判等 → RoomRender.RoomThumbnail → 超 260 条淘汰
  └─ DisposeRoomThumbs()        // 释放全部位图
淘汰时读 _roomRows（UI 行列表）判断「哪些房间还挂在线」
```

### 重构后

```
EditorForm
  ├─ _roomThumbs: RoomThumbCache = new(RoomThumbSize)          // 容量默认 260 在类里
  ├─ RoomThumbFor(room)          // 4 行：null 短路 + Get(game, room, alive)
  └─ RoomThumbAliveRooms()       // 把 _roomRows 暴露成 IEnumerable<UndertaleRoom?>
        │
        ▼
RoomThumbCache (mapedit/src/ntl-mapedit/RoomThumbCache.cs)
  ├─ Get(game, room, aliveRooms)  // 懒渲染 + hash 判等 + 超限 Trim
  ├─ Clear() / Dispose()
  ├─ Count
  └─ static ContentHash(room)     // 原 RoomContentHash 原样搬入
        │
        ▼
RoomRender.RoomThumbnail / GameData / UndertaleRoom
```

依赖方向单向：`EditorForm → RoomThumbCache → RoomRender`。新类不知道 `EditorForm`、`RoomRow`、`Selection`。`aliveRooms` 为 `null` 时跳过淘汰，因此无 UI 也能单独构造与调用。

## 3. 修改文件及 diff 摘要

| 文件 | 变化 |
| --- | --- |
| `mapedit/src/ntl-mapedit/RoomThumbCache.cs` | **新增**，127 行 / 5,275 B |
| `mapedit/src/ntl-mapedit/EditorForm.cs` | `+9 / −74`；7,136 → 7,071 行（LF 行数），366,589 → 364,009 B |

`EditorForm.cs` 的具体改动：

1. 字段 `_roomThumbs` 从 `Dictionary<UndertaleRoom, (long Hash, Bitmap? Bmp)>` 换成 `RoomThumbCache`（`EditorForm.cs:30-31`）。
2. 删除 `RoomContentHash`（39 行，FNV-1a）→ 搬进 `RoomThumbCache.ContentHash`，逻辑逐行一致。
3. 删除 `RoomThumbFor` 的实现体（判等/渲染/淘汰/异常兜底，31 行）→ 4 行转发（`1182-1186`）。
4. 删除 `DisposeRoomThumbs`（6 行）→ 唯一调用点（换文件时）改 `_roomThumbs.Clear()`（`1975`）。
5. 新增 `RoomThumbAliveRooms()`（4 行）：`foreach (var row in _roomRows) yield return row.Room;`。

**未改动**：`MapeditSelfTest.cs` 一字未动（无断言被删/弱化）；`RoomRender`、`RoomRow`、房间列表绘制代码、淘汰阈值 260、`RoomThumbSize = 32` 全部保持原样。

## 4. 测试结果与基线比较

| 项目 | 基线（`c778d77`） | 改动后 | 结论 |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 29 PASS / 0 FAIL / exit 0 | 29 PASS / 0 FAIL / exit 0 | 一致 |
| 全量（无 `--filter`） | 854 PASS / 0 FAIL / 1 SKIP / exit 0 | 854 PASS / 0 FAIL / 1 SKIP / exit 0 | 一致 |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 错误 | 0 错误（16 警告，均为既有） | 一致 |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 错误 | 0 错误（2 警告 CS1998，既有） | 一致 |
| `tools/verify-fast.ps1` | 3/3 PASS | 3/3 PASS | 一致 |
| `git status` | 仅 2 个用户未跟踪文件 | 同 + 本次 2 个改动 | 未污染 |

全量日志本次落在 `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\extraction-01-full.log`（916 行）。

### 4.1 SKIP 差异核对（Phase 0 结论）

任务书里的「任务前 1 SKIP、任务后 0 SKIP」**是统计口径错误，不是测试语义变化**：

- 上轮统计用 `Select-String -Pattern '^SKIP '`（行首），而自测输出的 SKIP 行有两空格缩进（`  SKIP …`），因此数到 0；改用匹配 `SKIP` 后两时点都是 **1 条**。
- 唯一 SKIP：`  SKIP roomref14 ch4: 数据里没有 room_dw_church_darkbell，数字索引解析回房间的断言未执行`。
  判定在 `mapedit/src/ntl-mapedit/MapeditSelfTest.cs:2523-2532`（文件 3,314 行 / 240,318 B）：ch4 的 `data.win`（134,011,566 B，mtime 2026-11-19 16:48:56）的 Rooms 里没有该房间，`roomDarkbell14 == null` ⇒ 稳定 SKIP。与分组包装、与本次提取都无关。
- 断言未漏未重：20 组逐组合计 = 854 = 全量 854（漏包会小于、重复会大于）；`c778d77` 对 `MapeditSelfTest.cs` 的 diff 只有 1 行删除（`Run(src, workDir)` 改成调重载）。

## 5. 是否真正降低耦合，以及新增的维护成本

**降低了**：

- `EditorForm` 不再知道「缩略图何时该重画」（内容 hash 规则）、「何时释放」、「超过多少条清谁」——这些知识集中在 127 行的 `RoomThumbCache`。
- `Bitmap` 的生命周期从 `Form` 私有字典移出，新类可以脱离 UI 单独构造与调用（`aliveRooms` 可传 `null` 跳过淘汰）。
- 重复的「hash 判等 + 位图替换时释放旧图」写法只保留一处。

**没有消除的耦合**：

- 调用方仍需知道「alive = 房间列表所有行」，并通过 `RoomThumbAliveRooms()` 显式提供；这是本次刻意保留的协议，而不是藏进新类去反向依赖 `EditorForm`。
- `Get` 需要调用方传 `GameData`（原来直接读 `_doc.Game`）。

**新增维护成本**：多一个公开类型、多一个回调参数、多一次跨文件跳转；已在类的 XML 注释与 `EditorForm` 字段注释里写明「位图生命周期归 `RoomThumbCache`」。

**行数**：`EditorForm.cs` 净减 65 行（7,136 → 7,071）。这不是本次的成功标准——成功标准是「缩略图缓存」成为一个可独立验证、职责单点的类。

## 6. 下一个最佳候选

- **候选 A（推荐）：`BrushThumbCache`**——把 `_brushThumbs`（`EditorForm.cs:29`）、`BrushThumb`（`1652-1679`）、`DisposeBrushThumbs`（`1690-1698`）提取成与本次同构的类，依赖注入 `Func<BrushHistory.Entry, Bitmap?>`（实现用私有的 `MakeTileThumb`）。理由：与本次同构、风险可控；`ui-feedback` 组已覆盖 `BrushHistory` 的语义，提取后同一组可直接回归。
- **候选 B：对象缩略图缓存 `_thumbs` + `ThumbFor`**（`EditorForm.cs:1432-1441`，清理在 `1930` 与 `7067`）。更小、更内聚，但不在 `ui-feedback` 组覆盖范围内。
- **候选 C：`OpenFeedbackLog` 的窗口位置夹取**（`EditorForm.cs:1162-1173`）→ 纯函数 `FeedbackLogPlacement`，完全不碰 UI 状态，最安全但收益最小（26 行不动）。

建议下一个做候选 A；本次到此停止，等待审查。
