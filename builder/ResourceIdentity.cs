using System;
using System.Collections.Generic;
using System.Linq;

namespace Neutraled.Builder
{
    // Task119 candidate implementation slice for resource identity and a reference graph
    // (P2-R8 initial slice; P2-R9 adds only the edge ==/!= operators, the DTO/adapter and the
    // mapedit bridge). docs/contracts/RESOURCE_IDENTITY.md records the proposed semantics and
    // explicitly marks them Not Approved / Not Frozen. Only value objects whose semantics are
    // evidenced by existing scanner code are modelled here, and every semantic the P2 reports
    // list as undecided stays out: identity conflict precedence, cross-mod override rules,
    // cache persistence, cycle detection (Task121), and cross-data.win identity.
    // Nothing in this file reads index/*.json or claims that a resource type is fully scanned.

    public static class ResourceKinds
    {
        // Only kinds that appear in existing scanner/index code paths. This is not a closed
        // contract set: Task119 must decide the authoritative enumeration.
        public const string Object = "object";
        public const string Sprite = "sprite";
        public const string Room = "room";
        public const string Script = "script";
        public const string Code = "code";
        public const string Sound = "sound";
        public const string Font = "font";
        public const string Background = "background";
        public const string Shader = "shader";
        public const string Timeline = "timeline";

        private static readonly string[] All =
        {
            Object, Sprite, Room, Script, Code, Sound, Font, Background, Shader, Timeline,
        };

        public static bool IsKnown(string? kind) => kind != null && Array.IndexOf(All, kind) >= 0;

        public static IReadOnlyList<string> KnownKinds => All;
    }

    public static class ResourceSources
    {
        public const string Vanilla = "vanilla";

        public const string ModPrefix = "mod:";

        public static string ForMod(string modId) => ModPrefix + modId;

        public static bool TryParse(string? text, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrEmpty(text)) return false;
            if (string.Equals(text, Vanilla, StringComparison.Ordinal))
            {
                normalized = Vanilla;
                return true;
            }
            if (!text.StartsWith(ModPrefix, StringComparison.Ordinal)) return false;
            string modId = text.Substring(ModPrefix.Length);
            if (!IsValidModId(modId)) return false;
            normalized = ModPrefix + modId;
            return true;
        }

        public static bool IsValidModId(string? modId)
        {
            if (string.IsNullOrEmpty(modId) || modId.Length > 128) return false;
            for (int i = 0; i < modId.Length; i++)
            {
                char c = modId[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }
    }

    public readonly struct ResourceIdentity : IEquatable<ResourceIdentity>
    {
        public ResourceIdentity(string kind, string name, string source)
        {
            if (!ResourceKinds.IsKnown(kind))
                throw new ArgumentException("unknown resource kind", nameof(kind));
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("resource name must be non-empty", nameof(name));
            if (!ResourceSources.TryParse(source, out string normalized))
                throw new ArgumentException("invalid resource source", nameof(source));
            Kind = kind;
            Name = name;
            Source = normalized;
        }

        public string Kind { get; }

        public string Name { get; }

        public string Source { get; }

        public bool IsVanilla => Source == ResourceSources.Vanilla;

        public string? ModId => IsVanilla ? null : Source.Substring(ResourceSources.ModPrefix.Length);

        public override string ToString() => Source + "/" + Kind + "/" + Name;

        public bool Equals(ResourceIdentity other) =>
            Kind == other.Kind && Name == other.Name && Source == other.Source;

        public override bool Equals(object? obj) => obj is ResourceIdentity other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(Kind),
            StringComparer.Ordinal.GetHashCode(Name),
            StringComparer.Ordinal.GetHashCode(Source));

        public static bool operator ==(ResourceIdentity left, ResourceIdentity right) => left.Equals(right);

        public static bool operator !=(ResourceIdentity left, ResourceIdentity right) => !left.Equals(right);
    }

    public static class ResourceReferenceRelations
    {
        // Relations already extracted by mapedit/src/ntl-mapedit/ResourceUsage.cs,
        // ObjectUsage.cs and builder/ObjectEvents.cs. Everything else is not modelled.
        public const string ObjectToSprite = "object-to-sprite";
        public const string RoomInstanceToObject = "room-instance-to-object";
        public const string ObjectEventToCode = "object-event-to-code";

        private static readonly string[] All =
        {
            ObjectToSprite, RoomInstanceToObject, ObjectEventToCode,
        };

        public static bool IsKnown(string? relation) => relation != null && Array.IndexOf(All, relation) >= 0;

        public static IReadOnlyList<string> KnownRelations => All;
    }

    public sealed class ResourceReferenceEdge : IEquatable<ResourceReferenceEdge>
    {
        public ResourceReferenceEdge(ResourceIdentity from, ResourceIdentity to, string relation)
        {
            if (!ResourceReferenceRelations.IsKnown(relation))
                throw new ArgumentException("unknown reference relation", nameof(relation));
            From = from;
            To = to;
            Relation = relation;
        }

        public ResourceIdentity From { get; }

        public ResourceIdentity To { get; }

        public string Relation { get; }

        public bool Equals(ResourceReferenceEdge? other) =>
            other != null && From.Equals(other.From) && To.Equals(other.To) && Relation == other.Relation;

        public override bool Equals(object? obj) => obj is ResourceReferenceEdge other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(From, To, StringComparer.Ordinal.GetHashCode(Relation));

        public static bool operator ==(ResourceReferenceEdge? left, ResourceReferenceEdge? right) =>
            left is null ? right is null : left.Equals(right);

        public static bool operator !=(ResourceReferenceEdge? left, ResourceReferenceEdge? right) => !(left == right);

        public override string ToString() => Relation + ": " + From + " -> " + To;
    }

    /// <summary>
    /// Directed, duplicate-free multigraph-like container: at most one edge per
    /// (from, to, relation). Nodes are identities that the caller explicitly registered;
    /// an edge may point to an unregistered target, which DanglingTargets reports.
    /// No path search, no cycle detection and no inference of missing nodes.
    /// </summary>
    public sealed class ResourceReferenceGraph
    {
        private readonly HashSet<ResourceIdentity> _nodes = new HashSet<ResourceIdentity>();
        private readonly List<ResourceReferenceEdge> _edges = new List<ResourceReferenceEdge>();
        private readonly Dictionary<ResourceIdentity, List<ResourceReferenceEdge>> _outgoing =
            new Dictionary<ResourceIdentity, List<ResourceReferenceEdge>>();
        private readonly Dictionary<ResourceIdentity, List<ResourceReferenceEdge>> _incoming =
            new Dictionary<ResourceIdentity, List<ResourceReferenceEdge>>();

        public int NodeCount => _nodes.Count;

        public int EdgeCount => _edges.Count;

        public bool AddNode(ResourceIdentity identity)
        {
            if (identity.Equals(default(ResourceIdentity)))
                throw new ArgumentException("resource identity is uninitialized", nameof(identity));
            return _nodes.Add(identity);
        }

        public bool HasNode(ResourceIdentity identity) => _nodes.Contains(identity);

        public bool AddEdge(ResourceReferenceEdge edge)
        {
            if (edge == null) throw new ArgumentNullException(nameof(edge));
            if (existingEdgeExists(edge)) return false;
            _edges.Add(edge);
            AddToIndex(_outgoing, edge.From, edge);
            AddToIndex(_incoming, edge.To, edge);
            return true;
        }

        private bool existingEdgeExists(ResourceReferenceEdge edge)
        {
            if (!_outgoing.TryGetValue(edge.From, out List<ResourceReferenceEdge>? list)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Equals(edge)) return true;
            }
            return false;
        }

        private static void AddToIndex(
            Dictionary<ResourceIdentity, List<ResourceReferenceEdge>> index,
            ResourceIdentity key,
            ResourceReferenceEdge edge)
        {
            if (!index.TryGetValue(key, out List<ResourceReferenceEdge>? list))
            {
                list = new List<ResourceReferenceEdge>();
                index[key] = list;
            }
            list.Add(edge);
        }

        public IReadOnlyList<ResourceReferenceEdge> Outgoing(ResourceIdentity identity)
        {
            return _outgoing.TryGetValue(identity, out List<ResourceReferenceEdge>? list)
                ? list
                : Array.Empty<ResourceReferenceEdge>();
        }

        public IReadOnlyList<ResourceReferenceEdge> Incoming(ResourceIdentity identity)
        {
            return _incoming.TryGetValue(identity, out List<ResourceReferenceEdge>? list)
                ? list
                : Array.Empty<ResourceReferenceEdge>();
        }

        /// <summary>Edges whose target was never registered as a node.</summary>
        public IReadOnlyList<ResourceReferenceEdge> DanglingTargets()
        {
            return _edges.Where(edge => !_nodes.Contains(edge.To)).ToList();
        }

        public IReadOnlyList<ResourceIdentity> Nodes => _nodes.ToList();

        public IReadOnlyList<ResourceReferenceEdge> Edges => _edges.ToList();
    }
}
