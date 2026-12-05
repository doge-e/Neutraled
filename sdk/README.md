# Neutraled Plugin SDK — third-party plugin development guide

This directory is the **single source of truth** for the plugin contract. The host `ntl-gui.exe` and every plugin compile the same definitions, so plugin authors neither need nor should package the SDK DLL into their plugin.

```
sdk/
  Neutraled.PluginSdk/
    Neutraled.PluginSdk.csproj   # net9.0 class library; AssemblyName = ntl-builder (required)
    Contract.cs                  # single source of the contract: interfaces / base class / hook constants / manifest model / permission constants, plus the editor extension half from line 176 (294 lines total)
  samples/
    SampleHello/                 # sample 1: link-compiled from plugins/sample-hello/SampleHello.cs
    SampleClock/                 # sample 2: 3 hooks + permission self-checks + config read/write + packaging script
  build-samples.ps1              # builds the SDK + both samples in one go and packages sample-clock.ntlplugin
  README.md                      # this file
```

## 0. Why AssemblyName must be ntl-builder

The host registers `AssemblyLoadContext.Resolving` in `builder/PluginHost.cs:160-168`: any request for the **host assembly name** is short-circuited to the copy inside the main program.
The SDK's assembly name is `ntl-builder`, so the TypeRef for `INeutraledPlugin` in a plugin DLL lands on the same type inside the host — a plugin only has to ship its own DLL.
So always reference the SDK with `Private="false"` (do not copy the SDK DLL):

```xml
<ProjectReference Include="..\..\Neutraled.PluginSdk\Neutraled.PluginSdk.csproj" Private="false" />
```

Correspondingly, the host's own csproj link-compiles the same contract file (`builder/Neutraled.Builder.csproj`):

```xml
<Compile Include="..\sdk\Neutraled.PluginSdk\Contract.cs" Link="PluginContract.cs" />
```

## 1. Minimal plugin (30 seconds)

```csharp
using Neutraled.Builder;

public sealed class HelloPlugin : PluginBase   // you can also implement INeutraledPlugin directly
{
    public override string Id => "my-plugin";

    // Overriding Hooks = declaring the hooks you care about (the host records and prints them on load)
    protected override IReadOnlyList<string> Hooks
        => new[] { PluginHooks.BeforeDeploy, PluginHooks.AfterImport };

    public override void OnInit(IPluginContext ctx) => ctx.Log("loaded, language=" + ctx.Language);

    public override int OnHook(string hook, IPluginContext ctx)
    {
        if (hook == PluginHooks.BeforeDeploy)
        {
            ctx.SetResult("{}");   // a non-zero return shows this JSON to the user along with the message
            return 0;               // non-zero = veto this operation
        }
        return 0;
    }
}
```

csharp project file essentials (full example in `sdk/samples/SampleHello/SampleHello.csproj`):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <AssemblyName>MyPlugin</AssemblyName>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\Neutraled.PluginSdk\Neutraled.PluginSdk.csproj" Private="false" />
  </ItemGroup>
</Project>
```

## 2. Interfaces at a glance

| Type | Member | Description |
| --- | --- | --- |
| `INeutraledPlugin` | `string Id { get; }` | plugin id; must match the plugin directory name |
| | `void OnInit(IPluginContext ctx)` | called after load; throwing = this plugin failed to load (other plugins unaffected) |
| | `void OnShutdown(IPluginContext ctx)` | called before unload (in reverse order) |
| | `int OnHook(string hook, IPluginContext ctx)` | non-zero return = veto the operation |
| `PluginBase` | abstract class | `Id` is abstract; `OnInit/OnShutdown/OnHook` already have default implementations; override `protected IReadOnlyList<string> Hooks` to declare hooks |
| `IHookDeclaringPlugin` | `IReadOnlyList<string> DeclaredHooks` | declarative hook registration; implemented automatically by deriving from `PluginBase`, normally no need to write it by hand |
| `PluginHooks` | 6 constants + `All` + `IsKnown(hook)` | hook name constants (see the table below) |
| `PluginPermissions` | 7 constants | permission name constants |
| `PluginManifest` | manifest model | used by the host to deserialize `plugin.json`; plugins normally need not reference it |
| `IEditorPlugin` | optional editor contract | contribute commands / panels / inspectors / resource providers to Creator Studio (see §5.1) |

`IPluginContext` members:

| Member | Description |
| --- | --- |
| `GameRoot` | game root directory |
| `NeutraledRoot` | `<game root>/Neutraled` |
| `PluginDir` | this plugin's directory |
| `Permissions` | permissions declared in the manifest (as-is, not validated) |
| `Language` | current UI language, e.g. `zh` / `en` |
| `Data` | hook payload JSON (null when there is no payload) |
| `SetResult(string json)` | writes the veto reason / extra information, shown to the user when the return value is non-zero |
| `Log(string)` / `Warn(string)` | write to the host log (`[plugin <id>] ...`); see `docs/MANAGE.md` for the location |
| `HasPermission(string)` | declaration self-check; `""` and `*` are always true |
| `ReadConfig(string key)` / `WriteConfig(string key, string? value)` | read/write Neutraled config; **enforced by permission checks** (see §4) |

## 3. Hook points

| Constant | Name | When it fires | Current call site |
| --- | --- | --- | --- |
| `PluginHooks.BeforeDeploy` | `before_deploy` | before deploying a chapter; a non-zero return can veto | `builder/Program.cs:1822` |
| `PluginHooks.AfterDeploy` | `after_deploy` | after deploying a chapter | `builder/Program.cs:2277` |
| `PluginHooks.BeforeImport` | `before_import` | before importing a mod; a non-zero return can veto | `builder/ModdingImport.cs:166` |
| `PluginHooks.AfterImport` | `after_import` | after importing a mod | `builder/ModdingImport.cs:169` |
| `PluginHooks.OnCommand` | `on_command` | reserved | no call site in this version |
| `PluginHooks.BeforeExit` | `before_exit` | reserved | no call site in this version |

- Unknown hook name: `PluginHost.Fire` returns 0 immediately; no error, and no plugin is loaded.
- A hook throws: the host catches it and writes the log `[plugin {0}] hook threw an exception: {1}`; **the exception never vetoes the operation**.
- `--plugin-hooks` prints the hooks registered by each plugin (`register\t<id>\t<hook,hook>`), which you can use to confirm the declaration took effect.
- When several plugins return non-zero, the first one in load order wins (load order is determined by a topological sort of `requires`).

## 4. Permission fields

| Constant | Value | Purpose |
| --- | --- | --- |
| `PluginPermissions.FilesRead` | `files.read` | read files/config |
| `PluginPermissions.FilesWrite` | `files.write` | write files/config |
| `PluginPermissions.ModsRead` | `mods.read` | scan mods |
| `PluginPermissions.ModsWrite` | `mods.write` | modify mod config |
| `PluginPermissions.ProcRun` | `proc.run` | start child processes |
| `PluginPermissions.NetHttp` | `net.http` | access the network |
| `PluginPermissions.GameData` | `game.data` | read/write data.win-related data |

- An unlisted permission name produces the diagnostic `unknown permission: {0}` in `--plugin-list` / `--plugin-info` (useful for catching typos).
- **Only `ReadConfig` / `WriteConfig` are enforced by the host**: reading needs `files.read` or `files.write`, writing needs `files.write`; when refused they return null / write nothing and log `[plugin {0}] missing permission {1}, refused`.
- The other permissions are **cooperative declarations**: they inform the user and let the plugin self-check with `HasPermission`; a plugin is not a security sandbox, so do not install DLLs of unknown origin.

## 5. plugin.json fields

| Field | Required | Description |
| --- | --- | --- |
| `id` | yes | plugin id; **must match the plugin directory name** (otherwise the state is broken and start/stop is refused) |
| `name` | no | display name (falls back to the id when empty) |
| `version` | no | defaults to `0.0.0` |
| `author` | no | author |
| `description` | no | description |
| `entry` | yes | entry DLL, relative to the plugin directory; must stay inside the plugin directory |
| `type` | no | full name of the entry type, e.g. `MyPlugin.HelloPlugin`; empty = automatically take the first public type in the assembly implementing `INeutraledPlugin` |
| `permissions` | no | array of permission names |
| `requires` | no | plugin ids this one depends on (determines load order) |
| `conflicts` | no | mutually exclusive plugin ids |
| `min_builder` | no | minimum builder version required; a higher-than-current requirement makes the state broken |
| `enabled` | no | defaults to true; `--plugin-enable/--plugin-disable` edit this field directly |

Directory names are restricted too: ASCII letters/digits/`.`/`_`/`-`, at most 64 characters, must not start or end with a dot, and must not be reserved names such as `CON`/`NUL`.

## 5.1 Editor extensions (studio)

An assembly that is already a normal plugin can also contribute to the **Creator Studio** workspace
(`docs/CREATOR_STUDIO.md`). Two interfaces, both in `Contract.cs:176-294` (BCL only, like the rest of the
contract):

```csharp
public interface IEditorPlugin
{
    string EditorId { get; }                 // == INeutraledPlugin.Id (2-64 chars: a-z 0-9 . _ -)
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

Minimal class (the same assembly as an ordinary plugin):

```csharp
public sealed class MyEditorPlugin : PluginBase, IEditorPlugin
{
    public override string Id => "my-plugin";
    public string EditorId => Id;
    public string EditorName => "My editor bits";
    public string EditorVersion => "1.0.0";
    public IReadOnlyList<string> EditorPermissions => new[] { "files.read" };

    public void RegisterEditor(IEditorExtensionHost host)
    {
        host.AddCommand(new EditorCommandDescriptor("my-plugin.hello", "Say hello", "prints a line",
            ctx => "active document: " + ctx.ActiveDocumentTitle));
    }

    public void UnregisterEditor(IEditorExtensionHost host) { }
}
```

Notes:

- **Both interfaces are required.** The studio only inspects assemblies the plugin host has already loaded, and
  only types it can cast to `IEditorPlugin`. `plugin.json` needs no new field; `type` still names the entry class.
- **Callbacks are string/metadata only.** Every delegate receives `EditorWorkspaceContext` (data path, project
  root, chapter, language, active document id/title/kind/dirty, selected resource) and returns a string or
  records. There is no access to the game data model, editor controls or the file system.
- **Registration is transactional and capped by the host.** A throwing `RegisterEditor` rolls back everything
  the plugin added; duplicate contribution keys are skipped with a diagnostic; invalid or duplicate ids are
  rejected; panel text is 120,000 chars max, inspector rows 40 per plugin / 240 total (values clipped at 600
  chars), resource items 1,500 max (title/summary clipped at 300 chars).
- **`EditorPermissions` is declarative**, like the build-side permissions: it is surfaced for display, not
  enforced.
- **Reload is explicit.** The studio menu item reloads plugins and rebuilds the extension registry
  (`UnregisterEditor` is called on the way out). With no studio open, the plugin still loads and its build hooks
  work as usual.
- **Samples**: neither `SampleHello` nor `SampleClock` implements `IEditorPlugin` today; the contract is
  exercised by the `editor-extensions` MER self-test group and described in `docs/PLUGINS.md` §4.1.

## 6. Build, package, install

```
dotnet build sdk\Neutraled.PluginSdk\Neutraled.PluginSdk.csproj -c Release   # build the SDK
dotnet build sdk\samples\SampleHello\SampleHello.csproj -c Release         # sample 1 (copied to plugins\sample-hello\ after the build)
dotnet build sdk\samples\SampleClock\SampleClock.csproj -c Release         # sample 2
powershell -ExecutionPolicy Bypass -File sdk\build-samples.ps1            # runs all three steps above + packaging
```

Manual install: drop `plugin.json` and the plugin DLL into `Neutraled/plugins/<id>/` (directory name = manifest id).
Package it as `.ntlplugin` (it is just a zip with `plugin.json` + the DLL at the root):

```
Compress-Archive -Path <staging>\* -DestinationPath pkg\my-plugin.zip -Force
Move-Item pkg\my-plugin.zip pkg\my-plugin.ntlplugin
```

Note: `Compress-Archive` only accepts a destination name ending in `.zip`; writing `.ntlplugin` directly fails silently (zip first, then rename); you can also use `[IO.Compression.ZipFile]::CreateFromDirectory`.

## 7. Command line

```
ntl-gui.exe --plugin-list                          # list plugins and their state
ntl-gui.exe --plugin-info <id>                     # manifest details + diagnostics
ntl-gui.exe --plugin-enable  <id>
ntl-gui.exe --plugin-disable <id>
ntl-gui.exe --plugin-install <directory|.ntlplugin> [--force]
ntl-gui.exe --plugin-remove  <id> [--force]
ntl-gui.exe --plugin-hooks                         # load all plugins and print the registered hooks
```

## 8. Troubleshooting

| Symptom | Cause / fix |
| --- | --- |
| State `installed` + `entry assembly is missing: X.dll` | the DLL was not built, or its file name differs from `entry` |
| State `broken` + `manifest parse failed: ...` | `plugin.json` is not valid JSON |
| State `broken` + `illegal directory name: ...` | the directory name contains non-ASCII characters or is a reserved name |
| State `broken` + `manifest id does not match the directory name` | make the two match (guards against directory traversal; start/stop is refused) |
| State `broken` + `minimum builder version ...` | `min_builder` is higher than the current builder |
| On load `cannot find a type implementing INeutraledPlugin: X` | `type` is wrong (e.g. mistakenly set to the language name `csharp`), or the type is not `public` |
| On load `cannot instantiate X (a public parameterless constructor is required)` | the type lacks a public parameterless constructor |
| On load `missing required plugin: X (load skipped)` | a plugin in `requires` is not installed or is disabled |
| On load `conflicts with an already loaded plugin: X (load skipped)` | a `conflicts` entry matched |
| `missing permission {0}, refused` in the log | add that permission to `permissions` |

## 9. Versions

- **Host API version**: `Paths.ApiVersion()` = `1.1.1` — this is the value compared against `min_builder`
  (`builder/Paths.cs:114`), and it moves only when the contract surface changes. The product version shown by
  `--version` (`Paths.ProductVersion()`, currently `1.2.1`) is a separate value.
- **SDK package version**: `sdk/Neutraled.PluginSdk/Neutraled.PluginSdk.csproj` `<Version>` = `1.1.0`
  (was `1.0.1`; the editor extension contract is an additive change, so this is a minor bump).
- **SDK assembly version**: `1.0.1.0`, deliberately **not** bumped. The host uses the same `AssemblyVersion`
  (`builder/Neutraled.Builder.csproj`), and plugin DLLs reference `ntl-builder` at compile time; changing it would
  move assembly binding. Keep both at `1.0.1.0` unless you are prepared to rebuild every plugin.
- **Contract change process**: edit the one file, `sdk/Neutraled.PluginSdk/Contract.cs` → rebuild the SDK and
  `ntl-gui.exe` (the host link-compiles the same file) → update the tables here and in `docs/PLUGINS.md`.
  Additive changes are safe for existing plugins; removing or renaming a member is a breaking change and requires
  bumping the host API version.
