<#
Read-only fixture tests for builder\ProjectPathValidation.cs (P2-R10 A1-A4).

What is proven here (contract docs/contracts/PROJECT_MODEL.md 6.1-6.6, 7.2-7.3):
  - text-level rules: UNC/device prefixes, ".." segments, drive-relative forms, absolute mods[].path;
  - lexical normalization key (separators, duplicate separators, trailing separator) is text-only and
    never used as the real-path safety decision (6.2.1);
  - A1: a missing leaf still proves its deepest RESOLVED ancestor is inside the project root; a parent
    junction that escapes the root stays nls-proj-path-escape (fatal), it is never downgraded to info;
  - P3-R1: a missing target's deepest existing prefix must be a directory - a path that walks through a
    regular file reports nls-proj-path-parent-not-directory (error, fatal) instead of a missing leaf;
  - A2: dataSource.gameRoot must be an accessible directory (a plain file is rejected), dataSource.dataWin
    must be a readable file (a directory or an unreadable file is rejected);
  - A3: every contract-fatal path failure carries Fatal=true so ProjectContext maps it to exit code 3;
  - A4: IsWithin compares with the host volume semantics (case sensitivity probed via GetVolumeInformationW),
    with separator-boundary and sibling-prefix cases.

The test project links ONLY builder\ProjectPathValidation.cs (BCL-only, no packages, no UTMT), so nothing
here touches the real game, the project tree or any user file. Junctions are created with "cmd /c mklink /J"
inside %TEMP%; directory symlinks need a privilege this account may not have - those cases SKIP with the
real error message and are never counted as PASS.

Usage: powershell -ExecutionPolicy Bypass -File tools\project-path-test.ps1 [-Keep]
Exit codes: 0 all executed checks passed (skips allowed and reported); 1 a check failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$src = Join-Path $repo 'builder\ProjectPathValidation.cs'
$work = Join-Path $env:TEMP ('ntl-project-path-test-' + $PID)
$keep = $args -contains '-Keep'

if (-not (Test-Path -LiteralPath $src)) { Write-Host ('missing ' + $src) -ForegroundColor Red; exit 2 }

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

$srcXml = $src.Replace('&', '&amp;')
$proj = Join-Path $work 'project-path-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>project-path-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="__SRC__" Link="ProjectPathValidation.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
</Project>
'@
[System.IO.File]::WriteAllText($proj, $projText.Replace('__SRC__', $srcXml), (New-Object System.Text.UTF8Encoding($false)))

[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _failures;
    private static int _skips;
    private static readonly List<string> SkipReasons = new();

    private static void Check(bool ok, string label, string? detail = null)
    {
        _checks++;
        if (ok) { Console.WriteLine("PASS " + label); return; }
        _failures++;
        Console.WriteLine("FAIL " + label + (string.IsNullOrEmpty(detail) ? string.Empty : " | " + detail));
    }

    private static void Skip(string label, string reason)
    {
        _skips++;
        SkipReasons.Add(label + ": " + reason);
        Console.WriteLine("SKIP " + label + " | " + reason);
    }

    private static string Codes(ProjectPathCheckResult r)
        => string.Join(",", r.Issues.Select(i => i.Code + "/" + i.Severity + "/fatal=" + i.Fatal));

    private static ProjectPathIssue? Find(ProjectPathCheckResult r, string code)
        => r.Issues.FirstOrDefault(i => i.Code == code);

    private static bool HasError(ProjectPathCheckResult r) => r.Issues.Any(i => i.Severity == "error");

    private static JsonObject Document(string? gameRoot, string? dataWin, params string[] modPaths)
    {
        var doc = new JsonObject { ["id"] = "fixture", ["displayName"] = "fixture" };
        var ds = new JsonObject { ["kind"] = "custom" };
        if (gameRoot is not null) ds["gameRoot"] = gameRoot;
        if (dataWin is not null) ds["dataWin"] = dataWin;
        doc["dataSource"] = ds;
        var mods = new JsonArray();
        foreach (var p in modPaths) mods.Add(new JsonObject { ["path"] = p });
        doc["mods"] = mods;
        return doc;
    }

    private static bool TryJunction(string link, string target, out string error)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            error = output.Trim();
            return p.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void Cleanup(string work)
    {
        // Junctions are removed as links (Directory.Delete on a junction removes the link only), then the tree.
        foreach (var dir in Directory.EnumerateDirectories(work, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToArray())
        {
            try
            {
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) info.Delete();
            }
            catch { }
        }
        try { Directory.Delete(work, true); } catch { }
    }

    public static int Main(string[] args)
    {
        var work = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "ntl-path-fixture-" + Environment.ProcessId);
        if (Directory.Exists(work)) Cleanup(work);
        Directory.CreateDirectory(work);
        var root = Path.Combine(work, "project");
        var outside = Path.Combine(work, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "mods", "ok"));
        Directory.CreateDirectory(Path.Combine(root, "game"));
        Directory.CreateDirectory(Path.Combine(root, "data"));
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.Combine(outside, "game"));
        File.WriteAllText(Path.Combine(root, "game", "DELTARUNE.exe"), "stub");
        File.WriteAllText(Path.Combine(root, "data", "data.win"), "stub");
        File.WriteAllText(Path.Combine(root, "game-ordinary-file.bin"), "stub");
        // P3-R1: a regular file inside the project root; a path that walks through it can never resolve.
        File.WriteAllText(Path.Combine(root, "existing-file"), "stub");
        File.WriteAllText(Path.Combine(outside, "game", "data.win"), "stub");
        File.WriteAllText(Path.Combine(outside, "outside.win"), "stub");

        // Junction fixtures: escape (existing dir outside), escape-parent (parent link, missing leaf),
        // dangling (link to a non-existent target). mklink /J works for normal accounts; failure = SKIP.
        var junctionError = string.Empty;
        var junctionOk = TryJunction(Path.Combine(root, "mods", "escape"), outside, out junctionError)
                         & TryJunction(Path.Combine(root, "escape-parent"), outside, out junctionError)
                         & TryJunction(Path.Combine(root, "mods", "dangling"), Path.Combine(outside, "does-not-exist"), out junctionError);

        // ---- text-level rules (no file system) ----
        foreach (var (raw, label, code) in new (string, string, string)[]
        {
            ("\\\\server\\share\\x", "text-unc-rejected", "nls-proj-path-invalid"),
            ("//server/share/x", "text-unc-forward-rejected", "nls-proj-path-invalid"),
            ("a/../b", "text-dotdot-rejected", "nls-proj-path-invalid"),
            ("C:foo", "text-drive-relative-rejected", "nls-proj-path-drive-relative"),
            ("/abs/path", "text-mods-absolute-rejected", "nls-proj-mod-path-absolute"),
            ("C:\\abs\\path", "text-mods-drive-absolute-rejected", "nls-proj-mod-path-absolute"),
            ("", "text-empty-rejected", "nls-proj-path-invalid"),
            ("a\u0001b", "text-control-char-rejected", "nls-proj-path-invalid"),
        })
        {
            var ok = ProjectPathValidation.TryNormalizeText(raw, ProjectPathRole.ModPath, out var normalized, out var gotCode, out var message);
            Check(!ok && gotCode == code, label, "ok=" + ok + " code=" + gotCode + " msg=" + message + " normalized=" + normalized);
        }

        Check(ProjectPathValidation.TryNormalizeText("mods/ok", ProjectPathRole.ModPath, out var nOk, out _, out _) && nOk == "mods/ok", "text-simple-normalized", nOk);
        Check(ProjectPathValidation.TryNormalizeText("mods//ok/", ProjectPathRole.ModPath, out var nDup, out _, out _) && nDup == "mods/ok", "text-duplicate-and-trailing-separator-collapsed", nDup);
        Check(ProjectPathValidation.TryNormalizeText("mods/./ok", ProjectPathRole.ModPath, out var nDot, out _, out _) && nDot == "mods/ok", "text-single-dot-segment-dropped", nDot);
        Check(ProjectPathValidation.TryNormalizeText("data\\data.win", ProjectPathRole.DataWin, out var nWin, out _, out _) && nWin == "data/data.win", "text-backslash-converted", nWin);
        Check(ProjectPathValidation.TryNormalizeText("C:\\Games\\DELTARUNE", ProjectPathRole.GameRoot, out var nAbs, out _, out _) && nAbs == "C:/Games/DELTARUNE", "text-absolute-gameRoot-accepted", nAbs);

        // ---- A4: containment comparison ----
        Check(ProjectPathValidation.IsWithin(root, root), "iswithin-root-itself");
        Check(ProjectPathValidation.IsWithin(Path.Combine(root, "mods"), root), "iswithin-child");
        Check(ProjectPathValidation.IsWithin(Path.Combine(root, "mods", "deep", "child"), root), "iswithin-deep-child");
        Check(!ProjectPathValidation.IsWithin(root + "2", root), "iswithin-sibling-prefix-rejected");
        Check(!ProjectPathValidation.IsWithin(Path.Combine(work, "project2", "mods"), root), "iswithin-sibling-dir-rejected");
        Check(!ProjectPathValidation.IsWithin(Path.GetFullPath(Path.Combine(root, "..", "outside")), root), "iswithin-dotdot-outside-rejected");
        Check(!ProjectPathValidation.IsWithin(root + Path.DirectorySeparatorChar + "mods", root + Path.DirectorySeparatorChar + "modsX"), "iswithin-segment-boundary");

        var comparison = ProjectPathValidation.ComparisonForProjectRoot(root);
        var validComparison = comparison == ProjectPathComparison.Ordinal || comparison == ProjectPathComparison.OrdinalIgnoreCase;
        Check(validComparison, "comparison-enum-valid", comparison.ToString());
        var upper = Path.Combine(root.ToUpperInvariant(), "MODS");
        var lower = Path.Combine(root, "mods");
        if (comparison == ProjectPathComparison.OrdinalIgnoreCase)
        {
            Check(ProjectPathValidation.IsWithin(upper, root, ProjectPathComparison.OrdinalIgnoreCase), "iswithin-case-insensitive-mode");
            Check(!ProjectPathValidation.IsWithin(upper, root, ProjectPathComparison.Ordinal), "iswithin-ordinal-mode-is-case-sensitive");
            Check(ProjectPathValidation.IsWithin(lower, root, ProjectPathComparison.OrdinalIgnoreCase), "iswithin-lowercase-insensitive-mode");
        }
        else
        {
            Skip("iswithin-case-sensitivity-probe", "host volume reports FILE_CASE_SENSITIVE_SEARCH; case-fold assertions are not applicable here");
        }

        // ---- A1/A2/A3: fixture validation ----
        var insideMod = ProjectPathValidation.Validate(Document(null, null, "mods/ok"), root);
        Check(insideMod.Ok && !HasError(insideMod) && insideMod.Issues.Count == 0, "mod-inside-existing-directory-ok", Codes(insideMod));

        var missingLeaf = ProjectPathValidation.Validate(Document(null, null, "mods/missing-leaf"), root);
        var missingIssue = Find(missingLeaf, "nls-proj-path-missing");
        Check(missingLeaf.Ok && missingIssue is not null && missingIssue.Severity == "info" && !missingIssue.Fatal,
            "mod-inside-missing-leaf-is-info-not-fatal", Codes(missingLeaf));
        Check(missingIssue is not null && !string.IsNullOrEmpty(missingIssue.Resolved) && ProjectPathValidation.IsWithin(missingIssue.Resolved, root, comparison),
            "mod-missing-leaf-resolved-ancestor-inside", missingIssue?.Resolved);


        var gameRootDir = ProjectPathValidation.Validate(Document(Path.Combine(root, "game"), null), root);
        Check(gameRootDir.Ok && !HasError(gameRootDir) && Find(gameRootDir, "nls-proj-path-absolute") is not null,
            "gameRoot-existing-directory-ok-and-absolute-info", Codes(gameRootDir));

        var gameRootRelativeDir = ProjectPathValidation.Validate(Document("game", null), root);
        Check(gameRootRelativeDir.Ok && Find(gameRootRelativeDir, "nls-proj-path-absolute") is null, "gameRoot-relative-inside-ok", Codes(gameRootRelativeDir));

        var gameRootFile = ProjectPathValidation.Validate(Document(Path.Combine(root, "game-ordinary-file.bin"), null), root);
        var notDir = Find(gameRootFile, "nls-proj-path-not-directory");
        Check(!gameRootFile.Ok && notDir is not null && notDir.Fatal, "gameRoot-plain-file-rejected-fatal", Codes(gameRootFile));

        var gameRootMissing = ProjectPathValidation.Validate(Document(Path.Combine(root, "no-such-game"), null), root);
        var missingGame = Find(gameRootMissing, "nls-proj-path-missing");
        Check(!gameRootMissing.Ok && missingGame is not null && missingGame.Fatal, "gameRoot-missing-fatal", Codes(gameRootMissing));

        var gameRootOutside = ProjectPathValidation.Validate(Document(Path.Combine(outside, "game"), null), root);
        Check(gameRootOutside.Ok && Find(gameRootOutside, "nls-proj-path-absolute") is not null,
            "gameRoot-absolute-outside-allowed-with-info", Codes(gameRootOutside));


        var dataWinFile = ProjectPathValidation.Validate(Document(null, Path.Combine(root, "data", "data.win")), root);
        Check(dataWinFile.Ok && !HasError(dataWinFile), "dataWin-existing-file-ok", Codes(dataWinFile));

        var dataWinDir = ProjectPathValidation.Validate(Document(null, Path.Combine(root, "data")), root);
        var notFile = Find(dataWinDir, "nls-proj-path-not-file");
        Check(!dataWinDir.Ok && notFile is not null && notFile.Fatal, "dataWin-directory-rejected-fatal", Codes(dataWinDir));

        var dataWinMissing = ProjectPathValidation.Validate(Document(null, Path.Combine(root, "data", "no-such.win")), root);
        var missingWin = Find(dataWinMissing, "nls-proj-path-missing");
        Check(!dataWinMissing.Ok && missingWin is not null && missingWin.Fatal, "dataWin-missing-fatal", Codes(dataWinMissing));

        var dataWinOutside = ProjectPathValidation.Validate(Document(null, Path.Combine(outside, "outside.win")), root);
        Check(dataWinOutside.Ok && Find(dataWinOutside, "nls-proj-path-absolute") is not null,
            "dataWin-absolute-outside-allowed-with-info", Codes(dataWinOutside));

        var lockedPath = Path.Combine(root, "data", "data.win");
        using (var hold = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var locked = ProjectPathValidation.Validate(Document(null, lockedPath), root);
            var unreadable = Find(locked, "nls-proj-path-unreadable");
            Check(!locked.Ok && unreadable is not null && unreadable.Fatal, "dataWin-locked-is-unreadable-fatal", Codes(locked));
        }

        var absoluteMod = ProjectPathValidation.Validate(Document(null, null, Path.Combine(outside, "game")), root);
        var modAbsolute = Find(absoluteMod, "nls-proj-mod-path-absolute");
        Check(!absoluteMod.Ok && modAbsolute is not null && modAbsolute.Fatal, "mods-absolute-rejected-fatal", Codes(absoluteMod));

        var escapingRelative = ProjectPathValidation.Validate(Document(null, null, "../outside"), root);
        var escapeText = escapingRelative.Issues.FirstOrDefault();
        Check(!escapingRelative.Ok && escapeText is not null && escapeText.Code == "nls-proj-path-invalid" && escapeText.Fatal,
            "mods-dotdot-text-rejected-fatal", Codes(escapingRelative));

        // ---- P3-R1: a missing target's deepest existing prefix must be a directory ----
        // root/existing-file is a regular file. (a) a plain missing leaf under it, (b) a tail segment that names a
        // real directory inside the root (must not be mistaken for "exists"), (c) an ordinary missing directory
        // under an existing directory is still info-only.
        var underPlainFile = ProjectPathValidation.Validate(Document(null, null, "existing-file/child-mod"), root);
        var underPlainFileIssue = Find(underPlainFile, "nls-proj-path-parent-not-directory");
        Check(!underPlainFile.Ok && underPlainFileIssue is not null && underPlainFileIssue.Severity == "error" && underPlainFileIssue.Fatal,
            "mod-missing-leaf-under-plain-file-is-error-fatal", Codes(underPlainFile));
        Check(underPlainFileIssue is not null && Find(underPlainFile, "nls-proj-path-missing") is null,
            "mod-plain-file-parent-not-accepted-as-missing", Codes(underPlainFile));

        var throughPlainFile = ProjectPathValidation.Validate(Document(null, null, "existing-file/mods/ok"), root);
        var throughPlainFileIssue = Find(throughPlainFile, "nls-proj-path-parent-not-directory");
        Check(!throughPlainFile.Ok && throughPlainFileIssue is not null && throughPlainFileIssue.Severity == "error" && throughPlainFileIssue.Fatal,
            "mod-path-through-plain-file-with-existing-tail-rejected", Codes(throughPlainFile));

        var missingDirUnderDir = ProjectPathValidation.Validate(Document(null, null, "mods/absent-directory"), root);
        var missingDirIssue = Find(missingDirUnderDir, "nls-proj-path-missing");
        Check(missingDirUnderDir.Ok && missingDirIssue is not null && missingDirIssue.Severity == "info" && !missingDirIssue.Fatal
              && Find(missingDirUnderDir, "nls-proj-path-parent-not-directory") is null,
            "mod-missing-directory-under-existing-directory-still-info", Codes(missingDirUnderDir));

        // A1: junction matrix. Junctions are created with mklink /J in the fixture above; a creation failure
        // is a SKIP with the real message, never a PASS.
        var allResults = new List<ProjectPathCheckResult> { insideMod, missingLeaf, gameRootDir, gameRootRelativeDir, gameRootFile, gameRootMissing, gameRootOutside, dataWinFile, dataWinDir, dataWinMissing, dataWinOutside, absoluteMod, escapingRelative, underPlainFile, throughPlainFile, missingDirUnderDir };
        if (!junctionOk)
        {
            Skip("a1-junction-escape-matrix", "junction creation failed: " + junctionError);
        }
        else
        {
            var escape = ProjectPathValidation.Validate(Document(null, null, "mods/escape"), root);
            var escapeIssue = Find(escape, "nls-proj-path-escape");
            Check(!escape.Ok && escapeIssue is not null && escapeIssue.Severity == "error" && escapeIssue.Fatal,
                "mod-existing-junction-escape-fatal", Codes(escape));

            var parentEscape = ProjectPathValidation.Validate(Document(null, null, "escape-parent/child-missing"), root);
            var parentIssue = Find(parentEscape, "nls-proj-path-escape");
            Check(!parentEscape.Ok && parentIssue is not null && parentIssue.Severity == "error" && parentIssue.Fatal,
                "mod-missing-leaf-under-escaping-parent-fatal", Codes(parentEscape));

            var dangling = ProjectPathValidation.Validate(Document(null, null, "mods/dangling"), root);
            Check(!dangling.Ok && dangling.Issues.Any(i => i.Severity == "error" && i.Fatal),
                "mod-dangling-junction-is-error-fatal", Codes(dangling));

            var gameRootEscapeRelative = ProjectPathValidation.Validate(Document("mods/escape/game", null), root);
            Check(!gameRootEscapeRelative.Ok && gameRootEscapeRelative.Issues.Any(i => i.Code == "nls-proj-path-escape" && i.Fatal),
                "gameRoot-relative-through-junction-escape-fatal", Codes(gameRootEscapeRelative));

            // (d) an escaping junction with a missing leaf stays an escape error, not the new parent-not-directory code.
            var escapeMissingLeaf = ProjectPathValidation.Validate(Document(null, null, "mods/escape/child-missing"), root);
            var escapeMissingLeafIssue = Find(escapeMissingLeaf, "nls-proj-path-escape");
            Check(!escapeMissingLeaf.Ok && escapeMissingLeafIssue is not null && escapeMissingLeafIssue.Severity == "error" && escapeMissingLeafIssue.Fatal
                  && Find(escapeMissingLeaf, "nls-proj-path-parent-not-directory") is null,
                "mod-missing-leaf-under-junction-escape-still-escape", Codes(escapeMissingLeaf));

            allResults.Add(escape);
            allResults.Add(parentEscape);
            allResults.Add(dangling);
            allResults.Add(gameRootEscapeRelative);
            allResults.Add(escapeMissingLeaf);

            // A1: a missing leaf inside the root is info; a missing leaf under an escaping parent is an error.
            Check(missingLeaf.Issues.All(i => i.Severity == "info") && parentEscape.Issues.Any(i => i.Severity == "error"),
                "a1-missing-leaf-vs-escaping-parent-distinguished");
        }

        // A3: every contract-fatal error has Fatal=true; every info has Fatal=false.
        var fatalOk = allResults.SelectMany(r => r.Issues).All(i => i.Severity == "error" ? i.Fatal : !i.Fatal);
        Check(fatalOk, "a3-error-implies-fatal-info-implies-not-fatal");

        Cleanup(work);
        Console.WriteLine("RESULT: " + (_failures == 0 ? "OK" : "FAIL") + " checks=" + _checks + " failures=" + _failures + " skips=" + _skips);
        foreach (var reason in SkipReasons) Console.WriteLine("SKIP-REASON: " + reason);
        return _failures == 0 ? 0 : 1;
    }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ('dotnet : ' + $dotnet)
Write-Host ('source : ' + $src)
Write-Host ('work   : ' + $work)
$ver = & $dotnet --version
Write-Host ('sdk    : ' + $ver)

$runOut = & $dotnet run --project $proj -c Release 2>&1 | ForEach-Object { $_.ToString() }
$code = $LASTEXITCODE
$runOut | ForEach-Object { Write-Host $_ }
Write-Host ('dotnet run exit=' + $code)

$resultLine = $runOut | Where-Object { $_ -like 'RESULT:*' } | Select-Object -Last 1
if ($code -ne 0 -or -not $resultLine -or $resultLine -notmatch 'RESULT: OK checks=(\d+) failures=0') {
    Write-Host 'project-path-test FAILED' -ForegroundColor Red
    if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    exit 1
}
Write-Host ('project-path-test PASSED | ' + $resultLine)
if (-not $keep) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit 0
