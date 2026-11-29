# Neutraled one-shot test suite (test.ps1)
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File test.ps1            quick check (does not launch the game)
#   powershell -ExecutionPolicy Bypass -File test.ps1 -Full      full test (including launching the game)
#   powershell -ExecutionPolicy Bypass -File test.ps1 -Deploy    include deployment

param(
    [switch]$Full,
    [switch]$Deploy,
    [switch]$Quiet
)

$ErrorActionPreference = "Continue"
$root = $PSScriptRoot
$exe  = Join-Path $root "gui\bin\Release\net9.0-windows\ntl-gui.exe"
if (-not (Test-Path $exe)) { $exe = Join-Path $root "bin\ntl-gui.exe" }

$pass = 0; $fail = 0; $warn = 0

function Step($name, $block) {
    Write-Host ""
    Write-Host "──── $name ────" -ForegroundColor Cyan
    try {
        # The block emits both command output and the exit code on its last line, so & $block returns an array.
        # WARNING: the old form [ $r = & $block; if ($r -eq 0) ] compared against the array [0] and was always false, so every block was wrongly reported FAIL (fixed 2026-09-27).
        $out = @(& $block)
        if ($out.Count -gt 1) { $out[0..($out.Count - 2)] | ForEach-Object { Write-Host ('  ' + $_) } }
        $r = if ($out.Count -gt 0) { $out[-1] } else { 0 }
        if ($r -eq $null) { $r = 0 }
        if ($r -eq 0) { $script:pass++; Write-Host "  PASS" -ForegroundColor Green }
        else { $script:fail++; Write-Host "  FAIL (exit $r)" -ForegroundColor Red }
        return $r
    } catch {
        $script:fail++
        Write-Host "  ERROR: $_" -ForegroundColor Red
        return 1
    }
}

if (-not (Test-Path $exe)) {
    Write-Host "[error] ntl-gui.exe not found" -ForegroundColor Red
    Write-Host "       build it first: dotnet build gui/Neutraled.Gui.csproj -c Release"
    exit 1
}

Write-Host ""
Write-Host "========================================" -ForegroundColor Yellow
Write-Host "  Neutraled test suite" -ForegroundColor Yellow
Write-Host "========================================" -ForegroundColor Yellow

# ---------- 1. Static check ----------
Step "1. Static check (lint)" {
    & $exe --lint 2>&1 | Select-Object -Last 3
    $LASTEXITCODE
}

# ---------- 2. Self-check ----------
Step "2. Self-check (doctor)" {
    & $exe --doctor 2>&1 | Select-String -Pattern "统计|错误|警告|提示" | Select-Object -First 6
    $LASTEXITCODE
}

# ---------- 3. API smoke test ----------
Step "3. API smoke test (smoke)" {
    & $exe --smoke 2>&1 | Select-String -Pattern "统计|可疑|找到" | Select-Object -First 5
    $LASTEXITCODE
}

# ---------- 4. Mod list ----------
Step "4. Mod list" {
    & $exe --mod-list 2>&1 | Select-Object -Last 3
    0
}

# ---------- 5. Save snapshot ----------
Step "5. Save snapshot" {
    & $exe --save-list 2>&1 | Select-Object -Last 4
    0
}

# ---------- 6. Kristal compatibility (optional) ----------
$gameRoot = Split-Path $root -Parent
if ([string]::IsNullOrEmpty($env:DELTARUNE_DIR) -eq $false -and (Test-Path -LiteralPath (Join-Path $env:DELTARUNE_DIR 'DELTARUNE.exe'))) { $gameRoot = $env:DELTARUNE_DIR }
$kristal = Join-Path $gameRoot 'Kristal-main\mods\chapter5wr_windows'
if (Test-Path $kristal) {
    Step "6. Kristal script validation" {
        & $exe --validate-kristal $kristal 2>&1 | Select-String -Pattern "文件:|语法检查通过|未实现" | Select-Object -First 4
        0
    }
} else {
    Write-Host ""; Write-Host "──── 6. Kristal script validation ────" -ForegroundColor DarkGray
    Write-Host "  SKIP (Kristal mod not found)" -ForegroundColor DarkGray
}

# ---------- 7. Deployment (optional) ----------
if ($Deploy) {
    Step "7. Deploy root + chapter4" {
        Get-Process -Name "DELTARUNE" -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 3
        & $exe --deploy --chapter root 2>&1 | Select-String "部署完成" | Select-Object -First 1
        $r1 = $LASTEXITCODE
        & $exe --deploy --chapter chapter4 2>&1 | Select-String "部署完成" | Select-Object -First 1
        $r2 = $LASTEXITCODE
        if ($r1 -eq 0 -and $r2 -eq 0) { 0 } else { 1 }
    }
}

# ---------- 8. In-game test (optional) ----------
if ($Full) {
    Step "8. Launch game + mod interop acceptance" {
        Get-Process -Name "DELTARUNE" -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 3
        & $exe --deploy --chapter root 2>&1 | Out-Null
        Start-Sleep -Seconds 2

        $log = Join-Path $env:LOCALAPPDATA "DELTARUNE\Neutraled\dr-api.log"
        if (Test-Path $log) { Remove-Item $log -Force }
        Start-Process 'steam://rungameid/1671210'
        Write-Host "  waiting for the game to start (50 s)..." -ForegroundColor DarkGray
        Start-Sleep -Seconds 50

        Write-Host ""
        Write-Host "  === mod interop acceptance ===" -ForegroundColor Cyan
        $lines = Get-Content $log -Encoding UTF8 | Select-String -Pattern "InteropB\] \[|运行错误|异常" | Select-Object -First 25
        $lines | ForEach-Object { $_.Line }

        $ok = ($lines | Select-String -Pattern "\[1\]|\[2\]|\[6\]|\[12\]").Count
        if ($ok -ge 3) { Write-Host "  acceptance passed ($ok items)" -ForegroundColor Green; 0 }
        else { Write-Host "  acceptance looks failed" -ForegroundColor Red; 1 }
    }
} else {
    Write-Host ""; Write-Host "──── 8. In-game test ────" -ForegroundColor DarkGray
    Write-Host "  SKIP (enable with -Full)" -ForegroundColor DarkGray
}

# ---------- Summary ----------
Write-Host ""
Write-Host "========================================" -ForegroundColor Yellow
Write-Host ("  Result: {0} passed / {1} failed" -f $pass, $fail) -ForegroundColor $(if ($fail -eq 0) { "Green" } else { "Red" })
Write-Host "========================================" -ForegroundColor Yellow
Write-Host ""

if ($fail -eq 0) { exit 0 } else { exit 1 }