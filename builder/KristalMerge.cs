using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Kristal host-merge import - takes "plugin-type Kristal mods" (only scripts/ + assets/, no mod.json)
/// and converts them **as a whole** after merging them into a host project.
///
/// Why this is needed: Kristal plugins live under &lt;project&gt;\mods\&lt;plugin name&gt;\ and are loaded by the engine; a plugin itself has no mod.json
/// (chapter/map/party are all decided by the host project), so handing it straight to KristalImport inevitably reports "missing mod.json".
/// What is missing is not conversion capability but the host.
///
/// Flow:
///   1) Copy the whole host project tree to Neutraled\.tmp\kristal-merge-&lt;random&gt;\ (does not pollute the user's directory;
///      on this machine %TEMP% may be denied to child processes, so the staging area must live under .tmp on the same volume as NTL)
///   2) Resolve the real plugin root for each plugin (auto-descend) and copy it to &lt;staging&gt;\mods\&lt;plugin name&gt;\
///      - the plugin name prefers the plugin's mod.json id, then name, and finally the directory name
///   3) Also "lift" the plugin's assets\{sprites,sounds} up under the host's assets\ before merging
///      (KristalImport only scans assets\ at the project root; without lifting, plugin assets never make it into the converted output)
///   4) Call KristalImport.Import(gameRoot, staging, overrideName, overrideAuthor, timeline: true)
///   5) Print the per-plugin merge list + conflict list and write the list to KRISTAL-MERGE.txt in the output
///
/// Same-name file conflicts are always **reported loudly** (keep the first arrival, drop the later one and list both owners); never overwrite silently.
/// </summary>
public static class KristalMerge
{
    /// <summary>Maximum depth for auto-descend (plugins are often wrapped in a "download dir/version dir").</summary>
    private const int MaxDescendDepth = 3;

    private static readonly string[] SkipDirs = { ".git", ".vs", ".idea", "__MACOSX" };
    private static readonly string[] SkipFiles = { ".DS_Store", "Thumbs.db", "desktop.ini" };
    private static readonly string[] LiftSubs = { "sprites", "sounds" };

    /// <summary>Merge plan and result for a single plugin (used for reporting).</summary>
    private sealed class PluginPlan
    {
        public string Name = "";           // Display name (mod.json id/name, or the directory name)
        public bool Renamed;
        public bool HasModJson;
        public bool HasModLua;
        public int ScriptFiles;
        public int ScriptLua;
        public int AssetFiles;
        public int OtherFiles;
        public int LiftedSprites;
        public int LiftedSounds;
        public readonly List<string> LuaFiles = new();
    }

    /// <summary>Merge several plugin mods into the host project and convert them as a whole.
    /// Each entry in pluginDirs can be a plugin root directory or its parent (auto-descend finds the level that contains scripts/ or assets/).
    /// Returns 0 on success / non-zero on failure.</summary>
    public static int Import(string gameRoot, string projectDir, IEnumerable<string> pluginDirs,
                             string? overrideName = null, string? overrideAuthor = null)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) { Paths.Log(L("  [错误] gameRoot 为空")); return 1; }
        if (string.IsNullOrWhiteSpace(projectDir)) { Paths.Log(L("  [错误] 未指定宿主项目目录")); return 1; }
        projectDir = projectDir.Trim().Trim('"');
        if (File.Exists(projectDir)) { Paths.Log(L("  [错误] 宿主项目应为目录，却收到文件: {0}", projectDir)); return 1; }
        if (!Directory.Exists(projectDir))
        {
            Paths.Log(L("  [错误] 宿主项目目录不存在: {0}", projectDir));
            Paths.Log(L("     请确认路径；Kristal 项目目录里应当能看到 mod.json / assets / scripts。"));
            return 1;
        }
        projectDir = Path.GetFullPath(projectDir);

        var rawPlugins = new List<string>();
        if (pluginDirs != null)
            foreach (var p in pluginDirs)
                if (!string.IsNullOrWhiteSpace(p)) rawPlugins.Add(p.Trim().Trim('"'));
        if (rawPlugins.Count == 0)
        {
            Paths.Log(L("  [错误] 未提供任何插件目录（至少要给一个插件型 Kristal mod）"));
            Paths.Log(L("     用法: --import-kristal-merge <宿主项目目录> <插件目录1> [插件目录2 ...]"));
            return 1;
        }

        // The host must be a "project": mod.json is Kristal's only authoritative marker separating projects from plugins
        var hostModJson = Path.Combine(projectDir, "mod.json");
        if (!File.Exists(hostModJson))
        {
            Paths.Log(L("  [错误] 宿主缺少 mod.json: {0}", hostModJson));
            if (HasKristalContent(projectDir))
                Paths.Log(L("     这个目录只有 scripts/ 或 assets/ —— 它本身就是插件型 mod，不能当宿主。请改传含 mod.json 的项目目录。"));
            else
                Paths.Log(L("     该目录既没有 mod.json，也没有 scripts/ 或 assets/，请确认路径。"));
            return 1;
        }

        var hostRoot = TryParseKristalJson(hostModJson, out var hostParseErr);
        if (hostRoot == null)
            Paths.Log(L("  [警告] 宿主 mod.json 解析失败（{0}），元数据按目录名推断", hostParseErr));

        var hostName = Field(hostRoot, "name");
        if (string.IsNullOrWhiteSpace(hostName)) hostName = new DirectoryInfo(projectDir).Name;
        var hostAuthor = Field(hostRoot, "authors");
        if (string.IsNullOrWhiteSpace(hostAuthor)) hostAuthor = Field(hostRoot, "author");
        if (string.IsNullOrWhiteSpace(hostAuthor)) hostAuthor = "unknown";
        var hostChapter = FieldInt(hostRoot, "chapter", 1);
        if (hostChapter < 1 || hostChapter > 7) hostChapter = 1;
        var hostMap = Field(hostRoot, "map");

        var stage = Path.Combine(Paths.NeutraledRoot(gameRoot), ".tmp",
                                 "kristal-merge-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" +
                                 Guid.NewGuid().ToString("N").Substring(0, 6));
        var report = new StringBuilder();
        var conflicts = new List<string>();
        var owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var plans = new List<PluginPlan>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mergedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedPlugins = new List<string>();
        bool ok = false;
        bool keepStage = false;   // Only "conversion started but failed" is worth preserving on disk for debugging

        // Record skips and summarize them loudly at the end - so that "one plugin was not merged" does not get buried in the log
        void SkipPlugin(string requested, string reason)
        {
            Paths.Log("    " + reason);
            skippedPlugins.Add(requested);
        }

        try
        {
            // ── 1) Staging: copy the host project (never modify the user's directory directly) ──
            Paths.Log(L("  Kristal 宿主合并: {0}  v{1}  基底章节 {2}", hostName, Field(hostRoot, "version").TrimStart('v', 'V'), hostChapter));
            Paths.Log(L("    宿主: {0}", projectDir));
            Paths.Log(L("    暂存: {0}", stage));
            Directory.CreateDirectory(stage);
            int hostFiles = 0;
            CopyTree(projectDir, stage, L("宿主项目"), _ => hostFiles++, owned, conflicts);
            Paths.Log(L("    宿主文件: {0} 个", hostFiles));
            report.AppendLine($"Host project: {projectDir}");
            report.AppendLine($"  name={hostName}  author={hostAuthor}  chapter={hostChapter}  start map={(string.IsNullOrEmpty(hostMap) ? "(not declared)" : hostMap)}");
            report.AppendLine($"  files={hostFiles}");
            report.AppendLine($"  staging dir={stage}");

            // ── 2) Per plugin: resolve root → assign name → copy → lift assets ──
            report.AppendLine();
            report.AppendLine("===== Plugin Merge List =====");
            var stageMods = Path.Combine(stage, "mods");
            Directory.CreateDirectory(stageMods);

            for (int i = 0; i < rawPlugins.Count; i++)
            {
                var requested = rawPlugins[i];
                Paths.Log("");
                Paths.Log(L("  [插件 {0}/{1}] {2}", i + 1, rawPlugins.Count, requested));

                if (File.Exists(requested))
                {
                    SkipPlugin(requested, L("[跳过] 这是一个文件，不是目录；压缩包请先解压再传入。"));
                    continue;
                }
                if (!Directory.Exists(requested))
                {
                    SkipPlugin(requested, L("[跳过] 目录不存在，请确认路径。"));
                    continue;
                }

                var pluginRoot = Path.GetFullPath(requested);
                if (string.Equals(pluginRoot, projectDir, StringComparison.OrdinalIgnoreCase))
                {
                    SkipPlugin(requested, L("[跳过] 与宿主项目是同一个目录（它已经在被转换了）。"));
                    continue;
                }

                if (!TryResolvePluginRoot(pluginRoot, out var resolved, out var candidates))
                {
                    if (candidates.Count > 1)
                    {
                        Paths.Log(L("    [失败] 该目录下有 {0} 个候选插件，无法自动判断用哪个：", candidates.Count));
                        foreach (var c in candidates) Paths.Log($"        - {c}");
                        Paths.Log(L("      请把 --import-kristal-merge 的参数直接指向其中某一个目录。"));
                        skippedPlugins.Add(requested);
                    }
                    else
                    {
                        Paths.Log(L("    [失败] 该目录（含 {0} 层子目录）既没有 scripts/ 也没有 assets/，请确认路径。", MaxDescendDepth));
                        Paths.Log(L("      期望结构: {0}\\scripts\\*.lua  或  {1}\\assets\\sprites|sounds\\", pluginRoot, pluginRoot));
                        skippedPlugins.Add(requested);
                    }
                    continue;
                }

                if (!string.Equals(resolved, pluginRoot, StringComparison.OrdinalIgnoreCase))
                    Paths.Log(L("    [下钻] 真正的插件根: {0}", resolved));

                if (string.Equals(resolved, projectDir, StringComparison.OrdinalIgnoreCase))
                {
                    SkipPlugin(requested, L("[跳过] 下钻结果就是宿主项目本身。"));
                    continue;
                }
                if (!mergedRoots.Add(resolved))
                {
                    SkipPlugin(requested, L("[跳过] 与前面某个插件解析到同一个目录（重复传入）。"));
                    continue;
                }

                var plan = new PluginPlan();
                plan.HasModJson = File.Exists(Path.Combine(resolved, "mod.json"));
                plan.HasModLua = File.Exists(Path.Combine(resolved, "mod.lua"));

                // Plugin name: mod.json id > name > directory name
                string dispName = "";
                if (plan.HasModJson)
                {
                    var pj = TryParseKristalJson(Path.Combine(resolved, "mod.json"), out var perr);
                    if (pj == null) Paths.Log(L("    [警告] 插件 mod.json 解析失败（{0}），改用目录名", perr));
                    else
                    {
                        dispName = Field(pj, "id");
                        if (string.IsNullOrWhiteSpace(dispName)) dispName = Field(pj, "name");
                    }
                }
                if (string.IsNullOrWhiteSpace(dispName)) dispName = new DirectoryInfo(resolved).Name;
                plan.Name = dispName;

                var dirName = Mods.Sanitize(dispName);
                if (dirName.Length == 0) dirName = Mods.Sanitize(new DirectoryInfo(resolved).Name);
                if (dirName.Length == 0) dirName = "plugin" + (i + 1);
                var unique = dirName;
                int suffix = 2;
                while (usedNames.Contains(unique) || Directory.Exists(Path.Combine(stageMods, unique)))
                {
                    unique = dirName + "_" + suffix++;
                    plan.Renamed = true;
                }
                usedNames.Add(unique);

                var dst = Path.Combine(stageMods, unique);
                var owner = L("插件 {0}", dispName);
                CopyTree(resolved, dst, owner, rel => Classify(plan, rel), owned, conflicts);

                // Asset lifting: plugin assets{sprites,sounds} → host assets (otherwise KristalImport cannot see them)
                foreach (var sub in LiftSubs)
                {
                    var srcSub = Path.Combine(resolved, "assets", sub);
                    if (!Directory.Exists(srcSub)) continue;
                    int n = 0;
                    CopyTree(srcSub, Path.Combine(stage, "assets", sub), $"{owner}/assets/{sub}", _ => n++, owned, conflicts);
                    if (sub == "sprites") plan.LiftedSprites = n; else plan.LiftedSounds = n;
                }

                plans.Add(plan);

                Paths.Log(L("    合并为 mods/{0}/{1}", unique, (plan.Renamed ? L("   [注意] 目录名已去重（原候选 {0}）", dirName) : "")));
                Paths.Log(L("    内容: scripts {0} 个（其中 .lua {1}）/ assets {2} 个 / 其它 {3} 个", plan.ScriptFiles, plan.ScriptLua, plan.AssetFiles, plan.OtherFiles));
                Paths.Log(L("    mod.json: {0}   mod.lua: {1}", (plan.HasModJson ? L("有（本可独立成项目）") : L("无（插件型，符合预期）")), (plan.HasModLua ? L("有") : L("无"))));
                Paths.Log(L("    资源上提: sprites {0} / sounds {1}", plan.LiftedSprites, plan.LiftedSounds));

                report.AppendLine();
                report.AppendLine($"[{i + 1}] {dispName}");
                report.AppendLine($"    source: {resolved}{(string.Equals(resolved, pluginRoot, StringComparison.OrdinalIgnoreCase) ? "" : "   (descended from " + pluginRoot + ")")}");
                report.AppendLine($"    merged into: mods/{unique}/{(plan.Renamed ? "   [directory name conflict, deduplicated]" : "")}");
                report.AppendLine($"    scripts {plan.ScriptFiles} (.lua {plan.ScriptLua}) / assets {plan.AssetFiles} / other {plan.OtherFiles}");
                report.AppendLine($"    mod.json: {(plan.HasModJson ? "yes" : "no (plugin type)")}   mod.lua: {(plan.HasModLua ? "yes" : "no")}");
                report.AppendLine($"    assets hoisted: sprites {plan.LiftedSprites} / sounds {plan.LiftedSounds}");
                if (plan.LuaFiles.Count > 0)
                {
                    plan.LuaFiles.Sort(StringComparer.OrdinalIgnoreCase);
                    report.AppendLine($"    [plugin Lua scripts needing manual migration: {plan.LuaFiles.Count}] (different language, cannot auto-convert to GML)");
                    foreach (var l in plan.LuaFiles) report.AppendLine("      " + l);
                }
            }

            if (plans.Count == 0)
            {
                Paths.Log("");
                Paths.Log(L("  [错误] 没有任何插件被成功合并 —— 中止（不产出只有宿主的转换结果，避免误以为合并成功）"));
                Paths.Log(L("     请按上面的 [失败]/[跳过] 提示修正插件路径后重试。"));
                return 1;
            }

            if (skippedPlugins.Count > 0)
            {
                Paths.Log("");
                Paths.Log(L("  [注意] 有 {0} 个插件未被合并 —— 转换产物将缺少它们的内容:", skippedPlugins.Count));
                foreach (var s in skippedPlugins) Paths.Log("      " + s);
                Paths.Log(L("      若这是无意的，请修正路径后重跑；本次仍会继续转换已合并的插件。"));
                report.AppendLine();
                report.AppendLine($"===== Unmerged plugins: {skippedPlugins.Count} (their content is missing from the output) =====");
                foreach (var s in skippedPlugins) report.AppendLine("  " + s);
            }

            // ── 3) Whole-project conversion (timeline: true → ~Chapter:N:name) ──
            Paths.Log("");
            Paths.Log(L("  合并完成: {0} 个插件 → 交给 KristalImport 整体转换", plans.Count));
            keepStage = true;   // From here on, a failure must keep the staging area for investigation
            int rc = KristalImport.Import(gameRoot, stage, overrideName, overrideAuthor, true);
            if (rc != 0)
            {
                Paths.Log(L("  [错误] KristalImport 返回 {0}，转换失败。现场保留: {1}", rc, stage));
                return rc;
            }
            ok = true;
            keepStage = false;

            // ── 4) Report ──
            var outName = overrideName ?? hostName;
            var outAuthor = overrideAuthor ?? hostAuthor;
            var outDir = Path.Combine(Paths.ModsRoot(gameRoot), Mods.Sanitize(outName),
                                      Mods.Sanitize(outAuthor), "chapter" + hostChapter);

            report.AppendLine();
            report.AppendLine("===== Merge Result =====");
            report.AppendLine($"plugins={plans.Count}   output={outDir}");
            report.AppendLine($"plugin list: {string.Join(", ", plans.Select(p => p.Name))}");

            if (conflicts.Count > 0)
            {
                conflicts.Sort(StringComparer.OrdinalIgnoreCase);
                Paths.Log("");
                Paths.Log(L("  [冲突] {0} 处同名文件 —— 保留先到者，丢弃后到者（未静默覆盖）:", conflicts.Count));
                report.AppendLine();
                report.AppendLine($"===== Same-name file conflicts: {conflicts.Count} (first one kept) =====");
                foreach (var c in conflicts)
                {
                    Paths.Log("      " + c);
                    report.AppendLine("  " + c);
                }
                Paths.Log(L("      多个插件提供同名资源时，后到者被丢弃；若顺序不对，请调整命令行里的插件先后顺序。"));
                report.AppendLine("  When several plugins provide the same asset, the later one is dropped; reorder the plugins to change priority.");
            }

            int totalScripts = plans.Sum(p => p.ScriptFiles);
            int totalAssets = plans.Sum(p => p.AssetFiles);
            Paths.Log("");
            Paths.Log(L("  合并统计: 插件 {0} 个 / scripts {1} 个 / assets {2} 个 / 上提资源 {3} 个 / 冲突 {4} 处", plans.Count, totalScripts, totalAssets, plans.Sum(p => p.LiftedSprites + p.LiftedSounds), conflicts.Count));

            if (Directory.Exists(outDir))
            {
                try
                {
                    var head = new StringBuilder();
                    head.AppendLine("===== Kristal Host Merge List =====");
                    head.AppendLine($"host: {hostName}    plugins: {plans.Count}");
                    head.AppendLine();
                    head.Append(report);
                    File.WriteAllText(Path.Combine(outDir, "KRISTAL-MERGE.txt"), head.ToString(), Encoding.UTF8);
                    Paths.Log(L("  合并清单: {0}", Path.Combine(outDir, "KRISTAL-MERGE.txt")));
                }
                catch (Exception ex) { Paths.Log(L("  [警告] 合并清单写入失败: {0}", ex.Message)); }
            }
            else
            {
                Paths.Log(L("  [警告] 未找到预期产物目录 {0}，跳过合并清单写入（转换本身已成功）", outDir));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Paths.Log(L("  [错误] 合并导入异常: {0}: {1}", ex.GetType().Name, ex.Message));
            Paths.Log(keepStage ? L("     现场保留: {0}", stage) : L("     暂存目录已清理。"));
            return 1;
        }
        finally
        {
            // Only "conversion started but failed" keeps the staging area; validation-class failures are not worth investigating, so clean up and leave no garbage
            if (ok || !keepStage)
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
                catch (Exception ex) { Paths.Log(L("  [警告] 暂存目录清理失败（可手工删）: {0} — {1}", stage, ex.Message)); }
            }
        }
    }

    // ────────────────────────── internal helpers ──────────────────────────

    /// <summary>Plugin-root test: a directory containing scripts/ or assets/ counts as a plugin/project root.</summary>
    private static bool HasKristalContent(string dir) =>
        Directory.Exists(Path.Combine(dir, "scripts")) || Directory.Exists(Path.Combine(dir, "assets"));

    /// <summary>Descend through "download dir / version dir" to the real plugin root.
    /// Returns true on a single unique candidate; returns false when there are several or none (candidates is used to produce actionable hints).</summary>
    private static bool TryResolvePluginRoot(string dir, out string root, out List<string> candidates)
    {
        root = dir;
        candidates = new List<string>();
        if (HasKristalContent(dir)) return true;

        var frontier = new List<string> { dir };
        for (int depth = 1; depth <= MaxDescendDepth && frontier.Count > 0; depth++)
        {
            var next = new List<string>();
            var hits = new List<string>();
            foreach (var d in frontier)
                foreach (var sub in SafeDirs(d))
                    if (HasKristalContent(sub)) hits.Add(sub); else next.Add(sub);
            if (hits.Count == 1) { root = hits[0]; return true; }
            if (hits.Count > 1) { candidates = hits; return false; }
            frontier = next;
        }
        return false;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Recursive copy; same-name files are **not overwritten** but recorded as conflicts (keep the first arrival).</summary>
    private static void CopyTree(string srcRoot, string dstRoot, string owner, Action<string> onFile,
                                 Dictionary<string, string> owned, List<string> conflicts)
    {
        var queue = new Queue<(string src, string dst)>();
        queue.Enqueue((srcRoot, dstRoot));
        while (queue.Count > 0)
        {
            var (src, dst) = queue.Dequeue();
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
            {
                var name = Path.GetFileName(f);
                if (SkipFiles.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                var target = Path.Combine(dst, name);
                var rel = Path.GetRelativePath(dstRoot, target).Replace('\\', '/');
                if (File.Exists(target))
                {
                    var prev = owned.TryGetValue(target, out var o) ? o : L("宿主项目已有");
                    conflicts.Add(L("{0}  ←  保留 [{1}]，丢弃 [{2}]", rel, prev, owner));
                    continue;
                }
                File.Copy(f, target, true);
                owned[target] = owner;
                onFile(rel);
            }
            foreach (var d in SafeDirs(src))
            {
                var n = Path.GetFileName(d);
                if (SkipDirs.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                queue.Enqueue((d, Path.Combine(dst, n)));
            }
        }
    }

    /// <summary>Classify and count by relative path inside the plugin tree (scripts/ vs assets/ vs other).</summary>
    private static void Classify(PluginPlan p, string rel)
    {
        var slash = rel.IndexOf('/');
        var top = slash < 0 ? "" : rel.Substring(0, slash);
        if (top == "scripts")
        {
            p.ScriptFiles++;
            if (rel.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) { p.ScriptLua++; p.LuaFiles.Add(rel); }
        }
        else if (top == "assets") p.AssetFiles++;
        else p.OtherFiles++;
    }

    /// <summary>Read Kristal-style JSON (with // and /* */ comments, trailing commas, and unquoted {placeholders}).</summary>
    private static JsonNode? TryParseKristalJson(string path, out string error)
    {
        error = "";
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { error = ex.Message; return null; }

        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return JsonNode.Parse(doc.RootElement.GetRawText());
        }
        catch { /* Fall back to the lenient parsing below */ }

        try
        {
            using var doc = JsonDocument.Parse(SanitizeKristalJson(text), new JsonDocumentOptions { AllowTrailingCommas = true });
            return JsonNode.Parse(doc.RootElement.GetRawText());
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    /// <summary>Strip comments → placeholders {xxx} → trailing commas.</summary>
    private static string SanitizeKristalJson(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool inStr = false, esc = false, inLine = false, inBlock = false;
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (inLine) { if (c == '\n') { inLine = false; sb.Append(c); } continue; }
            if (inBlock) { if (c == '*' && next == '/') { inBlock = false; i++; } continue; }
            if (inStr)
            {
                sb.Append(c);
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') { inStr = true; sb.Append(c); continue; }
            if (c == '/' && next == '/') { inLine = true; i++; continue; }
            if (c == '/' && next == '*') { inBlock = true; i++; continue; }
            sb.Append(c);
        }
        var s = Regex.Replace(sb.ToString(), @":\s*\{(\w+)\}", ": 0");
        s = Regex.Replace(s, @"\{(\w+)\}", "");
        return Regex.Replace(s, @",\s*([}\]])", "$1");
    }

    private static string Field(JsonNode? root, string key)
    {
        var v = root?[key];
        if (v == null) return "";
        var s = v.ToString().Trim().Trim('"');
        if (s.StartsWith("{") && s.EndsWith("}")) return "";   // Kristal template placeholder
        return s.Trim();
    }

    private static int FieldInt(JsonNode? root, string key, int fallback)
    {
        var s = Field(root, key);
        return int.TryParse(s, out var i) ? i : fallback;
    }
}
