# MER UI Localization

MER (the map editor inside `ntl-gui`) ships a Chinese user interface by default and can switch to English
from **View -> Language**. This document explains how that works, what it covers, and where it stops.

## Why the strings are swapped at run time

The editor source is English: commit `5807616` translated the whole UI to English and deleted the Chinese
literals. Restoring Chinese by editing every call site was rejected on purpose:

- the 4,236 strings sit in about 4,900 literals spread over 100 files, and many of them are not UI text at all
  (switch constants, dictionary keys, regexes, file paths, protocol words such as `PASS` / `FAIL` /
  `MAPEDIT-TEST`, `--print-contract` formats);
- rewriting them means keeping a whitelist of "do not translate" cases in every file, which is exactly the kind of
  silent breakage the self-tests are supposed to prevent;
- the self-tests assert on English strings, so a source-level translation would have rewritten 1,162 assertions
  and weakened the tests.

Instead every UI string lives on a control (`Control.Text`, `ToolStripItem.Text`, column headers...). The editor
walks its forms once and replaces those properties with the recorded Chinese text; switching back restores the
English literal from a cache. No call site, no assertion and no protocol string changes.

## The string table

`mapedit/src/ntl-mapedit/MerStrings.cs` holds the table:

```csharp
internal static class MerStrings
{
    public const string TableVersion = "diff-5807616";
    public static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
    {
        ["Undo"] = "撤销",
        ["Map"] = "地图",
        // ...
    };
}
```

- **Source**: a diff between the parent of `5807616` (Chinese) and `5807616` (English). Removed lines supplied the
  Chinese text, added lines the English key; string literals were extracted and unescaped, so the key is exactly
  what the code passes at run time.
- **Size**: 4,236 entries (`MerLang.StringCount`). 38 keys had more than one Chinese candidate; the most frequent
  one was kept (for example `Enabled` maps to `启用`, `Direction` to `方向`).
- **Keys are compared ordinally**; a missing key returns the English text unchanged.
- The table is generated data. Do not hand-edit rows: regenerate it from the same diff, then rerun the `i18n`
  self-test group, which also fails on blank keys or blank translations.

## API

`mapedit/src/ntl-mapedit/MerLang.cs`:

| Member | Purpose |
| --- | --- |
| `Chinese` / `English` / `DefaultLanguage` | `"zh"` / `"en"`; the default is `"zh"` |
| `Init(string? code)` | set the language without touching the settings file |
| `Current` / `IsChinese` / `StringCount` | read state |
| `Normalize(string?)` | `"en"` (any casing) selects English, anything else Chinese |
| `T(string english)` / `T(string english, params object?[] args)` | look up (and format) one string |
| `HasTranslation(string english)` | whether the table covers a key |
| `SetLanguage(string code, bool persist = true)` | switch, localize every open form, optionally save the setting |
| `ApplyAll()` / `ApplyLanguage(Control root)` | walk one control tree |
| `SkipTag` | put it on a `ToolStripItem.Tag` to keep that item verbatim |

## What is translated, and what is not

Translated: `Form`, `GroupBox`, `Label`, `LinkLabel`, `Button`, `CheckBox`, `RadioButton` and `TabPage` text;
`ToolStrip` items (menus, toolbars, status strips, context menus) text and tooltips; `ListView` and
`DataGridView` column headers. `ContextMenuStrip` trees attached to a control are walked as well.

Deliberately skipped: `TextBox`, `ComboBox`, `NumericUpDown`, `TreeView` nodes and `DataGridView` cells. Those
hold user data (room names, object names, script text, vanilla dialogue) and must never be translated by the UI
layer.

## Switching back without losing the English text

Each walked control stores its English source in a `ConditionalWeakTable` (no extra fields on the controls, no
leak when a dialog closes). On restore the cached source is written back. `Resolve` keeps the previous source only
when the current text still equals `T(source)`; if a build changed a literal, the new text becomes the new source
instead of resurrecting a stale one.

## Where the switch lives

- **View -> Language -> 中文 (Chinese) / English (source)**, with a check mark on the active one.
- The setting is stored in the startup settings file as `"language": "zh"` or `"en"` (`StartupSettings.Language`,
  normalized by `NormalizeLanguage`), so the choice survives a restart.
- Both menu items carry `Tag = MerLang.SkipTag`, otherwise switching to English would translate the picker itself
  into "Chinese (Chinese) / English (source)" confusion.
- The window title badge comes from `UpdateTitle`, which applies `T()` to the file-role badge
  (`[游戏文件 · 可保存]` / `[Game file · savable]`).

## Open forms and new dialogs

`Program.StartGui` calls `MerLang.Init(StartupSettings.Load().Language)` once, then hooks `Application.Idle` to
`LocalizeOpenForms()`. That walk is throttled to one pass per 800 ms, returns immediately when Chinese is not
active (English is the source), and covers forms created later: option dialogs, battle editors, pickers, message
boxes. `EditorForm` also applies the language at the end of its constructor so the first paint is already correct.

Owner-drawn text is not touched: the tree in the code workspace, the canvas and the room list draw themselves and
keep their own colours and glyphs.

## Message boxes

The 96 `MessageBox.Show` call sites were replaced by `MerDialog.Show` (12 overloads: with and without an owner),
which translates the body and the caption before showing the box. `MerDialog.cs` itself is the only file that
still calls `MessageBox.Show` (12 forwarding calls) - replacing those again would recurse forever.

## Tests

The `i18n` self-test group (13 assertions) pins:

- the table holds at least 4,000 strings and has no blank key or value;
- well-known strings resolve (`Undo` -> `撤销`, `Map` -> `地图`) and unknown keys come back unchanged;
- `Normalize` only accepts `en`;
- with English active the literals are left alone;
- a `Label` and a `ToolStripMenuItem` are translated, restored to English, and translated again without a restart;
- a `SkipTag` item keeps its text verbatim;
- the default language is Chinese after every round trip.

Current baseline: 1,008 assertions in 22 groups (`--print-contract` sum of group minimums 809), and
`tools/verify-fast.ps1` passes 5/5 with the gate reporting `groups=22 checks=1008`.

## Known limits

- **Dynamically composed status lines stay English.** `Tool: Select (V) | Grid On | Snap Off | Helpers On` and
  `Loaded data.win - 148 rooms / 354 objects - Game file - savable` are built by interpolation; the parts are
  table keys but the whole sentence is not, so the walk cannot match it. Same for
  `room_krisroom - 320x240 - 26 instances - 1 tiles`.
- **The all-caps block headers** `ROOM`, `TARGET LAYER`, `VANILLA ROOM`, `STATS` were already English in the
  original Chinese build - there is no Chinese literal for them in the source, so they are not a regression.
- **`AccessibleName`** (for example `Entity category filter`) is left English; it is read by screen readers and
  automation, not drawn on screen.
- Two-letter words can collide across menus (`File` in the menu bar and `File` in a dialog share one key), which
  is harmless for buttons and headers but would be visible if two different contexts used the same English word
  with different Chinese meanings. The table came from a single commit, so such collisions are not introduced by
  this layer.
- Hand-edited rows will be overwritten the next time the table is regenerated.
