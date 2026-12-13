<#
.SYNOPSIS
    Task142 D2/D3/D4 tests: transactional NTLMOD v2 extractor and real reparse-point rejection.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodContainer,
    NtlmodArchiveIo, NtlmodPack, NtlmodExtract), embeds the repository manifest schema, and asserts:
      * validate-before-extract (no staging on any container/manifest/limit failure);
      * bounded per-entry extraction with actual length + CRC verification (corrupt fixture);
      * staging rescan, optional SHA-256 baseline, target concurrent creation and move failure;
      * real junctions (mklink /J) inside staging that must be rejected without writing outside;
      * dangling junctions and, when the account can create one, a directory symlink (SKIP with the
        real mklink error when the privilege is unavailable; junctions are always executed).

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
if (-not (Test-Path (Join-Path $RepoRoot 'builder\NtlmodExtract.cs'))) {
    Write-Output "ERROR: NtlmodExtract.cs not found under $RepoRoot"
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

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntlmod-extract-test-' + [guid]::NewGuid().ToString('N'))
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
    <AssemblyName>ntl-extract-test</AssemblyName>
    <RootNamespace>NtlExtractTest</RootNamespace>
    <NoWarn>CS8618;CS8600;CS8602;CS8604</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <Compile Include="__REPO_ROOT__\builder\JsonText.cs" />
    <Compile Include="__REPO_ROOT__\builder\ProjectFileReader.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodVersion.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifest.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifestValidation.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodContainer.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodArchiveIo.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCoordination.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodPackageResources.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodPack.cs" />
    <Compile Include="__REPO_ROOT__\builder\InstallerPaths.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodExtract.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>

'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)

    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-extract-test.csproj') -Value $csproj -Encoding UTF8
    $program = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;
    private static int _skips;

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

    private static void Observe(string text) => Console.WriteLine("OBSERVE " + text);

    private static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-extract-fixtures");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        Console.WriteLine("fixtures-root: " + root);
        Run("valid", () => ValidSuccess(root));
        Run("baseline", () => BaselineTests(root));
        Run("prevalidation", () => PrevalidationFailures(root));
        Run("unsafe", () => UnsafeEntryFailures(root));
        Run("transaction", () => TransactionFailures(root));
        Run("staging", () => StagingOwnershipTests(root));
        Run("junction", () => JunctionTests(root));
        Run("symlink", () => DirectorySymlinkTest(root));
        Console.WriteLine("SKIP=" + _skips);
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("FAIL " + name + "/unexpected :: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ success + baseline

    private static void ValidSuccess(string root)
    {
        var (container, mod) = ValidContainer(root, "valid",
            new[] { "assets/a.txt", "assets/nested/b.bin", "empty.dat" },
            ("assets/a.txt", "hello extract"),
            ("assets/nested/b.bin", "binary payload"),
            ("empty.dat", ""));
        var (parent, target) = NewStage(root, "valid");
        var result = Extract(container, parent, target);
        Check(result.Ok, "extract/valid-ok", Dump(result));
        Check(result.Published, "extract/valid-published");
        Check(result.StagingCreated, "extract/valid-staging-created");
        Check(Directory.Exists(target), "extract/valid-target-exists");
        Check(!Directory.Exists(result.StagingPath ?? ""), "extract/valid-staging-moved");
        Check(File.ReadAllText(Path.Combine(target, "assets", "a.txt")) == "hello extract",
            "extract/valid-payload-content");
        Check(File.ReadAllText(Path.Combine(target, "assets", "nested", "b.bin")) == "binary payload",
            "extract/valid-nested-content");
        Check(File.ReadAllText(Path.Combine(target, "empty.dat")).Length == 0, "extract/valid-empty-file");
        Check(File.ReadAllText(Path.Combine(target, "ntlmod.json")) == File.ReadAllText(Path.Combine(mod, "ntlmod.json")),
            "extract/valid-manifest-content");
        Check(result.Files.Count == 4, "extract/valid-file-count", "files=" + result.Files.Count);
        Check(result.Files.All(file => file.Sha256 is not null && file.Sha256.Length == 64),
            "extract/valid-file-hashes");
        Check(result.TotalBytes == result.Files.Sum(file => file.Length), "extract/valid-total-bytes");
        Check(!ContainsReparse(target), "extract/valid-no-reparse-points");

        var read = NtlmodContainerReader.Open(container);
        var expectedNames = read.Entries.Select(entry => entry.NormalizedName)
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Check(RelativeFiles(target).SequenceEqual(expectedNames, StringComparer.Ordinal),
            "extract/valid-file-set", string.Join(",", RelativeFiles(target)));
        CheckStagingCleaned(parent, "extract/valid");

        var (parent2, target2) = NewStage(root, "valid-second");
        var result2 = Extract(container, parent2, target2);
        Check(result2.Ok && Directory.Exists(target2), "extract/valid-repeatable", Dump(result2));
    }

    private static void BaselineTests(string root)
    {
        var (container, _) = ValidContainer(root, "baseline", new[] { "assets/a.txt" },
            ("assets/a.txt", "baseline payload"));
        var (parent1, target1) = NewStage(root, "baseline-source");
        var first = Extract(container, parent1, target1);
        Check(first.Ok, "extract/baseline-source-ok", Dump(first));
        var baseline = NtlmodExtractBaseline.FromDirectory(target1);
        Check(baseline.Sha256ByPath.ContainsKey("assets/a.txt"), "extract/baseline-from-directory");

        var (parent2, target2) = NewStage(root, "baseline-good");
        var good = Extract(container, parent2, target2,
            new NtlmodExtractOptions { Baseline = baseline, VerifyBaseline = true });
        Check(good.Ok, "extract/baseline-match-ok", Dump(good));

        var corrupted = baseline.Sha256ByPath.ToDictionary(pair => pair.Key, pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);
        corrupted["assets/a.txt"] = new string('0', 64);
        var badBaseline = new NtlmodExtractBaseline(corrupted);
        var (parent3, target3) = NewStage(root, "baseline-bad");
        var bad = Extract(container, parent3, target3,
            new NtlmodExtractOptions { Baseline = badBaseline, VerifyBaseline = true });
        Check(!bad.Ok, "extract/baseline-mismatch-rejected", Dump(bad));
        Check(bad.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractBaselineMismatch),
            "extract/baseline-mismatch-code", Dump(bad));
        Check(!Directory.Exists(target3), "extract/baseline-mismatch-no-target");
        CheckStagingCleaned(parent3, "extract/baseline-mismatch");

        var (parent4, target4) = NewStage(root, "baseline-not-verified");
        var notVerified = Extract(container, parent4, target4,
            new NtlmodExtractOptions { Baseline = badBaseline, VerifyBaseline = false });
        Check(notVerified.Ok, "extract/baseline-not-verified-skipped", Dump(notVerified));

        var (parent5, target5) = NewStage(root, "baseline-missing");
        var missing = Extract(container, parent5, target5,
            new NtlmodExtractOptions { VerifyBaseline = true, Baseline = null });
        Check(!missing.Ok, "extract/baseline-missing-rejected", Dump(missing));
        Check(missing.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractBaselineMissing),
            "extract/baseline-missing-code", Dump(missing));
        Check(!Directory.Exists(target5), "extract/baseline-missing-no-target");
        CheckStagingCleaned(parent5, "extract/baseline-missing");
    }

    // ------------------------------------------------------------------ pre-validation failures

    private static void PrevalidationFailures(string root)
    {
        var fixtureDir = NewCase(root, "raw-containers");

        var notZip = Path.Combine(fixtureDir, "not-a-zip.ntlmod");
        File.WriteAllText(notZip, "this is not a zip");
        CheckRejected(root, "not-zip", notZip, NtlmodArchiveCodes.ExtractContainerNotOpened, false);

        var noManifest = WriteZip(fixtureDir, "no-manifest.ntlmod",
            ("assets/a.txt", Utf8("x")));
        CheckRejected(root, "no-manifest", noManifest, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var badManifest = WriteZip(fixtureDir, "bad-manifest.ntlmod",
            ("ntlmod.json", Utf8("{ not json")),
            ("assets/a.txt", Utf8("x")));
        CheckRejected(root, "bad-manifest", badManifest, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var legacy = WriteZip(fixtureDir, "legacy.ntlmod",
            ("mod.json", Utf8("{\"name\":\"Legacy\",\"version\":\"1.0.0\"}")),
            ("assets/a.txt", Utf8("x")));
        CheckRejected(root, "legacy-manifest", legacy, NtlmodArchiveCodes.ExtractManifestRejected, false);

        var symlink = Path.Combine(fixtureDir, "symlink.ntlmod");
        using (var stream = new FileStream(symlink, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "ntlmod.json", Utf8(MinimalManifest()));
            var link = archive.CreateEntry("link.txt");
            link.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var payload = link.Open();
            var targetBytes = Utf8("target.txt");
            payload.Write(targetBytes, 0, targetBytes.Length);
        }
        CheckRejected(root, "symlink-entry", symlink, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var traversal = WriteZip(fixtureDir, "traversal.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("../evil.txt", Utf8("evil")));
        CheckRejected(root, "traversal-entry", traversal, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var duplicate = Path.Combine(fixtureDir, "duplicate.ntlmod");
        using (var stream = new FileStream(duplicate, FileMode.Create, FileAccess.Write))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "ntlmod.json", Utf8(MinimalManifest()));
            WriteEntry(archive, "dup.txt", Utf8("first"));
            WriteEntry(archive, "dup.txt", Utf8("second"));
        }
        CheckRejected(root, "duplicate-entry", duplicate, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var unknownMethod = WriteZip(fixtureDir, "unknown-method.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("assets/a.txt", Utf8("x")));
        Check(PatchMethod(unknownMethod, "assets/a.txt", 12), "extract/unknown-method-patched");
        CheckRejected(root, "unknown-method", unknownMethod, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var dataDescriptor = WriteZip(fixtureDir, "data-descriptor.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("assets/a.txt", Utf8("x")));
        var originalFlags = GetLocalFlags(dataDescriptor, "assets/a.txt");
        Check(PatchFlags(dataDescriptor, "assets/a.txt", (ushort)(originalFlags | 0x0008)),
            "extract/data-descriptor-patched");
        CheckRejected(root, "data-descriptor", dataDescriptor, NtlmodArchiveCodes.ExtractContainerRejected, false);

        var (limitContainer, _) = ValidContainer(root, "limit", new[] { "assets/a.txt" },
            ("assets/a.txt", "0123456789"));
        var (limitParent, limitTarget) = NewStage(root, "limit");
        var limitResult = Extract(limitContainer, limitParent, limitTarget,
            new NtlmodExtractOptions { Limits = new NtlmodContainerLimits { MaxEntryUncompressedBytes = 4 } });
        Check(!limitResult.Ok, "extract/per-entry-limit-rejected", Dump(limitResult));
        Check(limitResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractContainerRejected),
            "extract/per-entry-limit-code", Dump(limitResult));
        Check(!limitResult.StagingCreated, "extract/per-entry-limit-no-staging");
        CheckStagingCleaned(limitParent, "extract/per-entry-limit");

        var (totalContainer, _) = ValidContainer(root, "total", new[] { "assets/a.txt", "assets/b.txt" },
            ("assets/a.txt", "12345"), ("assets/b.txt", "67890"));
        var (totalParent, totalTarget) = NewStage(root, "total");
        var totalResult = Extract(totalContainer, totalParent, totalTarget,
            new NtlmodExtractOptions { Limits = new NtlmodContainerLimits { MaxTotalUncompressedBytes = 8 } });
        Check(!totalResult.Ok, "extract/total-limit-rejected", Dump(totalResult));
        Check(!totalResult.StagingCreated, "extract/total-limit-no-staging");
        CheckStagingCleaned(totalParent, "extract/total-limit");

        var (argumentContainer, _) = ValidContainer(root, "args", new[] { "assets/a.txt" },
            ("assets/a.txt", "x"));
        var existingParent = NewCase(root, "stage-target-exists");
        var existingTarget = Path.Combine(existingParent, "target");
        Directory.CreateDirectory(existingTarget);
        File.WriteAllText(Path.Combine(existingTarget, "marker.txt"), "keep");
        var existingResult = Extract(argumentContainer, existingParent, existingTarget);
        Check(!existingResult.Ok, "extract/existing-target-rejected", Dump(existingResult));
        Check(existingResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPublishTargetExists),
            "extract/existing-target-code", Dump(existingResult));
        Check(File.ReadAllText(Path.Combine(existingTarget, "marker.txt")) == "keep",
            "extract/existing-target-unchanged");
        CheckStagingCleaned(existingParent, "extract/existing-target");

        var missingParent = Path.Combine(root, "does-not-exist-parent");
        var missingParentResult = Extract(argumentContainer, missingParent, Path.Combine(missingParent, "target"));
        Check(!missingParentResult.Ok, "extract/missing-staging-parent-rejected", Dump(missingParentResult));
        Check(missingParentResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractStageParent),
            "extract/missing-staging-parent-code", Dump(missingParentResult));

        var missingContainer = Path.Combine(root, "no-such-container.ntlmod");
        var missingContainerParent = NewCase(root, "stage-missing-container");
        var missingContainerResult = Extract(missingContainer, missingContainerParent,
            Path.Combine(missingContainerParent, "target"));
        Check(!missingContainerResult.Ok, "extract/missing-container-rejected", Dump(missingContainerResult));
        Check(missingContainerResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractContainerMissing),
            "extract/missing-container-code", Dump(missingContainerResult));
    }

    private static void CheckRejected(string root, string label, string container, string expectedCode, bool stagingMayExist)
    {
        var (parent, target) = NewStage(root, "reject-" + label);
        var result = Extract(container, parent, target);
        Check(!result.Ok, "extract/" + label + "-rejected", Dump(result));
        Check(result.Diagnostics.Any(d => d.Code == expectedCode), "extract/" + label + "-code", Dump(result));
        Check(result.StagingCreated == stagingMayExist, "extract/" + label + "-staging-created",
            "stagingCreated=" + result.StagingCreated);
        Check(!Directory.Exists(target), "extract/" + label + "-no-target");
        if (stagingMayExist) CheckStagingCleaned(parent, "extract/" + label);
        else CheckNoStaging(parent, "extract/" + label);
    }

    // ------------------------------------------------------------------ unsafe entries

    private static void UnsafeEntryFailures(string root)
    {
        var fixtureDir = NewCase(root, "unsafe-containers");

        var directoryEntry = WriteZip(fixtureDir, "directory-entry.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("dir/", Array.Empty<byte>()));
        CheckRejected(root, "directory-entry", directoryEntry, NtlmodArchiveCodes.ExtractEntryDirectory, false);

        var conflict = WriteZip(fixtureDir, "file-dir-conflict.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("assets", Utf8("i am a file")),
            ("assets/nested.txt", Utf8("nested")));
        var (conflictParent, conflictTarget) = NewStage(root, "file-dir-conflict");
        var rejected = Extract(conflict, conflictParent, conflictTarget);
        Check(!rejected.Ok && !rejected.StagingCreated && !Directory.Exists(conflictTarget)
            && rejected.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractContainerRejected)
            && rejected.Container!.Diagnostics.Any(d => d.Code == "CONT-FILE-PARENT"),
            "extract/conflicting-archive-rejected-before-stage", Dump(rejected));
        CheckStagingCleaned(conflictParent, "extract/early-file-dir-conflict");

        // Preserve the post-staging collision assertions as well. The production reader now
        // rejects an archive containing this collision before any staging is allowed.
        var lateConflict = WriteZip(fixtureDir, "late-conflict.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())), ("assets/nested.txt", Utf8("nested")));
        var conflictResult = Extract(lateConflict, conflictParent, conflictTarget, new NtlmodExtractOptions
        {
            OnStagingCreated = staging => File.WriteAllText(Path.Combine(staging, "assets"), "i am a file")
        });
        Check(!conflictResult.Ok, "extract/file-dir-conflict-rejected", Dump(conflictResult));
        Check(conflictResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPathConflict),
            "extract/file-dir-conflict-code", Dump(conflictResult));
        Check(conflictResult.StagingCreated, "extract/file-dir-conflict-staging-created");
        Check(!Directory.Exists(conflictTarget), "extract/file-dir-conflict-no-target");
        CheckStagingCleaned(conflictParent, "extract/file-dir-conflict");

        var sizeMismatch = WriteZip(fixtureDir, "size-mismatch.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("assets/a.txt", Utf8("payload")));
        Check(PatchUncompressedSize(sizeMismatch, "assets/a.txt", 8), "extract/size-mismatch-patched");
        var (sizeParent, sizeTarget) = NewStage(root, "size-mismatch");
        var sizeResult = Extract(sizeMismatch, sizeParent, sizeTarget);
        Check(!sizeResult.Ok, "extract/size-mismatch-rejected", Dump(sizeResult));
        Check(sizeResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractEntrySize),
            "extract/size-mismatch-code", Dump(sizeResult));
        Check(!Directory.Exists(sizeTarget), "extract/size-mismatch-no-target");
        CheckStagingCleaned(sizeParent, "extract/size-mismatch");
    }

    // ------------------------------------------------------------------ transaction / fault injection

    private static void TransactionFailures(string root)
    {
        // Mid-write failure: the first entry is valid, the second one has a corrupted payload.
        var fixtureDir = NewCase(root, "fault-containers");
        var corrupt = Path.Combine(fixtureDir, "corrupt-crc.ntlmod");
        using (var stream = new FileStream(corrupt, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "ntlmod.json", Utf8(MinimalManifest()));
            WriteEntry(archive, "assets/a-ok.txt", Utf8("good payload"));
            WriteEntry(archive, "assets/z-bad.bin", Utf8("this payload will be corrupted"),
                CompressionLevel.NoCompression);
        }
        Check(CorruptLastPayloadByte(corrupt, "assets/z-bad.bin"), "extract/corrupt-fixture-built");
        var (corruptParent, corruptTarget) = NewStage(root, "corrupt-crc");
        var corruptResult = Extract(corrupt, corruptParent, corruptTarget);
        Check(!corruptResult.Ok, "extract/corrupt-crc-rejected", Dump(corruptResult));
        Check(corruptResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractEntryCrc
                || d.Code == NtlmodArchiveCodes.ExtractEntryRead
                || d.Code == NtlmodArchiveCodes.ExtractEntrySize),
            "extract/corrupt-crc-code", Dump(corruptResult));
        Check(corruptResult.StagingCreated, "extract/corrupt-crc-staging-created");
        Check(!Directory.Exists(corruptTarget), "extract/corrupt-crc-no-target");
        CheckStagingCleaned(corruptParent, "extract/corrupt-crc");

        var (container, _) = ValidContainer(root, "transaction", new[] { "assets/a.txt" },
            ("assets/a.txt", "transaction payload"));

        // Staging rescan failure: the hook injects an undeclared file after extraction.
        var (extraParent, extraTarget) = NewStage(root, "stage-extra");
        var extraResult = Extract(container, extraParent, extraTarget, new NtlmodExtractOptions
        {
            OnBeforePublish = staging => File.WriteAllText(Path.Combine(staging, "extra.txt"), "extra"),
        });
        Check(!extraResult.Ok, "extract/stage-extra-rejected", Dump(extraResult));
        Check(extraResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractStageContent),
            "extract/stage-extra-code", Dump(extraResult));
        Check(!Directory.Exists(extraTarget), "extract/stage-extra-no-target");
        CheckStagingCleaned(extraParent, "extract/stage-extra");

        // Staging rescan failure: a junction appears in the staging tree after extraction.
        var outsideForScan = NewCase(root, "outside-stage-scan");
        File.WriteAllText(Path.Combine(outsideForScan, "keep.txt"), "outside");
        var (scanParent, scanTarget) = NewStage(root, "stage-reparse");
        var scanExit = -1;
        var scanResult = Extract(container, scanParent, scanTarget, new NtlmodExtractOptions
        {
            OnBeforePublish = staging => scanExit = RunCmd(
                "/c mklink /J \"" + Path.Combine(staging, "injected-link") + "\" \"" + outsideForScan + "\"",
                out _),
        });
        Check(scanExit == 0, "extract/stage-reparse-junction-created", "exit=" + scanExit);
        Check(!scanResult.Ok, "extract/stage-reparse-rejected", Dump(scanResult));
        Check(scanResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractStageReparseFound),
            "extract/stage-reparse-code", Dump(scanResult));
        Check(!Directory.Exists(scanTarget), "extract/stage-reparse-no-target");
        CheckStagingCleaned(scanParent, "extract/stage-reparse");
        Check(File.ReadAllText(Path.Combine(outsideForScan, "keep.txt")) == "outside",
            "extract/stage-reparse-outside-unchanged");

        // Target concurrently created before publish.
        var (concurrentParent, concurrentTarget) = NewStage(root, "target-concurrent");
        var concurrentResult = Extract(container, concurrentParent, concurrentTarget, new NtlmodExtractOptions
        {
            OnBeforePublish = _ =>
            {
                Directory.CreateDirectory(concurrentTarget);
                File.WriteAllText(Path.Combine(concurrentTarget, "marker.txt"), "concurrent");
            },
        });
        Check(!concurrentResult.Ok, "extract/target-concurrent-rejected", Dump(concurrentResult));
        Check(concurrentResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPublishTargetExists),
            "extract/target-concurrent-code", Dump(concurrentResult));
        Check(File.ReadAllText(Path.Combine(concurrentTarget, "marker.txt")) == "concurrent",
            "extract/target-concurrent-unchanged");
        CheckStagingCleaned(concurrentParent, "extract/target-concurrent");

        // Final move failure: the target parent disappears before publish.
        var moveParent = NewCase(root, "stage-move-failure");
        var moveSub = Path.Combine(moveParent, "sub");
        Directory.CreateDirectory(moveSub);
        var moveTarget = Path.Combine(moveSub, "target");
        var moveResult = Extract(container, moveParent, moveTarget, new NtlmodExtractOptions
        {
            OnBeforePublish = _ => Directory.Delete(moveSub, recursive: true),
        });
        Check(!moveResult.Ok, "extract/move-parent-missing-rejected", Dump(moveResult));
        Check(moveResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPublishParent),
            "extract/move-parent-missing-code", Dump(moveResult));
        Check(!Directory.Exists(moveTarget), "extract/move-parent-missing-no-target");
        CheckStagingCleaned(moveParent, "extract/move-parent-missing");
    }

    // ------------------------------------------------------------------ A1/A2/A3 staging ownership + cleanup

    private static void StagingOwnershipTests(string root)
    {
        // A2: the non-Windows fallback was removed. On Windows only the code contract can be asserted;
        // the refusal branch itself needs a non-Windows host and is reported as not executed.
        Check(NtlmodArchiveCodes.ExtractStagePlatformUnsupported == "EXT-STAGE-PLATFORM-UNSUPPORTED",
            "staging/platform-unsupported code is stable", NtlmodArchiveCodes.ExtractStagePlatformUnsupported);
        Observe("staging/platform-unsupported branch: refused on non-Windows hosts, not executable on Windows");

        var (container, _) = ValidContainer(root, "staging", new[] { "assets/a.txt" },
            ("assets/a.txt", "staging payload"));

        // 1. An existing directory with the first candidate name is never adopted or deleted: the
        //    extractor allocates another name and the pre-existing directory is untouched.
        var (existingParent, existingTarget) = NewStage(root, "stage-existing-name");
        var preExisting = Path.Combine(existingParent, NtlmodExtract.StagingDirectoryPrefix + "fixed");
        Directory.CreateDirectory(preExisting);
        File.WriteAllText(Path.Combine(preExisting, "keep.txt"), "pre-existing");
        var calls = 0;
        var existing = Extract(container, existingParent, existingTarget, new NtlmodExtractOptions
        {
            StagingNameFactory = () => calls++ == 0
                ? NtlmodExtract.StagingDirectoryPrefix + "fixed"
                : NtlmodExtract.StagingDirectoryPrefix + "second",
        });
        Check(existing.Ok, "staging/existing-name-extract-ok", Dump(existing));
        Check(Directory.Exists(existingTarget), "staging/existing-name-target-exists");
        Check(File.ReadAllText(Path.Combine(preExisting, "keep.txt")) == "pre-existing",
            "staging/existing-name-preexisting-unchanged");

        // 2. Every candidate name collides: fail with EXT-STAGE-CREATE and never delete the directories.
        var (exhaustedParent, exhaustedTarget) = NewStage(root, "stage-name-exhausted");
        var blocked = Path.Combine(exhaustedParent, NtlmodExtract.StagingDirectoryPrefix + "blocked");
        Directory.CreateDirectory(blocked);
        File.WriteAllText(Path.Combine(blocked, "keep.txt"), "blocked");
        var exhausted = Extract(container, exhaustedParent, exhaustedTarget, new NtlmodExtractOptions
        {
            StagingNameFactory = () => NtlmodExtract.StagingDirectoryPrefix + "blocked",
        });
        Check(!exhausted.Ok, "staging/name-exhausted-rejected", Dump(exhausted));
        Check(exhausted.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractStageCreate),
            "staging/name-exhausted-code", Dump(exhausted));
        Check(exhausted.Diagnostics.Any(d => d.Message.Contains("never reused or deleted", StringComparison.Ordinal)),
            "staging/name-exhausted-message", Dump(exhausted));
        Check(File.ReadAllText(Path.Combine(blocked, "keep.txt")) == "blocked",
            "staging/name-exhausted-preexisting-unchanged");
        Check(!Directory.Exists(exhaustedTarget), "staging/name-exhausted-no-target");

        // 3. Invalid factory names and throwing factories are argument errors, before any create.
        foreach (var invalid in new[] { "", "..", "a/b", "trailing.", "trailing ", new string('x', 129) })
        {
            var (badParent, badTarget) = NewStage(root, "stage-name-invalid");
            var invalidName = Extract(container, badParent, badTarget, new NtlmodExtractOptions
            {
                StagingNameFactory = () => invalid,
            });
            Check(!invalidName.Ok, "staging/name-invalid-rejected", "name='" + invalid + "' " + Dump(invalidName));
            Check(invalidName.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractArgument),
                "staging/name-invalid-code", "name='" + invalid + "' " + Dump(invalidName));
            CheckNoStaging(badParent, "staging/name-invalid");
        }

        var (throwParent, throwTarget) = NewStage(root, "stage-name-throws");
        var thrown = Extract(container, throwParent, throwTarget, new NtlmodExtractOptions
        {
            StagingNameFactory = () => throw new InvalidOperationException("no name"),
        });
        Check(!thrown.Ok && thrown.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractArgument),
            "staging/name-factory-throws-argument", Dump(thrown));
        CheckNoStaging(throwParent, "staging/name-factory-throws");

        // 4. The staging directory is replaced by a junction immediately after the exclusive create:
        //    the post-create check must reject it and the outside target must survive cleanup.
        var outside = NewCase(root, "stage-becomes-reparse-outside");
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "outside-keep");
        var (reparseParent, reparseTarget) = NewStage(root, "stage-becomes-reparse");
        var linkExit = -1;
        var reparse = Extract(container, reparseParent, reparseTarget, new NtlmodExtractOptions
        {
            OnStagingDirectoryCreated = staging =>
            {
                Directory.Delete(staging, recursive: true);
                linkExit = RunCmd("/c mklink /J \"" + staging + "\" \"" + outside + "\"", out _);
            },
        });
        Check(linkExit == 0, "staging/becomes-reparse-junction-created", "exit=" + linkExit);
        Check(!reparse.Ok, "staging/becomes-reparse-rejected", Dump(reparse));
        Check(reparse.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractStageReparse),
            "staging/becomes-reparse-code", Dump(reparse));
        Check(File.ReadAllText(Path.Combine(outside, "keep.txt")) == "outside-keep",
            "staging/becomes-reparse-outside-unchanged");
        Check(!File.Exists(Path.Combine(outside, "assets", "a.txt")),
            "staging/becomes-reparse-no-outside-write");
        Check(!Directory.Exists(reparseTarget), "staging/becomes-reparse-no-target");
        CheckStagingCleaned(reparseParent, "staging/becomes-reparse");

        // 5. Default failure cleanup removes the staging tree and reports no cleanup failure.
        var (cleanParent, cleanTarget) = NewStage(root, "stage-default-cleanup");
        var corrupt = WriteZip(NewCase(root, "staging-containers"), "staging-corrupt.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("assets/a.txt", Utf8("payload that will be corrupted")));
        Check(CorruptLastPayloadByte(corrupt, "assets/a.txt"), "staging/corrupt-fixture-built");
        var cleaned = Extract(corrupt, cleanParent, cleanTarget);
        Check(!cleaned.Ok, "staging/default-cleanup-failed-extract", Dump(cleaned));
        Check(cleaned.StagingCreated, "staging/default-cleanup-staging-created");
        Check(!cleaned.StagingCleanupFailed, "staging/default-cleanup-not-failed", Dump(cleaned));
        Check(!cleaned.StagingRetained, "staging/default-cleanup-not-retained", Dump(cleaned));
        CheckStagingCleaned(cleanParent, "staging/default-cleanup");
        Check(!Directory.Exists(cleanTarget), "staging/default-cleanup-no-target");

        // 6. A locked staging payload makes cleanup fail: EXT-CLEANUP-FAILED, exit 1, tree stays.
        var (lockParent2, lockTarget2) = NewStage(root, "stage-cleanup-locked");
        var lockHolder = new List<FileStream>();
        var locked = Extract(corrupt, lockParent2, lockTarget2, new NtlmodExtractOptions
        {
            OnBeforeCleanup = staging =>
            {
                // The failed extract may leave an empty staging tree, so plant a locked file here.
                var probe = Path.Combine(staging, "cleanup-lock.bin");
                File.WriteAllText(probe, "locked");
                lockHolder.Add(new FileStream(probe, FileMode.Open, FileAccess.Read, FileShare.None));
            },
        });
        foreach (var handle in lockHolder) handle.Dispose();
        Check(!locked.Ok, "staging/cleanup-locked-rejected", Dump(locked));
        Check(locked.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractCleanupFailed),
            "staging/cleanup-locked-code", Dump(locked));
        Check(locked.StagingCleanupFailed, "staging/cleanup-locked-flag", Dump(locked));
        Check(locked.ExitCode == 1, "staging/cleanup-locked-exit", "exit=" + locked.ExitCode);
        var lockedLeft = Directory.Exists(lockParent2)
            ? Directory.GetDirectories(lockParent2, NtlmodExtract.StagingDirectoryPrefix + "*")
            : Array.Empty<string>();
        Check(lockedLeft.Length == 1, "staging/cleanup-locked-tree-retained",
            string.Join(",", lockedLeft.Select(Path.GetFileName)));
        foreach (var leftover in lockedLeft) NtlmodArchivePaths.TryDeleteTree(leftover, out _);

        // 7. A throwing cleanup hook is also a reported cleanup failure.
        var (hookParent, hookTarget) = NewStage(root, "stage-cleanup-hook-throws");
        var hookThrown = Extract(corrupt, hookParent, hookTarget, new NtlmodExtractOptions
        {
            OnBeforeCleanup = _ => throw new InvalidOperationException("cleanup hook"),
        });
        Check(!hookThrown.Ok, "staging/cleanup-hook-throws-rejected", Dump(hookThrown));
        Check(hookThrown.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractCleanupFailed),
            "staging/cleanup-hook-throws-code", Dump(hookThrown));
        Check(hookThrown.StagingCleanupFailed, "staging/cleanup-hook-throws-flag", Dump(hookThrown));
        if (Directory.Exists(hookParent))
        {
            foreach (var leftover in Directory.GetDirectories(hookParent, NtlmodExtract.StagingDirectoryPrefix + "*"))
                NtlmodArchivePaths.TryDeleteTree(leftover, out _);
        }

        // 8. KeepStagingOnFailure retains the failed tree with an explicit info diagnostic.
        var (keepParent, keepTarget) = NewStage(root, "stage-keep");
        var kept = Extract(corrupt, keepParent, keepTarget, new NtlmodExtractOptions { KeepStagingOnFailure = true });
        Check(!kept.Ok, "staging/keep-rejected", Dump(kept));
        Check(kept.StagingRetained, "staging/keep-flag", Dump(kept));
        Check(kept.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractStageRetained),
            "staging/keep-code", Dump(kept));
        Check(!kept.StagingCleanupFailed, "staging/keep-no-cleanup-failure", Dump(kept));
        Check(kept.StagingPath is not null && Directory.Exists(kept.StagingPath),
            "staging/keep-tree-exists", "staging=" + kept.StagingPath);
        Check(!Directory.Exists(keepTarget), "staging/keep-no-target");
        if (kept.StagingPath is not null) NtlmodArchivePaths.TryDeleteTree(kept.StagingPath, out _);

        // 9. Success never leaves a staging tree behind even with KeepStagingOnFailure set.
        var (successParent, successTarget) = NewStage(root, "stage-keep-success");
        var success = Extract(container, successParent, successTarget,
            new NtlmodExtractOptions { KeepStagingOnFailure = true });
        Check(success.Ok, "staging/keep-success-ok", Dump(success));
        Check(!success.StagingRetained, "staging/keep-success-not-retained");
        Check(Directory.Exists(successTarget), "staging/keep-success-target-exists");
        CheckStagingCleaned(successParent, "staging/keep-success");

        // 10. TryDeleteTree distinguishes "absent" from "could not be inspected".
        var absent = Path.Combine(root, "never-created");
        var absentOk = NtlmodArchivePaths.TryDeleteTree(absent, out var absentError);
        Check(absentOk && absentError is null, "staging/delete-tree-absent-true",
            "ok=" + absentOk + " error=" + (absentError ?? "<null>"));
        var held = NewCase(root, "stage-delete-tree-held");
        var heldFile = Path.Combine(held, "held.bin");
        File.WriteAllText(heldFile, "held");
        using (var holder = new FileStream(heldFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var heldOk = NtlmodArchivePaths.TryDeleteTree(held, out var heldError);
            Check(!heldOk, "staging/delete-tree-locked-false", "error=" + heldError);
            Check(!string.IsNullOrEmpty(heldError), "staging/delete-tree-locked-error");
            Check(Directory.Exists(held), "staging/delete-tree-locked-tree-kept");
        }
        Check(NtlmodArchivePaths.TryDeleteTree(held, out _), "staging/delete-tree-unlocked-true");

        // 11. Cleanup never follows a reparse point planted inside the staging tree.
        var outsideClean = NewCase(root, "stage-cleanup-outside");
        File.WriteAllText(Path.Combine(outsideClean, "keep.txt"), "outside-cleanup-keep");
        var (reparseCleanParent, reparseCleanTarget) = NewStage(root, "stage-cleanup-reparse");
        var plantedExit = -1;
        var planted = Extract(container, reparseCleanParent, reparseCleanTarget, new NtlmodExtractOptions
        {
            OnBeforePublish = staging => plantedExit = RunCmd(
                "/c mklink /J \"" + Path.Combine(staging, "link") + "\" \"" + outsideClean + "\"", out _),
        });
        Check(plantedExit == 0, "staging/cleanup-reparse-link-created", "exit=" + plantedExit);
        Check(!planted.Ok, "staging/cleanup-reparse-rejected", Dump(planted));
        Check(File.ReadAllText(Path.Combine(outsideClean, "keep.txt")) == "outside-cleanup-keep",
            "staging/cleanup-reparse-outside-unchanged");
        CheckStagingCleaned(reparseCleanParent, "staging/cleanup-reparse");
        Check(!Directory.Exists(reparseCleanTarget), "staging/cleanup-reparse-no-target");
    }
    // ------------------------------------------------------------------ real reparse points (D4)

    private static void JunctionTests(string root)
    {
        var fixtureDir = NewCase(root, "junction-containers");
        var container = WriteZip(fixtureDir, "junction-escape.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("assets/a.txt", Utf8("inside")),
            ("link/pwn.txt", Utf8("must not escape")));
        var outside = NewCase(root, "outside-junction");
        var outsideMarker = Path.Combine(outside, "keep.txt");
        File.WriteAllText(outsideMarker, "outside-keep");

        var (parent, target) = NewStage(root, "junction-escape");
        var junctionExit = -1;
        var junctionOutput = "";
        var result = Extract(container, parent, target, new NtlmodExtractOptions
        {
            OnStagingCreated = staging => junctionExit = RunCmd(
                "/c mklink /J \"" + Path.Combine(staging, "link") + "\" \"" + outside + "\"",
                out junctionOutput),
        });
        Check(junctionExit == 0, "extract/junction-created", "exit=" + junctionExit + " " + junctionOutput);
        Check(!result.Ok, "extract/junction-escape-rejected", Dump(result));
        Check(result.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPathReparse),
            "extract/junction-escape-code", Dump(result));
        Check(!File.Exists(Path.Combine(outside, "pwn.txt")), "extract/junction-escape-no-outside-write");
        Check(File.ReadAllText(outsideMarker) == "outside-keep", "extract/junction-escape-outside-unchanged");
        Check(!Directory.Exists(target), "extract/junction-escape-no-target");
        Check(Directory.Exists(outside), "extract/junction-escape-outside-dir-still-there");
        CheckStagingCleaned(parent, "extract/junction-escape");

        // Dangling junction: create a junction, then delete its target so the link dangles.
        var danglingContainer = WriteZip(fixtureDir, "dangling-junction.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("dangling/x.txt", Utf8("through a dangling link")));
        var danglingTarget = Path.Combine(root, "dangling-target");
        Directory.CreateDirectory(danglingTarget);
        var (danglingParent, danglingOut) = NewStage(root, "dangling-junction");
        var danglingExit = -1;
        var danglingResult = Extract(danglingContainer, danglingParent, danglingOut, new NtlmodExtractOptions
        {
            OnStagingCreated = staging =>
            {
                danglingExit = RunCmd(
                    "/c mklink /J \"" + Path.Combine(staging, "dangling") + "\" \"" + danglingTarget + "\"",
                    out _);
                if (danglingExit == 0 && Directory.Exists(danglingTarget))
                    Directory.Delete(danglingTarget, recursive: true);
            },
        });
        Check(danglingExit == 0, "extract/dangling-junction-created", "exit=" + danglingExit);
        Check(!danglingResult.Ok, "extract/dangling-junction-rejected", Dump(danglingResult));
        Observe("dangling-junction-code=" + string.Join(",", danglingResult.Diagnostics.Select(d => d.Code)));
        Check(danglingResult.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPathReparse
                || d.Code == NtlmodArchiveCodes.ExtractPathCreate),
            "extract/dangling-junction-code", Dump(danglingResult));
        Check(!Directory.Exists(danglingOut), "extract/dangling-junction-no-target");
        Check(!Directory.Exists(danglingTarget), "extract/dangling-junction-target-still-absent");
        CheckStagingCleaned(danglingParent, "extract/dangling-junction");
    }

    private static void DirectorySymlinkTest(string root)
    {
        var fixtureDir = NewCase(root, "symlink-containers");
        var container = WriteZip(fixtureDir, "directory-symlink.ntlmod",
            ("ntlmod.json", Utf8(MinimalManifest())),
            ("symlink/x.txt", Utf8("through a directory symlink")));
        var outside = NewCase(root, "outside-symlink");
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "outside-symlink-keep");
        var (parent, target) = NewStage(root, "directory-symlink");
        var symlinkExit = -1;
        var symlinkOutput = "";
        var result = Extract(container, parent, target, new NtlmodExtractOptions
        {
            OnStagingCreated = staging => symlinkExit = RunCmd(
                "/c mklink /D \"" + Path.Combine(staging, "symlink") + "\" \"" + outside + "\"",
                out symlinkOutput),
        });
        if (symlinkExit != 0)
        {
            Skip("extract/directory-symlink-reparse",
                "mklink /D failed on this account: " + symlinkOutput);
            return;
        }
        Check(!result.Ok, "extract/directory-symlink-rejected", Dump(result));
        Check(result.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.ExtractPathReparse),
            "extract/directory-symlink-code", Dump(result));
        Check(!File.Exists(Path.Combine(outside, "x.txt")), "extract/directory-symlink-no-outside-write");
        Check(File.ReadAllText(Path.Combine(outside, "keep.txt")) == "outside-symlink-keep",
            "extract/directory-symlink-outside-unchanged");
        Check(!Directory.Exists(target), "extract/directory-symlink-no-target");
        CheckStagingCleaned(parent, "extract/directory-symlink");
    }

    // ------------------------------------------------------------------ helpers

    private static NtlmodExtractResult Extract(string container, string parent, string target,
        NtlmodExtractOptions? options = null) =>
        NtlmodExtract.Extract(container, parent, target, options);

    private static (string Container, string Mod) ValidContainer(
        string root, string name, string[] resources, params (string Path, string Content)[] files)
    {
        var containerDir = NewCase(root, "containers");
        var mod = MakeMod(root, "mod-" + name, Manifest(resources), files);
        var path = Path.Combine(containerDir, name + ".ntlmod");
        var pack = NtlmodPack.Pack(mod, Path.Combine(mod, "ntlmod.json"), path);
        Check(pack.Ok, "extract/fixture-pack-" + name, DumpPack(pack));
        return (path, mod);
    }

    private static (string Parent, string Target) NewStage(string root, string label)
    {
        var parent = NewCase(root, "stage-" + label);
        return (parent, Path.Combine(parent, "target"));
    }

    private static void CheckStagingCleaned(string parent, string label)
    {
        var leftovers = Directory.Exists(parent)
            ? Directory.GetDirectories(parent, NtlmodExtract.StagingDirectoryPrefix + "*")
            : Array.Empty<string>();
        Check(leftovers.Length == 0, label + "-staging-cleaned",
            string.Join(",", leftovers.Select(Path.GetFileName)));
    }

    private static void CheckNoStaging(string parent, string label)
    {
        var entries = Directory.Exists(parent)
            ? Directory.GetFileSystemEntries(parent)
            : Array.Empty<string>();
        Check(entries.Length == 0, label + "-no-staging-at-all",
            string.Join(",", entries.Select(Path.GetFileName)));
    }

    private static bool ContainsReparse(string root)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private static string[] RelativeFiles(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => NtlmodArchivePaths.RelativeEntryName(root, path))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static string NewCase(string root, string name)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string MakeMod(string root, string name, string manifestJson,
        params (string Path, string Content)[] files)
    {
        var mod = NewCase(root, name);
        File.WriteAllText(Path.Combine(mod, "ntlmod.json"), manifestJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        foreach (var file in files)
            WriteFile(Path.Combine(mod, file.Path.Replace('/', Path.DirectorySeparatorChar)),
                Utf8(file.Content));
        return mod;
    }

    private static void WriteFile(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, bytes);
    }

    private static string MinimalManifest() =>
        "{\"manifestVersion\":2,\"id\":\"example.extract\",\"name\":\"Extract Test\",\"version\":\"1.0.0\"}";

    private static string Manifest(IEnumerable<string> resources)
    {
        var list = resources.ToList();
        var builder = new StringBuilder();
        builder.Append("{\"manifestVersion\":2,\"id\":\"example.extract\",\"name\":\"Extract Test\",\"version\":\"1.0.0\"");
        if (list.Count > 0)
        {
            builder.Append(",\"resources\":[");
            for (var i = 0; i < list.Count; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append("{\"path\":\"").Append(list[i]).Append("\",\"kind\":\"asset\"}");
            }
            builder.Append(']');
        }
        builder.Append('}');
        return builder.ToString();
    }

    private static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);

    private static string WriteZip(string directory, string fileName,
        params (string Name, byte[] Data)[] entries)
    {
        var path = Path.Combine(directory, fileName);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var entry in entries)
            WriteEntry(archive, entry.Name, entry.Data);
        return path;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] data,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = archive.CreateEntry(name, level);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var payload = entry.Open();
        payload.Write(data, 0, data.Length);
    }

    private static int FindLocalHeader(byte[] bytes, string name)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        for (var offset = 0; offset + 30 <= bytes.Length;)
        {
            if (BitConverter.ToUInt32(bytes, offset) != 0x04034b50u)
            {
                offset++;
                continue;
            }
            var nameLength = BitConverter.ToUInt16(bytes, offset + 26);
            var extraLength = BitConverter.ToUInt16(bytes, offset + 28);
            if (offset + 30 + nameLength <= bytes.Length
                && nameLength == nameBytes.Length
                && bytes.AsSpan(offset + 30, nameLength).SequenceEqual(nameBytes))
                return offset;
            var dataOffset = offset + 30 + nameLength + extraLength;
            var compressed = (long)BitConverter.ToUInt32(bytes, offset + 18);
            offset = Math.Max(offset + 1, (int)Math.Min((long)bytes.Length, dataOffset + compressed));
        }
        return -1;
    }

    private static int FindCentralHeader(byte[] bytes, string name)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        for (var offset = 0; offset + 46 <= bytes.Length; offset++)
        {
            if (BitConverter.ToUInt32(bytes, offset) != 0x02014b50u) continue;
            var nameLength = BitConverter.ToUInt16(bytes, offset + 28);
            if (offset + 46 + nameLength > bytes.Length) continue;
            if (nameLength == nameBytes.Length
                && bytes.AsSpan(offset + 46, nameLength).SequenceEqual(nameBytes))
                return offset;
        }
        return -1;
    }

    private static ushort GetLocalFlags(string path, string name)
    {
        var bytes = File.ReadAllBytes(path);
        var offset = FindLocalHeader(bytes, name);
        return offset < 0 ? (ushort)0 : BitConverter.ToUInt16(bytes, offset + 6);
    }

    private static bool PatchMethod(string path, string name, ushort method)
    {
        var bytes = File.ReadAllBytes(path);
        var local = FindLocalHeader(bytes, name);
        var central = FindCentralHeader(bytes, name);
        if (local < 0 || central < 0) return false;
        BitConverter.GetBytes(method).CopyTo(bytes, local + 8);
        BitConverter.GetBytes(method).CopyTo(bytes, central + 10);
        File.WriteAllBytes(path, bytes);
        return true;
    }

    private static bool PatchFlags(string path, string name, ushort flags)
    {
        var bytes = File.ReadAllBytes(path);
        var local = FindLocalHeader(bytes, name);
        var central = FindCentralHeader(bytes, name);
        if (local < 0 || central < 0) return false;
        BitConverter.GetBytes(flags).CopyTo(bytes, local + 6);
        BitConverter.GetBytes(flags).CopyTo(bytes, central + 8);
        File.WriteAllBytes(path, bytes);
        return true;
    }

    private static bool PatchUncompressedSize(string path, string name, uint value)
    {
        var bytes = File.ReadAllBytes(path);
        var local = FindLocalHeader(bytes, name);
        var central = FindCentralHeader(bytes, name);
        if (local < 0 || central < 0) return false;
        BitConverter.GetBytes(value).CopyTo(bytes, local + 22);
        BitConverter.GetBytes(value).CopyTo(bytes, central + 24);
        File.WriteAllBytes(path, bytes);
        return true;
    }

    private static bool CorruptLastPayloadByte(string path, string name)
    {
        var bytes = File.ReadAllBytes(path);
        var local = FindLocalHeader(bytes, name);
        if (local < 0) return false;
        var nameLength = BitConverter.ToUInt16(bytes, local + 26);
        var extraLength = BitConverter.ToUInt16(bytes, local + 28);
        var compressed = (int)BitConverter.ToUInt32(bytes, local + 18);
        var dataOffset = local + 30 + nameLength + extraLength;
        if (compressed <= 0 || dataOffset + compressed > bytes.Length) return false;
        bytes[dataOffset + compressed - 1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        return true;
    }

    private static string Sha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static string Dump(NtlmodExtractResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode)
            .Append(" published=").Append(result.Published)
            .Append(" stagingCreated=").Append(result.StagingCreated)
            .Append(" target=").Append(result.TargetPath);
        foreach (var diagnostic in result.Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append("] ").Append(diagnostic.Message);
        return builder.ToString();
    }

    private static string DumpPack(NtlmodPackResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode);
        foreach (var diagnostic in result.Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append("] ").Append(diagnostic.Message);
        return builder.ToString();
    }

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
}

'@
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $buildOutput = & $dotnetPath build (Join-Path $tempRoot 'ntl-extract-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-extract-test.dll'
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
