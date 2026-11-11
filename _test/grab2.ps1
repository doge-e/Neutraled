param(
    [string]$Out = "E:\steam\steamapps\common\DELTARUNE\Neutraled\_test\shot.png",
    [string]$Keys = "",
    [switch]$Focus
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W2 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public const uint KEYUP = 2;
    public static void Tap(byte vk) {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(70);
        keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
        System.Threading.Thread.Sleep(180);
    }
}
"@

$p = Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { Write-Output 'NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle

if ($Focus) {
    [W2]::ShowWindow($h, 6) | Out-Null
    Start-Sleep -Milliseconds 250
    [W2]::ShowWindow($h, 9) | Out-Null
    Start-Sleep -Milliseconds 500
    [W2]::SetForegroundWindow($h) | Out-Null
    Start-Sleep -Milliseconds 600
    $fg = [W2]::GetForegroundWindow()
    Write-Output ("foreground_match=" + ($fg -eq $h))
}

if ($Keys -ne "") {
    foreach ($k in $Keys.Split(',')) {
        $vk = [Convert]::ToInt32($k, 16)
        [W2]::Tap([byte]$vk)
    }
    Start-Sleep -Milliseconds 400
}

$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output "saved"
