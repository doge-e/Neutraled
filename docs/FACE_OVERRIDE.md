# Vanilla Dialogue Face Replacement (faces/)

Replace the images of vanilla dialogue faces **without repacking data.win**: on game start / chapter entry the game reads
`Neutraled/faces/index.json` and swaps the specified sprites for the PNGs in the same directory.

## Mechanism

1. At deploy time, `RedirectFaceDraw` in `builder/Injector.cs` rewrites every
   `draw_sprite_ext(...)` in `gml_Object_obj_face_*` to `ntl_face_draw(...)` (deploy log: `face draw redirect: 1 event / N call sites`).
2. At runtime `api/ntl_face_scan.gml` (called first by `ntl_live_init`) reads `index.json`,
   `sprite_add`s one PNG per entry, and registers it in `global.ntl_face_swap`.
3. When drawing, `api/ntl_face_draw.gml` looks up `"<sprite name>#<sub>"` first, then `"<sprite name>#-1"`;
   on a hit it draws the replacement image, otherwise it draws as before. `fc == 0` (unnamed / faceless speakers) was never drawn anyway, so it is unaffected.

So: **changing images needs no redeploy** — just edit `index.json` / swap a PNG, then re-enter the chapter (or hot-reload).
But **enabling** this mechanism for the **first time** requires one deploy (`--deploy --chapter chapterN --force`).

## faces/index.json

```json
{
  "version": 1,
  "swaps": [
    { "sprite": "spr_face_t5", "sub": -1, "file": "toriel_happy.png" },
    { "sprite": "spr_face_sans2", "sub": 0, "file": "sans_eye.png" }
  ]
}
```

| Field | Description |
|---|---|
| `sprite` | Sprite name in data.win (see "How to find the name" below) |
| `sub` | `-1` = replace the whole sprite (recommended); `N` = replace only frame N, keeping the other frames vanilla |
| `file` | PNG filename under `Neutraled/faces/` |

Notes:
- Images should ideally be the same size as the originals (most faces are around 48x48; Toriel's `spr_face_t*` are 44x40). A differing size is
  drawn directly using the sprite's origin and may be offset.
- Only affects the **dialogue faces drawn by `obj_face`**. The sprite-icon YES/NO, the faces in menus, and the portraits in battle all use other drawing code.
- The same `sprite` name across chapters ≠ the same id, but matching is **by name**, so a swap works across chapters.

## How to find the name

- **MER**: the tooltip of the "Face" column in the dialogue editor, or the "Change face…" dialog, shows `\F<char>`/`\E<char>`;
  to look up the concrete sprite, see `chapterN`'s `assets.tsv` (a dump artifact) or
  `builder/Program.cs --asset-guard`.
- **Object code**: the Draw event of `obj_face` assigns `face` in branches on `global.fc` (the speaker), e.g. ch2:
  ```
  if (global.fc == 4) { face = 556; if (global.fe == 5) face = 561; ... }
  ```
  556 → `spr_face_t0`, 561 → `spr_face_t5` (Toriel's 5th expression).
- Live reading: in agent mode `eval gml.var_get("obj_face", "face")` shows directly which sprite index is currently being drawn;
  then reverse-look-up the name in assets.tsv.

## Reverting

Delete `faces/index.json` (or empty `swaps`) → re-enter the chapter. When `ntl_face_scan` reads 0 entries it sets
`global.ntl_face_on` to 0 and everything is drawn vanilla.

## Known limitations

- `fc == 0` (speakers without a face) draws no face and is likewise not replaced.
- In ch5 the speaker is decided by the `c_speaker` / `c_facenext` command stream, but it still ends up in `obj_face` + `\F`/`\E`,
  so replacement applies there as well.
- PNGs are loaded by `sprite_add` as single frames, so animation is not supported; if you need animation, swap several different sprites.
