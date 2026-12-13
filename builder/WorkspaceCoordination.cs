using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder;

/// <summary>
/// Proposed, synchronous, fail-fast protocol. All participating processes acquire the workspace
/// mutex before the legacy installer file lock. No lock files are created for reads. Only nested
/// reads (including reads by the current writer) are allowed. Never await while holding a lease.
/// </summary>
internal static class WorkspaceCoordination
{
    [ThreadStatic] private static HashSet<string>? held;
    private sealed class Lease(Mutex mutex, string name, bool outer) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (outer) held!.Remove(name);
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    internal static IDisposable? TryEnter(string root) => Acquire(root, false);
    internal static IDisposable? TryEnterWrite(string root) => Acquire(root, true);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string path, StringBuilder result, uint capacity);

    private static IDisposable? Acquire(string root, bool write)
    {
        Mutex? mutex = null;
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (OperatingSystem.IsWindows())
            {
                // Expand 8.3 aliases. New workspaces may have a missing suffix.
                var expanded = new StringBuilder(32768);
                var existing = path;
                while (true)
                {
                    uint size = GetLongPathNameW(existing, expanded, (uint)expanded.Capacity);
                    if (size >= expanded.Capacity) return null;
                    if (size != 0)
                    {
                        path = expanded.ToString() + path[existing.Length..];
                        break;
                    }
                    if (Path.GetDirectoryName(existing) is not { } parent) break;
                    existing = parent;
                }
                if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
                path = path.ToUpperInvariant();
            }
            string name = (OperatingSystem.IsWindows() ? @"Global\" : "") +
                "Neutraled.Workspace." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
            held ??= new(StringComparer.Ordinal);
            if (write && held.Contains(name)) return null;
            mutex = new Mutex(false, name);
            try { if (!mutex.WaitOne(0)) return null; }
            catch (AbandonedMutexException) { /* Ownership transferred. Revalidate all disk evidence. */ }
            var lease = new Lease(mutex, name, held.Add(name));
            mutex = null;
            return lease;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        finally { mutex?.Dispose(); }
    }

    // Check each existing component. A missing suffix is legitimate for creation. An I/O failure
    // or a file masquerading as a parent is never proof of absence.
    internal static bool SafeAncestors(string path)
    {
        var chain = new Stack<string>();
        for (var p = Path.GetDirectoryName(Path.GetFullPath(path)); p != null; p = Path.GetDirectoryName(p))
            chain.Push(p);
        foreach (var p in chain)
        {
            if (!NtlmodArchivePaths.TryGetAttributes(p, out var attrs, out var error)) return error == null;
            if (!NtlmodArchivePaths.IsDirectory(attrs) || NtlmodArchivePaths.IsReparsePoint(attrs)) return false;
        }
        return true;
    }

    internal static bool IsProtectedOutput(string path)
    {
        var full = Path.GetFullPath(path);
        if (!SafeAncestors(full)) return true;
        for (var parent = Path.GetDirectoryName(full); parent != null; parent = Path.GetDirectoryName(parent))
        {
            var rel = Path.GetRelativePath(parent, full).Replace('\\', '/');
            var first = rel.Split('/')[0];
            if (!first.Equals(".ntl", StringComparison.OrdinalIgnoreCase)
                && !first.Equals("mods", StringComparison.OrdinalIgnoreCase)
                && !first.Equals("workspace.json", StringComparison.OrdinalIgnoreCase)) continue;
            if (NtlmodArchivePaths.TryGetAttributes(Path.Combine(parent, "workspace.json"),
                    out _, out var error) || error != null) return true;
        }
        return false;
    }

    internal static bool Pending(string root)
    {
        var installer = Path.Combine(root, ".ntl", "installer");
        foreach (var child in new[] { "transactions", "receipts" })
        {
            var dir = Path.Combine(installer, child);
            if (!SafeAncestors(dir)) return true;
            if (!NtlmodArchivePaths.TryGetAttributes(dir, out var attr, out var error))
            {
                if (error != null) return true;
                continue;
            }
            if (!NtlmodArchivePaths.IsDirectory(attr) || NtlmodArchivePaths.IsReparsePoint(attr)) return true;
            if (Directory.EnumerateFileSystemEntries(dir).Any(p =>
                    child == "transactions" || !p.EndsWith(".json", StringComparison.Ordinal))) return true;
        }
        return false;
    }
}
