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

        // 15. Fingerprint formula hardening: two explicit formulas, no default formula.
        string? fpError;
        bool fpUnitOk = SourceFingerprint.TryCompute("builder.source", "k", "s", SourceFingerprintFormulas.UnitIdSha256, out SourceFingerprint? fpUnit, out fpError);
        Check(fpUnitOk && fpUnit != null && fpUnit.Value == SourceFingerprint.Compute("builder.source", "k", "s", SourceFingerprintFormulas.UnitIdSha256).Value, "fingerprint-trycompute-unitid-matches", fpError ?? "");
        bool fpTextOk = SourceFingerprint.TryCompute("builder.source", "k", "s", SourceFingerprintFormulas.DomainKeyTextSha256, out SourceFingerprint? fpText, out fpError);
        Check(fpTextOk && fpText != null && fpText.Value == SourceFingerprint.Compute("builder.source", "k", "s", SourceFingerprintFormulas.DomainKeyTextSha256).Value, "fingerprint-trycompute-text-matches", fpError ?? "");
        bool fpNullOk = SourceFingerprint.TryCompute("builder.source", "k", "s", null, out SourceFingerprint? fpNull, out fpError);
        Check(!fpNullOk && fpNull == null && fpError == LanguageUnitErrorCodes.FingerprintFormulaUnknown, "fingerprint-trycompute-null-formula-rejected", fpError ?? "");
        bool fpBogusOk = SourceFingerprint.TryCompute("builder.source", "k", "s", "sha1", out SourceFingerprint? fpBogus, out fpError);
        Check(!fpBogusOk && fpBogus == null && fpError == LanguageUnitErrorCodes.FingerprintFormulaUnknown, "fingerprint-trycompute-unknown-formula-rejected", fpError ?? "");
        string formulaThrowCode = "none";
        try { SourceFingerprint.Compute("builder.source", "k", "s", null!); }
        catch (LanguageUnitFormulaException ex) { formulaThrowCode = ex.Code; }
        Check(formulaThrowCode == LanguageUnitErrorCodes.FingerprintFormulaUnknown, "fingerprint-compute-null-formula-throws-code", formulaThrowCode);
        string formulaUnknownThrowCode = "none";
        try { SourceFingerprint.Compute("builder.source", "k", "s", "sha1"); }
        catch (LanguageUnitFormulaException ex) { formulaUnknownThrowCode = ex.Code; }
        Check(formulaUnknownThrowCode == LanguageUnitErrorCodes.FingerprintFormulaUnknown, "fingerprint-compute-unknown-formula-throws-code", formulaUnknownThrowCode);
        Check(SourceFingerprintFormulas.IsKnown(SourceFingerprintFormulas.UnitIdSha256) && SourceFingerprintFormulas.IsKnown(SourceFingerprintFormulas.DomainKeyTextSha256) && !SourceFingerprintFormulas.IsKnown(null) && !SourceFingerprintFormulas.IsKnown(SourceFingerprintFormulas.UnitIdSha256.ToUpperInvariant()) && SourceFingerprintFormulas.KnownFormulas.Count == 2, "fingerprint-formula-registry");
        int computeOverloads = typeof(SourceFingerprint).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Count(m => m.Name == "Compute" && m.GetParameters().Length == 3);
        Check(computeOverloads == 0, "fingerprint-compute-requires-formula-argument", "three-arg-overloads=" + computeOverloads);
        bool fpDomainOk = SourceFingerprint.TryCompute("", "k", "s", SourceFingerprintFormulas.UnitIdSha256, out _, out fpError);
        Check(!fpDomainOk && fpError == LanguageUnitErrorCodes.DomainUnknown, "fingerprint-trycompute-empty-domain", fpError ?? "");
        bool fpKeyOk = SourceFingerprint.TryCompute("builder.source", "", "s", SourceFingerprintFormulas.UnitIdSha256, out _, out fpError);
        Check(!fpKeyOk && fpError == LanguageUnitErrorCodes.KeyInvalid, "fingerprint-trycompute-empty-key", fpError ?? "");
        bool fpTextNullOk = SourceFingerprint.TryCompute("builder.source", "k", null, SourceFingerprintFormulas.UnitIdSha256, out _, out fpError);
        Check(!fpTextNullOk && fpError == LanguageUnitErrorCodes.SourceTextInvalid, "fingerprint-trycompute-null-text", fpError ?? "");

        // 16. Unknown-field fidelity: nested objects, arrays, raw number text, duplicate keys.
        string richUnknown = WithTargets("""{ "en": { "text": "t", "state": "translated", "x-obj": { "nested": { "deep": true } }, "x-arr": [1, 2, 3], "x-num": 1.50 } }""");
        LanguageUnitReadResult richRead = LanguageUnitJson.Read(richUnknown);
        Check(richRead.Ok, "unknown-rich-parses", richRead.ErrorCode ?? "");
        string richJson = LanguageUnitJson.Serialize(richRead.Unit!);
        Check(richJson.Contains("\"x-obj\"") && richJson.Contains("\"deep\": true") && richJson.Contains("\"x-arr\"") && richJson.Contains("\"x-num\": 1.50"), "unknown-rich-preserved");
        LanguageUnitReadResult richAgain = LanguageUnitJson.Read(richJson);
        Check(richAgain.Ok && LanguageUnitJson.Serialize(richAgain.Unit!) == richJson, "unknown-serialize-read-serialize-byte-stable", richAgain.ErrorCode ?? "");
        LanguageUnitReadResult richSecond = LanguageUnitJson.Read(richUnknown);
        Check(richSecond.Ok && LanguageUnitJson.Serialize(richSecond.Unit!) == richJson, "unknown-reserialize-deterministic-across-parses");
        string dupUnknown = WithTargets("""{ "en": { "text": "t", "state": "translated", "x-dup": 1, "x-dup": 2 } }""");
        LanguageUnitReadResult dupRead = LanguageUnitJson.Read(dupUnknown);
        Check(dupRead.Ok && dupRead.DuplicateKeyPaths.Count == 1 && dupRead.DuplicateKeyPaths[0] == "/targets/en/x-dup", "duplicate-key-path-recorded", string.Join(",", dupRead.DuplicateKeyPaths));
        Check(dupRead.Issues.Any(i => i.Code == LanguageUnitErrorCodes.JsonDuplicateKey), "duplicate-key-issue");
        string dupJson = LanguageUnitJson.Serialize(dupRead.Unit!);
        Check(dupJson.Contains("\"x-dup\": 2") && !dupJson.Contains("\"x-dup\": 1"), "duplicate-key-last-wins-serialized");

        // 17. Target ordering, duplicate locale diagnostics, strict provenance typing.
        LanguageUnitReadResult orderedTargets = LanguageUnitJson.Read(WithTargets("""{ "ja": { "text": "j", "state": "translated" }, "en": { "text": "e", "state": "translated" }, "ko": { "text": "k", "state": "translated" } }"""));
        Check(orderedTargets.Ok, "targets-order-parses", orderedTargets.ErrorCode ?? "");
        string orderedJson = LanguageUnitJson.Serialize(orderedTargets.Unit!);
        int jaIndex = orderedJson.IndexOf("\"ja\"", StringComparison.Ordinal);
        int enIndex = orderedJson.IndexOf("\"en\"", StringComparison.Ordinal);
        int koIndex = orderedJson.IndexOf("\"ko\"", StringComparison.Ordinal);
        Check(jaIndex >= 0 && enIndex > jaIndex && koIndex > enIndex, "targets-order-preserved", jaIndex + "," + enIndex + "," + koIndex);
        LanguageUnitReadResult dupLocale = LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "a", "state": "translated" }, "EN": { "text": "b", "state": "translated" } }"""));
        Check(!dupLocale.Ok && dupLocale.ErrorCode == LanguageUnitErrorCodes.TargetLocaleDuplicate, "targets-duplicate-locale-case-fold-rejected", dupLocale.ErrorCode ?? "");
        Check(LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "translated", "provenance": { "author": 42 } } }""")).ErrorCode == LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance-author-number-rejected");
        Check(LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "translated", "provenance": { "date": ["2026-12-08"] } } }""")).ErrorCode == LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance-date-array-rejected");
        Check(LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "translated", "provenance": { "tool": null } } }""")).ErrorCode == LanguageUnitErrorCodes.ProvenanceFieldInvalid, "provenance-tool-null-rejected");
        Check(LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "translated", "provenance": null } }""")).ErrorCode == LanguageUnitErrorCodes.TargetInvalid, "provenance-null-object-rejected");

        // 18. Abnormal inputs: fingerprint shape, locale normalization, revisions, notes, unitId whitespace, domain case.
        Check(LanguageUnitJson.Read(Example.Replace("ad8e035448eed20f491dd6c807a6d3d29cee428c53557231f0bfa5531c19f87e", "AD8E035448EED20F491DD6C807A6D3D29CEE428C53557231F0BFA5531C19F87E")).ErrorCode == LanguageUnitErrorCodes.FingerprintInvalid, "fingerprint-uppercase-rejected");
        Check(LanguageUnitJson.Read(Example.Replace("ad8e035448eed20f491dd6c807a6d3d29cee428c53557231f0bfa5531c19f87e", "ad8e0354")).ErrorCode == LanguageUnitErrorCodes.FingerprintInvalid, "fingerprint-short-rejected");
        string upperLocale = Example.Replace("\"sourceLocale\": \"zh\"", "\"sourceLocale\": \"ZH\"").Replace("\"en\"", "\"EN\"").Replace("\"ja\"", "\"JA\"");
        LanguageUnitReadResult upperRead = LanguageUnitJson.Read(upperLocale);
        Check(upperRead.Ok && upperRead.Unit!.SourceLocale == "zh" && upperRead.Unit.Targets.ContainsKey("en") && upperRead.Unit.Targets.ContainsKey("ja"), "locale-uppercase-normalized", upperRead.ErrorCode ?? "");
        Check(LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "translated", "revision": -1 } }""")).ErrorCode == LanguageUnitErrorCodes.RevisionInvalid, "revision-negative-rejected");
        Check(LanguageUnitJson.Read(WithTargets("""{ "en": { "text": "t", "state": "translated", "revision": 2147483648 } }""")).ErrorCode == LanguageUnitErrorCodes.RevisionInvalid, "revision-over-int-rejected");
        string notesNumberJson = WithTargets("""{ "en": { "text": "t", "state": "translated" } }""");
        notesNumberJson = notesNumberJson.Substring(0, notesNumberJson.Length - 1) + ", \"notes\": 42 }";
        Check(LanguageUnitJson.Read(notesNumberJson).ErrorCode == LanguageUnitErrorCodes.NotesInvalid, "notes-number-rejected");
        Check(LanguageUnitJson.Read(Example.Replace(@"""unitId"": ""builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""", @"""unitId"": "" builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""")).ErrorCode == LanguageUnitErrorCodes.UnitIdInvalid, "unitid-leading-space-rejected");
        LanguageUnitReadResult trailingSpace = LanguageUnitJson.Read(Example.Replace(@"""unitId"": ""builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""", @"""unitId"": ""builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0} """));
        Check(!trailingSpace.Ok && (trailingSpace.ErrorCode == LanguageUnitErrorCodes.UnitIdInvalid || trailingSpace.ErrorCode == LanguageUnitErrorCodes.KeyMismatch), "unitid-trailing-space-rejected", trailingSpace.ErrorCode ?? "");
        Check(LanguageUnitJson.Read(Example.Replace(@"""unitId"": ""builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""", @"""unitId"": ""builder.source:""")).ErrorCode == LanguageUnitErrorCodes.UnitIdInvalid, "unitid-empty-key-rejected");
        Check(LanguageUnitJson.Read(Example.Replace(@"""unitId"": ""builder.source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""", @"""unitId"": ""Builder.Source:\u627e\u4e0d\u5230\u8bed\u8a00\u5305: {0}""")).ErrorCode == LanguageUnitErrorCodes.UnitIdInvalid, "unitid-domain-uppercase-rejected");
        var deepOpen = new StringBuilder();
        for (int i = 0; i < 200; i++) deepOpen.Append('[');
        var deepClose = new StringBuilder();
        for (int i = 0; i < 200; i++) deepClose.Append(']');
        string deepJson = WithTargets("{\"en\":{\"text\":\"t\",\"state\":\"translated\",\"x-deep\":" + deepOpen.ToString() + deepClose.ToString() + "}}");
        Check(LanguageUnitJson.Read(deepJson).ErrorCode == LanguageUnitErrorCodes.JsonSyntax, "json-depth-over-limit-rejected");

        // 19. Serialization bytes: UTF-8 without BOM, trailing newline, deterministic output.
        byte[] exampleUtf8 = LanguageUnitJson.SerializeUtf8(unit);
        bool hasBom = exampleUtf8.Length >= 3 && exampleUtf8[0] == 0xEF && exampleUtf8[1] == 0xBB && exampleUtf8[2] == 0xBF;
        Check(!hasBom, "serialize-utf8-no-bom");
        Check(Encoding.UTF8.GetString(exampleUtf8) == LanguageUnitJson.Serialize(unit), "serialize-utf8-matches-string");
        Check(exampleUtf8.Length > 0 && exampleUtf8[exampleUtf8.Length - 1] == (byte)'\n', "serialize-utf8-trailing-newline");
        Check(LanguageUnitJson.Serialize(unit) == LanguageUnitJson.Serialize(unit), "serialize-deterministic-repeat");
        LanguageUnitReadResult exampleRoundtrip = LanguageUnitJson.Read(LanguageUnitJson.Serialize(unit));
        Check(exampleRoundtrip.Ok && LanguageUnitJson.Serialize(exampleRoundtrip.Unit!) == LanguageUnitJson.Serialize(unit), "serialize-example-roundtrip-stable");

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
