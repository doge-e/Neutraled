using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>章节统计里的一条质检规则（P2-8）。每条规则都能单独开关。</summary>
public enum ChapterIssueKind
{
    /// <summary>空房间：实例 0 且图块 0。</summary>
    EmptyRoom = 0,
    /// <summary>有图层但没有实例：常见于「复制房间后清空内容」留下的空壳。</summary>
    LayersWithoutInstances = 1,
    /// <summary>实例数过多：超过 <see cref="ChapterStats.MaxRecommendedInstances"/>。</summary>
    TooManyInstances = 2,
    /// <summary>房间尺寸不是 8 的倍数（网格吸附对不齐）。</summary>
    BadRoomSize = 3,
    /// <summary>有实例坐标落在房间矩形之外（看不到，但游戏里仍然生效）。</summary>
    InstanceOutside = 4,
    /// <summary>房间名重复：保存时会让其中一个被改名/覆盖，先修再用。</summary>
    DuplicateName = 5,
    /// <summary>空图层类型：房间里有某类图层，但这类层一条内容都没有。</summary>
    EmptyLayerType = 6,
}

/// <summary>一条质检命中（<see cref="Kind"/> 供规则筛选与自测，<see cref="Text"/> 是给人看的中文说明）。</summary>
public sealed class ChapterIssue
{
    public ChapterIssueKind Kind { get; init; }
    public string Text { get; init; } = "";

    public override string ToString() => Text;
}

/// <summary>章节统计表格的一行（只读快照；窗口不修改任何数据）。</summary>
public sealed class ChapterStatsRow
{
    /// <summary>1 起的显示序号（= 在 data.Rooms 里的位置）。</summary>
    public int Index { get; set; }

    /// <summary>房间引用（双击跳转用）。</summary>
    public UndertaleRoom Room { get; set; } = null!;

    public string Name { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int InstanceCount { get; set; }
    public int TileCount { get; set; }
    public int LayerCount { get; set; }

    /// <summary>按 <see cref="ObjectCategoryInfo.All"/> 顺序的 8 个分类计数；总和 = 实例数。</summary>
    public int[] CategoryCounts { get; set; } = new int[8];

    /// <summary>本行命中的质检规则（按 <see cref="ChapterStats.Evaluate"/> 的固定顺序）。</summary>
    public List<ChapterIssue> Issues { get; } = new();

    public bool Flagged => Issues.Count > 0;

    public string SizeText => Width + "×" + Height;

    public string CategoryText => ObjectCategoryInfo.DescribeDistribution(CategoryCounts);

    /// <summary>标记列：命中规则的中文短说明（多条用「；」分隔，最多 3 条，其余折叠成「…另 N 条」）。</summary>
    public string MarkerText
    {
        get
        {
            if (Issues.Count == 0) return "";
            if (Issues.Count <= 3) return string.Join("；", Issues.Select(i => i.Text));
            return string.Join("；", Issues.Take(3).Select(i => i.Text)) + "；…另 " + (Issues.Count - 3) + " 条";
        }
    }
}

/// <summary>
/// 章节统计与数据质检（P2-8）的纯逻辑部分：统计每个房间的规模/分类分布、跑可开关的质检规则、
/// 排序与汇总。窗口（<see cref="ChapterStatsDialog"/>）只负责展示，因此这里的每条规则都能在自测里
/// 直接断言，不需要真的弹出窗口。**只读**：不修改任何房间数据。
/// </summary>
public static class ChapterStats
{
    /// <summary>实例数超过这个值就标「疑似堆积」（对标 MER 用户反馈里「房间被复制粘贴搞爆」的场景）。</summary>
    public const int MaxRecommendedInstances = 500;

    /// <summary>表格列（顺序与 <see cref="SortRows"/> 的 column 参数一致）。</summary>
    public static readonly string[] ColumnTitles = { "序号", "房间名", "宽×高", "实例数", "图块数", "图层数", "分类分布", "标记" };

    public static readonly ChapterIssueKind[] AllIssueKinds =
    {
        ChapterIssueKind.EmptyRoom, ChapterIssueKind.LayersWithoutInstances, ChapterIssueKind.TooManyInstances,
        ChapterIssueKind.BadRoomSize, ChapterIssueKind.InstanceOutside, ChapterIssueKind.DuplicateName,
        ChapterIssueKind.EmptyLayerType,
    };

    /// <summary>规则的中文短名（复选框文字）。</summary>
    public static string IssueName(ChapterIssueKind kind) => kind switch
    {
        ChapterIssueKind.EmptyRoom => "空房间（无实例、无图块）",
        ChapterIssueKind.LayersWithoutInstances => "有图层但没有实例",
        ChapterIssueKind.TooManyInstances => "实例数超过 " + MaxRecommendedInstances,
        ChapterIssueKind.BadRoomSize => "尺寸不是 8 的倍数",
        ChapterIssueKind.InstanceOutside => "实例坐标在房间外",
        ChapterIssueKind.DuplicateName => "房间名重复",
        ChapterIssueKind.EmptyLayerType => "空图层类型（有层无内容）",
        _ => kind.ToString(),
    };

    /// <summary>规则的一行说明（复选框 tooltip）。</summary>
    public static string IssueDescription(ChapterIssueKind kind) => kind switch
    {
        ChapterIssueKind.EmptyRoom => "实例数为 0 且图块数也为 0：通常是没做完或复制后清空的房间。",
        ChapterIssueKind.LayersWithoutInstances => "房间有图层但一个实例都没有：检查是只放了瓦片，还是忘了摆东西。",
        ChapterIssueKind.TooManyInstances => "实例数超过 " + MaxRecommendedInstances + "：常见于批量复制粘贴堆积，编辑和运行都会变慢。",
        ChapterIssueKind.BadRoomSize => "宽或高不是 8 的倍数：网格吸附与整格对齐会错位。",
        ChapterIssueKind.InstanceOutside => "实例坐标（X/Y）落在 0..宽 / 0..高 之外：编辑器看不到，但游戏里仍然会创建。",
        ChapterIssueKind.DuplicateName => "多个房间资源同名：保存时可能互相覆盖，门/代码里的旧名也会失效。",
        ChapterIssueKind.EmptyLayerType => "房间里有某种类型的图层，但该类型所有层加起来没有任何内容。",
        _ => "",
    };

    /// <summary>
    /// 统计整章房间并跑质检。返回的行顺序 = <c>data.Rooms</c> 的资源顺序（与「房间列表」一致）。
    /// <paramref name="rules"/> 为 null 表示 7 条规则全开；传空集合表示只统计不质检。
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

    /// <summary>图块数（与状态栏口径一致）：Assets 层里的旧式 tile + 原生瓦片格里非空的格子。</summary>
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
    /// 对一行跑质检规则（先清空旧命中）。<paramref name="all"/> 用于「房间名重复」这类需要全表的规则。
    /// 自测可以直接构造一行来验证单条规则，不必依赖真实数据里恰好存在这种房间。
    /// </summary>
    public static void Evaluate(ChapterStatsRow? row, IReadOnlyList<ChapterStatsRow>? all,
        IReadOnlyCollection<ChapterIssueKind>? rules = null)
    {
        if (row == null) return;
        row.Issues.Clear();
        bool On(ChapterIssueKind kind) => rules == null || rules.Contains(kind);

        if (On(ChapterIssueKind.EmptyRoom) && row.InstanceCount == 0 && row.TileCount == 0)
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.EmptyRoom, Text = "空房间（实例 0、图块 0）" });

        if (On(ChapterIssueKind.LayersWithoutInstances) && row.InstanceCount == 0 && row.LayerCount > 0)
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.LayersWithoutInstances, Text = "有 " + row.LayerCount + " 个图层但没有实例" });

        if (On(ChapterIssueKind.TooManyInstances) && row.InstanceCount > MaxRecommendedInstances)
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.TooManyInstances, Text = "实例数 " + row.InstanceCount + " 超过 " + MaxRecommendedInstances });

        if (On(ChapterIssueKind.BadRoomSize) && (row.Width % 8 != 0 || row.Height % 8 != 0))
            row.Issues.Add(new ChapterIssue { Kind = ChapterIssueKind.BadRoomSize, Text = "尺寸 " + row.Width + "×" + row.Height + " 不是 8 的倍数" });

        if (On(ChapterIssueKind.InstanceOutside))
        {
            var (count, sample) = CountOutsideInstances(row.Room, row.Width, row.Height);
            if (count > 0)
                row.Issues.Add(new ChapterIssue
                {
                    Kind = ChapterIssueKind.InstanceOutside,
                    Text = count + " 个实例坐标在房间外（例 " + sample + "）",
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
                    Text = "房间名重复（另有 " + same + " 个同名房间）",
                });
        }

        if (On(ChapterIssueKind.EmptyLayerType))
        {
            var empty = EmptyLayerTypes(row.Room);
            if (empty.Count > 0)
                row.Issues.Add(new ChapterIssue
                {
                    Kind = ChapterIssueKind.EmptyLayerType,
                    Text = "空图层：" + string.Join("、", empty),
                });
        }
    }

    /// <summary>坐标（不是包围盒）落在房间外的实例数，以及第一个样本的可读描述。</summary>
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

    /// <summary>房间里有、但该类型所有层都没有内容的图层类型名（空壳层）。</summary>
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

    /// <summary>层的「有内容」计数：实例 / 资产 / 原生瓦片 / 背景精灵。</summary>
    public static int LayerContentCount(UndertaleRoom.Layer? layer)
    {
        if (layer == null) return 0;
        int n = NativeTiles.CountContent(layer);
        if (layer.LayerType == UndertaleRoom.LayerType.Background && layer.BackgroundData != null)
            n += layer.BackgroundData.Sprite != null ? 1 : 1;   // 背景层有数据就算有内容（纯色背景也算）
        return n;
    }

    /// <summary>图层类型的中文名（空串 = 这个类型不参与「空图层」判定，例如 Path）。</summary>
    public static string LayerTypeName(UndertaleRoom.LayerType type) => type switch
    {
        UndertaleRoom.LayerType.Instances => "实例层",
        UndertaleRoom.LayerType.Assets => "资产层",
        UndertaleRoom.LayerType.Tiles => "瓦片层",
        UndertaleRoom.LayerType.Background => "背景层",
        _ => "",
    };

    /// <summary>表格底部汇总行的文字。</summary>
    public static string Summary(int total, int flagged)
        => "共 " + total + " 个房间，其中 " + flagged + " 个有标记";

    /// <summary>有标记的房间数。</summary>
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
    /// 按表格列排序（0 序号 / 1 房间名 / 2 宽高面积 / 3 实例数 / 4 图块数 / 5 图层数 / 6 分类总数 / 7 标记数）。
    /// 相等时保持原 <see cref="ChapterStatsRow.Index"/> 顺序（稳定排序，点两次列头不会乱跳）。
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

    /// <summary>在统计行里按引用找某房间的下标（-1 = 不在表里）；对话框双击跳转与自测共用。</summary>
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
    /// 双击行的跳转语义（与 GUI 无关的纯逻辑，自测可以断言回调收到的房间）：
    /// 行有效且带房间时调用 <paramref name="activate"/>，返回是否触发。
    /// </summary>
    public static bool ActivateRow(ChapterStatsRow? row, Action<UndertaleRoom>? activate)
    {
        if (row?.Room == null || activate == null) return false;
        activate(row.Room);
        return true;
    }
}
