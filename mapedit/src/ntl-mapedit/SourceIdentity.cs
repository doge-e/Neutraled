using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NtlMapEdit;

/// <summary>
/// 自测程序集的**内容**身份：把 mapedit/src/ntl-mapedit 下的源码清单（相对路径 + 字节数 + SHA-256）
/// 汇总成一个清单，再对清单本身取哈希。构建时由 csproj 的内联 MSBuild 任务生成同样的清单并编译进
/// ntl-mapedit.dll（<c>SourceIdentityInfo</c>），运行时在这里重算并比较 ⇒ 源码内容变了就拒绝运行自测，
/// 只改 mtime / 只是重新检出（行尾差异）不会误报。
///
/// 与时间戳判据的分工：mtime 只能说明「文件被动过」，内容哈希才能说明「代码真的不一样」。
/// 行尾统一归一成 LF：C# 源码的行尾不影响语义，这样 git autocrlf 与不同检出方式不会造成误报。
/// </summary>
public static class SourceIdentity
{
    /// <summary>清单格式版本。算法或覆盖范围一改就必须换这个名字，避免旧 dll 的清单被当成同一代身份。</summary>
    public const string Algorithm = "manifest-sha256-v1";

    /// <summary>参与身份计算的源码目录（相对仓库根，正斜杠）。</summary>
    public const string ProjectRelDir = "mapedit/src/ntl-mapedit";

    /// <summary>清单里的一行：相对路径 | 字节数 | SHA-256(hex, uppercase)。</summary>
    public sealed record FileEntry(string RelPath, long Size, string Sha256)
    {
        public string ToManifestLine() =>
            RelPath + "|" + Size.ToString(CultureInfo.InvariantCulture) + "|" + Sha256;
    }

    /// <summary>一次采集的结果：根目录、文件清单、清单文本、清单哈希。</summary>
    public sealed record ContentIdentity(
        string Root,
        IReadOnlyList<FileEntry> Files,
        string Manifest,
        string Hash)
    {
        public int FileCount => Files.Count;
    }

    /// <summary>内容身份的比较结论。</summary>
    public enum ContentState
    {
        /// <summary>源码内容与内嵌清单完全一致。</summary>
        Match,
        /// <summary>源码内容与内嵌清单不一致（改了代码 / 换了程序集）。</summary>
        Mismatch,
        /// <summary>程序集里没有内嵌清单（旧构建，或构建时生成步骤没跑）。</summary>
        NoEmbedded,
        /// <summary>找不到源码树（从仓库外运行），按既有策略降级放行。</summary>
        NoSourceTree,
    }

    /// <summary>这批扩展名才算构建输入。只有 .cs 与 .csproj 会影响 ntl-mapedit.dll 的内容。</summary>
    public static bool IsSourceFile(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return false;
        if (!(relPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
              relPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))) return false;
        return !IsExcluded(relPath);
    }

    /// <summary>bin/ 与 obj/ 是构建产物，不能参与身份计算（它们是结果，不是输入）。</summary>
    public static bool IsExcluded(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return true;
        var p = relPath.Replace('\\', '/');
        return p.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>源码目录的绝对路径（不检查是否存在）。</summary>
    public static string ProjectDir(string repoRoot) =>
        Path.Combine(repoRoot, "mapedit", "src", "ntl-mapedit");

    /// <summary>
    /// 采集源码身份。源码目录不存在时返回 null（= 没有源码树，不是「空清单」）。
    /// 排序用 Ordinal：清单顺序必须与平台/区域设置无关，否则同一份源码会算出不同哈希。
    /// </summary>
    public static ContentIdentity? Capture(string repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot)) return null;
        var dir = ProjectDir(repoRoot);
        if (!Directory.Exists(dir)) return null;
        var files = new List<FileEntry>();
        foreach (var abs in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir, abs).Replace('\\', '/');
            if (!IsSourceFile(rel)) continue;
            var bytes = File.ReadAllBytes(abs);
            var norm = NormalizeNewlines(bytes);
            files.Add(new FileEntry(rel, norm.LongLength, Sha256Hex(norm)));
        }
        files.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
        var manifest = BuildManifest(files);
        return new ContentIdentity(Path.GetFullPath(dir), files, manifest, HashManifest(manifest));
    }

    /// <summary>把已排序的文件清单拼成清单文本（每行末尾 \n，与构建时的生成规则一致）。</summary>
    public static string BuildManifest(IEnumerable<FileEntry> files)
    {
        var sb = new StringBuilder();
        foreach (var f in files) sb.Append(f.ToManifestLine()).Append('\n');
        return sb.ToString();
    }

    /// <summary>清单哈希 = SHA-256(UTF-8(清单文本))。</summary>
    public static string HashManifest(string manifest) =>
        Sha256Hex(new UTF8Encoding(false).GetBytes(manifest ?? string.Empty));

    /// <summary>
    /// 行尾归一：CRLF 与孤立 CR 都变成 LF。按字节做是安全的——UTF-8 的多字节序列里不会出现 0x0D/0x0A。
    /// 这样 git autocrlf、编辑器换行风格、检出方式都不会被当成「源码变了」。
    /// </summary>
    public static byte[] NormalizeNewlines(byte[] raw)
    {
        if (raw == null || raw.Length == 0) return raw ?? Array.Empty<byte>();
        var outp = new byte[raw.Length];
        int n = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            var b = raw[i];
            if (b == 0x0D)
            {
                outp[n++] = 0x0A;
                if (i + 1 < raw.Length && raw[i + 1] == 0x0A) i++;
            }
            else outp[n++] = b;
        }
        if (n == outp.Length) return outp;
        var trim = new byte[n];
        Array.Copy(outp, trim, n);
        return trim;
    }

    public static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        var h = sha.ComputeHash(data ?? Array.Empty<byte>());
        return BitConverter.ToString(h).Replace("-", string.Empty);
    }

    public static string Sha256File(string path)
    {
        try { return File.Exists(path) ? Sha256Hex(File.ReadAllBytes(path)) : string.Empty; }
        catch { return string.Empty; }
    }

    /// <summary>解析清单文本。任何一行格式不对都算解析失败（宁可拒绝，也不静默接受半个清单）。</summary>
    public static bool TryParseManifest(string? manifest, out List<FileEntry> entries, out string error)
    {
        entries = new List<FileEntry>();
        error = string.Empty;
        if (string.IsNullOrEmpty(manifest)) { error = "清单为空"; return false; }
        var lines = manifest.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            var parts = line.Split('|');
            if (parts.Length != 3) { error = "行格式不对: " + line; return false; }
            if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
            { error = "字节数不是整数: " + line; return false; }
            var hash = parts[2].Trim();
            if (hash.Length != 64) { error = "SHA-256 长度不对: " + line; return false; }
            entries.Add(new FileEntry(parts[0], size, hash.ToUpperInvariant()));
        }
        if (entries.Count == 0) { error = "清单里没有任何文件"; return false; }
        return true;
    }

    /// <summary>
    /// 比较内嵌清单与当前源码。返回结论，并把差异（changed/added/removed，最多 limit 条）写进 diffs。
    /// </summary>
    public static ContentState Compare(
        string? embeddedHash,
        string? embeddedManifest,
        ContentIdentity? current,
        out string detail,
        out IReadOnlyList<string> diffs,
        int limit = 20)
    {
        var list = new List<string>();
        diffs = list;
        if (current == null)
        {
            detail = "从 " + ProjectRelDir + " 上溯没找到源码树，无法比较内容身份";
            return ContentState.NoSourceTree;
        }
        if (string.IsNullOrWhiteSpace(embeddedHash) || string.IsNullOrWhiteSpace(embeddedManifest))
        {
            detail = "程序集里没有内嵌源码清单（构建时生成步骤未生效）";
            return ContentState.NoEmbedded;
        }
        if (string.Equals(embeddedHash, current.Hash, StringComparison.OrdinalIgnoreCase))
        {
            detail = "源码内容与程序集内嵌清单一致（" + current.FileCount.ToString(CultureInfo.InvariantCulture) + " 个文件）";
            return ContentState.Match;
        }

        if (!TryParseManifest(embeddedManifest, out var embedded, out var perr))
        {
            detail = "内嵌清单无法解析（" + perr + "），无法定位差异";
            return ContentState.Mismatch;
        }
        var oldMap = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (var f in embedded) oldMap[f.RelPath] = f;
        var newMap = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (var f in current.Files) newMap[f.RelPath] = f;
        foreach (var pair in newMap.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (list.Count >= limit) break;
            if (!oldMap.TryGetValue(pair.Key, out var old))
                list.Add("added: " + pair.Key);
            else if (!string.Equals(old.Sha256, pair.Value.Sha256, StringComparison.OrdinalIgnoreCase))
                list.Add("changed: " + pair.Key + "（" + old.Size + " → " + pair.Value.Size + " 字节）");
        }
        foreach (var old in oldMap.Values.OrderBy(v => v.RelPath, StringComparer.Ordinal))
        {
            if (list.Count >= limit) break;
            if (!newMap.ContainsKey(old.RelPath)) list.Add("removed: " + old.RelPath);
        }
        detail = "源码内容与程序集内嵌清单不一致：清单 " + embeddedHash + " → " + current.Hash
            + "，差异 " + list.Count.ToString(CultureInfo.InvariantCulture) + " 处";
        return ContentState.Mismatch;
    }

    /// <summary>一句话词（日志里当枚举值用）。</summary>
    public static string StateWord(ContentState state) => state switch
    {
        ContentState.Match => "content-match",
        ContentState.Mismatch => "content-mismatch",
        ContentState.NoEmbedded => "no-embedded",
        _ => "no-source-tree",
    };
}