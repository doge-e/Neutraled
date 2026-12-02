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

## Drafts and pasted line breaks (task 24)

Two more ways to lose text survived the first pass, both in the quick-rewrite box:

- **Save Overrides did not apply the box.** `Commit()` reads `Row.Override`, so text typed in the box but never
  applied with Enter / **Apply to Selected Row** was not part of the save: the dialog closed and the draft was gone.
- **Closing the dialog was silent.** Esc is the dialog's Cancel button, so a whole editing pass could be discarded
  without a question even though the model already held the edits.

Three pieces now close those paths:

| Piece | Behaviour |
| --- | --- |
| `FlushQuickDraft()` | runs before `Commit()` (Save Overrides and the close prompt): an unapplied draft is applied to the selected row first. It only acts while `_quickEdited` is true, so an already-applied box never overwrites a row that is selected later. |
| `HasUnsavedEdits()` + `FormClosing` | every row is compared against a baseline taken when the dialog opened and after each successful save. Closing with unsaved edits asks Save / Discard / Cancel; Cancel keeps the dialog open, and a refused commit (for example a `%` in the text) also keeps it open instead of dropping the edit. A save from the close prompt sets `SavedOnClose`, because the button that was pressed still reports Cancel and the main window must refresh all the same. |
| `NormalizeNewlines()` | vanilla dialogue has no real line breaks: `&` is the in-line newline, `|` a horizontal gap and `%` the page break. Text pasted from a spreadsheet or a translation file arrives with CR/LF, which the single-line box used to glue together without a trace. Every path that stores an override (rewrite box, cell paste, `Commit`) converts CR/LF to `&`, and the box shows the converted text so the user sees what will be saved. |

An empty box still means no change: the draft flush does nothing then, and a draft that cannot be applied (no
row selected, the filter hides everything) stays in the box with a message instead of being marked as applied.

## Self-test

Group `dialog-edit` in `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` drives the real dialog (real
`VanillaDialogueEditDialog`, real `DataGridView`, real filter box) against the chapter data passed to the self-test,
after picking the first room that actually yields keyed dialogue rows (chapter 1: `room_krisroom`, 929 rows;
`data.Rooms[0]` is `ROOM_INITIALIZE` and has none). Twenty-three assertions:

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
10. the rejected text is not written to the sidecar,

and, for the task 24 paths:

11. the unsaved-edit probe answers on a freshly built dialog,
12. CR/LF become `&` (`&` itself and the empty string are left alone),
13. restoring the saved text commits cleanly,
14. a successful save leaves nothing unsaved,
15. a draft typed in the box counts as an unsaved edit,
16. the draft is normalised inside the box itself,
17. the draft is still unsaved before Save Overrides,
18. saving applies the unapplied draft instead of dropping it,
19. the applied draft reaches the sidecar with the converted line break,
20. after saving the draft nothing is left unsaved,
21. a multi-line cell paste commits after normalisation,
22. the cell paste reaches the sidecar as one line with `&`,
23. an already-applied draft is not written again onto a row selected later.

## Known limits

- The grid still owns the in-progress text: a rebuild is safe because of `SyncGridEdits()`, but code that reads
  `Row.Override` without going through it would still see the old value. Any new rebuild path must call it.
- **Change Face…** rewrites the selected row from its own base text by design; it is not an undo of what was typed.
- The dialog cannot be shown from the headless self-test, so the test seams (`GridForTest`, `RebuildGridForTest`,
  `SetFilterForTest`, `HasUnsavedEditsForTest`, `SetQuickTextForTest`, `FlushQuickDraftForTest`) are internal and live
  in the same assembly.
- The close prompt lives in `FormClosing`; callers still check `DialogResult.OK` but must also accept
  `SavedOnClose`, because a save triggered from the prompt keeps the Cancel result of the button that was pressed.
- Normalising CR/LF does not make a `%` legal: the page-break guard in `Commit()` still rejects it, and the dialog
  stays open so the text can be fixed.
