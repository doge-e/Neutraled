using System.IO;
using System.Security.Cryptography;

namespace NtlMapEdit;

/// <summary>
/// Task 48: identity of a data.win at one moment (size + last write time + SHA-256), so a save can notice that the file
/// was replaced while the editor held it open.
///
/// Why it exists: a Neutraled deploy, another editor or a sync client can rewrite data.win while the map editor keeps an
/// in-memory copy. Saving then writes that older copy back over the newer file without any warning. The deploy-artifact
/// prompt does not cover this: it fires on the file's role, not on "this file changed since I opened it".
///
/// Contract: size and mtime are the fast path (a plain touch is not a change); the hash only runs when they differ, so a
/// redeploy that produces identical bytes is not reported either.
/// </summary>
internal readonly struct FileStamp
{
    public long Length { get; }
    public long MtimeUtcTicks { get; }
    public string Sha256 { get; }

    private FileStamp(long length, long mtimeUtcTicks, string sha256)
    {
        Length = length;
        MtimeUtcTicks = mtimeUtcTicks;
        Sha256 = sha256;
    }

    /// <summary>Captures the current state; null when the file does not exist or cannot be read (callers then skip the check).</summary>
    public static FileStamp? Capture(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            return new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks, Hash(path));
        }
        catch { return null; }
    }

    /// <summary>
    /// True when the file no longer matches the stamp. Size/mtime equal ⇒ not changed (cheap); otherwise the hash decides,
    /// so touching the file (or a rewrite with identical bytes) is not reported as a change.
    /// </summary>
    public static bool ChangedOnDisk(string path, FileStamp opened, out string reason)
    {
        reason = "";
        var current = Capture(path);
        if (current == null)
        {
            reason = "the file is gone";
            return true;
        }
        var now = current.Value;
        if (now.Length == opened.Length && now.MtimeUtcTicks == opened.MtimeUtcTicks) return false;
        if (string.Equals(now.Sha256, opened.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        reason = $"disk {now.Length:N0} B at {Describe(now.MtimeUtcTicks)}Z, opened {opened.Length:N0} B at {Describe(opened.MtimeUtcTicks)}Z";
        return true;
    }

    private static string Describe(long utcTicks) =>
        new DateTime(utcTicks, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss");

    private static string Hash(string path)
    {
        using var fs = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(fs));
    }
}
