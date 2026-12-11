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
        Console.WriteLine($"CHECKS {checks}; FAILURES {failures}; SKIPPED {skips}");
        try { Directory.Delete(scratch, true); }
        catch (Exception ex) { Console.WriteLine("CLEANUP BLOCKED: " + ex.Message); }
        return failures == 0 ? 0 : 1;
    }

    private static void Run()
    {
        var v1 = Package("test-mod", "1.0.0", "version-one");
        var v11 = Package("test-mod", "1.1.0", "version-one-point-one");
        var v2 = Package("test-mod", "2.0.0", "version-two");
        var otherId = Package("other-id", "1.0.0", "wrong-identity");
        var missingResource = PackageMissingResource();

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

        SetFault(point =>
        {
            if (point != "prepared") return;
            var transactions = Path.Combine(root, ".ntl", "installer", "transactions");
            var transaction = Directory.GetDirectories(transactions).Single();
            File.WriteAllText(Path.Combine(transaction, "new", "assets", "shared.txt"), "staging-tamper");
        });
        var tamperedStage = NtlmodWorkspaceInstaller.Update(root, "test-mod", v2);
        SetFault(null);
        Check(!tamperedStage.Ok && ReadPayload(root, "test-mod") == "version-one-point-one", "staging verification failure restores prior version", Codes(tamperedStage));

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
