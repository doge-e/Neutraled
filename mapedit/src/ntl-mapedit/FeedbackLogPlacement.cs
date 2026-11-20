using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// 「操作记录」窗口（<see cref="FeedbackLogDialog"/>）的落点计算：把「画布右下角再让进一圈」的
/// 理想位置夹进可用工作区。纯函数、不碰任何 UI 状态，因此可以脱离窗口在自测里断言边界。
///
/// 单位：调用方必须传入同一单位。当前调用点传 <c>PointToScreen</c>、<c>Control.Size</c> 与
/// <c>Screen.WorkingArea</c>；实测（本机 96 DPI 与伪造 WM_DPICHANGED 的 144 DPI 两种状态下）
/// <c>Control.Size</c> 恒等于 <c>GetWindowRect</c>、<c>PointToScreen</c> 恒等于 <c>ClientToScreen</c>，
/// 三者同为物理像素，不存在 DPI 下的单位混用。证据与验证边界见 docs/FEEDBACK_LOG_DPI_REVIEW.md。
/// </summary>
public static class FeedbackLogPlacement
{
    /// <summary>距工作区四边的最小留白。</summary>
    public const int Margin = 8;

    /// <summary>理想位置：相对画布右边缘再让进的距离。</summary>
    public const int RightInset = 16;

    /// <summary>理想位置：相对画布底边再让进的距离（给底部反馈贴条留位）。</summary>
    public const int BottomInset = 40;

    /// <summary>
    /// 把窗口落在「画布右下角内侧」，再夹进 <paramref name="workingArea"/>。
    /// 窗口比工作区还大时上界会跑到下界左边，此时退化为紧贴工作区左上角的<see cref="Margin"/>内——
    /// 也就是保证左上角可见，不保证右下角（物理上做不到）。
    /// </summary>
    public static Point Clamp(Point canvasOrigin, Size canvasSize, Size popupSize, Rectangle workingArea)
    {
        int x = Math.Max(workingArea.Left + Margin,
            Math.Min(canvasOrigin.X + canvasSize.Width - popupSize.Width - RightInset,
                     workingArea.Right - popupSize.Width - Margin));
        int y = Math.Max(workingArea.Top + Margin,
            Math.Min(canvasOrigin.Y + canvasSize.Height - popupSize.Height - BottomInset,
                     workingArea.Bottom - popupSize.Height - Margin));
        return new Point(x, y);
    }
}
