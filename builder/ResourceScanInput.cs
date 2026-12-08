using System;
using System.Collections.Generic;

namespace Neutraled.Builder
{
    // Task119 (P2-R9) candidate: plain scan-input DTOs between the real scanners (mapedit
    // ResourceUsage/room-instance/event scans) and builder.ResourceReferenceGraph.
    //
    // Why a DTO instead of taking UndertaleData here: builder must not depend on UTMT object
    // graphs for this slice, and the graph adapter must be testable with fixtures. Sources are
    // carried per endpoint as "vanilla" / "mod:<id>" (see ResourceSources) so a same-named
    // resource coming from two sources stays two identities.
    //
    // These are transport shapes only. No precedence, override or identity-equivalence rule is
    // applied or implied here (those semantics are explicitly out of Task119 scope).

    /// <summary>An explicitly declared resource node (any of <see cref="ResourceKinds"/>).</summary>
    public sealed class ResourceScanNode
    {
        public string Kind { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;
    }

    /// <summary>A declared object node; also usable as an edge endpoint source.</summary>
    public sealed class ResourceScanObject
    {
        public string Name { get; init; } = string.Empty;

        public string Source { get; init; } = string.Empty;
    }

    /// <summary>object-to-sprite edge (evidence: mapedit ResourceUsage.cs Build, builder Injector sprite binding).</summary>
    public sealed class ResourceScanObjectSpriteEdge
    {
        public string ObjectName { get; init; } = string.Empty;

        public string ObjectSource { get; init; } = string.Empty;

        public string SpriteName { get; init; } = string.Empty;

        public string SpriteSource { get; init; } = string.Empty;
    }

    /// <summary>room-instance-to-object edge (evidence: mapedit ResourceUsage.cs, RoomEdit.AllInstancesWithLegacy).</summary>
    public sealed class ResourceScanRoomInstanceEdge
    {
        public string RoomName { get; init; } = string.Empty;

        public string RoomSource { get; init; } = string.Empty;

        public string ObjectName { get; init; } = string.Empty;

        public string ObjectSource { get; init; } = string.Empty;
    }

    /// <summary>
    /// object-event-to-code edge (evidence: mapedit VanillaCode.EnumerateOwnEvents, builder
    /// ObjectEvents.CodeName/Injector event binding). EventType/EventSubtype are evidence-only
    /// payload: the graph edge is identified by (object, code, relation), exactly like ResourceIdentity
    /// defines it, so two different events pointing at the same code collapse to one edge.
    /// </summary>
    public sealed class ResourceScanObjectEventCodeEdge
    {
        public string ObjectName { get; init; } = string.Empty;

        public string ObjectSource { get; init; } = string.Empty;

        public string CodeName { get; init; } = string.Empty;

        public string CodeSource { get; init; } = string.Empty;

        public int? EventType { get; init; }

        public int? EventSubtype { get; init; }
    }

    /// <summary>
    /// Everything a scanner observed, in one immutable transport object. Lists default to empty;
    /// a null list is treated as an input error by <see cref="ResourceGraphAdapter"/> rather than
    /// being silently ignored.
    /// </summary>
    public sealed class ResourceScanInput
    {
        public IReadOnlyList<ResourceScanNode> Nodes { get; init; } = Array.Empty<ResourceScanNode>();

        public IReadOnlyList<ResourceScanObject> Objects { get; init; } = Array.Empty<ResourceScanObject>();

        public IReadOnlyList<ResourceScanObjectSpriteEdge> ObjectSprites { get; init; } = Array.Empty<ResourceScanObjectSpriteEdge>();

        public IReadOnlyList<ResourceScanRoomInstanceEdge> RoomInstances { get; init; } = Array.Empty<ResourceScanRoomInstanceEdge>();

        public IReadOnlyList<ResourceScanObjectEventCodeEdge> ObjectEventCodes { get; init; } = Array.Empty<ResourceScanObjectEventCodeEdge>();
    }
}
