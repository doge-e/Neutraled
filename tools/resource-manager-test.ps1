<#
.SYNOPSIS
    Task144 tests: workspace resource manager, rebuildable resource index and bounded changes.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodArchiveIo,
    NtlmodWorkspaceModel, NtlmodResourceManager), embeds the repository manifest schema, creates a
    real workspace tree on disk (workspace.json + mods/<id>/ntlmod.json + resources) and asserts:
    declaration checks, cross-mod duplicates and case collisions, reparse rejection, contained
    add/replace/delete/move with temporary-file cleanup, deterministic cache JSON, strict cache
    reading, staleness detection and rebuild, and unusable workspace roots.

    The script only writes inside its own temporary directory; it never writes into the repository.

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
if (-not (Test-Path (Join-Path $RepoRoot 'builder\NtlmodResourceManager.cs'))) {
    Write-Output "ERROR: NtlmodResourceManager.cs not found under $RepoRoot"
    exit 2
}
if (-not (Test-Path (Join-Path $RepoRoot 'builder\NtlmodWorkspaceModel.cs'))) {
    Write-Output "ERROR: NtlmodWorkspaceModel.cs not found under $RepoRoot"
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

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntlmod-resource-test-' + [guid]::NewGuid().ToString('N'))
$fixturesRoot = Join-Path $tempRoot 'fixtures'

function New-Fixture {
    param([string] $Name)
    $root = Join-Path $fixturesRoot $Name
    New-Item -ItemType Directory -Path (Join-Path $root 'mods') -Force | Out-Null
    $metadata = '{"name":"' + $Name + '","formatVersion":1}'
    Set-Content -LiteralPath (Join-Path $root 'workspace.json') -Value $metadata -Encoding UTF8 -NoNewline
    return $root
}

function New-Mod {
    param([string] $Fixture, [string] $DirectoryName, [string[]] $Resources)
    $modRoot = Join-Path (Join-Path $Fixture 'mods') $DirectoryName
    New-Item -ItemType Directory -Path $modRoot -Force | Out-Null
    $items = @()
    foreach ($resource in $Resources) {
        $items += '{"path":"' + $resource + '","kind":"asset"}'
    }
    $json = '{"manifestVersion":2,"id":"' + $DirectoryName + '","name":"' + $DirectoryName + '","version":"1.0.0","resources":[' + ($items -join ',') + ']}'
    Set-Content -LiteralPath (Join-Path $modRoot 'ntlmod.json') -Value $json -Encoding UTF8 -NoNewline
    return $modRoot
}

function New-FixtureFile {
    param([string] $Path, [string] $Content)
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    [IO.File]::WriteAllText($Path, $Content)
}

function New-FixtureJunction {
    param([string] $Path, [string] $Target)
    $null = & cmd.exe /c mklink /J $Path $Target
    if ($LASTEXITCODE -ne 0) {
        throw "could not create junction $Path"
    }
}

function Remove-FixtureJunction {
    param([string] $Path)
    try {
        if (Test-Path -LiteralPath $Path) {
            [IO.Directory]::Delete($Path, $false)
        }
    }
    catch {
    }
}

New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $clean = New-Fixture 'clean'
    $cleanMod = New-Mod $clean 'alpha' @('assets/a.txt')
    New-FixtureFile (Join-Path $cleanMod 'assets\a.txt') 'abc'

    $declarations = New-Fixture 'declarations'
    $declarationsMod = New-Mod $declarations 'alpha' @('assets/ok.txt', 'assets/missing.txt', 'assets/folder', 'assets/CaseOnce.txt', 'assets/dup.txt', 'assets/dup.txt')
    New-FixtureFile (Join-Path $declarationsMod 'assets\ok.txt') 'ok'
    New-FixtureFile (Join-Path $declarationsMod 'assets\caseonce.txt') 'c'
    New-FixtureFile (Join-Path $declarationsMod 'assets\dup.txt') 'd'
    New-FixtureFile (Join-Path $declarationsMod 'assets\extra.txt') 'e'
    New-Item -ItemType Directory -Path (Join-Path $declarationsMod 'assets\folder') -Force | Out-Null

    $duplicate = New-Fixture 'duplicate'
    $duplicateAlpha = New-Mod $duplicate 'alpha' @('assets/x.txt')
    New-FixtureFile (Join-Path $duplicateAlpha 'assets\x.txt') 'alpha-x'
    $duplicateBeta = New-Mod $duplicate 'beta' @('assets/x.txt')
    New-FixtureFile (Join-Path $duplicateBeta 'assets\x.txt') 'beta-x'

    $caseclash = New-Fixture 'caseclash'
    $caseclashAlpha = New-Mod $caseclash 'alpha' @('Assets/Case.txt')
    New-FixtureFile (Join-Path $caseclashAlpha 'Assets\Case.txt') 'alpha-case'
    $caseclashBeta = New-Mod $caseclash 'beta' @('assets/case.txt')
    New-FixtureFile (Join-Path $caseclashBeta 'assets\case.txt') 'beta-case'

    $casefiles = New-Fixture 'casefiles'
    $casefilesMod = New-Mod $casefiles 'alpha' @('assets/case.txt')
    $casefilesAssets = Join-Path $casefilesMod 'assets'
    New-Item -ItemType Directory -Path $casefilesAssets -Force | Out-Null
    & fsutil.exe file setCaseSensitiveInfo $casefilesAssets enable 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) {
        [IO.File]::WriteAllText((Join-Path $casefilesAssets 'case.txt'), 'lower')
        [IO.File]::WriteAllText((Join-Path $casefilesAssets 'Case.txt'), 'upper')
    }

    $reparse = New-Fixture 'reparse'
    $reparseMod = New-Mod $reparse 'alpha' @('assets/a.txt')
    New-FixtureFile (Join-Path $reparseMod 'assets\a.txt') 'abc'
    $outside = Join-Path $fixturesRoot 'reparse-outside'
    New-Item -ItemType Directory -Path $outside -Force | Out-Null
    New-FixtureFile (Join-Path $outside 'target.txt') 'outside-target'
    New-FixtureJunction (Join-Path $reparseMod 'assets\linked') $outside
    New-FixtureJunction (Join-Path $reparse 'mods\linkedmod') $outside

    $mutations = New-Fixture 'mutations'
    $mutationsMod = New-Mod $mutations 'alpha' @('assets/a.txt')
    New-FixtureFile (Join-Path $mutationsMod 'assets\a.txt') 'abc'
    New-FixtureFile (Join-Path $mutationsMod 'assets\keep.txt') 'keep'
    $mutationsBeta = New-Mod $mutations 'beta' @('assets/x.txt')
    New-FixtureFile (Join-Path $mutationsBeta 'assets\x.txt') 'bx'

    $faults = New-Fixture 'faults'
    $faultsMod = New-Mod $faults 'alpha' @('assets/a.txt')
    New-FixtureFile (Join-Path $faultsMod 'assets\a.txt') 'abc'

    $index = New-Fixture 'index'
    $indexMod = New-Mod $index 'alpha' @('assets/a.txt')
    New-FixtureFile (Join-Path $indexMod 'assets\a.txt') 'abc'

    $nomods = Join-Path $fixturesRoot 'nomods'
    New-Item -ItemType Directory -Path $nomods -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $nomods 'workspace.json') -Value '{"name":"no mods","formatVersion":1}' -Encoding UTF8 -NoNewline

    Set-Content -LiteralPath (Join-Path $fixturesRoot 'notadir.txt') -Value 'not a directory' -Encoding UTF8 -NoNewline

    New-FixtureJunction (Join-Path $fixturesRoot 'rootlink') $clean

    $csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>ntl-resource-test</AssemblyName>
    <RootNamespace>NtlResourceTest</RootNamespace>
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
    <Compile Include="__REPO_ROOT__\builder\NtlmodResourceManager.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>
'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)
    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-resource-test.csproj') -Value $csproj -Encoding UTF8

    $program = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;
    private static int _skips;
    private static string _fixtures = "";

    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("RESULT: FAIL no-fixtures-argument");
            return 1;
        }
        _fixtures = args[0];
        if (!Directory.Exists(_fixtures))
        {
            Console.WriteLine("RESULT: FAIL fixtures-missing");
            return 1;
        }
        Console.WriteLine("fixtures-root: " + _fixtures);

        RunSection("clean", CleanWorkspace);
        RunSection("declarations", DeclarationWorkspace);
        RunSection("duplicate", CrossModDuplicateWorkspace);
        RunSection("case-clash", CrossModCaseWorkspace);
        RunSection("case-files", CaseSensitiveFilesWorkspace);
        RunSection("reparse", ReparseWorkspace);
        RunSection("mutations", MutationWorkspace);
        RunSection("faults", FaultInjectionWorkspace);
        RunSection("index-cache", IndexCacheWorkspace);
        RunSection("roots", UnusableRoots);

        Console.WriteLine("SKIP=" + _skips);
        Console.WriteLine((_failures == 0 ? "RESULT: OK" : "RESULT: FAIL") +
                          " checks=" + _checks + " failures=" + _failures +
                          (_skips > 0 ? " skips=" + _skips : ""));
        return _failures == 0 ? 0 : 1;
    }

    private static void RunSection(string name, Action action)
    {
        Observe("section: " + name);
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _checks++;
            _failures++;
            Console.WriteLine("FAIL section " + name + " threw :: " + ex.GetType().FullName + ": " + ex.Message);
        }
    }

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok)
        {
            Console.WriteLine("PASS " + label);
            return;
        }
        _failures++;
        Console.WriteLine("FAIL " + label + (detail.Length > 0 ? " :: " + detail : ""));
    }

    private static void Reject(NtlmodResourceOperationResult result, string code, string label)
    {
        Check(!result.Ok && result.HasCode(code), label, OpText(result));
    }

    private static void Skip(string label, string detail)
    {
        _skips++;
        Console.WriteLine("SKIP " + label + " :: " + detail);
    }

    private static void Observe(string text)
    {
        Console.WriteLine("OBSERVE " + text);
    }

    private static void CleanWorkspace()
    {
        var root = Root("clean");
        var manager = new NtlmodResourceManager(root);
        Check(manager.IsUsable, "clean: workspace root is usable");
        Check(manager.IndexRelativePath == ".ntl/cache/resource-index.json", "clean: index path follows the workspace layout");
        Check(PathEquals(manager.IndexFilePath, Path.Combine(root, ".ntl", "cache", "resource-index.json")),
            "clean: index file path is rooted at the workspace");
        Check(!File.Exists(manager.IndexFilePath), "clean: nothing is written before LoadOrRebuild");
        Check(PathEquals(manager.RootPath, root), "clean: RootPath is the normalized workspace root");

        var index = manager.BuildIndex();
        Check(ReferenceEquals(manager.Index, index), "clean: Index publishes the result of BuildIndex");
        Check(manager.Diagnostics.Count == index.Diagnostics.Count, "clean: manager.Diagnostics mirrors the index");
        Check(!File.Exists(manager.IndexFilePath), "clean: BuildIndex does not write the cache file");
        Check(index.Count == 4, "clean: index lists the mod directory, assets directory, manifest and resource",
            "count=" + index.Count + " paths=" + string.Join(",", index.Records.Select(r => r.Path)));
        Check(index.FileCount == 2, "clean: file count is the manifest and the asset", "fileCount=" + index.FileCount);
        Check(index.DirectoryCount == 2, "clean: directory count is the mod root and the assets directory",
            "directoryCount=" + index.DirectoryCount);
        Check(index.DeclaredCount == 1, "clean: one declared resource", "declared=" + index.DeclaredCount);
        Check(index.MissingCount == 0, "clean: no missing resources");
        Check(index.ErrorCount == 0 && index.WarningCount == 0, "clean: no errors and no warnings",
            DiagText(index.Diagnostics));

        var asset = index.Find("mods/alpha/assets/a.txt");
        Check(asset is not null, "clean: the declared resource is indexed by its workspace path");
        Check(asset is not null && asset.Kind == NtlmodResourceKind.File, "clean: the resource record kind is file",
            asset is null ? "null" : asset.Kind.ToString());
        Check(asset is not null && asset.Length == 3, "clean: the resource record carries the file length",
            "length=" + (asset is null ? "null" : asset.Length.ToString()));
        Check(asset is not null && asset.DeclaredByManifest, "clean: the resource record is marked declared");
        Check(asset is not null && !asset.CaseOnlyMatch, "clean: an exact declaration match is not case-only");
        Check(asset is not null && asset.Sha256 is null, "clean: records do not eagerly compute digests");
        Check(index.LastWriteUtcTicks.TryGetValue("mods/alpha/assets/a.txt", out var assetTicks) && assetTicks > 0,
            "clean: the index records a last-write timestamp for the asset");
        Check(index.Find("mods/alpha/assets/A.TXT") is not null, "clean: index lookup uses Windows case semantics");

        Check(manager.TryGet("mods/alpha/assets/a.txt", out var fetched) && fetched is not null,
            "clean: TryGet resolves the workspace path");
        Check(manager.TryGet("mods/alpha/assets/a.txt", out var fetchedAgain) && fetchedAgain is not null && fetchedAgain.Length == 3,
            "clean: TryGet answers from the index");
        Check(!manager.TryGet("mods/alpha/assets/absent.txt", out var absentRecord) || absentRecord is null,
            "clean: TryGet on an unindexed path yields no record");
        Check(!manager.TryGet("../outside.txt", out var escapedRecord) || escapedRecord is null,
            "clean: TryGet rejects escaping paths without throwing");
        Check(!manager.TryGet("C:/absolute.txt", out var driveRecord) || driveRecord is null,
            "clean: TryGet rejects drive rooted paths");

        Check(manager.Exists("mods/alpha/assets/a.txt"), "clean: Exists reports the asset");
        Check(manager.Exists("mods/alpha/ntlmod.json"), "clean: Exists reports the manifest");
        Check(!manager.Exists("mods/alpha/assets/nope.txt"), "clean: Exists reports a missing asset");
        Check(!manager.Exists("mods/alpha/assets/a.txt/child"), "clean: Exists reports an impossible child path");
        Check(!manager.Exists("D:/elsewhere/a.txt"), "clean: Exists rejects drive rooted paths");
        Check(!manager.Exists("mods/../alpha/assets/a.txt"), "clean: Exists rejects traversal paths");

        var meta = manager.GetMetadata("mods/alpha/assets/a.txt");
        Check(meta is not null, "clean: GetMetadata resolves the asset");
        Check(meta is not null && meta.Kind == NtlmodResourceKind.File, "clean: metadata kind is file");
        Check(meta is not null && meta.Length == 3, "clean: metadata length is the indexed length",
            "length=" + (meta is null ? "null" : meta.Length.ToString()));
        Check(meta is not null && meta.LastWriteTimeUtc is not null, "clean: metadata carries the last write time");
        Check(meta is not null && meta.LastWriteTimeUtc is not null &&
              Math.Abs((meta.LastWriteTimeUtc.Value - File.GetLastWriteTimeUtc(Path.Combine(root, "mods", "alpha", "assets", "a.txt"))).TotalSeconds) < 2.0,
            "clean: metadata last write time matches the disk file");
        Check(meta is not null && meta.DeclaredByManifest, "clean: metadata is marked declared");
        Check(meta is not null && ShaEquals(meta.Sha256, Digest("abc")), "clean: metadata digest matches the file content",
            "sha=" + (meta is null ? "null" : meta.Sha256));
        var metaAgain = manager.GetMetadata("mods/alpha/assets/a.txt");
        Check(metaAgain is not null && meta is not null && metaAgain.Sha256 == meta.Sha256,
            "clean: metadata digests are stable across calls");
        var assetDirectory = manager.GetMetadata("mods/alpha/assets");
        Check(assetDirectory is not null && assetDirectory.Kind == NtlmodResourceKind.Directory,
            "clean: a directory is metadata reachable");
        Check(assetDirectory is not null && assetDirectory.Length == 0 && assetDirectory.Sha256 is null,
            "clean: directories carry no length and no digest");
        var absentMeta = manager.GetMetadata("mods/alpha/assets/absent.txt");
        Check(absentMeta is not null && absentMeta.Kind == NtlmodResourceKind.Missing,
            "clean: metadata for a legal but absent path reports missing");
        Check(manager.GetMetadata("../outside.txt") is null, "clean: GetMetadata rejects escaping paths");
        Check(manager.GetMetadata("mods/alpha/../../outside.txt") is null, "clean: GetMetadata rejects traversal paths");
        Check(manager.GetMetadata(null) is null, "clean: GetMetadata rejects a null path");

        var again = manager.BuildIndex();
        Check(again.ToJson() == index.ToJson(), "clean: two enumerations serialize to identical bytes");
        var other = new NtlmodResourceManager(root);
        Check(other.BuildIndex().ToJson() == index.ToJson(), "clean: a second manager on the same tree is byte identical");
        Check(!File.Exists(other.IndexFilePath) && !File.Exists(manager.IndexFilePath),
            "clean: repeated builds still do not write the cache file");

        var files = manager.EnumerateFiles().ToList();
        Check(files.Count == 2, "clean: EnumerateFiles yields the manifest and the asset", "count=" + files.Count);
        Check(files.All(f => f.Kind == NtlmodResourceKind.File), "clean: EnumerateFiles only yields files");
        Check(files.Any(f => f.Path == "mods/alpha/ntlmod.json"), "clean: EnumerateFiles includes the manifest");
        var enumerated = manager.Enumerate().ToList();
        Check(enumerated.Count == index.Count, "clean: Enumerate yields every record");
        Check(enumerated.All(r => !r.Path.Contains('\\')), "clean: record paths are normalized to forward slashes");
        Check(IsSorted(enumerated.Select(r => r.Path).ToList()), "clean: records are sorted by ordinal path");

        var mismatched = new NtlmodResourceManager(root, new NtlmodWorkspaceOpenResult { RootPath = Root("clean-other") });
        var mismatchedIndex = mismatched.BuildIndex();
        Check(HasCode(mismatchedIndex.Diagnostics, NtlmodWorkspaceCodes.MetadataInvalid),
            "clean: an open result for another workspace root yields WS-METADATA-INVALID", DiagText(mismatchedIndex.Diagnostics));
        Check(mismatchedIndex.Count == index.Count, "clean: a mismatching open result does not change the scan");

        var add = manager.AddFile("alpha", "assets/lazy.txt", Encoding.UTF8.GetBytes("aaa"));
        Check(add.Ok, "clean: AddFile outside the declaration set is allowed", OpText(add));
        var lazyMeta = manager.GetMetadata("mods/alpha/assets/lazy.txt");
        Check(lazyMeta is not null && lazyMeta.Length == 3, "clean: metadata length is a snapshot of the index");
        File.WriteAllText(Path.Combine(root, "mods", "alpha", "assets", "lazy.txt"), "bbbb");
        Check(lazyMeta is not null && lazyMeta.Length == 3, "clean: the cached length does not follow the disk");
        Check(lazyMeta is not null && ShaEquals(lazyMeta.Sha256, Digest("bbbb")),
            "clean: the digest is computed lazily from the current disk content",
            "sha=" + (lazyMeta is null ? "null" : lazyMeta.Sha256));
        Check(lazyMeta is not null && ShaEquals(lazyMeta.Sha256, Digest("bbbb")),
            "clean: the digest is cached after the first read");
        File.Delete(Path.Combine(root, "mods", "alpha", "assets", "lazy.txt"));
        Check(lazyMeta is not null && ShaEquals(lazyMeta.Sha256, Digest("bbbb")),
            "clean: the digest stays cached after the file is gone");
        Check(!File.Exists(Path.Combine(root, "mods", "alpha", "assets", "lazy.txt")),
            "clean: the lazy digest probe file is removed");
    }

    private static void DeclarationWorkspace()
    {
        var root = Root("declarations");
        var manager = new NtlmodResourceManager(root);
        var index = manager.BuildIndex();
        Observe("declarations diagnostics: " + DiagText(index.Diagnostics));

        Check(manager.IsUsable, "declarations: workspace root is usable");
        Check(HasCode(index.Diagnostics, NtlmodResourceCodes.DeclaredMissing),
            "declarations: a declared but absent resource yields RES-DECLARED-MISSING");
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.DeclaredMissing) == 1,
            "declarations: the missing declaration is reported once");
        var missingDiagnostic = FindDiagnostic(index.Diagnostics, NtlmodResourceCodes.DeclaredMissing);
        Check(missingDiagnostic is not null && missingDiagnostic.Severity == NtlmodWorkspaceSeverity.Error,
            "declarations: a missing declaration is an error");
        Check(missingDiagnostic is not null && PathEquals(missingDiagnostic.Path, "mods/alpha/assets/missing.txt"),
            "declarations: the missing diagnostic names the declared path");
        var missingRecord = index.Find("mods/alpha/assets/missing.txt");
        Check(missingRecord is not null && missingRecord.Kind == NtlmodResourceKind.Missing && missingRecord.DeclaredByManifest,
            "declarations: the missing declaration is indexed as a missing record");
        Check(index.MissingCount == 1, "declarations: exactly one missing record", "missing=" + index.MissingCount);

        Check(HasCode(index.Diagnostics, NtlmodResourceCodes.DeclaredDirectory),
            "declarations: a declared directory yields RES-DECLARED-DIRECTORY");
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.DeclaredDirectory) == 1,
            "declarations: the declared directory is reported once");
        var directoryDiagnostic = FindDiagnostic(index.Diagnostics, NtlmodResourceCodes.DeclaredDirectory);
        Check(directoryDiagnostic is not null && PathEquals(directoryDiagnostic.Path, "mods/alpha/assets/folder"),
            "declarations: the declared directory diagnostic names the directory");
        var folderRecord = index.Find("mods/alpha/assets/folder");
        Check(folderRecord is not null && folderRecord.Kind == NtlmodResourceKind.Directory && !folderRecord.DeclaredByManifest,
            "declarations: the declared directory is not treated as a declared file");
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.DeclaredCase) == 1,
            "declarations: a declared directory does not generate a case warning");

        Check(HasCode(index.Diagnostics, NtlmodResourceCodes.DeclaredCase),
            "declarations: a case-only declaration match yields RES-DECLARED-CASE");
        var caseDiagnostic = FindDiagnostic(index.Diagnostics, NtlmodResourceCodes.DeclaredCase);
        Check(caseDiagnostic is not null && caseDiagnostic.Severity == NtlmodWorkspaceSeverity.Warning,
            "declarations: a case-only match is a warning");
        var caseRecord = index.Find("mods/alpha/assets/caseonce.txt");
        Check(caseRecord is not null && caseRecord.CaseOnlyMatch && caseRecord.DeclaredByManifest,
            "declarations: the case-only match is flagged on the record");
        Check(index.Records.Count(r => PathEquals(r.Path, "mods/alpha/assets/caseonce.txt")) == 1,
            "declarations: the case-only declaration does not create a second record");

        var undeclared = index.Diagnostics.Where(d => d.Code == NtlmodResourceCodes.Undeclared).ToList();
        Check(undeclared.Count == 1, "declarations: exactly one undeclared file", DiagText(index.Diagnostics));
        Check(undeclared.Any(d => PathEquals(d.Path, "mods/alpha/assets/extra.txt")),
            "declarations: the undeclared file is named");
        Check(undeclared.All(d => d.Severity == NtlmodWorkspaceSeverity.Info),
            "declarations: an undeclared file is informational");
        Check(!undeclared.Any(d => d.Path is not null && d.Path.EndsWith("ntlmod.json", StringComparison.OrdinalIgnoreCase)),
            "declarations: the manifest itself is not reported undeclared");

        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.DuplicateDeclared) == 1,
            "declarations: a duplicate declaration inside one manifest is reported once",
            DiagText(index.Diagnostics));
        Check(index.Diagnostics.Any(d => d.Code == NtlmodWorkspaceCodes.ModManifestInvalid),
            "declarations: the duplicate declaration also surfaces as WS-MOD-MANIFEST-INVALID");
        Check(index.DeclaredCount == 4, "declarations: four declarations resolve to records", "declared=" + index.DeclaredCount);
        Check(index.ErrorCount == 4, "declarations: four errors are expected", "errors=" + index.ErrorCount);
        Check(index.WarningCount == 1, "declarations: one warning is expected", "warnings=" + index.WarningCount);
    }

    private static void CrossModDuplicateWorkspace()
    {
        var root = Root("duplicate");
        var manager = new NtlmodResourceManager(root);
        var index = manager.BuildIndex();
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.DuplicateDeclared) == 2,
            "duplicate: two mods declaring the same path yield RES-DUPLICATE-DECLARED for each declaration",
            DiagText(index.Diagnostics));
        var duplicates = index.Diagnostics.Where(d => d.Code == NtlmodResourceCodes.DuplicateDeclared).ToList();
        Check(duplicates.Any(d => d.ModId == "alpha") && duplicates.Any(d => d.ModId == "beta"),
            "duplicate: both declaring mods are named");
        Check(!HasCode(index.Diagnostics, NtlmodResourceCodes.CaseCollision),
            "duplicate: an identical path is not reported as a case collision");
        var alphaRecord = index.Find("mods/alpha/assets/x.txt");
        var betaRecord = index.Find("mods/beta/assets/x.txt");
        Check(alphaRecord is not null && alphaRecord.DeclaredByManifest,
            "duplicate: the first mod's file is still indexed as declared");
        Check(betaRecord is not null && betaRecord.DeclaredByManifest,
            "duplicate: the second mod's file is still indexed as declared");
        Check(!HasCode(index.Diagnostics, NtlmodResourceCodes.DeclaredMissing),
            "duplicate: both copies of the resource exist on disk");
        Check(index.DeclaredCount == 2, "duplicate: both declarations are marked", "declared=" + index.DeclaredCount);
    }

    private static void CrossModCaseWorkspace()
    {
        var root = Root("caseclash");
        var manager = new NtlmodResourceManager(root);
        var index = manager.BuildIndex();
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.CaseCollision) == 2,
            "case-clash: two mods declaring paths that differ only by case yield RES-CASE-COLLISION for each",
            DiagText(index.Diagnostics));
        var collisions = index.Diagnostics.Where(d => d.Code == NtlmodResourceCodes.CaseCollision).ToList();
        Check(collisions.Any(d => d.Message.Contains("Assets/Case.txt", StringComparison.Ordinal) &&
                                  d.Message.Contains("assets/case.txt", StringComparison.Ordinal)),
            "case-clash: the collision message names both variants", string.Join(" | ", collisions.Select(d => d.Message)));
        Check(!HasCode(index.Diagnostics, NtlmodResourceCodes.DuplicateDeclared),
            "case-clash: different case is not reported as a plain duplicate");
        var alphaRecord = index.Find("mods/alpha/Assets/Case.txt");
        var betaRecord = index.Find("mods/beta/assets/case.txt");
        Check(alphaRecord is not null && alphaRecord.DeclaredByManifest && !alphaRecord.CaseOnlyMatch,
            "case-clash: the first mod's exact match is declared");
        Check(betaRecord is not null && betaRecord.DeclaredByManifest && !betaRecord.CaseOnlyMatch,
            "case-clash: the second mod's exact match is declared");
        Check(!HasCode(index.Diagnostics, NtlmodResourceCodes.DeclaredMissing),
            "case-clash: no declared resource is missing");
    }

    private static void CaseSensitiveFilesWorkspace()
    {
        var root = Root("casefiles");
        var manager = new NtlmodResourceManager(root);
        var lower = Path.Combine(root, "mods", "alpha", "assets", "case.txt");
        var upper = Path.Combine(root, "mods", "alpha", "assets", "Case.txt");
        if (!File.Exists(lower) || !File.Exists(upper) || File.ReadAllText(lower) == File.ReadAllText(upper))
        {
            Skip("case-files: two files that differ only by case cannot be created on this volume",
                "lower=" + File.Exists(lower) + " upper=" + File.Exists(upper));
            return;
        }
        var index = manager.BuildIndex();
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.CaseCollision) == 2,
            "case-files: two on-disk files that differ only by case yield RES-CASE-COLLISION for each",
            DiagText(index.Diagnostics));
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.DeclaredCase) == 1,
            "case-files: the declaration matches one file exactly and the other only by case");
        Check(index.Records.Any(r => r.Path.EndsWith("/case.txt", StringComparison.Ordinal)) &&
              index.Records.Any(r => r.Path.EndsWith("/Case.txt", StringComparison.Ordinal)),
            "case-files: both physical files are indexed with their own spelling");
        var exactRecord = index.Records.First(r => r.Path.EndsWith("/case.txt", StringComparison.Ordinal));
        var caseOnlyRecord = index.Records.First(r => r.Path.EndsWith("/Case.txt", StringComparison.Ordinal));
        Check(exactRecord.DeclaredByManifest && !exactRecord.CaseOnlyMatch,
            "case-files: the exactly spelled file is the declaration match");
        Check(caseOnlyRecord.DeclaredByManifest && caseOnlyRecord.CaseOnlyMatch,
            "case-files: the differently spelled file is flagged as a case-only match");
    }

    private static void ReparseWorkspace()
    {
        var root = Root("reparse");
        var outside = Path.Combine(_fixtures, "reparse-outside");
        var manager = new NtlmodResourceManager(root);
        Check(manager.IsUsable, "reparse: the workspace root itself is usable");
        var index = manager.BuildIndex();
        Check(HasCode(index.Diagnostics, NtlmodResourceCodes.ReparsePoint),
            "reparse: a junction inside a mod yields RES-REPARSE-POINT");
        Check(CountCode(index.Diagnostics, NtlmodResourceCodes.ReparsePoint) == 2,
            "reparse: the junction inside the mod and the junction mod entry are both reported",
            DiagText(index.Diagnostics));
        Check(index.Diagnostics.Where(d => d.Code == NtlmodResourceCodes.ReparsePoint)
                .All(d => d.Severity == NtlmodWorkspaceSeverity.Error),
            "reparse: a junction is an error");
        Check(index.Records.All(r => !r.Path.EndsWith("target.txt", StringComparison.OrdinalIgnoreCase)),
            "reparse: nothing behind the junction is indexed");
        Check(index.Records.All(r => !PathEquals(r.Path, "mods/alpha/assets/linked")),
            "reparse: the junction itself is not indexed");
        Check(index.Records.All(r => !PathEquals(r.Path, "mods/linkedmod")),
            "reparse: a junction mod directory is not indexed");
        Check(!manager.Exists("mods/alpha/assets/linked"), "reparse: Exists refuses the junction");
        Check(!manager.Exists("mods/alpha/assets/linked/target.txt"), "reparse: Exists refuses a path behind the junction");

        var add = manager.AddFile("alpha", "assets/linked/new.txt", Encoding.UTF8.GetBytes("x"));
        Reject(add, NtlmodResourceCodes.ReparsePoint, "reparse: AddFile through a junction parent is refused");
        Check(!File.Exists(Path.Combine(outside, "new.txt")), "reparse: the refused add did not write outside the workspace");

        var replace = manager.ReplaceFile("alpha", "assets/linked/target.txt", Encoding.UTF8.GetBytes("x"));
        Reject(replace, NtlmodResourceCodes.ReparsePoint, "reparse: ReplaceFile through a junction parent is refused");

        var delete = manager.DeleteFile("alpha", "assets/linked/target.txt");
        Reject(delete, NtlmodResourceCodes.ReparsePoint, "reparse: DeleteFile through a junction parent is refused");

        var move = manager.MoveFile("alpha", "assets/linked/target.txt", "assets/moved.txt");
        Reject(move, NtlmodResourceCodes.ReparsePoint, "reparse: MoveFile through a junction parent is refused");

        var outsideTarget = Path.Combine(outside, "target.txt");
        Check(File.Exists(outsideTarget), "reparse: the junction target still exists");
        Check(File.ReadAllText(outsideTarget) == "outside-target", "reparse: the junction target is unchanged");
        Check(!File.Exists(Path.Combine(root, "mods", "alpha", "assets", "moved.txt")),
            "reparse: the refused move created nothing inside the mod");
        Check(TemporaryFiles(root).Length == 0, "reparse: refused changes leave no temporary file");

        var inModAdd = manager.AddFile("alpha", "assets/inmod.txt", Encoding.UTF8.GetBytes("ok"));
        Check(inModAdd.Ok, "reparse: a sibling path outside the junction is still writable", OpText(inModAdd));
    }

    private static void MutationWorkspace()
    {
        var root = Root("mutations");
        var alphaRoot = Path.Combine(root, "mods", "alpha");
        var manifestPath = Path.Combine(alphaRoot, "ntlmod.json");
        var manifestBefore = File.ReadAllBytes(manifestPath);
        var manager = new NtlmodResourceManager(root);
        var index = manager.BuildIndex();
        Check(manager.IsUsable, "mutations: workspace root is usable");
        Check(index.Find("mods/alpha/assets/a.txt") is { DeclaredByManifest: true },
            "mutations: the declared resource starts out present");

        var add = manager.AddFile("alpha", "assets/new.txt", Encoding.UTF8.GetBytes("hello"));
        Check(add.Ok, "mutations: AddFile creates a new file", OpText(add));
        Check(add.Length == 5, "mutations: AddFile reports the written length", "length=" + add.Length);
        Check(ShaEquals(add.Sha256, Digest("hello")), "mutations: AddFile reports the written digest", "sha=" + add.Sha256);
        Check(PathEquals(add.Path, "mods/alpha/assets/new.txt"), "mutations: AddFile reports the workspace path");
        Check(File.ReadAllText(Path.Combine(alphaRoot, "assets", "new.txt")) == "hello",
            "mutations: AddFile wrote the bytes to disk");
        var addedRecord = manager.Index.Find("mods/alpha/assets/new.txt");
        Check(addedRecord is not null && addedRecord.Kind == NtlmodResourceKind.File && addedRecord.Length == 5,
            "mutations: AddFile updates the index without a rebuild");
        Check(addedRecord is not null && !addedRecord.DeclaredByManifest,
            "mutations: the new file is not declared by the manifest");
        Check(manager.Index.Diagnostics.Any(d => d.Code == NtlmodResourceCodes.Undeclared && PathEquals(d.Path, "mods/alpha/assets/new.txt")),
            "mutations: the new undeclared file is reported");

        var backslash = manager.AddFile("alpha", "assets\\win.txt", Encoding.UTF8.GetBytes("w"));
        Check(backslash.Ok && PathEquals(backslash.Path, "mods/alpha/assets/win.txt"),
            "mutations: AddFile normalizes a backslash separator", OpText(backslash));

        var workspaceRelative = manager.AddFile("alpha", "mods/alpha/assets/ws.txt", Encoding.UTF8.GetBytes("w"));
        Check(workspaceRelative.Ok && PathEquals(workspaceRelative.Path, "mods/alpha/assets/ws.txt"),
            "mutations: AddFile accepts a workspace-relative path for the same mod", OpText(workspaceRelative));

        var nested = manager.AddFile("alpha", "assets/deep/nested/deep.txt", Encoding.UTF8.GetBytes("d"));
        Check(nested.Ok && File.Exists(Path.Combine(alphaRoot, "assets", "deep", "nested", "deep.txt")),
            "mutations: AddFile creates missing parent directories", OpText(nested));
        Check(manager.Exists("mods/alpha/assets/deep/nested/deep.txt"), "mutations: the nested file is indexed");

        var existing = manager.AddFile("alpha", "assets/a.txt", Encoding.UTF8.GetBytes("overwrite"));
        Reject(existing, NtlmodResourceCodes.TargetExists, "mutations: AddFile refuses an existing target");
        Check(File.ReadAllText(Path.Combine(alphaRoot, "assets", "a.txt")) == "abc",
            "mutations: the refused add did not touch the existing file");
        Check(manager.GetMetadata("mods/alpha/assets/a.txt") is { Length: 3 },
            "mutations: the existing record keeps its length");

        var ontoDirectory = manager.AddFile("alpha", "assets", Encoding.UTF8.GetBytes("x"));
        Reject(ontoDirectory, NtlmodResourceCodes.FileDirectoryConflict, "mutations: AddFile refuses a directory target");
        var throughFile = manager.AddFile("alpha", "assets/a.txt/child.txt", Encoding.UTF8.GetBytes("x"));
        Reject(throughFile, NtlmodResourceCodes.FileDirectoryConflict,
            "mutations: AddFile refuses a parent chain that contains a file");

        var nullContent = manager.AddFile("alpha", "assets/null.txt", null);
        Reject(nullContent, NtlmodResourceCodes.InvalidArgument, "mutations: AddFile refuses null content");
        Check(!File.Exists(Path.Combine(alphaRoot, "assets", "null.txt")), "mutations: a null content add created nothing");

        var unknownMod = manager.AddFile("gamma", "assets/g.txt", Encoding.UTF8.GetBytes("g"));
        Reject(unknownMod, NtlmodResourceCodes.InvalidArgument, "mutations: an unknown mod id is rejected");

        var crossMod = manager.AddFile("alpha", Path.Combine("mods", "beta", "assets", "x.txt"), Encoding.UTF8.GetBytes("cross"));
        Reject(crossMod, NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a path owned by another mod");
        Check(File.ReadAllText(Path.Combine(root, "mods", "beta", "assets", "x.txt")) == "bx",
            "mutations: the other mod's file is untouched");

        Reject(manager.AddFile("alpha", "../escape.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a parent-directory escape");
        Reject(manager.AddFile("alpha", "..\\escape.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a backslash parent-directory escape");
        Reject(manager.AddFile("alpha", "assets/../../escape.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a nested parent-directory escape");
        Reject(manager.AddFile("alpha", "C:/escape.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a drive-rooted path");
        Reject(manager.AddFile("alpha", "/escape.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a rooted path");
        Reject(manager.AddFile("alpha", "C:escape.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.PathEscape, "mutations: AddFile refuses a drive-relative path");
        Reject(manager.AddFile("alpha", "", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.InvalidPath, "mutations: AddFile refuses an empty path");
        Reject(manager.AddFile("alpha", "mods/alpha", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.InvalidPath, "mutations: AddFile refuses the mod directory itself");
        Reject(manager.AddFile("alpha", "assets/", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.InvalidPath, "mutations: AddFile refuses a trailing separator");
        Check(!File.Exists(Path.Combine(root, "escape.txt")) && !File.Exists(Path.Combine(_fixtures, "escape.txt")),
            "mutations: no refused add escaped the workspace");
        Check(TemporaryFiles(root).Length == 0, "mutations: refused adds leave no temporary file");

        var replace = manager.ReplaceFile("alpha", "assets/keep.txt", Encoding.UTF8.GetBytes("kept!"));
        Check(replace.Ok && replace.Length == 5, "mutations: ReplaceFile rewrites an existing file", OpText(replace));
        Check(File.ReadAllText(Path.Combine(alphaRoot, "assets", "keep.txt")) == "kept!",
            "mutations: ReplaceFile wrote the new content");
        Check(manager.GetMetadata("mods/alpha/assets/keep.txt") is { Length: 5 },
            "mutations: ReplaceFile updates the indexed length");
        Reject(manager.ReplaceFile("alpha", "assets/none.txt", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.TargetMissing, "mutations: ReplaceFile refuses a missing target");
        Check(!File.Exists(Path.Combine(alphaRoot, "assets", "none.txt")), "mutations: ReplaceFile created nothing");
        Reject(manager.ReplaceFile("alpha", "assets", Encoding.UTF8.GetBytes("x")),
            NtlmodResourceCodes.FileDirectoryConflict, "mutations: ReplaceFile refuses a directory target");
        Reject(manager.ReplaceFile("alpha", "assets/keep.txt", null),
            NtlmodResourceCodes.InvalidArgument, "mutations: ReplaceFile refuses null content");

        var delete = manager.DeleteFile("alpha", "assets/keep.txt");
        Check(delete.Ok && delete.Length == 5, "mutations: DeleteFile removes the file and reports its length", OpText(delete));
        Check(!File.Exists(Path.Combine(alphaRoot, "assets", "keep.txt")), "mutations: DeleteFile removed the file");
        Check(!delete.HasCode(NtlmodResourceCodes.ManifestUpdateRequired),
            "mutations: deleting an undeclared file needs no manifest update");
        Check(manager.Index.Find("mods/alpha/assets/keep.txt") is null, "mutations: DeleteFile updates the index");
        Reject(manager.DeleteFile("alpha", "assets/keep.txt"),
            NtlmodResourceCodes.TargetMissing, "mutations: DeleteFile refuses a missing target");
        Reject(manager.DeleteFile("alpha", "assets"),
            NtlmodResourceCodes.FileDirectoryConflict, "mutations: DeleteFile refuses a directory");

        var deleteDeclared = manager.DeleteFile("alpha", "assets/a.txt");
        Check(deleteDeclared.Ok, "mutations: DeleteFile removes a declared file", OpText(deleteDeclared));
        Check(deleteDeclared.HasCode(NtlmodResourceCodes.ManifestUpdateRequired),
            "mutations: deleting a declared file reports RES-MANIFEST-UPDATE-REQUIRED");
        var manifestWarning = deleteDeclared.Diagnostics.FirstOrDefault(d => d.Code == NtlmodResourceCodes.ManifestUpdateRequired);
        Check(manifestWarning is not null && manifestWarning.Severity == NtlmodWorkspaceSeverity.Warning,
            "mutations: the manifest update notice is a warning");
        Check(!File.Exists(Path.Combine(alphaRoot, "assets", "a.txt")), "mutations: the declared file is gone");
        Check(File.ReadAllBytes(manifestPath).SequenceEqual(manifestBefore),
            "mutations: deleting a declared file does not rewrite the manifest");
        var missingDeclared = manager.Index.Find("mods/alpha/assets/a.txt");
        Check(missingDeclared is not null && missingDeclared.Kind == NtlmodResourceKind.Missing && missingDeclared.DeclaredByManifest,
            "mutations: the deleted declared file becomes a missing record");

        var moveSource = manager.AddFile("alpha", "assets/mv-src.txt", Encoding.UTF8.GetBytes("mv"));
        Check(moveSource.Ok, "mutations: the move source is created", OpText(moveSource));
        var move = manager.MoveFile("alpha", "assets/mv-src.txt", "assets/mv-dst.txt");
        Check(move.Ok, "mutations: MoveFile moves a file inside the mod", OpText(move));
        Check(PathEquals(move.Path, "mods/alpha/assets/mv-dst.txt") && PathEquals(move.SourcePath, "mods/alpha/assets/mv-src.txt"),
            "mutations: MoveFile reports both paths");
        Check(!File.Exists(Path.Combine(alphaRoot, "assets", "mv-src.txt")), "mutations: the move source is gone");
        Check(File.ReadAllText(Path.Combine(alphaRoot, "assets", "mv-dst.txt")) == "mv", "mutations: the move kept the content");
        Check(manager.Index.Find("mods/alpha/assets/mv-src.txt") is null &&
              manager.Index.Find("mods/alpha/assets/mv-dst.txt") is not null,
            "mutations: MoveFile updates the index");

        Reject(manager.MoveFile("alpha", "assets/mv-dst.txt", "assets/new.txt"),
            NtlmodResourceCodes.TargetExists, "mutations: MoveFile refuses an existing destination");
        Check(File.Exists(Path.Combine(alphaRoot, "assets", "mv-dst.txt")) &&
              File.Exists(Path.Combine(alphaRoot, "assets", "new.txt")),
            "mutations: a refused move leaves both files in place");
        Reject(manager.MoveFile("alpha", "assets/none-move.txt", "assets/x2.txt"),
            NtlmodResourceCodes.TargetMissing, "mutations: MoveFile refuses a missing source");
        Reject(manager.MoveFile("alpha", "assets/new.txt", "assets/new.txt"),
            NtlmodResourceCodes.InvalidArgument, "mutations: MoveFile refuses the same path twice");
        Reject(manager.MoveFile("alpha", "assets/new.txt", Path.Combine("mods", "beta", "assets", "moved.txt")),
            NtlmodResourceCodes.PathEscape, "mutations: MoveFile refuses a destination in another mod");
        Check(!File.Exists(Path.Combine(root, "mods", "beta", "assets", "moved.txt")),
            "mutations: the refused cross-mod move created nothing");
        var nestedMove = manager.MoveFile("alpha", "assets/new.txt", "assets/zz/deep.txt");
        Check(nestedMove.Ok && File.Exists(Path.Combine(alphaRoot, "assets", "zz", "deep.txt")),
            "mutations: MoveFile creates missing destination parents", OpText(nestedMove));

        var declaredAdd = manager.AddFile("alpha", "assets/a.txt", Encoding.UTF8.GetBytes("aaa"));
        Check(declaredAdd.Ok, "mutations: the declared path can be recreated", OpText(declaredAdd));
        var declaredMove = manager.MoveFile("alpha", "assets/a.txt", "assets/moved-declared.txt");
        Check(declaredMove.Ok, "mutations: a declared file can be moved", OpText(declaredMove));
        Check(declaredMove.HasCode(NtlmodResourceCodes.ManifestUpdateRequired),
            "mutations: moving a declared file reports RES-MANIFEST-UPDATE-REQUIRED");
        Check(File.ReadAllBytes(manifestPath).SequenceEqual(manifestBefore),
            "mutations: moving a declared file does not rewrite the manifest");

        var lockAdd = manager.AddFile("alpha", "assets/locked.txt", Encoding.UTF8.GetBytes("lock"));
        Check(lockAdd.Ok, "mutations: the lock fixture is created", OpText(lockAdd));
        var lockedPath = Path.Combine(alphaRoot, "assets", "locked.txt");
        NtlmodResourceOperationResult lockedReplace;
        using (var lockStream = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lockedReplace = manager.ReplaceFile("alpha", "assets/locked.txt", Encoding.UTF8.GetBytes("nope"));
        }
        Reject(lockedReplace, NtlmodResourceCodes.WriteFailed,
            "mutations: ReplaceFile on a locked target reports RES-WRITE-FAILED");
        Check(File.ReadAllText(lockedPath) == "lock", "mutations: the locked file keeps its content");
        Check(TemporaryFiles(root).Length == 0, "mutations: a failed publish leaves no temporary file");
        Check(manager.Index.Find("mods/alpha/assets/locked.txt") is { Length: 4 },
            "mutations: a failed replace does not change the index");
        Check(File.ReadAllBytes(manifestPath).SequenceEqual(manifestBefore),
            "mutations: no bounded change rewrote the manifest");
    }

    private static void FaultInjectionWorkspace()
    {
        var root = Root("faults");
        var alphaRoot = Path.Combine(root, "mods", "alpha");
        var manager = new NtlmodResourceManager(root);
        manager.BuildIndex();

        // A3-1: the target appears between the existence pre-check and the publish.
        var racePath = Path.Combine(alphaRoot, "assets", "race.txt");
        NtlmodResourceManager.OnBeforePublish = _ => File.WriteAllText(racePath, "concurrent");
        NtlmodResourceOperationResult raceAdd;
        try
        {
            raceAdd = manager.AddFile("alpha", "assets/race.txt", Encoding.UTF8.GetBytes("mine"));
        }
        finally
        {
            NtlmodResourceManager.OnBeforePublish = null;
        }
        Reject(raceAdd, NtlmodResourceCodes.TargetExists, "faults: a concurrent target wins over AddFile");
        Check(File.ReadAllText(racePath) == "concurrent", "faults: the concurrent content survives the refused add");
        Check(TemporaryFiles(root).Length == 0, "faults: the refused add cleaned its temporary file");

        // A3-2: Replace is an explicit overwrite, so it publishes even when the target changed meanwhile.
        NtlmodResourceManager.OnBeforePublish = _ => File.WriteAllText(racePath, "concurrent-2");
        NtlmodResourceOperationResult raceReplace;
        try
        {
            raceReplace = manager.ReplaceFile("alpha", "assets/race.txt", Encoding.UTF8.GetBytes("replaced"));
        }
        finally
        {
            NtlmodResourceManager.OnBeforePublish = null;
        }
        Check(raceReplace.Ok, "faults: ReplaceFile publishes over a target that appeared during the publish", OpText(raceReplace));
        Check(File.ReadAllText(racePath) == "replaced", "faults: the explicit replace publishes its own bytes");
        Check(TemporaryFiles(root).Length == 0, "faults: the successful replace cleaned its temporary file");

        // A3-3: an I/O failure injected inside the publish window is reported and cleaned up.
        NtlmodResourceManager.OnBeforePublish = _ => throw new IOException("injected publish failure");
        NtlmodResourceOperationResult hookFailure;
        try
        {
            hookFailure = manager.AddFile("alpha", "assets/hook.txt", Encoding.UTF8.GetBytes("h"));
        }
        finally
        {
            NtlmodResourceManager.OnBeforePublish = null;
        }
        Reject(hookFailure, NtlmodResourceCodes.WriteFailed, "faults: a publish hook failure reports RES-WRITE-FAILED");
        Check(!File.Exists(Path.Combine(alphaRoot, "assets", "hook.txt")), "faults: a failed publish writes no target");
        Check(TemporaryFiles(root).Length == 0, "faults: a failed publish cleaned its temporary file");

        // A3-4: a failing cleanup is reported, never swallowed, and leaves the temporary file behind.
        var cleanupRacePath = Path.Combine(alphaRoot, "assets", "cleanup.txt");
        NtlmodResourceManager.OnBeforePublish = _ => File.WriteAllText(cleanupRacePath, "concurrent");
        NtlmodResourceManager.OnBeforeCleanup = _ => throw new IOException("injected cleanup failure");
        NtlmodResourceOperationResult cleanupFailure;
        try
        {
            cleanupFailure = manager.AddFile("alpha", "assets/cleanup.txt", Encoding.UTF8.GetBytes("c"));
        }
        finally
        {
            NtlmodResourceManager.OnBeforePublish = null;
            NtlmodResourceManager.OnBeforeCleanup = null;
        }
        Reject(cleanupFailure, NtlmodResourceCodes.TargetExists, "faults: the cleanup fixture fails on the publish race");
        Check(cleanupFailure.HasCode(NtlmodResourceCodes.CleanupFailed),
            "faults: a failed cleanup is reported as RES-CLEANUP-FAILED", OpText(cleanupFailure));
        var leftover = TemporaryFiles(root);
        Check(leftover.Length == 1, "faults: the failed cleanup leaves exactly one temporary file",
            "leftovers=" + leftover.Length);
        foreach (var file in leftover) File.Delete(file);
        Check(TemporaryFiles(root).Length == 0, "faults: the test removed the injected leftover");
        Check(File.ReadAllText(cleanupRacePath) == "concurrent", "faults: the cleanup failure did not touch the target");

        // A3-5: file-level reparse points are refused by replace, delete and move.
        var outsideFile = Path.Combine(_fixtures, "faults-outside.txt");
        File.WriteAllText(outsideFile, "outside");
        var linkPath = Path.Combine(alphaRoot, "assets", "filelink.txt");
        var linkCreated = false;
        try
        {
            File.CreateSymbolicLink(linkPath, outsideFile);
            linkCreated = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Observe("file symbolic link unavailable: " + ex.GetType().Name);
        }
        if (!linkCreated)
        {
            Skip("faults: file-level reparse targets", "creating a file symbolic link needs SeCreateSymbolicLinkPrivilege");
        }
        else
        {
            var linkAttributes = File.GetAttributes(linkPath);
            Check((linkAttributes & FileAttributes.ReparsePoint) != 0, "faults: the file fixture is a reparse point");
            Reject(manager.ReplaceFile("alpha", "assets/filelink.txt", Encoding.UTF8.GetBytes("through")),
                NtlmodResourceCodes.ReparsePoint, "faults: ReplaceFile refuses a reparse target");
            Check(File.ReadAllText(outsideFile) == "outside", "faults: the refused replace did not write through the link");
            Reject(manager.DeleteFile("alpha", "assets/filelink.txt"),
                NtlmodResourceCodes.ReparsePoint, "faults: DeleteFile refuses a reparse target");
            Check(File.Exists(linkPath), "faults: the refused delete kept the link");
            Reject(manager.MoveFile("alpha", "assets/filelink.txt", "assets/filelink-moved.txt"),
                NtlmodResourceCodes.ReparsePoint, "faults: MoveFile refuses a reparse source");
            Check(File.Exists(linkPath) && !File.Exists(Path.Combine(alphaRoot, "assets", "filelink-moved.txt")),
                "faults: the refused move changed nothing");
            File.Delete(linkPath);
        }
        File.Delete(outsideFile);
    }

    private static void IndexCacheWorkspace()
    {
        var root = Root("index");
        var manager = new NtlmodResourceManager(root);
        var indexPath = manager.IndexFilePath;
        Check(!File.Exists(indexPath), "index: the fixture starts without a cache file");

        var first = manager.LoadOrRebuild();
        Check(HasCode(first.Diagnostics, NtlmodResourceCodes.IndexRebuilt),
            "index: a missing cache is reported as RES-INDEX-REBUILT", DiagText(first.Diagnostics));
        var rebuiltDiagnostic = FindDiagnostic(first.Diagnostics, NtlmodResourceCodes.IndexRebuilt);
        Check(rebuiltDiagnostic is not null && rebuiltDiagnostic.Severity == NtlmodWorkspaceSeverity.Info,
            "index: the rebuild notice is informational");
        Check(File.Exists(indexPath), "index: a missing cache is written back");
        Check(!first.CacheStale && first.StaleCount == 0, "index: a rebuilt index is not marked stale");

        var bytes = File.ReadAllBytes(indexPath);
        var text = Encoding.UTF8.GetString(bytes);
        Check(text.StartsWith("{\n", StringComparison.Ordinal), "index: the cache file uses the deterministic pretty form");
        Check(!text.Contains('\r'), "index: the cache file uses LF only");
        Check(text.EndsWith("}\n", StringComparison.Ordinal), "index: the cache file ends with a newline");
        Check(bytes.Length < 3 || !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF),
            "index: the cache file has no UTF-8 byte order mark");
        Check(text.Contains("\"schemaVersion\": 1"), "index: the cache file records the schema version");
        Check(text.Contains("\"root\": " + QuoteJson(root)), "index: the cache file records the workspace root marker");
        Check(text.Contains("\"kind\": \"file\""), "index: records carry their kind");
        Check(text == manager.BuildIndex().ToJson(), "index: the cache file matches a fresh build of the same tree");
        Check(manager.BuildIndex().ToJson() == manager.BuildIndex().ToJson(), "index: repeated builds are byte identical");
        Check(TemporaryFiles(root).Length == 0, "index: the successful write leaves no temporary file");

        var firstBytes = bytes;
        var firstTicks = File.GetLastWriteTimeUtc(indexPath).Ticks;
        var second = manager.LoadOrRebuild();
        Check(!HasCode(second.Diagnostics, NtlmodResourceCodes.IndexStale) &&
              !HasCode(second.Diagnostics, NtlmodResourceCodes.IndexRebuilt),
            "index: a coherent cache is loaded without rebuild or staleness notices", DiagText(second.Diagnostics));
        Check(!second.CacheStale && second.StaleCount == 0, "index: a coherent cache is not stale");
        Check(File.ReadAllBytes(indexPath).SequenceEqual(firstBytes), "index: a coherent cache is not rewritten");
        Check(File.GetLastWriteTimeUtc(indexPath).Ticks == firstTicks, "index: a coherent cache keeps its timestamp");

        File.WriteAllText(indexPath, "{ this is not json");
        var corrupt = manager.LoadOrRebuild();
        Check(HasCode(corrupt.Diagnostics, NtlmodResourceCodes.IndexCorrupt),
            "index: a corrupt cache is reported as RES-INDEX-CORRUPT", DiagText(corrupt.Diagnostics));
        var corruptDiagnostic = FindDiagnostic(corrupt.Diagnostics, NtlmodResourceCodes.IndexCorrupt);
        Check(corruptDiagnostic is not null && corruptDiagnostic.Severity == NtlmodWorkspaceSeverity.Error,
            "index: corruption is an error");
        Check(HasCode(corrupt.Diagnostics, NtlmodResourceCodes.IndexRebuilt), "index: a corrupt cache is rebuilt");
        Check(File.ReadAllText(indexPath) == manager.BuildIndex().ToJson(), "index: the rebuilt cache is valid again");
        Check(TemporaryFiles(root).Length == 0, "index: a rebuild leaves no temporary file");

        var valid = manager.BuildIndex().ToJson();
        var bomBytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(valid)).ToArray();
        File.WriteAllBytes(indexPath, bomBytes);
        var bom = manager.LoadOrRebuild();
        Check(HasCode(bom.Diagnostics, NtlmodResourceCodes.IndexCorrupt), "index: a UTF-8 BOM makes the cache corrupt");
        Check(File.ReadAllText(indexPath) == manager.BuildIndex().ToJson(), "index: the BOM cache is rebuilt");

        File.WriteAllText(indexPath, valid.Replace("  \"schemaVersion\": 1,\n", "", StringComparison.Ordinal));
        var noSchema = manager.LoadOrRebuild();
        Check(HasCode(noSchema.Diagnostics, NtlmodResourceCodes.IndexCorrupt),
            "index: a cache without schemaVersion is corrupt", DiagText(noSchema.Diagnostics));
        Check(File.ReadAllText(indexPath) == manager.BuildIndex().ToJson(), "index: the schema-less cache is rebuilt");

        File.WriteAllText(indexPath, valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99", StringComparison.Ordinal));
        var foreignVersion = manager.LoadOrRebuild();
        Check(HasCode(foreignVersion.Diagnostics, NtlmodResourceCodes.IndexRebuilt),
            "index: a foreign schema version triggers a rebuild");
        Check(!HasCode(foreignVersion.Diagnostics, NtlmodResourceCodes.IndexCorrupt),
            "index: a foreign schema version is not corruption");
        Check(File.ReadAllText(indexPath) == manager.BuildIndex().ToJson(), "index: the foreign cache is rebuilt");

        File.WriteAllText(indexPath, valid.Replace(QuoteJson(root), "\"D:\\\\ntl-other-workspace\"", StringComparison.Ordinal));
        var foreignRoot = manager.LoadOrRebuild();
        Check(HasCode(foreignRoot.Diagnostics, NtlmodResourceCodes.IndexRebuilt),
            "index: a cache from another workspace root triggers a rebuild", DiagText(foreignRoot.Diagnostics));
        Check(!HasCode(foreignRoot.Diagnostics, NtlmodResourceCodes.IndexCorrupt),
            "index: a foreign root marker is not corruption");
        Check(File.ReadAllText(indexPath) == manager.BuildIndex().ToJson(), "index: the foreign cache is rebuilt");

        var assetPath = Path.Combine(root, "mods", "alpha", "assets", "a.txt");
        File.WriteAllText(assetPath, "abcdef");
        var stale = manager.LoadOrRebuild();
        Check(HasCode(stale.Diagnostics, NtlmodResourceCodes.IndexStale),
            "index: a changed file makes the cache stale", DiagText(stale.Diagnostics));
        var staleDiagnostic = FindDiagnostic(stale.Diagnostics, NtlmodResourceCodes.IndexStale);
        Check(staleDiagnostic is not null && staleDiagnostic.Severity == NtlmodWorkspaceSeverity.Warning,
            "index: staleness is a warning");
        Check(stale.CacheStale && stale.StaleCount >= 1, "index: the returned index is marked stale",
            "cacheStale=" + stale.CacheStale + " staleCount=" + stale.StaleCount);
        var staleRecord = stale.Find("mods/alpha/assets/a.txt");
        Check(staleRecord is not null && staleRecord.CacheStale && staleRecord.Length == 6,
            "index: the changed record is flagged and carries the new length",
            staleRecord is null ? "null" : staleRecord.Kind + ":" + staleRecord.Length + ":" + staleRecord.CacheStale);
        Check(File.ReadAllText(indexPath) == manager.BuildIndex().ToJson(), "index: the stale cache is replaced by a fresh one");
        var recovered = manager.LoadOrRebuild();
        Check(!HasCode(recovered.Diagnostics, NtlmodResourceCodes.IndexStale) && !recovered.CacheStale,
            "index: the rebuilt cache is coherent on the next load", DiagText(recovered.Diagnostics));

        File.WriteAllText(Path.Combine(root, "mods", "alpha", "assets", "z-new.txt"), "new");
        var addedFile = manager.LoadOrRebuild();
        Check(HasCode(addedFile.Diagnostics, NtlmodResourceCodes.IndexStale),
            "index: a new file makes the cache stale", DiagText(addedFile.Diagnostics));
        Check(addedFile.Find("mods/alpha/assets/z-new.txt") is not null, "index: the new file is in the rebuilt index");

        var beforeLock = File.ReadAllText(indexPath);
        NtlmodWorkspaceResourceIndex? locked = null;
        using (var lockStream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = manager.LoadOrRebuild();
        }
        Check(locked is not null && HasCode(locked.Diagnostics, NtlmodResourceCodes.IndexUnreadable),
            "index: a locked cache is reported as RES-INDEX-UNREADABLE",
            locked is null ? "null" : DiagText(locked.Diagnostics));
        var unreadableDiagnostic = locked is null ? null : FindDiagnostic(locked.Diagnostics, NtlmodResourceCodes.IndexUnreadable);
        Check(unreadableDiagnostic is not null && unreadableDiagnostic.Severity == NtlmodWorkspaceSeverity.Warning,
            "index: an unreadable cache is a warning");
        Check(locked is not null && HasCode(locked.Diagnostics, NtlmodResourceCodes.IndexWriteFailed),
            "index: a locked cache cannot be rewritten and reports RES-INDEX-WRITE-FAILED");
        Check(TemporaryFiles(root).Length == 0, "index: a failed index write leaves no temporary file");
        Check(File.ReadAllText(indexPath) == beforeLock, "index: a failed index write leaves the old cache untouched");
        var afterLock = manager.LoadOrRebuild();
        Check(!HasCode(afterLock.Diagnostics, NtlmodResourceCodes.IndexUnreadable),
            "index: the cache is readable again after the lock is released", DiagText(afterLock.Diagnostics));
    }

    private static void UnusableRoots()
    {
        var absentRoot = Root("absent");
        var absent = new NtlmodResourceManager(absentRoot);
        Check(!absent.IsUsable, "roots: a missing root is not usable");
        var absentIndex = absent.BuildIndex();
        Check(absentIndex.Count == 0, "roots: a missing root yields no records", "count=" + absentIndex.Count);
        Check(FindDiagnostic(absentIndex.Diagnostics, NtlmodWorkspaceCodes.RootMissing) is { } rootMissing &&
              rootMissing.Fatal, "roots: a missing root is a fatal WS-ROOT-MISSING",
            DiagText(absentIndex.Diagnostics));
        var absentLoad = absent.LoadOrRebuild();
        Check(HasCode(absentLoad.Diagnostics, NtlmodWorkspaceCodes.RootMissing),
            "roots: LoadOrRebuild still reports the missing root");
        Check(!File.Exists(absent.IndexFilePath) && !Directory.Exists(Path.Combine(absentRoot, ".ntl")),
            "roots: an unusable root writes no cache");

        var notDirectory = new NtlmodResourceManager(Path.Combine(_fixtures, "notadir.txt"));
        Check(!notDirectory.IsUsable, "roots: a file root is not usable");
        var notDirectoryIndex = notDirectory.BuildIndex();
        Check(FindDiagnostic(notDirectoryIndex.Diagnostics, NtlmodWorkspaceCodes.RootNotDirectory) is { } notDirectoryDiagnostic &&
              notDirectoryDiagnostic.Fatal, "roots: a file root is a fatal WS-ROOT-NOT-DIRECTORY",
            DiagText(notDirectoryIndex.Diagnostics));

        var noMods = new NtlmodResourceManager(Root("nomods"));
        Check(!noMods.IsUsable, "roots: a workspace without mods is not usable");
        var noModsIndex = noMods.BuildIndex();
        Check(HasCode(noModsIndex.Diagnostics, NtlmodWorkspaceCodes.ModsDirectoryMissing),
            "roots: a missing mods directory is reported", DiagText(noModsIndex.Diagnostics));
        Check(FindDiagnostic(noModsIndex.Diagnostics, NtlmodWorkspaceCodes.ModsDirectoryMissing) is { } modsMissing &&
              modsMissing.Fatal, "roots: the missing mods directory is fatal");
        Check(noModsIndex.Count == 0, "roots: an unusable workspace structure produces no records");

        var linked = new NtlmodResourceManager(Root("rootlink"));
        Check(!linked.IsUsable, "roots: a reparse point root is not usable");
        var linkedIndex = linked.BuildIndex();
        Check(FindDiagnostic(linkedIndex.Diagnostics, NtlmodWorkspaceCodes.RootReparse) is { } rootReparse && rootReparse.Fatal,
            "roots: a reparse point root is fatal and not followed", DiagText(linkedIndex.Diagnostics));
        Check(linkedIndex.Count == 0, "roots: a reparse point root is not scanned");
    }

    private static string Root(string name) => Path.Combine(_fixtures, name);

    private static bool PathEquals(string? left, string right) =>
        string.Equals(left ?? "", right, StringComparison.OrdinalIgnoreCase);

    private static bool HasCode(IEnumerable<NtlmodWorkspaceDiagnostic> diagnostics, string code) =>
        diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static int CountCode(IEnumerable<NtlmodWorkspaceDiagnostic> diagnostics, string code) =>
        diagnostics.Count(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static NtlmodWorkspaceDiagnostic? FindDiagnostic(IEnumerable<NtlmodWorkspaceDiagnostic> diagnostics, string code) =>
        diagnostics.FirstOrDefault(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static string DiagText(IEnumerable<NtlmodWorkspaceDiagnostic> diagnostics) =>
        string.Join(", ", diagnostics.Select(d => d.Code + "@" + (d.Path ?? "-")).Take(24));

    private static string OpText(NtlmodResourceOperationResult result) =>
        "ok=" + result.Ok + " path=" + (result.Path ?? "-") + " diagnostics=" + DiagText(result.Diagnostics);

    private static string Digest(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static bool ShaEquals(string? actual, string expected) =>
        actual is not null && string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static string QuoteJson(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static bool IsSorted(IReadOnlyList<string> paths)
    {
        for (var i = 1; i < paths.Count; i++)
        {
            if (string.CompareOrdinal(paths[i - 1], paths[i]) > 0) return false;
        }
        return true;
    }

    private static string[] TemporaryFiles(string root) =>
        Directory.Exists(root)
            ? Directory.GetFiles(root, NtlmodWorkspaceLayout.TemporaryFilePrefix + "*", SearchOption.AllDirectories)
            : Array.Empty<string>();
}
'@
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    & $dotnetPath build (Join-Path $tempRoot 'ntl-resource-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-resource-test.dll'
    if (-not (Test-Path -LiteralPath $dll)) {
        Write-Output "ERROR: test assembly not found at $dll"
        Write-Output 'RESULT: FAIL no-assembly'
        exit 2
    }

    $ErrorActionPreference = 'Continue'
    $runOutput = & $dotnetPath $dll $fixturesRoot 2>&1 | ForEach-Object { $_.ToString() }
    $runExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Write-Output $runOutput

    $passCount = @($runOutput | Where-Object { $_ -like 'PASS *' }).Count
    $failCount = @($runOutput | Where-Object { $_ -like 'FAIL *' }).Count
    $skipCount = @($runOutput | Where-Object { $_ -like 'SKIP *' }).Count
    $resultLine = $runOutput | Where-Object { $_ -like 'RESULT: *' } | Select-Object -Last 1
    if (-not $resultLine) {
        Write-Output "RESULT: FAIL no-result-line (exit=$runExit pass=$passCount fail=$failCount)"
        exit 1
    }
    Write-Output "EXIT=$runExit PASS=$passCount FAIL=$failCount SKIP=$skipCount"
    Write-Output $resultLine
    if ($runExit -ne 0) {
        exit 1
    }
    exit 0
}
finally {
    Remove-FixtureJunction (Join-Path $fixturesRoot 'reparse\mods\alpha\assets\linked')
    Remove-FixtureJunction (Join-Path $fixturesRoot 'reparse\mods\linkedmod')
    Remove-FixtureJunction (Join-Path $fixturesRoot 'rootlink')
    if ($Keep) {
        Write-Output "kept: $tempRoot"
    }
    elseif (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
