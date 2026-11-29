<#
Self-test assembly content identity regression (task 11)

Verifies that the mapedit self-test no longer judges "was the assembly built from the current sources?" by file timestamps,
but compares a source content manifest (manifest-sha256-v1): at build time a rel|size|sha256 manifest of all
.cs/.csproj files under mapedit/src/ntl-mapedit is compiled into ntl-mapedit.dll, and it is recomputed and compared at runtime.

Why it is needed: task 09 measured that "when a stale dll sits in gui/bin, none of the 15 newly added dpiplace
assertions ran, yet the process still printed MAPEDIT-TEST PASS and returned 0"; task 10's mtime criterion
can be bypassed by touching timestamps (refuse although the content is unchanged, or allow although the content changed but the timestamp was refreshed).

Covered scenarios (all run on an isolated copy in %TEMP%; the repository build artifacts, bin\ntl-gui.exe and
saves / dr.ini / mods / index are never touched):
  1) normal pass inside the repository: GUARD ok + content-match + MAPEDIT-TEST PASS
  2) isolated harness with a complete source copy (content matches) → pass, proving the criterion is content, not location/time
  3) only make the source file mtime newer than the dll → still pass (content-match; freshness=stale is diagnostic only)
  4) change one byte of a source file without changing its length → exit code 3 + content-mismatch + changed: diff
  5) restore the content but with a newer timestamp → pass (equivalent content is not misreported)
  6) append a new .cs file → exit code 3 + content-mismatch + added: diff
  7) same harness with --allow-stale → exit code 0, log carries STALE-OVERRIDE
  8) delete the source tree in the harness → exit code 0, identity=no-source-tree (no false alarm for release builds / outside the repo)
  9) --expect-assembly points at a nonexistent path → exit code 3
 10) old assembly (-OldAssembly, optional; no SelfTestIdentity) → exit code 3, --allow-stale cannot bypass it either
 11) task 10 assembly (-NoContentAssembly, optional; has SelfTestIdentity but no source manifest) → exit code 3

Usage:
  pwsh -File tools\selftest-identity-test.ps1
  pwsh -File tools\selftest-identity-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
  pwsh -File tools\selftest-identity-test.ps1 -OldAssembly 'C:\tmp\old\ntl-mapedit.dll' -NoContentAssembly 'C:\tmp\task10\ntl-mapedit.dll'

Generating the optional samples:
  git archive --format=tar -o old.tar <old commit>   # 127d9b9=no identity check; fb1aafc=has marker, no content manifest
  tar -xf old.tar -C <dir>
  $env:NTL_UTMT_DIR='<gameRoot>\UTMT'
  dotnet build <dir>\mapedit\src\ntl-mapedit\ntl-mapedit.csproj -c Release

Exit codes: 0 all passed; 1 something failed; 2 environment not satisfied.
#>
param(
    [string]$DotnetRoot = '',
    [string]$OldAssembly = '',
    [string]$NoContentAssembly = ''
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repoRoot = Split-Path -Parent $toolsDir
$gameRoot = Split-Path -Parent $repoRoot
$bin = Join-Path $repoRoot 'gui\bin\Release\net9.0-windows'
$exe = Join-Path $bin 'ntl-gui.exe'
$dll = Join-Path $bin 'ntl-mapedit.dll'
$src = Join-Path $gameRoot 'chapter1_windows\data.win'
$projSrc = Join-Path $repoRoot 'mapedit\src\ntl-mapedit'

if (-not (Test-Path -LiteralPath $exe)) { Write-Host ('[FAIL] missing ' + $exe + ' (build gui/Neutraled.Gui.csproj first)') -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $dll)) { Write-Host ('[FAIL] missing ' + $dll + ' (build gui/Neutraled.Gui.csproj first)') -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $src)) { Write-Host ('[FAIL] missing ' + $src) -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $projSrc)) { Write-Host ('[FAIL] missing source directory ' + $projSrc) -ForegroundColor Red; exit 2 }

if ($DotnetRoot) { $env:DOTNET_ROOT = $DotnetRoot }
elseif (-not $env:DOTNET_ROOT) {
    $guess = Join-Path $env:USERPROFILE '.dotnet'
    if (Test-Path -LiteralPath $guess) { $env:DOTNET_ROOT = $guess }
}

$script:fail = 0
$script:total = 0
$script:work = Join-Path $env:TEMP ('ntl-selftest-content-identity-' + $PID)
New-Item -ItemType Directory -Force -Path $script:work | Out-Null

function Report([string]$name, [bool]$ok, [string]$detail) {
    $script:total++
    if (-not $ok) { $script:fail++ }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    $color = if ($ok) { 'Green' } else { 'Red' }
    Write-Host ('[' + $tag + '] ' + $name + '  ' + $detail) -ForegroundColor $color
}

function Run-Case([string]$exePath, [string[]]$arguments, [string]$logName) {
    $log = Join-Path $script:work $logName
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $exePath @arguments *> $log; $code = $LASTEXITCODE }
    finally { $ErrorActionPreference = $prev }
    $text = ''
    if (Test-Path -LiteralPath $log) { $text = Get-Content -LiteralPath $log -Raw }
    return [pscustomobject]@{ Code = $code; Text = $text; Log = $log }
}

function Check([object]$case, [int]$code, [string[]]$need, [string[]]$deny) {
    if ($case.Code -ne $code) { return $false }
    foreach ($p in $need) { if ($case.Text -notmatch $p) { return $false } }
    foreach ($p in $deny) { if ($case.Text -match $p) { return $false } }
    return $true
}

function Why([object]$case, [int]$code, [string[]]$need, [string[]]$deny) {
    $miss = @()
    if ($case.Code -ne $code) { $miss += ('exit=' + $case.Code + ' (expected ' + $code + ')') }
    foreach ($p in $need) { if ($case.Text -notmatch $p) { $miss += ('missing /' + $p + '/') } }
    foreach ($p in $deny) { if ($case.Text -match $p) { $miss += ('unexpected /' + $p + '/') } }
    if ($miss.Count -eq 0) { return ('exit=' + $case.Code) }
    return ($miss -join '; ')
}

function Copy-SourceTree([string]$fromDir, [string]$toDir) {
    $n = 0
    $files = Get-ChildItem -LiteralPath $fromDir -Recurse -File | Where-Object {
        ($_.Extension -eq '.cs' -or $_.Extension -eq '.csproj') -and ($_.FullName -notmatch '\\(bin|obj)\\')
    }
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($fromDir.Length).TrimStart('\')
        $dst = Join-Path $toDir $rel
        $dstDir = Split-Path -Parent $dst
        if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Force -Path $dstDir | Out-Null }
        Copy-Item -LiteralPath $f.FullName -Destination $dst -Force
        $n++
    }
    return $n
}

$workDir = Join-Path $script:work 'fixture'
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

Write-Host ('===== Self-test assembly content identity regression (work dir ' + $script:work + ') =====')
Write-Host ''

$need1 = @('GUARD ok', 'GUARD content=manifest-sha256-v1', 'identity=content-match', 'MAPEDIT-TEST PASS')
$r1 = Run-Case $exe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case1-repo.log'
$ok1 = Check $r1 0 $need1 @()
Report 'in-repo pass (content-match + PASS)' $ok1 (Why $r1 0 $need1 @())

$harness = Join-Path $script:work 'harness'
New-Item -ItemType Directory -Force -Path $harness | Out-Null
Copy-Item -Path (Join-Path $bin '*') -Destination $harness -Recurse -Force
$hExe = Join-Path $harness 'ntl-gui.exe'
$hDll = Join-Path $harness 'ntl-mapedit.dll'
$hProj = Join-Path $harness 'mapedit\src\ntl-mapedit'
$copied = Copy-SourceTree $projSrc $hProj
$dllTime = (Get-Item -LiteralPath $hDll).LastWriteTimeUtc
Write-Host ('  harness: ' + $harness + ' (source ' + $copied + ' files, dll ' + $dllTime.ToString('o') + ')')

$need2 = @('GUARD ok', 'identity=content-match', 'MAPEDIT-TEST PASS')
$r2 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case2-harness-match.log'
$ok2 = Check $r2 0 $need2 @()
Report 'isolated copy content matches -> pass (the criterion is content, not location)' $ok2 (Why $r2 0 $need2 @())

$probe = Join-Path $hProj 'SourceIdentity.cs'
$backupDir = Join-Path $script:work 'backup'
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
$backupFile = Join-Path $backupDir 'SourceIdentity.cs'
Copy-Item -LiteralPath $probe -Destination $backupFile -Force
$original = [System.IO.File]::ReadAllText($probe)
(Get-Item -LiteralPath $probe).LastWriteTimeUtc = $dllTime.AddMinutes(5)
$need3 = @('identity=content-match', 'freshness=stale', 'MAPEDIT-TEST PASS')
$r3 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case3-mtime-only.log'
$ok3 = Check $r3 0 $need3 @()
Report 'mtime only -> still passes (freshness=stale is diagnostic only)' $ok3 (Why $r3 0 $need3 @())

$patched = $original -replace 'public static class SourceIdentity', 'publik static class SourceIdentity'
if ($patched -eq $original) {
    $script:fail++
    $script:total++
    Write-Host '[FAIL] case 4: no replaceable anchor found in SourceIdentity.cs' -ForegroundColor Red
} else {
    [System.IO.File]::WriteAllText($probe, $patched, (New-Object System.Text.UTF8Encoding($false)))
    $need4 = @('identity=content-mismatch', 'changed: SourceIdentity.cs', 'MAPEDIT-TEST FAIL')
    $r4 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case4-content-changed.log'
    $ok4 = Check $r4 3 $need4 @('MAPEDIT-TEST PASS')
    Report 'same-length content change -> exit code 3 and reports changed' $ok4 (Why $r4 3 $need4 @('MAPEDIT-TEST PASS'))
}

Copy-Item -LiteralPath $backupFile -Destination $probe -Force
(Get-Item -LiteralPath $probe).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddMinutes(10)
$need5 = @('identity=content-match', 'MAPEDIT-TEST PASS')
$r5 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case5-restored.log'
$ok5 = Check $r5 0 $need5 @()
Report 'content restored but timestamp newer -> pass (equivalent content is not misreported)' $ok5 (Why $r5 0 $need5 @())

$extra = Join-Path $hProj 'ExtraProbe.cs'
[System.IO.File]::WriteAllText($extra, '// probe' + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
$need6 = @('identity=content-mismatch', 'added: ExtraProbe.cs', 'MAPEDIT-TEST FAIL')
$r6 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case6-file-added.log'
$ok6 = Check $r6 3 $need6 @('MAPEDIT-TEST PASS')
Report 'source file added -> exit code 3 and reports added' $ok6 (Why $r6 3 $need6 @('MAPEDIT-TEST PASS'))

# Scenarios 7/8 deliberately make "the source manifest does not match the assembly" or "there is no source tree", and the identity group's own
# live consistency assertion (liveIdentity.Hash == embedded manifest) necessarily fails in that case, so these two only
# verify the allow policy itself and instead run the environment-independent pipette group.
$need7 = @('STALE-OVERRIDE', 'identity=content-mismatch', 'MAPEDIT-TEST PASS')
$r7 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'pipette', '--allow-stale') 'case7-override.log'
$ok7 = Check $r7 0 $need7 @()
Report '--allow-stale passes and leaves a STALE-OVERRIDE marker' $ok7 (Why $r7 0 $need7 @())

Remove-Item -LiteralPath (Join-Path $harness 'mapedit') -Recurse -Force
$need8 = @('identity=no-source-tree', 'SOURCE root=none', 'MAPEDIT-TEST PASS')
$r8 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'pipette') 'case8-nosource.log'
$ok8 = Check $r8 0 $need8 @()
Report 'no source tree -> degrades to pass (no false alarm for releases / outside the repo)' $ok8 (Why $r8 0 $need8 @())

$missing = Join-Path $script:work 'missing\ntl-mapedit.dll'
$need9 = @('--expect-assembly mismatch')
$r9 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity', '--expect-assembly', $missing) 'case9-expect.log'
$ok9 = Check $r9 3 $need9 @('MAPEDIT-TEST PASS')
Report '--expect-assembly path mismatch -> exit code 3' $ok9 (Why $r9 3 $need9 @('MAPEDIT-TEST PASS'))

if ($OldAssembly -and (Test-Path -LiteralPath $OldAssembly)) {
    Copy-Item -LiteralPath $OldAssembly -Destination $hDll -Force
    $need10 = @('GUARD problem', 'MAPEDIT-TEST FAIL')
    $r10 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'ui-feedback') 'case10-olddll.log'
    $ok10 = Check $r10 3 $need10 @('MAPEDIT-TEST PASS')
    Report 'old assembly (no SelfTestIdentity) -> exit code 3' $ok10 (Why $r10 3 $need10 @('MAPEDIT-TEST PASS'))
    $r10b = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'ui-feedback', '--allow-stale') 'case10b-olddll-allow.log'
    $ok10b = Check $r10b 3 $need10 @('MAPEDIT-TEST PASS')
    Report 'old assembly + --allow-stale -> still exit code 3 (the guard cannot be bypassed)' $ok10b (Why $r10b 3 $need10 @('MAPEDIT-TEST PASS'))
} else {
    Write-Host '[SKIP] old assembly scenario (no -OldAssembly given; see the header comment for how to generate one)' -ForegroundColor Yellow
}

if ($NoContentAssembly -and (Test-Path -LiteralPath $NoContentAssembly)) {
    Copy-Item -LiteralPath $NoContentAssembly -Destination $hDll -Force
    $need11 = @('GUARD problem', '(源码清单|no source manifest)', 'MAPEDIT-TEST FAIL')
    $r11 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'ui-feedback') 'case11-nocontent.log'
    $ok11 = Check $r11 3 $need11 @('MAPEDIT-TEST PASS')
    Report 'task 10 assembly (no content manifest) -> exit code 3' $ok11 (Why $r11 3 $need11 @('MAPEDIT-TEST PASS'))
} else {
    Write-Host '[SKIP] no-content-manifest assembly scenario (no -NoContentAssembly given)' -ForegroundColor Yellow
}

Write-Host ''
$passed = $script:total - $script:fail
if ($script:fail -eq 0) {
    Write-Host ('SELFTEST-CONTENT-IDENTITY: ' + $passed + '/' + $script:total + ' PASS') -ForegroundColor Green
    Write-Host ('logs: ' + $script:work)
    exit 0
}
Write-Host ('SELFTEST-CONTENT-IDENTITY: ' + $passed + '/' + $script:total + ' PASS, ' + $script:fail + ' FAIL') -ForegroundColor Red
Write-Host ('logs: ' + $script:work)
exit 1
