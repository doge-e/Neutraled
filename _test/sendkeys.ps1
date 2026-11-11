Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class SK {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    public static readonly IntPtr TOPMOST = new IntPtr(-1);
    public const uint NOMOVE = 0x0002, NOSIZE = 0x0001, SHOW = 0x0040;
}
"@
$p = Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { Write-Output 'NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle
[SK]::SetWindowPos($h, [SK]::TOPMOST, 0,0,0,0, [SK]::NOMOVE -bor [SK]::NOSIZE -bor [SK]::SHOW) | Out-Null
Start-Sleep -Milliseconds 400
[SK]::ShowWindow($h, 6) | Out-Null
Start-Sleep -Milliseconds 300
[SK]::ShowWindow($h, 9) | Out-Null
Start-Sleep -Milliseconds 700
[SK]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 800
Write-Output ('fg=' + ([SK]::GetForegroundWindow() -eq $h))
[System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
Start-Sleep -Milliseconds 1500
[System.Windows.Forms.SendKeys]::SendWait("z")
Start-Sleep -Seconds 2
Write-Output 'sent'
