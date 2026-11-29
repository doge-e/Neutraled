using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// The editor's own persistent settings (currently only the undo limit). Stored at %APPDATA%\Neutraled\settings.json,
/// in the same directory as mapedit-keys.json — one config root per application, do not open another one.
///
/// Any parse failure falls back to defaults: a broken config file must not keep the editor from starting.
/// </summary>
public static class EditorPrefs
{
    public const int DefaultUndoLimit = 100;
    public const int MinUndoLimit = 10;
    public const int MaxUndoLimit = 1000;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Neutraled", "settings.json");

    public static int ClampUndoLimit(int value) => Math.Clamp(value, MinUndoLimit, MaxUndoLimit);

    /// <summary>Read the undo limit; missing file, missing field or corruption all return the default.</summary>
    public static int LoadUndoLimit(string? path = null)
    {
        string file = string.IsNullOrWhiteSpace(path) ? FilePath : path!;
        try
        {
            if (!File.Exists(file)) return DefaultUndoLimit;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("undoLimit", out var element)
                && element.TryGetInt32(out int value) && value > 0)
                return ClampUndoLimit(value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Console.Error.WriteLine("[settings] load failed: " + ex.Message);
        }
        return DefaultUndoLimit;
    }

    /// <summary>Write the undo limit (write .tmp first, then move over). Returns false and logs on failure; the editor stays usable.</summary>
    public static bool SaveUndoLimit(int value, string? path = null)
    {
        string file = string.IsNullOrWhiteSpace(path) ? FilePath : path!;
        try
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var payload = new Dictionary<string, object?>
            {
                ["undoLimit"] = ClampUndoLimit(value),
                ["updated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            };
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, file, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine("[settings] save failed: " + ex.Message);
            return false;
        }
    }
}
