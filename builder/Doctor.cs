using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Neutraled self-check tool (--doctor)
///
/// Why it exists: Neutraled's failure mode is mostly "silent breakage" -- no error, no crash,
/// but the feature simply does not work. On 2026-09-21 twelve bugs were hit in one day, nine of them this kind,
/// each taking 20+ rounds to chase down on average. This tool compresses that work to 10 seconds.
///
/// Checks:
///   1. Host function completeness (__x registered but no branch in ntl_lua_host)
///   2. Script compilation completeness (file name = function name; are they all inside data.win)
///   3. Unreachable code (code after return)
///   4. Undefined variables (old-style scripts using an undeclared _x)
///   5. Deployment target consistency (timestamp difference between root and chapterN)
///   6. mod loading verification (can the scripts be discovered)
///   7. Empty catch blocks (exceptions silently swallowed)
///   8. Vanilla backup (backup) hygiene (baseline ledger / canonical+mirror polluted by artifacts)
/// </summary>
public static class Doctor
{
    public sealed class Issue
    {
        public string Level = "warn";   // error / warn / info
        public string Check = "";
        public string Detail = "";
        public string Hint = "";
    }

    public sealed class Report
    {
        public List<Issue> Issues = new();
        public int ChecksRun = 0;
        public int Passed = 0;

        public void Add(string level, string check, string detail, string hint = "")
            => Issues.Add(new Issue { Level = level, Check = check, Detail = detail, Hint = hint });

        public int Count(string level) => Issues.Count(i => i.Level == level);
    }

    public static Report Run(string gameRoot)
    {
        var rep = new Report();
        var ntl = Paths.NeutraledRoot(gameRoot);
        var api = Path.Combine(ntl, "api");

        // Do not blow up the stack when there is no api/ (with --game pointed at an empty dir or a half-installed setup the doctor should report an error, not throw).
        // Measured 2026-09-29: with api/ absent, Doctor.CheckScripts throws DirectoryNotFoundException
        // from Directory.GetFiles, prints a call stack and exits 1. Script checks are skipped individually; config/deploy checks still run.
        if (!Directory.Exists(api))
            rep.Add("error", L("安装"), L("找不到 api/ 目录: {0}", api),
                    L("--doctor 应在已安装 Neutraled 的游戏根里运行；缺少 api/ 时脚本类检查会跳过。"));

        Console.WriteLine(L("===== Neutraled 自检 (doctor) ====="));
        Console.WriteLine();

        // ---------- 1. Host function completeness ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[1/9] 宿主函数完整性..."));
        CheckHostFunctions(api, rep);

        // ---------- 2. Script compilation completeness ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[2/9] 脚本完整性..."));
        CheckScripts(api, rep);

        // ---------- 3. Unreachable code ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[3/9] 不可达代码..."));
        CheckUnreachable(api, rep);

        // ---------- 4. Undefined variables ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[4/9] 变量定义..."));
        CheckVariables(api, rep);

        // ---------- 5. Deployment target consistency ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[5/9] 部署目标一致性..."));
        CheckDeployTargets(gameRoot, rep);

        // ---------- 6. config.json completeness ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[6/9] config.json 完整性..."));
        CheckConfigJson(gameRoot, rep);

        // ---------- 7. mod loading verification ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[7/9] mod 加载..."));
        CheckMods(ntl, rep);

        // ---------- 7. Empty catch ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[8/9] 异常处理..."));
        CheckEmptyCatch(api, rep);

        // ---------- 9. Vanilla backup (backup) hygiene ----------
        rep.ChecksRun++;
        Console.WriteLine(L("[9/9] 原版备份卫生..."));
        CheckBackupBaseline(gameRoot, rep);

        // ---------- Report ----------
        Console.WriteLine();
        Console.WriteLine(L("===== 结果 ====="));
        if (rep.Issues.Count == 0)
        {
            Console.WriteLine(L("  ✅ 全部检查通过，没有发现问题"));
            return rep;
        }

        foreach (var lvl in new[] { "error", "warn", "info" })
        {
            var list = rep.Issues.Where(i => i.Level == lvl).ToList();
            if (list.Count == 0) continue;
            var tag = lvl == "error" ? L("❌ 错误") : lvl == "warn" ? L("⚠️ 警告") : L("ℹ️ 提示");
            Console.WriteLine();
            Console.WriteLine(L("  {0}（{1}）:", tag, list.Count));
            foreach (var i in list)
            {
                Console.WriteLine($"    [{i.Check}] {i.Detail}");
                if (i.Hint.Length > 0) Console.WriteLine($"        → {i.Hint}");
            }
        }

        Console.WriteLine();
        Console.WriteLine(L("  统计: {0} 错误 / {1} 警告 / {2} 提示", rep.Count("error"), rep.Count("warn"), rep.Count("info")));
        return rep;
    }

    // ============ 1. Host function completeness ============
    private static void CheckHostFunctions(string apiDir, Report rep)
    {
        if (!Directory.Exists(apiDir)) return;   // no api/: Run reports it once, skip silently here
        var hostFile = Path.Combine(apiDir, "ntl_call_host.gml");
        var luaHostFile = Path.Combine(apiDir, "ntl_lua_host.gml");
        if (!File.Exists(hostFile)) { rep.Add("error", L("宿主"), L("找不到 ntl_call_host.gml")); return; }

        var callHost = File.ReadAllText(hostFile);
        var luaHost = File.Exists(luaHostFile) ? File.ReadAllText(luaHostFile) : "";

        // 1) Collect every name registered by ntl_lua_fn_host("__x")
        var registered = new HashSet<string>();
        foreach (var f in Directory.GetFiles(apiDir, "*.gml"))
        {
            var src = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(src, @"ntl_lua_fn_host\s*\(\s*""([^""]+)"""))
                registered.Add(m.Groups[1].Value);
        }

        // 2) Collect the branches implemented in ntl_lua_host (__xxx literals + prefix checks)
        var implemented = new HashSet<string>();
        foreach (Match m in Regex.Matches(luaHost, @"""(__[a-z0-9_]+)"""))
            implemented.Add(m.Groups[1].Value);
        // Prefix-style implementation (string_copy(_name, 1, N) == "__pfx_")
        var prefixes = new List<string>();
        foreach (Match m in Regex.Matches(luaHost, @"==\s*""(__[a-z0-9]+_)"""))
            prefixes.Add(m.Groups[1].Value);

        var missing = new List<string>();
        foreach (var name in registered)
        {
            if (implemented.Contains(name)) continue;
            if (prefixes.Any(p => name.StartsWith(p))) continue;
            if (callHost.Contains(name)) continue;
            // ★ Real function names (e.g. ntl_screenshot): ntl_lua_host has a generic fallback that uses asset_get_index to find the script
            var scriptFile = Path.Combine(apiDir, name + ".gml");
            if (File.Exists(scriptFile)) continue;
            if (name.StartsWith("__co_")) continue;   // coroutines are dispatched in ntl_call_host
            if (name.StartsWith("__loaded_")) continue;
            missing.Add(name);
        }

        if (missing.Count > 0)
        {
            rep.Add("error", L("宿主"), L("注册但无实现: {0}", string.Join(", ", missing.Take(10))) +
                    (missing.Count > 10 ? L(" 等 {0} 个", missing.Count) : ""),
                    L("这些调用会静默返回 undefined。在 ntl_lua_host 或 ntl_call_host 里补分支。"));
        }
        else
        {
            rep.Add("info", L("宿主"), L("✅ {0} 个宿主函数都有对应实现", registered.Count));
        }
    }

    // ============ 2. Script completeness ============
    private static void CheckScripts(string apiDir, Report rep)
    {
        if (!Directory.Exists(apiDir)) return;   // no api/: Run reports it once, skip silently here
        var files = Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories);
        int mismatch = 0;
        var examples = new List<string>();

        foreach (var f in files)
        {
            var baseName = Path.GetFileNameWithoutExtension(f);
            // files under events/ are not "function scripts"
            if (f.Contains($"{Path.DirectorySeparatorChar}events{Path.DirectorySeparatorChar}")) continue;

            // ★ Real problem detection: the script should **define** a function with the same name (or it is an event/bootstrap script)
            var src = File.ReadAllText(f);
            // Bootstrap scripts (like scr_ntl_init, prepended to events by the builder) do not count
            if (baseName.StartsWith("scr_")) continue;
            // Old-style scripts must contain "function <name>" or mention it in a comment (lenient)
            bool mentions = src.Contains(baseName);
            if (!mentions)
            {
                mismatch++;
                if (examples.Count < 8) examples.Add(baseName);
            }
        }

        if (mismatch > 0)
            rep.Add("warn", L("脚本"), L("{0} 个脚本的文件头没提到自己的函数名: {1}", mismatch, string.Join(", ", examples)),
                    L("GML 要求文件名 == 函数名，否则跨脚本调用会静默失败。"));
        else
            rep.Add("info", L("脚本"), L("✅ {0} 个脚本文件名规范", files.Length));
    }

    // ============ 3. Unreachable code ============
    private static void CheckUnreachable(string apiDir, Report rep)
    {
        if (!Directory.Exists(apiDir)) return;   // no api/: Run reports it once, skip silently here
        var hits = new List<string>();
        foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(f);
            // Only look at "old-style scripts" (a top-level return terminates the whole script)
            var lines = File.ReadAllLines(f);
            int depth = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i].Trim();
                if (t.StartsWith("//")) continue;

                // ★ Only depth == 0 and return at the start of a line counts (indented return sits inside if/for)
                bool isTopReturn = depth == 0
                                    && Regex.IsMatch(lines[i], @"^return\b")   // must be at the start of the line (no indentation)
                                    && !Regex.IsMatch(lines[i], @"^\s+");
                if (isTopReturn)
                {
                    int rest = 0;
                    for (int j = i + 1; j < lines.Length; j++)
                    {
                        var r = lines[j].Trim();
                        if (r.Length == 0 || r.StartsWith("//")) continue;
                        rest++;
                    }
                    if (rest > 0)
                        hits.Add(L("{0}:{1} 之后还有 {2} 行", name, i + 1, rest));
                    break;
                }
                depth += t.Count(c => c == '{') - t.Count(c => c == '}');
                if (depth < 0) depth = 0;
            }
        }

        if (hits.Count > 0)
            rep.Add("warn", L("不可达"), L("{0} 处顶层 return 之后还有代码: {1}", hits.Count, string.Join("; ", hits.Take(5))),
                    L("顶层 return 会终止整个脚本，后面的注册代码永不执行（stdlib2 就在这踩过）。"));
        else
            rep.Add("info", L("不可达"), L("✅ 没有发现 return 后代码"));
    }

    // ============ 4. Variable definitions ============
    private static void CheckVariables(string apiDir, Report rep)
    {
        if (!Directory.Exists(apiDir)) return;   // no api/: Run reports it once, skip silently here
        var hits = new List<string>();
        foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(f);
            var src = File.ReadAllText(f);

            // Undeclared local variables (since 2026-09-27 the same scan as lint rule 16):
            //   _k missing var _k = argument[0] -> a Code Error as soon as the real game enters the CONFIG page;
            //   _a4 missing var _a4 = ... -> any mod calling __love_gfx_rectangle blows up.
            foreach (var (nm, line) in LintRules4.ScanFile(f))
                hits.Add(L("{0}:{1} 用了未声明的 {2}", name, line, nm));
        }

        if (hits.Count > 0)
            rep.Add("error", L("变量"), L("{0} 处未定义变量: {1}", hits.Count, string.Join("; ", hits.Take(5))),
                    L("GML 不报编译错，运行时才炸（还被崩溃隔离吞掉）。"));
        else
            rep.Add("info", L("变量"), L("✅ 未发现明显的未定义变量"));
    }

    // ============ 5. Deployment target consistency ============
    private static void CheckDeployTargets(string gameRoot, Report rep)
    {
        var rootWin = Path.Combine(gameRoot, "data.win");
        var pairs = new[] { "chapter1", "chapter2", "chapter3", "chapter4", "chapter5" };

        if (!File.Exists(rootWin))
        {
            rep.Add("warn", L("部署"), L("root/data.win 不存在"), L("先运行 --deploy --chapter root"));
            return;
        }

        var rootTime = File.GetLastWriteTime(rootWin);
        var stale = new List<string>();
        foreach (var ch in pairs)
        {
            var p = Path.Combine(gameRoot, ch + "_" + Paths.ChapterSuffix(gameRoot), "data.win");
            if (!File.Exists(p)) continue;
            var t = File.GetLastWriteTime(p);
            var days = Math.Abs((rootTime - t).TotalHours);
            if (days > 48)   // only warn past 2 days
                stale.Add(L("{0}（差 {1:F0} 小时）", ch, days));
        }

        if (stale.Count > 0)
            rep.Add("warn", L("部署"), L("root 与章节的时间差较大: {0}", string.Join(", ", stale)),
                    L("如果游戏停在章节选择器，跑的是 root 的代码。部署时务必两个目标都做。"));
        else
            rep.Add("info", L("部署"), L("✅ root 与章节部署时间接近"));
    }

    // ============ 6. config.json completeness ============
    /// <summary>Duplicate key detection: JsonObject is a dictionary, so duplicate keys make **every** command that reads config throw at startup:
    /// "An item with the same key has already been added" (measured: --plugin-hooks / --lang-coverage /
    /// --plugin-list all crash; --lint / --version do not read config, so they look fine).
    /// Cause: see api/ntl_config_set_lang.gml: the old test was "text unchanged after replacement = no lang field",
    /// and when the language code to write equals the current value it appends a second "lang". ConfigFile.Load now cleans this up and writes it back;
    /// here we only check whether it ever happened (warn on occurrence, pointing at the cause and the self-heal).</summary>
    private static void CheckConfigJson(string gameRoot, Report rep)
    {
        var p = Paths.ConfigPath(gameRoot);
        if (!File.Exists(p)) { rep.Add("info", L("配置"), L("没有 config.json（全部用默认值）")); return; }
        try
        {
            // Criterion must match ConfigFile.ConvertText (tolerate trailing commas and // comments),
            // otherwise a hand-maintained but legal config is judged a hard error by --doctor (exit 1) -- high severity found by independent review.
            using var doc = JsonDocument.Parse(File.ReadAllText(p), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var dups = new List<string>();
            FindDupKeys(doc.RootElement, dups, "");
            if (dups.Count > 0)
                rep.Add("warn", L("配置"), L("config.json 有重复键: {0}", string.Join(", ", dups.Take(5))),
                        L("读取时按「后者覆盖」自动清理并写回；成因是旧版 api/ntl_config_set_lang.gml 的判据缺陷。"));
            else
                rep.Add("info", L("配置"), L("✅ config.json 键唯一"));
        }
        catch (Exception ex) { rep.Add("error", L("配置"), L("config.json 解析失败: ") + ex.Message); }
    }

    /// <summary>Recursively find duplicate keys at the same level (JsonDocument allows duplicate keys, so they can be read for inspection).</summary>
    private static void FindDupKeys(JsonElement el, List<string> dups, string path)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in el.EnumerateObject())
            {
                if (!seen.Add(prop.Name)) dups.Add(path + prop.Name);
                FindDupKeys(prop.Value, dups, path + prop.Name + ".");
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var item in el.EnumerateArray()) FindDupKeys(item, dups, path + i++ + ".");
        }
    }

    // ============ 6. mod loading ============
    private static void CheckMods(string ntlRoot, Report rep)
    {
        var modsRoot = Path.Combine(ntlRoot, "mods");
        if (!Directory.Exists(modsRoot))
        {
            rep.Add("info", "mod", L("没有 mods/ 目录"));
            return;
        }

        var jsonFiles = Directory.GetFiles(modsRoot, "mod.json", SearchOption.AllDirectories);
        int withScripts = 0, missingScript = 0;
        var missingList = new List<string>();

        foreach (var mj in jsonFiles)
        {
            var dir = Path.GetDirectoryName(mj)!;
            var txt = File.ReadAllText(mj);

            if (!txt.Contains("\"scripts\"")) continue;
            withScripts++;

            // Simple check: whether the .lua files mentioned in scripts exist
            foreach (Match m in Regex.Matches(txt, @"""[^""]*\.lua"""))
            {
                var rel = m.Value.Trim('"').Replace("\\\\", "\\");
                if (!File.Exists(Path.Combine(dir, rel)))
                {
                    missingScript++;
                    if (missingList.Count < 5) missingList.Add(Path.GetFileName(dir) + "/" + rel);
                }
            }
        }

        if (missingScript > 0)
            rep.Add("warn", "mod", L("{0} 个脚本文件缺失: {1}", missingScript, string.Join(", ", missingList)),
                    L("mod 的 main.lua 不会被执行。"));
        else
            rep.Add("info", "mod", L("✅ {0} 个 mod，{1} 个有脚本，文件都存在", jsonFiles.Length, withScripts));
    }

    // ============ 7. Empty catch ============
    // ============ 9. Vanilla backup (backup) hygiene ============
    // Invariant: both backup locations (<game root>\backup, Neutraled\backup) must be "registered/verifiable vanilla copies";
    // they were once overwritten by artifacts (2026-10-31 backup\chapter2_windows), which makes restore and the next deployment freeze the mod in as vanilla.
    private static void CheckBackupBaseline(string gameRoot, Report rep)
    {
        try
        {
            foreach (var chapter in Baseline.SlotsOf(gameRoot))
            {
                var bv = Baseline.Evaluate(gameRoot, chapter);
                switch (bv.State)
                {
                    case Baseline.SlotState.Ok:
                        break;   // the only healthy state
                    case Baseline.SlotState.EstablishAgreement:
                    case Baseline.SlotState.EstablishPrimary:
                    case Baseline.SlotState.EstablishMirror:
                        rep.Add("info", L("原版备份"), L("{0}: 尚未登记基线（{1}）", chapter, bv.Detail),
                                L("下次 --deploy 会自动登记；也可先跑 --verify-backup"));
                        break;
                    case Baseline.SlotState.AutoHeal:
                        rep.Add("warn", L("原版备份"), L("{0}: 与基线不一致，但可无损修复 —— {1}", chapter, bv.Detail),
                                L("--repair-backup --yes"));
                        break;
                    case Baseline.SlotState.Unreadable:
                        rep.Add("error", L("原版备份"), L("{0}: {1}", chapter, bv.Detail),
                                L("检查或删除 Neutraled/baseline.json 后重跑 --deploy 重建"));
                        break;
                    default:
                        rep.Add("error", L("原版备份"), L("{0}: {1}", chapter, bv.Detail),
                                L("--verify-backup 查看全部槽位；--repair-backup --from mirror|live|file:<原版 data.win> --yes"));
                        break;
                }
            }

            // Backup directory hygiene: stray files = traces that the backup was once treated as a writable document (A2 audit: 2026-10-31 chapter2 pollution entry point)
            var stray = Baseline.StrayBackupFiles(gameRoot);
            if (stray.Count > 0)
                rep.Add("warn", L("原版备份"),
                        L("备份目录里有 {0} 个非原版旁支文件（编辑器/旧部署残留）", stray.Count),
                        L("移走或删掉这些文件；若某槽位内容已被改，用 --repair-backup --from file:<原版 data.win> --yes 修。示例: {0}", string.Join(" | ", stray.Take(3))));

            // Read-only protection: stops editors/scripts from rewriting the vanilla backup in place as a document
            int unprotected = 0;
            foreach (var chapter in Baseline.SlotsOf(gameRoot))
            {
                var bv2 = Baseline.Evaluate(gameRoot, chapter);
                if (bv2.State != Baseline.SlotState.Ok) continue;
                foreach (var p in new[] { bv2.PrimaryPath, bv2.MirrorPath })
                    try { if (File.Exists(p) && (File.GetAttributes(p) & FileAttributes.ReadOnly) == 0) unprotected++; }
                    catch { }
            }
            if (unprotected > 0)
                rep.Add("info", L("原版备份"),
                        L("{0} 个备份文件尚未设只读保护（下次 --deploy 或 --repair-backup 会自动加）", unprotected),
                        L("只读能让「把 backup 当文档保存」直接失败（2026-10-31 污染形态）"));

            // Backward compatibility with old installs: no baseline.json but both backups present -> only hint, no error
            if (!File.Exists(Baseline.LedgerPath(gameRoot)))
                rep.Add("info", L("原版备份"),
                        L("还没有基线账本（Neutraled/baseline.json）；下次 --deploy 会按「两处备份一致」自动登记"),
                        L("想立刻建立：--deploy --chapter root（或 --repair-backup --yes）"));
        }
        catch (Exception ex)
        {
            rep.Add("warn", L("原版备份"), L("检查抛异常: {0}", ex.Message), L("报告 bug"));
        }
    }

    private static void CheckEmptyCatch(string apiDir, Report rep)
    {
        if (!Directory.Exists(apiDir)) return;   // no api/: Run reports it once, skip silently here
        int empty = 0;
        var examples = new List<string>();

        foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var src = File.ReadAllText(f);
            // Matches "catch (e) { }" (only whitespace between catch (e) and the braces)
            foreach (Match m in Regex.Matches(src, @"catch\s*\([^)]*\)\s*\{\s*\}"))
            {
                empty++;
                if (examples.Count < 5) examples.Add(Path.GetFileName(f));
            }
        }

        if (empty > 0)
            rep.Add("warn", L("异常"), L("{0} 处空 catch 块: {1}", empty, string.Join(", ", examples)),
                    L("异常被静默吞掉，功能会「不报错但不工作」（json_encode 那个坑）。加一行 ntl_log。"));
        else
            rep.Add("info", L("异常"), L("✅ 没有空 catch 块"));
    }
}
