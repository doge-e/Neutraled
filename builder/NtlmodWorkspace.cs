// Neutraled.Builder.NtlmodWorkspace - Task143 mod workspace create/open/validate (P3-R5).
//
// Status: Proposed - Not Approved - Not Frozen (P3-R5).
//
// Scope of this slice:
//   * layout validation for a mod workspace: root, workspace.json, mods/ and every mod's ntlmod.json;
//   * read-only inspection (Open/Validate never create directories, write files or hold locks);
//   * creation (Create) of the layout plus an atomic, never-overwriting workspace.json publish;
//   * structured diagnostics with the stable codes of NtlmodWorkspaceModel.cs and the 0/2/3 exit scale;
//   * a live NtlmodWorkspace handle that owns no OS handle: Close() only marks the session closed.
//
// Deliberately NOT in this slice:
//   * resource indexing (Task144) and dependency resolution (Task145);
//   * game probing: GameRoot/DataWin are stored, only checked for "absolute path" and reparse points; the
//     workspace never scans a Steam library, never creates a cache and never opens a Data.win;
//   * metadata migration: TryMigrateMetadata refuses every version except the current v1 and never writes.
//
// Fail-closed rules carried over from the P3-R4 archive work: canonical full paths, separator-boundary
// containment (NtlmodWorkspacePaths.IsWithinRoot), reparse points reported and never followed, and no
// write on any failure path (a failed Create leaves no directory, no workspace.json and no temporary file).
//
// BCL-only besides the shared model (NtlmodWorkspaceModel.cs), the archive path helpers
// (NtlmodArchiveIo.cs) and the NTLMOD manifest reader (NtlmodManifest.cs). It therefore compiles
// standalone in the tools/workspace-test.ps1 project.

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

/// <summary>
/// One mod workspace: an immutable inspection snapshot plus a mark-only "open" session.
/// Instances are produced by <see cref="Load"/>; <see cref="Open"/>/<see cref="Validate"/> return the
/// snapshot without creating an instance (they are the read-only API used by higher layers and tests).
/// </summary>
public sealed class NtlmodWorkspace
{
    private static readonly EnumerationOptions EnumerateOptions = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
    };

    private static readonly HashSet<string> KnownTopLevelNames = new(StringComparer.OrdinalIgnoreCase)
    {
        NtlmodWorkspaceLayout.MetadataFileName,
        NtlmodWorkspaceLayout.ModsDirectoryName,
        NtlmodWorkspaceLayout.CacheDirectoryName,
        NtlmodWorkspaceLayout.ReportsDirectoryName,
    };

    private static readonly HashSet<string> KnownMetadataFields = new(StringComparer.Ordinal)
    {
        "schemaVersion", "workspaceId", "displayName", "createdBy", "game",
    };

    private static readonly string[] ReservedDeviceNames =
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly NtlmodWorkspaceOpenResult _result;
    private bool _closed;

    private NtlmodWorkspace(NtlmodWorkspaceOpenResult result)
    {
        _result = result;
        RootPath = result.RootPath ?? "";
    }

    /// <summary>Canonical workspace root (trailing separator removed), or "" when the root was unusable.</summary>
    public string RootPath { get; }

    public NtlmodWorkspaceMetadata? Metadata => _result.Metadata;

    public IReadOnlyList<NtlmodWorkspaceMod> Mods => _result.Mods;

    public IReadOnlyList<NtlmodWorkspaceDiagnostic> Diagnostics => _result.Diagnostics;

    /// <summary>Names below the root that are neither workspace.json, mods, .ntl nor reports (Ordinal order).</summary>
    public IReadOnlyList<string> UnknownTopLevelEntries => _result.UnknownTopLevelEntries;

    public bool MetadataPresent => _result.MetadataPresent;

    /// <summary>True when the root, workspace.json and the mods directory shape are all usable.</summary>
    public bool StructureValid => _result.StructureValid;

    public int ExitCode => _result.ExitCode;

    /// <summary>True while the session is marked open; false for an unusable workspace and after <see cref="Close"/>.</summary>
    public bool IsOpen => !_closed && _result.ExitCode < 3;

    /// <summary>The snapshot this instance was created from (diagnostics, mods, metadata, exit code).</summary>
    public NtlmodWorkspaceOpenResult ToOpenResult() => _result;

    /// <summary>
    /// Mark the session closed. There is no persistent handle, directory lock or temporary file to
    /// release, so this only flips the in-memory mark. Returns true when the workspace was open.
    /// </summary>
    public bool Close()
    {
        var wasOpen = IsOpen;
        _closed = true;
        return wasOpen;
    }

    /// <summary>
    /// Migrate workspace metadata from <paramref name="fromVersion"/> to the current schema version.
    /// P3-R5 supports only v1, so v1 is a no-op that returns the current snapshot unchanged; every other
    /// version returns <see cref="NtlmodWorkspaceCodes.MigrationUnavailable"/> and never writes anything.
    /// </summary>
    public NtlmodWorkspaceOpenResult TryMigrateMetadata(int fromVersion)
    {
        if (fromVersion == NtlmodWorkspaceLayout.MetadataSchemaVersion)
            return _result;

        var diagnostics = new List<NtlmodWorkspaceDiagnostic>(_result.Diagnostics);
        Add(diagnostics, NtlmodWorkspaceCodes.MigrationUnavailable, NtlmodWorkspaceSeverity.Error,
            "workspace metadata schemaVersion " + fromVersion.ToString(CultureInfo.InvariantCulture)
            + " cannot be migrated: this build supports only version "
            + NtlmodWorkspaceLayout.MetadataSchemaVersion.ToString(CultureInfo.InvariantCulture)
            + " and never rewrites the metadata file");

        return new NtlmodWorkspaceOpenResult
        {
            ExitCode = 3,
            RootPath = _result.RootPath,
            Metadata = _result.Metadata,
            Mods = _result.Mods,
            Diagnostics = diagnostics,
            UnknownTopLevelEntries = _result.UnknownTopLevelEntries,
            MetadataPresent = _result.MetadataPresent,
            StructureValid = false,
        };
    }

    /// <summary>Test-only fault injection: invoked with the path of every directory this call created.</summary>
    internal static Action<string>? OnDirectoryCreated { get; set; }

    /// <summary>Test-only fault injection: invoked right before workspace.json is published.</summary>
    internal static Action<string>? OnBeforeMetadataPublish { get; set; }

    /// <summary>Test-only fault injection: invoked right before a rollback deletes a directory it created.</summary>
    internal static Action<string>? OnBeforeRollbackDirectory { get; set; }

    /// <summary>
    /// Create the workspace layout below <paramref name="root"/> and publish workspace.json atomically.
    /// Never overwrites an existing workspace.json.
    /// <para>
    /// P3-R6 A1 failure guarantees: every directory created by this call is tracked. When any step fails,
    /// the call rolls back only paths it can prove it created, and only while they are still plain, empty
    /// directories or the exact temporary file it wrote. Pre-existing content is never deleted or
    /// overwritten. A failed rollback is reported together with the original failure and the residual paths.
    /// </para>
    /// </summary>
    public static NtlmodWorkspaceCreateResult Create(string root, NtlmodWorkspaceMetadata metadata)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        var normalizedRoot = NtlmodWorkspacePaths.NormalizeRoot(root);
        if (normalizedRoot is null)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "workspace root must be a non-empty path", fatal: true);
            return CreateFailure(null, diagnostics, metadataPresent: false);
        }

        if (metadata is null)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "workspace metadata is required", fatal: true);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
        }

        using var lease = WorkspaceCoordination.TryEnterWrite(normalizedRoot);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(normalizedRoot))
        {
            Add(diagnostics, lease == null ? "WS-BUSY" : NtlmodWorkspaceCodes.RootReparse,
                NtlmodWorkspaceSeverity.Error, "workspace busy or unsafe parent", fatal: true);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
        }

        // 1. The root may exist, but it must be a real directory and never a reparse point.
        if (NtlmodArchivePaths.TryGetAttributes(normalizedRoot, out var rootAttributes, out var rootAttributeError))
        {
            if (NtlmodArchivePaths.IsReparsePoint(rootAttributes))
            {
                Add(diagnostics, NtlmodWorkspaceCodes.RootReparse, NtlmodWorkspaceSeverity.Error,
                    "workspace root is a reparse point (junction/symlink); create refuses to write through it"
                    + ": " + normalizedRoot, fatal: true);
                return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
            }
            if (!NtlmodArchivePaths.IsDirectory(rootAttributes))
            {
                Add(diagnostics, NtlmodWorkspaceCodes.RootNotDirectory, NtlmodWorkspaceSeverity.Error,
                    "workspace root exists but is a file, not a directory: " + normalizedRoot, fatal: true);
                return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
            }
        }
        else if (rootAttributeError is not null)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "workspace root cannot be inspected: " + rootAttributeError, fatal: true);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
        }

        // 2. Create never overwrites an existing workspace, and it must not touch an existing file either.
        var metadataPath = Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.MetadataFileName);
        if (NtlmodArchivePaths.TryGetAttributes(metadataPath, out _, out var metadataAttributeError))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.CreateAlreadyExists, NtlmodWorkspaceSeverity.Error,
                "workspace.json already exists; create never overwrites an existing workspace",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: true);
        }
        if (metadataAttributeError is not null)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "workspace.json cannot be inspected: " + metadataAttributeError,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
        }

        // 3. Validate the metadata in memory before creating anything on disk.
        if (!ValidateMetadataForCreate(metadata, diagnostics))
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);

        // 4. Create the layout, tracking exactly what this call created, then publish workspace.json.
        var created = new List<string>();
        var metadataPublished = false;
        var metadataDigest = (string?)null;
        var temporaryPath = (string?)null;
        try
        {
            if (!Directory.Exists(normalizedRoot))
            {
                CreateRootDirectoryTracked(normalizedRoot, created);
                VerifyRootDirectory(normalizedRoot);
            }

            VerifyRootDirectory(normalizedRoot);

            EnsureLayoutDirectory(Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.ModsDirectoryName), created);
            EnsureLayoutDirectory(Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.CacheDirectoryName), created);
            EnsureLayoutDirectory(Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.CacheDirectoryName,
                NtlmodWorkspaceLayout.CacheSubdirectoryName), created);
            EnsureLayoutDirectory(Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.CacheDirectoryName,
                NtlmodWorkspaceLayout.TempSubdirectoryName), created);
            EnsureLayoutDirectory(Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.CacheDirectoryName,
                NtlmodWorkspaceLayout.DiagnosticsSubdirectoryName), created);
            EnsureLayoutDirectory(Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.ReportsDirectoryName), created);

            VerifyRootDirectory(normalizedRoot);
            var text = SerializeMetadata(metadata);
            OnBeforeMetadataPublish?.Invoke(metadataPath);
            if (!TryPublishMetadataAtomically(normalizedRoot, metadataPath, text, out temporaryPath,
                    out var publishCode, out var publishMessage, out var cleanupFailed))
            {
                if (cleanupFailed)
                {
                    Add(diagnostics, NtlmodWorkspaceCodes.CleanupFailed, NtlmodWorkspaceSeverity.Error,
                        "the workspace.json temporary file could not be removed after a failed publish: "
                        + (temporaryPath ?? "unknown path"),
                        path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                }
                throw new WorkspaceCreateStepException(publishCode, publishMessage,
                    NtlmodWorkspaceLayout.MetadataFileName);
            }
            metadataPublished = true;
            metadataDigest = NtlmodArchivePaths.TrySha256Hex(metadataPath);
            temporaryPath = null;

            // 5. Re-inspect what was just written: the created result is the real read-only open result.
            var open = Inspect(normalizedRoot);
            return new NtlmodWorkspaceCreateResult
            {
                Created = true,
                AlreadyExisted = false,
                Open = open,
            };
        }
        catch (WorkspaceCreateStepException ex)
        {
            Add(diagnostics, ex.Code, NtlmodWorkspaceSeverity.Error, ex.Message, path: ex.Path, fatal: true);
            RollbackCreate(created, metadataPublished ? metadataPath : null, metadataDigest, temporaryPath,
                ex.Code + ": " + ex.Message, diagnostics);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.CreateFailed, NtlmodWorkspaceSeverity.Error,
                "workspace layout could not be created: " + Describe(ex), fatal: true);
            RollbackCreate(created, metadataPublished ? metadataPath : null, metadataDigest, temporaryPath,
                NtlmodWorkspaceCodes.CreateFailed + ": " + Describe(ex), diagnostics);
            return CreateFailure(normalizedRoot, diagnostics, metadataPresent: false);
        }
    }

    /// <summary>Read-only inspection of an existing workspace. Never creates or writes anything.</summary>
    public static NtlmodWorkspaceOpenResult Open(string root) => Inspect(root);

    /// <summary>
    /// Read-only validation of an existing workspace. Deliberately identical to <see cref="Open"/> in
    /// this slice (no handles are acquired), and it is tested to leave the tree byte-identical.
    /// </summary>
    public static NtlmodWorkspaceOpenResult Validate(string root) => Inspect(root);

    /// <summary>Open a workspace and wrap the snapshot in a live (mark-only) workspace instance.</summary>
    public static NtlmodWorkspace Load(string root) => new(Inspect(root));

    // ------------------------------------------------------------------ inspection

    private static NtlmodWorkspaceOpenResult Inspect(string? root)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        var mods = new List<NtlmodWorkspaceMod>();
        var unknownEntries = new List<string>();
        var normalizedRoot = NtlmodWorkspacePaths.NormalizeRoot(root);
        if (normalizedRoot is null)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidArgument, NtlmodWorkspaceSeverity.Error,
                "workspace root must be a non-empty path", fatal: true);
            return Result(3, null, null, mods, diagnostics, unknownEntries, metadataPresent: false, structureValid: false);
        }

        using var lease = WorkspaceCoordination.TryEnter(normalizedRoot);
        if (lease == null || !WorkspaceCoordination.SafeAncestors(normalizedRoot))
        {
            Add(diagnostics, lease == null ? "WS-BUSY" : NtlmodWorkspaceCodes.RootReparse,
                NtlmodWorkspaceSeverity.Error, "workspace busy or unsafe parent", fatal: true);
            return Result(3, normalizedRoot, null, mods, diagnostics, unknownEntries, metadataPresent: false, structureValid: false);
        }
        if (!NtlmodArchivePaths.TryGetAttributes(normalizedRoot, out var rootAttributes, out var rootAttributeError))
        {
            if (rootAttributeError is null)
                Add(diagnostics, NtlmodWorkspaceCodes.RootMissing, NtlmodWorkspaceSeverity.Error,
                    "workspace root does not exist: " + normalizedRoot, fatal: true);
            else
                Add(diagnostics, NtlmodWorkspaceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                    "workspace root cannot be inspected: " + rootAttributeError, fatal: true);
            return Result(3, normalizedRoot, null, mods, diagnostics, unknownEntries, metadataPresent: false, structureValid: false);
        }
        if (NtlmodArchivePaths.IsReparsePoint(rootAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.RootReparse, NtlmodWorkspaceSeverity.Error,
                "workspace root is a reparse point (junction/symlink); it is reported and never followed"
                + ": " + normalizedRoot, fatal: true);
            return Result(3, normalizedRoot, null, mods, diagnostics, unknownEntries, metadataPresent: false, structureValid: false);
        }
        if (!NtlmodArchivePaths.IsDirectory(rootAttributes))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.RootNotDirectory, NtlmodWorkspaceSeverity.Error,
                "workspace root is a file, not a directory: " + normalizedRoot, fatal: true);
            return Result(3, normalizedRoot, null, mods, diagnostics, unknownEntries, metadataPresent: false, structureValid: false);
        }

        var metadataPresent = false;
        var metadataOk = false;
        NtlmodWorkspaceMetadata? metadata = null;
        var metadataPath = Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.MetadataFileName);
        if (!NtlmodArchivePaths.TryGetAttributes(metadataPath, out var metadataAttributes, out var metadataAttributeError))
        {
            if (metadataAttributeError is null)
                Add(diagnostics, NtlmodWorkspaceCodes.MetadataMissing, NtlmodWorkspaceSeverity.Error,
                    "workspace.json is missing; a workspace without metadata cannot be opened",
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            else
                Add(diagnostics, NtlmodWorkspaceCodes.MetadataUnreadable, NtlmodWorkspaceSeverity.Error,
                    "workspace.json cannot be inspected: " + metadataAttributeError,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
        }
        else if (NtlmodArchivePaths.IsReparsePoint(metadataAttributes))
        {
            metadataPresent = true;
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataUnreadable, NtlmodWorkspaceSeverity.Error,
                "workspace.json is a reparse point; it is reported and never followed",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
        }
        else if (NtlmodArchivePaths.IsDirectory(metadataAttributes))
        {
            metadataPresent = true;
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataUnreadable, NtlmodWorkspaceSeverity.Error,
                "workspace.json is a directory, not a file",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
        }
        else
        {
            metadataPresent = true;
            metadataOk = ReadMetadata(metadataPath, diagnostics, out metadata);
        }

        var modsDirectoryOk = true;
        ScanMods(normalizedRoot, diagnostics, mods, ref modsDirectoryOk);

        CollectUnknownEntries(normalizedRoot, diagnostics, unknownEntries);

        var structureValid = metadataOk && modsDirectoryOk;
        var hasError = diagnostics.Any(d => d.Severity is NtlmodWorkspaceSeverity.Error or NtlmodWorkspaceSeverity.Fatal || d.Fatal);
        var exitCode = hasError || !structureValid ? 3 : diagnostics.Count > 0 ? 2 : 0;
        return Result(exitCode, normalizedRoot, metadata, mods, diagnostics, unknownEntries, metadataPresent, structureValid);
    }

    private static bool ReadMetadata(string metadataPath, List<NtlmodWorkspaceDiagnostic> diagnostics,
        out NtlmodWorkspaceMetadata? metadata)
    {
        metadata = null;
        var read = ProjectFileReader.ReadText(metadataPath);
        if (!read.Ok)
        {
            // Keep malformed encodings as metadata/structure errors, but expose actual file-system
            // read failures separately so callers can map permission and I/O failures to their I/O exit.
            var ioFailure = read.ErrorCode is ProjectFileErrorCodes.IoRead or ProjectFileErrorCodes.IoLocked;
            Add(diagnostics,
                ioFailure ? NtlmodWorkspaceCodes.ReadFailed : NtlmodWorkspaceCodes.MetadataUnreadable,
                NtlmodWorkspaceSeverity.Error,
                "workspace.json cannot be read: " + (read.ErrorMessage ?? "unknown read error"),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        var json = JsonText.Read(read.WasEmptyFile ? string.Empty : read.Text);
        if (!json.Ok || json.Root is null)
        {
            var detail = json.ErrorCode == JsonTextErrors.Syntax
                ? "line " + json.ErrorLine.ToString(CultureInfo.InvariantCulture) + ", column "
                  + json.ErrorColumn.ToString(CultureInfo.InvariantCulture) + ": " + (json.ErrorMessage ?? "syntax error")
                : (json.ErrorMessage ?? "text is not usable");
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataJson, NtlmodWorkspaceSeverity.Error,
                "workspace.json is not valid JSON: " + detail,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        if (json.Root is not JsonObject root)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspace.json root must be a JSON object, got " + json.RootKind,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        if (json.DuplicateKeyPaths.Count > 0)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspace.json contains duplicate object keys (ambiguous document): "
                + string.Join(", ", json.DuplicateKeyPaths.Take(5)),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        var ok = ProjectMetadata(root, diagnostics, out metadata);
        return ok;
    }

    /// <summary>
    /// Project and validate a workspace.json object. Returns false when the document is unusable
    /// (unsupported version, missing/wrong-typed required fields, invalid values or game references).
    /// Unknown top-level fields are preserved verbatim and never interpreted.
    /// </summary>
    private static bool ProjectMetadata(JsonObject root, List<NtlmodWorkspaceDiagnostic> diagnostics,
        out NtlmodWorkspaceMetadata? metadata)
    {
        metadata = null;
        var ok = true;

        if (!root.TryGetPropertyValue("schemaVersion", out var versionNode) || versionNode is null)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataVersion, NtlmodWorkspaceSeverity.Error,
                "schemaVersion is required and must be the integer " + NtlmodWorkspaceLayout.MetadataSchemaVersion.ToString(CultureInfo.InvariantCulture),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        if (versionNode is not JsonValue versionValue || versionValue.GetValueKind() != JsonValueKind.Number
            || !int.TryParse(versionValue.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
            || version != NtlmodWorkspaceLayout.MetadataSchemaVersion)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataVersion, NtlmodWorkspaceSeverity.Error,
                "unsupported schemaVersion " + versionNode.ToJsonString() + "; this build accepts only the integer "
                + NtlmodWorkspaceLayout.MetadataSchemaVersion.ToString(CultureInfo.InvariantCulture),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        var model = new NtlmodWorkspaceMetadata { SchemaVersion = version };

        if (!root.TryGetPropertyValue("workspaceId", out var idNode))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId is required", path: NtlmodWorkspaceLayout.MetadataFileName);
            ok = false;
        }
        else if (idNode is not JsonValue idValue || idValue.GetValueKind() != JsonValueKind.String)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId must be a string", path: NtlmodWorkspaceLayout.MetadataFileName);
            ok = false;
        }
        else
        {
            model.WorkspaceId = idValue.GetValue<string>();
            if (!ValidateWorkspaceId(model.WorkspaceId, diagnostics)) ok = false;
        }

        if (!root.TryGetPropertyValue("displayName", out var nameNode))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "displayName is required", path: NtlmodWorkspaceLayout.MetadataFileName);
            ok = false;
        }
        else if (nameNode is not JsonValue nameValue || nameValue.GetValueKind() != JsonValueKind.String)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "displayName must be a string", path: NtlmodWorkspaceLayout.MetadataFileName);
            ok = false;
        }
        else
        {
            model.DisplayName = nameValue.GetValue<string>();
            if (!ValidateDisplayName(model.DisplayName, diagnostics)) ok = false;
        }

        if (root.TryGetPropertyValue("createdBy", out var createdByNode) && createdByNode is not null)
        {
            if (createdByNode is not JsonValue createdByValue || createdByValue.GetValueKind() != JsonValueKind.String)
            {
                Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                    "createdBy must be a string when present", path: NtlmodWorkspaceLayout.MetadataFileName);
                ok = false;
            }
            else
            {
                model.CreatedBy = createdByValue.GetValue<string>();
                if (!ValidateCreatedBy(model.CreatedBy, diagnostics)) ok = false;
            }
        }

        if (root.TryGetPropertyValue("game", out var gameNode) && gameNode is not null)
        {
            if (gameNode is not JsonObject gameObject)
            {
                Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                    "game must be a JSON object", path: NtlmodWorkspaceLayout.MetadataFileName);
                ok = false;
            }
            else
            {
                var game = new NtlmodWorkspaceGameReference();
                if (gameObject.TryGetPropertyValue("kind", out var kindNode) && kindNode is not null)
                {
                    if (kindNode is not JsonValue kindValue || kindValue.GetValueKind() != JsonValueKind.String)
                    {
                        Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                            "game.kind must be a string", path: NtlmodWorkspaceLayout.MetadataFileName);
                        ok = false;
                    }
                    else
                    {
                        game.Kind = kindValue.GetValue<string>();
                    }
                }
                game.GameRoot = ReadOptionalString(gameObject, "gameRoot", "game.gameRoot", diagnostics, ref ok);
                game.DataWin = ReadOptionalString(gameObject, "dataWin", "game.dataWin", diagnostics, ref ok);
                model.Game = game;
                if (!ValidateGameReference(model.Game, diagnostics)) ok = false;
            }
        }

        foreach (var pair in root)
        {
            if (KnownMetadataFields.Contains(pair.Key)) continue;
            // The shared model stores unknown fields as raw JSON text, so a value that this slice does not
            // interpret survives a create/open round-trip unchanged instead of being dropped.
            model.UnknownFields[pair.Key] = pair.Value?.ToJsonString() ?? "null";
        }

        metadata = model;
        return ok;
    }

    private static string? ReadOptionalString(JsonObject node, string name, string label,
        List<NtlmodWorkspaceDiagnostic> diagnostics, ref bool ok)
    {
        if (!node.TryGetPropertyValue(name, out var valueNode) || valueNode is null) return null;
        if (valueNode is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                label + " must be a string", path: NtlmodWorkspaceLayout.MetadataFileName);
            ok = false;
            return null;
        }
        return value.GetValue<string>();
    }

    // ------------------------------------------------------------------ mods

    private static void ScanMods(string normalizedRoot, List<NtlmodWorkspaceDiagnostic> diagnostics,
        List<NtlmodWorkspaceMod> mods, ref bool modsDirectoryOk)
    {
        var modsPath = Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.ModsDirectoryName);
        if (!NtlmodArchivePaths.TryGetAttributes(modsPath, out var modsAttributes, out var modsAttributeError))
        {
            if (modsAttributeError is null)
                Add(diagnostics, NtlmodWorkspaceCodes.ModsDirectoryMissing, NtlmodWorkspaceSeverity.Warning,
                    "mods directory is missing; the workspace is empty but usable",
                    path: NtlmodWorkspaceLayout.ModsDirectoryName);
            else
                Add(diagnostics, NtlmodWorkspaceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                    "mods directory cannot be inspected: " + modsAttributeError,
                    path: NtlmodWorkspaceLayout.ModsDirectoryName, fatal: true);
            return;
        }
        if (NtlmodArchivePaths.IsReparsePoint(modsAttributes))
        {
            modsDirectoryOk = false;
            Add(diagnostics, NtlmodWorkspaceCodes.ModsDirectoryReparse, NtlmodWorkspaceSeverity.Error,
                "mods is a reparse point (junction/symlink); it is reported and its content is never read",
                path: NtlmodWorkspaceLayout.ModsDirectoryName, fatal: true);
            return;
        }
        if (!NtlmodArchivePaths.IsDirectory(modsAttributes))
        {
            modsDirectoryOk = false;
            Add(diagnostics, NtlmodWorkspaceCodes.FileDirectoryConflict, NtlmodWorkspaceSeverity.Error,
                "mods exists but is not a directory",
                path: NtlmodWorkspaceLayout.ModsDirectoryName, fatal: true);
            return;
        }

        FileSystemInfo[] children;
        try
        {
            children = new DirectoryInfo(modsPath).GetFileSystemInfos("*", EnumerateOptions);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            modsDirectoryOk = false;
            Add(diagnostics, NtlmodWorkspaceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "mods directory cannot be enumerated: " + Describe(ex),
                path: NtlmodWorkspaceLayout.ModsDirectoryName, fatal: true);
            return;
        }
        Array.Sort(children, (left, right) => string.CompareOrdinal(left.Name, right.Name));

        // A case-only pair of entries cannot exist on NTFS through normal APIs, but the check is lexical
        // and stays fail-closed for case-sensitive volumes and for future import paths.
        var collided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in children.GroupBy(child => child.Name, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
        {
            collided.Add(group.Key);
            Add(diagnostics, NtlmodWorkspaceCodes.CaseCollision, NtlmodWorkspaceSeverity.Error,
                "entries in mods differ only by letter case: " + string.Join(" | ", group.Select(c => c.Name)),
                path: NtlmodWorkspaceLayout.ModsDirectoryName + "/" + group.Key);
        }

        var scanned = new List<ScannedMod>();
        foreach (var child in children)
        {
            var name = child.Name;
            var relativeDirectory = NtlmodWorkspaceLayout.ModsDirectoryName + "/" + name;
            var manifestPath = Path.Combine(child.FullName, NtlmodWorkspaceLayout.ModManifestFileName);
            var entry = new ScannedMod
            {
                Name = name,
                DirectoryName = relativeDirectory,
                RootPath = child.FullName,
                ManifestPath = manifestPath,
                Ok = true,
            };

            if (!NtlmodWorkspacePaths.TryNormalizeRelative(relativeDirectory, out _, out var pathError))
            {
                entry.Ok = false;
                Add(diagnostics, NtlmodWorkspaceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                    "mod directory name is not a usable workspace-relative path: " + (pathError ?? "invalid"),
                    path: relativeDirectory);
            }
            if (!NtlmodWorkspacePaths.IsWithinRoot(normalizedRoot, child.FullName))
            {
                entry.Ok = false;
                Add(diagnostics, NtlmodWorkspaceCodes.PathEscape, NtlmodWorkspaceSeverity.Error,
                    "mod directory resolves outside the workspace root", path: relativeDirectory);
            }

            var attributes = child.Attributes;
            if (NtlmodArchivePaths.IsReparsePoint(attributes))
            {
                entry.Ok = false;
                Add(diagnostics, NtlmodWorkspaceCodes.ModDirectoryReparse, NtlmodWorkspaceSeverity.Error,
                    "mod directory is a reparse point (junction/symlink); its content is never read or followed",
                    path: relativeDirectory);
                scanned.Add(entry);
                continue;
            }
            if (!NtlmodArchivePaths.IsDirectory(attributes))
            {
                Add(diagnostics, NtlmodWorkspaceCodes.ModDirectoryInvalid, NtlmodWorkspaceSeverity.Error,
                    "entry in mods is not a directory", path: relativeDirectory);
                continue;
            }
            if (collided.Contains(name)) entry.Ok = false;

            ScanModManifest(entry, diagnostics);
            scanned.Add(entry);
        }

        // Duplicate manifest ids make both mods unusable (dependency resolution would be ambiguous).
        var firstById = new Dictionary<string, ScannedMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in scanned)
        {
            if (!entry.Ok || entry.Manifest is null) continue;
            var id = entry.Manifest.Id;
            if (string.IsNullOrEmpty(id)) continue;
            if (firstById.TryGetValue(id, out var first))
            {
                entry.Ok = false;
                first.Ok = false;
                Add(diagnostics, NtlmodWorkspaceCodes.ModIdDuplicate, NtlmodWorkspaceSeverity.Error,
                    "mod id '" + id + "' is also used by " + first.DirectoryName,
                    path: entry.DirectoryName, modId: id);
            }
            else
            {
                firstById[id] = entry;
            }
        }

        foreach (var entry in scanned)
        {
            mods.Add(new NtlmodWorkspaceMod
            {
                DirectoryName = entry.DirectoryName,
                RootPath = entry.RootPath,
                ManifestPath = entry.ManifestPath,
                Manifest = entry.Manifest,
                ManifestResult = entry.ManifestResult,
                Ok = entry.Ok,
            });
        }
    }

    private static void ScanModManifest(ScannedMod entry, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(entry.ManifestPath, out var attributes, out var attributeError))
        {
            entry.Ok = false;
            if (attributeError is null)
                Add(diagnostics, NtlmodWorkspaceCodes.ModManifestMissing, NtlmodWorkspaceSeverity.Error,
                    "ntlmod.json is missing in the mod directory", path: entry.DirectoryName + "/" + NtlmodWorkspaceLayout.ModManifestFileName);
            else
                Add(diagnostics, NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                    "ntlmod.json cannot be inspected: " + attributeError,
                    path: entry.DirectoryName + "/" + NtlmodWorkspaceLayout.ModManifestFileName);
            return;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            entry.Ok = false;
            Add(diagnostics, NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                "ntlmod.json is a reparse point; it is reported and never followed",
                path: entry.DirectoryName + "/" + NtlmodWorkspaceLayout.ModManifestFileName);
            return;
        }
        if (NtlmodArchivePaths.IsDirectory(attributes))
        {
            entry.Ok = false;
            Add(diagnostics, NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                "ntlmod.json is a directory, not a file",
                path: entry.DirectoryName + "/" + NtlmodWorkspaceLayout.ModManifestFileName);
            return;
        }

        var read = NtlmodManifestReader.ReadFile(entry.ManifestPath);
        entry.ManifestResult = read;
        if (!read.Ok || read.Manifest is null)
        {
            entry.Ok = false;
            Add(diagnostics, NtlmodWorkspaceCodes.ModManifestInvalid, NtlmodWorkspaceSeverity.Error,
                "ntlmod.json failed manifest validation: " + DescribeManifestFailure(read),
                path: entry.DirectoryName + "/" + NtlmodWorkspaceLayout.ModManifestFileName,
                modId: read.Manifest?.Id);
            return;
        }
        entry.Manifest = read.Manifest;
    }

    private static string DescribeManifestFailure(NtlmodManifestReadResult read)
    {
        if (read.Diagnostics.Count == 0) return "exit=" + read.ExitCode.ToString(CultureInfo.InvariantCulture) + " without diagnostics";
        var parts = new List<string>();
        foreach (var diagnostic in read.Diagnostics.Take(6))
        {
            var part = diagnostic.Code;
            if (!string.IsNullOrEmpty(diagnostic.Pointer)) part += " @" + diagnostic.Pointer;
            parts.Add(part);
        }
        if (read.Diagnostics.Count > 6) parts.Add("+" + (read.Diagnostics.Count - 6).ToString(CultureInfo.InvariantCulture) + " more");
        return "exit=" + read.ExitCode.ToString(CultureInfo.InvariantCulture) + " [" + string.Join("; ", parts) + "]";
    }

    // ------------------------------------------------------------------ unknown entries

    private static void CollectUnknownEntries(string normalizedRoot, List<NtlmodWorkspaceDiagnostic> diagnostics,
        List<string> unknownEntries)
    {
        FileSystemInfo[] children;
        try
        {
            children = new DirectoryInfo(normalizedRoot).GetFileSystemInfos("*", EnumerateOptions);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.ReadFailed, NtlmodWorkspaceSeverity.Error,
                "workspace root cannot be enumerated: " + Describe(ex), fatal: true);
            return;
        }
        Array.Sort(children, (left, right) => string.CompareOrdinal(left.Name, right.Name));
        foreach (var child in children)
        {
            if (KnownTopLevelNames.Contains(child.Name)) continue;
            unknownEntries.Add(child.Name);
            Add(diagnostics, NtlmodWorkspaceCodes.UnknownEntry, NtlmodWorkspaceSeverity.Info,
                "unknown top-level entry is preserved verbatim; the workspace never deletes, moves or overwrites it",
                path: child.Name);
        }
        unknownEntries.Sort(StringComparer.Ordinal);
    }

    // ------------------------------------------------------------------ metadata values

    private static bool ValidateMetadataForCreate(NtlmodWorkspaceMetadata metadata,
        List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        var ok = true;
        if (metadata.SchemaVersion != NtlmodWorkspaceLayout.MetadataSchemaVersion)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataVersion, NtlmodWorkspaceSeverity.Error,
                "workspace metadata schemaVersion must be "
                + NtlmodWorkspaceLayout.MetadataSchemaVersion.ToString(CultureInfo.InvariantCulture)
                + ", got " + metadata.SchemaVersion.ToString(CultureInfo.InvariantCulture),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            ok = false;
        }
        if (!ValidateWorkspaceId(metadata.WorkspaceId, diagnostics)) ok = false;
        if (!ValidateDisplayName(metadata.DisplayName, diagnostics)) ok = false;
        if (metadata.CreatedBy is not null && !ValidateCreatedBy(metadata.CreatedBy, diagnostics)) ok = false;
        if (!ValidateGameReference(metadata.Game, diagnostics)) ok = false;
        return ok;
    }

    private static bool ValidateWorkspaceId(string? id, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId must be 1 to 64 characters of [A-Za-z0-9._-] starting with a letter or digit",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        if (!IsAsciiLetterOrDigit(id[0]))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId must start with an ASCII letter or digit",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        foreach (var c in id)
        {
            if (IsAsciiLetterOrDigit(c) || c == '.' || c == '-' || c == '_') continue;
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId contains an illegal character '" + c + "'",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        if (id.Contains("..", StringComparison.Ordinal) || id.EndsWith(".", StringComparison.Ordinal)
            || id.EndsWith(" ", StringComparison.Ordinal))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId must not contain '..' or end with a dot or a space",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        var stem = id;
        var dot = stem.IndexOf('.');
        if (dot > 0) stem = stem.Substring(0, dot);
        foreach (var reserved in ReservedDeviceNames)
        {
            if (!string.Equals(stem, reserved, StringComparison.OrdinalIgnoreCase)) continue;
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "workspaceId must not use the reserved Windows device name '" + stem + "'",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        return true;
    }

    private static bool ValidateDisplayName(string? name, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "displayName must be 1 to 128 characters",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        if (HasControlCharacter(name))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "displayName must not contain control characters",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        return true;
    }

    private static bool ValidateCreatedBy(string? createdBy, List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(createdBy) || createdBy.Length > 128 || HasControlCharacter(createdBy))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "createdBy must be 1 to 128 characters without control characters",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return false;
        }
        return true;
    }

    /// <summary>
    /// Validate a stored game reference. The workspace only stores these paths: it checks lexical
    /// absolute-ness and reparse points, and reports a missing target as "unverified". It never scans a
    /// Steam library, never resolves Data.win and never creates a cache.
    /// </summary>
    private static bool ValidateGameReference(NtlmodWorkspaceGameReference? game,
        List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (game is null) return true;
        var ok = true;
        if (!string.Equals(game.Kind, "steam", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(game.Kind, "custom", StringComparison.OrdinalIgnoreCase))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.MetadataInvalid, NtlmodWorkspaceSeverity.Error,
                "game.kind must be \"steam\" or \"custom\", got \"" + game.Kind + "\"",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            ok = false;
        }
        if (!ValidateReferencePath(game.GameRoot, "game.gameRoot", wantDirectory: true, diagnostics)) ok = false;
        if (!ValidateReferencePath(game.DataWin, "game.dataWin", wantDirectory: false, diagnostics)) ok = false;
        return ok;
    }

    private static bool ValidateReferencePath(string? path, string label, bool wantDirectory,
        List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        if (path is null) return true;
        if (path.Trim().Length == 0)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                label + " must not be empty");
            return false;
        }
        if (HasControlCharacter(path))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                label + " must not contain control characters");
            return false;
        }
        if (!Path.IsPathFullyQualified(path))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                label + " must be an absolute path; the workspace stores game references and never resolves them: " + path);
            return false;
        }
        foreach (var segment in path.Split('/', '\\'))
        {
            if (!string.Equals(segment, "..", StringComparison.Ordinal)) continue;
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                label + " must not contain a parent-directory segment: " + path);
            return false;
        }
        var last = path[path.Length - 1];
        if (last == '.' || last == ' ' || last == '\t')
        {
            Add(diagnostics, NtlmodWorkspaceCodes.InvalidPath, NtlmodWorkspaceSeverity.Error,
                label + " must not end with a dot, a space or a tab: " + path);
            return false;
        }

        if (!NtlmodArchivePaths.TryGetAttributes(path, out var attributes, out var attributeError))
        {
            if (attributeError is not null)
            {
                Add(diagnostics, NtlmodWorkspaceCodes.GameReferenceUnverified, NtlmodWorkspaceSeverity.Warning,
                    label + " exists but cannot be inspected (" + attributeError + "); stored without verification: " + path);
                return true;
            }
            Add(diagnostics, NtlmodWorkspaceCodes.GameReferenceUnverified, NtlmodWorkspaceSeverity.Warning,
                label + " does not exist; the workspace stores the reference without probing the game: " + path);
            return true;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.ReparsePoint, NtlmodWorkspaceSeverity.Error,
                label + " is a reparse point (junction/symlink) and is never followed: " + path);
            return false;
        }
        if (wantDirectory && !NtlmodArchivePaths.IsDirectory(attributes))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.GameReferenceUnverified, NtlmodWorkspaceSeverity.Warning,
                label + " exists but is not a directory; stored without further verification: " + path);
            return true;
        }
        if (!wantDirectory && NtlmodArchivePaths.IsDirectory(attributes))
        {
            Add(diagnostics, NtlmodWorkspaceCodes.GameReferenceUnverified, NtlmodWorkspaceSeverity.Warning,
                label + " exists but is a directory; stored without further verification: " + path);
            return true;
        }
        return true;
    }

    // ------------------------------------------------------------------ serialization / atomic write

    private static string SerializeMetadata(NtlmodWorkspaceMetadata metadata)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = metadata.SchemaVersion,
            ["workspaceId"] = metadata.WorkspaceId,
            ["displayName"] = metadata.DisplayName,
        };
        if (metadata.CreatedBy is { } createdBy) root["createdBy"] = createdBy;
        if (metadata.Game is { } game)
        {
            var node = new JsonObject { ["kind"] = NormalizeGameKind(game.Kind) };
            if (game.GameRoot is { } gameRoot) node["gameRoot"] = gameRoot;
            if (game.DataWin is { } dataWin) node["dataWin"] = dataWin;
            root["game"] = node;
        }
        foreach (var key in metadata.UnknownFields.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (root.ContainsKey(key)) continue;
            root[key] = ParseRawUnknownField(metadata.UnknownFields[key]);
        }

        var json = root.ToJsonString(WriteOptions);
        return json.Replace("\r\n", "\n").Replace('\r', '\n') + "\n";
    }

    private static string NormalizeGameKind(string? kind)
        => string.Equals(kind, "steam", StringComparison.OrdinalIgnoreCase) ? "steam" : "custom";

    /// <summary>Parse a preserved unknown field (raw JSON text) back into a node for writing.</summary>
    private static JsonNode? ParseRawUnknownField(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonNode.Parse(raw);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Not valid JSON text (a caller hand-filled the field): keep it as a JSON string, never fail.
            return JsonValue.Create(raw);
        }
    }

    /// <summary>
    /// Publish workspace.json with a same-directory temporary file that is created exclusively, fully
    /// written, flushed to disk and length-checked, then moved without overwriting the destination.
    /// The temporary file is always removed; a failed removal is reported through <paramref name="cleanupFailed"/>.
    /// </summary>
    private static bool TryPublishMetadataAtomically(string root, string targetPath, string text,
        out string? temporaryPath, out string code, out string message, out bool cleanupFailed)
    {
        code = NtlmodWorkspaceCodes.WriteFailed;
        message = "";
        cleanupFailed = false;
        var candidate = Path.Combine(root,
            NtlmodWorkspaceLayout.TemporaryFilePrefix + Guid.NewGuid().ToString("N") + ".json");
        temporaryPath = null; // no path-only deletion during outer rollback
        using var publication = new WorkspaceCandidate();
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        try
        {
            publication.Write(candidate, bytes);
            var written = new FileInfo(candidate).Length;
            if (written != bytes.Length)
            {
                message = "workspace.json temporary file has " + written.ToString(CultureInfo.InvariantCulture)
                    + " bytes, expected " + bytes.Length.ToString(CultureInfo.InvariantCulture);
                return false;
            }
            if (File.Exists(targetPath))
            {
                code = NtlmodWorkspaceCodes.CreateAlreadyExists;
                message = "workspace.json appeared while creating the workspace; refusing to overwrite it";
                return false;
            }
            publication.Publish(targetPath, replace: false);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (File.Exists(targetPath))
            {
                code = NtlmodWorkspaceCodes.CreateAlreadyExists;
                message = "workspace.json appeared while creating the workspace; refusing to overwrite it";
            }
            else
            {
                message = "workspace.json could not be published: " + Describe(ex);
            }
            return false;
        }
        finally
        {
            try
            {
                publication.Discard();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                cleanupFailed = true;
            }
        }
    }

    /// <summary>
    /// Create one workspace directory and prove ownership: a pre-existing entry is never claimed and a
    /// concurrently created entry is refused instead of being adopted.
    /// </summary>
    private static void CreateRootDirectoryTracked(string path, List<string> created)
    {
        // A deep root needs its missing ancestors first: CreateDirectoryW creates exactly one level and
        // fails with ERROR_PATH_NOT_FOUND otherwise. Every ancestor this call creates is tracked so the
        // rollback removes it again while it is still empty; a pre-existing ancestor is never claimed.
        var missing = new List<string>();
        for (var current = Path.GetDirectoryName(path); !string.IsNullOrEmpty(current);
             current = Path.GetDirectoryName(current))
        {
            if (Directory.Exists(current) || File.Exists(current)) break;
            missing.Add(current);
        }
        for (var i = missing.Count - 1; i >= 0; i--)
            CreateSingleDirectoryTracked(missing[i], created);
        CreateSingleDirectoryTracked(path, created);
    }

    private static void CreateSingleDirectoryTracked(string path, List<string> created)
    {
        if (!TryCreateDirectoryExclusive(path, out var error))
        {
            if (error is null)
            {
                throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateLayoutConflict,
                    "workspace path appeared concurrently while create was running; refusing to claim it: "
                    + path, null);
            }
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateFailed,
                "workspace path could not be created: " + path + ": " + error, null);
        }
        created.Add(path);
        OnDirectoryCreated?.Invoke(path);
    }

    /// <summary>
    /// Ensure one fixed layout entry: when it already exists it must be a plain directory; when it is
    /// missing it is created exclusively and tracked. A reparse point or file is a hard conflict.
    /// </summary>
    private static void EnsureLayoutDirectory(string path, List<string> created)
    {
        var exists = NtlmodArchivePaths.TryGetAttributes(path, out var attributes, out var attributeError);
        if (attributeError is not null)
        {
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.ReadFailed,
                "workspace layout entry cannot be inspected: " + path + ": " + attributeError, null);
        }

        if (exists)
        {
            AssertPlainDirectory(path, attributes);
            return;
        }

        if (!TryCreateDirectoryExclusive(path, out var createError))
        {
            if (createError is not null)
            {
                throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateFailed,
                    "workspace layout directory could not be created: " + path + ": " + createError, null);
            }
            if (!NtlmodArchivePaths.TryGetAttributes(path, out attributes, out attributeError))
            {
                throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateFailed,
                    "workspace layout directory appeared but cannot be inspected: " + path
                    + (attributeError is null ? "" : ": " + attributeError), null);
            }
            AssertPlainDirectory(path, attributes);
            return;
        }

        created.Add(path);
        OnDirectoryCreated?.Invoke(path);
        if (!NtlmodArchivePaths.TryGetAttributes(path, out attributes, out attributeError))
        {
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateFailed,
                "newly created workspace directory cannot be inspected: " + path
                + (attributeError is null ? " (it disappeared)" : ": " + attributeError), null);
        }
        AssertPlainDirectory(path, attributes);
    }

    private static void AssertPlainDirectory(string path, FileAttributes attributes)
    {
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateLayoutConflict,
                "workspace layout entry is a reparse point; create refuses to write through it: " + path, null);
        }
        if (!NtlmodArchivePaths.IsDirectory(attributes))
        {
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.CreateLayoutConflict,
                "workspace layout entry is a file, not a directory: " + path, null);
        }
    }

    /// <summary>Re-check the root between steps: it must still be a plain directory.</summary>
    private static void VerifyRootDirectory(string normalizedRoot)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(normalizedRoot, out var attributes, out var error))
        {
            if (error is null)
            {
                throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.RootMissing,
                    "workspace root disappeared while it was being created: " + normalizedRoot, null);
            }
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.ReadFailed,
                "workspace root cannot be inspected: " + normalizedRoot + ": " + error, null);
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.RootReparse,
                "workspace root was replaced by a reparse point during create: " + normalizedRoot, null);
        }
        if (!NtlmodArchivePaths.IsDirectory(attributes))
        {
            throw new WorkspaceCreateStepException(NtlmodWorkspaceCodes.RootNotDirectory,
                "workspace root was replaced by a non-directory during create: " + normalizedRoot, null);
        }
    }

    /// <summary>
    /// Create a directory and report whether this call owns it. Windows uses CreateDirectoryW because
    /// only the native result distinguishes "created" from "already existed" without a check-then-use
    /// window. Other platforms fall back to a pre-check plus Directory.CreateDirectory, which cannot
    /// prove exclusive creation; that weaker guarantee is documented and never claimed as exclusive.
    /// </summary>
    internal static bool TryCreateDirectoryExclusive(string path, out string? error)
    {
        error = null;
        if (OperatingSystem.IsWindows())
        {
            if (CreateDirectoryWindows(path, IntPtr.Zero)) return true;
            var win32 = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            const int ErrorAlreadyExists = 183;
            if (win32 == ErrorAlreadyExists) return false;
            error = new System.ComponentModel.Win32Exception(win32).Message
                + " (win32 " + win32.ToString(CultureInfo.InvariantCulture) + ")";
            return false;
        }

        if (Directory.Exists(path) || File.Exists(path)) return false;
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (IOException) when (Directory.Exists(path) || File.Exists(path))
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        SetLastError = true, EntryPoint = "CreateDirectoryW")]
    private static extern bool CreateDirectoryWindows(string path, IntPtr securityAttributes);

    /// <summary>
    /// Remove only what this call can prove it created: the exact temporary file, workspace.json only when
    /// its digest still matches what this call published, and tracked directories that are still plain and
    /// empty. Anything else is left in place and reported, together with the original failure.
    /// </summary>
    private static void RollbackCreate(List<string> created, string? publishedMetadataPath,
        string? publishedMetadataDigest, string? temporaryPath, string originalFailure,
        List<NtlmodWorkspaceDiagnostic> diagnostics)
    {
        var failures = new List<string>();

        if (publishedMetadataPath is not null)
        {
            try
            {
                if (File.Exists(publishedMetadataPath))
                {
                    var current = publishedMetadataDigest is null
                        ? null
                        : NtlmodArchivePaths.TrySha256Hex(publishedMetadataPath);
                    if (publishedMetadataDigest is not null
                        && string.Equals(current, publishedMetadataDigest, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(publishedMetadataPath);
                    }
                    else
                    {
                        failures.Add("workspace.json was published but its content changed afterwards; left in place: "
                            + publishedMetadataPath);
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Add("workspace.json could not be removed: " + Describe(ex));
            }
        }

        if (temporaryPath is not null)
        {
            try
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Add("temporary file could not be removed: " + temporaryPath + ": " + Describe(ex));
            }
        }

        for (var i = created.Count - 1; i >= 0; i--)
        {
            var path = created[i];
            try
            {
                if (!NtlmodArchivePaths.TryGetAttributes(path, out var attributes, out var error))
                {
                    if (error is not null)
                        failures.Add("created directory cannot be inspected: " + path + ": " + error);
                    continue;
                }
                if (NtlmodArchivePaths.IsReparsePoint(attributes))
                {
                    failures.Add("created directory was replaced by a reparse point; left in place: " + path);
                    continue;
                }
                if (!NtlmodArchivePaths.IsDirectory(attributes))
                {
                    failures.Add("created directory was replaced by a non-directory; left in place: " + path);
                    continue;
                }
                if (Directory.EnumerateFileSystemEntries(path).Any())
                {
                    failures.Add("created directory is no longer empty; left in place: " + path);
                    continue;
                }
                OnBeforeRollbackDirectory?.Invoke(path);
                Directory.Delete(path, recursive: false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Add("created directory could not be removed: " + path + ": " + Describe(ex));
            }
        }

        if (failures.Count > 0)
        {
            Add(diagnostics, NtlmodWorkspaceCodes.CreateRollbackFailed, NtlmodWorkspaceSeverity.Error,
                "create failed and the rollback could not remove every path this call created. original failure: "
                + originalFailure + ". rollback problems: " + string.Join("; ", failures.Take(8))
                + (failures.Count > 8
                    ? "; and " + (failures.Count - 8).ToString(CultureInfo.InvariantCulture) + " more"
                    : ""),
                fatal: true);
        }
    }

    private sealed class WorkspaceCreateStepException : Exception
    {
        public WorkspaceCreateStepException(string code, string message, string? path) : base(message)
        {
            Code = code;
            Path = path;
        }

        public string Code { get; }

        public string? Path { get; }
    }

    // ------------------------------------------------------------------ small helpers

    private sealed class ScannedMod
    {
        public string Name = "";
        public string DirectoryName = "";
        public string RootPath = "";
        public string ManifestPath = "";
        public NtlmodManifest? Manifest;
        public NtlmodManifestReadResult? ManifestResult;
        public bool Ok;
    }

    private static NtlmodWorkspaceOpenResult Result(int exitCode, string? rootPath,
        NtlmodWorkspaceMetadata? metadata, IReadOnlyList<NtlmodWorkspaceMod> mods,
        List<NtlmodWorkspaceDiagnostic> diagnostics, List<string> unknownEntries,
        bool metadataPresent, bool structureValid) => new()
    {
        ExitCode = exitCode,
        RootPath = rootPath,
        Metadata = metadata,
        Mods = mods,
        Diagnostics = diagnostics,
        UnknownTopLevelEntries = unknownEntries,
        MetadataPresent = metadataPresent,
        StructureValid = structureValid,
    };

    private static NtlmodWorkspaceCreateResult CreateFailure(string? rootPath,
        List<NtlmodWorkspaceDiagnostic> diagnostics, bool metadataPresent) => new()
    {
        Created = false,
        AlreadyExisted = diagnostics.Any(d => d.Code == NtlmodWorkspaceCodes.CreateAlreadyExists),
        Open = new NtlmodWorkspaceOpenResult
        {
            ExitCode = 3,
            RootPath = rootPath,
            Mods = Array.Empty<NtlmodWorkspaceMod>(),
            Diagnostics = diagnostics,
            UnknownTopLevelEntries = Array.Empty<string>(),
            MetadataPresent = metadataPresent,
            StructureValid = false,
        },
    };

    private static void Add(List<NtlmodWorkspaceDiagnostic> diagnostics, string code,
        NtlmodWorkspaceSeverity severity, string message, string? path = null, string? modId = null,
        bool fatal = false)
        => diagnostics.Add(new NtlmodWorkspaceDiagnostic
        {
            Code = code,
            Severity = severity,
            Message = message,
            Path = path,
            ModId = modId,
            Fatal = fatal,
        });

    private static bool IsAsciiLetterOrDigit(char c)
        => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

    private static bool HasControlCharacter(string text)
    {
        foreach (var c in text)
        {
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) return true;
        }
        return false;
    }

    private static string Describe(Exception exception) => exception.GetType().Name + ": " + exception.Message;
}
