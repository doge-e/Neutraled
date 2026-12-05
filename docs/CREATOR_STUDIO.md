# Creator Studio (unified workspace prototype)

> Status: **prototype** (task 72). It is a second window over the map editor's already-open `data.win`, not a
> replacement for the map editor or the builder. Everything in the resource pane and in the inspector is
> read-only; the only writable surface it hosts today is the existing Code Workspace editor, which still
> belongs to the map editor. Nothing in this window writes `data.win`.

## 1. What it is

The Creator Studio prototype is a single workspace that gathers the editor surfaces that already existed
separately:

* a **read-only resource catalogue** for every resource family the loader parsed out of the open `data.win`
  (rooms, objects, sprites, backgrounds, fonts, sounds, scripts/code, shaders, sequences, timelines, texture
  pages, paths);
* **documents hosted as tabs** — today that is the existing **Code Workspace** module (live scripts, mods
  scripts, vanilla scripts, symbols index, hot reload, `dr-api.log` tail); every tab reports its own dirty /
  save / undo state;
* an **inspector** for the active document or the selected resource;
* a bottom area with **Log**, **Search**, **Build** and **Problems** tabs;
* **editor extensions** contributed by plugins through the SDK's editor contract (see section 8).

The window is deliberately thin: it shares the map editor's `UndertaleData` object instead of loading a second
copy, and it owns no build pipeline.

## 2. What it is not

* It is **not** `ntl-gui.exe studio`. That command starts the standalone script editor
  (`studio/Neutraled.Studio`). The Creator Studio prototype lives inside the map editor window only.
* It is **not** a data.win editor. The centre tabs cannot write the model; to change `data.win` use the map
  editor itself (`File → Save`, `Generate Mod`).
* It is **not** a build/deploy front end. The Build tab says so explicitly: build and deploy stay in the
  existing MER and builder entry points.
* It is **not** a plugin sandbox. Editor extensions run in-process like every other plugin (section 8).

## 3. Opening it

1. Start the map editor: `ntl-gui.exe mapedit` (or `ntl-gui.exe mapedit gui <data.win|chapterN>`).
2. Open a `data.win` first (`File → Open data.win` or `File → Open Game Chapter`). Without an open data file
   the workspace refuses to open and shows
   `Open a data.win first (File → Open data.win, or File → Open Game Chapter).`
3. Choose `View → Unified Studio Workspace (prototype)...` (`EditorForm.cs:579`). Choosing it again while the
   window is open brings the existing window to the front instead of opening a second one.

The prototype borrows the open model, so:

* the map editor and its `F8` code workspace stay available while the window is open — the window is
  non-modal;
* the status bar keeps saying `Studio workspace (prototype): borrows the open data.win; the map editor and F8 remain available.`;
* closing the map editor asks the workspace to confirm and dispose every dirty tab before the `data.win` is
  released (`ConfirmCloseAll()`).

## 4. Layout

| Area | Contents |
|---|---|
| Toolbar | `Code Workspace`, `Resource Browser`, `Extensions`, `Save`, `Undo`, `Redo`, `Close Tab`, status text |
| Left pane | `RESOURCES (read-only)`: filter box, category tree, entry list (Name / Summary) |
| Centre | document tabs; right-hand `INSPECTOR` (`Property` / `Value`) |
| Bottom | `Log` (read-only), `Search`, `Build` (read-only notes), `Problems` (read-only diagnostics) |

The resource pane header and the empty-state texts are the honest description of the current boundary:

* the tree root is `data.win resources`; category nodes show `(count)` or `(?)` when the catalogue could not be
  enumerated;
* an `Extensions (N)` node is always present; it lists contributor providers and, with none registered, shows
  `(reload editor plugins from the Extensions button)`;
* the Build tab states: `This prototype does not own a build pipeline, does not write data.win, and does not
  replace the map editor's Save / Generate Mod workflow.`

## 5. The read-only resource catalogue

The catalogue (`ResourceCatalog`) is the same one used by the GUI Resource Browser and by
`ntl-gui.exe mapedit resource-browser-test <data.win>`. Categories, in tree order:

| Key | Label | Family |
|---|---|---|
| `rooms` | Rooms | room data |
| `objects` | Objects | object definitions and events |
| `sprites` | Sprites | sprite frames and masks |
| `backgrounds` | Backgrounds | background assets |
| `fonts` | Fonts | font assets |
| `sounds` | Sounds | audio assets |
| `code` | Scripts & Code | scripts and compiled code entries |
| `shaders` | Shaders | shader assets |
| `sequences` | Sequences | sequence definitions |
| `timelines` | Timelines | timeline assets |
| `textures` | Textures | texture pages |
| `paths` | Paths | path assets |

Guidelines that are visible in the UI:

* entries are **snapshots**. Opening one creates a detached, read-only tab titled `RESOURCE SNAPSHOT
  (read-only)`; the tab never writes the model and never causes a second data load;
* a category listing is capped at 1000 entries; the cross-category filter is capped at 400 hits and logs
  `resource search '<q>': N hit(s) (capped at 400)`;
* `(count)` comes from the loader's parse result; a failed category reports `-1` and writes
  `[catalog] <key>: <message>` to stderr instead of failing the window.

## 6. Resource Browser: previews and reference walking

The `Resource Browser` toolbar button opens the existing read-only browser
(`Resource Browser (read-only) — <data file name>`) over the same model. It never edits or saves anything.
Capabilities that are actually implemented:

* **Sprite frames** — a frame strip with `Prev` / `Next`, `Play` / `Pause`, a play-mode selector
  (Loop / Once / PingPong, from the sprite animation model) and an `ms/frame` field.
* **Room thumbnails** — the selected room renders a thumbnail from the loaded model.
* **References** — a list of references to the selected resource; double-clicking a room entry opens the room
  in the map editor (`Double-click to open this room in the editor`).
* **Find dialogue** — for a selected object, `Find dialogue for <name>` searches the loaded text index.
* **Scan GML references** (task 58) — a background scan over scripts, object events and room creation code for
  sprite names. Progress is shown as `Scanning GML… n/m`; a failure is reported as `GML scan failed: …`.
* **Trace dependencies (2 hops)** (task 66) — a bounded, two-direction walk written into the detail pane,
  available only for categories with a stable resource identity (see below). Progress is
  `Tracing dependencies…`; the result is cached on the model, so a second click is instant and a GML scan
  invalidates the cache.

### What the reference answers do and do not cover

The coverage note (`ResourceWorkbenchIndex.CoverageNote`) is shown wherever these answers appear, because an
empty list must not be read as "unused". In short:

* model-derived edges: object → sprite, room instance → object, room asset-layer sprite / nine-slice
  placements, room legacy tile → sprite or tileset → background, room background entry → background,
  background layer → sprite, sequence keyframes → sprite / object / sound / nested sequence, and room sequence
  placements;
* GML is scanned **statically** for sprite names in scripts, object events and room creation code; comments and
  string literals are excluded. This is static recognition, not a complete runtime reference analysis;
* direct references name the sprite, tileset, background, object or sound itself; an object's sprite slot and
  sequence → sequence nesting are **indirect**, because runtime code or composition can override them;
* not scanned: texture page contents, per-pixel tile decoding, particle systems, text items, and code that
  failed to decompile;
* **an empty list means nothing was found in the scanned range — it does not mean the resource is unused.**

Stable identities used by the trace come from `ResourceIdentity`: family + source + name, for
`rooms`, `objects`, `sprites`, `backgrounds`, `fonts`, `sounds`, `shaders`, `sequences`, `timelines`,
`textures` and `paths`. The `code` category is deliberately unsupported: the browser mixes Scripts and Code
there, and guessing which family a row belongs to would create exactly the false merge the identity model
forbids.

## 7. Documents and the save contract

Every tab implements `IStudioDocument`: `Id`, `Title`, `Kind`, `View`, `IsDirty`, `CanSave`, `CanUndo`,
`CanRedo`, `SourcePath`, `Save()`, `Undo()`, `Redo()`.

* The workspace shows ` *` on a dirty tab title, and enables `Save` / `Undo` / `Redo` per the active document.
* Read-only documents report `IsDirty = false`, `CanSave = false` and a no-op `Save()`; they never claim they
  can be saved or undone.
* Closing a dirty tab asks the user explicitly; closing the map editor runs the same confirmation for every
  tab before the model is released.
* Registered modules: `StudioModuleRegistry` currently contains **one** module, `code-workspace`
  (`Code Workspace`, `Live / mods / vanilla scripts with the symbols index, hot reload and dr-api.log tail.`).
  There is no sprite-editing, dialogue-editing or build module in the prototype.

The visible editor in that tab is the map editor's existing code workspace; the tab only reports its dirty /
save / undo state. Saving a script there saves that script — it never writes `data.win`.

## 8. Editor extensions (plugin contributions)

Plugins that implement the SDK's `IEditorPlugin` (alongside `INeutraledPlugin`) can contribute four kinds of
read-only extensions: commands, text panels, inspector rows and resource providers. The full contract is in
`sdk/Neutraled.PluginSdk/Contract.cs` and is documented in `docs/PLUGINS.md` and `sdk/README.md`.
From the workspace's point of view:

* loading is **explicit**. Opening a tab never runs plugin `OnInit`; the `Extensions → Reload editor plugins`
  item calls `EditorPluginBridge.Reload(...)`, which unregisters the previous contributions and then loads the
  enabled plugins under `<game root>/Neutraled/plugins`;
* the `Extensions` menu lists `Commands (N)` and `Panels (N)`, and offers `Editor plugin diagnostics…`;
* command results are logged (`editor command <key> -> …`) and shown in a dialog when non-empty; panels open as
  read-only Notes documents; plugin resources appear under the `Extensions` tree node and open as read-only
  `EDITOR EXTENSION RESOURCE` tabs;
* a throwing callback becomes a diagnostic plus readable text; it never reaches the UI thread as an exception,
  and it never blanks the inspector or the rest of the workspace;
* contributions are capped by the host: panel text 120,000 characters, inspector rows 40 per plugin / 240
  total / 600 characters per value, resource items 1,500 per provider, 300 characters for a resource title or
  summary, 240 diagnostics. Truncation is marked in the output.

If no editor plugin contributes anything, reloading logs the reason (no enabled plugins, or none implementing
the editor contract) and the `Extensions` node stays visible with its reload hint instead of disappearing.

## 9. Read-only, editable, writable

| Surface | State |
|---|---|
| Resource tree, category listings, resource snapshots | read-only |
| Resource Browser previews, references, dialogue lookup, GML scan, dependency trace | read-only |
| Inspector rows (host and plugin) | read-only |
| Log / Search / Build / Problems tabs | read-only |
| Extension commands | may log and show text; they receive no model or file handle |
| Extension panels, extension resources | read-only text |
| Code Workspace tab | editable (the map editor's editor); `Ctrl+S` saves the script |
| `data.win` | **never written by this window**; use the map editor's own Save / Generate Mod |

## 10. data.win, project directory and local resources

* The workspace borrows the `UndertaleData` the map editor already opened and the `ProjectContext` derived
  from it (`ProjectRoot`, chapter, resource names). It does not load its own copy and does not resolve a project
  root of its own.
* Closing the map editor disposes the model, so every tab must be closed first; dirty tabs make that
  confirmation explicit.
* Local resources that are not in the repository (vanilla `data.win`, `mods/`, `live/`, generated mods) are
  only read through the existing model. The prototype adds no new file scanning of its own beyond the GML scan
  and dependency trace described above.

## 11. Known gaps

* No sprite, dialogue or room editing tab; those editors remain in the map editor.
* Only one registered module (`code-workspace`); the module registry is a seam for future editors, not a
  catalogue of them.
* No cross-module undo; each document owns its own undo/redo.
* The Search tab searches the loaded resource catalogue only. Code-symbol search is the existing Symbols dialog
  inside Code Workspace, as the tab's own hint says.
* The Build tab has no buttons: building stays in the map editor / builder.
* Extension output (panels, resources) is plain text; there are no plugin-contributed controls.
* The prototype is not covered by the interactive GUI test suite; only the offline `studio-workspace` group
  below asserts its model contract, and that group needs the .NET runtime to run.

## 12. Self-tests

All MER self-tests run through the one map editor entry point:

```powershell
ntl-gui.exe mapedit mapedit-test <vanilla data.win> <temp dir> --filter <group> [--list-groups]
```

Groups that cover the Creator Studio / resource model. Each group needs a parsed vanilla `data.win` as its
first argument; there are no pure-offline variants of these groups. The number is the group's **minimum
assertion count** (`MinChecks`, the gate the runner enforces), not the number of assertions actually executed:

| Group | Min. assertions | Covers |
|---|---|---|
| `studio-workspace` | 18 | document contract, registry, dirty/save reporting, confirm-close |
| `resource-workbench` | 18 | catalogue rows, sprite frame strip, frame naming, coverage note (task 56) |
| `resource-identity` | 13 | family + source + name identity, rejected false merges (task 61) |
| `reference-graph` | 14 | model edges from objects/rooms/sequences/backgrounds (task 62) |
| `asset-layer-refs` | 15 | room asset-layer sprite / nine-slice placements (task 63) |
| `room-tile-refs` | 16 | legacy tile → sprite and tileset → background (task 64) |
| `background-sequence-refs` | 18 | background entries/layers and sequence keyframes (task 65) |
| `dependency-analysis` | 18 | two-hop dependency walk and its report format (task 66) |
| `gml-sprite-refs` | 26 | static GML sprite recognition, comments/strings excluded (task 58) |
| `sprite-document` | 20 | sprite frames, masks, save/restore of an edited sprite document (task 69) |
| `sprite-animation` | 18 | Loop / Once / PingPong playback model (task 70) |
| `dialogue-ir` | 26 | lossless dialogue IR over the vanilla text (task 67) |
| `dialogue-tools` | 20 | control-code-aware find/replace (`\F0` `\E1` `\C2`, `^`, `&`, `|`, `%`) (task 68) |
| `gml-symbols` | 20 | symbol index: scripts, functions, defines, globals (task 71) |
| `editor-extensions` | 20 | registration, id validation, rollback, caps, containment (task 73) |

The sprite and dialogue document groups test the **models**; they do not claim that a sprite/dialogue editing
tab exists in the prototype. Run `--list-groups` for the authoritative list and titles.

See `docs/TESTING.md` for the other test entry points and their dependencies.
