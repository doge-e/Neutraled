using System.Text.Json;

namespace Neutraled.Studio;

public static class Program
{
    public static string GameRoot => DetectGameRoot();
    public static string NeutraledRoot => Path.Combine(GameRoot, "Neutraled");
    public static string LiveRoot => Path.Combine(NeutraledRoot, "live");
    public static string ModsRoot => Path.Combine(NeutraledRoot, "mods");
    /// <summary>v1.1.0: Studio was merged into ntl-gui.exe, so "spawn the builder again" means spawning ourselves
    /// again (--deploy / --launch). The name BuilderExe is kept (the --headless selftest JSON field has been
    /// called that since 1.0.x; do not break scripts).</summary>
    public static string SelfExe => Path.Combine(AppContext.BaseDirectory, "ntl-gui.exe");
    public static string BuilderExe => Environment.ProcessPath ?? SelfExe;
    public static string ApiRegistry => Path.Combine(NeutraledRoot, "api-registry.json");

    public static string DetectGameRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DELTARUNE.exe")) &&
                Directory.Exists(Path.Combine(dir.FullName, "chapter1_windows")))
                return dir.FullName;
            dir = dir.Parent;
        }
        dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++)
        {
            if (string.Equals(dir.Name, "Neutraled", StringComparison.OrdinalIgnoreCase))
                return dir.Parent?.FullName ?? dir.FullName;
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    /// <summary>Self-test mode (--selftest): triggers completion and other interactions automatically after start-up, for unattended verification.</summary>
    public static bool SelfTest { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // UX-29: --headless runs scriptable checks only and creates no window (selftest / plan).
        if (args.Any(a => a.Equals("--headless", StringComparison.OrdinalIgnoreCase)))
            return RunHeadless(args);
        SelfTest = args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
        // v1.1.0: Studio is a library (it no longer produces an exe), so the WinForms source generator does
        // not emit ApplicationConfiguration; do the same initialisation explicitly here (equivalent to the
        // default ApplicationConfiguration.Initialize() behaviour).
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.Run(new MainForm());
        return 0;
    }

    /// <summary>Windowless Studio entry point: --headless selftest checks the environment; --headless plan [--chapter X] prints the deploy arguments.</summary>
    private static int RunHeadless(string[] args)
    {
        var tail = args.SkipWhile(a => !a.Equals("--headless", StringComparison.OrdinalIgnoreCase)).Skip(1).ToArray();
        var action = tail.FirstOrDefault(a => !a.StartsWith("-", StringComparison.Ordinal))?.ToLowerInvariant() ?? "selftest";
        return action switch
        {
            "selftest" => HeadlessSelfTest(),
            "plan" => HeadlessPlan(tail),
            _ => HeadlessUsage(action)
        };
    }

    private static string HeadlessOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return "";
    }

    private static int HeadlessUsage(string action)
    {
        Console.Error.WriteLine("ntl-gui.exe studio --headless selftest | --headless plan [--chapter root|chapter1..chapter5|all]");
        Console.Error.WriteLine("unknown headless action: " + action);
        return 2;
    }

    private static int HeadlessSelfTest()
    {
        var checks = new List<(string Name, bool Ok, string Value)>
        {
            ("gameRoot", Directory.Exists(GameRoot), GameRoot),
            ("neutraledRoot", Directory.Exists(NeutraledRoot), NeutraledRoot),
            ("liveRoot", Directory.Exists(LiveRoot), LiveRoot),
            ("modsRoot", Directory.Exists(ModsRoot), ModsRoot),
            ("builderExe", File.Exists(BuilderExe), BuilderExe),
            ("apiRegistry", File.Exists(ApiRegistry), ApiRegistry)
        };
        bool ok = true;
        foreach (var c in checks) ok &= c.Ok;
        var result = new
        {
            ok,
            action = "selftest",
            gameRoot = GameRoot,
            neutraledRoot = NeutraledRoot,
            builderExe = BuilderExe,
            checks = checks.Select(c => new { c.Name, c.Ok, c.Value })
        };
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = false }));
        return ok ? 0 : 1;
    }

    private static int HeadlessPlan(string[] args)
    {
        var chapter = HeadlessOption(args, "--chapter");
        if (chapter.Length == 0) chapter = "root";
        var valid = chapter is "root" or "all" or "chapter1" or "chapter2" or "chapter3" or "chapter4" or "chapter5";   // ntl:chapter4-ok explicit chapter allow-list
        var result = new
        {
            ok = valid,
            action = "plan",
            chapter,
            args = "--deploy --chapter " + chapter,
            error = valid ? "" : "invalid chapter: " + chapter
        };
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = false }));
        return valid ? 0 : 2;
    }

    /// <summary>Runs the builder and streams its output back in real time.</summary>
    public static async Task<int> RunBuilderAsync(string args, Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(BuilderExe)) { onLine?.Invoke(Localizer.T("[错误] 找不到 ntl-gui.exe")); return -1; }
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = BuilderExe, Arguments = args,
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = NeutraledRoot
        };
        using var p = new System.Diagnostics.Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine?.Invoke(e.Data); };
        p.Start();
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        await p.WaitForExitAsync(ct);
        return p.ExitCode;
    }

    /// <summary>C4 P1-6: launching the game always goes through builder --launch (deploy / cache / session / self-heal
    ///   in one chain); no more bare steam://. A bare --launch = root; for a chapter use ntl-gui, the CLI, or
    ///   the Studio toolbar chapter picker (that picker is used for deploys only).</summary>
    public static async Task LaunchGameAsync(Action<string>? onLine = null)
    {
        try
        {
            var rc = await RunBuilderAsync("--launch", onLine);
            if (rc != 0)
                MessageBox.Show(Localizer.T("启动失败（退出码 {0}）；详见日志", rc), "Neutraled Studio");
        }
        catch (Exception ex) { MessageBox.Show(Localizer.T("启动游戏失败: {0}", ex.Message), "Neutraled Studio"); }
    }

    /// <summary>Requests a hot reload of the live scripts in game (writes a flag file that the game checks and then acts on).</summary>
    public static void RequestHotReload()
    {
        try
        {
            Directory.CreateDirectory(NeutraledRoot);
            File.WriteAllText(Path.Combine(NeutraledRoot, "reload.flag"),
                DateTime.Now.ToString("O"));
        }
        catch { }
    }

    /// <summary>Reads the tail of the game runtime log.</summary>
    public static string ReadGameLog(int maxLines = 400)
    {
        try
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DELTARUNE", "Neutraled", "dr-api.log");
            if (!File.Exists(p)) return "";
            var lines = File.ReadAllLines(p);
            return string.Join(Environment.NewLine, lines.TakeLast(maxLines));
        }
        catch { return ""; }
    }
}
