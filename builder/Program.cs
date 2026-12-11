using System.Text.Json;
using UndertaleModLib;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

public static class Program
{
    /// <summary>Compares version numbers: returns 1 when a &gt; b, 0 when equal, -1 when smaller (numeric comparison per dot-separated segment; invalid segments count as 0)</summary>
    private static int CompareVersion(string? a, string? b)
    {
        var pa = (a ?? "0").Split('.', '-', '+');
        var pb = (b ?? "0").Split('.', '-', '+');
        var n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int va = (i < pa.Length && int.TryParse(pa[i], out var x)) ? x : 0;
            int vb = (i < pb.Length && int.TryParse(pb[i], out var y)) ? y : 0;
            if (va != vb) return va > vb ? 1 : -1;
        }
        return 0;
    }

    /// <summary>Deployment entry point called by SelfTest</summary>
    public static int DeployAllForTest(string gameRoot, string chapter) => DeployAll(gameRoot, chapter);

    /// <summary>Whether the last Deploy took the idempotent skip because the signature matched — a language-independent structured signal for SelfTest to probe (it used to grep a Chinese literal, which misfired in en mode)</summary>
    public static bool LastDeploySkipped;

    private static int ModInstallListCli(string gameRoot, bool json)
    {
        // C4 P1-13: the scan result of --mod-list --json shares the ModScanner criteria with the GUI "mod list" and the deployment scan.
        if (json) return ModScanner.CliJson(gameRoot);
        ModInstall.ListInstalled(gameRoot);
        return 0;
    }

    private static int KristalValidateCli(string gameRoot, string src)
    {
        // builder-cli-005: an explicit --game must take effect (it used to use Paths.DetectGameRoot(), so a test in a sandbox wrote to the real game root)
        KristalValidate.Validate(src, gameRoot);
        return 0;
    }

    private static int KristalConvertCli(string gameRoot, string src)
    {
        // builder-cli-005: same as above — the output directory follows --game and no longer writes to the real-machine directory derived by DetectGameRoot()
        var outDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal-converted");
        KristalConvert.Convert(src, outDir);
        return 0;
    }

    private static int SmokeCli(string gameRoot)
    {
        var rep = Smoke.Run(gameRoot);
        return (rep.Broken > 0) ? 1 : 0;
    }

    private static int DoctorCli(string gameRoot)
    {
        var rep = Doctor.Run(gameRoot);
        return (rep.Count("error") > 0) ? 1 : 0;
    }

    private static int CacheDedupCli(string gameRoot)
    {
        var root = Paths.NeutraledRoot(gameRoot);
        Console.WriteLine(L("===== 缓存去重 ====="));
        CacheOpt.Deduplicate(Path.Combine(root, "cache"));
        return 0;
    }

    private static int SaveGuardListCli(string gameRoot)
    {
        SaveGuard.List(gameRoot);
        return 0;
    }

    /// <summary>Deployment hook for the Web UI: deploys one chapter (exactly the same path as the command line --deploy --chapter X).</summary>
    public static int DeployHookForWeb(string gameRoot, string chapter) => DeployAll(gameRoot, chapter);

    /// <summary>Plugin host: called once before a flow that "involves plugins", such as deploy/import.
    /// Fully quiet when there are no plugins (no printing, no directory creation), so it never pollutes the output assertions of existing suites.</summary>
    public static void PluginBoot(string gameRoot)
    {
        try { if (!PluginHost.IsLoaded) PluginHost.Load(gameRoot); }
        catch (Exception ex) { Paths.Log(L("[插件] 宿主加载失败: {0}", ex.Message)); }
    }

    /// <summary>Fires the plugin hook; a non-zero return = the plugin vetoes (the caller should abort and return that code).
    /// The hook is "cooperative": plugins are in-process assemblies, and the only guarantee here is that "anything without a declared permission is rejected".</summary>
    public static int PluginFire(string hook, object? payload = null)
    {
        try
        {
            var json = payload == null ? null : System.Text.Json.JsonSerializer.Serialize(payload);
            return PluginHost.Fire(hook, json);
        }
        catch (Exception ex) { Paths.Log(L("[插件] 钩子 {0} 异常: {1}", hook, ex.Message)); return 0; }
    }

    /// <summary>Import hook for GameBanana / the download queue: imports an already-downloaded archive (or directory) as a mod
    /// (same path as --import-mod; when modNameHint is empty the name is decided by the package metadata).</summary>
    public static int ImportModForHook(string gameRoot, string path, string? modNameHint, bool force)
        => ModdingImport.Import(gameRoot, path, modNameHint, null, false, force, null);

    /// <summary>--game on the command line takes precedence over auto-detection.<para>The exe in a release package (install/ + src/) is not inside the game directory,
    /// so searching upwards for DELTARUNE.exe does not find the game root ⇒ every command must honor --game.</para></summary>
    static string EffectiveGameRoot(string[] args)
    {
        for (int k = 0; k + 1 < args.Length; k++)
            if (args[k] == "--game" && !string.IsNullOrWhiteSpace(args[k + 1]))
                return NormalizeGameRoot(Path.GetFullPath(args[k + 1]));
        return Paths.DetectGameRoot();
    }

    /// <summary>★ Fallback: when someone passes the <c>Neutraled</c> directory as the game root, correct it back to its parent.
    /// <para>Battle scar: the <c>scripts\watch-external.vbs</c> generated by <c>--watch-autostart on</c> in 1.0.3 / 1.0.4 had
    /// <c>--game</c> written as the Neutraled directory (already fixed in the source WatchAutostart.WatcherVbsBody), so the watch process started at logon / unlock /
    /// by the per-minute fallback treated Neutraled as the game root: config / lang were unreadable (logs fell back to English),
    /// the <c>Neutraled\chapters.json</c> check failed, the Kristal Chinese fallback path was wrong, and the panel's "redeploy" deployed into
    /// <c>...\Neutraled\Neutraled\</c>, leaving a garbage directory such as <c>...\Neutraled\Neutraled\logs\watch-external.log</c>.</para>
    /// <para>Old vbs scripts are already sitting on user machines and are only rewritten when "enable autostart" is clicked again, so we accept the Neutraled directory here too:
    /// swapping in the fixed exe restores normal behavior automatically. We only correct it when the parent **looks like a game root** (otherwise it is returned unchanged).</para></summary>
    internal static string NormalizeGameRoot(string root)
    {
        try
        {
            var trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(Path.GetFileName(trimmed), "Neutraled", StringComparison.OrdinalIgnoreCase)) return root;
            var parent = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(parent)) return root;
            bool looksLikeGame = File.Exists(Path.Combine(parent, "DELTARUNE.exe"))
                              || File.Exists(Path.Combine(parent, "data.win"))
                              || Directory.Exists(Path.Combine(parent, "chapter1_windows"));
            return looksLikeGame ? parent : root;
        }
        catch { return root; }
    }

    public static int Main(string[] args)
    {
        // All output is UTF-8 (the GUI / scripts read UTF-8, which avoids mojibake for Chinese text)
        // The language must be determined before any output: --lang > env var NTL_LANG > lang in config.json > zh
        string? cliLang = null;
        for (int k = 0; k + 1 < args.Length; k++)
            if (args[k] == "--lang") cliLang = args[k + 1];
        var workspaceCli = args.Any(a => a is "--workspace-open" or "--workspace-validate" or "--workspace-config"
            or "--workspace-resources" or "--workspace-dependencies" or "--workspace-conflicts");
        // A workspace query has no dependency on the installed game. In particular, do not detect a game root
        // or read Neutraled/config.json just to choose the language for this read-only CLI surface.
        Lang.Init(cliLang, workspaceCli ? null : EffectiveGameRoot(args));

        // ---- C4/P0-4 parse order: --help → pre-scan main command → (feature commands only when there is no main command) → main switch validation ----
        // --help must be handled first: otherwise `--help --gb-search x` gets grabbed by the feature scan to run a search (same class of bug as A3 F03)
        // C4 P1-1: this must go through CliHelp too, otherwise --help all / --help <switch> / --help --audit never reach the layered logic.
        if (args.Contains("--help") || args.Contains("-h")) return CliHelp.Dispatch(args, PrintHelp);

        var scanFeature = Array.Find(args, CliCatalog.IsFeatureSwitch);
        // builder-cli-004: --version is also a named option of feature commands (--snapshot-create <id> --version 1.0.0),
        // so with a feature switch present it no longer counts as a "main command"; otherwise it would be misjudged as "feature switch + main command" mixed usage.
        var ignoreVersionForFeature = scanFeature != null;
        var scanCmd = CliCatalog.MainCommandSwitch(args, ignoreVersionForFeature);
        var mainCmds = CliCatalog.MainCommandsDistinct(args, ignoreVersionForFeature);
        // UX-24: multiple main commands used to be silent last-wins (--deploy --info kept only info); spell that out once here.
        if (mainCmds.Count > 1)
        {
            Console.WriteLine(L("[错误] 一次只能运行一个主命令：{0} + {1}（共 {2} 个）；用 --help 查看用法",
                mainCmds[0], mainCmds[1], mainCmds.Count));
            return 2;
        }
        if (scanCmd != null && scanFeature != null)
        {
            // Previously CliFeatures scanned first and returned immediately ⇒ `--deploy --gb-search x` silently dropped --deploy (A3 F03).
            Console.WriteLine(L("[错误] 功能开关不能和主命令混用：{0} + {1}", scanCmd, scanFeature));
            Console.WriteLine(L("       功能命令（--profile-* / --snapshot-* / --gb-* / --queue-* / --plugin-* / --theme-* / --lang-* / --web 等）必须单独运行。"));
            return 2;
        }

        // Unified entry point for new features: profiles / snapshots / restore points / blacklist / GameBanana / download queue / plugins / themes / language packs / Web UI.
        // These switches carry subcommands and positional arguments and are all parsed by builder/CliFeatures.cs; on a hit they execute and return the exit code directly.
        // ★ Runs only when there is "no main command": main commands take priority, and conflicts were already reported above.
        try
        {
            var feat = scanCmd == null ? CliFeatures.Detect(args) : null;
            if (feat != null)
            {
                // --game <root> must apply to feature switches as well: otherwise running --profile-* in a sandbox/test writes to the real game root
                return CliFeatures.Run(EffectiveGameRoot(args), feat, args);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(L("[错误] {0}", ex.Message));
            return 1;
        }

        try
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.InputEncoding = System.Text.Encoding.UTF8;
        }
        catch { }

        try
        {
            string? cmd = null;
            // P0-2: write commands default to root (the old behavior was a global default of chapter4, so a bare --deploy quietly deployed chapter 4);
            // read-only commands default to chapter1 via ReadChapter; import/base commands keep chapter4 as a compatibility default via ImportChapter.
            string chapter = "root";
            string? dumpTarget = null;
            string? listFilter = null;
            string? importPath = null;
            string? workspaceFilter = null;   // --workspace-filter <prefix>: optional prefix filter of --workspace-resources
            string mapId = "";
            string mapOut = "";
            string cacheMaxMb = "";
            string gameRootArg = "";
            string srcArg = "";
            string saveName = "";
            string backupFrom = "";         // Trusted sources for --repair-backup: mirror|live|file:<path>
            string baselineSub = "";        // --baseline verify|repair|restore|status (C4 P1-4)
            string configArg = "";          // --config-get <key> / --config-set <key=value> (C4 P1-8)
            bool jsonOut = false;           // --deploy-state --json: machine-readable output (for the GUI / scripts)
            bool genDocsCheck = false;      // --gen-docs --check: only compares whether the docs are stale, does not write to disk (C4 P1-1)
        bool selfTestNoLaunch = false;
        bool modForce = false;
        bool dryRun = false;
        bool chapterExplicit = false;
        bool noRoot = false;            // --no-root: an explicit single-chapter target deploys only that chapter, without root (P0-2)
        bool ignoreUnknown = false;        // --ignore-unknown: skips unknown-switch validation (for script pass-through)
        var parseErrors = new List<string>();   // Unknown switches / missing values / extra arguments (all reported uniformly after the loop, exit 2)
        bool diffOverride = false;
        bool diffVerbose = false;
        string? baseArg = null;
        string gbModel = "Mod";
        string? probeCode = null;
        string? probeMode = null;
        string? packsOut = null;
        var withDirs = new List<string>();
            string? modName = null;
            string? author = null;
            bool timeline = true;
            string? saveTarget = null;
            int bsideSlot = 0;
            bool bsideAllSlots = false;
            int bsideFromSlot = -1;            // --from-slot: source slot (-1 = rewrite the target slot in place)
            double? bsideFlag915 = null;       // --flag915 / --phase: target B-side progress (null = take the per-chapter default)
            bool sendF2 = false;
            bool keepProc = false;
            string? sendText = null;
            string? sendKeys = null;
            string? searchQuery = null;
            string? fetchId = null;
            string? installUrl = null;      // C4 P1-3: direct link for --install-url
            string? routeProbe = null;      // C4 P1-3: local path for --route-probe
            string? asKind = null;          // C4 P1-3: package type forced by --as
            int? perPage = null;            // C4 P1-2: --per-page (1..100)
            int? fileIndex = null;          // C4 P1-3: 1-based sequence number for --file
            bool noBlocklist = false;       // C4 P1-2: --no-blocklist
            bool asDelta = false;           // C4 P1-3: --as-delta keeps the old delta behavior
            string? spriteQuery = null;
            string? findPattern = null;
            string? objFilter = null;
            string? roomQuery = null;
            string? packName = null;
            string? chapMode = null;          // --new-chapter: independent|overlay|fork
            int chapSlot = 0;                 // --new-chapter: --slot N (0=auto)
            string? chapFork = null;          // --new-chapter: --fork <mod>[:author[:chapterN]]
            string chapTemplate = "room";     // --new-chapter: --template room|empty
            string? watchMode = null;         // --watch-autostart: on|off|status (omitted = status, read-only)

            // ---- Value-completeness pre-scan (C4/P0-4): when a switch like --chapter is missing its value, the case's `when i+1<len` guard skips it,
            // which used to look like "silently ignored → quietly used the default chapter"; it is now uniformly judged a usage error here (exit 2).
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
                if (!CliCatalog.RequiresValueOf(args[i])) continue;
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    parseErrors.Add(L("[缺少取值] {0} 后面必须跟一个值", args[i]));
            }

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--lang" when i + 1 < args.Length: cliLang = args[++i]; break;
                    case "--deploy": cmd = "deploy"; break;
                case "--lint": cmd = "lint"; break;
                case "--deploy-all": cmd = "deploy-all"; break;
                case "--add-external":
                    cmd = "add-external";
                    importPath = args[++i];                        // exe path
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) extName = args[++i];
                    break;
                case "--ext-args": extArgs = args[++i]; break;
                case "--force": ForceDeploy = true; break;
                case "--force-timelines": ForceTimelines = true; break;
            case "--no-timelines": NoTimelines = true; break;   // For parallel workers: timelines are deployed centrally by the parent process
                case "--audit-inputscan": cmd = "audit-inputscan"; importPath = args[++i]; break;
                case "--no-cache": NoCache = true; Cache.NoCache = true; Mods.NoCache = true; Injector.NoCache = true; break;
                case "--import-all":
                    cmd = "import-all";
                    importPath = args[++i];
                    break;
                case "--jobs": Jobs = int.Parse(args[++i]); break;
                case "--extract":
                    cmd = "extract";
                    importPath = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) mapOut = args[++i];
                    break;
                case "--font-probe":
                    cmd = "font-probe";
                    // The positional argument (data.win path) is optional: when omitted, the data.win of the chapter given by --chapter is used
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) mapOut = args[++i];
                    break;
                case "--make-cjk-font":
                    cmd = "make-cjk-font";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    break;
                case "--font-native":
                    cmd = "font-native";
                    // The positional arguments (data.win path, output directory) are optional: when omitted, the data.win of --chapter and .tmp/font-native are used
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) mapOut = args[++i];
                    break;
                case "--font-source": FontSource = args[++i]; break;
                case "--ttf": CjkTtf = args[++i]; break;
                case "--size": CjkSize = int.Parse(args[++i]); break;
                case "--charset": CjkCharset = args[++i]; break;
                case "--chars": CjkChars = args[++i]; break;
                case "--font-name": CjkName = args[++i]; break;
                case "--from-font": CjkFromWin = args[++i]; break;
                case "--source-font": CjkSourceFont = args[++i]; break;
                case "--doctor": cmd = "doctor"; break;
                case "--smoke": cmd = "smoke"; break;
                case "--api-doc": cmd = "api-doc"; break;
                case "--selftest": cmd = "selftest"; break;
                case "--probe-timeline-runtime": cmd = "probe-timeline-runtime"; break;
                case "--no-launch": selfTestNoLaunch = true; break;
                case "--no-start": NoStart = true; break;   // C4 P1-6: deploy only, do not launch
                case "--new-mod" when i + 1 < args.Length: cmd = "new-mod"; modName = args[++i]; break;
                case "--fast-deploy": Injector.FastDeploy = true; break;
                case "--full-deploy": FullDeployForced = true; break;
                case "--self-check": SelfCheckOn = true; break;
                    case "--info": cmd = "info"; break;
                    case "--verify": cmd = "verify"; break;
                    case "--content-check":
                        cmd = "content-check";
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { chapter = args[++i]; chapterExplicit = true; }
                        break;
                    case "--dump" when i + 1 < args.Length: cmd = "dump"; dumpTarget = args[++i]; break;
                    case "--list" when i + 1 < args.Length: cmd = "list"; listFilter = args[++i]; break;
                    case "--import-delta" when i + 1 < args.Length: cmd = "import-delta"; importPath = args[++i]; break;
                    case "--name" when i + 1 < args.Length: modName = args[++i]; break;
                    case "--author" when i + 1 < args.Length: author = args[++i]; break;
                    case "--search" when i + 1 < args.Length: cmd = "search"; searchQuery = args[++i]; break;
                    // C4 P1-3: the single entry point for download + import (the old names --fetch / --fetch-mod / --gb-install are aliases)
                    case "--install-id" when i + 1 < args.Length: cmd = "install-id"; fetchId = args[++i]; break;
                    case "--install-url" when i + 1 < args.Length: cmd = "install-url"; installUrl = args[++i]; break;
                    case "--route-probe" when i + 1 < args.Length: cmd = "route-probe"; routeProbe = args[++i]; break;
                    case "--as" when i + 1 < args.Length: asKind = args[++i]; break;
                    case "--as-delta": asDelta = true; break;
                    case "--per-page" when i + 1 < args.Length:
                        {
                            var raw = args[++i];
                            if (int.TryParse(raw, out var pp)) perPage = pp;
                            else parseErrors.Add(L("[错误] --per-page 需要整数: {0}", raw));
                        }
                        break;
                    // C4 P1-3: --file is uniformly a 1-based file index (see C4-p12-p13.md for the old --gb-install "file id" semantics)
                    case "--file" when i + 1 < args.Length:
                        {
                            var raw = args[++i];
                            if (int.TryParse(raw, out var fi)) fileIndex = fi;
                            else parseErrors.Add(L("[错误] --file 需要整数: {0}", raw));
                        }
                        break;
                    case "--no-blocklist": noBlocklist = true; break;
                    case "--fetch" when i + 1 < args.Length: cmd = "fetch"; fetchId = args[++i]; break;
                    case "--sprite" when i + 1 < args.Length: cmd = "sprite"; spriteQuery = args[++i]; break;
                    case "--listsprites" when i + 1 < args.Length: cmd = "listsprites"; spriteQuery = args[++i]; break;
                    // The target can be a positional argument (--restore-chapter chapter2, the historical form) or --chapter (--restore-chapter --chapter chapter2, the C4 consolidated form)
                    case "--restore-chapter":
                        cmd = "restore";
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("-")) { chapter = args[++i]; chapterExplicit = true; }
                        break;
                    // C4 P0-3: restore according to the deployment session recorded by the last --launch (no arguments; the usual --dry-run / --json switches suffice)
                    case "--restore-session": cmd = "restore-session"; break;
                    // ---- Original-backup hygiene (baseline) ----
                    case "--verify-backup": cmd = "verify-backup"; break;
                    case "--repair-backup": cmd = "repair-backup"; break;
                    // C4 P1-4: consolidated backup semantics — --baseline verify|repair|restore|status (the old names remain as aliases)
                    case "--baseline" when i + 1 < args.Length: cmd = "baseline"; baselineSub = args[++i]; break;
                    case "--backup-status": cmd = "backup-status"; break;
                    case "--deploy-state": cmd = "deploy-state"; break;
                case "--frontend-matrix": cmd = "frontend-matrix"; break;   // C4 P1-11   // read-only: whether live is the original or already deployed
                    // C4 P1-8 / P1-5: config key catalog (single source of truth) and the single source of truth for language
                    case "--config-keys": cmd = "config-keys"; break;
                    case "--config-get" when i + 1 < args.Length: cmd = "config-get"; configArg = args[++i]; break;
                    case "--config-set" when i + 1 < args.Length: cmd = "config-set"; configArg = args[++i]; break;
                    case "--config-migrate": cmd = "config-migrate"; break;
                    case "--lang-resolve": cmd = "lang-resolve"; break;
                    case "--lang-migrate": cmd = "lang-migrate"; break;
                    case "--json": jsonOut = true; break;
                    case "--gen-docs": cmd = "gen-docs"; break;   // C4 P1-1: generate docs/CLI_REFERENCE.md from the switch catalog
                    case "--check": genDocsCheck = true; break;
                    case "--from" when i + 1 < args.Length: backupFrom = args[++i]; break;
                    case "--version": cmd = "version"; break;
                    case "--find" when i + 1 < args.Length: cmd = "find"; findPattern = args[++i]; break;
                    case "--listobjs" when i + 1 < args.Length: cmd = "listobjs"; objFilter = args[++i]; break;
                    case "--listrooms": cmd = "listrooms"; break;
                    case "--gameinfo": cmd = "gameinfo"; break;
                    case "--from-slot" when i + 1 < args.Length: bsideFromSlot = int.Parse(args[++i]); break;
                    case "--flag915" when i + 1 < args.Length:
                        if (double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f915)) bsideFlag915 = f915;
                        break;
                    case "--phase" when i + 1 < args.Length:   // Synonym of --flag915: the value is the progress of flag[915]
                        if (double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fph)) bsideFlag915 = fph;
                        break;
                    case "--bside-list": cmd = "bside-list"; break;
                case "--import-kristal-map" when i + 1 < args.Length: cmd = "import-kristal-map"; importPath = args[++i]; break;
                case "--map-id" when i + 1 < args.Length: mapId = args[++i]; break;
                case "--install": cmd = "install"; break;
                case "--mod-install" when i + 1 < args.Length: cmd = "mod-install"; importPath = args[++i]; break;
                case "--import-mod" when i + 1 < args.Length: cmd = "import-mod"; importPath = args[++i]; break;
                case "--dry-run": dryRun = true; break;
                case "--extract-diff" when i + 1 < args.Length: cmd = "extract-diff"; importPath = args[++i]; break;
                case "--diff-override": diffOverride = true; break;
                case "--diff-verbose": diffVerbose = true; break;
                case "--layer-from-base" when i + 1 < args.Length: cmd = "layer-from-base"; importPath = args[++i]; break;
                case "--project-check" when i + 1 < args.Length: cmd = "project-check"; importPath = args[++i]; break;
                case "--workspace-open" when i + 1 < args.Length: cmd = "workspace-open"; importPath = args[++i]; break;
                case "--workspace-validate" when i + 1 < args.Length: cmd = "workspace-validate"; importPath = args[++i]; break;
                case "--workspace-config" when i + 1 < args.Length: cmd = "workspace-config"; importPath = args[++i]; break;
                case "--workspace-resources" when i + 1 < args.Length: cmd = "workspace-resources"; importPath = args[++i]; break;
                case "--workspace-dependencies" when i + 1 < args.Length: cmd = "workspace-dependencies"; importPath = args[++i]; break;
                case "--workspace-conflicts" when i + 1 < args.Length: cmd = "workspace-conflicts"; importPath = args[++i]; break;
                case "--workspace-filter" when i + 1 < args.Length: workspaceFilter = args[++i]; break;
                case "--probe-code" when i + 2 < args.Length: cmd = "probe-code"; importPath = args[++i]; probeCode = args[++i]; break;
                case "--verify-refcopy" when i + 2 < args.Length: cmd = "verify-refcopy"; importPath = args[++i]; probeCode = args[++i]; break;
                case "--probe-selftest": cmd = "probe-selftest"; break;
                case "--merge-selftest": cmd = "merge-selftest"; break;
                case "--probe-object" when i + 2 < args.Length: cmd = "probe-object"; importPath = args[++i]; probeCode = args[++i]; break;
                case "--gml-check" when i + 2 < args.Length:
                    cmd = "gml-check"; importPath = args[++i]; probeCode = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) probeMode = args[++i];
                    break;
                case "--asset-guard" when i + 2 < args.Length: cmd = "asset-guard"; importPath = args[++i]; probeCode = args[++i]; break;
                case "--export-shaders" when i + 2 < args.Length: cmd = "export-shaders"; importPath = args[++i]; probeCode = args[++i]; break;
                case "--export-packs" when i + 1 < args.Length: cmd = "export-packs"; importPath = args[++i]; break;
                case "--kristal-merge" when i + 1 < args.Length: cmd = "kristal-merge"; importPath = args[++i]; break;
                case "--conflicts": cmd = "conflicts"; break;
                case "--watch-external": cmd = "watch-external"; break;
                case "--ensure-watcher": cmd = "ensure-watcher"; break;
                case "--watch-autostart":
                    cmd = "watch-autostart";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) watchMode = args[++i];
                    break;
                case "--focus-test" when i + 1 < args.Length: cmd = "focus-test"; importPath = args[++i]; break;
                case "--send-f2": sendF2 = true; break;
                case "--send-text" when i + 1 < args.Length: cmd = "focus-test"; sendText = args[++i]; break;
                case "--send-keys" when i + 1 < args.Length: cmd = "focus-test"; sendKeys = args[++i]; break;
                case "--keep": keepProc = true; break;
                case "--kristal-console":
                    cmd = "kristal-console";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    break;
                case "--kristal-ensure":
                    cmd = "kristal-ensure";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    break;
                case "--kristal-console-restore":
                    cmd = "kristal-console-restore";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    break;
                case "--with" when i + 1 < args.Length: withDirs.Add(args[++i]); break;
                case "--out" when i + 1 < args.Length: packsOut = args[++i]; break;
                case "--base" when i + 1 < args.Length: baseArg = args[++i]; break;
                case "--base-mod" when i + 1 < args.Length:
                    BaseModId = args[++i];
                    // --base-mod none: explicitly asks for "do not use the data.win of a full-package mod, use the original backup".
                    // It is also the forced channel for "full-package base drift" (the game was updated but the mod was not),
                    // so it needs its own flag: the inheritAll fallback in Deploy would override none.
                    BaseModNone = string.Equals(BaseModId.Trim(), "none", StringComparison.OrdinalIgnoreCase);
                    break;
                case "--update-check": cmd = "update-check"; break;
                case "--adopt-current": cmd = "adopt-current"; break;
                case "--yes" or "-y": Yes = true; break;
                case "--no-update-check": NoUpdateCheck = true; break;
                // Task 50: --install must be usable in a sandbox; it still needs the game directory, but not the shell side effects.
                case "--no-shell": NoShell = true; break;
                case "--accept-base-drift": AcceptBaseDrift = true; break;
                case "--fetch-mod" when i + 1 < args.Length: cmd = "fetch-mod"; fetchId = args[++i]; break;
                case "--model" when i + 1 < args.Length: gbModel = args[++i]; break;
                // builder-cli-017: --gb-type used to be missing from the main switch whitelist → --install-id 123 --gb-type Mod was rejected as an unknown switch
                case "--gb-type" when i + 1 < args.Length: gbModel = args[++i]; break;
                case "--mod-list": cmd = "mod-list"; break;
                case "--mod-force": modForce = true; break;
                case "--uninstall": cmd = "uninstall"; break;
                case "--game" when i + 1 < args.Length: gameRootArg = args[++i]; break;
                case "--src" when i + 1 < args.Length: srcArg = args[++i]; break;
                case "--save-list": cmd = "save-list"; break;
                case "--restore-save": cmd = "restore-save";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) saveName = args[++i];
                    break;
                case "--cache-list": cmd = "cache-list"; break;
                case "--make-icon": cmd = "make-icon"; mapOut = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : null; break;
                case "--cache-check":
                    cmd = "cache-check";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) chapter = args[++i];
                    break;
                case "--cache-clear": cmd = "cache-clear"; break;
                case "--cache-dedup": cmd = "cache-dedup"; break;
                case "--cache-applied":
                    cmd = "cache-applied";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { chapter = args[++i]; chapterExplicit = true; }
                    break;
                // C4 P1-6: the chapter of --launch became an optional positional value (a bare --launch = root; Studio uses --launch --no-start)
                case "--launch":
                    cmd = "launch";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-")) { chapter = args[++i]; chapterExplicit = true; }
                    break;
                case "--cache-max" when i + 1 < args.Length: cacheMaxMb = args[++i]; break;
                // GUI-M07 / B3: only writes cache_max_mb into config.json, no deployment, no launch (dedicated entry point for GUI settings)
                case "--cache-max-set" when i + 1 < args.Length: cmd = "cache-max-set"; cacheMaxMb = args[++i]; break;
                case "--map-out" when i + 1 < args.Length: mapOut = args[++i]; break;
                    case "--make-bside": cmd = "make-bside"; break;
                    case "--slot" when i + 1 < args.Length: bsideSlot = chapSlot = int.Parse(args[++i]); break;
                    case "--all-slots": bsideAllSlots = true; break;
                    case "--dumpall" when i + 1 < args.Length: cmd = "dumpall"; importPath = args[++i]; break;
                    case "--no-save-rename": DisableSaveRename = true; break;
                    case "--link-saves" when i + 1 < args.Length: cmd = "link-saves"; saveTarget = args[++i]; break;
                    case "--repair-saves": cmd = "repair-saves"; break;   // ★ Only heals "dangling save junction" (no deployment, no game launch)
                    case "--room" when i + 1 < args.Length: cmd = "room"; roomQuery = args[++i]; break;
                    case "--pack" when i + 1 < args.Length: cmd = "pack"; packName = args[++i]; break;
                    case "--import-kristal" when i + 1 < args.Length: cmd = "import-kristal"; importPath = args[++i]; break;
                case "--convert-kristal" when i + 1 < args.Length: cmd = "convert-kristal"; importPath = args[++i]; break;
                case "--validate-kristal" when i + 1 < args.Length: cmd = "validate-kristal"; importPath = args[++i]; break;
                    case "--no-timeline": timeline = false; break;
                    case "--chapter" when i + 1 < args.Length: chapter = args[++i]; chapterExplicit = true; break;
                    case "--no-root": noRoot = true; break;
                    // ---- New-chapter scaffolding (--new-chapter) ----
                    case "--new-chapter" when i + 1 < args.Length: cmd = "new-chapter"; modName = args[++i]; break;
                    case "--mode" when i + 1 < args.Length: chapMode = args[++i]; break;
                    case "--fork" when i + 1 < args.Length: cmd = "new-chapter"; chapFork = args[++i]; break;
                    case "--template" when i + 1 < args.Length: chapTemplate = args[++i]; break;
                    // C4 P1-1: --help has three layers — rich text (default) / --help all|advanced|dev (full list by category) / --help <switch>; --help --audit does a catalog audit
                    case "--help" or "-h": return CliHelp.Dispatch(args, PrintHelp);
                    case "--ignore-unknown": ignoreUnknown = true; break;
                    default:
                        // ★ The switch used to have no default: a mistyped switch was **silently ignored** (something like --chapterr ⇒ deployed the default chapter, A3 F02).
                        // Here they are only collected and reported uniformly after the loop (≤5 lines + spelling suggestions), exit code 2.
                        if (args[i].StartsWith("--", StringComparison.Ordinal))
                        {
                            // Missing-value cases were already recorded by the pre-scan above; this part only handles "unknown switches".
                            if (!(CliCatalog.IsKnown(args[i]) && CliCatalog.RequiresValueOf(args[i])))
                            {
                                var sug = CliCatalog.Suggest(args[i]);
                                parseErrors.Add(sug.Count > 0
                                    ? L("[未知开关] {0}（是否想用 {1}？）", args[i], string.Join(" / ", sug))
                                    : L("[未知开关] {0}", args[i]));
                            }
                        }
                        else
                        {
                            parseErrors.Add(L("[多余参数] {0}（不是任何开关的取值）", args[i]));
                        }
                        break;
                }
            }

            if (!ignoreUnknown && parseErrors.Count > 0)
            {
                Console.WriteLine(L("[错误] 命令行参数有问题（共 {0} 处）:", parseErrors.Count));
                foreach (var pe in parseErrors.Take(5)) Console.WriteLine("  " + pe);
                if (parseErrors.Count > 5) Console.WriteLine(L("  …还有 {0} 处", parseErrors.Count - 5));
                Console.WriteLine(L("       用 --help 查看全部开关；确需忽略未知开关可加 --ignore-unknown。"));
                return 2;
            }

            // P0-2: --chapter value validity (missing values are already covered by the P0-4 pre-scan): an invalid value exits 2 instead of silently falling into the wrong path.
            // Accept the numeric shorthand first: --chapter 2 / ch2 / chapter_2 → chapter2 (users and scripts both write it this way,
            // it used to be judged "invalid chapter: 2" and the whole command was rejected).
            if (chapterExplicit && !IsChapterTarget(chapter))
            {
                var shorthand = NormalizeChapterShorthand(chapter);
                if (shorthand != null) chapter = shorthand;
            }
            if (chapterExplicit && !IsChapterTarget(chapter))
            {
                Console.WriteLine(L("[错误] 无效章节: {0}（可用 root / chapter1 .. chapter5 / all）", chapter));
                return 2;
            }

            // Task117-A (P2-R8): --project-check is a read-only JSON command. It must not print the human-readable
            // "game root" line and must not look at the game installation at all, so it runs before EffectiveGameRoot.
            if (cmd == "project-check")
                return ProjectCheckCli.Run(importPath ?? string.Empty);

            // P3-R6 (workspace CLI, D): these commands are read-only JSON commands too. They must not
            // print the human-readable "game root" line and must not look at the game installation, so they
            // run before EffectiveGameRoot as well.
            if (cmd is "workspace-open" or "workspace-validate" or "workspace-config"
                or "workspace-resources" or "workspace-dependencies" or "workspace-conflicts")
                return WorkspaceCli.Run(cmd, importPath ?? string.Empty, workspaceFilter);

            var gameRoot = EffectiveGameRoot(args);
            // builder-cli-011: when an explicit --game pointed at a nonexistent directory, read-only commands used to silently exit 0 (empty data / everything missing).
            if (!string.IsNullOrWhiteSpace(gameRootArg) && !Directory.Exists(gameRootArg))
            {
                Console.WriteLine(L("[错误] --game 指定的游戏目录不存在: {0}", gameRootArg));
                Console.WriteLine(L("       请确认路径（应包含 DELTARUNE.exe 或 data.win）。"));
                return 2;
            }
            // builder-cli-012: --json only takes effect on some commands; the rest silently ignored it before, now they say so explicitly (stderr, keeps stdout clean).
            if (jsonOut && !JsonCapable(cmd))
                Console.Error.WriteLine(L("[提示] --json 对 {0} 不生效，已忽略；用 --help 查看支持 --json 的命令。", cmd ?? L("（无主命令）")));
            // Pure JSON commands: stdout must not mix in human-readable lines such as "game root" (the GUI / external scripts call JsonDocument.Parse directly).
            if (!(jsonOut && PureJson(cmd)))
                Console.WriteLine(L("游戏根: {0}", gameRoot));

            return cmd switch
            {
                "deploy" => DeployTarget(gameRoot, chapter, chapterExplicit, noRoot),
                "info" => Info(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "version" => ShowVersion(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "find" => FindRefs(gameRoot, ReadChapter(chapter, chapterExplicit), findPattern!),
                "listobjs" => ListObjects(gameRoot, ReadChapter(chapter, chapterExplicit), objFilter!),
                "listrooms" => ListRooms(gameRoot, ReadChapter(chapter, chapterExplicit), "*"),
                "gameinfo" => GameInfo(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "make-bside" => BSide.MakeBSide(gameRoot, ChapterNum(chapterExplicit ? chapter : "chapter2"), bsideSlot, bsideFromSlot, bsideFlag915, bsideAllSlots),
                "bside-list" => BSide.ListSlots(gameRoot, ChapterNum(chapterExplicit ? chapter : "chapter2")),
                "dumpall" => DumpAll(gameRoot, ReadChapter(chapter, chapterExplicit), importPath!),
                "link-saves" => LinkSaves(gameRoot, saveTarget!),
                "repair-saves" => RepairSaveLinksCli(gameRoot),
                "room" => ListRooms(gameRoot, ReadChapter(chapter, chapterExplicit), roomQuery!),
                "pack" => Pack(gameRoot, packName!, author, chapter, packsOut),
                "import-kristal" => KristalImport.Import(gameRoot, importPath!, modName, author, timeline),
                "import-kristal-map" => ImportKristalMap(gameRoot, importPath!, mapId, mapOut),
                "lint" => Lint.RunCli(Paths.NeutraledRoot(gameRoot)),
                "extract" => ExtractCli(importPath!, mapOut),
                "audit-inputscan" => InputScanAudit.Run(importPath!),
                "deploy-all" => RunParallelDeploy(gameRoot),
                "add-external" => AddExternalChapter(gameRoot, importPath!, extName, extArgs),
                "import-all" => RunParallelImport(gameRoot, importPath!),
                // When the positional argument is omitted, analyze the data.win of the current chapter by default (consistent with --info/--doctor)
                "font-probe" => FontProbe.Run(string.IsNullOrEmpty(importPath) ? Paths.ChapterDataWin(gameRoot, ReadChapter(chapter, chapterExplicit)) : importPath, string.IsNullOrEmpty(mapOut) ? Path.Combine(Paths.NeutraledRoot(gameRoot), ".tmp", "fontprobe") : mapOut),
                "make-cjk-font" => MakeCjkFontCli(gameRoot, importPath),
                "font-native" => FontNative.RunCli(gameRoot, ReadChapter(chapter, chapterExplicit), importPath, mapOut, FontSource),
                "doctor" => DoctorCli(gameRoot),
                "smoke" => SmokeCli(gameRoot),
                    "selftest" => SelfTest.Run(gameRoot, ReadChapter(chapter, chapterExplicit), selfTestNoLaunch),
                    "probe-timeline-runtime" => TimelineRuntime.RunProbe(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "api-doc" => ApiDoc.Generate(gameRoot),
                "new-mod" => Scaffold.Create(gameRoot, modName, author, ReadChapter(chapter, chapterExplicit)),
                // The default value of --chapter in the arguments is root (P0-2); new-chapter's base defaults to chapter1 (only an explicit --chapter changes it)
                "new-chapter" => ChapterScaffold.Create(gameRoot, modName, author,
                    chapMode ?? (chapFork != null ? "fork" : "independent"),
                    chapterExplicit ? chapter : "chapter1",
                    chapSlot, chapFork, chapTemplate, ForceDeploy),
                "cache-dedup" => CacheDedupCli(gameRoot),
                "save-list" => SaveGuardListCli(gameRoot),
                "restore-save" => SaveGuard.Restore(gameRoot, string.IsNullOrEmpty(saveName) ? null : saveName),
                "install" => Installer.Install(string.IsNullOrEmpty(gameRootArg) ? null : gameRootArg, string.IsNullOrEmpty(srcArg) ? null : srcArg),
                "convert-kristal" => KristalConvertCli(gameRoot, importPath!),
                "validate-kristal" => KristalValidateCli(gameRoot, importPath!),
                "mod-install" => ModInstall.Install(gameRoot, importPath, modForce),
                "import-mod" => ModdingImport.Import(gameRoot, importPath!, modName, author, dryRun, modForce, chapterExplicit ? chapter : null),
                "extract-diff" => DiffLayer.Extract(gameRoot, importPath!, chapterExplicit ? chapter : null, modName, author, baseArg, dryRun, diffOverride, diffVerbose, modForce),
                "layer-from-base" => LayerFromBase.Extract(gameRoot, importPath!, chapterExplicit ? chapter : null, modName, author, baseArg, dryRun, 20000, diffVerbose),
                "project-check" => ProjectCheckCli.Run(importPath ?? string.Empty),
                // Unreachable in practice (the read-only workspace commands return before EffectiveGameRoot),
                // kept for symmetry with --project-check so the switch stays complete.
                "workspace-open" or "workspace-validate" or "workspace-config"
                    or "workspace-resources" or "workspace-dependencies" or "workspace-conflicts" =>
                    WorkspaceCli.Run(cmd, importPath ?? string.Empty, workspaceFilter),
                "probe-code" => CodeProbe.Dump(importPath!, probeCode!, 30),
                "probe-selftest" => CodeProbe.SelfTest(),
                "merge-selftest" => MergeSelfTest.Run(),
                "probe-object" => ObjectProbe.Dump(importPath!, probeCode!),
                "gml-check" => GmlCheck.Run(importPath!, probeCode!, probeMode),
                "asset-guard" => AssetNameGuard.Cli(importPath!, probeCode!),
                "verify-refcopy" => RefCopyVerify.Verify(importPath!, probeCode!, 60, null),
                "export-packs" => ExportPacks(gameRoot, importPath!, chapter, chapterExplicit, modName, author, packsOut, baseArg),
                "export-shaders" => ExportShaders(importPath!, probeCode!, baseArg),
                "kristal-merge" => KristalMerge.Import(gameRoot, importPath!, withDirs, modName, author),
                "conflicts" => ConflictsCli(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "watch-external" => WatchExternal(gameRoot),
                "ensure-watcher" => WatchAutostart.EnsureRunningCli(gameRoot),
                "watch-autostart" => WatchAutostart.Cli(gameRoot, watchMode),
                // UX-24 aliases (--send-keys/--send-text map to focus-test) no longer let an empty-path exception bubble up to the top-level catch and print a stack when exe is missing
                "focus-test" => string.IsNullOrEmpty(importPath)
                    ? FocusTestUsage()
                    : WinFocus.FocusTest(importPath!, sendF2 || sendText != null || sendKeys != null, keepProc, sendText, sendKeys),
                "kristal-console" => KristalConsoleCli(gameRoot, importPath),
                "kristal-ensure" => KristalEnsureCli(gameRoot, importPath),
                "kristal-console-restore" => FuseZip.Restore(importPath ?? ExternalExeDefault(gameRoot) ?? ""),
                "mod-list" => ModInstallListCli(gameRoot, jsonOut),
                "uninstall" => Installer.Uninstall(string.IsNullOrEmpty(gameRootArg) ? null : gameRootArg),
                "cache-list" => CacheList(gameRoot),
                "cache-check" => CacheCheck(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "make-icon" => IconMaker.Run(mapOut ?? Path.Combine(Paths.NeutraledRoot(gameRoot), "tools", "icon.ico")),
                "cache-clear" => CacheClear(gameRoot),
                "cache-applied" => CacheApplied(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "launch" => LaunchWithCache(gameRoot, chapter, cacheMaxMb),
                "cache-max-set" => CacheMaxSetCli(gameRoot, cacheMaxMb),
                "verify" => Verify(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "update-check" => GameUpdate.CheckCli(gameRoot),
                "adopt-current" => GameUpdate.AdoptCurrent(gameRoot, Yes, ForceDeploy),
                    "content-check" => ContentCheck.Run(gameRoot, chapterExplicit ? chapter : "all", string.IsNullOrEmpty(packsOut) ? null : packsOut),
                "dump" => Dump(gameRoot, ReadChapter(chapter, chapterExplicit), dumpTarget!),
                "list" => ListCodes(gameRoot, ReadChapter(chapter, chapterExplicit), listFilter!),
                "import-delta" => DeltaImport.Import(gameRoot, importPath!, ImportChapter(chapter, chapterExplicit),
                    modName ?? Path.GetFileNameWithoutExtension(importPath!), author ?? "unknown"),
                "search" => GbSearch.Run(gameRoot, new SearchOptions
                {
                    Query = searchQuery!,
                    PerPage = perPage ?? 15,
                    UseBlocklist = !noBlocklist,
                    Json = jsonOut,
                    DryRun = dryRun,
                }),
                "route-probe" => PackageRouter.Cli(routeProbe, asKind, jsonOut),
                "install-id" => InstallFlow.Run(gameRoot, new InstallOptions
                {
                    FromUrl = false,
                    Value = fetchId!,
                    Type = gbModel,
                    FileIndex = fileIndex,
                    AsDelta = asDelta,
                    As = asKind,
                    DryRun = dryRun,
                    Json = jsonOut,
                    Chapter = ImportChapter(chapter, chapterExplicit),
                    ChapterExplicit = chapterExplicit,
                    Force = modForce,
                    ModName = modName,
                    Author = author,
                }),
                "install-url" => InstallFlow.Run(gameRoot, new InstallOptions
                {
                    FromUrl = true,
                    Value = installUrl!,
                    Type = gbModel,
                    AsDelta = asDelta,
                    As = asKind,
                    DryRun = dryRun,
                    Json = jsonOut,
                    Chapter = ImportChapter(chapter, chapterExplicit),
                    ChapterExplicit = chapterExplicit,
                    Force = modForce,
                    ModName = modName,
                    Author = author,
                }),
                "restore" => RestoreTarget(gameRoot, chapter, dryRun, jsonOut),
                "restore-session" => DeploySession.Cli(gameRoot, dryRun, jsonOut),
                "verify-backup" => Baseline.VerifyCli(gameRoot, chapterExplicit ? chapter : "all", jsonOut),
                "repair-backup" => Baseline.RepairCli(gameRoot, chapterExplicit ? chapter : "all", backupFrom, Yes),
                // C4 P1-4: consolidated backup-semantics entry point (--verify-backup / --repair-backup / --restore-chapter are still aliases)
                "backup-status" => BackupStatus.Cli(gameRoot, jsonOut),
                "baseline" => BaselineSub(gameRoot, baselineSub, chapter, chapterExplicit, backupFrom, dryRun, jsonOut),
                "deploy-state" => DeployState.Cli(gameRoot, chapterExplicit ? chapter : "all", jsonOut),
            "frontend-matrix" => FrontendMatrix.Cli(gameRoot, jsonOut),
                // C4 P1-8 / P1-5: single source of truth for configuration and language
                "config-keys" => ConfigSchema.CliKeys(gameRoot, jsonOut),
                "config-get" => ConfigSchema.CliGet(gameRoot, configArg, jsonOut),
                "config-set" => ConfigSchema.CliSet(gameRoot, configArg, jsonOut),
                "config-migrate" => ConfigSchema.CliMigrate(gameRoot, dryRun, jsonOut),
                "lang-resolve" => ConfigSchema.CliLangResolve(gameRoot, cliLang, jsonOut),
                "lang-migrate" => ConfigSchema.CliLangMigrate(gameRoot, dryRun, jsonOut),
                "gen-docs" => CliHelp.GenDocs(gameRoot, packsOut, genDocsCheck),
                "sprite" => SpriteInfo(gameRoot, ReadChapter(chapter, chapterExplicit), spriteQuery!),
                "listsprites" => ListSprites(gameRoot, ReadChapter(chapter, chapterExplicit), spriteQuery!),
                // C4 P1-3: the old names are aliases — marked [deprecated] but routed to the same implementation (--fetch-mod keeps the "pick the largest file" behavior)
                "fetch" => InstallFlow.Run(gameRoot, new InstallOptions
                {
                    FromUrl = false,
                    Value = fetchId!,
                    Type = gbModel,
                    FileIndex = fileIndex,
                    AsDelta = asDelta,
                    As = asKind,
                    DryRun = dryRun,
                    Json = jsonOut,
                    Chapter = ImportChapter(chapter, chapterExplicit),
                    ChapterExplicit = chapterExplicit,
                    Force = modForce,
                    ModName = modName,
                    Author = author,
                    Alias = "--fetch",
                }),
                "fetch-mod" => InstallFlow.Run(gameRoot, new InstallOptions
                {
                    FromUrl = false,
                    Value = fetchId!,
                    FileIndex = fileIndex,
                    AsDelta = asDelta,
                    As = asKind,
                    DryRun = dryRun,
                    Json = jsonOut,
                    Type = gbModel,
                    Chapter = chapterExplicit ? chapter : null,
                    ChapterExplicit = chapterExplicit,
                    Force = modForce,
                    ModName = modName,
                    Author = author,
                    Alias = "--fetch-mod",
                    PickLargest = true,
                }),
                _ => Unknown(args)
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine(L("[错误] ") + ex.Message);
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    // ---- C4 P0-2: rationalizing the default targets (2026-10-31)--------------------------------
    // Old behavior: the global --chapter defaulted to chapter4 — a bare --deploy quietly deployed chapter 4, and read-only commands also defaulted to chapter 4.
    // Now there are three categories, and write/read-only command targets are printed on the first line as "target: …":
    //   write commands (deploy/restore) without --chapter → root; explicit --chapter chapterN → root + chapterN
    //     (aligned with --launch's "root first, then chapter"; --no-root deploys only that chapter);
    //   read-only commands (info/verify/dump/list/...) without --chapter → chapter1;
    //   import/base commands (import-delta/fetch/pack/...) keep chapter4 as an **explicit compatibility default** (no longer a global default).
    private const string ImportBaseChapter = "chapter4";

    /// <summary>Target chapter for read-only commands: chapter1 when --chapter is not given explicitly (P0-2).</summary>
    private static string ReadChapter(string chapter, bool explicitChapter) => explicitChapter ? chapter : "chapter1";

    /// <summary>Compatibility default chapter for import/base commands: still chapter4 when not given explicitly (same as the old behavior, but no longer a global default).</summary>
    private static string ImportChapter(string chapter, bool explicitChapter) => explicitChapter ? chapter : ImportBaseChapter;

    /// <summary>Target resolution for --deploy (P0-2): defaults to root; an explicit single chapter = root + that chapter; --no-root deploys only that chapter.</summary>
    /// <summary>Valid targets: root / all / chapter1..chapterN (used by P0-2 validation).</summary>
    /// <summary>Normalizes the numeric shorthand of --chapter: `2` / `ch2` / `chapter_2` / `chapter-2` → `chapter2`.
    /// Returns null when unrecognized (the caller treats it as an invalid value). It only normalizes the shape; validity is still decided by IsChapterTarget.</summary>
    private static string? NormalizeChapterShorthand(string chapter)
    {
        if (string.IsNullOrWhiteSpace(chapter)) return null;
        var s = chapter.Trim();
        if (s.StartsWith("ch", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
        if (s.StartsWith("apter", StringComparison.OrdinalIgnoreCase)) s = s.Substring(5);
        s = s.TrimStart('_', '-', ' ', '\t');
        if (s.Length == 0 || s.Length > 2) return null;
        foreach (var c in s) if (!char.IsDigit(c)) return null;
        return int.TryParse(s, out var n) && n >= 1 && n <= 9 ? "chapter" + n : null;
    }

    private static bool IsChapterTarget(string chapter)
    {
        // UX-02 / builder-cli-006: any number in chapter1..chapter9 used to be accepted ⇒ --deploy --chapter chapter9
        // would first fully deploy root and then fail with "cannot find chapter9_windows\data.win" exit 1 (half-written to disk).
        // Valid targets narrowed to "root / all / official chapters that really exist on disk (AllChapters)".
        if (chapter.Equals("root", StringComparison.OrdinalIgnoreCase)) return true;
        if (chapter.Equals("all", StringComparison.OrdinalIgnoreCase)) return true;
        return AllChapters.Contains(chapter, StringComparer.OrdinalIgnoreCase);
    }

    private static int DeployTarget(string gameRoot, string chapter, bool explicitChapter, bool noRoot)
    {
        if (!explicitChapter)
        {
            Console.WriteLine(L("目标: root（未指定 --chapter；写命令默认只部署 root，显式 --chapter chapterN 会连带 root）"));
            return DeployAll(gameRoot, "root");
        }
        if (chapter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(L("目标: all（全部章节）"));
            return DeployAll(gameRoot, "all");
        }
        if (chapter.Equals("root", StringComparison.OrdinalIgnoreCase) || noRoot)
        {
            Console.WriteLine(L("目标: {0}", chapter));
            return DeployAll(gameRoot, chapter);
        }
        Console.WriteLine(L("目标: root + {0}（--no-root 可只部署 {0}）", chapter));
        var rc = DeployAll(gameRoot, "root");
        if (rc != 0) return rc;
        return DeployAll(gameRoot, chapter);
    }

    /// <summary>builder-cli-012: main commands that support --json (they emit a machine-readable section). Commands not listed here say so explicitly when --json is passed.</summary>
    private static bool JsonCapable(string? cmd) => cmd is
        "mod-list" or "search" or "route-probe" or "install-id" or "install-url" or "fetch" or "fetch-mod"
        or "deploy-state" or "verify-backup" or "backup-status" or "baseline" or "frontend-matrix"
        or "config-keys" or "config-get" or "config-set" or "config-migrate" or "lang-resolve" or "lang-migrate"
        or "restore" or "restore-session";

    /// <summary>Commands whose stdout must be pure JSON (no human-readable lines such as "game root").</summary>
    private static bool PureJson(string? cmd) => cmd is
        "mod-list" or "search" or "route-probe" or "install-id" or "install-url" or "fetch" or "fetch-mod" or "restore" or "restore-session";

    /// <summary>Usage hint when --focus-test has no exe (--send-keys/--send-text are its options, and the exe must be given along with them).</summary>
    private static int FocusTestUsage()
    {
        Console.WriteLine(L("[错误] --focus-test 需要 exe 路径（--send-keys / --send-text / --send-f2 / --keep 是它的选项）"));
        Console.WriteLine(L("       用法: ntl-gui.exe --focus-test <exe> [--send-f2] [--send-keys 按键] [--send-text 文本] [--keep]"));
        return 2;
    }

    private static int Unknown(string[] args)
    {
        // Plan (C4 P0-4): unknown/missing commands no longer print 125 lines of help, at most 5 lines + a hint for the most common commands.
        if (args.Length == 0) { PrintHelp(); return 0; }   // Bare run = show help, exit code 0
        Console.WriteLine(L("[错误] 未指定命令或命令不完整。"));
        Console.WriteLine(L("       最常用: --deploy / --deploy-all / --launch / --verify / --doctor / --verify-backup / --deploy-state"));
        Console.WriteLine(L("       用 --help 查看全部命令；或用 --help all 查看全部开关。"));
        return 2;
    }

    private static List<string> HelpLines()
    {
        var lines = new List<string>();
        lines.Add("Neutraled builder");
        lines.Add(L("  --lang zh|en                    设置输出语言（默认跟随 config.json 的 lang，缺省 zh；也可用环境变量 NTL_LANG）"));
        lines.Add(L("  --deploy                         部署 root（写命令默认 root；显式 --chapter chapterN 会连带 root）"));
        lines.Add(L("  --deploy --chapter chapter1     部署 root + 第 1 章（加 --no-root 只部署该章）"));
        lines.Add(L("  --deploy --chapter all           串行部署 root + chapter1..5（兼容写法；推荐 --deploy-all 并行）"));
        lines.Add(L("  --info   --chapter chapter1     显示 data.win 概要（只读命令默认 chapter1）"));
        lines.Add(L("  --verify --chapter chapter1     校验注入结果（只读命令默认 chapter1）"));
        lines.Add(L("  --launch [章节]                 部署（命中缓存则硬链接秒开）并交给 Steam 启动；裸 --launch = root"));
        lines.Add(L("  --launch --no-start             同上但不拉起 Steam（只部署；Studio/自动化用这个）"));
        lines.Add(L("  --cache-max-set <MB>            只把缓存上限写进 config.json（不部署、不启动；GUI 设置项用）"));
        lines.Add(L("  --launch all                     先全量部署 root + chapter1..5，再走 Steam 启动（等价 --deploy-all 后启动）"));
        lines.Add("");
        lines.Add(L("  游戏更新后（检测**只提示**，绝不自动改本体；详见 docs/UPDATE.md）:"));
        lines.Add(L("  --update-check                  只读检测：游戏是否更新 / 有没有新章节（0=没变 2=要处理 3=检测失败）"));
        lines.Add(L("  --adopt-current [--yes]         把当前原版采纳为新基线（旧备份移进 Neutraled/backup/history/，不删）"));
        lines.Add(L("  --deploy-all --yes              检测到更新时先采纳再部署（不加 --yes 会停下并打印处置步骤）"));
        lines.Add(L("  --base-mod none                 不用整包 mod 的 data.win（游戏更新了而该 mod 还没更新时用）"));
        lines.Add(L("  --accept-base-drift             明知整包基底与游戏版本不匹配仍继续（确认过差异才用）"));
        lines.Add(L("  --no-update-check               跳过更新检测（并行 worker 内部用）"));
        lines.Add("");
        lines.Add(L("  从零做自己的章节（GML 模板 + 脚手架，详见 docs/CHAPTER_DEV.md）:"));
        lines.Add(L("  --new-chapter <名字>            生成一个**能进、能走、能看**的自定义章节（默认独立章节）"));
        lines.Add(L("      --author <作者>             作者名（默认 Player）→ mods/<名字>/<作者>/"));
        lines.Add("      --mode independent|overlay|fork");
        lines.Add(L("                                  independent=自带 data.win 的独立章节（默认）"));
        lines.Add(L("                                  overlay    =只叠加到官方某章，不产生新章节条目"));
        lines.Add(L("                                  fork       =复制一个已安装 mod 章节当基底（配合 --fork）"));
        lines.Add(L("      --chapter <chapterN>        基底官方章节（默认 chapter1）"));
        lines.Add(L("      --slot <N>                  章节排序号（默认自动排在最后，最小 6）"));
        lines.Add(L("      --fork <mod>[:作者[:chapterN]]  被 fork 的源章节（--new-chapter help 可列清单）"));
        lines.Add(L("      --template room|empty       模板：room=带一个可走房间（默认）/ empty=空骨架"));
        lines.Add(L("  例: ntl-gui.exe --new-chapter \"我的章节\" --deploy --chapter root --force"));
        lines.Add("");
        lines.Add(L("  安装 Neutraled 到游戏目录（管理器首启向导也用这条）:"));
        lines.Add(L("  --install [--game <目录>] [--src <内容目录>]   把 Neutraled 装进游戏目录（默认自动检测；会建原版备份与快捷方式）"));
        lines.Add(L("      --no-shell                  不写桌面/开始菜单快捷方式、不改开机守候脚本（沙箱/CI/回归测试用）"));
        lines.Add("");
        lines.Add(L("  导入 mod（全部自动识别包形态）:"));
        lines.Add(L("  --import-mod <包|目录>          传统 mod 自动转 ntl 格式（modding.xml / meta.toml / xdelta / zip / 原生 mod）"));
        lines.Add(L("      --dry-run                   只分析不写盘（配合 --import-mod 做预检）"));
        lines.Add(L("      --name <名> --author <作者>  覆盖包内元数据"));
        lines.Add(L("      --mod-force                 校验和不符时仍强制尝试"));
        lines.Add(L("  --mod-install <包>              安装原生 Neutraled/Kristal mod 包"));
        lines.Add(L("  --mod-list [--json]             列出已安装 mod（--json：GUI/脚本读的稳定结构，与部署扫描同源）"));
        lines.Add(L("  --import-delta <xdelta>         单项 xdelta / 修改版 data.win 转换"));
        lines.Add(L("  --install-id <gamebananaId> [--file N] [--as-delta] [--dry-run] [--json]   统一下载 + 导入（自动探测包型）"));
        lines.Add(L("      --gb-type Mod|Wip           GameBanana 条目类型（与 --install-id / --gb-files 合用，默认 Mod）"));
        lines.Add(L("  --install-url <url> [--dry-run] [--json]   从直链下载并自动导入"));
        lines.Add(L("  --route-probe <路径|目录> [--as 包型] [--json]   只读探测包型与建议导入器"));
        lines.Add(L("      --as xdelta|datawin|ntlmod|kristal|gm3p|external   强制包型（探测失败或误判时用）"));
        lines.Add(L("  --fetch <id> / --gb-install <id>   旧名（已弃用）：改用 --install-id"));
        lines.Add(L("      --model Mod|Wip             指定 GameBanana 条目类型（默认 Mod）"));
        lines.Add(L("  --extract-diff <data.win|目录>  把整包 mod 提取成**可叠加的差异层**（让多个整包 mod 共存）"));
        lines.Add(L("      --chapter <ch>              指定章节（不给则从路径推断）"));
        lines.Add(L("      --diff-override             层与层改同一对象时，声明 later-wins"));
        lines.Add(L("  --layer-from-base <data.win>    **源码级**差异层：反编译真实改动对象 → GML patch（不再受索引移植限制）"));
        lines.Add(L("  --export-packs <data.win>       导出资源包（精灵/声音/字体）→ 可叠加到任意基底"));
        lines.Add(L("  --font-native [data.win] [目录] 部署期把本机字形（8bitoperator JVE + 汉化汉字）覆盖进 OFL 字体包"));
        lines.Add(L("      --font-source game|base-mod 只用某一种本机字形来源（默认按 fonts/ntl_native_sources.json）"));
        lines.Add(L("      --out <目录>                指定输出目录（默认写进对应 mod 目录）"));
        lines.Add(L("  --kristal-merge <项目> --with <插件>...   Kristal 宿主合并导入（插件型 mod 缺宿主）"));
        lines.Add(L("  --conflicts                     只查 mod 冲突不部署（0=无冲突 / 2=有冲突，CI 友好）"));
        lines.Add(L("  --probe-code <data.win> <对象名>   指令级取证（字段真实类型 + 解析目标）"));
        lines.Add(L("  --verify-refcopy <源> <目标>      用反编译器当预言机，验证跨资源池复制是否保真"));
        lines.Add(L("  --merge-selftest                三方合并（patch × 基底）行级合并自检（17 组用例）"));
        lines.Add(L("  --probe-object <data.win> <对象|*>  对象取证：头部字段 + 事件表（事件名/子类型/代码/指令数），* = 列全部对象"));
        lines.Add(L("  --gml-check <data.win> <层目录> [模式]  编译自检：层里每个 .gml 按部署的同一套规则编译，逐个报失败文件与行"));
        lines.Add(L("  --asset-guard <data.win> <层目录[;目录…]>  资源名守卫：层代码引用了产物里不存在的资源名就告警（只告警不中止）"));
lines.Add(L("  --export-shaders <data.win> <mod 章节目录> [--base <基线>]  导出色差着色器资源包 → shaders/*.json（层缺着色器时用）"));
        lines.Add(L("      模式 = check(默认) / asset(额外建脚本资源) / dup(无条件新建代码条目) / global(新全局脚本用 gml_GlobalScript_ 前缀) / deploy(=asset+dup)，可用逗号组合"));
        lines.Add("");
        lines.Add(L("  质量与自检:"));
        lines.Add(L("  --lint / --doctor / --smoke     静态检查 / 自检 / API 冒烟"));
        lines.Add(L("  --api-doc                       生成 API 文档"));
        lines.Add(L("  --selftest [--no-launch]        端到端自测"));
        lines.Add(L("  --probe-timeline-runtime        只读预检：时间线产物的运行时文件章节（按 data.win 血统解析）+ 语言档覆盖守卫，不写盘"));
        lines.Add(L("  --repair-saves                  只修「存档联接悬空」（补建空目录；不部署、不启动游戏）"));
        lines.Add(L("  --verify-backup [--chapter all|chapterN]   只读校验原版备份（规范<游戏根>\\backup / 镜像 Neutraled\\backup / 基线账本三方）"));
        lines.Add(L("                                  退出码 0=健康 3=有问题；未登记基线只提示不算失败"));
        lines.Add(L("  --repair-backup [--chapter …] --from mirror|live|file:<原版 data.win> [--yes]   按可信来源修复原版备份（不加 --yes 只预演；无需修复时 exit 0）"));
        lines.Add(L("                                  不加 --yes 只预演；部署前也会自动校验，不通过则中止（不写任何产物）"));
        lines.Add(L("  --deploy-state [--chapter all|root|chapterN] [--json]  只读查询 live 是原版还是已部署（按内容哈希判定，退出码 0）"));
        lines.Add(L("  --frontend-matrix [--json]      四前端（CLI/GUI/Studio/Web）能力矩阵（Web 的 /api/capabilities 同源）"));
        lines.Add(L("                                  state = baseline / deployed / missing / unknown；GUI 的部署状态标签也用它"));
        lines.Add(L("  --restore-chapter all|root|chapterN [--dry-run]   把 live 还原成原版（单章或 all 全部；备份校验不通过则拒绝，退出码 3；--dry-run 只预演）"));
        lines.Add(L("  --restore-session [--dry-run] [--json]   按上次 --launch 的部署会话还原（默认不自动还原）"));
        lines.Add(L("  --baseline verify|repair|restore|status [--json]   备份收敛入口（分别等价 --verify-backup / --repair-backup / --restore-chapter / --backup-status）"));
        lines.Add(L("  --backup-status [--json]        只读：四层备份现状（baseline/snapshot/restorepoint/save）+ 可重建缓存 + legacy .backup_files"));
        lines.Add(L("                                  会话文件 Neutraled\\deploy-session.json；游戏运行中拒绝写盘"));
        lines.Add("");
        lines.Add(L("  存档 / B 面:"));
        lines.Add(L("  --bside-list [--chapter N]      只读：列出该章每个存档槽的 B 面状态（flag[915]/[916]、阶段、房间）"));
        lines.Add(L("  --make-bside --chapter N [--slot S|--all-slots] [--from-slot T] [--phase P|--flag915 N]"));
        lines.Add(L("                                  把真实存档改写成 B 面状态：写 flag[915]（进度）+ flag[916]=0，"));
        lines.Add(L("                                  ch2 还会补 flag[531]=6（B 面开启那场遭遇的完成标记）"));
        lines.Add(L("                                  默认进度：ch2 = 1（从当前位置开始走 B 面），其它章 = 20（ch2 B 面已通）"));
        lines.Add(L("                                  --from-slot T 从槽 T 复制一份再改；位置/队伍/plot 都不动（写回后读校验）"));
        lines.Add("");
        lines.Add(L("  外部章节（Kristal / 冰封帷幕这类成品）:"));
        lines.Add(L("  --add-external <exe> [名字]     注册成外部章节（章节选择器里可选）"));
        lines.Add(L("  --ensure-watcher                守候进程没在跑就立刻起一个（静默）；已在跑则什么都不做"));
        lines.Add(L("  --watch-autostart [on|off|status]  守候进程自启（登录 / 解锁 / 每 1 分钟兜底，免管理员）"));
        lines.Add(L("  --watch-external                守候进程（静默，无窗口）：看到启动请求就拉起外部引擎，"));
        lines.Add(L("                                  并负责隐藏/恢复 DELTARUNE 窗口 + 把焦点交给外部引擎"));
        lines.Add(L("  --kristal-console [exe]         给**没有源码的融合版 Kristal exe** 注入 Neutraled 控制台"));
        lines.Add(L("                                  （往内嵌 zip 追加 src/ntlconsole.lua + 在 main.lua 挂启动钩子；"));
        lines.Add(L("                                    原版自动备份成 <exe>.orig，可反复注入）"));
        lines.Add(L("  --kristal-console-restore [exe] 从 .orig 还原（撤销注入）"));
        lines.Add(L("  --focus-test <exe> [--send-f2] [--keep]   焦点抢占自检（后台进程能否抢到前台 + F2 是否打开控制台）"));

        lines.Add("");
        lines.Add(L("  配置档 / 快照 / 恢复点（mod 集合与版本管理）:"));
        lines.Add(L("  --profile-list [--json]         列出配置档（* = 当前活动档；--json：GUI 只读入口读它）"));
        lines.Add(L("  --profile-new <id> [--name 名] [--from 档] [--desc 说明]    新建配置档"));
        lines.Add(L("  --profile-use <id>              应用配置档（改各 mod 的启用态 + config.json 设置）"));
        lines.Add(L("  --profile-show [id]             查看配置档内容"));
        lines.Add(L("  --profile-copy <源> <目标>      复制配置档"));
        lines.Add(L("  --profile-rename <旧> <新>      重命名配置档"));
        lines.Add(L("  --profile-delete <id> [--force] 删除配置档（活动档需 --force）"));
        lines.Add(L("  --profile-export <id> [--out 文件] / --profile-import <文件> [--force]   导出与导入"));
        lines.Add(L("  --snapshot-list [modId]         列出 mod 的版本快照"));
        lines.Add(L("  --snapshot-create <modId> [--version 版本] [--note 备注]   给当前内容打快照"));
        lines.Add(L("  --snapshot-use <modId> <版本> [--force]   切回某个快照（先自动保存当前态）"));
        lines.Add(L("  --snapshot-import <modId> <目录|zip> [--version 版本] / --snapshot-delete <modId> <版本>"));
        lines.Add(L("  --snapshot-auto                 给所有 mod 建保底快照"));
        lines.Add(L("  --restore-list                  列出整游戏恢复点"));
        lines.Add(L("  --restore-create [--name 名] [--from live|profile] [--profile <id>]   建立恢复点"));
        lines.Add(L("  --restore-apply <id> [--force]  恢复到该点（要求游戏未运行；先自动存回退点）"));
        lines.Add(L("  --restore-export <id> <文件.ntlrestore> / --restore-import <文件> [--force] / --restore-delete <id>"));
        lines.Add("");
        lines.Add(L("  GameBanana / 下载队列 / 黑名单:"));
        lines.Add(L("  --search <关键词> [--per-page N] [--no-blocklist] [--json]   统一搜索（默认过滤黑名单；--dry-run 零网络）"));
        lines.Add(L("  --gb-search <关键词>            旧名（已弃用）：改用 --search"));
        lines.Add(L("  --gb-files <modId>              列出该条目的可下载文件"));
        lines.Add(L("  --gb-install <modId> [--file N] [--chapter 章节] [--force]   旧名（已弃用）：改用 --install-id"));
        lines.Add(L("  --queue-list / --queue-run [--no-install] [--delete-after]   下载队列"));
        lines.Add(L("  --queue-add <modId> [--name 名] [--file N]   把一次下载加入队列（不立刻下载）"));
        lines.Add(L("  --queue-remove <条目id> [--delete-file]      从队列移除（--delete-file 同时删已下载文件）"));
        lines.Add(L("  --block-list / --block-add <值> [--kind id|name|category] [--note 备注] / --block-remove <值>"));
        lines.Add("");
        lines.Add(L("  插件 / 主题 / 语言包 / 网页界面:"));
        lines.Add(L("  --plugin-list / --plugin-enable <id> / --plugin-disable <id> / --plugin-info <id>"));
        lines.Add(L("  --plugin-install <目录|.ntlplugin> [--force] / --plugin-remove <id> [--force] / --plugin-hooks"));
        lines.Add(L("  --theme-list / --theme-use <id> / --theme-show <id>"));
        lines.Add(L("  --theme-import <主题.json> [--force]   导入主题"));
        lines.Add(L("  --lang-list                     列出可用界面语言与覆盖率"));
        lines.Add(L("  --lang-use <语言码>             切换界面语言并存进 config.json"));
        lines.Add(L("  --lang-coverage [语言码]        统计语言包覆盖率（C# 侧 + 游戏内；退出码 0 = 全部 100%）"));
        lines.Add(L("  --lang-template <语言码> [--out 文件]   导出待翻译模板"));
        lines.Add(L("  --lang-resolve [--json]         显示语言从哪来（--lang > NTL_LANG > config.json 的 lang > zh）"));
        lines.Add(L("  --lang-migrate [--dry-run]      把旧 gui_lang.txt 并进 config.json 的 lang 并归档（语言唯一真源）"));
        lines.Add("");
        lines.Add(L("  配置键（config.json 的单一事实源）:"));
        lines.Add(L("  --config-keys [--json]          列出全部键（类型 / owner / 默认值 / 是否废弃）"));
        lines.Add(L("  --config-get <键> [--json]      查看一个键的生效值与来源"));
        lines.Add(L("  --config-set <键=值> [--json]   读-改-写 config.json（未知键与注释原样保留）"));
        lines.Add(L("  --config-migrate [--dry-run] [--json]   把废弃键迁移成规范键（旧键保留兼容）"));
        lines.Add(L("  --web [--port 7931] [--no-open] [--auto-stop]   启动本地网页界面（跨平台，浏览器打开）"));
        lines.Add(L("  --platform-info                 平台信息（章节后缀 / 硬链接 / curl / 可写性）"));
        return lines;
    }

    private static void PrintHelp()
    {
        var lines = HelpLines();
        foreach (var ln in lines) Console.WriteLine(ln);
        var missing = BaseMissingHelpSwitches(lines);
        if (missing.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine(L("  其余开关（简介见 --help all；★ = 需要取值）:"));
            foreach (var chunk in ChunkNames(missing, 96)) Console.WriteLine("    " + chunk);
            Console.WriteLine(L("  用 --help <开关> 看单条说明；--help --audit 检查帮助覆盖。"));
        }
    }

    /// <summary>UX-01: switch names not yet covered by the hand-written help body (PrintHelp uses this to build the "remaining switches" index).</summary>
    private static List<string> BaseMissingHelpSwitches(List<string> lines)
    {
        var text = string.Join("\n", lines);
        return CliCatalogDetails.All.Select(e => e.Name)
            .Where(n => text.IndexOf(n, StringComparison.Ordinal) < 0)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>UX-01: switches still uncovered by the rendered default --help (body + the automatically added "remaining switches" index).
    /// Normally this should be empty — --help --audit uses it to prove "the default help misses no switch".</summary>
    internal static List<string> MissingHelpSwitches(List<string>? lines = null)
    {
        lines ??= HelpLines();
        var baseMissing = BaseMissingHelpSwitches(lines);
        if (baseMissing.Count == 0) return baseMissing;
        var rendered = string.Join("\n", lines) + "\n" + string.Join("\n", ChunkNames(baseMissing, 96));
        return CliCatalogDetails.All.Select(e => e.Name)
            .Where(n => rendered.IndexOf(n, StringComparison.Ordinal) < 0)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    internal static int DefaultHelpCovered() => CliCatalogDetails.All.Length - MissingHelpSwitches().Count;

    private static IEnumerable<string> ChunkNames(List<string> names, int width)
    {
        var cur = new System.Text.StringBuilder();
        foreach (var n in names)
        {
            var tok = n + (CliCatalog.RequiresValueOf(n) ? "★" : "");
            if (cur.Length > 0 && cur.Length + 1 + tok.Length > width) { yield return cur.ToString(); cur.Clear(); }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(tok);
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    private static string BootCodeName(string chapter) =>
        chapter.Equals("root", StringComparison.OrdinalIgnoreCase)
            ? "gml_Object_obj_init_pc_Create_0"
            : "gml_Object_obj_initializer2_Create_0";

    /// <summary>Watches for the launch request of an "external engine chapter".
    /// Why it is needed: measurements show this GameMaker runtime has **no built-in function to start a process**
    /// (execute_program / execute_shell / os_start_process / url_open all do not exist),
    /// so the game cannot start Kristal by itself. The protocol is: when the player picks an external chapter in the chapter selector, the game
    /// writes Neutraled\launch-request.json and then exits; when this process sees the request it starts the engine.
    /// When the user clicks "deploy and launch" in the GUI, this command is started in the background; closing the window stops the watch.</summary>
    /// <summary>Ensures the Kristal engine has a Chinese glyph fallback.
    ///
    /// Background: the font fallback chain in Kristal's assets/fonts/main.json only reaches **the Japanese pixel font ja_main**;
    /// in Simplified Chinese projects (such as Frostveil) glyphs missing from ja_main are not drawn at all, which shows up as
    /// "scattered Chinese in menus / inconsistent font sizes" (measured). This adds one more layer of Chinese font fallback:
    ///   main → ja_main (pixel) → ntl_cjk (Heiti, used only for missing glyphs)
    /// The fallback size is half of the main font — the "nominal size" of a pixel font is roughly twice its visual height, so using the same size is visibly too large.</summary>
    static void EnsureKristalCjkFallback(string kristalRoot)
    {
        try
        {
            var fonts = Path.Combine(kristalRoot, "assets", "fonts");
            if (!Directory.Exists(fonts)) return;
            var ttf = Path.Combine(fonts, "ntl_cjk.ttf");
            if (!File.Exists(ttf))
            {
                var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                foreach (var cand in new[] { "simhei.ttf", "deng.ttf", "msyh.ttc" })
                {
                    var src = Path.Combine(windir, "Fonts", cand);
                    if (!File.Exists(src)) continue;
                    if (cand.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)) continue;  // LÖVE does not accept TTC
                    File.Copy(src, ttf, true);
                    Console.WriteLine(L("  [kristal] 已放入中文字体 {0} → assets/fonts/ntl_cjk.ttf", cand));
                    break;
                }
            }
            if (!File.Exists(ttf)) { Console.WriteLine(L("  [kristal] 找不到可用的中文字体，跳过中文回退（菜单中文可能缺失）")); return; }

            var cfgPath = Path.Combine(fonts, "ntl_cjk.json");
            if (!File.Exists(cfgPath)) File.WriteAllText(cfgPath, "{\n    \"defaultSize\": 32\n}\n", new System.Text.UTF8Encoding(false));

            int patched = 0;
            foreach (var name in new[] { "main.json", "main_mono.json", "small.json" })
            {
                var fp = Path.Combine(fonts, name);
                if (!File.Exists(fp)) continue;
                JsonNode? node;
                try { node = JsonNode.Parse(File.ReadAllText(fp)); } catch { continue; }
                if (node is not JsonObject o) continue;
                int def = o["defaultSize"]?.GetValue<int>() ?? 32;
                int want = Math.Max(10, def / 2);
                var arr = o["fallbacks"] as JsonArray;
                if (arr == null) { arr = new JsonArray(); o["fallbacks"] = arr; }
                bool has = false;
                foreach (var it in arr)
                    if (it is JsonObject io && io["font"]?.GetValue<string>() == "ntl_cjk")
                    {
                        has = true;
                        if ((io["size"]?.GetValue<int>() ?? 0) != want) io["size"] = want;
                    }
                if (!has) arr.Add(new JsonObject { ["font"] = "ntl_cjk", ["size"] = want });
                File.WriteAllText(fp, o.ToJsonString(new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true }), new System.Text.UTF8Encoding(false));
                patched++;
            }
            if (patched > 0) Console.WriteLine(L("  [kristal] 中文回退已就绪（{0} 个字体配置）", patched));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 配置 Kristal 中文回退失败: {0}", ex.Message)); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int n);
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);

    /// <summary>While the window is hidden, the game may pop up modal dialogs such as Code Error (window class #32770).
    /// They must be made visible — otherwise players cannot see the error and only know "the game is stuck" (measured).</summary>
    private static void ShowHiddenGameDialogs()
    {
        try
        {
            var pids = new HashSet<uint>();
            foreach (var pr in System.Diagnostics.Process.GetProcessesByName("DELTARUNE")) pids.Add((uint)pr.Id);
            if (pids.Count == 0) return;
            EnumWindows((h, l) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                var cls = new System.Text.StringBuilder(64);
                GetClassNameW(h, cls, 64);
                if (cls.ToString() == "#32770")            // Standard dialog
                {
                    ShowWindow(h, 5);                      // SW_SHOW: make the error visible
                    SetForegroundWindow(h);
                    Console.WriteLine(L("  ⚠ 检测到游戏弹出的对话框（Code Error）—— 已显示出来，请查看"));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>DELTARUNE main window handle.
    /// ⚠ Do not use Process.MainWindowHandle: **it returns 0 once the window is hidden** (measured),
    ///   so "restore the window" can never find it → the game stays hidden forever. We enumerate windows and match class name YYGameMakerYY instead.</summary>
    private static IntPtr GameWindow()
    {
        IntPtr found = IntPtr.Zero;
        try
        {
            var pids = new HashSet<uint>();
            foreach (var pr in System.Diagnostics.Process.GetProcessesByName("DELTARUNE")) pids.Add((uint)pr.Id);
            if (pids.Count == 0) return IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                var cls = new System.Text.StringBuilder(64);
                GetClassNameW(h, cls, 64);
                var c = cls.ToString();
                if (c == "YYGameMakerYY" || c == "#32770")
                {
                    found = h;
                    return false;                  // Stop once the main window is found
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return found;
    }

    /// <summary>Gives focus to the external-engine window that was just started.
    /// ⚠ Hiding the DELTARUNE window does **not** move focus — focus stays on the game, so keystrokes (including F2) all go into that hidden window,
    ///   and pressing F2 in Kristal does nothing (user-tested). So we must actively focus it after launching.</summary>
    /// <summary>Gives focus to the external-engine window that was just started.
    /// ⚠ Both pitfalls were hit before (user feedback from real runs):
    ///   ① Hiding the DELTARUNE window does **not** move focus — focus stays on the game and keys (including F2) all go into the hidden window;
    ///   ② **Windows silently refuses a direct SetForegroundWindow from a background process** (it returns false and nobody checks),
    ///      so the log says "focus handed to the external engine window" while the foreground is still the game → F2 naturally does nothing.
    ///   It now uses the WinFocus combo and **re-verifies every step with GetForegroundWindow**, reporting failures honestly.</summary>
    private static void FocusExternalWindow(System.Diagnostics.Process proc)
    {
        // Done on a background thread: it has to keep grabbing focus for about 15 seconds (the engine recreates its window after loading) and must not block the watch main loop.
        var pid = proc.Id;
        var th = new System.Threading.Thread(() =>
        {
            try
            {
                if (WinFocus.WaitWindow(proc, 15000) == IntPtr.Zero)
                {
                    Console.WriteLine(L("  [提示] 没等到外部引擎窗口，无法自动聚焦（手动点一下即可）"));
                    return;
                }
                if (WinFocus.KeepForeground(pid, 20000))
                    Console.WriteLine(L("  ✅ 焦点已交给外部引擎窗口（pid {0}，{1}）", pid, WinFocus.Describe(WinFocus.Foreground())));
                else
                {
                    Console.WriteLine(L("  ⚠ 自动聚焦失败 —— 请手动点一下外部引擎窗口"));
                    Console.WriteLine(L("     前台={0}（目标 pid {1}）", WinFocus.Describe(WinFocus.Foreground()), pid));
                }
            }
            catch (Exception ex) { Console.WriteLine(L("  [警告] 聚焦线程异常: ") + ex.Message); }
        })
        { IsBackground = true };
        th.Start();
    }

    /// <summary>Hides the game window when entering an external chapter (the taskbar entry disappears too), and restores and raises it on exit.</summary>
    private static void SetGameWindowVisible(bool visible)
    {
        try
        {
            var h = GameWindow();
            if (h == IntPtr.Zero) return;
            if (visible) { ShowWindow(h, 5); ShowWindow(h, 9); WinFocus.ForceForeground(h); }  // SW_SHOW + SW_RESTORE + real raise
            else { ShowWindow(h, 0); }                                                     // SW_HIDE
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>The watch process must be **silent**: hide the console window + redirect logs to a file (users asked for no window, no popups).</summary>
    private static void GoSilent(string gameRoot)
    {
        try
        {
            if (Platform.IsWindows)                    // GetConsoleWindow is specific to kernel32: must not be called on non-Windows
            {
                var h = GetConsoleWindow();
                if (h != IntPtr.Zero) ShowWindow(h, 0);   // SW_HIDE
            }
        }
        catch { }
        try
        {
            var dir = Path.Combine(Paths.NeutraledRoot(gameRoot), "logs");
            Directory.CreateDirectory(dir);
            var sw = new StreamWriter(Path.Combine(dir, "watch-external.log"), true) { AutoFlush = true };
            Console.SetOut(sw);
            Console.SetError(sw);
        }
        catch { }
    }

    /// <summary>Default external-chapter exe (the first one in the manifest; Frostveil is it).</summary>
    private static string? ExternalExeDefault(string gameRoot)
    {
        try
        {
            foreach (var e in Chapters.LoadExternalList(gameRoot))
                if (e.TryGetValue("exe", out var v) && v is string s && File.Exists(s)) return s;
        }
        catch { }
        return null;
    }

    /// <summary>Chinese font for the console: prefer the one bundled with Neutraled, then the one in the Kristal project, and finally the system Heiti.</summary>
    private static string? FindCjkFont(string gameRoot)
    {
        var cands = new List<string>
        {
            Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal", "ntlconsole", "ntl_cjk.ttf"),
            Path.Combine(gameRoot, "Kristal-main", "assets", "fonts", "ntl_cjk.ttf"),
            @"C:\Windows\Fonts\simhei.ttf",
        };
        return cands.FirstOrDefault(File.Exists);
    }

    /// <summary>--kristal-console [exe]: installs the Neutraled console into a **fused Kristal build without source code** (such as Frostveil).
    /// Why the exe must be patched: the fused package's mods/ is packed inside the exe, and the mods/ directory on disk is never scanned at all
    /// (measured: dropping a mod into the mods/ next to the exe and into the LÖVE save directory still does not execute mod.lua).
    /// The approach is to **append** a library to its embedded zip (mods/&lt;active mod&gt;/libraries/ntlconsole/), leaving every original entry untouched.</summary>
    private static int KristalConsoleCli(string gameRoot, string? exeArg)
    {
        var exe = exeArg ?? ExternalExeDefault(gameRoot);
        if (string.IsNullOrEmpty(exe))
        {
            Console.WriteLine(L("  [错误] 没指定 exe，也没有已注册的外部章节。用法: --kristal-console <exe>"));
            return 1;
        }
        var libDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal", "ntlconsole");
        return FuseZip.InjectConsole(exe, libDir, FindCjkFont(gameRoot));
    }

    /// <summary>--kristal-ensure [exe]: injects only when the console is "missing/stale" (this is what runs before the watch starts).</summary>
    private static int KristalEnsureCli(string gameRoot, string? exeArg)
    {
        var exe = exeArg ?? ExternalExeDefault(gameRoot);
        if (string.IsNullOrEmpty(exe)) { Console.WriteLine(L("  [错误] 没指定 exe")); return 1; }
        var libDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal", "ntlconsole");
        // builder-cli-014: it used to silently exit 0 for a non-fused exe (inconsistent with --kristal-console's explicit error) → now exit 1 + reason
        var rc = FuseZip.EnsureConsole(exe, libDir, FindCjkFont(gameRoot));
        if (rc == 0) return 0;
        if (rc == 2)
        {
            Console.WriteLine(L("[错误] 缺少控制台库: {0}（重装 Neutraled 或先跑一次 --kristal-console）", Path.Combine(libDir, "lib.lua")));
            return 1;
        }
        Console.WriteLine(L("[错误] {0} 不是 Kristal 融合版（没有内嵌 mods/*/mod.json 或 main.lua），没有可注入的控制台；用 --kristal-console 查看具体原因", exe));
        return 1;
    }

    /// <summary>Exe names (without extension) of all external chapters in the deployed chapters.json —
    /// the restore logic uses it to tell "is the external engine still running".
    /// ⚠ Do not use chapters-external.json: that is the **manually registered** manifest and does not exist on this machine at all (measured empty → restore silently fails).</summary>
    private static List<string> ExternalExeNames(string gameRoot)
    {
        var list = new List<string>();
        try
        {
            var f = Path.Combine(Paths.NeutraledRoot(gameRoot), "chapters.json");
            if (!File.Exists(f)) return list;
            if (JsonNode.Parse(File.ReadAllText(f)) is not JsonObject root) return list;
            if (root["chapters"] is not JsonArray arr) return list;
            foreach (var it in arr)
            {
                if (it is not JsonObject o) continue;
                var kind = o["Kind"]?.GetValue<string>() ?? o["kind"]?.GetValue<string>() ?? "";
                var exe = o["Exe"]?.GetValue<string>() ?? o["exe"]?.GetValue<string>() ?? "";
                if (!kind.Equals("external", StringComparison.OrdinalIgnoreCase) || exe.Length == 0) continue;
                var n = Path.GetFileNameWithoutExtension(exe);
                if (n.Length > 0) list.Add(n);
            }
        }
        catch { }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Save-area directory the game can read (GM redirects relative paths here).</summary>
    private static string SaveAreaNtl() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE", "Neutraled");

    /// <summary>"External engine is running" marker: the game checks it every frame to suppress its own input
    /// (otherwise typing in Kristal leaks into the chapter selector — reproduced in this test run).</summary>
    private static void SetExternalRunning(bool running)
    {
        try
        {
            var dir = SaveAreaNtl();
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, "external-running.txt");
            if (running) File.WriteAllText(f, DateTime.Now.ToString("s"));
            else if (File.Exists(f)) File.Delete(f);
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 外部运行标记写入失败: ") + ex.Message); }
    }

    /// <summary>Tells the resident DELTARUNE that "the external engine has exited" (writes the marker file; it detects that every frame → 0-second return).</summary>
    private static void NotifyResidentExit()
    {
        try
        {
            var saveNtl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE", "Neutraled");
            Directory.CreateDirectory(saveNtl);
            File.WriteAllText(Path.Combine(saveNtl, "external-exited.txt"), DateTime.Now.ToString("s"));
            Console.WriteLine(L("  ✅ 已通知常驻中的 DELTARUNE 回到前台（0 秒回程）"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 写回程标记失败: ") + ex.Message); }
    }

    /// <summary>★ Self-rescue when the watch restarts / a previous session was left behind: if at startup **the DELTARUNE window is hidden**,
    /// an external chapter session is running with nobody to clean up (changing the builder requires restarting the watch → measured) —
    /// so take over monitoring the external engine process, and restore the window + write the return marker when it exits.
    /// Without this, the game stays hidden forever and players think it froze.</summary>
    private static void RecoverHiddenGame(string gameRoot)
    {
        try
        {
            if (System.Diagnostics.Process.GetProcessesByName("DELTARUNE").Length == 0) return;
            var h = GameWindow();                                   // Hidden ⇒ MainWindowHandle = 0 → must enumerate
            if (h == IntPtr.Zero || WinFocus.IsVisible(h)) return;

            var names = ExternalExeNames(gameRoot);
            if (names.Count == 0)
            {
                Console.WriteLine(L("  [恢复] 窗口是隐藏的，但 chapters.json 里没有外部章节 → 不动它（避免误恢复）"));
                return;
            }

            Console.WriteLine(L("  [恢复] DELTARUNE 窗口处于隐藏状态 → 接管监视：{0}", string.Join(", ", names)));
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    System.Threading.Thread.Sleep(3000);            // Give the main loop a chance to handle "the launch request just pressed" first
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.Elapsed < TimeSpan.FromHours(3))
                    {
                        bool any = false;
                        foreach (var n in names)
                            if (System.Diagnostics.Process.GetProcessesByName(n).Length > 0) { any = true; break; }
                        if (!any) break;
                        System.Threading.Thread.Sleep(800);
                    }
                    Console.WriteLine(L("  [恢复] 外部引擎已退出 → 恢复游戏窗口并交还控制权"));
                    SetGameWindowVisible(true);
                    NotifyResidentExit();
                }
                catch (Exception ex) { Console.WriteLine(L("  [恢复] 异常: ") + ex.Message); }
            })
            { IsBackground = true };
            th.Start();
        }
        catch (Exception ex) { Console.WriteLine(L("  [恢复] 跳过: ") + ex.Message); }
    }

    static int WatchExternal(string gameRoot)
    {
        // ★ Single instance: the watch now has four entry points that start it (autostart at logon / unlock + per-minute fallback / GUI / before launching the game),
        //   so a duplicate start must be harmless — two watches would grab the same launch-request.json at the same time (one reads it, the other reads nothing).
        //   This must be decided before GoSilent: the losing process must not hide its window or write anything into the log.
        using var single = WatchAutostart.TryAcquireWatcherMutex();
        if (single == null)
        {
            Console.WriteLine(L("  已有守候进程在运行，本进程退出"));
            return 0;
        }
        GoSilent(gameRoot);
        EnsureKristalCjkFallback(Path.Combine(gameRoot, "Kristal-main"));
        RepairSaveLinks(gameRoot);      // ★ Dangling save junction → runtime directory not writable (user report: "cannot enter Kristal without saves")
        RecoverHiddenGame(gameRoot);
        // ★ Pitfall: GameMaker's file_text_open_write **redirects the path into the save area**
        //   (measured: writing "E:\...\Neutraled\launch-request.json" actually lands in
        //    %LOCALAPPDATA%\DELTARUNE\Neutraled\launch-request.json), so we must look in both places.
        var reqs = new List<string>
        {
            Path.Combine(Paths.NeutraledRoot(gameRoot), "launch-request.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "DELTARUNE", "Neutraled", "launch-request.json")
        };
        // ⚠ This used to delete a **leftover request** outright — so the case "the game wrote the request first, the watch started later" was lost forever (measured).
        //   Changed to doing nothing: the main loop's reqs.FirstOrDefault(File.Exists) handles it normally.
        // Watch restart: if no external engine is really running, clear the stale "external running" marker (otherwise the game stays input-suppressed forever)
        try
        {
            bool anyExt = false;
            foreach (var e in Chapters.LoadExternalList(gameRoot))
                if (e.TryGetValue("exe", out var v) && v is string s2 && s2.Length > 0 &&
                    System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(s2)).Length > 0) { anyExt = true; break; }
            if (!anyExt) SetExternalRunning(false);
        }
        catch { }

        Console.WriteLine(L("===== 外部章节守候 ====="));
        Console.WriteLine(L("  在游戏里进入 Kristal 章节时会自动拉起它自己的引擎（关掉本窗口即停止守候）"));

        var deadline = DateTime.Now.AddHours(12);
        bool sawGame = false;
        int healTick = 0;                               // ★ Every 12 polls (≈5 seconds) check whether the save junction is dangling
        System.Diagnostics.Process? extProc = null;      // The currently running external engine (Kristal)
        while (DateTime.Now < deadline)
        {
            System.Threading.Thread.Sleep(400);   // Poll interval (was 1500ms: wasted waiting on exit detection)

            if (++healTick >= 12) { healTick = 0; RepairSaveLinks(gameRoot); }   // ★ Continuous self-healing during the watch (restored within 5 seconds after the player deletes saves/directories)
            var req = reqs.FirstOrDefault(File.Exists);
            if (req != null)
            {
                System.Threading.Thread.Sleep(300);   // Wait for the request file to land on disk (was 800ms)            // wait for the game to finish writing it
                string txt;
                try { txt = File.ReadAllText(req); } catch { continue; }
                try { File.Delete(req); } catch { }
                try
                {
                    var o = JsonNode.Parse(txt) as JsonObject;
                    // ★ "Redeploy and restart" in the panel: the game can only write a request file (this runtime has no built-in function to start a process),
                    //   and the watch process consumes it here — first wait for the game process to exit (deploying fails while data.win is locked), then run --deploy-all once.
                    var action = o?["action"]?.GetValue<string>() ?? "";
                    if (action == "deploy")
                    {
                        Console.WriteLine(L("  ▶ 收到重新部署请求（Neutraled 面板）"));
                        for (int w = 0; w < 80 && System.Diagnostics.Process.GetProcessesByName("DELTARUNE").Length > 0; w++)
                            System.Threading.Thread.Sleep(250);
                        var self = Environment.ProcessPath ?? "";
                        if (self.Length == 0) { Console.WriteLine(L("  [警告] 拿不到自身路径，无法重新部署")); continue; }
                        Console.WriteLine(L("  … 开始重新部署（--deploy-all）"));
                        try
                        {
                            var dp = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(self)
                            {
                                Arguments = "--deploy-all --game \"" + gameRoot + "\"",
                                UseShellExecute = false,
                                WorkingDirectory = gameRoot
                            });
                            dp?.WaitForExit();
                            Console.WriteLine(L("  ✅ 重新部署完成（退出码 {0}）", dp?.ExitCode ?? -1));
                        }
                        catch (Exception ex) { Console.WriteLine(L("  [警告] 重新部署失败: {0}", ex.Message)); }
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("steam://rungameid/1671210") { UseShellExecute = true });
                            Console.WriteLine(L("  ✅ 已请求 Steam 重新启动游戏"));
                        }
                        catch { }
                        sawGame = false;
                        continue;
                    }
                    var exe = o?["exe"]?.GetValue<string>() ?? "";
                    var args = o?["args"]?.GetValue<string>() ?? "";
                    var cwd = o?["cwd"]?.GetValue<string>() ?? "";
                    var name = o?["name"]?.GetValue<string>() ?? "";
                    if (exe.Length == 0) { Console.WriteLine(L("  [警告] 启动请求缺少 exe")); continue; }
                    Console.WriteLine(L("  ▶ 外部章节「{0}」→ 启动 {1} {2}", name, exe, args));
                    // Before launching, also make sure the console is up to date (the exe is not running right now, so it is not locked)
                    FuseZip.EnsureConsole(exe, Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal", "ntlconsole"), FindCjkFont(gameRoot));
                    extProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                    {
                        Arguments = args,
                        UseShellExecute = false,
                        WorkingDirectory = Directory.Exists(cwd) ? cwd : (Path.GetDirectoryName(exe) ?? "")
                    });
                    Console.WriteLine(L("  ✅ 已启动（Kristal 用的是它自己的存档目录）"));
                    Console.WriteLine(L("     玩完关掉外部引擎后，会自动把 DELTARUNE 拉回章节选择"));
                    SetExternalRunning(true);           // ① Tell the game "the external engine is running" → it suppresses its own input
                    SetGameWindowVisible(false);        // ② Hide the game window first (the taskbar entry disappears too) — an empty foreground is easier to grab
                    if (extProc != null) FocusExternalWindow(extProc);   // ③ Then hand focus to the external engine (otherwise keys such as F2 all go into the hidden game)
                }
                catch (Exception ex) { Console.WriteLine(L("  [警告] 启动外部引擎失败: {0}", ex.Message)); }
                continue;
            }

            // ★ While the external engine (Kristal) runs: wait quietly and do not treat "the game has exited" as a completion condition
            if (extProc != null)
            {
                if (!extProc.HasExited) { ShowHiddenGameDialogs(); System.Threading.Thread.Sleep(500); continue; }
                Console.WriteLine(L("  ◀ 外部引擎已退出"));
                SetExternalRunning(false);
                SetGameWindowVisible(true);             // Restore the window and raise it
                // ★ Prefer the "resident return": if DELTARUNE has not exited, just writing a marker file
                //   makes it hand control back as soon as it detects it each frame (0 seconds) — saving a Steam relaunch + GameMaker engine init of ≈33 seconds.
                var drAlive = System.Diagnostics.Process.GetProcessesByName("DELTARUNE").Length > 0;
                if (drAlive) NotifyResidentExit();
                else
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                            "steam://rungameid/1671210") { UseShellExecute = true });
                        Console.WriteLine(L("  ✅ 游戏已被关闭 → 已请求 Steam 重新启动（这次要等引擎初始化 ≈33s）"));
                    }
                    catch (Exception ex) { Console.WriteLine(L("  [警告] 拉回游戏失败: {0}（手动开一下即可）", ex.Message)); }
                }
                extProc = null;
                sawGame = true;                                  // In resident mode the game keeps running; do not print "launched" again
                System.Threading.Thread.Sleep(400);   // External engine exited → return to DELTARUNE immediately (was 3000ms)
                continue;
            }

            var g = System.Diagnostics.Process.GetProcessesByName("DELTARUNE");
            if (g.Length > 0) { if (!sawGame) { sawGame = true; Console.WriteLine(L("  ▶ 游戏已启动，守候中...")); } }
            else if (sawGame)
            {
                System.Threading.Thread.Sleep(2500);            // Give the request file a moment to land on disk
                if (reqs.Any(File.Exists)) continue;
                // ⚠ Do not kill yourself! The watch is a **resident service** (logon autostart + the desktop launcher both use it):
                //   in resident mode the game may legitimately "appear to exit" (switching chapters replaces the process),
                //   and once it exits nobody listens for later external-chapter requests (measured: after one successful instant return the watch was gone).
                Console.WriteLine(L("  ◀ 游戏暂时不在运行 —— 继续守候（等它回来）"));
                sawGame = false;
                continue;
            }
        }
        return 0;
    }

    /// <summary>Installs an "external engine chapter" (a Kristal project) into its own engine's mods/ directory.
    /// The project itself is fully preserved under the mod's kristal/ subdirectory at import time — self-contained and movable with the mod.
    /// So when it is selected in the chapter selector, Neutraled just "exits the game + starts that engine", with plugins/progress fully native.</summary>
    /// <summary>Handles the compatibility level a mod author declares (ntl_adapt in mod.json).
    ///
    /// Design principle: **better slow than wrong**.
    ///   1) level=fast expands into per-item booleans;
    ///   2) **verify item by item that the declaration matches the actual content**; mismatching items are ignored with a loud warning;
    ///   3) only when **all** enabled mods declare "works in fast mode" does the whole run switch to fast mode
    ///      (skipping the most expensive part of deployment, "input function redirection", about 20 seconds for chapter5);
    ///   4) print a compatibility report so players and authors both see what was sped up and at what cost.</summary>
    private static void ApplyAdaptations(List<ModEntry> mods)
    {
        var enabled = mods.Where(m => m.Enabled).ToList();
        if (enabled.Count == 0) return;

        int fastOk = 0, declared = 0;
        foreach (var m in enabled)
        {
            var a = m.Adapt;
            if (a == null) continue;
            declared++;
            a.Normalize();

            // ---- Validation: declarations must match the actual content ----
            if (a.AssetsOnly && (m.Patches.Count > 0 || m.FindReplace.Count > 0))
            {
                Console.WriteLine(L("  [适配] {0}: 声明『仅资源』但实际带了 {1} 个 patch / ", m.Name, m.Patches.Count) +
                                  L("{0} 个 find_replace → **忽略该声明**（按完整通道）", m.FindReplace.Count));
                a.AssetsOnly = false;
            }
            if (a.NoHooks && m.HooksRaw is { Count: > 0 })
            {
                Console.WriteLine(L("  [适配] {0}: 声明『无 hook』但实际有 {1} 条 hook 声明 → **忽略该声明**", m.Name, m.HooksRaw.Count));
                a.NoHooks = false;
            }
            if (a.Chapter.HasValue && a.Chapter.Value != ChapterNumber(m.Chapter))
            {
                Console.WriteLine(L("  [适配] {0}: 声明章节 {1} 与实际所在章节 {2} 不符 → **忽略该声明**", m.Name, a.Chapter.Value, m.Chapter));
                a.Chapter = null;
            }
            if (a.NoConsoleInput) fastOk++;
            Console.WriteLine(L("  [适配] {0}: {1}", m.Name, a.Describe()));
        }

        Console.WriteLine(L("  适配汇总: {0}/{1} 个 mod 带适配声明；", declared, enabled.Count) +
                          L("其中 {0} 个声明可在快速档运行（其余按完整通道）", fastOk));

        if (fastOk == enabled.Count && fastOk > 0)
        {
            if (FullDeployForced)
            {
                Console.WriteLine(L("  [适配] 全部 mod 都声明兼容快速档，但玩家指定了 --full-deploy → 仍走完整档"));
            }
            else if (Injector.FastDeploy)
            {
                Console.WriteLine(L("  [适配] 已是快速档（--fast-deploy）"));
            }
            else
            {
                Injector.FastDeploy = true;
                Console.WriteLine(L("  [适配] ✅ 全部启用 mod 都声明兼容快速档 → 自动走快速通道（跳过输入重定向，约省 20 秒）"));
                Console.WriteLine(L("         代价：章节内『控制台输入屏蔽』失效 —— 控制台仍能打开，但游戏自身的 keyboard_check_direct 仍会读到按键"));
                Console.WriteLine(L("         想强制完整档：加 --full-deploy"));
            }
        }
    }

    /// <summary>Converts a chapter name such as "chapter5" to a number (root=0, -1 when unrecognized).</summary>
    private static int ChapterNumber(string? chapter)
    {
        if (string.IsNullOrEmpty(chapter)) return -1;
        if (chapter.Equals("root", StringComparison.OrdinalIgnoreCase)) return 0;
        var digits = new string(chapter.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : -1;
    }

    /// <summary>File fingerprint (size + modification time) — used to cache computed results that depend only on file content.</summary>
    private static string FileFp(string path)
    {
        try { var fi = new FileInfo(path); return fi.Length + "@" + fi.LastWriteTimeUtc.Ticks; }
        catch { return "?"; }
    }

    /// <summary>Package fingerprint: size + modification time (re-import only when the package changed).</summary>
    private static string? Fingerprint(string file)
    {
        try { var fi = new FileInfo(file); return fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; }
        catch { return null; }
    }

    /// <summary>List of packages already imported successfully (for --import-all idempotence).</summary>
    private static Dictionary<string, string> LoadImportManifest(string path)
    {
        try
        {
            if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Paths.Json)
                   ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>Fingerprint of the external chapter manifest (used in the deployment signature).</summary>
    private static string ExternalSig(string gameRoot)
    {
        try
        {
            var f = Path.Combine(Paths.NeutraledRoot(gameRoot), "chapters-external.json");
            if (!File.Exists(f)) return "";
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))[..16];
        }
        catch { return ""; }
    }

    /// <summary>
    /// Mod list for the cache/launch path: resolves "multiple full packages coexisting" like deployment, adding this chapter's diff layers.
    /// The launch scan uses allChapters=true (the cache key covers both root and chapter products), so it only resolves
    /// mods for "this chapter/no chapter", avoiding converting other chapters' full packages into layers; entries of other chapters are kept as-is.
    /// </summary>
    private static List<ModEntry> ResolveCoexistForCache(string gameRoot, string chapter, List<ModEntry> mods)
    {
        try
        {
            var scoped = mods.Where(m =>
                string.IsNullOrEmpty(m.Chapter) ||
                string.Equals(m.Chapter, chapter, StringComparison.OrdinalIgnoreCase)).ToList();
            var res = Coexist.Resolve(gameRoot, chapter, scoped, BaseModId, BaseModNone);
            if (res.Layers.Count == 0) return mods;
            var outp = new List<ModEntry>(mods);
            var present = new HashSet<string>(
                outp.Select(m => m.Id + "|" + (m.Dir ?? "")), StringComparer.OrdinalIgnoreCase);
            foreach (var l in res.Layers)
                if (present.Add(l.Id + "|" + (l.Dir ?? ""))) outp.Add(l);
            return outp;
        }
        catch { return mods; }
    }

    /// <summary>--add-external &lt;exe&gt; [name] [--ext-args ...]: registers an arbitrary executable as
    /// an **external chapter** (selectable in the chapter selector; on selection DELTARUNE exits and it is started).
    /// Use case: a **pre-built package** like "Frostveil" (a fused LÖVE exe without project source) can also be played as a chapter.
    /// The principle is the same as Kristal chapters: write Neutraled/launch-request.json + game_end(), and the watch process starts it.</summary>
    private static int AddExternalChapter(string gameRoot, string exe, string name, string args)
    {
        var full = Path.GetFullPath(exe);
        if (!File.Exists(full)) { Console.WriteLine(L("找不到可执行文件: ") + full); return 1; }
        if (string.IsNullOrEmpty(name)) name = Path.GetFileNameWithoutExtension(full);
        var entry = new Dictionary<string, string>
        {
            ["id"] = "external:" + Path.GetFileNameWithoutExtension(full).ToLowerInvariant(),
            ["name"] = name,
            ["kind"] = "external",
            ["chapter"] = "0",
            ["order"] = "90",
            ["exe"] = full,
            ["args"] = args,
            ["cwd"] = Path.GetDirectoryName(full) ?? gameRoot,
            ["source"] = "external",
            ["author"] = "external"
        };
        var list = Chapters.LoadExternalList(gameRoot);
        list.RemoveAll(e => string.Equals(e.TryGetValue("exe", out var v) ? v as string : null, full, StringComparison.OrdinalIgnoreCase));
        list.Add(entry);
        Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot));
        var file = Path.Combine(Paths.NeutraledRoot(gameRoot), "chapters-external.json");
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(list, Paths.Json), new System.Text.UTF8Encoding(false));
        Console.WriteLine(L("✓ 已注册外部章节「{0}」（{1}）", name, full));
        Console.WriteLine(L("  下次部署（--deploy-all）后即可在章节选择器里看到它；选中后会退出 DELTARUNE 并拉起该程序。"));
        return 0;
    }

    /// <summary>Parallelism: defaults to min(4, cores/2) (each worker is a separate process and shares no static state).</summary>
    /// <summary>Default parallelism. **It differs per phase** (all measured):
    ///   deploy: chapters are independent and dominated by 229MB-class I/O → 6 lanes are best (4 lanes 64s → 6 lanes 55-57s);
    ///   convert: archive extraction + data.win parsing mixed, heavy IO contention → 6 lanes are actually slower (50s → 94s), 4 lanes is optimal.
    /// Users can override it with --jobs.</summary>
    private static int JobsOrDefault(bool forImport = false)
    {
        if (Jobs > 0) return Jobs;
        var cap = Math.Max(2, Environment.ProcessorCount - 2);
        return forImport ? Math.Max(2, Math.Min(4, cap)) : Math.Max(2, Math.Min(6, cap));
    }

    /// <summary>--deploy-all [--jobs N]: deploys root + all existing chapters in parallel.
    /// Chapter products are different files and mutually independent → parallel execution is safe; each worker starts its own process,
    /// avoiding shared static state such as Injector/ScanMods.</summary>
    private static int RunParallelDeploy(string gameRoot)
    {
        // -1) Save-junction self-healing: when the user deletes Neutraled/saves/<name>/ to get "no saves", the junction dangles,
        //     and the whole runtime directory becomes unwritable (not even dr-api.log) → clicking an external chapter does nothing. Recreate the target directory first.
        RepairSaveLinks(gameRoot);

        // 0) Update detection (done once before parallelism starts): on game updates / full-package base drift it only warns and stops,
        //    unless the user explicitly passes --yes (--yes runs --adopt-current first to adopt the current originals, then continues).
        if (!NoUpdateCheck && !GameUpdate.Gate(gameRoot, Yes, "deploy-all")) return 2;

        // Slots are no longer hard-coded to 1..7: game updates may bring chapter6/7/8… (including DLC),
        // so chapters are discovered dynamically from "chapterN_<suffix>/data.win really existing on disk".
        var discovered = GameUpdate.DiscoverChapters(gameRoot);
        var chapters = new List<string> { "root" };
        foreach (var ch in discovered) if (!chapters.Contains(ch)) chapters.Add(ch);
        // Unconfirmed new chapters (ones that appeared after a game update) are by default **registered but not injected**: confirm them with --adopt-current --yes
        var unconfirmed = chapters.Where(c => c != "root" && !GameUpdate.IsConfirmed(gameRoot, c)).ToList();
        if (unconfirmed.Count > 0)
        {
            chapters = chapters.Where(c => !unconfirmed.Contains(c)).ToList();
            Console.WriteLine(L("  [更新检测] 跳过未确认的新章节: {0}（确认后才注入：--adopt-current --yes）", string.Join(", ", unconfirmed)));
        }
        // Start in **descending** product size: in parallel the critical path is the largest chapter, so starting it first avoids a long tail
        chapters = chapters.OrderByDescending(c =>
        {
            try { var f = Paths.ChapterDataWin(gameRoot, c); return File.Exists(f) ? new FileInfo(f).Length : 0; }
            catch { return 0L; }
        }).ToList();
        // 0.5) The original baseline (backup) is verified/registered chapter by chapter by the parent process first, then workers start in parallel:
        //      workers each call PrepareForDeploy; if the parent did not do it first, several processes would write baseline.json /
        //      fill in backup copies at the same time and clobber each other (this race shows up as "5/6 chapters succeeded"). Once the parent is done, workers only read Ok.
        var baselineBad = new List<string>();
        foreach (var c in chapters) if (!Baseline.PrepareForDeploy(gameRoot, c)) baselineBad.Add(c);
        if (baselineBad.Count > 0)
        {
            Console.WriteLine(L("  [错误] 原版备份校验未通过，已在写任何产物之前中止: {0}", string.Join(", ", baselineBad)));
            Console.WriteLine(L("         先修复：ntl-gui.exe --verify-backup（查看）/ --repair-backup --yes（修复）"));
            return 3;
        }

        var forceArg = ForceDeploy ? " --force" : "";
        if (ForceTimelines) forceArg += " --force-timelines";
        // ⚠ --base-mod must be forwarded to the workers: otherwise `--deploy-all --base-mod X` looks like it worked, but every worker
            //   picks the base in the default order (this machine has 6 full-package mods, so the translated pack is never picked → all Chinese in the chapters renders blank; measured).
            var baseArg = string.IsNullOrEmpty(BaseModId) ? "" : " --base-mod " + BaseModId;
            // Child processes no longer detect/adopt on their own (the parent already decided), otherwise parallel writes to backup would fight each other
            const string updArg = " --no-update-check";
            // ⚠⚠ --game must also be forwarded to the workers: a worker without --game **auto-detects the game directory itself**,
            //   so every worker of `--deploy-all --game <another dir>` rewrites the **real game** (measured:
            //   running --deploy-all in a sandbox rewrote data.win of root/chapter1/chapter2 on the real machine, with mtimes matching
            //   each item's elapsed time one-to-one). Whenever --game is used for isolation / multiple instances, this item must never be missed.
            var gameArg = " --game \"" + gameRoot + "\"";
            // ⚠ Workers always get --no-timelines: there are only 3 timeline product directories, so 6 workers each running once = 6 concurrent races for the same
            //   data.win, overwriting each other's .ntl-deploy-*.sig (measured as one of the main causes of --deploy-all being slow and timelines rebuilding over and over)
            // ⚠ Workers must pass --no-root: since P0-2, "--deploy --chapter X" = root + X,
            //   and 6 workers deploying root simultaneously fight over the same temp file data.win.ntl-tmp (measured 5/6 chapters failing).
            //   root is itself a member of the list and does not need anyone else to deploy it.
            var rc = RunParallel(chapters.Select(c => "--deploy --chapter " + c + " --no-root" + forceArg + baseArg + updArg + gameArg + " --no-timelines").ToList(),
                           chapters, L("部署"), JobsOrDefault());

            // Parallel timelines are deployed once by the parent process (serially; workers already skipped them with --no-timelines)
            try
            {
                var tlModsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
                const string tlChapter = "chapter1";
                LastAllMods = Mods.ScanMods(tlModsRoot, tlChapter, includeDisabled: false, allChapters: true);
                LastRegistry = Chapters.BuildRegistry(LastAllMods, tlChapter, gameRoot);
                Console.WriteLine(L("===== 平行时间线（由父进程统一部署，worker 已跳过） ====="));
                var tlBlocked = DeployTimelines(gameRoot, tlChapter);
                // ★ The guard rejects ≥1 timeline ⇒ the whole --deploy-all exits non-zero
                //   (t31 re-review F1: the return value used to be discarded, so it still exited 0 even when something was rejected)
                if (tlBlocked > 0) rc = 1;
            }
            catch (Exception ex) { Console.WriteLine(L("[警告] 时间线部署失败: {0}", ex.Message)); }
            return rc;
    }

    /// <summary>Task 55: collapse a multi-line exception message for the one-line batch summary.</summary>
    private static string ShortJoin(string? reason)
    {
        var text = (reason ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        while (text.Contains("  ")) text = text.Replace("  ", " ");
        return text.Length <= 120 ? text : text[..117] + "...";
    }

    /// <summary>--import-all &lt;directory&gt; [--jobs N]: converts every package in the directory in parallel.</summary>
    private static int RunParallelImport(string gameRoot, string dir)
    {
        // builder-cli-002: a relative path used to be passed to the workers as-is, while a worker's cwd is the builder exe directory
        // ⇒ `--import-all fixtures\x` lets the parent list the files while both workers "cannot find the package" (0/2). The path is now always made absolute.
        var fullDir = Path.GetFullPath(dir);
        if (!Directory.Exists(fullDir)) { Console.WriteLine(L("找不到目录: ") + dir); return 1; }
        var exts = new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".xdelta", ".win", ".ntlmod" };
        var all = Directory.GetFiles(fullDir)
            .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => new FileInfo(f).Length)      // Run the small ones first: shorter long tail
            .ToList();
        if (all.Count == 0) { Console.WriteLine(L("目录里没有可导入的包: ") + dir); return 1; }

        // builder-cli-015: a plugin-type Kristal package (mod.lua only) cannot be imported on its own. It used to report the
        // internal path <game root>\Neutraled\.tmp\modimp-<guid> and gave no hint that it "should be attached to a host project".
        int pluginOnly = 0;
        var accepted = new List<string>();
        foreach (var f in all)
        {
            if (IsPluginOnlyKristalPackage(f))
            {
                pluginOnly++;
                Console.WriteLine(L("[跳过] {0}: 插件型 Kristal mod（只有 mod.lua）不能独立导入；请用 --kristal-merge <工程目录> --with <插件目录>", Path.GetFileName(f)));
                continue;
            }
            accepted.Add(f);
        }
        if (accepted.Count == 0) { Console.WriteLine(L("结果: 没有可独立导入的包（插件型包需要宿主工程）")); return 1; }

        var manPath = Path.Combine(Paths.NeutraledRoot(gameRoot), "cache", "import-manifest.json");
        var man = NoCache ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : LoadImportManifest(manPath);
        var files = new List<string>();
        int skipped = 0;
        foreach (var f in accepted)
        {
            var fp = Fingerprint(f);
            if (fp != null && man.TryGetValue(f, out var old) && old == fp) { skipped++; continue; }
            files.Add(f);
        }
        if (skipped > 0) Console.WriteLine(L("跳过 {0} 个未变化的包（内容+时间都没变，上次已成功导入）", skipped));
        if (files.Count == 0)
        {
            Console.WriteLine(L("全部包都未变化，无需转换 ✓"));
            return pluginOnly > 0 ? 1 : 0;   // The plugin-type package was never imported, so do not report "all green" because of it
        }
        var codes = new System.Collections.Concurrent.ConcurrentBag<(string label, int code)>();
        var rc = RunParallel(files.Select(f => "--import-mod \"" + f + "\" --game \"" + gameRoot + "\"").ToList(),
                             files, L("转换"), JobsOrDefault(), codes);
        // builder-cli-003: only packages whose worker exited 0 go into the list (it used to be written unconditionally → the next run skipped them as "unchanged", keeping failures permanently green)
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (label, code) in codes)
        {
            if (code == 0) done.Add(label);
            else man.Remove(label);
        }
        foreach (var f in files)
        {
            if (!done.Contains(f)) continue;
            var fp = Fingerprint(f);
            if (fp != null) man[f] = fp;
        }
        try { Directory.CreateDirectory(Path.GetDirectoryName(manPath)!); File.WriteAllText(manPath, System.Text.Json.JsonSerializer.Serialize(man, Paths.Json)); } catch { }
        if (pluginOnly > 0)
        {
            Console.WriteLine(L("结果: {0} 个插件型包已跳过（需要宿主工程），其余 {1} 个已处理", pluginOnly, files.Count));
            return 1;
        }
        return rc;
    }

    /// <summary>builder-cli-015: the zip/ntlmod contains only mod.lua and no independently importable entry (mod.json / modding.xml / data.win)
    /// ⇒ a plugin-type Kristal mod; it cannot be converted into a standalone chapter/game mod on its own.</summary>
    private static bool IsPluginOnlyKristalPackage(string file)
    {
        try
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext != ".zip" && ext != ".ntlmod") return false;
            using var zip = System.IO.Compression.ZipFile.OpenRead(file);
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/').ToLowerInvariant()).ToList();
            if (!names.Any(n => n == "mod.lua" || n.EndsWith("/mod.lua"))) return false;
            return !names.Any(n => n == "mod.json" || n.EndsWith("/mod.json")
                                || n.EndsWith("modding.xml") || n == "data.win" || n.EndsWith("/data.win"));
        }
        catch { return false; }
    }

    /// <summary>Runs a group of commands in several child processes in parallel, printing the elapsed time of each item and the total.</summary>
    private static int RunParallel(List<string> argList, List<string> labels, string phase, int jobs,
        System.Collections.Concurrent.ConcurrentBag<(string label, int code)>? codeSink = null)
    {
        var exe = Environment.ProcessPath!;
        var results = new System.Collections.Concurrent.ConcurrentBag<(string label, int code, double sec)>();
        var total = System.Diagnostics.Stopwatch.StartNew();
        Console.WriteLine(L("并行{0}: {1} 项，并行度 {2}", phase, argList.Count, jobs));
        System.Threading.Tasks.Parallel.ForEach(
            Enumerable.Range(0, argList.Count),
            new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = jobs },
            idx =>
            {
                var w = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(exe)
                    {
                        Arguments = argList[idx],
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = Path.GetDirectoryName(exe)
                    };
                    using var pr = System.Diagnostics.Process.Start(psi)!;
                    var so = pr.StandardOutput.ReadToEnd();
                    var se = pr.StandardError.ReadToEnd();
                    pr.WaitForExit();
                    w.Stop();
                    results.Add((labels[idx], pr.ExitCode, w.Elapsed.TotalSeconds));
                    codeSink?.Add((labels[idx], pr.ExitCode));
                    if (pr.ExitCode != 0)
                    {
                        Console.WriteLine(L("  [失败] {0}（exit={1}）", labels[idx], pr.ExitCode) + (se.Length > 0 ? " " + se.Split('\n')[0] : ""));
                        // ⚠ The child process's stdout used to be discarded → a failed parallel deploy left only one line "[failed] chapter1",
                        //   hiding the real cause (measured: the only way to reproduce was to run that chapter alone). On failure, the last 12 lines + stderr are printed.
                        var tail = so.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
                        foreach (var ln in tail.Skip(Math.Max(0, tail.Length - 12)))
                            Console.WriteLine("      | " + ln);
                        if (se.Trim().Length > 0)
                            Console.WriteLine("      ! " + se.Trim().Replace("\n", "\n      ! "));
                    }
                }
                catch (Exception ex)
                {
                    w.Stop();
                    results.Add((labels[idx], 1, w.Elapsed.TotalSeconds));
                    codeSink?.Add((labels[idx], 1));
                    Console.WriteLine(L("  [异常] {0}: {1}", labels[idx], ex.Message));
                }
            });
        total.Stop();
        Console.WriteLine();
        foreach (var r in results.OrderByDescending(x => x.sec))
            Console.WriteLine($"  {(r.code == 0 ? "✓" : "✗")} {r.label,-12} {r.sec,6:N1}s");
        int bad = results.Count(r => r.code != 0);
        Console.WriteLine(L("{0}完成: {1}/{2} 成功，总用时 {3:N1}s（并行度 {4}）", phase, results.Count - bad, results.Count, total.Elapsed.TotalSeconds, jobs));
        return bad == 0 ? 0 : 1;
    }

    /// <summary>--extract &lt;archive&gt; &lt;target dir&gt;: extracts any format (zip/7z/rar/tar/gz).</summary>
    private static int ExtractCli(string archive, string outDir)
    {
        if (!File.Exists(archive)) { Console.WriteLine(L("找不到压缩包: ") + archive); return 1; }
        var dest = string.IsNullOrEmpty(outDir) ? Path.Combine(Path.GetDirectoryName(archive)!, Path.GetFileNameWithoutExtension(archive)) : outDir;
        Directory.CreateDirectory(dest);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int n;
        var ext = Path.GetExtension(archive).ToLowerInvariant();
        if (ext is ".zip" or ".ntlmod") { System.IO.Compression.ZipFile.ExtractToDirectory(archive, dest, true); n = Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length; }
        else n = ModdingImport.ExtractAny(archive, dest);
        sw.Stop();
        Console.WriteLine(L("✓ 解压 {0} 个文件 → {1}（{2:N1}s）", n, dest, sw.Elapsed.TotalSeconds));
        return 0;
    }

    /// <summary>--make-cjk-font: generates a Chinese font package (written to Neutraled/fonts by default, imported automatically during deployment).</summary>
    private static int MakeCjkFontCli(string gameRoot, string? outDir)
    {
        var root = Paths.NeutraledRoot(gameRoot);
        var ttf = CjkTtf;
        if (string.IsNullOrEmpty(ttf))
        {
            var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var cand in new[] { "simhei.ttf", "deng.ttf", "msyh.ttc", "simsun.ttc" })
            {
                var cp = Path.Combine(windir, "Fonts", cand);
                if (File.Exists(cp)) { ttf = cp; break; }
            }
        }
        if (string.IsNullOrEmpty(ttf) || !File.Exists(ttf))
        {
            Console.WriteLine(L("找不到中文字体，请用 --ttf <路径> 指定（例：C:\\Windows\\Fonts\\simhei.ttf）"));
            return 1;
        }
        var target = string.IsNullOrEmpty(outDir) ? Path.Combine(root, "fonts") : outDir;
        Console.WriteLine(L("生成中文字体包: {0} / {1}px / 字符集={2} → {3}", Path.GetFileName(ttf), CjkSize, CjkCharset, target));
        if (CjkCharset == "list") Console.WriteLine(L("  显式字表（--chars）: {0} 个字符", CjkChars.Length));
        if (!string.IsNullOrEmpty(CjkFromWin))
        {
            try
            {
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                var (g2, s2) = CjkFont.FromDataWin(target, CjkFromWin, CjkSourceFont, CjkName);
                sw2.Stop();
                Console.WriteLine(L("✓ 完成: 从 {0} 搬来 {1} 字形 / {2} 页，用时 {3:N1} 秒", Path.GetFileName(CjkFromWin), g2, s2, sw2.Elapsed.TotalSeconds));
                Console.WriteLine(L("  下一步：--deploy 会自动导入（Neutraled/fonts/*.json）"));
                return 0;
            }
            catch (Exception ex) { Console.WriteLine(L("搬字形失败: ") + ex.Message); return 1; }
        }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (glyphs, sheets) = CjkFont.Make(target, ttf, CjkSize, CjkCharset, CjkName, root, CjkChars);
            sw.Stop();
            Console.WriteLine(L("✓ 完成: {0} 字形 / {1} 张 sheet，用时 {2:N1} 秒", glyphs, sheets, sw.Elapsed.TotalSeconds));
            Console.WriteLine(L("  下一步：--deploy 会自动导入（Neutraled/fonts/*.json）"));
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(L("生成失败: ") + ex.Message); return 1; }
    }

    private static void InstallExternalChapters(List<ModEntry> mods)
    {
        foreach (var m in mods)
        {
            var ext = m.KristalExternal;
            if (ext == null || string.IsNullOrEmpty(ext.Exe) || string.IsNullOrEmpty(ext.Project)) continue;
            var src = Path.Combine(m.Dir, ext.Project.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(src))
            {
                Console.WriteLine(L("  [警告] 外部章节 {0}: 保留的项目目录不存在 {1}", m.Name, src));
                continue;
            }
            var name = string.IsNullOrEmpty(ext.ModName) ? Mods.Sanitize(m.Name) : ext.ModName;
            var dst = Path.Combine(ext.EngineMods, name);
            try
            {
                CopyTree(src, dst);
                Console.WriteLine(L("  [外部章节] {0} → {1}", m.Name, dst));
            }
            catch (Exception ex) { Console.WriteLine(L("  [警告] 外部章节 {0} 安装失败: {1}", m.Name, ex.Message)); }
        }
    }

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        int copied = 0, skipped = 0;
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, f);
            var o = Path.Combine(dst, rel);
            // Incremental: same size + same modification time counts as unchanged, so the copy is skipped.
            // (An external chapter's project files are copied on every deployment, and 99% of the 350+ files are unchanged)
            try
            {
                var fi = new FileInfo(f);
                var oi = new FileInfo(o);
                if (oi.Exists && oi.Length == fi.Length &&
                    oi.LastWriteTimeUtc == fi.LastWriteTimeUtc) { skipped++; continue; }
            }
            catch { }
            Directory.CreateDirectory(Path.GetDirectoryName(o)!);
            File.Copy(f, o, true);
            copied++;
        }
        if (skipped > 0) Console.WriteLine(L("    外部章节增量复制: 更新 {0} / 未变跳过 {1}", copied, skipped));
    }

    /// <summary>Only reports conflicts without deploying (CI / GUI friendly): exit code 0 = no conflicts, 2 = at least one Error-level conflict.</summary>
    private static int ConflictsCli(string gameRoot, string chapter)
    {
        var mods = Mods.ScanMods(Paths.ModsRoot(gameRoot), chapter);
        mods = Mods.SortByDependencies(mods);
        Console.WriteLine(L("===== 冲突报告（{0}，{1} 个启用的 mod）=====", chapter, mods.Count));
        var report = Conflicts.Analyze(mods);
        Conflicts.PrintReport(report);
        var outPath = Path.Combine(Paths.NeutraledRoot(gameRoot), "conflicts.json");
        Conflicts.WriteJson(report, outPath);
        Console.WriteLine(L("  已写出: {0}", outPath));
        Console.WriteLine(L("  退出码约定: 0=无冲突 / 2=有 {0} 个 Error 级冲突", report.ErrorCount));
        return report.ErrorCount > 0 ? 2 : 0;
    }

    /// <summary>--export-shaders &lt;data.win&gt; &lt;mod chapter dir&gt; [--base &lt;baseline&gt;]
    /// Exports shaders as a resource pack (written to &lt;mod chapter dir&gt;/shaders/&lt;name&gt;.json).
    /// ★ Shaders are the only resource with "neither a resource-pack channel nor code alone": without them, filter-style mods fail silently
    ///   (asset_get_index returns -1 and the log says not a word). That is exactly how percentage [color] failed.</summary>
    private static int ExportShaders(string win, string outDir, string? baseWin)
    {
        if (!File.Exists(win)) { Console.WriteLine(L("  [错误] 找不到 {0}", win)); return 1; }
        UndertaleData? baseline = null;
        if (!string.IsNullOrEmpty(baseWin))
        {
            if (File.Exists(baseWin)) baseline = Injector.Load(baseWin);
            else Console.WriteLine(L("  [警告] 基线不存在: {0}（改为全量导出）", baseWin));
        }
        Console.WriteLine(L("===== 着色器资源包导出 =====\n  源  : {0}\n  输出: {1}\n  基线: {2}", win, outDir,
            baseline != null ? baseWin! : L("（无 → 全量导出）")));
        var src = Injector.Load(win);
        var n = ShaderPack.Export(src, baseline, outDir);
        // The return value is "number exported" and must **not** be used as an exit code (dozens of items get truncated to 1 and scripts misread it as failure)
        if (n < 0) { Console.WriteLine(L("  [错误] 导出失败")); return 1; }
        Console.WriteLine(L("  导出着色器: {0} 个", n));
        return 0;
    }

    /// <summary>Exports resource packs (sprites/sounds/fonts) into the mod directory, to be overlaid on any base.</summary>
    private static int ExportPacks(string gameRoot, string win, string chapter, bool chapterExplicit,
        string? name, string? author, string? outDir, string? baseWin)
    {
        var ch = chapterExplicit ? chapter : (DiffLayer.InferChapterFromPath(win) ?? chapter);
        var baseline = baseWin ?? Paths.BackupDataWin(gameRoot, ch);
        var dir = outDir;
        if (string.IsNullOrEmpty(dir))
        {
            var n = string.IsNullOrWhiteSpace(name) ? new DirectoryInfo(Path.GetDirectoryName(win)!).Name : name!;
            var id = string.IsNullOrWhiteSpace(author) ? "converted" : author!;
            dir = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods", DeltaImport.Sanitize(n), DeltaImport.Sanitize(id), ch);
        }
        Console.WriteLine(L("===== 资源包导出 =====\n  章节: {0}\n  输出: {1}", ch, dir));
        Console.WriteLine(L("  基线: ") + (File.Exists(baseline) ? baseline + L("（差异导出）") : L("（无 → 全量导出）")));
        var exported = PackExport.Export(win, File.Exists(baseline) ? baseline : null, dir, true, true, true);
        // The return value is "number of exported resources" and must **not** be used as a process exit code (2001 gets truncated to 1 and scripts misread it as failure)
        if (exported < 0) { Console.WriteLine(L("  [错误] 导出失败")); return 1; }
        Console.WriteLine(L("  导出资源总数: {0}", exported));
        return 0;
    }

    private static readonly string[] AllChapters = { "chapter1", "chapter2", "chapter3", "chapter4", "chapter5", "root" };

    /// <summary>All mods scanned / the registry generated by the most recent main deployment (used by timeline deployment).</summary>
    /// <summary>Diagnostic switch: when true, the save name is not changed (for comparison testing).</summary>
    public static bool DisableSaveRename = false;

    /// <summary>--base-mod &lt;id&gt;: a chapter can have only one full-package data.win base; this picks which mod is the base.</summary>
    public static string? BaseModId = null;

    private static List<ModEntry> LastAllMods = new();
    private static List<ChapterEntry> LastRegistry = new();

    private static int DeployAll(string gameRoot, string chapter)
    {
        // ★ Before deploying, repair the "dangling save junction": while it dangles the game runtime directory is entirely unwritable (not even dr-api.log),
        //   so the symptom looks like a broken mod. Only **empty directories** are recreated; no existing save is touched.
        RepairSaveLinks(gameRoot);

        // ★ After installing/updating, also confirm the "watch process" is running: external chapters (Kristal etc.) have **no** built-in function
        //   to start a process from inside the game (url_open / os_start_process do not exist at all in this runtime), so only the watch process can
        //   consume launch-request.json. Once deployment is done it is already running → players can later launch the game directly from Steam and still enter external chapters.
        //   When there are no external chapters (with an exe configured) it does nothing and does not waste a resident process.
        WatchAutostart.EnsureWatcherIfNeeded(gameRoot);

        if (!chapter.Equals("all", StringComparison.OrdinalIgnoreCase))
            return Deploy(gameRoot, chapter);

        int rc = 0, ok = 0;
        foreach (var ch in AllChapters)
        {
            Console.WriteLine(L("===== 部署 {0} =====", ch));
            try { if (Deploy(gameRoot, ch) == 0) ok++; else rc = 1; }
            catch (Exception ex) { Console.WriteLine(L("[错误] {0}: {1}", ch, ex.Message)); rc = 1; }
        }
        Console.WriteLine(L("===== 全部完成: {0}/{1} 章成功 =====", ok, AllChapters.Length));
        return rc;
    }

    /// <summary>Task 34: with a known-good signature the deploy is skipped, so a temp file left behind by a killed process would never be swept. Only the exact product temp file is touched.</summary>
    private static void TryDeleteStaleTmp(string win)
    {
        var tmp = win + Injector.TmpSuffix;
        try
        {
            if (!File.Exists(tmp)) return;
            File.Delete(tmp);
            Console.WriteLine(L("  [清理] 删除上次部署中断留下的临时文件: {0}", tmp));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 删除上次部署的临时文件失败: {0}", ex.Message)); }
    }

    private static int RestoreChapter(string gameRoot, string chapter, bool dryRun = false)
    {
        var win = Paths.ChapterDataWin(gameRoot, chapter);

        // Before restoring, confirm that the copy used for the restore is the original: restoring from a backup polluted by products = freezing the mod into the baseline.
        var brep = Baseline.Evaluate(gameRoot, chapter);
        string backup;
        switch (brep.State)
        {
            case Baseline.SlotState.Ok:
            case Baseline.SlotState.EstablishAgreement:
                // The baseline is not registered, but the two copies agree (Evaluate already guarantees identical content)
                backup = brep.PrimaryExists ? brep.PrimaryPath : brep.MirrorPath;
                break;
            case Baseline.SlotState.AutoHeal:
                // Only the side that agrees with the ledger is trustworthy
                backup = brep.PrimaryFp == brep.ExpectedFp ? brep.PrimaryPath : brep.MirrorPath;
                break;
            default:
                Console.WriteLine(L("[错误] 原版备份未通过校验，拒绝还原: {0}", brep.Detail));
                Console.WriteLine(L("       先修：--verify-backup（查看）/ --repair-backup --yes（修复）"));
                return 3;
        }
        if (!File.Exists(backup)) { Console.WriteLine(L("[错误] 缺少原版备份: {0}", backup)); return 1; }

        // ★ Equality must compare **content hashes**: the old implementation compared only file lengths, so "a modified file of the same length N" was always judged
        //   "identical to the original (skip)" and same-size changes could never be restored (A3 audit F08 / P0).
        bool same = false;
        if (File.Exists(win))
        {
            var a = Baseline.Sha256Of(win);
            var b = Baseline.Sha256Of(backup);
            same = a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        // C4 P1-4: --dry-run only simulates (same semantics as --restore-session --dry-run) and touches no file
        if (dryRun)
        {
            Console.WriteLine(same
                ? L("[预演] {0}: data.win 与原版一致（内容哈希相同，无需还原）", chapter)
                : L("[预演] {0}: 将还原 data.win <- {1}（不写盘）", chapter, backup));
            var fb = Path.Combine(Paths.NeutraledRoot(gameRoot), ".backup_files", chapter);
            var fbFiles = Directory.Exists(fb) ? Directory.GetFiles(fb, "*", SearchOption.AllDirectories).Length : 0;
            if (fbFiles > 0) Console.WriteLine(L("[预演] {0}: 将还原 {1} 个外部文件", chapter, fbFiles));
            var lst = Path.Combine(Paths.ChapterDir(gameRoot, chapter), "Neutraled", "mods.json");
            var scp = Path.Combine(Paths.ChapterDir(gameRoot, chapter), "Neutraled", "scope.json");
            if (File.Exists(lst) || File.Exists(scp)) Console.WriteLine(L("[预演] {0}: 将删除运行时清单 mods.json / scope.json", chapter));
            return 0;
        }

        if (!same)
        {
            // Task 54: a locked live or a permission problem used to escape as an unhandled IOException, so the console got a
            // .NET stack trace instead of the failed step. Fail here with the file that could not be written; the signature and
            // the deploy session are untouched, so the user can close whatever holds the file and retry.
            try
            {
                // C2: a restore overwrites live, so a live modified externally is archived first (invariant I5)
                LiveEdits.ArchiveIfEdited(gameRoot, chapter, win, "restore");
                File.Copy(backup, win, true);
                // The backup is read-only, and File.Copy carries the read-only attribute over to live ⇒ restored game files become read-only,
                // so editors / the next deployment must clear the attribute first. The restored live must be writable.
                try { File.SetAttributes(win, FileAttributes.Normal); } catch { }
            }
            catch (Exception ex)
            {
                Console.WriteLine(L("[错误] 还原 data.win 失败: {0}（{1}）", win, ex.Message));
                Console.WriteLine(L("       常见原因：游戏或编辑器仍占用该文件（先退出 DELTARUNE / 关闭编辑器）、文件只读、或没有写入权限；处理好后重试即可"));
                return 3;
            }
            Console.WriteLine(L("已恢复原版 data.win <- {0}", backup));
        }
        else Console.WriteLine(L("data.win 与原版一致（内容哈希相同，跳过）"));

        // Restore the external files that were overwritten
        var filesBackupRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), ".backup_files", chapter);
        int restored = 0;
        if (Directory.Exists(filesBackupRoot))
        {
            var chapterDir = Paths.ChapterDir(gameRoot, chapter);
            foreach (var f in Directory.GetFiles(filesBackupRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(filesBackupRoot, f);
                var target = Path.Combine(chapterDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // ★ Race in parallel deployment: root and the per-chapter workers write the same files/ overlay at the same time
                //   (measured: chapter2_windows/lang/lang_en.json was held by another worker:
                //    "The process cannot access the file ... because it is being used by another process",
                //    this made the whole root deployment fail, 5/6) → retry with backoff when the target is busy, using the same strategy as Paths.SafeWrite.
                for (var _try = 0; ; _try++)
                {
                    try { File.Copy(f, target, true); break; }
                    catch (IOException) when (_try < 6) { System.Threading.Thread.Sleep(120 * (_try + 1)); }
                }
                restored++;
            }
            if (restored > 0) Console.WriteLine(L("已还原 {0} 个外部文件", restored));
        }

        var list = Path.Combine(Paths.ChapterDir(gameRoot, chapter), "Neutraled", "mods.json");
        if (File.Exists(list)) { File.Delete(list); Console.WriteLine(L("已删除运行时清单 mods.json")); }
        var scope = Path.Combine(Paths.ChapterDir(gameRoot, chapter), "Neutraled", "scope.json");
        if (File.Exists(scope)) { File.Delete(scope); Console.WriteLine(L("已删除产物作用域清单 scope.json")); }

        // ★ Restore must also clear the deployment signature (.ntl-deploy-<chapter>.sig): it records "the fingerprint of the products last written".
        //   Restoring used to delete only mods.json/scope.json, leaving the signature behind ⇒ a ledger entry claiming "deployed here" stayed on disk,
        //   contradicting what RestoreChapter prints, "back to the undeployed state"; --deploy-state falls back to content fingerprints and does not misreport,
        //   but any script or person deciding deployment state from the presence of a .sig is misled. Measured 2026-11-11: after all 6 chapters were restored to the originals,
        //   all 6 .sig files were still there (chapter1 recorded an old product of 17041676 bytes while live was only 13072876).
        var sigFile = Path.Combine(Path.GetDirectoryName(win) ?? ".", ".ntl-deploy-" + chapter + ".sig");
        if (File.Exists(sigFile))
        {
            try { File.Delete(sigFile); Console.WriteLine(L("已删除部署签名 .ntl-deploy-{0}.sig", chapter)); }
            catch (Exception ex) { Console.WriteLine(L("[警告] 删除部署签名失败（不影响还原结果）: {0}", ex.Message)); }
        }

        Console.WriteLine(L("恢复完成 ✓ {0} 已回到未部署状态", chapter));
        return 0;
    }

    /// <summary>Target dispatch for --restore-chapter / --restore-session: a single chapter goes to RestoreChapter, all restores slot by slot (C4 P0-3).
    /// UX-25: with json=true, stdout emits only one JSON object (all step-by-step text is suppressed), for the GUI to JsonDocument.Parse directly.</summary>
    internal static int RestoreTarget(string gameRoot, string chapter, bool dryRun = false, bool json = false)
    {
        if (json)
        {
            var targets = chapter.Equals("all", StringComparison.OrdinalIgnoreCase)
                ? new List<string>(AllChapters)
                : new List<string> { chapter };
            var restored = new List<string>();
            var failed = new List<object>();
            foreach (var ch in targets)
            {
                var sw = new StringWriter();
                var oldOut = Console.Out;
                int one;
                try { Console.SetOut(sw); one = RestoreChapter(gameRoot, ch, dryRun); }
                catch (Exception ex)
                {
                    // Task 54: stdout is the buffer here; write through Console so the reason lands in the JSON "message"
                    // field instead of throwing the whole payload away.
                    Console.WriteLine(L("[错误] 还原 {0} 失败: {1}", ch, ex.Message));
                    one = 3;
                }
                finally { Console.SetOut(oldOut); }
                if (one == 0) restored.Add(ch);
                else
                {
                    // Task 54: prefer the line that actually states the error over the last hint line
                    // (the write failure prints "[错误] ..." followed by a "常见原因" hint).
                    var allLines = sw.ToString().Replace("\r\n", "\n").Split('\n')
                        .Where(l => l.Trim().Length > 0).ToList();
                    var detail = allLines.LastOrDefault(l => l.TrimStart().StartsWith("[错误]") || l.TrimStart().StartsWith("[Error]"))
                        ?? allLines.LastOrDefault() ?? "";
                    failed.Add(new { chapter = ch, message = detail.Trim() });
                }
            }
            var payload = new { ok = failed.Count == 0, target = chapter, dryRun, restored, failed };
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(payload,
                new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true }));
            return failed.Count == 0 ? 0 : 1;
        }

        if (!chapter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            // Task 54: last-resort guard, so a failure below RestoreChapter's own write step (external files, signature
            // removal) still ends with a readable line instead of a stack trace.
            try { return RestoreChapter(gameRoot, chapter, dryRun); }
            catch (Exception ex)
            {
                Console.WriteLine(L("[错误] 还原 {0} 失败: {1}", chapter, ex.Message));
                return 3;
            }
        }

        int rc = 0, ok = 0;
        var suffix = dryRun ? L("（预演，不写盘）") : "";
        // Task 55: a partially failed batch used to end with only the count, so the failed chapters and their
        // reasons were lost in the per-chapter scrollback. Collect them and repeat a one-line summary at the end.
        var failures = new List<(string Chapter, string Reason)>();
        foreach (var ch in AllChapters)
        {
            Console.WriteLine(L("===== 还原 {0} =====", ch) + suffix);
            try
            {
                if (RestoreChapter(gameRoot, ch, dryRun) == 0) ok++;
                else { rc = 1; failures.Add((ch, L("命令返回失败（原因见上方日志）"))); }
            }
            catch (Exception ex)
            {
                Console.WriteLine(L("[错误] 还原 {0} 失败: {1}", ch, ex.Message));
                rc = 1;
                failures.Add((ch, ex.Message));
            }
        }
        Console.WriteLine(L("===== 还原完成: {0}/{1} 章成功 =====", ok, AllChapters.Length) + suffix);
        if (failures.Count > 0)
        {
            Console.WriteLine(L("[失败] {0} 章没有还原: {1}", failures.Count,
                string.Join("、", failures.Select(f => f.Chapter + "（" + ShortJoin(f.Reason) + "）"))));
            Console.WriteLine(L("       常见原因：游戏或编辑器仍占用 data.win、原版备份缺失或校验未通过、没有写入权限；处理好后可只重跑失败的那一章"));
            Console.WriteLine(dryRun
                ? L("       这次是预演，没有写盘；去掉 --dry-run 重跑会真正还原")
                : L("       例: --restore-chapter chapter2（或 --restore-chapter all 再跑一遍）"));
        }
        return rc;
    }

    /// <summary>C4 P1-4: the unified entry point for --baseline verify|repair|restore|status.
    /// The old switches (--verify-backup / --repair-backup / --restore-chapter) are kept as aliases with identical behavior.</summary>
    private static int BaselineSub(string gameRoot, string sub, string chapter, bool chapterExplicit, string from, bool dryRun, bool json)
    {
        var target = chapterExplicit ? chapter : "all";
        switch (sub.ToLowerInvariant())
        {
            case "status":
                return BackupStatus.Cli(gameRoot, json);
            case "verify":
                return Baseline.VerifyCli(gameRoot, target, json);
            case "repair":
                return Baseline.RepairCli(gameRoot, target, from, Yes);
            case "restore":
                return RestoreTarget(gameRoot, chapterExplicit ? chapter : "root", dryRun, json);
            default:
                Console.WriteLine(L("[错误] --baseline 需要子命令: verify|repair|restore|status（收到: {0}）", sub));
                Console.WriteLine(L("       例: --baseline status --json / --baseline verify / --baseline restore --chapter chapter2 --dry-run"));
                return 2;
        }
    }

    /// <summary>Targets allowed in a deployment session: root / all / chapter1..chapter9. other → skipped (dirty data is never written to disk).</summary>
    internal static bool IsValidSessionTarget(string chapter)
    {
        if (chapter.Equals("root", StringComparison.OrdinalIgnoreCase)) return true;
        if (chapter.Equals("all", StringComparison.OrdinalIgnoreCase)) return true;
        if (!chapter.StartsWith("chapter", StringComparison.OrdinalIgnoreCase)) return false;
        return int.TryParse(chapter.Substring(7), out var n) && n >= 1 && n <= 9;
    }

    private static int SpriteInfo(string gameRoot, string chapter, string name)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        var s = data.Sprites.FirstOrDefault(x => x.Name?.Content == name);
        if (s == null) { Console.WriteLine(L("未找到精灵: ") + name); return 1; }
        Console.WriteLine(L("{0}: {1}x{2}  帧={3}  原点=({4},{5})  ", name, s.Width, s.Height, s.Textures.Count, s.OriginX, s.OriginY) +
                          L("边距 L{0} R{1} T{2} B{3}  ", s.MarginLeft, s.MarginRight, s.MarginTop, s.MarginBottom) +
                          L("bbox={0} sep={1} 掩码字节={2}", s.BBoxMode, s.SepMasks, s.CollisionMasks?.Count ?? -1));
        return 0;
    }

    /// <summary>Unified list filtering (builder-cli-010): "*" = everything; a pattern containing * is matched as a wildcard (prefix/suffix/infix); otherwise a case-insensitive substring.
    /// Previously --list/--listsprites only accepted substrings (--list * was silently empty), while --listobjs/--listrooms special-cased "*" — two different semantics.</summary>
    private static bool MatchFilter(string name, string filter)
    {
        if (filter == "*") return true;
        if (filter.IndexOf('*') < 0) return name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        int pos = 0;
        foreach (var part in filter.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = name.IndexOf(part, pos, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            pos = at + part.Length;
        }
        return true;
    }

    private static int ListSprites(string gameRoot, string chapter, string filter)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        int n = 0;
        foreach (var s in data.Sprites.Where(s => MatchFilter(s.Name?.Content ?? "", filter)))
        {
            Console.WriteLine(L("{0}  {1}x{2}  帧={3}", s.Name?.Content, s.Width, s.Height, s.Textures.Count));
            if (++n >= 60) break;
        }
        Console.WriteLine(L("共 {0} 个匹配（模式: {1}）", n, filter) + (n >= 60 ? L("（仅显示前 60 条）") : ""));
        return 0;
    }

    private static int Dump(string gameRoot, string chapter, string codeNames)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        foreach (var codeName in codeNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Console.WriteLine($"===== {codeName} =====");
            try { Console.WriteLine(Injector.Decompile(data, codeName)); }
            catch (Exception ex) { Console.WriteLine(L("[dump 失败] ") + ex.Message); }
        }
        return 0;
    }

    private static int ListCodes(string gameRoot, string chapter, string filter)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        int n = 0;
        foreach (var c in data.Code.Where(c => MatchFilter(c.Name?.Content ?? "", filter)))
        {
            Console.WriteLine(c.Name?.Content);
            if (++n >= 60) break;
        }
        Console.WriteLine(L("共 {0} 个匹配（模式: {1}）", n, filter) + (n >= 60 ? L("（仅显示前 60 条）") : ""));
        return 0;
    }

    /// <summary>Packs a mod directory into a distributable file (.ntlmod = zip).</summary>
    private static int Pack(string gameRoot, string modName, string? author, string chapter, string? outPath)
    {
        var modsRoot = Paths.ModsRoot(gameRoot);
        string? modDir = null;

        if (!string.IsNullOrEmpty(author))
        {
            var d = Path.Combine(modsRoot, modName, author, chapter);
            if (Directory.Exists(d)) modDir = d;
        }
        if (modDir == null)
        {
            var byName = Path.Combine(modsRoot, modName);
            if (Directory.Exists(byName))
            {
                foreach (var authorDir in Directory.GetDirectories(byName))
                {
                    var d = Path.Combine(authorDir, chapter);
                    if (Directory.Exists(d)) { modDir = d; break; }
                }
                if (modDir == null && File.Exists(Path.Combine(byName, "mod.json"))) modDir = byName;
            }
        }
        if (modDir == null || !Directory.Exists(modDir))
        {
            Console.WriteLine(L("[错误] 找不到 mod: {0}（章节 {1}，作者 {2}）", modName, chapter, author ?? L("任意")));
            return 1;
        }

        var outFile = outPath ?? Path.Combine(Paths.DistRoot(gameRoot), $"{modName}-{chapter}.ntlmod");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        if (File.Exists(outFile)) File.Delete(outFile);

        System.IO.Compression.ZipFile.CreateFromDirectory(
            modDir, outFile, System.IO.Compression.CompressionLevel.Optimal, false);

        var mb = new FileInfo(outFile).Length / 1024.0 / 1024.0;
        Console.WriteLine(L("已打包: {0}  ({1:F1} MB)", outFile, mb));
        Console.WriteLine(L("  分发方式：把该文件放到 mods/<mod_name>/ 下即可被自动识别（无需解压）"));
        return 0;
    }

    /// <summary>Deterministic short hash (identical across processes/machines).</summary>
    private static string StableHash(string s)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        var bytes = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s ?? ""));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();   // 8 hex characters
    }

    /// <summary>Parses "chapter4" / "4" into a chapter number.</summary>
    private static int ChapterNum(string chapter)
    {
        var digits = new string(chapter.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : 4;
    }

    /// <summary>Prints every GeneralInfo field (to confirm what determines the save path).</summary>
    private static int GameInfo(string gameRoot, string chapter)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        var g = data.GeneralInfo;
        Console.WriteLine($"FileName        = {g.FileName?.Content}");
        Console.WriteLine($"Config          = {g.Config?.Content}");
        Console.WriteLine($"GameID          = {g.GameID}");
        Console.WriteLine($"Name            = {g.Name?.Content}");
        Console.WriteLine($"DisplayName     = {g.DisplayName?.Content}");
        Console.WriteLine($"Major.Minor.Rel = {g.Major}.{g.Minor}.{g.Release}.{g.Build}");
        Console.WriteLine($"BytecodeVersion = {g.BytecodeVersion}");
        Console.WriteLine($"DefaultWindowW/H= {g.DefaultWindowWidth}x{g.DefaultWindowHeight}");
        return 0;
    }

    /// <summary>Lists the room table (index and name). filter "*" lists everything.</summary>
    private static int ListRooms(string gameRoot, string chapter, string filter)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        int n = 0;
        for (int i = 0; i < data.Rooms.Count; i++)
        {
            var name = data.Rooms[i].Name?.Content ?? "";
            if (!MatchFilter(name, filter)) continue;
            Console.WriteLine($"{i}\t{name}");
            if (++n >= 300) { Console.WriteLine(L("...(截断)")); break; }
        }
        Console.WriteLine(L("共 {0} 个匹配（总房间数 {1}；模式: {2}）", n, data.Rooms.Count, filter));
        return 0;
    }

    /// <summary>Lists the object table (the index is the number used in instance_create). filter "*" lists everything.</summary>
    private static int ListObjects(string gameRoot, string chapter, string filter)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        int n = 0;
        for (int i = 0; i < data.GameObjects.Count; i++)
        {
            var name = data.GameObjects[i].Name?.Content ?? "";
            if (!MatchFilter(name, filter)) continue;
            Console.WriteLine($"{i}\t{name}");
            if (++n >= 200) { Console.WriteLine(L("...(截断)")); break; }
        }
        Console.WriteLine(L("共 {0} 个匹配（模式: {1}）", n, filter));
        return 0;
    }

    /// <summary>Searches code objects that reference a function name or string constant (instruction level, fast).</summary>
    private static int FindRefs(string gameRoot, string chapter, string pattern)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        int n = 0;
        foreach (var code in data.Code)
        {
            bool hit = false;
            foreach (var ins in code.Instructions)
            {
                var fn = ins.ValueFunction?.Name?.Content;
                if (fn != null && fn.Contains(pattern, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                var s = ins.ValueString?.Resource?.Content;
                if (s != null && s.Contains(pattern, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
            }
            if (hit)
            {
                Console.WriteLine(code.Name?.Content);
                if (++n >= 40) { Console.WriteLine(L("... (截断)")); break; }
            }
        }
        Console.WriteLine(L("共 {0} 个匹配", n));
        return 0;
    }

    private static int ShowVersion(string gameRoot, string chapter)
    {
        var ntl = Paths.NeutraledRoot(gameRoot);
        var apiDir = Path.Combine(ntl, "api");
        int scripts = Directory.Exists(apiDir) ? Directory.GetFiles(apiDir, "*.gml").Length : 0;

        // Neutraled's own version (also printable when the release package has no game directory)
        Console.WriteLine($"Neutraled {Paths.ProductVersion()}" + L("  （API {0}）", Paths.ApiVersion()) + (scripts > 0 ? L("  （{0} 个 api 脚本）", scripts) : ""));
        if (!File.Exists(Path.Combine(gameRoot, "DELTARUNE.exe")))
        {
            Console.WriteLine(L("  未检测到游戏目录：可用 --game \"<游戏目录>\" 指定后再查看游戏版本"));
            return 0;
        }

        foreach (var (ch, path) in new[]
        {
            (L("原版(backup)"), Paths.BackupDataWin(gameRoot, chapter)),
            (L("当前部署"), Paths.ChapterDataWin(gameRoot, chapter))
        })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var data = Injector.Load(path);
                var g = data.GeneralInfo;
                Console.WriteLine(L("{0}: 版本 {1}.{2}.{3}.{4}  ", ch, g.Major, g.Minor, g.Release, g.Build) +
                                  L("(bytecode {0}, 文件名 {1})  ", g.BytecodeVersion, g.FileName?.Content) +
                                  $"{new FileInfo(path).Length / 1024 / 1024} MB");
            }
            catch (Exception ex) { Console.WriteLine(L("{0}: 读取失败 {1}", ch, ex.Message)); }
        }
        return 0;
    }

    private static int Info(string gameRoot, string chapter)
    {
        var win = Paths.ChapterDataWin(gameRoot, chapter);
        if (!File.Exists(win)) { Console.WriteLine(L("找不到 {0}", win)); return 1; }
        var data = Injector.Load(win);
        Console.WriteLine($"  {win}");
        Console.WriteLine(L("  对象={0} 代码={1} 精灵={2} 脚本={3}", data.GameObjects.Count, data.Code.Count, data.Sprites.Count, data.Scripts.Count));
        return 0;
    }

    /// <summary>Deploys one chapter.
    /// outDirOverride: output directory (used by parallel-timeline chapters; defaults to writing back into the original chapter directory).
    /// modsOverride: use only the given subset of mods (defaults to scanning by chapter).
    /// runtimeChapterOverride: the chapter the **runtime files** (lang/, audiogroup1.dat, options.ini…) are taken from.
    ///   A timeline product's data.win lineage may differ from the chapter declared in mod.json (e.g. a chapter-1 lineage product declared as chapter4),
    ///   and copying the declared chapter blindly would bring over a mismatched lang/ → Code Error on the first screen at launch (see TimelineRuntime).</summary>
    private static int Deploy(string gameRoot, string chapter, string? outDirOverride = null,
        List<ModEntry>? modsOverride = null, string? baseWinOverride = null, string? saveNameOverride = null,
        string? runtimeChapterOverride = null)
    {
        LastDeploySkipped = false;
        PluginBoot(gameRoot);
        var deployVeto = PluginFire(PluginHooks.BeforeDeploy, new { chapter });
        if (deployVeto != 0) return deployVeto;                       // A plugin vetoes deployment: return its code as-is
        var srcWin = Paths.ChapterDataWin(gameRoot, chapter);
        var backup = Paths.BackupDataWin(gameRoot, chapter);
        var neutraled = Paths.NeutraledRoot(gameRoot);
        var apiDir = Path.Combine(neutraled, "api");
        var modsRoot = Path.Combine(neutraled, "mods");

        string win;
        if (outDirOverride != null)
        {
            Directory.CreateDirectory(outDirOverride);
            win = Path.Combine(outDirOverride, "data.win");
            Console.WriteLine(L("[输出] 平行时间线产物 -> {0}", win));

            // Copy the runtime files of the source chapter directory (audio groups / external audio / options.ini etc.)
            // otherwise the new chapter directory misses these files and the game shows a black screen right at launch
            // ★ Runtime files are taken from the **lineage chapter**, not from the chapter declared in mod.json (see TimelineRuntime)
            var srcDir = Paths.ChapterDir(gameRoot, runtimeChapterOverride ?? chapter);
            int copied = 0;
            foreach (var f in Directory.GetFiles(srcDir))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("data.win", StringComparison.OrdinalIgnoreCase)) continue;
                // ★ The builder's own ledger files (.ntl-deploy-<chapter>.sig etc.) are **not runtime files** and must never be copied along:
                //   their name is based only on the source chapter (e.g. a timeline using chapter4 as the base → .ntl-deploy-chapter4.sig in the source directory),
                //   copying it over would **overwrite the timeline's own signature**, so every round the timeline compares "the source chapter's signature" with its own → it always thinks the content changed
                //   and always rebuilds (measured: a single-chapter --force on chapter1 takes 58.8s, of which the 3 timelines' 31.4s is all wasted effort; --deploy-all doubles it the same way).
                if (name.StartsWith(".ntl-", StringComparison.Ordinal)) continue;
                try { File.Copy(f, Path.Combine(outDirOverride, name), true); copied++; } catch { }
            }
            foreach (var d in Directory.GetDirectories(srcDir))
            {
                var dn = Path.GetFileName(d);
                if (dn.Equals("Neutraled", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(f).StartsWith(".ntl-", StringComparison.Ordinal)) continue;   // Ledger files, same as above
                    var rel = Path.GetRelativePath(srcDir, f);
                    var dst = Path.Combine(outDirOverride, rel);
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Copy(f, dst, true);
                        copied++;
                    }
                    catch { }
                }
            }
            if (copied > 0) Console.WriteLine(L("  运行时文件复制: {0} 个", copied));
        }
        else win = srcWin;

        if (!Directory.Exists(apiDir))
        {
            // ★ Task 30: a missing api directory used to surface as DirectoryNotFoundException plus a full .NET stack trace
            //   from deep inside Injector.InjectCore. This is an incomplete installation, so say that instead.
            Console.WriteLine(L("[错误] 找不到 API 目录: {0}（安装不完整，请重新解压安装包）", apiDir));
            return 1;
        }
        if (!File.Exists(srcWin)) { Console.WriteLine(L("找不到 {0}", srcWin)); return 1; }

        // Task 45: while DELTARUNE runs it keeps the live data.win open, so the injector's write retried eight times and then
        // surfaced "Access to the path is denied" from inside the write — which reads like a permissions problem. Name the
        // real cause before anything is written. Out-of-tree timeline products are not the game's file, so they are exempt.
        if (outDirOverride == null && DeploySession.GameRunning())
        {
            Console.WriteLine(L("[错误] 游戏正在运行（DELTARUNE）；请先退出游戏再部署（否则 data.win 被占用，写入会失败或只写一半）"));
            return 1;
        }

        PhaseTimer.Reset();
        // 0) Update detection (before writing to disk): on a game update / full-package base drift it **only warns**, unless the user explicitly passes --yes.
        //    Only the outermost deployment does this: workers get --no-update-check forwarded by the parent, otherwise parallel processes would fight over backup.
        if (!NoUpdateCheck && outDirOverride == null && !UpdateGateDone)
        {
            UpdateGateDone = true;
            if (!GameUpdate.Gate(gameRoot, Yes, "deploy")) return 2;
        }

        // 1) Original baseline (backup): read-only and allowed to be only the "verified original".
        //    ★ The old implementation only checked File.Exists(backup): if it did not exist, srcWin was copied over.
        //      But srcWin may already be a deployment product → in effect **fabricating a dirty backup out of thin air**; worse, backup is also
        //      the runtime base of this function (Injector.Load(basePath)) and the source of --restore-chapter, so once it is polluted
        //      every later read/write freezes the mod in as the original (the shape of the 2026-10-31 backup\chapter2 incident).
        //    Now: run the Baseline check/registration first and abort immediately on failure (no product is written at all).
        if (outDirOverride == null)
        {
            if (!Baseline.PrepareForDeploy(gameRoot, chapter)) return 3;
            Console.WriteLine(L("[1/5] 原版基线校验通过 -> {0}", backup));
        }
        else
        {
            // Timeline/sandbox products: never write backup and never register a baseline (invariant I7), but they must read a trustworthy original base
            var brep = Baseline.Evaluate(gameRoot, chapter);
            if (!brep.IsHealthy && brep.State != Baseline.SlotState.EstablishAgreement)
            {
                Console.WriteLine(L("[错误] {0} 的原版备份不可用（时间线产物不会写 backup）：{1}", chapter, brep.Detail));
                Console.WriteLine(L("       先对源章节跑一次 --deploy（或 --repair-backup）建立/修复基线：{0}", brep.PrimaryPath));
                return 3;
            }
            Console.WriteLine(L("[1/5] 原版基线（只读复用，不写 backup）"));
        }

        // 1.5) The "skip when content is unchanged" test moved to 2.1.5) (after the chapter registry) — see the note there.

        // The input signature of this product (the check and the write-back must call the same function, otherwise it would "redo" forever).
        // baseWinOverride (self-contained data / referenced chapter product) is also an input: when its fingerprint changes the product must be rebuilt.
        // ★ effectiveMods: the deployment list after resolving multiple coexisting full packages (including automatically added diff layers). The signature and the cache must see
        //   the same list, otherwise --launch hits an old cache entry matching the "no layers" signature and the layers never take effect.
        List<ModEntry>? effectiveMods = null;
        string DeploySignature(bool raw = false)
        {
            var sigMods = modsOverride ?? effectiveMods ?? Mods.ScanMods(modsRoot, chapter, false, true);
            var extra = ExternalSig(gameRoot);
            if (baseWinOverride != null && File.Exists(baseWinOverride))
            {
                var bi = new FileInfo(baseWinOverride);
                extra += "|base=" + bi.FullName + ":" + bi.Length + "@" + bi.LastWriteTimeUtc.Ticks;
            }
            var linebox = FontMerge.LineboxSig(gameRoot);   // The line-box switch is an input too (see FontMerge.ResolveLineboxExtra)
            return raw ? Cache.SignatureRaw(Paths.ApiVersion(), chapter, sigMods, extra, linebox)
                       : Cache.Signature(Paths.ApiVersion(), chapter, sigMods, extra, linebox);
        }

        // 2) Scan mods (scan first so the base can be chosen)
        var mods = modsOverride ?? Mods.ScanMods(modsRoot, chapter);
        if (mods == null) mods = new List<ModEntry>();
        ApplyAdaptations(mods);   // The compatibility level the mod author declares → chooses the conversion/deployment channel

        // Dependencies are enabled automatically (when B depends on A, A is enabled along with it)
        try
        {
            // Task 35: the third parameter is includeDisabled. It used to be false, so this scan never saw a disabled mod
            // and AutoEnable could not enable a dependency the user had left off (it only warned "未启用").
            var allMods = Mods.ScanMods(modsRoot, chapter, true, true);   // Including disabled ones
            var autoRes = AutoEnable.Resolve(allMods, mods);
            AutoEnable.PrintReport(autoRes);
            if (autoRes.Added.Count > 0)
            {
                Console.WriteLine(L("  （被自动启用的 mod 是因为别的 mod 依赖它）"));
                // Task 35: the signature must see the list that is actually deployed. Without this the re-scan in
                // DeploySignature() (which never auto-enables) hides the added mod, so removing it from disk kept the old signature
                // and the next deploy reported [跳过] with the removed mod still in mods.json.
                effectiveMods = mods;
            }
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 依赖分析失败: {0}", ex.Message)); }

        // 2.0) Multiple full-package data.win coexisting: this chapter can have only one full-package base; the others used to be silently ignored.
        //      After resolution succeeds, the extra full packages are replaced with equivalent diff layers (Enabled=true) and added to mods,
        //      so the whole chain below (signature / base selection / conflict check / injection) works on "main base + layers".
        //      ★ Timeline products (outDirOverride != null) and explicitly referenced bases (baseWinOverride) are not resolved:
        //        their mod subset/base was already computed by the parent deployment, and adding layers again would apply the same layer twice.
        if (outDirOverride == null && modsOverride == null &&
            (string.IsNullOrEmpty(baseWinOverride) || !File.Exists(baseWinOverride)))
        {
            try
            {
                var coex = Coexist.Resolve(gameRoot, chapter, mods, BaseModId, BaseModNone);
                mods = coex.Mods;
                if (coex.Changed) effectiveMods = mods;
            }
            catch (Exception ex) { Console.WriteLine(L("[共存] [警告] 解析失败: {0}", ex.Message)); }
        }

        // 2.1) Chapter registry (generated only during the main deployment, to avoid recursion in timeline deployments)
        if (outDirOverride == null)
        {
            try
            {
                var allMods = Mods.ScanMods(modsRoot, chapter, includeDisabled: false, allChapters: true);
                LastAllMods = allMods;
                var registry = Chapters.BuildRegistry(allMods, chapter, gameRoot);
                LastRegistry = registry;
                Chapters.WriteRegistry(gameRoot, registry);
                InstallExternalChapters(allMods);   // Kristal and similar projects: install into their own engine's mods/
            }
            catch (Exception ex) { Console.WriteLine(L("[警告] 章节注册表生成失败: {0}", ex.Message)); }
        }
        // 2.1.5) Skip when unchanged: compare the signature of "what this run will produce" with the signature recorded when it was last written.
        //        ★ It must come after 2.1): the skip path must also walk each parallel timeline's signature, and DeployTimelines
        //          relies on LastAllMods / LastRegistry assigned in 2.1) (at the 1.5 position they are empty, and after skipping the timelines can never be found again).
        //        (--deploy used to redo the full 229MB injection + write on every run; when the content had not changed that was pure waste.
        //          The deployment cache only served --launch; this adds --deploy's own idempotence check.)
        //        ★ Parallel timeline sub-products (outDirOverride != null) used to be forcibly rebuilt along with --force:
        //          1 main product + 3 timelines per chapter = the same injection work done 4 times, measured at half the wall time
        //          (chapter1: main 18.6s + timelines 3×~10.5s ≈ 50s / wall 60s). Now timelines also use content signatures,
        //          and rebuilding them too requires an explicit --force-timelines.
        //        ⚠ A timeline's signature must use "its own mod subset + base data fingerprint": reusing srcChapter's
        //          full scan would produce "the timeline's mods changed but the signature did not" → the product stays out of date forever.
        var sigFile = Path.Combine(Path.GetDirectoryName(win) ?? ".", ".ntl-deploy-" + chapter + ".sig");
        // Product content fingerprint (first 16 bytes of SHA-256 + byte count): the input signature describes only "what went in", not "what is in the bowl now".
        //   When the input is unchanged but the product was swapped out (--restore-chapter, a manual overwrite, an external patch, a rewrite by another tool),
        //   comparing input signatures alone concludes "content unchanged" and silently skips — measured: after restoring chapter3/4/5 and then running --deploy-all,
        //   all 6 items skipped in about 2.1s each while the chapters were actually original data.win files, so the game had neither the panel nor the completed fonts.
        //   Content hashes are used instead of (length, write time): NTFS directory-entry timestamps refresh lazily, so a read right after a write may return the old value.
        string OutFp()
        {
            try
            {
                if (!File.Exists(win)) return "missing";
                using var fs = File.OpenRead(win);
                using var sha = System.Security.Cryptography.SHA256.Create();
                var h = sha.ComputeHash(fs);
                return Convert.ToHexString(h.AsSpan(0, 16)).ToLowerInvariant() + ":" + new FileInfo(win).Length;
            }
            catch { return "?"; }
        }
        var isTimelineProduct = outDirOverride != null;
        var skipAllowed = isTimelineProduct ? !ForceTimelines : (!ForceDeploy && modsOverride == null);
        if (skipAllowed && !NoCache && !Injector.FastDeploy)
        {
            try
            {
                var sig = DeploySignature();
                // .sig has two lines: line 1 is the input signature, line 2 the product content fingerprint (old versions had only 1 line ⇒ product state unknown, rebuild once)
                var sigText = File.Exists(sigFile) ? File.ReadAllText(sigFile).Trim() : "";
                var sigLines = sigText.Split('\n');
                var recSig = sigLines.Length > 0 ? sigLines[0].Trim() : "";
                var recOut = sigLines.Length > 1 ? sigLines[1].Trim() : "";
                var inputSame = recSig == sig;
                var curOut = OutFp();
                var outSame = recOut.Length > 0 && recOut == curOut;
                var sigSame = inputSame && outSame;
                // Product completeness must also take part in the idempotence check: adding a product does not change the deployment signature (it is derived only from the api version / mods /
                // the external signature), so "the new product does not exist right now" would make the skip permanent and the product never generated.
                var missing = isTimelineProduct ? MissingTimelineProduct(outDirOverride!) : MissingProducts(gameRoot, chapter);
                var sigLabel = isTimelineProduct ? win : chapter;
                if (!sigSame && SigDebug)
                {
                    Console.WriteLine(L("[签名调试] {0}: 记录 {1} / 本次 {2}", sigLabel,
                        recSig.Length > 0 ? recSig : "(none)", Cache.SigShort(sig)));
                    Console.WriteLine(L("[签名原文·检查] {0}: {1}", sigLabel, DeploySignature(true)));
                }
                if (sigSame && missing == null)
                {
                    Console.WriteLine(L("[跳过] {0} 内容未变（签名 {1}）—— 产物已是这个内容，无需重新部署", sigLabel, Cache.SigShort(sig)));
                    LastDeploySkipped = true;
                    // Task 34: a deploy killed inside Injector.Save never reaches its own cleanup (the process dies first), so a
                    // half-written <win>.ntl-tmp can sit next to live forever. This skip path is what the next start runs when
                    // nothing else changed, so it is the only place that can sweep it.
                    TryDeleteStaleTmp(win);
                    // ★ When the main product is skipped, each parallel timeline must still pass its own signature check: otherwise "the chapter's mods did not change but the timeline's mods did"
                    //   would be skipped along with this early return, and timeline products would stay at the old content forever.
                    if (outDirOverride == null && !NoTimelines)
                    {
                        // ★ The guard rejects ≥1 ⇒ exit code non-zero (t31 re-review F1)
                        if (DeployTimelines(gameRoot, chapter) > 0) return 1;
                    }
                    return 0;
                }
                if (sigSame)
                    Console.WriteLine(L("[重做] {0} 内容未变（签名 {1}），但产物缺失（{2}）—— 必须重新部署才能生成", sigLabel, Cache.SigShort(sig), missing));
                else if (inputSame && !outSame)
                    Console.WriteLine(L("[重做] {0} 输入未变（签名 {1}），但产物内容对不上（记录 {2} / 当前 {3}）—— 产物被还原或替换过，必须重新部署", sigLabel, Cache.SigShort(sig), recOut.Length > 0 ? recOut : "(none)", curOut));
            }
            catch (Exception ex) { if (SigDebug) Console.WriteLine(L("[签名调试] 异常: {0}", ex.Message)); }
        }

        // 2.1.2) Runtime directory: the root GM resolves relative paths for file_text_* against is the **save area**,
        //   and it **does not create directories automatically** (when the directory is missing, both log and request writes fail silently,
        //   measured as "the game runs fine but not a single byte is written"). C# creates the directory here up front.
        try
        {
            var saveArea = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE");
            Directory.CreateDirectory(Path.Combine(saveArea, "Neutraled"));
        }
        catch (Exception ex) { Console.WriteLine(L("[警告] 创建运行期目录失败: {0}", ex.Message)); }

        // 2.15) Dependency validation (whether the mods declared in dependencies exist / are enabled)
        try
        {
            var allForDep = Mods.ScanMods(modsRoot, chapter, includeDisabled: true, allChapters: true);
            var knownIds = new HashSet<string>(allForDep.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var m in mods)
            {
                foreach (var rawDep in m.Dependencies)
                {
                    if (string.IsNullOrWhiteSpace(rawDep)) continue;

                    // Three forms are supported:
                    //   "other.mod"                    existence only
                    //   "other.mod >= 1.0.0"          minimum version
                    //   "other.mod == 1.2.3"          exact version
                    var dep = rawDep.Trim();
                    string? op = null, want = null;
                    foreach (var o in new[] { ">=", "<=", "==", ">", "<" })
                    {
                        var idx = dep.IndexOf(o, StringComparison.Ordinal);
                        if (idx > 0)
                        {
                            op = o;
                            want = dep.Substring(idx + o.Length).Trim();
                            dep = dep.Substring(0, idx).Trim();
                            break;
                        }
                    }

                    if (!knownIds.Contains(dep))
                    {
                        Console.WriteLine(L("[警告] {0} 依赖的 mod 不存在: {1}", m.Id, dep));
                        continue;
                    }
                    var target = allForDep.FirstOrDefault(x => string.Equals(x.Id, dep, StringComparison.OrdinalIgnoreCase));
                    if (target == null) continue;

                    if (!target.Enabled)
                    {
                        Console.WriteLine(L("[警告] {0} 依赖的 mod 未启用: {1}", m.Id, dep));
                        continue;
                    }

                    // Version check
                    if (op != null && want != null)
                    {
                        var cmp = CompareVersion(target.Version, want);
                        bool pass = op switch
                        {
                            ">=" => cmp >= 0,
                            "<=" => cmp <= 0,
                            ">" => cmp > 0,
                            "<" => cmp < 0,
                            "==" => cmp == 0,
                            _ => true
                        };
                        if (!pass)
                            Console.WriteLine(L("[警告] {0} 要求 {1} {2} {3}，但当前版本是 {4}", m.Id, dep, op, want, target.Version));
                        else
                            Console.WriteLine(L("  依赖 OK: {0} ← {1} {2} {3}（当前 {4}）", m.Id, dep, op, want, target.Version));
                    }
                }
            }
        }
        catch { }

        // 2.2) Dependency ordering (load_after / load_before / resource-type bases first)
        mods = Mods.SortByDependencies(mods);

        PhaseTimer.Mark("1/5 backup + scan/sort mods");
        // 2.5) Base selection: external override > the mod's inherit declaration > original backup
        var basePath = backup;
        // The full-package base actually used by this run (null = use the original backup): written into deploy-state.json after a successful deployment,
        // so the next run can tell whether the full-package mod matches the game version (drift detection).
        string? baseModUsedId = null;
        string? baseModUsedFile = null;
        if (!string.IsNullOrEmpty(baseWinOverride) && File.Exists(baseWinOverride))
        {
            basePath = baseWinOverride!;
            Console.WriteLine(L("[2/5] 基底: 引用的章节产物 {0}", baseWinOverride));
        }
        else
        {
            // ★ The order must be **deterministic** (sorted by id): otherwise "take the first full-package mod" drifts with the scan order,
            //   and the cache signature cannot capture that drift → the wrong product is hit (this machine has 6 full-package mods, so the translated pack never gets a turn).
            var inheritAll = mods.Where(m =>
                string.Equals(m.RefAssets, "inherit", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(m.RefSource) &&
                File.Exists(Path.Combine(m.Dir, m.RefSource)))
                .OrderBy(m => m.Id, StringComparer.Ordinal).ToList();

            // ★ When --base-mod is not given, read base_mod from Neutraled/config.json:
            //   so that "launch Neutraled.bat" (which runs --launch without arguments) also uses the right base.
            string? effectiveBase = BaseModId;
            if (string.IsNullOrEmpty(effectiveBase))
            {
                // ★ Go through ConfigFile: a bare JsonNode.Parse does not throw right away when config.json has duplicate keys,
                //   it throws from JsonObject.InitializeDictionary only when co["base_mod"] is accessed (which would be swallowed here too,
                //   but using the unified entry point also triggers the duplicate-key self-healing along the way).
                var bm = ConfigFile.GetString(gameRoot, "base_mod");
                if (!string.IsNullOrEmpty(bm)) { effectiveBase = bm; Console.WriteLine(L("[2/5] 基底取自 config.json base_mod: {0}", bm)); }
            }

            // --base-mod none (or config base_mod=none): explicitly do not use a full-package base.
            // ★ Must short-circuit here: the inheritMod ??= inheritAll.FirstOrDefault() below would override none.
            bool wantNone = BaseModNone ||
                (!string.IsNullOrEmpty(effectiveBase) && string.Equals(effectiveBase!.Trim(), "none", StringComparison.OrdinalIgnoreCase));

            ModEntry? inheritMod = null;
            if (wantNone)
            {
                Console.WriteLine(L("[2/5] 基底: 原版备份（--base-mod none ⇒ 忽略所有整包 mod 的 data.win）"));
                if (inheritAll.Count > 0)
                    Console.WriteLine(L("        注意: {0} 个整包 mod 的内容（如汉化字体/文本）不会进入本次产物", inheritAll.Count));
            }
            else if (!string.IsNullOrEmpty(effectiveBase))
            {
                inheritMod = inheritAll.FirstOrDefault(m =>
                    string.Equals(m.Id, effectiveBase, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Name, effectiveBase, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(Path.GetDirectoryName(m.Dir) ?? ""), effectiveBase, StringComparison.OrdinalIgnoreCase));
                if (inheritMod == null)
                    Console.WriteLine(L("[2/5] [警告] --base-mod {0} 没匹配到整包 mod，回退默认选择", effectiveBase));
                else
                    Console.WriteLine(L("[2/5] 基底由 --base-mod/config 指定: {0}", inheritMod.Id));
            }
            if (!wantNone) inheritMod ??= inheritAll.FirstOrDefault();

            if (inheritAll.Count > 1)
            {
                Console.WriteLine(L("[2/5] [警告] {0} 个 mod 提供整包 data.win，本章只能用 1 个基底：", inheritAll.Count));
                foreach (var m in inheritAll)
                {
                    // Pull the status marker out first: the lexer of _check-wrap.mjs treats the whole $"..." as one token,
                    // and an inner call inside the hole would be misjudged as "the first argument is not a string literal" → move it out of the hole.
                    var mark = ReferenceEquals(m, inheritMod) ? L("✔ 生效") : L("✘ 被忽略");
                    Console.WriteLine($"        {mark}  {m.Id}");
                }
                Console.WriteLine(L("        → 想换基底：--base-mod <id>；其余 mod 的脚本/资源/files 覆盖仍会生效"));
            }
            if (inheritMod != null)
            {
                basePath = Path.Combine(inheritMod.Dir, inheritMod.RefSource!);
                baseModUsedId = inheritMod.Id;
                baseModUsedFile = basePath;
                Console.WriteLine(L("[2/5] 基底: {0} 的 {1}（资源型基底）", inheritMod.Id, inheritMod.RefSource));
            }
            else
            {
                Console.WriteLine(L("[2/5] 基底: 原版备份"));
            }
        }
        var data = Injector.Load(basePath);
        PhaseTimer.Mark("2/5 pick base + load base data.win");

        // Separate saves: GM's game_save_id = %LOCALAPPDATA%\<GeneralInfo.FileName>\
        // parallel timelines / referenced chapters only need to change the file name to get their own save directory, without polluting each other
        if (!string.IsNullOrEmpty(saveNameOverride) && !DisableSaveRename)
        {
            var oldName = data.GeneralInfo.FileName?.Content ?? "(none)";
            // GM's game_save_id is determined by several fields combined; changing FileName alone does not work (measured)
            // → change FileName / Name together (both point to %LOCALAPPDATA%\<value>\)
            var sNew = new UndertaleModLib.Models.UndertaleString(saveNameOverride!);
            data.Strings.Add(sNew);
            data.GeneralInfo.FileName = sNew;

            var sNew2 = new UndertaleModLib.Models.UndertaleString(saveNameOverride!);
            data.Strings.Add(sNew2);
            data.GeneralInfo.Name = sNew2;

            Console.WriteLine(L("[存档] 独立存档名: {0} -> {1}（FileName + Name）", oldName, saveNameOverride));
        }

        Console.WriteLine(L("[3/5] mods: {0} 个（含基底 mod）", mods.Count));
        foreach (var m in mods) Console.WriteLine($"   - {m.Id} ({m.Name}) v{m.Version}");

        // 3.05) mod permission analysis (so players know what risky things they installed)
        try
        {
            var perms = Permissions.Analyze(mods);
            Permissions.PrintReport(perms);
            Permissions.WriteJson(perms, Path.Combine(neutraled, "permissions.json"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 权限分析失败: {0}", ex.Message)); }

        // 3.1) Save protection: snapshot before deployment (so players can go back to the previous state if a mod breaks)
        SaveGuard.SnapshotBeforeDeploy(gameRoot);

        // 3.2) mod conflict analysis (friendly report + GUI-readable JSON)
        try
        {
            var conflictReport = Conflicts.Analyze(mods);
            Conflicts.PrintReport(conflictReport);
            Conflicts.WriteJson(conflictReport, Path.Combine(neutraled, "conflicts.json"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 冲突分析失败: {0}", ex.Message)); }

        // 3.5) With a non-original base: compute "the set of changes the base makes relative to the original" (used for conflict arbitration)
        HashSet<string>? baseModified = null;
        if (!string.Equals(basePath, backup, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(L("[3.5/5] 计算基底改动集合（冲突裁决用）..."));
            // ★ The result depends only on the two contents "base file + official backup file" → cached by their fingerprints.
            //   It used to reload the official backup every time (200MB+ for chapter5, measured 2.9s).
            var diffKey = FileFp(basePath) + "|" + FileFp(backup);
            var diffCache = Path.Combine(Paths.NeutraledRoot(gameRoot), "cache",
                "basediff-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(diffKey)))[..16] + ".json");
            List<string>? names = null;
            if (!NoCache) { try { if (File.Exists(diffCache)) names = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(diffCache), Paths.Json); } catch { } }
            if (names != null)
            {
                baseModified = new HashSet<string>(names, StringComparer.Ordinal);
                Console.WriteLine(L("  基底改动对象: {0} 个（命中缓存）", baseModified.Count));
            }
            else
            {
                var baselineData = Injector.Load(backup);
                baseModified = PreWriteRepairs.DiffCodeObjects(baselineData, data);
                Console.WriteLine(L("  基底改动对象: {0} 个", baseModified.Count));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(diffCache)!);
                    File.WriteAllText(diffCache, System.Text.Json.JsonSerializer.Serialize(baseModified.ToList(), Paths.Json));
                }
                catch { }
            }
        }

        PhaseTimer.Mark("3.5/5 compute base change set");
        // 4) Injection
        Console.WriteLine(L("[4/5] 注入核心..."));
        Injector.InjectCore(data, apiDir, mods, BootCodeName(chapter), baseModified, gameRoot, chapter);

        PhaseTimer.Mark("injection core wrap-up (phases 3-7)");
        // 4.4b) Apply the mod's files/ (external file overrides such as lang json / vid)
        var filesBackupRoot = Path.Combine(neutraled, ".backup_files", chapter);
        int fileOverrides = 0;
        var chapterDir = outDirOverride ?? Paths.ChapterDir(gameRoot, chapter);
        foreach (var m in mods)
        {
            var filesDir = Path.Combine(m.Dir, "files");
            if (!Directory.Exists(filesDir)) continue;
            foreach (var f in Directory.GetFiles(filesDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(filesDir, f);
                var target = Path.Combine(chapterDir, rel);
                if (File.Exists(target))
                {
                    var bak = Path.Combine(filesBackupRoot, rel);
                    if (!File.Exists(bak))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                        File.Copy(target, bak, true);
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(f, target, true);
                fileOverrides++;
            }
        }
        if (fileOverrides > 0) Console.WriteLine(L("  外部文件覆盖: {0} 个（已备份到 .backup_files/{1}）", fileOverrides, chapter));

        PhaseTimer.Mark("4.4b apply mod files/");
        // 4.5) Pre-write repairs (three mandatory ones)
        Console.WriteLine(L("[4.5/5] 写盘前修复..."));
        PreWriteRepairs.DedupeCodeLocals(data);
        PreWriteRepairs.RebuildDeadFunctionReferences(data);
        if (Injector.LastRefSources.Count > 0)
            PreWriteRepairs.RepairMissingChildFunctions(data, Injector.LastRefSources);

        PhaseTimer.Mark("4.5/5 pre-write fixes");
        // 5) Write to disk
        Console.WriteLine(L("[5/5] 写入 data.win..."));
        // C2: if live was modified externally after the last deployment (e.g. the map editor edited the live product directly), archive it first, then overwrite (invariant I5)
        if (outDirOverride == null) LiveEdits.ArchiveIfEdited(gameRoot, chapter, win, "deploy");
        Injector.Save(data, win);

        // Runtime manifest (for the GUI to display)
        var listPath = Path.Combine(chapterDir, "Neutraled", "mods.json");
        Directory.CreateDirectory(Path.GetDirectoryName(listPath)!);
        // ★ 2026-10-02 (user report "shows 0 mods loaded") real root cause: this used to use the **default encoder** —
        //   mod names such as "Frostveil" and "the Chinese translation group" contain Chinese, and the C# default encoder writes them as \u51B0\u5C01… escapes,
        //   while GameMaker's json_parse **cannot handle \uXXXX** (old pitfall 15, already measured with chapters.json) ⇒
        //   the whole manifest fails to parse, api/ntl_modmenu_loaded.gml gets an empty array ⇒ the panel always shows "0 loaded".
        //   Fix: like chapters.json / api-registry.json, use Paths.Json (UnsafeRelaxedJsonEscaping,
        //   non-ASCII written as raw UTF-8) + Paths.SafeWrite (concurrency-safe).
        //   The shape also changed to the object { version, mods: [...] }, the same family as scope.json in the same directory; readers accept both shapes.
        var json = System.Text.Json.JsonSerializer.Serialize(
            new { version = 1, mods = mods.Select(m => new { m.Id, m.Name, m.Version }).ToArray() },
            new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true });
        Paths.SafeWrite(listPath, json);

        // Product scope manifest: at runtime api/ntl_product_scope.gml reads <working_directory>Neutraled/scope.json
        //   to get this product's target name, used for mod script scoping (ntl_mod_scripts_load) and root/chapter decisions (ntl_is_root).
        //   ⚠ The chapter written here is the target of this product: root / chapterN / standalone chapter (the srcChapter passed by a timeline).
        //   Previously the runtime could only guess from working_directory with a config.auto_chapter fallback, so timeline products always guessed wrong.
        var scopePath = Path.Combine(Path.GetDirectoryName(listPath)!, "scope.json");
        //   ⚠ It must also use Paths.Json: target may be a standalone chapter name / timeline name, and a non-ASCII name in the future would hit the \uXXXX pitfall.
        Paths.SafeWrite(scopePath, System.Text.Json.JsonSerializer.Serialize(
            new { version = 1, target = chapter },
            new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true }));

        PhaseTimer.Mark("5/5 write data.win + manifest");
        PhaseTimer.Summary(chapter);
        Console.WriteLine(L("部署完成 ✓  {0}  ({1} MB)", win, new FileInfo(win).Length / 1024 / 1024));
        try
        {
            File.WriteAllText(sigFile, DeploySignature() + "\n" + OutFp());
            if (SigDebug) Console.WriteLine(L("[签名原文·写回] {0}: {1}", chapter, DeploySignature(true)));
        }
        catch (Exception ex)
        {
            // Task 34: this used to be an empty catch. When the signature cannot be written (locked file / full disk) the next
            // start redoes the whole deploy with no visible explanation; say so instead of failing silently.
            Console.WriteLine(L("[警告] 写部署签名失败: {0}（下次会重新部署 {1}）", ex.Message, chapter));
        }

        // Update detection: record the facts of this deployment (product fingerprints / original fingerprints / full-package base pairing) into deploy-state.json.
        // Only real products are recorded (timeline/test products go through outDirOverride and do not count as a slot).
        if (outDirOverride == null)
            GameUpdate.RecordSlotAfterDeploy(gameRoot, chapter, baseModUsedId, baseModUsedFile);

        // 5.5) API registry (IDE auto-completion / dependency resolution / runtime namespace calls)
        // The top-level data.win has few resources (443 functions); a complete set can only be generated from chapter products;
        // but the "runtime slim registry" contains only the mods section and has nothing to do with chapter data, so root deployment must write it too,
        // otherwise ntl_ns_load has no file to read when a fresh repo deploys root first, and post-deploy self-check (e) fails.
        if (outDirOverride == null)
        {
            var allMods = LastAllMods.Count > 0 ? LastAllMods : mods;
            var isRoot = chapter.Equals("root", StringComparison.OrdinalIgnoreCase);
            try { ApiRegistry.Write(gameRoot, isRoot ? (UndertaleModLib.UndertaleData?)null : data, allMods); }
            catch (Exception ex) { Console.WriteLine(L("[警告] API 注册表生成失败: {0}", ex.Message)); }

            if (!isRoot)
            {
                // hook registry (read at runtime by ntl_hook_init)
                try { Hooks.WriteRegistry(gameRoot, Hooks.Collect(allMods)); }
                catch (Exception ex) { Console.WriteLine(L("[警告] hook 注册表生成失败: {0}", ex.Message)); }
            }
        }

        // ---- Post-deploy self-check: turn "silent failures" into "loud errors" ----
        // Small products (< 50MB, like root/chapter1) run automatically and take only 0.1~0.2 seconds;
        // large products require reopening the 229MB data.win (about 8~9 seconds), so by default they run only with --self-check.
        try
        {
            long prodSize = File.Exists(win) ? new FileInfo(win).Length : 0;
            if (SelfCheckOn || (prodSize > 0 && prodSize < 50L * 1024 * 1024))
            {
                if (DeploySelfCheck.Run(gameRoot, chapter, BootCodeName(chapter), outDirOverride != null ? win : null) != 0)
                {
                    Console.WriteLine(L("  [错误] 部署后自检未通过 —— 产物可能不可用，已中止（不会静默放过）"));
                    // Task 35: the signature was written at step 5, before this check. Keeping it makes the next run
                    // report [跳过] "content unchanged" for a product this very check just called unusable.
                    try { if (File.Exists(sigFile)) File.Delete(sigFile); } catch { }
                    Console.WriteLine(L("  [提示] 已删除部署签名 .ntl-deploy-{0}.sig，下次会重新部署这一章", chapter));
                    return 1;
                }
            }
            else
            {
                Console.WriteLine(L("  [提示] 产物 {0} MB，跳过自动自检（要检查请加 --self-check，约 +9 秒）", prodSize / 1024 / 1024));
            }
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 部署后自检异常（不影响部署）: {0}", ex.Message)); }

        // 6) Parallel timeline chapters: generate a separate product directory for each ~Chapter:N declaration
        //   ★ Return value = the number rejected by the language-profile guard (t31 re-review F1): it used to be discarded ⇒ exit 0 even when something was rejected.
        //     Record it first and decide the exit code after cleanup and plugin callbacks, so that "rejected" does not skip cleanup.
        var tlGuardBlocked = 0;
        if (outDirOverride == null && !NoTimelines) tlGuardBlocked = DeployTimelines(gameRoot, chapter);

        // After deployment, clean up the temporary files the builder itself produced
        Cleanup.Run(gameRoot);
        PluginFire(PluginHooks.AfterDeploy, new { chapter });
        return tlGuardBlocked > 0 ? 1 : 0;
    }

    /// <summary>The list of products that should exist after deployment; returns the first missing one (null when all are there).
    /// Why check: the deployment signature is determined only by the api version / mods / external signature, and adding products does not change it,
    /// so "the new product does not exist right now" would make the idempotent skip permanent and the product never generated.</summary>
    private static string? MissingProducts(string gameRoot, string chapter)
    {
        var expected = new List<string> { "chapters.json", "ns-registry.json" };
        if (!chapter.Equals("root", StringComparison.OrdinalIgnoreCase))
        {
            expected.Add("hook-registry.json");
            expected.Add("api-registry.json");
        }
        var root = Paths.NeutraledRoot(gameRoot);
        foreach (var p in expected)
        {
            var full = Path.Combine(root, p);
            if (!File.Exists(full)) return p + L("（不存在）");
            // 0 bytes counts as missing (an interrupted write leaves an empty file behind)
            if (new FileInfo(full).Length == 0) return p + L("（0 字节）");
        }

        // Task 35: the runtime manifests are written at the very end of the deploy, so deleting them (or a crash
        // between the data.win write and the manifest write) left a permanent [跳过] with no mod list at runtime.
        var chapterDir = Paths.ChapterDir(gameRoot, chapter);
        foreach (var p in new[] { Path.Combine(chapterDir, "Neutraled", "mods.json"), Path.Combine(chapterDir, "Neutraled", "scope.json") })
        {
            if (!File.Exists(p)) return p + L("（不存在）");
            if (new FileInfo(p).Length == 0) return p + L("（0 字节）");
        }
        return null;
    }

    /// <summary>The timeline sub-product's own required files (the chapters.json / api-registry.json set is written by the main deployment and is unrelated to it).
    /// Same purpose as MissingProducts: when the signature matches but the product was deleted, it must be redone instead of skipped forever.</summary>
    private static string? MissingTimelineProduct(string outDir)
    {
        foreach (var p in new[] { "data.win", Path.Combine("Neutraled", "mods.json"), Path.Combine("Neutraled", "scope.json") })
        {
            var full = Path.Combine(outDir, p);
            if (!File.Exists(full)) return p + L("（不存在）");
            if (new FileInfo(full).Length == 0) return p + L("（0 字节）");
        }
        return null;
    }

    /// <summary>Deploys all parallel timeline chapters (one separate directory per ~Chapter:N:name).</summary>
    private static int DeployTimelines(string gameRoot, string currentChapter)
    {
        // Both kinds must be deployed: pure timelines + reference chapters based on timelines (the latter use the former's product as base, so they come later)
        var timelines = LastRegistry
            .Where(e => e.Kind == "timeline" || !string.IsNullOrEmpty(e.BaseDir))
            .OrderBy(e => string.IsNullOrEmpty(e.BaseDir) ? 0 : 1)
            .ToList();
        if (timelines.Count == 0) return 0;

        Console.WriteLine(L("===== 平行时间线 / 引用章: {0} 个 =====", timelines.Count));

        // The parent of the chapter directory needs a mus/ (the game's launcher branch looks for audio at working_directory + "../mus/")
        var chaptersRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "chapters");
        Directory.CreateDirectory(chaptersRoot);
        var musLink = Path.Combine(chaptersRoot, "mus");
        var musReal = Path.Combine(gameRoot, "mus");
        if (Directory.Exists(musReal) && !Directory.Exists(musLink))
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{musLink}\" \"{musReal}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var mp = System.Diagnostics.Process.Start(psi)!;
                mp.WaitForExit();
                Console.WriteLine(mp.ExitCode == 0
                    ? L("  音频目录联接: {0} -> {1}", musLink, musReal)
                    : L("  [警告] 音频目录联接失败"));
            }
            catch (Exception ex) { Console.WriteLine(L("  [警告] 音频目录处理失败: {0}", ex.Message)); }
        }
        int ok = 0;                     // Number of products deployed successfully (keeping the original semantics: existing log lines stay byte-identical)
        int blocked = 0;                // ★ Number of products rejected by the language-profile guard — this is the return value (the caller uses it to decide the exit code)
        foreach (var e in timelines)
        {
            var modsFor = LastAllMods
                .Where(m => e.Mods.Any(id => string.Equals(id, m.Id, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (modsFor.Count == 0)
            {
                Console.WriteLine(L("  [跳过] {0}: 找不到声明的 mod（{1}）", e.Id, string.Join(", ", e.Mods)));
                continue;
            }

            // Base chapter: prefer the declarer's own chapter (e.g. a mod belongs to chapter4); otherwise the official chapter matching the index
            var owner = modsFor.FirstOrDefault(m => !string.IsNullOrEmpty(m.Chapter) &&
                                                     !m.Chapter!.Equals("root", StringComparison.OrdinalIgnoreCase));
            var baseOrder = e.Order <= Chapters.OfficialCount ? e.Order : Chapters.OfficialCount;
            var srcChapter = owner?.Chapter ?? ("chapter" + baseOrder);
            if (!File.Exists(Paths.BackupDataWin(gameRoot, srcChapter)) &&
                !File.Exists(Paths.ChapterDataWin(gameRoot, srcChapter)))
            {
                Console.WriteLine(L("  [跳过] {0}: 基底章节不可用 {1}", e.Id, srcChapter));
                continue;
            }

            // The data source of a parallel timeline (by design, never use the official chapter as the base):
            //   1) reference another chapter (the product of Chapter:N:name)
            //   2) data bundled with the mod: mods/<mod name>/<author>/data/<chapter name>/data.win
            string? baseWinOverride = null;
            if (!string.IsNullOrEmpty(e.BaseDir))
            {
                baseWinOverride = Path.Combine(gameRoot,
                    e.BaseDir.Replace('/', Path.DirectorySeparatorChar), "data.win");
                if (!File.Exists(baseWinOverride))
                {
                    Console.WriteLine(L("  [跳过] {0}: 被引用章节产物不存在 {1}", e.Id, baseWinOverride));
                    continue;
                }
            }
            else if (!string.IsNullOrEmpty(e.OwnData))
            {
                baseWinOverride = e.OwnData;
                Console.WriteLine(L("  基底: 自带 data -> {0}", e.OwnData));
            }
            else
            {
                Console.WriteLine(L("  [错误] {0}「{1}」: 平行时间线缺少自带 data", e.Id, e.Name));
                Console.WriteLine(L("         应放在 mods/<mod名>/<作者>/data/{0}/data.win（每个时间线一份）", e.Name));
                continue;
            }

            // ★ The runtime-file source = the data.win's **lineage chapter**, not the chapter declared in mod.json.
            //   Measured (2026-09-30, Code Error on a real machine): the product data.win of ntl_timeline_8_…_lab / ntl_timeline_4_…_forest is
            //   chapter-1 lineage (obj_initializer2's Create uses scr_84_get_lang_string("obj_initializer2_slash_Create_0_gml_2_0")),
            //   while mod.json declares chapter4 → the copied lang_en.json has no such key → Code Error on the first screen at launch.
            var runtimeChapter = TimelineRuntime.ResolveRuntimeChapter(gameRoot, baseWinOverride!, srcChapter, out _, out _);
            var cov = TimelineRuntime.CheckCoverage(gameRoot, baseWinOverride!, runtimeChapter);
            if (!cov.Ok)
            {
                TimelineRuntime.PrintGuardFailure(e.Id, e.Name, baseWinOverride!, runtimeChapter, cov);
                blocked++;     // ★ Rejected by the guard ⇒ count it (t31 re-review F1)
                continue;      // ★ Abort this product's deployment (not counted as ok)
            }

            var outDir = Path.Combine(gameRoot, e.Dir.Replace('/', Path.DirectorySeparatorChar));
            var baseLabel = string.IsNullOrEmpty(e.BaseDir) ? L("自带data") : e.BaseDir;
            var runtimeLabel = runtimeChapter.Equals(srcChapter, StringComparison.OrdinalIgnoreCase)
                ? runtimeChapter
                : L("{0}（血统判定；mod.json 声明的是 {1}）", runtimeChapter, srcChapter);
            Console.WriteLine(L("--- {0}  「{1}」 <- {2}（运行时文件取自 {3}）+ {4} 个 mod ---", e.Id, e.Name, baseLabel, runtimeLabel, modsFor.Count));
            try
            {
                // Standalone save name: keep it short (an over-long name may make the game fail to start)
                // Note: a **deterministic** hash is required — string.GetHashCode() differs per process,
                // which would create a new save directory on every deployment and make the player's progress "disappear"
                var saveName = $"DRTL{e.Order}_{StableHash(e.Id)}";

                if (Deploy(gameRoot, srcChapter, outDir, modsFor, baseWinOverride, saveName, runtimeChapter) == 0)
                {
                    ok++;
                    // Place the saves physically inside the game directory (C: is short on space + easier to back up together with the game)
                    LinkSaveFolder(gameRoot, saveName);
                }
            }
            catch (Exception ex) { Console.WriteLine(L("  [错误] {0}: {1}", e.Id, ex.Message)); }
        }
        Console.WriteLine(L("===== 时间线部署完成: {0}/{1} =====", ok, timelines.Count));
        if (blocked > 0)
            Console.WriteLine(L("  [错误] {0} 条产物被语言档守卫拦下 —— 本次部署不能算成功（退出码非零）", blocked));

        // The product now exists → regenerate the registry (the Enabled decision is based on product existence)
        try
        {
            var registry = Chapters.BuildRegistry(LastAllMods, currentChapter, gameRoot);
            Chapters.WriteRegistry(gameRoot, registry);
        }
        catch { }
        return blocked;   // ★ Return value = the number rejected by the guard (0 = all passed); the caller uses it to decide the exit code
    }

    /// <summary>★ Repairs a "dangling save junction" (user report on 2026-10-03: "cannot enter the kristal chapter without saves"):
    ///   %LOCALAPPDATA%\DELTARUNE (and DRTL* parallel chapters) is a directory junction pointing to &lt;game root&gt;/Neutraled/saves/&lt;name&gt;/.
    ///   After the player deletes the target directory under saves to create a "no saves" state, the junction points at nothing,
    ///   and Windows **cannot create files through a dangling junction** (measured: New-Item reports Could not find a part of the path) —
    ///   so the game runtime directory %LOCALAPPDATA%\DELTARUNE\Neutraled is entirely unwritable: not even dr-api.log is generated,
    ///   and launch requests / run markers cannot be written either ⇒ clicking an external chapter does nothing (what the user sees as "cannot enter the Kristal chapter").
    ///   Only **missing target directories** are recreated here (an empty directory = no saves, exactly the state the player wants); no existing file is touched.</summary>
    private static int RepairSaveLinks(string gameRoot, bool verbose = false)
    {
        int healed = 0;
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var officialTarget = Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", "DELTARUNE");
            foreach (var dir in Directory.GetDirectories(local))
            {
                try
                {
                    var target = JunctionTarget(dir);
                    if (target.Length == 0) continue;              // Not a junction (a real directory) → leave it alone
                    if (Directory.Exists(target)) continue;        // The junction is healthy → leave it alone
                    Directory.CreateDirectory(target);
                    healed++;
                    Console.WriteLine(L("  [修复] 存档联接的目标目录缺失（联接悬空），已补建: {0} -> {1}", dir, target));
                    // Non-official save names get a copy of the config (same convention as LinkSaveFolder: a missing ini makes menu rendering fail)
                    if (!Path.GetFileName(dir).Equals("DELTARUNE", StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(officialTarget))
                    {
                        foreach (var f in Directory.GetFiles(officialTarget))
                        {
                            var fn = Path.GetFileName(f);
                            if (!fn.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) &&
                                !fn.EndsWith(".vdf", StringComparison.OrdinalIgnoreCase)) continue;
                            var dst = Path.Combine(target, fn);
                            if (!File.Exists(dst)) File.Copy(f, dst, true);
                        }
                    }
                }
                catch (Exception ex) { Console.WriteLine(L("  [警告] 存档联接检查失败: {0}", ex.Message)); }
            }
            if (healed > 0)
                Console.WriteLine(L("  [修复] 共补建 {0} 个存档目录 —— 运行时目录与外部章节现在可以正常读写", healed));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 存档联接扫描失败: {0}", ex.Message)); }
        if (verbose && healed == 0)
            Console.WriteLine(L("  存档联接检查完成：未发现悬空（无需修复）"));
        return healed;
    }

    /// <summary>--repair-saves: only performs the "dangling save junction" self-healing; no deployment and no game launch.
    ///   For the GUI to call at startup and for logon autostart / the watch process to call **before starting the game**.
    ///   Why it must happen before launch: GM resolves the save sandbox root (%LOCALAPPDATA%\&lt;name&gt; → Neutraled/saves/&lt;name&gt;) at process start,
    ///   and if the target directory does not exist at that moment the whole file subsystem fails — relative writes, absolute writes and directory_create all fail **without throwing**
    ///   (measured 2026-10-03: after deleting the target and launching, the target was not repaired, dr-api.log was created in neither the sandbox nor the install area,
    ///   and the absolute-path probe file was not rewritten either). So in-game self-healing is dead code in this scenario; it can only be fixed here, in advance.</summary>
    private static int RepairSaveLinksCli(string gameRoot)
    {
        Console.WriteLine(L("===== 存档联接自愈 ====="));
        Console.WriteLine(L("  存档区: {0}", Path.Combine(Paths.NeutraledRoot(gameRoot), "saves")));
        var n = RepairSaveLinks(gameRoot, verbose: true);
        Console.WriteLine(n > 0
            ? L("  ✅ 已补建 {0} 个悬空目标目录（空目录 = 无存档，正是玩家要的状态）", n)
            : L("  ✅ 存档联接全部正常"));
        return 0;
    }

    /// <summary>Gets the target path of a directory junction; returns an empty string when it is not a junction or cannot be read.
    ///   Uses DirectoryInfo.LinkTarget (.NET 6+) — it **still** returns the target string when the target does not exist,
    ///   which is exactly what detecting "dangling" needs (Directory.Exists only returns false for a dangling junction, without revealing the cause).</summary>
    private static string JunctionTarget(string path)
    {
        try
        {
            var di = new DirectoryInfo(path);
            var lt = di.LinkTarget;
            if (string.IsNullOrEmpty(lt)) return "";
            if (Path.IsPathRooted(lt)) return Path.GetFullPath(lt);
            return Path.GetFullPath(Path.Combine(di.Parent?.FullName ?? path, lt));
        }
        catch { return ""; }
    }

    /// <summary>Makes the chapter's save directory a directory junction:
    ///   %LOCALAPPDATA%\&lt;saveName&gt;\ as seen by the game → actually stored in &lt;game root&gt;/Neutraled/saves/&lt;saveName&gt;/
    /// This keeps save data inside the game directory (drive E:) and lets it be backed up together with the game.</summary>
    private static void LinkSaveFolder(string gameRoot, string saveName)
    {
        try
        {
            var realDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", saveName);
            Directory.CreateDirectory(realDir);

            // A new chapter's save directory needs the game's config files (dr.ini / config_*.ini / difficulty.ini),
            // otherwise the game's menu / save screens render incorrectly (black screen with only the red heart)
            if (!saveName.Equals("DELTARUNE", StringComparison.OrdinalIgnoreCase))
            {
                var officialDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", "DELTARUNE");
                if (Directory.Exists(officialDir))
                {
                    int copiedCfg = 0;
                    foreach (var f in Directory.GetFiles(officialDir))
                    {
                        var fn = Path.GetFileName(f);
                        // Both config and saves are needed (a missing save makes the game go through the "new game" flow and hang)
                        // Copy only the config: parallel chapters start as a "new game" and should not inherit official saves
                        var keep = fn.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ||
                                   fn.EndsWith(".vdf", StringComparison.OrdinalIgnoreCase);
                        if (!keep) continue;
                        var dst = Path.Combine(realDir, fn);
                        if (!File.Exists(dst)) { File.Copy(f, dst, true); copiedCfg++; }
                    }
                    if (copiedCfg > 0) Console.WriteLine(L("    复制配置+存档: {0} 个", copiedCfg));
                }
            }

            var localDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), saveName);

            if (Directory.Exists(localDir))
            {
                var attrs = File.GetAttributes(localDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    Console.WriteLine(L("  存档联接已存在: {0} -> {1}", localDir, realDir));
                    return;
                }
                // A real directory: move the content over and then replace it with a junction
                foreach (var f in Directory.GetFiles(localDir))
                {
                    var dst = Path.Combine(realDir, Path.GetFileName(f));
                    if (!File.Exists(dst)) File.Copy(f, dst, true);
                }
                Directory.Delete(localDir, true);
            }

            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{localDir}\" \"{realDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            var outp = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode == 0)
                Console.WriteLine(L("  存档目录联接: {0} -> {1}", localDir, realDir));
            else
                Console.WriteLine(L("[警告] 存档目录联接失败: {0}", outp.Trim()));
        }
        catch (Exception ex) { Console.WriteLine(L("[警告] 存档目录处理失败: {0}", ex.Message)); }
    }

    /// <summary>Moves the save directory into the game directory (via a junction: no data loss, reversible).
    ///   official = process only %LOCALAPPDATA%\DELTARUNE
    ///   all      = process every DELTARUNE* save directory</summary>
    private static int LinkSaves(string gameRoot, string which)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var names = new List<string>();

        if (which.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            names.AddRange(Directory.GetDirectories(local)
                .Select(Path.GetFileName)
                .Where(n => n != null && n.StartsWith("DELTARUNE", StringComparison.OrdinalIgnoreCase))!);
        }
        else
        {
            names.Add("DELTARUNE");
        }

        if (names.Count == 0) { Console.WriteLine(L("没有找到存档目录")); return 1; }

        Console.WriteLine(L("===== 把 {0} 个存档目录搬到游戏目录 =====", names.Count));
        foreach (var n in names) LinkSaveFolder(gameRoot, n!);
        Console.WriteLine(L("存档实际位置: {0}", Path.Combine(Paths.NeutraledRoot(gameRoot), "saves")));
        return 0;
    }

    /// <summary>Exports all code entries as text (so they can be searched globally with ripgrep/grep).</summary>
    private static int DumpAll(string gameRoot, string chapter, string outDir)
    {
        var data = Injector.Load(Paths.ChapterDataWin(gameRoot, chapter));
        Directory.CreateDirectory(outDir);
        var gctx = new UndertaleModLib.Decompiler.GlobalDecompileContext(data);
        int n = 0;
        foreach (var code in data.Code)
        {
            var name = code.Name?.Content;
            if (string.IsNullOrEmpty(name)) continue;
            try
            {
                var dctx = new Underanalyzer.Decompiler.DecompileContext(gctx, code, null!);
                var txt = dctx.DecompileToString();
                var safe = name.Replace('/', '_').Replace('\\', '_');
                File.WriteAllText(Path.Combine(outDir, safe + ".gml"), txt);
                n++;
            }
            catch { }
        }
        Console.WriteLine(L("导出 {0} 个代码条目 -> {1}", n, outDir));
        return 0;
    }

    /// <summary>--import-kristal-map &lt;map .tmx or directory&gt; [--map-id name] [--map-out output dir]
    /// Converts a Kristal/Tiled map into "a full PNG image + map data JSON".</summary>
    static int ImportKristalMap(string gameRoot, string path, string mapId, string mapOut)
    {
        try
        {
            var outDir = string.IsNullOrEmpty(mapOut)
                ? Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal-maps")
                : mapOut;

            var files = new List<string>();
            if (Directory.Exists(path))
                files.AddRange(Directory.GetFiles(path, "*.tmx", SearchOption.AllDirectories));
            else if (File.Exists(path))
                files.Add(path);
            else { Console.WriteLine(L("[错误] 找不到: {0}", path)); return 1; }

            if (files.Count == 0) { Console.WriteLine(L("[错误] 没有找到 .tmx 地图")); return 1; }

            Console.WriteLine(L("===== 转换 Kristal 地图: {0} 张 =====", files.Count));
            int ok = 0, fail = 0;
            foreach (var f in files)
            {
                var id = files.Count == 1 && !string.IsNullOrEmpty(mapId)
                    ? mapId : Path.GetFileNameWithoutExtension(f);
                try
                {
                    var (png, json, map) = KristalMap.Convert(f, outDir, id);
                    var pngInfo = new FileInfo(png);
                    Console.WriteLine(L("  [OK] {0}: {1}x{2} 格 ", id, map.Width, map.Height) +
                                      $"({map.Width * map.TileWidth}x{map.Height * map.TileHeight} px) " +
                                      L("图层 {0} / 对象组 {1} ", map.TileLayers.Count, map.ObjectGroups.Count) +
                                      $"-> {pngInfo.Length / 1024} KB");
                    ok++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine(L("  [失败] {0}: {1}", Path.GetFileName(f), ex.Message));
                    fail++;
                }
            }
            Console.WriteLine(L("===== 完成: {0} 成功 / {1} 失败 =====", ok, fail));
            Console.WriteLine(L("输出目录: {0}", outDir));
            return fail == 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.WriteLine(L("[错误] {0}", ex.Message));
            return 1;
        }
    }

    /// <summary>--cache-check [chapter]: **only reports** how the current state relates to the cache (applies nothing, launches no game).
    /// Used to answer "will this launch hit the cache directly".</summary>
    static int CacheCheck(string gameRoot, string chapter)
    {
        chapter = string.IsNullOrEmpty(chapter) ? "root" : chapter;
        var mods = ResolveCoexistForCache(gameRoot, chapter,
            Mods.ScanMods(Path.Combine(Paths.NeutraledRoot(gameRoot), "mods"), chapter, false, true));
        var gameVer = Cache.GameVersion(gameRoot);
        var sig = Cache.Signature(gameVer, chapter, mods, ExternalSig(gameRoot), FontMerge.LineboxSig(gameRoot));
        var hit = Cache.Lookup(gameRoot, sig);
        Console.WriteLine(L("===== 启动缓存查验（不启动游戏）====="));
        Console.WriteLine(L("  章节        : {0}", chapter));
        Console.WriteLine(L("  启用 mod    : {0} 个", mods.Count));
        Console.WriteLine(L("  状态签名    : {0}  (完整 {1} 字符)", Cache.SigShort(sig), sig.Length));
        Console.WriteLine(L("  api 指纹    : {0}", Cache.SigShort(Cache.ApiFingerprint())));
        Console.WriteLine(L("  游戏版本    : {0}", gameVer));
        Console.WriteLine(hit != null
            ? L("  ✅ 命中缓存  : {0} MB，用过 {1} 次，建于 {2}  → 启动会硬链接秒开", hit.Size / 1024 / 1024, hit.Hits, hit.Created)
            : L("  ⏳ 无缓存    : 这次启动会真正部署一遍，然后把结果存进缓存"));
        var idx = Cache.LoadIndex(gameRoot);
        Console.WriteLine(L("  缓存条目    : {0} 个，上限 {1} MB", idx.Count, Cache.MaxBytes(gameRoot) / 1024 / 1024));
        return 0;
    }

    /// <summary>--cache-list lists the cache.</summary>
    static int CacheList(string gameRoot)
    {
        var idx = Cache.LoadIndex(gameRoot);
        var max = Cache.MaxBytes(gameRoot);
        long total = 0;
        Console.WriteLine(L("===== 部署缓存（上限 {0} MB）=====", max / 1024 / 1024));
        foreach (var e in idx.Values.OrderByDescending(x => x.LastUsed))
        {
            total += e.Size;
            var mods = string.Join(", ", e.Mods.Select(kv => $"{kv.Key}@{kv.Value}"));
            Console.WriteLine($"  {(e.Sig.Length >= 16 ? e.Sig[..16] : e.Sig)}  " +
                              L("{0,6} MB  命中 {1} 次  最后使用 {2}  ", e.Size / 1024 / 1024, e.Hits, e.LastUsed) +
                              L("目标 [{0}]", string.Join("/", e.Targets)));
            Console.WriteLine($"      mod: {mods}");
        }
        Console.WriteLine(L("===== 共 {0} 份，占用 {1} MB / {2} MB =====", idx.Count, total / 1024 / 1024, max / 1024 / 1024));
        return 0;
    }

    /// <summary>--cache-clear clears the cache.</summary>
    internal static int CacheClear(string gameRoot, bool quiet = false)
    {
        var idx = Cache.LoadIndex(gameRoot);
        int n = 0;
        foreach (var sig in idx.Keys.ToList())
        {
            var dir = Path.Combine(Paths.NeutraledRoot(gameRoot), "cache", Cache.SigShort(sig));
            try { if (Directory.Exists(dir)) { Directory.Delete(dir, true); n++; } } catch { }
        }
        Cache.SaveIndex(gameRoot, new Dictionary<string, Cache.Entry>());
        if (!quiet) Console.WriteLine(L("缓存已清空: 删除 {0} 份", n));
        return 0;
    }

    /// <summary>--cache-applied reports whether the current config already has a cache (for the GUI).</summary>
    static int CacheApplied(string gameRoot, string chapter)
    {
        var mods = ResolveCoexistForCache(gameRoot, chapter,
            Mods.ScanMods(Path.Combine(Paths.NeutraledRoot(gameRoot), "mods"), chapter, false, true));
        var gameVer = Cache.GameVersion(gameRoot);
        var sig = Cache.Signature(gameVer, chapter, mods, ExternalSig(gameRoot), FontMerge.LineboxSig(gameRoot));
        var hit = Cache.Lookup(gameRoot, sig);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            signature = sig,
            shortSig = Cache.SigShort(sig),
            hit = hit != null,
            sizeMB = hit?.Size / 1024 / 1024 ?? 0,
            hits = hit?.Hits ?? 0
        }));
        return 0;
    }

    /// <summary>The player explicitly asks for the full deployment profile (even when every mod declares fast-mode compatibility).</summary>
    static bool FullDeployForced = false;

    /// <summary>Runs a structured self-check once after the deployment writes to disk (forced by --self-check; small products run automatically).</summary>
    /// <summary>--no-update-check: skips the game update check before deployment/launch (used by parallel workers).</summary>
    static bool NoUpdateCheck = false;
    /// <summary>--yes: when a game update is detected, allows "adopt the current originals as the new baseline first, then continue" (without it, only warn and stop).</summary>
    public static bool Yes = false;

    /// <summary>C4 P1-6: --no-start — runs the full deployment/cache/session/self-heal path but does not start Steam.
    ///   Studio/GUI/automation uniformly use --launch [--no-start] instead of each writing its own raw steam://.</summary>
    public static bool NoStart = false;

    /// <summary>Task 50: --no-shell — --install writes only inside the game directory (no desktop/Start menu shortcuts,
    ///   no logon script rewrite). Sandboxes, CI and the installer regression test need this.</summary>
    public static bool NoShell = false;
    /// <summary>--base-mod none (or config base_mod=none): forcibly do not use a full-package mod as the base.</summary>
    public static bool BaseModNone = false;
    /// <summary>--accept-base-drift: continue even though the full-package base is known not to match the current game version (use only after confirming the difference).</summary>
    public static bool AcceptBaseDrift = false;
    /// <summary>Only the outermost deployment performs the update check once (workers get --no-update-check forwarded by the parent).</summary>
    static bool UpdateGateDone = false;

    static bool SelfCheckOn = false;

    /// <summary>--force: redeploy even when the signature matches. (The Installer's stale-backup guard reads it too ⇒ public)</summary>
    public static bool ForceDeploy = false;

    /// <summary>--force-timelines: force rebuilding of the parallel timeline sub-products as well.
    /// By default timelines follow the content signature (their own mod subset + base data fingerprint) and are skipped when the content is unchanged.
    /// Example: --deploy-all --force rebuilds only the 6 main products; the 18 timeline products are rebuilt on demand.</summary>
    static bool ForceTimelines = false;

    /// <summary>--no-timelines: this process does not deploy parallel timelines (only for --deploy-all workers).
    /// Timeline products are "1 main product + 3 timelines per chapter", so 6 workers each running once = 6 concurrent races for the same
    /// product directories (rewriting data.win at the same time, overwriting each other's .ntl-deploy-*.sig), which is slow and may corrupt them — let the parent process do it once.</summary>
    static bool NoTimelines = false;

    /// <summary>NTL_SIG_DEBUG=1: prints the raw deployment signature (once when checking, once when writing back).
    /// Used to locate which input item keeps moving in "the signature changes every round ⇒ rebuild even though the content is unchanged" (just compare the two raw lines).</summary>
    static readonly bool SigDebug = Environment.GetEnvironmentVariable("NTL_SIG_DEBUG") == "1";

    /// <summary>--no-cache: **disables reading the cache only** (scan cache / input scan cache / base-change cache / conversion idempotence list / deployment idempotence signature).
    /// Used for "true cold start" timing: when several chapters run in parallel, caches written by the ones that ran first are not read by the later ones.
    /// Unless the user explicitly breaks it, the cache is still written normally.</summary>
    static bool NoCache = false;

    /// <summary>For --add-external: the external chapter's display name and launch arguments.</summary>
    static string extName = "";
    static string extArgs = "";

    /// <summary>Parallelism (used by --deploy-all / --import-all; defaults to min(4, cores/2)).</summary>
    static int Jobs = 0;

    /// <summary>--make-cjk-font: generates a Chinese font resource pack from a system TTF.</summary>
    static bool MakeCjkFont = false;
    static string CjkTtf = "";
    static int CjkSize = 12;
    static string CjkCharset = "cjk";
    /// <summary>--chars: an explicit character list used together with --charset list (only these characters are rendered), for filling blank glyphs.</summary>
    static string CjkChars = "";
    static string CjkName = "ntl_font_cjk";
    static string CjkFromWin = "";
    static string CjkSourceFont = "fnt_main";
    /// <summary>Forced source type for --font-native (game / base-mod; when absent, the priority in fonts/ntl_native_sources.json applies).</summary>
    static string? FontSource = null;

    /// <summary>--cache-max-set &lt;MB&gt; (GUI-M07): only writes the limit into cache_max_mb in config.json.
    /// It deliberately does **not** deploy / apply the cache / start Steam — GUI settings should have no side effects;
    /// the old combination --launch --cache-max MB is kept for compatibility (that path still deploys + launches along the way).</summary>
    static int CacheMaxSetCli(string gameRoot, string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0 || !int.TryParse(text, out var mb) || mb <= 0 || mb > 1024 * 1024)
        {
            Console.WriteLine(L("[错误] --cache-max-set 需要一个正整数（单位 MB，1 .. 1048576），收到: {0}",
                text.Length == 0 ? L("（空）") : text));
            Console.WriteLine(L("       用法: ntl-gui.exe --cache-max-set <MB>   例: --cache-max-set 4096（只写 config.json，不部署、不启动）"));
            return 2;
        }
        ConfigFile.Set(gameRoot, "cache_max_mb", JsonValue.Create(mb));
        Console.WriteLine(L("[缓存] 上限已设为 {0} MB（已写入 {1}；不部署、不启动）",
            mb, Path.Combine(Paths.NeutraledRoot(gameRoot), "config.json")));
        return 0;
    }

    /// <summary>--launch &lt;chapter&gt;: check the cache → on hit, apply via hard links (instant start) → otherwise deploy → store the cache → let Steam start the game.</summary>
    static int LaunchWithCache(string gameRoot, string chapter, string cacheMaxMb)
    {
        // Write the cache limit set by the player back to config.json
        if (!string.IsNullOrEmpty(cacheMaxMb) && long.TryParse(cacheMaxMb, out var mb) && mb > 0)
        {
            // ★ 2026-09-29: this used to be a **bare JsonNode.Parse** — as soon as config.json had a duplicate key it threw
            //   "An item with the same key has already been added" (the whole --launch path crashed).
            //   Everything goes through ConfigFile now (duplicate-key self-healing + no BOM + mirroring to the save area).
            ConfigFile.Set(gameRoot, "cache_max_mb", JsonValue.Create(mb));
            Console.WriteLine(L("缓存上限已设为 {0} MB", mb));
        }

        // 0) Update detection: even a cache hit may be the case "the game was updated and the body was reverted to the original",
        //    and hard-linking directly would silently roll the game back to an old version ⇒ check first, and stop with a notice when confirmation is needed.
        if (!NoUpdateCheck && !GameUpdate.Gate(gameRoot, Yes, "launch")) return 2;

        // ★ --launch all: the target name "all" is not a chapter directory name (there is no all_windows\data.win).
        //   It used to call Deploy(gameRoot, "all") directly ⇒ printing "cannot find ...\all_windows\data.win" +
        //   "[error] failed to deploy all" (picking "all" in the GUI chapter dropdown and then clicking [deploy and launch] always hit this).
        //   The correct semantics = deploy all 6 products (including the chapter selector), then let Steam start it as usual.
        //   This path does not use the deployment cache: the full set of products has no shared cache key, and per-chapter deployment already skips by signature, which is fast enough.
        List<string> sessionTargets;
        if (chapter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(L("===== Neutraled 启动器（全部章节） ====="));
            Console.WriteLine(L("  目标: {0}", string.Join("/", AllChapters)));
            var rcAll = DeployAll(gameRoot, "all");
            if (rcAll != 0) { Console.WriteLine(L("[错误] 部署 {0} 失败", chapter)); return rcAll; }
            sessionTargets = new List<string>(AllChapters);
        }
        else
        {
            var mods = ResolveCoexistForCache(gameRoot, chapter,
            Mods.ScanMods(Path.Combine(Paths.NeutraledRoot(gameRoot), "mods"), chapter, false, true));
            var gameVer = Cache.GameVersion(gameRoot);
            var targets = new List<string> { "root" };
            if (!string.Equals(chapter, "root", StringComparison.OrdinalIgnoreCase)) targets.Add(chapter);
            sessionTargets = targets;
            var sig = Cache.Signature(gameVer, chapter, mods, ExternalSig(gameRoot), FontMerge.LineboxSig(gameRoot));

            Console.WriteLine(L("===== Neutraled 启动器 ====="));
            Console.WriteLine(L("  签名: {0}  目标: {1}", Cache.SigShort(sig), string.Join("/", targets)));
            var hit = Cache.Lookup(gameRoot, sig);
            if (hit != null)
            {
                var n = Cache.Apply(gameRoot, hit);
                Console.WriteLine(L("  ✅ 缓存命中（{0} MB，第 {1} 次使用）: 硬链接 {2} 个文件（0 秒）", hit.Size / 1024 / 1024, hit.Hits + 1, n));
            }
            else
            {
                Console.WriteLine(L("  ⏳ 无匹配缓存 → 开始部署..."));
                foreach (var t in targets)
                {
                    var rc = Deploy(gameRoot, t, null, null, null, null);
                    if (rc != 0) { Console.WriteLine(L("[错误] 部署 {0} 失败", t)); return rc; }
                }
                Cache.Store(gameRoot, sig, gameVer, chapter, mods, targets);
                Console.WriteLine(L("  ✅ 部署完成并已存入缓存"));
            }
        }

        // C4 P0-3: record the target written into live this time in the deployment session (Neutraled\deploy-session.json).
        // The old behavior was for the GUI to poll the process unconditionally and then run --restore-chapter <chapter> after exit (no switch + only one chapter restored);
        // now only an explicit --restore-session (or restore_on_exit enabled in the GUI) restores, and it restores all session targets together.
        DeploySession.Write(gameRoot, chapter, sessionTargets);

        // ★ Before launching the game, **must** confirm the save junction is not dangling: GM resolves the save sandbox root at the moment the process starts,
        //   and if the target directory does not exist the whole file subsystem fails (not even dr-api.log can be written, and in-game self-healing is impossible either —
        //   measured 2026-10-03). What is recreated here is an **empty directory**; no existing save is touched.
        RepairSaveLinks(gameRoot);

        // ★ External chapters (Kristal etc.) rely on the watch process taking over: there is no built-in "start a process" function inside the game,
        //   so when the watch is not running the player only sees a notice after picking an external chapter. Start it (idempotently) before launching the game.
        WatchAutostart.EnsureWatcherIfNeeded(gameRoot);

        // C4 P1-6: --no-start and NTL_LAUNCH_DRYRUN share the same fork — deployment/cache/session/self-heal all run, only the final Steam launch is skipped.
        if (NoStart)
        {
            Console.WriteLine(L("  [no-start] --no-start → 已部署完成，不拉起 Steam"));
            return 0;
        }

        // NTL_LAUNCH_DRYRUN=1: run only the deployment/cache/self-heal path without actually starting Steam.
        // For automated tests (verify --launch's target expansion/arguments without popping up a game window on the test machine).
        if (Environment.GetEnvironmentVariable("NTL_LAUNCH_DRYRUN") == "1")
        {
            Console.WriteLine(L("  [dryrun] NTL_LAUNCH_DRYRUN=1 → 跳过 Steam 启动"));
            return 0;
        }

        // Let Steam start it (for timing / cloud saves / achievements)
        Console.WriteLine(L("  启动游戏（通过 Steam）..."));
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "steam://rungameid/1671210",
                UseShellExecute = true
            });
            Console.WriteLine(L("  ✅ 已请求 Steam 启动 DELTARUNE"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 启动失败: {0}", ex.Message)); return 1; }
        return 0;
    }

    static int Verify(string gameRoot, string chapter)
    {
        var win = Paths.ChapterDataWin(gameRoot, chapter);
        var data = Injector.Load(win);
        var bootName = BootCodeName(chapter);

        bool coreObj = data.GameObjects.ByName("obj_ntl_core") != null;
        bool initScript = data.Scripts.ByName("scr_ntl_init") != null;
        var boot = data.Code.ByName(bootName);
        var fnInit = data.Functions.ByName("scr_ntl_init");
        bool bootHasInit = fnInit != null && fnInit.Occurrences > 0;

        Console.WriteLine(L("验证 {0}:", chapter));
        Console.WriteLine(L("  obj_ntl_core 对象: {0}", (coreObj ? "OK" : L("缺失"))));
        Console.WriteLine(L("  scr_ntl_init 脚本: {0}", (initScript ? "OK" : L("缺失"))));
        Console.WriteLine(L("  引导 {0}: {1}", bootName, (boot == null ? L("缺失") : (bootHasInit ? L("含 scr_ntl_init OK") : L("未含引导")))));

        // Original backup hygiene: however correct the products are, once the "original fallback" is polluted, restore/rollback will freeze the mod in.
        int backupFail = 0;
        try
        {
            var bv = Baseline.Evaluate(gameRoot, chapter);
            switch (bv.State)
            {
                case Baseline.SlotState.Ok:
                    Console.WriteLine(L("  原版备份: OK（{0}）", bv.PrimaryFp));
                    break;
                case Baseline.SlotState.EstablishAgreement:
                    Console.WriteLine(L("  原版备份: 未登记基线（两处一致 {0}，部署时自动登记）", bv.PrimaryFp));
                    break;
                case Baseline.SlotState.AutoHeal:
                    Console.WriteLine(L("  原版备份: 可修复（{0}）", bv.Detail));
                    backupFail = 1;
                    break;
                default:
                    Console.WriteLine(L("  原版备份: 失败（{0}）", bv.Detail));
                    backupFail = 1;
                    break;
            }
        }
        catch (Exception bex) { Console.WriteLine(L("  原版备份检查异常: ") + bex.Message); backupFail = 1; }

        // Content level: text × font glyph coverage (reusing the already loaded data, no extra Load)
        int contentFail = 0;
        try
        {
            var crep = ContentCheck.CheckTarget(gameRoot, chapter, data, verbose: true,
                        rootUiOnly: string.Equals(chapter, "root", StringComparison.OrdinalIgnoreCase));
            if (crep.Verdict == "failure") contentFail = 1;
        }
        catch (Exception cex) { Console.WriteLine(L("  内容级自检抛异常: ") + cex.GetType().Name + ": " + cex.Message); contentFail = 1; }

        return (coreObj && initScript && bootHasInit && contentFail == 0 && backupFail == 0) ? 0 : 1;
    }
}
