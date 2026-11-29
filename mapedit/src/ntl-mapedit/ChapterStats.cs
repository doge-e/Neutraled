using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>One quality-check rule in chapter stats (P2-8). Each rule can be toggled individually.</summary>
public enum ChapterIssueKind
{
    /// <summary>Empty room: 0 instances and 0 tiles.</summary>
    EmptyRoom = 0,
    /// <summary>Has layers but no instances: often the empty shell left after "duplicate room then clear contents".</summary>
    LayersWithoutInstances = 1,
    /// <summary>Too many instances: more than <see cref="ChapterStats.MaxRecommendedInstances"/>.</summary>
    TooManyInstances = 2,
    /// <summary>Room size is not a multiple of 8 (grid snapping will not line up).</summary>
    BadRoomSize = 3,
    /// <summary>Some instance coordinates fall outside the room rectangle (invisible, but still active in game).</summary>
    InstanceOutside = 4,
    /// <summary>Duplicate room names: saving will rename/overwrite one of them, fix before use.</summary>
    DuplicateName = 5,
    /// <summary>Empty layer type: the room has layers of a type, but no layer of that type has any content.</summary>
    EmptyLayerType = 6,
}

/// <summary>One quality-check hit (<see cref="Kind"/> for rule filtering and self-tests, <see cref="Text"/> is the Chinese explanation shown to people).</summary>
public sealed class ChapterIssue
{
    public ChapterIssueKind Kind { get; init; }
    public string Text { get; init; } = "";

    public override string ToString() => Text;
}

/// <summary>One row of the chapter stats table (read-only snapshot; the window modifies no data).</summary>
public sealed class ChapterStatsRow
{
    /// <summary>1-based display number (= position in data.Rooms).</summary>
    public int Index { get; set; }

    /// <summary>Room reference (used for double-click jump).</summary>
    public UndertaleRoom Room { get; set; } = null!;

    public string Name { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int InstanceCount { get; set; }
    public int TileCount { get; set; }
    public int LayerCount { get; set; }

    /// <summary>Counts of the 8 categories in <see cref="ObjectCategoryInfo.All"/> order; the total = instance count.</summary>
    public int[] CategoryCounts { get; set; } = new int[8];

    /// <summary>Quality-check rules hit by this row (in <see cref="ChapterStats.Evaluate"/>'s fixed order).</summary>
    public List<ChapterIssue> Issues { get; } = new();

    public bool Flagged => Issues.Count > 0;

    public string SizeText => Width + "×" + Height;

    public string CategoryText => ObjectCategoryInfo.DescribeDistribution(CategoryCounts);

    /// <summary>Flag column: short Chinese descriptions of the hit rules (separated by ";" at most 3, the rest collapsed into "…plus N more").</summary>
    public string MarkerText
    {
        get
        {
            if (Issues.Count == 0) return "";
            if (Issues.Count <= 3) return string.Join("; ", Issues.Select(i => i.Text));
            return string.Join("; ", Issues.Take(3).Select(i => i.Text)) + "; … " + (Issues.Count - 3) + " more";
        }
    }
}

/// <summary>
/// Pure-logic part of chapter stats and data quality checks (P2-8): size/category distribution per room, toggleable quality-check rules,
/// sorting and totals. The window (<see cref="ChapterStatsDialog"/>) only displays, so every rule here can be asserted directly
/// in self-tests without actually opening a window. **Read-only**: modifies no room data.
/// </summary>
public static class ChapterStats
{
    /// <summary>Above this instance count a room is flagged "possibly bloated" (mirrors MER user reports of "rooms blown up by copy-paste").</summary>
    public const int MaxRecommendedInstances = 500;

    /// <summary>Table columns (order matches <see cref="SortRows"/>'s column argument).</summary>
    public static readonly string[] ColumnTitles = { "#", "Room", "W×H", "Instances", "Tiles", "Layers", "Categories", "Flags" };

    public static readonly ChapterIssueKind[] AllIssueKinds =
    {
        ChapterIssueKind.EmptyRoom, ChapterIssueKind.LayersWithoutInstances, ChapterIssueKind.TooManyInstances,
        ChapterIssueKind.BadRoomSize, ChapterIssueKind.InstanceOutside, ChapterIssueKind.DuplicateName,
        ChapterIssueKind.EmptyLayerType,
    };

    /// <summary>Short Chinese name of a rule (check-box text).</summary>
    public static string IssueName(ChapterIssueKind kind) => kind switch
    {
        ChapterIssueKind.EmptyRoom => "Empty room (no instances, no tiles)",
        ChapterIssueKind.LayersWithoutInstances => "Layers but no instances",
        ChapterIssueKind.TooManyInstances => "Instance count over " + MaxRecommendedInstances,
        ChapterIssueKind.BadRoomSize => "Size is not a multiple of 8",
        ChapterIssueKind.InstanceOutside => "Instance coordinates outside the room",
        ChapterIssueKind.DuplicateName => "Duplicate room name",
        ChapterIssueKind.EmptyLayerType => "Empty layer type (layer present, no content)",
        _ => kind.ToString(),
    };

    /// <summary>One-line description of a rule (check-box tooltip).</summary>
    public static string IssueDescription(ChapterIssueKind kind) => kind switch
    {
        ChapterIssueKind.EmptyRoom => "0 instances and 0 tiles: usually an unfinished room or one emptied after copying.",
        ChapterIssueKind.LayersWithoutInstances => "The room has layers but no instances at all: check whether only tiles were placed or objects were forgotten.",
        ChapterIssueKind.TooManyInstances => "Instance count over " + MaxRecommendedInstances + ": common when bulk copy-paste piles up; both editing and running get slower.",
        ChapterIssueKind.BadRoomSize => "Width or height is not a multiple of 8: grid snapping and whole-cell alignment get misaligned.",
        ChapterIssueKind.InstanceOutside => "Instance coordinates (X/Y) fall outside 0..width / 0..height: invisible in the editor but still created in the game.",
        ChapterIssueKind.DuplicateName => "Several room resources share a name: they may overwrite each other on save, and old names in doors/code stop resolving.",
        ChapterIssueKind.EmptyLayerType => "The room has layers of some type, but all layers of that type together contain nothing.",
        _ => "",
    };

    /// <summary>
    /// Gathers stats for all chapter rooms and runs the checks. Returned row order = <c>data.Rooms</c> asset order (same as the room list).
    /// <paramref name="rules"/> null means all 7 rules enabled; an empty set means stats only, no checks.
    /// </summary>
    public static List<ChapterStatsRow> Build(UndertaleData? data, IReadOnlyCollection<ChapterIssueKind>? rules = null)
    {
        var rows = new List<ChapterStatsRow>();
        if (data?.Rooms == null) return rows;
        int index = 0;
        foreach (var room in data.Rooms)
        {
            if (room == null) continue;
            index++;
            var row = new ChapterStatsRow
            {
                Index = index,
                Room = room,
                Name = GameData.Name(room.Name),
                Width = (int)room.Width,
                Height = (int)room.Height,
                LayerCount = room.Layers?.Count ?? 0,
                TileCount = CountTiles(room),
            };
            foreach (var (_, inst) in RoomEdit.AllInstances(room))
            {
                row.InstanceCount++;
                row.CategoryCounts[(int)ObjectCategoryRules.Classify(inst.ObjectDefinition)]++;
            }
            rows.Add(row);
        }
        foreach (var row in rows) Evaluate(row, rows, rules);
        return rows;
    }

    /// <summary>Tile count (same measure as the status bar): old-style tiles in Assets layers + non-empty cells in native tile grids.</summary>
    public static int CountTiles(UndertaleRoom? room)
    {
        if (room?.Layers == null) return 0;
        int n = 0;
        foreach (var layer in room.Layers)
        {
            n += layer.AssetsData?.LegacyTiles?.Count ?? 0;
            n += NativeTiles.CountNonZero(layer);
        }
        return n;
    }

    /// <summary>
    /// Runs the quality-check rules on one row (clears old hits first). <paramref name="all"/> serves table-wide rules like "duplicate room names".
    /// Self-tests can construct a row directly to verify a single rule, without relying on such a room existing in real data.
    /// </summary>
    public static void Evaluate(ChapterStatsRow? row, IReadOnlyList<ChapterStatsRow>? all,
        IReadOnlyCollection<ChapterIssueKind>? rules = null)
    {
        if (row == null) return;
        row.Issues.Clear();
        bool On(ChapterIssueKind kind) => rules == null || rules.Contains(kind);

        if (On(ChapterIssueKind.EmptyRoom) && row.InstanceCount == 0 && row.TileCount == 0)
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.EmptyRoom, Text = "Empty room (0 instances, 0 tiles)" });

        if (On(ChapterIssueKind.LayersWithoutInstances) && row.InstanceCount == 0 && row.LayerCount > 0)
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.LayersWithoutInstances, Text = "Has " + row.LayerCount + " layers but no instances" });

        if (On(ChapterIssueKind.TooManyInstances) && row.InstanceCount > MaxRecommendedInstances)
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.TooManyInstances, Text = "Instance count " + row.InstanceCount + " exceeds " + MaxRecommendedInstances });

        if (On(ChapterIssueKind.BadRoomSize) && (row.Width % 8 != 0 || row.Height % 8 != 0))
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.BadRoomSize, Text = "Size " + row.Width + "×" + row.Height + " is not a multiple of 8" });

        if (On(ChapterIssueKind.InstanceOutside))
        {
            var (count, sample) = CountOutsideInstances(row.Room, row.Width, row.Height);
            if (count > 0)
                row.Issues.Add(new ChapterIssue
                {
                    Kind = ChapterIssueKind.InstanceOutside,
                    Text = count + " instances have coordinates outside the room (e.g. " + sample + ")",
                });
        }

        if (On(ChapterIssueKind.DuplicateName) && all != null)
        {
            int same = 0;
            for (int i = 0; i < all.Count; i++)
            {
                var other = all[i];
                if (other == null || ReferenceEquals(other, row)) continue;
                if (string.Equals(other.Name, row.Name, StringComparison.OrdinalIgnoreCase)) same++;
            }
            if (same > 0)
                row.Issues.Add(new ChapterIssue
                {
                    Kind = ChapterIssueKind.DuplicateName,
                    Text = "Duplicate room name (" + same + " other rooms share this name)",
                });
        }

        if (On(ChapterIssueKind.EmptyLayerType))
        {
            var empty = EmptyLayerTypes(row.Room);
            if (empty.Count > 0)
                row.Issues.Add(new ChapterIssue
                {
                    Kind = ChapterIssueKind.EmptyLayerType,
                    Text = "Empty layers: " + string.Join(", ", empty),
                });
        }
    }

    /// <summary>Number of instances whose coordinates (not bounding box) fall outside the room, plus a readable description of the first sample.</summary>
    public static (int Count, string Sample) CountOutsideInstances(UndertaleRoom? room, int width, int height)
    {
        int count = 0;
        string sample = "";
        if (room == null) return (0, "");
        foreach (var (_, inst) in RoomEdit.AllInstances(room))
        {
            if (inst == null) continue;
            if (inst.X >= 0 && inst.X <= width && inst.Y >= 0 && inst.Y <= height) continue;
            count++;
            if (sample.Length == 0)
                sample = GameData.Name(inst.ObjectDefinition?.Name) + " #" + inst.InstanceID + " @(" + inst.X + "," + inst.Y + ")";
        }
        return (count, sample);
    }

    /// <summary>Names of layer types present in the room but with no content in any layer of that type (empty shell layers).</summary>
    public static List<string> EmptyLayerTypes(UndertaleRoom? room)
    {
        var result = new List<string>();
        if (room?.Layers == null) return result;
        var types = new Dictionary<UndertaleRoom.LayerType, int>();
        foreach (var layer in room.Layers)
        {
            if (layer == null) continue;
            if (!types.ContainsKey(layer.LayerType)) types[layer.LayerType] = 0;
            types[layer.LayerType] += LayerContentCount(layer);
        }
        foreach (var pair in types)
        {
            if (pair.Value > 0) continue;
            string name = LayerTypeName(pair.Key);
            if (name.Length > 0) result.Add(name);
        }
        return result;
    }

    /// <summary>"Has content" count for a layer: instances / assets / native tiles / background sprite.</summary>
    public static int LayerContentCount(UndertaleRoom.Layer? layer)
    {
        if (layer == null) return 0;
        int n = NativeTiles.CountContent(layer);
        if (layer.LayerType == UndertaleRoom.LayerType.Background && layer.BackgroundData != null)
            n += layer.BackgroundData.Sprite != null ? 1 : 1;   // a background layer with data counts as having content (a solid-color background counts too)
        return n;
    }

    /// <summary>Chinese name of a layer type (empty string = this type does not take part in the empty-layer check, e.g. Path).</summary>
    public static string LayerTypeName(UndertaleRoom.LayerType type) => type switch
    {
        UndertaleRoom.LayerType.Instances => "Instances",
        UndertaleRoom.LayerType.Assets => "Assets",
        UndertaleRoom.LayerType.Tiles => "Tiles",
        UndertaleRoom.LayerType.Background => "Background",
        _ => "",
    };

    /// <summary>Text of the totals row at the bottom of the table.</summary>
    public static string Summary(int total, int flagged)
        => "Total " + total + " rooms, " + flagged + " flagged";

    /// <summary>Number of flagged rooms.</summary>
    public static int FlaggedCount(IEnumerable<ChapterStatsRow>? rows)
    {
        if (rows == null) return 0;
        int n = 0;
        foreach (var row in rows)
        {
            if (row?.Flagged == true) n++;
        }
        return n;
    }

    /// <summary>
    /// Sorts by table column (0 index / 1 room name / 2 width-height-area / 3 instances / 4 tiles / 5 layers / 6 category total / 7 flag count).
    /// Keeps the original <see cref="ChapterStatsRow.Index"/> order on ties (stable sort, clicking a header twice does not reshuffle).
    /// </summary>
    public static List<ChapterStatsRow> SortRows(IEnumerable<ChapterStatsRow>? rows, int column, bool ascending)
    {
        var list = rows?.Where(r => r != null).ToList() ?? new List<ChapterStatsRow>();
        Func<ChapterStatsRow, object> key = column switch
        {
            0 => r => r.Index,
            1 => r => r.Name ?? "",
            2 => r => (long)r.Width * r.Height,
            3 => r => r.InstanceCount,
            4 => r => r.TileCount,
            5 => r => r.LayerCount,
            6 => r => r.CategoryCounts?.Sum() ?? 0,
            7 => r => r.Issues.Count,
            _ => r => r.Index,
        };
        return ascending
            ? list.OrderBy(key, KeyComparer).ThenBy(r => r.Index).ToList()
            : list.OrderByDescending(key, KeyComparer).ThenBy(r => r.Index).ToList();
    }

    private static readonly IComparer<object> KeyComparer = Comparer<object>.Create((a, b) =>
    {
        if (a is string sa && b is string sb) return string.Compare(sa, sb, StringComparison.OrdinalIgnoreCase);
        if (a is IComparable ca && b != null && a.GetType() == b.GetType()) return ca.CompareTo(b);
        return string.Compare(a?.ToString() ?? "", b?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>Finds the index of a room by reference among stats rows (-1 = not in the table); shared by the dialog's double-click jump and self-tests.</summary>
    public static int IndexOfRoom(IReadOnlyList<ChapterStatsRow>? rows, UndertaleRoom? room)
    {
        if (rows == null || room == null) return -1;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] != null && ReferenceEquals(rows[i].Room, room)) return i;
        }
        return -1;
    }

    /// <summary>
    /// Jump semantics for double-clicking a row (pure logic independent of the GUI, self-tests can assert the room the callback receives):
    /// Calls <paramref name="activate"/> when the row is valid and carries a room, returning whether it fired.
    /// </summary>
    public static bool ActivateRow(ChapterStatsRow? row, Action<UndertaleRoom>? activate)
    {
        if (row?.Room == null || activate == null) return false;
        activate(row.Room);
        return true;
    }
}
