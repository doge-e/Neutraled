using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>How a name-based room jump resolved against the current room-list filter.</summary>
public enum RoomJumpKind
{
    /// <summary>The target room exists and its row is visible; select that row and open it.</summary>
    Visible,
    /// <summary>The target room exists but the current filter hides its row; clear the filter first, then open it.</summary>
    HiddenByFilter,
    /// <summary>No room with that name exists in this chapter's room table; the caller must report a failure.</summary>
    NotFound,
}

/// <summary>Result of resolving a room name against the full room table and the current filter.</summary>
public readonly record struct RoomJump(RoomJumpKind Kind, UndertaleRoom? Room);

/// <summary>
/// Pure decision logic behind the room list: filter matching, "which row should be selected after a rebuild"
/// and name-based jumps. Kept out of EditorForm so the self-test can exercise the decisions without a window.
/// </summary>
public static class RoomListNav
{
    /// <summary>Case-insensitive substring match. An empty filter matches everything (same rule as the inline code it replaces).</summary>
    public static bool MatchesFilter(string? name, string? filter)
    {
        var f = (filter ?? string.Empty).Trim();
        if (f.Length == 0) return true;
        return (name ?? string.Empty).Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Looks a room up by name in the full room table (case-insensitive). This deliberately searches every room rather than the
    /// filtered rows: a jump must not fail just because the target is hidden by the filter.
    /// </summary>
    public static UndertaleRoom? FindRoom(IEnumerable<UndertaleRoom>? rooms, string? name)
    {
        if (rooms == null || string.IsNullOrWhiteSpace(name)) return null;
        foreach (var room in rooms)
        {
            if (room == null) continue;
            if (string.Equals(GameData.Name(room.Name), name, StringComparison.OrdinalIgnoreCase)) return room;
        }
        return null;
    }

    /// <summary>
    /// Resolves a name-based jump. Never guesses: a missing room is NotFound (the caller reports failure), and a room hidden by
    /// the filter is HiddenByFilter so the caller can clear the filter instead of silently jumping nowhere.
    /// </summary>
    public static RoomJump ResolveJump(IEnumerable<UndertaleRoom>? rooms, string? name, Func<UndertaleRoom, bool>? isVisible)
    {
        var room = FindRoom(rooms, name);
        if (room == null) return new RoomJump(RoomJumpKind.NotFound, null);
        if (isVisible != null && !isVisible(room)) return new RoomJump(RoomJumpKind.HiddenByFilter, room);
        return new RoomJump(RoomJumpKind.Visible, room);
    }

    /// <summary>
    /// Which row a rebuilt list should select: the current room when it survived the filter, otherwise nothing (-1).
    /// The old code fell back to the first row, so the highlight claimed a room that was not actually open.
    /// </summary>
    public static int SelectedRowAfterRebuild(IReadOnlyList<UndertaleRoom?>? rows, UndertaleRoom? current)
    {
        if (rows == null || current == null) return -1;
        for (int i = 0; i < rows.Count; i++)
            if (ReferenceEquals(rows[i], current)) return i;
        return -1;
    }

    /// <summary>One row of the room list: the pure-data half of EditorForm.RoomRow (a group header has Room == null).</summary>
    public sealed record RoomListRow(
        UndertaleRoom? Room, string Name, bool IsHeader, int Depth, int Order, string Tag, bool RemovedFromOrder)
    {
        /// <summary>Whether this row opens a room (group headers do not).</summary>
        public bool IsSelectableRoom => !IsHeader && Room != null;
    }

    /// <summary>
    /// Builds the rows a rebuilt room list shows: group headers disappear while a filter is active, only rooms matching the
    /// filter remain, and the "Detached" badge takes precedence over the story-flow tag. The selected index is the current room
    /// when the filter kept it, otherwise -1 - never the first row, which used to highlight a room that was not open.
    /// </summary>
    public static (List<RoomListRow> Rows, int SelectedIndex) BuildRows(
        IReadOnlyList<RoomFlowEntry>? entries, string? filter, Func<UndertaleRoom, bool>? isRemoved, UndertaleRoom? current)
    {
        var rows = new List<RoomListRow>(entries?.Count ?? 0);
        var selectable = new List<UndertaleRoom?>(entries?.Count ?? 0);
        bool searching = (filter ?? string.Empty).Trim().Length > 0;
        if (entries != null)
        {
            foreach (var ent in entries)
            {
                if (ent == null) continue;
                if (ent.IsHeader)
                {
                    if (searching) continue; // Flat while searching, group headers are not shown
                    rows.Add(new RoomListRow(null, ent.Name, true, 0, 0, ent.Tag, false));
                    selectable.Add(null);
                    continue;
                }
                if (!MatchesFilter(ent.Name, filter)) continue;
                var room = ent.Room!;
                bool removed = isRemoved != null && isRemoved(room);
                rows.Add(new RoomListRow(
                    room,
                    ent.Name,
                    false,
                    searching ? 0 : ent.Depth,
                    searching ? 0 : ent.Order,
                    searching ? "" : (removed ? "Detached" : ent.Tag),
                    removed));
                selectable.Add(room);
            }
        }
        return (rows, SelectedRowAfterRebuild(selectable, current));
    }

    // ------------------------------------------------------------ task 21: filter discoverability

    /// <summary>
    /// Where the filter text hits the room name (first case-insensitive occurrence). Used by the owner-drawn row to paint the
    /// matched characters with a highlight instead of leaving the user to eyeball which part matched.
    /// Returns (-1, 0) when the filter is empty or does not occur.
    /// </summary>
    public static (int Start, int Length) MatchSpan(string? name, string? filter)
    {
        string f = (filter ?? string.Empty).Trim();
        if (f.Length == 0) return (-1, 0);
        int at = (name ?? string.Empty).IndexOf(f, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? (-1, 0) : (at, f.Length);
    }

    /// <summary>
    /// Number of real rooms in the flow entries: group headers are separators, not rooms, so they are never counted
    /// (the counter must not read "149 / 147").
    /// </summary>
    public static int CountRooms(IReadOnlyList<RoomFlowEntry>? entries)
    {
        int n = 0;
        if (entries == null) return 0;
        for (int i = 0; i < entries.Count; i++)
            if (entries[i] != null && !entries[i].IsHeader) n++;
        return n;
    }

    /// <summary>Number of real room rows a rebuilt list actually shows (group headers excluded).</summary>
    public static int CountRoomRows(IReadOnlyList<RoomListRow>? rows)
    {
        int n = 0;
        if (rows == null) return 0;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i] != null && !rows[i].IsHeader) n++;
        return n;
    }

    /// <summary>"12 / 147": the number of matching rooms out of all real rooms. Always the same shape so the label never jumps around.</summary>
    public static string CountLabel(int matched, int total) => matched.ToString() + " / " + total.ToString();

    /// <summary>
    /// True when a filter is active but no room matches: the list then shows the "no rooms match" hint instead of an
    /// empty (and easily mistaken for a broken) box. An empty list without a filter is not an empty result.
    /// </summary>
    public static bool IsEmptyResult(string? filter, int matched)
        => (filter ?? string.Empty).Trim().Length > 0 && matched == 0;
}
