// Isolated command line for workspace writes and NTLMOD operations. Proposed, P3-R9.
// The GUI forwards these switches before handling any options that can modify a game installation.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Neutraled.Builder;

public static partial class WorkspaceCli
{
    private static readonly JsonSerializerOptions ResultOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static JsonNode? Json<T>(T value) => JsonSerializer.SerializeToNode(value, ResultOptions);

    // Unlike the general game CLI there are no implicit command, target or force defaults.
    // The existing read-only switches may still receive --game but must never consult it.
    internal static int RunArguments(string[] args)
    {
        var command = CliCatalog.MainCommandSwitch(args) ?? "";
        bool package = command.StartsWith("--ntlmod-", StringComparison.Ordinal);
        var name = command.StartsWith("--workspace-", StringComparison.Ordinal) ? command[12..] : command.TrimStart('-');
        var doc = NewDocument(name, null, ExitInvalid);
        if (package) doc["tool"] = "ntlmod";
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var collector = new Collector();

        int Fail(string message, string code = NtlmodWorkspaceCodes.InvalidArgument, int exit = ExitInvalid)
        {
            AddRaw(doc, "cli", code, exit == ExitInternal ? "Fatal" : "Error", message, null, null, true);
            SetExit(doc, exit);
            Write(doc);
            return exit;
        }

        try
        {
            if (!package && !command.StartsWith("--workspace-", StringComparison.Ordinal))
                return Fail("use one workspace or NTLMOD command without other commands");
            bool query = command is "--workspace-open" or "--workspace-validate" or "--workspace-config"
                or "--workspace-conflicts" or "--workspace-resources" or "--workspace-dependencies";
            for (int i = 0; i < args.Length; i++)
            {
                var key = args[i];
                bool allowed = key == command || key switch
                {
                    "--json" or "--lang" => true,
                    "--game" => query,
                    "--workspace-filter" => command == "--workspace-resources",
                    "--name" => command == "--workspace-create",
                    "--workspace-package" => command is "--workspace-install" or "--workspace-update" or "--workspace-install-check",
                    "--mod-id" => command is "--workspace-update" or "--workspace-uninstall"
                        or "--workspace-install-check" or "--workspace-installed",
                    "--out" => command is "--ntlmod-pack" or "--ntlmod-extract" or "--ntlmod-migrate" or "--ntlmod-convert",
                    _ => false,
                };
                if (!allowed || !options.TryAdd(key, "")) return Fail("unsupported, mixed or duplicate argument");
                if (key == "--json") continue;
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
                    return Fail("a nonempty value is required for " + key);
                options[key] = args[i];
            }

            if (!options.TryGetValue(command, out var raw)) return Fail("an explicit input is required");
            if (query) return Run(command[2..], raw, options.GetValueOrDefault("--workspace-filter"));
            var input = LocalPath(raw);
            doc["root"] = package ? null : input;
            if (package) doc["input"] = input;
            string? id = options.GetValueOrDefault("--mod-id");
            var file = options.TryGetValue("--workspace-package", out var source) ? LocalPath(source) : null;
            var output = options.TryGetValue("--out", out var destination) ? LocalPath(destination) : null;
            if (file is null && command is "--workspace-install" or "--workspace-update" or "--workspace-install-check")
                return Fail("--workspace-package PACKAGE is required");
            if (id is null && command is "--workspace-update" or "--workspace-uninstall")
                return Fail("--mod-id ID is required");
            if (output is null && command is "--ntlmod-pack" or "--ntlmod-extract" or "--ntlmod-convert")
                return Fail("--out PATH is required");

            bool readOnly = command is "--workspace-install-check" or "--workspace-installed" or "--ntlmod-manifest"
                or "--ntlmod-check" or "--ntlmod-integrity" || (command == "--ntlmod-migrate" && output is null);
            doc["readOnly"] = readOnly;
            if (!SafePath(input) || (file != null && !SafePath(file)) ||
                (output != null && (!SafePath(output) || WorkspaceCoordination.IsProtectedOutput(output))))
                return Fail("unsafe, inaccessible or workspace-protected path", "CLI-UNSAFE-PATH");
            if (output != null && Path.GetDirectoryName(output) is null)
                return Fail("an output must have a parent directory");
            if (output != null) doc["output"] = output;
            int exit;
            switch (command)
            {
                case "--workspace-create":
                    if (Path.GetDirectoryName(input) is null || WorkspaceCoordination.IsProtectedOutput(input))
                        return Fail("invalid workspace location", "CLI-UNSAFE-PATH");
                    var created = NtlmodWorkspace.Create(input, new NtlmodWorkspaceMetadata
                    {
                        WorkspaceId = Guid.NewGuid().ToString("N"),
                        DisplayName = options.GetValueOrDefault("--name") ?? Path.GetFileName(input),
                        CreatedBy = ToolName,
                    });
                    doc["changed"] = created.Created;
                    doc["workspace"] = WorkspaceNode(created.Open);
                    exit = created.Created ? created.Open.ExitCode : ExitInvalid;
                    collector.AddWorkspace("workspace", created.Open.Diagnostics, exit);
                    break;

                case "--workspace-installed":
                case "--workspace-install-check":
                    var status = command == "--workspace-installed"
                        ? NtlmodWorkspaceInstaller.Installed(input, id)
                        : NtlmodWorkspaceInstaller.Check(input, file, id);
                    doc["installation"] = Json(status);
                    ReportInstaller(collector, status.Diagnostics);
                    if (status.Allowed && !status.CanActivate && (status.ModId != null || status.Managed.Count > 0))
                        collector.Add("activation", "CLI-ACTIVATION-BLOCKED", 1, "Warning",
                            "the storage check succeeded but the projected Mod set cannot be activated",
                            null, status.ModId, false);
                    exit = status.ExitCode;
                    break;

                case "--workspace-install":
                case "--workspace-update":
                case "--workspace-uninstall":
                case "--workspace-recover":
                    // No preflight token. Every operation obtains its own write lease and rechecks disk state.
                    var result = command switch
                    {
                        "--workspace-install" => NtlmodWorkspaceInstaller.Install(input, file),
                        "--workspace-update" => NtlmodWorkspaceInstaller.Update(input, id, file),
                        "--workspace-uninstall" => NtlmodWorkspaceInstaller.Uninstall(input, id),
                        _ => NtlmodWorkspaceInstaller.Recover(input),
                    };
                    doc["changed"] = result.Changed;
                    doc["recovered"] = result.Recovered;
                    doc["modId"] = result.ModId;
                    doc["version"] = result.Version;
                    doc["targetDirectory"] = result.TargetDirectory;
                    doc["conflicts"] = Json(result.Conflicts);
                    ReportInstaller(collector, result.Diagnostics);
                    exit = result.ExitCode;
                    break;

                case "--ntlmod-manifest":
                {
                    using var manifestStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (manifestStream.Length > NtlmodContainerLimits.Default.MaxManifestBytes)
                        return Fail("manifest exceeds the package manifest size limit", NtlmodContainerCodes.ManifestSize);
                    var bytes = new byte[(int)manifestStream.Length];
                    manifestStream.ReadExactly(bytes);
                    var manifest = NtlmodManifestReader.FromBytes(bytes, input);
                    ManifestDetails(doc, collector, manifest);
                    exit = manifest.Ok ? ExitClean : ExitInvalid;
                    break;
                }

                case "--ntlmod-check":
                case "--ntlmod-integrity":
                    exit = InspectPackage(input, command == "--ntlmod-integrity", doc, collector);
                    break;

                case "--ntlmod-pack":
                    var packed = NtlmodPack.Pack(input, Path.Combine(input, NtlmodManifestFormat.FileName), output);
                    doc["changed"] = packed.OutputCreated;
                    doc["pack"] = Json(new { packed.Sha256, packed.BytesWritten, packed.EntryNames, verified = packed.Verification?.Ok });
                    ReportArchive(collector, "pack", packed.Diagnostics);
                    exit = packed.Ok ? ExitClean : ExitInvalid;
                    break;

                case "--ntlmod-extract":
                    var extracted = NtlmodExtract.Extract(input, Path.GetDirectoryName(output), output);
                    doc["changed"] = extracted.Published;
                    doc["extract"] = Json(new { extracted.TotalBytes, extracted.Files, extracted.StagingCleanupFailed });
                    ReportArchive(collector, "extract", extracted.Diagnostics);
                    exit = extracted.Ok ? ExitClean : ExitInvalid;
                    break;

                case "--ntlmod-migrate":
                case "--ntlmod-convert":
                    exit = Migrate(input, output, command == "--ntlmod-convert", doc, collector);
                    break;
                default:
                    return Fail("unsupported command");
            }
            Finish(doc, collector, exit);
            Write(doc);
            return LastExit(doc);
        }
        catch (ArgumentException) { return Fail("invalid path or argument"); }
        catch (FileNotFoundException) { return Fail("input file not found", "CLI-INPUT-MISSING"); }
        catch (DirectoryNotFoundException) { return Fail("directory not found", "CLI-INPUT-MISSING"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail("command failed (" + ex.GetType().Name + ")", "CLI-INTERNAL", ExitInternal);
        }
    }

    private static string LocalPath(string raw)
    {
        if (OperatingSystem.IsWindows() && (raw.StartsWith(@"\\", StringComparison.Ordinal) ||
            (Path.IsPathRooted(raw) && !Path.IsPathFullyQualified(raw))))
            throw new ArgumentException("ambiguous or device path");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        if (OperatingSystem.IsWindows() && (full.StartsWith(@"\\", StringComparison.Ordinal)
            || full.AsSpan(Path.GetPathRoot(full)!.Length).Contains(':')))
            throw new ArgumentException("device path or alternate data stream");
        return full;
    }

    private static bool SafePath(string path)
    {
        if (!WorkspaceCoordination.SafeAncestors(path)) return false;
        return NtlmodArchivePaths.TryGetAttributes(path, out var attrs, out var error)
            ? !NtlmodArchivePaths.IsReparsePoint(attrs) : error is null;
    }

    private static void ReportInstaller(Collector collector, IEnumerable<NtlmodWorkspaceInstallDiagnostic> diagnostics)
    {
        foreach (var d in diagnostics)
            collector.Add("installer", d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Path, d.ModId, d.Fatal);
    }

    private static void ReportArchive(Collector collector, string source, IEnumerable<NtlmodArchiveDiagnostic> diagnostics)
    {
        foreach (var d in diagnostics)
            collector.Add(source, d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Entry, null, d.Fatal);
    }

    private static void ManifestDetails(JsonObject doc, Collector collector, NtlmodManifestReadResult result)
    {
        doc["manifest"] = Json(new
        {
            result.Ok, result.SchemaValid, result.VersionAccepted,
            result.Manifest?.ManifestVersion, result.Manifest?.Id, result.Manifest?.Version,
        });
        foreach (var d in result.Diagnostics)
            collector.Add("manifest", d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Pointer, result.Manifest?.Id, d.Fatal);
    }

    private static int InspectPackage(string input, bool snapshot, JsonObject doc, Collector collector)
    {
        // Bind indexing and hashing to the very same open package, without trusting a cache.
        using var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        var container = NtlmodContainerReader.Open(stream, input);
        var index = NtlmodResourceIndex.Build(container);
        doc["container"] = Json(new
        {
            container.Opened, container.IsZip64, container.FileLength, container.ManifestIsLegacy,
            container.ManifestEntryName, index.FileCount, index.DeclaredCount,
        });
        if (container.Manifest is { } manifest) ManifestDetails(doc, collector, manifest);
        foreach (var d in container.Diagnostics.Union(index.Diagnostics))
            collector.Add("container", d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Entry, null, d.Fatal);
        if (!container.Ok) return ExitInvalid;
        if (!container.ManifestIsLegacy && !NtlmodPackageResources.Validate(container, out var reason))
            collector.Add("resources", "CLI-RESOURCE-MISMATCH", 2, "Error", reason ?? "resource mismatch",
                null, container.Manifest?.Manifest?.Id, true);
        var integrity = NtlmodIntegrity.BuildFromStream(stream, container);
        doc["integrity"] = Json(new { verified = integrity.Ok, integrity.FileCount, integrity.Snapshot?.TotalBytes });
        if (snapshot && integrity.ToJson() is { } text) doc["snapshot"] = JsonNode.Parse(text);
        foreach (var failure in integrity.Failures)
            collector.Add("integrity", failure.Code, 2, "Error", failure.Message, failure.Path, null, true);
        return integrity.Ok ? ExitClean : ExitInvalid;
    }

    private static int Migrate(string input, string? output, bool convert, JsonObject doc, Collector collector)
    {
        using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        var plan = NtlmodLegacyManifestMigrator.FromContainerFile(input);
        doc["migration"] = Json(new
        {
            status = plan.StatusText, plan.IsAppliable, plan.SourceContainerUnchanged,
            plan.LegacyManifestSha256, plan.ResourcePaths, plan.UnmappedFields, plan.DependencyIds,
            diagnostics = plan.Diagnostics,
        });
        foreach (var d in plan.Diagnostics)
            collector.Add("migration", d.Code, (int)d.Severity, d.Severity.ToString(), d.Message, d.Entry ?? d.Pointer, null,
                d.Severity == NtlmodMigrationSeverity.Error);
        if (plan.CandidateValidation is { } validation) ManifestDetails(doc, collector, validation);
        if (!plan.IsAppliable || !plan.SourceContainerUnchanged) return ExitInvalid;
        if (output is null) return ExitClean;
        if (convert)
        {
            var result = NtlmodLegacyImport.Convert(source, plan, output);
            doc["changed"] = result.Published;
            doc["conversion"] = Json(result);
            ReportArchive(collector, "conversion", result.Diagnostics);
            return result.Published && result.CleanupComplete ? ExitClean : ExitInvalid;
        }
        var write = NtlmodLegacyManifestMigrator.WriteCandidate(plan, output);
        doc["changed"] = write.Ok;
        if (!write.Ok)
            collector.Add("migration", write.Code ?? NtlmodMigrationCodes.OutputWriteFailed, 2,
                "Error", write.Message ?? "candidate write failed", output, null, true);
        return write.Ok ? ExitClean : ExitInvalid;
    }
}
