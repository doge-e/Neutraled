using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// One room tile placement that names an image resource. Legacy asset-layer tiles carry a sprite pointer
/// (DELTARUNE's sprite mode) or, in older background-mode data, a background pointer. A native tile layer
/// names its tileset once for the whole layer, so the placement identity is the layer, not a cell.
///
/// Geometry stays separate from identity: <see cref="X"/>/<see cref="Y"/> are the values actually stored on a
/// legacy tile (never inferred), native layers only expose their grid size and filled-cell count, and
/// <see cref="TileIndex"/> is -1 when the resource belongs to a tileset rather than one tile.
/// </summary>
internal sealed record RoomTileUse(
    string RoomName,
    string LayerName,
    int LayerIndex,
    int TileIndex,
    bool Legacy,
    bool NativeLayer,
    string SpriteName,
    string BackgroundName,
    int X,
    int Y,
    uint TilesX,
    uint TilesY,
    int Cells);

/// <summary>
/// One immutable tile scan over a parsed model (task 64). It separates the two target families so callers
/// cannot accidentally treat a tileset background as a sprite, and counts every tile/layer it could not
/// resolve instead of guessing a resource from a missing or dangling pointer.
/// </summary>
internal sealed class RoomTileScanReport
{
    public RoomTileScanReport(
        IReadOnlyList<RoomTileUse> spriteUses,
        IReadOnlyList<RoomTileUse> tilesetUses,
        int legacyTiles,
        int unresolvedLegacyTiles,
        int nativeLayers,
        int unresolvedNativeLayers,
        int unreadableNativeLayers,
        int roomsWithTiles)
    {
        SpriteUses = spriteUses;
        TilesetUses = tilesetUses;
        LegacyTiles = legacyTiles;
        UnresolvedLegacyTiles = unresolvedLegacyTiles;
        NativeLayers = nativeLayers;
        UnresolvedNativeLayers = unresolvedNativeLayers;
        UnreadableNativeLayers = unreadableNativeLayers;
        RoomsWithTiles = roomsWithTiles;
    }

    /// <summary>Legacy tiles that resolve to a sprite (the common DELTARUNE case).</summary>
    public IReadOnlyList<RoomTileUse> SpriteUses { get; }

    /// <summary>Tilesets named by native tile layers, plus legacy background-mode tiles.</summary>
    public IReadOnlyList<RoomTileUse> TilesetUses { get; }

    /// <summary>Every legacy tile seen, resolved or not.</summary>
    public int LegacyTiles { get; }

    /// <summary>Legacy tiles with no usable sprite/background pointer or an unknown resource name.</summary>
    public int UnresolvedLegacyTiles { get; }

    /// <summary>Native tile layers seen (a layer whose <c>TilesData</c> exists).</summary>
    public int NativeLayers { get; }

    /// <summary>Native tile layers with no tileset background, or a nameless/unknown one.</summary>
    public int UnresolvedNativeLayers { get; }

    /// <summary>Native tile layers that advertise a tileset but carry no cell data object.</summary>
    public int UnreadableNativeLayers { get; }

    /// <summary>Rooms that contain at least one legacy tile or native tile layer.</summary>
    public int RoomsWithTiles { get; }
}

/// <summary>
/// Task 64 scanner: room tiles -> sprite / background references, independent of the GML and asset-layer
/// scanners. It only reads the parsed model, never loads a texture and never mutates the room or data.win.
/// </summary>
internal static class RoomTileScanner
{
    public static RoomTileScanReport Scan(UndertaleData? data) =>
        Scan(data?.Rooms, data?.Sprites, data?.Backgrounds);

    /// <summary>
    /// Test-friendly overload: accepts the three lists directly so a fixture does not need a fully
    /// initialised <see cref="UndertaleData"/> (whose list getters allocate on first touch).
    /// </summary>
    public static RoomTileScanReport Scan(
        IEnumerable<UndertaleRoom>? rooms,
        IEnumerable<UndertaleSprite>? sprites,
        IEnumerable<UndertaleBackground>? backgrounds)
    {
        var spriteNames = NameSet(sprites?.Select(s => GameData.Name(s?.Name)));
        var backgroundNames = NameSet(backgrounds?.Select(b => GameData.Name(b?.Name)));
        var spriteUses = new List<RoomTileUse>();
        var tilesetUses = new List<RoomTileUse>();
        int legacyTiles = 0, unresolvedLegacy = 0, nativeLayers = 0, unresolvedNative = 0, unreadableNative = 0;
        int roomsWithTiles = 0;

        foreach (var room in rooms ?? Enumerable.Empty<UndertaleRoom>())
        {
            if (room == null) continue;
            string roomName = GameData.Name(room.Name);
            bool roomHasTiles = false;
            var layers = room.Layers;
            for (int l = 0; l < (layers?.Count ?? 0); l++)
            {
                var layer = layers![l];
                if (layer == null) continue;
                string layerName = GameData.Name(layer.LayerName);

                if (layer.AssetsData?.LegacyTiles is { } legacy)
                {
                    roomHasTiles |= legacy.Count > 0;
                    for (int i = 0; i < legacy.Count; i++)
                    {
                        legacyTiles++;
                        var tile = legacy[i];
                        if (tile == null || roomName.Length == 0) { unresolvedLegacy++; continue; }

                        // Sprite mode is DELTARUNE's actual storage; background mode is the older layout.
                        string spriteName = GameData.Name(tile.SpriteDefinition?.Name);
                        if (spriteName.Length > 0)
                        {
                            if (!spriteNames.Contains(spriteName)) { unresolvedLegacy++; continue; }
                            spriteUses.Add(new RoomTileUse(roomName, layerName, l, i, true, false,
                                spriteName, string.Empty, tile.X, tile.Y, 0, 0, 1));
                            continue;
                        }

                        string backgroundName = GameData.Name(tile.BackgroundDefinition?.Name);
                        if (backgroundName.Length > 0 && backgroundNames.Contains(backgroundName))
                        {
                            tilesetUses.Add(new RoomTileUse(roomName, layerName, l, i, true, false,
                                string.Empty, backgroundName, tile.X, tile.Y, 0, 0, 1));
                            continue;
                        }

                        unresolvedLegacy++;
                    }
                }

                var tiles = layer.TilesData;
                if (tiles != null)
                {
                    nativeLayers++;
                    roomHasTiles = true;
                    int cells = -1;
                    if (tiles.TileData == null) unreadableNative++;
                    else
                    {
                        cells = 0;
                        foreach (var row in tiles.TileData)
                        {
                            if (row == null) continue;
                            foreach (uint cell in row) if (cell != 0) cells++;
                        }
                    }

                    string tileset = GameData.Name(tiles.Background?.Name);
                    if (tileset.Length == 0 || !backgroundNames.Contains(tileset)) unresolvedNative++;
                    else
                        tilesetUses.Add(new RoomTileUse(roomName, layerName, l, -1, false, true,
                            string.Empty, tileset, 0, 0, tiles.TilesX, tiles.TilesY, cells));
                }
            }
            if (roomHasTiles) roomsWithTiles++;
        }

        return new RoomTileScanReport(spriteUses, tilesetUses, legacyTiles, unresolvedLegacy,
            nativeLayers, unresolvedNative, unreadableNative, roomsWithTiles);
    }

    private static HashSet<string> NameSet(IEnumerable<string>? names)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names ?? Enumerable.Empty<string>())
            if (name.Length > 0) set.Add(name);
        return set;
    }
}
