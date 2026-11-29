using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Safety checks for single-segment names (profile id / mod id / snapshot version) and the prefix check that "the path must be under the root directory".
/// Lessons from testing: all these names come from command-line arguments, mod.json, imported profile files or Web requests —
/// one stray ".." or absolute path and delete/overwrite operations escape the Neutraled directory.
/// So the project validates exactly once at the entry points: illegal names are always rejected and never joined into a path.</summary>
internal static class PathGuard
{
    /// <summary>Maximum name length (a normal id never exceeds 64; this leaves double the margin).</summary>
    private const int MaxLen = 128;

    /// <summary>Whether this is a safe single-segment name: non-empty, ≤128, no "..", no path separators/wildcards/control characters,
    /// only letters or digits (including non-ASCII letters such as Chinese) / _ - . @ +; "." and ".." themselves are rejected too.</summary>
    public static bool IsSafeName(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        if (s.Length > MaxLen) return false;
        if (s == ".") return false;
        if (s.Contains("..", StringComparison.Ordinal)) return false;
        foreach (var ch in s)
        {
            if (char.IsLetterOrDigit(ch)) continue;
            if (ch is '_' or '-' or '.' or '@' or '+') continue;
            return false;
        }
        return true;
    }

    /// <summary>Whether candidate lies under root (normalize first, then compare; Windows is case-insensitive, Linux/macOS are not).
    /// Every delete/overwrite operation must pass this gate before it touches anything.</summary>
    public static bool Under(string? root, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate)) return false;
        var cmp = Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root!));
            var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate!));
            return string.Equals(r, c, cmp) || c.StartsWith(r + Path.DirectorySeparatorChar, cmp);
        }
        catch { return false; }
    }
}

/// <summary>A profile (profiles/&lt;id&gt;.json): one "which mods are on + one config.json settings set".
/// All field names use lower_snake_case (JsonPropertyName), matching the SPEC / GML / Web-side conventions;
/// writing goes through Paths.SafeWrite + the Paths.Json encoder (non-ASCII kept as raw UTF-8, without \uXXXX escapes).</summary>
public sealed class Profile
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("created")] public string Created { get; set; } = "";
    [JsonPropertyName("updated")] public string Updated { get; set; } = "";
    [JsonPropertyName("enabled")] public List<string> Enabled { get; set; } = new();
    [JsonPropertyName("settings")] public Dictionary<string, JsonNode?> Settings { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("chapters")] public List<string> Chapters { get; set; } = new();
    [JsonPropertyName("mods_root")] public string ModsRoot { get; set; } = "mods";
    [JsonPropertyName("note")] public string Note { get; set; } = "";
}

/// <summary>Reading, writing, switching, importing and exporting profiles (profiles/&lt;id&gt;.json).
/// Key semantics:
/// · The single source of truth for enable state is "enabled" in each mod's own mods/&lt;...&gt;/mod.json (missing = enabled),
///   so Apply does a "read-modify-write per mod.json", touching only the enabled key and leaving every other field as-is;
/// · config.json always goes through ConfigFile (read-modify-write, preserving unknown keys), and **only keys that really changed are written** after comparison (idempotent);
/// · The active profile id is stored in config.json's active_profile, with a mirror copy in profiles/active.json for external tools to read;
/// · Deleting a profile never deletes mod files.</summary>
public static class Profiles
{
    /// <summary>Default profile id.</summary>
    public const string DefaultId = "default";

    /// <summary>The config.json keys a profile records (also the print order).
    /// Deliberately **excludes** active_profile — it is the "current active profile pointer" and is not part of any single profile's content.
    /// Unknown keys added by hand to a profile file keep being collected by CaptureFromLive as long as they still exist in config.json (see CaptureInto).</summary>
    private static readonly List<string> SettingKeys = new()
    {
        // UX-05 / ruling q: a profile only auto-captures settings that "must travel with a profile switch".
        //   · The mod enable set is already listed separately in Profile.Enabled, so it is not repeated here;
        //   · base_mod must be stored (switching profiles often switches the whole-package base, otherwise the applied output sits on the wrong base);
        //   · lang / theme are **optional overrides** — keep them if an old profile recorded them (CaptureInto merges into keys already in p.Settings),
        //     but new profiles no longer capture them by default, to avoid "applying a profile also changes the player's UI language/theme";
        //   · cache_max_mb is a machine-dependent setting (the limit differs across machines), so it does not go into profiles;
        //   · auto_skip_selector / skip_legend are deprecated old keys; the canonical keys auto_skip / skip_intro are migrated by the game side and are not captured here.
        "base_mod",
    };

    /// <summary>Used to write profile files: indented + non-ASCII as-is (copies the Paths.Json encoder settings so the two stay consistent).</summary>
    private static readonly JsonSerializerOptions JsonWrite = new(Paths.Json) { WriteIndented = true };

    // ———————————————————————————— Base paths ————————————————————————————

    /// <summary>Profile directory (Neutraled/profiles).</summary>
    public static string Root(string gameRoot) => Paths.ProfilesRoot(gameRoot);

    /// <summary>File path of a single profile; returns an empty string for an invalid id (the caller must check for empty and must never write to it).</summary>
    public static string PathOf(string gameRoot, string id)
        => PathGuard.IsSafeName(id) ? Path.Combine(Root(gameRoot), id + ".json") : "";

    private static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");

    private static int ChapterRank(string c)
        => string.Equals(c, "root", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

    /// <summary>JSON value comparison (compares ToJsonString text): decides before writing whether something really changed.
    /// Two nulls count as equal; nested objects with a different key order compare as unequal — this only causes an extra write, never a missed one.</summary>
    private static bool JsonEquals(JsonNode? a, JsonNode? b)
        => string.Equals(a?.ToJsonString(Paths.Json), b?.ToJsonString(Paths.Json), StringComparison.Ordinal);

    private static Dictionary<string, JsonNode?> CloneSettings(Dictionary<string, JsonNode?> src)
    {
        var d = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var kv in src) d[kv.Key] = kv.Value?.DeepClone();
        return d;
    }

    /// <summary>Fallback after deserialization: an explicit null in the JSON / an empty file turns reference-type fields into null,
    /// so they are uniformly replaced here with an empty collection or empty string, and the code below never has to null-check everywhere.</summary>
    private static void Normalize(Profile p)
    {
        p.Id = p.Id ?? "";
        p.Name = p.Name ?? "";
        p.Description = p.Description ?? "";
        p.Created = p.Created ?? "";
        p.Updated = p.Updated ?? "";
        p.Note = p.Note ?? "";
        p.ModsRoot = string.IsNullOrWhiteSpace(p.ModsRoot) ? "mods" : p.ModsRoot;
        p.Enabled = p.Enabled ?? new List<string>();
        p.Settings = p.Settings ?? new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        p.Chapters = p.Chapters ?? new List<string>();
    }

    // ———————————————————————————— Read ————————————————————————————

    /// <summary>List all profiles (ascending by id). Directory missing or no files → empty list;
    /// a single corrupt profile JSON only logs a warning and skips that profile, never failing the whole listing.</summary>
    public static List<Profile> List(string gameRoot)
    {
        var result = new List<Profile>();
        var root = Root(gameRoot);
        if (!Directory.Exists(root)) return result;
        foreach (var f in Directory.EnumerateFiles(root, "*.json"))
        {
            var stem = Path.GetFileNameWithoutExtension(f);
            // active.json is the "current active profile" pointer (see ActiveId), not a profile itself
            if (string.Equals(stem, "active", StringComparison.OrdinalIgnoreCase)) continue;
            // <id>.export.json is the default destination of --profile-export (CliFeatures.cs:161) and likewise not a profile itself;
            // without excluding it, one export would add a duplicate profile with the same id to the list
            if (stem.EndsWith(".export", StringComparison.OrdinalIgnoreCase)) continue;
            var p = LoadFile(f, out var err);
            if (p == null)
            {
                Paths.Log(L("[配置档] 警告：跳过损坏的配置档 {0}（{1}）", f, err ?? ""));
                continue;
            }
            if (string.IsNullOrEmpty(p.Id)) p.Id = stem;
            result.Add(p);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        return result;
    }

    private static Profile? LoadFile(string path, out string? err)
    {
        err = null;
        try
        {
            var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), Paths.Json);
            if (p == null) { err = L("JSON 为 null"); return null; }
            Normalize(p);
            return p;
        }
        catch (Exception ex) { err = ex.Message; return null; }
    }

    /// <summary>Read one profile; missing / invalid id / corrupt JSON all return null (and log the reason).</summary>
    public static Profile? Load(string gameRoot, string id)
    {
        if (!PathGuard.IsSafeName(id))
        {
            Paths.Log(L("[配置档] 非法 id：{0}", id ?? ""));
            return null;
        }
        var path = PathOf(gameRoot, id);
        if (!File.Exists(path)) return null;
        var p = LoadFile(path, out var err);
        if (p == null)
        {
            Paths.Log(L("[配置档] 警告：配置档 {0} 解析失败：{1}", id, err ?? ""));
            return null;
        }
        if (string.IsNullOrEmpty(p.Id)) p.Id = id;
        return p;
    }

    /// <summary>Current active profile id: config.json's active_profile &gt; profiles/active.json's active &gt; default.
    /// Falling back to active.json is for compatibility with "an external tool only writes that one place"; writes always go through config.json (single source of truth).</summary>
    public static string ActiveId(string gameRoot)
    {
        // The pointer may dangle (the profile was deleted, or deleted by an external tool): when it points at a missing profile it is **self-healed** by clearing,
        // otherwise every following command would keep reporting "profile xxx not found".
        var v = ConfigFile.GetString(gameRoot, "active_profile");
        if (!string.IsNullOrWhiteSpace(v))
        {
            var idc = v.Trim();
            if (ProfileExists(gameRoot, idc)) return idc;
            ClearActivePointer(gameRoot, idc);
            return DefaultId;
        }
        try
        {
            var f = Path.Combine(Root(gameRoot), "active.json");
            if (File.Exists(f))
            {
                var a = JsonNode.Parse(File.ReadAllText(f))?["active"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(a))
                {
                    var ida = a.Trim();
                    if (ProfileExists(gameRoot, ida)) return ida;
                    ClearActivePointer(gameRoot, ida);
                }
            }
        }
        catch { /* a broken pointer file just falls back to default; startup is unaffected */ }
        return DefaultId;
    }

    /// <summary>Whether the profile file exists. Deliberately does not go through Load, to avoid recursion with ActiveId.</summary>
    private static bool ProfileExists(string gameRoot, string id)
        => PathGuard.IsSafeName(id) && File.Exists(PathOf(gameRoot, id));

    /// <summary>Clear a dangling active-profile pointer (config.json is authoritative, active.json is the mirror; both are cleared together).</summary>
    private static void ClearActivePointer(string gameRoot, string badId)
    {
        Paths.Log(L("[配置档] 活动档指针 {0} 已失效，已清空", badId));
        try { ConfigFile.Set(gameRoot, "active_profile", null); } catch { /* failing to write does not affect running either */ }
        try
        {
            var f = Path.Combine(Root(gameRoot), "active.json");
            if (File.Exists(f)) File.Delete(f);
        }
        catch { /* same as above */ }
    }

    /// <summary>Get the default profile; on first use it is generated from the current actual enable state + settings (instead of conjuring up an empty profile).</summary>
    public static Profile GetOrCreateDefault(string gameRoot)
    {
        var p = Load(gameRoot, DefaultId);
        if (p != null) return p;
        Paths.Log(L("[配置档] 首次使用：按当前实际状态生成默认配置档"));
        p = new Profile { Id = DefaultId, Name = "Default", Created = Now() };
        CaptureInto(gameRoot, p);
        Save(gameRoot, p);
        return p;
    }

    // ———————————————————————————— Write ————————————————————————————

    /// <summary>Save a profile (fills in created, refreshes updated, creates the directory).
    /// Refuses to write when the id is invalid — never writes a file outside profiles/.</summary>
    public static void Save(string gameRoot, Profile p)
    {
        if (p == null) return;
        Normalize(p);
        if (!PathGuard.IsSafeName(p.Id))
        {
            Paths.Log(L("[配置档] 非法 id，已拒绝保存：{0}", p.Id ?? ""));
            return;
        }
        var now = Now();
        if (string.IsNullOrWhiteSpace(p.Created)) p.Created = now;
        p.Updated = now;
        Directory.CreateDirectory(Root(gameRoot));
        var path = PathOf(gameRoot, p.Id);
        if (!PathGuard.Under(Root(gameRoot), path))
        {
            Paths.Log(L("[配置档] 拒绝写入配置档目录之外的路径：{0}", path));
            return;
        }
        Paths.SafeWrite(path, JsonSerializer.Serialize(p, JsonWrite));
    }

    /// <summary>Create a profile. When fromProfile is given, copy that profile (enable table + settings + chapters);
    /// otherwise start from the **current actual enable state** (equivalent to "save the current state as a profile").
    /// If the id already exists it is not overwritten: a hint is printed and the existing profile is returned unchanged.</summary>
    public static Profile Create(string gameRoot, string id, string? name = null, string? fromProfile = null, string? description = null)
    {
        if (!PathGuard.IsSafeName(id))
        {
            Paths.Log(L("[配置档] 非法 id：{0}", id ?? ""));
            return new Profile { Id = id ?? "" };
        }
        var exist = Load(gameRoot, id);
        if (exist != null)
        {
            Paths.Log(L("[配置档] 已存在同名档，未覆盖：{0}", id));
            return exist;
        }

        Profile p;
        var src = string.IsNullOrWhiteSpace(fromProfile) ? null : Load(gameRoot, fromProfile!);
        if (!string.IsNullOrWhiteSpace(fromProfile) && src == null)
            Paths.Log(L("[配置档] 找不到来源档 {0}，改为按当前实际状态生成", fromProfile));

        if (src != null)
        {
            p = Clone(src, id, name);
            if (description != null) p.Description = description;
        }
        else
        {
            p = new Profile { Id = id };
            CaptureInto(gameRoot, p);
            p.Name = string.IsNullOrWhiteSpace(name) ? id : name!;
            if (description != null) p.Description = description;
        }
        p.Created = Now();
        Save(gameRoot, p);
        Paths.Log(L("[配置档] 已创建 {0}（启用 {1} 个 mod）", p.Id, p.Enabled.Count));
        return p;
    }

    /// <summary>Copy a profile to a new id (missing source or existing target → false, no overwrite).</summary>
    public static bool Copy(string gameRoot, string srcId, string dstId, string? newName = null)
    {
        if (!PathGuard.IsSafeName(dstId))
        {
            Paths.Log(L("[配置档] 非法 id：{0}", dstId ?? ""));
            return false;
        }
        var src = Load(gameRoot, srcId);
        if (src == null)
        {
            Paths.Log(L("[配置档] 找不到配置档 {0}", srcId));
            return false;
        }
        if (Load(gameRoot, dstId) != null)
        {
            Paths.Log(L("[配置档] 目标已存在，未覆盖：{0}", dstId));
            return false;
        }
        var p = Clone(src, dstId, newName);
        p.Created = Now();
        Save(gameRoot, p);
        Paths.Log(L("[配置档] 已复制 {0} → {1}", srcId, dstId));
        return true;
    }

    private static Profile Clone(Profile src, string newId, string? newName)
    {
        Normalize(src);
        return new Profile
        {
            Id = newId,
            Name = string.IsNullOrWhiteSpace(newName) ? (string.IsNullOrWhiteSpace(src.Name) ? newId : src.Name) : newName!,
            Description = src.Description,
            Created = src.Created,
            Enabled = new List<string>(src.Enabled),
            Settings = CloneSettings(src.Settings),
            Chapters = new List<string>(src.Chapters),
            ModsRoot = string.IsNullOrWhiteSpace(src.ModsRoot) ? "mods" : src.ModsRoot,
            Note = src.Note
        };
    }

    /// <summary>Rename (changing the id = changing the file name). Write the new file first, delete the old one only after success, and finally sync the active-profile pointer.</summary>
    public static bool Rename(string gameRoot, string id, string newId)
    {
        if (!PathGuard.IsSafeName(newId))
        {
            Paths.Log(L("[配置档] 非法 id：{0}", newId ?? ""));
            return false;
        }
        var p = Load(gameRoot, id);
        if (p == null)
        {
            Paths.Log(L("[配置档] 找不到配置档 {0}", id));
            return false;
        }
        if (string.Equals(id, newId, StringComparison.Ordinal))
        {
            Paths.Log(L("[配置档] 新旧 id 相同：{0}", id));
            return false;
        }
        if (Load(gameRoot, newId) != null)
        {
            Paths.Log(L("[配置档] 目标已存在，未覆盖：{0}", newId));
            return false;
        }

        var oldPath = PathOf(gameRoot, id);
        p.Id = newId;
        Save(gameRoot, p);   // Secure the new file first, then delete the old one: a mid-way failure only leaves an extra profile, never loses data
        try { if (File.Exists(oldPath) && PathGuard.Under(Root(gameRoot), oldPath)) File.Delete(oldPath); }
        catch (Exception ex) { Paths.Log(L("[配置档] 旧文件删除失败：{0}", ex.Message)); }

        if (string.Equals(ActiveId(gameRoot), id, StringComparison.OrdinalIgnoreCase)) SetActive(gameRoot, newId);
        Paths.Log(L("[配置档] 已重命名 {0} → {1}", id, newId));
        return true;
    }

    /// <summary>Delete a profile (only profiles/&lt;id&gt;.json; **never touches mod files**).
    /// The default profile and the currently active profile require force — otherwise a hint is printed and false is returned (the CLI turns that into exit code 2).</summary>
    public static bool Delete(string gameRoot, string id, bool force = false)
    {
        if (!PathGuard.IsSafeName(id))
        {
            Paths.Log(L("[配置档] 非法 id：{0}", id ?? ""));
            return false;
        }
        if (string.Equals(id, DefaultId, StringComparison.OrdinalIgnoreCase) && !force)
        {
            Paths.Log(L("[配置档] {0} 是默认档，删除需 --force", DefaultId));
            return false;
        }
        var path = PathOf(gameRoot, id);
        if (!File.Exists(path))
        {
            Paths.Log(L("[配置档] 找不到配置档 {0}", id));
            return false;
        }
        var active = string.Equals(ActiveId(gameRoot), id, StringComparison.OrdinalIgnoreCase);
        if (active && !force)
        {
            Paths.Log(L("[配置档] {0} 是当前活动档，删除需 --force", id));
            return false;
        }
        if (!PathGuard.Under(Root(gameRoot), path))
        {
            Paths.Log(L("[配置档] 拒绝删除配置档目录之外的路径：{0}", path));
            return false;
        }
        try { File.Delete(path); }
        catch (Exception ex)
        {
            Paths.Log(L("[配置档] 删除失败：{0}", ex.Message));
            return false;
        }

        if (active)
        {
            var next = List(gameRoot).FirstOrDefault()?.Id;
            if (next != null) { SetActive(gameRoot, next); Paths.Log(L("[配置档] 活动档已切到 {0}", next)); }
            else
            {
                ConfigFile.Set(gameRoot, "active_profile", null);
                Paths.Log(L("[配置档] 已经没有配置档了，活动档指针已清空"));
            }
        }
        Paths.Log(L("[配置档] 已删除配置档 {0}（mod 文件未动）", id));
        return true;
    }

    /// <summary>Active-profile pointer: config.json's active_profile (authoritative) + profiles/active.json (mirror for external tools).
    /// Nothing is written when both copies already match (to satisfy Apply's idempotency requirement).</summary>
    private static void SetActive(string gameRoot, string id)
    {
        if (!PathGuard.IsSafeName(id)) return;
        if (ConfigFile.GetString(gameRoot, "active_profile")?.Trim() != id)
            ConfigFile.Set(gameRoot, "active_profile", JsonValue.Create(id));
        try
        {
            Directory.CreateDirectory(Root(gameRoot));
            var f = Path.Combine(Root(gameRoot), "active.json");
            var want = new JsonObject { ["active"] = id }.ToJsonString(JsonWrite);
            var same = false;
            try { same = File.Exists(f) && string.Equals(File.ReadAllText(f).Trim(), want.Trim(), StringComparison.Ordinal); }
            catch { same = false; }
            if (!same) Paths.SafeWrite(f, want);
        }
        catch (Exception ex) { Paths.Log(L("[配置档] active.json 写入失败：{0}", ex.Message)); }
    }

    // ———————————————————————————— Apply / capture ————————————————————————————

    /// <summary>Apply a profile: write each mods/&lt;...&gt;/mod.json's enabled + config.json's settings and active profile.
    /// Returns the **number of mods actually changed** (deduplicated by id); returns -1 when the profile does not exist.
    /// Idempotent: mods / setting keys whose values already match are never written; missing mod ids only warn and do not abort.</summary>
    public static int Apply(string gameRoot, string id)
    {
        var p = Load(gameRoot, id);
        if (p == null)
        {
            Paths.Log(L("[配置档] 找不到配置档 {0}", id));
            return -1;
        }

        var modsRoot = ResolveModsRoot(gameRoot, p);
        var mods = Mods.ScanMods(modsRoot, "root", includeDisabled: true, allChapters: true);
        var want = new HashSet<string>(
            p.Enabled.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var hit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
        {
            if (string.IsNullOrWhiteSpace(m.Id)) continue;
            var on = want.Contains(m.Id);
            if (on) hit.Add(m.Id);
            if (m.Enabled == on) continue;                       // already consistent → no write, no count
            if (!PathGuard.Under(Paths.ModsRoot(gameRoot), m.Dir))
                Paths.Log(L("[配置档] 提示：{0} 来自打包目录（{1}），启用态写在那里", m.Id, m.Dir));
            RewriteModEnabled(gameRoot, m, on);
            if (changed.Add(m.Id))
                Paths.Log(on ? L("[配置档] {0}: 启用", m.Id) : L("[配置档] {0}: 禁用", m.Id));
        }
        foreach (var miss in want.Where(x => !hit.Contains(x)).OrderBy(x => x, StringComparer.Ordinal))
            Paths.Log(L("[配置档] 忽略：找不到 mod {0}", miss));

        // config.json: write only the keys that really changed (one read-modify-write, unknown keys preserved as-is)
        var cfg = ConfigFile.Load(gameRoot);
        var changedKeys = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var kv in p.Settings)
        {
            if (string.Equals(kv.Key, "active_profile", StringComparison.Ordinal)) continue;
            var cur = cfg.TryGetPropertyValue(kv.Key, out var c) ? c : null;
            var v = kv.Value?.DeepClone();
            if (!JsonEquals(cur, v)) changedKeys[kv.Key] = v;
        }
        if (changedKeys.Count > 0)
        {
            ConfigFile.SetMany(gameRoot, changedKeys);
            Paths.Log(L("[配置档] 已写入 {0} 项设置", changedKeys.Count));
        }
        SetActive(gameRoot, p.Id);

        Paths.Log(L("[配置档] 已应用 {0}：改动 {1} 个 mod，{2} 项设置", p.Id, changed.Count, changedKeys.Count));
        return changed.Count;
    }

    /// <summary>Reverse capture: scan mods/ for the current actual enable state + config.json's current settings and write them back into that profile.
    /// Returns the number of enabled mods recorded in the profile; returns -1 for an invalid id.</summary>
    public static int CaptureFromLive(string gameRoot, string id)
    {
        if (!PathGuard.IsSafeName(id))
        {
            Paths.Log(L("[配置档] 非法 id：{0}", id ?? ""));
            return -1;
        }
        var p = Load(gameRoot, id) ?? new Profile { Id = id, Created = Now() };
        if (string.IsNullOrWhiteSpace(p.Name)) p.Name = id;
        CaptureInto(gameRoot, p);
        Save(gameRoot, p);
        Paths.Log(L("[配置档] 已按当前实际状态更新 {0}：启用 {1} 个 mod，{2} 项设置", p.Id, p.Enabled.Count, p.Settings.Count));
        return p.Enabled.Count;
    }

    /// <summary>Pour the "current actual state" into the profile object (without writing): enable table, chapter table, and setting keys that still exist.
    /// Setting key range = built-in list ∪ keys the profile originally recorded — new keys added by other modules later keep travelling along as long as they appeared in the profile.</summary>
    private static void CaptureInto(string gameRoot, Profile p)
    {
        Normalize(p);
        var mods = Mods.ScanMods(Paths.ModsRoot(gameRoot), "root", includeDisabled: true, allChapters: true);
        var on = mods.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.Id)).ToList();
        p.Enabled = on.Select(m => m.Id)
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .OrderBy(x => x, StringComparer.Ordinal)
                      .ToList();
        p.Chapters = on.Select(m => m.Chapter ?? "")
                       .Where(x => !string.IsNullOrWhiteSpace(x))
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .OrderBy(ChapterRank).ThenBy(x => x, StringComparer.Ordinal)
                       .ToList();
        p.ModsRoot = "mods";

        var cfg = ConfigFile.Load(gameRoot);
        var keys = new List<string>(SettingKeys);
        foreach (var k in p.Settings.Keys)
            if (!keys.Contains(k, StringComparer.Ordinal)) keys.Add(k);
        var settings = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var k in keys)
        {
            if (string.Equals(k, "active_profile", StringComparison.Ordinal)) continue;
            if (cfg.TryGetPropertyValue(k, out var v)) settings[k] = v?.DeepClone();
        }
        p.Settings = settings;
    }

    /// <summary>The mods root recorded in the profile: only "a relative path under the Neutraled directory" is accepted;
    /// anything else (absolute path / contains .. / out of bounds) is ignored and falls back to Paths.ModsRoot.</summary>
    private static string ResolveModsRoot(string gameRoot, Profile p)
    {
        var def = Paths.ModsRoot(gameRoot);
        var mr = (p.ModsRoot ?? "").Trim();
        if (mr.Length == 0) return def;
        var neutraled = Paths.NeutraledRoot(gameRoot);
        if (Path.IsPathRooted(mr) || mr.Contains("..", StringComparison.Ordinal))
        {
            Paths.Log(L("[配置档] 忽略非法 mods_root：{0}", mr));
            return def;
        }
        string full;
        try { full = Path.GetFullPath(Path.Combine(neutraled, mr)); }
        catch { Paths.Log(L("[配置档] 忽略非法 mods_root：{0}", mr)); return def; }
        if (!PathGuard.Under(neutraled, full))
        {
            Paths.Log(L("[配置档] 忽略越界的 mods_root：{0}", mr));
            return def;
        }
        return full;
    }

    /// <summary>Change enabled in a mod's mod.json to the given value (read-modify-write: not a single other field is touched).
    /// Also update the in-memory ModEntry.Enabled, so later checks in the same run do not use the old value.
    /// Only files under the Neutraled directory may be written.</summary>
    internal static void RewriteModEnabled(string gameRoot, ModEntry m, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(m.Dir)) return;
        var mj = Path.Combine(m.Dir, "mod.json");
        if (!File.Exists(mj))
        {
            Paths.Log(L("[配置档] 忽略：找不到 mod.json（{0}）", mj));
            return;
        }
        if (!PathGuard.Under(Paths.NeutraledRoot(gameRoot), mj))
        {
            Paths.Log(L("[配置档] 拒绝写入 Neutraled 目录之外的路径：{0}", mj));
            return;
        }
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(mj), null,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject();
            if (obj == null)
            {
                Paths.Log(L("[配置档] 忽略：mod.json 不是对象（{0}）", mj));
                return;
            }
            obj["enabled"] = enabled;
            Paths.SafeWrite(mj, obj.ToJsonString(JsonWrite));
            m.Enabled = enabled;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[配置档] 写入失败 {0}：{1}", mj, ex.Message));
        }
    }

    // ———————————————————————————— Import / export ————————————————————————————

    /// <summary>Export a single profile as a self-contained JSON text (with a schema version, so the format can be upgraded later).
    /// Returns an empty string when the profile is not found (callers turn that into exit code 2).</summary>
    public static string Export(string gameRoot, string id)
    {
        var p = Load(gameRoot, id);
        if (p == null)
        {
            Paths.Log(L("[配置档] 找不到配置档 {0}", id));
            return "";
        }
        var doc = new JsonObject
        {
            ["schema"] = 1,
            ["kind"] = "neutraled.profile",
            ["api"] = Paths.ApiVersion(),
            ["exported"] = Now(),
            ["profile"] = JsonSerializer.SerializeToNode(p, JsonWrite)
        };
        return doc.ToJsonString(JsonWrite);
    }

    /// <summary>Import a profile from Export's text (a bare profile object is also accepted). Returns 1 on success;
    /// invalid content / invalid id / duplicate id with !overwrite all return 0 (and log the reason).</summary>
    public static int Import(string gameRoot, string text, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Paths.Log(L("[配置档] 导入内容为空"));
            return 0;
        }
        Profile? p;
        try
        {
            var root = JsonNode.Parse(text, null,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var node = root?["profile"] ?? root;
            p = node?.Deserialize<Profile>(Paths.Json);
        }
        catch (Exception ex)
        {
            Paths.Log(L("[配置档] 导入失败：{0}", ex.Message));
            return 0;
        }
        if (p == null)
        {
            Paths.Log(L("[配置档] 导入失败：内容里没有配置档"));
            return 0;
        }
        Normalize(p);
        if (!PathGuard.IsSafeName(p.Id))
        {
            Paths.Log(L("[配置档] 导入失败：非法 id {0}", p.Id ?? ""));
            return 0;
        }
        if (!overwrite && File.Exists(PathOf(gameRoot, p.Id)))
        {
            Paths.Log(L("[配置档] {0} 已存在（加 --force 覆盖）", p.Id));
            return 0;
        }
        if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
        Save(gameRoot, p);
        Paths.Log(L("[配置档] 已导入 {0}（启用 {1} 个 mod）", p.Id, p.Enabled.Count));
        return 1;
    }

    // ———————————————————————————— Human-readable output ————————————————————————————

    /// <summary>Data source for --profile-list --json (the GUI's read-only profiles dialog reads it, keeping it in sync with the CLI).</summary>
    public static JsonObject BuildListJson(string gameRoot)
    {
        var all = List(gameRoot);
        var active = ActiveId(gameRoot);
        var arr = new JsonArray();
        foreach (var p in all)
        {
            arr.Add(new JsonObject
            {
                ["id"] = p.Id,
                ["name"] = p.Name,
                ["description"] = p.Description,
                ["created"] = p.Created,
                ["updated"] = p.Updated,
                ["enabled"] = new JsonArray(p.Enabled.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                ["enabledCount"] = p.Enabled.Count,
                ["settingsCount"] = p.Settings.Count,
                ["chapters"] = new JsonArray(p.Chapters.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
                ["modsRoot"] = p.ModsRoot,
                ["active"] = string.Equals(p.Id, active, StringComparison.OrdinalIgnoreCase)
            });
        }
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["gameRoot"] = gameRoot,
            ["profilesRoot"] = Root(gameRoot),
            ["activeId"] = active,
            ["count"] = all.Count,
            ["profiles"] = arr
        };
    }

    /// <summary>List all profiles (each line starts with the profile log tag, the active one is marked with *). With json=true only one JSON block is printed (for the GUI/automation to read).</summary>
    public static int PrintList(string gameRoot, bool json = false)
    {
        if (json)
        {
            var opts = new JsonSerializerOptions(Paths.Json) { WriteIndented = true };
            Console.WriteLine(BuildListJson(gameRoot).ToJsonString(opts));
            return 0;
        }
        var all = List(gameRoot);
        var active = ActiveId(gameRoot);
        if (all.Count == 0)
        {
            Paths.Log(L("[配置档] 还没有配置档（用 --profile-new <id> 新建）"));
            return 0;
        }
        Paths.Log(L("[配置档] 配置档目录：{0}", Root(gameRoot)));
        foreach (var p in all)
        {
            var mark = string.Equals(p.Id, active, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
            Paths.Log(L("[配置档] {0} {1}  {2}  启用 {3} 个 mod  更新 {4}",
                mark, p.Id, string.IsNullOrWhiteSpace(p.Name) ? "-" : p.Name,
                p.Enabled.Count, string.IsNullOrWhiteSpace(p.Updated) ? "-" : p.Updated));
        }
        Paths.Log(L("[配置档] 共 {0} 个配置档（活动：{1}）", all.Count, active));
        return 0;
    }

    /// <summary>Show the details of one profile (shows the active profile when id is omitted).</summary>
    public static void PrintShow(string gameRoot, string? id = null)
    {
        var pid = string.IsNullOrWhiteSpace(id) ? ActiveId(gameRoot) : id!.Trim();
        var p = Load(gameRoot, pid);
        if (p == null)
        {
            Paths.Log(L("[配置档] 找不到配置档 {0}", pid));
            return;
        }
        Paths.Log(L("[配置档] id: {0}", p.Id));
        Paths.Log(L("[配置档] 名称: {0}", string.IsNullOrWhiteSpace(p.Name) ? "-" : p.Name));
        Paths.Log(L("[配置档] 说明: {0}", string.IsNullOrWhiteSpace(p.Description) ? "-" : p.Description));
        Paths.Log(L("[配置档] 创建: {0}  更新: {1}",
            string.IsNullOrWhiteSpace(p.Created) ? "-" : p.Created,
            string.IsNullOrWhiteSpace(p.Updated) ? "-" : p.Updated));
        Paths.Log(L("[配置档] 章节: {0}", p.Chapters.Count == 0 ? "-" : string.Join(", ", p.Chapters)));
        Paths.Log(L("[配置档] mods 根: {0}", p.ModsRoot));
        Paths.Log(L("[配置档] 启用 mod：{0} 个", p.Enabled.Count));
        foreach (var mid in p.Enabled) Paths.Log(L("[配置档]   - {0}", mid));
        Paths.Log(L("[配置档] 设置：{0} 项", p.Settings.Count));
        foreach (var k in p.Settings.Keys.OrderBy(x => x, StringComparer.Ordinal))
            Paths.Log(L("[配置档]   - {0} = {1}", k, p.Settings[k]?.ToJsonString(Paths.Json) ?? "null"));
        if (!string.IsNullOrWhiteSpace(p.Note)) Paths.Log(L("[配置档] 备注: {0}", p.Note));
    }
}
