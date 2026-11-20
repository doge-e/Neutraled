# 反馈日志与瓦片调色板的 DPI／跨屏定位生命周期审计（任务 09）

- 日期：2026-11-20
- 审计对象：`FeedbackLogDialog`（`mapedit/src/ntl-mapedit/FeedbackBar.cs`）、`TilePaletteDialog`（`mapedit/src/ntl-mapedit/TilePaletteDialog.cs`），以及为它们计算首次位置的纯函数 `FeedbackLogPlacement`、`TilePalettePlacement`。
- **结论先行**：改前存在**可复现的正确性缺陷** —— 窗口打开后遭遇 DPI 变化/跨屏迁移时，WinForms 会按系统建议矩形直接改写窗口尺寸与位置，两个对话框都没有任何回收逻辑，窗口可以停在**工作区之外**（探针实测最终停在 `(1618,770) 804x508`，而屏幕工作区只有 `0,0,1718,870`）。已按「只在越界时动手、不覆盖用户摆放」的最小策略修复，并用**引用真实 `ntl-mapedit.dll`** 的探针做了改前/改后对照。

---

## 1. 当前基线与 Git 状态

| 项 | 值 |
| --- | --- |
| 改前 HEAD | `127d9b9`（`127d9b9b4bac3017055ea89955259640b4ca4b60`，任务 08 提交） |
| 分支 / remote | `main` / `git@github.com:doge-e/Neutraled.git` |
| 改前与远端关系 | `git rev-list --left-right --count origin/main...main` → `0  12`（本地领先 12，未推送） |
| 改前工作区 | 仅 `?? docs/REVIEW_BUNDLE_CACHE_FP.md`、`?? index/entities.json`（用户未跟踪文件，本轮全程未触碰、未提交） |
| DPI 模式 | `mapedit/src/ntl-mapedit/ntl-mapedit.csproj:12` 的 `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>` 与 `mapedit/src/ntl-mapedit/Program.cs:200` 的 `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)` 双保险 |
| 运行环境 | 本机 **96 DPI 单屏**；`SystemInformation.WorkingArea={X=0,Y=0,Width=1718,Height=870}`、primary `{0,0,1718,918}`（任务栏占 48px） |
| 改前 DPI 处理 | 全仓 grep `DpiChanged|OnDpiChanged|DeviceDpi|LocationChanged|SizeChanged` **零命中** |

改前基线（同环境）：`--filter ui-feedback` 81 PASS、`--filter roomrefs` 133 PASS / 1 SKIP、全量 906 PASS / 1 SKIP、mapedit 与 gui 构建 0 错误、`tools/verify-fast.ps1` 3/3 PASS（签名 `75bcf60222db2179`）。

## 2. 两窗口的生命周期与事件调用链

### 2.1 反馈日志 `FeedbackLogDialog`

| 阶段 | 位置 | 实际行为 |
| --- | --- | --- |
| 创建 | `EditorForm.cs:1153` `_feedbackLog ??= new FeedbackLogDialog()` | 惰性创建、**实例复用**（关闭只隐藏） |
| 事件订阅 | `EditorForm.cs:1155-1159` | 用 `Tag` 做一次性标记，`ClearRequested` 只挂一次，避免重复触发 |
| 每次打开 | `EditorForm.cs:1161-1170`（try/catch） | **每次都重算并覆盖位置**：`FeedbackLogPlacement.Clamp(_canvas.PointToScreen(0,0), _canvas.Size, _feedbackLog.Size, Screen.FromControl(this).WorkingArea)`，落在 `EditorForm.cs:1165` |
| 显示 | `EditorForm.cs:1171-1173` | 仅 `!Visible` 时 `Show(this)`，随后 `BringToFront` / `Activate` |
| 用户关闭 | `FeedbackBar.cs:303-313` 的 `OnFormClosing` | `CloseReason.UserClosing` 时 `e.Cancel=true; Hide()`（**用户拖到的位置会保留**） |
| 用户拖动 / 改尺寸 | 无处理 | 窗口 `FormBorderStyle` 为默认 Sizable，可自由拖动 |
| DPI / 跨屏 | **改前无处理** | WinForms 在 `base.OnDpiChanged` 里按 `DpiChangedEventArgs.SuggestedRectangle` 直接改尺寸与位置 |
| 销毁 | 无显式 `Dispose` | 只作为 owner（`EditorForm`）的 owned form，随主窗口销毁；`_feedbackLog` 字段不清空（既有行为，见 §6） |

**关键矛盾**：打开时是 A 式（强制贴画布右下角，会覆盖用户拖动），但「打开期间用户摆放」是被尊重的；DPI 迁移属于「打开期间发生的事件」，按同一取向应当也**只在必要时**动手，而不是重新吸附回画布。改后的实现正是这样。

### 2.2 瓦片调色板 `TilePaletteDialog`

| 阶段 | 位置 | 实际行为 |
| --- | --- | --- |
| 创建 | `EditorForm.cs:1729` `_palette = new ...` | 惰性创建 |
| 首次定位 | `EditorForm.cs:1730-1732` | 先 `pal.Show(this)`（拿到真实尺寸/句柄），**再** `pal.Location = TilePalettePlacement.Compute(Bounds, pal.Size, Screen.FromControl(this).WorkingArea)` |
| 已开时再次触发 | `EditorForm.cs:1708-1712` | 只 `Show` / `BringToFront` / `Activate`，**不重算位置**（用户拖出来的位置保留） |
| 关闭 | `EditorForm.cs:1725`（`_palette = null`）、`TilePaletteDialog.cs:636-641`（`_frame = null`） | 下次打开会重新创建并重新定位 |
| 随文档关闭 | `EditorForm.cs:1910-1911` `_palette.Close(); _palette = null;` | 换文档时关闭 |
| DPI / 跨屏 | **改前无处理** | 同上，由 WinForms 按建议矩形改写 |

调色板是「用户可能主动挪到副屏」的窗口，A 式（永远吸回编辑器右侧）在这里更明显不能接受，因此它的产品取向本来就是 B 式（只在首次打开定位）。

### 2.3 事件顺序（探针实测，决定性）

伪造 `WM_DPICHANGED`（96 → 144，建议矩形 `(1618,770) 804x508`）后的顺序：

```
ON-DPI #1 PRE        deviceDpi=144  Bounds={100,100,536,339}    ← 仍是旧值
EVENT DpiChanged     deviceDpi=144  Bounds={100,100,536,339}    ← 也还是旧值
ON-DPI #1 POST-BASE  deviceDpi=144  Bounds={1618,770,804,508}   ← base 之后才是新值
```

推论：**任何夹取都必须放在 `base.OnDpiChanged(e)` 之后**；放在 `base` 之前（或 `DpiChanged` 事件里）读到的是旧尺寸，算出来的目标会被随后的建议矩形覆盖 —— 改前的「修复前形态」探针正好复现了这一点（见 §3.1 的 A 组）。

## 3. 已验证事实 / 推断 / 待验证

### 3.1 已验证（探针实测，引用真实生产 DLL）

探针工程：`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\dpi-lifecycle\`（`dpi-lifecycle.csproj` + `Program.cs`，`net9.0-windows`、`UseWindowsForms`、`PerMonitorV2`；`<Reference>` 直接指向仓库编译产物 `ntl-mapedit.dll`，因此 B 组跑的是**本轮真实生产代码** `WindowPlacementClamp.ClampInto`）。原始输出：同目录 `probe-output.txt`。

| 场景 | 建议矩形 | 修复前（base 之前夹）最终结果 | 修复后（base 之后夹）最终结果 |
| --- | --- | --- | --- |
| P0 基线 | — | `deviceDpi=96 536x339 @(100,100)`，在内 | 同左 |
| P1 伪造 144 且建议矩形在工作区外 | `(1618,770) 804x508` | **`804x508 @(1618,770)`，`IsFullyInside=False`**（右 2422 > 1718、下 1278 > 870） | **`804x508 @(914,362)`，`IsFullyInside=True`** |
| P2 重复伪造 144、建议在区内 | `(120,120) 804x508` | `@(914,362)`，在内 | `@(914,362)`，在内（**不移动**，幂等） |
| P3 回到 96 | `(100,100) 536x339` | `@(100,100)`，在内 | `@(100,100)`，在内（**不移动**） |

修复前为什么失效，探针日志给出了确切原因：`ON-DPI #1` 的 pre-base 计算里 `Bounds` 还是 `{100,100,536,339}`（完全在区内）⇒ `want=(100,100)`，**什么都不做**；随后 `base` 把窗口搬到 `(1618,770)`，此后没有任何代码再夹。

同时验证的 WinForms 语义（与实现相关）：

1. `DpiChangedEventArgs` 公开 `DeviceDpiOld` / `DeviceDpiNew` / `SuggestedRectangle`。
2. `DpiChanged` 事件在 `base` 应用建议矩形**之前**触发，读到的是旧 `Bounds`。
3. 在 `base` 之后设置 `Location` 会被保留（P1 修复后 `@(914,362)` 站住了）。
4. `Screen.FromControl(this).WorkingArea` 在事件里可读；P2/P3 不越界时不移动，说明「只在越界时动手」不会造成吸附抖动。

### 3.2 推断（未实测，标注为推断）

- **跨屏迁移时会用哪块屏的工作区**：探针是单屏，`Screen.FromControl` 始终返回同一块屏，无法证明「窗口已经被搬到新显示器之后，事件里取到的是新显示器的工作区」。理论上 `base` 已应用建议矩形、窗口已落在新屏区域，应取到新屏；但**未实测**。
- 用户拖动窗口到另一块缩放不同的屏幕时，同样会走 `WM_DPICHANGED`（PerMonitorV2 的标准路径），缺陷与修复都适用；同样未实测。
- 高 DPI 下对话框内部布局（日志窗口 `ClientSize 520x300`、调色板 `760x640`）不受本轮改动影响；未做 125%/150% 真实观感验证。

### 3.3 待验证（本机无法做）

- 真实 125% / 150% 缩放；
- 真实双屏（不同 DPI）迁移；
- 打开窗口后改分辨率/任务栏位置导致**工作区变化但不触发 `OnDpiChanged`** 的情形 —— 本轮**没有**监听 `SystemEvents.DisplaySettingsChanged`，因此这类变化后窗口不会自动夹回（见 §6 剩余风险，属产品决策而非缺陷遗漏）。

## 4. 产品行为选择（不预设 A 或 B）

两种候选设计：

- **A：始终贴近编辑器随 DPI 重定位** —— 无论用户把窗口拖到哪里，每次 DPI 变化都重新按画布/编辑器锚点定位。
- **B：打开后自由移动，只在越界时调整** —— DPI 变化后保持用户当前摆放，仅当窗口越出工作区时拉回来。

**选择 B**，理由：

1. 两个窗口都允许用户自由拖动（日志窗口可拖到任意位置看历史、调色板常被挪到副屏）；A 会把它们拽回编辑器，属于**覆盖用户操作**。改前的 `OpenTilePalette` 已经明确「已开时不重算位置」，B 与之同向，不引入新的行为分支。
2. B 修的是**正确性**（越界 = 用户看不到/点不到窗口），不是审美；不越界时行为与改前**逐位相同**，回归面最小。
3. 首次打开仍各自沿用原有 A 式锚点（`FeedbackLogPlacement` / `TilePalettePlacement`），这部分**没有改动**：日志窗口每次打开都会重算（既有行为，本轮不动，登记为 §6 的剩余风险），调色板首次打开后不再重算（既有行为）。

明确未做（可选产品增强，属于另一个决策）：把「打开后工作区变化也重夹」做进去（需要新增 `SystemEvents.DisplaySettingsChanged` 订阅，涉及生命周期、去抖、递归，超出本轮最小修复）。

## 5. 是否改代码、实际 diff 与回滚

结论：**改**（缺陷可复现且成本极低），共 3 个生产文件 + 1 个测试文件。

| 文件 | 变更 | 说明 |
| --- | --- | --- |
| `mapedit/src/ntl-mapedit/WindowPlacementClamp.cs` | **新增 39 行** | `public static class WindowPlacementClamp`：`IsFullyInside(Rectangle bounds, Rectangle workingArea)`（`:23`）、`ClampInto(Rectangle bounds, Rectangle workingArea)`（`:30`）。只移动左上角、尺寸不变；已在区内原样返回；窗口大于工作区时退化为左上对齐 |
| `mapedit/src/ntl-mapedit/FeedbackBar.cs` | +14 行（320 → 334） | `FeedbackLogDialog` 新增 `protected override void OnDpiChanged(DpiChangedEventArgs e)`（`:327`）：`base.OnDpiChanged(e)` → `IsDisposed`/`IsHandleCreated` 守卫 → `ClampInto(Bounds, Screen.FromControl(this).WorkingArea)` → 仅当 `target.Location != Location` 时移动 |
| `mapedit/src/ntl-mapedit/TilePaletteDialog.cs` | +12 行（650 → 662） | 同样的 `OnDpiChanged`（`:647`），注释说明「调色板可能被用户挪到副屏，不能被强行吸回编辑器右侧」 |
| `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | +62 行 / 15 条断言 | `ui-feedback` 组内新增 `dpiplace:` 块（`MapeditSelfTest.cs:2415` 起） |

**为什么没有复用** `FeedbackLogPlacement` / `TilePalettePlacement`：这两个函数算的是「首次打开的理想锚点」—— 只要调用就会把窗口挪回锚点（`FeedbackLogPlacement` 在窗口超大时退化为左上、`TilePalettePlacement` 退化为右/下对齐）。语义是 A 式，与本节选择的 B 式相反；硬塞进去只能靠额外开关参数，反而更难读。因此新增一个只做「越界回收」的独立纯函数，两者互不调用、各自的退化策略保持不变。

**回滚**：单提交、无数据迁移、无配置变更 ⇒ `git revert <本次提交>` 即可完全回到 `127d9b9` 的行为；新增文件会一并回滚。`bin/ntl-gui.exe` 与正式发布目录本轮**未触碰**。
## 6. 测试结果、环境限制与剩余风险

### 6.1 本轮实跑结果（同一台机器、同一份 `chapter1_windows/data.win`）

| 检查 | 结果 |
| --- | --- |
| 保护边界 | 只改上述 4 个文件；`bin/ntl-gui.exe`（64,185,267 B / 2026-11-19 22:05:20）、存档、`dr.ini`、Mods、`mods.off/`、用户索引均未变 |
| `dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release` | exit 0，**0 错误**，16 警告（全部既有） |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | exit 0，**0 错误**，41 警告（全部既有，含 `gui/MainForm.cs:1233` 与 `:1406` 的 CS1998） |
| `--filter ui-feedback` | **96 PASS / 0 FAIL / 0 SKIP**（基线 81 + 新增 15） |
| `--filter roomrefs` | **133 PASS / 0 FAIL / 1 SKIP**，且组内 `dpiplace:` 计数 **0**（无组外泄漏） |
| 全量 | **921 PASS / 0 FAIL / 1 SKIP**（基线 906 + 15），唯一 SKIP 仍是 `roomref14 ch4: 数据里没有 room_dw_church_darkbell…` |
| `tools/verify-fast.ps1` | **3/3 PASS**，exit 0 |

执行方式（`DOTNET_ROOT` 与 dotnet 位置是本机的坑）：

```powershell
$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'
& 'C:\Users\doge_e\.dotnet\dotnet.exe' gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test `
  'C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\chapter1_windows\data.win' `
  '<隔离 workDir>' [--filter <组>]
```

**构建顺序的坑**：必须**先** build `ntl-mapedit.csproj` **再** build `Neutraled.Gui.csproj`，否则自测运行的是 `gui\bin\Release\net9.0-windows\ntl-mapedit.dll` 的旧副本，新增断言一条都不会执行（表现：`dpiplace:` 计数为 0、数字与基线一致）。

### 6.2 新增断言（`ui-feedback` 组，15 条）

已在区内原样返回 / 右越界左移 / 下越界上移 / 左+上越界拉回左上 / 窗口大于工作区退化为左上对齐 / 负坐标工作区（左侧副屏）夹取 / 负坐标工作区内不越界时不动 / 工作区变小后仍放得下不动 / 工作区变小后越界则夹回新边界 / 144DPI 建议矩形 804x569 越界夹回（探针实测场景）/ 夹取永不改变尺寸 / 夹取幂等 / 右+下贴合算完全在内 / 越界 1px 判为不在内 / 大于工作区判为不在内。

过程中修正过 2 条**自己写错的预期**（不是生产逻辑问题）：负坐标用例最初按「拉回工作区左上」预期，实际语义是「拉回右界」（窗口右缘 436 越过工作区右缘 0 ⇒ 左移到 -536）；工作区变小用例最初用了 `(300,200)` 这个**在新工作区里仍然放得下**的位置。修正后未放宽任何生产行为，只补了「放得下不动」一条正当断言。

### 6.3 环境限制与剩余风险

1. **未做真实高 DPI / 多屏验证**（本机 96 DPI 单屏）。探针只能证明「WinForms 如何应用建议矩形 + 我们的夹取在 base 之后有效」，不能证明真实迁移路径下 `Screen.FromControl` 取到的是新屏工作区（§3.2 推断）。
2. **工作区变化不触发夹取**：改分辨率、任务栏换边/改高、显示器拔插若不伴随 `WM_DPICHANGED`，两个窗口不会自动重夹。这是本轮**明确不做**的产品增强（§4 末段）。
3. **窗口大于新屏时退化为左上对齐**：此时窗口右下部分仍在屏外，但标题栏可见、可拖动 —— 与 `FeedbackLogPlacement` 的既有退化策略一致。
4. **`FeedbackLogDialog` 每次打开都覆盖用户摆放**：既有 A 式行为，本轮未改（改动会改变用户体验，属产品决策）。在本次修复下依然成立：打开 → 贴画布右下 → 用户拖动 → 再次打开 → 又贴回。
5. **`_feedbackLog` 无显式 Dispose**：仅作为 owned form 随主窗口销毁，字段不清空；属既有行为，未在本轮改动。

## 7. 下一项最值得投入的项目级改进

按「收益/风险」排序：

1. **给 `EditorForm` 增加工作区变化后的统一重夹**（`SystemEvents.DisplaySettingsChanged` / `UserPreferenceChanged`）：当前两个窗口只在 DPI 事件里夹取，改分辨率/任务栏的场景漏掉了。要点：必须去抖（显示器切换会连发多次）、必须防重入（设置 `Location` 可能触发 `LocationChanged`/`Resize`）、必须先判 `IsHandleCreated && Visible`，且要明确「是否打扰用户摆放」的产品口径 —— 建议沿用本轮 B 式（只夹越界）。
2. **收敛成窗口定位门面**：现在有 `FeedbackLogPlacement`、`TilePalettePlacement`、`WindowPlacementClamp` 三个纯函数，语义分为「首开理想锚点」与「越界回收」两类。可以合成一个 `WindowPlacement`（`AnchorForFirstShow(...)` / `ClampIfOutside(...)`），但**不建议**现在做：三处调用点尚未重复到需要抽象的程度，过早合并会把两种语义搅在一起（本轮已刻意不合并）。
3. **把「自测运行时读的是哪份 dll」做成显式校验**：本轮踩到「先 build GUI 导致自测跑旧 dll、新断言静默不执行」的坑（新增断言数为 0 却全部 PASS）。建议在 `mapedit-test` 启动时打印 `ntl-mapedit.dll` 的路径与 `LastWriteTime`，或在 `--filter` 输出里带上「本组断言条数」的期望值校验；这是**测试基础设施**的改进，收益面比继续搬 `EditorForm` 更大。
