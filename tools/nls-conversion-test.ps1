<#
Read-only acceptance test for the P2-R10 bounded conversion boundary
(Task131 conversion requests/results, Task132 gml<->lua transpilation,
Task133 dialogue line preservation, C4 IR source-text snapshot).

Coverage:
  - C1: null request, unsupported pairs, failed parse results, IR error
    diagnostics, empty root conversion, deliverable/preview contract;
  - C2: gml->lua and lua->gml real output, target re-parse, IR structural
    comparison for both directions and both two-hop round trips, refusal
    diagnostics for unsupported syntax (while, .., #, exponent, vararg,
    unary +, bare block);
  - C3: dialogue byte-for-byte line preservation including CRLF and a
    missing final newline, rawLine/lineEnding/lineClass attributes, opaque
    control diagnostics, rebuilt-line warning, line-count mismatch,
    dialogue->gml refusal, ntl line round trip;
  - C4: IR source-text snapshot and irVersion serialization round trip,
    fixed top-level key order, legacy JSON read degradation, irVersion 3
    rejection.

This test links ONLY builder\Nls*.cs (BCL-only). Temp artifacts live in
%TEMP%\ntl-nls-conversion-test-*; nothing is written to the repository.

Usage: powershell -ExecutionPolicy Bypass -File tools\nls-conversion-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$srcRoot = Join-Path $repo 'builder'
$work = Join-Path $env:TEMP ('ntl-nls-conversion-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $srcRoot)) { Write-Host ('missing ' + $srcRoot) -ForegroundColor Red; exit 2 }
$sources = @(Get-ChildItem -Path $srcRoot -Filter 'Nls*.cs' -File | Sort-Object Name)
if ($sources.Count -lt 9) { Write-Host ('expected at least 9 builder\Nls*.cs files, found ' + $sources.Count) -ForegroundColor Red; exit 2 }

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
$proj = Join-Path $work 'nls-conversion-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>nls-conversion-test</AssemblyName>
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

    private static bool Throws<T>(Action action) where T : Exception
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

    private static bool HasCode(IReadOnlyList<NlsParseDiagnostic> diagnostics, string code)
    {
        return diagnostics.Any(d => d.Code == code);
    }

    private static NlsFrontendResult Parse(NlsLanguage language, string text)
    {
        var source = new NlsSourceText("input." + NlsLanguages.ToId(language), text, language);
        return new NlsFrontendRegistry().Parse(source);
    }

    private static NlsIrDocument Map(NlsLanguage language, string text)
    {
        var source = new NlsSourceText("input." + NlsLanguages.ToId(language), text, language);
        return NlsIrMapper.Map(source, new NlsFrontendRegistry().Parse(source));
    }

    private static NlsConversionResult ConvertText(NlsLanguage language, NlsConversionTarget target, string text)
    {
        return NlsConverter.Convert(NlsConversionRequest.FromSource(
            "input." + NlsLanguages.ToId(language), language, target, text));
    }

    private static NlsIrUnit RootUnit(NlsLanguage language)
    {
        return new NlsIrUnit(NlsIrKind.Root, NlsSpan.AtStart, language);
    }

    private static NlsIrDocument EmptyDocument(NlsLanguage language)
    {
        var document = new NlsIrDocument { Language = language, SourceFile = "empty." + NlsLanguages.ToId(language) };
        document.Units.Add(RootUnit(language));
        return document;
    }

    private static int Main()
    {
        // ---------- C4: source snapshot, irVersion, legacy JSON ----------
        var snapshotText = "var x = 1;\n";
        var snapshotMap = Map(NlsLanguage.Gml, snapshotText);
        Check(snapshotMap.SourceText == snapshotText, "ir-source-text-snapshot", snapshotMap.SourceText ?? "<null>");
        Check(snapshotMap.IrVersion == NlsIrDocument.CurrentIrVersion && NlsIrDocument.CurrentIrVersion == 2, "ir-version-current", snapshotMap.IrVersion.ToString());
        var snapshotJson = NlsIrSerializer.Serialize(snapshotMap);
        Check(snapshotJson.Contains("\"irVersion\": 2"), "ir-serialized-irVersion");
        Check(snapshotJson.Contains("\"sourceText\": \"var x = 1;\\n\""), "ir-serialized-sourceText");
        var snapshotRoundTrip = NlsIrSerializer.Deserialize(snapshotJson);
        Check(snapshotRoundTrip.SourceText == snapshotText && snapshotRoundTrip.IrVersion == 2, "ir-snapshot-roundtrip", (snapshotRoundTrip.SourceText ?? "<null>") + "/" + snapshotRoundTrip.IrVersion);
        var topKeys = new[] { "\"format\"", "\"version\"", "\"irVersion\"", "\"language\"", "\"sourceFile\"", "\"sourceText\"", "\"diagnostics\"", "\"units\"" };
        var topPositions = topKeys.Select(key => snapshotJson.IndexOf(key, StringComparison.Ordinal)).ToArray();
        Check(topPositions.All(p => p >= 0) && topPositions.SequenceEqual(topPositions.OrderBy(p => p)), "ir-top-level-key-order", string.Join(",", topPositions));

        const string legacyJson = """
{
  "format": "ntl-nls-ir",
  "version": 1,
  "language": "gml",
  "sourceFile": "legacy.gml",
  "diagnostics": [],
  "units": [
    {
      "kind": "root",
      "span": { "startLine": 1, "startColumn": 1, "endLine": 1, "endColumn": 1, "startOffset": 0, "length": 0 },
      "name": null,
      "value": null,
      "attributes": {},
      "children": []
    }
  ]
}
""";
        var legacy = NlsIrSerializer.Deserialize(legacyJson);
        Check(legacy.IrVersion == NlsIrDocument.LegacyIrVersion && legacy.IrVersion == 1, "legacy-json-version-fallback", legacy.IrVersion.ToString());
        Check(legacy.SourceText == null && legacy.Units.Count == 1 && legacy.Language == NlsLanguage.Gml, "legacy-json-readable-without-snapshot");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize(snapshotJson.Replace("\"irVersion\": 2", "\"irVersion\": 3"))), "ir-version-3-rejected");

        var tricky = new NlsIrDocument { Language = NlsLanguage.Dialogue, SourceFile = "t.dialogue", SourceText = "a \"q\" \\\\ b\n\u5BF9\u8BDD" };
        tricky.Units.Add(RootUnit(NlsLanguage.Dialogue));
        var trickyRoundTrip = NlsIrSerializer.Deserialize(NlsIrSerializer.Serialize(tricky));
        Check(trickyRoundTrip.SourceText == tricky.SourceText, "ir-snapshot-escapes-roundtrip");

        // ---------- C1: conversion boundary ----------
        var nullRequest = NlsConverter.Convert((NlsConversionRequest?)null);
        Check(nullRequest.Status == NlsConversionStatus.None && nullRequest.PrimaryFailureCode == "nls-convert-null-request", "c1-null-request", nullRequest.PrimaryFailureCode ?? "<null>");
        Check(nullRequest.OutputText == null && nullRequest.OutputIr == null && !nullRequest.Deliverable && nullRequest.HasErrors, "c1-null-request-no-output");

        var dialogueToGml = ConvertText(NlsLanguage.Dialogue, NlsConversionTarget.Gml, "hello\n");
        Check(dialogueToGml.PrimaryFailureCode == "nls-convert-unsupported-pair" && dialogueToGml.OutputText == null && !dialogueToGml.Deliverable, "c1-dialogue-to-gml-refused", dialogueToGml.PrimaryFailureCode ?? "<null>");
        Check(dialogueToGml.Diagnostics.Any(d => d.Message.Contains("formal dialogue")), "c1-dialogue-refusal-reason");

        var luaToNtl = ConvertText(NlsLanguage.Lua, NlsConversionTarget.Ntl, "local x = 1\n");
        Check(luaToNtl.PrimaryFailureCode == "nls-convert-unsupported-pair" && luaToNtl.OutputText == null, "c1-lua-to-ntl-refused", luaToNtl.PrimaryFailureCode ?? "<null>");

        var failedParse = Parse(NlsLanguage.Gml, "var x = ;");
        Check(!failedParse.Ok, "c1-failed-parse-fixture");
        var failedConvert = NlsConverter.Convert(NlsConversionRequest.FromParseResult(NlsConversionTarget.Lua, failedParse));
        Check(failedConvert.PrimaryFailureCode == "nls-convert-source-parse-failed" && !failedConvert.Deliverable && failedConvert.OutputText == null, "c1-failed-parse-refused", failedConvert.PrimaryFailureCode ?? "<null>");

        Check(Throws<ArgumentException>(() => NlsConversionRequest.FromParseResult(
            NlsConversionTarget.Lua,
            Parse(NlsLanguage.Gml, "var x = 1;"),
            new NlsSourceText("x.lua", string.Empty, NlsLanguage.Lua))), "c1-request-language-mismatch-throws");
        Check(Throws<ArgumentNullException>(() => NlsConversionRequest.FromIr(NlsConversionTarget.Lua, null!)), "c1-request-null-ir-throws");
        Check(Throws<ArgumentNullException>(() => NlsConversionRequest.FromSource("x.gml", NlsLanguage.Gml, NlsConversionTarget.Lua, null!)), "c1-request-null-text-throws");

        var errorIr = EmptyDocument(NlsLanguage.Gml);
        errorIr.Diagnostics.Add(new NlsParseDiagnostic("synthetic-error", NlsSeverity.Error, "synthetic", NlsSpan.AtStart));
        var errorIrResult = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Lua, errorIr));
        Check(errorIrResult.PrimaryFailureCode == "nls-convert-source-parse-failed" && errorIrResult.OutputText == null, "c1-ir-error-diagnostics-refused", errorIrResult.PrimaryFailureCode ?? "<null>");

        var emptyConvert = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Lua, EmptyDocument(NlsLanguage.Gml)));
        Check(emptyConvert.Succeeded && emptyConvert.Deliverable && emptyConvert.OutputText == string.Empty, "c1-empty-root-deliverable", emptyConvert.Status.ToString());

        Check(NlsConversionTargets.TryParse("lua", out var parsedTarget) && parsedTarget == NlsConversionTarget.Lua, "c1-target-try-parse");
        Check(NlsConversionTargets.ToLanguage(NlsConversionTarget.Dialogue) == NlsLanguage.Dialogue && NlsConversionTargets.ToId(NlsConversionTarget.Ntl) == "ntl", "c1-target-language-map");
        Check(NlsConversionMatrix.IsSupported(NlsLanguage.Gml, NlsConversionTarget.Lua) && !NlsConversionMatrix.IsSupported(NlsLanguage.Ntl, NlsConversionTarget.Gml), "c1-matrix");

        // ---------- C2: gml -> lua ----------
        const string gmlSource = "// header comment\n"
            + "function greet(name) {\n"
            + "    // inside function\n"
            + "    var greeting = \"Hello, \" + name;\n"
            + "    if (name == \"player\") {\n"
            + "        greeting = greeting + \"!\";\n"
            + "    } else if (name == \"npc\") {\n"
            + "        greeting = \"Hi\";\n"
            + "    } else {\n"
            + "        greeting = \"Hello\";\n"
            + "    }\n"
            + "    return greeting;\n"
            + "}\n"
            + "\n"
            + "var count = 0;\n"
            + "count = count + 1;\n"
            + "var flag = true;\n"
            + "var nothing = undefined;\n"
            + "var other = a.b.c;\n"
            + "var result = !flag || (count >= 2 && flag);\n"
            + "if (count != 0) {\n"
            + "    greet(\"player\");\n"
            + "}\n";
        var gmlParse = Parse(NlsLanguage.Gml, gmlSource);
        Check(gmlParse.Ok, "gml-source-parses", string.Join(";", gmlParse.Diagnostics.Select(d => d.Code)));
        var gmlIr = NlsIrMapper.Map(new NlsSourceText("input.gml", gmlSource, NlsLanguage.Gml), gmlParse);

        var gmlToLua = ConvertText(NlsLanguage.Gml, NlsConversionTarget.Lua, gmlSource);
        Check(gmlToLua.Succeeded && gmlToLua.Deliverable && !gmlToLua.HasErrors, "gml-to-lua-deliverable", gmlToLua.Status + "/" + (gmlToLua.PrimaryFailureCode ?? string.Empty));
        var luaText = gmlToLua.OutputText ?? string.Empty;
        Check(luaText.Contains("function greet(name)\n"), "gml-to-lua-function");
        Check(luaText.Contains("local greeting"), "gml-to-lua-variable");
        Check(luaText.Contains("elseif"), "gml-to-lua-elseif");
        Check(luaText.Contains("return greeting"), "gml-to-lua-return");
        Check(luaText.Contains(" and ") && luaText.Contains(" or ") && luaText.Contains("(not flag)"), "gml-to-lua-operators", luaText);
        Check(luaText.Contains("~="), "gml-to-lua-not-equal");
        Check(!luaText.Contains("//") && !luaText.Contains("/*"), "gml-to-lua-comment-style");
        Check(luaText.Contains("-- header comment") && luaText.Contains("-- inside function"), "gml-to-lua-comments-preserved");
        Check(luaText.Contains("nil"), "gml-to-lua-nil");
        var luaReparse = Parse(NlsLanguage.Lua, luaText);
        Check(luaReparse.Ok, "gml-to-lua-output-reparses", string.Join(";", luaReparse.Diagnostics.Select(d => d.Code)));
        Check(NlsIrShape.Equivalent(gmlIr, gmlToLua.OutputIr), "gml-to-lua-structure-equal", NlsIrShape.DescribeText(gmlIr) + " || " + NlsIrShape.DescribeText(gmlToLua.OutputIr));
        Check(gmlToLua.OutputIr != null && gmlToLua.OutputIr.Language == NlsLanguage.Lua && gmlToLua.OutputIr.SourceText == luaText, "gml-to-lua-output-ir");

        var fromParseResult = NlsConverter.Convert(NlsConversionRequest.FromParseResult(
            NlsConversionTarget.Lua, gmlParse, new NlsSourceText("input.gml", gmlSource, NlsLanguage.Gml)));
        Check(fromParseResult.Succeeded && fromParseResult.Deliverable, "gml-to-lua-from-parse-result");

        // ---------- C2: lua -> gml ----------
        const string luaSource = "-- header comment\n"
            + "function greet(name)\n"
            + "    -- inside function\n"
            + "    local greeting = \"Hello, \" + name\n"
            + "    if name == \"player\" then\n"
            + "        greeting = greeting + \"!\"\n"
            + "    elseif name == \"npc\" then\n"
            + "        greeting = \"Hi\"\n"
            + "    else\n"
            + "        greeting = \"Hello\"\n"
            + "    end\n"
            + "    return greeting\n"
            + "end\n"
            + "\n"
            + "local count = 0\n"
            + "count = count + 1\n"
            + "local flag = true\n"
            + "local nothing = nil\n"
            + "local result = not flag or (count >= 2 and flag)\n"
            + "if count ~= 0 then\n"
            + "    greet(\"player\")\n"
            + "end\n";
        var luaParse = Parse(NlsLanguage.Lua, luaSource);
        Check(luaParse.Ok, "lua-source-parses", string.Join(";", luaParse.Diagnostics.Select(d => d.Code)));
        var luaIr = NlsIrMapper.Map(new NlsSourceText("input.lua", luaSource, NlsLanguage.Lua), luaParse);

        var luaToGml = ConvertText(NlsLanguage.Lua, NlsConversionTarget.Gml, luaSource);
        Check(luaToGml.Succeeded && luaToGml.Deliverable, "lua-to-gml-deliverable", luaToGml.Status + "/" + (luaToGml.PrimaryFailureCode ?? string.Empty));
        var gmlText = luaToGml.OutputText ?? string.Empty;
        Check(gmlText.Contains("function greet(name) {"), "lua-to-gml-function");
        Check(gmlText.Contains("var greeting"), "lua-to-gml-variable");
        Check(gmlText.Contains("} else if ("), "lua-to-gml-elseif");
        Check(gmlText.Contains("undefined"), "lua-to-gml-undefined");
        Check(gmlText.Contains(" && ") && gmlText.Contains(" || ") && gmlText.Contains("!"), "lua-to-gml-operators");
        Check(gmlText.Contains("!="), "lua-to-gml-not-equal");
        Check(!gmlText.Contains("local "), "lua-to-gml-no-local");
        Check(Parse(NlsLanguage.Gml, gmlText).Ok, "lua-to-gml-output-reparses");
        Check(NlsIrShape.Equivalent(luaIr, luaToGml.OutputIr), "lua-to-gml-structure-equal", NlsIrShape.DescribeText(luaIr) + " || " + NlsIrShape.DescribeText(luaToGml.OutputIr));

        // ---------- C2: two-hop structural round trips ----------
        var gmlBack = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Gml, gmlToLua.OutputIr!));
        Check(gmlBack.Succeeded && gmlBack.Deliverable, "gml-lua-gml-deliverable", gmlBack.PrimaryFailureCode ?? string.Empty);
        Check(NlsIrShape.Equivalent(gmlIr, gmlBack.OutputIr), "gml-lua-gml-structure-equal");
        var luaBack = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Lua, luaToGml.OutputIr!));
        Check(luaBack.Succeeded && luaBack.Deliverable, "lua-gml-lua-deliverable", luaBack.PrimaryFailureCode ?? string.Empty);
        Check(NlsIrShape.Equivalent(luaIr, luaBack.OutputIr), "lua-gml-lua-structure-equal");

        // ---------- C2: unsupported syntax refusals ----------
        const string whileLua = "while x do\n  x = x + 1\nend\n";
        Check(!Parse(NlsLanguage.Lua, whileLua).Ok, "lua-while-rejected-by-frontend");
        var whileConvert = ConvertText(NlsLanguage.Lua, NlsConversionTarget.Gml, whileLua);
        Check(whileConvert.PrimaryFailureCode == "nls-convert-source-parse-failed" && whileConvert.OutputText == null && !whileConvert.Deliverable, "lua-while-refused", whileConvert.PrimaryFailureCode ?? "<null>");

        var concatConvert = ConvertText(NlsLanguage.Lua, NlsConversionTarget.Gml, "local x = a .. b\n");
        Check(concatConvert.PrimaryFailureCode == "nls-convert-unrepresentable-binary" && concatConvert.OutputText == null, "lua-concat-refused", concatConvert.PrimaryFailureCode ?? "<null>");

        var lengthConvert = ConvertText(NlsLanguage.Lua, NlsConversionTarget.Gml, "local x = #t\n");
        Check(lengthConvert.PrimaryFailureCode == "nls-convert-unrepresentable-unary" && lengthConvert.OutputText == null, "lua-length-refused", lengthConvert.PrimaryFailureCode ?? "<null>");

        var exponentConvert = ConvertText(NlsLanguage.Gml, NlsConversionTarget.Lua, "var x = 1e3;\n");
        Check(exponentConvert.PrimaryFailureCode == "nls-convert-unrepresentable-number" && exponentConvert.OutputText == null, "gml-exponent-refused", exponentConvert.PrimaryFailureCode ?? "<null>");

        var varargConvert = ConvertText(NlsLanguage.Lua, NlsConversionTarget.Gml, "function f(...)\n  return 1\nend\n");
        Check(varargConvert.PrimaryFailureCode == "nls-convert-unrepresentable-parameter" && varargConvert.OutputText == null, "lua-vararg-refused", varargConvert.PrimaryFailureCode ?? "<null>");

        var plusConvert = ConvertText(NlsLanguage.Gml, NlsConversionTarget.Lua, "var x = +1;\n");
        Check(plusConvert.PrimaryFailureCode == "nls-convert-unrepresentable-unary" && plusConvert.OutputText == null, "gml-unary-plus-refused", plusConvert.PrimaryFailureCode ?? "<null>");

        var blockConvert = ConvertText(NlsLanguage.Gml, NlsConversionTarget.Lua, "{\n  var x = 1;\n}\n");
        Check(blockConvert.PrimaryFailureCode == "nls-convert-unsupported-unit" && blockConvert.OutputText == null, "gml-bare-block-refused", blockConvert.PrimaryFailureCode ?? "<null>");

        // ---------- C2: block comment conversion ----------
        const string blockCommentGml = "/* first line\nsecond line */\nvar x = 1;\n";
        var blockCommentResult = ConvertText(NlsLanguage.Gml, NlsConversionTarget.Lua, blockCommentGml);
        Check(blockCommentResult.Succeeded && blockCommentResult.Deliverable, "gml-block-comment-deliverable", blockCommentResult.PrimaryFailureCode ?? string.Empty);
        Check((blockCommentResult.OutputText ?? string.Empty).Contains("--[[ first line\nsecond line ]]"), "gml-block-comment-to-lua-long", blockCommentResult.OutputText ?? "<null>");
        Check(NlsIrShape.Equivalent(Map(NlsLanguage.Gml, blockCommentGml), blockCommentResult.OutputIr), "gml-block-comment-structure-equal");

        // ---------- C3: dialogue line preservation ----------
        const string dialogueSource = "* Susie\r\n    We should go.\r\n[Yes]\r\n/face happy\r\n\\F[face]";
        var dialogueParse = Parse(NlsLanguage.Dialogue, dialogueSource);
        Check(dialogueParse.Ok, "dialogue-source-parses", string.Join(";", dialogueParse.Diagnostics.Select(d => d.Code)));
        Check(dialogueParse.Tree != null && dialogueParse.Tree.Children.Count == 5, "dialogue-line-count", dialogueParse.Tree == null ? "<null>" : dialogueParse.Tree.Children.Count.ToString());

        var dialogueToDialogue = ConvertText(NlsLanguage.Dialogue, NlsConversionTarget.Dialogue, dialogueSource);
        Check(dialogueToDialogue.Succeeded && dialogueToDialogue.Deliverable, "dialogue-to-dialogue-deliverable", dialogueToDialogue.PrimaryFailureCode ?? string.Empty);
        Check(dialogueToDialogue.OutputText == dialogueSource, "dialogue-byte-for-byte-roundtrip");
        Check(dialogueToDialogue.OutputIr != null && dialogueToDialogue.OutputIr.Units.Count == 1 && dialogueToDialogue.OutputIr.Units[0].Children.Count == 5, "dialogue-output-ir-lines");
        var dialogueRoot = dialogueToDialogue.OutputIr!.Units[0];
        Check(dialogueRoot.Children[0].Attributes.TryGetValue("rawLine", out var raw0) && raw0 == "* Susie", "dialogue-raw-line-attribute");
        Check(dialogueRoot.Children[0].Attributes.TryGetValue("lineEnding", out var eol0) && eol0 == "\r\n", "dialogue-line-ending-attribute", eol0 ?? "<null>");
        Check(dialogueRoot.Children[4].Attributes.TryGetValue("lineEnding", out var eol4) && eol4 == string.Empty, "dialogue-last-line-no-ending", eol4 ?? "<null>");
        Check(dialogueRoot.Children[3].Attributes.TryGetValue("lineClass", out var class3) && class3 == "control", "dialogue-line-class-attribute", class3 ?? "<null>");
        Check(HasCode(dialogueToDialogue.Diagnostics, "nls-convert-dialogue-command-opaque"), "dialogue-command-opaque-info");
        Check(HasCode(dialogueToDialogue.Diagnostics, "nls-convert-dialogue-control-opaque"), "dialogue-control-opaque-info");
        Check(dialogueToDialogue.Diagnostics.All(d => d.Severity != NlsSeverity.Error), "dialogue-opaque-is-not-an-error");
        Check(NlsIrShape.Equivalent(Map(NlsLanguage.Dialogue, dialogueSource), dialogueToDialogue.OutputIr), "dialogue-structure-equal");

        var dialogueLines = NlsConverter.DialogueLinesToIr(new NlsSourceText("m.dialogue", dialogueSource, NlsLanguage.Dialogue));
        Check(dialogueLines.Succeeded && dialogueLines.OutputText == dialogueSource && dialogueLines.OutputIr != null && dialogueLines.OutputIr.SourceText == dialogueSource, "dialogue-lines-to-ir");

        const string opaqueText = "Hello%name & goodbye.\n";
        var opaqueResult = ConvertText(NlsLanguage.Dialogue, NlsConversionTarget.Dialogue, opaqueText);
        Check(opaqueResult.Succeeded && opaqueResult.OutputText == opaqueText, "dialogue-template-separator-preserved");
        Check(HasCode(opaqueResult.Diagnostics, "nls-convert-dialogue-template-opaque") && HasCode(opaqueResult.Diagnostics, "nls-convert-dialogue-separator-opaque"), "dialogue-template-separator-info");

        var rebuiltDocument = new NlsIrDocument { Language = NlsLanguage.Dialogue, SourceFile = "rebuilt.dialogue" };
        var rebuiltRoot = RootUnit(NlsLanguage.Dialogue);
        rebuiltRoot.Add(new NlsIrUnit(NlsIrKind.Speaker, NlsSpan.AtStart, NlsLanguage.Dialogue) { Name = "* Susie", Value = "Susie" });
        rebuiltRoot.Add(new NlsIrUnit(NlsIrKind.Text, NlsSpan.AtStart, NlsLanguage.Dialogue) { Name = "Hello", Value = "Hello" });
        rebuiltRoot.Add(new NlsIrUnit(NlsIrKind.Blank, NlsSpan.AtStart, NlsLanguage.Dialogue));
        rebuiltDocument.Units.Add(rebuiltRoot);
        var rebuiltResult = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Dialogue, rebuiltDocument));
        Check(rebuiltResult.Succeeded && rebuiltResult.Deliverable && rebuiltResult.OutputText == "* Susie\nHello\n\n", "dialogue-rebuilt-lines", rebuiltResult.OutputText ?? "<null>");
        Check(HasCode(rebuiltResult.Diagnostics, "nls-convert-raw-line-rebuilt"), "dialogue-rebuilt-warning");

        var mismatchDocument = new NlsIrDocument { Language = NlsLanguage.Dialogue, SourceText = "only one line\n" };
        var mismatchRoot = RootUnit(NlsLanguage.Dialogue);
        mismatchRoot.Add(new NlsIrUnit(NlsIrKind.Text, NlsSpan.AtStart, NlsLanguage.Dialogue) { Name = "one", Value = "one" });
        mismatchRoot.Add(new NlsIrUnit(NlsIrKind.Text, NlsSpan.AtStart, NlsLanguage.Dialogue) { Name = "two", Value = "two" });
        mismatchDocument.Units.Add(mismatchRoot);
        var mismatchResult = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Dialogue, mismatchDocument));
        Check(mismatchResult.PrimaryFailureCode == "nls-convert-line-count-mismatch" && mismatchResult.OutputText == null, "dialogue-line-count-mismatch-refused", mismatchResult.PrimaryFailureCode ?? "<null>");

        var badLineDocument = new NlsIrDocument { Language = NlsLanguage.Dialogue, SourceText = "hello\n" };
        var badLineRoot = RootUnit(NlsLanguage.Dialogue);
        badLineRoot.Add(new NlsIrUnit(NlsIrKind.Command, NlsSpan.AtStart, NlsLanguage.Dialogue) { Name = "hello" });
        badLineDocument.Units.Add(badLineRoot);
        var badLineResult = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Dialogue, badLineDocument));
        Check(badLineResult.PrimaryFailureCode == "nls-convert-unsupported-line" && badLineResult.OutputText == null, "dialogue-unsupported-line-refused", badLineResult.PrimaryFailureCode ?? "<null>");

        // ---------- C3: ntl line preservation ----------
        const string ntlSource = "# comment\nshow text\n";
        var ntlParse = Parse(NlsLanguage.Ntl, ntlSource);
        Check(ntlParse.Ok, "ntl-source-parses", string.Join(";", ntlParse.Diagnostics.Select(d => d.Code)));
        var ntlResult = ConvertText(NlsLanguage.Ntl, NlsConversionTarget.Ntl, ntlSource);
        Check(ntlResult.Succeeded && ntlResult.Deliverable && ntlResult.OutputText == ntlSource, "ntl-byte-for-byte-roundtrip");
        Check(ntlResult.OutputIr != null && ntlResult.OutputIr.Units[0].Children.Count == 2, "ntl-output-ir-lines");
        Check(ntlResult.OutputIr!.Units[0].Children[0].Attributes.TryGetValue("lineClass", out var ntlClass0) && ntlClass0 == "comment", "ntl-comment-line-class");
        Check(ntlResult.OutputIr!.Units[0].Children[1].Attributes.TryGetValue("lineClass", out var ntlClass1) && ntlClass1 == "command", "ntl-command-line-class");

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

Push-Location $work
$output = & $dotnet run --project $proj -c Release --nologo 2>&1
$exit = $LASTEXITCODE
Pop-Location
$output | ForEach-Object { Write-Host $_ }
$lastLine = ($output | Select-Object -Last 1).ToString()
$match = [regex]::Match($lastLine, '^RESULT: OK checks=(\d+) failures=0$')
if ($exit -ne 0 -or -not $match.Success) {
    Write-Host ('conversion test failed: exit=' + $exit + ' last=' + $lastLine) -ForegroundColor Red
    if (-not $keep) { Remove-Item -Recurse -Force $work }
    exit 1
}
Write-Host ('RESULT: OK checks=' + $match.Groups[1].Value + ' failures=0') -ForegroundColor Green
if (-not $keep) { Remove-Item -Recurse -Force $work }
exit 0
