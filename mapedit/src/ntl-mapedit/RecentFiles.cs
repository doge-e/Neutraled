using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// Persistent list for File → Recent (P1-3). At most <see cref="Limit"/> entries, newest first.
///
/// Why a separate class: EditorForm should only handle "show the menu / drop an entry when opening fails",
/// while JSON IO, deduplication and path compaction live here, and self-tests can run without a form.
///
/// Location is fixed at &lt;gameRoot&gt;\Neutraled\editor\recent.json (shares the editor directory with the auto-stitch rules
/// so no stray files in the game root); when the game root is unknown (no file opened yet) it falls back to
/// %LOCALAPPDATA%\DRMapEditor\recent-files.json, avoiding writes to a read-only directory.
/// Every IO failure is treated as "no history" and never blocks the open flow.
/// </summary>
public sealed class RecentFiles
{
    public const int Limit = 8;

    private readonly List<string> _paths = new();

    public IReadOnlyList<string> Paths => _paths;
    public int Count => _paths.Count;

    /// <summary>Where recent files are recorded: prefer the editor directory under the game root, then the user's local app data.</summary>
    public static string FilePath(string? gameRoot) => string.IsNullOrWhiteSpace(gameRoot)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DRMapEditor", "recent-files.json")
        : Path.Combine(gameRoot!, "Neutraled", "editor", "recent.json");

    /// <summary>Normalizes to an absolute path (keeps the original input on failure) so dedup and the menu show the same entry.</summary>
    public static string Normalize(string? path)
    {
        string text = (path ?? string.Empty).Trim();
        if (text.Length == 0) return text;
        try { return Path.GetFullPath(text); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return text;
        }
    }

    /// <summary>Records a successful open (moves it to the front). Returns true when the entry is new or was moved up.</summary>
    public bool Record(string? path)
    {
        string full = Normalize(path);
        if (full.Length == 0) return false;
        bool wasFirst = _paths.Count > 0 && string.Equals(_paths[0], full, StringComparison.OrdinalIgnoreCase);
        _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        _paths.Insert(0, full);
        Trim();
        return !wasFirst;
    }

    /// <summary>Removes one entry from the list (used when opening fails). Returns whether it existed.</summary>
    public bool Remove(string? path)
    {
        string full = Normalize(path);
        if (full.Length == 0) return false;
        return _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public void Clear() => _paths.Clear();

    private void Trim()
    {
        while (_paths.Count > Limit) _paths.RemoveAt(_paths.Count - 1);
    }

    /// <summary>Reads the list. Missing/corrupt file always yields an empty list, never an exception.</summary>
    public static RecentFiles Load(string? path)
    {
        var list = new RecentFiles();
        string file = string.IsNullOrWhiteSpace(path) ? FilePath(null) : path!;
        try
        {
            if (!File.Exists(file)) return list;
            var loaded = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file));
            if (loaded == null) return list;
            foreach (var entry in loaded)
            {
                string full = Normalize(entry);
                if (full.Length == 0) continue;
                if (list._paths.Exists(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase))) continue;
                list._paths.Add(full);
                if (list._paths.Count >= Limit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Console.Error.WriteLine("[recent] load failed: " + ex.Message);
            list._paths.Clear();
        }
        return list;
    }

    /// <summary>Writes the list (write .tmp then replace the whole file, so a partial write cannot destroy the old list). Returns false and logs on failure.</summary>
    public bool Save(string? path)
    {
        string file = string.IsNullOrWhiteSpace(path) ? FilePath(null) : path!;
        try
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(_paths, new JsonSerializerOptions { WriteIndented = true });
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, file, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine("[recent] save failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>One line of menu text: chapter (+ vanilla marker) + middle-elided directory.</summary>
    public static string Describe(string? path, int maxPathChars = 52)
    {
        string full = Normalize(path);
        if (full.Length == 0) return "(unknown path)";
        int chapter = StartupSettings.GuessChapter(full);
        string chapterText = chapter > 0 ? "Chapter " + chapter : "Unknown chapter";
        string baseline = StartupSettings.IsBaselinePath(full) ? " (vanilla baseline)" : string.Empty;
        string dir = Path.GetDirectoryName(full) ?? string.Empty;
        return chapterText + baseline + " · " + CompactMiddle(dir, maxPathChars);
    }

    /// <summary>Middle-elides very long paths: keep head and tail, replace the middle with ... (tooltips always show the full path).</summary>
    public static string CompactMiddle(string? text, int maxChars)
    {
        string s = text ?? string.Empty;
        if (maxChars < 5) maxChars = 5;
        if (s.Length <= maxChars) return s;
        int keep = maxChars - 3;
        int head = (keep + 1) / 2;
        int tail = keep - head;
        return s[..head] + "..." + s[^tail..];
    }
}
