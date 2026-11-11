param([int]$SettleSec = 8, [string]$Tag = "run")
$ErrorActionPreference = "SilentlyContinue"
$log = Join-Path $env:LOCALAPPDATA "DELTARUNE\Neutraled\dr-api.log"
Get-Process DELTARUNE | Stop-Process -Force
Start-Sleep -Seconds 2
if (Test-Path $log) { Remove-Item $log -Force }
Start-Process "E:\DELTARUNE.url"
$sw = [Diagnostics.Stopwatch]::StartNew()
$seen = 0
$lines = @()
while ($sw.Elapsed.TotalSeconds -lt $SettleSec) {
  Start-Sleep -Milliseconds 200
  if (Test-Path $log) {
    $lines = [IO.File]::ReadAllLines($log, [Text.Encoding]::UTF8)
    if ($lines.Count -ne $seen) { $seen = $lines.Count }
  }
}
$dir = "E:\aiwork\out\Neutraled2"
if (!(Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$out = Join-Path $dir ("bootlog-" + $Tag + ".txt")
[IO.File]::WriteAllLines($out, $lines, [Text.Encoding]::UTF8)
$hw = 0
$p = Get-Process DELTARUNE | Select-Object -First 1
if ($p) { $hw = $p.MainWindowHandle }
"LINES=" + $seen
"WINDOW=" + $hw
"ELAPSED=" + [math]::Round($sw.Elapsed.TotalSeconds, 2)
"OUT=" + $out
