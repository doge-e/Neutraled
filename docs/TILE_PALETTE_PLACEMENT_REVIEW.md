# 瓦片调色板窗口定位边界审计

任务：审查 `EditorForm.OpenTilePalette()` 里 `TilePaletteDialog` 的落点计算，验证「右侧空间不足时向左展开」
的分支与工作区边界行为；优先补齐可验证的测试覆盖，只有发现可复现错误或明确维护收益时才改生产代码。

**结论：没有发现可复现错误。** 但审计澄清了一个重要事实——代码里并不存在「右侧放不下就翻到左侧」的
分支，任务描述里的这个假设与实际实现不符。本轮因此把内联公式提取为纯函数并补了 17 条边界断言
（行为逐位不变），定位策略本身未改。

## 1. 当前基线与 Git 状态

| 项 | 值 |
| --- | --- |
| 分支 | `main` |
| 起点 HEAD | `cb335d9344870dd0bb86c4200293afc397c7ce3f`（cb335d9，任务 07 的提交） |
| 与远端差异 | `git rev-list --left-right --count origin/main...main` = `0  11`（本地领先 11，未推送） |
| remote | `git@github.com:doge-e/Neutraled.git` |
| 工作区 | 仅两个未跟踪用户文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json`（未读未改未提交） |

任务 07 的提交确实已在 HEAD 里（用 `git cat-file -e HEAD:<path>` 逐个核实，不是看报告摘要）：
`docs/FEEDBACK_LOG_DPI_REVIEW.md`、`mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs` 均存在。

## 2. 原始定位算法与调用链

### 2.1 调用链

```
EditorForm._paletteBtn.Click                      EditorForm.cs:1376
  或 快捷键/吸管入口                              EditorForm.cs:1565
    -> OpenTilePalette()                          EditorForm.cs:1705
        if (_palette != null && !IsDisposed)
            Show + BringToFront + Activate        <- 已开时只前置，不重算位置
        else
            TilePaletteDialog.Create(...)         TilePaletteDialog.cs:648
            pal.Show(this)                        EditorForm.cs:1730（先显示）
            TilePalettePlacement.Compute(...)     EditorForm.cs:1732（后定位）
```

### 2.2 提取前的内联公式（改前 `EditorForm.cs:1731-1734`）

```csharp
var wa = Screen.FromControl(this).WorkingArea;
int x = Math.Min(Math.Max(wa.Left + 8, Right - pal.Width - 24), wa.Right - pal.Width - 8);
int y = Math.Max(wa.Top + 8, Top + 90);
pal.Location = new Point(x, Math.Min(y, wa.Bottom - pal.Height - 8));
```

### 2.3 语义拆解

- **X**：候选 = `编辑器右缘 - 窗口宽 - 24`（贴编辑器右侧、并压住编辑器右部 24px 做视觉衔接）；
  下限夹到 `工作区左 + 8`；上限夹到 `工作区右 - 窗口宽 - 8`。
- **Y**：候选 = `编辑器顶边 + 90`（大约在工具栏下方）；下限夹到 `工作区顶 + 8`；
  上限夹到 `工作区底 - 窗口高 - 8`。
- 窗口尺寸来源：`TilePaletteDialog` 构造函数里 `StartPosition = Manual`（`TilePaletteDialog.cs:344`）、
  `ClientSize = new Size(760, 640)`（`:346`）、`MinimumSize = new Size(420, 320)`（`:347`）。
  `pal.Size` 是含边框的窗口外框，与 `GetWindowRect` 等价（任务 07 实测，见 `docs/FEEDBACK_LOG_DPI_REVIEW.md`）。

## 3. 审计逐项结论

| 检查项 | 实际情况 | 判定 |
| --- | --- | --- |
| 右侧空间足够时按既有规则贴右 | 候选 `编辑器右缘 - 宽 - 24`，未被夹取 | 符合设计 |
| **右侧空间不足时是否「翻到左侧」** | **不会翻。** 继续左移（压住编辑器右部），下限是 `工作区左 + 8` | 与任务描述假设不符；既有行为，未改 |
| 左侧也不足（窗口比工作区宽） | 退化为**右对齐**：`x = 工作区右 - 宽 - 8 < 工作区左`，左侧溢出 | 既有策略，已断言登记 |
| 窗口与工作区等宽 | `x = 工作区左 - 8`（左溢出 8px） | 同上 |
| 工作区四边/四角 | X、Y 各自独立夹取，四角由两轴组合正确 | 正确 |
| 负坐标工作区（副屏在左/上） | 公式只用 `Left/Top/Right/Bottom` 与整数加减，负坐标下自洽 | 正确，已断言 |
| 窗口大于工作区 | 不产生负尺寸、不抛异常，只产生工作区外坐标（右/下对齐） | 正确（策略取舍见 3.1） |
| 反复翻转 | 无。X 随编辑器右缘**单调不减**（夹取后为分段常数） | 正确，已断言 |
| `Screen.FromControl(this)` | 取主编辑器窗口所在屏的工作区，与 `FeedbackLogPlacement` 调用点一致 | 设计一致 |
| 垂直方向 | `Top + 90` 不随窗口高度变化；靠下时夹到底部留白 | 正确 |

### 3.1 两个值得注意的发现（不是缺陷）

1. **右界上界在单屏内几乎永不生效。** 当编辑器窗口在工作区内时 `编辑器右缘 <= 工作区右`，
   于是候选 `= 编辑器右缘 - 宽 - 24 < 工作区右 - 宽 - 8`，`Math.Min` 永远取候选值。
   它只在编辑器窗口**超出工作区右缘**时（跨屏、被移到屏外、或工作区是副屏而窗口在主屏）才起作用。
   即：这是一条防御性上界，不是常规路径。测试里用「编辑器右缘 = 工作区右 + 16 / +17」两条断言
   专门覆盖了这条分支的临界与越界。
2. **与 `FeedbackLogPlacement` 的退化策略相反。** 两者都处理「窗口比工作区大」，但：
   - `FeedbackLogPlacement`：`Math.Max(lo, Math.Min(candidate, hi))` 退化为**左上留白**，右/下溢出；
   - `TilePalettePlacement`：`Math.Min(Math.Max(lo, candidate), hi)` 退化为**右/下对齐**，左/上溢出。

   这是两处代码各自的历史写法，都有其道理（调色板是「贴着编辑器右边」的辅助窗口，右对齐更贴近它的
   视觉锚点；操作记录是信息窗口，保住标题栏左上角更利于拖动）。本轮**不统一**，仅登记为设计差异。

### 3.2 一处观察（未改）

`pal.Show(this)` 在设置 `Location` **之前**（`EditorForm.cs:1730` 早于 `:1732`）。因此窗口会先以
`Manual` + 默认 `(0,0)` 出现，再在同一消息循环内跳到目标位置。用户在正常情况下看不到这一帧，
但理论上存在一次位置跳变。改成「先算位置再 Show」需要确认 `pal.Size` 在 Show 之前是否已是最终尺寸
（DPI 缩放下 Show 可能触发一次尺寸校正），属行为变更，本轮不动。

## 4. 测试覆盖及新增断言

### 4.1 覆盖前状态

`MapeditSelfTest.cs` 里**没有任何**调色板定位断言（`grep Palette` 只命中 `RoomEdit.TilePaletteGrid`
等切格算法测试，那是格子几何，不是窗口定位）。即：任务书点名的「左右分支」此前完全无覆盖。

### 4.2 本轮新增：`ui-feedback` 组内 17 条 `paletteplace:` 断言

放在 `MapeditSelfTest.cs` 的 `ui-feedback` 组内（`placement:` 块之后、组闭合之前），
保证「逐组合计 = 全量」不受影响。

| # | 断言 | 覆盖点 |
| --- | --- | --- |
| 1 | 右侧放得下时贴编辑器右缘并往左叠 24px | 常规路径 |
| 2 | 候选恰好等于工作区右界时不偏移（临界值） | 右界临界 |
| 3 | 候选超出工作区右界 1px 时夹到右界 | 右界越界 |
| 4 | 编辑器太窄/靠左时夹到工作区左留白（实测无左右翻转） | 左侧下限（任务书关心的分支） |
| 5 | 编辑器超出工作区右缘时夹到工作区右留白 | 防御性上界生效 |
| 6 | 窗口比工作区宽时右对齐、左侧溢出（既有退化策略） | 左右都不足 |
| 7 | 窗口与工作区等宽时左溢出 8px | 等宽边界 |
| 8 | 垂直方向按编辑器顶边下移 90px | Y 常规 |
| 9 | 编辑器上沿在屏外时夹到工作区顶部留白 | Y 下限 |
| 10 | 编辑器靠下时夹到工作区底部留白 | Y 上限 |
| 11 | 窗口比工作区高时下对齐、上溢出 | Y 退化 |
| 12 | 负坐标副屏内按同一策略定位（结果保持负坐标） | 负坐标工作区 |
| 13 | 零尺寸窗口不抛异常且落在工作区留白内 | 退化输入 |
| 14 | 编辑器右缘增大时 X 单调不减（无反复翻转） | 无振荡 |
| 15 | 与提取前的内联公式逐位等价（10 组输入） | 行为未变 |
| 16 | 窗口不宽于工作区时 X 必落在左右留白之间 | 不变量 |
| 17 | 同一输入重复调用结果一致 | 纯函数无状态 |

设计取舍：断言全部走纯函数，**不启动 GUI、不依赖真实显示器**；没有引入任何布局框架，
只把 3 行公式搬到一个 47 行的静态类里。

## 5. 是否修改生产代码及原因

**修改了，但不改行为。** 理由属于任务书列出的「明确规定收益」一类：

- 现状无法测试：公式内联在 `OpenTilePalette()` 里，依赖 `this.Right` / `this.Top` / `pal.Width` /
  `Screen.FromControl`，脱离真实窗口无法断言；
- 提取成本极低（47 行、零新依赖），且与既有 `FeedbackLogPlacement` 同构，不增加架构概念；
- 收益：把三个魔数（8 / 24 / 90）集中命名、把「无左右翻转」这一反直觉事实写进注释与文档，
  并让 17 条边界断言可长期回归。

**未改**：定位策略（含贴右叠 24、无翻转、右/下对齐退化）、8/24/90 三个偏移量、`Screen.FromControl` 的选屏方式、
`Show` 与 `Location` 的先后顺序。

### 5.1 实际 diff

```
 mapedit/src/ntl-mapedit/EditorForm.cs           |   2 +   4 -    （5 行 -> 2 行）
 mapedit/src/ntl-mapedit/MapeditSelfTest.cs     | 136 +   0 -    （17 条断言）
 mapedit/src/ntl-mapedit/TilePalettePlacement.cs| 新增 47 行
```

`EditorForm.cs` 改后（`EditorForm.cs:1730-1732`）：

```csharp
        pal.Show(this);
        // 落点：贴编辑器右缘再叠 24px，整体夹进主窗口所在屏的工作区（算法与边界见 TilePalettePlacement）。
        pal.Location = TilePalettePlacement.Compute(Bounds, pal.Size, Screen.FromControl(this).WorkingArea);
```

等价性：`Bounds.Right` 等同原 `Right`、`Bounds.Top` 等同原 `Top`、`pal.Size` 等同 `pal.Width/Height`。
`TilePalettePlacement.Compute` 逐位复刻三条表达式（`Math.Min(Math.Max(...))` 顺序与魔数完全一致）。

## 6. 实际验证结果（本轮实跑，非历史数据）

| 检查 | 改前基线 | 本轮 | 判定 |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 64 PASS / 0 FAIL / 0 SKIP | **81 PASS / 0 FAIL / 0 SKIP** | +17，exit 0 |
| 全量自测 | 889 PASS / 0 FAIL / 1 SKIP | **906 PASS / 0 FAIL / 1 SKIP** | +17，exit 0；唯一 SKIP 仍是 `roomref14 ch4` |
| `--filter roomrefs` | 133 PASS / 1 SKIP | **133 PASS / 1 SKIP**，`paletteplace:` 命中 0 | 无组外泄漏 |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 错误 / 16 警告 | **0 错误 / 16 警告** | 不变 |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 错误 / 41 警告 | **0 错误 / 41 警告** | 不变 |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS**（exit 0） | 不变 |

命令（仓库根）：

```
$env:DOTNET_ROOT = C:\Users\doge_e\.dotnet
C:\Users\doge_e\.dotnet\dotnet.exe build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe build gui/Neutraled.Gui.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <游戏根>\chapter1_windows\data.win <临时 workDir> [--filter 组]
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```

**踩坑记录（重要）**：只构建 `mapedit` 项目后直接跑 `gui\bin\Release\...\ntl-gui.dll` 的自测，
会读到**旧的** `ntl-mapedit.dll`（自测跑出 64 PASS、新断言一条都没执行）。必须**先 build mapedit、
再 build gui**（gui 构建会把新 `ntl-mapedit.dll` 复制到 `gui\bin\Release\net9.0-windows\`），
或直接用 `mapedit\src\ntl-mapedit\bin\Release\...` 的产物。本轮已按此顺序重跑，
并核对了 `gui\bin\Release\net9.0-windows\ntl-mapedit.dll` 的 mtime。

证据日志：`out\Neutraled2\tile-palette\`（`group-ui-feedback.log`、`full-selftest.log`、`group-roomrefs.log`、`verify-fast.txt`）。

## 7. 未覆盖的场景与下一项建议

### 7.1 未覆盖

1. **真实 GUI 视觉核对**：没有人真正打开调色板看它是否贴在编辑器右侧、压住 24px、留白是否顺眼。
   纯函数断言只能保证坐标算式，不能保证「看起来对」。
2. **真实高 DPI（125% / 150%）**：任务 07 已证明 `Size`、`Bounds`、`WorkingArea` 同为物理像素，
   本算法只做整数加减，理论上比例下成立；但仍无实测。
3. **真实多屏 / 跨屏迁移**：`Screen.FromControl(this)` 的选屏行为未见实测；负坐标工作区的算式已用纯函数覆盖，
   但真实副屏的 `WorkingArea` 取值未验证。
4. **`Show` 先于 `Location` 的可见性**：理论跳变未实测。

### 7.2 下一项最值得处理的可靠性问题

**「窗口已显示后 DPI 变化 / 跨屏移动时重算落点」**——这是 `FeedbackLogDialog`（任务 07 末节）
和 `TilePaletteDialog`（本任务）**共有的同一个缺口**：两者都只在打开时算一次位置，之后搬到另一块
不同缩放的屏上不会重新夹取，理论上可能越出工作区。一次解决两处，收益明确（不是为单一分支引框架），
做法是给两个对话框加同一个 `OnDpiChanged` 钩子重新调用各自的 Placement 纯函数——纯函数已就位，
代价只剩接线与一个手工验证步骤。

次选：`pal.Show` 之后再算位置导致的跳变（需先确认 `Show` 前 `Size` 是否已定）；这两项都建议在有
真实高 DPI / 双屏观测之后再做。

## 附：保护边界核对（本轮结束前实查）

- `bin/ntl-gui.exe` 未覆盖（64,185,267 B，2026-11-19 22:05:20）。
- 存档 `C:\Users\doge_e\AppData\Local\DELTARUNE\filech*` mtime 全为旧值；`dr.ini` 未改写。
- 用户未跟踪文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json` 未读未改未提交。
- 未改系统显示设置；测试夹具在 `out\Neutraled2\tile-palette-work*` 隔离目录。
- 未推送、未打 tag、未执行正式发布。
