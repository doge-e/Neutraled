using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Theme: one named palette (plus optional fonts) shared by the GUI / Studio / web UI / in-game console.
/// Conventions:
///   · colors are always written as "#RRGGBB" strings -- the GUI uses them directly as CSS variables and humans can read them at a glance;
///   · the GML side does not read this file: it reads console-theme.json produced by ApplyToGameConsole (which also carries precomputed BGR integers);
///   · fields must carry [JsonInclude]: Paths.Json does not enable IncludeFields, so public fields alone are not serialized (properties only);
///   · external themes live in &lt;game root&gt;/Neutraled/themes/&lt;id&gt;.json, and the **file name is authoritative** (the id field inside the file plays no part in addressing).</summary>
public sealed class Theme
{
    [JsonInclude, JsonPropertyName("id")] public string Id = "";
    [JsonInclude, JsonPropertyName("name")] public string Name = "";
    [JsonInclude, JsonPropertyName("author")] public string Author = "";
    [JsonInclude, JsonPropertyName("description")] public string Description = "";
    [JsonInclude, JsonPropertyName("colors")] public Dictionary<string, string> Colors = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>null = use the UI default font (the GUI reads theme_font from config.json).</summary>
    [JsonInclude, JsonPropertyName("fontFamily")] public string? FontFamily;
    /// <summary>null = use the UI default font size (the GUI reads theme_font_size from config.json).</summary>
    [JsonInclude, JsonPropertyName("fontSize")] public int? FontSize;
    /// <summary>Built-in theme marker. **Not written to theme files** (persisting goes through a hand-built ToNode without this key),
    /// but reflection serialization must include it: WebUi's Obj() goes through SerializeToNode and the web side uses builtIn to tell built-in from external.
    /// After deserialization Load/ScanExternal always force it back to false -- an external file writing "builtIn": true cannot impersonate a built-in.</summary>
    [JsonInclude, JsonPropertyName("builtIn")] public bool BuiltIn;
}

/// <summary>Theme management: 4 built-in themes plus themes/*.json extensions.
/// Every output line starts with [theme] (human-readable and directly greppable).
/// Exit code convention (Use / Import): 0 = success, 1 = failure, 2 = invalid argument (bad id).</summary>
public static class Themes
{
    /// <summary>Default theme id (used when config.json has no theme key, or the key does not resolve to a theme).</summary>
    public const string DefaultId = "dark";

    /// <summary>Color keys an external theme must provide (the order is the documented order; export/persist sort by it).
    /// The semantics map one-to-one onto the color picks in console drawing (api/ntl_console_draw.gml):
    ///   bg panel background / panel content background / fg body text / dim secondary text / border separator line
    ///   accent headings and emphasis / highlight "==" highlighted lines / selection filtering and selected rows
    ///   ok input line and success / warn [warning] / error [error]</summary>
    public static readonly string[] ColorKeys =
        { "bg", "panel", "fg", "dim", "border", "accent", "highlight", "selection", "ok", "warn", "error" };

    /// <summary>Indented JSON options: Paths.Json does not enable WriteIndented, but theme files are for people (and translators) to read/edit, so they must be indented.</summary>
    private static readonly JsonSerializerOptions Indented = new(Paths.Json) { WriteIndented = true };

    /// <summary>External theme directory (Neutraled/themes).</summary>
    public static string Root(string gameRoot) => Paths.ThemesRoot(gameRoot);

    /// <summary>Palette file read by the in-game console (Neutraled/console-theme.json).</summary>
    public static string ConsoleThemePath(string gameRoot) => Path.Combine(Paths.NeutraledRoot(gameRoot), "console-theme.json");

    /// <summary>External theme file path. Returns an empty string for an invalid id (**never builds an out-of-bounds path**).</summary>
    public static string FileOf(string gameRoot, string id) => IsSafeId(id) ? Path.Combine(Root(gameRoot), id + ".json") : "";

    /// <summary>Whether a theme id is safe: only letters/digits/dot/underscore/hyphen, and no "..".
    /// A theme id becomes a file name directly, so ../ and illegal characters must be blocked (otherwise a JSON file could write outside Neutraled).</summary>
    public static bool IsSafeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Length > 64) return false;
        if (id == "." || id == ".." || id.Contains("..")) return false;
        foreach (var c in id)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                     || c == '.' || c == '_' || c == '-' || (c > 127 && char.IsLetterOrDigit(c));
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>Built-in themes (defined in code, always available; an external file with the same id overrides one).</summary>
    private static List<Theme> BuiltIns() => new()
    {
        Make("dark", "深色（默认）", "Neutraled 默认深色配色（黑底蓝调，久看不累）", new()
        {
            ["bg"] = "#101014", ["panel"] = "#16161e", ["fg"] = "#e6e6e6", ["dim"] = "#8a8a96",
            ["border"] = "#2a2a38", ["accent"] = "#4fc3f7", ["highlight"] = "#ffd54f", ["selection"] = "#2f5fd0",
            ["ok"] = "#7ee081", ["warn"] = "#ffb74d", ["error"] = "#ff6b6b"
        }),
        Make("light", "浅色", "白底深字，适合白天或投影", new()
        {
            ["bg"] = "#f5f5f7", ["panel"] = "#ffffff", ["fg"] = "#1c1c22", ["dim"] = "#6b6b78",
            ["border"] = "#d0d0d8", ["accent"] = "#0b63c5", ["highlight"] = "#e6a700", ["selection"] = "#bcd7ff",
            ["ok"] = "#2e7d32", ["warn"] = "#b26a00", ["error"] = "#c62828"
        }),
        Make("high-contrast", "高对比度（无障碍）", "纯黑底纯白字，为低视力与色觉障碍用户准备", new()
        {
            ["bg"] = "#000000", ["panel"] = "#000000", ["fg"] = "#ffffff", ["dim"] = "#c0c0c0",
            ["border"] = "#ffffff", ["accent"] = "#00e5ff", ["highlight"] = "#ffff00", ["selection"] = "#0050d0",
            ["ok"] = "#00ff00", ["warn"] = "#ffaa00", ["error"] = "#ff0000"
        }),
        Make("classic-deltarune", "经典 DELTARUNE", "贴近 DELTARUNE 原作的纯黑底白字与紫蓝强调色", new()
        {
            ["bg"] = "#000000", ["panel"] = "#101010", ["fg"] = "#ffffff", ["dim"] = "#a0a0a0",
            ["border"] = "#555555", ["accent"] = "#c0a0ff", ["highlight"] = "#ffff80", ["selection"] = "#404080",
            ["ok"] = "#80ff80", ["warn"] = "#ffcc44", ["error"] = "#ff5555"
        })
    };

    private static Theme Make(string id, string name, string desc, Dictionary<string, string> colors) => new()
    {
        Id = id, Name = name, Author = "Neutraled", Description = desc, Colors = colors, BuiltIn = true
    };

    /// <summary>Normalizes the color table to OrdinalIgnoreCase (STJ deserialization creates a new dictionary and loses the comparer we set).
    /// It also preserves persisted keys as-is: extra color keys in an external theme are not lost and come back unchanged on export.</summary>
    private static void Normalize(Theme t)
    {
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in t.Colors) if (!string.IsNullOrWhiteSpace(kv.Key)) copy[kv.Key.Trim()] = kv.Value ?? "";
        t.Colors = copy;
    }

    /// <summary>Reads every *.json in the external theme directory (corrupt ones are skipped after a warning; one bad file must never destroy the whole list).</summary>
    private static List<Theme> ScanExternal(string gameRoot)
    {
        var list = new List<Theme>();
        var root = Root(gameRoot);
        if (!Directory.Exists(root)) return list;
        foreach (var f in Directory.GetFiles(root, "*.json").OrderBy(x => x, StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(f);
            if (!IsSafeId(id)) { Console.WriteLine(L("[主题] 非法主题 id: {0}（只允许字母、数字、点、下划线与短横线）", id)); continue; }
            try
            {
                var t = JsonSerializer.Deserialize<Theme>(File.ReadAllText(f), Paths.Json);
                if (t == null) continue;
                t.Id = id;                 // The file name is authoritative: the id field inside the file is just a note, so addressing does not drift when the two disagree
                t.BuiltIn = false;
                Normalize(t);
                list.Add(t);
            }
            catch (Exception ex) { Console.WriteLine(L("[主题] 文件损坏，已跳过: {0} → {1}", f, ex.Message)); }
        }
        return list;
    }

    /// <summary>All themes: built-ins (in definition order, dark first) plus external ones (sorted by id). With the same id the external theme overrides the built-in.</summary>
    public static List<Theme> List(string gameRoot)
    {
        var ext = ScanExternal(gameRoot);
        var byId = new Dictionary<string, Theme>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in ext) byId[t.Id] = t;
        var list = new List<Theme>();
        foreach (var b in BuiltIns()) if (!byId.ContainsKey(b.Id)) list.Add(b);
        list.AddRange(ext.OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>Gets a theme (external first, then built-in); returns null when not found or the id is invalid.</summary>
    public static Theme? Load(string gameRoot, string id)
    {
        if (!IsSafeId(id)) return null;
        var f = FileOf(gameRoot, id);
        if (f.Length > 0 && File.Exists(f))
        {
            try
            {
                var t = JsonSerializer.Deserialize<Theme>(File.ReadAllText(f), Paths.Json);
                if (t != null)
                {
                    t.Id = id;             // The caller-supplied file name is authoritative (see the ScanExternal comment)
                    t.BuiltIn = false;
                    Normalize(t);
                    return t;
                }
            }
            catch { /* Treat a bad file as absent: the caller falls back to a built-in or reports "theme not found", rather than throwing and interrupting the CLI */ }
        }
        foreach (var b in BuiltIns()) if (b.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) return b;
        return null;
    }

    /// <summary>Current theme id: reads theme from config.json; falls back to "dark" when missing or pointing at a nonexistent theme (a hand-broken config never leaves the UI without colors).</summary>
    public static string ActiveId(string gameRoot)
    {
        var id = ConfigFile.GetString(gameRoot, "theme");
        if (string.IsNullOrWhiteSpace(id)) return DefaultId;
        id = id.Trim();
        return Load(gameRoot, id) != null ? id : DefaultId;
    }

    /// <summary>Switches theme: writes config.json (theme / theme_font / theme_font_size) and generates console-theme.json.
    /// Return codes: 0 success, 1 failure (theme not found / cannot write), 2 invalid id.</summary>
    public static int Use(string gameRoot, string id)
    {
        if (!IsSafeId(id)) { Console.WriteLine(L("[主题] 非法主题 id: {0}（只允许字母、数字、点、下划线与短横线）", id)); return 2; }
        var t = Load(gameRoot, id);
        if (t == null) { Console.WriteLine(L("[主题] 找不到主题: {0}", id)); return 1; }
        // One read-modify-write: the GUI can recolor immediately by reading config.json, without parsing theme files itself (unknown keys are preserved)
        ConfigFile.SetMany(gameRoot, new Dictionary<string, JsonNode?>
        {
            ["theme"] = JsonValue.Create(t.Id),
            ["theme_font"] = string.IsNullOrWhiteSpace(t.FontFamily) ? null : JsonValue.Create(t.FontFamily),
            ["theme_font_size"] = t.FontSize.HasValue ? JsonValue.Create(t.FontSize.Value) : null
        });
        AppDomain.CurrentDomain.SetData("Neutraled.Theme", t.Id);   // Available in-process (WebUi/Studio) without re-reading the config
        ApplyToGameConsole(gameRoot, t.Id);
        Console.WriteLine(L("[主题] 已切换到 {0}（{1}）", t.Id, L(t.Name)));
        return 0;
    }

    /// <summary>Serializes a theme to single-file JSON text (can be sent to others and Import takes it back verbatim). Returns an empty string when the theme is missing.</summary>
    public static string Export(string gameRoot, string id)
    {
        var t = Load(gameRoot, id);
        if (t == null) { Console.WriteLine(L("[主题] 找不到主题: {0}", id)); return ""; }
        return ToNode(t).ToJsonString(Indented);
    }

    /// <summary>Imports theme JSON (persisted only after the id and all required color keys validate).
    /// When a theme with the same name exists (built-ins included) it is overwritten only with overwrite=true.
    /// Return codes: 0 success, 1 failure (parse error / missing key / already exists without --force / cannot write).</summary>
    public static int Import(string gameRoot, string json, bool overwrite = false)
    {
        Theme? t;
        try { t = JsonSerializer.Deserialize<Theme>(json, Paths.Json); }
        catch (Exception ex) { Console.WriteLine(L("[主题] 导入失败：JSON 解析错误 → {0}", ex.Message)); return 1; }
        if (t == null) { Console.WriteLine(L("[主题] 导入失败：内容为空")); return 1; }
        Normalize(t);
        if (string.IsNullOrWhiteSpace(t.Id)) { Console.WriteLine(L("[主题] 导入失败：缺少 id 字段")); return 1; }
        if (!IsSafeId(t.Id)) { Console.WriteLine(L("[主题] 非法主题 id: {0}（只允许字母、数字、点、下划线与短横线）", t.Id)); return 1; }
        var missing = ColorKeys.Where(k => !t.Colors.ContainsKey(k) || string.IsNullOrWhiteSpace(t.Colors[k])).ToList();
        if (missing.Count > 0) { Console.WriteLine(L("[主题] 导入失败：缺少必需颜色键 {0}", string.Join(", ", missing))); return 1; }
        var unknown = t.Colors.Keys.Where(k => !ColorKeys.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0) Console.WriteLine(L("[主题] 忽略未知颜色键: {0}", string.Join(", ", unknown)));

        var path = FileOf(gameRoot, t.Id);
        var exists = File.Exists(path) || BuiltIns().Any(b => b.Id.Equals(t.Id, StringComparison.OrdinalIgnoreCase));
        if (exists && !overwrite) { Console.WriteLine(L("[主题] 已存在同名主题: {0}（加 --force 覆盖）", t.Id)); return 1; }
        if (!Write(gameRoot, path, t)) return 1;
        Console.WriteLine(L("[主题] 已导入: {0}（{1}）", t.Id, string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name));
        return 0;
    }

    /// <summary>Generates the in-game console palette file (the GML side reads it in ntl_console_draw to recolor).
    /// Besides the "#RRGGBB" strings it also provides colors_bgr: GM colors are BGR integers (make_colour_rgb(r,g,b) = b*65536+g*256+r),
    /// GML has no built-in hex parser; providing it precomputed lets the game side do a single variable_struct_get instead of parsing by hand.
    /// Returns the written path; an empty string when the theme is missing or writing fails.</summary>
    public static string ApplyToGameConsole(string gameRoot, string id)
    {
        var t = Load(gameRoot, id);
        if (t == null) { Console.WriteLine(L("[主题] 找不到主题: {0}", id)); return ""; }
        var colors = new JsonObject();
        var bgr = new JsonObject();
        foreach (var k in ColorKeys)
        {
            var hex = t.Colors.TryGetValue(k, out var v) ? v : "";
            colors[k] = hex;
            var n = HexToBgr(hex);
            if (n >= 0) bgr[k] = n;
        }
        var obj = new JsonObject
        {
            ["schema"] = 1,
            ["id"] = t.Id,
            ["name"] = L(t.Name),        // The console title bar shows the theme name; here it is provided in the current language
            ["colors"] = colors,
            ["colors_bgr"] = bgr
        };
        if (!string.IsNullOrWhiteSpace(t.FontFamily)) obj["fontFamily"] = t.FontFamily;
        if (t.FontSize.HasValue) obj["fontSize"] = t.FontSize.Value;
        var path = ConsoleThemePath(gameRoot);
        try
        {
            Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot));
            Paths.SafeWrite(path, obj.ToJsonString(Indented));
        }
        catch (Exception ex) { Console.WriteLine(L("[主题] 写出失败: {0}", ex.Message)); return ""; }
        Console.WriteLine(L("[主题] 已写出控制台配色: {0}", path));
        return path;
    }

    /// <summary>Prints the theme list (--theme-list). The active theme's line starts with *.</summary>
    public static void PrintList(string gameRoot)
    {
        var themes = List(gameRoot);
        var active = ActiveId(gameRoot);
        Console.WriteLine(L("===== 主题 ====="));
        if (themes.Count == 0) { Console.WriteLine(L("  （无）")); return; }
        foreach (var t in themes)
        {
            var mark = t.Id.Equals(active, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
            // Compute first, then interpolate: a string literal inside an interpolation hole is legal, but this project cannot be compiled locally, so stay conservative
            var name = L(t.Name);
            var kind = L(t.BuiltIn ? "内置" : "外部");
            Console.WriteLine($"  {mark} {t.Id,-20} {name,-20} {kind}");
        }
        Console.WriteLine(L("  共 {0} 个主题（内置 {1}，外部 {2}）", themes.Count, themes.Count(x => x.BuiltIn), themes.Count(x => !x.BuiltIn)));
        Console.WriteLine(L("  活动主题: {0}", active));
        Console.WriteLine(L("  外部主题目录: {0}", Root(gameRoot)));
    }

    /// <summary>Theme id from the current process's most recent Use (null if none; WebUi/Studio avoid re-reading the config in-process).</summary>
    public static string? CurrentInProcess() => AppDomain.CurrentDomain.GetData("Neutraled.Theme") as string;

    /// <summary>Theme -> JsonObject for persisting (required keys first in ColorKeys order, extra keys follow unchanged).</summary>
    private static JsonObject ToNode(Theme t)
    {
        var obj = new JsonObject
        {
            ["schema"] = 1,
            ["id"] = t.Id,
            ["name"] = t.Name,
            ["author"] = t.Author,
            ["description"] = t.Description
        };
        var colors = new JsonObject();
        foreach (var k in ColorKeys) if (t.Colors.TryGetValue(k, out var v)) colors[k] = v;
        foreach (var kv in t.Colors) if (!ColorKeys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)) colors[kv.Key] = kv.Value;
        obj["colors"] = colors;
        if (!string.IsNullOrWhiteSpace(t.FontFamily)) obj["fontFamily"] = t.FontFamily;
        if (t.FontSize.HasValue) obj["fontSize"] = t.FontSize.Value;
        return obj;
    }

    private static bool Write(string gameRoot, string path, Theme t)
    {
        try
        {
            var full = Path.GetFullPath(path);
            // Prefix check: no matter where the id came from, writes stay inside themes/ (IsSafeId already blocks once; this is the second gate)
            var rootFull = Path.GetFullPath(Root(gameRoot)) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            { Console.WriteLine(L("[主题] 拒绝写入主题目录之外的路径: {0}", full)); return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            Paths.SafeWrite(full, ToNode(t).ToJsonString(Indented));
            return true;
        }
        catch (Exception ex) { Console.WriteLine(L("[主题] 写入失败: {0}", ex.Message)); return false; }
    }

    /// <summary>"#RRGGBB" / "#RGB" / "RRGGBB" -> GameMaker's BGR integer (0xBBGGRR); returns -1 when invalid.
    /// ★ Do not copy CSS's RGB order: GM's make_colour_rgb(r,g,b) returns b*65536+g*256+r; reversing it swaps red and blue.</summary>
    private static int HexToBgr(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return -1;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
        if (s.Length != 6) return -1;
        if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return -1;
        var r = (rgb >> 16) & 0xFF;
        var g = (rgb >> 8) & 0xFF;
        var b = rgb & 0xFF;
        return (b << 16) | (g << 8) | r;
    }
}
