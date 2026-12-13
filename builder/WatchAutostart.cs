using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Lifecycle of the watcher process (--watch-external): single-instance check / on-demand launch / autostart at boot (logon · unlock · per-minute fallback).
///
/// Why this must exist: there is **no** built-in function in the game to "start a process / open a URL" (in this machine's data.win function table
/// url_open / os_start_process / execute_program / execute_shell all do not exist, byte-level evidence from 2026-10-03),
/// so when the player selects an external chapter such as Kristal in the selector, only the **already running** watcher process can
/// read launch-request.json and launch the external engine; if the watcher is not running, the player only sees the in-game hint "no launcher detected".
/// Therefore: ① make sure the watcher is running before starting the game; ② logon/unlock/per-minute fallback, so it can come back by itself if killed by accident.
/// </summary>
public static class WatchAutostart
{
        /// <summary>Cross-process single-instance check; Local\ = one per logon session (the watcher is a pure user-mode process and does not need to span sessions).</summary>
    public const string MutexName = @"Local\NeutraledWatchExternal";

    private const string TaskName = "NeutraledWatcher";
    private const string StartupName = "Neutraled Watch.vbs";

        /// <summary>Whether the watcher process is already running. When the watcher is force-killed the mutex object disappears automatically ⇒ this returns false (can be used to restart it).</summary>
    public static bool IsWatcherAlive()
    {
        try
        {
            using var m = Mutex.OpenExisting(MutexName);
            return true;
        }
        catch { return false; }
    }

        /// <summary>Called by the watcher process **itself**: takes exclusive ownership on success; returns null if a watcher is already running (this start should just exit).</summary>
    public static Mutex? TryAcquireWatcherMutex()
    {
        try
        {
            var m = new Mutex(true, MutexName, out bool createdNew);
            if (createdNew) return m;
            m.Dispose();
            return null;
        }
        catch { return null; }
    }

    private static string WatcherVbs(string gameRoot) =>
        Path.Combine(Paths.NeutraledRoot(gameRoot), "scripts", "watch-external.vbs");

    private static string StartupVbs() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     "Microsoft", "Windows", "Start Menu", "Programs", "Startup", StartupName);

        /// <summary>--ensure-watcher: start a watcher immediately if none is running; already running = no-op (idempotent, safe to call repeatedly from the GUI / deploy / launcher).</summary>
    public static int EnsureRunningCli(string gameRoot)
    {
        if (IsWatcherAlive())
        {
            Console.WriteLine(L("  守候进程已在运行（无需重复启动）"));
            return 0;
        }
        Console.WriteLine(L("  没有检测到守候进程 → 正在启动..."));
        return StartWatcher(gameRoot) ? 0 : 1;
    }

        /// <summary>Starts a watcher process immediately (windowless, detached from the console). Returns true = single-instance mutex confirmed within 3 seconds.</summary>
    public static bool StartWatcher(string gameRoot, bool quiet = false)
    {
        try
        {
                        // v1.1.0: the watcher process = ntl-gui.exe (the builder has been merged into the GUI). Paths.SelfExe handles the case of running the library via dotnet.
            var self = Paths.SelfExe;
            if (string.IsNullOrEmpty(self) || !File.Exists(self))
            {
                if (!quiet) Console.WriteLine(L("  [警告] 拿不到自身 exe 路径，无法启动守候进程"));
                return false;
            }
            var root = Paths.NeutraledRoot(gameRoot);
            Directory.CreateDirectory(root);
            var args = "--watch-external --game \"" + gameRoot + "\"";
            if (!SpawnDetached(self, args, root))
            {
                                // fallback (non-Windows / CreateProcess failure): normal start. Note that the child process **inherits** our
                                // stdout/stderr handles, so a caller that relies on reading the pipe to EOF to detect completion would be blocked — this only happens on this path.
                var psi = new System.Diagnostics.ProcessStartInfo(self)
                {
                    Arguments = args, WorkingDirectory = root, UseShellExecute = false,
                    CreateNoWindow = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                System.Diagnostics.Process.Start(psi);
            }
            for (int i = 0; i < 20 && !IsWatcherAlive(); i++) Thread.Sleep(150);
            if (IsWatcherAlive())
            {
                if (!quiet) Console.WriteLine(L("  ✅ 守候进程已启动（选中 Kristal 等外部章节时会自动接管）"));
                return true;
            }
            if (!quiet) Console.WriteLine(L("  [警告] 守候进程启动 3 秒后仍未就绪（看 Neutraled\\logs\\watch-external.log）"));
            return false;
        }
        catch (Exception ex)
        {
            if (!quiet) Console.WriteLine(L("  [警告] 启动守候进程失败: {0}", ex.Message));
            return false;
        }
    }

        /// <summary>--watch-autostart [on|off|status]; defaults to status (read-only, does not modify the user's system).</summary>
    public static int Cli(string gameRoot, string? mode)
    {
        var m = (mode ?? "").Trim().ToLowerInvariant();
        switch (m)
        {
            case "":
            case "status":
                return Status(gameRoot);
            case "on":
            case "enable":
                return Enable(gameRoot);
            case "off":
            case "disable":
                return Disable(gameRoot);
            default:
                Console.WriteLine(L("  [错误] 未知参数: {0}（可用: on / off / status）", mode ?? ""));
                return 1;
        }
    }

    public static int Status(string gameRoot)
    {
        Console.WriteLine(L("===== 守候进程自启：状态 ====="));
        Console.WriteLine(L("  守候进程: {0}", IsWatcherAlive() ? L("正在运行") : L("没有运行")));
        var (rcTask, outTask) = RunSchtasks("/Query /TN \"" + TaskName + "\"");
        Console.WriteLine(L("  计划任务 {0}: {1}", TaskName, rcTask == 0 ? L("已注册（登录 / 解锁 / 每 1 分钟兜底）") : L("未注册")));
        if (rcTask == 0 && outTask.Length > 0)
        {
            foreach (var line in outTask.Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("状态") || t.StartsWith("Status"))
                {
                    Console.WriteLine(L("    {0}", t));
                    break;
                }
            }
        }
        var sv = StartupVbs();
        Console.WriteLine(L("  开机启动项: {0} → {1}", sv, File.Exists(sv) ? L("存在") : L("不存在")));
        var wv = WatcherVbs(gameRoot);
        Console.WriteLine(L("  启动器脚本: {0} → {1}", wv, File.Exists(wv) ? L("存在") : L("不存在")));
        if (!IsWatcherAlive())
            Console.WriteLine(L("  提示: 现在跑一次 --ensure-watcher 可以立刻把守候拉起来（不必等下次登录）。"));
        return 0;
    }

    public static int Enable(string gameRoot)
    {
        Console.WriteLine(L("===== 守候进程自启：开启 ====="));
        bool scriptOk = false, startupOk = false, taskOk = false;

        try
        {
            var vbs = WatcherVbs(gameRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(vbs)!);
            WriteScript(vbs, WatcherVbsBody(gameRoot));
            Console.WriteLine(L("  ✅ 启动器已写入: {0}", vbs));
            scriptOk = true;
        }
        catch (Exception ex) { Console.WriteLine(L("  [错误] 写启动器失败: {0}", ex.Message)); }

        try
        {
            var sv = StartupVbs();
            Directory.CreateDirectory(Path.GetDirectoryName(sv)!);
            WriteScript(sv, StartupVbsBody(gameRoot));
            Console.WriteLine(L("  ✅ 开机启动项已写入: {0}", sv));
            startupOk = true;
        }
        catch (Exception ex) { Console.WriteLine(L("  [错误] 写开机启动项失败: {0}", ex.Message)); }

        if (scriptOk)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "ntl-watcher-task.xml");
            try
            {
                File.WriteAllText(tmp, TaskXml(gameRoot), new UnicodeEncoding(false, true));
                var (rc, outp) = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F");
                if (rc == 0)
                {
                    Console.WriteLine(L("  ✅ 计划任务 {0} 已注册（登录 / 解锁 / 每 1 分钟兜底；免管理员）", TaskName));
                    taskOk = true;
                }
                else
                {
                    Console.WriteLine(L("  [错误] 注册计划任务失败（退出码 {0}）: {1}", rc, outp.Trim()));
                    Console.WriteLine(L("         不影响使用：开机启动项已经能拉起守候，只是被误杀后要等下次登录。"));
                }
            }
            catch (Exception ex) { Console.WriteLine(L("  [错误] 注册计划任务失败: {0}", ex.Message)); }
            finally { try { File.Delete(tmp); } catch { } }
        }

        if (!IsWatcherAlive())
        {
            Console.WriteLine(L("  现在把守候拉起来:"));
            StartWatcher(gameRoot);
        }
        else Console.WriteLine(L("  守候进程已在运行。"));
        Console.WriteLine(L("  小结: 启动器 {0} / 开机项 {1} / 计划任务 {2}（三者任一可用就不会丢掉守候）",
            scriptOk ? L("OK") : L("失败"), startupOk ? L("OK") : L("失败"), taskOk ? L("OK") : L("失败")));
        return (scriptOk && (taskOk || startupOk)) ? 0 : 1;
    }

        /// <summary>Rewrites the watcher launcher (and any existing autostart entry) to point at <paramref name="guiExe"/>.
        /// For the installer: it is not the exe that will run the watcher in the future, so Paths.SelfExe must not be used as a stand-in.</summary>
    public static bool RefreshScripts(string gameRoot, string? guiExe = null)
    {
        var self = string.IsNullOrWhiteSpace(guiExe) ? Paths.SelfExe : guiExe!;
        if (string.IsNullOrWhiteSpace(self) || !File.Exists(self)) return false;
        var vbs = WatcherVbs(gameRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(vbs)!);
        WriteScript(vbs, WatcherVbsBody(gameRoot, self));
        var sv = StartupVbs();
        if (File.Exists(sv)) WriteScript(sv, StartupVbsBody(gameRoot));
        return true;
    }

    public static int Disable(string gameRoot)
    {
        Console.WriteLine(L("===== 守候进程自启：关闭 ====="));
        var (rc, outp) = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
        if (rc == 0) Console.WriteLine(L("  ✅ 计划任务 {0} 已删除", TaskName));
        else if (outp.Contains("找不到") || outp.Contains("cannot find", StringComparison.OrdinalIgnoreCase) || outp.Contains("ERROR: The system cannot find"))
            Console.WriteLine(L("  计划任务本来就没注册（跳过）"));
        else Console.WriteLine(L("  [警告] 删除计划任务失败: {0}", outp.Trim()));

        var sv = StartupVbs();
        try
        {
            if (File.Exists(sv)) { File.Delete(sv); Console.WriteLine(L("  ✅ 开机启动项已删除: {0}", sv)); }
            else Console.WriteLine(L("  开机启动项本来就不存在（跳过）"));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 删除开机启动项失败: {0}", ex.Message)); }

        Console.WriteLine(IsWatcherAlive()
            ? L("  注意：当前正在跑的守候进程**没有**被杀掉（它只影响下次登录/兜底）；要立刻停它请在任务管理器结束 ntl-gui.exe（命令行里带 --watch-external 那个）。")
            : L("  当前没有守候进程在跑。"));
        return 0;
    }

        /// <summary>If there is an **enabled external chapter** and the watcher is not running → launch it. Called before starting the game; failure does not block startup.</summary>
    public static void EnsureWatcherIfNeeded(string gameRoot)
    {
        try
        {
            if (IsWatcherAlive()) return;
            bool hasExternal = false;
            foreach (var e in Chapters.LoadExternalList(gameRoot))
                if (e.TryGetValue("exe", out var v) && v is string s && s.Length > 0) { hasExternal = true; break; }
            if (!hasExternal) return;                  // no external chapter installed, so don't run a resident process for nothing
            Console.WriteLine(L("  外部章节需要守候进程 → 正在启动..."));
            StartWatcher(gameRoot);
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 守候进程自检失败: {0}", ex.Message)); }
    }

        // ───────────────────────── script and scheduled task contents ─────────────────────────

    private static string WatcherVbsBody(string gameRoot) => WatcherVbsBody(gameRoot, Paths.SelfExe);

    private static string WatcherVbsBody(string gameRoot, string self)
    {
                // v1.1.0: the single exe = ntl-gui.exe. The script self-locates to <game root>\Neutraled\scripts\
                // and derives it from here/root/game, avoiding a hard-coded install drive letter (older versions used to flip back and forth between E: and C:).
                // ★ --game must be the **game root**, not the Neutraled directory: root used to be passed down here (the 1.0.3 / 1.0.4 release builds
                //   had this bug), so the watcher launched by "logon / unlock / per-minute fallback" treated Neutraled as the game root the whole time.
                //   After self-location, game is always root's parent directory, which satisfies this naturally; root is still used as the watcher's working directory.
        var sb = new StringBuilder();
        sb.Append("' Neutraled watcher launcher (generated by ntl-gui.exe --watch-autostart on; can be regenerated anytime)\r\n");
        sb.Append("' Role: launches --watch-external with no window and no popup. When an external chapter such as Kristal is selected, it can only take over while this is running.\r\n");
        sb.Append("Option Explicit\r\n");
        sb.Append("Dim fso, sh, here, root, game, ntl\r\n");
        sb.Append("Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n");
        sb.Append("Set sh  = CreateObject(\"WScript.Shell\")\r\n");
                // self-location: the script always lives under <game root>\Neutraled\scripts\, with no hard-coded install drive/path.
                // This way the same .vbs can go straight into the repo and the release package, and no rewrite is needed when changing machines / install directories.
        sb.Append("here = fso.GetParentFolderName(WScript.ScriptFullName)\r\n");
        sb.Append("root = fso.GetParentFolderName(here)\r\n");
        sb.Append("game = fso.GetParentFolderName(root)\r\n");
        sb.Append("ntl = root & \"\\bin\\ntl-gui.exe\"\r\n");
        sb.Append("If Not fso.FileExists(ntl) Then WScript.Quit 0\r\n");
        sb.Append("sh.CurrentDirectory = root\r\n");
        sb.Append("sh.Run \"\"\"\" & ntl & \"\"\" --watch-external --game \"\"\" & game & \"\"\"\", 0, False\r\n");
        return sb.ToString();
    }

    private static string StartupVbsBody(string gameRoot)
    {
        var target = WatcherVbs(gameRoot);
        var sb = new StringBuilder();
        sb.Append("' Neutraled logon-autostart trampoline (generated by ntl-gui.exe --watch-autostart on)\r\n");
        sb.Append("' Only starts scripts\\watch-external.vbs; the real launch logic lives there (single source).\r\n");
        sb.Append("Option Explicit\r\n");
        sb.Append("Dim fso, sh, target\r\n");
        sb.Append("Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n");
        sb.Append("Set sh  = CreateObject(\"WScript.Shell\")\r\n");
        sb.Append("target = \"" + target + "\"\r\n");
        sb.Append("If Not fso.FileExists(target) Then WScript.Quit 0\r\n");
        sb.Append("sh.Run \"wscript.exe //B //Nologo \"\"\" & target & \"\"\"\", 0, False\r\n");
        return sb.ToString();
    }

        /// <summary>Writes the .vbs: plain ASCII uses no BOM (most reliable for WSH); if it contains non-ASCII (e.g. a Chinese user name in the path), switch to UTF-16LE + BOM.</summary>
    private static void WriteScript(string path, string body)
    {
        bool ascii = true;
        foreach (var ch in body) if (ch > 0x7F) { ascii = false; break; }
        File.WriteAllText(path, body, ascii ? new UTF8Encoding(false) : new UnicodeEncoding(false, true));
    }

    private static string TaskXml(string gameRoot)
    {
        string user;
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            user = identity.Name;
        }
        catch { user = Environment.UserDomainName + "\\" + Environment.UserName; }
        var vbs = WatcherVbs(gameRoot);
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
        sb.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
        sb.Append("  <RegistrationInfo>\r\n");
        sb.Append("    <Description>Neutraled watcher: starts --watch-external at logon / unlock / every minute as a fallback (external chapters such as Kristal need it running)</Description>\r\n");
        sb.Append("  </RegistrationInfo>\r\n");
        sb.Append("  <Triggers>\r\n");
        sb.Append("    <LogonTrigger>\r\n      <Enabled>true</Enabled>\r\n      <UserId>" + SecurityElement.Escape(user) + "</UserId>\r\n    </LogonTrigger>\r\n");
        sb.Append("    <SessionStateChangeTrigger>\r\n      <Enabled>true</Enabled>\r\n      <UserId>" + SecurityElement.Escape(user) + "</UserId>\r\n      <StateChange>SessionUnlock</StateChange>\r\n    </SessionStateChangeTrigger>\r\n");
        sb.Append("    <TimeTrigger>\r\n");
        sb.Append("      <Repetition>\r\n        <Interval>PT1M</Interval>\r\n        <StopAtDurationEnd>false</StopAtDurationEnd>\r\n      </Repetition>\r\n");
        sb.Append("      <StartBoundary>2020-01-01T00:00:00</StartBoundary>\r\n      <Enabled>true</Enabled>\r\n    </TimeTrigger>\r\n");
        sb.Append("  </Triggers>\r\n");
        sb.Append("  <Principals>\r\n    <Principal id=\"Author\">\r\n      <UserId>" + SecurityElement.Escape(user) + "</UserId>\r\n");
        sb.Append("      <LogonType>InteractiveToken</LogonType>\r\n      <RunLevel>LeastPrivilege</RunLevel>\r\n    </Principal>\r\n  </Principals>\r\n");
        sb.Append("  <Settings>\r\n");
        sb.Append("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n");
        sb.Append("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n");
        sb.Append("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n");
        sb.Append("    <AllowHardTerminate>true</AllowHardTerminate>\r\n");
        sb.Append("    <StartWhenAvailable>true</StartWhenAvailable>\r\n");
        sb.Append("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n");
        sb.Append("    <IdleSettings>\r\n      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n      <RestartOnIdle>false</RestartOnIdle>\r\n    </IdleSettings>\r\n");
        sb.Append("    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n    <Enabled>true</Enabled>\r\n    <Hidden>false</Hidden>\r\n");
        sb.Append("    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n    <WakeToRun>false</WakeToRun>\r\n    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n    <Priority>7</Priority>\r\n");
        sb.Append("  </Settings>\r\n");
        sb.Append("  <Actions Context=\"Author\">\r\n    <Exec>\r\n      <Command>wscript.exe</Command>\r\n");
        sb.Append("      <Arguments>//B //Nologo \"" + SecurityElement.Escape(vbs) + "\"</Arguments>\r\n    </Exec>\r\n  </Actions>\r\n");
        sb.Append("</Task>\r\n");
        return sb.ToString();
    }

        // ───────────────────── detached launch (no handle inheritance) ─────────────────────
    //
        // ★ Pitfall encountered: when starting the watcher with Process.Start, the child process inherits the parent's stdout/stderr handles.
        //   The watcher is a resident process (alive for 12 hours by default), so **the parent's caller** never sees EOF:
        //   tested in PowerShell, `& ntl-gui.exe --ensure-watcher ... *> log` froze the whole pipeline,
        //   (the GUI's RunBuilderAsync reading stdout to EOF, and deploy scripts redirecting output, would hit the same problem).
        //   Start the process with DETACHED_PROCESS + bInheritHandles=false: it inherits no handles and has no console,
        //   so the child's standard handles are invalid ⇒ .NET degrades to discarding writes (the watcher already redirects output to a log file in GoSilent).
    private const uint DETACHED_PROCESS = 0x00000008;
    private const uint CREATE_NEW_PROCESS_GROUP = 0x00000200;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? lpApplicationName, string lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
        IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>Starts a child process fully detached (no console, no handle inheritance). Returns true on success.</summary>
    private static bool SpawnDetached(string exe, string args, string workDir)
    {
        if (!Platform.IsWindows) return false;
        try
        {
            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf<STARTUPINFO>();
            var cmd = "\"" + exe + "\" " + args;
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false,
                    DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP, IntPtr.Zero, workDir, ref si, out var pi))
                return false;
            try { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); } catch { }
            return true;
        }
        catch { return false; }
    }

        /// <summary>Runs schtasks and captures the output (returns -1 + explanation when the command is not found).</summary>
    private static (int rc, string output) RunSchtasks(string args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return (-1, L("无法启动 schtasks.exe"));
            var so = p.StandardOutput.ReadToEndAsync();
            var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20000)) { try { p.Kill(true); } catch { } return (-1, L("schtasks.exe 超时")); }
            var outp = (so.Result ?? "") + (se.Result ?? "");
            return (p.ExitCode, outp);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
