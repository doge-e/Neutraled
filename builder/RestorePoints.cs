using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>A data file inside a restore point (the data.win of one chapter).
/// Path is relative to the **restore point directory** (of the form data/root/data.win, always /-separated):
/// Apply / Export run it through PathGuard.Under before building absolute paths, and never trust the strings stored in the manifest.</summary>
public sealed class PointFile
{
    /// <summary>Chapter name: root or chapterN.</summary>
    [JsonPropertyName("chapter")] public string Chapter { get; set; } = "";

    /// <summary>Path relative to the restore point directory (/ separated).</summary>
    [JsonPropertyName("path")] public string Path { get; set; } = "";

    /// <summary>SHA256 of the content at creation time (uppercase hex); an empty string means it was not computed.</summary>
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";

    [JsonPropertyName("bytes")] public long Bytes { get; set; }

    /// <summary>true = stored as a hard link (zero-byte cost), false = fell back to a real copy.</summary>
    [JsonPropertyName("linked")] public bool Linked { get; set; }
}

/// <summary>A whole-game restore point (Neutraled/restore/point-id/manifest.json).
/// Everything here uses properties: Paths.Json does not enable IncludeFields, so public **fields** would serialize as an empty object (the Cache.Entry style cannot be used here).</summary>
public sealed class Point
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("created")] public string Created { get; set; } = "";

    /// <summary>live = the enabled set is taken from the current actual state; profile = it is taken from a profile.</summary>
    [JsonPropertyName("from")] public string From { get; set; } = "live";

    [JsonPropertyName("profileId")] public string ProfileId { get; set; } = "";
    [JsonPropertyName("chapters")] public List<string> Chapters { get; set; } = new();
    [JsonPropertyName("mods")] public List<string> Mods { get; set; } = new();
    [JsonPropertyName("bytes")] public long Bytes { get; set; }

    /// <summary>Whether the point holds data copies that can be rolled back (WebUi uses it to decide whether the restore button is clickable, see SPEC 3.7).</summary>
    [JsonPropertyName("hasData")] public bool HasData { get; set; }

    [JsonPropertyName("gameVersion")] public string GameVersion { get; set; } = "";

    /// <summary>Manifest schema version (used to stay compatible with old restore points when fields change later).</summary>
    [JsonPropertyName("schema")] public int Schema { get; set; } = 1;

    [JsonPropertyName("files")] public List<PointFile> Files { get; set; } = new();

    /// <summary>Snapshot of config.json at creation time (saved verbatim as a whole, written back as a whole on rollback).</summary>
    [JsonPropertyName("config")] public JsonObject? Config { get; set; }
}

/// <summary>A whole-game restore point: stores "each chapter's data.win + config.json + the list of enabled mods" as a snapshot that can be rolled back to.
///
/// Lessons from testing (the basis for these choices; do not replace them with what looks obvious):
/// · Injector.Save is "write a temp file, then File.Move to rename", which swaps the inode — deployment itself does not touch old copies.
/// · But the repo has a batch of File.Copy(..., true) calls written as **in-place truncation** (Cache.cs:365, Program.cs:1480, etc.),
///   and they rewrite the data the inode points at. Early versions therefore stored copies as **hard links** (to save disk), which failed in testing:
///   after a restore point was created, corrupting chapter1_windows\data.win in place changed the copy inside the point as well (same inode),
///   so --restore-apply could only "restore" the corrupted content — the restore point rescued nothing (see the CopyData comment).
///   So now: **a real copy at creation time** (its own inode), and rollback also makes a real copy via "temp file + atomic rename in the same directory".
/// · The manifest stores a SHA256 for every file, verified before Apply, with a loud warning on mismatch
///   (a "restore succeeded" nobody can explain is worse than an error) — this covers restore points created by old versions that are still hard links.
/// </summary>
public static class RestorePoints
{
    private const int SchemaVersion = 1;

    /// <summary>All data files live under this subdirectory (files[].path in the manifest starts with it).</summary>
    private const string DataDir = "data";

    /// <summary>Chapter order: the game root's data.win is recorded as root, the rest are probed as chapter1..chapter5 (missing ones are skipped).</summary>
    private static readonly string[] ChapterNames = { "root", "chapter1", "chapter2", "chapter3", "chapter4", "chapter5" };

    /// <summary>Used to write manifest.json: indented + non-ASCII as-is (copies the Paths.Json encoder so the two stay consistent).</summary>
    private static readonly JsonSerializerOptions JsonWrite = new(Paths.Json) { WriteIndented = true };

    private const string IdStamp = "yyyyMMdd-HHmmss";
    private const string HumanStamp = "yyyy-MM-dd HH:mm:ss";

    /// <summary>Restore point root directory (Neutraled/restore).</summary>
    public static string Root(string gameRoot) => Paths.RestoreRoot(gameRoot);

    /// <summary>Directory of one restore point; the caller runs id through PathGuard.IsSafeName first.</summary>
    private static string DirOf(string gameRoot, string id) => Path.Combine(Root(gameRoot), id);

    private static string Now() => DateTime.Now.ToString(HumanStamp, CultureInfo.InvariantCulture);

    /// <summary>New id: rp-yyyyMMdd-HHmmss; repeated creation within the same second appends -2/-3… (never overwrites an existing restore point).</summary>
    private static string NewId(string restoreDir)
    {
        var stamp = DateTime.Now.ToString(IdStamp, CultureInfo.InvariantCulture);
        var id = "rp-" + stamp;
        for (var i = 2; Directory.Exists(Path.Combine(restoreDir, id)); i++) id = "rp-" + stamp + "-" + i;
        return id;
    }

    /// <summary>List restore points (newest first). Directories whose name is not a restore point id are skipped (restore/ may also hold temp directories used for imports).</summary>
    public static List<Point> List(string gameRoot)
    {
        var list = new List<Point>();
        var root = Root(gameRoot);
        try
        {
            if (!Directory.Exists(root)) return list;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(id) || id[0] == '.') continue;
                if (!PathGuard.IsSafeName(id)) continue;
                var p = ReadManifest(dir, id);
                if (p != null) list.Add(p);
            }
        }
        catch (Exception ex) { Paths.Log(L("[恢复点] 读取失败：{0}", ex.Message)); }
        list.Sort((a, b) => string.CompareOrdinal(b.Created, a.Created));
        return list;
    }

    /// <summary>Create a restore point: manifest.json + each chapter's data.win (hard link preferred) + config.json snapshot + the currently enabled mod list.
    /// With withBackup=false only the manifest is written (the config can be replayed, but there is no data to roll back).</summary>
    public static Point Create(string gameRoot, string? name = null, string from = "live", string? profileId = null, bool withBackup = true)
    {
        var restoreDir = Root(gameRoot);
        Directory.CreateDirectory(restoreDir);
        var id = NewId(restoreDir);
        var dir = System.IO.Path.Combine(restoreDir, id);
        var pid = profileId ?? "";
        if (pid.Length > 0 && !PathGuard.IsSafeName(pid))
        {
            Paths.Log(L("[恢复点] 拒绝：非法配置档 id {0}", pid));
            pid = "";
        }
        var p = new Point
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? id : name!.Trim(),
            Created = Now(),
            From = string.Equals(from, "profile", StringComparison.OrdinalIgnoreCase) ? "profile" : "live",
            ProfileId = pid,
            GameVersion = GameVersionOf(gameRoot),
            Schema = SchemaVersion,
            Chapters = DetectChapters(gameRoot),
        };
        p.Mods = EnabledModIds(gameRoot, p.From, pid);
        Directory.CreateDirectory(dir);
        if (withBackup)
        {
            CopyData(gameRoot, dir, p);
            p.HasData = p.Files.Count > 0;
            if (p.HasData) Paths.Log(L("[恢复点] 已建立数据副本：{0} 个章节，{1} 字节", p.Chapters.Count, p.Bytes));
            else Paths.Log(L("[恢复点] [警告] 没找到任何 data.win，只写了清单"));
        }
        else
        {
            Paths.Log(L("[恢复点] 只写了清单（没有备份数据），回切时无法还原 data.win"));
        }
        SnapshotConfig(gameRoot, p);
        WriteManifest(dir, p);
        return p;
    }

    /// <summary>Roll back: verify the game is not running → overwrite each chapter's data.win + write config.json back + restore mod enable states.
    /// Returns the **number of files changed**; special return codes: 1 = invalid arguments, 2 = restore point missing or has no data copies, 3 = the game is running.</summary>
    public static int Apply(string gameRoot, string pointId, bool force = false)
    {
        if (!PathGuard.IsSafeName(pointId))
        {
            Paths.Log(L("[恢复点] 拒绝：非法恢复点 id {0}", pointId ?? ""));
            return 1;
        }
        if (GameRunning())
        {
            Paths.Log(L("[恢复点] 拒绝：游戏正在运行（DELTARUNE），请先关闭游戏再恢复"));
            return 3;
        }
        var root = Root(gameRoot);
        var dir = DirOf(gameRoot, pointId);
        if (!Directory.Exists(dir) || !PathGuard.Under(root, dir))
        {
            Paths.Log(L("[恢复点] 找不到恢复点 {0}", pointId));
            return 2;
        }
        var p = ReadManifest(dir, pointId);
        if (p == null) return 2;
        RefreshData(dir, p, warn: true);
        if (p.Files.Count == 0)
        {
            Paths.Log(L("[恢复点] {0} 没有数据副本（建立时用了 --no-backup），无法恢复", pointId));
            return 2;
        }

        // Unless force: first store "now" as an auto-<timestamp> restore point, so there is still a way back after rolling back.
        if (!force)
        {
            var auto = Create(gameRoot, "auto-" + DateTime.Now.ToString(IdStamp, CultureInfo.InvariantCulture));
            Paths.Log(L("[恢复点] 恢复前已自动备份当前状态 → {0}", auto.Id));
        }

        var changed = 0;
        foreach (var f in p.Files)
        {
            var src = System.IO.Path.Combine(dir, Local(f.Path));
            if (!PathGuard.Under(dir, src))
            {
                Paths.Log(L("[恢复点] 拒绝：路径越界 {0}", f.Path));
                continue;
            }
            var dst = DataWinOf(gameRoot, f.Chapter);
            if (dst.Length == 0)
            {
                Paths.Log(L("[恢复点] [警告] 未知章节 {0}", f.Chapter));
                continue;
            }
            VerifyCopy(src, f);
            try
            {
                // Overwrite the target with "temp file + atomic rename in the same directory":
                // · Never a hard link — on rollback a hard link would tie the game file and the restore point together again, and the next in-place write
                //   to data.win would pollute the restore point again (this is how early versions failed, see the CopyData comment).
                // · Write the temp file first and rename afterwards, so a mid-way failure of "delete then recreate" cannot lose the game file.
                var tmp = dst + ".ntl-apply";
                if (File.Exists(tmp)) TryDelete(tmp);
                File.Copy(src, tmp, overwrite: true);
                if (File.Exists(dst))
                {
                    var attr = File.GetAttributes(dst);
                    if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(dst, attr & ~FileAttributes.ReadOnly);
                }
                File.Move(tmp, dst, overwrite: true);
                Paths.Log(L("[恢复点]   {0} → {1}", f.Chapter, L("复制")));
                changed++;
            }
            catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 恢复 {0} 失败：{1}", f.Chapter, ex.Message)); }
        }
        changed += RestoreConfig(gameRoot, p);
        changed += RestoreMods(gameRoot, p);
        Paths.Log(L("[恢复点] 已应用 {0}（改动 {1} 个文件）", pointId, changed));
        return changed;
    }

    /// <summary>Export one restore point as a single .ntlrestore (zip, via SharpCompress) containing manifest.json and data/.
    /// Returns an empty string on failure.</summary>
    public static string Export(string gameRoot, string pointId, string zipPath)
    {
        if (!PathGuard.IsSafeName(pointId))
        {
            Paths.Log(L("[恢复点] 拒绝：非法恢复点 id {0}", pointId ?? ""));
            return "";
        }
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            Paths.Log(L("[恢复点] 拒绝：路径越界 {0}", zipPath ?? ""));
            return "";
        }
        var dir = DirOf(gameRoot, pointId);
        if (!Directory.Exists(dir) || !PathGuard.Under(Root(gameRoot), dir))
        {
            Paths.Log(L("[恢复点] 找不到恢复点 {0}", pointId));
            return "";
        }
        var p = ReadManifest(dir, pointId);
        if (p == null) return "";
        // A restore point copied or extracted by hand may lack manifest.json: the export package must carry its own manifest (the import side only trusts that), so write one if it is missing.
        var manifest = System.IO.Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifest)) WriteManifest(dir, p);
        if (!File.Exists(manifest))
        {
            Paths.Log(L("[恢复点] 找不到恢复点 {0}", pointId));
            return "";
        }

        // Hard-link copies share an inode with the game's data.win: freeze them into independent copies before packing, otherwise the archive may capture content "being rewritten".
        Paths.Log(L("[恢复点] 冻结副本（硬链接可能被就地改写）→ 打包含 manifest.json"));
        var frozen = new List<string>();
        try
        {
            foreach (var f in p.Files)
            {
                var src = System.IO.Path.Combine(dir, Local(f.Path));
                if (f.Path.Length == 0 || !PathGuard.Under(dir, src) || !File.Exists(src)) continue;
                var frz = src + ".ntl-export";
                File.Copy(src, frz, true);
                frozen.Add(frz);
            }
            var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(zipPath));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            using (var w = WriterFactory.OpenWriter(zipPath, ArchiveType.Zip, new ZipWriterOptions(CompressionType.Deflate)))
            {
                w.Write("manifest.json", new FileInfo(manifest));
                foreach (var frz in frozen)
                {
                    // Entry name = path relative to the restore point directory (/ separated); import restores it by the same rule.
                    var rel = RelPath(dir, frz[..^".ntl-export".Length]);
                    w.Write(rel, new FileInfo(frz));
                }
            }
            if (frozen.Count == 0) Paths.Log(L("[恢复点] 没有可打包的数据（先用 --restore-create 建立含数据的恢复点）"));
            else Paths.Log(L("[恢复点] 打包 {0} 个文件 → {1}", frozen.Count + 1, zipPath));
            return zipPath;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[恢复点] 导出失败：{0}", ex.Message));
            return "";
        }
        finally
        {
            foreach (var frz in frozen) TryDelete(frz);
        }
    }

    /// <summary>Import a .ntlrestore: extract to a temp directory first to validate the manifest, then move the whole thing into restore/. Returns an empty Point on failure
    /// (it must not return null: CliFeatures and WebUi read p.Id directly).</summary>
    public static Point Import(string gameRoot, string zipPath, bool overwrite = false)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            Paths.Log(L("[恢复点] 找不到恢复包 {0}", zipPath ?? ""));
            return new Point();
        }
        var restoreDir = Root(gameRoot);
        var tmp = System.IO.Path.Combine(restoreDir, ".import-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        try
        {
            Directory.CreateDirectory(restoreDir);
            if (Directory.Exists(tmp) && PathGuard.Under(restoreDir, tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            var n = Extract(zipPath, tmp);
            var mf = System.IO.Path.Combine(tmp, "manifest.json");
            if (!File.Exists(mf))
            {
                Paths.Log(L("[恢复点] 拒绝：恢复包里没有 manifest.json"));
                return new Point();
            }
            Point? p;
            try { p = JsonSerializer.Deserialize<Point>(File.ReadAllText(mf), Paths.Json); }
            catch (Exception ex)
            {
                Paths.Log(L("[恢复点] [警告] manifest.json 无法解析：{0}", ex.Message));
                p = null;
            }
            if (p == null || string.IsNullOrEmpty(p.Id))
            {
                Paths.Log(L("[恢复点] 拒绝：manifest.json 里没有恢复点 id"));
                return new Point();
            }
            if (!PathGuard.IsSafeName(p.Id))
            {
                Paths.Log(L("[恢复点] 拒绝：非法恢复点 id {0}", p.Id));
                return new Point();
            }
            var dest = System.IO.Path.Combine(restoreDir, p.Id);
            if (!PathGuard.Under(restoreDir, dest))
            {
                Paths.Log(L("[恢复点] 拒绝：路径越界 {0}", p.Id));
                return new Point();
            }
            if (Directory.Exists(dest) && !overwrite)
            {
                Paths.Log(L("[恢复点] 已存在同名恢复点 {0}，用 --force 覆盖", p.Id));
                return ReadManifest(dest, p.Id) ?? new Point();
            }

            // Overwriting must still be reversible: first move the old point to .old-* (starting with a dot, so List does not treat it as a restore point).
            string? old = null;
            if (Directory.Exists(dest))
            {
                old = System.IO.Path.Combine(restoreDir, "." + p.Id + ".old-" + DateTime.Now.ToString(IdStamp, CultureInfo.InvariantCulture));
                Directory.Move(dest, old);
                Paths.Log(L("[恢复点] 已覆盖恢复点 {0}", p.Id));
            }
            try { Directory.Move(tmp, dest); }
            catch
            {
                if (old != null && !Directory.Exists(dest)) { try { Directory.Move(old, dest); } catch { } }
                throw;
            }
            if (old != null) TryDeleteDir(old);

            // Refresh hasData/files/chapters from the actual disk content before writing: the manifest inside the archive may not match reality.
            RefreshData(dest, p, warn: false);
            WriteManifest(dest, p);
            Paths.Log(L("[恢复点] 解包 {0} 个文件 → {1}", n, dest));
            return p;
        }
        catch (InvalidDataException ex)
        {
            Paths.Log(L("[恢复点] 拒绝：压缩包条目路径越界 {0}", ex.Message));
            return new Point();
        }
        catch (Exception ex)
        {
            Paths.Log(L("[恢复点] 导入失败：{0}", ex.Message));
            return new Point();
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    /// <summary>Delete a restore point (only this one directory under restore/; an invalid id or one outside restore/ is rejected).
    /// force: when deletion fails, clear the read-only attribute and retry (deletion works without force too; force is just more aggressive).</summary>
    public static bool Delete(string gameRoot, string pointId, bool force = false)
    {
        if (!PathGuard.IsSafeName(pointId))
        {
            Paths.Log(L("[恢复点] 拒绝：非法恢复点 id {0}", pointId ?? ""));
            return false;
        }
        var root = Root(gameRoot);
        var dir = DirOf(gameRoot, pointId);
        if (!Directory.Exists(dir) || !PathGuard.Under(root, dir))
        {
            Paths.Log(L("[恢复点] 找不到恢复点 {0}", pointId));
            return false;
        }
        try { Directory.Delete(dir, true); }
        catch (Exception ex)
        {
            if (!force)
            {
                Paths.Log(L("[恢复点] 删除失败：{0}", ex.Message));
                return false;
            }
            ClearReadOnly(dir);
            try { Directory.Delete(dir, true); }
            catch (Exception ex2) { Paths.Log(L("[恢复点] 删除失败：{0}", ex2.Message)); return false; }
        }
        Paths.Log(L("[恢复点] 已删除 {0}", pointId));
        return true;
    }

    /// <summary>--restore-list: human-readable + grep-able (one point per line, fixed field names).</summary>
    public static void PrintList(string gameRoot)
    {
        var pts = List(gameRoot);
        Paths.Log(L("[恢复点] 目录：{0}", Root(gameRoot)));
        if (pts.Count == 0)
        {
            Paths.Log(L("[恢复点] 没有恢复点"));
            return;
        }
        foreach (var p in pts)
            Paths.Log(L("[恢复点] {0}  name={1}  created={2}  from={3}  hasData={4}  chapters={5}  mods={6}  bytes={7}",
                p.Id, p.Name, p.Created, p.From, p.HasData ? "true" : "false",
                string.Join(",", p.Chapters), p.Mods.Count, p.Bytes));
    }

    // ---------------- Internal implementation ----------------

    /// <summary>Store each chapter's data.win into the restore point: a **real copy** (its own inode), never a hard link.
    ///
    /// Why not take the "hard link at zero-byte cost" route (reproduced in testing; do not switch back):
    /// · A hard-link copy shares the same data as the game's data.win, and the repo has a batch of File.Copy(..., true) written as in-place truncation
    ///   (Cache.cs:365, Program.cs:1480, etc.), so any external in-place write changes the copy as well.
    /// · Reproduced (fake game root rp-20260926-122834): after the restore point was created, corrupting chapter1_windows\data.win in place
    ///   (4096B/2D69F59F… → 4096B/D349A508…) turned the copy inside the restore point into D349A508… as well (same inode;
    ///   fsutil hardlink list reports all three paths sharing it), so the SHA256 recorded in the manifest became stale at once;
    ///   a subsequent --restore-apply only printed an "SHA256 verification failed" warning yet still exited as "success" (exit 0),
    ///   and the game files remained the corrupted content.
    /// The cost is disk: this game's 6 data.win files total about 530 MB, so each restore point occupies that much more — accepted.
    /// </summary>
    private static void CopyData(string gameRoot, string dir, Point p)
    {
        foreach (var chapter in ChapterNames)
        {
            var src = Paths.ChapterDataWin(gameRoot, chapter);
            if (!File.Exists(src)) continue;
            var dst = System.IO.Path.Combine(dir, DataDir, chapter, "data.win");
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst)!);
                if (File.Exists(dst))
                {
                    var attr = File.GetAttributes(dst);
                    if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(dst, attr & ~FileAttributes.ReadOnly);
                    File.Delete(dst);
                }
                File.Copy(src, dst, overwrite: true);
                var len = new FileInfo(src).Length;
                p.Files.Add(new PointFile
                {
                    Chapter = chapter,
                    Path = DataDir + "/" + chapter + "/data.win",
                    Sha256 = Sha256Of(dst),
                    Bytes = len,
                    // The field is kept (the manifest schema is unchanged and old restore points still load), but after real copies it is always false.
                    Linked = false,
                });
                p.Bytes += len;
                Paths.Log(L("[恢复点]   {0} → {1}", chapter, L("复制")));
            }
            catch (Exception ex)
            {
                // A half-written file must not stay in the restore point pretending to be a copy (RefreshData only trusts the manifest, but it would pollute exports and manual inspection).
                try
                {
                    if (File.Exists(dst))
                    {
                        var a2 = File.GetAttributes(dst);
                        if ((a2 & FileAttributes.ReadOnly) != 0) File.SetAttributes(dst, a2 & ~FileAttributes.ReadOnly);
                        File.Delete(dst);
                    }
                }
                catch { }
                Paths.Log(L("[恢复点] [警告] 备份 {0} 失败：{1}", chapter, ex.Message));
            }
        }
    }

    /// <summary>Store a config.json snapshot (a failed or empty read only logs a hint; it does not block creating the restore point).</summary>
    private static void SnapshotConfig(string gameRoot, Point p)
    {
        try
        {
            var cfg = ConfigFile.Load(gameRoot);
            if (cfg.Count > 0) p.Config = cfg;
            else Paths.Log(L("[恢复点] 没有 config.json 可存（跳过）"));
        }
        catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 读取 config.json 失败：{0}", ex.Message)); }
    }

    /// <summary>List of currently enabled mod ids; with --from profile the enable table recorded in that profile is authoritative (so a rollback restores that whole combination).</summary>
    private static List<string> EnabledModIds(string gameRoot, string from, string profileId)
    {
        var ids = new List<string>();
        if (from == "profile" && profileId.Length > 0)
        {
            try
            {
                var pr = Profiles.Load(gameRoot, profileId);
                if (pr != null) return new List<string>(pr.Enabled);
                Paths.Log(L("[恢复点] [警告] 找不到配置档 {0}，改用当前实际启用态", profileId));
            }
            catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 读取配置档失败：{0}", ex.Message)); }
        }
        try
        {
            foreach (var m in Mods.ScanMods(Paths.ModsRoot(gameRoot), "", includeDisabled: true, allChapters: true))
                if (m.Enabled && !ids.Contains(m.Id)) ids.Add(m.Id);
        }
        catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 扫描 mod 失败：{0}", ex.Message)); }
        return ids;
    }

    /// <summary>Detect the chapters that exist (the game root's data.win is recorded as root).</summary>
    private static List<string> DetectChapters(string gameRoot)
    {
        var list = new List<string>();
        foreach (var chapter in ChapterNames)
        {
            try { if (File.Exists(Paths.ChapterDataWin(gameRoot, chapter))) list.Add(chapter); }
            catch { }
        }
        return list;
    }

    /// <summary>Chapter name (inside the whitelist) → absolute path of that chapter's data.win; unknown chapters return an empty string.</summary>
    private static string DataWinOf(string gameRoot, string chapter)
    {
        if (string.IsNullOrEmpty(chapter)) return "";
        if (Array.FindIndex(ChapterNames, c => string.Equals(c, chapter, StringComparison.OrdinalIgnoreCase)) < 0) return "";
        return Paths.ChapterDataWin(gameRoot, chapter);
    }

    /// <summary>Check whether the copy content still matches what it was at creation time; a mismatch only warns (the restore still proceeds, but the user must know).
    /// Why check at all: copies are real copies now, but (1) restore points created by old versions may still be hard links, and (2) a copy file itself may
    /// have been rewritten in place by an external tool; with this check the user at least sees something is off before a "restore succeeded".</summary>
    private static void VerifyCopy(string src, PointFile f)
    {
        if (f.Sha256.Length == 0) return;
        var now = Sha256Of(src);
        if (now.Length == 0 || string.Equals(now, f.Sha256, StringComparison.OrdinalIgnoreCase)) return;
        Paths.Log(L("[恢复点] [警告] 副本与建立时不一致（SHA256 校验失败）：{0}", f.Path));
    }

    /// <summary>Refresh files/chapters/bytes/hasData from the actual disk content (used for imports, hand-copied points, and files deleted externally).</summary>
    private static void RefreshData(string dir, Point p, bool warn)
    {
        var present = new List<PointFile>();
        long bytes = 0;
        foreach (var f in p.Files)
        {
            if (f.Path.Length == 0) continue;
            var abs = System.IO.Path.Combine(dir, Local(f.Path));
            if (!PathGuard.Under(dir, abs) || !File.Exists(abs))
            {
                if (warn) Paths.Log(L("[恢复点] [警告] 缺少数据文件 {0}", f.Path));
                continue;
            }
            present.Add(f);
            bytes += new FileInfo(abs).Length;
        }
        p.Files = present;
        p.Bytes = bytes;
        p.HasData = present.Count > 0;
        p.Chapters = present.Select(f => f.Chapter).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Write the config.json snapshot back: returns 1 if it changed, 0 if nothing was written.</summary>
    private static int RestoreConfig(string gameRoot, Point p)
    {
        if (p.Config == null || p.Config.Count == 0)
        {
            Paths.Log(L("[恢复点] {0} 没有配置快照，跳过 config.json", p.Id));
            return 0;
        }
        try
        {
            // Skip the write when the current state equals the snapshot: repeated Apply must not change the file count or bump mtime (idempotent)
            if (SameConfig(ConfigFile.Load(gameRoot), p.Config)) return 0;
            ConfigFile.Save(gameRoot, p.Config);
            Paths.Log(L("[恢复点] 已写回 config.json 快照"));
            return 1;
        }
        catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 写 config.json 失败：{0}", ex.Message)); return 0; }
    }

    /// <summary>Whether the current config.json is equivalent to the snapshot (same key set, and the same JSON value for every key).
    /// If equivalent, do not write — otherwise repeated Apply would bump config.json's mtime and falsely report one changed file.</summary>
    private static bool SameConfig(JsonObject cur, JsonObject want)
    {
        if (cur.Count != want.Count) return false;
        foreach (var kv in want)
        {
            if (!cur.ContainsKey(kv.Key)) return false;
            if ((cur[kv.Key]?.ToJsonString() ?? "") != (kv.Value?.ToJsonString() ?? "")) return false;
        }
        return true;
    }

    /// <summary>Restore the mod enable states: the enabled set recorded in the restore point wins; missing mods only warn (they are neither cleared nor created).
    /// The return value is the number of mod.json files changed.</summary>
    private static int RestoreMods(string gameRoot, Point p)
    {
        var wanted = new HashSet<string>(p.Mods, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        List<ModEntry> mods;
        try { mods = Mods.ScanMods(Paths.ModsRoot(gameRoot), "", includeDisabled: true, allChapters: true); }
        catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 扫描 mod 失败：{0}", ex.Message)); return 0; }
        foreach (var m in mods)
        {
            seen.Add(m.Id);
            var on = wanted.Contains(m.Id);
            if (m.Enabled == on) continue;
            if (SetModEnabled(gameRoot, m, on)) n++;
        }
        foreach (var id in p.Mods)
            if (!seen.Contains(id)) Paths.Log(L("[恢复点] 忽略：找不到 mod {0}", id));
        return n;
    }

    /// <summary>Set enabled in one mod.json under mods (the single source of truth for enable state, see gui/MainForm.cs:322).
    /// Only files under ModsRoot are touched, and every write is guarded by a prefix check.</summary>
    private static bool SetModEnabled(string gameRoot, ModEntry m, bool on)
    {
        if (string.IsNullOrWhiteSpace(m.Dir)) return false;
        var mj = System.IO.Path.Combine(m.Dir, "mod.json");
        if (!File.Exists(mj))
        {
            Paths.Log(L("[恢复点] 忽略：找不到 mod.json（{0}）", mj));
            return false;
        }
        if (!PathGuard.Under(Paths.ModsRoot(gameRoot), mj))
        {
            Paths.Log(L("[恢复点] 拒绝：路径越界 {0}", mj));
            return false;
        }
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(mj), null,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject();
            if (obj == null)
            {
                Paths.Log(L("[恢复点] 忽略：mod.json 不是对象（{0}）", mj));
                return false;
            }
            obj["enabled"] = on;
            Paths.SafeWrite(mj, obj.ToJsonString(JsonWrite));
            m.Enabled = on;
            Paths.Log(on ? L("[恢复点] {0}: 启用", m.Id) : L("[恢复点] {0}: 禁用", m.Id));
            return true;
        }
        catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 写 mod.json 失败 {0}：{1}", mj, ex.Message)); return false; }
    }

    /// <summary>Write manifest.json (a write failure only warns: without a manifest the directory can still be listed through List's fallback path).</summary>
    private static void WriteManifest(string dir, Point p)
    {
        try
        {
            Directory.CreateDirectory(dir);
            Paths.SafeWrite(System.IO.Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(p, JsonWrite));
        }
        catch (Exception ex) { Paths.Log(L("[恢复点] [警告] 写 manifest.json 失败：{0}", ex.Message)); }
    }

    /// <summary>Read manifest.json; when it is corrupt or missing, degrade to a point "built from the directory content" (data.win files found in the directory still count as data),
    /// so hand-copied or extracted backups do not disappear from the list.</summary>
    private static Point? ReadManifest(string dir, string id)
    {
        var mf = System.IO.Path.Combine(dir, "manifest.json");
        if (File.Exists(mf))
        {
            try
            {
                var p = JsonSerializer.Deserialize<Point>(File.ReadAllText(mf), Paths.Json);
                if (p != null)
                {
                    if (string.IsNullOrEmpty(p.Id)) p.Id = id;
                    if (string.IsNullOrEmpty(p.Name)) p.Name = p.Id;
                    if (p.Files == null) p.Files = new List<PointFile>();
                    if (p.Chapters == null) p.Chapters = new List<string>();
                    if (p.Mods == null) p.Mods = new List<string>();
                    if (p.Files.Count > 0)
                    {
                        p.HasData = true;
                        if (p.Bytes <= 0) foreach (var f in p.Files) p.Bytes += f.Bytes;
                    }
                    return p;
                }
            }
            catch (Exception ex) { Paths.Log(L("[恢复点] [警告] manifest.json 损坏（{0}）：{1}", id, ex.Message)); }
        }
        var fb = new Point { Id = id, Name = id, From = "", GameVersion = "", Schema = 0 };
        try
        {
            fb.Created = Directory.GetLastWriteTime(dir).ToString(HumanStamp, CultureInfo.InvariantCulture);
            foreach (var f in Directory.GetFiles(dir, "data.win", SearchOption.AllDirectories))
            {
                var ch = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f) ?? "");
                if (ch.Length == 0) continue;
                var len = new FileInfo(f).Length;
                fb.Files.Add(new PointFile { Chapter = ch, Path = RelPath(dir, f), Bytes = len });
                fb.Bytes += len;
            }
            fb.Chapters = fb.Files.Select(f => f.Chapter).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            fb.HasData = fb.Files.Count > 0;
        }
        catch { }
        return fb;
    }

    /// <summary>Extract every entry into destDir and return the file count. An out-of-bounds entry path (zip-slip) throws InvalidDataException.
    /// Note: the existing ModdingImport.ExtractAny does not perform this check, so it must be done here.</summary>
    private static int Extract(string zipPath, string destDir)
    {
        var n = 0;
        using var archive = ArchiveFactory.OpenArchive(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory) continue;
            var key = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
            while (key.StartsWith("./", StringComparison.Ordinal)) key = key[2..];
            if (key.Length == 0) continue;
            if (key.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException(key);
            var dest = System.IO.Path.Combine(destDir, key.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (!PathGuard.Under(destDir, dest)) throw new InvalidDataException(key);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            using var es = entry.OpenEntryStream();
            using var fso = File.Create(dest);
            es.CopyTo(fso);
            n++;
        }
        return n;
    }

    /// <summary>Game version fingerprint: reuse Cache.GameVersion directly (it reads the original data.win in backup,
    /// so it does not change when deployment rewrites the top-level data.win).</summary>
    private static string GameVersionOf(string gameRoot)
    {
        try { return Cache.GameVersion(gameRoot); } catch { return "unknown"; }
    }

    /// <summary>Whether DELTARUNE is running (cross-platform; overwriting data.win while the game runs is refused by the system, or the game reads a half-written file).</summary>
    private static bool GameRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("DELTARUNE").Length > 0; }
        catch { return false; }
    }

    /// <summary>SHA256 of a file (uppercase hex); returns an empty string when unreadable (callers treat that as "cannot verify").</summary>
    private static string Sha256Of(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch { return ""; }
    }

    /// <summary>Relative path → local separator.</summary>
    private static string Local(string rel) => rel.Replace('/', System.IO.Path.DirectorySeparatorChar);

    /// <summary>Absolute path → /-separated path relative to baseDir.</summary>
    private static string RelPath(string baseDir, string abs) => System.IO.Path.GetRelativePath(baseDir, abs).Replace('\\', '/');

    /// <summary>Clear the read-only attribute (on Windows, a copy marked read-only makes Directory.Delete throw UnauthorizedAccessException).</summary>
    private static void ClearReadOnly(string dir)
    {
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var a = File.GetAttributes(f);
                    if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
                }
                catch { }
            }
        }
        catch { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
