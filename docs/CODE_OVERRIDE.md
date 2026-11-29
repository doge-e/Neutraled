# Vanilla Code Overrides (codeOverrides)

MER can now rewrite **the vanilla game's own GML code** (object events / scripts / room creation code);
the edit is recorded into the mod on save and compiled into `data.win` at deploy time. This page explains what exactly it changes, where it lives, how it takes effect, and how to undo it.

## 1. Chain (isomorphic to battles/dialogue/text overrides)

```
edit code in MER
  → <data.win>.ntlbattle.json         sidecar, field codeOverrides[]
  → Neutraled/mods/<id>/<author>/<chapter>/
        "codeOverrides" in mod.json: [{ "name": <code entry name>, "file": "objects/code/<name>.gml" }]
        objects/code/<name>.gml          full GML source
  → ntl-gui --deploy --chapter chapterN --force
        builder/Injector.cs  ApplyCodeOverrides() (stage 2.7c)
        data.Code.ByName(name) → CodeImportGroup.QueueReplace(code, source) → recompile
  → chapterN_windows/data.win
```

**Clicking "Save Code Overrides" in MER does not touch data.win**; it only writes the sidecar, and the UI marks the entry "Overridden (not deployed)".
For the change to really take effect in the game you still have to generate the mod → deploy that chapter.

## 2. Why go through a mod instead of editing data.win directly

- `--deploy --force` regenerates from the vanilla backup, so editing data.win directly is overwritten by the next deploy. A change is only idempotent if it is recorded in the mod.
- Compiled GML changes length, so there is **no way to patch bytes in place**; the whole code entry has to be regenerated.
- Deployment is reversible (`--restore-chapter`), and change provenance is visible (which change came from which mod).
- It uses its own section instead of the `objects` section: `objects` means "create a new object / attach an extra event", and for an existing object you must declare
  sprite/parent/depth/visible together, which easily does collateral damage; moreover it looks up by object name and cannot change
  entries such as `gml_Script_*`, `gml_RoomCC_*` that are not object events. `codeOverrides` locates entries by code entry name only.

## 3. Stage order (why it sits at 2.7c)

`ApplyCodeOverrides` runs after `Injector`'s "2.7b room diff" and before `group.Import(true)` (the first compile).
The later input redirect (5.34 `RedirectInputFunctions`) and face draw redirect (5.36 `RedirectFaceDraw`)
then decompile **your modified code**, and the enhancement patches still apply on top of it, so "our rewrite wipes out your change" never happens.

## 4. What happens when an entry is not found

`codeOverrides` only modifies **existing** entries: if the name is misspelled or the chapter has no such code entry,
the deploy log prints `[WARN] ... no code entry <name> in data.win (only existing entries can be modified; nothing is created)`,
and the count goes into "entry not found". It will **not** silently create a dead code entry that nobody calls.

## 5. Where syntax errors are reported

MER performs no compile validation (it only records the source file). The real compile happens at deploy time; a `CodeImportGroup` compile failure makes the deploy
fail loudly and prints the offending entry and line; it never silently leaves the old code in the artifact.

## 6. Where to edit

- Right-click an entity on the canvas → "Edit this entity's vanilla interaction (code + dialogue)…" → the code box on the right is editable.
- The "Vanilla Interaction" area of the properties panel → the same entry point.
- The sidebar's "Instance creation code / Pre-create code / Room creation code" → the same editable window.
- After jumping into the dialogue editor via the menu "Edit → Search entities by line…", you can also change the corresponding object's code from there.

The code box has line numbers, word wrap on by default (`Word Wrap` can be turned off), and Tab inserts 4 spaces;
at the bottom sit "Save Code Overrides" / "Revert This Entry", and the top right shows in real time whether the entry has been overridden.

## 7. Undo

- Single entry: click "Revert This Entry" in the window, or edit the code back to the original and save (when the content matches the vanilla version the record is removed automatically).
- Whole chapter: `ntl-gui --restore-chapter chapterN` returns to vanilla, then redeploy as needed.

## 8. Self-test

`mapedit mapedit-test` contains 10 `codeover:` assertions (record / normalize / identical content not written twice / undo / sidecar round-trip).
Measured on the deploy side: put a `show_debug_message("NTLOVERRIDE123")` into the Create_0 of `obj_debug_xy`;
after deploying, that string appears in the bytes of `chapter2_windows\data.win`, and it disappears after deleting the mod and redeploying.
