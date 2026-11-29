using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace NtlMapEdit;

/// <summary>
/// (task 10) Self-test assembly identity and build freshness: a read-only tool, writes nothing and touches no timestamps.
///
/// Background: the mapedit self-test runs inside ntl-gui.exe and actually loads <see href="gui/bin/**/ntl-mapedit.dll"/>.
/// When mapedit sources change but only ntl-mapedit.csproj is built, the stale DLL in the GUI directory is loaded silently:
/// no new assertion runs, yet the command still prints MAPEDIT-TEST PASS. This provides machine-parseable identity lines
/// and makes the self-test refuse to run when "sources are newer than the assembly", instead of printing a seemingly normal PASS.
/// </summary>
public static class SelfTestIdentity
{
    /// <summary>The assembly's own identity on the filesystem (path is the only authority; time and size are diagnostics).</summary>
    public sealed record AssemblyIdentity(
        bool HasFile,
        string Location,
        long Bytes,
        string Sha256,
        DateTime LastWriteUtc,
        string FileVersion,
        string ProductVersion)
    {
        /// <summary>Single-line ASSEMBLY diagnostic (fixed field order, for script parsing).</summary>
        public string ToLine()
        {
            if (!HasFile) return "ASSEMBLY file=none";
            return "ASSEMBLY path=" + Location
                + " bytes=" + Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " sha256=" + Sha256
                + " mtime=" + LastWriteUtc.ToString("o")
                + " fileVersion=" + FileVersion
                + " product=" + ProductVersion;
        }
    }

    /// <summary>The newest build-participating source file in the source tree (relative to the repo root).</summary>
    public sealed record SourceFreshness(string Root, string NewestRelPath, DateTime NewestUtc, int FileCount)
    {
        public string ToLine() =>
            "SOURCE root=" + Root
            + " files=" + FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " newest=" + NewestRelPath + "@" + NewestUtc.ToString("o");
    }

    /// <summary>Freshness verdict (distinguishes "no file" and "no source tree" from "genuinely stale").</summary>
    public enum Freshness
    {
        /// <summary>Sources are not newer than the assembly; usable.</summary>
        Fresh,
        /// <summary>Sources newer than the assembly → the assembly lacks the current sources' assertions; must refuse to run.</summary>
        Stale,
        /// <summary>No source tree found (e.g. running from a release directory); cannot tell, degrade to diagnostics.</summary>
        NoSourceTree,
        /// <summary>The assembly has no file path (single-file publish / in-memory load); cannot compare.</summary>
        NoAssemblyFile,
    }

    /// <summary>Identity of the ntl-mapedit assembly actually loaded in the current process.</summary>
    public static AssemblyIdentity DescribeAssembly(Assembly? asm = null)
    {
        asm ??= typeof(SelfTestIdentity).Assembly;
        string loc;
        try { loc = asm.Location ?? ""; } catch { loc = ""; }
        if (string.IsNullOrWhiteSpace(loc) || !File.Exists(loc))
            return new AssemblyIdentity(false, loc ?? "", 0, "", DateTime.MinValue, "", "");
        var fi = new FileInfo(loc);
        string sha;
        try { sha = Sha256File(fi.FullName); } catch { sha = ""; }
        string fileVer = "", product = "";
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(fi.FullName);
            fileVer = vi.FileVersion ?? "";
            product = vi.ProductVersion ?? "";
        }
        catch { }
        return new AssemblyIdentity(true, fi.FullName, fi.Length, sha, fi.LastWriteTimeUtc, fileVer, product);
    }

    /// <summary>
    /// Walk up at most 8 levels from startDir to find the repo root (marked by mapedit/src/ntl-mapedit/MapeditSelfTest.cs).
    /// Returns null when not found — callers must distinguish it from "stale".
    /// </summary>
    public static string? FindSourceRoot(string? startDir)
    {
        if (string.IsNullOrWhiteSpace(startDir)) return null;
        DirectoryInfo? dir;
        try { dir = new DirectoryInfo(Path.GetFullPath(startDir)); }
        catch { return null; }
        for (int i = 0; i < 8 && dir != null; i++)
        {
            try
            {
                if (File.Exists(Path.Combine(dir.FullName, "mapedit", "src", "ntl-mapedit", "MapeditSelfTest.cs")))
                    return dir.FullName;
            }
            catch { return null; }
            dir = dir.Parent;
        }
        return null;
    }

    /// <summary>
    /// Scan *.cs and *.csproj under <paramref name="repoRoot"/>/mapedit/src/ntl-mapedit and return the newest one.
    /// Excludes bin/ and obj/ (build outputs are not inputs).
    /// </summary>
    public static SourceFreshness? NewestSource(string repoRoot)
    {
        var projDir = Path.Combine(repoRoot, "mapedit", "src", "ntl-mapedit");
        if (!Directory.Exists(projDir)) return null;
        var newest = DateTime.MinValue;
        string newestRel = "";
        int count = 0;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(projDir, "*.*", SearchOption.AllDirectories);
        }
        catch { return null; }
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f);
            if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase)) continue;
            var rel = Path.GetRelativePath(repoRoot, f).Replace('\\', '/');
            if (rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase)) continue;
            DateTime w;
            try { w = File.GetLastWriteTimeUtc(f); } catch { continue; }
            count++;
            if (w > newest) { newest = w; newestRel = rel; }
        }
        if (count == 0) return null;
        return new SourceFreshness(repoRoot, newestRel, newest, count);
    }

    /// <summary>
    /// Decide freshness. <paramref name="toleranceSeconds"/> only absorbs filesystem timestamp granularity (NTFS 100ns, FAT 2s);
    /// in a real build the DLL is always written after the sources, so Stale should not be reported by mistake.
    /// </summary>
    public static Freshness Evaluate(AssemblyIdentity asm, SourceFreshness? src, out string detail, int toleranceSeconds = 2)
    {
        if (!asm.HasFile)
        {
            detail = "the assembly has no file path (single-file publish or in-memory load), cannot compare with the source tree";
            return Freshness.NoAssemblyFile;
        }
        if (src == null)
        {
            detail = "source tree not found (mapedit/src/ntl-mapedit/MapeditSelfTest.cs), cannot tell whether it is stale";
            return Freshness.NoSourceTree;
        }
        var limit = asm.LastWriteUtc.AddSeconds(toleranceSeconds);
        if (src.NewestUtc > limit)
        {
            detail = "source is newer than the assembly: " + src.NewestRelPath + " @ " + src.NewestUtc.ToString("o")
                + " > assembly @ " + asm.LastWriteUtc.ToString("o")
                + " (source newer by " + Math.Round((src.NewestUtc - asm.LastWriteUtc).TotalSeconds, 1)
                + " s) -> the old DLL lacks the new assertions";
            return Freshness.Stale;
        }
        detail = "newest source " + src.NewestRelPath + " @ " + src.NewestUtc.ToString("o")
            + " <= assembly @ " + asm.LastWriteUtc.ToString("o");
        return Freshness.Fresh;
    }

    /// <summary>
    /// Compare "the assembly actually loaded" with the expected artifact declared by the caller (--expect-assembly).
    /// Compares only the full path (case-insensitive) — path is the sole authority for identity; time is not compared.
    /// </summary>
    public static bool MatchesExpectation(string? actualLocation, string? expectPath, out string detail)
    {
        if (string.IsNullOrWhiteSpace(expectPath)) { detail = "no expected assembly declared"; return true; }
        string expectFull;
        try { expectFull = Path.GetFullPath(expectPath); }
        catch (Exception ex) { detail = "invalid expected path: " + ex.Message; return false; }
        if (string.IsNullOrWhiteSpace(actualLocation))
        {
            detail = "the loaded assembly has no file path (single-file publish/in-memory load), expected " + expectFull;
            return false;
        }
        string actualFull;
        try { actualFull = Path.GetFullPath(actualLocation); }
        catch (Exception ex) { detail = "invalid actual path: " + ex.Message; return false; }
        if (string.Equals(actualFull, expectFull, StringComparison.OrdinalIgnoreCase))
        {
            detail = "match: " + actualFull;
            return true;
        }
        detail = "mismatch: loaded " + actualFull + ", expected " + expectFull;
        return false;
    }

    private static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
