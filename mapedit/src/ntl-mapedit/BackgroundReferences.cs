using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// One legacy room background entry (<c>room.Backgrounds[i].BackgroundDefinition</c>). The entry keeps the
/// stored enabled flag and offsets so a disabled entry is visible as stored data, not silently dropped.
/// </summary>
internal sealed record RoomBackgroundUse(
    string RoomName, int Index, string BackgroundName, bool Enabled, int X, int Y);

/// <summary>
/// One background layer's sprite (<c>layer.BackgroundData.Sprite</c>). DELTARUNE uses background layers
/// heavily and the model stores a Sprite, not an <see cref="UndertaleBackground"/>; the offsets are the
/// layer's own scroll offsets, not invented room coordinates.
/// </summary>
internal sealed record BackgroundLayerUse(
    string RoomName, string LayerName, int LayerIndex, string SpriteName, float OffsetX, float OffsetY);

/// <summary>
/// Background-side scan report: legacy room background entries and background-layer sprites. Both are
/// read-only model facts; a dangling or unnamed pointer is counted in the unresolved fields and produces
/// no reference.
/// </summary>
internal sealed class BackgroundScanReport
{
    public BackgroundScanReport(
        IReadOnlyList<RoomBackgroundUse> roomBackgrounds,
        IReadOnlyList<BackgroundLayerUse> backgroundLayers,
        int unresolvedRoomBackgrounds,
        int unresolvedBackgroundLayers,
        int roomsWithBackgrounds)
    {
        RoomBackgrounds = roomBackgrounds;
        BackgroundLayers = backgroundLayers;
        UnresolvedRoomBackgrounds = unresolvedRoomBackgrounds;
        UnresolvedBackgroundLayers = unresolvedBackgroundLayers;
        RoomsWithBackgrounds = roomsWithBackgrounds;
    }

    public IReadOnlyList<RoomBackgroundUse> RoomBackgrounds { get; }
    public IReadOnlyList<BackgroundLayerUse> BackgroundLayers { get; }
    public int UnresolvedRoomBackgrounds { get; }
    public int UnresolvedBackgroundLayers { get; }
    public int RoomsWithBackgrounds { get; }
}

/// <summary>
/// Task 65 background scan. It walks only the parsed model and never loads a texture or writes data.win:
/// legacy room background entries name an <see cref="UndertaleBackground"/>, while a background layer names
/// a Sprite. The two are kept apart on purpose — conflating them would make "background" point at two
/// different resource families.
/// </summary>
internal static class BackgroundScanner
{
    public static BackgroundScanReport Scan(UndertaleData? data)
        => Scan(data?.Rooms, data?.Sprites);

    public static BackgroundScanReport Scan(
        IEnumerable<UndertaleRoom>? rooms, IEnumerable<UndertaleSprite>? sprites)
    {
        var roomBackgrounds = new List<RoomBackgroundUse>();
        var backgroundLayers = new List<BackgroundLayerUse>();
        int unresolvedRoomBackgrounds = 0;
        int unresolvedBackgroundLayers = 0;
        int roomsWithBackgrounds = 0;

        var spriteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sprites != null)
            foreach (var sprite in sprites)
            {
                string name = GameData.Name(sprite?.Name);
                if (name.Length > 0) spriteNames.Add(name);
            }

        if (rooms == null)
            return new BackgroundScanReport(roomBackgrounds, backgroundLayers,
                unresolvedRoomBackgrounds, unresolvedBackgroundLayers, roomsWithBackgrounds);

        foreach (var room in rooms)
        {
            if (room == null) continue;
            string roomName = GameData.Name(room.Name);
            bool hasBackground = false;

            var entries = room.Backgrounds;
            if (entries != null)
                for (int i = 0; i < entries.Count; i++)
                {
                    hasBackground = true;
                    var entry = entries[i];
                    string backgroundName = GameData.Name(entry?.BackgroundDefinition?.Name);
                    if (roomName.Length == 0 || entry?.BackgroundDefinition == null || backgroundName.Length == 0)
                    {
                        unresolvedRoomBackgrounds++;
                        continue;
                    }
                    roomBackgrounds.Add(new RoomBackgroundUse(roomName, i, backgroundName,
                        entry.Enabled, entry.X, entry.Y));
                }

            if (room.Layers != null)
                for (int l = 0; l < room.Layers.Count; l++)
                {
                    var layer = room.Layers[l];
                    var backgroundData = layer?.BackgroundData;
                    if (backgroundData == null) continue;
                    hasBackground = true;
                    string spriteName = GameData.Name(backgroundData.Sprite?.Name);
                    if (roomName.Length == 0 || backgroundData.Sprite == null || spriteName.Length == 0 ||
                        !spriteNames.Contains(spriteName))
                    {
                        unresolvedBackgroundLayers++;
                        continue;
                    }
                    backgroundLayers.Add(new BackgroundLayerUse(roomName, GameData.Name(layer.LayerName), l,
                        spriteName, backgroundData.XOffset, backgroundData.YOffset));
                }

            // A nameless room has no stable identity: its entries are still counted unresolved, but it is
            // not reported as a room with backgrounds (there is no room name to show or query).
            if (hasBackground && roomName.Length > 0) roomsWithBackgrounds++;
        }

        return new BackgroundScanReport(roomBackgrounds, backgroundLayers,
            unresolvedRoomBackgrounds, unresolvedBackgroundLayers, roomsWithBackgrounds);
    }
}