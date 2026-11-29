using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>External language packs: &lt;game root&gt;/Neutraled/lang/lang_&lt;code&gt;.json.
/// File format (matches the "Chinese source text as key" convention in gui/Localizer.cs):
///   { "code": "ja", "name": "Japanese", "map": { "<Chinese source>": "<translation>" } }
/// A language pack only feeds a "Chinese key -> translation" table into Lang's extra tables; when a key is missing, L() falls back to Chinese automatically -- so
/// **empty translations are always dropped**: keeping an empty string leaves the UI blank, which is worse than not translating.
/// Built-in languages (zh/en) come from the compile-time LangTable_*.cs; they work even without lang_zh.json.
/// Every output line starts with [lang] (human-readable and directly greppable).
/// Exit code convention (Use): 0 = success, 1 = failure, 2 = invalid argument (bad language code).</summary>
public static class LangPacks
{
    /// <summary>Built-in language codes (compile-time tables defined in code, always available).</summary>
    public static List<string> BuiltIn { get; } = new() { "zh", "en" };

    /// <summary>Indented JSON options (exported language packs are for translators to read/edit, so they must be indented).</summary>
    private static readonly JsonSerializerOptions Indented = new(Paths.Json) { WriteIndented = true };

    /// <summary>Language pack file path. Returns an empty string for an invalid code (**never builds an out-of-bounds path**).</summary>
    public static string FileOf(string gameRoot, string code)
        => IsSafeCode(code) ? Path.Combine(Paths.LangRoot(gameRoot), "lang_" + code.Trim().ToLowerInvariant() + ".json") : "";

    /// <summary>Whether a language code is safe: only ASCII letters/digits/underscore/hyphen are allowed (BCP-47 codes such as zh-Hans and pt-BR are permitted too),
    /// length <= 24; dots are rejected, which blocks ".." traversal at the root.</summary>
    public static bool IsSafeCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 24) return false;
        foreach (var c in code.Trim())
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>Selectable languages: built-in zh/en plus every code found in lang/lang_*.json (deduplicated, built-ins first, the rest sorted by code).
    /// The code follows the **file name** (lang_ja.json -> ja), so LoadExternal below always resolves to the same file.</summary>
    public static List<string> Available(string gameRoot)
    {
        var list = new List<string>(BuiltIn);
        var root = Paths.LangRoot(gameRoot);
        if (!Directory.Exists(root)) return list;
        var ext = new List<string>();
        foreach (var f in Directory.GetFiles(root, "lang_*.json"))
        {
            var code = CodeFromFileName(f);
            if (!IsSafeCode(code)) continue;
            code = code.ToLowerInvariant();
            if (list.Contains(code, StringComparer.OrdinalIgnoreCase) || ext.Contains(code, StringComparer.OrdinalIgnoreCase)) continue;
            ext.Add(code);
        }
        ext.Sort(StringComparer.Ordinal);
        list.AddRange(ext);
        return list;
    }

    /// <summary>Language display name: built-ins use their translated name (Chinese/English), external packs prefer their name field and fall back to the code.</summary>
    public static string DisplayName(string gameRoot, string code)
    {
        if (code.Equals("zh", StringComparison.OrdinalIgnoreCase)) return L("中文");
        if (code.Equals("en", StringComparison.OrdinalIgnoreCase)) return "English";
        if (TryRead(gameRoot, code, out _, out var name, out _, quiet: true) && !string.IsNullOrWhiteSpace(name)) return name;
        return code;
    }

    /// <summary>Loads lang_&lt;code&gt;.json into Lang's extra tables (safe to call repeatedly; a repeat call overwrites).
    /// A missing/corrupt file only prints a one-line warning; nothing is thrown and startup is unaffected.</summary>
    public static void LoadExternal(string gameRoot, string code)
    {
        if (!IsSafeCode(code)) { Console.WriteLine(L("[语言] 非法语言代码: {0}", code)); return; }
        code = code.Trim().ToLowerInvariant();
        if (!TryRead(gameRoot, code, out var map, out _, out var problem))
        {
            var f = FileOf(gameRoot, code);
            if (f.Length > 0 && File.Exists(f)) Console.WriteLine(L("[语言] 语言包损坏，已跳过: {0} → {1}", f, problem));
            else Console.WriteLine(L("[语言] 找不到语言包: {0}", code));
            return;
        }
        Lang.AddTable(code, map);
        Console.WriteLine(L("[语言] 已加载 {0}（{1} 条译文）", code, map.Count));
    }

    /// <summary>Scans and loads every external language pack (called once at startup after Lang.Init).
    /// Returns quietly when there are none: this path runs on every startup, and having no packs installed should not spam the log.
    /// ★ Do not change Lang.Current here: the current language is decided by --lang / NTL_LANG / config.json; loading != switching.</summary>
    public static void LoadAllExternal(string gameRoot)
    {
        var root = Paths.LangRoot(gameRoot);
        if (!Directory.Exists(root)) return;
        var loaded = new List<string>();
        var total = 0;
        foreach (var f in Directory.GetFiles(root, "lang_*.json").OrderBy(x => x, StringComparer.Ordinal))
        {
            var code = CodeFromFileName(f);
            if (!IsSafeCode(code)) { Console.WriteLine(L("[语言] 非法语言代码: {0}", code)); continue; }
            code = code.ToLowerInvariant();
            if (!TryRead(gameRoot, code, out var map, out _, out var problem))
            {
                Console.WriteLine(L("[语言] 语言包损坏，已跳过: {0} → {1}", f, problem));
                continue;
            }
            Lang.AddTable(code, map);
            loaded.Add(code);
            total += map.Count;
        }
        if (loaded.Count > 0)
            Console.WriteLine(L("[语言] 已加载 {0} 个外部语言包: {1}（共 {2} 条译文）", loaded.Count, string.Join(", ", loaded), total));
    }

    /// <summary>Prints the language list (--lang-list): code / display name / built-in or external / loaded or not.</summary>
    public static void PrintList(string gameRoot)
    {
        var codes = Available(gameRoot);
        var external = codes.Count(c => !BuiltIn.Contains(c, StringComparer.OrdinalIgnoreCase));
        Console.WriteLine(L("===== 语言包 ====="));
        foreach (var c in codes)
        {
            var mark = c.Equals(Lang.Current, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
            var builtin = BuiltIn.Contains(c, StringComparer.OrdinalIgnoreCase);
            var state = builtin ? L("内置") : (Lang.HasTable(c) ? L("外部（已加载）") : L("外部（未加载）"));
            Console.WriteLine($"  {mark} {c,-8} {DisplayName(gameRoot, c),-18} {state}");
        }
        Console.WriteLine(L("  当前语言: {0}（--lang / NTL_LANG / config.json 的 lang 决定）", Lang.Current));
        Console.WriteLine(L("  共 {0} 种语言（内置 {1}，外部 {2}）", codes.Count, codes.Count - external, external));
        Console.WriteLine(L("  外部语言包目录: {0}", Paths.LangRoot(gameRoot)));
        Coverage(gameRoot);   // Follow the list immediately with coverage (one line per language, easy to grep and aggregate)
    }

    /// <summary>Coverage: prints "language / total keys / translated / missing / coverage%" per selectable language.
    /// Passing code limits the count to that language; otherwise every language in Available is covered.
    /// Returns the **number of languages below 100%** (0 = all complete; with zero keys overall it counts as 100% to avoid division by zero).
    /// An invalid code prints an error and returns 1 -- the CLI uses this return value directly as the exit code (0 = all languages at 100%).</summary>
    public static int Coverage(string gameRoot, string? code = null)
    {
        var keys = Lang.Keys.ToList();
        var gml = GmlKeys(gameRoot);          // The zh source text from the in-game GML tables (that is what language-pack keys are)
        // External packs key on the "Chinese source text" => pure-ASCII entries (Mod / ID / OK ...) cannot be shipped in a pack,
        // so counting them as "missing" would be a fake gap that never closes. External languages are always measured over the **translatable subset** (keys containing Chinese);
        // built-in zh/en are compile-time tables and are still measured over the full set.
        var keysX = keys.Where(HasCjk).ToList();
        var gmlX = gml.Where(HasCjk).ToList();
        var codes = new List<string>();
        if (!string.IsNullOrWhiteSpace(code))
        {
            if (!IsSafeCode(code)) { Console.WriteLine(L("[语言] 非法语言代码: {0}", code)); return 1; }
            codes.Add(code.Trim().ToLowerInvariant());
        }
        else codes = Available(gameRoot);

        Console.WriteLine(L("===== 语言覆盖率 ====="));
        Console.WriteLine(L("  词条总数: {0}（当前语言 {1}）", keys.Count, Lang.Current));
        if (gml.Count > 0) Console.WriteLine(L("  游戏内词条: {0} 条（api/ 的 zh 表）", gml.Count));
        var incomplete = 0;
        foreach (var c in codes)
        {
            EnsureTable(gameRoot, c);   // If a pack exists on disk, load it first (idempotent, silent); otherwise we would be measuring an empty "never loaded" table
            var builtin = BuiltIn.Contains(c, StringComparer.OrdinalIgnoreCase);
            var pool = builtin ? keys : keysX;                  // External languages only look at the translatable subset
            var translated = pool.Count(k => Lang.Has(c, k));
            var missing = pool.Count - translated;
            var pct = pool.Count == 0 ? 100.0 : translated * 100.0 / pool.Count;
            Console.WriteLine(L("[语言] {0}  总键 {1}  已译 {2}  缺失 {3}  覆盖率 {4}%", c, pool.Count, translated, missing, pct.ToString("0.0", CultureInfo.InvariantCulture)));
            var bad = missing > 0;
            // The GML side of built-in zh/en comes from GML's own _zh/_en tables; language packs do not take part, so it is not counted here
            if (gmlX.Count > 0 && !builtin)
            {
                var g2 = gmlX.Count(z => Lang.Has(c, z));
                var gp = g2 * 100.0 / gmlX.Count;
                Console.WriteLine(L("[语言] {0}  游戏内 总键 {1}  已译 {2}  缺失 {3}  覆盖率 {4}%", c, gmlX.Count, g2, gmlX.Count - g2, gp.ToString("0.0", CultureInfo.InvariantCulture)));
                if (g2 < gmlX.Count) bad = true;
            }
            if (bad) incomplete++;
        }
        if (codes.Count > 1) Console.WriteLine(L("  未达 100% 的语言: {0} 个", incomplete));
        return incomplete;
    }

    /// <summary>CJK test: only "Chinese source text" can be a language-pack key; pure-ASCII keys do not count.</summary>
    private static bool HasCjk(string s)
    {
        foreach (var ch in s)
            if ((ch >= 0x3400 && ch <= 0x9fff) || (ch >= 0xf900 && ch <= 0xfaff) ||
                (ch >= 0x3000 && ch <= 0x303f) || (ch >= 0xff00 && ch <= 0xffef)) return true;
        return false;
    }

    /// <summary>The Chinese source text (_zh values) of the in-game GML text tables. Language packs key on the "Chinese source text",
    /// so this set is the full to-translate universe on the **game side** (a separate domain from the C# side's <see cref="Lang.Keys"/>; counting them apart keeps the two from polluting each other).
    /// Only the two tables under api/ are read; a missing directory (e.g. an exe-only install) yields an empty list.</summary>
    public static List<string> GmlKeys(string gameRoot)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var api = Path.Combine(Paths.NeutraledRoot(gameRoot), "api");
        foreach (var name in new[] { "ntl_i18n_init.gml", "ntl_i18n_out.gml" })
        {
            var f = Path.Combine(api, name);
            if (!File.Exists(f)) continue;
            try
            {
                foreach (var line in File.ReadLines(f))
                {
                    if (!line.Contains("ds_map_add(_zh")) continue;
                    int i = line.IndexOf('"');
                    if (i < 0 || ReadGmlString(line, ref i) == null) continue;   // key
                    i = line.IndexOf('"', i);
                    if (i < 0) continue;
                    var v = ReadGmlString(line, ref i);                          // value = the Chinese source text
                    if (!string.IsNullOrEmpty(v) && seen.Add(v!)) list.Add(v!);
                }
            }
            catch (Exception ex) { Console.WriteLine(L("[语言] 读取 GML 表失败: {0}", ex.Message)); }
        }
        return list;
    }

    /// <summary>Reads a GML string literal starting at the opening quote pointed to by <paramref name="i"/> and, on success, moves i past the closing quote.
    /// Only the \" \\ \n \t \r escapes are handled (those are the ones GML source uses).</summary>
    private static string? ReadGmlString(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '"') return null;
        var sb = new StringBuilder();
        for (i++; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                i++;
                sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '"' => '"', '\\' => '\\', var e => e });
                continue;
            }
            if (c == '"') { i++; return sb.ToString(); }
            sb.Append(c);
        }
        return null;
    }

    /// <summary>Exports a translation template: { "code": ..., "name": ..., "map": { "<Chinese key>": "" }, "hint": { "<Chinese key>": "<English reference>" } }.
    /// Translators only fill in the values in map; saving the filled file as lang_&lt;code&gt;.json makes it take effect (empty values are dropped by LoadExternal, so nothing shows up blank).
    /// Returns the number of exported keys; 0 on failure.</summary>
    public static int ExportTemplate(string gameRoot, string code, string outPath)
    {
        if (!IsSafeCode(code)) { Console.WriteLine(L("[语言] 非法语言代码: {0}", code)); return 0; }
        code = code.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(outPath)) { Console.WriteLine(L("[语言] 导出失败：没有给出输出路径")); return 0; }
        var keys = Lang.Keys.ToList();
        var map = new JsonObject();
        var hint = new JsonObject();
        foreach (var k in keys)
        {
            map[k] = "";
            hint[k] = Lang.Has("en", k) ? Lang.Get("en", k) : "";   // Leave it empty without an English reference; never stuff Chinese into hint to fool the translator
        }
        var name = "";
        if (TryRead(gameRoot, code, out _, out var nm, out _)) name = nm;
        var obj = new JsonObject
        {
            ["schema"] = 1,
            ["code"] = code,
            ["name"] = name,
            ["map"] = map,
            ["hint"] = hint
        };
        try
        {
            var full = Path.GetFullPath(outPath);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            Paths.SafeWrite(full, obj.ToJsonString(Indented));
        }
        catch (Exception ex) { Console.WriteLine(L("[语言] 导出失败: {0}", ex.Message)); return 0; }
        Console.WriteLine(L("[语言] 已导出待译模板: {0}（{1} 条键）", outPath, keys.Count));
        return keys.Count;
    }

    /// <summary>Switches language: validate the code -> load the table -> Lang.SetCode -> write lang into config.json (reused on the next start).
    /// Return codes: 0 success, 1 failure (no pack for the code), 2 invalid code.</summary>
    public static int Use(string gameRoot, string code)
    {
        if (!IsSafeCode(code)) { Console.WriteLine(L("[语言] 非法语言代码: {0}", code)); return 2; }
        code = code.Trim().ToLowerInvariant();
        var f = FileOf(gameRoot, code);
        if (!BuiltIn.Contains(code, StringComparer.OrdinalIgnoreCase) && (f.Length == 0 || !File.Exists(f)))
        { Console.WriteLine(L("[语言] 找不到语言包: {0}", code)); return 1; }
        if (!BuiltIn.Contains(code, StringComparer.OrdinalIgnoreCase) && !Lang.HasTable(code))
        {
            if (TryRead(gameRoot, code, out var map, out _, out _)) Lang.AddTable(code, map);
        }
        Lang.SetCode(code);
        ConfigFile.Set(gameRoot, "lang", JsonValue.Create(Lang.Current));
        Console.WriteLine(L("[语言] 已切换语言: {0}", Lang.Current));
        return 0;
    }

    /// <summary>lang_ja.json -> ja (returns an empty string when unrecognized).</summary>
    private static string CodeFromFileName(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        const string prefix = "lang_";
        if (name.Length <= prefix.Length || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
        return name.Substring(prefix.Length);
    }

    /// <summary>If a pack exists on disk, load it first (idempotent, silent): coverage measures "language packs on disk", not "packs loaded by this process".</summary>
    private static void EnsureTable(string gameRoot, string code)
    {
        if (BuiltIn.Contains(code, StringComparer.OrdinalIgnoreCase)) return;
        if (!IsSafeCode(code)) return;
        if (Lang.HasTable(code)) return;
        if (TryRead(gameRoot, code, out var map, out _, out _, quiet: true)) Lang.AddTable(code, map);
    }

    /// <summary>Reads a language pack. On success returns a "Chinese key -> translation" table (empty translations and untranslated placeholders whose value equals the key are filtered out).
    /// On failure problem holds the reason; quiet=true suppresses printing (list/coverage queries should not spam warnings).</summary>
    private static bool TryRead(string gameRoot, string code, out Dictionary<string, string> map, out string name, out string problem, bool quiet = false)
    {
        map = new Dictionary<string, string>(StringComparer.Ordinal);
        name = "";
        var path = FileOf(gameRoot, code);
        if (path.Length == 0 || !File.Exists(path))
        {
            problem = L("[语言] 找不到语言包: {0}", code);
            return false;
        }
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (obj == null) { problem = L("JSON 根不是对象"); return false; }
            name = obj["name"]?.GetValue<string>() ?? "";
            var inner = obj["code"]?.GetValue<string>() ?? "";
            if (inner.Length > 0 && !inner.Equals(code, StringComparison.OrdinalIgnoreCase) && !quiet)
                Console.WriteLine(L("[语言] {0} 里的 code 字段是 {1}，与文件名不一致（以文件名为准）", Path.GetFileName(path), inner));
            var m = obj["map"] as JsonObject;
            if (m == null) { problem = L("缺少 map 对象"); return false; }
            foreach (var kv in m)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                var v = kv.Value is JsonValue jv && jv.TryGetValue<string>(out var sv) ? sv : kv.Value?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(v)) continue;   // Drop empty translations: keeping them shows blank text in the UI
                // A value == the Chinese key is always **kept**: in Japanese / Traditional Chinese many entries are naturally identical in form to Simplified (the words for warning, note, operation, location, transparency, ...),
            // that is "explicitly translated to the same form", not "untranslated"; dropping them makes coverage report a fake gap that never closes, and wrongly kills Traditional Chinese packs.
            // Genuinely untranslated entries left in the pack just show the Chinese source text, exactly like the fallback, so they do no harm.
                map[kv.Key] = v;
            }
            problem = "";
            return true;
        }
        catch (Exception ex)
        {
            problem = ex.Message;   // Includes the JSON syntax error position; showing it to the user beats swallowing it
            return false;
        }
    }
}
