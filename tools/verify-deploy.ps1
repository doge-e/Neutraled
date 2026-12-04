#requires -Version 5.1
<#
  One entry point for the isolated deploy verification suites (task 43).

  Runs the five end-to-end suites that exercise the Builder against a throw-away
  game root under -Work (never the real install):

    deploy-iso          install / idempotence / failure / restore  (task 30)
    session-recovery    deploy session + interruption recovery     (task 34)
    mod-coexist         multi-mod enable / order / remove          (task 35)
    sprite-determinism  sprite import determinism                  (task 41)
    coexist-merge       whole -> layer conversion + 3-way merge    (task 42)

  Each suite keeps its own checks, exit code and log; this script only runs them,
  shows one line per suite, and fails if any suite failed. Every suite is run in
  its own subdirectory of -Work so a failure in one cannot disturb another.

  Usage:
    powershell -ExecutionPolicy Bypass -File tools\verify-deploy.ps1
    powershell -ExecutionPolicy Bypass -File tools\verify-deploy.ps1 -Only deploy-iso,coexist-merge
    powershell -ExecutionPolicy Bypass -File tools\verify-deploy.ps1 -Keep -StopOnFail

  -Exe / -SourceGame are forwarded to every suite; leave them empty to use each
  suite's own default (the repo's Release build and the install that contains it).
#>
param(
    [string]$Exe = '',
    [string]$SourceGame = '',
    [string]$Work = '',
    [string[]]$Only = @(),
    [switch]$Keep,
    [switch]$StopOnFail
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
$nl = [string][char]10

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Exe)) { $Exe = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.exe' }
if ([string]::IsNullOrWhiteSpace($Work)) { $Work = Join-Path $env:TEMP ('ntl-verify-deploy-' + $stamp) }
if (-not (Test-Path -LiteralPath $Exe)) {
    Write-Host ('[ERROR] ntl-gui.exe not found: ' + $Exe + '  (build first: scripts\build-mapedit.ps1)') -ForegroundColor Red
    exit 2
}
New-Item -ItemType Directory -Force -Path $Work | Out-Null

# Id = folder/log name and -Only token; Tag = the PASS/FAIL line the suite prints.
$suites = @(
    @{ Id = 'deploy-iso';         Script = 'deploy-isolation-test.ps1';   Tag = 'DEPLOY-ISO';     Name = 'install / idempotence / failure / restore' },
    @{ Id = 'session-recovery';   Script = 'session-recovery-test.ps1';   Tag = 'SESSION-RECOVERY'; Name = 'deploy session + interruption recovery' },
    @{ Id = 'mod-coexist';        Script = 'mod-coexist-test.ps1';        Tag = 'MOD-COEXIST';    Name = 'multi-mod enable / order / remove' },
    @{ Id = 'sprite-determinism'; Script = 'sprite-determinism-test.ps1'; Tag = 'SPRITE-DET';     Name = 'sprite import determinism' },
    @{ Id = 'coexist-merge';      Script = 'coexist-merge-test.ps1';      Tag = 'COEXIST-MERGE';  Name = 'whole -> layer conversion + 3-way merge' }
)

if ($Only.Count -gt 0) {
    $known = @($suites | ForEach-Object { $_.Id })
    foreach ($o in $Only) {
        if ($known -notcontains $o) {
            Write-Host ('[ERROR] unknown suite: ' + $o + '  (known: ' + ($known -join ', ') + ')') -ForegroundColor Red
            exit 2
        }
    }
    $suites = @($suites | Where-Object { $Only -contains $_.Id })
}

Write-Host ('=== Neutraled deploy verification ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ===')
Write-Host ('  exe:    ' + $Exe)
Write-Host ('  work:   ' + $Work)
Write-Host ('  suites: ' + (($suites | ForEach-Object { $_.Id }) -join ', '))
Write-Host ''

$results = New-Object System.Collections.ArrayList
$totalChecks = 0
$failedSuites = 0

foreach ($s in $suites) {
    $path = Join-Path $PSScriptRoot $s.Script
    $log = Join-Path $Work ($s.Id + '.log')
    $row = [pscustomobject]@{
        Id = $s.Id; Tag = $s.Tag; Ok = $false; Checks = 0; Exit = -1; Seconds = 0.0; Log = $log; Note = ''
    }

    if (-not (Test-Path -LiteralPath $path)) {
        $row.Note = 'suite script missing'
        Write-Host ('--- ' + $s.Id + ': MISSING ' + $s.Script) -ForegroundColor Red
        [void]$results.Add($row)
        $failedSuites++
        if ($StopOnFail) { break } else { continue }
    }

    Write-Host ('--- ' + $s.Id + '  (' + $s.Name + ')') -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $text = & $path -Exe $Exe -SourceGame $SourceGame -Work (Join-Path $Work $s.Id) -Keep:$Keep *>&1 | Out-String
    $code = $LASTEXITCODE
    $sw.Stop()
    # Write the raw suite output verbatim so a failure can be read without re-running it.
    [System.IO.File]::WriteAllText($log, $text, (New-Object System.Text.UTF8Encoding($false)))

    $row.Exit = $code
    $row.Seconds = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
    $m = [regex]::Match($text, [regex]::Escape($s.Tag) + ' PASS \((\d+) checks?\)')
    if ($m.Success) { $row.Checks = [int]$m.Groups[1].Value }
    $row.Ok = ($code -eq 0) -and ($m.Success)

    if ($row.Ok) {
        $totalChecks += $row.Checks
        Write-Host ('    -> ' + $s.Tag + ' PASS (' + $row.Checks + ' checks, ' + $row.Seconds + ' s)') -ForegroundColor Green
    } else {
        $failedSuites++
        $tagLine = ($text -split $nl) | Where-Object { $_ -like ($s.Tag + ' FAIL*') } | Select-Object -Last 1
        if (-not $tagLine) { $tagLine = ($text -split $nl) | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -Last 1 }
        Write-Host ('    -> FAIL (exit ' + $code + ', ' + $row.Seconds + ' s) ' + $tagLine) -ForegroundColor Red
        # Show the assertion failures and the tail, which is where the suite explains itself.
        $detail = ($text -split $nl) | Where-Object { $_ -match 'FAILED:|FAIL |\[ERROR\]|Exception|not found' } | Select-Object -Last 12
        foreach ($d in $detail) { Write-Host ('       ' + $d.TrimEnd()) -ForegroundColor DarkYellow }
        Write-Host ('       log: ' + $log)
    }
    [void]$results.Add($row)
    if (-not $row.Ok -and $StopOnFail) { break }
}

Write-Host ''
Write-Host '===== verify-deploy summary ====='
foreach ($r in $results) {
    $state = if ($r.Ok) { 'PASS' } else { 'FAIL' }
    $line = '  {0,-19} {1}  {2,4} checks  {3,6} s  {4}' -f $r.Id, $state, $r.Checks, $r.Seconds, $r.Note
    if ($r.Ok) { Write-Host $line } else { Write-Host ($line + '  (exit ' + $r.Exit + ', log: ' + $r.Log + ')') -ForegroundColor Red }
}
$ran = $results.Count
$passed = @($results | Where-Object { $_.Ok }).Count

if ($Keep) { Write-Host ('  logs kept: ' + $Work) }
else {
    try { if (Test-Path -LiteralPath $Work) { Remove-Item -LiteralPath $Work -Recurse -Force } } catch { Write-Host ('  (could not remove ' + $Work + ': ' + $_.Exception.Message + ')') }
}

if ($failedSuites -eq 0 -and $ran -gt 0) {
    Write-Host ('VERIFY-DEPLOY PASS (' + $passed + '/' + $ran + ' suites, ' + $totalChecks + ' checks)') -ForegroundColor Green
    exit 0
}
Write-Host ('VERIFY-DEPLOY FAIL (' + ($ran - $passed) + '/' + $ran + ' suites failed, ' + $passed + ' passed)') -ForegroundColor Red
exit 1
