using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// P1-6: room resource order (data.Rooms = the ROOM resource table; room_goto(index) uses this table's index).
/// Only the order of data.Rooms is rearranged; room objects and names are untouched, as is GeneralInfo.RoomOrder (the player's flow order).
/// Every reference/name-based resolution path (doorRoom assignment, obj_room_*, UndertaleRoom references in bytecode) points at
/// the room object itself, so it still resolves to the same room after a reorder; what changes is the **resource index**, so hard-coded room_goto(number) is affected.
/// Purely static with explicit parameters, so self-tests can assert without creating a window.
/// </summary>
public static class RoomOrder
{
    /// <summary>The room's index in the ROOM resource table (= the index for room_goto); -1 when it is not in the table.</summary>
    public static int IndexOf(UndertaleData? data, UndertaleRoom? room)
    {
        if (data?.Rooms == null || room == null) return -1;
        for (int i = 0; i < data.Rooms.Count; i++)
            if (ReferenceEquals(data.Rooms[i], room)) return i;
        return -1;
    }

    /// <summary>Records room names in current resource order (for an undo order snapshot). Duplicate names are kept (paired by queue when restoring).</summary>
    public static List<string> SnapshotNames(UndertaleData? data)
    {
        var names = new List<string>();
        if (data?.Rooms == null) return names;
        foreach (var room in data.Rooms) names.Add(GameData.Name(room?.Name));
        return names;
    }

    /// <summary>Deduplicates and drops nulls, keeping the input order (for the room list's multi-selection).</summary>
    public static List<UndertaleRoom> DistinctRooms(IEnumerable<UndertaleRoom?>? rooms)
    {
        var list = new List<UndertaleRoom>();
        if (rooms == null) return list;
        var seen = new HashSet<UndertaleRoom>(ReferenceEqualityComparer.Instance);
        foreach (var room in rooms)
        {
            if (room == null) continue;
            if (seen.Add(room)) list.Add(room);
        }
        return list;
    }

    /// <summary>Moves room before beforeRoom (beforeRoom = null → move to the end). Returns the index after the move; -1 on failure.</summary>
    public static int MoveBefore(UndertaleData? data, UndertaleRoom? room, UndertaleRoom? beforeRoom)
    {
        int from = IndexOf(data, room);
        if (from < 0) return -1;
        if (beforeRoom == null) return MoveTo(data, room, data!.Rooms.Count - 1);
        int before = IndexOf(data, beforeRoom);
        if (before < 0) return -1;
        if (ReferenceEquals(room, beforeRoom)) return from;
        // When dragging, the user's mental model is "insert above the target row". Dragging forward (before < from) leaves before unaffected by RemoveAt,
        // while dragging backward (before > from) makes RemoveAt shift before one slot earlier — uncorrected, the insert is consistently one row off.
        int insert = before > from ? before - 1 : before;
        return MoveTo(data, room, insert);
    }

    /// <summary>Moves room to the "final index insertIndex" (0..Count-1). Returns the final index; -1 on failure.</summary>
    public static int MoveTo(UndertaleData? data, UndertaleRoom? room, int insertIndex)
    {
        int from = IndexOf(data, room);
        if (from < 0) return -1;
        int to = Math.Clamp(insertIndex, 0, data!.Rooms.Count - 1);
        if (to == from) return from;
        data.Rooms.RemoveAt(from);
        data.Rooms.Insert(to, room!);
        return to;
    }

    /// <summary>Sorts by resource name (case-insensitive, stable). Returns the number of rooms whose position changed.</summary>
    public static int SortByName(UndertaleData? data)
    {
        if (data?.Rooms == null) return 0;
        var ordered = data.Rooms
            .Select((room, index) => (room, index))
            .OrderBy(t => GameData.Name(t.room?.Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.index)
            .Select(t => t.room)
            .ToList();
        return ApplyOrder(data, ordered);
    }

    /// <summary>Restores resource order from a name snapshot (for order undo). Duplicate names are paired first-in-first-out.
    /// Returns whether the order actually changed; when the snapshot and the current room set disagree it returns false and changes nothing.</summary>
    public static bool RestoreNames(UndertaleData? data, IReadOnlyList<string>? names)
    {
        if (data?.Rooms == null || names == null || names.Count != data.Rooms.Count) return false;
        var byName = new Dictionary<string, Queue<UndertaleRoom>>(StringComparer.Ordinal);
        foreach (var room in data.Rooms)
        {
            if (room == null) return false;
            string key = GameData.Name(room.Name);
            if (!byName.TryGetValue(key, out var queue))
            {
                queue = new Queue<UndertaleRoom>();
                byName[key] = queue;
            }
            queue.Enqueue(room);
        }
        var rebuilt = new List<UndertaleRoom>(names.Count);
        foreach (string name in names)
        {
            if (!byName.TryGetValue(name ?? string.Empty, out var queue) || queue.Count == 0) return false;
            rebuilt.Add(queue.Dequeue());
        }
        return ApplyOrder(data, rebuilt) > 0;
    }

    /// <summary>Rearranges data.Rooms in place into targetOrder (positions only; no objects added or removed). Returns the number of position changes.</summary>
    private static int ApplyOrder(UndertaleData data, IReadOnlyList<UndertaleRoom> targetOrder)
    {
        int moved = 0;
        for (int i = 0; i < targetOrder.Count; i++)
        {
            var want = targetOrder[i];
            if (ReferenceEquals(data.Rooms[i], want)) continue;
            int from = -1;
            for (int j = i + 1; j < data.Rooms.Count; j++)
                if (ReferenceEquals(data.Rooms[j], want)) { from = j; break; }
            if (from < 0) continue;
            data.Rooms.RemoveAt(from);
            data.Rooms.Insert(i, want);
            moved++;
        }
        return moved;
    }
}
