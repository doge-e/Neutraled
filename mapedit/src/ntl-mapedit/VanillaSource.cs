using System.IO;
using System.Security.Cryptography;

namespace NtlMapEdit;

/// <summary>
/// "Source identity" of the vanilla code tree: which data.win this decompiled result came from, and how large / how recently modified / what content it had at export time.
///
/// Why this is needed: dump-code's output directory is reused per chapter (%APPDATA%\Neutraled\mapedit\vanilla\ch&lt;N&gt;),
/// and as long as index.tsv exists it is treated as "already exported". But every deployment rewrites data.win (mod scripts, resource indices all change),
/// so the tree still holds the previous run's old code with no indication in the UI — comparing vanilla behavior against old code, or copying old indices, silently produces wrong results.
/// So dump-code writes the source identity into summary.txt; MER compares it when opening the tree, and on mismatch warns clearly and suggests re-exporting.
///
/// Since task 15 the record's SHA-1 is used for a real content check: size and modification time alone cannot notice
/// "the file was rewritten in place with the same size and the timestamp restored", which is exactly what a deployment tool may do.
/// </summary>
public sealed record VanillaSourceInfo(string SourcePath, long Length, long MtimeUtcTicks, string? Sha1,
    string? ChangedDuringExport = null)
{
    /// <summary>
    /// Size and modification time were recorded (tree exported by task 13 or later). Exports from before that only wrote "source",
    /// so both fields are -1 here — that is "unknown", never "the file shrank to -1 and is therefore stale".
    /// </summary>
    public bool HasStat => Length >= 0 && MtimeUtcTicks >= 0;

    /// <summary>The record carries a usable SHA-1 (40 hex characters) of the source data.win.</summary>
    public bool HasSha1 => VanillaSource.IsValidSha1(Sha1);
}

/// <summary>Freshness of the vanilla code tree relative to the current data.win.</summary>
public enum VanillaFreshness
{
    /// <summary>Size, modification time and SHA-1 all confirm the current data.win. Only reachable after a content check, never from a stat comparison alone.</summary>
    Fresh,
    /// <summary>Source changed / size changed / modification time changed / the content hash differs — the tree's code is not from the current data.win.</summary>
    Stale,
    /// <summary>
    /// The export record itself says "data.win changed during export", or the marker cannot be read —
    /// the tree may mix two versions, so even if the current file's size/time/hash match it must not count as Fresh.
    /// </summary>
    Suspect,
    /// <summary>
    /// The record exists but cannot confirm anything: an old export without size/time, a record without a usable SHA-1,
    /// or a tree whose content has not been hashed yet. Shown as "not verified" — never as Fresh, and never as Stale either
    /// (an unverifiable old tree must not be declared broken).
    /// </summary>
    Unverified,
    /// <summary>No export record at all (no summary.txt, or it has no source line); undecidable.</summary>
    Unknown,
}

/// <summary>Outcome of hashing the current data.win and comparing it with the record.</summary>
public enum VanillaContentCheck
{
    /// <summary>The current file's SHA-1 equals the one recorded at export time.</summary>
    Match,
    /// <summary>Both hashes are known and differ: the tree's code comes from different bytes.</summary>
    Mismatch,
    /// <summary>Cannot be decided (no record, no open file, no recorded hash, wrong file, file changed while hashing). Reason says which.</summary>
    NotComparable,
    /// <summary>Reading / hashing failed (I/O error). The caller must fall back to "not verified", never to Fresh.</summary>
    Failed,
}

/// <summary>Result of one content check. CurrentSha1 is empty unless hashing actually ran.</summary>
public sealed record VanillaVerifyResult(VanillaContentCheck Check, string CurrentSha1, string Reason, bool SourceChangedDuringHash);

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

    /// <summary>A SHA-1 rendered as uppercase hex by Convert.ToHexString: exactly 40 hex characters.</summary>
    public const int Sha1HexLength = 40;

    /// <summary>
    /// Reads the export record. Returns null only when there is no usable record at all (missing file, no source line, unreadable);
    /// an old record that has "source" but no size/time is returned with Length/MtimeUtcTicks = -1 so the caller can explain it
    /// instead of pretending the tree was never exported.
    /// </summary>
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
                else if (k == KeyLength) { if (!long.TryParse(v, out len)) len = -1; }
                else if (k == KeyMtime) { if (!long.TryParse(v, out ticks)) ticks = -1; }
                else if (k == KeySha1) sha = string.IsNullOrEmpty(v) ? null : v;
                else if (k == KeyChangedDuringExport) changed = v;
            }
        }
        catch { return null; }

        if (string.IsNullOrEmpty(src)) return null;
        return new VanillaSourceInfo(src!, len, ticks, sha, changed);
    }

    /// <summary>
    /// Compares the export record with the current data.win using only cheap file metadata (path + size + modification time).
    /// This is the fast verdict used while building the tree: opening MER must not read 68-170 MB of data.win on the GUI thread.
    /// A stat match is NOT enough for Fresh — it returns Unverified, and only a content check (VerifyContent) can promote it.
    /// reason is a one-line explanation for humans (empty when Fresh).
    /// </summary>
    public static VanillaFreshness Compare(VanillaSourceInfo? info, string? dataPath, out string reason)
    {
        if (info == null)
        {
            reason = "No export record (the tree was exported by an older version); cannot tell whether it matches the current data.win";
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

        // Old export: only the source path was recorded. Not enough to compare anything — say so instead of guessing either way.
        if (!info.HasStat)
        {
            reason = "The export record is from an older version (it has only the source path, without size / modification time / content hash), "
                     + "so it cannot be confirmed against the current data.win; exporting the vanilla code again will record them";
            return VanillaFreshness.Unverified;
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

        // Size and time match, but that is not proof: a rewrite can keep the size and restore the timestamp.
        reason = info.HasSha1
            ? "Size and modification time match the export record, but the content has not been verified yet (click \"Verify\" to compare SHA-1)"
            : "Size and modification time match the export record, but the record has no usable SHA-1 (old export), so the content cannot be verified; exporting again will record it";
        return VanillaFreshness.Unverified;
    }

    /// <summary>Whether the value is a SHA-1 in the format dump-code writes (Convert.ToHexString: 40 hex characters).</summary>
    public static bool IsValidSha1(string? raw)
    {
        if (raw == null) return false;
        var v = raw.Trim();
        if (v.Length != Sha1HexLength) return false;
        foreach (var c in v)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    /// <summary>
    /// Hashes the file's bytes with SHA-1 (same algorithm and hex format as dump-code's sourceSha1).
    /// The handle asks for FileShare.Read, which is what makes the read stable: Windows checks sharing in both directions,
    /// so from open to close no other process can write the file, change its attributes, delete it or rename over it.
    /// A file that is already being written (or exclusively locked) makes the open fail; VerifyContent classifies that as
    /// "in use" instead of hashing bytes that could change under us.
    /// </summary>
    public static string ComputeSha1(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA1.HashData(fs));
    }

    /// <summary>
    /// Hashes the current data.win and compares it with the record's SHA-1. This is the only path that may yield Fresh.
    /// Slow (reads the whole file), so callers must run it off the GUI thread and must not call it from paint / expand handlers.
    /// </summary>
    public static VanillaVerifyResult VerifyContent(VanillaSourceInfo? info, string? dataPath) =>
        VerifyContent(info, dataPath, null, null);

    internal static VanillaVerifyResult VerifyContent(VanillaSourceInfo? info, string? dataPath, Action? afterHashForTest) =>
        VerifyContent(info, dataPath, afterHashForTest, null);

    /// <summary>
    /// Test seams. beforeOpenForTest runs just before the stable handle is opened (so a test can simulate an already-running writer
    /// or a replacement that happened before the check). afterHashForTest runs while the stable handle is still open: a write,
    /// SetFileTime, delete or rename-over from there must be rejected by Windows, which is exactly what the task-16 tests assert.
    /// </summary>
    internal static VanillaVerifyResult VerifyContent(VanillaSourceInfo? info, string? dataPath, Action? afterHashForTest, Action? beforeOpenForTest)
    {
        if (info == null) return NotComparable("No export record to verify against");
        // A tree that may mix two versions is never "verified" by a hash match: refuse to hash for it at all, so no caller can promote it to Fresh.
        if (ParseChangedMarker(info.ChangedDuringExport) != false)
            return NotComparable("The export record says data.win changed during export; a content match would not prove the tree is from one version");
        if (string.IsNullOrWhiteSpace(dataPath)) return NotComparable("No data.win is currently open");
        if (!SamePath(info.SourcePath, dataPath))
            return NotComparable("This tree was exported from " + info.SourcePath + ", not from " + dataPath + "; verifying a different file proves nothing");
        if (!info.HasStat)
            return NotComparable("The export record has no size / modification time (old export), so a hash match could not be tied to the exported bytes; export again");
        if (!info.HasSha1)
            return NotComparable("The export record has no usable SHA-1 (old export, or the value is not 40 hex characters); export again to record it");

        beforeOpenForTest?.Invoke();

        // The stable handle is the guarantee, not the two stats: FileShare.Read denies writers, attribute changes, delete and
        // rename-over for as long as this handle lives, so what we hash cannot be rewritten underneath us. If a writer already
        // holds the file the open fails; that is reported as "in use", never turned into a guess.
        var opened = TryOpenStable(dataPath!, out var fs, out var openReason);
        if (opened == StableOpen.Missing) return NotComparable(openReason!);
        if (opened == StableOpen.InUse) return NotComparable(openReason!);
        if (opened != StableOpen.Ok) return Failed(openReason!);

        string current;
        long len1, ticks1, len2, ticks2;
        using (fs)
        {
            try
            {
                len1 = fs!.Length;
                ticks1 = File.GetLastWriteTimeUtc(dataPath!).Ticks;
            }
            catch (Exception ex) { return Failed("Cannot read the current data.win: " + ex.GetType().Name + ": " + ex.Message); }

            try { current = Convert.ToHexString(SHA1.HashData(fs!)); }
            catch (Exception ex) { return Failed("Cannot hash data.win: " + ex.GetType().Name + ": " + ex.Message); }

            afterHashForTest?.Invoke();

            // Still under the same handle. A difference here would mean the file system ignored the sharing rules (some network
            // redirectors do); discard the result rather than trusting a hash of bytes we can no longer vouch for.
            try
            {
                len2 = fs!.Length;
                ticks2 = File.GetLastWriteTimeUtc(dataPath!).Ticks;
            }
            catch (Exception ex) { return Failed("Cannot re-read the current data.win: " + ex.GetType().Name + ": " + ex.Message); }
        }

        if (len2 != len1 || ticks2 != ticks1)
            return new VanillaVerifyResult(VanillaContentCheck.NotComparable, current,
                "data.win changed while it was being hashed (size " + len1 + " → " + len2 + "), so the result was discarded; verify again",
                true);

        if (string.Equals(current, info.Sha1!.Trim(), StringComparison.OrdinalIgnoreCase))
            return new VanillaVerifyResult(VanillaContentCheck.Match, current, "", false);

        return new VanillaVerifyResult(VanillaContentCheck.Mismatch, current,
            "The content differs from the export record: current SHA-1 " + Short(current) + " ≠ recorded " + Short(info.Sha1)
            + " — the tree holds code from an older data.win (the size and timestamp were kept the same, so only a hash can see it)", false);
    }

    /// <summary>
    /// Combines the cheap stat verdict with a content check. Suspect / Stale / Unknown always win: a hash match must never
    /// turn "changed during export" into Fresh, and an obvious size change does not need a hash to be believed.
    /// Only Unverified can be promoted (Match → Fresh) or demoted (Mismatch → Stale); everything else stays Unverified with the reason.
    /// </summary>
    public static VanillaFreshness ApplyContent(VanillaFreshness stat, string statReason, VanillaVerifyResult? content, out string reason)
    {
        if (stat != VanillaFreshness.Unverified || content == null)
        {
            reason = statReason;
            return stat;
        }
        switch (content.Check)
        {
            case VanillaContentCheck.Match:
                reason = "";
                return VanillaFreshness.Fresh;
            case VanillaContentCheck.Mismatch:
                reason = content.Reason;
                return VanillaFreshness.Stale;
            default:
                reason = content.Reason;
                return VanillaFreshness.Unverified;
        }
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

    private enum StableOpen { Ok, InUse, Missing, Failed }

    /// <summary>
    /// Opens data.win with FileShare.Read (readers may keep reading; writers, attribute changes, deletes and rename-over are denied)
    /// and classifies why the open failed. InUse is the case "somebody else is writing / holds an exclusive lock": hashing would
    /// read bytes that can change under us, so the caller reports NotComparable instead of guessing.
    /// </summary>
    private static StableOpen TryOpenStable(string path, out FileStream? stream, out string? reason)
    {
        stream = null;
        reason = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            return StableOpen.Ok;
        }
        catch (FileNotFoundException) { reason = "The current data.win no longer exists: " + path; return StableOpen.Missing; }
        catch (DirectoryNotFoundException) { reason = "The current data.win no longer exists: " + path; return StableOpen.Missing; }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            reason = "data.win is in use by another process right now (it is being written, replaced or exclusively locked), "
                     + "so it cannot be hashed reliably; close the game / wait for the deployment to finish, then verify again";
            return StableOpen.InUse;
        }
        catch (Exception ex)
        {
            reason = "Cannot open data.win for reading: " + ex.GetType().Name + ": " + ex.Message;
            return StableOpen.Failed;
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION (32) / ERROR_LOCK_VIOLATION (33): another handle currently forbids the access we asked for.</summary>
    private static bool IsSharingViolation(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code == 32 || code == 33;
    }

    private static VanillaVerifyResult NotComparable(string reason) =>
        new(VanillaContentCheck.NotComparable, "", reason, false);

    private static VanillaVerifyResult Failed(string reason) =>
        new(VanillaContentCheck.Failed, "", reason, false);

    /// <summary>First 12 hex characters: enough to tell two hashes apart, short enough for one status line.</summary>
    private static string Short(string? sha)
    {
        var v = (sha ?? "").Trim();
        return v.Length <= 12 ? v : v.Substring(0, 12) + "…";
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
