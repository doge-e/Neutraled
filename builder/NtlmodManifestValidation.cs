// Neutraled.Builder.NtlmodManifestValidation - Task138 manifest v2 JSON Schema validator and semantic
// rules (P3-R1).
//
// Status: Proposed - Not Approved - Not Frozen.
//
// Two layers, deliberately separate (contract section 4):
//   schema   : Draft 2020-12, embedded resource, meta-validated at load, fail-closed; violations are
//              fatal and reject the document before any typed projection happens (exit 3).
//   semantics: runs only on a schema-valid document; errors make the manifest unusable but the
//              typed model is still available for diagnostics (exit 2). Warnings never fail a load.
//
// The validator never repairs input, never writes files, and never resolves resource paths against
// the file system: resource paths are checked lexically only (Task139 owns archive access).
//
// Deliberately not decided here: the final unknown-field policy (warning vs error, D-02; nested
// fields stay under M-01), duplicate dependency severity (D-05), and whether the range grammar is
// final (D-04).

using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Neutraled.Builder;

/// <summary>One schema violation. <see cref="InstanceLocation"/> is an RFC 6901 pointer into the manifest.</summary>
public sealed class NtlmodSchemaIssue
{
    public string Keyword { get; init; } = "";
    public string InstanceLocation { get; init; } = "";
    public string Message { get; init; } = "";
}

/// <summary>Outcome of schema evaluation. <see cref="IsValid"/> is false when the document violates the schema.</summary>
public sealed class NtlmodSchemaEvaluation
{
    public bool IsValid { get; init; }
    public IReadOnlyList<NtlmodSchemaIssue> Issues { get; init; } = Array.Empty<NtlmodSchemaIssue>();
}

/// <summary>Upper bounds shared by the schema, the semantics layer and the tests.</summary>
public static class NtlmodManifestLimits
{
    public const int MaxIdLength = 64;
    public const int MaxNameLength = 128;
    public const int MaxDescriptionLength = 4096;
    public const int MaxAuthorUrlLength = 2048;
    public const int MaxAuthorContactLength = 256;
    public const int MaxResources = 5000;
    public const int MaxDependencies = 256;
    public const int MaxConflicts = 256;
    public const int MaxChapters = 64;
    public const int MaxResourcePathLength = 512;
    public const int MaxVersionLength = 128;
    public const int MaxRangeLength = 256;
    public const int MaxReasonLength = 512;
    public const int MaxNotesLength = 512;
    public const int MaxReportedIssues = 50;
}

/// <summary>
/// A loaded or refused Draft 2020-12 schema for the manifest. Created from schema text (embedded
/// resource in production; damaged/illegal strings in tests) and safe to call concurrently.
/// </summary>
public sealed class NtlmodSchemaValidator
{
    private readonly JsonSchema? _schema;

    private NtlmodSchemaValidator(JsonSchema? schema, string? error, string? dialect)
    {
        _schema = schema;
        Available = schema is not null;
        Error = error;
        Dialect = dialect;
    }

    public bool Available { get; }
    public string? Error { get; }
    public string? Dialect { get; }

    /// <summary>Load and meta-validate schema text. Never throws for malformed input.</summary>
    public static NtlmodSchemaValidator FromText(string? schemaText)
    {
        if (string.IsNullOrWhiteSpace(schemaText))
            return Refused("schema text is null or empty");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(schemaText);
        }
        catch (JsonException ex)
        {
            return Refused("schema document is not valid JSON: " + ex.Message);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return Refused("schema document must be a JSON object, got " + document.RootElement.ValueKind.ToString());

            var dialect = document.RootElement.TryGetProperty("$schema", out var dialectElement) && dialectElement.ValueKind == JsonValueKind.String
                ? dialectElement.GetString()
                : null;

            if (dialect is null)
                return Refused("schema does not declare $schema; Draft 2020-12 is required", null);

            if (!IsDraft202012(dialect))
                return Refused("schema declares unsupported dialect " + dialect + "; Draft 2020-12 is required", dialect);

            EvaluationResults meta;
            try
            {
                meta = MetaSchemas.Draft202012.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Refused("meta-schema evaluation failed: " + ex.Message, dialect);
            }

            if (!meta.IsValid)
            {
                var details = DescribeFailures(meta, 3);
                return Refused("schema does not satisfy the Draft 2020-12 meta-schema" + (details.Length > 0 ? ": " + details : string.Empty), dialect);
            }

            try
            {
                var schema = JsonSchema.FromText(schemaText, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
                return new NtlmodSchemaValidator(schema, null, dialect);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Refused("schema could not be compiled: " + ex.Message, dialect);
            }
        }
    }

    /// <summary>Evaluate a manifest document. Never throws for malformed input.</summary>
    public NtlmodSchemaEvaluation? Validate(JsonNode? document)
    {
        if (_schema is null) return null;
        if (document is null)
            return new NtlmodSchemaEvaluation
            {
                IsValid = false,
                Issues = new[] { new NtlmodSchemaIssue { Keyword = "root", InstanceLocation = "", Message = "manifest document is null" } },
            };

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(document.ToJsonString());
        }
        catch (JsonException ex)
        {
            return new NtlmodSchemaEvaluation
            {
                IsValid = false,
                Issues = new[] { new NtlmodSchemaIssue { Keyword = "json", InstanceLocation = "", Message = "manifest document could not be re-serialized: " + ex.Message } },
            };
        }

        using (parsed)
        {
            EvaluationResults results;
            try
            {
                results = _schema.Evaluate(parsed.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return null;   // evaluation crashed: callers treat null as schema-unavailable (fail closed)
            }

            if (results.IsValid) return new NtlmodSchemaEvaluation { IsValid = true };

            var collected = new List<NtlmodSchemaIssue>();
            Collect(results, collected);
            var unique = collected
                .GroupBy(i => i.InstanceLocation + "\u0000" + i.Keyword + "\u0000" + i.Message)
                .Select(g => g.First())
                .Take(NtlmodManifestLimits.MaxReportedIssues)
                .ToArray();

            if (unique.Length == 0)
            {
                unique = new[]
                {
                    new NtlmodSchemaIssue
                    {
                        Keyword = "schema",
                        InstanceLocation = "",
                        Message = "schema evaluation reported the document as invalid but produced no collectable violation (schema-invalid-without-details)",
                    },
                };
            }

            return new NtlmodSchemaEvaluation { IsValid = false, Issues = unique };
        }
    }

    public static NtlmodSchemaValidator Unavailable(string error) => Refused(error);

    private static NtlmodSchemaValidator Refused(string error, string? dialect = null) => new(null, error, dialect);

    private static bool IsDraft202012(string dialect)
    {
        var normalized = dialect.EndsWith("#", StringComparison.Ordinal) ? dialect.Substring(0, dialect.Length - 1) : dialect;
        return string.Equals(normalized, MetaSchemas.Draft202012Id.ToString(), StringComparison.Ordinal);
    }

    private static string DescribeFailures(EvaluationResults results, int max)
    {
        var issues = new List<NtlmodSchemaIssue>();
        Collect(results, issues);
        return string.Join("; ", issues.Take(max).Select(i => i.Keyword + (i.InstanceLocation.Length > 0 ? " at " + i.InstanceLocation : string.Empty) + ": " + i.Message));
    }

    private static void Collect(EvaluationResults node, List<NtlmodSchemaIssue> acc)
    {
        if (node.IsValid) return;

        var failingChildren = node.Details?.Where(d => !d.IsValid).ToArray() ?? Array.Empty<EvaluationResults>();
        if (failingChildren.Length > 0)
        {
            foreach (var child in failingChildren) Collect(child, acc);
            return;
        }

        if (node.Errors is null) return;
        foreach (var pair in node.Errors)
            acc.Add(new NtlmodSchemaIssue
            {
                Keyword = pair.Key,
                InstanceLocation = node.InstanceLocation.ToString(),
                Message = pair.Value,
            });
    }
}

/// <summary>Embedded-schema entry point for the NTLMOD manifest.</summary>
public static class NtlmodManifestSchemaValidation
{
    /// <summary>Manifest resource name; keep in sync with the EmbeddedResource LogicalName in the csproj.</summary>
    public const string ResourceName = NtlmodManifestFormat.SchemaResourceName;

    private static readonly Lazy<NtlmodSchemaValidator> LazyValidator = new(LoadEmbedded);

    /// <summary>The embedded Draft 2020-12 validator (possibly unavailable, never null).</summary>
    public static NtlmodSchemaValidator Embedded() => LazyValidator.Value;

    /// <summary>True when the embedded schema loaded and passed meta-validation.</summary>
    public static bool IsAvailable => LazyValidator.Value.Available;

    public static string? Error => LazyValidator.Value.Error;

    public static string? Dialect => LazyValidator.Value.Dialect;

    private static NtlmodSchemaValidator LoadEmbedded()
    {
        try
        {
            using var stream = typeof(NtlmodManifestSchemaValidation).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
                return NtlmodSchemaValidator.Unavailable("embedded resource " + ResourceName + " is missing from the assembly");
            using var reader = new StreamReader(stream);
            return NtlmodSchemaValidator.FromText(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return NtlmodSchemaValidator.Unavailable("embedded schema could not be loaded: " + ex.Message);
        }
    }
}

/// <summary>Lexical resource-path rules for NTLMOD manifests. No file-system access, no reparse-point resolution.</summary>
public static class NtlmodManifestPathRules
{
    private static readonly string[] ReservedDeviceNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Validate and normalize a manifest resource path to "/"-separated relative form.
    /// Rejects absolute paths, drive-qualified paths, UNC/device prefixes, "." / ".." segments,
    /// empty segments, control characters, Windows-reserved characters, reserved device names and
    /// segments with trailing spaces or dots. Returns false with an English reason on rejection.
    /// </summary>
    public static bool TryNormalize(string? text, out string normalized, out string? error)
    {
        normalized = "";
        error = null;
        if (string.IsNullOrEmpty(text)) { error = "resource path is empty"; return false; }
        if (text.Length > NtlmodManifestLimits.MaxResourcePathLength)
        {
            error = "resource path is longer than " + NtlmodManifestLimits.MaxResourcePathLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + " characters";
            return false;
        }

        foreach (var c in text)
        {
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F))
            {
                error = "resource path contains a control character";
                return false;
            }
        }

        var slash = text.Replace('\\', '/');
        if (slash.Length == 0) { error = "resource path is empty"; return false; }
        if (slash[0] == '/') { error = "resource path must be relative, not rooted"; return false; }
        if (slash.Length >= 2 && IsAsciiLetter(slash[0]) && slash[1] == ':')
        {
            error = "resource path must not carry a drive letter";
            return false;
        }

        var segments = slash.Split('/');
        foreach (var segment in segments)
        {
            if (segment.Length == 0) { error = "resource path contains an empty segment"; return false; }
            if (segment == ".") { error = "resource path must not contain a current-directory segment"; return false; }
            if (segment == "..") { error = "resource path must not contain a parent-directory segment"; return false; }
            var last = segment[segment.Length - 1];
            if (last == ' ' || last == '.')
            {
                error = "resource path segment must not end with a space or a dot";
                return false;
            }
            foreach (var c in segment)
            {
                if (c is '<' or '>' or ':' or '"' or '|' or '?' or '*')
                {
                    error = "resource path contains a character that Windows forbids in file names";
                    return false;
                }
            }
            var stem = segment;
            var dot = stem.IndexOf('.');
            if (dot > 0) stem = stem.Substring(0, dot);
            if (IsReservedDeviceName(stem))
            {
                error = "resource path segment uses a reserved Windows device name";
                return false;
            }
        }

        normalized = string.Join("/", segments);
        return true;
    }

    private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    private static bool IsReservedDeviceName(string stem)
    {
        foreach (var reserved in ReservedDeviceNames)
            if (string.Equals(stem, reserved, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>Semantic (post-schema) rules for manifest v2. Never repairs and never touches the file system.</summary>
public static class NtlmodManifestSemantics
{
    /// <summary>Validate a schema-valid manifest and append diagnostics. Sets <see cref="NtlmodManifest.ParsedVersion"/>.</summary>
    public static void Validate(NtlmodManifest manifest, JsonObject root, List<NtlmodManifestDiagnostic> diagnostics)
    {
        ValidateId(manifest.Id, "/id", "manifest id", diagnostics);

        if (string.IsNullOrEmpty(manifest.Name) || manifest.Name.Length > NtlmodManifestLimits.MaxNameLength)
            Error(diagnostics, NtlmodManifestCodes.NameInvalid, "/name", "name must be 1 to 128 characters");
        else if (ContainsControl(manifest.Name, allowNewlines: false))
            Error(diagnostics, NtlmodManifestCodes.NameInvalid, "/name", "name must not contain control characters");

        if (manifest.Description is { } description)
        {
            if (description.Length > NtlmodManifestLimits.MaxDescriptionLength)
                Error(diagnostics, NtlmodManifestCodes.DescriptionInvalid, "/description", "description is longer than 4096 characters");
            else if (ContainsControl(description, allowNewlines: true))
                Error(diagnostics, NtlmodManifestCodes.DescriptionInvalid, "/description", "description contains a control character other than tab, CR or LF");
        }

        if (NtlmodSemVer.TryParse(manifest.Version, out var version, out var versionError))
            manifest.ParsedVersion = version;
        else
            Error(diagnostics, NtlmodManifestCodes.VersionInvalid, "/version", "mod version is not a valid semantic version: " + (versionError ?? "invalid"));

        ValidateAuthor(manifest.Author, diagnostics);
        ValidateCompatibility(manifest.Compatibility, diagnostics);
        ValidateResources(manifest, diagnostics);
        ValidateDependencies(manifest, diagnostics);
        ValidateConflicts(manifest, diagnostics);
        ValidateEnvironment(manifest.Environment, diagnostics);

        foreach (var pair in root)
        {
            if (NtlmodManifestFormat.KnownTopLevelFields.Contains(pair.Key, StringComparer.Ordinal)) continue;
            diagnostics.Add(new NtlmodManifestDiagnostic
            {
                Code = NtlmodManifestCodes.UnknownField,
                Severity = NtlmodManifestSeverity.Warning,
                Layer = "semantics",
                Pointer = "/" + EscapePointer(pair.Key),
                Message = "unknown top-level field is preserved verbatim but is not interpreted (policy: warning, see D-02)",
            });
        }

        ValidateNestedUnknownFields(root, diagnostics);
    }

    /// <summary>
    /// Unknown properties inside every known nested object are preserved by the reader/writer and
    /// reported here. They never change ids, versions, ranges, paths or any other business decision
    /// (contract section 7; M-01 is still an open decision, this is only the Proposed implementation).
    /// </summary>
    private static void ValidateNestedUnknownFields(JsonObject root, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (root["author"] is JsonObject author)
            WarnUnknownNestedFields(author, "/author", NtlmodManifestKnownNestedFields.Author, diagnostics);

        if (root["compatibility"] is JsonObject compatibility)
        {
            WarnUnknownNestedFields(compatibility, "/compatibility", NtlmodManifestKnownNestedFields.Compatibility, diagnostics);
            if (compatibility["neutraled"] is JsonObject neutraled)
                WarnUnknownNestedFields(neutraled, "/compatibility/neutraled", NtlmodManifestKnownNestedFields.VersionConstraint, diagnostics);
            if (compatibility["game"] is JsonObject game)
            {
                WarnUnknownNestedFields(game, "/compatibility/game", NtlmodManifestKnownNestedFields.GameCompatibility, diagnostics);
                if (game["versions"] is JsonObject versions)
                    WarnUnknownNestedFields(versions, "/compatibility/game/versions", NtlmodManifestKnownNestedFields.VersionConstraint, diagnostics);
            }
        }

        WarnUnknownNestedArray(root, "resources", NtlmodManifestKnownNestedFields.Resource, diagnostics);
        WarnUnknownNestedArray(root, "dependencies", NtlmodManifestKnownNestedFields.Dependency, diagnostics);
        WarnUnknownNestedArray(root, "conflicts", NtlmodManifestKnownNestedFields.Conflict, diagnostics);

        if (root["environment"] is JsonObject environment)
            WarnUnknownNestedFields(environment, "/environment", NtlmodManifestKnownNestedFields.Environment, diagnostics);
    }

    private static void WarnUnknownNestedArray(JsonObject root, string name, IReadOnlyList<string> known, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (root[name] is not JsonArray array) return;
        var index = 0;
        foreach (var item in array)
        {
            if (item is JsonObject node)
                WarnUnknownNestedFields(node, "/" + name + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), known, diagnostics);
            index++;
        }
    }

    private static void WarnUnknownNestedFields(JsonObject node, string pointer, IReadOnlyList<string> known, List<NtlmodManifestDiagnostic> diagnostics)
    {
        foreach (var pair in node)
        {
            if (known.Contains(pair.Key, StringComparer.Ordinal)) continue;
            diagnostics.Add(new NtlmodManifestDiagnostic
            {
                Code = NtlmodManifestCodes.UnknownNestedField,
                Severity = NtlmodManifestSeverity.Warning,
                Layer = "semantics",
                Pointer = pointer + "/" + EscapePointer(pair.Key),
                Message = "unknown nested field is preserved verbatim but is not interpreted (policy: warning, see M-01)",
            });
        }
    }

    private static void ValidateAuthor(NtlmodManifestAuthor? author, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (author is null) return;
        if (author.Url is { } url)
        {
            if (url.Length > NtlmodManifestLimits.MaxAuthorUrlLength)
                Error(diagnostics, NtlmodManifestCodes.AuthorInvalid, "/author/url", "author url is longer than 2048 characters");
            else if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                Error(diagnostics, NtlmodManifestCodes.AuthorInvalid, "/author/url", "author url must start with http:// or https://");
        }
        if (author.Contact is { } contact && contact.Length > NtlmodManifestLimits.MaxAuthorContactLength)
            Error(diagnostics, NtlmodManifestCodes.AuthorInvalid, "/author/contact", "author contact is longer than 256 characters");
    }

    private static void ValidateCompatibility(NtlmodCompatibility? compatibility, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (compatibility is null) return;
        ValidateConstraint(compatibility.Neutraled, "/compatibility/neutraled", "Neutraled", diagnostics);
        if (compatibility.Game is not { } game) return;
        if (game.Versions is not null) ValidateConstraint(game.Versions, "/compatibility/game/versions", "game", diagnostics);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chapter in game.Chapters)
        {
            if (!seen.Add(chapter))
                Error(diagnostics, NtlmodManifestCodes.CompatibilityInvalid, "/compatibility/game/chapters", "chapter '" + chapter + "' is listed more than once");
        }
    }

    private static void ValidateConstraint(NtlmodVersionConstraint? constraint, string pointer, string label, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (constraint is null) return;
        if (constraint.MinText is not null && constraint.Min is null)
            Error(diagnostics, NtlmodManifestCodes.CompatibilityInvalid, pointer + "/min", label + " minimum is not a valid semantic version");
        if (constraint.MaxText is not null && constraint.Max is null)
            Error(diagnostics, NtlmodManifestCodes.CompatibilityInvalid, pointer + "/max", label + " maximum is not a valid semantic version");
        if (constraint.Min is { } min && constraint.Max is { } max && max.CompareTo(min) < 0)
            Error(diagnostics, NtlmodManifestCodes.CompatibilityInvalid, pointer, label + " maximum is lower than its minimum");
        if (constraint.Min is null && constraint.Max is not null)
            Warn(diagnostics, NtlmodManifestCodes.CompatibilityInvalid, pointer, label + " compatibility declares only a maximum; consider declaring a minimum");
    }

    private static void ValidateResources(NtlmodManifest manifest, List<NtlmodManifestDiagnostic> diagnostics)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manifest.Resources.Count; i++)
        {
            var resource = manifest.Resources[i];
            var pointer = "/resources/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (NtlmodManifestPathRules.TryNormalize(resource.Path, out var normalized, out var pathError))
            {
                if (seen.TryGetValue(normalized, out var first))
                    Error(diagnostics, NtlmodManifestCodes.ResourceDuplicate, pointer + "/path", "resource path duplicates /resources/" + first.ToString(System.Globalization.CultureInfo.InvariantCulture));
                else
                    seen[normalized] = i;
            }
            else
            {
                Error(diagnostics, NtlmodManifestCodes.ResourcePathInvalid, pointer + "/path", pathError ?? "resource path is invalid");
            }
            if (resource.Kind is { } kind && !IsValidResourceKind(kind))
                Error(diagnostics, NtlmodManifestCodes.ResourceKindInvalid, pointer + "/kind", "resource kind must match [a-z][a-z0-9._-]{0,31}");
        }
    }

    private static void ValidateDependencies(NtlmodManifest manifest, List<NtlmodManifestDiagnostic> diagnostics)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manifest.Dependencies.Count; i++)
        {
            var dependency = manifest.Dependencies[i];
            var pointer = "/dependencies/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!IsValidModId(dependency.Id))
            {
                Error(diagnostics, NtlmodManifestCodes.DependencyInvalid, pointer + "/id", "dependency id is not a valid mod id");
            }
            else if (string.Equals(dependency.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                Error(diagnostics, NtlmodManifestCodes.DependencySelf, pointer + "/id", "a mod must not depend on itself");
            }
            else if (seen.TryGetValue(dependency.Id, out var first))
            {
                Error(diagnostics, NtlmodManifestCodes.DependencyDuplicate, pointer + "/id", "dependency duplicates /dependencies/" + first.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                seen[dependency.Id] = i;
            }

            if (dependency.VersionText is not { } rangeText) continue;
            if (NtlmodVersionRange.TryParse(rangeText, out var range, out var rangeError))
                dependency.Range = range;
            else
                Error(diagnostics, NtlmodManifestCodes.DependencyInvalid, pointer + "/version", "dependency version range is invalid: " + (rangeError ?? "invalid"));
        }
    }

    private static void ValidateConflicts(NtlmodManifest manifest, List<NtlmodManifestDiagnostic> diagnostics)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manifest.Conflicts.Count; i++)
        {
            var conflict = manifest.Conflicts[i];
            var pointer = "/conflicts/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!IsValidModId(conflict.Id))
                Error(diagnostics, NtlmodManifestCodes.ConflictInvalid, pointer + "/id", "conflict id is not a valid mod id");
            else if (seen.TryGetValue(conflict.Id, out var first))
                Error(diagnostics, NtlmodManifestCodes.ConflictDuplicate, pointer + "/id", "conflict duplicates /conflicts/" + first.ToString(System.Globalization.CultureInfo.InvariantCulture));
            else
                seen[conflict.Id] = i;

            if (conflict.VersionText is { } rangeText)
            {
                if (NtlmodVersionRange.TryParse(rangeText, out var range, out var rangeError))
                    conflict.Range = range;
                else
                    Error(diagnostics, NtlmodManifestCodes.ConflictInvalid, pointer + "/version", "conflict version range is invalid: " + (rangeError ?? "invalid"));
            }

            if (conflict.Reason is { } reason && reason.Length > NtlmodManifestLimits.MaxReasonLength)
                Error(diagnostics, NtlmodManifestCodes.ConflictInvalid, pointer + "/reason", "conflict reason is longer than 512 characters");
        }
    }

    private static void ValidateEnvironment(NtlmodEnvironment? environment, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (environment is null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var os in environment.Os)
        {
            if (!seen.Add(os))
                Error(diagnostics, NtlmodManifestCodes.EnvironmentInvalid, "/environment/os", "operating system '" + os + "' is listed more than once");
        }
        if (environment.Notes is { } notes && notes.Length > NtlmodManifestLimits.MaxNotesLength)
            Error(diagnostics, NtlmodManifestCodes.EnvironmentInvalid, "/environment/notes", "environment notes are longer than 512 characters");
    }

    private static void ValidateId(string? id, string pointer, string label, List<NtlmodManifestDiagnostic> diagnostics)
    {
        if (!IsValidModId(id))
        {
            Error(diagnostics, NtlmodManifestCodes.IdInvalid, pointer, label + " must match [a-z0-9][a-z0-9._-]{0,63}");
            return;
        }
        var stem = id!;
        var dot = stem.IndexOf('.');
        if (dot >= 0) stem = stem.Substring(0, dot);
        if (IsReservedWindowsDeviceName(stem))
            Error(diagnostics, NtlmodManifestCodes.IdInvalid, pointer, label + " must not use a reserved Windows device name");
    }

    private static bool IsReservedWindowsDeviceName(string stem)
    {
        switch (stem)
        {
            case "con":
            case "prn":
            case "aux":
            case "nul":
                return true;
        }
        if (stem.Length == 4
            && (stem.StartsWith("com", StringComparison.Ordinal) || stem.StartsWith("lpt", StringComparison.Ordinal))
            && stem[3] >= '1' && stem[3] <= '9')
        {
            return true;
        }
        return false;
    }
    /// <summary>Mod id rule shared by manifest id, dependency ids and conflict ids.</summary>
    public static bool IsValidModId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > NtlmodManifestLimits.MaxIdLength) return false;
        if (!IsLowerAsciiLetterOrDigit(id[0])) return false;
        for (var i = 1; i < id.Length; i++)
        {
            var c = id[i];
            if (IsLowerAsciiLetterOrDigit(c) || c == '.' || c == '_' || c == '-') continue;
            return false;
        }
        return true;
    }

    private static bool IsLowerAsciiLetterOrDigit(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

    private static bool IsValidResourceKind(string kind)
    {
        if (kind.Length is < 1 or > 32) return false;
        if (kind[0] < 'a' || kind[0] > 'z') return false;
        for (var i = 1; i < kind.Length; i++)
        {
            var c = kind[i];
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-') continue;
            return false;
        }
        return true;
    }

    private static bool ContainsControl(string text, bool allowNewlines)
    {
        foreach (var c in text)
        {
            if (allowNewlines && (c == '\t' || c == '\r' || c == '\n')) continue;
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) return true;
        }
        return false;
    }

    private static string EscapePointer(string text) => text.Replace("~", "~0").Replace("/", "~1");

    private static void Error(List<NtlmodManifestDiagnostic> diagnostics, string code, string pointer, string message)
        => diagnostics.Add(new NtlmodManifestDiagnostic
        {
            Code = code,
            Severity = NtlmodManifestSeverity.Error,
            Layer = "semantics",
            Pointer = pointer,
            Message = message,
        });

    private static void Warn(List<NtlmodManifestDiagnostic> diagnostics, string code, string pointer, string message)
        => diagnostics.Add(new NtlmodManifestDiagnostic
        {
            Code = code,
            Severity = NtlmodManifestSeverity.Warning,
            Layer = "semantics",
            Pointer = pointer,
            Message = message,
        });
}
