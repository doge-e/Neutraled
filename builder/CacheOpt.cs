using System.Security.Cryptography;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Cache optimization —— hard-link deduplication (B3).
///
/// B3 dedup: multiple caches usually contain many identical files (e.g. several copies of the same data.win).
///         Use a central pool of "content hash → primary copy" and turn all the rest into hard links, saving over half the space.
///
/// Product-level "skip the whole day's deploy" is handled by the signature cache in Cache.cs (api fingerprint + game version + chapter + enabled mods + base fingerprint),
/// so input function-redirection results are no longer cached separately (B4 removed).
/// </summary>
public static class CacheOpt
{
    /// <summary>B3: hard-link dedup on the cache directory, returns bytes saved</summary>
    public static long Deduplicate(string cacheRoot)
    {
        if (!Directory.Exists(cacheRoot)) return 0;

        var pool = Path.Combine(cacheRoot, ".pool");
        Directory.CreateDirectory(pool);

        var byHash = new Dictionary<string, string>(StringComparer.Ordinal);   // hash -> primary copy path
        long saved = 0;
        int linked = 0;

        foreach (var f in Directory.GetFiles(cacheRoot, "*", SearchOption.AllDirectories))
        {
            // skip the pool itself and the index
            if (f.StartsWith(pool, StringComparison.OrdinalIgnoreCase)) continue;
            if (f.EndsWith("index.json", StringComparison.OrdinalIgnoreCase)) continue;

            FileInfo fi;
            try { fi = new FileInfo(f); } catch { continue; }
            if (!fi.Exists || fi.Length < 4096) continue;      // small files are not worth deduplicating

            string hash;
            try { hash = HashFile(f); } catch { continue; }

            if (byHash.TryGetValue(hash, out var master))
            {
                // already the same file (possibly already a hard link) → skip
                try
                {
                    if (SameFile(f, master)) continue;
                }
                catch { }

                // delete and create the hard link
                try
                {
                    var size = fi.Length;
                    var tmp = f + ".dedup-tmp";
                    File.Move(f, tmp);
                    File.Delete(tmp);
                    if (Platform.TryHardLink(f, master))   // cross-platform hard link
                    {
                        saved += size;
                        linked++;
                    }
                    else
                    {
                        File.Copy(master, f);   // hard-link failure → copy back
                    }
                }
                catch { }
            }
            else
            {
                byHash[hash] = f;
            }
        }

        Paths.Log(L("  缓存去重: 合并 {0} 个文件，节省 {1} MB", linked, saved / 1024 / 1024));
        return saved;
    }

    // B4 (redirection-result cache) removed (2026-11-05): TryGetRedirectCache / SaveRedirectCache had no call sites at all.
    // Reason: the whole product-level cache (Cache.cs: api fingerprint + game version + chapter + enabled mods + base
    // fingerprint → hard-link reuse) already covers "mod set/version unchanged → skip the entire deploy", so caching input
    // redirection results separately gains nothing; and when the mod set changes, redirected code-block indexes shift too, so cross-signature reuse is unsafe.

    // ---------- Helpers ----------
    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        // Large files: hash only the first 1 MB + length (enough to distinguish, and very fast)
        var buf = new byte[Math.Min(1024 * 1024, fs.Length)];
        fs.Read(buf, 0, buf.Length);
        var head = sha.ComputeHash(buf);
        return Convert.ToHexString(head) + "-" + fs.Length;
    }

    private static bool SameFile(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            return fa.Length == fb.Length && fa.LastWriteTimeUtc == fb.LastWriteTimeUtc;
        }
        catch { return false; }
    }

}
