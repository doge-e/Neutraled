using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>What a reference edge means at the model level (not how it was found).</summary>
internal enum ResourceReferenceKind
{
    /// <summary>An object's sprite slot points at a sprite.</summary>
    ObjectSprite,

    /// <summary>A room instance places an object.</summary>
    RoomInstance,

    /// <summary>GML code names a sprite in a sprite slot (or, with low confidence, merely mentions the name).</summary>
    GmlSprite,

    /// <summary>A room's asset layer places a sprite directly (sprite instance or nine-slice instance).</summary>
    RoomAssetSprite,

    /// <summary>A room's legacy asset-layer tile names a sprite (DELTARUNE's sprite-mode tiles).</summary>
    RoomLegacyTile,

    /// <summary>A room names a tileset background (native tile layer or a legacy background-mode tile).</summary>
    RoomTileset,

    /// <summary>A room names a legacy background entry (<c>room.Backgrounds</c>).</summary>
    RoomBackground,

    /// <summary>A room background layer shows a sprite (<c>layer.BackgroundData.Sprite</c>).</summary>
    RoomBackgroundSprite,

    /// <summary>A room places a sequence (room-level list or an asset-layer sequence instance).</summary>
    RoomSequence,

    /// <summary>A sequence graphic keyframe names a sprite.</summary>
    SequenceSprite,

    /// <summary>A sequence instance keyframe names an object.</summary>
    SequenceObject,

    /// <summary>A sequence audio keyframe names a sound.</summary>
    SequenceSound,

    /// <summary>A sequence keyframe names another sequence (composition, therefore indirect).</summary>
    SequenceSequence,
}

/// <summary>
/// How the edge reaches its target. <see cref="Direct"/> = the edge names the sprite itself (asset-layer
/// placement, a GML sprite slot). <see cref="Indirect"/> = the sprite is only a default/container answer that
/// runtime code may override; the object's sprite slot is the current case.
/// </summary>
internal enum ResourceReferenceDirectness
{
    Direct,
    Indirect,
}

/// <summary>
/// How much a reference edge can be trusted. <see cref="Confirmed"/> = a model field or a recognised GML
/// sprite slot; <see cref="NameOnly"/> = the identifier only shares the name, context unknown.
/// </summary>
internal enum ResourceReferenceConfidence
{
    Confirmed,
    NameOnly,
}

/// <summary>Whether the edge's family was fully scanned when this graph was built.</summary>
internal enum ResourceScanStatus
{
    Scanned,
    Partial,
    NotScanned,
}

/// <summary>
/// One directed reference edge, in the vocabulary task 62 asks for: source identity, target identity,
/// reference kind, the asset kind the source came from, a location when one exists, confidence, scanner
/// name and scan status.
///
/// An edge is a fact recorded by one scanner; the graph never invents edges from names it did not scan.
/// In particular an empty outgoing set for a resource is "nothing found in the scanned range", never
/// "unused" (see <see cref="ResourceReferenceGraph.CoverageNote"/>).
/// </summary>
internal sealed record ResourceReference(
    ResourceIdentity Source,
    ResourceIdentity Target,
    ResourceReferenceKind Kind,
    string SourceAssetKind,
    string? Location,
    ResourceReferenceConfidence Confidence,
    string Scanner,
    ResourceScanStatus Status,
    ResourceReferenceDirectness Directness);

/// <summary>
/// Unified resource reference graph (task 62). It converges the existing scans without replacing them:
///
/// * object -> sprite comes from the parsed model (<c>object.Sprite</c>);
/// * room instance -> object comes from the parsed model (instance layers);
/// * room asset-layer sprite/nine-slice -> sprite comes from <see cref="AssetLayerScanner"/> (task 63);
/// * room legacy tile -> sprite and room tileset -> background come from <see cref="RoomTileScanner"/> (task 64);
/// * room background entry -> background and background layer -> sprite come from <see cref="BackgroundScanner"/> (task 65);
/// * sequence keyframe -> sprite/object/sound and nested sequence -> sequence, plus room sequence placements,
///   come from <see cref="SequenceScanner"/> (task 65);
/// * GML -> sprite comes from <see cref="GmlSpriteReferenceIndex"/>, and is included only once that scan
///   has actually run; an un-scanned graph reports the GML family as not scanned instead of empty.
///
/// Caching and lifetime: the graph is an immutable snapshot of one <see cref="UndertaleData"/> plus the GML
/// scan result at build time. <see cref="GameData.References"/> caches it for the loaded data's lifetime;
/// after the GML scan completes, callers invalidate that cache (see <see cref="GameData.InvalidateReferences"/>)
/// so the next read sees the GML edges. Nothing is persisted across sessions and no edge holds a control.
///
/// The existing <see cref="ResourceWorkbenchIndex"/> answers stay untouched: this graph is additive, and tests
/// pin the two to the same model counts so they cannot drift apart silently.
/// </summary>
internal sealed class ResourceReferenceGraph
{
    private readonly Dictionary<ResourceIdentity, List<ResourceReference>> _outgoing = new();
    private readonly Dictionary<ResourceIdentity, List<ResourceReference>> _incoming = new();

    private ResourceReferenceGraph(
        IReadOnlyList<ResourceReference> references,
        bool gmlScanned,
        bool gmlPartial,
        int unresolvedGmlAssets,
        int unresolvedAssetLayerInstances,
        int unresolvedLegacyTiles,
        int unresolvedTileLayers,
        int unreadableTileLayers,
        int unresolvedRoomBackgrounds,
        int unresolvedBackgroundLayers,
        int unresolvedSequenceReferences,
        int unresolvedSequencePlacements)
    {
        References = references;
        GmlScanned = gmlScanned;
        GmlPartial = gmlPartial;
        UnresolvedGmlAssets = unresolvedGmlAssets;
        UnresolvedAssetLayerInstances = unresolvedAssetLayerInstances;
        UnresolvedLegacyTiles = unresolvedLegacyTiles;
        UnresolvedTileLayers = unresolvedTileLayers;
        UnreadableTileLayers = unreadableTileLayers;
        UnresolvedRoomBackgrounds = unresolvedRoomBackgrounds;
        UnresolvedBackgroundLayers = unresolvedBackgroundLayers;
        UnresolvedSequenceReferences = unresolvedSequenceReferences;
        UnresolvedSequencePlacements = unresolvedSequencePlacements;
        foreach (var edge in references)
        {
            if (!_outgoing.TryGetValue(edge.Source, out var outs))
                _outgoing[edge.Source] = outs = new List<ResourceReference>();
            outs.Add(edge);
            if (!_incoming.TryGetValue(edge.Target, out var ins))
                _incoming[edge.Target] = ins = new List<ResourceReference>();
            ins.Add(edge);
        }
    }

    /// <summary>Every edge, grouped by source family then model order (stable for tests and export).</summary>
    public IReadOnlyList<ResourceReference> References { get; }

    /// <summary>True when the GML scan had finished before this snapshot was built.</summary>
    public bool GmlScanned { get; }

    /// <summary>True when the GML scan was capped (not every code asset was read).</summary>
    public bool GmlPartial { get; }

    /// <summary>GML hits whose asset text could not be mapped back to a resource identity (never guessed).</summary>
    public int UnresolvedGmlAssets { get; }

    /// <summary>
    /// Asset-layer sprite/nine-slice instances whose sprite could not be identified (null object with no
    /// usable name, or a dangling name). They produce no edge and are counted instead.
    /// </summary>
    public int UnresolvedAssetLayerInstances { get; }

    /// <summary>Legacy tiles whose sprite/background could not be resolved (no edge, counted not guessed).</summary>
    public int UnresolvedLegacyTiles { get; }

    /// <summary>Native tile layers with no usable tileset background.</summary>
    public int UnresolvedTileLayers { get; }

    /// <summary>Native tile layers that carry a tileset but no cell data object.</summary>
    public int UnreadableTileLayers { get; }

    /// <summary>Legacy room background entries whose background could not be resolved.</summary>
    public int UnresolvedRoomBackgrounds { get; }

    /// <summary>Background layers whose sprite could not be resolved.</summary>
    public int UnresolvedBackgroundLayers { get; }

    /// <summary>Sequence keyframe references whose target could not be resolved.</summary>
    public int UnresolvedSequenceReferences { get; }

    /// <summary>Room sequence placements whose sequence could not be resolved.</summary>
    public int UnresolvedSequencePlacements { get; }

    /// <summary>
    /// Coverage caption for anything that shows reference answers. It states what was scanned and what was
    /// not, and explicitly refuses the "unused" reading of an empty answer.
    /// </summary>
    public const string CoverageNote =
        "Reference coverage: object -> sprite, room instance -> object, room asset-layer sprite / nine-slice " +
        "placements, room legacy tile placement -> sprite or tileset -> background, room background entry -> background, " +
        "background layer -> sprite, sequence keyframes -> sprite / object / sound / nested sequence, and room " +
        "sequence placements come from the parsed model. GML sprite references are included only after the " +
        "static GML scan has run; that scan reads scripts, object events and room creation code, excludes " +
        "comments and string literals, and is static recognition rather than a complete runtime analysis. " +
        "Direct references name the sprite, tileset, background, object or sound itself; an object's sprite " +
        "slot and sequence -> sequence nesting are indirect because runtime code or composition can override " +
        "them. Not scanned: texture page contents, per-pixel tile decoding, particle systems and text items, " +
        "and code that failed to decompile. An empty answer means nothing was found in the scanned range — it " +
        "does not mean the resource is unused.";

    /// <summary>Edges whose source is this identity (model scan order inside each scanner).</summary>
    public IReadOnlyList<ResourceReference> Outgoing(ResourceIdentity? source) =>
        source != null && _outgoing.TryGetValue(source, out var list) ? list : Array.Empty<ResourceReference>();

    /// <summary>Edges whose target is this identity (model scan order inside each scanner).</summary>
    public IReadOnlyList<ResourceReference> Incoming(ResourceIdentity? target) =>
        target != null && _incoming.TryGetValue(target, out var list) ? list : Array.Empty<ResourceReference>();

    /// <summary>Whether this family's edges were scanned in this snapshot. GML families are Script and Room/Object events.</summary>
    public bool IsScanned(ResourceFamily family) => family switch
    {
        ResourceFamily.Room => true,
        ResourceFamily.Object => true,
        ResourceFamily.Sprite => true,
        ResourceFamily.Background => true,
        ResourceFamily.Sequence => true,
        ResourceFamily.Sound => true,
        ResourceFamily.Script => GmlScanned && !GmlPartial,
        ResourceFamily.Code => GmlScanned && !GmlPartial,
        _ => false,
    };

    /// <summary>Reference kinds present in this snapshot (used to keep the caption honest).</summary>
    public ResourceReferenceKind[] Kinds() => References.Select(r => r.Kind).Distinct().OrderBy(k => (int)k).ToArray();

    /// <summary>
    /// Builds one snapshot. <paramref name="includeGml"/> exists for tests and for callers that want the
    /// model edges before paying for a GML scan; production uses the default and relies on
    /// <see cref="GmlSpriteReferenceIndex.Scanned"/> to decide whether GML edges exist.
    /// </summary>
    public static ResourceReferenceGraph Build(GameData game, ResourceCatalogIndex? catalog = null, bool includeGml = true)
    {
        ArgumentNullException.ThrowIfNull(game);
        var data = game.Data;
        catalog ??= new ResourceCatalogIndex(data);
        string layerSource = catalog.Source;
        var references = new List<ResourceReference>();

        if (data.GameObjects != null)
        {
            foreach (var obj in data.GameObjects)
            {
                if (obj?.Sprite == null) continue;
                string objName = GameData.Name(obj.Name);
                string sprName = GameData.Name(obj.Sprite.Name);
                if (objName.Length == 0 || sprName.Length == 0) continue;
                references.Add(new ResourceReference(
                    new ResourceIdentity(ResourceFamily.Object, layerSource, objName),
                    new ResourceIdentity(ResourceFamily.Sprite, layerSource, sprName),
                    ResourceReferenceKind.ObjectSprite,
                    "object",
                    "spriteIndex",
                    ResourceReferenceConfidence.Confirmed,
                    "model:object.spriteIndex",
                    ResourceScanStatus.Scanned,
                    ResourceReferenceDirectness.Indirect));
            }
        }

        if (data.Rooms != null)
        {
            foreach (var room in data.Rooms)
            {
                if (room?.Layers == null) continue;
                string roomName = GameData.Name(room.Name);
                for (int l = 0; l < room.Layers.Count; l++)
                {
                    var instances = room.Layers[l]?.InstancesData?.Instances;
                    if (instances == null) continue;
                    for (int i = 0; i < instances.Count; i++)
                    {
                        var placed = instances[i]?.ObjectDefinition;
                        if (placed == null) continue;
                        string objName = GameData.Name(placed.Name);
                        if (objName.Length == 0) continue;
                        references.Add(new ResourceReference(
                            new ResourceIdentity(ResourceFamily.Room, layerSource, roomName),
                            new ResourceIdentity(ResourceFamily.Object, layerSource, objName),
                            ResourceReferenceKind.RoomInstance,
                            "room layer",
                            "layer " + l + " instance " + i,
                            ResourceReferenceConfidence.Confirmed,
                            "model:room.instance",
                            ResourceScanStatus.Scanned,
                            ResourceReferenceDirectness.Direct));
                    }
                }
            }
        }

        // Task 63: room asset layers (sprite instances and nine-slice instances) place sprites directly.
        var assetScan = AssetLayerScanner.Scan(data);
        int unresolvedAssetLayerInstances = assetScan.Unresolved;
        foreach (var hit in assetScan.References)
        {
            if (hit.RoomName.Length == 0 || hit.SpriteName.Length == 0)
            {
                unresolvedAssetLayerInstances++;
                continue;
            }
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Room, layerSource, hit.RoomName),
                new ResourceIdentity(ResourceFamily.Sprite, layerSource, hit.SpriteName),
                ResourceReferenceKind.RoomAssetSprite,
                hit.NineSlice ? "room nine-slice" : "room asset layer",
                "layer " + hit.LayerIndex + (hit.NineSlice ? " nine-slice " : " sprite ") + hit.AssetIndex,
                ResourceReferenceConfidence.Confirmed,
                hit.NineSlice ? "model:room.nineSlice" : "model:room.assetSprite",
                ResourceScanStatus.Scanned,
                ResourceReferenceDirectness.Direct));
        }

        // Task 64: room tiles name image resources either per legacy tile (sprite mode) or per native layer
        // (one tileset background). Geometry stays out of the identity: the location is a layer/tile slot, not
        // an invented room coordinate.
        var tileScan = RoomTileScanner.Scan(data);
        foreach (var hit in tileScan.SpriteUses)
        {
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Room, layerSource, hit.RoomName),
                new ResourceIdentity(ResourceFamily.Sprite, layerSource, hit.SpriteName),
                ResourceReferenceKind.RoomLegacyTile,
                "room legacy tile",
                "layer " + hit.LayerIndex + " legacy tile " + hit.TileIndex,
                ResourceReferenceConfidence.Confirmed,
                "model:room.legacyTile",
                ResourceScanStatus.Scanned,
                ResourceReferenceDirectness.Direct));
        }
        foreach (var hit in tileScan.TilesetUses)
        {
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Room, layerSource, hit.RoomName),
                new ResourceIdentity(ResourceFamily.Background, layerSource, hit.BackgroundName),
                ResourceReferenceKind.RoomTileset,
                hit.NativeLayer ? "room tile layer" : "room legacy tile",
                hit.NativeLayer
                    ? "layer " + hit.LayerIndex + " tileset"
                    : "layer " + hit.LayerIndex + " legacy tile " + hit.TileIndex,
                ResourceReferenceConfidence.Confirmed,
                "model:room.tileset",
                ResourceScanStatus.Scanned,
                ResourceReferenceDirectness.Direct));
        }

        // Task 65: legacy background entries name a Background resource, while background layers name a Sprite.
        // The two families stay apart; a dangling/unnamed pointer is counted by the scanner and produces no edge.
        var backgroundScan = BackgroundScanner.Scan(data);
        foreach (var hit in backgroundScan.RoomBackgrounds)
        {
            if (hit.RoomName.Length == 0 || hit.BackgroundName.Length == 0) continue;
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Room, layerSource, hit.RoomName),
                new ResourceIdentity(ResourceFamily.Background, layerSource, hit.BackgroundName),
                ResourceReferenceKind.RoomBackground,
                "room background",
                "background " + hit.Index,
                ResourceReferenceConfidence.Confirmed,
                "model:room.background",
                ResourceScanStatus.Scanned,
                ResourceReferenceDirectness.Direct));
        }
        foreach (var hit in backgroundScan.BackgroundLayers)
        {
            if (hit.RoomName.Length == 0 || hit.SpriteName.Length == 0) continue;
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Room, layerSource, hit.RoomName),
                new ResourceIdentity(ResourceFamily.Sprite, layerSource, hit.SpriteName),
                ResourceReferenceKind.RoomBackgroundSprite,
                "room background layer",
                "layer " + hit.LayerIndex + " background sprite",
                ResourceReferenceConfidence.Confirmed,
                "model:room.backgroundLayer",
                ResourceScanStatus.Scanned,
                ResourceReferenceDirectness.Direct));
        }

        // Task 65: sequence keyframes and placements. Nested sequences are composition (indirect); the
        // scanner already followed them once and reported cycles instead of recursing forever.
        var sequenceScan = SequenceScanner.Scan(data);
        foreach (var hit in sequenceScan.Placements)
        {
            if (hit.RoomName.Length == 0 || hit.SequenceName.Length == 0) continue;
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Room, layerSource, hit.RoomName),
                new ResourceIdentity(ResourceFamily.Sequence, layerSource, hit.SequenceName),
                ResourceReferenceKind.RoomSequence,
                hit.AssetLayer ? "room asset-layer sequence" : "room sequence",
                hit.AssetLayer
                    ? "layer " + hit.LayerIndex + " sequence " + hit.PlacementIndex
                    : "sequence " + hit.PlacementIndex,
                ResourceReferenceConfidence.Confirmed,
                hit.AssetLayer ? "model:room.assetSequence" : "model:room.sequence",
                ResourceScanStatus.Scanned,
                ResourceReferenceDirectness.Direct));
        }
        foreach (var hit in sequenceScan.References)
        {
            if (hit.SequenceName.Length == 0 || hit.TargetName.Length == 0) continue;
            references.Add(new ResourceReference(
                new ResourceIdentity(ResourceFamily.Sequence, layerSource, hit.SequenceName),
                new ResourceIdentity(SequenceTargetFamily(hit.Kind), layerSource, hit.TargetName),
                SequenceReferenceKindOf(hit.Kind),
                "sequence",
                hit.TrackPath + " keyframe " + hit.KeyframeIndex + " channel " + hit.ChannelIndex,
                ResourceReferenceConfidence.Confirmed,
                "model:sequence." + SequenceScannerSuffix(hit.Kind),
                ResourceScanStatus.Scanned,
                hit.Nested ? ResourceReferenceDirectness.Indirect : ResourceReferenceDirectness.Direct));
        }

        bool gmlScanned = false;
        bool gmlPartial = false;
        int unresolved = 0;
        if (includeGml)
        {
            var index = game.GmlReferences;
            var report = index.Report;
            if (index.Scanned && report != null)
            {
                gmlScanned = true;
                gmlPartial = report.Capped;
                var status = gmlPartial ? ResourceScanStatus.Partial : ResourceScanStatus.Scanned;
                foreach (var hit in report.References)
                {
                    var source = ResolveGmlSource(hit.Kind, hit.Source, layerSource);
                    if (source == null) { unresolved++; continue; }
                    references.Add(new ResourceReference(
                        source,
                        new ResourceIdentity(ResourceFamily.Sprite, layerSource, hit.SpriteName),
                        ResourceReferenceKind.GmlSprite,
                        AssetKindLabel(hit.Kind),
                        hit.Line > 0 ? "line " + hit.Line : null,
                        ResourceReferenceConfidence.Confirmed,
                        "gml:" + RuleKey(hit.Rule),
                        status,
                        ResourceReferenceDirectness.Direct));
                }
                foreach (var hit in report.NameOnlySamples)
                {
                    var source = ResolveGmlSource(hit.Kind, hit.Source, layerSource);
                    if (source == null) { unresolved++; continue; }
                    references.Add(new ResourceReference(
                        source,
                        new ResourceIdentity(ResourceFamily.Sprite, layerSource, hit.SpriteName),
                        ResourceReferenceKind.GmlSprite,
                        AssetKindLabel(hit.Kind),
                        hit.Line > 0 ? "line " + hit.Line : null,
                        ResourceReferenceConfidence.NameOnly,
                        "gml:name-only",
                        status,
                        ResourceReferenceDirectness.Direct));
                }
            }
        }

        return new ResourceReferenceGraph(references, gmlScanned, gmlPartial, unresolved,
            unresolvedAssetLayerInstances, tileScan.UnresolvedLegacyTiles, tileScan.UnresolvedNativeLayers,
            tileScan.UnreadableNativeLayers, backgroundScan.UnresolvedRoomBackgrounds,
            backgroundScan.UnresolvedBackgroundLayers, sequenceScan.Unresolved,
            sequenceScan.UnresolvedPlacements);
    }

    /// <summary>Maps a sequence target kind to its family; the switch is exhaustive by construction.</summary>
    private static ResourceFamily SequenceTargetFamily(SequenceReferenceKind kind) => kind switch
    {
        SequenceReferenceKind.Sprite => ResourceFamily.Sprite,
        SequenceReferenceKind.Object => ResourceFamily.Object,
        SequenceReferenceKind.Sound => ResourceFamily.Sound,
        _ => ResourceFamily.Sequence,
    };

    /// <summary>Graph kind for a sequence keyframe reference.</summary>
    private static ResourceReferenceKind SequenceReferenceKindOf(SequenceReferenceKind kind) => kind switch
    {
        SequenceReferenceKind.Sprite => ResourceReferenceKind.SequenceSprite,
        SequenceReferenceKind.Object => ResourceReferenceKind.SequenceObject,
        SequenceReferenceKind.Sound => ResourceReferenceKind.SequenceSound,
        _ => ResourceReferenceKind.SequenceSequence,
    };

    /// <summary>Scanner suffix, kept readable in the graph's scanner column.</summary>
    private static string SequenceScannerSuffix(SequenceReferenceKind kind) => kind switch
    {
        SequenceReferenceKind.Sprite => "graphic",
        SequenceReferenceKind.Object => "instance",
        SequenceReferenceKind.Sound => "audio",
        _ => "nested",
    };

    /// <summary>Maps a GML asset caption back to an identity; unknown captions are counted, never guessed.</summary>
    private static ResourceIdentity? ResolveGmlSource(GmlAssetKind kind, string source, string layerSource)
    {
        const string scriptPrefix = "script ";
        const string objectPrefix = "object ";
        const string roomPrefix = "room ";
        const string creationSuffix = " creation code";
        switch (kind)
        {
            case GmlAssetKind.Script:
                if (source.StartsWith(scriptPrefix, StringComparison.Ordinal))
                    return new ResourceIdentity(ResourceFamily.Script, layerSource, source.Substring(scriptPrefix.Length));
                return null;
            case GmlAssetKind.ObjectEvent:
                if (!source.StartsWith(objectPrefix, StringComparison.Ordinal)) return null;
                string rest = source.Substring(objectPrefix.Length);
                int dot = rest.IndexOf('.');
                string objectName = dot > 0 ? rest.Substring(0, dot) : rest;
                return objectName.Length == 0 ? null : new ResourceIdentity(ResourceFamily.Object, layerSource, objectName);
            case GmlAssetKind.RoomCreation:
                if (!source.StartsWith(roomPrefix, StringComparison.Ordinal)) return null;
                if (!source.EndsWith(creationSuffix, StringComparison.Ordinal)) return null;
                string roomName = source.Substring(roomPrefix.Length, source.Length - roomPrefix.Length - creationSuffix.Length);
                return roomName.Length == 0 ? null : new ResourceIdentity(ResourceFamily.Room, layerSource, roomName);
            default:
                return null;
        }
    }

    private static string AssetKindLabel(GmlAssetKind kind) => kind switch
    {
        GmlAssetKind.Script => "script",
        GmlAssetKind.ObjectEvent => "object event",
        GmlAssetKind.RoomCreation => "room creation code",
        _ => "code",
    };

    private static string RuleKey(GmlReferenceRule rule) => rule switch
    {
        GmlReferenceRule.SpriteIndexAssignment => "sprite_index",
        GmlReferenceRule.MaskIndexAssignment => "mask_index",
        GmlReferenceRule.DrawSpriteFirstArgument => "draw_sprite",
        GmlReferenceRule.SpriteFunctionFirstArgument => "sprite_*",
        _ => "name-only",
    };
}
