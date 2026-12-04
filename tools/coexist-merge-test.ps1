param(
    [string]$Exe = '',
    [string]$SourceGame = '',
    [string]$Work = '',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.exe'
}
if ([string]::IsNullOrWhiteSpace($SourceGame)) {
    $SourceGame = Split-Path -Parent $repo
}
if ([string]::IsNullOrWhiteSpace($Work)) {
    $Work = Join-Path $env:TEMP ('ntl-coexist-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
if (-not (Test-Path -LiteralPath $Exe)) { Write-Host "missing exe: $Exe"; exit 2 }
if ([string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) {
    $candidate = Join-Path $env:USERPROFILE '.dotnet'
    if (Test-Path -LiteralPath (Join-Path $candidate 'shared')) { $env:DOTNET_ROOT = $candidate }
}

$nl = [string][char]10
$utf8 = New-Object System.Text.UTF8Encoding($false)

$wholeSource = Join-Path $SourceGame 'Neutraled\backup\chapter1_windows\data.win'
if (-not (Test-Path -LiteralPath $wholeSource)) { $wholeSource = Join-Path $SourceGame 'backup\chapter1_windows\data.win' }
if (-not (Test-Path -LiteralPath $wholeSource)) { Write-Host "missing pristine chapter1: $wholeSource"; exit 2 }

$checks = 0
$failed = 0
function Check([bool]$ok, [string]$label) {
    $script:checks++
    if ($ok) { Write-Host ("PASS " + $label) } else { $script:failed++; Write-Host ("FAIL " + $label) }
}
function Note([string]$text) { Write-Host ("NOTE " + $text) }
function Sha([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return 'missing' }
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
}
function WriteText([string]$path, [string]$text) {
    $null = New-Item -ItemType Directory -Path (Split-Path $path -Parent) -Force
    [System.IO.File]::WriteAllText($path, $text, $utf8)
}
function JsonId([string]$id) { return ([char]34 + $id + [char]34) }

$game = Join-Path $Work 'game'
$mods = Join-Path $game 'Neutraled\mods'
$live = Join-Path $game 'chapter1_windows\data.win'
$sig = Join-Path $game 'chapter1_windows\.ntl-deploy-chapter1.sig'
$tmp = $live + '.ntl-tmp'
$entry = 'gml_Object_obj_initializer2_Create_0'

try {
    Write-Host ("WORK " + $game)

    $null = New-Item -ItemType Directory -Path (Split-Path $live -Parent) -Force
    $null = New-Item -ItemType Directory -Path (Join-Path $game 'backup\chapter1_windows') -Force
    $null = New-Item -ItemType Directory -Path (Join-Path $game 'Neutraled\backup\chapter1_windows') -Force
    $null = New-Item -ItemType Directory -Path $mods -Force
    Copy-Item -LiteralPath $wholeSource -Destination $live -Force
    Copy-Item -LiteralPath $wholeSource -Destination (Join-Path $game 'backup\chapter1_windows\data.win') -Force
    Copy-Item -LiteralPath $wholeSource -Destination (Join-Path $game 'Neutraled\backup\chapter1_windows\data.win') -Force
    foreach ($sub in @('api', 'fonts', 'lang')) {
        $from = Join-Path $SourceGame ('Neutraled\' + $sub)
        if (Test-Path -LiteralPath $from) { Copy-Item -LiteralPath $from -Destination (Join-Path $game ('Neutraled\' + $sub)) -Recurse -Force }
    }
    $ledger = Join-Path $SourceGame 'Neutraled\baseline.json'
    if (Test-Path -LiteralPath $ledger) { Copy-Item -LiteralPath $ledger -Destination (Join-Path $game 'Neutraled\baseline.json') -Force }
    WriteText (Join-Path $game 'Neutraled\config.json') ('{' + (JsonId 'lang') + ':' + (JsonId 'zh') + ',' + (JsonId 'base_mod') + ':' + (JsonId '') + ',' + (JsonId 'cache_max_mb') + ':4096}')

    $missingApi = -not (Test-Path -LiteralPath (Join-Path $game 'Neutraled\api'))
    if ($missingApi) { Note 'api directory missing; deploy would fail' }

    function New-Whole([string]$id) {
        $dir = Join-Path $mods ($id + '\probe\chapter1')
        $mj = '{' + (JsonId 'id') + ':' + (JsonId $id) + ',' + (JsonId 'name') + ':' + (JsonId $id) + ',' + (JsonId 'enabled') + ':true,' + (JsonId 'references') + ':{' + (JsonId 'assets') + ':' + (JsonId 'inherit') + ',' + (JsonId 'source') + ':' + (JsonId 'ref/data.win') + '}}'
        WriteText (Join-Path $dir 'mod.json') $mj
        $null = New-Item -ItemType Directory -Path (Join-Path $dir 'ref') -Force
        Copy-Item -LiteralPath $wholeSource -Destination (Join-Path $dir 'ref\data.win') -Force
        return (Join-Path $dir 'ref\data.win')
    }
    function New-Layer([string]$id, [string]$patchText, [string]$source) {
        $dir = Join-Path $mods ($id + '\probe\chapter1')
        $mj = '{' + (JsonId 'id') + ':' + (JsonId $id) + ',' + (JsonId 'name') + ':' + (JsonId $id) + ',' + (JsonId 'enabled') + ':false,' + (JsonId 'patches') + ':[{' + (JsonId 'target') + ':' + (JsonId $entry) + ',' + (JsonId 'file') + ':' + (JsonId 'patch.gml') + '}]}'
        WriteText (Join-Path $dir 'mod.json') $mj
        WriteText (Join-Path $dir 'patch.gml') $patchText
        WriteText (Join-Path $dir 'LAYER_REPORT.txt') ('Source: ' + $source + $nl)
    }

    function Get-Dump {
        $out = & $Exe --game $game --dump $entry *>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { return '' }
        $lines = @($out -split $nl)
        $idx = -1
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i].StartsWith('=====')) { $idx = $i; break }
        }
        if ($idx -lt 0) { return '' }
        $src = @($lines[($idx + 1)..($lines.Count - 1)])
        while ($src.Count -gt 0 -and $src[-1].Trim() -eq '') { $src = $src[0..($src.Count - 2)] }
        return ($src -join $nl)
    }
    function Probe {
        $d = Get-Dump
        return @{
            A = $d.Contains('global.ntl_probe_a = 1;')
            B = $d.Contains('global.ntl_probe_b = 1;')
            A2 = $d.Contains('global.ntl_probe_a2 = 2;')
        }
    }
    function Run-Deploy([string[]]$Extra = @()) {
        $out = & $Exe --game $game --deploy --chapter chapter1 --no-root --no-update-check @Extra *>&1 | Out-String
        return @{ Text = $out; Exit = $LASTEXITCODE }
    }

    $null = New-Whole 'base.alpha'
    $betaWin = New-Whole 'full.beta'
    $source = Get-Dump
    if (-not $source.Contains('global.chapter = 1;')) { Write-Host 'FAIL dump source has the expected anchor'; exit 1 }
    $patchA = $source.Replace('global.chapter = 1;', 'global.chapter = 1;' + $nl + 'global.ntl_probe_a = 1;')
    $patchB = $source.Replace('global.savedata_async_id = -1;', 'global.savedata_async_id = -1;' + $nl + 'global.ntl_probe_b = 1;')
    New-Layer 'layer.aaa' $patchA $betaWin
    New-Layer 'layer.bbb' $patchB $betaWin

    Write-Host '=== S1 two whole packages, two matching layers ==='
    $r = Run-Deploy
    Check ($r.Exit -eq 0) 'S1 deploy exits 0'
    Check ($r.Text.Contains('已转成 2 个差异层')) 'S1 the losing whole package turns into two layers'
    Check ($r.Text.Contains('主基底: base.alpha')) 'S1 the base is the lowest id whole package'
    Check ($r.Text.Contains('三方合并: 已启用')) 'S1 the three-way merger is enabled'
    Check ($r.Text.Contains('层间争用: 1 个对象')) 'S1 the shared target is reported as contested'
    $p = Probe
    Check ($p.A) 'S1 layer aaa content lands in the product'
    Check ($p.B) 'S1 layer bbb content lands in the product'

    Write-Host '=== S2 conflicting layer patch ==='
    New-Layer 'layer.bbb' ('global.ntl_probe_b = 1;' + $nl) $betaWin
    $r = Run-Deploy
    Check ($r.Exit -eq 0) 'S2 deploy exits 0'
    Check ($r.Text.Contains('[合并冲突]')) 'S2 the conflict is reported'
    Check ($r.Text.Contains('冲突 1 处')) 'S2 the conflict count is reported'
    $p = Probe
    Check ($p.A) 'S2 the base layer text survives a conflict'
    Check (-not $p.B) 'S2 the conflicting text is not silently merged in'

    Write-Host '=== S3 restoring the layer patch ==='
    New-Layer 'layer.bbb' $patchB $betaWin
    $r = Run-Deploy
    Check ($r.Exit -eq 0) 'S3 deploy exits 0'
    Check ($r.Text.Contains('冲突 0 处')) 'S3 the merge is clean again'
    $p = Probe
    Check ($p.A -and $p.B) 'S3 both layers land after the patch is restored'

    Write-Host '=== S4 no layer matches the layer report ==='
    $bogus = 'C:\nonexistent\ref\data.win'
    New-Layer 'layer.aaa' $patchA $bogus
    New-Layer 'layer.bbb' $patchB $bogus
    $r = Run-Deploy
    Check ($r.Exit -eq 0) 'S4 deploy exits 0'
    Check ($r.Text.Contains('无法转成差异层')) 'S4 an unmatched whole package is reported'
    Check ($r.Text.Contains('1 个整包 mod 的内容仍无法进入产物')) 'S4 the dropped content is warned about'
    $p = Probe
    Check (-not $p.A -and -not $p.B) 'S4 unmatched layers do not land'

    Write-Host '=== S5 restoring the layer reports ==='
    New-Layer 'layer.aaa' $patchA $betaWin
    New-Layer 'layer.bbb' $patchB $betaWin
    $r = Run-Deploy
    Check ($r.Exit -eq 0) 'S5 deploy exits 0'
    $p = Probe
    Check ($p.A -and $p.B) 'S5 both layers land once the reports match'

    Write-Host '=== S6 removing one layer ==='
    Move-Item -LiteralPath (Join-Path $mods 'layer.bbb') -Destination (Join-Path $Work 'layerbbb.bak')
    $r = Run-Deploy
    Check ($r.Exit -eq 0) 'S6 deploy exits 0'
    Check ($r.Text.Contains('已转成 1 个差异层')) 'S6 only one layer remains'
    $p = Probe
    Check ($p.A -and -not $p.B) 'S6 the removed layer content is gone'
    Move-Item -LiteralPath (Join-Path $Work 'layerbbb.bak') -Destination (Join-Path $mods 'layer.bbb')
    $r = Run-Deploy
    $p = Probe
    Check ($p.A -and $p.B) 'S6 the restored layer comes back'

    Write-Host '=== S7 a broken layer patch ==='
    $before = Sha $live
    $sigBefore = if (Test-Path -LiteralPath $sig) { (Get-Content -LiteralPath $sig -Encoding UTF8) -join '|' } else { 'missing' }
    $patchPathA = Join-Path $mods 'layer.aaa\probe\chapter1\patch.gml'
    WriteText $patchPathA ('@@@ broken line' + $nl + $patchA)
    $r = Run-Deploy
    Check ($r.Exit -ne 0) 'S7 a compile error fails the deploy'
    Check ($r.Text.Contains('Unrecognized token')) 'S7 the compile error names the bad token'
    Check ((Sha $live) -eq $before) 'S7 a failed deploy leaves the product untouched'
    $sigAfter = if (Test-Path -LiteralPath $sig) { (Get-Content -LiteralPath $sig -Encoding UTF8) -join '|' } else { 'missing' }
    Check ($sigAfter -eq $sigBefore) 'S7 a failed deploy leaves the signature untouched'
    Check (-not (Test-Path -LiteralPath $tmp)) 'S7 a failed deploy leaves no temp file'
    WriteText $patchPathA $patchA
    $r = Run-Deploy @('--force')
    $p = Probe
    Check ($r.Exit -eq 0 -and $p.A -and $p.B) 'S7 the product recovers after the patch is fixed'

    Write-Host '=== S8 cache and idempotence ==='
    $r = Run-Deploy
    Check ($r.Text.Contains('内容未变') -and $r.Text.Contains('无需重新部署')) 'S8 an unchanged input is skipped'
    WriteText $patchPathA ($patchA.Replace('global.ntl_probe_a = 1;', 'global.ntl_probe_a = 1;' + $nl + 'global.ntl_probe_a2 = 2;'))
    $r = Run-Deploy
    Check (-not $r.Text.Contains('无需重新部署')) 'S8 an edited layer patch is not skipped'
    $p = Probe
    Check ($p.A2) 'S8 the edited layer content lands'
    $r = Run-Deploy
    Check ($r.Text.Contains('无需重新部署')) 'S8 the next identical deploy is skipped again'

    Write-Host '=== S9 explicit base mod ==='
    $r = Run-Deploy @('--base-mod', 'full.beta', '--force')
    Check ($r.Exit -eq 0) 'S9 deploy exits 0'
    Check ($r.Text.Contains('基底由 --base-mod/config 指定: full.beta')) 'S9 the explicit base is used'
    Check ($r.Text.Contains('无法转成差异层')) 'S9 the other whole package cannot turn into a layer'
    Check ($r.Text.Contains('1 个整包 mod 的内容仍无法进入产物')) 'S9 the dropped base content is warned about'
    $p = Probe
    Check (-not $p.A -and -not $p.B) 'S9 layers stay off when their whole package is the base'

    Write-Host '=== S10 an unknown explicit base falls back with a warning ==='
    $r = Run-Deploy @('--base-mod', 'no-such-mod', '--force')
    Check ($r.Exit -eq 0) 'S10 deploy exits 0'
    Check ($r.Text.Contains('指定的基底')) 'S10 an unknown base is reported'
    Check ($r.Text.Contains('已改用 base.alpha')) 'S10 the fallback base is named in the warning'
    Check ($r.Text.Contains('主基底: base.alpha')) 'S10 the fallback base is the one actually used'
}
finally {
    if (-not $Keep) {
        try { if (Test-Path -LiteralPath $Work) { Remove-Item -LiteralPath $Work -Recurse -Force } } catch { Note ("cleanup failed: " + $_.Exception.Message) }
    }
}

if ($failed -eq 0) {
    Write-Host ("COEXIST-MERGE PASS (" + $checks + " checks)")
    exit 0
} else {
    Write-Host ("COEXIST-MERGE FAIL (" + $failed + "/" + $checks + " checks)")
    exit 1
}