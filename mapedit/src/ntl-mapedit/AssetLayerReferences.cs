using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// One sprite/nine-slice placement found in a room's asset layer (task 63). <see cref="ResolvedByReference"/>
/// is true when the serialised object reference named the sprite directly; false means the reference was
/// null and the sprite was recovered from the stored name (old data), which is still an exact identity but
/// weaker evidence than a live pointer.
/// </summary>
internal sealed record AssetLayerReference(
    string RoomName,
    string LayerName,
    int LayerIndex,
    int AssetIndex,
    bool NineSlice,
    string SpriteName,
    int X,
    int Y,
    bool ResolvedByReference);

/// <summary>
/// Result of one asset-layer scan: every placement the scanner could resolve, plus the counts that keep the
/// answer honest (instances seen, instances that named no usable sprite, rooms that contained asset layers).
/// </summary>
internal sealed class AssetLayerScanReport
{
    public AssetLayerScanReport(
        IReadOnlyList<AssetLayerReference> references,
        int instances,
        int unresolved,
        int roomsWithAssetLayers)
    {
        References = references;
        Instances = instances;
        Unresolved = unresolved;
        RoomsWithAssetLayers = roomsWithAssetLayers;
    }

    /// <summary>Resolved sprite/nine-slice placements, in room -> layer -> asset model order.</summary>
    public IReadOnlyList<AssetLayerReference> References { get; }

    /// <summary>Every sprite/nine-slice instance seen, resolved or not.</summary>
    public int Instances { get; }

    /// <summary>Instances whose sprite could not be identified (null object + no usable name, or a dangling name).</summary>
    public int Unresolved { get; }

    /// <summary>Rooms that own at least one asset layer (with or without sprite instances).</summary>
    public int RoomsWithAssetLayers { get; }
}

/// <summary>
/// Task 63: the asset-layer half of the reference model. It reads
/// <c>layer.AssetsData.Sprites</c> and <c>layer.AssetsData.NineSlices</c> (both are
/// <see cref="UndertaleRoom.SpriteInstance"/>) and records which sprite each instance places.
///
/// This is deliberately separate from the GML scanner and from the object/room-instance edges: it touches
/// only the parsed model, never disk, never a user mod, and never mutates the document. It is also the one
/// place both the reference graph and the workbench read, so their direct-placement answers cannot drift.
/// </summary>
internal static class AssetLayerScanner
{
    /// <summary>Scan every room of a parsed data file (null-safe; a null list answers an empty report).</summary>
    public static AssetLayerScanReport Scan(UndertaleData? data) => Scan(data?.Rooms, data?.Sprites);

    /// <summary>
    /// Scan an explicit room/sprite set. Tests use this overload to build fixtures without a full
    /// <see cref="UndertaleData"/>; production passes the parsed lists.
    /// </summary>
    public static AssetLayerScanReport Scan(
        IEnumerable<UndertaleRoom>? rooms,
        IEnumerable<UndertaleSprite>? sprites)
    {
        var byName = new Dictionary<string, UndertaleSprite>(StringComparer.OrdinalIgnoreCase);
        if (sprites != null)
        {
            foreach (var sprite in sprites)
            {
                string name = GameData.Name(sprite?.Name);
                if (name.Length == 0 || byName.ContainsKey(name)) continue;
                byName[name] = sprite!;
            }
        }

        var references = new List<AssetLayerReference>();
        int instances = 0;
        int unresolved = 0;
        int roomsWithAssetLayers = 0;
        if (rooms == null)
            return new AssetLayerScanReport(references, instances, unresolved, roomsWithAssetLayers);

        foreach (var room in rooms)
        {
            if (room?.Layers == null) continue;
            string roomName = GameData.Name(room.Name);
            bool countedRoom = false;
            for (int l = 0; l < room.Layers.Count; l++)
            {
                var layer = room.Layers[l];
                var assets = layer?.AssetsData;
                if (assets == null) continue;
                countedRoom = true;
                string layerName = GameData.Name(layer!.LayerName);
                ScanList(assets.Sprites, false);
                ScanList(assets.NineSlices, true);

                void ScanList(UndertalePointerList<UndertaleRoom.SpriteInstance>? list, bool nineSlice)
                {
                    if (list == null) return;
                    for (int i = 0; i < list.Count; i++)
                    {
                        instances++;
                        if (roomName.Length == 0) { unresolved++; continue; }
                        var instance = list[i];
                        if (instance == null) { unresolved++; continue; }

                        bool byReference = instance.Sprite != null;
                        var sprite = instance.Sprite;
                        if (sprite == null)
                        {
                            string stored = GameData.Name(instance.Name);
                            if (stored.Length > 0) byName.TryGetValue(stored, out sprite);
                        }
                        string spriteName = GameData.Name(sprite?.Name);
                        if (sprite == null || spriteName.Length == 0) { unresolved++; continue; }

                        references.Add(new AssetLayerReference(
                            roomName, layerName, l, i, nineSlice, spriteName,
                            (int)instance.X, (int)instance.Y, byReference));
                    }
                }
            }
            if (countedRoom) roomsWithAssetLayers++;
        }

        return new AssetLayerScanReport(references, instances, unresolved, roomsWithAssetLayers);
    }
}
