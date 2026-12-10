<#
.SYNOPSIS
    Task140 integrity tests: SHA-256 content snapshot build, canonical serialization, strict parse and
    baseline comparison for NTLMOD containers.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodContainer,
    NtlmodResourceIndex, NtlmodIntegrity), embeds the repository manifest schema, generates synthetic
    ZIP v2 containers and asserts snapshot behaviour.

    Never writes outside its own temporary directory: fixtures are built in memory / under %TEMP%,
    the repository is untouched and no container is modified.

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
if (-not (Test-Path (Join-Path $RepoRoot 'builder\NtlmodIntegrity.cs'))) {
    Write-Output "ERROR: NtlmodIntegrity.cs not found under $RepoRoot"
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

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntlmod-integrity-test-' + [guid]::NewGuid().ToString('N'))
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
    <AssemblyName>ntl-integrity-test</AssemblyName>
    <RootNamespace>NtlIntegrityTest</RootNamespace>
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
    <Compile Include="__REPO_ROOT__\builder\NtlmodResourceIndex.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodIntegrity.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>

'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)

    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-integrity-test.csproj') -Value $csproj -Encoding UTF8
    $program = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;

    private const string ManifestMinimal = "{\"manifestVersion\":2,\"id\":\"example.integrity\",\"name\":\"Integrity\",\"version\":\"1.0.0\"}";
    private const string ManifestDeclaresMissing =
        "{\"manifestVersion\":2,\"id\":\"example.integrity\",\"name\":\"Integrity\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/missing.png\",\"kind\":\"image\"}]}";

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

    private static void Observe(string text) => Console.WriteLine("OBSERVE " + text);

    private static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-integrity-fixtures");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        Console.WriteLine("fixtures-root: " + root);
        Console.WriteLine("integrity-version: " + typeof(NtlmodIntegrity).Assembly.GetName().Version);
        BuildTests(root);
        FailureTests(root);
        CompareTests(root);
        ParseTests(root);
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ build + serialization

    private static void BuildTests(string root)
    {
        var dir = Path.Combine(root, "build");
        Directory.CreateDirectory(dir);

        var image = new byte[] { 1, 2, 3, 4 };
        var text = PseudoRandom(1800, 7);
        var valid = WriteFixture(dir, "valid.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", image),
            E("assets/b.txt", text, 8));

        var before = Sha256Hex(File.ReadAllBytes(valid));
        var result = NtlmodIntegrity.BuildFromPath(valid);
        Check(result.Ok && result.Snapshot is not null, "build/valid-ok", Dump(result));
        Check(result.SnapshotProduced, "build/valid-snapshot-produced", Dump(result));
        Check(result.FileCount == 3, "build/valid-file-count", "files=" + result.FileCount);
        Check(result.Entries.All(e => e.Verified), "build/valid-entries-verified", "");
        Check(result.Snapshot!.Verified, "build/valid-snapshot-verified", "");
        Check(result.Snapshot.Files.All(f => f.Verified), "build/valid-files-verified", "");
        Check(result.Entries.Count(e => e.IsManifest) == 1, "build/valid-manifest-count", "count=" + result.Entries.Count(e => e.IsManifest));
        Check(result.Entries.First(e => e.Path == "ntlmod.json").IsManifest, "build/valid-manifest-flagged", "");
        Check(!result.Entries.First(e => e.Path == "assets/a.png").IsManifest, "build/valid-payload-not-manifest", "");
        Check(result.Entries.First(e => e.Path == "assets/a.png").Sha256 == Sha256Hex(image), "build/valid-sha256-payload", "");
        Check(result.Entries.First(e => e.Path == "ntlmod.json").Sha256 == Sha256Hex(Encoding.UTF8.GetBytes(ManifestMinimal)),
            "build/valid-sha256-manifest", "");
        Check(result.Entries.First(e => e.Path == "assets/b.txt").UncompressedLength == text.Length,
            "build/valid-deflate-length", "length=" + result.Entries.First(e => e.Path == "assets/b.txt").UncompressedLength);
        Check(result.Snapshot.TotalBytes == image.Length + text.Length + ManifestMinimal.Length,
            "build/valid-total-bytes", "total=" + result.Snapshot.TotalBytes);
        Check(Sha256Hex(File.ReadAllBytes(valid)) == before, "build/valid-input-unchanged", "container bytes changed");
        Check(Directory.GetFiles(dir).Length == 1, "build/valid-no-files-created", "files=" + Directory.GetFiles(dir).Length);

        // Canonical serialization: fixed field order, LF only, no BOM, no timestamp, no absolute path.
        var json = result.ToJson();
        Check(json is not null && json.StartsWith("{\n  \"schemaVersion\": \"ntlmod-integrity/0.1-proposed\",\n  \"algorithm\": \"sha256\",\n  \"files\": [\n", StringComparison.Ordinal),
            "build/json-header", "json=" + Head(json, 160));
        Check(json!.IndexOf('\r') < 0, "build/json-lf-only", "json contains CR");
        var utf8 = result.Snapshot.ToUtf8Bytes();
        Check(utf8.Length > 2 && utf8[0] == (byte)'{' && !(utf8.Length > 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF),
            "build/json-no-bom", "");
        Check(json.IndexOf("generatedAt", StringComparison.Ordinal) < 0, "build/json-no-timestamp", "");
        Check(json.IndexOf(dir, StringComparison.Ordinal) < 0 && json.IndexOf(":\\", StringComparison.Ordinal) < 0,
            "build/json-no-absolute-path", "");
        Check(json.Contains("\"uncompressedLength\": " + image.Length + ",", StringComparison.Ordinal), "build/json-length-field", "");
        Check(json.Contains("\"sha256\": \"" + Sha256Hex(image) + "\"", StringComparison.Ordinal), "build/json-digest-field", "");
        Check(json.Contains("\"isManifest\": true", StringComparison.Ordinal), "build/json-manifest-field", "");

        var repeat = NtlmodIntegrity.BuildFromPath(valid);
        Check(repeat.ToJson() == json, "build/repeat-build-identical", "different bytes for the same input");
        Check(result.Snapshot.ToJson() == result.Snapshot.ToJson(), "build/repeat-serialize-identical", "");
        // The same container opened twice must produce the same text even when entry order differs in memory.
        var reopened = NtlmodContainerReader.Open(valid);
        Check(reopened.Ok, "build/reopen-ok", "");
        var reordered = new NtlmodContainerResult
        {
            Opened = true,
            ExitCode = 0,
            Entries = reopened.Entries.Reverse().ToList(),
        };
        using (var stream = File.OpenRead(valid))
        {
            var reversed = NtlmodIntegrity.BuildFromStream(stream, reordered);
            Check(reversed.ToJson() == json, "build/entry-order-independent", "different bytes after reversing entries");
        }

        // Only Kind=File entries are hashed: a directory entry must not appear in the snapshot.
        var withDirectory = WriteFixture(dir, "directory.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            DirectoryEntry("assets/"),
            E("assets/a.png", image));
        var directoryResult = NtlmodIntegrity.BuildFromPath(withDirectory);
        Check(directoryResult.Ok, "build/directory-ok", Dump(directoryResult));
        Check(directoryResult.FileCount == 2, "build/directory-file-count", "files=" + directoryResult.FileCount);
        Check(directoryResult.Snapshot!.Files.All(f => !f.Path.EndsWith("/", StringComparison.Ordinal) && f.Path != "assets/"),
            "build/directory-excluded", string.Join(",", directoryResult.Snapshot.Files.Select(f => f.Path)));

        // Ordering is normalized-path ordinal, independent of archive order.
        var outOfOrder = WriteFixture(dir, "order.ntlmod",
            E("z.txt", new byte[] { 3 }),
            E("assets/b.txt", new byte[] { 2 }),
            E("a.txt", new byte[] { 1 }),
            E("ntlmod.json", ManifestMinimal));
        var orderResult = NtlmodIntegrity.BuildFromPath(outOfOrder);
        var paths = orderResult.Snapshot!.Files.Select(f => f.Path).ToList();
        var expected = new List<string> { "a.txt", "assets/b.txt", "ntlmod.json", "z.txt" };
        Check(paths.SequenceEqual(expected), "build/sorted-normalized-ordinal", string.Join(",", paths));

        // Manifest declarations are out of scope for the digest: the snapshot reflects real entries only.
        var declared = WriteFixture(dir, "declared-missing.ntlmod",
            E("ntlmod.json", ManifestDeclaresMissing),
            E("assets/a.png", image));
        var declaredResult = NtlmodIntegrity.BuildFromPath(declared);
        Check(declaredResult.Ok, "build/declaration-does-not-block", Dump(declaredResult));
        Check(declaredResult.FileCount == 2, "build/declaration-file-count", "files=" + declaredResult.FileCount);
        Check(declaredResult.Snapshot!.Files.All(f => f.Path != "assets/missing.png"),
            "build/declaration-not-invented", string.Join(",", declaredResult.Snapshot.Files.Select(f => f.Path)));
        Check(!declaredResult.ToJson()!.Contains("missing.png", StringComparison.Ordinal), "build/declaration-absent-from-json", "");

        // Missing manifest declaration does not stop the container from opening/hashing.
        var undeclared = WriteFixture(dir, "undeclared.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", image),
            E("assets/extra.bin", new byte[] { 42 }));
        var undeclaredResult = NtlmodIntegrity.BuildFromPath(undeclared);
        Check(undeclaredResult.Ok && undeclaredResult.FileCount == 3, "build/undeclared-entries-included", Dump(undeclaredResult));
    }

    // ------------------------------------------------------------------ failure paths

    private static void FailureTests(string root)
    {
        var dir = Path.Combine(root, "failures");
        Directory.CreateDirectory(dir);

        // Payload byte flipped after the archive was built: the container still opens (local header fields
        // are untouched) but the content CRC no longer matches.
        var flip = Zip.Build(new[]
        {
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
        });
        var flipBytes = (byte[])flip.Bytes.Clone();
        flipBytes[flip.DataOffsets[1]] ^= 0xFF;
        var crcPath = Path.Combine(dir, "crc-flip.ntlmod");
        File.WriteAllBytes(crcPath, flipBytes);
        var opened = NtlmodContainerReader.Open(crcPath);
        Check(opened.Ok, "failure/container-opens-with-bad-crc", "exit=" + opened.ExitCode);
        var crcResult = NtlmodIntegrity.BuildFromPath(crcPath);
        Check(!crcResult.Ok && crcResult.Snapshot is null, "failure/crc-no-snapshot", Dump(crcResult));
        Check(crcResult.Failures.Any(f => f.Code == NtlmodIntegrityCodes.CrcMismatch), "failure/crc-code", DumpFailures(crcResult));
        Check(crcResult.Entries.All(e => e.Verified) && crcResult.Entries.Count == 1, "failure/crc-only-verified-entries",
            "entries=" + crcResult.Entries.Count);

        // Self-contained local-header checks: a forged central directory can never reach ReadEntryData.
        var localPath = WriteFixture(dir, "local-header.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 9, 8, 7, 6 }));
        var localOpened = NtlmodContainerReader.Open(localPath);
        var target = localOpened.Entries.First(e => e.RawName == "assets/a.png");
        using (var stream = File.OpenRead(localPath))
        {
            var wrongMethod = Clone(target, compressionMethod: 8);
            var methodResult = NtlmodIntegrity.BuildFromStream(stream, FakeContainer(wrongMethod));
            Check(!methodResult.Ok && methodResult.Failures.Any(f => f.Code == NtlmodIntegrityCodes.LocalMismatch),
                "failure/local-method-mismatch", DumpFailures(methodResult));

            var wrongCrc = Clone(target, crc: target.Crc32 ^ 0xFFFFFFFFu);
            var crcMismatch = NtlmodIntegrity.BuildFromStream(stream, FakeContainer(wrongCrc));
            Check(!crcMismatch.Ok && crcMismatch.Failures.Any(f => f.Code == NtlmodIntegrityCodes.LocalMismatch),
                "failure/local-crc-field-mismatch", DumpFailures(crcMismatch));

            var wrongSize = Clone(target, uncompressedLength: target.UncompressedLength + 1);
            var sizeMismatch = NtlmodIntegrity.BuildFromStream(stream, FakeContainer(wrongSize));
            Check(!sizeMismatch.Ok && sizeMismatch.Failures.Any(f => f.Code == NtlmodIntegrityCodes.LocalMismatch),
                "failure/local-size-mismatch", DumpFailures(sizeMismatch));

            var wrongOffset = Clone(target, localHeaderOffset: 1);
            var signature = NtlmodIntegrity.BuildFromStream(stream, FakeContainer(wrongOffset));
            Check(!signature.Ok && signature.Failures.Any(f => f.Code == NtlmodIntegrityCodes.LocalSignature),
                "failure/local-signature", DumpFailures(signature));

            var pastEnd = Clone(target, localHeaderOffset: new FileInfo(localPath).Length - 4);
            var truncated = NtlmodIntegrity.BuildFromStream(stream, FakeContainer(pastEnd));
            Check(!truncated.Ok && truncated.Failures.Any(f => f.Code == NtlmodIntegrityCodes.LocalTruncated),
                "failure/local-truncated", DumpFailures(truncated));
        }

        // Unsupported compression method: the container reader rejects the archive, and the integrity layer
        // must reject it independently (defence in depth), not hash raw bytes.
        var methodZip = Zip.Build(new[]
        {
            new ZipEntrySpec { Name = "assets/raw.bin", Data = new byte[] { 1, 2, 3, 4 }, Method = 12 },
        });
        var methodPath = Path.Combine(dir, "method12.ntlmod");
        File.WriteAllBytes(methodPath, methodZip.Bytes);
        var methodOpened = NtlmodContainerReader.Open(methodPath);
        Check(!methodOpened.Ok && methodOpened.HasCode(NtlmodContainerCodes.EntryMethod), "failure/method-container-rejects",
            "exit=" + methodOpened.ExitCode);
        var rawEntry = new NtlmodContainerEntry
        {
            RawName = "assets/raw.bin",
            NormalizedName = "assets/raw.bin",
            Kind = NtlmodContainerEntryKind.File,
            CompressionMethod = 12,
            CompressedLength = 4,
            UncompressedLength = 4,
            Crc32 = CrcOf(new byte[] { 1, 2, 3, 4 }),
            LocalHeaderOffset = 0,
        };
        using (var stream = File.OpenRead(methodPath))
        {
            var methodResult = NtlmodIntegrity.BuildFromStream(stream, FakeContainer(rawEntry));
            Check(!methodResult.Ok && methodResult.Failures.Any(f => f.Code == NtlmodIntegrityCodes.UnsupportedMethod),
                "failure/unsupported-method", DumpFailures(methodResult));
        }

        // Limits: per entry, per total, file count.
        var valid = WriteFixture(dir, "limits.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }));
        var entryLimit = NtlmodIntegrity.BuildFromPath(valid, null, new NtlmodIntegrityLimits { MaxEntryUncompressedBytes = 3 });
        Check(!entryLimit.Ok && entryLimit.Snapshot is null
            && entryLimit.Failures.Any(f => f.Code == NtlmodIntegrityCodes.EntryTooLarge), "limits/entry", DumpFailures(entryLimit));
        var totalLimit = NtlmodIntegrity.BuildFromPath(valid, null, new NtlmodIntegrityLimits { MaxTotalUncompressedBytes = 10 });
        Check(!totalLimit.Ok && totalLimit.Failures.Any(f => f.Code == NtlmodIntegrityCodes.TotalTooLarge), "limits/total", DumpFailures(totalLimit));
        var countLimit = NtlmodIntegrity.BuildFromPath(valid, null, new NtlmodIntegrityLimits { MaxFiles = 1 });
        Check(!countLimit.Ok && countLimit.Failures.Any(f => f.Code == NtlmodIntegrityCodes.FileCount), "limits/file-count", DumpFailures(countLimit));

        // An unusable container never produces a snapshot.
        var notZip = Path.Combine(dir, "not-a-zip.ntlmod");
        File.WriteAllText(notZip, "this is not a zip archive");
        var notZipResult = NtlmodIntegrity.BuildFromPath(notZip);
        Check(!notZipResult.Ok && notZipResult.Snapshot is null
            && notZipResult.Failures.Any(f => f.Code == NtlmodIntegrityCodes.ContainerUnusable), "invalid/not-zip", Dump(notZipResult));

        var validBytes = File.ReadAllBytes(valid);
        var truncatedPath = Path.Combine(dir, "truncated.ntlmod");
        File.WriteAllBytes(truncatedPath, validBytes.Take(validBytes.Length / 2).ToArray());
        var truncatedResult = NtlmodIntegrity.BuildFromPath(truncatedPath);
        Check(!truncatedResult.Ok && truncatedResult.Failures.Any(f => f.Code == NtlmodIntegrityCodes.ContainerUnusable),
            "invalid/truncated", Dump(truncatedResult));

        var nullContainer = NtlmodIntegrity.Build((NtlmodContainerResult?)null);
        Check(!nullContainer.Ok && nullContainer.Failures.Any(f => f.Code == NtlmodIntegrityCodes.NoSource), "invalid/null-container", Dump(nullContainer));
        var emptyPath = NtlmodIntegrity.BuildFromPath("");
        Check(!emptyPath.Ok && emptyPath.Failures.Any(f => f.Code == NtlmodIntegrityCodes.NoSource), "invalid/empty-path", Dump(emptyPath));

        // Partial verification stays unpublished: only fully read entries are listed, and no snapshot exists.
        var mixed = Zip.Build(new[]
        {
            E("ntlmod.json", ManifestMinimal),
            E("assets/bad.bin", new byte[] { 5, 5, 5 }),
        });
        var mixedBytes = (byte[])mixed.Bytes.Clone();
        mixedBytes[mixed.DataOffsets[1]] ^= 0x01;
        var mixedPath = Path.Combine(dir, "partial.ntlmod");
        File.WriteAllBytes(mixedPath, mixedBytes);
        var partial = NtlmodIntegrity.BuildFromPath(mixedPath);
        Check(!partial.Ok && partial.Snapshot is null && !partial.SnapshotProduced, "verified/partial-not-published", Dump(partial));
        Check(partial.Entries.Count == 1 && partial.Entries.All(e => e.Verified && e.Path == "ntlmod.json"),
            "verified/partial-only-read-entries", string.Join(",", partial.Entries.Select(e => e.Path)));
        Check(partial.ToJson() is null, "verified/partial-no-json", "");
    }

    // ------------------------------------------------------------------ comparison

    private static void CompareTests(string root)
    {
        var dir = Path.Combine(root, "compare");
        Directory.CreateDirectory(dir);

        var baselineContainer = WriteFixture(dir, "baseline.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
            E("assets/b.txt", new byte[] { 5, 6, 7, 8, 9 }),
            E("assets/c.bin", new byte[] { 10, 11, 12 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }));
        var baseline = NtlmodIntegrity.BuildFromPath(baselineContainer).Snapshot;
        Check(baseline is not null, "compare/baseline-snapshot");

        var sameContainer = WriteFixture(dir, "same.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
            E("assets/b.txt", new byte[] { 5, 6, 7, 8, 9 }),
            E("assets/c.bin", new byte[] { 10, 11, 12 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }));
        var same = NtlmodIntegrity.BuildFromPath(sameContainer).Snapshot;
        var identical = NtlmodIntegrityComparison.Compare(same, baseline);
        Check(identical.IsValid && identical.Identical && identical.TotalCount == 0, "compare/identical", DumpComparison(identical));
        Check(identical.CaseOnlyPaths.Count == 0, "compare/identical-no-case-diff", "");

        // One payload byte changed and the archive rebuilt (CRC updated): digest differs, size does not.
        var digestContainer = WriteFixture(dir, "digest.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 5 }),
            E("assets/b.txt", new byte[] { 5, 6, 7, 8, 9 }),
            E("assets/c.bin", new byte[] { 10, 11, 12 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }));
        var digest = NtlmodIntegrity.BuildFromPath(digestContainer).Snapshot;
        var digestComparison = NtlmodIntegrityComparison.Compare(digest, baseline);
        Check(digestComparison.DigestMismatchCount == 1, "compare/digest-mismatch", DumpComparison(digestComparison));
        Check(digestComparison.DigestMismatch[0].Path == "assets/a.png", "compare/digest-path", digestComparison.DigestMismatch[0].Path);
        Check(digestComparison.SizeMismatchCount == 0 && digestComparison.MissingCount == 0 && digestComparison.ExtraCount == 0,
            "compare/digest-only-the-change", DumpComparison(digestComparison));
        Check(digestComparison.DigestMismatch[0].BaselineSha256 != digestComparison.DigestMismatch[0].CurrentSha256,
            "compare/digest-both-digests", "");

        // Length change is a size mismatch, not a digest mismatch.
        var sizeContainer = WriteFixture(dir, "size.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
            E("assets/b.txt", new byte[] { 5, 6, 7, 8, 9, 10 }),
            E("assets/c.bin", new byte[] { 10, 11, 12 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }));
        var size = NtlmodIntegrity.BuildFromPath(sizeContainer).Snapshot;
        var sizeComparison = NtlmodIntegrityComparison.Compare(size, baseline);
        Check(sizeComparison.SizeMismatchCount == 1 && sizeComparison.DigestMismatchCount == 0,
            "compare/size-mismatch", DumpComparison(sizeComparison));
        Check(sizeComparison.SizeMismatch[0].Path == "assets/b.txt"
            && sizeComparison.SizeMismatch[0].BaselineLength == 5 && sizeComparison.SizeMismatch[0].CurrentLength == 6,
            "compare/size-lengths", DumpComparison(sizeComparison));

        // Extra file.
        var extraContainer = WriteFixture(dir, "extra.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
            E("assets/b.txt", new byte[] { 5, 6, 7, 8, 9 }),
            E("assets/c.bin", new byte[] { 10, 11, 12 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }),
            E("assets/extra.bin", new byte[] { 42 }));
        var extra = NtlmodIntegrity.BuildFromPath(extraContainer).Snapshot;
        var extraComparison = NtlmodIntegrityComparison.Compare(extra, baseline);
        Check(extraComparison.ExtraCount == 1 && extraComparison.Extra[0].Path == "assets/extra.bin"
            && extraComparison.MissingCount == 0 && extraComparison.TotalCount == 1, "compare/extra", DumpComparison(extraComparison));

        // Missing file.
        var missingContainer = WriteFixture(dir, "missing.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
            E("assets/c.bin", new byte[] { 10, 11, 12 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }));
        var missing = NtlmodIntegrity.BuildFromPath(missingContainer).Snapshot;
        var missingComparison = NtlmodIntegrityComparison.Compare(missing, baseline);
        Check(missingComparison.MissingCount == 1 && missingComparison.Missing[0].Path == "assets/b.txt"
            && missingComparison.ExtraCount == 0 && missingComparison.TotalCount == 1, "compare/missing", DumpComparison(missingComparison));
        Check(missingComparison.Missing[0].BaselineLength == 5 && missingComparison.Missing[0].BaselineSha256 is not null,
            "compare/missing-baseline-details", "");

        // Case-only rename is the same path (normalized comparison) and reports no change entry.
        var caseContainer = WriteFixture(dir, "case.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("ASSETS/A.PNG", new byte[] { 1, 2, 3, 4 }),
            E("ASSETS/B.TXT", new byte[] { 5, 6, 7, 8, 9 }),
            E("ASSETS/C.BIN", new byte[] { 10, 11, 12 }),
            E("ASSETS/D.DAT", new byte[] { 13, 14, 15, 16, 17, 18 }));
        var caseResult = NtlmodIntegrity.BuildFromPath(caseContainer);
        Check(caseResult.Ok, "compare/case-container-ok", Dump(caseResult));
        var caseComparison = NtlmodIntegrityComparison.Compare(caseResult.Snapshot, baseline);
        Check(caseComparison.TotalCount == 0, "compare/case-only-no-changes", DumpComparison(caseComparison));
        Check(caseComparison.CaseOnlyPaths.Count == 4, "compare/case-only-count", string.Join(",", caseComparison.CaseOnlyPaths));
        Check(caseComparison.CaseOnlyPaths.Contains("ASSETS/A.PNG"), "compare/case-only-path", string.Join(",", caseComparison.CaseOnlyPaths));

        // Combined summary: one missing, one extra, one size, one digest.
        var combinedContainer = WriteFixture(dir, "combined.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4, 5 }),
            E("assets/b.txt", new byte[] { 6, 7, 8, 9, 9 }),
            E("assets/d.dat", new byte[] { 13, 14, 15, 16, 17, 18 }),
            E("assets/e.bin", new byte[] { 99 }));
        var combined = NtlmodIntegrity.BuildFromPath(combinedContainer).Snapshot;
        var combinedComparison = NtlmodIntegrityComparison.Compare(combined, baseline);
        Check(combinedComparison.TotalCount == 4, "compare/combined-total", DumpComparison(combinedComparison));
        Check(combinedComparison.MissingCount == 1 && combinedComparison.ExtraCount == 1
            && combinedComparison.SizeMismatchCount == 1 && combinedComparison.DigestMismatchCount == 1, "compare/combined-kinds",
            DumpComparison(combinedComparison));
        Check(combinedComparison.Changes.Select(c => c.Kind).SequenceEqual(new[]
            {
                NtlmodIntegrityChangeKind.SizeMismatch,
                NtlmodIntegrityChangeKind.DigestMismatch,
                NtlmodIntegrityChangeKind.Missing,
                NtlmodIntegrityChangeKind.Extra,
            }), "compare/combined-order", string.Join(",", combinedComparison.Changes.Select(c => c.Kind + ":" + c.Path)));

        var nullCurrent = NtlmodIntegrityComparison.Compare(null, baseline);
        Check(!nullCurrent.IsValid && nullCurrent.Error is not null && nullCurrent.TotalCount == 0, "compare/null-current", nullCurrent.Error ?? "");
        var nullBaseline = NtlmodIntegrityComparison.Compare(baseline, null);
        Check(!nullBaseline.IsValid && nullBaseline.TotalCount == 0, "compare/null-baseline", "");

        // Both snapshots can be produced from parsed text: comparison is content-level, not object identity.
        var parseResult = NtlmodIntegritySnapshot.Parse(NtlmodIntegrity.BuildFromPath(baselineContainer).ToJson());
        Check(parseResult.Ok && parseResult.Snapshot is not null, "compare/parse-baseline-ok", "");
        var fromText = NtlmodIntegrityComparison.Compare(caseResult.Snapshot, parseResult.Snapshot);
        Check(fromText.IsValid && fromText.TotalCount == 0, "compare/parsed-baseline", DumpComparison(fromText));
    }

    // ------------------------------------------------------------------ strict parse

    private static void ParseTests(string root)
    {
        var dir = Path.Combine(root, "parse");
        Directory.CreateDirectory(dir);

        var valid = WriteFixture(dir, "parse-source.ntlmod",
            E("ntlmod.json", ManifestMinimal),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
            E("assets/b.txt", new byte[] { 5, 6 }, 8));
        var built = NtlmodIntegrity.BuildFromPath(valid).Snapshot!;
        var canonical = built.ToJson();

        var roundTrip = NtlmodIntegritySnapshot.Parse(canonical);
        Check(roundTrip.Ok && roundTrip.Snapshot is not null, "parse/canonical-ok", DumpParse(roundTrip));
        Check(roundTrip.Snapshot!.FileCount == 3, "parse/canonical-count", "files=" + roundTrip.Snapshot!.FileCount);
        Check(!roundTrip.Snapshot.Verified, "parse/parsed-not-verified", "");
        Check(roundTrip.Snapshot.Files.All(f => !f.Verified), "parse/parsed-files-not-verified", "");
        Check(roundTrip.Snapshot.ToJson() == canonical, "parse/round-trip-identical", "round trip changed bytes");

        // Whitespace and indentation are not significant; only semantic shape is validated.
        var compact = JsonNode.Parse(canonical)!.ToJsonString();
        var compactParse = NtlmodIntegritySnapshot.Parse(compact);
        Check(compactParse.Ok && compactParse.Snapshot!.ToJson() == canonical, "parse/compact-input-normalizes", DumpParse(compactParse));

        var emptyFiles = "{\"schemaVersion\": \"ntlmod-integrity/0.1-proposed\", \"algorithm\": \"sha256\", \"files\": []}";
        var emptyParse = NtlmodIntegritySnapshot.Parse(emptyFiles);
        Check(emptyParse.Ok && emptyParse.Snapshot!.FileCount == 0, "parse/empty-files", DumpParse(emptyParse));

        ExpectParseFailure("parse/missing-root-field", Mutate(canonical, root => root.Remove("files")),
            NtlmodIntegrityCodes.SnapshotMissingField);
        ExpectParseFailure("parse/missing-item-field",
            Mutate(canonical, root => root["files"]![0]!.AsObject().Remove("sha256")),
            NtlmodIntegrityCodes.SnapshotMissingField);
        ExpectParseFailure("parse/unknown-root-field", Mutate(canonical, root => root["generatedAt"] = "2026-01-01"),
            NtlmodIntegrityCodes.SnapshotUnknownField);
        ExpectParseFailure("parse/unknown-item-field",
            Mutate(canonical, root => root["files"]![0]!["signature"] = "x"),
            NtlmodIntegrityCodes.SnapshotUnknownField);
        ExpectParseFailure("parse/duplicate-json-key",
            canonical.Replace("  \"algorithm\": \"sha256\",\n", "  \"algorithm\": \"sha256\",\n  \"algorithm\": \"sha256\",\n"),
            NtlmodIntegrityCodes.SnapshotDuplicateKey);
        ExpectParseFailure("parse/schema-version", Mutate(canonical, root => root["schemaVersion"] = "ntlmod-integrity/0.2-proposed"),
            NtlmodIntegrityCodes.SnapshotSchemaVersion);
        ExpectParseFailure("parse/algorithm-unsupported", Mutate(canonical, root => root["algorithm"] = "sha512"),
            NtlmodIntegrityCodes.SnapshotAlgorithm);
        ExpectParseFailure("parse/digest-uppercase", Mutate(canonical, root => root["files"]![0]!["sha256"] = new string('A', 64)),
            NtlmodIntegrityCodes.SnapshotDigest);
        ExpectParseFailure("parse/digest-short", Mutate(canonical, root => root["files"]![0]!["sha256"] = new string('a', 63)),
            NtlmodIntegrityCodes.SnapshotDigest);
        ExpectParseFailure("parse/digest-not-hex", Mutate(canonical, root => root["files"]![0]!["sha256"] = new string('z', 64)),
            NtlmodIntegrityCodes.SnapshotDigest);
        ExpectParseFailure("parse/negative-length", Mutate(canonical, root => root["files"]![0]!["uncompressedLength"] = -1),
            NtlmodIntegrityCodes.SnapshotLength);
        ExpectParseFailure("parse/length-type", Mutate(canonical, root => root["files"]![0]!["uncompressedLength"] = "4"),
            NtlmodIntegrityCodes.SnapshotFieldType);
        ExpectParseFailure("parse/length-not-integer",
            Mutate(canonical, root => root["files"]![0]!["uncompressedLength"] = JsonNode.Parse("4.5")!),
            NtlmodIntegrityCodes.SnapshotFieldType);
        ExpectParseFailure("parse/files-type", Mutate(canonical, root => root["files"] = 5),
            NtlmodIntegrityCodes.SnapshotFieldType);
        ExpectParseFailure("parse/root-array", "[1,2,3]", NtlmodIntegrityCodes.SnapshotText);
        ExpectParseFailure("parse/not-json", "this is not json", NtlmodIntegrityCodes.SnapshotText);
        ExpectParseFailure("parse/null-text", null, NtlmodIntegrityCodes.SnapshotText);

        foreach (var badPath in new[]
        {
            "../escape.png", "/absolute.png", "C:/drive.png", "assets//empty.png", "assets\\backslash.png",
            "assets/./dot.png", "assets/", "assets/trailing.",
        })
        {
            ExpectParseFailure("parse/path-" + BadPathLabel(badPath),
                Mutate(canonical, root => root["files"]![0]!["path"] = badPath), NtlmodIntegrityCodes.SnapshotPath);
        }

        // Ordering and duplicates are canonical-form rules.
        ExpectParseFailure("parse/order",
            Mutate(canonical, root =>
            {
                var files = root["files"]!.AsArray();
                var first = files[0]!.DeepClone();
                files[0] = files[1]!.DeepClone();
                files[1] = first;
            }), NtlmodIntegrityCodes.SnapshotOrder);
        ExpectParseFailure("parse/duplicate-path",
            Mutate(canonical, root =>
            {
                var files = root["files"]!.AsArray();
                files[1]!["path"] = files[0]!["path"]!.GetValue<string>();
            }), NtlmodIntegrityCodes.SnapshotDuplicatePath);

        // Limits on parse.
        ExpectParseFailure("parse/snapshot-bytes-limit", canonical, NtlmodIntegrityCodes.SnapshotLimit,
            new NtlmodIntegrityLimits { MaxSnapshotBytes = 40 });
        ExpectParseFailure("parse/file-count-limit", canonical, NtlmodIntegrityCodes.SnapshotLimit,
            new NtlmodIntegrityLimits { MaxFiles = 1 });
        ExpectParseFailure("parse/entry-length-limit", canonical, NtlmodIntegrityCodes.SnapshotLimit,
            new NtlmodIntegrityLimits { MaxEntryUncompressedBytes = 1 });
        ExpectParseFailure("parse/total-length-limit", canonical, NtlmodIntegrityCodes.SnapshotLimit,
            new NtlmodIntegrityLimits { MaxTotalUncompressedBytes = 1 });
        ExpectParseFailure("parse/path-length-limit", canonical, NtlmodIntegrityCodes.SnapshotLimit,
            new NtlmodIntegrityLimits { MaxPathLength = 3 });

        // Parse never marks content verified and never invents a build result.
        var parsed = NtlmodIntegritySnapshot.Parse(canonical);
        Check(parsed.Snapshot is not null && parsed.Snapshot.Verified == false, "parse/verified-flag-false", "");
        var tampered = Mutate(canonical, root => root["files"]![0]!["sha256"] = new string('0', 64));
        var tamperedParse = NtlmodIntegritySnapshot.Parse(tampered);
        Check(tamperedParse.Ok, "parse/tampered-digest-is-accepted-as-text", DumpParse(tamperedParse));
        Check(!tamperedParse.Snapshot!.Verified, "parse/tampered-digest-unverified", "");
    }

    private static void ExpectParseFailure(string label, string? text, string expectedCode, NtlmodIntegrityLimits? limits = null)
    {
        var ok = NtlmodIntegritySnapshot.TryParse(text, out var snapshot, out var failures, limits);
        Check(!ok && snapshot is null && failures.Any(f => f.Code == expectedCode), label,
            "ok=" + ok + " codes=" + string.Join(",", failures.Select(f => f.Code)));
    }

    private static string BadPathLabel(string path) => path
        .Replace("../", "parent-").Replace("/", "-").Replace("\\", "backslash-").Replace(".", "dot").Replace(":", "colon");

    // ------------------------------------------------------------------ fixture helpers

    private static string WriteFixture(string dir, string name, params ZipEntrySpec[] specs)
    {
        var fixture = Zip.Build(specs);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, fixture.Bytes);
        return path;
    }

    private static string Mutate(string json, Action<JsonObject> mutate)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        mutate(root);
        return root.ToJsonString();
    }

    private static ZipEntrySpec E(string name, byte[] data, int method = 0)
        => new() { Name = name, Data = data, Method = method };

    private static ZipEntrySpec E(string name, string text, int method = 0)
        => new() { Name = name, Data = Encoding.UTF8.GetBytes(text), Method = method };

    private static ZipEntrySpec DirectoryEntry(string name)
        => new() { Name = name, Data = Array.Empty<byte>(), ExternalAttributes = 0x10 };

    private static NtlmodContainerEntry Clone(
        NtlmodContainerEntry source,
        int? compressionMethod = null,
        uint? crc = null,
        long? uncompressedLength = null,
        long? localHeaderOffset = null)
        => new()
        {
            RawName = source.RawName,
            NormalizedName = source.NormalizedName,
            Kind = source.Kind,
            CompressionMethod = compressionMethod ?? source.CompressionMethod,
            GeneralPurposeFlags = source.GeneralPurposeFlags,
            Encrypted = source.Encrypted,
            IsSymlink = source.IsSymlink,
            UsesZip64 = source.UsesZip64,
            CompressedLength = source.CompressedLength,
            UncompressedLength = uncompressedLength ?? source.UncompressedLength,
            Crc32 = crc ?? source.Crc32,
            LocalHeaderOffset = localHeaderOffset ?? source.LocalHeaderOffset,
        };

    private static NtlmodContainerResult FakeContainer(params NtlmodContainerEntry[] entries) => new()
    {
        Opened = true,
        ExitCode = 0,
        Entries = entries,
    };

    private static byte[] PseudoRandom(int length, int seed)
    {
        var data = new byte[length];
        uint state = (uint)seed * 2654435761u + 12345u;
        for (var i = 0; i < length; i++)
        {
            state = state * 1664525u + 1013904223u;
            data[i] = (byte)(state >> 24);
        }
        return data;
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string Head(string? text, int count)
        => text is null ? "null" : (text.Length <= count ? text : text.Substring(0, count));

    private static string Dump(NtlmodIntegrityResult result)
        => "ok=" + result.Ok + " files=" + result.FileCount + " failures=[" + string.Join(",", result.Failures.Select(f => f.Code)) + "]";

    private static string DumpFailures(NtlmodIntegrityResult result)
        => string.Join("; ", result.Failures.Select(f => f.ToString()));

    private static string DumpParse(NtlmodIntegrityParseResult result)
        => "ok=" + result.Ok + " files=" + (result.Snapshot?.FileCount ?? -1) + " failures=["
           + string.Join(",", result.Failures.Select(f => f.Code)) + "]";

    private static string DumpComparison(NtlmodIntegrityComparison comparison)
        => "total=" + comparison.TotalCount + " missing=" + comparison.MissingCount + " extra=" + comparison.ExtraCount
           + " size=" + comparison.SizeMismatchCount + " digest=" + comparison.DigestMismatchCount
           + " caseOnly=" + comparison.CaseOnlyPaths.Count + " error=" + (comparison.Error ?? "-");

    // ------------------------------------------------------------------ ZIP fixture writer

    internal sealed class ZipEntrySpec
    {
        public required string Name;
        public byte[] Data = Array.Empty<byte>();
        public int Method;
        public ushort Flags;
        public byte[] Extra = Array.Empty<byte>();
        public uint ExternalAttributes;
        public bool OverrideCrc;
        public uint Crc;
        public int? LocalMethod;
        public ushort? LocalFlags;
        public uint? LocalCrc;
        public uint? LocalCompressed;
        public uint? LocalUncompressed;
    }

    internal sealed class ZipFixture
    {
        public byte[] Bytes = Array.Empty<byte>();
        public List<long> LocalOffsets = new();
        public List<long> DataOffsets = new();
    }

    internal static class Zip
    {
        private const uint LocalSignature = 0x04034b50;
        private const uint CentralSignature = 0x02014b50;
        private const uint EndSignature = 0x06054b50;

        public static ZipFixture Build(IReadOnlyList<ZipEntrySpec> specs)
        {
            var fixture = new ZipFixture();
            using var memory = new MemoryStream();
            using var writer = new BinaryWriter(memory, new UTF8Encoding(false), leaveOpen: true);
            var payloads = new List<byte[]>(specs.Count);
            var crcs = new List<uint>(specs.Count);
            var names = new List<byte[]>(specs.Count);
            foreach (var spec in specs)
            {
                payloads.Add(spec.Method == 8 ? Deflate(spec.Data) : spec.Data);
                crcs.Add(spec.OverrideCrc ? spec.Crc : CrcOf(spec.Data));
                names.Add(Encoding.UTF8.GetBytes(spec.Name));
            }

            for (var i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                var payload = payloads[i];
                var crc = crcs[i];
                var name = names[i];
                var compressed = (uint)payload.Length;
                var uncompressed = (uint)spec.Data.Length;

                fixture.LocalOffsets.Add(memory.Position);
                writer.Write(LocalSignature);
                writer.Write((ushort)20);
                writer.Write(spec.LocalFlags ?? spec.Flags);
                writer.Write((ushort)(spec.LocalMethod ?? spec.Method));
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write(spec.LocalCrc ?? crc);
                writer.Write(spec.LocalCompressed ?? compressed);
                writer.Write(spec.LocalUncompressed ?? uncompressed);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)spec.Extra.Length);
                writer.Write(name);
                writer.Write(spec.Extra);
                fixture.DataOffsets.Add(memory.Position);
                writer.Write(payload);
            }

            var centralStart = memory.Position;
            for (var i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                var name = names[i];
                writer.Write(CentralSignature);
                writer.Write((ushort)((3 << 8) | 20));
                writer.Write((ushort)20);
                writer.Write(spec.Flags);
                writer.Write((ushort)spec.Method);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write(crcs[i]);
                writer.Write((uint)payloads[i].Length);
                writer.Write((uint)spec.Data.Length);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)spec.Extra.Length);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write(spec.ExternalAttributes);
                writer.Write((uint)fixture.LocalOffsets[i]);
                writer.Write(name);
                writer.Write(spec.Extra);
            }

            var centralSize = memory.Position - centralStart;
            writer.Write(EndSignature);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)specs.Count);
            writer.Write((ushort)specs.Count);
            writer.Write((uint)centralSize);
            writer.Write((uint)centralStart);
            writer.Write((ushort)0);
            writer.Flush();
            fixture.Bytes = memory.ToArray();
            return fixture;
        }

        private static byte[] Deflate(byte[] data)
        {
            using var output = new MemoryStream();
            using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(data, 0, data.Length);
            }
            return output.ToArray();
        }
    }

    private static uint CrcOf(byte[] data)
    {
        var table = CrcTable.Value;
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static readonly Lazy<uint[]> CrcTable = new(() =>
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    });
}

'@
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $buildOutput = & $dotnetPath build (Join-Path $tempRoot 'ntl-integrity-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-integrity-test.dll'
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
    $resultLine = $runOutput | Where-Object { $_ -like 'RESULT: *' } | Select-Object -Last 1

    if (-not $resultLine) {
        Write-Output "RESULT: FAIL no-result-line pass=$passCount fail=$failCount"
        exit 1
    }
    Write-Output "EXIT=$runExit PASS=$passCount FAIL=$failCount"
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
