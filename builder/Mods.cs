using System.Text.Json;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Whole-script override (the mod supplies the complete new script body).</summary>
public sealed class ModPatch
{
    public string Target { get; set; } = "";
    public string File { get; set; } = "";
}

/// <summary>Local text replacement (substring replacement in the decompiled code, then recompile).</summary>
public sealed class ModFindReplace
{
    public string Target { get; set; } = "";
    public string Find { get; set; } = "";
    public string Replace { get; set; } = "";
}

/// <summary>A game object event that the mod creates or attaches.</summary>
public sealed class ModObjectEvent
{
    /// <summary>Event type name (Create/Destroy/Alarm/Step/BeginStep/EndStep/Draw/DrawGUI/Other/Collision/Keyboard/Mouse/KeyPress/...).</summary>
    public string Type { get; set; } = "";
    /// <summary>Event subtype (raw GM numbers: Begin Step=1, End Step=2, Draw GUI=64, Pre-Draw=76, etc.).</summary>
    public int Subtype { get; set; }
    /// <summary>GML source file (relative to the chapter directory).</summary>
    public string File { get; set; } = "";
}

/// <summary>Game object newly added by the mod (events included).
/// ★ Why it is needed: mods whose entry point is a new object (e.g. DOJO) cannot be expressed by "script overrides" alone --
///   their logic hangs off an object that does not exist in vanilla at all; in a full deployment it is a new entry in data.win,
///   while when split into a diff layer it is neither a patch (no baseline to override) nor a script (not a function).</summary>
public sealed class ModObject
{
    public string Name { get; set; } = "";
    /// <summary>Sprite name (resolved by name; a loud warning if not found; left unchanged by default).</summary>
    public string? Sprite { get; set; }
    /// <summary>Parent object name.</summary>
    public string? Parent { get; set; }
    /// <summary>Mask sprite name.</summary>
    public string? Mask { get; set; }
    public bool Visible { get; set; } = true;
    public bool Solid { get; set; }
    public bool Persistent { get; set; }
    /// <summary>Depth (default 0).</summary>
    public int? Depth { get; set; }
    public List<ModObjectEvent> Events { get; set; } = new();
}

/// <summary>Override of one vanilla code entry: replaces the whole same-named entry in data.Code with the GML source given here.
/// ★ Why not express it through the objects section: that section means "create object / attach event", so for an existing object it would have to declare
///   sprite/parent/depth/visible as well, which easily damages vanilla objects; and it locates entries by object name, so it cannot touch
///   entries that are not object events, such as room creation code (gml_RoomCC_*) or scripts (gml_Script_*).
///   Here we locate purely by code-entry name, and on a hit recompile and replace the whole thing -- the smallest possible footprint.</summary>
public sealed class ModCodeOverride
{
    /// <summary>Code entry name (data.Code's Name, e.g. gml_Object_obj_x_Other_10 / gml_Script_foo).</summary>
    public string Name { get; set; } = "";
    /// <summary>GML source file (relative to the chapter directory).</summary>
    public string File { get; set; } = "";
}

/// <summary>Views of a room newly created by the mod (only **enabled** views are carried; disabled views follow engine defaults).</summary>
public sealed class ModRoomView
{
    public int Index { get; set; }
    public int PortX { get; set; }
    public int PortY { get; set; }
    public int PortWidth { get; set; } = 640;
    public int PortHeight { get; set; } = 480;
    public int ViewX { get; set; }
    public int ViewY { get; set; }
    public int ViewWidth { get; set; } = 640;
    public int ViewHeight { get; set; } = 480;
    public int SpeedX { get; set; } = -1;
    public int SpeedY { get; set; } = -1;
    public uint BorderX { get; set; }
    public uint BorderY { get; set; }
    /// <summary>Object name to follow (nullable).</summary>
    public string? Object { get; set; }
}

/// <summary>Room newly added by the mod (basic properties + enabled views + initial layers/instances/tiles).
/// ★ Why it is needed: rooms do **not appear at all** in an instruction-level diff (they are ROOM-section resources, not code entries),
///   yet dojo enters its own new room via room_goto(147) -- with "objects + events" only, the room table has no 148th room and the
///   entry point breaks outright on a real machine. It used to express **empty rooms** only (room_dojo drew everything itself through obj_dojo);
///   now <see cref="Layers"/> can carry initial content (exported by the map editor via "add room + place instances/draw tiles"),
///   and the deployer lays it in by layer spec after creating the room (see RoomPatches.FillRoom).</summary>
public sealed class ModRoom
{
    public string Name { get; set; } = "";
    public uint Width { get; set; } = 640;
    public uint Height { get; set; } = 480;
    public uint Speed { get; set; } = 30;
    public bool Persistent { get; set; }
    /// <summary>Values of RoomEntryFlags (EnableViews/ShowColor/IsGMS2/IsGMS2_3...).</summary>
    public int Flags { get; set; }
    public long BackgroundColor { get; set; }
    public bool DrawBackgroundColor { get; set; } = true;
    public List<ModRoomView> Views { get; set; } = new();
    /// <summary>Initial layers of the new room (with instances / native tiles / legacy tiles); empty = a purely empty room.</summary>
    public List<ModRoomLayer> Layers { get; set; } = new();
}

/// <summary>Diff patch that the mod applies to an **existing room** (generated by the map editor when saving in "edit vanilla data directly" mode).
/// ★ Why it is needed: rooms/instances/tiles are ROOM-section resources; the patch (whole-script override), gml/ (function scripts) and
///   objects (object events) sections cannot express them; editing the produced data.win directly would break the "mods are increments only" semantics,
///   so changes against the vanilla baseline become a deployable patch that the deployer injects into every target artifact.
///   It carries **diffs only**, never whole-room copies: changing one coordinate writes one field of one instance.</summary>
public sealed class ModRoomPatch
{
    /// <summary>Target room name (a room that already exists in vanilla data).</summary>
    public string Name { get; set; } = "";

    // ---- Room header fields (null = leave unchanged) ----
    public uint? Width { get; set; }
    public uint? Height { get; set; }
    public uint? Speed { get; set; }
    public bool? Persistent { get; set; }
    public int? Flags { get; set; }
    public long? BackgroundColor { get; set; }
    public bool? DrawBackgroundColor { get; set; }

    /// <summary>Added instance (the deployer allocates one when InstanceId is missing or conflicting).</summary>
    public List<ModRoomInstance> InstancesAdd { get; set; } = new();
    /// <summary>Modify an existing instance: only non-null fields are written; located by InstanceId.</summary>
    public List<ModRoomInstance> InstancesModify { get; set; } = new();
    /// <summary>Delete an existing instance: by InstanceId.</summary>
    public List<ModRoomInstanceRef> InstancesRemove { get; set; } = new();
    /// <summary>Per-cell writes of native tiles (0 = erase); located by layer name, defaults to the first native tile layer.</summary>
    public List<ModRoomTileSet> TilesSet { get; set; } = new();

    /// <summary>Room rename (old name = <see cref="Name"/>, new name = this). Applied last; duplicate names are rejected.</summary>
    public string? Rename { get; set; }
    /// <summary>Remove this room from the room order (GeneralInfo.RoomOrder): the room resource and its index are kept,
    /// so a static room_goto(index) still enters it, but room_goto_next/previous door chains skip it.
    /// Physically deleting vanilla rooms is not viable (room index = ROOM table index; deleting a middle room shifts every following index by -1,
    /// and the room constants in vanilla bytecode are bare ints that never get rewritten) -- so "delete room" is always expressed by this field in the product.</summary>
    public bool? RemoveFromOrder { get; set; }
    /// <summary>Add a layer (optionally with initial content: instances / native tiles / legacy tiles); skipped with a warning if the name already exists.</summary>
    public List<ModRoomLayer> LayersAdd { get; set; } = new();
    /// <summary>Delete a layer (by name; its instances/legacy tiles are deleted with it; the last remaining layer is never deleted).</summary>
    public List<string> LayersRemove { get; set; } = new();
    /// <summary>Replace a whole legacy (LegacyTiles) layer: clear the layer then rebuild it from the list (legacy tiles have no per-cell grid to diff).</summary>
    public List<ModRoomLegacyTiles> LegacyTilesSet { get; set; } = new();
}

/// <summary>Field set of a room instance: use Object/X/Y etc. when adding, only the changed fields when modifying.</summary>
public sealed class ModRoomInstance
{
    public uint InstanceId { get; set; }
    /// <summary>Object name (required for add; may switch the object on modify).</summary>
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

/// <summary>Reference an existing instance by InstanceId.</summary>
public sealed class ModRoomInstanceRef
{
    public uint InstanceId { get; set; }
}

/// <summary>A group of tile writes (same layer).</summary>
public sealed class ModRoomTileSet
{
    public string? Layer { get; set; }
    public List<ModRoomTileCell> Cells { get; set; } = new();
}

/// <summary>One tile cell: low 28 bits of Value = tileId, high 4 bits = flags (same as the UTMT room editor; 0 = empty).</summary>
public sealed class ModRoomTileCell
{
    public int X { get; set; }
    public int Y { get; set; }
    public uint Value { get; set; }
}

/// <summary>A layer spec: the shared representation for added layers and for the initial layers of a new room (with optional initial content).
/// type = instances / tiles / assets; content is taken from the field matching type.</summary>
public sealed class ModRoomLayer
{
    public string Name { get; set; } = "";
    /// <summary>instances (instance layer) / tiles (native tile layer) / assets (legacy tile layer).</summary>
    public string Type { get; set; } = "instances";
    public int Depth { get; set; }
    public bool? Visible { get; set; }
    /// <summary>tileset used by a tiles layer (the background resource name); by default one that has a Texture and GMS2TileWidth/Height is picked.</summary>
    public string? Tileset { get; set; }
    /// <summary>Initial instances of an instances layer.</summary>
    public List<ModRoomInstance> Instances { get; set; } = new();
    /// <summary>Initial native tile cells of a tiles layer (0 = empty).</summary>
    public List<ModRoomTileCell> Tiles { get; set; } = new();
    /// <summary>Initial legacy tiles of an assets layer.</summary>
    public List<ModRoomTileDef> LegacyTiles { get; set; } = new();
}

/// <summary>Portable fields of a legacy tile (UndertaleRoom.Tile): image source and geometry, no object references.
/// Sprite / Background is either-or (GMS2 rooms generally use sprite tiles; the old format uses background).</summary>
public sealed class ModRoomTileDef
{
    /// <summary>Original tile ID (kept for diff/round-trip alignment; the deployer allocates another one on conflict or when 0).</summary>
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

/// <summary>Whole-layer legacy tile replacement (legacy tiles have no grid index, so the layer can only be rebuilt as a whole).</summary>
public sealed class ModRoomLegacyTiles
{
    public string? Layer { get; set; }
    public List<ModRoomTileDef> Tiles { get; set; } = new();
}

/// <summary>The references section of mod.json.</summary>
public sealed class ModReferences
{
    public string? Source { get; set; }
    public string? Assets { get; set; }
    public List<string> Codes { get; set; } = new();
    public List<string> Override { get; set; } = new();
}

/// <summary>Externally launched chapter: this mod ships its own runtime (the Kristal engine); Neutraled does not load its data.win but
/// **exits DELTARUNE and launches that program** when the chapter is selected in the chapter selector.
/// This way plugins, save data and completion tracking are all native Kristal behaviour and the engine needs no porting.</summary>
public sealed class ModExternal
{
    /// <summary>Executable to launch (usually love.exe).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("exe")] public string Exe { get; set; } = "";
    /// <summary>Command-line arguments (usually the Kristal engine directory).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("args")] public string Args { get; set; } = "";
    /// <summary>Working directory.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("cwd")] public string Cwd { get; set; } = "";
    /// <summary>Copy of the original project kept inside the mod (relative to the mod directory, e.g. "kristal") -- installed into the engine's mods/ on deploy.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("project")] public string Project { get; set; } = "";
    /// <summary>The mods directory of the target engine (absolute path).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("engine_mods")] public string EngineMods { get; set; } = "";
    /// <summary>Directory name used after being installed into the engine.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("mod_name")] public string ModName { get; set; } = "";
}

/// <summary>"Adaptation level" self-reported by the mod author -- the more fully it is declared, the faster the path Neutraled can take.
/// All optional; **by default everything goes through the most conservative (full) path**. If any declaration does not match the mod's actual content,
/// Neutraled ignores that declaration and warns loudly (better slow than wrong).</summary>
public sealed class ModAdapt
{
    /// <summary>"fast" = equivalent to declaring all the items below true (the author takes the risk); the default is "safe".</summary>
    [System.Text.Json.Serialization.JsonPropertyName("level")] public string? Level { get; set; }
    /// <summary>Known chapter numbers (1-5 / 0=root) -> skip the per-chapter probe on import.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("chapter")] public int? Chapter { get; set; }
    /// <summary>Only resources/override files, no code patch at all -> skip the code patch scan for this mod.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("assets_only")] public bool AssetsOnly { get; set; }
    /// <summary>Declares no function hooks -> does not take part in hook collection.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("no_hooks")] public bool NoHooks { get; set; }
    /// <summary>Does not rely on "console input suppression" -> when **all** enabled mods declare this, input redirection can be skipped entirely (the most expensive step of a deploy).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("no_console_input")] public bool NoConsoleInput { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("notes")] public string? Notes { get; set; }

    public bool IsFastLevel => string.Equals(Level, "fast", StringComparison.OrdinalIgnoreCase);

    /// <summary>Expand level=fast into the individual booleans.</summary>
    public void Normalize()
    {
        if (!IsFastLevel) return;
        AssetsOnly = NoHooks = NoConsoleInput = true;
    }

    /// <summary>Human-readable one-line summary (used in deploy/conflict reports).</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Chapter.HasValue) parts.Add(L("章节") + Chapter.Value);
        if (AssetsOnly) parts.Add(L("仅资源"));
        if (NoHooks) parts.Add(L("无hook"));
        if (NoConsoleInput) parts.Add(L("不依赖控制台输入屏蔽"));
        return parts.Count == 0 ? L("无声明（走完整通道）") : string.Join(" / ", parts);
    }
}

/// <summary>Content of one mod chapter (from mod.json). Dir points at the chapter directory.</summary>
public sealed class ModEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public bool Enabled { get; set; } = true;
    public string? Chapter { get; set; }
    public string? Main { get; set; }
    public string Dir { get; set; } = "";

    public List<ModPatch> Patches { get; set; } = new();
    public List<ModFindReplace> FindReplace { get; set; } = new();
    public List<string> PatchSkip { get; set; } = new();

    /// <summary>Added objects + events (see ModObject). Layers are generated automatically by --layer-from-base.</summary>
    public List<ModObject> Objects { get; set; } = new();

    /// <summary>Added rooms (see ModRoom). Layers are generated automatically by --layer-from-base; this is what grounds the room_goto of an entry-point mod.</summary>
    public List<ModRoom> Rooms { get; set; } = new();

    /// <summary>Diff patch for existing rooms (see ModRoomPatch); generated when the map editor saves an "edit vanilla data" session.</summary>
    public List<ModRoomPatch> RoomPatches { get; set; } = new();

    /// <summary>Vanilla code entry overrides (see ModCodeOverride): replaced wholesale by code entry name, the object itself is untouched.</summary>
    public List<ModCodeOverride> CodeOverrides { get; set; } = new();

    public string? RefSource { get; set; }
    public string? RefAssets { get; set; }
    public ModReferences? References { get; set; }

    /// <summary>Author-reported adaptation level (optional) -- see ModAdapt.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("ntl_adapt")] public ModAdapt? Adapt { get; set; }

    /// <summary>External launch (Kristal project) -- see ModExternal.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("kristal_external")] public ModExternal? KristalExternal { get; set; }

    /// <summary>Load-order constraint: load after these mods (ids).</summary>
    public List<string> LoadAfter { get; set; } = new();

    /// <summary>Load-order constraint: load before these mods (ids).</summary>
    public List<string> LoadBefore { get; set; } = new();

    /// <summary>Raw chapter declarations (the chapters section of mod.json).
    /// Two forms are supported: the strings "Chapter:4:name" / "~Chapter:4:name",
    /// or the structured { order, name, timeline, slug, mods }.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("chapters")]
    public List<System.Text.Json.Nodes.JsonNode>? ChaptersRaw { get; set; }

    /// <summary>hooks declaration: [{ script, mode(pre/post/override), handler }]</summary>
    [System.Text.Json.Serialization.JsonPropertyName("hooks")]
    public List<System.Text.Json.Nodes.JsonNode>? HooksRaw { get; set; }

    /// <summary>Interfaces this mod provides (for dependents), e.g. { "ns": "mymod", "functions": [...] }.</summary>
    public ModApi? Api { get; set; }

    /// <summary>Other mods it depends on (id list).</summary>
    public List<string> Dependencies { get; set; } = new();
}

/// <summary>Description of the interfaces the mod exposes.</summary>
public sealed class ModApi
{
    /// <summary>Namespace (referenced in code with this prefix, e.g. mymod.doThing(...)).</summary>
    public string Ns { get; set; } = "";

    /// <summary>Exported functions: { name, params, returns, desc }.</summary>
    public List<ModApiFunction> Functions { get; set; } = new();

    /// <summary>Exported constants: { name, value, desc }.</summary>
    public List<ModApiConstant> Constants { get; set; } = new();
}

public sealed class ModApiFunction
{
    /// <summary>Export name (call form &lt;ns&gt;.&lt;name&gt;(...)).</summary>
    public string Name { get; set; } = "";

    /// <summary>Actual script resource name (default &lt;ns&gt;_&lt;name&gt;; a gml file name can also be given directly).</summary>
    public string? Script { get; set; }

    public string Params { get; set; } = "";
    public string Returns { get; set; } = "";
    public string Desc { get; set; } = "";
}

public sealed class ModApiConstant
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Desc { get; set; } = "";
}

/// <summary>
/// mod directory scan. Canonical layout:
///   mods/&lt;mod_name&gt;/&lt;author_name&gt;/&lt;chapterN|root&gt;/mod.json + resources
/// Legacy layouts are also supported: mods/&lt;chapterN&gt;/&lt;mod&gt;/ and mods/&lt;mod&gt;/
/// </summary>
public static class Mods
{
    /// <summary>--no-cache: never read the scan cache (for timing).</summary>
    public static bool NoCache = false;

    /// <summary>Read-only mode: the scan cache is **not written to disk** (used by read-only tools such as TimelineRuntime.RunProbe).
    /// Cache reads/in-memory memoization work as usual, it just no longer writes <mods>/../cache/modscan-*.json.</summary>
    public static bool NoCacheWrite = false;

    private static readonly Dictionary<string, ScanCacheEntry> _scanCache = new();

    
    /// <summary>Directory metadata and package format markers for the legacy scanner.
    /// Both in-memory and disk caches must invalidate if a tree or archive becomes workspace-only.</summary>
    private static string ScanToken(string modsRoot)
    {
        var sb = new System.Text.StringBuilder(4096);
        sb.Append("legacy-only/1;"); // invalidate pre-separation scan results
        try
        {
            var dirs = new List<string> { modsRoot };
            dirs.AddRange(Directory.GetDirectories(modsRoot, "*", SearchOption.AllDirectories));
            dirs.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                try { sb.Append(Path.GetRelativePath(modsRoot, d)).Append('=').Append(Directory.GetLastWriteTimeUtc(d).Ticks).Append(';'); }
                catch { }
            }
            var jsons = Directory.GetFiles(modsRoot, "mod.json", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(modsRoot, NtlmodManifestFormat.FileName, SearchOption.AllDirectories))
                .Concat(Directory.GetFiles(modsRoot, "*.ntlmod", SearchOption.AllDirectories)).ToArray();
            Array.Sort(jsons, StringComparer.OrdinalIgnoreCase);
            foreach (var j in jsons)
            {
                var fi = new FileInfo(j);
                sb.Append(Path.GetRelativePath(modsRoot, j)).Append('=').Append(fi.Length).Append('@').Append(fi.LastWriteTimeUtc.Ticks);
                if (fi.Extension.Equals(".ntlmod", StringComparison.OrdinalIgnoreCase))
                    sb.Append(PackageRouter.HasWorkspaceMarker(j) ? "-workspace" : "-legacy");
                sb.Append(';');
            }
        }
        catch { return ""; } // incomplete fingerprint must never authorize a previous scan
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes)[..24];
    }

    /// <summary>On-disk cache of scan results (key: argument combination; value: fingerprint + result). Rescan when the fingerprint differs.</summary>
    private sealed class ScanCacheEntry
    {
        public string Token { get; set; } = "";
        public List<ModEntry> Mods { get; set; } = new();
    }

    private static string ScanCachePath(string modsRoot, string chapter, bool includeDisabled, bool allChapters)
    {
        var key = modsRoot + "|" + chapter + "|" + includeDisabled + "|" + allChapters;
        var h = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
        var root = Path.Combine(modsRoot, "..", "cache");
        return Path.GetFullPath(Path.Combine(root, "modscan-" + h + ".json"));
    }

    private static List<ModEntry>? ScanCacheLoad(string path, string token)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var e = System.Text.Json.JsonSerializer.Deserialize<ScanCacheEntry>(File.ReadAllText(path), Paths.Json);
            if (e == null || e.Token != token || e.Mods.Count == 0) return null;
            return e.Mods;
        }
        catch { return null; }
    }

    private static void ScanCacheSave(string path, string token, List<ModEntry> mods)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Paths.SafeWrite(path, System.Text.Json.JsonSerializer.Serialize(new ScanCacheEntry { Token = token, Mods = mods }, Paths.Json));
        }
        catch { }
    }

public static List<ModEntry> ScanMods(string modsRoot, string chapter, bool includeDisabled = false, bool allChapters = false)
    {
        // ★ Memoization: ScanMods is called 3~4 times in one deploy (dependency analysis/registry/signing),
        //   and each call walks the whole mods tree and parses every mod.json. Same arguments -> same result, so caching is enough.
        var _ck = modsRoot + "|" + chapter + "|" + includeDisabled + "|" + allChapters;
        var _token = ScanToken(modsRoot);
        if (!NoCache && _token.Length > 0)
            lock (_scanCache)
                if (_scanCache.TryGetValue(_ck, out var hit) && hit.Token == _token)
                    return new List<ModEntry>(hit.Mods);
        var _cachePath = ScanCachePath(modsRoot, chapter, includeDisabled, allChapters);
        var _cached = NoCache || _token.Length == 0 ? null : ScanCacheLoad(_cachePath, _token);
        if (_cached != null)
        {
            lock (_scanCache) { _scanCache[_ck] = new ScanCacheEntry { Token = _token, Mods = new(_cached) }; }
            Paths.Log(L("  [扫描] mods 清单命中磁盘缓存（{0} 个）", _cached.Count));
            return _cached;
        }

        var result = new List<ModEntry>();
        if (!Directory.Exists(modsRoot)) return result;

        var unpackRoot = Path.Combine(Path.GetDirectoryName(modsRoot)!, ".unpacked");
        var candidates = new List<(string dir, string chapter, string modName, string author)>();

        // 0) Packed mods (*.ntlmod, zip content) -> unpack into .unpacked and let the scan see them
        foreach (var f in Directory.GetFiles(modsRoot, "*.ntlmod", SearchOption.AllDirectories))
        {
            if (PackageRouter.HasWorkspaceMarker(f))
            {
                Paths.Log(PackageRouter.ReasonText("workspace_manifest"));
                continue;
            }
            var chFromDir = Path.GetFileName(Path.GetDirectoryName(f)!) ?? "";
            var ch = IsChapterFolder(chFromDir) ? chFromDir : (File.Exists(Path.Combine(Path.GetDirectoryName(f)!, "mod.json")) ? "" : "");
            if (ch == "")
            {
                // Accepts the <chapter>.ntlmod naming, or a -chapterN suffix in the package name (the --pack default naming)
                var baseName = Path.GetFileNameWithoutExtension(f);
                if (IsChapterFolder(baseName)) ch = baseName;
                else
                {
                    // ⚠ 2026-09-26 fix: this used to be written as chapterd (\d became d), so the --pack default name
                    //   X-chapter4.ntlmod never matched -> ch = "" -> effChapter empty -> Mods.cs:357's
                    //   "empty value skips no chapter" treated it as a wildcard and injected root + chapter1..5 (actually injecting every chapter).
                    var m = System.Text.RegularExpressions.Regex.Match(baseName,
                        @"(?:^|[_-])(chapter\d|root)(?:$|[_-])",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success) ch = m.Groups[1].Value.ToLowerInvariant();
                }
            }
            try
            {
                var unpacked = UnpackIfNeeded(f, unpackRoot);
                var name = Path.GetFileName(Path.GetDirectoryName(f)!);
                if (string.IsNullOrEmpty(name) || IsChapterFolder(name)) name = Path.GetFileNameWithoutExtension(f);
                candidates.Add((unpacked, ch, name, "packed"));
                Paths.Log(L("  [打包 mod] {0} -> {1}", Path.GetFileName(f), unpacked));
            }
            catch (Exception ex) { Paths.Log(L("  [警告] 解包失败 {0}: {1}", f, ex.Message)); }
        }

        // Leaf discovery rules exist in exactly one place: ModScanner.DiscoverLeaves (C4 P1-13, GUI/CLI/deploy share the same criterion).
        foreach (var leaf in ModScanner.DiscoverLeaves(modsRoot))
            candidates.Add((leaf.Dir, leaf.Chapter, leaf.ModName, leaf.Author));

        foreach (var (dir, dirChapter, modName, author) in candidates)
        {
            if (PackageRouter.HasWorkspaceMarker(dir)) continue;
            var mj = Path.Combine(dir, "mod.json");
            if (!File.Exists(mj)) continue;
            ModEntry? m;
            try { m = JsonSerializer.Deserialize<ModEntry>(File.ReadAllText(mj), Paths.Json); }
            catch (Exception ex) { Paths.Log(L("  [警告] mod.json 解析失败: {0}: {1}", dir, ex.Message)); continue; }
            if (m == null) continue;

            m.Dir = dir;
            var effChapter = dirChapter != "" ? dirChapter : m.Chapter;
            m.Chapter = effChapter;

            if (string.IsNullOrEmpty(m.Name)) m.Name = modName;
            if (string.IsNullOrEmpty(m.Author)) m.Author = author;
            if (string.IsNullOrEmpty(m.Id))
                m.Id = author != "" ? $"{Sanitize(modName)}.{Sanitize(author)}" : Sanitize(modName);

            if (m.References != null)
            {
                m.RefSource ??= m.References.Source;
                m.RefAssets ??= m.References.Assets;
            }

            if (!includeDisabled && !m.Enabled) continue;
            if (!allChapters && !string.IsNullOrEmpty(effChapter) &&
                !string.Equals(effChapter, chapter, StringComparison.OrdinalIgnoreCase))
                continue;

            result.Add(m);
        }

        // Deduplicate: keep only the first occurrence of the same mod (Id + chapter); skip the rest with a notice
        // ★ 2026-11-05: upgraded from info to a loud warning -- silently dropping a mod makes "changed it but it had no effect" impossible to trace
        //   (measured: --mod-install once created directories from the display name, so mods\battle.demo\... and
        //   mods\Neutraled Battle\... coexisted, and depending on enumeration order dedup dropped the newer version that carried roomPatches).
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var deduped = new List<ModEntry>();
        foreach (var m in result)
        {
            var key = m.Id + "|" + (m.Chapter ?? "");
            if (!seen.ContainsKey(key)) { seen[key] = m.Dir; deduped.Add(m); }
            else Paths.Log(L("  [警告] mod id 重复（{0}，章节 {1}）：保留 {2}，跳过 {3} —— 请删掉多余目录",
                m.Id, m.Chapter ?? "", seen[key], m.Dir));
        }
        if (_token.Length > 0)
        {
            lock (_scanCache) { _scanCache[_ck] = new ScanCacheEntry { Token = _token, Mods = new(deduped) }; }
            if (!NoCacheWrite) ScanCacheSave(_cachePath, _token, deduped);
        }
        return deduped;
    }

    /// <summary>Unpack .ntlmod (only re-extract when the content changed).</summary>
    private static string UnpackIfNeeded(string ntlmodPath, string unpackRoot)
    {
        var name = Path.GetFileNameWithoutExtension(ntlmodPath);
        var target = Path.Combine(unpackRoot, Sanitize(name));
        var stampFile = target + ".stamp";
        var info = new FileInfo(ntlmodPath);
        var stamp = $"{info.Length}-{info.LastWriteTimeUtc.Ticks}";

        if (Directory.Exists(target) && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp)
            return target;

        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.CreateDirectory(target);
        System.IO.Compression.ZipFile.ExtractToDirectory(ntlmodPath, target, true);
        File.WriteAllText(stampFile, stamp);
        return target;
    }

    /// <summary>Topological sort by load_after / load_before (stable; resource-type bases first; cycles detected).</summary>
    public static List<ModEntry> SortByDependencies(List<ModEntry> mods)
    {
        if (mods.Count <= 1) return mods;

        var byId = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods) byId[m.Id] = m;

        var edges = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods) edges[m.Id] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in mods)
        {
            foreach (var dep in m.LoadAfter)
                if (byId.ContainsKey(dep) && !dep.Equals(m.Id, StringComparison.OrdinalIgnoreCase))
                    edges[dep].Add(m.Id);
            foreach (var dep in m.LoadBefore)
                if (byId.ContainsKey(dep) && !dep.Equals(m.Id, StringComparison.OrdinalIgnoreCase))
                    edges[m.Id].Add(dep);
        }

        // Resource-type bases load first (they are what the other mods inject into).
        // Note: a chapter can only have one data.win base (Deploy takes the first), so we create edges **only for the first** inherit mod;
        // if an edge were created for every inherit mod, 4 bases would form a complete graph -> topological sort would inevitably report a "circular dependency" (a spurious warning).
        var firstInherit = mods.FirstOrDefault(m => string.Equals(m.RefAssets, "inherit", StringComparison.OrdinalIgnoreCase));
        if (firstInherit != null)
            foreach (var other in mods.Where(x => !ReferenceEquals(x, firstInherit)))
                edges[firstInherit.Id].Add(other.Id);

        var indeg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods) indeg[m.Id] = 0;
        foreach (var kv in edges)
            foreach (var to in kv.Value)
                if (indeg.ContainsKey(to)) indeg[to]++;

        var order = new List<ModEntry>();
        var remaining = new List<ModEntry>(mods);

        while (remaining.Count > 0)
        {
            // Task 35: ties used to follow the directory enumeration order, so two mods that patch the same target
            // produced different products on different machines while the signature (sorted by id) stayed identical.
            var pick = remaining.Where(m => indeg[m.Id] == 0).OrderBy(m => m.Id, StringComparer.Ordinal).FirstOrDefault();
            if (pick == null)
            {
                Paths.Log(L("  [警告] 循环依赖，剩余按原顺序: ") + string.Join(", ", remaining.Select(r => r.Id)));
                order.AddRange(remaining);
                break;
            }
            order.Add(pick);
            remaining.Remove(pick);
            foreach (var to in edges[pick.Id])
                if (indeg.ContainsKey(to)) indeg[to]--;
        }

        Paths.Log(L("  加载顺序: ") + string.Join(" -> ", order.Select(m => m.Id)));
        return order;
    }

    /// <summary>The single implementation of the rule lives in <see cref="ModScanner.IsChapterFolder"/> (a chapter leaf: root or chapterN, N>=1).</summary>
    public static bool IsChapterFolder(string name) => ModScanner.IsChapterFolder(name);

    /// <summary>Sanitization used for id fallback generation, single implementation in <see cref="ModScanner.Sanitize"/>.</summary>
    public static string Sanitize(string s) => ModScanner.Sanitize(s);
}
