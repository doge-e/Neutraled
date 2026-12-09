# tools/project-context-test.ps1 - ProjectContext / path-safety / migration core tests (Task120-122 / P2-R9).
#
# What it covers:
#   * ProjectContext.Open: directory and file arguments, missing/blank arguments, projection of the
#     fields this slice owns (id/displayName/dataSource/mods/settings/unknown top-level names),
#     merged loader+path diagnostics and the 0/2/3 exit-code mapping;
#   * ProjectPathValidation: text-level rejection (parent escape, absolute, drive-relative, UNC) and
#     real-path rules (junction that escapes the project root, missing mod directory as info,
#     dataWin that is a directory), inside an isolated temporary tree;
#   * ProjectMigration.Migrate: legacy integer 1 -> "1.0", unknown-field preservation, refusal to
#     touch current/missing/null/unsupported versions, re-validation of the produced text, CanWrite
#     staying false (B-03), and proof that migration never writes the file it read.
#
# What it does NOT cover (deliberately): the CLI wiring (tools/project-check-e2e.ps1), dataSource
# probing, locks, write-back, GameData ownership (B-10), cross-volume or case-sensitive file systems.
#
# Usage: powershell -ExecutionPolicy Bypass -File tools\project-context-test.ps1 [-Keep]
# Exit codes: 0 = all checks passed, 1 = a check failed, 2 = the environment is not usable.

param([switch]$Keep)

$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $toolsDir
$src = @(
    (Join-Path $repo 'builder\JsonText.cs'),
    (Join-Path $repo 'builder\ProjectFileReader.cs'),
    (Join-Path $repo 'builder\ProjectFileDocument.cs'),
    (Join-Path $repo 'builder\ProjectSchemaValidation.cs'),
    (Join-Path $repo 'builder\ProjectPathValidation.cs'),
    (Join-Path $repo 'builder\ProjectContext.cs'),
    (Join-Path $repo 'builder\ProjectMigration.cs')
)
foreach ($f in $src) {
    if (-not (Test-Path -LiteralPath $f)) {
        Write-Host "SKIP: missing source file $f"
        exit 2
    }
}

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnet = $candidate }
}
if (-not $dotnet) {
    $candidate = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $candidate) { $dotnet = $candidate }
}
if (-not $dotnet) {
    Write-Host 'SKIP: dotnet SDK not found (PATH / %USERPROFILE%\.dotnet / C:\Program Files\dotnet)'
    exit 2
}

$work = Join-Path $env:TEMP ("ntl-project-context-test-" + $PID)
if (Test-Path -LiteralPath $work) { Remove-Item -Recurse -Force -LiteralPath $work }
$fixture = Join-Path $work 'fixture'
New-Item -ItemType Directory -Force -Path (Join-Path $fixture 'outside') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $fixture 'cases\p6\mods') | Out-Null

# A junction is created with mklink because .NET directory symlinks need elevation here. If the
# platform refuses, the junction check is reported as SKIP instead of being counted as a pass.
$junction = Join-Path $fixture 'cases\p6\mods\link'
$outside = Join-Path $fixture 'outside'
$junctionOk = '0'
& cmd /c mklink /J $junction $outside *> $null
if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $junction)) { $junctionOk = '1' }

$env:NTL_CTX_FIXTURE = $fixture
$env:NTL_CTX_JUNCTION_OK = $junctionOk

$proj = Join-Path $work 'project-context-test.csproj'
$program = Join-Path $work 'Program.cs'

$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>project-context-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$($src[0])" Link="JsonText.cs" />
    <Compile Include="$($src[1])" Link="ProjectFileReader.cs" />
    <Compile Include="$($src[2])" Link="ProjectFileDocument.cs" />
    <Compile Include="$($src[3])" Link="ProjectSchemaValidation.cs" />
    <Compile Include="$($src[4])" Link="ProjectPathValidation.cs" />
    <Compile Include="$($src[5])" Link="ProjectContext.cs" />
    <Compile Include="$($src[6])" Link="ProjectMigration.cs" />
    <Compile Include="Program.cs" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <EmbeddedResource Include="$repo\docs\contracts\schemas\project.schema.json"
                      LogicalName="Neutraled.Builder.Schemas.project.schema.json" />
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath $proj -Value $csproj -Encoding UTF8

$testSource = @'
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Neutraled.Builder;

internal static class Program
{
    private static int _checks;
    private static int _fails;
    private static int _skips;
    private static readonly string Fixture = Environment.GetEnvironmentVariable("NTL_CTX_FIXTURE") ?? "";
    private static readonly bool JunctionOk = Environment.GetEnvironmentVariable("NTL_CTX_JUNCTION_OK") == "1";
    private static readonly UTF8Encoding Utf8 = new(false);

    private static void Check(bool ok, string label, string detail = "")
    {
        _checks++;
        if (ok)
        {
            Console.WriteLine("PASS " + label);
            return;
        }
        _fails++;
        Console.WriteLine("FAIL " + label + (detail.Length == 0 ? "" : " :: " + detail));
    }

    private static void Skip(string label, string reason)
    {
        _skips++;
        Console.WriteLine("SKIP " + label + " :: " + reason);
    }

    private static string S(string root, string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));

    private static string Write(string rel, string text)
    {
        var p = S(Fixture, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text, Utf8);
        return p;
    }

    private static string Codes(ProjectContext ctx) =>
        string.Join(",", ctx.Diagnostics.Select(d => d.Code).Distinct(StringComparer.Ordinal));

    private static bool HasIssue(ProjectPathCheckResult r, string code) => r.Issues.Any(i => i.Code == code);

    private static string Project(string mods, string dataSource = "{ \"kind\": \"custom\", \"dataWin\": \"data.win\" }", string extra = "")
    {
        var modsPart = mods.Length == 0 ? "" : ",\n  \"mods\": [" + mods + "]";
        return "{\n  \"schemaVersion\": \"1.0\",\n  \"id\": \"proj-case\",\n  \"displayName\": \"Case\",\n  \"dataSource\": " +
               dataSource + modsPart + extra + "\n}\n";
    }

    private static string Sha(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    public static int Main()
    {
        if (Fixture.Length == 0)
        {
            Console.WriteLine("RESULT: FAIL checks=0 failures=1 skips=0");
            return 1;
        }

        // ---- 1. ProjectContext.Open: argument resolution and projection -------------------------
        Write("good/project.json", "{\n" +
              "  \"schemaVersion\": \"1.0\",\n" +
              "  \"id\": \"proj-good\",\n" +
              "  \"displayName\": \"Good project\",\n" +
              "  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" },\n" +
              "  \"mods\": [ { \"path\": \"mods/ok\" }, { \"path\": \"mods/off\", \"enabled\": false } ],\n" +
              "  \"settings\": { \"autoDetectDataSource\": true },\n" +
              "  \"x-extra\": { \"kept\": true }\n" +
              "}\n");
        File.WriteAllBytes(S(Fixture, "good/data.win"), new byte[] { 0x44, 0x57 });
        Directory.CreateDirectory(S(Fixture, "good/mods/ok"));
        Directory.CreateDirectory(S(Fixture, "good/mods/off"));

        var byDir = ProjectContext.Open(S(Fixture, "good"));
        Check(byDir.ExitCode == 0 && byDir.Ok, "ctx/directory-argument-exit-0", "exit=" + byDir.ExitCode + " codes=" + Codes(byDir));
        Check(byDir.ProjectFilePath.EndsWith(Path.Combine("good", "project.json"), StringComparison.OrdinalIgnoreCase),
              "ctx/directory-argument-resolves-project-json", byDir.ProjectFilePath);
        Check(byDir.Data.Id == "proj-good" && byDir.Data.DisplayName == "Good project", "ctx/projection-identity",
              (byDir.Data.Id ?? "<null>") + "/" + (byDir.Data.DisplayName ?? "<null>"));
        Check(byDir.Data.DataSourceKind == "custom" && byDir.Data.DataWin == "data.win" && byDir.Data.GameRoot is null,
              "ctx/projection-datasource", (byDir.Data.DataSourceKind ?? "<null>") + "/" + (byDir.Data.DataWin ?? "<null>"));
        Check(byDir.Data.Mods.Count == 2 && byDir.Data.Mods[0].Path == "mods/ok" && !byDir.Data.Mods[1].Enabled,
              "ctx/projection-mods", "count=" + byDir.Data.Mods.Count);
        Check(byDir.Data.AutoDetectDataSource, "ctx/projection-autodetect", byDir.Data.AutoDetectDataSource.ToString());
        Check(byDir.Data.UnknownTopLevelFields.Contains("x-extra", StringComparer.Ordinal),
              "ctx/projection-unknown-top-level", string.Join(",", byDir.Data.UnknownTopLevelFields));

        var byFile = ProjectContext.Open(S(Fixture, "good/project.json"));
        Check(byFile.ExitCode == 0 && string.Equals(byFile.ProjectFilePath, byDir.ProjectFilePath, StringComparison.OrdinalIgnoreCase),
              "ctx/file-argument-same-result", byFile.ProjectFilePath);

        var missing = ProjectContext.Open(S(Fixture, "nope/project.json"));
        Check(missing.ExitCode == 3 && missing.Diagnostics.Any(d => d.Fatal), "ctx/missing-file-exit-3", Codes(missing));
        var blank = ProjectContext.Open("   ");
        Check(blank.ExitCode == 3, "ctx/blank-argument-exit-3", Codes(blank));

        // ---- 2. Loader exit-code mapping through the context ------------------------------------
        var unsupported = ProjectContext.Open(Write("cases/unsupported/project.json",
            Project("", "{ \"kind\": \"custom\", \"dataWin\": \"data.win\" }").Replace("\"1.0\"", "\"2.0\"")));
        Check(unsupported.ExitCode == 3 && unsupported.Diagnostics.Any(d => d.Code == "nls-proj-version-unsupported"),
              "ctx/unsupported-version-exit-3", Codes(unsupported));

        var structural = ProjectContext.Open(Write("cases/structural/project.json",
            "{\n  \"schemaVersion\": \"1.0\",\n  \"id\": \"proj-case\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" }\n}\n"));
        Check(structural.ExitCode == 3 && structural.Diagnostics.Any(d => d.Code == "nls-proj-required-field-missing" && d.Fatal),
              "ctx/structural-error-exit-3", Codes(structural) + " exit=" + structural.ExitCode);

        // A non-fatal structural error (invalid id shape) keeps the document loadable: exit 2.
        var nonFatalFile = Write("cases/structural2/project.json",
            "{\n  \"schemaVersion\": \"1.0\",\n  \"id\": \"Proj-Upper\",\n  \"displayName\": \"Case\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" }\n}\n");
        File.WriteAllBytes(S(Fixture, "cases/structural2/data.win"), new byte[] { 1 });
        var nonFatal = ProjectContext.Open(nonFatalFile);
        Check(nonFatal.ExitCode == 2 && nonFatal.Diagnostics.Any(d => d.Code == "nls-proj-id-invalid" && !d.Fatal),
              "ctx/non-fatal-error-exit-2", Codes(nonFatal) + " exit=" + nonFatal.ExitCode);

        // ---- 3. Path rules (text layer) ---------------------------------------------------------
        var p1File = Write("cases/p1/project.json", Project(" { \"path\": \"../outside\" } "));
        File.WriteAllBytes(S(Fixture, "cases/p1/data.win"), new byte[] { 1 });
        var parentEscape = ProjectContext.Open(p1File);
        Check(parentEscape.ExitCode == 3 && HasIssue(parentEscape.Paths, "nls-proj-path-invalid"),
              "path/mod-parent-escape-rejected", Codes(parentEscape) + " exit=" + parentEscape.ExitCode);

        var p2File = Write("cases/p2/project.json", Project(" { \"path\": \"D:/abs\" } "));
        File.WriteAllBytes(S(Fixture, "cases/p2/data.win"), new byte[] { 1 });
        var absoluteMod = ProjectContext.Open(p2File);
        Check(absoluteMod.ExitCode == 3 && absoluteMod.Diagnostics.Any(d => d.Code == "nls-proj-mod-path-absolute"),
              "path/mod-absolute-rejected", Codes(absoluteMod));

        var p3File = Write("cases/p3/project.json", Project(" { \"path\": \"C:x\" } "));
        File.WriteAllBytes(S(Fixture, "cases/p3/data.win"), new byte[] { 1 });
        var driveRelative = ProjectContext.Open(p3File);
        Check(driveRelative.ExitCode == 3 && HasIssue(driveRelative.Paths, "nls-proj-path-drive-relative"),
              "path/mod-drive-relative-rejected", Codes(driveRelative));

        var p4File = Write("cases/p4/project.json", Project(" { \"path\": \"//server/share/x\" } "));
        File.WriteAllBytes(S(Fixture, "cases/p4/data.win"), new byte[] { 1 });
        var uncMod = ProjectContext.Open(p4File);
        Check(uncMod.ExitCode == 3 && uncMod.Paths.Issues.Any(i => i.Severity == "error"), "path/mod-unc-rejected", Codes(uncMod));

        // ---- 4. Path rules (real layer) ---------------------------------------------------------
        var p5File = Write("cases/p5/project.json", Project(" { \"path\": \"mods/none\" } "));
        File.WriteAllBytes(S(Fixture, "cases/p5/data.win"), new byte[] { 1 });
        var missingMod = ProjectContext.Open(p5File);
        Check(missingMod.ExitCode == 0
              && missingMod.Paths.Issues.Any(i => i.Code == "nls-proj-path-missing" && i.Severity == "info"),
              "path/missing-mod-is-info-not-error", Codes(missingMod) + " exit=" + missingMod.ExitCode);

        if (JunctionOk)
        {
            var p6File = Write("cases/p6/project.json", Project(" { \"path\": \"mods/link\" } "));
            File.WriteAllBytes(S(Fixture, "cases/p6/data.win"), new byte[] { 1 });
            var escape = ProjectContext.Open(p6File);
            Check(escape.ExitCode == 3 && HasIssue(escape.Paths, "nls-proj-path-escape"),
                  "path/junction-escape-detected", Codes(escape) + " exit=" + escape.ExitCode);
        }
        else
        {
            Skip("path/junction-escape-detected", "mklink /J refused on this host");
        }

        var p7File = Write("cases/p7/project.json",
            Project("", "{ \"kind\": \"custom\", \"dataWin\": \"mods/dir.win\" }"));
        Directory.CreateDirectory(S(Fixture, "cases/p7/mods/dir.win"));
        var dataWinDir = ProjectContext.Open(p7File);
        Check(dataWinDir.ExitCode == 3 && HasIssue(dataWinDir.Paths, "nls-proj-path-not-file"),
              "path/dataWin-directory-not-file", Codes(dataWinDir) + " issues=" + string.Join(",", dataWinDir.Paths.Issues.Select(i => i.Code)));

        // An absolute gameRoot outside the project root is legal (contract 6.1).
        var externalRoot = ProjectContext.Open(Write("cases/p8/project.json",
            Project("", "{ \"kind\": \"custom\", \"gameRoot\": \"" + S(Fixture, "outside").Replace("\\", "/") + "\" }")));
        Check(externalRoot.ExitCode == 0 || externalRoot.Diagnostics.All(d => d.Severity != "error"),
              "path/gameRoot-external-absolute-legal", Codes(externalRoot) + " exit=" + externalRoot.ExitCode);

        // ---- 5. Migration core ------------------------------------------------------------------
        var legacyPath = Write("cases/m1/project.json",
            "{\n  \"schemaVersion\": 1,\n  \"id\": \"proj-legacy\",\n  \"displayName\": \"Legacy\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" },\n  \"x-note\": { \"keep\": [1, 2, 3] }\n}\n");
        File.WriteAllBytes(S(Fixture, "cases/m1/data.win"), new byte[] { 1 });
        var legacyLoad = ProjectFileLoader.Load(legacyPath);
        var migrated = ProjectMigration.Migrate(legacyLoad, legacyPath);
        Check(migrated.Attempted && migrated.Changed && migrated.Ok && !migrated.CanWrite,
              "mig/integer-1-converted", "reason=" + (migrated.Reason ?? "<null>"));
        Check(migrated.OutputJson is not null
              && migrated.OutputJson.Contains("\"schemaVersion\": \"1.0\"", StringComparison.Ordinal)
              && !migrated.OutputJson.Contains("\"schemaVersion\": 1", StringComparison.Ordinal),
              "mig/output-uses-string-version", migrated.OutputJson ?? "<null>");
        Check(migrated.OutputJson is not null && migrated.OutputJson.Contains("\"x-note\"", StringComparison.Ordinal)
              && migrated.OutputJson.Contains("keep", StringComparison.Ordinal),
              "mig/unknown-fields-preserved", "x-note missing");
        var revalidated = ProjectFileLoader.LoadText(migrated.OutputJson);
        Check(revalidated.ExitCode == 0, "mig/output-revalidates", "exit=" + revalidated.ExitCode);

        var current = ProjectFileLoader.Load(Write("cases/m2/project.json", Project("")));
        var currentMig = ProjectMigration.Migrate(current);
        Check(!currentMig.Attempted && !currentMig.Changed && currentMig.Ok, "mig/current-version-untouched", currentMig.Reason ?? "");

        var missingVersion = ProjectFileLoader.Load(Write("cases/m3/project.json",
            "{\n  \"id\": \"proj-case\",\n  \"displayName\": \"Case\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" }\n}\n"));
        var missingMig = ProjectMigration.Migrate(missingVersion);
        Check(!missingMig.Attempted && !missingMig.Changed && (missingMig.Reason ?? "").Contains("C-01", StringComparison.Ordinal),
              "mig/missing-version-refused", missingMig.Reason ?? "");

        var nullVersion = ProjectFileLoader.Load(Write("cases/m4/project.json",
            "{\n  \"schemaVersion\": null,\n  \"id\": \"proj-case\",\n  \"displayName\": \"Case\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" }\n}\n"));
        var nullMig = ProjectMigration.Migrate(nullVersion);
        Check(!nullMig.Attempted && !nullMig.Changed, "mig/null-version-refused", nullMig.Reason ?? "");

        var badVersion = ProjectFileLoader.Load(Write("cases/m5/project.json",
            "{\n  \"schemaVersion\": \"2.0\",\n  \"id\": \"proj-case\",\n  \"displayName\": \"Case\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" }\n}\n"));
        var badMig = ProjectMigration.Migrate(badVersion);
        Check(!badMig.Attempted && !badMig.Changed && (badMig.Reason ?? "").Contains("not loadable", StringComparison.Ordinal),
              "mig/unloadable-refused", badMig.Reason ?? "");

        var beforeHash = Sha(legacyPath);
        var beforeStamp = File.GetLastWriteTimeUtc(legacyPath);
        _ = ProjectMigration.Migrate(ProjectFileLoader.Load(legacyPath), legacyPath);
        Check(Sha(legacyPath) == beforeHash && File.GetLastWriteTimeUtc(legacyPath) == beforeStamp,
              "mig/never-writes-the-source-file", "hash-or-timestamp changed");

        // ---- 6. Diagnostic ordering and Ok consistency ------------------------------------------
        var ordered = ProjectContext.Open(Write("cases/o1/project.json",
            "{\n  \"id\": \"proj-case\",\n  \"displayName\": \"Case\",\n  \"dataSource\": { \"kind\": \"custom\", \"dataWin\": \"data.win\" },\n  \"mods\": [ { \"path\": \"../outside\" } ]\n}\n"));
        var orderedCodes = ordered.Diagnostics.Select(d => d.Code).ToArray();
        var firstPath = Array.FindIndex(orderedCodes, c => c.StartsWith("nls-proj-path-", StringComparison.Ordinal));
        var versionAt = Array.IndexOf(orderedCodes, "nls-proj-version-missing");
        Check(versionAt >= 0 && firstPath > versionAt && ordered.ExitCode == 3,
              "ctx/loader-diagnostics-before-path-issues", string.Join(",", orderedCodes));
        Check(ordered.Ok == (ordered.ExitCode == 0), "ctx/ok-matches-exit-code", "ok=" + ordered.Ok + " exit=" + ordered.ExitCode);

        Console.WriteLine("RESULT: " + (_fails == 0 ? "OK" : "FAIL") +
                          " checks=" + _checks + " failures=" + _fails + " skips=" + _skips);
        return _fails == 0 ? 0 : 1;
    }
}
'@
Set-Content -LiteralPath $program -Value $testSource -Encoding UTF8

$code = 1
try {
    & $dotnet run --project $proj -c Release --nologo
    $code = $LASTEXITCODE
    if ($code -eq 0) {
        Write-Host "PASSED: project-context-test"
    } else {
        Write-Host "FAILED: project-context-test (exit $code)"
    }
} finally {
    if (-not $Keep) {
        Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue
    }
}
exit $code
