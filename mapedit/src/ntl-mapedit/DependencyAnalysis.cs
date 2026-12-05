using System.Text;

namespace NtlMapEdit;

/// <summary>
/// Task 66: multi-hop dependency answers over the unified reference graph. The analyzer never mutates the
/// graph and never deletes anything: it returns the references it found, the depth they were found at, and
/// the families that were not scanned. An empty direction is "nothing found in the scanned range", never
/// "unused".
///
/// Why a separate cache key: the graph is an immutable snapshot, but walking it repeatedly for every click is
/// unnecessary. <see cref="GameData.TraceDependencies"/> keeps the last reports for this loaded data and
/// drops them whenever the graph is invalidated (GML scan completion, reload, dispose).
/// </summary>
internal enum DependencyDirection
{
    Forward,
    Reverse,
    Both,
}

/// <summary>One resource reached from the root, with its shortest hop distance.</summary>
internal sealed record DependencyNode(ResourceIdentity Identity, int Depth);

/// <summary>
/// A dependency answer for one root. Forward = resources the root points at; reverse = resources that point
/// at the root. Edges keep their original orientation (<see cref="ResourceReference.Source"/> to
/// <see cref="ResourceReference.Target"/>), so a reverse answer still reads as "who -> root".
/// </summary>
internal sealed record DependencyReport(
    ResourceIdentity Root,
    int MaxDepth,
    int MaxNodesPerDirection,
    IReadOnlyList<DependencyNode> ForwardNodes,
    IReadOnlyList<ResourceReference> ForwardEdges,
    bool TruncatedForward,
    IReadOnlyList<DependencyNode> ReverseNodes,
    IReadOnlyList<ResourceReference> ReverseEdges,
    bool TruncatedReverse,
    IReadOnlyList<ResourceFamily> UnscannedFamilies,
    int DirectDependentCount,
    int DirectDependencyCount,
    int DirectIncomingEdgeCount,
    string CoverageNote)
{
    /// <summary>Readable, stable report for the details pane; all labels go through the supplied translator.</summary>
    public string ToText(Func<string, string>? translate = null)
    {
        Func<string, string> t = translate ?? (s => s);
        var sb = new StringBuilder();
        sb.AppendLine(t("Dependency trace: {0}").Replace("{0}", Root.Id, StringComparison.Ordinal));
        sb.AppendLine(t("Max depth {0} | node cap {1} per direction")
            .Replace("{0}", MaxDepth.ToString(), StringComparison.Ordinal)
            .Replace("{1}", MaxNodesPerDirection.ToString(), StringComparison.Ordinal));
        AppendDirection(sb, t, "Reverse (what uses this)", ReverseNodes, ReverseEdges, TruncatedReverse);
        sb.AppendLine();
        AppendDirection(sb, t, "Forward (what this uses)", ForwardNodes, ForwardEdges, TruncatedForward);
        sb.AppendLine();
        string families = UnscannedFamilies.Count == 0
            ? t("all model families")
            : string.Join(", ", UnscannedFamilies.Select(ResourceFamilies.CatalogKey).Distinct(StringComparer.Ordinal));
        sb.AppendLine(t("Unscanned families: {0}").Replace("{0}", families, StringComparison.Ordinal));
        sb.AppendLine(t("Deletion / override hint: {0} direct incoming reference(s) from {1} resource(s). Replacing or removing this resource can affect them.")
            .Replace("{0}", DirectIncomingEdgeCount.ToString(), StringComparison.Ordinal)
            .Replace("{1}", DirectDependentCount.ToString(), StringComparison.Ordinal));
        sb.AppendLine(t("This report describes the scanned range only; an empty answer does not mean the resource is unused."));
        sb.AppendLine();
        sb.AppendLine(t(CoverageNote));
        return sb.ToString();
    }

    private static void AppendDirection(StringBuilder sb, Func<string, string> t, string heading,
        IReadOnlyList<DependencyNode> nodes, IReadOnlyList<ResourceReference> edges, bool truncated)
    {
        string status = truncated
            ? t("truncated at the node cap")
            : t("complete");
        sb.AppendLine(t("{0}: {1} node(s), {2} edge(s) | {3}")
            .Replace("{0}", t(heading), StringComparison.Ordinal)
            .Replace("{1}", nodes.Count.ToString(), StringComparison.Ordinal)
            .Replace("{2}", edges.Count.ToString(), StringComparison.Ordinal)
            .Replace("{3}", status, StringComparison.Ordinal));
        if (nodes.Count == 0)
        {
            sb.AppendLine("  " + t("(nothing found in the scanned range)"));
            return;
        }

        foreach (var node in nodes.OrderBy(n => n.Depth).ThenBy(n => n.Identity.Id, StringComparer.Ordinal))
            sb.AppendLine("  " + t("depth {0}").Replace("{0}", node.Depth.ToString(), StringComparison.Ordinal) +
                          " | " + node.Identity.Id);

        foreach (var edge in edges
                     .OrderBy(e => e.Source.Id, StringComparer.Ordinal)
                     .ThenBy(e => e.Target.Id, StringComparer.Ordinal)
                     .ThenBy(e => e.Kind)
                     .ThenBy(e => e.Scanner, StringComparer.Ordinal)
                     .ThenBy(e => e.Location, StringComparer.Ordinal))
        {
            sb.Append("    ").Append(edge.Source.Id).Append(" -[")
              .Append(t(DependencyAnalyzer.KindLabel(edge.Kind))).Append(" | ")
              .Append(edge.Directness == ResourceReferenceDirectness.Direct ? t("direct") : t("indirect")).Append(" | ")
              .Append(edge.Confidence == ResourceReferenceConfidence.Confirmed ? t("confirmed") : t("name-only")).Append(" | ")
              .Append(edge.Scanner).Append("] -> ").Append(edge.Target.Id);
            if (!string.IsNullOrEmpty(edge.Location)) sb.Append(" @ ").Append(edge.Location);
            sb.AppendLine();
        }
    }
}

/// <summary>Builds the forward and reverse dependency trees for one root, with stable de-duplication.</summary>
internal static class DependencyAnalyzer
{
    public const int DefaultMaxDepth = 2;
    public const int DefaultMaxNodesPerDirection = 200;

    /// <summary>
    /// Both directions are walked independently. A resource appears once per direction even when several
    /// scanners or several model paths reach it (identity equality is family + source + name). Identical
    /// edges from the same scanner/location are collapsed; different scanners or kinds are kept, because
    /// they are different facts ("an object slot names it" and "a script names it" are not one fact).
    /// </summary>
    public static DependencyReport Build(ResourceReferenceGraph graph, ResourceIdentity root,
        int maxDepth = DefaultMaxDepth, int maxNodesPerDirection = DefaultMaxNodesPerDirection)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(root);
        if (maxDepth < 0) throw new ArgumentOutOfRangeException(nameof(maxDepth));
        if (maxNodesPerDirection < 0) throw new ArgumentOutOfRangeException(nameof(maxNodesPerDirection));

        var forward = Walk(graph, root, forward: true, maxDepth, maxNodesPerDirection);
        var reverse = Walk(graph, root, forward: false, maxDepth, maxNodesPerDirection);
        var unscanned = ResourceFamilies.All.Where(f => !graph.IsScanned(f)).ToArray();

        var directIncoming = UniqueEdges(graph.Incoming(root));
        var directOutgoing = UniqueEdges(graph.Outgoing(root));
        int directDependents = directIncoming.Select(e => e.Source).Distinct().Count();
        int directDependencies = directOutgoing.Select(e => e.Target).Distinct().Count();

        return new DependencyReport(root, maxDepth, maxNodesPerDirection,
            forward.Nodes, forward.Edges, forward.Truncated,
            reverse.Nodes, reverse.Edges, reverse.Truncated,
            unscanned, directDependents, directDependencies, directIncoming.Count,
            ResourceReferenceGraph.CoverageNote);
    }

    private static (IReadOnlyList<DependencyNode> Nodes, IReadOnlyList<ResourceReference> Edges, bool Truncated)
        Walk(ResourceReferenceGraph graph, ResourceIdentity root, bool forward, int maxDepth, int maxNodes)
    {
        var nodes = new List<DependencyNode>();
        var edges = new List<ResourceReference>();
        var seenEdges = new HashSet<EdgeKey>();
        var visited = new HashSet<ResourceIdentity> { root };
        var queue = new Queue<(ResourceIdentity Identity, int Depth)>();
        queue.Enqueue((root, 0));
        bool truncated = false;

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (depth >= maxDepth) continue;

            var outgoing = forward ? graph.Outgoing(current) : graph.Incoming(current);
            foreach (var edge in outgoing)
            {
                var next = forward ? edge.Target : edge.Source;
                if (seenEdges.Add(EdgeKey.From(edge))) edges.Add(edge);
                if (!visited.Add(next)) continue;

                if (nodes.Count >= maxNodes)
                {
                    truncated = true;
                    continue;
                }
                nodes.Add(new DependencyNode(next, depth + 1));
                queue.Enqueue((next, depth + 1));
            }
        }

        return (nodes, edges, truncated);
    }

    /// <summary>Collapses byte-identical edges (same scanner, location, direction) but keeps distinct facts.</summary>
    private static List<ResourceReference> UniqueEdges(IReadOnlyList<ResourceReference> edges)
    {
        var seen = new HashSet<EdgeKey>();
        var list = new List<ResourceReference>(edges.Count);
        foreach (var edge in edges)
            if (seen.Add(EdgeKey.From(edge))) list.Add(edge);
        return list;
    }

    private readonly record struct EdgeKey(
        ResourceIdentity Source,
        ResourceIdentity Target,
        ResourceReferenceKind Kind,
        string Scanner,
        string? Location,
        ResourceReferenceConfidence Confidence,
        ResourceReferenceDirectness Directness)
    {
        public static EdgeKey From(ResourceReference edge) => new(edge.Source, edge.Target, edge.Kind,
            edge.Scanner, edge.Location, edge.Confidence, edge.Directness);
    }

    /// <summary>Short kind caption used by the report; complete because the enum is internal and closed.</summary>
    public static string KindLabel(ResourceReferenceKind kind) => kind switch
    {
        ResourceReferenceKind.ObjectSprite => "object -> sprite",
        ResourceReferenceKind.RoomInstance => "room -> object",
        ResourceReferenceKind.GmlSprite => "GML -> sprite",
        ResourceReferenceKind.RoomAssetSprite => "room asset -> sprite",
        ResourceReferenceKind.RoomLegacyTile => "room tile -> sprite",
        ResourceReferenceKind.RoomTileset => "room -> tileset",
        ResourceReferenceKind.RoomBackground => "room -> background",
        ResourceReferenceKind.RoomBackgroundSprite => "background layer -> sprite",
        ResourceReferenceKind.RoomSequence => "room -> sequence",
        ResourceReferenceKind.SequenceSprite => "sequence -> sprite",
        ResourceReferenceKind.SequenceObject => "sequence -> object",
        ResourceReferenceKind.SequenceSound => "sequence -> sound",
        ResourceReferenceKind.SequenceSequence => "sequence -> sequence",
        _ => "reference",
    };
}

/// <summary>Identity of one cached dependency answer inside one loaded data lifetime.</summary>
internal readonly record struct DependencyCacheKey(ResourceIdentity Root, int MaxDepth, int MaxNodesPerDirection);
