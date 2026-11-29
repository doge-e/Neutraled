using UndertaleModLib.Models;

namespace NtlMapEdit;

public enum BulkReplaceKind
{
    Tiles,
    Instances,
}

/// <summary>
/// P2-7 bulk-replace request. Tile replacement goes "source tile id → target tile id" within the same tileset
/// (in GMS2 native tile layers the tileset is a layer property; cells only hold an id + 3 flag bits, so the tileset cannot be changed per cell);
/// instance replacement only changes the ObjectDefinition reference; InstanceID / coordinates / scale / color are untouched.
/// </summary>
public sealed class BulkReplaceRequest
{
    public BulkReplaceKind Kind { get; init; } = BulkReplaceKind.Tiles;

    // ---- Tiles ----
    public int SourceTileId { get; init; }
    public int TargetTileId { get; init; }
    /// <summary>When true, only replace cells whose flags also equal <see cref="SourceTileFlags"/>; by default only the id is matched.</summary>
    public bool MatchSourceFlags { get; init; }
    public int SourceTileFlags { get; init; }
    /// <summary>Also clears the flip/rotate bits on target cells (original flags are kept by default).</summary>
    public bool ClearTargetTileFlags { get; init; }
    /// <summary>Only replace tiles in this tileset (layer background); null = no restriction.</summary>
    public UndertaleBackground? SourceBackground { get; init; }

    // ---- Instances ----
    public UndertaleGameObject? SourceObject { get; init; }
    public UndertaleGameObject? TargetObject { get; init; }

    public bool IsValid => Kind == BulkReplaceKind.Tiles
        ? SourceTileId > 0 && TargetTileId > 0 && SourceTileId != TargetTileId
        : SourceObject != null && TargetObject != null && !ReferenceEquals(SourceObject, TargetObject);

    public string DescribeSource() => Kind == BulkReplaceKind.Tiles
        ? (SourceBackground != null ? GameData.Name(SourceBackground.Name) + " " : "") + "tile " + SourceTileId
        : "Object " + GameData.Name(SourceObject?.Name);

    public string DescribeTarget() => Kind == BulkReplaceKind.Tiles
        ? "tile " + TargetTileId + (ClearTargetTileFlags ? " (clear flip/rotation bits)" : " (keep flip/rotation bits)")
        : "Object " + GameData.Name(TargetObject?.Name);

    public string Describe() => DescribeSource() + " → " + DescribeTarget();
}

/// <summary>
/// P2-7 pure-logic part of bulk replace (count / execute); does not touch the undo stack or dirty flags:
/// For the current room, <see cref="EditorDocument.ReplaceInRoom"/> wraps a single undo; for the whole chapter the caller writes a backup first, then applies room by room.
/// </summary>
public static class BulkReplace
{
    public static int Count(UndertaleRoom? room, BulkReplaceRequest? request)
    {
        if (room == null || request == null || !request.IsValid) return 0;
        return request.Kind == BulkReplaceKind.Tiles ? CountTiles(room, request) : CountInstances(room, request);
    }

    /// <summary>Counts across the whole chapter and returns the number of rooms hit.</summary>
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

    /// <summary>Executes the replace and returns the number of actual changes (idempotent: replaced cells/instances are not matched again).</summary>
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
                    // ★ Keep the target cell's flip/rotate bits (when the user did not check "clear as well"); otherwise the replacement would silently change orientation.
                    int flags = request.ClearTargetTileFlags ? 0 : NativeTiles.Flags(value);
                    uint next = NativeTiles.Value(request.TargetTileId, flags);
                    if (next == value) continue;
                    // Write the array directly, then fire TileDataUpdated once, avoiding a texture update per cell.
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
            inst.ObjectDefinition = request.TargetObject;   // Replace the object reference only; every other field is left untouched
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
