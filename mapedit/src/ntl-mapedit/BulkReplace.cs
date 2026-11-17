using UndertaleModLib.Models;

namespace NtlMapEdit;

public enum BulkReplaceKind
{
    Tiles,
    Instances,
}

/// <summary>
/// P2-7 批量替换的请求。图块替换按「源 tile id → 目标 tile id」在同一 tileset 内进行
/// （GMS2 原生瓦片层的 tileset 是图层属性，格子里只有 id + 3 个 flag 位，不能按格换 tileset）；
/// 实例替换只改 ObjectDefinition 引用，InstanceID / 坐标 / 缩放 / 颜色都不动。
/// </summary>
public sealed class BulkReplaceRequest
{
    public BulkReplaceKind Kind { get; init; } = BulkReplaceKind.Tiles;

    // ---- 图块 ----
    public int SourceTileId { get; init; }
    public int TargetTileId { get; init; }
    /// <summary>为 true 时只替换 flags 也等于 <see cref="SourceTileFlags"/> 的格子；默认只按 id 匹配。</summary>
    public bool MatchSourceFlags { get; init; }
    public int SourceTileFlags { get; init; }
    /// <summary>目标格同时清掉翻转/旋转位（默认保留原 flags）。</summary>
    public bool ClearTargetTileFlags { get; init; }
    /// <summary>只替换这个 tileset（图层背景）里的图块；null = 不限制。</summary>
    public UndertaleBackground? SourceBackground { get; init; }

    // ---- 实例 ----
    public UndertaleGameObject? SourceObject { get; init; }
    public UndertaleGameObject? TargetObject { get; init; }

    public bool IsValid => Kind == BulkReplaceKind.Tiles
        ? SourceTileId > 0 && TargetTileId > 0 && SourceTileId != TargetTileId
        : SourceObject != null && TargetObject != null && !ReferenceEquals(SourceObject, TargetObject);

    public string DescribeSource() => Kind == BulkReplaceKind.Tiles
        ? (SourceBackground != null ? GameData.Name(SourceBackground.Name) + " " : "") + "tile " + SourceTileId
        : "对象 " + GameData.Name(SourceObject?.Name);

    public string DescribeTarget() => Kind == BulkReplaceKind.Tiles
        ? "tile " + TargetTileId + (ClearTargetTileFlags ? "（清翻转/旋转位）" : "（保留翻转/旋转位）")
        : "对象 " + GameData.Name(TargetObject?.Name);

    public string Describe() => DescribeSource() + " → " + DescribeTarget();
}

/// <summary>
/// P2-7 批量替换的纯逻辑部分（计数 / 执行），不碰撤销栈与脏标记：
/// 当前房间由 <see cref="EditorDocument.ReplaceInRoom"/> 包一条 undo，全章节由调用方先写备份再逐房间 Apply。
/// </summary>
public static class BulkReplace
{
    public static int Count(UndertaleRoom? room, BulkReplaceRequest? request)
    {
        if (room == null || request == null || !request.IsValid) return 0;
        return request.Kind == BulkReplaceKind.Tiles ? CountTiles(room, request) : CountInstances(room, request);
    }

    /// <summary>全章节计数，同时返回命中的房间数。</summary>
    public static int CountAll(IEnumerable<UndertaleRoom?>? rooms, BulkReplaceRequest? request, out int roomsWithHits)
    {
        roomsWithHits = 0;
        int total = 0;
        if (rooms == null || request == null || !request.IsValid) return 0;
        foreach (var room in rooms)
        {
            if (room == null) continue;
            int hits = Count(room, request);
            if (hits <= 0) continue;
            total += hits;
            roomsWithHits++;
        }
        return total;
    }

    /// <summary>执行替换，返回实际改动数（幂等：替换过的格/实例不会再次命中）。</summary>
    public static int Apply(UndertaleRoom? room, BulkReplaceRequest? request)
    {
        if (room == null || request == null || !request.IsValid) return 0;
        return request.Kind == BulkReplaceKind.Tiles ? ApplyTiles(room, request) : ApplyInstances(room, request);
    }

    private static int CountTiles(UndertaleRoom room, BulkReplaceRequest request)
    {
        int hits = 0;
        foreach (var layer in EnumerateTileLayers(room, request))
        {
            int rows = NativeTiles.Rows(layer);
            for (int y = 0; y < rows; y++)
            {
                var row = layer.TilesData!.TileData[y];
                if (row == null) continue;
                for (int x = 0; x < row.Length; x++)
                {
                    uint value = row[x];
                    int id = NativeTiles.TileId(value);
                    if (id != request.SourceTileId) continue;
                    if (request.MatchSourceFlags && NativeTiles.Flags(value) != (request.SourceTileFlags & 7)) continue;
                    hits++;
                }
            }
        }
        return hits;
    }

    private static int CountInstances(UndertaleRoom room, BulkReplaceRequest request)
    {
        if (request.SourceObject == null) return 0;
        int hits = 0;
        foreach (var (_, inst) in RoomEdit.AllInstances(room))
            if (ReferenceEquals(inst.ObjectDefinition, request.SourceObject)) hits++;
        return hits;
    }

    private static int ApplyTiles(UndertaleRoom room, BulkReplaceRequest request)
    {
        int changed = 0;
        foreach (var layer in EnumerateTileLayers(room, request))
        {
            bool layerChanged = false;
            int rows = NativeTiles.Rows(layer);
            for (int y = 0; y < rows; y++)
            {
                var row = layer.TilesData!.TileData[y];
                if (row == null) continue;
                for (int x = 0; x < row.Length; x++)
                {
                    uint value = row[x];
                    if (NativeTiles.TileId(value) != request.SourceTileId) continue;
                    if (request.MatchSourceFlags && NativeTiles.Flags(value) != (request.SourceTileFlags & 7)) continue;
                    // ★ 保留目标格的翻转/旋转位（用户没勾「同时清除」时），否则替换会悄悄改掉朝向。
                    int flags = request.ClearTargetTileFlags ? 0 : NativeTiles.Flags(value);
                    uint next = NativeTiles.Value(request.TargetTileId, flags);
                    if (next == value) continue;
                    // 直接写数组再统一 TileDataUpdated，避免每格都触发一次纹理更新。
                    row[x] = next;
                    changed++;
                    layerChanged = true;
                }
            }
            if (layerChanged) layer.TilesData!.TileDataUpdated();
        }
        return changed;
    }

    private static int ApplyInstances(UndertaleRoom room, BulkReplaceRequest request)
    {
        if (request.SourceObject == null || request.TargetObject == null) return 0;
        int changed = 0;
        foreach (var (_, inst) in RoomEdit.AllInstances(room))
        {
            if (!ReferenceEquals(inst.ObjectDefinition, request.SourceObject)) continue;
            inst.ObjectDefinition = request.TargetObject;   // 只换对象引用，其余字段一律不动
            changed++;
        }
        return changed;
    }

    private static IEnumerable<UndertaleRoom.Layer> EnumerateTileLayers(UndertaleRoom room, BulkReplaceRequest request)
    {
        if (room.Layers == null) yield break;
        foreach (var layer in room.Layers)
        {
            if (!NativeTiles.IsNative(layer)) continue;
            if (request.SourceBackground != null &&
                !ReferenceEquals(layer.TilesData!.Background, request.SourceBackground)) continue;
            yield return layer;
        }
    }
}
