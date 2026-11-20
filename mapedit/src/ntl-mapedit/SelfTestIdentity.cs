using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace NtlMapEdit;

/// <summary>
/// （task 10）自测程序集身份与构建新鲜度：只读工具，不写盘、不改时间戳。
///
/// 背景：mapedit 自测跑在 ntl-gui.exe 里，实际加载的是 <see href="gui/bin/**/ntl-mapedit.dll"/>。
/// 改了 mapedit 源码却只构建 ntl-mapedit.csproj 时，GUI 目录里的旧 DLL 会被静默加载：
/// 新断言一条不执行，命令仍输出 MAPEDIT-TEST PASS。这里提供可机械解析的身份行，
/// 并在「源码比程序集新」时让自测拒绝运行，而不是打印一个看似正常的 PASS。
/// </summary>
public static class SelfTestIdentity
{
    /// <summary>程序集自身在文件系统上的身份（路径是唯一权威，时间与大小只作诊断）。</summary>
    public sealed record AssemblyIdentity(
        bool HasFile,
        string Location,
        long Bytes,
        string Sha256,
        DateTime LastWriteUtc,
        string FileVersion,
        string ProductVersion)
    {
        /// <summary>单行 ASSEMBLY 诊断（字段固定顺序，供脚本解析）。</summary>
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

    /// <summary>源码树里最新一个参与构建的源文件（相对仓库根）。</summary>
    public sealed record SourceFreshness(string Root, string NewestRelPath, DateTime NewestUtc, int FileCount)
    {
        public string ToLine() =>
            "SOURCE root=" + Root
            + " files=" + FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " newest=" + NewestRelPath + "@" + NewestUtc.ToString("o");
    }

    /// <summary>新鲜度判定结果（区分「没文件」「没源码树」与「确实过期」）。</summary>
    public enum Freshness
    {
        /// <summary>源码不新于程序集，可用。</summary>
        Fresh,
        /// <summary>源码比程序集新 → 程序集不含当前源码的断言，必须拒绝运行。</summary>
        Stale,
        /// <summary>找不到源码树（例如发布目录里运行），无法判断，降级为诊断。</summary>
        NoSourceTree,
        /// <summary>程序集没有文件路径（单文件发布 / 内存加载），无法比对。</summary>
        NoAssemblyFile,
    }

    /// <summary>当前进程里实际加载的 ntl-mapedit 程序集身份。</summary>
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
    /// 从 startDir 向上最多 8 层找仓库根（以 mapedit/src/ntl-mapedit/MapeditSelfTest.cs 为标记）。
    /// 找不到返回 null —— 调用方必须把它与「过期」区分开。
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
    /// 扫 <paramref name="repoRoot"/>/mapedit/src/ntl-mapedit 下的 *.cs 与 *.csproj，返回最新一个。
    /// 排除 bin/ 与 obj/（构建产物不是输入）。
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
    /// 判定新鲜度。<paramref name="toleranceSeconds"/> 只吸收文件系统时间精度差异（NTFS 100ns，FAT 2s）；
    /// 真实构建里 DLL 一定晚于源码写出，所以正常不会误判 Stale。
    /// </summary>
    public static Freshness Evaluate(AssemblyIdentity asm, SourceFreshness? src, out string detail, int toleranceSeconds = 2)
    {
        if (!asm.HasFile)
        {
            detail = "程序集没有文件路径（单文件发布或内存加载），无法与源码比对";
            return Freshness.NoAssemblyFile;
        }
        if (src == null)
        {
            detail = "找不到源码树（mapedit/src/ntl-mapedit/MapeditSelfTest.cs），无法判断是否过期";
            return Freshness.NoSourceTree;
        }
        var limit = asm.LastWriteUtc.AddSeconds(toleranceSeconds);
        if (src.NewestUtc > limit)
        {
            detail = "源码比程序集新：" + src.NewestRelPath + " @ " + src.NewestUtc.ToString("o")
                + " > 程序集 @ " + asm.LastWriteUtc.ToString("o")
                + "（源码新 " + Math.Round((src.NewestUtc - asm.LastWriteUtc).TotalSeconds, 1)
                + " s）→ 旧 DLL 会缺少新断言";
            return Freshness.Stale;
        }
        detail = "源码最新 " + src.NewestRelPath + " @ " + src.NewestUtc.ToString("o")
            + " ≤ 程序集 @ " + asm.LastWriteUtc.ToString("o");
        return Freshness.Fresh;
    }

    /// <summary>
    /// 比对「实际加载的程序集」与调用方声明的期望产物（--expect-assembly）。
    /// 只比路径全名（忽略大小写）——路径是身份的唯一权威；不比较时间。
    /// </summary>
    public static bool MatchesExpectation(string? actualLocation, string? expectPath, out string detail)
    {
        if (string.IsNullOrWhiteSpace(expectPath)) { detail = "未声明期望程序集"; return true; }
        string expectFull;
        try { expectFull = Path.GetFullPath(expectPath); }
        catch (Exception ex) { detail = "期望路径无效: " + ex.Message; return false; }
        if (string.IsNullOrWhiteSpace(actualLocation))
        {
            detail = "实际程序集没有文件路径（单文件发布/内存加载），期望 " + expectFull;
            return false;
        }
        string actualFull;
        try { actualFull = Path.GetFullPath(actualLocation); }
        catch (Exception ex) { detail = "实际路径无效: " + ex.Message; return false; }
        if (string.Equals(actualFull, expectFull, StringComparison.OrdinalIgnoreCase))
        {
            detail = "一致: " + actualFull;
            return true;
        }
        detail = "不一致：实际加载 " + actualFull + "，期望 " + expectFull;
        return false;
    }

    private static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
