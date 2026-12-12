// Neutraled.Builder.NtlmodWorkspaceCoexistence - read-only Task149 conflict analysis.
//
// This is a Proposed analysis model, not an approved load-order or overwrite policy. It consumes
// the existing workspace/manifest/resource models, never modifies them, and never treats a reported
// potential override as authorization to install or replace bytes.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Neutraled.Builder;

public static class NtlmodWorkspaceCoexistenceCodes
{
    public const string InvalidInput = "COEX-INVALID-INPUT";
    public const string ResourceIndexMismatch = "COEX-RESOURCE-INDEX-MISMATCH";
    public const string PriorityUnknownMod = "COEX-PRIORITY-UNKNOWN-MOD";
    public const string DuplicateModIdentity = "COEX-DUPLICATE-MOD-ID";
    public const string ResourcePathInvalid = "COEX-RESOURCE-PATH-INVALID";
    public const string ResourceDeclarationDuplicate = "COEX-RESOURCE-DECLARATION-DUPLICATE";
    public const string ResourceDeclarationCaseConflict = "COEX-RESOURCE-DECLARATION-CASE-CONFLICT";
    public const string ResourceConflict = "COEX-RESOURCE-CONFLICT";
    public const string ResourceCaseConflict = "COEX-RESOURCE-CASE-CONFLICT";
    public const string ResourceMissing = "COEX-RESOURCE-MISSING";
    public const string PotentialOverride = "COEX-OVERRIDE-POTENTIAL";
    public const string PriorityTie = "COEX-PRIORITY-TIE";
    public const string ManifestConflict = "COEX-MANIFEST-CONFLICT";
}

/// <summary>A stable, read-only diagnostic emitted by the Task149 analyzer.</summary>
public sealed class NtlmodWorkspaceCoexistenceDiagnostic
{
    public string Code { get; init; } = "";
    public NtlmodWorkspaceSeverity Severity { get; init; } = NtlmodWorkspaceSeverity.Warning;
    public bool Fatal { get; init; }
    public string Message { get; init; } = "";
    public string? ResourcePath { get; init; }
    public string? DependencyId { get; init; }
    public string? PriorityWinnerDirectory { get; init; }
    public string? PriorityLoserDirectory { get; init; }
    public IReadOnlyList<string> ModIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ModDirectories { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Result of deterministic, read-only Task149 analysis. Dependency diagnostics are also available
/// in their original Task145 result so callers can retain its complete graph and typed findings.
/// </summary>
public sealed class NtlmodWorkspaceCoexistenceResult
{
    public IReadOnlyList<NtlmodWorkspaceCoexistenceDiagnostic> Diagnostics { get; init; } =
        Array.Empty<NtlmodWorkspaceCoexistenceDiagnostic>();

    public NtlmodDependencyResolutionResult DependencyResolution { get; init; } =
        new NtlmodDependencyResolutionResult();

    public int ErrorCount => Diagnostics.Count(d => d.Severity is NtlmodWorkspaceSeverity.Error or NtlmodWorkspaceSeverity.Fatal);
    public int WarningCount => Diagnostics.Count(d => d.Severity == NtlmodWorkspaceSeverity.Warning);
    public int InfoCount => Diagnostics.Count(d => d.Severity == NtlmodWorkspaceSeverity.Info);
    public bool Ok => ErrorCount == 0;
}

/// <summary>
/// Pure Task149 analyzer. It examines validated Task143 Mod objects and optional in-memory Task144
/// resource-index data. It performs no filesystem access, writes, extraction, cache load, or policy
/// decision. Any priority result is explicitly potential and cannot authorize an overwrite.
///
/// Priority values are keyed by the workspace-relative Mod DirectoryName, not by installation order.
/// A missing or tied priority never selects a winner.
/// </summary>
public static class NtlmodWorkspaceCoexistenceAnalyzer
{
    private sealed class ResourceUse
    {
        public required NtlmodWorkspaceMod Mod { get; init; }
        public required string Path { get; init; }
    }

    private static readonly StringComparer IdentityComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static NtlmodWorkspaceCoexistenceResult Analyze(
        IReadOnlyList<NtlmodWorkspaceMod>? mods,
        NtlmodWorkspaceResourceIndex? resourceIndex = null,
        IReadOnlyDictionary<string, int>? priorityByDirectory = null)
    {
        var diagnostics = new List<NtlmodWorkspaceCoexistenceDiagnostic>();
        var usable = new List<NtlmodWorkspaceMod>();
        var identities = new List<NtlmodWorkspaceMod>();
        var priorities = new Dictionary<string, int>(StringComparer.Ordinal);

        if (mods is null)
        {
            Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.InvalidInput, NtlmodWorkspaceSeverity.Error,
                "workspace Mod collection is null");
        }
        else
        {
            foreach (var mod in mods)
            {
                if (mod is null)
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.InvalidInput, NtlmodWorkspaceSeverity.Error,
                        "workspace Mod collection contains a null entry");
                    continue;
                }

                // Workspace.Open marks both directories unusable when validated manifests
                // share an identity. Retain this evidence only for identity diagnostics.
                if ((mod.Ok || mod.ManifestResult is { Ok: true } read && ReferenceEquals(read.Manifest, mod.Manifest))
                    && !string.IsNullOrWhiteSpace(mod.Id) && !string.IsNullOrWhiteSpace(mod.DirectoryName))
                    identities.Add(mod);

                if (!mod.Ok || mod.Manifest is null || string.IsNullOrWhiteSpace(mod.DirectoryName)
                    || string.IsNullOrWhiteSpace(mod.Id))
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.InvalidInput, NtlmodWorkspaceSeverity.Error,
                        "workspace Mod '" + mod.DirectoryName + "' is not validated or has no usable manifest identity",
                        modIds: NonEmpty(mod.Id), modDirectories: NonEmpty(mod.DirectoryName));
                    continue;
                }
                usable.Add(mod);
            }
        }

        if (priorityByDirectory is not null)
        {
            foreach (var pair in priorityByDirectory.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.InvalidInput, NtlmodWorkspaceSeverity.Error,
                        "priority input contains an empty Mod DirectoryName");
                    continue;
                }
                if (!usable.Any(m => string.Equals(m.DirectoryName, pair.Key, StringComparison.Ordinal)))
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.PriorityUnknownMod, NtlmodWorkspaceSeverity.Warning,
                        "priority was supplied for unknown Mod directory '" + pair.Key + "'",
                        modDirectories: new[] { pair.Key });
                    continue;
                }
                priorities[pair.Key] = pair.Value;
            }
        }

        var identityGroups = identities
            .GroupBy(m => m.Id, IdentityComparer)
            .Where(g => g.Select(m => m.DirectoryName).Distinct(StringComparer.Ordinal).Count() > 1)
            .OrderBy(g => g.Key, IdentityComparer)
            .ThenBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in identityGroups)
        {
            var groupMods = OrderMods(group);
            Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.DuplicateModIdentity, NtlmodWorkspaceSeverity.Error,
                "Mod identity '" + group.Key + "' is present in multiple workspace directories",
                modIds: groupMods.Select(m => m.Id), modDirectories: groupMods.Select(m => m.DirectoryName));
        }

        var resourceUses = new List<ResourceUse>();
        foreach (var mod in OrderMods(usable))
        {
            var validDeclarations = new List<ResourceUse>();
            foreach (var declaration in mod.Manifest!.Resources)
            {
                if (!NtlmodManifestPathRules.TryNormalize(declaration.Path, out var normalized, out var error))
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourcePathInvalid, NtlmodWorkspaceSeverity.Error,
                        "Mod '" + mod.Id + "' declares an invalid resource path: " + (error ?? "invalid path"),
                        resourcePath: declaration.Path, modIds: new[] { mod.Id }, modDirectories: new[] { mod.DirectoryName });
                    continue;
                }
                validDeclarations.Add(new ResourceUse { Mod = mod, Path = normalized });
            }

            foreach (var pathGroup in validDeclarations.GroupBy(r => r.Path, PathComparer)
                         .OrderBy(g => g.Key, PathComparer).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var spellings = pathGroup.Select(r => r.Path).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                if (pathGroup.Count() > 1)
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourceDeclarationDuplicate, NtlmodWorkspaceSeverity.Error,
                        "Mod '" + mod.Id + "' declares the same resource path more than once",
                        resourcePath: spellings[0], modIds: new[] { mod.Id }, modDirectories: new[] { mod.DirectoryName });
                }
                if (spellings.Length > 1)
                {
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourceDeclarationCaseConflict, NtlmodWorkspaceSeverity.Error,
                        "Mod '" + mod.Id + "' declares resource paths that differ only by case",
                        resourcePath: string.Join(" | ", spellings), modIds: new[] { mod.Id }, modDirectories: new[] { mod.DirectoryName });
                }
                resourceUses.AddRange(pathGroup);
            }
        }

        foreach (var pathGroup in resourceUses
                     .GroupBy(r => r.Path, PathComparer)
                     .OrderBy(g => g.Key, PathComparer).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var distinctMods = pathGroup.GroupBy(r => r.Mod.DirectoryName, StringComparer.Ordinal)
                .Select(g => g.First()).ToArray();
            if (distinctMods.Length < 2) continue;

            var spellings = distinctMods.Select(r => r.Path).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            var groupMods = OrderMods(distinctMods.Select(r => r.Mod));
            if (spellings.Length == 1)
            {
                Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourceConflict, NtlmodWorkspaceSeverity.Error,
                    "multiple Mods declare the same resource path; no overwrite strategy is applied",
                    resourcePath: spellings[0], modIds: groupMods.Select(m => m.Id), modDirectories: groupMods.Select(m => m.DirectoryName));
            }
            else
            {
                Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourceCaseConflict, NtlmodWorkspaceSeverity.Error,
                    "Mods declare resource paths that differ only by case",
                    resourcePath: string.Join(" | ", spellings), modIds: groupMods.Select(m => m.Id), modDirectories: groupMods.Select(m => m.DirectoryName));
            }
            AddPriorityAnalysis(diagnostics, groupMods, spellings[0], priorities);
        }

        AddMissingResources(diagnostics, usable, resourceIndex);
        AddManifestConflicts(diagnostics, usable);

        var dependencyResolution = NtlmodDependencyResolver.Resolve(usable);
        foreach (var dependencyDiagnostic in dependencyResolution.Diagnostics)
        {
            var directories = usable.Where(m => string.Equals(m.Id, dependencyDiagnostic.ModId, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.DirectoryName).Distinct(StringComparer.Ordinal).OrderBy(d => d, StringComparer.Ordinal).ToArray();
            Add(diagnostics, dependencyDiagnostic.Code, dependencyDiagnostic.Severity,
                dependencyDiagnostic.Message, dependencyDiagnostic.Path, dependencyDiagnostic.ModId,
                dependencyDiagnostic.Fatal, modIds: NonEmpty(dependencyDiagnostic.ModId), modDirectories: directories);
        }

        diagnostics.Sort(DiagnosticOrder);
        return new NtlmodWorkspaceCoexistenceResult
        {
            Diagnostics = diagnostics.ToArray(),
            DependencyResolution = dependencyResolution,
        };
    }

    private static void AddMissingResources(
        List<NtlmodWorkspaceCoexistenceDiagnostic> diagnostics,
        IReadOnlyList<NtlmodWorkspaceMod> mods,
        NtlmodWorkspaceResourceIndex? index)
    {
        if (index is null) return;

        if (mods.Count > 0 && !IndexMatchesWorkspace(index.RootPath, mods[0].RootPath))
        {
            Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourceIndexMismatch, NtlmodWorkspaceSeverity.Warning,
                "resource index root does not match the supplied workspace Mods; missing-resource findings were omitted");
            return;
        }

        var byDirectory = mods.GroupBy(m => m.DirectoryName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => OrderMods(g).First(), StringComparer.Ordinal);
        foreach (var record in index.Records.Where(r => r.Kind == NtlmodResourceKind.Missing && r.DeclaredByManifest)
                     .OrderBy(r => r.Path, StringComparer.Ordinal))
        {
            var owner = FindOwner(record.Path, byDirectory);
            if (owner is null) continue;
            var ownerPrefix = ModResourcePrefix(owner.DirectoryName);
            var relative = record.Path.Substring(ownerPrefix.Length);
            var optional = owner.Manifest!.Resources.Any(r =>
                NtlmodManifestPathRules.TryNormalize(r.Path, out var normalized, out _)
                && string.Equals(normalized, relative, StringComparison.OrdinalIgnoreCase) && r.Optional);
            Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ResourceMissing,
                optional ? NtlmodWorkspaceSeverity.Warning : NtlmodWorkspaceSeverity.Error,
                optional ? "optional declared resource is missing from the Mod directory" : "required declared resource is missing from the Mod directory",
                resourcePath: relative, modIds: new[] { owner.Id }, modDirectories: new[] { owner.DirectoryName });
        }
    }

    private static NtlmodWorkspaceMod? FindOwner(string path, IReadOnlyDictionary<string, NtlmodWorkspaceMod> byDirectory)
    {
        foreach (var mod in byDirectory.Values.OrderByDescending(m => m.DirectoryName.Length).ThenBy(m => m.DirectoryName, StringComparer.Ordinal))
        {
            if (path.StartsWith(ModResourcePrefix(mod.DirectoryName), StringComparison.Ordinal)) return mod;
        }
        return null;
    }

    private static string ModResourcePrefix(string directoryName) =>
        directoryName.StartsWith(NtlmodWorkspaceLayout.ModsDirectoryName + "/", StringComparison.Ordinal)
            ? directoryName.TrimEnd('/') + "/"
            : NtlmodWorkspaceLayout.ModsDirectoryName + "/" + directoryName.Trim('/') + "/";

    private static bool IndexMatchesWorkspace(string indexRoot, string modRoot)
    {
        try
        {
            var workspaceRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(modRoot, "..", ".."));
            var normalizedIndex = System.IO.Path.GetFullPath(indexRoot);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(System.IO.Path.TrimEndingDirectorySeparator(workspaceRoot),
                System.IO.Path.TrimEndingDirectorySeparator(normalizedIndex), comparison);
        }
        catch
        {
            return false;
        }
    }

    private static void AddManifestConflicts(
        List<NtlmodWorkspaceCoexistenceDiagnostic> diagnostics,
        IReadOnlyList<NtlmodWorkspaceMod> mods)
    {
        var byId = mods.GroupBy(m => m.Id, IdentityComparer).ToDictionary(g => g.Key, g => OrderMods(g), IdentityComparer);
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in OrderMods(mods))
        {
            foreach (var declaration in source.Manifest!.Conflicts.OrderBy(c => c.Id, StringComparer.Ordinal)
                         .ThenBy(c => c.VersionText, StringComparer.Ordinal))
            {
                if (!byId.TryGetValue(declaration.Id, out var candidates)) continue;
                foreach (var target in candidates)
                {
                    if (string.Equals(source.DirectoryName, target.DirectoryName, StringComparison.Ordinal)) continue;
                    if (declaration.Range is not null && target.ParsedVersion is { } parsedVersion
                        && !declaration.Range.Allows(parsedVersion)) continue;

                    var dirs = new[] { source.DirectoryName, target.DirectoryName }.OrderBy(d => d, StringComparer.Ordinal).ToArray();
                    var key = string.Join("\0", dirs);
                    if (!emitted.Add(key)) continue;
                    var ids = new[] { source.Id, target.Id }.Distinct(IdentityComparer).OrderBy(i => i, IdentityComparer).ThenBy(i => i, StringComparer.Ordinal).ToArray();
                    Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.ManifestConflict, NtlmodWorkspaceSeverity.Error,
                        "a Mod manifest declares the other installed Mod as incompatible",
                        dependencyId: target.Id, modIds: ids, modDirectories: dirs);
                }
            }
        }
    }

    private static void AddPriorityAnalysis(
        List<NtlmodWorkspaceCoexistenceDiagnostic> diagnostics,
        IReadOnlyList<NtlmodWorkspaceMod> mods,
        string resourcePath,
        IReadOnlyDictionary<string, int> priorities)
    {
        for (var i = 0; i < mods.Count; i++)
        for (var j = i + 1; j < mods.Count; j++)
        {
            var left = mods[i];
            var right = mods[j];
            if (!priorities.TryGetValue(left.DirectoryName, out var leftPriority)
                || !priorities.TryGetValue(right.DirectoryName, out var rightPriority)) continue;

            if (leftPriority == rightPriority)
            {
                Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.PriorityTie, NtlmodWorkspaceSeverity.Warning,
                    "Mods have equal explicit priority for this conflict; no winner is selected",
                    resourcePath, modIds: new[] { left.Id, right.Id }, modDirectories: new[] { left.DirectoryName, right.DirectoryName });
                continue;
            }

            var higher = leftPriority > rightPriority ? left : right;
            var lower = ReferenceEquals(higher, left) ? right : left;
            Add(diagnostics, NtlmodWorkspaceCoexistenceCodes.PotentialOverride, NtlmodWorkspaceSeverity.Info,
                "priority suggests '" + higher.DirectoryName + "' may take precedence over '" + lower.DirectoryName
                + "' for this resource; this is analysis only and grants no overwrite permission",
                resourcePath, modIds: new[] { higher.Id, lower.Id }, modDirectories: new[] { higher.DirectoryName, lower.DirectoryName },
                priorityWinnerDirectory: higher.DirectoryName, priorityLoserDirectory: lower.DirectoryName);
        }
    }

    private static List<NtlmodWorkspaceMod> OrderMods(IEnumerable<NtlmodWorkspaceMod> mods) => mods
        .OrderBy(m => m.Id, IdentityComparer).ThenBy(m => m.Id, StringComparer.Ordinal)
        .ThenBy(m => m.DirectoryName, StringComparer.Ordinal).ThenBy(m => m.Version, StringComparer.Ordinal).ToList();

    private static int DiagnosticOrder(NtlmodWorkspaceCoexistenceDiagnostic left, NtlmodWorkspaceCoexistenceDiagnostic right)
    {
        var value = string.CompareOrdinal(left.Code, right.Code);
        if (value != 0) return value;
        value = string.CompareOrdinal(left.ResourcePath, right.ResourcePath);
        if (value != 0) return value;
        value = string.CompareOrdinal(left.DependencyId, right.DependencyId);
        if (value != 0) return value;
        value = string.CompareOrdinal(string.Join("\0", left.ModDirectories), string.Join("\0", right.ModDirectories));
        return value != 0 ? value : string.CompareOrdinal(left.Message, right.Message);
    }

    private static string[] NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? Array.Empty<string>() : new[] { value };

    private static void Add(
        List<NtlmodWorkspaceCoexistenceDiagnostic> diagnostics,
        string code,
        NtlmodWorkspaceSeverity severity,
        string message,
        string? resourcePath = null,
        string? dependencyId = null,
        bool fatal = false,
        IEnumerable<string>? modIds = null,
        IEnumerable<string>? modDirectories = null,
        string? priorityWinnerDirectory = null,
        string? priorityLoserDirectory = null)
    {
        diagnostics.Add(new NtlmodWorkspaceCoexistenceDiagnostic
        {
            Code = code,
            Severity = severity,
            Fatal = fatal,
            Message = message,
            ResourcePath = resourcePath,
            DependencyId = dependencyId,
            PriorityWinnerDirectory = priorityWinnerDirectory,
            PriorityLoserDirectory = priorityLoserDirectory,
            ModIds = (modIds ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            ModDirectories = (modDirectories ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray(),
        });
    }
}
