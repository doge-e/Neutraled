using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// 窗口「越界回收」：把已经越出工作区的窗口矩形拉回工作区内。
///
/// 与 <see cref="FeedbackLogPlacement"/> / <see cref="TilePalettePlacement"/> 的区别（因此不能复用它们）：
/// 那两个算的是「首次打开时的理想锚点」—— 只要调用就会把窗口挪回锚点，会覆盖用户手动摆放；
/// 本函数算的是「窗口已经开着、位置由用户决定，只在它越出工作区时拉回来」，
/// 落在工作区内时**原样返回**，因此可以幂等地重复调用。
///
/// 退化策略：窗口比工作区还大时物理上放不下，此时**左/上对齐**（保证标题栏可见、仍可拖动），
/// 与 <see cref="FeedbackLogPlacement"/> 一致；<see cref="TilePalettePlacement"/> 的首次打开策略是
/// 右/下对齐，两者不同，属于各自的既有取舍，不在本函数统一。
///
/// 单位：与调用方一致（本仓实测 Bounds / WorkingArea 同为物理像素，见 docs/FEEDBACK_LOG_DPI_REVIEW.md）。
/// </summary>
public static class WindowPlacementClamp
{
    /// <summary>窗口是否完整落在工作区内（右/下边缘恰好贴合算在内，与 <see cref="Rectangle.Contains(Rectangle)"/> 一致）。</summary>
    public static bool IsFullyInside(Rectangle bounds, Rectangle workingArea)
        => workingArea.Contains(bounds);

    /// <summary>
    /// 把 <paramref name="bounds"/> 夹进 <paramref name="workingArea"/>：尺寸不变，只移动左上角；
    /// 已在工作区内时原样返回（不重排、不吸附）。
    /// </summary>
    public static Rectangle ClampInto(Rectangle bounds, Rectangle workingArea)
    {
        // 窗口比工作区大时上界会算到下界左边，外层再 Max 一次即可退化为工作区左上角。
        int maxX = Math.Max(workingArea.Left, workingArea.Right - bounds.Width);
        int maxY = Math.Max(workingArea.Top, workingArea.Bottom - bounds.Height);
        int x = Math.Min(Math.Max(workingArea.Left, bounds.Left), maxX);
        int y = Math.Min(Math.Max(workingArea.Top, bounds.Top), maxY);
        return new Rectangle(x, y, bounds.Width, bounds.Height);
    }
}
