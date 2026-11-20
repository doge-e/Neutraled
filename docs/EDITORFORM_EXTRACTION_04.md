# EditorForm 职责提取 04：操作记录窗口落点夹取

任务：审查 `OpenFeedbackLog` 的窗口位置计算（是否超出可用屏幕区域、DPI / 多屏边界是否一致、
边界条件是否难以测试），确认有明确收益后把位置夹取提取为无 UI 副作用的纯函数，并为其建立独立边界测试。
本文档只记录这一项，不改动其它职责。

## 1. 当前基线与 Git 状态

| 项 | 值 |
| --- | --- |
| 分支 | `main` |
| 起点 HEAD | `826b3e9`（`826b3e94e4baa9fa9927599abbec53f04d5f596e`） |
| 与远端差异 | `git rev-list --left-right --count origin/main...main` = `0  9`（本地领先 9，未推送） |
| remote | `git@github.com:doge-e/Neutraled.git` |
| 工作区 | 仅两个未跟踪用户文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json`（全程未读未改） |

改前基线（本轮开始前实测，不是沿用历史报告）：

- `mapedit-test --filter ui-feedback` = **48 PASS / 0 FAIL / 0 SKIP**
- `mapedit-test --filter roomrefs` = **133 PASS / 0 FAIL / 1 SKIP**（`roomref14 ch4: 数据里没有 room_dw_church_darkbell`）
- 全量 = **873 PASS / 0 FAIL / 1 SKIP**
- `dotnet build mapedit/src/ntl-mapedit -c Release` = 0 错误 / 16 警告（全部既有）
- `dotnet build gui/Neutraled.Gui.csproj -c Release` = 0 错误 / 41 警告（全部既有）
- `tools/verify-fast.ps1` = 3/3 PASS
- 自测分组总数 = 20（`--list-groups`，另有 `all`）

## 2. 原始定位算法与风险审计

### 2.1 原实现

`mapedit/src/ntl-mapedit/EditorForm.cs` 的 `OpenFeedbackLog()`（改前 `1151-1176`），
位置计算在改前 `1163-1167`（整体处于 try/catch 中）：

```csharp
var origin = _canvas.PointToScreen(new Point(0, 0));
var area = Screen.FromControl(this).WorkingArea;
int x = Math.Max(area.Left + 8, Math.Min(origin.X + _canvas.Width - _feedbackLog.Width - 16, area.Right - _feedbackLog.Width - 8));
int y = Math.Max(area.Top + 8, Math.Min(origin.Y + _canvas.Height - _feedbackLog.Height - 40, area.Bottom - _feedbackLog.Height - 8));
_feedbackLog.Location = new Point(x, y);
```

随后 `_feedbackLog.Show(this)` / `BringToFront()` / `Activate()`。

窗口体：`mapedit/src/ntl-mapedit/FeedbackBar.cs:237-320` 的 `FeedbackLogDialog`
（`internal sealed class`，`ClientSize = 520x300`、`StartPosition = FormStartPosition.Manual`、
默认可缩放边框，用户点关闭走 `e.Cancel = true; Hide()`，因此窗口实例在会话内复用）。
每次点击菜单都会重新执行这段计算，位置不缓存。

### 2.2 已验证事实

1. **用的是工作区而不是完整屏**：`Screen.FromControl(this).WorkingArea` 已排除任务栏，不会压在任务栏下。
2. **夹取公式正确**：`Max(lo, Min(candidate, hi))` 对四条边和四个角都成立；候选进了区间就原样保留，
   越界就夹到对应边界，且 X / Y 互不影响。
3. **窗口大于工作区时**：`hi < lo`，`Min` 取到 `hi`，再被 `Max` 抬到 `lo` ⇒ 退化为紧贴工作区左上角的
   `Margin` 内。此时只保证左上角可见，不保证右下角（物理上做不到）。行为确定、不抛异常。
4. **负坐标工作区**：公式只做加法和 `Math.Max/Min`，没有取绝对值、没有对 0 做假设，
   副屏在主屏左侧/上方（工作区 `Left < 0` 或 `Top < 0`）时同样正确。
5. **不是幂等函数**：把输出当作新的画布原点再算一次会继续向右下偏移。
   实测：`origin=(40,60)`、画布 `1800x900`、窗口 `536x339`、工作区 `0,0,1920,1040` ⇒ 输出 `(1288,581)`；
   以 `(1288,581)` 为原点再算 ⇒ `(1376,581)`。
   这不构成缺陷，因为每次打开都从 `_canvas.PointToScreen(0,0)` 重新取原点、不复用上次结果；
   但任何「移动窗口后按当前窗口位置重算」的改法都会踩这个坑，故记录为性质。
6. **内缩量不对称**：理想位置相对画布右/底再让进 `16` / `40`，夹取时距工作区边留 `8` / `8`。
   不对称是有意的（底部要给反馈贴条留位），不是笔误。
7. **两处魔数集合一致**：`RoomThumbSize` 之类的无关常量未参与；本函数只依赖 3 个距离常量。

### 2.3 推断

- **单位混用**：`mapedit/src/ntl-mapedit/ntl-mapedit.csproj:12` 设
  `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`，`Program.cs:200` 再显式
  `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)`。PerMonitorV2 下 `PointToScreen` 与
  `Screen.WorkingArea` 是**物理像素**，而 `Control.Size`（`_canvas.Size` / `_feedbackLog.Size`）是
  **逻辑像素（DIP）**。100% 缩放下两者相等，公式无感；缩放 > 100% 时把 DIP 尺寸当物理像素用，
  候选位置会偏小，最坏表现是窗口贴得比预期更靠左上（或在下边框按 DIP 偏小时略微越出工作区）。
  推断依据是 .NET WinForms 在 PerMonitorV2 下的既有行为，不是本项目代码逻辑。
- **跟随哪块屏**：`Screen.FromControl(this)` 取主窗体所在屏。画布跨屏时窗口会落在主窗体那块屏上，
  而不是画布面积占多数的屏。这属于设计选择，不算缺陷。

### 2.4 待验证（本机无法复现）

- 125% / 150% DPI 下窗口是否真的越出工作区右下角；本机 `SYSTEM_DPI=96`、单屏 `1718x918`、
  工作区 `1718x870`，不存在非 100% 场景，也没有第二块屏可用于负坐标实测。
- 画布跨屏时的落屏选择是否有用户可见的坏体验。

### 2.5 审计结论

除「单位混用」（待验证，且属于既有行为）外，原算法在四边、四角、大窗口、负坐标、异常尺寸上都是正确的，
不存在可复现的正确性缺陷。因此**本轮不改变定位行为**，只做提取 + 建测试。

## 3. 是否修改及决策依据

决定按任务阶段三第 3 条改：**提取能明确所有权、降低耦合、改善可测性**。

- 收益是真实的：这段逻辑原先只能靠人开窗口看，提取后可脱离 WinForms 断言 16 个边界；
  「窗口比工作区大时退化为左上」「负坐标副屏」这类场景在 UI 上极难手工构造（要改分辨率/摆双屏）。
- 代价极小：40 行纯函数，无新依赖、无新框架、不引入布局系统。
- 明确**不做**的两件事：
  - 不修单位混用：没有本机证据，改行为会引入无法验证的回归风险；按任务要求保持现有定位策略。
  - 不合并 `TilePaletteDialog` 的同类夹取（`EditorForm.cs:1733-1736`）：它跟随窗体右侧而非画布，
    语义不同，合并会扩大改动面。

## 4. 实际 diff

新增 `mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs`（40 行 / 2,007 B，UTF-8 无 BOM）：

```csharp
public static class FeedbackLogPlacement
{
    public const int Margin = 8;
    public const int RightInset = 16;
    public const int BottomInset = 40;

    public static Point Clamp(Point canvasOrigin, Size canvasSize, Size popupSize, Rectangle workingArea)
    {
        int x = Math.Max(workingArea.Left + Margin,
            Math.Min(canvasOrigin.X + canvasSize.Width - popupSize.Width - RightInset,
                     workingArea.Right - popupSize.Width - Margin));
        int y = Math.Max(workingArea.Top + Margin,
            Math.Min(canvasOrigin.Y + canvasSize.Height - popupSize.Height - BottomInset,
                     workingArea.Bottom - popupSize.Height - Margin));
        return new Point(x, y);
    }
}
```

调用点 `EditorForm.cs`（改前 5 行 → 改后 3 行，`git diff` 为 `-3/+1`）：

```csharp
var origin = _canvas.PointToScreen(new Point(0, 0));
var area = Screen.FromControl(this).WorkingArea;
_feedbackLog.Location = FeedbackLogPlacement.Clamp(origin, _canvas.Size, _feedbackLog.Size, area);
```

`_feedbackLog.Size` 与原来的 `_feedbackLog.Width` / `.Height` 同值（`Form.Width` 本就是含边框的窗口宽），
表达式逐项对应，无行为变化。

`MapeditSelfTest.cs` +114 行：在 `ui-feedback` 组内（`brushcache` 块之后、组闭合之前）新增 16 条
`placement:` 断言。覆盖：放得下不夹取、右越界（Y 不变）、下越界（X 不变）、画布在左上屏外、
画布比窗口小、负坐标副屏内跟随、负坐标右越界夹到负上界、与工作区等宽、窗口超大退左上、
只超宽仅 X 退化、只超高仅 Y 退化、同一输入重复调用一致、退化落点再夹一次不变、
零尺寸不崩溃、**与提取前内联公式逐位等价（8 组输入）**、**不变量（7 组输入都落在工作区留白内）**。

文件行数：`EditorForm.cs` 7,071 → **7,069** 行（364,276 → 364,043 B，净 −2 行）；
`MapeditSelfTest.cs` 3,413 → **3,527** 行；`FeedbackLogPlacement.cs` 40 行。

## 5. 测试结果和未覆盖风险

| 检查 | 改前基线 | 本轮结果 | 判定 |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 48 PASS / 0 FAIL / 0 SKIP | **64 PASS / 0 FAIL / 0 SKIP** | +16，与新增断言数一致 |
| `--filter roomrefs` | 133 PASS / 0 FAIL / 1 SKIP | **133 PASS / 0 FAIL / 1 SKIP**（`placement:` 计数 = 0） | 组外无泄漏 |
| 全量 | 873 PASS / 0 FAIL / 1 SKIP | **889 PASS / 0 FAIL / 1 SKIP** | +16；唯一 SKIP 仍是同一条 |
| mapedit Release build | 0 错误 / 16 警告 | **0 错误 / 16 警告** | 无新增警告 |
| GUI Release build | 0 错误 / 41 警告 | **0 错误 / 41 警告** | 无新增 |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS**（exit 0） | 通过 |

命令（全部在仓库根执行，`$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`）：

```
dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <游戏根>\chapter1_windows\data.win <临时 workDir> [--filter 组]
dotnet.exe build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release
dotnet.exe build gui/Neutraled.Gui.csproj -c Release
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```

统计校验：全量 889 = 基线 873 + 16，且 `roomrefs` 组内 `placement:` 计数为 0 ⇒ 16 条断言只在
`ui-feedback` 组执行一次，没有造成组外执行或统计失真。

未运行的项：无（任务要求的四项都跑了）。未做 UI 级自动化（任务禁止 GUI 自动化，且窗口定位需要真实窗口句柄）。

未覆盖风险：

1. **纯函数测试不验证取数**：`PointToScreen` / `Screen.FromControl` 的真实返回值没有自动化覆盖，
   因此 §2.3 的 DPI 单位混用与 §2.3 的「跟随窗体所在屏」仍只能靠人工看。这是本轮有意留下的边界。
2. **一次性失败记录（如实登记）**：初版两条断言预期写错并 FAIL——(a)「画布在左上屏外」取的画布仍足够大，
   候选点其实落在工作区内；(b)「放得下的落点再夹一次不变」与 §2.2 第 5 条的不幂等性质冲突。
   两条都改为符合真实语义的断言（候选确实越界、同一输入重复调用一致），**没有放宽任何生产行为**，
   也没有删除覆盖点。
3. 测试里的窗口尺寸 `536x339` 是按 `ClientSize 520x300` + 边框/标题栏取的量级值，不是实测常量；
   断言只依赖相对关系，不依赖该绝对值。

## 6. 新增抽象的维护收益与成本

收益：

- 边界从「只能开窗口看」变成 16 条自动断言，其中 8 组是与旧内联公式的**逐位等价**比对，
  这使「提取没有改变行为」成为可回归的事实而不是口头保证。
- 三个魔数有了名字（`Margin` / `RightInset` / `BottomInset`），调用点一行可读。
- 将来若确认 DPI 单位问题，只需改这一个函数和一处调用，不需要再读 `OpenFeedbackLog` 的控制流
  （那里还有 `Show` / `BringToFront` / `Activate` 的时序问题）。

成本：

- 多一个 `public` 类型和 40 行文件；命名空间内同类小工具型静态类增多（目前 1 个，尚不构成重复）。
- 「调用方必须传入同一单位」这条约定只能靠 XML 注释和本文档表达，类型系统无法强制；
  若将来有人用 DIP 尺寸调用、又用物理工作区传入，仍会得到错误结果。
- 提取把「候选位置」与「夹取」绑死在一个函数里；若以后要单独测「理想位置」需再拆一层（目前无此需求）。

## 7. 下一项值得做的产品 Bug 或可靠性改进

1. **（首推）验证并修 DPI 单位混用**：`OpenFeedbackLog` 里 `PointToScreen`（物理）与
   `Control.Size`（DIP）混用，在 125%/150% 下可能让窗口贴得偏左上甚至越出工作区右下角。
   验证方法：临时在两处打印 `_canvas.PointToScreen(Point.Empty)`、`_canvas.Size`、`_feedbackLog.Size`、
   `area`、`Screen.PrimaryScreen.BitsPerPixel`、`DeviceDpi`；在一台 125% DPI 机器上打开操作记录，
   比对 `area.Right - x` 与计划留白 `8`。若确认，修法是先把尺寸换算到物理像素
   （`* DeviceDpi / 96`）再调用 `Clamp`，或在函数内显式收一个 `dpiScale` 参数。
2. **`TilePaletteDialog` 同源定位**（`EditorForm.cs:1733-1736`）：同样用 `Screen.FromControl` +
   窗体右侧 + 夹取，且带一个「右侧放不下就翻到左侧」的分支，该分支目前没有任何断言。
   若要继续治理定位，应先给它补边界测试再决定是否复用 `FeedbackLogPlacement`（语义不同，不能直接套用）。
3. **任务 05 的 `DropObjectThumbs` 仍无自动化测试**：`EditorForm` 不能在无消息循环下构造，
   该泄漏修复只靠「单一入口 + 两处调用点」的结构约束。要把这类资源生命周期纳入回归，
   需要先把缩略图缓存改成可注入接口（成本明显高于收益，建议排在 DPI 问题之后）。

## 附：保护边界核对（本轮结束前实查）

- `bin/ntl-gui.exe`：64,185,267 B，2026-11-19 22:05:20 —— **未覆盖**。
- 存档 `C:\Users\doge_e\AppData\Local\DELTARUNE\filech*`：mtime 全为本轮之前的旧值，未被改写。
- `dr.ini`：2026-09-13 —— 未改写。
- 用户未跟踪文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json`：只出现在 `git status`，
  未读取、未修改、未提交。
- 未推送、未打 tag、未执行正式发布。

## 勘误（2026-11-20，任务 07 实测推翻 §2.3 / §2.4 的 DPI 推断）

本节更正上文 §2.3「推断」与 §2.4「待验证」中关于「`PointToScreen` 是物理像素、`Control.Size` 是逻辑（DIP）
像素，二者单位不一致」的判断。任务 07 用隔离的 PerMonitorV2 探针实测（`out\Neutraled2\dpi-probe\`，
P/Invoke 并排比对 WinForms 属性与 Win32 原始值）得到：

- `Control.Size` **恒等于** `GetWindowRect` 的宽高（真实 96 DPI 与伪造 `WM_DPICHANGED` 的 144 DPI 两种状态下均成立）；
- `Control.PointToScreen` **恒等于** `ClientToScreen`；
- `Screen.WorkingArea` / `Bounds` 与 `SystemInformation.WorkingArea` / `SM_CXSCREEN` 一致。

⇒ `origin`、`_canvas.Size`、`_feedbackLog.Size`、`area` 四者**同为物理像素**，原定位公式不存在单位混用，
**不需要**按 `DeviceDpi/96` 换算（插入换算反而会缩小结果）。§7 第 1 条因此作废；`TilePaletteDialog`
（§7 第 2 条）同理不受影响。

证据、验证边界（真实 125%/150% 与真实跨屏迁移**未验证**）与最低成本后续方案见
`docs/FEEDBACK_LOG_DPI_REVIEW.md`；`FeedbackLogPlacement.cs` 的单位注释已同步更正。
本轮未改任何定位行为，`ui-feedback` 64 PASS、全量 889 PASS / 1 SKIP 与本文档基线逐项一致。

