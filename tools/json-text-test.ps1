<#
Read-only regression for the Task117-A first implementation slice (builder\JsonText.cs).

Goals:
  - the slice compiles standalone: the temporary test project links ONLY builder\JsonText.cs (no builder project reference,
    no UTMT/SharpCompress), which is what keeps the file BCL-only and portable to a future Task117 library;
  - valid JSON parses, unknown fields survive on every level (top level / nested object / opaque languageUnits element),
    and array / scalar roots report the right RootKind;
  - invalid JSON fails deterministically with a stable code and 1-based line/column (same input twice, same result);
  - empty / whitespace / null text have their own stable codes;
  - duplicate object keys parse, are reported as JSON Pointer paths, and keep last-one-wins without throwing;
  - strict RFC 8259 only: comments and trailing commas are rejected (tolerance is an open decision, not assumed here);
  - re-serialization still contains an unknown field.
  - R6 hardening: JSON Pointer escaping ("/" -> ~1, "~" -> ~0, combined ~0~1, nested parents, array indices),
    duplicate-key boundaries (each extra repeat counted, different objects and top-vs-nested never confused),
    root kinds true/false/empty object/empty array, raw number text preservation, depth limit 64, and the exact
    line of a syntax error;
  - duplicate-key last-wins is a PROVISIONAL slice behaviour; it is NOT final Project Model semantics.
  - R7 hardening: the BOM / encoding boundary - a UTF-8 BOM is stripped by the byte layer (StreamReader / File.ReadAllText)
    and rejected by the text layer when it reaches JsonText.Read as a leading U+FEFF; empty vs BOM-only stay distinct.

Not covered here (deliberately): project.json field semantics, schemaVersion normalization, diagnostics envelope,
path rules, dataSource probing, .ntl/, locks, write-back. Those are NOT implemented by this slice.

All temp artifacts live in %TEMP%\ntl-json-text-test-*; nothing is written to the repository.
Usage: powershell -ExecutionPolicy Bypass -File tools\json-text-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$src = Join-Path $repo 'builder\JsonText.cs'
$work = Join-Path $env:TEMP ('ntl-json-text-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $src)) { Write-Host ('missing ' + $src) -ForegroundColor Red; exit 2 }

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

$srcXml = $src.Replace('&', '&amp;')
$proj = Join-Path $work 'json-text-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>json-text-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__SRC__" Link="JsonText.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
[System.IO.File]::WriteAllText($proj, $projText.Replace('__SRC__', $srcXml), (New-Object System.Text.UTF8Encoding($false)))
[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok) { Console.WriteLine("[PASS] " + label); return; }
        _failures++;
        Console.WriteLine("[FAIL] " + label + (detail.Length == 0 ? "" : " : " + detail));
    }

    private static string? S(JsonNode? node)
    {
        try { return node?.GetValue<string>(); } catch { return null; }
    }

    private static int Main()
    {
        var r = JsonText.Read("""{"schemaVersion":"1.0","id":"demo","displayName":"Demo","dataSource":{"kind":"steam"}}""");
        Check(r.Ok && r.RootKind == JsonTextRootKind.Object, "valid-object-parses", "ok=" + r.Ok + " kind=" + r.RootKind);
        var ds = r.Root!["dataSource"];
        Check(r.Root is JsonObject && S(r.Root!["schemaVersion"]) == "1.0", "valid-object-schemaVersion");
        Check(S(r.Root!["id"]) == "demo" && S(r.Root!["displayName"]) == "Demo", "valid-object-required-fields");
        Check(S(ds!["kind"]) == "steam", "valid-object-nested-field");

        var u = JsonText.Read("""{"id":"a","x-unknown-field":true}""");
        Check(u.Ok && u.Root is JsonObject o1 && o1.ContainsKey("x-unknown-field"), "unknown-top-level-preserved");
        Check(u.Root!["x-unknown-field"]!.GetValue<bool>(), "unknown-top-level-value");

        var n = JsonText.Read("""{"settings":{"autoDetectDataSource":false,"x-nested":{"a":[1,2]}}}""");
        Check(n.Ok && n.Root!["settings"]!["x-nested"] is JsonObject, "unknown-nested-object-preserved");
        Check(n.Root!["settings"]!["x-nested"]!["a"]!.AsArray().Count == 2, "unknown-nested-array-preserved");

        var lu = JsonText.Read("""{"languageUnits":[{"unitId":"u1","x-opaque":1}]}""");
        Check(lu.Ok && lu.Root!["languageUnits"]!.AsArray().Count == 1, "opaque-language-unit-array");
        Check(S(lu.Root!["languageUnits"]![0]!["unitId"]) == "u1", "opaque-language-unit-member-preserved");

        var arr = JsonText.Read("""[1,{"a":2}]""");
        Check(arr.Ok && arr.RootKind == JsonTextRootKind.Array && arr.Root!.AsArray().Count == 2, "array-root");
        var num = JsonText.Read("42");
        Check(num.Ok && num.RootKind == JsonTextRootKind.Number && num.Root!.GetValue<int>() == 42, "number-root");
        var nul = JsonText.Read("null");
        Check(nul.Ok && nul.RootKind == JsonTextRootKind.Null && nul.Root is null, "null-root");
        var str = JsonText.Read(""" "x" """);
        Check(str.Ok && str.RootKind == JsonTextRootKind.String && S(str.Root) == "x", "string-root");

        var bad = JsonText.Read("""{"id":"a""");
        Check(!bad.Ok && bad.ErrorCode == JsonTextErrors.Syntax, "invalid-syntax-code");
        Check(bad.ErrorLine > 0 && bad.ErrorColumn > 0, "invalid-syntax-position", "line=" + bad.ErrorLine + " col=" + bad.ErrorColumn);
        var bad2 = JsonText.Read("""{"id":"a""");
        Check(bad2.ErrorCode == bad.ErrorCode && bad2.ErrorLine == bad.ErrorLine && bad2.ErrorColumn == bad.ErrorColumn, "invalid-syntax-deterministic");

        var empty = JsonText.Read("");
        Check(!empty.Ok && empty.ErrorCode == JsonTextErrors.EmptyText, "empty-text-code");
        var ws = JsonText.Read(" \n\t ");
        Check(!ws.Ok && ws.ErrorCode == JsonTextErrors.EmptyText, "whitespace-text-code");
        var nullArg = JsonText.Read((string?)null);
        Check(!nullArg.Ok && nullArg.ErrorCode == JsonTextErrors.NullText, "null-argument-code");

        var dup = JsonText.Read("""{"id":"a","id":"b"}""");
        Check(dup.Ok, "duplicate-key-still-parses");
        Check(dup.DuplicateKeyPaths.Contains("/id"), "duplicate-key-path-top");
        Check(S(dup.Root!["id"]) == "b", "duplicate-key-last-wins");
        var dup2 = JsonText.Read("""{"settings":{"a":1,"a":2}}""");
        Check(dup2.DuplicateKeyPaths.Contains("/settings/a"), "duplicate-key-path-nested");

        var comment = JsonText.Read("""{"id":"a"} // note""");
        Check(!comment.Ok && comment.ErrorCode == JsonTextErrors.Syntax, "comments-rejected-strict");
        var trailing = JsonText.Read("""{"id":"a",}""");
        Check(!trailing.Ok && trailing.ErrorCode == JsonTextErrors.Syntax, "trailing-comma-rejected-strict");

        var round = JsonText.Read("""{"id":"a","x-unknown-field":true}""");
        Check(round.Root!.ToJsonString().Contains("x-unknown-field"), "serialization-keeps-unknown-field");

        // ---- R6: JSON Pointer escaping ----
        var esc1 = JsonText.Read("""{"a/b":{"x":1,"x":2}}""");
        Check(esc1.DuplicateKeyPaths.Contains("/a~1b/x"), "pointer-escape-slash", "paths=" + string.Join(",", esc1.DuplicateKeyPaths));
        var esc2 = JsonText.Read("""{"a~b":{"x":1,"x":2}}""");
        Check(esc2.DuplicateKeyPaths.Contains("/a~0b/x"), "pointer-escape-tilde", "paths=" + string.Join(",", esc2.DuplicateKeyPaths));
        var esc3 = JsonText.Read("""{"a~/b":{"x":1,"x":2}}""");
        Check(esc3.DuplicateKeyPaths.Contains("/a~0~1b/x"), "pointer-escape-combined", "paths=" + string.Join(",", esc3.DuplicateKeyPaths));
        var esc4 = JsonText.Read("""{"a/b":1,"a/b":2}""");
        Check(esc4.DuplicateKeyPaths.Contains("/a~1b"), "pointer-escape-direct-duplicate", "paths=" + string.Join(",", esc4.DuplicateKeyPaths));
        var deep = JsonText.Read("""{"a":{"b":{"c":1,"c":2}}}""");
        Check(deep.DuplicateKeyPaths.Contains("/a/b/c"), "pointer-nested-parent", "paths=" + string.Join(",", deep.DuplicateKeyPaths));
        var inArr = JsonText.Read("""{"arr":[{"k":1,"k":2}]}""");
        Check(inArr.DuplicateKeyPaths.Contains("/arr/0/k"), "pointer-array-index", "paths=" + string.Join(",", inArr.DuplicateKeyPaths));
        var inArr2 = JsonText.Read("""{"arr":[[{"k":1,"k":2}]]}""");
        Check(inArr2.DuplicateKeyPaths.Contains("/arr/0/0/k"), "pointer-array-index-nested", "paths=" + string.Join(",", inArr2.DuplicateKeyPaths));

        // ---- R6: duplicate-key boundaries ----
        var thrice = JsonText.Read("""{"k":1,"k":2,"k":3}""");
        Check(thrice.DuplicateKeyPaths.Count(x => x == "/k") == 2, "duplicate-thrice-count", "paths=" + string.Join(",", thrice.DuplicateKeyPaths));
        Check(thrice.Root!["k"]!.ToJsonString() == "3", "duplicate-thrice-last-wins");
        var distinct = JsonText.Read("""{"a":{"k":1},"b":{"k":2}}""");
        Check(distinct.DuplicateKeyPaths.Count == 0, "duplicate-different-objects-not-reported", "paths=" + string.Join(",", distinct.DuplicateKeyPaths));
        var shadow = JsonText.Read("""{"k":1,"nested":{"k":2}}""");
        Check(shadow.DuplicateKeyPaths.Count == 0, "duplicate-top-vs-nested-not-confused", "paths=" + string.Join(",", shadow.DuplicateKeyPaths));

        // ---- R6: root kinds beyond the original set ----
        var tb = JsonText.Read("true");
        Check(tb.Ok && tb.RootKind == JsonTextRootKind.Boolean && tb.Root!.GetValue<bool>(), "boolean-root-true");
        var fb = JsonText.Read("false");
        Check(fb.Ok && fb.RootKind == JsonTextRootKind.Boolean && !fb.Root!.GetValue<bool>(), "boolean-root-false");
        var eo = JsonText.Read("{}");
        Check(eo.Ok && eo.RootKind == JsonTextRootKind.Object && eo.Root!.AsObject().Count == 0, "empty-object-root");
        var ea = JsonText.Read("[]");
        Check(ea.Ok && ea.RootKind == JsonTextRootKind.Array && ea.Root!.AsArray().Count == 0, "empty-array-root");

        // ---- R6: numbers keep their raw text ----
        var nums = JsonText.Read("""{"a":1.50,"b":1e3,"c":123456789012345678901234567890}""");
        Check(nums.Ok && nums.Root!["a"]!.ToJsonString() == "1.50", "number-raw-trailing-zero", nums.Root!["a"]!.ToJsonString());
        Check(nums.Root!["b"]!.ToJsonString() == "1e3", "number-raw-exponent", nums.Root!["b"]!.ToJsonString());
        Check(nums.Root!["c"]!.ToJsonString() == "123456789012345678901234567890", "number-raw-big-integer", nums.Root!["c"]!.ToJsonString());

        // ---- R6: depth limit, strict syntax, serialization, error line ----
        var d64 = JsonText.Read(new string('[', 64) + new string(']', 64));
        Check(d64.Ok, "depth-64-accepted", "ok=" + d64.Ok + " code=" + d64.ErrorCode);
        var d65 = JsonText.Read(new string('[', 65) + new string(']', 65));
        Check(!d65.Ok && d65.ErrorCode == JsonTextErrors.Syntax, "depth-65-rejected", "code=" + d65.ErrorCode);
        var badComma = JsonText.Read("""[1,]""");
        Check(!badComma.Ok && badComma.ErrorCode == JsonTextErrors.Syntax, "array-trailing-comma-rejected");
        Check(JsonText.Read("{}").Root!.ToJsonString() == "{}", "empty-object-serialization");
        var nestedRound = JsonText.Read("""{"settings":{"x-nested":{"a":1}}}""");
        Check(nestedRound.Root!.ToJsonString().Contains("x-nested"), "serialization-keeps-nested-unknown");
        var badLine = JsonText.Read("{\n  \"a\": 1,\n  \"b\": }\n}");
        Check(!badLine.Ok && badLine.ErrorCode == JsonTextErrors.Syntax && badLine.ErrorLine == 3, "invalid-syntax-line-3", "line=" + badLine.ErrorLine + " col=" + badLine.ErrorColumn);
        // ---- R7: BOM / encoding boundary (byte layer strips, text layer rejects) ----
        var bomChar = "\uFEFF";
        Check(JsonText.Read("{\"a\":1}").Ok, "r7-plain-utf8-text-parses");
        var withBom = JsonText.Read(bomChar + "{\"a\":1}");
        Check(!withBom.Ok && withBom.ErrorCode == JsonTextErrors.Syntax && withBom.ErrorLine == 1 && withBom.ErrorColumn == 1, "r7-leading-bom-rejected-1-1", "code=" + withBom.ErrorCode + " line=" + withBom.ErrorLine);
        var bomOnly = JsonText.Read(bomChar);
        Check(!bomOnly.Ok && bomOnly.ErrorCode == JsonTextErrors.Syntax, "r7-bom-only-is-syntax-not-empty", "code=" + bomOnly.ErrorCode);
        Check(JsonText.Read("").ErrorCode == JsonTextErrors.EmptyText, "r7-empty-is-empty");
        var midBom = JsonText.Read("{ " + bomChar + "\"a\": 1}");
        Check(!midBom.Ok && midBom.ErrorCode == JsonTextErrors.Syntax && midBom.ErrorLine == 1 && midBom.ErrorColumn == 3, "r7-bom-inside-object-rejected-1-3", "code=" + midBom.ErrorCode + " col=" + midBom.ErrorColumn);
        var paddedBom = JsonText.Read("  " + bomChar + "{}");
        Check(!paddedBom.Ok && paddedBom.ErrorCode == JsonTextErrors.Syntax && paddedBom.ErrorColumn == 3, "r7-padded-bom-rejected", "col=" + paddedBom.ErrorColumn);
        var bomBytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("{\"a\":1}")).ToArray();
        using (var sr = new System.IO.StreamReader(new System.IO.MemoryStream(bomBytes), System.Text.Encoding.UTF8))
        {
            var decoded = sr.ReadToEnd();
            Check(decoded.Length > 0 && decoded[0] == '{' && JsonText.Read(decoded).Ok, "r7-streamreader-strips-bom");
        }
        var rawBomString = System.Text.Encoding.UTF8.GetString(bomBytes);
        var rawBomRead = JsonText.Read(rawBomString);
        Check(!rawBomRead.Ok && rawBomRead.ErrorCode == JsonTextErrors.Syntax, "r7-manual-decode-keeps-bom-rejected", "code=" + rawBomRead.ErrorCode);
        var strictUtf8 = new System.Text.UTF8Encoding(false, true).GetString(System.Text.Encoding.UTF8.GetBytes("{\"a\":1}"));
        Check(JsonText.Read(strictUtf8).Ok, "r7-strict-utf8-no-bom-ok");
        var noBomBytes = System.Text.Encoding.UTF8.GetBytes("{\"a\":1}");
        using (var sr2 = new System.IO.StreamReader(new System.IO.MemoryStream(noBomBytes), System.Text.Encoding.UTF8))
        {
            Check(JsonText.Read(sr2.ReadToEnd()).Ok, "r7-streamreader-no-bom-ok");
        }
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }
}

'@, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ('dotnet : ' + $dotnet)
Write-Host ('source : ' + $src)
Write-Host ('work   : ' + $work)
$ver = & $dotnet --version
Write-Host ('sdk    : ' + $ver)

$runOut = & $dotnet run --project $proj -c Release --nologo 2>&1 | ForEach-Object { $_.ToString() }
$code = $LASTEXITCODE
$runOut | ForEach-Object { Write-Host $_ }
Write-Host ('dotnet run exit=' + $code)

$resultLine = $runOut | Where-Object { $_ -like 'RESULT:*' } | Select-Object -Last 1
if ($code -ne 0 -or -not $resultLine -or $resultLine -notmatch 'RESULT: OK checks=(\d+) failures=0') {
    Write-Host 'json-text-test FAILED' -ForegroundColor Red
    if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    exit 1
}

Write-Host ('json-text-test PASSED (' + $resultLine + ')') -ForegroundColor Green
if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit 0
