using Microsoft.Win32;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Installer: installs Neutraled onto the player's DELTARUNE and can fully restore it.
///
/// Design principles:
///   1. **Never modify any existing file**: only add the Neutraled/ directory; at deploy time the data.win backup goes into
///      Neutraled/backup/ (not an in-place edit)
///   2. **Fully restorable**: --uninstall restores data.win to the backup version and removes Neutraled/ artifacts
///   3. **Never touch saves**: official saves live in %LOCALAPPDATA%\DELTARUNE; install/uninstall leave them alone
///   4. **Steam compatible**: after install the game still launches through Steam (playtime/cloud saves work)
/// </summary>
public static class Installer
{
    /// <summary>Automatically locates the DELTARUNE install directory from the Steam registry / common paths.</summary>
    public static List<string> FindGameDirs()
    {
        var found = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try
            {
                var full = Path.GetFullPath(p);
                if (File.Exists(Path.Combine(full, "DELTARUNE.exe")) && !found.Contains(full))
                    found.Add(full);
            }
            catch { }
        }

        // 1) Steam library folders
        foreach (var root in new[]
        {
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam",
            @"D:\Steam", @"E:\Steam", @"F:\Steam",
            @"D:\steam", @"E:\steam", @"F:\steam",
        })
        {
            try
            {
                var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                foreach (var line in File.ReadAllLines(vdf))
                {
                    var t = line.Trim();
                    var i = t.IndexOf("\"path\"", StringComparison.Ordinal);
                    if (i < 0) continue;
                    var start = t.IndexOf('"', i + 6);
                    var end = t.IndexOf('"', start + 1);
                    if (start < 0 || end < 0) continue;
                    var lib = t.Substring(start + 1, end - start - 1).Replace("\\\\", "\\");
                    Add(Path.Combine(lib, "steamapps", "common", "DELTARUNE"));
                }
            }
            catch { }
        }

        // 2) Registry (Steam App 1671210)
        if (!OperatingSystem.IsWindows()) return found;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671210");
            Add(k?.GetValue("InstallLocation") as string);
        }
        catch { }
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Valve\Steam");
            var sp = k?.GetValue("SteamPath") as string;
            Add(Path.Combine(sp ?? "", "steamapps", "common", "DELTARUNE"));
        }
        catch { }

        return found;
    }

    /// <summary>--install [--game &lt;dir&gt;] [--src &lt;content dir&gt;]: installs Neutraled into the game directory.</summary>
    public static int Install(string? gameRoot, string? srcArg = null)
    {
        Console.WriteLine(L("===== Neutraled 安装器 ====="));

        if (string.IsNullOrEmpty(gameRoot))
        {
            var dirs = FindGameDirs();
            if (dirs.Count == 0)
            {
                Console.WriteLine(L("[错误] 没找到 DELTARUNE 安装目录，请用 --game <目录> 指定"));
                return 1;
            }
            gameRoot = dirs[0];
            Console.WriteLine(L("  自动检测到: {0}", gameRoot));
            if (dirs.Count > 1) Console.WriteLine(L("  （另有 {0} 个候选，可用 --game 指定）", dirs.Count - 1));
        }

        if (!File.Exists(Path.Combine(gameRoot, "DELTARUNE.exe")))
        {
            Console.WriteLine(L("[错误] 该目录没有 DELTARUNE.exe: {0}", gameRoot));
            return 1;
        }

        var ntlRoot = Paths.NeutraledRoot(gameRoot);
        var selfDir = AppContext.BaseDirectory;
        var srcRoot = ResolveSourceRoot(selfDir, srcArg);

        Console.WriteLine(L("  游戏目录: {0}", gameRoot));
        Console.WriteLine(L("  源目录:   {0}", srcRoot));
        Console.WriteLine(L("  目标:     {0}", ntlRoot));

        static bool HasApi(string d) =>
            Directory.Exists(Path.Combine(d, "api")) && Directory.Exists(Path.Combine(d, "docs"));

        /// <summary>Locates the "source" to install (the directory containing api/ live/ docs/). All four layouts must be supported:
        ///   Explicit: --src &lt;dir&gt;
        ///   New release package: &lt;out&gt;/install/ntl-gui.exe + &lt;out&gt;/src/ ⇒ take the sibling src/
        ///   Dev: &lt;game&gt;/Neutraled/gui/bin/Release/net9.0-windows → 4 levels up = Neutraled/
        ///   Old release package: &lt;out&gt;/bin/ntl-gui.exe → 1-3 levels up = &lt;out&gt;
        /// (Once only the dev layout was recognized, so installing a standalone release package reported "copied 0 directories".)</summary>
        static string ResolveSourceRoot(string selfDir, string? srcOverride)
        {
            if (!string.IsNullOrEmpty(srcOverride))
            {
                var s = Path.GetFullPath(srcOverride);
                if (HasApi(s)) return s;
                Console.WriteLine(L("  [警告] --src 目录里没有 api/ 与 docs/，忽略: {0}", s));
            }
            foreach (var cand in new[] { Path.Combine(selfDir, "..", "src"), Path.Combine(selfDir, "src") })
            {
                var c = Path.GetFullPath(cand);
                if (HasApi(c)) return c;
            }
            var dev = Path.GetFullPath(Path.Combine(selfDir, "..", "..", "..", ".."));
            if (HasApi(dev)) return dev;
            var dir = new DirectoryInfo(selfDir);
            for (int i = 0; i < 4 && dir != null; i++)
            {
                if (HasApi(dir.FullName)) return dir.FullName;
                dir = dir.Parent;
            }
            return dev;
        }

        // 1) Back up the original data.win (only once)
        //    Since C2 the backup has a **single writer, Baseline**: two copies (<game root>\backup and Neutraled\backup)
        //    + the baseline.json ledger + read-only protection. The old implementation "trusted live by existence" and would back up an already-deployed artifact as the original
        //    (the contamination pattern identified by the A2 audit on 2026-10-31); this code no longer does its own File.Copy.
        Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot));
        int backed = 0;
        // The chapter count is not hard-coded to 5: game updates/DLC may add chapters (chapter6_windows…). The backup is an append-only
        // safety net; missing one = that chapter can never be restored to the original again (better to list a few paths that do not exist).
        int slotMax = 5;
        try { slotMax = Math.Max(slotMax, GameUpdate.DiscoveredSlotCount(gameRoot)); } catch { }
        var backupSlots = new List<string> { "root" };
        for (int ci = 1; ci <= slotMax; ci++) backupSlots.Add("chapter" + ci);
        foreach (var slot in backupSlots)
        {
            if (!File.Exists(Paths.ChapterDataWin(gameRoot, slot))) continue;
            if (Baseline.PrepareForDeploy(gameRoot, slot)) backed++;
        }
        Console.WriteLine(L("  原版备份: {0} 个槽位已确认（两处备份 + 只读保护，基线账本已同步）", backed));

        // 2) Copy what Neutraled needs at runtime (api / live / mods / docs / builder / gui)
        // Guard: in the dev environment "source dir == target dir"; skip copying then (otherwise it copies itself and locks files)
        bool samePlace = string.Equals(Path.GetFullPath(srcRoot).TrimEnd('\\'),
                                       Path.GetFullPath(ntlRoot).TrimEnd('\\'),
                                       StringComparison.OrdinalIgnoreCase);
        if (samePlace)
        {
            Console.WriteLine(L("  源与目标相同（开发环境），跳过文件复制"));
        }
        else
        {
            // tools/ = LÖVE runtime (needed by external Kristal chapters); bside/ = B-side save templates; scripts/ = helper scripts
            // ★ Added in batch 12: lang = external language packs (used by in-game lang <code>), themes = external themes,
            //   plugins = user plugins, web = static pages for the web UI (WebUi reads them first and falls back to the built-in page)
            // ★ Batch 14: fonts = CJK font packs injected at deploy time (the Injector reads Neutraled/fonts/*.json),
            //   templates = scaffolding templates for --new-chapter, kristal = lib.lua injected by the merged Kristal console,
            //   kristal-maps = room maps (api/ntl_map_load.gml reads from Neutraled/kristal-maps/),
            //   sdk = plugin SDK contract sources. Previously only api/live/mods/docs etc. were copied, so installs from a release package lacked these.
            string[] copyDirs = { "api", "live", "mods", "docs", "tools", "bside", "scripts", "lang", "themes", "plugins", "web", "fonts", "templates", "kristal", "kristal-maps", "sdk", "console-theme.json" };
            int copied = 0;
            int skippedFiles = 0;
            var copyErrors = new List<string>();
            // Task 50: directories the player edits. An upgrade install only fills gaps there instead of replacing
            // same-named files with the package copies. mods/ already worked this way after a release sample overwrote
            // a player's edits; live/ (runtime scripts the editor saves), plugins/ (user plugin sources), themes/ and lang/
            // (user themes and translations) are just as editable, and Install used to overwrite them silently.
            var userDataDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mods", "live", "plugins", "themes", "lang" };
            foreach (var d in copyDirs)
            {
                var s = Path.Combine(srcRoot, d);
                var t = Path.Combine(ntlRoot, d);
                bool overwrite = !(userDataDirs.Contains(d) && Directory.Exists(t));
                try
                {
                    if (Directory.Exists(s)) { skippedFiles += CopyDir(s, t, overwrite, copyErrors); copied++; }
                    else if (File.Exists(s))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(t)!);
                        File.Copy(s, t, overwrite);
                        copied++;
                    }
                }
                catch (Exception ex) { copyErrors.Add(d + ": " + ex.Message); }
            }
            if (copyErrors.Count > 0)
            {
                Console.WriteLine(L("  [警告] 有 {0} 个文件复制失败（安装可能不完整）：", copyErrors.Count));
                foreach (var e in copyErrors.Take(8)) Console.WriteLine("    " + e);
                if (copyErrors.Count > 8) Console.WriteLine(L("    … 其余 {0} 条见日志", copyErrors.Count - 8));
            }
            // Executables: **both layouts must be recognized**
            //   Dev layout: gui/bin/Release/net9.0-windows (since v1.1.0 builder/studio/mapedit are all libraries,
            //            and the only apphost is ntl-gui.exe)
            //   Release package layout: bin/ (ntl-gui.exe)
            // Once only the dev layout was recognized → installing from a release package ended with "no GUI found / no LÖVE runtime".
            bool exeCopied = false;
            foreach (var rel in new[] { "gui/bin/Release/net9.0-windows", "bin" })
            {
                var s = Path.Combine(srcRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(s))
                {
                    try { CopyDir(s, Path.Combine(ntlRoot, rel.Replace('/', Path.DirectorySeparatorChar)), true, copyErrors); copied++; exeCopied = true; }
                    catch (Exception ex) { copyErrors.Add(rel + ": " + ex.Message); }
                }
            }
            // The new release package layout (install/ + src/) has no bin/: install the installer itself into the <game>\Neutraled\bin directory
            //   otherwise "there are no tools in the game directory after install" and users must hunt for the exe themselves.
            if (!exeCopied)
            {
                var selfExe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe))
                {
                    var binDst = Path.Combine(ntlRoot, "bin");
                    try
                    {
                        Directory.CreateDirectory(binDst);
                        File.Copy(selfExe, Path.Combine(binDst, Path.GetFileName(selfExe)), true);
                        // Native libraries not embedded in the single-file publish (Magick) must be carried along
                        var selfDir2 = Path.GetDirectoryName(selfExe)!;
                        foreach (var side in new[] { "Magick.Native-Q8-x64.dll", "Magick.Native-Q8-x86.dll", "Magick.Native-Q8-arm64.dll" })
                        {
                            var sp = Path.Combine(selfDir2, side);
                            if (File.Exists(sp)) File.Copy(sp, Path.Combine(binDst, side), true);
                        }
                        Console.WriteLine(L("  安装器已装到 {0}", binDst));
                        copied++;
                    }
                    catch (Exception ex) { Console.WriteLine(L("  [警告] 复制 {0} 出错: {1}", "bin", ex.Message)); }
                }
            }
            Console.WriteLine(L("  已复制 {0} 个目录", copied));
            if (skippedFiles > 0)
                Console.WriteLine(L("  [提示] 保留了 {0} 个已存在的用户文件（mods/live/plugins/themes/lang 里的同名文件不会被安装包覆盖）", skippedFiles));
        }

        // 3) Write the install marker
        var marker = Path.Combine(ntlRoot, "installed.json");
        File.WriteAllText(marker, new JsonObject
        {
            ["installedAt"] = DateTime.Now.ToString("s"),
            ["gameRoot"] = gameRoot,
            ["version"] = Paths.ApiVersion(),
            ["source"] = srcRoot
        }.ToJsonString(new JsonSerializerOptions(Paths.Json) { WriteIndented = true }));

        // Save baseline snapshot (taken at first install, so the "no mod installed" state can always be restored)
        SaveGuard.SnapshotBaseline(gameRoot);

        // 4) Desktop / Start menu shortcuts (users open the GUI manager from the desktop)
        var guiExe = FindGui(ntlRoot);
        // ★ Refresh the launcher watcher: VBS files left by old machines/release packages hard-code the exe path of **another machine**,
        //   so FileExists fails at logon and it exits immediately ⇒ external chapters never get their watcher. Rewrite it here with the **installed** GUI.
        if (Program.NoShell)
        {
            // Task 50: --no-shell keeps the install free of side effects outside the game directory. Sandboxes, CI and the
            // installer's own regression tests must be able to run --install without rewriting the user's desktop,
            // Start menu or logon script.
            Console.WriteLine(L("  [no-shell] 跳过桌面/开始菜单快捷方式与守候启动器刷新"));
        }
        else
        {
            if (guiExe != null)
            {
                try
                {
                    if (WatchAutostart.RefreshScripts(gameRoot, guiExe))
                        Console.WriteLine(L("  守候启动器已指向: {0}", guiExe));
                }
                catch (Exception ex) { Console.WriteLine(L("  [警告] 刷新守候启动器失败: {0}", ex.Message)); }
            }
            if (guiExe != null)
            {
                CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    "Neutraled Mod Manager.lnk"), guiExe, gameRoot);
                CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    "Neutraled Mod Manager.lnk"), guiExe, gameRoot);
            }
            else
            {
                Console.WriteLine(L("  [警告] 找不到 ntl-gui.exe，跳过快捷方式（GUI 需要先构建 gui 项目）"));
            }
        }

        // External chapters (Kristal etc.) need a "watcher process" running: the game has no built-in function to start processes, so only it can consume
        // launch-request.json. Install does **not** modify startup entries / scheduled tasks on the user's behalf, it only prints two copy-paste commands.
        try
        {
            bool hasExternal = false;
            foreach (var e in Chapters.LoadExternalList(gameRoot))
                if (e.TryGetValue("exe", out var v) && v is string s && s.Length > 0) { hasExternal = true; break; }
            if (hasExternal)
            {
                Console.WriteLine(L("  提示：你装了外部章节（如 Kristal）—— 在游戏里选中它需要守候进程在跑。"));
                Console.WriteLine(L("        现在开一次：{0}", "ntl-gui.exe --ensure-watcher"));
                Console.WriteLine(L("        开机就有（免管理员）：{0}（管理器工具箱里也能一键开）", "ntl-gui.exe --watch-autostart on"));
            }
        }
        catch { }

        Console.WriteLine(L("  ✅ 安装完成"));
        if (guiExe != null && Program.NoShell)
            Console.WriteLine(L("  下一步：运行 {0} 打开管理器（--no-shell 没有创建快捷方式）", Path.GetRelativePath(gameRoot, guiExe)));
        else if (guiExe != null)
            Console.WriteLine(L("  下一步：双击桌面上的 {0} 选择章节与 mod，然后点「部署并启动」", ShortcutName()));
        else
            // The release package (install/ + src/) has no GUI: offer the equivalent command-line/web UI entry points instead of sending users after a desktop icon that does not exist
            Console.WriteLine(L("  下一步：本包不含图形界面 —— 运行 {0} 打开网页界面，或运行 {1} 直接部署并启动",
                "Neutraled\\bin\\ntl-gui.exe --web", "Neutraled\\bin\\ntl-gui.exe --deploy-all"));
        return 0;
    }

    private static string ShortcutName() => "Neutraled Mod Manager";

    /// <summary>Finds the GUI executable: since v1.1.0 it is the **only** apphost (builder/studio/editors are all libraries).</summary>
    private static string? FindGui(string ntlRoot)
    {
        foreach (var c in new[]
                 {
                     Path.Combine(ntlRoot, "bin", "ntl-gui.exe"),      // Layout of the installer self-install / standalone release package
                     Path.Combine(ntlRoot, "gui", "bin", "Release", "net9.0-windows", "ntl-gui.exe"),
                     Path.Combine(ntlRoot, "gui", "ntl-gui.exe"),
                     Path.Combine(ntlRoot, "ntl-gui.exe")
                 })
            if (File.Exists(c)) return c;
        return null;
    }

    /// <summary>Creates .lnk files via WScript.Shell (COM works on Windows with .NET 9, but going through PowerShell is simpler and stable enough).</summary>
    private static void CreateShortcut(string lnkPath, string target, string workDir)
    {
        try
        {
            var q = (string s) => "'" + s.Replace("'", "''") + "'";
            var script = "$s=(New-Object -ComObject WScript.Shell).CreateShortcut(" + q(lnkPath) + ");" +
                         "$s.TargetPath=" + q(target) + ";$s.WorkingDirectory=" + q(workDir) + ";" +
                         "$s.IconLocation=" + q(target + ",0") + ";$s.Description=" + q("Neutraled - DELTARUNE Mod Manager") + ";$s.Save()";
            var psi = new ProcessStartInfo("powershell",
                "-NoProfile -ExecutionPolicy Bypass -Command \"" + script + "\"")
            { UseShellExecute = false, CreateNoWindow = true };
            Process.Start(psi)?.WaitForExit(15000);
            if (File.Exists(lnkPath)) Console.WriteLine(L("  快捷方式: {0}", lnkPath));
            else Console.WriteLine(L("  [警告] 快捷方式未创建: {0}", lnkPath));
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 创建快捷方式失败: {0}", ex.Message)); }
    }

    private static void RemoveShortcuts()
    {
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                                    Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
        {
            var lnk = Path.Combine(dir, "Neutraled Mod Manager.lnk");
            if (!File.Exists(lnk)) continue;
            try
            {
                File.Delete(lnk);
                Console.WriteLine(L("  已移除快捷方式: {0}", lnk));
            }
            catch (Exception ex)
            {
                // This used to be catch { }: a failed delete gave no reason (with a OneDrive desktop/AV holding the file, the shortcut silently stayed)
                Console.WriteLine(L("  [警告] 移除快捷方式失败: {0}（{1}）", lnk, ex.Message));
            }
            if (File.Exists(lnk)) Console.WriteLine(L("  [警告] 快捷方式仍然存在（被占用或正在同步）: {0}", lnk));
        }
    }

    /// <summary>--uninstall [--game &lt;dir&gt;]: restores the original and removes Neutraled artifacts.</summary>
    public static int Uninstall(string? gameRoot)
    {
        Console.WriteLine(L("===== Neutraled 卸载/还原 ====="));
        if (string.IsNullOrEmpty(gameRoot))
        {
            var dirs = FindGameDirs();
            gameRoot = dirs.FirstOrDefault();
        }
        if (string.IsNullOrEmpty(gameRoot))
        {
            Console.WriteLine(L("[错误] 没找到游戏目录，请用 --game <目录> 指定"));
            return 1;
        }

        var ntlRoot = Paths.NeutraledRoot(gameRoot);
        var backupDir = Path.Combine(ntlRoot, "backup");
        if (!Directory.Exists(backupDir))
        {
            Console.WriteLine(L("[错误] 没有找到备份目录（Neutraled/backup），无法安全还原"));
            return 1;
        }

        // ★ Stale-backup guard: if the game itself has been updated (the live file is the new original, fingerprint ≠ our backup), restoring the old backup directly
        //   would **downgrade the game to the old version** (Steam then downloads it again, and saves may even be incompatible).
        //   In that case the user must pass --force explicitly; also suggest --adopt-current (old backups move into history/ and are kept, never deleted).
        try
        {
            var rep = GameUpdate.Check(gameRoot);
            if (rep.Verdict == "update")
            {
                Console.WriteLine(L("  [警告] 游戏本体已更新：Neutraled/backup 里的原版备份是**旧版本**"));
                Console.WriteLine(L("         直接还原 = 把游戏降级。推荐先跑 --adopt-current --yes 重新建立基线（旧备份移进 backup/history，不删）"));
                if (!Program.ForceDeploy)
                {
                    Console.WriteLine(L("         确认要还原旧版本请加 --force：--uninstall --force"));
                    return 3;
                }
                Console.WriteLine(L("         已指定 --force：按旧备份还原（会把游戏降级）"));
            }
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 陈旧备份检查失败（跳过该守卫）: {0}", ex.Message)); }

        int restored = 0;
        var histPrefix = GameUpdate.HistoryDirName + Path.DirectorySeparatorChar;
        var histPrefixAlt = GameUpdate.HistoryDirName + "/";
        foreach (var f in Directory.GetFiles(backupDir, "data.win", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(backupDir, f);
            // ★ history/ is the **archive of old backups** (stale backups moved there when adopting a new original), not "a backup you can paste back into the game root".
            //   Without skipping it, restore would target <gameRoot>\history\<buildid>\{game|neutraled}\data.win ⇒ a string of "restore failed" warnings
            //   (observed in sandbox S6), and semantically it treats dozens of stale copies as restore targets, so it must be excluded.
            if (rel.StartsWith(histPrefix, StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith(histPrefixAlt, StringComparison.OrdinalIgnoreCase)) continue;
            var dst = Path.Combine(gameRoot, rel);
            try
            {
                if (File.Exists(dst)) { File.SetAttributes(dst, FileAttributes.Normal); File.Delete(dst); }
                File.Copy(f, dst);
                restored++;
                Console.WriteLine(L("  已还原: {0}", rel));
            }
            catch (Exception ex) { Console.WriteLine(L("  [警告] 还原失败 {0}: {1}", rel, ex.Message)); }
        }

        // Remove deployed artifacts (keep backup and mods; players may want them)
        foreach (var rel in new[] { "chapters.json", "hook-registry.json", "api-registry.json", "ns-registry.json" })
        {
            var p = Path.Combine(ntlRoot, rel);
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
        foreach (var d in new[] { "cache", "kristal-maps" })
        {
            var p = Path.Combine(ntlRoot, d);
            try { if (Directory.Exists(p)) Directory.Delete(p, true); } catch { }
        }

        RemoveShortcuts();

        Console.WriteLine(L("  ✅ 已还原 {0} 个 data.win，Neutraled 产物已清理", restored));
        Console.WriteLine(L("  （Neutraled/ 目录本身与你的 mods/存档 都保留了，如需彻底删除请手动移除）"));
        return 0;
    }

    /// <summary>Recursive copy; with overwrite=false only fills gaps (for player data such as mods/ and live/). Failures are collected into errors instead of being silently swallowed. Returns how many existing files were left alone.</summary>
    private static int CopyDir(string src, string dst, bool overwrite, List<string> errors)
    {
        int skipped = 0;
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            var to = Path.Combine(dst, Path.GetFileName(f));
            if (!overwrite && File.Exists(to)) { skipped++; continue; }
            try { File.Copy(f, to, true); }
            catch (Exception ex) { errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
        }
        foreach (var d in Directory.GetDirectories(src))
            skipped += CopyDir(d, Path.Combine(dst, Path.GetFileName(d)), overwrite, errors);
        return skipped;
    }
}
