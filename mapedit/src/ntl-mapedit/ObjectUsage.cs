using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Task 23: one room that places an object, with how many instances it holds there.</summary>
public sealed record ObjectUse(string RoomName, int Count, float X, float Y);

/// <summary>
/// Task 23: "where is this object used in the chapter?" - a read-only scan over the loaded rooms.
/// It only reads instances (including the flat room.GameObjects of old-style rooms), so object order,
/// object IDs and the serialized data are never touched.
/// </summary>
public static class ObjectUsage
{
    /// <param name="rooms">Rooms in data order (Game.Rooms); the result keeps that order so it lines up with the room list.</param>
    /// <param name="objectName">Object name as shown in the object list (matched case-insensitively).</param>
    /// <returns>One entry per room that has at least one instance; (X, Y) is the first instance found.</returns>
    public static List<ObjectUse> Scan(IEnumerable<UndertaleRoom> rooms, string objectName)
    {
        var found = new List<ObjectUse>();
        if (string.IsNullOrWhiteSpace(objectName)) return found;
        foreach (var room in rooms)
        {
            if (room == null) continue;
            int count = 0;
            float x = 0f, y = 0f;
            foreach (var (_, inst) in RoomEdit.AllInstancesWithLegacy(room))
            {
                if (inst?.ObjectDefinition == null) continue;
                if (!string.Equals(GameData.Name(inst.ObjectDefinition.Name), objectName, StringComparison.OrdinalIgnoreCase)) continue;
                if (count == 0) { x = inst.X; y = inst.Y; }
                count++;
            }
            if (count > 0) found.Add(new ObjectUse(GameData.Name(room.Name), count, x, y));
        }
        return found;
    }
}
