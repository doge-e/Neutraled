using System.Text.Json;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>One entry of the download queue, matching the fields in Neutraled/dl/queue.json one to one (camelCase when persisted).
/// All are get/set with initial values: the queue file is human-readable and hand-editable, so missing fields must deserialize leniently.</summary>
public sealed class Item
{
    /// <summary>Entry id (gb-modId-fileId-timestamp); also the id passed to the --queue-* command-line options.</summary>
    public string Id { get; set; } = "";
    /// <summary>GameBanana mod id.</summary>
    public int ModId { get; set; }
    /// <summary>Mod name (for display, may be empty).</summary>
    public string ModName { get; set; } = "";
    /// <summary>File name (without directory; the last segment of the on-disk file name).</summary>
    public string FileName { get; set; } = "";
    /// <summary>Direct download URL; may be left empty when enqueuing, Run will query the file table again and fill it in.</summary>
    public string Url { get; set; } = "";
    /// <summary>State machine values, see DownloadQueue.States.</summary>
    public string State { get; set; } = DownloadQueue.States.Queued;
    /// <summary>Last failure reason, cleared on success; only the raw localized text is stored, display does not go through L() again.</summary>
    public string Error { get; set; } = "";
    /// <summary>Enqueue time, yyyy-MM-ddTHH:mm:ss.</summary>
    public string Added { get; set; } = "";
    /// <summary>Time of the last state change.</summary>
    public string Updated { get; set; } = "";
    /// <summary>Byte count reported by the server; 0 means unknown (filled in with the actual size after the download).</summary>
    public long Size { get; set; }
    /// <summary>Byte count actually downloaded.</summary>
    public long Got { get; set; }
    /// <summary>Selected file id; empty means "the first file".</summary>
    public int? FileId { get; set; }
    /// <summary>Absolute path of the local file (always under the dl directory).</summary>
    public string LocalPath { get; set; } = "";
    /// <summary>GameBanana type name (Mod / Sound / ...); used to look up the file table when the download URL is resolved again.</summary>
    public string Kind { get; set; } = "Mod";
}

/// <summary>
/// Download queue (feat-gb): a single manifest at Neutraled/dl/queue.json handling "enqueue -> download -> hand to the importer -> mark done".
///
/// Design notes (including lessons learned the hard way):
///   · The queue file is user-visible and hand-editable, so reading never takes an exception path: broken JSON, invalid entry ids, non-positive modId are only warned about and dropped, never thrown.
///   · Persist after every finished item (Paths.SafeWrite, with backoff retries); a rerun after power loss, Ctrl+C or a network drop picks up where it left off --
///     already-downloaded items skip the download by "file exists and size matches" and go straight to install.
///   · A failure neither deletes the entry nor abandons the queue: write error and continue with the next item; a new Run retries failed items (Run is an explicit action, one press should push things as far as possible).
///   · Only files under the dl directory belong to this module: verify the absolute path prefix before deleting, refuse anything outside.
///   · The download implementation reuses GbBrowse.FetchAsync (curl first + HttpClient fallback + 10% progress); no second download stack in the queue.
/// </summary>
public static class DownloadQueue
{
    /// <summary>State machine values. Constants instead of an enum: queue.json stores exactly these strings, and hand-edited values still read back fine.</summary>
    public static class States
    {
        /// <summary>Enqueued, not started yet.</summary>
        public const string Queued = "queued";
        /// <summary>Downloading.</summary>
        public const string Downloading = "downloading";
        /// <summary>Download finished, not (or no need to be) installed yet.</summary>
        public const string Downloaded = "downloaded";
        /// <summary>File is ready and waiting for installation (stops here when autoInstall=false or the importer is not injected).</summary>
        public const string Ready = "ready-to-install";
        /// <summary>Installed.</summary>
        public const string Installed = "installed";
        /// <summary>Failed, the reason is in the Error field.</summary>
        public const string Failed = "failed";
        /// <summary>Cancelled by the user, Run skips it.</summary>
        public const string Cancelled = "cancelled";
    }

    /// <summary>JSON options for persistence: Paths.Json plus indentation and camelCase key names (humans need to read and edit it).</summary>
    private static readonly JsonSerializerOptions JsonOut = new(Paths.Json)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>Root object of queue.json {"items":[...]}; also tolerates hand-written files where the root is the array itself.</summary>
    private sealed class QueueFile
    {
        public List<Item> Items { get; set; } = new();
    }

    /// <summary>Queue file path: game root/Neutraled/dl/queue.json.</summary>
    public static string QueuePath(string gameRoot) => Path.Combine(Paths.DownloadsRoot(gameRoot), "queue.json");

    /// <summary>Read the queue. Returns an empty list if the file is missing; broken JSON, invalid/duplicate entry ids and non-positive modId are only warned about and dropped.
    /// The returned list is new; the caller must persist it after changes (Save is private and only triggered by Enqueue/Remove/Run).</summary>
    public static List<Item> List(string gameRoot)
    {
        var path = QueuePath(gameRoot);
        if (!File.Exists(path)) return new List<Item>();
        try
        {
            var text = File.ReadAllText(path);
            List<Item>? items;
            if (text.TrimStart().StartsWith("[", StringComparison.Ordinal))
                items = JsonSerializer.Deserialize<List<Item>>(text, Paths.Json);
            else
                items = JsonSerializer.Deserialize<QueueFile>(text, Paths.Json)?.Items;
            if (items == null) return new List<Item>();
            // A hand-edited queue file is untrusted input: ids must not be empty, must not contain path separators or .., and must not repeat
            var clean = new List<Item>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var it in items)
            {
                if (it == null) continue;
                if (string.IsNullOrWhiteSpace(it.Id) || it.Id.IndexOfAny(new[] { '/', '\\' }) >= 0 || it.Id.Contains("..", StringComparison.Ordinal))
                {
                    Paths.Log(L("[队列] 忽略 id 非法的条目：{0}", it.Id ?? ""));
                    continue;
                }
                if (!seen.Add(it.Id))
                {
                    Paths.Log(L("[队列] 忽略重复 id 的条目：{0}", it.Id));
                    continue;
                }
                if (it.ModId <= 0)
                {
                    Paths.Log(L("[队列] 忽略 mod id 非法的条目：{0}", it.Id));
                    continue;
                }
                if (!GbBrowse.IsValidType(it.Kind)) it.Kind = "Mod";
                if (string.IsNullOrWhiteSpace(it.State)) it.State = States.Queued;
                it.Id = it.Id.Trim();
                clean.Add(it);
            }
            return clean;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[队列] 队列文件损坏，按空队列处理：{0}（{1}）", path, ex.Message));
            return new List<Item>();
        }
    }

    /// <summary>Persist the queue (Paths.SafeWrite, with backoff retries; not File.WriteAllText -- another ntl-gui process may be writing at the same time).</summary>
    private static void Save(string gameRoot, List<Item> items)
    {
        Directory.CreateDirectory(Paths.DownloadsRoot(gameRoot));
        Paths.SafeWrite(QueuePath(gameRoot), JsonSerializer.Serialize(new QueueFile { Items = items }, JsonOut));
    }

    /// <summary>Enqueue one item. An entry with the same modId + same fileId that is neither installed nor cancelled is reused (no duplicate queueing).
    /// When url or size is empty, query the file table once synchronously to fill it in; failure to do so is not an error (offline queueing works, Run asks again).
    /// Returns the enqueued entry; returns a placeholder object with an empty Id when modId is invalid (callers detect failure via Id.Length).</summary>
    public static Item Enqueue(string gameRoot, int modId, string modName, int? fileId = null, string? url = null, long size = 0, string kind = "Mod")
    {
        if (modId <= 0)
        {
            Paths.Log(L("[队列] mod id 非法，拒绝入队：{0}", modId));
            return new Item { Id = "", ModId = modId };
        }
        var items = List(gameRoot);
        foreach (var old in items)
        {
            if (old.ModId == modId && old.FileId == fileId && old.State != States.Installed && old.State != States.Cancelled)
            {
                Paths.Log(L("[队列] 已存在相同的条目，直接复用：{0}", old.Id));
                return old;
            }
        }
        var now = Now();
        var it = new Item
        {
            Id = NewId(items, modId, fileId),
            ModId = modId,
            ModName = GbBrowse.OneLine(modName),
            FileId = fileId,
            Url = url?.Trim() ?? "",
            Size = size,
            Kind = GbBrowse.IsValidType(kind) ? kind.Trim() : "Mod",
            Added = now,
            Updated = now,
            State = States.Queued
        };
        if (it.Url.Length == 0 || it.Size <= 0) Resolve(it);
        items.Add(it);
        Save(gameRoot, items);
        Paths.Log(L("[队列] 已入队：{0}（mod {1}，{2}）", it.Id, modId, NameOf(it)));
        return it;
    }

    /// <summary>Remove an entry; with deleteFile=true also delete the downloaded file (only paths under the dl root are allowed).
    /// Returns true = found and removed, false = no such id (not an error; the CLI decides its own exit code).</summary>
    public static bool Remove(string gameRoot, string itemId, bool deleteFile = false)
    {
        var items = List(gameRoot);
        Item? hit = null;
        foreach (var it in items)
        {
            if (string.Equals(it.Id, itemId, StringComparison.Ordinal)) { hit = it; break; }
        }
        if (hit == null)
        {
            Paths.Log(L("[队列] 队列里没有条目：{0}", itemId ?? ""));
            return false;
        }
        items.Remove(hit);
        Save(gameRoot, items);
        Paths.Log(L("[队列] 已移除条目：{0}", hit.Id));
        if (deleteFile) DeleteLocal(gameRoot, hit);
        return true;
    }

    /// <summary>Run the queue in order, persisting after each item; it can be interrupted and resumed at any time.
    /// Installed/cancelled items are skipped; failed items are retried (Run is an explicit action, one press should push things as far as possible).
    /// With autoInstall=false it only downloads and stops at ready-to-install; the next Run installs.
    /// Returns the number of failures (0 = all succeeded or all skipped).</summary>
    public static int Run(string gameRoot, bool autoInstall = true, bool deleteAfter = false)
    {
        var items = List(gameRoot);
        if (items.Count == 0)
        {
            Paths.Log(L("[队列] 队列为空"));
            return 0;
        }
        Paths.Log(L("[队列] 开始执行：{0} 项", items.Count));
        var ok = 0;
        var fail = 0;
        var skip = 0;
        foreach (var it in items)
        {
            if (it.State == States.Installed || it.State == States.Cancelled)
            {
                skip++;
                continue;
            }
            Paths.Log(L("[队列] 处理 {0}：mod {1}（{2}）", it.Id, it.ModId, NameOf(it)));
            int code;
            try
            {
                code = RunOne(gameRoot, it, autoInstall, deleteAfter);
            }
            catch (Exception ex)
            {
                it.State = States.Failed;
                it.Error = ex.Message;
                code = 1;
            }
            if (code == 0) ok++;
            else fail++;
            it.Updated = Now();
            Save(gameRoot, items);
        }
        Paths.Log(L("[队列] 执行结束：成功 {0} / 失败 {1} / 跳过 {2}", ok, fail, skip));
        return fail;
    }

    /// <summary>Run one item: skip the download if the file is already local, otherwise download; then install if needed.
    /// Returns 0 = success (including "download only, no install"), 1 = failure.</summary>
    private static int RunOne(string gameRoot, Item it, bool autoInstall, bool deleteAfter)
    {
        it.Error = "";
        if (HasLocalFile(it))
        {
            Paths.Log(L("[队列] 跳过下载（本地已有文件）：{0}", it.Id));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(it.Url) && !Resolve(it))
            {
                it.State = States.Failed;
                it.Error = L("无法解析下载地址");
                Paths.Log(L("[队列] 失败：{0} → {1}", it.Id, it.Error));
                return 1;
            }
            if (string.IsNullOrWhiteSpace(it.Url))
            {
                it.State = States.Failed;
                it.Error = L("下载地址为空");
                Paths.Log(L("[队列] 失败：{0} → {1}", it.Id, it.Error));
                return 1;
            }
            var target = GbBrowse.DownloadPathFor(gameRoot, it.ModId, it.FileId, it.FileName);
            it.LocalPath = target;
            it.State = States.Downloading;
            it.Updated = Now();
            Paths.Log(L("[队列] 开始下载：{0} → {1}", it.Id, Path.GetFileName(target)));
            var got = GbBrowse.FetchAsync(it.Url, target, it.Size).GetAwaiter().GetResult();
            if (got < 0)
            {
                it.State = States.Failed;
                it.Error = L("下载失败");
                Paths.Log(L("[队列] 失败：{0} → {1}", it.Id, it.Error));
                return 1;
            }
            it.Got = got;
            if (it.Size <= 0) it.Size = got;   // if the server did not report a size, record the actual one: idempotent reuse next time relies on it
            it.State = States.Downloaded;
            it.Updated = Now();
            Paths.Log(L("[队列] 下载完成：{0}（{1} KB）", it.Id, got / 1024));
        }
        it.State = States.Ready;
        it.Updated = Now();
        if (!autoInstall)
        {
            Paths.Log(L("[队列] 已就绪，等待安装（未开启自动安装）：{0}", it.Id));
            return 0;
        }
        if (GbBrowse.ImportHook == null)
        {
            // the file is already local, and staying at ready-to-install is the most honest state: a later Run with the importer injected installs it directly, no re-download
            it.Error = L("未注入导入器（ImportHook），无法自动安装");
            Paths.Log(L("[队列] 失败：{0} → {1}", it.Id, it.Error));
            return 1;
        }
        var code = GbBrowse.ImportHook(gameRoot, it.LocalPath, null, false);
        if (code != 0)
        {
            it.State = States.Failed;
            it.Error = L("导入失败，返回码 {0}", code);
            Paths.Log(L("[队列] 失败：{0} → {1}", it.Id, it.Error));
            return 1;
        }
        it.State = States.Installed;
        it.Error = "";
        it.Updated = Now();
        Paths.Log(L("[队列] 已安装：{0}", it.Id));
        if (deleteAfter) DeleteLocal(gameRoot, it);
        return 0;
    }

    /// <summary>Print the queue (for --queue-list): one line per item, greppable. The status field keeps its ASCII raw value so scripts can judge it.</summary>
    public static void PrintList(string gameRoot)
    {
        Paths.Log(L("[队列] 队列文件：{0}", QueuePath(gameRoot)));
        var items = List(gameRoot);
        if (items.Count == 0)
        {
            Paths.Log(L("[队列] 队列为空"));
            return;
        }
        Paths.Log(L("[队列] 序号 | id | mod | 名称 | 状态 | 文件 | 体积 | 已下载 | 说明"));
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            Paths.Log(L("[队列] {0} | {1} | {2} | {3} | {4} | {5} | {6} KB | {7} KB | {8}",
                i + 1, it.Id, it.ModId, GbBrowse.OneLine(it.ModName), it.State, LocalName(it),
                it.Size / 1024, it.Got / 1024, GbBrowse.OneLine(it.Error)));
        }
        Paths.Log(L("[队列] 共 {0} 项", items.Count));
    }

    /// <summary>Whether the local file is already reusable: the path exists, it is a file, and the size matches (when the server size is 0 only non-empty is required).</summary>
    private static bool HasLocalFile(Item it)
    {
        if (string.IsNullOrWhiteSpace(it.LocalPath)) return false;
        try
        {
            var fi = new FileInfo(it.LocalPath);
            if (!fi.Exists) return false;
            return it.Size > 0 ? fi.Length == it.Size : fi.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Query the GameBanana file table once and fill in Url/FileName/FileId/Size.
    /// Waiting synchronously on async: the CLI is a single-threaded linear flow, converting the whole chain to async for it is not worth it.
    /// Returns true = a usable download URL was obtained.</summary>
    private static bool Resolve(Item it)
    {
        try
        {
            var files = GameBanana.GetFilesAsync(it.ModId, it.Kind).GetAwaiter().GetResult();
            if (files.Count == 0) return false;
            GbFile? pick = null;
            if (it.FileId is > 0)
            {
                foreach (var f in files) if (f.Id == it.FileId.Value) { pick = f; break; }
                if (pick == null) Paths.Log(L("[队列] 指定的文件 id 不存在，改用第一个文件：{0}", it.FileId.Value));
            }
            pick ??= files[0];
            it.FileId = pick.Id;
            if (string.IsNullOrWhiteSpace(it.FileName)) it.FileName = GbBrowse.SafeFileName(pick.FileName);
            it.Url = pick.DownloadUrl ?? "";
            if (pick.Size > 0) it.Size = pick.Size;
            return !string.IsNullOrWhiteSpace(it.Url);
        }
        catch (Exception ex)
        {
            Paths.Log(L("[队列] 解析下载地址失败：mod {0}（{1}）", it.ModId, ex.Message));
            return false;
        }
    }

    /// <summary>Delete only files under the dl root. The queue file may have been hand-edited, so LocalPath is untrusted input;
    /// out-of-bounds paths are always refused (this module's delete permission ends at its own root).</summary>
    private static void DeleteLocal(string gameRoot, Item it)
    {
        if (string.IsNullOrWhiteSpace(it.LocalPath)) return;
        var root = Path.GetFullPath(Paths.DownloadsRoot(gameRoot));
        string full;
        try
        {
            full = Path.GetFullPath(it.LocalPath);
        }
        catch
        {
            return;
        }
        var cmp = Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, cmp))
        {
            Paths.Log(L("[队列] 拒绝删除根目录之外的文件：{0}", full));
            return;
        }
        try
        {
            if (File.Exists(full))
            {
                File.Delete(full);
                Paths.Log(L("[队列] 已删除文件：{0}", full));
            }
        }
        catch (Exception ex)
        {
            Paths.Log(L("[队列] 删除文件失败：{0}（{1}）", full, ex.Message));
        }
    }

    /// <summary>Generate an entry id: gb-modId-fileId-timestamp, with -2/-3 suffixes on collision.
    /// ASCII letters, digits and hyphens only: the id goes into command-line arguments, so no spaces or path separators.</summary>
    private static string NewId(List<Item> items, int modId, int? fileId)
    {
        var basis = "gb-" + modId + "-" + (fileId ?? 0) + "-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        var id = basis;
        var n = 1;
        while (items.Exists(x => string.Equals(x.Id, id, StringComparison.Ordinal)))
        {
            n++;
            id = basis + "-" + n;
        }
        return id;
    }

    /// <summary>Local file name for display: prefer the last segment of the local path, fall back to FileName.</summary>
    private static string LocalName(Item it)
    {
        var n = string.IsNullOrEmpty(it.LocalPath) ? it.FileName : Path.GetFileName(it.LocalPath);
        return GbBrowse.OneLine(n);
    }

    /// <summary>Display name: the queue file may have been hand-edited to a null modName, so always go through here to avoid a null reference.</summary>
    private static string NameOf(Item it) => string.IsNullOrWhiteSpace(it.ModName) ? L("未命名的 mod") : it.ModName;

    /// <summary>Timestamp format: local time yyyy-MM-ddTHH:mm:ss (obvious at a glance in the queue file, no UTC time-zone pitfalls).</summary>
    private static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
}
