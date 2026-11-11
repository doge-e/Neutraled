# Neutraled reliable key-injection helper (PS 5.1 compatible, ASCII only).
# Why this file exists: dsh-pilot / plain keybd_event with bScan=0 are unreliable for
# GameMaker (DELTARUNE polls keyboard state every step):
#   - a millisecond-long synthetic tap is often missed (measured 20-50% hit rate),
#   - SDL/LOVE windows ignore keybd_event when bScan is 0.
# This helper sends every key with a real scan code (MapVirtualKeyW) and holds it 90 ms,
# and forces the game to the foreground with AttachThreadInput + ALT tap.
#
# Foreground guard (added after a real playtest): another window (browser / DSH GUI / editor)
# can steal the foreground AFTER we focused the game, and then every synthesized key goes to
# that window instead - the game looks "broken" while nothing is wrong with it. So before each
# key we verify GetForegroundWindow() still belongs to the game process and refocus if needed;
# if it still does not, we print an explicit warning instead of failing silently.
#
# Usage:
#   .\autotest.ps1 -Actions "f2:1000,z:200,enter:500" -Shot out.png
#   .\autotest.ps1 -Action focus
#   .\autotest.ps1 -Action shot -Shot out.png
#   .\autotest.ps1 -Action keys -Keys "warp room_krisroom" -Text
#   .\autotest.ps1 -Action text -Text "record start"
param(
    [string]$Actions = '',        # comma list: key[:delayMs]
    [string]$Keys = '',           # whitespace list: f2 z enter
    [string]$Text = '',           # literal text to type (ASCII letters/digits/space/punct)
    [ValidateSet('keys','text','shot','focus','combo')]
    [string]$Action = 'keys',
    [string]$Shot = '',
    [int]$WaitBefore = 600,
    [int]$HoldMs = 90,
    [int]$KeyDelay = 150,
    [switch]$NoImeSwitch,
    [string]$ProcessName = 'DELTARUNE'
)

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public class NtlInject {
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern short VkKeyScanW(char ch);

    static void Tap(byte vk, int holdMs) {
        byte scan = (byte)MapVirtualKeyW(vk, 0);
        keybd_event(vk, scan, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(holdMs);
        keybd_event(vk, scan, 2, UIntPtr.Zero);
        System.Threading.Thread.Sleep(30);
    }
    public static void Key(byte vk, int holdMs) { Tap(vk, holdMs); }
    public static void Combo(byte mod, byte vk, int holdMs) {
        byte sm = (byte)MapVirtualKeyW(mod, 0);
        keybd_event(mod, sm, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(40);
        Tap(vk, holdMs);
        keybd_event(mod, sm, 2, UIntPtr.Zero);
        System.Threading.Thread.Sleep(40);
    }
    public static void TypeText(string text, int holdMs) {
        foreach (char c in text) {
            short v = VkKeyScanW(c);
            if (v == -1) continue;
            byte vk = (byte)(v & 0xFF);
            bool shift = ((v >> 8) & 1) != 0;
            if (shift) {
                byte ss = (byte)MapVirtualKeyW(0x10, 0);
                keybd_event(0x10, ss, 0, UIntPtr.Zero);
                System.Threading.Thread.Sleep(20);
                Tap(vk, holdMs);
                keybd_event(0x10, ss, 2, UIntPtr.Zero);
            } else {
                Tap(vk, holdMs);
            }
            System.Threading.Thread.Sleep(30);
        }
    }
    public static bool Focus(IntPtr target) {
        if (target == IntPtr.Zero) return false;
        if (IsIconic(target)) ShowWindow(target, 9);
        uint dummy;
        uint targetThread = GetWindowThreadProcessId(target, out dummy);
        uint myThread = GetCurrentThreadId();
        for (int round = 0; round < 6; round++) {
            if (GetForegroundWindow() == target) return true;
            bool attached = AttachThreadInput(myThread, targetThread, true);
            try {
                // ALT tap is required: a background process calling SetForegroundWindow is silently denied.
                keybd_event((byte)0x12, (byte)MapVirtualKeyW(0x12, 0), 0, UIntPtr.Zero);
                keybd_event((byte)0x12, (byte)MapVirtualKeyW(0x12, 0), 2, UIntPtr.Zero);
                BringWindowToTop(target);
                SetForegroundWindow(target);
                SetFocus(target);
            } finally {
                if (attached) AttachThreadInput(myThread, targetThread, false);
            }
            System.Threading.Thread.Sleep(250);
            if (GetForegroundWindow() == target) return true;
        }
        return GetForegroundWindow() == target;
    }
    public static string Title(IntPtr h) {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, 256);
        return sb.ToString();
    }
}
'@

$map = @{
    'f1'=0x70; 'f2'=0x71; 'f3'=0x72; 'f4'=0x73; 'f5'=0x74;
    'enter'=0x0D; 'esc'=0x1B; 'space'=0x20; 'backspace'=0x08; 'tab'=0x09;
    'up'=0x26; 'down'=0x28; 'left'=0x25; 'right'=0x27;
    'shift'=0x10; 'ctrl'=0x11; 'alt'=0x12
}
foreach ($ch in [char[]]'abcdefghijklmnopqrstuvwxyz') { $map[[string]$ch] = [byte]([int][char]([string]$ch).ToUpper()[0]) }
for ($d = 0; $d -le 9; $d++) { $map["$d"] = [byte](0x30 + $d) }

function Get-GameWindow {
    $procs = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { return $null }
    # Prefer the process that currently owns the foreground window, then any process with a window.
    $fg = [NtlInject]::GetForegroundWindow()
    foreach ($p in $procs) {
        try { if ($p.MainWindowHandle -ne [IntPtr]::Zero -and $p.MainWindowHandle -eq $fg) { return $p } } catch { }
    }
    foreach ($p in $procs) {
        try { if ($p.MainWindowHandle -ne [IntPtr]::Zero) { return $p } } catch { }
    }
    return $procs[0]
}

function Save-Shot([string]$path) {
    Add-Type -AssemblyName System.Windows.Forms; Add-Type -AssemblyName System.Drawing
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Output "shot: $path"
}

function Assert-GameForeground([int]$gamePid, [IntPtr]$hwnd) {
    $fg = [NtlInject]::GetForegroundWindow()
    $fgPid = [uint32]0
    [void][NtlInject]::GetWindowThreadProcessId($fg, [ref]$fgPid)
    if ($fgPid -eq $gamePid) { return $true }
    Write-Output ("[warn] foreground pid=" + $fgPid + " != game pid=" + $gamePid + " -> refocus")
    [void][NtlInject]::Focus($hwnd)
    $fg2 = [NtlInject]::GetForegroundWindow()
    $fgPid2 = [uint32]0
    [void][NtlInject]::GetWindowThreadProcessId($fg2, [ref]$fgPid2)
    if ($fgPid2 -eq $gamePid) { return $true }
    Write-Output ("[warn] STILL not foreground (pid=" + $fgPid2 + "); keystrokes may be lost")
    return $false
}

$p = Get-GameWindow
if (-not $p -and $Action -ne 'shot') { Write-Output "game process not found: $ProcessName"; exit 1 }

if ($p) {
    $h = $p.MainWindowHandle
    $ok = [NtlInject]::Focus($h)
    Write-Output ("focus: " + $ok + " pid=" + $p.Id + " hwnd=" + $h + " title=" + [NtlInject]::Title($h))
    Start-Sleep -Milliseconds $WaitBefore
}

if (-not $NoImeSwitch) {
    [NtlInject]::Combo(0x11, 0x20, $HoldMs)   # Ctrl+Space: switch IME to English
    Start-Sleep -Milliseconds 300
}

switch ($Action) {
    'focus' { }
    'shot'  { if ($Shot -ne '') { Save-Shot $Shot } }
    'combo' {
        if ($Keys -ne '') {
            $parts = $Keys.Trim().Split(' ')
            $mod = $map[$parts[0].ToLower()]
            $key = if ($parts.Length -gt 1) { $map[$parts[1].ToLower()] } else { $null }
            if ($mod -and $key) { [NtlInject]::Combo($mod, $key, $HoldMs); Write-Output "combo: $Keys" }
        }
    }
    'text' {
        if ($Text -ne '') {
            if ($p) { [void](Assert-GameForeground $p.Id $h) }
            [NtlInject]::TypeText($Text, $HoldMs); Write-Output "text: $Text"
        }
    }
    'keys' {
        $list = @()
        if ($Keys -ne '') { $list = $Keys.Trim().Split(' ') }
        elseif ($Actions -ne '') {
            foreach ($act in $Actions.Split(',')) {
                $parts = $act.Split(':')
                $list += @{ Key = $parts[0].Trim().ToLower(); Delay = if ($parts.Length -gt 1) { [int]$parts[1] } else { $KeyDelay } }
            }
        }
        foreach ($item in $list) {
            if ($item -is [string]) {
                $key = $item.ToLower(); $delay = $KeyDelay
            } else {
                $key = $item.Key; $delay = $item.Delay
            }
            if (-not $map.ContainsKey($key)) { Write-Output "skip unknown key: $key"; continue }
            if ($p) { [void](Assert-GameForeground $p.Id $h) }
            [NtlInject]::Key($map[$key], $HoldMs)
            Start-Sleep -Milliseconds $delay
        }
        Write-Output ("keys done: " + (($list | ForEach-Object { if ($_ -is [string]) { $_ } else { $_.Key } }) -join ' '))
    }
}

if ($Shot -ne '' -and $Action -ne 'shot') { Save-Shot $Shot }
