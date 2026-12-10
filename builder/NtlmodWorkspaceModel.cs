// Neutraled.Builder.NtlmodWorkspaceModel - shared model for P3-R5 Task143/144/145.
//
// Status: Proposed - Not Approved - Not Frozen (P3-R5).
//
//   * This file is the single source of workspace layout names, diagnostics identity and the
//     mod/resource views exchanged by the workspace, resource manager and dependency resolver.
//   * It is deliberately data-only: no IO, no parsing, no policy. Behaviour lives in
//     NtlmodWorkspace.cs (Task143), NtlmodResourceManager.cs (Task144) and
//     NtlmodDependencyResolver.cs (Task145).
//   * Never add a second mod/resource model in those files: extend this one.

using System;
using System.Collections.Generic;

namespace Neutraled.Builder;

/// <summary>Severity of a workspace-level diagnostic. Mirrors the manifest/archive scale.</summary>
public enum NtlmodWorkspaceSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
    Fatal = 3,
}

/// <summary>One structured workspace diagnostic. Codes are stable strings, never localized.</summary>
public sealed class NtlmodWorkspaceDiagnostic
{
    public string Code { get; init; } = "";
    public NtlmodWorkspaceSeverity Severity { get; init; }
    public string Message { get; init; } = "";

    /// <summary>Workspace-relative path with '/' separators, or null when the diagnostic is not path-scoped.</summary>
    public string? Path { get; init; }

    /// <summary>Manifest mod id the diagnostic belongs to, or null.</summary>
    public string? ModId { get; init; }

    /// <summary>True when the condition makes the workspace or the affected entry unusable.</summary>
    public bool Fatal { get; init; }
}

/// <summary>Stable diagnostic codes for the Task143 workspace layer.</summary>
public static class NtlmodWorkspaceCodes
{
    public const string RootMissing = "WS-ROOT-MISSING";
    public const string RootNotDirectory = "WS-ROOT-NOT-DIRECTORY";
    public const string RootReparse = "WS-ROOT-REPARSE";
    public const string MetadataMissing = "WS-METADATA-MISSING";
    public const string MetadataUnreadable = "WS-METADATA-UNREADABLE";
    public const string MetadataJson = "WS-METADATA-JSON";
    public const string MetadataVersion = "WS-METADATA-VERSION";
    public const string MetadataInvalid = "WS-METADATA-INVALID";
    public const string ModsDirectoryMissing = "WS-MODS-DIRECTORY-MISSING";
    public const string ModsDirectoryReparse = "WS-MODS-DIRECTORY-REPARSE";
    public const string ModDirectoryInvalid = "WS-MOD-DIRECTORY-INVALID";
    public const string ModDirectoryReparse = "WS-MOD-DIRECTORY-REPARSE";
    public const string ModManifestMissing = "WS-MOD-MANIFEST-MISSING";
    public const string ModManifestInvalid = "WS-MOD-MANIFEST-INVALID";
    public const string ModIdDuplicate = "WS-MOD-ID-DUPLICATE";
    public const string ModIdMismatch = "WS-MOD-ID-MISMATCH";
    public const string CaseCollision = "WS-CASE-COLLISION";
    public const string InvalidPath = "WS-INVALID-PATH";
    public const string PathEscape = "WS-PATH-ESCAPE";
    public const string ReparsePoint = "WS-REPARSE-POINT";
    public const string FileDirectoryConflict = "WS-FILE-DIRECTORY-CONFLICT";
    public const string UnknownEntry = "WS-UNKNOWN-ENTRY";
    public const string CreateAlreadyExists = "WS-CREATE-EXISTS";
    public const string CreateFailed = "WS-CREATE-FAILED";
    public const string CreateLayoutConflict = "WS-CREATE-LAYOUT-CONFLICT";
    public const string CreateRollbackFailed = "WS-CREATE-ROLLBACK-FAILED";
    public const string WriteFailed = "WS-WRITE-FAILED";
    public const string ReadFailed = "WS-READ-FAILED";
    public const string CleanupFailed = "WS-CLEANUP-FAILED";
    public const string MigrationUnavailable = "WS-MIGRATION-UNAVAILABLE";
    public const string GameReferenceUnverified = "WS-GAME-REFERENCE-UNVERIFIED";
    public const string InvalidArgument = "WS-INVALID-ARGUMENT";
}

/// <summary>Stable diagnostic codes for the Task144 resource layer.</summary>
public static class NtlmodResourceCodes
{
    public const string IndexRebuilt = "RES-INDEX-REBUILT";
    public const string IndexStale = "RES-INDEX-STALE";
    public const string IndexCorrupt = "RES-INDEX-CORRUPT";
    public const string IndexUnreadable = "RES-INDEX-UNREADABLE";
    public const string IndexWriteFailed = "RES-INDEX-WRITE-FAILED";
    public const string DeclaredMissing = "RES-DECLARED-MISSING";
    public const string DeclaredDirectory = "RES-DECLARED-DIRECTORY";
    public const string DeclaredCase = "RES-DECLARED-CASE";
    public const string Undeclared = "RES-UNDECLARED";
    public const string DuplicateDeclared = "RES-DUPLICATE-DECLARED";
    public const string CaseCollision = "RES-CASE-COLLISION";
    public const string PathEscape = "RES-PATH-ESCAPE";
    public const string InvalidPath = "RES-INVALID-PATH";
    public const string ReparsePoint = "RES-REPARSE-POINT";
    public const string FileDirectoryConflict = "RES-FILE-DIRECTORY-CONFLICT";
    public const string ReadFailed = "RES-READ-FAILED";
    public const string WriteFailed = "RES-WRITE-FAILED";
    public const string TargetExists = "RES-TARGET-EXISTS";
    public const string TargetMissing = "RES-TARGET-MISSING";
    public const string ManifestUpdateRequired = "RES-MANIFEST-UPDATE-REQUIRED";
    public const string CleanupFailed = "RES-CLEANUP-FAILED";
    public const string InvalidArgument = "RES-INVALID-ARGUMENT";
}

/// <summary>Stable diagnostic codes for the Task145 dependency layer.</summary>
public static class NtlmodDependencyCodes
{
    public const string Resolved = "DEP-RESOLVED";
    public const string MissingDependency = "DEP-MISSING";
    public const string VersionMismatch = "DEP-VERSION-MISMATCH";
    public const string InvalidConstraint = "DEP-INVALID-CONSTRAINT";
    public const string DuplicateDependency = "DEP-DUPLICATE";
    public const string SelfDependency = "DEP-SELF";
    public const string Cycle = "DEP-CYCLE";
    public const string OptionalMissing = "DEP-OPTIONAL-MISSING";
    public const string DuplicateModId = "DEP-DUPLICATE-MOD-ID";
    public const string InvalidInput = "DEP-INVALID-INPUT";
    public const string NotInstalled = "DEP-NOT-INSTALLED";
}

/// <summary>Directory names that define a workspace. Proposed layout, not a frozen format.</summary>
public static class NtlmodWorkspaceLayout
{
    public const string MetadataFileName = "workspace.json";
    public const string ModsDirectoryName = "mods";
    public const string ModManifestFileName = "ntlmod.json";
    public const string CacheDirectoryName = ".ntl";
    public const string CacheSubdirectoryName = "cache";
    public const string TempSubdirectoryName = "tmp";
    public const string DiagnosticsSubdirectoryName = "diagnostics";
    public const string ReportsDirectoryName = "reports";
    public const string ResourceIndexFileName = "resource-index.json";
    public const string TemporaryFilePrefix = ".ntl-tmp-";
    public const int MetadataSchemaVersion = 1;

    public static string CacheRelativePath => CacheDirectoryName + "/" + CacheSubdirectoryName;
    public static string ResourceIndexRelativePath => CacheRelativePath + "/" + ResourceIndexFileName;
    public static string TempRelativePath => CacheDirectoryName + "/" + TempSubdirectoryName;
    public static string DiagnosticsRelativePath => CacheDirectoryName + "/" + DiagnosticsSubdirectoryName;
}

/// <summary>Explicit game-environment reference stored in workspace metadata (never probed in P3-R5).</summary>
public sealed class NtlmodWorkspaceGameReference
{
    /// <summary>"steam" or "custom"; no other value is accepted.</summary>
    public string Kind { get; set; } = "custom";
    public string? GameRoot { get; set; }
    public string? DataWin { get; set; }
}

/// <summary>Typed workspace.json projection. Unknown fields are preserved verbatim.</summary>
public sealed class NtlmodWorkspaceMetadata
{
    public int SchemaVersion { get; set; } = NtlmodWorkspaceLayout.MetadataSchemaVersion;
    public string WorkspaceId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? CreatedBy { get; set; }
    public NtlmodWorkspaceGameReference? Game { get; set; }
    public Dictionary<string, string> UnknownFields { get; } = new(StringComparer.Ordinal);
}

/// <summary>One mod directory inside a workspace, with its parsed manifest when available.</summary>
public sealed class NtlmodWorkspaceMod
{
    /// <summary>Workspace-relative directory name, for example "mods/example" (Ordinal, '/' separators).</summary>
    public string DirectoryName { get; init; } = "";

    /// <summary>Absolute directory path of the mod (validated to stay inside the workspace root).</summary>
    public string RootPath { get; init; } = "";

    /// <summary>Absolute path of the manifest file (ntlmod.json).</summary>
    public string ManifestPath { get; init; } = "";

    /// <summary>Parsed manifest, or null when reading or validation failed.</summary>
    public NtlmodManifest? Manifest { get; init; }

    /// <summary>Full manifest read result (diagnostics included), or null when the file was missing.</summary>
    public NtlmodManifestReadResult? ManifestResult { get; init; }

    /// <summary>True when the directory shape and manifest are both usable.</summary>
    public bool Ok { get; init; }

    public string Id => Manifest?.Id ?? "";
    public string Version => Manifest?.Version ?? "";
    public NtlmodSemVer? ParsedVersion => Manifest?.ParsedVersion;

    public IReadOnlyList<NtlmodDependency> Dependencies =>
        Manifest is null ? Array.Empty<NtlmodDependency>() : Manifest.Dependencies;
}

/// <summary>Result of creating, opening or validating a workspace.</summary>
public sealed class NtlmodWorkspaceOpenResult
{
    /// <summary>0 = usable, 2 = usable with non-fatal diagnostics, 3 = unusable.</summary>
    public int ExitCode { get; init; }
    public bool Ok => ExitCode == 0;
    public string? RootPath { get; init; }
    public NtlmodWorkspaceMetadata? Metadata { get; init; }
    public IReadOnlyList<NtlmodWorkspaceMod> Mods { get; init; } = Array.Empty<NtlmodWorkspaceMod>();
    public IReadOnlyList<NtlmodWorkspaceDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceDiagnostic>();
    public IReadOnlyList<string> UnknownTopLevelEntries { get; init; } = Array.Empty<string>();
    public bool MetadataPresent { get; init; }
    public bool StructureValid { get; init; }
    public int ErrorCount => Count(NtlmodWorkspaceSeverity.Error);
    public int WarningCount => Count(NtlmodWorkspaceSeverity.Warning);
    private int Count(NtlmodWorkspaceSeverity severity)
    {
        var n = 0;
        foreach (var d in Diagnostics) if (d.Severity == severity) n++;
        return n;
    }
}

/// <summary>Restricted access modes exposed to the resource index builder.</summary>
public enum NtlmodResourceKind
{
    File = 0,
    Directory = 1,
    Missing = 2,
    ReparsePoint = 3,
    Conflict = 4,
}

/// <summary>One workspace-relative resource record produced by the Task144 index.</summary>
public sealed class NtlmodWorkspaceResourceRecord
{
    /// <summary>Workspace-relative path with '/' separators (Ordinal).</summary>
    public string Path { get; init; } = "";
    public NtlmodResourceKind Kind { get; init; }
    public long Length { get; init; }
    public bool DeclaredByManifest { get; init; }
    public bool CaseOnlyMatch { get; init; }
    public bool CacheStale { get; init; }
    public string? Sha256 { get; init; }
}

/// <summary>Shared path helpers used by all three P3-R5 services.</summary>
public static class NtlmodWorkspacePaths
{
    /// <summary>Full path with a trailing separator removed, or null when the input is not a usable absolute path.</summary>
    public static string? NormalizeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            if (full.Length > 3) full = full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return full;
        }
        catch { return null; }
    }

    /// <summary>True when candidate equals root or sits below it (case-insensitive, Ordinal).</summary>
    public static bool IsWithinRoot(string root, string candidate)
        => NtlmodArchivePaths.IsWithinRoot(root, candidate);

    /// <summary>Normalize a workspace-relative path; rejects absolute, '.'/'..', trailing separators and empty segments.</summary>
    public static bool TryNormalizeRelative(string? raw, out string normalized, out string? error)
        => NtlmodArchivePaths.TryNormalizeEntryPath(raw, out normalized, out error);
}

/// <summary>Returned by workspace creation; wraps the open result of the new workspace.</summary>
public sealed class NtlmodWorkspaceCreateResult
{
    public NtlmodWorkspaceOpenResult Open { get; init; } = new();
    public bool Created { get; init; }
    public bool AlreadyExisted { get; init; }
}
