# Neutraled (ntl)

> **An Everest-style mod manager / API for DELTARUNE** — all mods stack on equal footing, and **the vanilla files are never modified**.

```
                    ┌──────────────┐
    any mod  ──────▶ │  Neutraled   │ ──────▶  patched data.win (restore in one step)
 (native/legacy/    │ inject+stack │
     Kristal)       └──────────────┘
```

## Three principles that never bend

1. **All mods are equal** — there is no "main mod" and no privileged position
2. **Vanilla files are never touched** — the vanilla `data.win` is backed up to `Neutraled/backup/`; uninstalling restores it completely
3. **Steam playtime / cloud saves / achievements are preserved** — launching always goes through Steam (`steam://rungameid/1671210`)

## Quick start

```powershell
# install (auto-detects the Steam library; or point it at a game dir with --game "<game dir>")
ntl-gui.exe --install

# deploy (do BOTH root and the chapter, otherwise the game runs stale code from the chapter selector)
ntl-gui.exe --deploy --chapter root
ntl-gui.exe --deploy --chapter chapter4

# after launching, press F2 in game to open the console: help / mods / hooks / profile / lang zh
# the 6th row of the in-game Settings menu becomes "Mod Settings" (same look as the official rows; opens a native second-level menu page): chapter / loaded mods / UI language / redeploy and restart
ntl-gui.exe --uninstall      # full restore
```

## Changelog (unreleased, not yet released)

Everything below exists in the local development branch only; no release bundle has been cut for it and the
installer version stays at 1.2.1.

- **Creator Studio workspace (prototype)**: `View -> "Unified Studio Workspace (prototype)..."` opens a
  read-only resource catalogue (12 categories) beside the editors, with a resource browser (sprite frame strip,
  room thumbnails, references, dialogue lookup, GML reference scan, two-hop dependency trace) and a
  document/save contract. The prototype **never writes `data.win`** and is not yet a general editor; see
  `docs/CREATOR_STUDIO.md`.
- **Editor extension contract (SDK)**: a plugin may also implement `IEditorPlugin` to contribute commands,
  panels, inspectors and resource providers to the studio. Contributions are declarative, capped, transactional
  (a throwing `RegisterEditor` rolls the whole plugin back) and reported as diagnostics; callbacks receive only
  strings and metadata (`EditorWorkspaceContext`), never game data or editor controls. See `docs/PLUGINS.md`
  and `sdk/README.md`.
- **Light-world battle (MVP)**: one-enemy battles inside the current light-world room with
  FIGHT / ACT / ITEM / MERCY, a red-SOUL bullet phase, JSON-defined enemies / attacks / encounters / turns and
  a `LightBattle` script API; generated as a normal mod, with the dark world and the vanilla battle system left
  untouched. **Covered by offline self-tests only - not verified in a running game yet.** See
  `docs/LIGHT_BATTLE.md`.
- **Resource model behind the studio**: resource identity, reference graph, asset-layer / tile / background
  references, two-hop dependency analysis with a report format, a lossless dialogue IR with
  control-code-aware tools, sprite documents and animation, static GML sprite references and a GML symbol
  index (tasks 56-71); each has an MER self-test group listed in `docs/CREATOR_STUDIO.md`.
- **Privacy guard for staged diffs**: `tools/check-sensitive-diff.ps1` scans the staged diff for
  machine-specific paths, cloud / credential tokens, private keys, bearer tokens and inline secrets before a
  commit, and fails closed when the diff cannot be read; it never prints the matched text. Hardened against
  case variants, wrapped secrets and diff-format look-alike lines (tasks 79-GH-2 / 79-GH-3).
- **Docs**: `docs/CREATOR_STUDIO.md`, `docs/LIGHT_BATTLE.md`, `docs/TESTING.md`, `docs/PLUGINS.md` and
  `sdk/README.md` updated to match the code above.

## Changelog (1.2.1 / 2026-11-18)

- **Fix `--make-bside` having no effect on real saves**: besides `flag[915]`/`flag[916]`, the B-side is also gated by `scr_sideb_checkencounters()` — `obj_weirdroute_manipulator.gml:706` checks 19 "A-side encounter fought" markers every frame (531–535 / 538 / 553–556 / 559–567) and sets `flag[916]` to 1 whenever a value is neither 0 nor 6, which voids the B-side on the spot (symptom = the save is edited and nothing changes in game). `--make-bside` now clears those 19 markers as well, and the read-back check also verifies `flag[531]==6`. Verified on the real machine: edit slot 2 → load the save in game → `915=20 / 916=0 / phase=4`, and `obj_forcefield` ×2 reappears at the mansion entrance. See `docs/BSIDE_AB_TEST.md`.
- **Agent mode (`tools/agentctl.py`) gains automatic recovery**: `is_frozen()` (detects a crash from the `state.json` mtime, not its content — the old content is still there after a Code Error), `wait_room()`, `relaunch(chapter, slot)` (kill the process → launch through Steam → pick chapter → pick slot → enter the game; measured 15.5 s from the save screen and 111 s after a crash), plus the `frozen` / `restart` CLI additions. `docs/AGENT_PROTOCOL.md` gains §8 items 16–18 (a 30 s heartbeat timeout makes `input` silently useless; `flags` from `state()` are not live values, use `eval`).
- **B-side A/B measurement (ch2 mansion, 47 rooms, run automatically by the agent)**: 8 rooms differ deterministically — `obj_forcefield` in `room_dw_mansion_entrance`, `obj_marker` 58→2 in `room_dw_mansion_dining3`, claw marks 5→29 in `room_dw_mansion_tasquePaintings`, background lines and markers in `room_dw_mansion_top`, and so on. The method (`warp raw` + A-side `flag[531]=0` + reading real values with `eval`) and all results are in `docs/BSIDE_AB_TEST.md`.
- **Code workspace merged into the map editor (MER)**: `F8` (or clicking "Map | Code" above the canvas) switches the centre area to the code view — a file tree on the left (`live` / `mods` / `docs`), an editor with syntax colouring and line numbers in the middle (word wrap on by default; `Ctrl+S` saves the script instead of data.win; `Ctrl+Space` / `Ctrl+J` complete, with the symbol table coming from `api-registry.json`, 2373 entries measured), and the live `dr-api.log` at the bottom; the toolbar has new/open/save/refresh/complete/hot reload (writes `reload.flag`)/open directory/log. Colour order: comment → string → keyword → built-in function → namespaced function → number (dark palette). Note: **RichTextBox fires TextChanged while colouring**; that is suppressed, otherwise opening a file would immediately count as an "unsaved change". Self-test `mapedit-test` 829 → **845 PASS**. See `docs/MER_CODE_WORKSPACE.md`.
- **Read-only vanilla code entry (MER code workspace)**: the code view's left tree gains a top branch `Vanilla code (read-only) · chN`, kept apart from `live` / `mods` / `docs` and marked in orange. Clicking "Export vanilla" decompiles the current data.win in the background with `mapedit dump-code` into `%APPDATA%\Neutraled\mapedit\vanilla\chN\` (ch2 measured 3559 files / 14.5 MB, about 40 s, reusable; existing files are used as they are), and the tree expands on demand (three thousand files are not preloaded); opening a file with double-click/Enter reuses the same editor (colouring, line numbers, wrap, completion) but is **read-only**: `Ctrl+S` only says "vanilla code is read-only", writes nothing and does not touch data.win, and it **does not participate in script dirty or data.win dirty** (closing the window / switching views never asks "do you want to save"). For locating: the filter box at the top filters by file name (lazy loading + 260 ms debounce), the toolbar's "Search vanilla" scans the whole chapter's .gml text and lists results in the tree as `file:line`, and double-click jumps straight to that line. A real defect was fixed along the way: with focus inside the code workspace, `Ctrl+A`/`Delete` were captured by the global key table as "select all instances" / "delete selected entities", so typing in the filter box could modify data.win by accident — focus inside the workspace is now always left to the control itself. Self-test `mapedit-test` 845 → **854 PASS**. See `docs/MER_CODE_WORKSPACE.md`.
- **Installer / release**: version 1.2.1 (four csproj files).

## Changelog (1.2.0 / 2026-11-18)

- **Editor (MER / `ntl-gui.exe mapedit`) aligned with Lönn**: **all eleven P0 and fifteen P1 items landed** — rebindable keys, transform on selection (Q/E/A/D/L/R/V/H, Shift locks an axis), middle-click clone, cycling through overlapping objects, Shift+double-click selects the same kind, batch properties for a multi-selection, auto-tiling (manual rules + **learn from the selection**), tile flip/rotate written back, dragging to place continuously, right-click "Properties..." and target locking, automatic backup rotation, layer locking/batch visibility, recent files, F11, `Ctrl±`, undo history limit and concrete command, export room PNG (clean by default), action feedback queue, room-list thumbnails (+ multi-select, drag reorder, batch delete/export), menu/field tooltips, brush preview and the last 8 brushes, batch replace by content, filter and colour by category (eight categories, optionally showing only some on the canvas), chapter statistics and data QA (7 rules, double-click jumps to the room); the key table is the single source of truth (shortcuts shown in menus follow rebinds, and rebinding makes the old key stop working at once). Self-test `mapedit-test` **89 → 734 PASS**. See the 1.2.0 section of `mapedit/README.md` and the implementation table in `docs/MER_Loenn_GAP.md`.
- **Room reference scan (MER)**: when deleting/reordering rooms it now reports "who references it", covering room creation code, room PreCreate, instance CreationCode/PreCreateCode, all object events, scripts and orphan code. The key addition is **numeric room indices** — 96% of DELTARUNE doors are written as `doorRoom = <number>` (408 sites measured in ch4) and used to be invisible to the scan, so drag-reordering silently pointed those doors at other rooms. "Referencing a room by a name that does not exist in data.win" (13 names / 23 sites measured in ch4) is now listed in its own bucket, flagged as inherent to the vanilla data.
- **B-side save rework (based on the source mechanism, no more templates)**: the B-side switch is `flag[915]` (progress) + `flag[916]` (failure marker) in the save — `obj_weirdroute_manipulator.gml:603` has `if (flag[915]==0 && flag[531]==6) flag[915]=1`, and `scr_sideb_get_phase()` buckets on 915 (1–3 → phase 1, 4–6 → phase 2, 7–19 → phase 3, ≥20 → phase 4). So `--make-bside` now does exactly one thing: **rewrite the real save into the B-side state** (write 915, clear 916, set `flag[531]=6` for ch2); rooms/party/plot are never touched, and continuing the game follows the B-side branch. `--bside-list` lists 915/916, phase and room per slot, and `--from-slot` / `--phase` choose which slot to copy from and which phase to start at. The bundled templates (`bside/templates/`), `--import-bside` / `--save-name` / `--template-only` and the dr.ini `SideB` write are gone — measurement shows `filech*_b`, `[side_b] complete` and `[G_x_y] SideB` are all **produced after clearing ch5 on the B-side**, and writing them does not make the game believe you are playing the B-side. Files are written to the `%LOCALAPPDATA%\DELTARUNE` that the game actually reads, following the junction state; before rewriting, a `filech<N>_<slot>.bak-<timestamp>` copy is kept (the last 10 are retained, so a bad edit can be undone by copying the backup back).
- **Story snapshots isolated per chapter (fixes a whole-chapter Code Error on ch4)**: snapshots used to be stored flat by room under `Neutraled/agent/snap/` and shared by all five chapters, so contents and chapter number polluted each other — applying another chapter's snapshot changed `global.chapter`, the `if (global.chapter == 4)` branch of `obj_mainchara` stopped being taken, `tower_shake_xoffset` was never assigned, and Draw crashed as soon as a room was entered. Snapshots now live in `snap/ch<N>/`, and the chapter number is validated before applying; a mismatch is rejected outright. Real-machine comparison (same script, same room): ch2 crashes **15/279 → 3/279**, ch4 **57.6% → 7.9%**. See `docs/AGENT_PROTOCOL.md` §11.7.
- **Agent mode**: new `skipstory` (skips whole story segments: keeps confirming until nothing changes for 5 s, stopping at embedded choices), `snap` (story snapshots, including `snap status`), `gml.set_global_elem` (writes global array elements); the chapter selector accepts virtual keys, so the agent can go from the Steam launch all the way into the game unattended; `warp` supports snapshot playback and rendering. See `docs/AGENT_PROTOCOL.md` §10–§12.
- **CLI**: `ntl-gui.exe --version` now shows the product version (`Neutraled 1.2.0  (API 1.1.1)`) — it used to print the "API compatibility layer version 1.1.1" as if it were the product version, which made releases easy to misjudge.
- **Installer / release**: version 1.2.0, release bundle `release/Neutraled-1.2.0` (install single file 64.12 MB + src 1012 files).
- **Full traversal survey (all ch1–ch5 rooms run on the real machine)**: on the normal route **1083 of 1257 rooms are reachable (86.2%)**; of the 174 failures, 107 are the room's own Creation Code sending the player away immediately (vanilla design, not a failure). All 67 warp crashes **captured the Code Error text** and were attributed one by one to "vanilla data reference / missing prerequisite instance / drawing a non-existent asset". **Only one class of problems in Neutraled itself was found — cross-chapter story-snapshot pollution, now fixed**. B-side conclusion: it is not a separate set of rooms but the same rooms behaving differently; **ch1 has no B-side content**; ch2 has rearranged room props (an independent re-check found 9 of 14 rooms differing deterministically); ch3/ch4/ch5 are dialogue/enemy/scene branches. The full report is in `docs/SURVEY_FULL.md` (including the raw jsonl and the reproduction scripts).

## Changelog (1.1.1 / 2026-11-10)

- **Chapter selector**: the `→` arrow on the selected row became a pixel heart (`spr_heart`, 16 px, a 3 px gap from "Chapter N"; it falls back to the arrow when the sprite is unavailable). `api/ntl_root_draw.gml`.
- **Editor (MER / ntl-gui.exe mapedit)**: a new "selected only" panel on the right (with nothing selected it shows a one-line hint; with a selection it shows only that entity's info) and an "this room only" object list (on by default; lists only the objects used by instances in this room); battle preview draws schematic shapes by bullet `type`; the "Turns / Bullets" page gains "Vanilla bullet info..." (controller decompiled code + vanilla bullet assets); a new read-only CLI `mapedit roomflow`; every grid dropdown column goes through `GridSafety`, so the "DataGridView default error / invalid ComboBoxCell value" dialogs no longer pop up.
- **Installer / release**: version 1.1.1 (`builder/Paths.cs`, four csproj files), release bundle `release/Neutraled-1.1.1` (install 61.06 MB single file + src).

## Importing legacy mods (converted to the Neutraled format automatically)

You do not need to know which ecosystem it comes from; one command recognises it:

```powershell
ntl-gui.exe --import-mod <package dir | zip | xdelta | data.win> [--dry-run]
```

Supports **Modding.xml / Deltamod(meta.toml) / mod_config.json / bare xdelta / bare data.win / Kristal / native mods**.
See **[docs/PIPELINE.md](docs/PIPELINE.md)**.

## Coexistence rules (in one sentence)

> **A chapter can have only one whole-package data.win base; everything else (Lua scripts, hooks, GML patches, asset packs, files overrides) stacks freely.**

When several mods compete for the base, Neutraled **reports it loudly** (and writes it to `conflicts.json`) instead of dropping them silently:

```
[2/5] [warning] 4 mods provide a whole-package data.win, only 1 base can be used for this chapter:
        ✔ active    converted.deltarune_60_fps.badartadventure
        ✘ ignored   converted.dojo.xanzo1        <- its scripts/assets/files overrides still apply
        → switch the base: --base-mod <id>
```

## Capabilities at a glance

| Capability | Description |
|---|---|
| Core injection | bootstrap prepend + controller + event bus (injected into root and every chapter) |
| **Function hooks** | pre / post / override; **several mods can hook the same function and coexist** |
| **Lua interpreter** | lexer/parser/evaluator/metatables/OOP/require/standard library + **performance optimisation ↓37–41%** |
| **Cross-mod interop** | export/import symbols, event bus, shared bus, shared assets, separate saves (17/17 accepted) |
| **Tiled maps** | 122/122 conversions succeeded; runtime loading/drawing/collision/camera/player |
| **Kristal compatibility layer** | class system (22 engine base classes), objects/enemies, LOVE2D bridge |
| **Legacy mod import** | measured on 8 real GameBanana mods (see docs/PIPELINE.md) |
| **One-stop download + convert** | `--install-id <gamebananaId>` / `--install-url <url>` download, detect the package type and route the import automatically (xdelta / data.win / .ntlmod / Kristal / GM3P / external engine); the old names `--fetch` / `--fetch-mod` still work as aliases |
| Deploy cache | hard-link reuse 21s → 0.8s; the signature contains the api fingerprint and invalidates automatically |
| Quality tools | `--lint` / `--doctor` / `--smoke` / `--api-doc` / `--selftest` |
| Console | **64 commands** + scrolling/history/macros/aliases; output is bilingual (built-in zh/en UI languages, plus 4 external language packs shipped alongside) |
| **Profiles / snapshots / restore points** | `--profile-*` (enabled set + `base_mod`; game settings from an old profile keep applying), `--snapshot-*` (per-mod version snapshot, a real copy), `--restore-*` (whole-game restore point, export/import across machines) |
| **GameBanana + download queue** | `--search` / `--gb-files` / `--install-id` (download → identify → import in one go; the old names `--gb-search` / `--gb-install` are aliases), `--route-probe` (read-only package-type probe), `--queue-*` (resume, blacklist) |
| **Plugin system** | C# DLL plugins + `plugin.json` manifest/permissions, unloadable loading through `AssemblyLoadContext` (see `sdk/`) |
| **Editor extensions (SDK)** | the same plugin assembly may implement `IEditorPlugin` to add studio commands / panels / inspectors / resource providers; declarative permissions, capped output, transactional registration, diagnostics (see `docs/PLUGINS.md`) |
| **Themes** | 4 built-in themes + external theme JSON; `--theme-use` changes the in-game console palette directly |
| **External language packs** | `Neutraled/lang/lang_*.json`; built-in zh/en (100%), the 4 external packs shipped alongside (de/es/fr/ja) are at 69.2% coverage (82.3% in game), check with `--lang-coverage` |
| **In-game Mod Settings panel** | 6th row of the Settings menu (injected by the deploy patch, styled like the official rows; the vanilla Return to Title / Back shift down to rows 7 and 8): chapter toggle / number of loaded mods / UI language (6, switched instantly; zh/en complete, the 4 external ones are being translated) / redeploy and restart / mod self-registered items; it opens a native second-level menu page (`global.submenu == 51`), `↑↓` to select, `Z`/`Enter` to confirm, `X` to go back; the font is the official menu font (`mainbig`), the frame keeps its vanilla size and the extra rows are handled by a scrollbar (see docs/MANAGE.md §11, §11.4, docs/MODMENU-API.md) |
| **Built-in font completion** | at deploy time, based on the text the output will really use, the glyphs of the bundled pixel font package are added to `fnt_main` / `fnt_mainbig` / `fnt_small` / `fnt_legend` (only what is genuinely missing); a vanilla base plus a Chinese lang pack no longer produces "whole blocks of blank text"; the translations themselves come from the human localisation team (see docs/MANAGE.md §11.2, `--font-probe`) |
| **Web UI** | zero-dependency HttpListener static page (`--web`, cross-platform; the WinForms GUI is still the native Windows front end) |
| GUI / Studio | `ntl-gui.exe` graphical manager, `ntl-gui.exe studio` code editor (**the same live-script editing is also merged into the map editor**, see "code workspace" in the row below; studio remains a separate entry point) |
| **Map / battle / story editor** | `mapedit/` (`ntl-gui.exe mapedit`): edit rooms/layers/instances/tiles directly on the vanilla data; rewrite vanilla dialogue (text overrides); battle and story editing; saving creates a Neutraled mod; the room list on the left is ordered by story flow (branches indented under the main line); **code workspace** (`F8`): the centre area toggles between "Map / Code" and edits `live` / `mods` scripts directly (syntax colouring, line numbers, completion, live `dr-api.log`, hot reload), `Ctrl+S` saves the script instead of data.win |
| **Creator Studio (prototype)** | `View -> "Unified Studio Workspace (prototype)..."`: a read-only catalogue of rooms / objects / sprites / backgrounds / fonts / sounds / code / shaders / sequences / timelines / textures / paths, a resource browser (frame strip, thumbnails, references, dialogue lookup, GML reference scan, two-hop dependency trace) and the editor extension host; it never writes `data.win` (see `docs/CREATOR_STUDIO.md`) |
| **Light-world battle (MVP)** | generator + GML runtime for light-world encounters: one enemy, FIGHT / ACT / ITEM / MERCY, red-SOUL bullet phase, JSON data format and a `LightBattle` script API; offline-tested only, not verified in a running game (see `docs/LIGHT_BATTLE.md`) |

> Terminology: **mod** and **module** are used interchangeably here and mean the same object; **deploy** = the builder generates each chapter's `data.win` and switches the output, **install** = putting Neutraled into the game directory, or importing a mod package into `mods/` — the two are not the same thing.

## Documentation

| Document | Contents |
|---|---|
| [docs/GETTING-STARTED.md](docs/GETTING-STARTED.md) | **install / uninstall / write your first mod in 30 minutes** |
| [docs/CONSOLE.md](docs/CONSOLE.md) | Console: command system + interaction (scroll/history/completion) + power commands |
| [docs/MANAGE.md](docs/MANAGE.md) | Management and extension: profiles / per-mod snapshots / whole-game restore points |
| [docs/THEMES-LANGS.md](docs/THEMES-LANGS.md) | Themes (palettes) and localisation (bilingual zh/en + external language packs) |
| [docs/SCRIPTING.md](docs/SCRIPTING.md) | Scripting and interop: Lua development guide / live scripts / cross-mod interop API |
| [docs/PIPELINE.md](docs/PIPELINE.md) | Conversion and deploy pipeline: legacy mod import / coexistence rules / fonts / caching / performance |
| [docs/PROJECT.md](docs/PROJECT.md) | Project status + testing guide (what lint/doctor/smoke each catch) |
| [docs/API_REFERENCE.md](docs/API_REFERENCE.md) | Auto-generated API documentation |
| [docs/CHAPTER_DEV.md](docs/CHAPTER_DEV.md) | Building your own chapter from scratch |
| [docs/ROOM_PATCHES.md](docs/ROOM_PATCHES.md) | Room/map diffing: every `roomPatches` / `rooms` field in mod.json, rename vs remove, verification checklist |
| [docs/GB.md](docs/GB.md) | GameBanana browsing, download queue, blacklist |
| [docs/PLUGINS.md](docs/PLUGINS.md) | Plugin development (SDK, manifest, permissions, hooks, editor extensions) |
| [docs/CREATOR_STUDIO.md](docs/CREATOR_STUDIO.md) | Creator Studio (prototype): workspace layout, resource catalogue, document contract, editor extensions, self-tests |
| [docs/LIGHT_BATTLE.md](docs/LIGHT_BATTLE.md) | Light-world battle (MVP): generation, data format, turn flow, SOUL phase, script API, world safety |
| [docs/WEBUI.md](docs/WEBUI.md) | Web interface (endpoints, ports, automatic stop) |
| [mapedit/README.md](mapedit/README.md) | Editor (mapedit/): room editing / vanilla text rewriting / battle and story / how to launch / tests |
| [docs/UPDATE.md](docs/UPDATE.md) | Game updates: detect / prompt / adopt a new baseline (no silent downgrade after a Steam update) |
| [docs/PORTABILITY.md](docs/PORTABILITY.md) | Moving machines / portability: installing on a new machine, self-locating watchdog, DOTNET_ROOT, test-script paths |

## Building from source

```powershell
# needs the .NET 9 SDK; also the UTMT dependency libraries (UndertaleModLib.dll / Underanalyzer.dll /
# Newtonsoft.Json.dll / Magick.NET-Q8-AnyCPU.dll / Magick.NET.Core.dll): read from <game root>\UTMT\ by
# default, or point the NTL_UTMT_DIR environment variable elsewhere
# (when they are missing the build fails with "UTMT dependency library not found", see docs/MANAGE.md)
# single entry point ntl-gui.exe: the builder CLI / map editor / Studio are all merged into its library
# (since 1.1.0 it no longer produces ntl-builder.exe / ntl-mapedit.exe / ntl-studio.exe)
dotnet build gui\Neutraled.Gui.csproj -c Release   # -> gui\bin\Release\net9.0-windows\ntl-gui.exe
# run: ntl-gui.exe (manager) / ntl-gui.exe <builder switch> / ntl-gui.exe mapedit / ntl-gui.exe studio
# with an SDK installed in the user directory (%USERPROFILE%\.dotnet): set DOTNET_ROOT before running the
# framework-dependent apphost directly, otherwise it reports "Failed to resolve hostfxr.dll". The release
# bundle is self-contained and has no such requirement.

# one-shot tests (static suite; does not launch the game)
test.bat                # = _test/fulltest-static.ps1: build/lint/doctor/smoke/deploy/verify/package/install round-trip
test.bat -SkipPackage   # skip packaging and the install round-trip
test.bat -OutDir <dir>  # result directory (default E:\aiwork\out\Neutraled2\fulltest; falls back to %USERPROFILE%\Desktop\aiwork\out\... when E: does not exist)
# real-machine / external chapter / installer suites: _test/fulltest-game.ps1, _test/fulltest-external.ps1, tools/verify-install.ps1
```

## Known limitations

- **Kristal main engine** (the `src/kristal.lua` state machine) is not ported — what exists is a compatibility layer; a Kristal project's Lua logic has to be migrated by hand (`--import-kristal` prints the to-migrate list, assets are converted automatically)
- **Kristal plugin-style mods** (only scripts/+assets/, no mod.json) cannot be converted on their own and must be attached to a Kristal project
- Lua not implemented: part of the coroutine semantics / `goto` / full `string.format`
- The interpreter has an execution budget (roughly safe within 10k loop iterations); use GML for heavy work
- Deeply recompiled mods (dojo/LM) and translations have index-mapping gaps
- **Only one whole-package data.win mod can be enabled per chapter** (see the coexistence rules in docs/PIPELINE.md)
- **The in-game console has no profile/snapshot commands**: `profile` is the performance report; those features go through the CLI (`--profile-*` and friends) and the Web UI (which can apply them);
  in the GUI there is only [Toolbox → Profiles (read-only)]: it shows which profiles exist and how many mods each enables (the same data as `--profile-list --json`) and offers no apply action
- The console's **history lines are not re-laid-out on a language switch** (lines already printed keep the language they were printed in; only the title/hints/subsequent output use the new language)
- `--game <root>` also applies to feature switches (`--profile-*` and friends); always pass it in sandbox tests, otherwise it writes into the real game root

## Environment

| Item | Value |
|---|---|
| Game | DELTARUNE (GameMaker 2023.6), Steam App **1671210** |
| Log | `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` |
| Automated tests | `_test\autotest.ps1` (switches to the English IME, synthesises key presses, takes screenshots) |
