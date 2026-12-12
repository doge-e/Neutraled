// Neutraled.Builder.NtlmodWorkspaceInstaller - transactional NTLMOD Workspace install service (P3-R8).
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
        else if (operation == "uninstall" && !SafeModId(requestedId))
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

                    var tx = NewTransaction(root, operation, targetId, oldReceipt, newReceipt, diagnostics);
                    if (tx is null)
                        return Result(operation, targetId, manifest.Version, targetPath, false, recovered, 3, diagnostics, conflicts);
                    try
                    {
                        Fault("transaction-created");
                        StagePackage(root, verifiedPackage, tx.StagePath, newReceipt);
                        tx.Journal.State = "prepared";
                        WriteJournal(root, tx.JournalPath, tx.Journal);
                        Fault("prepared");
                        if (oldReceipt is not null)
                        {
                            EnsureSafeDirectory(root, tx.DirectoryPath);
                            Directory.Move(targetPath, tx.BackupPath);
                            tx.Journal.State = "old-moved";
                            WriteJournal(root, tx.JournalPath, tx.Journal);
                            Fault("old-moved");
                        }
                        EnsureSafeDirectory(root, Path.GetDirectoryName(targetPath)!);
                        if (!VerifyTree(tx.StagePath, newReceipt, out var stageError))
                            throw new IOException("staged tree changed before publication: " + stageError);
                        tx.Journal.State = "publishing";
                        WriteJournal(root, tx.JournalPath, tx.Journal);
                        Directory.Move(tx.StagePath, targetPath);
                        tx.Journal.State = "new-moved";
                        WriteJournal(root, tx.JournalPath, tx.Journal);
                        Fault("new-moved");
                        if (!VerifyTree(targetPath, newReceipt, out var publishError))
                            throw new IOException("published tree verification failed: " + publishError);
                        WriteReceipt(root, receiptPath, newReceipt);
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

        var tx = NewTransaction(root, "uninstall", modId, receipt, null, diagnostics);
        if (tx is null) return Result("uninstall", modId, receipt.Version, target, false, recovered, 3, diagnostics);
        try
        {
            tx.Journal.State = "prepared";
            WriteJournal(root, tx.JournalPath, tx.Journal);
            EnsureSafeDirectory(root, tx.DirectoryPath);
            Directory.Move(target, tx.BackupPath);
            tx.Journal.State = "old-moved";
            WriteJournal(root, tx.JournalPath, tx.Journal);
            Fault("old-moved");
            DeleteReceipt(root, receiptPath);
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
            if (!SafeModId(manifest.Id) || manifest.ParsedVersion is null)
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

    private static void StagePackage(string workspaceRoot, PackagePlan package, string stage, InstallerReceipt receipt)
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

    private static TransactionHandle? NewTransaction(string root, string operation, string modId,
        InstallerReceipt? oldReceipt, InstallerReceipt? newReceipt,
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
                    OldReceiptExisted = oldReceipt is not null,
                    OldReceipt = oldReceipt,
                    NewReceipt = newReceipt,
                },
            };
            WriteJournal(root, handle.JournalPath, handle.Journal);
            return handle;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceInstallerCodes.IoFailure, NtlmodWorkspaceInstallSeverity.Error,
                "transaction could not be initialized: " + Describe(ex), directory, modId);
            try
            {
                if (Inspect(root, directory, true)) Directory.Delete(directory, false);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                Add(diagnostics, NtlmodWorkspaceInstallerCodes.RecoveryRequired, NtlmodWorkspaceInstallSeverity.Fatal,
                    "cannot remove uninitialized directory: " + cleanupError.Message, directory, modId, true);
            }
            return null;
        }
    }

    private static bool RecoverPending(string root, List<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        var directory = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName, InstallerDirectory, TransactionsDirectory);
        var recovered = false;
        foreach (var child in Directory.GetFileSystemEntries(directory).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (!RecoverOne(root, child, diagnostics)) break;
            recovered = true;
        }
        return recovered;
    }

    private static bool RecoverOne(string root, string transactionDirectory,
        List<NtlmodWorkspaceInstallDiagnostic> diagnostics, bool? expectCommitted = null)
    {
        var journalPath = Path.Combine(transactionDirectory, "journal.json");
        TransactionJournal journal;
        try
        {
            if (!Inspect(root, transactionDirectory, true) || !Inspect(root, journalPath, false))
                throw new InvalidDataException("missing transaction directory or journal");
            journal = ReadDocument<TransactionJournal>(journalPath);
            if (!ValidateJournal(root, transactionDirectory, journal, out var error))
                throw new InvalidDataException(error);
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

            var scratch = Directory.GetFileSystemEntries(transactionDirectory);
            foreach (var item in scratch)
            {
                if (item == journalPath || item == stage || item == backup) continue;
                if (!item.StartsWith(journalPath + ".tmp-", StringComparison.Ordinal)
                    || !Guid.TryParseExact(item[(journalPath.Length + 5)..], "N", out _) || !Inspect(root, item, false))
                    throw new InvalidDataException("unexpected transaction entry");
            }
            if (stageExists) CheckScratch(stage, next!);
            if (backupExists)
            {
                if (committed) CheckScratch(backup, old!, verifyBytes: true);
                else RequireTree(backup, old!);
            }

            if (committed)
            {
                if (targetExists != (next is not null))
                    throw new InvalidDataException("committed target presence does not match operation");
                if (next is not null) RequireTree(target, next);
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

                Fault("rollback");
                // Keep the entire new tree available until the old tree and receipt are restored.
                if (published) Directory.Move(target, stage);
                if (backupExists) Directory.Move(backup, target);
                if (old is not null) RequireTree(target, old);
                if (!matchesOld)
                {
                    if (old is null) DeleteReceipt(root, receiptPath);
                    else WriteReceipt(root, receiptPath, old);
                }
            }

            // The journal must outlive every fallible removal of payload or backup files.
            Fault("cleanup");
            foreach (var item in scratch)
                if (item.StartsWith(journalPath + ".tmp-", StringComparison.Ordinal)) File.Delete(item);
            // Do not treat a previously absent backup that appeared after validation as ours.
            var disposable = committed ? backup : stage;
            if (Inspect(root, disposable, true))
            {
                if (committed ? !backupExists : next is null)
                    throw new InvalidDataException("unexpected transaction data during cleanup");
                if (!committed) CheckScratch(disposable, next!);
                if (!NtlmodArchivePaths.TryDeleteTree(disposable, out var cleanupError))
                    throw new IOException("transaction cleanup failed: " + cleanupError);
            }
            File.Delete(journalPath);
            try { Directory.Delete(transactionDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                WriteJournal(root, journalPath, journal);
                throw;
            }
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

    private static void CheckScratch(string path, InstallerReceipt receipt, bool verifyBytes = false)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        ScanTree(path, "", files, directories);
        if (!files.IsSubsetOf(receipt.Files.Select(f => f.Path)) || !directories.IsSubsetOf(receipt.Directories))
            throw new InvalidDataException("unknown files in transaction scratch");
        if (!verifyBytes) return;
        // A prior cleanup may have already removed part of a committed backup.
        foreach (var file in receipt.Files.Where(f => files.Contains(f.Path)))
        {
            var full = CombineRelative(path, file.Path);
            if (new FileInfo(full).Length != file.Length || NtlmodArchivePaths.Sha256Hex(full) != file.Sha256)
                throw new InvalidDataException("backup changed after commit");
            if (file.Path == NtlmodManifestFormat.FileName) RequireManifest(path, receipt);
        }
    }

    private static bool SameReceipt(InstallerReceipt? actual, InstallerReceipt? expected) =>
        actual is null ? expected is null : expected is not null && actual.Version == expected.Version
            && actual.ModId == expected.ModId && ReceiptContentEquals(actual, expected);

    private static T ReadDocument<T>(string path) where T : class
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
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
            ScanTree(root, "", seenFiles, seenDirectories);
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

    private static void DeleteReceipt(string root, string path)
    {
        if (!Inspect(root, path, false)) throw new IOException("expected receipt is absent");
        File.Delete(path);
    }

    private static void WriteReceipt(string root, string path, InstallerReceipt receipt) =>
        WriteDocument(root, path, JsonSerializer.SerializeToUtf8Bytes(receipt, JsonOptions), committing: false);

    private static void WriteJournal(string root, string path, TransactionJournal journal) =>
        WriteDocument(root, path, JsonSerializer.SerializeToUtf8Bytes(journal, JsonOptions), journal.State == "committed");

    private static void WriteDocument(string root, string path, byte[] bytes, bool committing)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        if (!Inspect(root, Path.GetDirectoryName(path)!, true)) throw new IOException("missing publication directory");
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            Inspect(root, path, false);
            if (committing) Fault("before-commit-replace");
            File.Move(temporary, path, true);
        }
        catch
        {
            if (created && Inspect(root, temporary, false)) File.Delete(temporary);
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
