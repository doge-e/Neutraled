// Neutraled.Builder.ProjectMigration - project version migration core (Task122, P2-R9).
//
// Scope of this slice: convert ONLY the version forms the Proposed contract already reads:
//   * integer schemaVersion 1  -> string "1.0"  (legacy read form, contract 5.1);
//   * every other form keeps the document unchanged (missing version is read as 1.0 but adding it on
//     write is a contract decision, so it is not migrated here);
//   * unknown fields are preserved byte-for-field through a JsonNode deep clone;
//   * the migrated text is re-run through the production loader and must load cleanly.
//
// WRITING IS DISABLED ON PURPOSE: B-03 (project lock protocol) is still Proposed and no approved lock
// primitive exists, so enabling a production write here would create an unsynchronised writer. The core
// only produces text; CanWrite is always false until the lock decision lands. Callers must not treat
// this as a complete migration feature.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Outcome of a migration attempt. <see cref="Changed"/> means new text was produced.</summary>
public sealed class ProjectMigrationResult
{
    public bool Attempted { get; init; }
    public bool Changed { get; init; }
    public bool Ok { get; init; }

    /// <summary>False in this slice: B-03 has not approved a lock protocol, so no production write.
    public bool CanWrite => false;

    public string? ProjectFilePath { get; init; }
    public string? OutputJson { get; init; }
    public string? Reason { get; init; }
    public IReadOnlyList<ProjectDiagnostic> Diagnostics { get; init; } = Array.Empty<ProjectDiagnostic>();
}

/// <summary>Migration core for project.json version forms (no file system writes).</summary>
public static class ProjectMigration
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Migrate a loaded project to the current version form. Never writes and never probes.</summary>
    public static ProjectMigrationResult Migrate(ProjectFileLoadResult? load, string? projectFilePath = null)
    {
        if (load is null)
            return NotMigrated("no load result was supplied");

        if (!load.Loadable || load.Root is not JsonObject root)
            return NotMigrated("the project is not loadable; migration is refused instead of rewriting it");

        if (load.SchemaVersion is null)
            return NotMigrated("the normalized schemaVersion is unavailable");

        var versionNode = root["schemaVersion"];
        if (versionNode is null)
        {
            return NotMigrated("schemaVersion is missing; a missing version is read as 1.0, but adding it on write is a contract decision (C-01) and is not performed here");
        }

        var isLegacyInteger = versionNode.GetValueKind() == JsonValueKind.Number
                              && versionNode.ToJsonString() == "1";
        if (!isLegacyInteger)
        {
            return NotMigrated("no supported legacy version form is present; the document is left unchanged");
        }

        var clone = root.DeepClone().AsObject();
        clone["schemaVersion"] = "1.0";
        var output = clone.ToJsonString(OutputOptions) + "\n";

        // Re-validate the exact text that a future writer would persist.
        var revalidated = ProjectFileLoader.LoadText(output);
        if (revalidated.ExitCode != 0)
        {
            var diagnostic = new ProjectDiagnostic
            {
                Code = "nls-proj-migration-invalid",
                Severity = "error",
                Message = "migrated document does not load cleanly (exit " + revalidated.ExitCode + ")",
                Fatal = true,
            };
            return new ProjectMigrationResult
            {
                Attempted = true,
                Changed = false,
                Ok = false,
                ProjectFilePath = projectFilePath,
                Reason = "migrated output failed validation",
                Diagnostics = new[] { diagnostic },
            };
        }

        return new ProjectMigrationResult
        {
            Attempted = true,
            Changed = true,
            Ok = true,
            ProjectFilePath = projectFilePath,
            OutputJson = output,
            Reason = "integer schemaVersion 1 converted to string 1.0; revalidated; not written because B-03 has no approved lock protocol",
        };
    }

    private static ProjectMigrationResult NotMigrated(string reason) => new()
    {
        Attempted = false,
        Changed = false,
        Ok = true,
        Reason = reason,
    };
}
