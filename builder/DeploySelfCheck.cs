using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Post-deploy self-check (safety-adapted): after the deploy is written, **reopen the produced data.win** and run structural validation,
/// turning "deploy reports success but the feature silently does nothing in-game" into a "loud error".
///
/// Checks:
///   (a) The produced data.win can be reopened by UTMT (a real Injector.Load parse);
///   (b) Boot injection is present: the decompiled text of the code entry named by bootCodeName contains `scr_ntl_init();`;
///   (c) The Create / Step / Draw events of controller obj_ntl_core are all bound to **non-empty** code;
///   (d) API script count: code objects starting with gml_Script_ntl_ ≥ 200 (fewer means the injection was truncated);
///   (e) Neutraled/chapters.json and api-registry.json parse as strict JSON
///       (these are exactly the files GML's json_parse reads; if they fail to parse, the chapter selector breaks outright);
///   (f) Content level: language text × font glyph coverage (catches "all text is Chinese, font is ASCII-only" ⇒ not a single glyph can be drawn in-game);
///   (g) UI enhancements really made it into the product: decompile gml_Object_obj_darkcontroller_Draw_0 / _Step_0 and require the presence of
///       ntl_settings_row_draw / ntl_cfg_scroll( / ntl_cfg_row( / ntl_cfg_scrollbar_draw /
///       ntl_modmenu_page_draw / ntl_settings_row_press / ntl_modmenu_page_step。
///       **Why decompiling is mandatory**: the enhancement label line (`Enhanced: {label}`) is printed unconditionally once the FR is queued, so judging only by the deploy log gets you
///       fooled by "not a single search hit" (measured: chapter1's Draw_0 is not the same code as chapter4's).
///   (h) Product-side JSON has no \uXXXX escapes: GML's json_parse cannot handle \uXXXX (CLAUDE.md hard pitfall 15,
///       measured on 2026-09-25 with chapters.json: a single Chinese character makes the whole registry fail to parse).
///       **Why the product directory must be scanned**: the builder used to write mods.json with "default JsonSerializerOptions",
///       so Chinese mod names were written as \uXXXX ⇒ GML parse error ⇒ the Mod settings panel always showed "Loaded 0",
///       even though the deploy itself fully succeeded and the log was all green. On the CLI side the product directory = Neutraled\ next to the produced data.win.
///
/// Returns 0 = everything passed; 1 = serious problems found (including the self-check itself throwing or Load failing).
/// **No swallowed exceptions**: any step that throws is turned into a "fail" for that item, printing the exception type and message.
///
/// Performance: the product is loaded only once, and GlobalDecompileContext is built once and reused.
/// Measured on chapter5 (229MB product): Load ≈ 8 s (cold start ≈ 24 s) and dominates everything else;
/// all remaining checks (boot decompile + event walk + code count + JSON) total &lt; 1 s.
/// </summary>
public static class DeploySelfCheck
{
    /// <summary>Lower bound on the API script count (code objects starting with gml_Script_ntl_).</summary>
    public const int MinApiScripts = 200;

    /// <summary>Controller object name.</summary>
    public const string CoreObjectName = "obj_ntl_core";

    /// <summary>Boot script name (a call to it must appear in the decompiled text).</summary>
    public const string BootInitScript = "scr_ntl_init";

    /// <summary>Post-deploy self-check. gameRoot is the game root; chapter is the chapter name (root/chapter5…),
    /// or directly a "parallel-timeline product directory" or a data.win path; when bootCodeName is empty the default boot entry is chosen by chapter.
    /// When winOverride is non-empty that file is validated directly (★ t34 F-2: when deploying an outDirOverride product, gameRoot/chapter
    /// resolves to the data.win in the game directory — the wrong file).
    /// Returns 0 = everything passed; 1 = serious problems found.</summary>
    public static int Run(string gameRoot, string chapter, string bootCodeName, string? winOverride = null)
    {
        var total = Stopwatch.StartNew();
        long loadMs = 0;
        int fails = 0;

        // Uniform format per item: pass/fail + key numbers/names
        void Check(string id, string title, bool ok, string detail)
        {
            if (!ok) fails++;
            Console.WriteLine("  [" + (ok ? L("通过") : L("失败")) + "] " + id + " " + title + " —— " + detail);
        }

        try
        {
            chapter = string.IsNullOrWhiteSpace(chapter) ? "root" : chapter.Trim();
            gameRoot = string.IsNullOrWhiteSpace(gameRoot) ? Paths.DetectGameRoot() : gameRoot.Trim();
            if (string.IsNullOrWhiteSpace(bootCodeName)) bootCodeName = DefaultBootCodeName(chapter);

            var win = string.IsNullOrWhiteSpace(winOverride) ? ResolveProductDataWin(gameRoot, chapter) : Path.GetFullPath(winOverride!);
            Console.WriteLine(L("===== 部署后自检 [") + chapter + "] =====");
            Console.WriteLine(L("  产物: ") + win);
            Console.WriteLine(L("  引导目标: ") + bootCodeName);

            // ---------- (e) Registry JSON (these are exactly the files GML json_parse reads; independent of the product, so every branch must run it) ----------
            void CheckRegistryJson()
            {
                var neutraledRoot = Paths.NeutraledRoot(gameRoot);
                var jsonReport = new List<string>();
                bool jsonOk = true;
                foreach (var name in new[] { "chapters.json", "api-registry.json", "ns-registry.json" })
                {
                    var p = Path.Combine(neutraledRoot, name);
                    if (!File.Exists(p)) { jsonOk = false; jsonReport.Add(name + L(": 缺失（") + p + L("）")); continue; }
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(p));
                        jsonReport.Add(name + L(": OK（") + JsonCount(doc.RootElement) + L(" 项，") + new FileInfo(p).Length + L(" 字节）"));
                    }
                    catch (Exception ex)
                    {
                        jsonOk = false;
                        jsonReport.Add(name + L(": 解析失败 —— ") + Describe(ex));
                    }
                }
                Check("(e)", L("注册表 JSON 可解析（严格模式）"), jsonOk, string.Join(L("；"), jsonReport));
            }

            // ---------- (h) Product-side JSON has no \uXXXX escapes (independent of the product, so every branch must run it) ----------
            // Catches "deploy all green but GML-side json_parse fails silently": GML's json_parse cannot handle \uXXXX,
            // one Chinese mod name makes the whole mods.json fail to parse and the panel forever shows "Loaded 0".
            void CheckProductJsonEscapes()
            {
                var dir = Path.Combine(Path.GetDirectoryName(win)!, "Neutraled");
                var hits = new List<string>();
                int scanned = 0;
                if (Directory.Exists(dir))
                {
                    foreach (var p in Directory.EnumerateFiles(dir, "*.json"))
                    {
                        scanned++;
                        try
                        {
                            var txt = File.ReadAllText(p);
                            var ms = Regex.Matches(txt, @"\\u[0-9a-fA-F]{4}");
                            if (ms.Count > 0)
                                hits.Add(Path.GetFileName(p) + L("（") + ms.Count + L(" 处，首例 ") + ms[0].Value + L("）"));
                        }
                        catch (Exception ex)
                        {
                            hits.Add(Path.GetFileName(p) + L(" 读取失败 —— ") + Describe(ex));
                        }
                    }
                }
                Check("(h)", L("产物 JSON 无 \\uXXXX 转义（GML json_parse 吃不下转义）"), hits.Count == 0,
                    hits.Count == 0
                        ? L("已扫描 ") + scanned + L(" 个 JSON，0 处转义")
                        : string.Join(L("；"), hits) + L(" —— GML 侧 json_parse 会失败（中文名被转义写出了）"));
            }

            // ---------- (i) Original backup (backup) hygiene (independent of the product, so every branch must run it) ----------
            // Catches "product all green but the original fallback has been overwritten by the product": that makes --restore-chapter and the next deploy bake the mod into the baseline
            // (measured incident on 2026-10-31: backup\chapter2_windows\data.win was overwritten by a deployed product).
            void CheckBaseline()
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(winOverride) || chapter.IndexOf('\\') >= 0 || chapter.IndexOf('/') >= 0)
                    {
                        Check("(i)", L("原版备份（backup）卫生"), true, L("跳过：时间线/沙箱产物不写 backup"));
                        return;
                    }
                    var bv = Baseline.Evaluate(gameRoot, chapter);
                    bool ok = bv.State is Baseline.SlotState.Ok or Baseline.SlotState.EstablishAgreement;
                    string detail = bv.State switch
                    {
                        Baseline.SlotState.Ok => L("OK（") + bv.PrimaryFp + L("，规范/镜像/基线三方一致）"),
                        Baseline.SlotState.EstablishAgreement => L("未登记基线，但两处副本一致（") + bv.PrimaryFp + L("）"),
                        _ => bv.Detail,
                    };
                    if (!ok) detail += L(" —— 修复：--verify-backup / --repair-backup --yes");
                    Check("(i)", L("原版备份（backup）卫生"), ok, detail);
                }
                catch (Exception bex)
                {
                    Check("(i)", L("原版备份（backup）卫生"), false, L("检查抛异常 —— ") + Describe(bex));
                }
            }

            if (!File.Exists(win))
            {
                Console.WriteLine(L("  [失败] (a) 重新打开产物 data.win —— 产物不存在（") + win + L("），自检无法继续"));
                CheckRegistryJson();
                CheckProductJsonEscapes();
                CheckBaseline();
                Console.WriteLine(L("结果: 发现严重问题（失败 1 项 + 未能执行 b/c/d，用时 ") + total.ElapsedMilliseconds + L(" ms）"));
                return 1;
            }
            var fi = new FileInfo(win);
            Console.WriteLine(L("  体积: ") + Mb(fi.Length) + L(" MB   修改时间: ") + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            // ---------- (a) Reopen the product with UTMT ----------
            var swLoad = Stopwatch.StartNew();
            UndertaleData? data = null;
            string loadErr = "";
            try { data = Injector.Load(win); }
            catch (Exception ex) { loadErr = Describe(ex); }
            loadMs = swLoad.ElapsedMilliseconds;
            bool opened = data != null;
            Check("(a)", L("重新打开产物 data.win（UTMT 重新解析）"), opened,
                opened
                    ? L("代码 ") + data!.Code.Count + L(" / 对象 ") + data.GameObjects.Count + L(" / 脚本 ") + data.Scripts.Count + L("，Load ") + loadMs + " ms"
                    : L("Injector.Load 抛异常（") + loadMs + L(" ms）—— ") + loadErr);

            if (!opened)
            {
                // If the product cannot be opened, b/c/d are all reported as failures (no silent skips, no passes)
                Check("(b)", L("引导注入（反编译文本含 ") + BootInitScript + L("();）"), false, L("未执行：产物无法打开"));
                Check("(c)", L("控制器 Create/Step/Draw 事件绑定"), false, L("未执行：产物无法打开"));
                Check("(d)", L("API 脚本数量（gml_Script_ntl_* ≥ ") + MinApiScripts + L("）"), false, L("未执行：产物无法打开"));
            }
            else
            {
                var d = data!;

                // Decompile once and reuse the global context (building one on a 229MB product ≈ 0.3–0.5 s)
                GlobalDecompileContext? gctxShared = null;
                string Decompiled(string codeName, out string err)
                {
                    err = "";
                    try
                    {
                        gctxShared ??= new GlobalDecompileContext(d);
                        return Injector.DecompileWith(gctxShared, d, codeName);
                    }
                    catch (Exception ex) { err = Describe(ex); return ""; }
                }

                // ---------- (b) Boot injection ----------
                var bootCode = d.Code.ByName(bootCodeName);
                int bootInstr = bootCode?.Instructions?.Count ?? -1;
                string decompiled = "";
                string decErr = "";
                if (bootCode != null) decompiled = Decompiled(bootCodeName, out decErr);
                int initHits = CountHits(decompiled, BootInitScript);
                bool callFound = Regex.IsMatch(decompiled, @"scr_ntl_init\s*\(\s*\)\s*;");
                var initFn = d.Functions.ByName(BootInitScript);
                bool bootOk = bootCode != null && bootInstr > 0 && callFound;
                string bootDetail;
                if (bootCode == null)
                    bootDetail = L("产物里没有代码条目 ") + bootCodeName;
                else if (decErr.Length > 0)
                    bootDetail = L("代码条目存在（") + bootInstr + L(" 指令）但反编译失败 —— ") + decErr;
                else
                    bootDetail = L("代码条目 ") + bootCodeName + L("（") + bootInstr + L(" 指令）；反编译 ") + decompiled.Length
                        + L(" 字符，出现 ") + BootInitScript + " " + initHits + L(" 次，`scr_ntl_init();` ")
                        + (callFound ? L("命中") : L("未命中")) + L("；Functions 引用数 ") + (initFn == null ? 0 : initFn.Occurrences);
                Check("(b)", L("引导注入（反编译文本含 ") + BootInitScript + L("();）"), bootOk, bootDetail);

                // ---------- (c) Controller event binding ----------
                var core = d.GameObjects.ByName(CoreObjectName);
                if (core == null)
                {
                    Check("(c)", L("控制器 Create/Step/Draw 事件绑定"), false, L("产物里没有对象 ") + CoreObjectName);
                }
                else
                {
                    var create = BoundEvents(core, EventType.Create);
                    var step = BoundEvents(core, EventType.Step);
                    var draw = BoundEvents(core, EventType.Draw);
                    var missing = new List<string>();
                    if (!create.Any(e => e.Bound)) missing.Add(create.Count == 0 ? L("Create（无该事件）") : L("Create（事件代码为空）"));
                    if (!step.Any(e => e.Bound)) missing.Add(step.Count == 0 ? L("Step（无该事件）") : L("Step（事件代码为空）"));
                    if (!draw.Any(e => e.Bound)) missing.Add(draw.Count == 0 ? L("Draw（无该事件）") : L("Draw（事件代码为空）"));
                    bool coreOk = missing.Count == 0;
                    string coreDetail = coreOk
                        ? "Create: " + FmtEvents(create) + L("；Step: ") + FmtEvents(step) + L("；Draw: ") + FmtEvents(draw)
                        : L("缺少/失效: ") + string.Join(L("，"), missing)
                          + L("；实际 Create: ") + FmtEvents(create) + L("；Step: ") + FmtEvents(step) + L("；Draw: ") + FmtEvents(draw);
                    Check("(c)", L("控制器 Create/Step/Draw 事件绑定"), coreOk, coreDetail);
                }

                // ---------- (d) API script count ----------
                var apiNames = new List<string>();
                foreach (var c in d.Code)
                {
                    var n = c.Name?.Content;
                    if (n != null && n.StartsWith("gml_Script_ntl_", StringComparison.Ordinal)) apiNames.Add(n);
                }
                // ---------- (f) Content level: language text × font glyph coverage ----------
                // Catches bugs like "deploy all green yet not a single glyph can be drawn in-game" (measured: Chinese-localized text + an ASCII-only fnt_main).
                try
                {
                    var crep = ContentCheck.CheckTarget(gameRoot, chapter, d, verbose: false, winOverride: win,
                    rootUiOnly: string.Equals(chapter, "root", StringComparison.OrdinalIgnoreCase));
                    // Aligned with ContentCheck's semantics: only "fail" blocks the deploy; "warn" = the main font is insufficient,
                    // but some font the game text actually uses (fnt_main / fnt_ja_* …) covers it, so the product is still usable.
                    bool cwarn = crep.Verdict == "warning";
                    bool cok = crep.Verdict == "pass" || crep.Verdict == "skipped" || cwarn;
                    Check("(f)", L("内容级：文本 × 字体字形覆盖"), cok,
                        (cwarn ? L("[警告 主字体覆盖不足，但游戏会用到的字体覆盖得住] ") : "")
                        + crep.Detail + (crep.MissingCount > 0 ? L("；渲染不出样例: ") + crep.MissingSample : ""));
                }
                catch (Exception cex)
                {
                    Check("(f)", L("内容级：文本 × 字体字形覆盖"), false, L("检查抛异常 —— ") + Describe(cex));
                }

                // ---------- (g) Whether the UI enhancements really got written into the product ----------
                // Catches "FR missed yet it passes silently": in Injector, the enhancement label line (`Enhanced: {label}`) is printed unconditionally after queueing,
                // so only decompiling the product tells you whether the patch is really there.
                // Measured for real: chapter1's obj_darkcontroller_Draw_0 uses scr_84_get_lang_string(...) / heart sprite 922,
                // which is not the same code as chapter4's stringsetloc(...) / sprite 3695, so the old long search had zero hits.
                try
                {
                    var marks = new (string Code, string Needle, string What)[]
                    {
                        ("gml_Object_obj_darkcontroller_Draw_0", "ntl_settings_row_draw", L("设置菜单「Mod 设置」行")),
                        ("gml_Object_obj_darkcontroller_Draw_0", "ntl_cfg_scroll(", L("设置菜单滚动窗口")),
                        ("gml_Object_obj_darkcontroller_Draw_0", "ntl_cfg_row(", L("设置菜单行可见性")),
                        ("gml_Object_obj_darkcontroller_Draw_0", "ntl_cfg_scrollbar_draw", L("设置菜单滚动条")),
                        ("gml_Object_obj_darkcontroller_Draw_0", "ntl_modmenu_page_draw", L("Mod 设置面板绘制")),
                        ("gml_Object_obj_darkcontroller_Step_0", "ntl_settings_row_press", L("Mod 设置行按键分派")),
                        ("gml_Object_obj_darkcontroller_Step_0", "ntl_modmenu_page_step", L("Mod 设置面板输入")),
                    };
                    var cache = new Dictionary<string, string>(StringComparer.Ordinal);
                    var missing = new List<string>();
                    var noCode = new List<string>();
                    int checkedMarks = 0;
                    foreach (var mk in marks)
                    {
                        if (!cache.TryGetValue(mk.Code, out var txt))
                        {
                            txt = d.Code.ByName(mk.Code) == null ? "" : Decompiled(mk.Code, out _);
                            cache[mk.Code] = txt;
                        }
                        if (txt.Length == 0)
                        {
                            if (!noCode.Contains(mk.Code)) noCode.Add(mk.Code);
                            continue;
                        }
                        checkedMarks++;
                        if (!txt.Contains(mk.Needle, StringComparison.Ordinal))
                            missing.Add(mk.What + L("（缺 ") + mk.Needle + L("）"));
                    }
                    bool gok = missing.Count == 0;
                    string gdetail;
                    if (noCode.Count > 0 && checkedMarks == 0)
                        gdetail = L("产物里没有 ") + string.Join(L("、"), noCode) + L("（该产物无暂停菜单，跳过此项）");
                    else if (gok)
                        gdetail = checkedMarks + L(" 项标记全部命中（") + string.Join(L("、"), marks.Select(m => m.What)) + L("）");
                    else
                        gdetail = L("缺失: ") + string.Join(L("；"), missing)
                            + (noCode.Count > 0 ? L("；产物里没有 ") + string.Join(L("、"), noCode) : "");
                    Check("(g)", L("界面增强：设置菜单/面板补丁落在产物里"), gok, gdetail);
                }
                catch (Exception gex)
                {
                    Check("(g)", L("界面增强：设置菜单/面板补丁落在产物里"), false, L("检查抛异常 —— ") + Describe(gex));
                }
                bool countOk = apiNames.Count >= MinApiScripts;
                Check("(d)", L("API 脚本数量（gml_Script_ntl_* ≥ ") + MinApiScripts + L("）"), countOk,
                    countOk
                        ? apiNames.Count + L(" 个")
                        : apiNames.Count + L(" 个，少于下限 ") + MinApiScripts + L("（疑似注入被截断）；尾部样本: ") + Sample(apiNames, 3));
            }

            CheckRegistryJson();
            CheckProductJsonEscapes();
            CheckBaseline();
        }
        catch (Exception ex)
        {
            fails++;
            Console.WriteLine(L("  [失败] 自检本身抛异常 —— ") + Describe(ex));
        }

        Console.WriteLine(fails == 0
            ? L("结果: 全部通过（用时 ") + total.ElapsedMilliseconds + L(" ms）")
            : L("结果: 发现严重问题（失败 ") + fails + L(" 项，用时 ") + total.ElapsedMilliseconds + L(" ms）"));
        if (total.ElapsedMilliseconds > 3000)
            Console.WriteLine(L("  [提示] 耗时大头是重新打开产物 data.win（") + loadMs + L(" ms，229MB 的 data.win 解析本身就要数秒），其余检查合计 ")
                + Math.Max(0, total.ElapsedMilliseconds - loadMs) + L(" ms；产物只 Load 一次。"));
        return fails == 0 ? 0 : 1;
    }

    /// <summary>Default boot entry (matches Program.BootCodeName; the fallback when bootCodeName is empty).</summary>
    private static string DefaultBootCodeName(string chapter) =>
        chapter.Equals("root", StringComparison.OrdinalIgnoreCase)
            ? "gml_Object_obj_init_pc_Create_0"
            : "gml_Object_obj_initializer2_Create_0";

    /// <summary>Product path: chapter name → &lt;game root&gt;/&lt;chapter&gt;_windows/data.win;
    /// when a directory or data.win path is given directly (parallel-timeline product), it is resolved as a path.</summary>
    private static string ResolveProductDataWin(string gameRoot, string chapter)
    {
        if (chapter.IndexOf('\\') >= 0 || chapter.IndexOf('/') >= 0 || Path.IsPathRooted(chapter))
        {
            var full = Path.GetFullPath(chapter);
            return full.EndsWith(".win", StringComparison.OrdinalIgnoreCase) ? full : Path.Combine(full, "data.win");
        }
        return Paths.ChapterDataWin(gameRoot, chapter);
    }

    /// <summary>Get the binding status of one event type (Create/Step/Draw…) on the controller object.
    /// obj.Events is the outer table "grouped by EventType", with the outer index = (int)EventType.</summary>
    private static List<(uint Sub, bool Bound, string Code, int Instr)> BoundEvents(UndertaleGameObject obj, EventType type)
    {
        var res = new List<(uint, bool, string, int)>();
        int idx = (int)type;
        if (obj.Events == null || idx < 0 || idx >= obj.Events.Count) return res;
        var inner = obj.Events[idx];
        if (inner == null) return res;
        foreach (var ev in inner)
        {
            var code = (ev.Actions != null && ev.Actions.Count > 0) ? ev.Actions[0].CodeId : null;
            int instr = code?.Instructions?.Count ?? 0;
            res.Add((ev.EventSubtype, code != null && instr > 0, code?.Name?.Content ?? L("(无代码)"), instr));
        }
        return res;
    }

    private static string FmtEvents(List<(uint Sub, bool Bound, string Code, int Instr)> list)
    {
        if (list.Count == 0) return L("无事件");
        return string.Join(" + ", list.Select(e => "subtype " + e.Sub + " → " + e.Code + "/" + e.Instr + L(" 指令") + (e.Bound ? "" : L("（空）"))));
    }

    private static int JsonCount(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Array => el.GetArrayLength(),
        JsonValueKind.Object => el.EnumerateObject().Count(),
        _ => 0
    };

    private static string Sample(List<string> names, int n) =>
        names.Count == 0 ? L("(一个都没有)") : string.Join(", ", names.Skip(Math.Max(0, names.Count - n)));

    private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);

    private static int CountHits(string text, string needle)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    private static string Describe(Exception ex)
    {
        var msg = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ");
        if (msg.Length > 300) msg = msg.Substring(0, 300) + "…";
        return ex.GetType().Name + ": " + msg;
    }
}
