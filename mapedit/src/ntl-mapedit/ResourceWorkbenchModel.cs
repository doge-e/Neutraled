using System.Drawing;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// The numbers a sprite page shows: frame count and size, plus the metadata an animation/frame strip
/// would need to display (origin, margins, nine-slice, collision masks). Read from the parsed model only.
/// </summary>
internal sealed record SpriteFrameInfo(
    int FrameCount, uint Width, uint Height, int OriginX, int OriginY,
    int MarginLeft, int MarginRight, int MarginBottom, int MarginTop,
    bool NineSlice, int MaskFrames, long MaskBytes)
{
    public bool HasFrames => FrameCount > 0;
}

/// <summary>
/// Read-only queries behind the Creator Studio MVP workbench: object -> room, sprite -> object -> room,
/// and sprite metadata. Everything here walks the already parsed model; it never loads textures, never
/// touches disk, and never mutates the document, so it is safe while data.win is open and dirty.
///
/// The reference answers are deliberately partial: <see cref="ResourceUsage.Build"/> only indexes
/// objects -> sprite and room instances -> object. GML code, asset layers, tile graphics, backgrounds and
/// sequences are NOT scanned, and <see cref="CoverageNote"/> must stay visible wherever these answers are
/// shown — a short list must not read as "nothing else uses this".
/// </summary>
internal sealed class ResourceWorkbenchIndex
{
    private readonly UndertaleData _data;
    private readonly Dictionary<string, IReadOnlyList<ObjectUse>> _roomsByObject = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _objectsBySprite = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ObjectUse>> _roomsBySprite = new(StringComparer.OrdinalIgnoreCase);

    public ResourceWorkbenchIndex(UndertaleData data) => _data = data;

    /// <summary>Shown under every reference list so a short answer is never mistaken for a complete one.</summary>
    public const string CoverageNote =
        "Coverage: objects -> sprite and room instances -> object only. GML code, asset layers, tile graphics, backgrounds and sequences are not scanned.";

    /// <summary>Rooms that place this object, with the first instance's coordinates (task 23's scan).</summary>
    public IReadOnlyList<ObjectUse> RoomsUsingObject(string objectName)
    {
        if (string.IsNullOrWhiteSpace(objectName)) return Array.Empty<ObjectUse>();
        if (_roomsByObject.TryGetValue(objectName, out var cached)) return cached;
        var rooms = ObjectUsage.Scan(Rooms(), objectName);
        _roomsByObject[objectName] = rooms;
        return rooms;
    }

    /// <summary>Objects whose sprite is this sprite (data order, no duplicates).</summary>
    public IReadOnlyList<string> ObjectsUsingSprite(string spriteName)
    {
        if (string.IsNullOrWhiteSpace(spriteName)) return Array.Empty<string>();
        if (_objectsBySprite.TryGetValue(spriteName, out var cached)) return cached;
        var names = new List<string>();
        foreach (var obj in Objects())
        {
            if (obj?.Sprite == null) continue;
            if (!string.Equals(GameData.Name(obj.Sprite.Name), spriteName, StringComparison.OrdinalIgnoreCase)) continue;
            var name = GameData.Name(obj.Name);
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        }
        _objectsBySprite[spriteName] = names;
        return names;
    }

    /// <summary>
    /// Two-hop answer: rooms that place any object that draws this sprite. Rooms are merged (one entry per
    /// room, instance counts added) and keep model order.
    /// </summary>
    public IReadOnlyList<ObjectUse> RoomsUsingSprite(string spriteName)
    {
        if (string.IsNullOrWhiteSpace(spriteName)) return Array.Empty<ObjectUse>();
        if (_roomsBySprite.TryGetValue(spriteName, out var cached)) return cached;
        var merged = new List<ObjectUse>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var objName in ObjectsUsingSprite(spriteName))
        {
            foreach (var hit in RoomsUsingObject(objName))
            {
                if (index.TryGetValue(hit.RoomName, out int at))
                {
                    var prev = merged[at];
                    merged[at] = prev with { Count = prev.Count + hit.Count };
                }
                else
                {
                    index[hit.RoomName] = merged.Count;
                    merged.Add(hit);
                }
            }
        }
        _roomsBySprite[spriteName] = merged;
        return merged;
    }

    /// <summary>Frame count/size/margins/masks for a sprite; a null sprite reports an empty shell.</summary>
    public static SpriteFrameInfo DescribeSprite(UndertaleSprite? spr)
    {
        if (spr == null) return new SpriteFrameInfo(0, 0, 0, 0, 0, 0, 0, 0, 0, false, 0, 0);
        int frames = spr.Textures?.Count ?? 0;
        long maskBytes = 0;
        int maskFrames = 0;
        if (spr.CollisionMasks != null)
        {
            foreach (var mask in spr.CollisionMasks)
            {
                maskFrames++;
                maskBytes += mask?.Data?.Length ?? 0;
            }
        }
        return new SpriteFrameInfo(frames, spr.Width, spr.Height, spr.OriginX, spr.OriginY,
            spr.MarginLeft, spr.MarginRight, spr.MarginBottom, spr.MarginTop,
            spr.V3NineSlice is { Enabled: true }, maskFrames, maskBytes);
    }

    public UndertaleSprite? FindSprite(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Data().Sprites?.FirstOrDefault(s => s != null &&
            string.Equals(GameData.Name(s.Name), name, StringComparison.OrdinalIgnoreCase));
    }

    public UndertaleGameObject? FindObject(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Objects().FirstOrDefault(o => o != null &&
            string.Equals(GameData.Name(o.Name), name, StringComparison.OrdinalIgnoreCase));
    }

    public UndertaleRoom? FindRoom(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Rooms().FirstOrDefault(r => r != null &&
            string.Equals(GameData.Name(r.Name), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>One-line description used by tests and tooltips; keeps every number visible.</summary>
    public static string Summary(SpriteFrameInfo info)
        => info.HasFrames
            ? $"{info.FrameCount} frame(s) · {info.Width}x{info.Height} px · origin {info.OriginX},{info.OriginY} · margins {info.MarginLeft}/{info.MarginRight}/{info.MarginBottom}/{info.MarginTop} · nine-slice {(info.NineSlice ? "on" : "off")} · masks {info.MaskFrames} frame(s), {info.MaskBytes} B"
            : "no frames";

    private UndertaleData Data() => _data;
    private IEnumerable<UndertaleGameObject> Objects() => _data?.GameObjects ?? Enumerable.Empty<UndertaleGameObject>();
    private IEnumerable<UndertaleRoom> Rooms() => _data?.Rooms ?? Enumerable.Empty<UndertaleRoom>();
}
