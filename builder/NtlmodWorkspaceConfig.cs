// Neutraled.Builder.NtlmodWorkspaceConfig - Task146 workspace configuration and environment
// validation (P3-R6 Workstream B).
//
// Status: Proposed - Not Approved - Not Frozen (P3-R6).
//
// Configuration file: <workspace root>/.ntl/config.json
//   * This is PERSISTENT workspace data, not a rebuildable cache. Rebuildable data lives under
//     .ntl/cache (Task144); config.json is never recreated from the game and survives cache wipes.
//   * .ntl is the only directory this service may create. It is created only when absent, and a save
//     that created it and then failed removes it again when the cleanup leaves it empty. The root
//     itself is never created implicitly.
//
// Read policy (fail-closed, no repair):
//   * strict UTF-8; a UTF-8 (or UTF-16) byte order mark is REJECTED with CFG-BOM instead of being
//     stripped. Writers always emit UTF-8 without BOM, so a BOM means the file was not written by
//     this service; silently normalizing it would hide that. (workspace.json chooses the opposite
//     policy through ProjectFileReader; the two files are deliberately different contracts.)
//   * strict RFC 8259 JSON through JsonText; duplicate object keys are rejected with
//     CFG-DUPLICATE-KEY instead of relying on last-one-wins;
//   * schemaVersion must be exactly the integer 1; anything else is CFG-VERSION-UNSUPPORTED;
//   * unknown top-level fields and unknown "environment" fields are preserved as compact JSON text
//     in UnknownFields and written back sorted by ordinal key. They are never silently dropped.
//   * a corrupt file is never rewritten, repaired or "healed" by Load/Save.
//
// Write policy (never a blind overwrite):
//   * the root must already exist and be a real directory;
//   * a same-directory temporary file .ntl-tmp-<guid>.json is created with FileMode.CreateNew, the
//     full text is written as UTF-8 without BOM, Flush(flushToDisk:true) is called and the length is
//     checked, and only then the target existence policy is applied:
//       - overwrite:false and the target exists -> CFG-TARGET-EXISTS, existing bytes untouched;
//       - overwrite:true  -> File.Move(temp, target, overwrite:true): an EXPLICIT replacement, the
//         old file is replaced in one move rather than modified in place;
//   * every failure path removes the temporary file; a cleanup failure is reported as
//     CFG-CLEANUP-FAILED and never swallowed.
//
// Environment policy (read-only, explicitly NOT game probing):
//   * ValidateEnvironment checks the stored strings lexically and the stored paths with
//     File.GetAttributes only. It does NOT scan a Steam library, does NOT search the disk, does NOT
//     open Data.win and does NOT write to the game directory. kind "steam" is a label, nothing more;
//     no Steam installation is located or validated.
//
// Test seams (internal, same assembly only): OnBeforePublish / OnBeforeCleanup let the PowerShell
// test host inject failures around the atomic publish and the temporary-file cleanup. They are null
// in production and must stay null outside tests.
//
// BCL-only besides JsonText (JSON), ProjectFileReader (strict UTF-8 decode) and the shared archive
// path helpers/model, so tools/workspace-config-test.ps1 can compile this file standalone.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Severity of a workspace-configuration diagnostic. Mirrors the workspace/manifest scale.</summary>
public enum NtlmodWorkspaceConfigSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
    Fatal = 3,
}

/// <summary>One structured configuration diagnostic. Codes are stable strings, never localized.</summary>
public sealed class NtlmodWorkspaceConfigDiagnostic
{
    public string Code { get; init; } = "";
    public NtlmodWorkspaceConfigSeverity Severity { get; init; }
    public string Message { get; init; } = "";

    /// <summary>Workspace-relative path ("/" separators), a field name, or null when not path-scoped.</summary>
    public string? Path { get; init; }

    /// <summary>True when the condition makes the configuration unusable.</summary>
    public bool Fatal { get; init; }
}

/// <summary>Stable diagnostic codes for the Task146 workspace-configuration layer.</summary>
public static class NtlmodWorkspaceConfigCodes
{
    public const string RootMissing = "CFG-ROOT-MISSING";
    public const string RootNotDirectory = "CFG-ROOT-NOT-DIRECTORY";
    public const string RootReparse = "CFG-ROOT-REPARSE";
    public const string ReadFailed = "CFG-READ-FAILED";
    public const string Reparse = "CFG-REPARSE";
    public const string NotFile = "CFG-NOT-FILE";
    public const string Bom = "CFG-BOM";
    public const string Parse = "CFG-PARSE";
    public const string DuplicateKey = "CFG-DUPLICATE-KEY";
    public const string FieldType = "CFG-FIELD-TYPE";
    public const string FieldInvalid = "CFG-FIELD-INVALID";
    public const string VersionUnsupported = "CFG-VERSION-UNSUPPORTED";
    public const string UnknownFieldKept = "CFG-UNKNOWN-FIELD-KEPT";
    public const string WriteFailed = "CFG-WRITE-FAILED";
    public const string TargetExists = "CFG-TARGET-EXISTS";
    public const string CleanupFailed = "CFG-CLEANUP-FAILED";
    public const string EnvUnconfigured = "CFG-ENV-UNCONFIGURED";
    public const string EnvInvalidPath = "CFG-ENV-INVALID-PATH";
    public const string EnvInaccessible = "CFG-ENV-INACCESSIBLE";
    public const string EnvVerified = "CFG-ENV-VERIFIED";
}

/// <summary>File names of the configuration contract (fixed; not configurable).</summary>
public static class NtlmodWorkspaceConfigLayout
{
    /// <summary>The workspace metadata directory; the config file lives here, the cache lives below it.</summary>
    public const string DirectoryName = NtlmodWorkspaceLayout.CacheDirectoryName;   // ".ntl"

    public const string FileName = "config.json";

    /// <summary>Workspace-relative configuration path ("/" separators).</summary>
    public const string RelativePath = DirectoryName + "/" + FileName;

    /// <summary>The only schemaVersion this build reads or writes.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Absolute config path for an already-normalized root; normalize with NtlmodWorkspacePaths.NormalizeRoot first.</summary>
    public static string TargetPath(string normalizedRoot) => Path.Combine(normalizedRoot, DirectoryName, FileName);
}

/// <summary>
/// Persistent workspace configuration. Data-only: no IO, no validation policy. Unknown fields keep
/// their raw compact JSON text so a read/write round-trip never drops a field this build does not know.
/// </summary>
public sealed class NtlmodWorkspaceConfig
{
    public int SchemaVersion { get; set; } = NtlmodWorkspaceConfigLayout.SchemaVersion;

    /// <summary>Optional workspace id; null when the file does not carry one.</summary>
    public string? WorkspaceId { get; set; }

    /// <summary>Optional display name; null when the file does not carry one.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Optional explicit game environment; null when unconfigured.</summary>
    public NtlmodWorkspaceEnvironment? Environment { get; set; }

    /// <summary>Unknown top-level fields: key -> raw compact JSON text (Ordinal key order). Never dropped.</summary>
    public Dictionary<string, string> UnknownFields { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Explicit environment reference stored in config.json. Kind is normally "steam" or "custom"; the
/// value is preserved as written and validated by <see cref="NtlmodWorkspaceConfigService.ValidateEnvironment"/>,
/// never interpreted here. Unknown nested fields are preserved verbatim as well.
/// </summary>
public sealed class NtlmodWorkspaceEnvironment
{
    /// <summary>"steam" or "custom"; empty means "not set" (an environment with no kind is invalid once configured).</summary>
    public string Kind { get; set; } = "";

    public string? GameRoot { get; set; }

    public string? DataWin { get; set; }

    /// <summary>Unknown fields inside "environment": key -> raw compact JSON text (Ordinal key order).</summary>
    public Dictionary<string, string> UnknownFields { get; } = new(StringComparer.Ordinal);

    /// <summary>True when the object carries no kind, no path and no unknown field (the unconfigured state).</summary>
    public bool IsEmpty => Kind.Length == 0 && string.IsNullOrWhiteSpace(GameRoot)
        && string.IsNullOrWhiteSpace(DataWin) && UnknownFields.Count == 0;
}

/// <summary>Result of reading config.json. <see cref="Ok"/> is exit-code based: false only when unusable (exit 3).</summary>
public sealed class NtlmodConfigLoadResult
{
    /// <summary>0 = usable (possibly missing), 2 = usable with warnings, 3 = corrupt/unusable.</summary>
    public int ExitCode { get; init; }

    public bool Ok => ExitCode < 3;

    /// <summary>True when a config.json entry exists (a regular file, or an unusable file/reparse/directory).</summary>
    public bool Exists { get; init; }

    /// <summary>Typed projection; null when missing or when the document was rejected.</summary>
    public NtlmodWorkspaceConfig? Config { get; init; }

    public IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceConfigDiagnostic>();

    public int ErrorCount => Count(NtlmodWorkspaceConfigSeverity.Error) + Count(NtlmodWorkspaceConfigSeverity.Fatal);
    public int WarningCount => Count(NtlmodWorkspaceConfigSeverity.Warning);

    private int Count(NtlmodWorkspaceConfigSeverity severity)
        => Diagnostics.Count(d => d.Severity == severity);
}

/// <summary>Result of writing config.json.</summary>
public sealed class NtlmodConfigWriteResult
{
    public bool Ok { get; init; }

    /// <summary>True when config.json did not exist before this save and was created by it.</summary>
    public bool Created { get; init; }

    /// <summary>Absolute target path when the root was usable, otherwise null.</summary>
    public string? TargetPath { get; init; }

    public IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceConfigDiagnostic>();

    public int ErrorCount => Diagnostics.Count(d => d.Severity is NtlmodWorkspaceConfigSeverity.Error or NtlmodWorkspaceConfigSeverity.Fatal || d.Fatal);
    public int WarningCount => Diagnostics.Count(d => d.Severity == NtlmodWorkspaceConfigSeverity.Warning);
}

/// <summary>Read-only classification of a configured environment.</summary>
public enum NtlmodEnvironmentStatus
{
    /// <summary>No Environment object, or one with no kind and no paths.</summary>
    Unconfigured = 0,

    /// <summary>The stored environment is configured but lexically invalid (kind, relative/UNC/.. path).</summary>
    InvalidPath = 1,

    /// <summary>Lexically plausible but unusable on this machine (missing, not the right kind of entry, reparse, access error).</summary>
    Inaccessible = 2,

    /// <summary>Explicitly configured and every stored path exists with the required shape.</summary>
    Verified = 3,
}

/// <summary>
/// Read-only environment validation result. This is a path check, NOT game probing: no Steam library
/// is scanned, no disk search is performed, no Data.win is opened and the game directory is not modified.
/// </summary>
public sealed class NtlmodEnvironmentValidation
{
    public NtlmodEnvironmentStatus Status { get; init; }

    /// <summary>False only for <see cref="NtlmodEnvironmentStatus.Unconfigured"/>.</summary>
    public bool IsConfigured => Status != NtlmodEnvironmentStatus.Unconfigured;

    /// <summary>True only for <see cref="NtlmodEnvironmentStatus.Verified"/>.</summary>
    public bool Ok => Status == NtlmodEnvironmentStatus.Verified;

    /// <summary>English description of the first problem, or null when unconfigured/verified.</summary>
    public string? Problem { get; init; }

    /// <summary>Canonical game root when verified; otherwise null.</summary>
    public string? NormalizedRoot { get; init; }

    public IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodWorkspaceConfigDiagnostic>();
}

/// <summary>
/// Task146 workspace-configuration service: strict read, explicit atomic save and read-only
/// environment validation for <c>&lt;root&gt;/.ntl/config.json</c>.
/// </summary>
public static class NtlmodWorkspaceConfigService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> KnownTopLevelFields = new(StringComparer.Ordinal)
    {
        "schemaVersion", "workspaceId", "displayName", "environment",
    };

    private static readonly HashSet<string> KnownEnvironmentFields = new(StringComparer.Ordinal)
    {
        "kind", "gameRoot", "dataWin",
    };

    /// <summary>Test seam: invoked with the temporary file path immediately before the target check/publish.
    /// The exception is reported as CFG-WRITE-FAILED. Null in production; tests only.</summary>
#pragma warning disable CS0649 // assigned only by the test host in the same assembly
    internal static Action<string>? OnBeforePublish;
#pragma warning restore CS0649

    /// <summary>Test seam: invoked with the temporary file path immediately before cleanup deletes it.
    /// The exception is reported as CFG-CLEANUP-FAILED (the delete is still attempted). Null in production; tests only.</summary>
#pragma warning disable CS0649 // assigned only by the test host in the same assembly
    internal static Action<string>? OnBeforeCleanup;
#pragma warning restore CS0649

    // ------------------------------------------------------------------ load

    /// <summary>
    /// Read <c>&lt;root&gt;/.ntl/config.json</c> without writing anything. A missing file is a successful
    /// "not configured" result (<c>Exists=false</c>, no diagnostics). A corrupt file returns exit 3 and
    /// structured CFG-* diagnostics and is never modified. A UTF-8/UTF-16 BOM is rejected as CFG-BOM.
    /// </summary>
    public static NtlmodConfigLoadResult Load(string? root)
    {
        var diagnostics = new List<NtlmodWorkspaceConfigDiagnostic>();
        var normalizedRoot = NtlmodWorkspacePaths.NormalizeRoot(root);
        if (normalizedRoot is null)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.RootMissing, NtlmodWorkspaceConfigSeverity.Fatal,
                "workspace root must be a non-empty path", fatal: true);
            return LoadResult(3, false, null, diagnostics);
        }

        using var lease = WorkspaceCoordination.TryEnter(normalizedRoot);
        if (lease == null || !WorkspaceCoordination.SafeAncestors(normalizedRoot))
        {
            Add(diagnostics, lease == null ? "CFG-BUSY" : NtlmodWorkspaceConfigCodes.Reparse,
                NtlmodWorkspaceConfigSeverity.Fatal, "workspace busy or unsafe parent", fatal: true);
            return LoadResult(3, false, null, diagnostics);
        }
        if (!CheckRoot(normalizedRoot, diagnostics))
            return LoadResult(3, false, null, diagnostics);

        var ntlDirectory = Path.Combine(normalizedRoot, NtlmodWorkspaceConfigLayout.DirectoryName);
        if (!NtlmodArchivePaths.TryGetAttributes(ntlDirectory, out var ntlAttributes, out var ntlError))
        {
            if (ntlError is not null)
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.ReadFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                    "the " + NtlmodWorkspaceConfigLayout.DirectoryName + " directory cannot be inspected: " + ntlError,
                    path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
                return LoadResult(3, false, null, diagnostics);
            }
            // No .ntl directory: the workspace has no persistent configuration yet.
            return LoadResult(0, false, null, diagnostics);
        }
        if (NtlmodArchivePaths.IsReparsePoint(ntlAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.Reparse, NtlmodWorkspaceConfigSeverity.Fatal,
                "the " + NtlmodWorkspaceConfigLayout.DirectoryName + " directory is a reparse point (junction/symlink); "
                + "it is reported and never followed", path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
            return LoadResult(3, false, null, diagnostics);
        }
        if (!NtlmodArchivePaths.IsDirectory(ntlAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.NotFile, NtlmodWorkspaceConfigSeverity.Fatal,
                NtlmodWorkspaceConfigLayout.DirectoryName + " exists but is not a directory",
                path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
            return LoadResult(3, false, null, diagnostics);
        }

        var configPath = Path.Combine(ntlDirectory, NtlmodWorkspaceConfigLayout.FileName);
        if (!NtlmodArchivePaths.TryGetAttributes(configPath, out var configAttributes, out var configError))
        {
            if (configError is not null)
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.ReadFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                    "config.json cannot be inspected: " + configError,
                    path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
                return LoadResult(3, false, null, diagnostics);
            }
            return LoadResult(0, false, null, diagnostics);
        }
        if (NtlmodArchivePaths.IsReparsePoint(configAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.Reparse, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json is a reparse point (junction/symlink); it is reported and never followed",
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }
        if (NtlmodArchivePaths.IsDirectory(configAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.NotFile, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json exists but is a directory, not a file",
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(configPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.ReadFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json cannot be read: " + Describe(ex),
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }

        var bom = DetectByteOrderMark(bytes);
        if (bom is not null)
        {
            // Explicit policy: reject, do not strip. See the file header.
            Add(diagnostics, NtlmodWorkspaceConfigCodes.Bom, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json starts with a " + bom + " byte order mark; configuration files must be UTF-8 without BOM "
                + "and the reader never strips it", path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }

        var decoded = ProjectFileReader.Decode(bytes);
        if (!decoded.Ok)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.Parse, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json is not valid UTF-8 text: [" + decoded.ErrorCode + "] " + decoded.ErrorMessage,
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }

        var text = decoded.Text ?? string.Empty;
        var json = JsonText.Read(text);
        if (!json.Ok || json.Root is null)
        {
            var detail = json.ErrorCode == JsonTextErrors.Syntax
                ? "line " + json.ErrorLine.ToString(CultureInfo.InvariantCulture) + ", column "
                  + json.ErrorColumn.ToString(CultureInfo.InvariantCulture) + ": " + (json.ErrorMessage ?? "syntax error")
                : (json.ErrorMessage ?? "text is not usable");
            Add(diagnostics, NtlmodWorkspaceConfigCodes.Parse, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json is not valid JSON: " + detail,
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }
        if (json.DuplicateKeyPaths.Count > 0)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.DuplicateKey, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json contains duplicate object keys (ambiguous document): "
                + string.Join(", ", json.DuplicateKeyPaths.Take(5)),
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }
        if (json.Root is not JsonObject rootObject)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Fatal,
                "config.json root must be a JSON object, got " + json.RootKind,
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            return LoadResult(3, true, null, diagnostics);
        }

        var config = new NtlmodWorkspaceConfig();
        if (!ProjectConfig(rootObject, diagnostics, config))
            return LoadResult(3, true, null, diagnostics);

        return LoadResult(ExitCodeFor(diagnostics), true, config, diagnostics);
    }

    // ------------------------------------------------------------------ save

    /// <summary>
    /// Write <c>&lt;root&gt;/.ntl/config.json</c> atomically. The root must already exist and be a plain
    /// directory; this method never creates a workspace root and never creates anything outside .ntl.
    /// With <paramref name="overwrite"/> false (the default) an existing file is reported as
    /// CFG-TARGET-EXISTS and left byte-identical. With true the file is explicitly replaced through
    /// File.Move(temp, target, overwrite:true). A failed save removes its temporary file and reports
    /// CFG-CLEANUP-FAILED if that cleanup fails. Existing corrupt content is never "repaired".
    /// </summary>
    public static NtlmodConfigWriteResult Save(string? root, NtlmodWorkspaceConfig? config, bool overwrite = false)
    {
        var diagnostics = new List<NtlmodWorkspaceConfigDiagnostic>();
        var normalizedRoot = NtlmodWorkspacePaths.NormalizeRoot(root);
        if (normalizedRoot is null)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.RootMissing, NtlmodWorkspaceConfigSeverity.Fatal,
                "workspace root must be a non-empty path", fatal: true);
            return WriteResult(false, false, null, diagnostics);
        }
        using var lease = WorkspaceCoordination.TryEnterWrite(normalizedRoot);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(normalizedRoot))
        {
            Add(diagnostics, lease == null ? "CFG-BUSY" : NtlmodWorkspaceConfigCodes.Reparse,
                NtlmodWorkspaceConfigSeverity.Fatal, "workspace busy or unsafe parent", fatal: true);
            return WriteResult(false, false, null, diagnostics);
        }
        if (!CheckRoot(normalizedRoot, diagnostics))
            return WriteResult(false, false, null, diagnostics);
        if (config is null)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldInvalid, NtlmodWorkspaceConfigSeverity.Fatal,
                "a configuration model is required", fatal: true);
            return WriteResult(false, false, null, diagnostics);
        }
        if (!ValidateForSave(config, diagnostics))
            return WriteResult(false, false, NtlmodWorkspaceConfigLayout.TargetPath(normalizedRoot), diagnostics);

        var ntlDirectory = Path.Combine(normalizedRoot, NtlmodWorkspaceConfigLayout.DirectoryName);
        var targetPath = NtlmodWorkspaceConfigLayout.TargetPath(normalizedRoot);
        var createdNtl = false;
        if (!NtlmodArchivePaths.TryGetAttributes(ntlDirectory, out var ntlAttributes, out var ntlError))
        {
            if (ntlError is not null)
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.ReadFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                    "the " + NtlmodWorkspaceConfigLayout.DirectoryName + " directory cannot be inspected: " + ntlError,
                    path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
                return WriteResult(false, false, targetPath, diagnostics);
            }
            try
            {
                if (!NtlmodWorkspace.TryCreateDirectoryExclusive(ntlDirectory, out var createError))
                    throw new IOException(createError ?? "configuration directory already exists");
                createdNtl = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.WriteFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                    "the " + NtlmodWorkspaceConfigLayout.DirectoryName + " directory could not be created: " + Describe(ex),
                    path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
                return WriteResult(false, false, targetPath, diagnostics);
            }
        }
        else if (NtlmodArchivePaths.IsReparsePoint(ntlAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.Reparse, NtlmodWorkspaceConfigSeverity.Fatal,
                "the " + NtlmodWorkspaceConfigLayout.DirectoryName + " directory is a reparse point (junction/symlink); "
                + "save refuses to write through it", path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
            return WriteResult(false, false, targetPath, diagnostics);
        }
        else if (!NtlmodArchivePaths.IsDirectory(ntlAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.NotFile, NtlmodWorkspaceConfigSeverity.Fatal,
                NtlmodWorkspaceConfigLayout.DirectoryName + " exists but is not a directory; save refuses to write through it",
                path: NtlmodWorkspaceConfigLayout.DirectoryName, fatal: true);
            return WriteResult(false, false, targetPath, diagnostics);
        }

        var text = Serialize(config);
        var bytes = Utf8NoBom.GetBytes(text);
        var temporaryPath = Path.Combine(ntlDirectory,
            NtlmodWorkspaceLayout.TemporaryFilePrefix + Guid.NewGuid().ToString("N") + ".json");

        using var publication = new WorkspaceCandidate();
        // 1. Same-directory temporary file, FileMode.CreateNew, full content, flushed to disk.
        try
        {
            publication.Write(temporaryPath, bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.WriteFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                "the temporary config file could not be written: " + Describe(ex),
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }

        // 2. Length check: the file on disk must be exactly the bytes that were written.
        long writtenLength;
        try
        {
            writtenLength = new FileInfo(temporaryPath).Length;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.WriteFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                "the temporary config file length could not be checked: " + Describe(ex),
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }
        if (writtenLength != bytes.LongLength)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.WriteFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                "the temporary config file length check failed: expected " + bytes.LongLength.ToString(CultureInfo.InvariantCulture)
                + " bytes, found " + writtenLength.ToString(CultureInfo.InvariantCulture),
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }

        // 3. Test seam: failures injected here must produce CFG-WRITE-FAILED and no leftover file.
        try
        {
            OnBeforePublish?.Invoke(temporaryPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.WriteFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                "publishing was aborted before the target check: " + Describe(ex),
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }

        // 4. Target existence policy: never overwrite unless the caller explicitly asked for it.
        var targetExists = NtlmodArchivePaths.TryGetAttributes(targetPath, out _, out var targetError);
        if (targetError is not null)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.ReadFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                "the config.json target cannot be inspected: " + targetError,
                path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }
        if (targetExists && !overwrite)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.TargetExists, NtlmodWorkspaceConfigSeverity.Error,
                "config.json already exists; save refuses to overwrite it unless overwrite:true is passed explicitly",
                path: NtlmodWorkspaceConfigLayout.RelativePath);
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }

        // 5. Publish. overwrite:true is an explicit replacement in one move, never an in-place edit.
        try
        {
            publication.Publish(targetPath, overwrite);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!overwrite && NtlmodArchivePaths.TryGetAttributes(targetPath, out _, out _))
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.TargetExists, NtlmodWorkspaceConfigSeverity.Error,
                    "config.json appeared while publishing; refusing to overwrite it",
                    path: NtlmodWorkspaceConfigLayout.RelativePath);
            }
            else
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.WriteFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                    "config.json could not be published: " + Describe(ex),
                    path: NtlmodWorkspaceConfigLayout.RelativePath, fatal: true);
            }
            CleanupTemporary(temporaryPath, ntlDirectory, createdNtl, diagnostics, publication);
            return WriteResult(false, false, targetPath, diagnostics);
        }

        return WriteResult(true, !targetExists, targetPath, diagnostics);
    }

    // ------------------------------------------------------------------ environment

    /// <summary>
    /// Validate the configured environment without writing anything. This is a READ-ONLY path check:
    /// it does not scan a Steam library, does not search the disk, does not open Data.win and does not
    /// modify the game directory. kind "steam" is a label and is validated exactly like "custom";
    /// no Steam installation discovery happens.
    ///   * Unconfigured  : no Environment, or an environment with no kind and no paths;
    ///   * InvalidPath   : kind not "steam"/"custom", or a path that is empty, relative, UNC, contains
    ///                     a ".." segment, ends with a dot/space/tab or has control characters;
    ///   * Inaccessible  : a lexically valid path that is missing, is not a directory (gameRoot) /
    ///                     not a regular file (dataWin), is a reparse point, or cannot be inspected;
    ///   * Verified      : every explicitly configured path exists with the required shape.
    /// A corrupt config.json yields Inaccessible with the load diagnostics preserved (nothing is written).
    /// </summary>
    public static NtlmodEnvironmentValidation ValidateEnvironment(string? root)
    {
        var diagnostics = new List<NtlmodWorkspaceConfigDiagnostic>();
        var load = Load(root);
        if (!load.Ok)
        {
            // A damaged document cannot describe an environment; the load diagnostics are the record.
            diagnostics.AddRange(load.Diagnostics);
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInaccessible, NtlmodWorkspaceConfigSeverity.Error,
                "the workspace environment cannot be verified because config.json is not usable",
                path: NtlmodWorkspaceConfigLayout.RelativePath);
            return EnvironmentResult(NtlmodEnvironmentStatus.Inaccessible, "configuration is not usable", null, diagnostics);
        }

        diagnostics.AddRange(load.Diagnostics);
        // A missing config.json (Exists=false, Config=null) is the ordinary "not configured" state.
        var environment = load.Config?.Environment;
        if (environment is null || environment.IsEmpty)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvUnconfigured, NtlmodWorkspaceConfigSeverity.Info,
                "no workspace environment is configured (environment is absent or empty)");
            return EnvironmentResult(NtlmodEnvironmentStatus.Unconfigured, null, null, diagnostics);
        }

        var kind = environment.Kind ?? "";
        if (kind.Length == 0)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInvalidPath, NtlmodWorkspaceConfigSeverity.Error,
                "environment.kind is required when an environment is configured; expected \"steam\" or \"custom\"",
                path: "environment.kind");
            return EnvironmentResult(NtlmodEnvironmentStatus.InvalidPath,
                "environment.kind is required when an environment is configured", null, diagnostics);
        }
        if (!string.Equals(kind, "steam", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(kind, "custom", StringComparison.OrdinalIgnoreCase))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInvalidPath, NtlmodWorkspaceConfigSeverity.Error,
                "environment.kind must be \"steam\" or \"custom\", got \"" + kind + "\"",
                path: "environment.kind");
            return EnvironmentResult(NtlmodEnvironmentStatus.InvalidPath,
                "environment.kind must be \"steam\" or \"custom\"", null, diagnostics);
        }

        if (!TryValidateStoredPath(environment.GameRoot, "environment.gameRoot", diagnostics, out var gameRootFull, out var gameRootProblem))
            return EnvironmentResult(NtlmodEnvironmentStatus.InvalidPath, gameRootProblem, null, diagnostics);
        if (!TryProbeStoredPath(gameRootFull!, "environment.gameRoot", wantDirectory: true, diagnostics, out var gameRootProbeProblem))
            return EnvironmentResult(NtlmodEnvironmentStatus.Inaccessible, gameRootProbeProblem, null, diagnostics);

        if (environment.DataWin is not null)
        {
            if (!TryValidateStoredPath(environment.DataWin, "environment.dataWin", diagnostics, out var dataWinFull, out var dataWinProblem))
                return EnvironmentResult(NtlmodEnvironmentStatus.InvalidPath, dataWinProblem, null, diagnostics);
            if (!TryProbeStoredPath(dataWinFull!, "environment.dataWin", wantDirectory: false, diagnostics, out var dataWinProbeProblem))
                return EnvironmentResult(NtlmodEnvironmentStatus.Inaccessible, dataWinProbeProblem, null, diagnostics);
        }

        var normalizedRoot = NtlmodArchivePaths.NormalizeRoot(gameRootFull!);
        Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvVerified, NtlmodWorkspaceConfigSeverity.Info,
            "the configured environment paths exist and have the required shape (no Steam discovery, no disk search)",
            path: "environment.gameRoot");
        return EnvironmentResult(NtlmodEnvironmentStatus.Verified, null, normalizedRoot, diagnostics);
    }

    // ------------------------------------------------------------------ projection

    private static bool ProjectConfig(JsonObject root, List<NtlmodWorkspaceConfigDiagnostic> diagnostics,
        NtlmodWorkspaceConfig config)
    {
        if (!root.TryGetPropertyValue("schemaVersion", out var versionNode) || versionNode is null)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Fatal,
                "schemaVersion is required and must be the integer " + NtlmodWorkspaceConfigLayout.SchemaVersion.ToString(CultureInfo.InvariantCulture),
                path: "schemaVersion", fatal: true);
            return false;
        }
        if (versionNode is not JsonValue versionValue || versionValue.GetValueKind() != JsonValueKind.Number
            || !int.TryParse(versionValue.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Fatal,
                "schemaVersion must be an integer, got " + versionNode.ToJsonString(),
                path: "schemaVersion", fatal: true);
            return false;
        }
        if (version != NtlmodWorkspaceConfigLayout.SchemaVersion)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.VersionUnsupported, NtlmodWorkspaceConfigSeverity.Fatal,
                "unsupported schemaVersion " + version.ToString(CultureInfo.InvariantCulture)
                + "; this build accepts only " + NtlmodWorkspaceConfigLayout.SchemaVersion.ToString(CultureInfo.InvariantCulture),
                path: "schemaVersion", fatal: true);
            return false;
        }
        config.SchemaVersion = version;

        var ok = true;
        config.WorkspaceId = ReadOptionalText(root, "workspaceId", diagnostics, ref ok);
        config.DisplayName = ReadOptionalText(root, "displayName", diagnostics, ref ok);
        config.Environment = ReadEnvironment(root, diagnostics, ref ok);

        foreach (var pair in root)
        {
            if (KnownTopLevelFields.Contains(pair.Key)) continue;
            // Raw compact JSON text keeps a field this build does not interpret across a round-trip.
            config.UnknownFields[pair.Key] = pair.Value?.ToJsonString() ?? "null";
            Add(diagnostics, NtlmodWorkspaceConfigCodes.UnknownFieldKept, NtlmodWorkspaceConfigSeverity.Info,
                "unknown field '" + pair.Key + "' is preserved verbatim and never interpreted", path: pair.Key);
        }
        return ok;
    }

    private static string? ReadOptionalText(JsonObject node, string name,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics, ref bool ok)
    {
        if (!node.TryGetPropertyValue(name, out var valueNode) || valueNode is null) return null;
        if (valueNode is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Error,
                name + " must be a string when present", path: name);
            ok = false;
            return null;
        }
        var text = value.GetValue<string>();
        if (text.Length == 0 || text.Length > 128 || HasControlCharacter(text))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldInvalid, NtlmodWorkspaceConfigSeverity.Error,
                name + " must be 1 to 128 characters without control characters", path: name);
            ok = false;
            return null;
        }
        return text;
    }

    private static NtlmodWorkspaceEnvironment? ReadEnvironment(JsonObject root,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics, ref bool ok)
    {
        if (!root.TryGetPropertyValue("environment", out var environmentNode) || environmentNode is null) return null;
        if (environmentNode is not JsonObject environmentObject)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Error,
                "environment must be a JSON object when present", path: "environment");
            ok = false;
            return null;
        }

        var environment = new NtlmodWorkspaceEnvironment();
        if (environmentObject.TryGetPropertyValue("kind", out var kindNode) && kindNode is not null)
        {
            if (kindNode is not JsonValue kindValue || kindValue.GetValueKind() != JsonValueKind.String)
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Error,
                    "environment.kind must be a string", path: "environment.kind");
                ok = false;
            }
            else
            {
                // The value is preserved as written; semantic validation belongs to ValidateEnvironment.
                environment.Kind = kindValue.GetValue<string>();
            }
        }
        environment.GameRoot = ReadOptionalEnvironmentText(environmentObject, "gameRoot", diagnostics, ref ok);
        environment.DataWin = ReadOptionalEnvironmentText(environmentObject, "dataWin", diagnostics, ref ok);
        foreach (var pair in environmentObject)
        {
            if (KnownEnvironmentFields.Contains(pair.Key)) continue;
            environment.UnknownFields[pair.Key] = pair.Value?.ToJsonString() ?? "null";
            Add(diagnostics, NtlmodWorkspaceConfigCodes.UnknownFieldKept, NtlmodWorkspaceConfigSeverity.Info,
                "unknown environment field '" + pair.Key + "' is preserved verbatim", path: "environment." + pair.Key);
        }
        return environment;
    }

    private static string? ReadOptionalEnvironmentText(JsonObject node, string name,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics, ref bool ok)
    {
        if (!node.TryGetPropertyValue(name, out var valueNode) || valueNode is null) return null;
        if (valueNode is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldType, NtlmodWorkspaceConfigSeverity.Error,
                "environment." + name + " must be a string", path: "environment." + name);
            ok = false;
            return null;
        }
        return value.GetValue<string>();
    }

    // ------------------------------------------------------------------ save validation / serialization

    private static bool ValidateForSave(NtlmodWorkspaceConfig config,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics)
    {
        var ok = true;
        if (config.SchemaVersion != NtlmodWorkspaceConfigLayout.SchemaVersion)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.VersionUnsupported, NtlmodWorkspaceConfigSeverity.Fatal,
                "schemaVersion must be " + NtlmodWorkspaceConfigLayout.SchemaVersion.ToString(CultureInfo.InvariantCulture)
                + ", got " + config.SchemaVersion.ToString(CultureInfo.InvariantCulture)
                + "; save refuses to write an unsupported version", path: "schemaVersion", fatal: true);
            ok = false;
        }
        if (config.WorkspaceId is not null && !IsValidOptionalText(config.WorkspaceId))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldInvalid, NtlmodWorkspaceConfigSeverity.Error,
                "workspaceId must be 1 to 128 characters without control characters or null", path: "workspaceId");
            ok = false;
        }
        if (config.DisplayName is not null && !IsValidOptionalText(config.DisplayName))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldInvalid, NtlmodWorkspaceConfigSeverity.Error,
                "displayName must be 1 to 128 characters without control characters or null", path: "displayName");
            ok = false;
        }
        foreach (var key in config.UnknownFields.Keys)
        {
            if (!KnownTopLevelFields.Contains(key)) continue;
            Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldInvalid, NtlmodWorkspaceConfigSeverity.Error,
                "unknown field '" + key + "' collides with a known field and was not written", path: key);
            ok = false;
        }
        if (config.Environment is { } environment)
        {
            foreach (var key in environment.UnknownFields.Keys)
            {
                if (!KnownEnvironmentFields.Contains(key)) continue;
                Add(diagnostics, NtlmodWorkspaceConfigCodes.FieldInvalid, NtlmodWorkspaceConfigSeverity.Error,
                    "unknown environment field '" + key + "' collides with a known field and was not written",
                    path: "environment." + key);
                ok = false;
            }
        }
        return ok;
    }

    private static string Serialize(NtlmodWorkspaceConfig config)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = config.SchemaVersion,
        };
        if (config.WorkspaceId is { } workspaceId) root["workspaceId"] = workspaceId;
        if (config.DisplayName is { } displayName) root["displayName"] = displayName;
        if (config.Environment is { } environment && !environment.IsEmpty)
        {
            var node = new JsonObject();
            if (environment.Kind.Length > 0) node["kind"] = environment.Kind;
            if (environment.GameRoot is { } gameRoot) node["gameRoot"] = gameRoot;
            if (environment.DataWin is { } dataWin) node["dataWin"] = dataWin;
            foreach (var key in environment.UnknownFields.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (node.ContainsKey(key)) continue;
                node[key] = ParseRawUnknownField(environment.UnknownFields[key]);
            }
            root["environment"] = node;
        }
        foreach (var key in config.UnknownFields.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (root.ContainsKey(key)) continue;
            root[key] = ParseRawUnknownField(config.UnknownFields[key]);
        }

        // LF only, UTF-8 without BOM, stable key order, trailing newline.
        var json = root.ToJsonString(WriteOptions);
        return json.Replace("\r\n", "\n").Replace('\r', '\n') + "\n";
    }

    private static JsonNode? ParseRawUnknownField(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonNode.Parse(raw);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Not valid JSON text (hand-filled by a caller): keep it as a string, never fail the save.
            return JsonValue.Create(raw);
        }
    }

    // ------------------------------------------------------------------ cleanup / hooks

    private static void CleanupTemporary(string temporaryPath, string ntlDirectory, bool createdNtl,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics, WorkspaceCandidate publication)
    {
        var cleanupProblem = false;
        string? detail = null;

        if (File.Exists(temporaryPath))
        {
            try
            {
                OnBeforeCleanup?.Invoke(temporaryPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                cleanupProblem = true;
                detail = "the cleanup hook reported a failure: " + Describe(ex);
            }
            try
            {
                publication.Discard();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                cleanupProblem = true;
                detail = Append(detail, "the temporary file could not be deleted: " + Describe(ex));
            }
        }

        publication.Dispose();
        // Only remove the .ntl directory when THIS save created it and it is empty again.
        if (createdNtl && Directory.Exists(ntlDirectory))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(ntlDirectory).Any())
                    Directory.Delete(ntlDirectory, recursive: false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                cleanupProblem = true;
                detail = Append(detail, "the .ntl directory created by this save could not be removed: " + Describe(ex));
            }
        }

        if (cleanupProblem)
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.CleanupFailed, NtlmodWorkspaceConfigSeverity.Warning,
                "temporary-file cleanup after a failed save reported a failure: " + (detail ?? "unknown"),
                path: NtlmodWorkspaceConfigLayout.RelativePath);
        }
    }

    private static string Append(string? existing, string addition)
        => existing is null ? addition : existing + "; " + addition;

    // ------------------------------------------------------------------ root / path checks

    private static bool CheckRoot(string normalizedRoot, List<NtlmodWorkspaceConfigDiagnostic> diagnostics)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(normalizedRoot, out var attributes, out var error))
        {
            if (error is null)
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.RootMissing, NtlmodWorkspaceConfigSeverity.Fatal,
                    "workspace root does not exist (the configuration service never creates a workspace root): "
                    + normalizedRoot, fatal: true);
            }
            else
            {
                Add(diagnostics, NtlmodWorkspaceConfigCodes.ReadFailed, NtlmodWorkspaceConfigSeverity.Fatal,
                    "workspace root cannot be inspected: " + error, fatal: true);
            }
            return false;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.RootReparse, NtlmodWorkspaceConfigSeverity.Fatal,
                "workspace root is a reparse point (junction/symlink); it is reported and never followed: "
                + normalizedRoot, fatal: true);
            return false;
        }
        if (!NtlmodArchivePaths.IsDirectory(attributes))
        {
            Add(diagnostics, NtlmodWorkspaceConfigCodes.RootNotDirectory, NtlmodWorkspaceConfigSeverity.Fatal,
                "workspace root is a file, not a directory: " + normalizedRoot, fatal: true);
            return false;
        }
        return true;
    }

    private static bool TryValidateStoredPath(string? path, string label,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics, out string? normalizedFull, out string? problem)
    {
        normalizedFull = null;
        string? failure = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            failure = "must not be empty";
        }
        else if (HasControlCharacter(path))
        {
            failure = "must not contain control characters";
        }
        else if (IsUncPath(path))
        {
            failure = "must not be a UNC path: " + path;
        }
        else if (!Path.IsPathFullyQualified(path))
        {
            failure = "must be an absolute path: " + path;
        }
        else if (HasParentDirectorySegment(path))
        {
            failure = "must not contain a parent-directory (..) segment: " + path;
        }
        else
        {
            var last = path[path.Length - 1];
            if (last == '.' || last == ' ' || last == '\t')
            {
                failure = "must not end with a dot, a space or a tab: " + path;
            }
            else
            {
                try
                {
                    normalizedFull = Path.GetFullPath(path);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failure = "is not a usable path: " + Describe(ex);
                }
            }
        }

        if (failure is null)
        {
            problem = null;
            return true;
        }
        problem = label + " " + failure;
        Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInvalidPath, NtlmodWorkspaceConfigSeverity.Error,
            problem, path: label);
        return false;
    }

    private static bool TryProbeStoredPath(string fullPath, string label, bool wantDirectory,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics, out string? problem)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(fullPath, out var attributes, out var error))
        {
            problem = error is null
                ? label + " does not exist: " + fullPath
                : label + " cannot be inspected (" + error + "): " + fullPath;
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInaccessible, NtlmodWorkspaceConfigSeverity.Error,
                problem, path: label);
            return false;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            problem = label + " is a reparse point (junction/symlink); it is reported and never followed: " + fullPath;
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInaccessible, NtlmodWorkspaceConfigSeverity.Error,
                problem, path: label);
            return false;
        }
        if (wantDirectory && !NtlmodArchivePaths.IsDirectory(attributes))
        {
            problem = label + " exists but is not a directory: " + fullPath;
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInaccessible, NtlmodWorkspaceConfigSeverity.Error,
                problem, path: label);
            return false;
        }
        if (!wantDirectory && NtlmodArchivePaths.IsDirectory(attributes))
        {
            problem = label + " exists but is a directory; a regular file is required: " + fullPath;
            Add(diagnostics, NtlmodWorkspaceConfigCodes.EnvInaccessible, NtlmodWorkspaceConfigSeverity.Error,
                problem, path: label);
            return false;
        }
        problem = null;
        return true;
    }

    private static bool IsUncPath(string path)
        => path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);

    private static bool HasParentDirectorySegment(string path)
        => path.Split('/', '\\').Any(segment => string.Equals(segment, "..", StringComparison.Ordinal));

    private static string? DetectByteOrderMark(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return "UTF-8";
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return "UTF-16 LE";
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return "UTF-16 BE";
        return null;
    }

    private static bool IsValidOptionalText(string text)
        => text.Length is > 0 and <= 128 && !HasControlCharacter(text);

    private static bool HasControlCharacter(string text)
    {
        foreach (var c in text)
        {
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ result helpers

    private static int ExitCodeFor(IReadOnlyList<NtlmodWorkspaceConfigDiagnostic> diagnostics)
    {
        if (diagnostics.Any(d => d.Fatal || d.Severity is NtlmodWorkspaceConfigSeverity.Error or NtlmodWorkspaceConfigSeverity.Fatal))
            return 3;
        if (diagnostics.Any(d => d.Severity == NtlmodWorkspaceConfigSeverity.Warning)) return 2;
        return 0;
    }

    private static NtlmodConfigLoadResult LoadResult(int exitCode, bool exists, NtlmodWorkspaceConfig? config,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics) => new()
    {
        ExitCode = exitCode,
        Exists = exists,
        Config = config,
        Diagnostics = diagnostics,
    };

    private static NtlmodConfigWriteResult WriteResult(bool ok, bool created, string? targetPath,
        List<NtlmodWorkspaceConfigDiagnostic> diagnostics) => new()
    {
        Ok = ok,
        Created = created,
        TargetPath = targetPath,
        Diagnostics = diagnostics,
    };

    private static NtlmodEnvironmentValidation EnvironmentResult(NtlmodEnvironmentStatus status, string? problem,
        string? normalizedRoot, List<NtlmodWorkspaceConfigDiagnostic> diagnostics) => new()
    {
        Status = status,
        Problem = problem,
        NormalizedRoot = normalizedRoot,
        Diagnostics = diagnostics,
    };

    private static void Add(List<NtlmodWorkspaceConfigDiagnostic> diagnostics, string code,
        NtlmodWorkspaceConfigSeverity severity, string message, string? path = null, bool fatal = false)
        => diagnostics.Add(new NtlmodWorkspaceConfigDiagnostic
        {
            Code = code,
            Severity = severity,
            Message = message,
            Path = path,
            Fatal = fatal,
        });

    private static string Describe(Exception exception)
        => exception.GetType().Name + ": " + exception.Message;
}
