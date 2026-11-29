using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// Recently opened file (%LOCALAPPDATA%\DRMapEditor\recent.json).
/// Read failure / corrupt file is always treated as "no recent file" and must not stop the editor from starting.
/// </summary>
public static class RecentStore
{
    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DRMapEditor", "recent.json");

    public static string? LastPath => ReadLast(DefaultFile);

    public static string? ReadLast(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = File.OpenRead(file);
            using var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.TryGetProperty("last", out var e) && e.ValueKind == JsonValueKind.String)
            {
                var p = e.GetString();
                return string.IsNullOrWhiteSpace(p) ? null : p;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[recent] load failed (ignored): " + ex.Message);
        }
        return null;
    }

    public static void Record(string path) => WriteLast(DefaultFile, path);

    public static bool WriteLast(string file, string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new
            {
                last = Path.GetFullPath(path),
                updated = DateTimeOffset.Now.ToString("o"),
            });
            File.WriteAllText(file, json);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[recent] write failed (ignored): " + ex.Message);
            return false;
        }
    }
}

/// <summary>
/// Default open target at startup: recent file first (it may be a baseline, in which case the UI marks it read-only),
/// otherwise &lt;gameRoot&gt;\chapter1_windows\data.win (live).
/// No fallback to backup any more — that was the entry point of the A2 contamination incident.
/// </summary>
public static class StartupTarget
{
    public const string DefaultLiveRelative = @"chapter1_windows\data.win";

    public static string? Resolve(string? gameRoot, string? recentPath)
    {
        if (!string.IsNullOrWhiteSpace(recentPath) && File.Exists(recentPath))
            return Path.GetFullPath(recentPath);
        if (string.IsNullOrWhiteSpace(gameRoot)) return null;
        try
        {
            var live = Path.Combine(gameRoot, DefaultLiveRelative);
            return File.Exists(live) ? Path.GetFullPath(live) : null;
        }
        catch { return null; }
    }

    public static (string? Path, FileKind Role) ResolveWithRole(string? gameRoot, string? recentPath)
    {
        var p = Resolve(gameRoot, recentPath);
        return (p, p == null ? FileKind.Other : FileRole.Classify(p, gameRoot));
    }
}
