<#
Read-only regression for the P2-R9 NLS frontend slice (Task123-Task128).

Coverage:
  - NlsFrontendRegistry dispatch: four registered frontends, enum/string lookup, null source,
    unknown language, ParseAll with a null element, per-language routing;
  - GML bounded subset: function/parameters/return/var/assignment/member/if-else/comments,
    string escapes, call, operator precedence, 1-based line spans, empty input;
    rejected: unterminated string/comment, unbalanced bracket, illegal character, missing
    semicolon, unsupported construct, invalid assignment target, nesting depth > 200, error line;
  - Lua bounded subset: local/function/if-elseif-else/comments, single+double+long strings,
    nil/true/false, bare return, line spans; rejected: unterminated string/long bracket,
    stray 'end', table constructor, 'local function', illegal character, missing 'then',
    nesting depth > 200, invalid assignment target;
  - NTL bounded .ntlcmd subset: comments/blank/commands/CRLF/trailing newline, line spans,
    partial tree on error; rejected: invalid command name, control character, over-long line,
    warning-only command limit at 501 commands;
  - Dialogue bounded subset: text/speaker/option/control/blank lines, inline control codes
    preserved, line spans, empty input, partial tree; rejected: unterminated '[', control
    character, over-long line (> 10000);
  - Unified IR mapping: GML/Lua/NTL/Dialogue documents, unit names/attributes, child and unit
    counts matching the syntax tree.

This test links ONLY builder\Nls*.cs (BCL-only, no builder project reference). It is a bounded
subset regression, NOT a claim that the four frontends are complete language parsers.

All temp artifacts live in %TEMP%\ntl-nls-frontend-test-*; nothing is written to the repository.
Usage: powershell -ExecutionPolicy Bypass -File tools\nls-frontend-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$srcRoot = Join-Path $repo 'builder'
$work = Join-Path $env:TEMP ('ntl-nls-frontend-test-' + $PID)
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
$proj = Join-Path $work 'nls-frontend-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>nls-frontend-test</AssemblyName>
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

    private static NlsFrontendResult Parse(NlsLanguage language, string text)
    {
        return new NlsFrontendRegistry().Parse(new NlsSourceText("test." + NlsLanguages.ToId(language), text, language));
    }

    private static bool HasCode(NlsFrontendResult result, string code)
    {
        return result.Diagnostics.Any(d => d.Code == code);
    }

    private static NlsSyntaxNode? Find(NlsFrontendResult result, NlsSyntaxKind kind)
    {
        return result.Tree == null ? null : result.Tree.Descendants().FirstOrDefault(n => n.Kind == kind);
    }

    private static int Count(NlsFrontendResult result, NlsSyntaxKind kind)
    {
        return result.Tree == null ? -1 : result.Tree.Descendants().Count(n => n.Kind == kind);
    }

    private static string Diag(NlsFrontendResult result)
    {
        return string.Join("|", result.Diagnostics.Select(d => d.Code + "@" + d.Span.StartLine + ":" + d.Span.StartColumn));
    }

    private static string DeepGml(int depth)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < depth; i++) { sb.Append("if (1) {\n"); }
        for (var i = 0; i < depth; i++) { sb.Append("}\n"); }
        return sb.ToString();
    }

    private static string DeepLua(int depth)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < depth; i++) { sb.Append("if true then\n"); }
        for (var i = 0; i < depth; i++) { sb.Append("end\n"); }
        return sb.ToString();
    }

    private static int Main()
    {
        var registry = new NlsFrontendRegistry();

        // ---- registry dispatch ----
        Check(registry.Frontends.Count == 4, "registry-four-frontends", "count=" + registry.Frontends.Count);
        Check(
            registry.TryGet(NlsLanguage.Gml, out _) &&
            registry.TryGet(NlsLanguage.Lua, out _) &&
            registry.TryGet(NlsLanguage.Ntl, out _) &&
            registry.TryGet(NlsLanguage.Dialogue, out _),
            "registry-tryget-all-enum");
        Check(registry.TryGet("lua", out var luaFrontend) && luaFrontend != null && luaFrontend.Language == NlsLanguage.Lua, "registry-tryget-string");
        Check(!registry.TryGet("python", out _), "registry-unknown-string");
        var nullSource = registry.Parse(null);
        Check(!nullSource.Ok && HasCode(nullSource, "nls-frontend-null-source"), "registry-null-source", Diag(nullSource));
        var unknown = registry.Parse(new NlsSourceText("x.unknown", "x", (NlsLanguage)42));
        Check(!unknown.Ok && HasCode(unknown, "nls-frontend-unknown-language"), "registry-unknown-language", Diag(unknown));
        var mixed = registry.ParseAll(new NlsSourceText?[]
        {
            new NlsSourceText("a.gml", "var x = 1;", NlsLanguage.Gml),
            new NlsSourceText("b.lua", "local x = 1", NlsLanguage.Lua),
            new NlsSourceText("c.ntl", "log hi", NlsLanguage.Ntl),
            new NlsSourceText("d.dlg", "* hi", NlsLanguage.Dialogue),
            null,
        });
        Check(mixed.Count == 5 && mixed[0].Ok && mixed[1].Ok && mixed[2].Ok && mixed[3].Ok && !mixed[4].Ok, "registry-parseall", "count=" + mixed.Count + " ok=" + string.Join(",", mixed.Select(r => r.Ok)));
        Check(mixed[0].Language == NlsLanguage.Gml && mixed[1].Language == NlsLanguage.Lua && mixed[3].Language == NlsLanguage.Dialogue, "registry-parseall-languages");
        Check(registry.Parse(new NlsSourceText("t.gml", "var x = 1;", NlsLanguage.Gml)).Language == NlsLanguage.Gml, "registry-dispatch-gml");

        // ---- GML accepted subset ----
        var gmlFunction = Parse(NlsLanguage.Gml, "function add(a, b) {\n    return a + b;\n}");
        Check(gmlFunction.Ok, "gml-function-valid", Diag(gmlFunction));
        Check(Find(gmlFunction, NlsSyntaxKind.FunctionDeclaration) != null, "gml-function-node");
        var gmlParameters = Find(gmlFunction, NlsSyntaxKind.Parameters);
        Check(gmlParameters != null && gmlParameters.Children.Count == 2, "gml-function-parameters", "count=" + (gmlParameters?.Children.Count ?? -1));
        Check(gmlParameters != null && gmlParameters.Children[0].Text == "a" && gmlParameters.Children[1].Text == "b", "gml-parameter-names");
        Check(Find(gmlFunction, NlsSyntaxKind.ReturnStatement) != null && Find(gmlFunction, NlsSyntaxKind.BinaryExpression) != null, "gml-return-binary");

        var gmlVariable = Parse(NlsLanguage.Gml, "var score = 42;");
        Check(gmlVariable.Ok && Find(gmlVariable, NlsSyntaxKind.VariableDeclaration)?.Text == "score", "gml-var-declaration");
        Check(Find(gmlVariable, NlsSyntaxKind.NumberLiteral)?.Value == "42", "gml-number-value", "value=" + (Find(gmlVariable, NlsSyntaxKind.NumberLiteral)?.Value ?? "<null>"));

        var gmlAssign = Parse(NlsLanguage.Gml, "player.hp = 10;");
        Check(gmlAssign.Ok && Find(gmlAssign, NlsSyntaxKind.Assignment) != null && Find(gmlAssign, NlsSyntaxKind.MemberExpression) != null, "gml-assignment-member");

        var gmlIf = Parse(NlsLanguage.Gml, "if (x > 1) {\n  x = 2;\n} else {\n  x = 3;\n}");
        Check(gmlIf.Ok && Find(gmlIf, NlsSyntaxKind.IfStatement) != null && Find(gmlIf, NlsSyntaxKind.ElseClause) != null, "gml-if-else");
        Check(Count(gmlIf, NlsSyntaxKind.Block) == 2, "gml-if-else-blocks", "blocks=" + Count(gmlIf, NlsSyntaxKind.Block));

        var gmlComments = Parse(NlsLanguage.Gml, "// first\nvar x = 1; /* second */\n");
        Check(gmlComments.Ok && Count(gmlComments, NlsSyntaxKind.Comment) == 2, "gml-comments", "comments=" + Count(gmlComments, NlsSyntaxKind.Comment));

        var gmlEscape = Parse(NlsLanguage.Gml, "var s = \"a\\\"b\";");
        Check(gmlEscape.Ok, "gml-string-escape-valid", Diag(gmlEscape));
        Check(Find(gmlEscape, NlsSyntaxKind.StringLiteral)?.Value != null && Find(gmlEscape, NlsSyntaxKind.StringLiteral)!.Value!.Contains("b"), "gml-string-escape-value", "value=" + (Find(gmlEscape, NlsSyntaxKind.StringLiteral)?.Value ?? "<null>"));

        var gmlPrecedence = Parse(NlsLanguage.Gml, "var x = 1 + 2 * 3;");
        var topBinary = Find(gmlPrecedence, NlsSyntaxKind.BinaryExpression);
        Check(gmlPrecedence.Ok && topBinary != null && topBinary.Text == "+" && topBinary.Children.Any(c => c.Kind == NlsSyntaxKind.BinaryExpression && c.Text == "*"), "gml-operator-precedence", "top=" + (topBinary?.Text ?? "<null>"));

        var gmlCall = Parse(NlsLanguage.Gml, "foo(1, 2);");
        Check(gmlCall.Ok && Find(gmlCall, NlsSyntaxKind.CallExpression)?.Text == "foo", "gml-call-expression");

        var gmlLines = Parse(NlsLanguage.Gml, "var a = 1;\nvar b = 2;\n");
        var gmlVariables = gmlLines.Tree == null ? new List<NlsSyntaxNode>() : gmlLines.Tree.Descendants().Where(n => n.Kind == NlsSyntaxKind.VariableDeclaration).ToList();
        Check(gmlVariables.Count == 2 && gmlVariables[0].Span.StartLine == 1 && gmlVariables[1].Span.StartLine == 2, "gml-span-lines", string.Join(",", gmlVariables.Select(v => v.Span.StartLine)));

        var gmlEmpty = Parse(NlsLanguage.Gml, string.Empty);
        Check(gmlEmpty.Ok && gmlEmpty.Tree != null && gmlEmpty.Tree.Children.Count == 0, "gml-empty-root");

        // ---- GML rejected subset ----
        var gmlBadString = Parse(NlsLanguage.Gml, "var s = \"abc");
        Check(!gmlBadString.Ok && HasCode(gmlBadString, "nls-gml-unterminated-string"), "gml-unterminated-string", Diag(gmlBadString));
        var gmlBadComment = Parse(NlsLanguage.Gml, "/* open");
        Check(!gmlBadComment.Ok && HasCode(gmlBadComment, "nls-gml-unterminated-comment"), "gml-unterminated-comment", Diag(gmlBadComment));
        var gmlBadBracket = Parse(NlsLanguage.Gml, "}");
        Check(!gmlBadBracket.Ok && HasCode(gmlBadBracket, "nls-gml-unbalanced-bracket"), "gml-unbalanced-bracket", Diag(gmlBadBracket));
        var gmlIllegal = Parse(NlsLanguage.Gml, "var x = 1 @ 2;");
        Check(!gmlIllegal.Ok && HasCode(gmlIllegal, "nls-gml-illegal-character"), "gml-illegal-character", Diag(gmlIllegal));
        var gmlMissingSemicolon = Parse(NlsLanguage.Gml, "var x = 1");
        Check(!gmlMissingSemicolon.Ok && HasCode(gmlMissingSemicolon, "nls-gml-unexpected-end-of-file"), "gml-missing-semicolon", Diag(gmlMissingSemicolon));
        var gmlUnsupported = Parse(NlsLanguage.Gml, "while (1) { }");
        Check(!gmlUnsupported.Ok && HasCode(gmlUnsupported, "nls-gml-unsupported-construct"), "gml-unsupported-while", Diag(gmlUnsupported));
        var gmlInvalidTarget = Parse(NlsLanguage.Gml, "1 = 2;");
        Check(!gmlInvalidTarget.Ok && HasCode(gmlInvalidTarget, "nls-gml-invalid-assignment-target"), "gml-invalid-assignment-target", Diag(gmlInvalidTarget));
        var gmlDeep = Parse(NlsLanguage.Gml, DeepGml(210));
        Check(!gmlDeep.Ok && HasCode(gmlDeep, "nls-gml-depth-limit"), "gml-depth-limit", Diag(gmlDeep));
        var gmlPosition = Parse(NlsLanguage.Gml, "var a = 1;\nvar b = 2;\nvar c = @;");
        Check(!gmlPosition.Ok && gmlPosition.Diagnostics.Count > 0 && gmlPosition.Diagnostics[0].Span.StartLine == 3, "gml-error-position", Diag(gmlPosition));

        // ---- Lua accepted subset ----
        var luaLocal = Parse(NlsLanguage.Lua, "local hp = 100");
        Check(luaLocal.Ok && Find(luaLocal, NlsSyntaxKind.VariableDeclaration)?.Text == "hp", "lua-local-variable", Diag(luaLocal));
        var luaFunction = Parse(NlsLanguage.Lua, "function greet(name)\n  return name\nend");
        Check(luaFunction.Ok && Find(luaFunction, NlsSyntaxKind.FunctionDeclaration) != null && Find(luaFunction, NlsSyntaxKind.Parameters)?.Children.Count == 1, "lua-function", Diag(luaFunction));
        var luaIf = Parse(NlsLanguage.Lua, "if x > 1 then\n  y = 2\nelseif x < 0 then\n  y = 3\nelse\n  y = 4\nend");
        Check(luaIf.Ok && Find(luaIf, NlsSyntaxKind.IfStatement) != null && Find(luaIf, NlsSyntaxKind.ElseIfClause) != null && Find(luaIf, NlsSyntaxKind.ElseClause) != null, "lua-if-elseif-else", Diag(luaIf));
        var luaComments = Parse(NlsLanguage.Lua, "-- line\nlocal x = 1\n--[[ block ]]");
        Check(luaComments.Ok && Count(luaComments, NlsSyntaxKind.Comment) == 2, "lua-comments", Diag(luaComments));
        var luaStrings = Parse(NlsLanguage.Lua, "local a = 'one'\nlocal b = \"two\"");
        Check(luaStrings.Ok && Count(luaStrings, NlsSyntaxKind.StringLiteral) == 2, "lua-single-double-strings", Diag(luaStrings));
        var luaLiterals = Parse(NlsLanguage.Lua, "local a = nil\nlocal b = true\nlocal c = false");
        Check(luaLiterals.Ok && Count(luaLiterals, NlsSyntaxKind.NilLiteral) == 1 && Count(luaLiterals, NlsSyntaxKind.BooleanLiteral) == 2, "lua-nil-boolean-literals", Diag(luaLiterals));
        var luaLong = Parse(NlsLanguage.Lua, "local s = [[hello]]");
        Check(luaLong.Ok && Find(luaLong, NlsSyntaxKind.StringLiteral)?.Value == "hello", "lua-long-string", "value=" + (Find(luaLong, NlsSyntaxKind.StringLiteral)?.Value ?? "<null>"));
        var luaBareReturn = Parse(NlsLanguage.Lua, "function f()\n  return\nend");
        Check(luaBareReturn.Ok && Find(luaBareReturn, NlsSyntaxKind.ReturnStatement)?.Children.Count == 0, "lua-bare-return", Diag(luaBareReturn));
        var luaLines = Parse(NlsLanguage.Lua, "local a = 1\nlocal b = 2\n");
        var luaVariables = luaLines.Tree == null ? new List<NlsSyntaxNode>() : luaLines.Tree.Descendants().Where(n => n.Kind == NlsSyntaxKind.VariableDeclaration).ToList();
        Check(luaVariables.Count == 2 && luaVariables[0].Span.StartLine == 1 && luaVariables[1].Span.StartLine == 2, "lua-span-lines", string.Join(",", luaVariables.Select(v => v.Span.StartLine)));
        var luaRoot = Parse(NlsLanguage.Lua, "local x = 1");
        Check(luaRoot.Ok && luaRoot.Tree != null && luaRoot.Tree.Kind == NlsSyntaxKind.Root, "lua-root-kind");

        // ---- Lua rejected subset ----
        var luaBadString = Parse(NlsLanguage.Lua, "local s = \"abc");
        Check(!luaBadString.Ok && HasCode(luaBadString, "nls-lua-unterminated-string"), "lua-unterminated-string", Diag(luaBadString));
        var luaBadLong = Parse(NlsLanguage.Lua, "local s = [[abc");
        Check(!luaBadLong.Ok && HasCode(luaBadLong, "nls-lua-unterminated-long-bracket"), "lua-unterminated-long-bracket", Diag(luaBadLong));
        var luaStrayEnd = Parse(NlsLanguage.Lua, "end");
        Check(!luaStrayEnd.Ok && HasCode(luaStrayEnd, "nls-lua-unexpected-end"), "lua-stray-end", Diag(luaStrayEnd));
        var luaTable = Parse(NlsLanguage.Lua, "local t = { 1, 2 }");
        Check(!luaTable.Ok && HasCode(luaTable, "nls-lua-unsupported-construct"), "lua-table-unsupported", Diag(luaTable));
        var luaLocalFunction = Parse(NlsLanguage.Lua, "local function f()\nend");
        Check(!luaLocalFunction.Ok && HasCode(luaLocalFunction, "nls-lua-unsupported-construct"), "lua-local-function-unsupported", Diag(luaLocalFunction));
        var luaIllegal = Parse(NlsLanguage.Lua, "local x = 1 @ 2");
        Check(!luaIllegal.Ok && HasCode(luaIllegal, "nls-lua-illegal-character"), "lua-illegal-character", Diag(luaIllegal));
        var luaMissingThen = Parse(NlsLanguage.Lua, "if x = 1 then\nend");
        Check(!luaMissingThen.Ok && HasCode(luaMissingThen, "nls-lua-unexpected-token"), "lua-missing-then", Diag(luaMissingThen));
        var luaDeep = Parse(NlsLanguage.Lua, DeepLua(210));
        Check(!luaDeep.Ok && HasCode(luaDeep, "nls-lua-depth-limit"), "lua-depth-limit", Diag(luaDeep));
        var luaInvalidTarget = Parse(NlsLanguage.Lua, "1 = 2");
        Check(!luaInvalidTarget.Ok && HasCode(luaInvalidTarget, "nls-lua-invalid-assignment-target"), "lua-invalid-assignment-target", Diag(luaInvalidTarget));

        // ---- NTL bounded .ntlcmd subset ----
        var ntlBasic = Parse(NlsLanguage.Ntl, "# note\n\nlog hello world");
        Check(ntlBasic.Ok && Count(ntlBasic, NlsSyntaxKind.CommandStatement) == 1 && Count(ntlBasic, NlsSyntaxKind.Comment) == 1 && Count(ntlBasic, NlsSyntaxKind.BlankLine) == 1, "ntl-basic-lines", Diag(ntlBasic));
        var ntlCommand = Find(ntlBasic, NlsSyntaxKind.CommandStatement);
        Check(ntlCommand != null && ntlCommand.Text == "log" && ntlCommand.Value == "hello world", "ntl-command-name-arguments", "name=" + (ntlCommand?.Text ?? "<null>") + " value=" + (ntlCommand?.Value ?? "<null>"));
        var ntlSlashComment = Parse(NlsLanguage.Ntl, "// note\nsleep 10\nclear");
        Check(ntlSlashComment.Ok && Count(ntlSlashComment, NlsSyntaxKind.CommandStatement) == 2 && Count(ntlSlashComment, NlsSyntaxKind.Comment) == 1, "ntl-slash-comment", Diag(ntlSlashComment));
        var ntlCrlf = Parse(NlsLanguage.Ntl, "log a\r\nsleep 1");
        Check(ntlCrlf.Ok && Count(ntlCrlf, NlsSyntaxKind.CommandStatement) == 2 && ntlCrlf.Diagnostics.Count == 0, "ntl-crlf", Diag(ntlCrlf));
        var ntlTrailing = Parse(NlsLanguage.Ntl, "log a\n");
        Check(ntlTrailing.Ok && ntlTrailing.Tree != null && ntlTrailing.Tree.Children.Count == 1, "ntl-trailing-newline", "children=" + (ntlTrailing.Tree?.Children.Count ?? -1));
        var ntlEmpty = Parse(NlsLanguage.Ntl, string.Empty);
        Check(ntlEmpty.Ok && ntlEmpty.Tree != null && ntlEmpty.Tree.Children.Count == 0, "ntl-empty");
        var ntlLines = Parse(NlsLanguage.Ntl, "log a\nsleep 1");
        var ntlCommands = ntlLines.Tree == null ? new List<NlsSyntaxNode>() : ntlLines.Tree.Descendants().Where(n => n.Kind == NlsSyntaxKind.CommandStatement).ToList();
        Check(ntlCommands.Count == 2 && ntlCommands[0].Span.StartLine == 1 && ntlCommands[1].Span.StartLine == 2, "ntl-span-lines", string.Join(",", ntlCommands.Select(c => c.Span.StartLine)));
        var ntlInvalidName = Parse(NlsLanguage.Ntl, "log#bad");
        Check(!ntlInvalidName.Ok && HasCode(ntlInvalidName, "nls-ntl-invalid-command-name") && ntlInvalidName.Tree != null, "ntl-invalid-name-partial-tree", Diag(ntlInvalidName));
        var ntlControl = Parse(NlsLanguage.Ntl, "log a\u0001b");
        Check(!ntlControl.Ok && HasCode(ntlControl, "nls-ntl-control-character"), "ntl-control-character", Diag(ntlControl));
        var ntlTooLong = Parse(NlsLanguage.Ntl, "log " + new string('a', 5000));
        Check(!ntlTooLong.Ok && HasCode(ntlTooLong, "nls-ntl-line-too-long"), "ntl-line-too-long", Diag(ntlTooLong));
        var ntlLimit = Parse(NlsLanguage.Ntl, string.Join("\n", Enumerable.Repeat("nop", 501)));
        Check(ntlLimit.Ok && ntlLimit.Diagnostics.Any(d => d.Code == "nls-ntl-command-limit" && d.Severity == NlsSeverity.Warning), "ntl-command-limit-warning", Diag(ntlLimit));
        Check(Count(ntlLimit, NlsSyntaxKind.CommandStatement) == 501, "ntl-command-limit-keeps-nodes", "count=" + Count(ntlLimit, NlsSyntaxKind.CommandStatement));

        // ---- Dialogue bounded subset ----
        var dialogueText = Parse(NlsLanguage.Dialogue, "Hello there");
        Check(dialogueText.Ok && Find(dialogueText, NlsSyntaxKind.TextLine)?.Value == "Hello there", "dialogue-text-line", Diag(dialogueText));
        var dialogueSpeaker = Parse(NlsLanguage.Dialogue, "* Susie");
        Check(dialogueSpeaker.Ok && Find(dialogueSpeaker, NlsSyntaxKind.SpeakerLine)?.Value == "Susie", "dialogue-speaker-line", Diag(dialogueSpeaker));
        var dialogueOption = Parse(NlsLanguage.Dialogue, "[Yes]");
        Check(dialogueOption.Ok && Find(dialogueOption, NlsSyntaxKind.OptionLine)?.Value == "Yes", "dialogue-option-line", Diag(dialogueOption));
        var dialogueControl = Parse(NlsLanguage.Dialogue, "/end");
        Check(dialogueControl.Ok && Find(dialogueControl, NlsSyntaxKind.ControlLine)?.Value == "end", "dialogue-control-line", Diag(dialogueControl));
        var dialogueBlank = Parse(NlsLanguage.Dialogue, "line1\n\nline2");
        Check(dialogueBlank.Ok && Count(dialogueBlank, NlsSyntaxKind.BlankLine) == 1 && Count(dialogueBlank, NlsSyntaxKind.TextLine) == 2, "dialogue-blank-separator", Diag(dialogueBlank));
        var dialogueCodes = Parse(NlsLanguage.Dialogue, "\\F2 * hello/");
        Check(dialogueCodes.Ok && Find(dialogueCodes, NlsSyntaxKind.TextLine)?.Value != null && Find(dialogueCodes, NlsSyntaxKind.TextLine)!.Value!.Contains("\\F"), "dialogue-inline-codes-preserved", "value=" + (Find(dialogueCodes, NlsSyntaxKind.TextLine)?.Value ?? "<null>"));
        var dialogueLines = Parse(NlsLanguage.Dialogue, "one\ntwo\nthree");
        var dialogueTexts = dialogueLines.Tree == null ? new List<NlsSyntaxNode>() : dialogueLines.Tree.Descendants().Where(n => n.Kind == NlsSyntaxKind.TextLine).ToList();
        Check(dialogueTexts.Count == 3 && dialogueTexts[2].Span.StartLine == 3, "dialogue-span-lines", string.Join(",", dialogueTexts.Select(t => t.Span.StartLine)));
        var dialogueEmpty = Parse(NlsLanguage.Dialogue, string.Empty);
        Check(dialogueEmpty.Ok && dialogueEmpty.Tree != null && dialogueEmpty.Tree.Children.Count == 0, "dialogue-empty");
        var dialogueBadBracket = Parse(NlsLanguage.Dialogue, "[Yes");
        Check(!dialogueBadBracket.Ok && HasCode(dialogueBadBracket, "nls-dialogue-unterminated-bracket") && Count(dialogueBadBracket, NlsSyntaxKind.OptionLine) == 0, "dialogue-unterminated-bracket", Diag(dialogueBadBracket));
        var dialogueControlChar = Parse(NlsLanguage.Dialogue, "hi\u0002there");
        Check(!dialogueControlChar.Ok && HasCode(dialogueControlChar, "nls-dialogue-control-character"), "dialogue-control-character", Diag(dialogueControlChar));
        var dialogueTooLong = Parse(NlsLanguage.Dialogue, new string('x', 10001));
        Check(!dialogueTooLong.Ok && HasCode(dialogueTooLong, "nls-dialogue-line-too-long"), "dialogue-line-too-long", Diag(dialogueTooLong));
        var dialoguePartial = Parse(NlsLanguage.Dialogue, "ok line\n[broken");
        Check(!dialoguePartial.Ok && dialoguePartial.Tree != null && Find(dialoguePartial, NlsSyntaxKind.TextLine) != null, "dialogue-partial-tree", Diag(dialoguePartial));

        // ---- unified IR mapping ----
        var gmlSource = new NlsSourceText("demo.gml", "function add(a, b) {\n  return a + b;\n}", NlsLanguage.Gml);
        var gmlResult = registry.Parse(gmlSource);
        var gmlIr = NlsIrMapper.Map(gmlSource, gmlResult);
        Check(gmlIr.Language == NlsLanguage.Gml && gmlIr.SourceFile == "demo.gml" && gmlIr.Units.Count == 1 && gmlIr.Units[0].Kind == NlsIrKind.Root, "ir-gml-document");
        var irFunction = NlsIrWalker.FindFirst(gmlIr.Units[0], NlsIrKind.Function);
        Check(irFunction != null && irFunction.Name == "add", "ir-gml-function-name", "name=" + (irFunction?.Name ?? "<null>"));
        Check(NlsIrWalker.FindFirst(gmlIr.Units[0], NlsIrKind.Return) != null && NlsIrWalker.FindFirst(gmlIr.Units[0], NlsIrKind.Binary) != null, "ir-gml-return-binary");
        Check(irFunction != null && irFunction.Attributes.TryGetValue("syntaxKind", out var syntaxKindId) && syntaxKindId == "FunctionDeclaration", "ir-gml-attributes");
        Check(NlsIrWalker.FindFirst(gmlIr.Units[0], NlsIrKind.Parameter)?.Name == "a", "ir-gml-parameter-name");
        var luaSource = new NlsSourceText("demo.lua", "function f()\n  return nil\nend", NlsLanguage.Lua);
        var luaIr = NlsIrMapper.Map(luaSource, registry.Parse(luaSource));
        Check(luaIr.Language == NlsLanguage.Lua && NlsIrWalker.FindFirst(luaIr.Units[0], NlsIrKind.Function)?.Name == "f" && NlsIrWalker.FindFirst(luaIr.Units[0], NlsIrKind.Nil) != null, "ir-lua-document");
        var ntlSource = new NlsSourceText("demo.ntl", "# c\nlog hello", NlsLanguage.Ntl);
        var ntlIr = NlsIrMapper.Map(ntlSource, registry.Parse(ntlSource));
        Check(NlsIrWalker.FindFirst(ntlIr.Units[0], NlsIrKind.Command)?.Name == "log", "ir-ntl-command");
        var dialogueSource = new NlsSourceText("demo.dlg", "* Susie\n[Yes]", NlsLanguage.Dialogue);
        var dialogueIr = NlsIrMapper.Map(dialogueSource, registry.Parse(dialogueSource));
        Check(NlsIrWalker.FindFirst(dialogueIr.Units[0], NlsIrKind.Speaker)?.Value == "Susie" && NlsIrWalker.FindFirst(dialogueIr.Units[0], NlsIrKind.Option) != null, "ir-dialogue-lines");
        Check(gmlIr.Units[0].Children.Count == gmlResult.Tree!.Children.Count, "ir-children-count");
        Check(NlsIrWalker.CountUnits(gmlIr.Units[0]) == gmlResult.Tree!.Descendants().Count() + 1, "ir-unit-count");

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
    Write-Host 'nls-frontend-test FAILED' -ForegroundColor Red
    if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    exit 1
}

Write-Host ('nls-frontend-test PASSED (' + $resultLine + ')') -ForegroundColor Green
if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit 0
