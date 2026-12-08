# LanguageUnit candidate implementation slice tests (Task118 / P2-R8).
# Links builder/LanguageUnit.cs and builder/JsonText.cs into an isolated console harness.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\language-unit-test.ps1 [-Keep]
# Exit codes: 0 all checks passed, 1 failures, 2 environment not satisfied.

param([switch]$Keep)

$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $toolsDir
$srcLu = Join-Path $repo 'builder\LanguageUnit.cs'
$srcJson = Join-Path $repo 'builder\JsonText.cs'
foreach ($f in @($srcLu, $srcJson)) {
    if (-not (Test-Path -LiteralPath $f)) { Write-Host "missing source: $f"; exit 2 }
}

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $user = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $user) { $dotnet = $user }
}
if (-not $dotnet) {
    $machine = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $machine) { $dotnet = $machine }
}
if (-not $dotnet) { Write-Host 'dotnet not found'; exit 2 }

$work = Join-Path $env:TEMP ('ntl-language-unit-test-' + $PID)
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null

$proj = Join-Path $work 'language-unit-test.csproj'
$programPath = Join-Path $work 'Program.cs'

$csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>language-unit-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__LU__" Link="LanguageUnit.cs" />
    <Compile Include="__JSON__" Link="JsonText.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
$csproj = $csproj.Replace('__LU__', $srcLu).Replace('__JSON__', $srcJson)
Set-Content -LiteralPath $proj -Value $csproj -Encoding UTF8

$programText = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Neutraled.Builder;

internal static class Program
{
    private static int checks;
    private static int failures;

    private static void Check(bool ok, string label, string detail = "")
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label + (detail.Length > 0 ? " | " + detail : ""));
    }

    private const string Example = """
{
  "schemaVersion": "nls-language-unit/0.1.0-proposed",
  "unitId": "builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}",
  "domain": "builder.source",
  "key": "\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}",
  "sourceLocale": "zh",
  "sourceText": "\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}",
  "sourceFingerprint": { "algorithm": "sha256", "value": "ad8e035448eed20f491dd6c807a6d3d29cee428c53557231f0bfa5531c19f87e" },
  "targets": {
    "en": {
      "text": "Language pack not found: {0}",
      "state": "translated",
      "revision": 1,
      "provenance": { "origin": "human", "author": "test", "date": "2026-12-08", "tool": "manual", "sourcePack": "core" }
    },
    "ja": { "text": "\u8a00\u8a9e\u30d1\u30c3\u30b1\u30fc\u30b8\u304c\u898b\u3064\u304b\u308a\u307e\u305b\u3093: {0}", "state": "same-as-source" }
  },
  "context": { "file": "reports/example.json", "pointer": "/map" },
  "notes": null
}
""";

    private static string WithTargets(string targetsJson)
    {
        return "{\"schemaVersion\":\"nls-language-unit/0.1.0-proposed\",\"unitId\":\"builder.source:k\"," +
               "\"domain\":\"builder.source\",\"key\":\"k\",\"sourceLocale\":\"zh\",\"sourceText\":\"s\"," +
               "\"targets\":" + targetsJson + "}";
    }

    public static int Main()
    {
        // 1. Example record parses.
        LanguageUnitReadResult parsed = LanguageUnitJson.Read(Example);
        Check(parsed.Ok && parsed.Unit != null, "example-parses", parsed.ErrorCode ?? "");
        LanguageUnit unit = parsed.Unit!;
        Check(unit.Id.Domain == "builder.source" && unit.Id.Key == "\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}", "example-unitid");
        Check(unit.Targets.Count == 2 && unit.Targets["en"].State == "translated" && unit.Targets["en"].Revision == 1, "example-targets");
        Check(unit.Targets["en"].Provenance != null && unit.Targets["en"].Provenance!.SourcePack == "core", "example-provenance");
        Check(unit.Context != null && unit.Context!.Pointer == "/map" && unit.Notes == null, "example-context-notes");

        // 2. unitId round-trip and first-colon splitting.
        Check(LanguageUnitId.TryParse("builder.source:a:b: {0}", out LanguageUnitId colonId) && colonId.Key == "a:b: {0}", "unitid-first-colon", colonId.ToString());
        Check(LanguageUnitId.TryParse("builder.source:k", out LanguageUnitId rt) && rt.Full == "builder.source:k" && rt.Domain == "builder.source" && rt.Key == "k", "unitid-roundtrip");

        // 3. Rejection matrix.
        string[] badIds = { "", "nocolon", ":k", "builder.source:", "Builder.Source:k", "builder.source :k" };
        int rejected = badIds.Count(x => !LanguageUnitId.TryParse(x, out _));
        Check(rejected == badIds.Length, "unitid-rejection-matrix", rejected + "/" + badIds.Length);

        // 4. Identity stability across locales and text edits.
        string a = WithTargets("""{ "en": { "text": "one", "state": "translated" } }""");
        string b = WithTargets("""{ "en": { "text": "two", "state": "translated" }, "ja": { "text": "x", "state": "missing" } }""");
        LanguageUnitReadResult ra = LanguageUnitJson.Read(a);
        LanguageUnitReadResult rb = LanguageUnitJson.Read(b);
        Check(ra.Ok && rb.Ok && ra.Unit!.Id == rb.Unit!.Id, "identity-stable-across-locales");

        // 5. Fingerprint formulas: fixed vector + distinct text formula.
        SourceFingerprint exampleFp = SourceFingerprint.Compute("builder.source", "\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}", "ignored", SourceFingerprintFormulas.UnitIdSha256);
        Check(exampleFp.Value == "ad8e035448eed20f491dd6c807a6d3d29cee428c53557231f0bfa5531c19f87e", "fingerprint-example-vector", exampleFp.Value);
        SourceFingerprint textFp = SourceFingerprint.Compute("builder.source", "k", "s", SourceFingerprintFormulas.DomainKeyTextSha256);
        Check(SourceFingerprint.IsValidValue(textFp.Value) && textFp.Value != exampleFp.Value, "fingerprint-text-formula-provisional", textFp.Value);
        Check(SourceFingerprint.IsValidValue("ad8e035448eed20f491dd6c807a6d3d29cee428c53557231f0bfa5531c19f87e") && !SourceFingerprint.IsValidValue("AD8E") && !SourceFingerprint.IsValidValue(null), "fingerprint-validation");

        // 6. Six states round-trip; empty state rejected.
        foreach (string state in LanguageUnitStates.KnownStates)
        {
            string json = WithTargets("{\"en\":{\"text\":\"t\",\"state\":\"" + state + "\"}}");
            LanguageUnitReadResult r = LanguageUnitJson.Read(json);
            Check(r.Ok && r.Unit!.Targets["en"].State == state, "state-roundtrip-" + state, r.ErrorCode ?? "");
        }
        LanguageUnitReadResult emptyState = LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "" } }"""));
        Check(!emptyState.Ok && emptyState.ErrorCode == LanguageUnitErrorCodes.StateInvalid, "state-empty-rejected", emptyState.ErrorCode ?? "");

        // 7. Unknown fields preserved through serialize.
        string unknownJson = WithTargets("""{ "en": { "text": "t", "state": "translated", "x-note": { "a": 1 } } }""");
        LanguageUnitReadResult ru = LanguageUnitJson.Read(unknownJson);
        Check(ru.Ok, "unknown-field-parses", ru.ErrorCode ?? "");
        string reserialized = LanguageUnitJson.Serialize(ru.Unit!);
        Check(reserialized.Contains("\"x-note\"") && reserialized.Contains("\"a\": 1"), "unknown-field-preserved");
        Check(ru.Issues.Any(i => i.Code == LanguageUnitErrorCodes.UnknownField), "unknown-field-issue");

        // 8. Serialization style: JSON text only, stable, no BOM, newline at end.
        string s1 = LanguageUnitJson.Serialize(parsed.Unit!);
        string s2 = LanguageUnitJson.Serialize(parsed.Unit!);
        Check(s1.Length > 0 && s1[0] == '{' && !s1.StartsWith("\uFEFF", StringComparison.Ordinal), "serialize-json-object");
        Check(s1.StartsWith("{", StringComparison.Ordinal) && s1.EndsWith("\n", StringComparison.Ordinal), "serialize-trim-no-bom-newline");
        Check(s1 == s2, "serialize-stable");
        Check(s1.Contains("\"schemaVersion\"") && s1.Contains("\"unitId\"") && s1.Contains("\"sourceFingerprint\""), "serialize-camelcase");
        LanguageUnitReadResult roundtrip = LanguageUnitJson.Read(s1);
        Check(roundtrip.Ok && roundtrip.Unit!.Id == unit.Id && roundtrip.Unit.SourceText == unit.SourceText, "serialize-read-roundtrip");

        // 9. Missing semantics: state missing with empty text is valid; provenance absent is fine.
        LanguageUnitReadResult missing = LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "", "state": "missing" } }"""));
        Check(missing.Ok, "missing-state-empty-text-valid", missing.ErrorCode ?? "");

        // 10. notes null and empty provenance round-trip.
        string nullNotes = WithTargets("""{ "en": { "text": "t", "state": "translated", "provenance": {} } }""");
        nullNotes = nullNotes.Substring(0, nullNotes.Length - 1) + ", \"notes\": null }";
        LanguageUnitReadResult rn = LanguageUnitJson.Read(nullNotes);
        Check(rn.Ok && rn.Unit!.Notes == null && rn.Unit.Targets["en"].Provenance != null, "notes-null-empty-provenance");
        Check(LanguageUnitJson.Serialize(rn.Unit!).Contains("\"notes\": null"), "notes-null-serialized");

        // 11. Version behavior (string compare only; no normalization here).
        string v9 = Example.Replace("nls-language-unit/0.1.0-proposed", "nls-language-unit/9.0.0");
        Check(LanguageUnitJson.Read(v9).ErrorCode == LanguageUnitErrorCodes.SchemaVersionUnsupported, "version-9-rejected");
        string missingVersion = Example.Replace("\"schemaVersion\": \"nls-language-unit/0.1.0-proposed\",", "");
        Check(LanguageUnitJson.Read(missingVersion).ErrorCode == LanguageUnitErrorCodes.SchemaVersionMissing, "version-missing-rejected");

        // 12. Robustness: many targets, long key, U+FEFF inside a string value.
        var many = new StringBuilder("{");
        for (int i = 0; i < 2000; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("\"l").Append(i).Append("\": { \"text\": \"t\", \"state\": \"translated\" }");
        }
        many.Append('}');
        LanguageUnitReadResult rmany = LanguageUnitJson.Read(WithTargets(many.ToString()));
        Check(rmany.Ok && rmany.Unit!.Targets.Count == 2000, "robust-2000-targets", rmany.ErrorCode ?? "");
        string longKey = new string('k', 1000);
        string longKeyJson = Example.Replace("\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}", longKey);
        Check(LanguageUnitJson.Read(longKeyJson).Ok, "robust-long-key");
        string feffInText = WithTargets("""{ "en": { "text": "pre\uFEFFpost", "state": "translated" } }""");
        Check(LanguageUnitJson.Read(feffInText).Ok, "robust-feff-inside-text");

        // 13. context validation.
        Check(LanguageUnitJson.Read(Example.Replace("\"file\": \"reports/example.json\"", "\"file\": \"C:/tmp/example.json\"")).ErrorCode == LanguageUnitErrorCodes.ContextInvalid, "context-absolute-file-rejected");
        Check(LanguageUnitJson.Read(Example.Replace("\"pointer\": \"/map\"", "\"pointer\": \"map\"")).ErrorCode == LanguageUnitErrorCodes.ContextInvalid, "context-pointer-rejected");

        // 14. domain/key mismatch.
        Check(LanguageUnitJson.Read(Example.Replace(@"""key"": ""\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""", @"""key"": ""other""")).ErrorCode == LanguageUnitErrorCodes.KeyMismatch, "key-mismatch-rejected");
        Check(LanguageUnitJson.Read(Example.Replace(@"builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}", "builder.unknown:x")).ErrorCode == LanguageUnitErrorCodes.DomainUnknown, "unknown-domain-rejected");
        Check(LanguageUnitJson.Read(Example.Replace(@"builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}", "builder..source:x")).ErrorCode == LanguageUnitErrorCodes.DomainUnknown, "double-dot-domain-unknown");

        Console.WriteLine("RESULT: " + (failures == 0 ? "OK" : "FAIL") + " checks=" + checks + " failures=" + failures);
        return failures == 0 ? 0 : 1;
    }
}

'@
Set-Content -LiteralPath $programPath -Value $programText -Encoding UTF8

Push-Location $work
try {
    & $dotnet run --project $proj -c Release --nologo
    $code = $LASTEXITCODE
} finally {
    Pop-Location
}

if (-not $Keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
else { Write-Host "kept: $work" }
if ($code -eq 0) { Write-Host 'PASSED'; exit 0 }
Write-Host ('FAILED exit=' + $code)
exit 1
