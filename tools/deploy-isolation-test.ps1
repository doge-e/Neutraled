# Neutraled deploy isolation test (task 30)
# End-to-end deploy / idempotence / failure / restore checks against a TEMPORARY game root.
# The real game installation is only ever READ (the original data.win + api/fonts/lang are copied in);
# nothing under the real game root, saves, mods.off or the release directory is written.
#
# Checks:
#   1) first deploy succeeds and the post-deploy self-check passes
#   2) a second deploy is skipped (same input signature + same product fingerprint -> nothing rewritten)
#   3) a locked live data.win: deploy fails, live is untouched, and no .ntl-tmp leftover is left behind
#   4) the product was replaced by another tool: deploy notices (product fingerprint mismatch) and redoes it
#   5) both backup slots polluted: --restore-chapter refuses (exit 3) and leaves live untouched
#   6) --restore-chapter puts the original back, clears .sig / mods.json / scope.json
#   7) a chapter directory whose data.win is gone is still reported as "missing" by --deploy-state
#   8) a missing Neutraled\api fails with a clear message instead of a raw .NET stack trace
#   9) a self-check failure does not leave a deploy signature behind (task 35)
#  10) the same inputs produce byte-identical products (task 40)
#  11) while the game runs the deploy refuses with a clear message (task 45)
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\deploy-isolation-test.ps1
#   ... -Exe <ntl-gui.exe> -SourceGame <game root> -Work <temp dir> -Keep
# Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
param(
    [string]$Exe = '',
    [string]$SourceGame = '',
    [string]$Work = '',
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$N = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($Exe)) { $Exe = Join-Path $N 'gui\bin\Release\net9.0-windows\ntl-gui.exe' }
if ([string]::IsNullOrWhiteSpace($SourceGame)) { $SourceGame = Split-Path $N -Parent }
if ([string]::IsNullOrWhiteSpace($Work)) { $Work = Join-Path $env:TEMP ('ntl-deploy-iso-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
if (-not (Test-Path -LiteralPath $Exe)) { Write-Host ('[SKIP] ntl-gui.exe not found: ' + $Exe); exit 2 }

$srcNeutraled = Join-Path $SourceGame 'Neutraled'
$orig1 = Join-Path $srcNeutraled 'backup\chapter1_windows\data.win'
if (-not (Test-Path -LiteralPath $orig1)) { $orig1 = Join-Path $SourceGame 'backup\chapter1_windows\data.win' }
if (-not (Test-Path -LiteralPath $orig1)) { Write-Host '[SKIP] no vanilla chapter1 backup found (Neutraled\backup / backup)'; exit 2 }
$origRoot = Join-Path $srcNeutraled 'backup\data.win'
if (-not (Test-Path -LiteralPath $origRoot)) { $origRoot = Join-Path $SourceGame 'backup\data.win' }
if (-not (Test-Path -LiteralPath (Join-Path $srcNeutraled 'api'))) { Write-Host '[SKIP] Neutraled\api not found (run the GUI once / complete the install)'; exit 2 }
if (-not (Test-Path -LiteralPath (Join-Path $srcNeutraled 'baseline.json'))) { Write-Host '[SKIP] Neutraled\baseline.json not found (run --verify-backup once)'; exit 2 }
# Task 45: the deploy now refuses while DELTARUNE runs, which is correct but would make every later scenario fail.
if (@(Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue).Count -gt 0) { Write-Host '[SKIP] DELTARUNE is running; close the game before running this test'; exit 2 }

New-Item -ItemType Directory -Force -Path $Work | Out-Null
$game = Join-Path $Work 'game'
$live = Join-Path $game 'chapter1_windows\data.win'
$sig = Join-Path $game 'chapter1_windows\.ntl-deploy-chapter1.sig'
$bk1 = Join-Path $game 'backup\chapter1_windows\data.win'
$bk2 = Join-Path $game 'Neutraled\backup\chapter1_windows\data.win'
$apiDir = Join-Path $game 'Neutraled\api'
$origSha = (Get-FileHash -LiteralPath $orig1 -Algorithm SHA256).Hash
$origLen = (Get-Item -LiteralPath $orig1).Length
$nl = [string][char]10

$script:results = @()
function Check([string]$name, [bool]$pass, [string]$detail) {
    $script:results += [pscustomobject]@{ Name = $name; Pass = $pass; Detail = $detail }
    $tag = if ($pass) { 'PASS' } else { 'FAIL' }
    Write-Host ('  [' + $tag + '] ' + $name + '  ' + $detail)
}
function Sha([string]$p) { if (Test-Path -LiteralPath $p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash } else { '' } }
function Run-Gui([string[]]$a) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $txt = (& $Exe --game $game @a 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    [pscustomobject]@{ Exit = $code; Text = $txt }
}
function New-GameRoot {
    if (Test-Path -LiteralPath $game) { Remove-Item -LiteralPath $game -Recurse -Force }
    New-Item -ItemType Directory -Path $game -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $game 'chapter1_windows') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $game 'backup\chapter1_windows') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $game 'Neutraled\mods') -Force | Out-Null
    Copy-Item -LiteralPath $orig1 -Destination $live -Force
    Copy-Item -LiteralPath $orig1 -Destination $bk1 -Force
    if (Test-Path -LiteralPath $origRoot) { Copy-Item -LiteralPath $origRoot -Destination (Join-Path $game 'data.win') -Force }
    Copy-Item -LiteralPath (Join-Path $srcNeutraled 'api') -Destination $apiDir -Recurse -Force
    if (Test-Path -LiteralPath (Join-Path $srcNeutraled 'fonts')) { Copy-Item -LiteralPath (Join-Path $srcNeutraled 'fonts') -Destination (Join-Path $game 'Neutraled\fonts') -Recurse -Force }
    if (Test-Path -LiteralPath (Join-Path $srcNeutraled 'lang')) { Copy-Item -LiteralPath (Join-Path $srcNeutraled 'lang') -Destination (Join-Path $game 'Neutraled\lang') -Recurse -Force }
    Copy-Item -LiteralPath (Join-Path $srcNeutraled 'baseline.json') -Destination (Join-Path $game 'Neutraled\baseline.json') -Force
    $cfg = '{"lang":"zh","base_mod":"","cache_max_mb":4096}'
    [IO.File]::WriteAllText((Join-Path $game 'Neutraled\config.json'), $cfg, (New-Object System.Text.UTF8Encoding($false)))
}
function Restore-Backups-Pristine {
    foreach ($p in @($bk1, $bk2)) {
        if (Test-Path -LiteralPath $p) { Set-ItemProperty -LiteralPath $p -Name IsReadOnly -Value $false }
        Copy-Item -LiteralPath $orig1 -Destination $p -Force
        Set-ItemProperty -LiteralPath $p -Name IsReadOnly -Value $true
    }
}

Write-Host '===== deploy isolation test (temporary game root, the real install is read-only here) ====='
Write-Host ('  exe    : ' + $Exe)
Write-Host ('  source : ' + $SourceGame)
Write-Host ('  work   : ' + $Work)
Write-Host ('  vanilla chapter1: ' + $origLen + ' B sha=' + $origSha.Substring(0, 16))
if (-not $env:DOTNET_ROOT) {
    $cand = Join-Path $env:USERPROFILE '.dotnet'
    if (Test-Path -LiteralPath $cand) { $env:DOTNET_ROOT = $cand }
}

Write-Host ''
Write-Host '[setup] fresh temporary game root'
New-GameRoot
Check 'temp root is isolated' ($game.StartsWith($Work) -and -not $game.StartsWith($SourceGame)) $game

Write-Host ''
Write-Host '[1] first deploy'
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$liveSha1 = Sha $live
Check 'first deploy exits 0' ($r.Exit -eq 0) ('exit=' + $r.Exit)
Check 'product was written (not the original any more)' ($liveSha1 -ne '' -and $liveSha1 -ne $origSha) ('sha=' + $liveSha1.Substring(0, 16) + ' bytes=' + (Get-Item $live).Length)
Check 'post-deploy self-check passed' ($r.Text -like '*结果: 全部通过*') 'self-check line'
Check 'deploy signature written' (Test-Path -LiteralPath $sig) $sig
$productSha = $liveSha1

Write-Host ''
Write-Host '[2] second deploy must be skipped'
$mt1 = (Get-Item -LiteralPath $live).LastWriteTimeUtc.Ticks
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$mt2 = (Get-Item -LiteralPath $live).LastWriteTimeUtc.Ticks
Check 'second deploy exits 0' ($r.Exit -eq 0) ('exit=' + $r.Exit)
Check 'second deploy reports a skip' ($r.Text -like '*[跳过]*') 'skip line'
Check 'skipped deploy rewrote nothing' ((Sha $live) -eq $productSha -and $mt1 -eq $mt2) 'sha/mtime unchanged'

Write-Host ''
Write-Host '[3] locked live data.win (product replaced first, so deploy really has to write)'
Copy-Item -LiteralPath $orig1 -Destination $live -Force
$beforeLock = Sha $live
$fs = $null
try {
    $fs = [IO.File]::Open($live, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    $r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
}
finally { if ($fs) { $fs.Dispose() } }
$tmpLeft = @(Get-ChildItem -LiteralPath (Join-Path $game 'chapter1_windows') -Filter '*.ntl-tmp' -Force -ErrorAction SilentlyContinue)
Check 'locked deploy fails' ($r.Exit -ne 0) ('exit=' + $r.Exit)
Check 'locked deploy leaves live untouched' ((Sha $live) -eq $beforeLock) 'sha unchanged'
Check 'locked deploy leaves no .ntl-tmp leftover' ($tmpLeft.Count -eq 0) ('leftover=' + (($tmpLeft | ForEach-Object { $_.Name }) -join ','))

Write-Host ''
Write-Host '[4] product replaced externally (signature still present)'
Copy-Item -LiteralPath $orig1 -Destination $live -Force
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$liveSha4 = Sha $live
Check 'replaced product: deploy exits 0' ($r.Exit -eq 0) ('exit=' + $r.Exit)
Check 'replaced product is detected and redone' ($r.Text -like '*[重做]*') 'redo line'
Check 'replaced product is rewritten' ($liveSha4 -ne $origSha) ('sha=' + $liveSha4.Substring(0, 16))
$productSha = $liveSha4

Write-Host ''
Write-Host '[5] both backup slots polluted'
foreach ($p in @($bk1, $bk2)) {
    if (Test-Path -LiteralPath $p) {
        Set-ItemProperty -LiteralPath $p -Name IsReadOnly -Value $false
        $fs = [IO.File]::Open($p, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        $fs.WriteByte(0x00); $fs.Dispose()
    }
}
$r = Run-Gui @('--restore-chapter', 'chapter1')
Check 'polluted backups: restore refuses (exit 3)' ($r.Exit -eq 3) ('exit=' + $r.Exit)
Check 'polluted backups: refusal explains why' ($r.Text -like '*拒绝还原*') 'refusal line'
Check 'polluted backups: live untouched' ((Sha $live) -eq $productSha) 'sha unchanged'
Restore-Backups-Pristine

Write-Host ''
Write-Host '[6] restore the original'
$r = Run-Gui @('--restore-chapter', 'chapter1', '--dry-run')
Check 'restore dry-run exits 0' ($r.Exit -eq 0) ('exit=' + $r.Exit)
$r = Run-Gui @('--restore-chapter', 'chapter1')
Check 'restore exits 0' ($r.Exit -eq 0) ('exit=' + $r.Exit)
Check 'restore puts the vanilla data.win back' ((Sha $live) -eq $origSha) ('sha=' + (Sha $live).Substring(0, 16))
Check 'restore removes the deploy signature' (-not (Test-Path -LiteralPath $sig)) 'sig gone'
Check 'restore removes runtime manifests' (-not (Test-Path -LiteralPath (Join-Path $game 'Neutraled\mods.json')) -and -not (Test-Path -LiteralPath (Join-Path $game 'Neutraled\scope.json'))) 'mods.json/scope.json gone'

Write-Host ''
Write-Host '[7] chapter directory present, data.win gone (--deploy-state with no --chapter means all slots)'
Move-Item -LiteralPath $live -Destination ($live + '.moved') -Force
$r = Run-Gui @('--deploy-state', '--json')
Move-Item -LiteralPath ($live + '.moved') -Destination $live -Force
$jsonLine = ($r.Text -split $nl) | Where-Object { $_.TrimStart().StartsWith('{') } | Select-Object -Last 1
$slot = $null
if ($jsonLine) { try { $slot = (ConvertFrom-Json $jsonLine).slots | Where-Object { $_.slot -eq 'chapter1' } } catch { $slot = $null } }
Check 'missing chapter1 is listed by --deploy-state all' ($null -ne $slot) ('listed=' + ($null -ne $slot))
Check 'missing chapter1 is reported as missing' ($null -ne $slot -and $slot.state -eq 'missing') ('state=' + $(if ($slot) { $slot.state } else { '(none)' }))

Write-Host ''
Write-Host '[8] Neutraled\api missing'
Rename-Item -LiteralPath $apiDir -NewName 'api.off'
try {
    $r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
}
finally { Rename-Item -LiteralPath (Join-Path $game 'Neutraled\api.off') -NewName 'api' }
Check 'missing api: deploy fails' ($r.Exit -ne 0) ('exit=' + $r.Exit)
Check 'missing api: clear message, no stack trace' (($r.Text -like '*找不到 API 目录*') -and ($r.Text -notlike '*   at Neutraled.Builder*')) 'friendly error'
Check 'missing api: live untouched' ((Sha $live) -eq $origSha) 'sha unchanged'

Write-Host ''
Write-Host '[9] self-check failure must not leave a signature behind'
$fontsDir = Join-Path $game 'Neutraled\fonts'
Rename-Item -LiteralPath $fontsDir -NewName 'fonts.off'
try {
    $r1 = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
    $sigAfterFail = Test-Path -LiteralPath $sig
    $r2 = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
}
finally { Rename-Item -LiteralPath (Join-Path $game 'Neutraled\fonts.off') -NewName 'fonts' }
Check 'self-check failure: deploy reports failure' ($r1.Exit -ne 0) ('exit=' + $r1.Exit)
Check 'self-check failure: the reason is stated' ($r1.Text.Contains('部署后自检未通过')) 'message'
Check 'self-check failure: no signature is left behind' (-not $sigAfterFail) ('sig=' + $sigAfterFail)
Check 'self-check failure: the next run redeploys instead of skipping' (($r2.Exit -ne 0) -and (-not $r2.Text.Contains('[跳过] chapter1'))) ('exit=' + $r2.Exit)

Write-Host ''
Write-Host '[10] the deploy product is reproducible (task 40)'
# Two runs of the same inputs used to differ: generated texture names carried a Guid, and the
# PNG encoder stamped tIME / date:create into the bytes. Both are fixed, so this must now be stable.
if (Test-Path -LiteralPath $live) { Set-ItemProperty -LiteralPath $live -Name IsReadOnly -Value $false }
Copy-Item -LiteralPath $orig1 -Destination $live -Force
$rA = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$shaA = Sha $live
Remove-Item -LiteralPath $sig -Force -ErrorAction SilentlyContinue
$rB = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$shaB = Sha $live
Check 'reproducible product: both runs exit 0' (($rA.Exit -eq 0) -and ($rB.Exit -eq 0)) ('exit=' + $rA.Exit + '/' + $rB.Exit)
Check 'reproducible product: the same inputs produce the same bytes' (($shaA -ne '') -and ($shaA -eq $shaB)) ('sha=' + $shaA.Substring(0, 16) + ' vs ' + $shaB.Substring(0, 16))
$rC = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check 'reproducible product: an unchanged deploy is then skipped' (($rC.Exit -eq 0) -and $rC.Text.Contains('[跳过] chapter1')) 'skip after a reproducible write'

Write-Host ''
Write-Host '[11] the game is running: deploy refuses with a clear message (task 45)'
# The injector used to retry the write eight times and then report "Access to the path is denied" from deep inside the
# write, which reads like a permissions problem. A fake DELTARUNE process (cmd.exe copied under that name) makes the
# check fire without ever starting the real game.
if (Test-Path -LiteralPath $live) { Set-ItemProperty -LiteralPath $live -Name IsReadOnly -Value $false }
Copy-Item -LiteralPath $orig1 -Destination $live -Force
Remove-Item -LiteralPath $sig -Force -ErrorAction SilentlyContinue
$fakeDir = Join-Path $Work 'fake'
New-Item -ItemType Directory -Force -Path $fakeDir | Out-Null
Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\cmd.exe') -Destination (Join-Path $fakeDir 'DELTARUNE.exe') -Force
$fake = Start-Process -FilePath (Join-Path $fakeDir 'DELTARUNE.exe') -ArgumentList @('/c', 'ping -n 120 127.0.0.1 > nul') -PassThru -WindowStyle Hidden
$rRun = $null
try {
    Start-Sleep -Milliseconds 800
    $rRun = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
}
finally { Stop-Process -Id $fake.Id -Force -ErrorAction SilentlyContinue }
Check 'game running: deploy fails' ($rRun.Exit -ne 0) ('exit=' + $rRun.Exit)
Check 'game running: the message tells the user to quit the game' ($rRun.Text.Contains('游戏正在运行')) 'message'
Check 'game running: it does not surface a raw access-denied error' (-not $rRun.Text.Contains('Access to the path')) 'no access-denied leak'
Check 'game running: live is untouched' ((Sha $live) -eq $origSha) 'sha unchanged'
Check 'game running: no .ntl-tmp and no signature left behind' ((-not (Test-Path -LiteralPath ($live + '.ntl-tmp'))) -and (-not (Test-Path -LiteralPath $sig))) 'clean'
$rAfter = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check 'game closed: the deploy then succeeds' (($rAfter.Exit -eq 0) -and ((Sha $live) -ne $origSha)) ('exit=' + $rAfter.Exit)

$fail = @($script:results | Where-Object { -not $_.Pass })
Write-Host ''
Write-Host ('===== ' + $script:results.Count + ' checks, ' + $fail.Count + ' failed =====')
if ($fail.Count -gt 0) {
    foreach ($f in $fail) { Write-Host ('  FAILED: ' + $f.Name + '  ' + $f.Detail) -ForegroundColor Red }
    Write-Host ('DEPLOY-ISO FAIL (' + $fail.Count + '/' + $script:results.Count + ')')
    exit 1
}
if (-not $Keep) {
    try { Remove-Item -LiteralPath $Work -Recurse -Force } catch { }
    Write-Host '  (temporary root removed; use -Keep to inspect it)'
}
else { Write-Host ('  temporary root kept: ' + $Work) }
Write-Host ('DEPLOY-ISO PASS (' + $script:results.Count + ' checks)')
exit 0