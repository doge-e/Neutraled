using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace NtlMapEdit;

/// <summary>
/// 输入法（IME）与编辑器快捷键的冲突处理。
///
/// 中文 Windows 默认开着微软拼音：画布有焦点时按 R / V / H 这类字母键，按键会先进输入法组字
/// （右下角弹候选框），WinForms 的 KeyDown 根本收不到 —— 表现为「快捷键失灵」，而 Ctrl+A
/// 这类带修饰键的组合不受影响（IME 不拦）。这是真实用户会遇到的，不是测试环境噪音。
///
/// 修法：控件获得焦点时用 imm32!ImmAssociateContext(hwnd, IntPtr.Zero) 解绑该窗口的输入上下文，
/// 失焦时装回原来的 HIMC。只影响这一个控件，不改变系统的输入法状态与其它控件的行为。
///
/// 平台 API 不可用（imm32 缺失/调用失败/handle 尚未创建）时全部静默降级：
/// 返回 IntPtr.Zero 且不抛异常，编辑器照常工作，只是 IME 仍然会吞字母键。
/// </summary>
internal static class ImmInput
{
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    /// <summary>
    /// 解绑控件的输入上下文，返回原来的 HIMC（交给 <see cref="Restore"/> 保存）。
    /// 原来就没有关联（返回 IntPtr.Zero）时 Restore 不会做任何事。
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
            return IntPtr.Zero;   // imm32 不可用：不影响编辑
        }
    }

    /// <summary>把 <see cref="Detach"/> 保存的 HIMC 装回控件（零值 = 原本没有，忽略）。</summary>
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
            // 与 Detach 同理：恢复失败只是 IME 继续抢键，不能把焦点切换变成异常
        }
    }
}
