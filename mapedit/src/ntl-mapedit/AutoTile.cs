using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// The eight directions (the order is the rule-array index and also the order of <see cref="AutoTile.Offsets"/>).
/// </summary>
public enum AutoTileDirection
{
    Up = 0,
    UpRight = 1,
    Right = 2,
    DownRight = 3,
    Down = 4,
    DownLeft = 5,
    Left = 6,
    UpLeft = 7,
}

/// <summary>
/// One autotile rule: which tile the centre cell should be, and which tile each of its eight directions "should" be.
///
/// Why a hand-written rule table instead of Lönn's 8-bit adjacency mask:
/// DELTARUNE's tileset is plain "one image + tile size" exported by GameMaker Studio 2,
/// and each tile only has an id and 3 transform bits (bit28-30), **with no adjacency/mask metadata at all**.
/// Lönn's 8-bit mask comes from Celeste's tileset metadata file, which does not exist in DELTARUNE;
/// inferring "which 8 tiles belong to the same autotile set" from nothing is pure guesswork, and one wrong guess would break vanilla art outright.
/// So phase one only supports a **whitelist**: only tiles the player explicitly marks as an "autotile set" in the tile palette
/// take part in replacement, and the feature toggle is off by default (see docs/MER_Loenn_GAP.md §P0-6 / §4.4).
/// </summary>
public sealed class AutoTileRule
{
    /// <summary>Rule name (for display, e.g. "grass centre").</summary>
    public string Name { get; set; } = "";

    /// <summary>The centre cell's tile id (must be &gt; 0).</summary>
    public int CenterTileId { get; set; }

    /// <summary>
    /// Expected tile id for each of the eight directions; indices are given by <see cref="AutoTileDirection"/>.
    /// 0 (or negative) = that direction is unconstrained: no check and no write.
    /// </summary>
    public int[] NeighborTileIds { get; set; } = new int[AutoTile.DirectionCount];

    /// <summary>Directions the user manually unticked in the rule dialog (equivalent to NeighborTileIds[d] == 0).</summary>
    public bool[] IgnoredDirections { get; set; } = new bool[AutoTile.DirectionCount];

    /// <summary>
    /// Confidence threshold used when learning this rule (0..1); 0 = a hand-created rule, or an old file that did not record it.
    /// Written to JSON so it can be reviewed later how confidently "this rule was learned".
    /// </summary>
    public double Confidence { get; set; }

    /// <summary>Number of centre-tile samples when learning this rule; 0 = a hand-made rule.</summary>
    public int SampleCount { get; set; }

    /// <summary>Number of effectively constrained directions (the larger, the more "specific"; preferred on ambiguity). Not written to JSON.</summary>
    [JsonIgnore]
    public int ConstraintCount => AutoTile.CountConstraints(this);
}

/// <summary>
/// All autotile rules for one tileset. Persisted at
/// &lt;game root&gt;\Neutraled\editor\autotile\&lt;tileset&gt;.json (see <see cref="AutoTile.RulePath"/>).
/// </summary>
public sealed class AutoTileRuleSet
{
    public const int CurrentVersion = 1;

    /// <summary>Format version. Reading tolerates unknown fields and also future versions (best-effort parse, never throws).</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Tileset name (= the background resource's name with illegal filename characters removed).</summary>
    public string Tileset { get; set; } = "";

    public List<AutoTileRule> Rules { get; set; } = new();
}

/// <summary>
/// Tile autotiling (P0-6a phase one): pure logic + reading/writing the hand-written rule table.
/// Design principles (prefer narrow and correct):
/// - Work only on **confirmed** tiles (whitelist); when the rule table is empty, do nothing;
/// - After painting, look only at the painted cells and their 8-neighbourhood, never scan the whole room;
/// - **Fill empty cells only**; existing non-empty tiles are never overwritten (protecting vanilla art);
/// - Each painted cell expands downward at most two levels (maxDepth = 2), and idempotently (a repeat call returns 0);
/// - This class does not touch the undo stack: all changes of one paint stroke are wrapped in a single undo by the caller (CanvasPanel).
/// </summary>
public static class AutoTile
{
    public const int DirectionCount = 8;

    /// <summary>Cell offsets for the eight directions, in the same order as <see cref="AutoTileDirection"/>.</summary>
    public static readonly (int Dx, int Dy)[] Offsets =
    {
        (0, -1),   // Up
        (1, -1),   // UpRight
        (1, 0),    // Right
        (1, 1),    // DownRight
        (0, 1),    // Down
        (-1, 1),   // DownLeft
        (-1, 0),   // Left
        (-1, -1),  // UpLeft
    };

    private const int MaxRegionSize = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // ------------------------------------------------------------ Directions and neighbourhood

    /// <summary>Cell offset → direction index; -1 when outside the 8-neighbourhood.</summary>
    public static int DirectionIndex(int dx, int dy)
    {
        for (int i = 0; i < DirectionCount; i++)
        {
            if (Offsets[i].Dx == dx && Offsets[i].Dy == dy) return i;
        }
        return -1;
    }

    /// <summary>Chinese display name of a direction (used by the rule dialog and logs).</summary>
    public static string DirectionName(AutoTileDirection direction)
    {
        return direction switch
        {
            AutoTileDirection.Up => "Up",
            AutoTileDirection.UpRight => "UpRight",
            AutoTileDirection.Right => "Right",
            AutoTileDirection.DownRight => "DownRight",
            AutoTileDirection.Down => "Down",
            AutoTileDirection.DownLeft => "DownLeft",
            AutoTileDirection.Left => "Left",
            AutoTileDirection.UpLeft => "UpLeft",
            _ => direction.ToString(),
        };
    }

    /// <summary>Reads the tile ids of a cell's 8-neighbourhood (out of bounds or empty cell = 0).</summary>
    public static int[] ReadNeighbors(UndertaleRoom.Layer? layer, int x, int y)
    {
        var ids = new int[DirectionCount];
        if (layer == null) return ids;
        for (int d = 0; d < DirectionCount; d++)
        {
            ids[d] = NativeTiles.TileId(NativeTiles.Get(layer, x + Offsets[d].Dx, y + Offsets[d].Dy));
        }
        return ids;
    }

    /// <summary>
    /// Whether the rule "constrains" a given direction: it is not ignored and the expected tile id is &gt; 0.
    /// An empty/undefined neighbour (0) is always treated as unconstrained.
    /// </summary>
    public static bool IsConstrained(AutoTileRule? rule, AutoTileDirection direction)
    {
        if (rule == null) return false;
        int i = (int)direction;
        if (i < 0 || i >= DirectionCount) return false;
        var ids = rule.NeighborTileIds;
        if (ids == null || i >= ids.Length) return false;
        var ignored = rule.IgnoredDirections;
        if (ignored != null && i < ignored.Length && ignored[i]) return false;
        return ids[i] > 0;
    }

    /// <summary>Number of effectively constrained directions (the basis for "more specific wins" on ambiguity).</summary>
    public static int CountConstraints(AutoTileRule? rule)
    {
        if (rule == null) return 0;
        int n = 0;
        for (int d = 0; d < DirectionCount; d++)
        {
            if (IsConstrained(rule, (AutoTileDirection)d)) n++;
        }
        return n;
    }

    /// <summary>
    /// Pure function: whether the neighbourhood satisfies this rule. Constrained directions require an exact tile id match,
    /// unconstrained directions (0 / ignored / missing array entry) take no part. An empty neighbour (0) satisfies no constrained direction.
    /// </summary>
    public static bool Match(AutoTileRule? rule, IReadOnlyList<int>? neighborIds)
    {
        if (rule == null || neighborIds == null) return false;
        for (int d = 0; d < DirectionCount; d++)
        {
            if (!IsConstrained(rule, (AutoTileDirection)d)) continue;
            int actual = d < neighborIds.Count ? neighborIds[d] : 0;
            if (actual != rule.NeighborTileIds[d]) return false;
        }
        return true;
    }

    /// <summary>
    /// Pure function: picks the best-suited rule among those with "centre id == centerTileId".
    /// Sorted by constraint count descending, then by declaration order (ties keep the earlier one); returns the first matching rule.
    /// No rule matches → null.
    /// </summary>
    public static AutoTileRule? FindBestRule(AutoTileRuleSet? ruleSet, int centerTileId, IReadOnlyList<int>? neighborIds)
    {
        if (ruleSet?.Rules == null || neighborIds == null) return null;
        AutoTileRule? best = null;
        int bestCount = -1;
        foreach (var rule in ruleSet.Rules)
        {
            if (rule == null || rule.CenterTileId != centerTileId) continue;
            int count = CountConstraints(rule);
            if (count < bestCount) continue;
            if (!Match(rule, neighborIds)) continue;
            if (count > bestCount)
            {
                best = rule;
                bestCount = count;
            }
        }
        return best;
    }

    /// <summary>
    /// Pure function: decides whether this centre cell is "compliant" under the given neighbourhood, returning the tile id the cell should keep when it is,
    /// or null when no rule matches (the caller then changes nothing).
    /// Note: phase one never actively replaces the centre cell itself — FixNeighbors only fills empty cells.
    /// </summary>
    public static int? Resolve(AutoTileRuleSet? ruleSet, int centerTileId, IReadOnlyList<int>? neighborIds)
    {
        var rule = FindBestRule(ruleSet, centerTileId, neighborIds);
        return rule?.CenterTileId;
    }

    /// <summary>Whether this centre tile has any rule (whitelist check).</summary>
    public static bool IsKnownCenter(AutoTileRuleSet? ruleSet, int centerTileId)
    {
        if (ruleSet?.Rules == null) return false;
        foreach (var rule in ruleSet.Rules)
        {
            if (rule != null && rule.CenterTileId == centerTileId) return true;
        }
        return false;
    }

    /// <summary>The rule with the most constraints (the template used when filling). Returns null when there is no rule.</summary>
    public static AutoTileRule? FindTemplateByCenter(AutoTileRuleSet? ruleSet, int centerTileId)
    {
        if (ruleSet?.Rules == null) return null;
        AutoTileRule? best = null;
        int bestCount = -1;
        foreach (var rule in ruleSet.Rules)
        {
            if (rule == null || rule.CenterTileId != centerTileId) continue;
            int count = CountConstraints(rule);
            if (count > bestCount)
            {
                best = rule;
                bestCount = count;
            }
        }
        return best;
    }

    // ------------------------------------------------------------ Generate rules from a palette region

    /// <summary>
    /// Generates a rule from an N×N region selected in the palette (3×3 or 4×4).
    /// 3×3: the centre is fixed at (1,1); the four corners and four edges map one-to-one onto the 8 directions;
    /// 4×4: the centre may be any of the four middle cells; **only the ring immediately adjacent to the centre (Chebyshev distance 1) is taken**,
    ///       the outer ring is ignored (conservative phase-one policy: do not guess when the corner mapping is unclear).
    /// Directions whose region tile id is 0 (empty cell) count as unconstrained. Returns null when the centre cell id is &lt;= 0.
    /// </summary>
    public static AutoTileRule? FromRegion(string name, int size, int centerCol, int centerRow, IReadOnlyList<int>? regionTileIds)
    {
        if (size != 3 && size != MaxRegionSize) return null;
        if (regionTileIds == null || regionTileIds.Count < size * size) return null;
        if (centerCol < 0 || centerCol >= size || centerRow < 0 || centerRow >= size) return null;
        int center = regionTileIds[centerRow * size + centerCol];
        if (center <= 0) return null;

        var rule = new AutoTileRule { Name = name ?? "", CenterTileId = center };
        for (int row = 0; row < size; row++)
        {
            for (int col = 0; col < size; col++)
            {
                int dx = col - centerCol;
                int dy = row - centerRow;
                if (dx == 0 && dy == 0) continue;
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1) continue; // The outer ring of a 4×4 is ignored outright
                int dir = DirectionIndex(dx, dy);
                if (dir < 0) continue;
                int id = regionTileIds[row * size + col];
                if (id <= 0)
                {
                    rule.NeighborTileIds[dir] = 0;
                    rule.IgnoredDirections[dir] = true;
                    continue;
                }
                rule.NeighborTileIds[dir] = id;
                rule.IgnoredDirections[dir] = false;
            }
        }
        return rule;
    }

    // ------------------------------------------------------------ Neighbourhood fix-up after painting

    /// <summary>
    /// Fixes the neighbourhood after painting (the phase-one core).
    /// - Handles only paintedCells (the cells just painted) and the cells they fill in, never scans the whole room;
    /// - The centre cell must be a whitelisted tile; the neighbourhood already satisfies some rule → leave it alone;
    /// - Otherwise use the centre's "most constrained" rule as the template, filling the **still empty** constrained directions with the tile the rule requires;
    /// - Cells that are already non-empty are never overwritten (better to under-fill than to break vanilla art);
    /// - The filled cells are then processed downward as centres one more level, at most 2 levels (paintedCells depth 0, filled cells depth 1),
    ///   so it never spreads indefinitely;
    /// - Idempotent: on a repeat call either the neighbourhood already matches or no empty cell can be filled, returning 0.
    /// This method does not touch the undo stack; the caller is responsible for wrapping the whole stroke in one undo.
    /// </summary>
    public static int FixNeighbors(UndertaleRoom? room, UndertaleRoom.Layer? layer, IEnumerable<Point>? paintedCells,
        AutoTileRuleSet? ruleSet, int maxDepth = 2)
    {
        if (room == null || layer == null || paintedCells == null) return 0;
        if (ruleSet?.Rules == null || ruleSet.Rules.Count == 0) return 0;
        if (!NativeTiles.IsNative(layer) || maxDepth <= 0) return 0;

        var queue = new Queue<(int X, int Y, int Depth)>();
        var seen = new HashSet<(int X, int Y)>();
        foreach (var cell in paintedCells)
        {
            if (seen.Add((cell.X, cell.Y))) queue.Enqueue((cell.X, cell.Y, 0));
        }

        int changed = 0;
        while (queue.Count > 0)
        {
            var (x, y, depth) = queue.Dequeue();
            int center = NativeTiles.TileId(NativeTiles.Get(layer, x, y));
            if (center <= 0) continue; // An empty centre (0 = empty cell) takes no part in matching

            var neighbors = ReadNeighbors(layer, x, y);
            if (FindBestRule(ruleSet, center, neighbors) != null) continue; // Neighbourhood already compliant

            var template = FindTemplateByCenter(ruleSet, center);
            if (template == null) continue; // Outside the whitelist

            for (int d = 0; d < DirectionCount; d++)
            {
                if (!IsConstrained(template, (AutoTileDirection)d)) continue;
                int nx = x + Offsets[d].Dx;
                int ny = y + Offsets[d].Dy;
                if (NativeTiles.TileId(NativeTiles.Get(layer, nx, ny)) != 0) continue; // Existing content is not overwritten
                uint value = NativeTiles.Value(template.NeighborTileIds[d], 0);
                if (!WriteCell(layer, nx, ny, value)) continue;
                changed++;
                if (depth + 1 < maxDepth && seen.Add((nx, ny))) queue.Enqueue((nx, ny, depth + 1));
            }
        }

        if (changed > 0) layer.TilesData!.TileDataUpdated();
        return changed;
    }

    /// <summary>Writes one cell but does not fire TileDataUpdated right away (a batch fires it once at the end via FixNeighbors, avoiding a full recompute per cell).</summary>
    private static bool WriteCell(UndertaleRoom.Layer layer, int x, int y, uint value)
    {
        var rows = layer.TilesData?.TileData;
        if (rows == null || y < 0 || y >= rows.Length) return false;
        var row = rows[y];
        if (row == null || x < 0 || x >= row.Length) return false;
        row[x] = value;
        return true;
    }

    // ------------------------------------------------------------ Rule table IO

    /// <summary>
    /// The tileset's rule file name (= the background resource name with illegal filename characters removed). An empty name falls back to "default".
    /// </summary>
    public static string TilesetKey(UndertaleBackground? background)
    {
        string raw = background == null ? "" : GameData.Name(background.Name);
        return SanitizeFileName(raw);
    }

    /// <summary>Sanitises any name into a safe file name (keeps letters, digits and - _ .; replaces everything else with _).</summary>
    public static string SanitizeFileName(string? name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name ?? "")
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.') sb.Append(ch);
            else sb.Append('_');
        }
        var s = sb.ToString().Trim('_', '.', ' ');
        return s.Length == 0 ? "default" : s;
    }

    /// <summary>Write directory: the game root wins (consistent with other artifacts under Neutraled/editor); without a game root it falls back to %LOCALAPPDATA%.</summary>
    public static string PrimaryDirectory(string? gameRoot)
    {
        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            return Path.Combine(gameRoot!, "Neutraled", "editor", "autotile");
        }
        return LocalDirectory();
    }

    /// <summary>%LOCALAPPDATA%\DRMapEditor\autotile (same root as logs, see Program.cs).</summary>
    public static string LocalDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DRMapEditor", "autotile");

    /// <summary>%APPDATA%\Neutraled\autotile (same root as Keymap's %APPDATA%\Neutraled; used for read-only tolerance).</summary>
    public static string AppDataDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Neutraled", "autotile");

    /// <summary>The rule file's main path (write location).</summary>
    public static string RulePath(string tilesetKey, string? gameRoot = null) =>
        Path.Combine(PrimaryDirectory(gameRoot), SanitizeFileName(tilesetKey) + ".json");

    /// <summary>Candidate read paths: game root → local → APPDATA (deduplicated, priority preserved).</summary>
    public static IReadOnlyList<string> CandidatePaths(string tilesetKey, string? gameRoot = null)
    {
        string file = SanitizeFileName(tilesetKey) + ".json";
        var list = new List<string>();
        void Add(string path)
        {
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }
        if (!string.IsNullOrWhiteSpace(gameRoot)) Add(Path.Combine(gameRoot!, "Neutraled", "editor", "autotile", file));
        Add(Path.Combine(LocalDirectory(), file));
        Add(Path.Combine(AppDataDirectory(), file));
        return list;
    }

    /// <summary>
    /// Reads one tileset's rule table: the first candidate path that exists and parses into rules wins; if all fail an empty table is returned
    /// (an empty table = autotiling effect off; never throws).
    /// </summary>
    public static AutoTileRuleSet Load(string tilesetKey, string? gameRoot = null)
    {
        foreach (var path in CandidatePaths(tilesetKey, gameRoot))
        {
            if (!File.Exists(path)) continue;
            var set = LoadFile(path);
            if (set.Rules.Count > 0) return set;
        }
        return new AutoTileRuleSet { Tileset = SanitizeFileName(tilesetKey) };
    }

    /// <summary>
    /// Reads a rule file. On corruption (JSON syntax error, type error) it logs one line and returns an empty table; unknown fields are ignored automatically
    /// and missing fields are filled with defaults (version &lt;= 0 becomes the current version), so neither old nor new files can crash the editor.
    /// </summary>
    public static AutoTileRuleSet LoadFile(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            var set = JsonSerializer.Deserialize<AutoTileRuleSet>(json, JsonOptions);
            return Normalize(set, Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                   ex is JsonException || ex is NotSupportedException)
        {
            Console.Error.WriteLine($"[autotile] load failed: {path}: {ex.Message}");
            return new AutoTileRuleSet();
        }
    }

    /// <summary>Writes the rule table: by default to <see cref="RulePath"/>; on failure it only logs and returns false, without affecting other editor features.</summary>
    public static bool Save(AutoTileRuleSet? set, string? gameRoot = null, string? path = null)
    {
        if (set == null) return false;
        Normalize(set, set.Tileset);
        try
        {
            string target = path ?? RulePath(set.Tileset, gameRoot);
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(target, JsonSerializer.Serialize(set, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
        {
            Console.Error.WriteLine($"[autotile] save failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Pads/trims the fixed-length arrays in a rule, tolerating hand-written or old JSON (a version mismatch is still parsed best-effort).</summary>
    public static AutoTileRuleSet Normalize(AutoTileRuleSet? set, string tilesetKey)
    {
        set ??= new AutoTileRuleSet();
        if (string.IsNullOrWhiteSpace(set.Tileset)) set.Tileset = SanitizeFileName(tilesetKey);
        if (set.Version <= 0) set.Version = AutoTileRuleSet.CurrentVersion;
        set.Rules ??= new List<AutoTileRule>();
        foreach (var rule in set.Rules)
        {
            if (rule == null) continue;
            rule.Name ??= "";
            rule.NeighborTileIds = PadInts(rule.NeighborTileIds);
            rule.IgnoredDirections = PadBools(rule.IgnoredDirections);
            if (double.IsNaN(rule.Confidence)) rule.Confidence = 0d;
            rule.Confidence = Math.Clamp(rule.Confidence, 0d, 1d);
            if (rule.SampleCount < 0) rule.SampleCount = 0;
        }
        return set;
    }

    private static int[] PadInts(int[]? values)
    {
        var result = new int[DirectionCount];
        if (values != null)
        {
            int n = Math.Min(values.Length, DirectionCount);
            for (int i = 0; i < n; i++) result[i] = values[i] > 0 ? values[i] : 0;
        }
        return result;
    }

    private static bool[] PadBools(bool[]? values)
    {
        var result = new bool[DirectionCount];
        if (values != null)
        {
            int n = Math.Min(values.Length, DirectionCount);
            for (int i = 0; i < n; i++) result[i] = values[i];
        }
        return result;
    }

    /// <summary>All tile ids appearing in the rule set (for debugging/logging, deduplicated and sorted).</summary>
    public static List<int> AllTileIds(AutoTileRuleSet? set)
    {
        var ids = new SortedSet<int>();
        if (set?.Rules == null) return ids.ToList();
        foreach (var rule in set.Rules)
        {
            if (rule == null) continue;
            if (rule.CenterTileId > 0) ids.Add(rule.CenterTileId);
            var neighbors = rule.NeighborTileIds;
            if (neighbors == null) continue;
            for (int d = 0; d < neighbors.Length; d++)
            {
                if (neighbors[d] > 0 && IsConstrained(rule, (AutoTileDirection)d)) ids.Add(neighbors[d]);
            }
        }
        return ids.ToList();
    }
}
