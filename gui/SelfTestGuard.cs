using System.Reflection;
using System.Security.Cryptography;

namespace Neutraled.Gui;

/// <summary>自测门卫（任务 10）：在把 mapedit-test 交给 ntl-mapedit.dll 之前，确认实际加载的那份程序集
/// 就是当前源码构建出来的产物。
///
/// 为什么门卫必须在 gui（而不是 mapedit）里：防护代码如果写在 mapedit 内部，那它自己也来自被加载的
/// 那份程序集 —— 一旦 gui/bin 下躺着一份旧 ntl-mapedit.dll，旧的 Program.Main 根本不知道有这层检查，
/// 于是照样静默输出 MAPEDIT-TEST PASS（任务 09 实测：新加的 15 条 dpiplace 断言一条没跑，仍报 PASS）。
/// 所以门卫必须由 gui 侧执行，并且**不静态引用** mapedit 的新类型（否则旧 dll 会抛 TypeLoadException，
/// 而不是给出可读的拒绝原因）。
///
/// 检查两项：
///   1) 覆盖度标记：加载的程序集里必须有 NtlMapEdit.SelfTestIdentity（只有含身份校验代码的构建才有）。
///      旧构建 / 被替换的副本没有 → 直接拒绝，退出码 3。
///   2) 路径：程序集必须来自本目录的 ntl-mapedit.dll（防混入别处的副本）。
/// 时间戳与 commit 只做诊断输出，**不**作为拒绝依据：增量构建会让 dll 比 exe 新，提交前构建会让
/// ProductVersion 里的 commit 落后于 HEAD —— 两者都会误报。</summary>
public static class SelfTestGuard
{
    /// <summary>拒绝运行时的退出码（与 mapedit 侧约定一致：0=PASS、1=断言失败、2=参数/环境错误、3=身份拒绝）。</summary>
    public const int ExitRefused = 3;

    private const string MarkerType = "NtlMapEdit.SelfTestIdentity";

    /// <summary>mapeditArgs[0] 是 mapedit-test 时校验；返回 0 = 放行，3 = 拒绝运行。</summary>
    public static int Ensure(string[] mapeditArgs)
    {
        if (mapeditArgs.Length == 0 ||
            !string.Equals(mapeditArgs[0], "mapedit-test", StringComparison.OrdinalIgnoreCase))
            return 0;

        var asm = typeof(NtlMapEdit.Program).Assembly;
        string location = "";
        try { location = asm.Location ?? ""; } catch { }

        var fi = string.IsNullOrEmpty(location) ? null : new FileInfo(location);
        bool hasFile = fi != null && fi.Exists;

        string version = "";
        try { version = asm.GetName().Version?.ToString() ?? ""; } catch { }

        Console.WriteLine("GUARD assembly=" + (hasFile ? location : "<in-memory>")
            + (hasFile ? " bytes=" + fi!.Length + " mtime=" + fi.LastWriteTimeUtc.ToString("o") : "")
            + " version=" + version
            + (hasFile ? " sha256=" + Sha256Of(location) : ""));

        var problems = new List<string>();

        if (!hasFile)
            problems.Add("程序集不在磁盘上（单文件发布 / 内存加载），无法确认构建身份");
        else
        {
            var expected = Path.Combine(AppContext.BaseDirectory, "ntl-mapedit.dll");
            string actualFull = SafeFullPath(location);
            string expectedFull = SafeFullPath(expected);
            if (!string.Equals(actualFull, expectedFull, StringComparison.OrdinalIgnoreCase))
                problems.Add("加载的程序集不是本目录的 ntl-mapedit.dll：实际 " + actualFull + "，应为 " + expectedFull);
        }

        if (asm.GetType(MarkerType, throwOnError: false) == null)
            problems.Add("加载的 ntl-mapedit.dll 里没有 " + MarkerType + "：这是旧构建或被替换的副本；"
                + "它的 mapedit-test 不认识 --expect-assembly / --print-contract，会静默跳过新增断言并输出假 PASS");

        if (problems.Count == 0)
        {
            Console.WriteLine("GUARD ok: 程序集含自测身份校验代码，路径与本目录一致");
            return 0;
        }

        foreach (var p in problems)
            Console.WriteLine("GUARD problem: " + p);
        Console.WriteLine("MAPEDIT-TEST FAIL: 拒绝运行自测（加载的 ntl-mapedit.dll 与当前源码不一致）");
        Console.WriteLine("  修法: dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release，"
            + "再 dotnet build gui/Neutraled.Gui.csproj -c Release"
            + "（gui/bin 下的 ntl-mapedit.dll 只由后者更新；只构建前者不会同步过去）");
        return ExitRefused;
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    private static string Sha256Of(string path)
    {
        try
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }
        catch { return "?"; }
    }
}
