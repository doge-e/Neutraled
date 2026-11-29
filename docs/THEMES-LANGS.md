# Themes and Languages (THEMES & LANGS)

> **This document contains** (in order):
> - [Themes and Languages: changing the palette and the UI language](#themes-and-languages-changing-the-palette-and-the-ui-language) — themes: changing the palette
> - [Neutraled Chinese/English bilingual](#neutraled-chineseenglish-bilingual) — bilingual zh/en and external language packs

## Themes and Languages: changing the palette and the UI language

> In one sentence: this document covers "the console is too harsh / the text is too small, how do I switch to another palette" and "how do I make Neutraled and the in-game interface speak something other than Chinese (including translating a whole new language yourself)".
>
> Themes only change the **palette**, not functionality; languages only change the **text**, not behaviour. The two do not affect each other, and both are recorded in `Neutraled/config.json` (`theme` and `lang`). For the overview see [MANAGE.md](MANAGE.md) §8/§9; for the maintenance rules of the bilingual tables themselves see [THEMES-LANGS.md](THEMES-LANGS.md).

- Themes: `--theme-list` / `--theme-show` / `--theme-use` / `--theme-import`
- Languages: `--lang-list` / `--lang-use` / `--lang-coverage` / `--lang-template`
- Data: `Neutraled/themes/<id>.json` (external themes), `Neutraled/lang/lang_<code>.json` (external language packs), `Neutraled/console-theme.json` (the palette read by the game)

`$exe` in the commands means:

```powershell
$exe = "E:\steam\steamapps\common\DELTARUNE\Neutraled\gui\bin\Release\net9.0-windows\ntl-gui.exe"
```

**Every command of this kind prints two common prefix lines first** (not repeated below). While the output for this document was captured the `lang` in `Neutraled/config.json` was `zh`, which is why the original capture is in Chinese; the `lang` in that file decides the builder's own printing language (measured: setting it to `ru` turns even the builder's output into Russian):

```text
Game root: E:\steam\steamapps\common\DELTARUNE
[lang] loaded 7 external language packs: de, es, fr, ja, ko, ru, zh-tw (15715 translations in total)
```

## I. Themes

A theme is a set of **colour strings** (`#RRGGBB`); every colour in the console is taken from the theme. Four are built in and always available; you can also put your own theme files in.

### 1. Listing the themes

```powershell
& $exe --theme-list
```

```text
===== Themes =====
  * dark                 Dark (default)          built-in
    light                Light                   built-in
    high-contrast        High contrast (accessibility)  built-in
    classic-deltarune    Classic DELTARUNE       built-in
  4 themes in total (built-in 4, external 0)
  Active theme: dark
  External theme directory: E:\steam\steamapps\common\DELTARUNE\Neutraled\themes
```

The `*` at the start of a line marks the active theme. The list itself also honours `--lang`, e.g. `--theme-list --lang en` prints `Themes` / `built-in` / `Active theme: dark`.

### 2. Showing the full definition of a theme

```powershell
& $exe --theme-show dark
```

It prints that theme's JSON directly (2-space indent), **and it is exactly the format you can feed straight back into `--theme-import`**:

```json
{
  "schema": 1,
  "id": "dark",
  "name": "Dark (default)",
  "author": "Neutraled",
  "description": "Neutraled's default dark palette (black background, blue tones, easy on the eyes over long sessions)",
  "colors": {
    "bg": "#101014",
    "panel": "#16161e",
    "fg": "#e6e6e6",
    "dim": "#8a8a96",
    "border": "#2a2a38",
    "accent": "#4fc3f7",
    "highlight": "#ffd54f",
    "selection": "#2f5fd0",
    "ok": "#7ee081",
    "warn": "#ffb74d",
    "error": "#ff6b6b"
  }
}
```

(`builtIn` is not persisted: the built-in flag is computed at runtime, and writing it into a file is ignored.)

⚠️ **A theme that does not exist also returns 0**:

```powershell
& $exe --theme-show nosuchtheme
# [theme] theme not found: nosuchtheme
# → exit code 0 (do not rely on the exit code alone in scripts)
```

### 3. The palettes of the four built-in themes

The order of the colour keys is fixed as `bg, panel, fg, dim, border, accent, highlight, selection, ok, warn, error`:

| Key | Used for | dark (default) | light | high-contrast | classic-deltarune (classic) |
|---|---|---|---|---|---|
| `bg` | panel background | `#101014` | `#f5f5f7` | `#000000` | `#000000` |
| `panel` | content area background | `#16161e` | `#ffffff` | `#000000` | `#101010` |
| `fg` | body text | `#e6e6e6` | `#1c1c22` | `#ffffff` | `#ffffff` |
| `dim` | secondary text | `#8a8a96` | `#6b6b78` | `#c0c0c0` | `#a0a0a0` |
| `border` | separator lines | `#2a2a38` | `#d0d0d8` | `#ffffff` | `#555555` |
| `accent` | titles and emphasis | `#4fc3f7` | `#0b63c5` | `#00e5ff` | `#c0a0ff` |
| `highlight` | `==` highlighted lines | `#ffd54f` | `#e6a700` | `#ffff00` | `#ffff80` |
| `selection` | filtering / selected item | `#2f5fd0` | `#bcd7ff` | `#0050d0` | `#404080` |
| `ok` | input line and success | `#7ee081` | `#2e7d32` | `#00ff00` | `#80ff80` |
| `warn` | `[warning]` | `#ffb74d` | `#b26a00` | `#ffaa00` | `#ffcc44` |
| `error` | `[error]` | `#ff6b6b` | `#c62828` | `#ff0000` | `#ff5555` |

### 4. Importing your own theme

"Use a built-in theme as a template: export a copy → change the colours → import it back" is the least effort route, but **you cannot just redirect it into a file** (a measured pitfall, see below):

```powershell
# ① export (note: the first two lines of the output are the common prefix; the JSON starts at the first {)
& $exe --theme-show dark > dark-dump.txt
# ② in an editor delete the first two lines "Game root: …" and "[lang] …", then save the remaining JSON as UTF-8 (no BOM)
#    then change "id": "dark" to your own id, e.g. "id": "my-theme"
& $exe --theme-import my-theme.json
# [theme] imported: my-theme (my theme)

& $exe --theme-list
# (one extra line)    my-theme             my theme                    external
#   5 themes in total (built-in 4, external 1)

& $exe --theme-use my-theme
```

**Why you have to delete those two lines by hand** (measured): doing it directly

```powershell
& $exe --theme-show dark > my-theme.json
& $exe --theme-import my-theme.json
```

fails:

```text
[theme] import failed: JSON parse error → '0xE6' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 0.
```

Two reasons: ① the first two lines of the file are "Game root: …" and the language-pack loading line, not JSON; ② Windows PowerShell's `>` writes **UTF-16LE** by default, not UTF-8. Once both are dealt with, feeding it back succeeds (measured):

```text
[theme] imported: docs-roundtrip (round-trip test theme)
```

Measured rules for importing:

| Situation | Output | Exit code |
|---|---|---|
| normal import | `[theme] imported: docs-smoke (temporary theme for documentation)` | 0 |
| missing `id` field | `[theme] import failed: missing id field` | 1 |
| invalid id (contains `/`, `..` etc.) | `[theme] invalid theme id: … (only letters, digits, dots, underscores and hyphens are allowed)` | 1 |
| one colour key short | `[theme] import failed: missing required colour keys panel, fg, dim, border, accent, highlight, selection, ok, warn, error` | 1 |
| one extra colour key | `[theme] ignoring unknown colour key: …` (the rest is imported as usual) | 0 |
| a theme with the same name already exists | `[theme] a theme with the same name already exists: docs-smoke (add --force to overwrite)` | 1 |
| same name + `--force` | `[theme] imported: docs-smoke (temporary theme for documentation)` | 0 |
| JSON syntax error / empty file | `[theme] import failed: JSON parse error → …` / `[theme] import failed: the content is empty` | 1 |
| file does not exist | `[error] Could not find file '…'.` (the English is .NET's original text) | 1 |

Importing writes to `Neutraled/themes/<id>.json` (the directory is created automatically if it does not exist).

### 5. External theme files and id rules

- External themes go in `Neutraled/themes/<id>.json`, **one file per theme**.
- A theme placed in that directory by hand **is addressed by its file name** (the `id` field inside the file plays no part in addressing); only when importing with `--theme-import` does the file's `id` field decide what name it is stored under.
- A theme id may only contain letters, digits, dots, underscores and hyphens (≤64 characters); `..`, `/` and `\` are not allowed. A file with an illegal name is skipped with a line `[theme] invalid theme id: …`; a file with broken JSON prints `[theme] file is corrupt, skipped: …` and **does not make the command fail**.
- An external theme with the **same name as a built-in one overrides** that built-in theme (for example, writing your own `dark.json` changes the default dark palette).

### 6. Switching themes: `--theme-use`

```powershell
& $exe --theme-use <theme id>
# [theme] switched to <name>
```

One switch does three things:

1. writes `theme` (plus `theme_font` / `theme_font_size`; an empty font name is written as null) into `Neutraled/config.json`;
2. regenerates `Neutraled/console-theme.json` — the palette file read by the **in-game** console;
3. records the active theme inside the current process.

Exit codes: `0` success, `1` theme not found or not written, `2` invalid id. Measured with an invalid id:

```powershell
& $exe --theme-use ../evil
# [theme] invalid theme id: ../evil (only letters, digits, dots, underscores and hyphens are allowed)
# → exit code 2, no file was written

& $exe --theme-use docs-smoke-nosuch
# [theme] theme not found: docs-smoke-nosuch
# → exit code 1
```

### 7. How the game reads themes: `console-theme.json`

The game side **does not read** `Neutraled/themes/*.json`; it only reads `Neutraled/console-theme.json` (generated by `--theme-use`). So changing themes must go through the builder (command line or web UI) — dropping files into `themes/` by hand is not enough.

The file structure (a real file is 660 bytes and contains all 11 colour keys; only two keys are excerpted below):

```json
{
  "schema": 1,
  "id": "dark",
  "name": "Тёмная (по умолчанию)",
  "colors": { "bg": "#101014", "panel": "#16161e", "…": "…" },
  "colors_bgr": { "bg": 1314832, "panel": 1971734, "…": "…" }
}
```

- `colors` is the `#RRGGBB` form for humans (and the web UI);
- `colors_bgr` is the BGR integer GameMaker uses, converted as `(b << 16) | (g << 8) | r`: taking dark's `bg = #101014` as an example, r=16, g=16, b=20 → `20*65536 + 16*256 + 16 = 1314832`.
- Why BGR: GameMaker's colour constants are BGR integers to begin with, so precomputing them means the GML side never has to parse hexadecimal and therefore cannot fail to parse.
- The game reads `program_directory` first, then `Neutraled/console-theme.json` under `working_directory`, and only recognizes the 11 key names above; other keys are ignored.
- **If it cannot be read, `colors_bgr` is missing, or the JSON is broken**, the built-in default palette is kept (the log says `[warning] console-theme.json is missing colors_bgr, using the default palette` or `[error] failed to parse console-theme.json, using the default palette`). In other words: on a machine where no theme has ever been configured, the pixels are identical to before this work.
- On success the game log writes one line: `Theme loaded: <id> (11 colours)`.

## II. Languages

The interface language has two layers, **and they are not the same thing**:

| Layer | Who uses it | Possible values | How to switch |
|---|---|---|---|
| the builder's own output language | every line the CLI prints | only `zh` / `en` | `--lang zh\|en`, the `NTL_LANG` environment variable, `lang` in `config.json` |
| interface language (in-game included) | console, in-game UI | 6 (see below) | `--lang-use <code>` or the in-game `lang <code>` |

### 1. Which languages exist now

```powershell
& $exe --lang-list
```

```text
===== Language packs =====
  * zh       Chinese                built-in
    en       English                built-in
    de       Deutsch                external (loaded)
    es       Español                external (loaded)
    fr       Français               external (loaded)
    ja       日本語                  external (loaded)
  Current language: zh (decided by --lang / NTL_LANG / config.json's lang)
  6 languages in total (built-in 2, external 4)
  External language pack directory: E:\steam\steamapps\common\DELTARUNE\Neutraled\lang
```

| code | Name | Source | Coverage (measured) |
|---|---|---|---|
| `zh` | Chinese | built-in (table compiled into the builder) | 2704/2704 = 100% |
| `en` | English | built-in | 2704/2704 = 100% |
| `de` | Deutsch | external `lang_de.json` | 2692 keys: 1862 translated = **69.2%**; in-game 524: 431 translated = **82.3%** |
| `es` | Español | external `lang_es.json` | same as above |
| `fr` | Français | external `lang_fr.json` | same as above |
| `ja` | 日本語 | external `lang_ja.json` | same as above |

> Status quo (measured 2026-11-01): the built-in zh/en are 100%; the external de/es/fr/ja sit at **69.2%** coverage (in-game **82.3%**), each missing 830 translations, and `--lang-coverage` exits 1.

> Since 2026-09-26 only **6 languages** ship with the package: `ko` / `ru` / `zh-TW` were removed. Reason: the body text of those three languages (Hangul / Cyrillic / traditional Han characters) **has no glyphs in either the game itself or the Chinese localisation font set**, so it could only be rendered live from a system TTF, and the style does not match the game's pixel font; rather than shipping a style-mismatched supplementary font, those languages are simply not supported. The old language pack files have been moved out (backed up in the development workspace, not shipped); to restore them, just put them back into `Neutraled/lang/` (and add the glyphs again).

### 2. Language pack file format

`Neutraled/lang/lang_<code>.json`:

```json
{
  "schema": 1,
  "code": "ja",
  "name": "日本語",
  "map": {
    "保存": "保存",
    "操作": "操作",
    "透明度": "透明度"
  },
  "hint": {
    "保存": "Save"
  }
}
```

- **The keys of `map` are the Chinese originals** (they are exactly the argument to `L("Chinese original", …)` in the builder, and also the Chinese side of the GML tables); the value is the translation.
- `code` must match the file name: the file name is authoritative. Measured: when the `code` field in a shipped pack disagrees with the file name, one line is printed — `[lang] the code field in <file> is X, which does not match the file name (the file name wins)` — and the file name is used anyway.
- `code` may only contain ASCII letters, digits, `-` and `_`, at most 24 characters, and **dots are not allowed** (which rules out `..` at the root).
- `hint` is the English reference attached when the template is exported; neither the game side nor the coverage check looks at it, it is purely for translators.
- **Empty translations are dropped** (keeping them would make the UI show blanks); **entries where "the translation == the Chinese" are kept** — Japanese/traditional and simplified Chinese share a great many entries verbatim (「警告」「注意」「操作」「位置」「透明度」…), and dropping them would report a fake gap that can never be closed (the traditional-Chinese pack in particular would be killed off wholesale). If something really is untranslated it displays the Chinese original, consistent with the fallback behaviour.
- A broken language pack never crashes anything: if it cannot be read it is skipped with `[lang] language pack is corrupt, skipped: …`, and the other languages carry on as usual.

### 3. The fallback chain (what is displayed when a lookup fails)

Builder side (`L("Chinese original")`):

1. the current language is `en` → look it up in the built-in English table; if not found → **return the Chinese original as-is**;
2. the current language is `zh` → return the Chinese original directly;
3. any other language → look it up in that language's external pack; if not found → **return the Chinese original as-is**.

In game (GML side): a language pack other than `zh`/`en` is **composed** into a new table — take every "symbol key → Chinese" pair of the built-in zh table and look the Chinese up once in the pack's "Chinese → translation" map:

- found → use the translation; not found → **keep the Chinese** (better to display Chinese than to leave a blank);
- so the in-game key set is always identical to zh, and a pack missing a few entries never leaves gaps in the UI;
- `zh` / `en` do not go through this path (they are hard-coded tables and more accurate);
- a successful load writes one line: `Language pack loaded: <code> (<hits>/<total keys> entries with a translation)`.

**How the builder's interface language is chosen** (this also decides which language this command line prints in):

`--lang zh|en` → the `NTL_LANG` environment variable → `lang` in `config.json` → `zh`.

**How the in-game interface language is chosen** (see [THEMES-LANGS.md](THEMES-LANGS.md)): `lang` in `config.json` → `global.lang` → `zh`; when the value is `auto`, zh or en is chosen according to the system locale.

### 4. Commands

#### `--lang-list` — list the languages and append the coverage directly

The last section of `--lang-list` is the full output of `--lang-coverage` described below.

#### `--lang-coverage [language code]` — coverage

```powershell
& $exe --lang-coverage
```

```text
===== Language coverage =====
  total entries: 2704 (current language zh)
  in-game entries: 545 (the zh table in api/)
[lang] zh  total 2704  translated 2704  missing 0  coverage 100.0%
[lang] en  total 2704  translated 2704  missing 0  coverage 100.0%
[lang] de  total 2692  translated 1862  missing 826  coverage 69.2%
[lang] de  in-game total 524  translated 431  missing 93  coverage 82.3%
…(es / fr / ja likewise two lines each, with the same numbers as de)
  languages below 100%: 4
```

- **The exit code is 0 if and only if every language is at 100%**, otherwise 1 — which makes it directly usable in CI.
- Given one language code it counts only that one, e.g. `--lang-coverage ja`; **with a single language the "languages below 100%" line is not printed**.
- An illegal language code (containing `/`, `..` etc.) → `[lang] illegal language code: …`, exit code 1.
- A syntactically valid code with no such pack (e.g. `--lang-coverage zz`) → it is still counted and comes out at 0%: `[lang] zz  total 2692  translated 0  missing 2692  coverage 0.0%`, exit code 1.

#### How "coverage" is calculated (important definitions)

It is split into two columns, counted separately:

| Column | Denominator | Description |
|---|---|---|
| C# side (builder and web UI) | 2704 (built-in zh/en) / **2692** (external languages) | 2692 = the keys that contain Chinese; the 12 pure-ASCII keys (such as `Mod`, `ID`, `OK`) are not counted |
| in game (the zh table in api/) | 545 (built-in zh/en) / **524** (external languages) | 524 = the keys that contain Chinese |

**Why external languages only count keys that contain Chinese**: a language pack's key is the Chinese original, so pure-ASCII entries simply cannot go into a language pack (their key is not Chinese). Counting them as "missing" would pin every external language at 99.x% forever, a fake gap that can never be closed. The built-in `zh`/`en` are compile-time tables, so they are still counted against the full set.

Also: the denominators come from the **compile-time tables** (not from "which packs happened to be loaded in this process"), so the coverage numbers are reproducible regardless of whether or how many packs are installed.

#### `--lang-template <language code> [--out file]` — export a template to translate

```powershell
& $exe --lang-template ja --out E:\tmp\template_ja.json
# [lang] exported a template to translate: E:\tmp\template_ja.json (2704 keys)
# [lang] template exported → E:\tmp\template_ja.json
```

What is exported is indented JSON: every key of `map` is the Chinese original and every value is an empty string, plus a `hint` section holding the English reference (empty where there is no English — **Chinese is never stuffed into hint to fool the translator**). When `--out` is omitted it writes to `Neutraled/lang/template_<code>.json`.

A language code that does not exist can be exported too (handy for building a new language from scratch); `name` is then an empty string:

```powershell
& $exe --lang-template zz --out E:\tmp\template_zz.json
# [lang] exported a template to translate: E:\tmp\template_zz.json (2704 keys)
# file header: { "schema": 1, "code": "zz", "name": "", "map": { … } }
```

#### `--lang-use <language code>` — switch the interface language

```powershell
& $exe --lang-use ja
# [lang] language switched to: ja
```

It writes `lang` into `Neutraled/config.json`, and from then on (game launch included) that language is used. A `--lang zh|en` prefix only affects this command line's printing language and does not change the configuration.

### 5. Adding a new language from scratch (a reproducible flow)

```powershell
# 1) export the template (2704 keys)
& $exe --lang-template xx --out E:\tmp\lang_xx.json
# 2) translate the values of map in the file (do not change a single character of the keys), and change name to the native spelling
# 3) save it as Neutraled\lang\lang_xx.json
# 4) confirm it is recognized (it shows "external (not loaded)" or "external (loaded)")
& $exe --lang-list
# 5) see how much is still missing (exit code 0 = everything at 100%)
& $exe --lang-coverage xx
```

- The file name decides the code: `lang_xx.json` → `xx`; case follows the file name (`lang_ja.json` → `ja` in the list).
- While translating, **leaving a value empty falls back to Chinese**, so the work can be split among different people in batches and a partial pack is usable.
- To make everyone use it, the last step is `--lang-use xx` (which writes `config.json`).
- In game it works the same way: as long as `Neutraled/lang/lang_xx.json` exists, it is loaded automatically at game start or when `lang xx` is run.

### ⚠️ Pitfall log

- `--theme-show <a nonexistent id>` **returns 0** (with just one "theme not found" line), so scripts should look at the output rather than the exit code; only `--theme-use` returns 1 when it cannot find the theme.
- The command-line flags `--install-id` / `--install-url` install mods automatically; `--queue-run` only runs the download queue (see [GB.md](GB.md)). Themes and languages are unaffected.
- **The theme name is frozen in the interface language at the moment `console-theme.json` is generated**: on this machine that file's `name` is currently the Russian `Тёмная (по умолчанию)`, because it was generated earlier while `lang=ru`. Switching back to Chinese later does not rewrite it automatically — run `--theme-use` once more to refresh it.
- When editing `console-theme.json` by hand **it is easy to swap red and blue**: GameMaker's colours are BGR, not CSS's RGB. The symptom of swapping them is that the whole palette leans blue/red. Do not compute it yourself; change the `#RRGGBB` in `themes/*.json` and run `--theme-use` again, and let the builder work out `colors_bgr`.
- `console-theme.json` **missing `colors_bgr` means the whole default palette** (not just default values for the missing keys), so do not write `colors` alone.
- Do not use dots in a language code (it is judged illegal); the case of a language code follows the file name.
- Empty translations in a language pack are dropped, **but a translation identical to the Chinese is legitimate** (many words are written the same way); do not delete shared-form words just "to make the coverage look good".
- Themes and language packs are **external data files**: deleting things from `themes/` or `lang/` only falls back to the built-ins and never breaks the installation.
- **The builder's printing language follows `lang` in `config.json`**: with it set to `ru`, even "Game root", "loaded N external language packs" and "===== Themes =====" turn into Russian (measured). `--lang zh|en` only affects the current invocation.

### Known limitations

- **The success paths of `--theme-use` and `--lang-use` have not been measured yet** (they write `Neutraled/config.json`, and that file was deliberately left untouched during testing). The description above of "writing config.json / regenerating console-theme.json / recording the active theme in the process" comes from the source code, not from measurement; what has been measured are their failure paths (invalid id → 2, not found → 1).
- **The on-screen result of switching themes has not been verified in the game**: only that `console-theme.json` is written correctly, and the game-side reading logic (fall back to the default palette if it cannot be read). There is no screenshot evidence of the final on-screen appearance.
- **The game side and the builder side handle "translation == Chinese" differently**: the GML side drops such entries (falling back to Chinese), while the builder side keeps them (so coverage counts them as translated). What the two display is **exactly the same text** (the value equals the original); the only difference is the coverage accounting. Where [MANAGE.md](MANAGE.md) §9 says "placeholders whose translation equals the Chinese are always dropped", what it actually describes is the game-side behaviour.
- **Coverage only covers two text tables**: the builder's compile-time table (2704 entries) and the zh table of `api/ntl_i18n_init.gml` + `api/ntl_i18n_out.gml` (545 entries). Other hard-coded text in the game, text a mod prints itself, and comments inside injected artifacts are outside the count (see the "intentionally left in Chinese" list in [THEMES-LANGS.md](THEMES-LANGS.md)).
- **Language packs have no version number**: after a new builder release adds entries, an old pack will not remind you that "new entries need translating"; you can only rerun `--lang-coverage` and compare yourself.
- **"external (loaded)" in `--lang-list` is the state of the current process**, and does not mean there is no other pack on disk; to decide whether a language exists, check whether it appears in that line.
- Themes only affect **colours**: although the font name and font size are written into `config.json` (`theme_font` / `theme_font_size`), their actual effect in the game has not been verified yet.
- Theme and language pack paths have not been verified on macOS / Linux; all measurements in this document were done on Windows.

---

## Neutraled Chinese/English bilingual

> Covers **user-visible text produced by Neutraled itself**: the in-game console, command descriptions, the HUD, the chapter selector, error messages,
> builder CLI output, the GUI / Studio interfaces, the Kristal console, and console export files.
> **The vanilla game's text is not touched at all** (chapter names, dialogue, menus and the save interface keep the game's own language).

---

### Where the language comes from (priority)

**In game** (GML side, `api/ntl_i18n_init.gml`):

1. the `"lang"` field of `config.json`: `"zh"` / `"en"` / `"auto"`
2. `auto` → follow the game language (read `global.lang`)
3. default → `zh`

**builder CLI** (C# side, `builder/Lang.cs`):

1. the command line `--lang zh|en`
2. the `NTL_LANG` environment variable
3. `"lang"` in `config.json`
4. default `zh`

```json
{ "lang": "auto" }
```

```bat
:: make only this one command print English
ntl-gui.exe --lang en --info --chapter chapter4
set NTL_LANG=en
```

### Switching in game

In the console (F2):

```
> lang           show the current language
> lang zh        switch to Chinese
> lang en        switch to English
> lang auto      follow the game language
```

The switch **takes effect immediately** (the console title, command descriptions and HUD change at once). In addition `lang get <key>` / `lang set <key> <text>`
can temporarily override a single string (written to `global.ntl_lang_overrides`).

---

### Coverage

| Category | Content |
|---|---|
| **Console** | title, close hint, unrecognized-command hint, help text, headers of files exported by `console save` |
| **Commands** | the **description** and **usage** of every command (`cmd.*.d` / `cmd.*.u`) |
| **Categories** | info / status / actions / debug / automation / mod commands |
| **HUD** | movement hint, interaction hint, console hint, nearby objects, already interacted |
| **Chapter selector** | title, page number, search hint, the `[改]`/`[线]`/`[外]` markers, `[无内容]`, bottom key hints, window title |
| **Action feedback** | chapter jump, map loading, creating/destroying instances, setting variables, screenshots; speed / warp / hp / god / pause / step / dump / watch / crash / freeze |
| **Error messages** | missing script, syntax error, runtime error, exception isolation, plus the Chinese explanation and advice for Lua errors |
| **mod-related** | command registration, export info, dependency satisfied/missing |
| **builder CLI** | `--help`, the progress/result/error output of each command (exception messages also go through the text tables) |
| **GUI / Studio** | buttons, labels, dialogs, status bar (`gui/Localizer.cs`, `studio/Localizer.cs`) |
| **Kristal console** | the 38 strings and command descriptions of `kristal/ntlconsole/lib.lua` |

---

### Not covered (intentionally kept in Chinese)

| Location | Reason |
|---|---|
| `ntl_log(...)` → `dr-api.log` | developer-facing log; the three test suites (`_test/fulltest-*.ps1`) and troubleshooting depend on the Chinese markers in it |
| the artifact code and comments injected into `data.win` | machine output, not interface text |
| the user's own `mods/*` | user content, which the project does not rewrite |
| `_test/*.ps1` | Windows PowerShell 5.1 reads UTF-8 without BOM as ANSI, so the scripts must be ASCII-only |

> Note (2026-11-29, builder English round): builder-side generated reports and scaffold text are now English —
> `LAYER_REPORT.txt` / `CONVERSION.txt` / `KRISTAL-MERGE.txt` / Kristal reports / API docs output / `new-chapter`
> templates / the `mod.json` description. `ContentCheck.Report.Verdict` now uses the English sentinels
> `"pass"` / `"warning"` / `"skipped"` / `"failure"` (`pass` means OK); `report.json` and `DeploySelfCheck.cs`
> compare it by value, so a `report.json` written by an older build reads as `Ok == false` until regenerated.

---

### The text tables (**419 entries**)

| File | Content |
|---|---|
| `api/ntl_i18n_init.gml` | the base table: 170 entries each for zh/en (console/HUD/categories/command descriptions/error messages/chapter selector) |
| `api/ntl_i18n_out.gml` | the eleventh batch of completions: 252 entries each for zh/en, **new strings are only ever added here** |

The two tables have exactly the same key set (script-checked: only-zh / only-en / empty values / mismatched placeholders are all 0).

Where to append: **before** the anchor line at the end of `api/ntl_i18n_out.gml`

```gml
// @@NTL_I18N_OUT_APPEND@@   ← insert before this line:
// ds_map_add(_zh, "键", "中文");
// ds_map_add(_en, "键", "English");
```

| key | Chinese | English |
|---|---|---|
| `console.title` | Neutraled 控制台 | Neutraled Console |
| `console.close` | [F2 关闭] | [F2 close] |
| `cat.info` | 信息 | Info |
| `hud.move` | 方向键/WASD 移动 | Arrows/WASD to move |
| `root.title` | Neutraled — 章节选择 | Neutraled — Chapter Select |
| `root.page` | 第 {1} / {2} 页 | page {1} / {2} |
| `root.keys` | ↑↓ 选择    ←→ 翻页    Enter/Z 进入    F 搜索    Backspace 删字 | ↑↓ select    ←→ page    Enter/Z enter    F search    Backspace delete |
| `out.fail` | [失败] | [Failed] |
| `save.head` | ===== Neutraled 控制台导出 ===== | ===== Neutraled console export ===== |
| `adv.prefix` |         建议: {1} |         advice: {1} |

**Key naming prefixes**: `console.*` `cat.*` `msg.*` `hud.*` `err.*` `adv.*` `cmd.*` `root.*` `save.*` `hook.*` (base table);
`out.*` (generic results: fail / err / warn / tip / note / dev / alias / override / modcmd / script),
`speed.*` `warp.*` `hp.*` `god.*` `pause.*` `resume.*` `step.*` `dump.*` `watch.*` `crash.*` `freeze.*` `st.*` `act.*` `draw.*` `cap.*` (the eleventh batch).

---

### Hard rules

1. **The Chinese strings are character-for-character identical to the hard-coded Chinese from before this work** (the three test suites and the on-device assertions all match on this Chinese), and the English is newly written.
2. Messages are written as **a single template** rather than concatenated fragments: `ntl_console_log(ntl_ts("speed.cur", [string(_cur), string(_orig)]));`
   (zh `"当前 FPS: {1}（原始 {2}）"` / en `"Current FPS: {1} (original {2})"`).
3. The console output's **colouring/filtering prefixes** must be recognized in both languages: `ntl_console_line_pass.gml:7-11` and
   `ntl_console_draw.gml:77/79` match `[错误]/[Error]/[失败]/[Failed]/[警告]/[Warning]/[注意]/[Note]` at the same time.

---

### The Kristal console (`kristal/ntlconsole/lib.lua`)

- The language is decided by the placeholder in the file, `local NTL_LANG = "@@NTL_LANG@@"`;
  `ConsoleLuaBytes()` in `builder/FuseZip.cs` replaces it with the current language (`zh`/`en`) at injection time.
- It is injected in three places: `ntl-console.lua` next to the exe (the hot-reload entry), `src/ntlconsole.lua`, and `<mod>/libraries/ntlconsole/lib.lua`.

---

### Implementation notes

| File | Purpose |
|---|---|
| `api/ntl_i18n_init.gml` | base text table + language detection (`config.json.lang` → `global.lang` → zh) |
| `api/ntl_i18n_out.gml` | the eleventh batch of completions; the only append point `// @@NTL_I18N_OUT_APPEND@@` |
| `api/ntl_t.gml` | `ntl_t(key)` fetches a string (returns the key name itself when not found) |
| `api/ntl_ts.gml` | `ntl_ts(key, [v1, v2, …])` fetches a string and substitutes `{1}{2}…` by index (any number of them) |
| `api/ntl_tf.gml` | `ntl_tf(key, v1, v2, v3)`, the old interface, at most 4 placeholders |
| `api/ntl_lang_set.gml` | the `lang` command (zh/en/auto + `lang set/get` overrides) |
| `api/ntl_get_lang_string.gml` / `ntl_set_lang_string.gml` / `ntl_apply_lang_overrides.gml` | single-string overrides |
| `api/ntl_console_line_pass.gml` / `ntl_console_draw.gml` | filtering and colouring of the dual-language prefixes |
| `builder/Lang.cs` + `builder/LangTable_{Program,Deploy,Mods,Tools,Extra,Features}.cs` | builder CLI bilingual (**1975 entries after de-duplication**: Program 274 / Deploy 250 / Mods 290 / Tools 214 / Extra 452 / Features 504; `L("Chinese original", args…)` looks the Chinese up as the key in the English table and returns the Chinese as-is when it misses) |
| `builder/LintRules3.cs` | the text anti-regression rules of `--lint` (see the next section) |
| `gui/Localizer.cs` (204 entries), `studio/Localizer.cs` (43 entries) | GUI / Studio interfaces (`T("Chinese original")`) |
| `kristal/ntlconsole/lib.lua` | the Kristal console (38 entries + the `@@NTL_LANG@@` placeholder) |

---

### Anti-regression (`ntl-gui.exe --lint`)

The three rules of `builder/LintRules3.cs`:

| Rule | Check |
|---|---|
| 13 hard-coded strings | a Chinese literal appears in user-visible console output (`ntl_console_log/write/warn/err`) → it must go through the text tables |
| 14 missing entries | `ntl_t/ntl_ts/ntl_tf("key")` references a key that does not exist in the table (at runtime it would simply display the key name) |
| 15 empty strings / a string missing on one side / mismatched placeholders | the table itself: an empty translation, only one language present, `{n}` placeholders that do not match across the two sides |

- Statements that deliberately put Chinese and English side by side (such as `"Language: " + _l + "  |  语言: " + _l`) carry the marker `// ntl:i18n-exempt` at the end of the line.
- `ntl_log(...)` developer logs, injected artifacts and generated documents are **outside** rule 13 (they are intentionally kept in Chinese).

**The builder's English tables are generated artifacts (you can only change the source JSON)**: `builder/LangTable_*.cs` is rewritten
in full by a development-time table generator script (not shipped; the sources are its `keys-*.json`: one each for Program/Deploy/Mods/Tools,
Extra = `keys-extra-g1..g6.json` (g5 = the 105 entries for the 2026-10 game update detection, g6 = backfilled historical manual keys), Features = seven `keys-feat-*.json` files).

- Usage: `node gen-tables.mjs --check` (validate only) → `node gen-tables.mjs` (write to disk; the script and the source JSON both live in the development workspace and are not shipped); the script self-checks empty translations, `{0}` placeholder consistency,
  and **the same key having different translations across groups** (`[DUP-DIFF]` ⇒ writing to disk is refused). So to give the same Chinese sentence two different English texts, you must **first split it into two different Chinese keys**
  (e.g. DeploySelfCheck's `已扫描 ` and KristalConvert's `扫描 `).
- **Before rerunning, make sure the source JSON is complete**: historically someone used `_patch-tables.mjs` to add keys directly to the .cs files without backfilling the JSON, and a rerun would **silently delete** those keys
  (measured 2026-10, 7 entries: `builder/Program.cs`'s "[Redo] …input unchanged…" + 6 scan strings in `builder/DeploySelfCheck.cs`; they have meanwhile been backfilled into
  `keys-program.json` and `keys-extra-g6.json`). **Zero-lost-key check**: after a rerun, compare the set of `d["key"]` in `git show HEAD:builder/LangTable_*.cs`
  against the new files; it must be "0 lost / 0 same-key translation changes".
- Language sources (`builder/Lang.cs:83 Init`): `--lang` > `NTL_LANG` > `lang` in `<game root>/Neutraled/config.json` > **guessed from `CultureInfo.CurrentUICulture`**
  (zh ⇒ zh, otherwise en). **A non-Chinese system with no config.json gets English straight away** ⇒ test scripts that assert on Chinese strings must add `--lang zh` explicitly.
- Helper validation scripts (development workspace, not shipped): `_i18n-gml-check.mjs` (key set/placeholder/reference integrity of the GML tables),
  `_i18n-builder\_check-wrap.mjs` (completeness of the builder's `L()` wrapping),
  `_check-gui-keys.mjs` (GUI/Studio entries), `_scan-gml-left2.mjs` (the list of Chinese left in GML).
