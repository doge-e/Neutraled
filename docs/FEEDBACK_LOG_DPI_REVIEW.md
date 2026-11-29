# Feedback Log Window High-DPI Coordinate Consistency Verification

Task: verify whether `OpenFeedbackLog()` mixes coordinate units under PerMonitorV2, causing the Operation Log window to be positioned inaccurately or to extend beyond the work area at 125% / 150% scaling; where there is evidence, apply a minimal fix; where there is none, keep the behavior and document the verification boundary clearly.

**Conclusion (result first)**: under the current configuration there is **no mixing of coordinate units** — `Control.Size`, `PointToScreen` and `Screen.WorkingArea` were measured to all be in physical pixels. The "DPI unit mixing" recorded in the task 06 document was an **inference, and it has been refuted by this round's measurements**. Therefore the **production positioning behavior is not modified**; only erroneous conclusions in comments and historical documents are corrected.

## 1. Current Baseline and Git State

| Item | Value |
| --- | --- |
| Branch | `main` |
| Starting HEAD | `641784b` (`641784bd19c56ab01bb7d7077c1081eb2c953902`, the task 06 commit) |
| Difference from remote | `git rev-list --left-right --count origin/main...main` = `0  10` (local is 10 ahead, not pushed) |
| remote | `git@github.com:doge-e/Neutraled.git` |
| Working tree | Only two untracked user files `docs/REVIEW_BUNDLE_CACHE_FP.md` and `index/entities.json` (not read, not modified, not committed) |

Relevant configuration (actually checked):

- `mapedit/src/ntl-mapedit/ntl-mapedit.csproj:5` `<TargetFramework>net9.0-windows</TargetFramework>`,
  `:12` `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`
- `mapedit/src/ntl-mapedit/Program.cs:200` `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);`
  (the program sets it again itself in `Main`, consistent with the csproj)
- `gui/Neutraled.Gui.csproj:19` `<ApplicationHighDpiMode>SystemAware</ApplicationHighDpiMode>`
  (the GUI host is SystemAware; MER is a separate process started by it via `Process.Start` and follows its own manifest as PerMonitorV2)
- Runtime: `.NET SDK 9.0.320`, `Microsoft.WindowsDesktop.App 9.0.22`
- This machine: `GetDpiForSystem` = **96**, single monitor `1718x918`, work area `1718x870`

## 2. Evidence for the API Coordinate Units and Its Sources

### 2.1 Evidence Sources and Priority

The task required three evidence tiers. What was actually used this round:

1. **Project runtime observation (priority 1, decisive)**: a PerMonitorV2 WinForms probe was written in an isolated directory
   (`out\Neutraled2\dpi-probe\probe.csproj` + `Program.cs` / `Program2.cs`, source in the §7 appendix);
   P/Invoke was used to print WinForms properties side by side with raw Win32 values and compare them item by item.
2. Official documentation (priority 2): no local WinForms source package matching 9.0.22 was available, so it was not used; the measurements
   were already sufficient to determine the units, and documentation descriptions were no longer used as a substitute for observation.
3. Code derivation (priority 3): used only to explain the measurements, never as a basis for conclusions.

### 2.2 Measured Data (PerMonitorV2 Process, State A: real 96 DPI)

```
GetDpiForSystem=96  SM_CXSCREEN=1718x918  SystemInformation.WorkingArea={X=0,Y=0,Width=1718,Height=870}

deviceDpi=96
canvas.Size=884x561        canvas.PointToScreen=(108,131)   ClientToScreen=(108,131)
popup.Size=536x339         popup.ClientSize=520x300
popup.Location=(0,0)       GetWindowRect=536x339@0,0        GetClientRect=520x300
Screen.WorkingArea={0,0,1718,870}   Screen.Bounds={0,0,1718,918}
```

Three facts that can be read off directly:

- `popup.Size` = `536x339` **equals** the width and height from `GetWindowRect`; `popup.ClientSize` = `520x300` **equals**
  `GetClientRect`. `GetWindowRect`/`GetClientRect` are Win32 APIs and always return **physical pixels**.
- `canvas.PointToScreen(0,0)` = `(108,131)` **equals** the result of `ClientToScreen`. The main form has `Location=(100,100)` and
  the client-area top-left offset relative to the window is `(8,31)` (left border 8, title bar + top border 31) ⇒ `100+8=108`, `100+31=131`,
  which shows that `Location`, `Size` and `PointToScreen` are self-consistent within the same physical-pixel space.
- `Screen.WorkingArea` = `{0,0,1718,870}`, `Screen.Bounds` = `{0,0,1718,918}` = `SM_CXSCREEN/SM_CYSCREEN`,
  and `SystemInformation.WorkingArea` has the same value ⇒ the work area is also in physical pixels and already excludes the taskbar (918−870=48).

### 2.3 State After Migrating to 144 DPI (forged WM_DPICHANGED, state B)

To observe property behavior after `DeviceDpi` changes without a 125%/150% monitor, the probe sent
`WM_DPICHANGED` to the window (`0x02E0`, both the high and low words of wParam 144, lParam a recommended RECT scaled by 1.5):

```
deviceDpi=144
canvas.Size=788x469        canvas.PointToScreen=(8,31)      ClientToScreen=(8,31)
popup.Size=804x508         GetWindowRect=804x508@0,0
popup.PointToScreen=(8,31) ClientToScreen=(8,31)
Screen.WorkingArea={0,0,1718,870}   (the real system DPI is still 96, so the work area is unchanged)
```

`DeviceDpi` did become 144, yet **`Size` still exactly equals `GetWindowRect`** (804x508 is exactly the recommended rectangle the probe gave the OS),
and `PointToScreen` still exactly equals `ClientToScreen`. That is: the `Size` property contains no multiplication or division by `DeviceDpi/96` whatsoever.

A second probe further distinguishes "property units" from "WinForms automatic scaling":

```
A0 96 DPI design value 520x300 : Size=536x339  ClientSize=520x300  GetClientRect=520x300
A1 after forging 144            : Size=804x508  ClientSize=788x469  GetClientRect=788x469
A2 reset at DeviceDpi=144       ClientSize=520x300 : Size=542x356  ClientSize=520x300  GetClientRect=526x317
A3 explicit popup.Scale(1.5)    : Size=811x532  (= GetWindowRect)
```

- A2 shows that `Size` is still determined by the window rectangle (542x356 = GetWindowRect); when `ClientSize` is set, Form
  derives the non-client area size from `DeviceDpi`. This is a "client area↔window rectangle" conversion, not a "DIP↔physical pixel" conversion.
- In A2, `GetClientRect(526x317) ≠ ClientSize(520x300)` is an **artifact of the forged environment**: WinForms assumes thicker borders
  at 144 DPI, while the system actually draws borders at 96 DPI, so the two sides disagree. With a real DPI change they match. This is exactly
  why "forging WM_DPICHANGED cannot replace real high-DPI verification", see §3.
- A3 shows that the size enlargement is an explicit `Scale()` behavior (WinForms automatic scaling goes through the same path), not a unit conversion in property reads/writes.

### 2.4 Unit Determination

| Quantity | Measured equal to | Unit |
| --- | --- | --- |
| `Control.Size` / `Form.Size` | width and height from `GetWindowRect` | Physical pixels (including border) |
| `Control.ClientSize` | width and height from `GetClientRect` (at real DPI) | Physical pixels (client area) |
| `Control.Location` | `GetWindowRect.left/top` | Physical pixels (top-left of the window outer frame) |
| `Control.PointToScreen` | `ClientToScreen` | Physical pixels (screen coordinates) |
| `Screen.WorkingArea` / `Bounds` | `SystemInformation.WorkingArea` / `SM_CXSCREEN` | Physical pixels |

Therefore `PointToScreen` (canvas origin), `_canvas.Size`, `_feedbackLog.Size` and
`Screen.WorkingArea` in `OpenFeedbackLog` are **in the same coordinate space**, and the original formula has no unit mixing.

## 3. Scenarios Reproduced and Not Reproduced

### 3.1 Reproduced (what this machine can do)

| Scenario | Result |
| --- | --- |
| Property↔Win32 consistency for a PerMonitorV2 process at 96 DPI | ✅ `Size`=`GetWindowRect`, `PointToScreen`=`ClientToScreen`, `WorkingArea`=`SystemInformation` |
| Whether properties introduce DIP conversion after `DeviceDpi` becomes 144 | ✅ No conversion, `Size` still =`GetWindowRect` |
| Border/title-bar relationship (`ClientSize 520x300` → `Size 536x339`) | ✅ Difference of 16×39, i.e. 8 px each for the left and right borders and 39 px for the title bar + bottom border; positioning uses `Size` (outer frame), and the margin is computed from the outer frame, consistent with the design |
| Work area already excludes the taskbar | ✅ 918−870=48 |
| Formula behavior under a work area with negative coordinates | ✅ Already covered by the pure-function assertions from task 06 (`placement:` includes a secondary-screen case with negative coordinates) |
| Degenerate case where the window is larger than the work area | ✅ Covered by the task 06 assertions |

### 3.2 Not Reproduced (insufficient conditions on this machine; explicitly marked as unverified)

| Scenario | Why it was not done | Conclusion status |
| --- | --- | --- |
| Positioning on a real 125% / 150% display | This machine has `GetDpiForSystem=96` and a single screen; changing the scaling requires sign-out/restart and would change the user's desktop | **Not verified** (forged DPI can only prove the unit identities, and cannot be a substitute) |
| `DeviceDpi` and layout-size changes during real cross-screen migration (100%→150%) | Only one screen, so real migration is impossible | **Not verified** (inference: the OS supplies the recommended RECT, and after WinForms applies it, `Size` is the new physical size) |
| The process by which WinForms automatic scaling enlarges the design value 520×300 to 780×450 | Forged messages do not trigger the real "design-value rescaling" | **Not verified** (unrelated to positioning: positioning reads the runtime `Size`) |

## 4. Whether Production Code Was Modified and the Rationale

**The positioning behavior is not modified.** Basis: the unit determination in §2 shows that the four inputs to the formula (`origin`, `canvasSize`, `popupSize`,
`workingArea`) are all in the physical-pixel space, so the task 06 inference that "`PointToScreen` is physical while `Control.Size` is in DIP" does not hold.
At 125%, the physical pixel sizes themselves scale with DPI (window 536→804), and the addition/subtraction and clamping in the formula hold proportionally;
a `DeviceDpi/96` conversion is neither needed nor appropriate (it would actually shrink the result).

This round therefore makes only two **non-behavioral** changes:

1. The XML comment in `mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs`: replaced "risk of inconsistency at non-100% DPI"
   with the measured conclusion (all three are physical pixels), and pointed to this document. **Zero code behavior change**.
2. Added an erratum section at the end of `docs/EDITORFORM_EXTRACTION_04.md`, stating that the DPI inferences in §2.3/§2.4 have been refuted by this round,
   so that historical documents do not keep misleading readers.

Following the task's phase 3 "if the defect cannot be confirmed" branch: no new DPI conversion test is added — the conversion rule is neither necessary nor justified,
and using pure-function tests to "verify" WinForms coordinate semantics would create false confidence.

## 5. Actual Diff and Test Results

### 5.1 Diff

```
 mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs   | 5 +++--   (comments only)
 docs/EDITORFORM_EXTRACTION_04.md                  | + errata section
 docs/FEEDBACK_LOG_DPI_REVIEW.md                   | new (this document)
```

The comment in `FeedbackLogPlacement.cs` after the change (the `Clamp` implementation and all constants untouched):

```csharp
/// Units: callers must pass values in the same unit. The current call site passes <c>PointToScreen</c>, <c>Control.Size</c> and
/// <c>Screen.WorkingArea</c>; in measurements (on this machine at 96 DPI and under a forged WM_DPICHANGED at 144 DPI)
/// <c>Control.Size</c> always equals <c>GetWindowRect</c> and <c>PointToScreen</c> always equals <c>ClientToScreen</c>,
/// so all three are physical pixels and there is no unit mixing under DPI. For evidence and verification boundaries see docs/FEEDBACK_LOG_DPI_REVIEW.md.
```

### 5.2 Test Results (measured after the change, compared item by item with the task 06 commit `641784b` baseline)

| Check | Task 06 baseline | This round | Verdict |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 64 PASS / 0 FAIL / 0 SKIP | **64 PASS / 0 FAIL / 0 SKIP** | Unchanged (no behavior change) |
| Full suite | 889 PASS / 0 FAIL / 1 SKIP | **889 PASS / 0 FAIL / 1 SKIP** | Unchanged; the only SKIP is still `roomref14 ch4` |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 errors / 16 warnings | **0 errors / 16 warnings** | Unchanged |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 errors / 41 warnings | **0 errors / 41 warnings** | Unchanged |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS** (exit 0) | Unchanged |

Commands (repository root, `$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`):

```
C:\Users\doge_e\.dotnet\dotnet.exe build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe build gui/Neutraled.Gui.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <game root>\chapter1_windows\data.win <temp workDir> [--filter ui-feedback]
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```

Probes (`out\Neutraled2\dpi-probe\`, not committed to the repository):

```
C:\Users\doge_e\.dotnet\dotnet.exe build probe.csproj  -c Release && .\bin\Release\net9.0-windows\dpi-probe.exe
C:\Users\doge_e\.dotnet\dotnet.exe build probe2.csproj -c Release && .\bin2\Release\net9.0-windows\dpi-probe2.exe
```

## 6. Remaining Risks and Follow-up Recommendations

### 6.1 Remaining Risks

1. **No runtime verification at real high DPI** (machine limitation). In theory the formula holds proportionally in physical pixels, but there is no measured data point.
   This is the only substantive gap.
2. **A window that is already shown is dragged to another screen with a different scaling**: under PerMonitorV2 the OS sends `WM_DPICHANGED` and WinForms
   adjusts the window size, but `OpenFeedbackLog` computes the position only once when the menu item is clicked and does not re-clamp ⇒ in theory it may extend
   beyond the bottom-right corner of the work area at the new DPI. This is unrelated to unit mixing; it is the existing behavior of "an already-positioned window is not recomputed", and is not fixed this round.
3. **Screen selection when the canvas spans screens**: `Screen.FromControl(this)` takes the screen where the main form is located. If the canvas spans two screens, the window lands
   on the main form's screen rather than on the screen that holds the majority of the canvas area. Existing design choice, not a defect.
4. Positioning uses `Size` (including borders) rather than `ClientSize`, and the 8/8 margins are computed against the window outer frame; if the visual requirement later
   changes to margins computed from the client area, they would need to be recomputed, which is a design change.

### 6.2 Lowest-Cost Follow-up Verification Plan (recommended)

1. Find a Windows machine with 125% or 150% scaling (a single screen is enough), copy the entire `out\Neutraled2\dpi-probe` directory over,
   run `dpi-probe.exe`, and record five fields: `deviceDpi`, `canvas.Size`, `popup.Size`,
   `Screen.WorkingArea`, `GetWindowRect`. Pass criteria: `Size == GetWindowRect` and `PointToScreen == ClientToScreen`.
2. On the same machine, open MER → the Operation Log menu item, and visually check whether the window's bottom-right corner is about 8 px from the right/bottom
   of the work area (if it sits flush with the 8/8 margins, positioning is correct; if it clearly overflows or sits far from the edge, there is a new problem).
3. If step 2 reveals a problem, temporarily print `origin`, `_canvas.Size`, `_feedbackLog.Size` and `area` in `OpenFeedbackLog`,
   and compare them with the probe output; changing the formula before there are observations is not recommended.

### 6.3 Recommended Follow-up Work (ordered by value)

1. **(If the user has a high-DPI machine) carry out §6.2**: this is the only low-cost path that turns "not verified" into "verified".
2. **Have `FeedbackLogDialog` handle `OnDpiChanged` and re-clamp** (risk 6.1-2): this is new behavior, and product confirmation is needed on whether
   "the window should re-align when the DPI changes". The implementation point is single (`FeedbackLogDialog` in `FeedbackBar.cs`), but it touches
   the positioning entry point of `OpenFeedbackLog`; it is advisable to decide only after there are real high-DPI observations.
3. Add an assertion for the "flip to the left side when there is no room on the right" branch of `TilePaletteDialog` positioning (`EditorForm.cs:1733-1736`)
   (raised in task 06); it is unrelated to DPI and is a test blind spot.

## 7. Appendix: Key Points of the Probe Source

The complete project is in `out\Neutraled2\dpi-probe\` (`probe.csproj` / `Program.cs` / `probe2.csproj` / `Program2.cs`),
key points:

- The csproj uses the same configuration as MER: `net9.0-windows` + `UseWindowsForms` + `ApplicationHighDpiMode=PerMonitorV2`,
  and `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)` is called again in `Main`, ensuring the probe and MER are in the same DPI context.
- P/Invoke is used to print WinForms properties side by side with raw Win32 values:

```csharp
GetWindowRect(popup.Handle, out var wr);      // physical-pixel window rectangle
GetClientRect(popup.Handle, out var cr);      // physical-pixel client area
var p = new Point(0, 0);
ClientToScreen(canvas.Handle, ref p);         // physical-pixel screen coordinates
var p2s = canvas.PointToScreen(Point.Empty);  // compare with the previous line
uint dpi = GetDpiForWindow(form.Handle);
```

- Forged DPI migration: `SendMessage(hwnd, WM_DPICHANGED=0x02E0, (IntPtr)((144u<<16)|144u), ref rect)`,
  with `rect` equal to 1.5× the current `GetWindowRect`. **This only changes WinForms' notion of `DeviceDpi`, not the actual system DPI**,
  so it can only be used to determine "whether the properties include a DIP conversion", not to verify the display result at real high DPI.

## Appendix: Protected Boundary Check (actually checked before the end of this round)

- `bin/ntl-gui.exe` not overwritten (64,185,267 B, 2026-11-19 22:05:20).
- Save files `C:\Users\doge_e\AppData\Local\DELTARUNE\filech*` all keep their old mtime; `dr.ini` not rewritten.
- The user's untracked files `docs/REVIEW_BUNDLE_CACHE_FP.md` and `index/entities.json` were not read, modified or committed.
- The probe was written under `out\Neutraled2\dpi-probe\`; it is not committed to the repository, does not change the system DPI settings, and does not raise UAC.
- Nothing was pushed, no tag was created, and no formal release was performed.
