# Mod Settings panel · developer API

Neutraled adds one row, **Mod Settings**, to the game's own "Settings" menu (CONFIG); its position and style match the official entries exactly —
it is **row 6** (`y = yy + 325`), and vanilla "Return to Title" / "Back" shift down to rows 7 and 8 (`yy + 360` / `yy + 395`).
Move the cursor onto it and press `Z` / `Enter` to open it.

What opens is **the game's own secondary menu** (a native submenu page, `global.submenu = 51`):
black box + star-corner border, row height 35, selected-heart sprite (**resolved by name** `spr_heart`: chapter4=`3695` / chapter1=`922`,
see `api/ntl_heart_sprite.gml` for the implementation; indexes are not portable across whole-pack mods ⇒ lint rule 17 forbids bare indexes), a thin scrollbar on the right, and a description line at the bottom — the same drawing scheme as the official secondary menu
(the font is the official menu's `mainbig`, see [MANAGE.md](MANAGE.md) §11.4).
The main list looks like this (title + 5 visible rows + bottom description line):

```
MOD SETTINGS
  Chapter select                  7 chapters
  Loaded mods                     3 mods
  UI language                 < zh >
  Redeploy and restart
  ← your mod entries appear here →
  Close panel              ← auto-scrolls past 5 rows (triangle hint on the right)

 Description line: shows the description of the current row as the cursor moves (also the message line)
```

**Any mod can add its own entries to this list** without modifying Neutraled itself.

## 1. Adding an entry (3 lines of code)

Call it from the mod's own scripts. Scripts live in **`mods/<mod name>/<author>/<chapter>/gml/*.gml`** (note `gml/`, not `scripts/`;
`scripts/` is for lua). **The file name is the script name**, and the one named **`main.gml` is the entry point**: at deploy time it is injected into
`scr_ntl_init`'s list and runs once when the game starts (the other files are just script resources of the same name, waiting to be called).
Write top-level statements directly inside the entry file (old-style script; no need to wrap them in a function):

```gml
ntl_menu_add("mymod.speed", "Speed multiplier", "2x", "mymod_toggle_speed", "Toggle the game speed multiplier with a key");
```

- Argument 1: the **unique id** (a repeat call = an override, so hot-reload never produces two rows)
- Argument 2: the left-hand label text
- Argument 3: the right-hand value text (may be empty `""`)
- Argument 4: the **action script name** (called when the player presses `Z`/`Enter` on this entry); leave empty = display only, no reaction to a press
- Argument 5 (optional): the entry's **description**, drawn on the panel's bottom description line (the official secondary menu's spot)

Argument 4 is a **script name (string)**; Neutraled looks it up with `asset_get_index(name)` ⇒ it must be a **script resource that really exists**,
so every action has to be a **separate .gml file** under the `gml/` directory (file name = action name). You cannot pass a function reference or a lambda.
The action script is called **with no arguments**. An action script is just an ordinary script:

```gml
/// mymod_toggle_speed()
global.mymod_speed = (global.mymod_speed == 1) ? 2 : 1;
ntl_menu_set_value("mymod.speed", string(global.mymod_speed) + "x");
```

## 2. Localized text

Passing `"i18n:<key>"` routes through the i18n table (keys live in your mod's own `files/lang/*.json`); otherwise the text is drawn literally.
All three fields — label, value, description — support this:

```gml
ntl_menu_add("mymod.speed", "i18n:mymod.speed", "i18n:mymod.speed.value", "mymod_toggle_speed", "i18n:mymod.speed.desc");
```

## 3. Full API

| Function | Purpose |
| --- | --- |
| `ntl_menu_add(id, label, value, action, desc)` | add an entry / override the entry with the same id (`desc` optional, drawn on the description line) |
| `ntl_menu_set_value(id, value)` | changes only the right-hand value text (returns 1 = it was found and changed) |
| `ntl_menu_remove(id)` | removes an entry you added |
| `ntl_menu_clear()` | clears every mod-registered entry (Neutraled calls it itself when reloading mods) |
| `ntl_menu_count()` | how many entries are registered (read-only) |
| `ntl_menu_entry(i)` | returns the ds_map of entry i: `id` / `label` / `value` / `action` / `desc` (read-only, returns -1 when out of range) |

## 4. Want to change the game's own row too?

The entry row's **label and value** are drawn by Neutraled itself (`api/ntl_settings_row_draw.gml`, 3 arguments,
injected into `obj_darkcontroller`'s Draw and inserted before the official heart row); the text comes from the i18n keys `set.row` (label)
and `set.value` (value; argument 1 = the number of mods **actually loaded in this product**, read from `Neutraled/mods.json` in the product directory).

**The heart is not drawn by it** — the game's own `draw_sprite(<heart sprite index>, 0, _heartXPos, yy + 160 + coord * 35)` lands exactly on row 6
(that index differs per chapter: chapter4=3695, chapter1=922, so Neutraled's own panel always obtains it by name via `ntl_heart_sprite()`, see lesson 5 in [MANAGE.md §11.4](MANAGE.md)),
and the coordinate formula is reused verbatim (which is also the key to "matching the official menu": row height 35, indent `_xPos`, value column `_selectXPos` all use the official three variables).
Pure ASCII text uses the game's current font (`fnt_main`); only Chinese/Japanese switches to `ntl_font_cjk`.
At deploy time fonts such as `fnt_main` get **missing-glyph completion** (see [MANAGE.md §11.2](MANAGE.md)), so a mod writing text in its own language still renders.

Key handling is likewise taken over in `obj_darkcontroller`'s Step (`api/ntl_settings_row_press.gml`),
injected before the vanilla `if (global.submenucoord[30] == 0)` and already inside the `button1_p() && onebuffer < 0` branch
(at which point the game's key buffers `onebuffer`/`twobuffer` have just been set) ⇒ "one press triggers once" is guaranteed by the game's own buffering,
and the panel page does not swallow the keypress that opened the panel either.

## 5. Case study: the 60 FPS mod's 6 switches

`mods/60fps_layer/badartadventure/<chapter>/` is a **source-level diff layer** (a patch extracted from a whole-pack mod); it originally shipped its own
`MOD SETTINGS` page (`submenu == 50`) — but the `obj_darkcontroller` Draw/Step that host that page were handed back to
Neutraled for its own injection (see "layers may not override objects that Neutraled itself patches" in [PIPELINE.md](PIPELINE.md)), so that page is unreachable.
The migration is simply this document's API:

| File (`gml/`, file name = script name) | Purpose |
| --- | --- |
| `main.gml` | entry point, only calls `fps_ntl_menu_register();` |
| `fps_ntl_menu_register.gml` | six `ntl_menu_add(...)` calls + `ntl_menu_remove(...)` (clears its own old ids first so hot-reload does not duplicate) |
| `fps_ntl_menu_value.gml` | turns switch state into text (off / gradual / full / 2x / 4x …) |
| `fps_ntl_menu_desc.gml` | 6 Chinese description lines |
| `fps_ntl_flag.gml` / `fps_ntl_set_flag.gml` | safe read/write of `global.flag[n]` (a save field may be absent or a string) |
| `fps_ntl_toggle_{ow,bt,debug,gerson,speed,textskip}.gml` | the 6 action scripts; each changes its state and then refreshes the value with `ntl_menu_set_value(id, ...)` |

The 6 registered ids: `fps.ow_stick` / `fps.bt_stick` / `fps.debug` / `fps.gerson` / `fps.speed` / `fps.textskip`.
In the panel they sit after the 4 fixed entries (the main list becomes 4 + 6 = 10 rows and auto-scrolls past 5).

Two lessons:

1. **Refresh the value yourself**: `ntl_menu_set_value` only changes the text; Neutraled will not read your state for you ⇒ read, write, then refresh in the action script.
2. **Text must reach the font's character set**: at deploy time font completion scans string literals in `mods/**/gml/*.gml` (see [MANAGE.md §11.2](MANAGE.md)),
   so Chinese labels/descriptions render; conversely **do not build text at runtime** (e.g. `"Speed " + string(n)`), because the completion scan cannot see it and it renders as empty boxes.

## 6. Troubleshooting

- Log: `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`
  - `[API] panel entry registered: <id>` = registration succeeded
  - `[API] trigger <script name>` = the action was called
  - `[API] script not found <name> (id=…)` = the script name is wrong or the script was not loaded
  - `[Panel] opened (submenu 51, loaded N / installed M mods)` / `[Panel] closed` = entering/leaving the panel
- In the panel, mod entries sit below "Redeploy and restart" and above "Close panel"; in the main list `X` returns to the Settings menu, and in a sub-list `X` returns to the main list.
- Exit codes and "the panel never appears": first check whether all the `enhance:` lines in the deploy log are present (a missing one means that anchor did not match),
  then confirm you are playing **the chapter that was actually deployed**.
