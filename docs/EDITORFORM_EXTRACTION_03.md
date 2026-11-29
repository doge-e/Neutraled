# EditorForm responsibility extraction 03: object thumbnail cache audit

This round is audit-only; the only production-code change is fixing one **confirmed resource-lifetime defect** (object thumbnail bitmaps are not released when the document changes). No responsibility extraction is done.
All line numbers refer to the files after this round's changes; positions before the change are marked separately as "before-change".

## 1. Baseline and Git status

| Item | Value |
| --- | --- |
| Branch / HEAD | `main` / `f76791b` (`f76791b39edf3fdc1e8c25bfe8915116cf333217`) |
| Difference from remote | `git rev-list --left-right --count origin/main...main` = `0  8` (remote 0, local ahead 8; no fetch, no push this round); `main...origin/main [ahead 8]` |
| remote | `git@github.com:doge-e/Neutraled.git` |
| Working tree | Before this round started, only two untracked user files: `docs/REVIEW_BUNDLE_CACHE_FP.md`, `index/entities.json` (never read or written throughout; not included in any commit) |
| Test fixture | `out\Neutraled2\extraction-03-work\` (temporary directory outside the repo); logs `out\Neutraled2\extraction-03\` |

The actual commits from the two previous stages were re-verified as required (`git show`, not just the reports):

- `257e500` extracts `RoomThumbCache`: `EditorForm.cs` only deletes the old implementation and updates call sites; the cache logic is moved over line by line.
- `f76791b` extracts `BrushThumbCache`: a new 72-line class plus +100 lines of assertions in `MapeditSelfTest.cs` (`thumbcache:` 13 entries / `brushcache:` 6 entries, all inside the `ui-feedback` group).
- Neither commit touches test infrastructure outside `mapedit/src/ntl-mapedit/`, and neither relaxes any existing assertion.

Protected-object check results: `bin/ntl-gui.exe` was not overwritten (64,185,267 B, mtime 2026-11-19 22:05:20); nothing entered the official release directory; no changes to saves, `dr.ini`, `Mods`, `mods.off/`, the user index, or survey snapshots; nothing pushed and no tag created.

## 2. Audit evidence and defect assessment

### 2.1 Correspondence between cache keys and "object content changes"

- **Verified fact**: `EditorForm.cs:80` declares `private readonly Dictionary<UndertaleGameObject, Bitmap?> _thumbs`; the key is the **object reference** of `UndertaleGameObject` (`UndertaleGameObject` does not override `Equals/GetHashCode`, so the default Dictionary comparer is reference equality). Lookups happen in `ThumbFor` (`EditorForm.cs:1433-1442`): a hit returns directly, and only a miss renders and inserts. **There is no content hash and no replacement logic**.
- **Verified fact**: a repository-wide search for `.Sprite\s*=` finds no assignment to `UndertaleGameObject.Sprite` (the hits are `BattleData.cs:895/899`, background layers at `EditorDocument.cs:1244/1839`, `FaceMap.cs:213`, `RoomEdit.cs:1034`, and text/other fields at `BattleEditDialog.cs:779`). Object definitions inside `EditorForm.cs` are read-only; only instance (`GameObject`) coordinates/parameters are edited.
- **Inference (conclusion)**: with the current editing capabilities, "the sprite changed but the thumbnail did not refresh" cannot happen, so this is not a defect. If object-definition editing (changing sprite/frame index) is added in the future, `_thumbs` must gain content-hash invalidation, otherwise **stale thumbnails** will appear — this is a future risk that is **not fixed, only recorded** this round.
- **Verified fact**: `_objects` is rebuilt only in `LoadDocument` (`EditorForm.cs:1931-1932`: `_objects.Clear(); _objects.AddRange(game.Data.GameObjects);`). `RebuildObjectList` (starting at `EditorForm.cs:2227`, shifted down from the before-change `2219` because of this round's insertion) rebuilds only the row list and does not clear `_thumbs` — which is correct: the set of object definitions is unchanged, and adding/removing rows by filter does not affect the reference keys.

### 2.2 Hit, invalidation, replacement, failure retry

- **Hit**: `EditorForm.cs:1436` `if (_thumbs.TryGetValue(obj, out var cached)) return cached;` (`null` also counts as a hit, see below).
- **Invalidation**: only the two cleanup points on document change / window close (2.4); no invalidation by content, no per-entry invalidation.
- **Replacement**: none. Once a key is written, it is never overwritten by a new value.
- **Failure semantics**: at `EditorForm.cs:1437-1440` a render exception is swallowed into `null` and `null` is **cached**, so after a failed render that object is never retried for the lifetime of the current document. This matches `RoomThumbCache` (which caches `(hash, null)`) and exists to avoid retrying every frame. **Assessment**: deliberate design, not a defect; the cost is that a transient failure (for example, a texture that has not finished loading) leaves that object blank for the whole document. In MER, object textures come from an already loaded `GameData`, so a "ready later" case does not exist, and this is **left unfixed for now**.

### 2.3 Bitmap creation, sharing, borrowing, and release ownership

- **Verified fact**: `RoomRender.Thumbnail` (`mapedit/src/ntl-mapedit/RoomRender.cs:563-575`) first calls `gd.Frame(spr, 0)` to fetch the texture frame, then performs `new Bitmap(w, h, PixelFormat.Format32bppArgb)` + `DrawImage`; **every call creates a new standalone bitmap** that shares neither pixels nor handles with the `GameData` texture cache.
- **Conclusion**: `_thumbs` is the sole owner of these bitmaps, so disposing them does not harm `GameData`; `DrawObjectRow` (`EditorForm.cs:1406-1431`, which fetches the thumbnail at `1413` and draws it inside the 28×28 box at `1414`) only borrows — it never holds or disposes. Ownership is clear.

### 2.4 Cleanup paths: two call sites, one with the wrong order (**the defect fixed this round**)

- **Defect (verified fact)**: before the change, `EditorForm.cs:1923-1925` (inside `LoadDocument`, after `_doc` is swapped):

  ```csharp
  _thumbs.Clear();
  // drop thumbnails of the previous document
  foreach (var b in _thumbs.Values) b?.Dispose();
  ```

  Calling `Clear()` before iterating `Values` ⇒ the dictionary is already empty during the iteration, so the loop body never executes ⇒ **every object thumbnail bitmap of the previous document leaks**. Every `data.win` swap (chapter switch, opening another file, reload) leaves the thumbnails rendered at that moment (only visible rows are covered, dozens to hundreds of 28×28 ARGB bitmaps plus GDI handles) in the process as a batch.
- **Contrast (verified fact)**: before the change, `EditorForm.cs:7059-7060` (`Dispose(bool)`) had the correct order: `foreach ... Dispose()` first, `_thumbs.Clear()` after. The same logic written twice with only one correct copy is exactly the classic regression caused by relying on people to remember the order.
- **Other paths checked**:
  - Edit operations (add/remove/modify instances, change layers, undo/redo) do not touch `_thumbs`: thumbnails depend only on object definitions and sprites, not on room content.
  - Exception path: if `new GameData(path)` (`EditorForm.cs:1916`) throws inside `LoadDocument`, neither `_doc?.Dispose()` (`1917`) nor the thumbnail cleanup runs ⇒ the state stays consistent as "old `_doc` + old `_thumbs`", and a new document never gets the old images; `_doc?.Dispose()` runs before the thumbnails are released, but the thumbnails are standalone bitmaps (2.3) and are unaffected.
  - `_thumbs` has no `Remove`, no capacity cap, and no alive eviction (unlike room thumbnails, the object definition set = `Data.GameObjects` is fixed and bounded, so no capacity control is needed).

### 2.5 Existing self-test coverage

- The `ui-feedback` group contains `thumbcache:` (13 room cache entries) and `brushcache:` (6 brush cache entries, including "the evicted bitmap has been disposed" and "Clear disposes and empties the entries"), and **no object thumbnail cache test at all**. Reason: `_thumbs`/`ThumbFor` are private members of `EditorForm`, and `mapedit-test` does not construct an `EditorForm` (which needs a full `GameData` + a message loop), so it cannot assert in isolation. ⇒ before the fix this leak had **no regression protection**; this is a genuine test blind spot.

## 3. Whether to change code, and the rationale

**Conclusion: fix the defect, do not extract.**

- It meets stage-three criterion 1 (a confirmed, reproducible resource-lifetime defect): the ordering bug in 2.4 is deterministic — whenever `_thumbs` is non-empty and the document changes, it always leaks; and the second implementation of the same logic is correct, showing that this was a typo rather than a design decision.
- **`ObjectThumbCache` is not extracted**, because:
  1. The whole logic is only three steps — "hit / render and cache / release everything" — about 10 lines, with none of the new semantics such as invalidation, capacity, or alive filtering;
  2. Extracting it would create a third nearly isomorphic class after `RoomThumbCache` and `BrushThumbCache`, **increasing** duplication rather than reducing it;
  3. The task states explicitly "stop extracting when the payoff is insufficient; do not manufacture refactors just to complete a task". If object thumbnails later need content-hash invalidation (the future risk in 2.1) or capacity control, extraction will have a clear payoff then.
- Fix approach: consolidate "Dispose first, then Clear" into a **single entry point** `DropObjectThumbs()` shared by both call sites, so the correct order no longer depends on both places being written correctly.

## 4. Actual diff summary

`mapedit/src/ntl-mapedit/EditorForm.cs`: **+12 / −5** (7,064 → 7,071 lines, 364,276 B; the `\n` count uses the same convention as `ReadAllLines`).

- Added `EditorForm.cs:1444-1452`:

  ```csharp
  /// <summary>
  /// Releases and clears the object thumbnails. Shared by the data.win swap (<see cref="LoadDocument"/>)
  /// and window close; the order must be "Dispose first, then Clear" — the reverse order clears
  /// the dictionary first and leaves the disposal loop with no bitmaps at all.
  /// </summary>
  private void DropObjectThumbs()
  {
      foreach (var b in _thumbs.Values) b?.Dispose();
      _thumbs.Clear();
  }
  ```

- `LoadDocument` (`EditorForm.cs:1933`): before-change 3 lines (`_thumbs.Clear();` + comment + `foreach`) → `DropObjectThumbs();`.
- `Dispose(bool)` (`EditorForm.cs:7067`): before-change 2 lines (`foreach` + `_thumbs.Clear()`) → `DropObjectThumbs();`.
- After the change, `_thumbs.Clear()` appears in the whole file only inside `DropObjectThumbs` (`grep -n "_thumbs\."` hits: `1436` read, `1450/1451` method body; call sites `1933`, `7067`). Cache semantics, render parameters (`28`), and the failed-render `null` caching behavior are all unchanged.

## 5. Test results and uncovered risks

Actual commands (`$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`):

| Step | Command | Result |
| --- | --- | --- |
| mapedit Release | `dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release` | exit 0, 0 errors, 16 warnings (all pre-existing) |
| GUI Release | `dotnet build gui/Neutraled.Gui.csproj -c Release` | exit 0, 0 errors, 41 warnings (including pre-existing builder/mapedit warnings; the GUI itself still has two CS1998 warnings at `gui/MainForm.cs:1233` and `:1406`) |
| Group | `ntl-gui.dll mapedit mapedit-test <game root>\chapter1_windows\data.win <work> --filter ui-feedback` | **48 PASS / 0 FAIL / 0 SKIP**, exit 0 (baseline 48) |
| Group | same as above with `--filter roomrefs` | **133 PASS / 0 FAIL / 1 SKIP**, exit 0 (baseline 133 / 1 SKIP) |
| Full run | same as above without `--filter` | **873 PASS / 0 FAIL / 1 SKIP**, exit 0, last line `MAPEDIT-TEST PASS`, matching the baseline |
| Quick verification | `tools/verify-fast.ps1` | 3/3 PASS, exit 0; api fingerprint `685abc4d36f9cdfc` (same as the baseline) |

The only SKIP is still the pre-existing `roomref14 ch4`: the data has no `room_dw_church_darkbell`.

**Uncovered risks (recorded honestly)**:

1. The leak fix has **no automated test**. `EditorForm` cannot be constructed without starting the full UI, and `_thumbs` is a private field; asserting through reflection + GDI handle counting would introduce flaky dependencies. The current safeguards are "a single implementation + the reason written in a comment + two call sites that can be checked by grep".
2. If someone later bypasses `DropObjectThumbs` and writes `_thumbs.Clear()` directly, the defect can reappear; this should be added to the code-review checklist (`_thumbs` must appear only inside `ThumbFor` and `DropObjectThumbs`).
3. The missing content invalidation in 2.1, the failed-render `null` caching semantics in 2.2, and the absence of a capacity cap are all pre-existing semantics that are **recorded but not fixed**; this round has no evidence that they cause real problems.

## 6. Maintenance-cost change this round

- Code: net +7 lines (one 9-line method + two one-line calls, replacing a 5-line duplicated sequence). The release logic went from "written twice, one copy reversed" to "implemented once, called twice", so the ordering error can no longer be introduced by the second call site.
- Tests: 0 new assertions (it cannot be tested in isolation, see 5), so regression cost did not rise, but no new protection was added either.
- Cognitive cost: down — all mutation points of `_thumbs` converge to `ThumbFor` (write) and `DropObjectThumbs` (release), so a single grep verifies ownership.

## 7. Suggested next priorities

1. **The position-clamping pure function for `OpenFeedbackLog`** (candidate C recorded last round): pure computation, directly assertable inside the `ui-feedback` group — the best value for effort outside this round's "untestable resource management".
2. If further resource-type audits follow: first unify the "testable cache classes" into a form that can take an injected `render` (`BrushThumbCache` already is), then consider whether to add a content hash to the object thumbnail cache — the **trigger condition** is MER gaining object-definition editing; otherwise it should not be done ahead of time.
3. Do not continue pure line-count moving inside `EditorForm` as the next step: this round proves the real risk lies in semantic details (release order), not file length; extracting a class only pays off when it brings testability.
