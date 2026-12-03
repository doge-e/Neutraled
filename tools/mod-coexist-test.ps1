#requires -Version 5.1
# Isolated multi-mod coexistence test (task 35).
# Never touches the real installation: it builds a temporary game root under -Work and deletes it unless -Keep.
param(
    [string]$Exe = '',
    [string]$SourceGame = '',
    [string]$Work = '',
    [switch]$Keep
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
$nl = [string][char]10
if (-not $Exe) { $Exe = Join-Path $PSScriptRoot '..\gui\bin\Release\net9.0-windows\ntl-gui.exe' }
if (-not (Test-Path -LiteralPath $Exe)) { Write-Host ('missing exe: ' + $Exe) -ForegroundColor Red; exit 2 }
if (-not $SourceGame) { $SourceGame = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$srcNeutraled = Join-Path $SourceGame 'Neutraled'
if (-not (Test-Path -LiteralPath (Join-Path $srcNeutraled 'api'))) { Write-Host ('not a Neutraled install: ' + $SourceGame) -ForegroundColor Red; exit 2 }
if (-not $env:DOTNET_ROOT -and (Test-Path -LiteralPath (Join-Path $env:USERPROFILE '.dotnet\shared'))) { $env:DOTNET_ROOT = Join-Path $env:USERPROFILE '.dotnet' }
if (-not $Work) { $Work = Join-Path $env:TEMP ('ntl-mod-coexist-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$script:results = @()
function Check([bool]$ok, [string]$name, [string]$detail) {
    $script:results += [pscustomobject]@{ Pass = $ok; Name = $name; Detail = $detail }
    if ($ok) { Write-Host ('  [PASS] ' + $name + '  ' + $detail) -ForegroundColor Green }
    else { Write-Host ('  [FAIL] ' + $name + '  ' + $detail) -ForegroundColor Red }
}
function Sha([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return '' }
    (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash
}
$orig = Join-Path $srcNeutraled 'backup\chapter1_windows\data.win'
if (-not (Test-Path -LiteralPath $orig)) { Write-Host ('missing original backup: ' + $orig) -ForegroundColor Red; exit 2 }
$game = Join-Path $Work 'game'
if (Test-Path -LiteralPath $game) { Remove-Item -LiteralPath $game -Recurse -Force }
$null = New-Item -ItemType Directory -Path (Join-Path $game 'chapter1_windows') -Force
$null = New-Item -ItemType Directory -Path (Join-Path $game 'Neutraled') -Force
Copy-Item -LiteralPath $orig -Destination (Join-Path $game 'chapter1_windows\data.win')
foreach ($d in @('backup\chapter1_windows', 'Neutraled\backup\chapter1_windows')) {
    $p = Join-Path $game $d
    $null = New-Item -ItemType Directory -Path $p -Force
    Copy-Item -LiteralPath $orig -Destination (Join-Path $p 'data.win')
}
foreach ($item in @('api', 'fonts', 'lang')) { Copy-Item -LiteralPath (Join-Path $srcNeutraled $item) -Destination (Join-Path $game ('Neutraled\' + $item)) -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $srcNeutraled 'baseline.json') -Destination (Join-Path $game 'Neutraled\baseline.json')
Set-Content -LiteralPath (Join-Path $game 'Neutraled\config.json') -Value '{"lang":"zh","base_mod":"","cache_max_mb":4096}' -Encoding UTF8
$modsRoot = Join-Path $game 'Neutraled\mods'
$null = New-Item -ItemType Directory -Path $modsRoot -Force
$live = Join-Path $game 'chapter1_windows\data.win'
$sig = Join-Path $game 'chapter1_windows\.ntl-deploy-chapter1.sig'
$manMods = Join-Path $game 'chapter1_windows\Neutraled\mods.json'
$manScope = Join-Path $game 'chapter1_windows\Neutraled\scope.json'
function New-Mod([string]$dir, [string]$id, [string]$name, [bool]$enabled, [string[]]$deps) {
    $leaf = Join-Path $modsRoot ($dir + '\author\chapter1')
    $null = New-Item -ItemType Directory -Path (Join-Path $leaf 'gml') -Force
    $obj = [ordered]@{ id = $id; name = $name; author = 'author'; version = '1.0.0'; enabled = $enabled }
    if ($deps -and $deps.Count -gt 0) { $obj['dependencies'] = $deps }
    ($obj | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath (Join-Path $leaf 'mod.json') -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $leaf 'gml\main.gml') -Value ('// ' + $id) -Encoding UTF8
    $leaf
}
function Run-Gui([string[]]$a) {
    $out = & $Exe --game $game @a *>&1 | Out-String
    [pscustomobject]@{ Exit = $LASTEXITCODE; Text = $out }
}
function SigLine([int]$n) {
    if (-not (Test-Path -LiteralPath $sig)) { return '' }
    $lines = @(Get-Content -LiteralPath $sig)
    if ($lines.Count -lt $n) { return '' }
    $lines[$n - 1]
}
function ReadManifest([string]$p) { if (Test-Path -LiteralPath $p) { Get-Content -LiteralPath $p -Raw } else { '' } }
Write-Host ('isolated root: ' + $game)

Write-Host ''
Write-Host '[1] one full mod: deploy, signature, manifest'
$null = New-Mod 'aaa-probe' 'probe.aaa' 'ProbeA' $true @()
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$sig1 = SigLine 1
Check ($r.Exit -eq 0) 'single mod: deploy succeeds' ('exit=' + $r.Exit)
# a single mod never prints a load order (SortByDependencies returns early)
Check (Test-Path -LiteralPath $sig) 'single mod: signature written' 'sig'
Check ((ReadManifest $manMods).Contains('probe.aaa')) 'single mod: mods.json lists it' 'manifest'
Check ((ReadManifest $manScope).Contains('chapter1')) 'single mod: scope.json names chapter1' 'scope'

Write-Host ''
Write-Host '[2] unchanged input: idempotent skip'
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Exit -eq 0) -and $r.Text.Contains('[跳过] chapter1')) 'unchanged input: skipped' ('exit=' + $r.Exit)
Check ((SigLine 1) -eq $sig1) 'unchanged input: signature stays' 'sig'

Write-Host ''
Write-Host '[3] runtime manifests deleted: must redeploy instead of skipping forever'
Remove-Item -LiteralPath $manMods -Force
Remove-Item -LiteralPath $manScope -Force
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Exit -eq 0) -and $r.Text.Contains('[重做]')) 'deleted manifests: redeployed' ('exit=' + $r.Exit)
Check ((Test-Path -LiteralPath $manMods) -and (Test-Path -LiteralPath $manScope)) 'deleted manifests: both recreated' 'manifests'
Check ((ReadManifest $manMods).Contains('probe.aaa')) 'deleted manifests: mod list restored' 'manifest'

Write-Host ''
Write-Host '[4] second mod with a stable load order'
$null = New-Mod 'zzz-probe' 'probe.zzz' 'ProbeZ' $true @()
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Exit -eq 0) -and (-not $r.Text.Contains('[跳过] chapter1'))) 'second mod: redeployed' ('exit=' + $r.Exit)
Check ($r.Text.Contains('加载顺序: probe.aaa -> probe.zzz')) 'second mod: order is by id, not directory' 'order'
Check ((ReadManifest $manMods).Contains('probe.zzz')) 'second mod: both listed' 'manifest'
$sigTwo = SigLine 1

Write-Host ''
Write-Host '[5] swapping directory names must not change the order'
Rename-Item -LiteralPath (Join-Path $modsRoot 'aaa-probe') -NewName 'tmp-swap'
Rename-Item -LiteralPath (Join-Path $modsRoot 'zzz-probe') -NewName 'aaa-probe'
Rename-Item -LiteralPath (Join-Path $modsRoot 'tmp-swap') -NewName 'zzz-probe'
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Exit -eq 0) -and $r.Text.Contains('[跳过] chapter1')) 'swapped dirs: same product, so skip is correct' ('exit=' + $r.Exit)
Check ((SigLine 1) -eq $sigTwo) 'swapped dirs: signature unchanged' 'sig'
$rf = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check', '--force')
Check ($rf.Text.Contains('加载顺序: probe.aaa -> probe.zzz')) 'swapped dirs: order still by id after a forced deploy' 'order'

Write-Host ''
Write-Host '[6] enabled mod depends on a disabled mod: auto-enable must reach it'
$leafA = New-Mod 'aaa-probe' 'probe.aaa' 'ProbeA' $true @('probe.zzz')
$leafZ = New-Mod 'zzz-probe' 'probe.zzz' 'ProbeZ' $false @()
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Text.Contains('依赖自动启用')) -and (-not $r.Text.Contains('依赖的 mod 未启用'))) 'disabled dependency: auto-enabled' 'log'
Check ($r.Text.Contains('加载顺序: probe.aaa -> probe.zzz')) 'disabled dependency: both loaded' 'order'
Check ((ReadManifest $manMods).Contains('probe.zzz')) 'disabled dependency: listed at runtime' 'manifest'
Check (($r.Exit -eq 0) -and (-not $r.Text.Contains('[跳过] chapter1'))) 'disabled dependency: redeployed' ('exit=' + $r.Exit)

Write-Host ''
Write-Host '[7] removing a mod invalidates the cached product'
Remove-Item -LiteralPath (Join-Path $modsRoot 'zzz-probe') -Recurse -Force
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Exit -eq 0) -and (-not $r.Text.Contains('[跳过] chapter1'))) 'removed mod: redeployed' ('exit=' + $r.Exit)
Check (-not (ReadManifest $manMods).Contains('probe.zzz')) 'removed mod: gone from the runtime list' 'manifest'
Check ((SigLine 1) -ne $sigTwo) 'removed mod: signature changed' 'sig'


Write-Host ''
Write-Host '[8] an edit that keeps size AND mtime still invalidates the deploy (task 40)'
# A sync tool that restores timestamps (robocopy /COPY:DAT, git checkout, archive extraction) can change a
# script without changing its length or its mtime. size+timestamp alone reports "content unchanged" and the
# old script keeps running, so the signature now carries a content hash for small files.
$gml = Join-Path $modsRoot 'aaa-probe\author\chapter1\gml\main.gml'
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check ($r.Text.Contains('[跳过] chapter1')) 'same-size edit: the unchanged baseline is skipped first' 'baseline skip'
$sigBefore = SigLine 1
$mtime = (Get-Item $gml).LastWriteTimeUtc
Start-Sleep -Milliseconds 1100
$bytes = [IO.File]::ReadAllBytes($gml)
$text = [Text.Encoding]::UTF8.GetString($bytes)
$edited = $text.Replace('probe.aaa', 'probe.bbb')
Check ($edited.Length -eq $text.Length) 'same-size edit: the replacement keeps the byte length' 'length'
[IO.File]::WriteAllBytes($gml, [Text.Encoding]::UTF8.GetBytes($edited))
(Get-Item $gml).LastWriteTimeUtc = $mtime
Check (((Get-Item $gml).Length -eq $bytes.Length) -and ((Get-Item $gml).LastWriteTimeUtc -eq $mtime)) 'same-size edit: size and mtime are identical to before' 'fixture'
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
$sigAfter = SigLine 1
Check ($sigAfter -ne $sigBefore) 'same-size edit: the signature notices the new content' ('sig ' + $sigBefore.Substring(0, 8) + ' -> ' + $sigAfter.Substring(0, 8))
Check (($r.Exit -eq 0) -and (-not $r.Text.Contains('[跳过] chapter1'))) 'same-size edit: the deploy is redone, not skipped' ('exit=' + $r.Exit)
$r = Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check')
Check (($r.Exit -eq 0) -and $r.Text.Contains('[跳过] chapter1') -and ((SigLine 1) -eq $sigAfter)) 'same-size edit: the next unchanged deploy skips again (no permanent churn)' 'idempotent after edit'

$fail = @($script:results | Where-Object { -not $_.Pass })
Write-Host ''
Write-Host ('===== ' + $script:results.Count + ' checks, ' + $fail.Count + ' failed =====')
if ($fail.Count -gt 0) {
    foreach ($f in $fail) { Write-Host ('  FAILED: ' + $f.Name + '  ' + $f.Detail) -ForegroundColor Red }
    Write-Host ('MOD-COEXIST FAIL (' + $fail.Count + '/' + $script:results.Count + ')')
    exit 1
}
if (-not $Keep) {
    try { Remove-Item -LiteralPath $Work -Recurse -Force } catch { }
    Write-Host '  (temporary root removed; use -Keep to inspect it)'
}
else { Write-Host ('  temporary root kept: ' + $Work) }
Write-Host ('MOD-COEXIST PASS (' + $script:results.Count + ' checks)')
exit 0