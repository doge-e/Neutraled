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
    bool NineSlice, int MaskFrames, long MaskBytes, uint BBoxMode)
{
    public bool HasFrames => FrameCount > 0;
}

/// <summary>
/// One frame's entry in the texture-page tables: which TPAG (texture page item) it points at, which
/// embedded texture page that item lives on, and the source rectangle inside that page. Every index is
/// resolved by identity against the parsed lists; when a frame has no entry, or the entry points at a
/// page item that is not in <c>data.TexturePageItems</c>, the corresponding index stays -1 so the UI can
/// say "unavailable" instead of printing a guess.
/// </summary>
internal sealed record SpriteTextureSlot(
    int FrameIndex, int FrameCount, bool HasEntry, bool HasTexturePageItem, bool HasTexturePage,
    int TpagIndex, int PageIndex, uint SourceX, uint SourceY, uint SourceWidth, uint SourceHeight,
    int PageWidth, int PageHeight)
{
    public bool Complete => HasEntry && HasTexturePageItem && HasTexturePage;
}

/// <summary>
/// Counts a room page can read reliably from the parsed model: layer/instance counts, the number of
/// non-empty native tile cells (a native tile layer stores a 0 for "empty"), and legacy asset-layer
/// tiles. <see cref="TileDataReadable"/> is false when a layer advertises a kind but has no data object,
/// so the UI can print "unavailable" rather than a misleading zero.
/// </summary>
internal sealed record RoomWorkbenchInfo(
    int Layers, int Instances, int TileCells, int LegacyTiles, bool TileDataReadable,
    int TileLayers, int AssetsLayers, int AssetSprites, int NineSlices, int BackgroundLayers, int Sequences);

/// <summary>
/// Read-only queries behind the Creator Studio MVP workbench: object -> room, sprite -> object -> room,
/// and sprite metadata. Everything here walks the already parsed model; it never loads textures, never
/// touches disk, and never mutates the document, so it is safe while data.win is open and dirty.
///
/// The reference answers are deliberately partial: <see cref="ResourceUsage.Build"/> only indexes
/// objects -> sprite and room instances -> object, <see cref="AssetLayerScanner"/> adds room asset-layer
/// sprite/nine-slice placements, <see cref="RoomTileScanner"/> adds legacy tile -> sprite and tileset ->
/// background references, <see cref="BackgroundScanner"/> adds background entry / background-layer
/// references, <see cref="SequenceScanner"/> adds sequence keyframes and placements, and the GML scan adds
/// code references. Per-pixel tile decoding, texture page contents, particle systems and text items are
/// NOT scanned, and
/// <see cref="CoverageNote"/> must stay visible wherever these answers are shown — a short list must not
/// read as "nothing else uses this".
/// </summary>
internal sealed class ResourceWorkbenchIndex
{
    private readonly UndertaleData _data;
    private readonly Dictionary<string, IReadOnlyList<ObjectUse>> _roomsByObject = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _objectsBySprite = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ObjectUse>> _roomsBySprite = new(StringComparer.OrdinalIgnoreCase);
    private AssetLayerScanReport? _assetLayerScan;
    private Dictionary<string, IReadOnlyList<AssetLayerReference>>? _directBySprite;
    private RoomTileScanReport? _tileScan;
    private Dictionary<string, IReadOnlyList<RoomTileUse>>? _directTilesBySprite;
    private Dictionary<string, IReadOnlyList<RoomTileUse>>? _roomsByTileset;
    private BackgroundScanReport? _backgroundScan;
    private Dictionary<string, IReadOnlyList<BackgroundLayerUse>>? _backgroundLayersBySprite;
    private Dictionary<string, IReadOnlyList<RoomBackgroundUse>>? _roomsByBackground;
    private SequenceScanReport? _sequenceScan;
    private Dictionary<string, IReadOnlyList<SequencePlacement>>? _placementsBySequence;
    private Dictionary<string, IReadOnlyList<SequenceReference>>? _sequenceRefsByTarget;

    public ResourceWorkbenchIndex(UndertaleData data) => _data = data;

    /// <summary>Shown under every reference list so a short answer is never mistaken for a complete one.</summary>
    public const string CoverageNote =
        "Reference coverage: object -> sprite, room instance -> object, room asset-layer sprite / nine-slice placements, room legacy tile -> sprite or tileset -> background, room background entry -> background, background layer -> sprite, sequence keyframes -> sprite / object / sound / nested sequence, and room sequence placements come from the parsed model. GML code is scanned statically for sprite names in scripts, object events and room creation code; comments and string literals are excluded, but this is static recognition, not a complete runtime reference analysis. Direct references name the sprite, tileset, background, object or sound itself; an object's sprite slot and sequence -> sequence nesting are indirect because runtime code or composition can override them. The following are not scanned: texture page contents, per-pixel tile decoding, particle systems and text items, and code that failed to decompile. An empty list means nothing was found in the scanned range — it does not mean the resource is unused.";

    /// <summary>One-line caption for a GML hit: where it was found and which syntactic slot matched.</summary>
    public static string GmlReferenceLine(GmlSpriteReference hit)
    {
        string where = hit.Line > 0 ? "L" + hit.Line : "L?";
        string confidence = hit.Confidence == GmlReferenceConfidence.High ? "" : MerLang.T(" · low confidence");
        return "[GML] " + hit.Source + " · " + where + " · " + RuleLabel(hit.Rule) + confidence;
    }

    /// <summary>The rule that made this a reference, in the same words a user would grep for.</summary>
    public static string RuleLabel(GmlReferenceRule rule) => rule switch
    {
        GmlReferenceRule.SpriteIndexAssignment => "sprite_index",
        GmlReferenceRule.MaskIndexAssignment => "mask_index",
        GmlReferenceRule.DrawSpriteFirstArgument => "draw_sprite",
        GmlReferenceRule.SpriteFunctionFirstArgument => "sprite_*()",
        _ => MerLang.T("name only"),
    };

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

    /// <summary>
    /// Task 63: the same asset-layer scan the reference graph consumes, so the workbench's direct-placement
    /// answers are the graph's model edges and cannot drift from them. Scanned lazily, once per loaded data.
    /// </summary>
    public AssetLayerScanReport AssetLayers => _assetLayerScan ??= AssetLayerScanner.Scan(_data);

    /// <summary>
    /// Every room asset-layer placement of this sprite (sprite instances and nine-slice instances), in model
    /// order. These are direct references: the layer names the sprite itself, not through an object.
    /// </summary>
    public IReadOnlyList<AssetLayerReference> DirectAssetLayerUses(string spriteName)
    {
        if (string.IsNullOrWhiteSpace(spriteName)) return Array.Empty<AssetLayerReference>();
        if (_directBySprite == null)
        {
            var map = new Dictionary<string, List<AssetLayerReference>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in AssetLayers.References)
            {
                if (!map.TryGetValue(hit.SpriteName, out var list))
                    map[hit.SpriteName] = list = new List<AssetLayerReference>();
                list.Add(hit);
            }
            _directBySprite = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<AssetLayerReference>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _directBySprite.TryGetValue(spriteName, out var found) ? found : Array.Empty<AssetLayerReference>();
    }

    /// <summary>One tile scan shared by the direct-tile and tileset queries (built on first use).</summary>
    public RoomTileScanReport TileScan => _tileScan ??= RoomTileScanner.Scan(_data);

    /// <summary>
    /// Every legacy tile that names this sprite, in model order. These are direct references from the room's
    /// tile data; a native tile layer never appears here because it names a tileset, not a sprite.
    /// </summary>
    public IReadOnlyList<RoomTileUse> DirectTileUses(string spriteName)
    {
        if (string.IsNullOrWhiteSpace(spriteName)) return Array.Empty<RoomTileUse>();
        if (_directTilesBySprite == null)
        {
            var map = new Dictionary<string, List<RoomTileUse>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in TileScan.SpriteUses)
            {
                if (!map.TryGetValue(hit.SpriteName, out var list))
                    map[hit.SpriteName] = list = new List<RoomTileUse>();
                list.Add(hit);
            }
            _directTilesBySprite = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<RoomTileUse>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _directTilesBySprite.TryGetValue(spriteName, out var found)
            ? found : Array.Empty<RoomTileUse>();
    }

    /// <summary>Rooms whose native tile layer or legacy background-mode tile names this tileset background.</summary>
    public IReadOnlyList<RoomTileUse> RoomsUsingTileset(string backgroundName)
    {
        if (string.IsNullOrWhiteSpace(backgroundName)) return Array.Empty<RoomTileUse>();
        if (_roomsByTileset == null)
        {
            var map = new Dictionary<string, List<RoomTileUse>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in TileScan.TilesetUses)
            {
                if (!map.TryGetValue(hit.BackgroundName, out var list))
                    map[hit.BackgroundName] = list = new List<RoomTileUse>();
                list.Add(hit);
            }
            _roomsByTileset = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<RoomTileUse>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _roomsByTileset.TryGetValue(backgroundName, out var found)
            ? found : Array.Empty<RoomTileUse>();
    }

    /// <summary>One background scan shared by the background and background-layer queries.</summary>
    public BackgroundScanReport BackgroundScan => _backgroundScan ??= BackgroundScanner.Scan(_data);

    /// <summary>Every background layer that shows this sprite (direct reference, no object hop).</summary>
    public IReadOnlyList<BackgroundLayerUse> DirectBackgroundLayerUses(string spriteName)
    {
        if (string.IsNullOrWhiteSpace(spriteName)) return Array.Empty<BackgroundLayerUse>();
        if (_backgroundLayersBySprite == null)
        {
            var map = new Dictionary<string, List<BackgroundLayerUse>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in BackgroundScan.BackgroundLayers)
            {
                if (!map.TryGetValue(hit.SpriteName, out var list))
                    map[hit.SpriteName] = list = new List<BackgroundLayerUse>();
                list.Add(hit);
            }
            _backgroundLayersBySprite = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<BackgroundLayerUse>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _backgroundLayersBySprite.TryGetValue(spriteName, out var found)
            ? found : Array.Empty<BackgroundLayerUse>();
    }

    /// <summary>Legacy room background entries that name this background resource.</summary>
    public IReadOnlyList<RoomBackgroundUse> RoomBackgroundUses(string backgroundName)
    {
        if (string.IsNullOrWhiteSpace(backgroundName)) return Array.Empty<RoomBackgroundUse>();
        if (_roomsByBackground == null)
        {
            var map = new Dictionary<string, List<RoomBackgroundUse>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in BackgroundScan.RoomBackgrounds)
            {
                if (!map.TryGetValue(hit.BackgroundName, out var list))
                    map[hit.BackgroundName] = list = new List<RoomBackgroundUse>();
                list.Add(hit);
            }
            _roomsByBackground = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<RoomBackgroundUse>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _roomsByBackground.TryGetValue(backgroundName, out var found)
            ? found : Array.Empty<RoomBackgroundUse>();
    }

    /// <summary>One sequence scan shared by every sequence query; DR may have zero sequences.</summary>
    public SequenceScanReport SequenceScan => _sequenceScan ??= SequenceScanner.Scan(_data);

    /// <summary>Rooms that place this sequence, in model order (room-level first, then asset layers).</summary>
    public IReadOnlyList<SequencePlacement> SequencePlacementsOf(string sequenceName)
    {
        if (string.IsNullOrWhiteSpace(sequenceName)) return Array.Empty<SequencePlacement>();
        if (_placementsBySequence == null)
        {
            var map = new Dictionary<string, List<SequencePlacement>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in SequenceScan.Placements)
            {
                if (!map.TryGetValue(hit.SequenceName, out var list))
                    map[hit.SequenceName] = list = new List<SequencePlacement>();
                list.Add(hit);
            }
            _placementsBySequence = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<SequencePlacement>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _placementsBySequence.TryGetValue(sequenceName, out var found)
            ? found : Array.Empty<SequencePlacement>();
    }

    /// <summary>Sequence keyframes that name this sprite.</summary>
    public IReadOnlyList<SequenceReference> SequencesUsingSprite(string spriteName)
        => SequenceRefs(SequenceReferenceKind.Sprite, spriteName);

    /// <summary>Sequence keyframes that name this object.</summary>
    public IReadOnlyList<SequenceReference> SequencesUsingObject(string objectName)
        => SequenceRefs(SequenceReferenceKind.Object, objectName);

    /// <summary>Sequence keyframes that name this sound.</summary>
    public IReadOnlyList<SequenceReference> SequencesUsingSound(string soundName)
        => SequenceRefs(SequenceReferenceKind.Sound, soundName);

    /// <summary>Everything the scanned sequences name as resources (outgoing references).</summary>
    public IReadOnlyList<SequenceReference> SequenceOutgoing(string sequenceName)
    {
        if (string.IsNullOrWhiteSpace(sequenceName)) return Array.Empty<SequenceReference>();
        return SequenceScan.References
            .Where(r => string.Equals(r.SequenceName, sequenceName, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public UndertaleSequence? FindSequence(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Data().Sequences?.FirstOrDefault(s => s != null &&
            string.Equals(GameData.Name(s.Name), name, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<SequenceReference> SequenceRefs(SequenceReferenceKind kind, string targetName)
    {
        if (string.IsNullOrWhiteSpace(targetName)) return Array.Empty<SequenceReference>();
        if (_sequenceRefsByTarget == null)
        {
            var map = new Dictionary<string, List<SequenceReference>>(StringComparer.OrdinalIgnoreCase);
            foreach (var hit in SequenceScan.References)
            {
                string key = SequenceKey(hit.Kind, hit.TargetName);
                if (!map.TryGetValue(key, out var list)) map[key] = list = new List<SequenceReference>();
                list.Add(hit);
            }
            _sequenceRefsByTarget = map.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyList<SequenceReference>)kv.Value, StringComparer.OrdinalIgnoreCase);
        }
        return _sequenceRefsByTarget.TryGetValue(SequenceKey(kind, targetName), out var found)
            ? found : Array.Empty<SequenceReference>();
    }

    private static string SequenceKey(SequenceReferenceKind kind, string targetName)
        => ((int)kind).ToString() + "/" + targetName;

    /// <summary>
    /// Distinct tilesets this room names, in layer order. Only names actually stored on the room are listed:
    /// a legacy tile counts its background-mode tileset, a native layer counts its layer tileset.
    /// </summary>
    public static IReadOnlyList<string> TilesetsOf(UndertaleRoom? room)
    {
        if (room?.Layers == null) return Array.Empty<string>();
        var names = new List<string>();
        foreach (var layer in room.Layers)
        {
            if (layer == null) continue;
            string native = GameData.Name(layer.TilesData?.Background?.Name);
            if (native.Length > 0 && !names.Contains(native, StringComparer.OrdinalIgnoreCase))
                names.Add(native);
            var legacy = layer.AssetsData?.LegacyTiles;
            if (legacy == null) continue;
            foreach (var tile in legacy)
            {
                string background = GameData.Name(tile?.BackgroundDefinition?.Name);
                if (background.Length > 0 && !names.Contains(background, StringComparer.OrdinalIgnoreCase))
                    names.Add(background);
            }
        }
        return names;
    }

    /// <summary>Frame count/size/margins/masks for a sprite; a null sprite reports an empty shell.</summary>
    public static SpriteFrameInfo DescribeSprite(UndertaleSprite? spr)
    {
        if (spr == null) return new SpriteFrameInfo(0, 0, 0, 0, 0, 0, 0, 0, 0, false, 0, 0, 0);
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
            spr.V3NineSlice is { Enabled: true }, maskFrames, maskBytes, spr.BBoxMode);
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
            ? $"{info.FrameCount} frame(s) · {info.Width}x{info.Height} px · origin {info.OriginX},{info.OriginY} · margins {info.MarginLeft}/{info.MarginRight}/{info.MarginBottom}/{info.MarginTop} · bbox mode {info.BBoxMode} · nine-slice {(info.NineSlice ? "on" : "off")} · masks {info.MaskFrames} frame(s), {info.MaskBytes} B"
            : "no frames";

    /// <summary>
    /// Resolve one frame to its texture-page item and page. Indices are found by reference, so a frame
    /// whose item was removed from the table reports -1 instead of a stale position. Never decodes pixels.
    /// </summary>
    public static SpriteTextureSlot DescribeSlot(UndertaleData? data, UndertaleSprite? spr, int frameIndex)
    {
        int count = spr?.Textures?.Count ?? 0;
        if (data == null || spr == null || frameIndex < 0 || frameIndex >= count)
            return new SpriteTextureSlot(frameIndex, count, false, false, false, -1, -1, 0, 0, 0, 0, 0, 0);
        var tpi = spr.Textures![frameIndex]?.Texture;
        if (tpi == null)
            return new SpriteTextureSlot(frameIndex, count, true, false, false, -1, -1, 0, 0, 0, 0, 0, 0);
        var page = tpi.TexturePage;
        int tpag = IndexOfReference(data.TexturePageItems, tpi);
        int pageIndex = page == null ? -1 : IndexOfReference(data.EmbeddedTextures, page);
        return new SpriteTextureSlot(frameIndex, count, true, true, page != null,
            tpag, pageIndex,
            tpi.SourceX, tpi.SourceY, tpi.SourceWidth, tpi.SourceHeight,
            page?.TextureWidth ?? 0, page?.TextureHeight ?? 0);
    }

    /// <summary>Layer/instance/tile counts for a room page; null-safe and never mutates the room.</summary>
    public static RoomWorkbenchInfo DescribeRoom(UndertaleRoom? room)
    {
        if (room == null) return new RoomWorkbenchInfo(0, 0, 0, 0, true, 0, 0, 0, 0, 0, 0);
        int layers = 0, instances = 0, cells = 0, legacyTiles = 0, tileLayers = 0, assetsLayers = 0;
        int assetSprites = 0, nineSlices = 0, backgroundLayers = 0, sequences = 0;
        bool tileDataReadable = true;
        foreach (var layer in room.Layers ?? Enumerable.Empty<UndertaleRoom.Layer>())
        {
            if (layer == null) continue;
            layers++;
            instances += layer.InstancesData?.Instances?.Count ?? 0;
            if (layer.BackgroundData != null) backgroundLayers++;
            sequences += layer.AssetsData?.Sequences?.Count ?? 0;
            if (layer.LayerType == UndertaleRoom.LayerType.Tiles)
            {
                tileLayers++;
                var rows = layer.TilesData?.TileData;
                if (rows == null) { tileDataReadable = false; continue; }
                foreach (var row in rows)
                {
                    if (row == null) continue;
                    foreach (uint cell in row) if (cell != 0) cells++;
                }
            }
            if (layer.AssetsData != null)
            {
                assetSprites += layer.AssetsData.Sprites?.Count ?? 0;
                nineSlices += layer.AssetsData.NineSlices?.Count ?? 0;
            }
            if (layer.LayerType == UndertaleRoom.LayerType.Assets)
            {
                assetsLayers++;
                var list = layer.AssetsData?.LegacyTiles;
                if (list == null) { tileDataReadable = false; continue; }
                legacyTiles += list.Count;
            }
        }
        sequences += room.Sequences?.Count ?? 0;
        return new RoomWorkbenchInfo(layers, instances, cells, legacyTiles, tileDataReadable, tileLayers, assetsLayers,
            assetSprites, nineSlices, backgroundLayers, sequences);
    }

    private static int IndexOfReference<T>(IEnumerable<T>? list, T value) where T : class
    {
        if (list == null) return -1;
        int i = 0;
        foreach (var item in list)
        {
            if (ReferenceEquals(item, value)) return i;
            i++;
        }
        return -1;
    }

    private UndertaleData Data() => _data;
    private IEnumerable<UndertaleGameObject> Objects() => _data?.GameObjects ?? Enumerable.Empty<UndertaleGameObject>();
    private IEnumerable<UndertaleRoom> Rooms() => _data?.Rooms ?? Enumerable.Empty<UndertaleRoom>();
}

/// <summary>
/// Small bounded cache of rendered room thumbnails for the workbench's room page. Every bitmap in here
/// was created by this cache through <see cref="RoomRender.RoomThumbnail"/>; the editor's own render
/// cache (<see cref="EditorDocument.RenderRoom"/>) is separate and is never touched, so disposing an
/// entry here can never free a bitmap the canvas is still painting.
///
/// Capacity is a hard FIFO bound (default 32 rooms): browsing a 300-room chapter must not accumulate
/// hundreds of megabytes. <see cref="Dispose"/> drops the whole cache when the dialog closes.
/// </summary>
internal sealed class RoomThumbnailCache : IDisposable
{
    private readonly GameData _gd;
    private readonly int _capacity;
    private readonly Dictionary<UndertaleRoom, Bitmap> _byRoom = new();
    private readonly Queue<UndertaleRoom> _order = new();

    public RoomThumbnailCache(GameData gd, int capacity = 32)
    {
        _gd = gd;
        _capacity = Math.Max(1, capacity);
    }

    public int Count => _byRoom.Count;
    public int Capacity => _capacity;

    /// <summary>Render (or reuse) a thumbnail bounded to 192 px; the caller must not dispose the result.</summary>
    public Bitmap Get(UndertaleRoom room, int maxSize = 192)
    {
        if (_byRoom.TryGetValue(room, out var cached))
        {
            // Move the answered room to the newest slot: the one on screen must never be the next victim.
            Touch(room);
            return cached;
        }
        var bmp = RoomRender.RoomThumbnail(_gd, room, maxSize);
        _byRoom[room] = bmp;
        _order.Enqueue(room);
        while (_order.Count > _capacity)
        {
            var old = _order.Dequeue();
            if (_byRoom.Remove(old, out var stale)) stale.Dispose();
        }
        return bmp;
    }

    private void Touch(UndertaleRoom room)
    {
        if (_order.Count == 0) return;
        var kept = _order.Where(r => !ReferenceEquals(r, room)).ToArray();
        _order.Clear();
        foreach (var r in kept) _order.Enqueue(r);
        _order.Enqueue(room);
    }

    /// <summary>Drop every cached bitmap (used when the dialog closes or the model changes).</summary>
    public void Clear()
    {
        foreach (var bmp in _byRoom.Values) bmp.Dispose();
        _byRoom.Clear();
        _order.Clear();
    }

    public void Dispose() => Clear();
}
