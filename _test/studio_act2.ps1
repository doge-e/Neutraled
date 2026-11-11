param([string]$Clicks = "", [string]$Keys = "", [int]$DelayMs = 600)
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class SA2 {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr h);
  public const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004;
  public static void Click(int x, int y) {
    SetCursorPos(x, y);
    System.Threading.Thread.Sleep(120);
    mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
    System.Threading.Thread.Sleep(70);
    mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
  }
  public static void ForceFocus(IntPtr h) {
    uint pid; uint tt = GetWindowThreadProcessId(h, out pid);
    uint mt = GetCurrentThreadId();
    AttachThreadInput(mt, tt, true);
    ShowWindow(h, 9);
    BringWindowToTop(h);
    SetForegroundWindow(h);
    SetFocus(h);
    AttachThreadInput(mt, tt, false);
  }
}
"@
$p = Get-Process -Name 'ntl-gui' -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output 'STUDIO NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle
[SA2]::ForceFocus($h)
Start-Sleep -Milliseconds 800
Write-Output ('fg=' + ([SA2]::GetForegroundWindow() -eq $h))

if ($Clicks -ne "") {
    foreach ($c in $Clicks.Split(';')) {
        if ($c.Trim() -eq '') { continue }
        $pr = $c.Split(',')
        [SA2]::Click([int]$pr[0], [int]$pr[1])
        Write-Output ('clicked ' + $c)
        Start-Sleep -Milliseconds $DelayMs
    }
}
if ($Keys -ne "") {
    foreach ($k in $Keys.Split('|')) {
        switch ($k) {
            'CTRLSPACE' { [System.Windows.Forms.SendKeys]::SendWait('^ ') }
            'ENTER' { [System.Windows.Forms.SendKeys]::SendWait('{ENTER}') }
            'END' { [System.Windows.Forms.SendKeys]::SendWait('^{END}') }
            default { if ($k -ne '') { [System.Windows.Forms.SendKeys]::SendWait($k) } }
        }
        Start-Sleep -Milliseconds 300
    }
}
