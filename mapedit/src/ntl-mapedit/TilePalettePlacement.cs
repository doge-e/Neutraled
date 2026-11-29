using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// Placement math for the tile palette window (<see cref="TilePaletteDialog"/>): prefer hugging the right side of the editor window,
/// then overlap one ring to the left so the two windows look joined, then clamp the whole thing into the current screen's working area. Pure function, no UI state,
/// so the bounds can be asserted from a self-test without a window.
///
/// Note two existing policies that differ from intuition (this round only extracts them, does not change them):
/// 1. There is **no** "flip to the left when the right side does not fit" branch. When the right side is short on space the window keeps moving left (covering the editor's right part),
///    with the lower bound being the working area's left edge plus <see cref="Margin"/>; only when the editor window itself extends past the working area's right edge
///    does the upper bound <c>workingArea.Right - popupSize.Width - Margin</c> actually take effect.
/// 2. When the window is wider/taller than the working area it degrades to "right/bottom aligned", i.e. the left/top overflows the working area
///    (the opposite trade-off from <see cref="FeedbackLogPlacement"/>, which keeps the top-left visible).
///
/// Units: <c>Form.Bounds</c>, <c>Form.Size</c> and <c>Screen.WorkingArea</c> were measured to be physical pixels alike,
/// so there is no unit mixing under DPI. See docs/FEEDBACK_LOG_DPI_REVIEW.md for evidence.
/// </summary>
public static class TilePalettePlacement
{
    /// <summary>Minimum gap from each side of the working area.</summary>
    public const int Margin = 8;

    /// <summary>How far to overlap to the left when hugging the editor's right edge (makes the two windows look joined).</summary>
    public const int OverlapRight = 24;

    /// <summary>Vertical offset from the editor's top edge (roughly below the toolbar).</summary>
    public const int OwnerTopOffset = 90;

    /// <summary>
    /// Computes the palette window's top-left: X is the lesser of "editor's right edge minus <see cref="OverlapRight"/>" and the working area's right edge,
    /// and no less than the working area's left edge plus <see cref="Margin"/>; Y is the lesser of "editor's top edge plus <see cref="OwnerTopOffset"/>" and
    /// the working area's bottom edge, and no less than the working area's top edge plus <see cref="Margin"/>.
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
