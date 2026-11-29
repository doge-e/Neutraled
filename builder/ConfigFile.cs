using static Neutraled.Builder.Lang;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Single read/write entry point for Neutraled/config.json (profile, theme, language and cache limits all go through here).
/// Conventions:
///   · **Read-modify-write**: never drop unknown keys or _comment (both the GUI and GML write this file);
///   · Write UTF-8 **without BOM** (GameMaker's json_parse fails when it sees a BOM);
///   · Do not escape non-ASCII (Paths.Json uses UnsafeRelaxedJsonEscaping);
///   · Concurrency-safe write (Paths.SafeWrite; still safe when 6 chapter workers deploy in parallel).
///   · After writing, best-effort mirror to the save area %LOCALAPPDATA%\DELTARUNE\Neutraled\config.json
///     (the root artifact is shadowed by the GameMaker sandbox and only sees that copy; see Paths.SaveMirrorConfigPath).</summary>
public static class ConfigFile
{
    /// <summary>Whether the last Load hit a config.json it could not parse (cross-call state; see the bad-file backup in Save).
    /// ★ Why this is needed (high severity found by the 2026-09-29 independent review): when Load fails to parse it returns an **empty object**, and the
    ///   write-back of the very next Set/SetMany overwrites the whole file with only the newly written keys (measured 226 B → 20 B, leaving just "lang"),
    ///   while the log still claims the file was left as-is. With this flag, Save backs the file up as .bad-<timestamp> before overwriting.</summary>
    private static bool _loadFailed;

    /// <summary>Read the whole config.json (returns an empty object when missing or corrupt; never throws).
    /// ★ 2026-09-29 duplicate-key tolerance: JsonObject is a dictionary, so a duplicate key throws
    ///   "An item with the same key has already been added". A legacy defect (in-game, pressing L to switch language,
    ///   api/ntl_config_set_lang.gml uses "text unchanged after replacement" as its criterion, so it appends a second "lang" when the language code equals the current value)
    ///   made this throw, and the old code caught it and returned an **empty object** => every player setting was silently discarded,
    ///   while commands such as --plugin-hooks / --lang-coverage / --plugin-list crashed at startup.
    ///   It now re-parses with JsonDocument (which allows duplicate keys), rebuilds the object with "last one wins", and writes the cleaned result back to disk (self-healing).</summary>
    public static JsonObject Load(string gameRoot)
    {
        try
        {
            var p = Paths.ConfigPath(gameRoot);
            if (!File.Exists(p)) return new JsonObject();
            var text = File.ReadAllText(p);
            var obj = ConvertText(text, out bool dup);
            if (obj == null)
            {
                _loadFailed = true;
                Paths.Log(L("[配置] config.json 解析失败，本次按空配置继续（本次只读；若还要写配置，会先把原文件备份成 .bad-<时间戳>；原因见 --doctor）"));
                return new JsonObject();
            }
            _loadFailed = false;
            if (dup)
            {
                // Duplicate keys: write the cleaned version back (self-healing) so the next read is clean
                try { Save(gameRoot, obj); Paths.Log(L("[配置] config.json 里有重复键，已自动清理并写回")); }
                catch { /* A self-healing failure does not affect reading */ }
            }
            return obj;
        }
        catch { return new JsonObject(); }
    }

    /// <summary>Convert JSON text into a JsonObject while reporting same-level duplicate keys ("last one wins").
    /// ★ Why JsonNode.Parse + try/catch alone cannot absorb duplicate keys: **the exception is not thrown during Parse**.
    ///   The dictionary inside JsonObject is built **lazily** (JsonObject.InitializeDictionary), so the ArgumentException for a duplicate key
    ///   only surfaces from GetItem → InitializeDictionary the first time a property is accessed (`obj["lang"]`) -
    ///   by then execution has left Load's try scope, which shows up as "the command crashes at startup and the config never gets fixed". Measured call stack:
    ///     ThrowDuplicateKey ← OrderedDictionary.Add ← JsonObject.InitializeDictionary
    ///     ← JsonObject.GetItem ← ConfigFile.GetString ← CliFeatures.LangPackRequested
    ///   So this uses JsonDocument (which allows duplicate keys) plus its own recursive rebuild; duplicate keys are naturally overwritten on assignment.
    ///   It is also more lenient than JsonNode.Parse: it tolerates trailing commas and // comments (common when editing the config by hand).</summary>
    private static JsonObject? ConvertText(string text, out bool dup)
    {
        dup = false;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return ConvertElement(doc.RootElement, ref dup) as JsonObject;
        }
        catch { return null; }
    }

    /// <summary>Recursively rebuild the JSON tree: objects/arrays are built here (duplicate keys are overwritten and recorded at this point), scalars are delegated to JsonNode.Parse.</summary>
    private static JsonNode? ConvertElement(JsonElement el, ref bool dup)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                var o = new JsonObject();
                foreach (var prop in el.EnumerateObject())
                {
                    if (o.ContainsKey(prop.Name)) dup = true;
                    o[prop.Name] = ConvertElement(prop.Value, ref dup);
                }
                return o;
            case JsonValueKind.Array:
                var arr = new JsonArray();
                foreach (var item in el.EnumerateArray()) arr.Add(ConvertElement(item, ref dup));
                return arr;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            default:
                return JsonNode.Parse(el.GetRawText());
        }
    }

    public static void Save(string gameRoot, JsonObject obj)
    {
        // ★ Bad-file protection: after Load failed to parse (_loadFailed), writing back would overwrite the whole file,
        //   so back it up as .bad-<timestamp> before overwriting. A failed backup does not block the write (worst case = old behavior).
        if (_loadFailed)
        {
            try
            {
                var src = Paths.ConfigPath(gameRoot);
                if (File.Exists(src))
                {
                    var bak = src + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(src, bak, true);
                    Paths.Log(L("[配置] 原 config.json 无法解析，已备份为 {0} 再写入新配置", Path.GetFileName(bak)));
                }
            }
            catch { }
            _loadFailed = false;
        }

        var dir = Paths.NeutraledRoot(gameRoot);
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

        // UX-05: every disk write that goes through ConfigFile also migrates schema_version to the current version.
        // The old implementation only wrote it from --config-migrate, so after the GUI changed the language/enhancement options the file still held 0 (or was missing the key),
        // while ConfigSchema's read side assumes the current version by default - the version number lied for a long time.
        try
        {
            var sv = obj["schema_version"];
            var cur = sv == null ? 0 : sv.GetValue<int>();
            if (cur < ConfigSchema.SchemaVersion) obj["schema_version"] = ConfigSchema.SchemaVersion;
        }
        catch { obj["schema_version"] = ConfigSchema.SchemaVersion; }

        var json = obj.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        Paths.SafeWrite(Paths.ConfigPath(gameRoot), json);

        // ★ Mirror into the save area (sandbox reason in Paths.SaveMirrorConfigPath): the root artifact (chapter selector) only sees that copy,
        //   and without the mirror "CLI/GUI changed the language → the game still opens with the old language". Same text, best-effort; failure does not affect the main flow.
        try
        {
            var mirror = Paths.SaveMirrorConfigPath();
            if (mirror != null)
            {
                var mdir = Path.GetDirectoryName(mirror);
                if (!string.IsNullOrEmpty(mdir) && !Directory.Exists(mdir)) Directory.CreateDirectory(mdir);
                Paths.SafeWrite(mirror, json);
            }
        }
        catch { /* A mirror failure does not affect the main flow */ }
    }

    public static string? GetString(string gameRoot, string key)
    {
        var v = Load(gameRoot)[key];
        return v == null ? null : v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToString();
    }

    public static bool? GetBool(string gameRoot, string key)
    {
        var v = Load(gameRoot)[key];
        if (v == null) return null;
        try { return v.GetValue<bool>(); } catch { }
        var s = v.ToString();
        return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
    }

    public static int? GetInt(string gameRoot, string key)
    {
        var v = Load(gameRoot)[key];
        if (v == null) return null;
        try { return v.GetValue<int>(); } catch { }
        return int.TryParse(v.ToString(), out var n) ? n : null;
    }

    /// <summary>Write one key (read-modify-write). A null value means delete that key.</summary>
    public static void Set(string gameRoot, string key, JsonNode? value) => SetMany(gameRoot, new Dictionary<string, JsonNode?> { [key] = value });

    /// <summary>Batch write (a single read/write, avoiding races from repeated disk writes).</summary>
    public static void SetMany(string gameRoot, Dictionary<string, JsonNode?> values)
    {
        var obj = Load(gameRoot);
        foreach (var kv in values)
        {
            if (kv.Value == null) obj.Remove(kv.Key);
            else obj[kv.Key] = kv.Value.DeepClone();
        }
        Save(gameRoot, obj);
    }
}
