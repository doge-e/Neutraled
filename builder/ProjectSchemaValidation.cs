// Neutraled.Builder.ProjectSchemaValidation - real JSON Schema (Draft 2020-12) validation for project.json
// (Task121 slice, P2-R9; meta-validation and fail-closed hardening in P2-R10 A5).
//
// Contract: docs/contracts/PROJECT_MODEL.md 5.2 stage 2 and docs/contracts/schemas/project.schema.json
// (urn:neutraled:project.schema:1.0-proposed). The schema file is embedded into the builder assembly at
// build time (see builder/Neutraled.Builder.csproj) so a published install never needs network access
// and never depends on a working directory.
//
// Design notes:
//   * the loader normalizes a legacy integer schemaVersion (1 -> "1.0") BEFORE schema validation, so a
//     legal legacy file is not rejected by the schema pattern (contract 5.1/5.2);
//   * P2-R10 A5: LoadSchema now proves the embedded document is a legal Draft 2020-12 schema. It requires
//     $schema == MetaSchemas.Draft202012Id and evaluates the real Draft 2020-12 meta-schema against the
//     document (JsonSchema.Net 9.7.1 MetaSchemas.Draft202012); a schema that fails meta-validation, does
//     not compile, or declares another dialect makes the validator unavailable and the loader fails closed
//     (nls-proj-schema-unavailable, fatal). Evaluating an empty instance was NOT a proof and is gone.
//   * JsonSchema.Net reports unused/unevaluated branches under OutputFormat.List; only failing nodes are
//     collected and duplicate (pointer, keyword, message) triples are collapsed;
//   * a validation that reports Invalid but yields no collectable violation becomes an explicit
//     "schema-invalid-without-details" issue instead of silently passing as "no diagnostics";
//   * ProjectSchemaValidator.FromText is the testable boundary for damaged / illegal / unusable schema text;
//     it never touches the embedded resource.
//
// NOT in this slice: Task121 semantic validation (id uniqueness across the project tree, path/reparse
// checks, diagnostic envelope/sorting). Path safety lives in ProjectPathValidation.cs.

using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Neutraled.Builder;

/// <summary>One schema violation. <see cref="Pointer"/> is an RFC 6901 pointer into the project document.</summary>
public sealed class ProjectSchemaIssue
{
    public required string Keyword { get; init; }
    public required string Pointer { get; init; }
    public required string Message { get; init; }
}

/// <summary>Outcome of schema validation. <see cref="Available"/> is false when the validator or schema is missing or unusable.</summary>
public sealed class ProjectSchemaValidationResult
{
    public bool Available { get; init; }
    public bool Valid { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<ProjectSchemaIssue> Issues { get; init; } = Array.Empty<ProjectSchemaIssue>();
}

/// <summary>
/// A loaded or refused Draft 2020-12 schema. Created from schema text (embedded resource in production;
/// test strings for the damaged/illegal/unusable cases) and safe to call concurrently.
/// </summary>
public sealed class ProjectSchemaValidator
{
    private readonly JsonSchema? _schema;

    private ProjectSchemaValidator(JsonSchema? schema, string? error, string? dialect)
    {
        _schema = schema;
        Available = schema is not null;
        Error = error;
        Dialect = dialect;
    }

    /// <summary>True when the schema text compiled and passed Draft 2020-12 meta-validation.</summary>
    public bool Available { get; }

    /// <summary>Why the schema was refused, or null.</summary>
    public string? Error { get; }

    /// <summary>Declared $schema dialect, when the document declared one.</summary>
    public string? Dialect { get; }

    /// <summary>Load and meta-validate schema text. Never throws for malformed input.</summary>
    public static ProjectSchemaValidator FromText(string? schemaText)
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

            // Real meta-validation: the Draft 2020-12 meta-schema is evaluated against the schema document.
            // This is what proves the document is a legal schema; JsonSchema.FromText alone only compiles.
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
                // Build in a private registry: schema text is data, and two validators over the same $id
                // (e.g. the embedded schema plus a test copy) must not collide in the process-global registry.
                var schema = JsonSchema.FromText(schemaText, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
                return new ProjectSchemaValidator(schema, null, dialect);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Refused("schema could not be compiled: " + ex.Message, dialect);
            }
        }
    }

    /// <summary>Validate a normalized project document with this schema. Never throws for malformed input.</summary>
    public ProjectSchemaValidationResult Validate(JsonNode? document)
    {
        if (_schema is null)
            return new ProjectSchemaValidationResult { Available = false, Valid = false, Error = Error ?? "schema is not available" };

        if (document is null)
            return new ProjectSchemaValidationResult { Available = true, Valid = false, Issues = new[] { new ProjectSchemaIssue { Keyword = "root", Pointer = string.Empty, Message = "project document is null" } } };

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(document.ToJsonString());
        }
        catch (JsonException ex)
        {
            return new ProjectSchemaValidationResult { Available = true, Valid = false, Issues = new[] { new ProjectSchemaIssue { Keyword = "json", Pointer = string.Empty, Message = "project document could not be re-serialized: " + ex.Message } } };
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
                return new ProjectSchemaValidationResult { Available = false, Valid = false, Error = "schema evaluation failed: " + ex.Message };
            }

            if (results.IsValid)
                return new ProjectSchemaValidationResult { Available = true, Valid = true };

            var collected = new List<ProjectSchemaIssue>();
            Collect(results, collected);
            var unique = collected
                .GroupBy(i => i.Pointer + "\u0000" + i.Keyword + "\u0000" + i.Message)
                .Select(g => g.First())
                .Take(ProjectSchemaValidation.MaxReportedIssues)
                .ToArray();

            if (unique.Length == 0)
            {
                // A5: "Invalid without collectable violations" must not look like "no problems".
                unique = new[]
                {
                    new ProjectSchemaIssue
                    {
                        Keyword = "schema",
                        Pointer = string.Empty,
                        Message = "schema evaluation reported the document as invalid but produced no collectable violation (schema-invalid-without-details)",
                    },
                };
            }

            return new ProjectSchemaValidationResult { Available = true, Valid = false, Issues = unique };
        }
    }

    /// <summary>A validator that refuses every document with <paramref name="error"/>.</summary>
    public static ProjectSchemaValidator Unavailable(string error)
        => Refused(error);

    private static ProjectSchemaValidator Refused(string error, string? dialect = null)
        => new(null, error, dialect);

    private static bool IsDraft202012(string dialect)
    {
        // MetaSchemas.Draft202012Id is a Uri; the declared value is a string. Accept the canonical id with
        // or without the trailing empty fragment, and nothing else.
        var normalized = dialect.EndsWith("#", StringComparison.Ordinal) ? dialect.Substring(0, dialect.Length - 1) : dialect;
        return string.Equals(normalized, MetaSchemas.Draft202012Id.ToString(), StringComparison.Ordinal);
    }

    private static string DescribeFailures(EvaluationResults results, int max)
    {
        var issues = new List<ProjectSchemaIssue>();
        Collect(results, issues);
        return string.Join("; ", issues.Take(max).Select(i => i.Keyword + (i.Pointer.Length > 0 ? " at " + i.Pointer : string.Empty) + ": " + i.Message));
    }

    private static void Collect(EvaluationResults node, List<ProjectSchemaIssue> acc)
    {
        // Only failures below a failing node are reported. An effective (valid) node still carries the
        // failed branches that anyOf/oneOf did not need — e.g. a valid custom+dataWin source leaves the
        // "required gameRoot" branch of the custom rule unevaluated. Reporting those would tell the user
        // that a field is missing when the document is in fact valid for that rule.
        if (node.IsValid) return;

        var failingChildren = node.Details?.Where(d => !d.IsValid).ToArray() ?? Array.Empty<EvaluationResults>();
        if (failingChildren.Length > 0)
        {
            // Container nodes (properties/items/allOf) only repeat what their failing children say.
            foreach (var child in failingChildren) Collect(child, acc);
            return;
        }

        if (node.Errors is null) return;
        foreach (var pair in node.Errors)
            acc.Add(new ProjectSchemaIssue
            {
                Keyword = pair.Key,
                Pointer = node.InstanceLocation.ToString(),
                Message = pair.Value,
            });
    }
}

/// <summary>Embedded-schema validator for project.json (Draft 2020-12, JsonSchema.Net 9.x).</summary>
public static class ProjectSchemaValidation
{
    /// <summary>Manifest resource name; keep in sync with the EmbeddedResource LogicalName in the csproj.</summary>
    public const string ResourceName = "Neutraled.Builder.Schemas.project.schema.json";

    /// <summary>Stable diagnostic code for a violation.</summary>
    public const string ViolationCode = "nls-proj-schema-violation";

    /// <summary>Stable diagnostic code for a missing/unusable validator or schema.</summary>
    public const string UnavailableCode = "nls-proj-schema-unavailable";

    /// <summary>Upper bound on reported issues, so a pathological document cannot flood the CLI output.</summary>
    public const int MaxReportedIssues = 50;

    private static readonly Lazy<ProjectSchemaValidator> Embedded = new(LoadEmbedded);

    /// <summary>Validate a normalized project document with the embedded schema. Never throws for malformed input.</summary>
    public static ProjectSchemaValidationResult Validate(JsonNode? document)
        => Embedded.Value.Validate(document);

    /// <summary>Validate with an explicitly supplied validator (testable boundary for damaged/illegal schemas).</summary>
    public static ProjectSchemaValidationResult ValidateWith(ProjectSchemaValidator validator, JsonNode? document)
        => validator.Validate(document);

    /// <summary>True when the embedded schema resource loaded and passed Draft 2020-12 meta-validation.</summary>
    public static bool IsSchemaAvailable => Embedded.Value.Available;

    /// <summary>The embedded schema's load error, or null when it is available.</summary>
    public static string? SchemaError => Embedded.Value.Error;

    private static ProjectSchemaValidator LoadEmbedded()
    {
        try
        {
            using var stream = typeof(ProjectSchemaValidation).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
                return ProjectSchemaValidator.Unavailable("embedded resource " + ResourceName + " is missing from the assembly");
            using var reader = new StreamReader(stream);
            return ProjectSchemaValidator.FromText(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ProjectSchemaValidator.Unavailable("embedded schema could not be loaded: " + ex.Message);
        }
    }

}
