// Neutraled.Builder.NtlmodWorkspaceInstaller - transactional NTLMOD Workspace install service (P3-R9).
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
public static partial class NtlmodWorkspaceInstaller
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
        var recovered = false;
        var conflicts = Array.Empty<NtlmodWorkspaceCoexistenceDiagnostic>();
        var root = NtlmodWorkspacePaths.NormalizeRoot(rootInput);
        if (root is null || WorkspaceCoordination.IsProtectedOutput(root))
            return Result(operation, null, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.InvalidArgument, NtlmodWorkspaceInstallSeverity.Fatal, "workspace root is invalid", fatal: true));

        using var lease = WorkspaceCoordination.TryEnterWrite(root);
        if (lease == null)
            return Result(operation, requestedId, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.Busy, NtlmodWorkspaceInstallSeverity.Error,
                    "another operation holds the Workspace lock"));
        using var pins = new InstallerPaths();
        try
        {
            pins.Pin(root);
            pins.Pin(Path.Combine(root, "mods"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Result(operation, requestedId, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.WorkspaceInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                    "cannot protect Workspace roots: " + Describe(ex), fatal: true));
        }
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
        else if (operation == "uninstall" && !SafeModId(requestedId))
            return Result(operation, requestedId, null, null, false, false, 3,
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.InvalidArgument, NtlmodWorkspaceInstallSeverity.Fatal, "a valid Mod identity is required", requestedId, fatal: true));

        try
        {
            var installerRoot = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory);
            foreach (var path in new[] { Path.GetDirectoryName(installerRoot)!, installerRoot,
                         Path.Combine(installerRoot, TransactionsDirectory), Path.Combine(installerRoot, ReceiptsDirectory) })
            {
                EnsureSafeDirectory(root, path);
                pins.Pin(path);
            }
            Fault("installer-pinned");
            using var workspaceLock = AcquireWorkspaceLock(Path.Combine(installerRoot, LockFile));

            Fault("installer-locked");
            recovered = RecoverPending(root, diagnostics);
            if (diagnostics.Any(d => d.Severity >= NtlmodWorkspaceInstallSeverity.Error))
                return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics, conflicts);
            if (operation == "recover")
                return Result(operation, null, null, null, false, recovered, 0, diagnostics, conflicts);

            // Recovery or a previous lock owner may have changed the Mod set.
            open = NtlmodWorkspace.Open(root);
            if (open.ExitCode >= 3 || !NtlmodWorkspaceSchemaVersion.IsSupported(open.Metadata?.SchemaVersion ?? 0))
            {
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.WorkspaceInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                    "workspace validation failed under the installer lock", fatal: true);
                return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics);
            }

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

                    if (operation == "update" && open.Mods.Any(m =>
                        m.Manifest?.Id == targetId && !string.Equals(m.RootPath, targetPath, StringComparison.Ordinal)))
                    {
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.TargetExists, NtlmodWorkspaceInstallSeverity.Error,
                            "another Workspace directory declares this identity", targetId, targetId);
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics);
                    }
                    var sameVersion = false;
                    if (operation == "install")
                    {
                        if (oldReceipt is not null || Inspect(root, targetPath, directory: true) || open.Mods.Any(m => m.Id == targetId))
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
                    if (!ValidateReceipt(newReceipt, targetId, out var invalidReceipt))
                    {
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.PackageInvalid, NtlmodWorkspaceInstallSeverity.Error,
                            invalidReceipt, packagePath, targetId);
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics);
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

                    conflicts = ProjectConflicts(root, open, targetId, verifiedPackage, newReceipt);
                    // Potential conflicts are returned to the caller. This installer places each Mod in
                    // its identity directory and does not apply overwrite/load-order policy.
                    foreach (var conflict in conflicts.Where(c => c.Severity >= NtlmodWorkspaceSeverity.Error))
                        Add(diagnostics, NtlmodWorkspaceInstallerCodes.ConflictAnalysis, NtlmodWorkspaceInstallSeverity.Warning,
                            conflict.Code + ": " + conflict.Message, conflict.ResourcePath, conflict.ModIds.FirstOrDefault());

                    var tx = NewTransaction(root, operation, targetId, oldReceipt, newReceipt, diagnostics, ref recovered);
                    if (tx is null)
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                    try
                    {
                        Fault("transaction-created");
                        StagePackage(root, verifiedPackage, tx.StagePath, newReceipt);
                        RequireTree(tx.StagePath, newReceipt);
                        tx.Journal.State = "prepared";
                        WriteJournal(root, tx.JournalPath, tx.Journal);
                        Fault("prepared");
                        if (oldReceipt is not null)
                        {
                            // Refuse a changed candidate before displacing the only live copy.
                            RequireTree(tx.StagePath, newReceipt);
                            MoveTree(root, targetPath, tx.BackupPath, oldReceipt, "old-rename");
                            tx.Journal.State = "old-moved";
                            WriteJournal(root, tx.JournalPath, tx.Journal);
                            Fault("old-moved");
                        }
                        EnsureSafeDirectory(root, Path.GetDirectoryName(targetPath)!);
                        if (!VerifyTree(tx.StagePath, newReceipt, out var stageError))
                            throw new IOException("staged tree changed before publication: " + stageError);
                        tx.Journal.State = "publishing";
                        WriteJournal(root, tx.JournalPath, tx.Journal);
                        MoveTree(root, tx.StagePath, targetPath, newReceipt, "new-rename");
                        tx.Journal.State = "new-moved";
                        WriteJournal(root, tx.JournalPath, tx.Journal);
                        Fault("new-moved");
                        if (!VerifyTree(targetPath, newReceipt, out var publishError))
                            throw new IOException("published tree verification failed: " + publishError);
                        WriteReceipt(root, receiptPath, newReceipt, oldReceipt, tx.Journal.Id);
                        Fault("after-receipt-replace");
                        PublishCommit(root, tx);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        return Abort(root, tx, ex, recovered, diagnostics, conflicts);
                    }
                    return FinishCommitted(root, tx, recovered, diagnostics, conflicts);
                }
            }

            return UninstallLocked(root, requestedId!, diagnostics, recovered);
        }
        catch (WorkspaceLockException ex)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.Busy, NtlmodWorkspaceInstallSeverity.Error,
                "another installer operation holds the workspace lock: " + ex.Message, fatal: false);
            return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics, conflicts);
        }
        catch (InstallerReparsePointException ex)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.ReparsePoint, NtlmodWorkspaceInstallSeverity.Fatal,
                Describe(ex), fatal: true);
            return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics, conflicts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.IoFailure, NtlmodWorkspaceInstallSeverity.Error, Describe(ex), fatal: true);
            return Result(operation, requestedId, null, null, false, recovered, 3, diagnostics, conflicts);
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

        var tx = NewTransaction(root, "uninstall", modId, receipt, null, diagnostics, ref recovered);
        if (tx is null) return Result("uninstall", modId, receipt.Version, target, false, recovered, 3, diagnostics);
        try
        {
            tx.Journal.State = "prepared";
            WriteJournal(root, tx.JournalPath, tx.Journal);
            Fault("prepared");
            MoveTree(root, target, tx.BackupPath, receipt, "old-rename");
            tx.Journal.State = "old-moved";
            WriteJournal(root, tx.JournalPath, tx.Journal);
            Fault("old-moved");
            DeleteReceipt(root, receiptPath, receipt);
            Fault("after-receipt-replace");
            PublishCommit(root, tx);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Abort(root, tx, ex, recovered, diagnostics);
        }
        return FinishCommitted(root, tx, recovered, diagnostics);
    }

    // Only a successful return from this method crosses the commit barrier.
    // State is the next document to publish, never evidence of what is on disk.
    private static void PublishCommit(string root, TransactionHandle tx)
    {
        tx.Journal.State = "receipt-published";
        WriteJournal(root, tx.JournalPath, tx.Journal);
        Fault("receipt-published");
        if (tx.Journal.OldReceipt is { } old)
        {
            if (!Inspect(root, tx.BackupPath, true)) throw new IOException("missing backup before commit");
            RequireTree(tx.BackupPath, old);
        }
        tx.Journal.State = "committed";
        WriteJournal(root, tx.JournalPath, tx.Journal);
    }

    private static NtlmodWorkspaceInstallResult Abort(string root, TransactionHandle tx, Exception cause, bool recovered,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic>? conflicts = null)
    {
        var j = tx.Journal;
        var code = cause is InstallerReparsePointException ? NtlmodWorkspaceInstallerCodes.ReparsePoint : NtlmodWorkspaceInstallerCodes.IoFailure;
        Add(diagnostics, code, NtlmodWorkspaceInstallSeverity.Error, "transaction failed: " + Describe(cause), tx.DirectoryPath, j.ModId);
        var rolledBack = RecoverOne(root, tx.DirectoryPath, diagnostics, expectCommitted: false);
        if (!rolledBack)
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                "recovery incomplete; preserve the transaction for retry", tx.DirectoryPath, j.ModId, true);
        return Result(j.Operation, j.ModId, (j.NewReceipt ?? j.OldReceipt)!.Version, TargetPath(root, j.ModId),
            false, recovered || rolledBack, 3, diagnostics, conflicts);
    }

    private static NtlmodWorkspaceInstallResult FinishCommitted(string root, TransactionHandle tx, bool recovered,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic>? conflicts = null)
    {
        var j = tx.Journal;
        try { Fault("committed"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.PostCommitInterruption, NtlmodWorkspaceInstallSeverity.Warning,
                "interrupted after commit: " + Describe(ex), tx.DirectoryPath, j.ModId);
        }
        var cleaned = RecoverOne(root, tx.DirectoryPath, diagnostics, expectCommitted: true);
        if (!cleaned)
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                "commit published but cleanup needs recovery", tx.DirectoryPath, j.ModId, true);
        return Result(j.Operation, j.ModId, (j.NewReceipt ?? j.OldReceipt)!.Version, TargetPath(root, j.ModId),
            true, recovered, cleaned ? 0 : 3, diagnostics, conflicts);
    }

    private sealed class PackagePlan : IDisposable
    {
        public required FileStream Stream { get; init; }
        public required NtlmodContainerResult Container { get; init; }
        public required IReadOnlyList<NtlmodContainerEntry> Files { get; init; }
        public required IReadOnlyList<string> Directories { get; init; }
        public void Dispose() => Stream.Dispose();
    }

    private static bool TryReadPackage(string path, out PackagePlan? plan, out string? error,
        NtlmodInstallationStatus? inspection = null)
    {
        plan = null;
        error = null;
        FileStream? stream = null;
        try
        {
            using var packageParents = new InstallerPaths();
            path = Path.GetFullPath(path);
            if (!WorkspaceCoordination.SafeAncestors(path)) throw new IOException("package ancestor is unsafe");
            packageParents.Pin(Path.GetDirectoryName(path)!);
            var packageId = InstallerPaths.Identity(path, false);
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (packageId != InstallerPaths.Identity(stream.SafeFileHandle) || packageId != InstallerPaths.Identity(path, false))
                throw new IOException("package path changed while opening");
            if (stream.Length > MaxPackageBytes) { error = "package exceeds the installer size limit"; stream.Dispose(); return false; }
            var container = NtlmodContainerReader.Open(stream, path);
            if (inspection != null)
            {
                inspection.ContainerValid = container.Opened && !container.HasFatal;
                inspection.ManifestValid = container.Manifest?.Ok == true && !container.ManifestIsLegacy;
                inspection.IntegrityVerified = false;
                if (container.Manifest?.Manifest is { } read)
                {
                    inspection.ModId = read.Id;
                    inspection.CandidateVersion = read.Version;
                }
            }
            if (!container.Ok || !container.Opened || container.Manifest?.Manifest is null || container.ManifestIsLegacy || container.HasFatal)
            {
                error = "NTLMOD validation failed: " + string.Join("; ", container.Diagnostics.Select(d => d.Code + " " + d.Message)
                    .Concat(container.Manifest?.Diagnostics.Select(d => d.Code + " " + d.Message) ?? Array.Empty<string>()));
                if (container.ManifestIsLegacy) error += " legacy mod.json requires explicit migration";
                stream.Dispose(); return false;
            }
            var manifest = container.Manifest.Manifest;
            if (!SafeModId(manifest.Id) || manifest.ParsedVersion is null)
            {
                error = "manifest identity or semantic version is invalid";
                stream.Dispose(); return false;
            }
            var files = container.Entries.Where(e => e.Kind == NtlmodContainerEntryKind.File).OrderBy(e => e.NormalizedName, StringComparer.Ordinal).ToArray();
            if (files.Any(e => e.HasError)) { error = "container contains an entry with validation errors"; stream.Dispose(); return false; }
            if (!NtlmodPackageResources.Validate(container, out error)) { stream.Dispose(); return false; }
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
        var integrity = NtlmodIntegrity.BuildFromStream(package.Stream, package.Container);
        if (!integrity.Ok || integrity.Snapshot == null || integrity.Snapshot.Files.Count != package.Files.Count
            || integrity.Snapshot.Files.Any(f => !f.Verified))
            throw new InvalidDataException("package integrity failed: " + string.Join(", ", integrity.Failures.Select(f => f.Code)));
        var files = integrity.Snapshot.Files.Select(f => new ReceiptFile
        {
            Path = f.NormalizedPath, Length = f.UncompressedLength, Sha256 = f.Sha256
        });
        return new InstallerReceipt
        {
            FormatVersion = JournalVersion,
            ModId = modId,
            Version = package.Container.Manifest!.Manifest!.Version,
            Files = files.OrderBy(f => f.Path, StringComparer.Ordinal).ToList(),
            Directories = package.Directories.ToList(),
        };
    }

    private static void StagePackage(string workspaceRoot, PackagePlan package, string stage, InstallerReceipt receipt)
    {
        using var pins = new InstallerPaths();
        var directory = Path.GetDirectoryName(stage)!;
        pins.Pin(directory);
        if (Inspect(workspaceRoot, stage, true)) throw new IOException("staging path is occupied");
        if (!NtlmodWorkspace.TryCreateDirectoryExclusive(stage, out var detail))
            throw new IOException("staging directory was not exclusively created: " + detail);
        pins.Pin(stage);
        Fault("stage-created-before-proof");
        CreateDocument(Path.Combine(directory, "stage.id"), StageId(directory, stage));
        Fault("stage-owned");
        var writing = Path.Combine(directory, "entry.id");
        foreach (var relative in receipt.Directories)
        {
            var dir = CombineRelative(stage, relative);
            if (!NtlmodWorkspace.TryCreateDirectoryExclusive(dir, out detail))
                throw new IOException("staging child was not exclusively created: " + detail);
            if (!Inspect(workspaceRoot, dir, true)) throw new IOException("staging child disappeared");
        }
        var entries = package.Files.ToDictionary(e => e.NormalizedName, StringComparer.Ordinal);
        foreach (var item in receipt.Files)
        {
            var entry = entries[item.Path];
            var data = NtlmodContainerReader.ReadEntryData(package.Stream, entry, MaxEntryBytes, out var readError);
            if (data is null) throw new InvalidDataException("entry read failed before staging: " + item.Path + ": " + readError);
            var digest = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (!string.Equals(digest, item.Sha256, StringComparison.Ordinal) || data.LongLength != item.Length)
                throw new InvalidDataException("entry changed between validation and staging: " + item.Path);
            var target = CombineRelative(stage, item.Path);
            using var parent = new InstallerPaths();
            parent.Pin(Path.GetDirectoryName(target)!);
            Fault("before-entry-create");
            if (Inspect(workspaceRoot, target, false)) throw new IOException("unexpected staging file");
            byte[] evidence;
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                // A crash mid-write can leave a partial file. Never infer ownership of that
                // file solely because its name happened to occur in the expected inventory.
                evidence = Encode(new StagingEntry(item.Path, InstallerPaths.Identity(output.SafeFileHandle)));
                CreateDocument(writing, evidence);
                Fault("entry-write");
                output.Write(data);
                Fault("entry-flush");
                output.Flush(true);
            }
            InstallerPaths.Remove(writing, false, evidence);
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

    private static TransactionHandle? NewTransaction(string root, string operation, string modId,
        InstallerReceipt? oldReceipt, InstallerReceipt? newReceipt,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, ref bool recovered)
    {
        var transactions = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory, TransactionsDirectory);
        var id = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(transactions, id);
        bool proven = false;
        try
        {
            Fault("transaction-candidate:" + id);
            if (!NtlmodWorkspace.TryCreateDirectoryExclusive(directory, out var detail))
                throw new IOException("transaction directory was not exclusively created: " + detail);
            using var pins = new InstallerPaths();
            pins.Pin(directory);
            Fault("directory-created-before-proof");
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
                    OldReceiptExisted = oldReceipt is not null,
                    OldReceipt = oldReceipt,
                    NewReceipt = newReceipt,
                },
            };
            var proof = new Owner(id, InstallerPaths.Identity(directory, true), Hash(Encode(handle.Journal)));
            CreateDocument(directory + ".initializing", Encode(proof));
            proven = true;
            Fault("transaction-initialize");
            WriteJournal(root, handle.JournalPath, handle.Journal);
            Fault("initial-journal-published");
            InstallerPaths.Rename(directory + ".initializing", directory + ".active", false, expected: Encode(proof));
            Fault("owner-activated");
            return handle;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.IoFailure, NtlmodWorkspaceInstallSeverity.Error,
                "transaction could not be initialized: " + Describe(ex), directory, modId);
            if (proven && RecoverOne(root, directory, diagnostics, expectCommitted: false))
                recovered = true;
            else
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                    "initialization interrupted; inspect transaction ownership before retry", directory, modId, true);
            return null;
        }
    }

    private static bool RecoverPending(string root, List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        var directory = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory, TransactionsDirectory);
        try
        {
            InspectTransactionRoot(root, directory, out var child);
            return child != null && RecoverOne(root, child, diagnostics);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "unrecognized installer materials: " + Describe(ex), directory, fatal: true);
            return false;
        }
    }

    private static bool RecoverOne(string root, string transactionDirectory,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, bool? expectCommitted = null)
    {
        var journalPath = Path.Combine(transactionDirectory, "journal.json");
        TransactionJournal journal;
        try
        {
            if (!Inspect(root, transactionDirectory, true) || !Inspect(root, journalPath, false))
            {
                RecoverWithoutJournal(root, transactionDirectory);
                return true;
            }
            journal = ReadDocument<TransactionJournal>(journalPath);
            if (!ValidateJournal(root, transactionDirectory, journal, out var error))
                throw new InvalidDataException(error);
            RequireOwnedDirectory(root, transactionDirectory, journal);
            if (expectCommitted.HasValue && expectCommitted.Value != (journal.State == "committed"))
                throw new InvalidDataException("journal differs from the observed publication result");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.TransactionInvalid, NtlmodWorkspaceInstallSeverity.Fatal,
                "invalid transaction; preserved all paths: " + Describe(ex), journalPath, fatal: true);
            return false;
        }

        var target = TargetPath(root, journal.ModId);
        var receiptPath = ReceiptPath(root, journal.ModId);
        var backup = Path.Combine(transactionDirectory, "old");
        var stage = Path.Combine(transactionDirectory, "new");
        var old = journal.OldReceipt;
        var next = journal.NewReceipt;
        var committed = journal.State == "committed";
        try
        {
            using var transaction = new InstallerPaths();
            transaction.Pin(transactionDirectory);
            RequireOwnedDirectory(root, transactionDirectory, journal);
            // Validate all evidence, including the only backup, before changing any live path.
            var targetExists = Inspect(root, target, true);
            var backupExists = Inspect(root, backup, true);
            var stageExists = Inspect(root, stage, true);
            var onDisk = Inspect(root, receiptPath, false) ? ReadDocument<InstallerReceipt>(receiptPath) : null;
            if (onDisk is not null && !ValidateReceipt(onDisk, journal.ModId, out var error))
                throw new InvalidDataException(error);
            var matchesOld = SameReceipt(onDisk, old);
            var matchesNew = SameReceipt(onDisk, next);
            if ((!matchesOld && !matchesNew) || (committed && !matchesNew))
                throw new InvalidDataException("receipt does not match this transaction");
            if (backupExists && (old is null || journal.State == "preparing"))
                throw new InvalidDataException("unexpected backup");
            if (stageExists && (next is null || committed))
                throw new InvalidDataException("unexpected staging tree");

            var publishedBytes = ReadBounded(journalPath, 32 * 1024 * 1024);
            if (!Encode(ReadDocument<TransactionJournal>(journalPath)).AsSpan().SequenceEqual(Encode(journal)))
                throw new InvalidDataException("published journal changed during recovery");
            var stageToken = Path.Combine(transactionDirectory, "stage.id");
            byte[]? stageProof = null;
            var owned = GetOwner(root, transactionDirectory, out _) != null;
            if (Inspect(root, stageToken, false))
            {
                if (!owned || next == null || new FileInfo(stageToken).Length != 73)
                    throw new InvalidDataException("unrecognized stage record");
                stageProof = ReadBounded(stageToken, 73);
                if (stageProof.Length != 73) throw new InvalidDataException("stage record changed");
                var stamp = System.Text.Encoding.ASCII.GetString(stageProof);
                if (!stamp.StartsWith(journal.Id + ":", StringComparison.Ordinal) || !stamp[33..].All(char.IsAsciiHexDigitLower))
                    throw new InvalidDataException("invalid stage record");
            }
            if (owned && stageExists && (stageProof == null || !stageProof.AsSpan().SequenceEqual(StageId(transactionDirectory, stage))))
                throw new InvalidDataException("stage identity changed");
            var entryToken = Path.Combine(transactionDirectory, "entry.id");
            StagingEntry? writing = null;
            if (Inspect(root, entryToken, false))
            {
                if (!owned || journal.State != "preparing" || !stageExists || next == null)
                    throw new InvalidDataException("unexpected in-progress entry");
                writing = ReadDocument<StagingEntry>(entryToken);
                if (!BytesMatch(entryToken, Encode(writing)) || writing.Identity is not { Length: 40 }
                    || !writing.Identity.All(char.IsAsciiHexDigitLower)
                    || !next.Files.Any(file => file.Path == writing.Path))
                    throw new InvalidDataException("invalid staging entry evidence");
                var partial = CombineRelative(stage, writing.Path);
                if (Inspect(root, partial, false) && InstallerPaths.Identity(partial, false) != writing.Identity)
                    throw new InvalidDataException("in-progress file identity changed");
            }
            var temporary = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var item in Directory.EnumerateFileSystemEntries(transactionDirectory))
            {
                if (item == journalPath || item == stage || item == backup || item == stageToken || item == entryToken) continue;
                if (temporary.Count > 0) throw new InvalidDataException("multiple journal candidates");
                temporary.Add(item, JournalCandidate(root, item, journalPath, journal));
            }
            foreach (var item in ReceiptCandidates(Path.GetDirectoryName(receiptPath)!))
                temporary.Add(item, ReceiptCandidate(root, item, receiptPath, journal));
            void DiscardCandidates()
            {
                foreach (var (path, bytes) in temporary) InstallerPaths.Remove(path, false, bytes);
            }
            if (stageExists) CheckScratch(stage, next!, writing?.Path);
            if (backupExists)
            {
                if (committed) CheckScratch(backup, old!);
                else RequireTree(backup, old!);
            }

            if (committed)
            {
                if (targetExists != (next is not null))
                    throw new InvalidDataException("committed target presence does not match operation");
                if (next is not null) RequireTree(target, next);
                DiscardCandidates();
            }
            else
            {
                // Directory moves and receipt replacement can each precede the next journal write.
                // A previous recovery may already have restored the old tree but not its receipt.
                bool published = targetExists && (old is null || backupExists);
                if (journal.State == "receipt-published" && !matchesNew && (published || backupExists))
                    throw new InvalidDataException("published receipt is absent or stale while original tree is unrestored");
                if (published)
                {
                    if (next is null || stageExists || journal.State is not ("publishing" or "new-moved" or "receipt-published"))
                        throw new InvalidDataException("unexpected live target; refusing to displace it");
                    RequireTree(target, next);
                }
                if (old is not null && !backupExists) RequireTree(target, old);
                if (!matchesOld && journal.State is not ("new-moved" or "receipt-published")
                    && !(journal.Operation == "uninstall" && journal.State == "old-moved"))
                    throw new InvalidDataException("receipt changed before publication");

                if (published && owned && (stageProof == null || !stageProof.AsSpan().SequenceEqual(StageId(transactionDirectory, target))))
                    throw new InvalidDataException("published directory identity changed");
                Fault("rollback");
                DiscardCandidates();
                // Keep the entire new tree available until the old tree and receipt are restored.
                if (published) MoveTree(root, target, stage, next!, "rollback-new");
                if (backupExists) MoveTree(root, backup, target, old!, "rollback-old");
                if (old is not null) RequireTree(target, old);
                if (!matchesOld)
                {
                    if (old is null) DeleteReceipt(root, receiptPath, next!);
                    else WriteReceipt(root, receiptPath, old, next, journal.Id);
                    Fault("rollback-receipt-restored");
                }
            }

            // The journal must outlive every fallible removal of payload or backup files.
            Fault("cleanup");
            if (writing != null)
            {
                var partial = CombineRelative(stage, writing.Path);
                using var pins = new InstallerPaths();
                if (Inspect(root, partial, false))
                {
                    pins.Pin(Path.GetDirectoryName(partial)!);
                    InstallerPaths.Remove(partial, false, sourceId: writing.Identity);
                    Fault("partial-entry-removed");
                }
                InstallerPaths.Remove(entryToken, false, Encode(writing));
            }
            var disposable = committed ? backup : stage;
            if (Inspect(root, disposable, true))
            {
                if (committed ? !backupExists : next is null || (owned &&
                    (stageProof == null || !stageProof.AsSpan().SequenceEqual(StageId(transactionDirectory, stage)))))
                    throw new InvalidDataException("unexpected transaction data during cleanup");
                RemoveScratch(root, disposable, (committed ? old : next)!, committed);
            }
            if (stageProof != null) InstallerPaths.Remove(stageToken, false, stageProof);
            if (Directory.EnumerateFileSystemEntries(transactionDirectory).Any(item => item != journalPath))
                throw new InvalidDataException("unexpected material during cleanup");
            transaction.Dispose();
            FinishOwnedDirectory(root, transactionDirectory, publishedBytes);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryFailed, NtlmodWorkspaceInstallSeverity.Fatal,
                "recovery could not finish: " + Describe(ex), transactionDirectory, journal.ModId, true);
            return false;
        }
    }

    private static void RequireTree(string path, InstallerReceipt receipt)
    {
        if (!VerifyTree(path, receipt, out var error)) throw new InvalidDataException("tree verification failed: " + error);
    }

    private static void CheckScratch(string path, InstallerReceipt receipt, string? writing = null)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        ScanTree(path, "", files, directories, receipt);
        if (!files.IsSubsetOf(receipt.Files.Select(f => f.Path)) || !directories.IsSubsetOf(receipt.Directories))
            throw new InvalidDataException("unknown files in transaction scratch");
        // Recovery may have removed part of a backup or stage. Every remaining closed file
        // must still match its hash, even when it is in an uncommitted staging directory.
        foreach (var file in receipt.Files.Where(f => files.Contains(f.Path) && f.Path != writing))
        {
            var full = CombineRelative(path, file.Path);
            using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length != file.Length || Convert.ToHexStringLower(SHA256.HashData(input)) != file.Sha256)
                throw new InvalidDataException("scratch file changed");
            if (file.Path == NtlmodManifestFormat.FileName) RequireManifest(path, receipt);
        }
    }

    private static bool SameReceipt(InstallerReceipt? actual, InstallerReceipt? expected) =>
        actual is null ? expected is null : expected is not null && actual.Version == expected.Version
            && actual.ModId == expected.ModId && ReceiptContentEquals(actual, expected);

    private static T ReadDocument<T>(string path) where T : class
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 32L * 1024 * 1024) throw new InvalidDataException("installer document too large");
        using var doc = JsonDocument.Parse(stream);
        RejectDuplicateKeys(doc.RootElement);
        return doc.Deserialize<T>(JsonOptions) ?? throw new InvalidDataException("empty installer document");
    }

    private static void RejectDuplicateKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in element.EnumerateObject())
            {
                if (!keys.Add(field.Name)) throw new InvalidDataException("duplicate field: " + field.Name);
                RejectDuplicateKeys(field.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) RejectDuplicateKeys(child);
    }

    private static bool ValidateJournal(string root, string transactionDirectory, TransactionJournal? journal, out string error)
    {
        error = "invalid journal fields";
        if (journal is null || journal.FormatVersion != JournalVersion || string.IsNullOrEmpty(journal.Id) || journal.Id.Length != 32
            || !Guid.TryParseExact(journal.Id, "N", out _) || !string.Equals(Path.GetFileName(transactionDirectory), journal.Id, StringComparison.Ordinal)
            || !SafeModId(journal.ModId)
            || string.IsNullOrEmpty(journal.Operation) || string.IsNullOrEmpty(journal.State)
            || string.IsNullOrEmpty(journal.TargetRelative) || string.IsNullOrEmpty(journal.ReceiptRelative)
            || journal.Operation is not ("install" or "update" or "uninstall")
            || journal.State is not ("preparing" or "prepared" or "old-moved" or "publishing" or "new-moved" or "receipt-published" or "committed")
            || journal.TargetRelative != "mods/" + journal.ModId
            || journal.ReceiptRelative != NtlmodWorkspaceLayout.CacheDirectoryName + "/" + InstallerDirectory + "/" + ReceiptsDirectory + "/" + journal.ModId + ".json") return false;
        if (journal.OldReceiptExisted != (journal.OldReceipt is not null)
            || journal.OldReceiptExisted != (journal.Operation != "install")
            || (journal.NewReceipt is not null) != (journal.Operation != "uninstall")
            || (journal.Operation == "install" && journal.State == "old-moved")
            || (journal.Operation == "uninstall" && journal.State is "publishing" or "new-moved")) return false;
        if (journal.NewReceipt is not null && !ValidateReceipt(journal.NewReceipt, journal.ModId, out error)) return false;
        if (journal.OldReceipt is not null && !ValidateReceipt(journal.OldReceipt, journal.ModId, out error)) return false;
        if (journal.Operation == "update"
            && (!NtlmodSemVer.TryParse(journal.OldReceipt!.Version, out var previous, out _)
                || !NtlmodSemVer.TryParse(journal.NewReceipt!.Version, out var candidate, out _)
                || candidate.CompareTo(previous) <= 0))
        { error = "update journal must advance the version"; return false; }
        if (transactionDirectory != Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory, TransactionsDirectory, journal.Id))
        { error = "transaction path mismatch"; return false; }
        error = "";
        return true;
    }

    private static bool VerifyTree(string root, InstallerReceipt receipt, out string? error)
    {
        error = null;
        try
        {
            var attrs = File.GetAttributes(root);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) == 0) { error = "root is not a plain directory"; return false; }
            var expectedFiles = receipt.Files.Select(f => f.Path);
            var expectedDirectories = new HashSet<string>(receipt.Directories, StringComparer.Ordinal);
            var seenFiles = new HashSet<string>(StringComparer.Ordinal);
            var seenDirectories = new HashSet<string>(StringComparer.Ordinal);
            ScanTree(root, "", seenFiles, seenDirectories, receipt);
            foreach (var file in receipt.Files)
            {
                var full = CombineRelative(root, file.Path);
                if (!NtlmodWorkspacePaths.IsWithinRoot(root, full)) { error = "receipt path escapes directory"; return false; }
                var fileAttrs = File.GetAttributes(full);
                if ((fileAttrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) { error = "file is a reparse point or directory: " + file.Path; return false; }
                using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length != file.Length) { error = "file length changed: " + file.Path; return false; }
                var hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
                if (!string.Equals(hash, file.Sha256, StringComparison.Ordinal)) { error = "file hash changed: " + file.Path; return false; }
            }
            if (!seenFiles.SetEquals(expectedFiles)) { error = "unexpected or missing file exists"; return false; }
            if (!seenDirectories.SetEquals(expectedDirectories)) { error = "unexpected or missing directory exists"; return false; }
            RequireManifest(root, receipt);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { error = Describe(ex); return false; }
    }

    private static void RequireManifest(string root, InstallerReceipt receipt)
    {
        var manifest = NtlmodManifestReader.ReadFile(Path.Combine(root, NtlmodManifestFormat.FileName));
        if (!manifest.Ok || manifest.Manifest?.Id != receipt.ModId || manifest.Manifest.Version != receipt.Version)
            throw new InvalidDataException("manifest does not match receipt identity/version");
    }

    private static void ScanTree(string root, string relative, HashSet<string> files, HashSet<string> directories,
        InstallerReceipt receipt)
    {
        if (relative.Length > 0 && relative.Count(c => c == '/') >= NtlmodContainerLimits.Default.MaxPathSegments)
            throw new InvalidDataException("tree depth exceeds container limits");
        var current = relative.Length == 0 ? root : CombineRelative(root, relative);
        foreach (var item in new DirectoryInfo(current).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("reparse point found: " + item.FullName);
            var child = relative.Length == 0 ? item.Name : relative + "/" + item.Name;
            if ((item.Attributes & FileAttributes.Directory) != 0)
            {
                directories.Add(child);
                if (directories.Count > receipt.Directories.Count) throw new InvalidDataException("unexpected directories");
                ScanTree(root, child, files, directories, receipt);
            }
            else if (files.Add(child) && files.Count > receipt.Files.Count)
                throw new InvalidDataException("unexpected files");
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

    private static IDisposable AcquireWorkspaceLock(string path)
    {
        var exists = NtlmodArchivePaths.TryGetAttributes(path, out var attributes, out var probeError);
        if (exists && (NtlmodArchivePaths.IsReparsePoint(attributes) || NtlmodArchivePaths.IsDirectory(attributes)))
            throw new InstallerReparsePointException("workspace lock is not a plain file or is a reparse point");
        if (probeError is not null) throw new IOException("workspace lock cannot be inspected: " + probeError);
        try
        {
            var original = exists ? InstallerPaths.Identity(path, false) : null;
            Fault("before-lock-open");
            return InstallerPaths.AcquireLock(path, original);
        }
        catch (IOException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 32 or 33 })
        { throw new WorkspaceLockException(ex.Message, ex); }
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
            var receipt = ReadDocument<InstallerReceipt>(path);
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
        var limits = NtlmodContainerLimits.Default;
        if (receipt.FormatVersion != JournalVersion || receipt.ModId != modId || !SafeModId(modId)
            || !NtlmodSemVer.TryParse(receipt.Version, out _, out _) || receipt.Files is null || receipt.Directories is null
            || receipt.Files.Count == 0 || receipt.Files.Count > limits.MaxEntries) return false;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new HashSet<string>(receipt.Directories, StringComparer.Ordinal);
        bool AcceptPath(string path)
        {
            if (!NtlmodArchivePaths.TryNormalizeEntryPath(path, out var normalized, out _) || normalized != path
                || path.Length > limits.MaxEntryPathLength || path.Split('/').Length > limits.MaxPathSegments
                || !paths.Add(path)) return false;
            var slash = path.LastIndexOf('/');
            return slash < 0 || dirs.Contains(path[..slash]);
        }
        foreach (var directory in receipt.Directories)
            if (!AcceptPath(directory)) return false;
        long total = 0;
        foreach (var file in receipt.Files)
        {
            if (file is null || !AcceptPath(file.Path) || file.Length < 0 || file.Length > MaxEntryBytes
                || (total += file.Length) > MaxPackageBytes || string.IsNullOrEmpty(file.Sha256) || file.Sha256.Length != 64
                || !file.Sha256.All(c => char.IsAsciiHexDigitLower(c))) return false;
        }
        if (!receipt.Files.Any(f => f.Path == NtlmodManifestFormat.FileName && f.Length > 0 && f.Length <= limits.MaxManifestBytes))
            return false;
        error = "";
        return true;
    }

    private static void DeleteReceipt(string root, string path, InstallerReceipt expected)
    {
        Fault("before-receipt-replace");
        if (!Inspect(root, path, false)) throw new IOException("expected receipt is absent");
        InstallerPaths.Remove(path, false, Encode(expected));
    }

    private static void WriteReceipt(string root, string path, InstallerReceipt receipt, InstallerReceipt? previous, string id) =>
        WriteDocument(root, path, Encode(receipt), id, previous == null ? null : Encode(previous), "receipt");

    private static void WriteJournal(string root, string path, TransactionJournal journal)
    {
        var directory = Path.GetDirectoryName(path)!;
        using var pins = new InstallerPaths();
        pins.Pin(directory);
        if (GetOwner(root, directory, out _) == null) throw new IOException("transaction owner disappeared");
        RequireOwnedDirectory(root, directory, journal);
        byte[]? previous = null;
        if (journal.State != "preparing")
        {
            if (!Inspect(root, path, false)) throw new IOException("published journal disappeared");
            var prior = ReadDocument<TransactionJournal>(path);
            if (!ValidateJournal(root, directory, prior, out _) || NextState(prior) != journal.State)
                throw new InvalidDataException("invalid journal transition");
            RequireOwnedDirectory(root, directory, prior);
            previous = Encode(prior);
        }
        WriteDocument(root, path, Encode(journal), journal.Id, previous, journal.State,
            journal.State == "committed" ? () => CheckCommitEvidence(root, directory, journal) : null);
    }

    private static void CheckCommitEvidence(string root, string directory, TransactionJournal journal)
    {
        var target = TargetPath(root, journal.ModId);
        var receipt = ReceiptPath(root, journal.ModId);
        var backup = Path.Combine(directory, "old");
        var stageProof = Path.Combine(directory, "stage.id");
        if (Inspect(root, target, true) != (journal.NewReceipt != null)
            || Inspect(root, receipt, false) != (journal.NewReceipt != null)
            || Inspect(root, backup, true) != (journal.OldReceipt != null)
            || Inspect(root, Path.Combine(directory, "new"), true))
            throw new InvalidDataException("commit evidence changed");
        if (journal.NewReceipt != null)
        {
            if (!Inspect(root, stageProof, false) || !BytesMatch(stageProof, StageId(directory, target))
                || !BytesMatch(receipt, Encode(journal.NewReceipt)))
                throw new InvalidDataException("published identity or receipt changed");
            RequireTree(target, journal.NewReceipt);
        }
        if (journal.OldReceipt != null) RequireTree(backup, journal.OldReceipt);
    }

    private static void WriteDocument(string root, string path, byte[] bytes, string id, byte[]? previous, string publication,
        Action? check = null)
    {
        var temporary = path + ".tmp-" + id;
        if (!Inspect(root, Path.GetDirectoryName(path)!, true)) throw new IOException("missing publication directory");
        if (bytes.Length > 32L * 1024 * 1024) throw new InvalidDataException("installer document too large");
        var existed = Inspect(root, path, false);
        var previousId = existed ? InstallerPaths.Identity(path, false) : null;
        if (existed != (previous != null)) throw new IOException("unexpected document presence before publication");
        CreateDocument(temporary, bytes);
        var temporaryId = InstallerPaths.Identity(temporary, false);
        try
        {
            Fault(publication == "committed" ? "before-commit-replace" : "before-" + publication + "-replace");
            check?.Invoke();
            if (Inspect(root, path, false) != existed ||
                (existed && (InstallerPaths.Identity(path, false) != previousId || !BytesMatch(path, previous!))))
                throw new IOException("publication destination changed");
            if (!Inspect(root, temporary, false)) throw new IOException("publication candidate unavailable");
            InstallerPaths.Rename(temporary, path, false, existed, bytes, temporaryId);
        }
        catch
        {
            if (Inspect(root, temporary, false))
                InstallerPaths.Remove(temporary, false, bytes, temporaryId);
            throw;
        }
    }

    // Missing is the only non-error negative answer. Probe every parent before the leaf.
    private static bool Inspect(string root, string path, bool directory)
    {
        if ((File.GetAttributes(root) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
            throw new IOException("workspace root is not a plain directory");
        if (!NtlmodWorkspacePaths.IsWithinRoot(root, path) || path == root)
            throw new IOException("installer path outside controlled root");
        var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
        var status = NtlmodArchivePaths.ProbeExistingPath(root, relative, out _, out var attrs, out var detail);
        if (status == NtlmodPathProbeStatus.Missing) return false;
        if (status == NtlmodPathProbeStatus.ReparsePoint) throw new InstallerReparsePointException("reparse point: " + path);
        if (status != NtlmodPathProbeStatus.Ok || NtlmodArchivePaths.IsDirectory(attrs) != directory)
            throw new IOException("cannot verify installer path " + path + ": " + (detail ?? "wrong entry type"));
        return true;
    }

    private static bool SafeModId(string? id) => NtlmodManifestSemantics.IsValidModId(id)
        && NtlmodArchivePaths.TryNormalizeEntryPath(id, out var normalized, out _) && normalized == id;

    private static string TargetPath(string root, string modId) => Path.Combine(root, "mods", modId);
    internal static string ReceiptPath(string root, string modId) => Path.Combine(root, ".ntl", InstallerDirectory, ReceiptsDirectory, modId + ".json");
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
        [JsonRequired] public long Length { get; set; }
        public string Sha256 { get; set; } = "";
    }

    private sealed class InstallerReceipt
    {
        public int FormatVersion { get; set; }
        public string ModId { get; set; } = "";
        public string Version { get; set; } = "";
        public List<ReceiptFile> Files { get; set; } = new();
        [JsonRequired] public List<string> Directories { get; set; } = new();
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
        [JsonRequired] public bool OldReceiptExisted { get; set; }
        [JsonRequired] public InstallerReceipt? OldReceipt { get; set; }
        [JsonRequired] public InstallerReceipt? NewReceipt { get; set; }
    }
}
