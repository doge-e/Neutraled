<#
.SYNOPSIS
    P3-R9 Task148 Windows ownership, process-death matrix and independent client contention.
.DESCRIPTION
    Builds a temporary harness against the production Builder project. All Workspace, package,
    receipt, junction and crash fixtures are created beneath a unique temporary directory.
    Exit codes: 0 = all checks passed; 1 = check failures; 2 = environment/build failure.
#>
[CmdletBinding()]
param([string] $RepoRoot, [switch] $Keep, [switch] $PathsOnly)

$ErrorActionPreference = 'Stop'
if (-not $RepoRoot) { $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')) }
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnetPath)) { Write-Output 'BLOCKED: .NET SDK executable is unavailable'; exit 2 }
if (-not $env:NTL_UTMT_DIR -or -not (Test-Path -LiteralPath (Join-Path $env:NTL_UTMT_DIR 'UndertaleModLib.dll'))) {
    Write-Output 'BLOCKED: set NTL_UTMT_DIR to a UTMT directory containing UndertaleModLib.dll'; exit 2
}
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-installer-security-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $tempRoot
$repoXml = [Security.SecurityElement]::Escape([IO.Path]::GetFullPath($RepoRoot))
$csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings><AssemblyName>ntl-installer-security-test</AssemblyName></PropertyGroup>
  <ItemGroup><ProjectReference Include="__REPO__\builder\Neutraled.Builder.csproj" /></ItemGroup>
</Project>
'@.Replace('__REPO__', $repoXml)
Set-Content -LiteralPath (Join-Path $tempRoot 'installer-test.csproj') -Value $csproj -Encoding utf8
$program = @'
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Threading.Tasks;
using Neutraled.Builder;
using System.Text.Json.Nodes;
using System.Text.Json;
using Installer = Neutraled.Builder.NtlmodWorkspaceInstaller;
using System.Security.Cryptography;

internal static class Program
{
    private static int checks, failures, skips;
    private static string scratch = "";
    private static readonly FieldInfo FaultField = typeof(NtlmodWorkspaceInstaller).GetField("FaultInjectionHook", BindingFlags.Static | BindingFlags.NonPublic)!;

    private const string Id = "test-mod";
    private static string PackagePath(int v) => Path.Combine(scratch, $"{Id}-{v}.0.0.ntlmod");
    private static string Root() => Path.Combine(scratch, Guid.NewGuid().ToString("N"));
    private static string Tx(string root) => Path.Combine(root, ".ntl", "installer", "transactions");
    private static string Receipt(string root) => Path.Combine(root, ".ntl", "installer", "receipts", Id + ".json");
    private static string Dir(string root) => Directory.GetDirectories(Tx(root)).Single();
    private static string Target(string root) => Path.Combine(root, "mods", Id);

    private static int Main(string[] args)
    {
        bool pathsOnly = args is ["--paths-only"];
        if (args.Length > 0 && !pathsOnly) return Worker(args);
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("BLOCKED Windows handles and junctions required");
            return 2;
        }
        scratch = Directory.CreateTempSubdirectory("ntl-r9-tx-").FullName;
        try
        {
            Package(Id, "1.0.0", "one");
            Package(Id, "2.0.0", "two");
            if (pathsOnly) Console.WriteLine("SUBSET path tests only");
            else
            {
                CrashMatrix();
                Contention();
                Ownership();
            }
            Paths();
        }
        catch (Exception ex) { Check(false, "harness exception", ex.ToString()); }
        try { Directory.Delete(scratch, true); }
        catch (Exception ex) { Check(false, "fixture cleanup", ex.Message); }
        Console.WriteLine($"RESULT: {(failures == 0 ? "OK" : "FAIL")} checks={checks} failures={failures} skips={skips}");
        return failures == 0 ? 0 : 1;
    }

    private static string Setup(bool installed = true)
    {
        var root = Root();
        Directory.CreateDirectory(Path.Combine(root, "mods"));
        File.WriteAllText(Path.Combine(root, "workspace.json"),
            "{\"schemaVersion\":1,\"workspaceId\":\"tx-tests\",\"displayName\":\"Installer\"}");
        var result = installed ? Installer.Install(root, PackagePath(1)) : Installer.Recover(root);
        if (!result.Ok) throw new Exception("setup " + Codes(result));
        return root;
    }

    private static NtlmodWorkspaceInstallResult Do(string root, string op) => op switch
    {
        "install" => Installer.Install(root, PackagePath(2)),
        "update" => Installer.Update(root, Id, PackagePath(2)),
        "uninstall" => Installer.Uninstall(root, Id),
        "recover" => Installer.Recover(root),
        _ => throw new Exception("unexpected test operation")
    };

    private static int Worker(string[] args)
    {
        var root = args[0];
        scratch = Path.GetDirectoryName(root)!;
        var point = args[2];
        SetFault(p =>
        {
            if ((point.StartsWith("after-rollback-", StringComparison.Ordinal) ||
                point is "rollback-receipt-restored" or "stage-partially-removed" or "rollback")
                && p == "before-commit-replace")
                throw new IOException("enter rollback");
            if (p != point) return;
            if (args.Length == 3) Environment.Exit(93);
            using var ready = EventWaitHandle.OpenExisting(args[3] + "-ready");
            using var resume = EventWaitHandle.OpenExisting(args[3] + "-resume");
            ready.Set();
            if (!resume.WaitOne(TimeSpan.FromSeconds(30))) Environment.Exit(94);
        });
        var result = Do(root, args[1]);
        Console.WriteLine($"operation={args[1]} changed={result.Changed} recovered={result.Recovered} {Codes(result)}");
        return result.ExitCode;
    }

    private static Process Child(params string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath!, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new Exception("cannot launch worker");
    }

    private static string Finish(Process child, int expected)
    {
        if (!child.WaitForExit(45000))
        {
            child.Kill(entireProcessTree: true);
            throw new Exception("worker timeout");
        }
        var output = child.StandardOutput.ReadToEnd() + child.StandardError.ReadToEnd();
        if (child.ExitCode != expected) throw new Exception($"worker expected={expected} actual={child.ExitCode} {output}");
        return output;
    }

    private static bool Final(string root, int version)
    {
        if (Directory.GetFileSystemEntries(Tx(root)).Length != 0 || NtlmodWorkspace.Open(root).ExitCode >= 3
            || Directory.GetFileSystemEntries(Path.GetDirectoryName(Receipt(root))!).Length != (version == 0 ? 0 : 1))
            return false;
        if (version == 0) return !Directory.Exists(Target(root)) && !File.Exists(Receipt(root));
        var doc = JsonNode.Parse(File.ReadAllText(Receipt(root)))!;
        var payload = Path.Combine(Target(root), "assets", "shared.txt");
        var files = doc["files"]!.AsArray();
        if (doc["version"]!.ToString() != $"{version}.0.0" || doc["modId"]!.ToString() != Id || files.Count != 2
            || File.ReadAllText(payload) != (version == 1 ? "one" : "two")
            || Directory.GetFiles(Target(root), "*", SearchOption.AllDirectories).Length != 2) return false;
        using var zip = ZipFile.OpenRead(PackagePath(version));
        foreach (var f in files)
        {
            var name = f!["path"]!.ToString();
            var data = File.ReadAllBytes(Path.Combine(Target(root), name));
            using var source = zip.GetEntry(name)!.Open();
            if (!SHA256.HashData(source).SequenceEqual(SHA256.HashData(data))
                || f["length"]!.GetValue<long>() != data.Length
                || !f["sha256"]!.ToString().Equals(Convert.ToHexString(SHA256.HashData(data)), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static IEnumerable<string> Boundaries(string op)
    {
        yield return "transaction-initialize";
        yield return "before-preparing-replace";
        yield return "initial-journal-published";
        yield return "owner-activated";
        if (op != "uninstall")
        {
            yield return "transaction-created";
            yield return "stage-owned";
            yield return "before-entry-create";
            yield return "entry-write";
            yield return "entry-flush";
            yield return "entry-staged";
        }
        yield return "before-prepared-replace";
        yield return "prepared";
        if (op != "install")
        {
            yield return "after-old-rename";
            yield return "before-old-moved-replace";
            yield return "old-moved";
        }
        if (op != "uninstall")
        {
            yield return "before-publishing-replace";
            yield return "before-new-rename";
            yield return "after-new-rename";
            yield return "before-new-moved-replace";
            yield return "new-moved";
        }
        yield return "before-receipt-replace";
        yield return "after-receipt-replace";
        yield return "before-receipt-published-replace";
        yield return "receipt-published";
        yield return "before-commit-replace";
        yield return "rollback";
        if (op != "uninstall") yield return "after-rollback-new";
        if (op != "install") yield return "after-rollback-old";
        yield return "rollback-receipt-restored";
        if (op != "uninstall") yield return "stage-partially-removed";
        yield return "committed";
        yield return "cleanup";
        if (op != "install") yield return "backup-partially-removed";
        yield return "cleanup-record-published";
        yield return "journal-removed";
        yield return "directory-removed";
    }

    private static void CrashMatrix()
    {
        foreach (var op in new[] { "install", "update", "uninstall" })
        foreach (var point in Boundaries(op))
        {
            Console.WriteLine($"START crash/{op}/{point}");
            var root = Setup(op != "install");
            var before = Tree(root);
            using (var child = Child(root, op, point)) Finish(child, 93);
            var committed = point is "committed" or "cleanup" or "backup-partially-removed"
                or "cleanup-record-published" or "journal-removed" or "directory-removed";
            var expected = committed ? (op == "uninstall" ? 0 : 2) : (op == "install" ? 0 : 1);
            var evidence = Directory.GetFileSystemEntries(Tx(root)).Length != 0;
            if (point == "before-receipt-replace" && op != "uninstall")
                evidence &= Directory.GetFiles(Path.GetDirectoryName(Receipt(root))!, "*.tmp-*").Length == 1;
            if (point == "before-commit-replace")
            {
                evidence &= JsonNode.Parse(File.ReadAllText(Path.Combine(Dir(root), "journal.json")))!["state"]!.ToString() == "receipt-published"
                    && Directory.GetFiles(Dir(root), "journal.json.tmp-*").Length == 1;
                if (op != "install") evidence &= Tree(Path.Combine(Dir(root), "old")) != "<absent>";
            }
            var first = Installer.Recover(root);
            var after = Tree(root);
            var second = Installer.Recover(root);
            Check(evidence && first is { Ok: true, Recovered: true, Changed: false }
                && second is { Ok: true, Recovered: false, Changed: false } && Final(root, expected)
                && (committed || before == after) && after == Tree(root),
                $"crash/{op}/{point}/worker-exit-93", Codes(first) + " " + Codes(second));
        }
        // A second independent worker exits while recovering a crash. The third caller takes over.
        var retryRoot = Setup();
        using (var child = Child(retryRoot, "update", "before-commit-replace")) Finish(child, 93);
        using (var child = Child(retryRoot, "recover", "after-rollback-old")) Finish(child, 93);
        Check(Installer.Recover(retryRoot) is { Ok: true, Recovered: true } && Final(retryRoot, 1)
            && Installer.Recover(retryRoot) is { Ok: true, Recovered: false }, "recovery/successive-process-death");

        foreach (var (first, interrupted) in new[] { ("entry-write", "partial-entry-removed"),
            ("before-commit-replace", "before-receipt-replace"), ("before-commit-replace", "cleanup-record-published") })
        {
            var root = Setup();
            var clean = Tree(root);
            using (var child = Child(root, "update", first)) Finish(child, 93);
            using (var child = Child(root, "recover", interrupted)) Finish(child, 93);
            Check(Installer.Recover(root) is { Ok: true, Recovered: true, Changed: false }
                && Installer.Recover(root) is { Ok: true, Recovered: false, Changed: false }
                && Final(root, 1) && Tree(root) == clean, $"recovery/second-exit/{interrupted}");
        }
    }

    private static void Contention()
    {
        foreach (var (first, second) in new[] { ("install", "install"), ("update", "update"),
            ("install", "uninstall"), ("update", "uninstall"), ("recover", "install"),
            ("recover", "recover"), ("uninstall", "install") })
        {
            var root = Setup(first is "update" or "uninstall");
            var name = "ntl-r9-" + Guid.NewGuid().ToString("N");
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-ready");
            using var resume = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-resume");
            using var writer = Child(root, first, first == "recover" ? "installer-locked" : "receipt-published", name);
            bool blocked;
            string diagnostic;
            try
            {
                if (!ready.WaitOne(TimeSpan.FromSeconds(25))) throw new Exception("writer did not reach barrier");
                var read = NtlmodWorkspace.Open(root);
                using var competing = Child(root, second, "never");
                diagnostic = Finish(competing, 3).Trim();
                blocked = diagnostic.Contains("INST-BUSY") && diagnostic.Contains("changed=False recovered=False")
                    && read.ExitCode == 3 && read.Diagnostics.Any(d => d.Code == "WS-BUSY");
            }
            finally { resume.Set(); }
            var outcome = Finish(writer, 0);
            Check(blocked && outcome.Contains(first == "recover" ? "changed=False" : "changed=True")
                && Final(root, first is "install" or "update" ? 2 : 0), $"contention/{first}-{second}/reader", diagnostic);
        }
    }

    private static NtlmodWorkspaceInstallResult Inject(string root, string op, Action<string> onPoint)
    {
        SetFault(onPoint);
        try { return Do(root, op); }
        finally { SetFault(null); }
    }

    private static void Ownership()
    {
        foreach (var point in new[] { "directory-created-before-proof", "stage-created-before-proof" })
        {
            var unproven = Setup();
            var old = Tree(Target(unproven));
            using (var child = Child(unproven, "update", point)) Finish(child, 93);
            var retained = Tree(unproven);
            Check(Installer.Recover(unproven) is { Ok: false, Recovered: false, Changed: false }
                && Installer.Recover(unproven) is { Ok: false, Recovered: false, Changed: false }
                && Tree(unproven) == retained && Tree(Target(unproven)) == old && Directory.Exists(Dir(unproven)),
                $"ownership/unproven-{point}");
        }
        foreach (var point in new[] { "entry-write", "entry-staged" })
        {
            var root = Setup();
            var clean = Tree(root);
            using (var child = Child(root, "update", point)) Finish(child, 93);
            var entry = Directory.GetFiles(Path.Combine(Dir(root), "new"), "*", SearchOption.AllDirectories).Single();
            var original = Root();
            File.Move(entry, original);
            File.WriteAllText(entry, "foreign unpublished contents");
            var retained = Tree(root);
            Check(Installer.Recover(root) is { Ok: false, Recovered: false, Changed: false }
                && Tree(root) == retained && File.Exists(original), $"ownership/replaced-stage-file/{point}");
            File.Delete(entry);
            File.Move(original, entry);
            Check(Installer.Recover(root) is { Ok: true, Recovered: true, Changed: false }
                && Final(root, 1) && Tree(root) == clean, $"ownership/restore-stage-file/{point}");
        }
        var firstJournal = Setup();
        var initFailure = Inject(firstJournal, "update", p =>
        {
            if (p == "transaction-initialize") throw new IOException("fault before preparing");
        });
        Check(initFailure is { Ok: false, Changed: false, Recovered: true, ExitCode: 3 }
            && Final(firstJournal, 1), "ownership/recovered-initialization");
        foreach (var insert in new[] { false, true })
        {
            var root = Setup(false);
            string? candidate = null;
            var result = Inject(root, "install", p =>
            {
                if (!p.StartsWith("transaction-candidate:", StringComparison.Ordinal)) return;
                candidate = Path.Combine(Tx(root), p.Split(':')[1]);
                Directory.CreateDirectory(candidate);
                if (insert) File.WriteAllText(Path.Combine(candidate, "foreign"), "keep");
            });
            var tree = Tree(root);
            Check(candidate != null && Directory.Exists(candidate)
                && (!insert || File.ReadAllText(Path.Combine(candidate, "foreign")) == "keep")
                && !result.Ok && !result.Changed && !Installer.Recover(root).Ok && !Installer.Recover(root).Ok
                && Tree(root) == tree, "ownership/collision-" + (insert ? "foreign" : "empty"));
        }
        var orphan = Setup();
        var unknown = Receipt(orphan) + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(unknown, "keep");
        var before = Tree(orphan);
        Check(Installer.Recover(orphan) is { Ok: false, Recovered: false }
            && Tree(orphan) == before, "ownership/unbound-receipt-temporary");
        var interrupted = Setup();
        var init = Inject(interrupted, "update", p =>
        {
            if (p != "transaction-initialize") return;
            File.WriteAllText(Path.Combine(Dir(interrupted), "foreign"), "keep");
            throw new IOException("initialization failure");
        });
        before = Tree(interrupted);
        Check(!init.Ok && !init.Changed && !Installer.Recover(interrupted).Ok && Tree(interrupted) == before
            && File.ReadAllText(Path.Combine(Dir(interrupted), "foreign")) == "keep", "ownership/foreign-at-init");
        var cleanup = Setup();
        var inserted = false;
        var cleaned = Inject(cleanup, "update", p =>
        {
            if (p != "before-scratch-delete" || inserted) return;
            inserted = true;
            File.WriteAllText(Path.Combine(Dir(cleanup), "old", "foreign"), "keep");
        });
        var alien = Path.Combine(Dir(cleanup), "old", "foreign");
        before = Tree(cleanup);
        Check(inserted && cleaned is { Ok: false, Changed: true, Recovered: false }
            && File.ReadAllText(alien) == "keep" && !Installer.Recover(cleanup).Ok && Tree(cleanup) == before,
            "ownership/foreign-during-cleanup");
        File.Delete(alien);
        Check(Installer.Recover(cleanup).Recovered && Final(cleanup, 2), "ownership/retry-after-review");
        var legacy = Setup();
        using (var child = Child(legacy, "update", "before-commit-replace")) Finish(child, 93);
        // Emulate an R8 transaction. It has no R9 owner or stage stamp, and its temporary
        // commit candidate uses a random suffix. All journal and receipt evidence must remain valid.
        File.Delete(Directory.GetFiles(Tx(legacy), "*.active").Single());
        File.Delete(Path.Combine(Dir(legacy), "stage.id"));
        File.Move(Directory.GetFiles(Dir(legacy), "journal.json.tmp-*").Single(),
            Path.Combine(Dir(legacy), "journal.json.tmp-" + Guid.NewGuid().ToString("N")));
        using (var child = Child(legacy, "recover", "cleanup-record-published")) Finish(child, 93);
        Check(Installer.Recover(legacy) is { Ok: true, Recovered: true } && Final(legacy, 1),
            "ownership/R8-legacy-journal-and-interrupted-cleanup");
    }

    private static void Paths()
    {
        var root = Setup();
        var lockFile = Path.Combine(root, ".ntl", "installer", "workspace.lock");
        var savedLock = Root();
        var swapped = Inject(root, "update", p =>
        {
            if (p != "before-lock-open") return;
            File.Move(lockFile, savedLock);
            using var replacement = File.Create(lockFile);
        });
        Check(swapped is { Ok: false, Changed: false, Recovered: false }
            && swapped.Diagnostics.Any(d => d.Code == NtlmodWorkspaceInstallerCodes.IoFailure)
            && File.Exists(savedLock) && File.Exists(lockFile) && Final(root, 1), "path/lock-replaced-before-open");
        File.Delete(lockFile);
        File.Move(savedLock, lockFile);
        using (var locked = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var rejected = Installer.Uninstall(root, Id);
            Check(!rejected.Ok && !rejected.Changed && rejected.Diagnostics.Any(d => d.Code == NtlmodWorkspaceInstallerCodes.Busy)
                && Final(root, 1), "path/legacy-share-lock", Codes(rejected));
        }
        bool lockPinned = false;
        var lockResult = Inject(root, "recover", p =>
        {
            if (p != "installer-locked") return;
            try { File.Move(lockFile, savedLock); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lockPinned = true; }
        });
        Check(lockPinned && lockResult.Ok && !File.Exists(savedLock) && Final(root, 1), "path/lock-pinned");
        File.Delete(lockFile);
        var occupied = Inject(root, "uninstall", p =>
        {
            if (p == "before-lock-open") File.WriteAllText(lockFile, "foreign lock");
        });
        Check(!occupied.Ok && File.ReadAllText(lockFile) == "foreign lock"
            && !Installer.Recover(root).Ok && Final(root, 1), "path/lock-collision-preserved");

        root = Setup();
        var blocked = new List<string>();
        var result = Inject(root, "update", p =>
        {
            if (p != "before-commit-replace") return;
            foreach (var path in new[] { root, Path.Combine(root, ".ntl"), Path.Combine(root, "mods"),
                Path.Combine(root, ".ntl", "installer"), Tx(root), Dir(root), Path.GetDirectoryName(Receipt(root))! })
            {
                try { Directory.Move(path, path + "-swapped"); }
                catch (Exception error) when (error is UnauthorizedAccessException or IOException)
                { blocked.Add(Path.GetFileName(path)); continue; }
                Directory.Move(path + "-swapped", path);
            }
        });
        Check(result.Ok && blocked.Count == 7 && Final(root, 2), "path/pinned-root-and-parents", string.Join(",", blocked));

        foreach (var kind in new[] { "stage", "backup" })
        {
            root = Setup();
            var outside = Root();
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "marker"), "keep");
            var before = Tree(outside);
            var moved = Root();
            var link = "";
            var created = false;
            string detail = "";
            var outcome = Inject(root, "update", p =>
            {
                if (kind == "backup" && p == "before-commit-replace") throw new IOException("begin rollback");
                if (p != (kind == "stage" ? "before-new-rename" : "before-rollback-old")) return;
                link = Path.Combine(Dir(root), kind == "stage" ? "new" : "old");
                Directory.Move(link, moved);
                created = TryCreateJunction(link, outside, out detail);
            });
            if (created)
            {
                try
                {
                    Check(!outcome.Ok && !outcome.Changed && !outcome.Recovered && !Installer.Recover(root).Ok
                        && Tree(outside) == before && Directory.Exists(moved), $"path/{kind}-swap", Codes(outcome));
                }
                finally { Directory.Delete(link); }
            }
            else if (!Directory.Exists(moved)) Check(false, "path/" + kind + "-hook-not-reached", Codes(outcome));
            else { skips++; Console.WriteLine($"SKIP {kind} junction :: {detail}"); }
            if (Directory.Exists(moved)) Directory.Move(moved, link);
            Check(Installer.Recover(root).Ok && Final(root, 1), "path/" + kind + "-retry");
        }

        foreach (var kind in new[] { "journal", "receipt", "receipt-temp", "journal-temp" })
        {
            root = Setup();
            var original = Root();
            var replaced = "";
            var outcome = Inject(root, "update", p =>
            {
                if (p != (kind.StartsWith("journal", StringComparison.Ordinal) ? "before-commit-replace" : "before-receipt-replace")
                    || replaced.Length != 0) return;
                replaced = kind switch
                {
                    "journal" => Path.Combine(Dir(root), "journal.json"),
                    "journal-temp" => Directory.GetFiles(Dir(root), "journal.json.tmp-*").Single(),
                    "receipt-temp" => Directory.GetFiles(Path.GetDirectoryName(Receipt(root))!, "*.tmp-*").Single(),
                    _ => Receipt(root)
                };
                File.Move(replaced, original);
                File.WriteAllText(replaced, "foreign");
            });
            var before = Tree(root);
            Check(outcome is { Ok: false, Recovered: false, Changed: false } && !Installer.Recover(root).Ok
                && Tree(root) == before && File.ReadAllText(replaced) == "foreign"
                && Directory.Exists(Path.Combine(Dir(root), "old")), $"path/{kind}-swap", Codes(outcome));
            File.Delete(replaced);
            File.Move(original, replaced);
            Check(Installer.Recover(root) is { Ok: true, Recovered: true } && Final(root, 1), $"path/{kind}-retry");
        }

        root = Setup();
        var package = PackagePath(2);
        bool denied = false;
        var update = Inject(root, "update", p =>
        {
            if (p != "transaction-created") return;
            try { File.Move(package, package + ".other"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { denied = true; }
        });
        Check(denied && update.Ok && Final(root, 2), "package/locked-through-stage-and-receipt");
        var outer = Root();
        Directory.CreateDirectory(outer);
        var junction = Path.Combine(outer, "linked");
        if (TryCreateJunction(junction, scratch, out var reason))
        {
            try
            {
                var before = Tree(root);
                var alias = Path.Combine(junction, Path.GetFileName(root));
                Check(!Installer.Uninstall(alias, Id).Ok && !Installer.Install(Setup(false),
                    Path.Combine(junction, Path.GetFileName(package))).Ok && Tree(root) == before,
                    "path/workspace-and-package-parent-junction");
            }
            finally { Directory.Delete(junction); }
        }
        else { skips++; Console.WriteLine($"SKIP workspace-parent junction :: {reason}"); }
    }

    private static bool TryCreateJunction(string link, string target, out string detail)
    {
        detail = "";
        try
        {
            using var cmd = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe", UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "/c", "mklink", "/J", link, target },
            });
            if (cmd is null) { detail = "cmd.exe unavailable"; return false; }
            cmd.WaitForExit();
            detail = cmd.StandardOutput.ReadToEnd() + cmd.StandardError.ReadToEnd();
            return cmd.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception ex) { detail = ex.GetType().Name + ": " + ex.Message; return false; }
    }

    private static string Package(string id, string version, string contents)
    {
        var path = Path.Combine(scratch, id + "-" + version + ".ntlmod");
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);
        var manifest = $"{{\"manifestVersion\":2,\"id\":\"{id}\",\"name\":\"Test Mod\",\"version\":\"{version}\",\"resources\":[{{\"path\":\"assets/shared.txt\"}}]}}";
        WriteEntry(zip, "ntlmod.json", manifest);
        WriteEntry(zip, "assets/shared.txt", contents);
        return path;
    }

    private static void WriteEntry(ZipArchive zip, string name, string contents)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(contents);
    }

    private static string Tree(string root) => !Directory.Exists(root) ? "<absent>" :
        string.Join("\n", Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal).Select(p => Path.GetRelativePath(root, p) + "|" +
                (Directory.Exists(p) ? "dir" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))))));

    private static string Codes(NtlmodWorkspaceInstallResult result) => string.Join(",", result.Diagnostics.Select(d => d.Code + ":" + d.Message));
    private static void SetFault(Action<string>? callback) => FaultField.SetValue(null, callback);
    private static void Check(bool ok, string label, string detail = "")
    {
        checks++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label + (detail.Length == 0 ? "" : " :: " + detail));
        if (!ok) failures++;
    }
}
'@
Set-Content -LiteralPath (Join-Path $tempRoot 'Program.cs') -Value $program -Encoding utf8
Write-Output "dotnet: $dotnetPath"
Write-Output "work: $tempRoot"
try {
    $selection = if ($PathsOnly) { '--paths-only' }
    if ($selection) {
        & $dotnetPath run --project (Join-Path $tempRoot 'installer-test.csproj') --configuration Debug -- $selection
    } else {
        & $dotnetPath run --project (Join-Path $tempRoot 'installer-test.csproj') --configuration Debug
    }
    $testExit = $LASTEXITCODE
    if ($testExit -ne 0) { Write-Output "Task148 harness exit: $testExit"; exit $testExit }
} finally {
    if ($Keep) { Write-Output "KEPT $tempRoot" }
    elseif (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force }
}
