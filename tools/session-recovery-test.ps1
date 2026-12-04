#Requires -Version 5.1
<#
  Deploy-session recovery + interruption consistency test (task 34).

  Runs entirely inside a throw-away game root under $env:TEMP (never the real install):
    S1  --launch records a session (root + chapter1) and writes both products
    S2  --restore-session --dry-run writes nothing
    S3  a real --restore-session restores both live files, removes sig/mods/scope, ends the session
    S4  a second --restore-session exits 4 (no session)
    S5  an empty session is deleted instead of lingering forever
    S6  a corrupt session file is reported as corrupt (not "does not exist")
    S7  a deploy killed while writing leaves no wrong state: live untouched, no sig, tep file present
    S8  the next deploy recovers from that state
    S9  a skipped deploy sweeps the stale temp file
    S10 restore still works when live was deleted
    S11 a locked live file makes restore fail cleanly and keeps the session for a retry
    S12 a locked signature file is reported instead of failing silently
    S13 a locked live during --restore-chapter fails with the file and the usual causes (no stack trace)
    S14 the same failure in --json still emits a parseable payload
    S15 a partially failed --restore-chapter all names the failed chapters and suggests how to retry

  Usage: powershell -ExecutionPolicy Bypass -File tools\session-recovery-test.ps1 [-Exe <ntl-gui.exe>] [-SourceGame <game root>] [-Work <dir>] [-Keep]
#>
param(
    [string]$Exe = '',
    [string]$SourceGame = '',
    [string]$Work = '',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'

# The builder always writes UTF-8; without this the parent uses the OEM code page
# when it decodes the redirected child output, and every Chinese assertion fails.
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

if (-not $env:DOTNET_ROOT) {
    $cand = Join-Path $env:USERPROFILE '.dotnet'
    if (Test-Path (Join-Path $cand 'shared')) { $env:DOTNET_ROOT = $cand }
}

$repo = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.exe' }
if (-not $SourceGame) { $SourceGame = Split-Path $repo -Parent }
if (-not (Test-Path $Exe)) { Write-Host "MISSING exe: $Exe"; exit 2 }

$srcNeutraled = Join-Path $SourceGame 'Neutraled'
$vanRoot = Join-Path $srcNeutraled 'backup\data.win'
$vanCh1 = Join-Path $srcNeutraled 'backup\chapter1_windows\data.win'
if (-not (Test-Path $vanRoot) -or -not (Test-Path $vanCh1)) {
    Write-Host "MISSING vanilla backups under $srcNeutraled\backup"
    exit 2
}

$nl = [string][char]10
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if (-not $Work) { $Work = Join-Path $env:TEMP ("ntl-session-rec-" + $stamp) }
New-Item -ItemType Directory -Path $Work -Force | Out-Null
$g = Join-Path $Work 'game'

$script:pass = 0
$script:fail = 0
function Check([bool]$ok, [string]$label) {
    if ($ok) { $script:pass++; Write-Host "PASS $label" }
    else { $script:fail++; Write-Host "FAIL $label" }
}
function Note([string]$text) { Write-Host "NOTE $text" }
function Sha([string]$path) {
    if (-not (Test-Path $path)) { return '' }
    return (Get-FileHash $path -Algorithm SHA256).Hash.ToLower()
}
function SessionPath { Join-Path $g 'Neutraled\deploy-session.json' }
function SigPath([string]$chapter) {
    if ($chapter -eq 'root') { return (Join-Path $g '.ntl-deploy-root.sig') }
    return (Join-Path $g ("chapter1_windows\.ntl-deploy-" + $chapter + ".sig"))
}
function LivePath([string]$chapter) {
    if ($chapter -eq 'root') { return (Join-Path $g 'data.win') }
    return (Join-Path $g 'chapter1_windows\data.win')
}
function ManifestPath([string]$chapter, [string]$name) {
    if ($chapter -eq 'root') { return (Join-Path $g ("Neutraled\" + $name)) }
    return (Join-Path $g ("chapter1_windows\Neutraled\" + $name))
}
function Run-Gui([string[]]$cmdArgs) {
    # Out-String wraps at the console width, which folded long JSON payloads (S14) into unparseable fragments.
    $text = (& $Exe --game $g @cmdArgs 2>&1 | Out-String -Width 4096)
    return [pscustomobject]@{ Exit = $LASTEXITCODE; Text = $text }
}

function New-GameRoot {
    if (Test-Path $g) { Remove-Item $g -Recurse -Force }
    New-Item -ItemType Directory -Path $g -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $g 'chapter1_windows') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $g 'backup\chapter1_windows') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $g 'Neutraled\backup\chapter1_windows') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $g 'Neutraled\mods') -Force | Out-Null
    # live + the four backups --launch needs (root and chapter1, canonical and mirror)
    Copy-Item $vanCh1 (Join-Path $g 'chapter1_windows\data.win') -Force
    Copy-Item $vanCh1 (Join-Path $g 'backup\chapter1_windows\data.win') -Force
    Copy-Item $vanCh1 (Join-Path $g 'Neutraled\backup\chapter1_windows\data.win') -Force
    Copy-Item $vanRoot (Join-Path $g 'data.win') -Force
    Copy-Item $vanRoot (Join-Path $g 'backup\data.win') -Force
    Copy-Item $vanRoot (Join-Path $g 'Neutraled\backup\data.win') -Force
    Copy-Item (Join-Path $srcNeutraled 'api') (Join-Path $g 'Neutraled\api') -Recurse -Force
    foreach ($d in @('fonts', 'lang')) {
        $s = Join-Path $srcNeutraled $d
        if (Test-Path $s) { Copy-Item $s (Join-Path $g ("Neutraled\" + $d)) -Recurse -Force }
    }
    Copy-Item (Join-Path $srcNeutraled 'baseline.json') (Join-Path $g 'Neutraled\baseline.json') -Force
    [IO.File]::WriteAllText((Join-Path $g 'Neutraled\config.json'), '{"lang":"zh","base_mod":"","cache_max_mb":4096}', (New-Object System.Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText((Join-Path $g 'user_note.txt'), 'keep me', (New-Object System.Text.UTF8Encoding($false)))
    New-Item -ItemType Directory -Path (Join-Path $g 'chapter2_windows') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $g 'chapter2_windows\data.win'), 'ch2-live-marker', (New-Object System.Text.UTF8Encoding($false)))
}

function Remove-Ledger {
    foreach ($c in @('root', 'chapter1')) {
        $sig = SigPath $c
        if (Test-Path $sig) { Remove-Item $sig -Force }
        foreach ($n in @('mods.json', 'scope.json')) {
            $m = ManifestPath $c $n
            if (Test-Path $m) { Remove-Item $m -Force }
        }
    }
    $s = SessionPath
    if (Test-Path $s) { Remove-Item $s -Force }
}

function Kill-MidWrite([int]$timeoutSec = 45) {
    $live = LivePath 'root'
    $tmp = $live + '.ntl-tmp'
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
    $p = Start-Process -FilePath $Exe -ArgumentList @('--game', $g, '--deploy', '--chapter', 'root', '--no-root', '--no-update-check') -PassThru -WindowStyle Hidden
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $hit = $false
    while ($sw.Elapsed.TotalSeconds -lt $timeoutSec) {
        if (Test-Path $tmp) { $hit = $true; break }
        if ($p.HasExited) { break }
        Start-Sleep -Milliseconds 25
    }
    if ($hit) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 600
    return $hit
}

Write-Host "== session recovery test =="
Write-Host "exe    : $Exe"
Write-Host "source : $SourceGame"
Write-Host "work   : $Work"
Write-Host "vanilla: root $($vanRoot | Split-Path -Leaf) / ch1 $($vanCh1 | Split-Path -Leaf)"
$vanRootSha = Sha $vanRoot
$vanCh1Sha = Sha $vanCh1

try {
    # ── S1: --launch records a session and writes both products ─────────────────────────
    New-GameRoot
    $r = Run-Gui @('--launch', 'chapter1', '--no-start', '--no-update-check')
    Check ($r.Exit -eq 0) "S1: --launch chapter1 exits 0 (got $($r.Exit))"
    $sp = SessionPath
    Check (Test-Path $sp) "S1: deploy-session.json exists after --launch"
    $sess = $null
    if (Test-Path $sp) { $sess = (Get-Content $sp -Raw) | ConvertFrom-Json }
    $chapters = @()
    if ($sess) { $chapters = @($sess.Chapters) }
    Check (($chapters -join '/') -eq 'root/chapter1') "S1: the session records root/chapter1 (got $($chapters -join '/'))"
    Check ((Test-Path (SigPath 'root')) -and (Test-Path (SigPath 'chapter1'))) "S1: both .ntl-deploy sig files exist"
    Check ((Test-Path (ManifestPath 'root' 'mods.json')) -and (Test-Path (ManifestPath 'chapter1' 'scope.json'))) "S1: runtime manifests (mods.json/scope.json) exist"
    Check (((Sha (LivePath 'root')) -ne $vanRootSha) -and ((Sha (LivePath 'chapter1')) -ne $vanCh1Sha)) "S1: both live files are the deployed product, not vanilla"

    # ── S2: dry run writes nothing ──────────────────────────────────────────────────────
    $liveRootBefore = Sha (LivePath 'root')
    $liveCh1Before = Sha (LivePath 'chapter1')
    $r = Run-Gui @('--restore-session', '--dry-run')
    Check ($r.Exit -eq 0) "S2: --restore-session --dry-run exits 0 (got $($r.Exit))"
    Check ($r.Text.Contains('预演')) "S2: the dry run says it is a preview"
    Check (((Sha (LivePath 'root')) -eq $liveRootBefore) -and ((Sha (LivePath 'chapter1')) -eq $liveCh1Before)) "S2: a dry run leaves both live files untouched"
    Check ((Test-Path (SigPath 'root')) -and (Test-Path (SigPath 'chapter1')) -and (Test-Path $sp)) "S2: a dry run keeps the sig files and the session"

    # ── S3: real restore ───────────────────────────────────────────────────────────────
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 0) "S3: --restore-session exits 0 (got $($r.Exit))"
    Check (((Sha (LivePath 'root')) -eq $vanRootSha) -and ((Sha (LivePath 'chapter1')) -eq $vanCh1Sha)) "S3: both live files are back to vanilla"
    Check (-not (Test-Path (SigPath 'root')) -and -not (Test-Path (SigPath 'chapter1'))) "S3: both deploy signatures are removed"
    Check (-not (Test-Path (ManifestPath 'root' 'mods.json')) -and -not (Test-Path (ManifestPath 'chapter1' 'scope.json'))) "S3: runtime manifests are removed"
    Check (-not (Test-Path $sp)) "S3: the session file is deleted after a successful restore"
    Check ([IO.File]::ReadAllText((Join-Path $g 'user_note.txt')) -eq 'keep me') "S3: a file outside the session is untouched (user_note.txt)"
    Check ([IO.File]::ReadAllText((Join-Path $g 'chapter2_windows\data.win')) -eq 'ch2-live-marker') "S3: a chapter outside the session is untouched (chapter2_windows)"

    # ── S4: idempotent second restore ──────────────────────────────────────────────────
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 4) "S4: a second --restore-session exits 4 (no session; got $($r.Exit))"

    # ── S5: empty session is cleared ───────────────────────────────────────────────────
    Remove-Ledger
    [IO.File]::WriteAllText($sp, '{"Version":1,"Id":"empty","StartedAtUtc":"2026-12-03T00:00:00Z","Launch":"","Chapters":[]}')
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 0) "S5: an empty session exits 0 (got $($r.Exit))"
    Check ($r.Text.Contains('会话文件已删除')) "S5: an empty session is reported as deleted"
    Check (-not (Test-Path $sp)) "S5: the empty session file does not linger"
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 4) "S5: rerunning after the empty session was cleared exits 4 (got $($r.Exit))"

    # ── S6: corrupt session is reported as corrupt ────────────────────────────────────
    [IO.File]::WriteAllText($sp, '{ this is not json ')
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 4) "S6: a corrupt session exits 4 (got $($r.Exit))"
    Check ($r.Text.Contains('损坏')) "S6: a corrupt session is called corrupt"
    Check (-not $r.Text.Contains('不存在')) "S6: a corrupt session is not misreported as a missing file"
    Check (Test-Path $sp) "S6: the corrupt session file is kept for the user to inspect"
    Remove-Ledger

    # ── S7: kill during the write ─────────────────────────────────────────────────────
    $hit = $false
    for ($i = 0; $i -lt 3 -and -not $hit; $i++) {
        Remove-Ledger
        Copy-Item $vanRoot (LivePath 'root') -Force
        $hit = Kill-MidWrite
    }
    Check $hit "S7: the deploy was killed while the temp product existed"
    $tmp = (LivePath 'root') + '.ntl-tmp'
    Check (Test-Path $tmp) "S7: the killed deploy leaves its temp file behind (nothing else can clean it)"
    Check (-not (Test-Path (SigPath 'root'))) "S7: no signature is written for the half-finished product"
    Check (((Sha (LivePath 'root')) -eq $vanRootSha)) "S7: live is still vanilla after the kill (no half-written product)"
    $r = Run-Gui @('--deploy-state', '--json')
    $line = ($r.Text -split $nl) | Where-Object { $_.TrimStart().StartsWith('{') } | Select-Object -Last 1
    $ok = $false
    if ($line) {
        $j = $line | ConvertFrom-Json
        $rootSlot = @($j.slots) | Where-Object { $_.slot -eq 'root' } | Select-Object -First 1
        if ($rootSlot) { $ok = ($rootSlot.state -eq 'baseline') }
    }
    Check $ok "S7: --deploy-state reports root as baseline, not as a deployed product"

    # ── S8: the next deploy recovers ─────────────────────────────────────────────────
    $r = Run-Gui @('--deploy', '--chapter', 'root', '--no-root', '--no-update-check')
    Check ($r.Exit -eq 0) "S8: the deploy after a kill exits 0 (got $($r.Exit))"
    Check (((Sha (LivePath 'root')) -ne $vanRootSha) -and (Test-Path (SigPath 'root'))) "S8: the retry writes the product and its signature"
    Check (-not (Test-Path $tmp)) "S8: the leftover temp file is gone after the retry"

    # ── S9: a skipped deploy sweeps the stale temp file ───────────────────────────────
    $before = Sha (LivePath 'root')
    [IO.File]::WriteAllText($tmp, 'stale junk')
    $r = Run-Gui @('--deploy', '--chapter', 'root', '--no-root', '--no-update-check')
    Check ($r.Exit -eq 0) "S9: a skipped deploy exits 0 (got $($r.Exit))"
    Check ($r.Text.Contains('[跳过]') -and $r.Text.Contains('root')) "S9: the deploy is actually skipped"
    Check ($r.Text.Contains('[清理]')) "S9: the stale temp file is reported as cleaned"
    Check ((-not (Test-Path $tmp)) -and ((Sha (LivePath 'root')) -eq $before)) "S9: the temp file is deleted and live is not rewritten"

    # ── S10: restore when live was deleted ────────────────────────────────────────────
    Remove-Ledger
    $r = Run-Gui @('--launch', 'chapter1', '--no-start', '--no-update-check')
    Check ($r.Exit -eq 0) "S10: --launch exits 0 before the live file is deleted (got $($r.Exit))"
    Remove-Item (LivePath 'root') -Force
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 0) "S10: restoring a deleted live file exits 0 (got $($r.Exit))"
    Check (Test-Path (LivePath 'root')) "S10: the deleted live file is recreated"
    Check (((Sha (LivePath 'root')) -eq $vanRootSha) -and ((Sha (LivePath 'chapter1')) -eq $vanCh1Sha)) "S10: both live files end up vanilla"
    Check (-not (Test-Path $sp)) "S10: the session ends after the restore"

    # ── S11: locked live keeps the session and fails cleanly ──────────────────────────
    $r = Run-Gui @('--launch', 'chapter1', '--no-start', '--no-update-check')
    Check ($r.Exit -eq 0) "S11: --launch exits 0 before the lock test (got $($r.Exit))"
    $deployedRoot = Sha (LivePath 'root')
    $fs = [IO.File]::Open((LivePath 'root'), 'Open', 'Read', 'Read')
    $r = Run-Gui @('--restore-session')
    $fs.Close()
    $fs.Dispose()
    Check ($r.Exit -eq 3) "S11: a locked live file makes restore exit 3 (got $($r.Exit))"
    Check ($r.Text.Contains('root') -and $r.Text.Contains('失败')) "S11: the error names the target that failed"
    Check (Test-Path $sp) "S11: the session is kept so the restore can be retried"
    Check (((Sha (LivePath 'root')) -eq $deployedRoot)) "S11: the failed restore leaves the locked live file as it was"
    $r = Run-Gui @('--restore-session')
    Check ($r.Exit -eq 0) "S11: the retry after unlocking exits 0 (got $($r.Exit))"
    Check (((Sha (LivePath 'root')) -eq $vanRootSha) -and (-not (Test-Path $sp))) "S11: the retry restores live and ends the session"

    # ── S12: a locked signature is reported ───────────────────────────────────────────
    $r = Run-Gui @('--deploy', '--chapter', 'root', '--no-root', '--no-update-check')
    Check ($r.Exit -eq 0) "S12: the first deploy exits 0 (got $($r.Exit))"
    $sigBefore = Get-Content (SigPath 'root') -Raw
    Copy-Item $vanRoot (LivePath 'root') -Force
    $fs = [IO.File]::Open((SigPath 'root'), 'Open', 'Read', 'Read')
    $r = Run-Gui @('--deploy', '--chapter', 'root', '--no-root', '--no-update-check')
    $fs.Close()
    $fs.Dispose()
    Check ($r.Exit -eq 0) "S12: the redeploy still exits 0 when the signature is locked (got $($r.Exit))"
    Check ($r.Text.Contains('写部署签名失败')) "S12: a locked signature file is reported instead of failing silently"
    Check ((Get-Content (SigPath 'root') -Raw) -eq $sigBefore) "S12: the signature file is unchanged after the failure"

    # ── S13: a locked live during a per-chapter restore fails cleanly ─────────────────
    $r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
    Check ($r.Exit -eq 0) "S13: chapter1 deploy before the lock test exits 0 (got $($r.Exit))"
    $deployedCh1 = Sha (LivePath 'chapter1')
    $fs = [IO.File]::Open((LivePath 'chapter1'), 'Open', 'Read', 'Read')
    $r = Run-Gui @('--restore-chapter', 'chapter1')
    $fs.Close()
    $fs.Dispose()
    Check ($r.Exit -eq 3) "S13: --restore-chapter on a locked live exits 3 (got $($r.Exit))"
    Check ($r.Text.Contains('[错误] 还原 data.win 失败')) "S13: the failed step is named (data.win)"
    Check ($r.Text.Contains('常见原因')) "S13: the error suggests the usual causes"
    Check (-not ($r.Text -match 'at Neutraled\.Builder')) "S13: no .NET stack trace is printed"
    Check ((Sha (LivePath 'chapter1')) -eq $deployedCh1) "S13: the failed restore leaves live as it was"
    Check (Test-Path (SigPath 'chapter1')) "S13: the signature survives the failure (a retry stays possible)"
    $r = Run-Gui @('--restore-chapter', 'chapter1')
    Check ($r.Exit -eq 0) "S13: the retry after unlocking exits 0 (got $($r.Exit))"
    Check (((Sha (LivePath 'chapter1')) -eq $vanCh1Sha) -and (-not (Test-Path (SigPath 'chapter1')))) "S13: the retry restores chapter1 and removes its signature"

    # ── S14: a locked live during a JSON restore still emits parseable JSON ───────────
    $r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
    Check ($r.Exit -eq 0) "S14: chapter1 deploy before the JSON test exits 0 (got $($r.Exit))"
    $fs = [IO.File]::Open((LivePath 'chapter1'), 'Open', 'Read', 'Read')
    $rj = Run-Gui @('--restore-chapter', 'chapter1', '--json')
    $fs.Close()
    $fs.Dispose()
    Check ($rj.Exit -eq 1) "S14: a failed JSON restore exits 1 (got $($rj.Exit))"
    # The payload is pretty-printed (several lines start with '{'), so take the whole object between
    # the first '{' and the last '}' instead of a single line.
    $i = $rj.Text.IndexOf('{')
    $jEnd = $rj.Text.LastIndexOf('}')
    $jsonText = ''
    if ($i -ge 0 -and $jEnd -gt $i) { $jsonText = $rj.Text.Substring($i, $jEnd - $i + 1) }
    $parsed = $false
    $msg = ''
    if ($jsonText) {
        try { $j = $jsonText | ConvertFrom-Json; $parsed = ($j.ok -eq $false); $msg = [string](@($j.failed)[0].message) } catch { }
    }
    Check $parsed "S14: the JSON payload is still emitted and reports ok=false"
    Check ($msg.Contains('[错误]')) "S14: the failed chapter carries a readable message"
    Check (-not ($rj.Text -match 'at Neutraled\.Builder')) "S14: no .NET stack trace in the JSON path"
    $r = Run-Gui @('--restore-chapter', 'chapter1')
    Check ($r.Exit -eq 0) "S14: cleanup restore exits 0 (got $($r.Exit))"

    # ── S15: a partially failed batch names the chapters that did not come back ────────
    $r = Run-Gui @('--restore-chapter', 'all', '--dry-run')
    Check ($r.Exit -ne 0) "S15: a batch with missing chapters exits non-zero (got $($r.Exit))"
    Check ($r.Text.Contains('还原完成:')) "S15: the batch still prints its completion line"
    Check ($r.Text.Contains('[失败]') -and $r.Text.Contains('章没有还原')) "S15: the summary names the failed chapters"
    Check ($r.Text.Contains('chapter2')) "S15: chapter2 (no backup in this fixture) is listed as failed"
    Check ($r.Text.Contains('常见原因')) "S15: the summary suggests the usual causes"
    Check ($r.Text.Contains('--dry-run')) "S15: the dry-run summary says to rerun without --dry-run"
}
finally {
    if (-not $Keep) {
        if (Test-Path $Work) { Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue }
    } else {
        Write-Host "kept: $Work"
    }
}

if ($script:fail -eq 0) {
    Write-Host "SESSION-RECOVERY PASS ($($script:pass) checks)"
    exit 0
}
Write-Host "SESSION-RECOVERY FAIL ($($script:fail)/$($script:pass + $script:fail) checks)"
exit 1
