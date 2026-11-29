# Room/map diffs: `roomPatches` and `rooms` in mod.json (authoritative reference)

> Audience: people writing mods, maintainers of the map editor (`ntl-gui.exe mapedit` / MER), and anyone debugging "the room did not change after deployment".
> This document describes the **current implementation** (Neutraled 1.1.0+, builder/RoomPatches.cs); field names are the JSON keys (serialization uses camelCase).

## 1. Why rooms need their own section

The three sections `patch` (whole-script override), `gml/` (functions) and `objects` (object events) cannot touch **ROOM-section resources** —
room width/height, instances, tiles and layers all live in ROOM and are not code entries. Editing the produced data.win directly would also break the "a mod is only a delta" semantics
(and would be overwritten by the next deployment). So when the map editor saves in "edit the original data directly" mode it **does not write data.win**;
instead it writes the "diff relative to the original baseline" as `roomPatches` and new rooms as `rooms`, and the deployer injects them into each target artifact.

Deployment order: **2.7 add rooms (rooms section) → 2.7b room diffs (roomPatches) → 2.8 resource-name guard**.
So within a single deployment, roomPatches can modify a room created just before it (it can be found by name).

## 2. `roomPatches[]`: modifying existing rooms

Each entry locates an existing room in the original rooms by `name`; if it is not found → **a loud warning and the whole entry is skipped** (never silently swallowed).

| Key | Type | Meaning |
|---|---|---|
| `name` | string (required) | Target room name (the name in the original data) |
| `width` / `height` | uint | Room size |
| `speed` | uint | Room speed |
| `persistent` | bool | Persistent room |
| `flags` | int | RoomEntryFlags value (EnableViews/ShowColor/IsGMS2…) |
| `backgroundColor` | long | Room background colour (ARGB value) |
| `drawBackgroundColor` | bool | Whether to draw the background colour |
| `instancesAdd[]` | instances | Instances to add; the deployer assigns `instanceId` when it is omitted or conflicts |
| `instancesModify[]` | instances | Located by `instanceId`; only non-null fields are written |
| `instancesRemove[]` | `{ "instanceId": N }` | Delete instances by ID (**array of objects**, not a bare number array) |
| `tilesSet[]` | `{ layer?, cells:[{x,y,value}] }` | Native tiles written cell by cell; in `value` the low 28 bits are the tileId and the high 4 bits are flags, **0 = erase**; `layer` defaults to the first native tile layer |
| `rename` | string | Room rename (applied last). A duplicate name is refused with a warning; only the name changes, the room index is untouched |
| `removeFromOrder` | bool | Removed from the room order (GeneralInfo.RoomOrder); **the safe way to express "delete a room"**, see §5 |
| `layersAdd[]` | layer spec | Layers to add (optionally with initial content); **when a layer with the same name already exists no new layer is created and the content is merged into the existing layer** (log: `[note] … content merged into the existing layer`) |
| `layersRemove[]` | string[] | Delete layers by name (together with the instances/legacy tiles inside them); a missing layer warns; **the last remaining layer is never deleted** |
| `legacyTilesSet[]` | `{ layer?, tiles[] }` | Replace a whole layer of legacy (LegacyTiles) tiles: clear the layer first, then rebuild it from the list (legacy tiles have no grid index, so a cell-by-cell diff is impossible) |

Instance fields (`instancesAdd` / `instancesModify`):

```json
{ "instanceId": 100005, "object": "obj_mainchara", "x": 200, "y": 160,
  "layer": "Compatibility_Instances_Depth_-20", "scaleX": 1.0, "scaleY": 1.0,
  "rotation": 0.0, "color": 4294967295, "imageIndex": 0, "imageSpeed": 1.0, "nonexistent": false }
```

- `object`: required when adding (the object name); when modifying it can swap the object.
- `layer`: name of the instance layer it lives on; defaults to the first layer.
- `instanceId`: 0 or omitted = assigned by the deployer (current maximum ID + 1, guaranteeing no collision).

Layer spec (shared by `layersAdd[]` and `rooms[].layers[]`):

```json
{ "name": "qa_layer_add", "type": "instances", "depth": -25, "visible": true,
  "tileset": null,
  "instances": [ { "object": "obj_switchAsyncHelper", "x": 10, "y": 20 } ],
  "tiles":     [ { "x": 1, "y": 1, "value": 1 } ],
  "legacyTiles": [ { "sprite": "spr_heartsmall", "x": 5, "y": 5, "width": 53, "height": 52,
                     "sourceX": 0, "sourceY": 0, "scaleX": 1.0, "scaleY": 1.0 } ] }
```

- `type`: `instances` (instance layer) / `tiles` (native tile layer) / `assets` (legacy tile layer). The corresponding fields are used depending on the type.
- `depth`: layer depth (smaller is further front).
- When a `tiles` layer's `tileset` is omitted, a background that "has a Texture and valid GMS2TileWidth/Height" is picked automatically;
  the layer grid's column/row counts are rounded up from the room size and the tile size.
- Legacy tiles use either `sprite` or `background` (GMS2 rooms usually use sprite); `sourceX/sourceY` is the source offset;
  `instanceId` is the legacy tile's own ID (assigned by the deployer when it conflicts or is 0).

## 3. `rooms[]`: adding rooms (optionally with content)

| Key | Type | Meaning |
|---|---|---|
| `name` | string | New room name (a duplicate of the original or another mod is refused) |
| `width` / `height` | uint | Size (default 640×480) |
| `speed` | uint | Speed (default 30) |
| `persistent` | bool | Persistent |
| `flags` | int | RoomEntryFlags value |
| `backgroundColor` | long | Background colour |
| `drawBackgroundColor` | bool | Whether to draw the background colour |
| `views[]` | views | Views to enable (optional) |
| `layers[]` | layer spec | Initial layers/instances/tiles (see §2); empty = an entirely empty room |

A new room's index = **its index in data.Rooms (the ROOM resource table)**, appended at the end ⇒ when the original ch1 has 147 rooms,
the first new room's index is exactly 147. This is the convention that mods like dojo that do "room_goto(147)" rely on.

## 4. Complete example (a minimal deployable mod)

```json
{
  "id": "demo.roompatch",
  "name": "Room patch demo",
  "author": "doge-e",
  "version": "1.0.0",
  "chapters": ["chapter1"],
  "roomPatches": [
    {
      "name": "room_krisroom",
      "width": 328,
      "instancesModify": [ { "instanceId": 100005, "x": 200, "y": 160 } ],
      "layersAdd": [
        { "name": "demo_layer", "type": "instances", "depth": -25,
          "instances": [ { "object": "obj_switchAsyncHelper", "x": 12, "y": 34 } ] }
      ],
      "tilesSet": [ { "layer": "Compatibility_Tiles_Depth_15000", "cells": [ { "x": 0, "y": 0, "value": 0 } ] } ]
    }
  ],
  "rooms": [
    { "name": "demo_new_room", "width": 320, "height": 240, "speed": 30,
      "layers": [ { "name": "Instances", "type": "instances", "depth": 0,
                    "instances": [ { "object": "obj_switchAsyncHelper", "x": 40, "y": 40 } ] } ] }
  ]
}
```

## 5. Rename vs "delete a room": why there is no physical deletion

- **Rename** (`rename`) only changes the name; it leaves the index, the RoomOrder and the compiled bytecode untouched ⇒ structurally safe.
  The risk is only in "referencing by name": identifier references in GML fail loudly at compile time, runtime string references silently give -1
  (the resource-name guard warns). Do not rename engine special rooms (the initialisation/log rooms starting with `ROOM_`).
  **Configuration that references the old name must be updated too**: when the map editor (mer) renames a room it also renames the bound battle/dialogue/story rooms and trigger rooms
  to the new name (the status bar shows "N places synchronised"); if a hand-written mod.json still binds the old name, the runtime cannot match it,
  and the editor's validation also reports "no room <old name> in data.win" and refuses to generate the mod.
- **Physically deleting an original room is not viable**: the room index is the index in the ROOM table; deleting a room in the middle shifts the index of **every** room after it by -1,
  and the original is GM 2023.6 (< 2023.8), so room constants in the bytecode are **bare ints** that neither UTMT nor Neutraled rewrites
  ⇒ the game would silently jump to the wrong room, and the mod convention "new room index = original room count" would break.
- So in the product, "delete a room" is always expressed as `removeFromOrder: true`: **the room resource and its index are kept**,
  and only the entry in `GeneralInfo.RoomOrder` is removed. The door chain `room_goto_next/previous` skips it;
  a static `room_goto(index)` can still enter it (a documented boundary, not a bug).
- The order of `room_goto_next` comes from RoomOrder; `--probe-object <data.win> rooms` shows the number of RoomOrder entries and their order before and after deployment
  (after removal there is one entry fewer, and the room can still be found in data.Rooms).

## 6. Ordering and conflicts

- Within one mod: the `roomPatches` array is applied in order; `rename` runs **last** within a single patch entry.
- Multiple mods: applied in scan order (the order after topological sorting of dependencies / load_after / load_before).
  ⚠ If mod A renames a room and mod B patches it by the old name ⇒ B cannot find the target, warns and skips; make the depended-on renaming mod load first
  (`load_before`), or write the new name directly.
- Merging layers with the same name: when `layersAdd` meets an existing layer name it does not create a layer and merges the content into the existing layer (instances/tiles/legacy tiles are appended separately).

## 7. Verification checklist (must run after changing a mod)

```powershell
# 1) deploy (real game directory; first make sure the cache/signature will not skip it)
ntl-gui.exe --deploy --chapter chapter1 --no-root --force

# 2) check room order / entry count (removals and added rooms both show up here)
ntl-gui.exe --probe-object "<game root>\chapter1_windows\data.win" rooms

# 3) check a single room: size/layers/instances/tiles; with instId, prints that instance's fields
ntl-gui.exe mapedit room-probe "<game root>\chapter1_windows\data.win" room_krisroom
ntl-gui.exe mapedit room-probe "<game root>\chapter1_windows\data.win" room_krisroom 100005
```

The post-deployment self-check re-parses the artifact and checks bootstrap injection, controller events, API script counts, JSON parseability and so on;
room-related checks currently rely on the two probes above plus entering the room in the real game.

## 8. Boundaries (stated honestly)

- A new room only expresses "room header + views + layers/instances/tiles"; **room creation code (CreationCodeId) is not copied from a template**,
  so new rooms have no creation code by default.
- Layer order (`RearrangeLayers`) is re-sorted by depth; for equal depths the deployer decides the resulting relative order.
- Whole-layer legacy tile replacement is a "full rebuild": there is no per-cell diff, so the patch for a large room grows noticeably.
- Renaming or removing engine special rooms (`ROOM_INITIALIZE` etc.) breaks the game flow; the editor side already has a second confirmation.
- A single mod's patches cannot express "delete and add a room with the same name at once" — rename it first, then add a new room.
