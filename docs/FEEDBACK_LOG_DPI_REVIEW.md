# 反馈日志窗口高 DPI 坐标一致性验证

任务：验证 `OpenFeedbackLog()` 在 PerMonitorV2 下是否混用坐标单位，导致「操作记录」窗口在
125% / 150% 缩放时定位不准或越出工作区；有证据就最小修复，没证据就保留行为并写清验证边界。

**结论（先说结果）**：在当前配置下 **不存在坐标单位混用**——`Control.Size`、`PointToScreen`、
`Screen.WorkingArea` 实测同为物理像素。任务 06 文档里登记的「DPI 单位混用」是**推断，已被本轮实测推翻**。
因此**不修改生产定位行为**，只修正注释与历史文档中的错误结论。

## 1. 当前基线与 Git 状态

| 项 | 值 |
| --- | --- |
| 分支 | `main` |
| 起点 HEAD | `641784b`（`641784bd19c56ab01bb7d7077c1081eb2c953902`，任务 06 的提交） |
| 与远端差异 | `git rev-list --left-right --count origin/main...main` = `0  10`（本地领先 10，未推送） |
| remote | `git@github.com:doge-e/Neutraled.git` |
| 工作区 | 仅两个未跟踪用户文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json`（未读未改未提交） |

相关配置（实查）：

- `mapedit/src/ntl-mapedit/ntl-mapedit.csproj:5` `<TargetFramework>net9.0-windows</TargetFramework>`、
  `:12` `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`
- `mapedit/src/ntl-mapedit/Program.cs:200` `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);`
  （程序自己在 `Main` 里再设一次，与 csproj 一致）
- `gui/Neutraled.Gui.csproj:19` `<ApplicationHighDpiMode>SystemAware</ApplicationHighDpiMode>`
  （GUI 宿主是 SystemAware；MER 是它 `Process.Start` 出来的独立进程，按自己的清单走 PerMonitorV2）
- 运行时：`.NET SDK 9.0.320`、`Microsoft.WindowsDesktop.App 9.0.22`
- 本机：`GetDpiForSystem` = **96**、单显示器 `1718x918`、工作区 `1718x870`

## 2. API 坐标单位的证据与来源

### 2.1 证据来源与优先级

任务要求三个证据层级。本轮实际用到：

1. **项目运行时观测（优先级 1，决定性）**：在隔离目录写了一个 PerMonitorV2 的 WinForms 探针
   （`out\Neutraled2\dpi-probe\probe.csproj` + `Program.cs` / `Program2.cs`，源码见 §7 附录），
   用 P/Invoke 把 WinForms 属性与 Win32 原始值并排打印，逐项比对。
2. 官方文档（优先级 2）：本地没有与 9.0.22 对应的 WinForms 源码包，未纳入；实测已能判定单位，
   不再用文档描述替代观测。
3. 代码推导（优先级 3）：只用来解释观测，不作为结论依据。

### 2.2 实测数据（PerMonitorV2 进程，状态 A：真实 96 DPI）

```
GetDpiForSystem=96  SM_CXSCREEN=1718x918  SystemInformation.WorkingArea={X=0,Y=0,Width=1718,Height=870}

deviceDpi=96
canvas.Size=884x561        canvas.PointToScreen=(108,131)   ClientToScreen=(108,131)
popup.Size=536x339         popup.ClientSize=520x300
popup.Location=(0,0)       GetWindowRect=536x339@0,0        GetClientRect=520x300
Screen.WorkingArea={0,0,1718,870}   Screen.Bounds={0,0,1718,918}
```

三个直接可判读的事实：

- `popup.Size` = `536x339` **等于** `GetWindowRect` 的宽高；`popup.ClientSize` = `520x300` **等于**
  `GetClientRect`。`GetWindowRect`/`GetClientRect` 是 Win32 API，返回的一律是**物理像素**。
- `canvas.PointToScreen(0,0)` = `(108,131)` **等于** `ClientToScreen` 的结果。而主窗体 `Location=(100,100)`、
  客户区左上角相对窗口的偏移是 `(8,31)`（左边框 8、标题栏+上边框 31）⇒ `100+8=108`、`100+31=131`，
  说明 `Location`、`Size`、`PointToScreen` 在同一个物理像素空间里自洽。
- `Screen.WorkingArea` = `{0,0,1718,870}`，`Screen.Bounds` = `{0,0,1718,918}` = `SM_CXSCREEN/SM_CYSCREEN`，
  `SystemInformation.WorkingArea` 同值 ⇒ 工作区也是物理像素，且已经扣掉任务栏（918−870=48）。

### 2.3 迁移到 144 DPI 的状态（伪造 WM_DPICHANGED，状态 B）

为了在没有 125%/150% 显示器的情况下观察 `DeviceDpi` 变化后的属性行为，探针向窗口发送
`WM_DPICHANGED`（`0x02E0`，wParam 高/低字都是 144，lParam 给一个 1.5 倍的推荐 RECT）：

```
deviceDpi=144
canvas.Size=788x469        canvas.PointToScreen=(8,31)      ClientToScreen=(8,31)
popup.Size=804x508         GetWindowRect=804x508@0,0
popup.PointToScreen=(8,31) ClientToScreen=(8,31)
Screen.WorkingArea={0,0,1718,870}   （系统真实 DPI 仍是 96，故工作区不变）
```

`DeviceDpi` 确实变成 144，而 **`Size` 仍严格等于 `GetWindowRect`**（804x508 就是探针给 OS 的推荐矩形），
`PointToScreen` 仍严格等于 `ClientToScreen`。即：`Size` 属性不含任何 `DeviceDpi/96` 的乘除。

第二个探针进一步区分「属性单位」与「WinForms 自动缩放」：

```
A0 96 DPI 设计值 520x300      : Size=536x339  ClientSize=520x300  GetClientRect=520x300
A1 伪造 144 后                : Size=804x508  ClientSize=788x469  GetClientRect=788x469
A2 在 DeviceDpi=144 下重设     ClientSize=520x300 : Size=542x356  ClientSize=520x300  GetClientRect=526x317
A3 显式 popup.Scale(1.5)      : Size=811x532  (= GetWindowRect)
```

- A2 说明 `Size` 依旧由窗口矩形决定（542x356 = GetWindowRect），设置 `ClientSize` 时 Form 会按
  `DeviceDpi` 反推非客户区大小，这是「客户区↔窗口矩形」的换算，不是「DIP↔物理像素」的换算。
- A2 里 `GetClientRect(526x317) ≠ ClientSize(520x300)` 是**伪造环境的伪影**：WinForms 按 144 DPI 假设边框
  更粗，而系统实际按 96 DPI 绘制边框，两边对不上。真实 DPI 变化时两者一致。这条恰好说明
  「伪造 WM_DPICHANGED 不能替代真实高 DPI 验证」，见 §3。
- A3 说明尺寸放大是显式 `Scale()` 行为（WinForms 自动缩放走同一路径），不是属性读写的单位转换。

### 2.4 单位判定

| 量 | 实测等于 | 单位 |
| --- | --- | --- |
| `Control.Size` / `Form.Size` | `GetWindowRect` 宽高 | 物理像素（含边框） |
| `Control.ClientSize` | `GetClientRect` 宽高（真实 DPI 下） | 物理像素（客户区） |
| `Control.Location` | `GetWindowRect.left/top` | 物理像素（窗口外框左上角） |
| `Control.PointToScreen` | `ClientToScreen` | 物理像素（屏幕坐标） |
| `Screen.WorkingArea` / `Bounds` | `SystemInformation.WorkingArea` / `SM_CXSCREEN` | 物理像素 |

因此 `OpenFeedbackLog` 里的 `PointToScreen`（画布原点）、`_canvas.Size`、`_feedbackLog.Size`、
`Screen.WorkingArea` **在同一坐标空间**，原公式没有单位混用。

## 3. 已复现与未复现的场景

### 3.1 已复现（本机可做的）

| 场景 | 结果 |
| --- | --- |
| PerMonitorV2 进程 96 DPI 下的属性↔Win32 一致性 | ✅ `Size`=`GetWindowRect`、`PointToScreen`=`ClientToScreen`、`WorkingArea`=`SystemInformation` |
| `DeviceDpi` 变为 144 后属性是否引入 DIP 换算 | ✅ 无换算，`Size` 仍=`GetWindowRect` |
| 边框/标题栏关系（`ClientSize 520x300` → `Size 536x339`） | ✅ 差 16×39，即左右边框各 8、标题栏+下边框 39；定位用 `Size`（外框），留白按外框算，与设计一致 |
| 工作区已扣任务栏 | ✅ 918−870=48 |
| 负坐标工作区下的公式行为 | ✅ 任务 06 的纯函数断言已覆盖（`placement:` 含负坐标副屏用例） |
| 窗口大于工作区退化 | ✅ 任务 06 断言覆盖 |

### 3.2 未复现（本机条件不足，明确标注为未验证）

| 场景 | 为什么没做 | 结论状态 |
| --- | --- | --- |
| 真实 125% / 150% 显示器上的定位 | 本机 `GetDpiForSystem=96`、单屏，改缩放需要注销/重启且会改变用户桌面 | **未验证**（伪造 DPI 只能证明单位恒等式，不能替代） |
| 真实跨屏迁移（100%→150%）时 `DeviceDpi` 与布局尺寸变化 | 只有一块屏，无法真实迁移 | **未验证**（推断：OS 给推荐 RECT，WinForms 应用后 `Size` 是新物理尺寸） |
| WinForms 自动缩放把设计值 520×300 放大到 780×450 的过程 | 伪造消息不触发真实的「设计值重缩放」 | **未验证**（与定位无关：定位读的是运行时 `Size`） |

## 4. 是否修改生产代码及决策理由

**不修改定位行为。** 依据：§2 的单位判定表明公式的四个输入（`origin`、`canvasSize`、`popupSize`、
`workingArea`）同在物理像素空间，任务 06 里「`PointToScreen` 物理 vs `Control.Size` DIP」的推断不成立。
在 125% 下，物理像素尺寸本身按 DPI 放大（窗口 536→804），公式的加减与夹取随比例成立，
不需要、也不应该插入 `DeviceDpi/96` 换算（那样反而会缩小结果）。

因此本轮只做两处**非行为**修改：

1. `mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs` 的 XML 注释：把「非 100% DPI 下不一致的风险」
   改为实测结论（三者同为物理像素），并指向本文档。**零代码行为变化**。
2. `docs/EDITORFORM_EXTRACTION_04.md` 末尾加一节勘误，标明 §2.3/§2.4 的 DPI 推断已被本轮推翻，
   避免历史文档继续误导。

按任务阶段三「若无法确认缺陷」分支：不新增 DPI 换算测试——换算规则既无必要也无依据，
用纯函数测试去「验证」WinForms 坐标语义会制造虚假信心。

## 5. 实际 diff 与测试结果

### 5.1 diff

```
 mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs   | 5 +++--   （仅注释）
 docs/EDITORFORM_EXTRACTION_04.md                  | +勘误节
 docs/FEEDBACK_LOG_DPI_REVIEW.md                   | 新增（本文）
```

`FeedbackLogPlacement.cs` 注释改后（`Clamp` 实现与所有常量未动）：

```csharp
/// 单位：调用方必须传入同一单位。当前调用点传 <c>PointToScreen</c>、<c>Control.Size</c> 与
/// <c>Screen.WorkingArea</c>；实测（本机 96 DPI 与伪造 WM_DPICHANGED 的 144 DPI 两种状态下）
/// <c>Control.Size</c> 恒等于 <c>GetWindowRect</c>、<c>PointToScreen</c> 恒等于 <c>ClientToScreen</c>，
/// 三者同为物理像素，不存在 DPI 下的单位混用。证据与验证边界见 docs/FEEDBACK_LOG_DPI_REVIEW.md。
```

### 5.2 测试结果（改后实测，与任务 06 提交 `641784b` 的基线逐项对比）

| 检查 | 任务 06 基线 | 本轮 | 判定 |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 64 PASS / 0 FAIL / 0 SKIP | **64 PASS / 0 FAIL / 0 SKIP** | 不变（无行为变化） |
| 全量 | 889 PASS / 0 FAIL / 1 SKIP | **889 PASS / 0 FAIL / 1 SKIP** | 不变；唯一 SKIP 仍是 `roomref14 ch4` |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 错误 / 16 警告 | **0 错误 / 16 警告** | 不变 |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 错误 / 41 警告 | **0 错误 / 41 警告** | 不变 |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS**（exit 0） | 不变 |

命令（仓库根，`$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`）：

```
C:\Users\doge_e\.dotnet\dotnet.exe build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe build gui/Neutraled.Gui.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <游戏根>\chapter1_windows\data.win <临时 workDir> [--filter ui-feedback]
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```

探针（`out\Neutraled2\dpi-probe\`，不进仓库）：

```
C:\Users\doge_e\.dotnet\dotnet.exe build probe.csproj  -c Release && .\bin\Release\net9.0-windows\dpi-probe.exe
C:\Users\doge_e\.dotnet\dotnet.exe build probe2.csproj -c Release && .\bin2\Release\net9.0-windows\dpi-probe2.exe
```

## 6. 剩余风险和后续建议

### 6.1 剩余风险

1. **真实高 DPI 未运行时验证**（本机限制）。理论上公式在物理像素下按比例成立，但没有实测数据点。
   这是唯一实质缺口。
2. **窗口已显示后被拖到另一块不同缩放的屏**：PerMonitorV2 下 OS 会发 `WM_DPICHANGED`、WinForms 会
   调整窗口尺寸，但 `OpenFeedbackLog` 只在点击菜单时算一次位置，不会重新夹取 ⇒ 理论上可能在新 DPI
   下越出工作区右下角。这与单位混用无关，是「已定位窗口不重算」的既有行为，本轮不修。
3. **画布跨屏时取屏选择**：`Screen.FromControl(this)` 取主窗体所在屏。若画布横跨两块屏，窗口落在
   主窗体那块屏上而不是画布面积占多数的屏。既有设计选择，非缺陷。
4. 定位用 `Size`（含边框）而非 `ClientSize`，留白 8/8 是按窗口外框算的；若将来视觉要求改成按客户区
   留白，需要重算，属设计变更。

### 6.2 最低成本的后续验证方案（推荐）

1. 找一台缩放 125% 或 150% 的 Windows（单屏即可），把 `out\Neutraled2\dpi-probe` 整个目录拷过去，
   跑 `dpi-probe.exe`，记录 5 个字段：`deviceDpi`、`canvas.Size`、`popup.Size`、
   `Screen.WorkingArea`、`GetWindowRect`。判定标准：`Size == GetWindowRect` 且 `PointToScreen == ClientToScreen`。
2. 在同一台机器上打开 MER → 菜单「操作记录」，目测窗口右下角是否距离工作区右侧/底部约 8px
   （若按 8/8 留白正常贴边，说明定位正确；若明显越界或贴得离边缘很远，说明有新的问题）。
3. 若第 2 步发现问题，再在 `OpenFeedbackLog` 临时打印 `origin`、`_canvas.Size`、`_feedbackLog.Size`、`area`，
   与探针输出比对；不建议在无观测数据前改公式。

### 6.3 建议的后续工作（按价值排序）

1. **（若用户有高 DPI 机器）执行 §6.2**：这是把「未验证」变成「已验证」的唯一低成本路径。
2. **`FeedbackLogDialog` 处理 `OnDpiChanged` 重新夹取**（风险 6.1-2）：属新行为，需要产品确认是否要
   「窗口跟着 DPI 变化重新贴边」。实现点单一（`FeedbackBar.cs` 的 `FeedbackLogDialog`），但会牵动
   `OpenFeedbackLog` 的定位入口，建议先有真实高 DPI 观测再决定。
3. `TilePaletteDialog` 定位（`EditorForm.cs:1733-1736`）的「右侧放不下翻左侧」分支补断言
   （任务 06 已提），与 DPI 无关，属测试盲区。

## 7. 附录：探针源码要点

完整工程在 `out\Neutraled2\dpi-probe\`（`probe.csproj` / `Program.cs` / `probe2.csproj` / `Program2.cs`），
关键点：

- csproj 与 MER 同配置：`net9.0-windows` + `UseWindowsForms` + `ApplicationHighDpiMode=PerMonitorV2`，
  `Main` 里再 `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)`，保证探针与 MER 同处一个 DPI 上下文。
- 用 P/Invoke 并排打印 WinForms 属性与 Win32 原始值：

```csharp
GetWindowRect(popup.Handle, out var wr);      // 物理像素窗口矩形
GetClientRect(popup.Handle, out var cr);      // 物理像素客户区
var p = new Point(0, 0);
ClientToScreen(canvas.Handle, ref p);         // 物理像素屏幕坐标
var p2s = canvas.PointToScreen(Point.Empty);  // 与上一行比对
uint dpi = GetDpiForWindow(form.Handle);
```

- 伪造 DPI 迁移：`SendMessage(hwnd, WM_DPICHANGED=0x02E0, (IntPtr)((144u<<16)|144u), ref rect)`，
  `rect` 为当前 `GetWindowRect` 的 1.5 倍。**这只改变 WinForms 的 `DeviceDpi` 认知，不改变系统实际 DPI**，
  因此只能用来判定「属性是否含 DIP 换算」，不能用来验证真实高 DPI 的显示效果。

## 附：保护边界核对（本轮结束前实查）

- `bin/ntl-gui.exe` 未覆盖（64,185,267 B，2026-11-19 22:05:20）。
- 存档 `C:\Users\doge_e\AppData\Local\DELTARUNE\filech*` mtime 全为旧值；`dr.ini` 未改写。
- 用户未跟踪文件 `docs/REVIEW_BUNDLE_CACHE_FP.md`、`index/entities.json` 未读未改未提交。
- 探针写在 `out\Neutraled2\dpi-probe\`，不进仓库、不改系统 DPI 设置、不弹 UAC。
- 未推送、未打 tag、未执行正式发布。
