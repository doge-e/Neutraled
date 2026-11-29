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
| `sourceSha1` | SHA1 of that file (for diagnostics; MER does not recompute it when comparing) |
| `sourceChangedDuringExport` | Written as `yes` only when the source file changed during the export (a one-line warning is also printed to stderr); a missing field = never changed |

When MER opens the tree it compares "source path + size + modification time" against the current data.win, yielding four states (`VanillaSource.Compare`):

- **Suspect (changed during export)** — the export record itself says data.win was modified during this export (`sourceChangedDuringExport=yes`),
  or the field's value cannot be understood (neither `yes/true/1` nor `no/false/0`). The title becomes
  `Vanilla Code (read-only) · ch2 · ⚠ Changed During Export` (red), and two lines are inserted before the subdirectories: `⚠ <reason>` (red) and
  "Cannot be used as code for the current data.win; click "Export vanilla" in the toolbar to export again" (gray), and the tooltip ends with "recommend re-exporting".
  **This state takes precedence over the size/time comparison**: even when both match the current data.win it is not judged Fresh — a half-old, half-new tree misleads more easily than a plainly old one.
  The evidence is a second stat at the moment of export: after writing summary, stat once more, and the marker is set only if the size or mtime changed.
- **Fresh** — the root node stays `Vanilla Code (read-only) · ch2` (orange) with no extra hint.
- **Stale** — the title becomes `Vanilla Code (read-only) · ch2 · ⚠ Stale` (red), and two lines are inserted ahead of the subdirectories:
  `⚠ Stale: <reason>` (red) and "Click "Export vanilla" in the toolbar and run it once more to update; measured about 40 seconds on ch2" (gray);
  the same sentence is also at the end of the root node's tooltip. There are three kinds of reason: the data.win path changed / the size changed from A to B / the modification time changed from T1 to T2.
- **Unknown** — `· Unverified` is appended to the title (gray), meaning "there is no export record (a tree exported by an older version)", "no data.win is currently open",
  or "the recorded data.win no longer exists". Clicking "Export vanilla" once supplies the source record.
  Trees exported before this feature existed naturally fall into this state (`summary.txt` lacks these lines) and are never misjudged as Fresh.
- An old `summary.txt` **missing** the `sourceChangedDuringExport` field is treated as "never changed" (the normal source comparison still runs);
  only "a value that cannot be understood" escalates to Suspect — the former is compatibility, the latter is a record that exists but cannot be trusted; the two must not be conflated.

**Why the hash is not recomputed**: opening MER should not spend another full disk read on a 68 MB data.win; size + modification time are
enough for the real scenario of "deployment rewrites data.win" (a deployment always changes at least one of the two).
The cost is that copy methods where "size and modification time are unchanged but the content changed" (`robocopy /COPYALL` and similar timestamp-preserving tools) cannot be detected —
`sourceSha1` is kept in `summary.txt` precisely for manually cross-checking that case.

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
  Forgetting to re-export does not fail silently: the tree marks `⚠ Stale` and explains why (see the previous section).
- The ch1 dump does not include `assets.tsv`, so object/script indexes in ch1 vanilla code remain numeric (slightly less readable; consistent with the long-standing issue in `mapedit dump-code`).

## Relationship to data.win

The code workspace only reads and writes source files under `Neutraled/live`, `Neutraled/mods`, `Neutraled/docs`;
it does not touch the open data.win. When exiting MER, if scripts have unsaved changes it asks first (Yes/No/Cancel),
and that is a separate confirmation from the data.win save prompt.

## Known Limitations

- The file tree stops at 6 levels and only recognizes the extensions listed above; temporary files outside `live` do not appear.
- Files over 200,000 characters are not highlighted (to avoid lag) but remain fully editable.
- At MER's minimum window width (1080) the toolbar buttons get squeezed; keeping the default width of 1520 is recommended.

## Five Implementation Pitfalls (Read Before Changing This Code)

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
4. **Changing the `summary.txt` format requires changing `VanillaSource.Read`'s tolerance at the same time**: it parses line by line as `key<TAB>value`,
   and on an unrecognized value / missing field it does `return null`, which means "unverified" — it **does not guess**. New fields may only be appended; existing key names must not be changed
   (old trees are still on disk; making them unrecognized would knock Fresh back to Unknown, though the only consequence is one extra re-export prompt).
   The tolerance for a single field must be spelled out: a missing `sourceChangedDuringExport` means "never changed" and the normal comparison runs,
   while a value that cannot be understood (neither yes/true/1 nor no/false/0) escalates to Suspect — do not merge the two into one.
5. **The vanilla code tree is owner-drawn (`OwnerDrawText`), so node colors must go through `CodeWorkspace.TreeTextColor`**:
   `BuildTree()` sets `DrawMode = TreeViewDrawMode.OwnerDrawText` + `DrawNode` paints the background itself,
   and early versions hard-coded the foreground color in `DrawNode` as "selected = bright / has children = bright / leaf = gray",
   so the `ForeColor` set on the node (orange = current, red = stale, gray = unverified) was **swallowed entirely** — the code plainly said red
   while the UI showed white, making the hint nonexistent (this bug survived until 1.2.1 because reading the code alone would not reveal it).
   Now everything goes through `TreeTextColor(node)`: selection first → explicit red/orange next → otherwise the original look is kept.
   **Any new warning color must be set on the node's `ForeColor`; do not write separate rules in `DrawNode`**; the `codews` selftest group pins this with 3 assertions.
