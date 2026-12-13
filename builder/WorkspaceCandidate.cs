namespace Neutraled.Builder;

/// <summary>Owned temporary file for workspace metadata, configuration and derived writes.</summary>
internal sealed class WorkspaceCandidate : IDisposable
{
    private readonly InstallerPaths parents = new();
    private string? identity;
    private string? owned;
    private byte[]? expected;

    public void Write(string path, byte[] bytes)
    {
        if (OperatingSystem.IsWindows()) parents.Pin(Path.GetDirectoryName(path)!);
        if (!WorkspaceCoordination.SafeAncestors(path)) throw new IOException("unsafe output parent");
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (OperatingSystem.IsWindows()) identity = InstallerPaths.Identity(output.SafeFileHandle);
        owned = path;
        output.Write(bytes);
        output.Flush(true);
        expected = bytes;
    }

    public void Publish(string destination, bool replace)
    {
        if (owned == null || expected == null || Path.GetDirectoryName(owned) != Path.GetDirectoryName(destination)
            || !WorkspaceCoordination.SafeAncestors(owned))
            throw new IOException("unverified publication");
        if (NtlmodArchivePaths.TryGetAttributes(destination, out var attributes, out var error)
            && (NtlmodArchivePaths.IsReparsePoint(attributes) || NtlmodArchivePaths.IsDirectory(attributes))
            || error != null)
            throw new IOException("unsafe publication target");
        if (OperatingSystem.IsWindows())
            InstallerPaths.Rename(owned, destination, false, replace, expected, identity);
        else
        {
            using (var stream = File.OpenRead(owned))
                if (stream.Length != expected.Length
                    || !System.Security.Cryptography.SHA256.HashData(stream).AsSpan()
                        .SequenceEqual(System.Security.Cryptography.SHA256.HashData(expected)))
                    throw new IOException("candidate changed");
            File.Move(owned, destination, replace);
        }
        owned = null;
    }

    public void Discard()
    {
        if (owned == null) return;
        if (!WorkspaceCoordination.SafeAncestors(owned)) throw new IOException("unsafe cleanup parent");
        if (OperatingSystem.IsWindows()) InstallerPaths.Remove(owned, false, expected, identity);
        else File.Delete(owned);
        owned = null;
    }

    public void Dispose() => parents.Dispose();
}
