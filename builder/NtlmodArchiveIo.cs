// Neutraled.Builder.NtlmodArchiveIo - shared path, reparse-point and hashing helpers for the
// P3-R4 deterministic packer and transactional extractor prototype (Task142).
//
// Status: Proposed - Not Approved - Not Frozen. This file only implements the prototype rules
// exercised by tools/ntlmod-pack-test.ps1 and tools/ntlmod-extract-test.ps1; it does not define a
// frozen contract and it is not wired into the shipping CLI.
//
// The helpers here are deliberately fail-closed:
//   * every incoming relative path is re-validated lexically, even when a reader already did it;
//   * containment is decided on canonical full paths with a separator boundary and OrdinalIgnoreCase
//     (Windows semantics), never on string prefixes without a boundary;
//   * every existing directory component is inspected for FileAttributes.ReparsePoint before any
//     write, so a junction/symlink cannot redirect extraction outside the staging root;
//   * recursive staging cleanup removes reparse points as links and never walks through them.
//
// BCL-only so the two PowerShell test scripts can compile this file standalone.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder;

/// <summary>Severity of a pack/extract prototype diagnostic (Proposed).</summary>
public enum NtlmodArchiveSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>One structured pack/extract finding: stable code, optional entry, English message.</summary>
public sealed class NtlmodArchiveDiagnostic
{
    public required string Code { get; init; }
    public NtlmodArchiveSeverity Severity { get; init; } = NtlmodArchiveSeverity.Error;
    public string? Entry { get; init; }
    public required string Message { get; init; }
    public bool Fatal => Severity == NtlmodArchiveSeverity.Error;

    public override string ToString() =>
        Code + (Entry is null ? "" : " [" + Entry + "]") + ": " + Message;
}

/// <summary>Stable diagnostic codes for the P3-R4 pack/extract prototype (Proposed).</summary>
public static class NtlmodArchiveCodes
{
    // ---- pack (D1) -------------------------------------------------------------------------
    public const string PackArgument = "PACK-ARGUMENT";
    public const string PackInputRootMissing = "PACK-INPUT-ROOT-MISSING";
    public const string PackInputRootReparse = "PACK-INPUT-ROOT-REPARSE";
    public const string PackManifestMissing = "PACK-MANIFEST-MISSING";
    public const string PackManifestOutside = "PACK-MANIFEST-OUTSIDE";
    public const string PackManifestName = "PACK-MANIFEST-NAME";
    public const string PackManifestReparse = "PACK-MANIFEST-REPARSE";
    public const string PackManifestRead = "PACK-MANIFEST-READ";
    public const string PackManifestInvalid = "PACK-MANIFEST-INVALID";
    public const string PackManifestVersion = "PACK-MANIFEST-VERSION";
    public const string PackManifestLimit = "PACK-MANIFEST-LIMIT";
    public const string PackOutputInside = "PACK-OUTPUT-INSIDE";
    public const string PackOutputExists = "PACK-OUTPUT-EXISTS";
    public const string PackOutputDirectory = "PACK-OUTPUT-DIRECTORY";
    public const string PackResourcePath = "PACK-RESOURCE-PATH";
    public const string PackResourceExcluded = "PACK-RESOURCE-EXCLUDED";
    public const string PackResourceDuplicate = "PACK-RESOURCE-DUPLICATE";
    public const string PackResourceMissing = "PACK-RESOURCE-MISSING";
    public const string PackResourceNotFile = "PACK-RESOURCE-NOT-FILE";
    public const string PackResourceReparse = "PACK-RESOURCE-REPARSE";
    public const string PackResourceLimit = "PACK-RESOURCE-LIMIT";
    public const string PackResourceRead = "PACK-RESOURCE-READ";
    public const string PackLimitEntries = "PACK-LIMIT-ENTRIES";
    public const string PackLimitTotal = "PACK-LIMIT-TOTAL";
    public const string PackVerify = "PACK-VERIFY";
    public const string PackIo = "PACK-IO";
    public const string PackInternal = "PACK-INTERNAL";

    // ---- extract (D2/D3) -------------------------------------------------------------------
    public const string ExtractArgument = "EXT-ARGUMENT";
    public const string ExtractContainerMissing = "EXT-CONTAINER-MISSING";
    public const string ExtractContainerNotOpened = "EXT-CONTAINER-NOT-OPENED";
    public const string ExtractContainerRejected = "EXT-CONTAINER-REJECTED";
    public const string ExtractManifestRejected = "EXT-MANIFEST-REJECTED";
    public const string ExtractEntryDirectory = "EXT-ENTRY-DIRECTORY";
    public const string ExtractEntrySymlink = "EXT-ENTRY-SYMLINK";
    public const string ExtractEntryMethod = "EXT-ENTRY-METHOD";
    public const string ExtractEntryFlags = "EXT-ENTRY-FLAGS";
    public const string ExtractEntryLimit = "EXT-ENTRY-LIMIT";
    public const string ExtractEntryPath = "EXT-ENTRY-PATH";
    public const string ExtractEntryDuplicate = "EXT-ENTRY-DUPLICATE";
    public const string ExtractEntryRead = "EXT-ENTRY-READ";
    public const string ExtractEntryCrc = "EXT-ENTRY-CRC";
    public const string ExtractEntrySize = "EXT-ENTRY-SIZE";
    public const string ExtractStageParent = "EXT-STAGE-PARENT";
    public const string ExtractStageReparse = "EXT-STAGE-REPARSE";
    public const string ExtractStageCreate = "EXT-STAGE-CREATE";
    public const string ExtractStagePlatformUnsupported = "EXT-STAGE-PLATFORM-UNSUPPORTED";
    public const string ExtractStageScan = "EXT-STAGE-SCAN";
    public const string ExtractStageRetained = "EXT-STAGING-RETAINED";
    public const string ExtractCleanupFailed = "EXT-CLEANUP-FAILED";
    public const string ExtractStageContent = "EXT-STAGE-CONTENT";
    public const string ExtractStageReparseFound = "EXT-STAGE-REPARSE-FOUND";
    public const string ExtractPathEscape = "EXT-PATH-ESCAPE";
    public const string ExtractPathReparse = "EXT-PATH-REPARSE";
    public const string ExtractPathConflict = "EXT-PATH-CONFLICT";
    public const string ExtractPathCreate = "EXT-PATH-CREATE";
    public const string ExtractBaselineMissing = "EXT-BASELINE-MISSING";
    public const string ExtractBaselineMismatch = "EXT-BASELINE-MISMATCH";
    public const string ExtractBaselineExtra = "EXT-BASELINE-EXTRA";
    public const string ExtractPublishCrossVolume = "EXT-PUBLISH-CROSS-VOLUME";
    public const string ExtractPublishTargetExists = "EXT-PUBLISH-TARGET-EXISTS";
    public const string ExtractPublishParent = "EXT-PUBLISH-PARENT";
    public const string ExtractPublishMove = "EXT-PUBLISH-MOVE";
    public const string ExtractHook = "EXT-HOOK";
    public const string ExtractIo = "EXT-IO";
    public const string ExtractInternal = "EXT-INTERNAL";
}

/// <summary>Result of probing one path that is supposed to live inside a checked root.</summary>
public enum NtlmodPathProbeStatus
{
    Ok = 0,
    Missing = 1,
    NotDirectory = 2,
    ReparsePoint = 3,
    IoError = 4,
}

/// <summary>
/// Windows path rules shared by the packer and the extractor. All containment checks operate on
/// canonical full paths and require a separator boundary, so "C:\root2" never matches root "C:\root".
/// </summary>
public static class NtlmodArchivePaths
{
    public static StringComparison Comparison => StringComparison.OrdinalIgnoreCase;

    private static readonly char[] Separators =
    {
        Path.DirectorySeparatorChar,
        Path.AltDirectorySeparatorChar,
    };

    /// <summary>Canonicalize a directory path and remove a trailing separator except for a drive root.</summary>
    public static string NormalizeRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var volume = Path.GetPathRoot(full);
        if (volume is not null && full.Length > volume.Length)
            full = full.TrimEnd(Separators);
        return full;
    }

    /// <summary>True when <paramref name="candidate"/> is <paramref name="root"/> or below it.</summary>
    public static bool IsWithinRoot(string root, string candidate)
    {
        var normalizedRoot = NormalizeRoot(root);
        var normalizedCandidate = Path.GetFullPath(candidate);
        if (string.Equals(normalizedRoot, normalizedCandidate, Comparison))
            return true;
        return normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, Comparison);
    }

    /// <summary>Relative entry name ("/"-separated) for a full path below <paramref name="root"/>.</summary>
    public static string RelativeEntryName(string root, string fullPath)
    {
        var relative = Path.GetRelativePath(NormalizeRoot(root), Path.GetFullPath(fullPath));
        return relative.Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');
    }

    /// <summary>
    /// Re-validate a manifest/container relative path and normalize it to "/"-separated form.
    /// Delegates the lexical Windows rules to <see cref="NtlmodManifestPathRules.TryNormalize"/> and
    /// additionally enforces the container reader's stricter "no '..' substring, no backslash" rule so
    /// the writer cannot emit an entry its own reader rejects.
    /// </summary>
    public static bool TryNormalizeEntryPath(string? raw, out string normalized, out string? error)
    {
        normalized = "";
        if (!NtlmodManifestPathRules.TryNormalize(raw, out var candidate, out error))
            return false;
        if (candidate.IndexOf('\\') >= 0)
        {
            error = "entry path contains a backslash";
            return false;
        }
        if (candidate.Contains("..", StringComparison.Ordinal))
        {
            error = "entry path contains '..' (the container reader rejects it even inside a name)";
            return false;
        }
        if (candidate.EndsWith("/", StringComparison.Ordinal))
        {
            error = "entry path ends with a separator";
            return false;
        }
        normalized = candidate;
        return true;
    }

    /// <summary>Read file attributes without throwing; returns false only when the path does not exist.</summary>
    public static bool TryGetAttributes(string path, out FileAttributes attributes, out string? error)
    {
        attributes = default;
        error = null;
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    public static bool IsReparsePoint(FileAttributes attributes) =>
        (attributes & FileAttributes.ReparsePoint) != 0;

    public static bool IsDirectory(FileAttributes attributes) =>
        (attributes & FileAttributes.Directory) != 0;

    /// <summary>
    /// Walk every existing segment of <paramref name="relative"/> below <paramref name="root"/> and
    /// report missing segments, file-vs-directory conflicts and reparse points. The final segment is
    /// included. No path is created; this is the read-only packer probe.
    /// </summary>
    public static NtlmodPathProbeStatus ProbeExistingPath(
        string root, string relative, out string fullPath, out FileAttributes attributes, out string? detail)
    {
        fullPath = NormalizeRoot(root);
        attributes = default;
        detail = null;
        var segments = relative.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            fullPath = Path.Combine(fullPath, segments[i]);
            if (!TryGetAttributes(fullPath, out attributes, out var attributeError))
            {
                detail = attributeError ?? "path does not exist";
                return attributeError is null ? NtlmodPathProbeStatus.Missing : NtlmodPathProbeStatus.IoError;
            }
            if (IsReparsePoint(attributes))
            {
                detail = "path segment is a reparse point";
                return NtlmodPathProbeStatus.ReparsePoint;
            }
            var last = i == segments.Length - 1;
            if (!last && !IsDirectory(attributes))
            {
                detail = "path segment is a file, not a directory";
                return NtlmodPathProbeStatus.NotDirectory;
            }
        }
        return NtlmodPathProbeStatus.Ok;
    }

    /// <summary>SHA-256 of a file as lower-case hexadecimal.</summary>
    public static string Sha256Hex(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>SHA-256 of a file, returning null instead of throwing.</summary>
    public static string? TrySha256Hex(string path)
    {
        try
        {
            return Sha256Hex(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Recursively delete a staging/scratch directory without following reparse points. Links are
    /// deleted as links, so an attacker-planted junction cannot redirect the cleanup into user data.
    /// </summary>
    public static bool TryDeleteTree(string path, out string? error)
    {
        error = null;
        try
        {
            if (!TryGetAttributes(path, out var attributes, out var probeError))
            {
                // A2: only a genuinely absent path is a successful no-op. An access/permission/IO
                // failure is reported, never mistaken for "nothing to delete".
                if (probeError is not null)
                {
                    error = "the path could not be inspected: " + probeError;
                    return false;
                }
                return true;
            }
            if (IsReparsePoint(attributes))
            {
                DeleteReparsePoint(path, attributes);
                return true;
            }
            if (!IsDirectory(attributes))
            {
                DeleteFile(path);
                return true;
            }
            DeleteDirectoryContents(path);
            Directory.Delete(path, false);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    private static void DeleteDirectoryContents(string directory)
    {
        foreach (var info in new DirectoryInfo(directory).EnumerateFileSystemInfos(
                     "*", new EnumerationOptions
                     {
                         RecurseSubdirectories = false,
                         AttributesToSkip = 0,
                         IgnoreInaccessible = false,
                         ReturnSpecialDirectories = false,
                     }))
        {
            var attributes = info.Attributes;
            if (IsReparsePoint(attributes))
            {
                DeleteReparsePoint(info.FullName, attributes);
                continue;
            }
            if (IsDirectory(attributes))
            {
                DeleteDirectoryContents(info.FullName);
                Directory.Delete(info.FullName, false);
                continue;
            }
            DeleteFile(info.FullName);
        }
    }

    private static void DeleteReparsePoint(string path, FileAttributes attributes)
    {
        if (IsDirectory(attributes))
        {
            try
            {
                Directory.Delete(path, false);
            }
            catch (UnauthorizedAccessException)
            {
                // A directory reparse point may need its read-only attribute cleared first; never recurse.
                File.SetAttributes(path, FileAttributes.Directory);
                Directory.Delete(path, false);
            }
        }
        else
        {
            DeleteFile(path);
        }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (UnauthorizedAccessException)
        {
            var attributes = File.GetAttributes(path);
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
    }
}
