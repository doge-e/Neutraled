# sample-hello — the minimal sample plugin

This is the sample plugin shipped with the repository: it logs on load/unload, returns a JSON snippet before deploy, and writes one log line after import.
It demonstrates the minimal loop of the plugin system: **a manifest + a class deriving from `PluginBase` + a DLL compiled against the SDK**.

## Build (the source is here; build output comes back here too)

```
dotnet build sdk\samples\SampleHello\SampleHello.csproj -c Release
```

`sdk/samples/SampleHello/SampleHello.csproj` link-compiles this directory's `SampleHello.cs` via `<Compile Include>`;
after the build, the `CopyPluginToPluginDir` target copies `SampleHello.dll` back here automatically.
You can also build by hand: create a net9.0 class library, reference `sdk/Neutraled.PluginSdk/Neutraled.PluginSdk.csproj` (`Private="false"`), name the DLL `SampleHello.dll` and drop it in this directory.

## Files

| File | Description |
| --- | --- |
| `plugin.json` | plugin manifest (`id` must match the directory name `sample-hello`) |
| `SampleHello.cs` | plugin source: `HelloPlugin : PluginBase` |
| `SampleHello.dll` | build output (generate it with the command above if it is not distributed with the repo) |

## Manifest highlights

```json
{
  "id": "sample-hello",
  "entry": "SampleHello.dll",
  "type": "SampleHello.HelloPlugin",
  "permissions": ["mods.read"],
  "min_builder": "1.0.0"
}
```

- `type` must be the **full name of the entry type** (empty = automatically take the first public type implementing `INeutraledPlugin`).
- `permissions` declares `mods.read`: the sample only reads the mod count, so it needs no write permission.
- Omitting `enabled` means enabled by default; `--plugin-enable/--plugin-disable` write this field.

## Declared hooks

The source has `protected override IReadOnlyList<string> Hooks => new[] { PluginHooks.BeforeDeploy, PluginHooks.AfterImport };`
— on load the host registers and prints them (`register\tsample-hello\tbefore_deploy,after_import`).

## Verification

```
ntl-gui.exe --plugin-list                        # status should be enabled, with no "entry assembly is missing" diagnostic
ntl-gui.exe --plugin-hooks                       # should print [loaded] sample-hello and a register line
ntl-gui.exe --plugin-info sample-hello
ntl-gui.exe --plugin-disable sample-hello        # enabled becomes false in plugin.json
ntl-gui.exe --plugin-enable  sample-hello        # back to true
```

See `sdk/README.md` for the full third-party plugin guide; see `docs/MANAGE.md` section 7, "Plugins and hooks", for management documentation.