<#
.SYNOPSIS
    Task148 isolated tests for install, update, uninstall, fault recovery and concurrency.
.DESCRIPTION
    Builds a temporary harness against the production Builder project. All Workspace, package,
    receipt, junction and crash fixtures are created beneath a unique temporary directory.
    Exit codes: 0 = all checks passed; 1 = check failures; 2 = environment/build failure.
#>
[CmdletBinding()]
param([string] $RepoRoot, [switch] $Keep)

$ErrorActionPreference = 'Stop'
if (-not $RepoRoot) { $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')) }
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnetPath)) { Write-Output 'BLOCKED: .NET SDK executable is unavailable'; exit 2 }
if (-not $env:NTL_UTMT_DIR -or -not (Test-Path -LiteralPath (Join-Path $env:NTL_UTMT_DIR 'UndertaleModLib.dll'))) {
    Write-Output 'BLOCKED: set NTL_UTMT_DIR to a UTMT directory containing UndertaleModLib.dll'; exit 2
}
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-workspace-installer-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $tempRoot
$repoXml = [Security.SecurityElement]::Escape([IO.Path]::GetFullPath($RepoRoot))
$csproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings><AssemblyName>ntl-workspace-installer-test</AssemblyName></PropertyGroup>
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
using System.Security.Cryptography;

internal static class Program
{
    private static int checks, failures, skips;
    private static string scratch = "";
    private static readonly FieldInfo FaultField = typeof(NtlmodWorkspaceInstaller).GetField("FaultInjectionHook", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "crash-worker") return CrashWorker(args);
        scratch = Path.Combine(Path.GetTempPath(), "ntl-installer-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try { Run(); }
        catch (Exception ex) { Check(false, "harness exception", ex.ToString()); }
        try { Directory.Delete(scratch, true); }
        catch (Exception ex) { Check(false, "fixture cleanup", ex.Message); }
        Console.WriteLine($"CHECKS {checks}; FAILURES {failures}; SKIPPED {skips}");
        return failures == 0 ? 0 : 1;
    }

    private static void Run()
    {
        var v1 = Package("test-mod", "1.0.0", "version-one");
        var v11 = Package("test-mod", "1.1.0", "version-one-point-one");
        var v2 = Package("test-mod", "2.0.0", "version-two");
        var otherId = Package("other-id", "1.0.0", "wrong-identity");
        var missingResource = PackageMissingResource();

        TestBarrier(v1, v2);
        TestInvalidJournal(v1, v2);
        TestLockedReplacement(v1, v2);
        TestInterruptedRollback(v1, v2);

        var committedRoot = Workspace("committed-boundary");
        Check(NtlmodWorkspaceInstaller.Install(committedRoot, v1).Ok, "committed-boundary fixture initial install");
        SetFault(point => { if (point == "committed") throw new IOException("injected post-commit interruption"); });
        var committedUpdate = NtlmodWorkspaceInstaller.Update(committedRoot, "test-mod", v11);
        SetFault(null);
        Check(committedUpdate.Ok && committedUpdate.Changed && ReadPayload(committedRoot, "test-mod") == "version-one-point-one"
            && Has(committedUpdate, NtlmodWorkspaceInstallerCodes.PostCommitInterruption),
            "post-commit interruption reports committed Update and preserves new version", Codes(committedUpdate));
        SetFault(point => { if (point == "committed") throw new IOException("injected post-commit interruption"); });
        var committedUninstall = NtlmodWorkspaceInstaller.Uninstall(committedRoot, "test-mod");
        SetFault(null);
        Check(committedUninstall.Ok && committedUninstall.Changed && !Directory.Exists(Path.Combine(committedRoot, "mods", "test-mod"))
            && Has(committedUninstall, NtlmodWorkspaceInstallerCodes.PostCommitInterruption),
            "post-commit interruption reports committed Uninstall", Codes(committedUninstall));

        var initializeFailureRoot = Workspace("initialize-failure");
        SetFault(point => { if (point == "transaction-initialize") throw new IOException("injected initial journal failure"); });
        var initializeFailure = NtlmodWorkspaceInstaller.Install(initializeFailureRoot, v1);
        SetFault(null);
        Check(!initializeFailure.Ok && !Directory.Exists(Path.Combine(initializeFailureRoot, "mods", "test-mod"))
            && !Directory.EnumerateFileSystemEntries(Path.Combine(initializeFailureRoot, ".ntl", "installer", "transactions")).Any(),
            "initial journal failure removes empty transaction directory", Codes(initializeFailure));

        var root = Workspace("main", withConflictMod: true);
        var installed = NtlmodWorkspaceInstaller.Install(root, v1);
        Check(installed.Ok && installed.Changed, "Install publishes validated package", Codes(installed));
        Check(ReadPayload(root, "test-mod") == "version-one", "Install copies payload bytes");
        Check(installed.Conflicts.Any(d => d.Code == "COEX-RESOURCE-CONFLICT"), "Install reports potential resource conflict without selecting a winner");
        var duplicate = NtlmodWorkspaceInstaller.Install(root, v1);
        Check(!duplicate.Ok && Has(duplicate, NtlmodWorkspaceInstallerCodes.TargetExists), "repeat Install does not overwrite managed target", Codes(duplicate));

        var same = NtlmodWorkspaceInstaller.Update(root, "test-mod", v1);
        Check(same.Ok && !same.Changed && Has(same, "INST-SAME-VERSION-UNCHANGED"), "same-version identical update is a no-op", Codes(same));
        var wrong = NtlmodWorkspaceInstaller.Update(root, "test-mod", otherId);
        Check(!wrong.Ok && Has(wrong, NtlmodWorkspaceInstallerCodes.IdentityMismatch), "Update rejects identity changes", Codes(wrong));
        var downgraded = NtlmodWorkspaceInstaller.Update(root, "test-mod", v1);
        Check(downgraded.Ok && !downgraded.Changed, "equal version remains a no-op after identity rejection", Codes(downgraded));

        var updated = NtlmodWorkspaceInstaller.Update(root, "test-mod", v11);
        Check(updated.Ok && updated.Changed && ReadPayload(root, "test-mod") == "version-one-point-one", "Update publishes a higher version", Codes(updated));
        var downgrade = NtlmodWorkspaceInstaller.Update(root, "test-mod", v1);
        Check(!downgrade.Ok && Has(downgrade, NtlmodWorkspaceInstallerCodes.DowngradeRefused), "Update explicitly refuses downgrade", Codes(downgrade));

        var payload = PayloadPath(root, "test-mod");
        File.WriteAllText(payload, "external-edit");
        var external = NtlmodWorkspaceInstaller.Uninstall(root, "test-mod");
        Check(!external.Ok && Has(external, NtlmodWorkspaceInstallerCodes.ExternalModification) && File.Exists(payload), "Uninstall preserves externally modified files", Codes(external));
        File.WriteAllText(payload, "version-one-point-one");

        NtlmodWorkspaceInstallResult locked;
        using (var held = new FileStream(payload, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            locked = NtlmodWorkspaceInstaller.Update(root, "test-mod", v2);
        }
        Check(!locked.Ok && File.Exists(payload) && ReadPayload(root, "test-mod") == "version-one-point-one", "locked target file blocks Update without changing content", Codes(locked));

        SetFault(point => { if (point == "old-moved") throw new IOException("injected replacement failure"); });
        var failedUpdate = NtlmodWorkspaceInstaller.Update(root, "test-mod", v2);
        SetFault(null);
        Check(!failedUpdate.Ok && ReadPayload(root, "test-mod") == "version-one-point-one", "failed replacement restores the prior version", Codes(failedUpdate));

        string? stagedFile = null;
        byte[]? stagedBytes = null;
        SetFault(point =>
        {
            if (point != "prepared") return;
            var transactions = Path.Combine(root, ".ntl", "installer", "transactions");
            var transaction = Directory.GetDirectories(transactions).Single();
            stagedFile = Path.Combine(transaction, "new", "assets", "shared.txt");
            stagedBytes = File.ReadAllBytes(stagedFile);
            File.WriteAllText(stagedFile, "staging-tamper");
        });
        var tamperedStage = NtlmodWorkspaceInstaller.Update(root, "test-mod", v2);
        SetFault(null);
        Check(!tamperedStage.Ok && ReadPayload(root, "test-mod") == "version-one-point-one", "staging verification failure restores prior version", Codes(tamperedStage));

        Check(Has(tamperedStage, NtlmodWorkspaceInstallerCodes.RecoveryRequired)
            && File.ReadAllText(stagedFile!) == "staging-tamper" && !NtlmodWorkspaceInstaller.Recover(root).Ok,
            "untrusted stage is preserved and blocks cleanup");
        File.WriteAllBytes(stagedFile!, stagedBytes!);
        Check(NtlmodWorkspaceInstaller.Recover(root) is { Ok: true, Recovered: true }
            && ReadPayload(root, "test-mod") == "version-one-point-one",
            "verified stage repair permits cleanup without displacing prior version");

        var blockedTarget = Path.Combine(root, "mods", "test-mod");
        SetFault(point =>
        {
            if (point != "old-moved") return;
            Directory.CreateDirectory(blockedTarget);
            File.WriteAllText(Path.Combine(blockedTarget, "foreign.txt"), "preserve");
            throw new IOException("injected backup restoration obstruction");
        });
        var blockedRestore = NtlmodWorkspaceInstaller.Update(root, "test-mod", v2);
        SetFault(null);
        Check(!blockedRestore.Ok && Has(blockedRestore, NtlmodWorkspaceInstallerCodes.RecoveryRequired)
            && File.ReadAllText(Path.Combine(blockedTarget, "foreign.txt")) == "preserve",
            "failed backup restoration preserves obstruction and recoverable backup", Codes(blockedRestore));
        Directory.Delete(blockedTarget, true);
        var restoredAfterObstruction = NtlmodWorkspaceInstaller.Recover(root);
        Check(restoredAfterObstruction.Ok && restoredAfterObstruction.Recovered
            && ReadPayload(root, "test-mod") == "version-one-point-one",
            "subsequent recovery restores backup after obstruction is removed", Codes(restoredAfterObstruction));

        var crashRoot = Workspace("crash");
        Check(NtlmodWorkspaceInstaller.Install(crashRoot, v1).Ok, "crash fixture initial install");
        var assembly = Assembly.GetExecutingAssembly().Location;
        var processPath = Environment.ProcessPath ?? "dotnet";
        var childArgs = new ProcessStartInfo { FileName = processPath, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) childArgs.ArgumentList.Add(assembly);
        childArgs.ArgumentList.Add("crash-worker");
        childArgs.ArgumentList.Add(crashRoot);
        childArgs.ArgumentList.Add(v11);
        using (var child = Process.Start(childArgs)!)
        {
            var stdout = child.StandardOutput.ReadToEnd();
            var stderr = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Check(child.ExitCode == 93, "child process stops after durable publish journal", $"exit={child.ExitCode}; {stdout} {stderr}");
        }
        var recovery = NtlmodWorkspaceInstaller.Recover(crashRoot);
        Check(recovery.Ok && recovery.Recovered && ReadPayload(crashRoot, "test-mod") == "version-one", "restart recovery restores old version after process interruption", Codes(recovery));
        Check(!Directory.EnumerateFileSystemEntries(Path.Combine(crashRoot, ".ntl", "installer", "transactions")).Any(), "recovery removes completed transaction scratch");

        SetFault(point => { if (point == "entry-write") throw new IOException("injected disk write failure"); });
        var failedStageRoot = Workspace("stage-failure");
        var failedInstall = NtlmodWorkspaceInstaller.Install(failedStageRoot, v1);
        SetFault(null);
        Check(!failedInstall.Ok && !Directory.Exists(Path.Combine(failedStageRoot, "mods", "test-mod")), "staging I/O failure leaves no partial installed Mod", Codes(failedInstall));

        SetFault(point => { if (point == "entry-flush") throw new IOException("injected staging flush failure"); });
        var failedFlushRoot = Workspace("flush-failure");
        var failedFlush = NtlmodWorkspaceInstaller.Install(failedFlushRoot, v1);
        SetFault(null);
        Check(!failedFlush.Ok && !Directory.Exists(Path.Combine(failedFlushRoot, "mods", "test-mod"))
            && !Directory.EnumerateFileSystemEntries(Path.Combine(failedFlushRoot, ".ntl", "installer", "transactions")).Any(),
            "staging flush failure leaves no partial Mod or transaction scratch", Codes(failedFlush));

        SetFault(point => { if (point == "old-moved") throw new IOException("injected uninstall interruption"); });
        var failedUninstall = NtlmodWorkspaceInstaller.Uninstall(root, "test-mod");
        SetFault(null);
        Check(!failedUninstall.Ok && ReadPayload(root, "test-mod") == "version-one-point-one", "failed Uninstall restores managed directory", Codes(failedUninstall));

        var uninstall = NtlmodWorkspaceInstaller.Uninstall(root, "test-mod");
        Check(uninstall.Ok && uninstall.Changed && !Directory.Exists(Path.Combine(root, "mods", "test-mod")), "Uninstall removes only a verified managed Mod", Codes(uninstall));
        Check(File.Exists(Path.Combine(root, "mods", "other", "ntlmod.json")), "Uninstall leaves other Mods untouched");

        var raceRoot = Workspace("concurrent");
        var tasks = new[] { Task.Run(() => NtlmodWorkspaceInstaller.Install(raceRoot, v1)), Task.Run(() => NtlmodWorkspaceInstaller.Install(raceRoot, v11)) };
        Task.WaitAll(tasks);
        var successes = tasks.Count(t => t.Result.Ok);
        Check(successes == 1 && Directory.Exists(Path.Combine(raceRoot, "mods", "test-mod")), "concurrent installs serialize and publish at most one target", string.Join(" | ", tasks.Select(t => Codes(t.Result))));

        TestReparsePoint(v1);
        TestStageReparse(v1);
        var invalid = NtlmodWorkspaceInstaller.Install(Workspace("invalid-package"), Path.Combine(scratch, "missing.ntlmod"));
        Check(!invalid.Ok && Has(invalid, NtlmodWorkspaceInstallerCodes.PackageInvalid), "missing package returns structured validation error", Codes(invalid));
        var missingResourceResult = NtlmodWorkspaceInstaller.Install(Workspace("missing-resource"), missingResource);
        Check(!missingResourceResult.Ok && Has(missingResourceResult, NtlmodWorkspaceInstallerCodes.PackageInvalid)
            && !Directory.Exists(Path.Combine(scratch, "missing-resource", "mods", "test-mod")),
            "package with missing required resource is rejected before publication", Codes(missingResourceResult));
    }

    private static string Transactions(string root) => Path.Combine(root, ".ntl", "installer", "transactions");
    private static string Receipt(string root) => Path.Combine(root, ".ntl", "installer", "receipts", "test-mod.json");
    private static string Target(string root) => Path.Combine(root, "mods", "test-mod");
    private static string Journal(string root) => Path.Combine(Directory.GetDirectories(Transactions(root)).Single(), "journal.json");
    private static string Tree(string root) => !Directory.Exists(root) ? "<absent>" :
        string.Join("\n", Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal).Select(p => Path.GetRelativePath(root, p) + "|" +
                (Directory.Exists(p) ? "dir" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))))));

    private static NtlmodWorkspaceInstallResult WithFault(Action<string> hook, Func<NtlmodWorkspaceInstallResult> run)
    {
        SetFault(hook);
        try { return run(); }
        finally { SetFault(null); }
    }

    private static void TestBarrier(string v1, string v2)
    {
        foreach (var op in new[] { "install", "update", "uninstall" })
        foreach (var mode in new[] { "before", "rollback-fails", "after", "cleanup-fails" })
        {
            var label = "barrier/" + op + "/" + mode;
            var root = Workspace(op + "-" + mode);
            if (op != "install" && !NtlmodWorkspaceInstaller.Install(root, v1).Ok) throw new Exception("fixture setup");
            var before = Tree(root);
            var priorTarget = Tree(Target(root));
            var beforeCommit = mode is "before" or "rollback-fails";
            var pending = mode is "rollback-fails" or "cleanup-fails";
            var point = beforeCommit ? "before-commit-replace" : "committed";
            bool reached = false;
            string? inFlight = null;
            var result = WithFault(p =>
            {
                if (p == point)
                {
                    reached = true;
                    var journal = Journal(root);
                    var dir = Path.GetDirectoryName(journal)!;
                    var state = JsonNode.Parse(File.ReadAllText(journal))!["state"]!.GetValue<string>();
                    Check(state == (beforeCommit ? "receipt-published" : "committed")
                        && Directory.GetFiles(dir, "journal.json.tmp-*").Length == (beforeCommit ? 1 : 0)
                        && Tree(Path.Combine(dir, "old")) == priorTarget && !Directory.Exists(Path.Combine(dir, "new")),
                        label + "/published-state-and-backup");
                    Check(op == "uninstall" ? !Directory.Exists(Target(root)) && !File.Exists(Receipt(root)) :
                        ReadPayload(root, "test-mod") == "version-two" && File.ReadAllText(Receipt(root)).Contains("2.0.0")
                        && File.ReadAllText(Path.Combine(Target(root), "ntlmod.json")).Contains("2.0.0"),
                        label + "/live-files-and-receipt");
                    inFlight = Tree(Target(root)) + File.ReadAllText(journal) +
                        (File.Exists(Receipt(root)) ? File.ReadAllText(Receipt(root)) : "");
                    if (mode != "cleanup-fails") throw new IOException("simulated " + point);
                }
                if ((mode == "rollback-fails" && p == "rollback") || (mode == "cleanup-fails" && p == "cleanup"))
                    throw new IOException("simulated " + p);
            }, () => op switch
            {
                "install" => NtlmodWorkspaceInstaller.Install(root, v2),
                "update" => NtlmodWorkspaceInstaller.Update(root, "test-mod", v2),
                _ => NtlmodWorkspaceInstaller.Uninstall(root, "test-mod")
            });
            Check(reached && result.ExitCode == (mode == "after" ? 0 : 3) && result.Changed == !beforeCommit
                && result.Recovered == (mode == "before")
                && Has(result, NtlmodWorkspaceInstallerCodes.PostCommitInterruption) == (mode == "after")
                && Has(result, NtlmodWorkspaceInstallerCodes.RecoveryRequired) == pending
                && Has(result, NtlmodWorkspaceInstallerCodes.RecoveryFailed) == pending
                && Has(result, NtlmodWorkspaceInstallerCodes.IoFailure) == beforeCommit, label + "/outcome", Codes(result));
            if (pending)
            {
                var j = Journal(root);
                Check(Tree(Path.Combine(Path.GetDirectoryName(j)!, "old")) == priorTarget && inFlight ==
                    Tree(Target(root)) + File.ReadAllText(j) + (File.Exists(Receipt(root)) ? File.ReadAllText(Receipt(root)) : ""),
                    label + "/failed-recovery-preserves-journal-backup-and-live-state");
            }
            var retry = NtlmodWorkspaceInstaller.Recover(root);
            Check(retry.Ok && !retry.Changed && retry.Recovered == pending && Tree(Transactions(root)) == "",
                label + "/retry-and-scratch", Codes(retry));
            if (beforeCommit)
            {
                // A first attempted installation may leave only installer infrastructure.
                Check(op == "install" ? !Directory.Exists(Target(root)) && !File.Exists(Receipt(root)) : Tree(root) == before,
                    label + "/original-tree-restored");
            }
            else
            {
                Check(op == "uninstall" ? !Directory.Exists(Target(root)) && !File.Exists(Receipt(root)) :
                    ReadPayload(root, "test-mod") == "version-two" && NtlmodWorkspaceInstaller.Update(root, "test-mod", v2) is { Ok: true, Changed: false },
                    label + "/committed-result-retained");
            }
        }
    }

    private static void TestLockedReplacement(string v1, string v2)
    {
        if (!OperatingSystem.IsWindows()) { skips++; Console.WriteLine("SKIP Windows share-delete denial"); return; }
        var root = Workspace("locked-journal-replacement");
        if (!NtlmodWorkspaceInstaller.Install(root, v1).Ok) throw new Exception("locked-journal setup");
        var before = Tree(root);
        var initial = Tree(Target(root));
        var receipt = File.ReadAllBytes(Receipt(root));
        FileStream? held = null;
        try
        {
            // Let File.Move itself fail. FileShare.Read permits recovery to re-read the
            // journal but denies both its atomic replacement and final deletion.
            var denied = WithFault(point =>
            {
                if (point == "before-commit-replace")
                    held = File.Open(Journal(root), FileMode.Open, FileAccess.Read, FileShare.Read);
            }, () => NtlmodWorkspaceInstaller.Update(root, "test-mod", v2));
            Check(held != null && !denied.Ok && !denied.Changed && !denied.Recovered
                && Has(denied, NtlmodWorkspaceInstallerCodes.IoFailure) && Has(denied, NtlmodWorkspaceInstallerCodes.RecoveryRequired)
                && !Has(denied, NtlmodWorkspaceInstallerCodes.PostCommitInterruption),
                "journal/real-replace-denied", Codes(denied));
            var j = Journal(root);
            Check(JsonNode.Parse(File.ReadAllText(j))!["state"]!.GetValue<string>() == "receipt-published"
                && Tree(Target(root)) == initial && File.ReadAllBytes(Receipt(root)).SequenceEqual(receipt)
                && Directory.GetFileSystemEntries(Path.GetDirectoryName(j)!).Single() == j,
                "journal/real-replace-restored-original-before-cleanup-retry");
        }
        finally { held?.Dispose(); }
        var retry = NtlmodWorkspaceInstaller.Recover(root);
        Check(retry.Ok && retry.Recovered && Tree(root) == before, "journal/real-replace-cleanup-retried", Codes(retry));
    }

    private static void TestInterruptedRollback(string v1, string v2)
    {
        if (!OperatingSystem.IsWindows()) { skips++; Console.WriteLine("SKIP Windows receipt lock"); return; }
        var root = Workspace("locked-rollback-receipt");
        if (!NtlmodWorkspaceInstaller.Install(root, v1).Ok) throw new Exception("rollback setup");
        var before = Tree(root);
        var prior = Tree(Target(root));
        FileStream? held = null;
        try
        {
            var blocked = WithFault(point =>
            {
                if (point != "before-commit-replace") return;
                held = File.Open(Receipt(root), FileMode.Open, FileAccess.Read, FileShare.Read);
                throw new IOException("commit interrupted with locked receipt");
            }, () => NtlmodWorkspaceInstaller.Update(root, "test-mod", v2));
            var j = Journal(root);
            var tx = Path.GetDirectoryName(j)!;
            Check(!blocked.Ok && !blocked.Changed && !blocked.Recovered && Has(blocked, NtlmodWorkspaceInstallerCodes.RecoveryRequired)
                && JsonNode.Parse(File.ReadAllText(j))!["state"]!.GetValue<string>() == "receipt-published"
                && Tree(Target(root)) == prior && !Directory.Exists(Path.Combine(tx, "old"))
                && File.ReadAllText(Receipt(root)).Contains("2.0.0")
                && File.ReadAllText(Path.Combine(tx, "new", "assets", "shared.txt")) == "version-two",
                "rollback/receipt-blocked-after-old-tree-restored", Codes(blocked));
        }
        finally { held?.Dispose(); }
        var retry = NtlmodWorkspaceInstaller.Recover(root);
        Check(retry.Ok && retry.Recovered && Tree(root) == before, "rollback/retry-restores-receipt-and-cleans-stage", Codes(retry));
    }

    private static void TestInvalidJournal(string v1, string v2)
    {
        var root = Workspace("invalid-journals");
        if (!NtlmodWorkspaceInstaller.Install(root, v1).Ok) throw new Exception("journal fixture");
        var pristine = Tree(root);
        var blocked = WithFault(p =>
        {
            if (p is "before-commit-replace" or "rollback") throw new IOException(p);
        }, () => NtlmodWorkspaceInstaller.Update(root, "test-mod", v2));
        Check(!blocked.Ok && !blocked.Recovered && Has(blocked, NtlmodWorkspaceInstallerCodes.RecoveryRequired),
            "journal/fixture-requires-recovery", Codes(blocked));
        var path = Journal(root);
        var original = File.ReadAllText(path);
        var backup = Path.Combine(Path.GetDirectoryName(path)!, "old");
        var oldFile = Path.Combine(backup, "assets", "shared.txt");
        void Refuse(string name, string code = NtlmodWorkspaceInstallerCodes.TransactionInvalid)
        {
            var before = Tree(root);
            var denied = NtlmodWorkspaceInstaller.Recover(root);
            Check(!denied.Ok && !denied.Changed && !denied.Recovered && denied.ExitCode == 3
                && denied.Diagnostics.Any(d => d.Code == code && d.Fatal) && Tree(root) == before, "journal/" + name, Codes(denied));
        }
        void Mutate(string name, Action<JsonNode> edit)
        {
            var doc = JsonNode.Parse(original)!;
            edit(doc);
            File.WriteAllText(path, doc.ToJsonString());
            Refuse(name);
        }
        Mutate("old-flag-without-receipt", j => j["oldReceipt"] = null);
        Mutate("unexpected-old", j => j["oldReceiptExisted"] = false);
        Mutate("missing-flag", j => j.AsObject().Remove("oldReceiptExisted"));
        Mutate("update-without-new", j => j["newReceipt"] = null);
        Mutate("install-with-old", j => j["operation"] = "install");
        Mutate("uninstall-with-new", j => j["operation"] = "uninstall");
        Mutate("uninstall-publishing", j => { j["operation"] = "uninstall"; j["newReceipt"] = null; j["state"] = "publishing"; });
        Mutate("uninstall-new-moved", j => { j["operation"] = "uninstall"; j["newReceipt"] = null; j["state"] = "new-moved"; });
        Mutate("install-old-moved", j => { j["operation"] = "install"; j["oldReceipt"] = null; j["oldReceiptExisted"] = false; j["state"] = "old-moved"; });
        Mutate("wrong-id", j => j["oldReceipt"]!["modId"] = "other-id");
        Mutate("wrong-new-id", j => j["newReceipt"]!["modId"] = "other-id");
        Mutate("downgrade", j => j["oldReceipt"]!["version"] = "9.0.0");
        Mutate("bad-version", j => j["oldReceipt"]!["version"] = "not-semver");
        Mutate("null-sha", j => j["oldReceipt"]!["files"]![0]!["sha256"] = null);
        Mutate("bad-sha", j => j["oldReceipt"]!["files"]![0]!["sha256"] = new string('z', 64));
        Mutate("bad-length", j => j["oldReceipt"]!["files"]![0]!["length"] = -1);
        Mutate("unsafe-file", j => j["oldReceipt"]!["files"]![0]!["path"] = "../escape");
        Mutate("missing-parent", j => j["oldReceipt"]!["directories"]!.AsArray().Clear());
        Mutate("case-alias", j => j["oldReceipt"]!["directories"]!.AsArray().Add("ASSETS"));
        Mutate("file-dir-collision", j => j["newReceipt"]!["directories"]!.AsArray().Add("ntlmod.json"));
        Mutate("empty-inventory", j => j["newReceipt"]!["files"]!.AsArray().Clear());
        Mutate("wrong-target", j => j["targetRelative"] = "mods/other-id");
        Mutate("wrong-receipt", j => j["receiptRelative"] = ".ntl/installer/receipts/other-id.json");
        Mutate("wrong-tx", j => j["id"] = Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "{\"state\":\"committed\"," + original[1..]);
        Refuse("duplicate-key");
        File.WriteAllText(path, "{");
        Refuse("broken-json");
        File.Delete(path);
        Refuse("missing-journal");
        File.WriteAllText(path, original);
        var stage = Path.Combine(Path.GetDirectoryName(path)!, "new");
        var beforeLink = Tree(root);
        if (OperatingSystem.IsWindows() && TryCreateJunction(stage, backup, out _))
        {
            try
            {
                var deniedLink = NtlmodWorkspaceInstaller.Recover(root);
                Check(!deniedLink.Ok && Has(deniedLink, NtlmodWorkspaceInstallerCodes.RecoveryFailed)
                    && Directory.Exists(stage), "journal/reparse-stage-points-to-only-backup", Codes(deniedLink));
            }
            finally { Directory.Delete(stage); }
            Check(Tree(root) == beforeLink, "journal/reparse-stage-all-trees-preserved");
        }
        else { skips++; Console.WriteLine("SKIP journal/reparse-stage: Windows junction unavailable"); }
        var pristineBackup = File.ReadAllBytes(oldFile);
        File.WriteAllText(oldFile, "corrupt");
        Refuse("tampered-only-backup", NtlmodWorkspaceInstallerCodes.RecoveryFailed);
        File.WriteAllBytes(oldFile, pristineBackup);
        var receipt = File.ReadAllText(Receipt(root));
        File.WriteAllText(Receipt(root), receipt.Replace("2.0.0", "2.1.0"));
        Refuse("foreign-receipt", NtlmodWorkspaceInstallerCodes.RecoveryFailed);
        File.WriteAllText(Receipt(root), receipt);
        File.WriteAllText(Receipt(root), JsonNode.Parse(original)!["oldReceipt"]!.ToJsonString());
        Refuse("receipt-published-with-stale-receipt", NtlmodWorkspaceInstallerCodes.RecoveryFailed);
        File.WriteAllText(Receipt(root), receipt);
        var snapshot = Tree(root);
        using (var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var denied = NtlmodWorkspaceInstaller.Recover(root);
            Check(!denied.Ok && denied.Diagnostics.Any(d => d.Fatal && d.Code == NtlmodWorkspaceInstallerCodes.TransactionInvalid),
                "journal/locked-journal-refused", Codes(denied));
        }
        Check(Tree(root) == snapshot, "journal/locked-no-mutation");
        var retry = NtlmodWorkspaceInstaller.Recover(root);
        Check(retry.Ok && retry.Recovered && Tree(root) == pristine, "journal/restored-exact-original-after-repair", Codes(retry));
    }

    private static int CrashWorker(string[] args)
    {
        var root = args[1];
        var package = args[2];
        SetFault(point => { if (point == "new-moved") Environment.Exit(93); });
        _ = NtlmodWorkspaceInstaller.Update(root, "test-mod", package);
        return 94;
    }

    private static void TestReparsePoint(string package)
    {
        if (!OperatingSystem.IsWindows()) { skips++; Console.WriteLine("SKIP reparse-point junction :: harness creates Windows junctions only"); return; }
        var root = Workspace("reparse");
        var target = Path.Combine(scratch, "junction-target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "marker.txt"), "outside");
        var installer = Path.Combine(root, ".ntl", "installer");
        Directory.CreateDirectory(Path.Combine(installer, "transactions"));
        var link = Path.Combine(installer, "receipts");
        if (!TryCreateJunction(link, target, out var detail))
        { skips++; Console.WriteLine("SKIP reparse-point junction :: " + detail); return; }
        var result = NtlmodWorkspaceInstaller.Install(root, package);
        Check(!result.Ok && Has(result, NtlmodWorkspaceInstallerCodes.ReparsePoint) && File.ReadAllText(Path.Combine(target, "marker.txt")) == "outside",
            "installer rejects reparse path and leaves junction target untouched", Codes(result));
        if (Directory.Exists(link)) Directory.Delete(link);
    }

    private static void TestStageReparse(string package)
    {
        if (!OperatingSystem.IsWindows()) { skips++; Console.WriteLine("SKIP staging reparse-point junction :: harness creates Windows junctions only"); return; }
        var root = Workspace("stage-reparse");
        var outside = Path.Combine(scratch, "stage-junction-target");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "marker.txt"), "outside");
        var created = false;
        var detail = "";
        SetFault(point =>
        {
            if (point != "transaction-created") return;
            var transactions = Path.Combine(root, ".ntl", "installer", "transactions");
            var transaction = Directory.GetDirectories(transactions).Single();
            created = TryCreateJunction(Path.Combine(transaction, "new"), outside, out detail);
        });
        var result = NtlmodWorkspaceInstaller.Install(root, package);
        SetFault(null);
        if (!created) { skips++; Console.WriteLine("SKIP staging reparse-point junction :: " + detail); return; }
        Check(!result.Ok && Has(result, NtlmodWorkspaceInstallerCodes.ReparsePoint) && File.ReadAllText(Path.Combine(outside, "marker.txt")) == "outside"
            && !File.Exists(Path.Combine(outside, "assets", "shared.txt")),
            "installer refuses a reparse stage directory without writing outside", Codes(result));
        var junction = Path.Combine(Path.GetDirectoryName(Journal(root))!, "new");
        Check(Has(result, NtlmodWorkspaceInstallerCodes.RecoveryRequired) &&
            File.GetAttributes(junction).HasFlag(FileAttributes.ReparsePoint), "stage-reparse/preserved-for-review");
        // Remove only the junction this test placed, then let the installer clean its transaction.
        Directory.Delete(junction);
        var retry = NtlmodWorkspaceInstaller.Recover(root);
        Check(retry.Ok && retry.Recovered && Tree(Transactions(root)) == "" && !Directory.Exists(Target(root))
            && !File.Exists(Receipt(root)) && File.ReadAllText(Path.Combine(outside, "marker.txt")) == "outside",
            "stage-reparse/retry-after-removing-junction", Codes(retry));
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

    private static string Workspace(string name, bool withConflictMod = false)
    {
        var root = Path.Combine(scratch, name);
        Directory.CreateDirectory(Path.Combine(root, "mods"));
        File.WriteAllText(Path.Combine(root, "workspace.json"), "{\"schemaVersion\":1,\"workspaceId\":\"installer-test\",\"displayName\":\"Installer Test\"}");
        if (withConflictMod)
        {
            var other = Path.Combine(root, "mods", "other", "assets");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(root, "mods", "other", "ntlmod.json"), "{\"manifestVersion\":2,\"id\":\"other\",\"name\":\"Other\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/shared.txt\"}]}");
            File.WriteAllText(Path.Combine(other, "shared.txt"), "other");
        }
        return root;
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

    private static string PackageMissingResource()
    {
        var path = Path.Combine(scratch, "missing-required-resource.ntlmod");
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);
        WriteEntry(zip, "ntlmod.json", "{\"manifestVersion\":2,\"id\":\"test-mod\",\"name\":\"Test Mod\",\"version\":\"1.0.0\",\"resources\":[{\"path\":\"assets/shared.txt\"}]}");
        return path;
    }

    private static void WriteEntry(ZipArchive zip, string name, string contents)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(contents);
    }

    private static string PayloadPath(string root, string id) => Path.Combine(root, "mods", id, "assets", "shared.txt");
    private static string ReadPayload(string root, string id) => File.ReadAllText(PayloadPath(root, id));
    private static bool Has(NtlmodWorkspaceInstallResult result, string code) => result.Diagnostics.Any(d => d.Code == code);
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
    & $dotnetPath run --project (Join-Path $tempRoot 'installer-test.csproj') --configuration Debug
    $testExit = $LASTEXITCODE
    if ($testExit -ne 0) { Write-Output "Task148 harness exit: $testExit"; exit $testExit }
} finally {
    if ($Keep) { Write-Output "KEPT $tempRoot" }
    elseif (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force }
}
