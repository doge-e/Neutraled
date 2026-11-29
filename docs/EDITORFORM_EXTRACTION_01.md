# EditorForm phase 1 responsibility extraction: room thumbnail cache (P1-7)

- Repository: `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled`
- Baseline HEAD: `c778d77` (`c778d772f1489175c1f3f81aec428b648727b6b8`)
- This round extracts a single responsibility only; it does not rewrite the `EditorForm` architecture and does not continue with a second responsibility.

## 1. The chosen responsibility and the basis for its boundary

### 1.1 The four blocks covered by the `ui-feedback` group, and where the production code actually lives

| Responsibility | Production code location | What is left in `EditorForm` |
| --- | --- | --- |
| Menu help | `mapedit/src/ntl-mapedit/MenuHelp.cs` (120 lines, static table + `Apply`) | Only the one-line wiring `MenuHelp.Apply(ms.Items)` (`EditorForm.cs:570`) |
| Feedback queue | `mapedit/src/ntl-mapedit/FeedbackBar.cs` (270 lines, standalone control) | The `_feedbackBar` field, the one-line `PushFeedback` forwarder (`EditorForm.cs:1143-1147`), and the window-position clamping in `OpenFeedbackLog` (`1150-1175`) |
| Room thumbnails | `RoomRender.RoomThumbnail` (rendering, a standalone static method) | **Cache + content hash + capacity eviction + disposal, about 80 lines** (old `EditorForm.cs:1177-1257`) |
| Brush history | `mapedit/src/ntl-mapedit/BrushTools.cs` (`BrushHistory` / `NativeTileBrush`) | The `_brushThumbs` cache + `BrushThumb` + `DisposeBrushThumbs`, about 40 lines |

So "create one ui-feedback class named after the group" is wrong: the core of three of the blocks already lives outside `EditorForm`; what can be extracted is the **cache/lifetime** logic that still remains inside it.

### 1.2 Why "room thumbnail cache"

- It is the only one of the four where "a complete responsibility still lives inside `EditorForm` and has the smallest dependency surface": the inputs are only `GameData`, `UndertaleRoom` and the set of "rooms still attached to the UI"; the output is one `Bitmap`; it never touches `Selection`, the undo stack, command dispatch or file-role classification.
- The brush thumbnail cache is similar but heavier: `BrushThumb` depends on the private `MakeTileThumb` (`EditorForm.cs:1469`), and that in turn is used by the tile list rows (`1524`), so extraction would require injecting a render callback — a larger protocol surface.
- The remaining part of the feedback queue is mainly window/screen coordinate computation (`OpenFeedbackLog`); extracting it would just move UI orchestration somewhere else.
- Menu help has only one call left, so there is nothing to extract.

**Boundary**: this round moves only the "thumbnail cache" — not the rendering implementation in `RoomRender` (it stays in `RoomRender`), and not the room list row model (`RoomRow` / drag and drop / group headers stay in `EditorForm`).

## 2. Dependencies before and after the refactor

### Before the refactor

```
EditorForm
  ├─ _roomThumbs: Dictionary<UndertaleRoom, (long Hash, Bitmap? Bmp)>   // private field
  ├─ RoomContentHash(room)      // 39 lines, FNV-1a over size/layers/instance coordinates
  ├─ RoomThumbFor(room)         // hash equality → RoomRender.RoomThumbnail → evict beyond 260 entries
  └─ DisposeRoomThumbs()        // dispose all bitmaps
On eviction it reads _roomRows (the UI row list) to decide "which rooms are still attached"
```

### After the refactor

```
EditorForm
  ├─ _roomThumbs: RoomThumbCache = new(RoomThumbSize)          // capacity default 260 lives in the class
  ├─ RoomThumbFor(room)          // 4 lines: null short-circuit + Get(game, room, alive)
  └─ RoomThumbAliveRooms()       // exposes _roomRows as IEnumerable<UndertaleRoom?>
        │
        ▼
RoomThumbCache (mapedit/src/ntl-mapedit/RoomThumbCache.cs)
  ├─ Get(game, room, aliveRooms)  // lazy render + hash equality + Trim when over the limit
  ├─ Clear() / Dispose()
  ├─ Count
  └─ static ContentHash(room)     // the former RoomContentHash moved in as-is
        │
        ▼
RoomRender.RoomThumbnail / GameData / UndertaleRoom
```

Dependencies point one way: `EditorForm → RoomThumbCache → RoomRender`. The new class does not know about `EditorForm`, `RoomRow` or `Selection`. When `aliveRooms` is `null`, eviction is skipped, so it can be constructed and called without any UI.

## 3. Changed files and diff summary

| File | Change |
| --- | --- |
| `mapedit/src/ntl-mapedit/RoomThumbCache.cs` | **New**, 127 lines / 5,275 B |
| `mapedit/src/ntl-mapedit/EditorForm.cs` | `+9 / −74`; 7,136 → 7,071 lines (LF line count), 366,589 → 364,009 B |

Concrete changes in `EditorForm.cs`:

1. The `_roomThumbs` field changed from `Dictionary<UndertaleRoom, (long Hash, Bitmap? Bmp)>` to `RoomThumbCache` (`EditorForm.cs:30-31`).
2. Deleted `RoomContentHash` (39 lines, FNV-1a) → moved into `RoomThumbCache.ContentHash`, with line-for-line identical logic.
3. Deleted the body of `RoomThumbFor` (equality check/render/eviction/exception fallback, 31 lines) → a 4-line forwarder (`1182-1186`).
4. Deleted `DisposeRoomThumbs` (6 lines) → the only call site (when switching files) now calls `_roomThumbs.Clear()` (`1975`).
5. Added `RoomThumbAliveRooms()` (4 lines): `foreach (var row in _roomRows) yield return row.Room;`.

**Unchanged**: `MapeditSelfTest.cs` is untouched (no assertion deleted or weakened); `RoomRender`, `RoomRow`, the room list drawing code, the 260-entry eviction threshold and `RoomThumbSize = 32` all stay as they were.

## 4. Test results and comparison with the baseline

| Item | Baseline (`c778d77`) | After the change | Verdict |
| --- | --- | --- | --- |
| `--filter ui-feedback` | 29 PASS / 0 FAIL / exit 0 | 29 PASS / 0 FAIL / exit 0 | Matches |
| Full suite (no `--filter`) | 854 PASS / 0 FAIL / 1 SKIP / exit 0 | 854 PASS / 0 FAIL / 1 SKIP / exit 0 | Matches |
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 errors | 0 errors (16 warnings, all pre-existing) | Matches |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 errors | 0 errors (2 CS1998 warnings, pre-existing) | Matches |
| `tools/verify-fast.ps1` | 3/3 PASS | 3/3 PASS | Matches |
| `git status` | Only 2 user untracked files | Same + this round's 2 changes | Not polluted |

The full-suite log for this round is at `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\extraction-01-full.log` (916 lines).

### 4.1 Reconciling the SKIP difference (Phase 0 conclusion)

The "1 SKIP before the task, 0 SKIP after the task" in the task brief **is a counting-method error, not a change in test semantics**:

- The previous count used `Select-String -Pattern '^SKIP '` (start of line), but the self-test output indents SKIP lines with two spaces (`  SKIP …`), so it counted 0; matching `SKIP` instead gives **1** at both points in time.
- The only SKIP: `  SKIP roomref14 ch4: no room_dw_church_darkbell in the data, so the assertion that resolves the numeric index back to a room did not run`.
  The decision is at `mapedit/src/ntl-mapedit/MapeditSelfTest.cs:2523-2532` (file 3,314 lines / 240,318 B): the Rooms of the ch4 `data.win` (134,011,566 B, mtime 2026-11-19 16:48:56) contain no such room, `roomDarkbell14 == null` ⇒ a stable SKIP. It is unrelated to the group wrapping and to this extraction.
- No assertion is missing or duplicated: summing the 20 groups gives 854 = the full-suite 854 (a missing wrap would be lower, a duplicate would be higher); `c778d77`'s diff for `MapeditSelfTest.cs` deletes only 1 line (changing `Run(src, workDir)` to call the overload).

## 5. Whether coupling really decreased, and the added maintenance cost

**Reduced**:

- `EditorForm` no longer knows "when a thumbnail should be redrawn" (the content-hash rule), "when to dispose", or "who gets cleared past how many entries" — that knowledge is concentrated in the 127-line `RoomThumbCache`.
- The `Bitmap` lifetime moved out of the `Form`'s private dictionary; the new class can be constructed and called outside the UI (`aliveRooms` may be `null` to skip eviction).
- The duplicated "hash equality + dispose the old bitmap when replacing it" code now exists in only one place.

**Coupling that was not eliminated**:

- The caller still has to know that "alive = all rows of the room list" and provide it explicitly through `RoomThumbAliveRooms()`; this protocol is deliberately kept rather than hidden inside the new class as a reverse dependency on `EditorForm`.
- `Get` requires the caller to pass `GameData` (it previously read `_doc.Game` directly).

**Added maintenance cost**: one more public type, one more callback parameter, one more cross-file jump; the class's XML doc comment and the `EditorForm` field comment already state that "bitmap lifetime belongs to `RoomThumbCache`".

**Line count**: `EditorForm.cs` shrinks by a net 65 lines (7,136 → 7,071). This is not this round's success criterion — the success criterion is that the "thumbnail cache" becomes a class with a single responsibility that can be verified independently.

## 6. Next best candidate

- **Candidate A (recommended): `BrushThumbCache`** — extract `_brushThumbs` (`EditorForm.cs:29`), `BrushThumb` (`1652-1679`) and `DisposeBrushThumbs` (`1690-1698`) into a class isomorphic to this one, with `Func<BrushHistory.Entry, Bitmap?>` injected as a dependency (implemented by the private `MakeTileThumb`). Rationale: isomorphic to this extraction and low risk; the `ui-feedback` group already covers `BrushHistory` semantics, so the same group can be used as a direct regression afterwards.
- **Candidate B: the object thumbnail cache `_thumbs` + `ThumbFor`** (`EditorForm.cs:1432-1441`, cleanup at `1930` and `7067`). Smaller and more cohesive, but not covered by the `ui-feedback` group.
- **Candidate C: the window-position clamping of `OpenFeedbackLog`** (`EditorForm.cs:1162-1173`) → a pure function `FeedbackLogPlacement` that touches no UI state at all; safest but smallest payoff (26 lines unchanged).

Recommendation: do candidate A next; this round stops here, pending review.
