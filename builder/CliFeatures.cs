using System.Text.Json;
using static Neutraled.Builder.Lang;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Unified CLI entry point for the new features (profiles / snapshots / restore points / blacklist / GameBanana / download queue / plugins / themes / language packs / Web UI).
/// Why not put it into the big switch in Program.cs: these options need "a subcommand + several positional arguments + optional flags";
/// spreading them out in Program.cs would add 40+ cases and 30+ local variables. Here a separate scanner keeps it simple (any non -- token after the main switch is a positional argument).
/// Wiring point: Program.Main calls <see cref="Detect"/> after Lang.Init and before the old dispatch; on a hit it calls <see cref="Run"/> and returns its return code directly.</summary>
public static class CliFeatures
{
    /// <summary>All main switches handled by this class (used by Detect; the value is the internal command name).</summary>
    private static readonly Dictionary<string, string> Switches = new(StringComparer.Ordinal)
    {
        ["--profile-list"] = "profile-list",
        ["--profile-new"] = "profile-new",
        ["--profile-use"] = "profile-use",
        ["--profile-show"] = "profile-show",
        ["--profile-copy"] = "profile-copy",
        ["--profile-rename"] = "profile-rename",
        ["--profile-delete"] = "profile-delete",
        ["--profile-export"] = "profile-export",
        ["--profile-import"] = "profile-import",
        ["--snapshot-list"] = "snapshot-list",
        ["--snapshot-create"] = "snapshot-create",
        ["--snapshot-use"] = "snapshot-use",
        ["--snapshot-import"] = "snapshot-import",
        ["--snapshot-delete"] = "snapshot-delete",
        ["--snapshot-auto"] = "snapshot-auto",
        ["--restore-list"] = "restore-list",
        ["--restore-create"] = "restore-create",
        ["--restore-apply"] = "restore-apply",
        ["--restore-export"] = "restore-export",
        ["--restore-import"] = "restore-import",
        ["--restore-delete"] = "restore-delete",
        ["--block-list"] = "block-list",
        ["--block-add"] = "block-add",
        ["--block-remove"] = "block-remove",
        ["--gb-search"] = "gb-search",
        ["--gb-files"] = "gb-files",
        ["--gb-install"] = "gb-install",
        ["--queue-list"] = "queue-list",
        ["--queue-run"] = "queue-run",
        ["--queue-add"] = "queue-add",
        ["--queue-remove"] = "queue-remove",
        ["--plugin-list"] = "plugin-list",
        ["--plugin-enable"] = "plugin-enable",
        ["--plugin-disable"] = "plugin-disable",
        ["--plugin-info"] = "plugin-info",
        ["--plugin-install"] = "plugin-install",
        ["--plugin-remove"] = "plugin-remove",
        ["--plugin-hooks"] = "plugin-hooks",
        ["--theme-list"] = "theme-list",
        ["--theme-use"] = "theme-use",
        ["--theme-show"] = "theme-show",
        ["--theme-import"] = "theme-import",
        ["--lang-list"] = "lang-list",
        ["--lang-use"] = "lang-use",
        ["--lang-coverage"] = "lang-coverage",
        ["--lang-template"] = "lang-template",
        ["--web"] = "web",
        ["--platform-info"] = "platform-info",
    };

    /// <summary>Whether argv contains a switch handled by this class; returns the internal command name or null.</summary>
    public static string? Detect(string[] args)
    {
        foreach (var a in args)
            if (Switches.TryGetValue(a, out var cmd)) return cmd;
        return null;
    }

    /// <summary>Positional arguments after the main switch and before the next --.</summary>
    private static List<string> Tail(string[] a, string sw)
    {
        var r = new List<string>();
        int i = Array.IndexOf(a, sw);
        if (i < 0) return r;
        for (int j = i + 1; j < a.Length; j++)
        {
            if (a[j].StartsWith("--", StringComparison.Ordinal)) break;
            r.Add(a[j]);
        }
        return r;
    }

    /// <summary>Gets the value of a named optional switch: --name X / --out X / --port N ... (returns null when missing).</summary>
    private static string? Opt(string[] a, string name)
    {
        for (int i = 0; i + 1 < a.Length; i++)
            if (a[i] == name) return a[i + 1];
        return null;
    }

    private static bool Flag(string[] a, string name) => Array.IndexOf(a, name) >= 0;

    private static int OptInt(string[] a, string name, int def)
        => int.TryParse(Opt(a, name), out var v) ? v : def;

    /// <summary>Unified message for missing arguments (returns 2 = usage error).</summary>
    private static int Usage(string usage)
    {
        Console.Error.WriteLine(L("用法: {0}", usage));
        return 2;
    }

    /// <summary>Executes one new-feature command; returns the process exit code.</summary>
    public static int Run(string gameRoot, string cmd, string[] args)
    {
        // --json output must be pure JSON (stdout must not mix in Chinese headers / loading logs); other commands keep their original behavior.
        bool json = args.Contains("--json", StringComparer.Ordinal);
        bool pureJson = json && cmd is "profile-list" or "gb-search" or "gb-install";
        if (!pureJson) Console.WriteLine(L("游戏根: {0}", gameRoot));
        try
        {
            // External language packs must take effect before any output (if config.json's lang is ja/ru..., load the table here);
            // skipped for pure JSON output: loading prints a line "loaded N external language packs" to stdout, which breaks parsability,
            // while the profile manifest fields (id/name/enabled/chapters...) have nothing to do with language packs.
            if (!pureJson) LangPacks.LoadAllExternal(gameRoot);
            Lang.SetCode(LangPackRequested(gameRoot, args));

            switch (cmd)
            {
                // ---- profiles ----
                case "profile-list": return Profiles.PrintList(gameRoot, json);
                case "profile-show":
                {
                    var showId = Tail(args, "--profile-show").FirstOrDefault();
                    Profiles.PrintShow(gameRoot, showId);
                    // the specified profile does not exist ⇒ exit code 2 (when id is omitted, the "active profile" is used; no active profile also counts as failure)
                    // ★ the id must be resolved to a concrete value before Load: Load(null) prints an empty "invalid id:"
                    var shownId = string.IsNullOrWhiteSpace(showId) ? Profiles.ActiveId(gameRoot) : showId.Trim();
                    return Profiles.Load(gameRoot, shownId) != null ? 0 : 2;
                }
                case "profile-new":
                {
                    var t = Tail(args, "--profile-new");
                    if (t.Count < 1) return Usage("--profile-new <id> [--name <display name>] [--from <existing profile id>]");
                    var dup = Profiles.Load(gameRoot, t[0]) != null;   // name already exists: Profiles.Create does not overwrite and returns the old profile as-is
                    var p = Profiles.Create(gameRoot, t[0], Opt(args, "--name"), Opt(args, "--from"), Opt(args, "--desc"));
                    // the success line is printed by Profiles.Create itself ("[profile] created ..."), so do not repeat it here;
                    // exit code: 2 = rejected (name already exists / invalid id ⇒ nothing was actually created), 0 = actually created.
                    if (dup || !PathGuard.IsSafeName(p.Id)) return 2;
                    return 0;
                }
                case "profile-use":
                {
                    var t = Tail(args, "--profile-use");
                    if (t.Count < 1) return Usage("--profile-use <id>");
                    var n = Profiles.Apply(gameRoot, t[0]);
                    if (n < 0) return 2;   // -1 = profile does not exist (the reason has already been printed by Profiles)
                    Console.WriteLine(L("[配置档] 已应用 {0}（改动 {1} 个 mod）", t[0], n));
                    return 0;
                }
                case "profile-copy":
                {
                    var t = Tail(args, "--profile-copy");
                    if (t.Count < 2) return Usage("--profile-copy <source id> <target id> [--name <display name>]");
                    return Profiles.Copy(gameRoot, t[0], t[1], Opt(args, "--name")) ? 0 : 1;
                }
                case "profile-rename":
                {
                    var t = Tail(args, "--profile-rename");
                    if (t.Count < 2) return Usage("--profile-rename <old id> <new id>");
                    return Profiles.Rename(gameRoot, t[0], t[1]) ? 0 : 1;
                }
                case "profile-delete":
                {
                    var t = Tail(args, "--profile-delete");
                    if (t.Count < 1) return Usage("--profile-delete <id> [--force]");
                    // rejected (no --force and not an empty profile / profile does not exist) = a usage-level rejection; per SPEC use 2
                    return Profiles.Delete(gameRoot, t[0], Flag(args, "--force")) ? 0 : 2;
                }
                case "profile-export":
                {
                    var t = Tail(args, "--profile-export");
                    if (t.Count < 1) return Usage("--profile-export <id> [--out <file>]");
                    var text = Profiles.Export(gameRoot, t[0]);
                    if (text.Length == 0) return 2;   // the profile cannot be found
                    var outPath = Opt(args, "--out") ?? Path.Combine(gameRoot, "Neutraled", "profiles", t[0] + ".export.json");
                    Paths.SafeWrite(outPath, text);
                    Console.WriteLine(L("[配置档] 已导出 {0} → {1}", t[0], outPath));
                    return 0;
                }
                case "profile-import":
                {
                    var t = Tail(args, "--profile-import");
                    if (t.Count < 1) return Usage("--profile-import <file> [--force]");
                    if (!File.Exists(t[0])) { Paths.Log(L("[配置档] 找不到配置档 {0}", t[0])); return 2; }
                    var n = Profiles.Import(gameRoot, File.ReadAllText(t[0]), Flag(args, "--force"));
                    if (n <= 0) return 2;   // 0 = profile id conflict and no --force was given
                    Console.WriteLine(L("[配置档] 已导入 {0} 条", n));
                    return 0;
                }

                // ---- snapshots ----
                case "snapshot-list": Snapshots.PrintList(gameRoot, Tail(args, "--snapshot-list").FirstOrDefault()); return 0;
                case "snapshot-create":
                {
                    var t = Tail(args, "--snapshot-create");
                    if (t.Count < 1) return Usage("--snapshot-create <modId> [--version <version>] [--note <note>]");
                    Snapshots.Create(gameRoot, t[0], Opt(args, "--version"), "live", Opt(args, "--note"));
                    // the success line is printed by Snapshots itself ("[snapshot] saved {0} @ {1}: N files"), so do not repeat it here
                    return 0;
                }
                case "snapshot-use":
                {
                    var t = Tail(args, "--snapshot-use");
                    if (t.Count < 2) return Usage("--snapshot-use <modId> <version> [--force]");
                    var n = Snapshots.Use(gameRoot, t[0], t[1], Flag(args, "--force"));
                    if (n < 0) return 2;   // -1 = snapshot does not exist
                    Console.WriteLine(L("[快照] 已切回 {0} @ {1}（{2} 个文件）", t[0], t[1], n));
                    return 0;
                }
                case "snapshot-import":
                {
                    var t = Tail(args, "--snapshot-import");
                    if (t.Count < 2) return Usage("--snapshot-import <modId> <dir or zip> [--version <version>]");
                    var s = Snapshots.Import(gameRoot, t[0], t[1], Opt(args, "--version"));
                    Console.WriteLine(L("[快照] 已导入 {0} @ {1}", t[0], s.Version));
                    return 0;
                }
                case "snapshot-delete":
                {
                    var t = Tail(args, "--snapshot-delete");
                    if (t.Count < 2) return Usage("--snapshot-delete <modId> <version> [--force]");
                    return Snapshots.Delete(gameRoot, t[0], t[1], Flag(args, "--force")) ? 0 : 2;
                }
                case "snapshot-auto":
                {
                    var mods = Mods.ScanMods(Paths.ModsRoot(gameRoot), "", true, true);
                    var n = Snapshots.AutoSnapshotAll(gameRoot, mods);
                    Console.WriteLine(L("[快照] 已为 {0} 个 mod 建立保底快照", n));
                    return 0;
                }

                // ---- restore points ----
                case "restore-list": RestorePoints.PrintList(gameRoot); return 0;
                case "restore-create":
                {
                    var p = RestorePoints.Create(gameRoot, Opt(args, "--name"), Opt(args, "--from") ?? "live", Opt(args, "--profile"),
                                               !Flag(args, "--no-backup"));   // --no-backup = only save the manifest, do not copy data.win (saves disk space)
                    Console.WriteLine(L("[恢复点] 已创建 {0}（{1}）", p.Id, p.Name));
                    return 0;
                }
                case "restore-apply":
                {
                    var t = Tail(args, "--restore-apply");
                    if (t.Count < 1) return Usage("--restore-apply <id> [--force]");
                    var n = RestorePoints.Apply(gameRoot, t[0], Flag(args, "--force"));
                    // 1 = invalid id / 2 = point does not exist or has no data copy / 3 = rejected because DELTARUNE is running — all of these are rejection codes, passed through as-is
                    if (n is 1 or 2 or 3) return n;
                    Console.WriteLine(L("[恢复点] 已恢复 {0}（{1} 个文件）", t[0], n));
                    return 0;
                }
                case "restore-export":
                {
                    var t = Tail(args, "--restore-export");
                    if (t.Count < 2) return Usage("--restore-export <id> <output.ntlrestore>");
                    var f = RestorePoints.Export(gameRoot, t[0], t[1]);
                    Console.WriteLine(L("[恢复点] 已导出 → {0}", f));
                    return 0;
                }
                case "restore-import":
                {
                    var t = Tail(args, "--restore-import");
                    if (t.Count < 1) return Usage("--restore-import <file.ntlrestore> [--force]");
                    var p = RestorePoints.Import(gameRoot, t[0], Flag(args, "--force"));
                    if (string.IsNullOrEmpty(p.Id)) return 2;   // name already exists and no --force ⇒ nothing was imported; on failure a Point with an empty Id is returned, not null
                    Console.WriteLine(L("[恢复点] 已导入 {0}", p.Id));
                    return 0;
                }
                case "restore-delete":
                {
                    var t = Tail(args, "--restore-delete");
                    if (t.Count < 1) return Usage("--restore-delete <id> [--force]");
                    return RestorePoints.Delete(gameRoot, t[0], Flag(args, "--force")) ? 0 : 2;
                }

                // ---- blacklist ----
                case "block-list": Blacklist.PrintList(gameRoot); return 0;
                case "block-add":
                {
                    var t = Tail(args, "--block-add");
                    if (t.Count < 1) return Usage("--block-add <value> [--kind id|name|category] [--note <note>]");
                    var kind = Opt(args, "--kind") ?? "id";
                    Blacklist.Add(gameRoot, t[0], kind, Opt(args, "--note"));
                    // Blacklist.Add returns void and on failure only prints the reason ⇒ must query back after adding, otherwise an invalid value would also be reported as success
                    var added = Blacklist.List(gameRoot).Any(e =>
                        string.Equals(e.Value, t[0].Trim(), StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrEmpty(kind) || string.Equals(e.Kind, kind, StringComparison.OrdinalIgnoreCase)));
                    if (!added) return 2;
                    Console.WriteLine(L("[黑名单] 已加入 {0}", t[0]));
                    return 0;
                }
                case "block-remove":
                {
                    var t = Tail(args, "--block-remove");
                    if (t.Count < 1) return Usage("--block-remove <value> [--kind id|name|category]");
                    return Blacklist.Remove(gameRoot, t[0], Opt(args, "--kind") ?? "id") ? 0 : 2;
                }

                // ---- GameBanana / download queue ----
                case "gb-search":
                {
                    var t = Tail(args, "--gb-search");
                    int perPage = 15;
                    var pp = Opt(args, "--per-page");
                    if (pp != null && !int.TryParse(pp, out perPage))
                    {
                        Console.Error.WriteLine(L("[错误] --per-page 需要整数: {0}", pp));
                        return 2;
                    }
                    // legacy alias: shares GbSearch.Run with --search (blacklist filtered by default; --dry-run makes zero network calls).
                    return GbSearch.Run(gameRoot, new SearchOptions
                    {
                        Query = string.Join(' ', t),
                        PerPage = perPage,
                        UseBlocklist = !Flag(args, "--no-blocklist"),
                        Json = json,
                        DryRun = Flag(args, "--dry-run"),
                        Alias = "--gb-search",
                    });
                }
                case "gb-files":
                {
                    var t = Tail(args, "--gb-files");
                    if (t.Count < 1 || !int.TryParse(t[0], out var id)) return Usage("--gb-files <modId> [--gb-type Mod]");
                    return GbBrowse.Files(gameRoot, id, Opt(args, "--gb-type") ?? "Mod").GetAwaiter().GetResult();
                }
                case "gb-install":
                {
                    var t = Tail(args, "--gb-install");
                    if (t.Count < 1 || !int.TryParse(t[0], out var id)) return Usage("--gb-install <modId> [--file N] [--chapter <chapter>] [--force]");
                    int? fileIndex = null;
                    var fs = Opt(args, "--file");
                    if (fs != null)
                    {
                        if (!int.TryParse(fs, out var fid))
                        {
                            Console.Error.WriteLine(L("[错误] --file 需要整数: {0}", fs));
                            return 2;
                        }
                        fileIndex = fid;
                    }
                    var chapter = Opt(args, "--chapter");
                    // legacy alias: shares InstallFlow.Run with --install-id (probe → download → import).
                    // the new entry points' --as / --as-delta are also wired up here; the old name is not a functional subset.
                    return InstallFlow.Run(gameRoot, new InstallOptions
                    {
                        Value = id.ToString(),
                        FileIndex = fileIndex,
                        Type = Opt(args, "--gb-type") ?? "Mod",
                        Chapter = chapter,
                        ChapterExplicit = chapter != null,
                        As = Opt(args, "--as"),
                        AsDelta = Flag(args, "--as-delta"),
                        Force = Flag(args, "--force"),
                        DryRun = Flag(args, "--dry-run"),
                        Json = json,
                        Alias = "--gb-install",
                    });
                }
                case "queue-list": DownloadQueue.PrintList(gameRoot); return 0;
                case "queue-add":
                {
                    var t = Tail(args, "--queue-add");
                    if (t.Count < 1 || !int.TryParse(t[0], out var gid)) return Usage("--queue-add <modId> [--name <name>] [--file N] [--url <url>] [--size <bytes>] [--gb-type Mod]");
                    var it = DownloadQueue.Enqueue(gameRoot, gid, Opt(args, "--name") ?? ("GameBanana #" + gid),
                        Opt(args, "--file") is string qf && int.TryParse(qf, out var qid) ? qid : null,
                        Opt(args, "--url"),
                        OptInt(args, "--size", 0),
                        Opt(args, "--gb-type") ?? "Mod");
                    if (it == null || it.Id.Length == 0) return 3;
                    Console.WriteLine(L("[队列] 已入队 {0}", it.Id));
                    return 0;
                }
                case "queue-remove":
                {
                    var t = Tail(args, "--queue-remove");
                    if (t.Count < 1) return Usage("--queue-remove <entry id> [--delete-file]");
                    return DownloadQueue.Remove(gameRoot, t[0], Flag(args, "--delete-file")) ? 0 : 3;
                }
                case "queue-run":
                {
                    // same reason as --gb-install: without injecting the hook, the queue finishes without installing anything
                    GbBrowse.ImportHook ??= Program.ImportModForHook;
                    // DownloadQueue.Run returns the "number of failures" rather than 0/1
                    var failed = DownloadQueue.Run(gameRoot, !Flag(args, "--no-install"), Flag(args, "--delete-after"));
                    return failed > 0 ? 1 : 0;
                }

                // ---- plugins ----
                case "plugin-list": Plugins.PrintList(gameRoot); return 0;
                case "plugin-enable":
                {
                    var t = Tail(args, "--plugin-enable");
                    if (t.Count < 1) return Usage("--plugin-enable <plugin id>");
                    return Plugins.Enable(gameRoot, t[0]);
                }
                case "plugin-disable":
                {
                    var t = Tail(args, "--plugin-disable");
                    if (t.Count < 1) return Usage("--plugin-disable <plugin id>");
                    return Plugins.Disable(gameRoot, t[0]);
                }
                case "plugin-info":
                {
                    var t = Tail(args, "--plugin-info");
                    if (t.Count < 1) return Usage("--plugin-info <plugin id>");
                    return Plugins.Info(gameRoot, t[0]);
                }
                case "plugin-install":
                {
                    var t = Tail(args, "--plugin-install");
                    if (t.Count < 1) return Usage("--plugin-install <dir or .ntlplugin> [--force]");
                    return Plugins.Install(gameRoot, t[0], Flag(args, "--force"));
                }
                case "plugin-remove":
                {
                    var t = Tail(args, "--plugin-remove");
                    if (t.Count < 1) return Usage("--plugin-remove <plugin id> [--force]");
                    return Plugins.Remove(gameRoot, t[0], Flag(args, "--force")) ? 0 : 2;
                }
                case "plugin-hooks":
                {
                    PluginHost.Load(gameRoot);
                    Console.WriteLine(L("[插件] 已加载 {0} 个插件的钩子", PluginHost.HookLog.Count));
                    foreach (var l in PluginHost.HookLog) Console.WriteLine("  " + l);
                    PluginHost.Unload();
                    return 0;
                }

                // ---- themes ----
                case "theme-list": Themes.PrintList(gameRoot); return 0;
                case "theme-use":
                {
                    var t = Tail(args, "--theme-use");
                    if (t.Count < 1) return Usage("--theme-use <theme id>");
                    // Themes.Use already writes config.json and calls ApplyToGameConsole to generate console-theme.json internally,
                    // so it must not be called again here (would write to disk twice + print twice).
                    var rc = Themes.Use(gameRoot, t[0]);
                    if (rc == 0) Console.WriteLine(L("[主题] 已应用 {0}", t[0]));
                    return rc;
                }
                case "theme-show":
                {
                    var t = Tail(args, "--theme-show");
                    if (t.Count < 1) return Usage("--theme-show <theme id>");
                    Console.WriteLine(Themes.Export(gameRoot, t[0]));
                    return 0;
                }
                case "theme-import":
                {
                    var t = Tail(args, "--theme-import");
                    if (t.Count < 1) return Usage("--theme-import <theme.json> [--force]");
                    return Themes.Import(gameRoot, File.ReadAllText(t[0]), Flag(args, "--force"));
                }

                // ---- language packs ----
                case "lang-list": LangPacks.PrintList(gameRoot); return 0;
                case "lang-use":
                {
                    var t = Tail(args, "--lang-use");
                    if (t.Count < 1) return Usage("--lang-use <language code zh|en|ja|ko|ru|es|de|fr|zh-TW>");
                    var code = t[0].Trim().ToLowerInvariant();
                    // builder-cli-007: previously a missing language pack also exited 0 and wrote the invalid code into config.json
                    // (only the next command would discover that the language fell back to Chinese). Now the available list is validated first; on failure exit 1 and do not write the config.
                    var avail = LangPacks.Available(gameRoot);
                    if (!avail.Contains(code, StringComparer.OrdinalIgnoreCase))
                    {
                        Console.WriteLine(L("[语言] 找不到语言包: {0}（可用: {1}）", code, string.Join(", ", avail)));
                        Console.WriteLine(L("       查看明细: --lang-list / 覆盖率: --lang-coverage"));
                        return 1;
                    }
                    LangPacks.LoadExternal(gameRoot, code);
                    Lang.SetCode(code);
                    ConfigFile.SetMany(gameRoot, new Dictionary<string, JsonNode?> { ["lang"] = JsonValue.Create(Lang.Current) });
                    Console.WriteLine(L("[语言] 已切换为 {0}（已写入 config.json）", Lang.Current));
                    return 0;
                }
                case "lang-coverage":
                {
                    // the exit code only expresses "whether everything is complete": 0 = all languages 100% (both on the C# side and in-game), 1 = some language is below target; details are all in the output
                    var bad = LangPacks.Coverage(gameRoot, Tail(args, "--lang-coverage").FirstOrDefault());
                    return bad == 0 ? 0 : 1;
                }
                case "lang-template":
                {
                    var t = Tail(args, "--lang-template");
                    if (t.Count < 1) return Usage("--lang-template <language code> [--out <file>]");
                    var outPath = Opt(args, "--out") ?? Path.Combine(Paths.LangRoot(gameRoot), "template_" + t[0] + ".json");
                    LangPacks.ExportTemplate(gameRoot, t[0], outPath);
                    Console.WriteLine(L("[语言] 模板已导出 → {0}", outPath));
                    return 0;
                }

                // ---- Web UI ----
                case "web":
                {
                    // hooks (before/after_import, before/after_deploy) are triggered by Import / Deploy themselves; this only forwards, to avoid double triggering
                    GbBrowse.ImportHook = Program.ImportModForHook;
                    WebUi.DeployHook = Program.DeployHookForWeb;
                    return WebUi.Start(gameRoot, OptInt(args, "--port", 7931), !Flag(args, "--no-open"), Flag(args, "--auto-stop"));
                }

                case "platform-info":
                    Console.WriteLine(Platform.Describe(gameRoot));
                    return 0;
            }
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(L("[错误] {0}", ex.Message));
            if (Environment.GetEnvironmentVariable("NTL_DEBUG") == "1") Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    /// <summary>Besides --lang, config.json's lang determines the external language packs (this function only reads the config and does not rewrite config.json).</summary>
    private static string LangPackRequested(string gameRoot, string[] args)
    {
        var explicitCode = Opt(args, "--lang");
        if (!string.IsNullOrWhiteSpace(explicitCode)) return explicitCode!;
        // NTL_LANG is on par with --lang (Lang.Init has already switched languages according to it); if only config.json were consulted here,
        // the newly added output of --gb-search / --gb-install would be pushed back to Chinese (CJK mixed in English mode).
        var envCode = Environment.GetEnvironmentVariable("NTL_LANG");
        if (!string.IsNullOrWhiteSpace(envCode) &&
            !string.Equals(envCode, "auto", StringComparison.OrdinalIgnoreCase)) return envCode!;
        return ConfigFile.GetString(gameRoot, "lang") ?? "zh";
    }
}
