using System.IO;

namespace NtlMapEdit;

/// <summary>
/// "Source identity" of the vanilla code tree: which data.win this decompiled result came from, and how large / how recently modified it was at export time.
///
/// Why this is needed: dump-code's output directory is reused per chapter (%APPDATA%\Neutraled\mapedit\vanilla\ch&lt;N&gt;),
/// and as long as index.tsv exists it is treated as "already exported". But every deployment rewrites data.win (mod scripts, resource indices all change),
/// so the tree still holds the previous run's old code with no indication in the UI — comparing vanilla behavior against old code, or copying old indices, silently produces wrong results.
/// So dump-code writes the source identity into summary.txt; MER compares it when opening the tree, and on mismatch warns clearly and suggests re-exporting.
/// </summary>
public sealed record VanillaSourceInfo(string SourcePath, long Length, long MtimeUtcTicks, string? Sha1,
    string? ChangedDuringExport = null);

/// <summary>Freshness of the vanilla code tree relative to the current data.win.</summary>
public enum VanillaFreshness
{
    /// <summary>Same source; size and modification time unchanged.</summary>
    Fresh,
    /// <summary>Source changed / size changed / modification time changed — the tree's code is not from the current data.win.</summary>
    Stale,
    /// <summary>
    /// The export record itself says "data.win changed during export", or the marker cannot be read —
    /// the tree may mix two versions, so even if the current file's size/time match it must not count as Fresh.
    /// </summary>
    Suspect,
    /// <summary>Cannot read the export record (tree exported by an older version); undecidable.</summary>
    Unknown,
}

/// <summary>Reads / compares the source identity dump-code wrote into summary.txt (pure logic, no GUI dependency, covered by self-tests).</summary>
public static class VanillaSource
{
    /// <summary>dump-code's summary file (already exists; the source identity is appended as a few extra lines, no new file).</summary>
    public const string FileName = "summary.txt";

    public const string KeySource = "source";
    public const string KeyLength = "sourceLength";
    public const string KeyMtime = "sourceMtimeUtcTicks";
    public const string KeySha1 = "sourceSha1";
    /// <summary>The source file was modified during export (e.g. a deployment ran at the same time) — the resulting code may not all be from one data.win version.</summary>
    public const string KeyChangedDuringExport = "sourceChangedDuringExport";

    /// <summary>Reads the export record; returns null if summary.txt is missing or key fields are absent (= undecidable).</summary>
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
    /// Compares the export record with the current data.win. reason is a one-line Chinese explanation for humans (empty when Fresh).
    /// The test uses "size + modification time" rather than recomputing a hash: opening MER should not add a full 68 MB read of data.win.
    /// </summary>
    public static VanillaFreshness Compare(VanillaSourceInfo? info, string? dataPath, out string reason)
    {
        if (info == null)
        {
            reason = "No export record (tree exported by an older version); cannot tell whether it matches the current data.win";
            return VanillaFreshness.Unknown;
        }
        // When the export record says "source changed during export", it cannot count as Fresh no matter what the current file looks like:
        // the tree may mix two versions. An unreadable marker is likewise treated as unknown (conservative), never silently passed.
        var changed = ParseChangedMarker(info.ChangedDuringExport);
        if (changed == true)
        {
            reason = "data.win was modified during export (sourceChangedDuringExport=yes); this tree may mix two versions";
            return VanillaFreshness.Suspect;
        }
        if (changed == null)
        {
            reason = "Cannot parse sourceChangedDuringExport in the export record (" + DescribeMarker(info.ChangedDuringExport)
                     + "); treated as unknown, not as unchanged";
            return VanillaFreshness.Suspect;
        }

        if (string.IsNullOrWhiteSpace(dataPath))
        {
            reason = "No data.win is currently open";
            return VanillaFreshness.Unknown;
        }

        FileInfo cur;
        try { cur = new FileInfo(dataPath!); } catch (Exception ex) { reason = "Cannot read the current data.win: " + ex.Message; return VanillaFreshness.Unknown; }
        if (!cur.Exists) { reason = "The current data.win no longer exists: " + dataPath; return VanillaFreshness.Unknown; }

        if (!SamePath(info.SourcePath, dataPath!))
        {
            reason = "This tree was exported from " + info.SourcePath + ", but the currently open file is " + dataPath;
            return VanillaFreshness.Stale;
        }
        if (cur.Length != info.Length)
        {
            reason = "data.win was modified after export: size " + info.Length + " → " + cur.Length;
            return VanillaFreshness.Stale;
        }
        if (cur.LastWriteTimeUtc.Ticks != info.MtimeUtcTicks)
        {
            reason = "data.win was modified after export: modified time " + FormatTicks(info.MtimeUtcTicks) + " → " + FormatTicks(cur.LastWriteTimeUtc.Ticks);
            return VanillaFreshness.Stale;
        }

        reason = "";
        return VanillaFreshness.Fresh;
    }

    /// <summary>
    /// Parses sourceChangedDuringExport. Returns false when the field is entirely absent (old-version export) —
    /// task 13's tree is like this, and adding one field must not turn all of them into warnings.
    /// Returns true when it definitely changed; returns null for unreadable cases (empty / misspelled), leaving the caller to treat them conservatively as "unknown".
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

    /// <summary>Quotes an unreadable marker back to the user (an empty value is shown as "empty" to avoid a pair of empty quotes).</summary>
    private static string DescribeMarker(string? raw)
    {
        var v = (raw ?? "").Trim();
        return v.Length == 0 ? "(empty)" : "'" + v + "'";
    }

    /// <summary>Whether two paths point to the same file (case, forward/back slashes and relative paths are all ignored; on failure compare literally).</summary>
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
