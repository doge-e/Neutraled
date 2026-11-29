using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Metadata of one mod-version snapshot (snapshots/&lt;modId&gt;/&lt;version&gt;/.snapshot.json).
///
/// Key names follow the SPEC §3.2 example exactly: modId / sourceRef are camelCase, everything else lowercase;
/// the api layer (builder/Api.cs) and the web frontend read these keys directly, so renaming them would leave the frontend unable to read the values.</summary>
public sealed class SnapInfo
{
    [JsonPropertyName("modId")] public string ModId { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("created")] public string Created { get; set; } = "";

    /// <summary>Origin: live (the copy currently installed) | dir (imported directory) | zip (imported archive) | gamebanana.</summary>
    [JsonPropertyName("source")] public string Source { get; set; } = "live";

    /// <summary>Source reference: the original path / download URL at import time; empty for live snapshots.</summary>
    [JsonPropertyName("sourceRef")] public string SourceRef { get; set; } = "";

    [JsonPropertyName("files")] public int Files { get; set; }
    [JsonPropertyName("bytes")] public long Bytes { get; set; }

    /// <summary>Content-tree fingerprint (TreeHash): relative path + length + per-file SHA256, aggregated and then hashed.</summary>
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";

    [JsonPropertyName("note")] public string Note { get; set; } = "";

    /// <summary>How this snapshot came to be (the "Action enum value" from the SPEC; see SnapActions for the values).
    /// Record-keeping only: switching back ignores action and looks only at the directory contents.</summary>
    [JsonPropertyName("action")] public string Action { get; set; } = SnapActions.Create;
}

/// <summary>Values of SnapInfo.Action. String constants instead of an enum:
/// Paths.Json does not register JsonStringEnumConverter, so an enum would come out as a number and a human reading .snapshot.json could not make sense of it.</summary>
public static class SnapActions
{
    /// <summary>Manual --snapshot-create.</summary>
    public const string Create = "create";

    /// <summary>Safety snapshot taken before deploying (the one AutoSnapshotAll / a switch-back stores automatically).</summary>
    public const string Auto = "auto";

    /// <summary>Imported from a directory or an archive.</summary>
    public const string Import = "import";

    /// <summary>The switch-back action itself (reserved; this action is not written at the moment).</summary>
    public const string Use = "use";

    /// <summary>Snapshot kept by the GameBanana one-click install.</summary>
    public const string GameBanana = "gamebanana";
}

/// <summary>Snapshot per mod version: copies the whole mods/&lt;id&gt; directory to snapshots/&lt;modId&gt;/&lt;version&gt;/ so it can be switched back in place at any time.
///
/// Design notes (read before changing):
///   · Both directions, create (Create) and switch back (Use), **perform a real copy** (File.Copy), never a hard link.
///     Field record: an early version created snapshots through Platform.LinkOrCopy (hard links to save disk), so a snapshot shared an inode with mods/<id>;
///     editing the live gml\main.gml in place (editor saves, installer unpack overwrites, and the many File.Copy(...,true) calls in this repo all
///     truncate in place) changed the snapshot's copy too, and --snapshot-use restored the modified content.
///     Hard links make the restored live files share data with the snapshot, so a single later edit to a mod file changes the snapshot too — better to spend the extra disk.
///     ⚠ Callers that genuinely need "shared data" (caches and the like) should use Platform.TryHardLink directly; do not switch this back.
///   · Deletion is only allowed for paths under snapshots/; every operation first passes PathGuard.Under + PathGuard.IsSafeName (guards against .. escapes).
///   · TreeHash skips .snapshot.json itself (otherwise the fingerprint would change every time the metadata is written).
/// </summary>
public static class Snapshots
{
    /// <summary>Metadata file name (inside each snapshot directory; not part of the content fingerprint and not copied).</summary>
    private const string MetaName = ".snapshot.json";

    /// <summary>Serializer used for writing metadata (indented + non-ASCII left as-is, consistent with Profiles' JsonWrite).</summary>
    private static readonly JsonSerializerOptions JsonWrite = new JsonSerializerOptions(Paths.Json) { WriteIndented = true };

    /// <summary>Snapshot root directory (Neutraled/snapshots).</summary>
    public static string Root(string gameRoot) => Paths.SnapshotsRoot(gameRoot);

    /// <summary>Directory of one snapshot; returns an empty string when modId / version are invalid (callers must check for empty first and must never use it to write to or delete from disk).</summary>
    public static string DirOf(string gameRoot, string modId, string version)
        => PathGuard.IsSafeName(modId) && PathGuard.IsSafeName(version)
            ? Path.Combine(Root(gameRoot), modId, version)
            : "";

    private static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Renders empty values uniformly as "-" (keeps Chinese out of L's arguments; see lint rule 13).</summary>
    private static string Dash(string? s) => string.IsNullOrWhiteSpace(s) ? "-" : s!;

    /// <summary>Human-readable size (InvariantCulture must still be passed explicitly under InvariantGlobalization, so decimal points do not become commas).</summary>
    private static string HumanSize(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        return (mb / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>Semantic version comparison: split on . - _, compare numerically when both sides are numbers (1.10 &gt; 1.9), otherwise compare as strings;
    /// when the prefixes are identical, the one with more segments is newer. Falls back to string comparison when a number exceeds the long range — version numbers are never that long.</summary>
    private static int CompareVersions(string a, string b)
    {
        var xs = a.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        var ys = b.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < xs.Length && i < ys.Length; i++)
        {
            long xa, yb;
            bool nx = long.TryParse(xs[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out xa);
            bool ny = long.TryParse(ys[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out yb);
            int c = nx && ny ? xa.CompareTo(yb) : string.Compare(xs[i], ys[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        return xs.Length.CompareTo(ys.Length);
    }

    /// <summary>Finds a mod's actual directory under the current mods/.
    /// Prefers Mods.ScanMods (parses mods/name/author/chapter as well as the legacy layout); when scanning throws, falls back to concatenating mods/&lt;id&gt; directly.</summary>
    private static string LiveDir(string gameRoot, string modId)
    {
        try
        {
            var mods = Mods.ScanMods(Paths.ModsRoot(gameRoot), "root", includeDisabled: true, allChapters: true);
            var hit = mods.FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
            if (hit != null && !string.IsNullOrWhiteSpace(hit.Dir) && Directory.Exists(hit.Dir)) return hit.Dir;
        }
        catch
        {
            // A broken mod.json in any one mod makes the whole scan throw; fall back to the direct path so one snapshot cannot bring down the whole command
        }
        var direct = Path.Combine(Paths.ModsRoot(gameRoot), modId);
        return Directory.Exists(direct) ? direct : "";
    }

    /// <summary>A mod's current version: version from mod.json &gt; Version from the scan &gt; "1.0.0".</summary>
    private static string LiveVersion(string gameRoot, string modId, string liveDir)
    {
        var v = ModField(liveDir, "version");
        if (!string.IsNullOrWhiteSpace(v) && PathGuard.IsSafeName(v)) return v!;
        try
        {
            var hit = Mods.ScanMods(Paths.ModsRoot(gameRoot), "root", includeDisabled: true, allChapters: true)
                .FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
            if (hit != null && !string.IsNullOrWhiteSpace(hit.Version) && PathGuard.IsSafeName(hit.Version)) return hit.Version.Trim();
        }
        catch
        {
            // As above: a failed scan does not affect the default version
        }
        return "1.0.0";
    }

    /// <summary>Reads one string field from mod.json; returns null when the file is missing / the JSON is broken / the field is a number.</summary>
    private static string? ModField(string dir, string key)
    {
        var mj = Path.Combine(dir, "mod.json");
        if (!File.Exists(mj)) return null;
        try
        {
            var v = JsonNode.Parse(File.ReadAllText(mj))?[key]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(v) ? null : v!.Trim();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lists the relative paths of all files under a directory (/ separators, skipping .snapshot.json).</summary>
    private static List<string> RelativeFiles(string dir)
    {
        var list = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFileName(f), MetaName, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(Path.GetRelativePath(dir, f).Replace('\\', '/'));
            }
        }
        catch (Exception ex)
        {
            Paths.Log(L("[快照] 读取目录失败: {0}（{1}）", dir, ex.Message));
        }
        return list;
    }

    /// <summary>Measures the directory contents (skipping .snapshot.json itself).</summary>
    private static (int files, long bytes) Measure(string dir)
    {
        int files = 0;
        long bytes = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFileName(f), MetaName, StringComparison.OrdinalIgnoreCase)) continue;
                files++;
                try { bytes += new FileInfo(f).Length; } catch { /* if the length cannot be read, count it as 0; the file count is unaffected */ }
            }
        }
        catch
        {
            // The directory vanished midway: return what has been measured so far
        }
        return (files, bytes);
    }

    /// <summary>Directory creation time (the fallback timestamp when metadata is missing).</summary>
    private static string DirTime(string dir)
    {
        try { return Directory.GetCreationTime(dir).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture); }
        catch { return ""; }
    }

    /// <summary>Reads one snapshot's metadata; when .snapshot.json is missing or corrupt, falls back to the directory's actual contents and logs a warning —
    /// as long as the directory still exists it can be listed, so one bad file never makes the whole list disappear.</summary>
    /// <summary>Normalizes a mod id to the real directory name under the snapshots root (case-insensitive); returns it unchanged when there is none.</summary>
    private static string CanonicalModId(string snapshotsRoot, string modId)
    {
        try
        {
            if (Directory.Exists(snapshotsRoot))
                foreach (var d in Directory.EnumerateDirectories(snapshotsRoot))
                    if (string.Equals(Path.GetFileName(d), modId, StringComparison.OrdinalIgnoreCase))
                        return Path.GetFileName(d);
        }
        catch { }
        return modId;
    }

    private static SnapInfo ReadOrSynthesize(string modId, string version, string dir)
    {
        var meta = Path.Combine(dir, MetaName);
        if (File.Exists(meta))
        {
            try
            {
                var info = JsonSerializer.Deserialize<SnapInfo>(File.ReadAllText(meta), Paths.Json);
                if (info != null)
                {
                    // builder-cli-018: listing/detail always use the directory name on disk (the casing authority), never the possibly stale spelling in the meta file
                    info.ModId = modId;
                    if (string.IsNullOrWhiteSpace(info.Version)) info.Version = version;
                    if (string.IsNullOrWhiteSpace(info.Created)) info.Created = DirTime(dir);
                    if (info.Files <= 0)
                    {
                        var (f, b) = Measure(dir);
                        info.Files = f;
                        info.Bytes = b;
                    }
                    return info;
                }
            }
            catch (Exception ex)
            {
                Paths.Log(L("[快照] 元数据损坏，按目录内容兜底: {0}（{1}）", meta, ex.Message));
            }
        }
        else
        {
            Paths.Log(L("[快照] 缺少元数据文件，按目录内容兜底: {0}", dir));
        }

        var (files, bytes) = Measure(dir);
        return new SnapInfo
        {
            ModId = modId,
            Version = version,
            Name = ModField(dir, "name") ?? modId,
            Author = ModField(dir, "author") ?? "",
            Created = DirTime(dir),
            Source = "live",
            Files = files,
            Bytes = bytes,
            Action = SnapActions.Create
        };
    }

    /// <summary>Lists snapshots (empty modId = all). Within one mod, newest→oldest by semantic version order; between mods, by id order.
    /// Returns an empty list when the directory does not exist; a single bad entry only logs a warning and does not affect the rest of the list.</summary>
    public static List<SnapInfo> List(string gameRoot, string? modId = null)
    {
        var result = new List<SnapInfo>();
        var root = Root(gameRoot);
        if (!Directory.Exists(root)) return result;

        IEnumerable<string> modDirs;
        if (!string.IsNullOrWhiteSpace(modId))
        {
            if (!PathGuard.IsSafeName(modId))
            {
                Paths.Log(L("[快照] 非法 mod id: {0}", modId));
                return result;
            }
            var one = Path.Combine(root, modId!);
            modDirs = Directory.Exists(one) ? new[] { one } : Array.Empty<string>();
        }
        else
        {
            modDirs = Directory.EnumerateDirectories(root);
        }

        foreach (var md in modDirs)
        {
            var mId = Path.GetFileName(md);
            if (!PathGuard.IsSafeName(mId)) continue;
            foreach (var vd in Directory.EnumerateDirectories(md))
            {
                var ver = Path.GetFileName(vd);
                if (!PathGuard.IsSafeName(ver)) continue;
                result.Add(ReadOrSynthesize(mId, ver, vd));
            }
        }

        result.Sort((a, b) =>
        {
            var c = string.Compare(a.ModId, b.ModId, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            c = CompareVersions(b.Version, a.Version);
            if (c != 0) return c;
            return string.Compare(b.Created, a.Created, StringComparison.Ordinal);
        });
        return result;
    }

    /// <summary>Reads one snapshot's metadata; returns null when it does not exist / the name is invalid (and logs the reason).</summary>
    public static SnapInfo? Info(string gameRoot, string modId, string version)
    {
        var dir = DirOf(gameRoot, modId, version);
        if (dir.Length == 0)
        {
            Paths.Log(L("[快照] 非法 mod id 或版本: {0} @ {1}", modId, version));
            return null;
        }
        return Directory.Exists(dir) ? ReadOrSynthesize(modId, version, dir) : null;
    }

    /// <summary>How many snapshots this mod currently has.</summary>
    private static int CountVersions(string gameRoot, string modId)
    {
        var md = Path.Combine(Root(gameRoot), modId);
        try { return Directory.Exists(md) ? Directory.EnumerateDirectories(md).Count() : 0; }
        catch { return 0; }
    }

    /// <summary>Stores the mod's current directory (live) as one snapshot.
    /// version omitted → read version from mod.json; if that version already exists, append -2 / -3 automatically, **never overwriting** an existing snapshot.
    /// An invalid modId / a missing mod directory throws InvalidOperationException (the CLI outer layer prints it and returns 1).</summary>
    public static SnapInfo Create(string gameRoot, string modId, string? version = null, string source = "live", string? note = null)
    {
        if (!PathGuard.IsSafeName(modId)) throw new InvalidOperationException(L("[快照] 非法 mod id: {0}", modId));
        var live = LiveDir(gameRoot, modId);
        if (live.Length == 0) throw new InvalidOperationException(L("[快照] 找不到 mod 目录: {0}", modId));
        var ver = string.IsNullOrWhiteSpace(version) ? LiveVersion(gameRoot, modId, live) : version!.Trim();
        if (!PathGuard.IsSafeName(ver)) throw new InvalidOperationException(L("[快照] 非法快照版本: {0}", ver));
        return CreateFrom(gameRoot, modId, ver, live, string.IsNullOrWhiteSpace(source) ? "live" : source, "", note, SnapActions.Create);
    }

    /// <summary>Stores the contents of srcDir as snapshots/&lt;modId&gt;/&lt;version&gt; and writes the metadata (shared by Create / Import / AutoSnapshotAll).</summary>
    private static SnapInfo CreateFrom(string gameRoot, string modId, string version, string srcDir,
        string source, string sourceRef, string? note, string action)
    {
        var root = Root(gameRoot);
        // builder-cli-018: the id casing for one mod must be uniform (the disk has climod; if the user passes CliMod the metadata records CliMod,
        // so --snapshot-list would show one climod and one CliMod). The snapshot directory name on disk is authoritative.
        modId = CanonicalModId(root, modId);
        var final = version;
        for (int n = 2; n < 1000 && Directory.Exists(Path.Combine(root, modId, final)); n++)
            final = version + "-" + n;

        var dir = Path.Combine(root, modId, final);
        if (!PathGuard.Under(root, dir)) throw new InvalidOperationException(L("[快照] 拒绝写到快照目录之外: {0}", dir));
        if (Directory.Exists(dir)) throw new InvalidOperationException(L("[快照] 版本号已被占满，无法分配: {0}", version));
        if (!string.Equals(final, version, StringComparison.Ordinal))
            Paths.Log(L("[快照] {0} @ {1} 已存在，改存为 {2}", modId, version, final));

        Directory.CreateDirectory(dir);
        var (files, bytes) = CopyTree(srcDir, dir);

        var info = new SnapInfo
        {
            ModId = modId,
            Version = final,
            Name = ModField(srcDir, "name") ?? modId,
            Author = ModField(srcDir, "author") ?? "",
            Created = Now(),
            Source = source,
            SourceRef = sourceRef,
            Files = files,
            Bytes = bytes,
            Note = note ?? "",
            Action = action
        };
        info.Sha256 = TreeHash(dir);
        WriteMeta(root, dir, info);
        Paths.Log(L("[快照] 已保存 {0} @ {1}: {2} 个文件, {3}", modId, final, files, HumanSize(bytes)));
        return info;
    }

    /// <summary>**Really copies** the directory contents to the target directory (independent inodes; never hard links — see the field notes in the class comment).
    /// Returns (file count, byte count); .snapshot.json is not copied (the metadata is written separately by WriteMeta, so the previous one is not carried over).</summary>
    private static (int files, long bytes) CopyTree(string srcDir, string dstDir)
    {
        int files = 0;
        long bytes = 0;
        Directory.CreateDirectory(dstDir);

        foreach (var f in Directory.EnumerateFiles(srcDir))
        {
            var name = Path.GetFileName(f);
            if (string.Equals(name, MetaName, StringComparison.OrdinalIgnoreCase)) continue;
            var dst = Path.Combine(dstDir, name);
            long len = 0;
            try { len = new FileInfo(f).Length; } catch { /* record 0 when the length is unavailable; the file itself is still copied */ }
            File.Copy(f, dst, overwrite: true);
            // Verify the copy landed: a missing target means the copy failed; fail the whole operation rather than leave a snapshot that merely looks complete.
            if (!File.Exists(dst)) throw new IOException(L("[快照] 复制失败: {0}", f));
            files++;
            bytes += len;
        }

        foreach (var d in Directory.EnumerateDirectories(srcDir))
        {
            var name = Path.GetFileName(d);
            if (name.Length == 0) continue;
            var r = CopyTree(d, Path.Combine(dstDir, name));
            files += r.files;
            bytes += r.bytes;
        }
        return (files, bytes);
    }

    /// <summary>Writes .snapshot.json (prefix-checked first; never writes outside snapshots/).</summary>
    private static void WriteMeta(string snapshotsRoot, string dir, SnapInfo info)
    {
        var meta = Path.Combine(dir, MetaName);
        if (!PathGuard.Under(snapshotsRoot, meta)) throw new InvalidOperationException(L("[快照] 拒绝写到快照目录之外: {0}", meta));
        Paths.SafeWrite(meta, JsonSerializer.Serialize(info, JsonWrite));
    }

    /// <summary>Content fingerprint: all files (skipping .snapshot.json) are reduced to "relative path + length + per-file SHA256", sorted, aggregated and then hashed.
    /// Returns an empty string when the directory does not exist. Paths are normalized to / and sorted so identical content hashes to the same string on any machine.</summary>
    public static string TreeHash(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return "";
        var lines = new List<string>();
        CollectHashes(dir, dir, lines);
        lines.Sort(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var line in lines) sb.Append(line).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static void CollectHashes(string root, string cur, List<string> lines)
    {
        foreach (var f in Directory.EnumerateFiles(cur))
        {
            if (string.Equals(Path.GetFileName(f), MetaName, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            long len = 0;
            try { len = new FileInfo(f).Length; } catch { /* record 0 when the length cannot be read */ }
            string hash;
            try
            {
                using var fs = File.OpenRead(f);
                hash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            }
            catch (Exception ex)
            {
                // A single unreadable file (locked / no permission) must not fail the whole fingerprint: use the exception type name as a placeholder, which still distinguishes "this copy differs from another"
                hash = "err:" + ex.GetType().Name;
            }
            lines.Add(rel + "\t" + len.ToString(CultureInfo.InvariantCulture) + "\t" + hash);
        }
        foreach (var d in Directory.EnumerateDirectories(cur)) CollectHashes(root, d, lines);
    }

    /// <summary>Switches back in place to one snapshot: first save the current contents as an auto-&lt;yyyyMMdd-HHmmss&gt; snapshot (skipped with force),
    /// then overwrite the mod directory with the archive — files present in the archive but not in the current directory are added, and extra files in the current directory are deleted (otherwise the switch-back is not clean).
    /// Returns the number of restored files; returns -1 when the snapshot is not found / the name is invalid / the escape snapshot cannot be stored.
    ///
    /// Why no hard links here: hard links would make the restored live files share data with the archive,
    /// so a single later edit to a mod file would change the archive too and the snapshot would have been pointless — better to spend extra disk and use File.Copy.</summary>
    public static int Use(string gameRoot, string modId, string version, bool force = false)
    {
        var dir = DirOf(gameRoot, modId, version);
        if (dir.Length == 0)
        {
            Paths.Log(L("[快照] 非法 mod id 或版本: {0} @ {1}", modId, version));
            return -1;
        }
        if (!Directory.Exists(dir))
        {
            Paths.Log(L("[快照] 找不到快照: {0} @ {1}", modId, version));
            return -1;
        }

        // Hard-link side effect: snapshot files and live files may share data, so an installer/editor overwriting live in place changes the snapshot as well.
        // Verify the content fingerprint once before switching back and only warn (do not abort) when drift is found — the current contents are stored as an auto snapshot right after, so the user still has a way back.
        var info = Info(gameRoot, modId, version);
        if (info != null && !string.IsNullOrWhiteSpace(info.Sha256))
        {
            var cur = TreeHash(dir);
            if (!string.Equals(cur, info.Sha256, StringComparison.OrdinalIgnoreCase))
                Paths.Log(L("[快照] 警告：{0} @ {1} 的内容与建立时不一致（可能被就地修改过），回切结果未必可靠", modId, version));
        }

        var modsRoot = Path.GetFullPath(Paths.ModsRoot(gameRoot));
        var live = LiveDir(gameRoot, modId);
        if (live.Length == 0) live = Path.Combine(modsRoot, modId);
        live = Path.GetFullPath(live);
        if (string.Equals(live, modsRoot, StringComparison.OrdinalIgnoreCase) || !PathGuard.Under(modsRoot, live))
        {
            Paths.Log(L("[快照] 拒绝操作 mods 之外的目录: {0}", live));
            return -1;
        }

        // 1) Escape hatch: store the current contents as an auto snapshot first; if that fails, leave the user's directory alone (fail rather than proceed without a rollback point)
        if (!force)
        {
            if (Directory.Exists(live))
            {
                try
                {
                    var auto = "auto-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    CreateFrom(gameRoot, modId, auto, live, "live", "",
                        L("回切 {0} @ {1} 前的自动快照", modId, version), SnapActions.Use);
                }
                catch (Exception ex)
                {
                    Paths.Log(L("[快照] 回切前无法保存当前内容，已中止: {0}", ex.Message));
                    return -1;
                }
            }
            else
            {
                Paths.Log(L("[快照] 当前没有 mod 目录，跳过自动快照: {0}", modId));
            }
        }

        // 2) Overwrite: first add/overwrite the archive's files, then delete the extra files in the current directory
        int restored = 0;
        int removed = 0;
        Directory.CreateDirectory(live);
        foreach (var rel in RelativeFiles(dir))
        {
            var src = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            var dst = Path.Combine(live, rel.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (File.Exists(dst)) File.Delete(dst);          // delete before copying: break any hard link so the content is exactly the archived copy
            File.Copy(src, dst, overwrite: true);
            restored++;
        }
        var keep = new HashSet<string>(RelativeFiles(dir), StringComparer.OrdinalIgnoreCase);
        foreach (var rel in RelativeFiles(live))
        {
            if (keep.Contains(rel)) continue;
            var p = Path.Combine(live, rel.Replace('/', Path.DirectorySeparatorChar));
            try { File.Delete(p); removed++; }
            catch (Exception ex) { Paths.Log(L("[快照] 删除失败: {0}（{1}）", p, ex.Message)); }
        }
        CleanEmptyDirs(live);

        Paths.Log(L("[快照] 已回切 {0} @ {1}: 恢复 {2} 个文件, 清理 {3} 个多余文件", modId, version, restored, removed));
        return restored;
    }

    /// <summary>Removes subdirectories under dir that have become empty (only below dir; dir itself is kept).</summary>
    private static void CleanEmptyDirs(string dir)
    {
        try
        {
            var sep = Path.DirectorySeparatorChar;
            foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(x => x.Count(c => c == sep)))
            {
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { /* if it cannot be deleted, leave it; the switch-back result is unaffected */ }
            }
        }
        catch
        {
            // Enumeration failed (the directory was just deleted): give up on cleanup
        }
    }

    /// <summary>Imports one snapshot from a directory or an archive (zip/7z/rar, via SharpCompress).
    /// version omitted → version from the package's mod.json &gt; directory name/archive name &gt; 1.0.0.
    /// An invalid modId / a nonexistent path / an extraction failure all throw InvalidOperationException (the CLI outer layer prints it and returns 1).</summary>
    public static SnapInfo Import(string gameRoot, string modId, string pathOrZip, string? version = null)
    {
        if (!PathGuard.IsSafeName(modId)) throw new InvalidOperationException(L("[快照] 非法 mod id: {0}", modId));
        if (string.IsNullOrWhiteSpace(pathOrZip)) throw new InvalidOperationException(L("[快照] 路径为空"));
        var src = Path.GetFullPath(pathOrZip);

        if (Directory.Exists(src))
        {
            var ver = string.IsNullOrWhiteSpace(version) ? VersionOfDir(src) : version!.Trim();
            if (!PathGuard.IsSafeName(ver)) throw new InvalidOperationException(L("[快照] 非法快照版本: {0}", ver));
            return CreateFrom(gameRoot, modId, ver, src, "dir", src, null, SnapActions.Import);
        }
        if (!File.Exists(src)) throw new InvalidOperationException(L("[快照] 路径不存在: {0}", pathOrZip));

        // Archive: extract to the system temp directory first (not the game directory — do not leave half-finished files for the user), and clean it up right after copying
        var tmp = Path.Combine(Path.GetTempPath(), "ntl-snap-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            Directory.CreateDirectory(tmp);
            if (ExtractArchive(tmp, src) < 0) throw new InvalidOperationException(L("[快照] 解压失败: {0}", src));
            var inner = SingleRoot(tmp);
            var ver = string.IsNullOrWhiteSpace(version)
                ? FirstNonEmpty(VersionOfDir(inner), VersionOfFile(src), "1.0.0")
                : version!.Trim();
            if (!PathGuard.IsSafeName(ver)) throw new InvalidOperationException(L("[快照] 非法快照版本: {0}", ver));
            return CreateFrom(gameRoot, modId, ver, inner, "zip", src, null, SnapActions.Import);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch { /* if the temp directory cannot be cleaned up, leave it to the system */ }
        }
    }

    private static string FirstNonEmpty(params string?[] xs)
    {
        foreach (var x in xs)
            if (!string.IsNullOrWhiteSpace(x)) return x!.Trim();
        return "";
    }

    /// <summary>Uses the directory name as the version (fallback when the package has no mod.json).</summary>
    private static string VersionOfDir(string dir)
    {
        var v = ModField(dir, "version");
        if (!string.IsNullOrWhiteSpace(v)) return v!;
        try { return Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir))); }
        catch { return ""; }
    }

    /// <summary>Uses the archive file name as the version.</summary>
    private static string VersionOfFile(string file)
    {
        try { return Path.GetFileNameWithoutExtension(file); }
        catch { return ""; }
    }

    /// <summary>The common "archive wrapped in another same-named folder": while the temp directory holds exactly one directory and no files, descend to the real content root.</summary>
    private static string SingleRoot(string dir)
    {
        var cur = dir;
        for (int i = 0; i < 8; i++)
        {
            var hasFile = Directory.EnumerateFiles(cur).Any();
            var dirs = Directory.EnumerateDirectories(cur).ToList();
            if (hasFile || dirs.Count != 1) break;
            cur = dirs[0];
        }
        return cur;
    }

    /// <summary>Extracts into destDir (the single SharpCompress entry point, handles zip/7z/rar), validating every path against zip-slip.
    /// Returns the number of files written; -1 = failure (the reason has been logged).</summary>
    private static int ExtractArchive(string destDir, string archivePath)
    {
        try
        {
            var destFull = Path.GetFullPath(destDir);
            var n = 0;
            using var archive = SharpCompress.Archives.ArchiveFactory.OpenArchive(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory) continue;
                var key = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
                if (key.Length == 0) continue;
                if (key.Contains(':'))
                {
                    Paths.Log(L("[快照] 压缩包内含非法路径，已拒绝: {0}", key));
                    return -1;
                }
                var dest = Path.GetFullPath(Path.Combine(destFull, key.Replace('/', Path.DirectorySeparatorChar)));
                if (!PathGuard.Under(destFull, dest))
                {
                    Paths.Log(L("[快照] 压缩包内含越界路径，已拒绝: {0}", key));
                    return -1;
                }
                var parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                using var es = entry.OpenEntryStream();
                using var fs = File.Create(dest);
                es.CopyTo(fs);
                n++;
            }
            return n;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[快照] 解压失败: {0}", ex.Message));
            return -1;
        }
    }

    /// <summary>Deletes one snapshot (only snapshots/&lt;modId&gt;/&lt;version&gt;; **never touches any file under mods/**).
    /// By default it refuses to delete "this mod's last snapshot" (the only rollback basis); add --force to do so;
    /// an invalid modId/version is refused outright, and a PathGuard.Under prefix check runs before acting.</summary>
    public static bool Delete(string gameRoot, string modId, string version, bool force = false)
    {
        var root = Root(gameRoot);
        var dir = DirOf(gameRoot, modId, version);
        if (dir.Length == 0)
        {
            Paths.Log(L("[快照] 非法 mod id 或版本: {0} @ {1}", modId, version));
            return false;
        }
        if (!PathGuard.Under(root, dir))
        {
            Paths.Log(L("[快照] 拒绝删除快照目录之外的路径: {0}", dir));
            return false;
        }
        if (!Directory.Exists(dir))
        {
            Paths.Log(L("[快照] 找不到快照: {0} @ {1}", modId, version));
            return false;
        }
        if (!force && CountVersions(gameRoot, modId) <= 1)
        {
            Paths.Log(L("[快照] {0} @ {1} 是该 mod 最后一份快照，加 --force 才会删除", modId, version));
            return false;
        }

        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Paths.Log(L("[快照] 删除失败: {0}", ex.Message));
            return false;
        }
        Paths.Log(L("[快照] 已删除 {0} @ {1}", modId, version));

        // This mod has no snapshots left → also remove the now-empty modId directory (likewise only allowed under snapshots/)
        var md = Path.Combine(root, modId);
        try
        {
            if (Directory.Exists(md) && PathGuard.Under(root, md) && !Directory.EnumerateFileSystemEntries(md).Any())
                Directory.Delete(md);
        }
        catch
        {
            // Failing to delete the empty directory does not affect the result
        }
        return true;
    }

    /// <summary>Safety step before deploying: store a snapshot for each mod's current version; skip when that version already has one — idempotent, safe to call repeatedly.
    /// Returns the number of snapshots actually created; a single mod's failure only logs a warning and does not interrupt the remaining mods.</summary>
    public static int AutoSnapshotAll(string gameRoot, List<ModEntry> mods)
    {
        if (mods == null || mods.Count == 0) return 0;
        int made = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.Id)) continue;
            if (!seen.Add(m.Id)) continue;                  // a mod with multiple chapters appears repeatedly; handle it only once
            if (!PathGuard.IsSafeName(m.Id))
            {
                Paths.Log(L("[快照] 跳过非法 mod id: {0}", m.Id));
                continue;
            }
            var ver = string.IsNullOrWhiteSpace(m.Version) ? "1.0.0" : m.Version.Trim();
            if (!PathGuard.IsSafeName(ver))
            {
                Paths.Log(L("[快照] 跳过非法版本号: {0} @ {1}", m.Id, ver));
                continue;
            }
            if (Directory.Exists(Path.Combine(Root(gameRoot), m.Id, ver)))
            {
                Paths.Log(L("[快照] {0} @ {1} 已存在，跳过", m.Id, ver));
                continue;
            }
            var dir = string.IsNullOrWhiteSpace(m.Dir) ? LiveDir(gameRoot, m.Id) : m.Dir;
            if (dir.Length == 0 || !Directory.Exists(dir))
            {
                Paths.Log(L("[快照] 跳过：找不到 mod 目录 {0}", m.Id));
                continue;
            }
            try
            {
                CreateFrom(gameRoot, m.Id, ver, dir, "live", "", null, SnapActions.Auto);
                made++;
            }
            catch (Exception ex)
            {
                Paths.Log(L("[快照] {0} 保存失败: {1}", m.Id, ex.Message));
            }
        }
        return made;
    }

    /// <summary>Lists snapshots: every line starts with the snapshot log tag (convenient for grep / frame assertions); an empty mod filter lists all.</summary>
    public static void PrintList(string gameRoot, string? modId = null)
    {
        var all = List(gameRoot, modId);
        if (!string.IsNullOrWhiteSpace(modId))
        {
            if (all.Count == 0)
            {
                Paths.Log(L("[快照] mod {0} 还没有快照", modId));
                return;
            }
            foreach (var s in all) PrintOne(s);
            return;
        }
        if (all.Count == 0)
        {
            Paths.Log(L("[快照] 还没有快照"));
            return;
        }
        var modCount = all.Select(s => s.ModId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Paths.Log(L("[快照] 共 {0} 个 mod，{1} 份快照", modCount, all.Count));
        foreach (var s in all) PrintOne(s);
    }

    private static void PrintOne(SnapInfo s)
        => Paths.Log(L("[快照] {0} @ {1}  {2}  {3}  {4} 个文件  {5}  {6}",
            s.ModId, s.Version, s.Created, s.Source, s.Files, HumanSize(s.Bytes), Dash(s.Note)));

    /// <summary>Shows the details of one snapshot (every line starts with the snapshot log tag).</summary>
    public static void PrintShow(string gameRoot, string modId, string version)
    {
        var info = Info(gameRoot, modId, version);
        if (info == null)
        {
            Paths.Log(L("[快照] 找不到快照: {0} @ {1}", modId, version));
            return;
        }
        Paths.Log(L("[快照] mod: {0}", info.ModId));
        Paths.Log(L("[快照] 版本: {0}", info.Version));
        Paths.Log(L("[快照] 名称: {0}", Dash(info.Name)));
        Paths.Log(L("[快照] 作者: {0}", Dash(info.Author)));
        Paths.Log(L("[快照] 时间: {0}", Dash(info.Created)));
        Paths.Log(L("[快照] 来源: {0}  {1}", Dash(info.Source), Dash(info.SourceRef)));
        Paths.Log(L("[快照] 文件: {0} 个, {1}", info.Files, HumanSize(info.Bytes)));
        Paths.Log(L("[快照] 指纹: {0}", Dash(info.Sha256)));
        Paths.Log(L("[快照] 备注: {0}", Dash(info.Note)));
        Paths.Log(L("[快照] 路径: {0}", DirOf(gameRoot, info.ModId, info.Version)));
    }
}
