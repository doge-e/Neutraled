<#
.SYNOPSIS
    Task142 D1 tests: deterministic NTLMOD v2 packer prototype.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources (JsonText,
    ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation, NtlmodContainer,
    NtlmodArchiveIo, NtlmodPack), embeds the repository manifest schema, and asserts deterministic
    pack behaviour: manifest v2 validation, resource containment, reparse rejection, explicit
    exclusions, fixed timestamp/order, byte-identical repeat output and fail-closed temp cleanup.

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
if (-not (Test-Path (Join-Path $RepoRoot 'builder\NtlmodPack.cs'))) {
    Write-Output "ERROR: NtlmodPack.cs not found under $RepoRoot"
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

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntlmod-pack-test-' + [guid]::NewGuid().ToString('N'))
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
    <AssemblyName>ntl-pack-test</AssemblyName>
    <RootNamespace>NtlPackTest</RootNamespace>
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
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>

'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)

    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-pack-test.csproj') -Value $csproj -Encoding UTF8
    $program = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-pack-fixtures");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        Console.WriteLine("fixtures-root: " + root);
        Run("pack", () => PackTests(root));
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

    // ------------------------------------------------------------------ tests

    private static void PackTests(string root)
    {
        ValidAndDeterministic(root);
        EmptyManifest(root);
        ManifestFailures(root);
        PathArgumentFailures(root);
        ResourceFailures(root);
        ExclusionRules(root);
        LimitFailures(root);
        ReparseFailures(root);
        VerificationCleanup(root);
        var sample = MakeMod(root, "tamper", Manifest("a"), ("a", "byte"));
        var output = Path.Combine(NewCase(root, "out-tamper"), "release.ntlmod");
        string? changed = null;
        NtlmodPack.OnBeforePublish = temporary =>
        {
            changed = temporary;
            File.WriteAllText(temporary, "foreign");
        };
        try
        {
            var rejected = Pack(sample, output);
            Check(!rejected.Ok && !rejected.OutputCreated && !File.Exists(output)
                && rejected.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.PackVerify),
                "pack/tamper-rejected", Dump(rejected));
            Check(changed != null && File.Exists(changed) && File.ReadAllText(changed) == "foreign",
                "pack/tamper-preserved");
        }
        finally { NtlmodPack.OnBeforePublish = null; }
    }

    private static void ValidAndDeterministic(string root)
    {
        var mod = MakeMod(root, "valid",
            Manifest("assets/a.txt", "assets/nested/b.bin", "empty.dat"),
            ("assets/a.txt", "hello ntlmod"),
            ("assets/nested/b.bin", "binary-ish payload"),
            ("empty.dat", ""),
            ("ignored/extra.txt", "must never be packed"));
        var outDir = NewCase(root, "out-valid");
        var output = Path.Combine(outDir, "valid.ntlmod");
        var manifestBefore = Sha256(Path.Combine(mod, "ntlmod.json"));
        var resourceBefore = Sha256(Path.Combine(mod, "assets", "a.txt"));

        var result = Pack(mod, output);
        Check(result.Ok, "pack/valid-ok", Dump(result));
        Check(File.Exists(output), "pack/valid-output-exists");
        Check(result.OutputCreated, "pack/valid-output-created-flag");
        Check(result.EntryNames.Count == 4, "pack/valid-entry-count", "entries=" + result.EntryNames.Count);
        Check(result.EntryNames.SequenceEqual(
                new[] { "assets/a.txt", "assets/nested/b.bin", "empty.dat", "ntlmod.json" },
                StringComparer.Ordinal),
            "pack/valid-sorted-ordinal", string.Join(",", result.EntryNames));
        Check(!string.IsNullOrEmpty(result.Sha256), "pack/valid-sha256-present");
        Check(string.Equals(Sha256(output), result.Sha256, StringComparison.OrdinalIgnoreCase),
            "pack/valid-sha256-matches-file", Sha256(output) + " vs " + result.Sha256);
        Check(result.BytesWritten == new FileInfo(output).Length, "pack/valid-bytes-written");

        var read = NtlmodContainerReader.Open(output);
        Check(read.Opened && read.ExitCode == 0, "pack/valid-reader-ok", DumpContainer(read));
        Check(read.Manifest is not null && read.Manifest.Ok, "pack/valid-reader-manifest-ok");
        Check(read.Entries.Count == 4, "pack/valid-reader-entry-count", "entries=" + read.Entries.Count);
        Check(read.Entries.Select(e => e.RawName).SequenceEqual(result.EntryNames, StringComparer.Ordinal),
            "pack/valid-reader-order-preserved");
        Check(read.Entries.All(e => e.RawName == e.RawName.ToLowerInvariant()), "pack/valid-lowercase-names");
        Check(read.Entries.All(e => e.CompressionMethod == 0 || e.CompressionMethod == 8),
            "pack/valid-method-allowed", string.Join(",", read.Entries.Select(e => e.RawName + ":" + e.CompressionMethod)));
        Check(read.Entries.Where(e => e.UncompressedLength > 0).All(e => e.CompressionMethod == 8),
            "pack/valid-nonempty-deflate-method");
        Check(read.Entries.All(e => !e.IsSymlink && !e.UsesDataDescriptor), "pack/valid-flags-clean");
        Check(!read.Entries.Any(e => e.RawName == "ignored/extra.txt"), "pack/valid-undeclared-not-packed");
        Check(read.Entries.All(e => e.RawName != "ignored/extra.txt" && e.Kind == NtlmodContainerEntryKind.File),
            "pack/valid-no-directory-entries");
        Check(Sha256(Path.Combine(mod, "ntlmod.json")) == manifestBefore, "pack/valid-manifest-unchanged");
        Check(Sha256(Path.Combine(mod, "assets", "a.txt")) == resourceBefore, "pack/valid-resource-unchanged");

        using (var stream = File.OpenRead(output))
        {
            var entry = read.Entries.First(e => e.RawName == "assets/a.txt");
            var bytes = NtlmodContainerReader.ReadEntryData(stream, entry, 1024, out var readError);
            Check(bytes is not null && readError is null, "pack/valid-payload-readable", "error=" + readError);
            Check(bytes is not null && Encoding.UTF8.GetString(bytes) == "hello ntlmod", "pack/valid-payload-content");
        }

        var zipEntries = ReadZip(output);
        Check(zipEntries.Count == 4, "pack/valid-zip-entry-count");
        Check(zipEntries.All(e => e.Time.Year == 1980 && e.Time.Month == 1 && e.Time.Day == 1
            && e.Time.Hour == 0 && e.Time.Minute == 0 && e.Time.Second == 0),
            "pack/valid-fixed-timestamp", string.Join(",", zipEntries.Select(e => e.Time.ToString("O"))));
        var bytesAll = File.ReadAllBytes(output);
        foreach (var name in result.EntryNames)
        {
            var offset = FindLocalHeader(bytesAll, name);
            Check(offset >= 0, "pack/valid-local-header/" + name);
            if (offset >= 0)
            {
                var flags = BitConverter.ToUInt16(bytesAll, offset + 6);
                var method = BitConverter.ToUInt16(bytesAll, offset + 8);
                var extraLength = BitConverter.ToUInt16(bytesAll, offset + 28);
                Check(method == 0 || method == 8, "pack/valid-method-allowed/" + name, "method=" + method);
                Check((flags & 0x0008) == 0, "pack/valid-no-data-descriptor/" + name, "flags=0x" + flags.ToString("X4"));
                Check(extraLength == 0, "pack/valid-no-extra-field/" + name, "extra=" + extraLength);
                Observe("flags/" + name + "=0x" + flags.ToString("X4"));
            }
        }

        var output2 = Path.Combine(outDir, "valid-2.ntlmod");
        var result2 = Pack(mod, output2);
        Check(result2.Ok, "pack/deterministic-second-ok", Dump(result2));
        Check(result.Sha256 == result2.Sha256, "pack/deterministic-sha-equal",
            result.Sha256 + " vs " + result2.Sha256);
        Check(File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(output2)),
            "pack/deterministic-bytes-equal");
        Check(Directory.GetFiles(outDir).Length == 2, "pack/valid-no-temporary-files-left",
            string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName)));
    }

    private static void EmptyManifest(string root)
    {
        var mod = MakeMod(root, "empty-manifest", Manifest());
        var outDir = NewCase(root, "out-empty");
        var output = Path.Combine(outDir, "empty.ntlmod");
        var result = Pack(mod, output);
        Check(result.Ok, "pack/empty-ok", Dump(result));
        Check(result.EntryNames.SequenceEqual(new[] { "ntlmod.json" }, StringComparer.Ordinal),
            "pack/empty-only-manifest", string.Join(",", result.EntryNames));
        var read = NtlmodContainerReader.Open(output);
        Check(read.Opened && read.ExitCode == 0 && read.Manifest is not null && read.Manifest.Ok,
            "pack/empty-reader-ok", DumpContainer(read));
    }

    private static void ManifestFailures(string root)
    {
        var cases = new (string Label, string Json, string ExpectedCode)[]
        {
            ("malformed", "{ not json", NtlmodArchiveCodes.PackManifestInvalid),
            ("no-version", "{\"id\":\"example.test\",\"name\":\"N\",\"version\":\"1.0.0\"}", NtlmodArchiveCodes.PackManifestInvalid),
            ("version-string", "{\"manifestVersion\":\"2\",\"id\":\"example.test\",\"name\":\"N\",\"version\":\"1.0.0\"}", NtlmodArchiveCodes.PackManifestInvalid),
            ("version-one", "{\"manifestVersion\":1,\"id\":\"example.test\",\"name\":\"N\",\"version\":\"1.0.0\"}", NtlmodArchiveCodes.PackManifestInvalid),
            ("missing-name", "{\"manifestVersion\":2,\"id\":\"example.test\",\"version\":\"1.0.0\"}", NtlmodArchiveCodes.PackManifestInvalid),
        };
        foreach (var item in cases)
        {
            var mod = MakeMod(root, "bad-manifest-" + item.Label, item.Json);
            var outDir = NewCase(root, "out-bad-manifest-" + item.Label);
            var output = Path.Combine(outDir, "bad.ntlmod");
            var result = Pack(mod, output);
            CheckPackFailure("pack/manifest-" + item.Label, result, item.ExpectedCode);
            Check(!File.Exists(output), "pack/manifest-" + item.Label + "-no-output");
            Check(Directory.GetFiles(outDir).Length == 0, "pack/manifest-" + item.Label + "-no-temp",
                string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName)));
        }

        var invalidUtf8 = MakeMod(root, "bad-manifest-utf8", Manifest());
        File.WriteAllBytes(Path.Combine(invalidUtf8, "ntlmod.json"), new byte[] { 0xFF, 0xFE, 0x00, 0x41 });
        var utf8OutDir = NewCase(root, "out-bad-manifest-utf8");
        var utf8Result = Pack(invalidUtf8, Path.Combine(utf8OutDir, "bad.ntlmod"));
        CheckPackFailure("pack/manifest-invalid-utf8", utf8Result, NtlmodArchiveCodes.PackManifestInvalid);
        Check(Directory.GetFiles(utf8OutDir).Length == 0, "pack/manifest-invalid-utf8-no-temp");
    }

    private static void PathArgumentFailures(string root)
    {
        var mod = MakeMod(root, "paths", Manifest("a.txt"), ("a.txt", "payload"));
        var outDir = NewCase(root, "out-paths");

        var outsideManifestDir = NewCase(root, "outside-manifest");
        var outsideManifest = Path.Combine(outsideManifestDir, "ntlmod.json");
        File.WriteAllText(outsideManifest, Manifest("a.txt"));
        var outsideResult = NtlmodPack.Pack(mod, outsideManifest, Path.Combine(outDir, "outside.ntlmod"));
        CheckPackFailure("pack/manifest-outside-root", outsideResult, NtlmodArchiveCodes.PackManifestOutside);

        var wrongName = Path.Combine(mod, "other.json");
        File.WriteAllText(wrongName, Manifest("a.txt"));
        var wrongNameResult = NtlmodPack.Pack(mod, wrongName, Path.Combine(outDir, "wrong-name.ntlmod"));
        CheckPackFailure("pack/manifest-root-name", wrongNameResult, NtlmodArchiveCodes.PackManifestName);

        var insideResult = Pack(mod, Path.Combine(mod, "inside.ntlmod"));
        CheckPackFailure("pack/output-inside-root", insideResult, NtlmodArchiveCodes.PackOutputInside);
        Check(!File.Exists(Path.Combine(mod, "inside.ntlmod")), "pack/output-inside-root-no-file");

        var existing = Path.Combine(outDir, "existing.ntlmod");
        File.WriteAllBytes(existing, Encoding.UTF8.GetBytes("SENTINEL"));
        var existingResult = Pack(mod, existing);
        CheckPackFailure("pack/output-exists", existingResult, NtlmodArchiveCodes.PackOutputExists);
        Check(File.ReadAllText(existing) == "SENTINEL", "pack/output-exists-unchanged");
        Check(Directory.GetFiles(outDir).Length == 1, "pack/output-exists-no-temp",
            string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName)));

        var missingDirResult = Pack(mod, Path.Combine(outDir, "does-not-exist", "x.ntlmod"));
        CheckPackFailure("pack/output-dir-missing", missingDirResult, NtlmodArchiveCodes.PackOutputDirectory);

        var missingManifestMod = MakeMod(root, "missing-manifest-mod", Manifest());
        var missingManifestPath = Path.Combine(missingManifestMod, "ntlmod.json");
        File.Delete(missingManifestPath);
        var missingManifestResult = NtlmodPack.Pack(missingManifestMod, missingManifestPath,
            Path.Combine(NewCase(root, "out-missing-manifest"), "x.ntlmod"));
        CheckPackFailure("pack/manifest-missing-file", missingManifestResult, NtlmodArchiveCodes.PackManifestMissing);

        var emptyRootResult = NtlmodPack.Pack(Path.Combine(root, "no-such-root"), Path.Combine(root, "no-such-root", "ntlmod.json"), Path.Combine(outDir, "x.ntlmod"));
        CheckPackFailure("pack/input-root-missing", emptyRootResult, NtlmodArchiveCodes.PackInputRootMissing);
    }

    private static void ResourceFailures(string root)
    {
        var missing = MakeMod(root, "res-missing", Manifest("assets/missing.txt"));
        var missingDir = NewCase(root, "out-res-missing");
        CheckPackFailure("pack/resource-missing", Pack(missing, Path.Combine(missingDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackResourceMissing);

        var directory = MakeMod(root, "res-directory", Manifest("assets"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        var directoryDir = NewCase(root, "out-res-directory");
        CheckPackFailure("pack/resource-directory", Pack(directory, Path.Combine(directoryDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackResourceNotFile);

        var dotted = MakeMod(root, "res-dotdot-name", Manifest("assets/a..b.txt"), ("assets/a..b.txt", "x"));
        var dottedDir = NewCase(root, "out-res-dotdot-name");
        CheckPackFailure("pack/resource-dotdot-substring", Pack(dotted, Path.Combine(dottedDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackResourcePath);

        var traversal = MakeMod(root, "res-traversal", Manifest("../outside.txt"));
        var traversalDir = NewCase(root, "out-res-traversal");
        CheckPackFailure("pack/resource-traversal-rejected", Pack(traversal, Path.Combine(traversalDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackManifestInvalid);

        var absolute = MakeMod(root, "res-absolute", Manifest("C:/Windows/win.ini"));
        var absoluteDir = NewCase(root, "out-res-absolute");
        CheckPackFailure("pack/resource-absolute-rejected", Pack(absolute, Path.Combine(absoluteDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackManifestInvalid);

        var trailing = MakeMod(root, "res-trailing-dot", Manifest("assets/a."));
        var trailingDir = NewCase(root, "out-res-trailing-dot");
        CheckPackFailure("pack/resource-trailing-dot-rejected", Pack(trailing, Path.Combine(trailingDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackManifestInvalid);

        var device = MakeMod(root, "res-device", Manifest("CON.txt"));
        var deviceDir = NewCase(root, "out-res-device");
        CheckPackFailure("pack/resource-device-name-rejected", Pack(device, Path.Combine(deviceDir, "x.ntlmod")),
            NtlmodArchiveCodes.PackManifestInvalid);

        var collision = MakeMod(root, "res-case-collision", Manifest("A.txt", "a.txt"), ("A.txt", "x"));
        var collisionDir = NewCase(root, "out-res-case-collision");
        CheckPackFailure("pack/resource-case-collision-rejected",
            Pack(collision, Path.Combine(collisionDir, "x.ntlmod")), NtlmodArchiveCodes.PackManifestInvalid);
    }

    private static void ExclusionRules(string root)
    {
        var cases = new (string Label, string Path)[]
        {
            ("dot-ntl", ".ntl/config.json"),
            ("reports", "reports/report.txt"),
            ("temp", "cache/run.tmp"),
            ("temp-upper", "cache/RUN.TMP"),
        };
        foreach (var item in cases)
        {
            var mod = MakeMod(root, "excluded-" + item.Label, Manifest(item.Path), (item.Path, "excluded"));
            var outDir = NewCase(root, "out-excluded-" + item.Label);
            var result = Pack(mod, Path.Combine(outDir, "x.ntlmod"));
            CheckPackFailure("pack/excluded-" + item.Label, result, NtlmodArchiveCodes.PackResourceExcluded);
            Check(Directory.GetFiles(outDir).Length == 0, "pack/excluded-" + item.Label + "-no-output");
        }
    }

    private static void LimitFailures(string root)
    {
        var mod = MakeMod(root, "limits", Manifest("big.bin"), ("big.bin", "0123456789"));
        var outDir = NewCase(root, "out-limits");

        var perEntry = Pack(mod, Path.Combine(outDir, "per-entry.ntlmod"),
            new NtlmodContainerLimits { MaxEntryUncompressedBytes = 4 });
        CheckPackFailure("pack/limit-per-entry", perEntry, NtlmodArchiveCodes.PackResourceLimit);

        var entryCount = Pack(mod, Path.Combine(outDir, "entries.ntlmod"),
            new NtlmodContainerLimits { MaxEntries = 1 });
        CheckPackFailure("pack/limit-entry-count", entryCount, NtlmodArchiveCodes.PackLimitEntries);

        var total = Pack(mod, Path.Combine(outDir, "total.ntlmod"),
            new NtlmodContainerLimits { MaxTotalUncompressedBytes = 10 });
        CheckPackFailure("pack/limit-total", total, NtlmodArchiveCodes.PackLimitTotal);

        var manifestLimit = Pack(mod, Path.Combine(outDir, "manifest.ntlmod"),
            new NtlmodContainerLimits { MaxManifestBytes = 8 });
        CheckPackFailure("pack/limit-manifest", manifestLimit, NtlmodArchiveCodes.PackManifestLimit);

        var pathLimit = Pack(mod, Path.Combine(outDir, "path.ntlmod"),
            new NtlmodContainerLimits { MaxEntryPathLength = 5 });
        CheckPackFailure("pack/limit-path-length", pathLimit, NtlmodArchiveCodes.PackResourceLimit);

        Check(Directory.GetFiles(outDir).Length == 0, "pack/limits-no-output-or-temp",
            string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName)));
    }

    private static void ReparseFailures(string root)
    {
        // Junction through a resource path segment: the declared file exists only through an outside link.
        var outside = NewCase(root, "outside-secret");
        var outsideFile = Path.Combine(outside, "secret.txt");
        File.WriteAllText(outsideFile, "outside-content");
        var mod = MakeMod(root, "junction-mod", Manifest("link/secret.txt"));
        var link = Path.Combine(mod, "link");
        var junctionExit = RunCmd("/c mklink /J \"" + link + "\" \"" + outside + "\"", out var junctionOutput);
        Check(junctionExit == 0, "pack/junction-created", "exit=" + junctionExit + " " + junctionOutput);
        if (junctionExit == 0)
        {
            var outDir = NewCase(root, "out-junction");
            var result = Pack(mod, Path.Combine(outDir, "x.ntlmod"));
            CheckPackFailure("pack/resource-junction-reparse", result, NtlmodArchiveCodes.PackResourceReparse);
            Check(File.ReadAllText(outsideFile) == "outside-content", "pack/junction-outside-unchanged");
            Check(Directory.GetFiles(outDir).Length == 0, "pack/junction-no-output-or-temp");
            Directory.Delete(link, recursive: false);
        }

        // Reparse input root.
        var rootTarget = MakeMod(root, "root-target", Manifest());
        var rootLink = Path.Combine(root, "root-link");
        var rootLinkExit = RunCmd("/c mklink /J \"" + rootLink + "\" \"" + rootTarget + "\"", out var rootLinkOutput);
        Check(rootLinkExit == 0, "pack/input-root-junction-created", "exit=" + rootLinkExit + " " + rootLinkOutput);
        if (rootLinkExit == 0)
        {
            var outDir = NewCase(root, "out-root-junction");
            var result = NtlmodPack.Pack(rootLink, Path.Combine(rootLink, "ntlmod.json"),
                Path.Combine(outDir, "x.ntlmod"));
            CheckPackFailure("pack/input-root-reparse", result, NtlmodArchiveCodes.PackInputRootReparse);
            Directory.Delete(rootLink, recursive: false);
        }

        // File symbolic link resource: needs SeCreateSymbolicLinkPrivilege; SKIP with the real error.
        var symlinkTarget = Path.Combine(root, "symlink-target.txt");
        File.WriteAllText(symlinkTarget, "target");
        var symlinkMod = MakeMod(root, "symlink-mod", Manifest("link.txt"));
        var fileLink = Path.Combine(symlinkMod, "link.txt");
        var fileLinkExit = RunCmd("/c mklink \"" + fileLink + "\" \"" + symlinkTarget + "\"", out var fileLinkOutput);
        if (fileLinkExit != 0)
        {
            Skip("pack/resource-file-symlink-reparse", "mklink file failed: " + fileLinkOutput);
        }
        else
        {
            var outDir = NewCase(root, "out-file-symlink");
            var result = Pack(symlinkMod, Path.Combine(outDir, "x.ntlmod"));
            CheckPackFailure("pack/resource-file-symlink-reparse", result, NtlmodArchiveCodes.PackResourceReparse);
            Check(File.ReadAllText(symlinkTarget) == "target", "pack/file-symlink-outside-unchanged");
            File.Delete(fileLink);
        }

        // Manifest itself as a file symlink.
        var manifestTarget = Path.Combine(root, "manifest-target.json");
        File.WriteAllText(manifestTarget, Manifest());
        var manifestMod = NewCase(root, "manifest-symlink-mod");
        var manifestLink = Path.Combine(manifestMod, "ntlmod.json");
        var manifestLinkExit = RunCmd("/c mklink \"" + manifestLink + "\" \"" + manifestTarget + "\"", out var manifestLinkOutput);
        if (manifestLinkExit != 0)
        {
            Skip("pack/manifest-file-symlink-reparse", "mklink file failed: " + manifestLinkOutput);
        }
        else
        {
            var outDir = NewCase(root, "out-manifest-symlink");
            var result = NtlmodPack.Pack(manifestMod, manifestLink, Path.Combine(outDir, "x.ntlmod"));
            CheckPackFailure("pack/manifest-file-symlink-reparse", result, NtlmodArchiveCodes.PackManifestReparse);
            File.Delete(manifestLink);
        }
    }

    private static void VerificationCleanup(string root)
    {
        // A 200 KB run of zeros exceeds the reader's 100:1 compression-ratio limit (entries >= 64 KiB).
        // The packer writes the temporary container, the reopen fails, and the temporary file must be gone.
        var mod = MakeMod(root, "ratio", Manifest("zeros.bin"));
        File.WriteAllBytes(Path.Combine(mod, "zeros.bin"), new byte[200_000]);
        var outDir = NewCase(root, "out-ratio");
        var output = Path.Combine(outDir, "ratio.ntlmod");
        var result = Pack(mod, output);
        Check(result.ExitCode != 0, "pack/verify-ratio-rejected", Dump(result));
        Check(result.Diagnostics.Any(d => d.Code == NtlmodArchiveCodes.PackVerify),
            "pack/verify-ratio-code", Dump(result));
        Check(!File.Exists(output), "pack/verify-ratio-no-output");
        Check(Directory.GetFiles(outDir).Length == 0, "pack/verify-ratio-no-temp",
            string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName)));
    }

    // ------------------------------------------------------------------ helpers

    private sealed class ZipEntryInfo
    {
        public string Name = "";
        public DateTimeOffset Time;
        public long Length;
    }

    private static List<ZipEntryInfo> ReadZip(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Select(entry => new ZipEntryInfo
        {
            Name = entry.FullName,
            Time = entry.LastWriteTime,
            Length = entry.Length,
        }).ToList();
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
            var next = (int)Math.Min((long)bytes.Length, dataOffset + Math.Max(compressed, 0));
            offset = Math.Max(offset + 1, next);
        }
        return -1;
    }

    private static NtlmodPackResult Pack(string modRoot, string output,
        NtlmodContainerLimits? limits = null) =>
        NtlmodPack.Pack(modRoot, Path.Combine(modRoot, "ntlmod.json"), output, limits);

    private static void CheckPackFailure(string label, NtlmodPackResult result, string expectedCode)
    {
        Check(!result.Ok, label + "-failed", Dump(result));
        Check(result.Diagnostics.Any(d => d.Code == expectedCode), label + "-code", Dump(result));
    }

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
        File.WriteAllText(Path.Combine(mod, "ntlmod.json"),
            manifestJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        foreach (var file in files)
            WriteFile(Path.Combine(mod, file.Path.Replace('/', Path.DirectorySeparatorChar)),
                Encoding.UTF8.GetBytes(file.Content));
        return mod;
    }

    private static void WriteFile(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, bytes);
    }

    private static string Manifest(params string[] resources)
    {
        var builder = new StringBuilder();
        builder.Append("{\"manifestVersion\":2,\"id\":\"example.pack\",\"name\":\"Pack Test\",\"version\":\"1.0.0\"");
        if (resources.Length > 0)
        {
            builder.Append(",\"resources\":[");
            for (var i = 0; i < resources.Length; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append("{\"path\":").Append(JsonString(resources[i])).Append(",\"kind\":\"asset\"}");
            }
            builder.Append(']');
        }
        builder.Append('}');
        return builder.ToString();
    }

    private static string JsonString(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            if (c == '"' || c == '\\') builder.Append('\\');
            builder.Append(c);
        }
        builder.Append('"');
        return builder.ToString();
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    private static string Dump(NtlmodPackResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode);
        foreach (var diagnostic in result.Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append("] ").Append(diagnostic.Message);
        return builder.ToString();
    }

    private static string DumpContainer(NtlmodContainerResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode).Append(" opened=").Append(result.Opened);
        foreach (var diagnostic in result.Diagnostics)
            builder.Append(" [").Append(diagnostic.Code).Append('/').Append(diagnostic.Severity).Append(']');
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
    $buildOutput = & $dotnetPath build (Join-Path $tempRoot 'ntl-pack-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-pack-test.dll'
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
