using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NtlMapEdit;

/// <summary>
/// **Content** identity of the self-test assembly: take the source manifest under mapedit/src/ntl-mapedit (relative path + byte count + SHA-256),
/// fold it into a manifest, then hash the manifest itself. At build time an inline MSBuild task in the csproj generates the same manifest and compiles it into
/// ntl-mapedit.dll (<c>SourceIdentityInfo</c>); at run time it is recomputed here and compared ⇒ self-tests refuse to run once source content changes,
/// while mtime-only changes / a mere re-checkout (line-ending differences) do not raise false alarms.
///
/// Division of labour with the timestamp check: mtime only says "the file was touched", content hashing says "the code really differs".
/// Line endings are normalized to LF: C# source line endings do not affect semantics, so git autocrlf and different checkout methods cause no false alarms.
/// </summary>
public static class SourceIdentity
{
    /// <summary>Manifest format version. Rename it whenever the algorithm or coverage changes, so an old dll's manifest is not taken as the same generation of identity.</summary>
    public const string Algorithm = "manifest-sha256-v1";

    /// <summary>Source directory taking part in the identity computation (relative to the repository root, forward slashes).</summary>
    public const string ProjectRelDir = "mapedit/src/ntl-mapedit";

    /// <summary>One line in the manifest: relative path | byte count | SHA-256(hex, uppercase).</summary>
    public sealed record FileEntry(string RelPath, long Size, string Sha256)
    {
        public string ToManifestLine() =>
            RelPath + "|" + Size.ToString(CultureInfo.InvariantCulture) + "|" + Sha256;
    }

    /// <summary>Result of one collection: root directory, file manifest, manifest text, manifest hash.</summary>
    public sealed record ContentIdentity(
        string Root,
        IReadOnlyList<FileEntry> Files,
        string Manifest,
        string Hash)
    {
        public int FileCount => Files.Count;
    }

    /// <summary>Comparison verdict for content identity.</summary>
    public enum ContentState
    {
        /// <summary>Source content is identical to the embedded manifest.</summary>
        Match,
        /// <summary>Source content differs from the embedded manifest (code changed / different assembly).</summary>
        Mismatch,
        /// <summary>The assembly has no embedded manifest (old build, or the build-time generation step did not run).</summary>
        NoEmbedded,
        /// <summary>Source tree not found (running from outside the repository); degrade and allow per existing policy.</summary>
        NoSourceTree,
    }

    /// <summary>Only these extensions count as build input. Only .cs and .csproj affect ntl-mapedit.dll's content.</summary>
    public static bool IsSourceFile(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return false;
        if (!(relPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
              relPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))) return false;
        return !IsExcluded(relPath);
    }

    /// <summary>bin/ and obj/ are build outputs and must not take part in identity computation (they are results, not inputs).</summary>
    public static bool IsExcluded(string relPath)
    {
        if (string.IsNullOrEmpty(relPath)) return true;
        var p = relPath.Replace('\\', '/');
        return p.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Absolute path of the source directory (existence not checked).</summary>
    public static string ProjectDir(string repoRoot) =>
        Path.Combine(repoRoot, "mapedit", "src", "ntl-mapedit");

    /// <summary>
    /// Collects source identity. Returns null when the source directory does not exist (= no source tree, not an "empty manifest").
    /// Sort with Ordinal: manifest order must be independent of platform/locale, otherwise the same source would hash differently.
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

    /// <summary>Joins the sorted file manifest into manifest text (each line ends with \n, matching the build-time generation rule).</summary>
    public static string BuildManifest(IEnumerable<FileEntry> files)
    {
        var sb = new StringBuilder();
        foreach (var f in files) sb.Append(f.ToManifestLine()).Append('\n');
        return sb.ToString();
    }

    /// <summary>Manifest hash = SHA-256(UTF-8(manifest text)).</summary>
    public static string HashManifest(string manifest) =>
        Sha256Hex(new UTF8Encoding(false).GetBytes(manifest ?? string.Empty));

    /// <summary>
    /// Line-ending normalization: CRLF and lone CR both become LF. Doing it per byte is safe — 0x0D/0x0A never occur inside a UTF-8 multi-byte sequence.
    /// Thus git autocrlf, editor line-ending style and checkout method are never treated as "source changed".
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

    /// <summary>Parses manifest text. A malformed line anywhere is a parse failure (better to refuse than to silently accept half a manifest).</summary>
    public static bool TryParseManifest(string? manifest, out List<FileEntry> entries, out string error)
    {
        entries = new List<FileEntry>();
        error = string.Empty;
        if (string.IsNullOrEmpty(manifest)) { error = "manifest is empty"; return false; }
        var lines = manifest.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            var parts = line.Split('|');
            if (parts.Length != 3) { error = "bad line format: " + line; return false; }
            if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
            { error = "byte count is not an integer: " + line; return false; }
            var hash = parts[2].Trim();
            if (hash.Length != 64) { error = "bad SHA-256 length: " + line; return false; }
            entries.Add(new FileEntry(parts[0], size, hash.ToUpperInvariant()));
        }
        if (entries.Count == 0) { error = "manifest lists no files"; return false; }
        return true;
    }

    /// <summary>
    /// Compares the embedded manifest with the current source. Returns the verdict and writes the differences (changed/added/removed, at most limit entries) into diffs.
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
            detail = "Starting from " + ProjectRelDir + ": no source tree found while walking up; cannot compare content identity";
            return ContentState.NoSourceTree;
        }
        if (string.IsNullOrWhiteSpace(embeddedHash) || string.IsNullOrWhiteSpace(embeddedManifest))
        {
            detail = "the assembly has no embedded source manifest (the build-time generation step did not run)";
            return ContentState.NoEmbedded;
        }
        if (string.Equals(embeddedHash, current.Hash, StringComparison.OrdinalIgnoreCase))
        {
            detail = "source content matches the embedded manifest (" + current.FileCount.ToString(CultureInfo.InvariantCulture) + " files)";
            return ContentState.Match;
        }

        if (!TryParseManifest(embeddedManifest, out var embedded, out var perr))
        {
            detail = "cannot parse the embedded manifest (" + perr + "); cannot locate the differences";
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
                list.Add("changed: " + pair.Key + " (" + old.Size + " → " + pair.Value.Size + " bytes)");
        }
        foreach (var old in oldMap.Values.OrderBy(v => v.RelPath, StringComparer.Ordinal))
        {
            if (list.Count >= limit) break;
            if (!newMap.ContainsKey(old.RelPath)) list.Add("removed: " + old.RelPath);
        }
        detail = "source content does not match the embedded manifest: manifest " + embeddedHash + " → " + current.Hash
            + ", " + list.Count.ToString(CultureInfo.InvariantCulture) + " differences";
        return ContentState.Mismatch;
    }

    /// <summary>One-word term (used as an enum value in logs).</summary>
    public static string StateWord(ContentState state) => state switch
    {
        ContentState.Match => "content-match",
        ContentState.Mismatch => "content-mismatch",
        ContentState.NoEmbedded => "no-embedded",
        _ => "no-source-tree",
    };
}