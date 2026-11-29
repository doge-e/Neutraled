# EditorForm responsibility extraction 04: clamping the feedback-log window position

Task: review the window-position computation in `OpenFeedbackLog` (whether it can exceed the usable screen area, whether DPI / multi-monitor boundaries are consistent,
whether the boundary conditions are hard to test); once a clear payoff is confirmed, extract the position clamping into a pure function with no UI side effects, and build dedicated boundary tests for it.
This document records only this item and does not change other responsibilities.

## 1. Current baseline and Git status

| Item | Value |
| --- | --- |
| Branch | `main` |
| Starting HEAD | `826b3e9` (`826b3e94e4baa9fa9927599abbec53f04d5f596e`) |
| Difference from remote | `git rev-list --left-right --count origin/main...main` = `0  9` (local ahead 9, not pushed) |
| remote | `git@github.com:doge-e/Neutraled.git` |
| Working tree | Only two untracked user files `docs/REVIEW_BUNDLE_CACHE_FP.md`, `index/entities.json` (never read or modified throughout) |

Before-change baseline (measured at the start of this round, not carried over from historical reports):

- `mapedit-test --filter ui-feedback` = **48 PASS / 0 FAIL / 0 SKIP**
- `mapedit-test --filter roomrefs` = **133 PASS / 0 FAIL / 1 SKIP** (`roomref14 ch4: the data has no room_dw_church_darkbell`)
- Full run = **873 PASS / 0 FAIL / 1 SKIP**
- `dotnet build mapedit/src/ntl-mapedit -c Release` = 0 errors / 16 warnings (all pre-existing)
- `dotnet build gui/Neutraled.Gui.csproj -c Release` = 0 errors / 41 warnings (all pre-existing)
- `tools/verify-fast.ps1` = 3/3 PASS
- Total self-test groups = 20 (`--list-groups`, plus `all`)

## 2. Original placement algorithm and risk audit

### 2.1 Original implementation

`OpenFeedbackLog()` in `mapedit/src/ntl-mapedit/EditorForm.cs` (before-change `1151-1176`);
the position computation is at before-change `1163-1167` (the whole thing sits inside a try/catch):

```csharp
var origin = _canvas.PointToScreen(new Point(0, 0));
var area = Screen.FromControl(this).WorkingArea;
int x = Math.Max(area.Left + 8, Math.Min(origin.X + _canvas.Width - _feedbackLog.Width - 16, area.Right - _feedbackLog.Width - 8));
int y = Math.Max(area.Top + 8, Math.Min(origin.Y + _canvas.Height - _feedbackLog.Height - 40, area.Bottom - _feedbackLog.Height - 8));
_feedbackLog.Location = new Point(x, y);
```

followed by `_feedbackLog.Show(this)` / `BringToFront()` / `Activate()`.

Window body: `FeedbackLogDialog` in `mapedit/src/ntl-mapedit/FeedbackBar.cs:237-320`
(`internal sealed class`, `ClientSize = 520x300`, `StartPosition = FormStartPosition.Manual`,
default resizable border; clicking close takes `e.Cancel = true; Hide()`, so the window instance is reused within a session).
The computation reruns on every menu click; the position is not cached.

### 2.2 Verified facts

1. **It uses the working area, not the full screen**: `Screen.FromControl(this).WorkingArea` already excludes the taskbar, so the window never lands under it.
2. **The clamping formula is correct**: `Max(lo, Min(candidate, hi))` holds for all four edges and all four corners; a candidate inside the range is kept as-is,
   an out-of-range one is clamped to the corresponding boundary, and X / Y do not affect each other.
3. **When the window is larger than the working area**: `hi < lo`, `Min` yields `hi`, then `Max` raises it to `lo` ⇒ it degrades to sitting `Margin` inside the
   top-left corner of the working area. Only the top-left corner is guaranteed visible, not the bottom-right (physically impossible). Behavior is deterministic and never throws.
4. **Negative-coordinate working areas**: the formula only does addition and `Math.Max/Min`, with no absolute values and no assumptions about 0;
   it is equally correct when the secondary monitor is left of/above the primary (working area `Left < 0` or `Top < 0`).
5. **It is not an idempotent function**: feeding the output back as the new canvas origin shifts the result further to the bottom-right.
   Measured: `origin=(40,60)`, canvas `1800x900`, window `536x339`, working area `0,0,1920,1040` ⇒ output `(1288,581)`;
   recomputing with `(1288,581)` as the origin ⇒ `(1376,581)`.
   This is not a defect, because each open re-fetches the origin from `_canvas.PointToScreen(0,0)` and does not reuse the previous result;
   but any change that "recomputes from the current window position after moving the window" would hit this trap, so it is recorded as a property.
6. **The insets are asymmetric**: the ideal position is inset `16` / `40` from the canvas right/bottom, while clamping leaves `8` / `8` from the working-area edges.
   The asymmetry is intentional (the bottom must leave room for the feedback strip), not a typo.
7. **The two magic-number sets are consistent**: unrelated constants such as `RoomThumbSize` are not involved; this function depends on only 3 distance constants.

### 2.3 Inferences

- **Mixed units**: `mapedit/src/ntl-mapedit/ntl-mapedit.csproj:12` sets
  `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`, and `Program.cs:200` additionally
  calls `Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)` explicitly. Under PerMonitorV2, `PointToScreen` and
  `Screen.WorkingArea` are **physical pixels**, while `Control.Size` (`_canvas.Size` / `_feedbackLog.Size`) is
  **logical pixels (DIP)**. At 100% scaling the two are equal and the formula is unaffected; above 100% scaling the DIP sizes are used as physical pixels,
  so the candidate position comes out too small, and the worst case is a window that sits further to the top-left than expected (or slightly exceeds the working area when the bottom border is smaller in DIP terms).
  The basis for this inference is the existing .NET WinForms behavior under PerMonitorV2, not this project's code logic.
- **Which screen it follows**: `Screen.FromControl(this)` picks the screen containing the main form. When the canvas spans screens, the window lands on the main form's screen,
  not on the screen holding most of the canvas area. This is a design choice, not a defect.

### 2.4 To be verified (not reproducible on this machine)

- Whether the window really exceeds the bottom-right of the working area at 125% / 150% DPI; on this machine `SYSTEM_DPI=96`, a single screen `1718x918`,
  working area `1718x870`, so there is no non-100% scenario, and no second screen is available for a negative-coordinate measurement.
- Whether the screen choice when the canvas spans screens produces user-visible bad behavior.

### 2.5 Audit conclusion

Apart from "mixed units" (to be verified, and pre-existing behavior), the original algorithm is correct for the four edges, four corners, oversized windows, negative coordinates, and abnormal sizes,
and there is no reproducible correctness defect. Therefore **this round does not change the placement behavior**, only extraction + tests.

## 3. Whether to change code and the rationale

Decision: proceed under task stage-three item 3: **extract when it clarifies ownership, reduces coupling, and improves testability**.

- The payoff is real: this logic could previously only be eyeballed by opening the window; after extraction, 16 boundaries can be asserted without WinForms;
  scenarios such as "an oversized window degrades to the top-left" and "a negative-coordinate secondary screen" are extremely hard to construct by hand in the UI (requires changing resolution / arranging two monitors).
- The cost is minimal: a 40-line pure function, no new dependencies, no new framework, no layout system.
- Two things are explicitly **not** done:
  - Do not fix the mixed units: there is no local evidence, and changing behavior would introduce unverifiable regression risk; keep the existing placement strategy as the task requires.
  - Do not merge the similar clamping in `TilePaletteDialog` (`EditorForm.cs:1733-1736`): it follows the form's right edge rather than the canvas,
    so the semantics differ, and merging would widen the change surface.

## 4. Actual diff

Added `mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs` (40 lines / 2,007 B, UTF-8 without BOM):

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

Call site `EditorForm.cs` (before-change 5 lines → after-change 3 lines; `git diff` is `-3/+1`):

```csharp
var origin = _canvas.PointToScreen(new Point(0, 0));
var area = Screen.FromControl(this).WorkingArea;
_feedbackLog.Location = FeedbackLogPlacement.Clamp(origin, _canvas.Size, _feedbackLog.Size, area);
```

`_feedbackLog.Size` is equivalent to the previous `_feedbackLog.Width` / `.Height` (`Form.Width` is already the window width including borders);
the expression maps term by term with no behavior change.

`MapeditSelfTest.cs` +114 lines: 16 new `placement:` assertions inside the `ui-feedback` group (after the `brushcache` block, before the group closes).
Coverage: fits without clamping, right overflow (Y unchanged), bottom overflow (X unchanged), canvas off the top-left of the screen,
canvas smaller than the window, follows inside a negative-coordinate secondary screen, negative-coordinate right overflow clamps to the negative upper bound, equal width to the working area, oversized window degrades to the top-left,
only too wide so only X degrades, only too tall so only Y degrades, repeated calls with the same input agree, a degraded landing point does not move when clamped again,
zero sizes do not crash, **bit-for-bit equivalence with the pre-extraction inline formula (8 input sets)**, **invariants (all 7 input sets land inside the working area's insets)**.

File line counts: `EditorForm.cs` 7,071 → **7,069** lines (364,276 → 364,043 B, net −2 lines);
`MapeditSelfTest.cs` 3,413 → **3,527** lines; `FeedbackLogPlacement.cs` 40 lines.

## 5. Test results and uncovered risks

| Check | Before-change baseline | This round's result | Verdict |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 48 PASS / 0 FAIL / 0 SKIP | **64 PASS / 0 FAIL / 0 SKIP** | +16, matching the number of new assertions |
| `--filter roomrefs` | 133 PASS / 0 FAIL / 1 SKIP | **133 PASS / 0 FAIL / 1 SKIP** (`placement:` count = 0) | No leakage outside the group |
| Full run | 873 PASS / 0 FAIL / 1 SKIP | **889 PASS / 0 FAIL / 1 SKIP** | +16; the only SKIP is still the same one |
| mapedit Release build | 0 errors / 16 warnings | **0 errors / 16 warnings** | No new warnings |
| GUI Release build | 0 errors / 41 warnings | **0 errors / 41 warnings** | No new ones |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS** (exit 0) | Passed |

Commands (all run from the repository root, `$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`):

```
dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <game root>\chapter1_windows\data.win <temp workDir> [--filter group]
dotnet.exe build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release
dotnet.exe build gui/Neutraled.Gui.csproj -c Release
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```

Count verification: full run 889 = baseline 873 + 16, and the `placement:` count inside the `roomrefs` group is 0 ⇒ the 16 assertions run only once,
inside the `ui-feedback` group, with no out-of-group execution or distorted statistics.

Not run: none (all four items the task required were run). No UI-level automation was done (the task forbids GUI automation, and window placement needs a real window handle).

Uncovered risks:

1. **The pure-function tests do not verify data acquisition**: the real return values of `PointToScreen` / `Screen.FromControl` have no automated coverage,
   so the DPI mixed-unit issue in §2.3 and the "follow the form's screen" behavior in §2.3 can still only be checked by hand. This is a boundary deliberately left this round.
2. **One-off failure record (logged honestly)**: the first version of two assertions had wrong expectations and failed — (a) "canvas off the top-left of the screen" still used a canvas large enough
   that the candidate point actually landed inside the working area; (b) "a landing point that fits does not move when clamped again" conflicts with the non-idempotent property in §2.2 item 5.
   Both were changed into assertions matching the real semantics (the candidate genuinely overflows; repeated calls with the same input agree), **no production behavior was relaxed**,
   and no coverage point was removed.
3. The window size `536x339` in the tests is an order-of-magnitude value derived from `ClientSize 520x300` plus borders/title bar, not a measured constant;
   the assertions depend only on relative relationships, not on that absolute value.

## 6. Maintenance benefits and costs of the new abstraction

Benefits:

- Boundaries moved from "only visible by opening the window" to 16 automated assertions, 8 input sets of which are **bit-for-bit equivalence** comparisons against the old inline formula;
  this turns "the extraction did not change behavior" into a regression-testable fact rather than a verbal promise.
- The three magic numbers now have names (`Margin` / `RightInset` / `BottomInset`), and the call site reads as one line.
- If the DPI unit issue is confirmed later, only this one function and one call site need changing; there is no need to re-read the control flow of `OpenFeedbackLog`
  (which also carries timing issues around `Show` / `BringToFront` / `Activate`).

Costs:

- One more `public` type and a 40-line file; similar small utility static classes in the namespace increase (currently 1, not yet duplication).
- The convention "the caller must pass values in the same unit" can only be expressed through the XML comment and this document; the type system cannot enforce it;
  if someone later passes DIP sizes while passing a physical working area, the result is still wrong.
- The extraction couples "candidate position" and "clamping" into one function; testing the "ideal position" separately later would need another layer (no such need today).

## 7. Next product bug or reliability improvement worth doing

1. **(Top recommendation) Verify and fix the DPI mixed units**: inside `OpenFeedbackLog`, `PointToScreen` (physical) and
   `Control.Size` (DIP) are mixed, which at 125%/150% may push the window further to the top-left or even outside the bottom-right corner of the working area.
   Verification method: temporarily print `_canvas.PointToScreen(Point.Empty)`, `_canvas.Size`, `_feedbackLog.Size`,
   `area`, `Screen.PrimaryScreen.BitsPerPixel`, `DeviceDpi` at both places; open the feedback log on a 125% DPI machine,
   and compare `area.Right - x` with the intended inset `8`. If confirmed, the fix is to convert sizes to physical pixels first
   (`* DeviceDpi / 96`) and then call `Clamp`, or to take an explicit `dpiScale` parameter inside the function.
2. **The same-origin placement in `TilePaletteDialog`** (`EditorForm.cs:1733-1736`): it also uses `Screen.FromControl` +
   the form's right edge + clamping, plus a branch that "flips to the left when the right side does not fit", and that branch currently has no assertions.
   To keep improving placement, add boundary tests for it first, then decide whether to reuse `FeedbackLogPlacement` (the semantics differ; it cannot be applied directly).
3. **`DropObjectThumbs` from task 05 still has no automated test**: `EditorForm` cannot be constructed without a message loop,
   and that leak fix relies only on the structural constraint of "a single entry point + two call sites". To bring this kind of resource lifetime into regression,
   the thumbnail cache must first become an injectable interface (the cost clearly exceeds the payoff; recommend after the DPI issue).

## Appendix: protected-boundary check (verified just before this round ended)

- `bin/ntl-gui.exe`: 64,185,267 B, 2026-11-19 22:05:20 — **not overwritten**.
- Saves `C:\Users\doge_e\AppData\Local\DELTARUNE\filech*`: all mtimes are pre-round values; not rewritten.
- `dr.ini`: 2026-09-13 — not rewritten.
- Untracked user files `docs/REVIEW_BUNDLE_CACHE_FP.md`, `index/entities.json`: appear only in `git status`;
  not read, not modified, not committed.
- Nothing pushed, no tag created, no official release performed.

## Erratum (2026-11-20: task 07 measurements overturn the DPI inference in §2.3 / §2.4)

This section corrects the judgment in §2.3 "Inferences" and §2.4 "To be verified" that "`PointToScreen` uses physical pixels while `Control.Size` uses logical (DIP)
pixels, so the two units disagree". Task 07 measured it with an isolated PerMonitorV2 probe (`out\Neutraled2\dpi-probe\`,
P/Invoke comparing WinForms properties against raw Win32 values side by side) and found:

- `Control.Size` is **always equal** to the width/height from `GetWindowRect` (true in both the real 96 DPI state and a faked 144 DPI state via `WM_DPICHANGED`);
- `Control.PointToScreen` is **always equal** to `ClientToScreen`;
- `Screen.WorkingArea` / `Bounds` agree with `SystemInformation.WorkingArea` / `SM_CXSCREEN`.

⇒ `origin`, `_canvas.Size`, `_feedbackLog.Size`, and `area` are **all physical pixels**; the original placement formula has no mixed units and
does **not** need `DeviceDpi/96` conversion (inserting the conversion would actually shrink the result). §7 item 1 is therefore void; `TilePaletteDialog`
(§7 item 2) is likewise unaffected.

Evidence, verification boundaries (real 125%/150% and real cross-screen migration are **not verified**), and the lowest-cost follow-up plan are in
`docs/FEEDBACK_LOG_DPI_REVIEW.md`; the unit comment in `FeedbackLogPlacement.cs` has been corrected to match.
This round changed no placement behavior; `ui-feedback` 64 PASS and the full run 889 PASS / 1 SKIP match this document's baseline item by item.
