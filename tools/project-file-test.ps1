# tools/project-file-test.ps1 - project.json byte-to-text + loading-slice tests (Task117-A / P2-R8).
#
# What it covers:
#   * ProjectFileReader.Decode: valid UTF-8, one leading UTF-8 BOM, double BOM, invalid UTF-8,
#     truncated/overlong sequences, UTF-16 LE/BE BOM, empty input, BOM-only input, whitespace text;
#   * ProjectFileReader.ReadText: real files with the same byte shapes, missing path;
#   * ProjectFileLoader.LoadText: schemaVersion normalization matrix, root kind, required fields,
#     value types, id/displayName shape, dataSource kind / custom source rule, mods, unknown fields,
#     duplicate keys (data only), comments/trailing commas, depth limit, 1-based error position;
#   * ProjectFileLoader.Load: recovery after a failed read (no static state left behind);
#   * P2-R9 additions: UTF-8 error offsets (bad continuation / out-of-range code point / surrogate),
#     explicit-null vs missing version, version overflow (no int.Parse), every optional field's
#     "present but null" shape, and real JSON Schema (Draft 2020-12) enforcement through the embedded
#     project.schema.json (a schema-only violation such as mods[].enabled being a string).
#
# What it does NOT cover (deliberately):
#   * the real CLI wiring (--project-check is exercised end-to-end by tools/project-check-e2e.ps1);
#   * Task121 project-wide semantic rules, dataSource probing, path safety (tools/project-context-test.ps1),
#     locks and write-back.
#
# Usage: powershell -ExecutionPolicy Bypass -File tools\project-file-test.ps1 [-Keep]
# Exit codes: 0 = all checks passed, 1 = a check failed, 2 = the environment is not usable.

param([switch]$Keep)

$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $toolsDir
$src = @(
    (Join-Path $repo 'builder\JsonText.cs'),
    (Join-Path $repo 'builder\ProjectFileReader.cs'),
    (Join-Path $repo 'builder\ProjectFileDocument.cs'),
    (Join-Path $repo 'builder\ProjectSchemaValidation.cs')
)
foreach ($f in $src) {
    if (-not (Test-Path -LiteralPath $f)) {
        Write-Host "SKIP: missing source file $f"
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
    $candidate = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnet = $candidate }
}
if (-not $dotnet) {
    Write-Host 'SKIP: dotnet SDK not found (PATH / %USERPROFILE%\.dotnet / C:\Program Files\dotnet)'
    exit 2
}

$work = Join-Path $env:TEMP ("ntl-project-file-test-" + $PID)
New-Item -ItemType Directory -Force -Path $work | Out-Null
$proj = Join-Path $work 'project-file-test.csproj'
$program = Join-Path $work 'Program.cs'

$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>project-file-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$($src[0])" Link="JsonText.cs" />
    <Compile Include="$($src[1])" Link="ProjectFileReader.cs" />
    <Compile Include="$($src[2])" Link="ProjectFileDocument.cs" />
    <Compile Include="$($src[3])" Link="ProjectSchemaValidation.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <EmbeddedResource Include="$repo\docs\contracts\schemas\project.schema.json"
                      LogicalName="Neutraled.Builder.Schemas.project.schema.json" />
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath $proj -Value $csproj -Encoding UTF8

$testSource = @'
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Neutraled.Builder;

internal static class TestHost
{
    private static int _checks;
    private static int _failures;
    private static string _work = "";

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok) { Console.WriteLine("PASS " + label); return; }
        _failures++;
        Console.WriteLine("FAIL " + label + (detail.Length > 0 ? " :: " + detail : ""));
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
    private static byte[] Bytes(params int[] values) => values.Select(v => (byte)v).ToArray();
    private static byte[] Cat(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var all = new byte[total];
        var at = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, all, at, p.Length); at += p.Length; }
        return all;
    }

    private static string Codes(ProjectFileLoadResult r) => string.Join(",", r.Diagnostics.Select(d => d.Code));
    private static ProjectDiagnostic? Diag(ProjectFileLoadResult r, string code) => r.Diagnostics.FirstOrDefault(d => d.Code == code);

    private const string Minimal = "{ \"schemaVersion\": \"1.0\", \"id\": \"demo\", \"displayName\": \"Demo\", \"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/Games/DELTARUNE\" } }";

    private static string WriteFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_work, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public static int Main()
    {
        _work = Path.Combine(Path.GetTempPath(), "ntl-project-file-test-host-" + Environment.ProcessId);
        Directory.CreateDirectory(_work);

        // ---- A. Decode: byte shapes ----
        var plain = ProjectFileReader.Decode(Utf8(Minimal));
        Check(plain.Ok && plain.Text == Minimal && !plain.WasEmptyFile, "decode/plain-utf8", plain.ErrorCode ?? "");

        var bom = ProjectFileReader.Decode(Cat(Bytes(0xEF, 0xBB, 0xBF), Utf8(Minimal)));
        Check(bom.Ok && bom.Text == Minimal, "decode/utf8-bom-stripped", bom.ErrorCode ?? "");

        var doubleBom = ProjectFileReader.Decode(Cat(Bytes(0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF), Utf8("{}")));
        Check(doubleBom.Ok && doubleBom.Text!.StartsWith("\uFEFF", StringComparison.Ordinal), "decode/double-bom-strips-one", doubleBom.Text ?? "null");

        var bad = ProjectFileReader.Decode(Bytes(0x7B, 0x80, 0x7D));
        Check(!bad.Ok && bad.ErrorCode == ProjectFileErrorCodes.Encoding && bad.ErrorByteOffset == 1, "decode/invalid-byte-offset", bad.ErrorCode + "@" + bad.ErrorByteOffset);

        var truncated = ProjectFileReader.Decode(Bytes(0xE4, 0xB8));
        Check(!truncated.Ok && truncated.ErrorCode == ProjectFileErrorCodes.Encoding, "decode/truncated-sequence", truncated.ErrorCode ?? "");

        var overlong = ProjectFileReader.Decode(Bytes(0xC0, 0x80));
        Check(!overlong.Ok && overlong.ErrorCode == ProjectFileErrorCodes.Encoding, "decode/overlong-rejected", overlong.ErrorCode ?? "");

        var utf16le = ProjectFileReader.Decode(Cat(Bytes(0xFF, 0xFE), Utf8("{}")));
        Check(!utf16le.Ok && utf16le.ErrorCode == ProjectFileErrorCodes.Encoding
              && (utf16le.ErrorMessage ?? "").Contains("UTF-16 LE", StringComparison.Ordinal), "decode/utf16-le-bom", utf16le.ErrorCode ?? "");

        var utf16be = ProjectFileReader.Decode(Cat(Bytes(0xFE, 0xFF), Utf8("{}")));
        Check(!utf16be.Ok && utf16be.ErrorCode == ProjectFileErrorCodes.Encoding
              && (utf16be.ErrorMessage ?? "").Contains("UTF-16 BE", StringComparison.Ordinal), "decode/utf16-be-bom", utf16be.ErrorCode ?? "");

        var empty = ProjectFileReader.Decode(Array.Empty<byte>());
        Check(empty.Ok && empty.Text == "" && empty.WasEmptyFile, "decode/empty-input", empty.ErrorCode ?? "");

        var bomOnly = ProjectFileReader.Decode(Bytes(0xEF, 0xBB, 0xBF));
        Check(!bomOnly.Ok && bomOnly.ErrorCode == ProjectFileErrorCodes.BomOnly, "decode/bom-only-is-not-empty", bomOnly.ErrorCode ?? "");

        var blank = ProjectFileReader.Decode(Utf8("  \r\n\t "));
        Check(blank.Ok && !blank.WasEmptyFile, "decode/whitespace-is-text", blank.ErrorCode ?? "");

        // ---- A2. Decode: UTF-8 error offsets (P2-R9 1.4) ----
        var badContinuation = ProjectFileReader.Decode(Bytes(0x7B, 0xC3, 0x28, 0x7D));
        Check(!badContinuation.Ok && badContinuation.ErrorCode == ProjectFileErrorCodes.Encoding
              && badContinuation.ErrorByteOffset == 2, "decode/bad-continuation-offset",
              badContinuation.ErrorCode + "@" + badContinuation.ErrorByteOffset);

        var outOfRange = ProjectFileReader.Decode(Bytes(0xF4, 0x90, 0x80, 0x80));
        Check(!outOfRange.Ok && outOfRange.ErrorCode == ProjectFileErrorCodes.Encoding
              && outOfRange.ErrorByteOffset == 0, "decode/code-point-out-of-range",
              outOfRange.ErrorCode + "@" + outOfRange.ErrorByteOffset);

        var surrogate = ProjectFileReader.Decode(Bytes(0xED, 0xA0, 0x80));
        Check(!surrogate.Ok && surrogate.ErrorCode == ProjectFileErrorCodes.Encoding
              && surrogate.ErrorByteOffset == 0, "decode/surrogate-rejected",
              surrogate.ErrorCode + "@" + surrogate.ErrorByteOffset);

        var bomThenInvalid = ProjectFileReader.Decode(Bytes(0xEF, 0xBB, 0xBF, 0x80));
        Check(!bomThenInvalid.Ok && bomThenInvalid.ErrorByteOffset == 3, "decode/bom-then-invalid-offset",
              bomThenInvalid.ErrorCode + "@" + bomThenInvalid.ErrorByteOffset);

        var internalBom = ProjectFileReader.Decode(Cat(Bytes(0x7B, 0x22, 0x61, 0x22, 0x3A), Bytes(0xEF, 0xBB, 0xBF), Bytes(0x7D)));
        Check(internalBom.Ok && internalBom.Text!.Contains('\uFEFF'), "decode/internal-bom-not-stripped",
              internalBom.ErrorCode ?? "ok");

        var onlyInvalidLead = ProjectFileReader.Decode(Bytes(0xF5, 0x80, 0x80, 0x80));
        Check(!onlyInvalidLead.Ok && onlyInvalidLead.ErrorByteOffset == 0, "decode/invalid-lead-offset",
              onlyInvalidLead.ErrorCode + "@" + onlyInvalidLead.ErrorByteOffset);

        // ---- B. LoadText: JSON text + structural subset ----
        var ok = ProjectFileLoader.LoadText(Minimal, 100, false);
        Check(ok.Ok && ok.ExitCode == 0 && ok.SchemaVersion == "1.0", "load/minimal-ok", Codes(ok) + " exit=" + ok.ExitCode);

        var missingVersion = ProjectFileLoader.LoadText("{ \"id\": \"demo\", \"displayName\": \"Demo\", \"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/G\" } }");
        Check(missingVersion.Ok && missingVersion.SchemaVersion == "1.0" && Diag(missingVersion, "nls-proj-version-missing")?.Severity == "warning",
              "load/version-missing-is-warning", Codes(missingVersion));

        var minor = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "1.3"));
        Check(minor.Ok && minor.SchemaVersion == "1.3" && Diag(minor, "nls-proj-version-minor-unknown")?.Severity == "warning",
              "load/version-minor-unknown", Codes(minor));

        var major = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "2.0"));
        Check(!major.Loadable && major.ExitCode == 3 && Diag(major, "nls-proj-version-unsupported")?.Severity == "error",
              "load/version-major-unsupported", Codes(major) + " exit=" + major.ExitCode);

        var legacy = ProjectFileLoader.LoadText(Minimal.Replace("\"schemaVersion\": \"1.0\"", "\"schemaVersion\": 1"));
        Check(legacy.Ok && legacy.SchemaVersion == "1.0" && Diag(legacy, "nls-proj-version-legacy")?.Severity == "info",
              "load/version-integer-1-legacy", Codes(legacy));

        var legacy2 = ProjectFileLoader.LoadText(Minimal.Replace("\"schemaVersion\": \"1.0\"", "\"schemaVersion\": 2"));
        Check(!legacy2.Loadable && Diag(legacy2, "nls-proj-version-malformed")?.Severity == "error",
              "load/version-integer-2-malformed", Codes(legacy2));

        var patch = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "1.0.0"));
        Check(!patch.Loadable && Diag(patch, "nls-proj-version-malformed")?.Severity == "error", "load/version-three-part-malformed", Codes(patch));

        var arrayRoot = ProjectFileLoader.LoadText("[1,2]");
        Check(!arrayRoot.Loadable && Diag(arrayRoot, "nls-proj-field-invalid")?.Severity == "error", "load/root-array-rejected", Codes(arrayRoot));

        var scalarRoot = ProjectFileLoader.LoadText("\"text\"");
        Check(!scalarRoot.Loadable && Diag(scalarRoot, "nls-proj-field-invalid")?.Severity == "error", "load/root-scalar-rejected", Codes(scalarRoot));

        var missingId = ProjectFileLoader.LoadText("{ \"displayName\": \"Demo\", \"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/G\" } }");
        Check(!missingId.Loadable && Diag(missingId, "nls-proj-required-field-missing")?.Pointer == "/id", "load/missing-id", Codes(missingId));

        var missingName = ProjectFileLoader.LoadText("{ \"id\": \"demo\", \"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/G\" } }");
        Check(!missingName.Loadable && Diag(missingName, "nls-proj-required-field-missing")?.Pointer == "/displayName", "load/missing-displayName", Codes(missingName));

        var missingSource = ProjectFileLoader.LoadText("{ \"id\": \"demo\", \"displayName\": \"Demo\" }");
        Check(!missingSource.Loadable && Diag(missingSource, "nls-proj-required-field-missing")?.Pointer == "/dataSource", "load/missing-dataSource", Codes(missingSource));

        var badId = ProjectFileLoader.LoadText(Minimal.Replace("\"demo\"", "\"Demo\""));
        Check(badId.ExitCode == 2 && Diag(badId, "nls-proj-id-invalid")?.Severity == "error", "load/id-uppercase-rejected", Codes(badId) + " exit=" + badId.ExitCode);

        var emptyName = ProjectFileLoader.LoadText(Minimal.Replace("\"Demo\"", "\"\""));
        Check(emptyName.ExitCode == 2 && Diag(emptyName, "nls-proj-field-invalid")?.Severity == "error", "load/displayName-empty", Codes(emptyName) + " exit=" + emptyName.ExitCode);

        var badSourceType = ProjectFileLoader.LoadText(Minimal.Replace("\"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/Games/DELTARUNE\" }", "\"dataSource\": []"));
        Check(!badSourceType.Loadable && Diag(badSourceType, "nls-proj-field-type")?.Pointer == "/dataSource", "load/dataSource-type", Codes(badSourceType));

        var badKind = ProjectFileLoader.LoadText(Minimal.Replace("\"kind\": \"custom\"", "\"kind\": \"epic\""));
        Check(badKind.ExitCode == 2 && Diag(badKind, "nls-proj-field-invalid")?.Pointer == "/dataSource/kind", "load/dataSource-kind-enum", Codes(badKind) + " exit=" + badKind.ExitCode);

        var customNoSource = ProjectFileLoader.LoadText("{ \"id\": \"demo\", \"displayName\": \"Demo\", \"dataSource\": { \"kind\": \"custom\" } }");
        Check(customNoSource.ExitCode == 2 && Diag(customNoSource, "nls-proj-field-invalid") != null, "load/custom-needs-a-source", Codes(customNoSource) + " exit=" + customNoSource.ExitCode);

        var modsNotArray = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"mods\": {} }");
        Check(modsNotArray.ExitCode == 2 && Diag(modsNotArray, "nls-proj-field-type")?.Pointer == "/mods", "load/mods-type", Codes(modsNotArray) + " exit=" + modsNotArray.ExitCode);

        var modPathMissing = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"mods\": [{}] }");
        Check(modPathMissing.ExitCode == 2 && Diag(modPathMissing, "nls-proj-required-field-missing")?.Pointer == "/mods/0/path", "load/mod-path-required", Codes(modPathMissing));

        var unknown = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"customField\": { \"x\": 1 } }");
        Check(unknown.Ok && unknown.Root!.AsObject().ContainsKey("customField"), "load/unknown-field-preserved", Codes(unknown));

        var duplicate = ProjectFileLoader.LoadText("{ \"id\": \"demo\", \"id\": \"demo2\", \"displayName\": \"Demo\", \"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/G\" } }");
        Check(duplicate.DuplicateKeyPaths.Contains("/id") && duplicate.Ok, "load/duplicate-keys-are-data", string.Join(";", duplicate.DuplicateKeyPaths));

        var comment = ProjectFileLoader.LoadText("{ /* c */ \"id\": \"demo\" }");
        Check(!comment.Loadable && Diag(comment, "nls-proj-json-malformed") != null, "load/comments-rejected", Codes(comment));

        var trailing = ProjectFileLoader.LoadText("{ \"id\": \"demo\", }");
        Check(!trailing.Loadable && Diag(trailing, "nls-proj-json-malformed") != null, "load/trailing-comma-rejected", Codes(trailing));

        var deep = new string('[', 70) + new string(']', 70);
        var deepResult = ProjectFileLoader.LoadText(deep);
        Check(!deepResult.Loadable, "load/depth-limit-70-rejected", Codes(deepResult));

        var position = ProjectFileLoader.LoadText("{ \"id\": , \"displayName\": \"Demo\" }");
        var malformed = Diag(position, "nls-proj-json-malformed");
        Check(malformed != null && malformed.Message.Contains("line 1", StringComparison.Ordinal), "load/error-position-1-based", malformed?.Message ?? "");

        // ---- B2. P2-R9 1.1/1.2: version missing vs null, overflow-safe comparison ----
        var nullVersion = ProjectFileLoader.LoadText(Minimal.Replace("\"schemaVersion\": \"1.0\"", "\"schemaVersion\": null"));
        Check(!nullVersion.Loadable && nullVersion.ExitCode == 3
              && Diag(nullVersion, "nls-proj-version-malformed")?.Severity == "error"
              && Diag(nullVersion, "nls-proj-version-missing") is null,
              "load/version-null-is-invalid-not-missing", Codes(nullVersion) + " exit=" + nullVersion.ExitCode);

        var zeroPadded = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "01.0"));
        Check(!zeroPadded.Loadable && Diag(zeroPadded, "nls-proj-version-malformed") != null, "load/version-leading-zero", Codes(zeroPadded));

        var emptyVersion = ProjectFileLoader.LoadText(Minimal.Replace("\"1.0\"", "\"\""));
        Check(!emptyVersion.Loadable && Diag(emptyVersion, "nls-proj-version-malformed") != null, "load/version-empty-string", Codes(emptyVersion));

        // 17 characters would be rejected by the length guard first; 16 characters reaches the
        // digit-string comparison, which must not parse into a fixed-width integer.
        var minorOverflow = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "1.99999999999999"));
        Check(minorOverflow.ExitCode == 0 && Diag(minorOverflow, "nls-proj-version-minor-unknown")?.Severity == "warning",
              "load/version-minor-overflow-no-crash", Codes(minorOverflow) + " exit=" + minorOverflow.ExitCode);

        var majorOverflow = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "99999999999999.0"));
        Check(!majorOverflow.Loadable && Diag(majorOverflow, "nls-proj-version-unsupported")?.Severity == "error",
              "load/version-major-overflow-unsupported", Codes(majorOverflow) + " exit=" + majorOverflow.ExitCode);

        var tooLong = ProjectFileLoader.LoadText(Minimal.Replace("1.0", "12345678901234567.0"));
        Check(!tooLong.Loadable && Diag(tooLong, "nls-proj-version-malformed") != null, "load/version-over-16-chars", Codes(tooLong));

        var numericFraction = ProjectFileLoader.LoadText(Minimal.Replace("\"schemaVersion\": \"1.0\"", "\"schemaVersion\": 1.5"));
        Check(!numericFraction.Loadable && Diag(numericFraction, "nls-proj-version-malformed") != null, "load/version-number-1-5", Codes(numericFraction));

        // ---- B3. P2-R9 1.3: explicit null vs missing for every field shape ----
        var nullName = ProjectFileLoader.LoadText(Minimal.Replace("\"Demo\"", "null"));
        Check(!nullName.Loadable && Diag(nullName, "nls-proj-field-type")?.Pointer == "/displayName",
              "load/null-displayName-is-type-error", Codes(nullName));

        var nullSource = ProjectFileLoader.LoadText(Minimal.Replace("\"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/Games/DELTARUNE\" }", "\"dataSource\": null"));
        Check(!nullSource.Loadable && Diag(nullSource, "nls-proj-field-type")?.Pointer == "/dataSource",
              "load/null-dataSource-is-type-error", Codes(nullSource));

        var nullKind = ProjectFileLoader.LoadText(Minimal.Replace("\"kind\": \"custom\"", "\"kind\": null"));
        Check(!nullKind.Loadable && Diag(nullKind, "nls-proj-field-type")?.Pointer == "/dataSource/kind",
              "load/null-kind-is-type-error", Codes(nullKind));

        var nullGameRoot = ProjectFileLoader.LoadText(Minimal.Replace("\"gameRoot\": \"D:/Games/DELTARUNE\"", "\"gameRoot\": null"));
        Check(!nullGameRoot.Loadable && Diag(nullGameRoot, "nls-proj-field-type")?.Pointer == "/dataSource/gameRoot",
              "load/null-gameRoot-is-type-error", Codes(nullGameRoot));

        var nullMods = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"mods\": null }");
        Check(nullMods.ExitCode == 2 && Diag(nullMods, "nls-proj-field-type")?.Pointer == "/mods",
              "load/null-mods-is-loadable-type-error", Codes(nullMods) + " exit=" + nullMods.ExitCode);

        var nullLanguageUnits = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"languageUnits\": null }");
        Check(nullLanguageUnits.ExitCode == 2 && Diag(nullLanguageUnits, "nls-proj-field-type")?.Pointer == "/languageUnits",
              "load/null-languageUnits-is-loadable-type-error", Codes(nullLanguageUnits) + " exit=" + nullLanguageUnits.ExitCode);

        var nullSettings = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"settings\": { \"autoDetectDataSource\": null } }");
        Check(nullSettings.ExitCode == 2 && Diag(nullSettings, "nls-proj-field-type")?.Pointer == "/settings/autoDetectDataSource",
              "load/null-autoDetect-is-loadable-type-error", Codes(nullSettings) + " exit=" + nullSettings.ExitCode);

        var nullModPath = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"mods\": [{ \"path\": null }] }");
        Check(nullModPath.ExitCode == 2 && Diag(nullModPath, "nls-proj-field-type")?.Pointer == "/mods/0/path"
              && Diag(nullModPath, "nls-proj-required-field-missing") is null,
              "load/null-mod-path-is-type-not-missing", Codes(nullModPath) + " exit=" + nullModPath.ExitCode);

        // ---- B4. P2-R9 2.1: the real JSON Schema (Draft 2020-12) is loaded and enforced ----
        Check(ProjectSchemaValidation.IsSchemaAvailable, "schema/embedded-resource-available", "");
        var schemaViolation = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"mods\": [{ \"path\": \"m\", \"enabled\": \"yes\" }] }");
        var violations = schemaViolation.Diagnostics.Where(d => d.Code == ProjectSchemaValidation.ViolationCode).ToArray();
        Check(schemaViolation.ExitCode == 2
              && violations.Length == 1
              && violations[0].Pointer == "/mods/0/enabled"
              && violations[0].Message.Contains("boolean", StringComparison.Ordinal),
              "schema/mods-enabled-string-rejected", Codes(schemaViolation) + " exit=" + schemaViolation.ExitCode);
        var schemaOk = ProjectFileLoader.LoadText(Minimal.TrimEnd('}') + ", \"mods\": [{ \"path\": \"m\", \"enabled\": true }] }");
        Check(schemaOk.ExitCode == 0 && Diag(schemaOk, ProjectSchemaValidation.ViolationCode) is null, "schema/mods-enabled-bool-ok", Codes(schemaOk));

        // A custom source with dataWin only is legal (contract 4.5 anyOf). The failed "required gameRoot"
        // branch of that anyOf must not be reported as a violation.
        var customDataWin = ProjectFileLoader.LoadText(Minimal.Replace(
            "\"dataSource\": { \"kind\": \"custom\", \"gameRoot\": \"D:/Games/DELTARUNE\" }",
            "\"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" }"));
        Check(customDataWin.ExitCode == 0
              && customDataWin.Diagnostics.All(d => d.Code != ProjectSchemaValidation.ViolationCode),
              "schema/custom-dataWin-only-has-no-noisy-required", Codes(customDataWin) + " exit=" + customDataWin.ExitCode);

        // ---- C. Real files through ReadText / Load ----
        var plainFile = WriteFile("plain.json", Utf8(Minimal));
        var fromPlain = ProjectFileLoader.Load(plainFile);
        Check(fromPlain.Ok && fromPlain.ByteLength == Utf8(Minimal).Length, "file/plain", Codes(fromPlain) + " bytes=" + fromPlain.ByteLength);

        var bomFile = WriteFile("bom.json", Cat(Bytes(0xEF, 0xBB, 0xBF), Utf8(Minimal)));
        var fromBom = ProjectFileLoader.Load(bomFile);
        Check(fromBom.Ok && fromBom.ByteLength == Utf8(Minimal).Length + 3, "file/utf8-bom", Codes(fromBom) + " bytes=" + fromBom.ByteLength);

        var badFile = WriteFile("bad.json", Bytes(0x7B, 0x80, 0x7D));
        var fromBad = ProjectFileLoader.Load(badFile);
        Check(!fromBad.Loadable && fromBad.Diagnostics[0].Code == ProjectFileErrorCodes.Encoding && fromBad.ExitCode == 3, "file/invalid-utf8", Codes(fromBad));

        var utf16File = WriteFile("utf16.json", Cat(Bytes(0xFF, 0xFE), Encoding.Unicode.GetBytes("{}")));
        var fromUtf16 = ProjectFileLoader.Load(utf16File);
        Check(!fromUtf16.Loadable && fromUtf16.Diagnostics[0].Code == ProjectFileErrorCodes.Encoding, "file/utf16-bom", Codes(fromUtf16));

        var emptyFile = WriteFile("empty.json", Array.Empty<byte>());
        var fromEmpty = ProjectFileLoader.Load(emptyFile);
        Check(!fromEmpty.Loadable && fromEmpty.WasEmptyFile && Diag(fromEmpty, "nls-proj-json-malformed") != null, "file/empty-is-unloadable", Codes(fromEmpty));

        var bomOnlyFile = WriteFile("bom-only.json", Bytes(0xEF, 0xBB, 0xBF));
        var fromBomOnly = ProjectFileLoader.Load(bomOnlyFile);
        Check(!fromBomOnly.Loadable && fromBomOnly.Diagnostics[0].Code == ProjectFileErrorCodes.BomOnly, "file/bom-only", Codes(fromBomOnly));

        var missing = ProjectFileLoader.Load(Path.Combine(_work, "does-not-exist.json"));
        Check(!missing.Loadable && missing.Diagnostics[0].Code == ProjectFileErrorCodes.IoRead, "file/missing", Codes(missing));

        // recovery: a failed load leaves no static state behind
        var recovered = ProjectFileLoader.Load(plainFile);
        Check(recovered.Ok && recovered.SchemaVersion == "1.0", "file/recovery-after-failure", Codes(recovered));

        // ---- D. the loaded model keeps the raw values that later stages own ----
        var model = ProjectFileLoader.LoadText(Minimal);
        var rootObject = model.Root!.AsObject();
        Check(rootObject["schemaVersion"]!.GetValue<string>() == "1.0", "load/root-keeps-raw-schemaVersion", "");
        Check(rootObject["dataSource"]!.AsObject()["kind"]!.GetValue<string>() == "custom", "load/root-keeps-dataSource", "");

        // ---- report ----
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        try { Directory.Delete(_work, true); } catch { }
        return _failures == 0 ? 0 : 1;
    }
}
'@
Set-Content -LiteralPath $program -Value $testSource -Encoding UTF8

Write-Host "dotnet: $dotnet"
Write-Host "work: $work"
$output = & $dotnet run --project $proj -c Release --nologo 2>&1
$code = $LASTEXITCODE
$output | ForEach-Object { Write-Host $_ }

$resultLine = ($output | Where-Object { $_ -match '^RESULT: ' } | Select-Object -Last 1)
if ($code -ne 0 -or $resultLine -notmatch 'RESULT: OK checks=(\d+) failures=0') {
    Write-Host "PROJECT-FILE TEST FAILED (exit=$code)"
    if (-not $Keep) { Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue }
    exit 1
}

Write-Host "PASSED: $resultLine"
if (-not $Keep) { Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue }
exit 0
