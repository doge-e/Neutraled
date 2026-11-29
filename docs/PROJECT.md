# Project Status and Testing (PROJECT)

> **This document covers** (in order):
> - [Neutraled Status](#neutraled-status) — project status
> - [Neutraled Testing Guide](#neutraled-testing-guide) — testing guide (lint / doctor / smoke)

## Neutraled Status

> This file is one of the **required files for deployment/self-check** (the required list in builder/SelfTest.cs references it),
> and it is also the single source of truth for "what actually works right now". Update it whenever you change a feature.

### In One Sentence

An Everest-style mod manager / API for DELTARUNE: mods stack as equals, **vanilla files are never modified**,
launch always goes through Steam (keeping playtime tracking and cloud saves), and one click restores everything.

- Game root: any Steam library (`--install` auto-detects; `DELTARUNE_DIR` / `--game` can also be used)
- Project area: `Neutraled/` (api / builder / gui / studio / mapedit / mods / live / docs / _test)
- Log: `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`

### Verified Capabilities (all backed by measured evidence)

| Capability | Status |
|---|---|
| Core injection / asset import / patches | boot prepend + controller `obj_ntl_core` + event bus |
| GML API | 380 files in `api/*.gml`; `--smoke` **379/379 OK** (0 suspicious) |
| Lua interpreter | lexer/parser/evaluator/metatables/OOP/require/standard library |
| Function hooks | pre/post/override; **multiple mods can hook the same function and coexist** |
| Live runtime | edit `.lua`/`.ntl` and restart to take effect, 0 deployments |
| Deployment cache | hard-link reuse; idempotent hit ~1.5 s (six chapters). "Idempotent" = **both the input signature and the artifact content fingerprint** match (since 2026-09-29; if artifacts were restored/replaced it prints "[Redo] …" and rebuilds instead of falsely skipping) |
| Tiled map conversion | 122/122 all succeeded |
| Map runtime | load/draw/collision/camera/player movement/object interaction |
| Kristal compatibility layer | class system (22 base classes)/objects/enemies/LOVE bridge |
| External chapters | finished programs (Kristal / Icebound Veil) registered as chapters, window hidden + 0.7 s round trip |
| Installer | `--install` / `--uninstall`; a sandbox round trip measurably restores data.win **byte for byte** |
| Map / battle / story editor | `mapedit/` (`ntl-gui.exe mapedit`): direct editing of vanilla data (rooms/layers/instances/tiles), vanilla dialogue text override, battle and story steps (including vanilla event/script); **map/room changes are diffed into `roomPatches`/`rooms` inside the mod** (room header fields / instance add-remove-modify / tiles cell by cell / layer add-remove / LegacyTiles / rename / **delete = remove from RoomOrder** / new room with content); saving no longer writes a separate data.win; saving generates a mod that can be exported and installed as `.ntlmod` (`install-ntlmod`); field semantics in `docs/ROOM_PATCHES.md`; CLI self-checks mapedit-test / battle-test (97) / settings-test (25) / vanilla-scan-test / room-probe all green |
| CJK fonts | Glyph packs **rendered offscreen from bundled OFL open-source fonts (Noto Sans SC/JP/KR/Symbols 2/Emoji)**: **4974 glyphs / 4 bitmap pages** (full re-render 2026-09-30; license in `fonts/OFL-NOTICE.txt`); a content-level self-check guarantees "text × font" matching |
| Startup performance | cold start **2.94 s** to window and chapter-selector takeover (22.39 s before the fix) |

### Full Regression (`Neutraled/_test/`)

| Suite | Coverage |
|---|---|
| `fulltest-static.ps1` | build / lint / doctor / smoke / conflicts / deploy all targets / per-chapter verify / content-level / cache / import idempotency / packaging / sandbox install round trip / selftest / read-only evidence matrix / font regression / CLI guards |
| `fulltest-game.ps1` | per-chapter real-machine launch + screenshots + log assertions (chapter inference, no Code Error) + console interaction (F2/input/Enter/Ctrl+↑/Esc) |
| `fulltest-external.ps1` | watcher process / fused-exe console injection / external chapter selection / focus / F2 / input isolation / round trip |

How to run:

```powershell
powershell -ExecutionPolicy Bypass -File _test\fulltest-static.ps1
powershell -ExecutionPolicy Bypass -File _test\fulltest-game.ps1     # needs exclusive game access
powershell -ExecutionPolicy Bypass -File _test\fulltest-external.ps1 # needs exclusive game access
```

Results land in the test output directory (`*-results.json` + `evidence/` screenshots + `logs/`).

Most recent full run: **static 55/55, game 7/7, external 6/6** (2026-09-25).

> Testing methodology: when synthesizing keystrokes for LÖVE / SDL windows you **must include the scan code**
> (`keybd_event(vk, (byte)MapVirtualKeyW(vk, 0), 0, …)`). Synthetic keys with `bScan=0` are
> ignored outright by SDL; the symptom is "focus is acquired and `focused=True`, but the keys do nothing".

### Content-Level Self-Check (`--content-check`)

This catches incidents of the "deployment all green, yet nothing renders in game" kind: it computes coverage between **the set of characters the game will actually display**
(for a chapter = all string values in `lang/lang_en.json`; for root = i18n entries + chapter names in `chapters.json`)
and **the glyph set of the artifact font**, judged against `fnt_main`.

```
ntl-gui.exe --content-check all [--out report.json]
ntl-gui.exe --verify --chapter chapter1     # already folded into post-deploy self-check item (f)
```

Incident archetype: the localization replaced text with Chinese, but the base was chosen as vanilla → `fnt_main` had only 95 ASCII glyphs
→ coverage 3% → the check fails. The Chinese base has 3580 glyphs / 100%.

### Startup Performance

| Stage | Before fix | After fix |
|---|---|---|
| First game log line | 2.23 s | 2.20 s |
| `[ns]` namespace finished loading | 21.95 s | **2.26 s** |
| `[live]` initialization | 21.95 s | **2.30 s** |
| Window visible + chapter-selector takeover | **22.39 s** | **2.94 s** |

Root cause: `Neutraled/api-registry.json` is **1 113 960 bytes / 20 480 lines**, and
`api/ntl_ns_load.gml` concatenated it line by line with `_txt += file_text_read_string(_f)` —
GameMaker's string `+=` **copies the whole accumulated string every time (O(n²))**, accumulating roughly **10.9 GB** of memory copies over 20 480 lines.

Fix:

- the builder now also writes a **slim runtime registry `Neutraled/ns-registry.json`** (only the `mods` section,
  **14 802 bytes / 534 lines**, 75× smaller), and `api/ntl_ns_load.gml` reads it first with a fallback to the full version;
- the full `api-registry.json` became **single-line compact JSON** (`WriteIndented = false`) —
  the console `api <keyword>` command (`ntl_console_api.gml`) reads the same file and used to stall for 20 seconds as well;
- idempotent skip gained an **artifact completeness check** (`MissingProducts` in `Program.cs`),
  otherwise "the new artifact does not exist yet" would not change the deployment signature → the skip holds forever and the artifact is never generated;
- registry generation (step 5.5) moved from "after self-check" to **before self-check**, otherwise self-check (e) cannot read the file that was just generated.

Measurement method (the log is redirected by the sandbox to `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`):
kill the process → delete the log → `Start-Process 'steam://rungameid/1671210'` → poll the log line count and
`MainWindowHandle` every 30 ms, recording the relative time at which each log line appears.

### Known Limitations

- The **Kristal main engine** (`src/kristal.lua` state machine) has not been ported; it is currently a compatibility stub
- **Not implemented in Lua**: coroutine / goto / full `string.format`
- **The interpreter has an execution budget** (loops under 10 000 iterations are safe)
- **Deeply recompiled mods** (dojo / LM) have index-mapping gaps with the localization
- A chapter can have only **one full-package `data.win` base**; with multiple bases you must choose one with `--base-mod`
- Most of the deployment slowness is in the UTMT core (load/write/compile), not vectorizable computation; **rechecked 2026-09-28**: within a single artifact the most expensive parts are
  `Import #1` (21%) and "console masking + enhancement patches + boot injection" (16%), but **the biggest item in whole-chapter wall time is the number of artifacts** —
  1 main artifact + 3 parallel timeline sub-artifacts; at one point the timeline was fully rebuilt on every deployment (see "artifact count optimization" in PIPELINE.md)
- **Historically 11 APIs that were "implemented but had no call site" and 3 no-op config keys have all been wired up** (2026-09-26, sixth/seventh batch):
  `ntl_skip_intro` / `ntl_console_line_pass` / `ntl_mod_data_load` / `ntl_set_lang_string` / `ntl_get_lang_string` /
  `ntl_api_version_check` / `ntl_hotreload_check` / `ntl_sprite_resolve` / `ntl_res_untrack` / `ntl_res_report` /
  `ntl_console_help_lookup`; `skip_legend` / `skip_logo` were migrated to `skip_intro`, and `intro_delay` plus the console `filter` directive now take effect.
  `--lint` / `--smoke` / real-machine logs now report no related warnings.

### Fixed Incidents (Engineering Notes)

| Symptom | Root cause | Fix |
|---|---|---|
| Chapter text all blank (only the typewriter indicator remains) | the full-package localization `data.win` base was not selected → `fnt_main` had only 95 ASCII glyphs while the text was Chinese | deterministic base selection + `--base-mod` forwarded to parallel workers + cache signature includes the base `data.win` fingerprint + `--content-check` content-level criterion |
| The same `config.json` reads as two different contents in the chapter selector and inside a chapter (selector `lang=en`, inside chapter `lang=zh`; skip switches take effect on only one side) | **the root artifact carries the GameMaker file sandbox**: **writes** to the bundle path land in the save area `<game_save_id>`, and **reads** are shadowed by a same-named file in the save area (per-file shadowing), while chapter artifacts have no sandbox ⇒ naturally two files | GML: `api/ntl_config_paths.gml` lists both locations, `api/ntl_config_load.gml` reads both (game root wins) and mirrors the game-root copy back into the save area, `api/ntl_config_set_lang.gml` writes both; CLI: `builder/ConfigFile.cs` mirrors into the save area on every Save (`Paths.SaveMirrorConfigPath`) |
| Console is always English; `lang=zh` in `config.json` has no effect | in `api/events/Create_0.gml`, i18n ran **before** `ntl_config_load()` | added an extra `ntl_config_load()` before i18n (guarded by `variable_global_exists`) |
| With an external chapter resident, the log floods every frame and the 45-minute timeout fallback stops working | in `api/ntl_root_step.gml`, `if (global.ntl_ext_wait <= 0)` holds on every frame after it reaches zero; and `ntl_ext_frames = 0` runs every frame | added `&& (… ntl_ext_running != 1)` so entry happens only once |
| `--pack --out` / `--content-check --out` silently do not write output | in `Program.cs`, `--out` was declared twice and the second is dead code | removed the duplicate branch and unified on `packsOut` |
| Boot takes 22.4 s (vanilla opens instantly) | `api-registry.json` (1.06 MB) was concatenated line by line with `+=` at `ntl_ns_load.gml:18` → O(n²) ≈ 10.9 GB of copies | added the slim `ns-registry.json` (14 KB) + made the full version single-line; added an artifact completeness check to idempotent skip |
| A layer patch (whole-script override) wipes out the base's changes to the same object (localization base + 60fps layer, 91 overlapping objects) | the patch content = official baseline + that mod's changes, so overwriting directly also discards the base's changes | **line-level three-way merge** at deployment time (`builder/PatchMerge.cs`: base=official baseline / ours=base / theirs=patch, clustered by baseline coordinates, conflicts conservatively resolved in favor of the base) + `--merge-selftest` with 17 cases; report at `Neutraled\cache\merge-<chapter>.txt` |
| dojo's **150 `gml_GlobalScript_dj_*` functions** were judged "inexpressible", so the full-package mod could only serve as a base | `LayerFromBase` recognized only the `gml_Script_` prefix; decompiling a sub-entry (`____struct___N_…`) on its own reported `Expected code entry to be root level` | `StripScriptPrefix` now recognizes both prefixes → layer `gml/<function name>.gml`; the candidate loop skips sub-entries with `code.ParentEntry != null` ⇒ inexpressible count 150 → 8 (only new-object events remain) |
| Entering chapter4 on real hardware goes straight to `Code Error` (`nat-24` produced `shot 01-ingame … title=Code Error`) | the **probe layer `mods/dojo_merge_probe` left over from feasibility data collection was still enabled**, so it deployed with 34 patches referencing `obj_dojo` | delete the probe directory after collecting data **and then redeploy** (already deleted `mods/dojo_merge_probe`, `mods/pct_probe`); probe artifacts are always treated as temporary files |
| Entering chapter1 on real hardware throws `Code Error` (`Trying to read from undefined INI file at gml_Script_scr_84_init_localization`), while `--gml-check` is all green and does not catch it | the layer's `gml/*.gml` injects **the function body of a code entry**; writing it as `function name(params) { … }` is treated as a function definition and creates a separate **empty-shell script** (`<function name>_gml_Script_<file basename>`, 0 instructions) ⇒ runtime calls land on the empty shell and **return 0 with no error**, so after `ini_open(0)` fails silently it is `ini_read_*` that finally explodes | added `builder/ScriptUnwrap.cs`: before injection it splits on top-level `function`, each script = function name + bare function body (parameters rewritten as `var <param> = argument<i>;`, plus an `is_undefined` fallback when a default value exists); the real-machine probes `t_body` / `t_wrap` / `t_inner` / `dj_path` went from "0 / throws" to all returning correct values, and the empty-shell scripts disappeared |
| When multiple mods ship `gml/main.gml` only the first runs (`mods run: 1/11`, the rest silently do not execute) | the "is this the entry point" test was made on the **deduplicated script resource name**: the second mod's `main` becomes `ntl_<id>_main` ⇒ `isMain=false` ⇒ `entry` is empty in the manifest ⇒ `_entry == ""` in `ntl_run_mods.gml` hits `continue` directly | section 0 of `Injector.cs` now tests the **source name** (`isMain0 = string.Equals(srcName, "main", …)`; the registered entry name still uses the deduplicated `scriptName0`); re-verified `mods run: 3/11`, with both `-> main` and `-> ntl_layer_ntldbg_diag_main` in the log |
| "New object" mods (dojo's `obj_dojo`, percentage_color's new assets) could only be used as a full-package base and could not be layered | the layer format could only express patches (existing entries) + `gml/` (functions); **new objects / events / rooms** had nowhere to live | implemented "new objects + events + rooms" injection (`Injector` creates an `UndertaleGameObject` + events + new code entries; `LayerFromBase` writes `objects/` + `rooms/` and declares them in `mod.json`): the dojo ch1 layer printed `new objects total: created 5 / existing 1 / events 14 / skipped 0`, the real-machine log showed `NTLDBG7-DOJO obj=353`, and `dj_open()` threw nothing |
| Layer code references assets by name and silently gets -1 at runtime (pct's `sh_color_filter`, dojo's `obj_bullet_knight_crescentGenerator`); compile time is all green and it only explodes when you play that far | layers carry code without assets: `references.assets=inherit` applies only to **the one selected base mod** (the other full-package mods contribute code only), the asset pack covers only sprites/sounds/fonts, and **shaders have no channel** | added `builder/AssetNameGuard.cs`: deployment section 2.8 scans `gml/` `patches/` `objects/` `raw/` per layer, criterion A checks literals such as `asset_get_index("X")`, criterion B verifies against the mod's own `ref/data.win`; it **only warns and never aborts**, and can also be run standalone as `--asset-guard <data.win> <layer dir[;…]>` |
| Shaders never make it into artifacts (pct's filter `sh_color_filter` is silently -1 at runtime, `Shaders n=0`) | the asset channel had only sprites/sounds/fonts and `UndertaleShader` had no copy path at all; `inherit` applies only to the selected base | added the shader asset pack `builder/ShaderPack.cs` + `--export-shaders` (writes `shaders/*.json`, imported in `Injector` section 2.42, replacing same names and appending new ones) ⇒ re-tested 2026-09-27, the chapter1 artifact shows `Shaders n=1 sh_color_filter` |
| A layer's whole-script override of a Neutraled built-in patch target (ch5 `obj_darkcontroller_Draw_0` / `_Step_0` in `bossrushlayer`) wipes out the settings-menu injection point | the three-way merge covered only targets "the base had modified"; reserved targets were not in that set ⇒ previously it only warned and still overwrote wholesale | `BasePatchMerger.TryCreate(..., extraTargets)` folds reserved targets touched by the layer into the merge too (base=official baseline / ours=current artifact including built-in injections / theirs=layer patch): built-in injection points survive + layer changes take effect; verified at artifact level (`sdump --code` shows our `ntl_settings_row_draw` / `ntl_settings_row_press` alongside the layer's `scr_bossrush_active` / `scr_bossrush_townreturn` in the chapter5 artifact) |
| Deployment is slow (`--deploy --chapter chapter1 --force` takes 60 s, `--deploy-all --force` 163-168 s, and much of that time is "the timeline clearly did not change yet it rebuilds on every deployment") | the runtime files in the timeline artifact directory come from copying the whole source chapter directory, which **also copied the source chapter's `.ntl-deploy-<source chapter>.sig` in**, overwriting the timeline's own deployment signature ⇒ the comparison can never match and it always rebuilds; and the 6 workers of `--deploy-all` each ran all timelines = 6 concurrent processes fighting over the same artifact directory | three places in `Program.cs`: (1) both copy loops skip ledger files with the `.ntl-` prefix; (2) the idempotency check moved from 1.5) to **2.1.5)** (after the chapter registry, because the timeline decision needs `LastAllMods`/`LastRegistry`), and the skip branch gained a timeline check; (3) `--deploy-all` forwards **`--no-timelines`** to workers so the timeline is deployed only once by the parent process; added `--force-timelines` (`--force` now forces only the main artifact). Measured 60/61 s → **85.2 s / 21.9 s** (second run: main artifact 19.3 s + 3 timeline lines `[skipped]`), `--deploy-all --force` 163-168 s → **124.6 s** |
| The `dojoobj` layer exists only for chapter1 (dojo on ch2-5 lacks the new objects/rooms and can only be a full-package base) | the layer-extraction script had only been run for ch1; ch2-5 were never extracted (a work-effort gap, not a mechanism gap) | ran `--layer-from-base` + `--deploy` for each of ch2-5 following the pctobj recipe: per chapter `patches/` 43 (ch2)/59 (ch3)/48 (ch4)/45 (ch5), `gml/` 142 scripts, `objects/` 8 (4 new objects / 8 events), 1 empty room; on real hardware all five chapters enter the dojo by pressing `D`/clicking `[D] DOJO`, and `DOJO_LOGS\dojo.log` opens a new session each time |
| Layer vs layer: multiple layers patch the same object and the later whole-script override eats the earlier one (ch1's `gml_Object_DEVICE_MENU_Step_0` was contested by 60fps + dojo + pct ⇒ dojo's `dj_open()` and 60fps's `global.fps_scale` both vanished; pressing D no longer entered the dojo and `DOJO_LOGS\dojo.log` stopped growing) | ① the contested target was not in the three-way merge set; ② more fundamentally, patches are written **queued** via `group.QueueReplace(...)` and the queued text is not yet visible in `data.Code` ⇒ the `ours` the second layer received was the old text from "before the first layer", so the merged result did not contain the previous layer's changes | `Injector.cs` section 2.5 counts `patchOwners` and folds targets with `owner > 1` into `BasePatchMerger.TryCreate(..., extraTargets)` (log: `layer contention: N objects patched by multiple layers, all switched to three-way merge`); `BasePatchMerger` gained `_pending[target]` **chained merging** (later layers take the previous layer's merged result as `ours`, with `_curCache`/`_vanCache` caching decompilation) ⇒ the same code entry in the ch1 artifact went from 680 to **691 lines**: line 3 `dj_open();` (dojo), line 638 `scr_cf_init();` (pct), and lines 682-683 `ONEBUFFER -= (1 / global.fps_scale);` (60fps) coexist; re-verified on real hardware: in full-mods chapter1, clicking the `[D] DOJO` box starts dojo normally (`dojo.log` new session + XANZO1 splash, see screenshot `03-after-click.png`). Re-verified at 2026-09-28 00:38 on **the artifact after a v7 full-mod redeploy**: the same entry is still **691 lines / instr 2093**, with line 3 `dj_open();` + line 638 `scr_cf_init();` + lines 682-683 `global.fps_scale`, and `dojo.log` mtime=00:38:12 size=2336 opened a new session (the XANZO1 splash in the screenshot carries pct's color filter ⇒ dojo layer + pct layer both active). ⚠ Smoke tests must wait 18 s on the save-selection page before acting (development-time script, not shipped): if you mash Z 26 times first like the early script did, chapter1 loads fast, a save gets selected and you are thrown into the game ⇒ the captured frame is in-chapter gameplay and `dojo.log` does not grow, **which looks like a broken artifact but is not**. |

---

## Neutraled Testing Guide

> **Verify that NTL is healthy with a single command.**

---

### 🚀 Quickest Start

```
Double-click  Neutraled\test.bat
```

Or from the command line:

```powershell
cd <game root>\Neutraled
.\test.bat                      # static suite (does not launch the game)
.\test.bat -SkipPackage         # skip packaging and the install round trip (faster)
.\test.bat -OutDir <dir>        # result directory (default E:\aiwork\out\Neutraled2\fulltest; uses desktop aiwork when E: does not exist)
```

> `test.bat` is only a thin forwarder to `_test/fulltest-static.ps1`. Its accepted parameters are `-OutDir` / `-ImportDir` / `-RelOut` / `-SkipPackage`; it does **not** have `--deploy` / `--full` (older docs got this wrong).

---

### 📋 What the Static Suite Covers

| Stage | Check |
|---|---|
| Build | `dotnet build -c Release` for the three projects builder / gui / studio |
| lint | static checks (five batches of rules: `Lint.cs` / `LintRules2/3/4/5.cs`) |
| doctor | 7 categories of self-check (see below) |
| smoke | full API smoke (379 items) |
| conflicts / mod-list | mod conflict scan and installed manifest |
| deploy-all --force | parallel deployment of root + chapter1..chapter5 |
| verify-* / content-check-all | per-chapter structural + content-level validation (text × glyphs) |
| cache / import | cache signatures and idempotency, `--import-all` idempotency |
| package / install-sandbox | packaging + install/uninstall round trip inside a sandbox (`tools/verify-install.ps1`) |
| selftest / read-only evidence / fonts / CLI guards | end-to-end self-check, read-only query matrix, font regression, unknown switches must fail loudly |

> The real-machine suites that launch the game are `_test/fulltest-game.ps1`; external chapters are `_test/fulltest-external.ps1`; the installer round trip is in `tools/verify-install.ps1` (the static suite also runs it once). **`test.bat` runs none of these three suites.**

---

### 🔍 doctor's 7 Checks

| # | Check | What it catches |
|---|---|---|
| 1 | **Host function integrity** | `ntl_lua_fn_host("__x")` is registered but nothing handles it → silently returns undefined |
| 2 | **Script integrity** | file name ≠ function name → cross-script calls fail silently |
| 3 | **Unreachable code** | code after a top-level `return` → never executes |
| 4 | **Variable definitions** | undeclared local variables used (`_k` / `_a4` / `_a0`…) → Code Error at runtime |
| 5 | **Deployment consistency** | root and chapter times differ too much → old code is running |
| 6 | **Mod loading** | whether the script files declared in mod.json exist |
| 7 | **Empty catch** | exceptions silently swallowed → no error but no function either |

#### Why These 7 Categories

On 2026-09-21, 12 bugs were fixed in one day and **9 of them were "silent failures"** —
no error, no crash, but the feature simply did not work, and each took 20+ rounds of investigation on average.

These 7 categories of checks cover **every root cause** behind those 9 bugs:

```
❌ Before                                      ✅ Now
─────────────────────────────────────────────  ──────────────────
ntl_lua_fn_host registered but ntl_lua_host has no branch     → caught by doctor #1
ntl_lua_fn_new forgot to register                            → caught by smoke
stdlib2 line 31 returns early                                → caught by doctor #3
ntl_call_host missing _a0/_a1/_a2                            → caught by doctor #4
ntl_cfg_row missing var _k = argument[0]                     → caught by doctor #4 / lint 16
ntl_love_host declares only _a0.._a3 but uses _a4            → caught by lint 16 (same source as doctor #4)
ntl_modmenu_page_draw hardcodes heart 3695 (chapter4 index)  → caught by lint 17 (chapter1 would always throw Code Error)
only chapterN was deployed                                   → caught by doctor #5
json_encode type error swallowed by empty catch              → caught by doctor #7
```

---

### 📊 Current State (Measured)

```
lint:    ✅ no problems found
doctor:  ✅ 0 errors / 3 warnings / 4 hints
         [host] ✅ all 119 host functions have a corresponding implementation
         [unreachable] ✅ no code after return found
         [variables] ✅ no obvious undefined variables found
         [mod] ✅ 25 mods, 3 with scripts
smoke:   ✅ all APIs healthy  379/379 (380 files in api/*.gml)
```

#### The 3 Known Warnings (none blocking)

| Warning | Explanation |
|---|---|
| Deployment time gap of 199 hours | chapter1/2/3/5 are old deployments from 9/13, which is normal |
| 37 empty catches | mostly intentional (mod crash isolation); critical paths already log |
| — | — |

---

### 🎮 In-Game Testing

After launching the game, press **F2** to open the console:

```
> profile        view performance (per-mod timings + resource stats)
> mods           view loaded mods and the interop registry
> hooks          view all hooks (functions/built-ins/object events)
> eval 1+2       evaluate
> cmds           view all 64 commands
```

#### Automated Key Test (unattended)

```powershell
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 `
    -Actions "f2:1500,c:150,m:150,d:150,s:150,enter:3000" `
    -Shot out.png
```

Supported: `f1-f5` / `a-z` / `0-9` / `enter esc space tab backspace` / arrow keys / `shift ctrl alt`
(it automatically switches the input method to English)

---

### 🛠 Running a Single Item

```powershell
$exe = ".\gui\bin\Release\net9.0-windows\ntl-gui.exe"

& $exe --lint                        # static checks
& $exe --doctor                      # self-check
& $exe --smoke                       # API smoke
& $exe --mod-list                    # mod list
& $exe --save-list                   # save snapshot
& $exe --validate-kristal <dir>      # Kristal validation
& $exe --deploy --chapter root       # deploy (both targets required)
& $exe --deploy --chapter chapter4
& $exe --selftest --no-launch        # end-to-end self-check
```
