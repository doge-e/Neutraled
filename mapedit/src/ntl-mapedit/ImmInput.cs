using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace NtlMapEdit;

/// <summary>
/// Handling of conflicts between the IME and editor shortcuts.
///
/// Chinese Windows has Microsoft Pinyin on by default: with the canvas focused, letter keys like R / V / H go into IME composition first
/// (a candidate box pops up at the bottom right) and WinForms KeyDown never sees them — the shortcuts "just stop working", while Ctrl+A
/// and other modified combos are unaffected (the IME does not intercept them). Real users hit this, it is not test-environment noise.
///
/// Fix: when the control gains focus, unbind its input context with imm32!ImmAssociateContext(hwnd, IntPtr.Zero),
/// and restore the previous HIMC on focus loss. This affects only this control, not the system IME state or other controls' behavior.
///
/// When the platform API is unavailable (imm32 missing / call failed / handle not created yet) everything degrades silently:
/// returns IntPtr.Zero without throwing, and the editor keeps working, except the IME still swallows letter keys.
/// </summary>
internal static class ImmInput
{
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    /// <summary>
    /// Unbinds the control's input context and returns the previous HIMC (saved for <see cref="Restore"/>).
    /// When there was no association (returns IntPtr.Zero), Restore does nothing.
    /// </summary>
    public static IntPtr Detach(Control control)
    {
        try
        {
            var handle = control.IsHandleCreated ? control.Handle : IntPtr.Zero;
            if (handle == IntPtr.Zero) return IntPtr.Zero;
            return ImmAssociateContext(handle, IntPtr.Zero);
        }
        catch
        {
            return IntPtr.Zero;   // imm32 unavailable: editing is unaffected
        }
    }

    /// <summary>Restores the HIMC saved by <see cref="Detach"/> onto the control (zero = none existed, ignored).</summary>
    public static void Restore(Control control, IntPtr saved)
    {
        if (saved == IntPtr.Zero) return;
        try
        {
            var handle = control.IsHandleCreated ? control.Handle : IntPtr.Zero;
            if (handle != IntPtr.Zero) ImmAssociateContext(handle, saved);
        }
        catch
        {
            // Same as Detach: a failed restore only means the IME keeps grabbing keys; focus changes must not throw
        }
    }
}
