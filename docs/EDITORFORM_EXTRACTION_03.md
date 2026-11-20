# EditorForm 职责提取 03：对象缩略图缓存审计

本轮只做审计；生产代码的唯一改动是修复一处**已确认的资源生命周期缺陷**（换文档时对象缩略图位图未释放），不做职责提取。
所有行号以本轮改动后的文件为准，改动前的位置单独标注「改前」。

## 1. 基线与 Git 状态

| 项 | 值 |
| --- | --- |
| 分支 / HEAD | `main` / `f76791b`（`f76791b39edf3fdc1e8c25bfe8915116cf333217`） |
| 与远端差异 | `git rev-list --left-right --count origin/main...main` = `0  8`（远端 0、本地领先 8；本轮未 fetch、未推送）；`main...origin/main [ahead 8]` |
| remote | `git@github.com:doge-e/Neutraled.git` |
| 工作区 | 本轮开始前仅两个未跟踪用户文件：`docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json`（全程未读未写、未纳入提交） |
| 测试夹具 | `out\Neutraled2\extraction-03-work\`（仓库外临时目录）；日志 `out\Neutraled2\extraction-03\` |

前两阶段的实际提交按要求重新核对（`git show`，不只看报告）：

- `257e500` 提取 `RoomThumbCache`：`EditorForm.cs` 只删旧实现、改调用点，缓存逻辑逐行搬迁。
- `f76791b` 提取 `BrushThumbCache`：新增 72 行类 + `MapeditSelfTest.cs` +100 行断言（`thumbcache:` 13 条 / `brushcache:` 6 条，均在 `ui-feedback` 组内）。
- 两次提交都没有触碰 `mapedit/src/ntl-mapedit/` 之外的测试基础设施，也没有放宽任何既有断言。

受保护对象核对结果：`bin/ntl-gui.exe` 未覆盖（64,185,267 B、mtime 2026-11-19 22:05:20）；未进入正式发布目录；未改存档、`dr.ini`、`Mods`、`mods.off/`、用户索引与调查快照；未推送、未打 tag。

## 2. 审计证据及缺陷判断

### 2.1 缓存 key 与「对象内容变更」的对应关系

- **已验证事实**：`EditorForm.cs:80` 为 `private readonly Dictionary<UndertaleGameObject, Bitmap?> _thumbs`；key 是 `UndertaleGameObject` 的**对象引用**（`UndertaleGameObject` 未重写 `Equals/GetHashCode`，Dictionary 默认比较器即引用相等）。取值在 `ThumbFor`（`EditorForm.cs:1433-1442`）：命中直接返回，未命中才渲染并写入。**没有内容 hash、没有替换逻辑**。
- **已验证事实**：全仓搜索 `.Sprite\s*=`，没有对 `UndertaleGameObject.Sprite` 的赋值（命中的是 `BattleData.cs:895/899`、`EditorDocument.cs:1244/1839` 背景层、`FaceMap.cs:213`、`RoomEdit.cs:1034`、`BattleEditDialog.cs:779` 的文本/其它字段）。`EditorForm.cs` 内对象定义是只读的，只有实例（`GameObject`）的坐标/参数被编辑。
- **推断（结论）**：在当前编辑能力下「sprite 变了但缩略图不刷新」不可能发生，不构成缺陷。若将来加入对象定义编辑（改 sprite/帧索引），必须给 `_thumbs` 加内容 hash 失效，否则会出现**过期缩略图**——这是本轮**未修、已登记**的未来风险。
- **已验证事实**：`_objects` 只在 `LoadDocument` 中重建（`EditorForm.cs:1931-1932`：`_objects.Clear(); _objects.AddRange(game.Data.GameObjects);`）。`RebuildObjectList`（`EditorForm.cs:2227` 起，因本轮插入而比改前的 `2219` 后移）只重建行列表，不清 `_thumbs`——这是正确的：对象定义集合没有变化，行列表按筛选条件增删不影响引用 key。

### 2.2 命中、失效、替换、失败重试

- **命中**：`EditorForm.cs:1436` `if (_thumbs.TryGetValue(obj, out var cached)) return cached;`（`null` 也算命中，见下）。
- **失效**：只有换文档/关窗口两个清理点（2.4），没有按内容失效、没有单个条目失效。
- **替换**：不存在。同一个 key 一旦写入就不会被新值覆盖。
- **失败语义**：`EditorForm.cs:1437-1440` 渲染异常被吞成 `null` 并**缓存 `null`**，即渲染失败后该对象在当前文档生命周期内不再重试。与 `RoomThumbCache`（缓存 `(hash, null)`）一致，作用是防止每帧重试。**判断**：属刻意设计，不是缺陷；代价是瞬时故障（例如纹理尚未加载完）会让该对象整份文档内一直空白。MER 中对象纹理来自已加载的 `GameData`，不存在「稍后才就绪」的情况，**暂不修**。

### 2.3 位图的创建、共享、借用与释放所有权

- **已验证事实**：`RoomRender.Thumbnail`（`mapedit/src/ntl-mapedit/RoomRender.cs:563-575`）先 `gd.Frame(spr, 0)` 取纹理帧，随后 `new Bitmap(w, h, PixelFormat.Format32bppArgb)` + `DrawImage`，**每次调用都新建一张独立位图**，不与 `GameData` 的纹理缓存共享像素或句柄。
- **结论**：`_thumbs` 是这些位图的唯一所有者，`Dispose` 它们不会误伤 `GameData`；`DrawObjectRow`（`EditorForm.cs:1406-1431`，绘制于 `1413` 取缩略图、`1414` 的 28×28 盒内 `DrawImage`）只借用、不持有、不释放。所有权清晰。

### 2.4 清理路径：两处调用，其中一处顺序错误（**本轮修复的缺陷**）

- **缺陷（已验证事实）**：改前 `EditorForm.cs:1923-1925`（`LoadDocument` 内、换 `_doc` 之后）：

  ```csharp
  _thumbs.Clear();
  // drop thumbnails of the previous document
  foreach (var b in _thumbs.Values) b?.Dispose();
  ```

  先 `Clear()` 再遍历 `Values` ⇒ 遍历时字典已经空了，循环体一次都不会执行 ⇒ **上一个文档的全部对象缩略图位图泄漏**。每次换 `data.win`（换章、打开另一个文件、重载）都会把当时已渲染的缩略图（只覆盖可见行，几十到数百张 28×28 ARGB 位图 + GDI 句柄）整批留在进程里。
- **对照（已验证事实）**：改前 `EditorForm.cs:7059-7060`（`Dispose(bool)`）顺序正确：`foreach ... Dispose()` 在前、`_thumbs.Clear()` 在后。同一份逻辑写了两遍、只有一处正确，正是「顺序靠人记」导致的典型回归。
- **其它路径核对**：
  - 编辑操作（增删改实例、改图层、撤销/重做）不涉及 `_thumbs`：缩略图只依赖对象定义与 sprite，与房间内容无关。
  - 异常路径：`LoadDocument` 中 `new GameData(path)`（`EditorForm.cs:1916`）抛异常时，`_doc?.Dispose()`（`1917`）与缩略图清理都不会执行 ⇒ 仍保持「旧 `_doc` + 旧 `_thumbs`」的一致状态，不会出现新文档配旧图；`_doc?.Dispose()` 早于缩略图释放，但缩略图是独立位图（2.3），不受影响。
  - `_thumbs` 没有 `Remove`、没有容量上限、没有 alive 淘汰（与房间缩略图不同，对象定义集合 = `Data.GameObjects`，数量固定且有界，不需要容量控制）。

### 2.5 现有自测覆盖

- `ui-feedback` 组内有 `thumbcache:`（房间缓存 13 条）与 `brushcache:`（笔刷缓存 6 条，含「被淘汰的位图已释放」「Clear 释放并清空条目」），**没有任何对象缩略图缓存测试**。原因：`_thumbs`/`ThumbFor` 是 `EditorForm` 的私有成员，`mapedit-test` 不构造 `EditorForm`（需要完整 `GameData` + 消息循环），无法隔离断言。⇒ 本次泄漏在修复前**没有回归保护**，这是一处真实的测试盲区。

## 3. 是否实施修改及决策依据

**结论：修缺陷，不提取。**

- 触发阶段三判据第 1 条（确认存在可复现的资源生命周期缺陷）：2.4 的顺序错误是确定性的——只要 `_thumbs` 非空且发生换文档，就必然泄漏；且同一逻辑第二次实现是正确的，说明这是笔误而非设计。
- **不提取 `ObjectThumbCache`**，理由：
  1. 全部逻辑只有「命中 / 渲染并缓存 / 整体释放」三步、约 10 行，没有失效、容量、alive 过滤等任何一种新语义；
  2. 提取后会是 `RoomThumbCache`、`BrushThumbCache` 之后的第三个近乎同构的类，**增加**重复度而不是减少；
  3. 任务明确「不够收益就停止提取，不为完成任务制造重构」。若将来对象缩略图需要内容 hash 失效（2.1 的未来风险）或容量控制，那时再提取才有明确收益。
- 修复方式：把「先 Dispose 再 Clear」收成**唯一入口** `DropObjectThumbs()`，两个调用点共用，使正确顺序不再依赖两处各自写对。

## 4. 实际 diff 摘要

`mapedit/src/ntl-mapedit/EditorForm.cs`：**+12 / −5**（7,064 → 7,071 行，364,276 B；`\n` 计数与 `ReadAllLines` 一致口径）。

- 新增 `EditorForm.cs:1444-1452`：

  ```csharp
  /// <summary>
  /// 释放并清空对象缩略图。换 data.win（<see cref="LoadDocument"/>）与关闭窗口时共用这一个入口，
  /// 顺序必须是「先 Dispose 再 Clear」——反向顺序会先清空字典、让释放循环拿不到任何位图。
  /// </summary>
  private void DropObjectThumbs()
  {
      foreach (var b in _thumbs.Values) b?.Dispose();
      _thumbs.Clear();
  }
  ```

- `LoadDocument`（`EditorForm.cs:1933`）改前 3 行（`_thumbs.Clear();` + 注释 + `foreach`）→ `DropObjectThumbs();`。
- `Dispose(bool)`（`EditorForm.cs:7067`）改前 2 行（`foreach` + `_thumbs.Clear()`）→ `DropObjectThumbs();`。
- 改后 `_thumbs.Clear()` 在全文件只出现在 `DropObjectThumbs` 内部（`grep -n "_thumbs\."` 命中：`1436` 取值、`1450/1451` 方法体；调用点 `1933`、`7067`）。缓存语义、渲染参数（`28`）、失败缓存 `null` 的行为均未改变。

## 5. 测试结果与未覆盖风险

真实命令（`$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`）：

| 步骤 | 命令 | 结果 |
| --- | --- | --- |
| mapedit Release | `dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release` | exit 0，0 错误，16 警告（全部既有） |
| GUI Release | `dotnet build gui/Neutraled.Gui.csproj -c Release` | exit 0，0 错误，41 警告（含既有 builder/mapedit 警告；GUI 自身仍是 `gui/MainForm.cs:1233`、`:1406` 两条 CS1998） |
| 分组 | `ntl-gui.dll mapedit mapedit-test <游戏根>\chapter1_windows\data.win <work> --filter ui-feedback` | **48 PASS / 0 FAIL / 0 SKIP**，exit 0（基线 48） |
| 分组 | 同上 `--filter roomrefs` | **133 PASS / 0 FAIL / 1 SKIP**，exit 0（基线 133 / 1 SKIP） |
| 全量 | 同上无 `--filter` | **873 PASS / 0 FAIL / 1 SKIP**，exit 0，末行 `MAPEDIT-TEST PASS`，与基线一致 |
| 快速验证 | `tools/verify-fast.ps1` | 3/3 PASS，exit 0；api 指纹 `685abc4d36f9cdfc`（与基线相同） |

唯一 SKIP 仍是既有的 `roomref14 ch4`：数据里没有 `room_dw_church_darkbell`。

**未覆盖风险（如实记录）**：

1. 泄漏修复**没有自动化测试**。`EditorForm` 不能在不启动完整 UI 的情况下构造，`_thumbs` 是私有字段，靠反射 + GDI 句柄计数做断言会引入不稳定依赖。当前保障是「单一实现 + 注释写明原因 + 两个调用点可 grep 核对」。
2. 若日后有人绕开 `DropObjectThumbs` 直接写 `_thumbs.Clear()`，缺陷可能重新出现；建议把这条写进代码评审检查项（`_thumbs` 只在 `ThumbFor` 与 `DropObjectThumbs` 内出现）。
3. 2.1 的内容失效缺失、2.2 的失败缓存 `null` 语义、无容量上限，均为**已登记未修**的既有语义，本轮没有证据表明它们造成现实问题。

## 6. 本轮维护成本变化

- 代码：净 +7 行（一个 9 行方法 + 2 处单行调用，删掉 5 行重复序列）。释放逻辑从「两处各写一遍、其中一处写反」变成「一处实现、两处调用」，顺序错误不可能再由第二个调用点引入。
- 测试：0 新增断言（无法隔离测试，见 5），因此回归成本没有上升，但也没有新增保护。
- 认知成本：下降——`_thumbs` 的全部可写点收敛为 `ThumbFor`（写入）与 `DropObjectThumbs`（释放），grep 一次即可核对所有权。

## 7. 建议的下一优先级

1. **`OpenFeedbackLog` 的位置夹取纯函数**（上一轮登记的候选 C）：纯计算、可在 `ui-feedback` 组内直接断言，是本轮「不可测资源管理」之外性价比最高的一块。
2. 若继续做资源类审计：先把「可测的缓存类」统一成能注入 `render` 的形态（`BrushThumbCache` 已是），再考虑是否引入对象缩略图缓存的内容 hash——**触发条件**是 MER 新增对象定义编辑功能，否则不应提前做。
3. 不建议下一步继续在 `EditorForm` 里做纯行数搬迁：本轮证明真正的风险在语义细节（释放顺序），而不在文件长度；抽类只有在带来可测性时才划算。
