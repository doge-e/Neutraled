# Neutraled full regression suite - GAME stages (launch game, inspect each chapter)
# Usage: powershell -ExecutionPolicy Bypass -File _test\fulltest-game.ps1 [-OutDir <dir>] [-BootWait 62]
# ASCII only (Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI). CJK matched via .NET regex \uXXXX escapes.
param(
    [string]$OutDir = '',
    [int]$BootWait = 62,
    [switch]$SkipConsole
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
$exe = Join-Path $N 'gui\bin\Release\net9.0-windows\ntl-gui.exe'
if (-not (Test-Path -LiteralPath $exe)) { $exe = Join-Path $N 'bin\ntl-gui.exe' }
$userDotnetRoot = Join-Path $env:USERPROFILE '.dotnet'
if (-not $env:DOTNET_ROOT -and (Test-Path -LiteralPath (Join-Path $userDotnetRoot 'dotnet.exe'))) { $env:DOTNET_ROOT = $userDotnetRoot }
$cfgPath = Join-Path $G 'Neutraled\config.json'
$logPath = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\dr-api.log'

$ev   = Join-Path $OutDir 'evidence'
$logs = Join-Path $OutDir 'logs'
New-Item -ItemType Directory -Force -Path $ev | Out-Null
New-Item -ItemType Directory -Force -Path $logs | Out-Null

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class NtlG {
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr h, bool alt);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    public static void Key(byte vk, int holdMs) {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(holdMs);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
    }
    public static void Combo(byte mod, byte vk) {
        keybd_event(mod, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(40);
        keybd_event(vk, 0, 0, UIntPtr.Zero);  System.Threading.Thread.Sleep(70);
        keybd_event(vk, 0, 2, UIntPtr.Zero);  System.Threading.Thread.Sleep(40);
        keybd_event(mod, 0, 2, UIntPtr.Zero);
    }
    public static bool Force(IntPtr hwnd) {
        if (hwnd == IntPtr.Zero) return false;
        uint pid; uint ft = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        uint tt = GetWindowThreadProcessId(hwnd, out pid);
        uint me = GetCurrentThreadId();
        AttachThreadInput(me, ft, true); AttachThreadInput(me, tt, true);
        keybd_event(0x12, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(30); keybd_event(0x12, 0, 2, UIntPtr.Zero);
        ShowWindow(hwnd, 9);
        BringWindowToTop(hwnd);
        bool ok = SetForegroundWindow(hwnd);
        if (!ok) { SwitchToThisWindow(hwnd, true); ShowWindow(hwnd, 9); }
        AttachThreadInput(me, ft, false); AttachThreadInput(me, tt, false);
        return ok;
    }
}
'@

$script:Results = New-Object System.Collections.ArrayList

function Add-Result {
    param([string]$Id, [string]$Name, [bool]$Ok, [string]$Detail, [double]$Sec)
    $r = [ordered]@{ id = $Id; name = $Name; ok = $Ok; detail = $Detail; sec = [math]::Round($Sec, 1) }
    [void]$script:Results.Add($r)
    if ($Ok) { Write-Host ('  [PASS] ' + $Id + '   (' + $r.sec + 's)') -ForegroundColor Green }
    else {
        Write-Host ('  [FAIL] ' + $Id + '   (' + $r.sec + 's)') -ForegroundColor Red
        Write-Host ('         ' + $Detail) -ForegroundColor Yellow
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

$VK = @{
    'f2' = 0x71; 'enter' = 0x0D; 'esc' = 0x1B; 'space' = 0x20; 'up' = 0x26; 'down' = 0x28
    'left' = 0x25; 'right' = 0x27; 'ctrl' = 0x11; 'shift' = 0x10; 'tab' = 0x09
}
foreach ($c in [char[]]'abcdefghijklmnopqrstuvwxyz') { $VK[[string]$c] = [byte]([int][char]([string]$c).ToUpper()[0]) }
foreach ($c in [char[]]'0123456789') { $VK[[string]$c] = [byte]([int][char]$c) }

function Send-Key([string]$name) {
    $k = $name.ToLower()
    if (-not $VK.ContainsKey($k)) { return }
    [NtlG]::Key([byte]$VK[$k], 70)
    Start-Sleep -Milliseconds 120
}
function Send-Text([string]$text) {
    foreach ($ch in $text.ToCharArray()) { Send-Key ([string]$ch) }
}
function Send-Combo([string]$mod, [string]$key) {
    [NtlG]::Combo([byte]$VK[$mod], [byte]$VK[$key])
    Start-Sleep -Milliseconds 150
}

function Focus-Game {
    $p = Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $p) { return $false }
    for ($i = 0; $i -lt 4; $i++) {
        $p.Refresh()
        $h = $p.MainWindowHandle
        if ($null -eq $h) { Start-Sleep -Milliseconds 400; continue }   # handle not created yet
        if ($h -ne [IntPtr]::Zero) {
            [void][NtlG]::Force($h)
            Start-Sleep -Milliseconds 350
            $fg = [NtlG]::GetForegroundWindow()
            $pid2 = 0
            [void][NtlG]::GetWindowThreadProcessId($fg, [ref]$pid2)
            if ($pid2 -eq $p.Id) { return $true }
            # Fallback: focus lock can reject SetForegroundWindow from a background job; SwitchToThisWindow
            # is the API that still works (measured on this machine) - verify foreground by pid again.
            [NtlG]::SwitchToThisWindow($h, $true)
            Start-Sleep -Milliseconds 250
            $fg = [NtlG]::GetForegroundWindow()
            $pid2 = 0
            [void][NtlG]::GetWindowThreadProcessId($fg, [ref]$pid2)
            if ($pid2 -eq $p.Id) { return $true }
        }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Save-Shot([string]$path) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

function Shot-Stats([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return @{ mean = -1; spread = -1 } }
    $bmp = New-Object System.Drawing.Bitmap($path)
    $sum = 0.0; $n = 0; $mn = 255.0; $mx = 0.0
    for ($y = 0; $y -lt $bmp.Height; $y += 7) {
        for ($x = 0; $x -lt $bmp.Width; $x += 7) {
            $p = $bmp.GetPixel($x, $y)
            $l = ($p.R + $p.G + $p.B) / 3.0
            $sum += $l; $n++
            if ($l -lt $mn) { $mn = $l }
            if ($l -gt $mx) { $mx = $l }
        }
    }
    $bmp.Dispose()
    return @{ mean = [math]::Round($sum / [math]::Max($n, 1), 2); spread = [math]::Round($mx - $mn, 1) }
}

function Diff-Ratio([string]$pa, [string]$pb) {
    # Percent of sampled pixels that differ noticeably. A console panel only covers part of
    # the screen, so the full-screen mean barely moves (measured: 0.05) -> use pixel ratio.
    if (-not (Test-Path -LiteralPath $pa) -or -not (Test-Path -LiteralPath $pb)) { return -1 }
    $ba = New-Object System.Drawing.Bitmap($pa)
    $bb = New-Object System.Drawing.Bitmap($pb)
    $diff = 0; $n = 0
    for ($y = 0; $y -lt $ba.Height; $y += 9) {
        for ($x = 0; $x -lt $ba.Width; $x += 9) {
            $ca = $ba.GetPixel($x, $y); $cb = $bb.GetPixel($x, $y)
            $d = [math]::Abs($ca.R - $cb.R) + [math]::Abs($ca.G - $cb.G) + [math]::Abs($ca.B - $cb.B)
            if ($d -gt 24) { $diff++ }
            $n++
        }
    }
    $ba.Dispose(); $bb.Dispose()
    return [math]::Round(100.0 * $diff / [math]::Max($n, 1), 2)
}

function Write-ConfigNoBom([string]$path, [string]$json) {
    [IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
}

function Set-TestConfig([bool]$autoSkip, [int]$chapterId) {
    $o = [ordered]@{
        auto_skip_selector = $autoSkip
        auto_chapter       = $chapterId
        skip_legend        = $false
        lang               = 'zh'
        base_mod           = 'converted.hanhua.hanhuazu'
    }
    $json = ($o | ConvertTo-Json)
    Write-ConfigNoBom $cfgPath $json
    # Root product runs GameMaker file sandbox: reading <gameRoot>\Neutraled\config.json returns the
    # save-area copy when it exists (see api/ntl_config_paths.gml). Keep both in sync like ConfigFile does.
    $saveCfg = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\config.json'
    try { New-Item -ItemType Directory -Force -Path (Split-Path $saveCfg) | Out-Null; Write-ConfigNoBom $saveCfg $json } catch { }
}

function Get-SectionOf([object[]]$lines) {
    # The log contains BOTH the root process line and the chapter process line
    # (switching chapters spawns a new process), so the LAST match is the live state.
    $last = '(none)'
    foreach ($l in $lines) {
        $s = [string]$l
        if ($s -match '\u5F53\u524D\u7AE0\u8282:\s*([A-Za-z0-9_]+)') { $last = $Matches[1] }
    }
    return $last
}

function Get-ErrorLines([object[]]$lines) {
    $pat = 'ERROR in action|not set before reading|Code Error|Push :: Execution Error|Unable to find instance|\u9519\u8BEF'
    return @($lines | Where-Object { ([string]$_) -match $pat })
}

# ---------------------------------------------------------------- prepare
$cfgBackup = $null
if (Test-Path -LiteralPath $cfgPath) { $cfgBackup = [IO.File]::ReadAllText($cfgPath) }

Write-Host '=================================================='
Write-Host '  Neutraled full regression - GAME stages'
Write-Host ('  boot wait: ' + $BootWait + 's per target')
Write-Host '=================================================='

$targets = @(
    @{ ch = 'root';     auto = $false; id = 0; expect = 'root' },
    @{ ch = 'chapter1'; auto = $true;  id = 1; expect = 'chapter1' },
    @{ ch = 'chapter2'; auto = $true;  id = 2; expect = 'chapter2' },
    @{ ch = 'chapter3'; auto = $true;  id = 3; expect = 'chapter3' },
    @{ ch = 'chapter4'; auto = $true;  id = 4; expect = 'chapter4' },
    @{ ch = 'chapter5'; auto = $true;  id = 5; expect = 'chapter5' }
)

try {
    foreach ($t in $targets) {
        $ch = $t.ch; $auto = $t.auto; $cid = $t.id; $expect = $t.expect
        $shot = Join-Path $ev ('game-' + $ch + '.png')
        Run-Step ('game-' + $ch) ('Launch game -> ' + $ch + ' (screenshot + log assertions)') {
            Set-TestConfig $auto $cid
            Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep -Seconds 3
            & $exe --deploy --chapter root 2>&1 | Out-Null
            & $exe --deploy --chapter $ch   2>&1 | Out-Null
            if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force -ErrorAction SilentlyContinue }
            Start-Process 'steam://rungameid/1671210'
            Start-Sleep -Seconds $BootWait
            $focused = Focus-Game
            Start-Sleep -Milliseconds 600
            Save-Shot $shot
            $st = Shot-Stats $shot
            $proc = Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Select-Object -First 1
            $lines = @()
            if (Test-Path -LiteralPath $logPath) { $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8) }
            $lines | Set-Content -Path (Join-Path $logs ('game-' + $ch + '.txt')) -Encoding UTF8
            $sec = Get-SectionOf $lines
            $errs = Get-ErrorLines $lines
            $okProc = ($null -ne $proc)
            $okSec  = ($sec -eq $expect)
            $okErr  = ($errs.Count -eq 0)
            $okShot = ($st.spread -gt 30)
            $ok = ($okProc -and $okSec -and $okErr -and $okShot)
            @{ ok = $ok; detail = ('proc=' + $okProc + ' section=' + $sec + '(want ' + $expect + ') errors=' + $errs.Count + ' shotSpread=' + $st.spread + ' focused=' + $focused + ' ' + (($errs | Select-Object -First 2) -join ' | ')) }
        }
    }

    # ---------------- console (game is still in root after the first target) ----------------
    if (-not $SkipConsole) {
        Run-Step 'console-root' 'Console: autorun battery in chapter1 (version / eval / save export)' {
            # 2026-11-01 C5: OS-level key injection fails on this machine (GetAsyncKeyState high
            # bit = 0 after keybd_event; the foreground is held by GameInputSvc), so the F2 key
            # path cannot be verified headless. The root process also ignores autorun.console
            # (measured: root does not run it, the chapter process is fine, TBD). Fall back to
            # the chapter1 process's autorun battery (product's built-in non-interactive entry)
            # plus save export to assert the console command pipeline.
            Set-TestConfig $true 1
            Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep -Seconds 3
            & $exe --deploy --chapter root 2>&1 | Out-Null
            & $exe --deploy --chapter chapter1 2>&1 | Out-Null
            if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force -ErrorAction SilentlyContinue }
            $autorun = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\autorun.console'
            $saveName = 'suite-console'
            $export = Join-Path $G ('Neutraled\logs\' + $saveName + '.txt')
            Remove-Item -LiteralPath $export -Force -ErrorAction SilentlyContinue
            New-Item -ItemType Directory -Force -Path (Split-Path $autorun) | Out-Null
            $bat = @('version', 'eval 1+2', 'help', ('save ' + $saveName)) -join [string][char]13 + [string][char]10
            [IO.File]::WriteAllText($autorun, $bat + [string][char]13 + [string][char]10, (New-Object System.Text.UTF8Encoding($false)))
            # The root process does not consume autorun, so a same-named file in the game root is
            # harmless; the chapter process reads the copy in the save area.
            Try { [IO.File]::WriteAllText((Join-Path $G 'Neutraled\autorun.console'), $bat, (New-Object System.Text.UTF8Encoding($false))) } Catch { }
            Start-Process 'steam://rungameid/1671210'
            Start-Sleep -Seconds ($BootWait + 8)
            $s0 = Join-Path $ev 'console-0-battery.png';  Save-Shot $s0
            Remove-Item -LiteralPath $autorun -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath (Join-Path $G 'Neutraled\autorun.console') -Force -ErrorAction SilentlyContinue
            $lines = @()
            if (Test-Path -LiteralPath $logPath) { $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8) }
            $lines | Set-Content -Path (Join-Path $logs 'console-root.txt') -Encoding UTF8
            $errs = Get-ErrorLines $lines
            $okFile = Test-Path -LiteralPath $export
            $txt = ''
            if ($okFile) { $txt = [IO.File]::ReadAllText($export) }
            $okEval = ($txt -match '=\s*3')
            $okHelp = ($txt -match 'help')
            $okCmd  = ($txt -match '> version')
            $ok = ($okFile -and $okEval -and $okCmd -and $errs.Count -eq 0)
            @{ ok = $ok; detail = ('export=' + $okFile + ' cmd=' + $okCmd + ' eval=' + $okEval + ' help=' + $okHelp + ' bytes=' + $txt.Length + ' errors=' + $errs.Count) }
        }
    }
}
finally {
    if ($null -ne $cfgBackup) {
        Write-ConfigNoBom $cfgPath $cfgBackup
        $saveCfg = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\config.json'
        try { New-Item -ItemType Directory -Force -Path (Split-Path $saveCfg) | Out-Null; Write-ConfigNoBom $saveCfg $cfgBackup } catch { }
    }
    Write-Host ''
    Write-Host 'config.json restored'
}

$pass = @($script:Results | Where-Object { $_.ok }).Count
$fail = @($script:Results | Where-Object { -not $_.ok }).Count
$script:Results | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $OutDir 'game-results.json') -Encoding UTF8

Write-Host ''
Write-Host '=================================================='
if ($fail -eq 0) { Write-Host ('  GAME SUITE: ' + $pass + ' pass / 0 fail') -ForegroundColor Green }
else { Write-Host ('  GAME SUITE: ' + $pass + ' pass / ' + $fail + ' FAIL') -ForegroundColor Red }
Write-Host '=================================================='
foreach ($r in $script:Results) { if (-not $r.ok) { Write-Host ('  FAILED: ' + $r.id + ' - ' + $r.detail) -ForegroundColor Red } }
if ($fail -gt 0) { exit 1 } else { exit 0 }
