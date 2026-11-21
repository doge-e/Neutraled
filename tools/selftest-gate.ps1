<#
全量 mapedit 自测的 fail-closed 门禁（任务 12）

为什么需要它：tools\verify-fast.ps1 原来只按子进程退出码判定，从不检查自测输出内容。
只要日志里出现过一次 MAPEDIT-TEST PASS 就可能被当成通过，于是「日志被截断」「跑了
--allow-stale」「某些组没达到 MinChecks」「有 FAIL 但结论行仍是 PASS」这些情况都可能被
误判为验证成功。

本脚本的做法：真实跑一次全量自测（--print-contract），把输出当作**证据**逐条核对，
任一条不满足都返回 1（fail-closed）。核对项：

  1) 自测进程退出码必须为 0；
  2) 日志必须存在、非空，且行数足以容纳「组数 × 2 条契约行 + 结论行」；
  3) 恰好一条 MAPEDIT-TEST PASS，且它是**最后一条** MAPEDIT-TEST 行；出现任何
     MAPEDIT-TEST FAIL 即失败（不能只看「日志里出现 PASS」）；
  4) --list-groups 声明的每个组都必须有且仅有一条 CONTRACT group=<id> checks=<n> min=<m>
     与一条 CONTRACT-ACTUAL <id>=<n>；多出未声明的组、重复行、字段无法解析都算失败；
  5) 每组 checks >= min，且 checks 必须等于同名 CONTRACT-ACTUAL 的数字（两处证据自洽）；
  6) ^PASS 行数必须等于各组 checks 之和；^FAIL 行数必须为 0；
  7) STALE-OVERRIDE 与 GUARD problem 必须出现 0 次；全量日志里必须出现 GUARD ok
     （证明运行前的程序集身份门卫真的执行过）；
  8) 日志里不得出现 [filter] 行（全量跑不该带筛选器）。

总量不写死为 955：完整性由「组契约自洽」判断，新增/删除正常断言只要同步更新
MapeditSelfTest.Groups 的 MinChecks 就会自动适配。-MinTotal 是可选的兜底（默认 0 关闭），
更新规则：只在确认要守住某个已达成总量时才启用，且「只增不减」——新增断言后同步上调。

用法：
  pwsh -File tools\selftest-gate.ps1
  pwsh -File tools\selftest-gate.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
  pwsh -File tools\selftest-gate.ps1 -MinTotal 955
  # 只解析既有证据（回归测试用；生产路径必须真实跑一次）：
  pwsh -File tools\selftest-gate.ps1 -ReplayLog <full.log> -ReplayGroups <groups.log> -ReplayExit 0

退出码：0 证据完整且通过；1 证据缺失/不完整/有失败；2 环境不满足（缺 exe 或 data.win）。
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

# ---------- 取得证据 ----------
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

# ---------- 1) 退出码 ----------
if ($exitCode -ne 0) { $problems.Add('自测退出码 ' + $exitCode + '（要求 0）') }

# ---------- 2) 权威组清单 ----------
$groupIds = @()
foreach ($l in $groupLines) {
    if ($l -match '^\s{2}([a-z0-9][a-z0-9-]*)\s{2,}\S') {
        if ($Matches[1] -ne 'all') { $groupIds += $Matches[1] }
    }
}
$groupIds = @($groupIds | Select-Object -Unique)
if ($groupIds.Count -eq 0) { $problems.Add('--list-groups 没有解析出任何测试组（输出格式变化、命令失败或文件不是组清单）') }

# ---------- 日志基本完整性 ----------
if ($groupIds.Count -gt 0 -and $lines.Count -lt ($groupIds.Count * 2 + 1)) {
    $problems.Add('日志只有 ' + $lines.Count + ' 行，少于「' + $groupIds.Count + ' 组 × 2 条契约行 + 结论行」，疑为截断')
}

# ---------- 3) 最终结论行 ----------
$concl = @($lines | Where-Object { $_ -match '^MAPEDIT-TEST ' })
$lastConcl = ''
if ($concl.Count -gt 0) { $lastConcl = [string]$concl[$concl.Count - 1] }
$passConcl = @($concl | Where-Object { $_ -eq 'MAPEDIT-TEST PASS' })
$failConcl = @($concl | Where-Object { $_ -match '^MAPEDIT-TEST FAIL' })
if ($failConcl.Count -gt 0) { $problems.Add('日志里有 ' + $failConcl.Count + ' 条 MAPEDIT-TEST FAIL（第一条: ' + $failConcl[0] + '）') }
if ($passConcl.Count -ne 1) { $problems.Add('MAPEDIT-TEST PASS 出现 ' + $passConcl.Count + ' 次（必须恰好 1 次）') }
if ($lastConcl -ne 'MAPEDIT-TEST PASS') { $problems.Add('最后一条 MAPEDIT-TEST 行不是 PASS: ' + $lastConcl + '（结论缺失、被截断或后面还有其它结论）') }

# ---------- 4) 契约行解析 ----------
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

# ---------- 5) 组覆盖 + 每组合规 ----------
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

# ---------- 6) 断言统计自洽 ----------
$passLines = @($lines | Where-Object { $_ -match '^PASS ' })
$failLines = @($lines | Where-Object { $_ -match '^FAIL ' })
if ($failLines.Count -gt 0) { $problems.Add('日志里有 ' + $failLines.Count + ' 条 FAIL 断言（第一条: ' + $failLines[0] + '）') }
if ($passLines.Count -ne $sumChecks) {
    $problems.Add('PASS 行数 ' + $passLines.Count + ' 与各组 checks 之和 ' + $sumChecks + ' 不一致（证据不自洽）')
}

# ---------- 7) 放行标记与门卫 ----------
$staleCount = @($lines | Where-Object { $_ -match 'STALE-OVERRIDE' }).Count
if ($staleCount -gt 0) { $problems.Add('日志里出现 STALE-OVERRIDE ' + $staleCount + ' 次（--allow-stale 的强制执行结果不能当作通过证据）') }
$guardProblem = @($lines | Where-Object { $_ -match '^GUARD problem' }).Count
if ($guardProblem -gt 0) { $problems.Add('日志里出现 GUARD problem ' + $guardProblem + ' 次（身份门卫拒绝了这次运行）') }
$guardOk = @($lines | Where-Object { $_ -match '^GUARD ok' }).Count
if ($guardOk -lt 1) { $problems.Add('日志里没有 GUARD ok：无法证明运行前执行过程序集身份校验') }

# ---------- 8) 必须是全量 ----------
$filterRows = @($lines | Where-Object { $_ -match '^\s*\[filter\]' }).Count
if ($filterRows -gt 0) { $problems.Add('日志里出现 [filter] 行：这不是全量运行') }

# ---------- 可选总量兜底 ----------
if ($MinTotal -gt 0 -and $sumChecks -lt $MinTotal) {
    $problems.Add('断言总数 ' + $sumChecks + ' 低于 -MinTotal ' + $MinTotal)
}

# ---------- 报告 ----------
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
