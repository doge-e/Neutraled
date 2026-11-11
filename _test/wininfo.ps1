param([string]$Proc = "ntl-gui")
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class WR2 {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
$p = Get-Process -Name $Proc -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output "NOT RUNNING: $Proc"; exit 1 }
$h = $p.MainWindowHandle
if ([WR2]::IsIconic($h)) { [WR2]::ShowWindow($h, 9) | Out-Null; Start-Sleep -Milliseconds 500 }
[WR2]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 400
$r = New-Object WR2+RECT
[WR2]::GetWindowRect($h, [ref]$r) | Out-Null
Write-Output ("handle=" + $h + " rect=" + $r.Left + "," + $r.Top + "," + $r.Right + "," + $r.Bottom)
Write-Output ("iconic=" + [WR2]::IsIconic($h) + " visible=" + [WR2]::IsWindowVisible($h))
