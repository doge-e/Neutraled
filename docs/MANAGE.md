# Management & extension: profiles / snapshots / restore points (MANAGE)

> **This part contains** (in order):
> - [Management & extensions (MANAGE)](#management--extensions-manage) — management and extension overview (quick reference)
> - [Profiles (PROFILES)](#profiles-profiles) — profiles: switching the enabled set and the game settings
> - [Snapshots (SNAPSHOTS)](#snapshots-snapshots) — single-mod version snapshots
> - [Restore points (RESTORE) and blacklist (BLACKLIST)](#restore-points-restore-and-blacklist-blacklist) — whole-game restore points and the blacklist

## Management & extensions (MANAGE)

This document covers Neutraled's management features: **profiles / snapshots / restore points / blacklist / GameBanana downloads / plugins / themes / language packs / web UI / cross-platform**.
They all run through the same CLI process (`ntl-gui.exe`) and do not depend on a graphical interface, so they work unchanged on servers, in CI, and on macOS/Linux.

> Convention: every command accepts `--lang en` to switch the output language (or set `lang` in `config.json`).
> Tokens after the main switch and before the next `--` are **positional arguments**; optional arguments are always named switches (`--name`, `--out`, `--force` …).
> Exit codes: `0` success, `1` failure, `2` usage/argument error, `3` refused (for example the game is running).

---

### 1. Data layout

| Path | Content |
| --- | --- |
| `Neutraled/profiles/<id>.json` | One profile: the enabled set + the game settings written on apply |
| `Neutraled/profiles/active.json` | A **mirror** of the current active-profile pointer (the authoritative value is `active_profile` in `config.json`; this file is for external tools to read, and when the two disagree `config.json` wins) |
| `Neutraled/snapshots/<modId>/<version>/…` | The version snapshot of one mod (**a real copy** with its own inode — never a hard link, otherwise editing live in place would edit the backup too) + `.snapshot.json` metadata |
| `Neutraled/restore/<pointId>/manifest.json` | A whole-game restore point: the manifest of each chapter's data.win + the data copies |
| `Neutraled/blacklist.json` | The blacklist (hides search results by id / name / category) |
| `Neutraled/dl/queue.json` + files in the same directory | The download queue and the downloaded archives |
| `Neutraled/plugins/<dir>/plugin.json` | Plugin manifest + entry DLL |
| `Neutraled/themes/<id>.json` | External themes (built in: dark/light/high-contrast/classic-deltarune) |
| `Neutraled/console-theme.json` | The palette the **in-game** console is currently using (written by `--theme-use`, read by the GML side at startup) |
| `Neutraled/lang/lang_<code>.json` | External language pack |

---

### 2. Profile

One profile = "which mods are enabled" + "the settings carried over when switching" (a new profile only auto-captures `base_mod` by default; settings recorded in older profiles keep being applied). Applying a profile = directly rewriting the `enabled` field of each `mods/<id>/mod.json` (the same place the GUI checkboxes change).

```powershell
ntl-gui.exe --profile-new story --name "Story only" --from default   # use an existing profile as the base
ntl-gui.exe --profile-list                                           # list all profiles + the currently effective one
ntl-gui.exe --profile-list --json                                    # the same list as a machine-readable structure (the GUI's read-only entry point reads it)
ntl-gui.exe --profile-show story                                     # show one profile's enabled set
ntl-gui.exe --profile-use story                                      # apply it (rewrites enabled in mod.json)
ntl-gui.exe --profile-copy story story-test --name "Story (experimental)"
ntl-gui.exe --profile-rename story story2
ntl-gui.exe --profile-delete story-test [--force]
ntl-gui.exe --profile-export story [--out out.json]
ntl-gui.exe --profile-import out.json [--force]
```

`--profile-use` prints "changed N mods"; when the same id already exists `--profile-new` **does not overwrite** and returns exit code 2 (use `--profile-copy` or pick another id); `--profile-delete` on the active profile needs `--force`, otherwise it returns 2.

### 3. Per-mod version snapshot

Make a point-in-time copy of a single mod's directory: `--snapshot-create` records **version + note + directory-tree hash**, and you can switch back in place afterwards.

```powershell
ntl-gui.exe --snapshot-create konami --version 1.2.0 --note "add two-player mode"
ntl-gui.exe --snapshot-list konami
ntl-gui.exe --snapshot-use konami 1.2.0 [--force]     # switch back (the current content is first saved as a safety snapshot)
ntl-gui.exe --snapshot-import konami D:\konami-1.1.zip --version 1.1.0
ntl-gui.exe --snapshot-delete konami 1.1.0 [--force]
ntl-gui.exe --snapshot-auto                           # create one safety snapshot for **every installed mod**
```

> ⚠ **Disk**: `--snapshot-auto` creates a snapshot for every mod. Measured on this machine with 67 mods (including many test mods) it takes about **2.7 GB**. Use it on demand on production machines; with hard links inside one volume it takes almost no space, and across volumes it degrades to a copy.

### 4. Whole-game restore point

Store "the whole game's current mod state" as one point: the per-chapter data.win hashes + metadata + data copies.

```powershell
ntl-gui.exe --restore-create [--name "before the final boss"] [--from live|profile] [--no-backup]
ntl-gui.exe --restore-list
ntl-gui.exe --restore-apply rp-20260926-120641 [--force]
ntl-gui.exe --restore-export rp-20260926-120641 D:\backup\before-boss.ntlrestore
ntl-gui.exe --restore-import D:\backup\before-boss.ntlrestore [--force]
ntl-gui.exe --restore-delete rp-20260926-120641 [--force]
```

* `--restore-apply` refuses to run while **DELTARUNE is running** (returns 3), and it first writes an `auto-<timestamp>` rollback point automatically so a mistake cannot become irreversible.
* `--no-backup` stores only the manifest and the hashes (fast, saves space); the price is that this point cannot restore content.
* A restore point with data copies is roughly the sum of every chapter's data.win (measured: 6 files, about **509 MB**).

### 5. Blacklist

Hide unwanted entries in the results of `--search` (formerly `--gb-search`) by GameBanana id, name substring or category.

```powershell
ntl-gui.exe --block-add 123456 --kind id --note "reskin pack"
ntl-gui.exe --block-add "NFT" --kind name
ntl-gui.exe --block-list
ntl-gui.exe --block-remove 123456 --kind id
```

### 6. GameBanana browsing and the download queue

```powershell
ntl-gui.exe --search "pizza tower" [--per-page 30] [--no-blocklist] [--dry-run] [--json]
ntl-gui.exe --gb-files 123456 [--gb-type Mod]
ntl-gui.exe --install-id 123456 [--file 1] [--as xdelta|datawin|ntlmod|kristal|gm3p|external] [--dry-run] [--json]   # download + auto-detect the package kind + import (--file is a 1-based index)
ntl-gui.exe --install-url https://... [--as KIND] [--dry-run]   # download from a direct link and import
ntl-gui.exe --route-probe <path|dir> [--json]                # read-only package-kind probe (no download/import)
ntl-gui.exe --queue-add 123456 --name "some mod" [--file 1] [--url direct-link] [--size bytes]
ntl-gui.exe --queue-list
ntl-gui.exe --queue-run [--no-install] [--delete-after]
ntl-gui.exe --queue-remove <entry id> [--delete-file]
```

* Downloads prefer the system `curl` (resumable, 4 retries); on non-Windows platforms or without curl it falls back to the built-in HTTP client.
* Queue state machine: `queued → downloading → downloaded → ready-to-install → installed` (failure / cancel have their own states).
* `--install-id` / `--install-url` (and the old names `--fetch` / `--fetch-mod` / `--gb-install`) call the same importer as `--import-mod` (Kristal conversion included), so **the import result is identical to a manual import**; the package kind is auto-detected by `PackageRouter` and can also be forced with `--as`.
* `--queue-run` installs right after downloading by default; `--no-install` only downloads (the state stays at `ready-to-install`).

### 7. Plugins and hooks

A plugin is a .NET class library (`.dll`) loaded by the host through an `AssemblyLoadContext` (unloadable); the manifest and the DLL live in `Neutraled/plugins/<dir>/`.

#### 7.1 plugin.json

```json
{
  "id": "sample-hello",
  "name": "Sample plugin",
  "version": "1.0.0",
  "author": "you",
  "description": "The smallest Neutraled plugin",
  "entry": "SampleHello.dll",
  "type": "SampleHello.HelloPlugin",
  "permissions": ["mods.read"],
  "requires": [],
  "conflicts": [],
  "min_builder": "1.0.0"
}
```

| Field | Description |
| --- | --- |
| `id` | Unique identifier; **must match the plugin directory name character for character** (a mismatch is treated as a corrupt manifest and refuses to load/write, guarding against directory traversal) |
| `entry` | Entry DLL file name (relative to the plugin directory) |
| `permissions` | `files.read` / `files.write` / `mods.read` / `mods.write` / `proc.run` / `net.http` / `game.data` |
| `requires` | ids of the other plugins it depends on (decides load and hook-call order) |
| `conflicts` | ids of the plugins it is mutually exclusive with |
| `min_builder` | Minimum builder version required |

#### 7.2 Interfaces

```csharp
public interface INeutraledPlugin
{
    string Id { get; }
    void OnInit(IPluginContext ctx);
    void OnShutdown(IPluginContext ctx);
    int OnHook(string hook, IPluginContext ctx);   // non-zero = veto/abort this operation
}

public interface IPluginContext
{
    string GameRoot { get; }
    string NeutraledRoot { get; }
    string PluginDir { get; }
    IReadOnlyList<string> Permissions { get; }
    string Language { get; }
    string? Data { get; }            // hook payload (JSON text); null during OnInit/OnShutdown
    void SetResult(string json);
    void Log(string message);
    void Warn(string message);
    bool HasPermission(string perm);
    string? ReadConfig(string key);   // requires files.read
    void WriteConfig(string key, string? value);  // requires files.write
}
```

Hook names (stable identifiers, not localized): `before_deploy`, `after_deploy`, `before_import`, `after_import`, `on_command`, `before_exit`.
A non-zero return from `before_deploy` / `before_import` **aborts** that deploy/import and shows the user the content of `SetResult`; the return value of `after_*` does not affect the flow.

#### 7.3 Commands

```powershell
ntl-gui.exe --plugin-list
ntl-gui.exe --plugin-info sample-hello
ntl-gui.exe --plugin-enable sample-hello
ntl-gui.exe --plugin-disable sample-hello
ntl-gui.exe --plugin-install <directory or .ntlplugin package> [--force]
ntl-gui.exe --plugin-remove sample-hello [--force]
ntl-gui.exe --plugin-hooks         # load every plugin and print the hook-call log (hook/rc/id/elapsed)
```

Permissions are **cooperative**: an undeclared `ReadConfig`/`WriteConfig` is always refused and logged, and a plugin cannot use them to reach arbitrary file paths — but this is not a security sandbox, so do not install DLLs of unknown origin.

The repository ships a minimal example: `Neutraled/plugins/sample-hello/` (manifest + source).

### 8. Themes

Four are built in: `dark` (default, pixel-identical to before the overhaul), `light`, `high-contrast`, `classic-deltarune`.

```powershell
ntl-gui.exe --theme-list
ntl-gui.exe --theme-use light        # also writes Neutraled/console-theme.json (the in-game console picks it up on its next start)
ntl-gui.exe --theme-show light       # prints the theme JSON (can be redirected to a file)
ntl-gui.exe --theme-import my.json [--force]
```

An external theme (`Neutraled/themes/<id>.json`):

```json
{
  "schema": 1, "id": "mine", "name": "my palette",
  "colors":     { "bg": "#101014", "panel": "#181820", "fg": "#e8e8f0", "dim": "#7a7a88",
                  "border": "#3a3a4a", "accent": "#ffd75f", "highlight": "#c8c8d8",
                  "selection": "#ff9f43", "ok": "#7bd88f", "warn": "#ff9f43", "error": "#ff5f5f" },
  "colors_bgr": { "bg": 1315856, "panel": 2103320 }
}
```

The 11 color keys are fixed: `bg panel fg dim border accent highlight selection ok warn error`. On the game side `ntl_theme_c(name)` prefers `colors_bgr` (GameMaker colors are BGR integers, computed on the C# side so the game need not parse hexadecimal); a missing key falls back to the built-in default automatically, and when the file cannot be read the palette is exactly as before the overhaul.

### 9. Language packs

The UI language = built-in `zh` / `en` (compile-time tables) + external language packs `Neutraled/lang/lang_<code>.json`.
Six are shipped with the project: built-in `zh`, `en`, and the external packs `de`, `es`, `fr`, `ja` (`Neutraled/lang/lang_<code>.json`).
Earlier versions also shipped `ko` / `ru` / `zh-TW`; those three were removed on 2026-09-26 because their scripts have no usable game-style glyphs (Hangul / Cyrillic / Traditional Chinese), see §1 of [THEMES-LANGS.md](THEMES-LANGS.md).

```json
{ "code": "ja", "name": "日本語", "map": { "部署": "デプロイ", "配置档": "プロファイル" } }
```

* key = **the Chinese source text** (identical to the first string argument of the `L(...)` calls in C#). **Empty translations and placeholders whose translation == the Chinese are dropped**, so a missing key falls back to Chinese automatically and a blank is never displayed.
* In game (GML console/HUD) `api/ntl_lang_pack.gml` reads the same file at startup, merging the zh "symbol key → Chinese" table with the language pack into a new table, so `ntl_t`/`ntl_ts`/`ntl_tf` can speak any language without changing a single line.

```powershell
ntl-gui.exe --lang-list                  # available languages + the current language
ntl-gui.exe --lang-use ja                # switch and store it in config.json (the in-game side picks it up on its next start)
ntl-gui.exe --lang-coverage [ja]         # coverage: the C# side and the in-game side are counted separately; exit code 0 = everything at 100%
ntl-gui.exe --lang-template ru --out ru.json   # export a template to translate (with an English reference)
```

Adding a language: `--lang-template <code>` to export → fill in `map` → save as `Neutraled/lang/lang_<code>.json` → `--lang-coverage <code>` to see what is still missing.

### 10. Web UI (cross-platform frontend)

```powershell
ntl-gui.exe --web [--port 7931] [--no-open] [--auto-stop]
```

* Binds `127.0.0.1` only; when the port is taken it retries with +1 (up to 6 times); zero CDN dependencies, the static pages ship with the package (`web/`).
* Panels: status / mod list and toggles / profiles / snapshots / restore points / GameBanana search and install / download queue / plugins / themes / language / deploy.
* API (JSON): `GET /api/status|mods|profiles|snapshots|restore|queue|plugins|themes|lang`, `GET /api/gb/search`, `GET /api/lang/coverage`, `POST /api/mods/toggle|profile/use|profile/save|snapshot/use|restore/apply|gb/install|queue/run|theme/use|lang/use|deploy|shutdown`.
* `POST /api/deploy` needs the host to inject a deploy hook (the CLI does); when `WebUi` is embedded on its own without one it returns 501.

### 11. In-game Mod Settings panel (row 6 of the CONFIG menu)

The game's own **CONFIG (settings) menu gains one extra row**, `Mod Settings`, inserted between `Auto-Run` and `Return to Title`,
with styling completely identical to the official entries (the same indent, white text, selected heart):

```
Master Volume   60%
Controls
Simplify VFX    OFF
Fullscreen      OFF
Auto-Run        ON
Mod Settings    3 mods         ← move the cursor here and press Z / Enter
Return to Title                ← the original row 6, shifted down to row 7
Back                           ← the original row 7, shifted down to row 8
```

> Why not append it as the last row: appended after `Back` it would be **drawn outside the menu box**, looking like a patch bolted on (early versions did exactly that).
> Now it is inserted between the official rows, and row height, indent, text color and the heart all reuse the official set (the two i18n keys `set.row` / `set.value`).
>
> The number in the right column is the mod count **actually loaded by this artifact** (written into `Neutraled/mods.json` in the artifact directory at deploy time), not how many are installed on disk:
> a vanilla-based artifact shows `0 mods`, and the description row (the panel's second row) also reports "N installed on disk".
>
> **The menu box keeps the original height** (`langopt([90, 410, 420], [85, 412, 422])`, exactly as the official code).
> The extra row 8 is accommodated by **scrolling**: when the cursor reaches item 7 the whole column shifts up by one row and a thin scrollbar appears on the right,
> so the original `Back` comes back into view (see §11.4). Early versions made the whole box 36 px taller, which also made the window taller; that has been abandoned.

Once opened it is **not a self-drawn panel** but the game's own second-level menu (native submenu channel, id = 51):
the black box and star-corner border are drawn by the game itself, row height 35, the selected-heart sprite (**resolved by name** `spr_heart`: chapter4=`3695` / chapter1=`922`,
see §11.4 lesson 5) and the bottom description row all match the official submenu;
the font is switched to the `mainbig` the official menu uses as well (no longer to the smaller built-in CJK font, see §11.4).

| Row | What it does |
| --- | --- |
| Chapter select | Lists the registered chapters (official / patched / timeline / external) and their enabled state |
| Loaded mods | The mod count this artifact actually loads (reads `Neutraled/mods.json` in the artifact directory; how many are installed on disk is given in the description row, read-only) |
| UI language | `←`/`→` switch instantly; `Z` opens the language list, `*` marks the current language, effective immediately |
| Redeploy and restart | Writes `Neutraled/launch-request.json` then quits the game, leaving the redeploy to the watcher process |
| (mod-registered entries) | Installed mods can add their own toggles here, see [docs/MODMENU-API.md](MODMENU-API.md) |
| Close panel | Returns to the settings menu (pressing `X` does the same) |

The keys match the official menu: `↑` `↓` to select (looping; more than 5 rows scrolls automatically, with a thin scrollbar hint on the right), `Z` / `Enter` to confirm, `X` to go back;
the bottom description row shows "what this row does" as the cursor moves — it doubles as the message row (for example "redeploy requested…").

* **Requires the deploy patch**: this row is a patch applied to `data.win` at deploy time, and the deploy log should show:
  `enhance: settings menu vertical wrap (up, 8 entries)`, `enhance: settings menu vertical wrap (down, 8 entries)`,
  `enhance: settings menu item 8 (unfold-check)`, `enhance: settings menu item 8 (unfold-assign)`,
  `enhance: settings menu row shift down (Return to Title)`, `enhance: settings menu row shift down (Back)`,
  `enhance: settings menu row 6 draw (Mod Settings) + heart follows the scroll + scrollbar`, `enhance: Mod Settings panel draw (submenu 51)`,
  `enhance: settings menu rows 6/7/8 key takeover`, `enhance: settings menu row 6 keys (dispatched by Neutraled)`,
  `enhance: settings menu row 7 keys (dispatched by Neutraled)`, `enhance: Mod Settings panel input (submenu 51)`,
  `enhance: settings menu scroll offset (_ntl_cfg_off)`, `enhance: settings menu scroll (rows 1..5 …)` (11 entries in total, shifting all 8 official rows up).
  So **every chapter you want to use must be deployed separately** (`--deploy --chapter chapter4`; `--deploy-all` does root + every chapter in one go).
  > `enhance: {tag}` is only the receipt that the patch was queued, **it does not mean search matched** (see the lessons in §11.4);
  > the real gate is deploy self-check (g) "UI enhancement markers".
* **"Redeploy and restart" needs the watcher process**: the same mechanism as `--watch-external` (see [PIPELINE.md](PIPELINE.md) and
  [WEBUI.md](WEBUI.md)), i.e. the process the desktop app leaves in the background after you click "deploy and launch";
  without it this row shows "the Neutraled watcher process must be running", and the other rows keep working as usual.
* **Language**: the panel copy shares the `menu.*` keys of `Neutraled/lang/lang_*.json` with the rest of the UI (six languages ship with the package).
* Implementation files: `api/ntl_settings_row_draw.gml` (drawing that row on the settings page, injected into `obj_darkcontroller`'s Draw),
  `api/ntl_settings_row_press.gml` (key dispatch for that row, injected into the same object's Step),
  `api/ntl_modmenu_open.gml` / `api/ntl_modmenu_close.gml` (entering/leaving the panel = switching `global.submenu` and the cursor slot),
  `api/ntl_modmenu_page_draw.gml` / `api/ntl_modmenu_page_step.gml` (drawing and input of the panel page),
  `api/ntl_modmenu_row.gml` / `api/ntl_modmenu_count.gml` / `api/ntl_modmenu_slot.gml` (row data / row count / cursor slot),
  `api/ntl_modmenu_step.gml` (messages and the exit countdown), `api/ntl_modmenu_deploy.gml` (deploy request).
* **Reference implementation (historical)**: the "MOD SETTINGS" page of the whole-package mod `mods/deltarune_60_fps` (BadArtAdventure) followed exactly this path
  (it occupies `global.submenu == 50`, we use 51): row layout, heart and description row all come from it (it made the box taller to fit extra rows, we switched to scrolling, see §11.4) —
  after an official update, compare against it.
  > ⚠ **That page can no longer be opened** (2026-09-27): after 60fps was converted into a source-level diff layer, its menu object
  > `gml_Object_obj_darkcontroller_Draw_0/_Step_0` collides with our injection point and was written into the layer's `patch_skip`
  > (see route 2 in [PIPELINE.md](PIPELINE.md), "a layer must not override objects that Neutraled patches itself") —
  > so it stays in the source tree only as a **layout reference** (`mods/deltarune_60_fps/badartadventure/<chapter>/ref/data.win`
  > and `mods/60fps_layer/badartadventure/<chapter>/LAYER_REPORT.txt`), no longer a UI you can see at runtime.
* Known limitation: input uses the game's own key API (`up_p()` / `down_p()` / `button1_p()` / `button2_p()`),
  so like the official menu it only accepts the keyboard and needs no extra "window in the foreground" check.

### 11.1 Language switching in the panel and the mod developer API

- **Language**: the "UI language" row of the panel's main list, `←`/`→` switch instantly (effective right away, no game restart needed);
  press `Z` to enter the language list, which lists every available language by its native name (Chinese / English / 日本語 / Deutsch / Español / Français),
  `↑↓` to select, `Z` to confirm (`*` marks the current language), `X` to go back. The choice is written back to `lang` in `Neutraled/config.json`.
- **Mod developer API**: any mod can add its own entries to this panel (label / value / action script, with multilingual copy),
  see [docs/MODMENU-API.md](MODMENU-API.md).

### 11.2 Font completion (built-in multilingual font support)

Whether text such as Chinese/Japanese/Russian can be drawn depends on whether **the current font's glyph table** contains those characters:
the vanilla `fnt_main` has only 96 ASCII glyphs, so once a chapter's `lang\lang_*.json` is switched to Chinese,
the whole legend text draws not a single character (only the three dots of the typewriter indicator remain on screen) — this was the project's first accident.

So **glyphs are added automatically at deploy time** (mod authors need to do nothing):

* The needed character set comes from **the text this artifact will really use** (`AddNeutraledUiChars` in `builder/ContentCheck.cs`, shared with the deploy self-check):
  1. **every string value** of the same directory's `lang\lang_*.json` (chapter text; for root it takes `api/ntl_i18n_init.gml` and `chapters.json`);
  2. the **UI copy string literals** in `api/**/*.gml` (Neutraled's own panels/hints);
  3. **string literals in `mods/**/gml/*.gml`** (the labels/descriptions mod authors write for the "Mod Settings" panel are drawn with these two fonts as well;
     only `gml/` is scanned, **`patches/` is not** — literals in decompiled code are mostly game-internal markers, and counting them only drags the coverage verdict down);
  4. `files/lang_*.json` of every enabled mod; 5. `lang/lang_*.json` (4 files); 6. the chapter names in `chapters.json`.
  ⇒ **Do not assemble copy at runtime** (`"speed " + string(n)` cannot be scanned and draws as hollows); write the literals in `gml/`.
* The target fonts are `fnt_main` / `fnt_mainbig` / `fnt_small` / `fnt_legend` (the game's four body/description fonts).
* Missing characters are cut from the built-in font pack `fonts/ntl_font_cjk.json` (**4974 glyphs / 4 bitmap pages** `ntl_font_cjk_o1..o4.png`; fully re-rendered on 2026-09-30; every glyph is rendered offscreen from **OFL 1.1 open-source fonts** (Noto Sans SC/JP/KR/Symbols 2/Emoji), sources and licenses in `fonts/OFL-NOTICE.txt`):
  each sheet is pasted whole onto a new page at (0,0) (all old glyph coordinates stay valid; this pack is **multi-sheet mode** with `Page=""`, and the importer reassembles the pages), and the new glyphs are scaled by `target EmSize / pack EmSize` and laid out shelf-style in the blank band below,
  with the glyph table re-sorted ascending by `Character` (GMS2 does a binary search at runtime; out of order it drops whole runs of characters).
* Only **what is really missing** is added: an English-only artifact gets not a single glyph and its size is unaffected.
* The deploy log shows:

  ```
  Font completion: text sources all string values of lang_en.json + api/**.gml UI copy + mods/**/gml/*.gml mod copy (2738 characters)
  Font completion fnt_main: +2795 glyphs (96 -> 2891; page 2048x2048 -> 2048x4096, scale 1x)
  Font completion fnt_mainbig: +2795 glyphs (96 -> 2891; page 2048x2048 -> 2048x4096, scale 2x)
  ```

  ```powershell
  ntl-gui.exe --font-probe chapter4_windows\data.win   # re-check the glyph count and the glyph-table self-check (reverse-order matches = 0)
  ```

* **Division of labor**: Neutraled only handles **font/glyph-level support** (able to display, no missing characters, no missing punctuation);
  the actual **translation** of specific text is maintained by the human localization team, and the `lang\lang_*.json` shipped with the package is only a reference translation
  (see [THEMES-LANGS.md](THEMES-LANGS.md) and `--lang-coverage`).
* **License**: the glyphs in the built-in font pack are rendered offscreen from **OFL 1.1** open-source fonts (Noto Sans SC / JP / KR / Symbols 2 / Emoji, plus Ark Pixel 12px for non-Chinese glyphs); the package ships `fonts/OFL-NOTICE.txt` (the source/version/SHA-256/copyright line of every page) and the 6 full OFL texts under `fonts/ofl/`.
* Implementation: `builder/FontMerge.cs` (adds glyphs), `builder/ContentCheck.cs` (works out which characters are needed, sharing one definition with the deploy self-check),
  `builder/FontImport.cs` (writes the font pages and the glyph table), `builder/CjkFont.cs` (generates the built-in pack, `--make-cjk-font`).
### 11.3 Kerning (CJK typesetting advance)

Adding glyphs only makes text "drawable"; whether it draws **correctly** also depends on how many pixels the game advances per character when setting type.

In the vanilla `obj_writer` Draw event, non-ASCII characters always advance by a fixed cell:

```gml
if (ord(mychar) > 505 || ord(mychar) == 183) { wx += ((hspace * 7) div 4); }   // 8 * 7 / 4 = 14
else { wx += hspace; }                                                          // hspace = 8
```

Those numbers were chosen for the vanilla 8-bit font (ASCII about 6 px wide): the Chinese glyphs of the small `fnt_main` are only 11 px wide,
and a 14 px cell just fits; **the Chinese glyphs of the big `fnt_mainbig` are 22 px wide**, so a 14 px cell eats 8 px,
and a whole line of Chinese overlaps and smears together (chapter 1's legend "standing tall at the center of the kingdom." is unreadable to the eye).

So at deploy time it is changed to "advance by the actual width of that character in the current font":

```gml
wx += hspace;
if (global.lang != "ja" && ord(mychar) > 255)
{
    var _ntlw = (string_width(mychar) * max(textscale, 1)) + 2;
    if (hspace < _ntlw) { wx += (_ntlw - hspace); }
}
```

* Taking the **larger** of "the original fixed cell" and "actual glyph width + 2 px gap" ⇒ the layout of English/Japanese artifacts **does not change by a single pixel**,
  and only wide glyphs such as Chinese/Cyrillic get widened.
* `textscale` defaults to 1 (it is 0.5 in small-font contexts such as the phone).
* Only the `global.lang != "ja"` branch is changed: in Japanese mode the vanilla game already tuned it for the Japanese font, and that is left alone.
* The patch point is §2.8 of `builder/Injector.cs` (`obj_writer_Draw_0`), and the log shows it as
  `enhance: text kerning (CJK advances by actual glyph width)`.

**Acceptance method** (after changing it you must look at the real game, not just whether the code is in the artifact):

```powershell
ntl-gui.exe --deploy --chapter chapter1 --game <game root> --no-launch --force
ntl-gui.exe --dump gml_Object_obj_writer_Draw_0 --chapter chapter1 | Out-File -Encoding utf8 dump.txt
```

The dump must contain `if (hspace < _ntlw)`; then screenshot the real game + measure kerning in pixels (a development-time script, not shipped: find the ink by y bands, compute the autocorrelation peak lag). Before/after: ink width 312 px → 600 px, advance lag 12 px → 64 px (screen pixels).

### 11.4 Font size and the scrollbar (without resizing the window)

Early versions made the whole CONFIG menu box **36 px taller** just to have room for the "Mod Settings" row
(`langopt([90, 446, 456], [85, 448, 458])`). The downside was a popup window taller than the official one, out of step with the surrounding UI.
Now **the menu box keeps the vanilla size** and the extra row is accommodated by scrolling; at the same time the font size of this row and of the panel is switched to the official menu font size.

**Font size**: the official pause-menu rows are drawn with `draw_set_font(7)`, which by `scr_84_init_localization`'s English mapping
`mainbig = 7` ⇒ is the game's own `fnt_mainbig` (EmSize 24).
The old implementation switched to the built-in `ntl_font_cjk` (EmSize 12) for Chinese, so it looked half the official size.
Now the game font is used throughout:

* `api/ntl_font_big.gml` → `asset_get_index("fnt_mainbig")` (falling back to `global.font_map[? "mainbig"]` on failure, returning -1 if neither works)
* `api/ntl_font_main.gml` → `fnt_main` (the panel's bottom description row uses it)
* The precondition is that these fonts have already had **CJK glyphs added** (see §11.2) — so the character set must include **Neutraled's own UI copy**
  (the string literals of `api/**/*.gml` + **the mod copy of `mods/**/gml/*.gml`** + `lang/lang_*.json` + the chapter names of `chapters.json`),
  otherwise after switching to the official font the panel's "Loaded mods" and "Chapter select" would turn into blanks instead.
  `AddNeutraledUiChars()` in `builder/ContentCheck.cs` does exactly this, called once in the chapter branch and once in the root branch.

**Scrolling** (three api files + the offset injected by the Injector):

| File | Role |
| --- | --- |
| `api/ntl_cfg_scroll.gml` | `clamp(global.submenucoord[30] - 6, 0, 1)` ⇒ scrolls by one row only when the cursor is on item 8 |
| `api/ntl_cfg_row.gml` | `draw_set_alpha(0)` when the row number is outside the `off .. off+6` window, avoiding "ghost rows" outside the box |
| `api/ntl_cfg_scrollbar_draw.gml` | the thin scrollbar on the right inside the box (track `xx+572`, `yy+150..yy+384`, thumb 7/8 of the track) |

On the injection side, one line `var _ntl_cfg_off = ntl_cfg_scroll() * 35;` is inserted after the `var _xPos = …` statement,
then the y of all 8 official rows (including their value columns) becomes `(yy + <original value>) - _ntl_cfg_off`, and the heart becomes
`yy + 160 + ((global.submenucoord[30] - ntl_cfg_scroll()) * 35)`. The scrollbar is drawn together with the "Mod Settings" row
(appending `draw_set_alpha(1); ntl_cfg_scrollbar_draw(xx, yy);` to the tail of the same replace).

**The code touched in the artifacts is not the same code** (this is the biggest pitfall we hit):

| | chapter4 | chapter1 |
| --- | --- | --- |
| row text | `stringsetloc("Return to Title", "…_95_0")` | `scr_84_get_lang_string("…_95_0")` |
| heart sprite | `3695` | `922` |
| box height expression | `var lang_off = langopt([90, 410, 420], [85, 412, 422])` | inline `draw_rectangle(xx+60, yy+90, xx+580, yy+410)` |

⇒ The `search` of an injected patch must use only short anchors **shared by both variants** (for example `draw_text(_xPos, yy + 325,`),
never variant-specific features such as `stringsetloc` / sprite numbers / `lang_off`.

⇒ **None of the numbers in this table may be referenced directly by the drawing code in `api/**`**: `api` is one and the same and must be packed into 6 chapter artifacts,
so hardcoding `3695` equals hardcoding chapter4 (see lesson 5 below for the real-game accident). The heart always goes through `ntl_heart_sprite()` (resolved by name).

**Five lessons you must remember**:

1. `enhance: {tag}` is the receipt that a patch was queued, **unrelated to whether search matched** (`builder/Injector.cs` logs
   `enhance: …` unconditionally after `QueueFindReplace`). A log that is all green while not a single character in the artifact was changed has really happened.
   That is why deploy self-check (g) "UI enhancement markers" exists: on the decompiled artifact's `obj_darkcontroller` Draw/Step,
   it asserts that all seven markers `ntl_settings_row_draw` / `ntl_cfg_scroll(` / `ntl_cfg_row(` / `ntl_cfg_scrollbar_draw` /
   `ntl_modmenu_page_draw` / `ntl_settings_row_press` / `ntl_modmenu_page_step` are present, and fails if one is missing.
2. **Never let one FR's `search` point at text inserted by an earlier FR**: measured, such cross-FR dependencies silently fail to match
   (even inside the same code entry, in the same batch of `QueueFindReplace`, the insertions are not guaranteed to see each other).
   Anything that needs appending goes directly into the tail of **the same replace**.
3. **Local variables in api must be declared with `var` first**: `ntl_cfg_row.gml` wrote `var _vis = (_k >= _off && …)`
   but omitted `var _k = argument[0];`, and entering the CONFIG page in the real game immediately threw
   `Variable obj_darkcontroller._k(115339, -2147483648) not set before reading it.`
   (GML reports no compile error; lint rule 16 "local variable not declared" + doctor rule 4 now share one scan and catch it in advance;
   it also caught `ntl_love_host.gml` using an undeclared `_a4`).
   Note: do not use the crude test "it is assigned somewhere, so it is defined" — a bare instance-variable assignment like `with (obj) { _x = 1; }` is legal.
4. **`draw_set_alpha` is left at 0 by the last row drawn**: row visibility is implemented with `draw_set_alpha(0/1)`,
   and the panel is drawn after the rows ⇒ when the cursor is not at a scrolling position, the last-drawn row 8 leaves alpha at 0,
   and opening the panel shows **a completely transparent area**. The fix is to add an unconditional `draw_set_alpha(1);` in front of the panel FR's replace,
   and set it once more inside the branch (`draw_set_alpha(1); if (global.submenu == 51) { draw_set_alpha(1); ntl_modmenu_page_draw(xx, yy); } …`).
5. **Resource indices must not be hardcoded**: the **index of a sprite (likewise fonts and sounds) is only its ordinal in that one `data.win`, and changes with the chapter** —
   the same `spr_heart` is `3695` in chapter4 and **`922` in chapter1**. `api/ntl_modmenu_page_draw.gml` early on wrote
   `draw_sprite(3695, 0, _heartXPos, _yy + 160 + ((_coord - _scroll) * 35));` directly, so **in chapter1** opening the Mod Settings panel immediately threw:

   ```
   ERROR in action number 1 / of Draw Event / for object obj_darkcontroller:
   Trying to draw non-existing sprite.
   at gml_Script_ntl_modmenu_page_draw
   ```

   The fix is to look it up **by name**: `api/ntl_heart_sprite.gml` uses `asset_get_index("spr_heart")` + a `sprite_exists()` guard,
   and falls back to drawing a 16×16 red block with `draw_rectangle` when it cannot be resolved (it must not simply skip, or the cursor would be invisible); one diagnostic line is left at runtime,
   and on the real chapter1 it prints `[ui] [panel] heart sprite resolved: spr_heart=922(16x16) spr_heartsmall=924(9x9) … ⇒ using index=922 name=spr_heart`.
   The precedent for the same kind of thing is fonts (`api/ntl_font_big.gml` uses `asset_get_index("fnt_mainbig")`). Lint rule 17 "hardcoded resource index"
   now scans bare indices in `api/**` + `live/**` (`draw_sprite(3695, …)` / `sprite_index = 922`);
   when an index really is intended, add the marker `ntl:raw-asset-ok` to the file.

**Acceptance**:

```powershell
ntl-gui.exe --deploy --chapter chapter1 --game <game root> --no-launch --force
# the log must contain: [PASS] (g) UI enhancement: settings menu/panel patches landed in the artifact — all 7 markers hit
ntl-gui.exe --deploy-all --game <game root> --no-launch --force     # 6/6 succeed
ntl-gui.exe --dump gml_Object_obj_darkcontroller_Draw_0 --chapter chapter1 | Out-File -Encoding utf8 dump.txt
```

The dump should show `ntl_cfg_row(` (one per row), `_ntl_cfg_off`, `ntl_cfg_scrollbar_draw`, `ntl_modmenu_page_draw`;
then check in the real game: the font size matches the official one, the box height matches the vanilla one, and when the cursor is pushed to item 8 the whole column shifts up and `Back` comes into view.

### 12. Cross-platform

The target framework of the builder / editor / Studio code is `net9.0` (`-windows` only for the GUI shell); Windows / macOS / Linux share one code base:

| Platform difference | Handling |
| --- | --- |
| Chapter directory suffix | `Platform.ChapterSuffix()` first probes `chapter1_windows\_linux\_unix\_macos`, and only infers from the OS when none of them exists |
| Hard links (cache acceleration / snapshots) | Windows `CreateHardLinkW`, Unix `link()`; across volumes or on filesystems that do not support them it **falls back to copying automatically** |
| Window focus stealing (for screenshots/automation) | Implemented on Windows only; on other platforms it degrades to a no-op (`--focus-test` says so explicitly) |
| Downloads | `curl` when available for resumable downloads, otherwise the built-in HTTP client |
| Self-contained release | `release-pack/make-release.mjs` (the cross-platform packager, called by `make-release.ps1` on Windows and `tools/package-unix.sh` on macOS/Linux; the artifact = a zip containing only the installer); the old `tools/package.ps1` still exists but **deletes and then recreates** the whole release directory, not recommended |

Self-check commands:

```bash
ntl-gui.exe --platform-info      # OS / Arch / Runtime / chapter directory suffix / writability / hard links / curl path
dotnet publish builder/Neutraled.Builder.csproj -c Release -r linux-x64   --self-contained true -o dist/linux
dotnet publish builder/Neutraled.Builder.csproj -c Release -r osx-arm64   --self-contained true -o dist/macos
```

> The UTMT dependency libraries (`UndertaleModLib.dll` etc.) are read from `<game root>/UTMT/` by default, and the `NTL_UTMT_DIR` environment variable can point elsewhere.

### 13. Disk usage and safety quick reference

| Operation | Measured size | Advice |
| --- | --- | --- |
| `--snapshot-auto` (67 mods) | ≈ 2.7 GB | run only when needed; with hard links inside one volume it takes no space |
| `--restore-create` (6 data.win) | ≈ 509 MB | save one before big changes; use `--no-backup` day to day |
| `--restore-apply` | needs the game closed | automatically saves an `auto-<timestamp>` rollback point first |
| `--profile-use` | only rewrites mod.json | idempotent, can be run repeatedly |
| `--snapshot-use` / `--restore-apply` | overwrites the current state | both need `--force` to overwrite a non-empty directory; if unsure, `--snapshot-auto` first |

---

## Profiles (PROFILES)

> **In one line**: store "which mods are on + the settings to carry over when switching (a new profile defaults to `base_mod`)" as a named **profile**, and afterwards one command switches back and forth between several combinations — switching only changes the `enabled` field in each mod's own `mod.json`, and **copies, moves and deletes no mod file**.

For a feature overview see [MANAGE.md](MANAGE.md) §2; this document is the detailed profiles documentation with measured records. Every command goes through the same `ntl-gui.exe`.

> **About the output below**: every code block in this document was **really produced** (the exe was put into a sandbox game root whose path looks like `<demo game root>`, with only demo mods), so the test never touches the real repository.
> On your machine the first line will be your real game root, and everything else is exactly the same. All `[profiles]` lines go to **stdout**; only usage errors go to stderr.

---

### Purpose

Once a mod combination is tuned, switching to a different way of playing next time often means clicking a dozen checkboxes by hand. Profiles turn that into **one snapshot + one command**:

* saving = one `profiles/<id>.json` (enabled set + settings + chapters involved; a new profile's `settings` only has `base_mod` by default, while keys already in an old profile are kept);
* switching = rewriting the `enabled` of each `mods/…/mod.json` one by one, then writing the settings recorded in this profile into `config.json`;
* so mod directories, mod content and data.win are all untouched — switching is **a metadata operation on the order of milliseconds** and does not redeploy.

Measured: one profile switch (2 mods changing state + 2 settings) takes under 0.3 s; **switching to the same profile twice in a row prints "changed 0 mods, 0 settings" the second time** (idempotent, nothing written).

---

### Quick start

```bash
# 1) save "the current state" as a profile (without --from, the current actual enabled state is the starting point)
ntl-gui.exe --profile-new mycombo --name "My combo"

# 2) see which profiles exist and which one is active (the active profile has a * in front)
ntl-gui.exe --profile-list

# 3) switch: rewrite each mod.json's enabled + write the settings this profile recorded
ntl-gui.exe --profile-use mycombo
```

---

### Directory and files

```
<game root>/Neutraled/
  profiles/
    <id>.json            ← the profile itself (one file per profile)
    active.json          ← {"active":"<id>"}: a mirror of the active-profile pointer (for external tools to read)
    <id>.export.json     ← the default target of --profile-export (not the profile itself, adds no profile to the list)
  config.json            ← global config: active_profile / lang / theme / base_mod / auto_chapter …
  (the same config also has a save-area mirror: %LOCALAPPDATA%\DELTARUNE\Neutraled\config.json, see "The two copies of config.json" below)
  mods/<mod>/<author>/<target>/mod.json   ← the truth about the enabled state lives in "enabled" here
```

| File | Role |
| --- | --- |
| `profiles/<id>.json` | One profile: enabled set + settings + chapters |
| `profiles/active.json` | A **mirror** of the active-profile pointer; `active_profile` in `config.json` is the authoritative one (see "The active-profile pointer") |
| `config.json` | The settings recorded in a profile are written here; unknown keys and `_comment` are kept as they are (there is also a save-area mirror, see below) |
| `mods/…/mod.json` | The `enabled` field of each mod; **missing field = enabled** |

### The two copies of config.json (GameMaker file sandbox)

The root artifact (the game's own launcher `data.win`, i.e. the **chapter selector** part) carries GameMaker's **file sandbox**:

* **Writing** a bundle path starting with `program_directory` → actually lands in the **save area** `<game_save_id>Neutraled/config.json`;
* When **reading** a bundle path, if the save area has a file **of the same name** it shadows it (**per file**: the same launch still reads the real bundle for `Neutraled/mods/`, because the save area has no `mods` directory).

Chapter artifacts (`chapterN_windows/data.win`) have no such sandbox and use the one in the game root directly ⇒ **the same config is read differently in the two phases**.
Measured (2026-09-27 probe, log `[PROBE] A/B/C`): in the root phase `program_directory` is clearly the game root, yet reading `Neutraled/config.json` gets the save-area copy;
and the selector reads `lang=en` while inside a chapter it reads `lang=zh`, so the skip toggle only takes effect on one side.

Now both sides converge automatically:

| Who | What it does |
| --- | --- |
| `api/ntl_config_paths.gml` + `api/ntl_config_load.gml` | **reads both** (the game-root copy overrides), then **mirrors** the game-root copy back into the save area |
| `api/ntl_config_set_lang.gml` | **writes both** when the language is switched in the panel |
| `builder/ConfigFile.cs` (CLI/GUI) | best-effort mirror to the save area on every `Save` (`Paths.SaveMirrorConfigPath`) |

⇒ You may edit **either** copy by hand and the next start synchronizes them; in the log look for `[cfg] config source: …`, `parsed field[1/2 <path>]`, `mirrored game-root config.json to the save area: …`.

### Profile JSON fields

A profile looks like this (the measured `docsdemo.json` export):

```json
{
  "id": "docsdemo",
  "name": "Docs demo profile",
  "description": "MANAGE.md example: save the current enabled state as a profile",
  "created": "2026-09-26T12:32:00",
  "updated": "2026-09-26T12:32:33",
  "enabled": [
    "demoa.docs",
    "demob.docs"
  ],
  "settings": {
    "lang": "zh",
    "theme": "dark",
    "auto_chapter": 4
  },
  "chapters": [
    "root",
    "chapter1"
  ],
  "mods_root": "mods",
  "note": ""
}
```

> The `settings` in the example contains `lang` / `theme` / `auto_chapter`; that is an **old profile**; a new profile by default only writes `base_mod` automatically (see the table below and further on).

| Field | Meaning |
| --- | --- |
| `id` | Profile id (= file name without `.json`); may only contain letters/digits (Chinese included) / `_ - . @ +`, at most 128 characters, and must not contain `..` or a path separator |
| `name` / `description` / `note` | Display name / description / note (display only, does not take part in behavior) |
| `created` / `updated` | Local time `yyyy-MM-ddTHH:mm:ss`; `updated` is refreshed automatically on save |
| `enabled` | List of enabled mod ids (**mods not in this list are disabled**) |
| `settings` | Key-values to write into `config.json` on apply; **a new profile by default only auto-captures `base_mod`**, while keys the profile already recorded (such as an old profile's `lang`/`theme`/`auto_chapter`) are kept |
| `chapters` | Derived from the chapters of the enabled mods (`root` first), used only for display and restore-point reference |
| `mods_root` | The mods root, `mods` by default; only relative paths under `Neutraled` are accepted |

Built-in automatically collected setting keys (`Profiles.cs:82-92`, in write order): only `base_mod`.
* `lang` / `theme` are **optional overrides**: kept if the profile already recorded them, no longer auto-captured for new profiles (so switching a profile does not incidentally change the UI language/theme);
* `cache_max_mb` is a machine-specific setting and is not part of a profile;
* old keys such as `auto_skip_selector` / `skip_legend` are deprecated, mapped by `ConfigSchema` to `auto_skip` / `skip_intro`, and no longer collected;
**Deliberately excludes `active_profile`** — it is the pointer to "which profile is in use" and belongs to no profile's content.

---

### Command overview

| Command | Effect | Measured exit code |
| --- | --- | --- |
| `--profile-list` | list all profiles + the active one (`*` marker) | 0 |
| `--profile-show [id]` | show one profile's details; omitting the id = the active profile | 0 (also 0 when not found) |
| `--profile-new <id> [--name display-name] [--from existing-profile-id] [--desc description]` | create; `--from` = base on a profile, otherwise generate from the current actual state | **always 0** (invalid id / duplicate name also 0) |
| `--profile-use <id>` | apply (rewrite `enabled` + write settings + make it active) | 0; profile missing **2** |
| `--profile-copy <source id> <target id> [--name display-name]` | copy | 0; source missing/target exists **1** |
| `--profile-rename <old id> <new id>` | rename (= change the file name; an active profile is updated too) | 0; failure **1** |
| `--profile-delete <id> [--force]` | delete the profile file (**mod files untouched**; the active/default profile needs `--force`) | 0; refused/missing **1** |
| `--profile-export <id> [--out file]` | export as self-contained JSON | 0; profile not found **2** |
| `--profile-import <file> [--force]` | import (a duplicate name needs `--force`) | 0; duplicate name without `--force` / invalid content **2** |

**Positional arguments must be written before the options** (the parser stops collecting positional arguments at the next `--`): `--profile-use story --force` ✅, `--profile-use --force story` ❌.

---

### Measured output

> The output below was produced on 2026-09-26 (the old version collected 8 setting keys). Since 2026-11 a new profile only collects `base_mod` by default; keys such as `lang` / `theme` / `auto_chapter` already recorded in an old profile are still applied as before — so the number of entries on the "settings" line can differ per profile.

#### 1. Listing: `--profile-list`

```bash
ntl-gui.exe --profile-list
```

```
Game root: <demo game root>
[profiles] Profile directory: <demo game root>\Neutraled\profiles
[profiles]   docsdemo  Docs demo profile  enabled 2 mods  updated 2026-09-26T12:32:33
[profiles] * ghostdemo  Hand-written imported profile  enabled 2 mods  updated 2026-09-26T12:32:34
[profiles] 2 profiles in total (active: ghostdemo)
```

One line per profile, columns = `marker  id  display name  N mods enabled  update time`; `*` = the currently active profile. When the directory has no profile at all:

```
[profiles] no profiles yet (create one with --profile-new <id>)
```

> Older versions (≤2026-10) mistakenly wrote a non-existent switch name here; both the current source and the sample output now say `--profile-new` (`builder/Profiles.cs:756`).

#### 2. Showing details: `--profile-show [id]`

```bash
ntl-gui.exe --profile-show
```

```
Game root: <demo game root>
[profiles] id: ghostdemo
[profiles] name: Hand-written imported profile
[profiles] description: demo import + hint for a missing mod
[profiles] created: 2026-09-26T12:32:34  updated: 2026-09-26T12:32:34
[profiles] chapters: chapter1
[profiles] mods root: mods
[profiles] enabled mods: 2
[profiles]   - demoa.docs
[profiles]   - nosuch.mod
[profiles] settings: 2
[profiles]   - debug_live = 1
[profiles]   - lang = "zh"
```

Setting entries are sorted by **key name**, and the value is the raw JSON fragment from `config.json` (strings quoted).
Omitting the id shows the **active profile**; when the active-profile pointer points at a profile that does not exist, this prints `profile not found: vanished` while **the exit code is still 0**.

#### 3. Creating: `--profile-new`

```bash
ntl-gui.exe --profile-new docsdemo --name "Docs demo profile" --desc "MANAGE.md example: save the current enabled state as a profile"
```

```
[profiles] created docsdemo (2 mods enabled)
[profiles] created docsdemo
```

Two lines: the first comes from the module, the second from the CLI wrapper. `--from` names the source profile (its enabled set and settings are copied); when the source profile is not found it **degrades** to generating from the current actual state:

```
[profiles] source profile nosuch not found, building from the current actual state instead
```

When the id already exists it does not overwrite, yet still prints "created" with exit code 0:

```bash
ntl-gui.exe --profile-new docsdemo
```

```
[profiles] a profile with the same name already exists, not overwritten: docsdemo
[profiles] created docsdemo
```

> `--desc` works in practice but **is not listed in the usage line**: `usage: --profile-new <id> [--name display-name] [--from existing-profile-id]` (that line is written to **stderr**).
> `--profile-new` with no arguments: stdout only has `Game root: …`, stderr is the usage line above, exit code **2**.

#### 4. Copying and renaming: `--profile-copy` / `--profile-rename`

```bash
ntl-gui.exe --profile-copy docsdemo dcopy --name "the copied profile"
ntl-gui.exe --profile-rename dcopy drenamed
```

```
[profiles] copied docsdemo → dcopy
[profiles] renamed dcopy → drenamed
```

When the target already exists it does not overwrite (exit code **1**):

```
[profiles] target already exists, not overwritten: docsdemo
```

Renaming = changing the file name. The implementation is **write the new file successfully first, then delete the old one**, so a failure halfway leaves at most one extra profile and never loses data; if the profile being renamed is the active one, the pointer switches to the new id along with it.

#### 5. Applying (switching): `--profile-use`

```bash
ntl-gui.exe --profile-use docsdemo
```

```
[profiles] demoa.docs: enabled
[profiles] demod.docs: disabled
[profiles] wrote 2 settings
[profiles] applied docsdemo: changed 2 mods, 2 settings
[profiles] applied docsdemo (changed 2 mods)
```

* Every `enabled / disabled` line is one read-modify-write of `mod.json`, **touching only the `enabled` key**, with every other field (including unknown ones) kept as it is.
* **Mods not listed by this profile are disabled** (that is how `demod.docs` got turned off above).
* Ids that are in the profile but cannot be found under `mods/` only produce a warning and do not abort:

```
[profiles] ignored: mod nosuch.mod not found
[profiles] applied ghostdemo: changed 1 mod, 1 setting
```

* **Idempotent**: applying the same profile again right afterwards:

```bash
ntl-gui.exe --profile-use docsdemo
```

```
[profiles] applied docsdemo: changed 0 mods, 0 settings
```

Mods and setting keys whose values already agree are **never written to disk** (not even the timestamp of `config.json` changes), so repeated runs are safe and it is also a good fit for startup scripts.
When the profile does not exist it prints `[profiles] profile nosuch not found` and the exit code is **2**.

#### 6. Delete: `--profile-delete`

```bash
ntl-gui.exe --profile-delete docsalt          # normal profile, delete directly
ntl-gui.exe --profile-delete docsdemo         # current active profile → refused
ntl-gui.exe --profile-delete docsdemo --force # add --force
```

```
[profiles] deleted profile docsalt (mod files untouched)
[profiles] docsdemo is the active profile; use --force to delete
[profiles] no profiles left; active pointer cleared
[profiles] deleted profile docsdemo (mod files untouched)
```

* Only `profiles/<id>.json` is deleted; **mod files are never deleted** (the log states this as well).
* Two kinds of profiles require `--force`: `default` (`[profiles] default is the default profile; use --force to delete`) and the **currently active profile**.
* If the deleted profile was the active one: if others remain it switches automatically to the first in the list (`[profiles] active profile switched to <id>`); if none are left the pointer is cleared.
* When refused or when the profile does not exist the exit code is **1** (not 2 — inconsistent with the export/import convention, see "Known limitations").

#### 7. Export and import: `--profile-export` / `--profile-import`

```bash
ntl-gui.exe --profile-export docsdemo
```

```
[profiles] exported docsdemo → <demo game root>\Neutraled\profiles\docsdemo.export.json
```

Without `--out` it lands in `profiles/<id>.export.json`; `--out` may be any path:

```bash
ntl-gui.exe --profile-export docsdemo --out "<demo dir>\docsdemo-backup.json"
```

```
[profiles] exported docsdemo → <demo dir>\docsdemo-backup.json
```

The export file is **self-contained** (it carries a schema version, so the format can be upgraded later):

```json
{
  "schema": 1,
  "kind": "neutraled.profile",
  "api": "1.0.0",
  "exported": "2026-09-26T12:32:05",
  "profile": { "id": "docsdemo", "name": "Docs Demo Profile", "enabled": [ "demoa.docs", "demob.docs" ], "settings": { "lang": "zh" } }
}
```

Import:

```bash
ntl-gui.exe --profile-import "<…>\docsdemo.export.json"
```

```
[profiles] imported docsdemo (enabled 2 mods)
[profiles] imported 1 entry
```

* It accepts **an export file wrapped in `profile`**, and also **a bare profile object** (hand-write a `.json` and import it directly).
* If a profile with the same name already exists it refuses and exits **2**: `[profiles] docsdemo already exists (add --force to overwrite)`; with `--force` the overwrite succeeds.
* On invalid content: `[profiles] import failed: …` / `[profiles] import failed: no profile in content`, exit code 2.

---

### Key design

#### The enabled state has exactly one source of truth

A profile **does not store** "which mod.json files I changed"; instead it treats the enabled state as the current value of `enabled` inside `mods/…/mod.json` (**missing field = enabled**, `Mods.cs:94`). Therefore:

* The GUI checkboxes, profile switching and hand edits to `mod.json` all change the same place, and never overwrite each other into two copies of the truth;
* `--profile-new` without `--from` captures the **currently effective enabled state** (equivalent to "save the present state as a profile"), not an empty profile invented from nothing.

> ⚠ **Mod ids become lowercase**: the mod in `mods/DemoA/docs/chapter1/` has the id `demoa.docs` (generated from `name` + the author directory name, then normalized).
> The `enabled` list in a profile records exactly this runtime id, so copy the lowercase form when hand-writing a profile.

#### The active-profile pointer (two places, one authoritative and one mirror)

| Location | Role |
| --- | --- |
| `config.json: active_profile` | **Authoritative**. `--profile-use` writes it |
| `profiles/active.json` | **Mirror** (`{"active":"<id>"}`), for external tools/scripts to read |

The read order is `config.json: active_profile` → `profiles/active.json: active` → `default`. Therefore:

* An external tool that only writes `active.json` still takes effect (measured: after deleting the `active_profile` key from `config.json`, `--profile-list` still reports `active: ghostdemo` and `--profile-show` shows it directly, marked with `*`);
* Conversely, the pointer in `config.json` **may dangle** (point at a deleted profile) — measured, `--profile-list` still lists every profile and only reports `active: vanished`, while `--profile-show` prints `profile vanished not found`, and **neither crashes**.

#### The message language follows `lang` in `config.json`

`--profile-use` writes the profile's `settings.lang` into `config.json`, and the CLI message language in turn reads `config.json` (`--lang` can override it temporarily) — so **after switching to a profile with `lang=en`, the output of subsequent commands becomes English**. Measured, two commands in a row:

```
[Profiles] demoa.docs: enabled
[Profiles] demod.docs: disabled
[Profiles] Wrote 2 settings
[Profiles] Applied docsdemo: 2 mods changed, 2 settings changed
[Profile] Applied docsdemo (2 mods changed)

[profiles] 已应用 docsdemo：改动 0 个 mod，0 项设置
```

(The English in the first block is not a missing translation: at that point `lang` in `config.json` was `en`; the second command, run after the same profile wrote `lang: "zh"` back, is Chinese.
Note that **profile names and mod names you chose yourself do not change with it** — that is data, not UI copy.)

#### Safety validation of names and paths

The `id` comes from the command line, `mod.json`, an import file or a Web request, so it is checked once at the entry point (`Profiles.cs:12-48 PathGuard`):

* `IsSafeName`: non-empty, ≤128 characters, not equal to `.`/`..`, contains no `..`, contains no path separators or wildcards, and only allows letters/digits (including non-ASCII letters such as Chinese) plus `_ - . @ +`;
* `Under`: prefix comparison after normalization (case-insensitive on Windows) — **every delete/overwrite has to pass this gate before anything is touched**, so ids such as `../evil` can neither get into a file name nor delete anything outside `profiles/`.

Measured: `--profile-new "café au lait"` succeeds (a non-ASCII id is legal); `--profile-new ../evil` and `--profile-new bad/id2` are rejected.

---

### Known limitations

1. **`--profile-new` always returns 0**. When the id is illegal (`../evil`) or a profile with the same name already exists, the module only prints one line `invalid id: …` / `same-name profile already exists, not overwritten: …`, while the CLI still appends `[profiles] created ../evil` and exits 0 — scripts **cannot use the exit code to tell whether creation really happened**; check for yourself whether `profiles/<id>.json` exists.
2. **`--profile-delete` exits 1 when refused, whereas argument/duplicate-name problems in `--profile-export`/`--profile-import` exit 2**, so the exit-code semantics within the same command family are inconsistent (`0` success, `1` failure, `2` usage/argument problem, `3` refused is the MANAGE.md convention).
3. **`--desc` works but is not in the usage line**; the usage line only lists `--name` and `--from`.
4. **A mod listed in a profile but not found is simply ignored** (one line `[profiles] ignored: mod <id> not found`). Such a profile looks like it "applied successfully" while actually leaving a few mods unchanged — easy to run into after hand-editing a profile or deleting a mod.
5. **Profiles do not record mod versions or contents**: they only handle on/off. To return to a specific version use snapshots ([MANAGE.md](MANAGE.md)); for a whole-game rollback use a restore point ([MANAGE.md](MANAGE.md)).
6. **The captured setting keys are a whitelist**: creating a profile only auto-captures `base_mod`; keys the profile already recorded are kept and keep being tracked; keys other modules add later are not auto-captured unless that profile once recorded them (see `builder/ConfigSchema.cs` for the canonical key table).
7. **The in-game console has no profile command**. `profile` in the console is a **performance readout** (FPS / cache hits / hook count / object count, `api/ntl_console_profile.gml`, `ntl_i18n_init.gml:118`) — it **shares the name but has nothing to do** with the profiles in this document. Switching profiles currently has only two entry points: CLI and GUI/Web.
8. **Not verified**: the profile entry points on the GUI / Web / plugin side (only the CLI was tested); switching profiles **while the game is running** (it edits `mod.json`, effective only on the next deploy; concurrent scenarios were not measured); behaviour on macOS/Linux (measured on Windows 10 locally; path validation and case rules branch by platform in the source).
9. **The semantics of `profiles/active.json` differ from the description in [MANAGE.md](MANAGE.md) §1**: that text says it "only records, does not change behaviour", but measured it **is treated as the active profile** when `active_profile` in `config.json` is missing/empty (fallback read, see "The active-profile pointer").

---

### Related files

| Location | Description |
| --- | --- |
| `builder/Profiles.cs` | profile read/write / apply / import-export (the implementation behind this document) |
| `builder/CliFeatures.cs` | wiring of `--profile-*`, positional argument parsing and exit codes |
| `builder/ConfigFile.cs` | read-modify-write of `config.json` (unknown keys preserved, UTF-8 without BOM) + mirroring into the save area |
| `builder/Paths.cs` | game root detection and the `Neutraled/*` directory constants |
| `docs/MANAGE.md` §2 | profiles overview (quick reference) |
| `docs/MANAGE.md` §3 / §4 | per-mod version snapshots / whole-game restore points |

---

## Snapshots (SNAPSHOTS)

> **In one sentence**: store a **real copy** of **one mod's entire directory** per version (`snapshots/<modId>/<version>/`), after which a single command can switch that mod back to that version in place — for stepping back after an upgrade/experiment.

Profiles cover "which mods are on" (see [MANAGE.md](MANAGE.md)); whole-game rollback uses restore points (see [MANAGE.md](MANAGE.md)); this document only covers **a single mod's versions**.
For a feature overview see [MANAGE.md](MANAGE.md) §3.

> **About the output below**: every code block in this document is **real output from an actual run** (the exe pointed at a temporarily built sandbox game root `…\<demo game root>` with 4 demo mods inside), so the real repository was never touched.
> On your machine the first line is your real game root; the rest of the format is identical. `[snapshot]` lines all go to **stdout**; failure reasons go to **stderr** with a `[error] ` prefix.

---

### Purpose

After a mod is upgraded to a new version, going back is often done by "reinstalling the old package" or "digging through a backup" — the former requires knowing the download URL, the latter easily copies the wrong directory. Snapshots turn this into:

* **Save**: `--snapshot-create <modId>` — copy this mod's whole directory from `mods/` into `Neutraled\snapshots\<modId>\<version>\`;
* **Restore**: `--snapshot-use <modId> <version>` — **overwrite in place** with that copy, removing extra files as well, and **before switching back it automatically saves the current state as well** (a way back).
* **Safety net**: `--snapshot-auto` — save one snapshot of each mod's current version (skip if it already exists); safe to run repeatedly and suitable for a deploy pipeline.

Measured: snapshotting a 4-file mod takes under 0.2 seconds; switching back 4 files plus cleaning 1 extra file likewise takes under 0.2 seconds.

---

### Quick start

```bash
# Save one (version defaults to the version in this mod's mod.json)
ntl-gui.exe --snapshot-create demoa.docs --note "before upgrading to 2.0"

# See which versions this mod has
ntl-gui.exe --snapshot-list demoa.docs

# Switch back (first save the current content as auto-<timestamp>, then overwrite)
ntl-gui.exe --snapshot-use demoa.docs 1.0.0

# Save a safety-net snapshot of every mod's current version (idempotent)
ntl-gui.exe --snapshot-auto
```

---

### Directories and files

```
<game root>/Neutraled/
  snapshots/
    demoa.docs/                       ← one directory per mod (named by mod id)
      1.0.0/                          ← one complete copy per version
        .snapshot.json                ← metadata (not part of the content fingerprint, and not copied)
        mod.json                      ← everything below is a verbatim copy of this mod's directory
        gml/main.gml
        data/notes.txt
        scripts/a.lua
      auto-20260926-123615/           ← the way back saved automatically before switching back
  mods/DemoA/docs/chapter1/           ← live: the copy that actually takes effect
```

> Snapshots are grouped by **mod id** (not by directory name). The id is derived from `mods/<name>/<author>/<target>/` and normalized to lowercase (`DemoA` + `docs` → `demoa.docs`); comparison **ignores case**, so `--snapshot-create DemoA.docs` and `demoa.docs` are equivalent.

### .snapshot.json fields

Every snapshot directory contains one metadata file (actual content):

```json
{
  "modId": "demoa.docs",
  "version": "1.0.0",
  "name": "Demo Mod A",
  "author": "docs",
  "created": "2026-09-26T12:36:18",
  "source": "live",
  "sourceRef": "",
  "files": 4,
  "bytes": 262,
  "sha256": "3b9fe2169f47e50c818eba1fe2acc400b04e0ca9e0b892e89a5c987ce1810489",
  "note": "",
  "action": "auto"
}
```

| Field | Meaning |
| --- | --- |
| `modId` / `version` | owning mod and version number (= directory name) |
| `name` / `author` | taken from the `mod.json` inside the snapshotted directory; falls back to modId / empty if absent |
| `created` | creation time `yyyy-MM-ddTHH:mm:ss` (falls back to the directory creation time when the metadata is missing) |
| `source` | origin: `live` (the one currently installed) \| `dir` (imported directory) \| `zip` (imported archive) \| `gamebanana` |
| `sourceRef` | original path / download URL at import time; empty for `live` |
| `files` / `bytes` | number of content files and bytes (**excluding** `.snapshot.json` itself) |
| `sha256` | **content tree fingerprint** (see "Content fingerprint") |
| `note` | the note written by `--note` |
| `action` | how this snapshot came to be: `create` (manual) \| `auto` (safety net) \| `import` (imported) \| `use` (the one saved automatically before switching back) \| `gamebanana`. **Record only**; restore does not look at it |

> The key names are **camelCase mixed with lowercase** (`modId` / `sourceRef` are camelCase, the rest all lowercase) — these are the key names the api layer and the web frontend read directly, and renaming them would leave the frontend unable to read the values.

---

### Command overview

| Command | Effect | Measured exit code |
| --- | --- | --- |
| `--snapshot-list [modId]` | list all snapshots; with modId, only that mod's | 0 (0 even when there are none) |
| `--snapshot-create <modId> [--version <version>] [--note <note>]` | save the current **live** directory as a snapshot | 0; illegal id / mod not found / illegal version **1** (message on stderr) |
| `--snapshot-use <modId> <version> [--force]` | switch back in place (`--force` = do not save the auto way back first) | 0; snapshot missing **2**; illegal name / out of bounds **1** |
| `--snapshot-import <modId> <directory-or-zip> [--version <version>]` | import a snapshot from a directory or an archive | 0; path missing / extraction failed **1** |
| `--snapshot-delete <modId> <version> [--force]` | delete a snapshot (**mods/ untouched**) | 0; the last remaining one without `--force` **1** |
| `--snapshot-auto` | save a safety-net snapshot of every mod's current version (including disabled ones and all chapters); skip when the same version already exists | 0 |

**Positional arguments must come before options**: the parser collects positional arguments from the main switch onwards and **stops at the first argument starting with `--`**. Measured, with the option placed first:

```bash
ntl-gui.exe --snapshot-create --version 9.9.9 demoa.docs
```

```
[stdout] Game root: <demo game root>
[stderr] Usage: --snapshot-create <modId> [--version <version>] [--note <note>]
[exit code] 2
```

The correct form is `--snapshot-create demoa.docs --version 9.9.9`. The options themselves **may** follow the positional arguments (`--snapshot-use demoa.docs 1.0.0 --force` ✅), because named options are looked up across the whole argv.

---

### Measured output

#### 1. List: `--snapshot-list`

When there is not a single one:

```bash
ntl-gui.exe --snapshot-list
```

```
Game root: <demo game root>
[snapshot] no snapshots yet
```

When there are entries (the first line is a summary, then one line per snapshot):

```
[snapshot] 3 mods, 4 snapshots
[snapshot] demoa.docs @ auto-20260926-123615  2026-09-26T12:36:15  live  4 files  288 B  automatic snapshot before switching back to demoa.docs @ 1.0.0
[snapshot] demoa.docs @ 1.0.0  2026-09-26T12:36:18  live  4 files  262 B  -
[snapshot] democ.docs @ 0.9.0  2026-09-26T12:36:18  live  1 file  90 B  -
[snapshot] demod.docs @ 3.0.0  2026-09-26T12:36:18  live  1 file  95 B  -
```

One line = `modId @ version  time  source  N files  size  note` (an empty note prints `-`).
Sort order: mod id ascending → within one mod **versions newest→oldest** (semantic order, see "How versions are compared") → same version by time newest→oldest.
List only one mod: `--snapshot-list demoa.docs` (when it has snapshots it does **not print the summary line**, just the entries; when it has none it prints `[snapshot] mod demob.docs has no snapshots`).

#### 2. Save one: `--snapshot-create`

```bash
ntl-gui.exe --snapshot-create demoa.docs
```

```
[snapshot] saved demoa.docs @ 1.0.0: 4 files, 262 B
[snapshot] created demoa.docs @ 1.0.0
```

The version defaults to the `version` of this mod's `mod.json` (if unreadable it uses the scan result, and finally falls back to `1.0.0`). **An existing same version is never overwritten**; a suffix is appended instead:

```bash
ntl-gui.exe --snapshot-create demoa.docs           # run it again
```

```
[snapshot] demoa.docs @ 1.0.0 already exists, saved as 1.0.0-2
[snapshot] saved demoa.docs @ 1.0.0-2: 4 files, 262 B
[snapshot] created demoa.docs @ 1.0.0-2
```

With an explicit version and note:

```bash
ntl-gui.exe --snapshot-create demoa.docs --version 2.0.0 --note "second version"
```

```
[snapshot] saved demoa.docs @ 2.0.0: 4 files, 262 B
[snapshot] created demoa.docs @ 2.0.0
```

On errors the **message goes to stderr** (stdout only has the `Game root:` line) and the exit code is 1:

```bash
ntl-gui.exe --snapshot-create ../evil
ntl-gui.exe --snapshot-create nosuchmod
ntl-gui.exe --snapshot-create demoa.docs --version bad/ver
```

```
[error] [snapshot] invalid mod id: ../evil
[error] [snapshot] mod directory not found: nosuchmod
[error] [snapshot] invalid snapshot version: bad/ver
```

(`../evil` and `bad/ver` are both stopped by the name safety check: `..` and path separators are not allowed; only letters/digits (including Chinese) plus `_ - . @ +` are.)

#### 3. Switch back: `--snapshot-use`

First scramble the live directory by hand (change one file, delete one file, add an `extra.tmp`), then switch back:

```bash
ntl-gui.exe --snapshot-use demoa.docs 1.0.0
```

```
[snapshot] saved demoa.docs @ auto-20260926-123615: 4 files, 288 B
[snapshot] switched back to demoa.docs @ 1.0.0: restored 4 files, removed 1 extra file
[snapshot] switched back to demoa.docs @ 1.0.0(4 files)
```

* The first line is the **way back**: before switching back, the current state is saved in full as `auto-<yyyyMMdd-HHmmss>` (`--force` skips it).
* The second line is the switch-back itself: `restored N files`, `removed M extra files` (files present in live but absent from the snapshot are deleted, otherwise the restore would not be clean), then empty directories are removed.
* The third line comes from the CLI wrapper.

After switching back the directory is measured to match the snapshot content (`main.gml` back to its original text, `notes.txt` back, `extra.tmp` gone):

```
mod.json  137 B
data\notes.txt  19 B
gml\main.gml  68 B
scripts\a.lua  38 B

// demo mod A's main script
function demo_a_step() {
  return 1;
}
```

When the snapshot does not exist (exit code **2**):

```
[snapshot] snapshot not found: demoa.docs @ 9.9.9
```

> **Fingerprint drift warning**: if the content inside a snapshot directory has been changed in place (editor save, installer overwriting in place, hand edit), the content fingerprint is verified before switching back and a warning is printed — **it only warns, it does not abort**, because the current state is saved as an auto snapshot immediately afterwards, so the user still has a way back. Measured (appending a line to `gml\main.gml` inside the snapshot and then switching back):

```bash
ntl-gui.exe --snapshot-use demoa.docs 1.0.0 --force
```

```
[snapshot] warning: the content of demoa.docs @ 1.0.0 differs from creation time (possibly modified in place); the switch back may not be reliable
[snapshot] switched back to demoa.docs @ 1.0.0: restored 4 files, removed 0 extra files
[snapshot] switched back to demoa.docs @ 1.0.0(4 files)
```

(`--force` = skip the auto way back, so this time there is no auto snapshot as the first line; this is also the exception to the "the way back is still there" statement — with `--force` there is no way back.)

#### 4. Import: `--snapshot-import`

Importing from a **directory** (source = `dir`; the version defaults to `version` in the directory's `mod.json`):

```bash
ntl-gui.exe --snapshot-import demoa.docs "<demo dir>\snapimport"
```

```
[snapshot] saved demoa.docs @ 1.5.0: 2 files, 151 B
[snapshot] imported demoa.docs @ 1.5.0
```

Importing from an **archive** (zip / 7z / rar, via SharpCompress; source = `zip`):

```bash
ntl-gui.exe --snapshot-import demoa.docs "<demo dir>\DemoA-1.6.0.zip"
```

```
[snapshot] saved demoa.docs @ DemoA-1.6.0: 2 files, 151 B
[snapshot] imported demoa.docs @ DemoA-1.6.0
```

The archive above **deliberately has no `version`**, so the version fell through the fallback order to the **archive file name** `DemoA-1.6.0`. The full fallback order:

| Input | Version order |
| --- | --- |
| directory | `version` in the directory's `mod.json` → directory name |
| archive | `version` in the extracted `mod.json` → archive file name (without extension) → `1.0.0` |

An archive is first extracted into the system temp directory (`%TEMP%\ntl-snap-<8 random characters>`, not inside the game directory) and deleted right after copying; if the archive wraps everything in a same-named folder, it automatically descends to the real content root (the measured archive had exactly the structure `DemoA-1.6.0/…`).
Every path inside the archive is checked for escapes; a hit prints `[snapshot] archive contains an out-of-bounds path, rejected: {key}` and the whole import fails (zip-slip protection); paths containing `:` are rejected as well. Measured (a zip containing `../evil.txt` was built on purpose):

```bash
ntl-gui.exe --snapshot-import demoa.docs "…\evil.zip"
```

```
[stdout] Game root: <demo game root>
[stdout] [snapshot] archive contains an out-of-bounds path, rejected: ../evil.txt
[stderr] [error] [snapshot] extraction failed: <demo dir>\evil.zip
[exit code] 1
```

Note that here the **first of the two lines goes to stdout** (the rejection reason is printed directly by the tool) and the line after it goes to **stderr** (exceptions uniformly get an `[error]` prefix).

The list after importing (the `source` column shows where each snapshot came from):

```
[snapshot] demoa.docs @ DemoA-1.6.0  2026-09-26T12:35:43  zip  2 files  151 B  -
[snapshot] demoa.docs @ 2.0.0  2026-09-26T12:35:38  live  4 files  262 B  second version
[snapshot] demoa.docs @ 1.5.0  2026-09-26T12:35:42  dir  2 files  151 B  -
[snapshot] demoa.docs @ 1.0.0-2  2026-09-26T12:35:37  live  4 files  262 B  -
[snapshot] demoa.docs @ 1.0.0  2026-09-26T12:35:36  live  4 files  262 B  -
```

#### 5. Delete: `--snapshot-delete`

```bash
ntl-gui.exe --snapshot-delete demoa.docs 2.0.0
```

```
[snapshot] deleted demoa.docs @ 2.0.0
```

**When only the last one remains** it blocks (exit code 1):

```bash
ntl-gui.exe --snapshot-delete demob.docs 2.1.0
ntl-gui.exe --snapshot-delete demob.docs 2.1.0 --force
```

```
[snapshot] demob.docs @ 2.1.0 is the last snapshot of this mod; add --force to delete
[snapshot] deleted demob.docs @ 2.1.0
```

Only `snapshots/<modId>/<version>/` is deleted; **files under mods/ are never touched**; once no snapshot is left for that mod, the now-empty `snapshots/<modId>/` directory is cleaned up as well (so listing again shows `mod demob.docs has no snapshots`).

#### 6. Safety net: `--snapshot-auto`

```bash
ntl-gui.exe --snapshot-auto
```

```
[snapshot] saved demoa.docs @ 1.0.0: 4 files, 262 B
[snapshot] saved demob.docs @ 2.1.0: 2 files, 111 B
[snapshot] saved democ.docs @ 0.9.0: 1 file, 90 B
[snapshot] saved demod.docs @ 3.0.0: 1 file, 95 B
[snapshot] baseline snapshots created for 4 mods
```

Note that `democ.docs` is **disabled** in the profile and is still snapshotted (the scan includes disabled mods and all chapters). **Idempotent** — run it once more right away:

```
[snapshot] demoa.docs @ 1.0.0 already exists, skipped
[snapshot] demob.docs @ 2.1.0 already exists, skipped
[snapshot] democ.docs @ 0.9.0 already exists, skipped
[snapshot] demod.docs @ 3.0.0 already exists, skipped
[snapshot] baseline snapshots created for 0 mods
```

So it can safely go into a deploy script (for example, run it once before `--deploy-all`).

---

### Key design

#### Real copies, never hard links (important)

Both creating a snapshot and switching back **use `File.Copy` in both directions**; we deliberately do not save that disk space. The reason is one mistake that was made once:

> An early version created snapshots through `Platform.LinkOrCopy` (hard links to save disk), so the snapshot and `mods/<id>` shared one and the same data (the same inode).
> So "changing the live `gml\main.gml` in place" (editor saves, installers unpacking over files, the many `File.Copy(..., true)` calls in the repo are all truncate-in-place writes)
> **changed the copy inside the snapshot as well**, and `--snapshot-use` restored the already-modified content — the snapshot was stored for nothing.

Measured evidence (`fsutil hardlink list`; listing only itself = no other hard links):

```
# live
<demo game root>\Neutraled\mods\DemoA\docs\chapter1\gml\main.gml

# the same-named file inside the snapshot
<demo game root>\Neutraled\snapshots\demoa.docs\1.0.0\gml\main.gml
```

Overwriting during a switch-back is likewise "**delete the target file first, then copy**" (`File.Delete` followed by `File.Copy`), again in order to **break any hard link that might exist** and guarantee that live receives an independent copy.
Scenarios that need hard links (deploy caches and the like) should use `Platform.TryHardLink` directly; do not change the snapshot side back.

#### Content fingerprint (`sha256`)

`TreeHash`: every file in the directory (**skipping `.snapshot.json` itself**) is turned into one line `relative path\tlength\tper-file SHA256`, the lines are sorted by ordinal, joined with `\n` and then hashed as a whole with SHA256 → lowercase hexadecimal.

* Paths are normalized to `/` and sorted ⇒ **identical content yields the same string on any machine**;
* A file that cannot be read (locked / no permission) does not fail the whole thing; that line is filled with `err:<exception type name>`, which still distinguishes "this one differs from the others";
* The fingerprint is used for the **drift check before switching back** (see above); when `files <= 0` in the metadata, the listing counts the directory content on the spot as a fallback.

#### Switching back is "fill/overwrite + delete extras + clean empty directories"

For every file in the snapshot: create the directory → if the target exists, delete it first → `File.Copy`; then walk live and **delete the files the snapshot does not have**; finally delete empty directories bottom-up (only below this mod's directory).
The result of a switch-back is therefore an exact copy of the snapshot content: no leftover files from the old version and no empty directories either.
A failed delete (file locked) only prints `[snapshot] delete failed: {path} ({reason})` and continues; the return value is the **number of files actually restored**.

#### How versions are compared

Split at `. - _` and compare segment by segment: if both sides are numeric, compare numerically (`1.10 > 1.9`), otherwise compare ordinal strings (case-insensitive); if the prefix is completely identical, **the one with more segments counts as newer**.
When a number exceeds the 64-bit range it falls back to string comparison. This rule determines the ordering in the listing and also "which version is newer".

#### Built-in safety validation

| Location | Check |
| --- | --- |
| `modId` / version | `PathGuard.IsSafeName`: non-empty, ≤128 characters, not equal to `.`/`..`, contains no `..`, contains no path separators/wildcards/control characters |
| write/delete target | `PathGuard.Under`: after normalization it must be located under `snapshots/` (write, delete) or `mods/` (switch back) |
| archive entries | per-entry escape validation (zip-slip) + reject paths containing `:` |
| index/version conflict | same version already exists → automatically `-2` / `-3` … (only when all `-999` are taken does it report `all version numbers are taken; cannot allocate`), **never overwrites** |

#### It still works when the metadata is broken

When `.snapshot.json` is missing or corrupt the listing **does not disappear entirely**: it recomputes from the actual directory content and prints one warning line. Measured (corrupting one metadata file, deleting another, then listing):

```bash
ntl-gui.exe --snapshot-list
```

```
Game root: <demo game root>
[snapshot] metadata corrupt, falling back to directory contents: …\snapshots\democ.docs\0.9.0\.snapshot.json (Expected depth to be zero at the end of the JSON payload. There is an open JSON object or array that should be closed. Path: $.version | LineNumber: 0 | BytePositionInLine: 36.)
[snapshot] metadata file missing, falling back to directory contents: …\snapshots\demod.docs\3.0.0
[snapshot] 3 mods, 4 snapshots
[snapshot] demoa.docs @ auto-20260926-123615  2026-09-26T12:36:15  live  4 files  288 B  automatic snapshot before switching back to demoa.docs @ 1.0.0
[snapshot] demoa.docs @ 1.0.0  2026-09-26T12:36:18  live  4 files  262 B  -
[snapshot] democ.docs @ 0.9.0  2026-09-26T12:36:18  live  1 file  90 B  -
[snapshot] demod.docs @ 3.0.0  2026-09-26T12:36:18  live  1 file  95 B  -
```

After the two warnings the entries are listed as usual (`democ.docs` and `demod.docs` are both there), and the exit code is still 0.

A fallback entry records `source` as `live`, `action` as `create`, and takes the time from the directory creation time — as long as it can be listed, it can be switched back to as usual.

---

### Known limitations

1. **No `--snapshot-show`**. `Snapshots.PrintShow` (prints mod/version/name/author/time/source/files/fingerprint/note/path line by line) is **not wired** into the CLI, so for `sha256` you can only read `snapshots/<modId>/<version>/.snapshot.json` yourself, or wait until it is wired up.
2. **A snapshot is a real whole-directory copy, so it takes 1:1 disk space**. Storing N versions of the same mod means N complete copies of the data (**not using hard links** is deliberate; for the reason see above).
   [MANAGE.md](MANAGE.md) §3's “67 mods, about 2.7 GB” was its measurement at the time; in the local sandbox 4 mods / 4 snapshots came to only a few hundred bytes.
   Before keeping multiple copies of a big mod (real mods are routinely tens of MB), think about disk space first.
3. **Copying big directories is slow and shows no progress**: `--snapshot-create` prints only two lines, start and end, so a mod with tens of thousands of files runs silently for a while.
4. **Sorting non-numeric version numbers looks odd**: versions sort by “split into segments, compare numerically only when both sides are numbers”, so `DemoA-1.6.0` sorts **before** `2.0.0` (the first segment `DemoA` compares as a string > `2`). For intuitive ordering, use pure dotted numeric versions (`1.0.0` / `2.0.0`).
5. **`--snapshot-use` does not check whether the game is running** (only the restore point `--restore-apply` checks). Switching the mod directory back while the game is running: the running process may still hold handles to files that were deleted; switching back only affects the input of the **next deployment**, it does not hot-change the current process.
6. **Switching back only recognizes the mods directory**: the target directory must be under `Neutraled\mods\` (`[snapshot] refusing to operate on a directory outside mods`), so a mod inside a packaged directory (where a `.ntlmod` unpacks) cannot be switched back with snapshots.
7. **Failure messages go to stderr and exit codes are inconsistent**: `create` / `import` / an illegal name are **1** (stderr with a `[error] ` prefix), while `--snapshot-use` not finding a snapshot is **2** (one stdout line `snapshot not found: …`). Scripts have to look at both the exit code and stderr.
8. **`--snapshot-auto` only recognizes the scanned mod list**: directories the scanner skips (not a `root`/`chapterN` leaf, a broken `mod.json`, etc.) never enter the snapshot, and no warning is shown either.
   Also, it deduplicates by “mod id” — multiple chapter directories of the same mod are stored only once (the snapshot is **one** directory of that mod; the other chapters of a multi-chapter mod are not in this snapshot).
9. **Unverified parts**: the snapshot entry points on the Web / plugin side (only the CLI was tested; the GUI has no snapshot entry — C4 P1-13 settled that snapshots are a CLI/automation capability and the GUI keeps only a read-only profile list); 7z/rar archive import (measured runs used only zip; the code goes through the same SharpCompress entry); concurrent read/write of the mod directory by a running game process; macOS/Linux (measured on Windows 10 locally; path comparison branches by platform in the source).

---

### Related files

| Location | Description |
| --- | --- |
| `builder/Snapshots.cs` | Creating / switching back / importing / deleting / fingerprinting snapshots (the implementation behind this document) |
| `builder/CliFeatures.cs` | `--snapshot-*` wiring, positional argument parsing, and exit codes |
| `builder/Platform.cs` | `LinkOrCopy` / `TryHardLink` (snapshots **deliberately do not** use hard links) |
| `builder/Mods.cs` | mod scanning (decides which mods `--snapshot-auto` covers and where version numbers come from) |
| `docs/MANAGE.md` §3 | Snapshot overview (quick reference) |
| `docs/MANAGE.md` §2 / §4 | Profiles / whole-game restore points |

---

## Restore points (RESTORE) and blacklist (BLACKLIST)

> **In one sentence**: a **restore point** stores “each chapter's `data.win` + `config.json` + the list of mods enabled at that moment” as a whole, and a single command rolls the entire game back to that point in time; the **blacklist** is a different matter — it only filters out the entries you do not want while browsing GameBanana.

For an overview see [MANAGE.md](MANAGE.md) §4–§5; for rolling a single mod back to an old version see [MANAGE.md](MANAGE.md); for switching combinations of “which mods are on” see [MANAGE.md](MANAGE.md).

> **About the output below**: the commands and output in this document were **really run**, using the sandbox fake game root `<demo game root>` (it holds 4 demo mods, 1 profile, and 3 placeholder `data.win` files: root 4096 B / chapter1 5120 B / chapter2 6144 B — only to verify the copy, packaging, and verification chain; in the real game these are products of hundreds of MB).
> On your machine the first line will be your real game root; the rest of the format is identical.
> **One exception**: `--restore-apply` **has never actually been run** (it rewrites game files and was not executed in the demo environment for safety); its behavior is described from the source code alone and is explicitly marked — see the “7. Switch back” subsection.

---

### Purpose: when you need it

* You installed an all-in-one mod package (a localization / DOJO / 60fps package that replaces `data.win`), and after one playthrough you want to get back to the “nothing installed” state;
* You hand-edited `data.win` or tried someone else's build, something broke, and you cannot say what was changed;
* You want to remember the game state of “the moment before clearing the game”, so you can return to the same configuration later.

A restore point answers “how does the **whole game** go back”; if you only want to roll one mod back to an old version, [MANAGE.md](MANAGE.md) is faster and saves disk space.

### What a restore point contains

```
<game root>/Neutraled/restore/
  rp-20260926-123841/
    manifest.json          ← manifest: chapters, mod list, config.json snapshot, SHA256 of every file
    data/root/data.win     ← the copy at the game root
    data/chapter1/data.win ← the copy per chapter
    data/chapter2/data.win
```

Measured (the directory after creating a point with data in the sandbox):

```
rp-20260926-123841\manifest.json  1164
rp-20260926-123841\data\root\data.win  4096
rp-20260926-123841\data\chapter1\data.win  5120
rp-20260926-123841\data\chapter2\data.win  6144
rp-20260926-123843\manifest.json  515          ← --no-backup: manifest only, no data/
```

`manifest.json` fields (real content below): `id / name / created / from / profileId / chapters[] / mods[] / bytes / hasData / gameVersion / schema / files[] / config{}`;
each `files[]` item is `chapter / path / sha256 / bytes / linked` (`linked` is a leftover field from the early hard-link scheme; it is now always `false`, see “Key design”).

A `manifest.json` produced by one real creation (the `config` section is a verbatim snapshot of `config.json` at that moment):

```json
{
  "id": "rp-20260926-123841",
  "name": "Demo Restore Point",
  "created": "2026-09-26 12:38:42",
  "from": "live",
  "profileId": "",
  "chapters": [ "root", "chapter1", "chapter2" ],
  "mods": [ "demoa.docs" ],
  "bytes": 15360,
  "hasData": true,
  "gameVersion": "exe-0-639259937947727053",
  "schema": 1,
  "files": [
    { "chapter": "root",     "path": "data/root/data.win",     "sha256": "AD7FACB2586FC6E966C004D7D1D16B024F5805FF7CB47C7A85DABD8B48892CA7", "bytes": 4096, "linked": false },
    { "chapter": "chapter1", "path": "data/chapter1/data.win", "sha256": "A11937F356A9B0BA592C82F5290BAC8016CB33A3F9BC68D3490147C158EBB10D", "bytes": 5120, "linked": false },
    { "chapter": "chapter2", "path": "data/chapter2/data.win", "sha256": "FD9243E1BA57263ED469C3BDBD7ADE6EC5254E7ED924A9F5737FA44749933CC0", "bytes": 6144, "linked": false }
  ],
  "config": {
    "_comment": "minimal config for the sandbox demo",
    "lang": "zh",
    "theme": "dark",
    "auto_chapter": 4,
    "debug_live": 1
  }
}
```

> `gameVersion` reuses the game version fingerprint cached at startup (it reads the **original** `data.win` in `backup`, so it never changes when a deployment rewrites the top-level `data.win`). The sandbox has no `backup`, so the value above is a fallback; in a real installation it is a hash string.

### Quick start

```bash
# 1) Create a restore point now (by default each chapter's data.win is really copied too, which uses disk space)
ntl-gui.exe --restore-create --name "before installing the Chinese patch"

# 2) See which points there are
ntl-gui.exe --restore-list

# 3) Roll back after breaking something (close the game first; without --force it automatically saves "now" as a point as well)
ntl-gui.exe --restore-apply rp-20260926-123841
```

### Command overview

| Command | Function | Measured exit code |
| --- | --- | --- |
| `--restore-list` | List all restore points (new→old) | 0 |
| `--restore-create [--name name] [--from live\|profile] [--profile profileId] [--no-backup]` | Create a restore point; **no positional arguments** | 0 |
| `--restore-apply <id> [--force]` | Switch back (refused while the game is running) | **Not measured**; source contract: 0 success / 1 invalid id / 2 point does not exist or has no data copy / 3 the game is running |
| `--restore-export <id> <output.ntlrestore>` | Export to a single zip package | 0 (**also 0 on failure**, see “Known limitations” 1) |
| `--restore-import <file.ntlrestore> [--force]` | Import a package | 0; package not found / invalid package **1** |
| `--restore-delete <id> [--force]` | Delete a restore point (`--force` = if deletion fails, clear the read-only attributes first and retry) | 0; not found **1** |

**Positional arguments must come before options**: `--restore-apply rp-1 --force` ✅; `--restore-create` has no positional arguments — `--name` / `--from` / `--profile` / `--no-backup` are all named options and may come in any order.

---

### Measured output

#### 1. Listing: `--restore-list`

```bash
ntl-gui.exe --restore-list
```

When there is not a single point:

```
Game root: <demo game root>
[restore] directory: <demo game root>\Neutraled\restore
[restore] no restore points
```

With a few points (sorted by `created`, new→old; one point per line, fixed field names, easy to grep):

```
Game root: <demo game root>
[restore] directory: <demo game root>\Neutraled\restore
[restore] rp-20260926-123843  name=manifest only  created=2026-09-26 12:38:43  from=live  hasData=false  chapters=root,chapter1,chapter2  mods=1  bytes=0
[restore] rp-20260926-123841  name=Demo Restore Point  created=2026-09-26 12:38:42  from=live  hasData=true  chapters=root,chapter1,chapter2  mods=1  bytes=15360
```

`mods` is a **count** (not a list); `hasData=false` means “the point was created with `--no-backup`, so there is no data to switch back to”.

#### 2. Create: `--restore-create`

```bash
ntl-gui.exe --restore-create --name "Demo Restore Point"
```

```
Game root: <demo game root>
[restore]   root → copy
[restore]   chapter1 → copy
[restore]   chapter2 → copy
[restore] data copies created: 3 chapters, 15360 bytes
[restore] created rp-20260926-123841(Demo Restore Point)
```

The id is generated as `rp-yyyyMMdd-HHmmss` (creating repeatedly within the same second appends `-2` / `-3`, **never overwriting** an existing point); without `--name` the name equals the id.

Manifest only (you know the configuration of that moment, but there is no data to switch back to):

```bash
ntl-gui.exe --restore-create --no-backup --name "manifest only"
```

```
Game root: <demo game root>
  [scan] mods manifest hit the disk cache (4)
[restore] manifest only (no data backed up); data.win cannot be restored on switch back
[restore] created rp-20260926-123843(manifest only)
```

#### 3. Recording a profile's enabled set: `--from profile --profile <profile id>`

```bash
ntl-gui.exe --restore-create --from profile --profile docsdemo --name "recorded from profile"
```

```
Game root: <demo game root>
[restore]   root → copy
[restore]   chapter1 → copy
[restore]   chapter2 → copy
[restore] data copies created: 3 chapters, 15360 bytes
[restore] created rp-20260926-123949(recorded from profile)
```

Measured comparison of `from` / `profileId` / `mods` across the four invocation forms:

| Command | `from` | `profileId` | `mods` |
| --- | --- | --- | --- |
| `--restore-create` (default) | `live` | `(empty)` | `[demoa.docs]` ← the currently effective enabled state |
| `--restore-create --from profile --profile docsdemo` | `profile` | `docsdemo` | `[demoa.docs, demob.docs]` ← **the enabled set recorded by that profile** |
| `--restore-create --from profile` (without `--profile`) | `profile` | `(empty)` | `[demoa.docs]` ← no profile id, so it degrades to the current effective state |
| `--restore-create --profile ../evil` | `live` | `(empty)` | `[demoa.docs]` ← the illegal id is rejected (`[restore] refused: invalid profile id ../evil`); creation is unaffected |

`from` only recognizes `profile` (case-insensitive); every other value is treated as `live`.

#### 4. Export and import: `--restore-export` / `--restore-import`

```bash
ntl-gui.exe --restore-export rp-20260926-123841 "E:\backup\before-boss.ntlrestore"
```

```
Game root: <demo game root>
[restore] freezing copies (hard links may be rewritten in place) → packing with manifest.json
[restore] packed 4 files → <demo dir>\demo.ntlrestore
[restore] exported → <demo dir>\demo.ntlrestore
```

A `.ntlrestore` is just a zip (Deflate); an entry name = the path relative to the restore point directory:

```
manifest.json  1164  560
data/root/data.win  4096  20
data/chapter1/data.win  5120  21
data/chapter2/data.win  6144  22
```

(In the sandbox the 3 `data.win` files are zero-filled, so they compress down to only 20 bytes; real `data.win` files gain little from compression, and a package with 6 chapters is still in the hundreds-of-MB range.)

Importing:

```bash
ntl-gui.exe --restore-import "E:\backup\before-boss.ntlrestore"
```

If a point with the same name already exists it does **not** overwrite:

```
Game root: <demo game root>
[restore] a restore point with the same name already exists: rp-20260926-123841; use --force to overwrite
[restore] imported rp-20260926-123841
```

With `--force` it overwrites (the old point is first moved aside to `.rp-…old-<timestamp>` as staging, and deleted only after the overwrite succeeds):

```
Game root: <demo game root>
[restore] overwrote restore point rp-20260926-123841
[restore] unpacked 4 files → <demo game root>\Neutraled\restore\rp-20260926-123841
[restore] imported rp-20260926-123841
```

Package does not exist:

```
[restore] restore archive not found: <demo dir>\nosuch.ntlrestore   (exit code 1)
```

On import it first extracts to the temporary directory `restore/.import-<pid>`, validates `manifest.json`, and then moves the whole thing into `restore/<id>/`; an entry path that escapes (zip-slip) prints `[restore] refused: archive entry path escapes <entry>` and the whole import fails.

#### 5. Delete: `--restore-delete`

```bash
ntl-gui.exe --restore-delete rp-20260926-123843
ntl-gui.exe --restore-delete nosuchpoint
```

```
[restore] deleted rp-20260926-123843            (exit code 0)
[restore] restore point nosuchpoint not found               (exit code 1)
```

Deletion only affects that one directory under `Neutraled/restore/`.

#### 6. Hand-copied / hand-extracted restore points: usable without `manifest.json`

A directory copied from someone else, or unpacked by hand, shows up in the list as long as it contains a `data.win` (fallbacks: the chapter name is the name of the directory holding `data.win`, and the time is the directory's modification time):

```
Game root: <demo game root>
[restore] [warning] manifest.json corrupt (brokenrp): Expected depth to be zero at the end of the JSON payload. There is an open JSON object or array that should be closed. Path: $.files[0] | LineNumber: 0 | BytePositionInLine: 30.
[restore] directory: <demo game root>\Neutraled\restore
[restore] brokenrp  name=brokenrp  created=2026-09-26 12:39:09  from=  hasData=false  chapters=  mods=0  bytes=0
[restore] handmade  name=handmade  created=2026-09-26 12:39:09  from=  hasData=true  chapters=root  mods=0  bytes=4096
[restore] rp-20260926-123843  name=manifest only  created=2026-09-26 12:38:43  from=live  hasData=false  chapters=root,chapter1,chapter2  mods=1  bytes=0
[restore] rp-20260926-123841  name=Demo Restore Point  created=2026-09-26 12:38:42  from=live  hasData=true  chapters=root,chapter1,chapter2  mods=1  bytes=15360
```

* `brokenrp` = a corrupt `manifest.json` (a deliberately broken sample for the demo) → one warning line + fallbacks (`from=` empty, `chapters=` empty);
* `handmade` = only `data\root\data.win`, with no `manifest.json` at all → after the fallbacks `hasData=true`, `chapters=root`;
* Neither case **disappears from the list**, and `--restore-export` also writes a replacement `manifest.json` for them (note: this writes a file into your directory).

#### 7. Switch back: `--restore-apply` (⚠ not measured)

`--restore-apply` **has never actually been run** (it rewrites game files and was not executed in the demo environment for safety), so there is no real output to paste here. The following is the source contract (`RestorePoints.cs:176-251`, `CliFeatures.cs:229-238`), and real-machine acceptance is still pending:

1. Illegal id → `[restore] refused: invalid restore point id …`, exit code **1**;
2. The `DELTARUNE` process is running → `[restore] refused: the game is running (DELTARUNE); close the game before restoring`, exit code **3**;
3. The point does not exist / has no data copy → `[restore] restore point not found …` or `… has no data copy (created with --no-backup); cannot restore`, exit code **2**;
4. Without `--force` it first automatically saves an `auto-<timestamp>` restore point: `[restore] automatically backed up the current state before restoring → <id>`;
5. File-by-file switch back (one line per chapter: `[restore]   chapter1 → copy`), done by **writing a temporary file `<target>.ntl-apply` first and then renaming it atomically in the same directory** — never a hard link;
6. Write back the `config.json` snapshot (`[restore] wrote back the config.json snapshot`; with no snapshot, `… no config snapshot; skipping config.json`);
7. Restore the mod enabled state (`[restore] <modId>: enabled` / `…: disabled`; a mod that is not found only prints `ignored: mod <id> not found`);
8. Wrap up with `[restore] applied <id> (N files changed)` + the CLI line `[restore] restored <id> (N files)`, exit code 0.

> Note that `N` in step 8 is not just the number of `data.win` files: **it includes the written-back `config.json` and every `mod.json` that was changed** (in the source, `changed` is accumulated one item at a time).

---

### Blacklist (the real switches are `--block-*`, not `--blacklist-*`)

The blacklist **has nothing to do with restore points**: it only filters entries at GameBanana's search/browse/download entry points (`Blacklist.FilterOut` / `IsBlocked`). It **does not** disable, hide, or delete mods you have already installed locally.

```bash
ntl-gui.exe --block-add 12345 --kind id --note "don't show this again"
ntl-gui.exe --block-add "Boss Rush" --kind name
ntl-gui.exe --block-list
ntl-gui.exe --block-remove 12345
```

Measured:

```
Game root: <demo game root>
[blacklist] file: <demo game root>\Neutraled\blacklist.json
[blacklist] no entries                                                        ← empty table

[blacklist] added 12345
[blacklist] added Boss Rush
[blacklist] already exists 12345                                                     ← duplicate add: not written a second time
[blacklist] added 12345                                                     ← the CLI still reports "added" (exit code 0)
[blacklist] unknown kind: bogus (available: id/name/category)                        ← wrong kind
[blacklist] added x                                                        ← the CLI still reports "added" (exit code 0), but **nothing was actually written**

[blacklist] 2 entries                                                         ← the bogus entry above did not go in
[blacklist] kind=id  value=12345  note=don't show this again  added=2026-09-26 12:39:18
[blacklist] kind=name  value=Boss Rush  note=hide anything with this in the name  added=2026-09-26 12:39:19

[blacklist] removed 12345                                                    (exit code 0)
[blacklist] not found: nosuchvalue                                              (exit code 1)
[blacklist] unknown kind: bogus (available: id/name/category)                        (exit code 1)
```

The file written to disk (`Neutraled/blacklist.json`):

```json
{
  "entries": [
    {
      "kind": "name",
      "value": "Boss Rush",
      "note": "hide anything with this in the name",
      "added": "2026-09-26 12:39:19"
    }
  ]
}
```

| kind | Compared against | Rule |
| --- | --- | --- |
| `id` | the numeric id of a GameBanana entry | **exact** comparison (case-sensitive) |
| `name` | entry name | **case-insensitive substring** |
| `category` | entry category (Model) | **case-insensitive substring** |

* When `--kind` is omitted it defaults to `id`;
* An entry value must not be empty, must not exceed 200 characters, and must not contain control characters (otherwise `[blacklist] refused: invalid entry …`);
* A missing or corrupt file is treated as an empty table (`[blacklist] file corrupt, ignored: …`), and it never blocks searching.

---

### Key design

#### The data copy is a **real copy**, not a hard link (a lesson learned the hard way)

Early versions used hard links (`Platform.LinkOrCopy`) to store each chapter's `data.win` in order to save disk space. That failed in measured runs, so it was reverted to real copies (the comments in `RestorePoints.cs:64-75` and `:464-475` record the whole story):

* A hard-link copy **shares the same data** with the `data.win` in the game, and a number of `File.Copy(..., true)` calls in the repository are **in-place truncating** writes — any external in-place write also changes the copy inside the restore point;
* Reproduction: after creating a restore point, corrupt `chapter1_windows\data.win` in place (4096 B `2D69F59F…` → `D349A508…`) → the copy inside the restore point turns into `D349A508…` as well (`fsutil hardlink list` shows three paths sharing the same inode), and the SHA256 recorded in the manifest immediately becomes stale; the subsequent switch back prints only one SHA256 warning yet still exits as "success", with the game file still corrupted;
* The cost is disk: the 6 `data.win` files on this machine total about **530 MB**, and every restore point with data takes that much again. If you only want to "record the configuration without using disk", use `--no-backup` (but such a point cannot be switched back to).

**Switching back** likewise uses no hard links, but overwrites via "temporary file + atomic rename in the same directory": it neither binds the game files and the restore point together again, nor loses the game files when a "delete first, create later" approach fails halfway.

#### Three lines of defense

1. **Path guard** (`PathGuard`): the restore point id, `files[].path` in the manifest, and archive entry names are all normalized first and then prefix-checked (they must be under `restore/` or under that point's directory); `..` and absolute paths are rejected outright;
2. **Game-running check**: before switching back it looks for the `DELTARUNE` process and refuses if one is running (exit code 3) — otherwise it would overwrite files that are currently being read;
3. **SHA256 verification**: before switching back it compares each copy's hash with the one from creation time; a mismatch prints `[restore] [warning] the copy differs from creation time (SHA256 mismatch): <relative path>` — a warning only, no abort (points created by older versions may still be hard links, so at least the user can see something is off before "restore succeeded").

#### The chapter whitelist is hardcoded

The probe order is fixed to `root` + `chapter1`…`chapter5` (`RestorePoints.cs:84`). This game currently has exactly six `data.win` files, so that suffices; but if a `chapter6` ever appears it will be neither backed up nor restored (see "Known limitations" 4).

---

### Known limitations

1. **`--restore-export` also returns 0 on failure**, and it prints a line `[restore] exported → ` with an empty path. Measured (the point does not exist):

   ```
   [restore] restore point nosuchpoint not found
   [restore] exported → 
   (exit code 0)
   ```

   Scripts cannot rely on the exit code to tell whether the export succeeded; check yourself that the target file exists.
2. **When `--restore-import` hits an existing point of the same name and `--force` was not given**, it only prints `a restore point with the same name already exists … use --force to overwrite`, but the CLI still appends `[restore] imported <id>` and exits **0** — in fact **nothing was imported** (what comes back is the copy already on disk). To tell whether an import really happened, look for the `overwrote` / `unpacked` lines.
3. **`--restore-apply` has not really been run** (see "7. Switch back"); it is the only command in this document without real output behind it. Exit codes 1/2/3 and the auto fallback all come from the source, and real-machine acceptance is still pending.
4. **The chapter whitelist only goes up to `chapter5`** (`RestorePoints.cs:84`).
5. **Creating points uses a lot of disk**: a real copy of 6 `data.win` files ≈ 530 MB per point (`--no-backup` can create a "manifest only" point, but such a point cannot be switched back to).
6. **A restore point does not contain the mod files themselves**, nor `profiles/*.json`: only the `config.json` snapshot + the list of enabled ids. Once a mod has been deleted, switching back can only print one line `ignored: mod <id> not found`.
7. **An in-place change of a copy only produces a warning**: when the SHA256 differs it still restores from the existing content — "restored successfully" does not mean "identical to creation time"; read that `[warning]` line carefully.
8. **Hand-copied directories get written to**: `--restore-export` writes a replacement `manifest.json` for restore points that lack one (into that point's directory); `--restore-import` likewise rewrites the imported point's `manifest.json` from what is actually on disk.
9. **The blacklist does not block installed mods**, it only filters at GameBanana's search/browse/download entry points; the `--blacklist-*` switch **does not exist** (the real switches are `--block-list` / `--block-add` / `--block-remove`).
10. **The blacklist's `name` / `category` are substring matches**, so collateral hits are easy: `--block-add Rush --kind name` blocks every entry whose name contains `Rush`.
11. **`--block-add` always exits 0**: when the kind is wrong or the value is illegal it only prints one warning line, and the CLI still reports `[blacklist] added <value>` (nothing was actually written); a duplicate add behaves the same (`already exists …` + `added …`).
12. **Unverified parts**: the Web restore point entry points (the GUI has no restore point entry — C4 P1-13 settled that restore points are a CLI/automation capability); a real-machine reproduction of exit code 3 (game running); concurrent behavior while the game is running; macOS/Linux (measured on Windows 10 locally).

---

### Related files

| Location | Description |
| --- | --- |
| `builder/RestorePoints.cs` | Creating / switching back / exporting / importing / deleting restore points (the implementation behind this document) |
| `builder/Blacklist.cs` | Blacklist entries and GameBanana filtering |
| `builder/CliFeatures.cs` | wiring of `--restore-*` / `--block-*`, positional argument parsing, and exit codes |
| `builder/Paths.cs` | game root detection, `Neutraled/restore` and each chapter's `data.win` paths |
| `builder/ConfigFile.cs` | read-modify-write of `config.json` (restore point snapshot write-back goes through it too) |
| `builder/Cache.cs` | `GameVersion` (the source of `gameVersion` in a restore point) |
| `docs/MANAGE.md` §4–§5 | restore points and blacklist overview (quick reference) |
| `docs/MANAGE.md` §3 / §2 | per-mod version snapshots / profiles |
