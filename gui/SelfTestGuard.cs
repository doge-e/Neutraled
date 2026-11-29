using System.Reflection;
using System.Security.Cryptography;

namespace Neutraled.Gui;

/// <summary>Self-test guard (task 10 / task 11): before handing mapedit-test to ntl-mapedit.dll, confirm that the assembly
/// actually loaded is the artifact built from the current source tree.
///
/// Why the guard must live in gui (not mapedit): if the protection code lived inside mapedit it would itself come from
/// the loaded assembly -- once a stale ntl-mapedit.dll sits in gui/bin, the old Program.Main knows nothing about this check
/// and still silently prints MAPEDIT-TEST PASS (measured in task 09: none of the 15 newly added dpiplace assertions ran, yet it still reported PASS).
/// So the guard must be executed by the gui side, and must **not statically reference** mapedit's new types (otherwise the old dll throws TypeLoadException
/// instead of giving a readable refusal reason).
///
/// Three checks:
///   1) Coverage marker: the loaded assembly must contain NtlMapEdit.SelfTestIdentity (only builds with the identity-check code have it).
///   2) Path: the assembly must come from this directory's ntl-mapedit.dll (guards against a copy from elsewhere).
///   3) Content identity (task 11): it must have the build-time NtlMapEdit.SourceIdentityInfo and a non-empty manifest hash --
///      which proves the dll at least carries the constant "I promise to verify myself against the source manifest". The real comparison happens on the mapedit side
///      (where it can walk up to find the source tree); here we only reject builds that lack even the constant, because verification for those dlls is necessarily a no-op.
/// Timestamps and commit are diagnostic output only and are **not** grounds for refusal: incremental builds make the dll newer than the exe, and building before committing leaves
/// the commit in ProductVersion behind HEAD -- both would produce false alarms.</summary>
public static class SelfTestGuard
{
    /// <summary>Exit code when refusing to run (agreed with the mapedit side: 0=PASS, 1=assertion failure, 2=argument/environment error, 3=identity refusal).</summary>
    public const int ExitRefused = 3;

    private const string MarkerType = "NtlMapEdit.SelfTestIdentity";
    private const string ContentType = "NtlMapEdit.SourceIdentityInfo";

    /// <summary>Checks when mapeditArgs[0] is mapedit-test; returns 0 = allow, 3 = refuse to run.</summary>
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
            problems.Add("The assembly is not on disk (single-file publish / in-memory load); cannot confirm build identity");
        else
        {
            var expected = Path.Combine(AppContext.BaseDirectory, "ntl-mapedit.dll");
            string actualFull = SafeFullPath(location);
            string expectedFull = SafeFullPath(expected);
            if (!string.Equals(actualFull, expectedFull, StringComparison.OrdinalIgnoreCase))
                problems.Add("The loaded assembly is not this directory's ntl-mapedit.dll: actual " + actualFull + ", expected " + expectedFull);
        }

        if (asm.GetType(MarkerType, throwOnError: false) == null)
            problems.Add("The loaded ntl-mapedit.dll has no " + MarkerType + ": it is a stale build or a replaced copy; "
                + "its mapedit-test does not know --expect-assembly / --print-contract and will silently skip the new assertions and print a fake PASS");

        // Content-identity constant (task 11): without it, the build step that generates the source manifest never ran (stale build / hand-copied dll).
        var contentType = asm.GetType(ContentType, throwOnError: false);
        string contentAlgorithm = ConstString(contentType, "Algorithm");
        string contentHash = ConstString(contentType, "ManifestHash");
        int contentFiles = ConstInt(contentType, "FileCount");
        Console.WriteLine("GUARD content=" + (contentType == null ? "<none>" : contentAlgorithm)
            + " files=" + contentFiles + " hash=" + (string.IsNullOrEmpty(contentHash) ? "-" : contentHash));

        if (contentType == null)
            problems.Add("The loaded ntl-mapedit.dll has no " + ContentType + ": no source manifest was generated at build time, "
                + "so it cannot be proven by content that it was built from the current source (stale build, or the GenerateSourceIdentity target was skipped)");
        else if (string.IsNullOrWhiteSpace(contentHash) || contentHash.Length != 64)
            problems.Add("The embedded source manifest hash is empty or not 64 characters long (" + (contentHash.Length == 0 ? "<empty>" : contentHash) + "): "
                + "the generation target produced an empty manifest, so content-identity verification would be meaningless");
        else if (contentFiles <= 0)
            problems.Add("The embedded source manifest lists " + contentFiles + " file(s): the generation target collected no source");

        if (problems.Count == 0)
        {
            Console.WriteLine("GUARD ok: the assembly contains the self-test identity code and the source content manifest, and the path matches this directory");
            return 0;
        }

        foreach (var p in problems)
            Console.WriteLine("GUARD problem: " + p);
        Console.WriteLine("MAPEDIT-TEST FAIL: refusing to run the self-test (the loaded ntl-mapedit.dll does not match the current source)");
        Console.WriteLine("  Fix: dotnet build mapedit/src/ntl-mapedit/ntl-mapedit.csproj -c Release, "
            + "then dotnet build gui/Neutraled.Gui.csproj -c Release"
            + " (the ntl-mapedit.dll under gui/bin is updated only by the latter; building only the former does not sync it)");
        return ExitRefused;
    }

    private static string ConstString(Type? type, string field)
    {
        if (type == null) return "";
        try
        {
            var f = type.GetField(field, BindingFlags.Public | BindingFlags.Static);
            return f?.GetValue(null) as string ?? "";
        }
        catch { return ""; }
    }

    private static int ConstInt(Type? type, string field)
    {
        if (type == null) return 0;
        try
        {
            var f = type.GetField(field, BindingFlags.Public | BindingFlags.Static);
            var v = f?.GetValue(null);
            return v is int i ? i : 0;
        }
        catch { return 0; }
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