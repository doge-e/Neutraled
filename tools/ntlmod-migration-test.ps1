<#
.SYNOPSIS
  Runtime test matrix for the legacy v1 (root mod.json) -> NTLMOD Manifest v2 migration candidate generator.
.DESCRIPTION
  Builds a temporary console project in %TEMP% that links the real builder sources
  (JsonText.cs, ProjectFileReader.cs, NtlmodVersion.cs, NtlmodManifest.cs,
  NtlmodManifestValidation.cs, NtlmodContainer.cs, NtlmodLegacyMigration.cs), embeds the real
  ntlmod-manifest schema, creates legacy .ntlmod fixtures with System.IO.Compression.ZipArchive and
  runs the migration test matrix. No repository file is written and no candidate is installed.
  Exit codes: 0 = all checks passed, 1 = at least one check failed, 2 = environment/build failure.
.PARAMETER RepoRoot
  Repository root. Defaults to the parent directory of this script.
.PARAMETER Keep
  Keep the temporary work directory and print its path.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

if (-not $RepoRoot) {
    $RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
}
$RepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)

$required = @(
    'builder\NtlmodLegacyMigration.cs',
    'builder\NtlmodManifest.cs',
    'builder\NtlmodManifestValidation.cs',
    'builder\NtlmodVersion.cs',
    'builder\NtlmodContainer.cs',
    'builder\JsonText.cs',
    'builder\ProjectFileReader.cs',
    'docs\contracts\schemas\ntlmod-manifest.schema.json'
)
foreach ($rel in $required) {
    $full = Join-Path $RepoRoot $rel
    if (-not (Test-Path -LiteralPath $full)) {
        Write-Host "missing required file: $rel"
        exit 2
    }
}

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnet = $candidate }
}
if (-not $dotnet) {
    $candidate = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnet = $candidate }
}
if (-not $dotnet) {
    Write-Host 'dotnet was not found (PATH, %USERPROFILE%\.dotnet, %ProgramFiles%\dotnet)'
    exit 2
}

$tempRoot = Join-Path $env:TEMP ('ntlmod-migration-test-' + [guid]::NewGuid().ToString('N'))
$fixturesRoot = Join-Path $tempRoot 'fixtures'
try {
    New-Item -ItemType Directory -Path $fixturesRoot -Force | Out-Null

    $csprojPath = Join-Path $tempRoot 'MigrationTest.csproj'
    $csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <AssemblyName>NtlmodMigrationTest</AssemblyName>
    <RootNamespace>NtlmodMigrationTest</RootNamespace>
    <NoWarn>CS8618;CS8600;CS8602;CS8603;CS8604;CS8601;CS8619;CS8620</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
  </ItemGroup>
  <ItemGroup>
    <Compile Include="__REPO_ROOT__\builder\JsonText.cs" Link="JsonText.cs" />
    <Compile Include="__REPO_ROOT__\builder\ProjectFileReader.cs" Link="ProjectFileReader.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodVersion.cs" Link="NtlmodVersion.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifest.cs" Link="NtlmodManifest.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodManifestValidation.cs" Link="NtlmodManifestValidation.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodContainer.cs" Link="NtlmodContainer.cs" />
    <Compile Include="__REPO_ROOT__\builder\NtlmodLegacyMigration.cs" Link="NtlmodLegacyMigration.cs" />
    <Compile Include="__REPO_ROOT__/builder/NtlmodArchiveIo.cs" />
    <Compile Include="__REPO_ROOT__/builder/WorkspaceCoordination.cs" />
    <Compile Include="__REPO_ROOT__/builder/InstallerPaths.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__REPO_ROOT__\docs\contracts\schemas\ntlmod-manifest.schema.json" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>
'@
    $csproj = $csproj.Replace('__REPO_ROOT__', $RepoRoot)
    Set-Content -LiteralPath $csprojPath -Value $csproj -Encoding UTF8

    $programPath = Join-Path $tempRoot 'Program.cs'
    $program = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Neutraled.Builder;

int checks = 0;
int failures = 0;
string fixturesRoot = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntlmod-migration-fixtures");
Directory.CreateDirectory(fixturesRoot);
Console.WriteLine("fixtures-root: " + fixturesRoot);

void Check(bool ok, string label, string? detail = null)
{
    checks++;
    if (ok)
    {
        Console.WriteLine("PASS " + label);
    }
    else
    {
        failures++;
        Console.WriteLine("FAIL " + label + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
    }
}

void Observe(string label, string? detail = null)
    => Console.WriteLine("OBSERVE " + label + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));

string MakeZip(string name, params (string Entry, byte[] Bytes)[] entries)
{
    string dir = Path.Combine(fixturesRoot, name);
    Directory.CreateDirectory(dir);
    string zipPath = Path.Combine(dir, "fixture.ntlmod");
    using (var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
    using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create))
    {
        foreach (var (entryName, bytes) in entries)
        {
            var zipEntry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var entryStream = zipEntry.Open();
            entryStream.Write(bytes, 0, bytes.Length);
        }
    }
    return zipPath;
}

string MakeZipText(string name, params (string Entry, string Text)[] entries)
    => MakeZip(name, entries.Select(entry => (entry.Entry, Encoding.UTF8.GetBytes(entry.Text))).ToArray());

NtlmodMigrationPlan Migrate(string zipPath)
    => NtlmodLegacyManifestMigrator.FromContainerFile(zipPath);

string ShaFile(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}

string ShaBytes(byte[] bytes)
    => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

bool BytesEqual(byte[]? left, byte[]? right)
    => left is not null && right is not null && left.AsSpan().SequenceEqual(right);

string Codes(NtlmodMigrationPlan plan)
    => string.Join(",", plan.Diagnostics.Select(diagnostic => diagnostic.Code));

string Describe(NtlmodMigrationPlan plan)
    => string.Join(" | ", plan.Diagnostics.Select(diagnostic => diagnostic.Code + "[" + diagnostic.Layer + "]: " + diagnostic.Message));

bool HasSchemaViolation(NtlmodMigrationPlan plan)
    => plan.CandidateValidation is not null
       && plan.CandidateValidation.Diagnostics.Any(diagnostic => diagnostic.Code == "ntlmod-manifest-schema-violation");

bool HasValidationCode(NtlmodMigrationPlan plan, string code)
    => plan.CandidateValidation is not null
       && plan.CandidateValidation.Diagnostics.Any(diagnostic => diagnostic.Code == code);

bool HasDetailCode(NtlmodMigrationPlan plan, string code, string detailCode)
    => plan.Diagnostics.Any(diagnostic => diagnostic.Code == code && diagnostic.DetailCode == detailCode);

bool NoHostPaths(NtlmodMigrationPlan plan)
{
    foreach (var diagnostic in plan.Diagnostics)
    {
        if (diagnostic.Message.Contains(fixturesRoot, StringComparison.OrdinalIgnoreCase))
            return false;
        if (System.Text.RegularExpressions.Regex.IsMatch(diagnostic.Message, @"[A-Za-z]:\\"))
            return false;
    }
    return true;
}

byte[] ReadLegacyWithReader(string zipPath, out NtlmodContainerResult container, out NtlmodContainerEntry manifestEntry)
{
    using var stream = File.OpenRead(zipPath);
    container = NtlmodContainerReader.Open(stream, Path.GetFileName(zipPath));
    manifestEntry = container.Entries.First(entry => entry.Kind == NtlmodContainerEntryKind.File && entry.RawName == "mod.json");
    var bytes = NtlmodContainerReader.ReadEntryData(stream, manifestEntry, container.FileLength, out var readError);
    if (bytes is null)
        throw new InvalidOperationException("legacy mod.json could not be read: " + readError);
    return bytes!;
}

JsonObject? CandidateJson(NtlmodMigrationPlan plan)
{
    if (plan.CandidateText is null)
        return null;
    try
    {
        return JsonNode.Parse(plan.CandidateText) as JsonObject;
    }
    catch (JsonException)
    {
        return null;
    }
}

string writeRoot = Path.Combine(fixturesRoot, "writes");
Directory.CreateDirectory(writeRoot);

// =============================================================================================
// Case 1: minimal legacy manifest with one payload.
// =============================================================================================
string minimalJson = """{"id":"demo.mod","name":"Demo Mod","version":"1.0.0"}""";
string zipMinimal = MakeZipText("minimal", ("mod.json", minimalJson), ("data/payload.txt", "hello"));
string minimalShaBefore = ShaFile(zipMinimal);
NtlmodMigrationPlan minimal = Migrate(zipMinimal);
string minimalShaAfter = ShaFile(zipMinimal);

Check(minimal.Status == NtlmodMigrationStatus.Appliable, "minimal: status is Appliable", Describe(minimal));
Check(minimal.IsAppliable, "minimal: plan is appliable");
Check(minimal.CandidateBytes is not null && minimal.CandidateBytes.Length > 0, "minimal: candidate bytes present");
Check(minimal.CandidateBytes is not null && !(minimal.CandidateBytes.Length >= 3
    && minimal.CandidateBytes[0] == 0xEF && minimal.CandidateBytes[1] == 0xBB && minimal.CandidateBytes[2] == 0xBF),
    "minimal: candidate has no UTF-8 BOM");
Check(minimal.CandidateValidation is not null && minimal.CandidateValidation.Ok && minimal.CandidateValidation.ExitCode == 0,
    "minimal: candidate passes the real reader/schema re-validation",
    minimal.CandidateValidation is null ? "no validation" : string.Join(",", minimal.CandidateValidation.Diagnostics.Select(diagnostic => diagnostic.Code)));
Check(minimal.CandidateValidation?.Manifest?.ManifestVersion == 2, "minimal: candidate manifestVersion is 2");
Check(minimal.Manifest is not null && minimal.Manifest.Id == "demo.mod" && minimal.Manifest.Name == "Demo Mod" && minimal.Manifest.Version == "1.0.0",
    "minimal: id/name/version mapped");
Check(minimal.ResourcePaths.Count == 1 && minimal.ResourcePaths[0] == "data/payload.txt",
    "minimal: payload generated as the only resource", string.Join(",", minimal.ResourcePaths));
Check(minimal.Manifest is not null && minimal.Manifest.Resources.Count == 1 && minimal.Manifest.Resources[0].Path == "data/payload.txt",
    "minimal: model resources match");
Check(minimal.ResourcePaths.All(path => path != "mod.json"), "minimal: the legacy manifest itself is not a resource");
Check(minimal.UnmappedFields.Count == 0, "minimal: no unmapped fields", string.Join(",", minimal.UnmappedFields));
Check(minimal.SourceContainerSha256Before == minimalShaBefore && minimal.SourceContainerSha256After == minimalShaAfter,
    "minimal: plan records the container SHA-256 before and after");
Check(minimal.SourceContainerUnchanged, "minimal: plan reports the source container unchanged");
Check(minimalShaBefore == minimalShaAfter, "minimal: source file SHA-256 is unchanged on disk");
Check(minimal.LegacyManifestSha256 == ShaBytes(Encoding.UTF8.GetBytes(minimalJson)), "minimal: legacy mod.json SHA-256 recorded");
Check(minimal.LegacyManifestEntryName == "mod.json" && minimal.LegacyManifestByteLength == Encoding.UTF8.GetByteCount(minimalJson),
    "minimal: legacy entry name and byte length recorded");
Check(minimal.CandidateByteLength == minimal.CandidateBytes!.Length, "minimal: candidate byte length matches");
Check(minimal.ErrorCount == 0 && minimal.WarningCount == 0, "minimal: no error or warning diagnostics", Codes(minimal));
Check(minimal.HasCode("CONT-LEGACY-MODJSON"), "minimal: container legacy diagnostic is carried", Codes(minimal));
Check(minimal.CandidateText is not null
    && minimal.CandidateText.Contains("\"manifestVersion\": 2", StringComparison.Ordinal)
    && minimal.CandidateText.Contains("\"id\": \"demo.mod\"", StringComparison.Ordinal),
    "minimal: candidate text is the expected v2 document");
Check(minimal.CandidateText is not null && !minimal.CandidateText.Contains(fixturesRoot, StringComparison.OrdinalIgnoreCase),
    "minimal: candidate text carries no host path");
Check(NoHostPaths(minimal), "minimal: diagnostics carry no host path");

JsonObject? minimalCandidateJson = CandidateJson(minimal);
Check(minimalCandidateJson is not null
    && minimalCandidateJson["manifestVersion"] is JsonValue manifestVersionValue
    && manifestVersionValue.GetValue<int>() == 2,
    "minimal: candidate JSON parses with manifestVersion 2");
Check(minimalCandidateJson?["resources"] is JsonArray minimalResourceArray
    && minimalResourceArray.Count == 1
    && minimalResourceArray[0] is JsonObject minimalResourceObject
    && minimalResourceObject["path"] is JsonValue minimalPathValue
    && minimalPathValue.GetValue<string>() == "data/payload.txt",
    "minimal: candidate JSON has exactly the payload resource");

NtlmodMigrationPlan minimalAgain = Migrate(zipMinimal);
Check(BytesEqual(minimal.CandidateBytes, minimalAgain.CandidateBytes), "minimal: same input produces identical candidate bytes");

// =============================================================================================
// Case 2: author, version, dependencies with operators and multi-payload resources.
// =============================================================================================
string metadataJson = """
{
  "id": "meta.mod",
  "name": "Meta Mod",
  "author": "Alice",
  "version": "2.3.4",
  "dependencies": ["alpha.mod", "beta.mod >= 1.0.0", "gamma.mod == 2.0.0"]
}
""";
string zipMetadata = MakeZipText("metadata", ("mod.json", metadataJson), ("a.txt", "A"), ("b.bin", "B"), ("sub/c.txt", "C"));
NtlmodMigrationPlan metadata = Migrate(zipMetadata);

Check(metadata.Status == NtlmodMigrationStatus.Appliable, "metadata: status is Appliable", Describe(metadata));
Check(metadata.Manifest?.Author?.Name == "Alice", "metadata: author string became author.name");
Check(metadata.Manifest?.Version == "2.3.4", "metadata: version mapped verbatim");
Check(metadata.Manifest?.Dependencies.Count == 3, "metadata: three dependency objects");
Check(metadata.DependencyIds.SequenceEqual(new[] { "alpha.mod", "beta.mod", "gamma.mod" }), "metadata: dependency ids split from operators",
    string.Join(",", metadata.DependencyIds));
Check(metadata.Manifest?.Dependencies[0].VersionText is null, "metadata: bare dependency has no version range");
Check(metadata.Manifest?.Dependencies[1].VersionText == ">=1.0.0", "metadata: '>= 1.0.0' became '>=1.0.0'",
    metadata.Manifest?.Dependencies[1].VersionText ?? "null");
Check(metadata.Manifest?.Dependencies[2].VersionText == "2.0.0", "metadata: '== 2.0.0' became '2.0.0'",
    metadata.Manifest?.Dependencies[2].VersionText ?? "null");
Check(metadata.CandidateText is not null
    && metadata.CandidateText.Contains("\"version\": \">=1.0.0\"", StringComparison.Ordinal)
    && metadata.CandidateText.Contains("\"version\": \"2.0.0\"", StringComparison.Ordinal),
    "metadata: candidate writes operator-free ranges");
Check(metadata.CandidateValidation is not null && metadata.CandidateValidation.Ok, "metadata: candidate re-validation passes",
    metadata.CandidateValidation is null ? "no validation" : string.Join(",", metadata.CandidateValidation.Diagnostics.Select(d => d.Code)));
Check(metadata.CandidateValidation?.Manifest?.Dependencies[1].VersionText == ">=1.0.0",
    "metadata: re-read candidate keeps the mapped range");
Check(metadata.ResourcePaths.SequenceEqual(new[] { "a.txt", "b.bin", "sub/c.txt" }),
    "metadata: resources sorted Ordinal", string.Join(",", metadata.ResourcePaths));
Check(metadata.Manifest?.Resources.Count == 3, "metadata: three resources");
Check(metadata.CandidateBytes is not null && !(metadata.CandidateBytes.Length >= 3
    && metadata.CandidateBytes[0] == 0xEF && metadata.CandidateBytes[1] == 0xBB && metadata.CandidateBytes[2] == 0xBF),
    "metadata: candidate has no UTF-8 BOM");
Check(metadata.UnmappedFields.Count == 0, "metadata: no unmapped fields", string.Join(",", metadata.UnmappedFields));

NtlmodMigrationPlan metadataAgain = Migrate(zipMetadata);
Check(BytesEqual(metadata.CandidateBytes, metadataAgain.CandidateBytes), "metadata: same input produces identical candidate bytes");

string metadataTarget = Path.Combine(writeRoot, "ntlmod.json");
NtlmodMigrationWriteResult metadataWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, metadataTarget);
Check(metadataWrite.Ok && metadataWrite.Code is null, "metadata: candidate written to an explicit fresh path",
    (metadataWrite.Code ?? "null") + " " + (metadataWrite.Message ?? ""));
Check(File.Exists(metadataTarget) && File.ReadAllBytes(metadataTarget).AsSpan().SequenceEqual(metadata.CandidateBytes!),
    "metadata: written bytes equal the candidate bytes");
Check(metadataWrite.TargetFileName == "ntlmod.json" && metadataWrite.ByteLength == metadata.CandidateBytes!.Length,
    "metadata: write result reports file name and length");

NtlmodMigrationWriteResult metadataOverwrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, metadataTarget);
Check(!metadataOverwrite.Ok && metadataOverwrite.Code == NtlmodMigrationCodes.OutputExists,
    "metadata: an existing manifest is never overwritten", metadataOverwrite.Code ?? "null");

NtlmodMigrationWriteResult metadataToSource = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, zipMetadata);
Check(!metadataToSource.Ok && metadataToSource.Code == NtlmodMigrationCodes.OutputSameAsSource,
    "metadata: writing over the source container is refused", metadataToSource.Code ?? "null");

NtlmodMigrationWriteResult metadataToDirectory = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, writeRoot);
Check(!metadataToDirectory.Ok && metadataToDirectory.Code == NtlmodMigrationCodes.OutputIsDirectory,
    "metadata: a directory target is refused", metadataToDirectory.Code ?? "null");

string missingParentTarget = Path.Combine(writeRoot, "missing-sub", "ntlmod.json");
NtlmodMigrationWriteResult metadataMissingParent = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, missingParentTarget);
Check(!metadataMissingParent.Ok && metadataMissingParent.Code == NtlmodMigrationCodes.OutputWriteFailed,
    "metadata: missing parent directory is not created", metadataMissingParent.Code ?? "null");
Check(!File.Exists(missingParentTarget) && !Directory.Exists(Path.GetDirectoryName(missingParentTarget)),
    "metadata: failed write left nothing behind");

string tryTarget = Path.Combine(writeRoot, "try-target.json");
bool tryOk = NtlmodLegacyManifestMigrator.TryWriteCandidate(metadata, tryTarget, out var tryError);
Check(tryOk && tryError is null && File.Exists(tryTarget), "metadata: TryWriteCandidate succeeds", tryError ?? "null");

// =============================================================================================
// Case 3: legacy 'authors' array (first element wins, as ModInstall.cs:91-92 does).
// =============================================================================================
string authorsJson = """{"id":"authors.mod","name":"Authors Mod","author":"Old Author","authors":["New Author"],"version":"1.0.0"}""";
NtlmodMigrationPlan authors = Migrate(MakeZipText("authors", ("mod.json", authorsJson)));
Check(authors.Status == NtlmodMigrationStatus.Appliable, "authors: status is Appliable", Describe(authors));
Check(authors.HasCode(NtlmodMigrationCodes.AuthorPrecedence), "authors: competing author field has a diagnostic");
var multiple = Migrate(MakeZipText("authors-many",
    ("mod.json", """{"id":"many.mod","name":"Many","authors":["A","B"],"version":"1.0.0"}""")));
Check(multiple.Status == NtlmodMigrationStatus.Warning && multiple.HasCode(NtlmodMigrationCodes.AdditionalAuthors),
    "authors: additional authors require review");
Check(authors.Manifest?.Author?.Name == "New Author", "authors: authors[0] takes precedence over author",
    authors.Manifest?.Author?.Name ?? "null");

// =============================================================================================
// Case 4: missing id blocks the migration and never writes an installable candidate.
// =============================================================================================
string zipNoId = MakeZipText("missing-id", ("mod.json", """{"name":"No Id Mod","version":"1.0.0"}"""));
string noIdShaBefore = ShaFile(zipNoId);
NtlmodMigrationPlan noId = Migrate(zipNoId);
string noIdShaAfter = ShaFile(zipNoId);
Check(noId.Status == NtlmodMigrationStatus.Blocked && noId.HasCode(NtlmodMigrationCodes.IdMissing),
    "missing-id: blocked with id-missing", Describe(noId));
Check(!noId.IsAppliable && noId.CandidateBytes is null && noId.CandidateValidation is null && noId.Manifest is null,
    "missing-id: no candidate, no model, no validation");
Check(noIdShaBefore == noIdShaAfter && noId.SourceContainerUnchanged, "missing-id: source container SHA-256 unchanged");
string noIdTarget = Path.Combine(writeRoot, "no-id-output.json");
NtlmodMigrationWriteResult noIdWrite = NtlmodLegacyManifestMigrator.WriteCandidate(noId, noIdTarget);
Check(!noIdWrite.Ok && noIdWrite.Code == NtlmodMigrationCodes.OutputNotAppliable,
    "missing-id: write is refused for a blocked plan", noIdWrite.Code ?? "null");
Check(!File.Exists(noIdTarget), "missing-id: no installable output was produced");

// =============================================================================================
// Case 4b: atomic publish behaviour and injected I/O failures (P3-R4 workstream B).
// The internal NtlmodMigrationIo hooks are reached through reflection with NonPublic|Static.
// =============================================================================================
const System.Reflection.BindingFlags HookFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
Type migrationIo = typeof(NtlmodLegacyManifestMigrator).Assembly.GetType("Neutraled.Builder.NtlmodMigrationIo")
    ?? throw new InvalidOperationException("NtlmodMigrationIo was not found in the linked migration source");
System.Reflection.FieldInfo HookField(string name)
    => migrationIo.GetField(name, HookFlags) ?? throw new InvalidOperationException("migration I/O hook not found: " + name);
object HookValue(string name) => HookField(name).GetValue(null)!;
void HookSet(string name, object value) => HookField(name).SetValue(null, value);

var defaultCreateNew = (Func<string, FileStream>)HookValue("CreateNew");
var defaultBeforeFlush = (Action<FileStream>)HookValue("BeforeFlush");
var defaultFlush = (Action<FileStream>)HookValue("Flush");
var defaultPublish = (Action<string, string>)HookValue("Publish");
var defaultCleanup = (Action<string>)HookValue("Cleanup");
void RestoreHooks()
{
    HookSet("CreateNew", defaultCreateNew);
    HookSet("BeforeFlush", defaultBeforeFlush);
    HookSet("Flush", defaultFlush);
    HookSet("Publish", defaultPublish);
    HookSet("Cleanup", defaultCleanup);
}

string[] TempArtifacts(string directory)
    => Directory.Exists(directory)
        ? Directory.GetFiles(directory).Where(path =>
            Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal)
            && Path.GetFileName(path).EndsWith(".tmp", StringComparison.Ordinal)).ToArray()
        : Array.Empty<string>();

bool CreateJunction(string linkPath, string targetPath)
{
    try
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo("cmd.exe",
            "/c mklink /J \"" + linkPath + "\" \"" + targetPath + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(startInfo);
        if (process is null)
            return false;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 && Directory.Exists(linkPath);
    }
    catch (Exception)
    {
        return false;
    }
}

string atomicRoot = Path.Combine(writeRoot, "atomic");
Directory.CreateDirectory(atomicRoot);
string candidateSha = ShaBytes(metadata.CandidateBytes!);

// --- fresh target: success, bytes/length/SHA-256, no temp residue ---------------------------
string freshTarget = Path.Combine(atomicRoot, "fresh.json");
NtlmodMigrationWriteResult freshWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, freshTarget);
Check(freshWrite.Ok && freshWrite.Code is null, "atomic: a fresh target is published successfully",
    (freshWrite.Code ?? "null") + " " + (freshWrite.Message ?? ""));
Check(File.Exists(freshTarget) && File.ReadAllBytes(freshTarget).AsSpan().SequenceEqual(metadata.CandidateBytes!),
    "atomic: the published file bytes equal the candidate bytes");
Check(new FileInfo(freshTarget).Length == metadata.CandidateBytes!.Length && freshWrite.ByteLength == metadata.CandidateBytes.Length,
    "atomic: the published file length equals the candidate length");
Check(ShaFile(freshTarget) == candidateSha, "atomic: the published file SHA-256 equals the candidate SHA-256");
Check(TempArtifacts(atomicRoot).Length == 0, "atomic: a successful publish leaves no temp file",
    string.Join(",", TempArtifacts(atomicRoot)));

// --- existing target: never overwritten -----------------------------------------------------
string existingTarget = Path.Combine(atomicRoot, "existing.json");
File.WriteAllText(existingTarget, "pre-existing content");
byte[] existingBytes = File.ReadAllBytes(existingTarget);
NtlmodMigrationWriteResult existingWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, existingTarget);
Check(!existingWrite.Ok && existingWrite.Code == NtlmodMigrationCodes.OutputExists,
    "atomic: an existing target is refused with output-exists", existingWrite.Code ?? "null");
Check(File.ReadAllBytes(existingTarget).AsSpan().SequenceEqual(existingBytes),
    "atomic: the existing target bytes are completely unchanged");
Check(TempArtifacts(atomicRoot).Length == 0, "atomic: refusing an existing target creates no temp file");

// --- source container: refused, source SHA-256 unchanged ------------------------------------
string sourceShaBeforeWrite = ShaFile(zipMetadata);
NtlmodMigrationWriteResult sourceWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, zipMetadata);
Check(!sourceWrite.Ok && sourceWrite.Code == NtlmodMigrationCodes.OutputSameAsSource,
    "atomic: writing over the source container is refused", sourceWrite.Code ?? "null");
Check(ShaFile(zipMetadata) == sourceShaBeforeWrite, "atomic: the source container SHA-256 is unchanged after the refusal");
Check(TempArtifacts(Path.GetDirectoryName(zipMetadata)!).Length == 0,
    "atomic: the source container directory gains no temp file");

// --- directory target and missing parent ----------------------------------------------------
NtlmodMigrationWriteResult atomicDirectoryWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, atomicRoot);
Check(!atomicDirectoryWrite.Ok && atomicDirectoryWrite.Code == NtlmodMigrationCodes.OutputIsDirectory,
    "atomic: a directory target is refused", atomicDirectoryWrite.Code ?? "null");
string atomicMissingParentDir = Path.Combine(atomicRoot, "missing-parent");
string atomicMissingParentTarget = Path.Combine(atomicMissingParentDir, "ntlmod.json");
NtlmodMigrationWriteResult missingParentWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, atomicMissingParentTarget);
Check(!missingParentWrite.Ok && missingParentWrite.Code == NtlmodMigrationCodes.OutputWriteFailed,
    "atomic: a missing parent directory fails the write", missingParentWrite.Code ?? "null");
Check(!Directory.Exists(atomicMissingParentDir) && !File.Exists(atomicMissingParentTarget),
    "atomic: a missing parent directory is never created");
Check(TempArtifacts(atomicRoot).Length == 0, "atomic: a missing parent directory leaves no temp file");

// --- injected failure: write phase (BeforeFlush) --------------------------------------------
string beforeFlushTarget = Path.Combine(atomicRoot, "before-flush.json");
string? beforeFlushTempPath = null;
List<string> beforeFlushCleanups = new();
try
{
    HookSet("Cleanup", new Action<string>(path =>
    {
        beforeFlushCleanups.Add(path);
        defaultCleanup(path);
    }));
    HookSet("BeforeFlush", new Action<FileStream>(stream =>
    {
        beforeFlushTempPath = stream.Name;
        throw new IOException("injected before-flush failure");
    }));
    NtlmodMigrationWriteResult beforeFlushWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, beforeFlushTarget);
    Check(!beforeFlushWrite.Ok && beforeFlushWrite.Code == NtlmodMigrationCodes.OutputWriteFailed,
        "atomic: a mid-write failure is reported as output-write-failed", beforeFlushWrite.Code ?? "null");
}
finally
{
    RestoreHooks();
}
Check(beforeFlushTempPath is not null
    && string.Equals(Path.GetDirectoryName(beforeFlushTempPath), atomicRoot, StringComparison.OrdinalIgnoreCase)
    && Path.GetFileName(beforeFlushTempPath).StartsWith(".before-flush.json.", StringComparison.Ordinal)
    && Path.GetFileName(beforeFlushTempPath).EndsWith(".tmp", StringComparison.Ordinal),
    "atomic: the temp file is a same-directory sibling named .<target>.<guid>.tmp", beforeFlushTempPath ?? "null");
Check(beforeFlushCleanups.Count == 1
    && string.Equals(beforeFlushCleanups[0], beforeFlushTempPath, StringComparison.OrdinalIgnoreCase),
    "atomic: the failing call cleans exactly its own temp file", string.Join(",", beforeFlushCleanups));
Check(!File.Exists(beforeFlushTarget) && TempArtifacts(atomicRoot).Length == 0,
    "atomic: a mid-write failure publishes no target and leaves no temp file");

// --- injected failure: flush ----------------------------------------------------------------
string flushTarget = Path.Combine(atomicRoot, "flush-failure.json");
try
{
    HookSet("Flush", new Action<FileStream>(_ => throw new IOException("injected flush failure")));
    NtlmodMigrationWriteResult flushWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, flushTarget);
    Check(!flushWrite.Ok && flushWrite.Code == NtlmodMigrationCodes.OutputWriteFailed,
        "atomic: a flush failure is reported as output-write-failed", flushWrite.Code ?? "null");
}
finally
{
    RestoreHooks();
}
Check(!File.Exists(flushTarget) && TempArtifacts(atomicRoot).Length == 0,
    "atomic: a flush failure publishes no partial target and cleans the temp file");

// --- injected failure: temp-file creation ---------------------------------------------------
string createFailureTarget = Path.Combine(atomicRoot, "create-failure.json");
string bystanderTarget = Path.Combine(atomicRoot, "bystander.bin");
File.WriteAllText(bystanderTarget, "bystander content");
string createFailureSourceSha = ShaFile(zipMetadata);
try
{
    HookSet("CreateNew", new Func<string, FileStream>(_ => throw new IOException("injected temp create failure")));
    NtlmodMigrationWriteResult createWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, createFailureTarget);
    Check(!createWrite.Ok && createWrite.Code == NtlmodMigrationCodes.OutputWriteFailed,
        "atomic: a temp-file creation failure is reported as output-write-failed", createWrite.Code ?? "null");
}
finally
{
    RestoreHooks();
}
Check(!File.Exists(createFailureTarget) && TempArtifacts(atomicRoot).Length == 0,
    "atomic: a temp-file creation failure leaves no target and no temp file");
Check(File.ReadAllText(bystanderTarget) == "bystander content" && ShaFile(zipMetadata) == createFailureSourceSha,
    "atomic: a temp-file creation failure leaves existing files and the source container unchanged");

// A CreateNew collision is not proof of ownership. Failure must preserve the other creator.
string? collisionPath = null;
try
{
    HookSet("CreateNew", new Func<string, FileStream>(path =>
    {
        collisionPath = path;
        File.WriteAllText(path, "external creator");
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }));
    var collision = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, createFailureTarget);
    Check(!collision.Ok && !File.Exists(createFailureTarget) && File.Exists(collisionPath)
        && File.ReadAllText(collisionPath) == "external creator", "atomic: temp name collision preserved");
}
finally
{
    RestoreHooks();
    if (File.Exists(collisionPath)) File.Delete(collisionPath);
}

string? swappedPath = null;
try
{
    HookSet("Publish", new Action<string, string>((temporary, _) =>
    {
        swappedPath = temporary;
        File.Delete(temporary);
        File.WriteAllText(temporary, "replacement");
        throw new IOException("injected temporary replacement");
    }));
    var swapped = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, createFailureTarget);
    Check(!swapped.Ok && !File.Exists(createFailureTarget) && File.Exists(swappedPath)
        && File.ReadAllText(swappedPath) == "replacement", "atomic: replaced temporary file preserved");
}
finally
{
    RestoreHooks();
    if (File.Exists(swappedPath)) File.Delete(swappedPath);
}

var editedPlan = new NtlmodMigrationPlan { Status = NtlmodMigrationStatus.Appliable, CandidateBytes = "{}"u8.ToArray() };
var edited = NtlmodLegacyManifestMigrator.WriteCandidate(editedPlan, createFailureTarget);
Check(!edited.Ok && edited.Code == NtlmodMigrationCodes.OutputNotAppliable && !File.Exists(createFailureTarget),
    "atomic: do not publish a plan whose candidate is invalid");

// --- cleanup failures never mask the original error -----------------------------------------
string cleanupFailureDir = Path.Combine(atomicRoot, "cleanup-failure");
Directory.CreateDirectory(cleanupFailureDir);
string cleanupFailureTarget = Path.Combine(cleanupFailureDir, "ntlmod.json");
try
{
    HookSet("BeforeFlush", new Action<FileStream>(_ => throw new IOException("injected before-flush failure")));
    HookSet("Cleanup", new Action<string>(_ => throw new IOException("injected cleanup failure")));
    NtlmodMigrationWriteResult cleanupWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, cleanupFailureTarget);
    Check(!cleanupWrite.Ok && cleanupWrite.Code == NtlmodMigrationCodes.OutputWriteFailed,
        "atomic: a cleanup failure does not mask the original write error", cleanupWrite.Code ?? "null");
}
finally
{
    RestoreHooks();
}
Check(!File.Exists(cleanupFailureTarget), "atomic: a cleanup failure still publishes no target");
Check(TempArtifacts(cleanupFailureDir).Length == 1,
    "atomic: the injected cleanup failure leaves the temp artifact (cleanup itself failed)",
    string.Join(",", TempArtifacts(cleanupFailureDir)));
foreach (string leftover in Directory.GetFiles(cleanupFailureDir))
    File.Delete(leftover);

// --- publish race: a target created during publish is not overwritten -----------------------
string concurrentTarget = Path.Combine(atomicRoot, "concurrent.json");
try
{
    HookSet("Publish", new Action<string, string>((tempPath, targetPath) =>
    {
        File.WriteAllText(targetPath, "concurrent winner");
        defaultPublish(tempPath, targetPath);
    }));
    NtlmodMigrationWriteResult concurrentWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, concurrentTarget);
    Check(!concurrentWrite.Ok && concurrentWrite.Code == NtlmodMigrationCodes.OutputExists,
        "atomic: a target created during publish is refused with output-exists", concurrentWrite.Code ?? "null");
}
finally
{
    RestoreHooks();
}
Check(File.Exists(concurrentTarget) && File.ReadAllText(concurrentTarget) == "concurrent winner",
    "atomic: the concurrently created content survives the failed publish");
Check(TempArtifacts(atomicRoot).Length == 0, "atomic: the publish race cleans the temp file");

// --- injected failure: publish without a concurrent creator ---------------------------------
string publishFailureTarget = Path.Combine(atomicRoot, "publish-failure.json");
try
{
    HookSet("Publish", new Action<string, string>((_, _) => throw new IOException("injected publish failure")));
    NtlmodMigrationWriteResult publishWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, publishFailureTarget);
    Check(!publishWrite.Ok && publishWrite.Code == NtlmodMigrationCodes.OutputWriteFailed,
        "atomic: a publish failure is reported as output-write-failed", publishWrite.Code ?? "null");
}
finally
{
    RestoreHooks();
}
Check(!File.Exists(publishFailureTarget) && TempArtifacts(atomicRoot).Length == 0,
    "atomic: a publish failure leaves no target and no temp file");

// --- repeated identical write: second call refuses and keeps the first bytes ---------------
string repeatTarget = Path.Combine(atomicRoot, "repeat.json");
NtlmodMigrationWriteResult repeatFirst = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, repeatTarget);
byte[] repeatFirstBytes = File.Exists(repeatTarget) ? File.ReadAllBytes(repeatTarget) : Array.Empty<byte>();
string repeatFirstSha = File.Exists(repeatTarget) ? ShaFile(repeatTarget) : string.Empty;
NtlmodMigrationWriteResult repeatSecond = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, repeatTarget);
Check(repeatFirst.Ok, "atomic: the first of two identical writes succeeds", repeatFirst.Code ?? "null");
Check(!repeatSecond.Ok && repeatSecond.Code == NtlmodMigrationCodes.OutputExists,
    "atomic: the second identical write is refused with output-exists", repeatSecond.Code ?? "null");
Check(File.ReadAllBytes(repeatTarget).AsSpan().SequenceEqual(repeatFirstBytes) && ShaFile(repeatTarget) == repeatFirstSha,
    "atomic: the second identical write leaves the first result byte-identical");
Check(TempArtifacts(atomicRoot).Length == 0, "atomic: the repeated write leaves no temp file");

// --- blocked / failed / no-candidate plans are not writable ---------------------------------
NtlmodMigrationPlan failedPlan = NtlmodLegacyManifestMigrator.FromContainer(null, Encoding.UTF8.GetBytes(minimalJson));
string failedPlanTarget = Path.Combine(atomicRoot, "failed-plan.json");
NtlmodMigrationWriteResult failedPlanWrite = NtlmodLegacyManifestMigrator.WriteCandidate(failedPlan, failedPlanTarget);
Check(failedPlan.Status == NtlmodMigrationStatus.Failed && failedPlan.CandidateBytes is null
    && !failedPlanWrite.Ok && failedPlanWrite.Code == NtlmodMigrationCodes.OutputNotAppliable && !File.Exists(failedPlanTarget),
    "atomic: a Failed plan cannot be written", failedPlanWrite.Code ?? "null");
Check(!noId.IsAppliable && noId.CandidateBytes is null && !noIdWrite.Ok && !File.Exists(noIdTarget),
    "atomic: a Blocked plan cannot be written");
NtlmodMigrationPlan noCandidatePlan = new() { Status = NtlmodMigrationStatus.Appliable, CandidateBytes = null };
NtlmodMigrationPlan emptyCandidatePlan = new() { Status = NtlmodMigrationStatus.Warning, CandidateBytes = Array.Empty<byte>() };
NtlmodMigrationWriteResult noCandidateWrite = NtlmodLegacyManifestMigrator.WriteCandidate(noCandidatePlan, Path.Combine(atomicRoot, "no-candidate.json"));
NtlmodMigrationWriteResult emptyCandidateWrite = NtlmodLegacyManifestMigrator.WriteCandidate(emptyCandidatePlan, Path.Combine(atomicRoot, "empty-candidate.json"));
Check(!noCandidateWrite.Ok && noCandidateWrite.Code == NtlmodMigrationCodes.OutputNotAppliable
    && !emptyCandidateWrite.Ok && emptyCandidateWrite.Code == NtlmodMigrationCodes.OutputNotAppliable,
    "atomic: plans without candidate bytes are not writable");
Check(!File.Exists(Path.Combine(atomicRoot, "no-candidate.json")) && !File.Exists(Path.Combine(atomicRoot, "empty-candidate.json")),
    "atomic: no output file is produced for plans without candidate bytes");

// --- candidate eligibility still needs the real reader/schema re-validation -----------------
NtlmodMigrationPlan warningPlan = Migrate(MakeZipText("atomic-warning",
    ("mod.json", """{"id":"atomic.warning","name":"Atomic Warning","version":"1.0.0","chapter":1}""")));
Check(warningPlan.Status == NtlmodMigrationStatus.Warning && warningPlan.IsAppliable,
    "atomic: an unmapped-field plan stays at Warning and is appliable", Describe(warningPlan));
Check(warningPlan.CandidateValidation is not null && warningPlan.CandidateValidation.Ok,
    "atomic: a Warning plan still carries a real reader/schema-validated candidate",
    warningPlan.CandidateValidation is null ? "no validation" : string.Join(",", warningPlan.CandidateValidation.Diagnostics.Select(d => d.Code)));
string warningTarget = Path.Combine(atomicRoot, "warning.json");
NtlmodMigrationWriteResult warningWrite = NtlmodLegacyManifestMigrator.WriteCandidate(warningPlan, warningTarget);
Check(warningWrite.Ok && File.Exists(warningTarget) && File.ReadAllBytes(warningTarget).AsSpan().SequenceEqual(warningPlan.CandidateBytes!),
    "atomic: a Warning plan publishes its re-validated candidate bytes");
NtlmodMigrationPlan invalidCandidatePlan = Migrate(MakeZipText("atomic-invalid-candidate",
    ("mod.json", """{"id":"Bad Mod","name":"Atomic Invalid","version":"1.0.0"}""")));
Check(invalidCandidatePlan.Status == NtlmodMigrationStatus.Blocked
    && invalidCandidatePlan.CandidateBytes is null
    && invalidCandidatePlan.CandidateValidation is not null
    && !invalidCandidatePlan.CandidateValidation.Ok,
    "atomic: a candidate rejected by the real reader/schema re-validation has no candidate bytes", Describe(invalidCandidatePlan));
string invalidCandidateTarget = Path.Combine(atomicRoot, "invalid-candidate.json");
NtlmodMigrationWriteResult invalidCandidateWrite = NtlmodLegacyManifestMigrator.WriteCandidate(invalidCandidatePlan, invalidCandidateTarget);
Check(!invalidCandidateWrite.Ok && invalidCandidateWrite.Code == NtlmodMigrationCodes.OutputNotAppliable && !File.Exists(invalidCandidateTarget),
    "atomic: a plan rejected by the real reader/schema re-validation cannot be written");
Check(TempArtifacts(atomicRoot).Length == 0, "atomic: no refused write leaves a temp file");

// --- reparse points: target itself, dangling link, parent chain -----------------------------
string reparseRoot = Path.Combine(fixturesRoot, "reparse");
Directory.CreateDirectory(reparseRoot);
string realJunctionDir = Path.Combine(reparseRoot, "real-dir");
Directory.CreateDirectory(realJunctionDir);
string junctionLink = Path.Combine(reparseRoot, "junction-link");
bool junctionReady = CreateJunction(junctionLink, realJunctionDir);
Check(junctionReady, "reparse: a junction fixture could be created (no symlink privilege needed)", junctionLink);
if (junctionReady)
{
    NtlmodMigrationWriteResult junctionWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, junctionLink);
    Check(!junctionWrite.Ok && junctionWrite.Code == NtlmodMigrationCodes.OutputReparseLink,
        "reparse: a target that is itself a reparse point is refused", junctionWrite.Code ?? "null");
}
string danglingJunctionLink = Path.Combine(reparseRoot, "dangling-junction");
string danglingRealDir = Path.Combine(reparseRoot, "dangling-real");
Directory.CreateDirectory(danglingRealDir);
bool danglingReady = CreateJunction(danglingJunctionLink, danglingRealDir);
if (danglingReady)
    Directory.Delete(danglingRealDir);
Check(danglingReady && !Directory.Exists(danglingRealDir),
    "reparse: a dangling junction fixture could be created", danglingJunctionLink);
if (danglingReady)
{
    Check(!File.Exists(danglingJunctionLink) && !Directory.Exists(danglingRealDir),
        "reparse: the dangling junction has no live target but still exists as a reparse point");
    NtlmodMigrationWriteResult danglingWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, danglingJunctionLink);
    Check(!danglingWrite.Ok && danglingWrite.Code == NtlmodMigrationCodes.OutputReparseLink,
        "reparse: a dangling reparse point is refused (File.Exists is false, attributes still say link)",
        danglingWrite.Code ?? "null");
}
string parentLink = Path.Combine(reparseRoot, "parent-link");
string parentRealDir = Path.Combine(reparseRoot, "parent-real");
Directory.CreateDirectory(parentRealDir);
bool parentReady = CreateJunction(parentLink, parentRealDir);
Check(parentReady, "reparse: a parent-chain junction fixture could be created", parentLink);
if (parentReady)
{
    string parentLinkTarget = Path.Combine(parentLink, "ntlmod.json");
    NtlmodMigrationWriteResult parentWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, parentLinkTarget);
    Check(!parentWrite.Ok && parentWrite.Code == NtlmodMigrationCodes.OutputReparseLink,
        "reparse: a target below a reparse-point parent is refused", parentWrite.Code ?? "null");
    Check(!File.Exists(Path.Combine(parentRealDir, "ntlmod.json")) && TempArtifacts(parentRealDir).Length == 0,
        "reparse: the refusal writes nothing through the parent junction");
}
string normalUnderReparseRoot = Path.Combine(reparseRoot, "normal.json");
NtlmodMigrationWriteResult normalWrite = NtlmodLegacyManifestMigrator.WriteCandidate(metadata, normalUnderReparseRoot);
Check(normalWrite.Ok && File.Exists(normalUnderReparseRoot),
    "reparse: an ordinary sibling path is still writable (the guard is not over-broad)", normalWrite.Code ?? "null");
Check(TempArtifacts(atomicRoot).Length == 0 && TempArtifacts(reparseRoot).Length == 0,
    "atomic: the whole fault matrix leaves no temp file");

// =============================================================================================
// Case 5-6: id of the wrong type / blank id.
// =============================================================================================
NtlmodMigrationPlan idNumber = Migrate(MakeZipText("id-number", ("mod.json", """{"id":5,"name":"Number Id","version":"1.0.0"}""")));
Check(idNumber.Status == NtlmodMigrationStatus.Blocked && idNumber.HasCode(NtlmodMigrationCodes.IdNotString),
    "id-number: blocked with id-not-string", Describe(idNumber));

NtlmodMigrationPlan idBlank = Migrate(MakeZipText("id-blank", ("mod.json", """{"id":"   ","name":"Blank Id","version":"1.0.0"}""")));
Check(idBlank.Status == NtlmodMigrationStatus.Blocked && idBlank.HasCode(NtlmodMigrationCodes.IdEmpty),
    "id-blank: blocked with id-empty", Describe(idBlank));

// =============================================================================================
// Case 7: id that survives mapping but fails v2 schema validation (space in id).
// =============================================================================================
NtlmodMigrationPlan idInvalid = Migrate(MakeZipText("id-invalid", ("mod.json", """{"id":"Bad Mod","name":"Bad Id","version":"1.0.0"}""")));
Check(idInvalid.Status == NtlmodMigrationStatus.Blocked && idInvalid.HasCode(NtlmodMigrationCodes.CandidateSchemaViolation),
    "id-invalid: blocked by candidate schema re-validation", Describe(idInvalid));
Check(idInvalid.Manifest?.Id == "Bad Mod" && idInvalid.CandidateBytes is null,
    "id-invalid: mapped model kept for diagnostics, no candidate bytes");
Check(idInvalid.CandidateValidation is not null && !idInvalid.CandidateValidation.Ok && idInvalid.CandidateValidation.ExitCode != 0,
    "id-invalid: real reader rejects the candidate");
Check(HasSchemaViolation(idInvalid), "id-invalid: candidate validation reports a schema violation");
Check(HasDetailCode(idInvalid, NtlmodMigrationCodes.CandidateSchemaViolation, "ntlmod-manifest-schema-violation"),
    "id-invalid: migration diagnostic carries the manifest detail code", Codes(idInvalid));

// =============================================================================================
// Case 8: legacy version that is not SemVer.
// =============================================================================================
NtlmodMigrationPlan badVersion = Migrate(MakeZipText("bad-version", ("mod.json", """{"id":"badver.mod","name":"Bad Version","version":"1.0"}""")));
Check(badVersion.Status == NtlmodMigrationStatus.Blocked && badVersion.HasCode(NtlmodMigrationCodes.CandidateSchemaViolation),
    "bad-version: blocked by candidate schema re-validation", Describe(badVersion));
Check(badVersion.Manifest?.Version == "1.0" && badVersion.CandidateBytes is null,
    "bad-version: version is not coerced and no candidate is produced");

// =============================================================================================
// Case 9: duplicate dependency ids (real semantic validator).
// =============================================================================================
NtlmodMigrationPlan duplicateDep = Migrate(MakeZipText("duplicate-dep",
    ("mod.json", """{"id":"dup-dep.mod","name":"Dup Dep","version":"1.0.0","dependencies":["dup.mod","dup.mod"]}""")));
Check(duplicateDep.Status == NtlmodMigrationStatus.Blocked && duplicateDep.HasCode(NtlmodMigrationCodes.CandidateSemanticViolation),
    "duplicate-dep: blocked by candidate semantic re-validation", Describe(duplicateDep));
Check(HasValidationCode(duplicateDep, "ntlmod-manifest-dependency-duplicate"),
    "duplicate-dep: real validator reports dependency-duplicate");
Check(duplicateDep.CandidateBytes is null, "duplicate-dep: no candidate bytes");

// =============================================================================================
// Case 10: self dependency.
// =============================================================================================
NtlmodMigrationPlan selfDep = Migrate(MakeZipText("self-dep",
    ("mod.json", """{"id":"self.mod","name":"Self Dep","version":"1.0.0","dependencies":["self.mod"]}""")));
Check(selfDep.Status == NtlmodMigrationStatus.Blocked && selfDep.HasCode(NtlmodMigrationCodes.CandidateSemanticViolation),
    "self-dep: blocked by candidate semantic re-validation", Describe(selfDep));
Check(HasValidationCode(selfDep, "ntlmod-manifest-dependency-self"), "self-dep: real validator reports dependency-self");

// =============================================================================================
// Case 11: dependency strings that cannot be mapped without guessing.
// =============================================================================================
NtlmodMigrationPlan ambiguousDep = Migrate(MakeZipText("ambiguous-dep",
    ("mod.json", """{"id":"ambiguous-dep.mod","name":"Ambiguous Dep","version":"1.0.0","dependencies":["bad dep"]}""")));
Check(ambiguousDep.Status == NtlmodMigrationStatus.Blocked && ambiguousDep.HasCode(NtlmodMigrationCodes.DependencyNotMigratable),
    "ambiguous-dep: whitespace without operator blocks the migration", Describe(ambiguousDep));
Check(ambiguousDep.CandidateBytes is null && ambiguousDep.Manifest is null,
    "ambiguous-dep: no candidate and no model");

NtlmodMigrationPlan invalidDepId = Migrate(MakeZipText("invalid-dep-id",
    ("mod.json", """{"id":"invalid-dep.mod","name":"Invalid Dep","version":"1.0.0","dependencies":["Bad.Dep"]}""")));
Check(invalidDepId.Status == NtlmodMigrationStatus.Blocked && invalidDepId.HasCode(NtlmodMigrationCodes.CandidateSchemaViolation),
    "invalid-dep-id: invalid dependency id blocks through schema validation", Describe(invalidDepId));
Check(invalidDepId.Manifest?.Dependencies.Count == 1 && invalidDepId.Manifest.Dependencies[0].Id == "Bad.Dep",
    "invalid-dep-id: dependency id is not rewritten");

// =============================================================================================
// Case 12-13: dependency element type and dependencies container type.
// =============================================================================================
NtlmodMigrationPlan depNotString = Migrate(MakeZipText("dep-not-string",
    ("mod.json", """{"id":"dep-type.mod","name":"Dep Type","version":"1.0.0","dependencies":["ok.mod",7]}""")));
Check(depNotString.Status == NtlmodMigrationStatus.Blocked && depNotString.HasCode(NtlmodMigrationCodes.DependencyNotString),
    "dep-not-string: non-string dependency blocks the migration", Describe(depNotString));

NtlmodMigrationPlan depsNotArray = Migrate(MakeZipText("deps-not-array",
    ("mod.json", """{"id":"deps-type.mod","name":"Deps Type","version":"1.0.0","dependencies":"x.mod"}""")));
Check(depsNotArray.Status == NtlmodMigrationStatus.Blocked && depsNotArray.HasCode(NtlmodMigrationCodes.DependenciesTypeUnsupported),
    "deps-not-array: non-array dependencies blocks the migration", Describe(depsNotArray));

// =============================================================================================
// Case 14: author with an unsupported type / empty author (warnings, author omitted).
// =============================================================================================
NtlmodMigrationPlan authorObject = Migrate(MakeZipText("author-object",
    ("mod.json", """{"id":"author-object.mod","name":"Author Object","version":"1.0.0","author":{"name":"X"}}""")));
Check(authorObject.Status == NtlmodMigrationStatus.Warning && authorObject.HasCode(NtlmodMigrationCodes.AuthorTypeUnsupported),
    "author-object: warning author-type-unsupported", Describe(authorObject));
Check(authorObject.Manifest?.Author is null && authorObject.CandidateValidation?.Ok == true,
    "author-object: author is omitted and the candidate still validates");
Check(authorObject.UnmappedFields.Count == 0, "author-object: author is a mapped field name, not unmapped");

NtlmodMigrationPlan authorBlank = Migrate(MakeZipText("author-blank",
    ("mod.json", """{"id":"author-blank.mod","name":"Author Blank","version":"1.0.0","author":"  "}""")));
Check(authorBlank.Status == NtlmodMigrationStatus.Warning && authorBlank.HasCode(NtlmodMigrationCodes.AuthorEmpty),
    "author-blank: warning author-empty", Describe(authorBlank));
Check(authorBlank.Manifest?.Author is null, "author-blank: author is omitted");

// =============================================================================================
// Case 15: lenient legacy JSON (comments and trailing commas) is accepted.
// =============================================================================================
string lenientJson = """
{
  /* the legacy readers use AllowTrailingCommas + CommentHandling.Skip */
  "id": "lenient.mod",
  "name": "Lenient Mod",
  "version": "1.0.0",
}
""";
NtlmodMigrationPlan lenient = Migrate(MakeZipText("lenient", ("mod.json", lenientJson)));
Check(lenient.Status == NtlmodMigrationStatus.Appliable, "lenient: comments and trailing commas are accepted", Describe(lenient));
Check(lenient.CandidateValidation?.Ok == true, "lenient: candidate re-validation passes");

// =============================================================================================
// Case 16-17: broken JSON and a non-object root.
// =============================================================================================
string zipBroken = MakeZipText("broken-json", ("mod.json", "{\"id\": \"broken.mod\", \"name\": "));
string brokenShaBefore = ShaFile(zipBroken);
NtlmodMigrationPlan broken = Migrate(zipBroken);
string brokenShaAfter = ShaFile(zipBroken);
Check(broken.Status == NtlmodMigrationStatus.Failed && broken.HasCode(NtlmodMigrationCodes.ManifestJsonMalformed),
    "broken-json: failed with manifest-json-malformed", Describe(broken));
Check(broken.CandidateBytes is null && broken.Manifest is null, "broken-json: no candidate is produced");
Check(brokenShaBefore == brokenShaAfter, "broken-json: source file SHA-256 unchanged");
Check(NoHostPaths(broken), "broken-json: diagnostics carry no host path", Codes(broken));

NtlmodMigrationPlan rootArray = Migrate(MakeZipText("root-array", ("mod.json", "[1,2,3]")));
Check(rootArray.Status == NtlmodMigrationStatus.Failed && rootArray.HasCode(NtlmodMigrationCodes.ManifestRootNotObject),
    "root-array: failed with manifest-root-not-object", Describe(rootArray));

// =============================================================================================
// Case 18: unsafe container entry name is rejected by the hardened reader (A1, layer 1).
// =============================================================================================
string zipBadResource = MakeZipText("bad-resource", ("mod.json", minimalJson), ("res:bad.txt", "X"));
string badResourceShaBefore = ShaFile(zipBadResource);
NtlmodMigrationPlan badResource = Migrate(zipBadResource);
string badResourceShaAfter = ShaFile(zipBadResource);
Check(badResource.Status == NtlmodMigrationStatus.Failed && badResource.HasCode(NtlmodMigrationCodes.ContainerRejected),
    "bad-resource: container layer rejects an unsafe entry name", Describe(badResource));
Check(!badResource.HasCode(NtlmodMigrationCodes.ResourcePathInvalid),
    "bad-resource: the container layer wins, the resource layer is not reached");
Check(badResource.CandidateBytes is null, "bad-resource: no candidate is produced");
Check(badResourceShaBefore == badResourceShaAfter, "bad-resource: source container SHA-256 unchanged");
Check(NoHostPaths(badResource), "bad-resource: diagnostics carry no host path");

// =============================================================================================
// Case 18b: a name the container accepts but v2 resource rules reject (U+0085) stays reachable.
// =============================================================================================
string zipV2BadResource = MakeZipText("bad-resource-v2", ("mod.json", minimalJson), ("assets/a\u0085b.txt", "X"));
NtlmodMigrationPlan v2BadResource = Migrate(zipV2BadResource);
Check(v2BadResource.Status == NtlmodMigrationStatus.Blocked && v2BadResource.HasCode(NtlmodMigrationCodes.ResourcePathInvalid),
    "bad-resource-v2: v2 resource-path-invalid is reachable for C1 control characters", Describe(v2BadResource));
Check(v2BadResource.CandidateBytes is null, "bad-resource-v2: no candidate is produced");

// =============================================================================================
// Case 19-20: manifest limits enforced by the real v2 schema.
// =============================================================================================
string longName = new string('a', 200);
string longNameJson = "{\"id\":\"long-name.mod\",\"name\":\"" + longName + "\",\"version\":\"1.0.0\"}";
NtlmodMigrationPlan longNamePlan = Migrate(MakeZipText("long-name", ("mod.json", longNameJson)));
Check(longNamePlan.Status == NtlmodMigrationStatus.Blocked && longNamePlan.HasCode(NtlmodMigrationCodes.CandidateSchemaViolation),
    "long-name: name over 128 chars is blocked", Describe(longNamePlan));
Check(longNamePlan.Manifest?.Name.Length == 200, "long-name: the name is not truncated");

string manyDeps = string.Join(",", Enumerable.Range(0, 257).Select(index => "\"dep" + index.ToString() + ".mod\""));
string manyDepsJson = "{\"id\":\"many-deps.mod\",\"name\":\"Many Deps\",\"version\":\"1.0.0\",\"dependencies\":[" + manyDeps + "]}";
NtlmodMigrationPlan manyDepsPlan = Migrate(MakeZipText("many-deps", ("mod.json", manyDepsJson)));
Check(manyDepsPlan.Status == NtlmodMigrationStatus.Blocked && manyDepsPlan.HasCode(NtlmodMigrationCodes.CandidateSchemaViolation),
    "many-deps: more than 256 dependencies is blocked", Describe(manyDepsPlan));
Check(manyDepsPlan.Manifest?.Dependencies.Count == 257, "many-deps: dependencies are not truncated");

// =============================================================================================
// Case 21: legacy-only fields are preserved in mod.json only and reported.
// =============================================================================================
string unmappedJson = """
{
  "id": "legacy.mod",
  "name": "Legacy Fields",
  "version": "1.0.0",
  "chapter": 3,
  "loadAfter": ["a.mod"],
  "loadBefore": ["b.mod"],
  "patches": [],
  "hooks": [],
  "api": {},
  "ntl_adapt": {},
  "kristal_external": {}
}
""";
NtlmodMigrationPlan unmapped = Migrate(MakeZipText("unmapped", ("mod.json", unmappedJson)));
Check(unmapped.Status == NtlmodMigrationStatus.Warning, "unmapped: migrated candidate carries warnings", Describe(unmapped));
Check(unmapped.UnmappedFields.SequenceEqual(new[]
{
    "chapter", "loadAfter", "loadBefore", "patches", "hooks", "api", "ntl_adapt", "kristal_external",
}), "unmapped: every legacy-only field is listed in document order", string.Join(",", unmapped.UnmappedFields));
Check(unmapped.Diagnostics.Count(diagnostic => diagnostic.Code == NtlmodMigrationCodes.UnmappedField) == 8,
    "unmapped: one warning per legacy-only field");
Check(unmapped.CandidateText is not null
    && !unmapped.CandidateText.Contains("loadAfter", StringComparison.Ordinal)
    && !unmapped.CandidateText.Contains("chapter", StringComparison.Ordinal)
    && !unmapped.CandidateText.Contains("compatibility", StringComparison.Ordinal),
    "unmapped: legacy-only fields and chapter are not copied into the v2 candidate");
Check(unmapped.CandidateValidation?.Ok == true, "unmapped: candidate still validates");

// =============================================================================================
// Case 22-23: case-insensitive legacy field lookup and ambiguous duplicate keys.
// =============================================================================================
NtlmodMigrationPlan caseVariant = Migrate(MakeZipText("case-variant",
    ("mod.json", """{"ID":"case.mod","Name":"Case Mod","Version":"1.0.0"}""")));
Check(caseVariant.Status == NtlmodMigrationStatus.Warning && caseVariant.HasCode(NtlmodMigrationCodes.FieldCaseVariant),
    "case-variant: case-insensitive lookup warns", Describe(caseVariant));
Check(caseVariant.Manifest?.Id == "case.mod" && caseVariant.CandidateValidation?.Ok == true,
    "case-variant: values are mapped without renaming");

NtlmodMigrationPlan duplicateKeys = Migrate(MakeZipText("duplicate-keys",
    ("mod.json", """{"id":"first.mod","ID":"second.mod","name":"Dup Keys","version":"1.0.0"}""")));
Check(duplicateKeys.Status == NtlmodMigrationStatus.Blocked && duplicateKeys.HasCode(NtlmodMigrationCodes.IdAmbiguous),
    "duplicate-keys: conflicting id declarations block the migration", Describe(duplicateKeys));

// =============================================================================================
// Case 24-25: missing version defaults explicitly; blank dependency entries are skipped.
// =============================================================================================
NtlmodMigrationPlan noVersion = Migrate(MakeZipText("no-version", ("mod.json", """{"id":"no-version.mod","name":"No Version"}""")));
Check(noVersion.Status == NtlmodMigrationStatus.Warning && noVersion.HasCode(NtlmodMigrationCodes.VersionDefaulted),
    "no-version: warning version-defaulted", Describe(noVersion));
Check(noVersion.Manifest?.Version == "1.0.0" && noVersion.CandidateValidation?.Ok == true,
    "no-version: the legacy default 1.0.0 is written explicitly");

NtlmodMigrationPlan blankDep = Migrate(MakeZipText("blank-dep",
    ("mod.json", """{"id":"blank-dep.mod","name":"Blank Dep","version":"1.0.0","dependencies":["x.mod","   "]}""")));
Check(blankDep.Status == NtlmodMigrationStatus.Warning && blankDep.HasCode(NtlmodMigrationCodes.DependencyEmptySkipped),
    "blank-dep: warning dependency-empty-skipped", Describe(blankDep));
Check(blankDep.DependencyIds.SequenceEqual(new[] { "x.mod" }), "blank-dep: only the real dependency is kept");

// =============================================================================================
// Case 26-27: v2 containers and containers without any manifest cannot be migrated.
// =============================================================================================
string v2Json = """{"manifestVersion":2,"id":"v2.mod","name":"V2 Mod","version":"1.0.0"}""";
string zipV2 = MakeZipText("v2-container", ("ntlmod.json", v2Json), ("a.txt", "A"));
NtlmodContainerResult v2Container = NtlmodContainerReader.Open(zipV2);
Check(v2Container.Opened && !v2Container.ManifestIsLegacy, "v2-container: reader reports a v2 manifest");
NtlmodMigrationPlan notLegacy = Migrate(zipV2);
Check(notLegacy.Status == NtlmodMigrationStatus.Failed && notLegacy.HasCode(NtlmodMigrationCodes.NotLegacyContainer),
    "v2-container: failed with not-legacy", Describe(notLegacy));
Check(notLegacy.CandidateBytes is null, "v2-container: no candidate is produced");

string zipNoManifest = MakeZipText("no-manifest", ("a.txt", "A"));
NtlmodMigrationPlan noManifest = Migrate(zipNoManifest);
Check(noManifest.Status == NtlmodMigrationStatus.Failed
    && (noManifest.HasCode(NtlmodMigrationCodes.ContainerRejected) || noManifest.HasCode(NtlmodMigrationCodes.ContainerNotOpened)),
    "no-manifest: failed with a container-layer diagnostic", Describe(noManifest));
Check(noManifest.CandidateBytes is null, "no-manifest: no candidate is produced");

// =============================================================================================
// Case 28-29: mod.json bytes that are not UTF-8, and an empty mod.json.
// =============================================================================================
NtlmodMigrationPlan nonUtf8 = Migrate(MakeZip("non-utf8", ("mod.json", new byte[] { 0x7B, 0xFF, 0x7D })));
Check(nonUtf8.Status == NtlmodMigrationStatus.Failed && nonUtf8.HasCode(NtlmodMigrationCodes.ManifestEncoding),
    "non-utf8: failed with manifest-encoding", Describe(nonUtf8));

NtlmodMigrationPlan emptyManifest = Migrate(MakeZipText("empty-manifest", ("mod.json", "")));
Check(emptyManifest.Status == NtlmodMigrationStatus.Failed && emptyManifest.HasCode(NtlmodMigrationCodes.ManifestEmpty),
    "empty-manifest: failed with manifest-empty", Describe(emptyManifest));

// =============================================================================================
// Case 30: FromContainer / FromContainerText entry points.
// =============================================================================================
byte[] legacyBytes = ReadLegacyWithReader(zipMinimal, out NtlmodContainerResult streamContainer, out NtlmodContainerEntry legacyEntry);
Check(streamContainer.ManifestIsLegacy && legacyEntry.RawName == "mod.json" && legacyEntry.Kind == NtlmodContainerEntryKind.File,
    "from-container: the reader exposes the legacy root manifest entry");
NtlmodMigrationPlan fromContainer = NtlmodLegacyManifestMigrator.FromContainer(streamContainer, legacyBytes, "minimal.ntlmod");
Check(fromContainer.Status == NtlmodMigrationStatus.Appliable, "from-container: plan is Appliable", Describe(fromContainer));
Check(fromContainer.LegacyManifestSha256 == ShaBytes(legacyBytes) && fromContainer.LegacyManifestByteLength == legacyBytes.Length,
    "from-container: legacy bytes are hashed");
Check(fromContainer.ResourcePaths.Count == 1 && fromContainer.ResourcePaths[0] == "data/payload.txt",
    "from-container: resources come from the container entries");
Check(fromContainer.SourceContainerSha256Before is null && fromContainer.SourceContainerSha256After is null
    && !fromContainer.SourceContainerUnchanged, "from-container: no container SHA-256 is claimed without a file");
Check(fromContainer.SourceContainerPath is null, "from-container: no absolute source path is recorded");
Check(fromContainer.SourceContainerFileName == "minimal.ntlmod", "from-container: only the file name label is kept",
    fromContainer.SourceContainerFileName ?? "null");

NtlmodMigrationPlan fromText = NtlmodLegacyManifestMigrator.FromContainerText(streamContainer, minimalJson, "minimal.ntlmod");
Check(fromText.Status == NtlmodMigrationStatus.Appliable, "from-container-text: plan is Appliable", Describe(fromText));
Check(fromText.LegacyManifestSha256 is null && fromText.LegacyManifestByteLength == Encoding.UTF8.GetByteCount(minimalJson),
    "from-container-text: byte length is derived from the text, no hash is claimed");

// =============================================================================================
// Case 31-32: null container result and an unreadable container path.
// =============================================================================================
NtlmodMigrationPlan nullContainer = NtlmodLegacyManifestMigrator.FromContainer(null, Encoding.UTF8.GetBytes(minimalJson));
Check(nullContainer.Status == NtlmodMigrationStatus.Failed && nullContainer.HasCode(NtlmodMigrationCodes.ContainerNull),
    "null-container: failed with container-null", Describe(nullContainer));

NtlmodMigrationPlan missingFile = NtlmodLegacyManifestMigrator.FromContainerFile(Path.Combine(fixturesRoot, "does-not-exist.ntlmod"));
Check(missingFile.Status == NtlmodMigrationStatus.Failed && missingFile.HasCode(NtlmodMigrationCodes.SourceContainerUnreadable),
    "missing-file: failed with source-container-unreadable", Describe(missingFile));

// =============================================================================================
// Case 33-34: no host paths anywhere; directory entries are not resources.
// =============================================================================================
Check(NoHostPaths(idInvalid) && NoHostPaths(minimal) && NoHostPaths(badResource) && NoHostPaths(notLegacy),
    "paths: diagnostics carry no absolute host path");

string zipDirs = MakeZipText("directories", ("mod.json", minimalJson), ("folder/", ""), ("folder/x.txt", "X"), ("d.txt", "D"));
NtlmodMigrationPlan dirs = Migrate(zipDirs);
Check(dirs.IsAppliable, "directories: plan is appliable", Describe(dirs));
Check(dirs.ResourcePaths.SequenceEqual(new[] { "d.txt", "folder/x.txt" }),
    "directories: directory entries are excluded, files are sorted", string.Join(",", dirs.ResourcePaths));
Check(!dirs.ResourcePaths.Contains("folder/"), "directories: the directory entry itself is not a resource");

Console.WriteLine("RESULT: " + (failures == 0 ? "OK" : "FAIL") + " checks=" + checks.ToString() + " failures=" + failures.ToString());
return failures == 0 ? 0 : 1;
'@
    Set-Content -LiteralPath $programPath -Value $program -Encoding UTF8

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $ErrorActionPreference = 'Continue'
    $buildOutput = & $dotnet build $csprojPath -c Release --nologo 2>&1
    $buildExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($buildExit -ne 0) {
        $buildOutput | ForEach-Object { Write-Host $_ }
        Write-Host "RESULT: FAIL build-exit=$buildExit"
        exit 2
    }

    $dll = Join-Path $tempRoot 'bin\Release\net9.0\NtlmodMigrationTest.dll'
    if (-not (Test-Path -LiteralPath $dll)) {
        Write-Host "build output not found: $dll"
        exit 2
    }

    $ErrorActionPreference = 'Continue'
    $runOutput = & $dotnet $dll $fixturesRoot 2>&1
    $runExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'

    $runOutput | ForEach-Object { Write-Host $_ }
    $passCount = @($runOutput | Where-Object { "$_" -match '^PASS ' }).Count
    $failCount = @($runOutput | Where-Object { "$_" -match '^FAIL ' }).Count
    $resultLines = @($runOutput | Where-Object { "$_" -match '^RESULT: ' })
    if ($resultLines.Count -gt 0) { Write-Host $resultLines[-1] } else { Write-Host 'RESULT: MISSING' }
    Write-Host "EXIT=$runExit PASS=$passCount FAIL=$failCount"
    if ($runExit -ne 0) { exit 1 }
    exit 0
}
finally {
    if ($Keep) {
        Write-Host "kept: $tempRoot"
    }
    else {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
