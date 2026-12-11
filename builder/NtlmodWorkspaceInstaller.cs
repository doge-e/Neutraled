// Neutraled.Builder.NtlmodWorkspaceInstaller - transactional NTLMOD Workspace install service (P3-R7).
// Status: Proposed - Not Approved - Not Frozen. SHA-256 values below provide byte-integrity checks,
// not publisher authentication or signature verification.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Neutraled.Builder;

public static class NtlmodWorkspaceInstallerCodes
{
    public const string InvalidArgument = "INST-INVALID-ARGUMENT";
    public const string WorkspaceInvalid = "INST-WORKSPACE-INVALID";
    public const string PackageInvalid = "INST-PACKAGE-INVALID";
    public const string IdentityMismatch = "INST-IDENTITY-MISMATCH";
    public const string TargetExists = "INST-TARGET-EXISTS";
    public const string NotManaged = "INST-NOT-MANAGED";
    public const string ExternalModification = "INST-EXTERNAL-MODIFICATION";
    public const string SameVersionChanged = "INST-SAME-VERSION-CHANGED";
    public const string DowngradeRefused = "INST-DOWNGRADE-REFUSED";
    public const string ConflictAnalysis = "INST-CONFLICT-ANALYSIS";
    public const string Busy = "INST-BUSY";
    public const string ReparsePoint = "INST-REPARSE-POINT";
    public const string IoFailure = "INST-IO-FAILURE";
    public const string IntegrityFailure = "INST-INTEGRITY-FAILURE";
    public const string TransactionInvalid = "INST-TRANSACTION-INVALID";
    public const string PostCommitInterruption = "INST-POST-COMMIT-INTERRUPTION";
    public const string RecoveryRequired = "INST-RECOVERY-REQUIRED";
    public const string RecoveryFailed = "INST-RECOVERY-FAILED";
}

public enum NtlmodWorkspaceInstallSeverity { Info = 0, Warning = 1, Error = 2, Fatal = 3 }

public sealed class NtlmodWorkspaceInstallDiagnostic
{
    public string Code { get; init; } = "";
    public NtlmodWorkspaceInstallSeverity Severity { get; init; }
    public string Message { get; init; } = "";
    public string? Path { get; init; }
    public string? ModId { get; init; }
    public bool Fatal { get; init; }
}

public sealed class NtlmodWorkspaceInstallResult
{
    public string Operation { get; init; } = "";
    public string? ModId { get; init; }
    public string? Version { get; init; }
    public string? TargetDirectory { get; init; }
    public bool Changed { get; init; }
    public bool Recovered { get; init; }
    public int ExitCode { get; init; }
    public IReadOnlyList<NtlmodWorkspaceInstallDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceInstallDiagnostic>();
    public IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic> Conflicts { get; init; } = Array.Empty<NtlmodWorkspaceCoexistenceDiagnostic>();
    public bool Ok => ExitCode == 0;
}

/// <summary>
/// Proposed transaction-based installer. Managed Mod files live under mods/&lt;manifest-id&gt;; each
/// operation is serialized by an exclusive workspace lock and journaled beneath .ntl/installer.
/// No operation writes outside the Workspace. An unrecognized or modified target is never deleted.
/// </summary>
public static class NtlmodWorkspaceInstaller
{
    private const string InstallerDirectory = "installer";
    private const string TransactionsDirectory = "transactions";
    private const string ReceiptsDirectory = "receipts";
    private const string LockFile = "workspace.lock";
    private const int JournalVersion = 1;
    private const long MaxEntryBytes = 64L * 1024 * 1024;
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    // Internal fault seam for the isolated test harness. Production leaves this null.
#pragma warning disable CS0649
    internal static Action<string>? FaultInjectionHook;
#pragma warning restore CS0649

    public static NtlmodWorkspaceInstallResult Install(string? workspaceRoot, string? packagePath)
        => Execute(workspaceRoot, "install", packagePath, null);

    public static NtlmodWorkspaceInstallResult Update(string? workspaceRoot, string? modId, string? packagePath)
        => Execute(workspaceRoot, "update", packagePath, modId);

    public static NtlmodWorkspaceInstallResult Uninstall(string? workspaceRoot, string? modId)
        => Execute(workspaceRoot, "uninstall", null, modId);

    public static NtlmodWorkspaceInstallResult Recover(string? workspaceRoot)
        => Execute(workspaceRoot, "recover", null, null);

    private static NtlmodWorkspaceInstallResult Execute(string? rootInput, string operation, string? packagePath, string? requestedId)
    {
        var diagnostics = new List<NtlmodWorkspaceInstallDiagnostic>();
        var conflicts = Array.Empty<NtlmodWorkspaceCoexistenceDiagnostic>();
        var root = NtlmodWorkspacePaths.NormalizeRoot(rootInput);
        if (root is null)
            return Result(operation, null, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.InvalidArgument, NtlmodWorkspaceInstallSeverity.Fatal, "workspace root is invalid", fatal: true));

        var open = NtlmodWorkspace.Open(root);
        if (open.ExitCode >= 3 || open.RootPath is null)
            return Result(operation, null, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.WorkspaceInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                    "Workspace is not usable; installer made no changes", fatal: true));

        var metadataVersion = open.Metadata?.SchemaVersion ?? 0;
        if (!NtlmodWorkspaceSchemaVersion.IsSupported(metadataVersion))
            return Result(operation, null, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.WorkspaceInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                    "workspace metadata schema is not supported by this build: " + metadataVersion, fatal: true));

        if (operation is "install" or "update")
        {
            if (string.IsNullOrWhiteSpace(packagePath))
                return Result(operation, null, null, null, false, false, 3,
                    Add(diagnostics, NtlmodWorkspaceInstallerCodes.InvalidArgument, NtlmodWorkspaceInstallSeverity.Fatal, "package path is required", fatal: true));
        }
        else if (operation == "uninstall" && !NtlmodManifestSemantics.IsValidModId(requestedId))
            return Result(operation, requestedId, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.InvalidArgument, NtlmodWorkspaceInstallSeverity.Fatal, "a valid Mod identity is required", requestedId, fatal: true));

        try
        {
            var installerRoot = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory);
            EnsureSafeDirectory(root, Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName));
            EnsureSafeDirectory(root, installerRoot);
            EnsureSafeDirectory(root, Path.Combine(installerRoot, TransactionsDirectory));
            EnsureSafeDirectory(root, Path.Combine(installerRoot, ReceiptsDirectory));
            using var workspaceLock = AcquireWorkspaceLock(Path.Combine(installerRoot, LockFile));

            var recovered = RecoverPending(root, diagnostics);
            if (diagnostics.Any(d => d.Severity >= NtlmodWorkspaceInstallSeverity.Error))
                return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics, conflicts);
            if (operation == "recover")
                return Result(operation, null, null, null, false, recovered, 0, diagnostics, conflicts);

            EnsureSafeDirectory(root, Path.Combine(root, NtlmodWorkspaceLayout.ModsDirectoryName));

            if (operation is "install" or "update")
            {
                if (!TryReadPackage(packagePath!, out var package, out var packageError))
                {
                    Add(diagnostics, NtlmodWorkspaceInstallerCodes.PackageInvalid, NtlmodWorkspaceInstallSeverity.Error, packageError ?? "package validation failed", packagePath);
                    return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics, conflicts);
                }
                var verifiedPackage = package!;
                using (verifiedPackage)
                {
                    var manifest = verifiedPackage.Container.Manifest!.Manifest!;
                    if (operation == "update" && !string.Equals(manifest.Id, requestedId, StringComparison.Ordinal))
                    {
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.IdentityMismatch, NtlmodWorkspaceInstallSeverity.Error,
                            "update package Mod identity does not match the requested identity", manifest.Id, manifest.Id);
                        return Result(operation, manifest.Id, manifest.Version, TargetPath(root, manifest.Id), false, recovered, 3, diagnostics, conflicts);
                    }
                    var targetId = manifest.Id;
                    var targetPath = TargetPath(root, targetId);
                    var receiptPath = ReceiptPath(root, targetId);
                    var oldReceipt = ReadReceipt(receiptPath, targetId, diagnostics);
                    if (diagnostics.Any(d => d.Severity >= NtlmodWorkspaceInstallSeverity.Error))
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);

                    var sameVersion = false;
                    if (operation == "install")
                    {
                        if (oldReceipt is not null || Exists(targetPath))
                        {
                            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TargetExists, NtlmodWorkspaceInstallSeverity.Error,
                                oldReceipt is null
                                    ? "target already exists; install never adopts or overwrites existing content"
                                    : "Mod identity is already managed; use Update", targetId, targetId);
                            return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                        }
                    }
                    else
                    {
                        if (oldReceipt is null)
                        {
                            Add(diagnostics, NtlmodWorkspaceInstallerCodes.NotManaged, NtlmodWorkspaceInstallSeverity.Error,
                                "Mod has no valid installer receipt; update refuses to adopt it", targetId, targetId);
                            return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                        }
                        if (!VerifyTree(targetPath, oldReceipt, out var verifyError))
                        {
                            Add(diagnostics, NtlmodWorkspaceInstallerCodes.ExternalModification, NtlmodWorkspaceInstallSeverity.Error,
                                "managed Mod was modified or cannot be verified: " + verifyError, targetId, targetId);
                            return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                        }
                        if (!NtlmodSemVer.TryParse(oldReceipt.Version, out var oldVersion, out var versionError))
                            throw new InvalidDataException("managed receipt has an invalid SemVer value: " + versionError);
                        var comparison = manifest.ParsedVersion!.Value.CompareTo(oldVersion);
                        sameVersion = comparison == 0;
                        if (comparison < 0)
                        {
                            Add(diagnostics, NtlmodWorkspaceInstallerCodes.DowngradeRefused, NtlmodWorkspaceInstallSeverity.Error,
                                "downgrade is refused by the current proposed installer policy", targetId, targetId);
                            return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                        }
                    }

                    InstallerReceipt newReceipt;
                    try { newReceipt = ReceiptFromPackage(verifiedPackage, targetId); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.PackageInvalid, NtlmodWorkspaceInstallSeverity.Error,
                            "package payload failed bounded integrity validation: " + Describe(ex), packagePath, targetId);
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                    }
                    if (operation == "update" && sameVersion)
                    {
                        if (ReceiptContentEquals(newReceipt, oldReceipt!))
                        {
                            Add(diagnostics, "INST-SAME-VERSION-UNCHANGED", NtlmodWorkspaceInstallSeverity.Info,
                                "same-version package is byte-identical; no files were changed", targetId, targetId);
                            return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 0, diagnostics, conflicts);
                        }
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.SameVersionChanged, NtlmodWorkspaceInstallSeverity.Error,
                            "same Mod version contains different bytes; update is refused", targetId, targetId);
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                    }

                    var index = new NtlmodResourceManager(root, open).BuildIndex();
                    var candidate = new NtlmodWorkspaceMod
                    {
                        DirectoryName = "mods/" + targetId,
                        RootPath = targetPath,
                        ManifestPath = Path.Combine(targetPath, "ntlmod.json"),
                        Manifest = manifest,
                        ManifestResult = verifiedPackage.Container.Manifest,
                        Ok = true,
                    };
                    var analysisMods = open.Mods.Where(m => !string.Equals(m.Id, targetId, StringComparison.Ordinal)).Append(candidate).ToArray();
                    conflicts = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(analysisMods, index).Diagnostics.ToArray();
                    // Potential conflicts are returned to the caller. This installer places each Mod in
                    // its identity directory and does not apply overwrite/load-order policy.
                    foreach (var conflict in conflicts.Where(c => c.Severity >= NtlmodWorkspaceSeverity.Error))
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.ConflictAnalysis, NtlmodWorkspaceInstallSeverity.Warning,
                            conflict.Code + ": " + conflict.Message, conflict.ResourcePath, conflict.ModIds.FirstOrDefault());

                    var tx = NewTransaction(root, operation, targetId, targetPath, receiptPath, oldReceipt, oldReceipt is not null, newReceipt, diagnostics);
                    if (tx is null)
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                    try
                    {
                        Fault("transaction-created");
                        StagePackage(root, verifiedPackage, tx.StagePath, newReceipt, diagnostics);
                        tx.Journal.State = "prepared";
                        WriteJournal(tx.JournalPath, tx.Journal);
                        Fault("prepared");
                        if (oldReceipt is not null)
                        {
                            EnsureSafeDirectory(root, tx.DirectoryPath);
                            Directory.Move(targetPath, tx.BackupPath);
                            tx.Journal.State = "old-moved";
                            WriteJournal(tx.JournalPath, tx.Journal);
                            Fault("old-moved");
                        }
                        EnsureSafeDirectory(root, Path.GetDirectoryName(targetPath)!);
                        if (!VerifyTree(tx.StagePath, newReceipt, out var stageError))
                            throw new IOException("staged tree changed before publication: " + stageError);
                        tx.Journal.State = "publishing";
                        WriteJournal(tx.JournalPath, tx.Journal);
                        Directory.Move(tx.StagePath, targetPath);
                        tx.Journal.State = "new-moved";
                        WriteJournal(tx.JournalPath, tx.Journal);
                        Fault("new-moved");
                        if (!VerifyTree(targetPath, newReceipt, out var publishError))
                            throw new IOException("published tree verification failed: " + publishError);
                        WriteReceipt(receiptPath, newReceipt);
                        tx.Journal.State = "receipt-published";
                        WriteJournal(tx.JournalPath, tx.Journal);
                        Fault("receipt-published");
                        tx.Journal.State = "committed";
                        WriteJournal(tx.JournalPath, tx.Journal);
                        Fault("committed");
                        CleanupTransaction(tx.DirectoryPath);
                        return Result(operation, targetId, manifest.Version, targetPath, true, recovered, 0, diagnostics, conflicts);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        if (tx.Journal.State == "committed")
                            return FinishCommitted(operation, targetId, manifest.Version, targetPath, recovered, conflicts,
                                diagnostics, tx.DirectoryPath, ex);
                        var failureCode = ex is InstallerReparsePointException ? NtlmodWorkspaceInstallerCodes.ReparsePoint : NtlmodWorkspaceInstallerCodes.IoFailure;
                        Add(diagnostics, failureCode, NtlmodWorkspaceInstallSeverity.Error,
                            "transaction failed: " + Describe(ex), targetId, targetId);
                        if (!RecoverOne(root, tx.DirectoryPath, diagnostics))
                            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                                "transaction remains on disk and needs explicit recovery", tx.DirectoryPath, targetId, true);
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                    }
                }
            }

            return UninstallLocked(root, requestedId!, diagnostics, recovered);
        }
        catch (WorkspaceLockException ex)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.Busy, NtlmodWorkspaceInstallSeverity.Error,
                "another installer operation holds the workspace lock: " + ex.Message, fatal: false);
            return Result(operation, requestedId, null, null, false, false, 3, diagnostics, conflicts);
        }
        catch (InstallerReparsePointException ex)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.ReparsePoint, NtlmodWorkspaceInstallSeverity.Fatal,
                Describe(ex), fatal: true);
            return Result(operation, requestedId, null, null, false, false, 3, diagnostics, conflicts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.IoFailure, NtlmodWorkspaceInstallSeverity.Error, Describe(ex), fatal: true);
            return Result(operation, requestedId, null, null, false, false, 3, diagnostics, conflicts);
        }
    }

    private static NtlmodWorkspaceInstallResult UninstallLocked(string root, string modId,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, bool recovered)
    {
        var target = TargetPath(root, modId);
        var receiptPath = ReceiptPath(root, modId);
        var receipt = ReadReceipt(receiptPath, modId, diagnostics);
        if (diagnostics.Any(d => d.Severity >= NtlmodWorkspaceInstallSeverity.Error))
            return Result("uninstall", modId, null, target, false, recovered, 3, diagnostics);
        string? verifyError = null;
        if (receipt is null || !VerifyTree(target, receipt, out verifyError))
        {
            Add(diagnostics, receipt is null ? NtlmodWorkspaceInstallerCodes.NotManaged : NtlmodWorkspaceInstallerCodes.ExternalModification,
                NtlmodWorkspaceInstallSeverity.Error, receipt is null ? "Mod has no valid installer receipt" : "managed Mod was modified or cannot be verified: " + verifyError,
                target, modId);
            return Result("uninstall", modId, null, target, false, recovered, 3, diagnostics);
        }

        var tx = NewTransaction(root, "uninstall", modId, target, receiptPath, receipt, true, null, diagnostics);
        if (tx is null) return Result("uninstall", modId, receipt.Version, target, false, recovered, 3, diagnostics);
        try
        {
            tx.Journal.State = "prepared";
            WriteJournal(tx.JournalPath, tx.Journal);
            EnsureSafeDirectory(root, tx.DirectoryPath);
            Directory.Move(target, tx.BackupPath);
            tx.Journal.State = "old-moved";
            WriteJournal(tx.JournalPath, tx.Journal);
            Fault("old-moved");
            File.Delete(receiptPath);
            tx.Journal.State = "receipt-published";
            WriteJournal(tx.JournalPath, tx.Journal);
            Fault("receipt-published");
            tx.Journal.State = "committed";
            WriteJournal(tx.JournalPath, tx.Journal);
            Fault("committed");
            CleanupTransaction(tx.DirectoryPath);
            return Result("uninstall", modId, receipt.Version, target, true, recovered, 0, diagnostics);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (tx.Journal.State == "committed")
                return FinishCommitted("uninstall", modId, receipt.Version, target, recovered, null,
                    diagnostics, tx.DirectoryPath, ex);
            var failureCode = ex is InstallerReparsePointException ? NtlmodWorkspaceInstallerCodes.ReparsePoint : NtlmodWorkspaceInstallerCodes.IoFailure;
            Add(diagnostics, failureCode, NtlmodWorkspaceInstallSeverity.Error,
                "uninstall transaction failed: " + Describe(ex), target, modId);
            if (!RecoverOne(root, tx.DirectoryPath, diagnostics))
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                    "uninstall transaction remains on disk and needs explicit recovery", tx.DirectoryPath, modId, true);
            return Result("uninstall", modId, receipt.Version, target, false, recovered, 3, diagnostics);
        }
    }

    private sealed class PackagePlan : IDisposable
    {
        public required FileStream Stream { get; init; }
        public required NtlmodContainerResult Container { get; init; }
        public required IReadOnlyList<NtlmodContainerEntry> Files { get; init; }
        public required IReadOnlyList<string> Directories { get; init; }
        public void Dispose() => Stream.Dispose();
    }

    private static bool TryReadPackage(string path, out PackagePlan? plan, out string? error)
    {
        plan = null;
        error = null;
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxPackageBytes) { error = "package exceeds the installer size limit"; stream.Dispose(); return false; }
            var container = NtlmodContainerReader.Open(stream, path);
            if (!container.Ok || !container.Opened || container.Manifest?.Manifest is null || container.ManifestIsLegacy || container.HasFatal)
            {
                error = "NTLMOD validation failed: " + string.Join("; ", container.Diagnostics.Select(d => d.Code + " " + d.Message));
                stream.Dispose(); return false;
            }
            var manifest = container.Manifest.Manifest;
            if (!NtlmodManifestSemantics.IsValidModId(manifest.Id) || manifest.ParsedVersion is null)
            {
                error = "manifest identity or semantic version is invalid";
                stream.Dispose(); return false;
            }
            var files = container.Entries.Where(e => e.Kind == NtlmodContainerEntryKind.File).OrderBy(e => e.NormalizedName, StringComparer.Ordinal).ToArray();
            if (files.Any(e => e.HasError)) { error = "container contains an entry with validation errors"; stream.Dispose(); return false; }
            var entryNames = container.Entries.ToDictionary(e => e.NormalizedName, StringComparer.OrdinalIgnoreCase);
            foreach (var resource in manifest.Resources)
            {
                if (!NtlmodManifestPathRules.TryNormalize(resource.Path, out var resourcePath, out var pathError))
                { error = "manifest resource path is invalid: " + pathError; stream.Dispose(); return false; }
                var found = entryNames.ContainsKey(resourcePath)
                    || container.Entries.Any(e => e.NormalizedName.StartsWith(resourcePath.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase));
                if (!found && !resource.Optional)
                { error = "required manifest resource is missing from package: " + resourcePath; stream.Dispose(); return false; }
                var exactEntry = container.Entries.Any(e => string.Equals(e.NormalizedName, resourcePath, StringComparison.Ordinal));
                var exactDescendant = container.Entries.Any(e => e.NormalizedName.StartsWith(resourcePath.TrimEnd('/') + "/", StringComparison.Ordinal));
                if (found && !exactEntry && !exactDescendant)
                { error = "manifest resource differs from package entry by letter case: " + resourcePath; stream.Dispose(); return false; }
            }
            var dirs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in container.Entries)
            {
                var name = entry.NormalizedName.TrimEnd('/');
                if (name.Length == 0) continue;
                if (entry.Kind == NtlmodContainerEntryKind.Directory) dirs.Add(name);
                var slash = name.LastIndexOf('/');
                while (slash > 0) { dirs.Add(name[..slash]); slash = name[..slash].LastIndexOf('/'); }
            }
            stream.Position = 0;
            plan = new PackagePlan { Stream = stream, Container = container, Files = files, Directories = dirs.OrderBy(d => d, StringComparer.Ordinal).ToArray() };
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            stream?.Dispose(); error = "package could not be read: " + Describe(ex); return false;
        }
    }

    private static InstallerReceipt ReceiptFromPackage(PackagePlan package, string modId)
    {
        var files = new List<ReceiptFile>();
        foreach (var entry in package.Files)
        {
            var data = NtlmodContainerReader.ReadEntryData(package.Stream, entry, MaxEntryBytes, out var error);
            if (data is null) throw new InvalidDataException("container entry could not be verified: " + entry.NormalizedName + ": " + error);
            files.Add(new ReceiptFile { Path = entry.NormalizedName, Length = data.LongLength, Sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() });
        }
        return new InstallerReceipt
        {
            FormatVersion = JournalVersion,
            ModId = modId,
            Version = package.Container.Manifest!.Manifest!.Version,
            Files = files.OrderBy(f => f.Path, StringComparer.Ordinal).ToList(),
            Directories = package.Directories.ToList(),
        };
    }

    private static void StagePackage(string workspaceRoot, PackagePlan package, string stage, InstallerReceipt receipt,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        EnsureSafeDirectory(workspaceRoot, stage);
        foreach (var relative in receipt.Directories)
            EnsureSafeDirectory(workspaceRoot, CombineRelative(stage, relative));
        foreach (var item in receipt.Files)
        {
            var entry = package.Files.Single(e => string.Equals(e.NormalizedName, item.Path, StringComparison.Ordinal));
            var data = NtlmodContainerReader.ReadEntryData(package.Stream, entry, MaxEntryBytes, out var readError);
            if (data is null) throw new InvalidDataException("entry read failed before staging: " + item.Path + ": " + readError);
            var digest = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (!string.Equals(digest, item.Sha256, StringComparison.Ordinal) || data.LongLength != item.Length)
                throw new InvalidDataException("entry changed between validation and staging: " + item.Path);
            var target = CombineRelative(stage, item.Path);
            EnsureSafeDirectory(workspaceRoot, Path.GetDirectoryName(target)!);
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Fault("entry-write");
                output.Write(data);
                Fault("entry-flush");
                output.Flush(true);
            }
            Fault("entry-staged");
        }
        if (!VerifyTree(stage, receipt, out var error)) throw new IOException("staged data verification failed: " + error);
    }

    private sealed class TransactionHandle
    {
        public required string DirectoryPath { get; init; }
        public required string StagePath { get; init; }
        public required string BackupPath { get; init; }
        public required string JournalPath { get; init; }
        public required TransactionJournal Journal { get; init; }
    }

    private static TransactionHandle? NewTransaction(string root, string operation, string modId, string target,
        string receiptPath, InstallerReceipt? oldReceipt, bool oldReceiptExisted, InstallerReceipt? newReceipt,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        var transactions = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory, TransactionsDirectory);
        var id = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(transactions, id);
        try
        {
            Directory.CreateDirectory(directory);
            Fault("transaction-initialize");
            var handle = new TransactionHandle
            {
                DirectoryPath = directory,
                StagePath = Path.Combine(directory, "new"),
                BackupPath = Path.Combine(directory, "old"),
                JournalPath = Path.Combine(directory, "journal.json"),
                Journal = new TransactionJournal
                {
                    FormatVersion = JournalVersion,
                    Id = id,
                    Operation = operation,
                    ModId = modId,
                    TargetRelative = "mods/" + modId,
                    ReceiptRelative = NtlmodWorkspaceLayout.CacheDirectoryName + "/" + InstallerDirectory + "/" + ReceiptsDirectory + "/" + modId + ".json",
                    State = "preparing",
                    OldReceiptExisted = oldReceiptExisted,
                    OldReceipt = oldReceipt,
                    NewReceipt = newReceipt,
                },
            };
            WriteJournal(handle.JournalPath, handle.Journal);
            return handle;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.IoFailure, NtlmodWorkspaceInstallSeverity.Error,
                "transaction could not be initialized: " + Describe(ex), directory, modId);
            if (Directory.Exists(directory) && !NtlmodArchivePaths.TryDeleteTree(directory, out var cleanupError))
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                    "uninitialized transaction directory could not be removed: " + cleanupError, directory, modId, true);
            return null;
        }
    }

    private static bool RecoverPending(string root, List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        var directory = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory, TransactionsDirectory);
        if (!Directory.Exists(directory)) return false;
        var recovered = false;
        foreach (var child in Directory.GetDirectories(directory).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (!RecoverOne(root, child, diagnostics)) continue;
            recovered = true;
        }
        return recovered;
    }

    private static bool RecoverOne(string root, string transactionDirectory, List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(transactionDirectory, out var transactionAttributes, out var transactionError)
            || transactionError is not null || NtlmodArchivePaths.IsReparsePoint(transactionAttributes)
            || !NtlmodArchivePaths.IsDirectory(transactionAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "transaction entry is missing, inaccessible, a reparse point, or not a directory; it was preserved"
                + (transactionError is null ? "" : ": " + transactionError), transactionDirectory, fatal: true);
            return false;
        }
        var journalPath = Path.Combine(transactionDirectory, "journal.json");
        if (!File.Exists(journalPath))
        {
            // No move is allowed before a complete journal is atomically published.
            if (NtlmodArchivePaths.TryDeleteTree(transactionDirectory, out var cleanupError)) return true;
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                "uninitialized transaction directory could not be removed: " + cleanupError, transactionDirectory, fatal: true);
            return false;
        }
        if (!NtlmodArchivePaths.TryGetAttributes(journalPath, out var journalAttributes, out var journalProbeError)
            || journalProbeError is not null || NtlmodArchivePaths.IsReparsePoint(journalAttributes)
            || NtlmodArchivePaths.IsDirectory(journalAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "transaction journal is missing, inaccessible, a reparse point, or not a file; it was preserved"
                + (journalProbeError is null ? "" : ": " + journalProbeError), journalPath, fatal: true);
            return false;
        }
        TransactionJournal? journal;
        try { journal = JsonSerializer.Deserialize<TransactionJournal>(File.ReadAllText(journalPath), JsonOptions); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "transaction journal is unreadable; no paths were changed: " + Describe(ex), journalPath, fatal: true);
            return false;
        }
        if (!ValidateJournal(root, transactionDirectory, journal, out var validationError))
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "transaction journal failed path/state validation; no paths were changed: " + validationError, journalPath, fatal: true);
            return false;
        }
        var target = Path.Combine(root, journal!.TargetRelative.Replace('/', Path.DirectorySeparatorChar));
        var receiptPath = Path.Combine(root, journal.ReceiptRelative.Replace('/', Path.DirectorySeparatorChar));
        var backup = Path.Combine(transactionDirectory, "old");
        var stage = Path.Combine(transactionDirectory, "new");
        var targetSafe = ProbeExists(target, out var targetExists, out var targetProbeError);
        var backupSafe = ProbeExists(backup, out var backupExists, out var backupProbeError);
        var stageSafe = ProbeExists(stage, out var stageExists, out var stageProbeError);
        if (!targetSafe || !backupSafe || !stageSafe)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                "transaction paths cannot be inspected safely: " + (targetProbeError ?? backupProbeError ?? stageProbeError), transactionDirectory, journal.ModId, true);
            return false;
        }
        try
        {
            if (journal.State == "committed")
            {
                CleanupTransaction(transactionDirectory);
                return true;
            }
            if (targetExists && journal.NewReceipt is not null)
            {
                var publicationState = journal.State is ("publishing" or "new-moved" or "receipt-published" or "committed");
                var publicationPossible = publicationState && !stageExists;
                if (!publicationPossible)
                {
                    if (journal.Operation != "update" || journal.OldReceipt is null
                        || !VerifyTree(target, journal.OldReceipt, out _))
                    {
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                            "a target appeared before publication; it was preserved", target, journal.ModId, true);
                        return false;
                    }
                }
                else
                {
                    if (!VerifyTree(target, journal.NewReceipt, out var targetError))
                    {
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                            "target contains data that does not match the transaction receipt; preserved it: " + targetError, target, journal.ModId, true);
                        return false;
                    }
                    if (!NtlmodArchivePaths.TryDeleteTree(target, out var deleteError))
                        throw new IOException("new target cleanup failed: " + deleteError);
                    targetExists = false;
                }
            }
            else if (targetExists && journal.Operation == "uninstall" && !backupExists)
            {
                // Before the old directory was moved, the original receipt proves the existing target.
                if (journal.OldReceipt is null || !VerifyTree(target, journal.OldReceipt, out var targetError))
                {
                    Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                        "uninstall target cannot be proven to match its saved receipt; preserved it", target, journal.ModId, true);
                    return false;
                }
            }
            if (backupExists)
            {
                if (Exists(target)) throw new IOException("cannot restore backup while target exists");
                string? backupBeforeMoveError = null;
                if (journal.OldReceipt is null || !VerifyTree(backup, journal.OldReceipt, out backupBeforeMoveError))
                    throw new IOException("backup cannot be proven to match the saved receipt: " + backupBeforeMoveError);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(backup, target);
                if (journal.OldReceipt is not null && !VerifyTree(target, journal.OldReceipt, out var backupError))
                    throw new IOException("restored backup failed receipt verification: " + backupError);
            }
            if (journal.OldReceiptExisted && journal.OldReceipt is not null) WriteReceipt(receiptPath, journal.OldReceipt);
            else if (File.Exists(receiptPath)) File.Delete(receiptPath);
            CleanupTransaction(transactionDirectory);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                "transaction rollback could not finish: " + Describe(ex), transactionDirectory, journal.ModId, true);
            return false;
        }
    }

    private static bool ValidateJournal(string root, string transactionDirectory, TransactionJournal? journal, out string error)
    {
        error = "invalid journal fields";
        if (journal is null || journal.FormatVersion != JournalVersion || string.IsNullOrEmpty(journal.Id) || journal.Id.Length != 32
            || !Guid.TryParseExact(journal.Id, "N", out _) || !string.Equals(Path.GetFileName(transactionDirectory), journal.Id, StringComparison.Ordinal)
            || !NtlmodManifestSemantics.IsValidModId(journal.ModId)
            || string.IsNullOrEmpty(journal.Operation) || string.IsNullOrEmpty(journal.State)
            || string.IsNullOrEmpty(journal.TargetRelative) || string.IsNullOrEmpty(journal.ReceiptRelative)
            || journal.Operation is not ("install" or "update" or "uninstall")
            || journal.State is not ("preparing" or "prepared" or "old-moved" or "publishing" or "new-moved" or "receipt-published" or "committed")
            || journal.TargetRelative != "mods/" + journal.ModId
            || journal.ReceiptRelative != NtlmodWorkspaceLayout.CacheDirectoryName + "/" + InstallerDirectory + "/" + ReceiptsDirectory + "/" + journal.ModId + ".json") return false;
        if (journal.Operation == "uninstall" ? journal.NewReceipt is not null : journal.NewReceipt is null) return false;
        if (journal.NewReceipt is not null && !ValidateReceipt(journal.NewReceipt, journal.ModId, out error)) return false;
        if (journal.OldReceipt is not null && !ValidateReceipt(journal.OldReceipt, journal.ModId, out error)) return false;
        var rootPath = Path.GetFullPath(root);
        if (!NtlmodWorkspacePaths.IsWithinRoot(rootPath, transactionDirectory)) { error = "transaction path escapes workspace"; return false; }
        error = "";
        return true;
    }

    private static bool VerifyTree(string root, InstallerReceipt receipt, out string? error)
    {
        error = null;
        if (!Exists(root)) { error = "directory is missing"; return false; }
        try
        {
            var attrs = File.GetAttributes(root);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) == 0) { error = "root is not a plain directory"; return false; }
            var expectedFiles = receipt.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
            var expectedDirectories = new HashSet<string>(receipt.Directories, StringComparer.Ordinal);
            foreach (var file in receipt.Files)
            {
                var full = CombineRelative(root, file.Path);
                if (!NtlmodWorkspacePaths.IsWithinRoot(root, full)) { error = "receipt path escapes directory"; return false; }
                var fileAttrs = File.GetAttributes(full);
                if ((fileAttrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) { error = "file is a reparse point or directory: " + file.Path; return false; }
                var info = new FileInfo(full);
                if (info.Length != file.Length) { error = "file length changed: " + file.Path; return false; }
                using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                var hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
                if (!string.Equals(hash, file.Sha256, StringComparison.Ordinal)) { error = "file hash changed: " + file.Path; return false; }
            }
            var seenFiles = new HashSet<string>(StringComparer.Ordinal);
            var seenDirectories = new HashSet<string>(StringComparer.Ordinal);
            ScanTree(root, "", seenFiles, seenDirectories);
            if (!seenFiles.SetEquals(expectedFiles.Keys)) { error = "unexpected or missing file exists"; return false; }
            if (!seenDirectories.SetEquals(expectedDirectories)) { error = "unexpected or missing directory exists"; return false; }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { error = Describe(ex); return false; }
    }

    private static void ScanTree(string root, string relative, HashSet<string> files, HashSet<string> directories)
    {
        var current = relative.Length == 0 ? root : CombineRelative(root, relative);
        foreach (var item in new DirectoryInfo(current).GetFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("reparse point found: " + item.FullName);
            var child = relative.Length == 0 ? item.Name : relative + "/" + item.Name;
            if ((item.Attributes & FileAttributes.Directory) != 0)
            {
                directories.Add(child);
                ScanTree(root, child, files, directories);
            }
            else files.Add(child);
        }
    }

    private static void EnsureSafeDirectory(string root, string path)
    {
        if (!NtlmodWorkspacePaths.IsWithinRoot(root, path)) throw new IOException("installer path escapes workspace");
        var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
        var current = root;
        foreach (var segment in relative.Split('/'))
        {
            current = Path.Combine(current, segment);
            if (NtlmodArchivePaths.TryGetAttributes(current, out var attributes, out var error))
            {
                if (NtlmodArchivePaths.IsReparsePoint(attributes)) throw new InstallerReparsePointException("reparse point blocks installer path: " + current);
                if (!NtlmodArchivePaths.IsDirectory(attributes)) throw new IOException("installer path is not a directory: " + current);
            }
            else
            {
                if (error is not null) throw new IOException("installer path cannot be inspected: " + current + ": " + error);
                Directory.CreateDirectory(current);
                if (!NtlmodArchivePaths.TryGetAttributes(current, out attributes, out error)
                    || error is not null || NtlmodArchivePaths.IsReparsePoint(attributes) || !NtlmodArchivePaths.IsDirectory(attributes))
                    throw new IOException("created installer directory failed safety check: " + current + (error is null ? "" : ": " + error));
            }
        }
    }

    private static FileStream AcquireWorkspaceLock(string path)
    {
        if (NtlmodArchivePaths.TryGetAttributes(path, out var attributes, out var probeError)
            && (NtlmodArchivePaths.IsReparsePoint(attributes) || NtlmodArchivePaths.IsDirectory(attributes)))
            throw new InstallerReparsePointException("workspace lock is not a plain file or is a reparse point");
        if (probeError is not null) throw new IOException("workspace lock cannot be inspected: " + probeError);
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new WorkspaceLockException(ex.Message, ex); }
    }

    private static InstallerReceipt? ReadReceipt(string path, string modId, List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(path, out var attributes, out var error))
        {
            if (error is not null) Add(diagnostics, NtlmodWorkspaceInstallerCodes.IoFailure, NtlmodWorkspaceInstallSeverity.Error, "receipt cannot be inspected: " + error, path, modId);
            return null;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes) || NtlmodArchivePaths.IsDirectory(attributes))
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.ReparsePoint, NtlmodWorkspaceInstallSeverity.Fatal, "receipt is not a plain file", path, modId, true);
            return null;
        }
        try
        {
            var receipt = JsonSerializer.Deserialize<InstallerReceipt>(File.ReadAllText(path), JsonOptions);
            string? validationError = null;
            if (receipt is null || !ValidateReceipt(receipt, modId, out validationError))
            {
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                    "receipt is invalid: " + (receipt is null ? "empty document" : validationError), path, modId, true);
                return null;
            }
            return receipt;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "receipt could not be read: " + Describe(ex), path, modId, true);
            return null;
        }
    }

    private static bool ValidateReceipt(InstallerReceipt receipt, string modId, out string error)
    {
        error = "invalid receipt fields";
        if (receipt.FormatVersion != JournalVersion || receipt.ModId != modId || !NtlmodManifestSemantics.IsValidModId(receipt.ModId)
            || !NtlmodSemVer.TryParse(receipt.Version, out _, out _) || receipt.Files is null || receipt.Directories is null) return false;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in receipt.Files)
        {
            if (file is null || !NtlmodArchivePaths.TryNormalizeEntryPath(file.Path, out var normalized, out _)
                || normalized != file.Path || !paths.Add(file.Path) || file.Length < 0 || string.IsNullOrEmpty(file.Sha256) || file.Sha256.Length != 64
                || !file.Sha256.All(Uri.IsHexDigit)) return false;
        }
        foreach (var directory in receipt.Directories)
            if (!NtlmodArchivePaths.TryNormalizeEntryPath(directory, out var normalized, out _) || normalized != directory) return false;
        error = "";
        return true;
    }

    private static void WriteReceipt(string path, InstallerReceipt receipt)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            WriteDurable(temporary, JsonSerializer.Serialize(receipt, JsonOptions));
            if (File.Exists(path)) File.Move(temporary, path, true);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void WriteJournal(string path, TransactionJournal journal)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            WriteDurable(temporary, JsonSerializer.Serialize(journal, JsonOptions));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void WriteDurable(string path, string text)
    {
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(true);
    }

    private static void CleanupTransaction(string path)
    {
        if (!NtlmodArchivePaths.TryDeleteTree(path, out var error)) throw new IOException("transaction cleanup failed: " + error);
    }

    private static NtlmodWorkspaceInstallResult FinishCommitted(string operation, string modId, string? version,
        string target, bool recovered, IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic>? conflicts,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, string transactionDirectory, Exception cause)
    {
        try
        {
            CleanupTransaction(transactionDirectory);
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.PostCommitInterruption, NtlmodWorkspaceInstallSeverity.Warning,
                "operation was durably committed; an interruption happened during post-commit cleanup: " + Describe(cause),
                transactionDirectory, modId);
        }
        catch (Exception cleanupException) when (cleanupException is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Warning,
                "operation was durably committed; transaction cleanup remains for the next recovery pass: " + Describe(cleanupException),
                transactionDirectory, modId);
        }
        return Result(operation, modId, version, target, true, recovered, 0, diagnostics, conflicts);
    }

    private static bool Exists(string path) => NtlmodArchivePaths.TryGetAttributes(path, out _, out _);
    private static bool ProbeExists(string path, out bool exists, out string? error)
    {
        exists = NtlmodArchivePaths.TryGetAttributes(path, out _, out error);
        return error is null;
    }
    private static string TargetPath(string root, string modId) => Path.Combine(root, "mods", modId);
    private static string ReceiptPath(string root, string modId) => Path.Combine(root, ".ntl", InstallerDirectory, ReceiptsDirectory, modId + ".json");
    private static string CombineRelative(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    private static void Fault(string point) => FaultInjectionHook?.Invoke(point);

    private static bool ReceiptContentEquals(InstallerReceipt left, InstallerReceipt right)
        => left.Files.Count == right.Files.Count && left.Directories.SequenceEqual(right.Directories, StringComparer.Ordinal)
           && left.Files.OrderBy(f => f.Path, StringComparer.Ordinal).Zip(right.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
               .All(pair => pair.First.Path == pair.Second.Path && pair.First.Length == pair.Second.Length && pair.First.Sha256 == pair.Second.Sha256);

    private static NtlmodWorkspaceInstallDiagnostic Add(List<NtlmodWorkspaceInstallDiagnostic> diagnostics, string code,
        NtlmodWorkspaceInstallSeverity severity, string message, string? path = null, string? modId = null, bool fatal = false)
    {
        var diagnostic = new NtlmodWorkspaceInstallDiagnostic { Code = code, Severity = severity, Message = message, Path = path, ModId = modId, Fatal = fatal };
        diagnostics.Add(diagnostic);
        return diagnostic;
    }

    private static NtlmodWorkspaceInstallResult Result(string operation, string? modId, string? version, string? target,
        bool changed, bool recovered, int exitCode, List<NtlmodWorkspaceInstallDiagnostic> diagnostics,
        IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic>? conflicts = null)
        => new() { Operation = operation, ModId = modId, Version = version, TargetDirectory = target, Changed = changed,
            Recovered = recovered, ExitCode = exitCode, Diagnostics = diagnostics.ToArray(), Conflicts = conflicts ?? Array.Empty<NtlmodWorkspaceCoexistenceDiagnostic>() };

    private static NtlmodWorkspaceInstallResult Result(string operation, string? modId, string? version, string? target,
        bool changed, bool recovered, int exitCode, NtlmodWorkspaceInstallDiagnostic diagnostic)
        => new() { Operation = operation, ModId = modId, Version = version, TargetDirectory = target, Changed = changed,
            Recovered = recovered, ExitCode = exitCode, Diagnostics = new[] { diagnostic } };

    private static string Describe(Exception ex) => ex.GetType().Name + ": " + ex.Message;

    private sealed class WorkspaceLockException : IOException
    {
        public WorkspaceLockException(string message, Exception inner) : base(message, inner) { }
    }

    private sealed class InstallerReparsePointException : IOException
    {
        public InstallerReparsePointException(string message) : base(message) { }
    }

    private sealed class ReceiptFile
    {
        public string Path { get; set; } = "";
        public long Length { get; set; }
        public string Sha256 { get; set; } = "";
    }

    private sealed class InstallerReceipt
    {
        public int FormatVersion { get; set; }
        public string ModId { get; set; } = "";
        public string Version { get; set; } = "";
        public List<ReceiptFile> Files { get; set; } = new();
        public List<string> Directories { get; set; } = new();
    }

    private sealed class TransactionJournal
    {
        public int FormatVersion { get; set; }
        public string Id { get; set; } = "";
        public string Operation { get; set; } = "";
        public string ModId { get; set; } = "";
        public string TargetRelative { get; set; } = "";
        public string ReceiptRelative { get; set; } = "";
        public string State { get; set; } = "";
        public bool OldReceiptExisted { get; set; }
        public InstallerReceipt? OldReceipt { get; set; }
        public InstallerReceipt? NewReceipt { get; set; }
    }
}
