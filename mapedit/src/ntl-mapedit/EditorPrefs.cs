using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// 编辑器自身的持久设置（目前只有撤销上限）。位置 %APPDATA%\Neutraled\settings.json，
/// 与 mapedit-keys.json 同一个目录——同一个应用只留一个配置根，别再新开。
///
/// 解析失败一律回落默认值：配置文件坏了不该让编辑器打不开。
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

    /// <summary>读撤销上限；文件不存在、字段缺失或损坏都返回默认值。</summary>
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

    /// <summary>写撤销上限（先写 .tmp 再移动替换）。失败返回 false 并打日志，不影响编辑器使用。</summary>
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
