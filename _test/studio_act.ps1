param([string]$Clicks = "", [string]$Keys = "", [int]$DelayMs = 600)
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class SA {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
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
$p = Get-Process -Name 'ntl-gui' -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output 'STUDIO NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle
[SA]::ShowWindow($h, 9) | Out-Null
Start-Sleep -Milliseconds 300
[SA]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 700
Write-Output ('fg=' + ([SA]::GetForegroundWindow() -eq $h))

if ($Clicks -ne "") {
    foreach ($c in $Clicks.Split(';')) {
        if ($c.Trim() -eq '') { continue }
        $pr = $c.Split(',')
        if ($pr.Length -ne 2) { continue }
        [SA]::Click([int]$pr[0], [int]$pr[1])
        Write-Output ('clicked ' + $c)
        Start-Sleep -Milliseconds $DelayMs
    }
}
if ($Keys -ne "") {
    foreach ($k in $Keys.Split('|')) {
        if ($k.Trim() -eq '' -and $k -ne ' ') { continue }
        switch ($k) {
            'END'   { [System.Windows.Forms.SendKeys]::SendWait('^{END}') }
            'ENTER' { [System.Windows.Forms.SendKeys]::SendWait('{ENTER}') }
            'CTRLSPACE' { [System.Windows.Forms.SendKeys]::SendWait('^ ') }
            default { [System.Windows.Forms.SendKeys]::SendWait($k) }
        }
        Start-Sleep -Milliseconds 300
    }
    Write-Output ('keys: ' + $Keys)
}
