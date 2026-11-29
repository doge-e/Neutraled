<#
Full-suite mapedit self-test fail-closed gate (task 12)

Why it is needed: tools\verify-fast.ps1 used to judge only by the child process exit code and never inspected the self-test output.
A single MAPEDIT-TEST PASS anywhere in the log could be taken as a pass, so "log truncated", "ran with
--allow-stale", "some group fell short of MinChecks", "FAIL present but the conclusion line still says PASS" could all be
misjudged as success.

What this script does: run the full self-test once for real (--print-contract) and check the output line by line as **evidence**;
any unmet item returns 1 (fail-closed). Items checked:

  1) the self-test process exit code must be 0;
  2) the log must exist, be non-empty, and have enough lines for "group count × 2 contract lines + conclusion line";
  3) exactly one MAPEDIT-TEST PASS, and it must be the **last** MAPEDIT-TEST line; any
     MAPEDIT-TEST FAIL means failure (it is not enough to just look for "PASS appears in the log");
  4) every group declared by --list-groups must have exactly one CONTRACT group=<id> checks=<n> min=<m>
     and one CONTRACT-ACTUAL <id>=<n>; extra undeclared groups, duplicate lines and unparsable fields all count as failure;
  5) each group's checks >= min, and checks must equal the number in the same-named CONTRACT-ACTUAL (the two pieces of evidence must agree);
  6) the ^PASS line count must equal the sum of each group's checks; the ^FAIL line count must be 0;
  7) STALE-OVERRIDE and GUARD problem must appear 0 times; the full log must contain GUARD ok
     (proving the assembly identity guard really ran before the run);
  8) the log must not contain [filter] lines (a full run should not carry a filter).

The total is not hard-coded to 955: completeness is judged by "group contracts agreeing", and adding/removing normal assertions
adapts automatically as long as MapeditSelfTest.Groups MinChecks is updated in sync. -MinTotal is an optional fallback (default 0 = off);
update rule: enable it only when you want to hold a total that has already been reached, and "only raise, never lower" — raise it in sync after adding assertions.

Usage:
  pwsh -File tools\selftest-gate.ps1
  pwsh -File tools\selftest-gate.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
  pwsh -File tools\selftest-gate.ps1 -MinTotal 955
  # Parse existing evidence only (for regression tests; the production path must run for real):
  pwsh -File tools\selftest-gate.ps1 -ReplayLog <full.log> -ReplayGroups <groups.log> -ReplayExit 0

Exit codes: 0 evidence complete and passing; 1 evidence missing/incomplete or a failure; 2 environment not satisfied (missing exe or data.win).
#>
param(
    [string]$DotnetRoot = '',
    [string]$ExePath = '',
    [string]$DataWin = '',
    [string]$LogDir = '',
    [int]$MinTotal = 0,
    [string]$ReplayLog = '',
    [string]$ReplayGroups = '',
    [int]$ReplayExit = 0
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repoRoot = Split-Path -Parent $toolsDir
$gameRoot = Split-Path -Parent $repoRoot
if (-not $ExePath) { $ExePath = Join-Path $repoRoot 'gui\bin\Release\net9.0-windows\ntl-gui.exe' }
if (-not $DataWin) { $DataWin = Join-Path $gameRoot 'chapter1_windows\data.win' }
if (-not $LogDir) { $LogDir = Join-Path $env:TEMP ('ntl-selftest-gate-' + $PID) }
$replay = [bool]$ReplayLog

if ($DotnetRoot) { $env:DOTNET_ROOT = $DotnetRoot }
elseif (-not $env:DOTNET_ROOT) {
    $guess = Join-Path $env:USERPROFILE '.dotnet'
    if (Test-Path -LiteralPath $guess) { $env:DOTNET_ROOT = $guess }
}

function Read-Evidence([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { return [System.IO.File]::ReadAllLines($path) } catch { return $null }
}

# ---------- Gather evidence ----------
$fullLog = ''
$groupsLog = ''
$exitCode = 0
if ($replay) {
    $fullLog = $ReplayLog
    $groupsLog = $ReplayGroups
    $exitCode = $ReplayExit
    Write-Host ('SELFTEST-GATE replay: exit=' + $exitCode)
    Write-Host ('  log: ' + $fullLog)
    Write-Host ('  groups: ' + $groupsLog)
}
else {
    if (-not (Test-Path -LiteralPath $ExePath)) { Write-Host ('[FAIL] missing ' + $ExePath + ' (build gui/Neutraled.Gui.csproj first)') -ForegroundColor Red; exit 2 }
    if (-not (Test-Path -LiteralPath $DataWin)) { Write-Host ('[FAIL] missing ' + $DataWin) -ForegroundColor Red; exit 2 }
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    $workDir = Join-Path $LogDir 'fixture'
    New-Item -ItemType Directory -Force -Path $workDir | Out-Null
    $fullLog = Join-Path $LogDir 'full.log'
    $groupsLog = Join-Path $LogDir 'groups.log'

    Write-Host '===== full mapedit self-test (evidence run) ====='
    Write-Host ('  exe: ' + $ExePath)
    Write-Host ('  src: ' + $DataWin + ' (read-only)')
    Write-Host ('  log: ' + $fullLog)

    $groupsExit = 0
    $elapsed = 0
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $ExePath mapedit mapedit-test --list-groups *> $groupsLog
        $groupsExit = $LASTEXITCODE
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        & $ExePath mapedit mapedit-test $DataWin $workDir --print-contract *> $fullLog
        $exitCode = $LASTEXITCODE
        $sw.Stop()
        $elapsed = [math]::Round($sw.Elapsed.TotalSeconds, 1)
    }
    finally { $ErrorActionPreference = $prev }
    Write-Host ('  --list-groups exit=' + $groupsExit + '; full exit=' + $exitCode + ', elapsed ' + $elapsed + ' s')
    if ($groupsExit -ne 0) {
        Write-Host ('[FAIL] --list-groups exit code ' + $groupsExit + ' (log ' + $groupsLog + ')') -ForegroundColor Red
        Write-Host 'SELFTEST-GATE FAIL (could not obtain the authoritative test group list)' -ForegroundColor Red
        exit 1
    }
}

$problems = New-Object System.Collections.Generic.List[string]
$lines = Read-Evidence $fullLog
if ($null -eq $lines) { $lines = @() }
$groupLines = Read-Evidence $groupsLog
if ($null -eq $groupLines) { $groupLines = @() }

if ($lines.Count -eq 0) {
    Write-Host ('SELFTEST-GATE FAIL: self-test log missing or empty (' + $fullLog + ')') -ForegroundColor Red
    exit 1
}

# ---------- 1) Exit code ----------
if ($exitCode -ne 0) { $problems.Add('selftest exit code ' + $exitCode + ' (expected 0)') }

# ---------- 2) Authoritative group list ----------
$groupIds = @()
foreach ($l in $groupLines) {
    if ($l -match '^\s{2}([a-z0-9][a-z0-9-]*)\s{2,}\S') {
        if ($Matches[1] -ne 'all') { $groupIds += $Matches[1] }
    }
}
$groupIds = @($groupIds | Select-Object -Unique)
if ($groupIds.Count -eq 0) { $problems.Add('--list-groups produced no test groups (output format changed, command failed, or the file is not a group list)') }

# ---------- Basic log integrity ----------
if ($groupIds.Count -gt 0 -and $lines.Count -lt ($groupIds.Count * 2 + 1)) {
    $problems.Add('log has only ' + $lines.Count + ' lines, fewer than "' + $groupIds.Count + ' groups x 2 contract lines + conclusion line"; likely truncated')
}

# ---------- 3) Final conclusion line ----------
$concl = @($lines | Where-Object { $_ -match '^MAPEDIT-TEST ' })
$lastConcl = ''
if ($concl.Count -gt 0) { $lastConcl = [string]$concl[$concl.Count - 1] }
$passConcl = @($concl | Where-Object { $_ -eq 'MAPEDIT-TEST PASS' })
$failConcl = @($concl | Where-Object { $_ -match '^MAPEDIT-TEST FAIL' })
if ($failConcl.Count -gt 0) { $problems.Add('log contains ' + $failConcl.Count + ' MAPEDIT-TEST FAIL lines (first: ' + $failConcl[0] + ')') }
if ($passConcl.Count -ne 1) { $problems.Add('MAPEDIT-TEST PASS appears ' + $passConcl.Count + ' times (must be exactly 1)') }
if ($lastConcl -ne 'MAPEDIT-TEST PASS') { $problems.Add('last MAPEDIT-TEST line is not PASS: ' + $lastConcl + ' (conclusion missing, truncated, or followed by another conclusion)') }

# ---------- 4) Contract line parsing ----------
$contracts = @{}
$actuals = @{}
$contractDup = @()
$actualDup = @()
$contractBad = @()
foreach ($l in @($lines | Where-Object { $_ -match '^CONTRACT group=' })) {
    if ($l -match '^CONTRACT group=([a-z0-9-]+) checks=([0-9]+) min=([0-9]+)\s*$') {
        $id = $Matches[1]
        if ($contracts.ContainsKey($id)) { $contractDup += $id }
        $contracts[$id] = [pscustomobject]@{ Checks = [int]$Matches[2]; Min = [int]$Matches[3] }
    }
    else { $contractBad += $l }
}
foreach ($l in @($lines | Where-Object { $_ -match '^CONTRACT-ACTUAL ' })) {
    if ($l -match '^CONTRACT-ACTUAL ([a-z0-9-]+)=([0-9]+)\s*$') {
        $id = $Matches[1]
        if ($actuals.ContainsKey($id)) { $actualDup += $id }
        $actuals[$id] = [int]$Matches[2]
    }
    else { $contractBad += $l }
}
if ($contractDup.Count -gt 0) { $problems.Add('duplicate CONTRACT group= lines: ' + (($contractDup | Select-Object -Unique) -join ', ')) }
if ($actualDup.Count -gt 0) { $problems.Add('duplicate CONTRACT-ACTUAL lines: ' + (($actualDup | Select-Object -Unique) -join ', ')) }
if ($contractBad.Count -gt 0) { $problems.Add('unparsable contract lines: ' + $contractBad.Count + ' (first: ' + $contractBad[0] + ')') }

# ---------- 5) Group coverage + per-group compliance ----------
$sumChecks = 0
$sumMin = 0
foreach ($id in $groupIds) {
    if (-not $contracts.ContainsKey($id)) {
        $problems.Add('group ' + $id + ' is missing its CONTRACT group= line (not run, below MinChecks, or log truncated)')
        continue
    }
    $sumChecks += $contracts[$id].Checks
    $sumMin += $contracts[$id].Min
    if ($contracts[$id].Checks -lt $contracts[$id].Min) {
        $problems.Add('group ' + $id + ' ran only ' + $contracts[$id].Checks + ' checks, below the contract minimum ' + $contracts[$id].Min)
    }
    if (-not $actuals.ContainsKey($id)) {
        $problems.Add('group ' + $id + ' is missing its CONTRACT-ACTUAL line')
    }
    elseif ($actuals[$id] -ne $contracts[$id].Checks) {
        $problems.Add('group ' + $id + ': checks=' + $contracts[$id].Checks + ' vs CONTRACT-ACTUAL=' + $actuals[$id] + ' (mismatch)')
    }
}
foreach ($id in @($contracts.Keys)) {
    if ($groupIds -notcontains $id) { $problems.Add('CONTRACT contains a group not declared by --list-groups: ' + $id) }
}
foreach ($id in @($actuals.Keys)) {
    if ($groupIds -notcontains $id) { $problems.Add('CONTRACT-ACTUAL contains an undeclared group: ' + $id) }
}

# ---------- 6) Assertion count self-consistency ----------
$passLines = @($lines | Where-Object { $_ -match '^PASS ' })
$failLines = @($lines | Where-Object { $_ -match '^FAIL ' })
if ($failLines.Count -gt 0) { $problems.Add('log contains ' + $failLines.Count + ' FAIL assertions (first: ' + $failLines[0] + ')') }
if ($passLines.Count -ne $sumChecks) {
    $problems.Add('PASS line count ' + $passLines.Count + ' does not match the sum of per-group checks ' + $sumChecks + ' (evidence inconsistent)')
}

# ---------- 7) Allow markers and guard ----------
$staleCount = @($lines | Where-Object { $_ -match 'STALE-OVERRIDE' }).Count
if ($staleCount -gt 0) { $problems.Add('STALE-OVERRIDE appears ' + $staleCount + ' times in the log (a forced --allow-stale result cannot be used as passing evidence)') }
$guardProblem = @($lines | Where-Object { $_ -match '^GUARD problem' }).Count
if ($guardProblem -gt 0) { $problems.Add('GUARD problem appears ' + $guardProblem + ' times in the log (the identity guard rejected this run)') }
$guardOk = @($lines | Where-Object { $_ -match '^GUARD ok' }).Count
if ($guardOk -lt 1) { $problems.Add('no GUARD ok in the log: cannot prove the assembly identity guard ran before the test') }

# ---------- 8) Must be a full run ----------
$filterRows = @($lines | Where-Object { $_ -match '^\s*\[filter\]' }).Count
if ($filterRows -gt 0) { $problems.Add('[filter] lines present in the log: this is not a full run') }

# ---------- Optional total fallback ----------
if ($MinTotal -gt 0 -and $sumChecks -lt $MinTotal) {
    $problems.Add('total assertion count ' + $sumChecks + ' is below -MinTotal ' + $MinTotal)
}

# ---------- Report ----------
Write-Host ''
Write-Host ('SELFTEST-GATE groups=' + $groupIds.Count + ' checks=' + $sumChecks + ' (sum of group minimums ' + $sumMin + ') PASS lines=' + $passLines.Count + ' FAIL lines=' + $failLines.Count)
foreach ($id in $groupIds) {
    if ($contracts.ContainsKey($id)) {
        Write-Host ('  group=' + $id.PadRight(18) + ' checks=' + $contracts[$id].Checks + ' min=' + $contracts[$id].Min)
    }
}
Write-Host ('SELFTEST-GATE log=' + $fullLog)
if ($problems.Count -eq 0) {
    Write-Host 'SELFTEST-GATE PASS' -ForegroundColor Green
    exit 0
}
Write-Host ('SELFTEST-GATE FAIL (' + $problems.Count + ' evidence problems)') -ForegroundColor Red
foreach ($p in $problems) { Write-Host ('  - ' + $p) -ForegroundColor Red }
exit 1
