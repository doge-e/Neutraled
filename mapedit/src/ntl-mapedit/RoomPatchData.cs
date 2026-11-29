namespace NtlMapEdit;

/// <summary>
/// Data model for room diffs — field names/types map one-to-one to Neutraled builder's ModRoomPatch
/// (builder/Mods.cs:100-216); the generated mod.json is applied by the deployer.
///
/// Semantics: carries only the "difference from the vanilla baseline". A null room-header field means unchanged; instances are located by InstanceId;
/// native tiles are written cell by cell (0 = erase); legacy (LegacyTiles) tiles have no grid index, so a whole layer can only be replaced at once;
/// layers can be added and removed (an added layer may carry initial instances/tiles/legacy tiles); a room can be renamed (applied last; a duplicate name is rejected);
/// new rooms go through the rooms section and may carry initial layer content (instances / native tiles / legacy tiles).
/// </summary>
public sealed class RoomPatch
{
    /// <summary>Target room name (a room that already exists in the vanilla data; when renaming, this is the <b>old name</b>).</summary>
    public string Name { get; set; } = "";

    // ---- Room header fields (null = unchanged) ----
    public uint? Width { get; set; }
    public uint? Height { get; set; }
    public uint? Speed { get; set; }
    public bool? Persistent { get; set; }
    public int? Flags { get; set; }
    public long? BackgroundColor { get; set; }
    public bool? DrawBackgroundColor { get; set; }

    public List<RoomInstancePatch> InstancesAdd { get; set; } = new();
    public List<RoomInstancePatch> InstancesModify { get; set; } = new();
    public List<RoomInstanceRef> InstancesRemove { get; set; } = new();
    public List<RoomTileSet> TilesSet { get; set; } = new();

    /// <summary>Room rename (old name = <see cref="Name"/>, new name = this). Applied last; a duplicate name is rejected.</summary>
    public string? Rename { get; set; }

    /// <summary>Layers to add (may carry initial content: instances / native tiles / legacy tiles); if a layer of the same name exists it is reused with a warning.</summary>
    public List<RoomLayer> LayersAdd { get; set; } = new();

    /// <summary>Layers to remove (by name; the layer's instances/legacy tiles are removed with it; the last layer is not removed).</summary>
    public List<string> LayersRemove { get; set; } = new();

    /// <summary>Whole-layer replacement of legacy (LegacyTiles) tiles: clear the layer first, then rebuild from the list.</summary>
    public List<RoomLegacyTiles> LegacyTilesSet { get; set; } = new();

    /// <summary>
    /// Removes this room from the room order (GeneralInfo.RoomOrder): the room resource and its number are kept,
    /// static room_goto(number) still enters it, but door chains using room_goto_next/previous skip it.
    /// Physically deleting a vanilla room is not viable (the room number is the ROOM table index; deleting a middle room shifts every later number by -1,
    /// and room constants in the vanilla bytecode are bare ints that are never rewritten) — so "delete room" is always expressed as this field in the product.
    /// </summary>
    public bool? RemoveFromOrder { get; set; }

    public bool IsEmpty => Width == null && Height == null && Speed == null && Persistent == null
        && Flags == null && BackgroundColor == null && DrawBackgroundColor == null
        && InstancesAdd.Count == 0 && InstancesModify.Count == 0 && InstancesRemove.Count == 0
        && TilesSet.Count == 0 && string.IsNullOrWhiteSpace(Rename)
        && LayersAdd.Count == 0 && LayersRemove.Count == 0 && LegacyTilesSet.Count == 0
        && RemoveFromOrder != true;
}

/// <summary>Set of room instance fields: add writes all fields, modify writes only the changed ones.</summary>
public sealed class RoomInstancePatch
{
    public uint InstanceId { get; set; }
    /// <summary>Object name (required for add; modify may switch the object).</summary>
    public string? Object { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    /// <summary>Name of the instance layer it lives on (defaults to the first layer).</summary>
    public string? Layer { get; set; }
    public float? ScaleX { get; set; }
    public float? ScaleY { get; set; }
    public float? Rotation { get; set; }
    public uint? Color { get; set; }
    public int? ImageIndex { get; set; }
    public float? ImageSpeed { get; set; }
    public bool? Nonexistent { get; set; }
}

/// <summary>References an existing instance by InstanceId.</summary>
public sealed class RoomInstanceRef
{
    public uint InstanceId { get; set; }
}

/// <summary>A group of tile writes (on the same layer).</summary>
public sealed class RoomTileSet
{
    public string? Layer { get; set; }
    public List<RoomTileCell> Cells { get; set; } = new();
}

/// <summary>One tile cell: the low 28 bits of Value are the tileId, the high 4 bits are flags (same as the UTMT room editor; 0 = empty).</summary>
public sealed class RoomTileCell
{
    public int X { get; set; }
    public int Y { get; set; }
    public uint Value { get; set; }
}

/// <summary>One layer spec (shared by added layers / a new room's initial layers; corresponds to builder's ModRoomLayer).
/// type = instances (instance layer) / tiles (native tile layer) / assets (legacy tile layer); the content uses the field matching type.</summary>
public sealed class RoomLayer
{
    public string Name { get; set; } = "";
    /// <summary>instances / tiles / assets。</summary>
    public string Type { get; set; } = "instances";
    public int Depth { get; set; }
    public bool? Visible { get; set; }
    /// <summary>Tileset used by tiles layers (a background resource name); defaults to automatically picking a usable one.</summary>
    public string? Tileset { get; set; }
    /// <summary>Initial instances of an instances layer.</summary>
    public List<RoomInstancePatch> Instances { get; set; } = new();
    /// <summary>Initial native tile cells of a tiles layer (0 = empty).</summary>
    public List<RoomTileCell> Tiles { get; set; } = new();
    /// <summary>Initial legacy tiles of an assets layer.</summary>
    public List<RoomTileDef> LegacyTiles { get; set; } = new();
}

/// <summary>Portable fields of a legacy tile (UndertaleRoom.Tile): image source and geometry, with no object references.
/// Sprite / Background, one of the two; InstanceId is kept so diffs/back-fills can align (the deployer reassigns it on conflict).</summary>
public sealed class RoomTileDef
{
    public int? InstanceId { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public string? Sprite { get; set; }
    public string? Background { get; set; }
    public int SourceX { get; set; }
    public int SourceY { get; set; }
    public uint Width { get; set; } = 16;
    public uint Height { get; set; } = 16;
    public float? ScaleX { get; set; }
    public float? ScaleY { get; set; }
    public uint? Color { get; set; }
}

/// <summary>Whole-layer legacy tile replacement (legacy tiles have no grid index, so a layer can only be rebuilt as a whole).</summary>
public sealed class RoomLegacyTiles
{
    public string? Layer { get; set; }
    public List<RoomTileDef> Tiles { get; set; } = new();
}

/// <summary>New room (written to the rooms section of mod.json; header fields + initial layers/instances/tiles).</summary>
public sealed class NewRoomDef
{
    public string Name { get; set; } = "";
    public uint Width { get; set; } = 640;
    public uint Height { get; set; } = 480;
    public uint Speed { get; set; } = 30;
    public bool Persistent { get; set; }
    public int Flags { get; set; }
    public long BackgroundColor { get; set; }
    public bool DrawBackgroundColor { get; set; } = true;
    /// <summary>Initial layers of the new room (with instances / native tiles / legacy tiles); empty = keep the template room's layer structure.</summary>
    public List<RoomLayer> Layers { get; set; } = new();
}
