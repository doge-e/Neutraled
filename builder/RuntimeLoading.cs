using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder;

internal sealed record RuntimeModulePlan(RuntimeRegistration Registration, RuntimeCapability Granted);

internal sealed record RuntimeLoadedMod(
    string ReceiptDigest, string ManifestDigest, string[] Dependencies,
    Dictionary<string, RuntimeResource> Resources, Dictionary<string, RuntimeLoadedUnit> Units);

internal static class RuntimeManifestLoader
{
    // No module callbacks while the synchronous Workspace lease is held. Initialization and
    // activation each obtain a fresh verified installation view, without triggering recovery.
    internal static List<(string Id, RuntimeLoadedMod Data)> Load(string root,
        IReadOnlyDictionary<string, RuntimeModulePlan> plans, int readLimit, Action<RuntimeDiagnostic> notice)
    {
        using var lease = WorkspaceCoordination.TryEnter(root)
            ?? throw new RuntimeRejection("RT-WORKSPACE-BUSY", "manifest");
        if (!WorkspaceCoordination.SafeAncestors(root) || WorkspaceCoordination.Pending(root))
            throw new RuntimeRejection("RT-RECOVERY-REQUIRED", "manifest");
        var open = NtlmodWorkspace.Open(root);
        var duplicate = open.Mods.Where(m => m.ManifestResult?.Ok == true)
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new RuntimeRejection("RT-IDENTITY-DUPLICATE", "manifest", duplicate.Key);
        if (open.ExitCode >= 3 || open.Mods.Any(m => !m.Ok || m.Manifest == null))
            throw new RuntimeRejection("RT-MANIFEST-INVALID", "manifest",
                open.Mods.FirstOrDefault(m => !m.Ok)?.Id);
        if (open.Mods.Count == 0 || open.Mods.Count > RuntimeHost.MaxMods)
            throw new RuntimeRejection("RT-MOD-COUNT", "manifest");

        var resolved = NtlmodDependencyResolver.Resolve(open.Mods);
        if (resolved.ExitCode >= 3 || resolved.Graph?.DependencyFirstOrder() is not { } order)
            throw new RuntimeRejection("RT-DEPENDENCY", "resolve",
                resolved.Diagnostics.FirstOrDefault(d => d.Severity >= NtlmodWorkspaceSeverity.Error)?.ModId);
        var status = NtlmodWorkspaceInstaller.Installed(root);
        if (status.RecoveryRequired)
            throw new RuntimeRejection("RT-RECOVERY-REQUIRED", "manifest");
        if (!status.Ok || !status.CanActivate || !order.SequenceEqual(status.LoadOrder, StringComparer.Ordinal))
            throw new RuntimeRejection("RT-NOT-ACTIVATABLE", "manifest",
                status.Diagnostics.FirstOrDefault()?.ModId ?? status.Conflicts.FirstOrDefault()?.ModIds.FirstOrDefault());

        var installed = status.Managed.ToDictionary(m => m.ModId, StringComparer.Ordinal);
        var mods = open.Mods.ToDictionary(m => m.Id!, StringComparer.Ordinal);
        if (mods.Count != plans.Count || mods.Count != installed.Count || mods.Count != order.Count)
            throw new RuntimeRejection("RT-REGISTRATION-SET", "manifest");
        var result = new List<(string, RuntimeLoadedMod)>();
        var ready = new HashSet<string>(StringComparer.Ordinal);
        var language = new RuntimeLanguageLoader();
        foreach (string id in order)
        {
            var mod = mods[id];
            var receiptDigest = RuntimeFiles.ReceiptDigest(root, id);
            if (!plans.TryGetValue(id, out var plan) || !installed.TryGetValue(id, out var managed) ||
                !managed.Verified || managed.Version != plan.Registration.Version || managed.Version != mod.Version ||
                !NtlmodWorkspaceInstaller.TryVerifiedFiles(root, id, out var files) ||
                !files.TryGetValue(NtlmodManifestFormat.FileName, out var manifestFile))
                throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "manifest", id);

            var bytes = RuntimeFiles.Read(root, new RuntimeResource(id, NtlmodManifestFormat.FileName, null,
                manifestFile.Length, manifestFile.Sha256), 1024 * 1024);
            var read = NtlmodManifestReader.ReadText(RuntimeFiles.Text(bytes), NtlmodManifestFormat.FileName);
            if (read.ExitCode >= 3 || read.ErrorCount != 0 || read.Manifest is not { } manifest ||
                manifest.Id != id || manifest.Version != managed.Version ||
                manifest.ManifestVersion != NtlmodManifestFormat.CurrentVersion ||
                NtlmodManifestWriter.Serialize(manifest) != NtlmodManifestWriter.Serialize(mod.Manifest!))
                throw new RuntimeRejection("RT-MANIFEST-INVALID", "manifest", id);
            if (read.Diagnostics.Any(d => d.Code is NtlmodManifestCodes.UnknownField or NtlmodManifestCodes.UnknownNestedField))
                notice(new("RT-OPAQUE-MANIFEST-FIELDS", id, "manifest", false));
            // Unknown fields and extra remain opaque per the NTLMOD contract. Only explicit,
            // version-bound module registrations can request a host API or capabilities.
            var api = RuntimeApi.Check(plan.Registration.RequiredApi);
            if (!api.Ok) throw new RuntimeRejection(api.Error!.Code, "api", id);
            var product = manifest.Compatibility?.Neutraled;
            if (!NtlmodSemVer.TryParse(Paths.ProductVersion(), out var version, out _) ||
                product?.Min is { } min && version < min || product?.Max is { } max && version > max)
                throw new RuntimeRejection("RT-PRODUCT-INCOMPATIBLE", "manifest", id);
            if (manifest.Compatibility?.Game is not null)
                throw new RuntimeRejection("RT-GAME-UNBOUND", "manifest", id);
            if (manifest.Environment?.RequiresExternalExecutables == true ||
                manifest.Environment?.Os is { Count: > 0 } os && !os.Contains(PlatformId))
                throw new RuntimeRejection("RT-ENVIRONMENT-UNSUPPORTED", "manifest", id);

            var resources = new Dictionary<string, RuntimeResource>(StringComparer.Ordinal);
            foreach (var entry in manifest.Resources)
            {
                if (!NtlmodWorkspacePaths.TryNormalizeRelative(entry.Path, out var path, out _) ||
                    path == NtlmodManifestFormat.FileName)
                    throw new RuntimeRejection("RT-RESOURCE-PATH", "manifest", id);
                if (!files.TryGetValue(path, out var file))
                {
                    if (entry.Optional) continue;
                    throw new RuntimeRejection("RT-RESOURCE-MISSING", "manifest", id);
                }
                resources.Add(path, new RuntimeResource(id, path, entry.Kind, file.Length, file.Sha256));
            }
            var dependencies = manifest.Dependencies.Where(d => !d.Optional).Select(d => d.Id).ToArray();
            if (dependencies.Any(d => !ready.Contains(d)))
                throw new RuntimeRejection("RT-DEPENDENCY-ORDER", "resolve", id);
            var units = language.Load(root, plan.Registration, resources, readLimit);
            if (RuntimeFiles.ReceiptDigest(root, id) != receiptDigest)
                throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "manifest", id);
            result.Add((id, new RuntimeLoadedMod(receiptDigest, manifestFile.Sha256, dependencies, resources, units)));
            ready.Add(id);
        }
        return result;
    }

    internal static string PlatformId => OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "unknown";
}

internal static class RuntimeFiles
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string Text(byte[] data) =>
        Utf8.GetString(data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? data.AsSpan(3) : data.AsSpan());

    // Bind each live read to the same verified receipt, not just to a surviving path after a
    // reinstall or an update which happened to reuse identical resource bytes.
    internal static string ReceiptDigest(string root, string id)
    {
        try
        {
            var path = NtlmodWorkspaceInstaller.ReceiptPath(root, id);
            if (!NtlmodManifestSemantics.IsValidModId(id) || !WorkspaceCoordination.SafeAncestors(path) ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "receipt", id);
            using var pins = new InstallerPaths();
            if (OperatingSystem.IsWindows()) pins.Pin(Path.GetDirectoryName(path)!);
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 32 * 1024 * 1024 || OperatingSystem.IsWindows() &&
                InstallerPaths.Identity(stream.SafeFileHandle) != InstallerPaths.Identity(path, false))
                throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "receipt", id);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeRejection("RT-INSTALLATION-CHANGED", "receipt", id);
        }
    }

    // Path is derived from a verified declaration, never from an adapter-supplied absolute path.
    internal static byte[] Read(string root, RuntimeResource item, int limit)
    {
        try { return ReadCore(root, item, limit); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeRejection("RT-RESOURCE-UNREADABLE", "read", item.ModId);
        }
    }

    private static byte[] ReadCore(string root, RuntimeResource item, int limit)
    {
        if (item.Length < 0 || item.Length > limit)
            throw new RuntimeRejection("RT-RESOURCE-LIMIT", "read", item.ModId);
        var relative = NtlmodWorkspaceLayout.ModsDirectoryName + "/" + item.ModId + "/" + item.Path;
        if (!NtlmodWorkspacePaths.TryNormalizeRelative(item.Path, out var normalized, out _) || normalized != item.Path)
            throw new RuntimeRejection("RT-RESOURCE-PATH", "read", item.ModId);
        string Probe()
        {
            if (!WorkspaceCoordination.SafeAncestors(root) ||
                (File.GetAttributes(root) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new RuntimeRejection("RT-RESOURCE-PATH", "read", item.ModId);
            var status = NtlmodArchivePaths.ProbeExistingPath(root, relative, out var full, out var attrs, out _);
            if (status == NtlmodPathProbeStatus.Missing)
                throw new RuntimeRejection("RT-RESOURCE-MISSING", "read", item.ModId);
            if (status != NtlmodPathProbeStatus.Ok || NtlmodArchivePaths.IsDirectory(attrs) ||
                !NtlmodWorkspacePaths.IsWithinRoot(root, full))
                throw new RuntimeRejection("RT-RESOURCE-PATH", "read", item.ModId);
            return full;
        }

        var path = Probe();
        using var pins = new InstallerPaths();
        string? identity = null;
        if (OperatingSystem.IsWindows())
        {
            pins.Pin(Path.GetDirectoryName(path)!);
            identity = InstallerPaths.Identity(path, directory: false);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (identity is not null && (InstallerPaths.Identity(stream.SafeFileHandle) != identity ||
            InstallerPaths.Identity(path, directory: false) != identity))
            throw new RuntimeRejection("RT-RESOURCE-PATH", "read", item.ModId);
        if (stream.Length != item.Length)
            throw new RuntimeRejection("RT-RESOURCE-CHANGED", "read", item.ModId);
        var bytes = new byte[(int)item.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || Probe() != path ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), item.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new RuntimeRejection("RT-RESOURCE-CHANGED", "read", item.ModId);
        return bytes;
    }
}
