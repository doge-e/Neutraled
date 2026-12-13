using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder;

/// <summary>
/// Task134 preparation only. Captures a regular file by identity and digest. The only published
/// output is a detached preview under the OS temporary directory. There is no apply operation.
/// </summary>
public sealed class NlsCandidatePreparation
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private readonly string root;
    private readonly string identity;
    public NlsWritebackSource Source { get; }

    private NlsCandidatePreparation(string root, string identity, NlsWritebackSource source)
        => (this.root, this.identity, Source) = (root, identity, source);

    public static NlsCandidatePreparation Capture(string directory, string relative, NlsLanguage language)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("file identity verification needs Windows");
        if (!Path.IsPathFullyQualified(directory)
            || !NtlmodWorkspacePaths.TryNormalizeRelative(relative, out string normalized, out _) || normalized != relative)
            throw new InvalidDataException("NLS-PREVIEW-PATH");
        string root = Path.GetFullPath(directory);
        using var lease = WorkspaceCoordination.TryEnter(root) ?? throw new IOException("WS-BUSY");
        using var pins = new InstallerPaths();
        using var file = OpenSource(root, relative, pins);
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        return new(root, InstallerPaths.Identity(file.SafeFileHandle),
            NlsWritebackSource.FromBytes(relative, bytes, language));
    }

    private static FileStream OpenSource(string root, string relative, InstallerPaths pins)
    {
        var path = Path.Combine(root, relative);
        if (!NtlmodWorkspacePaths.IsWithinRoot(root, path)) throw new InvalidDataException("NLS-PREVIEW-PATH");
        pins.Pin(Path.GetDirectoryName(path)!);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("NLS-PREVIEW-TYPE");
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length > MaxBytes || InstallerPaths.Identity(file.SafeFileHandle) != InstallerPaths.Identity(path, false))
                throw new InvalidDataException("NLS-PREVIEW-SOURCE");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public NlsPreviewResult Prepare(NlsWritebackPlan? plan)
    {
        if (plan is not { Ready: true, OutputText: not null } || !ReferenceEquals(plan.Source, Source)
            || plan.BlockingDiagnosticCodes.Count != 0 || plan.HasChanges != (Source.Text != plan.OutputText)
            || plan.HasChanges != (plan.HunkCount > 0 && plan.Changes.Count != 0))
            return new("NLS-PREVIEW-PLAN", null);
        using var lease = WorkspaceCoordination.TryEnter(root);
        if (lease == null) return new("WS-BUSY", null);
        string? directory = null;
        string? owned = null;
        try
        {
            using var pins = new InstallerPaths();
            using var source = OpenSource(root, Source.File, pins);
            if (InstallerPaths.Identity(source.SafeFileHandle) != identity || source.Length != Source.ByteCount
                || !Convert.ToHexStringLower(SHA256.HashData(source)).Equals(Source.Sha256Hex, StringComparison.Ordinal))
                return new("NLS-PREVIEW-STALE", null);
            var utf8 = new UTF8Encoding(false, true);
            if (utf8.GetByteCount(plan.OutputText) > MaxBytes) return new("NLS-PREVIEW-LIMIT", null);
            var bytes = utf8.GetBytes(plan.OutputText);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != plan.OutputSha256Hex)
                return new("NLS-PREVIEW-DIGEST", null);
            if (plan.IsNoOp) return new("NLS-PREVIEW-UNCHANGED", null);

            directory = Directory.CreateTempSubdirectory("ntl-nls-preview-").FullName;
            pins.Pin(directory);
            var pending = Path.Combine(directory, "preview.tmp");
            var output = Path.Combine(directory, "preview.utf8");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = InstallerPaths.Identity(stream.SafeFileHandle);
                stream.Write(bytes);
                stream.Flush(true);
            }
            using (var verify = File.OpenRead(pending))
                if (owned != InstallerPaths.Identity(verify.SafeFileHandle)
                    || Convert.ToHexStringLower(SHA256.HashData(verify)) != plan.OutputSha256Hex)
                    throw new InvalidDataException("NLS-PREVIEW-DIGEST");
            InstallerPaths.Rename(pending, output, false, sourceId: owned, contentHash: plan.OutputSha256Hex);
            return new("NLS-PREVIEW-READY", output);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (directory != null)
            {
                try
                {
                    var pending = Path.Combine(directory, "preview.tmp");
                    using (var cleanupPins = new InstallerPaths())
                    {
                        cleanupPins.Pin(directory);
                        if (owned != null)
                            InstallerPaths.Remove(pending, false, sourceId: owned, contentHash: plan.OutputSha256Hex);
                    }
                    Directory.Delete(directory, false);
                }
                catch (Exception cleanup) when (cleanup is not OutOfMemoryException)
                { return new("NLS-PREVIEW-CLEANUP", null); }
            }
            return new("NLS-PREVIEW-IO", null);
        }
    }
}

public sealed record NlsPreviewResult(string Code, string? CandidatePath);
