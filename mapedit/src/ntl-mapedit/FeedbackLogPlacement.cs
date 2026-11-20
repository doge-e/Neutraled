using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// 「操作记录」窗口（<see cref="FeedbackLogDialog"/>）的落点计算：把「画布右下角再让进一圈」的
/// 理想位置夹进可用工作区。纯函数、不碰任何 UI 状态，因此可以脱离窗口在自测里断言边界。
///
/// 单位：调用方必须传入同一单位。当前调用点传的是 <c>PointToScreen</c>（物理像素）与
/// <c>Control.Size</c>（PerMonitorV2 下的逻辑像素）——这是既有行为，本轮原样保留；
/// 非 100% DPI 下两者不一致的风险见 docs/EDITORFORM_EXTRACTION_04.md。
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
