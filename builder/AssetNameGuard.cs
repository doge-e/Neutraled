using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>**Asset name guard** (runs automatically at deploy time; **warns only, never aborts**).
///
/// ★ Why it is needed: layers carry **code** only, not sprites/sounds or other assets. When the code references an asset by name and the output does not contain that name:
///     - bare identifier form: the compiler reports unknown identifier and the deploy fails outright (visible);
///     - **string form** (`asset_get_index("snd_x")`): compilation passes all the way through and the runtime silently returns -1 --
///       it only blows up in some room / some event, or never blows up at all, and effects and sounds just quietly disappear.
///   This guard names the latter case **at deploy time**.
///
/// Two criteria:
///   A) String form: scan the literal arguments of `asset_get_index("X")` / `sprite_exists("X")` ...; if X is not in the output => report (no false positives).
///   B) Declaration form: when the mod ships its own `ref/data.win` (full-package mods / converted artifacts), use its name table as evidence --
///       report identifiers that "look like an asset name + are missing from the output + really do exist in that mod's own data.win".
///       Pure layers without ref/data.win skip B (otherwise local variables and function names would be reported as asset names).
///
/// Usage: called automatically at deploy time; can also be run standalone
///   ntl-gui.exe --asset-guard &lt;data.win&gt; &lt;layer dirs[;dirs...]&gt;</summary>
public static class AssetNameGuard
{
    /// <summary>Prefixes that "look like asset names" (GameMaker convention): criterion B uses them to rule out local variables and function names.</summary>
    private static readonly string[] ResourcePrefixes =
    {
        "spr_", "snd_", "mus_", "obj_", "rm_", "room_", "fnt_", "bg_", "bgr_",
        "path_", "tl_", "sh_", "ps_", "seq_", "animcu_", "sprt_", "cfg_",
    };

    private static readonly Regex StringRef = new(
        "\\b(?:asset_get_index|sprite_exists|sound_exists|audio_exists|font_exists|background_exists|" +
        "path_exists|shader_exists|script_exists|room_exists|object_exists|sequence_exists|" +
        "timeline_exists|particle_exists)\\s*\\(\\s*\"([^\"\\r\\n]+)\"",
        RegexOptions.Compiled);

    private static readonly Regex Token = new("[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    /// <summary>Criterion B is skipped once ref/data.win exceeds this size (no appetite for hundreds of extra MB at deploy time).</summary>
    private const long RefLimit = 128L * 1024 * 1024;

    public static void Run(UndertaleData product, List<ModEntry> mods)
    {
        var present = AllNames(product);
        int files = 0, warnMods = 0, warnNames = 0, dynSkipped = 0;
        foreach (var m in mods)
        {
            var srcs = Sources(m.Dir);
            if (srcs.Count == 0) continue;
            files += srcs.Count;
            var hits = new Dictionary<string, string>(StringComparer.Ordinal);   // Asset name -> evidence

            // ---- A) String form: no false positives (concatenated fragments do not count, see IsConcatenated)----
            foreach (var (rel, text) in srcs)
                foreach (Match mm in StringRef.Matches(text))
                {
                    var nm = mm.Groups[1].Value;
                    if (nm.Length == 0 || present.Contains(nm) || hits.ContainsKey(nm)) continue;
                    if (IsConcatenated(text, mm, nm)) { dynSkipped++; continue; }   // "spr_" + checkstring + "_idle"
                    hits[nm] = L("{0}:{1}（asset_get_index 字面量）", rel, LineOf(text, mm.Index));
                }

            // ---- B) Declaration form: only done when the mod ships its own ref/data.win ----
            string? refNote = null;
            var refPath = RefDataWin(m);
            if (refPath != null)
            {
                var size = new FileInfo(refPath).Length;
                if (size > RefLimit)
                {
                    refNote = L("ref/data.win 过大（{0:F1} MB），跳过声明型判据", size / 1048576.0);
                }
                else
                {
                    var cand = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var (rel, text) in srcs)
                        foreach (Match tm in Token.Matches(text))
                        {
                            var t = tm.Value;
                            if (t.Length < 4 || !ResourceLike(t)) continue;
                            if (present.Contains(t) || hits.ContainsKey(t) || cand.ContainsKey(t)) continue;
                            cand[t] = L("{0}:{1}（标识符）", rel, LineOf(text, tm.Index));
                        }
                    if (cand.Count > 0)
                    {
                        var table = Encoding.Latin1.GetString(File.ReadAllBytes(refPath));
                        foreach (var kv in cand)
                            if (table.Contains(kv.Key, StringComparison.Ordinal))
                                hits[kv.Key] = kv.Value + L("；该 mod 的 ref/data.win 里有这个名字");
                    }
                }
            }

            if (hits.Count == 0) continue;
            warnMods++;
            warnNames += hits.Count;
            Paths.Log(L("    [警告] {0}: 代码引用了产物里不存在的资源名 {1} 个", m.Id, hits.Count));
            foreach (var kv in hits.OrderBy(k => k.Key, StringComparer.Ordinal).Take(12))
                Paths.Log(L("        {0} ← {1}", kv.Key, kv.Value));
            if (hits.Count > 12) Paths.Log(L("        …另有 {0} 个未列出", hits.Count - 12));
            if (refNote != null) Paths.Log("        " + refNote);
        }

        if (files == 0) return;
        if (warnMods == 0)
        {
            Paths.Log(L("  资源名守卫: 未发现引用产物里不存在的资源名（扫了 {0} 个 .gml）", files));
            if (dynSkipped > 0) Paths.Log(L("      （另有 {0} 处拼接出来的名字，如 \"spr_\" + x，运行期才成形，不判）", dynSkipped));
            return;
        }
        Paths.Log(L("  资源名守卫: {0} 个 mod / {1} 个资源名（**只告警不中止**）", warnMods, warnNames));
        if (dynSkipped > 0) Paths.Log(L("      （另有 {0} 处拼接出来的名字，如 \"spr_\" + x，运行期才成形，不判）", dynSkipped));
        Paths.Log(L("      层只带代码不带资源：要带资源请用 --export-packs，或在代码里加 sprite_exists()/audio_exists() 守卫"));
    }

    /// <summary>Is the literal a concatenation fragment (`"spr_" + x` / `x + "spr_..."`)?
    /// Such names only take shape at runtime, so criterion A cannot judge them -- this used to report `spr_` inside
    /// `sprite_exists(asset_get_index("spr_" + checkstring + "_idle"))` as a missing asset; that false positive was fixed on 2026-09-27.</summary>
    private static bool IsConcatenated(string text, Match mm, string nm)
    {
        int end = mm.Index + mm.Length;                       // After the literal's closing quote
        int i = end;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
        if (i < text.Length && text[i] == '+') return true;
        int litStart = end - nm.Length - 1;                   // The literal's opening quote
        int j = litStart - 1;
        while (j >= 0 && (text[j] == ' ' || text[j] == '\t')) j--;
        return j >= 0 && text[j] == '+';
    }

    /// <summary>Collect the names of all "named resources" in data.win (sprites/sounds/objects/rooms/fonts/backgrounds/paths/timelines/shaders/scripts/sequences...).
    /// Walked via reflection so that adding a new resource type to UndertaleModLib does not require editing this.</summary>
    public static HashSet<string> AllNames(UndertaleData d)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in typeof(UndertaleData).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.GetIndexParameters().Length != 0) continue;
            var t = p.PropertyType;
            if (!t.IsGenericType || t.GetGenericArguments().Length != 1) continue;
            if (!typeof(UndertaleNamedResource).IsAssignableFrom(t.GetGenericArguments()[0])) continue;
            object? v;
            try { v = p.GetValue(d); } catch { continue; }
            if (v is not System.Collections.IEnumerable items) continue;
            foreach (var it in items)
                if (it is UndertaleNamedResource nr && nr.Name?.Content is { Length: > 0 } s) set.Add(s);
        }
        return set;
    }

    /// <summary>All GML sources that take part in compilation in the layer/mod chapter directory (the same directories Injector reads).</summary>
    private static List<(string Rel, string Text)> Sources(string dir)
    {
        var list = new List<(string, string)>();
        foreach (var sub in new[] { "gml", "patches", "objects", "raw" })
        {
            var d = Path.Combine(dir, sub);
            if (!Directory.Exists(d)) continue;
            foreach (var f in Directory.GetFiles(d, "*.gml", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
            {
                string text;
                try { text = File.ReadAllText(f); } catch { continue; }
                list.Add((Path.GetRelativePath(dir, f).Replace('\\', '/'), text));
            }
        }
        return list;
    }

    private static string? RefDataWin(ModEntry m)
    {
        if (!string.IsNullOrWhiteSpace(m.RefSource))
        {
            var p = Path.IsPathRooted(m.RefSource!) ? m.RefSource! : Path.Combine(m.Dir, m.RefSource!);
            if (File.Exists(p)) return p;
        }
        var def = Path.Combine(m.Dir, "ref", "data.win");
        return File.Exists(def) ? def : null;
    }

    private static bool ResourceLike(string t)
    {
        foreach (var p in ResourcePrefixes)
            if (t.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    private static int LineOf(string text, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    /// <summary>Standalone entry point: --asset-guard &lt;data.win&gt; &lt;layer dirs[;dirs...]&gt;</summary>
    public static int Cli(string dataWin, string modDirs)
    {
        if (!File.Exists(dataWin)) { Console.WriteLine(L("找不到: ") + dataWin); return 1; }
        var mods = new List<ModEntry>();
        foreach (var dir in modDirs.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var json = Path.Combine(dir, "mod.json");
            if (!File.Exists(json)) { Console.WriteLine(L("找不到: ") + json); return 1; }
            try
            {
                var m = JsonSerializer.Deserialize<ModEntry>(File.ReadAllText(json), Paths.Json);
                if (m == null) { Console.WriteLine(L("[错误] mod.json 是空的")); return 1; }
                m.Dir = dir;                       // There is no Dir in the JSON and it must be added (Sources relies on it to find gml/patches/objects)
                mods.Add(m);
            }
            catch (Exception ex) { Console.WriteLine(L("[错误] mod.json 解析失败: ") + ex.Message); return 1; }
        }
        Console.WriteLine(L("资源名守卫: {0}", dataWin));
        Console.WriteLine(L("  待查: {0} 个目录", mods.Count));
        Run(Injector.Load(dataWin), mods);
        return 0;
    }
}
