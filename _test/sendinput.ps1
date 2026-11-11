param(
    [string]$Keys = "5A",
    [int]$HoldMs = 120,
    [string]$Out = ""
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;

public class SInput {
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT {
        public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern ushort MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    public static readonly IntPtr TOPMOST = new IntPtr(-1);
    public const uint NOMOVE = 0x0002, NOSIZE = 0x0001, SHOW = 0x0040;
    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    public static void Key(ushort vk, int holdMs) {
        ushort scan = MapVirtualKey(vk, 0);
        var down = new INPUT { type = INPUT_KEYBOARD };
        down.U.ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = 0 };
        var up = new INPUT { type = INPUT_KEYBOARD };
        up.U.ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = KEYEVENTF_KEYUP };
        SendInput(1, new[] { down }, Marshal.SizeOf(typeof(INPUT)));
        System.Threading.Thread.Sleep(holdMs);
        SendInput(1, new[] { up }, Marshal.SizeOf(typeof(INPUT)));
        System.Threading.Thread.Sleep(200);
    }

    public static void FocusWindow(IntPtr h) {
        SetWindowPos(h, TOPMOST, 0, 0, 0, 0, NOMOVE | NOSIZE | SHOW);
        uint pid; uint targetThread = GetWindowThreadProcessId(h, out pid);
        uint myThread = GetCurrentThreadId();
        AttachThreadInput(myThread, targetThread, true);
        ShowWindow(h, 9);
        BringWindowToTop(h);
        SetForegroundWindow(h);
        AttachThreadInput(myThread, targetThread, false);
    }
}
"@

$p = Get-Process -Name 'DELTARUNE' -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output 'NOT RUNNING'; exit 1 }
$h = $p.MainWindowHandle
[SInput]::FocusWindow($h)
Start-Sleep -Milliseconds 800
Write-Output ('fg_match=' + ([SInput]::GetForegroundWindow() -eq $h))

foreach ($k in $Keys.Split(',')) {
    if ($k.Trim() -eq '') { continue }
    [SInput]::Key([ushort][Convert]::ToInt32($k, 16), $HoldMs)
}

if ($Out -ne "") {
    Start-Sleep -Milliseconds 600
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
    $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Output 'saved'
}
