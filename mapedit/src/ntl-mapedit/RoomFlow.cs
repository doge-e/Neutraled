using UndertaleModLib.Models;

namespace NtlMapEdit;

public enum RoomFlowSection
{
    Main,
    Side,
    Special,
}

/// <summary>One row of the room list on the left: Room=null means a group header row (not selectable, does not open a room).</summary>
public sealed class RoomFlowEntry
{
    public UndertaleRoom? Room { get; init; }
    public string Name { get; init; } = "";
    public int DataIndex { get; init; } = -1;
    /// <summary>Mainline order number (starts at 1); a side room reuses the number of the mainline room in front of it.</summary>
    public int Order { get; init; }
    public int Depth { get; init; }
    public string Tag { get; init; } = "";
    public RoomFlowSection Section { get; init; }
    public bool IsHeader => Room == null;
}

/// <summary>
/// Turns data.win's raw room order into "the order the player actually goes through":
/// mainline rooms numbered in data order; side rooms (shops/hidden/side rooms) right after the mainline room in front of them, indented;
/// test/debug/placeholder/legacy/intro-demo rooms collected into a bottom "Special / Test / Legacy" group.
/// Purely deterministic rules (no decompiling), so the self-test can assert the order; any unrecognized room is treated as mainline (prefer fewer groups over a scrambled order).
/// </summary>
public static class RoomFlow
{
    // Name contains any of these fragments -> put it at the very bottom (test/debug/placeholder/legacy/intro-demo/special flow).
    private static readonly string[] SpecialTokens =
    {
        "test", "debug", "placeholder", "unused", "splashscreen", "splash_screen",
        "gameover", "game_over", "room_initialize", "place_", "battletest",
        "gms2", "teacup_demo", "shaun_puzzle", "room_legend", "_legend",
        "intro_ch2", "chapter_continue", "musical_sync", "transformation_sequence",
        "darkbase", "darkempty", "dark_empty", "room_empty", "_empty",
        "_old", "_original", "_og", "_backup", "_bak", "_copy", "_disabled",
    };

    // Name contains any of these fragments -> treat it as a side room (placed next to the mainline room in front of it, indented one level).
    private static readonly string[] SideTokens =
    {
        "secret", "hidden", "deadend", "dead_end", "bonus", "side", "shop",
        "_2a", "_3a", "_2b", "_3b", "extra",
    };

    public static bool IsSpecialName(string name)
    {
        var n = (name ?? "").ToLowerInvariant();
        foreach (var t in SpecialTokens)
            if (n.Contains(t, StringComparison.Ordinal)) return true;
        return false;
    }

    public static bool IsSideName(string name)
    {
        var n = (name ?? "").ToLowerInvariant();
        foreach (var t in SideTokens)
            if (n.Contains(t, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// Builds the rows of the list on the left. With includeSpecial=false the bottom special group is omitted (used while filtering by search).
    /// </summary>
    public static List<RoomFlowEntry> Build(IReadOnlyList<UndertaleRoom> rooms, bool includeSpecial = true)
    {
        var main = new List<RoomFlowEntry>();
        var sideAfter = new Dictionary<int, List<RoomFlowEntry>>();
        var specials = new List<RoomFlowEntry>();
        int lastMain = -1;

        for (int i = 0; i < rooms.Count; i++)
        {
            var room = rooms[i];
            if (room == null) continue;
            var name = GameData.Name(room.Name);
            if (IsSpecialName(name))
            {
                specials.Add(new RoomFlowEntry
                {
                    Room = room,
                    Name = name,
                    DataIndex = i,
                    Section = RoomFlowSection.Special,
                    Tag = "Special",
                });
                continue;
            }
            if (IsSideName(name))
            {
                if (!sideAfter.TryGetValue(lastMain, out var list))
                {
                    list = new List<RoomFlowEntry>();
                    sideAfter[lastMain] = list;
                }
                list.Add(new RoomFlowEntry
                {
                    Room = room,
                    Name = name,
                    DataIndex = i,
                    Depth = 1,
                    Tag = "Side",
                    Section = RoomFlowSection.Side,
                    Order = lastMain >= 0 ? main[lastMain].Order : 0,
                });
                continue;
            }
            var entry = new RoomFlowEntry
            {
                Room = room,
                Name = name,
                DataIndex = i,
                Order = main.Count + 1,
                Section = RoomFlowSection.Main,
            };
            main.Add(entry);
            lastMain = main.Count - 1;
        }

        var result = new List<RoomFlowEntry>(main.Count + specials.Count + 4);
        for (int i = -1; i < main.Count; i++)
        {
            // Mainline first, side rooms directly after it ("side rooms beside/below their mainline"); side rooms with no preceding mainline go first.
            if (i >= 0) result.Add(main[i]);
            if (sideAfter.TryGetValue(i, out var sides))
                result.AddRange(sides);
        }

        if (includeSpecial && specials.Count > 0)
        {
            result.Add(new RoomFlowEntry
            {
                Name = "Special / test / legacy (" + specials.Count + ")",
                Section = RoomFlowSection.Special,
                Tag = "Group",
            });
            result.AddRange(specials);
        }
        return result;
    }

    /// <summary>Raw order used when there is no flow sort (keeps the old behavior, also handy for comparison).</summary>
    public static List<RoomFlowEntry> BuildDataOrder(IReadOnlyList<UndertaleRoom> rooms)
    {
        var list = new List<RoomFlowEntry>(rooms.Count);
        for (int i = 0; i < rooms.Count; i++)
        {
            var room = rooms[i];
            if (room == null) continue;
            list.Add(new RoomFlowEntry
            {
                Room = room,
                Name = GameData.Name(room.Name),
                DataIndex = i,
                Section = RoomFlowSection.Main,
            });
        }
        return list;
    }
}
