param(
    [string]$Clicks = "",           # "x,y;x,y" absolute screen coordinates, clicked in order
    [int]$DelayMs = 900,
    [string]$Out = "",
    [switch]$NoShot
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class GA {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    public static readonly IntPtr TOPMOST = new IntPtr(-1);
    public const uint NOMOVE = 0x0002, NOSIZE = 0x0001, SHOW = 0x0040;
    public const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004;
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(140);
        mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(70);
        mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }
}
"@

$p = Get-Process -Name 'ntl-gui' -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output 'GUI NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle
[GA]::ShowWindow($h, 9) | Out-Null
[GA]::SetWindowPos($h, [GA]::TOPMOST, 0, 0, 0, 0, [GA]::NOMOVE -bor [GA]::NOSIZE -bor [GA]::SHOW) | Out-Null
[GA]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 700

if ($Clicks -ne "") {
    foreach ($c in $Clicks.Split(';')) {
        if ($c.Trim() -eq '') { continue }
        $parts = $c.Split(',')
        if ($parts.Length -ne 2) { continue }
        [GA]::Click([int]$parts[0], [int]$parts[1])
        Write-Output ('clicked ' + $c)
        Start-Sleep -Milliseconds $DelayMs
    }
}

if (-not $NoShot -and $Out -ne "") {
    $r = New-Object GA+RECT
    [GA]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $ht)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size($w, $ht)))
    $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Output ('saved ' + $w + 'x' + $ht)
}
