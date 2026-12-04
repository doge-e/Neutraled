param(
    [string]$Exe = "",
    [string]$SourceGame = "",
    [string]$Work = "",
    [switch]$Keep
)
# Task 50: the installer must not overwrite the player-editable directories (mods/live/plugins/themes/lang)
# on an upgrade install, and --no-shell must keep it from writing outside the game directory.
# Runs entirely inside a temporary game root; it never touches the real install or the user shell.
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
$NL = [string][char]10

$repo = Split-Path -Parent $PSScriptRoot
if (-not $Exe) { $Exe = Join-Path $repo "gui\bin\Release\net9.0-windows\ntl-gui.exe" }
if (-not (Test-Path -LiteralPath $Exe)) { Write-Host ("[SKIP] ntl-gui.exe not found: " + $Exe); exit 2 }
if (-not $SourceGame) { $SourceGame = Split-Path -Parent $repo }
if (-not $env:DOTNET_ROOT -and (Test-Path (Join-Path $env:USERPROFILE ".dotnet\shared"))) {
    $env:DOTNET_ROOT = Join-Path $env:USERPROFILE ".dotnet"
}

$vanilla = Join-Path $SourceGame "Neutraled\backup\chapter1_windows\data.win"
if (-not (Test-Path -LiteralPath $vanilla)) { $vanilla = Join-Path $SourceGame "backup\chapter1_windows\data.win" }
if (-not (Test-Path -LiteralPath $vanilla)) { Write-Host "[SKIP] no vanilla chapter1 backup found"; exit 2 }
$realApi = Join-Path $SourceGame "Neutraled\api"
$realDocs = Join-Path $SourceGame "Neutraled\docs"
$realLedger = Join-Path $SourceGame "Neutraled\baseline.json"
foreach ($p in @($realApi, $realDocs, $realLedger)) {
    if (-not (Test-Path -LiteralPath $p)) { Write-Host ("[SKIP] missing fixture source: " + $p); exit 2 }
}

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
if (-not $Work) { $Work = Join-Path $env:TEMP ("ntl-install-data-" + $stamp) }
$Work = [IO.Path]::GetFullPath($Work)
if (Test-Path -LiteralPath $Work) { Remove-Item -LiteralPath $Work -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Work | Out-Null

$script:checks = 0
$script:fails = 0
function Check([bool]$ok, [string]$label) {
    $script:checks++
    if ($ok) { Write-Host ("PASS " + $label) } else { $script:fails++; Write-Host ("FAIL " + $label) }
}
function Note([string]$text) { Write-Host ("NOTE " + $text) }
function Sha([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return "missing" }
    return (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash
}
function TextOf([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return "" }
    return [IO.File]::ReadAllText($p)
}
function WriteText([string]$p, [string]$text) {
    $dir = Split-Path -Parent $p
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    [IO.File]::WriteAllText($p, $text, (New-Object System.Text.UTF8Encoding($false)))
}
function Run-Gui([string[]]$arguments) {
    $out = (& $Exe @arguments *>&1 | Out-String)
    $code = $LASTEXITCODE
    return [pscustomobject]@{ Text = $out; Code = $code }
}

# ---------- package contents (the "release" side) ----------
$src = Join-Path $Work "src"
New-Item -ItemType Directory -Force -Path $src | Out-Null
# Copy into the parent: copying onto an existing target directory would nest it as api\api (PowerShell Copy-Item semantics).
Copy-Item -LiteralPath $realApi -Destination $src -Recurse -Force
Copy-Item -LiteralPath $realDocs -Destination $src -Recurse -Force
foreach ($d in @("live\HelloLive", "live\greet", "plugins\mine", "themes", "lang", "mods\sample")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $src $d) | Out-Null
}
WriteText (Join-Path $src "live\HelloLive\adv.ntl") ("// PACKAGE-SAMPLE" + $NL + "msg = 1;" + $NL)
WriteText (Join-Path $src "live\greet\new.ntl") ("// PACKAGE-NEW" + $NL)
WriteText (Join-Path $src "plugins\mine\plugin.cs") ("// PACKAGE-PLUGIN" + $NL)
WriteText (Join-Path $src "themes\mine.json") ("// PACKAGE-THEME" + $NL)
WriteText (Join-Path $src "lang\custom.json") ("// PACKAGE-LANG" + $NL)
WriteText (Join-Path $src "mods\sample\mod.json") ("package sample" + $NL)

function New-GameRoot([string]$game) {
    foreach ($d in @("chapter1_windows", "backup\chapter1_windows", "Neutraled\backup\chapter1_windows")) {
        New-Item -ItemType Directory -Force -Path (Join-Path $game $d) | Out-Null
    }
    [IO.File]::WriteAllBytes((Join-Path $game "DELTARUNE.exe"), [byte[]](0x4D, 0x5A))
    foreach ($rel in @("chapter1_windows\data.win", "backup\chapter1_windows\data.win", "Neutraled\backup\chapter1_windows\data.win")) {
        $dest = Join-Path $game $rel
        Copy-Item -LiteralPath $vanilla -Destination $dest -Force
        $item = Get-Item -LiteralPath $dest
        $item.IsReadOnly = $false
    }
    Copy-Item -LiteralPath $realLedger -Destination (Join-Path $game "Neutraled\baseline.json") -Force
}

# ---------- A: upgrade install over a directory the player already edited ----------
$gameA = Join-Path $Work "A\game"
New-GameRoot $gameA
WriteText (Join-Path $gameA "Neutraled\live\HelloLive\adv.ntl") ("// USER-EDIT" + $NL + "msg = 2;" + $NL)
WriteText (Join-Path $gameA "Neutraled\plugins\mine\plugin.cs") ("// USER-PLUGIN" + $NL)
WriteText (Join-Path $gameA "Neutraled\mods\mymod\mod.json") ("user mod" + $NL)
WriteText (Join-Path $gameA "Neutraled\lang\custom.json") ("user lang" + $NL)
WriteText (Join-Path $gameA "Neutraled\themes\mine.json") ("user theme" + $NL)

$desktop = [Environment]::GetFolderPath("DesktopDirectory")
$programs = [Environment]::GetFolderPath("Programs")
$lnkDesktop = Join-Path $desktop "Neutraled Mod Manager.lnk"
$lnkPrograms = Join-Path $programs "Neutraled Mod Manager.lnk"
$desktopBefore = Sha $lnkDesktop
$programsBefore = Sha $lnkPrograms

$rA = Run-Gui @("--install", "--game", $gameA, "--src", $src, "--no-shell")
Check ($rA.Code -eq 0) "upgrade install exits 0"
Check ($rA.Text.Contains("保留了")) "upgrade install says existing user files were kept"
Check ((TextOf (Join-Path $gameA "Neutraled\live\HelloLive\adv.ntl")).Contains("USER-EDIT")) "the user live script survives an upgrade"
Check ((TextOf (Join-Path $gameA "Neutraled\plugins\mine\plugin.cs")).Contains("USER-PLUGIN")) "the user plugin survives an upgrade"
Check ((TextOf (Join-Path $gameA "Neutraled\mods\mymod\mod.json")).Contains("user mod")) "the user mod survives an upgrade"
Check ((TextOf (Join-Path $gameA "Neutraled\lang\custom.json")).Contains("user lang")) "the user language file survives an upgrade"
Check ((TextOf (Join-Path $gameA "Neutraled\themes\mine.json")).Contains("user theme")) "the user theme survives an upgrade"
Check (Test-Path -LiteralPath (Join-Path $gameA "Neutraled\live\greet\new.ntl")) "a new package script is still copied"
Check ($rA.Text.Contains("[no-shell]")) "no-shell is reported in the log"
Check ((Sha $lnkDesktop) -eq $desktopBefore) "no-shell leaves the desktop shortcut untouched"
Check ((Sha $lnkPrograms) -eq $programsBefore) "no-shell leaves the Start menu shortcut untouched"

# ---------- B: a fresh install still copies everything ----------
$gameB = Join-Path $Work "B\game"
New-GameRoot $gameB
$rB = Run-Gui @("--install", "--game", $gameB, "--src", $src, "--no-shell")
Check ($rB.Code -eq 0) "fresh install exits 0"
Check ((TextOf (Join-Path $gameB "Neutraled\live\HelloLive\adv.ntl")).Contains("PACKAGE-SAMPLE")) "a fresh install copies the package live script"
Check ((TextOf (Join-Path $gameB "Neutraled\live\greet\new.ntl")).Contains("PACKAGE-NEW")) "a fresh install copies every package script"
$apiCopied = Join-Path $gameB "Neutraled\api"
Check ((Test-Path -LiteralPath $apiCopied) -and ((Get-ChildItem -LiteralPath $apiCopied -File).Count -ge 100)) "a fresh install copies api/"
Check (-not $rB.Text.Contains("保留了")) "a fresh install keeps nothing back (nothing existed yet)"

Write-Host ("===== " + $script:checks + " checks, " + $script:fails + " failed =====")
if (-not $Keep) {
    try { Remove-Item -LiteralPath $Work -Recurse -Force } catch { Write-Host ("[cleanup] " + $_.Exception.Message) }
} else {
    Write-Host ("KEPT " + $Work)
}
if ($script:fails -gt 0) { Write-Host ("INSTALL-DATA FAIL (" + $script:fails + "/" + $script:checks + " checks)"); exit 1 }
Write-Host ("INSTALL-DATA PASS (" + $script:checks + " checks)")
exit 0