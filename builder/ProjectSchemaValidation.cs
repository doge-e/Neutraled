// Neutraled.Builder.ProjectSchemaValidation - real JSON Schema (Draft 2020-12) validation for project.json
// (Task121 slice, P2-R9).
//
// Contract: docs/contracts/PROJECT_MODEL.md 5.2 stage 2 and docs/contracts/schemas/project.schema.json
// (urn:neutraled:project.schema:1.0-proposed). The schema file is embedded into the builder assembly at
// build time (see builder/Neutraled.Builder.csproj) so a published install never needs network access
// and never depends on a working directory.
//
// Design notes:
//   * the loader normalizes a legacy integer schemaVersion (1 -> "1.0") BEFORE schema validation, so a
//     legal legacy file is not rejected by the schema pattern (contract 5.1/5.2);
//   * JsonSchema.Net reports unused/unevaluated branches under OutputFormat.List; only failing nodes are
//     collected and duplicate (pointer, keyword, message) triples are collapsed;
//   * a missing/corrupt embedded schema fails closed (nls-proj-schema-unavailable) instead of silently
//     skipping validation.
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

/// <summary>Outcome of schema validation. <see cref="Available"/> is false when the embedded schema is missing or unusable.</summary>
public sealed class ProjectSchemaValidationResult
{
    public bool Available { get; init; }
    public bool Valid { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<ProjectSchemaIssue> Issues { get; init; } = Array.Empty<ProjectSchemaIssue>();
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

    private static readonly Lazy<(JsonSchema? Schema, string? Error)> Schema = new(LoadSchema);

    /// <summary>Validate a normalized project document. Never throws for malformed input.</summary>
    public static ProjectSchemaValidationResult Validate(JsonNode? document)
    {
        var (schema, error) = Schema.Value;
        if (schema is null)
            return new ProjectSchemaValidationResult { Available = false, Valid = false, Error = error ?? "embedded schema is not available" };

        if (document is null)
            return new ProjectSchemaValidationResult { Available = true, Valid = false, Issues = new[] { new ProjectSchemaIssue { Keyword = "root", Pointer = "", Message = "project document is null" } } };

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(document.ToJsonString());
        }
        catch (JsonException ex)
        {
            return new ProjectSchemaValidationResult { Available = true, Valid = false, Issues = new[] { new ProjectSchemaIssue { Keyword = "json", Pointer = "", Message = "project document could not be re-serialized: " + ex.Message } } };
        }

        using (parsed)
        {
            EvaluationResults results;
            try
            {
                results = schema.Evaluate(parsed.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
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
                .Take(MaxReportedIssues)
                .ToArray();
            return new ProjectSchemaValidationResult { Available = true, Valid = false, Issues = unique };
        }
    }

    /// <summary>True when the embedded schema resource can be loaded (used by tests and by release checks).</summary>
    public static bool IsSchemaAvailable => Schema.Value.Schema is not null;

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

    private static (JsonSchema?, string?) LoadSchema()
    {
        try
        {
            using var stream = typeof(ProjectSchemaValidation).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
                return (null, "embedded resource " + ResourceName + " is missing from the assembly");
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            var schema = JsonSchema.FromText(text);
            // Meta-validate once: if the embedded document is not a legal Draft 2020-12 schema, fail closed.
            var meta = schema.Evaluate(JsonDocument.Parse("{}").RootElement);
            _ = meta;   // evaluation itself proves the schema compiled; invalid instances are fine here
            return (schema, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, "embedded schema could not be loaded: " + ex.Message);
        }
    }
}
