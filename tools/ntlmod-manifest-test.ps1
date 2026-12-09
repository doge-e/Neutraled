<#
Real tests for the NTLMOD manifest v2 contract (Task137/Task138, P3-R1).

What is proven here (docs/contracts/NTLMOD_MANIFEST.md section 4):
  - the repository schema is available, declares Draft 2020-12 and passes the real Draft 2020-12
    meta-schema; the schema embedded into the builder assembly is available too;
  - every valid example loads with exit 0 and zero diagnostics; every invalid example fails with the
    documented exit code and diagnostic code (schema violations exit 3, semantic errors exit 2);
  - unknown top-level fields AND unknown properties inside every known nested object are preserved,
    reported as a warning (stable code, RFC 6901 pointer) and never fail a load;
  - the byte layer rejects empty files, BOM-only files and invalid encodings; a UTF-8 BOM is stripped;
  - the text layer rejects malformed JSON, null text, non-object roots and duplicate keys;
  - the writer is deterministic, emits keys in contract order, preserves unknown fields at every
    level (deep round-trip, repeated round-trip stable) and never writes a BOM; a serialized manifest
    reads back identically;
  - SemVer 2.0.0 with arbitrary-precision numeric identifiers (no 9-digit cap; 10/50-digit values,
    int.MaxValue boundaries, overflow-free ^ and ~ upper bounds) and the deliberately small range
    grammar behave as documented;
  - resource paths are normalized lexically (separators, case-insensitive duplicates) without any
    file-system access, and every forbidden form is rejected;
  - the reader has no static state: a rejected document never changes the result of the next load;
  - schema and semantic diagnostics are labelled with the documented layer.

The test project links ONLY builder\JsonText.cs, builder\ProjectFileReader.cs, builder\NtlmodVersion.cs,
builder\NtlmodManifest.cs and builder\NtlmodManifestValidation.cs and embeds the repository schema. It
never touches the game, a real project tree or any user file; fixtures live under docs/contracts/examples.

Usage: powershell -ExecutionPolicy Bypass -File tools\ntlmod-manifest-test.ps1
Exit codes: 0 all checks passed; 1 a check failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$sources = @(
    (Join-Path $repo 'builder\JsonText.cs'),
    (Join-Path $repo 'builder\ProjectFileReader.cs'),
    (Join-Path $repo 'builder\NtlmodVersion.cs'),
    (Join-Path $repo 'builder\NtlmodManifest.cs'),
    (Join-Path $repo 'builder\NtlmodManifestValidation.cs')
)
$schema = Join-Path $repo 'docs\contracts\schemas\ntlmod-manifest.schema.json'
$examples = Join-Path $repo 'docs\contracts\examples\ntlmod'
$work = Join-Path $env:TEMP ('ntl-ntlmod-manifest-test-' + $PID)

foreach ($src in $sources) {
    if (-not (Test-Path -LiteralPath $src)) { Write-Host ('missing ' + $src) -ForegroundColor Red; exit 2 }
}
if (-not (Test-Path -LiteralPath $schema)) { Write-Host ('missing ' + $schema) -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $examples)) { Write-Host ('missing ' + $examples) -ForegroundColor Red; exit 2 }

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd -and $cmd.Source) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $userDotnet) { $dotnet = $userDotnet }
}
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnet)) { Write-Host ('dotnet not found: ' + $dotnet) -ForegroundColor Red; exit 2 }

if (-not (Test-Path -LiteralPath $work)) { New-Item -ItemType Directory -Force -Path $work | Out-Null }

$nl = [System.Environment]::NewLine
$compileXml = ($sources | ForEach-Object { '    <Compile Include="' + $_.Replace('&', '&amp;') + '" Link="' + (Split-Path -Leaf $_) + '" />' }) -join $nl
$schemaXml = $schema.Replace('&', '&amp;')

$proj = Join-Path $work 'ntlmod-manifest-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>ntlmod-manifest-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
__COMPILE__
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__SCHEMA__" LogicalName="Neutraled.Builder.Schemas.ntlmod-manifest.schema.json" />
  </ItemGroup>
</Project>
'@
$projText = $projText.Replace('__COMPILE__', $compileXml).Replace('__SCHEMA__', $schemaXml)
[System.IO.File]::WriteAllText($proj, $projText, (New-Object System.Text.UTF8Encoding($false)))

[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), @'
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Json.Schema;
using Neutraled.Builder;

internal static class Program
{
    private static int checks;
    private static int failures;

    public static int Main(string[] args)
    {
        var repo = args[0];
        var examples = Path.Combine(repo, "docs", "contracts", "examples", "ntlmod");
        var schemaPath = Path.Combine(repo, "docs", "contracts", "schemas", "ntlmod-manifest.schema.json");
        var schemaText = File.ReadAllText(schemaPath);

        // ---------- schema layer: availability, dialect, meta-validation ----------
        var validator = NtlmodSchemaValidator.FromText(schemaText);
        Check(validator.Available, "repo-schema-available", validator.Error);
        var expectedDialect = MetaSchemas.Draft202012Id.ToString().TrimEnd('#');
        Check(validator.Dialect is not null && validator.Dialect.TrimEnd('#') == expectedDialect, "repo-schema-dialect", validator.Dialect);
        Check(NtlmodManifestSchemaValidation.IsAvailable, "embedded-schema-available", NtlmodManifestSchemaValidation.Error);
        Check(NtlmodManifestSchemaValidation.Error is null, "embedded-schema-no-error", NtlmodManifestSchemaValidation.Error);
        Check(NtlmodManifestSchemaValidation.Dialect is not null, "embedded-schema-dialect-present", NtlmodManifestSchemaValidation.Dialect);

        ValidateOk(validator, examples, "ntlmod-minimal.json");
        ValidateOk(validator, examples, "ntlmod-complete.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-version-unsupported.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-missing-id.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-id.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-semver.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-range.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-path.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-absolute-path.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-type.json");
        ValidateInvalid(validator, examples, "ntlmod-invalid-env-os.json");

        Refuse("not-json", "{nope", "not valid JSON");
        Refuse("array-root", "[1,2]", "must be a JSON object");
        Refuse("no-schema", "{\"type\":\"object\"}", "does not declare $schema");
        Refuse("draft-07", "{\"$schema\":\"http://json-schema.org/draft-07/schema#\",\"type\":\"object\"}", "unsupported dialect");
        Refuse("bad-meta-type", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":123}", "meta-schema");
        var tolerant = NtlmodSchemaValidator.FromText("{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"minimums\":3}");
        Check(tolerant.Available, "tolerate-unknown-keyword", tolerant.Error);
        var badRegex = NtlmodSchemaValidator.FromText("{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"pattern\":\"(\"}");
        NtlmodSchemaEvaluation? badRegexRun = badRegex.Available ? badRegex.Validate(new JsonObject()) : null;
        var badRegexFailClosed = !badRegex.Available || badRegexRun is null || !badRegexRun.IsValid;
        Check(badRegexFailClosed, "refuse-unusable-pattern", badRegex.Error ?? "evaluation failed closed");

        // ---------- reader: valid fixtures ----------
        var minimal = NtlmodManifestReader.ReadFile(Path.Combine(examples, "ntlmod-minimal.json"));
        Check(minimal.Ok, "minimal-exit-0", Detail(minimal));
        Check(minimal.ErrorCount == 0 && minimal.WarningCount == 0, "minimal-no-diagnostics", Detail(minimal));
        Check(minimal.Manifest is not null, "minimal-manifest-built", Detail(minimal));
        Check(minimal.Manifest?.Id == "example.minimal", "minimal-id", minimal.Manifest?.Id);
        Check(minimal.Manifest?.ParsedVersion is not null, "minimal-parsed-version", minimal.Manifest?.ParsedVersion?.ToString());
        Check(minimal.SchemaValid && minimal.SemanticsEvaluated, "minimal-layers-ran", Detail(minimal));

        var complete = NtlmodManifestReader.ReadFile(Path.Combine(examples, "ntlmod-complete.json"));
        Check(complete.Ok, "complete-exit-0", Detail(complete));
        Check(complete.ErrorCount == 0 && complete.WarningCount == 0, "complete-no-diagnostics", Detail(complete));
        var m = complete.Manifest!;
        Check(m.Resources.Count == 2, "complete-resources-2", m.Resources.Count.ToString());
        Check(m.Dependencies.Count == 2, "complete-dependencies-2", m.Dependencies.Count.ToString());
        Check(m.Dependencies.All(d => d.Range is not null), "complete-dependency-ranges-parsed", "range=null");
        Check(m.Conflicts.Count == 1 && m.Conflicts[0].Range is not null, "complete-conflict-range-parsed", "range=null");
        Check(m.Compatibility?.Neutraled?.Min is not null && m.Compatibility.Neutraled.Max is not null, "complete-compat-parsed", "min/max null");
        Check(m.Compatibility?.Game?.AppId == 1671210, "complete-appid-int", m.Compatibility?.Game?.AppId?.ToString());
        Check(m.Compatibility?.Game?.Chapters.Count == 2, "complete-chapters", m.Compatibility?.Game?.Chapters.Count.ToString());
        Check(m.Author?.Url?.StartsWith("https://", StringComparison.Ordinal) == true, "complete-author-url", m.Author?.Url);
        Check(m.Extra is not null && m.Extra["customField"]?.ToString() == "preserved verbatim", "complete-extra-preserved", "extra");
        Check(m.UnknownFields.Count == 0, "complete-no-unknown", m.UnknownFields.Count.ToString());
        Check(m.ParsedVersion?.ToString() == "1.4.2-beta.1+build.7", "complete-version-roundtrip-text", m.ParsedVersion?.ToString());
        Check(m.ParsedVersion?.PreRelease == "beta.1", "complete-prerelease", m.ParsedVersion?.PreRelease);
        Check(m.ParsedVersion?.Build == "build.7", "complete-build", m.ParsedVersion?.Build);

        var unknown = NtlmodManifestReader.ReadFile(Path.Combine(examples, "ntlmod-unknown-field.json"));
        Check(unknown.Ok, "unknown-field-exit-0", Detail(unknown));
        Check(unknown.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.UnknownField && d.Severity == NtlmodManifestSeverity.Warning), "unknown-field-warning", Detail(unknown));
        Check(unknown.Manifest?.UnknownFields.ContainsKey("experimentalFlag") == true, "unknown-field-preserved", "unknown");
        Check(unknown.Manifest?.UnknownFields["experimentalFlag"]?.ToJsonString() == "{\"nested\":true}", "unknown-field-value-preserved", unknown.Manifest?.UnknownFields["experimentalFlag"]?.ToJsonString());

        // ---------- reader: invalid fixtures (exit 3 = schema/text/version, exit 2 = semantics) ----------
        Expect(examples, "ntlmod-invalid-version-unsupported.json", 3, NtlmodManifestCodes.VersionUnsupported, "version");
        Expect(examples, "ntlmod-invalid-version-missing.json", 3, NtlmodManifestCodes.VersionMissing, "version");
        Expect(examples, "ntlmod-invalid-missing-id.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-id.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-semver.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-range.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-path.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-absolute-path.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-type.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-invalid-env-os.json", 3, NtlmodManifestCodes.SchemaViolation, "schema");
        Expect(examples, "ntlmod-dep-self.json", 2, NtlmodManifestCodes.DependencySelf, "semantics");
        Expect(examples, "ntlmod-dep-duplicate.json", 2, NtlmodManifestCodes.DependencyDuplicate, "semantics");
        Expect(examples, "ntlmod-resource-duplicate.json", 2, NtlmodManifestCodes.ResourceDuplicate, "semantics");
        Expect(examples, "ntlmod-conflict-duplicate.json", 2, NtlmodManifestCodes.ConflictDuplicate, "semantics");
        Expect(examples, "ntlmod-compat-max-lt-min.json", 2, NtlmodManifestCodes.CompatibilityInvalid, "semantics");
        Expect(examples, "ntlmod-empty.json", 3, NtlmodManifestCodes.EmptyFile, "text");
        Expect(examples, "ntlmod-bom-only.json", 3, NtlmodManifestCodes.EmptyText, "text");
        Expect(examples, "ntlmod-duplicate-key.json", 3, NtlmodManifestCodes.DuplicateKey, "text");

        var schemaRejected = NtlmodManifestReader.ReadFile(Path.Combine(examples, "ntlmod-invalid-missing-id.json"));
        Check(!schemaRejected.SchemaValid && schemaRejected.Manifest is null, "schema-rejected-before-projection", Detail(schemaRejected));
        var semanticsRejected = NtlmodManifestReader.ReadFile(Path.Combine(examples, "ntlmod-dep-self.json"));
        Check(semanticsRejected.SchemaValid && semanticsRejected.Manifest is not null, "semantics-run-after-schema", Detail(semanticsRejected));

        // ---------- reader: inline text and byte boundary ----------
        ExpectText("null-text", null, 3, NtlmodManifestCodes.NullText);
        ExpectText("empty-text", "", 3, NtlmodManifestCodes.EmptyText);
        ExpectText("malformed", "{", 3, NtlmodManifestCodes.JsonMalformed);
        ExpectText("root-array", "[]", 3, NtlmodManifestCodes.RootNotObject);
        ExpectText("root-string", "\"x\"", 3, NtlmodManifestCodes.RootNotObject);

        const string minimalText = "{\"manifestVersion\":2,\"id\":\"inline.minimal\",\"name\":\"Inline\",\"version\":\"1.0.0\"}";
        var inline = NtlmodManifestReader.ReadText(minimalText, "inline");
        Check(inline.Ok && inline.Manifest?.Id == "inline.minimal", "inline-valid", Detail(inline));
        _ = NtlmodManifestReader.ReadText("{\"manifestVersion\":2,\"id\":\"Bad Id\",\"name\":\"x\",\"version\":\"1.0.0\"}");
        var afterReject = NtlmodManifestReader.ReadText(minimalText, "inline");
        Check(afterReject.Ok && afterReject.ErrorCount == 0, "no-static-pollution", Detail(afterReject));

        var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(minimalText)).ToArray();
        var fromBom = NtlmodManifestReader.FromBytes(utf8Bom, "bom");
        Check(fromBom.Ok, "utf8-bom-stripped", Detail(fromBom));
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(minimalText)).ToArray();
        var fromUtf16 = NtlmodManifestReader.FromBytes(utf16, "utf16");
        Check(fromUtf16.ExitCode == 3 && fromUtf16.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.EncodingInvalid), "utf16-rejected", Detail(fromUtf16));
        var fromNullBytes = NtlmodManifestReader.FromBytes(null, "null");
        Check(fromNullBytes.ExitCode == 3 && fromNullBytes.ErrorCount > 0, "null-bytes-rejected", Detail(fromNullBytes));

        // ---------- writer: determinism, key order, unknown preservation, no BOM ----------
        var firstText = NtlmodManifestWriter.Serialize(m);
        var reread = NtlmodManifestReader.ReadText(firstText, "roundtrip");
        Check(reread.Ok, "roundtrip-read-ok", Detail(reread));
        var secondText = NtlmodManifestWriter.Serialize(reread.Manifest!);
        Check(firstText == secondText, "roundtrip-deterministic", "serialize differs");
        var normalizedText = firstText.Replace("\r\n", "\n");
        Check(normalizedText.StartsWith("{\n  \"manifestVersion\": 2,\n  \"id\": ", StringComparison.Ordinal), "writer-key-order", normalizedText.Length > 48 ? normalizedText.Substring(0, 48) : normalizedText);
        Console.WriteLine("OBSERVE writer-newline-crlf=" + firstText.Contains("\r\n", StringComparison.Ordinal) + " crlf-count=" + (firstText.Length - firstText.Replace("\r\n", "").Length) / 2);
        Check(firstText.Contains("\"customField\"", StringComparison.Ordinal), "writer-keeps-extra", "customField missing");
        var bytes = NtlmodManifestWriter.SerializeToUtf8Bytes(m);
        Check(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF), "writer-no-bom", "bom present");
        var bytesAgain = NtlmodManifestWriter.SerializeToUtf8Bytes(m);
        Check(bytes.SequenceEqual(bytesAgain), "writer-bytes-deterministic", "bytes differ");
        var unknownRoundtrip = NtlmodManifestWriter.Serialize(unknown.Manifest!);
        var unknownReread = NtlmodManifestReader.ReadText(unknownRoundtrip, "unknown-roundtrip");
        Check(unknownReread.Ok && unknownReread.Manifest?.UnknownFields.ContainsKey("experimentalFlag") == true, "unknown-field-roundtrip", Detail(unknownReread));

        // ---------- nested unknown fields (P3-R2 B1): every known nested object ----------
        const string nestedUnknownText = "{\"manifestVersion\":2,\"id\":\"inline.nested\",\"name\":\"Nested\",\"version\":\"1.0.0\"," +
            "\"author\":{\"name\":\"A\",\"url\":\"https://example.invalid/a\",\"x-author\":\"kept\",\"id\":\"example.other\"}," +
            "\"compatibility\":{\"x-compat\":true,\"version\":\"9.9.9\",\"neutraled\":{\"min\":\"1.0.0\",\"x-min\":1}," +
            "\"game\":{\"appId\":1671210,\"x-game\":\"g\",\"versions\":{\"max\":\"2.0.0\",\"x-versions\":[1,2]}}}," +
            "\"resources\":[{\"path\":\"assets/a.png\",\"x-res\":\"r\"}]," +
            "\"dependencies\":[{\"id\":\"example.base\",\"version\":\">=1.0.0\",\"x-dep\":{\"k\":\"v\"}}]," +
            "\"conflicts\":[{\"id\":\"example.bad\",\"x-conf\":null}]," +
            "\"environment\":{\"os\":[\"windows\"],\"x-env\":2}," +
            "\"experimentalFlag\":{\"nested\":true}}";
        var nested = NtlmodManifestReader.ReadText(nestedUnknownText, "nested-unknown");
        Check(nested.Ok && nested.ErrorCount == 0, "nested-unknown-exit-0", Detail(nested));
        Check(nested.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.UnknownNestedField && d.Severity == NtlmodManifestSeverity.Warning), "nested-unknown-warning", Detail(nested));
        foreach (var expectedPointer in new[] { "/author/x-author", "/author/id", "/compatibility/x-compat", "/compatibility/neutraled/x-min", "/compatibility/game/x-game", "/compatibility/game/versions/x-versions", "/resources/0/x-res", "/dependencies/0/x-dep", "/conflicts/0/x-conf", "/environment/x-env" })
        {
            Check(nested.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.UnknownNestedField && d.Pointer == expectedPointer && d.Layer == "semantics"), "nested-unknown-pointer" + expectedPointer.Replace("/", "-"), Detail(nested));
        }
        var nm = nested.Manifest!;
        Check(nm.Author is not null && nm.Author.Name == "A" && nm.Author.UnknownFields.Count == 2 && nm.Author.UnknownFields["x-author"]?.ToString() == "kept", "nested-author-preserved", "author");
        Check(nm.Author!.UnknownFields.ContainsKey("id") && nm.Author.UnknownFields["id"]?.ToString() == "example.other", "nested-author-unknown-id-kept", "id");
        Check(nm.Id == "inline.nested" && nm.Version == "1.0.0" && nm.ParsedVersion?.ToString() == "1.0.0", "nested-unknown-no-business-change", nm.Version);
        Check(nm.Compatibility is not null && nm.Compatibility.UnknownFields.Count == 2 && nm.Compatibility.UnknownFields["version"]?.ToString() == "9.9.9" && nm.Compatibility.UnknownFields["x-compat"]?.ToJsonString() == "true", "nested-compatibility-preserved", "compat");
        Check(nm.Compatibility!.Neutraled is not null && nm.Compatibility.Neutraled.UnknownFields["x-min"]?.ToJsonString() == "1", "nested-neutraled-preserved", "neutraled");
        Check(nm.Compatibility.Game is not null && nm.Compatibility.Game.UnknownFields["x-game"]?.ToString() == "g" && nm.Compatibility.Game.AppId == 1671210, "nested-game-preserved", "game");
        Check(nm.Compatibility.Game!.Versions is not null && nm.Compatibility.Game.Versions.UnknownFields["x-versions"]?.ToJsonString() == "[1,2]", "nested-versions-preserved", "versions");
        Check(nm.Resources.Count == 1 && nm.Resources[0].UnknownFields["x-res"]?.ToString() == "r" && nm.Resources[0].Path == "assets/a.png", "nested-resource-preserved", "resource");
        Check(nm.Dependencies.Count == 1 && nm.Dependencies[0].UnknownFields["x-dep"]?.ToJsonString() == "{\"k\":\"v\"}" && nm.Dependencies[0].Range is not null, "nested-dependency-preserved", "dependency");
        Check(nm.Conflicts.Count == 1 && nm.Conflicts[0].UnknownFields.ContainsKey("x-conf") && nm.Conflicts[0].UnknownFields["x-conf"] is null, "nested-conflict-null-preserved", "conflict");
        Check(nm.Environment is not null && nm.Environment.UnknownFields["x-env"]?.ToJsonString() == "2" && nm.Environment.Os.Count == 1, "nested-environment-preserved", "environment");

        var nestedOut = NtlmodManifestWriter.Serialize(nested.Manifest!);
        Check(nestedOut.Contains("\"x-author\"", StringComparison.Ordinal) && nestedOut.Contains("\"x-min\"", StringComparison.Ordinal)
            && nestedOut.Contains("\"x-versions\"", StringComparison.Ordinal) && nestedOut.Contains("\"x-dep\"", StringComparison.Ordinal)
            && nestedOut.Contains("\"x-conf\": null", StringComparison.Ordinal) && nestedOut.Contains("\"x-env\"", StringComparison.Ordinal),
            "nested-unknown-writer-emits", "writer lost a nested unknown field");
        var nestedParsed = JsonNode.Parse(nestedOut)!;
        var authoredKeys = nestedParsed["author"] is JsonObject authoredObject ? string.Join(",", authoredObject.Select(p => p.Key)) : "missing";
        Check(authoredKeys == "name,url,id,x-author", "nested-unknown-key-order", authoredKeys);
        var nestedReread = NtlmodManifestReader.ReadText(nestedOut, "nested-unknown-roundtrip");
        Check(nestedReread.Ok, "nested-unknown-roundtrip-ok", Detail(nestedReread));
        Check(nestedReread.Manifest?.Compatibility?.Game?.Versions?.UnknownFields["x-versions"]?.ToJsonString() == "[1,2]"
            && nestedReread.Manifest?.Conflicts[0].UnknownFields.ContainsKey("x-conf") == true
            && nestedReread.Manifest?.Author?.UnknownFields["x-author"]?.ToString() == "kept",
            "nested-unknown-roundtrip-values", "roundtrip lost values");
        var nestedOut2 = NtlmodManifestWriter.Serialize(nestedReread.Manifest!);
        Check(nestedOut == nestedOut2, "nested-unknown-roundtrip-deterministic", "serialize differs");
        nested.Manifest!.Author!.UnknownFields["name"] = JsonValue.Create("shadow");
        var nestedShadowParsed = JsonNode.Parse(NtlmodManifestWriter.Serialize(nested.Manifest!))!;
        Check(nestedShadowParsed["author"]?["name"]?.ToString() == "A", "nested-unknown-known-field-wins", nestedShadowParsed["author"]?.ToJsonString());

        // ---------- explicit empty nested objects (P3-R3) ----------
        const string emptyText = "{" +
            "\"manifestVersion\":2," +
            "\"id\":\"empty.nested\"," +
            "\"name\":\"Empty nested\"," +
            "\"version\":\"1.0.0\"," +
            "\"compatibility\":{\"neutraled\":{},\"game\":{\"chapters\":[],\"versions\":{}}}," +
            "\"resources\":[]," +
            "\"dependencies\":[]," +
            "\"conflicts\":[]," +
            "\"environment\":{}," +
            "\"extra\":{}}";
        var emptyResult = NtlmodManifestReader.ReadText(emptyText, "empty-nested");
        Check(emptyResult.Ok && emptyResult.ErrorCount == 0, "empty-nested-exit-0", Detail(emptyResult));
        var emptyModel = emptyResult.Manifest!;
        Check(emptyModel.Compatibility is not null, "empty-compatibility-model-present", "compatibility");
        Check(emptyModel.Compatibility!.Neutraled is not null && emptyModel.Compatibility.Neutraled.MinText is null && emptyModel.Compatibility.Neutraled.MaxText is null, "empty-neutraled-model-present", "neutraled");
        Check(emptyModel.Compatibility.Game is not null && emptyModel.Compatibility.Game.Chapters.Count == 0 && emptyModel.Compatibility.Game.Versions is not null, "empty-game-model-present", "game");
        Check(emptyModel.Resources.Count == 0 && emptyModel.Dependencies.Count == 0 && emptyModel.Conflicts.Count == 0, "empty-lists-empty", "lists");
        Check(emptyModel.Environment is not null && emptyModel.Environment.Os.Count == 0, "empty-environment-model-present", "environment");
        Check(emptyModel.Extra is not null && emptyModel.Extra.Count == 0, "empty-extra-model-present", "extra");

        var emptyOut = NtlmodManifestWriter.Serialize(emptyModel);
        Console.WriteLine("OBSERVE empty-nested-serialized=" + emptyOut.Replace("\r", "").Replace("\n", " "));
        var emptyParsed = JsonNode.Parse(emptyOut)!;
        Check(emptyParsed["compatibility"] is JsonObject emptyCompat && emptyCompat["game"] is JsonObject emptyGame && emptyGame.Count == 0, "empty-compatibility-keeps-empty-game", emptyParsed["compatibility"]?.ToJsonString());
        Check(!emptyOut.Contains("\"neutraled\"", StringComparison.Ordinal) && !emptyOut.Contains("\"versions\"", StringComparison.Ordinal), "empty-constraints-omitted", emptyOut);
        Check(emptyParsed["environment"] is JsonObject emptyEnvironment && emptyEnvironment.Count == 0, "empty-environment-object-kept", emptyParsed["environment"]?.ToJsonString());
        Check(emptyParsed["extra"] is JsonObject emptyExtra && emptyExtra.Count == 0, "empty-extra-object-kept", emptyParsed["extra"]?.ToJsonString());
        Check(emptyParsed["resources"] is null && emptyParsed["dependencies"] is null && emptyParsed["conflicts"] is null, "empty-lists-omitted", "arrays present");
        var emptyReread = NtlmodManifestReader.ReadText(emptyOut, "empty-nested-roundtrip");
        Check(emptyReread.Ok, "empty-nested-roundtrip-ok", Detail(emptyReread));
        var emptyModel2 = emptyReread.Manifest!;
        Check(emptyModel2.Compatibility is not null && emptyModel2.Compatibility.Game is not null && emptyModel2.Environment is not null, "empty-nested-roundtrip-models", "models");
        Check(NtlmodManifestWriter.Serialize(emptyModel2) == emptyOut, "empty-nested-roundtrip-deterministic", "serialize differs");

        // An author object with no name is a Schema violation, not a model round-trip case.
        var emptyAuthor = NtlmodManifestReader.ReadText("{\"manifestVersion\":2,\"id\":\"empty.author\",\"name\":\"Empty author\",\"version\":\"1.0.0\",\"author\":{}}", "empty-author");
        Check(emptyAuthor.ExitCode == 3 && emptyAuthor.Diagnostics.Any(d => d.Code == NtlmodManifestCodes.SchemaViolation && d.Layer == "schema"), "empty-author-schema-rejected", Detail(emptyAuthor));

        // ---------- version grammar ----------
        Check(NtlmodSemVer.TryParse("1.2.3", out var sem, out _) && sem.Major == 1 && sem.Minor == 2 && sem.Patch == 3, "semver-basic", sem.ToString());
        Check(!NtlmodSemVer.TryParse("01.2.3", out _, out var leadingZero) && leadingZero is not null, "semver-leading-zero-rejected", null);
        Check(!NtlmodSemVer.TryParse("1.2", out _, out _), "semver-two-part-rejected", null);
        Check(!NtlmodSemVer.TryParse("1.2.3.4", out _, out _), "semver-four-part-rejected", null);
        Check(!NtlmodSemVer.TryParse("v1.2.3", out _, out _), "semver-v-prefix-rejected", null);
        Check(NtlmodSemVer.TryParse("1.0.0-alpha", out var preAlpha, out _) && preAlpha.PreRelease == "alpha", "semver-prerelease", preAlpha.PreRelease);
        Check(NtlmodSemVer.TryParse("1.0.0-alpha.1", out var preAlpha1, out _) && preAlpha1.PreRelease == "alpha.1", "semver-prerelease-dotted", preAlpha1.PreRelease);
        Check(NtlmodSemVer.TryParse("1.0.0+build", out var withBuild, out _) && withBuild.Build == "build", "semver-build", withBuild.Build);
        Check(NtlmodSemVer.TryParse("1.0.0-alpha", out var a1, out _) && NtlmodSemVer.TryParse("1.0.0", out var a2, out _) && a1.CompareTo(a2) < 0, "semver-precedence-prerelease", "compare");
        Check(NtlmodSemVer.TryParse("1.0.0+1", out var b1, out _) && NtlmodSemVer.TryParse("1.0.0+2", out var b2, out _) && b1.CompareTo(b2) == 0, "semver-build-ignored", "compare");

        // ---------- SemVer numeric boundaries: arbitrary precision (P3-R2 B2, option A) ----------
        const string huge = "12345678901234567890123456789012345678901234567890";
        Check(NtlmodSemVer.TryParse("1234567890.2.3", out var tenDigit, out var tenDigitError) && tenDigit.Major == 1234567890 && tenDigit.ToString() == "1234567890.2.3", "semver-10-digit", tenDigitError ?? tenDigit.ToString());
        Check(!NtlmodSemVer.TryParse("0123456789.2.3", out _, out _), "semver-10-digit-leading-zero-rejected", null);
        Check(NtlmodSemVer.TryParse("2147483647.2147483647.2147483647", out var intMaxVersion, out _) && intMaxVersion.ToString() == "2147483647.2147483647.2147483647", "semver-int-max", intMaxVersion.ToString());
        Check(NtlmodSemVer.TryParse("2147483648.0.0", out var aboveIntMax, out _) && aboveIntMax.CompareTo(intMaxVersion) > 0, "semver-above-int-max", aboveIntMax.ToString());
        Check(NtlmodSemVer.TryParse(huge + ".0.1", out var hugeVersion, out _) && hugeVersion.ToString() == huge + ".0.1" && hugeVersion.Major.ToString() == huge, "semver-50-digit-roundtrip", hugeVersion.ToString());
        var hugeLowerText = huge.Substring(0, 47) + "7" + huge.Substring(48);
        var hugeUpperText = huge.Substring(0, 47) + "9" + huge.Substring(48);
        Check(NtlmodSemVer.TryParse(huge + ".0.1", out var hugeA, out _)
            && NtlmodSemVer.TryParse(hugeLowerText + ".0.1", out var hugeLower, out _)
            && NtlmodSemVer.TryParse(hugeUpperText + ".0.1", out var hugeUpper, out _)
            && hugeLower.CompareTo(hugeA) < 0 && hugeA.CompareTo(hugeUpper) < 0
            && NtlmodSemVer.TryParse(new string('9', 49) + ".0.1", out var huge49, out _) && huge49.CompareTo(hugeA) < 0
            && NtlmodSemVer.TryParse("1" + new string('0', 50) + ".0.1", out var huge51, out _) && hugeA.CompareTo(huge51) < 0,
            "semver-50-digit-compare", hugeA.ToString());
        Check(!NtlmodSemVer.TryParse("0" + huge + ".0.0", out _, out var hugeLeadingZero) && hugeLeadingZero is not null, "semver-50-digit-leading-zero-rejected", null);
        Check(NtlmodSemVer.TryParse(huge + ".0.0-alpha.12345678901234567890+build.12345678901234567890", out var hugePre, out _)
            && hugePre.PreRelease == "alpha.12345678901234567890" && hugePre.Build == "build.12345678901234567890"
            && hugePre.ToString() == huge + ".0.0-alpha.12345678901234567890+build.12345678901234567890",
            "semver-50-digit-prerelease-build", hugePre.ToString());
        Check(NtlmodSemVer.TryParse("1.0.0-2", out var preNumericTwo, out _) && NtlmodSemVer.TryParse("1.0.0-10", out var preNumericTen, out _) && preNumericTwo.CompareTo(preNumericTen) < 0, "semver-prerelease-numeric-order", "compare");
        Check(NtlmodSemVer.TryParse("1.0.0-99999999999999999999", out var preBig, out _) && NtlmodSemVer.TryParse("1.0.0-100000000000000000000", out var preBigger, out _) && preBig.CompareTo(preBigger) < 0, "semver-prerelease-big-numeric-order", "compare");
        Check(NtlmodSemVer.TryParse("1.0.0+" + huge, out var hugeBuildA, out _) && NtlmodSemVer.TryParse("1.0.0+" + huge, out var hugeBuildB, out _) && hugeBuildA.CompareTo(hugeBuildB) == 0, "semver-build-ignored-50-digit", "compare");

        CheckRange("*", "9.9.9", true); CheckRange("*", "0.0.1", true);
        CheckRange("1.2.3", "1.2.3", true); CheckRange("1.2.3", "1.2.4", false);
        CheckRange(">=1.0.0 <2.0.0", "1.5.0", true); CheckRange(">=1.0.0 <2.0.0", "2.0.0", false);
        CheckRange("^1.2", "1.9.9", true); CheckRange("^1.2", "2.0.0", false);
        CheckRange("^0.2.3", "0.2.9", true); CheckRange("^0.2.3", "0.3.0", false);
        CheckRange("^0.0.3", "0.0.3", true); CheckRange("^0.0.3", "0.0.4", false);
        CheckRange("~1.2", "1.2.9", true); CheckRange("~1.2", "1.3.0", false);
        CheckRange("~1", "1.9.9", true); CheckRange("~1", "2.0.0", false);
        CheckRange("=1.0.0", "1.0.0", true); CheckRange(">1.0.0", "1.0.1", true);
        Check(!NtlmodVersionRange.TryParse("1.0.0 || 2.0.0", out _, out var orError) && orError is not null, "range-or-rejected", null);
        Check(!NtlmodVersionRange.TryParse("1.0.0,2.0.0", out _, out _), "range-comma-rejected", null);
        Check(!NtlmodVersionRange.TryParse("", out _, out _), "range-empty-rejected", null);
        Check(!NtlmodVersionRange.TryParse(">=1.0.0 <2.0.0 <3.0.0 <4.0.0 <5.0.0 <6.0.0 <7.0.0 <8.0.0 <9.0.0", out _, out _), "range-too-many-comparators-rejected", null);

        // ---------- ranges at extreme values: ^ and ~ upper bounds must not overflow ----------
        CheckRange(">=2147483647.0.0 <2147483648.0.0", "2147483647.9.9", true);
        CheckRange(">=2147483647.0.0 <2147483648.0.0", "2147483648.0.0", false);
        CheckRange("^2147483647.2.3", "2147483647.9.9", true);
        CheckRange("^2147483647.2.3", "2147483648.0.0", false);
        CheckRange("^0.2147483647.0", "0.2147483647.9", true);
        CheckRange("^0.2147483647.0", "0.2147483648.0", false);
        CheckRange("^0.0.2147483647", "0.0.2147483647", true);
        CheckRange("^0.0.2147483647", "0.0.2147483648", false);
        CheckRange(">2147483648.0.0", "2147483648.0.1", true);
        CheckRange(">2147483648.0.0", "2147483648.0.0", false);
        CheckRange("~" + huge, huge + ".9.9", true);
        CheckRange("~" + huge, "100000000000000000000.0.0", false);
        CheckRange("~1234567890", "1234567890.0.0", true);
        CheckRange("^" + huge + ".1.0", huge + ".9.9", true);
        CheckRange("^" + huge + ".1.0", "100000000000000000000.0.0", false);
        CheckRange(">=" + huge + ".0.0", huge + ".0.1", true);
        CheckRange("=" + huge + ".0.0", huge + ".0.0", true);
        Check(NtlmodVersionRange.TryParse("^" + huge + ".2.3", out var hugeRange, out _)
            && hugeRange.Text == "^" + huge + ".2.3"
            && NtlmodSemVer.TryParse(huge + ".5.0", out var hugeInRange, out _) && hugeRange.Allows(hugeInRange),
            "range-huge-text-roundtrip", hugeRange.Text);

        var bigVersionManifest = NtlmodManifestReader.ReadText("{\"manifestVersion\":2,\"id\":\"inline.big\",\"name\":\"Big\",\"version\":\"" + huge + ".0.1\"}", "big-version");
        Check(bigVersionManifest.Ok && bigVersionManifest.Manifest?.ParsedVersion?.Major.ToString() == huge, "manifest-50-digit-version", Detail(bigVersionManifest));
        var bigVersionReread = NtlmodManifestReader.ReadText(NtlmodManifestWriter.Serialize(bigVersionManifest.Manifest!), "big-version-roundtrip");
        Check(bigVersionReread.Ok && bigVersionReread.Manifest?.ParsedVersion?.ToString() == huge + ".0.1", "manifest-50-digit-version-roundtrip", Detail(bigVersionReread));

        // ---------- path rules (lexical only) ----------
        CheckPath("a/b.png", true, "a/b.png");
        CheckPath("assets\\sprites\\hero.png", true, "assets/sprites/hero.png");
        CheckPath("./a", false, null);
        CheckPath("../a", false, null);
        CheckPath("/abs", false, null);
        CheckPath("\\abs", false, null);
        CheckPath("C:/abs", false, null);
        CheckPath("C:rel", false, null);
        CheckPath("a//b", false, null);
        CheckPath("a/./b", false, null);
        CheckPath("a/b.", false, null);
        CheckPath("a/b ", false, null);
        CheckPath("CON/x", false, null);
        CheckPath("con.txt/x", false, null);
        CheckPath("a/b?c", false, null);
        CheckPath("a/b:c", false, null);
        CheckPath("", false, null);
        CheckPath(new string('a', 513), false, null);

        // ---------- no repair, byte length reporting ----------
        var bytesBefore = File.ReadAllBytes(Path.Combine(examples, "ntlmod-minimal.json"));
        var before = NtlmodManifestReader.ReadFile(Path.Combine(examples, "ntlmod-minimal.json"));
        var bytesAfter = File.ReadAllBytes(Path.Combine(examples, "ntlmod-minimal.json"));
        Check(bytesBefore.SequenceEqual(bytesAfter), "reader-does-not-modify-input", "bytes changed");
        Check(before.ByteLength == bytesBefore.Length, "reader-reports-byte-length", before.ByteLength + " vs " + bytesBefore.Length);

        Console.WriteLine("RESULT: " + (failures == 0 ? "OK" : "FAIL") + " checks=" + checks + " failures=" + failures);
        return failures == 0 ? 0 : 1;
    }

    private static void ValidateOk(NtlmodSchemaValidator validator, string examples, string name)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(examples, name)));
        var result = validator.Validate(node);
        Check(result is not null && result.IsValid && result.Issues.Count == 0, name + "-valid-clean", Detail(result));
    }

    private static void ValidateInvalid(NtlmodSchemaValidator validator, string examples, string name)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(examples, name)));
        var result = validator.Validate(node);
        Check(result is not null && !result.IsValid && result.Issues.Count > 0, name + "-invalid-with-issues", Detail(result));
        Check(result is not null && result.Issues.All(i => i.Keyword != "schema-invalid-without-details"), name + "-no-fallback", Detail(result));
    }

    private static void Refuse(string label, string text, string expected)
    {
        var validator = NtlmodSchemaValidator.FromText(text);
        Check(!validator.Available, "refuse-" + label + "-unavailable", validator.Error);
        Check(validator.Error is not null && validator.Error.Contains(expected, StringComparison.Ordinal), "refuse-" + label + "-reason", validator.Error);
    }

    private static void Expect(string examples, string name, int exit, string code, string layer)
    {
        var result = NtlmodManifestReader.ReadFile(Path.Combine(examples, name));
        Check(result.ExitCode == exit, name + "-exit-" + exit, Detail(result));
        Check(result.Diagnostics.Any(d => d.Code == code), name + "-code", Detail(result));
        Check(result.Diagnostics.Any(d => d.Code == code && d.Layer == layer), name + "-layer-" + layer, Detail(result));
    }

    private static void ExpectText(string label, string? text, int exit, string code)
    {
        var result = NtlmodManifestReader.ReadText(text, label);
        Check(result.ExitCode == exit, "text-" + label + "-exit-" + exit, Detail(result));
        Check(result.Diagnostics.Any(d => d.Code == code), "text-" + label + "-code", Detail(result));
    }

    private static void CheckRange(string rangeText, string versionText, bool expected)
    {
        var rangeOk = NtlmodVersionRange.TryParse(rangeText, out var range, out var rangeError);
        var versionOk = NtlmodSemVer.TryParse(versionText, out var version, out _);
        var allowed = rangeOk && versionOk && range.Allows(version);
        Check(rangeOk && versionOk && allowed == expected, "range-" + rangeText.Replace(" ", "_") + "-" + versionText, rangeError ?? ("allowed=" + allowed));
    }

    private static void CheckPath(string path, bool expected, string? expectedNormalized)
    {
        var ok = NtlmodManifestPathRules.TryNormalize(path, out var normalized, out var error);
        var label = "path-" + (path.Length > 24 ? path.Substring(0, 24) + "-len" + path.Length : path.Replace(" ", "_SP_").Replace("\\", "_BS_").Replace("/", "_S_"));
        Check(ok == expected, label + "-accepted-" + expected, error);
        if (expected && expectedNormalized is not null)
            Check(normalized == expectedNormalized, label + "-normalized", normalized);
    }

    private static void Check(bool ok, string label, string? detail = null)
    {
        checks++;
        if (!ok) failures++;
        var suffix = detail is null || detail.Length == 0 ? string.Empty : "  (" + detail + ")";
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label + suffix);
    }

    private static string Detail(NtlmodManifestReadResult result)
    {
        var codes = result.Diagnostics.Count == 0
            ? "none"
            : string.Join("; ", result.Diagnostics.Select(d => d.Layer + ":" + d.Code + (d.Pointer is null ? "" : "@" + d.Pointer)));
        return "exit=" + result.ExitCode + " schemaValid=" + result.SchemaValid + " errors=" + result.ErrorCount + " warnings=" + result.WarningCount + " codes=[" + codes + "]";
    }

    private static string Detail(NtlmodSchemaEvaluation? result)
    {
        if (result is null) return "null-evaluation";
        var issues = result.Issues.Count == 0 ? "none" : string.Join("; ", result.Issues.Select(i => i.Keyword + "@" + i.InstanceLocation));
        return "valid=" + result.IsValid + " issues=" + result.Issues.Count + " [" + issues + "]";
    }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ('dotnet : ' + $dotnet)
Write-Host ('repo   : ' + $repo)
Write-Host ('schema : ' + $schema)
Write-Host ('work   : ' + $work)

& $dotnet build $proj -c Release -v q
if ($LASTEXITCODE -ne 0) { Write-Host 'dotnet build failed' -ForegroundColor Red; exit 2 }

& $dotnet (Join-Path $work 'bin\Release\net9.0\ntlmod-manifest-test.dll') $repo
$runExit = $LASTEXITCODE
if (-not ($args -contains '-Keep')) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit $runExit
