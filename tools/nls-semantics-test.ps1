<#
Read-only regression for the P2-R10 NLS semantics slice (Task129 semantic analysis, Task130 diagnostics).

Coverage:
  - clean GML and Lua sources produce no diagnostics; language dispatch keeps NTL/Dialogue expression
    semantics out of scope;
  - duplicates and undeclared references with GML/Lua severity profiles, builtins, dynamic globals,
    strict-global promotion, duplicate parameters;
  - IR document integrity: unknown node kinds, unknown syntaxKind attributes, child/parent structure,
    missing names, empty documents, multiple roots, non-root top units, depth limit;
  - source span validity: malformed/unset/out-of-source/offset-only/child-beyond-parent spans;
  - partial trees (synthetic warning-only and real NTL partial), frontend failure, null inputs,
    unknown language, language mismatch, option switches, and stateless recovery across calls;
  - diagnostic model: stable nls-semantic-* kebab-case codes, deterministic local ordering,
    same-location de-duplication, and weird spans that must not crash.

This test links ONLY builder\Nls*.cs (BCL-only, no builder project reference). It is a bounded
subset regression, NOT a claim of a complete compiler front end or a product-wide diagnostic
ordering protocol (B-11 is still blocked).

All temp artifacts live in %TEMP%\ntl-nls-semantics-test-*; nothing is written to the repository.
Usage: powershell -ExecutionPolicy Bypass -File tools\nls-semantics-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$srcRoot = Join-Path $repo 'builder'
$work = Join-Path $env:TEMP ('ntl-nls-semantics-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $srcRoot)) { Write-Host ('missing ' + $srcRoot) -ForegroundColor Red; exit 2 }
$sources = @(Get-ChildItem -Path $srcRoot -Filter 'Nls*.cs' -File | Sort-Object Name)
if ($sources.Count -lt 9) { Write-Host ('expected at least 9 builder\Nls*.cs files, found ' + $sources.Count) -ForegroundColor Red; exit 2 }
foreach ($required in @('NlsSemanticAnalysis.cs', 'NlsAnalysisDiagnostics.cs')) {
    if (-not (Test-Path -LiteralPath (Join-Path $srcRoot $required))) { Write-Host ('missing builder\' + $required) -ForegroundColor Red; exit 2 }
}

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

$srcRootXml = $srcRoot.Replace('&', '&amp;')
$proj = Join-Path $work 'nls-semantics-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>nls-semantics-test</AssemblyName>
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

$program = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
        Console.WriteLine("[FAIL] " + label + (detail.Length == 0 ? string.Empty : " :: " + detail));
    }

    private static string Describe(NlsAnalysisResult result)
    {
        if (result.Count == 0)
        {
            return "clean";
        }

        return string.Join("|", result.Diagnostics.Select(d => d.Code + "@" + d.Span + "/" + d.Severity + "/" + d.Phase));
    }

    private static string Codes(NlsAnalysisResult result)
    {
        return string.Join(",", result.Diagnostics.Select(d => d.Code));
    }

    private static void Clean(NlsAnalysisResult result, string label)
    {
        Check(result.Count == 0, label, Describe(result));
    }

    private static NlsAnalysisDiagnostic? Find(NlsAnalysisResult result, string code)
    {
        return result.Diagnostics.FirstOrDefault(d => d.Code == code);
    }

    private static void Expect(NlsAnalysisResult result, string code, NlsSeverity severity, string label)
    {
        var diagnostic = Find(result, code);
        Check(diagnostic != null, label + " code=" + code, Describe(result));
        if (diagnostic != null)
        {
            Check(diagnostic.Severity == severity, label + " severity", diagnostic.Severity.ToString());
        }
    }

    private static NlsSourceText Source(string file, string text, NlsLanguage language)
    {
        return new NlsSourceText(file, text, language);
    }

    private static NlsAnalysisResult Analyze(string file, string text, NlsLanguage language, NlsAnalysisOptions? options = null)
    {
        return NlsSemanticAnalyzer.AnalyzeSource(Source(file, text, language), options);
    }

    private static NlsIrUnit Ir(NlsIrKind kind, NlsSpan span, string? name = null, NlsLanguage language = NlsLanguage.Gml)
    {
        return new NlsIrUnit(kind, span, language) { Name = name };
    }

    private static NlsIrDocument IrDoc(NlsLanguage language, params NlsIrUnit[] units)
    {
        var document = new NlsIrDocument { Language = language };
        foreach (var unit in units)
        {
            document.Units.Add(unit);
        }

        return document;
    }

    private static NlsSpan Span(int startLine, int startColumn, int endLine, int endColumn, int startOffset = -1, int length = -1)
    {
        return new NlsSpan(startLine, startColumn, endLine, endColumn, startOffset, length);
    }

    private static int Main()
    {
        // ---------- Task130: stable diagnostic code family ----------
        var codeFields = typeof(NlsAnalysisCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetValue(null)!)
            .ToList();
        Check(codeFields.Count >= 25, "diagnostic-code-count", codeFields.Count.ToString());
        Check(codeFields.All(c => c.StartsWith("nls-semantic-", StringComparison.Ordinal)), "diagnostic-code-prefix", string.Join(",", codeFields.Where(c => !c.StartsWith("nls-semantic-", StringComparison.Ordinal))));
        Check(codeFields.All(c => c.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-')), "diagnostic-code-kebab-case");
        Check(codeFields.Distinct(StringComparer.Ordinal).Count() == codeFields.Count, "diagnostic-code-unique");

        // ---------- Task129: clean bounded GML ----------
        var gmlClean = string.Join("\n", "var x = 1;", "function add(a, b) {", "    var sum = a + b;", "    return sum;", "}", "var total = add(x, 2);");
        var gmlCleanResult = Analyze("clean.gml", gmlClean, NlsLanguage.Gml);
        Check(gmlCleanResult.Language == NlsLanguage.Gml, "gml-clean-language");
        Clean(gmlCleanResult, "gml-clean-source");
        Check(!gmlCleanResult.HasErrors && gmlCleanResult.CanContinue, "gml-clean-continue");

        // ---------- clean bounded Lua ----------
        var luaClean = string.Join("\n", "local x = 1", "function greet(name)", "  local message = name", "  return message", "end", "local y = greet(x)");
        var luaCleanResult = Analyze("clean.lua", luaClean, NlsLanguage.Lua);
        Check(luaCleanResult.Language == NlsLanguage.Lua, "lua-clean-language");
        Clean(luaCleanResult, "lua-clean-source");

        // ---------- IR round-trip of clean sources ----------
        var registry = new NlsFrontendRegistry();
        var gmlSource = Source("demo.gml", gmlClean, NlsLanguage.Gml);
        var gmlIr = NlsIrMapper.Map(gmlSource, registry.Parse(gmlSource));
        Clean(NlsSemanticAnalyzer.AnalyzeDocument(gmlIr, gmlSource), "ir-gml-clean");
        var luaSource = Source("demo.lua", luaClean, NlsLanguage.Lua);
        var luaIr = NlsIrMapper.Map(luaSource, registry.Parse(luaSource));
        Clean(NlsSemanticAnalyzer.AnalyzeDocument(luaIr, luaSource), "ir-lua-clean");

        // ---------- duplicate declarations: GML error, Lua non-fatal ----------
        var gmlDuplicate = Analyze("dup.gml", string.Join("\n", "var dup = 1;", "var dup = 2;"), NlsLanguage.Gml);
        Expect(gmlDuplicate, NlsAnalysisCodes.DuplicateDeclaration, NlsSeverity.Error, "gml-duplicate");
        Check(gmlDuplicate.CountByCode(NlsAnalysisCodes.DuplicateDeclaration) == 1, "gml-duplicate-count", Describe(gmlDuplicate));
        Check(Find(gmlDuplicate, NlsAnalysisCodes.DuplicateDeclaration)!.Span.StartLine == 2, "gml-duplicate-line", Find(gmlDuplicate, NlsAnalysisCodes.DuplicateDeclaration)!.Span.ToString());
        Check(!gmlDuplicate.CanContinue, "gml-duplicate-continue");

        var luaDuplicate = Analyze("dup.lua", string.Join("\n", "local dup = 1", "local dup = 2"), NlsLanguage.Lua);
        Expect(luaDuplicate, NlsAnalysisCodes.DuplicateDeclaration, NlsSeverity.Warning, "lua-duplicate");
        Check(luaDuplicate.CanContinue && !luaDuplicate.HasErrors, "lua-duplicate-non-fatal");

        // ---------- duplicate parameters ----------
        var gmlDuplicateParameter = Analyze("params.gml", string.Join("\n", "function dup(a, a) {", "    return a;", "}"), NlsLanguage.Gml);
        Expect(gmlDuplicateParameter, NlsAnalysisCodes.DuplicateParameter, NlsSeverity.Error, "gml-duplicate-parameter");
        Check(gmlDuplicateParameter.CountByCode(NlsAnalysisCodes.DuplicateParameter) == 1, "gml-duplicate-parameter-count", Describe(gmlDuplicateParameter));

        // ---------- undeclared references and strict promotion ----------
        var undeclaredSource = "var y = missing;";
        var undeclared = Analyze("undeclared.gml", undeclaredSource, NlsLanguage.Gml);
        Expect(undeclared, NlsAnalysisCodes.UndeclaredReference, NlsSeverity.Warning, "gml-undeclared");
        Check(undeclared.CountByCode(NlsAnalysisCodes.UndeclaredReference) == 1, "gml-undeclared-count", Describe(undeclared));
        Check(undeclared.CanContinue, "gml-undeclared-non-fatal");

        var strict = Analyze("undeclared.gml", undeclaredSource, NlsLanguage.Gml, new NlsAnalysisOptions { StrictGlobals = true });
        Expect(strict, NlsAnalysisCodes.UndeclaredReference, NlsSeverity.Error, "gml-strict-undeclared");
        Check(!strict.CanContinue, "gml-strict-continue");

        // ---------- builtins and dynamic globals ----------
        Clean(Analyze("builtin.gml", "var hi = show_debug_message(\"hi\");", NlsLanguage.Gml), "gml-builtin-clean");

        var implicitGlobal = Analyze("dynamic.gml", "dyn = 1;", NlsLanguage.Gml);
        Expect(implicitGlobal, NlsAnalysisCodes.ImplicitGlobal, NlsSeverity.Info, "gml-implicit-global");
        Check(implicitGlobal.Count == 1 && implicitGlobal.ErrorCount == 0, "gml-implicit-global-count", Describe(implicitGlobal));

        // ---------- mixed counts and CanContinue ----------
        var mixed = Analyze("mixed.gml", string.Join("\n", "var dup = 1;", "var dup = 2;", "var z = missing;"), NlsLanguage.Gml);
        Check(mixed.ErrorCount == 1 && mixed.WarningCount == 1 && mixed.Count == 2, "mixed-counts", mixed.ErrorCount + "/" + mixed.WarningCount + "/" + mixed.Count + " :: " + Describe(mixed));
        Check(!mixed.CanContinue, "mixed-continue");
        Check(mixed.Count == mixed.Diagnostics.Count, "mixed-result-count");

        // ---------- synthetic warning-only partial tree ----------
        var partialRoot = new NlsSyntaxNode(NlsSyntaxKind.Root, Span(1, 1, 1, 11, 0, 10));
        var partialVariable = new NlsSyntaxNode(NlsSyntaxKind.VariableDeclaration, Span(1, 1, 1, 11, 0, 10), "z");
        partialRoot.Add(partialVariable);
        var partialParse = NlsFrontendResult.Failure(
            NlsLanguage.Gml,
            partialRoot,
            new[] { new NlsParseDiagnostic("nls-test-partial", NlsSeverity.Warning, "synthetic partial tree", partialRoot.Span) });
        var partialResult = NlsSemanticAnalyzer.AnalyzeParseResult(partialParse, Source("partial.gml", "var z = 1;", NlsLanguage.Gml));
        Expect(partialResult, NlsAnalysisCodes.PartialTree, NlsSeverity.Warning, "partial-tree-synthetic");
        Check(partialResult.CanContinue, "partial-tree-non-fatal");
        Check(partialResult.CountByCode("nls-test-partial") == 1, "partial-parse-diagnostic-copied", Describe(partialResult));
        var copied = Find(partialResult, "nls-test-partial");
        Check(copied != null && copied.Phase == NlsAnalysisPhase.Parse, "partial-parse-phase");
        Check(partialResult.Count == 2, "partial-tree-count", Describe(partialResult));

        // ---------- real partial tree: NTL reports failure but keeps a tree ----------
        var ntlPartial = Analyze("partial.ntl", string.Join("\n", "wait 10", "9bad x", ""), NlsLanguage.Ntl);
        Expect(ntlPartial, NlsAnalysisCodes.PartialTree, NlsSeverity.Warning, "ntl-partial-tree");
        Check(ntlPartial.HasErrors && !ntlPartial.CanContinue, "ntl-partial-errors", Describe(ntlPartial));
        Check(ntlPartial.Diagnostics.Any(d => d.Phase == NlsAnalysisPhase.Parse), "ntl-partial-parse-phase", Describe(ntlPartial));

        // ---------- stateless recovery across calls ----------
        var badSource = "function (";
        var badFirst = Analyze("bad.gml", badSource, NlsLanguage.Gml);
        Check(!badFirst.CanContinue && badFirst.Count > 0, "recovery-bad-fails", Describe(badFirst));
        Clean(Analyze("clean.gml", gmlClean, NlsLanguage.Gml), "recovery-good-after-bad");
        Clean(Analyze("clean.gml", gmlClean, NlsLanguage.Gml), "recovery-good-repeat");
        var badSecond = Analyze("bad.gml", badSource, NlsLanguage.Gml);
        Check(Codes(badFirst) == Codes(badSecond), "recovery-bad-deterministic", Codes(badFirst) + " vs " + Codes(badSecond));

        // ---------- null inputs and unknown language ----------
        Expect(NlsSemanticAnalyzer.AnalyzeSource(null), NlsAnalysisCodes.NullInput, NlsSeverity.Error, "null-source");
        Check(!NlsSemanticAnalyzer.AnalyzeSource(null).CanContinue, "null-source-continue");
        Expect(NlsSemanticAnalyzer.AnalyzeParseResult(null), NlsAnalysisCodes.NullInput, NlsSeverity.Error, "null-parse-result");
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(null), NlsAnalysisCodes.NullInput, NlsSeverity.Error, "null-document");

        var unknownLanguage = Analyze("weird.xx", "x", (NlsLanguage)77);
        Expect(unknownLanguage, NlsAnalysisCodes.ParseFailed, NlsSeverity.Error, "unknown-language-parse-failed");
        Check(unknownLanguage.HasErrors, "unknown-language-errors", Describe(unknownLanguage));

        // ---------- unknown IR node kinds ----------
        var unknownKindRoot = Ir(NlsIrKind.Unknown, NlsSpan.AtStart);
        var unknownKindResult = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, unknownKindRoot));
        Expect(unknownKindResult, NlsAnalysisCodes.UnknownKind, NlsSeverity.Error, "ir-unknown-kind");
        Check(!unknownKindResult.HasCode(NlsAnalysisCodes.RootKind), "ir-unknown-kind-no-root-kind");

        var numericKindRoot = Ir((NlsIrKind)999, NlsSpan.AtStart);
        var numericKindResult = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, numericKindRoot));
        Expect(numericKindResult, NlsAnalysisCodes.UnknownSyntaxKind, NlsSeverity.Error, "ir-unknown-numeric-kind");
        Check(!numericKindResult.HasCode(NlsAnalysisCodes.RootKind), "ir-unknown-numeric-no-root-kind");

        var badAttributeRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        badAttributeRoot.Attributes["syntaxKind"] = "Bogus";
        var badAttributeResult = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, badAttributeRoot));
        Expect(badAttributeResult, NlsAnalysisCodes.UnknownSyntaxKind, NlsSeverity.Error, "ir-unknown-syntax-kind-attribute");
        Check(badAttributeResult.CountByCode(NlsAnalysisCodes.UnknownSyntaxKind) == 1, "ir-unknown-syntax-kind-count", Describe(badAttributeResult));

        // ---------- IR parent/child structure ----------
        var functionRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        functionRoot.Add(Ir(NlsIrKind.Function, NlsSpan.AtStart, "f"));
        var functionResult = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, functionRoot));
        Expect(functionResult, NlsAnalysisCodes.FunctionStructure, NlsSeverity.Warning, "ir-function-structure");
        Check(functionResult.Count == 1, "ir-function-structure-count", Describe(functionResult));

        var parametersRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        parametersRoot.Add(Ir(NlsIrKind.Parameters, NlsSpan.AtStart));
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, parametersRoot)), NlsAnalysisCodes.ParameterStructure, NlsSeverity.Warning, "ir-parameters-parent");

        var blockRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        blockRoot.Add(Ir(NlsIrKind.Block, NlsSpan.AtStart));
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, blockRoot)), NlsAnalysisCodes.BlockStructure, NlsSeverity.Warning, "ir-block-parent");

        var leafRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        var identifierUnit = Ir(NlsIrKind.Identifier, NlsSpan.AtStart);
        identifierUnit.Add(Ir(NlsIrKind.Number, NlsSpan.AtStart));
        leafRoot.Add(identifierUnit);
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, leafRoot)), NlsAnalysisCodes.LeafStructure, NlsSeverity.Warning, "ir-leaf-with-child");

        var assignmentRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        assignmentRoot.Add(Ir(NlsIrKind.Assignment, NlsSpan.AtStart, "a"));
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, assignmentRoot)), NlsAnalysisCodes.AssignmentStructure, NlsSeverity.Warning, "ir-assignment-structure");

        var missingNameRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        missingNameRoot.Add(Ir(NlsIrKind.Variable, NlsSpan.AtStart));
        var missingNameResult = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, missingNameRoot));
        Expect(missingNameResult, NlsAnalysisCodes.MissingName, NlsSeverity.Error, "ir-missing-name");
        Check(!missingNameResult.CanContinue, "ir-missing-name-continue");

        // ---------- IR document level ----------
        var emptyDocument = NlsSemanticAnalyzer.AnalyzeDocument(new NlsIrDocument { SourceFile = "empty.gml" });
        Expect(emptyDocument, NlsAnalysisCodes.EmptyDocument, NlsSeverity.Warning, "ir-empty-document");
        Check(emptyDocument.CanContinue && emptyDocument.Count == 1, "ir-empty-document-count", Describe(emptyDocument));

        var multiRoot = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(
            NlsLanguage.Gml,
            Ir(NlsIrKind.Root, NlsSpan.AtStart),
            Ir(NlsIrKind.Root, NlsSpan.AtStart)));
        Expect(multiRoot, NlsAnalysisCodes.RootCount, NlsSeverity.Error, "ir-multiple-roots");
        Check(multiRoot.CountByCode(NlsAnalysisCodes.RootCount) == 1, "ir-multiple-roots-count", Describe(multiRoot));

        var nonRoot = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, Ir(NlsIrKind.Function, NlsSpan.AtStart, "f")));
        Expect(nonRoot, NlsAnalysisCodes.RootKind, NlsSeverity.Error, "ir-non-root-top-unit");
        Check(!nonRoot.CanContinue, "ir-non-root-continue");

        // ---------- span validity ----------
        var malformed = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, Ir(NlsIrKind.Root, Span(2, 5, 1, 1, 0, 10))));
        Expect(malformed, NlsAnalysisCodes.MalformedSpan, NlsSeverity.Error, "span-malformed");
        Check(!malformed.CanContinue, "span-malformed-continue");

        var unset = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, Ir(NlsIrKind.Root, Span(0, 0, 0, 0, -1, -1))));
        Expect(unset, NlsAnalysisCodes.UnsetSpan, NlsSeverity.Warning, "span-unset");
        Check(unset.CanContinue, "span-unset-continue");

        var sourceOne = Source("one.gml", "x", NlsLanguage.Gml);
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, Ir(NlsIrKind.Root, Span(1, 1, 5, 1, 0, 1))), sourceOne), NlsAnalysisCodes.SpanOutOfSource, NlsSeverity.Error, "span-beyond-lines");
        Expect(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, Ir(NlsIrKind.Root, Span(1, 1, 1, 2, 10, 5))), sourceOne), NlsAnalysisCodes.SpanOutOfSource, NlsSeverity.Error, "span-beyond-offset");

        var offsetOnly = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, Ir(NlsIrKind.Root, Span(1, 1, 1, 2, 5, -1))));
        Expect(offsetOnly, NlsAnalysisCodes.SpanOffset, NlsSeverity.Warning, "span-offset-only");
        Check(offsetOnly.CanContinue, "span-offset-only-continue");

        var childRoot = Ir(NlsIrKind.Root, Span(1, 1, 1, 2, 0, 1));
        childRoot.Add(Ir(NlsIrKind.Identifier, Span(1, 1, 2, 1, 0, 5)));
        var childSpan = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, childRoot));
        Expect(childSpan, NlsAnalysisCodes.ChildSpan, NlsSeverity.Warning, "span-child-outside-parent");
        Check(childSpan.CanContinue, "span-child-outside-parent-continue");

        // ---------- depth limit ----------
        var deepRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        var current = deepRoot;
        for (var i = 0; i < 10; i++)
        {
            var member = Ir(NlsIrKind.Member, NlsSpan.AtStart, "m");
            current.Add(member);
            current = member;
        }

        var deepResult = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, deepRoot), null, new NlsAnalysisOptions { MaxDepth = 5 });
        Expect(deepResult, NlsAnalysisCodes.DepthLimit, NlsSeverity.Error, "ir-depth-limit");

        // ---------- language dispatch and cross-language boundaries ----------
        var mismatch = NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Lua, Ir(NlsIrKind.Root, Span(1, 1, 1, 2, 0, 1))), sourceOne);
        Expect(mismatch, NlsAnalysisCodes.LanguageMismatch, NlsSeverity.Warning, "language-mismatch");
        Check(mismatch.CanContinue, "language-mismatch-non-fatal");

        var ntlRoot = Ir(NlsIrKind.Root, NlsSpan.AtStart);
        ntlRoot.Add(Ir(NlsIrKind.Variable, NlsSpan.AtStart, "x", NlsLanguage.Ntl));
        Clean(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Ntl, ntlRoot)), "ir-ntl-skips-symbols");

        var optionsOff = new NlsAnalysisOptions { AnalyzeSymbols = false, AnalyzeSpans = false, AnalyzeStructure = false };
        var optionsRoot = Ir(NlsIrKind.Root, Span(2, 5, 1, 1, 0, 10));
        optionsRoot.Add(Ir(NlsIrKind.Function, NlsSpan.AtStart, "f"));
        Clean(NlsSemanticAnalyzer.AnalyzeDocument(IrDoc(NlsLanguage.Gml, optionsRoot), null, optionsOff), "options-all-off-skips-checks");

        // ---------- Task130: de-duplication and local ordering ----------
        var collector = new NlsAnalysisDiagnosticCollector();
        var firstSpan = Span(1, 1, 1, 2, 0, 1);
        Check(collector.Add("nls-test-code", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "first", firstSpan, "f.gml"), "dedupe-first-adds");
        Check(!collector.Add("nls-test-code", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "second", firstSpan, "f.gml"), "dedupe-same-location-rejected");
        Check(collector.Add("nls-test-code", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "third", Span(1, 3, 1, 4, 2, 1), "f.gml"), "dedupe-other-location-adds");
        Check(collector.Add("nls-test-code", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "fourth", firstSpan, "g.gml"), "dedupe-other-file-adds");
        Check(collector.Count == 3, "dedupe-count", collector.Count.ToString());
        Check(collector.ToSortedList()[0].Message == "first", "dedupe-keeps-first");

        var sortCollector = new NlsAnalysisDiagnosticCollector();
        sortCollector.Add("nls-test-z", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "z", Span(1, 6, 1, 7, 5, 1), "f.gml");
        sortCollector.Add("nls-test-a", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "a", Span(1, 1, 1, 2, 0, 1), "f.gml");
        sortCollector.Add("nls-test-m", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "m", Span(0, 0, 0, 0, -1, -1), "f.gml");
        var sorted = sortCollector.ToSortedList();
        Check(sorted.Count == 3 && sorted[0].Code == "nls-test-a" && sorted[1].Code == "nls-test-z" && sorted[2].Code == "nls-test-m", "sort-local-order", string.Join(",", sorted.Select(d => d.Code)));

        var weird = new NlsAnalysisDiagnostic("nls-test-weird", NlsSeverity.Error, NlsAnalysisPhase.Semantic, "weird span", new NlsSpan(-5, -5, -10, -10, -99, -99));
        Check(weird.Span.IsUnset, "weird-span-is-unset");
        Check(!string.IsNullOrEmpty(weird.Span + "|" + weird.Code), "weird-span-renders", weird.Span + "|" + weird.Code);

        // ---------- bounded NTL and dialogue sources ----------
        Clean(Analyze("clean.ntl", string.Join("\n", "wait 10", "say hello", "# comment", ""), NlsLanguage.Ntl), "ntl-clean-source");
        Clean(Analyze("clean.dlg", string.Join("\n", "Hello world", "* Sans", "[Yes]", "/end", ""), NlsLanguage.Dialogue), "dialogue-clean-source");

        var dialoguePartial = Analyze("partial.dlg", string.Join("\n", "ok line", "[broken"), NlsLanguage.Dialogue);
        Expect(dialoguePartial, NlsAnalysisCodes.PartialTree, NlsSeverity.Warning, "dialogue-partial-tree");
        Check(dialoguePartial.HasErrors, "dialogue-partial-errors", Describe(dialoguePartial));
        Check(dialoguePartial.Diagnostics.Any(d => d.Phase == NlsAnalysisPhase.Parse && d.Severity == NlsSeverity.Error), "dialogue-partial-parse-error", Describe(dialoguePartial));

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }
}

'@
[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), $program, (New-Object System.Text.UTF8Encoding($false)))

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
    Write-Host 'nls-semantics-test FAILED' -ForegroundColor Red
    if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    exit 1
}

Write-Host ('nls-semantics-test PASSED (' + $resultLine + ')') -ForegroundColor Green
if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit 0