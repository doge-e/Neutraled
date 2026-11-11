param(
    [string]$Proc = "ntl-gui",
    [string]$Out = "E:\steam\steamapps\common\DELTARUNE\Neutraled\_test\win.png"
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W4 {
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    public static readonly IntPtr TOPMOST = new IntPtr(-1);
    public static readonly IntPtr NOTOPMOST = new IntPtr(-2);
    public const uint NOMOVE = 0x0002, NOSIZE = 0x0001, SHOW = 0x0040;
}
"@

$p = Get-Process -Name $Proc -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output "NOT RUNNING: $Proc"; exit 1 }
$h = $p.MainWindowHandle
if ([W4]::IsIconic($h)) { [W4]::ShowWindow($h, 9) | Out-Null; Start-Sleep -Milliseconds 600 }
[W4]::SetWindowPos($h, [W4]::TOPMOST, 0, 0, 0, 0, [W4]::NOMOVE -bor [W4]::NOSIZE -bor [W4]::SHOW) | Out-Null
Start-Sleep -Milliseconds 900

$r = New-Object W4+RECT
[W4]::GetWindowRect($h, [ref]$r) | Out-Null
$wd = $r.Right - $r.Left
$ht = $r.Bottom - $r.Top
$bmp = New-Object System.Drawing.Bitmap($wd, $ht)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$sz = New-Object System.Drawing.Size($wd, $ht)
$g.CopyFromScreen($r.Left, $r.Top, 0, 0, $sz)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
[W4]::SetWindowPos($h, [W4]::NOTOPMOST, 0, 0, 0, 0, [W4]::NOMOVE -bor [W4]::NOSIZE) | Out-Null
Write-Output ("saved " + $wd + "x" + $ht)
