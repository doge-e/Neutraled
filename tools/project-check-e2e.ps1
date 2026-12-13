# tools/project-check-e2e.ps1 - real CLI end-to-end test for --project-check (P2-R9).
#
# What it proves: the built GUI executable exposes --project-check, writes exactly ONE parseable JSON
# document to stdout (no command log, no build noise), and maps project problems to the documented
# exit codes (0 = clean, 2 = loadable with errors, 3 = unloadable).
#
# Coverage: valid project (custom + real data.win), single UTF-8 BOM, invalid UTF-8, UTF-16 BOM,
# explicit null version, major/minor overflow, missing required field, schema-only violation,
# invalid path, directory argument, BOM-only file, empty file, and the P2-R10 A3 exit-code split:
# fatal path failures (text-invalid, escape, not-directory, not-file, missing data source) exit 3,
# a missing mods[].path stays informational (exit 0), and schema-only violations stay exit 2.
# P3-R1: a mods[].path that walks through a regular file reports nls-proj-path-parent-not-directory
# and exits 3 (it is not treated as a missing leaf).
#
# Isolated: every fixture is created under %TEMP%\ntl-project-check-e2e-<pid>; nothing outside that
# tree is read or written, and no game file is touched.
#
# Usage: powershell -ExecutionPolicy Bypass -File tools\project-check-e2e.ps1 [-Keep]
# Exit codes: 0 = all checks passed, 1 = a check failed, 2 = the environment is not usable.

param([switch]$Keep, [switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $toolsDir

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

$guiProj = Join-Path $repo 'gui\Neutraled.Gui.csproj'
if (-not (Test-Path -LiteralPath $guiProj)) {
    Write-Host "SKIP: missing $guiProj"
    exit 2
}
if (-not $env:NTL_UTMT_DIR -and (Test-Path -LiteralPath 'C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\UTMT')) {
    $env:NTL_UTMT_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\UTMT'
}

if (-not $NoBuild) {
    Write-Host "building $guiProj (Release)"
    & $dotnet build $guiProj -c Release --nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "SKIP: GUI Release build failed (exit $LASTEXITCODE)"
        exit 2
    }
}
$dll = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.dll'
if (-not (Test-Path -LiteralPath $dll)) {
    Write-Host "SKIP: built CLI not found at $dll"
    exit 2
}

$work = Join-Path $env:TEMP ("ntl-project-check-e2e-" + $PID)
if (Test-Path -LiteralPath $work) { Remove-Item -Recurse -Force -LiteralPath $work }
New-Item -ItemType Directory -Force -Path $work | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)

$checks = 0
$fails = 0
$skips = 0

function Check([bool]$ok, [string]$label, [string]$detail) {
    $script:checks++
    if ($ok) {
        Write-Host ("PASS " + $label)
        return
    }
    $script:fails++
    Write-Host ("FAIL " + $label + " :: " + $detail)
}

function Skip([string]$label, [string]$reason) {
    $script:skips++
    Write-Host ("SKIP " + $label + " :: " + $reason)
}

function New-Case([string]$name, [string]$json) {
    $dir = Join-Path $work $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $file = Join-Path $dir 'project.json'
    [System.IO.File]::WriteAllText($file, $json, $utf8)
    return $dir
}

function New-DataWin([string]$dir) {
    [System.IO.File]::WriteAllBytes((Join-Path $dir 'data.win'), [byte[]](1, 2, 3, 4))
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

function Get-Codes($parsed) {
    if ($null -eq $parsed -or $null -eq $parsed.diagnostics) { return '' }
    return (($parsed.diagnostics | ForEach-Object { $_.code }) -join ',')
}

function Invoke-Case([string]$name, [string]$target, [int]$expectedExit, [string]$expectCode) {
    $r = Invoke-Cli $target
    $text = $r.Out
    if ($null -eq $text) { $text = '' }
    $text = $text.TrimStart([char]0xFEFF).Trim()
    $parsed = $null
    $jsonOk = $false
    if ($text.Length -gt 0) {
        try {
            $parsed = $text | ConvertFrom-Json
            $jsonOk = ($text.StartsWith('{') -and $text.EndsWith('}'))
        } catch {
            $jsonOk = $false
        }
    }
    $detail = 'exit=' + $r.Exit + ' expected=' + $expectedExit + ' codes=' + (Get-Codes $parsed)
    if ($r.Err) { $detail = $detail + ' stderr=' + $r.Err.Trim() }
    $ok = $jsonOk -and ($r.Exit -eq $expectedExit)
    if ($ok -and $null -ne $parsed) {
        $ok = ($parsed.command -eq 'project-check') -and ($parsed.exitCode -eq $r.Exit)
    }
    if ($ok -and $expectCode.Length -gt 0) {
        $ok = @($parsed.diagnostics | Where-Object { $_.code -eq $expectCode }).Count -ge 1
    }
    Check $ok $name $detail
    return $parsed
}


# ---- fixtures (each one is an isolated case directory) ------------------------------
$okJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "dataWin": "data.win" }
}
'@

$nullVersionJson = @'
{
  "schemaVersion": null,
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "dataWin": "data.win" }
}
'@

$majorOverflowJson = @'
{
  "schemaVersion": "99999999999999.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "dataWin": "data.win" }
}
'@

$minorOverflowJson = @'
{
  "schemaVersion": "1.99999999999999",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "dataWin": "data.win" }
}
'@

$missingRequiredJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "dataSource": { "kind": "custom", "dataWin": "data.win" }
}
'@

$schemaErrorJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "dataWin": "data.win" },
  "mods": [ { "path": "mods/ok", "enabled": "yes" } ]
}
'@

$invalidPathJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "dataWin": "data.win" },
  "mods": [ { "path": "../outside" } ]
}
'@

# ---- 1. valid document --------------------------------------------------------------
$okDir = New-Case 'ok-custom-datwin' $okJson
New-DataWin $okDir
Invoke-Case 'e2e/valid-exit-0' $okDir 0 '' | Out-Null

# ---- 2. one leading UTF-8 BOM -------------------------------------------------------
$bomDir = New-Case 'ok-utf8-bom' $okJson
$bomFile = Join-Path $bomDir 'project.json'
$plain = [System.IO.File]::ReadAllBytes($bomFile)
$bom = [byte[]](0xEF, 0xBB, 0xBF) + $plain
[System.IO.File]::WriteAllBytes($bomFile, $bom)
New-DataWin $bomDir
Invoke-Case 'e2e/single-utf8-bom-exit-0' $bomDir 0 '' | Out-Null

# ---- 3. invalid UTF-8 ---------------------------------------------------------------
$badDir = New-Case 'invalid-utf8' $okJson
[System.IO.File]::WriteAllBytes((Join-Path $badDir 'project.json'), [byte[]](0x7B, 0x22, 0xC3, 0x28, 0x7D))
New-DataWin $badDir
Invoke-Case 'e2e/invalid-utf8-exit-3' $badDir 3 'nls-proj-file-encoding' | Out-Null

# ---- 4. UTF-16 BOM ------------------------------------------------------------------
$u16Dir = New-Case 'utf16-bom' $okJson
$u16 = New-Object System.Text.UnicodeEncoding($false, $true)
[System.IO.File]::WriteAllText((Join-Path $u16Dir 'project.json'), $okJson, $u16)
New-DataWin $u16Dir
Invoke-Case 'e2e/utf16-bom-exit-3' $u16Dir 3 'nls-proj-file-encoding' | Out-Null

# ---- 5. explicit null version -------------------------------------------------------
$nullDir = New-Case 'null-version' $nullVersionJson
New-DataWin $nullDir
Invoke-Case 'e2e/explicit-null-version-exit-3' $nullDir 3 'nls-proj-version-malformed' | Out-Null

# ---- 6/7. version overflow (16 characters, no int.Parse) ----------------------------
$majorDir = New-Case 'major-overflow' $majorOverflowJson
New-DataWin $majorDir
Invoke-Case 'e2e/major-overflow-exit-3' $majorDir 3 'nls-proj-version-unsupported' | Out-Null

$minorDir = New-Case 'minor-overflow' $minorOverflowJson
New-DataWin $minorDir
Invoke-Case 'e2e/minor-overflow-exit-0' $minorDir 0 'nls-proj-version-minor-unknown' | Out-Null

# ---- 8. missing required field ------------------------------------------------------
$missingDir = New-Case 'missing-required' $missingRequiredJson
New-DataWin $missingDir
Invoke-Case 'e2e/missing-required-exit-3' $missingDir 3 'nls-proj-required-field-missing' | Out-Null

# ---- 9. schema-only violation (loadable, exit 2) ------------------------------------
$schemaDir = New-Case 'schema-error' $schemaErrorJson
New-DataWin $schemaDir
New-Item -ItemType Directory -Force -Path (Join-Path $schemaDir 'mods\ok') | Out-Null
Invoke-Case 'e2e/schema-error-exit-2' $schemaDir 2 'nls-proj-schema-violation' | Out-Null

# ---- 10. invalid path ---------------------------------------------------------------
$pathDir = New-Case 'invalid-path' $invalidPathJson
New-DataWin $pathDir
Invoke-Case 'e2e/invalid-path-exit-3' $pathDir 3 'nls-proj-path-invalid' | Out-Null

# ---- 11. directory argument ---------------------------------------------------------
Invoke-Case 'e2e/directory-argument-exit-0' $okDir 0 '' | Out-Null

# ---- 12. BOM-only -------------------------------------------------------------------
$bomOnlyDir = New-Case 'bom-only' $okJson
[System.IO.File]::WriteAllBytes((Join-Path $bomOnlyDir 'project.json'), [byte[]](0xEF, 0xBB, 0xBF))
New-DataWin $bomOnlyDir
Invoke-Case 'e2e/bom-only-exit-3' $bomOnlyDir 3 'nls-proj-file-bom-only' | Out-Null

# ---- 13. empty file -----------------------------------------------------------------
$emptyDir = New-Case 'empty-file' $okJson
[System.IO.File]::WriteAllBytes((Join-Path $emptyDir 'project.json'), [byte[]]@())
New-DataWin $emptyDir
Invoke-Case 'e2e/empty-file-exit-3' $emptyDir 3 'nls-proj-json-malformed' | Out-Null
# ---- 14. gameRoot points at a plain file (fatal, exit 3) -----------------------------
$gameRootFileJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "plain.bin", "dataWin": "data.win" }
}
'@
$gameRootFileDir = New-Case 'gameRoot-plain-file' $gameRootFileJson
[System.IO.File]::WriteAllText((Join-Path $gameRootFileDir 'plain.bin'), 'not a directory', $utf8)
New-DataWin $gameRootFileDir
Invoke-Case 'e2e/gameRoot-plain-file-exit-3' $gameRootFileDir 3 'nls-proj-path-not-directory' | Out-Null

# ---- 15. dataWin points at a directory (fatal, exit 3) -------------------------------
$dataWinDirJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "data-win-dir" }
}
'@
$dataWinDirCase = New-Case 'dataWin-directory' $dataWinDirJson
New-Item -ItemType Directory -Force -Path (Join-Path $dataWinDirCase 'game') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $dataWinDirCase 'data-win-dir') | Out-Null
Invoke-Case 'e2e/dataWin-directory-exit-3' $dataWinDirCase 3 'nls-proj-path-not-file' | Out-Null

# ---- 16. dataWin missing (fatal, exit 3) ---------------------------------------------
$dataWinMissingJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "missing.win" }
}
'@
$dataWinMissingDir = New-Case 'dataWin-missing' $dataWinMissingJson
New-Item -ItemType Directory -Force -Path (Join-Path $dataWinMissingDir 'game') | Out-Null
Invoke-Case 'e2e/dataWin-missing-exit-3' $dataWinMissingDir 3 'nls-proj-path-missing' | Out-Null

# ---- 17. missing mods[].path stays informational (exit 0) ----------------------------
$modMissingJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "data.win" },
  "mods": [ { "path": "mods/absent" } ]
}
'@
$modMissingDir = New-Case 'mod-missing' $modMissingJson
New-Item -ItemType Directory -Force -Path (Join-Path $modMissingDir 'game') | Out-Null
New-DataWin $modMissingDir
Invoke-Case 'e2e/mod-missing-exit-0' $modMissingDir 0 'nls-proj-path-missing' | Out-Null

# ---- 18. absolute mods[].path is fatal (exit 3) -------------------------------------
$modAbsoluteJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "data.win" },
  "mods": [ { "path": "C:\\outside" } ]
}
'@
$modAbsoluteDir = New-Case 'mod-absolute' $modAbsoluteJson
New-Item -ItemType Directory -Force -Path (Join-Path $modAbsoluteDir 'game') | Out-Null
New-DataWin $modAbsoluteDir
Invoke-Case 'e2e/mod-absolute-exit-3' $modAbsoluteDir 3 'nls-proj-mod-path-absolute' | Out-Null

# ---- 19. a mod junction that escapes the root is fatal (exit 3) ---------------------
$junctionJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "data.win" },
  "mods": [ { "path": "mods/escape" } ]
}
'@
$junctionDir = New-Case 'junction-escape' $junctionJson
New-Item -ItemType Directory -Force -Path (Join-Path $junctionDir 'game') | Out-Null
New-DataWin $junctionDir
$outsideTarget = Join-Path $work 'outside-target'
New-Item -ItemType Directory -Force -Path $outsideTarget | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $junctionDir 'mods') | Out-Null
$junctionOk = $false
try {
    New-Item -ItemType Junction -Path (Join-Path $junctionDir 'mods\escape') -Target $outsideTarget -ErrorAction Stop | Out-Null
    $junctionOk = $true
} catch {
    Skip 'e2e/junction-escape-exit-3' ('junction creation failed: ' + $_.Exception.Message)
}
if ($junctionOk) {
    Invoke-Case 'e2e/junction-escape-exit-3' $junctionDir 3 'nls-proj-path-escape' | Out-Null
}

# ---- 20. mods[].path walks through a regular file (fatal, exit 3) --------------------
# P3-R1: the deepest existing prefix is a regular file, so this is not a "missing leaf" (which would be
# informational for mods[].path) - the path can never resolve and must be fatal with its own code.
$modThroughFileJson = @'
{
  "schemaVersion": "1.0",
  "id": "proj-e2e",
  "displayName": "E2E",
  "dataSource": { "kind": "custom", "gameRoot": "game", "dataWin": "data.win" },
  "mods": [ { "path": "plain-file/child-mod" } ]
}
'@
$modThroughFileDir = New-Case 'mod-through-plain-file' $modThroughFileJson
New-Item -ItemType Directory -Force -Path (Join-Path $modThroughFileDir 'game') | Out-Null
New-DataWin $modThroughFileDir
[System.IO.File]::WriteAllText((Join-Path $modThroughFileDir 'plain-file'), 'not a directory', $utf8)
Invoke-Case 'e2e/mod-through-plain-file-exit-3' $modThroughFileDir 3 'nls-proj-path-parent-not-directory' | Out-Null


if (-not $Keep) {
    Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue
}

$result = if ($fails -eq 0) { 'OK' } else { 'FAIL' }
Write-Host ("RESULT: " + $result + " checks=" + $checks + " failures=" + $fails + " skips=" + $skips)
if ($fails -eq 0) {
    Write-Host 'PASSED: project-check-e2e'
    exit 0
}
exit 1
