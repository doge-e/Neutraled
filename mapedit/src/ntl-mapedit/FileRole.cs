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
    /// <summary>Task 53: the same live data.win, but it carries a Neutraled deploy signature, so a redeploy rebuilds it.</summary>
    public const string DeployedBadge = "Neutraled build · savable (redeploy overwrites it)";
    public const string OtherBadge = "Other file · savable";

    private static readonly Regex ChapterLive = new(
        @"^chapter\d+_windows[\\/]data\.win$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Same game root probing order as EditorForm / Program.</summary>
    public static string? FindGameRoot() => FindGameRoot(null);

    /// <summary>
    /// Game root for a file about to be classified (open / save). The file's own location wins over everything else: walking
    /// up from it finds the install that contains the file even when ntl-gui.exe runs from elsewhere (portable / copied
    /// install). Falls back to the exe-based probe (same rule as builder Paths.DetectGameRoot), then to known Steam locations.
    /// task 31: this used to be a hard-coded Steam path list only, so a portable install classified its own live data.win as
    /// "Other" and the "you are overwriting a deploy artifact" warning never appeared.
    /// </summary>
    public static string? FindGameRoot(string? forPath)
    {
        var env = Environment.GetEnvironmentVariable("DELTARUNE_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            try
            {
                var full = Path.GetFullPath(env!);
                if (File.Exists(Path.Combine(full, "DELTARUNE.exe"))) return full;
            }
            catch { /* invalid path, keep looking */ }
        }
        if (!string.IsNullOrWhiteSpace(forPath))
        {
            try
            {
                var fromFile = FindGameRootFrom(Path.GetDirectoryName(Path.GetFullPath(forPath)));
                if (fromFile != null) return fromFile;
            }
            catch { /* invalid path, keep looking */ }
        }
        var fromExe = FindGameRootFrom(AppContext.BaseDirectory);
        if (fromExe != null) return fromExe;
        var candidates = new List<string>
        {
            @"E:\steam\steamapps\common\DELTARUNE",
            @"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE",
            @"D:\SteamLibrary\steamapps\common\DELTARUNE",
        };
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

    /// <summary>
    /// Walks up from startDir looking for the game root (DELTARUNE.exe plus a chapter1_&lt;suffix&gt; directory) — the same probe
    /// builder Paths.DetectGameRoot uses. When that fails, the parent of a Neutraled folder that holds DELTARUNE.exe is
    /// accepted (the exe can live inside Neutraled\gui\bin\...). Pure function of startDir — no environment variable and no
    /// known-location fallback — so tests can point it at a temporary install and nothing on the real machine leaks in.
    /// </summary>
    public static string? FindGameRootFrom(string? startDir)
    {
        if (string.IsNullOrWhiteSpace(startDir)) return null;
        DirectoryInfo? dir;
        try { dir = new DirectoryInfo(Path.GetFullPath(startDir)); } catch { return null; }
        string? neutraledParent = null;
        for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
        {
            if (neutraledParent == null && string.Equals(dir.Name, "Neutraled", StringComparison.OrdinalIgnoreCase))
                neutraledParent = dir.Parent?.FullName;
            if (IsGameRoot(dir.FullName)) return dir.FullName;
        }
        if (neutraledParent != null)
        {
            try
            {
                if (File.Exists(Path.Combine(neutraledParent, "DELTARUNE.exe"))) return Path.GetFullPath(neutraledParent);
            }
            catch { /* invalid path */ }
        }
        return null;
    }

    private static bool IsGameRoot(string dir)
    {
        try
        {
            if (!File.Exists(Path.Combine(dir, "DELTARUNE.exe"))) return false;
            return new[] { "windows", "linux", "unix", "macos" }
                .Any(s => Directory.Exists(Path.Combine(dir, "chapter1_" + s)));
        }
        catch { return false; }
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

    public static string Badge(FileKind kind) => Badge(kind, false);

    /// <summary>Task 53: a live file that still has its deploy signature is a Neutraled build; saying "game file" made
    /// users believe they were editing vanilla, and the next deploy silently rebuilt the file from the backup + mods.</summary>
    public static string Badge(FileKind kind, bool deployedArtifact) => kind switch
    {
        FileKind.Baseline => BaselineBadge,
        FileKind.LiveRoot or FileKind.LiveChapter => deployedArtifact ? DeployedBadge : LiveBadge,
        _ => OtherBadge,
    };

    private static readonly Regex ChapterDir = new(
        @"^chapter(\d+)_(windows|linux|unix|macos)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// True when this data.win sits next to the deploy signature builder writes after a successful deploy
    /// (&lt;win dir&gt;\.ntl-deploy-&lt;slot&gt;.sig). Restoring to vanilla deletes that file, so a restore matches "game file".
    /// Only the path decides; nothing on disk is modified. Unknown layouts return false.
    /// </summary>
    public static bool HasDeploySignature(string? liveWinPath)
    {
        if (string.IsNullOrWhiteSpace(liveWinPath)) return false;
        string full;
        try { full = Path.GetFullPath(liveWinPath); } catch { return false; }
        if (!string.Equals(Path.GetFileName(full), "data.win", StringComparison.OrdinalIgnoreCase)) return false;
        var dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir)) return false;
        var chapterDir = ChapterDir.Match(Path.GetFileName(dir));
        string slot;
        if (chapterDir.Success) slot = "chapter" + chapterDir.Groups[1].Value;
        else if (File.Exists(Path.Combine(dir, "DELTARUNE.exe"))) slot = "root";
        else return false;
        try { return File.Exists(Path.Combine(dir, ".ntl-deploy-" + slot + ".sig")); } catch { return false; }
    }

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
