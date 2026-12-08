<#
Read-only regression for the P2-R9 unified NLS IR (Task128, with Task129-134 entry points).

Coverage:
  - determinism: repeated Serialize on one document and Serialize after two independent
    frontend->IR mapping runs produce byte-identical JSON; fixed top-level and per-unit key
    order, two-space indentation, '\n' newlines, inline span objects, trailing newline;
  - round-trip: Deserialize(Serialize(doc)) preserves language/sourceFile/unit count/kind/name/
    value/attributes/spans/diagnostics; attributes sorted by ordinal; JSON escaping and unicode;
    null name/value; empty document;
  - reader tolerance: unknown top-level and unit fields ignored, node language falls back to the
    document language, unknown format/version/kind/severity and malformed JSON raise
    NlsIrFormatException, null arguments raise ArgumentNullException;
  - validator: clean mapped document validates clean; unknown kind, unset span, inverted span,
    missing name and nesting depth > 200 are reported with kebab-case codes; depth 10 passes;
  - walker: pre-order traversal, CountUnits/Enumerate/FindFirst/MaxDepth consistency, document
    traversal across two roots, null visitor/unit handling;
  - cross-language mapping: GML vs Lua kind sets differ (Lua nil vs GML binary), NTL command and
    Dialogue speaker units map; every NlsIrKind id round-trips through TryParse.

This test links ONLY builder\Nls*.cs (BCL-only). Temp artifacts live in
%TEMP%\ntl-nls-ir-test-*; nothing is written to the repository.

Usage: powershell -ExecutionPolicy Bypass -File tools\nls-ir-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$srcRoot = Join-Path $repo 'builder'
$work = Join-Path $env:TEMP ('ntl-nls-ir-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $srcRoot)) { Write-Host ('missing ' + $srcRoot) -ForegroundColor Red; exit 2 }
$sources = @(Get-ChildItem -Path $srcRoot -Filter 'Nls*.cs' -File | Sort-Object Name)
if ($sources.Count -lt 7) { Write-Host ('expected at least 7 builder\Nls*.cs files, found ' + $sources.Count) -ForegroundColor Red; exit 2 }

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd -and $cmd.Source) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $userDotnet) { $dotnet = $userDotnet }
}
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnet)) { Write-Host ('dotnet not found: ' + $dotnet) -ForegroundColor Red; exit 2 }

if (-not (Test-Path -LiteralPath $work)) { New-Item -ItemType Directory -Force -Path $work | Out-Null }

$srcRootXml = $srcRoot.Replace('&', '&amp;')
$proj = Join-Path $work 'nls-ir-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>nls-ir-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__SRCROOT__\Nls*.cs" Link="%(Filename)%(Extension)" />
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
[System.IO.File]::WriteAllText($proj, $projText.Replace('__SRCROOT__', $srcRootXml), (New-Object System.Text.UTF8Encoding($false)))
[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), @'
using System;
using System.Collections.Generic;
using System.Linq;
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
            Console.WriteLine("[PASS] " + label);
            return;
        }

        _failures++;
        Console.WriteLine("[FAIL] " + label + (detail.Length == 0 ? string.Empty : " : " + detail));
    }

    private static NlsIrDocument Map(NlsLanguage language, string file, string text)
    {
        var source = new NlsSourceText(file, text, language);
        return NlsIrMapper.Map(source, new NlsFrontendRegistry().Parse(source));
    }

    private static bool Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    private static NlsSpan Span(int line = 1, int column = 1, int length = 1)
    {
        return new NlsSpan(line, column, line, column + length, 0, length);
    }

    private static NlsIrUnit Unit(NlsIrKind kind, string? name = null, string? value = null, int line = 1)
    {
        return new NlsIrUnit(kind, Span(line), NlsLanguage.Gml) { Name = name, Value = value };
    }

    private static bool HasCode(IReadOnlyList<NlsParseDiagnostic> diagnostics, string code)
    {
        return diagnostics.Any(d => d.Code == code);
    }

    private static bool SameSpan(NlsSpan left, NlsSpan right)
    {
        return left.StartLine == right.StartLine &&
               left.StartColumn == right.StartColumn &&
               left.EndLine == right.EndLine &&
               left.EndColumn == right.EndColumn &&
               left.StartOffset == right.StartOffset &&
               left.Length == right.Length;
    }

    private static NlsIrUnit Chain(int depth)
    {
        var root = Unit(NlsIrKind.Root);
        var current = root;
        for (var i = 1; i < depth; i++)
        {
            var child = Unit(NlsIrKind.Block);
            current.Children.Add(child);
            current = child;
        }

        return root;
    }

    private static int Main()
    {
        // ---- determinism and fixed layout ----
        var gml = Map(NlsLanguage.Gml, "a.gml", "function add(a, b) {\n  return a + b;\n}");
        var json = NlsIrSerializer.Serialize(gml);
        var again = NlsIrSerializer.Serialize(gml);
        Check(string.Equals(json, again, StringComparison.Ordinal), "deterministic-repeat-serialize", "lengths=" + json.Length + "/" + again.Length);
        var mappedTwice = Map(NlsLanguage.Gml, "a.gml", "function add(a, b) {\n  return a + b;\n}");
        Check(string.Equals(json, NlsIrSerializer.Serialize(mappedTwice), StringComparison.Ordinal), "deterministic-two-mappings");
        Check(json.Contains("\"format\": \"ntl-nls-ir\"") && json.Contains("\"version\": 1"), "format-and-version-header");
        var order = new[] { "\"format\"", "\"version\"", "\"language\"", "\"sourceFile\"", "\"diagnostics\"", "\"units\"" };
        var positions = order.Select(key => json.IndexOf(key, StringComparison.Ordinal)).ToArray();
        Check(positions.All(p => p >= 0) && positions.SequenceEqual(positions.OrderBy(p => p)), "top-level-key-order", string.Join(",", positions));
        Check(json.Contains("\n  \"format\": ") && json.Contains("\n    {\n      \"kind\": \"root\""), "two-space-indent");
        Check(json.Contains("\"span\": { \"startLine\": 1, \"startColumn\": 1,"), "inline-span-object");
        Check(!json.Contains('\r') && json.EndsWith("}\n", StringComparison.Ordinal), "newline-style-and-tail");
        var unitOrder = new[] { "\"kind\": \"root\"", "\"sourceLanguage\"", "\"attributes\"", "\"children\"" };
        var unitPositions = unitOrder.Select(key => json.IndexOf(key, StringComparison.Ordinal)).ToArray();
        Check(unitPositions.All(p => p >= 0) && unitPositions.SequenceEqual(unitPositions.OrderBy(p => p)), "unit-key-order", string.Join(",", unitPositions));

        // ---- round-trip ----
        var restored = NlsIrSerializer.Deserialize(json);
        Check(restored.Language == NlsLanguage.Gml && restored.SourceFile == "a.gml" && restored.Units.Count == 1 && restored.Units[0].Kind == NlsIrKind.Root, "roundtrip-document", "units=" + restored.Units.Count);
        Check(NlsIrWalker.CountUnits(restored.Units[0]) == NlsIrWalker.CountUnits(gml.Units[0]), "roundtrip-unit-count", NlsIrWalker.CountUnits(restored.Units[0]) + "/" + NlsIrWalker.CountUnits(gml.Units[0]));
        var function = NlsIrWalker.FindFirst(restored.Units[0], NlsIrKind.Function);
        Check(function != null && function.Name == "add" && function.SourceLanguage == NlsLanguage.Gml, "roundtrip-function", "name=" + (function?.Name ?? "<null>"));
        Check(function != null && function.Attributes.TryGetValue("syntaxKind", out var kindId) && kindId == "FunctionDeclaration", "roundtrip-attributes");
        var originalFunction = NlsIrWalker.FindFirst(gml.Units[0], NlsIrKind.Function)!;
        Check(function != null && SameSpan(function.Span, originalFunction.Span), "roundtrip-span");
        Check(NlsIrWalker.FindFirst(restored.Units[0], NlsIrKind.Return) != null && NlsIrWalker.FindFirst(restored.Units[0], NlsIrKind.Binary) != null, "roundtrip-tree-shape");

        var withDiagnostics = Map(NlsLanguage.Gml, "diag.gml", "var s = \"abc");
        withDiagnostics.Diagnostics.Add(new NlsParseDiagnostic("nls-test-warning", NlsSeverity.Warning, "warn \"quoted\" \\ slash", new NlsSpan(2, 3, 2, 9, 10, 6)));
        var diagnosticJson = NlsIrSerializer.Serialize(withDiagnostics);
        var diagnosticRoundTrip = NlsIrSerializer.Deserialize(diagnosticJson);
        Check(diagnosticRoundTrip.Diagnostics.Count == withDiagnostics.Diagnostics.Count && diagnosticRoundTrip.Diagnostics.Count == 2, "roundtrip-diagnostic-count", "count=" + diagnosticRoundTrip.Diagnostics.Count);
        var diagnostic = diagnosticRoundTrip.Diagnostics[0];
        var sourceDiagnostic = withDiagnostics.Diagnostics[0];
        Check(diagnostic.Code == sourceDiagnostic.Code && diagnostic.Severity == sourceDiagnostic.Severity && diagnostic.Message == sourceDiagnostic.Message && SameSpan(diagnostic.Span, sourceDiagnostic.Span), "roundtrip-diagnostic-fields", diagnostic.Code + "/" + diagnostic.Severity);
        Check(diagnosticJson.Contains("\"severity\": \"error\"") && diagnosticJson.Contains("\"severity\": \"warning\""), "diagnostic-severity-ids");

        var sorted = new NlsIrDocument { SourceFile = "sorted.gml", Language = NlsLanguage.Gml };
        var sortedUnit = Unit(NlsIrKind.Root);
        sortedUnit.Attributes["zeta"] = "1";
        sortedUnit.Attributes["alpha"] = "2";
        sortedUnit.Attributes["mike"] = "3";
        sorted.Units.Add(sortedUnit);
        var sortedJson = NlsIrSerializer.Serialize(sorted);
        var alphaIndex = sortedJson.IndexOf("\"alpha\"", StringComparison.Ordinal);
        var mikeIndex = sortedJson.IndexOf("\"mike\"", StringComparison.Ordinal);
        var zetaIndex = sortedJson.IndexOf("\"zeta\"", StringComparison.Ordinal);
        Check(alphaIndex >= 0 && alphaIndex < mikeIndex && mikeIndex < zetaIndex, "attributes-sorted-ordinal", alphaIndex + "," + mikeIndex + "," + zetaIndex);
        var sortedRoundTrip = NlsIrSerializer.Deserialize(sortedJson);
        Check(sortedRoundTrip.Units[0].Attributes.Count == 3 && sortedRoundTrip.Units[0].Attributes["mike"] == "3", "attributes-roundtrip");

        var escaping = new NlsIrDocument { SourceFile = "escape.gml", Language = NlsLanguage.Gml };
        var escapingUnit = Unit(NlsIrKind.Text, value: "a\"b\\c\n\td\u0001e");
        escaping.Units.Add(escapingUnit);
        var escapingJson = NlsIrSerializer.Serialize(escaping);
        var escapingRoundTrip = NlsIrSerializer.Deserialize(escapingJson);
        Check(escapingRoundTrip.Units[0].Value == escapingUnit.Value, "string-escaping-roundtrip", escapingRoundTrip.Units[0].Value ?? "<null>");
        Check(escapingJson.Contains("\\n") && escapingJson.Contains("\\\"") && escapingJson.Contains("\\u0001"), "string-escaping-serialized");

        var unicode = new NlsIrDocument { SourceFile = "unicode.gml", Language = NlsLanguage.Gml };
        unicode.Units.Add(Unit(NlsIrKind.Text, value: "\u5BF9\u8BDD \u2603"));
        var unicodeJson = NlsIrSerializer.Serialize(unicode);
        Check(unicodeJson.Contains("\u5BF9\u8BDD \u2603") && NlsIrSerializer.Deserialize(unicodeJson).Units[0].Value == "\u5BF9\u8BDD \u2603", "unicode-roundtrip");

        var nulls = new NlsIrDocument { SourceFile = "nulls.gml", Language = NlsLanguage.Gml };
        nulls.Units.Add(Unit(NlsIrKind.Root));
        var nullsJson = NlsIrSerializer.Serialize(nulls);
        var nullsRoundTrip = NlsIrSerializer.Deserialize(nullsJson);
        Check(nullsJson.Contains("\"name\": null") && nullsJson.Contains("\"value\": null") && nullsRoundTrip.Units[0].Name == null && nullsRoundTrip.Units[0].Value == null, "null-name-and-value");

        var empty = new NlsIrDocument { SourceFile = "empty.gml", Language = NlsLanguage.Gml };
        var emptyJson = NlsIrSerializer.Serialize(empty);
        var emptyRoundTrip = NlsIrSerializer.Deserialize(emptyJson);
        Check(emptyJson.Contains("\"diagnostics\": [],") && emptyJson.Contains("\"units\": []") && emptyRoundTrip.Units.Count == 0, "empty-document");

        // ---- reader tolerance and failures ----
        var futureJson = """
{
  "format": "ntl-nls-ir",
  "version": 1,
  "language": "lua",
  "sourceFile": "future.lua",
  "futureTopLevel": { "ignored": true },
  "diagnostics": [],
  "units": [
    {
      "kind": "root",
      "span": { "startLine": 1, "startColumn": 1, "endLine": 1, "endColumn": 2, "startOffset": 0, "length": 1 },
      "name": "add",
      "value": null,
      "attributes": { "syntaxKind": "Root", "x-future": "ignored" },
      "children": [],
      "x-future": 1
    }
  ]
}
""";
        var future = NlsIrSerializer.Deserialize(futureJson);
        Check(future.Language == NlsLanguage.Lua && future.SourceFile == "future.lua" && future.Units.Count == 1 && future.Units[0].Name == "add", "unknown-fields-tolerated", "units=" + future.Units.Count);
        Check(future.Units[0].SourceLanguage == NlsLanguage.Lua && future.Units[0].Attributes.Count == 2, "unit-language-fallback", future.Units[0].SourceLanguage + "/" + future.Units[0].Attributes.Count);

        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize("{")), "malformed-json-throws");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize("""{ "format": "other", "version": 1 }""")), "wrong-format-throws");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize("""{ "format": "ntl-nls-ir", "version": 2 }""")), "wrong-version-throws");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize("""{ "format": "ntl-nls-ir", "version": 1, "units": [ { "kind": "bogus" } ] }""")), "unknown-kind-throws");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize("""{ "format": "ntl-nls-ir", "version": 1, "diagnostics": [ { "code": "x", "severity": "fatal", "message": "m" } ] }""")), "unknown-severity-throws");
        Check(Throws<ArgumentNullException>(() => NlsIrSerializer.Deserialize(null)), "deserialize-null-throws");
        Check(Throws<ArgumentNullException>(() => NlsIrSerializer.Serialize(null)), "serialize-null-throws");

        // ---- validator ----
        Check(NlsIrValidator.Validate(gml).Count == 0, "validator-clean-mapped-document", string.Join(",", NlsIrValidator.Validate(gml).Select(d => d.Code)));
        var unknownKindDocument = new NlsIrDocument();
        unknownKindDocument.Units.Add(Unit(NlsIrKind.Unknown));
        Check(HasCode(NlsIrValidator.Validate(unknownKindDocument), "nls-ir-unknown-kind"), "validator-unknown-kind");
        var unsetSpanDocument = new NlsIrDocument();
        unsetSpanDocument.Units.Add(new NlsIrUnit(NlsIrKind.Root, default, NlsLanguage.Gml));
        Check(HasCode(NlsIrValidator.Validate(unsetSpanDocument), "nls-ir-empty-span"), "validator-empty-span");
        var invertedSpanDocument = new NlsIrDocument();
        invertedSpanDocument.Units.Add(new NlsIrUnit(NlsIrKind.Root, new NlsSpan(1, 1, 1, 0, 0, 0), NlsLanguage.Gml));
        Check(HasCode(NlsIrValidator.Validate(invertedSpanDocument), "nls-ir-invalid-span"), "validator-invalid-span");
        var missingNameDocument = new NlsIrDocument();
        missingNameDocument.Units.Add(Unit(NlsIrKind.Function));
        Check(HasCode(NlsIrValidator.Validate(missingNameDocument), "nls-ir-missing-name"), "validator-missing-name");
        var validNameDocument = new NlsIrDocument();
        validNameDocument.Units.Add(Unit(NlsIrKind.Function, name: "f"));
        Check(NlsIrValidator.Validate(validNameDocument).Count == 0, "validator-named-function-clean");
        var shallowDocument = new NlsIrDocument();
        shallowDocument.Units.Add(Chain(10));
        Check(!HasCode(NlsIrValidator.Validate(shallowDocument), "nls-ir-depth-limit") && NlsIrWalker.MaxDepth(shallowDocument.Units[0]) == 10, "validator-depth-under-limit", "max=" + NlsIrWalker.MaxDepth(shallowDocument.Units[0]));
        var deepDocument = new NlsIrDocument();
        deepDocument.Units.Add(Chain(250));
        Check(HasCode(NlsIrValidator.Validate(deepDocument), "nls-ir-depth-limit") && NlsIrWalker.MaxDepth(deepDocument.Units[0]) == 250, "validator-depth-over-limit", "max=" + NlsIrWalker.MaxDepth(deepDocument.Units[0]));
        var mixedDocument = new NlsIrDocument();
        mixedDocument.Units.Add(Unit(NlsIrKind.Root));
        mixedDocument.Units.Add(Unit(NlsIrKind.Root));
        mixedDocument.Units[1].Kind = NlsIrKind.Unknown;
        Check(NlsIrValidator.Validate(mixedDocument).Count == 1, "validator-two-roots", "count=" + NlsIrValidator.Validate(mixedDocument).Count);
        Check(Throws<ArgumentNullException>(() => NlsIrValidator.Validate(null)), "validator-null-document-throws");

        // ---- walker ----
        var visitor = new NlsIrCollectingVisitor();
        NlsIrWalker.Walk(gml.Units[0], visitor);
        Check(visitor.Units.Count == NlsIrWalker.CountUnits(gml.Units[0]), "walker-count", visitor.Units.Count + "/" + NlsIrWalker.CountUnits(gml.Units[0]));
        Check(visitor.Kinds.Count > 0 && visitor.Kinds[0] == NlsIrKind.Root, "walker-preorder-root-first");
        var functionIndex = visitor.Kinds.IndexOf(NlsIrKind.Function);
        var parameterIndex = visitor.Kinds.IndexOf(NlsIrKind.Parameter);
        Check(functionIndex >= 0 && parameterIndex > functionIndex, "walker-preorder-function-before-parameter", functionIndex + "/" + parameterIndex);
        var enumerated = NlsIrWalker.Enumerate(gml.Units[0]).ToList();
        Check(enumerated.Count == visitor.Units.Count && enumerated[0] == visitor.Units[0] && enumerated[enumerated.Count - 1] == visitor.Units[visitor.Units.Count - 1], "walker-enumerate-matches-visit");
        Check(NlsIrWalker.Enumerate(gml.Units[0], NlsIrKind.Identifier).All(u => u.Kind == NlsIrKind.Identifier), "walker-enumerate-filter");
        Check(NlsIrWalker.FindFirst(gml.Units[0], NlsIrKind.Nil) == null, "walker-find-first-missing");
        var twoRoots = new NlsIrDocument();
        twoRoots.Units.Add(Chain(3));
        twoRoots.Units.Add(Chain(4));
        var documentVisitor = new NlsIrCollectingVisitor();
        NlsIrWalker.Walk(twoRoots, documentVisitor);
        Check(documentVisitor.Units.Count == 7, "walker-document-two-roots", "count=" + documentVisitor.Units.Count);
        var nullWalkVisitor = new NlsIrCollectingVisitor();
        NlsIrWalker.Walk((NlsIrUnit?)null, nullWalkVisitor);
        NlsIrWalker.Walk((NlsIrDocument?)null, nullWalkVisitor);
        Check(nullWalkVisitor.Units.Count == 0, "walker-null-input-noop");
        Check(Throws<ArgumentNullException>(() => NlsIrWalker.Walk(gml.Units[0], null!)), "walker-null-visitor-throws");
        Check(NlsIrWalker.CountUnits(null) == 0 && NlsIrWalker.MaxDepth(null) == 0 && !NlsIrWalker.Enumerate(null).Any(), "walker-null-queries");

        // ---- kind ids ----
        var kindRoundTrip = true;
        foreach (NlsIrKind kind in Enum.GetValues(typeof(NlsIrKind)))
        {
            if (kind == NlsIrKind.Unknown)
            {
                continue;
            }

            if (!NlsIrKinds.TryParse(NlsIrKinds.ToId(kind), out var parsed) || parsed != kind)
            {
                kindRoundTrip = false;
                break;
            }
        }

        Check(kindRoundTrip, "kind-id-roundtrip");
        Check(NlsIrKinds.ToId(NlsIrKind.Unknown) == "unknown" && !NlsIrKinds.TryParse("unknown", out _) && !NlsIrKinds.TryParse("bogus", out _), "kind-unknown-id");
        Check(NlsIrKinds.IsNamedKind(NlsIrKind.Function) && NlsIrKinds.IsNamedKind(NlsIrKind.Command) && !NlsIrKinds.IsNamedKind(NlsIrKind.Root) && !NlsIrKinds.IsNamedKind(NlsIrKind.Unknown), "kind-named-set");

        // ---- cross-language mapping ----
        var gmlKinds = NlsIrWalker.Enumerate(gml.Units[0]).Select(u => u.Kind).ToList();
        var lua = Map(NlsLanguage.Lua, "b.lua", "function f()\n  return nil\nend");
        var luaKinds = NlsIrWalker.Enumerate(lua.Units[0]).Select(u => u.Kind).ToList();
        Check(gmlKinds.Contains(NlsIrKind.Binary) && !luaKinds.Contains(NlsIrKind.Binary), "cross-language-gml-binary-only");
        Check(luaKinds.Contains(NlsIrKind.Nil) && !gmlKinds.Contains(NlsIrKind.Nil), "cross-language-lua-nil-only");
        Check(gml.Units[0].SourceLanguage == NlsLanguage.Gml && lua.Units[0].SourceLanguage == NlsLanguage.Lua, "cross-language-source-language");
        var ntl = Map(NlsLanguage.Ntl, "c.ntl", "log hello");
        var dialogue = Map(NlsLanguage.Dialogue, "d.dlg", "* Susie");
        Check(NlsIrWalker.FindFirst(ntl.Units[0], NlsIrKind.Command) != null && NlsIrWalker.FindFirst(dialogue.Units[0], NlsIrKind.Speaker) != null, "cross-language-ntl-dialogue");
        Check(!luaKinds.Contains(NlsIrKind.Function) || NlsIrWalker.FindFirst(lua.Units[0], NlsIrKind.Function)?.Name == "f", "cross-language-lua-function-name");

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }
}

'@, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ('dotnet : ' + $dotnet)
Write-Host ('sources: ' + $sources.Count + ' builder\Nls*.cs')
Write-Host ('work   : ' + $work)
$ver = & $dotnet --version
Write-Host ('sdk    : ' + $ver)

$savedEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$runOut = & $dotnet run --project $proj -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
$code = $LASTEXITCODE
$ErrorActionPreference = $savedEap
$runOut | ForEach-Object { Write-Host $_ }
Write-Host ('dotnet run exit=' + $code)

$resultLine = $runOut | Where-Object { $_ -like 'RESULT:*' } | Select-Object -Last 1
if ($code -ne 0 -or -not $resultLine -or $resultLine -notmatch 'RESULT: OK checks=(\d+) failures=0') {
    Write-Host 'nls-ir-test FAILED' -ForegroundColor Red
    if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    exit 1
}

Write-Host ('nls-ir-test PASSED (' + $resultLine + ')') -ForegroundColor Green
if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit 0
