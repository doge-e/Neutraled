// Neutraled.Builder.ProjectCheckCli - read-only "--project-check" command (Task117-A / P2-R9).
//
// This is the production caller of the byte-to-text layer (ProjectFileReader), the JSON text layer
// (JsonText.Read), the structural loader (ProjectFileLoader), the real JSON Schema validator
// (ProjectSchemaValidation, Draft 2020-12) and the path rules (ProjectPathValidation), through
// ProjectContext. It reads a project.json (or a directory containing one), prints ONE JSON document on
// stdout and returns the contract exit code (0 clean / 2 loadable with errors / 3 unloadable).
//
// --project-check never writes, never probes a game install and never follows dataSource auto-detection.
// Path checks only resolve paths that the project already declares.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

public static class ProjectCheckCli
{
    private const string ValidationScope =
        "stage 0 (bytes -> strict UTF-8 text, one leading UTF-8 BOM stripped) + JSON text (JsonText.Read) + " +
        "stage 1 schemaVersion normalization + structural subset + stage 2 full JSON Schema Draft 2020-12 " +
        "(embedded project.schema.json, offline) + path text/real rules for declared paths (6.1-6.3); " +
        "dataSource auto-detection, locks, write-back and the Task121 project-wide semantic checks are NOT included";

    /// <summary>Runs the read-only check and prints a JSON report. Never writes to disk.</summary>
    public static int Run(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            Console.Error.WriteLine("--project-check requires a project.json path or the project directory");
            return 2;
        }

        var context = ProjectContext.Open(target);
        var result = context.Load;

        var diagnostics = new JsonArray();
        foreach (var d in context.Diagnostics)
        {
            diagnostics.Add(new JsonObject
            {
                ["code"] = d.Code,
                ["severity"] = d.Severity,
                ["message"] = d.Message,
                ["pointer"] = d.Pointer,
            });
        }

        var duplicates = new JsonArray();
        foreach (var p in result.DuplicateKeyPaths) duplicates.Add(p);

        var pathChecks = new JsonArray();
        foreach (var issue in context.Paths.Issues)
        {
            pathChecks.Add(new JsonObject
            {
                ["pointer"] = issue.Pointer,
                ["code"] = issue.Code,
                ["severity"] = issue.Severity,
                ["message"] = issue.Message,
                ["normalized"] = issue.Normalized,
                ["resolved"] = issue.Resolved,
            });
        }

        var mods = new JsonArray();
        foreach (var mod in context.Data.Mods)
        {
            mods.Add(new JsonObject { ["path"] = mod.Path, ["enabled"] = mod.Enabled });
        }

        var unknown = new JsonArray();
        foreach (var name in context.Data.UnknownTopLevelFields) unknown.Add(name);

        var project = new JsonObject();
        if (result.Root is JsonObject)
        {
            project["id"] = context.Data.Id;
            project["displayName"] = context.Data.DisplayName;
            project["dataSourceKind"] = context.Data.DataSourceKind;
            project["hasGameRoot"] = context.Data.GameRoot is not null;
            project["hasDataWin"] = context.Data.DataWin is not null;
            project["autoDetectDataSource"] = context.Data.AutoDetectDataSource;
            project["mods"] = mods;
            project["unknownTopLevelFields"] = unknown;
        }

        var report = new JsonObject
        {
            ["command"] = "project-check",
            ["ok"] = context.Ok,
            ["exitCode"] = context.ExitCode,
            ["projectFile"] = context.ProjectFilePath,
            ["projectRoot"] = context.ProjectRoot,
            ["byteLength"] = result.ByteLength,
            ["empty"] = result.WasEmptyFile,
            ["schemaVersion"] = result.SchemaVersion,
            ["validationScope"] = ValidationScope,
            ["schemaValidation"] = new JsonObject
            {
                ["available"] = ProjectSchemaValidation.IsSchemaAvailable,
                ["dialect"] = "https://json-schema.org/draft/2020-12/schema",
                ["validator"] = "JsonSchema.Net 9.7.1 (embedded resource)",
            },
            ["duplicateKeyPaths"] = duplicates,
            ["project"] = project,
            ["pathChecks"] = pathChecks,
            ["summary"] = new JsonObject
            {
                ["error"] = context.Diagnostics.Count(d => d.Severity == "error"),
                ["warning"] = context.Diagnostics.Count(d => d.Severity == "warning"),
                ["info"] = context.Diagnostics.Count(d => d.Severity == "info"),
            },
            ["diagnostics"] = diagnostics,
        };

        var options = new JsonSerializerOptions(Paths.Json) { WriteIndented = true };
        Console.WriteLine(report.ToJsonString(options));
        return context.ExitCode;
    }
}
