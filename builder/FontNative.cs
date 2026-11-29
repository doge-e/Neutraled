using System.Text;
using System.Text.Json;
using UndertaleModLib;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Deploy-time "native glyph source" declaration (Neutraled/fonts/ntl_native_sources.json).
/// It only declares **code point ranges and source kinds**, and contains no bitmaps.</summary>
public sealed class NativeSourceConfig
{
    public int Version { get; set; } = 1;
    public string? Note { get; set; }
    public string? License { get; set; }
    /// <summary>Mod ids that can serve as a baseline glyph source (looked up in order under &lt;mods&gt;/&lt;id&gt;[/author]/&lt;chapter|root&gt;/ref/data.win).</summary>
    public List<string> BaseModIds { get; set; } = new();
    public List<NativeSourceRegion> Regions { get; set; } = new();
}

/// <summary>A code point range group (Latin / CJK ...) and the native sources allowed for it.</summary>
public sealed class NativeSourceRegion
{
    public string Name { get; set; } = "";
    public string? Desc { get; set; }
    /// <summary>[start, end] code point range (inclusive).</summary>
    public List<int[]> Chars { get; set; } = new();
    /// <summary>Allowed source kinds, in priority order: game = the data.win currently being patched; base-mod = ref/data.win of a baseline mod.</summary>
    public List<string> Sources { get; set; } = new();
    public string Font { get; set; } = "fnt_main";
    /// <summary>Minimum number of native glyphs this range must have for "the source to be usable" (prevents treating 96 glyphs as a usable CJK source when no localization is installed).</summary>
    public int MinGlyphs { get; set; }

    public bool InRange(int cp) => Chars.Any(r => r.Length >= 2 && cp >= Math.Min(r[0], r[1]) && cp <= Math.Max(r[0], r[1]));
}

/// <summary>A native glyph source that has been built (complete pages + glyph table extracted from data.win).</summary>
internal sealed class NativeTable
{
    public string Kind = "";
    public string Sheet = "";
    /// <summary>Real on-disk path of the page image (on a cache hit it lives in the cache directory, not in srcDir — the write-out stage must copy it over using this path).</summary>
    public string SheetPath = "";
    public string From = "";
    public int Count;
    public double EmSize;
    public Dictionary<int, GlyphDef> Map = new();
}

/// <summary>★ Deploy-time "native glyph override".
///
/// Background: Neutraled's self-drawn UI (chapter selector / F2 console / toast) uses its own font pack
/// <c>Neutraled/fonts/ntl_font_cjk.json</c>. That pack ships with the release package and must be **OFL-clean**,
/// so it can only embed an OFL vector font (Noto Sans SC) — but its look is **completely different** from the game's (8bitoperator JVE
/// pixel font + localized pixel CJK glyphs); users reported on real hardware that "most of ntl's content looks wrong,
/// it seems 8bitoperator JVE was replaced with Microsoft YaHei again".
///
/// The right answer: at **deploy time**, on the local machine (on the user's machine, not committed, not shipped with the pack), take glyphs from the user's own data.win
/// and override them into a copy of the font pack:
///   · Latin/ASCII → 8bitoperator JVE from fnt_main (bitmaps shipped with the game)
///   · CJK        → pixel CJK glyphs from the localization mod (the already patched data.win, or mods/&lt;id&gt;/ref/data.win)
/// The override result is written to <c>Neutraled/.tmp/font-native/&lt;chapter&gt;/</c> and imported by injection flow 2.41;
/// characters not available locally keep using the OFL glyphs from the pack (see _report/ofl-fallback-list.txt for the fallback list).
///
/// Failures never **throw** (return null → fall back to the pure OFL pack); deployment must never be interrupted because of fonts.</summary>
public static class FontNative
{
    public const string ConfigName = "ntl_native_sources.json";
    private const string SrcDirName = "font-native-src";
    private const string OutDirName = "font-native";

    /// <summary>Called by the deploy flow: returns the merged directory of "OFL pack + native glyphs"; returns null when no native glyphs are usable.</summary>
    public static string? Prepare(UndertaleData data, string gameRoot, string fontsDir, string chapter)
    {
        try
        {
            return Build(data, gameRoot, fontsDir, chapter, null, null, false);
        }
        catch (Exception ex)
        {
            Paths.Log(L("    [警告] 本机字形覆盖失败，改用纯 OFL 字形包: {0}", ex.Message));
            return null;
        }
    }

    /// <summary>--font-native: command-line entry point for the same pipeline (for regeneration / evidence gathering).</summary>
    public static int RunCli(string gameRoot, string chapter, string? winPath, string? outDir, string? sourceKind)
    {
        var target = string.IsNullOrEmpty(winPath) ? Paths.ChapterDataWin(gameRoot, chapter) : winPath;
        if (!File.Exists(target))
        {
            Console.WriteLine(L("  [错误] 找不到 {0}", target));
            return 2;
        }
        var fontsDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "fonts");
        Console.WriteLine(L("本机字形覆盖: 目标 {0}", target));
        Console.WriteLine(L("  OFL 字体包: {0}", fontsDir));
        var data = Injector.Load(target);
        var res = Build(data, gameRoot, fontsDir, chapter, outDir, sourceKind, true);
        if (res == null)
        {
            Console.WriteLine(L("  没有可用的本机字形源（保持纯 OFL 字形包）"));
            return 3;
        }
        Console.WriteLine(L("  合并字体包: {0}", res));
        return 0;
    }

    private static string? Build(UndertaleData data, string gameRoot, string fontsDir, string chapter,
                                 string? outDirOverride, string? sourceKind, bool verbose)
    {
        var cfgPath = Path.Combine(fontsDir, ConfigName);
        if (!File.Exists(cfgPath)) return null;
        var cfg = JsonSerializer.Deserialize<NativeSourceConfig>(File.ReadAllText(cfgPath), Paths.Json);
        if (cfg == null || cfg.Regions.Count == 0) return null;

        var packJson = Path.Combine(fontsDir, "ntl_font_cjk.json");
        if (!File.Exists(packJson)) return null;
        var packDef = JsonSerializer.Deserialize<FontDef>(File.ReadAllText(packJson), Paths.Json);
        if (packDef == null || packDef.Glyphs.Count == 0) return null;

        var scope = string.IsNullOrEmpty(chapter) ? "root" : chapter;
        var tmpRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), ".tmp");
        var srcDir = Path.Combine(tmpRoot, SrcDirName, scope);
        var outDir = string.IsNullOrEmpty(outDirOverride) ? Path.Combine(tmpRoot, OutDirName, scope) : outDirOverride!;
        ResetDir(srcDir);
        ResetDir(outDir);

        var fontName = cfg.Regions.Select(r => r.Font).FirstOrDefault(f => !string.IsNullOrEmpty(f)) ?? "fnt_main";
        var tables = new Dictionary<string, NativeTable>(StringComparer.OrdinalIgnoreCase);

        NativeTable? BuildTable(string kind)
        {
            if (tables.TryGetValue(kind, out var cached)) return cached;
            var dir = Path.Combine(srcDir, kind);
            var name = "ntl_native_" + kind.Replace('-', '_');
            string from;
            if (kind.Equals("game", StringComparison.OrdinalIgnoreCase))
            {
                // ★ the data currently being patched (already in memory): no extra file parsing, and **exactly the glyphs on this user's machine**
                from = "(current data.win)";
                CjkFont.FromFont(dir, data, fontName, name);
            }
            else if (kind.Equals("base-mod", StringComparison.OrdinalIgnoreCase))
            {
                var win = FindBaseModRef(gameRoot, scope, cfg.BaseModIds);
                var cacheDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "cache", "font-native", scope);
                var cacheJson = Path.Combine(cacheDir, name + ".json");
                if (CanUseCache(cacheJson, win))
                {
                    // ★ cache hit: localized pixel glyphs are still available even if the baseline mod was deleted or renamed
                    dir = cacheDir;
                    from = win != null ? win + " (cached)" : L("(缓存；源 data.win 已不可用)");
                    if (verbose) Paths.Log(L("  [缓存] base-mod 字形: {0}", cacheDir));
                }
                else if (win != null)
                {
                    from = win;
                    CjkFont.FromDataWin(dir, win, fontName, name);
                    SaveCache(dir, cacheDir);
                }
                else
                {
                    if (verbose) Paths.Log(L("  [跳过] base-mod: 没有找到基线 mod 的 ref/data.win（也没有缓存）"));
                    return null;
                }
            }
            else
            {
                if (verbose) Paths.Log(L("  [跳过] 未知来源种类 {0}", kind));
                return null;
            }
            var def = JsonSerializer.Deserialize<FontDef>(File.ReadAllText(Path.Combine(dir, name + ".json")), Paths.Json);
            if (def == null || def.Glyphs.Count == 0) return null;
            var tbl = new NativeTable { Kind = kind, Sheet = string.IsNullOrEmpty(def.Page) ? name + "_page.png" : def.Page, From = from, Count = def.Glyphs.Count, EmSize = def.EmSize };
            tbl.SheetPath = Path.Combine(dir, tbl.Sheet);   // ★ on a cache hit dir = cacheDir; this png is not in srcDir
            foreach (var gl in def.Glyphs) if (!tbl.Map.ContainsKey(gl.Char)) tbl.Map[gl.Char] = gl;
            tables[kind] = tbl;
            if (verbose) Paths.Log(L("  本机字形源 [{0}]: {1} 字形 EmSize={2} 页 {3}  ← {4}", kind, def.Glyphs.Count, def.EmSize, tbl.Sheet, from));
            return tbl;
        }

        // ---------- 1) pick one usable source per range ----------
        var regionTable = new Dictionary<string, NativeTable?>(StringComparer.Ordinal);
        var picked = new List<string>();
        foreach (var r in cfg.Regions)
        {
            NativeTable? hit = null;
            foreach (var kind in r.Sources)
            {
                if (!string.IsNullOrEmpty(sourceKind) && !kind.Equals(sourceKind, StringComparison.OrdinalIgnoreCase)) continue;
                NativeTable? t = null;
                try { t = BuildTable(kind); }
                catch (Exception ex) { if (verbose) Paths.Log(L("  [跳过] {0}: {1}", kind, ex.Message)); }
                if (t == null) continue;
                int inRegion = t.Map.Keys.Count(r.InRange);
                int need = Math.Max(1, r.MinGlyphs);
                if (inRegion < need)
                {
                    if (verbose) Paths.Log(L("  [跳过] {0} 区 + {1}: 本机只有 {2} 个字形（需要 ≥{3}）", r.Name, kind, inRegion, need));
                    continue;
                }
                hit = t;
                picked.Add(r.Name + "←" + kind);
                break;
            }
            regionTable[r.Name] = hit;
        }
        if (picked.Count == 0) return null;

        // ---------- 2) merge (replace glyphs for the same code points + add native-only glyphs) ----------
        var replaced = new Dictionary<string, int>(StringComparer.Ordinal);
        var added = new Dictionary<string, int>(StringComparer.Ordinal);
        var kept = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in cfg.Regions) { replaced[r.Name] = 0; added[r.Name] = 0; kept[r.Name] = 0; }

        var have = new HashSet<int>(packDef.Glyphs.Select(g => g.Char));
        foreach (var gl in packDef.Glyphs)
        {
            var r = cfg.Regions.FirstOrDefault(x => x.InRange(gl.Char));
            if (r == null) continue;
            var t = regionTable[r.Name];
            if (t == null) continue;
            if (!t.Map.TryGetValue(gl.Char, out var ng)) { kept[r.Name]++; continue; }
            gl.SX = ng.SX; gl.SY = ng.SY; gl.SW = ng.SW; gl.SH = ng.SH;
            gl.Shift = ng.Shift ?? Math.Max(1, ng.SW);
            gl.Offset = ng.Offset;
            gl.Sheet = t.Sheet;
            gl.File = "";
            replaced[r.Name]++;
        }
        foreach (var r in cfg.Regions)
        {
            var t = regionTable[r.Name];
            if (t == null) continue;
            foreach (var kv in t.Map)
            {
                if (!r.InRange(kv.Key)) continue;   // ★ only add code points "inside the declared range": native glyphs outside it (such as U+200B) do not enter the pack
                if (!have.Add(kv.Key)) continue;
                var ng = kv.Value;
                packDef.Glyphs.Add(new GlyphDef
                {
                    Char = kv.Key, File = "", Sheet = t.Sheet,
                    SX = ng.SX, SY = ng.SY, SW = ng.SW, SH = ng.SH,
                    Shift = ng.Shift ?? Math.Max(1, ng.SW), Offset = ng.Offset
                });
                added[r.Name]++;
            }
        }
        // Sorting is mandatory: the GMS2 runtime binary-searches the glyph array (FontImport.UpsertFont likewise requires ascending Char)
        packDef.Glyphs.Sort((a, b) => a.Char.CompareTo(b.Char));
        packDef.Page = "";   // native pages + OFL pages are mixed → use sheet mode and crop cell by cell

        // ---------- 3) write out (only ntl_font_cjk.json + per-page PNGs + report subdirectory) ----------
        File.WriteAllText(Path.Combine(outDir, "ntl_font_cjk.json"),
            JsonSerializer.Serialize(packDef, Paths.Json), new UTF8Encoding(false));
        foreach (var p in Directory.GetFiles(fontsDir, "*.png"))
            File.Copy(p, Path.Combine(outDir, Path.GetFileName(p)), true);
        foreach (var p in Directory.GetFiles(srcDir, "*.png", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(outDir, Path.GetFileName(p));
            if (!File.Exists(dst)) File.Copy(p, dst, true);
        }
        // ★ on a cache hit the base-mod page images exist only in the cache directory and srcDir is empty — they must be copied over using SheetPath,
        //   otherwise FontImport cannot find the sheet ("if (!File.Exists(sp)) continue;") and silently drops thousands of glyphs.
        foreach (var t in tables.Values)
        {
            if (string.IsNullOrEmpty(t.SheetPath) || !File.Exists(t.SheetPath)) continue;
            var dst = Path.Combine(outDir, Path.GetFileName(t.SheetPath));
            if (!File.Exists(dst)) File.Copy(t.SheetPath, dst, true);
        }

        var reportDir = Path.Combine(outDir, "_report");
        Directory.CreateDirectory(reportDir);
        var nativeSheets = regionTable.Values.Where(t => t != null).Select(t => t!.Sheet).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fallback = new List<(string region, int cp)>();
        foreach (var gl in packDef.Glyphs)
        {
            var r = cfg.Regions.FirstOrDefault(x => x.InRange(gl.Char));
            if (r == null) continue;
            if (!nativeSheets.Contains(gl.Sheet)) fallback.Add((r.Name, gl.Char));
        }
        var sb = new StringBuilder();
        sb.AppendLine("# Deployment glyph sources (this machine's data.win)");
        sb.AppendLine("# Generated at: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("# Chapter: " + scope + "    Font pack: " + packDef.Name + "    EmSize=" + packDef.EmSize + " LineHeight=" + packDef.LineHeight + " Ascender=" + packDef.Ascender);
        sb.AppendLine("# Local overrides: " + string.Join("  ", picked));
        sb.AppendLine("# Fallback glyphs (missing locally -> OFL Noto glyphs from the pack): " + fallback.Count + " glyph(s)");
        foreach (var g in fallback.GroupBy(x => x.region))
            sb.AppendLine("#   " + g.Key + ": " + g.Count() + " glyph(s)");
        sb.AppendLine();
        foreach (var g in fallback)
            sb.AppendLine(string.Format("U+{0:X4}	{1}", g.cp, g.cp >= 32 && g.cp < 0x110000 ? char.ConvertFromUtf32(g.cp) : ""));
        File.WriteAllText(Path.Combine(reportDir, "ofl-fallback-list.txt"), sb.ToString(), new UTF8Encoding(false));

        var report = new
        {
            Generated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Chapter = scope,
            Note = cfg.Note,
            License = cfg.License,
            Config = ConfigName,
            Pack = new { packDef.Name, packDef.EmSize, packDef.LineHeight, packDef.Ascender, packDef.ScaleX, packDef.ScaleY, Glyphs = packDef.Glyphs.Count },
            Sources = tables.Values.Select(t => new { kind = t.Kind, glyphs = t.Count, emSize = t.EmSize, sheet = t.Sheet, from = t.From }).ToList(),
            Regions = cfg.Regions.ToDictionary(r => r.Name, r => new
            {
                source = regionTable[r.Name]?.Kind,
                replaced = replaced[r.Name],
                added = added[r.Name],
                keptOfl = kept[r.Name],
                minGlyphs = Math.Max(1, r.MinGlyphs)
            }),
            Totals = new { replaced = replaced.Values.Sum(), added = added.Values.Sum(), oflFallbackInRegions = fallback.Count }
        };
        File.WriteAllText(Path.Combine(reportDir, "merge-report.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions(Paths.Json) { WriteIndented = true }), new UTF8Encoding(false));

        Paths.Log(L("  本机字形覆盖: {0}（替换 {1}，补充 {2}，回退 OFL {3}）",
            string.Join("  ", picked), replaced.Values.Sum(), added.Values.Sum(), fallback.Count));
        return outDir;
    }

    /// <summary>&lt;mods&gt;/&lt;id&gt;[/author]/&lt;chapter|root&gt;/ref/data.win — in id order, chapter takes priority over root.
    /// Also searches the "disabled mod roots" (mods.off / mods-off / mods.disabled ...): when the user renames
    /// the mods directory to keep a clean baseline, the localized glyphs are still on disk and must not degrade to OFL YaHei just because the directory name is disabled (users reported "Chinese turned into YaHei").</summary>
    private static string? FindBaseModRef(string gameRoot, string scope, List<string> ids)
    {
        foreach (var modsRoot in ResolveModsRoots(gameRoot))
        {
            foreach (var id in ids)
            {
                var modDir = Path.Combine(modsRoot, id);
                if (!Directory.Exists(modDir)) continue;
                var roots = new List<string> { modDir };
                var subs = Directory.GetDirectories(modDir);
                Array.Sort(subs, StringComparer.OrdinalIgnoreCase);   // fixed order: directory enumeration order varies by file system, and reference packs must be reproducible
                roots.AddRange(subs);
                foreach (var root in roots)
                {
                    foreach (var sc in new[] { scope, "root" })
                    {
                        if (string.IsNullOrEmpty(sc)) continue;
                        var p = Path.Combine(root, sc, "ref", "data.win");
                        if (File.Exists(p)) return p;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>Mod root directories that can serve as a baseline glyph source, in priority order: &lt;Neutraled&gt;/mods, then the sibling
    /// "disabled" directories (names starting with mods but not mods itself, e.g. mods.off / mods-off / mods.disabled).</summary>
    private static List<string> ResolveModsRoots(string gameRoot)
    {
        var roots = new List<string>();
        var main = Paths.ModsRoot(gameRoot);
        if (Directory.Exists(main)) roots.Add(main);
        try
        {
            var ntl = Paths.NeutraledRoot(gameRoot);
            var dirs = Directory.GetDirectories(ntl);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                var nm = Path.GetFileName(d);
                if (nm.Equals("mods", StringComparison.OrdinalIgnoreCase)) continue;
                if (!nm.StartsWith("mods", StringComparison.OrdinalIgnoreCase)) continue;
                roots.Add(d);
            }
        }
        catch { /* treat an unreadable directory as absent */ }
        return roots;
    }

    /// <summary>Whether the cache is usable: the cache JSON exists and (the source data.win is missing or the cache is not older than the source).</summary>
    private static bool CanUseCache(string cacheJson, string? refWin)
    {
        try
        {
            if (!File.Exists(cacheJson)) return false;
            if (string.IsNullOrEmpty(refWin) || !File.Exists(refWin)) return true;
            return File.GetLastWriteTimeUtc(cacheJson) >= File.GetLastWriteTimeUtc(refWin);
        }
        catch { return false; }
    }

    /// <summary>Mirrors the baseline glyph pages just extracted into the cache (a failure just means no cache and does not affect this deployment).</summary>
    private static void SaveCache(string srcDir, string cacheDir)
    {
        try
        {
            ResetDir(cacheDir);
            foreach (var f in Directory.GetFiles(srcDir))
                File.Copy(f, Path.Combine(cacheDir, Path.GetFileName(f)), true);
        }
        catch { /* skip it if the cache is not writable */ }
    }

    private static void ResetDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore when a worker is running concurrently */ }
        Directory.CreateDirectory(dir);
    }
}
