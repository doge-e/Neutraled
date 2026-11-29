# Building Your Very Own Chapter from Scratch

> Aimed at **complete beginners**: you do not need to know GML, you do not need to know a game engine, and you do not need to prepare a `data.win` yourself.
> Follow along and you will **walk into a room you built yourself** inside the game, and see words you wrote drawn on the screen.

Every command in this tutorial and in steps 1-7 is **directly copy-pasteable**. Each step says "once you see this, it worked".

---

## Step 0: Learn Six Words First (3 minutes)

| Term | Meaning |
|---|---|
| **Neutraled / ntl** | the mod manager. It "stacks" your content on top of the game and **never modifies the game's original files** |
| **chapter** | chapters 1/2/3/4/5 counted top to bottom in the game. What you are making is a **custom chapter after chapter 6** |
| **official chapter** | directories such as `chapter1_windows`, `chapter2_windows` …, each containing a `data.win` |
| **data.win** | the "data package" of an entire chapter: code, maps, images, and fonts are all inside. **You do not need to understand it**; the scaffold prepares one for you |
| **mod** | the thing you make. A folder containing `mod.json` (the description) + `gml/` (scripts) |
| **GML** | GameMaker's scripting language. You only need to change a few words in the template |

You only need to know one more thing: **this scaffold defaults to an "independent chapter"** —

* it copies **the original data of official chapter 1** as the base (so you do not need to prepare a `data.win` yourself);
* it ships with a small 640×480 room map (drawn by code, no art assets required);
* it registers as a **new chapter entry** in the game, with its own name and its own save directory.

---

## Step 1: Preparation (1 minute)

Press the `Win` key → type `powershell` → press Enter to open PowerShell, then paste:

```powershell
cd E:\steam\steamapps\common\DELTARUNE\Neutraled
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter help
```

Once you see this, it worked (it lists two templates and a bunch of mods that can serve as bases):

```
Game root: E:\steam\steamapps\common\DELTARUNE
Usage: ntl-gui.exe --new-chapter <chapter name> [options]
      ntl-gui.exe --new-chapter help            show this help

Options: --author <author>  --mode independent|overlay|fork  --chapter chapterN
      --slot N  --fork <mod>[:author[:chapterN]]  --template room|empty  --force

Available templates (E:\steam\steamapps\common\DELTARUNE\Neutraled\templates):
   - empty
   - room

Existing chapters available to fork (write <mod directory name>[:author[:chapterN]] after --fork):
         Mod chapter directories available to fork:
           - AutoTest:Neutraled:chapter1   (id=neutraled.autotest.chapter1, chapter=chapter1)
           - AutoTest:Neutraled:chapter2   (id=neutraled.autotest.chapter2, chapter=chapter2)
           ... (lists at most 40 lines)
```

"Existing chapters available to fork" = **mod chapter directories already installed** on your machine; with `--mode fork` you can copy one of them wholesale into your own new chapter
(see step 8 B for details). An empty list means this machine has never had a mod chapter installed, so just use the default `independent` mode.

> **Tip**: you can re-check the usage at any time with `--new-chapter help`.

---

## Step 2: Generate a Chapter with One Command (2 minutes)

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter "My Room" --author YourName
```

Once you see this, it worked:

```
===== Chapter generated =====
  Chapter name : My Room   (this is what the chapter selector shows)
  Order number : 9     (its position in the chapter selector; edit order in mod.json to change it)
  Mod dir      : Neutraled\mods\My Room\YourName\chapter1
  Base data    : Neutraled\mods\My Room\YourName\data\data.win ← official chapter1
  Room map     : Neutraled/kristal-maps/ntl_<alphanumeric string>_room.png + .map.json
  Log          : %LOCALAPPDATA%\DRTL<order number>_<short code>\Neutraled\dr-api.log   ← chapter process (= this mod's save directory)
                 %LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log   ← chapter selector/root phase
Next steps (copy and run one at a time):
  1) ntl-gui.exe --deploy --chapter root --force           generate chapter artifacts (parallel timelines are generated along with them)
  2) launch DELTARUNE (Steam) → page through the chapter selector to your chapter
  Tutorial: Neutraled/docs/CHAPTER_DEV.md
```

**What is this <alphanumeric string>?** The game cannot use Chinese as a directory name or save name internally, so the scaffold compresses your chapter name into a
fixed ASCII short code (the same name always yields the same short code). It is called a **slug**, and it shows up everywhere below.

Common parameters (all of them optional):

| Parameter | Default | Description |
|---|---|---|
| `--author <author>` | `Player` | author name. It is the second-level folder name inside the mod directory |
| `--slot <N>` | automatic (current max +1) | chapter order number. **Changing it changes the chapter's position in the list** |
| `--chapter chapterN` | `chapter1` | which chapter's original data to copy as the base (chapter 4 is 135 MB, do not use it casually) |
| `--template room\|empty` | `room` | `room` ships a small room; `empty` gives you only a minimal skeleton |
| `--force` | off | delete and recreate the target directory if it already exists |

---

## Step 3: What Each Generated File Does (5 minutes)

Open the `mod directory` printed above with **Notepad** or **VS Code**; you will see:

```
mod.json                                  description (Neutraled uses it to recognize this as a chapter)
README.md                                 quick-reference notes for your chapter (generated by the scaffold)
data\
  data.win                                ★ chapter base (a copy of official chapter 1's original data, 12 MB)
gml\
  main.gml                                ★ entry script: runs once when the game enters this chapter
  ch_<slug>_hooks.gml                     attaches event callbacks (called once by the entry script, then again by the live bridge; de-duplicated per frame)
  ch_<slug>_frame.gml                     runs every frame (detects "walked out of the room" and "interaction key pressed")
  ch_<slug>_draw.gml                      ★ draws the HUD (the panel in the bottom-right corner)
scripts\
  ch_<slug>_live.lua                      only 2 lines: attaches the subscription once more inside live's on_init (optional, see below)
files\
  Neutraled\kristal-maps\
    ntl_<slug>_room.png                   room background (drawn by the scaffold's code; runs without any art assets)
    ntl_<slug>_room.map.json              the room's collision, spawn point, signboards, and exit definitions
```

Their relationship in one sentence:

* `main.gml` only does "preparation": sets a few globals → `ntl_player_test("map id")` puts the player into the room →
  calls `..._hooks.gml` to attach the other two scripts to **every frame** and **every frame's draw**;
* `..._frame.gml` is "logic": reads the player's coordinates, writes the log, evaluates the objective;
* `..._draw.gml` is "the visuals": draws text. **If you want to change the words on screen, change this file.**
* `..._live.lua` is "the little bridge that re-attaches subscriptions" (**optional**): because it is a **Lua** file, you may wonder why it is mixed in —
  see the "why is there also a Lua file" section below. You do not need to touch it.

> **Why do the file names carry ch_<slug>?** In GML the script name = the file name. The scaffold puts the short code into the file name,
> so that your scripts cannot collide with the game's own scripts (or another mod's).

> **Chinese text warning**: the game's main font has only 96 ASCII glyphs, so Chinese renders as nothing at all. The template already switches to
> Neutraled's bundled CJK font via `asset_get_index("ntl_font_cjk")`, and **re-sets it before every draw call**.
> Do the same when you add your own drawing code.

> **How do you know the callbacks are really attached?** Each script writes a self-check line to the log (log paths are in step 7):
> `main.gml` and `..._hooks.gml` write "attach callbacks: on_frame=0 (script …), on_draw=0 (script …)" — **a number of -1 means it did not attach**
> (`ntl_hook()` leaves traces too: on success it prints `[hook] [subscribe] on_frame (subscriber 1)`, on failure `[hook] [subscribe failed] …`);
> `..._live.lua` writes "live bridge: ch_<slug>_hooks() -> 1" (`-> 1` means both callbacks are attached);
> `..._frame.gml` and `..._draw.gml` each write one line, "frame callback has been called" and "draw callback has been called".
> **Only when you see those last two lines is your visual/logic code really running** (rather than written but never called).

> **Hooks must resolve the script with `asset_get_index` before attaching**: the template writes
> `var _fn = asset_get_index("ch_<slug>_draw"); ntl_hook("on_draw", _fn);`
> If you write the bare script name instead (`ntl_hook("on_draw", ch_<slug>_draw)`), mod scripts compiled on their own may fail to resolve it,
> `ntl_hook` will **silently** return -1 without any message, and your drawing code will never run.

> **Why is there also a Lua file? (fixed 2026-09-26 — it is not a bug workaround)**
> This **used to be** a load-order problem in Neutraled: `api/scr_ntl_init.gml` first runs each mod's entry script
> (line 91, `ntl_run_mods()`, where hooks get attached), and immediately afterwards line 104 calls `ntl_hook_init()`,
> while `api/ntl_hook_init.gml` line 2 at the time was `global.ntl_hooks = ds_map_create();` — **it rebuilt the whole hook table**,
> so the `on_frame`/`on_draw` attached by entry scripts were lost (log: `[hook] 0 hooks registered (0 scripts covered)`).
>
> **This has been fixed** (2026-09-26): `api/ntl_hook_init.gml:9` is now
> `if (!variable_global_exists("ntl_hooks")) global.ntl_hooks = ds_map_create();` (**idempotent creation**),
> `:12-13` uses `global.ntl_hook_reg_keys` to remember "the keys the registry itself occupies", and `:39-50` **resets exactly those slots by key** —
> mod event subscription slots are not among them, so **they are no longer cleared**. When initialization finishes it prints one extra line:
> `[hook] event subscription slots: 1 (from a mod entry script's ntl_hook(), not cleared by initialization)`.
>
> **So the recommended approach now is to attach directly in the entry script (or in the hooks script it calls)**:
> ```gml
> ntl_hook("on_frame", asset_get_index("ch_<slug>_frame"));
> ntl_hook("on_draw",  asset_get_index("ch_<slug>_draw"));
> ```
> `gml/ch_<slug>_hooks.gml` in the generated template does exactly this (the entry script calls it once).
>
> **So is `scripts/ch_<slug>_live.lua` still needed?** Yes, but it is no longer required to work around a bug; it serves two purposes:
> ① compatibility with old api artifacts from **before 2026-09-26** (only old versions cleared subscription slots, and logs from then have no `event subscription slots` line);
> ② the live runtime broadcasts `on_init` several times (real-machine log `[live] [Step] on_init broadcast`), and when the live side reloads scripts
> this path re-attaches the subscriptions. Attaching through both paths at once does not run twice — callbacks are de-duplicated per frame by frame number.
> If you do not want it: delete the `scripts/` directory and the `scripts` section of `mod.json`; the chapter still works (provided the api is a post-09-26 version).
> **The callback code is still all GML**; this Lua file is only a fuse for "when to re-attach".
>
> **⚠ Each callback must use its own de-duplication variable** (the scaffold has already split them for you: `global.ntl_ch_<slug>_lastf` for the frame callback,
> `global.ntl_ch_<slug>_lastd` for the draw callback). If you take a shortcut and share one de-duplication variable between the two callbacks, this happens:
> in the same frame **Step (the frame callback) runs first** and sets it to the current frame number, then immediately **Draw (the draw callback) runs** and, seeing the same frame number, assumes
> "this frame already ran" and returns — the result is **the draw callback never executes even once**, the panel never appears, and the log never contains
> the "draw callback has been called" line. The scaffold hit this trap, which is why the template carries a comment warning about it.
>
> **When adding your own callbacks**: just write the code into `gml/ch_<slug>_frame.gml` (every frame) or `gml/ch_<slug>_draw.gml` (draw)
> — both lines are already wired up. You can also write
> `ntl_hook("on_frame", asset_get_index("ch_<slug>_frame"))` directly in `main.gml` (the recommended approach since 2026-09-26;
> attaching through both it and the hooks script does not run twice, because callbacks are de-duplicated per frame).

---

## Step 4: Deploy into the Game (3 minutes)

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --deploy --chapter root --force
```

(**Close the game before running this**, otherwise the exe is in use and the command errors out.)

Once you see these lines, it worked:

```
===== Parallel timelines / referenced chapters: 1 =====
--- timeline:9:ntl_chapter_<slug>:<slug> "My Room" <- bundled data (runtime files taken from chapter1) + 1 mod ---
  Runtime files copied: 43
  [saves] Independent save name: DELTARUNE -> DRTL9_xxxxxxxx (FileName + Name)
  Save directory junction: %LOCALAPPDATA%\DRTL9_xxxxxxxx -> ...\Neutraled\saves\DRTL9_xxxxxxxx
  Chapter registry: 10 entries -> ...\Neutraled\chapters.json
===== Timeline deployment complete: 1/1 =====
```

This deployment **does three things**:

1. It creates a **new chapter directory** in the game root (named like `ntl_timeline_9_...`) with its own `data.win`;
   the directory name must contain the word `chapter`, otherwise the game thinks it is still in the main menu.
2. It writes the new chapter into `Neutraled\chapters.json` (the in-game chapter list reads this file).
3. It prepares an **independent save directory** for this chapter (so your chapter's saves never mix with official chapters).

> **After every change to `gml/` or the map, run this command again**, otherwise the game will not show the changes.

> **Do you still need to always add `--force`? Not any more (since 2026-09-28)** The signature used by deployment's "skip when nothing changed" includes,
> besides the mod's id + version + base data.win fingerprint, **the relative path + size + modification time of every file in your mod directory**
> (including `gml/*.gml`, maps, `ref/data.win`; it automatically excludes `.backup*`/`*.bak*`/`.tmp`/`bin`/`obj`, otherwise backups written by deployment itself would change the signature every round).
> So after editing a script, plain `--deploy` redoes the work; you only need `--force` when "the signature did not change but you want a rebuild anyway".
> (Early versions' signatures did not include `gml/*.gml`, and at that time you really did have to keep adding `--force` — that experience is now outdated.)
> Parallel timeline sub-artifacts are likewise skipped by signature; to force-rebuild those too, add `--force-timelines`.

---

## Step 5: See It in the Game (3 minutes)

First make sure no other DELTARUNE is running, then **you must launch from Steam** (double-clicking the exe directly may fail to start):

```powershell
Start-Process 'E:\DELTARUNE.url'
```

After dismissing the intro screen you are at the **chapter selector**; operate it with the keyboard:

| Key | Action |
|---|---|
| ↑ / ↓ | switch to another chapter on the same page |
| ← / → | flip pages (7 chapters per page) |
| Enter or Z | start the selected chapter |

**Once you see this, it worked**: a small gray-blue room appears on screen, with a translucent panel in the bottom-right corner that reads

```
<your chapter name> · Neutraled custom chapter
frame 123    map ntl_<slug>_room    order <order number>    base <base chapter number>
Arrow keys / WASD to move     E / Z to interact     F2 for console
Try walking out through the golden gap in the right wall  →
x=100 y=100   interactions 0   nearest object Spawn
edit gml/ch_<slug>_draw.gml to change this HUD    log %LOCALAPPDATA%\DRTL*\Neutraled\dr-api.log
```

> The above is only an example: **the chapter name** is whatever you passed to `--new-chapter`, and `order` / `base`
> correspond to the "order number" and the official base chapter it uses in the step 4 output.

> **Too lazy to click through the selector?** Open `Neutraled\config.json` (the one in the **game root**), put these two lines in, and the game will go straight into your chapter on launch
> (copy `<chapter id>` from `Neutraled\chapters.json`; it looks like `timeline:9:...`):
> ```json
> "auto_skip_selector": true,
> "auto_chapter_id": "<chapter id>"
> ```
> No manual sync needed after editing: at startup the game mirrors the game-root copy into the save area `%LOCALAPPDATA%\DELTARUNE\Neutraled\config.json`.
> The chapter selector runs inside the **root artifact, which carries the GameMaker file sandbox**, so it can only see the save-area copy (for the full story of the two copies see
> "the two copies of config.json" in [MANAGE.md](MANAGE.md)).

---

## Step 6: Change One Line of Text That Is Yours (5 minutes)

Open `gml\ch_<slug>_draw.gml` in Notepad and find this line (around line 26):

```gml
draw_text(24, 346, "My Room · Neutraled custom chapter");
```

Change the text inside the quotes to whatever you want, for example:

```gml
draw_text(24, 346, "This is my first chapter — hello, world!");
```

**Save**, close the game, run the deploy command from step 4 again, and re-enter the chapter → the text is now yours.

> Want to change numbers, colors, or add a line? Try it all in this file. Breaking it is fine: `--new-chapter ... --force`
> regenerates a clean copy (it overwrites all your changes, so back them up).

---

## Step 7: Walk Out of the Room (3 minutes)

Hold **→** (or `D`) and keep walking right. There is a **golden gap** in the middle of the right wall; once you pass through it:

* the hint line in the bottom-right corner turns green: `>>> You left the room! Stand at the exit and press E to finish this chapter`;
* at the same moment the game takes a screenshot of itself and writes a line to the log.

Stand at the exit and press **E** (or `Z`) → the hint becomes `★ Done: left the room (x reached 602) and pressed E at the exit`.

**Where is the evidence:**

| Item | Location |
|---|---|
| Log | **the chapter's own log**: `%LOCALAPPDATA%\DRTL<order number>_<short code>\Neutraled\dr-api.log` (that is your save directory; if unsure which one, look for the newest `DRTL*` folder under `%LOCALAPPDATA%`). Root/selector-phase logs are in `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` |
| Screenshots taken by the game | in your chapter's **save directory** (`...\Neutraled\saves\DRTL9_xxxxxxxx\`), named `ch_<slug>_out_of_room.png`, `ch_<slug>_done.png` |
| In-game console | press **F2** to open/close (you can type commands and view the log) |

The log should contain these two lines:

```
[chapter] [My Room] player left the room @(610,220)
[chapter] [My Room] ★ done: left the room and interacted at the exit (ntl_<slug>_room)
```

---

## Step 8 (Optional): Use Something Ready-Made as the Base

### A. Use an **official chapter** as the base

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter "My Second Chapter" --chapter chapter2 --slot 10
```

Only the base data changed (`--chapter chapter2`); the gameplay, room, and scripts are exactly the same.

### B. Fork from an **installed mod chapter**

First see what can be forked:

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter help
```

Then (the `--fork` flag switches to fork mode automatically):

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter "My Fork" --fork AutoTest:Neutraled:chapter1
```

It copies that chapter's `mod.json / gml / sprites / sounds / data` wholesale, changes the id / name / author,
and keeps its own `data.win` (so the forked chapter has **the same content as the original but the two do not affect each other**).

### C. Overlay onto **official chapter N** (no new chapter entry)

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter "My Patch" --mode overlay --chapter chapter3
```

`overlay` mode does not create a new chapter; instead it makes the scripts **take effect inside official chapter 3** (`.\ntl-gui.exe --deploy --chapter chapter3 --force`).
In this case the template's HUD is drawn on top of the official chapter, which is how you make mods that "reshape an official chapter".

---

## Troubleshooting Table (look it up)

| Symptom | Cause | What to do |
|---|---|---|
| My chapter is **not** in the chapter list | not deployed / deployment failed | rerun step 4; check whether your name is in `Neutraled\chapters.json` |
| Entering the chapter gives a **black screen or no response** | the map did not make it into the artifact directory | check whether `ntl_<slug>_room.png` and `.map.json` exist under `<game root>\ntl_timeline_*\Neutraled\kristal-maps\` |
| The panel does not appear but the game is playable | the scripts did not make it into data.win | the deployment log should say `mod scripts: 4 (entry: main)`; if it says 0, the `gml/` location is wrong (they must be inside the `gml/` subdirectory) |
| The room is walkable but **neither the panel nor the self-check log appears** | the callbacks were not attached (scripts did not make it into the artifact, or `asset_get_index` failed to resolve them) | search the log for `attach callbacks: on_frame=` and `[hook] [subscribe]`: a number of `-1` means it did not attach. ★ If the log contains `[hook] 0 hooks registered (0 scripts covered)` and **no** `[hook] event subscription slots: N …` line, the deployment uses an api from **before 2026-09-26** → rerun step 4 (add `--force`); if you cannot redeploy in time, fall back to the Lua bridge via the `"scripts": { "on_init": "scripts/ch_<slug>_live.lua" }` entry in `mod.json` |
| Chinese renders as boxes/blank | the CJK font was not switched to | call `draw_set_font(asset_get_index("ntl_font_cjk"))` before every `draw_text` |
| Script changes have no effect | not redeployed | close the game → rerun step 4 |
| `--deploy` reports a file-in-use error | the game is still running | close the game |
| Generation reports "directory already exists" | a chapter with the same name already exists | add `--force` (**it deletes the original directory**) |
| Chapter order-number conflict | two chapters used the same `--slot` | use a different number, or omit `--slot` entirely (it takes max +1 automatically) |
| The log **stops growing** while the game is still alive | another script reads this log file every few seconds | `global.ntl_log_ok` in `api/ntl_log.gml` is a **one-shot switch**: after a single failure to open the file, all later logs go to debug output only and are never written to the file. When writing automated tests, read the log with shared access (`[IO.File]::Open($p,'Open','Read','ReadWrite')`), or simply do not read it |
| No idea what went wrong at all | — | start with the log `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` (inside a chapter, read the copy in the save directory, see step 7; you can also view it in-game with **F2**) |

Log paths (copy these two snippets if you cannot remember them):

```powershell
# log for the root / chapter-selector phase
notepad "$env:LOCALAPPDATA\DELTARUNE\Neutraled\dr-api.log"

# log inside your own chapter (it switches to the save directory as soon as the chapter starts)
gci "$env:LOCALAPPDATA\DRTL*\Neutraled\dr-api.log" | sort LastWriteTime -Desc | select -First 1 -Expand FullName
```

---

## Cheat Sheet: Commands to Type for One Chapter

```powershell
cd E:\steam\steamapps\common\DELTARUNE\Neutraled

# 1. generate (do this only once)
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-chapter "My Room" --author YourName

# 2. after changing gml/ or the map: deploy (run with the game closed)
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --deploy --chapter root --force

# 3. launch the game
Start-Process 'E:\DELTARUNE.url'
```

---

## Appendix: What the Scaffold Actually Does (read this if you want the internals)

1. It creates a directory at `Neutraled\mods\<chapter name>\<author>\chapter<N>\`.
   * the leaf directory name **must** be `chapter1`~`chapter7`, or `root` (which only affects the chapter selector/root process).
     ⚠ the leaf name = **which artifact this mod goes into** (`root` is a target name, **not** a wildcard meaning "applies to all chapters"):
     the builder matches exactly on `effChapter == target name` (`builder/Mods.cs:357-359`; legal leaves are in `builder/Mods.cs:454-456`),
     and the runtime looks up `mods/<mod>/<author>/<target>/mod.json` by the same target name (the artifact scope is written to `Neutraled/scope.json` in the artifact directory);
   * the `chapters` declaration in `mod.json` is written as a **timeline entry**:
     ```json
     { "timeline": true, "order": 9, "name": "My Room", "slug": "c3a8e36c4" }
     ```
     It tells Neutraled "this is a parallel chapter with its own saves and its own data.win".
2. It copies a set of **official vanilla data** to `<mod>\data\data.win`.
   Neutraled looks for bundled data in this order: `data/<chapter name>/data.win` → `data/data.win`. The scaffold always uses the latter,
   so **changing the chapter's display name will not lose the data**.
3. It expands the template's `*.tmpl` files (replacing placeholders such as `{{NAME}}`, `{{SLOT}}`, `{{PREFIX}}`) into real files.
   Placeholders in file names are replaced too — that is where `{{PREFIX}}_frame.gml.tmpl` → `ch_xxxx_frame.gml` comes from.
4. It generates the room background and the map JSON, **written to two places at once**:
   * `<mod>\files\Neutraled\kristal-maps\` (deployment copies this whole tree into the chapter artifact directory ← this is the one that actually takes effect)
   * `<Neutraled>\kristal-maps\` (for looking at the map manually during development)
5. The generated entry script carries a **guard**:

   ```gml
   if (string_pos("ntl_timeline_", string_lower(string(working_directory))) <= 0) { ... exit; }
   ```

   because the same-named `gml/*.gml` gets injected into **the official chapter** during `--deploy-all`;
   the guard ensures it initializes only in "its own chapter artifact" and never messes up the official chapter.

6. (read this when you want to call an API halfway through) **Neutraled's host interface takes its arguments as an array**, not varargs:

   ```gml
   ntl_call_host("set_lang_string", ["ui.probe", "PROBE-ZH"]);   // ✓ correct
   ntl_call_host("set_lang_string", "ui.probe", "PROBE-ZH");     // ✗ silently all empty, and no error
   ```

   The prototype is at `api/ntl_call_host.gml:2-5`: `argument[0]` is the function name and `argument[1]` is the argument **array**. Writing varargs makes
   `array_length` return 0, so every dispatch arm receives empty arguments and the log looks like "the call succeeded".

7. Why the generated output contains a Lua file (history + current state): before 2026-09-26, line 2 of `api/ntl_hook_init.gml` would
   **unconditionally** rebuild `global.ntl_hooks`, discarding all subscriptions attached by entry scripts (`ntl_run_mods()` is at `api/scr_ntl_init.gml:91`,
   `ntl_hook_init()` at `:104`). That function is now idempotent: `:9` creates the table only when it does not exist, `:12-13` records keys,
   `:39-50` resets exactly those keys — **attaching directly in the entry script is the recommended path**; the Lua bridge is kept only for compatibility with old api artifacts
   and for re-attaching subscriptions on live reload (per-frame de-duplication guarantees it does not run twice). Relevant source locations: `api/ntl_hook_init.gml:9/12-13/39-50/119-120`,
   `api/ntl_hook.gml:18` (subscription traces), `api/scr_ntl_init.gml:91` (`ntl_run_mods()`), `:104` (`ntl_hook_init()`),
   `api/ntl_live_init.gml:114` (needs the `scripts` key), `:123` (mod directory), `:145` (`on_init`),
   `api/ntl_live_emit.gml:28` (`dir + relative path`), `api/ntl_call_host.gml:336` (fallback for Lua calling arbitrary GML scripts).
