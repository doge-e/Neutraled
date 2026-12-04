<#
Non-destructive fast verification entry point (cache fingerprint regression + script syntax + self-test evidence gate)

This entry point **deliberately does not** do the following (to avoid damaging the dev environment and user data):
  · no deploy (does not call ntl-gui.exe --deploy)
  · no game launch (no Start-Process steam://rungameid/...)
  · does not overwrite bin\ntl-gui.exe, does not replace the live release directory, does not tag, does not push
  · does not modify saves / dr.ini / mods / mods.off / index
  · does not modify repository build artifacts (the two cache tests run on a copied layout in %TEMP%; the self-test only reads data.win)

Checks included:
  1) tools\*.ps1 syntax check (Parser::ParseFile, reported file by file)
  2) tools\cache-asset-root-test.ps1   release/install layout api fingerprint regression (T1–T5)
  3) tools\cache-build-fp-test.ps1     dev layout build fingerprint regression (S1/S2/S2b/S3)
  4) tools\selftest-identity-test.ps1  mapedit self-test assembly identity regression (must refuse to run after a stale dll / source update, and must not print a false PASS)
  5) tools\selftest-gate.ps1           mapedit full self-test evidence gate (fail-closed: exit code + 21-group contract minimums + zero assertion failures + no STALE-OVERRIDE + identity GUARD ok)
  With -IncludePackage, additionally runs:
  6) tools\package-swap-rollback-test.ps1  rollback protection for the release directory swap (all output in %TEMP%; really runs package.ps1 once, slow)

Gate semantics (fail-closed):
  · each child script's output goes to its own log ($LogDir\NN-*.log), never overwriting each other, so the identity regression verdict is not overwritten by later steps
  · besides the exit code it also asserts on conclusion lines: the identity regression must print SELFTEST-CONTENT-IDENTITY: N/N PASS,
    the evidence gate must print SELFTEST-GATE PASS; a missing/insufficient conclusion line fails that item
  · a child exit code of 0 with an unsatisfied conclusion line still fails (the exit code alone is not trusted)
  · the gate script itself has been cross-checked: group count / per-group MinChecks / total assertions / zero FAIL / no forced run with --allow-stale

For deployment verification use tools\verify-deploy.ps1 (isolated: it builds a throw-away game root under %TEMP%
and runs the five end-to-end deploy suites there, so no real install is touched). tools\verify-all.ps1 is the separate
destructive smoke that deploys the real install and plays through the chapters; that stays out of scope here.

Usage:
  pwsh -File tools\verify-fast.ps1
  pwsh -File tools\verify-fast.ps1 -IncludePackage
  pwsh -File tools\verify-fast.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
  pwsh -File tools\verify-fast.ps1 -LogDir 'D:\tmp\vf'
Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
param(
    [switch]$IncludePackage,
    [string]$DotnetRoot = "",
    [string]$LogDir = ""
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$script:fail = 0
$script:results = @()
$script:logDir = if ($LogDir) { $LogDir } else { Join-Path $env:TEMP ('ntl-verify-fast-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
if (-not (Test-Path -LiteralPath $script:logDir)) { New-Item -ItemType Directory -Force -Path $script:logDir | Out-Null }

function Report([string]$name, [int]$code, [string]$detail) {
    $ok = ($code -eq 0)
    if (-not $ok) { $script:fail++ }
    $script:results += [pscustomobject]@{ Name = $name; Pass = $ok; Exit = $code; Detail = $detail }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("[" + $tag + "] " + $name + "  exit=" + $code + "  " + $detail)
}

$total = if ($IncludePackage) { 6 } else { 5 }
Write-Host ("===== non-destructive fast verification (" + $total + " checks, no deploy / no game launch) =====")

# ---------- 1) Script syntax check ----------
Write-Host ''
Write-Host "[1/$total] script syntax check"
$scripts = @(Get-ChildItem -LiteralPath $toolsDir -Filter '*.ps1' -File | Sort-Object Name)
$synBad = @()
foreach ($s in $scripts) {
    $errs = $null
    $tokens = $null
    [System.Management.Automation.Language.Parser]::ParseFile($s.FullName, [ref]$tokens, [ref]$errs) | Out-Null
    if ($errs -and $errs.Count -gt 0) {
        $synBad += $s.Name
        $errs | Select-Object -First 3 | ForEach-Object {
            Write-Host ("      " + $s.Name + ":" + $_.Extent.StartLineNumber + "  " + $_.Message) -ForegroundColor Red
        }
    }
}
if ($synBad.Count -eq 0) { Report 'script syntax check' 0 ($scripts.Count.ToString() + ' .ps1 files') }
else { Report 'script syntax check' 1 ('failed: ' + ($synBad -join ', ')) }

# ---------- Child script execution (log capture + conclusion line assertions) ----------
function Invoke-ChildScript([string]$name, [string]$file, [string[]]$extra, [string]$logName, [string[]]$require) {
    Write-Host ''
    Write-Host ("===== running " + $name + " =====")
    if (-not (Test-Path -LiteralPath $file)) { Report $name 2 ('missing script ' + $file); return }
    $logPath = $null
    if ($logName) { $logPath = Join-Path $script:logDir ($logName + '.log') }
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $file) + $extra
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $code = 2
    try {
        if ($logPath) {
            if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }
            & powershell.exe @a 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -FilePath $logPath | Out-Host
            $code = $LASTEXITCODE
        }
        else {
            & powershell.exe @a
            $code = $LASTEXITCODE
        }
    }
    finally { $ErrorActionPreference = $prev }

    $problems = @()
    if ($logPath) {
        if (-not (Test-Path -LiteralPath $logPath)) {
            $problems += 'log file not created'
        }
        else {
            $text = [System.IO.File]::ReadAllText($logPath)
            if (-not $text.Trim()) { $problems += 'log is empty' }
            foreach ($rx in $require) {
                if (-not [regex]::IsMatch($text, $rx)) { $problems += ('missing conclusion line matching /' + $rx + '/') }
            }
        }
    }
    if ($problems.Count -gt 0) {
        $reportCode = if ($code -eq 0) { 1 } else { $code }
        Report $name $reportCode ('child script exit=' + $code + ' but evidence insufficient: ' + ($problems -join '; ') + '  log=' + $logPath)
        return
    }
    $detail = ''
    if ($logPath) { $detail = ('log=' + $logPath) }
    Report $name $code $detail
}

$dotnetArg = @()
if ($DotnetRoot) { $dotnetArg = @('-DotnetRoot', $DotnetRoot) }

Invoke-ChildScript 'cache asset root fingerprint regression' (Join-Path $toolsDir 'cache-asset-root-test.ps1') $dotnetArg '02-cache-asset-root' @()
Invoke-ChildScript 'cache build fingerprint regression' (Join-Path $toolsDir 'cache-build-fp-test.ps1') $dotnetArg '03-cache-build-fp' @()
Invoke-ChildScript 'selftest assembly identity regression' (Join-Path $toolsDir 'selftest-identity-test.ps1') $dotnetArg '04-selftest-identity' @('(?m)^SELFTEST-CONTENT-IDENTITY: (\d+)/\1 PASS\r?$')
Invoke-ChildScript 'selftest evidence gate (fail-closed)' (Join-Path $toolsDir 'selftest-gate.ps1') $dotnetArg '05-selftest-gate' @('(?m)^SELFTEST-GATE PASS\r?$')

if ($IncludePackage) {
    Invoke-ChildScript 'release directory swap rollback protection' (Join-Path $toolsDir 'package-swap-rollback-test.ps1') @() '06-package-swap-rollback' @()
}

Write-Host ''
$bad = @($script:results | Where-Object { -not $_.Pass })
if ($bad.Count -eq 0) {
    Write-Host ("result: " + $script:results.Count + "/" + $script:results.Count + " PASS") -ForegroundColor Green
    Write-Host ("log dir: " + $script:logDir)
    Write-Host '(no deploy, no game launch, bin/ and release output untouched)'
    exit 0
}
Write-Host ("result: " + ($script:results.Count - $bad.Count) + "/" + $script:results.Count + " PASS, " + $bad.Count + " FAIL") -ForegroundColor Red
$bad | ForEach-Object { Write-Host ("  FAIL: " + $_.Name + "  exit=" + $_.Exit + "  " + $_.Detail) -ForegroundColor Red }
Write-Host ("log dir: " + $script:logDir)
exit 1
