using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>
/// Where a data.win comes from. The order is the deploy order (vanilla -> baseline -> mod -> live):
/// a later layer overwrites an earlier one. Workspace is a copy outside the install (Save As target).
/// </summary>
public enum DataSourceKind
{
    Vanilla = 0,
    Baseline = 1,
    Mod = 2,
    Live = 3,
    Workspace = 4,
}

/// <summary>
/// One data.win that belongs to a project. The Id is built from the source kind plus the normalized path,
/// never from an array index, so a reload keeps the identity of the file it re-opened.
/// </summary>
public sealed record DataSource(
    string Id,
    DataSourceKind Kind,
    string DataPath,
    string ChapterSlug,
    string Label,
    int Layer)
{
    public string FileName => Path.GetFileName(DataPath);

    public bool IsLive => Kind == DataSourceKind.Live;
}

/// <summary>
/// Task 60: the project a data.win belongs to. One place derives the install root, the chapter and the data source
/// (vanilla / baseline / mod / live / working copy), so the editor and its dialogs stop probing the disk separately
/// with slightly different rules. It owns no UndertaleData: the caller's GameData stays the single owner
/// (ProjectContext only answers questions and never opens or disposes a data.win).
///
/// The class is deliberately read-only and side-effect free: everything is derived from paths plus File.Exists /
/// Directory.Exists, so tests can point it at a temporary install and nothing on the real machine leaks in.
/// The directory layout is not changed; FileRole stays the authority for save safety and Classify stays compatible.
/// </summary>
public sealed class ProjectContext
{
    /// <summary>Chapter slug when the path does not name a chapter (a working copy outside any install, a mod's data.win).</summary>
    public const string UnknownChapter = "unknown";

    private static readonly Regex ChapterDirPattern = new(
        @"^chapter(?<n>\d+)_(windows|linux|unix|macos)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Normalized install root, or null when the file is outside any detected install.</summary>
    public string? GameRoot { get; }

    /// <summary>The data.win this context was built for (full path, as opened).</summary>
    public string ActivePath { get; }

    /// <summary>"root" for the install's root data.win, "chapterN" for chapterN_*\data.win, otherwise <see cref="UnknownChapter"/>.</summary>
    public string ChapterSlug { get; }

    /// <summary>1-based chapter number when <see cref="ChapterSlug"/> is "chapterN".</summary>
    public int? ChapterNumber { get; }

    /// <summary>Save-safety role from <see cref="FileRole"/> (baseline stays read-only).</summary>
    public FileKind Role { get; }

    /// <summary>Layer of the active file.</summary>
    public DataSourceKind Kind { get; }

    /// <summary>The active file as a source record.</summary>
    public DataSource ActiveSource { get; }

    /// <summary>Every data.win discovered in the install, active file first. Never empty.</summary>
    public IReadOnlyList<DataSource> Sources { get; }

    private ProjectContext(
        string activePath,
        string? gameRoot,
        string chapterSlug,
        int? chapterNumber,
        FileKind role,
        DataSourceKind kind,
        DataSource activeSource,
        IReadOnlyList<DataSource> sources)
    {
        ActivePath = activePath;
        GameRoot = gameRoot;
        ChapterSlug = chapterSlug;
        ChapterNumber = chapterNumber;
        Role = role;
        Kind = kind;
        ActiveSource = activeSource;
        Sources = sources;
    }

    /// <summary>Builds the context for a data.win, deriving the install root from the file itself (same probe as FileRole).</summary>
    public static ProjectContext ForFile(string path) => ForFile(path, null);

    /// <summary>
    /// Builds the context for a data.win with an already known root (callers that probed once pass it in, so the
    /// probe does not run twice). A null root still derives it from the file - pass a root only to skip the probe.
    /// </summary>
    public static ProjectContext ForFile(string path, string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A data.win path is required", nameof(path));
        var full = Path.GetFullPath(path);
        var root = NormalizeRoot(gameRoot) ?? FileRole.FindGameRoot(full);
        var role = FileRole.Classify(full, root);
        var kind = KindFor(full, root);
        var slug = ChapterSlugFor(full);
        var active = new DataSource(SourceId(kind, full), kind, full, slug, LabelFor(kind, slug), LayerFor(kind));
        var sources = Discover(root, full, active);
        return new ProjectContext(full, root, slug, ChapterNumberFor(full), role, kind, active, sources);
    }

    /// <summary>True when <paramref name="path"/> is one of the sources of this project (same chapter or the active file).</summary>
    public DataSource? SourceFor(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full;
        try { full = Path.GetFullPath(path); } catch { return null; }
        foreach (var source in Sources)
        {
            if (string.Equals(source.DataPath, full, StringComparison.OrdinalIgnoreCase)) return source;
        }
        return null;
    }

    /// <summary>"root" / "chapterN" derived from the file's own directory, then its ancestors (backup\chapter1_windows\data.win).</summary>
    public static string ChapterSlugFor(string? path)
    {
        var number = ChapterNumberFor(path);
        if (number != null) return "chapter" + number.Value;
        if (IsRootDataWin(path)) return "root";
        return UnknownChapter;
    }

    /// <summary>1-based chapter number from chapterN_* in the path, or null (root data.win and unrelated copies).</summary>
    public static int? ChapterNumberFor(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        DirectoryInfo? dir;
        try { dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty); }
        catch { return null; }
        for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
        {
            var m = ChapterDirPattern.Match(dir.Name);
            if (m.Success && int.TryParse(m.Groups["n"].Value, out var n)) return n;
        }
        return null;
    }

    /// <summary>
    /// Layer of a data.win. Live root and live chapter both count as the live layer; a vanilla snapshot (Neutraled\vanilla)
    /// and a mod's copy are classified by their directory because FileRole only knows the four save-safety roles.
    /// </summary>
    public static DataSourceKind KindFor(string path, string? gameRoot)
    {
        var role = FileRole.Classify(path, gameRoot);
        if (role is FileKind.LiveRoot or FileKind.LiveChapter) return DataSourceKind.Live;
        if (role == FileKind.Baseline) return DataSourceKind.Baseline;
        if (HasDirectorySegment(path, "vanilla")) return DataSourceKind.Vanilla;
        if (HasDirectorySegment(path, "mods")) return DataSourceKind.Mod;
        return DataSourceKind.Workspace;
    }

    /// <summary>Human readable source label, English (the UI localizes its own strings around it).</summary>
    public static string LabelFor(DataSourceKind kind, string chapterSlug)
    {
        var chapter = ChapterLabel(chapterSlug);
        return kind switch
        {
            DataSourceKind.Vanilla => chapter + " (vanilla snapshot)",
            DataSourceKind.Baseline => chapter + " (baseline)",
            DataSourceKind.Mod => chapter + " (mod)",
            DataSourceKind.Live => chapter + " (live)",
            _ => chapterSlug == UnknownChapter || chapterSlug.Length == 0 ? "Working copy" : chapter + " (working copy)",
        };
    }

    private static string ChapterLabel(string slug) => slug == "root"
        ? "Game root"
        : slug.StartsWith("chapter", StringComparison.OrdinalIgnoreCase) && int.TryParse(slug.Substring("chapter".Length), out var n)
            ? "Chapter " + n
            : "Unknown chapter";

    private static int LayerFor(DataSourceKind kind) => kind switch
    {
        DataSourceKind.Vanilla => 0,
        DataSourceKind.Baseline => 1,
        DataSourceKind.Mod => 2,
        DataSourceKind.Live => 3,
        _ => 3,
    };

    private static string SourceId(DataSourceKind kind, string fullPath) =>
        kind.ToString().ToLowerInvariant() + ":" + fullPath.Replace('\\', '/').ToLowerInvariant();

    private static bool IsRootDataWin(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            return dir != null && File.Exists(Path.Combine(dir, "DELTARUNE.exe"));
        }
        catch { return false; }
    }

    private static string? NormalizeRoot(string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) return null;
        try { return Path.GetFullPath(gameRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return null; }
    }

    private static bool HasDirectorySegment(string path, string name)
    {
        try
        {
            var parts = Path.GetFullPath(path).Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            return parts.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    /// <summary>
    /// Collects the data.win files of one install: live root, live chapters, both backup trees and the Neutraled
    /// vanilla / mods copies (one level each, nothing recursive, so a huge mods folder cannot stall a dialog).
    /// The active file is always first and a path appears once. Missing directories are not an error.
    /// </summary>
    private static IReadOnlyList<DataSource> Discover(string? root, string activePath, DataSource active)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { activePath };
        var result = new List<DataSource> { active };
        if (root == null) return result;

        void Add(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            string full;
            try { full = Path.GetFullPath(candidate); } catch { return; }
            if (!seen.Add(full) || !File.Exists(full)) return;
            var kind = KindFor(full, root);
            var slug = ChapterSlugFor(full);
            result.Add(new DataSource(SourceId(kind, full), kind, full, slug, LabelFor(kind, slug), LayerFor(kind)));
        }

        void AddTree(string dir)
        {
            Add(Path.Combine(dir, "data.win"));
            foreach (var child in SafeDirs(dir)) Add(Path.Combine(child, "data.win"));
        }

        Add(Path.Combine(root, "data.win"));
        foreach (var dir in SafeDirs(root))
        {
            if (ChapterDirPattern.IsMatch(Path.GetFileName(dir))) Add(Path.Combine(dir, "data.win"));
        }
        AddTree(Path.Combine(root, "backup"));
        AddTree(Path.Combine(root, "Neutraled", "backup"));
        AddTree(Path.Combine(root, "Neutraled", "vanilla"));
        AddTree(Path.Combine(root, "Neutraled", "mods"));
        return result;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try
        {
            return Directory.Exists(dir)
                ? Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
        }
        catch { return Array.Empty<string>(); }
    }
}
