using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>A blacklist entry (one item of entries[] in Neutraled/blacklist.json).
public sealed class Entry
{
    /// <summary>Match type: id (exact) | name (case-insensitive substring) | category (case-insensitive substring).</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "id";

    [JsonPropertyName("value")] public string Value { get; set; } = "";

    /// <summary>Note (for humans; not used in matching).</summary>
    [JsonPropertyName("note")] public string Note { get; set; } = "";

    /// <summary>Time added, yyyy-MM-dd HH:mm:ss.</summary>
    [JsonPropertyName("added")] public string Added { get; set; } = "";
}

/// <summary>GameBanana blacklist: the search/browse/download entry points always strip blacklisted entries first.
///
/// Matching rules: kind=id compares exactly against GbSearchResult.Id (numeric ids map one-to-one, so case-insensitivity is meaningless);
/// kind=name compares Name and kind=category compares Model, both as **case-insensitive substrings**.
/// Storage: Neutraled/blacklist.json = {"entries":[{"kind":"id|name|category","value":"…","note":"","added":"…"}]}.
/// Reads are always fault-tolerant: a corrupt file is treated as an empty list (one warning line is printed), and a bad JSON must never block an entire search.
/// </summary>
public static class Blacklist
{
    /// <summary>Used when writing blacklist.json: indented + non-ASCII as-is (copies the encoder from Paths.Json so the two cannot drift apart).</summary>
    private static readonly JsonSerializerOptions JsonWrite = new(Paths.Json) { WriteIndented = true };

    private static readonly string[] Kinds = { "id", "name", "category" };

    private const string HumanStamp = "yyyy-MM-dd HH:mm:ss";

    /// <summary>Maximum entry length (a normal entry is an id or a mod name, which cannot be this long; exceeding it usually means the wrong argument was passed).</summary>
    private const int MaxValueLen = 200;

    /// <summary>Blacklist file path (Neutraled/blacklist.json).</summary>
    public static string PathOf(string gameRoot) => Path.Combine(Paths.NeutraledRoot(gameRoot), "blacklist.json");

    /// <summary>Whether this mod is blacklisted (id exact; name / category use case-insensitive substrings).</summary>
    public static bool IsBlocked(string gameRoot, int modId, string? name = null, string? category = null)
    {
        var list = Load(gameRoot);
        if (list.Count == 0) return false;
        var id = modId.ToString(CultureInfo.InvariantCulture);
        foreach (var e in list)
        {
            if (e.Value.Length == 0) continue;
            switch (NormalizeKind(e.Kind))
            {
                case "name":
                    if (Contains(name, e.Value)) return true;
                    break;
                case "category":
                    if (Contains(category, e.Value)) return true;
                    break;
                default:
                    if (string.Equals(e.Value, id, StringComparison.Ordinal)) return true;
                    break;
            }
        }
        return false;
    }

    /// <summary>Adds an entry (kind: id|name|category). A duplicate (same kind, same value) is only reported, not written again.</summary>
    public static void Add(string gameRoot, string entry, string kind = "id", string? note = null)
    {
        var k = NormalizeKind(kind);
        if (k.Length == 0)
        {
            Paths.Log(L("[黑名单] 未知 kind：{0}（可用 id/name/category）", kind ?? ""));
            return;
        }
        var v = (entry ?? "").Trim();
        if (!SafeValue(v))
        {
            Paths.Log(L("[黑名单] 拒绝：非法条目 {0}", entry ?? ""));
            return;
        }
        var list = Load(gameRoot);
        foreach (var e in list)
        {
            if (SameKind(e.Kind, k) && SameValue(k, e.Value, v))
            {
                Paths.Log(L("[黑名单] 已存在 {0}", v));
                return;
            }
        }
        list.Add(new Entry { Kind = k, Value = v, Note = note ?? "", Added = DateTime.Now.ToString(HumanStamp, CultureInfo.InvariantCulture) });
        Save(gameRoot, list);
    }

    /// <summary>Removes an entry (same kind, same value). Returns whether something was actually deleted.</summary>
    public static bool Remove(string gameRoot, string entry, string kind = "id")
    {
        var k = NormalizeKind(kind);
        if (k.Length == 0)
        {
            Paths.Log(L("[黑名单] 未知 kind：{0}（可用 id/name/category）", kind ?? ""));
            return false;
        }
        var v = (entry ?? "").Trim();
        var list = Load(gameRoot);
        var idx = list.FindIndex(e => SameKind(e.Kind, k) && SameValue(k, e.Value, v));
        if (idx < 0)
        {
            Paths.Log(L("[黑名单] 没找到 {0}", v));
            return false;
        }
        var hit = list[idx];
        list.RemoveAt(idx);
        Save(gameRoot, list);
        Paths.Log(L("[黑名单] 已移除 {0}", hit.Value));
        return true;
    }

    /// <summary>Lists all entries (missing/corrupt file → empty list).</summary>
    public static List<Entry> List(string gameRoot) => Load(gameRoot);

    /// <summary>Removes matching search results in place and returns how many were removed (called right after a search by GbBrowse / WebUi).</summary>
    public static int FilterOut(string gameRoot, List<GbSearchResult> results)
    {
        if (results == null || results.Count == 0) return 0;
        var list = Load(gameRoot);
        if (list.Count == 0) return 0;
        return results.RemoveAll(r => Hit(list, r));
    }

    /// <summary>--block-list: one entry per line with fixed field names, easy to assert on with grep.</summary>
    public static void PrintList(string gameRoot)
    {
        var list = Load(gameRoot);
        Paths.Log(L("[黑名单] 文件：{0}", PathOf(gameRoot)));
        if (list.Count == 0)
        {
            Paths.Log(L("[黑名单] 没有条目"));
            return;
        }
        Paths.Log(L("[黑名单] 共 {0} 条", list.Count));
        foreach (var e in list)
            Paths.Log(L("[黑名单] kind={0}  value={1}  note={2}  added={3}", e.Kind, e.Value, e.Note, e.Added));
    }

    // ---------------- Internals ----------------

    private static bool Hit(List<Entry> list, GbSearchResult r)
    {
        var id = r.Id.ToString(CultureInfo.InvariantCulture);
        foreach (var e in list)
        {
            if (e.Value.Length == 0) continue;
            switch (NormalizeKind(e.Kind))
            {
                case "name":
                    if (Contains(r.Name, e.Value)) return true;
                    break;
                case "category":
                    if (Contains(r.Model, e.Value)) return true;
                    break;
                default:
                    if (string.Equals(e.Value, id, StringComparison.Ordinal)) return true;
                    break;
            }
        }
        return false;
    }

    /// <summary>Reads blacklist.json; a missing or corrupt file degrades to an empty list (a bad file prints one warning line, never throws).</summary>
    private static List<Entry> Load(string gameRoot)
    {
        var list = new List<Entry>();
        var path = PathOf(gameRoot);
        try
        {
            if (!File.Exists(path)) return list;
            var root = JsonNode.Parse(File.ReadAllText(path), null,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject();
            if (root?["entries"] is not JsonArray arr)
            {
                Paths.Log(L("[黑名单] 文件损坏，已忽略：{0}", path));
                return list;
            }
            foreach (var n in arr)
            {
                if (n is not JsonObject o) continue;
                var e = new Entry
                {
                    Kind = StrOf(o, "kind"),
                    Value = StrOf(o, "value"),
                    Note = StrOf(o, "note"),
                    Added = StrOf(o, "added"),
                };
                if (e.Value.Length == 0) continue;
                if (NormalizeKind(e.Kind).Length == 0) e.Kind = "id";
                list.Add(e);
            }
        }
        catch (Exception ex) { Paths.Log(L("[黑名单] 文件损坏，已忽略：{0}", ex.Message)); }
        return list;
    }

    private static void Save(string gameRoot, List<Entry> list)
    {
        try
        {
            Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot));
            var arr = new JsonArray();
            foreach (var e in list)
                arr.Add(new JsonObject { ["kind"] = e.Kind, ["value"] = e.Value, ["note"] = e.Note, ["added"] = e.Added });
            var root = new JsonObject { ["entries"] = arr };
            Paths.SafeWrite(PathOf(gameRoot), root.ToJsonString(JsonWrite));
        }
        catch (Exception ex) { Paths.Log(L("[黑名单] [警告] 写入失败：{0}", ex.Message)); }
    }

    private static string StrOf(JsonObject o, string key)
    {
        var n = o[key];
        if (n == null) return "";
        try { return n.GetValue<string>(); }
        catch { return n.ToString(); }
    }

    /// <summary>Normalizes kind: id|name|category (case-insensitive); returns an empty string for unknown values (the caller rejects those).</summary>
    private static string NormalizeKind(string? kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        foreach (var s in Kinds) if (s == k) return s;
        return "";
    }

    private static bool SameKind(string? a, string b) => NormalizeKind(a) == b;

    /// <summary>Same entry: id comparison is case-sensitive, name/category are not.</summary>
    private static bool SameValue(string kind, string a, string b)
        => string.Equals(a, b, kind == "id" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>Substring match (case-insensitive). haystack may be null (GbSearchResult fields can be empty).</summary>
    private static bool Contains(string? haystack, string needle)
        => !string.IsNullOrEmpty(haystack) && haystack!.Contains(needle, StringComparison.OrdinalIgnoreCase);

    /// <summary>Validity of an entry value: non-empty, not too long, no control characters.</summary>
    private static bool SafeValue(string v)
    {
        if (v.Length == 0 || v.Length > MaxValueLen) return false;
        foreach (var ch in v) if (char.IsControl(ch)) return false;
        return true;
    }
}
