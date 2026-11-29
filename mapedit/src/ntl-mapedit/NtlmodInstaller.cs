using System.IO.Compression;
using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// Installs a .ntlmod (Neutraled's Mod package = a zip of a leaf directory) into
/// <c>Neutraled/mods/&lt;id&gt;/&lt;author&gt;/&lt;leaf&gt;/</c>, with a layout identical to <c>ntl-gui.exe --mod-install</c>.
/// ★ Why the editor must be able to install by itself: the editor promises that "every edit produces an ntl mod" —
///   exporting to editor/export is only a backup, and players still have to install once from the command line to close the loop; here "export → install"
///   is done in one step inside the GUI / CLI, and the exported package can also be handed to someone else to install.
/// leaf resolution order: explicit parameter &gt; package filename suffix (&lt;id&gt;-chapterN.ntlmod) &gt; the chapter field in mod.json &gt; error.
/// </summary>
public static class NtlmodInstaller
{
    public sealed record Result(bool Ok, string Message, string Target);

    /// <summary>Installs one .ntlmod; an existing leaf of the same name is replaced wholesale (delete first, then extract, so no old files linger).</summary>
    public static Result Install(string gameRoot, string packagePath, string? leafHint = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gameRoot)) return new Result(false, "游戏根目录为空", "");
            if (!File.Exists(packagePath)) return new Result(false, "包不存在：" + packagePath, "");

            string id = "", author = "", leafFromJson = "";
            using (var zip = ZipFile.OpenRead(packagePath))
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName.Replace('\\', '/'), "mod.json", StringComparison.OrdinalIgnoreCase));
                if (entry == null) return new Result(false, "包内没有 mod.json（不是 .ntlmod 包？）", "");
                using var sr = new StreamReader(entry.Open());
                using var doc = JsonDocument.Parse(sr.ReadToEnd());
                var root = doc.RootElement;
                id = SafeSegment(GetStr(root, "id"));
                author = SafeSegment(GetStr(root, "author"));
                leafFromJson = SafeSegment(GetStr(root, "chapter"));
            }
            if (id.Length == 0) return new Result(false, "mod.json 缺 id（无法确定安装目录）", "");
            if (author.Length == 0) author = "Neutraled";

            string leaf = FirstNonEmpty(leafHint, LeafFromFileName(packagePath), leafFromJson);
            if (!IsLeaf(leaf))
                return new Result(false, string.IsNullOrWhiteSpace(leafHint)
                    ? "无法确定部署叶子（需要 root 或 chapter1..chapter7）：可显式传 leaf 参数，或把包名写成 <id>-chapterN.ntlmod"
                    : "leaf 必须是 root 或 chapter1..chapter7：" + leafHint, "");

            string modsRoot = Path.Combine(gameRoot, "Neutraled", "mods");
            string target = Path.Combine(modsRoot, id, author, leaf);
            Directory.CreateDirectory(modsRoot);
            if (Directory.Exists(target))
            {
                // Already installed: replace wholesale (old-version files must not linger, or they would override same-named scripts/data from the new package).
                foreach (var f in Directory.GetFiles(target, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                Directory.Delete(target, true);
            }
            Directory.CreateDirectory(target);
            ZipFile.ExtractToDirectory(packagePath, target, true);
            int files = Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length;
            return new Result(true, "已安装到 " + target + "（" + files + " 个文件）；重新部署或启动 Neutraled 后生效", target);
        }
        catch (Exception ex)
        {
            return new Result(false, "安装失败：" + ex.Message, "");
        }
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values) if (!string.IsNullOrWhiteSpace(v)) return v!.Trim();
        return "";
    }

    /// <summary>Takes the leaf from the end of the package name: battle.demo-chapter1.ntlmod → chapter1; returns empty when it cannot.</summary>
    internal static string LeafFromFileName(string packagePath)
    {
        string name = Path.GetFileNameWithoutExtension(packagePath);
        int dash = name.LastIndexOf('-');
        if (dash < 0 || dash + 1 >= name.Length) return "";
        string tail = name.Substring(dash + 1).Trim();
        return IsLeaf(tail) ? tail : "";
    }

    internal static bool IsLeaf(string leaf) =>
        System.Text.RegularExpressions.Regex.IsMatch(leaf ?? "", "^(root|chapter[1-7])$");

    /// <summary>Allows a single-segment directory name only (so ../ or an absolute path cannot escape mods/ via mod.json).</summary>
    private static string SafeSegment(string s)
    {
        s = (s ?? "").Trim();
        if (s.Length == 0) return "";
        if (s.Contains('/') || s.Contains('\\') || s.Contains(':') || s == "." || s == "..") return "";
        return s;
    }

    private static string GetStr(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object) return "";
        foreach (var p in root.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                return p.Value.GetString() ?? "";
        return "";
    }
}
