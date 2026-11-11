param([string]$Out = "E:\steam\steamapps\common\DELTARUNE\Neutraled\_test\shot.png", [string]$Keys = "")

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    public static readonly IntPtr TOPMOST = new IntPtr(-1);
    public const uint NOMOVE = 0x0002, NOSIZE = 0x0001, SHOW = 0x0040;
    public const uint KD = 0x0100, KU = 0x0101;
}
"@

$p = Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { Write-Output 'NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle

if ($Keys -ne "") {
    foreach ($k in $Keys.Split(',')) {
        $vk = [Convert]::ToInt32($k, 16)
        [W]::PostMessage($h, [W]::KD, [IntPtr]$vk, [IntPtr]0) | Out-Null
        Start-Sleep -Milliseconds 70
        [W]::PostMessage($h, [W]::KU, [IntPtr]$vk, [IntPtr]0) | Out-Null
        Start-Sleep -Milliseconds 200
    }
    Start-Sleep -Milliseconds 500
}

[W]::SetWindowPos($h, [W]::TOPMOST, 0, 0, 0, 0, [W]::NOMOVE -bor [W]::NOSIZE -bor [W]::SHOW) | Out-Null
Start-Sleep -Milliseconds 700

$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output ("saved " + $Out)
