using System.Text;
using System.Text.Json;
using UndertaleModLib;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Content-level self-check: **language text × font glyph coverage**.
///
/// Why it is needed (lesson from live testing on 2026-09-25):
/// The translation pack replaced lang/lang_en.json with Chinese, but the wrong base was chosen → fnt_main had only 95 ASCII glyphs
/// (the correct base is a Chinese pixel font with 3580 glyphs) → **not a single character could be drawn** in the chapter (the whole legend was blank).
/// Yet every automated check was **all green** at the time — lint / doctor / smoke / deployment self-check (DeploySelfCheck) all only looked at
/// "is the injection complete, are the objects bound", and **never at "can the text actually be drawn"**.
/// So "all tests pass" and "nothing is visible in the game" were true at the same time.
///
/// Criterion: for each target, compute the coverage of "the character set the game really displays" against "the font glyph set":
///   - Chapters: all string values in lang/lang_en.json (the game's default English language file; a translation replaces this file)
///   - root: the Chinese entries in Neutraled/api/ntl_i18n_init.gml + the chapter names in chapters.json
///     (the chapter selector / console UI is drawn with exactly these texts)
/// Insufficient coverage means failure, and the **sample characters that cannot be rendered** are listed — so it is obvious at a glance that "the font has not caught up with the text".
///
/// Usage: ntl-gui.exe --content-check [--chapter all|root|chapterN] [--out report.json]
/// Returns 0 = all passed; 1 = at least one target failed.
/// </summary>
public static class ContentCheck
{
    /// <summary>Coverage at or above this value counts as passing.</summary>
    public const double PassCoverage = 0.99;
    /// <summary>Below this value counts as failing; anything in between is a warning.</summary>
    public const double WarnCoverage = 0.90;
    /// <summary>Maximum number of missing sample characters to list.</summary>
    public const int SampleMax = 24;

    public sealed class FontStat
    {
        public string Name { get; set; } = "";
        public int Glyphs { get; set; }
        public double Coverage { get; set; }
        public bool HasSpace { get; set; }
        public int SpaceShift { get; set; } = -1;
    }

    public sealed class Report
    {
        public string Chapter { get; set; } = "";
        public string Win { get; set; } = "";
        public long WinBytes { get; set; }
        public string Source { get; set; } = "";
        public int NeedChars { get; set; }
        public int NeedCjk { get; set; }
        public double BestCoverage { get; set; }
        public string BestFont { get; set; } = "";
        public int MainGlyphs { get; set; }
        public double MainCoverage { get; set; }
        public int MissingCount { get; set; }
        public string MissingSample { get; set; } = "";
        public List<FontStat> Fonts { get; set; } = new();
        /// <summary>pass / warning / failure / skipped</summary>
        public string Verdict { get; set; } = "";
        public string Detail { get; set; } = "";
        public bool Ok => Verdict == "pass";
    }

    // ------------------------------------------------------------------ Entry point

    public static int Run(string gameRoot, string chapterArg, string? outPath = null)
    {
        var targets = ResolveTargets(gameRoot, chapterArg);
        Console.WriteLine(L("===== 内容级自检（语言文本 × 字体字形）====="));
        Console.WriteLine(L("  检查目标: ") + string.Join(" ", targets));
        Console.WriteLine(L("  判据: 需要渲染的字符中，能被字体画出的比例（>= ") + Pct(PassCoverage) + L(" 通过 / >= ") + Pct(WarnCoverage) + L(" 警告）"));
        var reports = new List<Report>();
        int fails = 0, warns = 0;

        foreach (var chapter in targets)
        {
            Report rep;
            try { rep = CheckTarget(gameRoot, chapter, null, verbose: true,
                rootUiOnly: string.Equals(chapter, "root", StringComparison.OrdinalIgnoreCase)); }
            catch (Exception ex)
            {
                rep = new Report { Chapter = chapter, Verdict = "failure", Detail = L("自检本身抛异常 —— ") + Describe(ex) };
                Console.WriteLine("[" + chapter + L("] 失败: ") + rep.Detail);
            }
            reports.Add(rep);
            if (rep.Verdict == "failure") fails++;
            else if (rep.Verdict == "warning") warns++;
        }

        Console.WriteLine(L("结果: ") + (fails == 0
            ? (warns == 0 ? L("全部通过（") + reports.Count + L(" 个目标）") : L("通过但含 ") + warns + L(" 个警告（") + reports.Count + L(" 个目标）"))
            : L("发现严重问题（失败 ") + fails + L(" 项") + (warns > 0 ? L("，警告 ") + warns + L(" 项") : "") + L("）")));

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
                File.WriteAllText(outPath, JsonSerializer.Serialize(reports, Paths.Json), Encoding.UTF8);
                Console.WriteLine(L("  JSON 报告: ") + Path.GetFullPath(outPath));
            }
            catch (Exception ex) { Console.WriteLine(L("  [警告] 写 JSON 报告失败: ") + Describe(ex)); }
        }
        return fails == 0 ? 0 : 1;
    }

    /// <summary>Checks a single target. When loaded is non-null, reuse the UndertaleData the caller has already loaded (avoids loading the large artifact a second time).</summary>
    public static Report CheckTarget(string gameRoot, string chapter, UndertaleData? loaded, bool verbose, string? winOverride = null, bool rootUiOnly = false)
    {
        var rep = new Report { Chapter = chapter };
        var win = string.IsNullOrWhiteSpace(winOverride) ? Paths.ChapterDataWin(gameRoot, chapter) : winOverride!;
        rep.Win = win;

        if (!File.Exists(win))
        {
            rep.Verdict = "skipped";
            rep.Detail = L("产物不存在");
            if (verbose) Console.WriteLine("[" + chapter + L("] 跳过 —— 产物不存在: ") + win);
            return rep;
        }
        rep.WinBytes = new FileInfo(win).Length;

        // ---------- 1. Characters that need rendering ----------
        var (need, source) = NeedChars(gameRoot, chapter, win);
        rep.Source = source;
        rep.NeedChars = need.Count;
        rep.NeedCjk = need.Count(IsCjk);
        if (need.Count == 0)
        {
            rep.Verdict = "skipped";
            rep.Detail = L("取不到需要渲染的文本（") + source + L("）");
            if (verbose) Console.WriteLine("[" + chapter + L("] 跳过 —— ") + rep.Detail);
            return rep;
        }

        // ---------- 2. Font glyphs ----------
        var data = loaded ?? Injector.Load(win);
        try
        {
            foreach (var f in data.Fonts)
            {
                var name = f.Name?.Content ?? L("(无名)");
                var glyphs = new HashSet<int>();
                if (f.Glyphs != null) foreach (var g in f.Glyphs) if (g != null) glyphs.Add(g.Character);
                int covered = 0;
                foreach (var c in need) if (glyphs.Contains(c)) covered++;
                var st = new FontStat
                {
                    Name = name,
                    Glyphs = glyphs.Count,
                    Coverage = covered / (double)need.Count
                };
                if (glyphs.Contains(0x20))
                {
                    st.HasSpace = true;
                    var sp = f.Glyphs?.FirstOrDefault(g => g != null && g.Character == 0x20);
                    if (sp != null) st.SpaceShift = sp.Shift;
                }
                rep.Fonts.Add(st);
            }

        // ---------- 3. Verdict ----------
        var best = rep.Fonts.OrderByDescending(x => x.Coverage).ThenByDescending(x => x.Glyphs).FirstOrDefault();
        var main = rep.Fonts.FirstOrDefault(x => x.Name == "fnt_main")
                   ?? rep.Fonts.FirstOrDefault(x => x.Name != null && x.Name.StartsWith("fnt_main", StringComparison.OrdinalIgnoreCase));
        rep.BestCoverage = best?.Coverage ?? 0;
        rep.BestFont = best?.Name ?? L("(无字体)");
        rep.MainGlyphs = main?.Glyphs ?? 0;
        rep.MainCoverage = main?.Coverage ?? 0;

        var missing = new List<char>();
        if (best != null)
        {
            // Missing samples are taken from the **verdict font**: if the main font exists, report what the main font is missing; otherwise report the best font
            var keep = new HashSet<int>();
            foreach (var f in data.Fonts)
            {
                var fn = f.Name?.Content ?? "";
                bool use = rep.MainGlyphs > 0 ? fn == "fnt_main" : fn == best.Name;
                if (use && f.Glyphs != null)
                    foreach (var g in f.Glyphs) if (g != null) keep.Add(g.Character);
            }
            foreach (var c in need) if (!keep.Contains(c)) missing.Add(c);
        }
        missing.Sort();
        rep.MissingCount = missing.Count;
        rep.MissingSample = string.Concat(missing.Take(SampleMax));
        }
        finally
        {
            // Must be released only after **all** data accesses (measured: reading data after Dispose causes an NRE)
            if (loaded == null) (data as IDisposable)?.Dispose();
        }

        // The criterion is based on the **main font**: in-game text (legends / save UI / menus) is drawn with fnt_main.
        // Looking only at the "best font" would let false passes through (fnt_main is ASCII and some miscellaneous font happens to cover the text).
        bool mainOk = rep.MainGlyphs > 0 && rep.MainCoverage >= PassCoverage;
        if (mainOk) rep.Verdict = "pass";
        else if (rep.BestCoverage >= WarnCoverage) rep.Verdict = "warning";
        else rep.Verdict = "failure";
        if (!mainOk && rep.MainGlyphs > 0 && rep.MainCoverage < WarnCoverage && rep.BestCoverage >= PassCoverage)
            // "Main font insufficient but a substitute exists" counts as a warning only when **the substitute is itself a font used for in-game text**
            // (ja's fnt_ja_*, the fnt_main swapped to CJK in translation packs, …). Otherwise in-game text still cannot draw a single character,
            // so record "failure" — this matches the deployment self-check's criterion (we hit this: running --content-check for chapter1 alone reported "warning",
            // while the same item in --deploy-all's self-check was [failure] exit 1 — the two verdict systems contradicted each other).
            rep.Verdict = IsGameTextFont(rep.BestFont) ? "warning" : "failure";
        // root is our own chapter selector: every character it draws (api/ntl_i18n_*.gml + lang/lang_*.json) goes through
        // the ntl_font_* fonts and has nothing to do with the game's own fnt_main; and in the synthesized base fnt_main has only 96 ASCII glyphs
        // (translated text brings its own fonts), so the verdict here is based on "our font coverage"; otherwise every deployment would falsely fail with exit 1.
        if (rootUiOnly && !string.IsNullOrEmpty(rep.BestFont) && rep.BestFont.StartsWith("ntl_font_") && rep.BestCoverage >= PassCoverage)
            rep.Verdict = "pass";

        rep.Detail = L("需要 ") + rep.NeedChars + L(" 个字符（CJK ") + rep.NeedCjk + L("）；fnt_main 覆盖 ") + Pct(rep.MainCoverage)
                     + L("（") + rep.MainGlyphs + L(" 字形）")
                     + (rep.MainGlyphs == 0 ? L("【产物里没有 fnt_main】") : "")
                     + L("；最佳字体 ") + rep.BestFont + L(" 覆盖 ") + Pct(rep.BestCoverage)
                     + L("；缺 ") + rep.MissingCount + L(" 个（按") + (rep.MainGlyphs > 0 ? "fnt_main" : rep.BestFont) + L("）");

        if (verbose) Print(rep, source);
        return rep;
    }

    private static void Print(Report rep, string source)
    {
        Console.WriteLine();
        Console.WriteLine("[" + rep.Chapter + "] " + (rep.WinBytes / 1048576.0).ToString("0.0") + " MB  " + rep.Win);
        Console.WriteLine(L("  文本来源: ") + source);
        Console.WriteLine(L("  需要渲染: ") + rep.NeedChars + L(" 个字符（其中 CJK ") + rep.NeedCjk + L("）"));
        foreach (var f in rep.Fonts.OrderByDescending(x => x.Coverage))
        {
            var line = "    " + f.Name.PadRight(18) + " Glyphs=" + f.Glyphs.ToString().PadLeft(6)
                       + L("  覆盖 ") + Pct(f.Coverage).PadLeft(7);
            if (f.Name.StartsWith("fnt_main", StringComparison.OrdinalIgnoreCase))
                line += L("   [主字体]");
            if (f.Name.StartsWith("fnt_main", StringComparison.OrdinalIgnoreCase))
                line += f.HasSpace ? L("  空格 Shift=") + f.SpaceShift + (f.SpaceShift <= 0 ? L(" ⚠(过窄/缺失 → 英文单词会粘连)") : "") : L("  ⚠ 无空格字形");
            Console.WriteLine(line);
        }
        if (rep.MissingCount > 0)
            Console.WriteLine(L("  渲染不出来的样例（") + Math.Min(rep.MissingCount, SampleMax) + "/" + rep.MissingCount + L("）: ") + rep.MissingSample);
        Console.WriteLine(L("  判定: ") + (rep.Verdict == "pass" ? L("通过") : rep.Verdict == "warning" ? L("警告") : rep.Verdict == "skipped" ? L("跳过") : L("失败")) + " —— " + rep.Detail);
    }

    // ------------------------------------------------------------------ Text source

    /// <summary>Collects "the character set the game really displays". Chapters = all string values in lang/lang_en.json;
    /// root = Neutraled's i18n entries + the chapter names in chapters.json.</summary>
    internal static (HashSet<char> chars, string source) NeedChars(string gameRoot, string chapter, string win)
    {
        var chars = new HashSet<char>();
        var src = new List<string>();

        if (!chapter.Equals("root", StringComparison.OrdinalIgnoreCase))
        {
            var langDir = Path.Combine(Path.GetDirectoryName(win) ?? "", "lang");
            var langFile = Path.Combine(langDir, "lang_en.json");
            if (!File.Exists(langFile))
            {
                // Fallback: take the largest lang_*.json (the game's default English file; if none exists, take one that best represents the text)
                var cand = Directory.Exists(langDir)
                    ? Directory.GetFiles(langDir, "lang_*.json").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault()
                    : null;
                if (cand != null) { langFile = cand; }
            }
            if (File.Exists(langFile))
            {
                AddJsonStrings(chars, langFile);
                src.Add(Path.GetFileName(langFile) + L(" 的全部字符串值"));
            }
            else src.Add(L("(找不到语言文件: ") + langDir + ")");
            // ★ Our UI texts (the "Mod settings" row in CONFIG / submenu 51 panel / chapter selector / console)
            //   are drawn with **the game's own mainbig font** — these characters are not in the game's lang files,
            //   so they must be merged into the character set; otherwise the font patch misses them and the UI shows holes on real hardware
            //   (measured: the UI texts contain 466 non-ASCII characters that are not in chapter1's lang_en.json).
            AddNeutraledUiChars(chars, gameRoot, src);
            return (chars, string.Join(" + ", src));
        }

        // root: our UI texts (i18n) + chapter names
        var i18n = Path.Combine(Paths.NeutraledRoot(gameRoot), "api", "ntl_i18n_init.gml");
        if (File.Exists(i18n))
        {
            foreach (var c in File.ReadAllText(i18n)) if (!char.IsWhiteSpace(c)) chars.Add(c);
            src.Add("api/ntl_i18n_init.gml");
        }
        var chaptersJson = Path.Combine(Paths.NeutraledRoot(gameRoot), "chapters.json");
        if (File.Exists(chaptersJson))
        {
            AddJsonStrings(chars, chaptersJson);
            src.Add(L("chapters.json 的章节名"));
        }
        // ★ Translations from external language packs (lang/lang_*.json) must also be renderable — validating only against the zh i18n
        //   cannot detect glyph gaps unique to Traditional Chinese / Japanese (measured: the zh-TW UI was full of holes).
        var packDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "lang");
        if (Directory.Exists(packDir))
        {
            var packs = Directory.GetFiles(packDir, "lang_*.json");
            foreach (var p in packs) AddJsonStrings(chars, p);
            if (packs.Length > 0) src.Add("lang/lang_*.json (" + packs.Length + ")");
        }
        AddNeutraledUiChars(chars, gameRoot, src);
        return (chars, src.Count == 0 ? L("(没有可用的文本来源)") : string.Join(" + ", src));
    }

    internal static void AddJsonStrings(HashSet<char> into, string jsonPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var sb = new StringBuilder();
        Collect(doc.RootElement, sb);
        foreach (var c in sb.ToString()) if (!char.IsWhiteSpace(c)) into.Add(c);
    }

    /// <summary>Neutraled's own UI text character set: **string literals** in api/**.gml + lang/lang_*.json translations + chapters.json chapter names.
    /// ★ Why not scan whole files: arrows / asterisks / boxes in source comments are never displayed, and counting them only drags the coverage verdict down (or even causes false failures).
    /// ★ Why chapter names count too: the "Mod settings" row in CONFIG and the submenu 51 panel are drawn with the game's own mainbig font
    ///   (the font patch stuffs CJK glyphs into fnt_mainbig/fnt_main); these characters are not in the game's lang files, so missing them leaves holes.</summary>
    internal static void AddNeutraledUiChars(HashSet<char> into, string gameRoot, List<string> src)
    {
        var root = Paths.NeutraledRoot(gameRoot);
        int n = 0;
        foreach (var dir in new[] { Path.Combine(root, "api"), Path.Combine(root, "api", "events") })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.gml"))
            {
                foreach (System.Text.RegularExpressions.Match m in StrLit.Matches(File.ReadAllText(f)))
                    foreach (var c in m.Groups[1].Value) if (!char.IsWhiteSpace(c)) { into.Add(c); n++; }
            }
        }
        if (n > 0) src.Add("api/**.gml UI strings");
        // ★ The mod's own UI texts (string literals in mods/<mod>/<author>/<chapter>/gml/*.gml):
        //   when a mod author adds items to Neutraled's "Mod settings" panel (api/ntl_menu_add.gml), they write their own texts,
        //   and those characters are drawn with the game font too ⇒ unless they are merged into the character set, a Chinese mod UI shows holes on real hardware.
        //   Only gml/ (hand-written scripts by the author) is scanned, **patches/ is not** (finished code decompiled from whole-package mods,
        //   whose strings are largely the game's own internal markers; counting them only drags the coverage verdict down).
        var modsRoot = Path.Combine(root, "mods");
        if (Directory.Exists(modsRoot))
        {
            int mn = 0;
            foreach (var d1 in Directory.GetDirectories(modsRoot))
                foreach (var d2 in Directory.GetDirectories(d1))
                    foreach (var d3 in Directory.GetDirectories(d2))
                    {
                        var gdir = Path.Combine(d3, "gml");
                        if (!Directory.Exists(gdir)) continue;
                        foreach (var f in Directory.GetFiles(gdir, "*.gml"))
                        {
                            foreach (System.Text.RegularExpressions.Match m in StrLit.Matches(File.ReadAllText(f)))
                                foreach (var c in m.Groups[1].Value) if (!char.IsWhiteSpace(c)) { into.Add(c); mn++; }
                        }
                    }
            if (mn > 0) src.Add("mods/**/gml/*.gml mod strings");
        }
        var packDir = Path.Combine(root, "lang");
        if (Directory.Exists(packDir))
        {
            var packs = Directory.GetFiles(packDir, "lang_*.json");
            foreach (var f in packs) AddJsonStrings(into, f);
            if (packs.Length > 0) src.Add("lang/lang_*.json (" + packs.Length + ")");
        }
        var cj = Path.Combine(root, "chapters.json");
        if (File.Exists(cj)) { AddJsonStrings(into, cj); src.Add("chapters.json chapter names"); }
    }

    /// <summary>Double-quoted string literals in GML source (allowing \" escapes).</summary>
    private static readonly System.Text.RegularExpressions.Regex StrLit =
        new System.Text.RegularExpressions.Regex("\"((?:[^\"\\\\]|\\\\.)*)\"", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static void Collect(JsonElement el, StringBuilder sb)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                var s = el.GetString();
                if (!string.IsNullOrEmpty(s)) sb.Append(s).Append('\n');
                break;
            case JsonValueKind.Object:
                foreach (var p in el.EnumerateObject()) Collect(p.Value, sb);
                break;
            case JsonValueKind.Array:
                foreach (var it in el.EnumerateArray()) Collect(it, sb);
                break;
        }
    }

    // ------------------------------------------------------------------ Utilities

    private static List<string> ResolveTargets(string gameRoot, string chapterArg)
    {
        if (!string.IsNullOrWhiteSpace(chapterArg) && !chapterArg.Equals("all", StringComparison.OrdinalIgnoreCase))
            return new List<string> { chapterArg.Trim() };
        var list = new List<string> { "root" };
        for (int i = 1; i <= 7; i++)
        {
            var ch = "chapter" + i;
            if (File.Exists(Paths.ChapterDataWin(gameRoot, ch))) list.Add(ch);
        }
        return list;
    }

    /// <summary>CJK test (including Extension A and the compatibility area; good enough).</summary>
    public static bool IsCjk(char c) =>
        (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) ||
        (c >= 0xF900 && c <= 0xFAFF) || (c >= 0x3000 && c <= 0x303F) || (c >= 0xFF00 && c <= 0xFFEF);

    /// <summary>Whether this font name is one that "in-game text / menus / legends really use for drawing".
    /// Only when one of these fonts covers the text does a missing glyph count as a warning only; our own ntl_font_* do not count (in-game text does not use them).</summary>
    private static bool IsGameTextFont(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name == "fnt_main" || name == "fnt_mainbig" || name == "fnt_small" || name == "fnt_legend") return true;
        return name.StartsWith("fnt_ja_", StringComparison.Ordinal) || name.StartsWith("fnt_mx_", StringComparison.Ordinal);
    }

    private static string Pct(double v) => (v * 100).ToString("0.0") + "%";

    private static string Describe(Exception ex)
    {
        var msg = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ");
        if (msg.Length > 300) msg = msg.Substring(0, 300) + "…";
        var frame = "";
        try
        {
            var st = ex.StackTrace ?? "";
            var m = System.Text.RegularExpressions.Regex.Match(st, @"ContentCheck\.cs:line (\d+)");
            if (m.Success) frame = "  @ ContentCheck.cs:" + m.Groups[1].Value;
            else
            {
                var line = st.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Contains("Neutraled.Builder")) ?? "";
                if (line.Length > 200) line = line.Substring(0, 200);
                frame = line.Length > 0 ? "  @ " + line : "";
            }
        }
        catch { }
        return ex.GetType().Name + ": " + msg + frame;
    }
}
