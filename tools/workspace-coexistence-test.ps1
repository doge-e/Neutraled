<#
.SYNOPSIS
    Task149 tests for deterministic, read-only Workspace Mod coexistence analysis.

.DESCRIPTION
    Builds a temporary net9.0 console project that links the production manifest, Workspace,
    resource-index, dependency resolver, and coexistence analyzer sources. Fixtures and build output
    are kept under one unique temp directory. The analyzer itself performs no file operations.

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
$source = Join-Path $RepoRoot 'builder/NtlmodWorkspaceCoexistence.cs'
if (-not (Test-Path -LiteralPath $source)) {
    Write-Output "ERROR: Task149 source not found: $source"
    exit 2
}

$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:USERPROFILE '.dotnet/dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnetPath)) {
    Write-Output 'ERROR: .NET SDK executable not found'
    exit 2
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-workspace-coexistence-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot | Out-Null
Write-Output "dotnet: $dotnetPath"
Write-Output "work: $tempRoot"

try {
    $schemaPath = Join-Path $RepoRoot 'docs/contracts/schemas/ntlmod-manifest.schema.json'
    if (-not (Test-Path -LiteralPath $schemaPath)) {
        Write-Output "ERROR: manifest schema not found: $schemaPath"
        exit 2
    }

    $csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>ntl-workspace-coexistence-test</AssemblyName>
    <RootNamespace>NtlWorkspaceCoexistenceTest</RootNamespace>
    <NoWarn>CS8618;CS8600;CS8602;CS8604</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <Compile Include="__REPO_ROOT__/builder/JsonText.cs" />
    <Compile Include="__REPO_ROOT__/builder/ProjectFileReader.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodVersion.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodManifest.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodManifestValidation.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodArchiveIo.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCoordination.cs" />
    <Compile Include="__REPO_ROOT__/builder/InstallerPaths.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCandidate.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodWorkspaceModel.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodResourceManager.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodDependencyResolver.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodWorkspaceCoexistence.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__/docs/contracts/schemas/ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>
'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)
    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-workspace-coexistence-test.csproj') -Value $csproj -Encoding UTF8

    $program = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;
    private static readonly string WorkspaceRoot = Path.Combine(Path.GetTempPath(), "ntl-coex-fixture-" + Guid.NewGuid().ToString("N"));

    private static int Main()
    {
        Directory.CreateDirectory(Path.Combine(WorkspaceRoot, "mods", "alpha"));
        Directory.CreateDirectory(Path.Combine(WorkspaceRoot, "mods", "beta"));
        File.WriteAllText(Path.Combine(WorkspaceRoot, "workspace.json"), "fixture");
        File.WriteAllText(Path.Combine(WorkspaceRoot, "mods", "alpha", "sentinel.txt"), "alpha");
        File.WriteAllText(Path.Combine(WorkspaceRoot, "mods", "beta", "sentinel.txt"), "beta");

        Run("input", InvalidInput);
        Run("single", NoConflict);
        Run("resource-conflict", SamePathConflict);
        Run("case-conflict", CaseConflict);
        Run("declaration-duplicate", DuplicateDeclarations);
        Run("identity", DuplicateIdentity);
        Run("missing-resources", MissingResources);
        Run("index-root", IndexRootMismatch);
        Run("priority", ExplicitPriorityIsPotentialOnly);
        Run("priority-tie", EqualPrioritiesDoNotSelectWinner);
        Run("dependency", DependencyFindingsAreReused);
        Run("manifest-conflict", ManifestConflict);
        Run("diagnostic-order", OrderIsIndependentOfInputOrder);
        Run("no-write", AnalyzerDoesNotWrite);

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        try { Directory.Delete(WorkspaceRoot, recursive: true); }
        catch (Exception ex) { Console.WriteLine("FIXTURE-CLEANUP-FAILED: " + ex.GetType().Name + ": " + ex.Message); _failures++; }
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("FAIL " + name + "/unexpected :: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok) Console.WriteLine("PASS " + label);
        else { _failures++; Console.WriteLine("FAIL " + label + (detail.Length == 0 ? "" : " :: " + detail)); }
    }

    private static NtlmodWorkspaceMod Mod(string directory, string id, string version, params string[] resources)
    {
        var manifest = new NtlmodManifest { Id = id, Name = id, Version = version };
        if (NtlmodSemVer.TryParse(version, out var parsed, out _)) manifest.ParsedVersion = parsed;
        foreach (var path in resources) manifest.Resources.Add(new NtlmodResourceEntry { Path = path, Kind = "asset" });
        return new NtlmodWorkspaceMod
        {
            DirectoryName = "mods/" + directory,
            RootPath = Path.Combine(WorkspaceRoot, "mods", directory),
            ManifestPath = Path.Combine(WorkspaceRoot, "mods", directory, "ntlmod.json"),
            Manifest = manifest,
            Ok = true,
        };
    }

    private static bool Has(NtlmodWorkspaceCoexistenceResult result, string code) => result.Diagnostics.Any(d => d.Code == code);

    private static string Signature(NtlmodWorkspaceCoexistenceResult result) => string.Join("\n", result.Diagnostics.Select(d =>
        d.Code + "|" + d.Severity + "|" + d.ResourcePath + "|" + d.DependencyId + "|"
        + string.Join(",", d.ModIds) + "|" + string.Join(",", d.ModDirectories) + "|"
        + d.PriorityWinnerDirectory + "|" + d.PriorityLoserDirectory + "|" + d.Message));

    private static NtlmodWorkspaceResourceIndex Index(params NtlmodWorkspaceResourceRecord[] records) =>
        new() { RootPath = WorkspaceRoot, Records = records };

    private static NtlmodWorkspaceResourceRecord Missing(string directory, string relativePath) => new()
    {
        Path = "mods/" + directory + "/" + relativePath,
        Kind = NtlmodResourceKind.Missing,
        DeclaredByManifest = true,
    };

    private static void InvalidInput()
    {
        var nullResult = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(null);
        Check(Has(nullResult, NtlmodWorkspaceCoexistenceCodes.InvalidInput), "input/null-rejected");
        Check(!nullResult.Ok, "input/null-fails-closed");

        var invalid = new NtlmodWorkspaceMod { DirectoryName = "mods/bad", Ok = false };
        Check(Has(NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { invalid }), NtlmodWorkspaceCoexistenceCodes.InvalidInput), "input/unvalidated-mod-rejected");
    }

    private static void NoConflict()
    {
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { Mod("alpha", "alpha.mod", "1.0.0", "assets/a.txt") });
        Check(result.Ok, "single/ok");
        Check(result.Diagnostics.Count == 0, "single/no-diagnostics", string.Join(",", result.Diagnostics.Select(d => d.Code)));
    }

    private static void SamePathConflict()
    {
        var alpha = Mod("alpha", "alpha.mod", "1.0.0", "assets/shared.png");
        var beta = Mod("beta", "beta.mod", "1.0.0", "assets/shared.png");
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { alpha, beta });
        var conflict = result.Diagnostics.SingleOrDefault(d => d.Code == NtlmodWorkspaceCoexistenceCodes.ResourceConflict);
        Check(conflict is not null, "resource/same-path-detected");
        Check(conflict is { ResourcePath: "assets/shared.png" }, "resource/path-located", conflict?.ResourcePath ?? "missing");
        Check(conflict is not null && conflict.ModDirectories.SequenceEqual(new[] { "mods/alpha", "mods/beta" }), "resource/both-sides-located");
        Check(!result.Ok, "resource/unresolved-conflict-is-error");
        Check(!Has(result, NtlmodWorkspaceCoexistenceCodes.PotentialOverride), "resource/no-default-winner");
    }

    private static void CaseConflict()
    {
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[]
        {
            Mod("alpha", "alpha.mod", "1.0.0", "assets/Shared.png"),
            Mod("beta", "beta.mod", "1.0.0", "Assets/shared.png"),
        });
        var conflict = result.Diagnostics.SingleOrDefault(d => d.Code == NtlmodWorkspaceCoexistenceCodes.ResourceCaseConflict);
        Check(conflict is not null, "case/different-spelling-detected");
        Check(conflict?.ResourcePath == "Assets/shared.png | assets/Shared.png", "case/variants-stable", conflict?.ResourcePath ?? "missing");
        Check(conflict is not null && conflict.ModIds.SequenceEqual(new[] { "alpha.mod", "beta.mod" }), "case/both-mod-ids");
    }

    private static void DuplicateDeclarations()
    {
        var duplicate = Mod("alpha", "alpha.mod", "1.0.0", "assets/a.txt", "assets/a.txt", "Assets/a.txt");
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { duplicate });
        Check(Has(result, NtlmodWorkspaceCoexistenceCodes.ResourceDeclarationDuplicate), "declaration/exact-duplicate");
        Check(Has(result, NtlmodWorkspaceCoexistenceCodes.ResourceDeclarationCaseConflict), "declaration/case-variant");
        Check(result.Diagnostics.Where(d => d.Code.StartsWith("COEX-RESOURCE-DECLARATION", StringComparison.Ordinal))
            .All(d => d.ModDirectories.SequenceEqual(new[] { "mods/alpha" })), "declaration/owner-located");
    }

    private static void DuplicateIdentity()
    {
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[]
        {
            Mod("alpha", "same.mod", "1.0.0"),
            Mod("beta", "SAME.MOD", "2.0.0"),
        });
        var duplicate = result.Diagnostics.SingleOrDefault(d => d.Code == NtlmodWorkspaceCoexistenceCodes.DuplicateModIdentity);
        Check(duplicate is not null, "identity/case-insensitive-duplicate");
        Check(duplicate is not null && duplicate.ModDirectories.SequenceEqual(new[] { "mods/alpha", "mods/beta" }), "identity/both-directories");
        var exactDuplicate = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[]
        {
            Mod("alpha", "same.mod", "1.0.0"),
            Mod("beta", "same.mod", "2.0.0"),
        });
        Check(Has(exactDuplicate, NtlmodDependencyCodes.DuplicateModId), "identity/exact-duplicate-also-preserved-from-resolver");
    }

    private static void MissingResources()
    {
        var mod = Mod("alpha", "alpha.mod", "1.0.0", "assets/missing.txt", "assets/optional.txt");
        mod.Manifest!.Resources.Single(r => r.Path == "assets/optional.txt").Optional = true;
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { mod }, Index(
            Missing("alpha", "assets/missing.txt"), Missing("alpha", "assets/optional.txt")));
        var required = result.Diagnostics.Single(d => d.Code == NtlmodWorkspaceCoexistenceCodes.ResourceMissing && d.ResourcePath == "assets/missing.txt");
        var optional = result.Diagnostics.Single(d => d.Code == NtlmodWorkspaceCoexistenceCodes.ResourceMissing && d.ResourcePath == "assets/optional.txt");
        Check(required.Severity == NtlmodWorkspaceSeverity.Error, "missing/required-is-error");
        Check(optional.Severity == NtlmodWorkspaceSeverity.Warning, "missing/optional-is-warning");
        Check(required.ModDirectories.SequenceEqual(new[] { "mods/alpha" }), "missing/owner-located");
    }

    private static void IndexRootMismatch()
    {
        var mod = Mod("alpha", "alpha.mod", "1.0.0", "assets/missing.txt");
        var foreign = new NtlmodWorkspaceResourceIndex
        {
            RootPath = Path.Combine(Path.GetTempPath(), "other-workspace"),
            Records = new[] { Missing("alpha", "assets/missing.txt") },
        };
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { mod }, foreign);
        Check(Has(result, NtlmodWorkspaceCoexistenceCodes.ResourceIndexMismatch), "index/foreign-root-rejected");
        Check(!Has(result, NtlmodWorkspaceCoexistenceCodes.ResourceMissing), "index/no-cross-workspace-false-missing");
    }

    private static void ExplicitPriorityIsPotentialOnly()
    {
        var mods = new[] { Mod("alpha", "alpha.mod", "1.0.0", "assets/same.dat"), Mod("beta", "beta.mod", "1.0.0", "assets/same.dat") };
        var priorities = new Dictionary<string, int>(StringComparer.Ordinal) { ["mods/alpha"] = 1, ["mods/beta"] = 9 };
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(mods, priorityByDirectory: priorities);
        var potential = result.Diagnostics.SingleOrDefault(d => d.Code == NtlmodWorkspaceCoexistenceCodes.PotentialOverride);
        Check(potential is not null, "priority/potential-reported");
        Check(potential?.PriorityWinnerDirectory == "mods/beta" && potential.PriorityLoserDirectory == "mods/alpha", "priority/direction-explicit");
        Check(potential?.Severity == NtlmodWorkspaceSeverity.Info, "priority/is-informational");
        Check(Has(result, NtlmodWorkspaceCoexistenceCodes.ResourceConflict) && !result.Ok, "priority/does-not-authorize-overwrite");

        var unknown = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(mods,
            priorityByDirectory: new Dictionary<string, int> { ["mods/not-installed"] = 99 });
        Check(Has(unknown, NtlmodWorkspaceCoexistenceCodes.PriorityUnknownMod), "priority/unknown-directory-reported");
        Check(!Has(unknown, NtlmodWorkspaceCoexistenceCodes.PotentialOverride), "priority/unknown-does-not-select-winner");
    }

    private static void EqualPrioritiesDoNotSelectWinner()
    {
        var mods = new[] { Mod("alpha", "alpha.mod", "1.0.0", "x.dat"), Mod("beta", "beta.mod", "1.0.0", "x.dat") };
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(mods,
            priorityByDirectory: new Dictionary<string, int> { ["mods/alpha"] = 5, ["mods/beta"] = 5 });
        Check(Has(result, NtlmodWorkspaceCoexistenceCodes.PriorityTie), "priority/tie-reported");
        Check(!Has(result, NtlmodWorkspaceCoexistenceCodes.PotentialOverride), "priority/tie-has-no-winner");
    }

    private static void DependencyFindingsAreReused()
    {
        var consumer = Mod("consumer", "consumer.mod", "1.0.0");
        NtlmodVersionRange.TryParse(">=2.0.0", out var range, out _);
        consumer.Manifest!.Dependencies.Add(new NtlmodDependency { Id = "library.mod", VersionText = ">=2.0.0", Range = range });
        consumer.Manifest.Dependencies.Add(new NtlmodDependency { Id = "missing.mod" });
        var library = Mod("library", "library.mod", "1.0.0");
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { consumer, library });
        Check(Has(result, NtlmodDependencyCodes.VersionMismatch), "dependency/version-mismatch-from-task145");
        Check(Has(result, NtlmodDependencyCodes.MissingDependency), "dependency/missing-from-task145");
        Check(result.DependencyResolution.VersionMismatches.Count == 1, "dependency/typed-original-result-preserved");
    }

    private static void ManifestConflict()
    {
        var source = Mod("source", "source.mod", "1.0.0");
        source.Manifest!.Conflicts.Add(new NtlmodConflict { Id = "target.mod" });
        var target = Mod("target", "target.mod", "1.0.0");
        var result = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { source, target });
        var conflict = result.Diagnostics.SingleOrDefault(d => d.Code == NtlmodWorkspaceCoexistenceCodes.ManifestConflict);
        Check(conflict is not null, "manifest-conflict/declared-conflict-detected");
        Check(conflict is not null && conflict.ModDirectories.SequenceEqual(new[] { "mods/source", "mods/target" }), "manifest-conflict/both-sides");
    }

    private static void OrderIsIndependentOfInputOrder()
    {
        var a = Mod("alpha", "alpha.mod", "1.0.0", "shared.dat", "assets/missing.txt");
        var b = Mod("beta", "beta.mod", "1.0.0", "shared.dat", "Shared.dat");
        var c = Mod("gamma", "gamma.mod", "1.0.0", "shared.dat");
        var index = Index(Missing("alpha", "assets/missing.txt"));
        var priorities = new Dictionary<string, int> { ["mods/alpha"] = 1, ["mods/beta"] = 2, ["mods/gamma"] = 3 };
        var first = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { a, b, c }, index, priorities);
        var second = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(new[] { c, a, b }, index, priorities);
        Check(Signature(first) == Signature(second), "order/reversing-input-does-not-change-diagnostics");
        Check(first.Diagnostics.SequenceEqual(first.Diagnostics.OrderBy(d => d.Code, StringComparer.Ordinal)
            .ThenBy(d => d.ResourcePath, StringComparer.Ordinal).ThenBy(d => d.DependencyId, StringComparer.Ordinal)
            .ThenBy(d => string.Join("\0", d.ModDirectories), StringComparer.Ordinal).ThenBy(d => d.Message, StringComparer.Ordinal)),
            "order/diagnostics-sorted");
    }

    private static void AnalyzerDoesNotWrite()
    {
        var before = Snapshot(WorkspaceRoot);
        var mods = new[] { Mod("alpha", "alpha.mod", "1.0.0", "shared.dat"), Mod("beta", "beta.mod", "1.0.0", "shared.dat") };
        _ = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(mods, Index(Missing("alpha", "assets/missing.txt")),
            new Dictionary<string, int> { ["mods/alpha"] = 1, ["mods/beta"] = 2 });
        var after = Snapshot(WorkspaceRoot);
        Check(before == after, "no-write/workspace-snapshot-unchanged");
    }

    private static string Snapshot(string root)
    {
        return string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/') + "|" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
            .OrderBy(value => value, StringComparer.Ordinal));
    }
}
'@

    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8
    Push-Location $tempRoot
    try {
        & $dotnetPath build 'ntl-workspace-coexistence-test.csproj' -c Release --nologo -v minimal
        if ($LASTEXITCODE -ne 0) {
            Write-Output "ERROR: build failed with exit code $LASTEXITCODE"
            exit 2
        }

        $dll = Join-Path $tempRoot 'bin/Release/net9.0/ntl-workspace-coexistence-test.dll'
        if (-not (Test-Path -LiteralPath $dll)) {
            Write-Output "ERROR: test assembly not found: $dll"
            exit 2
        }

        $raw = & $dotnetPath $dll 2>&1
        $testExit = $LASTEXITCODE
        $runOutput = ($raw | Out-String)
        Write-Output $runOutput
        if ($runOutput -notmatch '(?m)^RESULT: ') {
            Write-Output 'ERROR: test program did not print a RESULT line'
            exit 2
        }
        if ($runOutput -notmatch '(?m)^RESULT: OK checks=[0-9]+ failures=0') {
            Write-Output 'ERROR: test program reported failures'
            exit 1
        }
        if ($testExit -ne 0) {
            Write-Output "ERROR: test program exit code $testExit"
            exit 1
        }
    }
    finally { Pop-Location }
}
finally {
    if ($Keep) { Write-Output "kept work directory: $tempRoot" }
    else { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
