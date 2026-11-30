using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// Startup convenience settings: remember "which chapter opens by default", and decide which data.win a double-click / argument-less launch opens.
/// The settings file lives in %LOCALAPPDATA%\DRMapEditor\settings.json, the same directory as the recent-files list (so the game directory is not polluted).
/// Resolution order: explicitly set chapter -> most recently opened file -> chapter1 (then the other chapters in turn / the vanilla baseline).
/// </summary>
public sealed class StartupSettings
{
    public const int MinChapter = 1;
    public const int MaxChapter = 5;
    public const string AutoChapter = "auto";

    /// <summary>auto or chapter1..chapter5.</summary>
    public string DefaultChapter { get; set; } = AutoChapter;

    /// <summary>Sort the room list on the left by "linear story flow" (side rooms right after their mainline room, test/legacy rooms into the bottom group).</summary>
    public bool SortRoomsByFlow { get; set; } = true;

    /// <summary>Regenerate the Neutraled mod automatically when a document is saved (dialogue/battle/cutscene/text rewrites no longer need a manual Generate click).</summary>
    public bool AutoGenerateMod { get; set; } = true;

    /// <summary>Editor UI language: "zh" (default) or "en". Only presentation text is affected; file formats are language-neutral.</summary>
    public string Language { get; set; } = "zh";

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DRMapEditor", "settings.json");

    private static readonly JsonDocumentOptions JsonOpts = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static StartupSettings Load(string? file = null)
    {
        file ??= DefaultFile;
        var s = new StartupSettings();
        try
        {
            if (File.Exists(file))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file), JsonOpts);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("defaultChapter", out var v) && v.ValueKind == JsonValueKind.String)
                        s.DefaultChapter = NormalizeChapter(v.GetString());
                    if (doc.RootElement.TryGetProperty("sortRoomsByFlow", out var sf)
                        && (sf.ValueKind == JsonValueKind.True || sf.ValueKind == JsonValueKind.False))
                        s.SortRoomsByFlow = sf.GetBoolean();
                    if (doc.RootElement.TryGetProperty("autoGenerateMod", out var ag)
                        && (ag.ValueKind == JsonValueKind.True || ag.ValueKind == JsonValueKind.False))
                        s.AutoGenerateMod = ag.GetBoolean();
                    if (doc.RootElement.TryGetProperty("language", out var lg) && lg.ValueKind == JsonValueKind.String)
                        s.Language = NormalizeLanguage(lg.GetString());
                }
            }
        }
        catch
        {
            // A bad settings file is treated as defaults; saving rewrites it wholesale (with a .bad backup).
        }
        s.DefaultChapter = NormalizeChapter(s.DefaultChapter);
        return s;
    }

    /// <summary>Save; a bad file is first backed up as settings.json.bad-<timestamp>, then atomically replaced.</summary>
    public void Save(string? file = null)
    {
        file ??= DefaultFile;
        DefaultChapter = NormalizeChapter(DefaultChapter);
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(file) && !LooksLikeJson(file))
        {
            try { File.Move(file, file + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
        }
        string json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["defaultChapter"] = DefaultChapter,
            ["sortRoomsByFlow"] = SortRoomsByFlow,
            ["autoGenerateMod"] = AutoGenerateMod,
            ["language"] = NormalizeLanguage(Language),
            ["updated"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + Environment.NewLine;
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, file, true);
    }

    private static bool LooksLikeJson(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file), JsonOpts);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch { return false; }
    }

    /// <summary>Only "en" selects English; anything else (including a missing value) falls back to the built-in Chinese default.</summary>
    public static string NormalizeLanguage(string? raw)
        => string.Equals(raw?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";

    public static string NormalizeChapter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return AutoChapter;
        var t = raw.Trim().ToLowerInvariant();
        if (t == AutoChapter || t == "default" || t == "last") return AutoChapter;
        if (t.StartsWith("chapter", StringComparison.Ordinal)) t = t["chapter".Length..];
        if (t.StartsWith('_')) t = t[1..];
        return int.TryParse(t, out int n) && n >= MinChapter && n <= MaxChapter ? "chapter" + n : AutoChapter;
    }

    public static int ChapterNumber(string? normalized)
    {
        var t = NormalizeChapter(normalized);
        return t == AutoChapter ? 0 : int.Parse(t["chapter".Length..]);
    }

    public static string Describe(string? normalized)
    {
        int n = ChapterNumber(normalized);
        return n == 0 ? "Auto (most recent first, then chapter1)" : "Chapter " + n;
    }

    public static string LivePath(string gameRoot, int chapter) =>
        Path.Combine(gameRoot, "chapter" + chapter + "_windows", "data.win");

    public static string BaselinePath(string gameRoot, int chapter) =>
        Path.Combine(gameRoot, "backup", "chapter" + chapter + "_windows", "data.win");

    public sealed record TargetInfo(string Path, bool FromDefault, string Source, int Chapter, bool IsBaseline);

    /// <summary>
    /// Resolves the startup target. Modifies no files; only looks on disk.
    /// </summary>
    public static TargetInfo ResolveTarget(string? gameRoot, string? recentPath, string? settingsFile = null)
    {
        var settings = Load(settingsFile);
        int preferred = ChapterNumber(settings.DefaultChapter);
        var notes = new List<string>();
        if (preferred > 0)
        {
            var p = LivePath(gameRoot ?? "", preferred);
            if (File.Exists(p)) return new TargetInfo(p, true, "Default chapter: Chapter " + preferred, preferred, false);
            var b = BaselinePath(gameRoot ?? "", preferred);
            if (File.Exists(b)) return new TargetInfo(b, true, "Default chapter: Chapter " + preferred + " (vanilla baseline, read-only)", preferred, true);
            notes.Add("Chapter " + preferred + " data file does not exist");
        }
        if (!string.IsNullOrWhiteSpace(recentPath) && File.Exists(recentPath))
        {
            int rc = GuessChapter(recentPath!);
            return new TargetInfo(recentPath!, false, "Most recent" + (notes.Count > 0 ? " (" + string.Join("; ", notes) + ")" : ""), rc, IsBaselinePath(recentPath!));
        }
        var order = Enumerable.Range(MinChapter, MaxChapter).OrderBy(n => n == 1 ? 0 : n).ToList();
        foreach (int n in order)
        {
            var p = LivePath(gameRoot ?? "", n);
            if (File.Exists(p)) return new TargetInfo(p, true, "Auto: Chapter " + n + " (default)", n, false);
            var b = BaselinePath(gameRoot ?? "", n);
            if (File.Exists(b)) return new TargetInfo(b, true, "Auto: Chapter " + n + " (vanilla baseline, read-only)", n, true);
        }
        var fallback = LivePath(gameRoot ?? "", MinChapter);
        return new TargetInfo(fallback, true, "No chapter data found (falling back to Chapter 1; you will be prompted to open a file on startup)", MinChapter, false);
    }

    public static int GuessChapter(string path)
    {
        var m = System.Text.RegularExpressions.Regex.Match(path ?? "", @"chapter(\d+)_windows", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n >= MinChapter && n <= MaxChapter) return n;
        return 0;
    }

    public static bool IsBaselinePath(string path) =>
        (path ?? "").Replace('/', '\\').Contains(@"\backup\", StringComparison.OrdinalIgnoreCase);
}
