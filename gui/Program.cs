using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Neutraled.Gui;

/// <summary>Neutraled's single entry point (since v1.1.0 builder / Studio / the map, battle and story editors are all merged into this exe).
/// Dispatch rules (first match wins):
///   ntl-gui.exe --check-toolbox-layout | --print-deploy-args | --set-fast-deploy  → manager self-checks (kept as-is)
///   ntl-gui.exe mapedit [command...] (alias mer)                                  → map / battle / story editor (GUI or CLI)
///   ntl-gui.exe studio [command...]                                               → Studio script editor (including --headless)
///   ntl-gui.exe --headless alerts|selftest|plan|deploy-state|lang-report          → windowless manager self-checks
///   ntl-gui.exe &lt;data.win | chapterN&gt; (a single non-flag argument)                → opens the editor directly (dragging onto the exe icon works too)
///   ntl-gui.exe                                                                   → manager window (the only "user opens it directly" form)
///   ntl-gui.exe &lt;any other arguments&gt;                                             → builder CLI (--deploy/--launch/--lint/--watch-external/--install ...)
/// Merge approach: builder / studio / mapedit became libraries referenced by this project; each keeps Program.Main as its library entry,
/// so CLI behaviour (arguments, output, exit codes) is byte-for-byte the same as before the merge.</summary>
public static class Program
{
    /// <summary>Game root (probed upwards from the exe; nothing hard-coded).</summary>
    public static string GameRoot => DetectGameRoot();

    public static string NeutraledRoot => Path.Combine(GameRoot, "Neutraled");

    /// <summary>The current exe. After the merge, "launching builder again" means launching itself again (--watch-external / parallel deploy / CLI forwarding all go through it).</summary>
    public static string SelfExe => Neutraled.Builder.Paths.SelfExe;

    public static string ModsRoot => Path.Combine(NeutraledRoot, "mods");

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

    [STAThread]
    public static int Main(string[] args)
    {
        // Resolve isolated package/workspace invocations before any manager action, even when
        // somebody accidentally mixes them with a game-setting switch or --gui.
        if (Neutraled.Builder.WorkspaceCli.Handles(args)) return Neutraled.Builder.Program.Main(args);

        // ── 1) Manager self-check/emergency entries (no window, no deploy, no touching the game folder) ──
        //   ntl-gui.exe --print-deploy-args [--fast-deploy on|off]  → prints the command lines built by the three deploy paths
        //   ntl-gui.exe --check-toolbox-layout [zh|en]              → measures the toolbox dialog's control bounds / text height
        //   ntl-gui.exe --set-fast-deploy on|off                    → changes the setting directly (same as ticking it in the toolbox)
        // Self-check commands must express their verdict through the exit code (GUI-M09): 0=pass, 1=problems found, 2=argument error.
        if (args.Any(a => a.Equals("--check-toolbox-layout", StringComparison.OrdinalIgnoreCase)))
            return CheckToolboxLayout(args);

        if (args.Any(a => a.Equals("--print-deploy-args", StringComparison.OrdinalIgnoreCase)))
            return PrintDeployArgs(args);

        // Emergency entry (same as ticking it in the toolbox; lets you change it when the GUI cannot open; does not start a window):
        // usage: ntl-gui.exe --set-fast-deploy on|off
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals("--set-fast-deploy", StringComparison.OrdinalIgnoreCase))
            {
                try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
                // GUI-L12: an invalid value must not be silently written as off (that would quietly override the player's explicit setting).
                if (!DeployOptions.TryParseFlag(args[i + 1], out var fast))
                {
                    Console.Error.WriteLine("[selfcheck] ERROR: --set-fast-deploy only accepts on|off (also accepts true/false, 1/0, yes/no); got: " + args[i + 1]);
                    return 2;
                }
                DeployOptions.Load(NeutraledRoot);
                DeployOptions.FastDeploy = fast;
                DeployOptions.Save(NeutraledRoot);
                Console.WriteLine("[selfcheck] saved fast-deploy = " + (DeployOptions.FastDeploy ? "on" : "off")
                    + " -> " + DeployOptions.SettingsPath(NeutraledRoot));
                return 0;
            }

        // ── 2) Subcommands: mapedit / studio (they are libraries now; Main forwards verbatim) ──
        if (args.Length > 0)
        {
            var sub = args[0];
            if (sub.Equals("mapedit", StringComparison.OrdinalIgnoreCase) || sub.Equals("mer", StringComparison.OrdinalIgnoreCase))
            {
                // Also supports `ntl-gui.exe mapedit <data.win|chapterN>` to open the editor directly (in the editor's own CLI a
                // bare path is not a command name and falls through to "unknown command"; here we equivalently add a gui subcommand).
                var rest = args.Skip(1).ToArray();
                if (rest.Length >= 1
                    && (File.Exists(rest[0])
                        || System.Text.RegularExpressions.Regex.IsMatch(rest[0], @"^(root|chapter\d+)$",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                    rest = new[] { "gui" }.Concat(rest).ToArray();
                // Task 10: self-test guard -- must run before forwarding, and the guard code belongs to gui (the old mapedit assembly
                // has no such check, so it cannot protect itself against a replaced old copy).
                if (rest.Length > 0 && rest[0].Equals("mapedit-test", StringComparison.OrdinalIgnoreCase))
                {
                    int guard = SelfTestGuard.Ensure(rest);
                    if (guard != 0) return guard;
                }
                return NtlMapEdit.Program.Main(rest);
            }
            if (sub.Equals("studio", StringComparison.OrdinalIgnoreCase))
                return Neutraled.Studio.Program.Main(args.Skip(1).ToArray());

            // Dropping a data.win / chapter name onto the exe icon = open the editor directly (bypassing the manager).
            if (args.Length == 1 && !sub.StartsWith("-", StringComparison.Ordinal)
                && (File.Exists(sub) || System.Text.RegularExpressions.Regex.IsMatch(sub, @"^(root|chapter\d+)$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                return NtlMapEdit.Program.Main(new[] { "gui", sub });
        }

        // ── 3) Windowless manager self-check/automation entry (C4 P1-12): never creates a window, only reads files or forwards to builder. ──
        //   ntl-gui.exe --headless alerts|selftest|plan|deploy-state|lang-report [--json]
        if (Headless.IsHeadless(args))
            return Headless.Run(args);

        // ── 4) GUI (no arguments, or an explicit --gui) ──
        // The console window is hidden only when it **owns the console** (double-click / shortcut / launched from Explorer);
        // when started from cmd / PowerShell the window is kept, so the user's own terminal is not hidden.
        if (args.Length == 0 || args.Any(a => a.Equals("--gui", StringComparison.OrdinalIgnoreCase)))
        {
            HideConsoleIfOwned();
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
            return 0;
        }

        // ── 5) Everything else goes to the builder CLI (--deploy / --launch / --lint / --watch-external / --install ...) ──
        return Neutraled.Builder.Program.Main(args);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>Hides the console window only when this process is the sole user of the console (double-click/shortcut = exclusive).
    /// When started from cmd/PowerShell, GetConsoleProcessList still contains the shell itself, so count &gt; 1 → the window is left alone.</summary>
    private static void HideConsoleIfOwned()
    {
        try
        {
            var h = GetConsoleWindow();
            if (h == IntPtr.Zero) return;
            var pids = new uint[8];
            uint count = GetConsoleProcessList(pids, (uint)pids.Length);
            if (count <= 1) ShowWindow(h, 0);
        }
        catch { /* leave it alone if the console information is unavailable */ }
    }

    /// <summary>Structural self-check: constructs the toolbox dialog (without showing it), measures control bounds/text height and prints the switch and cost descriptions.
    /// usage: ntl-gui.exe --check-toolbox-layout [zh|en] (without a language it follows config.json's lang).</summary>
    private static int CheckToolboxLayout(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        using var owner = new MainForm();          // the constructor calls Localizer.Load(config.json.lang), so the language is set after that
        foreach (var a in args)
            if (a is "zh" or "en") Localizer.Current = a;
        Console.WriteLine($"[layout] language = {Localizer.Current}");

        using var dlg = owner.BuildToolboxDialog();
        dlg.CreateControl();
        dlg.PerformLayout();
        Console.WriteLine($"[layout] client area = {dlg.ClientSize.Width} x {dlg.ClientSize.Height}");
        int bad = 0;
        // v1.1.1: as tool entries grew, the content area became AutoScroll (window height is capped). The self-check must recurse into containers
        // and treat vertical overflow according to "has a scrollable ancestor": horizontal overflow/clipped text is always an error, while vertical overflow is allowed inside a scroll container.
        foreach (var c in Descendants(dlg))
        {
            var absRight = c.Right;
            var absBottom = c.Bottom;
            for (var p = c.Parent; p != null && p != dlg; p = p.Parent)
            {
                absRight += p.Left;
                absBottom += p.Top;
            }
            bool scrollable = HasScrollableAncestor(c, dlg);
            bool over = absRight > dlg.ClientSize.Width || (!scrollable && absBottom > dlg.ClientSize.Height);
            string extra = "";
            if (c is Label lb && lb.Text.Length > 0)
            {
                var need = TextRenderer.MeasureText(lb.Text, lb.Font,
                    new Size(Math.Max(1, lb.Width), int.MaxValue), TextFormatFlags.WordBreak);
                bool clipped = need.Height > lb.Height + 1;
                if (clipped) over = true;
                extra = $"  needH={need.Height,3} {(clipped ? "TEXT-CLIPPED" : "text-fits")} | " + lb.Text.Replace(Environment.NewLine, " ⏎ ");
            }
            // The criterion does not hard-code a Chinese substring: it compares directly against the current language text of that switch in the toolbox (both sides use the same key, so it cannot drift when the wording changes)
            else if (c is CheckBox cb) extra = "  | " + cb.Text + (cb.Text == Localizer.T("部署加速档（跳过输入重定向）") ? $"  [Checked={cb.Checked}]" : "");
            if (over) bad++;
            Console.WriteLine($"[layout] {c.GetType().Name,-10} T={absBottom - c.Height,4} H={c.Height,3} B={absBottom,4} W={c.Width,4} R={absRight,4} {(over ? "OVERFLOW" : "ok")}{extra}");
        }
        Console.WriteLine(bad == 0 ? "[layout] RESULT: all controls fit" : $"[layout] RESULT: {bad} control(s) overflow");
        // GUI-M09: the exit code is the verdict (it used to be always 0, so scripts/CI could not fail on it).
        return bad == 0 ? 0 : 1;
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }

    private static bool HasScrollableAncestor(Control c, Control stopAt)
    {
        for (var p = c.Parent; p != null && p != stopAt; p = p.Parent)
        {
            if (p is ScrollableControl sc && sc.AutoScroll) return true;
        }
        return false;
    }

    /// <summary>Self-check: prints the three deploy command lines for the current settings (or a temporary --fast-deploy on/off override).</summary>
    private static int PrintDeployArgs(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        DeployOptions.Load(NeutraledRoot);
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals("--fast-deploy", StringComparison.OrdinalIgnoreCase))
            {
                // GUI-L12: an invalid value fails with an error instead of silently counting as off.
                if (!DeployOptions.TryParseFlag(args[i + 1], out var fast))
                {
                    Console.Error.WriteLine("[selfcheck] ERROR: --fast-deploy only accepts on|off; got: " + args[i + 1]);
                    return 2;
                }
                DeployOptions.FastDeploy = fast;
                break;
            }

        Console.WriteLine("[selfcheck] fast-deploy = " + (DeployOptions.FastDeploy ? "on" : "off"));
        Console.WriteLine("[selfcheck] settings    = " + DeployOptions.SettingsPath(NeutraledRoot));
        // Match the GUI's actual behaviour (UX-04): [Deploy] = --launch <chapter> --no-start (writes the deploy session, uses the cache, just does not start Steam).
        Console.WriteLine("[selfcheck] deploy          : " + DeployOptions.AppendFastDeploy("--launch chapter1 --no-start"));
        Console.WriteLine("[selfcheck] deploy all      : " + DeployOptions.AppendFastDeploy("--launch all --no-start"));
        Console.WriteLine("[selfcheck] deploy + launch : " + DeployOptions.AppendFastDeploy("--launch chapter1"));
        return 0;
    }

    /// <summary>Starts an "external chapter watcher" process in the background (does not block the GUI).
    /// When a Kristal chapter is selected in-game, launch-request.json is written and the game exits; the watcher sees the request and starts the Kristal engine.
    /// Why this is necessary: measured GML runtime has no built-in function to start a process (execute_program etc. do not exist).
    /// After the merge the watcher process = itself (ntl-gui.exe --watch-external).</summary>
    public static void StartExternalWatcher()
    {
        try
        {
            var self = SelfExe;
            if (!File.Exists(self)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = self,
                Arguments = "--watch-external",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }

    /// <summary>Runs a builder command (after the merge this is running itself with builder arguments), streaming output lines back in real time.</summary>
    public static async Task<int> RunBuilderAsync(string args, Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        var self = SelfExe;
        if (!File.Exists(self))
        {
            onLine?.Invoke(Localizer.T("[错误] 找不到 ntl-gui.exe: {0}", self));
            return -1;
        }
        var psi = new ProcessStartInfo
        {
            FileName = self,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = NeutraledRoot
        };
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine?.Invoke(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        await p.WaitForExitAsync(ct);
        return p.ExitCode;
    }

    // C4 P1-13 / P1-6: there used to be a LaunchGame() here (bare steam:// launch, bypassing --launch's deploy and cache),
    // and it has no call sites left -- keeping it would only make people think it still works, so it was removed.
}
