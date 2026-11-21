using System.IO;

namespace NtlMapEdit;

/// <summary>
/// 原版代码树的「来源身份」：这份反编译结果是哪个 data.win 导出来的、导出时它多大 / 什么时候改的。
///
/// 为什么需要：dump-code 的输出目录按章复用（%APPDATA%\Neutraled\mapedit\vanilla\ch&lt;N&gt;），
/// 只要 index.tsv 还在就被当成「已导出」。但用户每次部署都会重写 data.win（mod 脚本、资源索引全变），
/// 树里还是上一次的旧代码，而界面上没有任何提示 —— 拿旧代码对照原版行为、或照抄旧索引，都是静默出错。
/// 所以 dump-code 在 summary.txt 里写来源身份，MER 打开树时比对，过期就明确告警并提示重导。
/// </summary>
public sealed record VanillaSourceInfo(string SourcePath, long Length, long MtimeUtcTicks, string? Sha1,
    string? ChangedDuringExport = null);

/// <summary>原版代码树相对当前 data.win 的新鲜度。</summary>
public enum VanillaFreshness
{
    /// <summary>来源一致、大小与修改时间都没变。</summary>
    Fresh,
    /// <summary>来源变了 / 大小变了 / 修改时间变了 —— 树里的代码不是当前 data.win 的。</summary>
    Stale,
    /// <summary>
    /// 导出记录自己说「导出过程中 data.win 变过」，或这个标记读不懂 ——
    /// 树里可能混了两个版本，即使当前文件的大小/时间都对得上也不能当 Fresh。
    /// </summary>
    Suspect,
    /// <summary>读不到导出记录（旧版本导出的树），无法判断。</summary>
    Unknown,
}

/// <summary>读 / 比较 dump-code 写在 summary.txt 里的来源身份（纯逻辑，无 GUI 依赖，自测可覆盖）。</summary>
public static class VanillaSource
{
    /// <summary>dump-code 的汇总文件（已存在，来源身份作为额外几行追加进去，不新增文件）。</summary>
    public const string FileName = "summary.txt";

    public const string KeySource = "source";
    public const string KeyLength = "sourceLength";
    public const string KeyMtime = "sourceMtimeUtcTicks";
    public const string KeySha1 = "sourceSha1";
    /// <summary>导出期间源文件被改过（例如同时在部署）—— 结果的代码可能不是同一个版本的 data.win。</summary>
    public const string KeyChangedDuringExport = "sourceChangedDuringExport";

    /// <summary>读导出记录；summary.txt 不存在或缺关键字段都返回 null（= 无法判断）。</summary>
    public static VanillaSourceInfo? Read(string? vanillaDir)
    {
        if (string.IsNullOrWhiteSpace(vanillaDir)) return null;
        string path;
        try { path = Path.Combine(vanillaDir!, FileName); } catch { return null; }
        if (!File.Exists(path)) return null;

        string? src = null, sha = null, changed = null;
        long len = -1, ticks = -1;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                int i = line.IndexOf('\t');
                if (i <= 0) continue;
                var k = line.Substring(0, i);
                var v = line.Substring(i + 1).Trim();
                if (k == KeySource) src = v;
                else if (k == KeyLength) long.TryParse(v, out len);
                else if (k == KeyMtime) long.TryParse(v, out ticks);
                else if (k == KeySha1) sha = string.IsNullOrEmpty(v) ? null : v;
                else if (k == KeyChangedDuringExport) changed = v;
            }
        }
        catch { return null; }

        if (string.IsNullOrEmpty(src) || len < 0 || ticks < 0) return null;
        return new VanillaSourceInfo(src!, len, ticks, sha, changed);
    }

    /// <summary>
    /// 比较导出记录与当前 data.win。reason 是给人看的一句中文说明（Fresh 时为空）。
    /// 判据用「大小 + 修改时间」而不是重算哈希：打开 MER 时不该为 68 MB 的 data.win 多花一次全量读盘。
    /// </summary>
    public static VanillaFreshness Compare(VanillaSourceInfo? info, string? dataPath, out string reason)
    {
        if (info == null)
        {
            reason = "没有导出记录（旧版本导出的树），无法判断是不是当前 data.win";
            return VanillaFreshness.Unknown;
        }
        // 导出记录自己说「导出期间源被改过」时，无论当前文件长什么样都不能算 Fresh：
        // 树里可能是两个版本的混合。标记读不懂时同样按不确定处理（保守），不静默放行。
        var changed = ParseChangedMarker(info.ChangedDuringExport);
        if (changed == true)
        {
            reason = "导出期间 data.win 被改过（sourceChangedDuringExport=yes），这棵树可能混了两个版本";
            return VanillaFreshness.Suspect;
        }
        if (changed == null)
        {
            reason = "导出记录里的 sourceChangedDuringExport 读不懂（" + DescribeMarker(info.ChangedDuringExport)
                     + "），按「不确定」处理，不当成没变过";
            return VanillaFreshness.Suspect;
        }

        if (string.IsNullOrWhiteSpace(dataPath))
        {
            reason = "当前没有打开 data.win";
            return VanillaFreshness.Unknown;
        }

        FileInfo cur;
        try { cur = new FileInfo(dataPath!); } catch (Exception ex) { reason = "读不到当前 data.win：" + ex.Message; return VanillaFreshness.Unknown; }
        if (!cur.Exists) { reason = "当前 data.win 已经不在：" + dataPath; return VanillaFreshness.Unknown; }

        if (!SamePath(info.SourcePath, dataPath!))
        {
            reason = "这份树导出自 " + info.SourcePath + "，当前打开的是 " + dataPath;
            return VanillaFreshness.Stale;
        }
        if (cur.Length != info.Length)
        {
            reason = "data.win 在导出后被改过：大小 " + info.Length + " → " + cur.Length;
            return VanillaFreshness.Stale;
        }
        if (cur.LastWriteTimeUtc.Ticks != info.MtimeUtcTicks)
        {
            reason = "data.win 在导出后被改过：修改时间 " + FormatTicks(info.MtimeUtcTicks) + " → " + FormatTicks(cur.LastWriteTimeUtc.Ticks);
            return VanillaFreshness.Stale;
        }

        reason = "";
        return VanillaFreshness.Fresh;
    }

    /// <summary>
    /// 解析 sourceChangedDuringExport。字段整个缺失（旧版导出）返回 false ——
    /// 任务 13 的树就是这种，不能因为多了一个字段就让它们全变成告警。
    /// 明确变过返回 true；空值 / 拼错等读不懂的情况返回 null，交给调用方按「不确定」保守处理。
    /// </summary>
    private static bool? ParseChangedMarker(string? raw)
    {
        if (raw == null) return false;
        var v = raw.Trim().ToLowerInvariant();
        if (v.Length == 0) return null;
        if (v == "yes" || v == "true" || v == "1") return true;
        if (v == "no" || v == "false" || v == "0") return false;
        return null;
    }

    /// <summary>把读不懂的标记回引给用户看（空值直接说「空值」，避免出现一对空引号）。</summary>
    private static string DescribeMarker(string? raw)
    {
        var v = (raw ?? "").Trim();
        return v.Length == 0 ? "空值" : "「" + v + "」";
    }

    /// <summary>两个路径是否指向同一个文件（大小写、正/反斜杠、相对路径都不计较；失败就按字面比）。</summary>
    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        return string.Equals(Normalize(a!), Normalize(b!), StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\', '/'); }
        catch { return p.Trim().TrimEnd('\\', '/'); }
    }

    private static string FormatTicks(long ticks)
    {
        try { return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"); }
        catch { return ticks.ToString(); }
    }
}
