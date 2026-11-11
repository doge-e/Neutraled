param([string]$Clicks = "", [int]$DelayMs = 700)
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class CK {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  public const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004;
  public static void Click(int x, int y) {
    SetCursorPos(x, y);
    System.Threading.Thread.Sleep(120);
    mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
    System.Threading.Thread.Sleep(70);
    mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
  }
}
"@
foreach ($c in $Clicks.Split(';')) {
    if ($c.Trim() -eq '') { continue }
    $p = $c.Split(',')
    if ($p.Length -ne 2) { continue }
    [CK]::Click([int]$p[0], [int]$p[1])
    Write-Output ("clicked " + $c)
    Start-Sleep -Milliseconds $DelayMs
}
