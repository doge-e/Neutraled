using System.Text.Json;
using UndertaleModLib;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

public static class Program
{
    /// <summary>比较版本号：a &gt; b 返回 1，相等 0，小于 -1（按点分段数字比较，非法段按 0）</summary>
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

    /// <summary>供 SelfTest 调用的部署入口</summary>
    public static int DeployAllForTest(string gameRoot, string chapter) => DeployAll(gameRoot, chapter);

    /// <summary>上次 Deploy 是否因签名一致走了幂等跳过 —— 语言无关的结构化信号，供 SelfTest 探测（原先是 grep 中文字面量，en 模式下会误判）</summary>
    public static bool LastDeploySkipped;

    private static int ModInstallListCli(string gameRoot, bool json)
    {
        // C4 P1-13：--mod-list --json 的扫描结果与 GUI「mod 列表」、部署扫描共用 ModScanner 判据。
        if (json) return ModScanner.CliJson(gameRoot);
        ModInstall.ListInstalled(gameRoot);
        return 0;
    }

    private static int KristalValidateCli(string gameRoot, string src)
    {
        // builder-cli-005：显式 --game 必须生效（以前用 Paths.DetectGameRoot()，在沙箱里测却写真实游戏根）
        KristalValidate.Validate(src, gameRoot);
        return 0;
    }

    private static int KristalConvertCli(string gameRoot, string src)
    {
        // builder-cli-005：同上 —— 输出目录跟随 --game，不再写 DetectGameRoot() 推出来的真机目录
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

    /// <summary>Web UI 的部署钩子：部署一个章节（与命令行 --deploy --chapter X 完全同路径）。</summary>
    public static int DeployHookForWeb(string gameRoot, string chapter) => DeployAll(gameRoot, chapter);

    /// <summary>插件宿主：部署/导入这类「有插件参与」的流程开始前调一次。
    /// 没有插件时完全安静（不打印、不建目录），所以不会污染既有套件的输出断言。</summary>
    public static void PluginBoot(string gameRoot)
    {
        try { if (!PluginHost.IsLoaded) PluginHost.Load(gameRoot); }
        catch (Exception ex) { Paths.Log(L("[插件] 宿主加载失败: {0}", ex.Message)); }
    }

    /// <summary>触发插件钩子，返回非 0 = 插件否决（调用方应当中止并返回该码）。
    /// 钩子是「协作式」的：插件即进程内程序集，这里只保证「没声明权限的一定被拒」。</summary>
    public static int PluginFire(string hook, object? payload = null)
    {
        try
        {
            var json = payload == null ? null : System.Text.Json.JsonSerializer.Serialize(payload);
            return PluginHost.Fire(hook, json);
        }
        catch (Exception ex) { Paths.Log(L("[插件] 钩子 {0} 异常: {1}", hook, ex.Message)); return 0; }
    }

    /// <summary>GameBanana / 下载队列的导入钩子：把一个已下载的压缩包（或目录）当成 mod 导入
    /// （与 --import-mod 同路径；modNameHint 为空时由包内元数据决定名字）。</summary>
    public static int ImportModForHook(string gameRoot, string path, string? modNameHint, bool force)
        => ModdingImport.Import(gameRoot, path, modNameHint, null, false, force, null);

    /// <summary>命令行里的 --game 优先于自动检测。<para>发布包（install/ + src/）里的 exe 不在游戏目录内，
    /// 靠向上找 DELTARUNE.exe 找不到游戏根 ⇒ 所有命令都必须认 --game。</para></summary>
    static string EffectiveGameRoot(string[] args)
    {
        for (int k = 0; k + 1 < args.Length; k++)
            if (args[k] == "--game" && !string.IsNullOrWhiteSpace(args[k + 1]))
                return NormalizeGameRoot(Path.GetFullPath(args[k + 1]));
        return Paths.DetectGameRoot();
    }

    /// <summary>★ 兜底：有人把 <c>Neutraled</c> 目录当游戏根传进来时，纠正回它的上一级。
    /// <para>踩过：1.0.3 / 1.0.4 的 <c>--watch-autostart on</c> 生成的 <c>scripts\watch-external.vbs</c> 里
    /// <c>--game</c> 写成了 Neutraled 目录（源码 WatchAutostart.WatcherVbsBody 已修），于是登录 / 解锁 /
    /// 每分钟兜底拉起的守候把 Neutraled 当成游戏根：config / lang 读不到（日志回退英文）、
    /// <c>Neutraled\chapters.json</c> 判定失效、Kristal 中文回退路径错、面板「重新部署」会部署进
    /// <c>...\Neutraled\Neutraled\</c>，并留下 <c>...\Neutraled\Neutraled\logs\watch-external.log</c> 垃圾目录。</para>
    /// <para>老 vbs 已经躺在用户机器上、只有再点一次「开启自启」才会被重写，所以这里也认 Neutraled 目录：
    /// 换上修好的 exe 就自动恢复正常。只在上一级**看起来像游戏根**时才纠正（认错就原样返回）。</para></summary>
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
        // 输出统一 UTF-8（GUI / 脚本按 UTF-8 读取，避免中文乱码）
        // 语言必须在任何输出之前确定：--lang > 环境变量 NTL_LANG > config.json 的 lang > zh
        string? cliLang = null;
        for (int k = 0; k + 1 < args.Length; k++)
            if (args[k] == "--lang") cliLang = args[k + 1];
        Lang.Init(cliLang, EffectiveGameRoot(args));

        // ---- C4/P0-4 解析顺序：--help → 预扫描主命令 → （无主命令才）功能命令 → 主 switch 校验 ----
        // --help 必须最先处理：否则 `--help --gb-search x` 会被功能扫描抢去跑搜索（A3 F03 同类问题）
        // C4 P1-1：这里也要走 CliHelp，否则 --help all / --help <开关> / --help --audit 到不了分层逻辑。
        if (args.Contains("--help") || args.Contains("-h")) return CliHelp.Dispatch(args, PrintHelp);

        var scanFeature = Array.Find(args, CliCatalog.IsFeatureSwitch);
        // builder-cli-004：--version 也是功能命令的具名选项（--snapshot-create <id> --version 1.0.0），
        // 有功能开关时它不再算「主命令」，否则会被误判成「功能开关 + 主命令」混用。
        var ignoreVersionForFeature = scanFeature != null;
        var scanCmd = CliCatalog.MainCommandSwitch(args, ignoreVersionForFeature);
        var mainCmds = CliCatalog.MainCommandsDistinct(args, ignoreVersionForFeature);
        // UX-24：多个主命令以前是 last-wins 静默（--deploy --info 只剩 info）；这里一次说清。
        if (mainCmds.Count > 1)
        {
            Console.WriteLine(L("[错误] 一次只能运行一个主命令：{0} + {1}（共 {2} 个）；用 --help 查看用法",
                mainCmds[0], mainCmds[1], mainCmds.Count));
            return 2;
        }
        if (scanCmd != null && scanFeature != null)
        {
            // 以前 CliFeatures 抢先扫描并直接 return ⇒ `--deploy --gb-search x` 会静默丢掉 --deploy（A3 F03）。
            Console.WriteLine(L("[错误] 功能开关不能和主命令混用：{0} + {1}", scanCmd, scanFeature));
            Console.WriteLine(L("       功能命令（--profile-* / --snapshot-* / --gb-* / --queue-* / --plugin-* / --theme-* / --lang-* / --web 等）必须单独运行。"));
            return 2;
        }

        // 新功能统一入口：配置档 / 快照 / 恢复点 / 黑名单 / GameBanana / 下载队列 / 插件 / 主题 / 语言包 / Web UI。
        // 这些开关带子命令与位置参数，统一由 builder/CliFeatures.cs 解析；命中即执行并直接返回退出码。
        // ★ 只在「没有主命令」时运行：主命令优先，冲突已在上面报错。
        try
        {
            var feat = scanCmd == null ? CliFeatures.Detect(args) : null;
            if (feat != null)
            {
                // --game <根> 必须对功能开关同样生效：否则在沙箱/测试里跑 --profile-* 会写到真实游戏根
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
            // P0-2：写命令默认 root（旧行为是全局默认 chapter4，裸 --deploy 会悄悄部署第 4 章）；
            // 只读命令用 ReadChapter 默认 chapter1；导入基底类用 ImportChapter 保留 chapter4 兼容默认。
            string chapter = "root";
            string? dumpTarget = null;
            string? listFilter = null;
            string? importPath = null;
            string mapId = "";
            string mapOut = "";
            string cacheMaxMb = "";
            string gameRootArg = "";
            string srcArg = "";
            string saveName = "";
            string backupFrom = "";         // --repair-backup 的可信来源：mirror|live|file:<路径>
            string baselineSub = "";        // --baseline verify|repair|restore|status（C4 P1-4）
            string configArg = "";          // --config-get <键> / --config-set <键=值>（C4 P1-8）
            bool jsonOut = false;           // --deploy-state --json：机器可读输出（GUI / 脚本用）
            bool genDocsCheck = false;      // --gen-docs --check：只比对文档是否过期，不写盘（C4 P1-1）
        bool selfTestNoLaunch = false;
        bool modForce = false;
        bool dryRun = false;
        bool chapterExplicit = false;
        bool noRoot = false;            // --no-root：显式单章目标只部署该章，不连带 root（P0-2）
        bool ignoreUnknown = false;        // --ignore-unknown：跳过未知开关校验（脚本透传用）
        var parseErrors = new List<string>();   // 未知开关 / 缺取值 / 多余参数（循环结束后统一报错，exit 2）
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
            bool slotExplicit = false;         // --slot 是否显式给出（--import-bside 用它区分「自动识别槽位」）
            string bsideName = "";             // --import-bside: 玩家名字（写进存档第 1 行，≤12 个字母）
            bool bsideTemplateOnly = false;    // --import-bside: 只导入模板，不落槽位、不标 SideB
            bool sendF2 = false;
            bool keepProc = false;
            string? sendText = null;
            string? sendKeys = null;
            string? searchQuery = null;
            string? fetchId = null;
            string? installUrl = null;      // C4 P1-3：--install-url 的直链
            string? routeProbe = null;      // C4 P1-3：--route-probe 的本地路径
            string? asKind = null;          // C4 P1-3：--as 强制包型
            int? perPage = null;            // C4 P1-2：--per-page（1..100）
            int? fileIndex = null;          // C4 P1-3：--file 1-based 序号
            bool noBlocklist = false;       // C4 P1-2：--no-blocklist
            bool asDelta = false;           // C4 P1-3：--as-delta 保留旧 delta 行为
            string? spriteQuery = null;
            string? findPattern = null;
            string? objFilter = null;
            string? roomQuery = null;
            string? packName = null;
            string? chapMode = null;          // --new-chapter: independent|overlay|fork
            int chapSlot = 0;                 // --new-chapter: --slot N（0=自动）
            string? chapFork = null;          // --new-chapter: --fork <mod>[:作者[:chapterN]]
            string chapTemplate = "room";     // --new-chapter: --template room|empty
            string? watchMode = null;         // --watch-autostart: on|off|status（省略 = status，只读）

            // ---- 取值完整性预扫描（C4/P0-4）：--chapter 这类开关缺取值时，case 的 `when i+1<len` 守卫会跳过它，
            // 以前表现为「静默忽略 → 悄悄用默认章节」；统一在这里判为用法错误（exit 2）。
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
                    importPath = args[++i];                        // exe 路径
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) extName = args[++i];
                    break;
                case "--ext-args": extArgs = args[++i]; break;
                case "--force": ForceDeploy = true; break;
                case "--force-timelines": ForceTimelines = true; break;
            case "--no-timelines": NoTimelines = true; break;   // 并行 worker 用：时间线由父进程统一部署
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
                    // 位置参数（data.win 路径）可选：省略时用 --chapter 对应章节的 data.win
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) mapOut = args[++i];
                    break;
                case "--make-cjk-font":
                    cmd = "make-cjk-font";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) importPath = args[++i];
                    break;
                case "--font-native":
                    cmd = "font-native";
                    // 位置参数（data.win 路径、输出目录）可选：省略时用 --chapter 的 data.win 与 .tmp/font-native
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
                case "--no-start": NoStart = true; break;   // C4 P1-6：只部署不启动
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
                    // C4 P1-3：下载 + 导入的唯一入口（旧名 --fetch / --fetch-mod / --gb-install 是别名）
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
                    // C4 P1-3：--file 统一为 1-based 文件序号（旧 --gb-install 的“文件 id”语义见 C4-p12-p13.md）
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
                    // 目标既可位置参数（--restore-chapter chapter2，历史写法）也可用 --chapter（--restore-chapter --chapter chapter2，C4 收敛写法）
                    case "--restore-chapter":
                        cmd = "restore";
                        if (i + 1 < args.Length && !args[i + 1].StartsWith("-")) { chapter = args[++i]; chapterExplicit = true; }
                        break;
                    // C4 P0-3：按上次 --launch 写下的部署会话还原（不带参数；--dry-run / --json 通用开关即可）
                    case "--restore-session": cmd = "restore-session"; break;
                    // ---- 原版备份卫生（baseline）----
                    case "--verify-backup": cmd = "verify-backup"; break;
                    case "--repair-backup": cmd = "repair-backup"; break;
                    // C4 P1-4：备份语义收敛 —— --baseline verify|repair|restore|status（旧名保留为别名）
                    case "--baseline" when i + 1 < args.Length: cmd = "baseline"; baselineSub = args[++i]; break;
                    case "--backup-status": cmd = "backup-status"; break;
                    case "--deploy-state": cmd = "deploy-state"; break;
                case "--frontend-matrix": cmd = "frontend-matrix"; break;   // C4 P1-11   // 只读：live 是原版还是已部署
                    // C4 P1-8 / P1-5：配置键目录（单一事实源）与语言唯一真源
                    case "--config-keys": cmd = "config-keys"; break;
                    case "--config-get" when i + 1 < args.Length: cmd = "config-get"; configArg = args[++i]; break;
                    case "--config-set" when i + 1 < args.Length: cmd = "config-set"; configArg = args[++i]; break;
                    case "--config-migrate": cmd = "config-migrate"; break;
                    case "--lang-resolve": cmd = "lang-resolve"; break;
                    case "--lang-migrate": cmd = "lang-migrate"; break;
                    case "--json": jsonOut = true; break;
                    case "--gen-docs": cmd = "gen-docs"; break;   // C4 P1-1：从开关目录生成 docs/CLI_REFERENCE.md
                    case "--check": genDocsCheck = true; break;
                    case "--from" when i + 1 < args.Length: backupFrom = args[++i]; break;
                    case "--version": cmd = "version"; break;
                    case "--find" when i + 1 < args.Length: cmd = "find"; findPattern = args[++i]; break;
                    case "--listobjs" when i + 1 < args.Length: cmd = "listobjs"; objFilter = args[++i]; break;
                    case "--listrooms": cmd = "listrooms"; break;
                    case "--gameinfo": cmd = "gameinfo"; break;
                    case "--import-bside" when i + 1 < args.Length: cmd = "import-bside"; importPath = args[++i]; break;
                    case "--save-name" when i + 1 < args.Length: bsideName = args[++i]; break;   // ★ 不能用 --name：那个被 mod 名占用了
                    case "--template-only": bsideTemplateOnly = true; break;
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
                    // --base-mod none：显式要求「不要整包 mod 的 data.win，用原版备份」。
                    // 它同时是「整包基底漂移」（游戏更新了但该 mod 没更新）时的强制通道，
                    // 所以要单独记标志：Deploy 里的 inheritAll 兜底会把 none 顶掉。
                    BaseModNone = string.Equals(BaseModId.Trim(), "none", StringComparison.OrdinalIgnoreCase);
                    break;
                case "--update-check": cmd = "update-check"; break;
                case "--adopt-current": cmd = "adopt-current"; break;
                case "--yes" or "-y": Yes = true; break;
                case "--no-update-check": NoUpdateCheck = true; break;
                case "--accept-base-drift": AcceptBaseDrift = true; break;
                case "--fetch-mod" when i + 1 < args.Length: cmd = "fetch-mod"; fetchId = args[++i]; break;
                case "--model" when i + 1 < args.Length: gbModel = args[++i]; break;
                // builder-cli-017：--gb-type 以前不在主 switch 白名单里 → --install-id 123 --gb-type Mod 被当未知开关拒绝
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
                // C4 P1-6：--launch 的章节改成可选位置值（裸 --launch = root；Studio 走 --launch --no-start）
                case "--launch":
                    cmd = "launch";
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-")) { chapter = args[++i]; chapterExplicit = true; }
                    break;
                case "--cache-max" when i + 1 < args.Length: cacheMaxMb = args[++i]; break;
                // GUI-M07 / B3：只写 config.json 的 cache_max_mb，不部署、不启动（GUI 设置项的专用入口）
                case "--cache-max-set" when i + 1 < args.Length: cmd = "cache-max-set"; cacheMaxMb = args[++i]; break;
                case "--map-out" when i + 1 < args.Length: mapOut = args[++i]; break;
                    case "--make-bside": cmd = "make-bside"; break;
                    case "--slot" when i + 1 < args.Length: bsideSlot = chapSlot = int.Parse(args[++i]); slotExplicit = true; break;
                    case "--all-slots": bsideAllSlots = true; break;
                    case "--dumpall" when i + 1 < args.Length: cmd = "dumpall"; importPath = args[++i]; break;
                    case "--no-save-rename": DisableSaveRename = true; break;
                    case "--link-saves" when i + 1 < args.Length: cmd = "link-saves"; saveTarget = args[++i]; break;
                    case "--repair-saves": cmd = "repair-saves"; break;   // ★ 只做"存档联接悬空"自愈（不部署、不启动游戏）
                    case "--room" when i + 1 < args.Length: cmd = "room"; roomQuery = args[++i]; break;
                    case "--pack" when i + 1 < args.Length: cmd = "pack"; packName = args[++i]; break;
                    case "--import-kristal" when i + 1 < args.Length: cmd = "import-kristal"; importPath = args[++i]; break;
                case "--convert-kristal" when i + 1 < args.Length: cmd = "convert-kristal"; importPath = args[++i]; break;
                case "--validate-kristal" when i + 1 < args.Length: cmd = "validate-kristal"; importPath = args[++i]; break;
                    case "--no-timeline": timeline = false; break;
                    case "--chapter" when i + 1 < args.Length: chapter = args[++i]; chapterExplicit = true; break;
                    case "--no-root": noRoot = true; break;
                    // ---- 新章节脚手架（--new-chapter）----
                    case "--new-chapter" when i + 1 < args.Length: cmd = "new-chapter"; modName = args[++i]; break;
                    case "--mode" when i + 1 < args.Length: chapMode = args[++i]; break;
                    case "--fork" when i + 1 < args.Length: cmd = "new-chapter"; chapFork = args[++i]; break;
                    case "--template" when i + 1 < args.Length: chapTemplate = args[++i]; break;
                    // C4 P1-1：--help 分三层 —— 富文本（默认）/ --help all|advanced|dev（按类别列全量）/ --help <开关>；--help --audit 做目录审计
                    case "--help" or "-h": return CliHelp.Dispatch(args, PrintHelp);
                    case "--ignore-unknown": ignoreUnknown = true; break;
                    default:
                        // ★ 以前 switch 没有 default：写错的开关被**静默忽略**（--chapterr 之类 ⇒ 按默认章节部署，A3 F02）。
                        // 这里只收集，循环结束后统一报错（≤5 行 + 拼写建议），退出码 2。
                        if (args[i].StartsWith("--", StringComparison.Ordinal))
                        {
                            // 缺取值的情形已由上面的预扫描记录；这里只处理「未知开关」。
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

            // P0-2：--chapter 取值合法性（缺值已由 P0-4 预扫描覆盖）：非法值 exit 2，不再静默落到错误路径。
            // 先接受数字简写：--chapter 2 / ch2 / chapter_2 → chapter2（用户和脚本都常这么写，
            // 以前会被判「无效章节: 2」而整条命令拒掉）。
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

            var gameRoot = EffectiveGameRoot(args);
            // builder-cli-011：显式 --game 指向不存在的目录时，以前只读命令也会静默 exit0（空数据 / 全 missing）。
            if (!string.IsNullOrWhiteSpace(gameRootArg) && !Directory.Exists(gameRootArg))
            {
                Console.WriteLine(L("[错误] --game 指定的游戏目录不存在: {0}", gameRootArg));
                Console.WriteLine(L("       请确认路径（应包含 DELTARUNE.exe 或 data.win）。"));
                return 2;
            }
            // builder-cli-012：--json 只对一部分命令生效；其余命令以前静默忽略，现在明确提示（stderr，不污染 stdout）。
            if (jsonOut && !JsonCapable(cmd))
                Console.Error.WriteLine(L("[提示] --json 对 {0} 不生效，已忽略；用 --help 查看支持 --json 的命令。", cmd ?? L("（无主命令）")));
            // 纯 JSON 命令：stdout 不能混进「游戏根」这类人读行（GUI / 外部脚本直接 JsonDocument.Parse）。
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
                "import-bside" => BSide.Import(gameRoot, new BSide.ImportOptions
                {
                    Source = importPath!,
                    Chapter = chapterExplicit ? ChapterNum(chapter) : 0,   // 没显式 --chapter 就从文件名识别（filech2 → 2）
                    Slot = slotExplicit ? bsideSlot : -1,
                    Name = string.IsNullOrWhiteSpace(bsideName) ? null : bsideName,
                    Apply = !bsideTemplateOnly,
                    AllSlots = bsideAllSlots,
                }),
                "make-bside" => BSide.MakeBSideSave(gameRoot, ChapterNum(chapterExplicit ? chapter : "chapter2"), bsideSlot, bsideAllSlots),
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
                // 位置参数省略时默认分析当前章节的 data.win（与 --info/--doctor 一致）
                "font-probe" => FontProbe.Run(string.IsNullOrEmpty(importPath) ? Paths.ChapterDataWin(gameRoot, ReadChapter(chapter, chapterExplicit)) : importPath, string.IsNullOrEmpty(mapOut) ? Path.Combine(Paths.NeutraledRoot(gameRoot), ".tmp", "fontprobe") : mapOut),
                "make-cjk-font" => MakeCjkFontCli(gameRoot, importPath),
                "font-native" => FontNative.RunCli(gameRoot, ReadChapter(chapter, chapterExplicit), importPath, mapOut, FontSource),
                "doctor" => DoctorCli(gameRoot),
                "smoke" => SmokeCli(gameRoot),
                    "selftest" => SelfTest.Run(gameRoot, ReadChapter(chapter, chapterExplicit), selfTestNoLaunch),
                    "probe-timeline-runtime" => TimelineRuntime.RunProbe(gameRoot, ReadChapter(chapter, chapterExplicit)),
                "api-doc" => ApiDoc.Generate(gameRoot),
                "new-mod" => Scaffold.Create(gameRoot, modName, author, ReadChapter(chapter, chapterExplicit)),
                // 参数里的 --chapter 默认值是 root（P0-2）；new-chapter 的基底默认第一章（只有显式 --chapter 才改）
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
                // UX-24 别名（--send-keys/--send-text 映射到 focus-test）缺少 exe 时不再让空路径异常冒到顶层 catch 打印栈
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
                // C4 P1-4：备份语义收敛入口（--verify-backup / --repair-backup / --restore-chapter 仍是别名）
                "backup-status" => BackupStatus.Cli(gameRoot, jsonOut),
                "baseline" => BaselineSub(gameRoot, baselineSub, chapter, chapterExplicit, backupFrom, dryRun, jsonOut),
                "deploy-state" => DeployState.Cli(gameRoot, chapterExplicit ? chapter : "all", jsonOut),
            "frontend-matrix" => FrontendMatrix.Cli(gameRoot, jsonOut),
                // C4 P1-8 / P1-5：配置与语言的单一事实源
                "config-keys" => ConfigSchema.CliKeys(gameRoot, jsonOut),
                "config-get" => ConfigSchema.CliGet(gameRoot, configArg, jsonOut),
                "config-set" => ConfigSchema.CliSet(gameRoot, configArg, jsonOut),
                "config-migrate" => ConfigSchema.CliMigrate(gameRoot, dryRun, jsonOut),
                "lang-resolve" => ConfigSchema.CliLangResolve(gameRoot, cliLang, jsonOut),
                "lang-migrate" => ConfigSchema.CliLangMigrate(gameRoot, dryRun, jsonOut),
                "gen-docs" => CliHelp.GenDocs(gameRoot, packsOut, genDocsCheck),
                "sprite" => SpriteInfo(gameRoot, ReadChapter(chapter, chapterExplicit), spriteQuery!),
                "listsprites" => ListSprites(gameRoot, ReadChapter(chapter, chapterExplicit), spriteQuery!),
                // C4 P1-3：旧名是别名 —— 打 [deprecated] 后走同一实现（--fetch-mod 保留“取最大文件”的行为）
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

    // ---- C4 P0-2：默认目标合理化（2026-10-31）--------------------------------
    // 旧行为：全局 --chapter 默认 chapter4 —— 裸 --deploy 会悄悄部署第 4 章，只读命令也默认第 4 章。
    // 现在分三类，且写命令/只读命令的目标会在首行打印「目标: …」：
    //   写命令（deploy/restore）未指定 --chapter → root；显式 --chapter chapterN → root + chapterN
    //     （与 --launch 的「先 root 再章节」对齐；--no-root 只部署该章）；
    //   只读命令（info/verify/dump/list/...）未指定 --chapter → chapter1；
    //   导入/基底类（import-delta/fetch/pack/...）保留 chapter4 作为**显式兼容默认**（不再是全局默认）。
    private const string ImportBaseChapter = "chapter4";

    /// <summary>只读命令的目标章节：没显式给 --chapter 时默认 chapter1（P0-2）。</summary>
    private static string ReadChapter(string chapter, bool explicitChapter) => explicitChapter ? chapter : "chapter1";

    /// <summary>导入/基底类命令的兼容默认章节：没显式给时仍是 chapter4（与旧行为一致，但不再是全局默认）。</summary>
    private static string ImportChapter(string chapter, bool explicitChapter) => explicitChapter ? chapter : ImportBaseChapter;

    /// <summary>--deploy 的目标解析（P0-2）：默认 root；显式单章 = root + 该章；--no-root 只部署该章。</summary>
    /// <summary>合法目标：root / all / chapter1..chapterN（P0-2 校验用）。</summary>
    /// <summary>--chapter 的数字简写归一化：`2` / `ch2` / `chapter_2` / `chapter-2` → `chapter2`。
    /// 认不出返回 null（由调用方按非法值处理）。只做形态归一，合法性仍由 IsChapterTarget 判定。</summary>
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
        // UX-02 / builder-cli-006：以前接受 chapter1..chapter9 任意数字 ⇒ --deploy --chapter chapter9
        // 会先完整部署 root、再报「找不到 chapter9_windows\data.win」exit 1（半途写盘）。
        // 合法目标收敛为「root / all / 磁盘上真实存在的官方章（AllChapters）」。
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

    /// <summary>builder-cli-012：支持 --json 的主命令（会输出机器可读段）。不在这里的命令加 --json 时明确提示忽略。</summary>
    private static bool JsonCapable(string? cmd) => cmd is
        "mod-list" or "search" or "route-probe" or "install-id" or "install-url" or "fetch" or "fetch-mod"
        or "deploy-state" or "verify-backup" or "backup-status" or "baseline" or "frontend-matrix"
        or "config-keys" or "config-get" or "config-set" or "config-migrate" or "lang-resolve" or "lang-migrate"
        or "restore" or "restore-session";

    /// <summary>stdout 必须是纯 JSON（不能混「游戏根」这类人读行）的命令。</summary>
    private static bool PureJson(string? cmd) => cmd is
        "mod-list" or "search" or "route-probe" or "install-id" or "install-url" or "fetch" or "fetch-mod" or "restore" or "restore-session";

    /// <summary>--focus-test 缺 exe 时的用法提示（--send-keys/--send-text 是它的选项，必须同时给 exe）。</summary>
    private static int FocusTestUsage()
    {
        Console.WriteLine(L("[错误] --focus-test 需要 exe 路径（--send-keys / --send-text / --send-f2 / --keep 是它的选项）"));
        Console.WriteLine(L("       用法: ntl-gui.exe --focus-test <exe> [--send-f2] [--send-keys 按键] [--send-text 文本] [--keep]"));
        return 2;
    }

    private static int Unknown(string[] args)
    {
        // 计划（C4 P0-4）：未知命令/缺命令不再打 125 行 help，最多 5 行 + 最常用命令提示。
        if (args.Length == 0) { PrintHelp(); return 0; }   // 裸跑 = 看帮助，退出码 0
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
        lines.Add(L("  存档 / B 面（详见 bside/README.txt）:"));
        lines.Add(L("  --import-bside <存档> [--chapter chapterN] [--slot S] [--save-name <名字>] [--all-slots] [--template-only]"));
        lines.Add(L("                                  导入一份真实 B 面存档：按**实际章节**改名成 bside/chapterN.sav，"));
        lines.Add(L("                                  把玩家名字（≤12 个字母）写进存档第 1 行，直接落到槽位并标记 dr.ini 的 SideB"));
        lines.Add(L("  --make-bside --chapter N [--slot S|--all-slots]   用模板生成 B 面存档（先用你自己导入的，再用随包默认模板；都没有就标记现有存档）"));
        lines.Add(L("                                  模板位置：bside/templates/chapterN.sav 随包分发；bside/chapterN.sav 是你自己导入的（不进发布包）"));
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

    /// <summary>UX-01：手写帮助正文尚未覆盖的开关名（PrintHelp 用它生成「其余开关」索引）。</summary>
    private static List<string> BaseMissingHelpSwitches(List<string> lines)
    {
        var text = string.Join("\n", lines);
        return CliCatalogDetails.All.Select(e => e.Name)
            .Where(n => text.IndexOf(n, StringComparison.Ordinal) < 0)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>UX-01：渲染后的默认 --help（正文 + 自动补的「其余开关」索引）仍未覆盖的开关。
    /// 正常情况下应为空 —— --help --audit 用它证明「默认帮助没有漏开关」。</summary>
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

    /// <summary>守候"外部引擎章节"的启动请求。
    /// 为什么需要它：实测这个 GameMaker 运行时**没有任何启动进程的内置函数**
    /// （execute_program / execute_shell / os_start_process / url_open 都不存在），
    /// 所以游戏自己拉不起 Kristal。协议改成：游戏在章节选择里选中外部章节时
    /// 写 Neutraled\launch-request.json 然后退出；本进程看到请求就把 ke 拉起来。
    /// 用户在 GUI 里点「部署并启动」时会在后台起一个本命令；关掉窗口即停止守候。</summary>
    /// <summary>确保 Kristal 引擎有中文字形回退。
    ///
    /// 背景：Kristal 的 assets/fonts/main.json 里字体回退链只到**日文像素字体 ja_main**，
    /// 简体中文项目（如 Frostveil）里 ja_main 缺失的字会整片画不出来，表现为
    /// "菜单中文散乱 / 字号不一致"（实测）。这里补一层中文字体回退：
    ///   main → ja_main(像素) → ntl_cjk(黑体，只在缺字时用)
    /// 回退字号取主字体的 1/2 —— 像素字体的"名义字号"约为视觉高度的两倍，直接用同号会明显偏大。</summary>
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
                    if (cand.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)) continue;  // LÖVE 不吃 TTC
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

    /// <summary>隐藏窗口期间，游戏可能弹出 Code Error 这类模态对话框（类名 #32770）。
    /// 必须把它们显示出来 —— 否则玩家看不到错误，只知道"游戏卡住了"（实测踩过）。</summary>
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
                if (cls.ToString() == "#32770")            // 标准对话框
                {
                    ShowWindow(h, 5);                      // SW_SHOW：让报错看得见
                    SetForegroundWindow(h);
                    Console.WriteLine(L("  ⚠ 检测到游戏弹出的对话框（Code Error）—— 已显示出来，请查看"));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    /// <summary>DELTARUNE 主窗口句柄。
    /// ⚠ 不能用 Process.MainWindowHandle：**窗口被隐藏后它返回 0**（实测），
    ///   于是"恢复显示"永远找不到窗口 → 游戏永久隐藏。改用枚举窗口 + 类名 YYGameMakerYY。</summary>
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
                    return false;                  // 找到主窗口就停
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return found;
    }

    /// <summary>把焦点交给刚拉起的外部引擎窗口。
    /// ⚠ 隐藏 DELTARUNE 窗口**不会**转移焦点 —— 焦点还在游戏上，于是按键（含 F2）都送进那个隐藏窗口，
    ///   玩家在 Kristal 里按 F2 毫无反应（用户实测）。所以拉起后要主动聚焦它。</summary>
    /// <summary>把焦点交给刚拉起的外部引擎窗口。
    /// ⚠ 两个坑都踩过（用户实测反馈）：
    ///   ① 隐藏 DELTARUNE 窗口**不会**转移焦点 —— 焦点还在游戏上，按键（含 F2）全进了那个隐藏窗口；
    ///   ② 后台进程**直接 SetForegroundWindow 会被 Windows 静默拒绝**（返回 false 没人看），
    ///      于是日志写着"已把焦点交给外部引擎窗口"，其实前台还在游戏上 → F2 自然没反应。
    ///   现在走 WinFocus 的组合拳，并且**每步都用 GetForegroundWindow 复核**，失败就如实报告。</summary>
    private static void FocusExternalWindow(System.Diagnostics.Process proc)
    {
        // 放到后台线程里做：要持续抢 15 秒左右（引擎加载完会重建窗口），不能卡住守候主循环。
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

    /// <summary>进入外部章节时藏起游戏窗口（任务栏一起消失），退出后恢复并置前。</summary>
    private static void SetGameWindowVisible(bool visible)
    {
        try
        {
            var h = GameWindow();
            if (h == IntPtr.Zero) return;
            if (visible) { ShowWindow(h, 5); ShowWindow(h, 9); WinFocus.ForceForeground(h); }  // SW_SHOW + SW_RESTORE + 真置前
            else { ShowWindow(h, 0); }                                                     // SW_HIDE
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>守候进程必须**静默**：隐藏控制台窗口 + 日志改写到文件（用户要求无窗口、无弹窗）。</summary>
    private static void GoSilent(string gameRoot)
    {
        try
        {
            if (Platform.IsWindows)                    // GetConsoleWindow 是 kernel32 专有：非 Windows 上不该调用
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

    /// <summary>默认的外部章节 exe（清单里的第一个；冰封帷幕就是它）。</summary>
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

    /// <summary>控制台用的中文字体：优先 Neutraled 自带，其次 Kristal 工程里的，最后系统黑体。</summary>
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

    /// <summary>--kristal-console [exe]：给**没有源码的融合版 Kristal 成品**（冰封帷幕这类）装上 Neutraled 控制台。
    /// 为什么必须改 exe：融合包的 mods/ 打包在 exe 内部，磁盘上的 mods/ 目录根本不会被扫描
    /// （实测把 mod 放进 exe 同级的 mods/ 与 LOVE 存档目录，mod.lua 都不执行）。
    /// 做法是往它内嵌的 zip 里**追加**一个库（mods/&lt;激活mod&gt;/libraries/ntlconsole/），原条目一个不动。</summary>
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

    /// <summary>--kristal-ensure [exe]：只在"缺控制台/控制台过期"时注入（守候启动前调用的就是它）。</summary>
    private static int KristalEnsureCli(string gameRoot, string? exeArg)
    {
        var exe = exeArg ?? ExternalExeDefault(gameRoot);
        if (string.IsNullOrEmpty(exe)) { Console.WriteLine(L("  [错误] 没指定 exe")); return 1; }
        var libDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal", "ntlconsole");
        // builder-cli-014：以前对非融合 exe 静默 exit 0（和 --kristal-console 的明确报错不一致）→ 对齐为 exit 1 + 原因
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

    /// <summary>已部署的 chapters.json 里所有外部章节的 exe 名（不含扩展名）——
    /// 恢复逻辑用它判断"外部引擎还在不在跑"。
    /// ⚠ 别用 chapters-external.json：那是**手动注册**的清单，本机根本没有（实测为空 → 恢复静默失效）。</summary>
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

    /// <summary>游戏读得到的存档区目录（GM 会把相对路径重定向到这里）。</summary>
    private static string SaveAreaNtl() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE", "Neutraled");

    /// <summary>"外部引擎正在跑"标记：游戏每帧检查它来屏蔽自己的输入
    /// （否则玩家在 Kristal 里打字会漏进章节选择 —— 本次实测复现过）。</summary>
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

    /// <summary>把「外部引擎已退出」告诉常驻中的 DELTARUNE（写标记文件，它每帧检测 → 0 秒回程）。</summary>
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

    /// <summary>★ 守候重启/上次会话残留时的自救：如果启动时发现 **DELTARUNE 窗口是隐藏的**，
    /// 说明有一局外部章节正在跑而没人负责收尾（改 builder 要重启守候 → 实测踩过）——
    /// 于是接管监视外部引擎进程，等它退出后恢复窗口 + 写回程标记。
    /// 不做这件事的后果：游戏永远停在隐藏状态，玩家以为卡死了。</summary>
    private static void RecoverHiddenGame(string gameRoot)
    {
        try
        {
            if (System.Diagnostics.Process.GetProcessesByName("DELTARUNE").Length == 0) return;
            var h = GameWindow();                                   // 隐藏时 MainWindowHandle = 0 → 必须枚举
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
                    System.Threading.Thread.Sleep(3000);            // 先给主循环机会处理"刚按下的启动请求"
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
        // ★ 单实例：守候现在有四个入口会拉起它（开机自启 / 解锁与每分钟兜底 / GUI / 启动游戏前），
        //   重复启动必须无害 —— 两个守候会同时抢同一个 launch-request.json（一个读到、另一个读到空）。
        //   必须在 GoSilent 之前判断：输掉的那个进程不该隐藏窗口、也不该往日志里灌东西。
        using var single = WatchAutostart.TryAcquireWatcherMutex();
        if (single == null)
        {
            Console.WriteLine(L("  已有守候进程在运行，本进程退出"));
            return 0;
        }
        GoSilent(gameRoot);
        EnsureKristalCjkFallback(Path.Combine(gameRoot, "Kristal-main"));
        RepairSaveLinks(gameRoot);      // ★ 存档联接悬空 → 运行时目录不可写（用户主诉「无存档进不了 Kristal」）
        RecoverHiddenGame(gameRoot);
        // ★ 坑：GameMaker 的 file_text_open_write 会把路径**重定向进存档区**
        //   （实测写 "E:\...\Neutraled\launch-request.json" 实际落在
        //    %LOCALAPPDATA%\DELTARUNE\Neutraled\launch-request.json），所以两处都要找。
        var reqs = new List<string>
        {
            Path.Combine(Paths.NeutraledRoot(gameRoot), "launch-request.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "DELTARUNE", "Neutraled", "launch-request.json")
        };
        // ⚠ 以前这里会把**遗留请求**直接删掉 —— 于是"游戏先写了请求、守候才起来"的情况永远丢失（实测踩过）。
        //   改成什么都不做：主循环的 reqs.FirstOrDefault(File.Exists) 会正常处理它。
        // 守候重启：若确实没有外部引擎在跑，清掉过期的"外部运行"标记（否则游戏会一直被屏蔽输入）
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
        int healTick = 0;                               // ★ 每 12 次轮询（≈5 秒）检查一次存档联接是否悬空
        System.Diagnostics.Process? extProc = null;      // 正在运行的���部引擎（Kristal）
        while (DateTime.Now < deadline)
        {
            System.Threading.Thread.Sleep(400);   // 轮询间隔（原 1500ms：退出检测白等）

            if (++healTick >= 12) { healTick = 0; RepairSaveLinks(gameRoot); }   // ★ 守候期间持续自愈（玩家删存档/删目录后 5 秒内恢复）
            var req = reqs.FirstOrDefault(File.Exists);
            if (req != null)
            {
                System.Threading.Thread.Sleep(300);   // 等请求文件落盘（原 800ms）            // 等游戏把文件写完
                string txt;
                try { txt = File.ReadAllText(req); } catch { continue; }
                try { File.Delete(req); } catch { }
                try
                {
                    var o = JsonNode.Parse(txt) as JsonObject;
                    // ★ 面板里的「重新部署并重启」：游戏只能写请求文件（本运行时没有任何启动进程的内置函数），
                    //   守候进程在这里消费它 —— 先等游戏进程退出（data.win 被占用时部署会失败），再跑一次 --deploy-all。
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
                    // 启动前顺手确保控制台是最新的（此刻 exe 没在运行，不会被占用）
                    FuseZip.EnsureConsole(exe, Path.Combine(Paths.NeutraledRoot(gameRoot), "kristal", "ntlconsole"), FindCjkFont(gameRoot));
                    extProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                    {
                        Arguments = args,
                        UseShellExecute = false,
                        WorkingDirectory = Directory.Exists(cwd) ? cwd : (Path.GetDirectoryName(exe) ?? "")
                    });
                    Console.WriteLine(L("  ✅ 已启动（Kristal 用的是它自己的存档目录）"));
                    Console.WriteLine(L("     玩完关掉外部引擎后，会自动把 DELTARUNE 拉回章节选择"));
                    SetExternalRunning(true);           // ① 告诉游戏"外部引擎在跑"→ 它屏蔽自己的输入
                    SetGameWindowVisible(false);        // ② 先把游戏窗口藏起来（任务栏也一起消失）—— 前台空出来更容易抢
                    if (extProc != null) FocusExternalWindow(extProc);   // ③ 再把焦点交给外部引擎（否则 F2 等按键都进了隐藏的游戏）
                }
                catch (Exception ex) { Console.WriteLine(L("  [警告] 启动外部引擎失败: {0}", ex.Message)); }
                continue;
            }

            // ★ 外部引擎（Kristal）运行期间：安静等待，别把"游戏已退出"当成收工条件
            if (extProc != null)
            {
                if (!extProc.HasExited) { ShowHiddenGameDialogs(); System.Threading.Thread.Sleep(500); continue; }
                Console.WriteLine(L("  ◀ 外部引擎已退出"));
                SetExternalRunning(false);
                SetGameWindowVisible(true);             // 恢复窗口并置前
                // ★ 优先走"常驻回程"：DELTARUNE 没退出的话，只要写个标记文件，
                //   它每帧检测到就会把控制权还回来（0 秒）—— 省掉 Steam 重新拉起 + GameMaker 引擎初始化 ≈33 秒。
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
                sawGame = true;                                  // 常驻模式下游戏一直在跑，别重复打印"已启动"
                System.Threading.Thread.Sleep(400);   // 外部引擎退出 → 立刻回 DELTARUNE（原 3000ms）
                continue;
            }

            var g = System.Diagnostics.Process.GetProcessesByName("DELTARUNE");
            if (g.Length > 0) { if (!sawGame) { sawGame = true; Console.WriteLine(L("  ▶ 游戏已启动，守候中...")); } }
            else if (sawGame)
            {
                System.Threading.Thread.Sleep(2500);            // 给请求文件一点落盘时间
                if (reqs.Any(File.Exists)) continue;
                // ⚠ 不要自杀！守候是**常驻服务**（开机自启 + 桌面启动器都会用它）：
                //   常驻模式下游戏本来就可能"看起来退出"（切换章节会换进程），
                //   一旦退出就没人监听后续的外部章节请求了（实测：秒回成功一次后守候就没了）。
                Console.WriteLine(L("  ◀ 游戏暂时不在运行 —— 继续守候（等它回来）"));
                sawGame = false;
                continue;
            }
        }
        return 0;
    }

    /// <summary>把"外部引擎章节"（Kristal 项目）装进它自己引擎的 mods/ 目录。
    /// 项目本体在导入时被完整保留在 mod 的 kristal/ 子目录里 —— 自包含、可随 mod 搬走。
    /// 这样章节选择里选中它时，Neutraled 只是"退出游戏 + 拉起那个引擎"，插件/进度全原生。</summary>
    /// <summary>处理 mod 作者自报的适配程度（mod.json 的 ntl_adapt）。
    ///
    /// 设计原则：**宁可慢，不可错**。
    ///   1) level=fast 展开成逐项布尔；
    ///   2) 逐条**校验声明与实际内容是否相符**，不符就忽略该条并响亮警告；
    ///   3) 只有**所有**启用的 mod 都声明「快速档下功能正常」时，才整体切到快速档
    ///      （跳过部署里最贵的"输入函数重定向"，chapter5 约 20 秒）；
    ///   4) 打印适配报告，让玩家和作者都看得到到底加速了什么、代价是什么。</summary>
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

            // ---- 校验：声明必须与实际内容相符 ----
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

    /// <summary>把 "chapter5" 这类章节名转成数字（root=0，无法识别返回 -1）。</summary>
    private static int ChapterNumber(string? chapter)
    {
        if (string.IsNullOrEmpty(chapter)) return -1;
        if (chapter.Equals("root", StringComparison.OrdinalIgnoreCase)) return 0;
        var digits = new string(chapter.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : -1;
    }

    /// <summary>文件指纹（大小 + 修改时间）—— 用于按内容缓存"只取决于文件内容"的计算结果。</summary>
    private static string FileFp(string path)
    {
        try { var fi = new FileInfo(path); return fi.Length + "@" + fi.LastWriteTimeUtc.Ticks; }
        catch { return "?"; }
    }

    /// <summary>包指纹：大小 + 修改时间（包变了才重新导入）。</summary>
    private static string? Fingerprint(string file)
    {
        try { var fi = new FileInfo(file); return fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; }
        catch { return null; }
    }

    /// <summary>已成功导入过的包清单（--import-all 幂等用）。</summary>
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

    /// <summary>外部章节清单的指纹（进部署签名用）。</summary>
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
    /// 缓存/启动路径的 mod 列表：与部署一样解析「多整包共存」，把本章差异层加进来。
    /// launch 的扫描用 allChapters=true（缓存键同时覆盖 root 与章节产物），因此只对
    /// 「本章/无章节」的 mod 做解析，避免把其它章节的整包也转成层；其余章节的条目原样保留。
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

    /// <summary>--add-external &lt;exe&gt; [名字] [--ext-args ...]：把任意可执行文件注册成
    /// **外部章节**（章节选择器里能选、选中后退出 DELTARUNE 并拉起它）。
    /// 用途：像「冰封帷幕」这种**打包好的成品**（fused LÖVE exe，没有工程源码）也能作为章节玩。
    /// 原理与 Kristal 章节一致：写 Neutraled/launch-request.json + game_end()，由守候进程拉起。</summary>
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

    /// <summary>并行度：默认 min(4, 核数/2)（每个 worker 是一个独立进程，互不共享静态状态）。</summary>
    /// <summary>默认并行度。**分阶段不同**（都实测过）：
    ///   部署：章节互相独立、以 229MB 级 I/O 为主 → 6 路最好（4 路 64s → 6 路 55-57s）；
    ///   转换：压缩包解压 + data.win 解析混合，抢 IO 严重 → 6 路反而更慢（50s → 94s），4 路最优。
    /// 用户可用 --jobs 覆盖。</summary>
    private static int JobsOrDefault(bool forImport = false)
    {
        if (Jobs > 0) return Jobs;
        var cap = Math.Max(2, Environment.ProcessorCount - 2);
        return forImport ? Math.Max(2, Math.Min(4, cap)) : Math.Max(2, Math.Min(6, cap));
    }

    /// <summary>--deploy-all [--jobs N]：并行部署 root + 所有已存在的章节。
    /// 各章节产物是不同文件、互不依赖 → 并行是安全的；每个 worker 起独立进程，
    /// 避免共享 Injector/ScanMods 等静态状态。</summary>
    private static int RunParallelDeploy(string gameRoot)
    {
        // -1) 存档联接自愈：用户为了"无存档"删掉 Neutraled/saves/<名>/ 会让联接悬空，
        //     运行时目录整个不可写（连 dr-api.log 都没有）→ 外部章节点了没反应。先补建目标目录。
        RepairSaveLinks(gameRoot);

        // 0) 更新检测（并行开始之前只做一次）：检测到游戏更新/整包基底漂移时只提示并停止，
        //    除非用户显式 --yes（--yes 会先 --adopt-current 采纳当前原版，再继续）。
        if (!NoUpdateCheck && !GameUpdate.Gate(gameRoot, Yes, "deploy-all")) return 2;

        // 槽位不再硬编码 1..7：游戏更新可能带来 chapter6/7/8…（含 DLC），
        // 一律以「磁盘上真实存在 chapterN_<suffix>/data.win」为准动态发现。
        var discovered = GameUpdate.DiscoverChapters(gameRoot);
        var chapters = new List<string> { "root" };
        foreach (var ch in discovered) if (!chapters.Contains(ch)) chapters.Add(ch);
        // 未确认的新章节（游戏更新后才出现的）默认**只登记不注入**：确认方式 --adopt-current --yes
        var unconfirmed = chapters.Where(c => c != "root" && !GameUpdate.IsConfirmed(gameRoot, c)).ToList();
        if (unconfirmed.Count > 0)
        {
            chapters = chapters.Where(c => !unconfirmed.Contains(c)).ToList();
            Console.WriteLine(L("  [更新检测] 跳过未确认的新章节: {0}（确认后才注入：--adopt-current --yes）", string.Join(", ", unconfirmed)));
        }
        // 按产物体积**降序**启动：并行时关键路径 = 最大那一章，先开它才不会拖尾
        chapters = chapters.OrderByDescending(c =>
        {
            try { var f = Paths.ChapterDataWin(gameRoot, c); return File.Exists(f) ? new FileInfo(f).Length : 0; }
            catch { return 0L; }
        }).ToList();
        // 0.5) 原版基线（backup）先由父进程逐章校验/登记一次，再并行起 worker：
        //      worker 会各自调用 PrepareForDeploy，若父进程没先做，多个进程会同时写 baseline.json /
        //      同时补 backup 副本，互相踩（这类竞态的表现就是「5/6 章成功」）。父进程做完后 worker 只会读到 Ok。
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
        // ⚠ --base-mod 必须转发给 worker：否则 `--deploy-all --base-mod X` 看起来生效了、其实每个 worker
            //   都按默认顺序挑基底（本机 6 个整包 mod，汉化包就永远选不上 → 章节里中文全是空白，实测踩过）
            var baseArg = string.IsNullOrEmpty(BaseModId) ? "" : " --base-mod " + BaseModId;
            // 子进程不再各自检测/采纳（父进程已判定过），否则并行写 backup 会互相打架
            const string updArg = " --no-update-check";
            // ⚠⚠ --game 也必须转发给 worker：worker 不带 --game 会**自己自动探测游戏目录**，
            //   于是 `--deploy-all --game <别的目录>` 的每个 worker 都去改**真机游戏**（实测踩过：
            //   沙箱里跑 --deploy-all，真机 root/chapter1/chapter2 的 data.win 被重写、mtime 与沙箱
            //   每项用时一一对应）。凡是要用 --game 做隔离/多开，就绝不能漏这一项。
            var gameArg = " --game \"" + gameRoot + "\"";
            // ⚠ worker 一律 --no-timelines：时间线只有 3 个产物目录，6 个 worker 各跑一遍 = 6 路并发抢同一个
            //   data.win、互相覆盖各自的 .ntl-deploy-*.sig（实测是 --deploy-all 慢与时间线反复重建的主因之一）
            // ⚠ worker 必须带 --no-root：P0-2 起「--deploy --chapter X」= root + X，
            //   而 6 个 worker 同时部署 root 会抢同一个临时文件 data.win.ntl-tmp（实测 5/6 章失败）。
            //   root 自己也是列表里的一员，不需要别人替它部署。
            var rc = RunParallel(chapters.Select(c => "--deploy --chapter " + c + " --no-root" + forceArg + baseArg + updArg + gameArg + " --no-timelines").ToList(),
                           chapters, L("部署"), JobsOrDefault());

            // 平行时间线统一由父进程部署一次（串行；worker 已用 --no-timelines 跳过）
            try
            {
                var tlModsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
                const string tlChapter = "chapter1";
                LastAllMods = Mods.ScanMods(tlModsRoot, tlChapter, includeDisabled: false, allChapters: true);
                LastRegistry = Chapters.BuildRegistry(LastAllMods, tlChapter, gameRoot);
                Console.WriteLine(L("===== 平行时间线（由父进程统一部署，worker 已跳过） ====="));
                var tlBlocked = DeployTimelines(gameRoot, tlChapter);
                // ★ 守卫拦下 ≥1 条时间线 ⇒ 整个 --deploy-all 退出码非零
                //   （t31 复核 F1：过去返回值被丢弃，拦下了也照样 exit 0）
                if (tlBlocked > 0) rc = 1;
            }
            catch (Exception ex) { Console.WriteLine(L("[警告] 时间线部署失败: {0}", ex.Message)); }
            return rc;
    }

    /// <summary>--import-all &lt;目录&gt; [--jobs N]：并行转换目录下所有包。</summary>
    private static int RunParallelImport(string gameRoot, string dir)
    {
        // builder-cli-002：相对路径曾经原样传给 worker，而 worker 的 cwd 是 builder exe 目录
        // ⇒ `--import-all fixtures\\x` 父进程列得出文件、两个 worker 都「找不到包」（0/2）。这里统一转绝对路径。
        var fullDir = Path.GetFullPath(dir);
        if (!Directory.Exists(fullDir)) { Console.WriteLine(L("找不到目录: ") + dir); return 1; }
        var exts = new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".xdelta", ".win", ".ntlmod" };
        var all = Directory.GetFiles(fullDir)
            .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => new FileInfo(f).Length)      // 小的先跑，长尾更短
            .ToList();
        if (all.Count == 0) { Console.WriteLine(L("目录里没有可导入的包: ") + dir); return 1; }

        // builder-cli-015：插件型 Kristal 包（只有 mod.lua）不能独立导入。以前报的是
        // <游戏根>\\Neutraled\\.tmp\\modimp-<guid> 的内部路径、也没有「该挂到宿主工程」的提示。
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
            return pluginOnly > 0 ? 1 : 0;   // 插件型包没被导入过，不能因此报「全绿」
        }
        var codes = new System.Collections.Concurrent.ConcurrentBag<(string label, int code)>();
        var rc = RunParallel(files.Select(f => "--import-mod \"" + f + "\" --game \"" + gameRoot + "\"").ToList(),
                             files, L("转换"), JobsOrDefault(), codes);
        // builder-cli-003：只有 worker exit 0 的包才进清单（以前无条件写 → 下次「未变化」跳过，失败被永久假绿）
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

    /// <summary>builder-cli-015：zip/ntlmod 里只有 mod.lua、没有任何可独立导入的入口（mod.json / modding.xml / data.win）
    /// ⇒ 插件型 Kristal mod，不能单独转换成独立章节/游戏 mod。</summary>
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

    /// <summary>把一组命令放进若干子进程并行跑，打印每项用时与总用时。</summary>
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
                        // ⚠ 子进程 stdout 原本被直接丢弃 → 并行部署失败时只剩一行「[失败] chapter1」，
                        //   看不到真正原因（实测踩过：只能手动单跑该章复现）。失败时补打尾部 12 行 + stderr。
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

    /// <summary>--extract &lt;压缩包&gt; &lt;目标目录&gt;：解压任意格式（zip/7z/rar/tar/gz）。</summary>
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

    /// <summary>--make-cjk-font：生成中文字体包（默认输出 Neutraled/fonts，部署时自动导入）。</summary>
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
            // 增量化：大小 + 修改时间都相同就认为没变，跳过复制。
            // （外部章节的项目文件在每次部署都会被搬一遍，350+ 个文件里有 99% 是没变的）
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

    /// <summary>只查冲突不部署（CI / GUI 友好）：退出码 0=无冲突，2=有 Error 级冲突。</summary>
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

    /// <summary>--export-shaders &lt;data.win&gt; &lt;mod 章节目录&gt; [--base &lt;基线&gt;]
    /// 把着色器导出成资源包（写进 &lt;mod 章节目录&gt;/shaders/&lt;名字&gt;.json）。
    /// ★ 着色器是唯一「既没有资源包通道、又不能只靠代码」的资源：缺了它，滤镜类 mod 静默失效
    ///   （asset_get_index 返回 -1，日志一个字都没有）。percentage [color] 就是这么失效的。</summary>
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
        // 返回值是"导出个数"，**不能**当退出码（几十个会被截成 1，脚本误判失败）
        if (n < 0) { Console.WriteLine(L("  [错误] 导出失败")); return 1; }
        Console.WriteLine(L("  导出着色器: {0} 个", n));
        return 0;
    }

    /// <summary>导出资源包（精灵/声音/字体）到 mod 目录，供叠加到任意基底。</summary>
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
        // 返回值是"导出资源数"，**不能**当进程退出码用（2001 会被截成 1，脚本会误判失败）
        if (exported < 0) { Console.WriteLine(L("  [错误] 导出失败")); return 1; }
        Console.WriteLine(L("  导出资源总数: {0}", exported));
        return 0;
    }

    private static readonly string[] AllChapters = { "chapter1", "chapter2", "chapter3", "chapter4", "chapter5", "root" };

    /// <summary>最近一次主部署扫描到的全部 mod / 生成的注册表（供时间线部署使用）。</summary>
    /// <summary>诊断开关：设为 true 时不改存档名（用于对比测试）。</summary>
    public static bool DisableSaveRename = false;

    /// <summary>--base-mod &lt;id&gt;：一章只能有一个整包 data.win 基底，用它显式指定哪个 mod 当基底。</summary>
    public static string? BaseModId = null;

    private static List<ModEntry> LastAllMods = new();
    private static List<ChapterEntry> LastRegistry = new();

    private static int DeployAll(string gameRoot, string chapter)
    {
        // ★ 部署前先修"存档联接悬空"：悬空时游戏运行时目录整个不可写（连 dr-api.log 都没有），
        //   症状看起来像 mod 坏了。只补建**空目录**，不动任何现有存档。
        RepairSaveLinks(gameRoot);

        // ★ 装/更新完就顺手确认"守候进程"在跑：外部章节（Kristal 等）在游戏内**没有**启动进程的
        //   内置函数（url_open / os_start_process 在这个运行时里一个都不存在），只能由守候进程去
        //   消费 launch-request.json。部署完它就在跑 → 玩家之后直接用 Steam 启动游戏也能进外部章节。
        //   没有任何外部章节（配了 exe 的）时它什么都不做，也不会白起一个常驻进程。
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

    private static int RestoreChapter(string gameRoot, string chapter, bool dryRun = false)
    {
        var win = Paths.ChapterDataWin(gameRoot, chapter);

        // 还原前先确认「要拿来还原的那份」是原版：用被产物污染过的备份做还原 = 把 mod 固化成基线。
        var brep = Baseline.Evaluate(gameRoot, chapter);
        string backup;
        switch (brep.State)
        {
            case Baseline.SlotState.Ok:
            case Baseline.SlotState.EstablishAgreement:
                // 未登记基线，但两处副本一致（Evaluate 已保证内容相同）
                backup = brep.PrimaryExists ? brep.PrimaryPath : brep.MirrorPath;
                break;
            case Baseline.SlotState.AutoHeal:
                // 与账本一致的那一侧才是可信的
                backup = brep.PrimaryFp == brep.ExpectedFp ? brep.PrimaryPath : brep.MirrorPath;
                break;
            default:
                Console.WriteLine(L("[错误] 原版备份未通过校验，拒绝还原: {0}", brep.Detail));
                Console.WriteLine(L("       先修：--verify-backup（查看）/ --repair-backup --yes（修复）"));
                return 3;
        }
        if (!File.Exists(backup)) { Console.WriteLine(L("[错误] 缺少原版备份: {0}", backup)); return 1; }

        // ★ 判等必须比**内容哈希**：旧实现只比文件长度，于是「长度同为 N 的已修改文件」永远被判成
        //   「与原版一致（跳过）」，同尺寸改动永远还原不掉（A3 审计 F08 / P0）。
        bool same = false;
        if (File.Exists(win))
        {
            var a = Baseline.Sha256Of(win);
            var b = Baseline.Sha256Of(backup);
            same = a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        // C4 P1-4：--dry-run 只预演（与 --restore-session --dry-run 同语义），不碰任何文件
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
            // C2：还原会覆盖 live，被外部改过的 live 先归档（不变量 I5）
            LiveEdits.ArchiveIfEdited(gameRoot, chapter, win, "restore");
            File.Copy(backup, win, true);
            // 备份是只读的，File.Copy 会把只读属性带到 live ⇒ 还原后的游戏文件变成只读，
            // 编辑器/下次部署都要先清属性。还原的 live 必须可写。
            try { File.SetAttributes(win, FileAttributes.Normal); } catch { }
            Console.WriteLine(L("已恢复原版 data.win <- {0}", backup));
        }
        else Console.WriteLine(L("data.win 与原版一致（内容哈希相同，跳过）"));

        // 还原被覆盖的外部文件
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
                // ★ 并行部署的竞态：root 与各章节 worker 会同时写同一份 files/ 覆盖
                //   （实测 chapter2_windows/lang/lang_en.json 被另一个 worker 占用：
                //    "The process cannot access the file ... because it is being used by another process"，
                //    导致 root 整体部署失败 5/6）→ 目标被占用时退避重试，策略与 Paths.SafeWrite 一致。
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

        // ★ 还原还要清掉部署签名（.ntl-deploy-<chapter>.sig）：它记录的是「上次写进去的产物指纹」。
        //   以前还原只删 mods.json/scope.json，签名一直残留 ⇒ 磁盘上留着一份「说这里已部署」的账，
        //   与 RestoreChapter 打印的「已回到未部署状态」自相矛盾；--deploy-state 虽用内容指纹兜底不会误报，
        //   但任何按 .sig 是否存在判断部署状态的脚本/人都会被误导。实测 2026-11-11：6 章全部还原成原版后
        //   6 个 .sig 仍在（chapter1 记录 17041676 字节的旧产物，live 只有 13072876）。
        var sigFile = Path.Combine(Path.GetDirectoryName(win) ?? ".", ".ntl-deploy-" + chapter + ".sig");
        if (File.Exists(sigFile))
        {
            try { File.Delete(sigFile); Console.WriteLine(L("已删除部署签名 .ntl-deploy-{0}.sig", chapter)); }
            catch (Exception ex) { Console.WriteLine(L("[警告] 删除部署签名失败（不影响还原结果）: {0}", ex.Message)); }
        }

        Console.WriteLine(L("恢复完成 ✓ {0} 已回到未部署状态", chapter));
        return 0;
    }

    /// <summary>--restore-chapter / --restore-session 的目标分发：单章走 RestoreChapter，all 逐槽还原（C4 P0-3）。
    /// UX-25：json=true 时 stdout 只输出一个 JSON 对象（逐步文本全部抑制），供 GUI 直接 JsonDocument.Parse。</summary>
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
                finally { Console.SetOut(oldOut); }
                if (one == 0) restored.Add(ch);
                else
                {
                    var detail = sw.ToString().Replace("\r\n", "\n").Trim()
                        .Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? "";
                    failed.Add(new { chapter = ch, message = detail.Trim() });
                }
            }
            var payload = new { ok = failed.Count == 0, target = chapter, dryRun, restored, failed };
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(payload,
                new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true }));
            return failed.Count == 0 ? 0 : 1;
        }

        if (!chapter.Equals("all", StringComparison.OrdinalIgnoreCase))
            return RestoreChapter(gameRoot, chapter, dryRun);

        int rc = 0, ok = 0;
        var suffix = dryRun ? L("（预演，不写盘）") : "";
        foreach (var ch in AllChapters)
        {
            Console.WriteLine(L("===== 还原 {0} =====", ch) + suffix);
            try { if (RestoreChapter(gameRoot, ch, dryRun) == 0) ok++; else rc = 1; }
            catch (Exception ex) { Console.WriteLine(L("[错误] {0}: {1}", ch, ex.Message)); rc = 1; }
        }
        Console.WriteLine(L("===== 还原完成: {0}/{1} 章成功 =====", ok, AllChapters.Length) + suffix);
        return rc;
    }

    /// <summary>C4 P1-4：--baseline verify|repair|restore|status 的统一入口。
    /// 旧开关（--verify-backup / --repair-backup / --restore-chapter）保留为别名，行为完全一致。</summary>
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

    /// <summary>部署会话里允许出现的目标：root / all / chapter1..chapter9。other → 跳过（不拿脏数据去写盘）。</summary>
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

    /// <summary>统一列表过滤（builder-cli-010）："*" = 全部；含 * 的模式按通配（前后缀/中缀）；否则忽略大小写子串。
    /// 以前 --list/--listsprites 只认子串（--list * 静默为空），--listobjs/--listrooms 特判 "*" —— 两套语义。</summary>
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

    /// <summary>把 mod 目录打包成可分发文件（.ntlmod = zip）。</summary>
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

    /// <summary>确定性短哈希（跨进程/跨机器一致）。</summary>
    private static string StableHash(string s)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        var bytes = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s ?? ""));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();   // 8 个十六进制字符
    }

    /// <summary>把 "chapter4" / "4" 解析成章节号。</summary>
    private static int ChapterNum(string chapter)
    {
        var digits = new string(chapter.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : 4;
    }

    /// <summary>输出 GeneralInfo 全部字段（用于确认存档路径的决定因素）。</summary>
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

    /// <summary>列出房间表（索引与名字）。filter 为 "*" 时列全部。</summary>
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

    /// <summary>列出对象表（索引 = instance_create 里用的编号）。filter 为 "*" 时列全部。</summary>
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

    /// <summary>搜索引用了某函数名或字符串常量的代码对象（指令级，快速）。</summary>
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

        // Neutraled 自身版本（发布包里没有游戏目录时也能打印）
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

    /// <summary>部署一个章节。
    /// outDirOverride：输出目录（平行时间线章节用；默认写回原章节目录）。
    /// modsOverride：只用指定的 mod 子集（默认按章节扫描）。
    /// runtimeChapterOverride：**运行时文件**（lang/、audiogroup1.dat、options.ini…）的来源章节。
    ///   平行时间线的产物 data.win 血统可能与 mod.json 声明的章节不同（例：第 1 章血统的产物声明成 chapter4），
    ///   照抄声明章节会把不匹配的 lang/ 复制过去 → 启动第一屏 Code Error（见 TimelineRuntime）。</summary>
    private static int Deploy(string gameRoot, string chapter, string? outDirOverride = null,
        List<ModEntry>? modsOverride = null, string? baseWinOverride = null, string? saveNameOverride = null,
        string? runtimeChapterOverride = null)
    {
        LastDeploySkipped = false;
        PluginBoot(gameRoot);
        var deployVeto = PluginFire(PluginHooks.BeforeDeploy, new { chapter });
        if (deployVeto != 0) return deployVeto;                       // 插件否决部署：原样返回它的码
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

            // 复制源章节目录的运行时文件（音频组 / 外部音频 / options.ini 等）
            // 否则新章节目录缺少这些文件会导致游戏启动即黑屏
            // ★ 运行时文件按**血统章节**取，而不是 mod.json 声明的章节（见 TimelineRuntime）
            var srcDir = Paths.ChapterDir(gameRoot, runtimeChapterOverride ?? chapter);
            int copied = 0;
            foreach (var f in Directory.GetFiles(srcDir))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("data.win", StringComparison.OrdinalIgnoreCase)) continue;
                // ★ builder 自己的账本文件（.ntl-deploy-<章节>.sig 等）**不是运行时文件**，绝不能跟着复制：
                //   它的名字只按源章节命名（例：时间线用 chapter4 当基底 → 源目录里的 .ntl-deploy-chapter4.sig），
                //   复制过来会**覆盖时间线自己的签名**，于是时间线每轮都拿"源章节的签名"和自己的比 → 永远判定内容已变、
                //   永远重建（实测：chapter1 单章 --force 58.8s，其中 3 个时间线 31.4s 全是白干；--deploy-all 同样翻倍）。
                if (name.StartsWith(".ntl-", StringComparison.Ordinal)) continue;
                try { File.Copy(f, Path.Combine(outDirOverride, name), true); copied++; } catch { }
            }
            foreach (var d in Directory.GetDirectories(srcDir))
            {
                var dn = Path.GetFileName(d);
                if (dn.Equals("Neutraled", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(f).StartsWith(".ntl-", StringComparison.Ordinal)) continue;   // 账本文件，同上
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

        if (!File.Exists(srcWin)) { Console.WriteLine(L("找不到 {0}", srcWin)); return 1; }

        PhaseTimer.Reset();
        // 0) 更新检测（写盘之前）：检测到游戏更新 / 整包基底漂移时**只提示**，除非用户显式 --yes。
        //    只有最外层部署做这件事：worker 由父进程转发 --no-update-check，否则并行进程会抢 backup。
        if (!NoUpdateCheck && outDirOverride == null && !UpdateGateDone)
        {
            UpdateGateDone = true;
            if (!GameUpdate.Gate(gameRoot, Yes, "deploy")) return 2;
        }

        // 1) 原版基线（backup）：只读、只允许是「已验证的原版」。
        //    ★ 旧实现只判断 File.Exists(backup)：不存在就把 srcWin 复制过去。
        //      可 srcWin 很可能已经是部署产物 → 等于**凭空造一份脏备份**；更糟的是 backup 同时是
        //      本函数的运行基底（Injector.Load(basePath)）与 --restore-chapter 的来源，一旦被污染，
        //      之后所有读写都会把 mod 当成原版固化下来（2026-10-31 的 backup\chapter2 事故形态）。
        //    现在：先做 Baseline 校验/登记，失败就直接中止（不写任何产物）。
        if (outDirOverride == null)
        {
            if (!Baseline.PrepareForDeploy(gameRoot, chapter)) return 3;
            Console.WriteLine(L("[1/5] 原版基线校验通过 -> {0}", backup));
        }
        else
        {
            // 时间线/沙箱产物：绝不写 backup、也不登记基线（不变量 I7），但必须读到可信的原版基底
            var brep = Baseline.Evaluate(gameRoot, chapter);
            if (!brep.IsHealthy && brep.State != Baseline.SlotState.EstablishAgreement)
            {
                Console.WriteLine(L("[错误] {0} 的原版备份不可用（时间线产物不会写 backup）：{1}", chapter, brep.Detail));
                Console.WriteLine(L("       先对源章节跑一次 --deploy（或 --repair-backup）建立/修复基线：{0}", brep.PrimaryPath));
                return 3;
            }
            Console.WriteLine(L("[1/5] 原版基线（只读复用，不写 backup）"));
        }

        // 1.5) 「内容没变就跳过」的判断挪到 2.1.5)（章节注册表之后）—— 见那一段的说明。

        // 本产物的输入签名（检查与写回必须调用同一个函数，否则会永远「重做」）。
        // baseWinOverride（自带 data / 被引用章节产物）也是输入：它的指纹变了就必须重建。
        // ★ effectiveMods：多整包共存解析后的部署列表（含自动加入的差异层）。签名与缓存必须看到
        //   同一份列表，否则 --launch 会按「没有层」的签名命中旧缓存，层永远不生效。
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
            var linebox = FontMerge.LineboxSig(gameRoot);   // 行盒开关也是输入（见 FontMerge.ResolveLineboxExtra）
            return raw ? Cache.SignatureRaw(Paths.ApiVersion(), chapter, sigMods, extra, linebox)
                       : Cache.Signature(Paths.ApiVersion(), chapter, sigMods, extra, linebox);
        }

        // 2) 扫描 mods（先扫描以便选择基底）
        var mods = modsOverride ?? Mods.ScanMods(modsRoot, chapter);
        if (mods == null) mods = new List<ModEntry>();
        ApplyAdaptations(mods);   // mod 作者自报的适配程度 → 选择转换/部署通道

        // 依赖自动启用（B 依赖 A 时，A 自动跟着启用）
        try
        {
            var allMods = Mods.ScanMods(modsRoot, chapter, false, true);   // 含未启用的
            var autoRes = AutoEnable.Resolve(allMods, mods);
            AutoEnable.PrintReport(autoRes);
            if (autoRes.Added.Count > 0)
                Console.WriteLine(L("  （被自动启用的 mod 是因为别的 mod 依赖它）"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 依赖分析失败: {0}", ex.Message)); }

        // 2.0) 多整包 data.win 共存：本章只能有一个整包基底，其余整包过去被静默忽略。
        //      解析成功后，额外整包被替换成等价的差异层（Enabled=true）加入 mods，
        //      于是下面的签名/基底选择/冲突检查/注入全链路都按「主基底 + 层」工作。
        //      ★ 时间线产物（outDirOverride != null）和显式引用基底（baseWinOverride）不解析：
        //        它们的 mod 子集/基底是父部署算好的，重复加层会让同一层应用两次。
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

        // 2.1) 章节注册表（仅主部署时生成，避免时间线部署递归）
        if (outDirOverride == null)
        {
            try
            {
                var allMods = Mods.ScanMods(modsRoot, chapter, includeDisabled: false, allChapters: true);
                LastAllMods = allMods;
                var registry = Chapters.BuildRegistry(allMods, chapter, gameRoot);
                LastRegistry = registry;
                Chapters.WriteRegistry(gameRoot, registry);
                InstallExternalChapters(allMods);   // Kristal 等项目：装进它自己引擎的 mods/
            }
            catch (Exception ex) { Console.WriteLine(L("[警告] 章节注册表生成失败: {0}", ex.Message)); }
        }
        // 2.1.5) 没变就跳过：把"本次会产出什么"的签名和上次写完时记下的签名对比。
        //        ★ 放在 2.1) 之后是必须的：跳过路径也要给平行时间线逐个过签名，而 DeployTimelines
        //          依赖 2.1) 赋值的 LastAllMods / LastRegistry（1.5 那个位置它们是空的，跳过就再也查不到时间线）。
        //        （--deploy 以前每次都完整重做一遍 229MB 的注入+写盘；内容没变时纯属白干。
        //          部署缓存只服务 --launch，这里补上 --deploy 自己的幂等判断。）
        //        ★ 平行时间线子产物（outDirOverride != null）过去被 --force 连带强制重建：
        //          每章 1 个主产物 + 3 个时间线 = 同一份注入工作做 4 遍，实测占 wall 的一半
        //          （chapter1：主 18.6s + 时间线 3×~10.5s ≈ 50s / wall 60s）。现在时间线也走内容签名，
        //          要连它们一起重建就显式加 --force-timelines。
        //        ⚠ 时间线的签名必须用「它自己的 mod 子集 + 基底 data 指纹」：沿用 srcChapter 的
        //          全量扫描会出现「时间线的 mod 变了、签名却没变」→ 产物永久过期。
        var sigFile = Path.Combine(Path.GetDirectoryName(win) ?? ".", ".ntl-deploy-" + chapter + ".sig");
        // 产物内容指纹（SHA-256 前 16 字节 + 字节数）：输入签名只描述"用什么料"，描述不了"碗里现在是什么"。
        //   输入没变、产物却被换掉（--restore-chapter 还原、手工覆盖、外部补丁、别的工具重写）时，
        //   光比输入签名会得出"内容未变"并静默跳过 —— 实测踩过：还原 chapter3/4/5 后再 --deploy-all，
        //   6 项各约 2.1s 全部跳过，章节其实是原版 data.win，游戏里既没有面板也没有字体补全。
        //   用内容哈希而不是 (长度, 写入时间)：NTFS 的目录项时间戳是惰性刷新的，刚写完读可能拿到旧值。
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
                // .sig 两行：第 1 行输入签名，第 2 行产物内容指纹（旧版只有 1 行 ⇒ 产物状态未知，重建一次）
                var sigText = File.Exists(sigFile) ? File.ReadAllText(sigFile).Trim() : "";
                var sigLines = sigText.Split('\n');
                var recSig = sigLines.Length > 0 ? sigLines[0].Trim() : "";
                var recOut = sigLines.Length > 1 ? sigLines[1].Trim() : "";
                var inputSame = recSig == sig;
                var curOut = OutFp();
                var outSame = recOut.Length > 0 && recOut == curOut;
                var sigSame = inputSame && outSame;
                // 产物齐全性也要参与幂等判断：新增产物时部署签名不会变（签名只由 api 版本/mods/
                // 外部签名决定），于是「新产物当前不存在」会让跳过永久生效、产物永远不生成。
                var missing = isTimelineProduct ? MissingTimelineProduct(outDirOverride!) : MissingProducts(gameRoot, chapter);
                var sigLabel = isTimelineProduct ? win : chapter;
                if (!sigSame && SigDebug)
                {
                    Console.WriteLine(L("[签名调试] {0}: 记录 {1} / 本次 {2}", sigLabel,
                        recSig.Length > 0 ? recSig : "(无)", Cache.SigShort(sig)));
                    Console.WriteLine(L("[签名原文·检查] {0}: {1}", sigLabel, DeploySignature(true)));
                }
                if (sigSame && missing == null)
                {
                    Console.WriteLine(L("[跳过] {0} 内容未变（签名 {1}）—— 产物已是这个内容，无需重新部署", sigLabel, Cache.SigShort(sig)));
                    LastDeploySkipped = true;
                    // ★ 主产物跳过时，平行时间线仍要各自过一遍签名：否则「章节 mod 没动、时间线 mod 动了」
                    //   会被这次提前 return 连带跳过，时间线产物永远停在旧内容。
                    if (outDirOverride == null && !NoTimelines)
                    {
                        // ★ 守卫拦下 ≥1 条 ⇒ 退出码非零（t31 复核 F1）
                        if (DeployTimelines(gameRoot, chapter) > 0) return 1;
                    }
                    return 0;
                }
                if (sigSame)
                    Console.WriteLine(L("[重做] {0} 内容未变（签名 {1}），但产物缺失（{2}）—— 必须重新部署才能生成", sigLabel, Cache.SigShort(sig), missing));
                else if (inputSame && !outSame)
                    Console.WriteLine(L("[重做] {0} 输入未变（签名 {1}），但产物内容对不上（记录 {2} / 当前 {3}）—— 产物被还原或替换过，必须重新部署", sigLabel, Cache.SigShort(sig), recOut.Length > 0 ? recOut : "(无)", curOut));
            }
            catch (Exception ex) { if (SigDebug) Console.WriteLine(L("[签名调试] 异常: {0}", ex.Message)); }
        }

        // 2.1.2) 运行期目录：GM 的 file_text_* 对相对路径的解析根在**存档区**，
        //   而它**不会自动建目录**（目录不存在时写日志/写请求都静默失败，
        //   实测表现为"游戏跑得好好的却一个字都不写"）。这里由 C# 先把目录建好。
        try
        {
            var saveArea = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE");
            Directory.CreateDirectory(Path.Combine(saveArea, "Neutraled"));
        }
        catch (Exception ex) { Console.WriteLine(L("[警告] 创建运行期目录失败: {0}", ex.Message)); }

        // 2.15) 依赖校验（dependencies 声明的 mod 是否存在 / 是否启用）
        try
        {
            var allForDep = Mods.ScanMods(modsRoot, chapter, includeDisabled: true, allChapters: true);
            var knownIds = new HashSet<string>(allForDep.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var m in mods)
            {
                foreach (var rawDep in m.Dependencies)
                {
                    if (string.IsNullOrWhiteSpace(rawDep)) continue;

                    // 支持三种写法：
                    //   "other.mod"                   仅要求存在
                    //   "other.mod >= 1.0.0"          要求最低版本
                    //   "other.mod == 1.2.3"          要求精确版本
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

                    // 版本校验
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

        // 2.2) 依赖排序（load_after / load_before / 资源型基底优先）
        mods = Mods.SortByDependencies(mods);

        PhaseTimer.Mark("1/5 备份 + 扫描/排序 mods");
        // 2.5) 基底选择：外部指定 > mod 的 inherit 声明 > 原版备份
        var basePath = backup;
        // 本次真正用到的整包基底（null = 用原版备份）：部署成功后写进 deploy-state.json，
        // 供下一轮判断「整包 mod 与游戏版本是否配得对」（漂移检测）。
        string? baseModUsedId = null;
        string? baseModUsedFile = null;
        if (!string.IsNullOrEmpty(baseWinOverride) && File.Exists(baseWinOverride))
        {
            basePath = baseWinOverride!;
            Console.WriteLine(L("[2/5] 基底: 引用的章节产物 {0}", baseWinOverride));
        }
        else
        {
            // ★ 顺序必须**确定**（按 id 排序）：否则"取第一个整包 mod"会随扫描顺序漂移，
            //   而缓存签名算不出这种漂移 → 命中错的产物（本机 6 个整包 mod，汉化包就永远轮不到）。
            var inheritAll = mods.Where(m =>
                string.Equals(m.RefAssets, "inherit", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(m.RefSource) &&
                File.Exists(Path.Combine(m.Dir, m.RefSource)))
                .OrderBy(m => m.Id, StringComparer.Ordinal).ToList();

            // ★ --base-mod 没给时读 Neutraled/config.json 的 base_mod：
            //   这样"启动 Neutraled.bat"（内部走 --launch，不带参数）也能用对基底。
            string? effectiveBase = BaseModId;
            if (string.IsNullOrEmpty(effectiveBase))
            {
                // ★ 走 ConfigFile：裸 JsonNode.Parse 在「config.json 有重复键」时不会立刻抛，
                //   而是在访问 co["base_mod"] 时才从 JsonObject.InitializeDictionary 抛（同样会被这里吃掉，
                //   但换用统一入口还能顺带触发重复键自愈）。
                var bm = ConfigFile.GetString(gameRoot, "base_mod");
                if (!string.IsNullOrEmpty(bm)) { effectiveBase = bm; Console.WriteLine(L("[2/5] 基底取自 config.json base_mod: {0}", bm)); }
            }

            // --base-mod none（或 config base_mod=none）：显式不用整包基底。
            // ★ 必须在这里短路：下面那句 inheritMod ??= inheritAll.FirstOrDefault() 会把 none 顶掉。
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
                    // 状态标记先取出来：_check-wrap.mjs 的词法器会把整个 $"..." 当成一个 token，
                    // 洞里的内层调用会被误判成「首参不是字符串字面量」→ 提到洞外。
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
        PhaseTimer.Mark("2/5 选基底 + 加载基底 data.win");

        // 独立存档：GM 的 game_save_id = %LOCALAPPDATA%\<GeneralInfo.FileName>\
        // 平行时间线/引用章改掉文件名即可获得独立存档目录，互不污染
        if (!string.IsNullOrEmpty(saveNameOverride) && !DisableSaveRename)
        {
            var oldName = data.GeneralInfo.FileName?.Content ?? "(none)";
            // GM 的 game_save_id 由多个字段共同决定，实测 FileName 单独改无效
            // → 同时改 FileName / Name（两者都指向 %LOCALAPPDATA%\<值>\）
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

        // 3.05) mod 权限分析（让玩家知道装了什么风险的东西）
        try
        {
            var perms = Permissions.Analyze(mods);
            Permissions.PrintReport(perms);
            Permissions.WriteJson(perms, Path.Combine(neutraled, "permissions.json"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 权限分析失败: {0}", ex.Message)); }

        // 3.1) 存档保护：部署前快照（mod 出问题时玩家能回到之前的状态）
        SaveGuard.SnapshotBeforeDeploy(gameRoot);

        // 3.2) mod 冲突分析（友好报告 + GUI 可读的 JSON）
        try
        {
            var conflictReport = Conflicts.Analyze(mods);
            Conflicts.PrintReport(conflictReport);
            Conflicts.WriteJson(conflictReport, Path.Combine(neutraled, "conflicts.json"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 冲突分析失败: {0}", ex.Message)); }

        // 3.5) 若使用非原版基底：计算"基底相对原版的改动集合"（供冲突裁决）
        HashSet<string>? baseModified = null;
        if (!string.Equals(basePath, backup, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(L("[3.5/5] 计算基底改动集合（冲突裁决用）..."));
            // ★ 结果只取决于「基底文件 + 官方备份文件」这两份内容 → 按它们的指纹缓存。
            //   以前每次都重新 Load 一遍官方备份（chapter5 那是 200MB+，实测 2.9s）。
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

        PhaseTimer.Mark("3.5/5 计算基底改动集合");
        // 4) 注入
        Console.WriteLine(L("[4/5] 注入核心..."));
        Injector.InjectCore(data, apiDir, mods, BootCodeName(chapter), baseModified, gameRoot, chapter);

        PhaseTimer.Mark("注入核心收尾（3-7 段）");
        // 4.4b) 应用 mod 的 files/（外部文件覆盖，如 lang json / vid）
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

        PhaseTimer.Mark("4.4b 应用 mod 的 files/");
        // 4.5) 写盘前修复（三道必修）
        Console.WriteLine(L("[4.5/5] 写盘前修复..."));
        PreWriteRepairs.DedupeCodeLocals(data);
        PreWriteRepairs.RebuildDeadFunctionReferences(data);
        if (Injector.LastRefSources.Count > 0)
            PreWriteRepairs.RepairMissingChildFunctions(data, Injector.LastRefSources);

        PhaseTimer.Mark("4.5/5 写盘前修复");
        // 5) 写盘
        Console.WriteLine(L("[5/5] 写入 data.win..."));
        // C2：live 在上次部署后被外部改过（地图编辑器直接编辑 live 产物等）就先归档，再覆盖（不变量 I5）
        if (outDirOverride == null) LiveEdits.ArchiveIfEdited(gameRoot, chapter, win, "deploy");
        Injector.Save(data, win);

        // 运行时清单（供 GUI 显示）
        var listPath = Path.Combine(chapterDir, "Neutraled", "mods.json");
        Directory.CreateDirectory(Path.GetDirectoryName(listPath)!);
        // ★ 2026-10-02（用户反馈「显示 0 mod 加载」）真根因：这里以前用的是**默认编码器**——
        //   「冰封帷幕」「汉化组」等 mod 名含中文，C# 默认编码器会写成 \u51B0\u5C01… 转义，
        //   而 GameMaker 的 json_parse **吃不下 \uXXXX**（老坑 15，chapters.json 已实测过）⇒
        //   整个清单解析失败，api/ntl_modmenu_loaded.gml 拿到空数组 ⇒ 面板恒显示「已加载 0」。
        //   修法：与 chapters.json / api-registry.json 一致，用 Paths.Json（UnsafeRelaxedJsonEscaping，
        //   非 ASCII 原样 UTF-8 落盘）+ Paths.SafeWrite（并发安全）。
        //   形态同时改成对象 { version, mods: [...] }，与同目录 scope.json 同族；读取端两种形态都认。
        var json = System.Text.Json.JsonSerializer.Serialize(
            new { version = 1, mods = mods.Select(m => new { m.Id, m.Name, m.Version }).ToArray() },
            new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true });
        Paths.SafeWrite(listPath, json);

        // 产物作用域清单：运行期 api/ntl_product_scope.gml 读 <working_directory>Neutraled/scope.json
        //   拿本产物的目标名，用于 mod 脚本作用域（ntl_mod_scripts_load）与 root/章节判定（ntl_is_root）。
        //   ⚠ 这里写的 chapter 就是本产物的目标：root / chapterN / 独立章（时间线传的 srcChapter）。
        //   以前运行期只能靠 working_directory 里猜 + config.auto_chapter 兜底，时间线产物恒猜错。
        var scopePath = Path.Combine(Path.GetDirectoryName(listPath)!, "scope.json");
        //   ⚠ 同样必须用 Paths.Json：target 可能是独立章名/时间线名，将来含非 ASCII 就会踩 \uXXXX 坑。
        Paths.SafeWrite(scopePath, System.Text.Json.JsonSerializer.Serialize(
            new { version = 1, target = chapter },
            new System.Text.Json.JsonSerializerOptions(Paths.Json) { WriteIndented = true }));

        PhaseTimer.Mark("5/5 写入 data.win + 清单");
        PhaseTimer.Summary(chapter);
        Console.WriteLine(L("部署完成 ✓  {0}  ({1} MB)", win, new FileInfo(win).Length / 1024 / 1024));
        try
        {
            File.WriteAllText(sigFile, DeploySignature() + "\n" + OutFp());
            if (SigDebug) Console.WriteLine(L("[签名原文·写回] {0}: {1}", chapter, DeploySignature(true)));
        }
        catch { }

        // 更新检测：把本次部署的事实（产物指纹 / 原版指纹 / 整包基底配对）记进 deploy-state.json。
        // 只记真实产物（时间线/测试产物走 outDirOverride，不算槽位）。
        if (outDirOverride == null)
            GameUpdate.RecordSlotAfterDeploy(gameRoot, chapter, baseModUsedId, baseModUsedFile);

        // 5.5) API 注册表（IDE 自动补全 / 依赖解析 / 运行时命名空间调用）
        // 顶层 data.win 资源很少（443 函数），完整版要用章节产物生成才是完整集合；
        // 但「运行时精简注册表」只含 mods 段、与章节 data 无关，root 部署也必须写，
        // 否则全新仓库先部署 root 时 ntl_ns_load 无文件可读、部署后自检 (e) 会失败。
        if (outDirOverride == null)
        {
            var allMods = LastAllMods.Count > 0 ? LastAllMods : mods;
            var isRoot = chapter.Equals("root", StringComparison.OrdinalIgnoreCase);
            try { ApiRegistry.Write(gameRoot, isRoot ? (UndertaleModLib.UndertaleData?)null : data, allMods); }
            catch (Exception ex) { Console.WriteLine(L("[警告] API 注册表生成失败: {0}", ex.Message)); }

            if (!isRoot)
            {
                // hook 注册表（运行时 ntl_hook_init 读取）
                try { Hooks.WriteRegistry(gameRoot, Hooks.Collect(allMods)); }
                catch (Exception ex) { Console.WriteLine(L("[警告] hook 注册表生成失败: {0}", ex.Message)); }
            }
        }

        // ---- 部署后自检：把"静默失败"变成"响亮报错" ----
        // 小产物（< 50MB，root/chapter1 这类）自动跑，只要 0.1~0.2 秒；
        // 大产物要重新打开 229MB 的 data.win（约 8~9 秒），所以默认只在 --self-check 时跑。
        try
        {
            long prodSize = File.Exists(win) ? new FileInfo(win).Length : 0;
            if (SelfCheckOn || (prodSize > 0 && prodSize < 50L * 1024 * 1024))
            {
                if (DeploySelfCheck.Run(gameRoot, chapter, BootCodeName(chapter), outDirOverride != null ? win : null) != 0)
                {
                    Console.WriteLine(L("  [错误] 部署后自检未通过 —— 产物可能不可用，已中止（不会静默放过）"));
                    return 1;
                }
            }
            else
            {
                Console.WriteLine(L("  [提示] 产物 {0} MB，跳过自动自检（要检查请加 --self-check，约 +9 秒）", prodSize / 1024 / 1024));
            }
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 部署后自检异常（不影响部署）: {0}", ex.Message)); }

        // 6) 平行时间线章节：为每个 ~Chapter:N 声明生成独立产物目录
        //   ★ 返回值 = 被语言档守卫拦下的条数（t31 复核 F1）：过去丢弃它 ⇒ 拦下了也 exit 0。
        //     先记下、等清理与插件回调做完再决定退出码，避免「被拦下就不清理」。
        var tlGuardBlocked = 0;
        if (outDirOverride == null && !NoTimelines) tlGuardBlocked = DeployTimelines(gameRoot, chapter);

        // 部署后顺手清理 builder 自己产生的临时文件
        Cleanup.Run(gameRoot);
        PluginFire(PluginHooks.AfterDeploy, new { chapter });
        return tlGuardBlocked > 0 ? 1 : 0;
    }

    /// <summary>部署时应当生成的产物清单；返回第一个缺失项（都齐则 null）。
    /// 为什么要检查：部署签名只由 api 版本 / mods / 外部签名决定，新增产物不会改变它，
    /// 因此「新产物当前不存在」会让幂等跳过永久生效、产物永远不生成。</summary>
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
            // 0 字节等同于缺失（写盘中断会留下空文件）
            if (new FileInfo(full).Length == 0) return p + L("（0 字节）");
        }
        return null;
    }

    /// <summary>时间线子产物自己的必备文件（chapters.json / api-registry.json 那套是主部署写的，与它无关）。
    /// 用途同 MissingProducts：签名一致但产物被删掉时，必须重做而不是永久跳过。</summary>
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

    /// <summary>部署所有平行时间线章节（每个 ~Chapter:N:name 一个独立目录）。</summary>
    private static int DeployTimelines(string gameRoot, string currentChapter)
    {
        // 两类都要部署：纯时间线 + 基于时间线的引用章（后者基底用前者产物，故排后面）
        var timelines = LastRegistry
            .Where(e => e.Kind == "timeline" || !string.IsNullOrEmpty(e.BaseDir))
            .OrderBy(e => string.IsNullOrEmpty(e.BaseDir) ? 0 : 1)
            .ToList();
        if (timelines.Count == 0) return 0;

        Console.WriteLine(L("===== 平行时间线 / 引用章: {0} 个 =====", timelines.Count));

        // 章节目录的上一级需要有 mus/（游戏的 launcher 分支按 working_directory + "../mus/" 找音频）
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
        int ok = 0;                     // 成功部署的产物数（沿用原语义：既有日志行逐字不变）
        int blocked = 0;                // ★ 被语言档守卫拦下的产物数 —— 它就是返回值（调用方据此判退出码）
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

            // 基底章节：优先用声明者自身的章节（如 mod 属于 chapter4）；否则用序号对应的官方章节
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

            // 平行时间线的 data 来源（按语义，绝不用官方章节当基底）：
            //   1) 引用其它章节（Chapter:N:name 的产物）
            //   2) mod 自带 data：mods/<mod名>/<作者>/data/<章节名>/data.win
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

            // ★ 运行时文件来源 = data.win 的**血统章节**，不是 mod.json 声明的章节。
            //   实测（2026-09-30 真机 Code Error）：ntl_timeline_8_…_lab / ntl_timeline_4_…_forest 的产物 data.win 是
            //   第 1 章血统（obj_initializer2 的 Create 用 scr_84_get_lang_string("obj_initializer2_slash_Create_0_gml_2_0")），
            //   而 mod.json 声明 chapter4 → 复制过去的 lang_en.json 里没有那个键 → 启动第一屏 Code Error。
            var runtimeChapter = TimelineRuntime.ResolveRuntimeChapter(gameRoot, baseWinOverride!, srcChapter, out _, out _);
            var cov = TimelineRuntime.CheckCoverage(gameRoot, baseWinOverride!, runtimeChapter);
            if (!cov.Ok)
            {
                TimelineRuntime.PrintGuardFailure(e.Id, e.Name, baseWinOverride!, runtimeChapter, cov);
                blocked++;     // ★ 被守卫拦下 ⇒ 记数（t31 复核 F1）
                continue;      // ★ 中止该产物部署（不计入 ok）
            }

            var outDir = Path.Combine(gameRoot, e.Dir.Replace('/', Path.DirectorySeparatorChar));
            var baseLabel = string.IsNullOrEmpty(e.BaseDir) ? L("自带data") : e.BaseDir;
            var runtimeLabel = runtimeChapter.Equals(srcChapter, StringComparison.OrdinalIgnoreCase)
                ? runtimeChapter
                : L("{0}（血统判定；mod.json 声明的是 {1}）", runtimeChapter, srcChapter);
            Console.WriteLine(L("--- {0}  「{1}」 <- {2}（运行时文件取自 {3}）+ {4} 个 mod ---", e.Id, e.Name, baseLabel, runtimeLabel, modsFor.Count));
            try
            {
                // 独立存档名：保持简短（过长的名字可能导致游戏启动异常）
                // 注意：必须用**确定性**哈希 —— string.GetHashCode() 在每个进程都不同，
                // 会导致每次部署生成新的存档目录，玩家的进度"消失"
                var saveName = $"DRTL{e.Order}_{StableHash(e.Id)}";

                if (Deploy(gameRoot, srcChapter, outDir, modsFor, baseWinOverride, saveName, runtimeChapter) == 0)
                {
                    ok++;
                    // 把存档实际落到游戏目录（C 盘空间紧张 + 便于随游戏一起备份）
                    LinkSaveFolder(gameRoot, saveName);
                }
            }
            catch (Exception ex) { Console.WriteLine(L("  [错误] {0}: {1}", e.Id, ex.Message)); }
        }
        Console.WriteLine(L("===== 时间线部署完成: {0}/{1} =====", ok, timelines.Count));
        if (blocked > 0)
            Console.WriteLine(L("  [错误] {0} 条产物被语言档守卫拦下 —— 本次部署不能算成功（退出码非零）", blocked));

        // 产物已生成 → 重新生成注册表（Enabled 判定基于产物存在性）
        try
        {
            var registry = Chapters.BuildRegistry(LastAllMods, currentChapter, gameRoot);
            Chapters.WriteRegistry(gameRoot, registry);
        }
        catch { }
        return blocked;   // ★ 返回值 = 被守卫拦下的条数（0 = 全部通过），调用方据此判退出码
    }

    /// <summary>★ 修复"悬空的存档联接"（2026-10-03 用户主诉「无存档下无法进入 kristal 章节」）：
    ///   %LOCALAPPDATA%\DELTARUNE（以及 DRTL* 平行章节）是指向 &lt;游戏根&gt;/Neutraled/saves/&lt;名&gt;/ 的目录联接。
    ///   玩家为了造"无存档"把 saves 下的目标目录删掉之后，联接就指向空气，
    ///   而 Windows **无法透过悬空联接创建文件**（实测 New-Item 报 Could not find a part of the path）——
    ///   于是游戏运行时目录 %LOCALAPPDATA%\DELTARUNE\Neutraled 整个不可写：dr-api.log 都不会生成，
    ///   启动请求/运行标记也写不出去 ⇒ 外部章节点了没反应（用户看到的就是"进不去 Kristal 章节"）。
    ///   这里只补建**缺失的目标目录**（空目录 = 没存档，正是玩家想要的状态），不动任何现有文件。</summary>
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
                    if (target.Length == 0) continue;              // 不是联接（真目录）→ 不动
                    if (Directory.Exists(target)) continue;        // 联接正常 → 不动
                    Directory.CreateDirectory(target);
                    healed++;
                    Console.WriteLine(L("  [修复] 存档联接的目标目录缺失（联接悬空），已补建: {0} -> {1}", dir, target));
                    // 非官方存档名要带一份配置（与 LinkSaveFolder 口径一致：缺 ini 会让菜单渲染异常）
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

    /// <summary>--repair-saves：只做"存档联接悬空"自愈，不部署、不启动游戏。
    ///   给 GUI 启动时、开机自启/守候进程在**拉起游戏之前**调用。
    ///   为什么必须在启动之前：GM 在进程启动时解析存档沙箱根（%LOCALAPPDATA%\&lt;名&gt; → Neutraled/saves/&lt;名&gt;），
    ///   那一刻目标目录若不存在，整个文件子系统全线失效 —— 相对写、绝对写、directory_create 全部失败且**不抛异常**
    ///   （2026-10-03 实测：删掉目标后启动，目标没被自愈、dr-api.log 在沙箱与安装区都不生成、
    ///   绝对路径探针文件也未被重写）。所以游戏内自愈在这一场景下是死代码，只能在这里提前修。</summary>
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

    /// <summary>取目录联接（junction）的目标路径；不是联接或读不到时返回空串。
    ///   用 DirectoryInfo.LinkTarget（.NET 6+）—— 目标不存在时它**仍然**返回目标字符串，
    ///   这正是判断"悬空"所必需的（Directory.Exists 对悬空联接只返回 false，看不出原因）。</summary>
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

    /// <summary>把章节的存档目录做成目录联接（junction）：
    ///   游戏看到的 %LOCALAPPDATA%\&lt;saveName&gt;\ → 实际存储在 &lt;游戏根&gt;/Neutraled/saves/&lt;saveName&gt;/
    /// 这样存档数据留在游戏目录（E 盘），且可随游戏一起备份。</summary>
    private static void LinkSaveFolder(string gameRoot, string saveName)
    {
        try
        {
            var realDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", saveName);
            Directory.CreateDirectory(realDir);

            // 新章节的存档目录需要游戏的配置文件（dr.ini / config_*.ini / difficulty.ini），
            // 否则游戏的菜单/存档界面会渲染异常（黑屏只有红心）
            if (!saveName.Equals("DELTARUNE", StringComparison.OrdinalIgnoreCase))
            {
                var officialDir = Path.Combine(Paths.NeutraledRoot(gameRoot), "saves", "DELTARUNE");
                if (Directory.Exists(officialDir))
                {
                    int copiedCfg = 0;
                    foreach (var f in Directory.GetFiles(officialDir))
                    {
                        var fn = Path.GetFileName(f);
                        // 配置 + 存档都要（缺存档会让游戏走"新游戏"流程并卡住）
                        // 只复制配置：平行章节按"新游戏"启动，不该继承官方存档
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
                // 真实目录：把内容搬过去再替换成联接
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

    /// <summary>把存档目录搬到游戏目录（用 junction 联接，数据不丢、可逆）。
    ///   official = 只处理 %LOCALAPPDATA%\DELTARUNE
    ///   all      = 处理所有 DELTARUNE* 存档目录</summary>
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

    /// <summary>导出全部代码条目为文本（便于用 ripgrep/grep 做全局搜索）。</summary>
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

    /// <summary>--import-kristal-map &lt;地图 .tmx 或目录&gt; [--map-id 名字] [--map-out 输出目录]
    /// 把 Kristal/Tiled 地图转换成「整图 PNG + 地图数据 JSON」。</summary>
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

    /// <summary>--cache-check [chapter]：**只报告**当前状态与缓存的关系（不应用、不启动游戏）。
    /// 用来回答"这次启动会不会直接命中缓存"。</summary>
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

    /// <summary>--cache-list 列出缓存。</summary>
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

    /// <summary>--cache-clear 清空缓存。</summary>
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

    /// <summary>--cache-applied 报告当前配置是否已有缓存（GUI 用）。</summary>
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

    /// <summary>玩家显式要求走完整部署档（即使所有 mod 都声明兼容快速档）。</summary>
    static bool FullDeployForced = false;

    /// <summary>部署写盘后跑一次结构化自检（--self-check 强制；小产物自动跑）。</summary>
    /// <summary>--no-update-check：跳过部署/启动前的游戏更新检测（并行 worker 用）。</summary>
    static bool NoUpdateCheck = false;
    /// <summary>--yes：检测到游戏更新时允许「先采纳当前原版为新基线，再继续」（不加则只提示并停止）。</summary>
    public static bool Yes = false;

    /// <summary>C4 P1-6：--no-start —— 走完整的部署/缓存/会话/自愈路径，但不拉起 Steam。
    ///   Studio/GUI/自动化统一用 --launch [--no-start]，不再各写一份裸 steam://。</summary>
    public static bool NoStart = false;
    /// <summary>--base-mod none（或 config base_mod=none）：强制不用整包 mod 当基底。</summary>
    public static bool BaseModNone = false;
    /// <summary>--accept-base-drift：明知整包基底与当前游戏版本不匹配仍继续（确认过差异才用）。</summary>
    public static bool AcceptBaseDrift = false;
    /// <summary>最外层部署只做一次更新检测（worker 由父进程转发 --no-update-check）。</summary>
    static bool UpdateGateDone = false;

    static bool SelfCheckOn = false;

    /// <summary>--force：即使签名一致也重新部署。（Installer 的陈旧备份守卫也要读它 ⇒ public）</summary>
    public static bool ForceDeploy = false;

    /// <summary>--force-timelines：连平行时间线子产物也强制重建。
    /// 默认时间线跟随内容签名（自己的 mod 子集 + 基底 data 指纹），内容没变就跳过。
    /// 例：--deploy-all --force 只重建 6 个主产物，18 个时间线产物按需重建。</summary>
    static bool ForceTimelines = false;

    /// <summary>--no-timelines：本进程不部署平行时间线（只给 --deploy-all 的 worker 用）。
    /// 时间线产物是"每章 1 个主产物 + 3 个时间线"，6 个 worker 各跑一遍 = 6 路并发抢同一个
    /// 产物目录（同时重写 data.win、互相覆盖 .ntl-deploy-*.sig），既慢又可能写坏 —— 交给父进程做一次。</summary>
    static bool NoTimelines = false;

    /// <summary>NTL_SIG_DEBUG=1：打印部署签名原文（检查时 / 写回时各一次）。
    /// 用来定位「签名每轮都变 ⇒ 内容没变也重建」是哪个输入项在动（把两行原文一比即可）。</summary>
    static readonly bool SigDebug = Environment.GetEnvironmentVariable("NTL_SIG_DEBUG") == "1";

    /// <summary>--no-cache：**只禁读缓存**（扫描缓存 / 输入扫描缓存 / 基底改动缓存 / 转换幂等清单 / 部署幂等签名）。
    /// 用于"真实冷启动"计时：并行跑多个章节时，先跑的章节写下的缓存不会被后面的章节读到。
    /// 不在用户显式破坏的前提下，缓存仍会正常写入。</summary>
    static bool NoCache = false;

    /// <summary>--add-external 用：外部章节显示名与启动参数。</summary>
    static string extName = "";
    static string extArgs = "";

    /// <summary>并行度（--deploy-all / --import-all 用；默认 min(4, 核数/2)）。</summary>
    static int Jobs = 0;

    /// <summary>--make-cjk-font：从系统 TTF 生成中文字体资源包。</summary>
    static bool MakeCjkFont = false;
    static string CjkTtf = "";
    static int CjkSize = 12;
    static string CjkCharset = "cjk";
    /// <summary>--chars：配合 --charset list 用的显式字表（只渲这几个字），补空白格用。</summary>
    static string CjkChars = "";
    static string CjkName = "ntl_font_cjk";
    static string CjkFromWin = "";
    static string CjkSourceFont = "fnt_main";
    /// <summary>--font-native 的强制来源种类（game / base-mod；不给则按 fonts/ntl_native_sources.json 的优先级）。</summary>
    static string? FontSource = null;

    /// <summary>--cache-max-set &lt;MB&gt;（GUI-M07）：只把上限写进 config.json 的 cache_max_mb。
    /// 刻意**不做**部署/缓存应用/启动 Steam —— GUI 的设置项不该有副作用；
    /// 旧组合 --launch --cache-max MB 保留兼容（那条路径仍会顺带部署+启动）。</summary>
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

    /// <summary>--launch &lt;chapter&gt;：查缓存→命中则硬链接应用（秒开）→ 否则部署→ 存缓存 → 由 Steam 拉起游戏。</summary>
    static int LaunchWithCache(string gameRoot, string chapter, string cacheMaxMb)
    {
        // 玩家设置的缓存上限写回 config.json
        if (!string.IsNullOrEmpty(cacheMaxMb) && long.TryParse(cacheMaxMb, out var mb) && mb > 0)
        {
            // ★ 2026-09-29：这里以前是**裸 JsonNode.Parse** —— config.json 里一旦有重复键就抛
            //   「An item with the same key has already been added」（整条 --launch 路径崩）。
            //   统一走 ConfigFile（重复键自愈 + 无 BOM + 镜像到存档区）。
            ConfigFile.Set(gameRoot, "cache_max_mb", JsonValue.Create(mb));
            Console.WriteLine(L("缓存上限已设为 {0} MB", mb));
        }

        // 0) 更新检测：缓存命中也可能是「游戏更新了、本体被换回原版」的情况，
        //    直接硬链接会把游戏静默回退到旧版本 ⇒ 先检测，需要确认就停下并提示。
        if (!NoUpdateCheck && !GameUpdate.Gate(gameRoot, Yes, "launch")) return 2;

        // ★ --launch all：目标名 "all" 不是章节目录名（没有 all_windows\data.win）。
        //   以前这里直接 Deploy(gameRoot, "all") ⇒ 打印「找不到 ...\all_windows\data.win」+
        //   「[错误] 部署 all 失败」（GUI 章节下拉选「all」再点【部署并启动】必然踩到）。
        //   正确语义 = 全量部署 6 个产物（含章节选择器），然后照常由 Steam 启动。
        //   这条路径不走部署缓存：全量产物没有共享缓存键，而逐章部署自己会按签名跳过，已经够快。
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

        // C4 P0-3：把这次写进 live 的目标记进部署会话（Neutraled\deploy-session.json）。
        // 旧行为是 GUI 自己无条件轮询进程、退出后 --restore-chapter <chapter>（无开关 + 只还原一章），
        // 现在只有显式 --restore-session（或 GUI 里开 restore_on_exit）才还原，且按会话目标一起还原。
        DeploySession.Write(gameRoot, chapter, sessionTargets);

        // ★ 启动游戏之前**必须**确认存档联接不悬空：GM 在进程启动那一刻解析存档沙箱根，
        //   目标目录若不存在，整个文件子系统全线失效（dr-api.log 都写不出来，游戏内自愈也不可能 ——
        //   2026-10-03 实测）。这里补建的是**空目录**，不会动任何现有存档。
        RepairSaveLinks(gameRoot);

        // ★ 外部章节（Kristal 等）靠守候进程接管：游戏内没有任何"启动进程"的内置函数，
        //   守候没在跑时玩家选中外部章节只会看到提示。启动游戏前顺手把它拉起来（幂等）。
        WatchAutostart.EnsureWatcherIfNeeded(gameRoot);

        // C4 P1-6：--no-start 与 NTL_LAUNCH_DRYRUN 同一条分路 —— 部署/缓存/会话/自愈全跑，只差最后拉起 Steam。
        if (NoStart)
        {
            Console.WriteLine(L("  [no-start] --no-start → 已部署完成，不拉起 Steam"));
            return 0;
        }

        // NTL_LAUNCH_DRYRUN=1：只跑 部署/缓存/自愈 路径，不真的拉起 Steam。
        // 给自动化测试用（验证 --launch 的目标展开/参数，而不会在测试机上弹出游戏窗口）。
        if (Environment.GetEnvironmentVariable("NTL_LAUNCH_DRYRUN") == "1")
        {
            Console.WriteLine(L("  [dryrun] NTL_LAUNCH_DRYRUN=1 → 跳过 Steam 启动"));
            return 0;
        }

        // 交给 Steam 拉起（保证计时 / 云存档 / 成就）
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

        // 原版备份（backup）卫生：产物再正确，只要「原版兜底」被污染，还原/回滚就会把 mod 固化下来。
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

        // 内容级：文本 × 字体字形覆盖（复用已加载的 data，不额外 Load）
        int contentFail = 0;
        try
        {
            var crep = ContentCheck.CheckTarget(gameRoot, chapter, data, verbose: true,
                        rootUiOnly: string.Equals(chapter, "root", StringComparison.OrdinalIgnoreCase));
            if (crep.Verdict == "失败") contentFail = 1;
        }
        catch (Exception cex) { Console.WriteLine(L("  内容级自检抛异常: ") + cex.GetType().Name + ": " + cex.Message); contentFail = 1; }

        return (coreObj && initScript && bootHasInit && contentFail == 0 && backupFail == 0) ? 0 : 1;
    }
}