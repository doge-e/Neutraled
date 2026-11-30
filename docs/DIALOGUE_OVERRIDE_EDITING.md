# Editing vanilla dialogue overrides safely

The dialogue override dialog (`mapedit/src/ntl-mapedit/VanillaDialogueEditDialog.cs`) shows one row per
vanilla dialogue line and lets a translator type replacement text into the `override` column. The rows live in
memory (`Row.Override`); the `DataGridView` is only a projection of them. Keeping the two in sync is the whole
problem this document is about.

## What went wrong before

The grid was rebuilt on several everyday actions:

- typing in the **Filter** box (`_filter.TextChanged`),
- ticking **Only untranslated** or **Only this room**,
- clicking **Change Face…** (it rewrites the selected row from its base text),
- and of course **Save Overrides**.

Every rebuild started with `_grid.Rows.Clear()` and then wrote `Row.Override` back into the cells, but the model
was only updated in `Commit()` (the Save path). So the text a translator had just typed still existed *only inside
the grid*: the next rebuild replaced it with the old value, and Save afterwards reported success because it saved
the old values. The loss was invisible until the line was looked at again.

Two smaller leaks sat in the quick-rewrite box at the bottom:

- the box had `AcceptButton = save`, so pressing Enter in it closed the dialog and discarded whatever was typed,
- `SelectionChanged` reloaded the box from `Row.Override`, so switching rows while a draft was in progress
  overwrote the draft.

## The rule

Cells are the source of truth only between "the user typed" and "something rebuilds or commits". Therefore
`SyncGridEdits()` runs before every operation that reads the model:

| Call site | Why |
| --- | --- |
| `RebuildGrid()` (before `Rows.Clear()`) | filter / checkbox changes rebuild from the model |
| `PickFace()` (before the per-row loop) | the face rewrite rebuilds the cell text from `Row.Override` |
| `Commit()` (replaces the old write-back loop) | Save must persist what is on screen, not the last synced model |

`SyncGridEdits()` calls `_grid.EndEdit()` first: while a cell is in edit mode the current text lives in the
editing control, not in `Cells[...].Value`. A `_syncingCells` flag stops re-entrancy, because writing cells can
raise the same events that rebuild the grid.

The other direction is unchanged: `RebuildGrid()` still writes `Row.Override` into the cells after rebuilding.

## Quick rewrite box

- Enter in the box now calls the same code as **Apply to Selected Row** and sets `e.SuppressKeyPress`, so the
  dialog stays open.
- An empty box does nothing and says so. Clearing an override is what **Clear Selected** is for; the placeholder
  has always promised "empty = no change", and an empty apply would otherwise wipe the selected rows.
- `SelectionChanged` only reloads the box while the draft is unedited (`_quickEdited` / `_settingQuick`).

## The percent guard

`Commit()` still rejects override text containing `%` (the page-break code). Because the model is now written back
before validation, a rejected commit leaves the typed text in the model but **not** in the sidecar file: the next
Save attempt still sees the text, which is what a user expects from "it refused, fix it and try again".

## Self-test

Group `dialog-edit` in `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` drives the real dialog (real
`VanillaDialogueEditDialog`, real `DataGridView`, real filter box) against the chapter data passed to the self-test,
after picking the first room that actually yields keyed dialogue rows (chapter 1: `room_krisroom`, 929 rows;
`data.Rooms[0]` is `ROOM_INITIALIZE` and has none). Ten assertions:

1. some room in the data has keyed dialogue rows (the probe keeps the group independent of a chapter build's room
   order instead of assuming `data.Rooms[0]` holds dialogue),
2. the dialog lists rows for that room,
3. a typed cell value is visible before any rebuild,
4. it survives `RebuildGrid()`,
5. a filter that matches nothing really rebuilds and hides every row,
6. it survives a hide-then-show filter round trip,
7. `Commit()` accepts the edit,
8. the edit reaches the sidecar override list, not just the grid,
9. `%` is still rejected after the cell edit,
10. the rejected text is not written to the sidecar.

## Known limits

- The grid still owns the in-progress text: a rebuild is safe because of `SyncGridEdits()`, but code that reads
  `Row.Override` without going through it would still see the old value. Any new rebuild path must call it.
- **Change Face…** rewrites the selected row from its own base text by design; it is not an undo of what was typed.
- The dialog cannot be shown from the headless self-test, so the test seams (`GridForTest`, `RebuildGridForTest`,
  `SetFilterForTest`) are internal and live in the same assembly.
