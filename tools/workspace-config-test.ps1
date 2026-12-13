<#
.SYNOPSIS
    Task146 P3-R6 Workstream B tests: workspace configuration and environment validation.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodArchiveIo,
    NtlmodWorkspaceModel, NtlmodWorkspace, NtlmodWorkspaceConfig), embeds the repository manifest
    schema, and asserts the Task146 config/environment behaviour with real filesystem fixtures:

      * a missing config.json is a successful, read-only "not configured" result;
      * Save publishes <root>/.ntl/config.json atomically (same-directory temp file, flush to disk,
        length check, move), UTF-8 without BOM, LF, stable key order, deterministic bytes;
      * an existing target is never overwritten unless overwrite:true is passed explicitly;
      * unknown top-level and environment fields are preserved verbatim across a round-trip;
      * corrupt documents (syntax, duplicate keys, wrong types, schemaVersion 2, BOM, non-object)
        map to CFG-* diagnostics with exit 3 and are never rewritten or "repaired";
      * injected failures (publish hook, cleanup hook, target created by the hook, locked target)
        are reported as CFG-WRITE-FAILED / CFG-TARGET-EXISTS / CFG-CLEANUP-FAILED with no residue;
      * environment validation distinguishes Unconfigured/InvalidPath/Inaccessible/Verified using
        only stored paths (no Steam discovery, no disk search, no Data.win read) and writes nothing;
      * root/.ntl shape failures (missing root, root file, junctions, .ntl file) are reported and
        never written through.

    Everything is written below the script's own temporary directory; the repository is never
    modified. Junctions are created with mklink /J; if the platform refuses, the affected checks are
    reported as SKIP with the reason.

    Exit codes: 0 = all checks passed, 1 = check failures, 2 = environment/build failure.

.PARAMETER RepoRoot
    Worktree root. Defaults to the parent of this script's directory.

.PARAMETER Keep
    Keep the temporary build/fixture directory (path is printed).
#>
[CmdletBinding()]
param(
    [string] $RepoRoot,
    [switch] $Keep
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if (-not $RepoRoot) {
    $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
}

$requiredSources = @(
    'builder\JsonText.cs',
    'builder\ProjectFileReader.cs',
    'builder\NtlmodVersion.cs',
    'builder\NtlmodManifest.cs',
    'builder\NtlmodManifestValidation.cs',
    'builder\NtlmodArchiveIo.cs',
    'builder\NtlmodWorkspaceModel.cs',
    'builder\NtlmodWorkspace.cs',
    'builder\NtlmodWorkspaceConfig.cs'
)
foreach ($source in $requiredSources) {
    if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $source))) {
        Write-Output "ERROR: $source not found under $RepoRoot"
        exit 2
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot 'docs\contracts\schemas\ntlmod-manifest.schema.json'))) {
    Write-Output "ERROR: docs\contracts\schemas\ntlmod-manifest.schema.json not found under $RepoRoot"
    exit 2
}

$dotnetPath = $null
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
if ($dotnet) { $dotnetPath = $dotnet.Source }
if (-not $dotnetPath) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path $candidate) { $dotnetPath = $candidate }
}
if (-not $dotnetPath) {
    $candidate = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path $candidate) { $dotnetPath = $candidate }
}
if (-not $dotnetPath) {
    Write-Output 'ERROR: dotnet not found'
    exit 2
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-workspace-config-test-' + [guid]::NewGuid().ToString('N'))
$fixturesRoot = Join-Path $tempRoot 'fixtures'
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>ntl-workspace-config-test</AssemblyName>
    <RootNamespace>NtlWorkspaceConfigTest</RootNamespace>
    <NoWarn>CS8618;CS8600;CS8602;CS8604</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <Compile Include="__REPO_ROOT__\builder\JsonText.cs" />
    <Compile Include="__REPO_ROOT__\builder\ProjectFileReader.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodVersion.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifest.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifestValidation.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodArchiveIo.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCoordination.cs" />
    <Compile Include="__REPO_ROOT__/builder/InstallerPaths.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCandidate.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodWorkspaceModel.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodWorkspace.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodWorkspaceConfig.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>

'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)

    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-workspace-config-test.csproj') -Value $csproj -Encoding UTF8
    $program = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Neutraled.Builder;
using static Neutraled.Builder.NtlmodWorkspaceConfigCodes;
using static Neutraled.Builder.NtlmodWorkspaceConfigLayout;

internal static class Program
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly EnumerationOptions WalkOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
    };

    private static int _checks;
    private static int _failures;
    private static int _skips;
    private static string _root = "";

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok)
        {
            Console.WriteLine("PASS " + label);
        }
        else
        {
            _failures++;
            Console.WriteLine("FAIL " + label + (detail.Length > 0 ? " :: " + detail : ""));
        }
    }

    private static void Skip(string label, string detail)
    {
        _skips++;
        Console.WriteLine("SKIP " + label + " :: " + detail);
    }

    private static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-workspace-config-fixtures");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        _root = root;
        Console.WriteLine("fixtures-root: " + root);
        try
        {
            RunMissingTests();
            RunSaveTests();
            RunOverwriteTests();
            RunUnknownFieldTests();
            RunCorruptTests();
            RunFailureInjectionTests();
            RunRootLayoutTests();
            RunEnvironmentTests();
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION " + ex);
            _failures++;
        }
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ missing configuration

    private static void RunMissingTests()
    {
        var root = NewDir("missing/empty");
        var before = Snapshot(root);
        var load = LoadConfig(root);
        Check(load.ExitCode == 0 && load.Ok && !load.Exists && load.Config is null,
            "missing/load is a successful not-configured result", Dump(load));
        Check(load.Diagnostics.Count == 0, "missing/load has no diagnostics", Codes(load.Diagnostics));
        Check(Snapshot(root) == before, "missing/load writes nothing");
        var environment = NtlmodWorkspaceConfigService.ValidateEnvironment(root);
        Check(environment.Status == NtlmodEnvironmentStatus.Unconfigured && !environment.IsConfigured && !environment.Ok,
            "missing/environment is unconfigured", DumpEnv(environment));
        Check(HasCode(environment, EnvUnconfigured) && environment.NormalizedRoot is null,
            "missing/environment reports CFG-ENV-UNCONFIGURED without a root", DumpEnv(environment));
        Check(Snapshot(root) == before, "missing/environment writes nothing");

        var ntlOnly = NewDir("missing/ntl-only");
        Directory.CreateDirectory(Path.Combine(ntlOnly, ".ntl"));
        var ntlBefore = Snapshot(ntlOnly);
        var ntlLoad = LoadConfig(ntlOnly);
        Check(ntlLoad.ExitCode == 0 && !ntlLoad.Exists && ntlLoad.Config is null,
            "missing/.ntl-only is not configured", Dump(ntlLoad));
        Check(Snapshot(ntlOnly) == ntlBefore, "missing/.ntl-only writes nothing");
    }

    // ------------------------------------------------------------------ save

    private static void RunSaveTests()
    {
        var wsRoot = NewDir("save/ws");
        WriteText(Path.Combine(wsRoot, "workspace.json"),
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-config\",\"displayName\":\"Config WS\"}");
        NewDir("save/ws/mods");
        var openBefore = NtlmodWorkspace.Open(wsRoot);
        Check(openBefore.ExitCode == 0, "save/ws workspace opens before the save", DumpOpen(openBefore));

        var config = new NtlmodWorkspaceConfig
        {
            WorkspaceId = "ws-config",
            DisplayName = "Config WS",
            Environment = new NtlmodWorkspaceEnvironment { Kind = "steam", GameRoot = "C:/Games/Delta" },
        };
        var save = SaveConfig(wsRoot, config);
        Check(save.Ok && save.Created, "save/ok returns ok and reports created", DumpSave(save));
        Check(save.TargetPath == Path.Combine(wsRoot, ".ntl", "config.json"), "save/ok target path", save.TargetPath ?? "<null>");
        Check(save.Diagnostics.Count == 0, "save/ok has no diagnostics", Codes(save.Diagnostics));
        Check(Directory.Exists(Path.Combine(wsRoot, ".ntl")) && File.Exists(Path.Combine(wsRoot, ".ntl", "config.json")),
            "save/ok creates .ntl and config.json");
        Check(TopLevel(Path.Combine(wsRoot, ".ntl")).SequenceEqual(new[] { "config.json" }),
            "save/ok .ntl holds only config.json", string.Join(",", TopLevel(Path.Combine(wsRoot, ".ntl"))));
        Check(TemporaryFiles(Path.Combine(wsRoot, ".ntl")).Length == 0, "save/ok leaves no temporary file");

        var path = Path.Combine(wsRoot, ".ntl", "config.json");
        var bytes = File.ReadAllBytes(path);
        Check(bytes.Length > 0 && bytes[0] == (byte)'{', "save/ok config.json has no BOM");
        Check(Array.IndexOf(bytes, (byte)'\r') < 0, "save/ok config.json uses LF only");
        Check(bytes.Length > 0 && bytes[bytes.Length - 1] == (byte)'\n', "save/ok config.json ends with LF");
        var text = Utf8NoBom.GetString(bytes);
        Check(text.Contains("\"schemaVersion\": 1", StringComparison.Ordinal), "save/ok writes schemaVersion 1", text);
        Check(text.IndexOf("\"schemaVersion\"", StringComparison.Ordinal) < text.IndexOf("\"workspaceId\"", StringComparison.Ordinal)
            && text.IndexOf("\"workspaceId\"", StringComparison.Ordinal) < text.IndexOf("\"displayName\"", StringComparison.Ordinal)
            && text.IndexOf("\"displayName\"", StringComparison.Ordinal) < text.IndexOf("\"environment\"", StringComparison.Ordinal),
            "save/ok top-level key order is stable", text);
        Check(text.IndexOf("\"kind\"", StringComparison.Ordinal) < text.IndexOf("\"gameRoot\"", StringComparison.Ordinal),
            "save/ok environment key order is stable", text);

        var reload = LoadConfig(wsRoot);
        Check(reload.ExitCode == 0 && reload.Exists && reload.Config is not null, "save/ok reload succeeds", Dump(reload));
        var loaded = reload.Config!;
        Check(loaded.SchemaVersion == 1 && loaded.WorkspaceId == "ws-config" && loaded.DisplayName == "Config WS",
            "save/ok reload keeps identity fields", (loaded.WorkspaceId ?? "<null>") + " / " + (loaded.DisplayName ?? "<null>"));
        Check(loaded.Environment is not null && loaded.Environment.Kind == "steam" && loaded.Environment.GameRoot == "C:/Games/Delta",
            "save/ok reload keeps the environment");

        var openAfter = NtlmodWorkspace.Open(wsRoot);
        Check(openAfter.ExitCode == 0 && openAfter.ErrorCount == openBefore.ErrorCount,
            "save/ws workspace still opens with no new errors", DumpOpen(openAfter));
        Check(openAfter.Diagnostics.Count == openBefore.Diagnostics.Count,
            "save/ws adds no workspace diagnostics", Codes(openAfter.Diagnostics));
        Check(!openAfter.UnknownTopLevelEntries.Any(name => string.Equals(name, ".ntl", StringComparison.Ordinal)),
            "save/ws .ntl is a known top-level entry", string.Join(",", openAfter.UnknownTopLevelEntries));
        Check(openAfter.Metadata is not null && openAfter.Metadata.WorkspaceId == "ws-config",
            "save/ws workspace metadata is unchanged");

        // Deterministic content: the same model saved twice is byte-identical.
        var stableRoot = NewDir("save/stable");
        var firstSave = SaveConfig(stableRoot, ConfigFor("ws-stable", "Stable"));
        Check(firstSave.Ok && firstSave.Created, "save/stable first save is ok", DumpSave(firstSave));
        var stablePath = Path.Combine(stableRoot, ".ntl", "config.json");
        var stableBytes = File.ReadAllBytes(stablePath);
        var secondSave = SaveConfig(stableRoot, ConfigFor("ws-stable", "Stable"), overwrite: true);
        Check(secondSave.Ok && !secondSave.Created, "save/stable second save is ok and not created", DumpSave(secondSave));
        Check(File.ReadAllBytes(stablePath).SequenceEqual(stableBytes), "save/stable identical input produces identical bytes");
        Check(TemporaryFiles(Path.Combine(stableRoot, ".ntl")).Length == 0, "save/stable leaves no temporary file");

        var plainRoot = NewDir("save/plain");
        var plainSave = SaveConfig(plainRoot, ConfigFor("ws-plain", "Plain"));
        Check(plainSave.Ok, "save/plain is ok", DumpSave(plainSave));
        var plainText = File.ReadAllText(Path.Combine(plainRoot, ".ntl", "config.json"));
        Check(!plainText.Contains("\"environment\"", StringComparison.Ordinal), "save/plain does not invent an environment", plainText);
    }

    // ------------------------------------------------------------------ overwrite policy

    private static void RunOverwriteTests()
    {
        var root = NewDir("overwrite/ws");
        var first = SaveConfig(root, ConfigFor("ws-overwrite", "First"));
        Check(first.Ok && first.Created, "overwrite/first save is ok", DumpSave(first));
        var path = Path.Combine(root, ".ntl", "config.json");
        var firstBytes = File.ReadAllBytes(path);
        var firstSha = Sha(path);

        var refused = SaveConfig(root, ConfigFor("ws-overwrite", "Second"));
        Check(!refused.Ok && HasCode(refused, TargetExists), "overwrite/refused reports CFG-TARGET-EXISTS", DumpSave(refused));
        Check(File.ReadAllBytes(path).SequenceEqual(firstBytes) && Sha(path) == firstSha,
            "overwrite/refused keeps the original bytes");
        Check(TemporaryFiles(Path.Combine(root, ".ntl")).Length == 0, "overwrite/refused leaves no temporary file");
        Check(LoadConfig(root).Config?.DisplayName == "First", "overwrite/refused keeps the original model");

        var replaced = SaveConfig(root, ConfigFor("ws-overwrite", "Second"), overwrite: true);
        Check(replaced.Ok && !replaced.Created, "overwrite/replaced save is ok and not created", DumpSave(replaced));
        Check(Sha(path) != firstSha, "overwrite/replaced replaces the bytes");
        var replacedText = File.ReadAllText(path);
        Check(!replacedText.Contains("\"First\"", StringComparison.Ordinal)
            && replacedText.Contains("\"Second\"", StringComparison.Ordinal),
            "overwrite/replaced replaces the explicit value", replacedText);
        Check(LoadConfig(root).Config?.DisplayName == "Second", "overwrite/replaced reloads the new model");
        Check(TemporaryFiles(Path.Combine(root, ".ntl")).Length == 0, "overwrite/replaced leaves no temporary file");
    }

    // ------------------------------------------------------------------ unknown fields

    private static void RunUnknownFieldTests()
    {
        var root = NewDir("unknown/ws");
        Directory.CreateDirectory(Path.Combine(root, ".ntl"));
        var path = Path.Combine(root, ".ntl", "config.json");
        WriteText(path,
            "{\"schemaVersion\":1,\"workspaceId\":\"ws-unknown\",\"displayName\":\"Unknown\","
            + "\"extraTop\":{\"nested\":[1,2,3],\"flag\":true},\"customNumber\":42,\"customText\":\"kept\","
            + "\"environment\":{\"kind\":\"custom\",\"gameRoot\":\"C:/Games/Test\",\"unknownEnv\":\"x\"}}");

        var load = LoadConfig(root);
        Check(load.ExitCode == 0 && load.Config is not null, "unknown/load succeeds", Dump(load));
        var config = load.Config!;
        Check(config.UnknownFields.Count == 3, "unknown/three top-level fields", string.Join(",", config.UnknownFields.Keys));
        Check(config.UnknownFields.TryGetValue("customNumber", out var rawNumber) && rawNumber == "42",
            "unknown/number preserves compact JSON", rawNumber ?? "<missing>");
        Check(config.UnknownFields.TryGetValue("customText", out var rawText) && rawText == "\"kept\"",
            "unknown/string preserves compact JSON", rawText ?? "<missing>");
        Check(config.UnknownFields.TryGetValue("extraTop", out var rawTop) && rawTop == "{\"nested\":[1,2,3],\"flag\":true}",
            "unknown/object preserves compact JSON", rawTop ?? "<missing>");
        Check(config.Environment is not null && config.Environment.UnknownFields.Count == 1
            && config.Environment.UnknownFields.TryGetValue("unknownEnv", out var rawEnv) && rawEnv == "\"x\"",
            "unknown/nested environment field is preserved");
        Check(CountCode(load.Diagnostics, UnknownFieldKept) == 4
            && load.Diagnostics.Where(d => string.Equals(d.Code, UnknownFieldKept, StringComparison.Ordinal))
                .All(d => d.Severity == NtlmodWorkspaceConfigSeverity.Info),
            "unknown/four informational CFG-UNKNOWN-FIELD-KEPT diagnostics", Codes(load.Diagnostics));

        var save = SaveConfig(root, config, overwrite: true);
        Check(save.Ok, "unknown/save succeeds", DumpSave(save));
        var savedText = File.ReadAllText(path);
        Check(savedText.Contains("\"extraTop\"", StringComparison.Ordinal)
            && savedText.Contains("\"nested\"", StringComparison.Ordinal)
            && savedText.Contains("\"unknownEnv\": \"x\"", StringComparison.Ordinal),
            "unknown/fields survive the save", savedText);
        var order = new[] { "\"customNumber\"", "\"customText\"", "\"extraTop\"" }
            .Select(key => savedText.IndexOf(key, StringComparison.Ordinal)).ToArray();
        Check(order.All(index => index >= 0) && order[0] < order[1] && order[1] < order[2],
            "unknown/fields are written in ordinal key order", string.Join(",", order));
        var reload = LoadConfig(root);
        Check(reload.Config is not null && reload.Config.UnknownFields.Count == 3
            && reload.Config.UnknownFields.TryGetValue("extraTop", out var roundTripTop)
            && roundTripTop == "{\"nested\":[1,2,3],\"flag\":true}",
            "unknown/round-trip preserves semantics", Dump(reload));
        Check(reload.Config?.Environment is not null
            && reload.Config.Environment.UnknownFields.TryGetValue("unknownEnv", out var roundTripEnv)
            && roundTripEnv == "\"x\"",
            "unknown/nested environment round-trip");
    }

    // ------------------------------------------------------------------ corrupt documents

    private static void RunCorruptTests()
    {
        var cases = new (string Name, string Code, byte[] Bytes)[]
        {
            ("syntax", Parse, Utf8NoBom.GetBytes("{\"schemaVersion\":1,")),
            ("duplicate", DuplicateKey, Utf8NoBom.GetBytes("{\"schemaVersion\":1,\"workspaceId\":\"a\",\"workspaceId\":\"b\"}")),
            ("type", FieldType, Utf8NoBom.GetBytes("{\"schemaVersion\":1,\"displayName\":42}")),
            ("version", VersionUnsupported, Utf8NoBom.GetBytes("{\"schemaVersion\":2}")),
            ("root-array", FieldType, Utf8NoBom.GetBytes("[{\"schemaVersion\":1}]")),
            ("empty", Parse, Array.Empty<byte>()),
            ("bom", Bom, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Utf8NoBom.GetBytes("{\"schemaVersion\":1}")).ToArray()),
        };

        foreach (var item in cases)
        {
            var root = NewDir("corrupt/" + item.Name);
            Directory.CreateDirectory(Path.Combine(root, ".ntl"));
            var path = Path.Combine(root, ".ntl", "config.json");
            File.WriteAllBytes(path, item.Bytes);
            var before = File.ReadAllBytes(path);
            var load = LoadConfig(root);
            Check(!load.Ok && load.ExitCode == 3 && load.Config is null && HasCode(load, item.Code),
                "corrupt/" + item.Name + " is rejected with " + item.Code, Dump(load));
            Check(File.ReadAllBytes(path).SequenceEqual(before),
                "corrupt/" + item.Name + " is left untouched");
        }

        var directoryRoot = NewDir("corrupt/config-is-directory");
        Directory.CreateDirectory(Path.Combine(directoryRoot, ".ntl", "config.json"));
        var directoryLoad = LoadConfig(directoryRoot);
        Check(!directoryLoad.Ok && directoryLoad.ExitCode == 3 && HasCode(directoryLoad, NotFile),
            "corrupt/config-directory reports CFG-NOT-FILE", Dump(directoryLoad));

        var repairRoot = NewDir("corrupt/no-repair");
        Directory.CreateDirectory(Path.Combine(repairRoot, ".ntl"));
        var repairPath = Path.Combine(repairRoot, ".ntl", "config.json");
        WriteText(repairPath, "{ broken");
        var repairBytes = File.ReadAllBytes(repairPath);
        var repairSave = SaveConfig(repairRoot, ConfigFor("ws-repair", "Repair"));
        Check(!repairSave.Ok && HasCode(repairSave, TargetExists),
            "corrupt/save refuses to replace a corrupt file", DumpSave(repairSave));
        Check(File.ReadAllBytes(repairPath).SequenceEqual(repairBytes),
            "corrupt/save leaves the corrupt bytes untouched");
    }

    // ------------------------------------------------------------------ failure injection

    private static void RunFailureInjectionTests()
    {
        var throwRoot = NewDir("inject/throw");
        var throwTarget = NtlmodWorkspaceConfigLayout.TargetPath(throwRoot);
        string? seenTemporary = null;
        NtlmodWorkspaceConfigService.OnBeforePublish = temporary =>
        {
            seenTemporary = temporary;
            throw new InvalidOperationException("injected publish failure");
        };
        var thrown = SaveConfig(throwRoot, ConfigFor("ws-throw", "Throw"));
        NtlmodWorkspaceConfigService.OnBeforePublish = null;
        Check(!thrown.Ok && HasCode(thrown, WriteFailed), "inject/throw reports CFG-WRITE-FAILED", DumpSave(thrown));
        Check(!File.Exists(throwTarget) && !Directory.Exists(Path.Combine(throwRoot, ".ntl")),
            "inject/throw leaves neither the target nor the created .ntl");
        Check(seenTemporary is not null
            && Path.GetDirectoryName(seenTemporary) == Path.Combine(throwRoot, ".ntl")
            && Path.GetFileName(seenTemporary).StartsWith(NtlmodWorkspaceLayout.TemporaryFilePrefix, StringComparison.Ordinal)
            && !File.Exists(seenTemporary),
            "inject/throw used and removed a same-directory temporary file", seenTemporary ?? "<null>");

        var raceRoot = NewDir("inject/race");
        var raceTarget = NtlmodWorkspaceConfigLayout.TargetPath(raceRoot);
        NtlmodWorkspaceConfigService.OnBeforePublish = _ =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(raceTarget)!);
            File.WriteAllText(raceTarget, "sentinel", Utf8NoBom);
        };
        var raced = SaveConfig(raceRoot, ConfigFor("ws-race", "Race"));
        NtlmodWorkspaceConfigService.OnBeforePublish = null;
        Check(!raced.Ok && HasCode(raced, TargetExists), "inject/race reports CFG-TARGET-EXISTS", DumpSave(raced));
        Check(File.Exists(raceTarget) && File.ReadAllText(raceTarget) == "sentinel",
            "inject/race keeps the target created by the hook");
        Check(TemporaryFiles(Path.Combine(raceRoot, ".ntl")).Length == 0, "inject/race leaves no temporary file");

        var lockRoot = NewDir("inject/locked");
        var lockTarget = NtlmodWorkspaceConfigLayout.TargetPath(lockRoot);
        SaveConfig(lockRoot, ConfigFor("ws-lock", "Locked One"));
        var lockBytes = File.ReadAllBytes(lockTarget);
        var lockHeld = false;
        NtlmodConfigWriteResult lockedSave;
        using (var stream = new FileStream(lockTarget, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lockHeld = true;
            lockedSave = SaveConfig(lockRoot, ConfigFor("ws-lock", "Locked Two"), overwrite: true);
        }
        Check(lockHeld && !lockedSave.Ok && HasCode(lockedSave, WriteFailed),
            "inject/locked reports CFG-WRITE-FAILED while the target is locked", DumpSave(lockedSave));
        Check(File.ReadAllBytes(lockTarget).SequenceEqual(lockBytes), "inject/locked keeps the original bytes");
        Check(TemporaryFiles(Path.Combine(lockRoot, ".ntl")).Length == 0, "inject/locked leaves no temporary file");
        Check(LoadConfig(lockRoot).Config?.DisplayName == "Locked One", "inject/locked reload keeps the original content");

        var cleanupRoot = NewDir("inject/cleanup");
        NtlmodWorkspaceConfigService.OnBeforePublish = _ => throw new InvalidOperationException("injected publish failure");
        NtlmodWorkspaceConfigService.OnBeforeCleanup = _ => throw new InvalidOperationException("injected cleanup failure");
        var cleaned = SaveConfig(cleanupRoot, ConfigFor("ws-cleanup", "Cleanup"));
        NtlmodWorkspaceConfigService.OnBeforePublish = null;
        NtlmodWorkspaceConfigService.OnBeforeCleanup = null;
        Check(!cleaned.Ok && HasCode(cleaned, WriteFailed), "inject/cleanup reports CFG-WRITE-FAILED", DumpSave(cleaned));
        Check(HasCode(cleaned, CleanupFailed), "inject/cleanup reports CFG-CLEANUP-FAILED", Codes(cleaned.Diagnostics));
        Check(TemporaryFiles(Path.Combine(cleanupRoot, ".ntl")).Length == 0, "inject/cleanup still removes the temporary file");

        string? tampered = null;
        NtlmodWorkspaceConfigService.OnBeforePublish = temporary =>
        {
            tampered = temporary;
            File.WriteAllText(temporary, "tampered", Utf8NoBom);
        };
        try
        {
            var rejected = SaveConfig(lockRoot, ConfigFor("ws-lock", "Changed"), overwrite: true);
            Check(!rejected.Ok && HasCode(rejected, WriteFailed)
                && File.ReadAllBytes(lockTarget).SequenceEqual(lockBytes),
                "inject/tamper rejected before replace", DumpSave(rejected));
            Check(HasCode(rejected, CleanupFailed) && tampered != null && File.Exists(tampered)
                && File.ReadAllText(tampered) == "tampered",
                "inject/tamper preserved unknown bytes", DumpSave(rejected));
        }
        finally
        {
            NtlmodWorkspaceConfigService.OnBeforePublish = null;
        }

        var recoveredRoot = NewDir("inject/recovered");
        var recovered = SaveConfig(recoveredRoot, ConfigFor("ws-recovered", "Recovered"));
        Check(recovered.Ok && recovered.Diagnostics.Count == 0, "inject/recovered normal save works after the hooks", DumpSave(recovered));
    }

    // ------------------------------------------------------------------ root and .ntl layout

    private static void RunRootLayoutTests()
    {
        var missingRoot = P("root/missing");
        var saveMissing = SaveConfig(missingRoot, ConfigFor("ws-missing", "Missing"));
        Check(!saveMissing.Ok && HasCode(saveMissing, RootMissing) && saveMissing.TargetPath is null,
            "root/missing save reports CFG-ROOT-MISSING", DumpSave(saveMissing));
        Check(!Directory.Exists(missingRoot), "root/missing is never created");
        Check(HasCode(LoadConfig(missingRoot), RootMissing), "root/missing load reports CFG-ROOT-MISSING");

        NewDir("root/file-parent");
        var rootFile = P("root/file-parent/root-file");
        WriteText(rootFile, "not a directory");
        var saveRootFile = SaveConfig(rootFile, ConfigFor("ws-root-file", "Root File"));
        Check(!saveRootFile.Ok && HasCode(saveRootFile, RootNotDirectory),
            "root/file save reports CFG-ROOT-NOT-DIRECTORY", DumpSave(saveRootFile));
        Check(HasCode(LoadConfig(rootFile), RootNotDirectory), "root/file load reports CFG-ROOT-NOT-DIRECTORY");

        var junctionTarget = NewDir("root/junction-target");
        var junctionRoot = P("root/junction-root");
        if (TryJunction(junctionRoot, junctionTarget, out var junctionMessage))
        {
            var targetBefore = Snapshot(junctionTarget);
            var saveJunction = SaveConfig(junctionRoot, ConfigFor("ws-junction", "Junction"));
            Check(!saveJunction.Ok && HasCode(saveJunction, RootReparse),
                "root/junction save reports CFG-ROOT-REPARSE", DumpSave(saveJunction));
            Check(Snapshot(junctionTarget) == targetBefore, "root/junction is never written through");
            Check(HasCode(LoadConfig(junctionRoot), RootReparse), "root/junction load reports CFG-ROOT-REPARSE");
        }
        else
        {
            Skip("root/junction save reports CFG-ROOT-REPARSE", "mklink /J failed: " + junctionMessage);
            Skip("root/junction is never written through", "mklink /J failed: " + junctionMessage);
            Skip("root/junction load reports CFG-ROOT-REPARSE", "mklink /J failed: " + junctionMessage);
        }

        var ntlFileRoot = NewDir("root/ntl-file");
        var ntlFilePath = Path.Combine(ntlFileRoot, ".ntl");
        WriteText(ntlFilePath, "not a directory");
        var ntlFileBytes = File.ReadAllBytes(ntlFilePath);
        var saveNtlFile = SaveConfig(ntlFileRoot, ConfigFor("ws-ntl-file", "Ntl File"));
        Check(!saveNtlFile.Ok && HasCode(saveNtlFile, NotFile),
            "root/.ntl-file save reports CFG-NOT-FILE", DumpSave(saveNtlFile));
        Check(File.ReadAllBytes(ntlFilePath).SequenceEqual(ntlFileBytes), "root/.ntl-file is not written through");
        Check(HasCode(LoadConfig(ntlFileRoot), NotFile), "root/.ntl-file load reports CFG-NOT-FILE");

        var ntlJunctionTarget = NewDir("root/ntl-junction-target");
        var ntlJunctionRoot = NewDir("root/ntl-junction");
        if (TryJunction(Path.Combine(ntlJunctionRoot, ".ntl"), ntlJunctionTarget, out var ntlJunctionMessage))
        {
            var externalBefore = Snapshot(ntlJunctionTarget);
            var saveNtlJunction = SaveConfig(ntlJunctionRoot, ConfigFor("ws-ntl-junction", "Ntl Junction"));
            Check(!saveNtlJunction.Ok && HasCode(saveNtlJunction, Reparse),
                "root/.ntl-junction save reports CFG-REPARSE", DumpSave(saveNtlJunction));
            Check(Snapshot(ntlJunctionTarget) == externalBefore, "root/.ntl-junction is never written through");
            Check(HasCode(LoadConfig(ntlJunctionRoot), Reparse), "root/.ntl-junction load reports CFG-REPARSE");
        }
        else
        {
            Skip("root/.ntl-junction save reports CFG-REPARSE", "mklink /J failed: " + ntlJunctionMessage);
            Skip("root/.ntl-junction is never written through", "mklink /J failed: " + ntlJunctionMessage);
            Skip("root/.ntl-junction load reports CFG-REPARSE", "mklink /J failed: " + ntlJunctionMessage);
        }
    }

    // ------------------------------------------------------------------ environment

    private static void RunEnvironmentTests()
    {
        var emptyRoot = NewDir("env/empty");
        var noEnvRoot = NewDir("env/no-environment");
        SaveConfig(noEnvRoot, ConfigFor("ws-no-env", "No Env"));

        var allEmptyRoot = NewDir("env/all-empty-handwritten");
        Directory.CreateDirectory(Path.Combine(allEmptyRoot, ".ntl"));
        WriteText(Path.Combine(allEmptyRoot, ".ntl", "config.json"), "{\"schemaVersion\":1,\"environment\":{}}");

        var relativeRoot = MakeEnvironmentRoot("env/relative", "custom", "relative/path");
        var parentRoot = MakeEnvironmentRoot("env/parent", "custom", "C:/Games/../Delta");
        var uncRoot = MakeEnvironmentRoot("env/unc", "custom", @"\\localhost\share");
        var badKindRoot = MakeEnvironmentRoot("env/bad-kind", "epic", NewDir("env/bad-kind-target"));
        var emptyKindRoot = MakeEnvironmentRoot("env/empty-kind", "", NewDir("env/empty-kind-target"));
        var missingRoot = MakeEnvironmentRoot("env/missing-path", "custom", Path.Combine(_root, "env", "does-not-exist"));
        var fileTarget = Path.Combine(NewDir("env/file-target"), "data.bin");
        WriteText(fileTarget, "x");
        var fileRoot = MakeEnvironmentRoot("env/file-root", "custom", fileTarget);
        var realRoot = NewDir("env/real");
        var dataWinFile = Path.Combine(realRoot, "data.win");
        WriteText(dataWinFile, "fake");
        var dataWinMissingRoot = MakeEnvironmentRoot("env/datawin-missing", "custom", realRoot, Path.Combine(realRoot, "nope.win"));
        var dataWinDir = NewDir("env/datawin-dir");
        var dataWinDirRoot = MakeEnvironmentRoot("env/datawin-dir-root", "custom", realRoot, dataWinDir);
        var verifiedRoot = MakeEnvironmentRoot("env/verified", "custom", realRoot);
        var verifiedDataWinRoot = MakeEnvironmentRoot("env/verified-datawin", "steam", realRoot, dataWinFile);
        var junctionReal = NewDir("env/junction-real");
        var junctionLink = P("env/junction-link");
        var hasJunction = TryJunction(junctionLink, junctionReal, out var junctionMessage);
        var junctionRoot = hasJunction ? MakeEnvironmentRoot("env/junction", "custom", junctionLink) : null;

        var before = Snapshot(_root);

        var empty = NtlmodWorkspaceConfigService.ValidateEnvironment(emptyRoot);
        Check(empty.Status == NtlmodEnvironmentStatus.Unconfigured && !empty.IsConfigured && !empty.Ok,
            "environment/unconfigured status and flags", DumpEnv(empty));
        Check(HasCode(empty, EnvUnconfigured) && empty.NormalizedRoot is null,
            "environment/unconfigured reports CFG-ENV-UNCONFIGURED", DumpEnv(empty));

        var noEnv = NtlmodWorkspaceConfigService.ValidateEnvironment(noEnvRoot);
        Check(noEnv.Status == NtlmodEnvironmentStatus.Unconfigured && HasCode(noEnv, EnvUnconfigured),
            "environment/absent object is unconfigured", DumpEnv(noEnv));

        var allEmpty = NtlmodWorkspaceConfigService.ValidateEnvironment(allEmptyRoot);
        Check(allEmpty.Status == NtlmodEnvironmentStatus.Unconfigured && HasCode(allEmpty, EnvUnconfigured),
            "environment/empty object is unconfigured", DumpEnv(allEmpty));

        var relative = NtlmodWorkspaceConfigService.ValidateEnvironment(relativeRoot);
        Check(relative.Status == NtlmodEnvironmentStatus.InvalidPath && HasCode(relative, EnvInvalidPath),
            "environment/relative path is invalid", DumpEnv(relative));

        var parent = NtlmodWorkspaceConfigService.ValidateEnvironment(parentRoot);
        Check(parent.Status == NtlmodEnvironmentStatus.InvalidPath && HasCode(parent, EnvInvalidPath),
            "environment/parent-dir path is invalid", DumpEnv(parent));

        var unc = NtlmodWorkspaceConfigService.ValidateEnvironment(uncRoot);
        Check(unc.Status == NtlmodEnvironmentStatus.InvalidPath && HasCode(unc, EnvInvalidPath),
            "environment/UNC path is invalid", DumpEnv(unc));

        var badKind = NtlmodWorkspaceConfigService.ValidateEnvironment(badKindRoot);
        Check(badKind.Status == NtlmodEnvironmentStatus.InvalidPath && HasCode(badKind, EnvInvalidPath),
            "environment/unknown kind is invalid", DumpEnv(badKind));

        var emptyKind = NtlmodWorkspaceConfigService.ValidateEnvironment(emptyKindRoot);
        Check(emptyKind.Status == NtlmodEnvironmentStatus.InvalidPath && HasCode(emptyKind, EnvInvalidPath),
            "environment/empty kind is invalid", DumpEnv(emptyKind));

        var missing = NtlmodWorkspaceConfigService.ValidateEnvironment(missingRoot);
        Check(missing.Status == NtlmodEnvironmentStatus.Inaccessible && missing.IsConfigured,
            "environment/missing path is inaccessible", DumpEnv(missing));
        Check(HasCode(missing, EnvInaccessible), "environment/missing path reports CFG-ENV-INACCESSIBLE", Codes(missing.Diagnostics));

        var file = NtlmodWorkspaceConfigService.ValidateEnvironment(fileRoot);
        Check(file.Status == NtlmodEnvironmentStatus.Inaccessible && HasCode(file, EnvInaccessible),
            "environment/file gameRoot is inaccessible", DumpEnv(file));

        if (hasJunction && junctionRoot is not null)
        {
            var junction = NtlmodWorkspaceConfigService.ValidateEnvironment(junctionRoot);
            Check(junction.Status == NtlmodEnvironmentStatus.Inaccessible && HasCode(junction, EnvInaccessible),
                "environment/junction gameRoot is inaccessible", DumpEnv(junction));
        }
        else
        {
            Skip("environment/junction gameRoot is inaccessible", "mklink /J failed: " + (junctionMessage ?? "unknown"));
        }

        var dataWinMissing = NtlmodWorkspaceConfigService.ValidateEnvironment(dataWinMissingRoot);
        Check(dataWinMissing.Status == NtlmodEnvironmentStatus.Inaccessible && HasCode(dataWinMissing, EnvInaccessible),
            "environment/missing dataWin is inaccessible", DumpEnv(dataWinMissing));

        var dataWinDirectory = NtlmodWorkspaceConfigService.ValidateEnvironment(dataWinDirRoot);
        Check(dataWinDirectory.Status == NtlmodEnvironmentStatus.Inaccessible && HasCode(dataWinDirectory, EnvInaccessible),
            "environment/directory dataWin is inaccessible", DumpEnv(dataWinDirectory));

        var verified = NtlmodWorkspaceConfigService.ValidateEnvironment(verifiedRoot);
        Check(verified.Status == NtlmodEnvironmentStatus.Verified && verified.Ok && verified.IsConfigured,
            "environment/real directory is verified", DumpEnv(verified));
        var expectedRoot = NtlmodArchivePaths.NormalizeRoot(realRoot);
        Check(verified.NormalizedRoot == expectedRoot && HasCode(verified, EnvVerified),
            "environment/verified normalizes the root and reports CFG-ENV-VERIFIED", verified.NormalizedRoot ?? "<null>");

        var verifiedDataWin = NtlmodWorkspaceConfigService.ValidateEnvironment(verifiedDataWinRoot);
        Check(verifiedDataWin.Status == NtlmodEnvironmentStatus.Verified && verifiedDataWin.NormalizedRoot == expectedRoot,
            "environment/steam label plus a real dataWin is verified", DumpEnv(verifiedDataWin));

        Check(Snapshot(_root) == before, "environment/validation is read-only over the whole fixture tree");
    }

    // ------------------------------------------------------------------ fixtures and helpers

    private static NtlmodWorkspaceConfig ConfigFor(string? workspaceId, string? displayName)
        => new() { WorkspaceId = workspaceId, DisplayName = displayName };

    private static string MakeEnvironmentRoot(string relative, string kind, string? gameRoot, string? dataWin = null)
    {
        var root = NewDir(relative);
        var config = new NtlmodWorkspaceConfig
        {
            WorkspaceId = "ws-" + relative.Replace('/', '-'),
            DisplayName = "Environment " + relative,
            Environment = new NtlmodWorkspaceEnvironment { Kind = kind, GameRoot = gameRoot, DataWin = dataWin },
        };
        var save = SaveConfig(root, config);
        if (!save.Ok)
            throw new InvalidOperationException("environment fixture save failed for " + relative + ": " + Codes(save.Diagnostics));
        return root;
    }

    private static NtlmodConfigLoadResult LoadConfig(string root) => NtlmodWorkspaceConfigService.Load(root);

    private static NtlmodConfigWriteResult SaveConfig(string root, NtlmodWorkspaceConfig config, bool overwrite = false)
        => NtlmodWorkspaceConfigService.Save(root, config, overwrite);

    private static string P(string relative)
        => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string NewDir(string relative)
    {
        var path = P(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteText(string path, string text) => File.WriteAllText(path, text, Utf8NoBom);

    private static string Sha(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Snapshot(string root)
    {
        if (!Directory.Exists(root)) return "<missing>";
        var lines = new List<string>();
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", WalkOptions))
        {
            var relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
            if (entry is DirectoryInfo)
            {
                lines.Add("D " + relative);
            }
            else
            {
                lines.Add("F " + relative + " " + ((FileInfo)entry).Length + " " + Sha(entry.FullName));
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    private static string[] TemporaryFiles(string directory)
        => Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, NtlmodWorkspaceLayout.TemporaryFilePrefix + "*", SearchOption.TopDirectoryOnly).ToArray()
            : Array.Empty<string>();

    private static string[] TopLevel(string directory)
        => Directory.Exists(directory)
            ? Directory.EnumerateFileSystemEntries(directory).Select(path => Path.GetFileName(path) ?? "")
                .OrderBy(name => name, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

    private static bool HasCode(IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> diagnostics, string code)
        => diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static bool HasCode(NtlmodConfigLoadResult result, string code) => HasCode(result.Diagnostics, code);
    private static bool HasCode(NtlmodConfigWriteResult result, string code) => HasCode(result.Diagnostics, code);
    private static bool HasCode(NtlmodEnvironmentValidation result, string code) => HasCode(result.Diagnostics, code);

    private static int CountCode(IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> diagnostics, string code)
        => diagnostics.Count(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static string Codes(IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> diagnostics)
        => string.Join(",", diagnostics.Select(d => d.Code));

    private static string Codes(IReadOnlyList<NtlmodWorkspaceDiagnostic> diagnostics)
        => string.Join(",", diagnostics.Select(d => d.Code));

    private static string Dump(NtlmodConfigLoadResult result)
        => "exit=" + result.ExitCode + " ok=" + result.Ok + " exists=" + result.Exists
           + " config=" + (result.Config is not null) + " codes=[" + Codes(result.Diagnostics) + "]";

    private static string DumpSave(NtlmodConfigWriteResult result)
        => "ok=" + result.Ok + " created=" + result.Created + " target=" + (result.TargetPath ?? "<null>")
           + " codes=[" + Codes(result.Diagnostics) + "]";

    private static string DumpEnv(NtlmodEnvironmentValidation validation)
        => "status=" + validation.Status + " configured=" + validation.IsConfigured + " ok=" + validation.Ok
           + " problem=" + (validation.Problem ?? "<none>") + " codes=[" + Codes(validation.Diagnostics) + "]";

    private static string DumpOpen(NtlmodWorkspaceOpenResult result)
        => "exit=" + result.ExitCode + " errors=" + result.ErrorCount + " unknown=["
           + string.Join(",", result.UnknownTopLevelEntries) + "] codes=[" + Codes(result.Diagnostics) + "]";

    private static string Quote(string path) => "\"" + path + "\"";

    private static int RunCmd(string arguments, out string output)
    {
        var startInfo = new ProcessStartInfo("cmd.exe", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(startInfo)!;
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        output = (standardOutput + " " + standardError).Trim();
        return process.ExitCode;
    }

    private static bool TryJunction(string linkPath, string targetPath, out string message)
    {
        var exit = RunCmd("/c mklink /J " + Quote(linkPath) + " " + Quote(targetPath), out message);
        return exit == 0 && Directory.Exists(linkPath);
    }
}

'@
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $buildOutput = & $dotnetPath build (Join-Path $tempRoot 'ntl-workspace-config-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-workspace-config-test.dll'
    if (-not (Test-Path $dll)) {
        Write-Output "ERROR: build output not found at $dll"
        exit 2
    }

    $ErrorActionPreference = 'Continue'
    $runOutput = & $dotnetPath $dll $fixturesRoot 2>&1 | ForEach-Object { $_.ToString() }
    $runExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'

    $runOutput | ForEach-Object { Write-Output $_ }
    $passCount = (@($runOutput | Where-Object { $_ -like 'PASS *' })).Count
    $failCount = (@($runOutput | Where-Object { $_ -like 'FAIL *' })).Count
    $skipCount = (@($runOutput | Where-Object { $_ -like 'SKIP *' })).Count
    $resultLine = $runOutput | Where-Object { $_ -like 'RESULT: *' } | Select-Object -Last 1

    if (-not $resultLine) {
        Write-Output "RESULT: FAIL no-result-line pass=$passCount fail=$failCount skip=$skipCount"
        exit 1
    }
    Write-Output "EXIT=$runExit PASS=$passCount FAIL=$failCount SKIP=$skipCount"
    if ($runExit -ne 0) { exit 1 }
    exit 0
}
finally {
    if ($Keep) {
        Write-Output "kept: $tempRoot"
    }
    elseif (Test-Path $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
