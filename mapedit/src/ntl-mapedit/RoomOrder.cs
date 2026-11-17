using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// P1-6：房间资源顺序（data.Rooms = ROOM 资源表；room_goto(索引) 用的就是这张表的下标）。
/// 这里只重排 data.Rooms 的次序，不动房间对象、名字，也不动 GeneralInfo.RoomOrder（玩家流程顺序）。
/// 所有按引用/名字解析的路径（doorRoom 赋值、obj_room_*、字节码里的 UndertaleRoom 引用）都指向
/// 房间对象本身，重排后仍解析到同一个房间；变的是**资源下标**，所以硬编码 room_goto(数字) 会受影响。
/// 纯静态 + 显式参数，方便自测不建窗口地断言。
/// </summary>
public static class RoomOrder
{
    /// <summary>房间在 ROOM 资源表里的下标（= room_goto(索引) 的索引）；不在表里返回 -1。</summary>
    public static int IndexOf(UndertaleData? data, UndertaleRoom? room)
    {
        if (data?.Rooms == null || room == null) return -1;
        for (int i = 0; i < data.Rooms.Count; i++)
            if (ReferenceEquals(data.Rooms[i], room)) return i;
        return -1;
    }

    /// <summary>按当前资源顺序记录房间名（撤销顺序快照用）。名字重复也保留（恢复时按队列配对）。</summary>
    public static List<string> SnapshotNames(UndertaleData? data)
    {
        var names = new List<string>();
        if (data?.Rooms == null) return names;
        foreach (var room in data.Rooms) names.Add(GameData.Name(room?.Name));
        return names;
    }

    /// <summary>去重并丢掉 null，保持传入顺序（房间列表多选集合用）。</summary>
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

    /// <summary>把 room 移到 beforeRoom 之前（beforeRoom = null → 移到末尾）。返回移动后的下标；失败 -1。</summary>
    public static int MoveBefore(UndertaleData? data, UndertaleRoom? room, UndertaleRoom? beforeRoom)
    {
        int from = IndexOf(data, room);
        if (from < 0) return -1;
        if (beforeRoom == null) return MoveTo(data, room, data!.Rooms.Count - 1);
        int before = IndexOf(data, beforeRoom);
        if (before < 0) return -1;
        if (ReferenceEquals(room, beforeRoom)) return from;
        // 拖拽时用户的心智模型是「插到目标行上方」。往前拖（before < from）时 RemoveAt 不影响 before，
        // 往后拖（before > from）时 RemoveAt 让 before 前移一格 —— 不修正就会稳定错开一行。
        int insert = before > from ? before - 1 : before;
        return MoveTo(data, room, insert);
    }

    /// <summary>把 room 移到「最终下标 insertIndex」（0..Count-1）。返回最终下标；失败 -1。</summary>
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

    /// <summary>按资源名排序（忽略大小写，稳定）。返回对调过位置的房间数。</summary>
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

    /// <summary>按名字快照恢复资源顺序（顺序撤销用）。名字重复时按先进先出配对。
    /// 返回是否真的改了顺序；快照与当前房间集合不一致时返回 false 且不动任何东西。</summary>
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

    /// <summary>把 data.Rooms 原地重排成 targetOrder（只动位置，不新增/删除对象）。返回位置变化数。</summary>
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
