# Neutraled launcher (thin forwarder: the real logic lives in ntl-gui.exe --launch)
# Usage: .\launch.ps1 [-Chapter root|chapter1..chapter5|all] [-NoCache] [-PrintOnly]
# Notes: it no longer closes the game itself (--launch detects that data.win is locked and reports an error) and no longer re-implements deployment.
param(
    [string]$Chapter = 'root',
    [switch]$NoCache,
    [switch]$PrintOnly
)

$ErrorActionPreference = 'Stop'
$candidates = @(
    (Join-Path $PSScriptRoot 'gui\bin\Release\net9.0-windows\ntl-gui.exe'),
    (Join-Path $PSScriptRoot 'bin\ntl-gui.exe'),
    (Join-Path $PSScriptRoot '..\gui\bin\Release\net9.0-windows\ntl-gui.exe')
)
$exe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $exe) {
    Write-Output '[error] ntl-gui.exe not found; tried:'
    $candidates | ForEach-Object { Write-Output ('  ' + $_) }
    exit 1
}

$argv = @('--launch', $Chapter)
if ($NoCache) { $argv = @('--cache-clear') + $argv }
if ($PrintOnly) {
    Write-Output ('gui: ' + $exe)
    Write-Output ('argv: ' + ($argv -join ' '))
    exit 0
}

& $exe @argv
exit $LASTEXITCODE
