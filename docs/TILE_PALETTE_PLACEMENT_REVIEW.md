# Tile palette window placement boundary audit

Task: review the placement computation of `TilePaletteDialog` inside `EditorForm.OpenTilePalette()`, and verify the "when there is not enough room on the right, expand to the left"
branch and the workspace-boundary behaviour; fill in verifiable test coverage first, and only change production code when a reproducible bug or a clear maintenance payoff is found.

**Conclusion: no reproducible bug was found.** But the audit clarified one important fact —— the code contains no "if it does not fit on the right, flip to the left"
branch at all; that assumption in the task description does not match the actual implementation. This round therefore extracted the inline formula into a pure function and added 17 boundary assertions
(behaviour bit-for-bit unchanged); the placement strategy itself was not changed.

## 1. Current baseline and Git state

| Item | Value |
| --- | --- |
| Branch | `main` |
| Starting HEAD | `cb335d9344870dd0bb86c4200293afc397c7ce3f` (cb335d9, the task 07 commit) |
| Difference from remote | `git rev-list --left-right --count origin/main...main` = `0  11` (11 ahead locally, not pushed) |
| remote | `git@github.com:doge-e/Neutraled.git` |
| Working tree | Only two untracked user files, `docs/REVIEW_BUNDLE_CACHE_FP.md` and `index/entities.json` (not read, not modified, not committed) |

The task 07 commit is indeed in HEAD (verified one by one with `git cat-file -e HEAD:<path>`, not by reading a report summary):
`docs/FEEDBACK_LOG_DPI_REVIEW.md` and `mapedit/src/ntl-mapedit/FeedbackLogPlacement.cs` both exist.

## 2. Original placement algorithm and call chain

### 2.1 Call chain

```
EditorForm._paletteBtn.Click                      EditorForm.cs:1376
  or shortcut / eyedropper entry                  EditorForm.cs:1565
    -> OpenTilePalette()                          EditorForm.cs:1705
        if (_palette != null && !IsDisposed)
            Show + BringToFront + Activate        <- when already open, only bring to front; do not recompute the position
        else
            TilePaletteDialog.Create(...)         TilePaletteDialog.cs:648
            pal.Show(this)                        EditorForm.cs:1730 (show first)
            TilePalettePlacement.Compute(...)     EditorForm.cs:1732 (position after)
```

### 2.2 The inline formula before extraction (`EditorForm.cs:1731-1734` before the change)

```csharp
var wa = Screen.FromControl(this).WorkingArea;
int x = Math.Min(Math.Max(wa.Left + 8, Right - pal.Width - 24), wa.Right - pal.Width - 8);
int y = Math.Max(wa.Top + 8, Top + 90);
pal.Location = new Point(x, Math.Min(y, wa.Bottom - pal.Height - 8));
```

### 2.3 Semantics broken down

- **X**: candidate = `editor right edge - window width - 24` (hugging the editor's right side and overlapping the editor's right part by 24px for visual continuity);
  the lower bound is clamped to `work area left + 8`; the upper bound to `work area right - window width - 8`.
- **Y**: candidate = `editor top edge + 90` (roughly below the toolbar); the lower bound is clamped to `work area top + 8`;
  the upper bound to `work area bottom - window height - 8`.
- Source of the window size: in the `TilePaletteDialog` constructor, `StartPosition = Manual` (`TilePaletteDialog.cs:344`),
  `ClientSize = new Size(760, 640)` (`:346`), `MinimumSize = new Size(420, 320)` (`:347`).
  `pal.Size` is the outer window frame including the border, equivalent to `GetWindowRect` (measured in task 07, see `docs/FEEDBACK_LOG_DPI_REVIEW.md`).

## 3. Item-by-item audit conclusions

| Check | Actual behaviour | Verdict |
| --- | --- | --- |
| With enough room on the right, hug the right per the existing rule | Candidate `editor right edge - width - 24`, not clamped | Matches the design |
| **When there is not enough room on the right, does it "flip to the left"?** | **It does not flip.** It keeps moving left (overlapping the editor's right part), with the lower bound at `work area left + 8` | Does not match the task's assumption; existing behaviour, unchanged |
| No room on the left either (window wider than the work area) | Degenerates to **right alignment**: `x = work area right - width - 8 < work area left`, overflowing on the left | Existing strategy, asserted and recorded |
| Window as wide as the work area | `x = work area left - 8` (8px overflow on the left) | Same as above |
| The four edges/corners of the work area | X and Y are clamped independently; the four corners combine both axes correctly | Correct |
| Negative-coordinate work area (secondary screen to the left/above) | The formula uses only `Left/Top/Right/Bottom` and integer arithmetic, so it is self-consistent under negative coordinates | Correct, asserted |
| Window larger than the work area | No negative size, no exception; only coordinates outside the work area (right/bottom aligned) | Correct (trade-off discussed in 3.1) |
| Repeated flipping | None. X is **monotonically non-decreasing** with the editor's right edge (piecewise constant after clamping) | Correct, asserted |
| `Screen.FromControl(this)` | Uses the working area of the screen holding the main editor window, consistent with the call site in `FeedbackLogPlacement` | Design-consistent |
| Vertical direction | `Top + 90` does not vary with window height; near the bottom it is clamped to leave a bottom margin | Correct |

### 3.1 Two notable findings (not defects)

1. **The right-hand upper bound almost never takes effect on a single screen.** When the editor window is inside the work area, `editor right edge <= work area right`,
   so the candidate `= editor right edge - width - 24 < work area right - width - 8`, and `Math.Min` always takes the candidate value.
   It only matters when the editor window **extends beyond the work area's right edge** (spans screens, was moved off-screen, or the work area is a secondary screen while the window is on the primary one).
   That is: this is a defensive upper bound, not the normal path. In the tests, the two cases "editor right edge = work area right + 16 / +17"
   specifically cover the boundary and the out-of-range side of this branch.
2. **Its degenerate strategy is the opposite of `FeedbackLogPlacement`'s.** Both handle "the window is larger than the work area", but:
   - `FeedbackLogPlacement`: `Math.Max(lo, Math.Min(candidate, hi))` degenerates to a **top-left margin**, overflowing on the right/bottom;
   - `TilePalettePlacement`: `Math.Min(Math.Max(lo, candidate), hi)` degenerates to **right/bottom alignment**, overflowing on the left/top.

   Those are the historical forms of the two pieces of code, and each has its reason (the palette is an auxiliary window that "hugs the editor's right side", so right alignment stays closer to its
   visual anchor; the operation log is an information window, and keeping the title bar's top-left corner is better for dragging). This round does **not** unify them; they are only recorded as a design difference.

### 3.2 One observation (unchanged)

`pal.Show(this)` runs **before** `Location` is set (`EditorForm.cs:1730` precedes `:1732`). So the window first appears at
`Manual` + the default `(0,0)` and then jumps to the target position within the same message loop. Normally the user does not see that frame,
but in theory there is one position jump. Changing it to "compute the position first, then Show" would require confirming whether `pal.Size` is already the final size before Show
(under DPI scaling, Show may trigger one size correction); that is a behaviour change, so it is left alone this round.

## 4. Test coverage and new assertions

### 4.1 State before coverage

`MapeditSelfTest.cs` had **no** palette placement assertions at all (`grep Palette` only hits `RoomEdit.TilePaletteGrid`
and similar cell-grid algorithm tests — that is grid geometry, not window placement). That is: the "left/right branch" named in the task brief had no coverage at all before.

### 4.2 Added this round: 17 `paletteplace:` assertions inside the `ui-feedback` group

They sit in the `ui-feedback` group of `MapeditSelfTest.cs` (after the `placement:` block, before the group closes),
which keeps "per-group sums = the full run" unaffected.

| # | Assertion | Coverage |
| --- | --- | --- |
| 1 | When it fits on the right, hug the editor's right edge and overlap it by 24px | Normal path |
| 2 | When the candidate equals the work area's right bound exactly, no offset (boundary value) | Right-bound boundary |
| 3 | When the candidate exceeds the work area's right bound by 1px, clamp to the right bound | Right-bound out-of-range |
| 4 | When the editor is too narrow/far left, clamp to the work area's left margin (measured: no left/right flip) | Left lower bound (the branch the task brief cares about) |
| 5 | When the editor extends beyond the work area's right edge, clamp to the work area's right margin | Defensive upper bound takes effect |
| 6 | When the window is wider than the work area, right alignment with left overflow (existing degenerate strategy) | No room on either side |
| 7 | When window width equals the work area width, 8px left overflow | Equal-width boundary |
| 8 | Vertically, move down 90px from the editor's top edge | Y normal path |
| 9 | When the editor's top edge is off-screen, clamp to the work area's top margin | Y lower bound |
| 10 | When the editor is near the bottom, clamp to the work area's bottom margin | Y upper bound |
| 11 | When the window is taller than the work area, bottom alignment with top overflow | Y degenerate |
| 12 | On a negative-coordinate secondary screen, placement follows the same strategy (the result keeps negative coordinates) | Negative-coordinate work area |
| 13 | A zero-size window throws no exception and lands inside the work area margins | Degenerate input |
| 14 | As the editor's right edge grows, X is monotonically non-decreasing (no repeated flipping) | No oscillation |
| 15 | Bit-for-bit equivalent to the pre-extraction inline formula (10 input sets) | Behaviour unchanged |
| 16 | When the window is no wider than the work area, X always lands between the left and right margins | Invariant |
| 17 | Repeated calls with the same input give the same result | Pure function, no state |

Design trade-off: every assertion goes through the pure function — **no GUI is started, no real monitor is required**; no layout framework was introduced,
only the 3-line formula moved into a 47-line static class.

## 5. Whether production code was changed, and why

**Changed, but behaviour is unchanged.** The reason belongs to the "explicitly stated payoff" category listed in the task brief:

- The status quo cannot be tested: the formula is inline in `OpenTilePalette()` and depends on `this.Right` / `this.Top` / `pal.Width` /
  `Screen.FromControl`, so no assertion is possible away from a real window;
- The extraction cost is very low (47 lines, zero new dependencies), and it is isomorphic to the existing `FeedbackLogPlacement`, adding no architecture concept;
- Payoff: the three magic numbers (8 / 24 / 90) are gathered and named, and the counter-intuitive fact "no left/right flip" is written into the comment and the docs,
  and the 17 boundary assertions can regress long-term.

**Unchanged**: the placement strategy (hug the right and overlap 24, no flip, right/bottom-aligned degeneration), the three offsets 8/24/90, the screen selection of `Screen.FromControl`,
and the order of `Show` and `Location`.

### 5.1 Actual diff

```
 mapedit/src/ntl-mapedit/EditorForm.cs           |   2 +   4 -     (5 lines -> 2 lines)
 mapedit/src/ntl-mapedit/MapeditSelfTest.cs     | 136 +   0 -     (17 assertions)
 mapedit/src/ntl-mapedit/TilePalettePlacement.cs| new, 47 lines
```

`EditorForm.cs` after the change (`EditorForm.cs:1730-1732`):

```csharp
        pal.Show(this);
        // Placement: hug the editor's right edge and overlap by 24px, then clamp the whole window into the working area of the screen holding the main window (algorithm and boundaries: TilePalettePlacement).
        pal.Location = TilePalettePlacement.Compute(Bounds, pal.Size, Screen.FromControl(this).WorkingArea);
```

Equivalence: `Bounds.Right` equals the old `Right`, `Bounds.Top` equals the old `Top`, and `pal.Size` equals the old `pal.Width/Height`.
`TilePalettePlacement.Compute` reproduces the three expressions bit for bit (same `Math.Min(Math.Max(...))` order and identical magic numbers).

## 6. Actual verification results (run this round, not historical data)

| Check | Baseline before | This round | Verdict |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 64 PASS / 0 FAIL / 0 SKIP | **81 PASS / 0 FAIL / 0 SKIP** | +17, exit 0 |
| Full selftest | 889 PASS / 0 FAIL / 1 SKIP | **906 PASS / 0 FAIL / 1 SKIP** | +17, exit 0; the only SKIP is still `roomref14 ch4` |
| `--filter roomrefs` | 133 PASS / 1 SKIP | **133 PASS / 1 SKIP**, `paletteplace:` hits 0 | No leakage outside the group |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 errors / 16 warnings | **0 errors / 16 warnings** | Unchanged |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 errors / 41 warnings | **0 errors / 41 warnings** | Unchanged |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS** (exit 0) | Unchanged |

Commands (repository root):

```
$env:DOTNET_ROOT = C:\Users\doge_e\.dotnet
C:\Users\doge_e\.dotnet\dotnet.exe build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe build gui/Neutraled.Gui.csproj -c Release
C:\Users\doge_e\.dotnet\dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <game root>\chapter1_windows\data.win <temp workDir> [--filter <group>]
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\verify-fast.ps1
```

**Pitfall log (important)**: after building only the `mapedit` project and then directly running the selftest from `gui\bin\Release\...\ntl-gui.dll`,
it reads the **old** `ntl-mapedit.dll` (the selftest reported 64 PASS and not a single new assertion ran). You must **build mapedit first,
then build gui** (the gui build copies the new `ntl-mapedit.dll` into `gui\bin\Release\net9.0-windows\`),
or use the artifacts under `mapedit\src\ntl-mapedit\bin\Release\...` directly. This round re-ran in that order
and checked the mtime of `gui\bin\Release\net9.0-windows\ntl-mapedit.dll`.

Evidence logs: `out\Neutraled2\tile-palette\` (`group-ui-feedback.log`, `full-selftest.log`, `group-roomrefs.log`, `verify-fast.txt`).

## 7. Uncovered scenarios and the next recommendation

### 7.1 Not covered

1. **Real GUI visual check**: nobody actually opened the palette to see whether it hugs the editor's right side, overlaps by 24px, and has pleasant margins.
   Pure-function assertions can only guarantee the coordinate arithmetic, not that it "looks right".
2. **Real high DPI (125% / 150%)**: task 07 already proved that `Size`, `Bounds`, and `WorkingArea` are all physical pixels,
   and this algorithm only does integer arithmetic, so it should hold under scaling; but there is still no measurement.
3. **Real multi-screen / cross-screen move**: the screen selection of `Screen.FromControl(this)` has not been measured; the arithmetic for a negative-coordinate work area is covered by the pure function,
   but the actual `WorkingArea` value of a real secondary screen is unverified.
4. **Visibility of `Show` before `Location`**: the theoretical jump has not been measured.

### 7.2 The most worthwhile reliability issue to tackle next

**"Recompute the placement after the window is shown, when DPI changes / the window moves across screens"** —— this is the **same single gap shared by** `FeedbackLogDialog` (the last section of task 07)
and `TilePaletteDialog` (this task): both compute the position once at open time, and after moving to another
screen with a different scale they do not re-clamp, so in theory it can end up outside the work area. Fixing both at once has a clear payoff (not pulling a framework in for a single branch);
the approach is to give both dialogs the same `OnDpiChanged` hook that re-invokes their respective Placement pure function —— the pure functions are already in place,
so the cost is only the wiring plus one manual verification step.

Second choice: the jump caused by computing the position after `pal.Show` (it must first be confirmed whether `Size` is already fixed before `Show`); both items are best done after there is
observation on real high DPI / dual screens.

## Appendix: protection-boundary check (actually inspected before finishing this round)

- `bin/ntl-gui.exe` not overwritten (64,185,267 B, 2026-11-19 22:05:20).
- Save files `C:\Users\doge_e\AppData\Local\DELTARUNE\filech*` mtimes are all old values; `dr.ini` not rewritten.
- The user's untracked files `docs/REVIEW_BUNDLE_CACHE_FP.md` and `index/entities.json` not read, not modified, not committed.
- No system display settings changed; test fixtures live in the isolated directory `out\Neutraled2\tile-palette-work*`.
- Not pushed, no tag, no official release performed.
