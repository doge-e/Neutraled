// Neutraled.Builder.WorkspaceCli - read-only Workspace CLI (P3-R6 workstream D).
//
// Exposes Task143 (NtlmodWorkspace), Task144 (NtlmodResourceManager), Task145 (NtlmodDependencyResolver),
// Task146 (NtlmodWorkspaceConfigService) and Task147 (NtlmodVersionManager probe) through the real builder
// command line, so the services are reachable from an executable instead of only from test hosts.
//
// Read-only contract (D3):
//   * open / validate / config / resources / dependencies never modify the workspace tree;
//   * the resource query uses NtlmodResourceManager.BuildIndex(), which is a pure in-memory scan and never
//     writes .ntl/cache/resource-index.json (LoadOrRebuild is deliberately NOT called);
//   * nothing is created, renamed or deleted, and no cache is rebuilt implicitly.
//
// Exit codes (D2, unified at the CLI boundary):
//   0 = success, no diagnostic at all;
//   2 = usable, but at least one warning/info diagnostic;
//   3 = input, structure or dependency error (any error/fatal diagnostic, or a service exit code of 3);
//   4 = internal error or I/O failure that could not be expressed as a structured diagnostic.
//
// Output: exactly ONE JSON document on stdout (no human-readable preamble), so scripts can parse stdout
// directly. Diagnostics from every participating service are merged into one array with a "source" field.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

public static partial class WorkspaceCli
{
    public const string ToolName = "ntl-workspace";

    public const int ExitClean = 0;
    public const int ExitUsableWithDiagnostics = 2;
    public const int ExitInvalid = 3;
    public const int ExitInternal = 4;

    private static readonly JsonSerializerOptions OutputOptions = new() { WriteIndented = true };

    public static bool Handles(string[] args) => args.Any(a => a.StartsWith("--workspace-", StringComparison.OrdinalIgnoreCase)
        || a.StartsWith("--ntlmod-", StringComparison.OrdinalIgnoreCase) || a.Equals("--mod-id", StringComparison.OrdinalIgnoreCase));

    private static int RefuseBusy(string command, string root)
    {
        var doc = NewDocument(command, root, ExitInvalid);
        AddRaw(doc, "workspace", NtlmodWorkspaceInstallerCodes.Busy, "Error",
            "another operation owns the workspace; retry the query", null, null, true);
        Write(doc);
        return ExitInvalid;
    }

    /// <summary>Runs one workspace command. Never throws: internal failures become exit code 4 plus a diagnostic.</summary>
    public static int Run(string? command, string? root, string? filter)
    {
        try
        {
            return RunCore(command, root, filter);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var doc = NewDocument(ShortCommand(command), root, ExitInternal);
            AddRaw(doc, "cli", "ws-cli-internal",
                "Fatal", "unhandled " + ex.GetType().Name + ": " + ex.Message, null, null, true);
            SetExit(doc, ExitInternal);
            Write(doc);
            return ExitInternal;
        }
    }

    private static int RunCore(string? command, string? root, string? filter)
    {
        var name = ShortCommand(command);
        if (string.IsNullOrWhiteSpace(root))
            return FailArgument(name, root, "a workspace root path is required");

        if (filter is not null && name != "resources")
            return FailArgument(name, root, "--workspace-filter is only valid with --workspace-resources");
        if (filter is not null && string.IsNullOrWhiteSpace(filter))
            return FailArgument(name, root, "--workspace-filter requires a non-empty relative path prefix");

        var normalizedRoot = NtlmodWorkspacePaths.NormalizeRoot(root);
        if (normalizedRoot is null)
            return FailArgument(name, root, "the workspace root is not a usable absolute path");

        using var lease = WorkspaceCoordination.TryEnter(normalizedRoot);
        if (lease is null) return RefuseBusy(name, normalizedRoot);
        switch (name)
        {
            case "open":
            case "validate":
                return RunOpen(name, normalizedRoot);
            case "config":
                return RunConfig(normalizedRoot);
            case "resources":
                return RunResources(normalizedRoot, filter);
            case "dependencies":
                return RunDependencies(normalizedRoot);
            case "conflicts":
                return RunConflicts(normalizedRoot);
            default:
                return FailArgument(name, root, "unknown workspace command: " + (name.Length == 0 ? "(none)" : name));
        }
    }

    // ------------------------------------------------------------------ commands

    private static int RunOpen(string name, string root)
    {
        var open = name == "validate"
            ? NtlmodWorkspace.Validate(root)
            : NtlmodWorkspace.Open(root);
        var collector = new Collector();
        collector.AddWorkspace("workspace", open.Diagnostics, open.ExitCode);

        var doc = NewDocument(name, root, ExitInvalid);
        doc["workspace"] = WorkspaceNode(open);
        Finish(doc, collector, open.ExitCode);
        Write(doc);
        return LastExit(doc);
    }

    private static int RunConfig(string root)
    {
        var collector = new Collector();

        var load = NtlmodWorkspaceConfigService.Load(root);
        collector.AddConfig("config", load.Diagnostics, load.ExitCode);

        var environment = NtlmodWorkspaceConfigService.ValidateEnvironment(root);
        var loadDiagnosticKeys = load.Diagnostics.Select(ConfigDiagnosticKey).ToHashSet(StringComparer.Ordinal);
        collector.AddConfig("environment",
            environment.Diagnostics.Where(d => !loadDiagnosticKeys.Contains(ConfigDiagnosticKey(d))), 0);

        var doc = NewDocument("config", root, ExitInvalid);
        doc["config"] = new JsonObject
        {
            ["found"] = load.Exists,
            ["exitCode"] = load.ExitCode,
            ["schemaVersion"] = load.Config?.SchemaVersion,
            ["workspaceId"] = load.Config?.WorkspaceId,
            ["displayName"] = load.Config?.DisplayName,
            ["environment"] = EnvironmentReferenceNode(load.Config?.Environment),
        };
        doc["environment"] = new JsonObject
        {
            ["status"] = environment.Status.ToString(),
            ["configured"] = environment.IsConfigured,
            ["verified"] = environment.Ok,
            ["normalizedRoot"] = environment.NormalizedRoot,
            ["problem"] = environment.Problem,
        };
        Finish(doc, collector, load.ExitCode);
        Write(doc);
        return LastExit(doc);
    }

    private static int RunResources(string root, string? filter)
    {
        string? prefix = null;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            if (!NtlmodWorkspacePaths.TryNormalizeRelative(filter, out var normalizedFilter, out var filterError))
                return FailArgument("resources", root, "invalid --workspace-filter: " + filterError);
            prefix = normalizedFilter;
        }

        var collector = new Collector();
        var open = NtlmodWorkspace.Open(root);
        collector.AddWorkspace("workspace", open.Diagnostics, open.ExitCode);

        // BuildIndex is a pure in-memory scan; it never writes the cache file. A read-only query that
        // wanted a rebuilt cache would have to call LoadOrRebuild explicitly, which this command refuses.
        var manager = new NtlmodResourceManager(root, open);
        var index = manager.BuildIndex();
        // BuildIndex stores the returned index diagnostics on the manager too; collect the shared
        // snapshot once to avoid duplicate JSON diagnostics.
        collector.AddWorkspace("index", index.Diagnostics, 0);

        var records = new JsonArray();
        var emitted = 0;
        foreach (var record in index.Records)
        {
            if (prefix is not null && !MatchesPrefix(record.Path, prefix)) continue;
            records.Add(ResourceNode(record));
            emitted++;
        }

        var doc = NewDocument("resources", root, ExitInvalid);
        doc["workspace"] = WorkspaceNode(open);
        doc["resources"] = new JsonObject
        {
            ["filter"] = prefix,
            ["total"] = index.Count,
            ["emitted"] = emitted,
            ["fileCount"] = index.FileCount,
            ["directoryCount"] = index.DirectoryCount,
            ["declaredCount"] = index.DeclaredCount,
            ["missingCount"] = index.MissingCount,
            ["errorCount"] = index.ErrorCount,
            ["warningCount"] = index.WarningCount,
            ["cacheStale"] = index.CacheStale,
            ["staleCount"] = index.StaleCount,
            ["cacheWritten"] = false,
            ["records"] = records,
        };
        Finish(doc, collector, open.ExitCode);
        Write(doc);
        return LastExit(doc);
    }

    private static int RunDependencies(string root)
    {
        var collector = new Collector();
        var open = NtlmodWorkspace.Open(root);
        collector.AddWorkspace("workspace", open.Diagnostics, open.ExitCode);

        var doc = NewDocument("dependencies", root, ExitInvalid);
        doc["workspace"] = WorkspaceNode(open);

        if (open.ExitCode >= 3)
        {
            // An unusable workspace has no trustworthy mod list, so resolution is not attempted; the
            // workspace diagnostics already explain why.
            doc["dependencies"] = null;
            Finish(doc, collector, open.ExitCode);
            Write(doc);
            return LastExit(doc);
        }

        var resolved = NtlmodDependencyResolver.Resolve(open.Mods);
        collector.AddWorkspace("dependencies", resolved.Diagnostics, resolved.ExitCode);
        doc["dependencies"] = DependencyNode(resolved);
        Finish(doc, collector, resolved.ExitCode);
        Write(doc);
        return LastExit(doc);
    }

    private static int RunConflicts(string root)
    {
        var collector = new Collector();
        var open = NtlmodWorkspace.Open(root);
        collector.AddWorkspace("workspace", open.Diagnostics, open.ExitCode);
        var doc = NewDocument("conflicts", root, ExitInvalid);
        doc["workspace"] = WorkspaceNode(open);

        if (open.ExitCode >= 3)
        {
            doc["conflicts"] = null;
            Finish(doc, collector, open.ExitCode);
            Write(doc);
            return LastExit(doc);
        }

        // BuildIndex is an in-memory scan. This CLI never loads/rebuilds the persistent cache.
        var index = new NtlmodResourceManager(root, open).BuildIndex();
        collector.AddWorkspace("index", index.Diagnostics, 0);
        var analysis = NtlmodWorkspaceCoexistenceAnalyzer.Analyze(open.Mods, index);
        foreach (var diagnostic in analysis.Diagnostics)
        {
            collector.Add("coexistence", diagnostic.Code, (int)diagnostic.Severity, diagnostic.Severity.ToString(),
                diagnostic.Message, diagnostic.ResourcePath, diagnostic.ModIds.FirstOrDefault(), diagnostic.Fatal);
        }

        var items = new JsonArray();
        foreach (var diagnostic in analysis.Diagnostics)
        {
            var ids = new JsonArray();
            foreach (var id in diagnostic.ModIds) ids.Add(id);
            var directories = new JsonArray();
            foreach (var directory in diagnostic.ModDirectories) directories.Add(directory);
            items.Add(new JsonObject
            {
                ["code"] = diagnostic.Code,
                ["severity"] = diagnostic.Severity.ToString(),
                ["fatal"] = diagnostic.Fatal,
                ["message"] = diagnostic.Message,
                ["resourcePath"] = diagnostic.ResourcePath,
                ["dependencyId"] = diagnostic.DependencyId,
                ["modIds"] = ids,
                ["modDirectories"] = directories,
                ["priorityWinnerDirectory"] = diagnostic.PriorityWinnerDirectory,
                ["priorityLoserDirectory"] = diagnostic.PriorityLoserDirectory,
            });
        }
        doc["conflicts"] = new JsonObject
        {
            ["proposedPolicy"] = true,
            ["analysisOnly"] = true,
            ["diagnosticCount"] = items.Count,
            ["errorCount"] = analysis.ErrorCount,
            ["warningCount"] = analysis.WarningCount,
            ["infoCount"] = analysis.InfoCount,
            ["diagnostics"] = items,
        };
        Finish(doc, collector, open.ExitCode);
        Write(doc);
        return LastExit(doc);
    }

    // ------------------------------------------------------------------ JSON builders

    private static JsonObject WorkspaceNode(NtlmodWorkspaceOpenResult open)
    {
        var mods = new JsonArray();
        foreach (var mod in open.Mods)
        {
            var deps = new JsonArray();
            foreach (var dependency in mod.Dependencies)
            {
                deps.Add(new JsonObject
                {
                    ["id"] = dependency.Id,
                    ["constraint"] = dependency.VersionText ?? dependency.Range?.Text,
                    ["optional"] = dependency.Optional,
                });
            }

            mods.Add(new JsonObject
            {
                ["directory"] = mod.DirectoryName,
                ["id"] = mod.Id,
                ["version"] = mod.Version,
                ["ok"] = mod.Ok,
                ["manifest"] = mod.Manifest is null ? null : mod.DirectoryName + "/ntlmod.json",
                ["dependencies"] = deps,
            });
        }

        var unknown = new JsonArray();
        foreach (var entry in open.UnknownTopLevelEntries) unknown.Add(entry);

        return new JsonObject
        {
            ["exitCode"] = open.ExitCode,
            ["metadataPresent"] = open.MetadataPresent,
            ["structureValid"] = open.StructureValid,
            ["metadata"] = MetadataNode(open.Metadata),
            ["mods"] = mods,
            ["unknownTopLevelEntries"] = unknown,
        };
    }

    private static JsonObject? MetadataNode(NtlmodWorkspaceMetadata? metadata)
    {
        if (metadata is null) return null;
        return new JsonObject
        {
            ["schemaVersion"] = metadata.SchemaVersion,
            ["workspaceId"] = metadata.WorkspaceId,
            ["displayName"] = metadata.DisplayName,
            ["createdBy"] = metadata.CreatedBy,
            ["game"] = metadata.Game is null ? null : new JsonObject
            {
                ["kind"] = metadata.Game.Kind,
                ["gameRoot"] = metadata.Game.GameRoot,
                ["dataWin"] = metadata.Game.DataWin,
            },
        };
    }

    private static JsonObject? EnvironmentReferenceNode(NtlmodWorkspaceEnvironment? environment)
    {
        if (environment is null) return null;
        return new JsonObject
        {
            ["kind"] = environment.Kind,
            ["gameRoot"] = environment.GameRoot,
            ["dataWin"] = environment.DataWin,
        };
    }

    private static JsonObject ResourceNode(NtlmodWorkspaceResourceRecord record) => new()
    {
        ["path"] = record.Path,
        ["kind"] = record.Kind.ToString(),
        ["length"] = record.Length,
        ["declared"] = record.DeclaredByManifest,
        ["caseOnly"] = record.CaseOnlyMatch,
        ["cacheStale"] = record.CacheStale,
        ["sha256"] = record.Sha256,
    };

    private static JsonObject DependencyNode(NtlmodDependencyResolutionResult resolved)
    {
        var nodes = new JsonArray();
        var edges = new JsonArray();
        var cycles = new JsonArray();
        var order = resolved.Graph?.TopologicalOrder();

        if (resolved.Graph is { } graph)
        {
            foreach (var node in graph.Nodes.Values.OrderBy(n => n.ModId, StringComparer.Ordinal))
            {
                var direct = new JsonArray();
                foreach (var id in node.DirectDependencyIds) direct.Add(id);
                nodes.Add(new JsonObject
                {
                    ["id"] = node.ModId,
                    ["version"] = node.Version,
                    ["directory"] = node.Mod.DirectoryName,
                    ["ok"] = node.Mod.Ok,
                    ["direct"] = direct,
                });
            }

            foreach (var edge in graph.Edges)
            {
                edges.Add(new JsonObject
                {
                    ["from"] = edge.From,
                    ["to"] = edge.To,
                    ["constraint"] = edge.ConstraintText,
                    ["optional"] = edge.Optional,
                    ["target"] = edge.HasTarget,
                    ["satisfied"] = edge.Satisfied,
                });
            }

            foreach (var cycle in graph.FindCycles())
            {
                var path = new JsonArray();
                foreach (var id in cycle) path.Add(id);
                cycles.Add(path);
            }
        }

        var topological = new JsonArray();
        if (order is not null)
            foreach (var id in order) topological.Add(id);

        return new JsonObject
        {
            ["exitCode"] = resolved.ExitCode,
            ["recordCount"] = resolved.ResolvedCount + resolved.UnresolvedCount,
            ["resolvedCount"] = resolved.ResolvedCount,
            ["unresolvedCount"] = resolved.UnresolvedCount,
            ["nodes"] = nodes,
            ["edges"] = edges,
            ["missing"] = StringListMapNode(resolved.Missing),
            ["optionalMissing"] = StringListMapNode(resolved.OptionalMissing),
            ["versionMismatches"] = ListOfVersionMismatch(resolved),
            ["invalidConstraints"] = ListOfInvalidConstraint(resolved),
            ["duplicateDependencies"] = ListOfDuplicate(resolved),
            ["selfDependencies"] = StringListNode(resolved.SelfDependencies),
            ["cycles"] = cycles,
            ["topologicalOrder"] = order is null ? null : topological,
        };
    }

    private static JsonObject StringListMapNode(IReadOnlyDictionary<string, IReadOnlyList<string>> map)
    {
        var obj = new JsonObject();
        foreach (var pair in map.OrderBy(p => p.Key, StringComparer.Ordinal))
            obj[pair.Key] = StringListNode(pair.Value);
        return obj;
    }

    private static JsonArray StringListNode(IReadOnlyList<string> values)
    {
        var arr = new JsonArray();
        foreach (var value in values) arr.Add(value);
        return arr;
    }

    private static JsonArray ListOfVersionMismatch(NtlmodDependencyResolutionResult resolved)
    {
        var arr = new JsonArray();
        foreach (var item in resolved.VersionMismatches)
        {
            arr.Add(new JsonObject
            {
                ["requester"] = item.Requester,
                ["dependency"] = item.DependencyId,
                ["constraint"] = item.ConstraintText,
                ["actualVersion"] = item.ActualVersion,
            });
        }
        return arr;
    }

    private static JsonArray ListOfInvalidConstraint(NtlmodDependencyResolutionResult resolved)
    {
        var arr = new JsonArray();
        foreach (var item in resolved.InvalidConstraints)
        {
            arr.Add(new JsonObject
            {
                ["requester"] = item.Requester,
                ["dependency"] = item.DependencyId,
                ["constraint"] = item.ConstraintText,
                ["error"] = item.Error,
            });
        }
        return arr;
    }

    private static JsonArray ListOfDuplicate(NtlmodDependencyResolutionResult resolved)
    {
        var arr = new JsonArray();
        foreach (var item in resolved.DuplicateDependencies)
        {
            arr.Add(new JsonObject
            {
                ["mod"] = item.ModId,
                ["dependency"] = item.DependencyId,
                ["count"] = item.Count,
            });
        }
        return arr;
    }

    // ------------------------------------------------------------------ diagnostics and exit codes

    private sealed class Collector
    {
        public JsonArray Items { get; } = new();
        private int _exitCode;

        public void AddWorkspace(string source, IEnumerable<NtlmodWorkspaceDiagnostic> diagnostics, int serviceExit)
        {
            foreach (var d in diagnostics)
                Add(source, d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Path, d.ModId, d.Fatal);
            Absorb(serviceExit);
        }

        public void AddConfig(string source, IEnumerable<NtlmodWorkspaceConfigDiagnostic> diagnostics, int serviceExit)
        {
            foreach (var d in diagnostics)
                Add(source, d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Path, null, d.Fatal);
            Absorb(serviceExit);
        }

        public void Add(string source, string code, int severity, string severityText, string message,
            string? path, string? modId, bool fatal)
        {
            Items.Add(new JsonObject
            {
                ["source"] = source,
                ["code"] = code,
                ["severity"] = severityText,
                ["fatal"] = fatal,
                ["message"] = message,
                ["path"] = path,
                ["modId"] = modId,
            });

            // Services have different exit-code scales (Workspace/Dependency use 0/2/3; Resource
            // Manager has none; Config diagnostics carry no process result). Normalize diagnostics
            // here so a service returning 0 cannot hide an Error from another participating service.
            var mapped = IsIoFailureCode(code)
                ? ExitInternal
                : severity >= 2 || fatal
                    ? ExitInvalid
                    : ExitUsableWithDiagnostics;
            if (mapped > _exitCode) _exitCode = mapped;
        }

        private void Absorb(int serviceExit)
        {
            var mapped = serviceExit >= ExitInternal ? ExitInternal
                : serviceExit >= ExitInvalid ? ExitInvalid
                : serviceExit == ExitUsableWithDiagnostics ? ExitUsableWithDiagnostics
                : ExitClean;
            if (mapped > _exitCode) _exitCode = mapped;
        }

        public int ExitCode => _exitCode;
    }

    private static bool IsIoFailureCode(string code) => code is
        NtlmodWorkspaceCodes.ReadFailed
        or NtlmodWorkspaceCodes.WriteFailed
        or NtlmodWorkspaceCodes.CreateFailed
        or NtlmodWorkspaceCodes.CleanupFailed
        or NtlmodWorkspaceCodes.CreateRollbackFailed
        or NtlmodWorkspaceConfigCodes.ReadFailed
        or NtlmodWorkspaceConfigCodes.WriteFailed
        or NtlmodWorkspaceConfigCodes.CleanupFailed
        or NtlmodResourceCodes.IndexUnreadable
        or NtlmodResourceCodes.IndexWriteFailed
        or NtlmodResourceCodes.ReadFailed
        or NtlmodResourceCodes.WriteFailed
        or NtlmodResourceCodes.CleanupFailed
        or NtlmodWorkspaceInstallerCodes.IoFailure
        or NtlmodArchiveCodes.PackIo
        or NtlmodArchiveCodes.PackInternal
        or NtlmodArchiveCodes.ExtractIo
        or NtlmodArchiveCodes.ExtractInternal
        or NtlmodArchiveCodes.ExtractCleanupFailed
        or NtlmodManifestCodes.IoRead
        or NtlmodManifestCodes.IoLocked
        or NtlmodContainerCodes.Unreadable
        or NtlmodMigrationCodes.OutputWriteFailed
        or "MIG-IO"
        or "MIG-CLEANUP";

    private static string ConfigDiagnosticKey(NtlmodWorkspaceConfigDiagnostic diagnostic)
        => (int)diagnostic.Severity + "\0" + diagnostic.Code + "\0" + (diagnostic.Path ?? "")
            + "\0" + diagnostic.Fatal + "\0" + diagnostic.Message;

    private static void Finish(JsonObject doc, Collector collector, int serviceExit)
    {
        doc["diagnostics"] = collector.Items;
        doc["diagnosticCount"] = collector.Items.Count;
        var exit = collector.ExitCode;
        if (serviceExit >= ExitInternal && exit < ExitInternal) exit = ExitInternal;
        else if (serviceExit >= ExitInvalid && exit < ExitInvalid) exit = ExitInvalid;
        else if (serviceExit == ExitUsableWithDiagnostics && exit < ExitUsableWithDiagnostics)
            exit = ExitUsableWithDiagnostics;
        SetExit(doc, exit);
    }

    private static int LastExit(JsonObject doc)
        => doc["exitCode"]?.GetValue<int>() ?? ExitInternal;

    private static JsonObject NewDocument(string command, string? root, int exit) => new()
    {
        ["tool"] = ToolName,
        ["command"] = command,
        ["readOnly"] = true,
        ["root"] = root,
        ["exitCode"] = exit,
        ["workspace"] = null,
        ["config"] = null,
        ["environment"] = null,
        ["resources"] = null,
        ["dependencies"] = null,
        ["conflicts"] = null,
        ["diagnostics"] = new JsonArray(),
        ["diagnosticCount"] = 0,
    };

    private static void SetExit(JsonObject doc, int exit) => doc["exitCode"] = exit;

    private static void AddRaw(JsonObject doc, string source, string code, string severity, string message,
        string? path, string? modId, bool fatal)
    {
        if (doc["diagnostics"] is not JsonArray items) return;
        items.Add(new JsonObject
        {
            ["source"] = source,
            ["code"] = code,
            ["severity"] = severity,
            ["fatal"] = fatal,
            ["message"] = message,
            ["path"] = path,
            ["modId"] = modId,
        });
        doc["diagnosticCount"] = items.Count;
    }

    private static int FailArgument(string command, string? root, string message)
    {
        var doc = NewDocument(command, root, ExitInvalid);
        AddRaw(doc, "cli", NtlmodWorkspaceCodes.InvalidArgument, "Error", message, null, null, true);
        SetExit(doc, ExitInvalid);
        Write(doc);
        return ExitInvalid;
    }

    private static string ShortCommand(string? command) => command switch
    {
        "workspace-open" => "open",
        "workspace-validate" => "validate",
        "workspace-config" => "config",
        "workspace-resources" => "resources",
        "workspace-dependencies" => "dependencies",
        "workspace-conflicts" => "conflicts",
        _ => command ?? "",
    };

    private static bool MatchesPrefix(string path, string prefix)
        => path.Length == prefix.Length
            ? string.Equals(path, prefix, StringComparison.Ordinal)
            : path.Length > prefix.Length
              && path.StartsWith(prefix, StringComparison.Ordinal)
              && path[prefix.Length] == '/';

    private static void Write(JsonObject doc)
        => Console.Out.WriteLine(doc.ToJsonString(OutputOptions));
}
