using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>Role of a file relative to the DELTARUNE game root.</summary>
public enum FileKind
{
    /// <summary>Files outside the game root (ordinary working copies, a Mod's ref/data.win, etc.).</summary>
    Other = 0,
    /// <summary>Vanilla baseline: &lt;gameRoot&gt;\backup\ or &lt;gameRoot&gt;\Neutraled\backup\.</summary>
    Baseline = 1,
    /// <summary>Game root data.win (the root deploy target).</summary>
    LiveRoot = 2,
    /// <summary>&lt;gameRoot&gt;\chapterN_windows\data.win (the chapter deploy target).</summary>
    LiveChapter = 3,
}

/// <summary>Write result; on failure Error is a reason that can be shown to the user directly.</summary>
public readonly record struct SaveResult(bool Ok, string? Error, string? Path)
{
    public static SaveResult Success(string path) => new(true, null, path);
    public static SaveResult Refused(string path, string error) => new(false, error, path);
}

/// <summary>
/// File role decision. Backslashes/case/trailing separators are normalized; classification only looks at the path, the file need not exist
/// (startup arguments, Save As targets and audit tools may all decide the role before touching disk).
/// </summary>
public static class FileRole
{
    public const string BaselineBadge = "Vanilla baseline · read-only";
    public const string LiveBadge = "Game file · savable";
    public const string OtherBadge = "Other file · savable";

    private static readonly Regex ChapterLive = new(
        @"^chapter\d+_windows[\\/]data\.win$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Same game root probing order as EditorForm / Program.</summary>
    public static string? FindGameRoot()
    {
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("DELTARUNE_DIR");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env!);
        candidates.Add(@"E:\steam\steamapps\common\DELTARUNE");
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE");
        candidates.Add(@"D:\SteamLibrary\steamapps\common\DELTARUNE");
        foreach (var c in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(Path.Combine(c, "DELTARUNE.exe")))
                    return Path.GetFullPath(c);
            }
            catch { /* invalid path, keep looking */ }
        }
        return null;
    }

    public static FileKind Classify(string path, string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) return FileKind.Other;
        string full;
        try { full = Path.GetFullPath(path); } catch { return FileKind.Other; }
        var root = NormalizeDir(gameRoot);
        if (root != null)
        {
            if (IsUnder(full, Path.Combine(root, "backup")) ||
                IsUnder(full, Path.Combine(root, "Neutraled", "backup")))
                return FileKind.Baseline;
            if (PathEquals(full, Path.Combine(root, "data.win"))) return FileKind.LiveRoot;
            var rel = RelativeTo(full, root);
            if (rel != null && ChapterLive.IsMatch(rel)) return FileKind.LiveChapter;
            if (IsUnder(full, root)) return FileKind.Other;
        }
        // When the game root is unknown (or the file is outside it), backup is still blocked by directory structure:
        // otherwise "game directory not found" becomes a bypass hole for overwriting the vanilla baseline (one root cause of the A2 contamination chain).
        if (HasDirectorySegment(full, "backup")) return FileKind.Baseline;
        return FileKind.Other;
    }

    public static bool IsLive(FileKind kind) => kind is FileKind.LiveRoot or FileKind.LiveChapter;

    public static string Badge(FileKind kind) => kind switch
    {
        FileKind.Baseline => BaselineBadge,
        FileKind.LiveRoot or FileKind.LiveChapter => LiveBadge,
        _ => OtherBadge,
    };

    /// <summary>Shared error text for refusing to write the vanilla baseline.</summary>
    public static string BaselineError(string path) =>
        "Vanilla baseline · read-only: refusing to write " + path +
        " (no .bak made, no sidecar written, original file unchanged). Use Save As to save outside backup, or open the live data.win via File → Open Game Chapter → Game file (savable).";

    private static string? NormalizeDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        try { return TrimDir(Path.GetFullPath(dir)); }
        catch { return null; }
    }

    private static string TrimDir(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool PathEquals(string a, string b) =>
        string.Equals(TrimDir(a), TrimDir(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string full, string dir)
    {
        var d = TrimDir(Path.GetFullPath(dir));
        return PathEquals(full, d) ||
               full.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(d + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string? RelativeTo(string full, string root)
    {
        if (!IsUnder(full, root)) return null;
        var rel = Path.GetRelativePath(root, full);
        return rel == "." ? null : rel;
    }

    private static bool HasDirectorySegment(string full, string name)
    {
        var parts = full.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
    }
}
