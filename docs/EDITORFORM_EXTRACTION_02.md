# EditorForm phase-2 responsibility extraction: brush thumbnail cache (P1-13)

- Repository: `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`
- Baseline HEAD: `257e500` (`257e500d3b11e288f5ef154911dcb71461dff3e8`), branch `main`, `ahead 7`
- This round first audits phase 1's `RoomThumbCache` (no high-risk defect found, production logic unchanged), then extracts exactly one responsibility: the brush thumbnail cache (`BrushThumbCache`). `EditorForm` is not split in bulk.

## 1. RoomThumbCache audit conclusion and behaviour-test coverage

### 1.1 Equivalence with the pre-extraction code (evidence from the actual diff)

`git show 257e500 -- mapedit/src/ntl-mapedit/EditorForm.cs` shows the extraction was a **line-by-line move**: `RoomContentHash` (39 lines of FNV-1a) became `RoomThumbCache.ContentHash` unchanged, and the whole "hash equality → render → evict on overflow → release the old bitmap" block of `RoomThumbFor` went into `Get` unchanged. The only semantic difference: the new code writes the eviction condition as `if (_cache.Count > _capacity && aliveRooms != null)`, skipping eviction when `aliveRooms == null`; whereas `EditorForm.RoomThumbFor` always passes `RoomThumbAliveRooms` (non-null, `EditorForm.cs:1186`), so **the UI path behaves exactly the same**.

### 1.2 Does the resource ownership hold up

- `RoomRender.RoomThumbnail` (`mapedit/src/ntl-mapedit/RoomRender.cs:61-68`) **creates a new Bitmap** through `RenderScaled` every time, never enters a cache and is shared with nothing else ⇒ the cache's `Dispose` cannot damage anyone else's bitmap.
- Equality key: reflecting over `UndertaleModLib.Models.UndertaleRoom` in `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\UTMT\UndertaleModLib.dll`, `Equals` / `GetHashCode` / `ToString` are all `NOT declared (inherited)` ⇒ not overridden. The `Dictionary` default comparer is reference equality, consistent with the `HashSet<UndertaleRoom>(ReferenceEqualityComparer.Instance)` test in `Trim`, so **there is no "cache compares by value, eviction compares by reference" inconsistency**.
- `Clear()` `Dispose`s each entry and then empties the map; `Dispose() => Clear()` is idempotent; `Get` still works after `Dispose` (lenient semantics, it does not throw).

### 1.3 Three known but deliberate semantics (recorded only, not fixed)

| Semantics | Behaviour | Why it is not changed |
| --- | --- | --- |
| Render failure caches `null` | After `catch { bmp = null; }` it writes `(hash, null)`; when the content is unchanged it is not retried | Prevents retrying the same failure every frame; the old bitmap is already released, so nothing leaks |
| Live rooms > capacity | Capacity only evicts entries "not in the alive set"; live entries may exceed 260 | Evicting live entries = the player sees thumbnails repeatedly vanish and redraw; capacity constrains only historical leftovers |
| `aliveRooms == null` | Eviction is skipped and the cache only grows | A UI-less scenario (selftest/script) has no "room list"; this is by design |

**Conclusion: there is no high-risk resource-lifecycle defect, so `RoomThumbCache` production logic is not modified.** Only behaviour tests are added (see 1.4).

### 1.4 New behaviour tests (13 items, `thumbcache:`)

They sit in the `ui-feedback` group (group range `mapedit/src/ntl-mapedit/MapeditSelfTest.cs:1953-2165`), inserted starting at `2035`, building a small-capacity instance with `using var cache = new RoomThumbCache(16, 2)`:

- Hit: the first render is generated and cached, an unchanged content reuses the same `Bitmap`, and it still occupies a single entry after replacement (`2057-2064`);
- Invalidation and release: a content change regenerates, and the replaced old bitmap is already released (`2062-2063`);
- Eviction: over capacity only rooms not in the alive list are evicted, evicted bitmaps are released, and live rooms still hit after eviction (`2071-2075`);
- Boundary: live rooms over capacity are not evicted (`2077-2082`), `aliveRooms=null` skips eviction (`2083-2088`);
- Cleanup: `Clear` releases and empties, `Dispose` releases everything and can be called repeatedly (`2067-2068`, `2090-2093`).

"Released" is judged by a local `static bool Freed(Bitmap? bmp)` (`2048-2053`): it touches `bmp.Width`, and an `ArgumentException` counts as disposed. No assertion depends on a game window or a message loop; isolated data is built with `GameData(liveWin)` + `RoomEdit.CreateBlankRoom`.

## 2. Dependency boundary and ownership analysis of BrushThumbCache

### 2.1 Actual structure before extraction

| Element | Location (before) | Description |
| --- | --- | --- |
| `_brushThumbs` | `EditorForm.cs:28-29` | `Dictionary<string, Bitmap?>`, key = `BrushHistory.Entry.Key` |
| `BrushThumb(entry)` | `1652-1679` | Cache lookup; on a miss `MakeTileThumb(entry.Tile)` or `new Bitmap(_doc.Game.Tile(...))`; null is cached too |
| `DisposeBrushThumbs()` | `1690-1698` | On a `data.win` change: `Dispose` each one + clear the history + `BrushBar.SetCurrent(null,null)` + `SetRecent(empty)` |
| `MakeTileThumb(tile)` | `1469-1501` | Crops a 16×16 thumbnail of the tile; **its three callers have different ownership** |

### 2.2 The three callers of `MakeTileThumb` (all with different ownership, they cannot be unified)

1. `EditorForm.cs:1524` `Thumb = MakeTileThumb(tile)` — owned by the tile-list row's `TileRow.` and released with the row.
2. `EditorForm.cs:1637` `current = MakeTileThumb(tile)` — the current brush preview, handed to `BrushBar.SetCurrent` (**which takes over ownership**).
3. Cache — the value returned by `BrushThumb` is owned by `_brushThumbs`; controls only borrow it.

### 2.3 The `BrushBar` ownership contract (why "Clear first, then refresh" is order-safe)

- `SetCurrent(Bitmap?, string?)`: takes ownership, `Dispose`s its own old `_current` first.
- `SetRecent(IEnumerable<(Bitmap?, string)>)`: borrows only, never `Dispose`s.
- `Dispose(bool)`: `Dispose`s only `_current`, never touching the bitmaps inside `_recent`.

So in `DisposeBrushThumbs` the sequence "first `_brushThumbs.Clear()`, then `SetCurrent(null,null)` and `SetRecent(empty)`" has no paint gap within the same UI thread: once the cached bitmaps are released, no control still holds them.

### 2.4 `BrushHistory.Entry` lifetime

`BrushHistory` (`mapedit/src/ntl-mapedit/BrushTools.cs`) holds at most 8 entries and `Record` drops the oldest; an `Entry` stores only `Key`/`Label`/`Native`/`NativeBrush`/`Tile` and holds no `Bitmap`. So "is the cache key still in the history" = `_brushHistory.Find(key) != null`, a reliable eviction criterion; `Entry` itself needs no extra release logic.

### 2.5 Extraction-boundary conclusion

**It can be extracted safely**: rendering stays in `EditorForm` (it needs `_doc.Game` and `MakeTileThumb`), and the cache class only handles "reuse by key / evict on overflow / release uniformly". Injecting `Func<BrushHistory.Entry, Bitmap?>` is a direct mapping of the real call relationship, not an attempt to match `RoomThumbCache`'s shape:

- `RoomThumbCache`'s key is an `UndertaleRoom` reference + content hash (a content change must repaint);
- `BrushThumbCache`'s key is a `string` (`BrushHistory.KeyOf` already packs tileset/id/flags into the key, so the content is stable by nature).
The two have different semantics for "when should this be repainted", so they are **not force-merged into a single generic class**.

## 3. Changes actually implemented and the reasons

### 3.1 New `mapedit/src/ntl-mapedit/BrushThumbCache.cs` (72 lines / 2,856 B)

```
public sealed class BrushThumbCache : IDisposable
  BrushThumbCache(Func<BrushHistory.Entry, Bitmap?> render, int capacity = 64)
  int Count
  Bitmap? Get(BrushHistory.Entry entry, Func<string,bool>? alive = null)
  void Clear()
  void Dispose()   // => Clear()
```

- `Get`: a hit is returned directly; a miss calls `render` (exceptions are swallowed and null returned), and it **evicts first, then writes** (the same order as the old `BrushThumb`'s "clear the absent ones when over the limit"); null is cached too, to avoid retrying failed entries every frame.
- `Trim(alive)`: deletes only entries where `alive(key) == false` and `Dispose`s their bitmaps.
- `capacity = 64`: the history holds only 8 entries; 64 is the headroom for "switching brushes back and forth within one file", and it also guarantees no unbounded growth before `Clear` when the file changes.

### 3.2 `EditorForm.cs` changes (+11 / −18; 7,071 → 7,064 lines, 364,009 → 363,950 B)

| Location | Change |
| --- | --- |
| `EditorForm.cs:29` | Field `Dictionary<string, Bitmap?> _brushThumbs` → `private readonly BrushThumbCache _brushThumbs;` |
| `204` | First line of the constructor: `_brushThumbs = new BrushThumbCache(MakeBrushThumb);` (a field initializer cannot reference `this`, hence the constructor) |
| `1653` | `BrushThumb(entry)` shrinks to a one-line forward: `_brushThumbs.Get(entry, key => _brushHistory.Find(key) != null)` |
| `1656-1673` | New `MakeBrushThumb(entry)`: native brushes go through `_doc.Game.Tile(...)` and copy with `new Bitmap(shared)` (`GameData.Tile` returns an internal shared bitmap and the cache will `Dispose` its own copy, so a copy is mandatory); legacy tiles go through `MakeTileThumb`; exceptions return null |
| `1685-1691` | The manual `Dispose` loop in `DisposeBrushThumbs` → `_brushThumbs.Clear();`; the rest (clear the history, `SetCurrent(null,null)`, `SetRecent(empty)`) is kept |

**Unchanged**: `MakeTileThumb` itself, the tile-list row `TileRow`, `BrushBar`'s ownership contract, the history limit of 8, the thumbnail size and render parameters, and the eviction threshold constant (64 exists only as the new class's default).

### 3.3 Test additions (`MapeditSelfTest.cs` +100 lines / 0 deletions)

All are new assertions inside the `ui-feedback` group; no existing assertion is deleted or modified:

- `thumbcache:` 13 items (section 1.4);
- `brushcache:` 6 items (`2128-2163`): the same key renders only once (a `renders` counter proves the hit), different keys each render, over capacity evicts entries not in the history and keeps those still in it, evicted bitmaps are released, `Clear` releases and empties, `Dispose` can be called repeatedly. The `Freed` check is the same as above.

> Problem found and fixed during the run: the `brushcache` block was initially inserted after the closing brace of the `ui-feedback` group (outside the group), so other groups such as `--filter roomrefs` also ran those 6 assertions, breaking "per-group sums = the full run". The block was moved inside the group (starting at `2128`, the group closing at `2165`); `roomrefs` is back to the baseline 133 PASS and `ui-feedback` is still 48. The test content is unchanged.

## 4. Complete test results and comparison with the baseline

Baseline: `c778d77` full run 854 PASS / 0 FAIL / 1 SKIP; `ui-feedback` = 29 PASS; `roomrefs` = 133 PASS (`docs/TESTABILITY_SPRINT.md` and `out\Neutraled2\testability-sprint\groups-and-full.txt`).

| Item | Baseline | This round | Conclusion |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 29 PASS / 0 FAIL / exit 0 | **48 PASS / 0 FAIL / exit 0** | 29 + 19 new |
| `--filter roomrefs` | 133 PASS / 0 FAIL / exit 0 | **133 PASS / 0 FAIL / exit 0** | Unaffected (re-checked after fixing the group position) |
| Full run (no `--filter`) | 854 PASS / 0 FAIL / 1 SKIP / exit 0 | **873 PASS / 0 FAIL / 1 SKIP / exit 0** | 854 + 19 |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 errors | **0 errors / 16 warnings** (all pre-existing) | Consistent |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 errors | **0 errors / 2 CS1998 warnings** (`gui/MainForm.cs:1233`, `1406`, pre-existing) | Consistent |
| `tools/verify-fast.ps1` | 3/3 PASS | **3/3 PASS / exit 0** | Consistent |
| Assertions deleted | — | **0** (`git diff --numstat`: `MapeditSelfTest.cs +100 / −0`) | Not weakened |

- The only SKIP is still `  SKIP roomref14 ch4: room_dw_church_darkbell is missing from the data…` (the ch4 `data.win` lacks that room; it skips stably and is unrelated to this change).
- Full log: `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\extraction-02\full-selftest.log`; `verify-fast` output: `…\extraction-02\verify-fast.txt`; fixture workdir: `…\extraction-02-work\`.
- Command: `$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'`, `C:\Users\doge_e\.dotnet\dotnet.exe gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test <game root>\chapter1_windows\data.win <workDir> [--filter <group>]`.

## 5. New maintenance cost, remaining risk, and whether to continue

**Complexity removed**:
- `EditorForm` no longer owns the three concerns "brush thumbnail dictionary + when to evict + when to Dispose"; the render function (`MakeBrushThumb`) and the cache policy are separated.
- "Render each key only once", "cache null too to prevent retries" and "release uniformly when the file changes" became explicit contracts of the new class, locked by 6 tests.

**New cost**: one more public type, one cross-file jump, and one `Func` callback parameter; `MakeBrushThumb` and `MakeTileThumb` are now two methods (slightly less readable, but the ownership comments are clearer).

**Remaining risks** (all acceptable):
1. A render failure caches `null` ⇒ the same brush is not retried within the file's lifetime (same as the old behaviour; `Clear` resets it when the file changes).
2. `BrushBar.SetRecent` borrows bitmaps: if someone later releases a cached bitmap separately after `SetRecent` without refreshing the control, it dangles — currently the only release point is `DisposeBrushThumbs`, and the order is "clear the cache first, then the controls", an order enforced by both comments and tests.
3. `capacity = 64` is an empirical value (the history holds only 8); even lowering it causes no correctness problem, only more repaints.

**Is it worth continuing**: yes, but **do not reach further into `EditorForm`'s core editing logic (Selection/undo/command dispatch)**. Remaining low-risk candidates:
- Candidate A (recommended): the object thumbnail cache `_thumbs` + `ThumbFor` (the two `Clear` sites at `EditorForm.cs:1923` and `7060`), isomorphic to this change.
- Candidate B: the window-position clamping in `OpenFeedbackLog` (`1162-1175`) → a pure function, the safest but low payoff.
- Not recommended for now: moving `MakeTileThumb` as well — its three callers have different ownership, and moving it would mean passing more context.

## 6. Final Git state and local commit information

- Commit message: `refactor(mapedit): extract the brush thumbnail cache as BrushThumbCache (EditorForm responsibility extraction 02)`
- Commit contents (3 files, excluding the user's untracked files):
  - `mapedit/src/ntl-mapedit/BrushThumbCache.cs` (new)
  - `mapedit/src/ntl-mapedit/EditorForm.cs` (+11 / −18)
  - `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` (+100 / −0)
  - plus this document `docs/EDITORFORM_EXTRACTION_02.md`
- Working tree before the commit: `main`, baseline `257e500`, `ahead 7`; the two user untracked files `docs/REVIEW_BUNDLE_CACHE_FP.md` and `index/entities.json` were untouched throughout and were not included in the commit.
- Not pushed, no tag; `bin/ntl-gui.exe` not overwritten, the official release directory not modified, and the save files / `dr.ini` / user Mods / `mods.off` / user index untouched.
