using System.Text.Json;

namespace Neutraled.Gui;

/// <summary>GUI-side bridge that reads the mod list (C4 P1-13: does not reference the builder assembly, stays independent).
///
/// Data source = ntl-gui.exe --mod-list --json -- the same scanner used for deploys (builder/ModScanner.cs).
/// This used to recurse on its own with Directory.GetFiles(modsRoot, "mod.json", AllDirectories) and dedupe by name,
/// which differed from the deploy leaf rules (measured 72 vs 71), producing ghosts that "show up in the GUI but are not found at deploy time".
/// Now there is only one set of rules; the GUI only displays them and writes the checked state back to mod.json.</summary>
public static class ModInstallBridge
{
    public sealed class ModInfo
    {
        /// <summary>Absolute path of mod.json (used when writing the checked state back).</summary>
        public string Path = "";
        /// <summary>Leaf directory (mods/<mod>/<author>/<chapter> or the legacy layout).</summary>
        public string Dir = "";
        public string Id = "";
        public string Name = "";
        public string Version = "?";
        public string Author = "";
        public string Chapter = "";
        public bool Enabled = true;
    }

    /// <summary>Reads --mod-list --json. Returns (mods, error): a non-empty error means the read/parse failed (the caller logs it as before).</summary>
    public static async Task<(List<ModInfo> Mods, string Error)> LoadAsync(string ntlRoot)
    {
        var lines = new List<string>();
        int rc;
        try { rc = await Program.RunBuilderAsync("--mod-list --json", lines.Add); }
        catch (Exception ex) { return (new List<ModInfo>(), ex.Message); }

        var text = string.Join("\n", lines);
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            return (new List<ModInfo>(), Localizer.T("--mod-list --json 没有输出 JSON（退出码 {0}）", rc));

        var list = new List<ModInfo>();
        try
        {
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            if (doc.RootElement.TryGetProperty("mods", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in arr.EnumerateArray())
                {
                    var info = new ModInfo
                    {
                        Path = Str(m, "path"),
                        Dir = Str(m, "dir"),
                        Id = Str(m, "id"),
                        Name = Str(m, "name"),
                        Version = Str(m, "version"),
                        Author = Str(m, "author"),
                        Chapter = Str(m, "chapter"),
                        Enabled = !(m.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False)
                    };
                    if (info.Version.Length == 0) info.Version = "?";
                    list.Add(info);
                }
            }
        }
        catch (Exception ex) { return (new List<ModInfo>(), Localizer.T("解析 --mod-list --json 失败: {0}", ex.Message)); }
        return (list, rc == 0 ? "" : Localizer.T("--mod-list --json 退出码 {0}", rc));
    }

    /// <summary>Synchronous wrapper (used by older call sites such as the linking dialog; blocks the UI thread for about 0.3-0.8 seconds).</summary>
    public static List<ModInfo> List(string ntlRoot) => LoadAsync(ntlRoot).GetAwaiter().GetResult().Mods;

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
