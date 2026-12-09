// Neutraled.Builder.NtlmodManifest - Task137 NTLMOD manifest v2 data model, reader and writer (P3-R1).
//
// Contract status: Proposed - Not Approved - Not Frozen. See docs/contracts/NTLMOD_MANIFEST.md.
//
// Layering (deliberately kept separate, see contract section 3):
//   1. byte -> text   : reuse ProjectFileReader (BOM stripping, strict UTF-8), codes mapped to ntlmod-manifest-*.
//   2. text -> JSON   : reuse JsonText (strict RFC 8259, duplicate-key paths).
//   3. JSON -> schema : NtlmodManifestSchemaValidation (Draft 2020-12, embedded schema, fail-closed).
//   4. JSON -> model  : this file (typed projection only after the schema layer accepted the document).
//   5. model -> rules : NtlmodManifestSemantics (id, semver, ranges, dependencies, resources, conflicts).
//
// The reader never writes files and never repairs input. The writer is deterministic for the same
// in-memory model (fixed key order for known fields; unknown fields at every preserved level are
// sorted by ordinal), but it does not promise byte-identical output for semantically equal inputs
// (whitespace / unknown-field order). Unknown fields at the top level AND inside every known nested
// object are preserved verbatim; they never influence any business decision (see contract section 7).
//
// BCL-only except for JsonSchema.Net usage in NtlmodManifestValidation.cs.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>File names and version constants of the NTLMOD manifest.</summary>
public static class NtlmodManifestFormat
{
    /// <summary>Candidate manifest v2 file name inside an NTLMOD container root.</summary>
    public const string FileName = "ntlmod.json";

    /// <summary>Legacy (v1 era) manifest file name, treated as an input for migration only (Task141).</summary>
    public const string LegacyFileName = "mod.json";

    /// <summary>Manifest format version this reader accepts. Distinct from container version and mod version.</summary>
    public const int CurrentVersion = 2;

    /// <summary>Embedded resource name of the manifest v2 JSON Schema.</summary>
    public const string SchemaResourceName = "Neutraled.Builder.Schemas.ntlmod-manifest.schema.json";

    /// <summary>Top-level fields defined by this contract revision (everything else is preserved as unknown).</summary>
    public static readonly IReadOnlyList<string> KnownTopLevelFields = new[]
    {
        "manifestVersion", "id", "name", "description", "author", "version",
        "compatibility", "resources", "dependencies", "conflicts", "environment", "extra",
    };
}

/// <summary>
/// Known property names of every nested object that the reader projects. Everything else inside such
/// an object is an unknown nested field: preserved verbatim in the model/writer, reported with
/// <see cref="NtlmodManifestCodes.UnknownNestedField"/>, never interpreted (contract section 7).
/// </summary>
public static class NtlmodManifestKnownNestedFields
{
    public static readonly IReadOnlyList<string> Author = new[] { "name", "url", "contact" };
    public static readonly IReadOnlyList<string> Compatibility = new[] { "neutraled", "game" };
    public static readonly IReadOnlyList<string> VersionConstraint = new[] { "min", "max" };
    public static readonly IReadOnlyList<string> GameCompatibility = new[] { "appId", "chapters", "versions" };
    public static readonly IReadOnlyList<string> Resource = new[] { "path", "kind", "optional" };
    public static readonly IReadOnlyList<string> Dependency = new[] { "id", "version", "optional" };
    public static readonly IReadOnlyList<string> Conflict = new[] { "id", "version", "reason" };
    public static readonly IReadOnlyList<string> Environment = new[] { "os", "requiresExternalExecutables", "notes" };
}

/// <summary>Stable diagnostic codes of the NTLMOD manifest pipeline.</summary>
public static class NtlmodManifestCodes
{
    public const string NullText = "ntlmod-manifest-null-text";
    public const string EmptyText = "ntlmod-manifest-empty-text";
    public const string JsonMalformed = "ntlmod-manifest-json-malformed";
    public const string DuplicateKey = "ntlmod-manifest-duplicate-key";
    public const string EncodingInvalid = "ntlmod-manifest-encoding-invalid";
    public const string EmptyFile = "ntlmod-manifest-empty-file";
    public const string IoRead = "ntlmod-manifest-io-read";
    public const string IoLocked = "ntlmod-manifest-io-locked";
    public const string RootNotObject = "ntlmod-manifest-root-not-object";
    public const string VersionMissing = "ntlmod-manifest-version-missing";
    public const string VersionUnsupported = "ntlmod-manifest-version-unsupported";
    public const string SchemaUnavailable = "ntlmod-manifest-schema-unavailable";
    public const string SchemaViolation = "ntlmod-manifest-schema-violation";
    public const string RequiredFieldMissing = "ntlmod-manifest-required-field-missing";
    public const string FieldType = "ntlmod-manifest-field-type";
    public const string IdInvalid = "ntlmod-manifest-id-invalid";
    public const string NameInvalid = "ntlmod-manifest-name-invalid";
    public const string DescriptionInvalid = "ntlmod-manifest-description-invalid";
    public const string AuthorInvalid = "ntlmod-manifest-author-invalid";
    public const string VersionInvalid = "ntlmod-manifest-version-invalid";
    public const string CompatibilityInvalid = "ntlmod-manifest-compatibility-invalid";
    public const string DependencyInvalid = "ntlmod-manifest-dependency-invalid";
    public const string DependencyDuplicate = "ntlmod-manifest-dependency-duplicate";
    public const string DependencySelf = "ntlmod-manifest-dependency-self";
    public const string ConflictInvalid = "ntlmod-manifest-conflict-invalid";
    public const string ConflictDuplicate = "ntlmod-manifest-conflict-duplicate";
    public const string ResourcePathInvalid = "ntlmod-manifest-resource-path-invalid";
    public const string ResourceDuplicate = "ntlmod-manifest-resource-duplicate";
    public const string ResourceKindInvalid = "ntlmod-manifest-resource-kind-invalid";
    public const string EnvironmentInvalid = "ntlmod-manifest-environment-invalid";
    public const string UnknownField = "ntlmod-manifest-unknown-field";

    /// <summary>Unknown property inside a known nested object (author, compatibility, resources, ...).</summary>
    public const string UnknownNestedField = "ntlmod-manifest-unknown-nested-field";
}

public enum NtlmodManifestSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>One diagnostic of the manifest pipeline. English message text is not part of the contract.</summary>
public sealed class NtlmodManifestDiagnostic
{
    public string Code { get; init; } = "";
    public NtlmodManifestSeverity Severity { get; init; }

    /// <summary>text | version | schema | semantics. Useful for reports; not a stable machine API.</summary>
    public string Layer { get; init; } = "semantics";

    public string Message { get; init; } = "";

    /// <summary>RFC 6901 pointer into the manifest document, null when not tied to one node.</summary>
    public string? Pointer { get; init; }

    /// <summary>Only fatal diagnostics force exit code 3 (the document cannot be loaded into the model).</summary>
    public bool Fatal { get; init; }

    public override string ToString() => Code + (Pointer is null ? "" : " @" + Pointer) + ": " + Message;
}

public sealed class NtlmodManifestAuthor
{
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public string? Contact { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

/// <summary>Inclusive min/max constraint used for Neutraled and game compatibility (strings kept for round-trip).</summary>
public sealed class NtlmodVersionConstraint
{
    public string? MinText { get; set; }
    public string? MaxText { get; set; }
    public NtlmodSemVer? Min { get; set; }
    public NtlmodSemVer? Max { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

public sealed class NtlmodGameCompatibility
{
    public int? AppId { get; set; }
    public List<string> Chapters { get; } = new();
    public NtlmodVersionConstraint? Versions { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

public sealed class NtlmodCompatibility
{
    public NtlmodVersionConstraint? Neutraled { get; set; }
    public NtlmodGameCompatibility? Game { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

public sealed class NtlmodResourceEntry
{
    public string Path { get; set; } = "";
    public string? Kind { get; set; }
    public bool Optional { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

public sealed class NtlmodDependency
{
    public string Id { get; set; } = "";
    public string? VersionText { get; set; }
    public NtlmodVersionRange? Range { get; set; }
    public bool Optional { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

public sealed class NtlmodConflict
{
    public string Id { get; set; } = "";
    public string? VersionText { get; set; }
    public NtlmodVersionRange? Range { get; set; }
    public string? Reason { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

public sealed class NtlmodEnvironment
{
    public List<string> Os { get; } = new();
    public bool RequiresExternalExecutables { get; set; }
    public string? Notes { get; set; }

    /// <summary>Unknown properties of this object, preserved verbatim (Ordinal keys; never interpreted).</summary>
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

/// <summary>Typed projection of a manifest that passed the schema layer. Unknown fields are preserved verbatim.</summary>
public sealed class NtlmodManifest
{
    public int ManifestVersion { get; set; } = NtlmodManifestFormat.CurrentVersion;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public NtlmodManifestAuthor? Author { get; set; }
    public string Version { get; set; } = "";
    public NtlmodSemVer? ParsedVersion { get; set; }
    public NtlmodCompatibility? Compatibility { get; set; }
    public List<NtlmodResourceEntry> Resources { get; } = new();
    public List<NtlmodDependency> Dependencies { get; } = new();
    public List<NtlmodConflict> Conflicts { get; } = new();
    public NtlmodEnvironment? Environment { get; set; }
    public JsonObject? Extra { get; set; }
    public Dictionary<string, JsonNode?> UnknownFields { get; } = new(StringComparer.Ordinal);
}

/// <summary>Result of reading and validating a manifest. <see cref="Ok"/> is exactly ExitCode == 0.</summary>
public sealed class NtlmodManifestReadResult
{
    public int ExitCode { get; init; }
    public bool Ok => ExitCode == 0;
    public bool TextParsed { get; init; }
    public bool VersionAccepted { get; init; }
    public bool SchemaAvailable { get; init; }
    public bool SchemaValid { get; init; }
    public bool SemanticsEvaluated { get; init; }
    public NtlmodManifest? Manifest { get; init; }
    public string? SourceLabel { get; init; }
    public int ByteLength { get; init; }
    public IReadOnlyList<NtlmodManifestDiagnostic> Diagnostics { get; init; } = Array.Empty<NtlmodManifestDiagnostic>();

    public int ErrorCount => Diagnostics.Count(d => d.Severity == NtlmodManifestSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == NtlmodManifestSeverity.Warning);
    public int InfoCount => Diagnostics.Count(d => d.Severity == NtlmodManifestSeverity.Info);
}

/// <summary>Stateless manifest reader: bytes/text -> JSON -> schema -> typed model -> semantic rules.</summary>
public static class NtlmodManifestReader
{
    /// <summary>Read a manifest from already-decoded text. Never throws; never writes.</summary>
    public static NtlmodManifestReadResult ReadText(string? text, string? sourceLabel = null)
    {
        var diagnostics = new List<NtlmodManifestDiagnostic>();
        if (text is null)
            return Fatal(diagnostics, NtlmodManifestCodes.NullText, "text", "manifest text is null", null);

        var json = JsonText.Read(text);
        if (!json.Ok || json.Root is null)
        {
            var code = json.ErrorCode switch
            {
                JsonTextErrors.NullText => NtlmodManifestCodes.NullText,
                JsonTextErrors.EmptyText => NtlmodManifestCodes.EmptyText,
                _ => NtlmodManifestCodes.JsonMalformed,
            };
            var message = json.ErrorCode == JsonTextErrors.Syntax
                ? "manifest is not valid JSON at line " + json.ErrorLine.ToString(System.Globalization.CultureInfo.InvariantCulture)
                  + ", column " + json.ErrorColumn.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": " + (json.ErrorMessage ?? "syntax error")
                : (json.ErrorMessage ?? "manifest text is not usable");
            return Fatal(diagnostics, code, "text", message, null);
        }

        if (json.DuplicateKeyPaths.Count > 0)
        {
            foreach (var pointer in json.DuplicateKeyPaths)
            {
                diagnostics.Add(new NtlmodManifestDiagnostic
                {
                    Code = NtlmodManifestCodes.DuplicateKey,
                    Severity = NtlmodManifestSeverity.Error,
                    Layer = "text",
                    Pointer = pointer,
                    Message = "duplicate object key; last value wins in the parser, so the document is rejected as ambiguous",
                    Fatal = true,
                });
            }
            return Result(3, diagnostics, textParsed: true, sourceLabel: sourceLabel, byteLength: -1);
        }

        if (json.Root is not JsonObject root)
            return Fatal(diagnostics, NtlmodManifestCodes.RootNotObject, "text", "manifest root must be a JSON object", null);

        // Manifest format version is handled before the schema on purpose: an unknown version must fail
        // with a version diagnostic, not with an opaque schema violation.
        if (!root.TryGetPropertyValue("manifestVersion", out var versionNode) || versionNode is null)
            return Fatal(diagnostics, NtlmodManifestCodes.VersionMissing, "version", "manifestVersion is required", "/manifestVersion");

        if (!TryReadManifestVersion(versionNode, out _))
        {
            diagnostics.Add(new NtlmodManifestDiagnostic
            {
                Code = NtlmodManifestCodes.VersionUnsupported,
                Severity = NtlmodManifestSeverity.Error,
                Layer = "version",
                Pointer = "/manifestVersion",
                Message = "unsupported manifestVersion " + versionNode.ToJsonString() + "; this reader accepts only the integer " + NtlmodManifestFormat.CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Fatal = true,
            });
            return Result(3, diagnostics, textParsed: true, sourceLabel: sourceLabel, byteLength: -1);
        }

        var validator = NtlmodManifestSchemaValidation.Embedded();
        if (!validator.Available)
        {
            diagnostics.Add(new NtlmodManifestDiagnostic
            {
                Code = NtlmodManifestCodes.SchemaUnavailable,
                Severity = NtlmodManifestSeverity.Error,
                Layer = "schema",
                Message = "embedded manifest schema is unavailable: " + (validator.Error ?? "unknown error"),
                Fatal = true,
            });
            return Result(3, diagnostics, textParsed: true, versionAccepted: true, sourceLabel: sourceLabel, byteLength: -1);
        }

        var evaluation = validator.Validate(root);
        if (evaluation is null)
        {
            diagnostics.Add(new NtlmodManifestDiagnostic
            {
                Code = NtlmodManifestCodes.SchemaUnavailable,
                Severity = NtlmodManifestSeverity.Error,
                Layer = "schema",
                Message = "embedded manifest schema could not evaluate the document",
                Fatal = true,
            });
            return Result(3, diagnostics, textParsed: true, versionAccepted: true, sourceLabel: sourceLabel, byteLength: -1);
        }

        if (!evaluation.IsValid)
        {
            foreach (var issue in evaluation.Issues)
            {
                diagnostics.Add(new NtlmodManifestDiagnostic
                {
                    Code = NtlmodManifestCodes.SchemaViolation,
                    Severity = NtlmodManifestSeverity.Error,
                    Layer = "schema",
                    Pointer = issue.InstanceLocation,
                    Message = (string.IsNullOrEmpty(issue.Keyword) ? "schema" : "schema keyword '" + issue.Keyword + "'") + ": " + issue.Message,
                    Fatal = true,
                });
            }
            return Result(3, diagnostics, textParsed: true, versionAccepted: true, schemaAvailable: true, sourceLabel: sourceLabel, byteLength: -1);
        }

        var manifest = Project(root);
        NtlmodManifestSemantics.Validate(manifest, root, diagnostics);

        var hasFatal = diagnostics.Any(d => d.Fatal);
        var hasError = diagnostics.Any(d => d.Severity == NtlmodManifestSeverity.Error);
        var exitCode = hasFatal ? 3 : hasError ? 2 : 0;
        return new NtlmodManifestReadResult
        {
            ExitCode = exitCode,
            TextParsed = true,
            VersionAccepted = true,
            SchemaAvailable = true,
            SchemaValid = true,
            SemanticsEvaluated = true,
            Manifest = manifest,
            SourceLabel = sourceLabel,
            ByteLength = -1,
            Diagnostics = diagnostics,
        };
    }

    /// <summary>Read a manifest from disk. Bytes are decoded with the Project Model byte layer (strict UTF-8).</summary>
    public static NtlmodManifestReadResult ReadFile(string? path)
    {
        var diagnostics = new List<NtlmodManifestDiagnostic>();
        var read = ProjectFileReader.ReadText(path);
        if (!read.Ok)
        {
            var code = read.ErrorCode switch
            {
                ProjectFileErrorCodes.Encoding => NtlmodManifestCodes.EncodingInvalid,
                ProjectFileErrorCodes.BomOnly => NtlmodManifestCodes.EmptyText,
                ProjectFileErrorCodes.IoLocked => NtlmodManifestCodes.IoLocked,
                _ => NtlmodManifestCodes.IoRead,
            };
            var message = read.ErrorMessage ?? "manifest file could not be read";
            var result = Fatal(diagnostics, code, "text", message, null);
            return new NtlmodManifestReadResult
            {
                ExitCode = result.ExitCode,
                TextParsed = false,
                SourceLabel = path,
                ByteLength = read.ByteLength,
                Diagnostics = result.Diagnostics,
            };
        }

        if (read.WasEmptyFile)
        {
            var result = Fatal(diagnostics, NtlmodManifestCodes.EmptyFile, "text", "manifest file is empty", null);
            return new NtlmodManifestReadResult
            {
                ExitCode = result.ExitCode,
                TextParsed = false,
                SourceLabel = path,
                ByteLength = read.ByteLength,
                Diagnostics = result.Diagnostics,
            };
        }

        var fromText = ReadText(read.Text, path);
        return new NtlmodManifestReadResult
        {
            ExitCode = fromText.ExitCode,
            TextParsed = fromText.TextParsed,
            VersionAccepted = fromText.VersionAccepted,
            SchemaAvailable = fromText.SchemaAvailable,
            SchemaValid = fromText.SchemaValid,
            SemanticsEvaluated = fromText.SemanticsEvaluated,
            Manifest = fromText.Manifest,
            SourceLabel = path,
            ByteLength = read.ByteLength,
            Diagnostics = fromText.Diagnostics,
        };
    }

    /// <summary>Read a manifest from raw bytes. Pure function; never touches the file system.</summary>
    public static NtlmodManifestReadResult FromBytes(byte[]? bytes, string? sourceLabel = null)
    {
        var read = ProjectFileReader.Decode(bytes);
        if (!read.Ok)
        {
            var diagnostics = new List<NtlmodManifestDiagnostic>();
            var code = read.ErrorCode switch
            {
                ProjectFileErrorCodes.Encoding => NtlmodManifestCodes.EncodingInvalid,
                ProjectFileErrorCodes.BomOnly => NtlmodManifestCodes.EmptyText,
                ProjectFileErrorCodes.IoLocked => NtlmodManifestCodes.IoLocked,
                _ => NtlmodManifestCodes.IoRead,
            };
            var result = Fatal(diagnostics, code, "text", read.ErrorMessage ?? "manifest bytes could not be decoded", null);
            return new NtlmodManifestReadResult
            {
                ExitCode = result.ExitCode,
                SourceLabel = sourceLabel,
                ByteLength = bytes?.Length ?? 0,
                Diagnostics = result.Diagnostics,
            };
        }

        var fromText = ReadText(read.Text, sourceLabel);
        return new NtlmodManifestReadResult
        {
            ExitCode = fromText.ExitCode,
            TextParsed = fromText.TextParsed,
            VersionAccepted = fromText.VersionAccepted,
            SchemaAvailable = fromText.SchemaAvailable,
            SchemaValid = fromText.SchemaValid,
            SemanticsEvaluated = fromText.SemanticsEvaluated,
            Manifest = fromText.Manifest,
            SourceLabel = sourceLabel,
            ByteLength = bytes?.Length ?? 0,
            Diagnostics = fromText.Diagnostics,
        };
    }

    private static bool TryReadManifestVersion(JsonNode node, out int version)
    {
        version = 0;
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return false;
        return int.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out version)
            && version == NtlmodManifestFormat.CurrentVersion;
    }

    private static NtlmodManifestReadResult Fatal(
        List<NtlmodManifestDiagnostic> diagnostics, string code, string layer, string message, string? pointer)
    {
        diagnostics.Add(new NtlmodManifestDiagnostic
        {
            Code = code,
            Severity = NtlmodManifestSeverity.Error,
            Layer = layer,
            Message = message,
            Pointer = pointer,
            Fatal = true,
        });
        return Result(3, diagnostics);
    }

    private static NtlmodManifestReadResult Result(
        int exitCode, List<NtlmodManifestDiagnostic> diagnostics, bool textParsed = false,
        bool versionAccepted = false, bool schemaAvailable = false, string? sourceLabel = null, int byteLength = -1)
        => new()
        {
            ExitCode = exitCode,
            TextParsed = textParsed,
            VersionAccepted = versionAccepted,
            SchemaAvailable = schemaAvailable,
            SourceLabel = sourceLabel,
            ByteLength = byteLength,
            Diagnostics = diagnostics,
        };

    private static NtlmodManifest Project(JsonObject root)
    {
        var manifest = new NtlmodManifest
        {
            ManifestVersion = NtlmodManifestFormat.CurrentVersion,
            Id = OptString(root, "id") ?? "",
            Name = OptString(root, "name") ?? "",
            Description = OptString(root, "description"),
            Version = OptString(root, "version") ?? "",
        };

        if (root["author"] is JsonObject author)
        {
            var authorModel = new NtlmodManifestAuthor
            {
                Name = OptString(author, "name") ?? "",
                Url = OptString(author, "url"),
                Contact = OptString(author, "contact"),
            };
            CaptureUnknownFields(author, NtlmodManifestKnownNestedFields.Author, authorModel.UnknownFields);
            manifest.Author = authorModel;
        }

        if (root["compatibility"] is JsonObject compatibility)
        {
            var model = new NtlmodCompatibility();
            if (compatibility["neutraled"] is JsonObject neutraled)
                model.Neutraled = ProjectConstraint(neutraled);
            if (compatibility["game"] is JsonObject game)
            {
                var gameModel = new NtlmodGameCompatibility { AppId = OptInt(game, "appId") };
                if (game["chapters"] is JsonArray chapters)
                    foreach (var chapter in chapters)
                        if (chapter is JsonValue chapterValue && chapterValue.GetValueKind() == JsonValueKind.String)
                            gameModel.Chapters.Add(chapterValue.GetValue<string>());
                if (game["versions"] is JsonObject versions)
                    gameModel.Versions = ProjectConstraint(versions);
                CaptureUnknownFields(game, NtlmodManifestKnownNestedFields.GameCompatibility, gameModel.UnknownFields);
                model.Game = gameModel;
            }
            CaptureUnknownFields(compatibility, NtlmodManifestKnownNestedFields.Compatibility, model.UnknownFields);
            manifest.Compatibility = model;
        }

        if (root["resources"] is JsonArray resources)
        {
            foreach (var item in resources)
            {
                if (item is not JsonObject resource) continue;
                var model = new NtlmodResourceEntry
                {
                    Path = OptString(resource, "path") ?? "",
                    Kind = OptString(resource, "kind"),
                    Optional = OptBool(resource, "optional") ?? false,
                };
                CaptureUnknownFields(resource, NtlmodManifestKnownNestedFields.Resource, model.UnknownFields);
                manifest.Resources.Add(model);
            }
        }

        if (root["dependencies"] is JsonArray dependencies)
        {
            foreach (var item in dependencies)
            {
                if (item is not JsonObject dependency) continue;
                var model = new NtlmodDependency
                {
                    Id = OptString(dependency, "id") ?? "",
                    VersionText = OptString(dependency, "version"),
                    Optional = OptBool(dependency, "optional") ?? false,
                };
                if (model.VersionText is not null && NtlmodVersionRange.TryParse(model.VersionText, out var range, out _))
                    model.Range = range;
                CaptureUnknownFields(dependency, NtlmodManifestKnownNestedFields.Dependency, model.UnknownFields);
                manifest.Dependencies.Add(model);
            }
        }

        if (root["conflicts"] is JsonArray conflicts)
        {
            foreach (var item in conflicts)
            {
                if (item is not JsonObject conflict) continue;
                var model = new NtlmodConflict
                {
                    Id = OptString(conflict, "id") ?? "",
                    VersionText = OptString(conflict, "version"),
                    Reason = OptString(conflict, "reason"),
                };
                if (model.VersionText is not null && NtlmodVersionRange.TryParse(model.VersionText, out var range, out _))
                    model.Range = range;
                CaptureUnknownFields(conflict, NtlmodManifestKnownNestedFields.Conflict, model.UnknownFields);
                manifest.Conflicts.Add(model);
            }
        }

        if (root["environment"] is JsonObject environment)
        {
            var model = new NtlmodEnvironment
            {
                RequiresExternalExecutables = OptBool(environment, "requiresExternalExecutables") ?? false,
                Notes = OptString(environment, "notes"),
            };
            if (environment["os"] is JsonArray os)
                foreach (var entry in os)
                    if (entry is JsonValue osValue && osValue.GetValueKind() == JsonValueKind.String)
                        model.Os.Add(osValue.GetValue<string>());
            CaptureUnknownFields(environment, NtlmodManifestKnownNestedFields.Environment, model.UnknownFields);
            manifest.Environment = model;
        }

        if (root["extra"] is JsonObject extra)
            manifest.Extra = (JsonObject)extra.DeepClone();

        foreach (var pair in root)
        {
            if (NtlmodManifestFormat.KnownTopLevelFields.Contains(pair.Key, StringComparer.Ordinal)) continue;
            manifest.UnknownFields[pair.Key] = pair.Value?.DeepClone();
        }

        return manifest;
    }

    private static NtlmodVersionConstraint ProjectConstraint(JsonObject node)
    {
        var model = new NtlmodVersionConstraint
        {
            MinText = OptString(node, "min"),
            MaxText = OptString(node, "max"),
        };
        if (model.MinText is not null && NtlmodSemVer.TryParse(model.MinText, out var min, out _)) model.Min = min;
        if (model.MaxText is not null && NtlmodSemVer.TryParse(model.MaxText, out var max, out _)) model.Max = max;
        CaptureUnknownFields(node, NtlmodManifestKnownNestedFields.VersionConstraint, model.UnknownFields);
        return model;
    }

    private static void CaptureUnknownFields(JsonObject node, IReadOnlyList<string> known, Dictionary<string, JsonNode?> target)
    {
        foreach (var pair in node)
        {
            if (known.Contains(pair.Key, StringComparer.Ordinal)) continue;
            target[pair.Key] = pair.Value?.DeepClone();
        }
    }

    private static string? OptString(JsonObject node, string name)
        => node[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    private static bool? OptBool(JsonObject node, string name)
        => node[name] is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? value.GetValue<bool>()
            : null;

    private static int? OptInt(JsonObject node, string name)
    {
        if (node[name] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return null;
        return int.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }
}

/// <summary>
/// Deterministic manifest writer. Key order is fixed by the contract; unknown top-level fields are
/// written after the known fields in ordinal order. The writer does NOT validate: callers must run
/// <see cref="NtlmodManifestReader.ReadText"/> on the produced text before handing it to a packer.
/// </summary>
public static class NtlmodManifestWriter
{
    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Serialize a manifest to JSON text (UTF-16 .NET string; no BOM concept at this layer).</summary>
    public static string Serialize(NtlmodManifest manifest, bool indented = true)
    {
        if (manifest is null) throw new ArgumentNullException(nameof(manifest));

        var root = new JsonObject
        {
            ["manifestVersion"] = manifest.ManifestVersion,
            ["id"] = manifest.Id,
            ["name"] = manifest.Name,
        };

        if (manifest.Description is not null) root["description"] = manifest.Description;

        if (manifest.Author is { } author)
        {
            var node = new JsonObject { ["name"] = author.Name };
            if (author.Url is not null) node["url"] = author.Url;
            if (author.Contact is not null) node["contact"] = author.Contact;
            WriteUnknownFields(node, author.UnknownFields, NtlmodManifestKnownNestedFields.Author);
            root["author"] = node;
        }

        root["version"] = string.IsNullOrEmpty(manifest.Version)
            ? manifest.ParsedVersion?.ToString() ?? ""
            : manifest.Version;

        if (manifest.Compatibility is { } compatibility)
        {
            var node = new JsonObject();
            if (BuildConstraint(compatibility.Neutraled) is { } neutraled) node["neutraled"] = neutraled;
            if (compatibility.Game is { } game)
            {
                var gameNode = new JsonObject();
                if (game.AppId.HasValue) gameNode["appId"] = game.AppId.Value;
                if (game.Chapters.Count > 0)
                {
                    var chapters = new JsonArray();
                    foreach (var chapter in game.Chapters) chapters.Add(JsonValue.Create(chapter));
                    gameNode["chapters"] = chapters;
                }
                if (BuildConstraint(game.Versions) is { } versions) gameNode["versions"] = versions;
                WriteUnknownFields(gameNode, game.UnknownFields, NtlmodManifestKnownNestedFields.GameCompatibility);
                node["game"] = gameNode;
            }
            WriteUnknownFields(node, compatibility.UnknownFields, NtlmodManifestKnownNestedFields.Compatibility);
            root["compatibility"] = node;
        }

        if (manifest.Resources.Count > 0)
        {
            var resources = new JsonArray();
            foreach (var resource in manifest.Resources)
            {
                var node = new JsonObject { ["path"] = resource.Path };
                if (resource.Kind is not null) node["kind"] = resource.Kind;
                if (resource.Optional) node["optional"] = true;
                WriteUnknownFields(node, resource.UnknownFields, NtlmodManifestKnownNestedFields.Resource);
                resources.Add(node);
            }
            root["resources"] = resources;
        }

        if (manifest.Dependencies.Count > 0)
        {
            var dependencies = new JsonArray();
            foreach (var dependency in manifest.Dependencies)
            {
                var node = new JsonObject { ["id"] = dependency.Id };
                var version = dependency.VersionText ?? dependency.Range?.Text;
                if (version is not null) node["version"] = version;
                if (dependency.Optional) node["optional"] = true;
                WriteUnknownFields(node, dependency.UnknownFields, NtlmodManifestKnownNestedFields.Dependency);
                dependencies.Add(node);
            }
            root["dependencies"] = dependencies;
        }

        if (manifest.Conflicts.Count > 0)
        {
            var conflicts = new JsonArray();
            foreach (var conflict in manifest.Conflicts)
            {
                var node = new JsonObject { ["id"] = conflict.Id };
                var version = conflict.VersionText ?? conflict.Range?.Text;
                if (version is not null) node["version"] = version;
                if (conflict.Reason is not null) node["reason"] = conflict.Reason;
                WriteUnknownFields(node, conflict.UnknownFields, NtlmodManifestKnownNestedFields.Conflict);
                conflicts.Add(node);
            }
            root["conflicts"] = conflicts;
        }

        if (manifest.Environment is { } environment)
        {
            var node = new JsonObject();
            if (environment.Os.Count > 0)
            {
                var os = new JsonArray();
                foreach (var entry in environment.Os) os.Add(JsonValue.Create(entry));
                node["os"] = os;
            }
            if (environment.RequiresExternalExecutables) node["requiresExternalExecutables"] = true;
            if (environment.Notes is not null) node["notes"] = environment.Notes;
            WriteUnknownFields(node, environment.UnknownFields, NtlmodManifestKnownNestedFields.Environment);
            root["environment"] = node;
        }

        if (manifest.Extra is not null) root["extra"] = manifest.Extra.DeepClone();

        WriteUnknownFields(root, manifest.UnknownFields, NtlmodManifestFormat.KnownTopLevelFields);

        return root.ToJsonString(indented ? IndentedOptions : CompactOptions);
    }

    /// <summary>Serialize to UTF-8 bytes without a byte order mark (the encoding required by the contract).</summary>
    public static byte[] SerializeToUtf8Bytes(NtlmodManifest manifest, bool indented = true)
        => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(Serialize(manifest, indented));

    private static JsonObject? BuildConstraint(NtlmodVersionConstraint? constraint)
    {
        if (constraint is null) return null;
        var node = new JsonObject();
        var min = constraint.MinText ?? constraint.Min?.ToString();
        var max = constraint.MaxText ?? constraint.Max?.ToString();
        if (min is not null) node["min"] = min;
        if (max is not null) node["max"] = max;
        WriteUnknownFields(node, constraint.UnknownFields, NtlmodManifestKnownNestedFields.VersionConstraint);
        return node.Count == 0 ? null : node;
    }

    /// <summary>
    /// Append preserved unknown properties after the known ones, sorted ordinal, without ever
    /// overriding a known property. Values are cloned so a node never gets two parents.
    /// </summary>
    private static void WriteUnknownFields(JsonObject node, Dictionary<string, JsonNode?> unknown, IReadOnlyList<string> known)
    {
        foreach (var key in unknown.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (known.Contains(key, StringComparer.Ordinal)) continue;
            if (node.ContainsKey(key)) continue;
            node[key] = unknown[key]?.DeepClone();
        }
    }
}
