# DPI / Cross-Screen Positioning Lifecycle Audit for the Feedback Log and Tile Palette (Task 09)

- Date: 2026-11-20
- Audited subjects: `FeedbackLogDialog` (`mapedit/src/ntl-mapedit/FeedbackBar.cs`), `TilePaletteDialog` (`mapedit/src/ntl-mapedit/TilePaletteDialog.cs`), and the pure functions that compute their initial positions, `FeedbackLogPlacement` and `TilePalettePlacement`.
- **Conclusion first**: before the fix there was a **reproducible correctness defect** — when a window encounters a DPI change / cross-screen migration after being opened, WinForms rewrites the window size and position directly according to the suggested rectangle from the system, neither dialog had any reclaim logic, and the window could come to rest **outside the work area** (the probe measured it finally resting at `(1618,770) 804x508`, while the screen work area is only `0,0,1718,870`). It has been fixed with the minimal strategy of "act only when out of bounds, never override the user's placement", and a before/after comparison was done with a probe that **references the real `ntl-mapedit.dll`**.

---

## 1. Current Baseline and Git State

| Item | Value |
| --- | --- |
| HEAD before the fix | `127d9b9` (`127d9b9b4bac3017055ea89955259640b4ca4b60`, the task 08 commit) |
| Branch / remote | `main` / `git@github.com:doge-e/Neutraled.git` |
| Relation to remote before the fix | `git rev-list --left-right --count origin/main...main` → `0  12` (local is 12 ahead, not pushed) |
| Working tree before the fix | Only `?? docs/REVIEW_BUNDLE_CACHE_FP.md` and `?? index/entities.json` (untracked user files; untouched and uncommitted throughout this round) |
| DPI mode | `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>` at `mapedit/src/ntl-mapedit/ntl-mapedit.csproj:12` plus `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)` at `mapedit/src/ntl-mapedit/Program.cs:200` (belt and braces) |
| Runtime environment | This machine: **single screen at 96 DPI**; `SystemInformation.WorkingArea={X=0,Y=0,Width=1718,Height=870}`, primary `{0,0,1718,918}` (taskbar occupies 48 px) |
| DPI handling before the fix | Repo-wide grep for `DpiChanged|OnDpiChanged|DeviceDpi|LocationChanged|SizeChanged`: **zero hits** |

Baseline before the fix (same environment): `--filter ui-feedback` 81 PASS, `--filter roomrefs` 133 PASS / 1 SKIP, full suite 906 PASS / 1 SKIP, mapedit and gui builds 0 errors, `tools/verify-fast.ps1` 3/3 PASS (signature `75bcf60222db2179`).

## 2. Lifecycle and Event Call Chains of the Two Windows

### 2.1 Feedback Log `FeedbackLogDialog`

| Stage | Location | Actual behavior |
| --- | --- | --- |
| Creation | `EditorForm.cs:1153` `_feedbackLog ??= new FeedbackLogDialog()` | Lazy creation, **instance reuse** (closing only hides) |
| Event subscription | `EditorForm.cs:1155-1159` | Uses `Tag` as a one-time marker so `ClearRequested` is hooked only once, avoiding repeated firing |
| Every open | `EditorForm.cs:1161-1170` (try/catch) | **Recomputes and overwrites the position every time**: `FeedbackLogPlacement.Clamp(_canvas.PointToScreen(0,0), _canvas.Size, _feedbackLog.Size, Screen.FromControl(this).WorkingArea)`, located at `EditorForm.cs:1165` |
| Display | `EditorForm.cs:1171-1173` | `Show(this)` only when `!Visible`, then `BringToFront` / `Activate` |
| User closes | `OnFormClosing` at `FeedbackBar.cs:303-313` | On `CloseReason.UserClosing`, `e.Cancel=true; Hide()` (**the position the user dragged to is preserved**) |
| User drags / resizes | No handling | The window's `FormBorderStyle` is the default Sizable, so it can be dragged freely |
| DPI / cross-screen | **No handling before the fix** | In `base.OnDpiChanged`, WinForms changes the size and position directly according to `DpiChangedEventArgs.SuggestedRectangle` |
| Destruction | No explicit `Dispose` | Only an owned form of its owner (`EditorForm`), destroyed with the main window; the `_feedbackLog` field is not cleared (existing behavior, see §6) |

**Key contradiction**: opening uses style A (forcibly snapping to the bottom-right of the canvas, which overrides user dragging), yet "user placement while open" is respected; a DPI migration is "an event that happens while open", and by the same orientation it should also act **only when necessary**, rather than snapping back to the canvas. The implementation after the fix does exactly that.

### 2.2 Tile Palette `TilePaletteDialog`

| Stage | Location | Actual behavior |
| --- | --- | --- |
| Creation | `EditorForm.cs:1729` `_palette = new ...` | Lazy creation |
| First positioning | `EditorForm.cs:1730-1732` | First `pal.Show(this)` (to obtain the real size/handle), **then** `pal.Location = TilePalettePlacement.Compute(Bounds, pal.Size, Screen.FromControl(this).WorkingArea)` |
| Triggered again while open | `EditorForm.cs:1708-1712` | Only `Show` / `BringToFront` / `Activate`, **no position recomputation** (the position the user dragged to is preserved) |
| Closing | `EditorForm.cs:1725` (`_palette = null`), `TilePaletteDialog.cs:636-641` (`_frame = null`) | The next open recreates and repositions it |
| Closed with the document | `EditorForm.cs:1910-1911` `_palette.Close(); _palette = null;` | Closed when switching documents |
| DPI / cross-screen | **No handling before the fix** | Same as above: rewritten by WinForms according to the suggested rectangle |

The palette is a window that "the user may actively move to a secondary screen", so style A (always snapping back to the right side of the editor) is even more clearly unacceptable here; its product orientation has therefore always been style B (position only on first open).

### 2.3 Event Order (measured by the probe, decisive)

After forging `WM_DPICHANGED` (96 → 144, suggested rectangle `(1618,770) 804x508`) the order is:

```
ON-DPI #1 PRE        deviceDpi=144  Bounds={100,100,536,339}    ← still the old value
EVENT DpiChanged     deviceDpi=144  Bounds={100,100,536,339}    ← also still the old value
ON-DPI #1 POST-BASE  deviceDpi=144  Bounds={1618,770,804,508}   ← the new value appears only after base
```

Inference: **any clamping must be placed after `base.OnDpiChanged(e)`**; placed before `base` (or inside the `DpiChanged` event) it reads the old size, and the target it computes is then overwritten by the suggested rectangle — the "pre-fix form" probe reproduced exactly this (see group A in §3.1).

## 3. Verified Facts / Inferences / To Be Verified

### 3.1 Verified (measured by the probe, referencing the real production DLL)

Probe project: `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\dpi-lifecycle\` (`dpi-lifecycle.csproj` + `Program.cs`, `net9.0-windows`, `UseWindowsForms`, `PerMonitorV2`; the `<Reference>` points directly at the repository build output `ntl-mapedit.dll`, so group B runs the **real production code of this round**, `WindowPlacementClamp.ClampInto`). Raw output: `probe-output.txt` in the same directory.

| Scenario | Suggested rectangle | Final result before the fix (clamping before base) | Final result after the fix (clamping after base) |
| --- | --- | --- | --- |
| P0 baseline | — | `deviceDpi=96 536x339 @(100,100)`, inside | Same as left |
| P1 forged 144 with the suggested rectangle outside the work area | `(1618,770) 804x508` | **`804x508 @(1618,770)`, `IsFullyInside=False`** (right 2422 > 1718, bottom 1278 > 870) | **`804x508 @(914,362)`, `IsFullyInside=True`** |
| P2 forge 144 again, suggestion inside the area | `(120,120) 804x508` | `@(914,362)`, inside | `@(914,362)`, inside (**does not move**, idempotent) |
| P3 back to 96 | `(100,100) 536x339` | `@(100,100)`, inside | `@(100,100)`, inside (**does not move**) |

Why it failed before the fix is stated precisely by the probe log: in the pre-base computation of `ON-DPI #1`, `Bounds` is still `{100,100,536,339}` (entirely inside the area) ⇒ `want=(100,100)`, **nothing is done**; `base` then moves the window to `(1618,770)`, and no code clamps afterwards.

WinForms semantics verified at the same time (implementation-relevant):

1. `DpiChangedEventArgs` exposes `DeviceDpiOld` / `DeviceDpiNew` / `SuggestedRectangle`.
2. The `DpiChanged` event fires **before** `base` applies the suggested rectangle, so it reads the old `Bounds`.
3. Setting `Location` after `base` is preserved (after the fix, P1 stays at `@(914,362)`).
4. `Screen.FromControl(this).WorkingArea` is readable inside the event; P2/P3 do not move when in bounds, which shows that "act only when out of bounds" does not cause snapping jitter.

### 3.2 Inferences (not measured, marked as inferences)

- **Which screen's work area is used during cross-screen migration**: the probe has a single screen, and `Screen.FromControl` always returns the same screen, so it cannot prove that "after the window has been moved to the new monitor, the event reads the work area of the new monitor". In theory `base` has already applied the suggested rectangle and the window is already in the new screen's area, so it should read the new screen; but this is **not measured**.
- When the user drags the window to another screen with a different scaling, the same `WM_DPICHANGED` path (the standard PerMonitorV2 path) applies, so both the defect and the fix apply; likewise not measured.
- The dialog internal layouts at high DPI (feedback log window `ClientSize 520x300`, palette `760x640`) are unaffected by this round's changes; no real 125%/150% visual verification was done.

### 3.3 To Be Verified (cannot be done on this machine)

- Real 125% / 150% scaling;
- Real dual-screen (different DPI) migration;
- The case where changing the resolution / taskbar position after the window is open causes the **work area to change without firing `OnDpiChanged`** — this round does **not** listen for `SystemEvents.DisplaySettingsChanged`, so the window is not clamped back automatically after such changes (see the remaining risks in §6; this is a product decision, not an omitted defect).

## 4. Product Behavior Choice (no presumption of A or B)

Two candidate designs:

- **A: always stay close to the editor and reposition with DPI** — no matter where the user dragged the window, re-anchor it to the canvas/editor on every DPI change.
- **B: move freely after opening, adjust only when out of bounds** — after a DPI change keep the user's current placement, and pull the window back only when it leaves the work area.

**Choose B**, for these reasons:

1. Both windows let the user drag them freely (the feedback log window can be dragged anywhere to read history, the palette is often moved to a secondary screen); A would drag them back to the editor, which **overrides user actions**. The pre-fix `OpenTilePalette` already explicitly did "no position recomputation while open", and B goes the same direction without introducing a new behavior branch.
2. B fixes **correctness** (out of bounds = the user cannot see or click the window), not aesthetics; when in bounds the behavior is **bit-for-bit identical** to before the fix, minimizing the regression surface.
3. The first open still uses the original style A anchors (`FeedbackLogPlacement` / `TilePalettePlacement`), and that part is **not changed**: the feedback log window recomputes on every open (existing behavior, untouched this round, recorded as a remaining risk in §6), and the palette does not recompute after the first open (existing behavior).

Explicitly not done (an optional product enhancement, a separate decision): also re-clamping when the work area changes after opening (this requires a new `SystemEvents.DisplaySettingsChanged` subscription, involving lifecycle, debounce and recursion, which exceeds this round's minimal fix).

## 5. Whether Code Was Changed, the Actual Diff, and Rollback

Conclusion: **changed** (the defect is reproducible and the cost is very low), 3 production files + 1 test file in total.

| File | Change | Notes |
| --- | --- | --- |
| `mapedit/src/ntl-mapedit/WindowPlacementClamp.cs` | **39 lines added** | `public static class WindowPlacementClamp`: `IsFullyInside(Rectangle bounds, Rectangle workingArea)` (`:23`), `ClampInto(Rectangle bounds, Rectangle workingArea)` (`:30`). Moves only the top-left corner, size unchanged; returns as-is when already inside; degenerates to top-left alignment when the window is larger than the work area |
| `mapedit/src/ntl-mapedit/FeedbackBar.cs` | +14 lines (320 → 334) | `FeedbackLogDialog` gains `protected override void OnDpiChanged(DpiChangedEventArgs e)` (`:327`): `base.OnDpiChanged(e)` → `IsDisposed`/`IsHandleCreated` guards → `ClampInto(Bounds, Screen.FromControl(this).WorkingArea)` → move only when `target.Location != Location` |
| `mapedit/src/ntl-mapedit/TilePaletteDialog.cs` | +12 lines (650 → 662) | The same `OnDpiChanged` (`:647`), with a comment explaining that "the palette may have been moved to a secondary screen by the user and must not be forcibly snapped back to the right side of the editor" |
| `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | +62 lines / 15 assertions | A new `dpiplace:` block inside the `ui-feedback` group (starting at `MapeditSelfTest.cs:2415`) |

**Why `FeedbackLogPlacement` / `TilePalettePlacement` were not reused**: those two functions compute "the ideal anchor for the first open" — merely calling them moves the window back to the anchor (`FeedbackLogPlacement` degenerates to top-left when the window is oversized, `TilePalettePlacement` degenerates to right/bottom alignment). Their semantics are style A, the opposite of the style B chosen in this section; forcing them in would only work through extra switch parameters, which is actually harder to read. A separate pure function that only does "out-of-bounds reclaim" was therefore added; the two do not call each other and their respective degeneracy strategies are unchanged.

**Rollback**: a single commit, no data migration, no configuration change ⇒ `git revert <this commit>` fully restores the behavior of `127d9b9`; the added file is reverted along with it. `bin/ntl-gui.exe` and the formal release directory were **untouched** this round.
## 6. Test Results, Environment Limits and Remaining Risks

### 6.1 Actual Run Results of This Round (same machine, same `chapter1_windows/data.win`)

| Check | Result |
| --- | --- |
| Protected boundary | Only the 4 files above changed; `bin/ntl-gui.exe` (64,185,267 B / 2026-11-19 22:05:20), save files, `dr.ini`, Mods, `mods.off/` and the user index are all unchanged |
| `dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release` | exit 0, **0 errors**, 16 warnings (all pre-existing) |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | exit 0, **0 errors**, 41 warnings (all pre-existing, including CS1998 at `gui/MainForm.cs:1233` and `:1406`) |
| `--filter ui-feedback` | **96 PASS / 0 FAIL / 0 SKIP** (baseline 81 + 15 new) |
| `--filter roomrefs` | **133 PASS / 0 FAIL / 1 SKIP**, and the `dpiplace:` count within the group is **0** (no leakage outside the group) |
| Full suite | **921 PASS / 0 FAIL / 1 SKIP** (baseline 906 + 15); the only SKIP is still `roomref14 ch4: no room_dw_church_darkbell... in the data` |
| `tools/verify-fast.ps1` | **3/3 PASS**, exit 0 |

How to run (`DOTNET_ROOT` and the dotnet location are pitfalls on this machine):

```powershell
$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'
& 'C:\Users\doge_e\.dotnet\dotnet.exe' gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test `
  'C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\chapter1_windows\data.win' `
  '<isolated workDir>' [--filter <group>]
```

**Build-order pitfall**: you must build `ntl-mapedit.csproj` **first** and then `Neutraled.Gui.csproj`, otherwise the self-test runs an old copy of `gui\bin\Release\net9.0-windows\ntl-mapedit.dll` and not a single new assertion executes (symptom: the `dpiplace:` count is 0 and the numbers match the baseline).

### 6.2 New Assertions (15, in the `ui-feedback` group)

Return as-is when already inside / shift left when out of bounds on the right / shift up when out of bounds at the bottom / pull back to the top-left when out of bounds at left+top / degenerate to top-left alignment when the window is larger than the work area / clamping in a negative-coordinate work area (secondary screen on the left) / no movement when in bounds within a negative-coordinate work area / no movement when the work area shrinks but the window still fits / clamp back to the new boundary when the work area shrinks and the window is out of bounds / 144 DPI suggested rectangle 804x569 out of bounds clamped back (the probe-measured scenario) / clamping never changes the size / clamping is idempotent / touching on the right+bottom counts as fully inside / 1 px out of bounds counts as not inside / larger than the work area counts as not inside.

During the process, 2 **self-written wrong expectations** were corrected (not production logic problems): the negative-coordinate case was initially expected to "pull back to the work area's top-left", while the actual semantics are "pull back to the right boundary" (the window's right edge 436 crosses the work area's right edge 0 ⇒ move left to -536); the work-area-shrinks case initially used `(300,200)`, a position that **still fits in the new work area**. After the correction no production behavior was relaxed; only one legitimate assertion "fits, so does not move" was added.

### 6.3 Environment Limits and Remaining Risks

1. **No real high-DPI / multi-screen verification** (this machine has a single screen at 96 DPI). The probe can only prove "how WinForms applies the suggested rectangle + that our clamping works after base"; it cannot prove that in a real migration path `Screen.FromControl` returns the new screen's work area (inference in §3.2).
2. **Work area changes do not trigger clamping**: if changing the resolution, moving/resizing the taskbar, or plugging/unplugging a monitor does not come with `WM_DPICHANGED`, the two windows are not re-clamped automatically. This is the product enhancement **explicitly not done** this round (last paragraph of §4).
3. **Degenerates to top-left alignment when the window is larger than the new screen**: the bottom-right part of the window is then still off-screen, but the title bar is visible and draggable — consistent with the existing degeneracy strategy of `FeedbackLogPlacement`.
4. **`FeedbackLogDialog` overrides the user's placement on every open**: existing style A behavior, unchanged this round (changing it would alter the user experience and is a product decision). It still holds with this fix: open → snap to the canvas bottom-right → user drags → open again → snapped back again.
5. **`_feedbackLog` has no explicit Dispose**: it is only an owned form destroyed with the main window and the field is not cleared; existing behavior, not changed this round.

## 7. The Next Most Worthwhile Project-Level Improvement

Ordered by "benefit/risk":

1. **Add unified re-clamping to `EditorForm` after work area changes** (`SystemEvents.DisplaySettingsChanged` / `UserPreferenceChanged`): currently the two windows clamp only in DPI events, and the resolution-change/taskbar scenarios are missed. Key points: must debounce (a monitor switch fires several times in a row), must prevent re-entrancy (setting `Location` may fire `LocationChanged`/`Resize`), must check `IsHandleCreated && Visible` first, and must settle the product stance on "whether to disturb the user's placement" — reusing this round's style B (clamp only out of bounds) is recommended.
2. **Converge into a window-positioning facade**: there are now three pure functions, `FeedbackLogPlacement`, `TilePalettePlacement` and `WindowPlacementClamp`, whose semantics fall into "ideal anchor for the first open" and "out-of-bounds reclaim". They could be merged into one `WindowPlacement` (`AnchorForFirstShow(...)` / `ClampIfOutside(...)`), but **it is not recommended** to do it now: the three call sites have not yet duplicated enough to warrant an abstraction, and merging too early would mix the two semantics together (this round deliberately did not merge them).
3. **Make "which dll the self-test actually reads at runtime" an explicit check**: this round hit the pitfall of "building the GUI first made the self-test run an old dll, and the new assertions silently did not execute" (the new assertion count was 0 yet everything passed). It is recommended to print the path and `LastWriteTime` of `ntl-mapedit.dll` when `mapedit-test` starts, or to include an expected-assertion-count check for "this group" in the `--filter` output; this is an improvement to the **test infrastructure** with a larger benefit surface than continuing to move `EditorForm`.
