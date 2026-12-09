<#
Read-only compatibility test for the P2-R10 close-out (Task135).

Coverage:
  - call chain: frontend -> IR -> semantic analysis -> diagnostics;
  - conversion round trips: gml->lua->gml and lua->gml with IR structural equivalence;
  - dialogue/ntl line preservation (LF, CRLF, missing final newline);
  - refusal of unsupported syntax without writable output;
  - IR serialization fidelity, legacy read, irVersion rejection;
  - failure isolation (no static contamination between calls);
  - 117-A project-check CLI regression (valid / unsupported version / absolute mod path).

This test links ONLY builder\Nls*.cs (BCL-only) and requires a previously built
gui Release CLI for the project-check regression. Temp artifacts live in
%TEMP%\ntl-nls-compat-test-*; nothing is written to the repository.

Usage: powershell -ExecutionPolicy Bypass -File tools\nls-compat-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$srcRoot = Join-Path $repo 'builder'
$dll = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.dll'
$work = Join-Path $env:TEMP ('ntl-nls-compat-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $srcRoot)) { Write-Host ('missing ' + $srcRoot) -ForegroundColor Red; exit 2 }
$sources = @(Get-ChildItem -Path $srcRoot -Filter 'Nls*.cs' -File | Sort-Object Name)
if ($sources.Count -lt 12) { Write-Host ('expected at least 12 builder\Nls*.cs files, found ' + $sources.Count) -ForegroundColor Red; exit 2 }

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
$proj = Join-Path $work 'nls-compat-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>nls-compat-test</AssemblyName>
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

Write-Host ('dotnet: ' + $dotnet)
Write-Host ('sources: ' + $sources.Count + ' builder\Nls*.cs')
Write-Host ('cmd: ' + $dotnet + ' run --project ' + $proj + ' -c Release --nologo')

[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), @'
using System;
using System.Collections.Generic;
using System.Linq;
using Neutraled.Builder;

internal static class CompatProgram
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
        catch
        {
            return false;
        }
    }

    private static string Codes(IEnumerable<NlsParseDiagnostic> diagnostics)
    {
        return string.Join(",", diagnostics.Select(d => d.Code));
    }

    private static bool HasCode(IEnumerable<NlsParseDiagnostic> diagnostics, string code)
    {
        return diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));
    }

    private static NlsSourceText Src(string file, NlsLanguage language, string text)
    {
        return new NlsSourceText(file, text, language);
    }

    private static int Main()
    {
        var gmlText = "var a = 1;\nfunction f(x) {\n  return x + a;\n}\nf(a);\n";
        var gml = Src("a.gml", NlsLanguage.Gml, gmlText);
        var registry = new NlsFrontendRegistry();

        // ---------- A. frontend -> IR -> semantics -> diagnostics ----------
        var parse = registry.Parse(gml);
        Check(parse.Ok, "chain/parse-ok", Codes(parse.Diagnostics));
        Check(parse.Tree != null, "chain/parse-tree");
        Check(parse.Language == NlsLanguage.Gml, "chain/parse-language");

        var ir = NlsIrMapper.Map(gml, parse);
        Check(ir.SourceText == gmlText, "chain/ir-source-snapshot");
        Check(ir.IrVersion == NlsIrDocument.CurrentIrVersion, "chain/ir-version2");
        Check(ir.Units.Count > 0, "chain/ir-units");
        Check(NlsIrValidator.Validate(ir).Count == 0, "chain/ir-validator-clean", Codes(NlsIrValidator.Validate(ir)));

        var analysis = NlsSemanticAnalyzer.AnalyzeSource(gml);
        Check(analysis.ErrorCount == 0, "sem/clean-no-errors", Codes(ir.Diagnostics) + "|" + AnalysisCodes(analysis.Diagnostics));
        Check(!analysis.HasErrors, "sem/clean-can-continue");
        Check(analysis.SourceFile == "a.gml", "sem/source-file");
        Check(analysis.Language == NlsLanguage.Gml, "sem/language");

        var dup = NlsSemanticAnalyzer.AnalyzeSource(Src("dup.gml", NlsLanguage.Gml, "var a = 1;\nvar a = 2;\n"));
        Check(dup.HasCode("nls-semantic-duplicate-declaration"), "sem/duplicate-declaration", AnalysisCodes(dup.Diagnostics));
        Check(dup.HasErrors, "sem/duplicate-is-error");
        Check(!dup.CanContinue, "sem/duplicate-cannot-continue");

        var undeclared = NlsSemanticAnalyzer.AnalyzeSource(Src("u.gml", NlsLanguage.Gml, "foo();\n"));
        Check(undeclared.HasCode("nls-semantic-undeclared-reference"), "sem/undeclared-reference", AnalysisCodes(undeclared.Diagnostics));

        var luaText = "local a = 1\nfunction f(x)\n  return x + a\nend\nf(a)\n";
        var lua = Src("a.lua", NlsLanguage.Lua, luaText);
        var luaParse = registry.Parse(lua);
        Check(luaParse.Ok, "chain/lua-parse-ok", Codes(luaParse.Diagnostics));
        var luaIr = NlsIrMapper.Map(lua, luaParse);
        Check(luaIr.Units.Count > 0, "chain/lua-ir-units");

        var mismatch = NlsSemanticAnalyzer.AnalyzeParseResult(luaParse, gml);
        Check(mismatch.HasCode("nls-semantic-language-mismatch"), "sem/language-mismatch", AnalysisCodes(mismatch.Diagnostics));
        Check(NlsSemanticAnalyzer.AnalyzeSource(null).HasCode("nls-semantic-null-input"), "sem/null-input");

        // ---------- B. failure isolation (no static contamination) ----------
        var broken = NlsSemanticAnalyzer.AnalyzeSource(Src("bad.gml", NlsLanguage.Gml, "function {\n"));
        Check(broken.HasErrors, "isolation/broken-source-has-errors", AnalysisCodes(broken.Diagnostics));
        var afterBroken = NlsSemanticAnalyzer.AnalyzeSource(gml);
        Check(afterBroken.ErrorCount == 0, "isolation/clean-after-broken", AnalysisCodes(afterBroken.Diagnostics));
        var a1 = NlsSemanticAnalyzer.AnalyzeSource(gml);
        var a2 = NlsSemanticAnalyzer.AnalyzeSource(gml);
        Check(AnalysisCodes(a1.Diagnostics) == AnalysisCodes(a2.Diagnostics), "isolation/deterministic-analysis");

        // ---------- C. IR serialization fidelity ----------
        var json = NlsIrSerializer.Serialize(ir);
        Check(json.StartsWith("{\n  \"format\": \"ntl-nls-ir\"", StringComparison.Ordinal), "ser/format-prefix");
        Check(json.Contains("\"irVersion\": 2", StringComparison.Ordinal), "ser/ir-version2");
        Check(json.Contains("\"sourceText\":", StringComparison.Ordinal), "ser/source-text-key");
        var round = NlsIrSerializer.Deserialize(json);
        Check(round.IrVersion == 2, "ser/roundtrip-version");
        Check(round.SourceText == gmlText, "ser/roundtrip-source");
        Check(round.Units.Count == ir.Units.Count, "ser/roundtrip-units");
        Check(NlsIrSerializer.Serialize(round) == json, "ser/roundtrip-stable");

        var legacy = NlsIrSerializer.Deserialize("{\"format\": \"ntl-nls-ir\",\"version\":1,\"language\":\"gml\",\"sourceFile\":\"a.gml\",\"diagnostics\":[],\"units\":[]}");
        Check(legacy.IrVersion == NlsIrDocument.LegacyIrVersion, "ser/legacy-version");
        Check(legacy.SourceText == null, "ser/legacy-no-snapshot");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize(json.Replace("\"irVersion\": 2", "\"irVersion\": 3"))), "ser/reject-ir-version3");
        Check(Throws<NlsIrFormatException>(() => NlsIrSerializer.Deserialize("{not json")), "ser/reject-broken-json");

        // ---------- D. conversion round trips ----------
        var toLua = NlsConverter.Convert(NlsConversionRequest.FromSource("a.gml", NlsLanguage.Gml, NlsConversionTarget.Lua, gmlText));
        Check(toLua.Succeeded, "conv/gml-to-lua-succeeded", Codes(toLua.Diagnostics));
        Check(toLua.Deliverable, "conv/gml-to-lua-deliverable");
        Check(toLua.OutputText != null && toLua.OutputText.Contains("local ", StringComparison.Ordinal), "conv/gml-to-lua-local", toLua.OutputText ?? "<null>");
        Check(toLua.OutputIr != null, "conv/gml-to-lua-ir");
        Check(!toLua.HasErrors, "conv/gml-to-lua-no-errors", Codes(toLua.Diagnostics));

        var backGml = NlsConverter.Convert(NlsConversionRequest.FromIr(NlsConversionTarget.Gml, toLua.OutputIr!));
        Check(backGml.Deliverable, "conv/lua-back-to-gml-deliverable", Codes(backGml.Diagnostics));
        Check(backGml.OutputText != null && backGml.OutputText.Contains("var ", StringComparison.Ordinal), "conv/lua-back-to-gml-var");
        Check(NlsIrShape.Equivalent(ir, backGml.OutputIr), "conv/gml-lua-gml-equivalent");

        var toGml = NlsConverter.Convert(NlsConversionRequest.FromSource("a.lua", NlsLanguage.Lua, NlsConversionTarget.Gml, luaText));
        Check(toGml.Deliverable, "conv/lua-to-gml-deliverable", Codes(toGml.Diagnostics));
        Check(toGml.OutputText != null && toGml.OutputText.Contains("function ", StringComparison.Ordinal), "conv/lua-to-gml-function");
        Check(NlsIrShape.Equivalent(luaIr, toGml.OutputIr), "conv/lua-gml-equivalent");

        // ---------- E. refusals ----------
        var gmlToDialogue = NlsConverter.Convert(NlsConversionRequest.FromSource("a.gml", NlsLanguage.Gml, NlsConversionTarget.Dialogue, gmlText));
        Check(gmlToDialogue.Status == NlsConversionStatus.None, "refuse/gml-to-dialogue-none", Codes(gmlToDialogue.Diagnostics));
        Check(gmlToDialogue.PrimaryFailureCode == "nls-convert-unsupported-pair", "refuse/unsupported-pair-code", gmlToDialogue.PrimaryFailureCode ?? "<null>");
        Check(gmlToDialogue.OutputText == null, "refuse/no-writable-text");

        var whileLua = NlsConverter.Convert(NlsConversionRequest.FromSource("w.lua", NlsLanguage.Lua, NlsConversionTarget.Gml, "while true do\nend\n"));
        Check(!whileLua.Deliverable, "refuse/lua-while-not-deliverable", Codes(whileLua.Diagnostics));
        Check(whileLua.PrimaryFailureCode != null, "refuse/lua-while-has-code", whileLua.PrimaryFailureCode ?? "<null>");

        var concat = NlsConverter.Convert(NlsConversionRequest.FromSource("c.lua", NlsLanguage.Lua, NlsConversionTarget.Gml, "local s = \"a\" .. \"b\"\n"));
        Check(!concat.Deliverable, "refuse/lua-concat-not-deliverable", Codes(concat.Diagnostics));

        var nullReq = NlsConverter.Convert((NlsConversionRequest?)null);
        Check(nullReq.Status == NlsConversionStatus.None, "refuse/null-request-none");
        Check(nullReq.PrimaryFailureCode == "nls-convert-null-request", "refuse/null-request-code", nullReq.PrimaryFailureCode ?? "<null>");

        var afterRefusal = NlsConverter.Convert(NlsConversionRequest.FromSource("a.gml", NlsLanguage.Gml, NlsConversionTarget.Lua, gmlText));
        Check(afterRefusal.Deliverable, "isolation/convert-after-refusal", Codes(afterRefusal.Diagnostics));

        // ---------- F. dialogue line preservation ----------
        var dlgText = "* Hello\n/face 1\n";
        var dlg = NlsConverter.DialogueLinesToIr(Src("t.dialogue", NlsLanguage.Dialogue, dlgText));
        Check(dlg.Status != NlsConversionStatus.None, "dlg/status-not-none", Codes(dlg.Diagnostics));
        Check(dlg.OutputIr != null, "dlg/ir-present");
        Check(dlg.OutputIr != null && dlg.OutputIr.SourceText == dlgText, "dlg/source-snapshot");
        Check(dlg.OutputIr != null && dlg.OutputIr.Units.Count == 1 && dlg.OutputIr.Units[0].Children.Count == 2, "dlg/two-lines");
        var line0 = dlg.OutputIr?.Units[0].Children[0];
        Check(line0 != null && line0.Attributes.ContainsKey("rawLine"), "dlg/attr-rawline");
        Check(line0 != null && line0.Attributes.ContainsKey("lineEnding"), "dlg/attr-lineending");
        Check(line0 != null && line0.Attributes.ContainsKey("lineClass"), "dlg/attr-lineclass");
        Check(line0 != null && line0.Attributes["rawLine"] == "* Hello", "dlg/rawline-value");
        Check(line0 != null && line0.Attributes["lineEnding"] == "\n", "dlg/lf-lineending");
        Check(HasCode(dlg.Diagnostics, "nls-convert-dialogue-command-opaque"), "dlg/opaque-command-info", Codes(dlg.Diagnostics));

        var crlfText = "* Hi\r\n* Bye";
        var crlf = NlsConverter.DialogueLinesToIr(Src("t2.dialogue", NlsLanguage.Dialogue, crlfText));
        Check(crlf.OutputIr != null && crlf.OutputIr.SourceText == crlfText, "dlg/crlf-snapshot");
        Check(crlf.OutputIr != null && crlf.OutputIr.Units.Count == 1 && crlf.OutputIr.Units[0].Children.Count == 2, "dlg/crlf-lines");
        Check(crlf.OutputIr != null && crlf.OutputIr.Units[0].Children[0].Attributes["lineEnding"] == "\r\n", "dlg/crlf-lineending");
        Check(crlf.OutputIr != null && crlf.OutputIr.Units[0].Children[0].Attributes["rawLine"] == "* Hi", "dlg/crlf-rawline");
        var dlgJson = NlsIrSerializer.Serialize(crlf.OutputIr);
        var dlgBack = NlsIrSerializer.Deserialize(dlgJson);
        Check(dlgBack.SourceText == crlfText, "dlg/serialized-snapshot");
        Check(dlgBack.Units.Count == 1 && dlgBack.Units[0].Children.Count == 2 && dlgBack.Units[0].Children[0].Attributes["rawLine"] == "* Hi", "dlg/serialized-attrs");
        Check(crlf.Status != NlsConversionStatus.None && crlf.OutputIr!.Units[0].Children[1].Attributes["rawLine"] == "* Bye", "dlg/last-line-no-trailing-newline");

        // ---------- G. determinism ----------
        var c1 = NlsConverter.Convert(NlsConversionRequest.FromSource("a.gml", NlsLanguage.Gml, NlsConversionTarget.Lua, gmlText));
        var c2 = NlsConverter.Convert(NlsConversionRequest.FromSource("a.gml", NlsLanguage.Gml, NlsConversionTarget.Lua, gmlText));
        Check(c1.OutputText == c2.OutputText, "det/conversion-stable");
        Check(NlsIrSerializer.Serialize(NlsIrMapper.Map(gml, registry.Parse(gml))) == json, "det/ir-json-stable");

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }

    private static string AnalysisCodes(IEnumerable<NlsAnalysisDiagnostic> diagnostics)
    {
        return string.Join(",", diagnostics.Select(d => d.Code));
    }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

Push-Location $work
$ErrorActionPreference = 'Continue'
$output = & $dotnet run --project $proj -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
$exit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
Pop-Location
$output | ForEach-Object { Write-Host $_ }
$lastLine = ''
if (@($output).Count -gt 0) { $lastLine = (@($output) | Select-Object -Last 1).ToString() }
$match = [regex]::Match($lastLine, '^RESULT: OK checks=(\d+) failures=0$')
if ($exit -ne 0 -or -not $match.Success) {
    Write-Host ('compat test failed: exit=' + $exit + ' last=' + $lastLine) -ForegroundColor Red
    if (-not $keep) { Remove-Item -Recurse -Force $work }
    exit 1
}
$nlsChecks = [int]$match.Groups[1].Value

# ---- 117-A project-check CLI regression -------------------------------------------
if (-not (Test-Path -LiteralPath $dll)) {
    Write-Host ('SKIP: gui Release CLI not found at ' + $dll + '; build it first (dotnet build gui -c Release)') -ForegroundColor Yellow
    if (-not $keep) { Remove-Item -Recurse -Force $work }
    exit 2
}

Write-Host ('cli: ' + $dll + ' --project-check <case>')
$fixtures = Join-Path $work 'fixtures'
New-Item -ItemType Directory -Force -Path $fixtures | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)
$cliChecks = 0
$cliFails = 0

function Check-Cli([bool]$ok, [string]$label, [string]$detail) {
    $script:cliChecks++
    if ($ok) { Write-Host ('PASS ' + $label); return }
    $script:cliFails++
    Write-Host ('FAIL ' + $label + ' :: ' + $detail)
}

function New-Fixture([string]$name, [string]$json) {
    $dir = Join-Path $fixtures $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $dir 'game') | Out-Null
    [System.IO.File]::WriteAllBytes((Join-Path $dir 'game\data.win'), [byte[]](1, 2, 3, 4))
    [System.IO.File]::WriteAllText((Join-Path $dir 'project.json'), $json, $utf8)
    return $dir
}

function Invoke-Cli([string]$target) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $dotnet
    $psi.Arguments = '"' + $dll + '" --project-check "' + $target + '"'
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $psi.WorkingDirectory = $work
    $proc = [System.Diagnostics.Process]::Start($psi)
    $out = $proc.StandardOutput.ReadToEnd()
    $err = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()
    return [pscustomobject]@{ Exit = $proc.ExitCode; Out = $out; Err = $err }
}

function Invoke-CliCase([string]$label, [string]$dir, [int]$expectedExit, [string]$expectCode) {
    $r = Invoke-Cli $dir
    $text = $r.Out
    if ($null -eq $text) { $text = '' }
    $text = $text.TrimStart([char]0xFEFF).Trim()
    $parsed = $null
    $jsonOk = $false
    if ($text.Length -gt 0) {
        try { $parsed = $text | ConvertFrom-Json; $jsonOk = ($text.StartsWith('{') -and $text.EndsWith('}')) } catch { $jsonOk = $false }
    }
    $codes = ''
    if ($null -ne $parsed -and $null -ne $parsed.diagnostics) { $codes = (($parsed.diagnostics | ForEach-Object { $_.code }) -join ',') }
    $detail = 'exit=' + $r.Exit + ' expected=' + $expectedExit + ' codes=' + $codes
    if ($r.Err) { $detail = $detail + ' stderr=' + $r.Err.Trim() }
    $ok = $jsonOk -and ($r.Exit -eq $expectedExit)
    if ($ok -and $null -ne $parsed) { $ok = ($parsed.command -eq 'project-check') -and ($parsed.exitCode -eq $r.Exit) }
    if ($ok -and $expectCode.Length -gt 0) { $ok = @($parsed.diagnostics | Where-Object { $_.code -eq $expectCode }).Count -ge 1 }
    Check-Cli $ok $label $detail
}

$validJson = @'
{ "schemaVersion": "1.0", "id": "compat-valid", "displayName": "Compat Valid", "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "game/data.win" } }
'@
$badVersionJson = @'
{ "schemaVersion": "2.0", "id": "compat-badver", "displayName": "Compat Bad Version", "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "game/data.win" } }
'@
$absModJson = @'
{ "schemaVersion": "1.0", "id": "compat-absmod", "displayName": "Compat Abs Mod", "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "game/data.win" }, "mods": [ { "path": "C:/abs/mod" } ] }
'@

Invoke-CliCase 'cli/project-check-valid-exit-0' (New-Fixture 'valid' $validJson) 0 ''
Invoke-CliCase 'cli/project-check-version-exit-3' (New-Fixture 'badver' $badVersionJson) 3 'nls-proj-version-unsupported'
Invoke-CliCase 'cli/project-check-absolute-mod-exit-3' (New-Fixture 'absmod' $absModJson) 3 'nls-proj-mod-path-absolute'

$totalChecks = $nlsChecks + $cliChecks
if ($cliFails -ne 0) {
    Write-Host ('RESULT: FAIL checks=' + $totalChecks + ' failures=' + $cliFails) -ForegroundColor Red
    if (-not $keep) { Remove-Item -Recurse -Force $work }
    exit 1
}

Write-Host ('RESULT: OK checks=' + $totalChecks + ' failures=0') -ForegroundColor Green
if (-not $keep) { Remove-Item -Recurse -Force $work }
exit 0
