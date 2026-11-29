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
    if (-not (Test-Path -LiteralPath $ExePath)) { Write-Host ('[FAIL] 缺少 ' + $ExePath + '（先构建 gui/Neutraled.Gui.csproj）') -ForegroundColor Red; exit 2 }
    if (-not (Test-Path -LiteralPath $DataWin)) { Write-Host ('[FAIL] 缺少 ' + $DataWin) -ForegroundColor Red; exit 2 }
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    $workDir = Join-Path $LogDir 'fixture'
    New-Item -ItemType Directory -Force -Path $workDir | Out-Null
    $fullLog = Join-Path $LogDir 'full.log'
    $groupsLog = Join-Path $LogDir 'groups.log'

    Write-Host '===== 全量 mapedit 自测（证据跑） ====='
    Write-Host ('  exe: ' + $ExePath)
    Write-Host ('  src: ' + $DataWin + '（只读）')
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
    Write-Host ('  --list-groups exit=' + $groupsExit + '；全量 exit=' + $exitCode + '，用时 ' + $elapsed + ' s')
    if ($groupsExit -ne 0) {
        Write-Host ('[FAIL] --list-groups 退出码 ' + $groupsExit + '（日志 ' + $groupsLog + '）') -ForegroundColor Red
        Write-Host 'SELFTEST-GATE FAIL（无法取得权威测试组清单）' -ForegroundColor Red
        exit 1
    }
}

$problems = New-Object System.Collections.Generic.List[string]
$lines = Read-Evidence $fullLog
if ($null -eq $lines) { $lines = @() }
$groupLines = Read-Evidence $groupsLog
if ($null -eq $groupLines) { $groupLines = @() }

if ($lines.Count -eq 0) {
    Write-Host ('SELFTEST-GATE FAIL: 自测日志缺失或为空（' + $fullLog + '）') -ForegroundColor Red
    exit 1
}

# ---------- 1) Exit code ----------
if ($exitCode -ne 0) { $problems.Add('自测退出码 ' + $exitCode + '（要求 0）') }

# ---------- 2) Authoritative group list ----------
$groupIds = @()
foreach ($l in $groupLines) {
    if ($l -match '^\s{2}([a-z0-9][a-z0-9-]*)\s{2,}\S') {
        if ($Matches[1] -ne 'all') { $groupIds += $Matches[1] }
    }
}
$groupIds = @($groupIds | Select-Object -Unique)
if ($groupIds.Count -eq 0) { $problems.Add('--list-groups 没有解析出任何测试组（输出格式变化、命令失败或文件不是组清单）') }

# ---------- Basic log integrity ----------
if ($groupIds.Count -gt 0 -and $lines.Count -lt ($groupIds.Count * 2 + 1)) {
    $problems.Add('日志只有 ' + $lines.Count + ' 行，少于「' + $groupIds.Count + ' 组 × 2 条契约行 + 结论行」，疑为截断')
}

# ---------- 3) Final conclusion line ----------
$concl = @($lines | Where-Object { $_ -match '^MAPEDIT-TEST ' })
$lastConcl = ''
if ($concl.Count -gt 0) { $lastConcl = [string]$concl[$concl.Count - 1] }
$passConcl = @($concl | Where-Object { $_ -eq 'MAPEDIT-TEST PASS' })
$failConcl = @($concl | Where-Object { $_ -match '^MAPEDIT-TEST FAIL' })
if ($failConcl.Count -gt 0) { $problems.Add('日志里有 ' + $failConcl.Count + ' 条 MAPEDIT-TEST FAIL（第一条: ' + $failConcl[0] + '）') }
if ($passConcl.Count -ne 1) { $problems.Add('MAPEDIT-TEST PASS 出现 ' + $passConcl.Count + ' 次（必须恰好 1 次）') }
if ($lastConcl -ne 'MAPEDIT-TEST PASS') { $problems.Add('最后一条 MAPEDIT-TEST 行不是 PASS: ' + $lastConcl + '（结论缺失、被截断或后面还有其它结论）') }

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
if ($contractDup.Count -gt 0) { $problems.Add('CONTRACT group= 行重复: ' + (($contractDup | Select-Object -Unique) -join ', ')) }
if ($actualDup.Count -gt 0) { $problems.Add('CONTRACT-ACTUAL 行重复: ' + (($actualDup | Select-Object -Unique) -join ', ')) }
if ($contractBad.Count -gt 0) { $problems.Add('无法解析的契约行 ' + $contractBad.Count + ' 条（第一条: ' + $contractBad[0] + '）') }

# ---------- 5) Group coverage + per-group compliance ----------
$sumChecks = 0
$sumMin = 0
foreach ($id in $groupIds) {
    if (-not $contracts.ContainsKey($id)) {
        $problems.Add('组 ' + $id + ' 缺少 CONTRACT group= 行（该组未执行、未达 MinChecks 或日志被截断）')
        continue
    }
    $sumChecks += $contracts[$id].Checks
    $sumMin += $contracts[$id].Min
    if ($contracts[$id].Checks -lt $contracts[$id].Min) {
        $problems.Add('组 ' + $id + ' 只执行 ' + $contracts[$id].Checks + ' 条断言，低于契约下限 ' + $contracts[$id].Min)
    }
    if (-not $actuals.ContainsKey($id)) {
        $problems.Add('组 ' + $id + ' 缺少 CONTRACT-ACTUAL 行')
    }
    elseif ($actuals[$id] -ne $contracts[$id].Checks) {
        $problems.Add('组 ' + $id + ' 的 checks=' + $contracts[$id].Checks + ' 与 CONTRACT-ACTUAL=' + $actuals[$id] + ' 不一致')
    }
}
foreach ($id in @($contracts.Keys)) {
    if ($groupIds -notcontains $id) { $problems.Add('CONTRACT 里出现未在 --list-groups 声明的组: ' + $id) }
}
foreach ($id in @($actuals.Keys)) {
    if ($groupIds -notcontains $id) { $problems.Add('CONTRACT-ACTUAL 里出现未声明的组: ' + $id) }
}

# ---------- 6) Assertion count self-consistency ----------
$passLines = @($lines | Where-Object { $_ -match '^PASS ' })
$failLines = @($lines | Where-Object { $_ -match '^FAIL ' })
if ($failLines.Count -gt 0) { $problems.Add('日志里有 ' + $failLines.Count + ' 条 FAIL 断言（第一条: ' + $failLines[0] + '）') }
if ($passLines.Count -ne $sumChecks) {
    $problems.Add('PASS 行数 ' + $passLines.Count + ' 与各组 checks 之和 ' + $sumChecks + ' 不一致（证据不自洽）')
}

# ---------- 7) Allow markers and guard ----------
$staleCount = @($lines | Where-Object { $_ -match 'STALE-OVERRIDE' }).Count
if ($staleCount -gt 0) { $problems.Add('日志里出现 STALE-OVERRIDE ' + $staleCount + ' 次（--allow-stale 的强制执行结果不能当作通过证据）') }
$guardProblem = @($lines | Where-Object { $_ -match '^GUARD problem' }).Count
if ($guardProblem -gt 0) { $problems.Add('日志里出现 GUARD problem ' + $guardProblem + ' 次（身份门卫拒绝了这次运行）') }
$guardOk = @($lines | Where-Object { $_ -match '^GUARD ok' }).Count
if ($guardOk -lt 1) { $problems.Add('日志里没有 GUARD ok：无法证明运行前执行过程序集身份校验') }

# ---------- 8) Must be a full run ----------
$filterRows = @($lines | Where-Object { $_ -match '^\s*\[filter\]' }).Count
if ($filterRows -gt 0) { $problems.Add('日志里出现 [filter] 行：这不是全量运行') }

# ---------- Optional total fallback ----------
if ($MinTotal -gt 0 -and $sumChecks -lt $MinTotal) {
    $problems.Add('断言总数 ' + $sumChecks + ' 低于 -MinTotal ' + $MinTotal)
}

# ---------- Report ----------
Write-Host ''
Write-Host ('SELFTEST-GATE 组数=' + $groupIds.Count + ' 断言=' + $sumChecks + '（各组下限合计 ' + $sumMin + '）PASS 行=' + $passLines.Count + ' FAIL 行=' + $failLines.Count)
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
Write-Host ('SELFTEST-GATE FAIL（' + $problems.Count + ' 项证据不足）') -ForegroundColor Red
foreach ($p in $problems) { Write-Host ('  - ' + $p) -ForegroundColor Red }
exit 1
