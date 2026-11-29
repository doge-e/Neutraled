using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Resolution of the "runtime file source chapter" for timeline artifacts + language-file guard.
///
/// Incident background (real-hardware screenshots from 2026-09-30, ntl_launch_20260930_164037 etc.):
///   the artifact data.win of ntl_timeline_8_…_lab / ntl_timeline_4_…_forest has **chapter 1 lineage**
///   — its obj_initializer2 Create event contains
///      font_add_sprite_ext(921, scr_84_get_lang_string("obj_initializer2_slash_Create_0_gml_2_0"), 0, 2)
///   whereas chapters 3/4/5 use a literal in the same place. At deploy time, runtime files were copied according to the chapter4 declared in mod.json
///   (lang/, audiogroup1.dat, options.ini…), so global.lang_map (loaded by scr_84_lang_load() from
///   <working_directory>lang/lang_<lang>*.json) had no such key → scr_84_get_lang_string returns undefined
///   → font_add_sprite_ext receives undefined → Code Error on the first boot screen (only abort can exit).
///
/// This file does two things:
///   1) ResolveRuntimeChapter: **based on the language keys the artifact data.win actually uses** (keys of the form
///      <name>_gml_<line>_<column> in the GM string table), pick the official chapter with the "best coverage" as the source of runtime files,
///      instead of blindly copying chapterN from mod.json.
///   2) CheckCoverage: pre-deploy guard — if the artifact data.win's language keys are largely missing from the lang/ about to be copied
///      (or boot keys are missing), report an explicit error and make the caller **abort the deployment of that artifact**; never continue silently.
///
/// Why not "allow only when nothing is missing": measured, chapter4's own artifact data.win has 14510 *_gml_* keys,
/// while its bundled lang_en*.json family (lang_en / lang_en_names / lang_en_names_recruitable, 14630 keys each)
/// is already missing 317 of them (≈2.2%, a pre-existing gap between the upstream translation pack and the official text) — zero tolerance would outright block normal chapter4 deployment.
/// So the criterion is: **not a single boot key may be missing**, and **the total missing ratio ≤ MaxMissingRatio**.
/// Measured basis (retested 2026-09-30: node scans data.win by raw bytes for *_gml_* keys + JSON.parse of the three lang_en*.json for the union of keys,
/// same basis as LangFamilyKeys): Lab/Forest (mod.json declares chapter4, artifact has chapter 1 lineage) misses 3923/6202 = 63.3%
/// and misses 1 boot key → blocked; chapter4 itself misses 317/14510 = 2.2% → allowed; chapter1 itself misses 0/6202 → allowed.
/// Note: if lang_ja.json is also included in the union, chapter4 itself is 296/14510 = 2.0%; at runtime the game reads lang_<global.lang>
/// (the translation patch pins global.lang to en), so the criterion uses the lang_en* family basis (t31 review F3).
/// </summary>
public static class TimelineRuntime
{
    /// <summary>Tolerated upper limit for the total missing ratio (exceeding it aborts that artifact). See the measured basis in the class comment.</summary>
    public const double MaxMissingRatio = 0.10;

    /// <summary>Prefix of the language key looked up by the boot object's (obj_initializer2) Create event.</summary>
    public const string BootKeyPrefix = "obj_initializer2_slash_Create_0_gml_";

    private static readonly Regex GmlKeyRe = new(@"[A-Za-z0-9_]{3,}_gml_\d+_\d+", RegexOptions.Compiled);

    private static readonly Dictionary<string, HashSet<string>> WinKeys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, HashSet<string>> LangKeys = new(StringComparer.OrdinalIgnoreCase);

    public static string LangDir(string gameRoot, string chapter) =>
        Path.Combine(Paths.ChapterDir(gameRoot, chapter), "lang");

    /// <summary>Scans data.win's string table and extracts all *_gml_* language keys.
    /// **Does not Load UTMT**: GM's string table is just length-prefixed byte strings, and decoding as latin1 then regex-scanning is enough (measured chapter1 = 6202 keys,
    /// chapter4 = 14510 keys), saving the tens of seconds and 2× memory of loading 137MB. Chunked reads + 256B overlap avoid large string allocations.
    /// Returns an empty set if reading fails (file missing / locked).</summary>
    public static HashSet<string> DataWinLangKeys(string winPath)
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(winPath) || !File.Exists(winPath)) return empty;
        string full;
        try { full = Path.GetFullPath(winPath); } catch { return empty; }
        if (WinKeys.TryGetValue(full, out var cached)) return cached;

        var set = new HashSet<string>(StringComparer.Ordinal);
        var scanOk = true;   // ★ t34 F-1: on failure, the empty set must not be written to the cache
        try
        {
            const int Chunk = 8 << 20;
            const int Overlap = 256;                     // The longest key is ~100 chars; keep enough overlap so it is never cut
            var buf = new byte[Chunk + Overlap];
            using var fs = File.OpenRead(full);
            int keep = 0;
            while (true)
            {
                int read = fs.Read(buf, keep, Chunk);
                if (read <= 0) break;
                int total = keep + read;
                foreach (Match m in GmlKeyRe.Matches(System.Text.Encoding.Latin1.GetString(buf, 0, total)))
                    set.Add(m.Value);
                keep = Math.Min(Overlap, total);
                Array.Copy(buf, total - keep, buf, 0, keep);
            }
        }
        catch (Exception ex)
        {
            // ★ t34 F-1: if a failed scan writes the empty set to the cache, later calls in the same process treat it as "this data.win has no language keys at all",
            //   and the language-file guard then misjudges (blocking or silently allowing). Cache only when the full scan succeeded.
            scanOk = false;
            Console.WriteLine(L("  [警告] 扫描 data.win 语言键失败: {0}（{1}）", full, ex.Message));
        }
        if (scanOk) WinKeys[full] = set;
        return set;
    }

    /// <summary>Key set of a chapter directory's "English language-file family".
    /// The game reads &lt;working_directory&gt;lang/lang_&lt;global.lang&gt;[_names…].json; the translation patch pins global.lang to en,
    /// so the family = the union of lang_en.json + lang_en_names.json + lang_en_names_recruitable.json.
    /// Returns an empty set if the directory/file is missing (empty set = no keys at all → the guard blocks it; it is never silently allowed).</summary>
    public static HashSet<string> LangFamilyKeys(string langDir)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(langDir) || !Directory.Exists(langDir)) return set;
        string full;
        try { full = Path.GetFullPath(langDir); } catch { return set; }
        if (LangKeys.TryGetValue(full, out var cached)) return cached;

        var parseOk = true;   // ★ t34 F-1: if any language file fails to parse, do not cache (an empty / partial set misleads the guard)
        foreach (var f in Directory.GetFiles(full, "lang_en*.json"))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                foreach (var p in doc.RootElement.EnumerateObject()) set.Add(p.Name);
            }
            catch (Exception ex)
            {
                parseOk = false;
                Console.WriteLine(L("  [警告] 解析语言档失败: {0}（{1}）", f, ex.Message));
            }
        }
        if (parseOk) LangKeys[full] = set;
        return set;
    }

    /// <summary>Official chapters usable as a runtime file source (present on this machine + has English language files).</summary>
    public static List<string> CandidateChapters(string gameRoot)
    {
        var list = new List<string>();
        for (int i = 1; i <= Chapters.OfficialCount; i++)
        {
            var ch = "chapter" + i;
            if (!Directory.Exists(Paths.ChapterDir(gameRoot, ch))) continue;
            if (LangFamilyKeys(LangDir(gameRoot, ch)).Count == 0) continue;
            list.Add(ch);
        }
        return list;
    }

    /// <summary>How many of the artifact's language keys are not in this lang family (also reports the number of missing boot keys).</summary>
    public static (int Missing, int Total, int BootMissing) CountMissing(IEnumerable<string> winKeys, HashSet<string> langKeys)
    {
        int total = 0, missing = 0, boot = 0;
        foreach (var k in winKeys)
        {
            total++;
            if (langKeys.Contains(k)) continue;
            missing++;
            if (k.StartsWith(BootKeyPrefix, StringComparison.Ordinal)) boot++;
        }
        return (missing, total, boot);
    }

    /// <summary>Picks the runtime file source chapter by data.win lineage: among the candidate official chapters, choose the one with the "fewest missing language keys".
    /// On a tie, prefer declaredChapter (stable deployment results, no disturbance to existing deployments); with no candidates, return declaredChapter unchanged.</summary>
    public static string ResolveRuntimeChapter(string gameRoot, string baseWinPath, string declaredChapter,
        out int missing, out int total)
    {
        var winKeys = DataWinLangKeys(baseWinPath);
        missing = 0;
        total = winKeys.Count;
        if (winKeys.Count == 0) return declaredChapter;

        var best = declaredChapter;
        var bestMissing = int.MaxValue;
        var declaredMissing = int.MaxValue;
        foreach (var ch in CandidateChapters(gameRoot))
        {
            var m = CountMissing(winKeys, LangFamilyKeys(LangDir(gameRoot, ch))).Missing;
            if (string.Equals(ch, declaredChapter, StringComparison.OrdinalIgnoreCase)) declaredMissing = m;
            if (m < bestMissing) { bestMissing = m; best = ch; }
        }
        if (bestMissing == int.MaxValue) return declaredChapter;                 // No candidates: keep the declaration
        if (declaredMissing == bestMissing) { missing = declaredMissing; return declaredChapter; }  // On a tie, prefer the declared chapter
        missing = bestMissing;
        return best;
    }

    /// <summary>Result of the pre-deploy guard. When Ok=false the caller must abort that artifact's deployment.</summary>
    public readonly record struct Coverage(bool Ok, int Missing, int Total, int BootMissing, string Sample, string LangDir);

    /// <summary>Coverage check of the artifact data.win's language keys against the lang/ about to be copied over.
    /// Ok = not a single boot key missing **and** total missing ratio ≤ MaxMissingRatio.</summary>
    public static Coverage CheckCoverage(string gameRoot, string baseWinPath, string runtimeChapter)
    {
        var dir = LangDir(gameRoot, runtimeChapter);
        var winKeys = DataWinLangKeys(baseWinPath);
        var langKeys = LangFamilyKeys(dir);
        var (missing, total, boot) = CountMissing(winKeys, langKeys);
        var sample = string.Join(", ", winKeys.Where(k => !langKeys.Contains(k)).Take(5));
        // ★ fail-closed: when data.win cannot be read (locked / unsupported format), no *_gml_* key is found ⇒ total==0.
        //   "no keys to judge" must never be treated as "pass" — that would make the guard silently allow exactly when it should raise the alarm (t31 review F2).
        var ok = total > 0 && boot == 0 && Ratio(missing, total) <= MaxMissingRatio;
        return new Coverage(ok, missing, total, boot, sample, dir);
    }

    /// <summary>Error text used when the deploy-time guard fails. **Shared by DeployTimelines and the read-only probe** so that "the error text" matches "the actual deploy behavior"
    /// (acceptance requirement: the error contains the artifact name, missing-key samples, and the target lang directory).</summary>
    public static void PrintGuardFailure(string id, string name, string baseWinPath, string runtimeChapter, Coverage cov)
    {
        Console.WriteLine(L("  [错误] {0}「{1}」: 语言档与产物 data.win 不匹配 —— 中止该产物部署", id, name));
        Console.WriteLine(L("         产物 data.win : {0}", baseWinPath));
        Console.WriteLine(L("         语言档目录     : {0}（运行时章节 {1}）", cov.LangDir, runtimeChapter));
        Console.WriteLine(L("         语言键缺失     : {0}/{1}（引导键缺 {2} 个）", cov.Missing, cov.Total, cov.BootMissing));
        if (cov.Total == 0)
            Console.WriteLine(L("         ★产物 data.win 里扫不出任何语言键（读取失败或格式不支持）—— 无法证明语言档匹配，按「拦下」处理"));
        if (cov.BootMissing > 0)
            Console.WriteLine(L("         ★引导键缺失：游戏启动第一屏必崩 Code Error（obj_initializer2 Create）"));
        if (!string.IsNullOrEmpty(cov.Sample))
            Console.WriteLine(L("         缺失键样例     : {0}", cov.Sample));
    }

    private static double Ratio(int missing, int total) => total == 0 ? 0d : (double)missing / total;


    /// <summary>Read-only probe (--probe-timeline-runtime): **writes nothing to disk, deploys nothing, launches no game**.
    /// For each timeline artifact it prints: artifact data.win path and key count, missing count under the old rule (chapter declared in mod.json),
    /// missing count under the new rule (lineage chapter), missing counts of each candidate chapter, and the guard verdict.
    /// It also shows the "before fix → after fix" comparison, so a single command reproduces acceptance ① and ③.
    /// Return code: 0 = every artifact gets a matching language file; 1 = some artifact is blocked by the guard.</summary>
    public static int RunProbe(string gameRoot, string currentChapter)
    {
        Console.WriteLine(L("===== 时间线运行时血统预检（只读：不写盘、不部署、不启动游戏）====="));
        Console.WriteLine(L("游戏根  : {0}", gameRoot));
        Console.WriteLine(L("当前章节: {0}", currentChapter));

        var prevNoCacheWrite = Mods.NoCacheWrite;
        Mods.NoCacheWrite = true;      // ★ Read-only: scan caches are not written to disk (otherwise ScanMods writes <mods>/../cache/modscan-*.json)
        int guarded = 0, changed = 0, noBase = 0;
        try
        {
            var modsRoot = Paths.ModsRoot(gameRoot);
            var allMods = Mods.ScanMods(modsRoot, currentChapter, includeDisabled: true, allChapters: true);
            var registry = Chapters.BuildRegistry(allMods, currentChapter, gameRoot);   // In memory only: no WriteRegistry call
            var timelines = registry
                .Where(e => e.Kind == "timeline" || !string.IsNullOrEmpty(e.BaseDir))
                .OrderBy(e => e.Order).ThenBy(e => e.Id, StringComparer.Ordinal)
                .ToList();

            var candidates = CandidateChapters(gameRoot);
            Console.WriteLine(L("扫到 mod {0} 个；时间线 / 引用章 {1} 条", allMods.Count, timelines.Count));
            Console.WriteLine(L("候选官方章节（本机存在且有 lang/lang_en*.json）: {0}",
                candidates.Count == 0 ? L("(无)") : string.Join(" ", candidates)));
            Console.WriteLine();

            if (timelines.Count == 0) { Console.WriteLine(L("没有时间线产物，无需修复。")); return 0; }

            int idx = 0;
            foreach (var e in timelines)
            {
                idx++;
                var modsFor = allMods
                    .Where(m => e.Mods.Any(id => string.Equals(id, m.Id, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                var owner = modsFor.FirstOrDefault(m => !string.IsNullOrEmpty(m.Chapter) &&
                                                         !m.Chapter!.Equals("root", StringComparison.OrdinalIgnoreCase));
                var baseOrder = e.Order <= Chapters.OfficialCount ? e.Order : Chapters.OfficialCount;
                var declared = owner?.Chapter ?? ("chapter" + baseOrder);

                string? baseWin = null;
                if (!string.IsNullOrEmpty(e.BaseDir))
                    baseWin = Path.Combine(gameRoot, e.BaseDir.Replace('/', Path.DirectorySeparatorChar), "data.win");
                else if (!string.IsNullOrEmpty(e.OwnData))
                    baseWin = e.OwnData;

                Console.WriteLine(L("[{0}/{1}] {2}  「{3}」", idx, timelines.Count, e.Id, e.Name));
                Console.WriteLine(L("      kind={0}  order={1}  enabled={2}  dir={3}", e.Kind, e.Order, e.Enabled, e.Dir));
                if (baseWin == null || !File.Exists(baseWin))
                {
                    Console.WriteLine(L("      产物 data.win : 缺失（{0}）", baseWin ?? L("未声明 OwnData / BaseDir")));
                    noBase++;
                    Console.WriteLine();
                    continue;
                }

                var winKeys = DataWinLangKeys(baseWin);
                var bootTotal = winKeys.Count(k => k.StartsWith(BootKeyPrefix, StringComparison.Ordinal));
                Console.WriteLine(L("      产物 data.win : {0}（{1} B）", baseWin, new FileInfo(baseWin).Length));
                Console.WriteLine(L("      *_gml_* 语言键: {0} 个（其中引导键 {1} 个）", winKeys.Count, bootTotal));

                var oldCov = CheckCoverage(gameRoot, baseWin, declared);
                Console.WriteLine(L("      旧规则（mod.json 声明 → {0}）: 缺 {1}/{2}（{3:P1}），引导键缺 {4} → {5}",
                    declared, oldCov.Missing, oldCov.Total, Ratio(oldCov.Missing, oldCov.Total), oldCov.BootMissing,
                    oldCov.Ok ? L("可用") : L("部署出去会启动即崩")));
                if (!oldCov.Ok)
                {
                    Console.WriteLine(L("      ↓ 修复前的旧行为：照 mod.json 声明取 {0} → 部署期守卫会**中止该产物部署**，报错原文如下：", declared));
                    PrintGuardFailure(e.Id, e.Name, baseWin, declared, oldCov);
                }

                var runtimeChapter = ResolveRuntimeChapter(gameRoot, baseWin, declared, out _, out _);
                var newCov = CheckCoverage(gameRoot, baseWin, runtimeChapter);
                var same = runtimeChapter.Equals(declared, StringComparison.OrdinalIgnoreCase);
                if (!same) changed++;
                Console.WriteLine(L("      新规则（data.win 血统）: 运行时文件取自 {0}{1} → 缺 {2}/{3}（{4:P1}），引导键缺 {5}",
                    runtimeChapter, same ? L("（与声明一致）") : L("（修复前按声明取 {0}）", declared),
                    newCov.Missing, newCov.Total, Ratio(newCov.Missing, newCov.Total), newCov.BootMissing));

                var parts = new List<string>();
                foreach (var ch in candidates)
                {
                    var m = CountMissing(winKeys, LangFamilyKeys(LangDir(gameRoot, ch))).Missing;
                    parts.Add(L("{0}={1}", ch, m));
                }
                Console.WriteLine(L("      候选章节缺失数: {0}", string.Join("  ", parts)));
                Console.WriteLine(L("      lang 目录       : {0}", newCov.LangDir));
                if (newCov.Ok)
                    Console.WriteLine(L("      守卫判定        : 通过（部署时从 {0} 复制运行时文件）", runtimeChapter));
                else
                {
                    guarded++;
                    Console.WriteLine(L("      守卫判定        : ★拦下 —— 语言档与产物 data.win 不匹配，中止该产物部署"));
                    Console.WriteLine(L("      缺失键样例      : {0}", string.IsNullOrEmpty(newCov.Sample) ? L("(无)") : newCov.Sample));
                    if (newCov.BootMissing > 0)
                        Console.WriteLine(L("      ★引导键缺失 {0} 个：游戏启动第一屏必崩 Code Error（obj_initializer2 Create）", newCov.BootMissing));
                }
                Console.WriteLine();
            }

            Console.WriteLine(L("===== 结论: {0} 条时间线；血统判定与声明不同的 {1} 条；守卫拦下 {2} 条；产物缺失 {3} 条 =====",
                timelines.Count, changed, guarded, noBase));
            if (guarded > 0)
                Console.WriteLine(L("  ↑ 被拦下的产物在修复前会被部署出去 → 启动第一屏 Code Error（旧行为）；现在直接中止，不打坏产物。"));
            else
                Console.WriteLine(L("  全部产物的运行时文件都能按 data.win 血统取到匹配的语言档。"));
            return guarded > 0 ? 1 : 0;
        }
        finally { Mods.NoCacheWrite = prevNoCacheWrite; }
    }
}
