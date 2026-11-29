# Neutraled API Reference

> Auto-generated on 2026-10-03 10:38 (extracted from the comment blocks in api/*.gml)
> 369 scripts in total, of which 365 are documented

---

## Other (115)

### `ntl_api_version_check(modApiVersion)`

Checks whether the API version declared by the mod is compatible

mod.json may declare "api_version": "1.0" — warns if the major version does not match

### `ntl_apply_lang_overrides()`

Writes the override table into global.lang_map (must be called after loading of the languages has finished)

### `ntl_autoskip()`

Top level: automatically skip the chapter selector according to the config and go straight into the target chapter

### `ntl_box()`

Placeholder object constructor (legacy compatibility; the core does not depend on struct)

### `ntl_call_host`

Legacy script (one script resource of the same name per function)

### `ntl_call_ns(name, args)`

Resolves dependency calls in the form "ns.func"

Returns a ds_map { found: 0/1, value: result } (found=0 means it is not a namespace call)

### `ntl_cfg_row(k)`

Sets "whether this should be drawn" for item k of the CONFIG page (returns 1/0 and writes draw_set_alpha).

Rows outside the window must be **fully transparent**: item 0 lands on yy+115 and would overlap the "CONFIG" title,
```gml
Item 7 (Back) is drawn at yy+395 when the window has not scrolled (beyond the vanilla frame bottom of yy+410).
```
Must be called before drawing each item (including the value column), otherwise "ghost rows" show up while scrolling.
⚠ Gotcha: this originally omitted `var _k = argument[0];` ⇒ a straight Code Error at runtime
"Variable obj_darkcontroller._k not set before reading it" (on real hardware, nat-13 crashed on the CONFIG page on its very first run).

### `ntl_cfg_scroll()`

Sets the current row-window start of the (CONFIG) page (0 or 1).

Vanilla 7 items + our "Mod Settings" = 8 items; the visible window is 7 rows (y = yy+150 … yy+360, row height 35).
★ The user explicitly asked: "do not stretch the settings window, a scrollbar is fine to fit more content" ⇒
```gml
The menu frame returns to the vanilla height (langopt([90,410,420],[85,412,422])), and the extra row is accommodated by scrolling:
when the cursor is on item 8 (Back) the window shifts down one row, and item 1 (Master Volume) gives way.
```

### `ntl_cfg_scrollbar_draw(xx, yy)`

The scrollbar on the right side of the CONFIG page (8 items / 7 visible rows).

The official submenu has no scrollbar; the user asked to "not stretch the window, use a scrollbar to fit more content".
Track = the visible row range (yy+150 … yy+384); thumb length/position are computed from visible ÷ total and the window start.
Always drawn (not "appears only after scrolling"): so the player can tell at a glance that there is more below (item 8, Back).

### `ntl_chg_watch()`

game_change watchdog: on a silent chapter-switch failure, retry in escalating steps

Background (user-tested 2026-09-30): after returning from the in-chapter menu "Return to Chapter Select" to the hub, 30 consecutive
Enter presses failed to switch away — every time the log showed ntl_goto_chapter -> /chapterN_windows, but the process
never changed even once. game_change has no return value, and on failure it **neither throws nor reports an error**, so the caller always assumes
it succeeded (this is what "silent failure" means).
Approach: before calling game_change, the caller records the scene (a string of ntl_chg_* globals, including working_directory /
program_directory / target directory / arguments / ordinal / chapter type); this function is called every frame by events/Step_1.gml
(it runs in any process). If this process is still running after ≥90 frames = that game_change did not take effect,
so it retries in escalating steps, writing a log with the runtime scene at each level; if all of them fail it shows a visible hint and stops.
```gml
Ladder: ① the official entry obj_CHAPTER_SELECT.launch_game(chapter number) (official chapters only; activate the instance first if it was deactivated)
```
② try the alternative prefixes "/", "" (relative to the current directory), and "/../" once each (the directory prefix of game_change differs per process)
③ if none works: toast "Chapter launch failed" + log, clear pending and stop retrying
Double-launch prevention: ① globals are process-level — if the switch really happened, the new process has no ntl_chg_pending at all;
② before each retry compare working_directory / program_directory; if they changed, the context has already switched;
③ each level is tried only once, at most one level every 90 frames (two game_change calls are never issued in the same frame); ④ clear the flags after failure.

### `ntl_config_load()`

Loads Neutraled/config.json into global.ntl_cfg

Config keys (all optional):
auto_skip_selector : automatically skip the chapter selector and go straight into auto_chapter
auto_chapter       : the ordinal of the chapter to enter automatically (1-7 official; mod chapters use auto_chapter_id)
auto_chapter_id    : specify the chapter id directly (e.g. timeline:4:mod:alt)
auto_skip_delay    : number of frames to wait before skipping (default 90)
auto_skip_intro    : try to skip the opening cutscene inside a chapter (experimental)
debug_live         : enable the live script debug log
skip_legend / skip_logo / intro_delay / lang
```gml
★ 2026-09-27: for the candidate paths see ntl_config_paths() (save area + game root; the root product is shadowed by the GM file sandbox).
```
Rule: **read both places**; the later read (the game-root copy) overrides the earlier read (the save-area copy); after reading, mirror the game-root copy's text
back into the save area ⇒ a language changed inside a chapter / a config changed from the CLI reaches the chapter selector on the next launch.

### `ntl_config_paths()`

Array of candidate paths for Neutraled/config.json (save area first, game root last)

★ Why there are two paths (proven by an on-device probe on 2026-09-27; do not change back to a single path):
· Chapter products (chapterN_windows/data.win) read and write the game root <program_directory>Neutraled/config.json;
· the root product (the game's own launcher data.win) carries the GameMaker file sandbox:
writing the bundle path → actually lands in the save area <game_save_id>Neutraled/config.json;
reading the bundle path → it is shadowed by the file of the same name in the save area whenever one exists (per-file shadowing:
within the same launch, reading Neutraled/mods/ still hits the real bundle, because the save area has no mods directory).
Measured: during the root stage program_directory is clearly the game root, yet reading config.json returns the save-area copy's content.
⇒ the read paths of the two stages differ by nature, so: **read both** (the latter = game root takes priority), **write both**.

### `ntl_config_read_text(path)`

Reads the text back verbatim (returns "" if the file does not exist or the read fails)

### `ntl_config_set_lang(code)`

Writes the language code back into Neutraled/config.json (preserving the other fields)

Plain-text-level replacement: there is no JSON serialization in the game, so hand-writing is the most reliable. Returns 1 on success / 0 on failure.
★ 2026-09-27: write both copies (save area + game root; see the sandbox notes in ntl_config_paths.gml).
Read the original text and take the "last candidate that exists" (= game root priority), then write the same text back to all candidates so the two converge.
★ 2026-09-29 fixed "duplicate lang key": the criterion changed from "the text did not change after replacement" to an explicit _found — when the language code to write
equals the current value in the file, the old criterion wrongly concluded "no lang field" and took the append branch, writing a second lang key;
reading duplicate keys with System.Text.Json in the builder throws "An item with the same key has already been added.
Key: lang", so --plugin-hooks / --lang-coverage / --plugin-list and the rest all crashed.
The same place also opportunistically heals a legacy second lang key (deleting the whole pair, including its separating comma), so the written file always has exactly one.

### `ntl_config_write_text(path, txt)`

Writes text and verifies it by reading back; returns 1 on success / 0 on failure

Note: the root product is affected by the GameMaker sandbox, so writing the bundle path lands in the save area (see ntl_config_paths.gml).

### `ntl_draw_mods()`

Broadcasts on_draw (mods draw their own things on the GUI layer)

### `ntl_dsmap_keys(map)`

Gets the key array of a ds_map; an empty map / invalid map always returns an empty array []

```gml
★ Hard on-device pitfall (localized 2026-09-26): in GameMaker 2023.6, ds_map_keys_to_array(empty map) returns undefined
(not an empty array), then array_length(undefined) is also undefined, so
`array_length(_keys) - N` crashes the whole session with "DoSub :2: undefined value"
```
(on-device scene: root process obj_init_pc Create → ntl_hook_init, a Code Error right at startup).
Always use this function when keys are needed; do not call ds_map_keys_to_array directly.

### `ntl_e_env_get`

Legacy script (one script resource of the same name per function)

### `ntl_e_env_set`

Legacy script (one script resource of the same name per function)

### `ntl_e_new_env`

Legacy script (one script resource of the same name per function)

### `ntl_emit(event_name, args_array)`

Broadcasts an event to all subscribers (the handler is called with args as its single parameter)

### `ntl_ev`

Legacy script (one script resource of the same name per function)

### `ntl_ex`

Legacy script (one script resource of the same name per function)

### `ntl_ext_launch(chapterMap)`

Launches an "external engine chapter" (projects such as Kristal)

Background: Kristal is a LÖVE project (main.lua + conf.lua + data/) and has **no GameMaker data.win**,
so it cannot be loaded in this runtime. Rather than porting the engine, better to let the user play it on its own engine:
plugin loading, save progress, and completion checks are all native Kristal behavior; none of it needs imitating.

★ Measured: this runtime has **no built-in function for launching a process** (execute_program / execute_shell /
os_start_process / url_open do not exist at all in the data.win string pool), so GML itself cannot start a program.
The approach became: **write a launch request file, then quit the game**; the outside launcher (GUI / --watch-external)
starts Kristal when it sees the request.
Returns 1 = the request has been written (the caller must return immediately and must not do any further chapter switching)

### `ntl_font_big()`

The "official menu size" font our interface uses (mainbig, EmSize 24).

Why not use ntl_font_cjk: that is a bundled font pack (EmSize 12), only half the size of the official menu size
⇒ user feedback: "the mod settings and its submenu fonts are too small". At deploy time FontMerge has already merged
CJK glyphs into fnt_mainbig/fnt_main, so drawing Chinese with the game's own font already gives the official size.
```gml
Use asset_get_index(name) rather than a hardcoded index: the main font index changes with the game language (in a Japanese context
```
font_map's mainbig becomes fnt_ja_mainbig, and that font has no glyphs merged for us), so looking it up by name is the only stable way.

### `ntl_font_main()`

The game's body/description line font size (main, EmSize 12; CJK glyphs already merged at deploy time).

The description line at the bottom of submenus uses it: the official line is small text anyway, and mainbig would exceed the menu frame width
(the description text contains long sentences like "this product actually loaded 0 (47 are installed on disk).").

### `ntl_get_lang_string(key)`

Reads the effective text (overrides first, then lang_map)

### `ntl_goto_chapter(chapter)`

Switches chapters directly

```gml
[Moved] The official selector's launch_game is internally just game_change(dir, "-game data.win" + params),
```
here we instead take dir from **our own chapter table** (chapters.json → global.ntl_ch) and no longer depend on obj_CHAPTER_SELECT.
This way chapter selection is entirely under Neutraled's control (the official object no longer listens for Enter, which is what lets external chapters stay resident and reply instantly).
Returns 1 on success / 0 on failure (falls back to the official object when it is not in the table).

### `ntl_has_focus()`

Whether the game window is in the foreground (the master gate for all our keyboard_check_direct key reads)

```gml
Background: DELTARUNE may call keyboard_clear_all() every frame, so all our input uses keyboard_check_direct
```
(hardware state, which cannot be cleared by the GM state machine); but hardware state **does not distinguish windows** — while the game is in the background, the player typing in another window
is also read in by us (user-tested: the console wrote input from outside the game into it).
```gml
Decision order: os_is_paused() (the game's own obj_time uses it to detect "switched out") → window_has_focus() (only in newer runtimes)
```
→ if both are unavailable, return 1 (keep the old behavior; never break normal input).
Evaluated only once per frame (cached in global.ntl_focus_now / ntl_focus_frame), and logs one line when the state flips, for evidence gathering.

### `ntl_heart_sprite()`

The sprite index of that "selected heart" in the official submenu.

★ Why it must be looked up by name and not hardcoded: **the sprite index is different in every chapter** —
chapter4 = 3695, chapter1 = 922 (for the comparison table see docs/MANAGE.md §11.4).
The version that hardcoded 3695 threw this on real hardware in chapter1 (2026-09-27, user-reported):
ERROR in action number 1 of Draw Event for object obj_darkcontroller:
Trying to draw non-existing sprite.
at gml_Script_ntl_modmenu_page_draw
Existing precedent for the same class of pitfall: ntl_font_big.gml / ntl_font_main.gml also look up fonts by name
(the main font index changes with the language; in a Japanese context mainbig becomes fnt_ja_mainbig).
Returns -1 = none found (the caller must be able to keep drawing without consuming a sprite).

### `ntl_hook(event_name, handler_script)`

Subscribes to an event (handler is a script resource index or a function)

Returns the subscription sequence number (returns -1 on failure)

### `ntl_hotreload_check()`

Detects the reload.flag written by the IDE and triggers a hot reload of live scripts

Lets a developer edit a script in the IDE → save → it takes effect in-game immediately (no game restart needed)

### `ntl_is_ascii(s)`

Returns 1 if it is all ASCII (decides whether to switch to the CJK font: for pure ASCII, using the game's own font is what fits in)

### `ntl_is_root()`

Is the current process the root process of the "top-level chapter select"?

Criteria (ordered by reliability):
① the target == "root" in the product manifest <working_directory>Neutraled/scope.json written at deploy time
(the builder writes it in the same directory when writing mods.json; this is the only source that does not rely on "guessing")
② after normalization working_directory == program_directory ⇒ this process is running the game-root product
⚠ The old criterion "working_directory does not contain the substring chapter" had two holes (2026-09-26 audit):
a) the install path itself contains "chapter" (e.g. E:\games\chapter_test\DELTARUNE) → root is judged to be a chapter process
(the selector UI is not drawn at all and autoskip does not run);
b) the product directory name does not contain "chapter" (standalone chapters/timelines, such as ntl_timeline_4_test_timelineforest_forest)
→ a chapter process is judged to be root → ntl_autoskip **bounces the player to the official chapter** (ntl_autoskip.gml:54-59).
So the path is only a secondary criterion, and the criterion became "equals program_directory" rather than a substring.

### `ntl_kb_guard_check(key)`

Console guard for keyboard_check

### `ntl_kb_guard_direct(key)`

Console guard for keyboard_check_direct

### `ntl_kb_guard_pressed(key)`

Console guard for keyboard_check_pressed

### `ntl_kb_guard_released(key)`

Console guard for keyboard_check_released

### `ntl_kb_guard_string()`

Returns an empty string while the console is open

### `ntl_kb_scan()`

Scans key by key the characters newly entered this frame (returns a string)

⚠️ Key point: DELTARUNE may call keyboard_clear_all every frame, which clears the GM key state,
so always use **keyboard_check_direct** (reads hardware state directly; it cannot be cleared).
To get "pressed once" semantics, global.ntl_kb_prev records the previous frame's state.

### `ntl_key_fire(key[, firstDelayUs, repeatUs])`

"Should this fire once this frame" (built-in press edge + auto-repeat while held)

```gml
Why not use keyboard_check_pressed: DELTARUNE's keyboard_clear_all() every frame clears the GM key state,
```
whose measured symptom is "pressed but nothing happened" (user feedback: Backspace in the console often did not delete a character).
Why not use bare keyboard_check_direct: it is hardware state and **is equally true when the game is not in the foreground** —
```gml
the player typing in another window gets read in (user-tested). So everything goes through the ntl_has_focus() gate.
```
Parameters: firstDelayUs = how long it is held before repeating starts (microseconds; 0 = fire only once on the press edge)
repeatUs     = repeat interval (microseconds; <= 0 = no repeat)
Returns: 0 or 1 (number of triggers this frame)

### `ntl_key_reset()`

**Aligns ntl_key_fire's key state to the current physical state**

Use: call it after switching the console, after the window regains the foreground, or after a panel action finishes, so that "keys already held at that moment" are not treated as a new press.
```gml
★ Do not just ds_map_clear(): after clearing, "keys still held right now" are treated as a new press again the next frame —
```
Actually hit this: pressing Z once in the panel to switch language, because Z was still held, then triggered once every frame ⇒ a single keypress cycled through all 6 languages.
The correct approach is to write each tracked key as "current physical state + timer reset to zero": no trigger while held, and a fresh press after release triggers as usual.

### `ntl_keynorm(s)`

Normalization for matching: lowercase, keep only a-z0-9 ("Deltarune 60 FPS" → "deltarune60fps")

Use: match mods/ directory names (ForestPatch, TimelineForest, deltarune_60_fps)
against the Name/Id fields in the product's mods.json ("Forest Patch", "test.timelineforest", "Deltarune 60 FPS") —
differences in spaces, underscores, hyphens, dots, and case are all smoothed out. Non-ASCII (Chinese directory names) is discarded and will not mismatched.

### `ntl_kr_flag_key(args)`

Extracts the flag key from the argument table

Skips table arguments (the self of a method call or a config object) and returns the first string or number

### `ntl_kr_flag_value(args)`

Extracts the flag value from the argument table (the last non-table argument)

### `ntl_log(tag, msg)`

Writes the runtime log (relative path; the sandbox redirects it to %LOCALAPPDATA%\DELTARUNE\)

### `ntl_menu_add(id, label, value, action, desc, owner)`

Adds an entry to the Mod Settings panel's main list (mod developer API)

label/value take display text, or "i18n:key name" to go through the i18n table; action is a script name (called when the player presses Z/Enter), an empty string = display only.
owner (optional, 6th parameter) = which mod this toggle belongs to (e.g. "60fps_layer") —
the panel collects these entries under the group heading "── <owner> ──" and indents them one level,
so the player can tell at a glance which toggles belong to a mod and to which mod (user request).
Entries without owner go into the generic group "Mod Options".
Calling again with the same id = overwrite (hot reload does not produce two rows). Example:
```gml
ntl_menu_add("mymod.speed", "i18n:mymod.speed", "2x", "mymod_toggle_speed", "i18n:mymod.d_speed", "mymod");
```

### `ntl_menu_clear()`

Clears all mod-registered entries (used when a mod reloads)

### `ntl_menu_count()`

How many mod-registered panel entries there currently are

### `ntl_menu_entry(i)`

Gets the ds_map of the i-th mod panel entry (returns -1 when out of range); used internally by the panel

### `ntl_menu_remove(id)`

Removes a panel entry you added yourself (1 = removed, 0 = was not there)

### `ntl_menu_run(i)`

Triggers the action of the i-th mod panel entry (panel-internal; 1 = actually called)

### `ntl_menu_run_script(name)`

Runs a panel entry's action by script name (the internal implementation of the mod API ntl_menu_add)

Returns 1 = ran successfully; 0 = script not found (the panel shows a "read-only" hint and never fails silently).
```gml
Difference from ntl_menu_run(index): indices drift once group headings are inserted, so the panel calls by script name.
```

### `ntl_menu_set_value(id, value)`

Changes the value text on the right side of your own entry (1 = changed)

### `ntl_menu_text(s)`

Panel text resolution: "i18n:key name" goes through the i18n table, otherwise returned as-is

### `ntl_modmenu_close()`

Closes the panel: returns to the game's settings menu page (submenu 30)

### `ntl_modmenu_count()`

How many rows the current view has (= the length of ntl_modmenu_rows(), always consistent with ntl_modmenu_row)

### `ntl_modmenu_deploy()`

Writes a redeploy request, then quits the game and hands over to the watcher process

This runtime has **no built-in function for launching a process** (execute_program / execute_shell / os_start_process / url_open
```gml
do not exist at all in the data.win string pool), so the only option is "write a request file + game_end()", consumed by builder --watch-external.
```
★ Write ASCII only: GM's file_text_write_string writes to disk as GBK, so Chinese would become mojibake.

### `ntl_modmenu_find_action(act)`

Row number of the first row in the current view with action == act (returns 0 when not found)

Use: when returning from the language list to the main list it must stop on the "interface language" row, but the index cannot be hardcoded —
the main list now inserts mod group headings, so indices drift.

### `ntl_modmenu_goto(idx)`

Panel chapter view: enter the chapter corresponding to global.ntl_ch[idx]

### `ntl_modmenu_lang_cycle([step])`

Switches to the previous/next available language (←→ quick switch; step omitted = +1)

### `ntl_modmenu_lang_set(code)`

Switches the interface language to the given code (used by both the language list and the ←→ quick switch)

### `ntl_modmenu_loaded()`

The list of mods **actually loaded** by this product (array, elements = struct: Id/Name/Version)

Source: <working_directory>Neutraled/mods.json, written by the builder into the **product directory** on every deploy
★ 2026-10-02 (user feedback "shows 0 mods loaded") real root cause: the builder then wrote mods.json with the **default encoder**,
so mod names containing Chinese such as "冰封帷幕" and "汉化组" were written as \uXXXX escapes, and **GameMaker's json_parse cannot swallow \uXXXX**
(old pitfall 15, already measured with chapters.json) ⇒ json_parse throws ⇒ this function returns an empty array ⇒ the panel always shows "0 loaded".
Fixed on the builder side (Program.cs:2432 now uses Paths.Json); the dual-form read + escape-count diagnostic are kept here as a fallback.
Note: it is **not** "a top-level array cannot be read as an array" — the top-level array form itself is fine, see the ntl_json_diag control group.
When unreadable (old product / external chapter exe) it returns an empty array, and the caller falls back to showing the "installed" count.
```gml
Cache: global.ntl_modmenu_loaded_cache (cleared and re-read by ntl_modmenu_open() when the panel opens).
```

### `ntl_modmenu_loaded_count()`

The number of mods **loaded** by this product.

Returns -1 = this product has no Neutraled/mods.json (old product / external chapter exe) ⇒ the caller falls back to showing the "installed" count.
```gml
It may be called by the entry row every frame, hence the cache (cleared and re-read by ntl_modmenu_open() when the panel opens).
★ 2026-10-02 (user feedback "shows 0 mods loaded"): the old implementation = array_length(loaded()) whenever file_exists,
```
which is always 0 when the manifest cannot be parsed (on-device measurement: the file existed, 11 entries, yet the panel reported 0).
Now: when the manifest cannot be parsed it falls back to the number of occurrences of "Id" in the raw text; only **a missing file** returns -1.

### `ntl_modmenu_modcount()`

Number of installed mods (for the right column of row 6 in the settings menu)

Called every frame, so it caches once; refreshed when the panel opens (see ntl_modmenu_open.gml).

### `ntl_modmenu_modinfo(dirname)`

Maps a mods/ directory name to the "loaded list of this product": returns [loaded (0/1), display name, version]

```gml
Data source: ntl_modmenu_loaded() (<working_directory>Neutraled/mods.json, written at deploy time).
```
Matching rules in ntl_keynorm (insensitive to case/spaces/underscores/dots; Id is additionally compared segment by segment on ".",
e.g. the directory dojo hits the 2nd segment of the Id "converted.dojo.xanzo1").
Results are cached in global.ntl_modmenu_modinfo_cache (cleared when the panel opens / on every keypress);
when the manifest is unreadable (old product, external exe) it always returns "not loaded" and never guesses.

### `ntl_modmenu_mods()`

Scans the mod directories under Neutraled/mods/ (for panel display)

Returns a sorted string array; returns an empty array if the scan fails (the panel shows "no mods installed").

### `ntl_modmenu_move(coord, dir)`

Cursor movement: skips group headings, wraps at both ends

dir > 0 goes down, dir < 0 goes up. If nothing on the whole screen is selectable (theoretically impossible) it returns as-is and never loops forever.

### `ntl_modmenu_open()`

Opens the Mod Settings panel: switches into the game's own submenu id 51

★ The panel is not a self-drawn overlay but a page inside the game's submenu system
(reference implementation: submenu 50 "MOD SETTINGS" of mods/deltarune_60_fps):
```gml
Drawing = ntl_modmenu_page_draw(xx, yy) injected into obj_darkcontroller's Draw
Input = ntl_modmenu_page_step() injected into obj_darkcontroller's Step
```
⇒ coordinates, font (mainbig), heart, scrollbar, and key buffers all reuse the game's own set.
submenu id choice: vanilla occupies 1-7 / 10-14 / 20-22 / 30-36, 60fps occupies 50 ⇒ we take 51.

### `ntl_modmenu_page_draw(xx, yy)`

Drawing of the Mod Settings page (submenu 51): written after the game's own submenu

Reference implementation: the submenu 50 "MOD SETTINGS" page of mods/deltarune_60_fps (BadArtAdventure) —
row height 35, label column _xPos, value column _selectXPos, selection uses the official heart sprite (name-resolved, y = yy+160+row*35),
5 visible rows, a divider at yy+330, and a description line at yy+340.
★ Differences from the reference implementation:
- the font is the game's own mainbig (EmSize 24, CJK glyphs already merged at deploy time); ntl_font_cjk (only half the size) is no longer switched to;
- the description line uses the game body font main (EmSize 12);
- the scroll hint became a **real scrollbar** (the reference page only has the two up/down triangles);
- official assets are not stretched: the menu frame stays at the vanilla height (we do not draw the frame; the official Draw draws it).
★ Fix record (problem: long text was not handled in mod settings, so settings options could not be told apart by which mod they belonged to):
- the label/value columns both have a column width; anything too wide is truncated by ntl_text_fit + "..." (previously a bare draw_text, which ran straight into the next column
and even punched through the panel's right border — the chapter-view/mod-view screenshots are hard evidence);
- group heading rows (kind 1) are drawn in gray with no value; mod entries (kind 2) are indented one level;
- "current / total" is drawn in the top-right corner; for the truncated row the **full name is echoed to the description line** (truncation loses no information);
```gml
- the description line goes through ntl_text_fit_lines(..., 470, 3), so even the longest description is not drawn outside the menu frame.
```
Injected into obj_darkcontroller's Draw by the builder (builder/Injector.cs).
★ The drawing state (font/color/alignment/alpha/texture filtering) must be fully saved and restored, otherwise it corrupts the screens that follow.

### `ntl_modmenu_page_step()`

Input of the Mod Settings page (submenu 51): written after the game's own submenu

Injected into obj_darkcontroller's Step by the builder (inside the menuno==5 block, at the same level as submenu==34, runs every frame).
Key bindings match the game: ↑↓ move the cursor (movenoise + wrap), Z/Enter confirms (button1_p + onebuffer<0),
X goes back (button2_p + twobuffer<0, back to the settings menu); the language row additionally supports ←→ quick switch
(the official submenu 36's frame selection does the same).
★ onebuffer/twobuffer are the game's own key buffers: they must be reused here, otherwise the same keypress would be
eaten a second time by the panel itself on the frame the panel opens.
★ Input changes in the same fix:
```gml
- cursor movement goes through ntl_modmenu_move(): skips group headings (pure layout rows, not selectable), no longer relies on hardcoded row numbers;
```
- the confirm action is dispatched by **the row's own action** ("chapters"/"mods"/"lang"/"deploy"/"close"/"script:<name>"),
no longer hardcodes _coord == 0/1/2/3 — indices drift once group headings are inserted in the main list;
- mod-registered entries are called by **script name** (ntl_menu_run_script), no longer computed by index (group headings misalign indices);
- the row cache is cleared after every keypress (toggle values/counts change; the cache must not lie).

### `ntl_modmenu_row(i)`

Data of row i in the current view: [label, value, description, grayed, kind, action]

```gml
The only source of the row list is ntl_modmenu_rows() (order/text/count are defined only there, so changing rows cannot miss drawing or input);
```
This function only fetches one row by index. Out of range returns an empty array.
Old callers read only the first 4 elements (label/value/description/grayed); the new kind/action are at the end for backward compatibility.

### `ntl_modmenu_rows()`

The complete row list of the current view (**the only source**: drawing / input / counting all read it)

Each row = [label, value, description, grayed, kind, action]:
kind   0 = normal item (selectable)  1 = group heading (pure layout, cursor skips it)  2 = mod item (a selectable normal item, indented one level)
action what to do when Z is pressed in the main view:
"chapters" / "mods" / "lang" / "deploy" / "close" = built-in panel actions
"script:<script name>" = a toggle registered by a mod via ntl_menu_add (runs that script)
"" = no action (group heading)
Input of the sub views (chapters/mods/langs) is handled by their own key branches; here they uniformly leave "".
★ Fix for the user feedback "settings options cannot be told apart by which mod they belong to": mod items are no longer mixed with built-in rows,
but inserted under the group heading "── <mod name> ──" and indented one level.
Cache: global.ntl_modmenu_rows_cache = [signature, row array]; cleared on key confirm / panel open / language switch
(row content changes with toggle state; do not let the cache lie).

### `ntl_modmenu_selectable(i)`

Whether row i can be selected by the cursor (group headings are only layout and must be skipped)

Row structure see ntl_modmenu_rows: kind == 1 is a group heading; out of range / empty row returns 0.

### `ntl_modmenu_slot(view)`

Panel view → the slot of the game's submenucoord

Each view occupies its own slot (consistent with the game giving every submenu a submenucoord[id]):
main=51 / chapters=52 / langs=53 / mods=54; 51 is also the submenu id for "the panel is open".

### `ntl_modmenu_step()`

The panel's timers and state sync (called every frame by api/events/Step_1.gml)

★ The panel's own key handling is **not here**: the panel is already a page inside the game's submenu system (id 51),
```gml
input is handled by ntl_modmenu_page_step() injected into obj_darkcontroller (same frame as the game, same key buffers).
```
This does only three things: message countdown, deploy-exit countdown, and aligning global.ntl_modmenu_open with the real submenu.

### `ntl_p_add`

Legacy script (one script resource of the same name per function)

### `ntl_p_and`

Legacy script (one script resource of the same name per function)

### `ntl_p_block`

Legacy script (one script resource of the same name per function)

### `ntl_p_cmp`

Legacy script (one script resource of the same name per function)

### `ntl_p_err`

Legacy script (one script resource of the same name per function)

### `ntl_p_expect_op`

Legacy script (one script resource of the same name per function)

### `ntl_p_expr`

Legacy script (one script resource of the same name per function)

### `ntl_p_if`

Legacy script (one script resource of the same name per function)

### `ntl_p_is`

Legacy script (one script resource of the same name per function)

### `ntl_p_is_op`

Legacy script (one script resource of the same name per function)

### `ntl_p_let`

Legacy script (one script resource of the same name per function)

### `ntl_p_mul`

Legacy script (one script resource of the same name per function)

### `ntl_p_new`

Legacy script (one script resource of the same name per function)

### `ntl_p_next`

Legacy script (one script resource of the same name per function)

### `ntl_p_node`

Legacy script (one script resource of the same name per function)

### `ntl_p_or`

Legacy script (one script resource of the same name per function)

### `ntl_p_peek`

Legacy script (one script resource of the same name per function)

### `ntl_p_primary`

Legacy script (one script resource of the same name per function)

### `ntl_p_program`

Legacy script (one script resource of the same name per function)

### `ntl_p_statement`

Legacy script (one script resource of the same name per function)

### `ntl_p_unary`

Legacy script (one script resource of the same name per function)

### `ntl_p_while`

Legacy script (one script resource of the same name per function)

### `ntl_product_scope()`

The "deploy target name" of the product this process belongs to: root / chapter1..5 / standalone chapter (the timeline's srcChapter)

Source: <working_directory>Neutraled/scope.json, written by the builder into **every product directory** at deploy time:
{ "version": 1, "target": "chapter1" } (the same place in builder/Program.cs that writes mods.json)

⚠ Why it must rely on a file rather than on guessing (2026-09-26 audit + on-device logs):
- all products share the same exe ⇒ program_directory is always the game root; only working_directory can distinguish products;
- the old code guessed the scope from "the number after the first chapter in the path"; the timeline product directory name
```gml
ntl_timeline_9_ntl_chapter_c3a8e36c4_c3a8e36c4 has an underscore after chapter → cannot be guessed →
```
falls back to config.auto_chapter, and auto_chapter is never updated per product ⇒ it loads another product's mod scripts
(the bridge function is not in this product → [live] [error] unknown function: <slug>_hooks), and with auto_chapter=0 nothing at all is loaded;
```gml
- the same manifest also makes ntl_is_root() no longer depend on a substring criterion like "does the path contain chapter".
```

When unreadable (external chapter exe / old deploy product) it returns "", and the caller falls back on its own.

### `ntl_require_lua(moduleName)`

Lua module loading for calls made from NTL Script

Returns a ds_map { ok: 0/1, value: module return value }

### `ntl_root_data()`

Loads the chapter registry into runtime state

```gml
Globals: ntl_ch (array, elements are ds_map: id/order/name/kind/source/author/dir/mods/enabled)
ntl_ch_pages / ntl_ch_page / ntl_ch_sel / ntl_ch_search / ntl_ch_filtered
```

### `ntl_root_draw()`

The top-level chapter select interface (overrides the official UI)

### `ntl_root_filter()`

Builds the "display list" under the current search conditions

global.ntl_ch_display: array, elements = chapter index (>=0) or -1 (empty slot/no content)
Composition: the official slots 1..7 (including empty slots shown grayed out) + all mod chapters (sorted by ordinal)

### `ntl_root_lang_cycle()`

Press L in the chapter selector: switch to the next available language, take effect immediately and write back to config.json

### `ntl_root_launch(slot)`

Launches the chapter corresponding to slot number slot on the current page

### `ntl_root_page_items(page)`

The chapter indices corresponding to the 7 slots on that page (-1 = empty)

### `ntl_root_pages()`

Total page count (7 items per page, based on the display list length)

### `ntl_root_step()`

Input handling for the top-level chapter screen (only takes effect when the official selector exists)

---- Resident waiting for external engine chapters (Kristal) --------------------------------------
★★★ Rewritten 2026-09-30 (a user-reported accident): the old version, after writing the request, **directly** parked — muted + changed the window title
to "External chapter running" + swallowed all input, for up to 45 minutes. When the user launched only via Steam there was no
--watch-external watcher process at all, so the launch request was never consumed ⇒ the user could only kill the process. Now it is split into three stages:
① Confirmation gate (≤120 frames ≈2 seconds): the request file has been consumed (the watcher deletes it on read, see builder/Program.cs:1068)
or Neutraled/external-running.txt has appeared (written by the watcher when it starts the external engine, Program.cs:1120)
⇒ only then is there "really someone outside"; during confirmation it does **not mute, does not change the title, does not swallow input**.
② If it cannot be confirmed ⇒ never park: clear the flags, restore volume and title, delete the unwanted request file, and show a visible hint
(ext.no_watcher), with input usable as usual.
③ Even after parking there is an escape hatch: pressing Esc returns to the game immediately; if external-running.txt never appeared it only waits
600 frames (≈10 seconds), and only uses the 45-minute fallback if it did appear.

### `ntl_run_mods()`

Runs each mod's entry script in turn

### `ntl_screenshot(name)`

Has the game itself save a screenshot (for automated verification)

The file lands in the game's sandbox directory (game_save_id); returns the actual call result.

### `ntl_set_lang_string(key, text)`

Registers a text override and writes it into global.lang_map **immediately**

Old behavior: only wrote global.ntl_lang_overrides and took effect only at that ntl_apply_lang_overrides run in Step;
and that run happens only once, on frame 2 — mods later than that (hot reload / late on_init) could never change game text.

### `ntl_settings_row_draw(x, selx, y)`

Draws the "Mod Settings" row in the game's own settings menu

★ Position and style fully follow mods/deltarune_60_fps's "Mod Settings": the entry row is inserted at vanilla row 6,
and vanilla "Return to Title" / "Back" are shifted down one slot by the builder (see builder/Injector.cs 2.6 / 2.9).
```gml
★ The selected heart is not drawn by us: the official heart formula y = yy+160+(coord - scroll)*35 lands exactly on this row when coord is 5.
```
Font: switched to the game's own mainbig (EmSize 24; the deploy-time FontMerge already backfills CJK glyphs) —
the same font size as the official rows above and below. The old version switched to ntl_font_cjk (EmSize 12, only half the size) as soon as any non-ASCII appeared;
the user feedback "the mod settings and its submenus have tiny fonts" refers exactly to this.
★ The draw state must be fully saved/restored: omitting the color tints the game's cursor heart yellow (hit in practice).

### `ntl_settings_row_press()`

Takes over the confirm key for rows 6/7/8 (coord 5/6/7) in the settings menu

Injected by the builder into obj_darkcontroller's Step (inside the button1 branch, before the vanilla == 0 check):
```gml
if (ntl_settings_row_press()) { } if (global.submenucoord[30] == 0)
```
★ Why this function exists: the entry row is inserted at vanilla row 6 (coord 5) — the same as mods/deltarune_60_fps's
"Mod Settings"; vanilla "Return to Title" / "Back" are shifted to coord 6 / 7.
Rather than changing the vanilla comparison values in three places, the dispatch for rows 5/6/7 is maintained here in one spot
(the two vanilla checks have been changed to 105/106 and never hit; see builder/Injector.cs).
coord 5 = open the Mod settings panel; coord 6 = vanilla Return to Title; coord 7 = vanilla Back.
The return value is only a "handled" marker; the caller then proceeds through the vanilla branch as usual (the vanilla branch has no 5/6/7, so it does nothing more).

### `ntl_skip_intro()`

Skip the in-chapter opening sequences (legend / DELTARUNE title card) according to config

Controlled entirely by a config.json switch; off by default (does not affect the normal experience).

★ 2026-10-02 fix (user reported "the music does not keep up after skipping the legend")
```gml
The old implementation only did room_goto(PLACE_MENU), dropping the official skip's entire **audio wrap-up**:
· end of obj_legend_Draw_0 (official skip): mus_volume(global.currentsong[1], 0, 15) fades out the legend BGM,
after 19 frames snd_free(global.currentsong[0]) frees the audio stream and global.flag[6] = 0, and after 20 frames room_goto(137 = PLACE_LOGO);
· end of PROCESS_LOGO_Draw_0 (official skip): snd_volume(NOISE, 0, 20) fades out the title-card sound, then room_goto(139 = PLACE_MENU).
```
The old implementation did neither ⇒ legend.ogg played all the way into the save-file screen (music out of step with the visuals), and flag[6] was left at 1.

★ 2026-10-02 additional user request: "play the save-screen music directly, skip legend.ogg"
⇒ the legend branch no longer waits 19/20 frames for the official fade-out sequence; instead it **stops legend.ogg on the spot** (and resets flag[6]),
and once the screen has gone black it goes straight to PLACE_MENU (the save-file screen) — where the official DEVICE_MENU starts AUDIO_STORY.ogg.
(When skip_logo is off, it still follows the official path to PLACE_LOGO to watch the title card.)
Save-screen music fallback: DEVICE_MENU's snd_init goes through global.ntl_stream_cache; if the holder in the cache has already been
destroyed by snd_free_all, the old Injector caches a **dead stream handle** ⇒ the music is silent. After jumping here it waits ~1 second to confirm
currentsong[1] is not playing, then starts an AUDIO_STORY.ogg stream itself following the official convention (only once).
Uses only **core functions + asset_get_index lookup by name**, not depending on same-named scripts that may not exist in each chapter (mus_volume / snd_free, etc.).

### `scr_ntl_init`

============================================================

Neutraled bootstrap — the builder prepends it to the very start of obj_initializer2 Create
Responsibilities: defensive global initialization → runtime state → controller creation → mod manifest → entry points
Constraints: legacy scripts; every function is its own same-named script resource; struct/constructor are forbidden
============================================================

---

## Lua interpreter (83)

### `ntl_lua_assign_target(env, node, value)`

Assign a value to a variable/field/index

### `ntl_lua_binop(op, a, b)`

Binary operation

### `ntl_lua_cache_stats()`

Returns hit statistics for the compile cache

### `ntl_lua_call(fn, args)`

Call a function (Lua function / host function string)

### `ntl_lua_chunk_reg()`

Get (creating it if necessary) the chunk registry produced by load

### `ntl_lua_chunk_run(name, args)`

Execute a chunk produced by load

### `ntl_lua_coroutine(op, ...)`

coroutine library


⚠️ Implementation note:
NTL's Lua is a **tree-walking interpreter** and cannot truly save/restore an execution position,
so what is provided here is a **semantically compatible** version:

```gml
create(f)      → returns a coroutine object (internally remembers the function)
resume(co, ..) → **runs the function to completion**, returns (true, return values...)
```
If the function calls yield, those values are collected
```gml
yield(v)       → records a yield value, then **keeps executing** (it does not really pause)
status(co)     → "suspended" / "dead"
wrap(f)        → returns a function; calling it is the same as resume
running()      → returns the current coroutine (nil if there is none)
isyieldable()  → always false (because we do not really pause)
```

For code that "just wants to write sequential logic with coroutine syntax" (such as Kristal's cutscenes) this is **entirely sufficient**;
for code that "really needs interleaved execution" (such as a homemade scheduler) the semantics will differ.

### `ntl_lua_coroutine_call(args)`

Array-form coroutine call wrapper

args[0] = operation name (create/resume/...), args[1..] = actual arguments

### `ntl_lua_ctrl(kind, vals)`

Control-flow signal (return / break)

### `ntl_lua_debug(op, ...)`

debug library (minimal usable set)

### `ntl_lua_env_declare(env, name, value)`

Declare a local variable

### `ntl_lua_env_find(env, name)`

Complete "lookup + fetch" with a single walk of the chain


Optimization history:
1) Originally the caller had to walk the scope chain twice with env_has + env_get
2) Now this layer also no longer uses ds_map_exists + ds_map_find_value (two hash lookups),
it calls ds_map_find_value only once:
- key exists and the value is not nil → returns [1, value]
- key does not exist                 → returns undefined → [0, undefined]
- key exists but the value is nil    → returns undefined → treated as "does not exist"
In Lua semantics nil is equivalent to "does not exist", so merging the third case is safe.

```gml
returns [found(0/1), value]
```

### `ntl_lua_env_get(env, name)`

Look up a variable along the scope chain

### `ntl_lua_env_has(env, name)`

Whether a variable is already defined

### `ntl_lua_env_new(parent)`

Create a new scope (the global scope when parent is undefined)

### `ntl_lua_env_pool_get(parent, key)`

Take a reusable child environment from the pool


★ Why this is needed: ntl_lua_ev_stat's if / do branches used to call
```gml
ntl_lua_env_new() (= ds_map_create()) on every execution, repeatedly creating without freeing inside loop bodies.
```
Measured: environment reuse in fornum dropped the accumulation benchmark from 2.251s to 1.894s.

Pool key = parent environment handle + purpose tag, guaranteeing:
- blocks of the same kind under the same parent environment reuse the same child environment
- different parent environments (nested calls) do not interfere with each other

### `ntl_lua_env_set(env, name, value)`

Assign to the nearest scope

### `ntl_lua_ev_block(env, stmts)`

Execute a statement block in order, returning immediately on a control-flow signal

★ Crash isolation: the outermost layer is wrapped in try/catch, so any exception inside the interpreter is caught and never crashes the game.
Counted with global.ntl_lua_depth; only the outermost layer sets up try/catch (avoiding the performance cost during recursion).

### `ntl_lua_ev_stat(env, node)`

Evaluate a single statement

### `ntl_lua_eval_args(env, argNodes)`

Evaluate an argument list (the last expression is expanded if it yields multiple values)

### `ntl_lua_ex(env, node)`

Evaluate an expression

### `ntl_lua_fastpath(path)`

Get (and cache) the compilation result of a Lua file

Performance optimization: for scripts that "may run every frame", such as hooks / object events,
the compilation result (AST) is cached by file path + modification time, avoiding repeated disk reads and parsing.

Returns ds_map { ok, ast, env_factory }; returns undefined on failure

### `ntl_lua_fn_host(name)`

Host function value (in string form)

### `ntl_lua_fn_new(node, env)`

Create a function value from a function node

### `ntl_lua_getmetatable(t)`

Get the metatable (undefined if none)


⚠️ Key point: ds_map_exists throws "Data structure with index does not exist" for an **invalid handle**,
rather than returning false. So the handle must first be confirmed valid with ds_exists.
(os.clock has triggered this problem: the handle was invalid when getting the os table's metatable)

### `ntl_lua_host(name, args)`

Host implementation of the Lua standard library (dispatches __lua_* calls from ntl_call_host)

### `ntl_lua_index_get(t, k)`

Get with __index

### `ntl_lua_index_set(t, k, v)`

Assign with __newindex

### `ntl_lua_io(op, ...)`

Minimal io library compatibility

Kristal occasionally uses io.write for debug output; here it is mapped to the log

### `ntl_lua_is_ctrl(v)`

Whether it is a control-flow signal

### `ntl_lua_is_fn(v)`

Whether it is a Lua function value

⚠️ Key point: ds_map_exists throws a Code Error for an invalid handle (rather than returning false),
so the "Lua object registry" must first be checked to confirm it really is a Lua table, and only then is the function marker key probed.

### `ntl_lua_is_kw(name)`

Lua keyword check

### `ntl_lua_is_stdlib(name)`

Whether it is a Lua standard-library function name

### `ntl_lua_is_table(v)`

Precisely determine whether it is a Lua table

GML's ds_map handles are real numbers, indistinguishable from ordinary numbers; so every Lua table is registered in
global.ntl_lua_tables at creation, and this checks the registry to decide (more reliable than probing key names)

### `ntl_lua_key(k)`

Normalize a Lua table key into a ds_map key string (numeric keys and string keys do not collide)

### `ntl_lua_key_decode(dsKey)`

Reverse-decode (used for pairs iteration)

### `ntl_lua_load(chunk, chunkname)`

Compile a piece of Lua source (load / loadstring)


★ What is returned is a host function name string (such as "__loaded_3"), not a manually constructed function value:
function values get distorted on some paths after being passed through the Lua environment (evaluated correctly but cannot be passed back),
returning a string is naturally driven by the existing "undefined function name -> host" mechanism.

### `ntl_lua_meta_binop(op, a, b)`

Try to handle a binary operation with metamethods (returns ds_map{ok:1,value:...} on success)

### `ntl_lua_meta_unop(op, a)`

Unary metamethods (__len / __unm / __tostring)

### `ntl_lua_metamethod(t, name)`

Get a metamethod (such as "__index"), undefined if none

### `ntl_lua_p_accept(s, text)`

Consume and return 1 if it matches

### `ntl_lua_p_add(s)`

+ -

### `ntl_lua_p_args(s)`

Function call arguments: '(' explist ')' | table | string

### `ntl_lua_p_block(s)`

Statement sequence, until a block-terminating keyword

### `ntl_lua_p_chunk(s)`

Parse the whole chunk, returning the statement array (errors are written into s.err)

### `ntl_lua_p_cmp(s)`

== ~= < > <= >=

### `ntl_lua_p_concat(s)`

.. right-associative

### `ntl_lua_p_err(s, msg)`

Record a parse error

### `ntl_lua_p_errmsg(s)`

Get the parse error

### `ntl_lua_p_expect(s, text)`

Expect a specific keyword/operator

### `ntl_lua_p_expr(s)`

Expression entry point

### `ntl_lua_p_funcbody(s, node)`

( parlist ) block end

### `ntl_lua_p_is(s, text, offset=0)`

Whether the current token is the specified keyword/operator

### `ntl_lua_p_mul(s)`

* / // %

### `ntl_lua_p_new(tokens)`

Create Lua parser state

### `ntl_lua_p_next(s)`

Consume and return the current token

### `ntl_lua_p_node(type)`

Create an AST node

### `ntl_lua_p_node_at(s, type)`

Create an AST node with a line number

### `ntl_lua_p_or(s)`

Lowest precedence (left-associative)

### `ntl_lua_p_peek(s, offset=0)`

Peek at the offset-th token (without consuming it)

### `ntl_lua_p_pow(s)`

^ right-associative, higher precedence than unary

### `ntl_lua_p_prefix(s)`

variable / parentheses / index / field / call / method call

### `ntl_lua_p_simple(s)`

literal / table / function / prefix expression

### `ntl_lua_p_stat(s)`

A single statement

### `ntl_lua_p_table(s)`

{ fieldlist }, fields: keyless value / Name=exp / [exp]=exp

### `ntl_lua_p_unary(s)`

not # - ~

### `ntl_lua_require(name)`

Lua module loading (host implementation of require)

Search order: <mod_dir>/lib/<name>.lua → <mod_dir>/lib/<name>/init.lua
→ <mod_dir>/<name>.lua → <mod_dir>/scripts/<name>.lua
→ <mod_dir>/libraries/** (recursive)
→ <game root>/Kristal-main/<name>.lua (Kristal engine source)
Results are cached in global.ntl_lua_modules (the same module is executed only once)

### `ntl_lua_rt_err(msg)`

Record a runtime error, along with the "current execution context"

Needs global.ntl_ctx_module / ntl_ctx_event to locate it (set by run/require/emit)

### `ntl_lua_setmetatable(t, mt)`

Set the metatable (mt may be undefined to clear it)

### `ntl_lua_stdlib()`

Register the standard library into the global environment (the core of the Lua ↔ GML compatibility layer)

### `ntl_lua_stdlib2()`

Metatable / module / common supplement library registration

### `ntl_lua_table_count(t)`

Number of valid keys (internal keys excluded)

### `ntl_lua_table_get(t, k)`

Get a value (undefined if it does not exist)

### `ntl_lua_table_keys(t)`

Return all keys of the table (GML array, skipping internal keys)


★ Key point: ntl_lua_key adds a type prefix to keys (string "s", number "n", boolean "b"),
so here it must be **restored to a form the Lua layer can use directly**, otherwise passing it back to table_get adds the prefix again.

### `ntl_lua_table_len(t)`

# operator

### `ntl_lua_table_new()`

Create a new Lua table (backed by a ds_map, with an array-length cache)

### `ntl_lua_table_register(handle)`

Register a newly created Lua table in the global table registry

### `ntl_lua_table_set(t, k, v)`

Set a value and maintain the array boundary

### `ntl_lua_tok_push(list, type, value, line)`

Append a token

### `ntl_lua_tonumber(v)`

Number conversion (undefined on failure)

### `ntl_lua_tostring(v)`

Lua-style stringification

Note: in GML, 1 == true is true, so tables/functions must be checked before reals

### `ntl_lua_truthy(v)`

Lua truthiness test (only nil and false are false)

### `ntl_lua_unop(op, a)`

Unary operation

---

## Console (44)

### `ntl_console_action(cmd, rest)`

Implementation of action-class commands

### `ntl_console_alias(aliasName, expansion)`

Define a command alias

alias ff "goto 4; sleep 60; screenshot"
afterwards typing ff is equivalent to executing that whole chain

### `ntl_console_api(keyword)`

Search the API registry for functions/objects/resources

Data source: Neutraled/api-registry.json (generated at deploy time, containing the game's original 711 functions / 1577 objects / 5888 sprites, etc.)

### `ntl_console_auto(cmd, rest)`

Implementation of automation-class commands

### `ntl_console_autorun(path)`

Execute a startup script (one console command per line, lines starting with # are comments)

Default path: Neutraled/autorun.console (save area) — for mod developers to build reproducible test scenarios

### `ntl_console_bind(keyName, command)`

Bind a command to a key (effective while the console is open)

bind F5 "profile"
bind F6 "reload"

### `ntl_console_binds_check()`

Check key bindings every frame (while the console is open)

### `ntl_console_capture(on)`

Console input blocking (switched to the game's own kbdBlocked mechanism)


Key discovery: DELTARUNE has its own input-blocking switch:
```gml
function sunkus_kb_block() { global.kbdBlocked = true; }
function sunkus_kb_check(arg0) { return global.kbdBlocked ? false : keyboard_check(arg0); }
```
So just setting global.kbdBlocked = true in BeginStep blocks the whole game's input.
This function is kept as a compatibility entry point (it no longer remaps keys).

### `ntl_console_cmds(catFilter)`

List all commands by category

### `ntl_console_cmds_builtin()`

Register all built-in commands (ntl's, no prefix)


Categories: info (information) / state (status) / action (action) / debug (debug) / auto (automation)

★ Scope resolution: built-in commands use their name directly; mod commands must carry a "modid:" prefix

### `ntl_console_debug(cmd, rest)`

Implementation of debug-class commands

### `ntl_console_draw()`

Draw the console panel at the GUI layer (supports scrolling, scrollbar, status line)

### `ntl_console_dry(rest)`

dry [on|off]: dry-run (rehearsal) switch for destructive commands

★ Anti-footgun fix (user suggestion): goto / loadmap / warp / spawn / destroy / setvar / setflag
used to take effect the instant you typed them (destroy could wipe dozens of instances at once), and there was no way at all to first see "what would happen".
With dry-run switched on, these commands still validate their arguments (a nonexistent room/object still errors),
but only print "about to execute …" and do not change a single byte of game state.

### `ntl_console_dry_block(cmd, detail)`

Unified gate for destructive commands

Call pattern (placed before the step that "actually changes state"):
```gml
if (ntl_console_dry_block("warp", "jump to room " + _rn)) return 0;
```
Returns: 1 = currently in dry-run mode (the preview has been printed; the caller must return immediately and not execute)
0 = normal state (the caller continues)
Note: argument validation must come before this call — even in dry-run, errors like "room does not exist" must still be caught.

### `ntl_console_eval(expr)`

Evaluate any expression with Lua (a great development/debugging tool)

```gml
e.g.: eval 1+2 / eval Kristal.getFlag("wr_set") / eval ntl_sprite_resolve(5)
```

### `ntl_console_exec(cmdline)`

Parse and execute one console command


★ Scope resolution (user request):
1) aliases (defined by alias) first
2) built-in commands (ntl's) — no prefix needed
3) mod commands — must carry the "modid:cmd" prefix, each in its own namespace
4) none of the above → print "unrecognized command" and suggest eval <expression> (★ no automatic evaluation; the only evaluation entry point is eval)

### `ntl_console_exec_lua(src)`

Execute a piece of Lua code (multiple statements allowed; unlike eval, expressions are not evaluated here)

```gml
e.g.: exec ntl_console_log("hi")   /   exec local a = 1  (whereas eval is eval 1+2)
```

### `ntl_console_filter(mode)`

Log filtering (show only one class of output)

mode: "all" / "error" / "warn" / "cmd"

### `ntl_console_help(query)`

Show the command list / look up usage for one command

### `ntl_console_help_lookup(name)`

Look up a name: is it a game asset? a mod function? a built-in API?

### `ntl_console_history_load()`

Restore command history from a file

### `ntl_console_history_save()`

Save command history to a file (restorable on the next launch)

★ The return value was changed to the **full path written** (returns "" when there is no history).
The old version returned 0/1 and the caller hard-coded a relative-path hint, so users had no idea where the file was.

### `ntl_console_hp_fill()`

Fill HP to max (called every frame by god; silently does nothing if not found)

★ 2026-09-28 fix for a real crash (god crashed the game): this function is called every frame by ntl_console_power_tick in the Step event,
where try/catch cannot contain it ⇒ any throw makes the game pop a Code Error and die outright. It is now wrapped in try/catch as a whole;
the worst case is only "not filled this time", and it never takes the game down; non-numeric HP/MAXHP variables are always ignored.

### `ntl_console_hp_find()`

Best-effort lookup of the player HP variable (used by the hp / god commands)

```gml
returns ds_map{ kind(global|inst), obj, name, maxname, where } or -1 (not found)
```

### `ntl_console_hp_get()`

Read the current HP (returns -1 if not found)

### `ntl_console_hp_set(v)`

Write HP (returns 1 on success)

### `ntl_console_info(cmd, rest)`

Implementation of info-class commands (mods/hooks/modinfo/timing)

### `ntl_console_key_vk(keyName)`

Key name → virtual key code

### `ntl_console_line_pass(line)`

Whether this line passes the current filter

### `ntl_console_log(text [, force])`

Output to the console panel (split by newline; multiple lines do not overlap)

Optional force=1: force output regardless of the current log filter (used by the filter command's own echo)

### `ntl_console_mod_dir(id, name)`

Resolve the directory name of a loaded mod under Neutraled/mods/ (returns "" if not found)

```gml
reuses ntl_modmenu_modinfo() (the same matching rules the panel uses: case/space/underscore/dot insensitive + Id segmentation)
```

### `ntl_console_power(cmd, rest)`

Dispatch for power commands (player-facing + developer-facing)

Returns 1 = handled (the caller returns immediately)

Player-facing: speed game speed / warp jump straight to a room / hp hit points / god invincibility
Developer-facing: pause resume step single frame / dump room snapshot / watch variable tracking / crash crash-isolation self-test / autorun script

### `ntl_console_power_tick()`

Per-frame driver for power commands (god / single-frame stepping / watch)

### `ntl_console_profile()`

Show runtime performance statistics (to find what is slowing the game down)

### `ntl_console_register(name, desc, fn, usage, cat, handler)`

Register a console command


Arguments:
name    : command name. Built-in commands use their name directly (help / mods / eval);
mod registration automatically adds the "modid:" prefix (handled by ntl_console_register_mod)
desc    : one-line description
fn      : script resource index (-1 = dispatched internally by ntl_console_exec)
usage   : argument hint (optional), e.g. "goto <chapter number>"
cat     : category (optional): info / state / action / debug / auto / mod
handler : "builtin" (default) or "lua:<path>" (a script provided by the mod)

Registry structure: global.ntl_console_cmds[name] = ds_map{ desc, fn, usage, cat, scope, mod, handler }

### `ntl_console_register_mod(name, desc, handler, usage)`

Register a console command from a mod


★ Scope resolution rules (user request):
- **ntl built-in commands need no prefix**: just help / mods / eval
- **mod commands must carry a namespace prefix**: my.mod:heal
- At execution: **check built-ins first**, then look up mod commands by "modid:name"
- Same-name conflicts: commands from different mods do not affect each other (each stays in its own namespace)

Usage (in the mod's main.lua):
```gml
ntl_console_register_mod("heal", "Restore Full HP", "console/heal.lua", "heal [target]")
```

Afterwards players can type in the console:
> my.mod:heal            (with prefix)
> help my.mod:heal       (look up usage)

### `ntl_console_run(path)`

Execute a command script file


★ Automation (user request): write common operations as scripts and run them in batch with one command.

Script format (.ntlcmd / .txt):
# lines starting with # or // are comments
log starting automation
goto 4
sleep 60
screenshot after_load
```gml
eval Kristal.getFlag("wr_set")
```

Path resolution order:
1) absolute path / relative to the game directory
2) Neutraled/scripts/<name>
3) scripts/<name> under the current mod directory

### `ntl_console_run_mod_cmd(rec, fullName, rest)`

Execute a console command registered by a mod

### `ntl_console_save(name)`

Save all console output to a file

Makes it easy to send the log to someone else for troubleshooting

### `ntl_console_similar(a, b)`

Command-name similarity score (used for "did you mean xxx"; higher = more similar, 0 = not similar)

### `ntl_console_state(cmd, rest)`

Implementation of state-class commands

### `ntl_console_style(key, value)`

Console appearance settings

key: lines (visible line count 5-30) / alpha (opacity 0.3-1.0) / font (font-size scaling, not yet supported)

### `ntl_console_timed_exec(cmdline)`

Execute a command and show the elapsed time

For debugging "why is this command so slow"

### `ntl_console_vars(prefix)`

List the current values of global variables (for debugging)

---

## mod interop (21)

### `ntl_asset_export(kind, name, value)`

Export a **game asset** for use by other mods


kind: "sprite" / "sound" / "object" / "map" / "path" / "data"

Usage (mod A):
```gml
local spr = ntl_sprite_from_file(__mod_dir .. "/kris_custom.png")
ntl_asset_export("sprite", "kris_custom", spr)
```

Then other mods can:
```gml
local spr = ntl_asset_import("a.mod", "kris_custom")
draw_sprite(spr, 0, x, y)
```

### `ntl_asset_import(modId, name, kind)`

Fetch an asset exported by another mod


Usage (mod B):
```gml
local spr = ntl_asset_import("a.mod", "kris_custom")              -- auto-detect
local spr = ntl_asset_import("a.mod", "kris_custom", "sprite")    -- specify the type
```

### `ntl_asset_list()`

List all available shared assets (Lua table)

### `ntl_mod_data_get(key)`

Read persistent data shared between mods

### `ntl_mod_data_load()`

Restore mod-shared data from disk

### `ntl_mod_data_save()`

Write mod-shared data to disk

### `ntl_mod_data_set(key, value)`

Share **persistent data** between mods (written to disk)


Difference from ntl_shared_set:
shared_set → shared variables in memory (gone when the game restarts)
data_set   → saved to disk (Neutraled/mods-shared.json), survives a restart

Purpose: share progress, unlock state, and config between mods

### `ntl_mod_emit(eventName, data)`

Cross-mod event broadcast


Usage:
```gml
sender:    ntl_mod_emit("boss_defeated", { name = "snowlver" })
receiver:  ntl_mod_on("boss_defeated", function(d) print(d.name) end)
```

Event names should carry a mod prefix to avoid collisions: "mymod:boss_defeated"

### `ntl_mod_export(name, value)`

Export a function/constant for other mods to use


Usage (inside the mod's main.lua):
```gml
function my_api(a, b) return a + b end
ntl_mod_export("add", my_api)
ntl_mod_export("VERSION", "1.2.0")
```

Then other mods can:
```gml
local them = ntl_mod_require("my.mod")
them.add(1, 2)      -- 3
```

### `ntl_mod_ids()`

Return an array of mod ids only (Lua table form, so # and ipairs work)

### `ntl_mod_import(modId, only)`

**Import** a mod's export table **into the current environment**


Difference from ntl_mod_require:
```gml
require → returns a table:     local a = ntl_mod_require("x"); a.fn()
import  → injects directly:    ntl_mod_import("x"); fn()
```

Usage (the mod's main.lua):
```gml
local n = ntl_mod_import("frostveil.core")
```
-- or import only the specified names
```gml
local n = ntl_mod_import("frostveil.core", { "heal", "damage" })
```

### `ntl_mod_list()`

List all registered mods (the interop view)

★ Returns a Lua table (array form); in Lua you can iterate with #mods and ipairs

### `ntl_mod_load(mod, slot)`

Read back from a mod's own save slot

### `ntl_mod_on(eventName, fn)`

Subscribe to cross-mod events

### `ntl_mod_register(id, name, version, entry_script_name)`

Called by the manifest that the builder inlines

### `ntl_mod_registry_init()`

Initialize the mod interop registry


Goal (a user requirement): **a mod may fully control / freely interoperate with any mod it does not conflict with**

Three kinds of capability:
```gml
1) cross-mod call        ntlm("other.mod"):func(args)      -- call another mod's function directly
2) cross-mod events      ntl.mod_emit("event", data)       -- broadcast/listen
3) cross-mod shared state  ntl.shared_set/get(key, value)  -- shared data bus
```

Safety: every cross-mod call records its origin, so when something goes wrong you can pinpoint "who called whom".

### `ntl_mod_require(modId)`

Get another mod's export table (for cross-mod calls)


Usage (Lua):
```gml
local other = ntl_mod_require("frostveil.core")
other.do_something(1, 2)
```

```gml
Returns a Lua table: the functions and constants that mod registered via ntl_mod_export().
```
If the mod does not exist or is not enabled → returns nil (callers should null-check)

### `ntl_mod_save(mod, slot)`

A mod's own save slot

### `ntl_mod_scripts_load()`

Load every mod's own Lua scripts under mods/

★ This step is the prerequisite for **mod interop**: without it, a mod's main.lua never runs at all.

Fix history:
```gml
1) Chapter detection used to loop while counting digits, which produced "chapter4_" (extra underscore) → now it uses the configured chapter number directly
```
2) Directory enumeration used to rely on file_find_first alone → now it falls back through several levels
3) Leaf directories used to load as [_chap, "root"] (treating root as a wildcard) → a chapter process would load scripts from the root scope
of the mods there, while the live bridge in a root leaf is compiled only into the root product → `[error] unknown function: <slug>_hooks`.
It now loads only the current target [_chap]: root is a target name, not "applies to all chapters" (see the comment at :66 below).
4) The scope source used to be guessed from the path alone (a timeline product could not be inferred → fall back to config.auto_chapter, which never
updates with the product) → it now reads Neutraled/scope.json (ntl_product_scope), written into this product at deploy time, first;
the path and config are only fallbacks.

### `ntl_shared_get(key)`

Read cross-mod shared state

### `ntl_shared_set(key, value)`

The cross-mod shared-state bus (any mod can read and write)

Purpose: mod A sets a state and mod B reads it and reacts (without depending on each other's code)

---

## Internationalization (17)

### `ntl_i18n_init()`

Initialize Chinese/English bilingual mode (**covers only content added by Neutraled**; original game text is untouched)


Language source (in priority order):
1) config.json's "lang": "zh" | "en" | "auto"
2) auto → follow the game language (global.lang)
3) default → zh

### `ntl_i18n_out(zh_map, en_map)`

Runtime output text table (the second batch)

```gml
Background: the first batch of 168 keys in ntl_i18n_init() covers only the console shell / command help / categories / HUD;
```
but each command's [output lines], the chapter selector HUD, the Lua error explanations and so on are hardcoded Chinese — with lang=en the Chinese shows through.
```gml
This file centralizes those strings into keys, registered by a single call from ntl_i18n_init() after it has built _zh/_en.
Placeholders: {1}{2}{3}... are substituted via ntl_ts(key, [value, value...]) (see ntl_ts.gml).
```
★ The Chinese copy must match the pre-change hardcoded Chinese character for character (the three-part suite/bootlog asserts on those Chinese strings).

### `ntl_lang_list()`

Available language code list: built-in zh/en + external packs Neutraled/lang/lang_<code>.json

Order: zh first (the interface's Chinese source text), external packs in alphabetical order, en last. The chapter selector cycles through this order with L.

### `ntl_lang_name(code)`

A language's native name (used by the panel's language list; falls back to the uppercase code if unrecognized)

### `ntl_lang_pack(code)`

Load an **external language pack** (Neutraled/lang/lang_<code>.json); any language is supported.


File format (shares one spec with the builder-side LangPacks):
{ "code": "ja", "name": "日本語", "map": { "Chinese original": "translation", ... } }

Semantics:
```gml
1) A language pack's keys are the **Chinese original text** (the builder's L() arguments, the Chinese side of the GML tables);
```
2) This function merges the zh table [symbol key → Chinese] with the pack's map [Chinese → translation] into one new table [symbol key → translation],
registers it into global.ntl_i18n[code] — so ntl_t / ntl_ts / ntl_tf can speak any language without changing a single line;
3) Entries that cannot be found **fall back to Chinese** (better to show Chinese than to leave a blank);
4) zh / en do not go through here (they are hardcoded tables and more accurate).

Return value: 1 = loaded and registered (idempotent: a repeated call for the same language returns 1 directly); 0 = missing file / parse failure (the caller keeps the current language).

### `ntl_lang_set(lang)`

Switch language (zh / en / auto)

★ F5 wiring: also provides text-override subcommands (the observable entry points of ntl_set_lang_string / ntl_get_lang_string)
lang set <key> <text>   write one override and take effect immediately
lang get <key>          read one text (override first, then lang_map)

### `ntl_t(key)`

Get the text for the current language (only for content added by Neutraled)

Returns the key itself when not found (so missing translations are easy to spot)

### `ntl_text_fit(text, maxw)`

Single-line width fitting: if the width exceeds maxw, truncate by characters and append "…" at the end

Why it is needed: the panel's label column and value column both have fixed widths, and draw_text has no width limit —
long names run straight over the next column (the user's screenshot: in the chapter view "Chapter 1 The Beginning" and "Official" overlap into one blob,
in the mod view "deltarune_but_it_s__percentage___color" pokes through the panel's right border).
```gml
Must be called after draw_set_font(the font to use). maxw <= 0 = no limit, returns the text unchanged.
```

### `ntl_text_fit_lines(text, w, maxlines)`

Multi-line fitting for the description area: if the wrapped height of the whole block exceeds maxlines lines, cut the tail and append "…"

```gml
Why it is needed: the description area is draw_text_ext(x, y, txt, 18, 470) — it wraps automatically but has **no line cap**,
```
so long descriptions (for example an echo that includes a mod's full name) draw text outside the menu box.
This clamps to "the real height after wrapping", guaranteeing it always fits inside the description area.
```gml
Must be called after draw_set_font(the description-line font). maxlines < 1 is treated as 1 line; w <= 0 applies no limit.
```

### `ntl_tf(key, v1, v2)`

Get the text and replace the {n} / {1} / {2} placeholders

### `ntl_theme_c(name)`

Get a theme color (a GameMaker BGR integer); returns the built-in default when there is no theme file.

The defaults = the constants that were hardcoded in draw_set_color before the rework ⇒ with no theme installed, pixels are unchanged.
The first call lazily loads Neutraled/console-theme.json (saving a line in scr_ntl_init).

### `ntl_theme_load()`

Read Neutraled/console-theme.json (written by ntl-gui.exe --theme-use)


File format (identical to the builder-side Themes.cs):
{ "schema":1, "id":"dark", "name":"Dark (default)",
"colors":    { "bg":"#101014", ... 11 keys ... },
```gml
"colors_bgr":{ "bg":1315856, ... same keys → (b<<16)|(g<<8)|r ... } }
```

Why colors_bgr: GameMaker colors are BGR integers, so the game side can just take the integer
without parsing hexadecimal in GML (and therefore with no possibility of a parse failure).

Missing/corrupt data always **keeps the built-in defaults** (i.e. the pre-rework palette), so machines without a theme are pixel-identical.
Return value: 1 = theme file read; 0 = absent/unusable (default palette).

### `ntl_tok`

Legacy script (one same-named script resource per function)

### `ntl_tok_is_alnum`

Legacy script (one same-named script resource per function)

### `ntl_tok_is_alpha`

Legacy script (one same-named script resource per function)

### `ntl_tok_is_digit`

Legacy script (one same-named script resource per function)

### `ntl_ts(key, values)`

Get the text and replace {1}{2}{3}... with the elements of values (index 0 corresponds to {1})

Why not ntl_tf: ntl_tf's parameter order is {n}{1}{2}{3} (at most 4) and easy to misalign;
this function substitutes in array order with no limit on the count, and is what you use when rewriting console output as a "single template".
```gml
Usage: ntl_console_log(ntl_ts("speed.cur", [string(_cur), string(_orig)]));
```

---

## Hook system (13)

### `ntl_bh_invoke(rec, args, origValue)`

Invoke a built-in function hook

Returns [handled, value]

### `ntl_bh_run(funcName, mode, args, origValue)`

Runtime dispatch for built-in function Hooks

```gml
Returns the array [handled(0/1), value]
```
handled=1 → the wrapper function returns value directly and no longer calls the original function

### `ntl_hook_count(event_name)`

Number of subscribers for an event

### `ntl_hook_init()`

Initialize the hook system (reads from hook-registry.json)


```gml
★ Defect 1 fix (1/2): this used to be an **unconditional** global.ntl_hooks = ds_map_create().
```
And global.ntl_hooks is the table shared by "function hooks + event subscriptions": mod entry scripts have already
```gml
subscribed to events with ntl_hook() inside ntl_run_mods() at scr_ntl_init.gml:91,
```
while this function runs only at scr_ntl_init.gml:104 — so the mods' subscriptions were wiped wholesale
```gml
(on-device symptom: ntl_hook() returns 0 yet never runs once + log line "registered 0 hooks (0 scripts covered)").
```
It is now an idempotent init; the registry's own slots are reset precisely by key below.

Idempotency contract: repeated calls reset only "the keys the previous registry write touched" (global.ntl_hook_reg_keys),
the event slots that mods subscribe to themselves are not among them — entry scripts can subscribe directly without waiting for this function to finish.

### `ntl_hook_list(script)`

Get a script's hook list (undefined if none)

### `ntl_hook_load(handler, modDir, source)`

Load a hook script (source cached on demand)

Returns the source string that can be executed; returns it directly if already cached

### `ntl_hook_plan(scriptName)`

Build the hook execution plan for a function


★ Automatic conflict resolution: when several mods hook the same function, it is no longer "whoever overrides whom"
but **chained execution in declaration order** (pre → post), without interfering with each other.

Returns: an array whose items are ds_maps { mod, mode, handler, order }

mode semantics:
pre      —— runs before the original function (may change arguments)
post     —— runs after the original function (may change the return value)
override —— exclusive (only it runs; when an override exists the other pre/post hooks still run but the original function does not)

### `ntl_hook_run(script, mode, args)`

Run a script's hooks in the given mode

Returns ds_map { handled: 0/1, value: result }

### `ntl_hook_run_lua(src, name, args, script, mode)`

Execute a Lua hook

```gml
hook script convention: you may define function hook(args, script, mode) or just write top-level code
```

### `ntl_hook_run_ntl(src, name, args, script, mode)`

Execute an NTL Script hook

### `ntl_hook_summary()`

Output a hook conflict summary (which functions were modified by several mods)

### `ntl_oev_init()`

Registry initialization for object event Hooks

Data source: Neutraled/object-hooks.json (generated by the builder at deploy time, containing the names of the wrapped object event code blocks)

### `ntl_oev_run(objName, eventName, self, mode)`

Runtime dispatch for object event Hooks

Returns [handled, value]:
handled=1 → the wrapper returns value directly, skipping the original event code (override mode only)
handled=0 → continue executing the original event code

---

## live runtime (11)

### `ntl_live_compile(path, src, cache)`

Compile a script to an AST and cache it

```gml
cache: ds_map(path -> AST). On a cache hit it returns directly, avoiding re-parsing every frame.
```

### `ntl_live_emit`

Legacy script (one same-named script resource per function)

### `ntl_live_file_read`

Legacy script (one same-named script resource per function)

### `ntl_live_init`

Initialize the live runtime system  [BUILD-2026-09-21-0700]

1) Load live mods from live/index.json
2) Load mods' own Lua scripts from mods/ (the prerequisite for mod interop)
3) Run on_init

### `ntl_live_live_dir`

Legacy script (one same-named script resource per function)

### `ntl_live_reload`

Legacy script (one same-named script resource per function)

### `ntl_live_run_ast(ast, env, label)`

Execute a compiled AST

### `ntl_live_run_lua(astNode, env, label)`

Execute a Lua AST (called by emit according to the file extension)

### `ntl_live_run_source(src, env, label)`

Compile and execute a piece of script (one-shot, not cached)

### `ntl_live_sort_by_deps()`

Reorder the load order according to the dependencies between mods


Purpose: **mod interop** requires a depended-on mod to initialize first.
For example, if InteropB depends on InteropA, then A's on_init must run first (A exports its API first).

Algorithm: a simple topological sort (ids declared in dependencies must precede the mod itself)
- Reads dependencies from mod.json in each mod directory
- Mods that are not in the dependency graph keep their original relative order (stable)
- On detecting a cycle it keeps the original order and logs it (non-blocking)

### `ntl_live_split_args(s)`

Split arguments on spaces (supports arguments wrapped in "quotes")

---

## Maps (10)

### `ntl_map_collide(mapMap, x, y, w, h)`

AABB test against the map's collision rectangles

Returns 1 = collides, 0 = walkable

### `ntl_map_draw(mapMap, camX, camY)`

Draw the map (the whole image, offset by the camera)

The map data is what ntl_map_load returns

### `ntl_map_draw_chunked(map, camX, camY, viewW, viewH)`

Chunked drawing (loads only the chunks inside the view)

### `ntl_map_load(id)`

Load a map converted from Kristal (whole-image PNG + data JSON)

Data location: Neutraled/kristal-maps/<id>.png and <id>.map.json
Returns a ds_map: { ok, id, sprite, width, height, tileW, tileH, collision[], groups[], props }

### `ntl_map_load_chunked(id)`

Load a large map in chunks (avoids pushing the whole image into VRAM at once)


Principle: split the map into 1024x1024 chunks and load only the chunks near the current view.
For maps like 2400x1120 the gain is small, but for a huge 8000x8000 map it is essential.

Returns a ds_map (compatible with ntl_map_load, with one extra "chunks" field)

### `ntl_map_object_named(map, objectName)`

Find an object by name across all object groups

Returns a ds_map (with name/type/x/y/w/h/point/prop:*), or undefined if not found

### `ntl_map_objects(map, groupName)`

Get the object list of one object group (an array of ds_maps)

Group names such as "markers" / "objects" / "collision"

### `ntl_map_objects_near(map, x, y, radius)`

Find the interactive objects near the player

Returns an array: [{obj, dist, name, type, x, y, props}]

### `ntl_map_test()`

Minimal end-to-end test: load a Kristal map and display its state

### `ntl_map_verify_all()`

Batch-verify every converted map

Load each one and check: size / collision tile count / object group count, and write the result to the log

---

## Kristal compatibility (9)

### `ntl_kristal_battle_host(name, args)`

Host implementation of the battle/dialogue bridge

### `ntl_kristal_battle_init()`

Bridge for Kristal's battle/dialogue system


Kristal's battle API:
Game.battle                     the current battle
```gml
Game.battle:getEnemy(name)      get the enemy
```
Game.battle.enemies             the enemy list
```gml
Game.battle:addWave(wave)       add a wave
Game.battle:setState(state)
Game:startEncounter(encounter)  start an encounter
Game.world:startCutscene(fn)    start a cutscene
```

Dialogue API:
```gml
Text(text, x, y)                create a text object
Game.world:say(...)             show dialogue
```
Textbox                         text box

### `ntl_kristal_class_host(name, args)`

Host implementation of the class system (__kr_Class / __kr_new_instance etc.)

### `ntl_kristal_class_init()`

Kristal's class system and base classes (Object / Sprite / Text / EnemyBattler etc.)

```gml
Implements Kristal's Class(include, id) convention with Neutraled's Lua metatables:
local MyClass, super = Class(Object)
function MyClass:init() super.init(self) ... end
```

### `ntl_kristal_frame()`

Call Kristal mods' callbacks every frame (postUpdate / update)

Called from Step_1's per-frame flow, so a mod's per-frame logic actually runs

### `ntl_kristal_host(name, args)`

Host implementation of the Kristal compatibility layer (__kr_* dispatch)

### `ntl_kristal_init()`

Kristal engine compatibility layer (contains the world / battle bridges)

Registers the key global objects of the Kristal runtime (Kristal / Game / Registry / Assets / Mod / Music / Input / Camera / Draw)
Goal: let Kristal mods' Lua scripts load inside Neutraled and run most of their logic

### `ntl_kristal_world_host(name, args)`

Host implementation of the Game.world methods

### `ntl_kristal_world_init()`

Map Kristal's Game.world onto Neutraled's object manager


Kristal's level system core API:
```gml
Game.world:addChild(obj)          add to the scene
Game.world:removeChild(obj)       remove
Game.world:getCharacter(name)     get a party character
```
Game.world.characters             the character list
```gml
Game.world:hasCharacter(name)
Game.world:getSolid(x, y)         collision query
Game.world:detect(x, y, w, h)     area detection
```

We wire it to:
- ntl_obj_* (the object instance manager)
- the map collision system (ntl_map_collide)

---

## Utility functions (7)

### `ntl_dir_list(path)`

List the subdirectory names under a directory

Note: GM's file_find_first has limited support for absolute paths, so this makes two attempts

### `ntl_ensure_dir(path)`

Ensure the directory containing the path exists (GM does not create directories automatically)

You can pass either a file path or a directory path: only for paths that "look like a file" is the last segment dropped

### `ntl_file_list(path, pattern)`

List the files in a directory

### `ntl_json_diag()`

One-shot diagnosis: the read/parse chain for this product's Neutraled/mods.json (troubleshooting "Loaded 0").

The real root cause (settled on 2026-10-02, see the comment at builder/Program.cs:2432): the default C# encoder writes Chinese mod names as \uXXXX,
and GameMaker's json_parse cannot swallow \uXXXX ⇒ the whole manifest fails to parse ⇒ the panel is permanently at "Loaded 0".
This log line is kept for **one-touch diagnosis on the next real-device run**: it prints the escape count / parse count / head of the original text + a synthetic control group
(the control group includes one \uXXXX escaped sample, so you can see directly whether json_parse can swallow it). Can be removed before the 1.0.1 release.

### `ntl_json_esc(s)`

JSON string escaping (GM's json_encode only accepts reals and cannot encode strings)

### `ntl_string_join_ext(sep, arr)`

Join an array into a string

### `ntl_string_replace_all(s, find, repl)`

Global replacement (GM has no built-in string_replace_all)

---

## Performance/resources (7)

### `ntl_perf_noop()`

Empty function (for performance tests)

### `ntl_perf_record(modName, ms)`

Record one mod's execution time

Used by the profile command's "per-mod time ranking"

### `ntl_perf_test()`

Performance benchmark: compare the overhead of native GML against the Lua interpreter

The result is written to the log (with a [perf] prefix) for external comparison

### `ntl_perf_time()`

Time source for performance tests (milliseconds)

### `ntl_res_report()`

Resource usage report (leak detection)

★ F5 wiring: the report is triggered by the user actively typing res → everything gets force=1 and is unaffected by the filter

### `ntl_res_track(kind, id, tag)`

Register a dynamically created resource (for leak detection)

kind: "sprite" / "surface" / "sound" / "buffer" / "ds"

### `ntl_res_untrack(kind, id)`

Unregister a resource (called on release)

---

## Instance operations (6)

### `ntl_inst_all_objs()`

List all object names in the current room (mods can iterate over and operate on any object)

### `ntl_inst_create(objName, x, y, depth)`

Create an instance of any object at runtime

A mod can use it to conjure things into the game out of thin air (NPCs, items, effects…)

### `ntl_inst_destroy(inst)`

Destroy an instance (a mod can remove anything in the game)

### `ntl_inst_find(objName)`

Find all instances of an object by name (returns an array)

### `ntl_inst_get(inst, varName)`

Read any variable of any instance

### `ntl_inst_set(inst, varName, value)`

Set any variable of any instance (full control)

---

## Objects (6)

### `ntl_obj_count(objName)`

Count the instances of an object name

### `ntl_obj_count_now(objName)`

Count the currently "active" instances of an object name

Difference from ntl_obj_count: instances already marked for destruction are skipped

### `ntl_obj_draw(camX, camY)`

Draw all Kristal object instances

Uses GM primitive shapes (the color comes from the Lua-side color field, blue by default)

### `ntl_obj_init()`

Initialize the Kristal object instance manager

### `ntl_obj_spawn(classPath, x, y, opts)`

Instantiate a Kristal object

classPath: the Lua require path (e.g. mods.xxx.scripts.objects.Foo)
x, y: the initial position
opts: ds_map (optional, written into the instance fields)
Returns the instance ds_map (with class/inst/x/y/vx/vy/visible/lua), or undefined on failure

### `ntl_obj_step()`

Update all Kristal object instances every frame

---

## Player (5)

### `ntl_player_draw()`

Draw the player (with GM primitive shapes; no external assets needed)

### `ntl_player_init(x, y)`

Initialize the Neutraled player (for the Kristal map navigation demo)

### `ntl_player_interact(map)`

The player interacts with map objects (E/Z triggers the nearest one)

On trigger it writes the object info into global.ntl_interact_* for live/scripts to read, and calls the on_interact event

### `ntl_player_step(mapHandle)`

Per-frame player update (movement + collision + camera)

Keys: arrow keys / WASD; collision uses ntl_map_collide

### `ntl_player_test(mapId)`

Load a map and place the player (minimal end-to-end demo)

---

## LOVE2D bridge (3)

### `ntl_love_event(op, ...)`

Minimal love.event compatibility

### `ntl_love_host(name, args)`

Host implementation of the LOVE2D API (__love_* is dispatched by ntl_lua_host)

### `ntl_love_init()`

Bridge the LOVE2D API to GameMaker (for Lua engines such as Kristal)

Registers global.ntl_lua_globals.love, plus utf8 / common globals

---

## Asset operations (3)

### `ntl_sprite_from_file(path)`

Create a sprite from a PNG file at runtime (no redeploy needed)

Returns the sprite index, or -1 on failure

### `ntl_sprite_replace(targetSpriteName, pngPath)`

Replace a sprite's image at runtime

Lets a mod "reskin" without redeploying

### `ntl_sprite_resolve(spriteIdx)`

Query whether a sprite has been replaced (returns the replacement index)

---

## Error handling (2)

### `ntl_err_friendly(err, ctxFile, ctxLine)`

Translate Lua's English error messages into Chinese + give fix suggestions

Returns something like:
[file:line] called a nonexistent function
```gml
Lua:  attempt to call a nil value (global 'foo')
```
Suggestion:  check the function name spelling; or wrap the call in pcall

### `ntl_err_text(e)`

Turn an exception caught by try/catch into one readable line of text

Background: a GMS2 runtime exception is a struct (message / longMessage / stacktrace / script / line),
```gml
a direct string(e) yields 8 lines of JSON, which is hard to read in the console and needlessly eats buffer space.
This takes message first, falls back to string(e), and folds newlines into spaces.
```

---

## Main loop (2)

### `ntl_loop_emit(phase)`

Call the mod scripts mounted on each main-loop phase

Returns 1 = a mod has taken over (the caller should skip the default behavior)

### `ntl_loop_hook(phase, handler)`

Main-loop takeover

phase: "step" / "draw" / "begin" / "end"
A mod can use it to fully control every frame (for example, replace the whole render pipeline)
a handler of "" unregisters

---

## Namespace (1)

### `ntl_ns_load()`

Build the namespace mapping from api-registry.json

Note: always use variable_struct_get to read JSON fields (the struct.field form is unreliable under UTMT compilation)
global.ntl_ns       : ds_map "ns.func" -> the actual script resource name
global.ntl_ns_const : ds_map "ns.CONST" -> value
global.ntl_mods_info: array [{id,name,author,ns}]

---

## Appendix: undocumented scripts (4)

These are internal implementations that are generally not called directly:

- **Lua interpreter**: 4 — ntl_lua_compile, ntl_lua_p_and, ntl_lua_run, ntl_lua_tok

