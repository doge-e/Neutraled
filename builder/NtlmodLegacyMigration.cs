// Neutraled.Builder.NtlmodLegacyMigration - Task141 / P3-R3-B legacy v1 -> Manifest v2 migration candidates.
//
// Scope of this slice:
//   * take an ALREADY READ container (NtlmodContainerResult with ManifestIsLegacy=true) plus the raw
//     bytes/text of its root mod.json, and produce a structured migration plan with a candidate
//     ntlmod.json (UTF-8, no BOM) that is re-validated with the real NtlmodManifestReader;
//   * map only the fields that have a defined v2 destination (id, name, author, version,
//     dependencies, resources) and report everything else as unmapped (kept only in the original
//     mod.json);
//   * never touch the source container, never write unless an explicit target path is supplied and
//     it is neither the source container nor an existing file, never synthesize/sanitize/truncate
//     ids, versions or dependencies.
//
// NOT in this slice (Task142 owns it): rewriting the container, writing a new ntlmod.json entry,
// installing, or launching the game.
//
// Read-only/deterministic properties: the migrator never mutates the container or the legacy bytes;
// the candidate bytes depend only on the input bytes (no timestamps, no absolute paths, no current
// culture), so migrating the same input twice produces identical bytes.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Neutraled.Builder;

/// <summary>Four-state result of a migration pass (B3 of Task141).</summary>
/// <remarks>
/// Appliable = candidate produced and re-validated cleanly; Warning = candidate produced but with
/// advisory diagnostics; Blocked = input decoded but cannot be mapped to a valid v2 manifest, so no
/// candidate is emitted; Failed = the input could not be read/parsed at all (or the source changed
/// while it was being migrated), so no migration was attempted.
/// </remarks>
public enum NtlmodMigrationStatus
{
    Appliable = 0,
    Warning = 1,
    Blocked = 2,
    Failed = 3,
}

public enum NtlmodMigrationSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>Diagnostic layers of the migration pipeline; also used to decide Blocked vs Failed.</summary>
public static class NtlmodMigrationLayers
{
    public const string Container = "container";
    public const string Bytes = "bytes";
    public const string Json = "json";
    public const string Mapping = "mapping";
    public const string Resources = "resources";
    public const string Candidate = "candidate";
    public const string Output = "output";
}

/// <summary>Stable diagnostic codes of the legacy migration (prefix <c>ntlmod-migration-</c>).</summary>
public static class NtlmodMigrationCodes
{
    // Input / container layer (Failures).
    public const string ContainerNull = "ntlmod-migration-container-null";
    public const string ContainerNotOpened = "ntlmod-migration-container-not-opened";
    public const string ContainerRejected = "ntlmod-migration-container-rejected";
    public const string NotLegacyContainer = "ntlmod-migration-not-legacy";
    public const string ManifestEntryMissing = "ntlmod-migration-manifest-entry-missing";
    public const string ManifestEntryUnreadable = "ntlmod-migration-manifest-entry-unreadable";
    public const string LegacyBytesMissing = "ntlmod-migration-legacy-bytes-missing";
    public const string SourceContainerUnreadable = "ntlmod-migration-source-container-unreadable";
    public const string SourceContainerChanged = "ntlmod-migration-source-container-changed";
    public const string SourceContainerHashUnavailable = "ntlmod-migration-source-container-hash-unavailable";

    // Bytes / JSON layer (Failures).
    public const string ManifestEncoding = "ntlmod-migration-manifest-encoding";
    public const string ManifestEmpty = "ntlmod-migration-manifest-empty";
    public const string ManifestJsonMalformed = "ntlmod-migration-manifest-json-malformed";
    public const string ManifestRootNotObject = "ntlmod-migration-manifest-root-not-object";

    // Field mapping layer (Blocks / warnings).
    public const string IdMissing = "ntlmod-migration-id-missing";
    public const string IdNotString = "ntlmod-migration-id-not-string";
    public const string IdEmpty = "ntlmod-migration-id-empty";
    public const string IdAmbiguous = "ntlmod-migration-id-ambiguous";
    public const string NameMissing = "ntlmod-migration-name-missing";
    public const string NameNotString = "ntlmod-migration-name-not-string";
    public const string NameEmpty = "ntlmod-migration-name-empty";
    public const string NameAmbiguous = "ntlmod-migration-name-ambiguous";
    public const string VersionDefaulted = "ntlmod-migration-version-defaulted";
    public const string VersionNotString = "ntlmod-migration-version-not-string";
    public const string VersionEmpty = "ntlmod-migration-version-empty";
    public const string VersionAmbiguous = "ntlmod-migration-version-ambiguous";
    public const string AuthorTypeUnsupported = "ntlmod-migration-author-type-unsupported";
    public const string AuthorEmpty = "ntlmod-migration-author-empty";
    public const string AuthorAmbiguous = "ntlmod-migration-author-ambiguous";
    public const string AuthorPrecedence = "ntlmod-migration-author-precedence";
    public const string AdditionalAuthors = "ntlmod-migration-additional-authors";
    public const string DependenciesTypeUnsupported = "ntlmod-migration-dependencies-type-unsupported";
    public const string DependenciesAmbiguous = "ntlmod-migration-dependencies-ambiguous";
    public const string DependencyNotString = "ntlmod-migration-dependency-not-string";
    public const string DependencyEmptySkipped = "ntlmod-migration-dependency-empty-skipped";
    public const string DependencyNotMigratable = "ntlmod-migration-dependency-not-migratable";
    public const string DependencyVersionMapped = "ntlmod-migration-dependency-version-mapped";
    public const string UnmappedField = "ntlmod-migration-unmapped-field";
    public const string FieldCaseVariant = "ntlmod-migration-field-case-variant";
    public const string ResourcePathInvalid = "ntlmod-migration-resource-path-invalid";

    // Candidate re-validation layer (Blocks / warnings).
    public const string CandidateSchemaViolation = "ntlmod-migration-candidate-schema-violation";
    public const string CandidateSemanticViolation = "ntlmod-migration-candidate-semantic-violation";
    public const string CandidateRejected = "ntlmod-migration-candidate-rejected";
    public const string CandidateWarning = "ntlmod-migration-candidate-warning";

    // Output layer.
    public const string OutputNotAppliable = "ntlmod-migration-output-not-appliable";
    public const string OutputPathInvalid = "ntlmod-migration-output-path-invalid";
    public const string OutputSameAsSource = "ntlmod-migration-output-same-as-source";
    public const string OutputIsDirectory = "ntlmod-migration-output-is-directory";
    public const string OutputExists = "ntlmod-migration-output-exists";
    public const string OutputReparseLink = "ntlmod-migration-output-reparse-link";
    public const string OutputWriteFailed = "ntlmod-migration-output-write-failed";
}

/// <summary>One migration diagnostic. Never contains an absolute host path.</summary>
public sealed class NtlmodMigrationDiagnostic
{
    public required string Code { get; init; }
    public required NtlmodMigrationSeverity Severity { get; init; }
    public required string Layer { get; init; }
    public required string Message { get; init; }

    /// <summary>RFC 6901 pointer into the legacy mod.json when the diagnostic is tied to one node.</summary>
    public string? Pointer { get; init; }

    /// <summary>Container entry the diagnostic is about, when applicable (never an absolute path).</summary>
    public string? Entry { get; init; }

    /// <summary>Legacy field name the diagnostic is about, when applicable.</summary>
    public string? Field { get; init; }

    /// <summary>Underlying v2 diagnostic code, when this diagnostic wraps a re-validation result.</summary>
    public string? DetailCode { get; init; }

    public override string ToString()
        => Code + " [" + Severity + "/" + Layer + "]"
           + (Entry is null ? "" : " (" + Entry + ")")
           + (Field is null ? "" : " '" + Field + "'")
           + (Pointer is null ? "" : " @" + Pointer)
           + ": " + Message;
}

/// <summary>Outcome of <see cref="NtlmodLegacyManifestMigrator.WriteCandidate"/>.</summary>
public sealed class NtlmodMigrationWriteResult
{
    public bool Ok { get; init; }
    public string? Code { get; init; }
    public string? Message { get; init; }

    /// <summary>File name (not the full path) of the target that was written.</summary>
    public string? TargetFileName { get; init; }

    public int ByteLength { get; init; }
}

/// <summary>Structured migration plan: status, candidate bytes, mapped model and diagnostics.</summary>
public sealed class NtlmodMigrationPlan
{
    public NtlmodMigrationStatus Status { get; init; }

    /// <summary>True only for Appliable and Warning plans (a candidate exists and passed re-validation).</summary>
    public bool IsAppliable => Status is NtlmodMigrationStatus.Appliable or NtlmodMigrationStatus.Warning;

    public string StatusText => Status switch
    {
        NtlmodMigrationStatus.Appliable => "appliable",
        NtlmodMigrationStatus.Warning => "warning",
        NtlmodMigrationStatus.Blocked => "blocked",
        _ => "failed",
    };

    /// <summary>UTF-8 candidate ntlmod.json bytes; null unless a re-validated candidate was produced.</summary>
    public byte[]? CandidateBytes { get; init; }

    public string? CandidateText => CandidateBytes is null ? null : Encoding.UTF8.GetString(CandidateBytes);

    public int CandidateByteLength => CandidateBytes?.Length ?? 0;

    /// <summary>The v2 model that was serialized into the candidate (kept even when re-validation blocks it).</summary>
    public NtlmodManifest? Manifest { get; init; }

    /// <summary>Re-validation of the candidate with the real reader (schema + semantics).</summary>
    public NtlmodManifestReadResult? CandidateValidation { get; init; }

    public IReadOnlyList<NtlmodMigrationDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodMigrationDiagnostic>();

    /// <summary>Legacy top-level fields that were preserved only in the original mod.json (document order).</summary>
    public IReadOnlyList<string> UnmappedFields { get; init; } = Array.Empty<string>();

    /// <summary>Normalised v2 resource paths generated from container file entries (Ordinal order).</summary>
    public IReadOnlyList<string> ResourcePaths { get; init; } = Array.Empty<string>();

    /// <summary>Dependency ids written into the candidate (document order).</summary>
    public IReadOnlyList<string> DependencyIds { get; init; } = Array.Empty<string>();

    public string? LegacyManifestSha256 { get; init; }
    public int LegacyManifestByteLength { get; init; }
    public string? LegacyManifestEntryName { get; init; }

    public string? SourceContainerFileName { get; init; }

    /// <summary>Full source path, used only for the same-file write guard; never included in diagnostics.</summary>
    public string? SourceContainerPath { get; init; }

    public string? SourceContainerSha256Before { get; init; }
    public string? SourceContainerSha256After { get; init; }

    /// <summary>True only when both SHA-256 samples exist and are equal.</summary>
    public bool SourceContainerUnchanged
        => SourceContainerSha256Before is not null
           && SourceContainerSha256After is not null
           && string.Equals(SourceContainerSha256Before, SourceContainerSha256After, StringComparison.Ordinal);

    public int ErrorCount => Diagnostics.Count(d => d.Severity == NtlmodMigrationSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == NtlmodMigrationSeverity.Warning);
    public int InfoCount => Diagnostics.Count(d => d.Severity == NtlmodMigrationSeverity.Info);

    public bool HasCode(string code) => Diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));
}

/// <summary>
/// Read-only legacy v1 (root mod.json) to Manifest v2 candidate migrator. Stateless; the only method
/// that writes is <see cref="WriteCandidate"/>, and only to an explicit, fresh target path.
/// </summary>
public static class NtlmodLegacyManifestMigrator
{
    /// <summary>Source label used for candidate re-validation (a constant: no host paths in diagnostics).</summary>
    public const string CandidateSourceLabel = "ntlmod.json (migration candidate)";

    /// <summary>Legacy top-level fields with a defined v2 destination.</summary>
    private static readonly string[] MappedFieldNames = { "id", "name", "author", "authors", "version", "dependencies" };

    /// <summary>
    /// Legacy top-level fields that are known to exist but have no v2 mapping (reported with a
    /// legacy-specific message). Everything else is reported as an unknown unmapped field.
    /// </summary>
    private static readonly HashSet<string> KnownLegacyOnlyFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "chapter", "loadAfter", "loadBefore", "patches", "patchSkip", "findReplace", "objects", "rooms",
        "roomPatches", "codeOverrides", "refSource", "refAssets", "references", "hooks", "chapters",
        "main", "enabled", "api", "ntl_adapt", "kristal_external",
    };

    private static readonly JsonDocumentOptions LegacyJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    /// <summary>
    /// Build a migration plan from an opened legacy container and the raw bytes of its root mod.json.
    /// The container result is only read; the caller keeps ownership of the bytes.
    /// </summary>
    public static NtlmodMigrationPlan FromContainer(NtlmodContainerResult? container, byte[]? legacyManifestBytes, string? sourceLabel = null)
        => Build(container, legacyManifestBytes, null, SafeFileName(sourceLabel), null, null, null, null);

    /// <summary>Same as <see cref="FromContainer"/> for already-decoded text (no SHA-256 of the bytes is possible).</summary>
    public static NtlmodMigrationPlan FromContainerText(NtlmodContainerResult? container, string? legacyManifestText, string? sourceLabel = null)
        => Build(container, null, legacyManifestText, SafeFileName(sourceLabel), null, null, null, null);

    /// <summary>
    /// Open a container file read-only, read its legacy root mod.json entry with the bounded reader,
    /// hash the container before and after, and build the migration plan.
    /// </summary>
    public static NtlmodMigrationPlan FromContainerFile(string? path, NtlmodContainerLimits? limits = null)
    {
        limits ??= NtlmodContainerLimits.Default;

        if (string.IsNullOrWhiteSpace(path))
            return Failure(NtlmodMigrationCodes.ContainerNull, NtlmodMigrationLayers.Container,
                "container path is empty; migration needs an opened, read-only NTLMOD container", null, null);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return Failure(NtlmodMigrationCodes.ContainerNotOpened, NtlmodMigrationLayers.Container,
                "container path is invalid", null, null);
        }

        var fileName = SafeFileName(fullPath);
        if (!File.Exists(fullPath))
            return Failure(NtlmodMigrationCodes.SourceContainerUnreadable, NtlmodMigrationLayers.Container,
                "source container file does not exist; nothing was read or written", fileName, fullPath);

        var shaBefore = TrySha256File(fullPath, out var hashError);
        if (shaBefore is null)
            return Failure(NtlmodMigrationCodes.SourceContainerUnreadable, NtlmodMigrationLayers.Container,
                "source container bytes could not be hashed: " + hashError, fileName, fullPath);

        NtlmodContainerResult container;
        byte[]? legacyBytes = null;
        string? readError = null;
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            container = NtlmodContainerReader.Open(stream, fileName, limits);
            if (container.Opened && container.ManifestIsLegacy && !container.HasFatal && container.ErrorCount == 0)
            {
                var entry = FindLegacyEntry(container);
                if (entry is not null)
                    legacyBytes = NtlmodContainerReader.ReadEntryData(stream, entry, limits.MaxManifestBytes, out readError);
            }
        }
        catch (Exception ex)
        {
            return Failure(NtlmodMigrationCodes.ContainerNotOpened, NtlmodMigrationLayers.Container,
                "container could not be read (" + ex.GetType().Name + ")", fileName, fullPath, shaBefore);
        }

        var shaAfter = TrySha256File(fullPath, out _);
        return Build(container, legacyBytes, null, fileName, fullPath, shaBefore, shaAfter, readError);
    }

    /// <summary>
    /// Write an appliable candidate to an explicit target path with an atomic, no-overwrite publish.
    /// Refuses blocked/failed plans, the source container itself, existing files, directories and
    /// reparse points (symbolic links, junctions, dangling links); never creates directories.
    /// </summary>
    /// <remarks>
    /// Publish protocol: a unique temp file is created next to the target with FileMode.CreateNew,
    /// the complete candidate is written and flushed to disk, the written length is verified, and the
    /// temp file is then renamed with a non-overwriting File.Move (same directory, so the same volume).
    /// A concurrent creator wins: the publish fails and the existing file is never replaced. Any
    /// failure cleans up this call's temp file on a best-effort basis; cleanup errors never mask the
    /// original error and never touch an existing target.
    /// </remarks>
    public static NtlmodMigrationWriteResult WriteCandidate(NtlmodMigrationPlan? plan, string? targetPath)
    {
        if (plan is null || !plan.IsAppliable || plan.CandidateBytes is null || plan.CandidateBytes.Length == 0)
            return WriteFailure(NtlmodMigrationCodes.OutputNotAppliable,
                "no appliable migration candidate is available; nothing was written", null);

        if (string.IsNullOrWhiteSpace(targetPath))
            return WriteFailure(NtlmodMigrationCodes.OutputPathInvalid, "output path is empty; nothing was written", null);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(targetPath);
        }
        catch (Exception)
        {
            return WriteFailure(NtlmodMigrationCodes.OutputPathInvalid, "output path is invalid; nothing was written", null);
        }

        var targetFileName = SafeFileName(fullPath);
        // The public plan holds a mutable byte array. Validate a private snapshot immediately
        // before writing rather than trusting a previous validation of possibly different bytes.
        var candidateBytes = plan.CandidateBytes.ToArray();
        if (candidateBytes.LongLength > NtlmodContainerLimits.Default.MaxManifestBytes ||
            !NtlmodManifestReader.FromBytes(candidateBytes, CandidateSourceLabel).Ok)
            return WriteFailure(NtlmodMigrationCodes.OutputNotAppliable,
                "candidate bytes failed validation before publication", targetFileName);

        // Guard phase: every rejection is side-effect free (no temp file is created yet).
        try
        {
            if (IsReparsePoint(fullPath) || HasReparsePointAncestor(fullPath))
                return WriteFailure(NtlmodMigrationCodes.OutputReparseLink,
                    "refusing to write through a symbolic link, junction or other reparse point; nothing was written", targetFileName);

            if (WorkspaceCoordination.IsProtectedOutput(fullPath))
                return WriteFailure(NtlmodMigrationCodes.OutputPathInvalid,
                    "unsafe or workspace-controlled output", targetFileName);

            if (Directory.Exists(fullPath))
                return WriteFailure(NtlmodMigrationCodes.OutputIsDirectory,
                    "target path is an existing directory; nothing was written", targetFileName);

            if (plan.SourceContainerPath is not null
                && string.Equals(fullPath, plan.SourceContainerPath, StringComparison.OrdinalIgnoreCase))
                return WriteFailure(NtlmodMigrationCodes.OutputSameAsSource,
                    "refusing to write the candidate over the source container; nothing was written", targetFileName);

            if (File.Exists(fullPath))
                return WriteFailure(NtlmodMigrationCodes.OutputExists,
                    "refusing to overwrite an existing file; nothing was written", targetFileName);
        }
        catch (Exception ex)
        {
            return WriteFailure(NtlmodMigrationCodes.OutputWriteFailed,
                "the target path could not be inspected (" + ex.GetType().Name + "); nothing was written", targetFileName);
        }

        var targetDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(targetDirectory))
            return WriteFailure(NtlmodMigrationCodes.OutputPathInvalid,
                "output path has no parent directory; nothing was written", targetFileName);

        // The temp file is a sibling of the target so the rename below stays on one volume and is atomic.
        var tempPath = Path.Combine(targetDirectory,
            "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var published = false;
        var owned = false;
        string? identity = null;
        using var pins = new InstallerPaths();
        try
        {
            if (OperatingSystem.IsWindows()) pins.Pin(targetDirectory);
            using (var stream = NtlmodMigrationIo.CreateNew(tempPath))
            {
                if (OperatingSystem.IsWindows()) identity = InstallerPaths.Identity(stream.SafeFileHandle);
                owned = true;
                stream.Write(candidateBytes, 0, candidateBytes.Length);
                NtlmodMigrationIo.BeforeFlush(stream);
                NtlmodMigrationIo.Flush(stream);
                if (stream.Length != candidateBytes.Length)
                    throw new IOException("the temp file length " + stream.Length.ToString()
                        + " does not match the candidate length " + candidateBytes.Length.ToString());
            }

            if (WorkspaceCoordination.IsProtectedOutput(fullPath))
                throw new IOException("output became protected while writing");
            NtlmodMigrationIo.PublishOwned(tempPath, fullPath, identity, candidateBytes);
            published = true;
            return new NtlmodMigrationWriteResult
            {
                Ok = true,
                TargetFileName = targetFileName,
                ByteLength = candidateBytes.Length,
            };
        }
        catch (Exception ex)
        {
            var code = NtlmodMigrationCodes.OutputWriteFailed;
            var message = "candidate could not be written (" + ex.GetType().Name + "); nothing was published";
            if (!published && File.Exists(fullPath))
            {
                code = NtlmodMigrationCodes.OutputExists;
                message = "the target path was created concurrently while the candidate was being published ("
                    + ex.GetType().Name + "); the existing file was not overwritten";
            }

            return WriteFailure(code, message, targetFileName);
        }
        finally
        {
            if (!published && owned)
            {
                try
                {
                    NtlmodMigrationIo.CleanupOwned(tempPath, identity, candidateBytes);
                }
                catch (Exception)
                {
                    // Best effort: a failing cleanup must never mask the original error.
                }
            }
        }
    }

    /// <summary>Convenience wrapper around <see cref="WriteCandidate"/>.</summary>
    public static bool TryWriteCandidate(NtlmodMigrationPlan? plan, string? targetPath, out string? error)
    {
        var result = WriteCandidate(plan, targetPath);
        error = result.Ok ? null : result.Message;
        return result.Ok;
    }

    /// <summary>
    /// True when the path itself is a reparse point (symbolic link, junction, mount point, or a
    /// dangling link). Attribute probing is the authoritative gate here: <see cref="File.Exists(string)"/>
    /// and <see cref="Directory.Exists(string)"/> both return false for a dangling link, and a dangling
    /// link is exactly the case that must not be silently treated as "the target does not exist".
    /// </summary>
    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception)
        {
            // The path may not exist yet or may be unreachable. Fall through to the link-target probe
            // so a dangling link reported oddly by attribute probing is still rejected.
        }

        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: false) is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// True when any ancestor directory of the full target path is a reparse point. Missing ancestors
    /// are skipped because a missing parent is refused later by temp-file creation: directories are
    /// never created implicitly.
    /// </summary>
    private static bool HasReparsePointAncestor(string fullPath)
    {
        string? directory;
        try
        {
            directory = Path.GetDirectoryName(fullPath);
        }
        catch (Exception)
        {
            return false;
        }

        while (!string.IsNullOrEmpty(directory))
        {
            if (IsReparsePoint(directory))
                return true;

            try
            {
                directory = Path.GetDirectoryName(directory);
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
    }

    private static NtlmodMigrationPlan Build(
        NtlmodContainerResult? container,
        byte[]? legacyBytes,
        string? legacyText,
        string? sourceFileName,
        string? sourcePath,
        string? shaBefore,
        string? shaAfter,
        string? manifestReadError)
    {
        var diagnostics = new List<NtlmodMigrationDiagnostic>();
        var unmappedFields = new List<string>();
        var resourcePaths = new List<string>();
        var dependencyIds = new List<string>();
        var blocked = false;
        var legacySha = legacyBytes is null ? null : Sha256Hex(legacyBytes);
        var legacyLength = legacyBytes?.Length ?? 0;
        string? legacyEntryName = null;

        void Add(string code, NtlmodMigrationSeverity severity, string layer, string message,
            string? pointer = null, string? entry = null, string? field = null, string? detailCode = null)
            => diagnostics.Add(new NtlmodMigrationDiagnostic
            {
                Code = code,
                Severity = severity,
                Layer = layer,
                Message = message,
                Pointer = pointer,
                Entry = entry,
                Field = field,
                DetailCode = detailCode,
            });

        void AddUnmapped(string field)
        {
            foreach (var existing in unmappedFields)
                if (string.Equals(existing, field, StringComparison.OrdinalIgnoreCase))
                    return;
            unmappedFields.Add(field);
        }

        NtlmodMigrationPlan Return(NtlmodManifest? manifest, byte[]? candidateBytes, NtlmodManifestReadResult? validation)
            => new()
            {
                Status = StatusOf(diagnostics),
                CandidateBytes = candidateBytes,
                Manifest = manifest,
                CandidateValidation = validation,
                Diagnostics = diagnostics.ToArray(),
                UnmappedFields = unmappedFields.ToArray(),
                ResourcePaths = resourcePaths.ToArray(),
                DependencyIds = dependencyIds.ToArray(),
                LegacyManifestSha256 = legacySha,
                LegacyManifestByteLength = legacyLength,
                LegacyManifestEntryName = legacyEntryName,
                SourceContainerFileName = sourceFileName,
                SourceContainerPath = sourcePath,
                SourceContainerSha256Before = shaBefore,
                SourceContainerSha256After = shaAfter,
            };

        if (container is null)
        {
            Add(NtlmodMigrationCodes.ContainerNull, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "no container result was supplied; migration needs an opened, read-only NTLMOD container");
            return Return(null, null, null);
        }

        foreach (var diagnostic in container.Diagnostics)
        {
            var severity = diagnostic.Severity switch
            {
                NtlmodContainerSeverity.Error => NtlmodMigrationSeverity.Error,
                NtlmodContainerSeverity.Warning => string.Equals(diagnostic.Code, NtlmodContainerCodes.LegacyModJson, StringComparison.Ordinal)
                    ? NtlmodMigrationSeverity.Info
                    : NtlmodMigrationSeverity.Warning,
                _ => NtlmodMigrationSeverity.Info,
            };
            Add(diagnostic.Code, severity, NtlmodMigrationLayers.Container, diagnostic.Message, entry: diagnostic.Entry);
        }

        if (!container.Opened)
        {
            Add(NtlmodMigrationCodes.ContainerNotOpened, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "the container could not be opened; no migration can be planned");
            return Return(null, null, null);
        }

        if (container.HasFatal || container.ErrorCount > 0)
        {
            Add(NtlmodMigrationCodes.ContainerRejected, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "the container reported " + container.ErrorCount.ToString() + " error(s); refusing to migrate a container that failed the safety checks");
            return Return(null, null, null);
        }

        if (!container.ManifestIsLegacy)
        {
            Add(NtlmodMigrationCodes.NotLegacyContainer, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "the container does not carry a legacy root mod.json (ManifestIsLegacy is false); only legacy v1 containers can be migrated");
            return Return(null, null, null);
        }

        if (shaBefore is not null && shaAfter is not null && !string.Equals(shaBefore, shaAfter, StringComparison.Ordinal))
        {
            Add(NtlmodMigrationCodes.SourceContainerChanged, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "the source container bytes changed while the migration was running (SHA-256 before and after differ); no candidate is produced");
            return Return(null, null, null);
        }

        if (shaBefore is not null && shaAfter is null)
            Add(NtlmodMigrationCodes.SourceContainerHashUnavailable, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Container,
                "the source container SHA-256 could not be sampled after the migration; read-only behaviour could not be re-verified");

        legacyEntryName = container.ManifestEntryName ?? NtlmodManifestFormat.LegacyFileName;
        var manifestEntry = FindLegacyEntry(container);
        if (manifestEntry is null)
        {
            Add(NtlmodMigrationCodes.ManifestEntryMissing, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "the container reports a legacy manifest but no root mod.json file entry is present in its entry list");
            return Return(null, null, null);
        }

        if (manifestReadError is not null)
        {
            Add(NtlmodMigrationCodes.ManifestEntryUnreadable, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Container,
                "the root mod.json entry could not be read by the bounded container reader: " + manifestReadError, entry: legacyEntryName);
            return Return(null, null, null);
        }

        if (legacyText is null)
        {
            if (legacyBytes is null)
            {
                Add(NtlmodMigrationCodes.LegacyBytesMissing, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Bytes,
                    "no legacy mod.json bytes were supplied; the caller must read the root mod.json entry first", entry: legacyEntryName);
                return Return(null, null, null);
            }

            var decoded = ProjectFileReader.Decode(legacyBytes);
            if (!decoded.Ok)
            {
                Add(NtlmodMigrationCodes.ManifestEncoding, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Bytes,
                    "legacy mod.json could not be decoded as UTF-8 (" + (decoded.ErrorCode ?? "unknown") + "): " + (decoded.ErrorMessage ?? "no detail"),
                    entry: legacyEntryName);
                return Return(null, null, null);
            }

            legacyText = decoded.Text ?? string.Empty;
            legacyLength = legacyBytes.Length;
        }
        else
        {
            legacyLength = Encoding.UTF8.GetByteCount(legacyText);
        }

        if (legacyText.Trim().Length == 0)
        {
            Add(NtlmodMigrationCodes.ManifestEmpty, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Bytes,
                "legacy mod.json contains no JSON text", entry: legacyEntryName);
            return Return(null, null, null);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(legacyText, LegacyJsonOptions);
        }
        catch (JsonException ex)
        {
            Add(NtlmodMigrationCodes.ManifestJsonMalformed, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Json,
                "legacy mod.json is not valid JSON: " + ex.Message, entry: legacyEntryName);
            return Return(null, null, null);
        }

        using var documentScope = document;
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            Add(NtlmodMigrationCodes.ManifestRootNotObject, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Json,
                "legacy mod.json root must be a JSON object but is " + KindName(root.ValueKind), entry: legacyEntryName);
            return Return(null, null, null);
        }

        // ---- id -------------------------------------------------------------------------------
        string? id = null;
        var idLookup = FindField(root, "id");
        if (!idLookup.Found)
        {
            Add(NtlmodMigrationCodes.IdMissing, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                "legacy mod.json has no 'id' field; v2 requires an explicit mod id and this migration does not synthesize one");
            blocked = true;
        }
        else if (idLookup.Ambiguity is not null)
        {
            Add(NtlmodMigrationCodes.IdAmbiguous, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                "legacy mod.json declares 'id' more than once (" + idLookup.Ambiguity + "); refusing to pick one", field: "id");
            blocked = true;
        }
        else
        {
            ReportCaseVariant(idLookup, "id", Add);
            if (idLookup.Value.ValueKind != JsonValueKind.String)
            {
                Add(NtlmodMigrationCodes.IdNotString, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                    "legacy 'id' is " + KindName(idLookup.Value.ValueKind) + ", not a string; v2 requires a string id and this migration does not coerce it",
                    field: idLookup.Name);
                blocked = true;
            }
            else
            {
                id = idLookup.Value.GetString();
                if (string.IsNullOrWhiteSpace(id))
                {
                    Add(NtlmodMigrationCodes.IdEmpty, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                        "legacy 'id' is empty or whitespace; v2 requires a non-empty lowercase mod id", field: idLookup.Name);
                    blocked = true;
                    id = null;
                }
            }
        }

        // ---- name -----------------------------------------------------------------------------
        string? name = null;
        var nameLookup = FindField(root, "name");
        if (!nameLookup.Found)
        {
            Add(NtlmodMigrationCodes.NameMissing, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                "legacy mod.json has no 'name' field; v2 requires a display name and this migration does not derive one from the container");
            blocked = true;
        }
        else if (nameLookup.Ambiguity is not null)
        {
            Add(NtlmodMigrationCodes.NameAmbiguous, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                "legacy mod.json declares 'name' more than once (" + nameLookup.Ambiguity + "); refusing to pick one", field: "name");
            blocked = true;
        }
        else
        {
            ReportCaseVariant(nameLookup, "name", Add);
            if (nameLookup.Value.ValueKind != JsonValueKind.String)
            {
                Add(NtlmodMigrationCodes.NameNotString, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                    "legacy 'name' is " + KindName(nameLookup.Value.ValueKind) + ", not a string; v2 requires a string name",
                    field: nameLookup.Name);
                blocked = true;
            }
            else
            {
                name = nameLookup.Value.GetString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    Add(NtlmodMigrationCodes.NameEmpty, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                        "legacy 'name' is empty or whitespace; v2 requires a non-empty display name", field: nameLookup.Name);
                    blocked = true;
                    name = null;
                }
            }
        }

        // ---- version --------------------------------------------------------------------------
        string? version = null;
        var versionLookup = FindField(root, "version");
        if (!versionLookup.Found)
        {
            version = "1.0.0";
            Add(NtlmodMigrationCodes.VersionDefaulted, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                "legacy mod.json has no 'version' field; the legacy reader default '1.0.0' (builder/Mods.cs:308 ModEntry.Version, builder/ModInstall.cs:81) is written explicitly into the candidate");
        }
        else if (versionLookup.Ambiguity is not null)
        {
            Add(NtlmodMigrationCodes.VersionAmbiguous, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                "legacy mod.json declares 'version' more than once (" + versionLookup.Ambiguity + "); refusing to pick one", field: "version");
            blocked = true;
        }
        else
        {
            ReportCaseVariant(versionLookup, "version", Add);
            if (versionLookup.Value.ValueKind != JsonValueKind.String)
            {
                Add(NtlmodMigrationCodes.VersionNotString, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                    "legacy 'version' is " + KindName(versionLookup.Value.ValueKind) + ", not a string; v2 requires a SemVer string and this migration does not coerce it",
                    field: versionLookup.Name);
                blocked = true;
            }
            else
            {
                version = versionLookup.Value.GetString();
                if (string.IsNullOrWhiteSpace(version))
                {
                    Add(NtlmodMigrationCodes.VersionEmpty, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                        "legacy 'version' is empty or whitespace; v2 requires a SemVer string", field: versionLookup.Name);
                    blocked = true;
                    version = null;
                }
            }
        }

        // ---- author (string) / authors[0] (first element) --------------------------------------
        string? authorName = null;
        var authorsLookup = FindField(root, "authors");
        if (authorsLookup.Found)
        {
            ReportCaseVariant(authorsLookup, "authors", Add);
            if (authorsLookup.Ambiguity is not null)
            {
                Add(NtlmodMigrationCodes.AuthorAmbiguous, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                    "legacy 'authors' appears more than once (" + authorsLookup.Ambiguity + "); the migration ignores it instead of picking one",
                    field: "authors");
            }
            else if (authorsLookup.Value.ValueKind != JsonValueKind.Array)
            {
                Add(NtlmodMigrationCodes.AuthorTypeUnsupported, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                    "legacy 'authors' is " + KindName(authorsLookup.Value.ValueKind) + ", not an array; v2 author.name is omitted",
                    field: "authors");
            }
            else
            {
                if (authorsLookup.Value.GetArrayLength() > 1)
                    Add(NtlmodMigrationCodes.AdditionalAuthors, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                        "v2 author.name represents only authors[0]; additional authors remain in the original",
                        field: "authors");
                var first = FirstArrayItem(authorsLookup.Value);
                if (first is null)
                {
                    Add(NtlmodMigrationCodes.AuthorEmpty, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                        "legacy 'authors' is an empty array; v2 author.name is omitted", field: "authors");
                }
                else if (first.Value.ValueKind != JsonValueKind.String)
                {
                    Add(NtlmodMigrationCodes.AuthorTypeUnsupported, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                        "legacy 'authors[0]' is " + KindName(first.Value.ValueKind) + ", not a string; v2 author.name is omitted",
                        field: "authors");
                }
                else
                {
                    var text = first.Value.GetString();
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        Add(NtlmodMigrationCodes.AuthorEmpty, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                            "legacy 'authors[0]' is empty; v2 author.name is omitted", field: "authors");
                    }
                    else
                    {
                        authorName = text;
                    }
                }
            }
        }

        var authorLookup = FindField(root, "author");
        if (authorName is not null && authorLookup.Found)
            Add(NtlmodMigrationCodes.AuthorPrecedence, NtlmodMigrationSeverity.Info, NtlmodMigrationLayers.Mapping,
                "legacy authors[0] takes precedence over author; the alternate value remains in the original",
                field: "author");
        if (authorName is null && authorLookup.Found)
        {
            ReportCaseVariant(authorLookup, "author", Add);
            if (authorLookup.Ambiguity is not null)
            {
                Add(NtlmodMigrationCodes.AuthorAmbiguous, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                    "legacy 'author' appears more than once (" + authorLookup.Ambiguity + "); v2 author.name is omitted", field: "author");
            }
            else if (authorLookup.Value.ValueKind != JsonValueKind.String)
            {
                Add(NtlmodMigrationCodes.AuthorTypeUnsupported, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                    "legacy 'author' is " + KindName(authorLookup.Value.ValueKind) + ", not a string; v2 author.name is omitted",
                    field: authorLookup.Name);
            }
            else
            {
                var text = authorLookup.Value.GetString();
                if (string.IsNullOrWhiteSpace(text))
                {
                    Add(NtlmodMigrationCodes.AuthorEmpty, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                        "legacy 'author' is empty; v2 author.name is omitted", field: authorLookup.Name);
                }
                else
                {
                    authorName = text;
                }
            }
        }

        // ---- dependencies ---------------------------------------------------------------------
        var dependencies = new List<NtlmodDependency>();
        var dependenciesLookup = FindField(root, "dependencies");
        if (dependenciesLookup.Found)
        {
            ReportCaseVariant(dependenciesLookup, "dependencies", Add);
            if (dependenciesLookup.Ambiguity is not null)
            {
                Add(NtlmodMigrationCodes.DependenciesAmbiguous, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                    "legacy mod.json declares 'dependencies' more than once (" + dependenciesLookup.Ambiguity + "); refusing to merge or pick one",
                    field: "dependencies");
                blocked = true;
            }
            else if (dependenciesLookup.Value.ValueKind != JsonValueKind.Array)
            {
                Add(NtlmodMigrationCodes.DependenciesTypeUnsupported, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                    "legacy 'dependencies' is " + KindName(dependenciesLookup.Value.ValueKind) + ", not an array; v2 requires an array of dependency objects and this migration does not coerce it",
                    field: "dependencies");
                blocked = true;
            }
            else
            {
                var index = 0;
                foreach (var item in dependenciesLookup.Value.EnumerateArray())
                {
                    var pointer = "/dependencies/" + index.ToString();
                    index++;
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        Add(NtlmodMigrationCodes.DependencyNotString, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                            "legacy dependency entry is " + KindName(item.ValueKind) + ", not a string; v2 dependency objects need an explicit id",
                            pointer: pointer, field: "dependencies");
                        blocked = true;
                        continue;
                    }

                    var raw = item.GetString() ?? string.Empty;
                    if (raw.Trim().Length == 0)
                    {
                        Add(NtlmodMigrationCodes.DependencyEmptySkipped, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                            "legacy dependency entry is empty; it is ignored exactly like the legacy reader does (builder/Program.cs:3060 skips blank entries)",
                            pointer: pointer, field: "dependencies");
                        continue;
                    }

                    if (!TryMapLegacyDependency(raw, out var dependencyId, out var versionText, out var dependencyError))
                    {
                        Add(NtlmodMigrationCodes.DependencyNotMigratable, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Mapping,
                            "legacy dependency '" + raw + "' cannot be mapped to a v2 dependency without guessing: " + dependencyError,
                            pointer: pointer, field: "dependencies");
                        blocked = true;
                        continue;
                    }

                    dependencyIds.Add(dependencyId!);
                    var dependency = new NtlmodDependency { Id = dependencyId! };
                    if (versionText is not null)
                    {
                        dependency.VersionText = versionText;
                        Add(NtlmodMigrationCodes.DependencyVersionMapped, NtlmodMigrationSeverity.Info, NtlmodMigrationLayers.Mapping,
                            "legacy dependency '" + raw + "' was mapped to the v2 version range '" + versionText + "' (operators are separated from the id exactly like builder/Program.cs:3063-3075 splits them)",
                            pointer: pointer);
                    }
                    dependencies.Add(dependency);
                }
            }
        }

        // ---- unmapped legacy fields ------------------------------------------------------------
        foreach (var property in root.EnumerateObject())
        {
            if (MappedFieldNames.Any(mapped => string.Equals(mapped, property.Name, StringComparison.OrdinalIgnoreCase)))
                continue;

            AddUnmapped(property.Name);
            if (KnownLegacyOnlyFields.Contains(property.Name))
            {
                Add(NtlmodMigrationCodes.UnmappedField, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                    "legacy field '" + property.Name + "' has no v2 destination and was not migrated; it remains only in the original mod.json",
                    field: property.Name);
            }
            else
            {
                Add(NtlmodMigrationCodes.UnmappedField, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                    "unknown legacy field '" + property.Name + "' was not migrated; it remains only in the original mod.json",
                    field: property.Name);
            }
        }

        // ---- resources (container payload entries) ---------------------------------------------
        foreach (var entry in container.Entries)
        {
            if (entry.Kind != NtlmodContainerEntryKind.File)
                continue;
            if (ReferenceEquals(entry, manifestEntry))
                continue;
            if (entry.IsManifest)
                continue;
            if (string.Equals(entry.RawName, legacyEntryName, StringComparison.Ordinal))
                continue;

            if (!NtlmodManifestPathRules.TryNormalize(entry.RawName, out var normalizedPath, out var pathError))
            {
                Add(NtlmodMigrationCodes.ResourcePathInvalid, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Resources,
                    "container entry '" + entry.RawName + "' cannot be used as a v2 resource path: " + (pathError ?? "path rejected"), entry: entry.RawName);
                blocked = true;
                continue;
            }

            resourcePaths.Add(normalizedPath);
        }
        resourcePaths.Sort(StringComparer.Ordinal);

        if (blocked)
            return Return(null, null, null);

        // ---- candidate + re-validation ---------------------------------------------------------
        var manifest = new NtlmodManifest
        {
            ManifestVersion = NtlmodManifestFormat.CurrentVersion,
            Id = id!,
            Name = name!,
            Version = version!,
        };
        if (authorName is not null)
            manifest.Author = new NtlmodManifestAuthor { Name = authorName };
        foreach (var path in resourcePaths)
            manifest.Resources.Add(new NtlmodResourceEntry { Path = path });
        foreach (var dependency in dependencies)
            manifest.Dependencies.Add(dependency);

        byte[]? candidateBytes = NtlmodManifestWriter.SerializeToUtf8Bytes(manifest, indented: true);
        var validation = NtlmodManifestReader.FromBytes(candidateBytes, CandidateSourceLabel);
        if (!validation.Ok)
        {
            foreach (var diagnostic in validation.Diagnostics)
            {
                if (diagnostic.Severity != NtlmodManifestSeverity.Error)
                    continue;
                var code = diagnostic.Layer switch
                {
                    "schema" => NtlmodMigrationCodes.CandidateSchemaViolation,
                    "semantics" => NtlmodMigrationCodes.CandidateSemanticViolation,
                    _ => NtlmodMigrationCodes.CandidateRejected,
                };
                Add(code, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Candidate,
                    "candidate ntlmod.json failed v2 validation (" + diagnostic.Code + "): " + diagnostic.Message,
                    diagnostic.Pointer, detailCode: diagnostic.Code);
            }

            if (!diagnostics.Any(d => d.Layer == NtlmodMigrationLayers.Candidate && d.Severity == NtlmodMigrationSeverity.Error))
                Add(NtlmodMigrationCodes.CandidateRejected, NtlmodMigrationSeverity.Error, NtlmodMigrationLayers.Candidate,
                    "candidate ntlmod.json was rejected by v2 validation (exit " + validation.ExitCode.ToString() + ") without a reportable error diagnostic",
                    detailCode: "exit-" + validation.ExitCode.ToString());

            candidateBytes = null;
            return Return(manifest, candidateBytes, validation);
        }

        foreach (var diagnostic in validation.Diagnostics)
        {
            if (diagnostic.Severity != NtlmodManifestSeverity.Warning)
                continue;
            Add(NtlmodMigrationCodes.CandidateWarning, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Candidate,
                "candidate ntlmod.json produced a v2 warning (" + diagnostic.Code + "): " + diagnostic.Message,
                diagnostic.Pointer, detailCode: diagnostic.Code);
        }

        return Return(manifest, candidateBytes, validation);
    }

    private static NtlmodMigrationStatus StatusOf(IReadOnlyList<NtlmodMigrationDiagnostic> diagnostics)
    {
        var hasError = false;
        var hasWarning = false;
        var failed = false;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Severity == NtlmodMigrationSeverity.Error)
            {
                hasError = true;
                if (diagnostic.Layer is NtlmodMigrationLayers.Container or NtlmodMigrationLayers.Bytes or NtlmodMigrationLayers.Json)
                    failed = true;
            }
            else if (diagnostic.Severity == NtlmodMigrationSeverity.Warning)
            {
                hasWarning = true;
            }
        }

        if (!hasError)
            return hasWarning ? NtlmodMigrationStatus.Warning : NtlmodMigrationStatus.Appliable;
        return failed ? NtlmodMigrationStatus.Failed : NtlmodMigrationStatus.Blocked;
    }

    private static NtlmodMigrationPlan Failure(string code, string layer, string message, string? sourceFileName, string? sourcePath, string? shaBefore = null)
    {
        var diagnostics = new List<NtlmodMigrationDiagnostic>
        {
            new() { Code = code, Severity = NtlmodMigrationSeverity.Error, Layer = layer, Message = message },
        };
        return new NtlmodMigrationPlan
        {
            Status = StatusOf(diagnostics),
            Diagnostics = diagnostics,
            SourceContainerFileName = sourceFileName,
            SourceContainerPath = sourcePath,
            SourceContainerSha256Before = shaBefore,
        };
    }

    private static NtlmodMigrationWriteResult WriteFailure(string code, string message, string? targetFileName)
        => new() { Ok = false, Code = code, Message = message, TargetFileName = targetFileName };

    private static bool TryMapLegacyDependency(string raw, out string? id, out string? versionText, out string? error)
    {
        id = null;
        versionText = null;
        error = null;
        var text = raw.Trim();

        string? operation = null;
        var operatorIndex = -1;
        foreach (var candidate in new[] { ">=", "<=", "==", ">", "<" })
        {
            var index = text.IndexOf(candidate, StringComparison.Ordinal);
            if (index <= 0)
                continue;
            operation = candidate;
            operatorIndex = index;
            break;
        }

        if (operation is null)
        {
            if (text.Any(char.IsWhiteSpace))
            {
                error = "the entry has whitespace but no recognized comparison operator (>, <, >=, <=, ==), so the id boundary is ambiguous; the legacy auto-enable path would take the first token but the install path would take the whole string";
                return false;
            }

            id = text;
            return true;
        }

        var idPart = text.Substring(0, operatorIndex).Trim();
        var versionPart = text.Substring(operatorIndex + operation.Length).Trim();
        if (idPart.Length == 0)
        {
            error = "the dependency id before '" + operation + "' is empty";
            return false;
        }

        if (versionPart.Length == 0)
        {
            error = "the version constraint after '" + operation + "' is empty";
            return false;
        }

        if (idPart.Any(char.IsWhiteSpace))
        {
            error = "the dependency id contains whitespace";
            return false;
        }

        if (versionPart.Any(char.IsWhiteSpace))
        {
            error = "multiple version bounds cannot be represented by one v2 dependency version range";
            return false;
        }

        id = idPart;
        versionText = string.Equals(operation, "==", StringComparison.Ordinal) ? versionPart : operation + versionPart;
        return true;
    }

    private static NtlmodContainerEntry? FindLegacyEntry(NtlmodContainerResult container)
    {
        var wanted = container.ManifestEntryName ?? NtlmodManifestFormat.LegacyFileName;
        foreach (var entry in container.Entries)
        {
            if (entry.Kind == NtlmodContainerEntryKind.File && string.Equals(entry.RawName, wanted, StringComparison.Ordinal))
                return entry;
        }

        foreach (var entry in container.Entries)
        {
            if (entry.Kind == NtlmodContainerEntryKind.File && string.Equals(entry.RawName, NtlmodManifestFormat.LegacyFileName, StringComparison.Ordinal))
                return entry;
        }

        return null;
    }

    private static void ReportCaseVariant(FieldLookup lookup, string canonicalName, Action<string, NtlmodMigrationSeverity, string, string, string?, string?, string?, string?> add)
    {
        if (!string.Equals(lookup.Name, canonicalName, StringComparison.Ordinal))
            add(NtlmodMigrationCodes.FieldCaseVariant, NtlmodMigrationSeverity.Warning, NtlmodMigrationLayers.Mapping,
                "legacy field '" + lookup.Name + "' matched '" + canonicalName + "' case-insensitively (legacy readers use case-insensitive names); it was mapped to the v2 field '" + canonicalName + "'",
                null, null, lookup.Name, null);
    }

    private static FieldLookup FindField(JsonElement root, string name)
    {
        var names = new List<string>();
        JsonElement value = default;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            names.Add(property.Name);
            value = property.Value;
        }

        if (names.Count == 0)
            return new FieldLookup { Found = false };

        return new FieldLookup
        {
            Found = true,
            Name = names[0],
            Value = value,
            Ambiguity = names.Count > 1 ? string.Join(", ", names.Select(n => "'" + n + "'")) : null,
        };
    }

    private static JsonElement? FirstArrayItem(JsonElement array)
    {
        foreach (var item in array.EnumerateArray())
            return item;
        return null;
    }

    private static string KindName(JsonValueKind kind) => kind switch
    {
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        JsonValueKind.True => "a boolean",
        JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        _ => "an unsupported JSON value",
    };

    private static string Sha256Hex(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? TrySha256File(string path, out string? error)
    {
        error = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return null;
        }
    }

    private static string? SafeFileName(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return null;
        try
        {
            var name = Path.GetFileName(label);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class FieldLookup
    {
        public bool Found { get; init; }
        public string? Name { get; init; }
        public JsonElement Value { get; init; }
        public string? Ambiguity { get; init; }
    }
}

/// <summary>
/// Replaceable I/O hooks for the atomic candidate publish. The defaults are the real file-system
/// operations; tests replace the delegates to inject create/flush/publish/cleanup failures without
/// changing the production path. The hook contract mirrors the publish protocol in
/// <see cref="NtlmodLegacyManifestMigrator.WriteCandidate"/>.
/// </summary>
internal static class NtlmodMigrationIo
{
    /// <summary>Creates a brand-new temp file; the default uses <see cref="FileMode.CreateNew"/>.</summary>
    internal static Func<string, FileStream> CreateNew = DefaultCreateNew;

    /// <summary>Runs after the candidate bytes are written and before the flush.</summary>
    internal static Action<FileStream> BeforeFlush = DefaultBeforeFlush;

    /// <summary>Flushes the temp stream to disk; the default calls <c>Flush(flushToDisk: true)</c>.</summary>
    internal static Action<FileStream> Flush = DefaultFlush;

    /// <summary>Publishes the temp file to the final path; the default is the non-overwriting <c>File.Move</c>.</summary>
    internal static Action<string, string> Publish = DefaultPublish;

    /// <summary>Best-effort removal of this call's temp artifact on failure.</summary>
    internal static Action<string> Cleanup = DefaultCleanup;

    // Tests replace individual delegates. The production Windows path pins the parent and
    // reopens the actual object to verify its file identity before rename or deletion.
    internal static void PublishOwned(string temporary, string target, string? identity, byte[] bytes)
    {
        if (identity != null && Publish == DefaultPublish)
            InstallerPaths.Rename(temporary, target, false, expected: bytes, sourceId: identity);
        else Publish(temporary, target);
    }

    internal static void CleanupOwned(string path, string? identity, byte[] bytes)
    {
        if (identity != null && Cleanup == DefaultCleanup)
            InstallerPaths.Remove(path, false, sourceId: identity);
        else if (identity != null || NtlmodArchivePaths.TrySha256Hex(path) ==
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant())
            Cleanup(path);
    }

    private static FileStream DefaultCreateNew(string path)
        => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    private static void DefaultBeforeFlush(FileStream stream)
    {
        // No-op in production; keeps the write/flush boundary injectable for tests.
    }

    private static void DefaultFlush(FileStream stream) => stream.Flush(flushToDisk: true);

    private static void DefaultPublish(string tempPath, string targetPath)
        => File.Move(tempPath, targetPath);

    private static void DefaultCleanup(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Best effort only: cleanup must never mask the original write error.
        }
    }
}
