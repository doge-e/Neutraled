using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NtlMapEdit;

/// <summary>index.json 里的一条换图记录：某张 sprite 的某一帧用哪个 PNG 代替。</summary>
public sealed class FaceSwapEntry
{
    public string Sprite = "";
    /// <summary>-1 = 整张 sprite（所有 sub）；&gt;=0 = 只换那一帧。</summary>
    public int Sub = -1;
    public string File = "";
}

/// <summary>
/// 自定义头像图的登记表 —— 游戏里 <c>Neutraled\faces\index.json</c>。
///
/// 运行期读它的是 <c>api/ntl_face_scan.gml</c>：进游戏时把每条记录对应的 PNG 读成 sprite，
/// 登记进 <c>global.ntl_face_swap</c>（键是 <c>"spr索引#sub"</c>），之后 obj_face 的绘制被
/// <c>builder/Injector.cs</c> 的 RedirectFaceDraw 重定向到 <c>ntl_face_draw</c> 时就会取这张图。
/// 所以：换图只需改 index.json + 放 PNG，**重启游戏就生效，不用重新部署**。
///
/// 这里只负责读写这个文件（MER 侧），不参与运行期逻辑。
/// </summary>
public sealed class FaceOverrides
{
    public const int CurrentVersion = 1;

    /// <summary>&lt;游戏根&gt;\Neutraled\faces</summary>
    public string Dir { get; }
    public string IndexPath => Path.Combine(Dir, "index.json");

    public readonly List<FaceSwapEntry> Swaps = new();

    private FaceOverrides(string dir) { Dir = dir; }

    /// <summary>从 data.win 路径推游戏根（&lt;根&gt;\chapterN_windows\data.win），并读出现有登记。</summary>
    public static FaceOverrides ForGame(string? dataWinPath)
    {
        var dir = FacesDirOf(dataWinPath);
        var fo = new FaceOverrides(dir);
        fo.Load();
        return fo;
    }

    /// <summary>data.win 路径 → &lt;游戏根&gt;\Neutraled\faces；推不出游戏根时退回到 data.win 所在目录。</summary>
    public static string FacesDirOf(string? dataWinPath)
    {
        string win = string.IsNullOrWhiteSpace(dataWinPath) ? "" : Path.GetFullPath(dataWinPath);
        // <根>chapterN_windowsdata.win → 上两级才是游戏根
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

    /// <summary>测试用：直接指定目录。</summary>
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
            // index.json 坏了不该让编辑器崩：当成没有自定义图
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

    /// <summary>登记一条（同 sprite+sub 会被覆盖）。只改内存，调用方决定何时 <see cref="Save"/>。</summary>
    public void Set(string sprite, int sub, string file)
    {
        Remove(sprite, sub);
        Swaps.Add(new FaceSwapEntry { Sprite = sprite, Sub = sub, File = file });
    }

    public void Remove(string sprite, int sub)
    {
        Swaps.RemoveAll(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal) && e.Sub == sub);
    }

    /// <summary>这个 sprite 的所有登记（含整张与单帧）。</summary>
    public void RemoveSprite(string sprite)
    {
        Swaps.RemoveAll(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal));
    }

    /// <summary>该 sprite（该帧）当前登记的文件名；没有返回空。精确 sub 优先于整张。</summary>
    public string FileOf(string sprite, int sub)
    {
        var exact = Swaps.FirstOrDefault(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal) && e.Sub == sub);
        if (exact != null) return exact.File;
        var all = Swaps.FirstOrDefault(e => string.Equals(e.Sprite, sprite, StringComparison.Ordinal) && e.Sub == -1);
        return all?.File ?? "";
    }

    public bool IsCustom(string sprite, int sub) => FileOf(sprite, sub).Length > 0;

    /// <summary>把 <paramref name="sourcePng"/> 复制进 faces 目录并登记；返回落盘文件名。</summary>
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
