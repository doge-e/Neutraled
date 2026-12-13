using System.Text.Json;
using static Neutraled.Builder.NtlmodWorkspaceInstallerCodes;

namespace Neutraled.Builder;

public sealed record NtlmodManagedMod(string ModId, string Version, bool Verified);

/// <summary>Point-in-time evidence. No member of this object is an authorization token.</summary>
public sealed class NtlmodInstallationStatus
{
    public int ExitCode { get; internal set; } = 3;
    public bool Ok => ExitCode == 0;
    public string Operation { get; internal init; } = "";
    public string? ModId { get; internal set; }
    public bool RecoveryRequired { get; internal set; }
    public bool Allowed { get; internal set; }
    public bool CanActivate { get; internal set; }
    public bool IsManaged => Managed.Any(m => m.ModId == ModId);
    public string? CurrentVersion { get; internal set; }
    public string? CandidateVersion { get; internal set; }
    public bool? ContainerValid { get; internal set; }
    public bool? ManifestValid { get; internal set; }
    public bool? IntegrityVerified { get; internal set; }
    public bool DependenciesSatisfied { get; internal set; }
    public IReadOnlyList<string> LoadOrder { get; internal set; } = [];
    public IReadOnlyList<NtlmodManagedMod> Managed { get; internal set; } = [];
    public IReadOnlyList<NtlmodWorkspaceInstallDiagnostic> Diagnostics { get; internal init; } = [];
    public IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic> CurrentConflicts { get; internal set; } = [];
    public IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic> Conflicts { get; internal set; } = [];
    public IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic> Introduced { get; internal set; } = [];
    public IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic> Resolved { get; internal set; } = [];
}

public static partial class NtlmodWorkspaceInstaller
{
    public static NtlmodInstallationStatus Installed(string? workspaceRoot, string? modId = null)
        => InspectInstallation(workspaceRoot, null, modId, false);

    public static NtlmodInstallationStatus Check(string? workspaceRoot, string? packagePath, string? updateModId = null)
        => InspectInstallation(workspaceRoot, packagePath, updateModId, true);

    private static NtlmodInstallationStatus InspectInstallation(string? workspaceRoot, string? packagePath,
        string? requestedId, bool candidate)
    {
        var diagnostics = new List<NtlmodWorkspaceInstallDiagnostic>();
        var status = new NtlmodInstallationStatus
        {
            ModId = requestedId, Diagnostics = diagnostics,
            Operation = !candidate ? "installed" : requestedId == null ? "install" : "update"
        };
        NtlmodInstallationStatus Reject(string code, string message)
        {
            Add(diagnostics, code, NtlmodWorkspaceInstallSeverity.Error, message, modId: status.ModId);
            return status;
        }

        var root = NtlmodWorkspacePaths.NormalizeRoot(workspaceRoot);
        if (root == null || requestedId != null && !SafeModId(requestedId) || candidate && string.IsNullOrWhiteSpace(packagePath))
            return Reject(InvalidArgument, "invalid workspace, Mod identity or package argument");
        using var lease = WorkspaceCoordination.TryEnter(root);
        if (lease == null) return Reject(Busy, "another process is operating on this workspace");
        try
        {
            var open = NtlmodWorkspace.Open(root);
            using var pins = new InstallerPaths();
            if (WorkspaceCoordination.IsProtectedOutput(root) || !InspectRoot(root))
                return Reject(WorkspaceInvalid, "unsafe or inaccessible workspace");
            if (OperatingSystem.IsWindows()) pins.Pin(root);
            // Cooperate with an already running R8 writer without creating a lock file on read.
            var legacyLock = Path.Combine(root, ".ntl", InstallerDirectory, LockFile);
            using var fence = Inspect(root, legacyLock, false)
                ? new FileStream(legacyLock, FileMode.Open, FileAccess.Read, FileShare.Read)
                : null;
            if (fence != null && fence.Length != 0) return Reject(TransactionInvalid, "invalid installation lock");
            status.RecoveryRequired = WorkspaceCoordination.Pending(root);
            if (status.RecoveryRequired)
                return Reject(RecoveryRequired, "inspect pending transactions and run explicit recovery first");
            if (open.ExitCode >= 3 || !NtlmodWorkspaceSchemaVersion.IsSupported(open.Metadata?.SchemaVersion ?? 0))
                return Reject(WorkspaceInvalid, "workspace metadata or Mod set is invalid");

            var index = new NtlmodResourceManager(root, open).BuildIndex();
            var analysis = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(open.Mods, index);
            status.CurrentConflicts = status.Conflicts = analysis.Diagnostics;
            var verified = new List<NtlmodManagedMod>();
            status.Managed = verified;
            InstallerReceipt? current = null;
            string receipts = Path.Combine(root, ".ntl", InstallerDirectory, ReceiptsDirectory);
            if (Inspect(root, receipts, true))
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(receipts).Order(StringComparer.Ordinal))
                {
                    var id = Path.GetFileNameWithoutExtension(path);
                    if (!SafeModId(id) || path != ReceiptPath(root, id) || !Inspect(root, path, false))
                        return Reject(TransactionInvalid, "unrecognized receipt path");
                    var receipt = ReadReceipt(path, id, diagnostics);
                    if (receipt == null) return Reject(TransactionInvalid, "receipt failed validation");
                    bool valid = Inspect(root, TargetPath(root, id), true) &&
                        VerifyTree(TargetPath(root, id), receipt, out _);
                    verified.Add(new(id, receipt.Version, valid));
                    if (requestedId == id) current = receipt;
                    if (!valid) Add(diagnostics, ExternalModification, NtlmodWorkspaceInstallSeverity.Error,
                        "managed tree differs from its receipt or is inaccessible", modId: id);
                }
            }
            status.CurrentVersion = current?.Version;
            if (verified.Any(m => !m.Verified)) return status;
            if (!candidate && requestedId != null && current == null) return Reject(NotManaged, "no managed installation");

            int projectedCount = open.Mods.Count;
            int managedCount = verified.Count;
            if (candidate)
            {
                if (!TryReadPackage(packagePath!, out var package, out var error, status))
                    return Reject(PackageInvalid, error ?? "package validation failed");
                using var plan = package!;
                var manifest = plan.Container.Manifest!.Manifest!;
                var id = manifest.Id;
                status.ContainerValid = status.ManifestValid = true;
                status.ModId = id;
                status.CandidateVersion = manifest.Version;
                status.CurrentVersion = verified.FirstOrDefault(m => m.ModId == id)?.Version;
                status.IntegrityVerified = false;
                InstallerReceipt receipt;
                try { receipt = ReceiptFromPackage(plan, id); }
                catch (Exception e) when (e is not OutOfMemoryException)
                { return Reject(IntegrityFailure, "bounded package verification failed"); }
                if (!ValidateReceipt(receipt, id, out var invalid)) return Reject(PackageInvalid, invalid);
                status.IntegrityVerified = true;
                if (requestedId == null)
                {
                    if (status.IsManaged || Inspect(root, TargetPath(root, id), true)
                        || open.Mods.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                        return Reject(TargetExists, "installation cannot replace or adopt an existing Mod");
                    projectedCount++;
                    managedCount++;
                }
                else
                {
                    if (requestedId != id) return Reject(IdentityMismatch, "package belongs to a different Mod");
                    if (current == null) return Reject(NotManaged, "update needs a verified installation");
                    if (!NtlmodSemVer.TryParse(current.Version, out var old, out _))
                        return Reject(TransactionInvalid, "installed version is invalid");
                    int comparison = manifest.ParsedVersion!.Value.CompareTo(old);
                    if (comparison < 0) return Reject(DowngradeRefused, "downgrade is refused");
                    if (comparison == 0 && !ReceiptContentEquals(receipt, current))
                        return Reject(SameVersionChanged, "same version with different bytes");
                }
                analysis = ProjectCandidate(root, open, index, id, plan, receipt);
                status.Conflicts = analysis.Diagnostics;
                static string Key(NtlmodWorkspaceCoexistenceDiagnostic d) => JsonSerializer.Serialize(d);
                status.Introduced = status.Conflicts.ExceptBy(status.CurrentConflicts.Select(Key), Key).ToArray();
                status.Resolved = status.CurrentConflicts.ExceptBy(status.Conflicts.Select(Key), Key).ToArray();
                if (status.Conflicts.Any(d => d.Code == NtlmodWorkspaceCoexistenceCodes.DuplicateModIdentity))
                    return Reject(TargetExists, "duplicate identity");
            }

            var dependencies = analysis.DependencyResolution;
            var order = dependencies.Graph?.DependencyFirstOrder();
            status.DependenciesSatisfied = dependencies.ErrorCount == 0 && order?.Count == projectedCount;
            // Conservative workspace-wide prerequisite. Host policy, API and adapters are checked separately.
            status.CanActivate = projectedCount > 0 && managedCount == projectedCount && analysis.Ok
                && status.DependenciesSatisfied && (candidate || index.ErrorCount == 0);
            if (status.CanActivate) status.LoadOrder = order!;
            status.Allowed = true;
            status.ExitCode = 0;
            return status;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Reject(IoFailure, "installation evidence could not be inspected safely: " + e.GetType().Name);
        }
    }

    private static bool InspectRoot(string root) =>
        NtlmodArchivePaths.TryGetAttributes(root, out var attributes, out _)
        && NtlmodArchivePaths.IsDirectory(attributes) && !NtlmodArchivePaths.IsReparsePoint(attributes);

    internal static bool TryVerifiedFiles(string root, string modId,
        out IReadOnlyDictionary<string, (long Length, string Sha256)> files)
    {
        files = new Dictionary<string, (long, string)>();
        using var lease = WorkspaceCoordination.TryEnter(root);
        if (lease == null || !SafeModId(modId)) return false;
        try
        {
            root = Path.GetFullPath(root);
            if (!WorkspaceCoordination.SafeAncestors(root) || !InspectRoot(root) || WorkspaceCoordination.Pending(root)
                || !Inspect(root, ReceiptPath(root, modId), false) || !Inspect(root, TargetPath(root, modId), true))
                return false;
            var receipt = ReadReceipt(ReceiptPath(root, modId), modId, []);
            if (receipt == null || !VerifyTree(TargetPath(root, modId), receipt, out _)) return false;
            files = receipt.Files.ToDictionary(f => f.Path, f => (f.Length, f.Sha256), StringComparer.Ordinal);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    private static NtlmodWorkspaceCoexistenceDiagnostic[] ProjectConflicts(string root,
        NtlmodWorkspaceOpenResult open, string targetId, PackagePlan package, InstallerReceipt newReceipt)
        => ProjectCandidate(root, open, new NtlmodResourceManager(root, open).BuildIndex(), targetId,
            package, newReceipt).Diagnostics.ToArray();

    private static NtlmodWorkspaceCoexistenceResult ProjectCandidate(string root, NtlmodWorkspaceOpenResult open,
        NtlmodWorkspaceResourceIndex index, string id, PackagePlan plan, InstallerReceipt receipt)
    {
        var manifest = plan.Container.Manifest!.Manifest!;
        var directory = "mods/" + id;
        var prefix = directory + "/";
        var candidate = new NtlmodWorkspaceMod
        {
            DirectoryName = directory, RootPath = TargetPath(root, id),
            ManifestPath = Path.Combine(TargetPath(root, id), NtlmodManifestFormat.FileName),
            Manifest = manifest, ManifestResult = plan.Container.Manifest, Ok = true
        };
        // Replace exactly this physical directory. Do not hide aliases or duplicate identities.
        var mods = open.Mods.Where(m => m.DirectoryName != directory).Append(candidate).ToArray();
        var records = index.Records.Where(r => !r.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var missing = manifest.Resources.Select(r => r.Path.Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        foreach (var file in receipt.Files)
            records.Add(new() { Path = prefix + file.Path, Kind = NtlmodResourceKind.File, Length = file.Length,
                Sha256 = file.Sha256, DeclaredByManifest = missing.Remove(file.Path) });
        foreach (var dir in receipt.Directories)
            records.Add(new() { Path = prefix + dir, Kind = NtlmodResourceKind.Directory });
        foreach (var path in missing)
            records.Add(new() { Path = prefix + path, Kind = NtlmodResourceKind.Missing, DeclaredByManifest = true });
        return NtlmodWorkspaceCoexistenceAnalyzer.Analyze(mods,
            new NtlmodWorkspaceResourceIndex { RootPath = root, Records = records });
    }
}
