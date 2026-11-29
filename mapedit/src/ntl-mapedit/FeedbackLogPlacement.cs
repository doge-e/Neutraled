using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// Placement math for the "activity log" window (<see cref="FeedbackLogDialog"/>): clamps the
/// ideal position — inset from the canvas's bottom-right corner — into the available work area. A pure function that touches no UI state, so self-tests can assert its bounds without a window.
///
/// Units: the caller must pass everything in the same unit. The current call sites pass <c>PointToScreen</c>, <c>Control.Size</c> and
/// <c>Screen.WorkingArea</c>; measured (in both this machine's 96 DPI and a faked WM_DPICHANGED 144 DPI state)
/// that <c>Control.Size</c> always equals <c>GetWindowRect</c> and <c>PointToScreen</c> always equals <c>ClientToScreen</c>,
/// so all three are physical pixels and no unit mixing occurs under DPI. See docs/FEEDBACK_LOG_DPI_REVIEW.md for the evidence and the verification boundary.
/// </summary>
public static class FeedbackLogPlacement
{
    /// <summary>Minimum padding from each edge of the work area.</summary>
    public const int Margin = 8;

    /// <summary>Ideal position: how far to step in from the canvas's right edge.</summary>
    public const int RightInset = 16;

    /// <summary>Ideal position: how far to step in from the canvas's bottom edge (leaves room for the bottom feedback strip).</summary>
    public const int BottomInset = 40;

    /// <summary>
    /// Puts the window just inside the canvas's bottom-right corner, then clamps it into <paramref name="workingArea"/>.
    /// When the window is larger than the work area the upper bound lands left of the lower bound; it then degrades to hugging the work area's top-left corner within <see cref="Margin"/> —
    /// that is, the top-left corner is guaranteed visible and the bottom-right is not (physically impossible).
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
