using System.Runtime.InteropServices;

namespace Neutraled.Builder;

/// <summary>Platform detection and cross-platform compatibility layer (shared by Windows / Linux / macOS).
/// Convention: **all platform differences must go through here**; business code must not call OperatingSystem.IsWindows() directly.
/// Windows behavior is identical to before the refactor, character for character (suffix windows, hard links available), so the three-suite baseline is unaffected.</summary>
public static class Platform
{
    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsMacOs => OperatingSystem.IsMacOS();
    public static bool IsLinux => OperatingSystem.IsLinux();

    /// <summary>Short platform name: windows / macos / linux.</summary>
    public static string Name => IsWindows ? "windows" : IsMacOs ? "macos" : "linux";

    public static string ExeSuffix => IsWindows ? ".exe" : "";

    private static readonly Dictionary<string, string> SuffixCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Chapter directory suffix. Decision order:
    ///   ① which one actually exists on disk (chapter1_windows / chapter1_linux / chapter1_unix / chapter1_macos)
    ///   ② none exist → infer from the current OS (Windows=windows, macOS=macos, anything else=linux)
    /// so the same Neutraled directory moved onto a Linux DELTARUNE still finds the right directory.</summary>
    public static string ChapterSuffix(string gameRoot)
    {
        lock (SuffixCache)
        {
            if (SuffixCache.TryGetValue(gameRoot, out var hit)) return hit;
            string found = "";
            foreach (var s in new[] { "windows", "linux", "unix", "macos" })
            {
                if (Directory.Exists(Path.Combine(gameRoot, "chapter1_" + s))) { found = s; break; }
            }
            if (found.Length == 0) found = IsWindows ? "windows" : IsMacOs ? "macos" : "linux";
            SuffixCache[gameRoot] = found;
            return found;
        }
    }

    /// <summary>Chapter directory name (root returns an empty string; callers fall back to the game root).</summary>
    public static string ChapterDirName(string gameRoot, string chapter) =>
        chapter.Equals("root", StringComparison.OrdinalIgnoreCase) ? "" : chapter + "_" + ChapterSuffix(gameRoot);

    // ---------------------------------------------------------------- Hard links

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr reserved);

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string oldpath, string newpath);

    /// <summary>Try to create a hard link; any platform failure returns false (callers must fall back to copying).
    /// Semantics: linkPath points to targetPath.</summary>
    public static bool TryHardLink(string linkPath, string targetPath)
    {
        try
        {
            if (IsWindows) return CreateHardLinkW(linkPath, targetPath, IntPtr.Zero);
            return link(targetPath, linkPath) == 0;
        }
        catch { return false; }
    }

    /// <summary>Hard link preferred, automatic copy fallback (the single entry point for cross-platform cache/product placement).</summary>
    public static bool LinkOrCopy(string linkPath, string targetPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(linkPath)) return true;
            if (TryHardLink(linkPath, targetPath)) return true;
            File.Copy(targetPath, linkPath, overwrite: true);
            return false;   // false = took the copy path (no hard link)
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- Self-check

    /// <summary>Platform self-check report (--platform-info). One "item: value" per line, for CI and user troubleshooting.</summary>
    public static string Describe(string gameRoot)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"OS: {RuntimeInformation.OSDescription}");
        sb.AppendLine($"Arch: {RuntimeInformation.OSArchitecture} / {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Platform: {Name}");
        sb.AppendLine($"Chapter suffix: {ChapterSuffix(gameRoot)}");
        sb.AppendLine($"Game root: {gameRoot}");
        bool writable;
        try { var probe = Path.Combine(Paths.NeutraledRoot(gameRoot), ".write-probe"); Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot)); File.WriteAllText(probe, "ok"); File.Delete(probe); writable = true; }
        catch { writable = false; }
        sb.AppendLine($"Game root writable: {writable}");
        sb.AppendLine($"Hardlink: {(HardlinkWorks(Paths.NeutraledRoot(gameRoot)) ? "yes" : "no")}");
        sb.AppendLine($"curl: {(Which("curl.exe") ?? Which("curl") ?? "(none)")}");
        return sb.ToString();
    }

    /// <summary>Hard-link availability probe (deleted right after probing, leaving no junk behind).
    /// ⚠ Source and link **must be on the same volume**: early versions used Path.GetTempPath() (usually on C:) to link the installation (E:),
    /// which always fails across volumes, so --platform-info forever reported "Hardlink: no", inconsistent with actual cache behavior.</summary>
    private static bool HardlinkWorks(string? dir = null)
    {
        var d = dir;
        if (string.IsNullOrEmpty(d) || !Directory.Exists(d))
            d = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? Path.GetTempPath();
        var src = Path.Combine(d, "ntl-hl-src-" + Guid.NewGuid().ToString("N") + ".tmp");
        var dst = Path.Combine(d, "ntl-hl-dst-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(src, new byte[] { 0x4E, 0x54, 0x4C });   // "NTL"
            if (TryHardLink(dst, src)) return true;
        }
        catch { }
        finally
        {
            try { if (File.Exists(src)) File.Delete(src); } catch { }
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
        }
        return false;
    }

    /// <summary>PATH lookup for an executable (cross-platform; Windows appends .exe).</summary>
    public static string? Which(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(full)) return full;
                if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && IsWindows && File.Exists(full + ".exe")) return full + ".exe";
            }
            catch { }
        }
        return null;
    }
}
