using System;
using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// Window "off-screen reclaim": pulls a window rectangle that has left the working area back into it.
///
/// Difference from <see cref="FeedbackLogPlacement"/> / <see cref="TilePalettePlacement"/> (which is why they cannot be reused):
/// those two compute the "ideal anchor for first opening" — calling them always moves the window back to the anchor and would override the user's manual placement;
/// this function computes "the window is already open, the position is the user's choice, pull it back only when it leaves the working area",
/// and **returns it unchanged** when it lies inside the working area, so it can be called repeatedly and idempotently.
///
/// Degenerate case: a window larger than the working area cannot physically fit, so it is **aligned left/top** (keeping the title bar visible and still draggable),
/// matching <see cref="FeedbackLogPlacement"/>; <see cref="TilePalettePlacement"/>'s first-open policy is
/// right/bottom aligned — the two differ, which is each one's existing tradeoff and is not unified here.
///
/// Units: same as the caller (measured in this repo, Bounds / WorkingArea are both physical pixels; see docs/FEEDBACK_LOG_DPI_REVIEW.md).
/// </summary>
public static class WindowPlacementClamp
{
    /// <summary>Whether the window lies fully inside the working area (exactly touching the right/bottom edge counts, matching <see cref="Rectangle.Contains(Rectangle)"/>).</summary>
    public static bool IsFullyInside(Rectangle bounds, Rectangle workingArea)
        => workingArea.Contains(bounds);

    /// <summary>
    /// Clamps <paramref name="bounds"/> into <paramref name="workingArea"/>: size unchanged, only the top-left corner moves;
    /// returns it unchanged when already inside (no reordering, no snapping).
    /// </summary>
    public static Rectangle ClampInto(Rectangle bounds, Rectangle workingArea)
    {
        // When the window is larger than the working area the upper bound lands left of the lower bound; one more Max outside degrades it to the working area's top-left corner.
        int maxX = Math.Max(workingArea.Left, workingArea.Right - bounds.Width);
        int maxY = Math.Max(workingArea.Top, workingArea.Bottom - bounds.Height);
        int x = Math.Min(Math.Max(workingArea.Left, bounds.Left), maxX);
        int y = Math.Min(Math.Max(workingArea.Top, bounds.Top), maxY);
        return new Rectangle(x, y, bounds.Width, bounds.Height);
    }
}
