# Neutraled full regression suite - STATIC stages (no game launch)
# Usage: powershell -ExecutionPolicy Bypass -File _test\fulltest-static.ps1 [-OutDir <dir>] [-ImportDir <dir>] [-SkipPackage]
# ASCII only: Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI (see CLAUDE.md) - keep this file ASCII.
param(
    [string]$OutDir = '',
    [string]$ImportDir = '',
    [string]$RelOut = '',
    [switch]$SkipPackage
)

$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'

# Portable: derive repo/game from this script, honor DELTARUNE_DIR, fall back to known locations.
$N = Split-Path $PSScriptRoot -Parent
$G = Split-Path $N -Parent
if ($env:DELTARUNE_DIR -and (Test-Path -LiteralPath (Join-Path $env:DELTARUNE_DIR 'DELTARUNE.exe'))) { $G = $env:DELTARUNE_DIR }
if ([string]::IsNullOrEmpty($OutDir)) {
    if (Test-Path -LiteralPath 'E:\aiwork\out') { $OutDir = 'E:\aiwork\out\Neutraled2\fulltest' }
    else { $OutDir = Join-Path $env:USERPROFILE 'Desktop\aiwork\out\Neutraled2\fulltest' }
}
if ([string]::IsNullOrEmpty($ImportDir)) {
    $cand = Join-Path $env:USERPROFILE 'Desktop\aiwork\mods-ok'
    if (Test-Path -LiteralPath $cand) { $ImportDir = $cand }
}
$exe    = Join-Path $N 'gui\bin\Release\net9.0-windows\ntl-gui.exe'
if (-not (Test-Path -LiteralPath $exe)) { $exe = Join-Path $N 'bin\ntl-gui.exe' }
$userDotnetRoot = Join-Path $env:USERPROFILE '.dotnet'
if (-not $env:DOTNET_ROOT -and (Test-Path -LiteralPath (Join-Path $userDotnetRoot 'dotnet.exe'))) { $env:DOTNET_ROOT = $userDotnetRoot }
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $userDotnet) { $dotnet = $userDotnet } else { $dotnet = 'dotnet' }
}

if ([string]::IsNullOrEmpty($RelOut)) { $RelOut = Join-Path (Split-Path $OutDir -Parent) 'release' }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $OutDir 'logs') | Out-Null

$script:Results = New-Object System.Collections.ArrayList
$CHAPTERS = @('root','chapter1','chapter2','chapter3','chapter4','chapter5')

function Add-Result {
    param([string]$Id, [string]$Name, [bool]$Ok, [string]$Detail, [double]$Sec)
    $r = [ordered]@{ id = $Id; name = $Name; ok = $Ok; detail = $Detail; sec = [math]::Round($Sec, 1) }
    [void]$script:Results.Add($r)
    if ($Ok) { Write-Host ('  [PASS] ' + $Id + '   (' + $r.sec + 's)') -ForegroundColor Green }
    else {
        Write-Host ('  [FAIL] ' + $Id + '   (' + $r.sec + 's)') -ForegroundColor Red
        if ($Detail) { Write-Host ('         ' + $Detail) -ForegroundColor Yellow }
    }
}

function Run-Step {
    param([string]$Id, [string]$Name, [scriptblock]$Body)
    Write-Host ''
    Write-Host ('-- ' + $Name) -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $r = & $Body
        $sw.Stop()
        Add-Result -Id $Id -Name $Name -Ok ([bool]$r.ok) -Detail ([string]$r.detail) -Sec $sw.Elapsed.TotalSeconds
    } catch {
        $sw.Stop()
        Add-Result -Id $Id -Name $Name -Ok $false -Detail ('EXCEPTION: ' + $_.Exception.Message) -Sec $sw.Elapsed.TotalSeconds
    }
}

function Tail([object]$o, [int]$n) {
    if ($null -eq $o) { return '' }
    $a = @($o)
    if ($a.Count -eq 0) { return '' }
    $s = $a | Select-Object -Last $n
    return (($s | ForEach-Object { [string]$_ }) -join ' ~ ')
}

function Get-WatcherProcs {
    @(Get-CimInstance Win32_Process -Filter "Name = 'ntl-gui.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine.Contains('--watch-external') })
}

# Since 1.1.0 the watcher is another ntl-gui.exe process, so it locks gui\bin\Release\...\*.dll
# while it runs (MSB3027/MSB3021). Stop it for the suite and restore it afterwards. The scheduled task
# NeutraledWatcher re-spawns it every minute, so disable it for the duration of the run.
function Stop-Watcher {
    foreach ($p in Get-WatcherProcs) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
}

function Pause-WatcherTask {
    try {
        $t = Get-ScheduledTask -TaskName 'NeutraledWatcher' -ErrorAction Stop
        if ($t.State -ne 'Disabled') {
            $script:WatcherTaskWasEnabled = $true
            Disable-ScheduledTask -TaskName 'NeutraledWatcher' -ErrorAction Stop | Out-Null
        }
    } catch { }
}

function Restore-Watcher([bool]$wasRunning) {
    if ($script:WatcherTaskWasEnabled) {
        try { Enable-ScheduledTask -TaskName 'NeutraledWatcher' -ErrorAction Stop | Out-Null } catch { }
    }
    if ($wasRunning) {
        $vbs = Join-Path $N 'scripts\watch-external.vbs'
        if (Test-Path -LiteralPath $vbs) { Start-Process -FilePath 'wscript.exe' -ArgumentList ('//B //Nologo "' + $vbs + '"') -WindowStyle Hidden | Out-Null }
    }
}

Write-Host '=================================================='
Write-Host '  Neutraled full regression - STATIC stages'
Write-Host ('  out: ' + $OutDir)
Write-Host '=================================================='

if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host ('[ERROR] ntl-gui.exe not found: ' + $exe) -ForegroundColor Red
    exit 2
}

# Stop the watcher (and its auto-restart task) so the builds below are not blocked by a locked exe.
$script:WatcherTaskWasEnabled = $false
$script:WatcherWasRunning = (@(Get-WatcherProcs).Count -gt 0)
Pause-WatcherTask
Stop-Watcher
Start-Sleep -Milliseconds 500

# ---------------------------------------------------------------- S1 build
$projs = @(
    @{ dir = 'builder'; file = 'Neutraled.Builder.csproj' },
    @{ dir = 'gui';     file = 'Neutraled.Gui.csproj' },
    @{ dir = 'studio';  file = 'Neutraled.Studio.csproj' }
)
foreach ($pr in $projs) {
    $csproj = Join-Path $N ($pr.dir + '\' + $pr.file)
    $label  = 'Build ' + $pr.file
    $id     = 'build-' + $pr.dir
    Run-Step $id $label {
        if (-not (Test-Path -LiteralPath $csproj)) { return @{ ok = $false; detail = ('missing csproj: ' + $csproj) } }
        $o = & $dotnet build $csproj -c Release -v q --nologo 2>&1
        $ec = $LASTEXITCODE
        $errs = @($o | Where-Object { ([string]$_).Contains(': error') } | Select-Object -First 3)
        @{ ok = ($ec -eq 0); detail = (Tail $errs 3) }
    }
}

# ---------------------------------------------------------------- S2 static
Run-Step 'lint' 'Static lint (--lint)' {
    $o = & $exe --lint 2>&1; $ec = $LASTEXITCODE
    @{ ok = ($ec -eq 0); detail = (Tail $o 2) }
}
Run-Step 'doctor' 'Self doctor (--doctor)' {
    $o = & $exe --doctor 2>&1; $ec = $LASTEXITCODE
    @{ ok = ($ec -eq 0); detail = (Tail $o 2) }
}
Run-Step 'smoke' 'API smoke (--smoke)' {
    $o = & $exe --smoke 2>&1; $ec = $LASTEXITCODE
    @{ ok = ($ec -eq 0); detail = (Tail $o 2) }
}
Run-Step 'conflicts' 'Mod conflict scan (--conflicts)' {
    $o = & $exe --conflicts --chapter root 2>&1; $ec = $LASTEXITCODE
    @{ ok = ($ec -eq 0 -or $ec -eq 2); detail = ('exit=' + $ec + ' ' + (Tail $o 2)) }
}
Run-Step 'mod-list' 'Mod list (--mod-list)' {
    $o = & $exe --mod-list 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\mod-list.txt') -Encoding UTF8
    @{ ok = ($ec -eq 0); detail = (Tail $o 2) }
}

# ---------------------------------------------------------------- S3 deploy
Run-Step 'deploy-all-force' 'Deploy ALL targets (--deploy-all --force, warm cache)' {
    Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    $o = & $exe --deploy-all --force 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\deploy-all-force.txt') -Encoding UTF8
    $bad = 0
    foreach ($l in $o) { $s = [string]$l; if ($s.Contains('FAIL') -or $s.Contains('failed')) { $bad++ } }
    @{ ok = ($ec -eq 0 -and $bad -eq 0); detail = ('exit=' + $ec + ' badlines=' + $bad + ' ' + (Tail $o 3)) }
}

# ---------------------------------------------------------------- S4 verify (+content)
foreach ($ch in $CHAPTERS) {
    $c = $ch
    Run-Step ('verify-' + $c) ('Verify ' + $c + ' (structure + content)') {
        $o = & $exe --verify --chapter $c 2>&1; $ec = $LASTEXITCODE
        $o | Set-Content -Path (Join-Path $OutDir ('logs\verify-' + $c + '.txt')) -Encoding UTF8
        @{ ok = ($ec -eq 0); detail = ('exit=' + $ec + ' ' + (Tail $o 2)) }
    }
}

# ---------------------------------------------------------------- S5 content
Run-Step 'content-check-all' 'Content check: language text x font glyphs (all)' {
    $o = & $exe --content-check all --out (Join-Path $OutDir 'content-check.json') 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\content-check.txt') -Encoding UTF8
    @{ ok = ($ec -eq 0); detail = ('exit=' + $ec + ' ' + (Tail $o 1)) }
}

# ---------------------------------------------------------------- S6 cache
foreach ($ch in $CHAPTERS) {
    $c = $ch
    Run-Step ('cache-sign-' + $c) ('Cache signature ' + $c) {
        $o = & $exe --cache-check $c 2>&1; $ec = $LASTEXITCODE
        @{ ok = ($ec -eq 0); detail = (Tail $o 2) }
    }
}
Run-Step 'deploy-all-idempotent' 'Deploy ALL again (idempotent skip expected)' {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $o = & $exe --deploy-all 2>&1; $ec = $LASTEXITCODE
    $sw.Stop()
    $o | Set-Content -Path (Join-Path $OutDir 'logs\deploy-all-idempotent.txt') -Encoding UTF8
    @{ ok = ($ec -eq 0); detail = ('exit=' + $ec + ' took=' + [math]::Round($sw.Elapsed.TotalSeconds, 1) + 's ' + (Tail $o 2)) }
}
Run-Step 'cache-list' 'Cache inventory (--cache-list)' {
    $o = & $exe --cache-list 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\cache-list.txt') -Encoding UTF8
    @{ ok = ($ec -eq 0); detail = (Tail $o 2) }
}

# ---------------------------------------------------------------- S7 import
if (Test-Path -LiteralPath $ImportDir) {
    Run-Step 'import-all-idem' ('Import packs from ' + $ImportDir + ' (idempotent)') {
        $o = & $exe --import-all $ImportDir 2>&1; $ec = $LASTEXITCODE
        $o | Set-Content -Path (Join-Path $OutDir 'logs\import-all.txt') -Encoding UTF8
        @{ ok = ($ec -eq 0); detail = ('exit=' + $ec + ' ' + (Tail $o 2)) }
    }
} else {
    Add-Result 'import-all-idem' 'Import packs (idempotent)' $false ('import dir missing: ' + $ImportDir) 0
}

# ---------------------------------------------------------------- S8 package + sandbox install
if (-not $SkipPackage) {
    Run-Step 'package' ('Package release -> ' + $RelOut) {
        $o = & powershell -ExecutionPolicy Bypass -File (Join-Path $N 'tools\package.ps1') -Out $RelOut 2>&1
        $ec = $LASTEXITCODE
        $o | Set-Content -Path (Join-Path $OutDir 'logs\package.txt') -Encoding UTF8
        # tools\package.ps1 now lays out <RelOut>\Neutraled-<ver>\{install,src}; the old layout was <RelOut>\bin\
        $built = (Test-Path -LiteralPath (Join-Path $RelOut 'bin\ntl-gui.exe')) -or
                 [bool](Get-ChildItem -LiteralPath $RelOut -Directory -Filter 'Neutraled-*' -ErrorAction SilentlyContinue |
                        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'install\ntl-gui.exe') })
        @{ ok = ($ec -eq 0 -and $built); detail = ('exit=' + $ec + ' ' + (Tail $o 2)) }
    }
}
Run-Step 'install-sandbox' 'Install/uninstall round-trip in sandbox game dir' {
    $o = & powershell -ExecutionPolicy Bypass -File (Join-Path $N 'tools\verify-install.ps1') -Out $RelOut 2>&1
    $o | Set-Content -Path (Join-Path $OutDir 'logs\verify-install.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $restored = $txt.Contains('data.win restored: YES')
    $artifactsGone = $txt.Contains('deploy artifacts removed: YES')
    $playerKept = $txt.Contains('player data kept: YES')
    @{ ok = ($restored -and $artifactsGone -and $playerKept); detail = ('restored=' + $restored + ' artifactsRemoved=' + $artifactsGone + ' playerDataKept=' + $playerKept) }
}

# ---------------------------------------------------------------- S9 selftest
Run-Step 'selftest' 'End-to-end self test (--selftest --no-launch)' {
    $o = & $exe --selftest --no-launch 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\selftest.txt') -Encoding UTF8
    @{ ok = ($ec -eq 0); detail = ('exit=' + $ec + ' ' + (Tail $o 2)) }
}

# ---------------------------------------------------------------- S10 read-only query matrix
$RO = @(
    @{ id = 'info';        args = @('--info') },
    @{ id = 'listrooms';   args = @('--listrooms') },
    @{ id = 'listobjs';    args = @('--listobjs', 'ntl') },
    @{ id = 'list';        args = @('--list', 'ntl_') },
    @{ id = 'find';        args = @('--find', 'ntl_goto_chapter') },
    @{ id = 'listsprites'; args = @('--listsprites', 'spr_') },
    @{ id = 'dump';        args = @('--dump', 'gml_Object_obj_ntl_core_Create_0') }
)
foreach ($q in $RO) {
    foreach ($ch in @('root', 'chapter1')) {
        $qargs = $q.args; $c = $ch; $qid = $q.id
        Run-Step ('ro-' + $qid + '-' + $c) ('Read-only query ' + $qid + ' @ ' + $c) {
            $all = $qargs + @('--chapter', $c)
            $o = & $exe @all 2>&1
            $ec = $LASTEXITCODE
            $cnt = @($o).Count
            @{ ok = ($ec -eq 0 -and $cnt -gt 2); detail = ('exit=' + $ec + ' lines=' + $cnt) }
        }
    }
}
Run-Step 'ro-gameinfo' 'Read-only query gameinfo' {
    $o = & $exe --gameinfo 2>&1; $ec = $LASTEXITCODE
    @{ ok = ($ec -eq 0 -and @($o).Count -gt 2); detail = ('exit=' + $ec + ' lines=' + @($o).Count) }
}
Run-Step 'ro-cache-applied' 'Read-only query cache-applied (JSON report)' {
    $o = & $exe --cache-applied chapter1 2>&1; $ec = $LASTEXITCODE
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $hasJson = $txt.Contains('"signature"') -and $txt.Contains('"hit"')
    @{ ok = ($ec -eq 0 -and $hasJson); detail = ('exit=' + $ec + ' json=' + $hasJson) }
}

# ---------------------------------------------------------------- S11 forensic self-checks
Run-Step 'forensic-probe-selftest' 'Forensic: --probe-selftest (UTMT field real types)' {
    $o = & $exe --probe-selftest 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\probe-selftest.txt') -Encoding UTF8
    @{ ok = ($ec -eq 0 -and @($o).Count -gt 5); detail = ('exit=' + $ec + ' lines=' + @($o).Count) }
}
Run-Step 'forensic-inputscan' 'Forensic: --audit-inputscan (fast vs slow criterion must agree)' {
    $win = Join-Path $G 'chapter1_windows\data.win'
    $o = & $exe --audit-inputscan $win 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\audit-inputscan.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $mMiss  = [regex]::Match($txt, '\u6F0F\u6389[:\uFF1A]?\s*(\d+)')
    $mExtra = [regex]::Match($txt, '\u591A\u51FA[:\uFF1A]?\s*(\d+)')
    $miss  = if ($mMiss.Success)  { [int]$mMiss.Groups[1].Value }  else { -1 }
    $extra = if ($mExtra.Success) { [int]$mExtra.Groups[1].Value } else { -1 }
    # Only "missed" must be zero: a fast criterion that finds MORE objects than the slow one is
    # the safe direction (tool itself prints extra as safe). Missing any object would be the bug.
    @{ ok = ($ec -eq 0 -and $miss -eq 0); detail = ('exit=' + $ec + ' missed=' + $miss + ' extra=' + $extra + ' (extra is safe)') }
}
Run-Step 'forensic-refcopy' 'Forensic: --verify-refcopy fidelity on COPIES (tool rewrites its target)' {
    # IMPORTANT: this command writes into its target data.win, so never point it at a live product.
    $win = Join-Path $G 'chapter1_windows\data.win'
    $tmp = Join-Path $OutDir 'refcopy'
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    $src = Join-Path $tmp 'src.win'
    $dst = Join-Path $tmp 'dst.win'
    Copy-Item -LiteralPath $win -Destination $src -Force
    Copy-Item -LiteralPath $win -Destination $dst -Force
    $o = & $exe --verify-refcopy $src $dst 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\verify-refcopy.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    # "\u4FDD\u771F n / \u4E0D\u4E00\u81F4 n / \u5931\u8D25 n"
    $m = [regex]::Match($txt, '\u4FDD\u771F\s*(\d+)\s*/\s*\u4E0D\u4E00\u81F4\s*(\d+)\s*/\s*\u5931\u8D25\s*(\d+)')
    if (-not $m.Success) { return @{ ok = $false; detail = 'could not parse fidelity counters from output' } }
    $faithful = [int]$m.Groups[1].Value; $mismatch = [int]$m.Groups[2].Value; $failed = [int]$m.Groups[3].Value
    @{ ok = ($ec -eq 0 -and $mismatch -eq 0 -and $failed -eq 0 -and $faithful -gt 0); detail = ('faithful=' + $faithful + ' mismatch=' + $mismatch + ' failed=' + $failed) }
}

# ---------------------------------------------------------------- S12 font regression (the "chapter text completely blank" incident)
foreach ($ch in @('root', 'chapter1', 'chapter2', 'chapter3', 'chapter4', 'chapter5')) {
    $c = $ch
    Run-Step ('font-' + $c) ('Font probe ' + $c + ' (fnt_main glyph count)') {
        $rel = if ($c -eq 'root') { 'data.win' } else { $c + '_windows\data.win' }
        $win = Join-Path $G $rel
        $od = Join-Path $OutDir ('fontprobe\' + $c)
        $o = & $exe --font-probe $win $od 2>&1; $ec = $LASTEXITCODE
        $o | Set-Content -Path (Join-Path $OutDir ('logs\font-' + $c + '.txt')) -Encoding UTF8
        $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
        $m = [regex]::Match($txt, 'fnt_main\s+EmSize=\d+\s+LineHeight=\d+\s+Ascender=\d+\s+Scale=\([^)]*\)\s+AA=\d+\s+Glyphs=(\d+)')
        $g = if ($m.Success) { [int]$m.Groups[1].Value } else { -1 }
        @{ ok = ($ec -eq 0 -and $g -ge 3000); detail = ('exit=' + $ec + ' fnt_main Glyphs=' + $g + ' (CJK base ~3580; ASCII-only base would be ~95)') }
    }
}

# ---------------------------------------------------------------- S13 CLI surface guard
Run-Step 'cli-unknown-switch' 'Unknown switch fails loudly (exit nonzero + help)' {
    $o = & $exe --definitely-not-a-switch 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\unknown-switch.txt') -Encoding UTF8
    @{ ok = ($ec -ne 0); detail = ('exit=' + $ec + ' lines=' + @($o).Count) }
}
Run-Step 'cli-content-check-json' 'content-check --out really writes the JSON report' {
    $j = Join-Path $OutDir 'content-check.json'
    if (Test-Path -LiteralPath $j) { Remove-Item -LiteralPath $j -Force }
    $o = & $exe --content-check chapter1 --out $j 2>&1; $ec = $LASTEXITCODE
    $exists = Test-Path -LiteralPath $j
    $valid = $false
    if ($exists) { try { $null = Get-Content -LiteralPath $j -Raw | ConvertFrom-Json; $valid = $true } catch { } }
    @{ ok = ($ec -eq 0 -and $exists -and $valid); detail = ('exit=' + $ec + ' jsonExists=' + $exists + ' validJson=' + $valid + ' path=' + $j) }
}

# ---------------------------------------------------------------- S14 mapedit CLI self-test
# The mapedit editor ships offline CLI suites (ntl-mapedit <name>-test). They are the only coverage
# for the mer write guards, the battle sidecar round-trip, the default-chapter setting resolution and
# the vanilla dialogue scanner (per-case checks live in mapedit/src/ntl-mapedit/*SelfTest.cs), so a
# mapedit regression must fail this static suite instead of shipping silently.
# Fixture dir: those suites refuse a workDir inside the real game root (Program.CheckSuiteWorkDir),
# which by design rules out Neutraled\.tmp (it sits under the game dir) -> use $OutDir\mapedit-tmp,
# the same convention as the S11 refcopy scratch dir. Live game data is only read, never written.
$mapeditProj = Join-Path $N 'gui\Neutraled.Gui.csproj'
$mapeditTmp  = Join-Path $OutDir 'mapedit-tmp'
if (-not (Test-Path -LiteralPath $mapeditTmp)) { New-Item -ItemType Directory -Force -Path $mapeditTmp | Out-Null }
# Vanilla chapter1 data.win: the game's own backup first, then Neutraled's backup copy. The deployed
# product (chapter1_windows\data.win) is only a last-resort fallback - it is not vanilla.
$vanillaCh1 = Join-Path $G 'backup\chapter1_windows\data.win'
if (-not (Test-Path -LiteralPath $vanillaCh1)) { $vanillaCh1 = Join-Path $N 'backup\chapter1_windows\data.win' }
if (-not (Test-Path -LiteralPath $vanillaCh1)) {
    $vanillaCh1 = Join-Path $G 'chapter1_windows\data.win'
    Write-Host ('  [warn] vanilla ch1 data.win missing; using deployed product: ' + $vanillaCh1) -ForegroundColor Yellow
}

Run-Step 'build-mapedit' 'Build ntl-gui (editor merged as library)' {
    # Since 1.1.0 the editor is a library inside ntl-gui.exe: building the GUI project builds it.
    # An open GUI / watcher locks gui\bin\Release\...\ntl-gui.exe (MSB3027/MSB3021) -> close it.
    if (-not (Test-Path -LiteralPath $mapeditProj)) { return @{ ok = $false; detail = ('missing csproj: ' + $mapeditProj) } }
    Stop-Watcher
    $o = & $dotnet build $mapeditProj -c Release -v q --nologo 2>&1
    $ec = $LASTEXITCODE
    $errs = @($o | Where-Object { ([string]$_).Contains(': error') } | Select-Object -First 3)
    $built = Test-Path -LiteralPath $exe
    @{ ok = ($ec -eq 0 -and $built); detail = ('exit=' + $ec + ' exe=' + $built + ' ' + (Tail $errs 3)) }
}

# Argument shapes are fixed by the CLI (ntl-mapedit help): mapedit-test <src data.win> <workDir>,
# battle-test [data.win] [outDir], settings-test <workDir>, vanilla-scan-test <data.win> [outJson].
# vanilla-scan-test takes a data.win (NOT a workDir) - handing it the fixture dir is a usage error.
# Each case demands exit 0, the suite's own "<NAME> PASS" marker, and no "<NAME> FAIL" line.
Run-Step 'mapedit-test' 'ntl-mapedit mapedit-test (edit/save guards)' {
    $o = & $exe mapedit mapedit-test $vanillaCh1 $mapeditTmp 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\mapedit-test.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $passMark = $txt.Contains('MAPEDIT-TEST PASS'); $failMark = $txt.Contains('MAPEDIT-TEST FAIL')
    @{ ok = ($ec -eq 0 -and $passMark -and -not $failMark); detail = ('exit=' + $ec + ' pass=' + $passMark + ' failMarker=' + $failMark + ' src=' + $vanillaCh1 + ' ' + (Tail $o 1)) }
}
Run-Step 'battle-test' 'ntl-mapedit battle-test (validate/sidecar/generate)' {
    $o = & $exe mapedit battle-test $vanillaCh1 (Join-Path $mapeditTmp 'battle') 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\battle-test.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $passMark = $txt.Contains('BATTLE-TEST PASS'); $failMark = $txt.Contains('BATTLE-TEST FAIL')
    @{ ok = ($ec -eq 0 -and $passMark -and -not $failMark); detail = ('exit=' + $ec + ' pass=' + $passMark + ' failMarker=' + $failMark + ' ' + (Tail $o 1)) }
}
Run-Step 'settings-test' 'ntl-mapedit settings-test (default chapter resolution)' {
    $o = & $exe mapedit settings-test $mapeditTmp 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\settings-test.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $passMark = $txt.Contains('SETTINGS-TEST PASS'); $failMark = $txt.Contains('SETTINGS-TEST FAIL')
    @{ ok = ($ec -eq 0 -and $passMark -and -not $failMark); detail = ('exit=' + $ec + ' pass=' + $passMark + ' failMarker=' + $failMark + ' ' + (Tail $o 1)) }
}
Run-Step 'vanilla-scan-test' 'ntl-mapedit vanilla-scan-test (decompile + tri-state conditions)' {
    $js = Join-Path $mapeditTmp 'vanilla-scan.json'
    $o = & $exe mapedit vanilla-scan-test $vanillaCh1 $js 2>&1; $ec = $LASTEXITCODE
    $o | Set-Content -Path (Join-Path $OutDir 'logs\vanilla-scan-test.txt') -Encoding UTF8
    $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
    $passMark = $txt.Contains('VANILLA-SCAN-TEST PASS'); $failMark = $txt.Contains('VANILLA-SCAN-TEST FAIL')
    $json = Test-Path -LiteralPath $js
    @{ ok = ($ec -eq 0 -and $passMark -and -not $failMark -and $json); detail = ('exit=' + $ec + ' pass=' + $passMark + ' failMarker=' + $failMark + ' json=' + $json + ' ' + (Tail $o 1)) }
}

# ---------------------------------------------------------------- summary
$pass = @($script:Results | Where-Object { $_.ok }).Count
$fail = @($script:Results | Where-Object { -not $_.ok }).Count
$json = $script:Results | ConvertTo-Json -Depth 5
Set-Content -Path (Join-Path $OutDir 'static-results.json') -Value $json -Encoding UTF8

# Restore the watcher we stopped at the beginning (task was disabled only if it was enabled before).
Restore-Watcher ([bool]$script:WatcherWasRunning)

Write-Host ''
Write-Host '=================================================='
if ($fail -eq 0) { Write-Host ('  STATIC SUITE: ' + $pass + ' pass / 0 fail') -ForegroundColor Green }
else { Write-Host ('  STATIC SUITE: ' + $pass + ' pass / ' + $fail + ' FAIL') -ForegroundColor Red }
Write-Host '=================================================='
foreach ($r in $script:Results) {
    if (-not $r.ok) { Write-Host ('  FAILED: ' + $r.id + ' - ' + $r.detail) -ForegroundColor Red }
}
if ($fail -gt 0) { exit 1 } else { exit 0 }
