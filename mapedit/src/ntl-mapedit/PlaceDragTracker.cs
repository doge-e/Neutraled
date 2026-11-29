using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// Deduplicator for continuous placement while dragging with the place tool (P0-9).
///
/// The requirement is "hold the left button and drag across an area to place one along the path": on press, place the one under the cursor first, then each time the cursor enters
/// a cell not yet placed in this drag, place another one; dragging back and forth over the same cell does not re-place (otherwise one drag would pile up dozens of duplicate instances,
/// and undoing that is painful too). Cleared on release; the next drag starts counting afresh.
///
/// This is kept as pure logic independent of WinForms / the document, so the self-test can feed a series of mouse world coordinates directly
/// and assert "placement count + dedup" instead of relying on someone dragging the window.
/// </summary>
public sealed class PlaceDragTracker
{
    private readonly HashSet<(int X, int Y)> _placed = new();

    /// <summary>Whether this drag is currently pressed (after Begin, before End).</summary>
    public bool Active { get; private set; }

    /// <summary>Number of cells already placed in this drag (after dedup).</summary>
    public int Count => _placed.Count;

    /// <summary>Called on press: resets the record and enters the pressed state.</summary>
    public void Begin()
    {
        Active = true;
        _placed.Clear();
    }

    /// <summary>Called on release: leaves the pressed state and discards the record.</summary>
    public void End()
    {
        Active = false;
        _placed.Clear();
    }

    /// <summary>
    /// Whether this cell is first reached in this drag: if so, record it and return true (the caller places the instance),
    /// otherwise return false (re-entering the same cell / not pressed yet both mean no placement).
    /// </summary>
    public bool ShouldPlace(int cellX, int cellY)
    {
        if (!Active) return false;
        return _placed.Add((cellX, cellY));
    }

    public bool Contains(int cellX, int cellY) => _placed.Contains((cellX, cellY));

    /// <summary>
    /// World coordinates → placement cell. Uses Round, not Floor, to match <c>CanvasPanel.SnapPoint</c>'s snapping rule,
    /// so "entered a new cell" and "snapped landing point changed" are the same event; the landing cell cannot jump while the cursor stays put.
    /// Negative coordinates (outside the room) are handled symmetrically too; an invalid grid size degrades to 1px.
    /// </summary>
    public static (int X, int Y) CellOf(PointF world, int gridSize)
    {
        int g = gridSize <= 0 ? 1 : gridSize;
        return ((int)MathF.Round(world.X / g), (int)MathF.Round(world.Y / g));
    }
}
