// Windows-only transaction operations. Keep the actual objects pinned across security-sensitive
// mutations. Checking the string name is not sufficient when a directory can become a junction.
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder;

internal sealed class InstallerPaths : IDisposable
{
    private const uint ReadAttributes = 0x80, DeleteAccess = 0x10000, GenericRead = 0x80000000;
    private const uint OpenReparsePoint = 0x200000, BackupSemantics = 0x2000000;
    private readonly Stack<SafeFileHandle> handles = new();
    private readonly HashSet<string> pinned = new(StringComparer.Ordinal);

    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;

        public readonly string Identity =>
            $"{Volume:x8}{IndexHigh:x8}{IndexLow:x8}{Created.dwHighDateTime:x8}{Created.dwLowDateTime:x8}";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] buffer, int length);

    private static IOException WinError(string action) => new(action, new Win32Exception(Marshal.GetLastWin32Error()));

    private static SafeFileHandle Open(string path, bool directory, uint access, out Info info)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("installer needs Windows handle protection");
        // A rename opens its destination parent for adding a child. Directory pins
        // must admit that operation while rejecting deletion of the directory itself.
        var share = directory ? FileShare.ReadWrite : FileShare.Read;
        var handle = CreateFileW(path, ReadAttributes | access, share, IntPtr.Zero,
            3 /* OPEN_EXISTING */, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info)) throw WinError("cannot pin installer path");
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || info.Attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new IOException("wrong type or reparse point in installer path");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    // Ancestors are opened top-down without share-delete. Volume roots are fixed.
    public void Pin(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.GetDirectoryName(path);
        if (parent is null || pinned.Contains(path)) return;
        Pin(parent);
        // A metadata-only open does not participate in Windows share checks. Request
        // FILE_LIST_DIRECTORY so a conflicting rename must acquire share-delete first.
        handles.Push(Open(path, true, 1 /* FILE_LIST_DIRECTORY */, out _));
        pinned.Add(path);
    }

    public static string Identity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw WinError("cannot read file identity");
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("expected a regular file");
        return info.Identity;
    }

    public static string Identity(string path, bool directory)
    {
        using var handle = Open(path, directory, 0, out var info);
        return info.Identity;
    }

    // R8-compatible zero-byte lock. Never follow the final path or open a replacement by
    // accident. An occupied candidate cannot be adopted by an OPEN_ALWAYS operation.
    public static SafeFileHandle AcquireLock(string path, string? expectedIdentity)
    {
        var handle = CreateFileW(path, GenericRead | 0x40000000 /* GENERIC_WRITE */, FileShare.None,
            IntPtr.Zero, expectedIdentity == null ? 1u /* CREATE_NEW */ : 3u /* OPEN_EXISTING */,
            OpenReparsePoint, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
                throw WinError("workspace lock cannot be opened");
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                || info.Links != 1 || info.SizeLow != 0 || info.SizeHigh != 0
                || expectedIdentity != null && expectedIdentity != info.Identity)
                throw new IOException("workspace lock changed or is not a regular empty file");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    public static void Rename(string source, string destination, bool directory, bool replace = false,
        byte[]? expected = null, string? sourceId = null, string? contentHash = null)
    {
        using var handle = Open(source, directory, DeleteAccess | (directory ? 0 : GenericRead), out var info);
        if (sourceId != null && info.Identity != sourceId) throw new IOException("source identity changed");
        if (expected != null) RequireBytes(handle, expected);
        if (contentHash != null) RequireHash(handle, contentHash);
        // FILE_RENAME_INFO has a pointer-aligned RootDirectory followed by a byte count and UTF-16 name.
        var name = Encoding.Unicode.GetBytes(Path.GetFullPath(destination));
        var offset = IntPtr.Size * 2;
        var data = new byte[offset + 4 + name.Length + 2];
        if (replace) data[0] = 1;
        BitConverter.GetBytes(name.Length).CopyTo(data, offset);
        name.CopyTo(data, offset + 4);
        if (!SetFileInformationByHandle(handle, 3 /* FileRenameInfo */, data, data.Length))
            throw WinError("installer rename failed");
    }

    private static void RequireBytes(SafeFileHandle handle, byte[] bytes)
    {
        if (RandomAccess.GetLength(handle) != bytes.Length) throw new IOException("document length changed");
        using var stream = new FileStream(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read);
        if (!SHA256.HashData(stream).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
            throw new IOException("document content changed");
        GC.KeepAlive(handle);
    }

    private static void RequireHash(SafeFileHandle handle, string expected)
    {
        using var stream = new FileStream(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read);
        if (!StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected))
            throw new IOException("file changed during verification");
        GC.KeepAlive(handle);
    }

    // Remove the opened object only. A directory must be empty, a document byte-identical.
    public static void Remove(string path, bool directory, byte[]? expected = null,
        string? sourceId = null, string? contentHash = null)
    {
        using var handle = Open(path, directory, DeleteAccess | (directory ? 0 : GenericRead), out var info);
        if (sourceId != null && info.Identity != sourceId) throw new IOException("removal identity changed");
        if (expected != null) RequireBytes(handle, expected);
        if (contentHash != null) RequireHash(handle, contentHash);
        if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, new byte[] { 1 }, 1))
            throw WinError("installer removal failed");
    }

    public void Dispose()
    {
        while (handles.TryPop(out var handle)) handle.Dispose();
    }
}
