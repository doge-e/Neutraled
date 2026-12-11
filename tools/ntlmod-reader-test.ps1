<#
.SYNOPSIS
    Task139 reader/index tests: read-only NTLMOD container reader and rebuildable resource index.

.DESCRIPTION
    Builds a throwaway net9.0 console project that links the real builder sources
    (JsonText, ProjectFileReader, NtlmodVersion, NtlmodManifest, NtlmodManifestValidation,
    NtlmodContainer, NtlmodResourceIndex), embeds the repository manifest schema, generates
    synthetic ZIP fixtures (including malicious ones) and asserts reader/index behaviour.

    Read-only: the reader never extracts, never writes next to the fixture and never modifies
    the container; the script only writes inside its own temporary directory.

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
if (-not (Test-Path (Join-Path $RepoRoot 'builder\NtlmodContainer.cs'))) {
    Write-Output "ERROR: NtlmodContainer.cs not found under $RepoRoot"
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

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntlmod-reader-test-' + [guid]::NewGuid().ToString('N'))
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
    <AssemblyName>ntl-reader-test</AssemblyName>
    <RootNamespace>NtlReaderTest</RootNamespace>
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
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>

'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)

    Set-Content -LiteralPath (Join-Path $tempRoot 'ntl-reader-test.csproj') -Value $csproj -Encoding UTF8
    $program = @'
using System;
using System.Collections.Generic;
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

    private static string Dump(NtlmodContainerResult r)
    {
        var sb = new StringBuilder();
        sb.Append("exit=").Append(r.ExitCode).Append(" opened=").Append(r.Opened);
        foreach (var d in r.Diagnostics)
            sb.Append(" [").Append(d.Code).Append('/').Append(d.Severity).Append(d.Fatal ? "/fatal" : "").Append("] ");
        return sb.ToString();
    }

    private static string DumpManifest(NtlmodManifestReadResult? m)
    {
        if (m is null) return "manifest=null";
        var sb = new StringBuilder();
        sb.Append("mexit=").Append(m.ExitCode);
        foreach (var d in m.Diagnostics)
            sb.Append(" [").Append(d.Code).Append('/').Append(d.Severity).Append(']');
        return sb.ToString();
    }

    private static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-reader-fixtures");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        Console.WriteLine("fixtures-root: " + root);
        Console.WriteLine("reader-version: " + typeof(NtlmodContainerReader).Assembly.GetName().Version);
        ContainerTests(root);
        IndexTests(root);
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ container reader tests

    private static void ContainerTests(string root)
    {
        var dir = Path.Combine(root, "containers");
        Directory.CreateDirectory(dir);

        var valid = WriteContainer(dir, "valid.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/a.png", new byte[] { 1, 2, 3, 4 }),
        });
        var before = Sha256(valid);
        var r = NtlmodContainerReader.Open(valid);
        Check(r.ExitCode == 0, "reader/valid-exit-0", Dump(r));
        Check(r.Opened, "reader/valid-opened", Dump(r));
        Check(r.Entries.Count == 2, "reader/valid-entry-count", "entries=" + r.Entries.Count);
        Check(r.Manifest is not null && r.Manifest.Ok, "reader/valid-manifest-ok", DumpManifest(r.Manifest));
        Check(r.ManifestEntryName == "ntlmod.json", "reader/valid-manifest-name", "name=" + r.ManifestEntryName);
        Check(!r.HasFatal, "reader/valid-no-fatal", Dump(r));
        Check(r.Entries.All(e => e.NormalizedName == e.NormalizedName.ToLowerInvariant()),
            "reader/valid-normalized-lowercase", string.Join(",", r.Entries.Select(e => e.NormalizedName)));
        Check(Sha256(valid) == before, "reader/valid-input-unchanged", "sha changed");
        Check(Directory.GetFiles(dir).Length == 1, "reader/valid-no-files-created", "files=" + Directory.GetFiles(dir).Length);
        Check(r.Entries.Any(e => e.RawName == "ntlmod.json" && e.IsManifest), "reader/valid-manifest-entry-flagged");
        Check(r.Entries.First(e => e.RawName == "assets/a.png").GeneralPurposeFlags == 0,
            "reader/flags-exposed-zero");
        Check(!r.Entries.First(e => e.RawName == "assets/a.png").UsesDataDescriptor,
            "reader/flags-data-descriptor-exposed-false");

        // ReadEntryData: valid read, directory refusal, encrypted refusal, read limit.
        using (var stream = File.OpenRead(valid))
        {
            var asset = r.Entries.First(e => e.RawName == "assets/a.png");
            var bytes = NtlmodContainerReader.ReadEntryData(stream, asset, 1024, out var readError);
            Check(bytes is not null && readError is null, "reader/read-entry-ok", "error=" + readError);
            Check(bytes is not null && bytes.Length == 4 && bytes[0] == 1 && bytes[3] == 4, "reader/read-entry-bytes", "");

            var limited = NtlmodContainerReader.ReadEntryData(stream, asset, 2, out var limitError);
            Check(limited is null && limitError is not null, "reader/read-entry-limit", "error=" + limitError);
        }

        var dirEntryContainer = WriteContainer(dir, "dir-entry.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/", Array.Empty<byte>()),
        });
        using (var stream = File.OpenRead(dirEntryContainer))
        {
            var dr = NtlmodContainerReader.Open(stream, "dir-entry.ntlmod");
            var directory = dr.Entries.First(e => e.Kind == NtlmodContainerEntryKind.Directory);
            var data = NtlmodContainerReader.ReadEntryData(stream, directory, 1024, out var dirError);
            Check(data is null && dirError is not null, "reader/read-directory-refused", "error=" + dirError);
        }

        // Version axis: manifestVersion must be the integer 2.
        var versionString = WriteContainer(dir, "version-string.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":\"2\",\"id\":\"example.test\",\"name\":\"T\",\"version\":\"1.0.0\"}"),
        });
        var vr = NtlmodContainerReader.Open(versionString);
        Check(vr.ExitCode == 3 && vr.HasCode(NtlmodContainerCodes.ManifestVersion), "reader/version-string-rejected", Dump(vr));

        var versionOne = WriteContainer(dir, "version-one.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":1,\"id\":\"example.test\",\"name\":\"T\",\"version\":\"1.0.0\"}"),
        });
        var v1r = NtlmodContainerReader.Open(versionOne);
        Check(v1r.ExitCode == 3 && v1r.HasCode(NtlmodContainerCodes.ManifestVersion), "reader/version-one-rejected", Dump(v1r));

        var versionThree = WriteContainer(dir, "version-three.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":3,\"id\":\"example.test\",\"name\":\"T\",\"version\":\"1.0.0\"}"),
        });
        var v3r = NtlmodContainerReader.Open(versionThree);
        Check(v3r.ExitCode == 3 && v3r.HasCode(NtlmodContainerCodes.ManifestVersion), "reader/version-three-rejected", Dump(v3r));

        // containerVersion is not read, written or validated (D-11): presence is ignored.
        var containerVersionPresent = WriteContainer(dir, "container-version.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":2,\"containerVersion\":99,\"id\":\"example.test\",\"name\":\"T\",\"version\":\"1.0.0\"}"),
        });
        var cvr = NtlmodContainerReader.Open(containerVersionPresent);
        Check(cvr.ExitCode == 0 && cvr.Manifest is not null && cvr.Manifest.Ok,
            "reader/container-version-ignored", Dump(cvr) + " " + DumpManifest(cvr.Manifest));
        Check(!cvr.HasCode(NtlmodContainerCodes.ManifestVersion), "reader/container-version-no-version-diag", Dump(cvr));

        var schemaFail = WriteContainer(dir, "schema-fail.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":2,\"id\":\"Example.Test\",\"name\":\"T\",\"version\":\"1.0.0\"}"),
        });
        var sr = NtlmodContainerReader.Open(schemaFail);
        Check(sr.ExitCode == 3, "reader/schema-fail-exit-3", Dump(sr));
        Check(sr.HasCode(NtlmodContainerCodes.ManifestJson), "reader/schema-fail-code", Dump(sr));
        Check(sr.Manifest is not null && sr.Manifest.ExitCode == 3, "reader/schema-fail-manifest-exit-3", DumpManifest(sr.Manifest));
        Check(sr.Manifest!.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.SchemaViolation),
            "reader/schema-fail-diagnostic", DumpManifest(sr.Manifest));

        var semanticFail = WriteContainer(dir, "semantic-fail.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":2,\"id\":\"example.test\",\"name\":\"T\",\"version\":\"1.0.0\",\"dependencies\":[{\"id\":\"example.test\"}]}"),
        });
        var semr = NtlmodContainerReader.Open(semanticFail);
        Check(semr.ExitCode == 3, "reader/semantic-fail-exit-3", Dump(semr));
        Check(semr.Manifest is not null && semr.Manifest.ExitCode == 2, "reader/semantic-fail-manifest-exit-2", DumpManifest(semr.Manifest));
        Check(semr.Manifest!.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.DependencySelf),
            "reader/semantic-fail-diagnostic", DumpManifest(semr.Manifest));

        var unknownField = WriteContainer(dir, "unknown-field.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":2,\"id\":\"example.test\",\"name\":\"T\",\"version\":\"1.0.0\",\"experimentalFlag\":{\"a\":1}}"),
        });
        var ur = NtlmodContainerReader.Open(unknownField);
        Check(ur.ExitCode == 0, "reader/unknown-field-exit-0", Dump(ur));
        Check(ur.Manifest is not null && ur.Manifest.Ok, "reader/unknown-field-ok", DumpManifest(ur.Manifest));
        Check(ur.Manifest!.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.UnknownField),
            "reader/unknown-field-diagnostic", DumpManifest(ur.Manifest));
        Check(ur.Manifest.Manifest is not null
              && ur.Manifest.Manifest.UnknownFields.ContainsKey("experimentalFlag"), "reader/unknown-field-preserved");

        var missing = WriteContainer(dir, "manifest-missing.ntlmod", new[]
        {
            E("assets/a.png", new byte[] { 1 }),
        });
        var mr = NtlmodContainerReader.Open(missing);
        Check(mr.ExitCode == 3 && mr.HasCode(NtlmodContainerCodes.ManifestMissing), "reader/manifest-missing", Dump(mr));
        Check(mr.Manifest is null, "reader/manifest-missing-no-result");

        var legacy = WriteContainer(dir, "legacy-v1.ntlmod", new[]
        {
            E("mod.json", "{\"id\":\"legacy.test\",\"name\":\"Legacy\"}"),
            E("assets/a.png", new byte[] { 1 }),
        });
        var lr = NtlmodContainerReader.Open(legacy);
        Check(lr.ExitCode == 0, "reader/legacy-exit-0", Dump(lr));
        Check(lr.ManifestIsLegacy, "reader/legacy-flagged", Dump(lr));
        Check(lr.Manifest is null, "reader/legacy-not-v2", DumpManifest(lr.Manifest));
        Check(lr.ManifestEntryName == "mod.json", "reader/legacy-manifest-name", "name=" + lr.ManifestEntryName);

        var duplicateManifest = WriteContainer(dir, "manifest-duplicate.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("ntlmod.json", MinimalManifest("example.second")),
        });
        var dr2 = NtlmodContainerReader.Open(duplicateManifest);
        Check(dr2.ExitCode == 3 && dr2.HasCode(NtlmodContainerCodes.DupPath), "reader/manifest-duplicate-dup", Dump(dr2));
        // Two root manifest candidates are necessarily duplicate paths (or case collisions) and are
        // rejected at L1, so the manifest layer never runs and cannot emit CONT-MANIFEST-DUPLICATE.
        Check(!dr2.HasCode(NtlmodContainerCodes.ManifestDuplicate), "reader/manifest-duplicate-l1-precedence", Dump(dr2));

        var caseVariant = WriteContainer(dir, "manifest-case.ntlmod", new[]
        {
            E("NTLMOD.JSON", MinimalManifest()),
            E("assets/a.png", new byte[] { 1 }),
        });
        var cr = NtlmodContainerReader.Open(caseVariant);
        Check(cr.ExitCode == 0, "reader/manifest-case-exit-0", Dump(cr));
        Check(cr.HasCode(NtlmodContainerCodes.ManifestCase), "reader/manifest-case-warning", Dump(cr));
        Check(cr.Manifest is not null && cr.Manifest.Ok, "reader/manifest-case-manifest-ok", DumpManifest(cr.Manifest));

        var nested = WriteContainer(dir, "manifest-nested.ntlmod", new[]
        {
            E("sub/ntlmod.json", MinimalManifest()),
        });
        var nr = NtlmodContainerReader.Open(nested);
        Check(nr.ExitCode == 3 && nr.HasCode(NtlmodContainerCodes.ManifestNotRoot), "reader/manifest-nested-not-root", Dump(nr));

        var notZip = Path.Combine(dir, "not-zip.ntlmod");
        File.WriteAllText(notZip, "this is not a zip container");
        var nzr = NtlmodContainerReader.Open(notZip);
        Check(nzr.ExitCode == 3 && nzr.HasCode(NtlmodContainerCodes.NotZip), "reader/not-zip", Dump(nzr));

        var truncated = Path.Combine(dir, "truncated.ntlmod");
        var validBytes = File.ReadAllBytes(valid);
        File.WriteAllBytes(truncated, validBytes.Take(validBytes.Length - 10).ToArray());
        var tr = NtlmodContainerReader.Open(truncated);
        Check(tr.ExitCode == 3 && (tr.HasCode(NtlmodContainerCodes.NotZip) || tr.HasCode(NtlmodContainerCodes.Truncated)),
            "reader/truncated", Dump(tr));

        var zip64 = WriteContainer(dir, "zip64.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, zip64Eocd: true);
        var zr = NtlmodContainerReader.Open(zip64);
        Check(zr.ExitCode == 3 && zr.HasCode(NtlmodContainerCodes.Zip64Unsupported), "reader/zip64-rejected", Dump(zr));

        var emptyFile = Path.Combine(dir, "empty.ntlmod");
        File.WriteAllBytes(emptyFile, Array.Empty<byte>());
        var er = NtlmodContainerReader.Open(emptyFile);
        Check(er.ExitCode == 3 && er.HasCode(NtlmodContainerCodes.NotZip), "reader/empty-file", Dump(er));

        var missingFile = NtlmodContainerReader.Open(Path.Combine(dir, "does-not-exist.ntlmod"));
        Check(missingFile.ExitCode == 3 && missingFile.HasCode(NtlmodContainerCodes.NotFile), "reader/missing-file", Dump(missingFile));
        var nullPath = NtlmodContainerReader.Open((string?)null);
        Check(nullPath.ExitCode == 3 && nullPath.HasCode(NtlmodContainerCodes.NotFile), "reader/null-path", Dump(nullPath));

        // Path safety matrix.
        PathCase(dir, "path-traversal.ntlmod", "../evil.txt", NtlmodContainerCodes.NameTraversal);
        PathCase(dir, "path-absolute.ntlmod", "/etc/passwd", NtlmodContainerCodes.NameAbsolute);
        PathCase(dir, "path-unc.ntlmod", "//server/share/x", NtlmodContainerCodes.NameUnc);
        PathCase(dir, "path-drive.ntlmod", "C:/windows/system32/x.dll", NtlmodContainerCodes.NameDrive);
        PathCase(dir, "path-backslash.ntlmod", "dir\\file.txt", NtlmodContainerCodes.NameBackslash);
        PathCase(dir, "path-nul-control.ntlmod", "assets/a\0b", NtlmodContainerCodes.NameControl);
        PathCase(dir, "path-c0-control.ntlmod", "assets/a\u0001b", NtlmodContainerCodes.NameControl);
        PathCase(dir, "path-device-con.ntlmod", "CON", NtlmodContainerCodes.NameDevice);
        PathCase(dir, "path-device-con-ext.ntlmod", "con.txt", NtlmodContainerCodes.NameDevice);
        PathCase(dir, "path-device-com1.ntlmod", "assets/COM1.bin", NtlmodContainerCodes.NameDevice);
        PathCase(dir, "path-device-lpt1.ntlmod", "LPT1/x", NtlmodContainerCodes.NameDevice);
        PathCase(dir, "path-trailing-space.ntlmod", "assets /a.png", NtlmodContainerCodes.NameTrailingSpace);
        PathCase(dir, "path-trailing-dot.ntlmod", "assets./a.png", NtlmodContainerCodes.NameTrailingDot);
        PathCase(dir, "path-empty-segment.ntlmod", "assets//a.png", NtlmodContainerCodes.NameEmptySegment);
        PathCase(dir, "path-dot-segment.ntlmod", "assets/./a.png", NtlmodContainerCodes.NameDotSegment);
        PathCase(dir, "path-too-long.ntlmod", new string('a', 241), NtlmodContainerCodes.NameTooLong);
        PathCase(dir, "path-segments.ntlmod", string.Join("/", Enumerable.Repeat("d", 33)), NtlmodContainerCodes.NameSegments);

        var caseCollision = WriteContainer(dir, "case-collision.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("Assets/A.png", new byte[] { 1 }),
            E("assets/a.png", new byte[] { 2 }),
        });
        var ccr = NtlmodContainerReader.Open(caseCollision);
        Check(ccr.ExitCode == 3 && ccr.HasCode(NtlmodContainerCodes.CaseCollision), "reader/case-collision-detected", Dump(ccr));
        Observe("case-collision-codes: " + string.Join(",", ccr.Diagnostics.Select(d => d.Code).Distinct()));

        var dirNonEmpty = WriteContainer(dir, "dir-nonempty.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/", Data = new byte[] { 1, 2, 3 } },
        });
        var dnr = NtlmodContainerReader.Open(dirNonEmpty);
        Check(dnr.ExitCode == 3 && dnr.HasCode(NtlmodContainerCodes.DirNonEmpty), "reader/dir-nonempty", Dump(dnr));

        var method = WriteContainer(dir, "method.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Method = 12 },
        });
        var mth = NtlmodContainerReader.Open(method);
        Check(mth.ExitCode == 3 && mth.HasCode(NtlmodContainerCodes.EntryMethod), "reader/method-unsupported", Dump(mth));

        var encrypted = WriteContainer(dir, "encrypted.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Flags = 1 },
        });
        var enc = NtlmodContainerReader.Open(encrypted);
        Check(enc.ExitCode == 3 && enc.HasCode(NtlmodContainerCodes.EntryEncrypted), "reader/encrypted", Dump(enc));

        var symlink = WriteContainer(dir, "symlink.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "link", Data = Encoding.UTF8.GetBytes("C:/Windows"), ExternalAttributes = 0xA1FFu << 16 },
        });
        var slr = NtlmodContainerReader.Open(symlink);
        Check(slr.ExitCode == 3 && slr.HasCode(NtlmodContainerCodes.EntrySymlink), "reader/symlink", Dump(slr));

        var sizeMismatch = WriteContainer(dir, "size-mismatch.ntlmod", new[]
        {
            new ZipBuilder.Entry { Name = "ntlmod.json", Data = Encoding.UTF8.GetBytes(MinimalManifest()), UncompressedOverride = 9999 },
        });
        var smr = NtlmodContainerReader.Open(sizeMismatch);
        Check(smr.ExitCode == 3 && smr.HasCode(NtlmodContainerCodes.SizeMismatch), "reader/size-mismatch", Dump(smr));

        var crcMismatch = WriteContainer(dir, "crc-mismatch.ntlmod", new[]
        {
            new ZipBuilder.Entry { Name = "ntlmod.json", Data = Encoding.UTF8.GetBytes(MinimalManifest()), OverrideCrc = true, Crc = 0 },
        });
        var cmr = NtlmodContainerReader.Open(crcMismatch);
        Check(cmr.ExitCode == 3 && cmr.HasCode(NtlmodContainerCodes.CrcMismatch), "reader/crc-mismatch", Dump(cmr));

        var entryLimit = WriteContainer(dir, "entry-size-limit.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/big.bin", new byte[100]),
        });
        var elr = NtlmodContainerReader.Open(entryLimit, new NtlmodContainerLimits { MaxEntryUncompressedBytes = 64 });
        Check(elr.ExitCode == 3 && elr.HasCode(NtlmodContainerCodes.EntrySize), "reader/entry-size-limit", Dump(elr));

        var totalLimit = WriteContainer(dir, "total-size-limit.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/a.bin", new byte[100]),
            E("assets/b.bin", new byte[100]),
            E("assets/c.bin", new byte[100]),
        });
        var tlr = NtlmodContainerReader.Open(totalLimit, new NtlmodContainerLimits { MaxTotalUncompressedBytes = 150 });
        Check(tlr.ExitCode == 3 && tlr.HasCode(NtlmodContainerCodes.TotalSize), "reader/total-size-limit", Dump(tlr));

        var ratio = WriteContainer(dir, "ratio.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/zeros.bin", Data = new byte[200000], Method = 8 },
        });
        var rr = NtlmodContainerReader.Open(ratio);
        Check(rr.ExitCode == 3 && rr.HasCode(NtlmodContainerCodes.Ratio), "reader/ratio-limit", Dump(rr));

        var countLimit = WriteContainer(dir, "entry-count-limit.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/a.bin", new byte[] { 1 }),
            E("assets/b.bin", new byte[] { 1 }),
            E("assets/c.bin", new byte[] { 1 }),
        });
        var clr = NtlmodContainerReader.Open(countLimit, new NtlmodContainerLimits { MaxEntries = 3 });
        Check(clr.ExitCode == 3 && clr.HasCode(NtlmodContainerCodes.EntryCount), "reader/entry-count-limit", Dump(clr));

        var centralCorrupt = WriteContainerBytes(dir, "central-corrupt.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, cdOffsetOverride: 5);
        var cdr = NtlmodContainerReader.Open(centralCorrupt);
        Check(cdr.ExitCode == 3 && (cdr.HasCode(NtlmodContainerCodes.CentralMismatch) || cdr.HasCode(NtlmodContainerCodes.Truncated)),
            "reader/central-corrupt", Dump(cdr));

        var manifestSize = WriteContainer(dir, "manifest-size.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        });
        var msr = NtlmodContainerReader.Open(manifestSize, new NtlmodContainerLimits { MaxManifestBytes = 10 });
        Check(msr.ExitCode == 3 && msr.HasCode(NtlmodContainerCodes.ManifestSize), "reader/manifest-size-limit", Dump(msr));

        var emptyContainer = WriteContainer(dir, "empty-container.ntlmod", Array.Empty<ZipBuilder.Entry>());
        var ecr = NtlmodContainerReader.Open(emptyContainer);
        Check(ecr.ExitCode == 3 && ecr.HasCode(NtlmodContainerCodes.ManifestMissing), "reader/empty-container", Dump(ecr));

        var badUtf8Name = WriteContainer(dir, "bad-utf8-name.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/", NameBytes = new byte[] { 0x61, 0x73, 0x2F, 0xFF, 0x2E, 0x62, 0x69, 0x6E } },
        });
        var bur = NtlmodContainerReader.Open(badUtf8Name);
        Check(bur.ExitCode == 3 && bur.HasCode(NtlmodContainerCodes.NameEncoding), "reader/bad-utf8-name", Dump(bur));

        // ---------------------------------------------------------------- P3-R3 A1: reserved path characters

        // Windows-reserved characters are rejected in any path segment. ':' also covers NTFS alternate
        // data streams ("assets/file.txt:payload"), which must never be accepted as an asset name.
        PathCase(dir, "path-reserved-ads.ntlmod", "assets/file.txt:payload", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-question.ntlmod", "assets/a?.png", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-pipe.ntlmod", "assets/a|b.png", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-lt.ntlmod", "assets/a<b.png", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-gt.ntlmod", "assets/a>b.png", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-quote.ntlmod", "assets/a\"b.png", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-star.ntlmod", "assets/a*b.png", NtlmodContainerCodes.NameReservedChar);
        PathCase(dir, "path-reserved-mid-segment.ntlmod", "assets/sub:stream/x.png", NtlmodContainerCodes.NameReservedChar);

        // ---------------------------------------------------------------- P3-R3 A2: flags and local headers

        // Data descriptors (bit 3) are rejected outright: the reader never parses the trailing descriptor.
        var dataDescriptor = WriteContainer(dir, "flags-data-descriptor.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Flags = 0x0008 },
        });
        var ddr = NtlmodContainerReader.Open(dataDescriptor);
        Check(ddr.ExitCode == 3 && ddr.HasCode(NtlmodContainerCodes.EntryDataDescriptor),
            "reader/flags-data-descriptor", Dump(ddr));

        var strongEncryption = WriteContainer(dir, "flags-strong-encryption.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Flags = 0x0040 },
        });
        var ser = NtlmodContainerReader.Open(strongEncryption);
        Check(ser.ExitCode == 3 && ser.HasCode(NtlmodContainerCodes.EntryStrongEncryption),
            "reader/flags-strong-encryption", Dump(ser));

        var maskedHeader = WriteContainer(dir, "flags-masked-header.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Flags = 0x2000 },
        });
        var mhr = NtlmodContainerReader.Open(maskedHeader);
        Check(mhr.ExitCode == 3 && mhr.HasCode(NtlmodContainerCodes.EntryMaskedHeader),
            "reader/flags-masked-header", Dump(mhr));

        var unknownFlag = WriteContainer(dir, "flags-unknown.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Flags = 0x0010 },
        });
        var ufr = NtlmodContainerReader.Open(unknownFlag);
        Check(ufr.ExitCode == 3 && ufr.HasCode(NtlmodContainerCodes.EntryFlags),
            "reader/flags-unknown", Dump(ufr));

        // UTF-8 name flag (bit 11): a non-ASCII name must set it; marked UTF-8 names are accepted.
        var utf8Missing = WriteContainer(dir, "name-utf8-missing.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/caf\u00E9.png", new byte[] { 1 }),
        });
        var umr = NtlmodContainerReader.Open(utf8Missing);
        Check(umr.ExitCode == 3 && umr.HasCode(NtlmodContainerCodes.NameEncoding),
            "reader/name-utf8-missing-flag", Dump(umr));

        var utf8Marked = WriteContainer(dir, "name-utf8-flagged.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/caf\u00E9.png", Data = new byte[] { 1 }, Flags = 0x0800 },
        });
        var ufm = NtlmodContainerReader.Open(utf8Marked);
        Check(ufm.ExitCode == 0, "reader/name-utf8-flagged", Dump(ufm));

        // Local header cross-check for entries without bit 3: name, flags, method, CRC and sizes.
        var localFlagsMismatch = WriteContainer(dir, "local-header-flags.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalFlags = 0x0800 },
        });
        var lfr = NtlmodContainerReader.Open(localFlagsMismatch);
        Check(lfr.ExitCode == 3 && lfr.HasCode(NtlmodContainerCodes.CentralMismatch),
            "reader/local-header-flags", Dump(lfr));

        var localMethodMismatch = WriteContainer(dir, "local-header-method.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, Method = 8, LocalMethod = 0 },
        });
        var lmr = NtlmodContainerReader.Open(localMethodMismatch);
        Check(lmr.ExitCode == 3 && lmr.HasCode(NtlmodContainerCodes.CentralMismatch),
            "reader/local-header-method", Dump(lmr));

        var localNameMismatch = WriteContainer(dir, "local-header-name.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalNameBytes = Encoding.UTF8.GetBytes("assets/b.bin") },
        });
        var lnr = NtlmodContainerReader.Open(localNameMismatch);
        Check(lnr.ExitCode == 3 && lnr.HasCode(NtlmodContainerCodes.CentralMismatch),
            "reader/local-header-name", Dump(lnr));

        var localCrcMismatch = WriteContainer(dir, "local-header-crc.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalCrc = 0 },
        });
        var lcr = NtlmodContainerReader.Open(localCrcMismatch);
        Check(lcr.ExitCode == 3 && lcr.HasCode(NtlmodContainerCodes.CrcMismatch),
            "reader/local-header-crc", Dump(lcr));

        var localSizeMismatch = WriteContainer(dir, "local-header-size.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalUncompressed = 7 },
        });
        var lsr = NtlmodContainerReader.Open(localSizeMismatch);
        Check(lsr.ExitCode == 3 && lsr.HasCode(NtlmodContainerCodes.SizeMismatch),
            "reader/local-header-size", Dump(lsr));

        // ---------------------------------------------------------------- P3-R3 A3: layout ranges and overlap

        var gap = WriteContainerBytes(dir, "layout-gap.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/a.bin", new byte[] { 1, 2 }),
        }, gapBeforeEocd: 4);
        var gr = NtlmodContainerReader.Open(gap);
        Check(gr.ExitCode == 3 && gr.HasCode(NtlmodContainerCodes.CentralGap),
            "reader/layout-central-gap", Dump(gr));

        var cdSizeOverrun = WriteContainerBytes(dir, "layout-cd-size.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/a.bin", new byte[] { 1, 2 }),
        }, cdSizeExtra: 4);
        var csr = NtlmodContainerReader.Open(cdSizeOverrun);
        Check(csr.ExitCode == 3
              && (csr.HasCode(NtlmodContainerCodes.CentralMismatch) || csr.HasCode(NtlmodContainerCodes.CentralGap)),
            "reader/layout-cd-size-overrun", Dump(csr));

        // Declared compressed length of one entry reaches into the next entry's local header.
        var overlap = WriteContainer(dir, "layout-overlap.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CompressedOverride = 9 },
            E("assets/b.bin", new byte[] { 1, 2 }),
        });
        var ovr = NtlmodContainerReader.Open(overlap);
        Check(ovr.ExitCode == 3 && ovr.HasCode(NtlmodContainerCodes.EntryOverlap),
            "reader/layout-entry-overlap", Dump(ovr));

        // A local-header offset that lands outside the local-entry area (here: far beyond the file).
        var outOfRange = WriteContainer(dir, "layout-range.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalHeaderOffsetOverride = 0x7FFFFFF0 },
        });
        var orr = NtlmodContainerReader.Open(outOfRange);
        Check(orr.ExitCode == 3 && orr.HasCode(NtlmodContainerCodes.EntryRange),
            "reader/layout-local-offset-out-of-range", Dump(orr));

        // ---------------------------------------------------------------- P3-R3 A5: fatal vs manifest priority

        // A structural fatal keeps the entry list for diagnosis but must never resolve a manifest.
        var structuralFatal = WriteContainer(dir, "structural-fatal-manifest.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("../evil.txt", new byte[] { 1 }),
        });
        var sfr = NtlmodContainerReader.Open(structuralFatal);
        Check(sfr.ExitCode == 3 && sfr.HasCode(NtlmodContainerCodes.NameTraversal),
            "reader/structural-fatal-exit-3", Dump(sfr));
        Check(!sfr.Ok, "reader/structural-fatal-not-ok", Dump(sfr));
        Check(sfr.Manifest is null, "reader/structural-fatal-manifest-null", DumpManifest(sfr.Manifest));
        Check(sfr.ManifestEntryName is null, "reader/structural-fatal-manifest-name-null",
            "name=" + sfr.ManifestEntryName);
        Check(sfr.Entries.Count == 2, "reader/structural-fatal-entries-kept", "entries=" + sfr.Entries.Count);

        // Root ntlmod.json and root mod.json: v2 wins with a warning; legacy mode is not entered.
        var manifestPriority = WriteContainer(dir, "manifest-priority.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("mod.json", "{\"id\":\"legacy.test\",\"name\":\"Legacy\"}"),
            E("assets/a.png", new byte[] { 1 }),
        });
        var mpr = NtlmodContainerReader.Open(manifestPriority);
        Check(mpr.ExitCode == 0, "reader/manifest-priority-exit-0", Dump(mpr));
        Check(mpr.HasCode(NtlmodContainerCodes.ManifestPriority), "reader/manifest-priority-warning", Dump(mpr));
        Check(!mpr.HasCode(NtlmodContainerCodes.LegacyModJson), "reader/manifest-priority-not-legacy-mode", Dump(mpr));
        Check(mpr.Manifest is not null && mpr.Manifest.Ok, "reader/manifest-priority-manifest-ok",
            DumpManifest(mpr.Manifest));
        Check(mpr.ManifestEntryName == "ntlmod.json" && !mpr.ManifestIsLegacy,
            "reader/manifest-priority-v2-wins", "name=" + mpr.ManifestEntryName + " legacy=" + mpr.ManifestIsLegacy);

        // ---------------------------------------------------------------- P3-R4 A1: structural ZIP64 detection

        // A classic archive without any ZIP64 marker stays acceptable.
        var classic = WriteContainer(dir, "zip64-absent.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/a.bin", new byte[] { 1, 2 }),
        });
        var classicResult = NtlmodContainerReader.Open(classic);
        Check(classicResult.ExitCode == 0 && !classicResult.HasCode(NtlmodContainerCodes.Zip64Unsupported),
            "reader/zip64-absent-accepted", Dump(classicResult));

        // A real ZIP64 end-of-central-directory record plus a valid locator is rejected as unsupported.
        var realZip64 = WriteContainerBytes(dir, "zip64-real.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, zip64Locator: true);
        var realZip64Result = NtlmodContainerReader.Open(realZip64);
        Check(realZip64Result.ExitCode == 3 && realZip64Result.HasCode(NtlmodContainerCodes.Zip64Unsupported),
            "reader/zip64-real-rejected", Dump(realZip64Result));
        Check(realZip64Result.Manifest is null, "reader/zip64-real-manifest-null", DumpManifest(realZip64Result.Manifest));

        // A locator whose stored offset points at something that is not a ZIP64 EOCD is malformed, not classic.
        var badLocatorOffset = WriteContainerBytes(dir, "zip64-locator-offset.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, zip64Locator: true, zip64LocatorTargetOverride: 0);
        var badLocatorOffsetResult = NtlmodContainerReader.Open(badLocatorOffset);
        Check(badLocatorOffsetResult.ExitCode == 3 && badLocatorOffsetResult.HasCode(NtlmodContainerCodes.Zip64Structure),
            "reader/zip64-locator-offset-bad", Dump(badLocatorOffsetResult));

        // A ZIP64 EOCD record that declares an impossible record size is malformed too.
        var badRecordSize = WriteContainerBytes(dir, "zip64-record-size.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, zip64Locator: true, zip64RecordSizeOverride: 20);
        var badRecordSizeResult = NtlmodContainerReader.Open(badRecordSize);
        Check(badRecordSizeResult.ExitCode == 3 && badRecordSizeResult.HasCode(NtlmodContainerCodes.Zip64Structure),
            "reader/zip64-record-size-bad", Dump(badRecordSizeResult));

        // The ZIP64 EOCD signature inside the archive comment is not evidence of a ZIP64 archive.
        var signatureInComment = WriteContainerBytes(dir, "zip64-comment.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, comment: new byte[] { 0x50, 0x4B, 0x06, 0x06, 0x2C, 0x00, 0x00, 0x00, 0x2D, 0x00 });
        var signatureInCommentResult = NtlmodContainerReader.Open(signatureInComment);
        Check(signatureInCommentResult.ExitCode == 0, "reader/zip64-comment-signature-ignored",
            Dump(signatureInCommentResult));

        // The same signature inside a payload is not evidence either.
        var signatureInPayload = WriteContainer(dir, "zip64-payload.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E("assets/bytes.bin", new byte[] { 0x50, 0x4B, 0x06, 0x06, 0x2C, 0x00, 0x00, 0x00 }),
        });
        var signatureInPayloadResult = NtlmodContainerReader.Open(signatureInPayload);
        Check(signatureInPayloadResult.ExitCode == 0, "reader/zip64-payload-signature-ignored",
            Dump(signatureInPayloadResult));

        // A ZIP64 extra field in the central directory is rejected; the local header disagrees as well.
        var cdZip64Extra = WriteContainer(dir, "zip64-cd-extra.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CentralExtra = Zip64Extra(16) },
        });
        var cdZip64ExtraResult = NtlmodContainerReader.Open(cdZip64Extra);
        Check(cdZip64ExtraResult.ExitCode == 3 && cdZip64ExtraResult.HasCode(NtlmodContainerCodes.Zip64Unsupported),
            "reader/zip64-cd-extra-rejected", Dump(cdZip64ExtraResult));
        Check(cdZip64ExtraResult.HasCode(NtlmodContainerCodes.Zip64ExtraMismatch),
            "reader/zip64-cd-extra-mismatch", Dump(cdZip64ExtraResult));

        // A ZIP64 extra field in the local header only: rejected and reported as a mismatch.
        var localZip64Extra = WriteContainer(dir, "zip64-local-extra.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalExtra = Zip64Extra(16) },
        });
        var localZip64ExtraResult = NtlmodContainerReader.Open(localZip64Extra);
        Check(localZip64ExtraResult.ExitCode == 3 && localZip64ExtraResult.HasCode(NtlmodContainerCodes.Zip64Unsupported),
            "reader/zip64-local-extra-rejected", Dump(localZip64ExtraResult));
        Check(localZip64ExtraResult.HasCode(NtlmodContainerCodes.Zip64ExtraMismatch),
            "reader/zip64-local-extra-mismatch", Dump(localZip64ExtraResult));

        // Malformed extra-field blocks are rejected on either side, not silently ignored.
        var extraHeaderTruncated = WriteContainer(dir, "extra-header-truncated.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CentralExtra = new byte[] { 0x01, 0x00 } },
        });
        Check(NtlmodContainerReader.Open(extraHeaderTruncated).HasCode(NtlmodContainerCodes.ExtraField),
            "reader/extra-cd-header-truncated");

        var extraSizeOverrun = WriteContainer(dir, "extra-size-overrun.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CentralExtra = new byte[] { 0x01, 0x00, 0x60, 0x00 } },
        });
        Check(NtlmodContainerReader.Open(extraSizeOverrun).HasCode(NtlmodContainerCodes.ExtraField),
            "reader/extra-cd-size-overrun");

        var extraShortZip64 = WriteContainer(dir, "extra-short-zip64.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CentralExtra = Zip64Extra(4) },
        });
        Check(NtlmodContainerReader.Open(extraShortZip64).HasCode(NtlmodContainerCodes.ExtraField),
            "reader/extra-cd-zip64-too-short");

        var localExtraTruncated = WriteContainer(dir, "extra-local-truncated.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, LocalExtra = new byte[] { 0x01, 0x00 } },
        });
        Check(NtlmodContainerReader.Open(localExtraTruncated).HasCode(NtlmodContainerCodes.ExtraField),
            "reader/extra-local-header-truncated");

        // A complete unknown extra field is ignored; it never widens what the reader accepts.
        var unknownExtra = WriteContainer(dir, "extra-unknown.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CentralExtra = new byte[] { 0x55, 0x54, 0x04, 0x00, 0x01, 0x02, 0x03, 0x04 } },
        });
        var unknownExtraResult = NtlmodContainerReader.Open(unknownExtra);
        Check(unknownExtraResult.ExitCode == 0, "reader/extra-unknown-ignored", Dump(unknownExtraResult));

        // ---------------------------------------------------------------- P3-R4 A3: single-volume disk numbers

        // A central-directory entry that claims to start on another disk is fatal even though the EOCD still
        // says "single volume": the container must not stay usable and the manifest must not resolve.
        var entryDisk = WriteContainer(dir, "disk-entry.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
            new ZipBuilder.Entry { Name = "assets/a.bin", Data = new byte[] { 1 }, CentralDiskNumberStart = 1 },
        });
        var entryDiskResult = NtlmodContainerReader.Open(entryDisk);
        Check(entryDiskResult.ExitCode == 3 && entryDiskResult.HasCode(NtlmodContainerCodes.EntryDisk),
            "reader/entry-disk-number-rejected", Dump(entryDiskResult));
        Check(entryDiskResult.Manifest is null, "reader/entry-disk-manifest-null", DumpManifest(entryDiskResult.Manifest));
        Check(!NtlmodResourceIndex.Build(entryDiskResult).IsUsable, "reader/entry-disk-index-not-usable");

        var eocdDisk = WriteContainerBytes(dir, "disk-eocd.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, eocdDiskNumber: 1);
        Check(NtlmodContainerReader.Open(eocdDisk).HasCode(NtlmodContainerCodes.CentralMismatch),
            "reader/eocd-disk-number-rejected");

        var eocdCdStartDisk = WriteContainerBytes(dir, "disk-cd-start.ntlmod", new[]
        {
            E("ntlmod.json", MinimalManifest()),
        }, eocdCdStartDisk: 1);
        Check(NtlmodContainerReader.Open(eocdCdStartDisk).HasCode(NtlmodContainerCodes.CentralMismatch),
            "reader/eocd-cd-start-disk-rejected");
    }

    private static void PathCase(string dir, string fileName, string entryName, string expectedCode)
    {
        var path = WriteContainer(dir, fileName, new[]
        {
            E("ntlmod.json", MinimalManifest()),
            E(entryName, new byte[] { 1 }),
        });
        var r = NtlmodContainerReader.Open(path);
        Check(r.ExitCode == 3 && r.HasCode(expectedCode), "reader/" + Path.GetFileNameWithoutExtension(fileName), Dump(r));
    }

    // ------------------------------------------------------------------ resource index tests

    private static void IndexTests(string root)
    {
        var dir = Path.Combine(root, "index");
        Directory.CreateDirectory(dir);

        var manifest = "{\"manifestVersion\":2,\"id\":\"example.index\",\"name\":\"Index\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/a.png\",\"kind\":\"image\"},{\"path\":\"assets/missing.png\",\"kind\":\"image\"}]}";
        var valid = WriteContainer(dir, "index-valid.ntlmod", new[]
        {
            E("ntlmod.json", manifest),
            E("assets/a.png", new byte[] { 1, 2, 3 }),
            E("assets/extra.bin", new byte[] { 9 }),
            E("assets/", Array.Empty<byte>()),
        });
        var container = NtlmodContainerReader.Open(valid);
        var index = NtlmodResourceIndex.Build(container);
        Check(index.IsUsable, "index/valid-usable", "exit=" + container.ExitCode);
        Check(index.Records.Count == 4, "index/valid-record-count", "count=" + index.Records.Count);
        Check(index.FileCount == 3 && index.DirectoryCount == 1, "index/valid-kind-counts",
            "files=" + index.FileCount + " dirs=" + index.DirectoryCount);
        Check(index.DeclaredCount == 1, "index/valid-declared-count", "declared=" + index.DeclaredCount);
        Check(index.Diagnostics.Any(d => d.Code == NtlmodIndexCodes.DeclaredMissing), "index/declared-missing",
            string.Join(",", index.Diagnostics.Select(d => d.Code)));
        Check(index.Records.Any(r => r.RawPath == "assets/extra.bin" && r.DiagnosticCodes.Contains(NtlmodIndexCodes.Undeclared)),
            "index/undeclared");
        Check(index.Records.All(r => r.Status != NtlmodResourceStatus.Rejected), "index/valid-no-rejected");
        Check(index.Records.First(r => r.IsManifest).ContentVerified, "index/manifest-content-verified");
        Check(index.Records.Where(r => !r.IsManifest).All(r => !r.ContentVerified), "index/non-manifest-unverified");
        Check(index.Records.Single(r => r.Kind == NtlmodContainerEntryKind.Directory).ContentVerified == false,
            "index/directory-unverified");

        var paths = index.Records.Select(r => r.NormalizedPath).ToList();
        var sorted = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
        Check(paths.SequenceEqual(sorted), "index/sorted", string.Join("|", paths));

        // Determinism across archive entry order.
        var reversed = WriteContainer(dir, "index-reversed.ntlmod", new[]
        {
            E("assets/extra.bin", new byte[] { 9 }),
            E("assets/a.png", new byte[] { 1, 2, 3 }),
            E("ntlmod.json", manifest),
            E("assets/", Array.Empty<byte>()),
        });
        var other = NtlmodResourceIndex.Build(NtlmodContainerReader.Open(reversed));
        Check(index.Records.Count == other.Records.Count, "index/order-independent-count");
        Check(index.Records.Select(RecordKey).SequenceEqual(other.Records.Select(RecordKey)),
            "index/order-independent-records",
            string.Join("|", index.Records.Select(RecordKey)) + " vs " + string.Join("|", other.Records.Select(RecordKey)));
        var textA = StripContainerLine(index.ToText());
        var textB = StripContainerLine(other.ToText());
        Check(textA == textB, "index/order-independent-text", "text differs");

        // Declared entry with a different case is still linked but flagged.
        var caseManifest = "{\"manifestVersion\":2,\"id\":\"example.case\",\"name\":\"Case\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"Assets/A.png\",\"kind\":\"image\"}]}";
        var caseContainer = WriteContainer(dir, "index-case.ntlmod", new[]
        {
            E("ntlmod.json", caseManifest),
            E("assets/a.png", new byte[] { 1 }),
        });
        var caseIndex = NtlmodResourceIndex.Build(NtlmodContainerReader.Open(caseContainer));
        var caseRecord = caseIndex.Records.Single(r => r.RawPath == "assets/a.png");
        Check(caseRecord.DeclaredByManifest, "index/case-declared");
        Check(caseRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.DeclaredCase), "index/case-flagged",
            string.Join(",", caseRecord.DiagnosticCodes));

        // A broken container still yields entry metadata but is never usable.
        var broken = WriteContainer(dir, "index-broken.ntlmod", new[]
        {
            E("ntlmod.json", "{\"manifestVersion\":2,\"id\":\"Example.Bad\",\"name\":\"T\",\"version\":\"1.0.0\"}"),
            E("assets/a.png", new byte[] { 1 }),
        });
        var brokenContainer = NtlmodContainerReader.Open(broken);
        var brokenIndex = NtlmodResourceIndex.Build(brokenContainer);
        Check(!brokenIndex.IsUsable, "index/broken-not-usable", "exit=" + brokenContainer.ExitCode);
        Check(brokenIndex.Records.Count == 2, "index/broken-records-present", "count=" + brokenIndex.Records.Count);
        Check(brokenIndex.Records.All(r => !r.ContentVerified), "index/broken-unverified");
        Check(brokenIndex.Records.All(r => r.Status == NtlmodResourceStatus.Unverified),
            "index/broken-records-unverified", string.Join(",", brokenIndex.Records.Select(r => r.Status)));
        // Container-level errors stay visible through the index instead of being dropped.
        Check(brokenIndex.Diagnostics.Any(d => d.Code == NtlmodContainerCodes.ManifestJson),
            "index/broken-container-diagnostic-visible",
            string.Join(",", brokenIndex.Diagnostics.Select(d => d.Code)));

        // Entry-level fatal (local header mismatch) must reach the record, not just the container.
        var localHeader = WriteContainer(dir, "index-local-header.ntlmod", new[]
        {
            E("ntlmod.json", manifest),
            new ZipBuilder.Entry { Name = "assets/a.png", Data = new byte[] { 1, 2, 3 }, LocalCrc = 0 },
        });
        var localHeaderContainer = NtlmodContainerReader.Open(localHeader);
        var localHeaderIndex = NtlmodResourceIndex.Build(localHeaderContainer);
        var localHeaderRecord = localHeaderIndex.Records.Single(r => r.RawPath == "assets/a.png");
        Check(localHeaderRecord.Status == NtlmodResourceStatus.Rejected, "index/entry-fatal-rejected",
            "status=" + localHeaderRecord.Status);
        Check(localHeaderRecord.DiagnosticCodes.Contains(NtlmodContainerCodes.CrcMismatch),
            "index/entry-fatal-code", string.Join(",", localHeaderRecord.DiagnosticCodes));
        Check(!localHeaderIndex.IsUsable, "index/entry-fatal-not-usable", "exit=" + localHeaderContainer.ExitCode);
        Check(!localHeaderIndex.Records.Any(r => r.Status == NtlmodResourceStatus.Ok),
            "index/entry-fatal-no-ok-records", string.Join(",", localHeaderIndex.Records.Select(r => r.Status)));
        Check(localHeaderIndex.Diagnostics.All(d => d.Code != NtlmodContainerCodes.CrcMismatch),
            "index/entry-diagnostic-not-duplicated",
            string.Join(",", localHeaderIndex.Diagnostics.Select(d => d.Code)));

        var nullIndex = NtlmodResourceIndex.Build(null);
        Check(!nullIndex.IsUsable && nullIndex.Diagnostics.Count == 1, "index/null-result-rejected");

        Check(!index.ToText().Contains(":\\\\", StringComparison.Ordinal) && index.ToText().Contains("index-valid.ntlmod"),
            "index/text-uses-basename");
        // ---------------------------------------------------------------- P3-R4 A4: declared directories

        // A declaration that matches only a directory is a missing resource. It must never be reported as
        // a case-only match and must never satisfy a file declaration.
        var dirManifest = "{\"manifestVersion\":2,\"id\":\"example.dir\",\"name\":\"Dir\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/a.png\",\"kind\":\"image\"}]}";
        var dirOnly = WriteContainer(dir, "index-declared-dir.ntlmod", new[]
        {
            E("ntlmod.json", dirManifest),
            E("assets/a.png/", Array.Empty<byte>()),
        });
        var dirOnlyContainer = NtlmodContainerReader.Open(dirOnly);
        var dirOnlyIndex = NtlmodResourceIndex.Build(dirOnlyContainer);
        var dirOnlyRecord = dirOnlyIndex.Records.Single(r => r.RawPath == "assets/a.png/");
        Check(dirOnlyIndex.IsUsable, "index/declared-dir-usable", "exit=" + dirOnlyContainer.ExitCode);
        Check(dirOnlyRecord.Kind == NtlmodContainerEntryKind.Directory, "index/declared-dir-kind");
        Check(dirOnlyRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.DeclaredDirectory),
            "index/declared-dir-code", string.Join(",", dirOnlyRecord.DiagnosticCodes));
        Check(!dirOnlyRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.DeclaredCase),
            "index/declared-dir-not-case", string.Join(",", dirOnlyRecord.DiagnosticCodes));
        Check(!dirOnlyRecord.DeclaredByManifest, "index/declared-dir-not-declared");
        Check(dirOnlyIndex.Diagnostics.Any(d => d.Code == NtlmodIndexCodes.DeclaredMissing),
            "index/declared-dir-missing", string.Join(",", dirOnlyIndex.Diagnostics.Select(d => d.Code)));

        // A different case does not turn the directory into a case-only file match either.
        var dirCaseManifest = "{\"manifestVersion\":2,\"id\":\"example.dircase\",\"name\":\"DirCase\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"Assets/A.PNG\",\"kind\":\"image\"}]}";
        var dirCase = WriteContainer(dir, "index-declared-dir-case.ntlmod", new[]
        {
            E("ntlmod.json", dirCaseManifest),
            E("assets/a.png/", Array.Empty<byte>()),
        });
        var dirCaseIndex = NtlmodResourceIndex.Build(NtlmodContainerReader.Open(dirCase));
        var dirCaseRecord = dirCaseIndex.Records.Single(r => r.RawPath == "assets/a.png/");
        Check(dirCaseRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.DeclaredDirectory),
            "index/declared-dir-case-code", string.Join(",", dirCaseRecord.DiagnosticCodes));
        Check(!dirCaseRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.DeclaredCase),
            "index/declared-dir-case-not-case", string.Join(",", dirCaseRecord.DiagnosticCodes));

        // A trailing separator on the container entry does not make the directory a declared file, and the
        // directory is never reported as undeclared.
        var trailingManifest = "{\"manifestVersion\":2,\"id\":\"example.trailing\",\"name\":\"Trailing\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/dir\",\"kind\":\"image\"}]}";
        var trailing = WriteContainer(dir, "index-declared-trailing.ntlmod", new[]
        {
            E("ntlmod.json", trailingManifest),
            E("assets/dir/", Array.Empty<byte>()),
        });
        var trailingIndex = NtlmodResourceIndex.Build(NtlmodContainerReader.Open(trailing));
        var trailingRecord = trailingIndex.Records.Single(r => r.RawPath == "assets/dir/");
        Check(trailingRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.DeclaredDirectory),
            "index/declared-trailing-dir", string.Join(",", trailingRecord.DiagnosticCodes));
        Check(!trailingRecord.DiagnosticCodes.Contains(NtlmodIndexCodes.Undeclared),
            "index/declared-trailing-not-undeclared", string.Join(",", trailingRecord.DiagnosticCodes));
        Check(trailingIndex.Diagnostics.Any(d => d.Code == NtlmodIndexCodes.DeclaredMissing),
            "index/declared-trailing-missing", string.Join(",", trailingIndex.Diagnostics.Select(d => d.Code)));

        // A file and a directory that normalize to the same path must stay distinguishable; a declaration is
        // only ever satisfied by a file record.
        var clashManifest = "{\"manifestVersion\":2,\"id\":\"example.clash\",\"name\":\"Clash\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/z.png\",\"kind\":\"image\"}]}";
        var clash = WriteContainer(dir, "index-path-clash.ntlmod", new[]
        {
            E("ntlmod.json", clashManifest),
            E("assets/z.png", new byte[] { 1 }),
            E("assets/z.png/", Array.Empty<byte>()),
        });
        var clashContainer = NtlmodContainerReader.Open(clash);
        var clashIndex = NtlmodResourceIndex.Build(clashContainer);
        Check(clashContainer.HasCode(NtlmodContainerCodes.DupPath) || clashContainer.HasCode(NtlmodContainerCodes.CaseCollision),
            "index/path-clash-container-rejected", Dump(clashContainer));
        Check(!clashIndex.IsUsable, "index/path-clash-not-usable");
        Check(clashIndex.Records.Where(r => r.DeclaredByManifest).All(r => r.Kind == NtlmodContainerEntryKind.File),
            "index/path-clash-declared-only-files");

    }

    private static string RecordKey(NtlmodResourceRecord r) =>
        r.NormalizedPath + "|" + r.Kind + "|" + r.CompressedLength + "|" + r.UncompressedLength + "|" + r.Crc32.ToString("X8")
        + "|" + r.CompressionMethod + "|" + r.DeclaredByManifest + "|" + r.ContentVerified + "|" + r.Status;

    private static string StripContainerLine(string text)
    {
        var lines = text.Split('\n');
        return string.Join("\n", lines.Where(l => !l.StartsWith("container: ", StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------ fixture helpers

    private static string MinimalManifest(string id = "example.test") =>
        "{\"manifestVersion\":2,\"id\":\"" + id + "\",\"name\":\"Test Mod\",\"version\":\"1.0.0\"}";

    private static byte[] Zip64Extra(int dataSize)
    {
        var extra = new byte[4 + dataSize];
        extra[0] = 0x01;
        extra[1] = 0x00;
        extra[2] = (byte)(dataSize & 0xFF);
        extra[3] = (byte)(dataSize >> 8);
        return extra;
    }

    private static ZipBuilder.Entry E(string name, string text) =>
        new() { Name = name, Data = Encoding.UTF8.GetBytes(text) };

    private static ZipBuilder.Entry E(string name, byte[] data) =>
        new() { Name = name, Data = data };

    private static string WriteContainer(string dir, string fileName, IReadOnlyList<ZipBuilder.Entry> entries, bool zip64Eocd = false) =>
        WriteContainerBytes(dir, fileName, entries, zip64Eocd: zip64Eocd);

    private static string WriteContainerBytes(string dir, string fileName, IReadOnlyList<ZipBuilder.Entry> entries,
        bool zip64Eocd = false, long? cdOffsetOverride = null, int gapBeforeEocd = 0, long? cdSizeExtra = null,
        ushort eocdDiskNumber = 0, ushort eocdCdStartDisk = 0, byte[]? comment = null, bool zip64Locator = false,
        long? zip64LocatorTargetOverride = null, long? zip64RecordSizeOverride = null)
    {
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, ZipBuilder.Build(entries, zip64Eocd, cdOffsetOverride, gapBeforeEocd, cdSizeExtra,
            eocdDiskNumber, eocdCdStartDisk, comment, zip64Locator, zip64LocatorTargetOverride, zip64RecordSizeOverride));
        return path;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

internal sealed class ZipBuilder
{
    public sealed class Entry
    {
        public string Name = "";
        public byte[]? NameBytes;
        public byte[] Data = Array.Empty<byte>();
        public ushort Method;
        public ushort Flags;
        public bool OverrideCrc;
        public uint Crc;
        public long? CompressedOverride;
        public long? UncompressedOverride;
        public uint ExternalAttributes;
        public byte[] Extra = Array.Empty<byte>();

        // Per-header extra-field overrides: the central directory and the local header each carry their
        // own block, so a fixture can make the two sides disagree (P3-R4 A2).
        public byte[]? LocalExtra;
        public byte[]? CentralExtra;

        // Central-directory disk-number-start override (P3-R4 A3).
        public ushort? CentralDiskNumberStart;

        // Local-header overrides: the central directory keeps the canonical values while the local
        // header can be made inconsistent on purpose (P3-R3 A2 corruption fixtures).
        public ushort? LocalFlags;
        public ushort? LocalMethod;
        public uint? LocalCrc;
        public long? LocalCompressed;
        public long? LocalUncompressed;
        public byte[]? LocalNameBytes;

        // Central-directory local-header offset override (P3-R3 A3 out-of-range fixtures).
        public long? LocalHeaderOffsetOverride;
    }

    private static readonly uint[] Table = CreateTable();

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    public static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    public static byte[] Build(IReadOnlyList<Entry> entries, bool zip64Eocd = false, long? cdOffsetOverride = null,
        int gapBeforeEocd = 0, long? cdSizeExtra = null, ushort eocdDiskNumber = 0, ushort eocdCdStartDisk = 0,
        byte[]? comment = null, bool zip64Locator = false, long? zip64LocatorTargetOverride = null,
        long? zip64RecordSizeOverride = null)
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true);
        var offsets = new List<long>(entries.Count);
        foreach (var entry in entries)
        {
            var payload = entry.Method == 8 ? Deflate(entry.Data) : entry.Data;
            var crc = entry.OverrideCrc ? entry.Crc : Crc(entry.Data);
            var compressed = entry.CompressedOverride ?? payload.Length;
            var uncompressed = entry.UncompressedOverride ?? entry.Data.Length;
            var nameBytes = entry.LocalNameBytes ?? entry.NameBytes ?? Encoding.UTF8.GetBytes(entry.Name);
            var localFlags = entry.LocalFlags ?? entry.Flags;
            var localMethod = entry.LocalMethod ?? entry.Method;
            var localCrc = entry.LocalCrc ?? crc;
            var localCompressed = entry.LocalCompressed ?? compressed;
            var localUncompressed = entry.LocalUncompressed ?? uncompressed;
            offsets.Add(memory.Position);

            writer.Write(0x04034b50u);
            writer.Write((ushort)20);
            writer.Write(localFlags);
            writer.Write(localMethod);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(localCrc);
            writer.Write((uint)localCompressed);
            writer.Write((uint)localUncompressed);
            var localExtra = entry.LocalExtra ?? entry.Extra;
            writer.Write((ushort)nameBytes.Length);
            writer.Write((ushort)localExtra.Length);
            writer.Write(nameBytes);
            writer.Write(localExtra);
            writer.Write(payload);
        }

        var cdStart = memory.Position;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var payload = entry.Method == 8 ? Deflate(entry.Data) : entry.Data;
            var crc = entry.OverrideCrc ? entry.Crc : Crc(entry.Data);
            var compressed = entry.CompressedOverride ?? payload.Length;
            var uncompressed = entry.UncompressedOverride ?? entry.Data.Length;
            var nameBytes = entry.NameBytes ?? Encoding.UTF8.GetBytes(entry.Name);

            writer.Write(0x02014b50u);
            writer.Write((ushort)((3 << 8) | 20));
            writer.Write((ushort)20);
            writer.Write(entry.Flags);
            writer.Write(entry.Method);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(crc);
            writer.Write((uint)compressed);
            writer.Write((uint)uncompressed);
            var centralExtra = entry.CentralExtra ?? entry.Extra;
            writer.Write((ushort)nameBytes.Length);
            writer.Write((ushort)centralExtra.Length);
            writer.Write((ushort)0);
            writer.Write(entry.CentralDiskNumberStart ?? (ushort)0);
            writer.Write((ushort)0);
            writer.Write(entry.ExternalAttributes);
            writer.Write((uint)(entry.LocalHeaderOffsetOverride ?? offsets[i]));
            writer.Write(nameBytes);
            writer.Write(centralExtra);
        }

        var cdSize = memory.Position - cdStart;
        var cdOffset = cdOffsetOverride ?? cdStart;
        for (var i = 0; i < gapBeforeEocd; i++) writer.Write((byte)0);

        if (zip64Locator)
        {
            // A structurally valid ZIP64 end-of-central-directory record followed by its locator. The
            // classic EOCD after it carries the 0xFFFF sentinel values.
            var zip64Offset = memory.Position;
            writer.Write(0x06064b50u);
            writer.Write(zip64RecordSizeOverride ?? 44L);
            writer.Write((ushort)45);
            writer.Write((ushort)45);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write((ulong)entries.Count);
            writer.Write((ulong)entries.Count);
            writer.Write((ulong)cdSize);
            writer.Write((ulong)cdOffset);
            writer.Write(0x07064b50u);
            writer.Write(0u);
            writer.Write(zip64LocatorTargetOverride ?? zip64Offset);
            writer.Write(1u);
        }

        var count = zip64Eocd || zip64Locator ? (ushort)0xFFFF : (ushort)entries.Count;
        var commentBytes = comment ?? Array.Empty<byte>();
        writer.Write(0x06054b50u);
        writer.Write(eocdDiskNumber);
        writer.Write(eocdCdStartDisk);
        writer.Write(count);
        writer.Write(count);
        writer.Write((uint)(cdSize + (cdSizeExtra ?? 0)));
        writer.Write((uint)cdOffset);
        writer.Write((ushort)commentBytes.Length);
        writer.Write(commentBytes);
        writer.Flush();
        return memory.ToArray();
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(data, 0, data.Length);
        return output.ToArray();
    }
}

'@
    Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $buildOutput = & $dotnetPath build (Join-Path $tempRoot 'ntl-reader-test.csproj') -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
    $buildExit = $LASTEXITCODE
    if ($buildExit -ne 0) {
        Write-Output '--- build output ---'
        $buildOutput | ForEach-Object { Write-Output $_ }
        Write-Output "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\ntl-reader-test.dll'
    if (-not (Test-Path $dll)) {
        Write-Output "ERROR: build output not found at $dll"
        exit 2
    }

    # dotnet writes diagnostics to stderr; keep them as text rather than terminating errors.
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
