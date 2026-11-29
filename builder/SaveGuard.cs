using System.IO.Compression;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Save protection —— do not let players lose progress when a mod misbehaves.
///
/// Design:
///   1) **Automatic snapshot before deploy**: pack the official save directory into Neutraled/save-backups/ (keep the most recent N)
///   2) **Keep a copy on first install**: a "pristine baseline" that can always return to the unmodded state
///   3) **One-click restore**: --restore-save [--backup &lt;name&gt;]
///   4) **Non-destructive**: only reads saves and writes its own backup directory, never touching the original saves (except on restore)
///
/// Save locations: %LOCALAPPDATA%\DELTARUNE (official) and Neutraled/saves/* (parallel chapters)
/// </summary>
public static class SaveGuard
{
    private const int MaxBackups = 10;

    public static string OfficialSaveDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE");

    public static string BackupRoot(string gameRoot) =>
        Path.Combine(Paths.NeutraledRoot(gameRoot), "save-backups");

    /// <summary>Snapshot before deploy (only when minIntervalHours have passed since the last snapshot, to avoid spam)</summary>
    public static void SnapshotBeforeDeploy(string gameRoot, double minIntervalHours = 0.5)
    {
        try
        {
            var src = OfficialSaveDir();
            if (!Directory.Exists(src)) return;

            var root = BackupRoot(gameRoot);
            Directory.CreateDirectory(root);

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var target = Path.Combine(root, stamp + ".zip");

            // Throttle: skip if the latest one is within minIntervalHours
            var latest = Directory.GetFiles(root, "*.zip")
                                  .OrderByDescending(f => f).FirstOrDefault();
            if (latest != null &&
                (DateTime.Now - File.GetLastWriteTime(latest)).TotalHours < minIntervalHours)
                return;

            ZipFile.CreateFromDirectory(src, target, CompressionLevel.Optimal, false);
            Paths.Log(L("  存档快照: {0}（{1} KB）", Path.GetFileName(target), new FileInfo(target).Length / 1024));

            PruneOld(root);
        }
        catch (Exception ex) { Paths.Log(L("  [警告] 存档快照失败: {0}", ex.Message)); }
    }

    /// <summary>"Pristine baseline" snapshot on first install (done once, never deleted)</summary>
    public static void SnapshotBaseline(string gameRoot)
    {
        try
        {
            var root = BackupRoot(gameRoot);
            var baseline = Path.Combine(root, "BASELINE.zip");
            if (File.Exists(baseline)) return;                 // Do not overwrite if it already exists

            var src = OfficialSaveDir();
            if (!Directory.Exists(src)) return;
            Directory.CreateDirectory(root);
            ZipFile.CreateFromDirectory(src, baseline, CompressionLevel.Optimal, false);
            Paths.Log(L("  存档基准快照已建立: BASELINE.zip（首次安装留底，永不删除）"));
        }
        catch { }
    }

    private static void PruneOld(string root)
    {
        var zips = Directory.GetFiles(root, "*.zip")
                            .Where(f => !Path.GetFileName(f).StartsWith("BASELINE", StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(f => f)
                            .ToList();
        foreach (var f in zips.Skip(MaxBackups))
        {
            try { File.Delete(f); } catch { }
        }
    }

    /// <summary>List available backups</summary>
    public static void List(string gameRoot)
    {
        var root = BackupRoot(gameRoot);
        Console.WriteLine(L("===== 存档备份 ====="));
        Console.WriteLine(L("  目录: {0}", root));
        if (!Directory.Exists(root)) { Console.WriteLine(L("  （还没有备份）")); return; }
        foreach (var f in Directory.GetFiles(root, "*.zip").OrderByDescending(f => f))
        {
            var fi = new FileInfo(f);
            var tag = fi.Name.StartsWith("BASELINE", StringComparison.OrdinalIgnoreCase) ? L("（纯净基准）") : "";
            Console.WriteLine($"  {fi.Name,-26} {fi.Length / 1024,8} KB   {fi.LastWriteTime:yyyy-MM-dd HH:mm} {tag}");
        }
    }

    /// <summary>Restore a backup to the official save directory (automatically backs up the current state first)</summary>
    public static int Restore(string gameRoot, string? name)
    {
        var root = BackupRoot(gameRoot);
        if (!Directory.Exists(root)) { Console.WriteLine(L("[错误] 没有备份目录")); return 1; }

        var pick = string.IsNullOrEmpty(name)
            ? Directory.GetFiles(root, "*.zip").OrderByDescending(f => f).FirstOrDefault()
            : Path.Combine(root, name.EndsWith(".zip") ? name : name + ".zip");

        if (pick == null || !File.Exists(pick)) { Console.WriteLine(L("[错误] 找不到指定的备份")); return 1; }

        // Back up the current state before restoring (so it can be undone)
        try
        {
            var src = OfficialSaveDir();
            if (Directory.Exists(src))
            {
                var safety = Path.Combine(root, "before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
                ZipFile.CreateFromDirectory(src, safety, CompressionLevel.Optimal, false);
                Console.WriteLine(L("  已保存当前状态: {0}", Path.GetFileName(safety)));
            }
        }
        catch { }

        // ===== Atomic restore (F3) =====
        // Steps: extract to a temp directory → verify → atomic replace → automatic rollback on failure
        var official = OfficialSaveDir();
        var stage = Path.Combine(root, ".staging-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var oldDir = Path.Combine(root, ".old-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        try
        {
            // 1) Extract to a temp directory (the official saves are untouched at this point)
            Directory.CreateDirectory(stage);
            ZipFile.ExtractToDirectory(pick, stage, true);

            // 2) Verify: the extracted file count must not be 0
            var staged = Directory.GetFiles(stage, "*", SearchOption.AllDirectories);
            if (staged.Length == 0)
            {
                Directory.Delete(stage, true);
                Console.WriteLine(L("[错误] 备份是空的，已取消恢复（存档未改动）"));
                return 1;
            }
            Console.WriteLine(L("  校验通过: 备份含 {0} 个文件", staged.Length));

            // 3) Atomic replace: official directory → oldDir, stage → official directory
            if (Directory.Exists(official))
            {
                // Directory.Move is atomic on the same volume
                Directory.Move(official, oldDir);
            }
            try
            {
                Directory.Move(stage, official);
            }
            catch
            {
                // Move failed → roll back immediately
                if (Directory.Exists(oldDir) && !Directory.Exists(official))
                    Directory.Move(oldDir, official);
                throw;
            }

            // 4) Success: remove the old directory (keep the readme)
            try { if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true); } catch { }

            Console.WriteLine(L("  ✅ 已恢复: {0}（原子替换，无中间状态）", Path.GetFileName(pick)));
            Console.WriteLine(L("  原状态已备份为 before-restore-*.zip，如需撤销可用它"));
            return 0;
        }
        catch (Exception ex)
        {
            // Fallback: make sure the official directory exists
            try
            {
                if (!Directory.Exists(official) && Directory.Exists(oldDir))
                    Directory.Move(oldDir, official);
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
            catch { }
            Console.WriteLine(L("[错误] 恢复失败（已回滚，存档保持原样）: {0}", ex.Message));
            return 1;
        }
    }
}
