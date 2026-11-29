# MER Code Workspace (Live Script Editing)

At the top of MER's center area there is a "Map | Code" switch bar; **F8** also toggles between the two sides (the View menu has a matching check item).
The "Code" side is the script editor from the former `Neutraled/studio` moved in here: file tree on the left, editor in the middle, log at the bottom.

## Why It Was Merged In

studio used to be a separate small window with only three panes — "tree + code + log". When editing a mod it often went like this:
"look at an entity / edit dialogue in MER → realize a live script must change → switch windows", with the two programs swapped back and forth.
After the merge: one window shows both the rooms and entities from data.win and lets you edit live scripts, and what a script saves is
**the .ntl/.gml source files under Neutraled/live**, not data.win (the two dirty states do not affect each other).

## Layout

| Area | Content |
| --- | --- |
| Left | Four file-tree roots: `Vanilla Code (read-only) · chN` (the game's own code decompiled from data.win, orange) / `live` (runtime scripts, hot-reloaded after a change) / `mods` (compile-time mods) / `docs` (documentation). The last three roots only pick up `.ntl `.gml `.json `.txt `.md `.ini`, with a recursion depth of ≤6; the vanilla root lists only `.gml` and reads lazily as you expand. Above the tree is the "Filter vanilla code (by file name)" input box. |
| Middle | The editor: line numbers + syntax highlighting + word wrap (on by default) + completion. |
| Bottom | The tail of `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`, polled every 2 seconds; it only auto-scrolls when it was already pinned to the bottom, so older log lines stay readable. |

## Editor

- **Highlighting**: six rules in `CodeSyntax.Build()`, in priority order: comments → strings → keywords → built-in functions → qualified names (`a.b`) → numbers.
  Comments and strings must come first, otherwise an `if` or a number inside a string gets colored again.
  The palette approximates VS Code Dark+ (comments (106,153,85), strings (206,145,120), keywords (86,156,214) Bold,
  built-ins (220,220,170), qualified names (197,134,192), numbers (181,206,168)).
- **Line numbers**: drawn by hand in the left gutter, positioned with `GetFirstCharIndexFromLine` + `GetPositionFromCharIndex`,
  so word wrap, horizontal scrolling, and font-size changes never misalign them.
- **Word wrap**: on by default (decompiled statements are often very long; without wrapping you can only read them by dragging sideways); turning `WordWrap` off switches to two scrollbars.
- **Completion**: pops up on `Ctrl+Space` / `Ctrl+J`. Candidates = built-in functions + the host functions and objects in `Neutraled/api-registry.json`,
  plus `namespace.function` from each mod (after changing a mod, click "Completion" in the toolbar or reopen the workspace to refresh).
- **Font size**: `Ctrl+mouse wheel` (7–22pt).

## Shortcuts

| Key | Action |
| --- | --- |
| F8 | Map ↔ Code toggle |
| Ctrl+N | New script (when the editor has focus; when the file tree has focus it is left to the TreeView) |
| Ctrl+O | Open file |
| Ctrl+S | Save the **current script** (UTF-8 without BOM). Note that on the map side Ctrl+S saves data.win. |
| Ctrl+Space / Ctrl+J | Completion |
| Shift+F6 | Hot reload (writes `Neutraled/reload.flag`; the game reloads live scripts on its next frame, no restart needed) |
| Enter / double-click | Open the selected file in the file tree |

## Vanilla Code (Read-Only Entry)

At the top of the code view's left tree there is an extra root, **Vanilla Code (read-only) · chN** (orange), clearly separated from `live` / `mods` / `docs`.
It comes from **the data.win currently open**, for "read the vanilla logic → change your own scripts accordingly", and never touches data.win itself.

**Export and Cache**

- Toolbar "Export vanilla" → starts a child process in the background, `ntl-gui.exe mapedit dump-code <data.win> <dir>`
  (when called in-process it falls back to `dotnet <dll> mapedit dump-code …`); stdout/stderr are posted line by line to the status bar and the UI does not block.
- Directory = `%APPDATA%\Neutraled\mapedit\vanilla\chN\` (**isolated per chapter**; ch1..ch5 each get their own copy and never overwrite each other),
  and the output is `scripts/ objects/ rooms/ child/ orphan/*.gml` + `index.tsv` + `assets.tsv` + `globals.txt` / `strings.txt` / `functions.txt`.
- Measured on ch2: **3559 files / 14.5 MB / about 40 seconds**. When the export finishes, the tree turns from "not exported" into five subdirectories automatically.

**Staleness Detection (`index.tsv` existing ≠ the tree matches the current data.win)**

The export directory is reused per chapter, while every `--deploy` rewrites `chapterN_windows/data.win` (scripts and the asset index all change).
If it only looked at `index.tsv`, the next time MER opened it would keep using the old tree from the previous export, with no hint anywhere in the UI —
comparing old code against vanilla behavior, or copying an old asset index, is a **silent error**, far harder to notice than a reported one.

So `dump-code` appends the source identity as a few extra lines to `summary.txt` in the same directory (no new file):

| Field | Meaning |
| --- | --- |
| `source` | Absolute path of the data.win used for the export |
| `sourceLength` | Byte size of that file |
| `sourceMtimeUtcTicks` | The file's `LastWriteTimeUtc.Ticks` |
| `sourceSha1` | SHA1 of that file, uppercase 40 hex - the basis of the content check (see below) |
| `sourceChangedDuringExport` | Written as `yes` only when the source file changed during the export (a one-line warning is also printed to stderr); a missing field = never changed |

When MER opens the tree it compares "source path + size + modification time" against the current data.win, then (when the stat matches
and the record carries a usable SHA-1) runs a content check on a worker thread. The result is five states (`VanillaSource.Compare` +
`VanillaSource.ApplyContent` - `Compare` alone never returns Fresh):

- **Suspect (changed during export)** - the export record itself says data.win was modified during this export (`sourceChangedDuringExport=yes`),
  or the field's value cannot be understood (neither `yes/true/1` nor `no/false/0`). The title becomes
  `Vanilla code (read-only) · ch2 · ⚠ changed during export` (red), and two lines are inserted before the subdirectories: `⚠ <reason>` (red) and
  "Cannot be used as code for the current data.win; click "Export vanilla" in the toolbar to export again" (gray), and the tooltip ends with "recommend re-exporting".
  **This state takes precedence over everything else**: even when size, timestamp and SHA-1 all match, it is not judged Fresh - a half-old,
  half-new tree misleads more easily than a plainly old one, and a hash cannot prove which half a given file came from.
  The evidence is a second stat at the moment of export: after writing summary, stat once more, and the marker is set only if the size or mtime changed.
- **Stale** - the path changed, the size changed from A to B, the modification time changed from T1 to T2, or the content check found a different
  SHA-1. The title becomes `Vanilla code (read-only) · ch2 · ⚠ stale` (red), and two lines are inserted ahead of the subdirectories:
  `⚠ Stale: <reason>` (red) and "Click "Export vanilla" in the toolbar to update; ch2 takes about 40 seconds in practice" (gray);
  the same sentence is also at the end of the root node's tooltip.
- **Unverified (the record exists but proves nothing yet)** - the title becomes `· content unverified` (gray; `· verifying…` while a check runs).
  Three ways in: the record has no size/timestamp (trees exported by an older version), there is no usable `sourceSha1` (same thing), or the
  stat matches but the content check has not run yet / did not decide. The node explains the reason and, when a check is possible, says
  "Click "Verify" (next to the filter box, or the button of the same name in the toolbar) to hash the current data.win and confirm". **A missing SHA-1 is never treated as "probably fine".**
- **Unknown** - `· unverified` is appended to the title (gray), meaning "there is no export record (a tree exported by an older version)",
  "no data.win is currently open", or "the recorded data.win no longer exists". Clicking "Export vanilla" once supplies the source record.
- **Fresh** - only reachable through a hash match: the title stays `Vanilla code (read-only) · ch2` (orange), with a
  `✔ SHA-1 matches the current data.win (<first 12 hex>)` line and "Verified: the content hash matches the current data.win" in the tooltip.

**SHA-1 Content Check**

- **Algorithm / format** - the same one `dump-code` already writes: SHA-1 over the whole file, `Convert.ToHexString` (uppercase, exactly 40 hex
  characters). `VanillaSource.ComputeSha1` / `TryOpenStable` open the file with `FileAccess.Read` + **`FileShare.Read`** in 64 KB blocks with
  `SequentialScan`, and the handle stays open for the whole hash. `IsValidSha1` accepts only 40 hex characters (case-insensitive); anything else is
  "no usable hash", not "compare loosely".
- **The stable handle is the guarantee, not the two stats** - because Windows checks sharing in both directions, `FileShare.Read` keeps every other
  process from writing the bytes, deleting the file or renaming over it while the hash runs (measured: `ERROR_SHARING_VIOLATION`, code 32). A game or
  another editor that opens data.win read-only is not blocked, so the check does not turn into a spurious failure. If a writer (or an exclusive lock)
  already holds the file, the open fails and the check returns `NotComparable` with "in use by another process" - it never hashes bytes that may move.
- **Never on the GUI thread** - `StartContentVerify` snapshots path + directory, sets `_verifying`, and hashes inside `Task.Run`; the result comes
  back through `BeginInvoke` to `FinishContentVerify`. The tree is never touched from the worker. Nothing in `DrawNode` / `BuildTree` reads the
  data.win.
- **One run at a time, no repeat cost** - `_verifying` makes a second request a no-op (a manual click says "already running"), and
  `MaybeAutoVerify` remembers the exact `path|size|mtime` it has already hashed in `_autoVerifiedFor`, so re-expanding nodes / filtering / reopening
  the pane does not hash the same state again. A re-export clears both (`_contentVerdict`, `_autoVerifiedFor`).
- **The result is tied to the file state it was computed for** - `_contentVerdict` records `path + size + mtime` and `AppliesTo` refuses to reuse it
  when the file changed meanwhile; `FinishContentVerify` also drops a result whose `seq` is stale or whose path/directory no longer matches what is open.
- **The source can change while it is being hashed** - the stable handle rules out content writes and replacements; on top of that `VerifyContent`
  stats inside the handle before and after the hash, and if either moved it returns `NotComparable` with "data.win changed while it was being hashed
  ... verify again" and the tree stays Unverified (never Fresh). That second stat is not decoration: Windows does not gate `FILE_WRITE_ATTRIBUTES` on
  `FILE_SHARE_WRITE`, so `File.SetLastWriteTimeUtc` under .NET 9 succeeds against a `FileShare.Read` handle (measured). It can only move the timestamp,
  never the bytes, and the stat turns it into a discarded result instead of a Match.
- **Failure is explicit** - I/O errors and permission problems come back as `Failed`; a file already open for writing, or locked exclusively, comes back
  as `NotComparable("in use by another process")`. Either way the status bar says so, and `ApplyContent` keeps the tree at Unverified: a failed check
  can never leave a Fresh behind.
- **Explicit entry point** - the "Verify" button next to the tree filter box (a duplicate sits at the end of the toolbar, where a narrow window clips it first),
  plus one automatic check per unseen `path|size|mtime` when the pane opens and the record has a hash.
- **Cost (measured, this machine, best of three runs, `FileShare.Read`)** - ch1 14.5 MB 24 ms, ch2 68.8 MB 114 ms, ch3 128 MB 210 ms,
  ch4 134 MB 222 ms, ch5 167 MB 268 ms. Task 15 measured the same files with `FileShare.ReadWrite | Delete` at 26 / 136 / 224 / 239 / 283 ms,
  i.e. the stable handle costs nothing measurable. This is why the automatic check is allowed, and why it still runs off the UI thread.
- **What it does not do** - verifying a *different* data.win than the tree came from is refused (`NotComparable`) instead of compared; a tree that
  changed during its own export is not hashed at all; and the check does not replace the stat comparison - a plain size/mtime mismatch short-circuits
  to Stale before any hashing happens.

**Read-Only Semantics (Important)**

- Opening with double-click / Enter → the editor gets `ReadOnly = true`, the file tab in the top-right shows `Vanilla · <file name>`,
  and highlighting, line numbers, word wrap, completion, and font size all keep working.
- `Ctrl+S` **does not write to disk** (nor does it save data.win): the status bar says "Vanilla code is read-only (it comes from data.win)" and the file mtime is unchanged.
- Vanilla code **does not participate in script dirty state, nor in data.win dirty state**: after opening / browsing vanilla code, neither closing the window nor switching "Map ↔ Code" asks "do you want to save".
  (Script dirty and data.win dirty remain two separate sets, as described in the previous section.)

**Navigation**

- **Filter by file name**: the input box above the tree, debounced by 260 ms, lists only `.gml` files whose name matches (capped at 3000);
  the root node title becomes `Vanilla Code (read-only) · ch2 · filtered "obj_mainchar" → N files`; clearing it restores the full tree.
- **Full-text search**: "Search vanilla" in the toolbar scans the whole chapter's `.gml` line by line with the keyword from the filter box (capped at 800 hits),
  and the results are listed in the tree as `relative-path:line-number` (hover to see that line's text); **double-click jumps to that line** (selects the whole line and scrolls it into place).
- The tree **loads on demand**: only directory names are listed, and disk reads happen when a directory is expanded; three thousand files do not slow down opening.
- Decompiled `.gml` files start with a `// resource indexes resolved to names via data.win` comment; resources that cannot be resolved keep their numeric index.

**Known Limitations**

- The tree indexes only `.gml` (`index.tsv` / `assets.tsv` and the like must be inspected via "Open directory" in Explorer).
- Export is a full-chapter dump with no per-file increment: after changing data.win you must click "Export vanilla" again to see the new content (it overwrites the same directory).
  Forgetting to re-export does not fail silently: a size/time change marks `stale` instantly, and an in-place rewrite that keeps both (timestamp-preserving copies) is caught by the SHA-1 check on the next open, or by clicking Verify next to the filter box.
- The ch1 dump does not include `assets.tsv`, so object/script indexes in ch1 vanilla code remain numeric (slightly less readable; consistent with the long-standing issue in `mapedit dump-code`).

## Relationship to data.win

The code workspace only reads and writes source files under `Neutraled/live`, `Neutraled/mods`, `Neutraled/docs`;
it does not touch the open data.win. When exiting MER, if scripts have unsaved changes it asks first (Yes/No/Cancel),
and that is a separate confirmation from the data.win save prompt.

## Known Limitations

- The file tree stops at 6 levels and only recognizes the extensions listed above; temporary files outside `live` do not appear.
- Files over 200,000 characters are not highlighted (to avoid lag) but remain fully editable.
- At MER's minimum window width (1080) the toolbar buttons get squeezed; keeping the default width of 1520 is recommended.

## Seven Implementation Pitfalls (Read Before Changing This Code)

1. **Highlighting makes the RichTextBox fire `TextChanged`**: the `SelectionColor` / `SelectionFont`
   assignments inside `Highlight()` are treated by the control as content changes. Without suppressing them, opening a file is immediately judged "unsaved changes", and
   `TextChanged → timer → Highlight → TextChanged` self-excites. Now the `_painting` flag is set for the whole of
   `Highlight()`, and `TextChanged` returns as soon as it sees it.
2. **After `WM_SETREDRAW` is turned off and back on, a repaint is not guaranteed**: the symptom is "line numbers present, no text" (the line count is right, the characters are invisible);
   clicking the editor or pressing `Ctrl+A` makes it appear. The fix is to call `_box.Invalidate()` explicitly after re-enabling redraw.
   Both of these were found on real machines while wrapping up 1.2.1.
3. **When focus is inside the code workspace, keys must not be stolen by the global key table**: `EditorForm.ProcessCmdKey` used to look only at
   `ActiveControl is TextBoxBase`, but the filter box / editor are both nested inside containers, and the direct child control is the container,
   so `Ctrl+A` was interpreted as "select all instances" and `Delete` as "delete the selected entity" — typing in the "Filter vanilla code"
   box deleted room instances and made data.win dirty (hit once on a real machine; fortunately it was not saved).
   Both places are fixed now: in the `_codeWorkspace.Visible` branch, if `_codeWorkspace.ContainsFocus` it directly does
   `return base.ProcessCmdKey(...)`, and `editingText` now uses `FocusedLeaf()` to walk down to the real focused control.
4. **Changing the `summary.txt` format requires changing `VanillaSource.Read`'s tolerance at the same time**: it parses line by line as `key<TAB>value`.
   Only a missing `source` returns `null` ("no record"); a missing size/timestamp or a missing/garbled `sourceSha1` returns a record with
   `HasStat` / `HasSha1` false, which surfaces as **Unverified** — it **does not guess and does not call the tree stale**. New fields may only be appended;
   existing key names must not be changed (old trees are still on disk; making them unrecognized would knock a verifiable tree back to Unverified,
   though the only consequence is one extra re-export prompt).
   The tolerance for a single field must be spelled out: a missing `sourceChangedDuringExport` means "never changed" and the normal comparison runs,
   while a value that cannot be understood (neither yes/true/1 nor no/false/0) escalates to Suspect — do not merge the two into one.
5. **The vanilla code tree is owner-drawn (`OwnerDrawText`), so node colors must go through `CodeWorkspace.TreeTextColor`**:
   `BuildTree()` sets `DrawMode = TreeViewDrawMode.OwnerDrawText` + `DrawNode` paints the background itself,
   and early versions hard-coded the foreground color in `DrawNode` as "selected = bright / has children = bright / leaf = gray",
   so the `ForeColor` set on the node (orange = current, red = stale, gray = unverified) was **swallowed entirely** — the code plainly said red
   while the UI showed white, making the hint nonexistent (this bug survived until 1.2.1 because reading the code alone would not reveal it).
   Now everything goes through `TreeTextColor(node)`: selection first → explicit red/orange next → otherwise the original look is kept.
   **Any new warning color must be set on the node's `ForeColor`; do not write separate rules in `DrawNode`**; the `codews` selftest group pins this with 3 assertions.

6. **A content check must never run on the UI thread and must never be trusted without its stat**: hashing ch5's 167 MB takes about 280 ms and violates the
   "opening MER must stay responsive" rule, so the check lives in `Task.Run` and returns through `BeginInvoke`. Two invariants keep results honest:
   (a) the result is stored with the `path + size + mtime` it was computed for and `AppliesTo` refuses it when the file moved since (otherwise a stale
   Fresh would survive a re-export); (b) `VerifyContent` stats before and after the hash and throws the result away on any change, and
   `FinishContentVerify` drops a result whose `seq` was superseded or whose path/directory is no longer open. **Never compare a hash against the
   record without hashing the current file** — that was the actual bug this was written to fix.

7. **`FileShare.Read` is the guarantee; the before/after stat is the fallback — and it is still needed**: measured on this machine, the stable handle
   denies a data write, a delete and a `File.Replace` from another writer (`ERROR_SHARING_VIOLATION`, code 32), but `File.SetLastWriteTimeUtc` under
   .NET 9 only asks for `FILE_WRITE_ATTRIBUTES`, which Windows does not gate on `FILE_SHARE_WRITE`, so it succeeds against the handle. That can move
   the timestamp but cannot change a byte, and the second stat sees it and discards the verdict (never Match/Fresh). Do not "simplify" this by
   dropping either half: without `FileShare.Read` the bytes can be rewritten mid-hash (task 15's bug), and without the second stat a metadata change
   would be silently ignored.
