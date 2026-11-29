# MER localization workflow: from one line spotted in-game to the exact spot in data.win

The shortest path for a translation team. data.win itself is never modified; overrides are written into Neutraled's sidecar,
and take effect through `ntl_set_lang_string` when the mod is exported.

## 1. All you know is "who + where in which room"

Two routes; pick either:

| Starting point | Action |
|---|---|
| You remember the dialogue text | Edit menu → "Search entities by dialogue line (reverse lookup on vanilla dialogue)…" (`Ctrl+Shift+F`), then type a keyword |
| You remember the NPC on screen | Right-click that entity on the canvas → "Edit this entity's vanilla dialogue (text override)…" |

Search results list: chapter / line / object / event / row / **where it appears (including trigger conditions)**.
Where it appears comes in three kinds:

- `12 instances` — this object has static instances placed in 12 rooms in this chapter; double-clicking jumps to the first.
- `dynamic ← obj_room_town_mid · if (scr_sideb_active())` — no static instance on the canvas;
  it is created at runtime by that object (B-side branch, etc.). Double-clicking still jumps to the room that creates it.
- `0 (script-created)` — the index has no recorded creation point (e.g. ch1 lacks an object index table).

## 2. When identical lines look alike in the list, how to tell them apart

The dialogue editor ("Edit vanilla dialogue text") has a **"Room-conditioned"** column: conditions such as `room == 45`
in code are translated to `room_schoollobby`. **Green text = this is the room you have open right now**.

Three toggles help you locate it:

- **This room only**: keeps only rows whose condition is this room, or whose instance is placed in this room.
  Measured on `obj_readable_room1` in `room_debug_loc`: 188 rows → 17 rows.
- **Untranslated only**: keeps only rows that look untranslated (contain Latin letters and no Han/kana/Hangul).
- **Position (where in the room)**: `(276, 96)` is the instance coordinate — just match it against the game screen;
  for dynamic entities this column reads `dynamic ← creator`.

Double-click any row → that instance is selected on the canvas (the properties panel follows). Dynamic entities have no static instance and get a notice instead.

## 2.5 Which conversation a line belongs to (context)

An entity often carries dozens of lines played in order (one story scene, one battle); reading a single line in isolation easily gets the tone wrong.
In the dialogue list:

- **The "Row" column is the line number of this line in the object event code**; sentences of one conversation have consecutive row numbers;
- With any row selected, the **Context** panel at the bottom shows the **two lines before and the four lines after** it in the same conversation, with `▶` marking the line you selected;
- The list is ordered by "entity → event → code line number", so one conversation is one contiguous block; reading top to bottom gives the order you hear in-game.

Example: search for the Chinese keyword `冰淇淋摊` (ice-cream stand) → open `obj_town_mid_sans_w`; the context panel for the first row writes out directly:

```
▶ * 嘿，你这是冰淇淋摊吗？
   * 不，我旁边才是。
   B* 那你是？
   * 冰淇淋sans。
   C* 哈。好吧，我们能不能来点冰淇淋？
```

"B" / "C" are the vanilla page-break markers (corresponding to rows such as `gml_52_0` / `gml_56_0` in the lang keys).

## 2.6 Changing the face (speaker + expression)

DELTARUNE dialogue faces are decided by **two control codes**, which carry across lines:

| Control code | Meaning | Data source |
|---|---|---|
| `\F<character>` | speaker `global.fc` | the `if (global.fc == N)` branch in `obj_face` + the name table in `scr_speaker` |
| `\E<character>` | expression `global.fe` | the sprite / subimage of that branch in `obj_face` |

Character mapping (`obj_writer.gml`): after `\F`, `0`=0, `S`=1, `R`=2, `N`=3, `T`=4, `L`=5, `s`=6, `U`=9, `A`=10, `a`=11, `B`=12, `r`=15, `u`=18, `K`=20, `Q`=21; after `\E`, `0-9`→0-9, `A-Z`→10-35, `a-z`→36-61.

In the dialogue editor: **select a row → "Change face…"** → pick the speaker on the left (the list is the name→fc mapping read from `scr_speaker`, with fc numbers) and the expression on the right (the expressions available for that fc, read from `obj_face`); a live preview of the real face is shown below.
Once confirmed, **`\F<speaker>\E<expression>` is inserted at the start of this row's override text**:

```
\Fs\E2 * 嘿，你这是冰淇淋摊吗？/
```

- **ch1–ch4**: the text already carries `\F/\E`, so the tool strips the old codes before writing new ones; the two sets never fight.
- **ch5**: the speaker is normally driven by the `c_speaker("sans")` / `c_facenext("sans","2")` command stream,
  and `scr_anyface` prepends `\F0 \E~1 \FS` to msg; control codes in the override text come later,
  and **a later occurrence overrides an earlier one**, so it still takes effect.
- "No face" means writing `fc 0` (vanilla `obj_dialoguer` draws a face only when `global.fc != 0`).

Changing a face **does not touch vanilla event code**, only the override text — the same delivery path as changing a translation (sidecar → mod).

## 2.7 Swapping the face image (layer by layer)

A speaker's face is **not a single image**. The same `global.fc` branch in `obj_face` may draw several times,
for example Toriel (fc=4):

```gml
if (global.fc == 4)
{
    draw_sprite_ext(642, 0, x - 7, y + 29, f, f, 0, 16777215, 1);   // body spr_face_tbody
    face = 556;                                                      // face (varies 556–565 with the expression control code)
    draw_sprite_ext(face, face_index, x, y, f, f, 0, 16777215, 1);
}
```

So swapping a face image means first being able to select one layer. The table below sits at the bottom of the "Change face…" dialog:

| Layer | Source | Notes |
|---|---|---|
| Main face | the sprite + frame resolved for the current expression | replacing it = replacing this expression |
| Extra | other `draw_sprite_ext(<number>, …)` calls in the same fc branch | replacing it = replacing only the body/decoration, leaving the face alone |

- Select a row → **"Swap image…"** → pick a PNG: the image is copied to `Neutraled\faces\`,
  and registered in `Neutraled\faces\index.json` (`sprite` + frame number + file name). Layers already swapped show a green "swapped → file name".
- **"Revert this layer"** removes the registration and returns to the vanilla image.
- Granularity: the registration is for the **whole sprite** (all frames swapped together); the engine also supports single frames, and a single-frame entry takes precedence over a whole-sprite entry.
- **How it takes effect: just restart the game, no redeploy needed** — at runtime `api/ntl_face_scan.gml` reads index.json and
  `api/ntl_face_draw.gml` does the table lookup and replacement; `RedirectFaceDraw` in `builder/Injector.cs` has already replaced every
  `draw_sprite_ext(` in `obj_face` with `ntl_face_draw(`.
- The engine's logic for reading this directory also accepts a "deployed data.win": MER collects both forms when parsing layers
  (vanilla `draw_sprite_ext(642, …)` and deployed `ntl_face_draw(642, …)`).

## 3. Should the same word get a consistent translation?

**Overrides are per lang key, not per source text.** Every occurrence has its own key,
`<object>_slash_<event>_gml_<line>_<subline>`, and each is independent — 100 "yes" occurrences in the game are 100 keys
and can get 100 different translations.

The "Same source" column shows how many keys in this chapter's lang table have exactly this source text; it only warns that "this word is used elsewhere"
and does not stop you translating each one separately.

The only real consistency requirement is when the same key is referenced from several places in code: of ch2's 8149 keys, only 133
(1.6%) are like this (typically `obj_shop1` / `obj_savemenu` reusing one line inside a loop).
For those you can only pick one general wording, or modify vanilla code to split the key (which counts as mod behavior).

## 4. Known limitations

- Many **YES / NO / OK buttons in the game UI are images (sprites)**, not in the lang table;
  they cannot be searched or changed — changing them means changing the image.
- In a localized build, `lang_en.json` has been replaced with Chinese text, so **searching for English finds nothing**; use Chinese keywords.
  The original English text lives in the first argument of `stringsetloc("English", "key")` in the object code.
- Text assembled at runtime (built with `string(...)`) has no lang key and cannot be changed by any tool.
