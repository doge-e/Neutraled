// Neutraled.Builder.ProjectContext - read-only Project Model integration slice (Task120, P2-R9).
//
// Contract: docs/contracts/PROJECT_MODEL.md (Project Model, Proposed) + Task120 boundary in
// docs/PROJECT_DEFINITION.md. This slice deliberately contains NO ownership/lifecycle/GameData model:
// B-10 (Project/Session/GameData ownership and public naming) is still Proposed and is NOT decided here.
//
// What it does:
//   * resolves project.json (file or directory argument), runs the production loader, then the real path
//     rules, and exposes the merged, read-only result;
//   * exposes a small projection of the fields this slice owns (id, displayName, dataSource, mods,
//     settings, unknown top-level field names) without claiming to own languageUnits semantics (118) or
//     resource identity (119);
//   * keeps every diagnostic (loader + path) in one list for callers, without defining the final NLS
//     diagnostic envelope/sorting policy (B-11).
//
// What it does NOT do: create/own a Project object graph with a lifetime, hold locks, cache GameData,
// write project.json, probe dataSource locations, or resolve languageUnits/resource identities.

using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>Read-only projection of the project fields this slice owns.</summary>
public sealed class ProjectDataView
{
    public string? Id { get; init; }
    public string? DisplayName { get; init; }
    public string? DataSourceKind { get; init; }
    public string? GameRoot { get; init; }
    public string? DataWin { get; init; }
    public bool AutoDetectDataSource { get; init; }
    public IReadOnlyList<ProjectModEntry> Mods { get; init; } = Array.Empty<ProjectModEntry>();

    /// <summary>Top-level field names this loader does not know; preserved as data (contract 4.9).</summary>
    public IReadOnlyList<string> UnknownTopLevelFields { get; init; } = Array.Empty<string>();
}

/// <summary>One mods[] entry as declared (no file system effects, no override policy).</summary>
public sealed class ProjectModEntry
{
    public required string Path { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>Result of opening a project: loader + path rules, read-only.</summary>
public sealed class ProjectContext
{
    public required string ProjectFilePath { get; init; }
    public required string ProjectRoot { get; init; }
    public required ProjectFileLoadResult Load { get; init; }
    public required ProjectPathCheckResult Paths { get; init; }
    public required ProjectDataView Data { get; init; }

    /// <summary>0 = clean, 2 = loadable with errors, 3 = unloadable.</summary>
    public int ExitCode { get; init; }

    /// <summary>True when the loader has no fatal diagnostic and no path issue is an error.</summary>
    public bool Ok => ExitCode == 0;

    /// <summary>Loader diagnostics plus path issues mapped into the same diagnostic shape (order = load, then paths).</summary>
    public IReadOnlyList<ProjectDiagnostic> Diagnostics { get; init; } = Array.Empty<ProjectDiagnostic>();

    /// <summary>Open a project from a project.json path or from its containing directory. Never writes.</summary>
    public static ProjectContext Open(string? projectPathOrDirectory)
    {
        var file = ResolveProjectFile(projectPathOrDirectory);
        var root = file is null ? string.Empty : Path.GetDirectoryName(file) ?? string.Empty;
        var load = ProjectFileLoader.Load(file);

        ProjectPathCheckResult paths;
        if (load.Root is JsonObject obj)
            paths = ProjectPathValidation.Validate(obj, root);
        else
            paths = new ProjectPathCheckResult { Ok = true };

        var diagnostics = new List<ProjectDiagnostic>(load.Diagnostics);
        foreach (var issue in paths.Issues)
            diagnostics.Add(new ProjectDiagnostic
            {
                Code = issue.Code,
                Severity = issue.Severity,
                Message = issue.Message,
                Pointer = issue.Pointer,
                Fatal = issue.Fatal,
            });

        var fatal = diagnostics.Any(d => d.Fatal);
        var hasError = diagnostics.Any(d => d.Severity == "error");
        var exit = fatal ? 3 : hasError ? 2 : 0;

        return new ProjectContext
        {
            ProjectFilePath = file ?? string.Empty,
            ProjectRoot = root,
            Load = load,
            Paths = paths,
            Data = load.Root is JsonObject dataRoot ? ProjectDataViewFactory.From(dataRoot) : new ProjectDataView(),
            Diagnostics = diagnostics,
            ExitCode = exit,
        };
    }

    /// <summary>Resolve a directory argument to its project.json; other arguments are used as-is.</summary>
    public static string? ResolveProjectFile(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        try
        {
            if (Directory.Exists(target)) return Path.Combine(target, "project.json");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        return target;
    }
}

/// <summary>Projection builder for <see cref="ProjectDataView"/>.</summary>
public static class ProjectDataViewFactory
{
    private static readonly string[] KnownTopLevel =
    {
        "schemaVersion", "id", "displayName", "dataSource", "languageUnits", "mods", "settings",
    };

    public static ProjectDataView From(JsonObject root)
    {
        var ds = root["dataSource"] as JsonObject;
        var mods = new List<ProjectModEntry>();
        if (root["mods"] is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is not JsonObject mod) continue;
                if (mod["path"] is not JsonValue pathValue || pathValue.GetValueKind() != System.Text.Json.JsonValueKind.String) continue;
                var enabled = true;
                if (mod["enabled"] is JsonValue enabledValue && enabledValue.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
                    enabled = enabledValue.GetValue<bool>();
                mods.Add(new ProjectModEntry { Path = pathValue.GetValue<string>(), Enabled = enabled });
            }
        }

        var unknown = root
            .Select(pair => pair.Key)
            .Where(key => !KnownTopLevel.Contains(key, StringComparer.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

        return new ProjectDataView
        {
            Id = StringOf(root, "id"),
            DisplayName = StringOf(root, "displayName"),
            DataSourceKind = ds is null ? null : StringOf(ds, "kind"),
            GameRoot = ds is null ? null : StringOf(ds, "gameRoot"),
            DataWin = ds is null ? null : StringOf(ds, "dataWin"),
            AutoDetectDataSource = root["settings"] is JsonObject settings && settings["autoDetectDataSource"] is JsonValue flag
                && flag.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                && flag.GetValue<bool>(),
            Mods = mods,
            UnknownTopLevelFields = unknown,
        };
    }

    private static string? StringOf(JsonObject obj, string name)
        => obj[name] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : null;
}
