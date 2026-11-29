# Neutraled project handoff (for ChatGPT collaboration)

> **Last verified**: 2026-11-19 22:06 (Asia/Shanghai), verified by DSH against the actual code + git state on this machine.
> **Purpose**: input for ChatGPT's planning and architecture judgment. It does not repeat the README basics; it records only what you must know in order to plan, but which is scattered across the code and the commit history.
> **Maintenance**: at the end of each task round DSH appends to "§4 Current status" and "§7 Follow-up planning" and updates the timestamp at the top; §1–§3 and §5 change only when the direction changes.

Notation: [done] = implemented and verified on a real machine / by self-test; [in progress] = the code exists but has not been finished; [planned] = agreed but not started; [needs confirmation] = the user must decide; [fact-checked] = checked on site this time (with the command or data).

## 0. Status in one sentence

Neutraled is a mod toolchain for DELTARUNE (an injection layer that does not modify the vanilla data.win + packaging/deployment + a single entry point `ntl-gui.exe` combining three editors + in-game Agent automation). Product version **1.2.1**, HEAD `17e7f24`, `main` and `origin/main` **in sync** (pushed 2026-11-19; the 62 commits that were previously backlogged are all on the remote). The last three rounds of work were all on MER (the map editor): entity information in plain language → code workspace merged in → read-only vanilla-code entry point.

## 1. Project background

### 1.1 The problem it solves

Each DELTARUNE chapter is a `chapterN_windows/data.win` (a single GameMaker data file containing rooms/objects/GML/textures/fonts/strings). The vanilla mod ecosystem replaces the whole data.win, which means:

- multiple mods cannot coexist; a game update breaks every mod at once;
- changing one line of dialogue or one room requires editing the binary directly with UTMT;
- testing a change means playing manually up to a specific point, which takes tens of hours.

Neutraled's approach: make changes a **stackable injection layer + incremental deployment**, and provide graphical editors and in-game automation.

### 1.2 Core goals and main features (four blocks)

| Block | Content | Key artifact |
| --- | --- | --- |
| Injection & deployment | Compile `api/*.gml` (409 runtime scripts) and mods into data.win; multi-mod coexistence, incremental deployment, automatic backup, self-check | `builder/*.cs` → `--deploy --chapter chapterN` |
| Editors | Map (rooms/tiles/instances/batch), battle, story, dialogue/faces, code (live scripts + read-only vanilla) | `mapedit/src/ntl-mapedit/` (88 .cs / 42,131 lines) |
| In-game Agent | External scripts drive the game through files in/out: keys, walking, warp, snapshots, story skip, reading runtime state | `api/ntl_agent_*.gml` + `tools/agentctl.py` |
| Data/lookup | Static index of the five chapters (rooms/instances/objects/dialogue keys), dynamic-creation index, dialogue reverse lookup | `index/chN.json`, `%APPDATA%\Neutraled\mapedit\spawn-chN.json` |

### 1.3 Current overall direction

Moving from "you can change things" to "**even people who do not understand the engine can locate and change the right thing**". Concretely (last three weeks):

1. MER aims at Lönn's feature completeness, and translates "engine jargon" into plain language (entity cards, event names, error messages);
2. Localization-team-level lookup: knowing only "who said it / in which room / roughly where" is enough to find that text and edit it;
3. Converge all tools into a single exe (builder/studio/mapedit merged into `ntl-gui.exe`);
4. Code capability in the editor: edit Neutraled's live scripts, and **read-only** browse the vanilla code decompiled from data.win.

### 1.4 Important requirements the user raised (in the order raised, with current status)

| # | Requirement (key points) | Status |
| --- | --- | --- |
| R1 | The B-side must be unlockable through the save, and must follow the **source-code mechanism** rather than the `_b` suffix / `[side_b]` in `dr.ini` (the latter is a completion artifact) | [done] rewrites `flag[915]`/`flag[916]`; `--make-bside` was redone and verified on a real machine |
| R2 | MER right-click must edit **that entity**; features must match Lönn; whatever is missing during the investigation should just be implemented | [done] right-click target capture, eleven P0 items, fifteen P1 items, three P2 items |
| R3 | Full traversal survey of the ch1–ch5 normal route + B-side (time is not an issue), and the collected information must let MER edit precisely | [in progress] normal route 1,257 rooms, ok 1,083 (86.2%); B-side ch2 done; **ch3–ch5 B-side not done** |
| R4 | The localization team knows only "who + room + position" and must still be able to locate an entity and translate it | [done] dialogue reverse lookup + condition-restricted rooms + context panel + dynamic creation points |
| R5 | Dialogue faces must be displayed, and must be editable/importable | [done] `FaceMap` reconstructs (fc, fe) → sprite from data.win; per-layer image replacement |
| R6 | Cross-object story aggregation (Celeste-style card flow) | [done] `StoryScriptDialog` |
| R7 | Merge studio into MER, with a dedicated code-editing block | [done] `fe83364`, toggled with F8 |
| R8 | The code box layout must be readable (long statements must no longer leave only a remainder line) | [done] `30d9449`, word wrap on by default |
| R9 | Read-only browsing of the vanilla code decompiled from data.win (separate entry point, Ctrl+S does not write to disk, not part of dirty, searchable with line jump) | [done] `256393f`, bin released |
| R10 | Entity properties must be in plain language, not just engine terms | [done] `50f5c3f` one-sentence card + collapsible technical details |

## 2. Technical architecture

### 2.1 Technology stack [fact-checked]

- **.NET 9 / WinForms**: all four projects target `net9.0-windows`; `Nullable=enable`, `InvariantGlobalization=true`.
- **Publish form**: single-file self-contained (`dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`), product about **64.2 MB**.
- **Single entry point** `gui/Neutraled.Gui.csproj` (`OutputType=Exe`, **console subsystem** rather than WinExe — so that `& ntl-gui.exe lint 2>&1 | ...` waits synchronously and captures output in PowerShell; GUI mode itself decides in `Main` whether to take an exclusive console).
- **Game data layer**: `mapedit` is a **Library** and references UTMT's `UndertaleModLib.dll` / `Underanalyzer.dll` / `Newtonsoft.Json.dll` / `Magick.NET*`, with the path `<game root>\UTMT\` (can be overridden with the `NTL_UTMT_DIR` environment variable). **Therefore mapedit cannot be `dotnet run` on its own** (it has no runtimeconfig either) and must be invoked through `ntl-gui.exe mapedit …` or `dotnet ntl-gui.dll mapedit …`.
- **Script layer**: `api/*.gml`, 409 files, injected into data.win by Injector; external automation uses Python (`tools/agentctl.py`).

### 2.2 Process and artifact topology

```
User double-clicks bin\ntl-gui.exe  (self-contained single file, 64.2 MB)
   |-- no arguments         -> GUI (Deploy / Mods / Saves / Tools pages)
   |-- mapedit gui chN      -> MER map editor (opens chapterN_windows\data.win)
   |-- mapedit dump-code    -> decompile to %APPDATA%\Neutraled\mapedit\vanilla\chN\
   |-- --deploy ...         -> Injector rewrites data.win (api + mods)
   |-- --make-bside ...     -> directly rewrites flag[915]/[916] of save filechN_M
   `-- other 200+ subcommands -> builder CLI (help generated from the single source of truth CliCatalog/CliCatalogDetails)

Game (DELTARUNE.exe, Steam appid 1671210)
   `-- loads data.win -> api/ injection layer takes over console/agent/snapshots/story skip
         `-- file protocol: <agent dir>\inbox / outbox / state.json / instances.json
```

### 2.3 Core module responsibilities

| Module | Location | Responsibility | Size [fact-checked] |
| --- | --- | --- | --- |
| builder | `builder/*.cs` | CLI core, Injector (GML rewrite + resource writeback), mod install/coexistence, fonts, backup, self-check, deployment | 121 .cs / 37,096 lines |
| gui | `gui/*.cs` | dispatch in the single entry point `Program.Main`; four pages: deploy/mods/saves/tools; `Localizer` Chinese/English | 8 .cs (`MainForm.cs` 107,860 B) |
| mapedit | `mapedit/src/ntl-mapedit/` | MER: rooms/tiles/instances/batch/battle/story/dialogue faces/code workspace | 88 .cs / 42,131 lines (`EditorForm.cs` 366,589 B, `MapeditSelfTest.cs` 235,059 B) |
| studio | `studio/*.cs` | early standalone live-script editor; its capability is merged into MER and it is kept as an entry point | 8 .cs |
| api | `api/*.gml` | runtime layer: console (66 commands), agent, snapshots, story skip, faces/text, mod loading, i18n | 409 .gml |
| tools | `tools/agentctl.py`, `tools/package.ps1` | external driving and packaging | — |
| index | `index/chN.json`, `index/entities.json` | static entity index for five chapters + cross-chapter reverse-lookup table | ch1 1.99 MB / ch2 4.60 MB / ch3 2.13 MB / ch4 2.74 MB / ch5 0.67 MB / entities 4.98 MB |

### 2.4 Main data flows

**A. Deployment flow (the only correct path after changing api or a mod)**
```
api/*.gml + mods/<id>/ + config -> Injector rewrites data.win -> chapterN_windows\data.win
Note 1: the cache key does not include the api source, so after changing api you must redeploy with --force
Note 2: after changing api you must restart the game; run Stop-Process on DELTARUNE first
```

**B. Editing flow**
```
mapedit opens data.win (parsed by UndertaleModLib) -> edit rooms/instances/code -> save (in place, with .bak backup)
The code workspace has two more independent channels: live/*.ntl (scripts, hot reload writes reload.flag) / vanilla/chN/*.gml (read-only copy)
```

**C. Agent flow**
```
external python (agentctl.py) -> inbox command file -> in-game ntl_agent_tick parses -> manipulates instances/keys
game -> state.json (frame/room/plot/flags/player) + instances.json (instance list) -> read externally
keys must go through the virtual-key layer (ntl_vk_down): keyboard_check* inside object events has been rewritten to ntl_kb_guard_* by Injector
```

**D. Lookup flow (used by the localization team)**
```
dialogue text -> lang key (obj_x_slash_Step_0_gml_50_0) -> reverse lookup object/event/line
-> hit in the static room instance table -> open it directly in the room
-> miss (instantiated at runtime) -> the spawn index finds the creator -> two hops to the creator's room
```

### 2.5 Key dependencies and external environment

- UTMT runtime libraries under `<game root>\UTMT\`: `UndertaleModLib.dll` 864,768 B, `Underanalyzer.dll` 445,440 B [fact-checked];
- game root `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE` (`DELTARUNE.exe` 7,179,264 B); the repository is **`Neutraled\` under the game root** (not a standalone directory — the packaging script finds the chapter directories by relative path);
- the dev machine's dotnet is at `C:\Users\doge_e\.dotnet\dotnet.exe` (**not on PATH**); building needs `$env:DOTNET_ROOT` + `$env:DOTNET_MULTILEVEL_LOOKUP=0`;
- saves are in `%LOCALAPPDATA%\DELTARUNE` (`filechN_M` text + `dr.ini`); MER caches are in `%APPDATA%\Neutraled\mapedit`;
- survey artifacts are outside the repository: `C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\` (dump / index / agentmode / release).

## 3. Completed development (by theme, not chronological)

### 3.1 Injection and deployment internals [done]

- `builder/Injector.cs`: rewrites `keyboard_check*` inside object/script events in data.win to `ntl_kb_guard_check/pressed/released/direct`, skipping the `gml_Script_ntl_` and `gml_Object_obj_ntl_core_` prefixes; this layer is the foundation that lets the Agent "inject keys".
- Deployment self-check (9 items), automatic backup, incremental and `--force`; `--restore-chapter` can restore a whole chapter; mod coexistence (39 mods verified).
- CLI switches have a **single source of truth**: `builder/CliCatalog.cs` + `CliCatalogDetails.cs`; `--help --audit` enforces that all 224 switches are aligned across "Known / Details / default view".

### 3.2 Unlocking the B-side through the save (redone once) [done]

- Conclusive fact: the B-side switch is `flag[915]` (progress) + `flag[916]` (failure marker) in the save, with `scr_sideb_get_phase()` as the criterion; `filech5_*_b`, `[side_b] complete` in `dr.ini`, and `[G_x_y] SideB` are all **completion artifacts**, and writing them has no effect (the user corrected this).
- Current implementation `builder/BSide.cs` + `builder/SaveFile.cs`: `--bside-list` lists the real state of each slot; `--make-bside --chapter N [--slot S|--all-slots] [--from-slot T] [--phase P|--flag915 N]` rewrites the save directly (touching only 915/916 and ch2's 531, leaving position and party alone), with an automatic backup before writing (keeping 10 copies) and a read-back check after writing.
- The old implementation (`bside/templates/*.sav` + `--import-bside` + `--save-name` + `--template-only`) was **deleted entirely** (commit `11bf610`, -6620 lines).

### 3.3 MER editor [done]

- Right-click target capture (`CanvasMenuTarget`, never falls back to Selection), `BeginInvoke` delayed menu popup (fixes "does not pop up the first time");
- Lönn parity: layer locking/batch show-hide (**in-memory state, does not write `Layer.IsVisible`**), selection feedback, FitToView bounding box, middle-click tile eyedropper, Recent/F11/zoom/undo limits, PNG export, room multi-select/drag/batch delete, batch replace, auto-tiling learning, category filters, chapter quality-check statistics;
- Plain language: entity one-sentence card (what this is / how it is triggered / how many dialogue lines) + collapsible technical details; localized event names; readable error messages;
- Dialogue reverse lookup (see 3.4), code workspace (see 3.5).

### 3.4 Dialogue / faces / dialogue reverse lookup [done]

- Dialogue search dialog: searches the lang table across chapters and lists object / event / line / condition-restricted rooms / occurrence position;
- Condition-restricted rooms: extracts `room == N` by regex, green text for the current room; a "only this room" filter;
- Context panel: same object and event sorted by code line, `▶` marks the current line, with several lines before and after;
- Faces: `FaceMap.cs` decompiles `obj_face` and reconstructs sprites by branching on `global.fc` / `global.fe`; ch5 speakers are specified by the command stream (`c_speaker` / `c_facenext`) and replayed with `FaceScript.Parse`; no face (fc=0) correctly leaves it blank;
- Editable faces: replace PNGs layer by layer (main face + extra layers), written into the mod's override directory;
- **Locating dynamically created entities** (key capability): `SpawnIndex` scans `instance_create` across the five chapters' dumps to build a reverse index; the room's object list also lists objects "created dynamically by scripts", marked `★ dynamic ← creator · condition`; when a dialogue line matches but the room has no instance, two hops locate the creator's room. Already used for the ch5 B-side exclusive line `obj_town_mid_sans_w` (created by `obj_room_town_mid` when `if (scr_sideb_active())`).

### 3.5 Code workspace (studio merged + read-only vanilla) [done]

- `F8` toggles between map and code; the left tree `live` / `mods` / `docs` + the top `vanilla code (read-only) · chN`;
- Editor: self-drawn line-number gutter, six coloring rules (comment→string→keyword→builtin→qualified name→number), word wrap on by default, `Ctrl+Space/Ctrl+J` completion (symbol table from `api-registry.json`, 2373 symbols measured), `Ctrl+wheel` font size, `Ctrl+S` saves the script (not data.win);
- Read-only vanilla code: `export vanilla` runs `mapedit dump-code` in the background and caches to `%APPDATA%\Neutraled\mapedit\vanilla\chN\` (ch2 measured 3559 files / 14.5 MB / about 40 seconds); the tree loads on demand, filters by filename, `search vanilla` does a full-text search (capped at 800 hits) and lists by `file:line`, double-click jumps with `GoToLine`; `Ctrl+S` writes nothing, does not count as dirty, and does not affect the close confirmation.

### 3.6 Agent and traversal survey [in progress]

- Console 66 commands + `tools/agentctl.py` (heartbeat, freeze detection `is_frozen`, `wait_room`, `relaunch`, `instances()` race fix, `wait_control`);
- Traversal result: the normal route covers 1257 rooms across five chapters, ok 1083 (86.2%), and all 67 crashes carry the original Code Error text; `docs/SURVEY_FULL.md` (230 KB) is the full report and `agentmode/traverse/` holds the scripts + jsonl raw data;
- B-side A/B measurement: ch2 mansion 47 rooms, **8 rooms have deterministic differences** (`obj_forcefield`, marker 58→2, paw prints 5→29, background lines, etc.); the method = `warp raw` + reading the real values with `eval` + snapshots not overwriting the Create phase;
- Key bugs fixed: cross-chapter snapshot contamination (61.9% of ch4 rooms crashed with `tower_shake_xoffset not set`; the root cause was that the snapshot unconditionally changed `global.chapter`; after per-chapter isolation it dropped to 7.9%), the walk primitive (writing only `input_held` gets cleared every frame by `obj_time`, so the virtual-key layer must be written at the same time), agentctl reading a stale `instances.json`.

### 3.7 Documentation and self-test system [done]

- `docs/` has 29 md files (`MANAGE.md` 102 KB, `MER_Loenn_GAP.md` 88 KB, `PIPELINE.md` 79 KB, and `SURVEY_FULL.md` 230 KB are the four big ones);
- Self-test: `mapedit mapedit-test <data.win> <temp dir>` → **854 PASS / 0 FAIL** (full MER suite: editing, tiles, batch, dialogue, faces, code, spawn index, vanilla tree); plus `builder/MergeSelfTest.cs` and `--selftest` on the `api` side;
- Discipline: the self-test baseline **only rises, never falls**; any MER change must run it once and add the new assertions to `MapeditSelfTest.cs`.

## 4. Current project status

### 4.1 In development / just completed

- [just done] Read-only vanilla-code entry point (`256393f`): the feature, real-machine verification, self-test 854, README + `docs/MER_CODE_WORKSPACE.md` are all in place, and `bin\ntl-gui.exe` was overwritten with the new build on **2026-11-19 22:05:20** (64,185,267 B).
- [bug just fixed] With focus in the code workspace, keys were stolen by the global key table (`Ctrl+A`/`Delete` in the filter box would "select all instances" / "delete the selected entity"; room instances were really deleted on a real machine): `ProcessCmdKey` now passes through when `_codeWorkspace.ContainsFocus`, and `editingText` uses `FocusedLeaf()`.
- [in progress] ch3–ch5 B-side traversal (ch2 is done, and the method and scripts can be reused).

### 4.2 Recent commits (newest first)

```
256393f feat(mapedit): read-only vanilla-code entry point (export the data.win decompilation tree / filter by name / full-text search with line jump / Ctrl+S writes nothing)
fe83364 feat(mapedit): code workspace merged into the map editor (F8 toggle, syntax coloring/line numbers/completion/dr-api.log/hot reload)
30d9449 feat(mapedit): code box wraps by default (readability first); long statements no longer leave only a horizontally scrolled remainder
44195fb feat(mapedit): layer-by-layer face image replacement (main face/extra layers can each be replaced with a PNG; a deployed data.win is recognized as well)
50f5c3f feat(mapedit): entity display rewritten in plain language (one-sentence card / collapsible technical details / plain-language event names), code box no longer wraps by default + metadata bar
```

### 4.3 Not done yet (explicit list)

| # | Item | Notes |
| --- | --- | --- |
| T1 | ch3–ch5 B-side traversal | Scripts are complete (`agentmode/traverse/_bside_ab*.py`); the difference between the ch3/ch4 B-side entry point and the actual state is unknown |
| T2 | English search in dialogue reverse lookup | The localization pack replaced `lang_en.json` with Chinese, so searching English yields 0 hits; the English source is the first argument of `stringsetloc("English", key)` in the code, so supporting it requires scanning all chapter object code to build an index |
| T3 | ch1 dynamic-creation index and vanilla-code readability | The ch1 dump lacks `assets.tsv`, so the numeric indexes in `instance_create` cannot be mapped back to object names ⇒ the spawn index for ch1 has 0 entries and the vanilla code still shows numeric indexes |
| T4 | Vanilla-code export has no incremental mode | After changing data.win the whole chapter must be re-exported (overwriting); ch2 is exported, ch1/ch3–ch5 are not |
| T5 | `--make-bside` does not update `dr.ini` | The name/time shown in the save-selection UI come from `[G_ch_slot]` in `dr.ini` and may disagree with the save file itself (seen on a real machine: the UI shows TORIEL / the file says KRIS). Whether to sync is undecided |
| T6 | ~~62 commits unpushed~~ | [resolved] pushed to `origin/main` on 2026-11-19 (`8879e76..17e7f24`), remote main = `17e7f24` |
| T7 | The 1.2.1 release package is a stale build | `release\Neutraled-1.2.1\install\ntl-gui.exe` is frozen at 2026-11-18 and lacks the word-wrap fix/code workspace/vanilla-code entry point; rerun `tools\package.ps1 -Version 1.2.1` (see §7.1 ①) |

### 4.4 Known bugs / technical debt

| Severity | Item |
| --- | --- |
| High | `EditorForm.cs` 366 KB (about 7 thousand lines) in a single file: fixing one spot requires reading everything, so the risk of breaking something is high; `MapeditSelfTest.cs` 235 KB is the same |
| ~~High~~ | ~~62 commits existed only locally~~ [resolved 2026-11-19] |
| Medium | MER's GUI cannot be reliably automated with `desktop_control` (control rects drift, menus need focus, screenshot coordinates are not 1:1 with physical pixels) ⇒ new features must be accepted manually or covered by assertions |
| Medium | The packaging/build environment is fragile: `package.ps1` must keep its UTF-8 BOM; `ntl-gui` must be killed before building (the dll is locked); VBCSCompiler locks `ntl-mapedit.sourcelink.json` (requires `Stop-Process` on ".NET Host") |
| Medium | The `--deploy` cache key does not include the api source ⇒ after changing api a normal start uses the old cache (must use `--force`) |
| Low | `index/README.md` is itself valid UTF-8 (1,114 B, verified), but on this machine `pwsh Get-Content` decodes it as ANSI and produces mojibake — to read Chinese documents inside the repository use the read tool, not shell cat |
| Low | `mods/` now has only 1 directory and `mods.off/` has 39 (disabled during the previous round of testing); whether the current state is intended is [needs confirmation] |
| Low | The dialogue "line" column shows the **decompiled line number of the current data.win**, which differs from the `gml_50_0` line number in the lang key, so users may be confused |

### 4.5 Current build and test state [fact-checked]

```
# build (changing mapedit also requires building gui: self-tests and runs both go through the gui dll)
$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'; $env:DOTNET_MULTILEVEL_LOOKUP='0'
Get-Process ntl-gui -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build gui/Neutraled.Gui.csproj -c Release

# MER self-test (absolute paths; after redirecting the output count the PASS lines, do not trust $LASTEXITCODE)
dotnet gui/bin/Release/net9.0-windows/ntl-gui.dll mapedit mapedit-test "C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\chapter1_windows\data.win" C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-test
-> 854 PASS / 0 FAIL

# CLI switch audit
bin/ntl-gui.exe --help --audit      -> CliCatalog.Known 224 / Details 224 / coverage 224/224

# start MER / deploy
bin/ntl-gui.exe mapedit gui chapter2
bin/ntl-gui.exe --deploy --chapter chapter2 --force
```

- no `ntl-gui` / `DELTARUNE` process is running at the moment;
- the last release took about 5–6 minutes (run in the background; a 120 s foreground run times out);
- product version `1.2.1` (`AssemblyVersion` is still `1.2.0.0`; `builder` is more special: its `AssemblyVersion` is pinned at `1.0.1.0`, the reason being compile-time binding of the plugin DLL).
## 5. Important design decisions

### 5.1 Confirmed architecture choices (with the rationale, so they are not overturned again)

| Decision | Rationale |
| --- | --- |
| **Single entry point `ntl-gui.exe`** (builder/studio/mapedit are all merged in and dispatched by subcommand) | the user has only one double-click entry point; the CLI and the GUI share the same code path, avoiding two drifting implementations; `OutputType=Exe` rather than WinExe is for script pipelines |
| **The api layer is injected as GML source, not compiled into a DLL** | same language as the game, callable directly inside data.win; one changed line can be hot reloaded |
| **Changing api requires `--deploy --force` + a game restart** | the cache key does not include the api source (intentional: avoid recomputing on every start), at the price of an explicit forced deploy |
| **Agent keys always go through the virtual-key layer `ntl_vk_*`** | `obj_time` rebuilds `input_pressed/held` with `keyboard_check` every frame, so any command that writes `global.input_pressed[]` directly is cleared (real-machine testing proved `btn tap` unreliable) |
| **Snapshots are isolated per chapter** (`snap/ch<N>/`, validating `global.chapter` when applied) | applying a snapshot across chapters once crashed 61.9% of ch4 rooms in `obj_mainchara.tower_shake_xoffset`; after isolation it dropped to 7.9% |
| **The B-side is enabled by rewriting the save's `flag[915]/[916]` directly** | the source criterion is exactly these two flags; template import / the `_b` suffix / `dr.ini` markers all proved to be completion artifacts or irrelevant |
| **MER layer locking exists only in memory** | writing `Layer.IsVisible` would modify data.win, which conflicts with the purely editing-aid meaning of "locking" |
| **Right-click menus pop up with a delayed `BeginInvoke`** | the canvas `Focus()` asynchronously produces `WM_SETFOCUS`, so with a synchronous `Show` the window is treated as deactivated and closes immediately (the real cause of "does not pop up the first time") |
| **CLI switches have a single source of truth** (`CliCatalog` + `CliCatalogDetails`, with `--help --audit` enforcing alignment) | historically the help text, the parser, and the documentation had drifted apart |
| **`Paths.ApiVersion()` deliberately stays at 1.1.1** | it is the "API compatibility layer version"; changing it would mark all five chapters as needing redeployment; the product version comes from `Paths.ProductVersion()` (AssemblyInformationalVersion) |
| **The self-test baseline only rises** (MER 854 PASS is the current floor) | editor changes are dense, and assertions are the only defense against regressions |
| **MER project discipline: only change `mapedit/src/ntl-mapedit/`, do not write git, do not use GUI automation for acceptance** | fewer cross-module conflicts; GUI automation is unreliable on this machine (see §4.4) |

### 5.2 Approaches discussed but abandoned or overturned (important, do not redo them)

| Approach | Why it was abandoned |
| --- | --- |
| B-side with template saves (`bside/templates/*.sav` + `--import-bside` + `--save-name` + `--template-only`) | the "template" was just a copy of some ordinary save (its SHA256 is identical to the existing `filech2_0`) and carries no real B-side semantics; deleted entirely |
| Deciding the B-side from the `filechN_*_b` suffix / `[side_b] complete` in `dr.ini` | that is the artifact produced after completing the ch5 B-side, not an "unlock" switch (the user corrected this) |
| Map-level canvas (a separate map view outside Lönn) | GMS2 rooms have no world coordinates, so the `Map` concept does not exist ⇒ decided not to do it |
| Code box that does not wrap by default (UTMT parity) | decompiled statements are long (`stringsetloc` carries a key), so without wrapping you can only drag horizontally to read; user feedback said "the layout did not change"; switched back to wrapping by default |
| Using dsh-pilot desktop automation as the Agent's main driver | cannot read internal state, depends on focus, fragile with pixels, crashes go unnoticed, and 30–70 instances per room is not precise enough; it is kept only as the "eyes" for looking at the screen / reading crash dialogs |
| Having the Agent actually play ch1–ch5 to full collection to gather information | hundreds of hours; 99% of the entity information MER needs is in the static data inside data.win, so it switched to "static index + dynamic-creation index + runtime spot-check verification", finished in a few hours |
| Relying on runtime functions such as `instance_count()` for tick decisions | they throw in this runtime (swallowed by try/catch, so the whole block silently does not run); switched to counting frames with `global.ntl_frames` |

### 5.3 Waiting for the user to decide

1. Should `--make-bside` also sync `[G_ch_slot]` (name/time/room) in `dr.ini`? (affects display consistency in the save UI)
2. Should the 39 mods in `mods.off/` be restored? Is the fact that `mods/` now contains only 1 directory an intentional state?
3. Should ch1 be dumped again (adding `assets.tsv`) to unblock vanilla-code readability and the spawn index?
4. Which feature comes next: the translation workflow (batch export/backfill of dialogue text) or more MER feature parity?
5. Should 1.2.1 be tagged (the repository's tags only go up to v1.0.7; 1.2.x is not tagged yet)?

## 6. Current code state [fact-checked, 2026-11-19 22:25]

| Item | Value |
| --- | --- |
| Branch | `main`, remote `origin` = `git@github.com:doge-e/Neutraled.git` |
| HEAD | `17e7f24` docs(handoff): add a project handoff report for AI collaboration (previous commit `256393f` read-only vanilla-code entry point) |
| origin/main | `17e7f24` (in sync with HEAD, pushed 2026-11-19; before the push it was `8879e76` from 2026-11-08, with 62 backlogged commits) |
| Uncommitted changes | none (the working tree's `git status --porcelain` shows only `?? index/entities.json`, a 4.98 MB old artifact that is deliberately not committed) |
| Product version | `1.2.1` (all four csproj: gui / mapedit / builder / studio) |
| bin artifact | `bin\ntl-gui.exe` 64,185,267 B, mtime 2026-11-19 22:05:20 (includes this round's vanilla-code entry point) |
| Release package | **behind**: `release\Neutraled-1.2.1\install\ntl-gui.exe` is the stale 2026-11-18 17:50 build (64,123,791 B) and lacks the word-wrap fix/code workspace/vanilla-code entry point; the most recent packaging output landed in `release\Neutraled-1.2.0\install\` (2026-11-19 20:23, 64,166,576 B; the directory name no longer matches the version number) |
| Source size | mapedit 88 .cs / 42,131 lines; builder 121 .cs / 37,096 lines; gui 8; studio 8; api 409 .gml |
| Docs | `docs/` has 29 md files; the root `README.md` includes the 1.2.1 changelog |
| Caches | `%APPDATA%\Neutraled\mapedit\spawn-ch1..ch5.json` + `vanilla\ch2\` (already exported) |
| Processes | no `ntl-gui` / `DELTARUNE` running |

**Important file paths**

```
<game root>                             C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE
  repository (= under the game root)    ...\DELTARUNE\Neutraled
  user entry point                      Neutraled\bin\ntl-gui.exe
  GML runtime layer                     Neutraled\api\*.gml (409)
  injector                              Neutraled\builder\Injector.cs
  editor main file                      Neutraled\mapedit\src\ntl-mapedit\EditorForm.cs (366 KB)
  editor self-test                      Neutraled\mapedit\src\ntl-mapedit\MapeditSelfTest.cs (235 KB, 854 assertions)
  code workspace                        Neutraled\mapedit\src\ntl-mapedit\CodeWorkspace.cs + CodeTextEditor.cs + CodeSyntax.cs
  dialogue/faces                        ...\VanillaDialogueEditDialog.cs + FaceMap.cs + DialogueSearchDialog.cs
  dynamic-creation index                ...\SpawnIndex.cs (data in %APPDATA%\Neutraled\mapedit\spawn-chN.json)
  save rewriting                        Neutraled\builder\BSide.cs + SaveFile.cs
  Agent external driver                 Neutraled\tools\agentctl.py
  packaging                             Neutraled\tools\package.ps1 (**keeps the UTF-8 BOM**)
  static index                          Neutraled\index\ch1..ch5.json + entities.json
  survey artifacts (outside the repo)   C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\{agentmode,index,release,publish-tmp}
  saves                                 %LOCALAPPDATA%\DELTARUNE\filechN_M + dr.ini
```

## 7. Follow-up development plan (suggested)

### 7.1 The three most important to-dos

**① Repackage and publish the 1.2.1 release package** (the code is pushed, but the release package is still old)
- Current state: `release\Neutraled-1.2.1\install\ntl-gui.exe` = the stale 2026-11-18 build, missing the three items "code box wraps by default", "code workspace (F8)", "read-only vanilla-code entry point"; the most recent packaging output ended up in `release\Neutraled-1.2.0\` (directory name and version number disagree).
- Do: `tools\package.ps1 -Version 1.2.1` (keep the BOM; kill `ntl-gui` before packaging, and VBCSCompiler if needed) → verify `--version` = 1.2.1 and that the exe size in install matches `bin\ntl-gui.exe` → overwrite `Neutraled\bin\ntl-gui.exe`.
- Value: only then will the installer users receive reflect all completed features; it also fixes the "release directory name drifts from the version number" problem along the way.
- Dependency: none (about 10 minutes).

**② ch3–ch5 B-side traversal + closing out the difference list**
- Goal: extend R3 from "normal route + ch2 B-side" to "full B-side coverage of all five chapters", producing a table of B-side difference rooms per chapter.
- Approach: reuse `agentmode/traverse/_bside_ab*.py` (`warp raw` + `flag[915]=20`/`0` + `eval` reading real values + snapshots not overwriting the Create phase), 40–60 rooms per chapter.
- Value: the effect of B-side save rewriting (R1) needs this list as proof; it is also the basis for MER to edit B-side content precisely.
- Dependency: the game must be controllable by the agent (`--deploy` the current build + restart); about 1–2 hours per chapter, can run in the background.

**③ Add "search English + build an index across chapters" to dialogue reverse lookup (closing the translation workflow)**
- Goal: the localization team can locate text starting from the English original; any line in ch1–ch5 can be located to its object/event/line/room or creator.
- Approach: scan each chapter's object code for `stringsetloc("English", key)` to build a `key → English original` table (ch5 has about 1700 objects, so it can run once in the background and be cached as json); searching then matches both the lang table values and the English originals; ch1 additionally needs a re-dump to add `assets.tsv`.
- Value: this is the last piece of the user's R4 requirement (currently "Chinese search works, English search does not").
- Dependency: requires one full scan (can reuse the output of `mapedit dump-code`, with no need to decompile again).

### 7.2 Dependencies (numbers refer to §7.1)

```
① repackage 1.2.1   --(no dependency)--> do immediately (10 minutes)
② B-side traversal  --(needs the game to be launchable + agent control)--> can run in parallel with ①
③ English index     --(needs dump-code output; ch1 must be re-dumped first)--> can run in parallel with ② (no disk/CPU conflict)
```

### 7.3 Suggested priority

**① first, then ②, and ③ last**. Rationale: ① has the lowest cost (no code change, just pack the finished work into the release package); ② has ready-made scripts, is pure execution, and can run in parallel with ①; ③ is the largest effort and would touch the index structure of `DialogueSearchDialog` (it is better to design it once after ②'s conclusions are known).

## 8. Things ChatGPT should focus on

### 8.1 Architecture level

1. **Is the boundary between the single `ntl-gui.exe` entry point and the four csproj reasonable**: `gui` simultaneously handles "entry dispatch", "deployment GUI", and "mirroring builder logic"; `builder` is at once a CLI library + injector + a variety of features (121 files is close to "one big bucket"). Would it be worth extracting a `Neutraled.Core` (data/paths/logging/config)?
2. **Priority for splitting `EditorForm.cs` at 366 KB / about 7 thousand lines**: it is currently the convergence point of all editing behavior (selection, batch, dialogue, code, registered menus). Is the proposed split (by user interaction surface: `RoomEditing` / `Selection` / `Menus` / `Commands` partial classes) appropriate, and how do we preserve the 854 self-tests while splitting?
3. **Test strategy**: `MapeditSelfTest.cs` is a 235 KB single file with 854 assertions and takes about 1–2 minutes for a full run. Should it be split into multiple files + groups (editing/rendering/dialogue/code/index) with `--filter` support?
4. **Storage and versioning of index data**: `index/chN.json` and `entities.json` are already in the 15 MB range and come from one particular dump (they may drift from the current data.win). Do we need a mechanism where "the index version = the data.win fingerprint" (currently it relies on manual reruns only)?

### 8.2 Questions that need a whole-project judgment

1. **Product shape of the translation workflow**: only "reverse lookup + in-place editing", or also "export a list to translate (xlsx/csv) + backfill"? The latter would touch lang-table writeback and the precedence rules of the language packs (`lang_zh/en/ja`) (the fact that the localization pack replaced `lang_en.json` shows that language selection is not simply by filename).
2. **B-side content editing**: MER can currently edit things in B-side rooms, but has no "preview by phase" capability (for example, what the mansion looks like when `flag[915]=7`). Should there be runtime-linked editing such as "phase preview"?
3. **Positioning of the Agent**: right now it is "a test tool internal to DSH". Should it become a user-visible product feature (the in-game console already has 66 commands, but the entry point is hidden inside the API)?
4. **Mod ecosystem and coexistence**: coexistence of 39 mods is verified, but the migration strategy for version upgrades (game data.win changes) has not been productized (is `--game-update` and the like only a skeleton? this needs verification).

### 8.3 Items well suited to a plan by ChatGPT and implementation by DSH

- the full product design of the translation workflow (export format → conflict handling → backfill → validation);
- the `EditorForm` splitting plan + the self-test rework plan (this is a refactor and needs a one-shot plan; it is not suited to editing on the fly);
- the index versioning mechanism (data.win fingerprint + automatic invalidation + background rebuild);
- acceptance criteria and output conventions for the ch3–ch5 B-side traversal (which differences count as "deterministic", and how to align them with ch2's conclusions).

## Appendix A: glossary (for ChatGPT)

| Term | Meaning |
| --- | --- |
| data.win | GameMaker's single data file (rooms/objects/GML/textures/fonts/strings), one per chapter |
| injection layer / api | the set of GML scripts (409) that Neutraled itself writes into data.win, providing console/agent/snapshots etc. |
| live scripts | `<repo>\live\**\*.ntl`, hot reloaded at runtime, no redeployment needed |
| deploy | compile api + mods into `chapterN_windows\data.win`, requires a game restart |
| B-side | DELTARUNE's alternative route; on the Neutraled side it is controlled by `flag[915]/[916]` |
| snap (snapshot) | a save-level snapshot of room + coordinates + plot/flags/party, used by the agent to re-verify the same scene repeatedly |
| warp | jump directly to a room (optionally invoking a snapshot; `raw` does not) |
| spawn index | the reverse index of "who created an object at runtime" (built by scanning `instance_create` in the dump) |
| MER | the GUI of mapedit (`ntl-gui.exe mapedit gui chN`), the core product UI of this project |
| fc / fe | `global.fc` (speaker number) / `global.fe` (expression number), set by the `\F` / `\E` control codes in dialogue text or by the command stream |
| phase (B-side) | `scr_sideb_get_phase()`: when `flag[916]==0`, tiers 1/2/3/4 are selected by `flag[915]` |

## Appendix B: how to quickly verify a conclusion

```
# whether a given CLI switch exists and whether its help text is aligned
bin/ntl-gui.exe --help --audit

# which instances a chapter's room has (including legacy GameObjects)
bin/ntl-gui.exe mapedit index-export <data.win> <out.json>      # outputs rooms[].instances[]

# which object/event/line a dialogue line comes from
MER code view -> Ctrl+Shift+F -> enter a keyword (Chinese works; English needs ② to be done)

# whether an object is created at runtime, and by whom
%APPDATA%\Neutraled\mapedit\spawn-chN.json -> sites[].s / c / q / l

# current runtime state of the game (requires agent control)
python tools/agentctl.py eval 'gml.get_global("plot")'
```

## Appendix C: evidence sources for this report

- `git log/status/branch/remote` (this command's output, see §6);
- `Get-ChildItem` statistics for file counts and sizes per directory (§2.3, §3, §6);
- `gui/Neutraled.Gui.csproj`, `mapedit/src/ntl-mapedit/ntl-mapedit.csproj` (target framework, dependencies, version);
- the 854 PASS self-test output (`C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-test\selftest.log`);
- the publish output of `bin\ntl-gui.exe` (`PUBLISH_EXIT=0`, `BIN=64185267 2026-11-19T22:05:20`);
- the `git push` result (`8879e76..17e7f24  main -> main`, `PUSH_EXIT=0`) and `git ls-remote origin refs/heads/main` = `17e7f246ce4de311cfa1ee530203cc89b8b6f5a7`;
- a per-directory comparison of the size and mtime of `release\*\install\ntl-gui.exe` (§6, the release-package row).

Not verified and not written down: the exact mod list in `mods.off/`, the per-room numbers in `SURVEY_FULL.md`, and the current section content of `dr.ini`. These can be checked again if needed.
