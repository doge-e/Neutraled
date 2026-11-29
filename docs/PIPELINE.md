# Conversion and Deployment Pipeline (PIPELINE)

> **This part covers** (in order):
> - [Fast-Tracking a Mod: Author Adaptation Declaration (`ntl_adapt`)](#fast-tracking-a-mod-author-adaptation-declaration-ntl_adapt) — author adaptation declaration (ntl_adapt) fast track
> - [Importing Legacy Mods (Automatic Conversion to the Neutraled Format)](#importing-legacy-mods-automatic-conversion-to-the-neutraled-format) — importing legacy mods
> - [How Multiple Whole-Package Mods Coexist (Three Routes)](#how-multiple-whole-package-mods-coexist-three-routes) — three routes for whole-package mods
> - [Chinese Fonts (Font Packs Bundled with Neutraled)](#chinese-fonts-font-packs-bundled-with-neutraled) — Chinese font packs
> - [Neutraled Deployment Cache](#neutraled-deployment-cache) — deployment cache
> - [Neutraled Interpreter Performance Optimization Record](#neutraled-interpreter-performance-optimization-record) — interpreter performance optimization record

## Fast-Tracking a Mod: Author Adaptation Declaration (`ntl_adapt`)

> In one sentence: you honestly state in `mod.json` which capabilities this mod uses, and Neutraled can then skip the expensive steps it does not need.
> **The fuller the declaration → the faster the conversion/deployment**; omit it and everything takes the most conservative full path (functionality is unaffected).

### Why an Author Declaration Is Needed

Neutraled cannot reliably determine from the outside whether a mod 'depends on console input blocking' or 'only changes assets' — a wrong guess fails silently.
So the question goes to the person who knows best: the mod author. **When a declaration does not match reality, Neutraled rejects that entry and warns loudly**,
so a false claim never produces a broken artifact — it merely falls back to the full path (better slow than wrong).

### How to Write It

Add a block at the top level of `mod.json` (all fields optional):

```json
{
  "id": "yourmod.you",
  "name": "Your Mod",
  "ntl_adapt": {
    "level": "fast",
    "chapter": 5,
    "assets_only": true,
    "no_hooks": true,
    "no_console_input": true,
    "notes": "2026-09-25 author self-test: full clear works in fast mode"
  }
}
```

The least effort is to write only `"level": "fast"` (= all three items below enabled), but you must **confirm yourself** that it genuinely holds.

### What Each Declaration Covers

| Field | Meaning | What a correct entry saves |
|---|---|---|
| `chapter` | Which chapter this mod belongs to (0 = root) | **Skips per-chapter probing** when importing a bare xdelta (saves ~5 s per package) |
| `assets_only` | Only changes assets / `files/` overrides, **without** any `patches` / `find_replace` | Skips the code-patch scan (small saving, but makes the adaptation level visible) |
| `no_hooks` | Declares no `hooks` at all | Same as above (declarative) |
| `no_console_input` | The mod works correctly on the fast path that skips console input blocking | **Key item**: when **all** enabled mods declare this, the most expensive deployment step is skipped automatically |
| `level` | `"fast"` = all three items above enabled | Convenient master switch |
| `notes` | Free-form note (recorded only, not used in any decision) | — |

### How the Speedup Takes Effect (Authors Are Not Simply Trusted)

1. **Per-entry validation**: declaring `assets_only` while carrying patches, declaring `no_hooks` while having hooks, or a `chapter` that does not match reality →
   the entry is ignored and `[adapt] ... → **declaration ignored** (full path)` is printed.
2. **Collective decision**: `no_console_input` triggers the fast path only when **every enabled mod** declares it; if one does not, the full path is used.
3. **Overridable**: players can force the full path with `--full-deploy` (author declarations never override the player's choice).
4. **Visible**: every deployment prints an adaptation report:

```
  [adapt] Your Mod: assets only / no hooks / no console input masking
  Adaptation summary: 6/6 mods carry an adaptation declaration; 6 of them can run in fast mode (the rest use the full path)
  [adapt] ✅ all enabled mods declare fast-mode compatibility → taking the fast path automatically (skips input redirect, saves about 20 s)
```

### The Cost, Stated Plainly

The 'input function redirection' that the fast path skips exists to **make the game ignore the keyboard while the console is open**.
With it skipped the console still opens and works, but while you type the game's own `keyboard_check_direct` still reads the keys —
that is, **typing with the console open may also move the character**. Save safety and mod functionality themselves are unaffected.

### Measured Gains (chapter5, 229 MB base + 6 mods, local machine)

| Path | Time |
|---|---|
| Full path | ~44 s |
| Fast path (all mods declared) | ~39 s |
| Cache hit (nothing changed) | 0.9 s |

> Input redirection costs ~20 s the first time; the scan result is cached by base fingerprint, so from the second run it takes only 3–5 s,
> so the fast path pays off most on the 'first deployment'.

### Related Commands

```powershell
ntl-gui.exe --deploy --chapter chapter5                 # pick the path automatically from mod declarations
ntl-gui.exe --deploy --chapter chapter5 --full-deploy   # force the full path (ignore declarations)
ntl-gui.exe --deploy --chapter chapter5 --fast-deploy   # force the fast path
ntl-gui.exe --deploy --chapter chapter5 --self-check    # structured self-check after deployment (~+9 s on large artifacts)
```

---

## Importing Legacy Mods (Automatic Conversion to the Neutraled Format)

> Goal: turn legacy mods that 'must edit the vanilla files' into Neutraled mods — **never touch vanilla, many mods coexist as equals**.

### One Command

```powershell
ntl-gui.exe --import-mod <package dir | zip | xdelta | data.win>
```

The package shape is detected automatically; you do not have to say which ecosystem it belongs to:

| Package shape | Detected by | Conversion result |
|---|---|---|
| **Modding.xml package** | `modding.xml` (**multiple root elements allowed** — the wild format of the real world) | chapters split by the xml patch→to targets: xdelta → `ref/data.win`, override → `files/` |
| **Deltamod package** | `meta.toml` + `patches/` | `files/` | chapter inferred from file name/parent directory |
| **mod_config.json package** | `files[*].data_file_path` in `mod_config.json` | chapter split by key (`deltarune_4`) / directory (`chapter_4`) |
| **Bare xdelta** | `*.xdelta` | file name → parent directory → **per-chapter probing** (try the official baselines, adopt the one that works) |
| **Bare data.win** | `data.win` | chapter guessed by **size proximity** against each chapter's official baseline (prints every candidate and its difference percentage) |
| **Kristal mod** | `mod.lua` / `engineVer` / `scripts/`+`assets/` | handed to `--import-kristal`: sprites/sounds converted automatically, Lua logic listed as a manual-migration checklist |
| **Native Neutraled mod** | `mod.json` | handed to `--mod-install` |

#### All-in-One: Download and Convert Straight from GameBanana

```powershell
ntl-gui.exe --install-id <gamebananaId> [--file N] [--as KIND] [--dry-run] [--json]
ntl-gui.exe --install-url <url> [--as KIND] [--dry-run]
# old names (still work, print [deprecated]): --fetch <id> / --fetch-mod <id> / --gb-install <id>
```

> Package types are now detected uniformly by `builder/PackageRouter.cs` (xdelta / data.win / .ntlmod / Kristal / GM3P / external engine); `--as` forces one, and `--route-probe` shows where a package would be routed without downloading it.

```
===== Downloading and importing GameBanana mod 578012 =====
  [0] storynarrators_test.zip  (10537 KB)  MOD TESTING
  [1] storynarrators.zip       (10471 KB)  ONLY LIBRARY
  (when there are multiple files, the largest one is the main package)
  Downloading: storynarrators_test.zip  10537 KB
    curl attempt 1: 10537 KB / 10537 KB
  → Kristal structure detected (mod.lua / engineVer / scripts+assets): handing over to --import-kristal
```

**Why downloads use `curl.exe` rather than .NET HttpClient**: on this machine the HttpClient download path proved unreliable
(0 bytes and stuck with a system proxy configured, and the API hanging with the proxy disabled), while curl over a direct connection works fine.
So the download channel is `curl.exe` + browser UA + Referer + **resume**`-C -` + **size validation** + at most 4 retries;
when the size does not match it **refuses to import the incomplete package** (rather than forcing its way through a bad zip). The API (search/file list) still uses HttpClient.

**Note**: on GameBanana, `Kristal` is a **separate game entry** (game id **16251**), not under DELTARUNE (6755).

#### Options

| Option | Purpose |
|---|---|
| `--dry-run` | Analyse without writing: prints the chapter plan + checksum precheck + asset differences |
| `--name <name>` / `--author <author>` | Overrides the metadata inside the package |
| `--chapter <ch>` | Forces the chapter when it cannot be inferred (especially useful for a 'bare data.win') |
| `--mod-force` | Still forces an attempt when the checksum does not match the official one |

#### Version Precheck (Important)

The `[[neededFiles]]` checksums in `meta.toml` / `meta.json` are compared against the **official backups** under `backup/` in the game directory:

```
--- chapter5 ---
  Checksum ✓ (chapter5_windows/data.win matches the manifest expectation)
  Baseline: chapter5_windows/data.win
  Applying xdelta: chapter5.xdelta
  Output: 157 MB  objects=1739 code=18399 sprites=8538 sounds=765
```

On a mismatch it states plainly that 'the patch is based on a different game version' and skips that chapter, instead of letting xdelta throw an incomprehensible error.

### Output Format

```
mods/<name>/<author>/<chapterN|root>/
    mod.json            ← id/name/author/version + references{source, assets}
    ref/data.win        ← whole-package data.win (references.source, the base for this chapter)
    files/**            ← override assets (copied verbatim over the chapter directory)
mods/<name>/<author>/.ntl-import.json   ← import record (source/format/package id/per-chapter results)
```

### Coexistence Rules (Only One data.win Base per Chapter)

A chapter can have **only one whole-package data.win base**. When several mods all declare `references.assets=inherit`,
Neutraled **reports it loudly** instead of silently dropping them:

```
[2/5] [warning] 4 mods provide a whole-package data.win; this chapter can only use 1 base:
        ✔ active  converted.deltarune_60_fps.badartadventure
        ✘ ignored  converted.deltarune_but_it_s__percentage___color.steccca6663
        ✘ ignored  converted.dojo.xanzo1
        ✘ ignored  converted.hanhua.hanhuazu
        → to change the base: --base-mod <id>; script/asset/files overrides from the other mods still apply
```

The same conflict is also written to `conflicts.json` (readable by the GUI).

#### What Stacks and What Does Not

| Capability | Can several mods coexist |
|---|---|
| Lua scripts / hooks (pre/post) | ✅ any number (even on the same function; they run in order) |
| `gml/` scripts, `references.codes` | ✅ different code objects coexist; changing the same object needs `references.override` |
| `files/**` external file overrides | ✅ any number (later writes win, in load order) |
| Sprite/sound/font asset packs | ✅ any number |
| **Whole-package data.win** | ❌ **only one per chapter** (chosen with `--base-mod`) |

### `--extract-diff`: Extract a Whole-Package Mod into a "Diff Layer" (**Refuses Unsafe Cases**)

```powershell
ntl-gui.exe --extract-diff <the mod's ref/data.win> --chapter chapter5 --name BossRush --author PrimeStrat
```

It compares against the official baseline and extracts "which code objects this mod changed" into a `references.codes` layer, so they can be stacked onto any base.

**But most real-world Deltamod / GM3P packages are refused**, because packaging them **rebuilds the whole resource pool**:

```
[generation refused] this package **rebuilt the asset pool** when it was packed; asset indices in the bytecode are not portable:
  strings 93412→93690 / functions 6902→6910 / variables 42836→43088 / objects 1735→1735
  Example affected instruction (index shift):
    gml_GlobalScript_scr_rhythmgame_beatcheck: [2] ValueInt -1610610896->-1610610900
    gml_GlobalScript_c_soundplay_wait: [0] TypeInst 28->27
```

The resource indices (functions/variables/strings/built-in variables) inside instructions such as `push.bltn` / `call` / `B` have all shifted.
Copying such a code object into another base makes the indices point at **the wrong resources** — silent functional corruption, worse than not merging at all.
So the tool **refuses to generate it** (`--mod-force` forces it, at your own risk).

This is not laziness, it is **refusing to emit a broken layer**. The right approach is to make it the base for that chapter and stack everything else via scripts/asset packs/files.

### Measured Results (8 Real GameBanana Mods, 2026-09-23)

| mod | shape | result |
|---|---|---|
| dojo_mod v0.1.0 | modding.xml + meta.toml + patches/ + files/ | ✅ all 6 chapters converted (root+ch1-5), 162 override files, 6/6 checksums ✓ |
| battlefrontierbossrush v1.3.0 | modding.xml (with `<?xml?>` + `<patches>` root) | ✅ chapter5 |
| deltarune_60fps v2.0.0 | modding.xml (**multiple root elements**) | ✅ all 6 chapters converted |
| Deltarune [percentage] [color] v1.3.1 | mod_config.json + `chapter_N/` | ✅ all 5 chapters converted |
| blockless_mantle_holder_arena | **bare data.win** (126 MB) | ✅ sized as chapter3 (0.00% difference vs 4.36% for the runner-up) |
| friend_inside_yellow | bare xdelta (no manifest) | ✅ **auto-detected chapter5** (matches the README) |
| ice-e_eram_mod | bare xdelta + DeltaPatcher | ✅ **auto-detected chapter3** (matches the INSTRUCTIONS) |
| everyitemmod 4.1 | UTMT `.csx` C# script | ⛔ explicit diagnosis + two workable paths given (no pretended support) |

#### The Kristal Ecosystem (GameBanana game **16251**, separate from DELTARUNE)

| package | type | result |
|---|---|---|
| KanaCole v1.0.0 | Kristal **project** (mod.json + mod.lua + assets/ + scripts/ + libraries/) | ✅ converted into a standalone `~Chapter:1:KanaCole` chapter (7 sprites / 1 sound) + printed a checklist of 18 Lua scripts to migrate by hand |
| StoryNarrators v1.0.0 | Kristal project | ✅ converted into `~Chapter:1:StoryNarrators Test` (7 sprites / 1 sound) + conversion report |
| Flowery Party Member | Kristal **plugin-style mod** (only scripts/ + assets/) | ⛔ stated plainly: it must run under a Kristal project and cannot be converted standalone (no pretended support) |
| X-Slash Recreation Library | Kristal library (lib.lua + lib.json) | ⛔ a library file, needs a host project |

**The distinction matters**: a Kristal **project** has its own mod.json (chapter/map/party) and can become a standalone Neutraled chapter;
a Kristal **plugin mod** only pushes content into a host project and is meaningless outside one — the tool says so plainly instead of producing a shell that will never take effect.

> Kristal's Lua logic (`scripts/**/*.lua`) **cannot be converted to GML/NTL automatically** (the languages differ).
> The conversion report lists every file still to migrate; the assets (sprites/sounds) are already converted and usable in the game directly.

### FAQ

**Q: Why does `--import-mod` say my package "cannot be converted automatically"?**
A: The package holds only UTMT `.csx`/`.dll` injection scripts that must run inside UndertaleModTool — there is no finished `data.win`.
Follow the hint, run UTMT once to obtain `new.win`, then use `--import-mod new.win --chapter chapterN`.

**Q: The mod does not take effect after import?**
A: Look at `[2/5] [warning] N mods provide a whole-package data.win` in the deployment log — it was most likely displaced by another base.
Use `--base-mod <id>` to make it the base, or reshape it into scripts/hooks/asset packs.

### Kristal Project → Playable Chapter (External-Engine Chapter)

#### Why It Cannot Simply Run

Kristal is a **LÖVE project** (`main.lua` + `conf.lua` + `data/`) with **no GameMaker data.win**,
so it cannot be loaded into the DELTARUNE runtime at all. Porting the engine (the state machine in `src/kristal.lua`) is not realistic.

#### The Approach: External-Engine Chapters

```
selected in chapter select
   → the game writes Neutraled/launch-request.json (exe / args / cwd / name)
   → the game exits (game_end)
   → the watcher process started by the GUI (--watch-external) sees the request
   → it launches LÖVE + the Kristal engine to run that project
```

**Benefit**: plugin loading, save progress and completion checks are **all native Kristal behaviour**, nothing has to be imitated.

#### Why the Detour (A Hard Limit)

Measured on this GameMaker runtime: there is **no built-in function to start a process at all** — `execute_program` / `execute_shell` /
`os_start_process` / `url_open` — **none of them exists** in the data.win string pool, so GML cannot launch a program by itself.

#### Usage

```powershell
# 1) put the Kristal engine in <game root>\Kristal-main and the LÖVE runtime in Neutraled\tools\love\
#    2) import the Kristal project (registers the external chapter + installs the project into the engine mods/)
ntl-gui.exe --import-mod <Kristal project dir> --name <name> --author <author>
# 3) deploy (generates a chapter entry with Kind=external and copies the project into <engine>\mods\)
ntl-gui.exe --deploy --chapter root
# 4) click "Deploy and Launch" in the GUI (the GUI also starts the watcher process), then pick it in chapter select in game
```

Import output:

```
mods/<name>/<author>/chapterN/
  ├── mod.json              contains kristal_external { exe, args, cwd, project, engine_mods, mod_name }
  ├── kristal/              full copy of the original project (self-contained, moves with the mod) → installed into the engine mods/ at deploy time
  ├── sprites/ sounds/      asset packs (can also stack onto other bases)
  └── CONVERSION.txt
```

#### Measured Log (2026-09-25)

```
[root] chapter registry loaded: 8 entries, highest chapter 7
[auto] auto-starting external chapter: timeline:1:kristal_kanacole:kanacole
[ext]  request body read back: 226 chars
[ext] external chapter "Kanacole": launch request written; exiting the game and handing over to the launcher
▶ external chapter "Kanacole" → launching ...\Neutraled\tools\love\love.exe ...\Kristal-main
✅ Launched
DELTARUNE exited: True      ← the game exited normally
KRISTAL RUNNING: pid=2196 title=Frostveil   ← Kristal is up
```

In chapter select: official chapters 1-7 are on page 1, **Kristal chapters on page 2** (`1 / 2` at the top right).

---

## How Multiple Whole-Package Mods Coexist (Three Routes)

> Background: `data.win`-style mods are mutually exclusive by nature — a chapter can have only one base.
> This document gives three **measured** coexistence routes, together with their respective limits.

### Route 1: Base (Simplest, but One per Chapter)

`references.assets = inherit` + `ref/data.win` → that mod is the base for this chapter.
When several mods fight over the base, Neutraled **reports it loudly** (written to `conflicts.json`); use `--base-mod <id>` to pick the base.

The **scripts / Lua hooks / GML patches / asset packs / `files/` overrides** of the remaining mods still take effect as usual —
that is the workhorse behind "all mods with non-conflicting features running at the same time".

### Route 2: Source-Level Diff Layer `--layer-from-base` (Recommended)

```powershell
ntl-gui.exe --layer-from-base <the mod's ref/data.win> --chapter chapter5 --name BossRush --author PrimeStrat [--dry-run]
```

#### Why Not a Bytecode Layer

A bytecode layer (`--extract-diff`) dies on **non-portable resource-pool indices**: Deltamod / GM3P packaging rebuilds the resource pool,
measured on 60fps: string pool +278 / function pool +8 / variable pool +252, and every index operand shifts.

#### The Three Steps of This Route

1. **Instruction-level diff** → a candidate set (fast, but full of index-shift noise)
2. **Decompile the candidate objects and compare the decompiled text** — index shifts do not change decompiled text (indices are already resolved to names),
   only real semantic changes do → the noise filters itself out
3. Really changed objects → exported as `patches/*.gml` + the patches section of `mod.json`;
   **new functions** (`gml_Script_*` / `gml_GlobalScript_*`) → exported as `gml/<function name>.gml`
   → at deploy time **the target base recompiles them itself**, the target allocates the indices, and the index problem disappears entirely

#### Measured Numbers (chapter5, official baseline)

| mod | instruction-level candidates | pure metadata diffs (excluded) | real changes | index noise | decompile failures |
|---|---|---|---|---|---|
| deltarune_60fps | 6040 + 52 new | 12016 | **1796** | 4288 | 8 |
| friend_inside_yellow | 2037 | 16021 | **5** | 2032 | 0 |
| battle_frontier_boss_rush | 4295 + 6415 new | 13763 | 5367 | 4240 | 1103 |

#### ⚠ Capability Limits: Code Changes + Added Functions + **New Objects/Events/Rooms** Can All Be Layered (since 2026-09-27)

Split apart, the 5367 "real changes" of BossRush look like this:

| Category | Count | Expressible as a layer |
|---|---|---|
| **Modifying** existing objects (decompile succeeded) | **55** | ✅ written to `patches/` |
| **New** objects/events/rooms (`gml_Object_*`, `room_*`) | **5312** | ✅ written to `objects/` + `rooms/` (see "New Object / Event / Room Injection" below); **sprites and other assets still need `--export-packs`** |
| Decompile failures | **1103** | ❌ no source obtainable |

**Both function prefixes can be added** (fixed 2026-09-27): `gml_Script_<name>` and `gml_GlobalScript_<name>` both route into the layer's
`gml/<name>.gml` (`LayerFromBase.StripScriptPrefix`). Before the fix the latter was judged "inexpressible" — dojo's
**150 `dj_*` functions are all `gml_GlobalScript_`**, so this routing is the watershed for whether dojo can be layered.
Also fixed in the same pass: **sub-entries** such as `gml_Script____struct___N_…` (`code.ParentEntry != null`) are no longer decompiled separately
(decompiling one on its own reports `Expected code entry to be root level`); their source is emitted inline by the parent entry.

Measured (dojo, chapter1): `instruction-level candidates: 633 changed + 151 new = 784 (plus 660 pure metadata diffs and 577 sub-entries excluded)`,
`source-level filter: 187 real changes / 596 index noise / 1 decompile failure` ⇒ output **patches 34 + gml 142 + inexpressible 8 + collisions 3**;
"inexpressible" dropped from **150 to 8**, and all 8 are **new object events** (`gml_Object_obj_dojo_Create_0` / `_Draw_0` / `_Other_4` /
`_Step_0` / `obj_dojo_act_projectile_Step_0` / `obj_dojo_arena_back_Draw_0` / `obj_dojo_back_Create_0` / `_Draw_0`);
decompile failures dropped from 191 to 1 (`gml_Object_obj_dojo_Draw_64 ← decompile result was empty`).
Spot-checked `gml/dj_act_timing_profile.gml` (1381 characters): content complete (`function dj_act_timing_profile(arg0, arg1) { switch (arg0) { case "timed_attack": return { beats: 1, span: 44, perfect: 2, good: 6 }; … } }`)
⇒ the parent-entry decompile brought the nested struct out with it.

The same shape appears in percentage_color (chapter1: `117 real changes / 670 index noise / 2 decompile failures` ⇒ 12 patches + 94 gml + **inexpressible 6**).

Completed 2026-09-27: `mods\pctobj\probe` has extracted all **five chapter1-5 layers** (per chapter `patches` 12 / 6 / 6 / 38 / 7, `gml` 94-97, `objects` 6); all five chapter outputs contain pct's new object `obj_colorfiltermenu` (5 events: `Create_0` / `Draw_75` / `KeyPress_27` / `Other_5` / `Step_0`) and the whole `scr_cf_*` script set;
re-verified on the real game chapter by chapter (development-time per-chapter smoke script, not shipped; takes `-Chapter N`, log `ch<N>-shots\run-log.txt`): **5/5 chapters start normally with no Code Error**; ch3's legend card shows the Chinese line "light and darkness in harmony,", and ch5's save screen shows the pct skin "DELTARUNE BUT IT'S COLORFUL!" ⇒ the layer's code + new objects take effect in the real game.

**Conclusion (updated 2026-09-27: implemented)**: `--layer-from-base` can now express three kinds of change —
① **modifying** existing logic (`patches/`); ② **adding function libraries** (`gml/`, recognising both the `gml_Script_` / `gml_GlobalScript_` prefixes);
③ **adding objects / events / rooms** (`objects/` + `rooms/`: `Injector` creates the `UndertaleGameObject` + event entries,
compiles the GML into new code entries; `LayerFromBase` writes the new objects/events/rooms into the `mod.json` declaration).
So dojo's `obj_dojo` entry object and `room_dojo` can be stacked as a **layer** on top of the Chinese-localisation base, with no need to be a whole-package base;
the added parts of percentage_color work the same way (**sprites and other assets still rely on `--export-packs`**; a layer carries code only).

Measured (dojo, chapter1): deployment log `new objects total: 5 created / 1 already present / 14 events / 0 skipped`;
real-game log (`%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`) `NTLDBG7-DOJO obj=353` ⇒ the new objects can, at runtime,
be fetched by `asset_get_index("obj_dojo")`, and the event code really runs inside the game.

Measured: with bfr disabled and only its 55-patch layer kept, the chapter5 output drops from **229 MB to 158 MB** — its 1851 sprites are gone.
The assets have to be supplied via `--export-packs` (see below).

> friend_inside_yellow appears to change 2037 objects but actually changes only **5** — all the rest is index noise from repackaging.

Output: `mods/<name>/<author>/<chapter>/{mod.json, patches/*.gml, gml/*.gml, objects/*.gml, rooms/, LAYER_REPORT.txt}`;
the report contains **change samples** (baseline line → changed line) for manual verification, plus the list of decompile failures.

#### ⚠ A Layer's New Scripts Must Be a **Bare Function Body** (`ScriptUnwrap`, fixed 2026-09-27)

`gml/<name>.gml` injects the **function body of a code entry**, not a GML source file. Writing
`function name(params) { … }` is treated by GameMaker as a **function definition**, creating a separate empty shell script (script name
`<function name>_gml_Script_<file base name>`, instruction count 0); at runtime a call such as `dj_path("true_config.ini")` then lands on the shell,
**returns 0 without an error**, and further down `ini_open(0)` fails silently ⇒ the next `ini_read_*` throws
`Trying to read from undefined INI file at gml_Script_scr_84_init_localization` (Code Error dialog;
`--gml-check` cannot catch it — a pure runtime error).

Measured (real-game probe, three scripts in the same diagnostic layer):

| Form | Before the fix | After the fix |
|---|---|---|
| `return "BODY:" + string(argument0);` (bare body + `argument0`) | `t_body=[BODY:x]` ✅ | same ✅ |
| `function t_wrap(arg0) { … }` (wrapped, function name == file base name) | `t_wrap=[0]` ❌ + empty shell `t_wrap_gml_Script_t_wrap` | `t_wrap=[WRAP:y]` ✅ |
| `function t_inner(arg0) { … }` (wrapped, function name != file base name) | the call throws outright ❌ | `t_inner=[MM:z]` ✅ |

The fix: before injecting, `builder/ScriptUnwrap.cs` splits the source into **one script per top-level `function`** (script name = function name),
replaces the function header with `var <param> = argument<i>;` (and, when a default exists, adds `if (is_undefined(<param>)) { <param> = <default>; }`);
it first masks strings/comments into spaces before looking for `function` at depth==0, and keeps one script named after the file base name for top-level code outside definitions.
All 142 dojo `dj_*` scripts plus the 94 percentage_color scripts therefore land (deployment log `script unwrapping: 238 files / 252 scripts`),
and `dj_path("true_config.ini")` now returns the real path. `Neutraled/api/*.gml` (`ntl_log` etc.) were already bare-body form and are unaffected.

#### ⚠ When Several Layers Ship `gml/main.gml`, Each Needs Its Own Entry

A layer's entry point is by convention `gml/main.gml`; at injection time script resource names are de-duplicated (the second mod's `main` becomes `ntl_<id>_main`),
and the old code judged "is this an entry" on the **de-duplicated name** ⇒ only the first mod's main was registered, the other mods' `entry` stayed empty,
and `ntl_run_mods.gml` skipped them outright when `_entry == ""` (measured `mods run: 1/11`, with a single `-> main` in the log).
On 2026-09-27 this changed to judging by **source name** (`Injector.cs` stage 0); now `mods run: 3/11`, and the log shows both
`[mod] load layer.60fps_layer.badartadventure -> main` and `[mod] load layer.ntldbg.diag -> ntl_layer_ntldbg_diag_main`.

#### ⚠ Layers Carry Code Only, Not Assets: the `--asset-guard` Asset-Name Guard (since 2026-09-27)

A layer's `gml/` / `patches/` / `objects/` hold **code**; sprites, sound effects and shaders do not enter the layer.
When code references an asset by name and that name is absent from the output, the two writing styles behave completely differently:

- **Bare identifier** (`spr_heart`): a compile-time unknown identifier, the deployment fails outright — visible;
- **String form** (`asset_get_index("sh_color_filter")`): compiles through without complaint and silently returns **-1** at runtime —
  effects and sounds quietly vanish, or it only blows up in some room or at some boss.

The guard runs automatically during deployment (`Injector` stage 2.8, once the output asset set is finalised), and can also be run on its own:

```
ntl-gui.exe --asset-guard <data.win> "<layer dir[;dir…]>"
```

Two criteria:

- **String type (no false positives)**: a literal argument to `asset_get_index` / `sprite_exists` / `sound_exists` / `audio_exists` /
  `font_exists` / `background_exists` / `shader_exists` / `script_exists` / `room_exists` / `object_exists` …
  that is absent from the output ⇒ the name and `file:line` are reported;
- **Declarative type**: when a mod ships its own `ref/data.win` (whole-package mod / converted output, ≤128 MB), identifiers that "look like an asset name (`spr_` `snd_` `obj_`
  `sh_` … prefix) + absent from the output + actually present in that mod's own data.win" ⇒ report
  "this name exists in the mod's ref/data.win". Pure layers (no ref/data.win) skip this rule,
  otherwise local variables and function names would be reported as asset names.

**Warn only, never abort** (a missing asset is usually the mod's own choice, not a deployment error). Measured (2026-09-27, chapter1 output):

```
    [warning] layer.dojoobj.probe: code references 1 asset name that does not exist in the output
        obj_bullet_knight_crescentGenerator ← gml/dj_signature_start.gml:67(asset_get_index literal)
    [warning] layer.pctobj.probe: code references 4 asset names that do not exist in the output
        sh_color_filter ← gml/scr_cf_refresh_shader_assets.gml:3(asset_get_index literal)
        sh_picker_wheel ← gml/scr_cf_refresh_shader_assets.gml:4(asset_get_index literal)
  Asset name guard: 2 mods / 5 asset names (**warn only, never abort**)
```

Both are genuine: `sh_color_filter` is percentage_color's **filter shader** (`gml/scr_cf_draw_composite.gml:52 shader_set(…)`),
it exists only in pct's own `ref/data.win` (`sdump --res` counts `Shaders n=1`), whereas **the output has `Shaders n=0`** —
because `references.assets: inherit` only takes effect when "this mod is the base" (see "Coexistence Rules").
`obj_bullet_knight_crescentGenerator`, by contrast, is dojo's **unguarded**
`instance_create_depth(480, 160, 0, asset_get_index("…"))` in the `pattern == "knight_crescents"` branch (the object is missing even from dojo's own chapter1 data.win — an upstream leftover).

**No false positives on concatenated names (fixed 2026-09-27)**: for expressions that only take shape at runtime, such as `asset_get_index("spr_" + checkstring + "_idle")`,
the literal is only a name fragment; the guard skips it and reports the skipped count in the summary (`(7 more concatenated names, e.g. "spr_" + x, formed at runtime, not judged)`).
The criterion is "the literal is immediately followed (after skipping whitespace) by `+`"; see `IsConcatenated` in `builder/AssetNameGuard.cs`.
Before the fix, `60fps_layer`'s chapter2/3/4 were falsely reported as missing `spr_` / `snd_speak_and_spell_` (`patches/gml_Object_obj_spritecomparer_Draw_0.gml:24` and others).

To actually carry assets into the output: `--export-packs` (sprites / sound effects / fonts, see "Route 3"); **shaders can now travel with a layer/package too** (`shaders/`, see the next section).

#### ✅ Shader Asset Packs `shaders/` (`--export-shaders`, since 2026-09-27)

`--export-packs` covers only sprites / sound effects / fonts; **shaders (`UndertaleShader`) previously had no channel at all** — a non-base whole-package mod could contribute code only,
so percentage_color's filter never obtained `sh_color_filter` (at runtime `asset_get_index` returned -1 and the filter failed silently).

Shaders are now an asset pack too: directory `<mod chapter dir>/shaders/*.json`, imported at deploy time by **stage 2.42** of `builder/Injector.cs`
(after the built-in font pack, before the 2.45 references copy); the log line is printed after `shader asset pack: <mod id>`.

```
ntl-gui.exe --export-shaders "<source data.win>" "<output dir (mod chapter dir)>" [--base "<official baseline data.win>"]
```

- With `--base`, only shaders that "the baseline lacks / that differ from the baseline" are exported (same semantics as `--export-packs`); without it, everything is exported.
- JSON fields mirror UTMT's `ImportShaders.csx`: `Name` / `Type` (`GLSL_ES` / `GLSL` / `HLSL9` / `HLSL11` / `PSSL` / `Cg_PSVita` / `Cg_PS3`) / six source strings /
  `VertexShaderAttributes` / base64 of eight raw byte blobs (`HLSL11_VertexData` etc., `null` = no data for that platform).
- Import **replaces same names and appends new ones**: `shader import: 1 added / 0 replaced / 0 skipped` → `shader imports total: 1`.
- Strings must be remapped (`sh.Name = data.Strings.MakeString(def.Name)`) — an `UndertaleString` belongs to each data file individually and cannot be moved across files.
- New `shaders/*.json` files automatically invalidate the deployment cache (`AppendModDirFingerprint` in `Cache.cs` folds the relative path + size + timestamp of every file in the mod directory into the signature).

Measured (2026-09-27): the percentage_color layer now ships `shaders/` (chapter1 has just one, `sh_color_filter` — pct's ch1 package contains only that one;
chapter2-5 have 6 each: `shd_hue` / `shd_grayscale` / `shd_dissolve` / `shd_fade` / `shd_hsl` / `sh_color_filter`),
and after deployment `sdump --res sh_` counts `Shaders n=1 sh_color_filter` in the chapter1 output (previously `n=0`); the guard's warnings for pct dropped from 4 to 3 —
the remaining `sh_picker_wheel` / `sh_ui_panel` / `sh_ui_blur` are missing even from pct's own package (in the whole project they are only ever assigned, never used — an upstream leftover), and do not affect the filter.

> Tooling: `sdump` (a development-time tool, not shipped) has three usages — `sdump <data.win> [keyword]` (script/code entry names and duplicates, empty-shell check),
> `sdump <data.win> --res [keyword]` (counts and matching names for 26 kinds of named assets),
> `sdump <data.win> --code <entry name> [keyword]` (**decompiles one code entry and prints/filters it line by line**, added 2026-09-27;
> note that `--probe-code` only gives instruction-level evidence and `sdump <data.win> <keyword>` only matches entry names — neither shows source; source-level verification needs `--code`).
> Implementation note: `GlobalDecompileContext` lives in the **`UndertaleModLib.Decompiler`** namespace (not `Underanalyzer.Decompiler`, which only provides `DecompileContext` / `IDecompileSettings`),
> and the sdump csproj adds `<Reference Include="Underanalyzer"><HintPath>…\builder\bin\Release\net9.0\Underanalyzer.dll</HintPath></Reference>`.
> the csproj also points `OutputPath` straight at `E:\steam\steamapps\common\DELTARUNE\Neutraled\builder\bin\Release\net9.0\` (`AppendTargetFrameworkToOutputPath=false`),
> so the invocation is fixed: `dotnet "…\Neutraled\builder\bin\Release\net9.0\sdump.dll" <data.win> --code <entry name> [keyword]` — **data.win first, `--code` in the middle**;
> getting the order wrong (`--code` as the first argument) reports `Could not find file 'E:\--code'`; do not misread that as "the dll is an old build".
#### ⚠ A Layer May Not Override the Objects Neutraled Itself Patches (`patch_skip`)

Neutraled's menu / text injection is a **text-level find/replace**, and the injection points are a fixed set of objects (`obj_darkcontroller`'s
`Draw_0` / `Step_0`, `obj_writer_Draw_0`, `obj_custommenu_Create_0`, `obj_savemenu_Draw_0`,
`scr_texttype`, `snd_play` / `snd_init` / `mus_loop` / `mus_play`).
The patches produced by `--layer-from-base` are **whole-script overrides**; once they cover these targets, Neutraled's injection lands on discarded old text.

Example (2026-09-27, 60fps layer): after the layer covered `gml_Object_obj_darkcontroller_Draw_0` / `_Step_0`,
our own find/replace then inserts one more line and shifts lines again ⇒ in the output `draw_text(_xPos, yy + N)` shows
`395:4` (4 lines stacked at the same y) and `360:2`, while the CONFIG page sprouts both the layer's `Mod Settings / Game Speed / Fast Text Skip`
and our own `ntl_settings_row_draw(`.

The fix (built into the builder, applied on both sides):

- `Injector.ReservedPatchTargets` (10 targets) + `Injector.IsReservedPatchTarget(string)`: when the patch stage hits one, it prints
  `[warning] {mod}: {target} is a built-in Neutraled patch target… (use patch_skip instead)`.
- When `--layer-from-base` hits a reserved target it **no longer emits a patch file**; it writes `patch_skip` into mod.json instead,
  with a `[collision]` notice in both the report and the console.
- The cost: the layer's changes to those objects **do not take effect** — 60fps's own CONFIG page (Game Speed / Fast Text Skip / stick smoothing / 360 Gerson)
  can no longer be reached and stays at defaults (the 60 fps frame rate comes from the `__init_global` patch the layer keeps).

Measured (2026-09-27, the 60fps six-chapter layer, patch counts ch1 422 / ch2 1589 / ch3 1841 / ch4 1717 / ch5 1749 / root 8):
before `patch_skip` the output carried two sets of menu text; afterwards `Mod Settings / Game Speed / Fast Text Skip / Overworld Stick`
**all disappear**, and the line layout returns to `150 / 185 / 220 / 255 / 290` + `360` (Return to Title) + `395` (Back),
while 60fps itself is still there (`room_speed = 60`, `fps_scale`, `scr_fps_lerp_rate(`) ⇒ what should be separated is separated.
**Follow-up (2026-09-27): layers that already produced such patches are no longer limited to a warning.** `--layer-from-base` now skips reserved targets, but layers written by hand or by earlier builds
may already carry them (`layer.bossrushlayer.primestrat`'s chapter5 overrode `gml_Object_obj_darkcontroller_Draw_0` / `_Step_0` wholesale, ~60-70 KB each).
That case now switches to a **three-way merge**: `BasePatchMerger.TryCreate(..., extraTargets)` brings "the reserved targets the layer actually touched" into the merge set
(base = official baseline / ours = the current output (already containing Neutraled's built-in injection) / theirs = the layer patch); conflicts still conservatively take ours ⇒
**the built-in injection points survive and the layer's own changes go in too**, log: `[Merge] {mod}: {target} is a built-in Neutraled patch target, switched to three-way merge (built-in injection points preserved)`.
(without `gameRoot` / `chapter`, or with the official baseline backup missing, it falls back to the old whole-script override + `[warning] … use patch_skip instead`.)

Source-level verification of the output (2026-09-27, chapter5, `sdump <data.win> --code <entry name> [keyword]`):
in `gml_Object_obj_darkcontroller_Draw_0` (1952 lines) line 161 is `ntl_settings_row_draw(_xPos, _selectXPos, (yy + 325) - _ntl_cfg_off);`,
lines 299 / 338 are the layer's `draw_set_color((room == 54 || scr_bossrush_active()) ? 8421504 : 16777215);`;
in `gml_Object_obj_darkcontroller_Step_0` (1805 lines) line 245 is `ntl_settings_row_press()` and line 482 is `ntl_modmenu_page_step()`,
while lines 333 / 367 are the layer's `scr_bossrush_townreturn();` ⇒ **the built-in injection points and the layer's changes both exist in the output** (before the fix the layer wiped them with a whole-script override).

Real-game verification (2026-09-27, chapter1, development-time automated keypress script, not shipped): after entering the game, `C → →×3 → Z` hits the settings page on the first attempt,
dr-api.log records `[settings page] entered: our rows drawn (submenu=30 coord30=0)` and `[menu] opened the Mod settings panel (submenu=51 coord30=5)`;
the same heart-probe line carries `room_speed=60 fps=60 fps_real=285.71` ⇒ **the layer really takes effect in the real game** (vanilla chapter1 has `room_speed` 30).
Screenshots `02-config-page.png` (the CONFIG page has only our 7 rows, no stacked lines)
and `04-panel.png` (the MOD settings panel opens normally, the heart sits before "Chapter Select"), with no Code Error throughout.

#### ⚠ Layer vs Layer: Several Layers Patching the Same Object (fixed 2026-09-27)

When two layers change the same object, deployment applies **whole-script overrides** in mod order, and the earlier layer's changes are silently swallowed.
Example: in the full-mods setup, chapter1's `gml_Object_DEVICE_MENU_Step_0` is contested by `layer.60fps_layer.badartadventure`
+ `layer.dojoobj.probe` + `layer.pctobj.probe` — only the last-loaded pct version (680 lines) survives in the output,
dojo's `dj_open()` menu entry and 60fps's `global.fps_scale` are gone (pressing D no longer enters the dojo and `DOJO_LOGS\dojo.log` stops growing).

**The fix has two steps (both required)**:

1. **Bring contested targets into the three-way merge**: stage 2.5 of `Injector.cs` first counts how many layers change each patch target (`patchOwners`),
   and adds the targets with `owner > 1` to the `BasePatchMerger.TryCreate(..., extraTargets)` set;
   log `inter-layer contention: {N} objects patched by several layers, all switched to three-way merge` + one line per target
   `[Merge] {K} layers all change {target}, switched to three-way merge (so a later layer does not override an earlier one wholesale)`.
2. **Chained merging (the key part)**: patches are written **queued** via `group.QueueReplace(...)`, and the queued text is not yet visible in `data.Code`
   — so when the second layer merges, `ours` is still the old text "before the first layer", the merge result lacks the previous layer's changes,
   and the last layer to queue still swallows everything before it. `BasePatchMerger` now keeps its own `_pending[target] = the text this pass will write`,
   and later layers chain onwards with that as `ours` (`_curCache` / `_vanCache` also cache the decompile results).

Output verification (2026-09-27 chapter1, re-checked in the early hours of 2026-09-28 on **the output after a full-mod redeploy**, command `sdump "E:\steam\steamapps\common\DELTARUNE\chapter1_windows\data.win" --code gml_Object_DEVICE_MENU_Step_0 <keyword>`):
the same entry went from 680 lines to **691 lines**: line 3 `dj_open();` (dojo), line 638 `scr_cf_init();` (pct),
lines 682-683 `ONEBUFFER -= (1 / global.fps_scale);` (60fps) — **the changes of all three layers are present at once**.

Contention survey (2026-09-27, all mods enabled, counted by `patches/*.gml` file names): root 0 / chapter1 **13** (452 patches in total) /
chapter2 **4** (1591) / chapter3 **5** (1843) / chapter4 **6** (1749) / chapter5 **36** (1779);
chapter1's `DEVICE_MENU_Draw_0` / `DEVICE_MENU_Step_0` / `obj_time_Create_0` are three-way contests, and chapter5's are mostly the 60fps layer vs the bossrush layer.

Real-game verification (2026-09-27, full-mods chapter1): after start-up the game sits on the DEVICE menu (save-selection page),
clicking the `[D] DOJO` box at the top right (or pressing `D`) ⇒ dojo starts normally and `DOJO_LOGS\dojo.log` shows a new session
`INIT chapter 1 → SESSION START chapter=1 → INTRO start → [1|20] ROOM room_dojo battle=0 → INTRO end`,
the screenshot `03-after-click.png` is dojo's XANZO1 splash screen;
on the same screen pct's title skin "Chapter 1 DELTARUNE BUT IT'S PERCENTAGE COLOR" coexists with the `[D] DOJO` prompt ⇒
**the contention fix holds in the real game**. Reproduction script (development-time, not shipped; pure ASCII, `powershell -File … -Chapter 1`, about 75 s).

Re-check (2026-09-28 00:38, **after the full-mod redeploy (v7)**): the three output-level markers are still there (same command, entry **691 lines / instr 2093**, line 3 dj_open();,
line 638 scr_cf_init();, lines 682-683 global.fps_scale); in the real game DOJO_LOGS\dojo.log mtime=**00:38:12** size=2336 opened a new session
"[1|0] INIT chapter 1 → SESSION START chapter=1 → INTRO start → [1|20] ROOM room_dojo battle=0 → INTRO end",
screenshot at the same path (this time the XANZO1 splash carries pct's colour filter ⇒ the dojo layer and the pct layer take effect simultaneously).

> ⚠ Smoke-script pitfall (2026-09-28): phase 1 of the script **hammers Z 26 times** (1.6 s apart) —
> chapter1 loads fast, so this Z burst picks the save and rushes into the game; by the time D is pressed the save-selection (DEVICE) menu is long gone ⇒ the after-click shot is in-chapter gameplay,
> dojo.log has no new session (**it looks like a broken output, but it is not**). Switching to a variant (also not shipped: only phase 1 changed to "wait 18 s for the menu to appear by itself") reproduces it reliably;
> large chapters (ch2-5, big data.win, slow loading) pass even with the old script, because the opening sequence eats the Z presses.

The `--lint` / `--doctor` warning `**patch conflict**: {K} mods all override '{target}' wholesale` is still reported (it describes the fact that "the same target was declared"),
but when the base ≠ the official baseline and an official baseline backup exists, the actual result is a **merge**, not a discard; without the backup it falls back to a whole-script override + `[warning] {K} layers all change {target}… (official baseline backup missing, cannot three-way merge)`.

#### When the Base Is Not the Official Baseline: Three-Way Merge of Patch and Base

A patch file is a **whole-script override** (content = official baseline + that mod's changes). When the base itself is not the official baseline (a Chinese-localisation package, dojo as base, …),
a direct override **wipes the base's changes to the same object along with everything else** — the consequence is especially visible
when both sides have changed core objects of this kind, such as `obj_battlecontroller_Step_0` / `obj_heart_Step_0`.

The fix (built into the builder): before deployment enters the patch stage it builds a `BasePatchMerger` (`Neutraled\builder\PatchMerge.cs`),
doing a **line-level three-way merge** for each patch target: base = official baseline source (decompiled from `backup/<chapter>_windows/data.win`),
ours = the base's current source, theirs = the patch source. It computes the baseline↔one-side change hunks for each, then groups them by **baseline coordinates**:
if only one side touched a group ⇒ that side is used; if both touched it differently ⇒ one conflict is recorded and the **base (ours) is conservatively taken**.

Three pass-through cases (these use the patch as-is, with no merge):

- the target is not in the "base change set" (the base never touched it);
- `PreWriteRepairs.SameInstructions` determines that the base is only an **index shift**;
- the normalised base / ours / theirs texts are identical.

Log and report: one deployment-log line `three-way merge: N objects (M conflicts) / K failures`, with per-object detail written to
`Neutraled\cache\merge-<chapter>.txt` (`[Merge] … N change hunks, no conflicts` / `[Conflict] … (base version conservatively kept)`) [prefixes capitalised in the 2026-11-29 builder English round; older logs use `[merge]` / `[conflict]`].

Measured (2026-09-27, Chinese localisation as the base, all six chapters with 0 conflicts and 0 failures):

| Chapter | root | ch1 | ch2 | ch3 | ch4 | ch5 | Total |
|---|---|---|---|---|---|---|---|
| Merged objects | 3 | 4 | 9 | 30 | 18 | 27 | **91** |

chapter4 samples: `gml_Object_obj_titan_enemy_Step_0: 87 change hunks, no conflicts`, `obj_holywatercooler_enemy_Step_0: 28 hunks`,
`obj_round_evaluation_Draw_0: 26 hunks`, `DEVICE_MENU_Draw_0: 18 hunks`.

Counter-example (same day, **dojo deliberately set as the base** for a stress test, chapter1): `mod patches: 456 overrides`, `three-way merge: 44 objects (6 conflicts) / 0 failures`,
conflict examples `[merge conflict] gml_Object_obj_grazebox_Collision_obj_collidebullet: 1 hunk (base version kept)`, `gml_Object_obj_heart_Step_0: 5 hunks`
⇒ on a conflict it is better to lose one frame-rate tweak than to wipe the base's changes.

Self-test: `ntl-gui.exe --merge-selftest` (17 test cases: neither side changed / one side changed / both sides changed at different places / same-line conflict takes the base / insertion at the same point /
head/tail insertion / deletion colliding with a change / empty base|patch|ours / a 2200-line file taking the unique-line-anchor branch / line-count preservation).

Limits: the three-way merge handles only the overlap between "objects the patch covers" and "base changes"; it **does not handle objects newly added by a layer** (see the previous section).

#### A Layer's Own Settings Page: Use the NTL Mod Interface Instead (in the Layer's `gml/`)

The objects yielded via `patch_skip` often include the layer's **own settings page** (60fps's `submenu == 50` page).
The layer cannot take that page back — the right move is to **move the toggles into Neutraled's "Mod Settings" panel**:

```
mods/<layer name>/<author>/<chapter>/gml/*.gml    # file name = script name; the one named main.gml is the entry (runs once at game start)
```

The entry calls `ntl_menu_add(id, label, value, action script name, description)` to register a row; after the action script changes state,
`ntl_menu_set_value(id, ...)` refreshes the value — for the interface semantics see [MODMENU-API.md](MODMENU-API.md) (§5 is exactly this 60fps example).


Measured (2026-09-27, 60fps layer, 12 .gml files per chapter): the deployment log shows
`mod scripts: 16 (entries: main, ntl_ntl_chapter_c3a8e36c4_main)`, `mod patches: 422 overrides / 0 local replacements / 0 skipped`;
in the real game (chapter4, development-time automated keypress script, not shipped), after the panel opens dr-api.log records:

```
[mod] load layer.60fps_layer.badartadventure -> main
[menu-api] [api] panel items registered: fps.ow_stick / fps.bt_stick / fps.debug / fps.gerson / fps.speed / fps.textskip
[menu-api] [api] triggers fps_ntl_toggle_ow / fps_ntl_toggle_bt / fps_ntl_toggle_textskip
[ui] [panel] sprite resolution: spr_heart=3695(16x16) … ⇒ selected index=3695 name=spr_heart room_speed=60 fps=60 fps_real=259.88
```

Screenshots `05-fps-row1-ow.png` (`Ground 360° stick  Off`) and
`06-fps-row1-toggled.png` (becomes `Gradual` after Z; the Chinese description line at the bottom renders correctly) ⇒ the toggles are back in the player's hands.

Two details:

* Text in a layer's `gml/` must be written as **string literals** (the deployment-time font completion scans `mods/**/gml/*.gml`; strings assembled at runtime are not seen ⇒ they draw as blank holes);
* If another mod already has `gml/main.gml`, deployment prints `[warning] script name conflict main -> ntl_<modid>_main` (the manifest uses the renamed name and it still runs).

> chapter5's 44 "inexpressible" entries are **non-script code entries** newly added by the layer: half are **new events on existing objects**
> (`Draw_76` / `Draw_77` = Pre-Draw / Post-Draw, `Step_1` = Begin Step), half are **events of new objects**.
> patches require the target to exist and `gml/` can only add functions, so ch5's smooth camera / side-scrolling sections still have to be expressed by a whole-package base.
>
> ⚠ Probe-layer pitfall (hit in the real game on 2026-09-27): when using `--layer-from-base --name <probe>` to gather feasibility numbers,
> the output **lands as an enabled mod** (`mods/<probe>/<author>/<chapter>/`). It takes part in the next deployment carrying half a mod
> (dojo's 34 patches reference a non-existent `obj_dojo`) ⇒ the real game hits `Code Error` outright.
> **after gathering numbers you must delete the probe directory and redeploy** (`mods/dojo_merge_probe` and `mods/pct_probe` have been deleted).
### Route 3: Asset Pack Export `--export-packs`

```powershell
ntl-gui.exe --export-packs <the mod's ref/data.win> --chapter chapter5 [--out <dir>]
```

Exports the sprites / sounds / fonts in a data.win that are **new or changed relative to the official baseline** as Neutraled asset packs
(`sprites/*.json + PNG`, `sounds/*.json + audio`, `fonts/*.json + glyphs`),
which `SpriteImport` / `SoundImport` / `FontImport` then import into **any base** —
assets involve no index portability, so they stack naturally.

Typical case: a whole-package mod such as BossRush that "changes code + adds 1851 sprites" —
take the behaviour layer with `--layer-from-base` and the asset layer with `--export-packs`, and it no longer needs to monopolise the base.

#### End-to-End Verification (measured 2026-09-25)

Goal: make **two whole-package data.win mods take effect at the same time** (physically impossible before).

| Step | Result |
|---|---|
| 1. Run source-level filtering on `friend_inside_yellow`'s 2037 candidates | **only 5 real changes** (2032 index noise, 0 decompile failures) |
| 2. Disable its whole-package mod (it no longer fights for the base) | — |
| 3. Deploy chapter5 (base switched to **BossRush**'s data.win) | `mod patches: 5 overrides / 0 skipped`, compile succeeded, output 229 MB |
| 4. Start the game and enter chapter5 | **zero errors**: `current chapter: chapter5` / 7 hooks / Kristal layer ready |

All 5 patches are real game objects (obtained by decompiling and recompiled into the base):
`scr_item_to_doki`, `scr_weaponinfo`, `obj_blue_enemy_Other_22`, `obj_ch5_DWCL03_Step_0`, `obj_dw_fcastle_cafe_Create_0`

#### Asset Pack Export Measured (BossRush, chapter5)

```
Sprites: exported 1851 / Sounds: exported 150 (1 more has no embedded data and is skipped)
Export complete: 2001 assets in total -> packs-bfr/ (sprites 10109 files / sounds 300 files)
```

This **matches the known increment exactly** (+1851 sprites / +151 sounds) (that 1 sound has no embedded data, being an external audiogroup, and is correctly skipped).

Measured semantics of three cases:
| Scenario | Result |
|---|---|
| file vs itself | explicitly says "baseline and source are the same file → export everything" → exports all assets of that file (launcher: 8 sprites + 9 sounds + 10 fonts) |
| dojo vs official chapter5 | **0 exported / 8538 unchanged** (dojo really adds no assets; correct behaviour) |
| BossRush vs official chapter5 | **1851 sprites + 150 sounds** |

#### Measured Cases (2026-09-27): Two "Whole-Package Mod → Stackable" Shapes

**① Code-only change → source-level diff layer** (`blockless_mantle_holder_arena`, chapter3)

```powershell
ntl-gui.exe --layer-from-base "Neutraled\mods\blockless_mantle_holder_arena\unknown\chapter3\ref\data.win" --chapter chapter3 --name blocklesslayer --author unknown
```

| Metric | Result |
|---|---|
| instruction-level candidates | 791 (plus 8471 pure metadata diffs excluded) |
| real changes / index noise / decompile failures | **1 / 790 / 0** |
| output | `Neutraled\mods\blocklesslayer\unknown\chapter3\` (id `layer.blocklesslayer.unknown`, patches 1) |
| the only patch | `patches\gml_Object_obj_shadow_mantle_bg_Create_0.gml` (whole-script override: `tile_grid[i][j] = 1;` grid = the block-less version of the arena) |

Evidence of the effect comes from `--probe-code` (which reads the **deployed output**, not the mod's ref):
`gml_Object_obj_shadow_mantle_bg_Create_0` instruction count **vanilla 385 → layer 287 → deployed chapter3_windows\data.win 287**;
in the same deployment log `mod patches: 1842 overrides` = 60fps layer 1841 + blockless layer 1.

**② Asset-only change → asset pack** (`ice_e_eram_mod`, chapter3)

This mod's `--extract-diff` reports "no bytecode difference at all relative to the baseline" (code objects 9262=9262, all four pools identical, sprite/sound/room/font counts all identical);
only a string multiset comparison revealed the substance: the mod has 60 more printable strings than vanilla, all of them PNG chunk markers (`IHDR`/`sRGB`/`PLTE`/`tEXtSoftware`/**`Paint.NET 5.1.12`**) ⇒ the content is simply **replaced textures**.

```powershell
ntl-gui.exe --export-packs "Neutraled\mods\ice_e_eram_mod\unknown\chapter3\ref\data.win" --chapter chapter3
```

Exported **11 assets** (`spr_board_imonfire`, `spr_shadow_mantle_bomb/dash/fire/idle…`; sounds 0 exported / 401 unchanged / 115 without embedded data, fonts 0 exported / 17 unchanged).
After placing `sprites/` (51 files) next to the mod's `mod.json` and deploying, the chapter3 log shows:
`sprite asset pack: converted.ice_e_eram_mod.unknown` / `sprites: 0 added / 40 frame replacements / 0 skipped (1 texture page)` / `sprite imports total: 40`
⇒ **the whole-package mod's texture changes stack onto the Chinese-localisation base** (the base is still `converted.hanhua.hanhuazu`; no monopoly needed).

> ⚠ The default output directory of `--export-packs` is inferred from the **source path**: when the source is written as `<mods>\<name>\<author>\<chapter>\ref\data.win`,
> the `ref` in the path is taken as the author directory ⇒ assets land in `Neutraled\mods\ref\converted\<chapter>` (an orphan directory that is never loaded).
> Either pass `--out <dir>` explicitly, or move the exported `sprites/`/`sounds/`/`fonts/` next to the target mod's `mod.json`.
#### Round-Trip Consistency (export → feed back through the real importer → item-by-item + pixel-by-pixel comparison)

Measured with a temporary verification project (`packtest.exe roundtrip`): **100% lossless after the fixes**:

| Metric | Before the fixes | After the fixes |
|---|---|---|
| sprites `exact_match` | 650 / 1851 | **1851 / 1851** |
| sprites `meta_diff` (frame count/size mismatch) | **999** | **0** |
| sprites `pixel_diff` | 532 | **0** |
| sounds `exact_match` | 150 / 150 | **150 / 150** (byte-identical) |

That required fixing three **importer** bugs (the export side was lossless all along — FNV-1a over 200 million bytes showed 0 differences):

1. **A multi-frame new sprite kept only frame 0** (`SpriteImport`): after frame 0 creates the sprite, `FirstOrDefault(name)` for frame 1 hits it immediately →
   the "existing sprite" branch is taken → `frameIdx < Textures.Count` is false → the frame is silently dropped (the append branch is unreachable for new sprites).
   → frame placement became a three-state replace / append / out-of-range decision. **999 multi-frame sprites were recovered this way.**
2. **Texture composition semantics**: `Composite(Over)` normalises the hidden RGB at alpha=0 and rounds alpha →
   switched to `Composite(Copy)` (frames do not overlap, so Copy semantics are safe); pixel differences 532 → **0**.
3. **Nullable semantics of font Shift**: `Shift != 0 ? Shift : w` turned glyphs with a genuine Shift=0 into the glyph width → `Shift` became `int?`.

> Known blemish: a zero-size glyph is written as a 1x1 transparent placeholder (preserving the frame index, never silently dropping a frame); font import uses a single 4096² page, so glyphs exceeding the page are truncated (the importer warns).

### Fidelity of Bytecode Copying (`--verify-refcopy`)

Using the **decompiler as an oracle**: decompile from the source file → copy into the target with `RefCopy` → decompile again inside the target → compare the text.

```powershell
ntl-gui.exe --verify-refcopy <source data.win> <target data.win>
```

Measured (60fps → official chapter5 baseline, 60 samples):

| Before fix | After fix |
|---|---|
| Fidelity 52 / **text mismatch 4** / failed 4 | Fidelity **56** / **mismatch 0** / failed 4 |

#### Fix log: two real bugs

1. **Same-name entries not replaced** — `RefCopy` created new entries via `CreateEmptyEntry`, so same-named duplicate objects appeared in the target;
   while deployment and the game take the **first** one via `Code.ByName()` (the old one, unmodified) → changes to `references.codes` **silently stop taking effect**.
   Now changed to reuse the same-name entry, and to count how many were replaced.
2. **double constants corrupted** — `UndertaleInstruction`'s `ValueInt/ValueLong/ValueDouble` share the same 8-byte storage,
   and **the `ReferenceType` setter rewrites that storage**. The original code set the value first and `ReferenceType` afterwards,
   so `0.7 → 8.49E-315` (denormal garbage), `0.1 → approximately 0`.
   Now changed to **set metadata fields first, the value field last** (reproducible with `--probe-selftest`).

#### Remaining boundary cases (honest disclosure)

The remaining 4/60 failures are all **control-flow class** (`B` / branch-dense objects), manifesting as decompile errors in the target:
`unresolved branch` / `Unexpected branch when building AST`.
Measured: the **fields of these objects are identical item by item**, indicating the problem lies in jump-chain encoding bound to the source file layout;
zeroing `JumpOffset` / `Extra` / `SwapExtra` drops fidelity to **0/60** (worse), so they must be copied verbatim.

→ **Route such objects through route 2 (`--layer-from-base`)**: source-level recompilation is unaffected by the encoding.

### Conflict fallback: `--conflicts` (inspect without deploying)

```powershell
ntl-gui.exe --conflicts --chapter chapter5
# Exit code: 0 = no conflicts / 2 = Error-level conflicts   ← CI / GUI friendly
```

It checks four categories of problems and writes the results into `conflicts.json`:

| Category | Level | Previous behavior |
|---|---|---|
| Multiple whole-package bases competing for the base | Error | Silently take the first |
| **Multiple mods' whole-script patch hitting the same object** | Error | **Silent last-wins (now loudly reported + Lua hook fallback suggested)** |
| Multiple mods reference-copying the same object without override | Error | Already reported |
| patch and hook hitting the same target | Warn | Not checked (now added) |

> **Honest note on the "Lua hook fallback"**: whole-script patches **cannot be merged automatically** (two mods each provide a complete implementation).
> What the tool can do: ① stop silently dropping; ② clearly point out which object and which mods; ③ suggest turning one of them into a Lua hook (`pre`/`post`, can call `ntl_orig_<target>`).
> Real merging requires a human to understand the semantic differences between the two sides — this step cannot and should not be automated.

### Diagnostic tools

| Command | Purpose |
|---|---|
| `--probe-code <data.win> <object name>` | Print an instruction's **real field types and resolution targets** (decide which operands are indices) |
| `--probe-selftest` | Reproduce the `ValueInt/ValueLong/ValueDouble/ReferenceType` assignment-order trap |
| `--verify-refcopy <source> <target>` | Use the decompiler as an oracle to quantify fidelity of copying across resource pools |
| `--diff-verbose` | Print the first 12 genuinely changed objects |
| `--conflicts [--chapter ch]` | Check conflicts only, no deploy (exit code 2 = conflicts, CI friendly) |

---

## Chinese font (Neutraled bundled font pack)

> DELTARUNE's built-in font is ASCII only (`fnt_main` **96 glyphs**), so Chinese in the Neutraled console / chapter select UI **wouldn't be drawn at all**.
> Solution: Neutraled ships a **multilingual glyph pack** (`Neutraled/fonts/ntl_font_cjk.json` + `ntl_font_cjk_o1..o4.png`),
> injected into every chapter automatically at deploy time; all glyphs are **rendered offscreen** from **SIL Open Font License 1.1** open-source fonts (Google Noto family).

### Font sources (since 2026-09-29: OFL open-source fonts)

| Bitmap page | Source font | Glyph count | Content |
|---|---|---|---|
| `ntl_font_cjk_o1.png` | Noto Sans SC | 4689 | Main table: Latin/Greek/Cyrillic extended, punctuation, CJK, fullwidth symbols |
| `ntl_font_cjk_o2.png` | Noto Sans KR | 3 | Language name "한국어" |
| `ntl_font_cjk_o3.png` | Noto Sans Symbols 2 | 232 | Symbols / arrows / box drawing |
| `ntl_font_cjk_o4.png` | Noto Emoji | 50 | Emoji-block symbols (↩ ↪ ♈ … ⛽ ⛺), ℹ ✅ ❌ |

- **4974 glyphs total / 4 pages** (2026-09-30 full re-render: re-rendered after fixing fullwidth punctuation misalignment, pages 6 → 4).
  During that re-render **Noto Sans JP produced no glyphs** (the remaining characters were already covered by the SC main table), so no JP page was generated — it wasn't deleted, it just wasn't its turn to fill characters.
  For the mapping table and per-page sources (SHA-256 of the local TTF, upstream URL, copyright line, artifact provenance) see section 2 of `Neutraled/fonts/OFL-NOTICE.txt`.

- Pack format: `EmSize=12`, `LineHeight=18`, `Page=""` (**multi-sheet mode**; the import side reassembles pages per glyph `Sheet`, see `builder/FontImport.cs:42-48`, `:94-131`).
- **License**: source font version / upstream file / SHA-256 / copyright line for each page, plus the **6 full OFL texts** shipped with the pack (`fonts/ofl/`),
  see `Neutraled/fonts/OFL-NOTICE.txt`. **Release packages must ship both** (changing fonts = changing license obligations).
- History (deprecated): earlier used a **proprietary-source** approach of "carrying over 3580 glyphs verbatim from a localization mod's `fnt_main`";
  that path has been superseded by OFL rendering, and the old `ntl_font_ja/ko/latin/scripts/sym/wave_sheet0.png` files were deleted.

~~~powershell
# Render (one round per font; charset = the text the artifact will actually use, same basis as the deploy self-check)
ntl-gui.exe --make-cjk-font <output dir> --ttf <NotoSansSC-VF.ttf> --charset list --chars <charset file> --font-name ntl_font_cjk

# Merge into fonts/ntl_font_cjk.json (Page left empty → multi-sheet mode; sheets renamed to ntl_font_cjk_oN.png)

# Review
ntl-gui.exe --font-probe chapter4_windows\data.win   # glyph count and glyph table self-check (reverse-order correspondence should be 0)
node <dev-time script>/font-audit.mjs                        # missing-glyph / blank-cell gate (exit code 1 = gaps present)
~~~

### Key design: glyph coordinates are authoritative in JSON, the bitmap is only a "canvas"

Early versions repacked glyphs into new sheets, and the result was "wrong spacing + quote-like speckles":
**the space glyph pointed at sheet (0,0), and (0,0) happened to land on a CJK glyph cell** → every space drew a thin sliver of a Chinese character.

Now neither of the two paths falls into this pit:

1. **Render from TTF** (the current release pack takes this path): lay out new pages per charset, coordinates are written into the JSON by the renderer, and there is no "pointing at someone else's cell" problem;
2. **Move glyphs from `data.win`** (`--make-cjk-font --from-font <win> --source-font fnt_main`, for pixel-art fonts):
   **the source texture page is exported as-is to a PNG and used as the font page, with not a single glyph coordinate changed**.

Both paths carry an **ink gate** (`HasInkIn` in `builder/CjkFont.cs`): when the source font lacks a character, what gets rendered is a **fully transparent cell**,
and keeping it would only make the upper layers believe "this character exists" while the screen shows a blank patch — so it is dropped at render time and samples are printed (`builder/CjkFont.cs:172-241`, `:341-342`).

### Where the Chinese font is used

| Location | Description |
|---|---|
| `ntl_console_draw` | Console (title/output/prompt lines) |
| `ntl_root_draw` | **Chapter select screen** (title/page number/search/list/bottom key hints) — this used to use the game's `fnt_main`, so all Chinese was blank |

Both places additionally call `gpu_set_texfilter(false)`: pixel fonts go blurry under linear filtering, and letter spacing looks uneven at non-integer scaling.

### Deploy side

- `--deploy` **automatically imports** `Neutraled/fonts/*.json` (independent of mods, injected into every chapter)
- **Multi-sheet mode**: `Page=""` in the JSON, each glyph carries a `Sheet` name ⇒ the import side stitches the sheets back into one texture page
  (`builder/FontImport.cs:94-131`, single-page limit 4096; when a sheet can't be found it prints `[Warning] {0}: page image {1} not found` and skips)
- Missing glyphs are backstopped by **patching at deploy time**: only the characters the artifact will actually use are added (see `docs/MANAGE.md` §11.2)

### Coverage

- This pack renders against the **character set actually used**, so it is basically complete for the current text; but **characters that were not rendered will still be blank in-game** (not a box, not an error).
- Criterion: the deploy self-check's "content-level text × font" check (target "0 missing") + the blank-cell gate of the dev-time font audit script `font-audit.mjs` (not shipped).
- When changing fonts / adding languages **don't just edit the JSON**: the bitmap pages and the coordinate table must be generated as a matched set.

### Pitfalls hit

1. **Re-laying out glyphs → space pointed at (0,0) and hit a CJK cell**, producing quote-like speckles and garbled letter spacing → switched to verbatim copying.
2. **Source and target coordinates must be stored separately** (early versions used target coordinates when reading pixels, leaving the whole page blank).
3. **Copy the metrics from the source font** (if Ascender/LineHeight are 0 in the source, write 0); making them up shifts the glyph vertical positions.
4. **Pixel fonts' space is often too narrow** (measured shift=3) → widen it to half-width, otherwise English looks like it has no spaces.
5. **Per-character `label:` rendering is extremely slow** (ImageMagick re-reads the 9.5MB font every time) → render CJK in batches of 64 per line, then slice the cells.
6. **Magick.NET 14's API differs greatly from old tutorials** (`Drawables`/`FontTypeMetrics` unavailable, `RePage`→`ResetPage`, `int` doesn't implicitly convert to `uint`).

---

## Neutraled deploy cache

### Purpose

A single deploy has to inject all enabled mods into `data.win` (30-60 seconds per chapter + 128 MB of disk writes).
The cache stores "the deploy artifact of a given configuration" and **reuses it directly** the next time the configuration is the same (measured **21.1 s → 0.8 s**).

### Hit conditions (all must be equal)

| Dimension | Description |
|---|---|
| **Neutraled version** | API/injector version; old caches auto-invalidate after an upgrade |
| **Game version** | Fingerprinted by `backup/data.win`'s size + time (**must not use the top-level data.win**, it gets rewritten by deploys) |
| **Target chapter** | root / chapter4 / parallel chapters are each independent |
| **Enabled mod set** | each mod's id + version, sorted by id (independent of check order) |

Signature = `sha256(ntl version | game version | chapter | sorted mod@version list)`

### Directory structure

```
Neutraled/cache/
  index.json              cache index (signature / size / last used / hit count / limit)
  <first 16 chars of signature>/
    manifest.json         metadata of this cache
    data/root/data.win
    data/chapter4/data.win
    data/<target>/products/ registries generated at deploy time (chapters.json / hook-registry.json / api-registry.json)
```

### Usage

#### Command line

```bash
# Look up the cache → hardlink reuse on hit; deploy + save the cache on miss; finally Steam launches the game
ntl-gui.exe --launch chapter4

# Set the cache limit (MB, default 4096)
ntl-gui.exe --launch chapter4 --cache-max 8192

# List caches
ntl-gui.exe --cache-list

# Clear the cache
ntl-gui.exe --cache-clear

# Query whether the current configuration has a cache (JSON output, used by the GUI)
ntl-gui.exe --cache-applied --chapter chapter4
```

#### GUI

- **"Deploy and Launch"** → goes through the cache path automatically (instant on a hit)
- **"Cache Management"** → view the cache list / clear / set the limit
- If the mod selection differs from the last launch, the status bar says **"Configuration changed, takes effect after restarting the game"**

### Key design

#### 1. Hardlink application (0 seconds, 0 extra space)
On a hit it doesn't copy 128 MB but uses `CreateHardLink` (Win32 API) to link the cache file into the chapter directory.
On the same partition this is instantaneous and takes no extra space; across partitions or on failure it automatically falls back to copying.

#### 2. Always launched by Steam
The cache only handles "getting data.win ready"; the game is still launched via `steam://rungameid/1671210`
→ **Steam playtime / cloud saves / achievements all work normally**.

#### 3. LRU eviction
When over the limit, deletes from oldest to newest by "last used time" until below the limit.

### ⚠️ Pitfall log

1. **The game version fingerprint must not use the top-level data.win**
   Deploy itself rewrites it → the timestamp changes → the signature differs every time → the cache never hits.
   Must use `backup/data.win` (pristine snapshot, deploy leaves it alone).
2. **The mod dictionary must be deduplicated**: the same mod id may appear in multiple chapter entries,
   `ToDictionary` throws `An item with the same key has already been added`, so it must be overwritten by manual assignment.

---

## Neutraled interpreter performance optimization log

> Three rounds of optimization, cumulative gain **37-40%**, and one **memory leak** fixed.

---

### Benchmark data (measured in-game, first-run value for each item)

| Item | Original | Optimization 1 | Optimization 2 | Optimization 3 | **Total gain** |
|---|---|---|---|---|---|
| 20k additions | 3.03s | 2.391s | 2.251s | **1.894s** | **-37.5%** |
| 3k function calls | 1.063s | 0.982s | 0.888s | **0.639s** | **-40.0%** |
| 2k table writes | 0.345s | 0.322s | 0.345s | **0.228s** | **-33.9%** |
| 1k strings | 0.232s | 0.233s | 0.241s | **0.206s** | **-11.2%** |

Compared with native GML: 100k additions = 53ms (NTL's Lua is a pure GML tree-walking interpreter, so being slow is structural)

---

### Optimization 1: eliminate metamethod lookups for pure numeric operations

**Problem**: ntl_lua_binop looks up metamethods every time (create + look up + destroy a ds_map),
while a purely numeric operation like `1 + 2` never needs metamethods.

```gml
// Before optimization
if (is_real(_a) || is_real(_b)) {
    var _mm = ntl_lua_meta_binop(_op, _a, _b);   // create + look up + destroy ds_map
    ...
}

// After optimization: both sides are numbers → compute directly
if (is_real(_a) && is_real(_b)) {
    var _c0 = string_copy(_op, 1, 1);
    if (_c0 == "+") { if (string_length(_op) == 1) return _a + _b; }
    ...
}
```

**Effect**: 20k additions 3.03s -> 2.391s (-21%)

---

### Optimization 2: inline into the evaluator (saves one function call)

**Problem**: after ntl_lua_ex's binop branch gets the values, it still calls ntl_lua_binop (function call + argument packing).

**Fix**: numeric operations are computed right inside ntl_lua_ex and never enter ntl_lua_binop.

**Effect**: 2.391s -> 2.251s, function calls 0.982s -> 0.888s

---

### Optimization 3: loop environment reuse (biggest win, also fixes a memory leak)

**Problem** (severe):

```gml
// ntl_lua_ev_stat.gml:188 (original code)
while ((_step > 0 && _i3 <= _to) || (_step < 0 && _i3 >= _to))
{
    ntl_lua_env_set(_loopEnv, ds_map_find_value(_n, "name"), _i3);
    var _r3 = ntl_lua_ev_block(ntl_lua_env_new(_loopEnv), ...);   // new environment every iteration!
}
```

ntl_lua_env_new = ds_map_create(), **never freed**.
20k loops = 20k leaked ds_maps. GML has no GC, and this kind of leak accumulates until the game locks up.

**Fix**:

```gml
var _nameNode = ds_map_find_value(_n, "name");
var _bodyNode = ds_map_find_value(_n, "body");
var _bodyEnv = ntl_lua_env_new(_loopEnv);    // create only once
while (...)
{
    ntl_lua_env_set(_loopEnv, _nameNode, _i3);
    ds_map_clear(_bodyEnv);                   // clear local variables
    ds_map_add(_bodyEnv, "_ntlp", _loopEnv);  // keep the parent chain
    var _r3 = ntl_lua_ev_block(_bodyEnv, _bodyNode);
}
```

The `while` loop is handled the same way.

**Effect**: 2.251s -> **1.894s**, function calls 0.888s -> **0.639s**

---

### Similar issues found (pending optimization)

`ntl_lua_ev_stat`'s if / do branches also create a new environment on every execution:

```gml
if (_k == "do") return ntl_lua_ev_block(ntl_lua_env_new(_env), ds_map_find_value(_n, "body"));
if (ntl_lua_truthy(ntl_lua_ex(_env, _conds[_h])))
    return ntl_lua_ev_block(ntl_lua_env_new(_env), _blocks[_h]);
```

These two get executed repeatedly inside loop bodies and leak the same way. An environment pooling scheme is needed.

---

### Optimization methodology (reusable)

1. **Measure first, then optimize** — optimization without benchmark data is guessing
   - Build an in-game benchmark script (use os.clock, mind the millisecond precision)
2. **Find the per-iteration cost** — repeated allocation inside a loop body is the deadliest
3. **Distinguish "slow" from "leaky"** — a ds_map_create that is never released is both a performance and a stability problem
4. **Inline the hot path** — GML function calls + argument packing are not cheap
5. **Measure after every single change** — the intermediate numbers pinpoint which step did the work
---

### Optimization 4-6: environment pooling for all loops/blocks (Round 5-6)

#### Final performance

| Item | Original | Final | Total gain |
|---|---|---|---|
| 20k additions | 3.03s | **1.862s** | **-38.5%** |
| 3k function calls | 1.063s | **0.652s** | **-38.7%** |
| 2k table writes | 0.345s | 0.311s | -9.9% |
| 1k strings | 0.232s | 0.355s | (load fluctuation) |

#### The 5 ds_map leaks eliminated

| Location | Leak amount (20k loops) |
|---|---|
| fornum | 20k ds_maps |
| while | same as above |
| if / do | same as above |
| forin | same as above |
| repeat | same as above |

Fix: create the environment once, then reuse it each iteration via ds_map_clear + re-setting the _ntlp parent chain.
if/do uses the newly added ntl_lua_env_pool_get.gml (indexed by parent env|purpose).

#### Verification

```
Integration checks: all 20 passed
Error check: no errors
```

#### Why this kind of leak is dangerous

GML has no garbage collection. A handle from ds_map_create() that is never ds_map_destroy'ed holds its memory forever.
Short tests (a few thousand loops) won't show it, but Kristal's cutscenes/battle loops routinely run hundreds of thousands of iterations,
and the accumulation makes the game laggier and laggier until it crashes.

#### Remaining optimization headroom (identified)

1. ntl_lua_ex's switch compares strings (numeric AST opcodes could gain another 20-30%)
2. ntl_lua_env_find's double call of ds_map_exists + ds_map_find_value
3. 50 lint warnings (ds_map guards, theoretical risk)

### Measured baseline (2026-09-25, local machine E: drive, wall-clock time)

#### Deploy

| Scenario | Time |
|---|---|
| Cache hit (the everyday "Deploy and Launch" click) | **0.9 s** |
| Cold start of the same chapter (deploy + save cache) | 32.9 s |
| `--deploy root` (3 MB) | 4.1 s |
| `--deploy chapter1` (13 MB) | 11.1 s |
| `--deploy chapter4` (126 MB) | 29.9 s |
| `--deploy chapter5` (229 MB base + 6 mods) | **44.4 s** (64.4 s before optimization) |
| `--conflicts` (check only, no deploy) | 0.4 s |

chapter5's 44.4 s breaks down as: mod scan + external chapter install 6.8 s / injection (load + compile) 11.5 s / disk write 21 s / the rest 5 s.

#### Conversion (one-time)

| Operation | Time |
|---|---|
| Kristal project (319 files) | 2.0 s |
| Bare xdelta (with automatic chapter detection) | 6.7 s |
| Six-chapter whole package (dojo, 162 overrides) | 23.7 s |
| `--export-packs` 1851 sprites + 150 sounds | 292 s (mostly PNG encoding, not parallelized) |
| `--layer-from-base` (6092 candidates) | ~30 s (mostly decompilation) |

#### Optimizations already made


1. **Input function scan cache** (by base code layout fingerprint): 20.1 s → 1.2 s, −20 s for the whole chapter
2. **Disk write switched to atomic rename** (`File.Move` instead of `File.Copy`): one less 229 MB full copy
3. **Deploy cache** (hardlink reuse): whole chapter 32.9 s → 0.9 s

#### Parallelism and determinism optimization (2026-09-25)

| Optimization | Before | After | Verification |
|---|---|---|---|
| Input function scan cache (by base fingerprint) | 20.1 s | 1.2 s | replacement count / code block count exactly identical to before (412/120) |
| Export PNG parallel encoding (8 cores) | 292 s | ~243 s | parallel vs serial **byte-by-byte comparison across 10409 files, 0 differences** |
| Export artifact determinism (strip metadata) | bytes differ every time | fully reproducible | same as above (previously all 8258 PNGs differed because of timestamp metadata) |
| External chapter incremental copy | moved 319 files every time | skips unchanged | log: updated 0 / unchanged skipped 319 |
| Post-deploy self-check (safety net) | none | chapter5 +5.4 s / root +0.17 s | 5 checks + 6 negative cases |

**Channel comparison (chapter5, 229MB + 6 mods)**: full profile **45.3 s** / fast profile **39.9 s** (scan cache already warm);
with a cold cache the fast profile saves about 20 s.

#### Choosing the channel by mod adaptation level (`ntl_adapt`)

Mod authors declare their adaptation level with `ntl_adapt` in `mod.json` (see docs/PIPELINE.md):
`chapter` / `assets_only` / `no_hooks` / `no_console_input` / `level:fast`.
**A declaration that doesn't match the content is rejected with a warning**; `no_console_input` only triggers the fast profile when **all enabled mods** declare it;
players can use `--full-deploy` to force the full profile.

#### Artifact-count optimization (2026-09-28): the bottleneck isn't a stage, it's the **number of artifacts**

Cause: a user asked "why is deploy so slow". Measure first, then change — `builder/PhaseTimer.cs` landed, `Program.cs` got 9 coarse-grained marks,
`Injector.cs` got 7 + 6 fine-grained marks (all in the `--deploy` output, visible on any normal deploy).

**Two-chapter measurement (single chapter, `--force`)**:

| Stage | chapter1 | chapter5 |
|---|---|---|
| 1/5 backup + scan/sort mods | 0.6 s | 0.5 s |
| 2/5 choose base + load base data.win | 1.4 s | 3.6 s |
| 3.5/5 compute the base change set | 0.2 s | 0.2 s |
| 0-2.41 pre-scan + api/mod scripts + sprite/sound/font packs | 3.5 s | 4.3 s |
| 2.5 patches + three-way merge | 1.8 s | 10.9 s |
| 2.8 resource name guard | 0.2 s | 0.6 s |
| injection core wrap-up (stages 3-7) | 8.1 s | 35.3 s |
| 5/5 write data.win + manifest | 2.8 s | 9.3 s |
| **main artifact total** | **18.6 s** | **65.1 s** |

Breaking chapter1 down further: `4 first compile (Import #1)` 4.1 s (21%), `5.35-6 console shielding + enhancement patches + bootstrap injection` 3.0 s (16%),
`7 second compile (Import #2)` 1.0 s (the second compile only compiles newly enqueued items, not a full recompile). `--fast-deploy` comparison: 61 s → 59 s,
**almost no gain** (input scanning has long been "instruction-level structural prefilter + `cache/inputscan-<sha256>.txt`", measured at only 0.1-0.2 s).

★ The real accounting: **each chapter builds 1 main artifact + 3 parallel-timeline sub-artifacts**. chapter1's `--deploy` wall of 60 s = main 18.6 + timelines
11.1 + 10.8 + 9.5 ≈ 50 s (timelines are more than half); `--deploy-all --force`'s 6 workers **each run every timeline**
= the same batch of artifacts rebuilt concurrently by 6 processes and overwriting each other — both slow and dangerous. Timelines are invoked serially by `DeployTimelines` through
`Deploy(gameRoot, srcChapter, outDir, modsFor, baseWinOverride, saveName)` (`Program.cs:2451-2580`).

**Real root cause (`.ntl-deploy-<chapter>.sig` being carried over)**: the runtime files in a timeline artifact directory come from a whole-directory copy of the source chapter directory
(`Program.cs:1943-1968`, skipping `data.win`), which **also copies the source chapter directory's `.ntl-deploy-chapter1.sig` into the
timeline directory**, overwriting the timeline's own signature ⇒ the timeline's comparison fails every round ⇒ **it rebuilds forever** (this was the single largest piece of wasted work in the
155-167 s `--force` redeploy). Evidence: the content of `ntl_timeline_9_...\.ntl-deploy-chapter1.sig` was once
**exactly identical** to `chapter1_windows\.ntl-deploy-chapter1.sig`, whereas the timeline's own signature should differ.

**Fix (three places, all in `builder/Program.cs`)**:

1. **Copy loops skip ledger files**: file loop `if (name.StartsWith(".ntl-", StringComparison.Ordinal)) continue;`,
   recursive directory loop `if (Path.GetFileName(f).StartsWith(".ntl-", StringComparison.Ordinal)) continue;`.
2. **Skip decision relocated**: moved from 1.5) to 2.1.5) (after the chapter registry) — the skip path also has to signature-check the timelines, and
   `DeployTimelines` depends on the `LastAllMods` / `LastRegistry` assigned at 2.1) (they are empty at the 1.5 position);
   the skip branch now calls `DeployTimelines` too, otherwise once the main artifact is skipped the timelines are never checked.
3. **Timelines are deployed only once, by the parent process**: `--deploy-all` forwards `--no-timelines` to the 6 workers, and the parent process
   after `RunParallel` scans mods itself + builds the registry + `DeployTimelines(gameRoot, "chapter1")`.

**Semantic change**: `--force` now only force-rebuilds the **main artifact**; timelines are skipped by content signature (the signature contains its own mod subset +
the base data's "path+size+mtime" fingerprint). To force-rebuild the timelines as well, use the new **`--force-timelines`**.
(After the first upgrade the signature formula changed, so the timelines rebuild once, then stabilize.)

**Measured (all-mods build, same machine, v6 = only the ledger copy fix, v7 = timelines deployed centrally by the parent process)**:

| Command | Before the change (v5) | v6 | v7 |
|---|---|---|---|
| `--deploy --chapter chapter1 --force` (second run, main artifact rebuilt + timelines skipped) | 60-61 s | 21.9 s | **20.1 s** |
| `--deploy-all --force` | 163.0-168.1 s | worker stage 124.3 s | worker stage **91.4 s**, whole round **92.3 s** |
| `--deploy-all` (no force, steady state) | 1.6 s | 2.9 s | 2.5 s |

Evidence: chapter1's second-run log reads "main artifact 19.3 s + 3 lines of
`[skipped] E:\...\ntl_timeline_*\data.win content unchanged (signature …) — the artifact already has this content, no redeploy needed`";

> ★ **Since 2026-09-29 the idempotence check looks at more than the input signature**: `.ntl-deploy-<chapter>.sig` is **two lines** (line 1 = input signature = api version + mods + external signature + base fingerprint; line 2 = **artifact content fingerprint**, first 16 bytes of SHA-256 + byte count).
> It skips only when both lines match (and the artifact is complete); otherwise it prints `[redo] … input unchanged (signature …), but the artifact content doesn't match (recorded … / current …) — the artifact was restored or replaced, it must be redeployed` and rebuilds.
> Pitfall hit before the fix: after `--restore-chapter` restores the artifacts, `--deploy-all` would print "[skipped] content unchanged" for all 6 items at ~2.1 s each, yet the game had no panels or font completion (`builder/Program.cs:2093-2125`).
`--deploy-all --force`'s critical path is still chapter5 (91.3 s in v7), and the parent process spends about another 1 s checking the 3 timelines (all skipped),
with `===== Parallel timelines (deployed centrally by the parent, workers skipped) =====` in the log.

> Note: `build=` is part of the signature ⇒ **changing the builder binary makes the timelines rebuild once** (v7's first full round of 139.8 s included that rebuild:
Forest / Lab about 11 s each, timeline:9 about 10 s), after which it returns to steady state.

