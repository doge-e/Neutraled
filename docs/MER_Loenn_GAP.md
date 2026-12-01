# MER ↔ Lönn Feature Parity Audit

> Goal: using Lönn (the Celeste map editor) as the baseline for **interaction conventions and feature completeness**, audit the current state of MER (this repo's mapedit/src/ntl-mapedit) item by item, and produce an actionable gap list with implementation notes. Audit only, no code changes.

## 0. Summary

**Bottom line first**: MER's skeleton is already right — the tool set (select/place/tile/rectangle/line/circle/ellipse/bucket), room and layer panels, property panel, undo/redo, and right-click entity editing are all in place; the About box at `EditorForm.cs:326` says of itself "a DELTARUNE room editor modeled after Loenn".

The gaps fall into three categories:

1. **Missing the "map" level**: MER is in practice a **single-room editor**, with no map-level room canvas like Lönn's (dragging rooms directly in the map view, scaling rooms, seeing relative positions between rooms). Rooms can only be manipulated through the list plus the numeric fields in the property panel.
2. **Missing keyboard flow and bulk operations**: Lönn's "select, then transform" system (Q/E/A/D resize, L/R rotate, V/H flip, arrow-key move + Ctrl fine steps + Shift axis lock, middle-click clone, Shift+double-click select similar) has almost no counterpart in MER; MER can only drag-and-drop plus type numbers into the property panel.
3. **Missing automation in the tile workflow**: no autotiling (adjacency/autotile), no 8-neighbor filling, no write-back of tile flip/rotate flags, and material picking is Alt+click instead of middle-click.

There is also a tier of "experience convention" gaps: Lönn's **configurable hotkeys + Settings window**, **a tooltip on every menu/field**, **periodic automatic backups**, **Recent list**, **Debug reload menu**, and **Save Map Image**; MER has only scattered implementations (partial tooltips, a .bak on save, restoring the last file on startup).

**Evidence method**: this audit does not rely on impressions. The Lönn side comes from (1) the release `README.md` (`C:\Users\doge_e\Desktop\aiwork\in\Loenn\README.md`, 191 lines) and (2) the **uncompiled Lua source unpacked from Lönn.exe** (see §0.1). The MER side comes from line-by-line grep/read of the source, with `file:line` for every claim; a "none" verdict means grep across the whole `mapedit/src/ntl-mapedit/` directory by keyword yielded **0 hits**, cross-checked against the menu enumeration `BuildMenu()` (`mapedit/src/ntl-mapedit/EditorForm.cs:202-337`) and the keyboard enumeration `ProcessCmdKey` (`mapedit/src/ntl-mapedit/EditorForm.cs:3342-3428`).
> **Line-number convention**: line numbers here are based on the source snapshot taken at audit time (corrected 2026-11-17; measured `EditorForm.cs` 4380 lines 210 KB, `CanvasPanel.cs` 1454 lines 58 KB, `EditorDocument.cs` 1309 lines). `mapedit/` is under parallel development (`EditorForm.cs` gained about 7 lines during the audit, shifting every line number after `BuildCanvasContextMenu` down), so line numbers will keep drifting; **every reference also gives the symbol name** (e.g. `RebuildInspector`, `ProcessCmdKey`, `PickInstance`). When a line number does not match, trust the symbol name and locate it with grep.

### 0.3 Implementation progress (updated 2026-11-18; the body was written on the day of the audit)

> This audit was written on 2026-11-17, when all eleven P0 items were **unimplemented**. They have since landed in seven batches, and the `mapedit mapedit-test` self-test baseline rose from 89 PASS to **587 PASS** (every item has assertions). The table below records only status and landing point; the implementation details are still in the body.

| # | Gap | Status | Landing point |
| --- | --- | --- | --- |
| P0-1 | Keyboard transforms (Q/E/A/D/L/R/V/H, Shift axis lock, Ctrl 1px) | ✅ | `8ad2378`: `Keymap.cs` + `EditorDocument.ApplySelectionTransform` |
| P0-2 | Middle-click clone | ✅ | `8ad2378`: `CanvasPanel.CloneMiddlePick` (records a candidate on press; clones only if the release moved <3px, otherwise it is still a pan) |
| P0-3 | Cycle through overlapping objects | ✅ | `8ad2378`: `RoomGeometry.PickAll` + `NextInCycle` |
| P0-4 | Select all similar objects | ✅ | `8ad2378`: Shift+double-click / `Ctrl+Shift+I`, `RoomEdit.SameObjectInstances` |
| P0-5 | Bulk properties on multi-select | ✅ | `8ad2378`: seven fields X/Y/scale/rotation/color/layer; mixed values display "(multiple values)" |
| P0-6 | Autotiling | ✅ | `fc4576b` phase 1 (rules + fill neighbors on paint) + `6fae042` phase 2 (**learn rules from a selection**); rule JSON lives in `Neutraled/editor/autotile/`. **Coordinate-unit bug fixed later**: brush/drag/shape strokes handed the rule engine pixel cells instead of native grid cells (only the bucket fill was correct), so autotiling silently did nothing for most strokes — see the note under §2.5 B5 |
| P0-7 | Write-back of tile flip/rotate flags | ✅ | `8ad2378`: `TileFlags.Toggle` (bit30/29/28, consistent with the render side's reverse mapping) + `Shift+R/V/H` |
| P0-8 | Hardcoded keybindings / no settings window | ✅ | `8ad2378`: `Keymap.cs` + `KeymapDialog` (double-click to rebind, restore defaults, Esc rolls back), stored in `%APPDATA%\Neutraled\mapedit-keys.json` |
| P0-9 | Drag-to-place continuous placement with the place tool | ✅ | `8ad2378`: `PlaceDragTracker` (dedupes the same cell; one undo for the whole drag) |
| P0-10 | Property panel "opens on right-click" routing | ✅ | `8ad2378`: first context-menu entry "Properties…" (`ShowInstanceProperties`), plus a "Target: obj_x #id" row |
| P0-11 | Automatic backup rotation | ✅ | `8ad2378`: `.bak` rotation (300-second throttle, keeps 10 copies, fixes mtime) |
| P1-1 | Layer locking | ✅ | `6fae042`: per-document in-memory state in `EditorDocument` (**does not write IsVisible to data.win**) |
| P1-2 | Bulk show/hide by type | ✅ | `6fae042`: View menu "Show All Tile Layers / Instance Layers" |
| P1-3 | File → Recent | ✅ | `6fae042`: `RecentFiles`, 8 entries, `Neutraled/editor/recent.json` |
| P1-4 | F11 fullscreen | ✅ | `6fae042` |
| P1-5 | Ctrl+= / Ctrl+- zoom | ✅ | `6fae042` |
| P1-6 | Room list multi-select / drag reordering | ✅ | `7f273a3`: `SelectionMode=MultiExtended` + drag reordering (`RoomOrder`) / sort by name / bulk delete (lists referrers, keeps at least one room) / bulk PNG export; reordering is disabled under filtering, story-order sorting, and baseline sessions, with the reason explained |
| P1-7 | Room list thumbnails | ✅ | `e42ac6e`: `RoomRender.RoomThumbnail(32)` keeps the aspect ratio and never upscales + content-hash lazy rendering (only paints the rows being drawn) |
| P1-8 | Undo stack limit + history descriptions | ✅ | `6fae042`: default 100 (configurable 10–1000); the undo menu shows the specific command |
| P1-9 | Operation feedback queue | ✅ | `e42ac6e`: `FeedbackBar` (merges identical text, fades out over time, click to expand a non-modal log window); canvas `Hint`s and save/backup/autotile results all enter the queue |
| P1-10 | Export room images | ✅ | `6fae042`: PNG, **exports only a clean image by default** (grid/helpers must be explicitly checked) |
| P1-11 | Selection feedback | ✅ | `6fae042`: status bar "N instances / M tiles selected" + `Ctrl+Shift+A` |
| P1-12 | Menu/field tooltips | ✅ | `e42ac6e`: `MenuHelp` table of 71 descriptions (only fills empty values), covering the main menu + three context menus + complex Inspector fields |
| P1-13 | Brush preview / recent 8 | ✅ | `e42ac6e`: `BrushBar` shows the current brush with the real image + 8 clickable history slots (`BrushHistory` dedupes and inserts at the front) |
| P1-14 | FitToView by content bounding box | ✅ | `6fae042` |
| P1-15 | Middle-click tile eyedropper | ✅ | `6fae042` (tile tools only; middle-click on other tools is still pan/clone) |

**Three of the eight P2 items are done**: P2-7 bulk replace (`7f273a3`: `Room → Batch Replace Tiles / Instances…`, replacing tiles/instances by room or by chapter, live hit-count preview, forced `.bak` and no undo before a whole-chapter replace), P2-2 category filtering and coloring (`6b9a5fa`: eight-category classification + category dropdown in the object list + outline coloring on the canvas + show only the selected category), P2-8 chapter statistics and QA (`6b9a5fa`: `Room → Chapter Statistics and QA…`, 8-column statistics + 7 rules + double-click to jump to a room). The other five are not done (data-driven property fields, dependency checking, localization, themes, GUI console). The three hard "won't do" decisions (map-level room canvas, Stylegrounds, debug menu) are in §4, with the reasoning unchanged.

**One item added beyond the Lönn list (backed by real data)**: the **room reference scan** in `28ca363`. When deleting/reordering rooms it warns "who references it"; the original version scanned only room-creation code, which missed how DR actually writes it — ch4 doors are **96% written as `doorRoom = <number>`** (408 occurrences measured), ch1 is all `room_goto(number)` (98 occurrences), plus a batch of `room_next()/room_previous()` relative jumps (ch1's obj_doorC/D/E/F are three levels deep). It now covers room PreCreate / instance CreationCode / all object events / scripts / orphan code, and buckets "referenced by name to a room that does not exist in data.win" (13 names / 23 spots measured in ch4; the vanilla data is simply like that) separately, so it is not mixed into normal references. Lönn does not have this capability either (it does not need it — it references by room name, whereas DR doors use numeric indices).

**One verdict needs correcting**: the reason given in §4.4 for "no autotiler" was "DR's data.win contains no autotile metadata" — that still holds (there is no official adjacency table to restore), but the conclusion has changed to **a different approach**: instead of guessing the official semantics, let users define rules and also **learn** rules from existing maps (`AutoTileLearn`). So P0-6 is "replace official metadata with learnable rules", not "copy Lönn's autotiler".

### 0.1 Where the Lönn source came from (unpacked this time, reproducible)

`Lönn.exe` is a fused LÖVE 11 executable with a zip (LÖVE's .love package) appended at the end. Manual unpacking (no repo dependency, no cloning a large repo):

- Read the EOCD: central directory offset **689503**, size **59405**; the EOCD self-reports offset 1155948.
- Real zip data start = 689503 + 59405 - 630 (filename area), derived as **file offset 407040** (`Lönn.exe` total length 1,155,970 bytes).
- Slice from offset 407040 into a zip → 630 entries → extract everything to `C:\Users\doge_e\AppData\Local\Temp\lonn_src\`, yielding the complete **Lua source** (not compiled bytecode).

Every `tools/*.lua`, `ui/**/*.lua`, `defaults/config/*.lua`, `ui/lang/en_gb.lang` line number/behavior below comes from this unpacked source.

### 0.2 Scale comparison of the two sides (build intuition first)

| Dimension | Lönn | MER |
| --- | --- | --- |
| Language/framework | Lua + LÖVE 11 | C# / WinForms + UndertaleModLib |
| Number of tools | 9 (room/placement/selection/brush/rectangle/bucket/line/circle/ellipse) | 11 (mostly tile-shape variants, no room tool) |
| Tool implementation size | `tools/selection.lua` 49942 B, `tools/room.lua` 18197 B, `tools/placement.lua` 19582 B | `CanvasPanel.cs` 1454 lines 58 KB (all canvas interaction) |
| Property system | Data-driven: `ui/forms/` 15 widget types + entity/styler metadata auto-generates forms | Handwritten `RebuildInspector` (`EditorForm.cs:1563-1847`, five-state panel) |
| Main window | `main.lua` + several window modules in `ui/windows/` (`ui/menubar.lua` 13262 B, `ui/widgets/`, `ui/forms/`) | `EditorForm.cs` 4380 lines 210 KB |
| Undo | `history.lua` (1002 B) only pushes snapshots | `EditorDocument.cs:28` `Stack<RoomSnapshot>` |
| Key difference | Has a **map-level room canvas** + map-level data (stylegrounds/metadata/dependencies) | Has **whole-package data.win read/write** + battle/dialogue/cutscene/vanilla overrides (Lönn has none of these) |

> Note: MER is clearly stronger than Lönn at "landing DELTARUNE game data" (battle/dialogue/cutscene/vanilla baseline overrides/mod generation); that is not the target of this parity work. What is being aligned here is **editor interaction and map-editing capability**.

---

## 1. Full table of Lönn interaction conventions

Source notation: `README` = line number in the release README.md; `source` = unpacked Lua file:line. **The "Shortcut" column is the Lönn default** (all changeable in the Settings window or `defaults/config/hotkeys.lua`).

### 1.1 General Controls (file / view / global)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| G1 | New map | `Ctrl+N` | README L58 |
| G2 | Open map | `Ctrl+O` | README L59 |
| G3 | Drop a map file onto the main window to open it | Drag and drop | README L60; the drop handler in `main.lua` |
| G4 | Save | `Ctrl+S` | README L61 |
| G5 | Save as | `Ctrl+Shift+S` | README L62 |
| G6 | New room | `Ctrl+T` | README L63 |
| G7 | Configure the current room (room properties window) | `Ctrl+Shift+T` | README L64; `ui/windows/room_window.lua` |
| G8 | Move room (8 px step) | `Alt+arrow keys` | README L66; the source hotkeys also have a precise variant |
| G9 | Move room (1 px precise) | `Ctrl+Alt+arrow keys` | source `defaults/config/hotkeys.lua` (not listed in the README) |
| G10 | Delete room | `Alt+Delete` | README L67 |
| G11 | Undo | `Ctrl+Z` | README L68; `Edit→Undo` |
| G12 | Redo | `Ctrl+Shift+Z` | README L69; `Edit→Redo` |
| G13 | Zoom | Mouse wheel | README L70; `cameraZoomIn/Out` also have separate keybindings |
| G14 | Zoom in / zoom out | `Ctrl+plus` / `Ctrl+minus` | README L71 |
| G15 | Zoom to the **map extent** (all rooms) | Double middle-click | README L72; `Map→Zoom to Extents` does the same |
| G16 | Fullscreen | `F11` | README L73; `toggleFullscreen` |
| G17 | Navigate within a list | Arrow keys | README L74 |
| G18 | Every keybind is changeable | Settings window / config file | README L48; `Edit→Settings`; `ui/windows/settings.lua` (22986 B) + `ui/forms/*keyboard_hotkey*` |
| G19 | Hovering a menu shows a detailed tooltip | Hover | README L47; `ui/tooltip.lua`, `menu.ShowItemToolTips` |

### 1.2 Tools and tool switching

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| T1 | The tool panel is a vertical strip on the **right side of the window**; selecting takes effect immediately | Click | README L45; `ui/windows/tools.lua` (21353 B) |
| T2 | Select tools directly with number keys | `1`=room `2`=placement `3`=selection `4`=brush `5`=rectangle `6`=bucket `7`=line `8`=circle `9`=ellipse | source `defaults/config/hotkeys.lua`; `tools.lua:addHotkeyScopes` |
| T3 | Tools carry their own **layer** concept (e.g. placement can use entities/triggers/decalsFg/decalsBg; brush can use fg/bg tiles); switching tools restores the last-used layer | Tool panel dropdown | source `tools.lua:getLayers/setLayers`, `tools/placement.lua:20-56` |
| T4 | Tools carry their own **mode** concept (different behaviors of one tool, such as room's placement/selection); switching tools restores the last mode | Tool panel | source `tools.lua:getModes/setModes`, `tools/room.lua:18-29` |
| T5 | Tools can all be reloaded in settings | `F7` | README L128 |

### 1.3 Placements (the place tool, corresponding to MER's "place" B)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| P1 | Left-click places the current object at the cursor | Left click | README L77 |
| P2 | **Precise placement** (step 1 instead of 8) | `Ctrl+left click` | README L78 |
| P3 | **Right-click = open the properties window of the object under the cursor** | Right click | README L79; `ui/windows/selection_context_window.lua` |
| P4 | While placing, **left-drag** to size resizable objects (triggers etc.) | Left drag | README L80; `tools/placement.lua:20-56` placementResizeKeys |
| P5 | **Middle-click = clone the object under the cursor** | Middle click | README L81 |
| P6 | Widen / narrow (width +8 / -8) | `E` / `Q` | README L82 |
| P7 | Increase / decrease height | `D` / `A` | README L83 |
| P8 | Rotate counterclockwise / clockwise | `L` / `R` | README L84 |
| P9 | Flip vertically / horizontally | `V` / `H` | README L84-85 |

### 1.4 Selections (the select tool, corresponding to MER's "select" V)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| S1 | Left-click selects the object under the cursor | Left click | README L89 |
| S2 | When left-clicking something already selected, **cycle** among the objects under the cursor (small→large, through overlaps) | Left click (repeat) | README L90; `selections.lua:orderSelectionsByScore` |
| S3 | Rubber-band select | Left drag | README L91 |
| S4 | Add a rubber-band selection to the existing selection | `Shift`+drag | README L92 |
| S5 | Select all similar objects | `Shift`+double-click | README L93 |
| S6 | Stricter similar selection | `Ctrl+Shift`+double-click | README L94 |
| S7 | Select all | `Ctrl+A` | README L95 |
| S8 | Clear the selection | `Ctrl+Shift+A` | README L96 |
| S9 | Right-click a selection = open the properties window of the selected object | Right click | README L89,97 |
| S10 | Hold left button on a selected item and drag = move the selection | Left drag | README L98 |
| S11 | **Axis-locked drag** (move along one axis only) | `Shift`+hold left and drag | README L99 |
| S12 | Arrow keys move the selection | Arrow keys | README L100 |
| S13 | Resize | `Q`/`E` (width) / `A`/`D` (height) | README L101 |
| S14 | Make all of the above move/scale/rotate use **1 px fine steps** | Hold `Ctrl` + any transform key | README L102 |
| S15 | Rotate | `L` / `R` | README L103 |
| S16 | Flip a single object | `V` / `H` | README L104 |
| S17 | **Flip the whole selection** (mirror every object in the selection) | `Shift+V` / `Shift+H` | README L105 |
| S18 | **Add a node to an entity/trigger** / insert a node after the current node | `N` | README L106-108 |
| S19 | Delete the selection | `Delete` | README L109 |
| S20 | Copy / cut / paste | `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | README L110 |

### 1.5 Brushes (the brush tool, corresponding to MER's "tile" T)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| B1 | Left-click places a tile | Left click | README L115; `tools/brush.lua` |
| B2 | Dragging = continuous brushing | Left drag | README L116 |
| B3 | **Middle-click = switch the material to the tile under the cursor** (eyedropper) | Middle click | README L117; `brushes.lua:getTile` |
| B4 | **Auto-fill 8-neighbors** (place one tile, the missing surrounding ones are filled in) | Automatic | source `brushes.lua:addNeighborIfMissing/addMissingNeighbors` |
| B5 | **Autotiling** driven by tileset metadata (mask lookup yields the four quadrant quads) | Automatic | source `autotiler.lua`: `checkMaskFromTilesWithBitmask` / `getAdjacencyBitmask` / `maskToBitmask` (bit order 7..0) / `maskToIgnoreBitmask` |

### 1.6 Shape tools (rectangle / bucket / line / circle / ellipse)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| F1 | Rectangle: drag out a filled rectangle | Left drag | `tools/rectangle.lua` |
| F2 | Bucket: fill a connected region of the same kind | Left click | `tools/bucket.lua` |
| F3 | Line: drag out a line | Left drag | `tools/line.lua` |
| F4 | Circle: drag the radius from the center | Left drag | `tools/circle.lua` |
| F5 | Ellipse: drag the bounding box | Left drag | `tools/ellipse.lua` |
| F6 | Delete/erase mode | Right click (same for all shape tools) | README L50 "right-click is usually delete/cancel"; MER is the same |

### 1.7 Rooms (the room tool; MER has no counterpart)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| R1 | **Place a new room** in the map view | tool mode=placement, left-drag a rectangle | source `tools/room.lua:18-29`, `manualRoomLogic=true` |
| R2 | **Select/drag rooms** in the map view, resize rooms directly | tool mode=selection | same as above |
| R3 | Room resize (Grow/Shrink ×4 sides) | 8 hotkeys, **unbound** by default | source `standard_hotkeys.lua`: `roomResize{Left,Right,Up,Down}{Grow,Shrink}` |
| R4 | Room list (multi-select, drag, double-click to enter) | Arrow-key navigation | `ui/windows/room_list.lua`; README L162 room transitions rely on "rooms adjacent + one Player spawn each" |

### 1.8 Stylegrounds (only meaningful for Celeste, see §4)

| # | Behavior | Shortcut / gesture | Source and notes |
| --- | --- | --- | --- |
| ST1 | Arrow keys navigate the styleground list | Arrow keys | README L121 |
| ST2 | Reorder the list (depth = list order) | `Alt+arrow keys` | README L122 |
| ST3 | Page-level parameters: parallax loop x/y, speed, color, alpha, fadeIn, etc. | Form | `ui/windows/stylegrounds_window.lua` (27663 B) |

### 1.9 Menus and windows (source `ui/lang/en_gb.lang:219-281` / `ui/menubar.lua`)

| Menu | Items | Does MER have a counterpart |
| --- | --- | --- |
| File | New / Open / Recent / Save / Save as / Exit | Partial (no Recent menu) |
| Edit | Undo / Redo / Settings | Partial (has Undo/Redo, no Settings) |
| View | Layers; Foreground Tiles / Background Tiles / Entities / Triggers / Foreground Decals / Background Decals visibility toggles; Trigger Categories (General/Camera/Audio/Visual); Dependencies Only (Entities/Triggers/Decals); Zoom to Extents | Partial (layer visibility is done with dots on the left; no category/dependency filtering; no Zoom to Extents) |
| Map | Stylegrounds / Dependencies / Metadata / Save Map Image | None (see §4) |
| Room | Add / Edit(configure current) / Delete | Partial (all of them are in the "Room" menu, but there are no room operations inside a map view) |
| Debug | Reload Everything / Scenes / Tools / Entities / Triggers / Effects / User Interface / Language Files; Redraw Map; Test Console | None (MER only has F5 re-render) |
| Help | About / Check For Updates / Open Config Directory | Partial (only "Shortcuts…" and "About") |

### 1.10 Debug / reload (README L126-130)

| # | Behavior | Shortcut | Notes |
| --- | --- | --- | --- |
| D1 | Reload entities/triggers (hot-reload after editing Lua definitions) | `F5` | Specific to data-driven scenarios |
| D2 | Clear the render cache and redraw | `F6` | Corresponds to MER's "re-render" |
| D3 | Reload tools | `F7` | |
| D4 | Reload everything | `Ctrl+F5` | |
| D5 | Restart Lönn | `Ctrl+Shift+F5` | |

### 1.11 Conventions that are not shortcuts but count toward "completeness"

| # | Convention | Lönn implementation | Why it counts as completeness |
| --- | --- | --- | --- |
| N1 | Visual keybinding configuration | `ui/windows/settings.lua` + the `keyboard_hotkey` widget capturing keys | Users can adapt the editor to their own muscle memory |
| N2 | The properties window is a **separate dockable window**, not a fixed sidebar | `ui/windows/tabbed_window.lua`, `selection_context_window.lua` | Compare multiple objects, watch while drawing |
| N3 | Property fields are **auto-generated** from metadata (15 widget types) | `ui/forms/*` | Adding an entity field does not require touching the editor UI |
| N4 | Periodic automatic backups + a retention cap | `backups.lua`: `backupRate` / `maximumFiles` / `createBackup` / `cleanupBackups` | Roll back after a crash or mistake |
| N5 | Map-level content (stylegrounds/metadata/dependencies) has dedicated windows | `stylegrounds_window.lua` / `metadata.lua` / `dependency_window.lua` | A map ≠ a set of rooms |
| N6 | Notification system (save success/failure/automatic backup) | `ui/windows/event_notifications.lua` (10423 B), `notification.lua` | Operation feedback |
| N7 | Save a map preview image | `map_image.lua`, `Map→Save Map Image` | Documentation/sharing |

### 1.12 Undo / Redo semantics (Lönn, evidenced from source)

Whether undo exists is only half of it; the other half is **granularity and configurability**. Lönn's implementation lives in `history.lua` (1002 B) + `structs/timeline.lua` + `snapshot_utils.lua` (6733 B):

| # | Semantics | Lönn implementation | Meaning |
| --- | --- | --- | --- |
| U1 | Snapshot granularity = **one layer of one room**, not the whole room/map | `snapshot_utils.lua:32-63` `getRoomLayerSnapshot(room, layer, description, itemsBefore, itemsAfter)`; `snapshotUtils.roomLayerSnapshot(callback, room, layer, description)` first `deepcopy`s that layer's items → `callback()` → then `deepcopy`s again | When only one layer changed, undo does not roll back other layers along with it |
| U2 | Every snapshot carries a **description text** | `structs/snapshot.lua:5` `res.description` | Undo hints can show labels like "moved 3 objects" |
| U3 | The stack has a **configurable limit**, unlimited by default | `defaults/config/editor.lua` `historyEntryLimit = false`; `structs/timeline.lua:78-83` drops the oldest with `table.remove(self.snapshots, 1)` when exceeded | Users can cap memory in Settings |
| U4 | Undo/redo marks "unsaved changes" and refreshes the timestamp | `history.lua:19-40`: `history.madeChanges = true`, `history.lastChange = os.time()` | The title bar `*` and automatic backups (`backups.lua`) both depend on it |
| U5 | An empty stack **fires an event** instead of failing silently | `history.lua:24` `sendEvent("editorHistoryUndoEmpty")`, `:33` `"editorHistoryRedoEmpty"` | The user knows "there is nothing left to undo" |
| U6 | Snapshots are committed **when a tool action ends** | `tools/selection.lua` 11 places (`729/754/774/794/813/830/945/1003/1138/1171/1237`), `tools/placement.lua:77`, `utils/brush_tool.lua:146`, `input_devices/room_resizer.lua:219,224`, `ui/windows/room_window.lua:229` | No intermediate snapshots during a drag |

---

## 2. MER current-state comparison table

Legend: **Has** = behavior equivalent (shortcuts may differ; differences are noted in the remarks); **Partial** = the capability exists but a key piece is missing or the entry point differs; **None** = no equivalent capability found in the source; **N/A** = a Celeste/Lönn-specific data structure or concept that has no counterpart under DELTARUNE/GMS2 (see §4 for details).

MER-side paths share the prefix `mapedit/src/ntl-mapedit/`, omitted in the table. Core evidence files: `EditorForm.cs` (main window, 4380 lines), `CanvasPanel.cs` (canvas interaction, 1454 lines), `EditorDocument.cs` (document/undo/selection, 1309 lines).

### 2.1 General Controls comparison

| Lönn item | Lönn key | MER status | MER evidence / difference notes |
| --- | --- | --- | --- |
| G1 New map | Ctrl+N | N/A | MER edits the whole `data.win` package (there is no "new map" concept). `Ctrl+N` is taken by "new room (duplicate current)"; `EditorForm.cs:3342-3428` ProcessCmdKey + the `BuildMenu` room menu |
| G2 Open map | Ctrl+O | Has | Menu "File → Open data.win…" Ctrl+O; `EditorForm.cs:1251-1243` `OpenDialog()` / `OpenPath` |
| G3 Drop to open | Drag and drop | Has (limited to .win) | `EditorForm.cs:1203-1234` `WireFileDrop` → `IsDroppedWin` only accepts `*.win` / `data.win`; `OnFileDragDrop` calls `OpenPath(files[0], false)` |
| G4 Save | Ctrl+S | Has | Menu + ProcessCmdKey; saving also generates the mod automatically (`ShowHelp` text at `EditorForm.cs:3277-3314`) |
| G5 Save as | Ctrl+Shift+S | Has | Menu "Save as" Ctrl+Shift+S |
| G6 New room | Ctrl+T | Partial | In MER these are `Ctrl+N` "New room (duplicate current)" and `Ctrl+Shift+N` "New blank room"; `Ctrl+Shift+T` is taken by "new tile layer" (`EditorForm.cs:202-337`) |
| G7 Configure the current room | Ctrl+Shift+T | Partial | No dedicated room properties window; room properties appear in the right Inspector when **nothing is selected** (`EditorForm.cs:1778-1847`: read-only name/width/height/background color/layer list/read-only vanilla room fields/statistics). `Ctrl+Shift+T` is instead new tile layer |
| G8 Move room 8px | Alt+arrow keys | N/A | GMS2 rooms **have no world coordinates** (rooms are independent and switched with `room_goto`), so "move a room on the map" has no counterpart. MER's counterpart is the "rooms sorted by story order" view (`EditorForm.cs:202-337` View menu + `ShowHelp` L3277-3314) |
| G9 Move room 1px | Ctrl+Alt+arrow keys | N/A | Same as above |
| G10 Delete room | Alt+Delete | Has (different key) | "Room → Delete room" `Ctrl+Delete`; `ProcessCmdKey` lets `Ctrl+Delete` through (`EditorForm.cs:3360-3394`) |
| G11 Undo | Ctrl+Z | Has | `EditorDocument.cs:28` `Stack<RoomSnapshot> _undo`; `PushUndo` 676 / `Undo` 695 / `Redo` 704; menu "Edit → Undo" |
| G12 Redo | Ctrl+Shift+Z | Has | Two bindings for compatibility: `Ctrl+Y` and `Ctrl+Shift+Z` (`ProcessCmdKey` 3360-3394); `EditorDocument.cs:704` |
| G13 Wheel zoom | Mouse wheel | Has | `CanvasPanel.cs` wheel zoom (`ShowHelp` L3247 "wheel zooms around the cursor") |
| G14 Ctrl+plus/minus zoom | Ctrl+= / Ctrl+- | Partial | There are zoom buttons "＋/－" and "Zoom in/Zoom out" menu items (`EditorForm.cs:419-481`, `EditorForm.cs:202-337`), but **no Ctrl+plus/minus keybinding was found** (not listed in `ProcessCmdKey`) |
| G15 Zoom to map extent | Double middle-click | None / N/A | `CanvasPanel.cs:146` only has `FitToView()` (fits the **current room**), and the menu "View → Fit to window" `EditorForm.cs:202-337`; there is no "all rooms extent" concept (GMS2 has no room coordinates) |
| G16 Fullscreen | F11 | None | Neither `ProcessCmdKey` (3342-3428) nor the menus have fullscreen |
| G17 Arrow-key navigation in lists | Arrow keys | Has | Rooms/objects/layers are all WinForms `ListBox` (`EditorForm.cs:17,21,541-579`), with native arrow-key navigation |
| G18 Configurable keybinds | Settings window | None | No Settings window and no keymap config file; `Help → Shortcuts…` is just a `MessageBox` (`EditorForm.cs:3277-3314` `ShowHelp`). Keybindings are hardcoded in `ProcessCmdKey` (3342-3428) |
| G19 Menu item tooltips | Hover | Partial | ToolTip infrastructure exists (`EditorForm.cs:36,83,423`) and context menus set `ShowItemToolTips = true` (2746); but main menu items have no tooltips, and there is no unified `ui/tooltip.lua`-style hover help |

### 2.2 Tools and tool switching comparison

| Lönn item | Lönn key/mechanism | MER status | MER evidence / difference notes |
| --- | --- | --- | --- |
| T1 Tool panel is a vertical strip on the right, click to use | Click | Partial | MER's toolbar is a **horizontal row at the top** (`EditorForm.cs:419-481`, 11 buttons), click to use; position/shape differ |
| T2 Number keys select tools | 1-9 | None (different keys) | MER uses **letter keys**: `V` select `H` pan `B` place `X` erase `T` tile `R` rectangle `L` line `C` circle `E` ellipse `K` bucket `S` tile select (`EditorForm.cs:3395-3426`); no number keys |
| T3 Tools carry a layer (placement can use entities/triggers/decal layers; remembered across tool switches) | Tool panel dropdown | Partial | MER has a **global** `_canvas.TargetLayer` plus the layer list selection (`EditorForm.cs:606-610`, `1419-1425`), not remembered per tool |
| T4 Tools carry a mode (room's placement/selection) | Tool panel | None | Tools are a flat enum `EditorTool` (`CanvasPanel.cs:9-22`: Select/Pan/Place/Erase/Tile/TileRect/TileLine/TileCircle/TileEllipse/TileFill/TileSelect), with no mode layer |
| T5 F7 reload tools | F7 | N/A | Tools are compiled into C#; there is no runtime reload |

### 2.3 Placements comparison (MER's "place" B tool)

| Lönn item | Lönn key | MER status | MER evidence / difference notes |
| --- | --- | --- | --- |
| P1 Left-click places | Left click | Partial | `CanvasPanel.cs:1392-1418` `PlaceAt`: **requires selecting `PlaceObject` in the right object list first**, then left-click places; after placing, the place tool is retained for repeated clicks, but **there is no "hold and drag to place continuously"** |
| P2 Ctrl+left-click precise placement (1px) | Ctrl+left click | None | `OnMouseDown` (`CanvasPanel.cs:1121-1195`) has no modifier branches; `SnapPoint()` only aligns when snapping to the grid, with no 1px/8px granularity concept |
| P3 Right-click opens properties of the object under the cursor | Right click | Partial | Right-click does `Pick` then `SelectOnly` (`CanvasPanel.cs:1171-1180`), after which the right Inspector updates (`EditorForm.cs:1563-1847`); but right-click pops up the **battle/dialogue/cutscene** menu (`EditorForm.cs:2753-2819` `BuildCanvasContextMenu`), not a general properties window |
| P4 Left-drag while placing to set the size | Left drag | None | `PlaceAt` only calls `RoomEdit.AddInstance` (fixed size); there is no drag-to-size branch |
| P5 Middle-click clones the object under the cursor | Middle click | None | **Middle-click is taken by panning**: `CanvasPanel.cs:1130` `panStart = e.Button == MouseButtons.Middle \|\| ...` |
| P6/P7 Q/E/A/D resize width/height | Q E A D | None | `ProcessCmdKey` (3342-3428) has no Q/E/A/D; `Q`/`A`/`D` are unbound |
| P8 L/R rotate | L R | None | `L` is taken by "line" and `R` by "rectangle"; there is no rotate command (grep `Rotate\|Flip` in `EditorForm.cs` gives **0 hits**) |
| P9 V/H flip | V H | None | `V` is taken by "select" and `H` by "pan"; there is no flip command |

### 2.4 Selections comparison (MER's "select" V tool)

| Lönn item | Lönn key | MER status | MER evidence / difference notes |
| --- | --- | --- | --- |
| S1 Left-click selects | Left click | Has | `CanvasPanel.cs:1197-1241` `StartSelect`; decides what gets selected by `Math.Min(instance depth, native tile depth, sprite depth)` (1202-1221) |
| S2 Repeated clicks cycle through overlaps (small→large) | Left click repeatedly | None | `RoomGeometry.cs:48-65` `Pick` walks visible layers in ascending `LayerDepth` and, within a layer, **takes the first Bounds hit from back to front** and returns immediately; there is no cycling list |
| S3 Rubber-band select | Left drag | Has | Dragging in empty space → `Rubber` band; `OnMouseUp` (1342-1386) collects intersecting instances with `SelectMany(hits, shift)` |
| S4 Shift rubber-band adds to the selection | Shift+drag | Has | Same `SelectMany(hits, shift)`; Shift+left-click on an instance is `ToggleSelection` (`CanvasPanel.cs:1224`) |
| S5 Select all similar objects | Shift+double-click | None | grep `SelectAllSimilar` / `SelectSimilar` / `相似` across the whole directory gives **0 hits** |
| S6 Strict similar selection | Ctrl+Shift+double-click | None | Same as above |
| S7 Select all | Ctrl+A | Has | Menu "Edit → Select all instances" Ctrl+A; `ProcessCmdKey` 3360-3394; applies only to the **instance** selection set; tile selection has its own Ctrl+A inside the `S` tool (`ShowHelp` L3277-3314) |
| S8 Clear the selection | Ctrl+Shift+A | None (different key) | MER uses `Esc` to deselect (`ProcessCmdKey` 3360-3394); there is no Ctrl+Shift+A |
| S9 Right-click opens properties | Right click | Partial | Same as P3: right-click first does `Pick`+`SelectOnly`, then pops up the battle/dialogue menu (`EditorForm.cs:2753-2819`) |
| S10 Drag to move the selection | Left drag | Has | `CanvasPanel.cs:1300-1326` `MoveDrag`; the first move calls `PushUndo` |
| S11 Shift axis-locked drag | Shift+drag | None | `MoveDrag` has no modifier branches (`CanvasPanel.cs:1300-1326`) |
| S12 Arrow keys move | Arrow keys | Has (different step) | `EditorForm.cs:3421-3424`: **1px** by default, **8px** while holding `Shift` |
| S13 Q/E/A/D resize | Q E A D | None | Unbound; resizing is only possible through the right Inspector's numeric fields (`EditorForm.cs:1563-1847`) |
| S14 Ctrl fine steps | Ctrl+any transform | Partial (inverted) | MER's arrow keys are **1px by default** and Shift gives 8px (3379-3382), so the "default 8px aligned step" tier is missing |
| S15 L/R rotate | L R | None | L/R are taken by the line/rectangle tools; `grep Rotate` / `grep Flip` gives 0 hits in `EditorForm.cs` |
| S16 V/H flip a single object | V H | None | V/H are taken by the select/pan tools |
| S17 Shift+V/H flip the selection | Shift+V H | None | Same as above |
| S18 N adds a node | N | N/A | Celeste entity/trigger node lists; GMS2 has no node concept (vanilla path layers are separate resources; the MER Inspector shows path layers read-only, `EditorForm.cs:1817-1838`) |
| S19 Delete | Delete | Has | Menu "Edit → Delete selected" Del; `ProcessCmdKey`; `EditorDocument.cs:642` `DeleteSelectedInstances` |
| S20 Copy/cut/paste | Ctrl+C/X/V | Has | Menu + `ProcessCmdKey`; `EditorDocument.cs:587` clipboard `_clipboard.Add((RoomEdit.Clone(inst), ...))`; also supports `Ctrl+D` duplicate and `Ctrl+I` invert selection |

### 2.5 Brushes comparison (MER's "tile" T / tile select S)

| Lönn item | Lönn key | MER status | MER evidence / difference notes |
| --- | --- | --- | --- |
| B1 Left-click places a tile | Left click | Has | `CanvasPanel.cs:1121-1195` tile tools draw with the left button and erase with the right; `ShowHelp` L3239 "drag left to paint continuously, drag right to erase continuously" |
| B2 Drag continuously brushes | Left drag | Has | Same as above (the `TilePaint` state machine) |
| B3 Middle-click switches the material to the tile under the cursor (eyedropper) | Middle click | Partial (different key) | MER picks with **`Alt`+left-click** `PickTileAsBrush` (`ShowHelp` L3239, `CanvasPanel.cs:1121-1195`); middle-click is pan |
| B4 Auto-fill 8-neighbors | Automatic | None | grep `addNeighborIfMissing` / `addMissingNeighbors` / `邻接` across the whole MER directory gives **0 hits** |
| B5 Autotiling (mask lookup) | Automatic | None | grep `AutoTile` / `autotile` / `自动瓦片` / `自动拼接` gives **0 hits**; `TilePaletteDialog.cs` only does "slice the tileset into cells and pick a tile" (`TilePaletteDialog.cs:238-242` `PickedNative`, `:302` zoom step) |
| — | — | **MER-only** | The "tile select" `S` tool: rubber-band multiple tiles, drag to move, `Ctrl+C/V/D` copy/paste, right-click deletes a single tile (`ShowHelp` L3277-3314; `EditorDocument.cs:178` `TileSelectionCount`, `:339` `NativeSelectionCount`) |

### 2.6 Shape tool comparison

| Lönn item | Lönn key | MER status | MER evidence / difference notes |
| --- | --- | --- | --- |
| F1 Rectangle | Tool 5 | Has | `EditorTool.TileRect` (`CanvasPanel.cs:9-22`), `R` key (`EditorForm.cs:3395-3426`); right-click erases the whole area |
| F2 Bucket | Tool 6 | Has | `TileFill`, `K` key; `ShowHelp` L3246 "left-click replaces a connected region of the same tile, right-click erases the whole area" |
| F3 Line | Tool 7 | Has | `TileLine`, `L` key |
| F4 Circle | Tool 8 | Has | `TileCircle`, `C` key (drag the radius from the center) |
| F5 Ellipse | Tool 9 | Has | `TileEllipse`, `E` key |
| F6 Erase mode of shape tools | Right click | Has | Every shape tool erases the whole area on right-click (`ShowHelp` L3243-3246) |

### 2.7 Rooms / Stylegrounds comparison

| Lönn item | MER status | MER evidence / difference notes |
| --- | --- | --- |
| R1 Place a new room in the map view | N/A | GMS2 rooms have no coordinates, so room-level placement does not exist (§4.1); MER's counterpart is "Room → New room/New blank room" (`EditorForm.cs:202-337`) |
| R2 Select/drag rooms in the map view, resize | N/A | Same as above; resizing a room happens in the numeric fields of the Inspector's room properties area (`EditorForm.cs:1778-1810` range) |
| R3 Room resize 8-direction hotkeys | N/A | Same as above |
| R4 Room list (multi-select/drag/double-click to enter) | Has | The list is a multi-select `ListView` with drag reordering, thumbnails, a **filter box**, **sorting by story order** and a **context menu**. Selection/filter/jump fixes (2026-12-02, task 19): an empty filter result no longer fake-selects the first row; a single click opens the clicked room; double-click opens the row under the cursor; "jump to room by name" (dialogue lookup, battle / dialogue / cutscene lists) resolves against the whole room table, clears the filter first when the target is hidden by it, and reports a failure instead of claiming success when the room does not exist. Selection model lives in `RoomListNav.BuildRows` / `SelectedRowAfterRebuild` / `ResolveJump` |
| ST1/ST2 Styleground list and reordering | N/A | MER has no styleground concept (§4.2); the background is handled by a layer's background properties (`EditorForm.cs:1778-1847` background layer sprite + horizontal/vertical tiling + stretch + background color) |
| ST3 Styleground parameter form | N/A | Same as above |

### 2.8 Menus / Debug / experience conventions comparison

| Lönn item | MER status | MER evidence / difference notes |
| --- | --- | --- |
| File → Recent list | None (underlying capability exists) | Recent files are only used to **restore the last opened file on startup**: `StartupTarget.cs:9` `RecentStore`, `EditorForm.cs:1325` `RecentStore.Record(path)`, `EditorForm.cs:3321` startup resolution; the menu has no Recent submenu |
| Edit → Settings | None | No editor settings window; `SettingsEditDialog.cs` is for **mod settings entries** (entries of the in-game Neutraled settings panel), not editor settings |
| View → per-layer visibility toggles / Trigger Categories / Dependencies Only | Partial | Layer visibility is done with the dots in the left layer list (`ShowHelp` L3277-3314) and the Inspector's "Layer visible" checkbox (`EditorForm.cs:1796-1802`); **there is no layer locking** (grep `Locked` / `锁定` gives 0 hits); no category/dependency filtering |
| View → Zoom to Extents | None / N/A | Only `FitToView()` (`CanvasPanel.cs:146`, current room) |
| Map → Stylegrounds / Dependencies / Metadata / Save Map Image | None | See §4; MER's mod dependencies live in "Battle → mods manifest (mods.json)…" (`ModsManifestDialog.cs:13`) |
| Room → Add / Configure / Delete | Has | The "Room" menu (`EditorForm.cs:202-337`): new room (duplicate current) Ctrl+N / new blank room Ctrl+Shift+N / duplicate current room Ctrl+Shift+D / rename F2 / delete room Ctrl+Delete / restore rooms to story order; **there is no separate "configure current room" window** (properties are in the Inspector) |
| Debug → Reload Everything / Scenes / Tools / Entities / Triggers / Effects / UI / Language | None | Only `F5` "re-render" (`EditorForm.cs:3395-3426` + View menu), which corresponds to Lönn's F6 Redraw, not to reloading data definitions |
| Debug → Test Console | None (capability elsewhere) | There is no console window in the GUI; the equivalent capability is in the **agent-mode command line** (`Program.cs` 1949 lines, 66 console commands, see `docs/AGENT_PROTOCOL.md`) |
| Help → Check For Updates / Open Config Directory | None | Only "Shortcuts…" (MessageBox) and "About" |
| N1 Visual keybinding configuration | None | Same as G18 |
| N2 Properties window as a separate dockable window | Partial | A fixed Inspector panel on the right (`EditorForm.cs:1563-1847`), no docking/floating/tabs |
| N3 Auto-generated property fields from metadata | N/A (different architecture) | Handwritten `RebuildInspector` with five states: tile / native GMS2 tile / sprite instance / multi-select / single instance / room; adding a field requires editing C# |
| N4 Periodic automatic backups + retention cap | Partial | Only a **one-time** `.bak` on save: `EditorDocument.cs:1271-1273` `var bak = path + ".bak"; if (!File.Exists(bak)) File.Copy(path, bak);` (keeps only the first copy, no rotation, no interval); grep `AutoSave` / `自动保存` gives 0 hits |
| N5 Dedicated windows for map-level content | Partial | There is a mods manifest (`ModsManifestDialog.cs`) and Mod settings entries (`SettingsEditDialog.cs`); no metadata / dependency / stylegrounds windows |
| N6 Notification system | Partial | Status bar + long text attached as a ToolTip: `SetStatusLine` (`EditorForm.cs:1528-1534`), `_statusTip` (`EditorForm.cs:36`); no notification queue/history |
| N7 Save a map preview image | None | No ability to export room/map PNGs (`RoomRender.cs` is only used for canvas rendering) |

### 2.9 Where MER leads Lönn (do not lose these while aligning)

| Capability | MER implementation | Does Lönn have it |
| --- | --- | --- |
| Direct read/write of the whole `data.win` package (GMS2 resource tree/sprites/texture pages/objects/rooms) | `UndertaleModLib`; `EditorDocument.cs` 1309 lines | None (it reads .bin maps + external assets only) |
| Editing vanilla maps | Open the vanilla baseline (read-only) → changes are written as overrides under `Neutraled/editor/` + mod generation (`ShowHelp` L3251-3253) | None (requires copying the map into the mod directory first) |
| Battle / dialogue / cutscene editors | `BattleEditDialog.cs`(980) / `DialogueEditDialog.cs` / `CutsceneEditDialog.cs`(626) / `BattleRuntimeTemplates.cs`(2089) | None |
| Vanilla dialogue text overrides (by lang key) | `VanillaDialogueEditDialog.cs`, `Ctrl+Shift+E` | None |
| Viewing vanilla event-code references/decompiled code | `VanillaCodeDialog.cs`, `VanillaCode.cs`(1388), `DumpCode.cs`(513) | None |
| Resource browser (rooms/objects/sprites/backgrounds/fonts/sounds/scripts/shaders/sequences/timelines/texture pages/paths) | `ResourceBrowserDialog.cs`, `F4` | Partial (Lönn only has entity/trigger lists) |
| One-click mod generation + mods.json manifest + .ntlmod export/install | Battle menu (`EditorForm.cs:202-337`), `ModsManifestDialog.cs` | None |
| Room diff/patch (room patch) | `RoomDiff.cs`(472), `RoomPatchApply.cs`(503) | None |
| Tile palette (slice the tileset into cells and pick, non-modal) | `TilePaletteDialog.cs`(440): `:238-242` `PickedNative`, `:302` zoom step | Partial (Lönn relies on tileset metadata + the brush panel) |
| Built-in self-tests (run editing logic without a GUI) | `MapeditSelfTest.cs`, `BattleSelfTest.cs`(773), `NativeTilesSelfTest.cs`(544) | None |
| Unified dark theme | `Theme` (many `Theme.*` uses in `EditorForm.cs`) | Has (three themes light/lighter/dark) |

### 2.10 Undo / Redo semantics comparison (corresponding to §1.12)

| # | Lönn | MER | Verdict |
| --- | --- | --- | --- |
| U1 | Snapshot = deep copy of the before/after state of a **single layer** of a single room | Snapshot = the **entire room** (`EditorDocument.cs:28` `Stack<RoomSnapshot>`, `PushUndo` 676) | **Partial**: the undo result is correct, but the granularity is coarse — changing one tile also rolls back the whole room and keeps the whole room in memory |
| U2 | Snapshot carries a `description` | `UndoLabel` only gives the room name (`EditorDocument.cs:672`) | **None**: menus/hints can only say "Undo (room name)" and cannot say what is being undone |
| U3 | `historyEntryLimit` is configurable (unlimited by default) | No limit and no configuration (grep `UndoLimit`/`MaxUndo`/`撤销上限` **0 hits**) | **None** (P1-8) |
| U4 | `madeChanges` + `lastChange` drive the unsaved marker and automatic backups | A complete `Dirty` flag (`EditorDocument.cs:23`, `MarkDirty` in 20+ places; title bar `*` `EditorForm.cs:1551`, status bar `1522`, close confirmation `3162`) | **Has** (it just has no automatic-backup consumer yet, see P0-11) |
| U5 | An empty stack fires an event | An empty stack silently returns false and the button is grayed out (`EditorForm.cs:1557`, `447/451`) | **Partial**: you can see the button is gray, but there is no hint when clicking does nothing |
| U6 | Snapshots are committed when a tool action ends | `PushUndo()` before the action (`EditorDocument.cs:243/260/276/294/316/409/435/499/606/627/646` and 20+ other places), with `DiscardLastUndo` handling "this stroke changed nothing" (688) | **Has** (semantically equivalent: MER records first and then changes, Lönn compares after changing) |

---

## 3. Gap list (ordered by user-perceived value)

Ordering principle: **P0 = without it, it is not a map editor** (basic editing actions missing or only possible via numeric fields instead of the mouse); **P1 = high-frequency efficiency** (used every day, but you can work around it); **P2 = advanced/polish** (nice to have, or only valuable at scale).

Effort estimates: S ≈ under half a day, M ≈ 1–2 days, L ≈ 3+ days (assuming one person already familiar with the code).

### 3.1 P0 — Affects basic editing

> **Implementation status (updated 2026-11-18)**: P0-1 … P0-11 are **all implemented and passing self-tests** (`mapedit mapedit-test` 341 PASS / 0 FAIL). The table below lists where each landed and its commit; the original gap descriptions are kept in the subsections below for retrospection on "why it was missing back then".
>
> | Item | Landing point | Commit |
> | --- | --- | --- |
> | P0-1 keyboard transforms | `EditorDocument.ApplySelectionTransform` / `EditorForm.TransformSelection`, `Keymap.cs` | 8ad2378 |
> | P0-2 middle-click clone | `CanvasPanel.CloneMiddlePick` / `EditorDocument.CloneInstance` | 8ad2378 |
> | P0-3 cycle through overlaps | `RoomGeometry.PickAll` / `NextInCycle` / `CanvasPanel.CycleOverlappingPick` | 8ad2378 |
> | P0-4 select similar | `RoomEdit.SameObjectInstances` / `CanvasPanel.SelectSimilarUnderCursor` / `EditorForm.SelectSimilarFromSelection` | 8ad2378 |
> | P0-5 bulk properties on multi-select | `EditorDocument.TryGetUniform` / `SetAll` / `MoveSelectionToLayer`, the seven-field bulk area in `EditorForm` | 8ad2378 |
> | P0-6 autotiling | `AutoTile.cs` / `AutoTileRuleDialog.cs` / `EditorDocument.FixAutoTileNeighbors` (phase 1: rules + fill neighbor gaps) | fc4576b |
> | P0-7 tile flip write-back | `TileFlags.cs` / `EditorDocument.ApplyTileFlags` / `EditorForm.ApplyNativeTileFlags` | 8ad2378 |
> | P0-8 keymap system | `Keymap.cs` / `KeymapDialog.cs` (`%APPDATA%\Neutraled\mapedit-keys.json`) | 8ad2378 |
> | P0-9 drag-to-place continuously | `PlaceDragTracker.cs` / `CanvasPanel.PlaceAt(…, pushUndo)` | 8ad2378 |
> | P0-10 right-click properties routing | `CanvasMenuTarget.cs` / `EditorForm.WithMenuTarget` / `ShowInstanceProperties` | 8ad2378 |
> | P0-11 backup rotation | `EditorDocument.BackupWithRotation` / `RotateBackups` / `CleanupStaleBackups` (300s throttle, keeps 10 copies) | 8ad2378 |
>
> Known gaps: autotiling is not wired into bucket fill and has no "auto-learning"; the 4×4 corner mapping is conservative; backup peak is about 187MB per chapter.

#### P0-1 Selected objects have no keyboard transform system (resize/rotate/flip/axis lock/fine steps all missing)

- **Lönn convention**: S13/S14/S15/S16/S17 + P6-P9 — `Q/E/A/D` resize width/height, `L/R` rotate, `V/H` flip, `Shift+V/H` flip the whole selection, hold `Ctrl` for 1px fine steps; `Shift`+drag = axis lock (S11).
- **MER current state**: `ProcessCmdKey` (`EditorForm.cs:3342-3428`) has no transform branches for Q/E/A/D/L/R (and L/R are taken by the line/rectangle tools); `MoveDrag` (`CanvasPanel.cs:1300-1326`) has no Shift/Ctrl branches; `grep Rotate`, `grep Flip` give **0 hits** in `EditorForm.cs`. Transforms are only possible via: drag (grid snapping) + the property panel's numeric fields (`EditorForm.cs:1563-1847`).
- **User-perceived**: laying out a row of bricks or aligning one object means repeatedly "drag → click a property field → type a number → press Enter"; bulk placement is basically impossible.
- **Implementation notes**:
  1. Add `TransformSelection(int dx, int dy, int dw, int dh, int rotateDeg, bool flipH, bool flipV)` to `EditorDocument`: iterate the `RoomEdit.Instance` selection set; for instances change `X/Y + ScaleX/ScaleY + Rotation` (GMS2 instances have no independent width/height; width/height = sprite size × scale), for native tiles change `X/Y + Width/Height + Flags`. Unified `PushUndo` + `MarkDirty` + `RefreshRoom`.
  2. In the `_canvas` branch of `EditorForm.ProcessCmdKey` (`EditorForm.cs:3395-3426`) add: `Q/E` → `dw=∓8` (∓1 with `Ctrl`), `A/D` → `dh`, `R/L` → `rotateDeg=±90`, `V/H` → flip; `Shift+V/H` → mirror the whole selection (flip each object's X about the selection center). **Note the conflict with the existing tool letter keys**: `V/H/L/R/E` are already taken by tools (`EditorForm.cs:3395-3426`); suggested fix: "when the selection is non-empty, transforms take priority; when empty, switch tools", or change the tool keys to number keys (see P0-8).
  3. `CanvasPanel.MoveDrag`: with `Shift`, compare `Math.Abs(dx)` and `Math.Abs(dy)` and keep only the larger axis (axis lock); with `Ctrl`, skip grid snapping and use 1px.
- **Effort**: M (the hard parts are the keybinding conflicts and the "width/height" semantic mapping, not the logic itself)

#### P0-2 There is no "middle-click clone" (duplicating an object requires Ctrl+C/Ctrl+V or Ctrl+D first)

- **Lönn convention**: P5 — middle-click clones the object under the cursor directly.
- **MER current state**: middle-click = pan, `CanvasPanel.cs:1130` `panStart = e.Button == MouseButtons.Middle || ...`. Duplication is only possible with `Ctrl+D` (menu "Duplicate") / `Ctrl+C`+`Ctrl+V` (`EditorForm.cs:3360-3394`, `EditorDocument.cs:587`).
- **User-perceived**: laying out a row of identical objects (the most common thing in DELTARUNE maps: fences/boxes/torches/save points) costs three keystrokes or a trip to the menu at every step.
- **Implementation notes**: add hit testing to the middle-button branch of `CanvasPanel.OnMouseDown` (1118-1195): if `Pick(...)` hits an instance → run `EditorDocument`'s existing duplicate logic (the method behind `Ctrl+D`), then `SelectOnly(new instance)` and enter the drag state; only pan if nothing is hit (or if the middle-drag exceeds 3px). Alternatively keep the rule "middle-drag = pan, middle-click = clone" to avoid breaking the current panning feel.
- **Effort**: S

#### P0-3 Overlapping objects cannot select the lower one (there is no "repeated clicks cycle through overlaps")

- **Lönn convention**: S2 — consecutive left-clicks at the same position cycle through the selection set "small→large".
- **MER current state**: `Pick` (`RoomGeometry.cs:48-65`) walks by layer depth and `return`s on the first hit, so it can only ever select the topmost one.
- **User-perceived**: vanilla maps are full of "objects stacked on objects" (an NPC beside a wall, a door behind decoration); lower objects **cannot be selected with the mouse** and can only be found through the property panel/resource browser by instance id — a real defect.
- **Implementation notes**: split `Pick` into `PickAll(x,y) → List<Instance|NativeTile|Sprite>` (using the same depth comparison via `Math.Min(...)`, with all hits sorted large to small); `StartSelect` (1197-1241) caches `_pickCycle` + `_pickCycleIndex` + `_pickCycleAnchor`, and clicking again at the same anchor (±2px) increments the index modulo the count. Be careful to distinguish this from "dragging": only movement past a threshold counts as a drag; otherwise keep the cycle context after the button is released.
- **Effort**: M

#### P0-4 There is no "select all similar objects" (bulk change of the same tile / same object)

- **Lönn convention**: S5/S6 — `Shift`+double-click selects all similar, `Ctrl+Shift`+double-click is stricter.
- **MER current state**: grep `SelectAllSimilar` / `SelectSimilar` / `相似` across the whole directory gives **0 hits**. Only `Ctrl+A` select-all and `Ctrl+I` invert selection exist.
- **User-perceived**: wanting to "move every obj_xxx in this room by 8px together" or "swap this batch of grass tiles as a whole" — impossible; you can only click them one by one or select all (which drags other things along).
- **Implementation notes**: add `MouseDoubleClick` to `CanvasPanel` (or check `e.Clicks == 2` in `OnMouseDown`); after a hit, walk the current room by a "similarity key": instances = `(ObjectIndex, ScaleX, ScaleY, Rotation, layer)`; native tiles = `(TileID, Flags, layer)`; tile brushes = `(source rect, tileset)`. The `Ctrl+Shift` version ignores "rotation/scale/layer" and compares object type only. Feed the hit set into `SelectMany(hits, shift)` (already present at `CanvasPanel.cs:1327-1372`).
- **Effort**: M

#### P0-5 The property panel cannot edit on multi-select (only delete + align)

- **Lönn convention**: S13/S14 + N2 — after multi-selecting, edit properties and transform from the keyboard directly; the properties window is separate.
- **MER current state**: the multi-select state of `RebuildInspector` (`EditorForm.cs:1563-1847`) only has "delete + 8 align buttons (left/center X/right/top/center Y/bottom/distribute X/distribute Y)".
- **User-perceived**: selecting 20 objects and wanting to make their widths equal, or reset rotation to zero — you can only change them one at a time.
- **Implementation notes**: add a "bulk fields" group to the multi-select state of `RebuildInspector`: X/Y/scale X/scale Y/rotation/color/layer. Value rule: if all objects share a value, show that value; if they differ, show empty and put a placeholder hint in the input; on write, change only the fields the user edited (avoid flattening differing values). Underneath, add `TryGetUniform<T>` / `SetAll<T>` helpers to `EditorDocument`.
- **Effort**: M

#### P0-6 Tiles have no autotiling / adjacency completion (the main tileset painting flow)

- **Lönn convention**: B4/B5 — placing one tile automatically fills the 8 neighbors; a tileset mask yields the four quadrants automatically.
- **MER current state**: `AutoTile`/`autotile`/`自动瓦片`/`自动拼接` across the whole directory gives **0 hits**; `addNeighborIfMissing`/`addMissingNeighbors`/`邻接` **0 hits**. A stroke writes a single tile, and `CanvasPanel`'s `TilePaint` only repeats the brush.
- **User-perceived**: the grass/water/brick edges of vanilla DELTARUNE maps all come as **matched edge sets**; hand-picking variants to draw one edge is nearly infeasible — this is the divide between "can draw a decent-looking map" and "can only modify existing maps".
- **Implementation notes** (**do not copy Celeste's tileset mask data format**; DELTARUNE tilesets do not have that metadata, see §4.5):
  1. Add `mapedit/src/ntl-mapedit/AutoTile.cs`: a rule = "target tile → the set of tiles that should appear in the 8-neighborhood (or a 3×3/4×4 patch)"; rules are stored in `Neutraled/editor/autotile/<tileset>.json`.
  2. **Rule source A (automatic learning, a DELTARUNE-specific advantage)**: scan every vanilla room in data.win, count `(tileId, direction) → neighbor tileId` frequencies, take high-frequency combinations as candidate rules, and let the user confirm/trim them in `TilePaletteDialog`. Vanilla rooms are a ready-made training set — something Lönn cannot do.
  3. **Rule source B (manual)**: add a "set as 3×3 patch" entry to `TilePaletteDialog` (`TilePaletteDialog.cs:238-242` `PickedNative`), where the user rubber-bands a batch of tiles and marks center/edges.
  4. After a stroke, call `FixNeighbors(room, x, y, layer)`: recompute only the affected cell and its 8 neighbors, replacing the cell with the matching variant when a rule exists; repeat until stable (depth limit 2).
  5. Toggle: editor menu "View → Autotile" (off by default, to avoid accidentally modifying vanilla maps).
- **Effort**: L (rule learning + recompute on paint + UI marking; can be split into two phases: manual rule table first, automatic learning second)
- **Implementation status (2026-11-18)**: phase 1 (P0-6a) has landed — `AutoTile.cs` (pure rule logic + JSON read/write + neighbor-gap filling BFS with depth limit 2), `AutoTileRuleDialog.cs`, `TilePaletteDialog` right-drag rubber-band of 3×3/4×4 then "Set as patch…", View menu "Autotile (fill empty neighbors by rule after painting)" off by default, `EditorDocument.FixAutoTileNeighbors` (shares one undo with the stroke). Commit fc4576b.
- **Coordinate-unit bug (found and fixed 2026-12-01)**: `CanvasPanel.CommitTileCells` computed the native grid cells (`NativeCells`) for the cell edit but then handed the *pixel* cells to `ApplyAutoTile`, whose rule engine indexes cells by grid coordinate. Consequence: brush, drag painting and the shape tools (rect/line/ellipse, all of which funnel through `CommitTileCells`) looked up the wrong cells and filled nothing useful, while the bucket fill (`ChangedCells` → grid cells) worked — so the feature looked "half broken". Fixed by converting once at the call boundary and passing `layerCells` to the rule engine (native = grid cells, legacy = pixel cells, which the rule engine rejects anyway). Covered by the `autotile-units` self-test group (21 assertions) and verified in the GUI: one brush click now yields `Place 25 tiles (autotile filled 24 cells)` instead of a single cell.
- **Still missing (P0-6b, next batch)**: (1) **rule source A is not implemented** — the `Neutraled/editor/autotile/` directory does not exist yet and there are zero rule files, so with default settings turning on "Autotile" actually does nothing, i.e. it is an empty feature; (2) bucket fill (`BeginTileFill`) is not wired to autotiling; (3) the 4×4 corner mapping is conservative (only the ring immediately around the center is used).
- **P0-6b suggested approach**: implement "learn rules from a room selection" — the user rubber-bands a region on a **vanilla map that is already drawn**, scans every `(center tile, 8 neighbors)` combination inside the region, aggregates them into rules by frequency (take the mode of the neighborhood, discard low-frequency noise), and writes them into `<tileset>.json`. This path does not need to guess tileset metadata and uses the vanilla art as the only evidence, consistent with the cautious principle in §4.4.

#### P0-7 Tile flip/rotate flags cannot be edited (read-only)

- **Lönn convention**: P9/S16 — `V`/`H` flip (Celeste tiles also have rotation and flips).
- **MER current state**: the render side supports it (`GameData.cs:203-225` `FlagsToRotateFlip`), but the Inspector for native GMS2 tiles only **displays** `Flags` (the native tile state starting at `EditorForm.cs:1610-1616`), with no write entry point; `grep Rotate`/`Flip` gives 0 hits in `EditorForm.cs`.
- **User-perceived**: many tiles in a GMS2 tileset are reused via "flip/rotate" (to save image space). MER can only copy an existing tile's current flags and cannot flip a plain brick into a mirrored brick — to change a corner you have to find an already-flipped copy in the vanilla map and copy it over.
- **Implementation notes**: add `Flags` read/write to `RoomEdit`'s native tile structure (the existing code can already read; add a setter + `MarkDirty`); add 3 toggle buttons to the native tile state of `RebuildInspector` (horizontal mirror/vertical mirror/90° rotation); add keybindings to `CanvasPanel` (conflicting with the tool keys; suggested `Shift+R`/`Shift+V`/`Shift+H`, or give `V/H/R` after the P0-8 keymap refactor); on write-back use the GMS2 tile flag bits (the combination of bit 30 mirror / bit 29 flip / bit 28 rotate; cf. the reverse mapping at `GameData.cs:203-225`).
- **Effort**: S–M

#### P0-8 Hardcoded keybindings, no settings window, no number keys for tools (the first wall for keyboard users)

- **Lönn convention**: G18/N1/T2 — every keybind is changeable in the Settings window or a config file; tools use `1-9`.
- **MER current state**: keybindings are hardcoded in `ProcessCmdKey` (`EditorForm.cs:3342-3428`) and in the tool buttons' `Keys` parameters (`EditorForm.cs:419-481`); `Help → Shortcuts…` is just a `MessageBox` (`ShowHelp`, `EditorForm.cs:3277-3314`); tool keys are letters (V/H/B/X/T/R/L/C/E/K/S).
- **User-perceived**: people migrating from Lönn/Tiled find their fingers completely lost; worse, the letter keys already conflict with the "transform keys" (P0-1), so P0-1 cannot be done cleanly without redoing the key system.
- **Implementation notes**:
  1. Add `mapedit/src/ntl-mapedit/MapeditKeymap.cs`: `Dictionary<Command, Keys>`, with the default table containing both "letter tool keys" and "digit 1-9 tool keys", reading/writing `Neutraled/editor/keymap.json`.
  2. Change `ProcessCmdKey` to "look up the table → dispatch to a `Command` enum → switch", moving the hardcoded 3342-3428 into `ExecuteCommand()`.
  3. Add `EditorSettingsDialog` (a WinForms grid; double-click a cell to capture a key), containing: tool keys, step (8/1), automatic backup interval, autotile toggle, default chapter.
  4. Menu "Edit → Editor settings…" + "Help → Shortcuts…" both open the shortcuts page of that window.
- **Effort**: M

#### P0-9 The place tool cannot drag to place continuously (one click per cell only)

- **Lönn convention**: P1/P4 — left-click places, and holding allows dragging out multiple / or dragging out a size.
- **MER current state**: `PlaceAt` (`CanvasPanel.cs:1392-1418`) is only called once in `MouseDown`; `MouseMove` has no `Placing` state.
- **User-perceived**: laying out a row of chairs/fences requires N clicks, and each time you must confirm it is not misplaced.
- **Implementation notes**: add a `_placing` state to `CanvasPanel`: with the `Place` tool, left-button down → `PlaceAt` and set the flag; in `OnMouseMove`, if the flag is set and a `GridSize` threshold is crossed → call `PlaceAt` again (dedupe: place only once per cell, tracking the cells already placed in this drag with a `HashSet<(int,int)>`); clear the flag on release. A single click is still a single placement, compatible with current behavior.
- **Effort**: S

#### P0-10 The property panel's "opens on right-click" route is taken over by the battle/dialogue menu

- **Lönn convention**: P3/S9 — right-click = open the properties window of the object under the cursor.
- **MER current state**: right-click first does `Pick`+`SelectOnly` (`CanvasPanel.cs:1171-1180`), then pops up the **battle/dialogue/cutscene** menu (`EditorForm.cs:2753-2819`). Properties appear in the fixed right panel.
- **User-perceived**: right-click does not pop up "what fields does this thing have" but "what mod content do you want to attach to it" — **the mod concept is placed ahead of generic editing actions**. Veteran users adapt; new users will think right-click can only edit battle/dialogue.
- **Implementation notes**: restructure `BuildCanvasContextMenu` (2753-2819): add "Properties…" at the top (selected object → focus the corresponding field in the right panel or open a lightweight properties popup), then "Edit battle/dialogue/cutscene" and "Advanced ▸ Force add"; move "Edit this room's vanilla dialogue" into the room-level group (it does not belong to an entity). Pure menu reordering + focus management; no capability logic changes.
- **Effort**: S
- **Note (2026-11-17, rechecked after parallel task task-1)**: the "right-click acts on the entity under the cursor" part **has been fixed**: `CanvasPanel.cs:1171-1180` passes the hit instance to `ContextRequested` as `hitRight`; `BuildCanvasContextMenu` (`EditorForm.cs:2753-2819`) snapshots with `_canvasMenuTarget` and re-`Resolve`s on every `Opening` (see the comment at `EditorForm.cs:2748-2751`, `2825` `WithMenuTarget`), so a selection change while the menu is open no longer targets the wrong thing. **The remaining problem in this item is "there is no properties entry in the menu"**, so it can be estimated as a pure menu reorder.

#### P0-11 There is no automatic backup rotation (only the first save leaves a .bak)

- **Lönn convention**: N4 — `backups.lua` backs up on a timer according to `backupRate` and rotates according to `maximumFiles`.
- **MER current state**: `EditorDocument.cs:1271-1273`: a `.bak` is written once, only on save, and `if (!File.Exists(bak))` means **a second backup will never be produced**. grep `AutoSave`/`自动保存` gives 0 hits.
- **User-perceived**: once a mistake is made and saved, the `.bak` content is still the old state from before the first save (possibly empty or from a different version), i.e. there is no rescue. And MER is an editor that writes the whole `data.win` package directly, so one bad save is very expensive.
- **Implementation notes**: in `EditorDocument.Save`, change the single `.bak` into rotation to `backup/<filename>.<yyyyMMdd-HHmmss>.bin` + `maximumFiles` pruning (default 20); add a `System.Windows.Forms.Timer` that takes a snapshot whenever "there were changes within N minutes" (corresponding to Lönn's `backupRate`); menu "File → Open backup directory".

### 3.2 P1 — Everyday efficiency

| # | Gap | Lönn basis | Implementation notes (file:line + approach) | Effort |
| --- | --- | --- | --- | --- |
| P1-1 | **No layer locking** (hide only, no lock) | View's layer toggles imply "lock a layer to prevent accidental edits" | grep `Locked` / `锁定` across the whole directory gives 0 hits. Add `IsLocked` to `RoomEdit`'s layer structure; have `CanvasPanel.Pick` / `EraseAt` / rubber-band (`RoomGeometry.cs:48-65`, `CanvasPanel.cs:1327-1372`) skip locked layers; add a lock icon to the left layer list (`EditorForm.cs:600-625` layer list + owner draw like `DrawRoomRow`) | S |
| P1-2 | No "bulk show/hide by type" | View menu Foreground Tiles / Background Tiles / Entities / Triggers / Decals, six toggle groups | Add two checkboxes to the View menu: "all tile layers" and "all instance layers", iterating `room.Layers` to set `IsVisible` in bulk. Change points: `EditorForm.cs:202-337` (menu) + layer list rebuild | S |
| P1-3 | No Recent in the menu | File → Recent | The underlying `RecentStore` already exists (`StartupTarget.cs:9`, recorded at `EditorForm.cs:1325`). Add "Recent ▸" at the top of the File menu (**matching Lönn's default of 8 entries**: `defaults/config/editor.lua` `recentFilesEntryLimit = 8`; stored in `Neutraled/editor/recent.json`); clicking calls `OpenPath` | S |
| P1-4 | No fullscreen | F11 | `EditorForm`: toggle `FormBorderStyle=None` + `WindowState=Maximized`; add `F11` to `ProcessCmdKey` (3342-3428) | S |
| P1-5 | No Ctrl+plus/minus zoom keys | Ctrl+= / Ctrl+- | Add `Ctrl+Oemplus` / `Ctrl+OemMinus` to `ProcessCmdKey` → `_canvas` zoom (the button logic already exists, `EditorForm.cs:419-481`) | S |
| P1-6 | The room list cannot multi-select or drag-reorder | R4 room list | Change `ListBox` (`EditorForm.cs:17`) to `SelectionMode=MultiExtended` to support multi-select + bulk delete/duplicate first; drag reordering changes the **order** of rooms in `data.win` (which affects the default starting room), so the `RoomEdit` write-back path must be checked first — **suggested to defer** | M |
| P1-7 | No thumbnails in the room list | R4 | `DrawRoomRow` is already owner-draw (`EditorForm.cs:557`); add a 32×32 thumbnail column, rendered with `RoomRender.cs` and cached | M |
| P1-8 | The undo stack has no limit and no history list | Edit→Undo/Redo | `EditorDocument.cs:28` `Stack<RoomSnapshot>` grows without bound (a whole-room snapshot every time; big rooms eat memory). Align with Lönn: add a `description` to snapshots (Lönn has it, see §1.12 U2; MER's `UndoLabel` only has the room name, `EditorDocument.cs:672`), add a configurable limit (Lönn's `historyEntryLimit` defaults to false but is configurable), and add a menu "Edit → Undo history…" listing the last N entries | S |
| P1-9 | No operation feedback queue | N6 notification system | Currently only one status-bar line (`EditorForm.cs:1528-1534`). Show a lightweight toast or a 3-second status-bar highlight when saving/generating a mod/exporting finishes; failure details still go through a ToolTip (`EditorForm.cs:4205` already has one) | S |
| P1-10 | Cannot export a room/selection as an image | Map → Save Map Image | `RoomRender` can already draw a room into a bitmap; add "Room → Export room image…" PNG (with toggles for grid/helper objects). Pure reuse of the render path | S |
| P1-11 | The selection set lacks visible feedback | S8 + status bar | Show "N instances / M tiles selected" in the status bar; `Ctrl+Shift+A` clears the selection, added to `ProcessCmdKey` (3360-3394). Changes `EditorForm.cs:1528-1534` | S |
| P1-12 | Main menus/fields lack tooltips | G19 | ToolTip basics exist (`EditorForm.cs:36,83`); attach `ToolTipText` uniformly to the `ToolStripMenuItem`s generated by `BuildMenu` (202-337); attach descriptions to every field of the Inspector (1563-1847) | M |
| P1-13 | No "current brush preview / recently used" | B3 + Lönn's tool panel shows the current material | At the end of the main toolbar (`EditorForm.cs:419-481`) add a 32×32 thumbnail of the current brush + the last 8; `TilePaletteDialog` (440 lines, non-modal) updates it on selection | S |
| P1-14 | "Fit to window" goes by room size, not content | G15 (Lönn's zoom is content-driven) | Change `CanvasPanel.cs:146 FitToView()` to compute from "the bounding box of instances/tiles in the current room's visible layers ∪ the room rect", falling back to the room rect when empty | S |
| P1-15 | The tile eyedropper is hidden behind Alt+left-click | B3 middle-click eyedropper | `CanvasPanel.cs:1121-1195`: make middle-click the eyedropper (`PickTileAsBrush`) **under the tile tools**, and pan under other tools; or keep Alt+left-click and add hint text | S |

### 3.3 P2 — Advanced / polish

| # | Gap | Lönn basis | Implementation notes | Effort |
| --- | --- | --- | --- | --- |
| P2-1 | Property fields are handwritten; adding a field requires editing C# | N3 (`ui/forms/` 15 widget types auto-generated) | Do not go fully data-driven; compromise: extract Inspector controls into an `AddField(...)` factory (`EditorForm.cs:1563-1847` already has `AddReadonly`/`AddHint` prototypes), converge field definitions into a table, paving the way for "generate properties from data.win's object var definitions" later | M |
| P2-2 | No filtering entities by category | View → Trigger Categories | DELTARUNE equivalent: classify by object name prefix/function (battle/dialogue/cutscene/gimmick…), add a category dropdown to the object list (`EditorForm.cs:822` `_objFilter` already has a filter box); color-code the canvas by category | M |
| P2-3 | No dependency checking | Map → Dependencies | The counterpart is the mod's `mods.json` dependencies (`ModsManifestDialog.cs`): check "references another mod's resources without declaring a dependency" and warn on save | M |
| P2-4 | No localization | `ui/lang/en_gb.lang` (11527 B) + hot language reload | MER is entirely hardcoded Chinese. Two steps: first extract UI strings into `Strings.cs` (no behavior change), then consider an en language pack | L |
| P2-5 | Dark theme only | themes light/lighter/dark | `Theme` is already centralized (many `Theme.*` uses in `EditorForm.cs`); extract `Theme.Load(path)` to read json; `docs/THEMES-LANGS.md` already documents themes and can be reused | M |
| P2-6 | No console inside the GUI | Debug → Test Console | Wire the 66 agent-mode commands (`Program.cs`, see `docs/AGENT_PROTOCOL.md`) into a bottom panel; medium value (external agents can already drive it; a GUI console mainly helps on-site debugging) | M |
| P2-7 | No bulk replace by content | — (Lönn does not have it either, but GMS2 scenarios need it badly) | "Room → Batch replace tiles…": specify source/target tile or object, replace across the room or the chapter; pair with P0-4 similar selection before replacing | M |
| P2-8 | Room-level statistics only at the bottom of the Inspector | — | "Instance count/tile count/layer count" already exist (`EditorForm.cs:1842-1844`); can be extended into a "chapter statistics" window (empty rooms, abnormal instance counts, unused layers), which is data QA | M |

---

## 4. Items not worth copying (Celeste concepts with no counterpart under DELTARUNE/GMS2)

This section is the most important judgment of this audit. The requirement was to "align feature completeness with Loenn", but **most Lönn features are built on Celeste's map data structure** (map = an array of rooms placed by world coordinates + tileset metadata + Lua-defined entities/triggers). DELTARUNE is a GameMaker Studio 2 project: rooms are **independent, unrelated resources**, tilesets have no adjacency metadata, and entity behavior lives in GML events. Copying the shape without the data underneath only produces a button that does nothing.

### 4.1 Map view and "room coordinates" (the item most easily misjudged as "missing in MER")

| Item | Celeste / Lönn | DELTARUNE / GMS2 |
| --- | --- | --- |
| Room position | Every Room has `x,y` in one world coordinate system | Rooms are independent resources, **no x/y** |
| Room transitions | Rooms directly adjacent + each with a Player spawn (README L162) | Decided by `room_goto` / transition scripts / events |
| Map view | Draw all rooms on one canvas by coordinate; draggable, zoomable (the placement/selection modes in `tools/room.lua:18-29`, `Alt+arrow keys` 8px movement, `Zoom to Extents`) | No counterpart |
| MER current state | — | Room list + sorting by story order (`ShowHelp` L3277-3314) + thumbnails missing |

**Conclusion**: **do not build a "map canvas"**. Forcing it can only draw a row of thumbnails, not what Lönn has.

**Alternatives (recommended in this order)**:
1. **Room list upgrade** (P1-6/P1-7): thumbnails + multi-select + chapter grouping; this is a workable form of "seeing the whole map".
2. **Room transition graph** (new suggestion, high value): MER can already decompile vanilla event code (`VanillaCode.cs` 1388 lines, `VanillaCodeDialog.cs`, `DumpCode.cs` 513 lines). Scan all rooms' event code for `room_goto(` / `room_goto_next(` targets and build a "room flow graph" (who leads to whom); that is the **information** Lönn's map view actually provides — "where do I come from, where can I go".
3. Chapter overview: visualize "main story order" as a flow bar (the existing sorting logic can be reused).

### 4.2 Stylegrounds (parallax backgrounds)

- **Lönn**: `ui/windows/stylegrounds_window.lua` (27663 B); list order is depth, `Alt+arrow keys` reorders; each layer has texture / scroll x/y / speed / color / alpha / fade.
- **GMS2 counterpart**: the Room's **background layer** — has a sprite, `tile x/y`, `stretch`, `hspeed/vspeed` (auto-scroll), tiling, blend color, visibility. MER already supports most of it: background layer sprite + visible + horizontal/vertical tiling + stretch to fill + background color (`EditorForm.cs:1778-1847` room properties area).
- **Conclusion**: **do not invent a stylegrounds concept** (the GMS2 engine would ignore it). What to do is promote "background layer" to a first-class citizen in MER: a list of multiple background layers (draggable order = depth), a parameter form per layer, and parallax preview on the canvas (offset by `hspeed/vspeed` while scrolling). That is the GMS2 expression of the same thing.

### 4.3 Entities / Triggers / Decals data-driven layer

- **Lönn**: the placement tool has 4 layers: `entities` / `triggers` / `decalsFg` / `decalsBg` (`tools/placement.lua:20-56`); entity/trigger definitions live in `entities.lua` (45268 B) and `triggers.lua` (25865 B), property forms are auto-generated from metadata (`ui/forms/`); triggers have **node lists** (`N` adds a node, S18).
- **GMS2 counterpart**: an "entity" in a room = an object instance; "properties" come from the object's variable definitions, but in DELTARUNE a lot of behavior lives in GML events with no enumerable schema; "trigger" ≈ an object with range checks; "decal" ≈ an instance or tile layer that does not participate in collisions.
- **Conclusion**: **do not build the whole "Lua definitions + auto forms + nodes" stack**. Reasons: (1) there is no reliable schema to auto-generate forms from (extremely high cost, low payoff); (2) introducing a Lua runtime conflicts with MER's pure C# architecture; (3) the user's need is to edit maps, not to build an entity framework.
- **Two things worth absorbing**:
  1. **Tools remember their layer** (T3): MER already has a global `TargetLayer` (`EditorForm.cs:606-610`); remembering it per tool (remember the instance layer when placing instances, the tile layer when painting tiles) is very cheap and noticeably improves the experience.
  2. **"Select, then edit properties"** (P0-5/P0-10): the core of Lönn is not data-driven, but that **you can edit immediately after selecting**. This must be absorbed.

### 4.4 autotiler (autotiling) — the item that needs the most caution

- **Lönn**: `autotiler.lua` (12236 B) relies on Celeste tilesets' **mask metadata**: every tile carries an 8-bit adjacency mask plus center/edge quad information, and `checkMaskFromTilesWithBitmask` emits blocks straight from a lookup table. This is the convention of the Celeste engine / Tiled ecosystem, with the data living in the tileset resource.
- **GMS2 reality**: a tileset is just "one image + a tile size"; a tile has only an id + 3 transform bits, **no adjacency metadata at all**. In vanilla DELTARUNE the grass/water edges are hand-drawn art in complete sets of tiles, and there is no "mask" to look up.
- **Conclusion**: **do not copy the autotiler's data model** (with no data source, a straight copy amounts to an empty implementation). But the **user value** of "place one tile and have its neighbors filled in automatically" must be delivered. The in-house route (corresponding to P0-6):
  1. **Mine rules from the vanilla maps**: data.win contains hundreds of vanilla rooms, and the 8-adjacency relations between tiles are a ready-made labeled sample. Count the frequency of `(tileId, direction) → neighbor tileId` and take the high-frequency combinations as candidate rules. This is where MER is **stronger than Lönn** — the rules are not configured by hand but learned from the game itself.
  2. **Manual rule table**: the user rubber-bands 3×3 / 4×4 patches in `TilePaletteDialog`, marks center/edges, and the rules are stored in `Neutraled/editor/autotile/<tileset>.json`.
  3. **Recompute locally after a stroke**: recompute only the affected cell + its 8-neighborhood, depth limit 2, and switchable at any time.
- **Risks and constraints**: some DELTARUNE tiles use random variants (same id, different visuals), and automatic replacement would break the vanilla look ⇒ rules must be **whitelist-based** (only tiles the user has confirmed take part in autotiling), off by default, and undoable before/after the change (one undo unit per stroke).

### 4.5 Everest / Ahorn plugins and the mod ecosystem

- **Lönn**: README L150 states explicitly "**Ahorn plugins are not supported**"; L166 recommends installing Everest and putting maps in `Mods/<mod>/Maps`; `mods.lua` (17760 B) manages mod loading.
- **MER**: has `api/` + the `.ntlmod` package + `mods.json` + 66 agent commands (`Program.cs`) — the extension point is "a data package + an external process driving it", not "hot-loading Lua inside the editor".
- **Conclusion**: **do not build an editor plugin system** (Lua hot reloading is a privilege of the LÖVE architecture; doing it in WinForms means building your own script host + security boundary, and the payoff is far below the cost). Borrow its "manifest + version compatibility check" idea and build **mod dependency/version validation** (P2-3). Ahorn plugin compatibility is explicitly out of scope (Lönn does not do it either).

### 4.6 Metadata / Dependencies / Save Map Image

| Lönn feature | Data host | DELTARUNE counterpart | Recommendation |
| --- | --- | --- | --- |
| `metadata.lua` (map <meta>: author/version/dependencies/optional mods) | The <meta> element of Celeste map files | No equivalent in data.win; MER has `mods.json` (`ModsManifestDialog.cs`) and room patches (`RoomPatchApply.cs`) | **Do not build a metadata editor**; make the mod manifest solid instead (version/dependencies/compatible chapters) |
| `dependency_window.lua` (dependency scan) | Resources referenced by entity/trigger definitions | MER's resource references live in data.win and in mod overrides | Do "dependency validation" (P2-3), but no separate window |
| `map_image.lua` + `Save Map Image` | Map preview image | None | **Worth doing** (P1-10): export a room/selection as PNG |

### 4.7 Debug menu / Test Console

- **Lönn**: `F5` reloads entities/triggers, `F7` reloads tools, `Ctrl+F5` reloads everything, `Ctrl+Shift+F5` restarts Lönn; `Test Console` can execute Lua (`debug_utils.lua` 6286 B). These are all debugging needs of a **data/script-driven architecture**.
- **MER**: the tools are compiled into C#, so there is nothing to hot-reload; the equivalent is `F5` to re-render (`EditorForm.cs:3395-3426`).
- **Conclusion**: **do not copy the Debug menu or the Lua console**. If anything, build a "command palette" (reusing the command dispatch in `Program.cs`, P2-6) rather than a Lua REPL.

### 4.8 Other things explicitly out of scope

| Item | Reason |
| --- | --- |
| `mapcoder.lua`'s map `.bin` encode/decode / Tiled format compatibility | MER reads and writes data.win directly via UndertaleModLib, so an intermediate format is unnecessary |
| Ahorn map/plugin compatibility | Lönn itself explicitly does not support it (README L150) |
| `mods.lua`'s runtime mod loading | In MER a mod is a game-side concept; the editor does not execute mods |
| Language hot reload (`Debug → Language Files`) | C# UI strings are fixed at compile time; the static language packs in P2-4 are sufficient |
| The room `.bin`-level "99% faithful save" anxiety (Lönn README L158) | MER takes the "write the whole data.win package back" route, so saving only 99% is not a problem (the cost is that a full package write-back is mandatory) |

---

## 5. Suggested roadmap (ordered by dependencies, not by importance)

### Batch 1: Keyboard and transforms (get the editor's "feel" moving first)

Order: **P0-8 (keymap + settings window) → P0-1 (selection transforms) → P0-3 (click-cycling through overlaps) → P0-9 (drag-to-place) → P0-2 (middle-click clone) → P0-10 (context menu reordering)**.

- P0-8 must come first: unless the keymap is abstracted out first, P0-1's Q/E/A/D/L/R/V/H will collide head-on with the existing tool letter keys, and doing it halfway degrades into a makeshift combination-key scheme.
- P0-3 is independent (splitting `Pick`) and can run in parallel.

### Batch 2: The tile workflow (the main battleground of this repository)

Order: **P0-7 (tile flip write-back, S) → P0-6a (manual autotile rule table) → P0-4 (similar selection) → P0-6b (rule mining from vanilla maps)**.

- P0-7 is a prerequisite for P0-6: variants produced by autotiling often need flipping, and without write-back you are missing half the tileset.
- P0-6b depends on P0-4 (you must be able to find tiles of the same kind before you can validate rules) and on P0-6a's rule storage format.

### Batch 3: Reliability and edge-case experience

Order: **P0-11 (backup rotation) → P0-5 (bulk properties on multi-select) → P1-1/2/3/4/5/8/11/14/15 (all S, clearable within a day) → P1-6/7 (room list upgrade)**.

### Acceptance approach

MER already ships self-test infrastructure: `MapeditSelfTest.cs` / `BattleSelfTest.cs` (773 lines) / `NativeTilesSelfTest.cs` (544 lines). Recommendation: **pair every P0 item with a self-test** (run the logic without a GUI), especially P0-1 (transform matrix), P0-3 (hit ordering) and P0-6 (rule matching) — these three are pure logic and are best locked down by self-tests.




---

## Appendix A. Lönn source evidence list (unpacked from Lönn.exe)

Path: `C:\Users\doge_e\AppData\Local\Temp\lonn_src\`. Sizes are given to convey the scale of the evidence.

### A.1 Tool layer (`tools/`)

| File | Size | Key symbols | What it proves |
| --- | --- | --- | --- |
| `tools.lua` | 7208 B | Tool table fields `name/group/image/layer/validLayers/modes`; optional `getMaterials/setMaterial/getLayers/setLayer/getModes/setMode`; `addHotkeyScopes` adds `tools` and `tools.<name>` to the hotkey scope | Tools are "data tables with layer/mode", not hardcoded branches; each tool has its own hotkey scope |
| `tools/placement.lua` | 19582 B | `layer=entities`; `validLayers={entities,triggers,decalsFg,decalsBg}`; `placementResizeKeys` (4 grow/shrink sets); `placementFlipKeys` (itemFlipHorizontal/Vertical) | The placement tool supports 4 data layers; **you can resize/flip from the keyboard both before and after placing** |
| `tools/selection.lua` | 49942 B | Selection transforms, snapping, nodes, similar selection, etc.; the largest tool file in the whole repository | The selection tool is the main interaction battleground (MER's counterpart is `CanvasPanel.cs` + `EditorDocument.cs`) |
| `tools/room.lua` | 18197 B | `tool.name=room`; `manualRoomLogic=true`; `validLayers={}`; `mode=selection`; `modes={placement,selection}` | The room tool has built-in "placement/selection" modes and can place rooms at the map level |
| `tools/brush.lua` / `bucket.lua` / `rectangle.lua` / `line.lua` / `circle.lua` / `ellipse.lua` | 2561 / 6113 / 5306 / 5222 / 5500 / 5550 B | The stroke algorithm for each shape | Shape tools are implemented separately (MER counterparts: `CanvasPanel.cs:746` `BeginTileShape`, `780` `ShapeCells`, `807` `TileLineCells`) |

### A.2 Windows and forms (`ui/`)

| File | Size | What it proves |
| --- | --- | --- |
| `ui/windows/settings.lua` | 22986 B | A complete Settings window (grouped into keybindings/editor/graphics/backup/update) |
| `ui/windows/tools.lua` | 21353 B | Tool panel (vertical strip on the right + preview of the current material) |
| `ui/windows/stylegrounds_window.lua` | 27663 B | A separate Stylegrounds window (list = depth; each layer has texture/scroll/speed/color/alpha/fade) |
| `ui/windows/room_list.lua` / `room_window.lua` | 6713 / 12524 B | Room list + room configuration window |
| `ui/windows/dependency_window.lua` / `metadata.lua` | 14083 / 10620 B | Dependency scanning / map metadata editing |
| `ui/windows/selection_context_window.lua` | 6492 B | Selection context panel |
| `ui/windows/event_notifications.lua` / `ui/notification.lua` | 10423 / 5044 B | Notification queue (counterpart of P1-9) |
| `ui/menubar.lua` / `ui/context_menu.lua` / `ui/tooltip.lua` | 13262 / 4102 / 1902 B | Menu / context menu / tooltip implemented independently as a trio |
| `ui/forms/` (boolean/color/decal_texture/hex_color/integer/keyboard_hotkey/keyboard_modifier/list/mouse_button/nil/nodes/number/path/room_name_unique/spacer/string — 15 field widgets in all) | — | Entity/trigger property forms are **generated from data** |
| `ui/widgets/` (color_picker/lists/dropdown/field_dropdown/grid/collapsable/separator/tabbed_window/simple_docks) | 16323 / 25147 / — | Generic widgets |

### A.3 Core logic (repository root)

| File | Size | Key symbols | Purpose |
| --- | --- | --- | --- |
| `autotiler.lua` | 12236 B | `convertMaskString` / `checkMask` / `checkMaskFromTiles` / `checkMaskFromTilesWithBitmask(tilemask,bitmask,ignoremask,bxor,band)` / `getPaddingOrCenterQuad` / `getMaskQuads` / `getAdjacencyBitmask` / `maskToBitmask` / `maskToIgnoreBitmask` | Celeste tileset 8-adjacency mask lookup (§4.4 explains why it cannot be copied) |
| `backups.lua` | 4947 B | `configs.backups.backupMode/backupRate/maximumFiles`; `createBackup(side,lastChange)`; `cleanupBackups(side)`; `createBackupDevice()` triggers on a timer via `device.deltaTimeAcc >= device.backupRate` | Periodic automatic backups + a retention limit (P0-11) |
| `brushes.lua` | 9108 B | `placeTileRaw` / `placeTile` / `getTile` / `getTilerMeta` / `getValidTiles` / `cleanMaterialPath` / `getMaterialLookup` / `addNeighborIfMissing` / `addMissingNeighbors` / `updateRender` | Material-based tile painting + filling neighbors from 8-adjacency (no counterpart in MER) |
| `selections.lua` | 6634 B | `getSelectionsForItem` / `getSelectionsForRoomInRectangle` / `getContextSelections(room,layer,x,y,selections)` / `orderSelectionsByScore` / `sendContextMenuEvent(selections,bestSelection,room)` | Right-click picks the best hit by "score" (MER returns the first hit directly at `RoomGeometry.cs:48-65`) |
| `entities.lua` / `triggers.lua` / `decals.lua` | 45268 / 25865 / 12561 B | entity/trigger/decal definitions and form metadata | The data-driven entity layer (§4.3 explains why it is not copied) |
| `mods.lua` | 17760 B | mod loading and dependencies | The Everest ecosystem (§4.5) |
| `celeste_render.lua` | 34817 B | Rendering pipeline | Rendering is separated from editing |
| `tiles.lua` / `map_image.lua` / `mapcoder.lua` | 9106 / 2275 / 7248 B | Tile tools / map image export / .bin encode-decode | Image export is worth doing (P1-10) |
| `snapshot_utils.lua` / `history.lua` | 6733 / 1002 B | Snapshots and undo history | Same approach as MER's `EditorDocument.PushUndo` (whole-room snapshot) |
| `room_hotkey_utils.lua` / `placement_utils.lua` / `tool_utils.lua` / `viewport_handler.lua` / `debug_utils.lua` | 1922 / 5547 / 4654 / 4346 / 6286 B | Room hotkeys / placement helpers / tool helpers / viewport / debug | Supporting modules |
| `defaults/config/hotkeys.lua` + `standard_hotkeys.lua` | — | Tool number keys **1=room 2=placement 3=selection 4=brush 5=rectangle 6=bucket 7=line 8=circle 9=ellipse**; room movement in 8 directions ×2 sets (8 tiles / 1px fine); roomResize's 8 keys are all unbound by default | The source of the §1 shortcuts |
| `lang/en_gb.lang` (L219-281) | 11527 B | Menu item text for File/Edit/View/Map/Room/Debug/Help | The source of the §1.9 menu table |

---

## Appendix B. MER evidence index (capability → symbol + line number)

All under `mapedit/src/ntl-mapedit/` (line numbers are a snapshot taken during the audit; see the line-number convention in §0):

### B.1 UI skeleton

| Capability | Location |
| --- | --- |
| Main menu | `EditorForm.cs:202-337` `BuildMenu()` |
| Toolbar (11 tools + undo/redo/save/fit/zoom) | `EditorForm.cs:419-481` `BuildToolbar()` |
| Left panel (4 lists: rooms / layers / objects / tiles + filter box) | `EditorForm.cs:539-625` `BuildLeftPanel()` |
| Right-hand Inspector container | `EditorForm.cs:733-898` `BuildRightPanel()` |
| Status bar | `EditorForm.cs:1134-1178` `BuildStatusBar()`; `SetStatusLine` `EditorForm.cs:1528-1534` |
| Inspector (five states: tiles / native tiles / sprites / multi-select / single-select / nothing selected = room properties) | `EditorForm.cs:1563-1847` `RebuildInspector()` |
| Inspector sections | selected-entity only 1576, tiles 1584, native tiles 1610, multi-select bulk adjust 1659, instance 1689, mod battle 1695, mod story 1717, mod dialogue 1738, room 1778, target layer 1790, background layer 1806, vanilla room read-only 1817, statistics 1839 |
| Shortcut help (MessageBox text) | `EditorForm.cs:3277-3314` `ShowHelp()` |

### B.2 Canvas and tools

| Capability | Location |
| --- | --- |
| Tool enum (11) | `CanvasPanel.cs:9` `enum EditorTool` |
| Mouse-down dispatch | `CanvasPanel.cs:1121` `OnMouseDown` |
| Selection (left-click / marquee / Shift to append) | `CanvasPanel.cs:1197` `StartSelect`; `1224` `ToggleSelection` |
| Hit testing (single pick, delegated to RoomGeometry) | `CanvasPanel.cs:1244` `Pick` → `RoomGeometry.cs:48-65` `PickInstance` |
| Drag-move (snapped by GridSize) | `CanvasPanel.cs:1300-1326` `MoveDrag` (snapping `1307-1308`) |
| Commit on mouse-up | `CanvasPanel.cs:1327-1372` `OnMouseUp` |
| Place | `CanvasPanel.cs:1392-1418` `PlaceAt` |
| Erase | `CanvasPanel.cs:1419` `EraseAt` |
| Pan | `CanvasPanel.cs:1130` `panStart = e.Button == MouseButtons.Middle ...`; `SpaceHeld` `CanvasPanel.cs:43` |
| Zoom / fit | `CanvasPanel.cs:146` `FitToView`; `167` `SetZoom`; `179` `ZoomBy` |
| Tile brush stroke | `CanvasPanel.cs:701` `BeginTilePaint`, `732` `TilePaintDrag`, `673` `CommitTileCells` |
| Shapes (rectangle / circle / ellipse / line) | `CanvasPanel.cs:746` `BeginTileShape`, `780` `ShapeCells`, `807` `TileLineCells`, `816` `CommitTileShape` |
| Bucket fill | `CanvasPanel.cs:831` `BeginTileFill` |
| Tile eyedropper (Alt+left-click) | `CanvasPanel.cs:884` `PickTileAsBrush` |
| Tile selection tool | `CanvasPanel.cs:915` `BeginTileSelect` |
| Canvas context menu + entry availability | `EditorForm.cs:2753-2819` `BuildCanvasContextMenu`; `EditorForm.cs:2845-2862` `ApplyCanvasEntry` |

### B.3 Document model

| Capability | Location |
| --- | --- |
| Undo stack (whole-room snapshot, no limit) | `EditorDocument.cs:28` `Stack<RoomSnapshot> _undo`; `PushUndo` 676; `Undo` 695-702; `Redo` 704; `CanUndo/CanRedo` 670-671; `UndoLabel` 672 |
| Selection sets and deletion | `EditorDocument.cs:178` `TileSelectionCount`, `:339` `NativeSelectionCount`, `642` `DeleteSelectedInstances` |
| Clipboard (instance clone) | `EditorDocument.cs:587` `_clipboard.Add((RoomEdit.Clone(inst), ...))` |
| Save backup (a single .bak, written only once) | `EditorDocument.cs:1271-1273` |
| Recent files (restore at startup only; no Recent in the menu) | `StartupTarget.cs:9` `RecentStore`; `EditorForm.cs:1325` `RecentStore.Record(path)`; `EditorForm.cs:3321` `StartupSettings.ResolveTarget(...)` |

### B.4 Input

| Capability | Location |
| --- | --- |
| Keyboard entry point | `EditorForm.cs:3342-3428` `ProcessCmdKey` |
| Global keys still passed through inside text boxes | `EditorForm.cs:3340-3351` |
| Global editing keys (undo / save / clipboard / room / layer) | `EditorForm.cs:3360-3394` |
| Canvas keys (tool letters / fit / grid / F5 / arrow keys) | `EditorForm.cs:3395-3426`; tool letters `3399-3409`; Nudge `3421-3424` (default ±1, Shift ±8) |
| Space for temporary panning | `EditorForm.cs:3430-3452` `OnKeyDown/OnKeyUp` |

---

## Appendix C. Records of "absent" judgments (grep 0 hits)

Method: grep the keyword under `mapedit/src/ntl-mapedit/` (restricting to a single file when necessary); only a hit count of 0 earns the label "absent". When there are hits, read each context to confirm whether it really is the same-named capability.

| Keyword | Scope | Hits | Conclusion |
| --- | --- | --- | --- |
| `AutoTile\|autotile\|自动瓦片\|自动拼接` | whole directory | **0** | No autotiling / adjacency collapsing (§2.5 B5, P0-6) |
| `SelectAllSimilar\|SelectSimilar\|相似` | whole directory | **0** | No "select all similar objects" (§2.4 S14/S15, P0-4) |
| `AutoSave\|自动保存\|自动备份` | whole directory | **0** | No periodic automatic backup (P0-11); only a single `.bak` on save (`EditorDocument.cs:1271-1273`) |
| `Flip\|Rotate` | `EditorForm.cs` | **0** | No flip/rotate commands in the UI (§2.4 S13/S16, P0-1); the render side has `GameData.cs:203` `FlagsToRotateFlip` |
| `Clone` | `CanvasPanel.cs` | **0** | No clone action on the canvas (P0-2); cloning only happens in the clipboard at `EditorDocument.cs:587` |
| `UndoLimit\|MaxUndo\|撤销上限` | whole directory | **0** | The undo stack has no limit (`EditorDocument.cs:28`) |
| `中键\|Middle` | `CanvasPanel.cs` | 1 (`1130` `panStart`) | The middle button's only use is panning (§2.3 P4, P0-2) |
| `Locked\|锁定` | whole directory | 9 | **None of them is layer locking**: `EditorForm.cs:41/187/2751/2815/3532`, `CanvasPanel.cs:1174`, `MapeditSelfTest.cs:383/416/429` are all "right-click target locking" (which object the menu acts on) ⇒ layer locking is still **absent** (§2.8, P1-1) |
| `GridSize` | `CanvasPanel.cs` | 5 (`37` defines default 8, `267`, `1113` snapping, `1307-1308` drag snapping) | Grid snapping exists, but there is no "Ctrl fine step" (§2.4 S12, P0-1) |

**Reverse check**: every entry marked "present" is backed in the §2 tables by a menu item text or a function name that can be clicked/called to reproduce it — not merely by the existence of a string.


