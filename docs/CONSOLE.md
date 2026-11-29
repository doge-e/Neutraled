# Console (CONSOLE)

> **Open/close**: `F2` toggles it; `Esc` also closes it. The console does not pause the game (use `pause` if you need a pause).
> **This document has been fully checked against the source (2026-09-28)**: it matches the registry in `api/ntl_console_cmds_builtin.gml` entry by entry — **64 built-in commands / 6 categories** (info 14 · state 9 · action 11 · power 5 · debug 16 · auto 9); the "41 built-in / 5 categories" written in older versions is a stale number (re-checked 2026-09-29: the registry actually has **64**, one more than on 09-28, `dry`).
> Reference code: `api/ntl_console_exec.gml` (dispatch), `api/ntl_console_cmds_builtin.gml` (registration), the various `api/ntl_console_*.gml` (implementation), `api/ntl_i18n_init.gml` + `api/ntl_i18n_out.gml` (text/usage).

---

## 1. Hotkeys and Interaction

| Action | Key | Notes |
|---|---|---|
| Toggle the console | `F2` | While open, game input is blocked (no accidental game key presses) |
| Close the console | `Esc` | Same meaning as `quit` (**closes the console only, does not quit the game**) |
| Execute the input line | `Enter` | Empty lines are ignored |
| Scroll | `↑` / `↓` | One line; `Shift+↑/↓` scrolls 10 lines |
| Page | `PgUp` / `PgDn` | 14 lines |
| First/last | `Home` / `End` | Jump to the earliest / back to the bottom (returning to the bottom resumes auto-follow) |
| Wheel | mouse wheel | 3 lines per notch |
| History | `Ctrl+↑` / `Ctrl+↓` | The last 100 entries, persisted in `Neutraled/console-history.txt` |
| Completion | `Tab` | See "Known Limitations" below |
| Help | `F1` | Equivalent to typing `help` |
| Delete | `Backspace` | Hold to delete repeatedly |

- **Coloring**: `[error]` in red, `[warning]` in yellow, the echoed command after `> `, and `==` category headings each have their own color.
- **Status indicator**: `[scrolled lines/max lines]` in the top-right corner; it turns green when you are back at the bottom.
- **When a filter is active** the title bar appends `[filter: xxx]`.
- The output buffer holds **400 lines** (source `api/ntl_console_log.gml:49-56`); beyond that the oldest lines are dropped and the **number of dropped entries** is recorded in `global.ntl_console_dropped` (shown in the title line and in the header of a `save` export, so that an export is never unknowingly truncated); `style lines <5-30>` controls the number of visible lines.

**Known limitation (Tab completion)**: the completion logic lives in `api/events/Step_1.gml` (console input handling) and walks the registry taking the **first** prefix match — when several candidates share a prefix (for example `s` matching `save/style/saves/setvar/...`) the result depends on `ds_map` key order and may be unstable; with a single candidate it works. The suggested fix is in §10 "Known Limitations / Open Questions" of this document.

---

## 2. Input Parsing Rules

1. **Command and arguments**: split at the first space. `spawn obj_kris 100 200` → command `spawn`, arguments `obj_kris 100 200`.
2. **Case-insensitive** (since 2026-09-28): `Mods` and `HELP` are automatically corrected to lowercase and executed, with one hint line echoed back:
   ```
   > Mods
command names are case-insensitive: Mods → mods
12 mods loaded / 30 installed on disk
   ```
   (Applies to built-in commands only; mod commands carry a `modid:cmd` prefix, whose case is decided by the mod and is not corrected.)
3. **Alias expansion**: aliases registered with `alias` are expanded before dispatch; `;` separates several commands.
4. **Unrecognized input** yields 4 hint lines + **a closest-command suggestion**, and is **not implicitly evaluated** (the only evaluation entry points are `eval` / `exec`):
   ```
   > profle
[unknown command] profle
  · type help to see the command list
  · mod commands carry a prefix, for example mymod:cmd
  · to evaluate an expression use: eval profle
  · did you mean profile?
   ```
5. **Delayed execution**: `sleep <frames> <command>` queues the following command in the delay queue (driven every frame by `api/ntl_console_power_tick.gml:19-41`) without blocking the game.
6. **Destructive commands require a second confirmation** (since 2026-09-28):
   - `destroy <object>` → only reports the count and how to confirm; only `destroy <object> yes` really destroys;
   - `crash` → only prints a hint; only `crash yes` or `crash 1|2|3` really triggers a crash.
   These two commands also need `yes` inside scripts (`.ntlcmd`).

---

## 3. Command Ledger (64 commands / 6 categories)

Use `cmds` to see all of them (the total and the category count are reported up front), `cmds <category>` to see one category only, and `help <command>` for the usage of a single command.

### Info (14)

| Command | Usage | Notes |
|---|---|---|
| `help` | `help [command name]` | Command list / the usage of one command (fuzzy matching supported) |
| `cmds` | `cmds [category]` | List all commands by category |
| `version` | — | Show the Neutraled version |
| `mods` | `mods [keyword]` | **List the mods loaded by this build (Id/Name/version) + the number of installed directories** |
| `hooks` | — | List all hooks (script/built-in/object events) |
| `api` | `api <keyword>` | Search game assets (scripts/objects/sprites/sounds) |
| `vars` | `vars [prefix]` | List known global variables and their current values |
| `profile` | — | Performance statistics (frame rate/cache/hooks/objects) |
| `timing` | — | Uptime and frame time |
| `modinfo` | `modinfo <name or Id fragment>` | Detailed information about one mod (including its disk directory and live-layer info) |
| `res` | `res [untrack <category> <id>]` | Resource monitoring report (dynamic sprites etc.; `res untrack` unregisters one) |
| `whatis` | `whatis <name>` | Look up a name: game asset / mod namespace / built-in API |
| `save` | `save [name]` | Save the console output to `Neutraled/logs/<name>.txt` |
| `style` | `style lines <5-30> \| alpha <0.3-1.0>` | Console appearance (visible lines/opacity) |

### State (9)

| Command | Usage | Notes |
|---|---|---|
| `room` | — | Current room information (name/size/instance count/number of object kinds) |
| `inst` | `inst [object name]` | Instance statistics (counted per object) |
| `objs` | `objs [keyword]` | List all object names in the current room (filterable) |
| `flags` | `flags [start] [count]` | View the `global.flag` array (20 entries by default, with the total and a paging hint) |
| `player` | — | Player position and facing |
| `maps` | `maps [keyword]` | List the available Kristal maps (filterable) |
| `saves` | — | List save snapshots (the latest 20) |
| `cache` | — | Deployment cache status |
| `world` | — | Kristal world status |

### Action (11)

| Command | Usage | Notes |
|---|---|---|
| `goto` | `goto <1-7>` | Jump to the given chapter |
| `loadmap` | `loadmap <map name>` | Load a map and place the player |
| `spawn` | `spawn <object> [x] [y]` | Create an object instance (room centre by default) |
| `destroy` | `destroy <object> yes` | Destroy all instances of an object (**look at the count and confirm first**) |
| `setvar` | `setvar <object> <variable> <value>` | Change any variable of any instance (when more than one instance of the kind exists it warns that only the first one was changed) |
| `setflag` | `setflag <index> <value>` | Set a game flag (out of range reports the current length) |
| `screenshot` | `screenshot [name] [delay seconds]` | Screenshot into the game save directory (with a delay you can capture a frame that only appears after a few seconds) |
| `reload` | — | Hot-reload the live scripts |
| `clear` | — | Clear the console output |
| `quit` | `quit` | Close the console (**does not quit the game**; to quit the game, close the window) |
| `dry` | `dry [on\|off\|status]` | **Dry-run** switch for destructive commands (see the "dry" section at the end) |

### Power (5)

| Command | Usage | Notes |
|---|---|---|
| `speed` | `speed <multiplier>` | Game speed multiplier (0.25–8); `speed` shows the current value, `speed 1` restores it |
| `warp` | `warp <room name>` | Jump straight to any room (more aggressive than the `goto` chapter), with a clear error when the room does not exist |
| `hp` | `hp [value]` | View/set the player's HP (automatically probes the HP variable; if it cannot find it, it says so instead of guessing) |
| `god` | `god` | Invincibility toggle (HP refilled every frame) |
| `freeze` | `freeze <object\|global> <variable> [value]` | Locks a variable to a value every frame (no value = lock the current value); `freeze list` / `freeze clear` |

### Debug (16)

| Command | Usage | Notes |
|---|---|---|
| `pause` | — | Freeze the game logic (the console still works) |
| `resume` | — | Resume the game logic |
| `step` | `step [frames]` | Advance a single frame while frozen |
| `dump` | `dump [name]` | Export a snapshot of the current room to `Neutraled/logs/` |
| `watch` | `watch <object> <variable> [frames]` | Track an instance variable frame by frame and write it to the log (without flooding the screen) |
| `crash` | `crash yes` (or `crash 1\|2\|3`) | Deliberately trigger a runtime error (to verify crash isolation, **requires confirmation**) |
| `eval` | `eval <expression>` | Evaluate a Lua expression, e.g. `eval 1+2`, `eval Kristal.getFlag("x")` |
| `exec` | `exec <code>` | **Execute a piece of Lua code** (may be several statements; unlike eval it does not evaluate a result) |
| `err` | `err [clear]` | Show/clear the recent Lua errors (at most 10) |
| `ctx` | — | Current execution context (which mod / which event) |
| `trace` | `trace on\|off` | Toggle Lua statement-level tracing |
| `log` | `log <text>` | Write one line to the log |
| `budget` | `budget [value]` | View/set the Lua execution budget |
| `lang` | `lang zh\|en\|auto` | Switch the language |
| `filter` | `filter all\|error\|warn\|cmd` | Log filtering (show only one kind of output) |
| `timeit` | `timeit <command>` | Execute a command and show how long it took |

### Automation (9)

| Command | Usage | Notes |
|---|---|---|
| `run` | `run <script path>` | Execute a command script file (`.ntlcmd`) |
| `batch` | `batch <script path>` | Same as run |
| `alias` | `alias <alias> <command>` | Define a command alias (`;` separates several) |
| `bind` | `bind <key name> <command>` | Bind a command to a key (effective while the console is open) |
| `macro` | `macro start\|stop\|play\|show` | Record/play back a command sequence |
| `sleep` | `sleep <frames> <command>` | Execute a command after a delay (reuses the delay queue; the game does not stutter) |
| `loop` | `loop <times> <command>` | Repeat a command N times (capped at 1000) |
| `autorun` | `autorun [file]` | Execute the startup script (`Neutraled/autorun.console` by default) |
| `hist` | `hist [clear\|save]` | View/clear/export the command history |

### Mod-Defined Commands (mod)

Commands registered by a mod with `ntl_console_register_mod(...)`; the player must type them with the namespace prefix `modid:cmd` (see §6). `cmds mod` shows this category only.

---

## 4. Output Samples of a Few Key Commands

**`mods` (user-reported symptom: previously it listed only 1)** — it now reads the manifest this build actually loaded, `<run directory>Neutraled/mods.json`, and reports the on-disk install count at the same time:

```
> mods
12 mods loaded / 30 installed on disk
  1. Deltarune 60 FPS  [converted.deltarune_60_fps.badartadventure]  v2.0.0
  2. 60fps_layer  [layer.60fps_layer.badartadventure]  v1.0.0
  3. DOJO  [converted.dojo.xanzo1]  v0.1.0
  ...
runtime script layers (live): 1
  [live/] xxx
single mod details: modinfo <name or Id fragment>
```

- When the manifest has more than 30 entries only the first 30 are shown, with the hint `…… N more not shown (filter with mods <keyword>)`.
- `mods dojo` lists only entries whose name/Id/version contains `dojo`.
- When this build has no `mods.json` (an old build / an external chapter exe) it falls back to: `this build has no mods.json (old build/external exe): can only list the 30 installed directories`.

**`modinfo` (it previously could not find loaded mods)**: `modinfo dojo` now queries the loaded manifest first (printing display name/Id/version/disk directory) and then lists the live layer and this mod's hooks.

**`flags` (with the total and a paging hint)**:

```
> flags
global.flag[0..19] / 1024 in total
flag[0] = 0
...
  continue with: flags 20 20
```

**`cmds` (reports the total up front)**:

```
> cmds
64 commands in total / 6 categories (see one category: cmds <category>)

== Info (14) ==
  api   api <keyword>
      search game resources (scripts/objects/sprites/sounds)
...
64 commands in total
hint: help <command> for detailed usage; mod commands carry a prefix such as mymod:cmd
```

**`destroy` / `crash` (second confirmation)**:

```
> destroy obj_darkcontroller
this destroys 6 obj_darkcontroller instances (cannot be undone). To confirm, type again: destroy obj_darkcontroller yes

> crash
crash deliberately crashes the game (to test crash isolation). To confirm, type again: crash yes (or crash 1|2|3)
```

---

## 5. Script Automation

#### Script Format (`.ntlcmd`)

```
# lines starting with # or // are comments
log ===== automation start =====
version
profile
goto 4
sleep 60 screenshot after_load
exec ntl_console_log("from a script")
```

#### Path Resolution Order

1. An absolute path / a path relative to the game directory
2. `Neutraled/scripts/<name>`
3. `scripts/<name>` inside the current mod directory

(When the extension is omitted, `.ntlcmd` is appended automatically; the per-file limit is 500 lines)

#### Example

```
> run demo          # execute Neutraled/scripts/demo.ntlcmd
```

#### Aliases and Bindings

```
> alias ff goto 4; sleep 60; screenshot    # define an alias (; separates several commands)
> ff                                        # execute it
> bind F5 profile                           # F5 triggers profile
> bind F6 reload                            # F6 hot-reloads
```

#### Macro Recording

```
> macro start      # start recording (subsequent commands are recorded)
> goto 4
> profile
> macro stop       # stop
> macro show       # show the contents
> macro play       # play back
```

#### Startup Script `autorun`

Put it in the save area as `Neutraled/autorun.console`; it **runs automatically when the game starts** (each line is fault-tolerant: one failure does not crash the game and is written to the log).

```text
# example: enter the game, wait 7 seconds, probe HP, export a snapshot
goto 1
sleep 420
hp
dump ingame
save ingame
```

- `sleep <frames>` queues the **following commands** in the delay queue and runs them when due (it works in the interactive console too);
- `save <name>` exports all console output to `Neutraled/logs/<name>.txt`; when troubleshooting, just send this file;
- Note: **switching chapters = a new process**, so delayed commands queued in the root process die with that process; to verify inside a chapter, deploy that chapter and let it start itself.

---

## 6. Adding Commands from a Mod

#### Registration (in the mod's `main.lua`)

```lua
ntl_console_register_mod(
    "heal",                               -- command name
    "restore the whole party to full HP", -- description
    "console/heal.lua",                   -- handler script (relative to the mod directory)
    "mymod:heal [character]"              -- usage hint
)
```

Players can then type `mymod:heal` / `mymod:heal susie`, and use `help mymod:heal` to look up the usage.

#### Handler Script (`console/heal.lua`)

```lua
-- arg is the text after the command name (a string); args is the split argument table
ntl_console_log("restoring...")

local target = "kris"
if arg ~= nil and arg ~= "" then target = arg end

-- you can call the ready-made built-in commands (equivalent to the player typing them)
ntl_console_exec("player")
ntl_console_exec("screenshot heal_done")

-- you can also use the ready-made API
local inst = ntl_inst_find("obj_kris")
if #inst > 0 then
    ntl_inst_set(inst[1], "hp", 999)
end
```

#### Scope Isolation

| What mod A registers | What mod B registers | Result |
|---|---|---|
| `a:heal` | `b:heal` | No conflict, each is independent |
| `a:info` | — | Only A has info |

(Built-in commands never carry a prefix, so a mod cannot override `help` / `mods` etc.)

---

## 7. A Mod Calling Existing Commands

```lua
ntl_console_exec("profile")            -- execute one console command
ntl_console_exec("goto 4")
ntl_console_exec("spawn obj_kris 100 200")
ntl_console_run("demo")                -- execute a command script file
ntl_console_log("my mod is doing things")  -- write a line to the console (the player sees it with F2)
```

Typical usage (an automated self-check):

```lua
function run_selftest()
    ntl_console_log("===== self-test start =====")
    ntl_console_exec("room")
    ntl_console_exec("profile")
    ntl_console_exec("screenshot selftest")
    ntl_console_log("===== self-test end =====")
end
```

---

## 8. Quick Start

```
Press F2 to open the console

> cmds                  see all commands (64 / 6 categories)
> cmds mod              see only the commands a mod provides
> help goto             look up the usage of goto
> mods                  see the mods loaded by this build
> goto 4                jump to chapter 4
> profile               see performance
> eval 1+2              compute a number
> exec ntl_console_log("hi")   run a piece of Lua
> run demo              run an automation script
> sleep 60 screenshot shot1    screenshot after 60 frames
> alias t profile       define the alias t
```

---

## 9. Summary of the 2026-09-28 Audit Fixes

| Symptom | Fix | Location |
|---|---|---|
| `mods` listed only 1 mod | Reads this build's `Neutraled/mods.json` (`ntl_modmenu_loaded()`) + the on-disk directory count, with keyword filtering and a 30-entry truncation hint | `api/ntl_console_info.gml`, new `api/ntl_console_mod_dir.gml` |
| `modinfo` could not find loaded mods | Query the loaded manifest first, then the live layer | `api/ntl_console_info.gml` |
| `save/style/timeit/hist` worked but were invisible in help/cmds | Registered them (59 → 63; `dry` was added on 2026-09-29 ⇒ now **64**), fully aligned with i18n's `cmd.*` groups (now 64 groups) | `api/ntl_console_cmds_builtin.gml` |
| `exec` and `eval` were the same implementation | `exec` now really executes a Lua code block (`ntl_console_exec_lua`) | `api/ntl_console_exec.gml`, new `api/ntl_console_exec_lua.gml` |
| `sleep` only printed a hint in the interactive console | Really queues the delayed execution | `api/ntl_console_exec.gml` |
| `macro` / `loop` were registered but had no effect | Wrong sub-command name passed at dispatch (`macro_split`/`loop_split`) | `api/ntl_console_exec.gml` |
| `Mods` was case-sensitive with no hint | Retry built-in commands in lowercase + a hint | `api/ntl_console_exec.gml` |
| A mistyped command gave no clue | Closest-command suggestion | new `api/ntl_console_similar.gml` |
| Long lists flooded the screen / no total shown | `cmds/api/vars/inst/objs/maps/saves/flags` got totals, a 40-entry cap, and paging/filtering hints | `api/ntl_console_state.gml` etc. |
| `destroy` / `crash` had no confirmation | Second confirmation (`yes`) | `api/ntl_console_action.gml`, `api/ntl_console_power.gml` |
| `setvar` only changed the first instance without saying so | Explicitly states the instance count | `api/ntl_console_action.gml` |
| `hist` was hard-coded in English | Everything goes through i18n; `hist clear` also writes to disk | `api/ntl_console_exec.gml` |

---

## 10. Known Limitations / Open Questions

1. **Tab completion** with several candidates depends on `ds_map` key order (the logic is in `api/events/Step_1.gml:139-175`). Suggested fix: sort with `ntl_dsmap_keys` first, then collect the candidates by prefix, cycle through them and list them.
2. `ntl_mod_require` (fetching another mod's export table) still reports "called a function that does not exist"; the GML-side dispatch is confirmed to exist (`api/ntl_call_host.gml:93`), and the name resolution in `ntl_lua_ev_stat.gml` still needs investigating.
3. `maps`/`saves`/`cache` use `program_directory` (the game root), so with a deployment where the run directory `working_directory` differs, the files may not be found.
4. Lists such as `inst`/`objs` are capped at 40 entries by default and only hint "narrow it down with a keyword"; there is no `--more`-style paging (`flags` supports paging by start index).

---

### 📄 Related Documents

| Document | Contents |
|---|---|
| `docs/CONSOLE.md` | This file: console commands, interaction and automation |
| `docs/THEMES-LANGS.md` | Chinese/English bilingual support and themes |

### dry — the Dry-Run (Rehearsal) Switch for Destructive Commands

```
dry on      turns dry-run on: destructive commands only report what would happen, the game is not modified
dry off     turns dry-run off; commands execute for real again
dry         shows the current state
```

Commands affected once it is on: `goto` / `loadmap` / `warp` / `spawn` / `destroy` / `setvar` / `setflag`.

- In dry-run **arguments are still validated**: `warp nonexistent` still reports "room does not exist", and `spawn no_such_obj` still reports "object does not exist".
- Dry-run only prints `[dry-run] would execute: …` and changes not a single byte of game state; `setvar` / `setflag` also report the **original value**.
- `destroy` under dry-run only reports the count and does not need `yes` (it will not really destroy anything anyway).
- While it is on, the console title bar permanently shows `[dry-run]`, so you do not mistake it for broken commands.
- Typical usage: try the command under dry-run first to confirm its syntax and impact, then `dry off` and execute for real.
