using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// GameBanana browsing / one-click install (feat-gb): search → inspect the file table → download → hand off to the importer.
/// All HTTP details are reused from GameBanana.cs (SearchAsync / GetFilesAsync / DownloadAsync / DownloadWithCurl);
/// this file neither creates its own HttpClient nor parses any HTTP response.
///
/// Lessons measured on real runs (2026-09, local Windows):
///   · HttpClient talking directly to gamebanana's CDN often stalls after tens of MB, while curl through the system proxy is more stable, so the download order is fixed to
///     "curl first → DownloadAsync as fallback"; DownloadWithCurl already returns false directly on non-Windows,
///     and checking Platform.IsWindows here once more saves a pointless thread and retry.
///   · DownloadWithCurl has no progress callback, so the only option is to poll the target file's size while waiting (see CurlWithProgress),
///     otherwise the curl branch stays silent for hundreds of MB and users think it hung.
///   · DownloadUrl's size field is occasionally 0; when expectedSize is ≤ 0 no size check is performed at all (the
///     "unknown size counts as success" decision in GameBanana.DownloadWithCurl must be blocked on the fallback branch, or a half file is taken as a completed download).
///   · "Import" is implemented in Program.cs and this file cannot reference Program, so a Func slot (ImportHook) is left open:
///     when nothing is injected it only prints a hint and returns 2, never unpacking or moving files on its own.
///   · Every file name coming from arguments/API/JSON is untrusted input: all go through SafeFileName to strip the directory part and illegal characters,
///     otherwise a single ../ lets a download write outside the dl directory.
/// </summary>
public static class GbBrowse
{
    /// <summary>Importer slot: injected by Program.cs at startup, pointing at the implementation that "installs a downloaded package into mods".
    /// Parameters are (gameRoot, filePath, chapter, force) in that order; return code 0 = success, non-zero = failure (passed through to the CLI as-is).
    /// Kept nullable: when not injected, Install prints a hint and returns 2 instead of making this file depend on Program at compile time.</summary>
    public static Func<string, string, string?, bool, int>? ImportHook;

    /// <summary>Search GameBanana and print a grep-friendly one-line-per-entry list.
    /// Returns 0 = success (zero results also count as success), 1 = network/parse failure, 3 = invalid argument.</summary>
    public static async Task<int> Search(string gameRoot, string query, int perPage = 15)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            Paths.Log(L("[GB] 搜索关键字为空"));
            return 3;
        }
        if (perPage <= 0) perPage = 15;
        try
        {
            Paths.Log(L("[GB] 搜索「{0}」（每页 {1} 条）", query, perPage));
            var results = await GameBanana.SearchAsync(query, perPage);
            // The blacklist is handled by Blacklist.cs (feat-bl): matching entries are removed in place; returns how many were filtered out
            var blocked = Blacklist.FilterOut(gameRoot, results);
            if (blocked > 0) Paths.Log(L("[GB] 黑名单已过滤 {0} 条", blocked));
            if (results.Count == 0)
            {
                Paths.Log(L("[GB] 没有搜索结果"));
                return 0;
            }
            Paths.Log(L("[GB] 序号 | id | 名称 | 作者 | 下载量 | 更新时间"));
            for (var i = 0; i < results.Count; i++)
            {
                var r = results[i];
                Paths.Log(L("[GB] {0} | {1} | {2} | {3} | {4} | {5}",
                    i + 1, r.Id, OneLine(r.Name), OneLine(r.Author), r.DownloadCount, OneLine(r.Updated)));
            }
            Paths.Log(L("[GB] 共 {0} 条结果", results.Count));
            return 0;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[GB] 搜索失败: {0}", ex.Message));
            return 1;
        }
    }

    /// <summary>List the file table of a mod (look at this first when you want to install a specific file by fileId).
    /// Returns 0 = success, 1 = network/parse failure, 3 = invalid modId or type.</summary>
    public static async Task<int> Files(string gameRoot, int modId, string type = "Mod")
    {
        if (modId <= 0)
        {
            Paths.Log(L("[GB] mod id 非法：{0}", modId));
            return 3;
        }
        var t = string.IsNullOrWhiteSpace(type) ? "Mod" : type.Trim();
        if (!IsValidType(t))
        {
            Paths.Log(L("[GB] 类型名非法：{0}（只允许字母，最长 16 位）", t));
            return 3;
        }
        try
        {
            var files = await GameBanana.GetFilesAsync(modId, t);
            if (files.Count == 0)
            {
                Paths.Log(L("[GB] mod {0} 没有文件", modId));
                return 0;
            }
            Paths.Log(L("[GB] mod {0}（类型 {1}）共 {2} 个文件", modId, t, files.Count));
            Paths.Log(L("[GB] 序号 | 文件 id | 文件名 | 体积 | 说明"));
            for (var i = 0; i < files.Count; i++)
            {
                var f = files[i];
                Paths.Log(L("[GB] {0} | {1} | {2} | {3} KB | {4}",
                    i + 1, f.Id, OneLine(f.FileName), f.Size / 1024, OneLine(f.Description)));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[GB] 取文件表失败: {0}", ex.Message));
            return 1;
        }
    }

    /// <summary>One-click install: fetch the file table → pick the target file (by fileId, else the first) → download into Neutraled/dl →
    /// call ImportHook(gameRoot, filePath, chapter, force) to import.
    /// Returns 0 = install succeeded, 1 = network/IO failure, 2 = ImportHook not injected (file downloaded but not installed),
    /// 3 = invalid argument or the specified file does not exist, anything else = ImportHook's own failure code (passed through as-is).</summary>
    public static async Task<int> Install(string gameRoot, int modId, string? type = null, int? fileId = null, string? chapter = null, bool force = false)
    {
        if (modId <= 0)
        {
            Paths.Log(L("[GB] mod id 非法：{0}", modId));
            return 3;
        }
        if (fileId is <= 0)
        {
            Paths.Log(L("[GB] 文件 id 非法：{0}", fileId));
            return 3;
        }
        var t = string.IsNullOrWhiteSpace(type) ? "Mod" : type!.Trim();
        if (!IsValidType(t))
        {
            Paths.Log(L("[GB] 类型名非法：{0}（只允许字母，最长 16 位）", t));
            return 3;
        }
        try
        {
            Paths.Log(L("[GB] 一键安装：mod {0}（类型 {1}）", modId, t));
            if (!string.IsNullOrWhiteSpace(chapter)) Paths.Log(L("[GB] 目标章节：{0}", chapter));
            var files = await GameBanana.GetFilesAsync(modId, t);
            if (files.Count == 0)
            {
                Paths.Log(L("[GB] mod {0} 没有可下载的文件", modId));
                return 3;
            }
            GbFile? pick = null;
            if (fileId is > 0)
            {
                foreach (var f in files) if (f.Id == fileId.Value) { pick = f; break; }
                if (pick == null)
                {
                    Paths.Log(L("[GB] mod {0} 的文件表里没有文件 id {1}", modId, fileId.Value));
                    Paths.Log(L("[GB] 可选的文件 id：{0}", string.Join(", ", files.Select(f => f.Id))));
                    return 3;
                }
            }
            else
            {
                pick = files[0];
            }
            if (string.IsNullOrWhiteSpace(pick.DownloadUrl))
            {
                Paths.Log(L("[GB] 文件 {0} 没有下载地址", pick.Id));
                return 3;
            }
            Paths.Log(L("[GB] 选中文件：{0}（id {1}，{2} KB）", OneLine(pick.FileName), pick.Id, pick.Size / 1024));
            var outPath = DownloadPathFor(gameRoot, modId, pick.Id, pick.FileName);
            var got = await FetchAsync(pick.DownloadUrl, outPath, pick.Size);
            if (got < 0) return 1;
            if (ImportHook == null)
            {
                Paths.Log(L("[GB] 未注入导入器（ImportHook），文件已下载但未安装：{0}", outPath));
                Paths.Log(L("[GB] 请让 Program.cs 启动时给 GbBrowse.ImportHook 赋值，或手工导入上面的文件"));
                return 2;
            }
            var code = ImportHook(gameRoot, outPath, chapter, force);
            if (code != 0)
            {
                Paths.Log(L("[GB] 导入失败（返回码 {0}）：{1}", code, outPath));
                return code;
            }
            Paths.Log(L("[GB] 安装完成：mod {0} → {1}", modId, outPath));
            return 0;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[GB] 安装失败: {0}", ex.Message));
            return 1;
        }
    }

    /// <summary>Batch one-click install: run Install one by one, a single failure does not abort, and the first failure code is recorded.
    /// Returns 0 = all succeeded, otherwise the return code of the first failure (1/2/3 or ImportHook's code).</summary>
    public static async Task<int> InstallBatch(string gameRoot, List<int> modIds, string? chapter = null, bool force = false)
    {
        if (modIds == null || modIds.Count == 0)
        {
            Paths.Log(L("[GB] 批量安装：没有指定 mod id"));
            return 0;
        }
        Paths.Log(L("[GB] 批量安装：{0} 个 mod", modIds.Count));
        var ok = 0;
        var fail = 0;
        var first = 0;
        foreach (var id in modIds)
        {
            var code = await Install(gameRoot, id, null, null, chapter, force);
            if (code == 0) ok++;
            else
            {
                fail++;
                if (first == 0) first = code;
            }
        }
        Paths.Log(L("[GB] 批量安装结束：成功 {0} / 失败 {1}", ok, fail));
        return fail == 0 ? 0 : (first != 0 ? first : 1);
    }

    /// <summary>Download a file to outPath: curl first + HttpClient fallback + one progress line per 10% + idempotent reuse.
    /// Returns the number of bytes actually obtained, -1 on failure. DownloadQueue reuses this single implementation so the queue does not grow a second, diverging download path.</summary>
    internal static async Task<long> FetchAsync(string url, string outPath, long expectedSize)
    {
        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Idempotent: if the file already exists with a matching size, reuse it directly — rerunning --gb-install / --queue-run will not re-pull hundreds of MB
        if (expectedSize > 0 && File.Exists(outPath))
        {
            var len = new FileInfo(outPath).Length;
            if (len == expectedSize)
            {
                Paths.Log(L("[下载] 已存在且体积相符，跳过下载：{0}（{1} KB）", Path.GetFileName(outPath), len / 1024));
                return len;
            }
        }
        Paths.Log(L("[下载] 开始下载：{0}", Path.GetFileName(outPath)));
        var viaCurl = false;
        if (Platform.IsWindows) viaCurl = await Task.Run(() => CurlWithProgress(url, outPath, expectedSize));
        if (viaCurl)
        {
            var gotCurl = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
            if (expectedSize > 0 && gotCurl != expectedSize)
            {
                Paths.Log(L("[下载] 体积不符：期望 {0} KB，实际 {1} KB", expectedSize / 1024, gotCurl / 1024));
                return -1;
            }
            // curl reported success but the file is empty/absent: better to treat it as a failed download than hand a 0-byte package to the importer
            if (gotCurl <= 0)
            {
                Paths.Log(L("[下载] 失败：{0}", Path.GetFileName(outPath)));
                return -1;
            }
            Paths.Log(L("[下载] 完成：{0}（{1} KB）", Path.GetFileName(outPath), gotCurl / 1024));
            return gotCurl;
        }
        // curl unavailable (non-Windows or failed) → fall back to HttpClient streaming download
        try
        {
            var total = expectedSize;
            long last = -1;
            await GameBanana.DownloadAsync(url, outPath, (read, tot) =>
            {
                if (tot > 0) total = tot;
                if (total <= 0) return;
                var pct = (int)(read * 100 / total);
                if (pct / 10 > last / 10)
                {
                    last = pct;
                    Paths.Log(L("[下载] {0}% ({1}/{2} KB)", pct, read / 1024, total / 1024));
                }
            });
            var size = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
            if (expectedSize > 0 && size != expectedSize)
            {
                Paths.Log(L("[下载] 体积不符：期望 {0} KB，实际 {1} KB", expectedSize / 1024, size / 1024));
                return -1;
            }
            if (size <= 0)
            {
                Paths.Log(L("[下载] 失败：{0}", Path.GetFileName(outPath)));
                return -1;
            }
            Paths.Log(L("[下载] 完成：{0}（{1} KB）", Path.GetFileName(outPath), size / 1024));
            return size;
        }
        catch (Exception ex)
        {
            Paths.Log(L("[下载] 失败：{0}", ex.Message));
            return -1;
        }
    }

    /// <summary>Run a curl download, polling the target file's size while waiting and printing one progress line per 10% step
    /// (curl itself provides no progress callback; curl writes straight to the target file with -o, so the size is the progress).
    /// Returns false = curl unavailable or failed; the caller should fall back to GameBanana.DownloadAsync.</summary>
    private static bool CurlWithProgress(string url, string outPath, long expectedSize)
    {
        try
        {
            var task = Task.Run(() => GameBanana.DownloadWithCurl(url, outPath, expectedSize, s => Paths.Log(s)));
            var last = 0;
            while (!task.IsCompleted)
            {
                DumpProgress(outPath, expectedSize, ref last);
                Thread.Sleep(400);
            }
            DumpProgress(outPath, expectedSize, ref last);
            return task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Paths.Log(L("[下载] curl 调用异常，回退到 HTTP 下载：{0}", ex.Message));
            return false;
        }
    }

    /// <summary>Print progress from the target file's current size: only one line per newly crossed 10% step, to avoid flooding.</summary>
    private static void DumpProgress(string path, long expectedSize, ref int last)
    {
        if (expectedSize <= 0) return;
        long got;
        try
        {
            got = File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return;
        }
        var pct = (int)Math.Min(100, got * 100 / expectedSize);
        if (pct / 10 <= last) return;
        last = pct / 10;
        Paths.Log(L("[下载] {0}% ({1}/{2} KB)", pct, got / 1024, expectedSize / 1024));
    }

    /// <summary>Download output path: game root/Neutraled/dl/modId-fileId-original file name.
    /// Every file name goes through SafeFileName, so a ../ from the API or arguments can never write outside dl.</summary>
    internal static string DownloadPathFor(string gameRoot, int modId, int? fileId, string? fileName)
    {
        var dir = Paths.DownloadsRoot(gameRoot);
        Directory.CreateDirectory(dir);
        var name = SafeFileName(fileName);
        if (name.Length == 0) name = "download.bin";
        var prefix = modId + "-" + (fileId.HasValue ? fileId.Value.ToString() : "0") + "-";
        return Path.Combine(dir, SafeFileName(prefix + name));
    }

    /// <summary>Sanitize a file name from any source into a safe one: first strip the directory part (both \ and / count as separators),
    /// then keep only letters, digits and . _ - ( ) space +, replacing everything else with an underscore; when too long, keep the extension (the importer relies on it to tell the package type).</summary>
    internal static string SafeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Replace('\\', '/');
        var slash = s.LastIndexOf('/');
        if (slash >= 0) s = s[(slash + 1)..];
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-' || c == '(' || c == ')' || c == ' ' || c == '+') sb.Append(c);
            else sb.Append('_');
        }
        var name = sb.ToString().Trim().TrimStart('.');
        if (name.Length > 120)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > 16) ext = "";
            var keep = 120 - ext.Length;
            name = keep > 0 ? name[..keep] + ext : name[..120];
        }
        return name;
    }

    /// <summary>GameBanana's type name is spliced directly into the API path (apiv11/type/modId/ProfilePage),
    /// so only pure letters up to 16 characters are allowed — which also blocks ../ and query-string injection.</summary>
    internal static bool IsValidType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return false;
        var t = type.Trim();
        if (t.Length is 0 or > 16) return false;
        foreach (var c in t)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
        }
        return true;
    }

    /// <summary>Flatten newlines in the description field into spaces and replace the vertical-bar separator with a slash:
    /// the output is grep-friendly "one entry per line, columns separated by |" text, so a newline or | inside a field would scramble the columns.</summary>
    internal static string OneLine(string? s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("\r", " ").Replace("\n", " ").Replace(" | ", " / ").Trim();
}
