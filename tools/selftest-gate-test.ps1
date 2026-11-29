<#
Isolated regression for the self-test evidence gate (tools\selftest-gate.ps1).

Verification goals (the gate itself must not "look like it passed"):
  · run the full self-test once on the real repository: the gate must exit 0 and print SELFTEST-GATE PASS,
    and the protection boundary (saves / dr.ini / Mods / mods.off / index / bin / release) must be completely unchanged before and after
  · replay scenarios derived from the baseline log: non-zero exit code, STALE-OVERRIDE, missing final PASS, truncation,
    missing group, insufficient MinChecks, a FAIL line present, duplicate CONTRACT, declared group missing, log missing/empty/unparsable
    → the gate must exit 1 and give the corresponding diagnostic (both the exit code and the diagnostic text are checked)
  · no false positives: LF line endings, Windows path separators, legitimate extra diagnostic lines (note/SOURCE/MTIME/FIXTURE) → exit 0
  · -MinTotal takes effect
  · verify-fast wiring: child script exits 0 but the conclusion line is insufficient (missing SELFTEST-GATE PASS / identity 8/9) → the whole run must fail

All temp artifacts live in %TEMP%\ntl-selftest-gate-test-*; nothing is written to the repository, no saves are touched, the game is not launched.
Usage: pwsh -File tools\selftest-gate-test.ps1 [-DotnetRoot <dir>] [-Keep]
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
param(
    [string]$DotnetRoot = "",
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$gate = Join-Path $toolsDir 'selftest-gate.ps1'
$work = Join-Path $env:TEMP ('ntl-selftest-gate-test-' + $PID)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
$crlf = [string][char]13 + [string][char]10
$lf = [string][char]10

if (-not (Test-Path -LiteralPath $gate)) { Write-Host ('missing ' + $gate) -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $work)) { New-Item -ItemType Directory -Force -Path $work | Out-Null }

$script:pass = 0
$script:total = 0
function Check([bool]$ok, [string]$label, [string]$detail = "") {
    $script:total++
    if ($ok) { $script:pass++; Write-Host ('[PASS] ' + $label); return }
    $tag = if ($detail) { '  ' + $detail } else { '' }
    Write-Host ('[FAIL] ' + $label + $tag) -ForegroundColor Red
}

function Invoke-Gate([string[]]$gateArgs) {
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $gate) + $gateArgs
    $out = & powershell.exe @a 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
    return [pscustomobject]@{ Exit = $code; Text = ($out -join $lf) }
}

function Write-Text([string]$path, [string]$text) {
    [System.IO.File]::WriteAllText($path, $text, $utf8Bom)
}

# ---------- Protection boundary snapshot ----------
function Get-BoundarySnapshot {
    $rows = @()
    $saveDir = Join-Path $env:LOCALAPPDATA 'DELTARUNE'
    foreach ($f in @(Get-ChildItem -LiteralPath $saveDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'file*' -or $_.Name -like '*.ini' } | Sort-Object Name)) {
        $rows += ('save:' + $f.Name + ':' + $f.Length + ':' + $f.LastWriteTimeUtc.Ticks)
    }
    $binExe = Join-Path $repo 'bin\ntl-gui.exe'
    if (Test-Path -LiteralPath $binExe) {
        $i = Get-Item -LiteralPath $binExe
        $rows += ('bin:' + $i.Length + ':' + $i.LastWriteTimeUtc.Ticks)
    } else { $rows += 'bin:absent' }
    $ents = Join-Path $repo 'index\entities.json'
    if (Test-Path -LiteralPath $ents) {
        $i = Get-Item -LiteralPath $ents
        $rows += ('index:' + $i.Length + ':' + $i.LastWriteTimeUtc.Ticks)
    } else { $rows += 'index:absent' }
    foreach ($d in @((Join-Path $repo 'Mods'), (Join-Path $repo 'mods.off'))) {
        if (Test-Path -LiteralPath $d) {
            $top = @(Get-ChildItem -LiteralPath $d -ErrorAction SilentlyContinue | Sort-Object Name)
            $rows += ('dir:' + $d + ':' + $top.Count + ':' + (($top | ForEach-Object { $_.Name + ':' + $_.Length }) -join ','))
        } else { $rows += ('dir:' + $d + ':absent') }
    }
    $rel = Join-Path $repo 'release'
    if (Test-Path -LiteralPath $rel) {
        $top = @(Get-ChildItem -LiteralPath $rel -ErrorAction SilentlyContinue | Sort-Object Name)
        $rows += ('release:' + $top.Count + ':' + (($top | ForEach-Object { $_.Name + ':' + $_.LastWriteTimeUtc.Ticks }) -join ','))
    } else { $rows += 'release:absent' }
    return ($rows -join $lf)
}

Write-Host ('===== selftest evidence gate regression (work dir ' + $work + ') =====')
$dotnetArgForGate = @()
if ($DotnetRoot) { $dotnetArgForGate = @('-DotnetRoot', $DotnetRoot) }

# ---------- A. Real evidence run (the single full self-test run) ----------
Write-Host ''
Write-Host '--- A. real full run: gate must PASS, protection boundary unchanged ---'
$evDir = Join-Path $work 'evidence'
$snapBefore = Get-BoundarySnapshot
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$real = Invoke-Gate (@('-LogDir', $evDir) + $dotnetArgForGate)
$sw.Stop()
$snapAfter = Get-BoundarySnapshot
Write-Host ('  real full run took ' + [math]::Round($sw.Elapsed.TotalSeconds, 1) + ' s, exit=' + $real.Exit)

Check ($real.Exit -eq 0) 'A1 real full run: gate exit=0' ('exit=' + $real.Exit)
Check ($real.Text -match '(?m)^SELFTEST-GATE PASS\r?$') 'A2 real full run: prints SELFTEST-GATE PASS'
$mSum = [regex]::Match($real.Text, '(?m)^SELFTEST-GATE groups=(\d+) checks=(\d+) \(sum of group minimums (\d+)\) PASS lines=(\d+) FAIL lines=(\d+)')
Check $mSum.Success 'A3 real full run: summary line parses (groups/checks/minimums/PASS/FAIL)'
if ($mSum.Success) {
    $nGroup = [int]$mSum.Groups[1].Value
    $nCheck = [int]$mSum.Groups[2].Value
    $nMin = [int]$mSum.Groups[3].Value
    $nPass = [int]$mSum.Groups[4].Value
    $nFail = [int]$mSum.Groups[5].Value
    Check ($nGroup -ge 21) 'A4 group count >= 21 (completeness judged by declared groups, not hard-coded)' ('groups=' + $nGroup)
    Check ($nCheck -ge $nMin -and $nMin -gt 0) 'A5 total checks >= sum of per-group contract minimums' ('checks=' + $nCheck + ' minimums=' + $nMin)
    Check ($nPass -eq $nCheck) 'A6 PASS line count == total checks (evidence consistent)' ('PASS lines=' + $nPass)
    Check ($nFail -eq 0) 'A7 FAIL line count == 0' ('FAIL lines=' + $nFail)
}
Check (-not ($real.Text -match '(?m)^SELFTEST-GATE FAIL')) 'A8 real full run: no SELFTEST-GATE FAIL line'
Check (-not ($real.Text -match '(?m)^\s*STALE-OVERRIDE')) 'A9 real full run: no STALE-OVERRIDE'
Check ($snapBefore -eq $snapAfter) 'A10 protection boundary (saves/dr.ini/bin/index/Mods/mods.off/release) unchanged' 'snapshot mismatch'

$fullLog = Join-Path $evDir 'full.log'
$groupsLog = Join-Path $evDir 'groups.log'
Check ((Test-Path -LiteralPath $fullLog) -and (Test-Path -LiteralPath $groupsLog)) 'A11 evidence logs written (full.log + groups.log)'
if (-not ((Test-Path -LiteralPath $fullLog) -and (Test-Path -LiteralPath $groupsLog))) {
    Write-Host ('  evidence logs missing, replay scenarios cannot run: ' + $evDir) -ForegroundColor Red
    Write-Host ('SELFTEST-GATE-TEST: ' + $script:pass + '/' + $script:total + ' PASS')
    exit 1
}
$fullText = [System.IO.File]::ReadAllText($fullLog)
$groupsText = [System.IO.File]::ReadAllText($groupsLog)
$fullLines = [System.IO.File]::ReadAllLines($fullLog)

# ---------- B. Replay failure scenarios (derived from the baseline) ----------
Write-Host ''
Write-Host '--- B. replay scenarios: gate must fail closed ---'

$script:replayLog = $fullLog
$script:replayExit = '0'

function Try-Replay([string]$label, [switch]$expectFail) {
    $args = @('-ReplayLog', $script:replayLog, '-ReplayGroups', $groupsLog, '-ReplayExit', $script:replayExit)
    $r = Invoke-Gate $args
    if ($expectFail) {
        $why = ''
        if ($r.Text -match '(?m)^SELFTEST-GATE FAIL \((\d+) evidence problems\)') { $why = 'problems=' + $Matches[1] }
        Check (($r.Exit -eq 1) -and ($r.Text -match '(?m)^SELFTEST-GATE FAIL')) $label ('exit=' + $r.Exit + ' ' + $why)
    } else {
        Check (($r.Exit -eq 0) -and ($r.Text -match '(?m)^SELFTEST-GATE PASS\r?$')) $label ('exit=' + $r.Exit)
    }
}

Try-Replay 'B1 baseline replay: exit=0 and PASS'

$script:replayExit = '1'
Try-Replay 'B2 selftest exit=1 -> gate exit=1' -expectFail
$script:replayExit = '3'
Try-Replay 'B3 selftest exit=3 (identity rejected) -> gate exit=1' -expectFail
$script:replayExit = '0'

$p = Join-Path $work 'b4-stale.log'
Write-Text $p ($fullText.Replace('MAPEDIT-TEST PASS', ('STALE-OVERRIDE forced with --allow-stale: this result cannot be used as passing evidence.' + $crlf + 'MAPEDIT-TEST PASS')))
$script:replayLog = $p
Try-Replay 'B4 STALE-OVERRIDE present -> gate exit=1' -expectFail
$r4 = Invoke-Gate @('-ReplayLog', $p, '-ReplayGroups', $groupsLog, '-ReplayExit', '0')
Check ($r4.Text -match 'STALE-OVERRIDE') 'B4b diagnostic names STALE-OVERRIDE'

$p = Join-Path $work 'b5-trunc.log'
$keepLines = @($fullLines[0..($fullLines.Count - 4)])
Write-Text $p ($keepLines -join $crlf)
$script:replayLog = $p
Try-Replay 'B5 last 3 lines truncated (final PASS missing) -> gate exit=1' -expectFail

$p = Join-Path $work 'b6-missing-group.log'
Write-Text $p ($fullText -replace '(?m)^CONTRACT group=codews .*\r?\n', '')
$script:replayLog = $p
Try-Replay 'B6 remove the codews CONTRACT line -> gate exit=1' -expectFail
$r6 = Invoke-Gate @('-ReplayLog', $p, '-ReplayGroups', $groupsLog, '-ReplayExit', '0')
Check ($r6.Text -match 'codews') 'B6b diagnostic names the missing group codews'

$p = Join-Path $work 'b7-min-violation.log'
Write-Text $p ($fullText.Replace('CONTRACT group=ui-feedback checks=96 min=76', 'CONTRACT group=ui-feedback checks=10 min=76'))
$script:replayLog = $p
Try-Replay 'B7 ui-feedback checks=10 < min=76 -> gate exit=1' -expectFail
$r7 = Invoke-Gate @('-ReplayLog', $p, '-ReplayGroups', $groupsLog, '-ReplayExit', '0')
Check ($r7.Text -match 'ui-feedback') 'B7b diagnostic names ui-feedback'

$p = Join-Path $work 'b8-fail-line.log'
$firstPass = ($fullLines | Where-Object { $_ -match '^PASS ' } | Select-Object -First 1)
$b8 = $fullText
if ($firstPass) { $b8 = $fullText.Replace($firstPass, ($firstPass -replace '^PASS ', 'FAIL ')) }
Write-Text $p $b8
Check ($b8 -ne $fullText) 'B8 precondition: a real PASS line was actually changed to FAIL'
$script:replayLog = $p
Try-Replay 'B8 FAIL line present but final PASS still there -> gate exit=1' -expectFail
$r8 = Invoke-Gate @('-ReplayLog', $p, '-ReplayGroups', $groupsLog, '-ReplayExit', '0')
Check ($r8.Text -match 'FAIL') 'B8b diagnostic names the FAIL line'

$p = Join-Path $work 'b9-dup-contract.log'
$dupLine = ($fullLines | Where-Object { $_ -match '^CONTRACT group=pipette ' } | Select-Object -First 1)
Write-Text $p ($fullText.Replace($dupLine, ($dupLine + $crlf + $dupLine)))
$script:replayLog = $p
Try-Replay 'B9 duplicate CONTRACT line -> gate exit=1' -expectFail

$p = Join-Path $work 'b10-groups.log'
Write-Text $p ($groupsText + $crlf + '  zzz-injected-group  injected declared group' + $crlf)
$script:replayLog = $fullLog
$r10 = Invoke-Gate @('-ReplayLog', $fullLog, '-ReplayGroups', $p, '-ReplayExit', '0')
Check (($r10.Exit -eq 1) -and ($r10.Text -match 'zzz-injected-group')) 'B10 declared group missing -> gate exit=1 and names the group' ('exit=' + $r10.Exit)

$script:replayLog = Join-Path $work 'b11-missing.log'
Try-Replay 'B11 log missing -> gate exit=1' -expectFail

$p = Join-Path $work 'b12-empty.log'
Write-Text $p ''
$script:replayLog = $p
Try-Replay 'B12 empty log -> gate exit=1' -expectFail

$p = Join-Path $work 'b13-garbage.log'
Write-Text $p ([string]([char]0) + [string]([char]1) + 'garbage not a self-test log' + $crlf + 'MAPEDIT-TEST PASS' + [string]([char]0))
$script:replayLog = $p
Try-Replay 'B13 unparsable log (garbage bytes + forged PASS) -> gate exit=1' -expectFail

$p = Join-Path $work 'b14-lf-diagnostics.log'
$lfText = $fullText.Replace($crlf, $lf)
$extra = @(
    '  note: this is a note line (allowed)',
    'SOURCE root=C:/tmp/harness files=96 hash=ABC',
    'MTIME detail=source is older (diagnostic only, not used in the verdict)',
    'FIXTURE C:/tmp/fixture'
) -join $lf
Write-Text $p ($lfText + $lf + $extra + $lf)
$script:replayLog = $p
Try-Replay 'B14 LF + / paths + legitimate extra diagnostic lines -> no false positive (exit=0)'

$script:replayLog = $fullLog
$r15 = Invoke-Gate @('-ReplayLog', $fullLog, '-ReplayGroups', $groupsLog, '-ReplayExit', '0', '-MinTotal', '9999')
Check ($r15.Exit -eq 1) 'B15 -MinTotal 9999 -> gate exit=1' ('exit=' + $r15.Exit)
$r16 = Invoke-Gate @('-ReplayLog', $fullLog, '-ReplayGroups', $groupsLog, '-ReplayExit', '0', '-MinTotal', '900')
Check ($r16.Exit -eq 0) 'B16 -MinTotal 900 (below the real run assertion count) -> gate exit=0' ('exit=' + $r16.Exit)

# ---------- C. verify-fast wiring (stub script, isolated) ----------
Write-Host ''
Write-Host '--- C. verify-fast wiring: an insufficient conclusion line must fail the whole run ---'
$stubRoot = Join-Path $work 'vfstub'
$stubTools = Join-Path $stubRoot 'tools'
if (-not (Test-Path -LiteralPath $stubTools)) { New-Item -ItemType Directory -Force -Path $stubTools | Out-Null }
Copy-Item -LiteralPath (Join-Path $toolsDir 'verify-fast.ps1') -Destination (Join-Path $stubTools 'verify-fast.ps1') -Force

function Set-Stubs([string]$gateBody, [string]$identityBody) {
    Write-Text (Join-Path $stubTools 'cache-asset-root-test.ps1') ("Write-Host 'stub cache-asset ok'" + $crlf + 'exit 0' + $crlf)
    Write-Text (Join-Path $stubTools 'cache-build-fp-test.ps1') ("Write-Host 'stub cache-build ok'" + $crlf + 'exit 0' + $crlf)
    Write-Text (Join-Path $stubTools 'selftest-identity-test.ps1') $identityBody
    Write-Text (Join-Path $stubTools 'selftest-gate.ps1') $gateBody
}

function Invoke-VerifyFast([string]$tag) {
    $logDir = Join-Path $work ('vflogs-' + $tag)
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $stubTools 'verify-fast.ps1'), '-LogDir', $logDir)
    $out = & powershell.exe @a 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
    return [pscustomobject]@{ Exit = $code; Text = ($out -join $lf); LogDir = $logDir }
}

$okIdentity = "Write-Host 'SELFTEST-CONTENT-IDENTITY: 9/9 PASS'" + $crlf + 'exit 0' + $crlf
$okGate = "Write-Host 'SELFTEST-GATE PASS'" + $crlf + 'exit 0' + $crlf

Set-Stubs $okGate $okIdentity
$r1 = Invoke-VerifyFast 'c1'
Check (($r1.Exit -eq 0) -and ($r1.Text -match '5/5 PASS')) 'C1 all-green stubs -> verify-fast 5/5 PASS' ('exit=' + $r1.Exit)

Set-Stubs ("Write-Host 'SELFTEST-GATE FAIL (1 evidence problems)'" + $crlf + 'exit 0' + $crlf) $okIdentity
$r3 = Invoke-VerifyFast 'c3'
Check (($r3.Exit -eq 1) -and ($r3.Text -match 'missing conclusion line')) 'C3 gate exit=0 but the conclusion line says FAIL -> verify-fast exit=1' ('exit=' + $r3.Exit)

Set-Stubs $okGate ("Write-Host 'SELFTEST-CONTENT-IDENTITY: 8/9 PASS'" + $crlf + 'exit 0' + $crlf)
$r4 = Invoke-VerifyFast 'c4'
Check (($r4.Exit -eq 1) -and ($r4.Text -match 'missing conclusion line')) 'C4 identity 8/9 PASS (passed != total) -> verify-fast exit=1' ('exit=' + $r4.Exit)

Set-Stubs ("Write-Host 'SELFTEST-GATE FAIL (1 evidence problems)'" + $crlf + 'exit 1' + $crlf) $okIdentity
$r5 = Invoke-VerifyFast 'c5'
Check (($r5.Exit -eq 1) -and ($r5.Text -match '\[FAIL\] selftest evidence gate')) 'C5 gate exit=1 -> verify-fast marks the item FAIL and the whole run exits 1' ('exit=' + $r5.Exit)

Set-Stubs $okGate $okIdentity
$r6 = Invoke-VerifyFast 'c6'
$identLog = Join-Path (Join-Path $work 'vflogs-c6') '04-selftest-identity.log'
$gateLog = Join-Path (Join-Path $work 'vflogs-c6') '05-selftest-gate.log'
Check ((Test-Path -LiteralPath $identLog) -and ([System.IO.File]::ReadAllText($identLog) -match 'SELFTEST-CONTENT-IDENTITY: 9/9 PASS')) 'C6 identity regression conclusion in its own file, still reviewable afterwards'
Check ((Test-Path -LiteralPath $gateLog) -and ([System.IO.File]::ReadAllText($gateLog) -match 'SELFTEST-GATE PASS')) 'C7 gate conclusion in its own file (not overwritten by later steps)'

# ---------- Wrap-up ----------
Write-Host ''
if ($Keep) { Write-Host ('temp dir kept: ' + $work) }
else {
    try { Remove-Item -LiteralPath $work -Recurse -Force } catch { Write-Host ('failed to clean temp dir: ' + $work) -ForegroundColor Yellow }
}
if ($script:pass -eq $script:total) {
    Write-Host ('SELFTEST-GATE-TEST: ' + $script:pass + '/' + $script:total + ' PASS') -ForegroundColor Green
    exit 0
}
Write-Host ('SELFTEST-GATE-TEST: ' + $script:pass + '/' + $script:total + ' PASS (' + ($script:total - $script:pass) + ' failed)') -ForegroundColor Red
exit 1
