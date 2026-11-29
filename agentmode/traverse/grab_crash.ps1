# grab_crash.ps1 — grab the window/dialog text of the DELTARUNE process (for Code Error attribution)
# Output: JSON to the file given by -Out (UTF-8), independent of the console encoding
param([string]$Out = "crash-window.json", [string]$ProcName = "DELTARUNE")

$ErrorActionPreference = "Stop"
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public class WinText {
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lp);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumWindowsProc cb, IntPtr lp);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    public delegate bool EnumWindowsProc(IntPtr h, IntPtr lp);

    public static string Text(IntPtr h) {
        var sb = new StringBuilder(4096);
        GetWindowTextW(h, sb, sb.Capacity);
        return sb.ToString();
    }
    public static string Cls(IntPtr h) {
        var sb = new StringBuilder(256);
        GetClassNameW(h, sb, sb.Capacity);
        return sb.ToString();
    }
    public static List<IntPtr> TopWindows(uint target) {
        var list = new List<IntPtr>();
        EnumWindows((h, lp) => {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == target) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }
    public static List<IntPtr> Children(IntPtr root) {
        var list = new List<IntPtr>();
        EnumChildWindows(root, (h, lp) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
}
"@

$p = Get-Process -Name $ProcName -ErrorAction SilentlyContinue
if (-not $p) {
    $obj = @{ alive = $false; windows = @() }
} else {
    $wins = @()
    foreach ($h in [WinText]::TopWindows([uint32]$p.Id)) {
        $kids = @()
        foreach ($c in [WinText]::Children($h)) {
            $kids += @{ cls = [WinText]::Cls($c); text = [WinText]::Text($c) }
        }
        $wins += @{
            title = [WinText]::Text($h)
            cls   = [WinText]::Cls($h)
            visible = [WinText]::IsWindowVisible($h)
            children = $kids
        }
    }
    $obj = @{ alive = $true; pid = $p.Id; windows = $wins }
}
$json = $obj | ConvertTo-Json -Depth 6
[System.IO.File]::WriteAllText((Join-Path (Get-Location) $Out), $json, (New-Object System.Text.UTF8Encoding($false)))
Write-Output ("ok -> " + $Out)
