// Neutraled.Builder.NtlmodVersionManager - P3-R6 Workstream C (Task147: workspace / mod version management).
//
// Status: Proposed - Not Approved - Not Frozen.
//
// This file is the *only* place that adds version-management behaviour. It deliberately contains no
// second workspace/metadata parser: every migration result and every written workspace.json is verified
// by the production reader (NtlmodWorkspace.Open). It also never re-implements the manifest pipeline:
// the manifest version inspector delegates to NtlmodManifestReader.ReadFile.
//
// Three different versions exist and MUST NOT be mixed:
//   * Workspace schema version      - NtlmodWorkspaceMetadata.SchemaVersion /
//                                     NtlmodWorkspaceLayout.MetadataSchemaVersion (currently exactly 1).
//   * Manifest container version    - NtlmodManifest.ManifestVersion (int, currently exactly 2) /
//                                     NtlmodManifestFormat.CurrentVersion. This is the "manifestVersion"
//                                     JSON container field, not the mod's own version.
//   * Mod version                   - NtlmodManifest.Version (text) + NtlmodManifest.ParsedVersion
//                                     (strict SemVer 2.0.0). A mod SemVer change NEVER triggers a
//                                     manifest or workspace schema migration.
//
// Naming deviation: the C3 result type is NtlmodWorkspaceMigrationWriteResult instead of the proposed
// NtlmodMigrationWriteResult, because Task141 already owns NtlmodMigrationWriteResult in
// builder/NtlmodLegacyMigration.cs (a different shape) and this task must not modify existing files.
//
// Write-side projection note: NtlmodWorkspace.SerializeMetadata is private in the Task143 service, so the
// canonical text projection below mirrors that exact format (key order, relaxed escaping, LF newlines,
// trailing newline). It is a serializer only; parsing, validation and policy remain the production
// NtlmodWorkspace.Open implementation.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

// ---------------------------------------------------------------------------------------------- diagnostics

/// <summary>Severity of a version-management diagnostic. Mirrors the workspace scale.</summary>
public enum NtlmodVersionSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
    Fatal = 3,
}

/// <summary>One structured version-management diagnostic. Codes are stable strings, never localized.</summary>
public sealed class NtlmodVersionDiagnostic
{
    public string Code { get; init; } = "";
    public NtlmodVersionSeverity Severity { get; init; }
    public string Message { get; init; } = "";

    /// <summary>Workspace-relative path with '/' separators, or null when the diagnostic is not path-scoped.</summary>
    public string? Path { get; init; }

    /// <summary>True when the condition makes the operation unusable.</summary>
    public bool Fatal { get; init; }
}

/// <summary>Stable diagnostic codes of the Task147 version layer.</summary>
public static class NtlmodVersionCodes
{
    // C1: workspace schema version support.
    public const string SchemaSupported = "VER-SCHEMA-SUPPORTED";
    public const string SchemaUnsupported = "VER-SCHEMA-UNSUPPORTED";
    public const string SchemaInvalid = "VER-SCHEMA-INVALID";

    // C2: manifest container schema / mod SemVer.
    public const string ManifestSchemaAccepted = "VER-MANIFEST-SCHEMA-ACCEPTED";
    public const string ManifestSchemaRejected = "VER-MANIFEST-SCHEMA-REJECTED";
    public const string ModVersionInvalid = "VER-MOD-VERSION-INVALID";

    // C1/C3: migration.
    public const string MigrationNoopRejected = "MIG-NOOP-REJECTED";
    public const string MigrationUnsupportedPath = "MIG-UNSUPPORTED-PATH";
    public const string MigrationStepFailed = "MIG-STEP-FAILED";
    public const string MigrationValidationFailed = "MIG-VALIDATION-FAILED";
    public const string MigrationSnapshotFailed = "MIG-SNAPSHOT-FAILED";
    public const string MigrationTargetExists = "MIG-TARGET-EXISTS";
    public const string MigrationTargetReparse = "MIG-TARGET-REPARSE";
    public const string MigrationWriteFailed = "MIG-WRITE-FAILED";
    public const string MigrationCleanupFailed = "MIG-CLEANUP-FAILED";
    public const string MigrationOriginalUnreadable = "MIG-ORIGINAL-UNREADABLE";
    public const string MigrationVerified = "MIG-VERIFIED";

    // Extra structured failures of this layer (the contract says "at least" the codes above).
    public const string MigrationRootInvalid = "MIG-ROOT-INVALID";
    public const string MigrationMetadataInvalid = "MIG-METADATA-INVALID";
}

// ---------------------------------------------------------------------------------------------- C1: schema support

/// <summary>Support classification for one workspace metadata schema version.</summary>
public enum NtlmodSchemaSupport
{
    Supported = 0,
    Unsupported = 1,
    Invalid = 2,
}

/// <summary>Description of the support state for one requested schema version.</summary>
public sealed class NtlmodSchemaDescription
{
    public int Version { get; init; }
    public NtlmodSchemaSupport Support { get; init; }
    public IReadOnlyList<int> SupportedVersions { get; init; } = Array.Empty<int>();
    public IReadOnlyList<NtlmodVersionDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodVersionDiagnostic>();

    /// <summary>Convenience flag; equivalent to Support == NtlmodSchemaSupport.Supported.</summary>
    public bool IsSupported => Support == NtlmodSchemaSupport.Supported;
}

/// <summary>
/// Support range of the workspace metadata schema. This build supports exactly schemaVersion 1; a missing,
/// zero, negative or unknown version is never reported as supported.
/// </summary>
public static class NtlmodWorkspaceSchemaVersion
{
    private static readonly IReadOnlyList<int> SupportedVersionList =
        new[] { NtlmodWorkspaceLayout.MetadataSchemaVersion };

    /// <summary>Every schema version this build understands, ascending.</summary>
    public static IReadOnlyList<int> SupportedVersions => SupportedVersionList;

    public static bool IsSupported(int version) => version == NtlmodWorkspaceLayout.MetadataSchemaVersion;

    /// <summary>Describe the support state of <paramref name="version"/> including the full support list.</summary>
    public static NtlmodSchemaDescription Describe(int version)
    {
        var diagnostics = new List<NtlmodVersionDiagnostic>(1);
        NtlmodSchemaSupport support;
        if (IsSupported(version))
        {
            support = NtlmodSchemaSupport.Supported;
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.SchemaSupported, NtlmodVersionSeverity.Info,
                "workspace schemaVersion " + version + " is supported by this build");
        }
        else if (version <= 0)
        {
            support = NtlmodSchemaSupport.Invalid;
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.SchemaInvalid, NtlmodVersionSeverity.Error,
                "workspace schemaVersion " + version + " is invalid; schemaVersion must be a positive integer");
        }
        else
        {
            support = NtlmodSchemaSupport.Unsupported;
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.SchemaUnsupported, NtlmodVersionSeverity.Error,
                "workspace schemaVersion " + version + " is not supported by this build; supported: " +
                string.Join(", ", SupportedVersionList));
        }

        return new NtlmodSchemaDescription
        {
            Version = version,
            Support = support,
            SupportedVersions = SupportedVersionList,
            Diagnostics = diagnostics,
        };
    }
}

// ---------------------------------------------------------------------------------------------- migration model

/// <summary>Outcome of one migration step. A failed step never mutates the result of the registry call.</summary>
public sealed class NtlmodMigrationStepOutcome
{
    public bool Ok { get; init; }
    public NtlmodWorkspaceMetadata? Metadata { get; init; }
    public string Message { get; init; } = "";

    public static NtlmodMigrationStepOutcome Success(NtlmodWorkspaceMetadata metadata)
        => new() { Ok = true, Metadata = metadata, Message = "" };

    public static NtlmodMigrationStepOutcome Failure(string message)
        => new() { Ok = false, Message = message ?? "" };
}

/// <summary>One registered edge of the migration graph, for example workspace schemaVersion 1 -> 2.</summary>
public sealed class NtlmodMigrationStep
{
    public int From { get; init; }
    public int To { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Pure transformation. The registry passes a deep clone, never the caller's instance.</summary>
    public Func<NtlmodWorkspaceMetadata, NtlmodMigrationStepOutcome>? Apply { get; init; }
}

/// <summary>Result of a registry migration attempt.</summary>
public sealed class NtlmodMigrationResult
{
    public bool Ok { get; init; }
    public int FromVersion { get; init; }
    public int ToVersion { get; init; }
    public IReadOnlyList<string> AppliedSteps { get; init; } = Array.Empty<string>();
    public string? SnapshotText { get; init; }
    public string? SnapshotSha256 { get; init; }
    public string? MigratedText { get; init; }
    public IReadOnlyList<NtlmodVersionDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodVersionDiagnostic>();
}

/// <summary>
/// Instance registry of metadata migration steps. Deliberately not a global mutable static: callers own
/// their registry, which keeps tests and concurrent workspaces independent.
/// </summary>
public sealed class NtlmodMigrationRegistry
{
    private readonly List<NtlmodMigrationStep> _steps = new();

    public IReadOnlyList<NtlmodMigrationStep> Steps => _steps;

    /// <summary>Register one directed edge. Duplicate edges and self-edges are rejected.</summary>
    public void Register(NtlmodMigrationStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Apply is null)
            throw new ArgumentException("migration step must provide an Apply function", nameof(step));
        if (step.From <= 0 || step.To <= 0)
            throw new ArgumentException("migration step versions must be positive integers", nameof(step));
        if (step.From == step.To)
            throw new ArgumentException("migration step must change the schemaVersion", nameof(step));
        if (string.IsNullOrWhiteSpace(step.Name))
            throw new ArgumentException("migration step must have a non-empty name", nameof(step));
        foreach (var existing in _steps)
        {
            if (existing.From == step.From && existing.To == step.To)
                throw new ArgumentException(
                    "a migration step " + step.From + " -> " + step.To + " is already registered", nameof(step));
        }
        _steps.Add(step);
    }

    /// <summary>True when a chain of registered steps leads from <paramref name="fromVersion"/> to <paramref name="toVersion"/>.</summary>
    public bool CanMigrate(int fromVersion, int toVersion)
    {
        if (fromVersion <= 0 || toVersion <= 0) return false;
        if (fromVersion == toVersion) return false;
        return FindPath(fromVersion, toVersion) is not null;
    }

    /// <summary>
    /// Migrate a metadata projection. The source metadata instance is never mutated; every step runs on a
    /// deep clone. The result is only reported Ok after the production workspace reader accepted the text.
    /// </summary>
    public NtlmodMigrationResult Migrate(NtlmodWorkspaceMetadata metadata, int targetVersion)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var diagnostics = new List<NtlmodVersionDiagnostic>();
        var applied = new List<string>();
        var from = metadata.SchemaVersion;

        if (from == targetVersion)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationNoopRejected,
                NtlmodVersionSeverity.Error,
                "source and target workspace schemaVersion are both " + from +
                "; a no-op is not a completed migration", path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, from, targetVersion, applied, null, null, null, diagnostics);
        }

        if (from <= 0 || targetVersion <= 0)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationUnsupportedPath,
                NtlmodVersionSeverity.Error,
                "invalid migration path " + from + " -> " + targetVersion + "; schemaVersions must be positive",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, from, targetVersion, applied, null, null, null, diagnostics);
        }

        var path = FindPath(from, targetVersion);
        if (path is null)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationUnsupportedPath,
                NtlmodVersionSeverity.Error,
                "no registered migration path from workspace schemaVersion " + from + " to " + targetVersion +
                "; registered edges: " + DescribeEdges(),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, from, targetVersion, applied, null, null, null, diagnostics);
        }

        string snapshotText;
        try
        {
            snapshotText = NtlmodVersionMetadataText.Serialize(metadata);
        }
        catch (Exception ex)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationSnapshotFailed,
                NtlmodVersionSeverity.Error,
                "could not snapshot the source metadata before migrating: " + DescribeException(ex),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, from, targetVersion, applied, null, null, null, diagnostics);
        }

        var snapshotSha = NtlmodVersionMetadataText.Sha256Hex(snapshotText);
        var current = NtlmodVersionMetadataText.Clone(metadata);

        foreach (var step in path)
        {
            NtlmodMigrationStepOutcome? outcome;
            try
            {
                outcome = step.Apply!(current);
            }
            catch (Exception ex)
            {
                NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationStepFailed,
                    NtlmodVersionSeverity.Error,
                    "migration step '" + step.Name + "' (" + step.From + " -> " + step.To +
                    ") threw " + DescribeException(ex),
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return Result(false, from, targetVersion, applied, snapshotText, snapshotSha, null, diagnostics);
            }

            if (outcome is null || !outcome.Ok || outcome.Metadata is null)
            {
                var detail = outcome is null ? "returned no outcome"
                    : !outcome.Ok ? "reported failure" : "returned no metadata";
                var message = "migration step '" + step.Name + "' (" + step.From + " -> " + step.To + ") " + detail;
                if (outcome is { Message.Length: > 0 }) message += ": " + outcome.Message;
                NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationStepFailed,
                    NtlmodVersionSeverity.Error, message,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return Result(false, from, targetVersion, applied, snapshotText, snapshotSha, null, diagnostics);
            }

            current = outcome.Metadata;
            applied.Add(step.Name);
        }

        string migratedText;
        try
        {
            migratedText = NtlmodVersionMetadataText.Serialize(current);
        }
        catch (Exception ex)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed,
                NtlmodVersionSeverity.Error,
                "migrated metadata could not be serialized: " + DescribeException(ex),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, from, targetVersion, applied, snapshotText, snapshotSha, null, diagnostics);
        }

        if (!NtlmodVersionWorkspaceProbe.TryValidateExactText(migratedText, current, targetVersion, diagnostics))
        {
            return Result(false, from, targetVersion, applied, snapshotText, snapshotSha, migratedText, diagnostics);
        }

        NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.MigrationVerified,
            NtlmodVersionSeverity.Info,
            "migration " + from + " -> " + targetVersion +
            " verified by the production NtlmodWorkspace.Open reader",
            path: NtlmodWorkspaceLayout.MetadataFileName);
        return Result(true, from, targetVersion, applied, snapshotText, snapshotSha, migratedText, diagnostics);
    }

    private List<NtlmodMigrationStep>? FindPath(int from, int to)
    {
        var visited = new HashSet<int> { from };
        var queue = new Queue<(int Version, List<NtlmodMigrationStep> Path)>();
        queue.Enqueue((from, new List<NtlmodMigrationStep>()));
        while (queue.Count > 0)
        {
            var (version, path) = queue.Dequeue();
            foreach (var step in _steps)
            {
                if (step.From != version) continue;
                var next = new List<NtlmodMigrationStep>(path) { step };
                if (step.To == to) return next;
                if (next.Count > _steps.Count) continue;
                if (visited.Add(step.To)) queue.Enqueue((step.To, next));
            }
        }
        return null;
    }

    private string DescribeEdges()
    {
        if (_steps.Count == 0) return "(none)";
        return string.Join(", ", _steps.OrderBy(s => s.From).ThenBy(s => s.To)
            .Select(s => s.From + "->" + s.To));
    }

    private static string DescribeException(Exception ex) => ex.GetType().Name + ": " + ex.Message;

    private static NtlmodMigrationResult Result(bool ok, int from, int to, List<string> applied,
        string? snapshotText, string? snapshotSha, string? migratedText,
        List<NtlmodVersionDiagnostic> diagnostics)
        => new()
        {
            Ok = ok && !NtlmodVersionMetadataText.HasErrors(diagnostics),
            FromVersion = from,
            ToVersion = to,
            AppliedSteps = applied,
            SnapshotText = snapshotText,
            SnapshotSha256 = snapshotSha,
            MigratedText = migratedText,
            Diagnostics = diagnostics,
        };
}

// ---------------------------------------------------------------------------------------------- C2: manifest versions

/// <summary>
/// Structured view over NtlmodManifestReader output. Container/schema version and mod SemVer are reported
/// as separate fields so they can never be confused.
/// </summary>
public sealed class NtlmodManifestVersionReport
{
    public string Path { get; init; } = "";

    /// <summary>True when the manifest text was read and parsed as JSON (NtlmodManifestReadResult.TextParsed).</summary>
    public bool ReadOk { get; init; }

    /// <summary>Exit code of the production manifest reader: 0 usable, 2 usable with diagnostics, 3 unusable.</summary>
    public int ExitCode { get; init; }

    /// <summary>Manifest container/schema version accepted by this build, or null when the version gate rejected it.</summary>
    public int? ManifestSchemaVersion { get; init; }

    /// <summary>True when the manifestVersion gate accepted the document.</summary>
    public bool SchemaAccepted { get; init; }

    /// <summary>Raw mod version text (NtlmodManifest.Version), empty when no manifest was produced.</summary>
    public string ModVersionText { get; init; } = "";

    /// <summary>Parsed strict SemVer of the mod, or null when absent/invalid.</summary>
    public NtlmodSemVer? ModVersionParsed { get; init; }

    /// <summary>True when the mod's own version is a valid strict SemVer.</summary>
    public bool ModVersionValid { get; init; }

    public int DependenciesCount { get; init; }
    public IReadOnlyList<NtlmodVersionDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodVersionDiagnostic>();
}

/// <summary>
/// Read-only manifest version inspection. The only manifest parser used is the production
/// NtlmodManifestReader.ReadFile; this class maps its structured output, it does not parse JSON itself.
/// Inspecting a manifest never writes anywhere and never triggers any migration.
/// </summary>
public static class NtlmodManifestVersionInspector
{
    public static NtlmodManifestVersionReport Inspect(string manifestPath)
    {
        var path = manifestPath ?? "";
        var diagnostics = new List<NtlmodVersionDiagnostic>();
        if (string.IsNullOrWhiteSpace(path))
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodManifestCodes.IoRead,
                NtlmodVersionSeverity.Fatal, "manifest path is null or empty", fatal: true);
            return new NtlmodManifestVersionReport { Path = path, Diagnostics = diagnostics };
        }

        NtlmodManifestReadResult read;
        try
        {
            read = NtlmodManifestReader.ReadFile(path);
        }
        catch (Exception ex)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodManifestCodes.IoRead,
                NtlmodVersionSeverity.Fatal,
                "manifest reader threw " + ex.GetType().Name + ": " + ex.Message, fatal: true);
            return new NtlmodManifestVersionReport { Path = path, Diagnostics = diagnostics };
        }

        foreach (var diagnostic in read.Diagnostics)
        {
            diagnostics.Add(new NtlmodVersionDiagnostic
            {
                Code = diagnostic.Code,
                Severity = MapSeverity(diagnostic.Severity, diagnostic.Fatal),
                Message = string.IsNullOrEmpty(diagnostic.Pointer)
                    ? diagnostic.Message
                    : diagnostic.Message + " [" + diagnostic.Pointer + "]",
                Path = null,
                Fatal = diagnostic.Fatal,
            });
        }

        var manifest = read.Manifest;
        var accepted = read.VersionAccepted;
        if (accepted)
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.ManifestSchemaAccepted,
                NtlmodVersionSeverity.Info,
                "manifest container schemaVersion " + NtlmodManifestFormat.CurrentVersion + " accepted");
        }
        else
        {
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.ManifestSchemaRejected,
                NtlmodVersionSeverity.Error,
                "manifest container schemaVersion was not accepted by this build (expected " +
                NtlmodManifestFormat.CurrentVersion + ")",
                path: NtlmodWorkspaceLayout.ModManifestFileName, fatal: true);
        }

        if (manifest is not null && manifest.ParsedVersion is null)
        {
            var text = manifest.Version;
            NtlmodVersionMetadataText.Add(diagnostics, NtlmodVersionCodes.ModVersionInvalid,
                NtlmodVersionSeverity.Error,
                string.IsNullOrEmpty(text)
                    ? "mod version is missing"
                    : "mod version '" + text + "' is not a strict SemVer 2.0.0 version",
                path: NtlmodWorkspaceLayout.ModManifestFileName);
        }

        return new NtlmodManifestVersionReport
        {
            Path = path,
            ReadOk = read.TextParsed,
            ExitCode = read.ExitCode,
            ManifestSchemaVersion = accepted
                ? (manifest?.ManifestVersion ?? NtlmodManifestFormat.CurrentVersion)
                : null,
            SchemaAccepted = accepted,
            ModVersionText = manifest?.Version ?? "",
            ModVersionParsed = manifest?.ParsedVersion,
            ModVersionValid = manifest?.ParsedVersion is not null,
            DependenciesCount = manifest?.Dependencies.Count ?? 0,
            Diagnostics = diagnostics,
        };
    }

    private static NtlmodVersionSeverity MapSeverity(NtlmodManifestSeverity severity, bool fatal)
    {
        if (fatal) return NtlmodVersionSeverity.Fatal;
        return severity switch
        {
            NtlmodManifestSeverity.Info => NtlmodVersionSeverity.Info,
            NtlmodManifestSeverity.Warning => NtlmodVersionSeverity.Warning,
            NtlmodManifestSeverity.Error => NtlmodVersionSeverity.Error,
            _ => NtlmodVersionSeverity.Error,
        };
    }
}

// ---------------------------------------------------------------------------------------------- C3: safe writer

/// <summary>Result of writing one workspace.json through NtlmodMigrationWriter.</summary>
public sealed class NtlmodWorkspaceMigrationWriteResult
{
    public bool Ok { get; init; }
    public string TargetPath { get; init; } = "";
    public bool Created { get; init; }

    /// <summary>Lower-case SHA-256 of the pre-existing target, only when overwrite read it first.</summary>
    public string? OriginalSha256 { get; init; }

    /// <summary>Lower-case SHA-256 of the file as it exists after a successful publish.</summary>
    public string? NewSha256 { get; init; }

    public IReadOnlyList<NtlmodVersionDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodVersionDiagnostic>();
}

/// <summary>
/// Atomic writer for workspace.json. The target is always &lt;root&gt;/workspace.json; the root is never
/// created. Publishing uses a same-directory .ntl-tmp-*.json file and a single File.Move. After publishing,
/// the workspace is re-opened with the production reader; a failed verification is reported as a failure,
/// and an overwrite is never silently rolled back.
/// </summary>
public static class NtlmodMigrationWriter
{
    /// <summary>Fault-injection hook called with the temporary file path just before publishing.</summary>
    internal static Action<string>? OnBeforePublish = null;
    internal static Action<string>? OnAfterPublish = null;

    /// <summary>Fault-injection hook called before deleting a leftover temporary file.</summary>
    internal static Action<string>? OnBeforeCleanup = null;

    public static NtlmodWorkspaceMigrationWriteResult Write(string root, NtlmodWorkspaceMetadata metadata, bool overwrite = false)
    {
        var diagnostics = new List<NtlmodVersionDiagnostic>();
        var normalizedRoot = NtlmodWorkspacePaths.NormalizeRoot(root);
        var targetPath = normalizedRoot is null
            ? ""
            : Path.Combine(normalizedRoot, NtlmodWorkspaceLayout.MetadataFileName);

        if (normalizedRoot is null)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationRootInvalid, NtlmodVersionSeverity.Error,
                "workspace root is not a usable absolute path", fatal: true);
            return Result(false, targetPath, false, null, null, diagnostics);
        }

        using var lease = WorkspaceCoordination.TryEnterWrite(normalizedRoot);
        if (lease == null || WorkspaceCoordination.IsProtectedOutput(normalizedRoot))
        {
            Add(diagnostics, lease == null ? "VER-BUSY" : NtlmodVersionCodes.MigrationRootInvalid,
                NtlmodVersionSeverity.Error, "workspace busy or unsafe parent", fatal: true);
            return Result(false, targetPath, false, null, null, diagnostics);
        }
        if (!CheckRoot(normalizedRoot, diagnostics))
            return Result(false, targetPath, false, null, null, diagnostics);

        if (metadata is null)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationMetadataInvalid, NtlmodVersionSeverity.Error,
                "metadata is null", path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, targetPath, false, null, null, diagnostics);
        }

        if (!ValidateMetadataForWrite(metadata, diagnostics))
            return Result(false, targetPath, false, null, null, diagnostics);

        if (!InspectTarget(targetPath, overwrite, diagnostics, out var targetExisted, out var originalSha))
            return Result(false, targetPath, false, originalSha, null, diagnostics);

        string text;
        try
        {
            text = NtlmodVersionMetadataText.Serialize(metadata);
        }
        catch (Exception ex)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationWriteFailed, NtlmodVersionSeverity.Error,
                "metadata could not be serialized: " + ex.GetType().Name + ": " + ex.Message,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return Result(false, targetPath, false, originalSha, null, diagnostics);
        }

        var intendedSha = NtlmodVersionMetadataText.Sha256Hex(text);
        var coreOk = WriteCore(normalizedRoot, targetPath, metadata, text, overwrite, targetExisted, originalSha,
            diagnostics, out var publishedSha);
        return Result(coreOk, targetPath, coreOk && !targetExisted, originalSha,
            coreOk ? (publishedSha ?? intendedSha) : null, diagnostics);
    }

    private static bool CheckRoot(string root, List<NtlmodVersionDiagnostic> diagnostics)
    {
        if (!NtlmodArchivePaths.TryGetAttributes(root, out var attributes, out var error))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationRootInvalid, NtlmodVersionSeverity.Error,
                error is null
                    ? "workspace root does not exist; the writer never creates it"
                    : "workspace root could not be inspected: " + error,
                fatal: true);
            return false;
        }
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationRootInvalid, NtlmodVersionSeverity.Error,
                "workspace root is a reparse point", fatal: true);
            return false;
        }
        if (!NtlmodArchivePaths.IsDirectory(attributes))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationRootInvalid, NtlmodVersionSeverity.Error,
                "workspace root is not a directory", fatal: true);
            return false;
        }
        return true;
    }

    private static bool ValidateMetadataForWrite(NtlmodWorkspaceMetadata metadata,
        List<NtlmodVersionDiagnostic> diagnostics)
    {
        var ok = true;
        if (metadata.SchemaVersion <= 0)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationMetadataInvalid, NtlmodVersionSeverity.Error,
                "metadata schemaVersion " + metadata.SchemaVersion + " is invalid",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            ok = false;
        }
        if (string.IsNullOrEmpty(metadata.WorkspaceId))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationMetadataInvalid, NtlmodVersionSeverity.Error,
                "metadata workspaceId is empty; the writer refuses unverifiable metadata",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            ok = false;
        }
        if (string.IsNullOrEmpty(metadata.DisplayName))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationMetadataInvalid, NtlmodVersionSeverity.Error,
                "metadata displayName is empty; the writer refuses unverifiable metadata",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            ok = false;
        }
        foreach (var pair in metadata.UnknownFields)
        {
            if (string.IsNullOrEmpty(pair.Value)) continue;
            var read = JsonText.Read(pair.Value);
            if (!read.Ok)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationMetadataInvalid, NtlmodVersionSeverity.Error,
                    "preserved unknown field '" + pair.Key + "' is not valid JSON: " + read.ErrorCode,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                ok = false;
            }
        }
        return ok;
    }

    private static bool InspectTarget(string targetPath, bool overwrite,
        List<NtlmodVersionDiagnostic> diagnostics, out bool targetExisted, out string? originalSha)
    {
        targetExisted = false;
        originalSha = null;
        if (!NtlmodArchivePaths.TryGetAttributes(targetPath, out var attributes, out var error))
        {
            if (error is not null)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationWriteFailed, NtlmodVersionSeverity.Error,
                    "target workspace.json could not be inspected: " + error, fatal: true);
                return false;
            }
            targetExisted = false;
            return true;
        }

        targetExisted = true;
        if (NtlmodArchivePaths.IsReparsePoint(attributes))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationTargetReparse, NtlmodVersionSeverity.Error,
                "target workspace.json is a reparse point; refusing to write through it",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        if (NtlmodArchivePaths.IsDirectory(attributes))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationTargetExists, NtlmodVersionSeverity.Error,
                "target workspace.json exists but is a directory",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        if (!overwrite)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationTargetExists, NtlmodVersionSeverity.Error,
                "target workspace.json already exists and overwrite is false",
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        try
        {
            var original = File.ReadAllBytes(targetPath);
            originalSha = NtlmodVersionMetadataText.Sha256Hex(original);
        }
        catch (Exception ex)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationOriginalUnreadable, NtlmodVersionSeverity.Error,
                "existing workspace.json could not be read before overwriting: " + ex.GetType().Name + ": " + ex.Message,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        return true;
    }

    private static bool WriteCore(string root, string targetPath, NtlmodWorkspaceMetadata metadata,
        string text, bool overwrite, bool targetExisted, string? originalSha, List<NtlmodVersionDiagnostic> diagnostics,
        out string? publishedSha)
    {
        publishedSha = null;
        using var publication = new WorkspaceCandidate();
        string? temporaryPath = null;
        try
        {
            temporaryPath = Path.Combine(root,
                NtlmodWorkspaceLayout.TemporaryFilePrefix + Guid.NewGuid().ToString("N") + ".json");

            try
            {
                var bytes = NtlmodVersionMetadataText.Utf8NoBom.GetBytes(text);
                publication.Write(temporaryPath, bytes);
            }
            catch (Exception ex)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationWriteFailed, NtlmodVersionSeverity.Error,
                    "temporary workspace.json could not be written: " + ex.GetType().Name + ": " + ex.Message,
                    fatal: true);
                return false;
            }

            var hook = OnBeforePublish;
            if (hook is not null)
            {
                try
                {
                    hook(temporaryPath);
                }
                catch (Exception ex)
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationWriteFailed, NtlmodVersionSeverity.Error,
                        "before-publish hook failed: " + ex.GetType().Name + ": " + ex.Message,
                        fatal: true);
                    return false;
                }
            }

            // Re-inspect after the hook: a race may have created a target or replaced it with a link.
            if (NtlmodArchivePaths.TryGetAttributes(targetPath, out var targetAttributes, out _))
            {
                if (NtlmodArchivePaths.IsReparsePoint(targetAttributes))
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationTargetReparse, NtlmodVersionSeverity.Error,
                        "target workspace.json became a reparse point before publishing",
                        path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                    return false;
                }
                if (!overwrite)
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationTargetExists, NtlmodVersionSeverity.Error,
                        "target workspace.json appeared before publishing and overwrite is false",
                        path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                    return false;
                }
            }

            try
            {
                if (NtlmodArchivePaths.TrySha256Hex(temporaryPath) != NtlmodVersionMetadataText.Sha256Hex(text)
                    || (targetExisted && (originalSha == null || NtlmodArchivePaths.TrySha256Hex(targetPath) != originalSha)))
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                        "candidate or original changed before publication", fatal: true);
                    return false;
                }
                publication.Publish(targetPath, overwrite && targetExisted);
                temporaryPath = null;
                OnAfterPublish?.Invoke(targetPath);
            }
            catch (IOException ex)
            {
                if (!overwrite && File.Exists(targetPath))
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationTargetExists, NtlmodVersionSeverity.Error,
                        "target workspace.json appeared before publishing and overwrite is false",
                        path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                }
                else
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationWriteFailed, NtlmodVersionSeverity.Error,
                        "publishing workspace.json failed: " + ex.Message,
                        path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                }
                return false;
            }
            catch (Exception ex)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationWriteFailed, NtlmodVersionSeverity.Error,
                    "publishing workspace.json failed: " + ex.GetType().Name + ": " + ex.Message,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }

            publishedSha = NtlmodArchivePaths.TrySha256Hex(targetPath);

            if (!VerifyWritten(root, targetPath, text, metadata, diagnostics))
                return false;

            Add(diagnostics, NtlmodVersionCodes.MigrationVerified, NtlmodVersionSeverity.Info,
                "workspace.json written and verified by the production NtlmodWorkspace.Open reader",
                path: NtlmodWorkspaceLayout.MetadataFileName);
            return true;
        }
        finally
        {
            if (temporaryPath is not null)
                CleanupTemporary(temporaryPath, diagnostics, publication);
        }
    }

    private static bool VerifyWritten(string root, string targetPath, string text,
        NtlmodWorkspaceMetadata metadata, List<NtlmodVersionDiagnostic> diagnostics)
    {
        NtlmodWorkspaceOpenResult open;
        try
        {
            open = NtlmodWorkspace.Open(root);
        }
        catch (Exception ex)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "written workspace could not be re-opened: " + ex.GetType().Name + ": " + ex.Message,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        if (NtlmodWorkspaceSchemaVersion.IsSupported(metadata.SchemaVersion))
        {
            return NtlmodVersionWorkspaceProbe.TryValidateOpenResult(open, metadata, diagnostics);
        }

        if (!NtlmodVersionWorkspaceProbe.IsVersionGate(open))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "written workspace did not show the expected schemaVersion gate: " + DescribeOpen(open),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        Add(diagnostics, NtlmodVersionCodes.SchemaUnsupported, NtlmodVersionSeverity.Warning,
            "schemaVersion " + metadata.SchemaVersion +
            " is not readable by this build's workspace reader; structure was verified through a downgraded probe",
            path: NtlmodWorkspaceLayout.MetadataFileName);
        return NtlmodVersionWorkspaceProbe.TryValidateDowngradedCopy(text, metadata, diagnostics);
    }

    private static void CleanupTemporary(string temporaryPath, List<NtlmodVersionDiagnostic> diagnostics, WorkspaceCandidate publication)
    {
        if (!File.Exists(temporaryPath)) return;
        var hook = OnBeforeCleanup;
        if (hook is not null)
        {
            try
            {
                hook(temporaryPath);
            }
            catch (Exception ex)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationCleanupFailed, NtlmodVersionSeverity.Error,
                    "temporary file cleanup hook failed (" + ex.GetType().Name + ": " + ex.Message +
                    "); file left at '" + temporaryPath + "'", fatal: true);
                return;
            }
        }
        try
        {
            publication.Discard();
        }
        catch (Exception ex)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationCleanupFailed, NtlmodVersionSeverity.Error,
                "temporary file could not be removed (" + ex.GetType().Name + ": " + ex.Message +
                "); file left at '" + temporaryPath + "'", fatal: true);
        }
    }

    private static string DescribeOpen(NtlmodWorkspaceOpenResult open)
        => "exit=" + open.ExitCode + ", metadataPresent=" + open.MetadataPresent +
           ", structureValid=" + open.StructureValid + ", diagnostics=[" +
           string.Join(",", open.Diagnostics.Select(d => d.Code).Distinct()) + "]";

    private static void Add(List<NtlmodVersionDiagnostic> diagnostics, string code,
        NtlmodVersionSeverity severity, string message, string? path = null, bool fatal = false)
        => NtlmodVersionMetadataText.Add(diagnostics, code, severity, message, path, fatal);

    private static NtlmodWorkspaceMigrationWriteResult Result(bool ok, string targetPath, bool created,
        string? originalSha, string? newSha, List<NtlmodVersionDiagnostic> diagnostics)
        => new()
        {
            Ok = ok && !NtlmodVersionMetadataText.HasErrors(diagnostics),
            TargetPath = targetPath,
            Created = created,
            OriginalSha256 = originalSha,
            NewSha256 = newSha,
            Diagnostics = diagnostics,
        };
}

// ---------------------------------------------------------------------------------------------- shared internals

/// <summary>
/// Canonical metadata text projection and small shared helpers. It is a serializer only: the production
/// NtlmodWorkspace.Open remains the single parsing/validation authority.
/// </summary>
internal static class NtlmodVersionMetadataText
{
    internal static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> KnownMetadataKeys = new(StringComparer.Ordinal)
    {
        "schemaVersion", "workspaceId", "displayName", "createdBy", "game",
    };

    internal static void Add(List<NtlmodVersionDiagnostic> diagnostics, string code,
        NtlmodVersionSeverity severity, string message, string? path = null, bool fatal = false)
    {
        diagnostics.Add(new NtlmodVersionDiagnostic
        {
            Code = code,
            Severity = severity,
            Message = message,
            Path = path,
            Fatal = fatal,
        });
    }

    internal static bool HasErrors(List<NtlmodVersionDiagnostic> diagnostics)
        => diagnostics.Any(d => d.Fatal || d.Severity is NtlmodVersionSeverity.Error or NtlmodVersionSeverity.Fatal);

    /// <summary>Mirror of NtlmodWorkspace.SerializeMetadata (private in Task143). Format, not policy.</summary>
    internal static string Serialize(NtlmodWorkspaceMetadata metadata)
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

    internal static NtlmodWorkspaceMetadata Clone(NtlmodWorkspaceMetadata metadata)
    {
        var clone = new NtlmodWorkspaceMetadata
        {
            SchemaVersion = metadata.SchemaVersion,
            WorkspaceId = metadata.WorkspaceId,
            DisplayName = metadata.DisplayName,
            CreatedBy = metadata.CreatedBy,
        };
        if (metadata.Game is { } game)
        {
            clone.Game = new NtlmodWorkspaceGameReference
            {
                Kind = game.Kind,
                GameRoot = game.GameRoot,
                DataWin = game.DataWin,
            };
        }
        foreach (var pair in metadata.UnknownFields) clone.UnknownFields[pair.Key] = pair.Value;
        return clone;
    }

    internal static string NormalizeGameKind(string? kind)
        => string.Equals(kind, "steam", StringComparison.OrdinalIgnoreCase) ? "steam" : "custom";

    internal static JsonNode? ParseRawUnknownField(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonNode.Parse(raw);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return JsonValue.Create(raw);
        }
    }

    internal static string Sha256Hex(string text)
    {
        var bytes = Utf8NoBom.GetBytes(text);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    internal static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Compare every metadata fact except the version itself (used by downgraded probes).</summary>
    internal static bool SameCoreMetadata(NtlmodWorkspaceMetadata expected, NtlmodWorkspaceMetadata actual,
        bool ignoreSchemaVersion, out string? difference)
    {
        difference = null;
        if (!ignoreSchemaVersion && expected.SchemaVersion != actual.SchemaVersion)
        {
            difference = "schemaVersion " + actual.SchemaVersion + " != " + expected.SchemaVersion;
            return false;
        }
        if (!string.Equals(expected.WorkspaceId, actual.WorkspaceId, StringComparison.Ordinal))
        {
            difference = "workspaceId '" + actual.WorkspaceId + "' != '" + expected.WorkspaceId + "'";
            return false;
        }
        if (!string.Equals(expected.DisplayName, actual.DisplayName, StringComparison.Ordinal))
        {
            difference = "displayName '" + actual.DisplayName + "' != '" + expected.DisplayName + "'";
            return false;
        }
        if (!string.Equals(expected.CreatedBy, actual.CreatedBy, StringComparison.Ordinal))
        {
            difference = "createdBy mismatch";
            return false;
        }
        if ((expected.Game is null) != (actual.Game is null))
        {
            difference = "game reference presence mismatch";
            return false;
        }
        if (expected.Game is { } expectedGame && actual.Game is { } actualGame)
        {
            if (!string.Equals(NormalizeGameKind(expectedGame.Kind), NormalizeGameKind(actualGame.Kind),
                    StringComparison.Ordinal))
            {
                difference = "game.kind mismatch";
                return false;
            }
            if (!string.Equals(expectedGame.GameRoot, actualGame.GameRoot, StringComparison.Ordinal))
            {
                difference = "game.gameRoot mismatch";
                return false;
            }
            if (!string.Equals(expectedGame.DataWin, actualGame.DataWin, StringComparison.Ordinal))
            {
                difference = "game.dataWin mismatch";
                return false;
            }
        }

        var expectedKeys = expected.UnknownFields.Keys
            .Where(k => !KnownMetadataKeys.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        var actualKeys = actual.UnknownFields.Keys
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        if (!expectedKeys.SequenceEqual(actualKeys, StringComparer.Ordinal))
        {
            difference = "preserved unknown field set mismatch";
            return false;
        }
        return true;
    }

    /// <summary>Mechanically pin schemaVersion for the downgraded probe; not a validation step.</summary>
    internal static bool TryRewriteSchemaVersion(string text, int version, out string? rewritten,
        out string? error)
    {
        rewritten = null;
        error = null;
        var read = JsonText.Read(text);
        if (!read.Ok)
        {
            error = "text is not valid JSON (" + read.ErrorCode + ")";
            return false;
        }
        if (read.Root is not JsonObject root)
        {
            error = "text is not a JSON object";
            return false;
        }
        root["schemaVersion"] = JsonValue.Create(version);
        var json = root.ToJsonString(WriteOptions);
        rewritten = json.Replace("\r\n", "\n").Replace('\r', '\n') + "\n";
        return true;
    }
}

/// <summary>
/// Verification through the real production reader. The current NtlmodWorkspace.Open only accepts
/// schemaVersion 1, so a target outside that range is verified in two honest steps: the exact text must
/// show only the version gate diagnostics, and a copy whose schemaVersion is mechanically pinned to 1 must
/// pass full structural validation. This is not a claim that a v2 workspace is readable by this build.
/// </summary>
internal static class NtlmodVersionWorkspaceProbe
{
    private const string ProbePrefix = "ntl-version-validate-";

    internal static bool TryValidateExactText(string text, NtlmodWorkspaceMetadata expected, int targetVersion,
        List<NtlmodVersionDiagnostic> diagnostics)
    {
        if (expected.SchemaVersion != targetVersion)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "migrated metadata schemaVersion " + expected.SchemaVersion +
                " does not equal the requested target " + targetVersion,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        var root = Path.Combine(Path.GetTempPath(), ProbePrefix + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProbeWorkspace(root, text);
            var open = NtlmodWorkspace.Open(root);
            if (NtlmodWorkspaceSchemaVersion.IsSupported(targetVersion))
            {
                if (!open.StructureValid)
                {
                    Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                        "production reader rejected the migrated workspace structure: " + Describe(open),
                        path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                    return false;
                }
                if (!TryValidateOpenResult(open, expected, diagnostics)) return false;
                return true;
            }

            if (!IsVersionGate(open))
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "production reader did not show the expected schemaVersion gate for v" + targetVersion +
                    ": " + Describe(open),
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }

            Add(diagnostics, NtlmodVersionCodes.SchemaUnsupported, NtlmodVersionSeverity.Warning,
                "this build's NtlmodWorkspace.Open only reads schemaVersion " +
                NtlmodWorkspaceLayout.MetadataSchemaVersion + "; v" + targetVersion +
                " was verified as a version gate plus a schemaVersion-1 structural probe",
                path: NtlmodWorkspaceLayout.MetadataFileName);

            if (!NtlmodVersionMetadataText.TryRewriteSchemaVersion(text, NtlmodWorkspaceLayout.MetadataSchemaVersion,
                    out var probeText, out var rewriteError))
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded probe text could not be prepared: " + rewriteError,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }

            File.WriteAllText(Path.Combine(root, NtlmodWorkspaceLayout.MetadataFileName), probeText!,
                NtlmodVersionMetadataText.Utf8NoBom);
            var probeOpen = NtlmodWorkspace.Open(root);
            if (!probeOpen.StructureValid || !probeOpen.MetadataPresent || probeOpen.Metadata is null)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded structural probe failed: " + Describe(probeOpen),
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }
            if (probeOpen.Metadata.SchemaVersion != NtlmodWorkspaceLayout.MetadataSchemaVersion)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded structural probe reopened schemaVersion " + probeOpen.Metadata.SchemaVersion,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }
            if (!NtlmodVersionMetadataText.SameCoreMetadata(expected, probeOpen.Metadata, ignoreSchemaVersion: true,
                    out var difference))
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded structural probe metadata differs: " + difference,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "workspace verification could not run: " + ex.GetType().Name + ": " + ex.Message,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        finally
        {
            Cleanup(root, diagnostics);
        }
    }

    internal static bool TryValidateOpenResult(NtlmodWorkspaceOpenResult open,
        NtlmodWorkspaceMetadata expected, List<NtlmodVersionDiagnostic> diagnostics)
    {
        if (!open.MetadataPresent || open.Metadata is null)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "production reader did not produce metadata: " + Describe(open),
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        if (open.Metadata.SchemaVersion != expected.SchemaVersion)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "production reader reopened schemaVersion " + open.Metadata.SchemaVersion +
                " instead of " + expected.SchemaVersion,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        if (!NtlmodVersionMetadataText.SameCoreMetadata(expected, open.Metadata, ignoreSchemaVersion: false,
                out var difference))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "production reader returned different metadata: " + difference,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        return true;
    }

    /// <summary>Verify structure by pinning the text's schemaVersion to 1 in a throw-away workspace.</summary>
    internal static bool TryValidateDowngradedCopy(string text, NtlmodWorkspaceMetadata expected,
        List<NtlmodVersionDiagnostic> diagnostics)
    {
        if (!NtlmodVersionMetadataText.TryRewriteSchemaVersion(text, NtlmodWorkspaceLayout.MetadataSchemaVersion,
                out var probeText, out var rewriteError))
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "downgraded probe text could not be prepared: " + rewriteError,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }

        var root = Path.Combine(Path.GetTempPath(), ProbePrefix + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProbeWorkspace(root, probeText!);
            var open = NtlmodWorkspace.Open(root);
            if (!open.StructureValid || !open.MetadataPresent || open.Metadata is null)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded structural probe failed: " + Describe(open),
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }
            if (open.Metadata.SchemaVersion != NtlmodWorkspaceLayout.MetadataSchemaVersion)
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded structural probe reopened schemaVersion " + open.Metadata.SchemaVersion,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }
            if (!NtlmodVersionMetadataText.SameCoreMetadata(expected, open.Metadata, ignoreSchemaVersion: true,
                    out var difference))
            {
                Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                    "downgraded structural probe metadata differs: " + difference,
                    path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Add(diagnostics, NtlmodVersionCodes.MigrationValidationFailed, NtlmodVersionSeverity.Error,
                "downgraded structural probe could not run: " + ex.GetType().Name + ": " + ex.Message,
                path: NtlmodWorkspaceLayout.MetadataFileName, fatal: true);
            return false;
        }
        finally
        {
            Cleanup(root, diagnostics);
        }
    }

    /// <summary>
    /// True when the reader rejected only the version: metadata is present, the structure is unusable, and
    /// every Error/Fatal diagnostic is the version gate. Unrelated informational diagnostics are tolerated.
    /// </summary>
    internal static bool IsVersionGate(NtlmodWorkspaceOpenResult open)
    {
        if (!open.MetadataPresent || open.StructureValid || open.ExitCode != 3) return false;
        var errors = open.Diagnostics
            .Where(d => d.Severity is NtlmodWorkspaceSeverity.Error or NtlmodWorkspaceSeverity.Fatal)
            .ToArray();
        if (errors.Length == 0) return false;
        if (!errors.Any(d => d.Code == NtlmodWorkspaceCodes.MetadataVersion)) return false;
        return errors.All(d => d.Code == NtlmodWorkspaceCodes.MetadataVersion);
    }

    private static void CreateProbeWorkspace(string root, string metadataText)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, NtlmodWorkspaceLayout.ModsDirectoryName));
        var cache = Path.Combine(root, NtlmodWorkspaceLayout.CacheDirectoryName);
        Directory.CreateDirectory(Path.Combine(cache, NtlmodWorkspaceLayout.CacheSubdirectoryName));
        Directory.CreateDirectory(Path.Combine(cache, NtlmodWorkspaceLayout.TempSubdirectoryName));
        Directory.CreateDirectory(Path.Combine(cache, NtlmodWorkspaceLayout.DiagnosticsSubdirectoryName));
        Directory.CreateDirectory(Path.Combine(root, NtlmodWorkspaceLayout.ReportsDirectoryName));
        File.WriteAllText(Path.Combine(root, NtlmodWorkspaceLayout.MetadataFileName), metadataText,
            NtlmodVersionMetadataText.Utf8NoBom);
    }

    private static void Cleanup(string root, List<NtlmodVersionDiagnostic> diagnostics)
    {
        if (NtlmodArchivePaths.TryDeleteTree(root, out var error)) return;
        Add(diagnostics, NtlmodVersionCodes.MigrationCleanupFailed, NtlmodVersionSeverity.Warning,
            "temporary validation workspace could not be removed: " + (error ?? "unknown error"));
    }

    private static string Describe(NtlmodWorkspaceOpenResult open)
        => "exit=" + open.ExitCode + ", metadataPresent=" + open.MetadataPresent +
           ", structureValid=" + open.StructureValid + ", diagnostics=[" +
           string.Join(",", open.Diagnostics.Select(d => d.Code).Distinct()) + "]";

    private static void Add(List<NtlmodVersionDiagnostic> diagnostics, string code,
        NtlmodVersionSeverity severity, string message, string? path = null, bool fatal = false)
        => NtlmodVersionMetadataText.Add(diagnostics, code, severity, message, path, fatal);
}
