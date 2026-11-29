# SampleClock — the second sample plugin

It demonstrates three things beyond `sample-hello`: **declaring multiple hooks, using permission self-checks, and reading/writing Neutraled config**.

```
dotnet build sdk\samples\SampleClock\SampleClock.csproj -c Release
```

The source `SampleClock.cs` and `plugin.json` live in this directory; build output goes to `bin/Release/net9.0/`.
After `dotnet build`, `sdk\build-samples.ps1` can package it into `dist\sample-clock.ntlplugin`.

## Behavior

| Location | Behavior |
| --- | --- |
| Hook declaration | `protected override IReadOnlyList<string> Hooks => new[] { PluginHooks.BeforeDeploy, PluginHooks.AfterDeploy, PluginHooks.BeforeExit };` |
| `OnInit` | after a `HasPermission(PluginPermissions.FilesRead)` self-check, reads config `clock.last` and logs "last record=(…)" |
| `OnHook(before_deploy/after_deploy)` | logs the payload length |
| `OnHook(before_exit)` | after a `HasPermission(PluginPermissions.FilesWrite)` self-check, writes the current time to config `clock.last` |

## Manifest

```json
{
  "id": "sample-clock",
  "entry": "SampleClock.dll",
  "type": "SampleClock.ClockPlugin",
  "permissions": ["files.read", "files.write"],
  "min_builder": "1.0.0"
}
```

## Verification

```
ntl-gui.exe --plugin-install sdk\samples\SampleClock\dist\sample-clock.ntlplugin
ntl-gui.exe --plugin-list                  # enabled; no diagnostics
ntl-gui.exe --plugin-hooks                 # register\tsample-clock\tbefore_deploy,after_deploy,before_exit
ntl-gui.exe --plugin-info sample-clock     # permissions: files.read, files.write
```

See `sdk/README.md` for the full development guide.