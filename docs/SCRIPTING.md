# Scripting and Interop (SCRIPTING)

> **This page contains** (in order):
> - [Cross-Mod Interop Fully Wired Up (2026-09-21 afternoon)](#cross-mod-interop-fully-wired-up-2026-09-21-afternoon) — cross-mod interop API
> - [Neutraled Lua Development Guide](#neutraled-lua-development-guide) — Lua mod development guide
> - [Neutraled Live Script (Runtime Mods)](#neutraled-live-script-runtime-mods) — Live Script runtime mods

## Cross-Mod Interop Fully Wired Up (2026-09-21 afternoon)

> Your core requirement (user, originally in Chinese): "a mod must also be able to fully control, or freely interop with, any mod it does not conflict with."
>
> **It is now implemented.**

---

### Measured Evidence (running in game)

```
[InteropB] ========== interop acceptance ==========
[InteropB] [1/6] fetch exports       OK
[InteropB] [2/6] call function       add(20,22)=42
[InteropB] [3/6] call with args      greet=Hello, world
[InteropB] [4/6] read constant       VERSION=1.2.0
[InteropB] [5/6] shared bus          =100
[InteropB] [6/6] event listener      OK version=1.2.0
[InteropB] ========== acceptance done ==========
```

**Two independent mods, calling each other's functions, reading constants and listening to events.**

---

### The Real Root Cause: ntl_lua_fn_new Forgot to Register the Function

```gml
// before the fix
var _fn = ds_map_create();
ds_map_add(_fn, "_ntlfn", 1);
return _fn;                    // not registered!

// after the fix
var _fn = ds_map_create();
ds_map_add(_fn, "_ntlfn", 1);
ntl_lua_table_register(_fn);   // the key step
return _fn;
```

#### Why It Was Hard to Find

For safety reasons (to keep ds_map_exists from throwing a Code Error on an invalid handle),
`ntl_lua_is_fn` requires a value to be registered in the `ntl_lua_tables` registry table before it is treated as a function.

But `ntl_lua_fn_new` used a bare `ds_map_create()` and never registered it.

#### Symptom Chain (everything looks normal, but the result is wrong)

| Step | Symptom |
|---|---|
| 1 | The table really does hold a function (type(a.add) = number) |
| 2 | The is_fn check fails, so the is_real branch is taken |
| 3 | Looks up the __call metamethod, finds none, returns undefined |
| 4 | local sum = a.add(20,22) assigns nil |
| 5 | tostring(sum) sees an undefined variable and falls back to __host:sum |
| 6 | The log shows add(20,22) = __host:sum (looks like a string-concatenation bug) |

---

### Newly Added Interop Capabilities

| API | Purpose |
|---|---|
| ntl_mod_export(name, fn) | Export functions/constants (**functions can be called across mods**) |
| ntl_mod_require(modId) | Get the other mod's export table |
| **ntl_mod_import(modId)** | **New: inject the other mod's API directly into your own environment**, then call fn() directly |
| ntl_mod_emit / ntl_mod_on | Cross-mod event broadcast/listen |
| ntl_shared_set / get | In-memory shared bus |
| **ntl_mod_data_set / get** | **New: persistent shared data** (stored in mods-shared.json) |
| **ntl_mod_ids()** | **New: returns a Lua table** (supports # and ipairs) |
| **ntl_hook_summary()** | **New: hook conflict summary** |
| **ntl_hook_plan(name)** | **New: hook execution plan** (automatic pre→post ordering) |
| ntl_console_register_mod | Mod-registered console commands (with a namespace) |

---

### Automatic Dependency Enablement (builder side)

**Problem**: the player enabled X but forgot to enable the Y it depends on, resulting in a pile of errors.

**Solution**: analyze the dependency graph at deploy time and automatically enable the mods that are depended on.

```
Auto-enabled dependencies: 2
  + FrostveilCore (required by Frostveil)
  + SharedLib (required by FrostveilCore)
Missing dependencies: 1
  ! MyMod requires not.installed (not installed)
```

Supports multi-level dependency iteration + cycle detection.

---

### Automatic Hook Conflict Resolution

**Before**: two mods hooking the same function required manual arbitration.
**Now**: automatic chained execution (pre → original function → post).

```
  [multi-mod] snd_play  <-- Frostveil(pre) + MyMod(post)
5 hooks in total, 1 function modified by multiple mods
(chained automatically, no manual arbitration needed)
```

---

### Complete Capability Matrix

| Need | API |
|---|---|
| A provides a function for B to use | ntl_mod_export + ntl_mod_require / ntl_mod_import |
| A notifies B that something happened | ntl_mod_emit + ntl_mod_on |
| A and B share transient state | ntl_shared_set / get |
| A and B share persistent data | ntl_mod_data_set / get |
| A adds a console command for B | ntl_console_register_mod |
| A and B both modify the same function | Automatic chained execution (ntl_hook_plan) |
| A depends on B | Automatically enable B (AutoEnable) |
| B discovers which mods exist | ntl_mod_ids / ntl_mod_list |

---

### Overview of Fixed Bugs

| # | Bug | Impact |
|---|---|---|
| 1 | ntl_lua_fn_new did not register functions | **All cross-mod function calls broken** |
| 2 | case var returned nil directly | Reported "called a function that does not exist" |
| 3 | ntl_call_host missing _a0/_a1/_a2 | 23 dispatch sites silently failed |
| 4 | Create_0 rebuilt global | Console always blank |
| 5 | Function-key else-if chain | Enter stopped working |
| 6 | ntl_mod_list returned a GML array | Lua's # could not recognize it |
| 7 | console_register_mod read _args[2] out of bounds | Host exception |

---

### Document Index

| Document | Contents |
|---|---|
| docs/SCRIPTING.md | **Complete cross-mod interop guide** |
| docs/CONSOLE.md | Console interaction (scrolling/history/completion) |
| docs/CONSOLE.md | Command system (scope resolution/automation) |
| docs/THEMES-LANGS.md | Bilingual (Chinese/English) |

---

## Neutraled Lua Development Guide

> Neutraled embeds a **Lua interpreter** implemented in pure GML, so mods can be written directly as `.lua` scripts,
> coexisting with NTL Script, sharing the same event loop, and changing game function behavior through the **hook mechanism**.

---

### 1. Quickest Start

Create a live mod inside the mod's chapter directory (**file changes take effect immediately, no need to redeploy data.win**):

```
Neutraled/live/MyLuaMod/
    mod.json
    main.lua
```

`Neutraled/live/MyLuaMod/mod.json`
```json
{
  "name": "MyLuaMod",
  "author": "YourName",
  "version": "1.0.0",
  "scripts": {
    "on_init": "main.lua",
    "on_frame": "tick.lua"
  }
}
```

`main.lua`
```lua
print("Hello from Lua!")
local t = {1, 2, 3, name = "Neutraled"}
print("table length = " .. #t .. ", name = " .. t.name)
```

Finally, add the mod name to `Neutraled/live/index.json`:
```json
{ "mods": ["MyLuaMod"] }
```

**Events**: `on_init` / `on_ready` / `on_frame` (`arg` = frame count) / `on_draw` / `on_room_load` (`arg` = room number) / `on_battle_start` / `on_battle_end`

---

### 2. Language Support

| Category | Supported features |
|---|---|
| **Variables** | Global / `local` / multiple assignment `a, b = 1, 2` |
| **Data types** | nil / boolean / number / string / table / function |
| **Tables** | `{1,2,3}` · `{k=v}` · `{[expr]=v}` · `t[i]` · `t.k` · `#t` |
| **Operators** | `+ - * / // % ^ ..` · comparison · `and or not` · `#` |
| **Control flow** | `if/elseif/else` · `while` · `repeat/until` · numeric `for i=a,b,c` · generic `for k,v in pairs(t)` · `break` |
| **Functions** | `function f()` · `local function` · anonymous functions · varargs `...` · multiple return values · recursion |
| **OOP** | The full set of metamethods: `setmetatable` / `__index` / `__newindex` / `__call` / `__add` and the rest; `function T:m()` automatically receives `self` |
| **Modules** | `require("a.b")` — supports the mod's `lib/` `scripts/` `libraries/` and Kristal engine paths, with caching |

**Standard library**: `print tostring tonumber type pairs ipairs rawget rawset error assert pcall unpack select next rawequal require`,
`math.*`, `string.*`, `table.*`, `os.time/date`, `io.write`, `love.*` (see below)

**Unimplemented Lua features**: coroutines (coroutine), goto, bitwise-operator metamethods, full `string.format` (returns its input unchanged only)

---

### 3. Interop with the Game / GML

In Lua, **undefined global names automatically fall back to host function names**, resolved dynamically to game scripts at call time:

```lua
-- call a game function directly (equivalent to calling the same-named script in GML)
snd_play(1, 1, 1)

-- or call it explicitly
ntl.call("scr_screenshot", "shot.png")
```

Bridges provided by Neutraled (ready to use):
| Name | Purpose |
|---|---|
| `ntl.log(msg)` | Write a log entry |
| `ntl.screenshot(name)` | In-game screenshot |
| `ntl.goto_chapter(n)` | Jump to a chapter |
| `ntl.call(script_name, ...)` | Dynamically call any script |
| `Kristal.getFlag(id)` / `Kristal.setFlag(id, v)` | Read/write game flags |
| `Assets.get(asset_name)` | Resolve a sprite/sound/font by name |
| `Music.play(name)` / `Music.stop()` | Music control |
| `Input.isConfirm()` / `isCancel()` / `isMenu()` | Key queries |
| `love.timer.getTime()` / `love.graphics.getWidth()` etc. | LOVE2D API |
| `gml.string(x)` / `gml.floor(x)` / `gml.len(s)` / `gml.inst_count("obj")` … | **GML-semantics passthrough table** (73 names, see below) |

> ⚠ **Do not write GML's `string(x)` in Lua**: the global names `string` / `math` / `table` are already taken by the Lua standard library,
> so the GML wrappers of the same name are shadowed → `attempt to call a non-function value`.
> For GML semantics use `gml.string(x)` / `gml.real(x)` / `gml.floor(x)` / `gml.inst_count("obj_ntl_core")`;
> for Lua semantics use `tostring(x)` / `tonumber(x)` / `math.floor(x)`. Both sets exist, each explicit.
> `gml.*` covers: types/math (string real floor ceil round sign abs sqrt power min max clamp lerp random irandom),
> strings (len str_len str_sub str_find str_upper str_lower str_split str_contains str_char),
> arrays/tables/maps (arr_* map_*), instances/objects/rooms (inst_* obj_spawn obj_count room_width_v room_height_v),
> drawing (draw_*), files/JSON/globals (file_read file_write json_parse_safe log get_global set_global var_get var_set),
> misc (skip_intro sprite_resolve sprite_replace sprite_from_file perf_time whatis res_report res_untrack).

---

### 4. Function Hooks (**core capability**)

Use Lua to **intercept, extend, or fully take over any GML function in the game**. Declare them in a **compile-time mod**'s `mod.json`:

```json
{
  "id": "my.hookmod",
  "name": "My Hook Mod",
  "author": "You",
  "enabled": true,
  "hooks": [
    { "script": "snd_play",  "mode": "override", "handler": "hooks/snd.lua" },
    { "script": "scr_text",  "mode": "pre",      "handler": "hooks/text.lua" },
    { "script": "scr_save",  "mode": "post",     "handler": "hooks/save.lua" }
  ]
}
```

| mode | Timing | Return-value semantics |
|---|---|---|
| `pre` | **Before** the original function runs | Returning non-nil → **short-circuit** (do not run the original function, return that value directly) |
| `post` | **After** the original function runs | Returning non-nil → **replace the return value** |
| `override` | **Full takeover** | Returning nil → fall back to the original implementation |

`hooks/snd.lua`
```lua
-- args is the argument table (starting at args[1]); a1/a2/... also work; script_name / hook_mode / argc are also available
print("playing sound: " .. tostring(args[1]))
return nil    -- let it through and continue with the original implementation
```

**Full-takeover example** (mute a particular sound):
```lua
if args[1] == 419 then
    return 0      -- return directly, do not play it
end
return nil        -- let other sounds through
```

> Hooks require **redeploying** the corresponding data.win (compile-time wrapping); after deploying, run `--deploy --chapter chapterN`.

---

### 5. The `data + lua` Workflow (recommended)

| What you want to do | What to use |
|---|---|
| Change code logic, replace function behavior | **Hooks** (`hooks` declarations + Lua) |
| Add new assets (sprites/sounds/fonts) | The compile-time mod's `sprites/` `sounds/` `fonts/` |
| Per-frame / event-driven behavior | **Live Lua** (`on_frame` etc.) |
| Change values, read state | Live Lua + `Kristal.getFlag` / `ntl.call` |
| Add a whole new chapter | `~Chapter:N:name` + its own data |

**Typical combination**: a compile-time mod supplies assets + hook wrappers; live Lua makes runtime dynamic adjustments (effective as soon as you save).

---

### 6. Debugging

- Logs: `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` (Lua output is prefixed with `[lua]`)
- Multiple arguments to `print(...)` are separated by tabs
- Errors print `[lua] [xxx.lua] runtime error: ...`
- IDE: `Neutraled/studio/bin/Release/net9.0-windows/ntl-gui.exe studio` (syntax highlighting + completion + logs)

---

### 7. Known Limitations

| Limitation | Notes |
|---|---|
| No coroutines | `coroutine.*` is not implemented |
| Simplified `string.format` | Returns only the first argument, performs no formatting |
| No IO library | `io.*` has only `write` (mapped to logging) |
| Table key types | Numeric and string keys are isolated internally with a prefix; `#t` counts only contiguous integer keys |
| Kristal engine layer | Utility libraries (Class/TableUtils/...) can already be loaded; the main `Kristal` engine (state machine/rendering) still needs further porting |




---

### 8. Kristal Integration (measured)

Neutraled's Lua interpreter can directly load and run **the Lua code of the Kristal engine and its mods**.

#### What Has Been Measured and Passed

| Item | Result |
|---|---|
| Kristal engine utility libraries | `Class` / `TableUtils` / `StringUtils` / `MathUtils` / `ColorUtils` / `ClassUtils` / `Vector` / `JSON` / `Ease` all load successfully |
| **Frostveil mod** | `mod.lua`'s `init` / `postInit` execute completely; the bullet scripts `a_heart` / `basicbullet` / `bigsnowball` / `bulletice` load successfully |
| **Per-frame callback** | `Mod:postUpdate()` is called every frame by the game main loop (measured: 1079 calls in 1080 frames) |
| **flag system** | `Game:getFlag/setFlag/addFlag` supports named flags and vanilla numeric flags |

#### How to Use

```lua
-- load the Kristal mod entry point (paths use dots: scripts/data/actors → scripts.data.actors)
local modDef = require("mods.chapter5wr_windows.mod")

-- initialize the Kristal way
Mod.info = { name = "Frostveil", id = "chapter_5_weird" }
Mod.name = "Frostveil"
Mod:init()
Mod:postInit()

-- after this, postUpdate is called automatically every frame (no need to hook it yourself)
```

#### Available Kristal API (compatibility layer)

```
Kristal.{ version, Config, getPresence, getFlag, setFlag, playSound, playMusic, States }
Game.{ world, party, money, getFlag, setFlag, addFlag, setBorder, alert }
Game.world.{ can_open_menu, map, timer:after/tween/during, hasCutscene, stage }
Assets.{ get, exists }         → bridged to GM's asset_get_index
Registry.{ get, set, has, getAll }
Music.{ play, stop, pause, resume, setVolume }
Input.{ isDown, isConfirm, isCancel, isMenu }
Camera / Draw / Mod / love.*
```

#### Not Yet Supported

- The main `Kristal` engine (`src/kristal.lua`, 72KB state machine/rendering/asset management) is not ported; it is currently a compatibility stub
- Runtime objects such as `World` / `Stage` / `Object` need a real rendering loop behind them
- Story objects such as `Game.world.cutscene` are not implemented

---

## Neutraled Live Script (Runtime Mods)

> Lets mods run on **text scripts alone**: put the scripts into `Neutraled/live/` in the game directory,
> **restart the game and they take effect**, with no need to redeploy `data.win` (saving the 30-60 second compile).

---

### 1. Why It Works (engine capability boundaries)

GameMaker **does not allow** loading new code or creating new resources at runtime, but measurements (CapProbe) confirmed that these capabilities exist:

| Capability | Measured result |
|---|---|
| Reading files | Both `working_directory` (chapter directory) and `program_directory` (game root) are readable |
| Resolving resources by name | `asset_get_index("snd_play")` → a valid index |
| **Dynamic calls** | `script_execute(index, args...)` → really executes |
| Changing variables | `variable_global_set` / `variable_instance_set` read and write by name |
| Data | `json_parse` / ds_map / ds_list / arrays / surface / buffer |

Neutraled precompiles the **interpreter** (lexing → parsing → evaluation) into the game, which makes "changing the text changes the behavior" possible.

---

### 2. Directory Structure

```
E:\steam\steamapps\common\DELTARUNE\Neutraled\
  live\
    index.json                  <- which live mods to load
    HelloLive\
      mod.json                  <- metadata + event bindings
      init.ntl
      frame.ntl
```

**index.json**
```json
{ "mods": ["HelloLive", "MyMod"] }
```

**HelloLive/mod.json**
```json
{
  "name": "HelloLive",
  "author": "you",
  "version": "1.0.0",
  "scripts": {
    "on_init": "init.ntl",
    "on_frame": "frame.ntl",
    "on_room_load": "room.ntl"
  }
}
```

---

### 3. Syntax

```javascript
// comment (/* ... */ also supported)
let hp = 100;              // variable declaration
hp = hp + 10;              // assignment (+= -= *= /= supported)
name = "Kris";
flag = (hp > 100) && (name == "Kris");

if (hp >= 100) { log("full HP"); } else { log("hurt"); }

i = 0;
while (i < 3) { log("i=" + string(i)); i = i + 1; }

snd_play(1, 1, 1);          // call a game function directly (see §6)
```

**Operators**: `+ - * / %`, `== != < > <= >=`, `&& || !`, parentheses, string concatenation with `+`
**Types**: number, string, array, dictionary, undefined

---

### 4. Events

| Event | When it fires | `arg` contents |
|---|---|---|
| `on_init` | After the script is loaded | 0 |
| `on_ready` | When the language tables are ready | 0 |
| `on_frame` | Every frame | Frame counter |
| `on_draw` | GUI draw layer | 0 |
| `on_room_load` | Room change | New room number |
| `on_battle_start` / `on_battle_end` | Entering/leaving battle | 0 |

Scripts read the event argument through `arg`; `mod_name` is the name of this mod.

---

### 5. Built-in Functions

**Logging / debugging**: `log(msg)` · `debug_on()` · `debug_off()` · `version()`

**Global / instance variables**:
`get_global(name)` · `set_global(name, value)` · `var_get(inst, name)` · `var_set(inst, name, value)`
`inst_all(obj_name)` · `inst_nth(obj_name, i)` · `inst_count(obj_name)` · `inst_first(obj_name)` · `inst_exists(inst)`

**Files / data**: `file_read(path)` · `file_write(path, text)` · `json_parse_safe(text)`

**Arrays**: `arr_new()` `arr_push(a,v)` `arr_get(a,i)` `arr_set(a,i,v)` `arr_len(a)` `arr_pop(a)` `arr_join(a,sep)`

**Dictionaries**: `map_new()` `map_set(m,k,v)` `map_get(m,k)` `map_has(m,k)` `map_del(m,k)` `map_keys(m)`

**Strings**: `str_len` `str_sub(s,pos,len)` `str_find` `str_upper` `str_lower` `str_char` `str_split` `str_contains` · `len()`

**Math**: `floor` `ceil` `round` `abs` `min` `max` `sqrt` `power` `sign` `clamp` `lerp` `random` `irandom`

**Types**: `string()` `real()`

---

### 6. Calling Game / Neutraled Functions (core capability)

Function names written in a script that are not in the built-in table are **resolved dynamically by name**:

```javascript
snd_play(1, 1, 1);              // play a sound (returns an audio handle)
ntl_log("mymod", "hello");      // call the Neutraled API
ntl_goto_chapter(4);            // jump to a chapter directly
ntl_screenshot("shot.png");     // take a screenshot
```

Supports 0–8 arguments; a failed resolution records `[error] unknown function: name`.

---

### 7. Example: Log on Room Entry and Play a Sound

**room.ntl**
```javascript
log("entered room " + string(arg));
if (arg == 76) {
    n = arr_len(inst_all("obj_ntl_core"));
    log("controller instance count = " + string(n));
    snd_play(1, 1, 1);
}
```

---

### 8. Limitations and Caveats

- **Cannot define functions** (the interpreter does not parse `function`); use variables + multiple event scripts instead
- **Cannot create new resources** (sprites/sounds/objects) — such mods still need compile-time injection
- Execution has a **budget limit** (to prevent infinite loops); `while` loops are capped at 100,000 iterations
- Scripts are **compiled on first execution** and then served from an AST cache (very low per-frame cost)
- After editing a script you must **restart the game** for it to take effect; `ntl_live_reload()` can reload at runtime
- Chinese / UTF-8 is fully supported; calling `debug_on()` while debugging prints parsing and execution details

---

### 9. Relationship to Compile-Time Injection

| Need | Approach |
|---|---|
| Logic / data / state adjustments | **Live Script** (runtime, effective as soon as the file is saved) |
| New sprites / sounds / fonts | Compile-time injection (asset packs) |
| Replacing game script bytecode | Compile-time injection (patches / references) |
| Large asset-heavy mods | Compile-time injection (assets: inherit base) |

The two coexist: heavy mods use injection, light mods use runtime.
