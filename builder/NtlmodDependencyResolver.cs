// Neutraled.Builder.NtlmodDependencyResolver - in-memory dependency resolution and graph queries
// for the P3-R5 mod workspace (Task145).
//
// Status: Proposed - Not Approved - Not Frozen (P3-R5).
//
// Scope:
//   * pure in-memory: this file never touches the file system and never parses a manifest; it
//     consumes the already-parsed NtlmodWorkspaceMod model from NtlmodWorkspaceModel.cs;
//   * every version decision is delegated to NtlmodSemVer / NtlmodVersionRange (Task137/138) - the
//     range grammar is not re-implemented here and manifest text is never re-read;
//   * deterministic: modules and dependency ids are processed in Ordinal order, so the same set of
//     mods supplied in a different list order yields the same graph, diagnostics and topological
//     order; every query returns Ordinal-sorted sequences;
//   * the available set is exactly the supplied workspace mods keyed by manifest.Id. A dependency
//     whose id is absent from that set is DEP-MISSING when required and DEP-OPTIONAL-MISSING (an
//     info, never a failure) when optional.
//
// Exit codes (same scale as NtlmodWorkspaceOpenResult):
//   0 = every required dependency is present and version-satisfied;
//   2 = no error, but warnings/info are present (duplicate dependency, optional missing);
//   3 = at least one DEP-MISSING / DEP-VERSION-MISMATCH / DEP-INVALID-CONSTRAINT / DEP-SELF /
//       DEP-CYCLE / DEP-DUPLICATE-MOD-ID / DEP-INVALID-INPUT error.
//
// Explicit modelling decisions (tested by tools/dependency-resolver-test.ps1):
//   * a self-dependency is reported once as DEP-SELF and contributes NO graph edge; because the
//     invalid self-loop is removed, TopologicalOrder() stays well-defined for such a graph;
//   * FindCycles() reports the cycles closed by back edges of a depth-first traversal of the
//     multi-module edges. Every reported path is a real simple cycle, rotated so that the
//     Ordinal-smallest id comes first and with the first id repeated at the end (for example
//     ["a","b","c","a"]), and duplicate paths are removed. It is NOT a full simple-cycle
//     enumeration: a simple cycle that no back edge closes is not reported (for example
//     a->b, b->c, c->a, a->c reports a->b->c->a but not a->c->a). The guaranteed contract is
//     "non-empty exactly when the graph is cyclic", which TopologicalOrder() relies on;
//   * TopologicalOrder() returns null exactly when FindCycles() is non-empty (Kahn's algorithm
//     cannot drain every node); ties are broken by Ordinal id so the order is deterministic;
//   * Edges keeps one entry per distinct dependency id of a mod (the first declaration wins; extra
//     occurrences are DEP-DUPLICATE warnings). Edges whose target is absent from the graph are
//     retained with HasTarget=false and are ignored by traversal/order queries.

using System;
using System.Collections.Generic;
using System.Text;

namespace Neutraled.Builder;

/// <summary>One module vertex of a dependency graph. Immutable view over a parsed workspace mod.</summary>
public sealed class NtlmodDependencyNode
{
    /// <summary>Manifest id of the module (the graph key).</summary>
    public string ModId { get; init; } = "";

    /// <summary>The workspace mod this vertex was built from.</summary>
    public NtlmodWorkspaceMod Mod { get; init; } = new();

    /// <summary>Manifest version text (may be empty for a hand-built mod).</summary>
    public string Version => Mod.Version;

    /// <summary>Parsed manifest version, or null when the version text was not valid SemVer.</summary>
    public NtlmodSemVer? ParsedVersion => Mod.ParsedVersion;

    /// <summary>Declared dependencies in manifest order (duplicates included).</summary>
    public IReadOnlyList<NtlmodDependency> DeclaredDependencies => Mod.Dependencies;

    /// <summary>Distinct dependency ids whose target exists in this graph (Ordinal-sorted).</summary>
    public IReadOnlyList<string> DirectDependencyIds { get; init; } = Array.Empty<string>();

    public override string ToString() => Version.Length == 0 ? ModId : ModId + "@" + Version;
}

/// <summary>One declared dependency edge. Present even when the target module is not installed.</summary>
public sealed class NtlmodDependencyEdge
{
    public string From { get; init; } = "";
    public string To { get; init; } = "";

    /// <summary>Raw manifest constraint text, null when the manifest declared no version.</summary>
    public string? ConstraintText { get; init; }

    public bool Optional { get; init; }

    /// <summary>True when <see cref="To"/> is a vertex of this graph.</summary>
    public bool HasTarget { get; init; }

    /// <summary>True when the target exists and its version satisfies the constraint (and the constraint parsed).</summary>
    public bool Satisfied { get; init; }

    public override string ToString()
    {
        var text = From + " -> " + To;
        if (ConstraintText is not null) text += " (" + ConstraintText + ")";
        if (Optional) text += " [optional]";
        return text;
    }
}

/// <summary>A dependency whose installed version does not satisfy the declared constraint.</summary>
public sealed class NtlmodDependencyVersionMismatch
{
    public string Requester { get; init; } = "";
    public string DependencyId { get; init; } = "";
    public string? ConstraintText { get; init; }
    public string ActualVersion { get; init; } = "";

    public override string ToString() =>
        Requester + " requires " + DependencyId + " '" + (ConstraintText ?? "*") + "' but found '" + ActualVersion + "'";
}

/// <summary>A dependency constraint that neither the manifest reader nor the resolver could parse.</summary>
public sealed class NtlmodDependencyInvalidConstraint
{
    public string Requester { get; init; } = "";
    public string DependencyId { get; init; } = "";
    public string ConstraintText { get; init; } = "";
    public string Error { get; init; } = "";

    public override string ToString() =>
        Requester + " requires " + DependencyId + " '" + ConstraintText + "': " + Error;
}

/// <summary>A dependency id declared more than once by the same module.</summary>
public sealed class NtlmodDependencyDuplicate
{
    public string ModId { get; init; } = "";
    public string DependencyId { get; init; } = "";
    public int Count { get; init; }

    public override string ToString() => ModId + " declares " + DependencyId + " " + Count + " times";
}

/// <summary>
/// Immutable dependency graph: vertices keyed by manifest id, one entry per distinct declared
/// dependency per module, deterministic Ordinal ordering for every query.
/// </summary>
public sealed class NtlmodDependencyGraph
{
    private readonly SortedDictionary<string, NtlmodDependencyNode> _nodes;
    private readonly IReadOnlyList<NtlmodDependencyEdge> _edges;
    private readonly Dictionary<string, List<string>> _forward = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _reverse = new(StringComparer.Ordinal);

    internal NtlmodDependencyGraph(SortedDictionary<string, NtlmodDependencyNode> nodes, List<NtlmodDependencyEdge> edges)
    {
        _nodes = nodes;
        _edges = edges;

        foreach (var id in nodes.Keys)
        {
            _forward[id] = new List<string>();
            _reverse[id] = new List<string>();
        }

        foreach (var edge in edges)
        {
            if (!edge.HasTarget || !_nodes.ContainsKey(edge.To)) continue;
            if (string.Equals(edge.From, edge.To, StringComparison.Ordinal)) continue; // DEP-SELF, not an edge
            _forward[edge.From].Add(edge.To);
            _reverse[edge.To].Add(edge.From);
        }

        foreach (var id in nodes.Keys)
        {
            Normalize(_forward[id]);
            Normalize(_reverse[id]);
        }
    }

    /// <summary>Vertices keyed by manifest id, enumerated in Ordinal id order.</summary>
    public IReadOnlyDictionary<string, NtlmodDependencyNode> Nodes => _nodes;

    /// <summary>Every declared dependency (after collapsing duplicates), in deterministic order.</summary>
    public IReadOnlyList<NtlmodDependencyEdge> Edges => _edges;

    /// <summary>Number of vertices.</summary>
    public int Count => _nodes.Count;

    public bool Contains(string? modId) => modId is not null && _nodes.ContainsKey(modId);

    /// <summary>Direct dependency ids of <paramref name="modId"/> present in the graph, Ordinal-sorted and distinct.</summary>
    public IReadOnlyList<string> GetDirect(string? modId)
        => modId is not null && _forward.TryGetValue(modId, out var direct) ? direct.ToArray() : Array.Empty<string>();

    /// <summary>
    /// Every module reachable from <paramref name="modId"/> through one or more dependency edges,
    /// excluding the start id itself, Ordinal-sorted and distinct.
    /// </summary>
    public IReadOnlyList<string> GetTransitive(string? modId)
        => Traverse(modId, _forward);

    /// <summary>Direct reverse dependents of <paramref name="modId"/> (modules declaring it directly), Ordinal-sorted.</summary>
    public IReadOnlyList<string> GetReverse(string? modId)
        => modId is not null && _reverse.TryGetValue(modId, out var reverse) ? reverse.ToArray() : Array.Empty<string>();

    /// <summary>All modules that reach <paramref name="modId"/> transitively, excluding the id itself.</summary>
    public IReadOnlyList<string> GetTransitiveReverse(string? modId)
        => Traverse(modId, _reverse);

    /// <summary>
    /// Dependency cycles closed by back edges of a depth-first traversal. Each path is a real simple
    /// cycle whose first id is repeated at the end (for example ["a","b","c","a"]); duplicate paths
    /// are removed and the order is deterministic. This is not a full simple-cycle enumeration: a
    /// cycle that no back edge closes is not listed. The list is non-empty exactly when the graph is
    /// cyclic, and <see cref="TopologicalOrder"/> returns null in that same case.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> FindCycles()
    {
        var cycles = new List<IReadOnlyList<string>>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1 = on stack, 2 = finished
        var path = new List<string>();
        var pathIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        // A long, acyclic chain can exhaust the CLR stack before a cycle is ever reached.
        // Save each next-neighbour index explicitly, preserving the original DFS order.
        var frames = new Stack<(string Id, int Next)>();
        void Push(string id)
        {
            state[id] = 1;
            pathIndex[id] = path.Count;
            path.Add(id);
            frames.Push((id, 0));
        }
        foreach (var start in _nodes.Keys)
        {
            if (state.ContainsKey(start)) continue;
            Push(start);
            while (frames.TryPop(out var frame))
            {
                var (id, offset) = frame;
                if (offset == _forward[id].Count)
                {
                    state[id] = 2;
                    path.RemoveAt(path.Count - 1);
                    pathIndex.Remove(id);
                    continue;
                }
                frames.Push((id, offset + 1));
                var next = _forward[id][offset];
                if (!state.TryGetValue(next, out var nextState)) Push(next);
                else if (nextState == 1)
                {
                    int from = pathIndex[next];
                    var cycle = path.GetRange(from, path.Count - from);
                    cycle.Add(next);
                    var canonical = CanonicalCycle(cycle);
                    if (keys.Add(string.Join("\u0001", canonical))) cycles.Add(canonical);
                }
            }
        }
        return cycles;
    }

    /// <summary>Existing graph order along From -> To edges (dependents first). Null on cycles.</summary>
    public IReadOnlyList<string>? TopologicalOrder() => Order(_forward);

    /// <summary>Activation order (dependencies first). Ordinal ties, null on cycles.
    /// The caller must separately check required dependencies and compatibility.</summary>
    public IReadOnlyList<string>? DependencyFirstOrder() => Order(_reverse);

    private IReadOnlyList<string>? Order(Dictionary<string, List<string>> adjacency)
    {
        var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in _nodes.Keys) inDegree[id] = 0;
        foreach (var id in _nodes.Keys)
            foreach (var next in adjacency[id])
                inDegree[next]++;

        var ready = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in _nodes.Keys)
            if (inDegree[id] == 0) ready.Add(id);

        var order = new List<string>(_nodes.Count);
        while (ready.Count > 0)
        {
            var id = ready.Min!;
            ready.Remove(id);
            order.Add(id);
            foreach (var next in adjacency[id])
            {
                var remaining = inDegree[next] - 1;
                inDegree[next] = remaining;
                if (remaining == 0) ready.Add(next);
            }
        }

        return order.Count == _nodes.Count ? order.ToArray() : null;
    }

    private IReadOnlyList<string> Traverse(string? modId, Dictionary<string, List<string>> adjacency)
    {
        if (modId is null || !adjacency.TryGetValue(modId, out var first)) return Array.Empty<string>();

        var visited = new HashSet<string>(StringComparer.Ordinal) { modId };
        var queue = new Queue<string>();
        foreach (var next in first)
            if (visited.Add(next)) queue.Enqueue(next);

        var result = new List<string>();
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            result.Add(id);
            foreach (var next in adjacency[id])
                if (visited.Add(next)) queue.Enqueue(next);
        }

        result.Sort(StringComparer.Ordinal);
        return result.ToArray();
    }

    private static void Normalize(List<string> ids)
    {
        ids.Sort(StringComparer.Ordinal);
        for (var i = ids.Count - 1; i > 0; i--)
            if (string.Equals(ids[i], ids[i - 1], StringComparison.Ordinal)) ids.RemoveAt(i);
    }

    private static IReadOnlyList<string> CanonicalCycle(List<string> cycle)
    {
        // cycle[0] == cycle[^1]; rotate the open part so the Ordinal-smallest id comes first.
        var length = cycle.Count - 1;
        var start = 0;
        for (var i = 1; i < length; i++)
            if (string.CompareOrdinal(cycle[i], cycle[start]) < 0) start = i;

        var canonical = new List<string>(cycle.Count);
        for (var i = 0; i < length; i++) canonical.Add(cycle[(start + i) % length]);
        canonical.Add(canonical[0]);
        return canonical;
    }
}

/// <summary>Result of <see cref="NtlmodDependencyResolver.Resolve"/>.</summary>
public sealed class NtlmodDependencyResolutionResult
{
    /// <summary>0 = fully resolved, 2 = warnings/info only, 3 = at least one dependency error.</summary>
    public int ExitCode { get; init; }

    public bool Ok => ExitCode == 0;

    /// <summary>The dependency graph; never null (empty for an empty input list or a null input).</summary>
    public NtlmodDependencyGraph? Graph { get; init; }

    /// <summary>Required dependency id -&gt; Ordinal-sorted modules that require it.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Missing { get; init; } =
        new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>Optional dependency id -&gt; modules that declared it; informational, never a failure.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> OptionalMissing { get; init; } =
        new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public IReadOnlyList<NtlmodDependencyVersionMismatch> VersionMismatches { get; init; } =
        Array.Empty<NtlmodDependencyVersionMismatch>();

    public IReadOnlyList<NtlmodDependencyInvalidConstraint> InvalidConstraints { get; init; } =
        Array.Empty<NtlmodDependencyInvalidConstraint>();

    public IReadOnlyList<NtlmodDependencyDuplicate> DuplicateDependencies { get; init; } =
        Array.Empty<NtlmodDependencyDuplicate>();

    /// <summary>Modules that declare a dependency on themselves, Ordinal-sorted.</summary>
    public IReadOnlyList<string> SelfDependencies { get; init; } = Array.Empty<string>();

    /// <summary>Detected cycles, each a full path with the first id repeated at the end.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Cycles { get; init; } = Array.Empty<IReadOnlyList<string>>();

    public IReadOnlyList<NtlmodWorkspaceDiagnostic> Diagnostics { get; init; } =
        Array.Empty<NtlmodWorkspaceDiagnostic>();

    /// <summary>Graph vertices with no unresolved required dependency (cycle members count as unresolved).</summary>
    public int ResolvedCount { get; init; }

    /// <summary>Graph vertices with at least one unresolved required dependency.</summary>
    public int UnresolvedCount { get; init; }

    public int ErrorCount => CountSeverity(NtlmodWorkspaceSeverity.Error) + CountSeverity(NtlmodWorkspaceSeverity.Fatal);
    public int WarningCount => CountSeverity(NtlmodWorkspaceSeverity.Warning);
    public int InfoCount => CountSeverity(NtlmodWorkspaceSeverity.Info);

    private int CountSeverity(NtlmodWorkspaceSeverity severity)
    {
        var count = 0;
        foreach (var diagnostic in Diagnostics) if (diagnostic.Severity == severity) count++;
        return count;
    }
}

/// <summary>
/// Stateless, pure in-memory dependency resolver for Task145. It reuses NtlmodSemVer /
/// NtlmodVersionRange for every version decision and never reads a manifest or the disk.
/// </summary>
public static class NtlmodDependencyResolver
{
    /// <summary>Resolve the supplied workspace mods. Never throws and never touches the file system.</summary>
    public static NtlmodDependencyResolutionResult Resolve(IReadOnlyList<NtlmodWorkspaceMod>? mods)
    {
        var diagnostics = new List<NtlmodWorkspaceDiagnostic>();
        var missing = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var optionalMissing = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var versionMismatches = new List<NtlmodDependencyVersionMismatch>();
        var invalidConstraints = new List<NtlmodDependencyInvalidConstraint>();
        var duplicateDependencies = new List<NtlmodDependencyDuplicate>();
        var selfDependencies = new SortedSet<string>(StringComparer.Ordinal);
        var unresolved = new HashSet<string>(StringComparer.Ordinal);

        var inputWasNull = mods is null;
        var input = mods ?? Array.Empty<NtlmodWorkspaceMod>();

        // Canonical iteration order: id, then directory name, then version, then the original index.
        // This keeps the "first wins" decision for a duplicated manifest id and every emitted
        // diagnostic independent of caller order (the index only separates otherwise equal entries).
        var ordered = new List<(NtlmodWorkspaceMod Mod, int Index)>(input.Count);
        for (var i = 0; i < input.Count; i++)
            if (input[i] is not null) ordered.Add((input[i], i));
        ordered.Sort(static (left, right) =>
        {
            var byId = string.CompareOrdinal(left.Mod.Id, right.Mod.Id);
            if (byId != 0) return byId;
            var byDirectory = string.CompareOrdinal(left.Mod.DirectoryName, right.Mod.DirectoryName);
            if (byDirectory != 0) return byDirectory;
            var byVersion = string.CompareOrdinal(left.Mod.Version, right.Mod.Version);
            return byVersion != 0 ? byVersion : left.Index.CompareTo(right.Index);
        });

        if (inputWasNull)
            diagnostics.Add(Diagnostic(NtlmodDependencyCodes.InvalidInput, NtlmodWorkspaceSeverity.Error, null,
                "dependency resolution input is null"));

        var byId = new Dictionary<string, NtlmodWorkspaceMod>(StringComparer.Ordinal);
        var nodes = new SortedDictionary<string, NtlmodDependencyNode>(StringComparer.Ordinal);
        var edges = new List<NtlmodDependencyEdge>();

        foreach (var entry in ordered)
        {
            var mod = entry.Mod;
            var id = mod.Id;
            if (string.IsNullOrWhiteSpace(id))
            {
                diagnostics.Add(Diagnostic(NtlmodDependencyCodes.InvalidInput, NtlmodWorkspaceSeverity.Error, null,
                    "workspace mod '" + mod.DirectoryName + "' has no usable manifest id and is not resolved"));
                continue;
            }

            if (byId.ContainsKey(id))
            {
                var kept = byId[id];
                diagnostics.Add(Diagnostic(NtlmodDependencyCodes.DuplicateModId, NtlmodWorkspaceSeverity.Error, id,
                    "mod id '" + id + "' is declared by more than one workspace mod (kept '" +
                    kept.DirectoryName + "@" + kept.Version + "', ignored '" + mod.DirectoryName + "@" + mod.Version + "')"));
                continue;
            }

            byId[id] = mod;
        }

        foreach (var pair in byId)
        {
            var id = pair.Key;
            var mod = pair.Value;

            // Collapse repeated ids inside one manifest; the first declaration wins. This is a
            // warning because every occurrence of the same id resolves to the same installed mod.
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var first = new Dictionary<string, NtlmodDependency>(StringComparer.Ordinal);
            foreach (var dependency in mod.Dependencies)
            {
                if (dependency is null) continue;
                var dependencyId = dependency.Id ?? "";
                counts.TryGetValue(dependencyId, out var count);
                counts[dependencyId] = count + 1;
                if (!first.ContainsKey(dependencyId)) first[dependencyId] = dependency;
            }

            var duplicated = new List<string>();
            foreach (var entry in counts) if (entry.Value > 1) duplicated.Add(entry.Key);
            duplicated.Sort(StringComparer.Ordinal);
            foreach (var dependencyId in duplicated)
            {
                duplicateDependencies.Add(new NtlmodDependencyDuplicate
                {
                    ModId = id,
                    DependencyId = dependencyId,
                    Count = counts[dependencyId],
                });
                diagnostics.Add(Diagnostic(NtlmodDependencyCodes.DuplicateDependency, NtlmodWorkspaceSeverity.Warning, id,
                    "mod '" + id + "' declares dependency '" + dependencyId + "' " + counts[dependencyId] +
                    " times; the first declaration is used"));
            }

            var dependencyIds = new List<string>(first.Keys);
            dependencyIds.Sort(StringComparer.Ordinal);
            var direct = new List<string>(dependencyIds.Count);

            foreach (var dependencyId in dependencyIds)
            {
                if (dependencyId.Length == 0)
                {
                    diagnostics.Add(Diagnostic(NtlmodDependencyCodes.InvalidInput, NtlmodWorkspaceSeverity.Error, id,
                        "mod '" + id + "' declares a dependency with an empty id"));
                    unresolved.Add(id);
                    continue;
                }

                var dependency = first[dependencyId];

                if (string.Equals(dependencyId, id, StringComparison.OrdinalIgnoreCase))
                {
                    selfDependencies.Add(id);
                    unresolved.Add(id);
                    diagnostics.Add(Diagnostic(NtlmodDependencyCodes.SelfDependency, NtlmodWorkspaceSeverity.Error, id,
                        "mod '" + id + "' declares a dependency on itself"));
                    continue;
                }

                var constraintText = dependency.VersionText;
                var range = dependency.Range;
                var constraintInvalid = false;

                // The manifest reader leaves Range null when parsing failed; a hand-built model can
                // do the same. Re-attempt the documented fallback, then fail with a stable code.
                if (range is null && !string.IsNullOrWhiteSpace(constraintText))
                {
                    if (NtlmodVersionRange.TryParse(constraintText, out var parsedRange, out var rangeError))
                    {
                        range = parsedRange;
                    }
                    else
                    {
                        constraintInvalid = true;
                        var error = rangeError ?? "invalid version range";
                        invalidConstraints.Add(new NtlmodDependencyInvalidConstraint
                        {
                            Requester = id,
                            DependencyId = dependencyId,
                            ConstraintText = constraintText!,
                            Error = error,
                        });
                        diagnostics.Add(Diagnostic(NtlmodDependencyCodes.InvalidConstraint, NtlmodWorkspaceSeverity.Error, id,
                            "mod '" + id + "' declares an invalid version constraint '" + constraintText +
                            "' for dependency '" + dependencyId + "': " + error));
                        unresolved.Add(id);
                    }
                }

                if (!byId.TryGetValue(dependencyId, out var target))
                {
                    if (dependency.Optional)
                    {
                        AddRequester(optionalMissing, dependencyId, id);
                        diagnostics.Add(Diagnostic(NtlmodDependencyCodes.OptionalMissing, NtlmodWorkspaceSeverity.Info, id,
                            "optional dependency '" + dependencyId + "' of mod '" + id + "' is not installed"));
                    }
                    else
                    {
                        AddRequester(missing, dependencyId, id);
                        diagnostics.Add(Diagnostic(NtlmodDependencyCodes.MissingDependency, NtlmodWorkspaceSeverity.Error, id,
                            "mod '" + id + "' requires '" + dependencyId + "' which is not installed"));
                        unresolved.Add(id);
                    }

                    edges.Add(new NtlmodDependencyEdge
                    {
                        From = id,
                        To = dependencyId,
                        ConstraintText = constraintText,
                        Optional = dependency.Optional,
                        HasTarget = false,
                        Satisfied = false,
                    });
                    continue;
                }

                direct.Add(dependencyId);
                var satisfied = false;
                if (!constraintInvalid)
                {
                    if (range is null)
                    {
                        // No constraint text at all means "any installed version".
                        satisfied = true;
                    }
                    else if (target.ParsedVersion is { } targetVersion && range.Allows(targetVersion))
                    {
                        satisfied = true;
                    }
                    else
                    {
                        versionMismatches.Add(new NtlmodDependencyVersionMismatch
                        {
                            Requester = id,
                            DependencyId = dependencyId,
                            ConstraintText = constraintText,
                            ActualVersion = target.Version,
                        });
                        diagnostics.Add(Diagnostic(NtlmodDependencyCodes.VersionMismatch, NtlmodWorkspaceSeverity.Error, id,
                            "mod '" + id + "' requires dependency '" + dependencyId + "' version '" +
                            (constraintText ?? "*") + "' but the installed version is '" + target.Version + "'"));
                        unresolved.Add(id);
                    }
                }

                edges.Add(new NtlmodDependencyEdge
                {
                    From = id,
                    To = dependencyId,
                    ConstraintText = constraintText,
                    Optional = dependency.Optional,
                    HasTarget = true,
                    Satisfied = satisfied,
                });
            }

            direct.Sort(StringComparer.Ordinal);
            nodes.Add(id, new NtlmodDependencyNode
            {
                ModId = id,
                Mod = mod,
                DirectDependencyIds = direct.ToArray(),
            });
        }

        var graph = new NtlmodDependencyGraph(nodes, edges);
        var cycles = graph.FindCycles();
        for (var i = 0; i < cycles.Count; i++)
        {
            var cycle = cycles[i];
            var builder = new StringBuilder();
            for (var j = 0; j < cycle.Count; j++)
            {
                if (j > 0) builder.Append(" -> ");
                builder.Append(cycle[j]);
            }
            diagnostics.Add(Diagnostic(NtlmodDependencyCodes.Cycle, NtlmodWorkspaceSeverity.Error, cycle[0],
                "dependency cycle detected: " + builder));
            for (var j = 0; j < cycle.Count - 1; j++) unresolved.Add(cycle[j]);
        }

        var hasError = false;
        var hasNotice = false;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Severity is NtlmodWorkspaceSeverity.Error or NtlmodWorkspaceSeverity.Fatal) hasError = true;
            else hasNotice = true;
        }

        var exitCode = hasError ? 3 : hasNotice ? 2 : 0;
        return new NtlmodDependencyResolutionResult
        {
            ExitCode = exitCode,
            Graph = graph,
            Missing = Freeze(missing),
            OptionalMissing = Freeze(optionalMissing),
            VersionMismatches = versionMismatches.ToArray(),
            InvalidConstraints = invalidConstraints.ToArray(),
            DuplicateDependencies = duplicateDependencies.ToArray(),
            SelfDependencies = new List<string>(selfDependencies).ToArray(),
            Cycles = new List<IReadOnlyList<string>>(cycles),
            Diagnostics = diagnostics.ToArray(),
            ResolvedCount = nodes.Count - unresolved.Count,
            UnresolvedCount = unresolved.Count,
        };
    }

    private static void AddRequester(SortedDictionary<string, SortedSet<string>> map, string dependencyId, string requester)
    {
        if (!map.TryGetValue(dependencyId, out var requesters))
        {
            requesters = new SortedSet<string>(StringComparer.Ordinal);
            map[dependencyId] = requesters;
        }
        requesters.Add(requester);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Freeze(
        SortedDictionary<string, SortedSet<string>> source)
    {
        var frozen = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var pair in source) frozen[pair.Key] = new List<string>(pair.Value).ToArray();
        return frozen;
    }

    private static NtlmodWorkspaceDiagnostic Diagnostic(
        string code, NtlmodWorkspaceSeverity severity, string? modId, string message)
        => new()
        {
            Code = code,
            Severity = severity,
            Message = message,
            ModId = modId,
            Fatal = severity is NtlmodWorkspaceSeverity.Error or NtlmodWorkspaceSeverity.Fatal,
        };
}
