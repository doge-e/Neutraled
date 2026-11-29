using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NtlMapEdit;

/// <summary>One swap record in index.json: which PNG replaces a given frame of a given sprite.</summary>
public sealed class FaceSwapEntry
{
    public string Sprite = "";
    /// <summary>-1 = the whole sprite (all subs); &gt;=0 = replace only that frame.</summary>
    public int Sub = -1;
    public string File = "";
}

/// <summary>
/// Registry of custom face images — <c>Neutraled\faces\index.json</c> in the game.
///
/// At runtime it is read by <c>api/ntl_face_scan.gml</c>: on entering the game each record's PNG is loaded as a sprite
/// and registered into <c>global.ntl_face_swap</c> (key is <c>"sprindex#sub"</c>); afterwards, when obj_face drawing is
/// redirected to <c>ntl_face_draw</c> by <c>builder/Injector.cs</c>'s RedirectFaceDraw, that image is used.
/// So swapping an image only needs an index.json edit + a PNG dropped in, **effective on game restart, no redeploy**.
///
/// This code only reads and writes that file (MER side); it takes no part in runtime logic.
/// </summary>
public sealed class FaceOverrides
{
    public const int CurrentVersion = 1;

    /// <summary>&lt;game root&gt;\Neutraled\faces</summary>
    public string Dir { get; }
    public string IndexPath => Path.Combine(Dir, "index.json");

    public readonly List<FaceSwapEntry> Swaps = new();

    private FaceOverrides(string dir) { Dir = dir; }

    /// <summary>Derives the game root from the data.win path (&lt;root&gt;\chapterN_windows\data.win) and reads the existing registry.</summary>
    public static FaceOverrides ForGame(string? dataWinPath)
    {
        var dir = FacesDirOf(dataWinPath);
        var fo = new FaceOverrides(dir);
        fo.Load();
        return fo;
    }

    /// <summary>data.win path → &lt;game root&gt;\Neutraled\faces; falls back to data.win's own directory when the game root cannot be derived.</summary>
    public static string FacesDirOf(string? dataWinPath)
    {
        string win = string.IsNullOrWhiteSpace(dataWinPath) ? "" : Path.GetFullPath(dataWinPath);
        // <root>chapterN_windowsdata.win → the game root is two levels up
        var dir = string.IsNullOrEmpty(win) ? "" : Path.GetDirectoryName(win) ?? "";
        var up = string.IsNullOrEmpty(dir) ? "" : Path.GetDirectoryName(dir) ?? "";
        if (!string.IsNullOrEmpty(up) && Path.GetFileName(dir).StartsWith("chapter", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(up, "Neutraled", "faces");
        if (!string.IsNullOrEmpty(up) && Directory.Exists(Path.Combine(up, "Neutraled")))
            return Path.Combine(up, "Neutraled", "faces");
        if (!string.IsNullOrEmpty(dir))
            return Path.Combine(dir, "Neutraled", "faces");
        return Path.Combine(AppContext.BaseDirectory, "Neutraled", "faces");
    }

    /// <summary>For tests: specify the directory directly.</summary>
    internal static FaceOverrides At(string dir)
    {
        var fo = new FaceOverrides(dir);
        fo.Load();
        return fo;
    }

    public void Load()
    {
        Swaps.Clear();
        try
        {
            if (!File.Exists(IndexPath)) return;
            var node = JsonNode.Parse(File.ReadAllText(IndexPath, Encoding.UTF8));
            if (node?["swaps"] is not JsonArray arr) return;
            foreach (var item in arr)
            {
                if (item is not JsonObject o) continue;
                var e = new FaceSwapEntry
                {
                    Sprite = o["sprite"]?.GetValue<string>() ?? "",
                    File = o["file"]?.GetValue<string>() ?? "",
                    Sub = o["sub"] is JsonValue v && v.TryGetValue<int>(out int sub) ? sub : -1,
                };
                if (e.Sprite.Length > 0 && e.File.Length > 0) Swaps.Add(e);
            }
        }
        catch
        {
            // A broken index.json must not crash the editor: treat it as no custom images
            Swaps.Clear();
        }
    }

    public void Save()
    {
        var arr = new JsonArray();
        foreach (var e in Swaps)
        {
            arr.Add(new JsonObject
            {
                ["sprite"] = e.Sprite,
                ["sub"] = e.Sub,
                ["file"] = e.File,
            });
        }
        var root = new JsonObject
        {
            ["version"] = CurrentVersion,
            ["swaps"] = arr,
        };
        Directory.CreateDirectory(Dir);
        File.WriteAllText(IndexPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    /// <summary>Registers one entry (the same sprite+sub is overwritten). Memory only; the caller decides when to <see cref="Save"/>.</summary>
    public void Set(string sprite, int sub, string file)
    {
        Remove(sprite, sub);
        Swaps.Add(new FaceSwapEntry { Sprite = sprite, Sub = sub, File = file });
    }

    public void Remove(string sprite, int sub)
    {
        Swaps.RemoveAll(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal) && e.Sub == sub);
    }

    /// <summary>All registrations for this sprite (whole-sprite and single-frame).</summary>
    public void RemoveSprite(string sprite)
    {
        Swaps.RemoveAll(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal));
    }

    /// <summary>Currently registered file name for that sprite (that frame); empty when none. An exact sub takes precedence over the whole sprite.</summary>
    public string FileOf(string sprite, int sub)
    {
        var exact = Swaps.FirstOrDefault(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal) && e.Sub == sub);
        if (exact != null) return exact.File;
        var all = Swaps.FirstOrDefault(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal) && e.Sub == -1);
        return all?.File ?? "";
    }

    public bool IsCustom(string sprite, int sub) => FileOf(sprite, sub).Length > 0;

    /// <summary>Copies <paramref name="sourcePng"/> into the faces directory and registers it; returns the written file name.</summary>
    public string Import(string sprite, int sub, string sourcePng)
    {
        Directory.CreateDirectory(Dir);
        string safe = SafeName(sprite) + (sub >= 0 ? "_" + sub.ToString() : "_all");
        string ext = Path.GetExtension(sourcePng);
        if (ext.Length == 0) ext = ".png";
        string name = "face_" + safe + ext;
        string dst = Path.Combine(Dir, name);
        if (!string.Equals(Path.GetFullPath(sourcePng), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourcePng, dst, true);
        Set(sprite, sub, name);
        Save();
        return name;
    }

    public static string SafeName(string sprite)
    {
        var sb = new StringBuilder();
        foreach (char c in sprite ?? "")
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        return sb.Length == 0 ? "sprite" : sb.ToString();
    }
}
