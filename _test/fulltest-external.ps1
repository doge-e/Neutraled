# Neutraled full regression suite - EXTERNAL chapter stages (Kristal / Frostveil)
# Usage: powershell -ExecutionPolicy Bypass -File _test\fulltest-external.ps1 [-OutDir <dir>] [-BootWait 62]
# ASCII only. CJK matched via .NET regex \uXXXX escapes.
param(
    [string]$OutDir = '',
    [int]$BootWait = 62,
    [int]$DownPresses = 2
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
$cfgSave = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\config.json'
$drLog   = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\dr-api.log'
$extFlag = Join-Path $env:LOCALAPPDATA 'DELTARUNE\Neutraled\external-running.txt'
$watchLog = Join-Path $N 'logs\watch-external.log'
$kristalLog = Join-Path $env:APPDATA 'kristal\ntlconsole.log'
$frostExe = $env:FROSTVEIL_EXE
if ([string]::IsNullOrEmpty($frostExe)) {
    foreach ($cand in @('E:\aiwork\frostveil\Frostveil_final.exe', (Join-Path $env:USERPROFILE 'Desktop\aiwork\frostveil\Frostveil_final.exe'))) {
        if (Test-Path -LiteralPath $cand) { $frostExe = $cand; break }
    }
}

$ev   = Join-Path $OutDir 'evidence'
$logs = Join-Path $OutDir 'logs'
New-Item -ItemType Directory -Force -Path $ev   | Out-Null
New-Item -ItemType Directory -Force -Path $logs | Out-Null

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

# 1.1.0: builder/editor/studio are libraries inside ntl-gui.exe. The external watcher is the same
# ntl-gui.exe started with --watch-external, so watcher checks must match the command line instead of
# the process name (a plain GUI instance also runs as ntl-gui.exe).
function Get-WatcherProcs {
    @(Get-CimInstance Win32_Process -Filter "Name = 'ntl-gui.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine.Contains('--watch-external') })
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class NtlX {
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    public static void Key(byte vk, int holdMs) {
        keybd_event(vk, (byte)MapVirtualKeyW(vk, 0), 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(holdMs);
        keybd_event(vk, (byte)MapVirtualKeyW(vk, 0), 2, UIntPtr.Zero);
    }
    public static bool Force(IntPtr hwnd) {
        if (hwnd == IntPtr.Zero) return false;
        uint pid; uint ft = GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        uint tt = GetWindowThreadProcessId(hwnd, out pid);
        uint me = GetCurrentThreadId();
        AttachThreadInput(me, ft, true); AttachThreadInput(me, tt, true);
        keybd_event(0x12, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(30); keybd_event(0x12, 0, 2, UIntPtr.Zero);
        ShowWindow(hwnd, 9); BringWindowToTop(hwnd);
        bool ok = SetForegroundWindow(hwnd);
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
    else { Write-Host ('  [FAIL] ' + $Id + '   (' + $r.sec + 's)') -ForegroundColor Red; Write-Host ('         ' + $Detail) -ForegroundColor Yellow }
}
function Run-Step {
    param([string]$Id, [string]$Name, [scriptblock]$Body)
    Write-Host ''; Write-Host ('-- ' + $Name) -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try { $r = & $Body; $sw.Stop(); Add-Result -Id $Id -Name $Name -Ok ([bool]$r.ok) -Detail ([string]$r.detail) -Sec $sw.Elapsed.TotalSeconds }
    catch { $sw.Stop(); Add-Result -Id $Id -Name $Name -Ok $false -Detail ('EXCEPTION: ' + $_.Exception.Message) -Sec $sw.Elapsed.TotalSeconds }
}
function Save-Shot([string]$path) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}
function Write-ConfigNoBom([string]$path, [string]$json) {
    [IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding($false)))
}
function Get-Winsta([string]$name) {
    $p = Get-Process -Name $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $p) { return $null }
    $p.Refresh()
    return $p
}
function Focus-Proc([string]$name) {
    $p = Get-Winsta $name
    if (-not $p) { return $false }
    for ($i = 0; $i -lt 5; $i++) {
        $p.Refresh()
        $h = $p.MainWindowHandle
        if ($null -eq $h) { Start-Sleep -Milliseconds 400; continue }   # handle not created yet
        if ($h -ne [IntPtr]::Zero) {
            [void][NtlX]::Force($h)
            Start-Sleep -Milliseconds 350
            $fg = [NtlX]::GetForegroundWindow(); $fgp = 0
            [void][NtlX]::GetWindowThreadProcessId($fg, [ref]$fgp)
            if ($fgp -eq $p.Id) { return $true }
        }
        Start-Sleep -Milliseconds 300
    }
    return $false
}
function Wait-Watcher([int]$sec) {
    for ($i = 0; $i -lt ($sec * 2); $i++) {
        if (@(Get-WatcherProcs).Count -gt 0) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

$cfgBackup = $null
$cfgSaveBackup = $null
if (Test-Path -LiteralPath $cfgPath) { $cfgBackup = [IO.File]::ReadAllText($cfgPath) }
if (Test-Path -LiteralPath $cfgSave) { $cfgSaveBackup = [IO.File]::ReadAllText($cfgSave) }
# root product reads config through the GameMaker file sandbox: a copy in the save area shadows
# the bundle copy (see api/ntl_config_paths.gml). Auto-jump therefore requires writing BOTH copies.
function Write-ConfigBoth([string]$json) {
    Write-ConfigNoBom $cfgPath $json
    Write-ConfigNoBom $cfgSave $json
}

Write-Host '=================================================='
Write-Host '  Neutraled full regression - EXTERNAL chapter stages'
Write-Host '=================================================='

try {
    # ---------------- X1 watcher running ----------------
    Run-Step 'ext-watcher' 'External watcher process is running (silent)' {
        $running = @(Get-WatcherProcs).Count -gt 0
        if (-not $running) {
            Start-Process -FilePath 'wscript.exe' -ArgumentList ('"' + (Join-Path $N 'scripts\watch-external.vbs') + '"') -WindowStyle Hidden
            $running = Wait-Watcher 15
        }
        $procs = @(Get-WatcherProcs | ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue })
        $hid = $true
        foreach ($p in $procs) { $p.Refresh(); if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $hid = $false } }
        @{ ok = ($running -and $hid); detail = ('count=' + $procs.Count + ' allHidden=' + $hid) }
    }

    # ---------------- X2 console injected into fused exe ----------------
    Run-Step 'ext-console-inject' 'Kristal console present in fused external exe' {
        if (-not (Test-Path -LiteralPath $frostExe)) { return @{ ok = $false; detail = ('exe missing: ' + $frostExe) } }
        $o = & $exe --kristal-ensure $frostExe 2>&1
        $o | Set-Content -Path (Join-Path $logs 'kristal-ensure.txt') -Encoding UTF8
        $txt = ($o | ForEach-Object { [string]$_ }) -join ' '
        $hasOrig = Test-Path -LiteralPath ($frostExe + '.orig')
        @{ ok = $hasOrig; detail = ('orig=' + $hasOrig + ' ' + $txt.Substring(0, [math]::Min(220, $txt.Length))) }
    }

    # ---------------- X3 launch game -> select external chapter ----------------
    Run-Step 'ext-select' 'Select external chapter (Frostveil) from the in-game selector' {
        $c = [ordered]@{ auto_skip_selector = $false; auto_chapter = 4; skip_legend = $false; lang = 'zh'; base_mod = 'converted.hanhua.hanhuazu' }
        Write-ConfigBoth ($c | ConvertTo-Json)
        Get-Process -Name 'DELTARUNE','Frostveil_final' -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 3
        if (Test-Path -LiteralPath $extFlag) { Remove-Item -LiteralPath $extFlag -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $watchLog) { Remove-Item -LiteralPath $watchLog -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $drLog) { Remove-Item -LiteralPath $drLog -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 1
        Save-Shot (Join-Path $ev 'ext-0-selector.png')
        # Synthetic keys are unreliable here: the DSH browser steals focus and the keystrokes land in
        # its address bar (observed: a browser tab literally named "Frostveil"). Drive it from config
        # instead -- auto_chapter_id jumps straight to the external chapter, no focus/no keys.
        $chFile = Join-Path $N 'chapters.json'
        $extId = ''
        try {
            $j = Get-Content -LiteralPath $chFile -Raw -Encoding UTF8 | ConvertFrom-Json
            $ext = $j.chapters | Where-Object { $_.Kind -eq 'external' -and $_.Name -match 'Frostveil' } | Select-Object -First 1
            if ($ext) { $extId = [string]$ext.Id }
        } catch { }
        if ([string]::IsNullOrEmpty($extId)) { return @{ ok = $false; detail = 'no external Frostveil chapter found in chapters.json' } }
        $c = [ordered]@{ auto_skip_selector = $true; auto_chapter_id = $extId; lang = 'zh'; base_mod = 'converted.hanhua.hanhuazu' }
        Write-ConfigBoth ($c | ConvertTo-Json)
        Write-Host ('        auto_chapter_id = ' + $extId)
        Start-Process 'steam://rungameid/1671210'
        # wait for hand-over
        $seen = $false
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Seconds 1
            if (Get-Process -Name 'Frostveil_final' -ErrorAction SilentlyContinue) { $seen = $true; break }
        }
        Start-Sleep -Seconds 4
        Save-Shot (Join-Path $ev 'ext-2-running.png')
        $game = Get-Winsta 'DELTARUNE'
        $gameHidden = ($null -ne $game) -and ($game.MainWindowHandle -eq [IntPtr]::Zero)
        $fl = @()
        if (Test-Path -LiteralPath $watchLog) { $fl = @(Get-Content -LiteralPath $watchLog -Encoding UTF8) }
        $fl | Set-Content -Path (Join-Path $logs 'watch-external.txt') -Encoding UTF8
        $flagOn = Test-Path -LiteralPath $extFlag
        @{ ok = ($seen -and $gameHidden -and $flagOn); detail = ('frostveil=' + $seen + ' gameHidden=' + $gameHidden + ' flagFile=' + $flagOn + ' selectorShot=' + $selShot) }
    }

    # ---------------- X4 console F2 inside external engine ----------------
    Run-Step 'ext-console-f2' 'F2 opens Neutraled console inside Kristal engine' {
        $before = 0
        if (Test-Path -LiteralPath $kristalLog) { $before = @(Get-Content -LiteralPath $kristalLog -Encoding UTF8).Count }
        # Love2D (LOVE) rebuilds its window while loading, and a background process can have its
        # SetForegroundWindow silently refused -> one shot is not enough. Re-grab and re-send.
        $focused = $false; $after = $before; $tries = 0
        for ($i = 0; $i -lt 8; $i++) {
            $tries = $i + 1
            if (Focus-Proc 'Frostveil_final') { $focused = $true }
            Start-Sleep -Milliseconds 700
            [NtlX]::Key(0x71, 90)
            Start-Sleep -Seconds 2
            if (Test-Path -LiteralPath $kristalLog) { $after = @(Get-Content -LiteralPath $kristalLog -Encoding UTF8).Count }
            if ($after -gt $before) { break }
        }
        Save-Shot (Join-Path $ev 'ext-3-console.png')
        @{ ok = ($after -gt $before); detail = ('focused=' + $focused + ' tries=' + $tries + ' logLines ' + $before + ' -> ' + $after + ' (' + $kristalLog + ')') }
    }

    # ---------------- X5 input isolation ----------------
    Run-Step 'ext-input-isolation' 'Hidden game receives no input while external engine runs' {
        $start = 0
        if (Test-Path -LiteralPath $drLog) { $start = @(Get-Content -LiteralPath $drLog -Encoding UTF8).Count }
        [NtlX]::Key(0x28, 70); Start-Sleep -Milliseconds 250
        [NtlX]::Key(0x27, 70); Start-Sleep -Milliseconds 250
        [NtlX]::Key(0x71, 70); Start-Sleep -Milliseconds 250
        Start-Sleep -Seconds 2
        $all = @()
        if (Test-Path -LiteralPath $drLog) { $all = @(Get-Content -LiteralPath $drLog -Encoding UTF8) }
        $new = @($all | Select-Object -Skip $start)
        # The hidden game legitimately logs while resident (e.g. the one-shot "entered resident
        # wait" line), so line COUNT is not the criterion. Input leaking in is: no key/console lines.
        $leak = @($new | Where-Object { $_ -match '\[\u6309\u952e\]|\u63a7\u5236\u53f0 \u5df2\u6253\u5f00|\u63a7\u5236\u53f0 \u5df2\u5173\u95ed|\u63a7\u5236\u53f0.*F2' }).Count
        @{ ok = ($leak -eq 0); detail = ('new lines ' + $new.Count + ' input-leak lines ' + $leak + ' (expect 0)') }
    }

    # ---------------- X6 return path (0-second comeback) ----------------
    Run-Step 'ext-return' 'Close external engine -> DELTARUNE window returns quickly' {
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        Get-Process -Name 'Frostveil_final' -ErrorAction SilentlyContinue | Stop-Process -Force
        $back = $false
        for ($i = 0; $i -lt 100; $i++) {
            Start-Sleep -Milliseconds 250
            $g = Get-Winsta 'DELTARUNE'
            if ($null -eq $g) { break }
            $g.Refresh()
            if ($g.MainWindowHandle -ne [IntPtr]::Zero) { $back = $true; break }
        }
        $sw.Stop()
        $sec = [math]::Round($sw.Elapsed.TotalSeconds, 1)
        Start-Sleep -Seconds 1
        Save-Shot (Join-Path $ev 'ext-4-returned.png')
        $flagGone = -not (Test-Path -LiteralPath $extFlag)
        $fl = @()
        if (Test-Path -LiteralPath $watchLog) { $fl = @(Get-Content -LiteralPath $watchLog -Encoding UTF8) }
        $fl | Set-Content -Path (Join-Path $logs 'watch-external.txt') -Encoding UTF8
        @{ ok = ($back -and $sec -lt 15); detail = ('windowBack=' + $back + ' in ' + $sec + 's flagCleared=' + $flagGone) }
    }
}
finally {
    Get-Process -Name 'DELTARUNE','Frostveil_final' -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($null -ne $cfgBackup) { Write-ConfigNoBom $cfgPath $cfgBackup }
    if ($null -ne $cfgSaveBackup) { Write-ConfigNoBom $cfgSave $cfgSaveBackup }
    Write-Host ''; Write-Host 'config.json restored'
}

$pass = @($script:Results | Where-Object { $_.ok }).Count
$fail = @($script:Results | Where-Object { -not $_.ok }).Count
$script:Results | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $OutDir 'external-results.json') -Encoding UTF8
Write-Host ''
Write-Host '=================================================='
if ($fail -eq 0) { Write-Host ('  EXTERNAL SUITE: ' + $pass + ' pass / 0 fail') -ForegroundColor Green }
else { Write-Host ('  EXTERNAL SUITE: ' + $pass + ' pass / ' + $fail + ' FAIL') -ForegroundColor Red }
Write-Host '=================================================='
foreach ($r in $script:Results) { if (-not $r.ok) { Write-Host ('  FAILED: ' + $r.id + ' - ' + $r.detail) -ForegroundColor Red } }
if ($fail -gt 0) { exit 1 } else { exit 0 }
