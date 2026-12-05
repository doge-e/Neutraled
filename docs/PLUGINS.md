# C# DLL Plugins (PLUGINS)

> **In one sentence:** let you use a C# class library (`.dll`) to step in before or after the builder's deploy / import flows — to gather statistics, modify files, or even **veto** the operation — without changing any of Neutraled's own source code.

This document is the **deep dive** version of the plugin system: manifest fields, permissions, interfaces, hooks, the AssemblyLoadContext load model, the CLI, the SDK, and a troubleshooting table.
If you only want to know "what commands do I type", section 7 of `docs/MANAGE.md` is the short version.

> ⚠ **Read this first (state of this revision)**: the "every plugin is `broken` and never loads" defect
documented in item 1 of "Known limitations" **has been fixed in the source** — `builder/Plugins.cs` builds each
entry as `Broken` and `CheckEntry` switches it back to `Enabled` when the entry assembly exists and `min_builder`
is satisfied (`builder/Plugins.cs:100`, `:189`). The fix has **not been re-measured for this revision**: the
command transcripts below were captured against the older build and are kept verbatim as historical evidence
(see item 1). Verify with `--lang zh --plugin-list` / `--lang zh --plugin-hooks` before relying on the
"loaded" path.

---

## 1. Directory layout

```
<game root>/                                   ← Paths.DetectGameRoot() (builder/Paths.cs:10)
  Neutraled/
    plugins/                                ← plugin root (Paths.cs:47)
      sample-hello/                         ← first-level subdirectory = one plugin (only the first level is recognized)
        plugin.json                         ← manifest (required)
        SampleHello.dll                     ← entry assembly (entry points at it)
        SampleHello.cs                      ← source (optional, handy for editing in place)
        README.md
```

Rules (`List()` in `builder/Plugins.cs`):

| Situation | Result |
|---|---|
| `plugins/<directory>/plugin.json` exists | registered as a plugin (state as in the table below) |
| the directory has **no** `plugin.json` but **has a `.dll`** | registered as `local-only`, **never loaded** (a DLL dropped in by hand) |
| the directory has neither a manifest nor a DLL | skipped entirely, no noise |
| deeper subdirectories | not scanned — a plugin must be a first-level subdirectory |

---

## 2. plugin.json

The bundled sample manifest (`Neutraled/plugins/sample-hello/plugin.json`, verbatim):

```json
{
  "id": "sample-hello",
  "name": "Sample Plugin (demo)",
  "version": "1.0.0",
  "author": "Neutraled",
  "description": "Minimal working plugin: writes a log line on startup/shutdown, counts enabled mods before deployment, and writes one line after import.",
  "entry": "SampleHello.dll",
  "type": "SampleHello.HelloPlugin",
  "permissions": [
    "mods.read"
  ],
  "requires": [],
  "conflicts": [],
  "min_builder": "1.0.0"
}
```

Every field is defined by `PluginManifest` in `sdk/Neutraled.PluginSdk/Contract.cs` (**the single source of truth for the contract**):

| Field | Required | Description |
|---|---|---|
| `id` | ✅ | unique identifier. **Must equal the plugin directory name**, otherwise it is `broken` and enable/disable is refused (to prevent directory traversal). Only letters/digits/dots/underscores/hyphens, ≤64 characters, and it may not be `.` / `..` / a Windows reserved name |
| `name` | | display name (may be Chinese) |
| `version` | | defaults to `"0.0.0"` |
| `author` | | author |
| `description` | | description |
| `entry` | ✅ | path of the entry assembly **relative to the plugin directory**, e.g. `SampleHello.dll`. Escaping the plugin directory or not existing → see §7 |
| `type` | | **full name of the entry type** (e.g. `SampleHello.HelloPlugin`). Left empty → the first non-abstract type in the assembly that implements `INeutraledPlugin` is used |
| `permissions` | | permission array, see §3 |
| `requires` | | ids of required plugins (decides load order; if a dependency is missing this plugin is skipped) |
| `conflicts` | | ids of conflicting plugins (if the other one is already loaded, this one does not load) |
| `min_builder` | | minimum builder version required (compared against `Paths.ApiVersion()`); not satisfied → `broken` |
| `enabled` | | **deliberately not listed above**: `--plugin-enable/--plugin-disable` do a JsonNode **read-modify-write**, so your own custom keys are not wiped. Missing = enabled |

> ⚠ Two pieces of **outdated documentation**, do not copy them:
> * the example at `docs/MANAGE.md:120` writes `"type": "csharp"` — `type` is a **type full name**, and `csharp` gives you
>   `[plugin ...] no type implementing INeutraledPlugin found: csharp`.
> * `docs/MANAGE.md:130` says "the directory name need not match, though matching is recommended" — **it is actually a hard constraint**:
>   `builder/Plugins.cs:128-132` marks it `broken`, and `:236-240` refuses to write.

Reading uses `Paths.Json` (case-insensitive, allows comments and trailing commas), so hand-written `"Id"` / `"MinBuilder"` are read fine too; writing back uses the manifest's own key names.

---

## 3. Permissions (`permissions`)

```csharp
// sdk/Neutraled.PluginSdk/Contract.cs:21-36
public static class PluginPermissions
{
    public const string FilesRead  = "files.read";
    public const string FilesWrite = "files.write";
    public const string ModsRead   = "mods.read";
    public const string ModsWrite  = "mods.write";
    public const string ProcRun    = "proc.run";
    public const string NetHttp    = "net.http";
    public const string GameData   = "game.data";
}
```

| Permission | Call sites that **actually check it today** | Description |
|---|---|---|
| `files.read` | `IPluginContext.ReadConfig` | read keys of `config.json` |
| `files.write` | `IPluginContext.WriteConfig` | write/delete keys of `config.json`; **declaring it also allows reads** |
| `mods.read` | — | vocabulary only; the sample plugin declares it |
| `mods.write` | — | same as above |
| `proc.run` | — | same as above |
| `net.http` | — | same as above |
| `game.data` | — | same as above |
| `*` | — | all powers (`HasPermission` lets it straight through) |
| any other string | — | only warns "unknown permission" in diagnostics, **does not block** (this lets plugins use their own namespaces) |

**This is "cooperative permissioning", not a sandbox.** Plugins are **C# class libraries in the same process** — once loaded they have every right of the main program,
and no in-process sandbox can stop them. So what this mechanism guarantees is:

> **What is not declared is definitely denied** (a real host-side check, not decoration) — not "declared therefore safe".

The real behaviour when a permission is not declared (`builder/PluginHost.cs:404-426`): prints one line and refuses service, reads return `null`, writes do not hit disk:

```
[plugin <id>] missing permission files.read, rejected
[plugin <id>] missing permission files.write, rejected
```

> Do not install DLLs of unknown origin. That sentence is not a courtesy.

---

## 4. Interfaces

```csharp
// sdk/Neutraled.PluginSdk/Contract.cs:87-118
public interface INeutraledPlugin
{
    string Id { get; }
    void OnInit(IPluginContext ctx);                        // called immediately after a successful load
    void OnShutdown(IPluginContext ctx);                    // called before unloading
    int OnHook(string hook, IPluginContext ctx);            // non-zero = veto/abort the operation
}

public interface IPluginContext
{
    string GameRoot { get; }
    string NeutraledRoot { get; }
    string PluginDir { get; }
    IReadOnlyList<string> Permissions { get; }
    string Language { get; }                                // current builder language zh/en/...
    string? Data { get; }                                   // hook payload (JSON text); null during OnInit/OnShutdown
    void SetResult(string json);                            // reason shown to the user when vetoing
    void Log(string message);                               // prints with prefix [plugin <id>]
    void Warn(string message);                              // prints with prefix [plugin <id>] [warning]
    bool HasPermission(string perm);
    string? ReadConfig(string key);                         // requires files.read (or files.write)
    void WriteConfig(string key, string? value);            // requires files.write; value=null deletes the key
}
```

**The recommended base class** is `PluginBase` (`:155-174`) — all four members have default implementations, so you override only the parts you care about;
it also implements `IHookDeclaringPlugin` (`DeclaredHooks`), so the host can register your hook list into the `--plugin-hooks` output as soon as loading succeeds
(`register\t<plugin id>\t<hook,hook>`) — that is how "the plugin loaded successfully" and "the hook list is empty" become distinguishable.

```csharp
public sealed class HelloPlugin : PluginBase
{
    public override string Id => "sample-hello";                       // must == directory name == plugin.json's id

    protected override IReadOnlyList<string> Hooks => new[]            // used for display/documentation only
    {
        PluginHooks.BeforeDeploy, PluginHooks.AfterImport
    };

    public override void OnInit(IPluginContext ctx) => ctx.Log("sample plugin loaded, language=" + ctx.Language);

    public override int OnHook(string hook, IPluginContext ctx)
    {
        if (hook == PluginHooks.BeforeDeploy)
        {
            ctx.Log("before deploy: payload = " + (ctx.Data ?? "(empty)"));
            ctx.SetResult(JsonSerializer.Serialize(new { ok = true, note = "the sample plugin does not veto the deploy" }));
            return 0;   // non-zero = abort the deploy
        }
        return 0;
    }
}
```

### 4.1 Editor extensions (studio)

A plugin may also contribute to the **Creator Studio** workspace (see `docs/CREATOR_STUDIO.md`): commands,
panels, inspectors and resource providers. The contract is the editor half of `Contract.cs`
(`sdk/Neutraled.PluginSdk/Contract.cs:176-294`) and is **BCL only**, like the rest of the contract.

```csharp
public interface IEditorPlugin
{
    string EditorId { get; }                    // == INeutraledPlugin.Id; 2-64 chars of a-z 0-9 . _ -
    string EditorName { get; }
    string EditorVersion { get; }
    IReadOnlyList<string> EditorPermissions { get; }
    void RegisterEditor(IEditorExtensionHost host);
    void UnregisterEditor(IEditorExtensionHost host);
}

public interface IEditorExtensionHost
{
    void AddCommand(EditorCommandDescriptor command);
    void AddPanel(EditorPanelDescriptor panel);
    void AddInspector(EditorInspectorDescriptor inspector);
    void AddResourceProvider(EditorResourceProviderDescriptor provider);
}
```

* **The same assembly must also be a normal plugin.** The studio bridge only inspects assemblies that
  `PluginHost` already loaded, so a class implements `INeutraledPlugin` (usually by deriving from `PluginBase`),
  `IEditorPlugin`, and is declared in `plugin.json` as usual. Deploy/import hooks stay with `PluginHost`; editor
  contributions are a separate channel with separate diagnostics.
* **Callbacks receive strings and metadata only.** Every delegate takes `EditorWorkspaceContext` (data path,
  project root, chapter, language, active document id/title/kind/dirty, selected resource) and returns strings or
  records (`EditorProperty`, `EditorResourceItem`). There is deliberately **no** access to `GameData`,
  `UndertaleData`, editor controls or the file system.
* **Registration is transactional.** `RegisterEditor` throwing rolls back every contribution of that plugin and
  records one diagnostic; a contribution whose key is already registered is skipped with a diagnostic; an invalid
  id / empty name / duplicate id rejects the whole plugin before anything is registered.
* **The host caps output.** Panel text is truncated at 120,000 chars (with a marker), inspector rows are 40 per
  plugin and 240 in total with values clipped at 600 chars, resource items max 1,500 with title/summary clipped
  at 300 chars, diagnostics max 240. The studio does not trust plugin output for layout.
* **Exceptions are contained.** A throwing command / panel / inspector / resource provider produces one
  diagnostic plus a fallback text; the rest of the studio keeps working.
* **Permissions are declarative, not a sandbox.** `EditorPermissions` is surfaced for display, not enforced
  (same situation as the build-side permissions, item 8 below).

Reload is explicit — the studio menu item reloads plugins and rebuilds the extension registry. The Extensions
node is always present; with no provider installed it shows the reload hint.

---

## 5. Hooks

```csharp
// sdk/Neutraled.PluginSdk/Contract.cs:122-140
public static class PluginHooks
{
    public const string BeforeDeploy = "before_deploy";
    public const string AfterDeploy  = "after_deploy";
    public const string BeforeImport = "before_import";
    public const string AfterImport  = "after_import";
    public const string OnCommand    = "on_command";
    public const string BeforeExit   = "before_exit";
}
```

**Which ones actually fire** (this section was checked against the real call sites in `builder/`):

| Hook | Triggering command | Real call site | Payload (JSON) | Effect of the return value |
|---|---|---|---|---|
| `before_deploy` | `--deploy` / `--deploy-all` / `--launch` | `builder/Program.cs:1822` | `{"chapter":"chapter4"}` | **non-zero = abort the deploy**, and the process exits with that code |
| `after_deploy` | same as above | `builder/Program.cs:2277` | `{"chapter":"chapter4"}` | ignored |
| `before_import` | `--import-mod` and the other import paths | `builder/ModdingImport.cs:166` | `{"input":...,"modName":...,"chapter":...}` | **non-zero = abort the import** |
| `after_import` | same as above | `builder/ModdingImport.cs:169` | `{"input":...,"rc":...}` | ignored |
| `on_command` | — | **none** | — | ⛔ **never fires today** (see "Known limitations" item 3) |
| `before_exit` | — | **none** | — | ⛔ **never fires today** |

Hook names are **stable identifiers**: they go into logs and plugin documentation, and **are not subject to i18n** (with the language switched to en they are still `before_deploy` verbatim).

Call model (`PluginHost.Fire`, `PluginHost.cs:276-310`):

* plugins are called in **dependency topological order**, and **any plugin returning non-zero aborts** the whole chain at once and returns that value; the content of `SetResult` is printed for the user.
* **unknown hooks do not error**, they quietly return 0 (`PluginHooks.IsKnown`).
* no plugins / host not loaded → quietly returns 0.
* **an exception is not a veto**: a plugin throwing only writes one log line plus one `ERR` hook record, and **the next plugin is still called**.
  To veto, `return` non-zero is the only way.

### 5.1 Hook call log (`--plugin-hooks`)

`HookLog` holds **tab-separated data lines** (deliberately kept out of the i18n tables so machines can assert on them), capped at 1000 entries:

```
before_deploy	0	sample-hello	3ms
before_deploy	1	my-plugin	12ms	{"reason":"version too old"}
register	sample-hello	before_deploy,after_import
```

* the first 4 columns are: `hook name TAB return code TAB plugin id TAB elapsed`; when the return code is non-zero a 5th column is appended = the `SetResult` reason.
* `ERR` (in the return-code column) means that plugin threw.
* `register` lines = the "declared hooks" recorded at load time, **with a different column count**, so they cannot be confused with call lines.

---

## 6. AssemblyLoadContext load model

Each plugin gets its own **unloadable** `AssemblyLoadContext` (`isCollectible: true`),
named `ntl-plugin-<id>-<6 random characters>`, with an `AssemblyDependencyResolver` for dependency resolution
(`builder/PluginHost.cs:153-179`).

**Isolation boundary**: a single plugin's load / init / hook throwing → only that plugin is recorded as failed, while the main program and the other plugins carry on.
Plugins are the least controllable kind of third-party code; the builder must never crash along with them.

Three **measured lessons** (written in the class-header comment of `PluginHost.cs`, quoted verbatim):

1. **Host assembly names must resolve back to the main program's copy.** A plugin directory often contains "a copy of `ntl-gui.exe` someone dropped in";
   if you let the resolver resolve by directory, `INeutraledPlugin` ends up as **two types** → the cast fails silently
   (reporting "no type implementing the interface"). So `Resolving` **short-circuits host assembly names straight to** `typeof(PluginHost).Assembly`.
   → this corresponds to `<AssemblyName>ntl-builder</AssemblyName>` in the SDK's `Neutraled.PluginSdk.csproj` and to
   `<ProjectReference ... Private="false" />` in the sample project (**never** copy `ntl-builder.dll` into a plugin directory).
2. **`SetResult` must be cleared before every call.** Otherwise a plugin's "reason from the previous call" leaks through and,
   on `return` non-zero, the earlier reason gets printed as this call's reason — extremely easy to misdiagnose while troubleshooting.
3. **A hook exception is not a veto.** Log the exception and **continue** with the next plugin.

Load flow (`Load`, `PluginHost.cs:50-113`):

1. `Plugins.List` scans → **topological sort by dependency** (`OrderByDeps`, a DFS/Kahn variant)
2. filter one by one:
   * state is not `enabled` → `broken` and `installed` count as failures with one line each; `disabled`/`local-only` are **skipped quietly** (the user's own choice)
   * a plugin listed in `requires` **did not load in this batch** → `[plugin X] missing dependency plugin: Y (skipping load)`
   * a plugin listed in `conflicts` **is already loaded** → `[plugin X] conflicts with an already loaded plugin: Y (skipping load)`
3. `TryLoadOne`: validate `entry` → create the ALC → find the entry type → instantiate → `OnInit` → register hooks
4. a cycle only produces a **warning**, and plugins inside the cycle load in directory order: `dependency order has a cycle, plugins in the cycle load in directory order: <id, id>`

**Unloading** (`Unload`): `OnShutdown` one by one in **reverse order** (a later-loaded plugin may depend on an earlier-loaded one) → then `Alc.Unload()` for each.
It may be called repeatedly; `Load` calls `Unload` first.

> Logs go to the **console**: `Paths.Log` is just `Console.WriteLine` (`builder/Paths.cs:109`),
> and a plugin's `ctx.Log()` / `ctx.Warn()` both go to stdout — no file is written.

---

## 7. CLI

### 7.1 Command overview (`--help` verbatim)

```
$ ntl-gui.exe --lang zh --help
  Plugins / themes / language packs / web interface:
  --plugin-list / --plugin-enable <id> / --plugin-disable <id> / --plugin-info <id>
  --plugin-install <directory|.ntlplugin> [--force] / --plugin-remove <id> [--force] / --plugin-hooks
```

| Command | Effect | Exit code |
|---|---|---|
| `--plugin-list` | list every plugin (the state is an ASCII word, so it can be grepped directly) | 0 |
| `--plugin-info <id>` | print every field of a single plugin + diagnostics | 0 found / 1 not found / 2 invalid id |
| `--plugin-enable <id>` | write `enabled=true` into the manifest (read-modify-write, keeping your custom keys) | 0 success / 1 failure / 2 invalid id or id does not match the directory name |
| `--plugin-disable <id>` | write `enabled=false` into the manifest | same as above (the same implementation as enable) |
| `--plugin-install <directory\|.ntlplugin> [--force]` | install from a directory or an archive (zip/7z/rar all work) | 0 success / 1 failure / 2 already exists, needs `--force` |
| `--plugin-remove <id> [--force]` | delete the plugin directory, **refused by default** (a destructive operation) | 0 success / 1 not deleted (including missing `--force`) / 2 invalid id |
| `--plugin-hooks` | load every plugin, print the hook log, then unload | 0 |

> ⚠ A small exit-code trap: for an **invalid id**, `--plugin-enable` returns **2** while `--plugin-remove` returns **1**
> (the former passes through the code from `Plugins.Enable`, the latter is collapsed to `? 0 : 1` at `CliFeatures.cs:357`). See the measurements in §7.3.

### 7.2 Real output

Everything below **was actually run in a real environment** (`ntl-gui.exe` = `gui\bin\Release\net9.0-windows\ntl-gui.exe`).

**Listing the plugins** — the transcript below was captured while the load defect of item 1 was still present (`sample-hello` shows `broken`); a fixed build shows `enabled`:

```
$ ntl-gui.exe --lang zh --plugin-list
Game root: E:\steam\steamapps\common\DELTARUNE
[lang] loaded 7 external language packs: de, es, fr, ja, ko, ru, zh-tw (15715 translations in total)
===== Plugins =====
  broken     sample-hello             1.0.0      Sample Plugin (demo)     Neutraled

  1 plugin in total (enabled 0 / disabled 0 / broken 1)
  hint: --plugin-enable <id> / --plugin-disable <id> / --plugin-info <id> / --plugin-remove <id> --force
```

The column format is: `<state,10> <id,24> <version,10> <name,24> <author>`.

**Looking at every field of a single plugin**:

```
$ ntl-gui.exe --lang zh --plugin-info sample-hello
===== Plugin: sample-hello =====
  State: broken
  Directory: E:\steam\steamapps\common\DELTARUNE\Neutraled\plugins\sample-hello
  Name: Sample Plugin (demo)
  Version: 1.0.0
  Author: Neutraled
  Description: Minimal working plugin: writes a log line on startup/shutdown, counts enabled mods before deployment, and writes one line after import.
  Entry: SampleHello.dll
  Type: SampleHello.HelloPlugin
  Permissions: mods.read
  Requires: (none)
  Conflicts: (none)
  Minimum builder: 1.0.0
```

Not found / invalid id:

```
$ ntl-gui.exe --lang zh --plugin-info no-such-plugin
[error] plugin not found: no-such-plugin
$ echo $LASTEXITCODE
1

$ ntl-gui.exe --lang zh --plugin-info CON
[error] invalid plugin id: CON (the id is a Windows reserved name: CON)
$ echo $LASTEXITCODE
2
```

**Looking at the hook log** (this really loads the plugins → calls `OnInit` → prints → unloads):

```
$ ntl-gui.exe --lang zh --plugin-hooks
===== Plugin loading =====
  [skipped] sample-hello: manifest broken ()
  0 plugins loaded
  1 plugin was not loaded (reasons on the lines above)
[plugins] loaded hooks of 0 plugins
```

**The delete guard** (without `--force` it only prints a hint and deletes nothing):

```
$ ntl-gui.exe --lang zh --plugin-remove sample-hello
[hint] removing a plugin deletes all of its files: E:\steam\steamapps\common\DELTARUNE\Neutraled\plugins\sample-hello
       add --force to confirm: --plugin-remove sample-hello --force
$ echo $LASTEXITCODE
1
```

**Installing** (when the path does not exist):

```
$ ntl-gui.exe --lang zh --plugin-install D:\no-such-package.ntlplugin
===== Plugin install =====
  Source: D:\no-such-package.ntlplugin
[error] not found: D:\no-such-package.ntlplugin
$ echo $LASTEXITCODE
1
```

### 7.3 The id safety gate (measured)

`IsSafeId` (`Plugins.cs:465-481`) is the first gate of every entry point that "builds a path from an id":

```
$ ntl-gui.exe --lang zh --plugin-enable ..
[error] invalid plugin id: .. (an id cannot be . or ..)
$ echo $LASTEXITCODE
2

$ ntl-gui.exe --lang zh --plugin-remove ..
[error] invalid plugin id: .. (an id cannot be . or ..)
$ echo $LASTEXITCODE
1
```

The rejection list: an empty id / longer than 64 characters / `.` or `..` / starting or ending with a dot / containing anything outside `[A-Za-z0-9._-]` /
Windows reserved names (`CON PRN AUX NUL COM1-9 LPT1-9`). Two further independent boundary checks:

* `--plugin-enable/disable` validate "**manifest id == directory name**" again before writing and refuse outright on a mismatch
  (`[error] manifest id does not match the directory name: directory X, manifest Y (write refused, to prevent directory traversal)`)
* archive entries are validated **one by one** (`IsSafeEntry`): rejects absolute paths / drive letters / `..` / illegal characters / reserved names /
  **ending with a space or a dot** (Windows would truncate them). Seeing `../` inside a zip is common, and you must never concatenate a path from it and write to disk directly.

### 7.4 Web interface

The plugin panel in `Neutraled/web` uses the read-only endpoint `GET /api/plugins` (`builder/WebUi.cs:510`),
which returns a JSON projection of `Plugins.List` (`id` / `state` / `manifest` ...).

**The GUI (`gui/`) has no plugin panel** — `gui/` in the repository has zero references to `plugin`.

---

## 8. SDK and build

> ⚠ **Path clarification**: the SDK is in **`Neutraled/sdk/`**, not in `Neutraled/plugins/sdk/` (which does not exist).

```
Neutraled/sdk/
  Neutraled.PluginSdk/
    Contract.cs                        ← the single source of truth for the contract (294 lines: build half + editor half from :176, pure BCL, compiles standalone without the builder)
    Neutraled.PluginSdk.csproj         ← AssemblyName = ntl-builder (★ must match the main program's name)
    bin/Release/net9.0/ntl-builder.dll ← the one third-party plugins reference
  samples/
    SampleHello/  SampleHello.csproj   ← link-compiles plugins/sample-hello/SampleHello.cs
    SampleClock/  SampleClock.csproj + plugin.json + SampleClock.cs   ← a second sample (permission self-check + config read/write)
```

`Contract.cs` is **compiled on both sides**:

| Compiler | Product | Purpose |
|---|---|---|
| `sdk/Neutraled.PluginSdk` | `ntl-builder.dll` | the SDK that third-party plugins reference |
| `builder/Neutraled.Builder.csproj` (`<Compile Include ... Link>`) | `ntl-gui.exe` | the main program's own copy |

Both sides use `AssemblyName` = `ntl-builder` and both use the namespace `Neutraled.Builder` — so the `TypeRef` to
`ntl-builder!Neutraled.Builder.INeutraledPlugin` inside a plugin DLL is short-circuited back to the main program's copy at runtime by `PluginHost`'s `Resolving`
hook, and **there is only ever one type**, which is what makes the cast work.

**Constraint** (original comment at `Contract.cs:10-11`): the file must be able to compile standalone, without the builder — BCL only,
no `using Paths / Lang / SharpCompress`, and no references to `UndertaleModLib`.
When adding contract members you **must also update the tables in `sdk/README.md`** — the interface, hook, permission, manifest and editor-extension sections (that file now exists; see Known limitations item 4).

### Building the sample plugin

```powershell
# run from the repository root (Neutraled/); the artifacts are copied back into plugins\sample-hello\ automatically
dotnet build sdk\samples\SampleHello\SampleHello.csproj -c Release
# → plugin in place: ...\Neutraled\plugins\sample-hello\SampleHello.dll
```

Design points (`sdk/samples/SampleHello/SampleHello.csproj`): the source still lives in the plugin directory
(`<Compile Include="..\..\..\plugins\sample-hello\SampleHello.cs" Link="SampleHello.cs" />`), and the plugin directory contains **no**
`.csproj`/`obj`/`bin`; the `AfterTargets="Build"` target `CopyPluginToPluginDir` copies the DLL back into the plugin directory.

> This command comes from the header comment and the project definition of `SampleHello.csproj` — **it was not actually run while writing this document**
> (to avoid touching build artifacts, `dotnet build` was not executed).

---

## 9. Troubleshooting load failures

### 9.1 Registration stage (visible in `--plugin-list` / `--plugin-info`)

| Symptom / state | Real message | Cause | What to do |
|---|---|---|---|
| `broken` | `manifest parse failed: <exception>` | `plugin.json` is not valid JSON | fix the JSON (reads allow comments/trailing commas, but missing braces are not allowed) |
| `broken` | `illegal directory name: <reason>` | renamed by hand to an illegal id | make it `[A-Za-z0-9._-]` and do not start or end with a dot |
| `broken` | `manifest id does not match the directory name: directory X, manifest Y (enable/disable refused, to prevent directory traversal)` | id ≠ directory name | make the two match |
| `broken` | `minimum builder version X, current Y — Neutraled needs upgrading` | `min_builder` is above `Paths.ApiVersion()` (currently `1.1.0`) | upgrade Neutraled or lower `min_builder` |
| `broken` | `the manifest has no entry (cannot load)` | the `entry` field is missing | add the DLL's relative path |
| `broken` | `illegal entry path (escapes the plugin directory): <entry>` | `entry` contains `..` / an absolute path | make it a relative path inside the plugin directory |
| **`installed`** | **`entry assembly missing: <entry>`** | **the DLL that `entry` points at is not in the plugin directory** (not built yet / download not finished / name misspelled) | build the DLL into the plugin directory, or fix `entry`. **This state means "one step away from working", not broken** |
| `local-only` | `[plugin] the directory has no plugin.json, only a DLL — local only, it will not be loaded` | a DLL was dropped into `plugins/` by hand | add a `plugin.json` |
| warning (does not block) | `unknown permission: <permission>` | the permission string is not in `PluginPermissions.All` | check the spelling; a custom namespace can be ignored |
| warning | `required plugin does not exist: X` / `required plugin is disabled: X` | a plugin named in `requires` is missing or disabled | install and enable the dependency |
| `disabled` | no message (skipped quietly) | manifest `enabled=false` | `--plugin-enable <id>` |

> ⚠ **entry assembly missing ≠ entry assembly does not exist**, these are two different messages:
> the former is the **registration stage** (`Plugins.CheckEntry`, `Plugins.cs:179`, state = `installed`),
> the latter is the **load stage** (`PluginHost.TryLoadOne`, `PluginHost.cs:149`).
> In the normal flow `installed` is caught before loading, so what you will see is `[skipped] <id>: entry assembly missing`.

### 9.2 Load stage (`--plugin-hooks`, or any `--deploy` with plugins present)

| Real message | Cause | What to do |
|---|---|---|
| `[skipped] <id>: manifest broken (<diagnostics>)` | the registration result is `broken` | fix it per 9.1 first; the parentheses hold the diagnostics string |
| `[skipped] <id>: entry assembly missing` | the registration result is `installed` | build/place the DLL |
| `[plugin <id>] missing dependency plugin: X (skipping load)` | a plugin in `requires` **did not load in this batch** (note: the manifest existing ≠ loaded successfully) | fix the dependency first |
| `[plugin <id>] conflicts with an already loaded plugin: X (skipping load)` | a plugin in `conflicts` is already loaded | keep only one of the two |
| `[plugin <id>] entry assembly does not exist: <entry>` | the DLL vanished again at load time (permissions / quarantined by antivirus / mid-build) | check whether the file is really there |
| `[plugin <id>] no type implementing INeutraledPlugin found` | the DLL contains no type implementing the interface | implement `INeutraledPlugin` or derive from `PluginBase` |
| `[plugin <id>] no type implementing INeutraledPlugin found: <type>` | the manifest `type` is wrong (**including copying `MANAGE.md`'s `"csharp"`**) | write the **type full name**, or leave it empty for auto-detection |
| `[plugin <id>] cannot instantiate X (a public parameterless constructor is required)` | the entry type has no `public` parameterless constructor | add one |
| `[plugin <id>] initialization failed: <exception>` | `OnInit` threw | look at the exception; it is the plugin's own bug |
| `[plugin <id>] load failed: <exception>` | an outer exception (assembly loading / dependency resolution …) | look at the exception; a missing dependency DLL is common |
| `[plugin <id>] hook exception: <exception>` | `OnHook` threw. **This does not count as a veto**; the next plugin is still run | fix the plugin; in the log this line's return-code column is `ERR` |
| `[plugin <id>] missing permission files.write, rejected` | `WriteConfig` was called without declaring the permission | declare it in `permissions` |
| `[plugin <id>] vetoed <hook> (returned <n>): <reason>` | the plugin actively aborted this deploy/import | look at the reason; remove the plugin or change its configuration |
| `dependency order has a cycle, plugins in the cycle load in directory order: <id, id>` | `requires` forms a cycle | it only affects ordering and does not block; untangling the dependencies is recommended |
| `[plugins] host load failed: <exception>` | an exception from `PluginBoot` itself | very rare; the host is wrapped in `try`, so it never takes the builder down |

### 9.3 The "two types" incident (the nastiest kind of load failure)

Symptom: the plugin clearly implements the interface, yet you get **not found / cast failed**.
Root cause: a **second `ntl-builder.dll`** turned up in the plugin directory (for example copied there by the build because of `Private=true`,
or "someone just copied an exe/dll over").

How to check: look for `ntl-builder.dll` in the plugin directory — **if it is there, it is wrong**; delete it.
The correct approach is `<ProjectReference ... Private="false" />` as in the example project,
so that `TypeRef`s are short-circuited back to the main program's copy by the `Resolving` hook at runtime.

---

## 10. Known limitations

1. **Plugins could not be loaded at all (defect; fixed in the source, fix not re-measured here)**
   * **Symptom in the old build** (measured, evidence in `docs-plugins/11-zh-plugin-list.txt` / `13-zh-plugin-hooks.txt`):
     `--plugin-list` showed `broken` (`broken 1`, **diagnostics empty**); `--plugin-hooks` printed
     `[skipped] sample-hello: manifest broken ()` + `0 plugins loaded` → `OnInit`/`OnHook` **never ran**.
   * **Root cause of the old build** (`builder/Plugins.cs`): a new entry was initialised to `Broken` and nothing
     switched it back to a loadable state when the manifest was fine, so `enabled`/`disabled` could not be
     observed at all and `--plugin-enable/--plugin-disable` changed the manifest without changing `--plugin-list`.
     The whole plugin chain (hooks included) was effectively dead.
   * **Fix now in the source**: `ReadEntry` starts the entry as `Broken` (`builder/Plugins.cs:100`) and
     `CheckEntry` sets `Enabled` when the entry assembly exists and `min_builder` is satisfied
     (`builder/Plugins.cs:189`, guarded by `minBroken`); `ReadEntry:157-159` then keeps `Broken` for a real
     failure or downgrades to `Disabled` when the enabled flag is off. The fix is present in `origin/main`
     since `8c9aca4` (read from the committed file).
   * **Not re-measured**: this documentation revision did not run `--plugin-list` / `--plugin-hooks` against a
     rebuilt binary; the transcripts in this document are historical. A fixed build should show
     `register\tsample-hello\tbefore_deploy,after_import` + `1 plugin loaded` from `--plugin-hooks`, and
     `enabled` from `--plugin-list`.

2. **`SampleHello.dll` has already been built** (`plugins/sample-hello/SampleHello.dll`, 6144 bytes,
   2026-09-26 12:26:26, later than the source `SampleHello.cs` at 12:26:06) — so "the sample plugin has not been compiled yet" is **not**
   a reason it would fail to load; item 1 covers the historical load defect and its fix.

3. **Two hooks never fire**: `on_command` and `before_exit` are **declared** in `Contract.cs`
   (`PluginHooks.All` contains them too), but there is **no call site anywhere** in `builder/` → they can never be reached no matter what you write.
   The only ones that really fire are `before_deploy` / `after_deploy` / `before_import` / `after_import`.

4. **`sdk/README.md` now exists** (it did not when this document was first written): `Contract.cs:11` requires that
   new contract members be mirrored into `sdk/README.md`'s tables, and that file now carries the interface, hook,
   permission, manifest and editor-extension tables. `Contract.cs` remains authoritative; when `sdk/README.md`
   and this document disagree, the newer text wins. The short version of the plugin flow is still section 7 of
   `docs/MANAGE.md` (**with two outdated spots**, see the warning box in §2).

5. **Section 7 of `docs/MANAGE.md` is outdated** (this document does not change it):
   the `"type": "csharp"` example is wrong; "the directory name need not match" contradicts the hard constraint in the code;
   `sample-hello/README.md` says section 7 of `docs/MANAGE.md` is still usable, but for details this document takes precedence.

6. **Commands not actually run** (they **change state**, and were left unexecuted so the existing environment would not be disturbed):
   `--plugin-enable <valid id>`, `--plugin-disable <valid id>`,
   `--plugin-install <real package>`, `--plugin-remove <id> --force`, and
   `dotnet build sdk\samples\SampleHello\SampleHello.csproj`.
   They are described from the code in the table in §7.1 only, **with no measured output**; the "success path" texts in that table
   (`[plugins] enabled <id>` / `[plugins] disabled <id>` / `  installed to: <path>` / `  removed: <path>`)
   are taken from string literals in `builder/Plugins.cs` and **were not reproduced on real hardware**.

7. **The `SampleClock` sample has no build output** (`sdk/samples/SampleClock/` contains only `.cs`/`.csproj`/`plugin.json`,
   no `bin/`), and it is **not** installed under `plugins/` either. To try it you must build it yourself and `--plugin-install` it,
   and it was covered by the same historical load defect as item 1.

8. **Permissions are not a sandbox**: of the 7 permissions only `files.read`/`files.write` have real check points
   (`ReadConfig`/`WriteConfig`); `mods.*` / `proc.run` / `net.http` / `game.data`
   are just a **vocabulary** for now, with no corresponding host API to check them. Plugins are in-process C# code, and once loaded they have every right of the main program.

9. **Plugin logs only go to stdout**: `ctx.Log/Warn` → `Paths.Log` → `Console.WriteLine`,
   and **do not** write to `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` (that is the GML-side log).
   If a builder launched by the GUI does not capture stdout, the plugin logs are simply lost.

10. **Without `--lang` the current build outputs Russian** (an i18n problem unrelated to plugins):
    this machine's `config.json` says `"lang": "zh"`, but after the external language packs (`de,es,fr,ja,ko,ru,zh-tw`) load,
    the base tables are overridden, and the measured output was `===== плагины =====` / `[Ошибка] недопустимый id плагина`.
    That is why every example in this document explicitly carries `--lang zh`. That problem belongs to the language-pack feature and is out of scope here; it is only a heads-up.

11. **The plugin panel exists only in the Web UI**: the GUI (`gui/`) has zero references to plugins; the Web side only offers the read-only `GET /api/plugins`,
    and has **no** HTTP endpoints for enable/disable/install/remove.

---

## Appendix: evidence files

Every command output in the code blocks of this document was run in a real environment (development-time evidence files, not shipped with the package). The corresponding coverage list:

| Evidence number | Content |
|---|---|
| `01`–`10` | the same batch of commands without `--lang` (where the Russian behaviour of item 10 is visible) |
| `11-zh-plugin-list.txt` | `--lang zh --plugin-list` |
| `12-zh-plugin-info.txt` | `--lang zh --plugin-info sample-hello` |
| `13-zh-plugin-hooks.txt` | `--lang zh --plugin-hooks` (historical: the `manifest broken ()` scene of item 1, since fixed) |
| `14-zh-plugin-remove-noforce.txt` | the delete guard |
| `15-zh-plugin-install-nopath.txt` | the install path does not exist |
| `16-zh-plugin-info-missing.txt` | `plugin not found` → exit 1 |
| `17-zh-plugin-enable-badid.txt` | `invalid plugin id` → exit 2 |
| `18`/`19`/`20` | the three id safety gates: `..` / `CON` / `--plugin-remove ..` |
| `21-zh-help-plugin.txt` | the full `--lang zh --help` text |
