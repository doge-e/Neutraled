#requires -Version 5.1
# SpriteImport determinism (task 41). Builds a temporary game root under -Work; never touches the real install.
# Checks: same input -> identical product bytes, mult-frame/shared-page/large frames import correctly, content change
# and mod removal show up, and the product carries no dead ntl_page_/ntl_tpi_ strings.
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
if (-not $Work) { $Work = Join-Path $env:TEMP ('ntl-sprite-det-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$script:results = @()
function Check([bool]$ok, [string]$name, [string]$detail) {
    $script:results += [pscustomobject]@{ Pass = $ok; Name = $name; Detail = $detail }
    if ($ok) { Write-Host ('  [PASS] ' + $name + '  ' + $detail) -ForegroundColor Green }
    else { Write-Host ('  [FAIL] ' + $name + '  ' + $detail) -ForegroundColor Red }
}
function Sha([string]$p) { if (-not (Test-Path -LiteralPath $p)) { return '' }; (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash }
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
Add-Type -AssemblyName System.Drawing
function New-Png([string]$path, [int]$w, [int]$h, [string]$html) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $gr = [System.Drawing.Graphics]::FromImage($bmp)
    $gr.Clear([System.Drawing.ColorTranslator]::FromHtml($html))
    $gr.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}
# $specs: array of @{ Name; Width; Height; Frames = @( @{ File; W; H; Color } ) }
function New-SpriteMod([string]$dir, [string]$id, [object[]]$specs) {
    $leaf = Join-Path $modsRoot ($dir + '\author\chapter1')
    $sprites = Join-Path $leaf 'sprites'
    $null = New-Item -ItemType Directory -Path (Join-Path $leaf 'gml') -Force
    $null = New-Item -ItemType Directory -Path $sprites -Force
    $obj = [ordered]@{ id = $id; name = $id; author = 'author'; version = '1.0.0'; enabled = $true }
    ($obj | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath (Join-Path $leaf 'mod.json') -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $leaf 'gml\main.gml') -Value ('// ' + $id) -Encoding UTF8
    foreach ($s in $specs) {
        $frames = @()
        $i = 0
        foreach ($f in $s.Frames) {
            New-Png (Join-Path $sprites $f.File) $f.W $f.H $f.Color
            $frames += [ordered]@{ file = $f.File; targetX = 0; targetY = 0 }
            $i++
        }
        $def = [ordered]@{ name = $s.Name; width = $s.Width; height = $s.Height; frames = $frames }
        ($def | ConvertTo-Json -Depth 5) | Set-Content -LiteralPath (Join-Path $sprites ($s.Name + '.json')) -Encoding UTF8
    }
}
function Run-Gui([string[]]$a) {
    $out = & $Exe --game $game @a *>&1 | Out-String
    [pscustomobject]@{ Exit = $LASTEXITCODE; Text = $out }
}
function Deploy { Run-Gui @('--deploy', '--chapter', 'chapter1', '--no-root', '--no-update-check', '--force') }
function ProductText { [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($live)) }
function SpriteLine([string]$name) {
    $r = Run-Gui @('--chapter', 'chapter1', '--listsprites', $name)
    return $r.Text
}
function CountMatches([string]$text, [string]$name) {
    $m = [regex]::Match($text, '共\s+(\d+)\s+个匹配')
    if ($m.Success) { return [int]$m.Groups[1].Value }
    if ($text.Contains($name) -and $text.Contains('帧=')) { return 1 }
    return 0
}
Write-Host ('isolated root: ' + $game)

Write-Host ''
Write-Host '[1] one single-frame sprite: two deploys are byte-identical, no dead page/TPI names'
New-SpriteMod 'aaa-spr' 'probe.aaa' @(@{ Name = 'spr_probe_one'; Width = 16; Height = 16; Frames = @(@{ File = 'frame0.png'; W = 16; H = 16; Color = '#FF0000' }) })
$r = Deploy
Check ($r.Exit -eq 0) 'single-frame: deploy succeeds' ('exit=' + $r.Exit)
$sha1 = Sha $live
$r = Deploy
Check ($r.Exit -eq 0) 'single-frame: repeated deploy succeeds' ('exit=' + $r.Exit)
Check ($sha1 -eq (Sha $live)) 'single-frame: same input gives identical product bytes' ('sha=' + $sha1.Substring(0, 16))
$txt = ProductText
Check (-not $txt.Contains('ntl_page_')) 'product has no dead ntl_page_ strings' ''
Check (-not $txt.Contains('ntl_tpi_')) 'product has no dead ntl_tpi_ strings' ''
$line = SpriteLine 'spr_probe_one'
Check ((CountMatches $line 'spr_probe_one') -eq 1) 'single-frame: sprite is in the product' ''
Check ($line.Contains('16x16')) 'single-frame: sprite size is 16x16' ''
Check ($line.Contains('帧=1')) 'single-frame: one frame' ''

Write-Host ''
Write-Host '[2] multi-frame sprites, a shared page, different sizes'
New-SpriteMod 'bbb-spr2' 'probe.bbb' @(
    @{ Name = 'spr_shared'; Width = 16; Height = 16; Frames = @(@{ File = 'shared0.png'; W = 16; H = 16; Color = '#00FF00' }) },
    @{ Name = 'spr_second'; Width = 8; Height = 8; Frames = @(@{ File = 'second0.png'; W = 8; H = 8; Color = '#0000FF' }) })
New-SpriteMod 'ccc-multi' 'probe.ccc' @(@{ Name = 'spr_multi'; Width = 16; Height = 20; Frames = @(
    @{ File = 'm0.png'; W = 8; H = 8; Color = '#FFFF00' },
    @{ File = 'm1.png'; W = 12; H = 20; Color = '#FF00FF' },
    @{ File = 'm2.png'; W = 16; H = 16; Color = '#00FFFF' }) })
$r = Deploy
Check ($r.Exit -eq 0) 'multi: deploy succeeds' ('exit=' + $r.Exit)
$shaMulti = Sha $live
$shared = SpriteLine 'spr_shared'
$second = SpriteLine 'spr_second'
$multi = SpriteLine 'spr_multi'
Check ((CountMatches $shared 'spr_shared') -eq 1) 'multi: shared-page sprite is in the product' ''
Check ($shared.Contains('16x16')) 'multi: shared-page sprite is 16x16' ''
Check ($second.Contains('8x8')) 'multi: small sprite is 8x8' ''
Check ((CountMatches $multi 'spr_multi') -eq 1) 'multi: three-frame sprite is in the product' ''
Check ($multi.Contains('16x20')) 'multi: three-frame sprite is 16x20' ''
Check ($multi.Contains('帧=3')) 'multi: three-frame sprite keeps all frames' ''
$r = Deploy
Check (($r.Exit -eq 0) -and ((Sha $live) -eq $shaMulti)) 'multi: repeated deploy is byte-identical' ('sha=' + $shaMulti.Substring(0, 16))

Write-Host ''
Write-Host '[3] changed pixels change the product'
New-Png (Join-Path $modsRoot 'aaa-spr\author\chapter1\sprites\frame0.png') 16 16 '#880000'
$r = Deploy
Check ($r.Exit -eq 0) 'content change: deploy succeeds' ('exit=' + $r.Exit)
Check ((Sha $live) -ne $shaMulti) 'content change: product bytes change' ''

Write-Host ''
Write-Host '[4] removing a sprite mod removes its sprite'
Remove-Item -LiteralPath (Join-Path $modsRoot 'ccc-multi') -Recurse -Force
$r = Deploy
Check ($r.Exit -eq 0) 'mod removal: deploy succeeds' ('exit=' + $r.Exit)
$gone = SpriteLine 'spr_multi'
Check ((CountMatches $gone 'spr_multi') -eq 0) 'mod removal: sprite is gone' ''
$still = SpriteLine 'spr_probe_one'
Check ((CountMatches $still 'spr_probe_one') -eq 1) 'mod removal: other sprites stay' ''

$pass = @($script:results | Where-Object { $_.Pass }).Count
$total = $script:results.Count
Write-Host ''
Write-Host ('===== ' + $total + ' checks, ' + ($total - $pass) + ' failed =====')
if (-not $Keep) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
if ($pass -eq $total) { Write-Host ('SPRITE-DET PASS (' + $total + ' checks)') -ForegroundColor Green; exit 0 }
Write-Host ('SPRITE-DET FAIL (' + ($total - $pass) + '/' + $total + ')') -ForegroundColor Red
exit 1