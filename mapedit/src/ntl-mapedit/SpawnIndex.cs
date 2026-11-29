using System.Text.Json;
using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>
/// A "runtime creation point": some code creates the target object via instance_create under some condition.
/// Example: obj_town_mid_sans_w is created by the <c>if (scr_sideb_active())</c> branch of obj_room_town_mid.
/// </summary>
public sealed class SpawnSite
{
    /// <summary>Name of the created object.</summary>
    public string Spawned = "";
    /// <summary>Creator: object name (Kind=o) or room name (Kind=r).</summary>
    public string Creator = "";
    /// <summary>"o" = object event, "r" = room creation code.</summary>
    public string Kind = "o";
    /// <summary>The if condition nearest to the creation call in the source (may be empty).</summary>
    public string Condition = "";
    /// <summary>Line number of that creation call in the dump file (for humans only).</summary>
    public int Line;

    public string KindText => Kind == "r" ? "Room" : "Object";

    /// <summary>One row for table display: creator · condition.</summary>
    public string Where => Creator + (Condition.Length > 0 ? " · " + Condition : "");
}

/// <summary>
/// Dynamic instance index — answers "this object is not placed in the room, so who creates it and when".
///
/// Why this is needed: much dialogue/battle content hangs off objects that a room controller creates dynamically per story branch
/// (e.g. obj_town_mid_sans_w in ch5 room_town_mid only appears when scr_sideb_active() is true).
/// Such objects have no entry at all in the room instance list, so a static-instance lookup yields "0 rooms" and the user cannot open them.
/// With creation points, MER can locate them in two hops: object owning the line → creator object → room containing the creator.
///
/// Data source: scanning the object events and room creation code of each chapter's data.win for <c>instance_create / instance_create_depth / instance_create_layer</c>
/// 's last argument and mapping the numeric index back to an object name. Scan results are cached in
/// <c>%APPDATA%\Neutraled\mapedit\spawn-ch&lt;N&gt;.json</c>; MER only reads the cache (avoiding decompiling thousands of objects on every start).
/// The cache is produced by the scan script under tools; when it is absent this returns an empty table and callers can treat it as "not indexed".
/// </summary>
public static class SpawnIndex
{
    private static readonly Dictionary<int, Dictionary<string, List<SpawnSite>>> _loaded = new();
    /// <summary>Reverse index: creator → objects it creates (built lazily, invalidated together with _loaded).</summary>
    private static readonly Dictionary<int, Dictionary<string, List<SpawnSite>>> _byCreator = new();

    /// <summary>Cache file path for a chapter.</summary>
    public static string CacheFile(int chapter)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(root, "Neutraled", "mapedit", "spawn-ch" + chapter + ".json");
    }

    /// <summary>Read a chapter's index (in-process cache; missing file = empty table).</summary>
    public static Dictionary<string, List<SpawnSite>> Load(int chapter)
    {
        if (_loaded.TryGetValue(chapter, out var cached)) return cached;
        var map = new Dictionary<string, List<SpawnSite>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string path = CacheFile(chapter);
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("sites", out var arr)
                    && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in arr.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Object) continue;
                        var site = new SpawnSite
                        {
                            Spawned = Str(e, "s"),
                            Creator = Str(e, "c"),
                            Kind = Str(e, "k") is { Length: > 0 } k ? k : "o",
                            Line = Num(e, "l"),
                            Condition = Str(e, "q"),
                        };
                        if (site.Spawned.Length == 0 || site.Creator.Length == 0) continue;
                        if (!map.TryGetValue(site.Spawned, out var list))
                            map[site.Spawned] = list = new List<SpawnSite>();
                        list.Add(site);
                    }
                }
            }
        }
        catch
        {
            // A broken cache must not take the editor down: treat it as "no index".
        }
        _loaded[chapter] = map;
        return map;
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Num(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    /// <summary>All runtime creation points of an object.</summary>
    public static IReadOnlyList<SpawnSite> CreatorsOf(int chapter, string objName)
    {
        if (chapter <= 0 || objName.Length == 0) return Array.Empty<SpawnSite>();
        var map = Load(chapter);
        return map.TryGetValue(objName, out var list) ? list : Array.Empty<SpawnSite>();
    }

    /// <summary>
    /// Objects that an object / room creates at runtime (reverse index).
    /// Purpose: "which entities can appear in this room" in the room view — besides static instances, list the dynamic entities the room controller creates per story.
    /// </summary>
    public static IReadOnlyList<SpawnSite> SpawnsBy(int chapter, string creator)
    {
        if (chapter <= 0 || string.IsNullOrEmpty(creator)) return Array.Empty<SpawnSite>();
        if (!_byCreator.TryGetValue(chapter, out var rev))
        {
            rev = new Dictionary<string, List<SpawnSite>>(StringComparer.OrdinalIgnoreCase);
            foreach (var list in Load(chapter).Values)
            {
                foreach (var site in list)
                {
                    if (!rev.TryGetValue(site.Creator, out var bucket))
                        rev[site.Creator] = bucket = new List<SpawnSite>();
                    bucket.Add(site);
                }
            }
            _byCreator[chapter] = rev;
        }
        return rev.TryGetValue(creator, out var found) ? found : Array.Empty<SpawnSite>();
    }

    /// <summary>Whether a chapter has index data (false = cache not generated yet; the UI should say "not indexed" instead of claiming "global objects only").</summary>
    public static bool HasData(int chapter) => chapter > 0 && Load(chapter).Count > 0;

    /// <summary>Clear the in-process cache (called after rebuilding the cache).</summary>
    public static void Invalidate(int chapter)
    {
        _loaded.Remove(chapter);
        _byCreator.Remove(chapter);
    }
}
