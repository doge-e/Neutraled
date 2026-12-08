// Neutraled.Builder.ProjectCheckCli - read-only "--project-check" command (Task117-A / P2-R8).
//
// This is the production caller of the byte-to-text layer (ProjectFileReader) and the JSON text layer
// (JsonText.Read): the exact stage-0/stage-1 code path that tools/project-file-test.ps1 links into its
// standalone test host. It reads a project.json (or a directory containing one), prints one JSON
// document on stdout, and returns the contract exit code (0 clean / 2 loadable with errors / 3 unloadable).
//
// NOT in this slice: JSON Schema validation, Task121 semantic rules, dataSource probing, path safety,
// .ntl/ lock acquisition and write-back. --project-check never writes and never probes a game install.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

public static class ProjectCheckCli
{
    private const string ValidationScope =
        "stage 0 (bytes -> strict UTF-8 text, one leading UTF-8 BOM stripped) + JSON text (JsonText.Read) + " +
        "project model subset (root object, required fields, value types, id/displayName shape, dataSource kind, " +
        "schemaVersion normalization); full JSON Schema validation and the Task121 semantic rules are NOT included";

    /// <summary>Runs the read-only check and prints a JSON report. Never writes to disk.</summary>
    public static int Run(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            Console.Error.WriteLine("--project-check requires a project.json path or the project directory");
            return 2;
        }

        var path = ResolveProjectFile(target);
        var result = ProjectFileLoader.Load(path);

        var diagnostics = new JsonArray();
        foreach (var d in result.Diagnostics)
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

        var project = new JsonObject();
        if (result.Root is JsonObject root)
        {
            project["id"] = ReadString(root, "id");
            project["displayName"] = ReadString(root, "displayName");
            if (root.TryGetPropertyValue("dataSource", out var dataSourceNode) && dataSourceNode is JsonObject dataSource)
            {
                project["dataSourceKind"] = ReadString(dataSource, "kind");
                project["hasGameRoot"] = dataSource.ContainsKey("gameRoot");
                project["hasDataWin"] = dataSource.ContainsKey("dataWin");
            }
        }

        var report = new JsonObject
        {
            ["command"] = "project-check",
            ["ok"] = result.Ok,
            ["exitCode"] = result.ExitCode,
            ["projectFile"] = path,
            ["byteLength"] = result.ByteLength,
            ["empty"] = result.WasEmptyFile,
            ["schemaVersion"] = result.SchemaVersion,
            ["validationScope"] = ValidationScope,
            ["duplicateKeyPaths"] = duplicates,
            ["project"] = project,
            ["summary"] = new JsonObject
            {
                ["error"] = result.Diagnostics.Count(d => d.Severity == "error"),
                ["warning"] = result.Diagnostics.Count(d => d.Severity == "warning"),
                ["info"] = result.Diagnostics.Count(d => d.Severity == "info"),
            },
            ["diagnostics"] = diagnostics,
        };

        var options = new JsonSerializerOptions(Paths.Json) { WriteIndented = true };
        Console.WriteLine(report.ToJsonString(options));
        return result.ExitCode;
    }

    private static string ResolveProjectFile(string target)
        => Directory.Exists(target) ? Path.Combine(target, "project.json") : target;

    private static string? ReadString(JsonObject obj, string name)
        => obj.TryGetPropertyValue(name, out var node) && node is not null && node.GetValueKind() == JsonValueKind.String
            ? node.GetValue<string>()
            : null;
}
