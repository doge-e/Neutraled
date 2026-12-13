<#
.SYNOPSIS
  Tests the Task147 workspace/mod version management service.

.DESCRIPTION
  Builds a throwaway console harness that links the production builder sources
  (JSON text, project file reader, SemVer, manifest reader + validation, archive
  IO, workspace model/reader, version manager) and runs functional checks for
  workspace schema support, the migration registry, migration validation, mod
  manifest version inspection, atomic workspace.json writes, fault injection and
  read-only behaviour.

  Fixtures live entirely under a temporary directory. The script exits 0 when
  every check passes, 1 when a check fails, and 2 on a setup/build failure.

.PARAMETER RepoRoot
  Repository root. Defaults to the parent directory of this script.

.PARAMETER Keep
  Keep the temporary directory (prints its path) instead of deleting it.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot,
    [switch]$Keep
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
    'builder\NtlmodVersionManager.cs'
)

foreach ($source in $requiredSources) {
    if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $source))) {
        Write-Output "ERROR: $source not found under $RepoRoot"
        exit 2
    }
}

$schemaPath = Join-Path $RepoRoot 'docs\contracts\schemas\ntlmod-manifest.schema.json'
if (-not (Test-Path -LiteralPath $schemaPath)) {
    Write-Output "ERROR: docs\contracts\schemas\ntlmod-manifest.schema.json not found under $RepoRoot"
    exit 2
}

$dotnetPath = $null
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCommand) {
    $dotnetPath = $dotnetCommand.Source
}
if (-not $dotnetPath) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnetPath = $candidate }
}
if (-not $dotnetPath) {
    $candidate = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnetPath = $candidate }
}
if (-not $dotnetPath) {
    Write-Output 'ERROR: dotnet executable not found'
    exit 2
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-version-manager-test-' + [guid]::NewGuid().ToString('N'))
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
    <AssemblyName>ntl-version-manager-test</AssemblyName>
    <RootNamespace>NtlVersionManagerTest</RootNamespace>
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
    <Compile Include="__REPO_ROOT__\builder\NtlmodVersionManager.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>
'@

    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)
    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-version-manager-test.csproj') -Value $csproj -Encoding UTF8

    $program = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Neutraled.Builder;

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
    private static string _root = string.Empty;

    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("RESULT: FAIL missing-fixtures-root");
            return 1;
        }

        _root = args[0];
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
            Directory.CreateDirectory(_root);
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION " + ex);
            return 1;
        }

        Console.WriteLine("fixtures-root: " + _root);
        try
        {
            // This harness compiles the real serializer into a private test process.
            // Limit nesting for just this call so a valid nested value fails during snapshot writing.
            var source = new NtlmodWorkspaceMetadata { SchemaVersion = 1, WorkspaceId = "snapshot-test", DisplayName = "Snapshot" };
            source.UnknownFields["nested"] = "{\"value\":1}";
            var options = NtlmodVersionMetadataText.WriteOptions;
            var originalDepth = options.MaxDepth;
            try
            {
                options.MaxDepth = 1;
                var failed = RegistryWithUpgrade().Migrate(source, 2);
                Check(!failed.Ok && HasCode(failed, NtlmodVersionCodes.MigrationSnapshotFailed)
                    && failed.SnapshotText is null && failed.SnapshotSha256 is null && failed.MigratedText is null
                    && failed.AppliedSteps.Count == 0 && source.SchemaVersion == 1 && source.UnknownFields["nested"] == "{\"value\":1}",
                    "migrate/snapshot-failed", Dump(failed));
            }
            finally { options.MaxDepth = originalDepth; }
            RunSchemaSupportTests();
            RunRegistryTests();
            RunMigrationGateTests();
            RunMigrationUpgradeTests();
            RunMigrationFailureTests();
            RunManifestInspectorTests();
            RunWriterTests();
            RunWriterFaultTests();
            RunReadOnlyTests();
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION " + ex);
            _failures++;
        }

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string label, string detail = "")
    {
        _checks++;
        if (condition)
        {
            Console.WriteLine("PASS " + label);
        }
        else
        {
            _failures++;
            Console.WriteLine("FAIL " + label + (detail.Length > 0 ? " :: " + detail : string.Empty));
        }
    }

    private static void Skip(string label, string reason)
    {
        _skips++;
        Console.WriteLine("SKIP " + label + " :: " + reason);
    }

    private static string P(string relative) => Path.Combine(_root, relative.Replace('/', '\\'));

    private static string NewDir(string relative)
    {
        var path = P(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteText(string path, string text)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent!);
        File.WriteAllText(path, text, Utf8NoBom);
    }

    private static string Sha(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Snapshot(string root)
    {
        var builder = new StringBuilder();
        foreach (var info in new DirectoryInfo(root).EnumerateFileSystemInfos("*", WalkOptions).OrderBy(i => i.FullName, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, info.FullName);
            if (info is DirectoryInfo)
            {
                builder.Append("D ").Append(relative).Append('\n');
            }
            else if (info is FileInfo file)
            {
                builder.Append("F ").Append(relative).Append(' ').Append(file.Length).Append(' ').Append(Sha(file.FullName)).Append('\n');
            }
        }
        return builder.ToString();
    }

    private static string[] TemporaryFiles(string root) => Directory.Exists(root)
        ? Directory.EnumerateFiles(root, NtlmodWorkspaceLayout.TemporaryFilePrefix + "*", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.Ordinal).ToArray()
        : Array.Empty<string>();

    private static int ProbeDirCount() => Directory.Exists(Path.GetTempPath())
        ? Directory.EnumerateDirectories(Path.GetTempPath(), "ntl-version-validate-*", SearchOption.TopDirectoryOnly).Count()
        : 0;

    private static string Codes(IEnumerable<NtlmodVersionDiagnostic> diagnostics) =>
        string.Join(",", diagnostics.Select(d => d.Code));

    private static bool HasCode(NtlmodMigrationResult result, string code) => result.Diagnostics.Any(d => d.Code == code);

    private static bool HasCode(NtlmodWorkspaceMigrationWriteResult result, string code) => result.Diagnostics.Any(d => d.Code == code);

    private static bool HasCode(NtlmodManifestVersionReport report, string code) => report.Diagnostics.Any(d => d.Code == code);

    private static string Dump(NtlmodMigrationResult result) =>
        "ok=" + result.Ok + " from=" + result.FromVersion + " to=" + result.ToVersion
        + " steps=[" + string.Join(",", result.AppliedSteps) + "] codes=[" + Codes(result.Diagnostics) + "]";

    private static string Dump(NtlmodWorkspaceMigrationWriteResult result) =>
        "ok=" + result.Ok + " created=" + result.Created + " target=" + result.TargetPath
        + " original=" + (result.OriginalSha256 ?? "null") + " new=" + (result.NewSha256 ?? "null")
        + " codes=[" + Codes(result.Diagnostics) + "]";

    private static string Dump(NtlmodManifestVersionReport report) =>
        "readOk=" + report.ReadOk + " exit=" + report.ExitCode
        + " schema=" + (report.ManifestSchemaVersion?.ToString() ?? "null")
        + " accepted=" + report.SchemaAccepted + " version=" + report.ModVersionText
        + " parsed=" + (report.ModVersionParsed?.ToString() ?? "null")
        + " valid=" + report.ModVersionValid + " deps=" + report.DependenciesCount
        + " codes=[" + Codes(report.Diagnostics) + "]";

    private static NtlmodWorkspaceMetadata Meta(string id, string display, int schemaVersion = 1) => new()
    {
        SchemaVersion = schemaVersion,
        WorkspaceId = id,
        DisplayName = display,
        CreatedBy = "version-manager-test",
    };

    private static NtlmodWorkspaceMetadata CreateWorkspace(string relative, string id, out string root)
    {
        root = NewDir(relative);
        var created = NtlmodWorkspace.Create(root, Meta(id, "Fixture " + id));
        Check(created.Created && created.Open.MetadataPresent && created.Open.Metadata is not null,
            "fixture/" + relative + " created",
            "created=" + created.Created + " metadata=" + created.Open.MetadataPresent + " exit=" + created.Open.ExitCode
            + " errors=" + created.Open.ErrorCount);
        return created.Open.Metadata ?? Meta(id, "Fixture " + id);
    }

    private static void AddStep(NtlmodMigrationRegistry registry, int from, int to, string name,
        Func<NtlmodWorkspaceMetadata, NtlmodMigrationStepOutcome> apply) =>
        registry.Register(new NtlmodMigrationStep { From = from, To = to, Name = name, Apply = apply });

    private static NtlmodMigrationRegistry RegistryWithUpgrade()
    {
        var registry = new NtlmodMigrationRegistry();
        AddStep(registry, 1, 2, "v1-to-v2", m => { m.SchemaVersion = 2; return NtlmodMigrationStepOutcome.Success(m); });
        return registry;
    }

    private static string ManifestJson(string id, string version, string extraProperties = "", int manifestVersion = 2)
    {
        var builder = new StringBuilder();
        builder.Append("{\"manifestVersion\":").Append(manifestVersion).Append(',');
        builder.Append("\"id\":").Append(JsonSerializer.Serialize(id)).Append(',');
        builder.Append("\"name\":").Append(JsonSerializer.Serialize("Mod " + id)).Append(',');
        builder.Append("\"version\":").Append(JsonSerializer.Serialize(version));
        if (extraProperties.Length > 0) builder.Append(',').Append(extraProperties);
        builder.Append('}');
        return builder.ToString();
    }

    private static bool TryJunction(string linkPath, string targetPath, out string message)
    {
        var exitCode = RunCmd("/c mklink /J " + Quote(linkPath) + " " + Quote(targetPath), out message);
        return exitCode == 0 && Directory.Exists(linkPath);
    }

    private static string Quote(string value) => "\"" + value + "\"";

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
        output = standardOutput + standardError;
        return process.ExitCode;
    }

    private static void RunSchemaSupportTests()
    {
        var supported = NtlmodWorkspaceSchemaVersion.SupportedVersions;
        Check(supported.Count == 1 && supported[0] == 1, "describe/supported-list-is-v1", string.Join(",", supported));
        Check(NtlmodWorkspaceSchemaVersion.IsSupported(1)
            && !NtlmodWorkspaceSchemaVersion.IsSupported(2)
            && !NtlmodWorkspaceSchemaVersion.IsSupported(0), "describe/is-supported");

        var one = NtlmodWorkspaceSchemaVersion.Describe(1);
        Check(one.Support == NtlmodSchemaSupport.Supported && one.IsSupported, "describe/1-supported", one.Support.ToString());
        Check(one.Version == 1, "describe/1-version", one.Version.ToString());
        Check(one.Diagnostics.Count == 1
            && one.Diagnostics[0].Code == NtlmodVersionCodes.SchemaSupported
            && one.Diagnostics[0].Severity == NtlmodVersionSeverity.Info, "describe/1-code", Codes(one.Diagnostics));
        Check(one.SupportedVersions.SequenceEqual(new[] { 1 }), "describe/1-supported-list");

        var two = NtlmodWorkspaceSchemaVersion.Describe(2);
        Check(two.Support == NtlmodSchemaSupport.Unsupported && !two.IsSupported, "describe/2-unsupported", two.Support.ToString());
        Check(two.Diagnostics.Count == 1
            && two.Diagnostics[0].Code == NtlmodVersionCodes.SchemaUnsupported
            && two.Diagnostics[0].Severity == NtlmodVersionSeverity.Error
            && two.SupportedVersions.SequenceEqual(new[] { 1 }), "describe/2-code", Codes(two.Diagnostics));

        var zero = NtlmodWorkspaceSchemaVersion.Describe(0);
        Check(zero.Support == NtlmodSchemaSupport.Invalid && !zero.IsSupported
            && zero.Diagnostics.Any(d => d.Code == NtlmodVersionCodes.SchemaInvalid && d.Severity == NtlmodVersionSeverity.Error),
            "describe/0-invalid", Codes(zero.Diagnostics));

        var negative = NtlmodWorkspaceSchemaVersion.Describe(-7);
        Check(negative.Support == NtlmodSchemaSupport.Invalid
            && negative.Diagnostics.Any(d => d.Code == NtlmodVersionCodes.SchemaInvalid), "describe/negative-invalid");

        var future = NtlmodWorkspaceSchemaVersion.Describe(999);
        Check(future.Support == NtlmodSchemaSupport.Unsupported
            && future.Diagnostics.Any(d => d.Code == NtlmodVersionCodes.SchemaUnsupported), "describe/999-unsupported");
    }

    private static void RunRegistryTests()
    {
        var empty = new NtlmodMigrationRegistry();
        Check(empty.Steps.Count == 0 && !empty.CanMigrate(1, 2), "registry/empty-has-no-path");
        Check(!empty.CanMigrate(1, 1), "registry/noop-not-migratable");
        Check(!empty.CanMigrate(2, 1), "registry/reverse-not-migratable");
        Check(!empty.CanMigrate(0, 1), "registry/invalid-from-not-migratable");

        var registry = RegistryWithUpgrade();
        Check(registry.Steps.Count == 1 && registry.CanMigrate(1, 2), "registry/registered-edge-migratable");
        Check(!registry.CanMigrate(1, 1) && !registry.CanMigrate(2, 1), "registry/noop-and-reverse-still-false");
        Check(!registry.CanMigrate(1, 3), "registry/unknown-target-false");

        var duplicate = false;
        try { AddStep(registry, 1, 2, "duplicate", m => NtlmodMigrationStepOutcome.Success(m)); }
        catch (ArgumentException) { duplicate = true; }
        Check(duplicate, "registry/duplicate-edge-rejected");

        var selfLoop = false;
        try { AddStep(registry, 2, 2, "self", m => NtlmodMigrationStepOutcome.Success(m)); }
        catch (ArgumentException) { selfLoop = true; }
        Check(selfLoop, "registry/self-loop-rejected");

        var nullApply = false;
        try { registry.Register(new NtlmodMigrationStep { From = 1, To = 9, Name = "null-apply", Apply = null }); }
        catch (ArgumentException) { nullApply = true; }
        Check(nullApply, "registry/null-apply-rejected");

        var zeroVersion = false;
        try { AddStep(registry, 0, 1, "zero-from", m => NtlmodMigrationStepOutcome.Success(m)); }
        catch (ArgumentException) { zeroVersion = true; }
        Check(zeroVersion, "registry/non-positive-version-rejected");

        var chain = new NtlmodMigrationRegistry();
        AddStep(chain, 1, 2, "one", m => { m.SchemaVersion = 2; return NtlmodMigrationStepOutcome.Success(m); });
        AddStep(chain, 2, 3, "two", m => { m.SchemaVersion = 3; return NtlmodMigrationStepOutcome.Success(m); });
        Check(chain.CanMigrate(1, 3) && chain.CanMigrate(2, 3), "registry/chain-reachable");
        Check(!chain.CanMigrate(3, 1) && !chain.CanMigrate(2, 1), "registry/chain-not-reversible");
    }

    private static void RunMigrationGateTests()
    {
        var metadata = CreateWorkspace("migrate/gate", "ws-migrate-gate", out var root);
        var before = Snapshot(root);
        var registry = RegistryWithUpgrade();

        var noop = registry.Migrate(metadata, 1);
        Check(!noop.Ok && HasCode(noop, NtlmodVersionCodes.MigrationNoopRejected) && noop.AppliedSteps.Count == 0,
            "migrate/noop-rejected", Dump(noop));
        Check(noop.SnapshotText is null && noop.SnapshotSha256 is null && noop.MigratedText is null,
            "migrate/noop-has-no-snapshot-or-output", Dump(noop));
        Check(Snapshot(root) == before, "migrate/noop-leaves-source-untouched");

        var unsupported = registry.Migrate(metadata, 4);
        Check(!unsupported.Ok && HasCode(unsupported, NtlmodVersionCodes.MigrationUnsupportedPath)
            && unsupported.AppliedSteps.Count == 0 && unsupported.MigratedText is null,
            "migrate/unregistered-target-rejected", Dump(unsupported));
        Check(Snapshot(root) == before, "migrate/unregistered-target-leaves-source-untouched");

        var zeroTarget = registry.Migrate(metadata, 0);
        Check(!zeroTarget.Ok && HasCode(zeroTarget, NtlmodVersionCodes.MigrationUnsupportedPath),
            "migrate/zero-target-rejected", Dump(zeroTarget));

        var invalidSource = new NtlmodWorkspaceMetadata { SchemaVersion = -1, WorkspaceId = "ws-invalid-source", DisplayName = "Invalid source" };
        var invalidFrom = registry.Migrate(invalidSource, 2);
        Check(!invalidFrom.Ok && HasCode(invalidFrom, NtlmodVersionCodes.MigrationUnsupportedPath),
            "migrate/invalid-source-version-rejected", Dump(invalidFrom));
    }

    private static void RunMigrationUpgradeTests()
    {
        var metadata = CreateWorkspace("migrate/upgrade", "ws-migrate-upgrade", out var root);
        var metadataPath = Path.Combine(root, NtlmodWorkspaceLayout.MetadataFileName);
        var originalText = File.ReadAllText(metadataPath);
        var originalSha = Sha(metadataPath);
        var sourceBefore = Snapshot(root);
        var probesBefore = ProbeDirCount();

        var registry = RegistryWithUpgrade();
        var result = registry.Migrate(metadata, 2);
        Check(result.Ok, "migrate/1-to-2-ok", Dump(result));
        Check(result.FromVersion == 1 && result.ToVersion == 2, "migrate/1-to-2-versions", Dump(result));
        Check(result.AppliedSteps.Count == 1 && result.AppliedSteps[0] == "v1-to-v2",
            "migrate/1-to-2-applied-steps", string.Join(",", result.AppliedSteps));
        Check(result.SnapshotText == originalText, "migrate/1-to-2-snapshot-text-is-source-metadata");
        Check(result.SnapshotSha256 == originalSha, "migrate/1-to-2-snapshot-sha-is-source-file-sha",
            (result.SnapshotSha256 ?? "null") + " vs " + originalSha);
        Check(result.MigratedText is not null && result.MigratedText.Contains("\"schemaVersion\": 2", StringComparison.Ordinal),
            "migrate/1-to-2-serialized-schema-version");
        var parsed = JsonText.Read(result.MigratedText);
        Check(parsed.Ok && parsed.Root is JsonObject migrated
            && migrated["schemaVersion"] is JsonNode versionNode
            && versionNode.GetValue<int>() == 2, "migrate/1-to-2-output-parses");
        Check(HasCode(result, NtlmodVersionCodes.MigrationVerified)
            && HasCode(result, NtlmodVersionCodes.SchemaUnsupported),
            "migrate/1-to-2-validation-evidence", Codes(result.Diagnostics));
        Check(result.Diagnostics.All(d => d.Severity < NtlmodVersionSeverity.Error || d.Code == NtlmodVersionCodes.SchemaUnsupported),
            "migrate/1-to-2-no-unexpected-errors", Codes(result.Diagnostics));
        Check(Snapshot(root) == sourceBefore && ProbeDirCount() == probesBefore,
            "migrate/1-to-2-leaves-no-side-effects");

        var chainMetadata = CreateWorkspace("migrate/chain", "ws-migrate-chain", out var chainRoot);
        var chainBefore = Snapshot(chainRoot);
        var chainRegistry = new NtlmodMigrationRegistry();
        AddStep(chainRegistry, 1, 2, "one", m => { m.SchemaVersion = 2; return NtlmodMigrationStepOutcome.Success(m); });
        AddStep(chainRegistry, 2, 3, "two", m => { m.SchemaVersion = 3; return NtlmodMigrationStepOutcome.Success(m); });
        var chainResult = chainRegistry.Migrate(chainMetadata, 3);
        Check(chainResult.Ok && chainResult.FromVersion == 1 && chainResult.ToVersion == 3,
            "migrate/chain-ok", Dump(chainResult));
        Check(chainResult.AppliedSteps.Count == 2 && chainResult.AppliedSteps[0] == "one" && chainResult.AppliedSteps[1] == "two",
            "migrate/chain-applied-steps", string.Join(",", chainResult.AppliedSteps));
        Check(chainResult.MigratedText is not null
            && chainResult.MigratedText.Contains("\"schemaVersion\": 3", StringComparison.Ordinal)
            && HasCode(chainResult, NtlmodVersionCodes.MigrationVerified)
            && HasCode(chainResult, NtlmodVersionCodes.SchemaUnsupported),
            "migrate/chain-output-and-validation", Codes(chainResult.Diagnostics));
        Check(Snapshot(chainRoot) == chainBefore, "migrate/chain-leaves-source-untouched");
    }

    private static void RunMigrationFailureTests()
    {
        var metadata = CreateWorkspace("migrate/failures", "ws-migrate-failures", out var root);
        var before = Snapshot(root);
        var metadataPath = Path.Combine(root, NtlmodWorkspaceLayout.MetadataFileName);
        var originalSha = Sha(metadataPath);

        NtlmodMigrationResult MigrateWith(string name, Func<NtlmodWorkspaceMetadata, NtlmodMigrationStepOutcome> apply)
        {
            var registry = new NtlmodMigrationRegistry();
            registry.Register(new NtlmodMigrationStep { From = 1, To = 2, Name = name, Apply = apply });
            return registry.Migrate(metadata, 2);
        }

        var thrown = MigrateWith("throwing", _ => throw new InvalidOperationException("fixture boom"));
        Check(!thrown.Ok && HasCode(thrown, NtlmodVersionCodes.MigrationStepFailed) && thrown.AppliedSteps.Count == 0,
            "migrate/step-exception-is-failure", Dump(thrown));
        Check(thrown.SnapshotText is not null && thrown.SnapshotSha256 == originalSha && thrown.MigratedText is null,
            "migrate/step-exception-keeps-snapshot", Dump(thrown));
        Check(Snapshot(root) == before, "migrate/step-exception-leaves-source-untouched");

        var declined = MigrateWith("declined", _ => NtlmodMigrationStepOutcome.Failure("declined by test"));
        var nullMetadata = MigrateWith("null-metadata", _ => new NtlmodMigrationStepOutcome { Ok = true, Metadata = null });
        var nullOutcome = MigrateWith("null-outcome", _ => null!);
        Check(!declined.Ok && !nullMetadata.Ok && !nullOutcome.Ok
            && HasCode(declined, NtlmodVersionCodes.MigrationStepFailed)
            && HasCode(nullMetadata, NtlmodVersionCodes.MigrationStepFailed)
            && HasCode(nullOutcome, NtlmodVersionCodes.MigrationStepFailed),
            "migrate/step-failure-outcomes-rejected",
            Codes(declined.Diagnostics) + " | " + Codes(nullMetadata.Diagnostics) + " | " + Codes(nullOutcome.Diagnostics));

        var emptyId = MigrateWith("empty-id", m => { m.SchemaVersion = 2; m.WorkspaceId = ""; return NtlmodMigrationStepOutcome.Success(m); });
        Check(!emptyId.Ok && HasCode(emptyId, NtlmodVersionCodes.MigrationValidationFailed) && emptyId.AppliedSteps.Count == 1,
            "migrate/invalid-result-is-validation-failure", Dump(emptyId));
        Check(emptyId.MigratedText is not null && !HasCode(emptyId, NtlmodVersionCodes.MigrationVerified),
            "migrate/invalid-result-not-claimed-verified", Dump(emptyId));

        var unchanged = MigrateWith("unchanged", m => NtlmodMigrationStepOutcome.Success(m));
        Check(!unchanged.Ok && HasCode(unchanged, NtlmodVersionCodes.MigrationValidationFailed),
            "migrate/version-not-changed-is-validation-failure", Dump(unchanged));

        var jumped = MigrateWith("jumped", m => { m.SchemaVersion = 3; return NtlmodMigrationStepOutcome.Success(m); });
        Check(!jumped.Ok && HasCode(jumped, NtlmodVersionCodes.MigrationValidationFailed),
            "migrate/wrong-target-version-is-validation-failure", Dump(jumped));

        var emptyDisplay = MigrateWith("empty-display", m => { m.SchemaVersion = 2; m.DisplayName = ""; return NtlmodMigrationStepOutcome.Success(m); });
        Check(!emptyDisplay.Ok && HasCode(emptyDisplay, NtlmodVersionCodes.MigrationValidationFailed),
            "migrate/empty-display-name-is-validation-failure", Dump(emptyDisplay));
        Check(Snapshot(root) == before, "migrate/failures-leave-source-untouched");
    }

    private static void RunManifestInspectorTests()
    {
        var dir = NewDir("manifest");
        var goodPath = Path.Combine(dir, "good.json");
        WriteText(goodPath, ManifestJson("alpha-mod", "1.2.3", "\"dependencies\":[{\"id\":\"beta-mod\",\"version\":\"1.0.0\"}]"));
        var manifestDirBefore = Snapshot(dir);
        var probesBefore = ProbeDirCount();
        var good = NtlmodManifestVersionInspector.Inspect(goodPath);
        Check(good.ReadOk && good.ExitCode == 0, "inspect/good-read-ok", Dump(good));
        Check(good.SchemaAccepted && good.ManifestSchemaVersion == NtlmodManifestFormat.CurrentVersion,
            "inspect/good-schema-accepted", Dump(good));
        Check(good.ModVersionText == "1.2.3" && good.ModVersionParsed is NtlmodSemVer goodVersion
            && goodVersion.ToString() == "1.2.3", "inspect/good-mod-version", Dump(good));
        Check(good.ModVersionValid && good.DependenciesCount == 1, "inspect/good-dependencies", Dump(good));
        Check(HasCode(good, NtlmodVersionCodes.ManifestSchemaAccepted), "inspect/good-accepted-code", Codes(good.Diagnostics));
        Check(Snapshot(dir) == manifestDirBefore && ProbeDirCount() == probesBefore, "inspect/good-is-read-only");

        var changedPath = Path.Combine(dir, "semver-changed.json");
        WriteText(changedPath, ManifestJson("alpha-mod", "2.0.0"));
        var workspaceRoot = NewDir("manifest/ws");
        NtlmodWorkspace.Create(workspaceRoot, Meta("ws-manifest", "Manifest workspace"));
        var workspaceBefore = Snapshot(workspaceRoot);
        var changed = NtlmodManifestVersionInspector.Inspect(changedPath);
        Check(changed.ReadOk && changed.SchemaAccepted && changed.ModVersionParsed is NtlmodSemVer changedVersion
            && changedVersion.ToString() == "2.0.0", "inspect/mod-semver-bump-is-valid", Dump(changed));
        Check(changed.ManifestSchemaVersion == NtlmodManifestFormat.CurrentVersion,
            "inspect/mod-semver-bump-keeps-manifest-schema-version", Dump(changed));
        Check(!changed.Diagnostics.Any(d => d.Code.StartsWith("MIG-", StringComparison.Ordinal)),
            "inspect/mod-semver-bump-has-no-migration-diagnostics", Codes(changed.Diagnostics));
        Check(Snapshot(workspaceRoot) == workspaceBefore, "inspect/mod-semver-bump-does-not-touch-workspaces");

        var badJsonPath = Path.Combine(dir, "bad-json.json");
        WriteText(badJsonPath, "{");
        var badJson = NtlmodManifestVersionInspector.Inspect(badJsonPath);
        Check(!badJson.ReadOk && badJson.ExitCode == 3, "inspect/bad-json-read-fails", Dump(badJson));
        Check(!badJson.SchemaAccepted && badJson.ManifestSchemaVersion is null && !badJson.ModVersionValid
            && HasCode(badJson, NtlmodManifestCodes.JsonMalformed),
            "inspect/bad-json-diagnostic-mapped", Dump(badJson));

        var missing = NtlmodManifestVersionInspector.Inspect(Path.Combine(dir, "missing.json"));
        Check(!missing.ReadOk && missing.ExitCode == 3
            && HasCode(missing, NtlmodManifestCodes.IoRead)
            && missing.Diagnostics.Any(d => d.Severity == NtlmodVersionSeverity.Fatal),
            "inspect/missing-file-diagnostic-mapped", Dump(missing));

        var unsupportedPath = Path.Combine(dir, "unsupported-version.json");
        WriteText(unsupportedPath, ManifestJson("alpha-mod", "1.0.0", manifestVersion: 7));
        var unsupported = NtlmodManifestVersionInspector.Inspect(unsupportedPath);
        Check(unsupported.ReadOk && !unsupported.SchemaAccepted && unsupported.ManifestSchemaVersion is null
            && unsupported.ExitCode == 3, "inspect/unsupported-manifest-version", Dump(unsupported));
        Check(HasCode(unsupported, NtlmodManifestCodes.VersionUnsupported)
            && HasCode(unsupported, NtlmodVersionCodes.ManifestSchemaRejected),
            "inspect/unsupported-manifest-version-codes", Codes(unsupported.Diagnostics));

        var missingVersionPath = Path.Combine(dir, "missing-version-field.json");
        WriteText(missingVersionPath, "{\"id\":\"alpha-mod\",\"name\":\"Alpha\",\"version\":\"1.0.0\"}");
        var missingVersion = NtlmodManifestVersionInspector.Inspect(missingVersionPath);
        Check(HasCode(missingVersion, NtlmodManifestCodes.VersionMissing),
            "inspect/missing-manifest-version-code", Dump(missingVersion));

        var badSemverPath = Path.Combine(dir, "bad-semver.json");
        WriteText(badSemverPath, ManifestJson("alpha-mod", "not-semver"));
        var badSemver = NtlmodManifestVersionInspector.Inspect(badSemverPath);
        Check(badSemver.ExitCode == 3 && badSemver.SchemaAccepted
            && badSemver.ManifestSchemaVersion == 2, "inspect/bad-semver-schema-failure", Dump(badSemver));
        Check(!badSemver.ModVersionValid && badSemver.ModVersionText.Length == 0
            && HasCode(badSemver, NtlmodManifestCodes.SchemaViolation),
            "inspect/bad-semver-diagnostics", Dump(badSemver));

        var unknownPath = Path.Combine(dir, "unknown-field.json");
        WriteText(unknownPath, ManifestJson("alpha-mod", "1.0.0", "\"extraField\":true"));
        var unknown = NtlmodManifestVersionInspector.Inspect(unknownPath);
        Check(unknown.ReadOk && unknown.SchemaAccepted && unknown.ExitCode == 0
            && HasCode(unknown, NtlmodManifestCodes.UnknownField),
            "inspect/unknown-field-warns", Dump(unknown));
        Check(unknown.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.UnknownField
            && d.Severity == NtlmodVersionSeverity.Warning),
            "inspect/unknown-field-severity", Codes(unknown.Diagnostics));

        var empty = NtlmodManifestVersionInspector.Inspect("");
        Check(!empty.ReadOk && HasCode(empty, NtlmodManifestCodes.IoRead)
            && empty.Diagnostics.Any(d => d.Severity == NtlmodVersionSeverity.Fatal),
            "inspect/empty-path-rejected", Dump(empty));
    }

    private static void RunWriterTests()
    {
        var metadata = Meta("ws-writer-new", "Writer New");
        var root = NewDir("writer/create");
        var created = NtlmodMigrationWriter.Write(root, metadata);
        var target = Path.Combine(root, NtlmodWorkspaceLayout.MetadataFileName);
        Check(created.Ok && created.Created, "writer/create-ok", Dump(created));
        Check(created.TargetPath == target && created.OriginalSha256 is null,
            "writer/create-target-and-no-original-sha", Dump(created));
        Check(File.Exists(target) && TemporaryFiles(root).Length == 0,
            "writer/create-target-exists-and-no-temp-files");
        var bytes = File.ReadAllBytes(target);
        Check(bytes.Length > 0 && bytes[0] == (byte)'{' && JsonText.Read(File.ReadAllText(target)).Ok,
            "writer/create-utf8-no-bom-and-valid-json");
        Check(created.NewSha256 == Sha(target) && HasCode(created, NtlmodVersionCodes.MigrationVerified),
            "writer/create-new-sha-and-verification", Dump(created));
        var opened = NtlmodWorkspace.Open(root);
        Check(opened.MetadataPresent && opened.Metadata?.WorkspaceId == "ws-writer-new",
            "writer/create-reopens", "exit=" + opened.ExitCode + " present=" + opened.MetadataPresent);

        CreateWorkspace("writer/existing", "ws-writer-existing", out var existingRoot);
        var existingTarget = Path.Combine(existingRoot, NtlmodWorkspaceLayout.MetadataFileName);
        var oldBytes = File.ReadAllBytes(existingTarget);
        var oldSha = Sha(existingTarget);
        var refused = NtlmodMigrationWriter.Write(existingRoot, metadata, overwrite: false);
        Check(!refused.Ok && HasCode(refused, NtlmodVersionCodes.MigrationTargetExists),
            "writer/existing-without-overwrite-rejected", Dump(refused));
        Check(File.ReadAllBytes(existingTarget).SequenceEqual(oldBytes)
            && !HasCode(refused, NtlmodVersionCodes.MigrationVerified),
            "writer/existing-without-overwrite-preserves-bytes");

        var replacement = Meta("ws-writer-replaced", "Writer Replaced");
        var overwritten = NtlmodMigrationWriter.Write(existingRoot, replacement, overwrite: true);
        Check(overwritten.Ok && !overwritten.Created, "writer/overwrite-ok", Dump(overwritten));
        Check(overwritten.OriginalSha256 == oldSha, "writer/overwrite-original-sha",
            (overwritten.OriginalSha256 ?? "null") + " vs " + oldSha);
        var newBytes = File.ReadAllBytes(existingTarget);
        Check(overwritten.NewSha256 == Sha(existingTarget) && overwritten.NewSha256 != oldSha && newBytes[0] == (byte)'{',
            "writer/overwrite-new-sha-and-no-bom", Dump(overwritten));
        var reopened = NtlmodWorkspace.Open(existingRoot);
        Check(reopened.MetadataPresent && reopened.Metadata?.WorkspaceId == "ws-writer-replaced"
            && TemporaryFiles(existingRoot).Length == 0,
            "writer/overwrite-reopens-and-no-temp-files", "exit=" + reopened.ExitCode);

        var missingRoot = P("writer/missing");
        var missing = NtlmodMigrationWriter.Write(missingRoot, metadata);
        Check(!missing.Ok && HasCode(missing, NtlmodVersionCodes.MigrationRootInvalid) && !Directory.Exists(missingRoot),
            "writer/missing-root-rejected-without-creating", Dump(missing));

        var fileRoot = Path.Combine(NewDir("writer/file-root"), "root-file");
        WriteText(fileRoot, "not a directory");
        var fileRootResult = NtlmodMigrationWriter.Write(fileRoot, metadata);
        Check(!fileRootResult.Ok && HasCode(fileRootResult, NtlmodVersionCodes.MigrationRootInvalid)
            && !Directory.Exists(fileRoot), "writer/file-root-rejected", Dump(fileRootResult));

        var invalidRoot = NewDir("writer/invalid");
        var emptyId = NtlmodMigrationWriter.Write(invalidRoot, Meta("", "Invalid"));
        var emptyDisplay = NtlmodMigrationWriter.Write(invalidRoot, Meta("ws-invalid", ""));
        var zeroSchema = NtlmodMigrationWriter.Write(invalidRoot, Meta("ws-invalid", "Invalid", 0));
        Check(!emptyId.Ok && !emptyDisplay.Ok && !zeroSchema.Ok
            && HasCode(emptyId, NtlmodVersionCodes.MigrationMetadataInvalid)
            && HasCode(emptyDisplay, NtlmodVersionCodes.MigrationMetadataInvalid)
            && HasCode(zeroSchema, NtlmodVersionCodes.MigrationMetadataInvalid)
            && !File.Exists(Path.Combine(invalidRoot, NtlmodWorkspaceLayout.MetadataFileName)),
            "writer/invalid-metadata-rejected-without-writing",
            Codes(emptyId.Diagnostics) + " | " + Codes(emptyDisplay.Diagnostics) + " | " + Codes(zeroSchema.Diagnostics));

        var brokenUnknown = Meta("ws-invalid-unknown", "Invalid unknown");
        brokenUnknown.UnknownFields["broken"] = "{";
        var brokenUnknownResult = NtlmodMigrationWriter.Write(invalidRoot, brokenUnknown);
        Check(!brokenUnknownResult.Ok && HasCode(brokenUnknownResult, NtlmodVersionCodes.MigrationMetadataInvalid),
            "writer/invalid-unknown-field-rejected", Dump(brokenUnknownResult));

        var directoryRoot = NewDir("writer/target-directory");
        Directory.CreateDirectory(Path.Combine(directoryRoot, NtlmodWorkspaceLayout.MetadataFileName));
        var directoryTarget = NtlmodMigrationWriter.Write(directoryRoot, metadata);
        Check(!directoryTarget.Ok && HasCode(directoryTarget, NtlmodVersionCodes.MigrationTargetExists),
            "writer/directory-target-rejected", Dump(directoryTarget));
    }

    private static void RunWriterFaultTests()
    {
        var metadata = Meta("ws-fault-new", "Fault New");

        var throwRoot = NewDir("fault/hook-throw");
        NtlmodMigrationWriter.OnBeforePublish = _ => throw new IOException("injected publish failure");
        try
        {
            var thrown = NtlmodMigrationWriter.Write(throwRoot, metadata);
            Check(!thrown.Ok && HasCode(thrown, NtlmodVersionCodes.MigrationWriteFailed),
                "writer/on-before-publish-failure-is-write-failure", Dump(thrown));
            Check(!File.Exists(Path.Combine(throwRoot, NtlmodWorkspaceLayout.MetadataFileName))
                && TemporaryFiles(throwRoot).Length == 0,
                "writer/on-before-publish-failure-cleans-temp-file");
        }
        finally
        {
            NtlmodMigrationWriter.OnBeforePublish = null;
        }

        var createTargetRoot = NewDir("fault/hook-target");
        var sentinelPath = Path.Combine(createTargetRoot, NtlmodWorkspaceLayout.MetadataFileName);
        const string sentinel = "{\"sentinel\":true}";
        NtlmodMigrationWriter.OnBeforePublish = _ => File.WriteAllText(sentinelPath, sentinel, Utf8NoBom);
        try
        {
            var raced = NtlmodMigrationWriter.Write(createTargetRoot, metadata, overwrite: false);
            Check(!raced.Ok && HasCode(raced, NtlmodVersionCodes.MigrationTargetExists),
                "writer/target-created-before-publish-is-rejected", Dump(raced));
            Check(File.ReadAllText(sentinelPath) == sentinel && TemporaryFiles(createTargetRoot).Length == 0,
                "writer/target-created-before-publish-is-preserved");
        }
        finally
        {
            NtlmodMigrationWriter.OnBeforePublish = null;
        }

        var cleanupRoot = NewDir("fault/cleanup");
        NtlmodMigrationWriter.OnBeforePublish = _ => throw new IOException("injected publish failure");
        NtlmodMigrationWriter.OnBeforeCleanup = _ => throw new IOException("injected cleanup failure");
        try
        {
            var cleanupFailed = NtlmodMigrationWriter.Write(cleanupRoot, metadata);
            Check(!cleanupFailed.Ok
                && HasCode(cleanupFailed, NtlmodVersionCodes.MigrationWriteFailed)
                && HasCode(cleanupFailed, NtlmodVersionCodes.MigrationCleanupFailed),
                "writer/cleanup-failure-is-reported", Dump(cleanupFailed));
            Check(TemporaryFiles(cleanupRoot).Length == 1, "writer/cleanup-failure-leaves-temp-file-visible");
        }
        finally
        {
            NtlmodMigrationWriter.OnBeforePublish = null;
            NtlmodMigrationWriter.OnBeforeCleanup = null;
        }
        foreach (var leftover in TemporaryFiles(cleanupRoot)) File.Delete(leftover);

        CreateWorkspace("fault/locked", "ws-fault-locked", out var lockedRoot);
        var lockedTarget = Path.Combine(lockedRoot, NtlmodWorkspaceLayout.MetadataFileName);
        var lockedBytes = File.ReadAllBytes(lockedTarget);
        NtlmodWorkspaceMigrationWriteResult lockedResult;
        using (var locked = new FileStream(lockedTarget, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lockedResult = NtlmodMigrationWriter.Write(lockedRoot, Meta("ws-fault-locked-new", "Fault Locked"), overwrite: true);
        }
        Check(!lockedResult.Ok && HasCode(lockedResult, NtlmodVersionCodes.MigrationOriginalUnreadable)
            && lockedResult.OriginalSha256 is null,
            "writer/locked-target-reports-unreadable-original", Dump(lockedResult));
        Check(File.ReadAllBytes(lockedTarget).SequenceEqual(lockedBytes), "writer/locked-target-is-unchanged");

        string? tampered = null;
        NtlmodMigrationWriter.OnBeforePublish = temp =>
        {
            tampered = temp;
            File.WriteAllText(temp, "not json", Utf8NoBom);
        };
        try
        {
            var rejected = NtlmodMigrationWriter.Write(lockedRoot, metadata, overwrite: true);
            Check(!rejected.Ok && HasCode(rejected, NtlmodVersionCodes.MigrationValidationFailed)
                && File.ReadAllBytes(lockedTarget).SequenceEqual(lockedBytes),
                "writer/changed-candidate-rejected-before-replace", Dump(rejected));
            Check(HasCode(rejected, NtlmodVersionCodes.MigrationCleanupFailed)
                && tampered != null && File.Exists(tampered) && File.ReadAllText(tampered) == "not json",
                "writer/changed-candidate-preserved", Dump(rejected));
        }
        finally
        {
            NtlmodMigrationWriter.OnBeforePublish = null;
        }

        var corruptRoot = NewDir("fault/corrupt-published");
        NtlmodMigrationWriter.OnAfterPublish = target => File.WriteAllText(target, "not json", Utf8NoBom);
        try
        {
            var corrupt = NtlmodMigrationWriter.Write(corruptRoot, metadata);
            Check(!corrupt.Ok && HasCode(corrupt, NtlmodVersionCodes.MigrationValidationFailed),
                "writer/post-publish-validation-failure", Dump(corrupt));
            var corruptTarget = Path.Combine(corruptRoot, NtlmodWorkspaceLayout.MetadataFileName);
            Check(!HasCode(corrupt, NtlmodVersionCodes.MigrationVerified)
                && File.Exists(corruptTarget) && File.ReadAllText(corruptTarget) == "not json",
                "writer/post-publish-validation-does-not-rollback");
        }
        finally
        {
            NtlmodMigrationWriter.OnAfterPublish = null;
        }

        var reparseRoot = NewDir("fault/reparse");
        var reparseTarget = NewDir("fault/reparse-target");
        var linkPath = Path.Combine(reparseRoot, NtlmodWorkspaceLayout.MetadataFileName);
        if (TryJunction(linkPath, reparseTarget, out var junctionMessage))
        {
            try
            {
                var reparse = NtlmodMigrationWriter.Write(reparseRoot, metadata, overwrite: true);
                Check(!reparse.Ok && HasCode(reparse, NtlmodVersionCodes.MigrationTargetReparse),
                    "writer/reparse-target-rejected", Dump(reparse));
                Check(Directory.Exists(linkPath) && TemporaryFiles(reparseRoot).Length == 0,
                    "writer/reparse-target-preserved-and-temp-cleaned");
            }
            finally
            {
                RunCmd("/c rmdir " + Quote(linkPath), out _);
            }
        }
        else
        {
            Skip("writer/reparse-target-rejected", "mklink /J failed: " + junctionMessage);
        }
    }

    private static void RunReadOnlyTests()
    {
        CreateWorkspace("readonly/ws", "ws-readonly", out var workspaceRoot);
        var manifestDir = NewDir("readonly/manifest");
        var manifestPath = Path.Combine(manifestDir, "ntlmod.json");
        WriteText(manifestPath, ManifestJson("readonly-mod", "1.0.0"));
        var workspaceBefore = Snapshot(workspaceRoot);
        var manifestBefore = Snapshot(manifestDir);
        var probesBefore = ProbeDirCount();

        _ = NtlmodWorkspaceSchemaVersion.Describe(1);
        _ = NtlmodWorkspaceSchemaVersion.Describe(2);
        var registry = new NtlmodMigrationRegistry();
        AddStep(registry, 1, 2, "v1-to-v2", m => { m.SchemaVersion = 2; return NtlmodMigrationStepOutcome.Success(m); });
        _ = registry.CanMigrate(1, 2);
        _ = NtlmodManifestVersionInspector.Inspect(manifestPath);

        Check(Snapshot(workspaceRoot) == workspaceBefore, "readonly/workspace-untouched");
        Check(Snapshot(manifestDir) == manifestBefore, "readonly/manifest-directory-untouched");
        Check(ProbeDirCount() == probesBefore, "readonly/no-probe-directories-created");
        Check(TemporaryFiles(workspaceRoot).Length == 0, "readonly/no-temp-files-created");
    }
}
'@

    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'

    $csprojPath = Join-Path $tempRoot 'ntl-version-manager-test.csproj'
    $buildOutput = & $dotnetPath build $csprojPath -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-version-manager-test.dll'
    if (-not (Test-Path -LiteralPath $dll)) {
        Write-Output "ERROR: build output not found at $dll"
        exit 2
    }

    $ErrorActionPreference = 'Continue'
    $runOutput = & $dotnetPath $dll $fixturesRoot 2>&1 | ForEach-Object { $_.ToString() }
    $runExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'

    $runOutput | ForEach-Object { Write-Output $_ }

    $passCount = @($runOutput | Where-Object { $_ -like 'PASS *' }).Count
    $failCount = @($runOutput | Where-Object { $_ -like 'FAIL *' }).Count
    $skipCount = @($runOutput | Where-Object { $_ -like 'SKIP *' }).Count
    $resultLine = $runOutput | Where-Object { $_ -like 'RESULT: *' } | Select-Object -Last 1
    if (-not $resultLine) {
        Write-Output "RESULT: FAIL no-result-line from harness (exit=$runExit)"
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
    elseif (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
