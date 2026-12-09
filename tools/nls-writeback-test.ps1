<#
Read-only acceptance test for the P2-R10 Task134 D1 memory-only writeback plan.

Coverage:
  - source identity (text/bytes, SHA-256, BOM marker, line count, logical file);
  - Ready path: deliverable conversion, deterministic structured + unified diff,
    retained source identity, output hash, diagnostic prefix;
  - Rejected paths: null conversion, null source, partial/failed conversion,
    non-deliverable status, carried error diagnostics, analysis errors,
    source/snapshot/analysis mismatches, unknown IR node kinds, unmapped
    syntaxKind, structurally invalid IR, empty output over a non-empty source,
    missing output text;
  - explicit no-op semantics (identical output, empty source + empty output),
    line-ending-only change semantics;
  - no static pollution between plans;
  - no persistent IO in builder\NlsWritebackPlan.cs and no temp-directory
    mutation while the plans run (the implementation is memory-only).

This test links ONLY builder\Nls*.cs (BCL-only). Temp artifacts live in
%TEMP%\ntl-nls-writeback-test-*; nothing is written to the repository.

Usage: powershell -ExecutionPolicy Bypass -File tools\nls-writeback-test.ps1 [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$srcRoot = Join-Path $repo 'builder'
$work = Join-Path $env:TEMP ('ntl-nls-writeback-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $srcRoot)) { Write-Host ('missing ' + $srcRoot) -ForegroundColor Red; exit 2 }
$sources = @(Get-ChildItem -Path $srcRoot -Filter 'Nls*.cs' -File | Sort-Object Name)
if ($sources.Count -lt 12) { Write-Host ('expected at least 12 builder\Nls*.cs files, found ' + $sources.Count) -ForegroundColor Red; exit 2 }
$impl = Join-Path $srcRoot 'NlsWritebackPlan.cs'
if (-not (Test-Path -LiteralPath $impl)) { Write-Host ('missing ' + $impl) -ForegroundColor Red; exit 2 }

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
$proj = Join-Path $work 'nls-writeback-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>nls-writeback-test</AssemblyName>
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
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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

    private static string HexOf(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string HexOf(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static NlsConversionResult ConvertText(NlsLanguage language, NlsConversionTarget target, string text)
    {
        var request = NlsConversionRequest.FromSource("input." + NlsLanguages.ToId(language), language, target, text);
        return NlsConverter.Convert(request);
    }

    private static NlsIrDocument RootDocument(NlsLanguage language, string? sourceFile = null, string? sourceText = null)
    {
        var document = new NlsIrDocument
        {
            Language = language,
            SourceFile = sourceFile ?? string.Empty,
            SourceText = sourceText,
        };
        var root = new NlsIrUnit(NlsIrKind.Root, NlsSpan.AtStart, language);
        root.Attributes["syntaxKind"] = "Root";
        document.Units.Add(root);
        return document;
    }

    private static NlsIrDocument CloneDocument(NlsIrDocument source, string sourceFile, string? sourceText)
    {
        var document = new NlsIrDocument
        {
            Language = source.Language,
            SourceFile = sourceFile,
            SourceText = sourceText,
            IrVersion = source.IrVersion,
        };
        foreach (var unit in source.Units)
        {
            document.Units.Add(unit);
        }

        return document;
    }

    private static Dictionary<string, long> Snapshot(string directory)
    {
        var files = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            files[path] = new FileInfo(path).Length;
        }

        return files;
    }

    private static bool SameSnapshot(Dictionary<string, long> left, Dictionary<string, long> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var pair in left)
        {
            long length;
            if (!right.TryGetValue(pair.Key, out length) || length != pair.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static string CodeList(IEnumerable<string> codes)
    {
        return string.Join(",", codes);
    }

    private static int Main(string[] args)
    {
        var before = Snapshot(Environment.CurrentDirectory);

        // ---------- source identity ----------
        const string gml = "var x = 1;\n";
        var gmlSource = NlsWritebackSource.FromText("input.gml", gml, NlsLanguage.Gml);
        Check(gmlSource.File == "input.gml" && gmlSource.Language == NlsLanguage.Gml && gmlSource.Text == gml, "source-from-text-identity");
        Check(gmlSource.LineCount == 1 && gmlSource.ByteCount == Encoding.UTF8.GetByteCount(gml), "source-line-and-byte-count", gmlSource.LineCount + "/" + gmlSource.ByteCount);
        Check(gmlSource.Sha256Hex == HexOf(gml) && gmlSource.EncodingId == "utf-8" && !gmlSource.HasUtf8Bom, "source-hash-and-encoding", gmlSource.Sha256Hex);

        var bomBytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(gml)).ToArray();
        var bomSource = NlsWritebackSource.FromBytes("input.gml", bomBytes, NlsLanguage.Gml);
        Check(bomSource.HasUtf8Bom && bomSource.EncodingId == "utf-8-bom" && bomSource.Text == gml, "source-bom-detected-and-stripped");
        Check(bomSource.Sha256Hex == HexOf(bomBytes) && bomSource.ByteCount == bomBytes.Length && bomSource.LineCount == 1, "source-bom-hash-covers-original-bytes");
        Check(Throws<ArgumentException>(() => NlsWritebackSource.FromBytes("bad.gml", new byte[] { 0xC3, 0x28 }, NlsLanguage.Gml)), "source-invalid-utf8-rejected");
        Check(Throws<ArgumentNullException>(() => NlsWritebackSource.FromText(null!, "x", NlsLanguage.Gml)), "source-null-file-rejected");
        Check(Throws<ArgumentException>(() => NlsWritebackSource.FromText("  ", "x", NlsLanguage.Gml)), "source-empty-file-rejected");

        // ---------- Ready path ----------
        var gmlConversion = ConvertText(NlsLanguage.Gml, NlsConversionTarget.Lua, gml);
        Check(gmlConversion.Deliverable, "fixture-gml-to-lua-deliverable", gmlConversion.PrimaryFailureCode ?? "<null>");
        var readyPlan = NlsWritebackPlanner.Plan(gmlSource, gmlConversion);
        Check(readyPlan.Ready && readyPlan.Status == NlsWritebackStatus.Ready, "ready-status");
        Check(readyPlan.OutputText != null && readyPlan.OutputText == gmlConversion.OutputText, "ready-output-text");
        Check(readyPlan.HasChanges && readyPlan.Changes.Count > 0 && !readyPlan.IsNoOp, "ready-has-changes", readyPlan.Changes.Count.ToString());
        Check(readyPlan.HunkCount == 1, "ready-hunk-count", readyPlan.HunkCount.ToString());
        Check(readyPlan.UnifiedDiff.StartsWith("--- a/input.gml\n+++ b/input.gml\n", StringComparison.Ordinal), "ready-unified-header");
        var removed = readyPlan.Changes.Where(c => c.Kind == NlsWritebackChangeKind.Removed).ToList();
        var added = readyPlan.Changes.Where(c => c.Kind == NlsWritebackChangeKind.Added).ToList();
        var addedText = gmlConversion.OutputText!.TrimEnd('\r', '\n');
        Check(removed.Count == 1 && removed[0].Text == "var x = 1;" && removed[0].SourceLine == 1 && removed[0].TargetLine == 0, "ready-removed-line", removed.Count.ToString());
        Check(added.Count == 1 && added[0].Text == addedText && added[0].SourceLine == 0 && added[0].TargetLine == 1, "ready-added-line", added.Count.ToString());
        Check(readyPlan.UnifiedDiff.Contains("-var x = 1;\n", StringComparison.Ordinal) && readyPlan.UnifiedDiff.Contains("+" + addedText + "\n", StringComparison.Ordinal), "ready-unified-body");
        Check(readyPlan.Source == gmlSource && readyPlan.Source!.File == "input.gml" && readyPlan.Source!.LineCount == 1, "ready-source-identity-retained");
        Check(readyPlan.Source!.Sha256Hex == HexOf(gml) && readyPlan.Source!.EncodingId == "utf-8" && !readyPlan.Source!.HasUtf8Bom, "ready-source-hash-retained");
        Check(readyPlan.OutputSha256Hex == HexOf(readyPlan.OutputText!), "ready-output-hash");
        Check(readyPlan.SourceLineEnding == NlsWritebackLineEnding.Lf && readyPlan.SourceFinalNewLine, "ready-source-line-ending");
        Check(readyPlan.Diagnostics.Count > 0 && readyPlan.Diagnostics.All(d => NlsWritebackCodes.IsWritebackCode(d.Code)), "ready-codes-prefixed", CodeList(readyPlan.Diagnostics.Select(d => d.Code)));
        Check(readyPlan.HasCode(NlsWritebackCodes.PlanReady), "ready-plan-ready-code");
        Check(readyPlan.Diagnostics.All(d => d.Severity != NlsSeverity.Error) && readyPlan.PrimaryFailureCode == null, "ready-no-error", readyPlan.PrimaryFailureCode ?? "<null>");
        Check(readyPlan.BlockingDiagnosticCodes.Count == 0, "ready-no-blocking-codes");
        Check(!readyPlan.HasCode(NlsWritebackCodes.NoChanges), "ready-no-noop-code");

        var readyPlanAgain = NlsWritebackPlanner.Plan(gmlSource, gmlConversion);
        Check(string.Equals(readyPlan.UnifiedDiff, readyPlanAgain.UnifiedDiff, StringComparison.Ordinal), "ready-deterministic-diff");
        Check(HexOf(readyPlan.UnifiedDiff) == HexOf(readyPlanAgain.UnifiedDiff), "ready-deterministic-bytes");
        Check(readyPlan.Changes.Count == readyPlanAgain.Changes.Count &&
              readyPlan.Changes.Zip(readyPlanAgain.Changes, (left, right) =>
                  left.Kind == right.Kind && left.SourceLine == right.SourceLine &&
                  left.TargetLine == right.TargetLine && left.Text == right.Text).All(equal => equal),
              "ready-deterministic-structure");
        Check(readyPlan.Diagnostics.Select(d => d.Code + "|" + d.Severity).SequenceEqual(readyPlanAgain.Diagnostics.Select(d => d.Code + "|" + d.Severity)), "ready-deterministic-diagnostics");

        // ---------- explicit no-op semantics ----------
        const string dialogue = "* Susie\r\n    We should go.\r\n[Yes]\r\n/face happy\r\n\\F[face]";
        var dialogueConversion = ConvertText(NlsLanguage.Dialogue, NlsConversionTarget.Dialogue, dialogue);
        Check(dialogueConversion.Deliverable && dialogueConversion.OutputText == dialogue, "fixture-dialogue-byte-identical", dialogueConversion.PrimaryFailureCode ?? "<null>");
        var dialogueSource = NlsWritebackSource.FromText("input.dialogue", dialogue, NlsLanguage.Dialogue);
        var noOpPlan = NlsWritebackPlanner.Plan(dialogueSource, dialogueConversion);
        Check(noOpPlan.Ready && noOpPlan.IsNoOp && !noOpPlan.HasChanges, "noop-status");
        Check(noOpPlan.Changes.Count == 0 && noOpPlan.HunkCount == 0 && noOpPlan.UnifiedDiff.Length == 0, "noop-empty-diff");
        Check(noOpPlan.HasCode(NlsWritebackCodes.NoChanges), "noop-no-changes-code");
        Check(noOpPlan.SourceLineEnding == NlsWritebackLineEnding.CrLf && noOpPlan.OutputLineEnding == NlsWritebackLineEnding.CrLf, "noop-crlf-preserved");
        Check(!noOpPlan.HasCode(NlsWritebackCodes.LineEndingChanged), "noop-no-line-ending-code");
        Check(noOpPlan.AdvisoryDiagnosticCodes.Contains("nls-convert-dialogue-control-opaque") || noOpPlan.AdvisoryDiagnosticCodes.Contains("nls-convert-dialogue-command-opaque"), "noop-advisory-carried", CodeList(noOpPlan.AdvisoryDiagnosticCodes));
        Check(noOpPlan.Diagnostics.All(d => d.Severity != NlsSeverity.Error), "noop-no-error");

        var emptyConversion = ConvertText(NlsLanguage.Dialogue, NlsConversionTarget.Dialogue, string.Empty);
        var emptySource = NlsWritebackSource.FromText("input.dialogue", string.Empty, NlsLanguage.Dialogue);
        var emptyPlan = NlsWritebackPlanner.Plan(emptySource, emptyConversion);
        Check(emptyConversion.Deliverable && emptyConversion.OutputText == string.Empty, "fixture-empty-deliverable", emptyConversion.PrimaryFailureCode ?? "<null>");
        Check(emptyPlan.Ready && emptyPlan.IsNoOp && emptyPlan.Changes.Count == 0 && emptyPlan.UnifiedDiff.Length == 0, "empty-both-ready");
        Check(emptyPlan.SourceLineEnding == NlsWritebackLineEnding.None && emptyPlan.Source!.LineCount == 0, "empty-both-no-lines");

        // ---------- rejected: empty output over non-empty source ----------
        var nonEmptySource = NlsWritebackSource.FromText("input.dialogue", "* Susie\n", NlsLanguage.Dialogue);
        var emptyOutputPlan = NlsWritebackPlanner.Plan(nonEmptySource, emptyConversion);
        Check(emptyOutputPlan.Rejected && emptyOutputPlan.Status == NlsWritebackStatus.Rejected, "empty-output-rejected");
        Check(emptyOutputPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedEmptyOutput, "empty-output-code", emptyOutputPlan.PrimaryFailureCode ?? "<null>");
        Check(emptyOutputPlan.OutputText == null && emptyOutputPlan.Changes.Count == 0 && emptyOutputPlan.UnifiedDiff.Length == 0 && emptyOutputPlan.HunkCount == 0, "empty-output-no-payload");
        Check(emptyOutputPlan.Source != null && emptyOutputPlan.Source.Sha256Hex == HexOf("* Susie\n"), "empty-output-source-retained");
        Check(emptyOutputPlan.Diagnostics.All(d => d.IsError) && emptyOutputPlan.HasCode(NlsWritebackCodes.RejectedEmptyOutput), "empty-output-only-error");

        // ---------- rejected: missing inputs ----------
        var noConversionPlan = NlsWritebackPlanner.Plan(gmlSource, null);
        Check(noConversionPlan.Rejected && noConversionPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedNotDeliverable, "null-conversion-rejected");
        Check(noConversionPlan.OutputText == null && noConversionPlan.Source == gmlSource, "null-conversion-no-output");
        var noSourcePlan = NlsWritebackPlanner.Plan(null, gmlConversion);
        Check(noSourcePlan.Rejected && noSourcePlan.PrimaryFailureCode == NlsWritebackCodes.RejectedSourceMismatch, "null-source-rejected");

        var unsupportedConversion = ConvertText(NlsLanguage.Dialogue, NlsConversionTarget.Gml, "* Susie\nhello\n");
        Check(!unsupportedConversion.Deliverable, "fixture-unsupported-non-deliverable", unsupportedConversion.PrimaryFailureCode ?? "<null>");
        var unsupportedSource = NlsWritebackSource.FromText("input.dialogue", "* Susie\nhello\n", NlsLanguage.Dialogue);
        var unsupportedPlan = NlsWritebackPlanner.Plan(unsupportedSource, unsupportedConversion);
        Check(unsupportedPlan.Rejected && unsupportedPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedNotDeliverable, "failed-conversion-rejected-not-deliverable");
        Check(unsupportedPlan.BlockingDiagnosticCodes.Contains("nls-convert-unsupported-pair"), "failed-conversion-blocking-code", CodeList(unsupportedPlan.BlockingDiagnosticCodes));

        var previewConversion = NlsConversionResult.Preview("local x = 1\n", new List<NlsParseDiagnostic>
        {
            new NlsParseDiagnostic("nls-convert-output-unparseable", NlsSeverity.Error, "output did not re-parse", NlsSpan.AtStart),
        });
        var previewPlan = NlsWritebackPlanner.Plan(gmlSource, previewConversion);
        Check(previewPlan.Rejected && previewPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedNotDeliverable, "partial-conversion-rejected", previewPlan.PrimaryFailureCode ?? "<null>");

        var successWithError = NlsConversionResult.Success(
            gmlConversion.OutputText!,
            gmlConversion.OutputIr!,
            new List<NlsParseDiagnostic>
            {
                new NlsParseDiagnostic("nls-convert-test-error", NlsSeverity.Error, "first carried error", NlsSpan.AtStart),
                new NlsParseDiagnostic("nls-convert-test-error", NlsSeverity.Error, "duplicate carried error", NlsSpan.AtStart),
                new NlsParseDiagnostic("nls-convert-test-warning", NlsSeverity.Warning, "carried warning", NlsSpan.AtStart),
            });
        var diagnosticsPlan = NlsWritebackPlanner.Plan(gmlSource, successWithError);
        Check(diagnosticsPlan.Rejected && diagnosticsPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedDiagnostics, "deliverable-error-rejected");
        Check(diagnosticsPlan.BlockingDiagnosticCodes.Count == 1 && diagnosticsPlan.BlockingDiagnosticCodes[0] == "nls-convert-test-error", "deliverable-error-deduped", CodeList(diagnosticsPlan.BlockingDiagnosticCodes));
        Check(diagnosticsPlan.Diagnostics[0].Message.Contains("1 error diagnostic(s)", StringComparison.Ordinal), "deliverable-error-message", diagnosticsPlan.Diagnostics[0].Message);

        var analysisError = new NlsAnalysisResult("input.gml", NlsLanguage.Gml, new List<NlsAnalysisDiagnostic>
        {
            new NlsAnalysisDiagnostic("nls-semantic-test-error", NlsSeverity.Error, NlsAnalysisPhase.Semantic, "analysis error", NlsSpan.AtStart),
        });
        var analysisPlan = NlsWritebackPlanner.Plan(gmlSource, gmlConversion, analysisError);
        Check(analysisPlan.Rejected && analysisPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedDiagnostics, "analysis-error-rejected");
        Check(analysisPlan.BlockingDiagnosticCodes.Contains("nls-semantic-test-error"), "analysis-error-blocking-code", CodeList(analysisPlan.BlockingDiagnosticCodes));

        var analysisWarning = new NlsAnalysisResult("input.gml", NlsLanguage.Gml, new List<NlsAnalysisDiagnostic>
        {
            new NlsAnalysisDiagnostic("nls-semantic-test-warning", NlsSeverity.Warning, NlsAnalysisPhase.Semantic, "analysis warning", NlsSpan.AtStart),
        });
        var analysisWarningPlan = NlsWritebackPlanner.Plan(gmlSource, gmlConversion, analysisWarning);
        Check(analysisWarningPlan.Ready && analysisWarningPlan.AdvisoryDiagnosticCodes.Contains("nls-semantic-test-warning"), "analysis-warning-ready", analysisWarningPlan.PrimaryFailureCode ?? "<null>");

        // ---------- rejected: identity / snapshot / analysis mismatches ----------
        var mismatchedFileIr = CloneDocument(gmlConversion.OutputIr!, "other.gml", gmlConversion.OutputText);
        var mismatchedFilePlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, gmlConversion.OutputText, mismatchedFileIr);
        Check(mismatchedFilePlan.Rejected && mismatchedFilePlan.PrimaryFailureCode == NlsWritebackCodes.RejectedSourceMismatch, "mismatch-source-file", mismatchedFilePlan.PrimaryFailureCode ?? "<null>");
        var mismatchedTextIr = CloneDocument(gmlConversion.OutputIr!, "input.gml", "stale output\n");
        var mismatchedTextPlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, gmlConversion.OutputText, mismatchedTextIr);
        Check(mismatchedTextPlan.Rejected && mismatchedTextPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedSourceMismatch, "mismatch-output-snapshot");
        var wrongAnalysisPlan = NlsWritebackPlanner.Plan(gmlSource, gmlConversion, new NlsAnalysisResult("other.gml", NlsLanguage.Gml, null));
        Check(wrongAnalysisPlan.Rejected && wrongAnalysisPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedSourceMismatch, "mismatch-analysis-file");

        // ---------- rejected: IR node integrity ----------
        var unknownIr = RootDocument(NlsLanguage.Lua, "input.gml", gmlConversion.OutputText);
        unknownIr.Units[0].Add(new NlsIrUnit(NlsIrKind.Unknown, NlsSpan.AtStart, NlsLanguage.Lua));
        var unknownPlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, gmlConversion.OutputText, unknownIr);
        Check(unknownPlan.Rejected && unknownPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedUnknownNode, "unknown-node-rejected", unknownPlan.PrimaryFailureCode ?? "<null>");
        Check(unknownPlan.Diagnostics.Any(d => d.Message.Contains("unknown node kind", StringComparison.Ordinal)), "unknown-node-message");

        var undefinedKindIr = RootDocument(NlsLanguage.Lua, "input.gml", gmlConversion.OutputText);
        undefinedKindIr.Units[0].Add(new NlsIrUnit((NlsIrKind)999, NlsSpan.AtStart, NlsLanguage.Lua));
        var undefinedKindPlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, gmlConversion.OutputText, undefinedKindIr);
        Check(undefinedKindPlan.Rejected && undefinedKindPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedUnknownNode, "undefined-kind-rejected");

        var badSyntaxIr = RootDocument(NlsLanguage.Lua, "input.gml", gmlConversion.OutputText);
        badSyntaxIr.Units[0].Attributes["syntaxKind"] = "NotAKnownSyntaxKind";
        var badSyntaxPlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, gmlConversion.OutputText, badSyntaxIr);
        Check(badSyntaxPlan.Rejected && badSyntaxPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedUnknownNode, "bad-syntax-kind-rejected");
        Check(badSyntaxPlan.Diagnostics.Any(d => d.Message.Contains("unmapped syntaxKind", StringComparison.Ordinal)), "bad-syntax-kind-message");

        var invalidIr = new NlsIrDocument { Language = NlsLanguage.Lua, SourceFile = "input.gml", SourceText = gmlConversion.OutputText };
        invalidIr.Units.Add(new NlsIrUnit(NlsIrKind.Root, default(NlsSpan), NlsLanguage.Lua));
        var invalidPlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, gmlConversion.OutputText, invalidIr);
        Check(invalidPlan.Rejected && invalidPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedInvalidIr, "invalid-ir-rejected", invalidPlan.PrimaryFailureCode ?? "<null>");

        var missingOutputPlan = NlsWritebackPlanner.PlanFromOutput(gmlSource, null, gmlConversion.OutputIr);
        Check(missingOutputPlan.Rejected && missingOutputPlan.PrimaryFailureCode == NlsWritebackCodes.RejectedNotDeliverable, "missing-output-text-rejected");

        // ---------- line-ending-only semantics ----------
        const string lfText = "* Susie\nWe go.\n";
        const string crlfText = "* Susie\r\nWe go.\r\n";
        var lineEndingSource = NlsWritebackSource.FromText("input.dialogue", lfText, NlsLanguage.Dialogue);
        var lineEndingIr = RootDocument(NlsLanguage.Dialogue, "input.dialogue", crlfText);
        var lineEndingPlan = NlsWritebackPlanner.PlanFromOutput(lineEndingSource, crlfText, lineEndingIr);
        Check(lineEndingPlan.Ready && lineEndingPlan.HasChanges, "line-ending-change-ready");
        Check(lineEndingPlan.Changes.Count == 0 && lineEndingPlan.HunkCount == 0 && lineEndingPlan.UnifiedDiff.Length == 0, "line-ending-change-empty-line-diff");
        Check(lineEndingPlan.HasCode(NlsWritebackCodes.LineEndingChanged) && !lineEndingPlan.HasCode(NlsWritebackCodes.NoChanges), "line-ending-change-code");
        Check(lineEndingPlan.SourceLineEnding == NlsWritebackLineEnding.Lf && lineEndingPlan.OutputLineEnding == NlsWritebackLineEnding.CrLf, "line-ending-change-values");

        var finalNewlineSource = NlsWritebackSource.FromText("input.dialogue", "* Susie", NlsLanguage.Dialogue);
        var finalNewlineIr = RootDocument(NlsLanguage.Dialogue, "input.dialogue", "* Susie\n");
        var finalNewlinePlan = NlsWritebackPlanner.PlanFromOutput(finalNewlineSource, "* Susie\n", finalNewlineIr);
        Check(finalNewlinePlan.Ready && finalNewlinePlan.HasChanges && finalNewlinePlan.Changes.Count == 0 && !finalNewlinePlan.SourceFinalNewLine && finalNewlinePlan.OutputFinalNewLine, "final-newline-only-change");

        // ---------- rejected plan invariants + no static pollution ----------
        var rejectedPlans = new List<NlsWritebackPlan>
        {
            emptyOutputPlan, noConversionPlan, noSourcePlan, unsupportedPlan, previewPlan,
            diagnosticsPlan, analysisPlan, mismatchedFilePlan, mismatchedTextPlan, wrongAnalysisPlan,
            unknownPlan, undefinedKindPlan, badSyntaxPlan, invalidPlan, missingOutputPlan,
        };
        Check(rejectedPlans.All(p => p.OutputText == null && p.Changes.Count == 0 && p.UnifiedDiff.Length == 0 && p.HunkCount == 0), "all-rejected-have-no-payload");
        Check(rejectedPlans.All(p => p.Diagnostics.Count == 1 && p.Diagnostics[0].IsError && p.PrimaryFailureCode == p.Diagnostics[0].Code), "all-rejected-single-error-code");
        var allPlans = new List<NlsWritebackPlan> { readyPlan, readyPlanAgain, noOpPlan, emptyPlan, analysisWarningPlan, lineEndingPlan, finalNewlinePlan };
        allPlans.AddRange(rejectedPlans);
        Check(allPlans.All(p => p.Diagnostics.Count > 0 && p.Diagnostics.All(d => NlsWritebackCodes.IsWritebackCode(d.Code))), "all-plan-codes-prefixed");

        var replayPlan = NlsWritebackPlanner.Plan(gmlSource, gmlConversion);
        Check(replayPlan.Status == readyPlan.Status && string.Equals(replayPlan.UnifiedDiff, readyPlan.UnifiedDiff, StringComparison.Ordinal) && replayPlan.Changes.Count == readyPlan.Changes.Count, "no-static-pollution-after-rejections");
        Check(NlsWritebackPlanner.Plan(bomSource, gmlConversion).Ready, "bom-identity-plan-ready");

        // ---------- implementation source scan: memory only ----------
        var repo = args.Length > 0 ? args[0] : string.Empty;
        var implementation = Path.Combine(repo, "builder", "NlsWritebackPlan.cs");
        Check(File.Exists(implementation), "implementation-source-exists", implementation);
        var implementationCode = File.Exists(implementation) ? File.ReadAllText(implementation) : string.Empty;
        Check(implementationCode.Contains("namespace Neutraled.Builder", StringComparison.Ordinal) && implementationCode.Contains("NlsWritebackPlanner", StringComparison.Ordinal), "implementation-declares-planner");
        var persistentTokens = new[]
        {
            "File.WriteAllText", "File.WriteAllBytes", "File.WriteAllLines", "File.AppendAllText",
            "File.Replace(", "File.Create(", "File.Delete(", "File.Copy(", "File.Move(",
            "Directory.CreateDirectory", "StreamWriter(", "FileStream(", "File.Open", "System.IO",
        };
        var persistentHits = persistentTokens.Where(token => implementationCode.Contains(token, StringComparison.Ordinal)).ToList();
        Check(persistentHits.Count == 0, "implementation-no-persistent-io", string.Join(",", persistentHits));
        Check(!implementationCode.Contains("static string? _", StringComparison.Ordinal) && !implementationCode.Contains("static NlsWritebackPlan? ", StringComparison.Ordinal), "implementation-no-static-mutable-cache");

        var after = Snapshot(Environment.CurrentDirectory);
        Check(after.Count == before.Count, "temp-dir-file-count-unchanged", before.Count + "->" + after.Count);
        Check(SameSnapshot(before, after), "temp-dir-files-unchanged");

        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures);
        return _failures == 0 ? 0 : 1;
    }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

Push-Location $work
$output = & $dotnet run --project $proj -c Release -- $repo 2>&1
$exit = $LASTEXITCODE
Pop-Location
$output | ForEach-Object { Write-Host $_ }
$lastLine = ($output | Select-Object -Last 1).ToString()
$match = [regex]::Match($lastLine, '^RESULT: OK checks=(\d+) failures=0$')
if ($exit -ne 0 -or -not $match.Success) {
    Write-Host ('writeback test failed: exit=' + $exit + ' last=' + $lastLine) -ForegroundColor Red
    if (-not $keep) { Remove-Item -Recurse -Force $work }
    exit 1
}
Write-Host ('RESULT: OK checks=' + $match.Groups[1].Value + ' failures=0') -ForegroundColor Green
if (-not $keep) { Remove-Item -Recurse -Force $work }
exit 0
