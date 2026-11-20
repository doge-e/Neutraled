using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// 「瓦片调色板」窗口（<see cref="TilePaletteDialog"/>）的落点计算：优先贴在编辑器窗口右侧、
/// 再往左叠一圈做出衔接感，然后整体夹进当前屏幕的可用工作区。纯函数、不碰 UI 状态，
/// 因此可以脱离窗口在自测里断言边界。
///
/// 注意两处与「直觉」不同的既有策略（本轮只提取，不改变）：
/// 1. **没有**「右侧放不下就翻到左侧」的分支。右侧空间不足时窗口继续往左移（会压住编辑器右部），
///    下限是工作区左侧 <see cref="Margin"/>；只有在编辑器窗口本身超出工作区右缘时，
///    <c>workingArea.Right - popupSize.Width - Margin</c> 这个上界才会真正生效。
/// 2. 窗口比工作区还宽/高时退化为「右/下对齐」，即左/上会溢出工作区
///    （与 <see cref="FeedbackLogPlacement"/> 的「保证左上角可见」是相反取舍）。
///
/// 单位：<c>Form.Bounds</c>、<c>Form.Size</c> 与 <c>Screen.WorkingArea</c> 实测同为物理像素，
/// 不存在 DPI 下的单位混用。证据见 docs/FEEDBACK_LOG_DPI_REVIEW.md。
/// </summary>
public static class TilePalettePlacement
{
    /// <summary>距工作区四边的最小留白。</summary>
    public const int Margin = 8;

    /// <summary>贴编辑器右缘时向左叠的距离（让两个窗口看起来连在一起）。</summary>
    public const int OverlapRight = 24;

    /// <summary>相对编辑器顶边的垂直偏移（大约落在工具栏下方）。</summary>
    public const int OwnerTopOffset = 90;

    /// <summary>
    /// 计算调色板窗口左上角：X 取「贴着编辑器右缘再叠 <see cref="OverlapRight"/>」与工作区右界的较小者，
    /// 且不小于工作区左界加 <see cref="Margin"/>；Y 取「编辑器顶边下移 <see cref="OwnerTopOffset"/>」与
    /// 工作区底界的较小者，且不小于工作区上界加 <see cref="Margin"/>。
    /// </summary>
    public static Point Compute(Rectangle ownerBounds, Size popupSize, Rectangle workingArea)
    {
        int x = Math.Min(
            Math.Max(workingArea.Left + Margin, ownerBounds.Right - popupSize.Width - OverlapRight),
            workingArea.Right - popupSize.Width - Margin);
        int y = Math.Min(
            Math.Max(workingArea.Top + Margin, ownerBounds.Top + OwnerTopOffset),
            workingArea.Bottom - popupSize.Height - Margin);
        return new Point(x, y);
    }
}
