using System;
using System.Collections.Generic;
using System.Globalization;

namespace Neutraled.Builder
{
    // Task119 (P2-R9) candidate: converts a ResourceScanInput DTO into a ResourceReferenceGraph.
    //
    // Deliberate policies (all observable in the result object, none silently applied):
    //   * invalid input fails fast: null input/list/entry, unknown kind, empty/whitespace name,
    //     invalid source. The result carries a stable rg-* code, the offending path and a message;
    //   * edge endpoints that were never declared as nodes are auto-registered and counted in
    //     AutoRegisteredNodes (the graph itself never infers nodes);
    //   * an edge already present as (from,to,relation) is dropped and counted in DuplicateEdges;
    //   * source is part of identity, so "vanilla/object/x" and "mod:a/object/x" are two nodes;
    //   * no override precedence, no cross-mod merge, no cache, no cycle detection (Task121).
    //
    // The adapter is BCL-only and never reads index/*.json or data.win.

    public static class ResourceGraphAdapterErrorCodes
    {
        public const string NullInput = "rg-null-input";
        public const string NullList = "rg-list-null";
        public const string NullEntry = "rg-entry-null";
        public const string KindUnknown = "rg-kind-unknown";
        public const string NameEmpty = "rg-name-empty";
        public const string SourceInvalid = "rg-source-invalid";
    }

    public sealed class ResourceGraphBuildResult
    {
        public bool Ok { get; init; }

        public string? ErrorCode { get; init; }

        public string? ErrorMessage { get; init; }

        /// <summary>Path of the offending input entry, e.g. "objectSprites[3].spriteName".</summary>
        public string? ErrorPath { get; init; }

        public ResourceReferenceGraph? Graph { get; init; }

        public int NodeCount => Graph?.NodeCount ?? 0;

        public int EdgeCount => Graph?.EdgeCount ?? 0;

        /// <summary>Nodes that only exist because an edge endpoint referenced them.</summary>
        public int AutoRegisteredNodes { get; init; }

        /// <summary>Edges dropped because the identical (from,to,relation) edge was already added.</summary>
        public int DuplicateEdges { get; init; }
    }

    public static class ResourceGraphAdapter
    {
        public static ResourceGraphBuildResult Build(ResourceScanInput? input)
        {
            if (input == null)
                return Fail(ResourceGraphAdapterErrorCodes.NullInput, "scan input must not be null", "input");
            if (input.Nodes == null)
                return Fail(ResourceGraphAdapterErrorCodes.NullList, "nodes list must not be null", "nodes");
            if (input.Objects == null)
                return Fail(ResourceGraphAdapterErrorCodes.NullList, "objects list must not be null", "objects");
            if (input.ObjectSprites == null)
                return Fail(ResourceGraphAdapterErrorCodes.NullList, "objectSprites list must not be null", "objectSprites");
            if (input.RoomInstances == null)
                return Fail(ResourceGraphAdapterErrorCodes.NullList, "roomInstances list must not be null", "roomInstances");
            if (input.ObjectEventCodes == null)
                return Fail(ResourceGraphAdapterErrorCodes.NullList, "objectEventCodes list must not be null", "objectEventCodes");

            var graph = new ResourceReferenceGraph();
            var explicitNodes = new HashSet<ResourceIdentity>();
            int autoRegistered = 0;
            int duplicateEdges = 0;

            void Ensure(ResourceIdentity identity)
            {
                if (graph.HasNode(identity)) return;
                graph.AddNode(identity);
                if (!explicitNodes.Contains(identity)) autoRegistered++;
            }

            bool AddEdge(
                string fromKind,
                string? fromName,
                string? fromSource,
                string toKind,
                string? toName,
                string? toSource,
                string relation,
                string path,
                out string? errorCode,
                out string? errorMessage,
                out string? errorPath)
            {
                errorCode = null;
                errorMessage = null;
                errorPath = null;
                if (!TryCreateIdentity(fromKind, fromName, fromSource, path + ".from", out ResourceIdentity from,
                        out errorCode, out errorMessage, out errorPath))
                    return false;
                if (!TryCreateIdentity(toKind, toName, toSource, path + ".to", out ResourceIdentity to,
                        out errorCode, out errorMessage, out errorPath))
                    return false;
                Ensure(from);
                Ensure(to);
                if (!graph.AddEdge(new ResourceReferenceEdge(from, to, relation)))
                    duplicateEdges++;
                return true;
            }

            for (int i = 0; i < input.Nodes.Count; i++)
            {
                ResourceScanNode? node = input.Nodes[i];
                string path = "nodes[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (node == null)
                    return Fail(ResourceGraphAdapterErrorCodes.NullEntry, "node entry must not be null", path);
                if (!TryCreateIdentity(node.Kind, node.Name, node.Source, path, out ResourceIdentity identity,
                        out string? errorCode, out string? errorMessage, out string? errorPath))
                    return Fail(errorCode!, errorMessage!, errorPath!);
                explicitNodes.Add(identity);
                graph.AddNode(identity);
            }

            for (int i = 0; i < input.Objects.Count; i++)
            {
                ResourceScanObject? item = input.Objects[i];
                string path = "objects[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (item == null)
                    return Fail(ResourceGraphAdapterErrorCodes.NullEntry, "object entry must not be null", path);
                if (!TryCreateIdentity(ResourceKinds.Object, item.Name, item.Source, path, out ResourceIdentity identity,
                        out string? errorCode, out string? errorMessage, out string? errorPath))
                    return Fail(errorCode!, errorMessage!, errorPath!);
                explicitNodes.Add(identity);
                graph.AddNode(identity);
            }

            for (int i = 0; i < input.ObjectSprites.Count; i++)
            {
                ResourceScanObjectSpriteEdge? edge = input.ObjectSprites[i];
                string path = "objectSprites[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (edge == null)
                    return Fail(ResourceGraphAdapterErrorCodes.NullEntry, "objectSprites entry must not be null", path);
                if (!AddEdge(
                        ResourceKinds.Object, edge.ObjectName, edge.ObjectSource,
                        ResourceKinds.Sprite, edge.SpriteName, edge.SpriteSource,
                        ResourceReferenceRelations.ObjectToSprite,
                        path,
                        out string? errorCode, out string? errorMessage, out string? errorPath))
                    return Fail(errorCode!, errorMessage!, errorPath!);
            }

            for (int i = 0; i < input.RoomInstances.Count; i++)
            {
                ResourceScanRoomInstanceEdge? edge = input.RoomInstances[i];
                string path = "roomInstances[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (edge == null)
                    return Fail(ResourceGraphAdapterErrorCodes.NullEntry, "roomInstances entry must not be null", path);
                if (!AddEdge(
                        ResourceKinds.Room, edge.RoomName, edge.RoomSource,
                        ResourceKinds.Object, edge.ObjectName, edge.ObjectSource,
                        ResourceReferenceRelations.RoomInstanceToObject,
                        path,
                        out string? errorCode, out string? errorMessage, out string? errorPath))
                    return Fail(errorCode!, errorMessage!, errorPath!);
            }

            for (int i = 0; i < input.ObjectEventCodes.Count; i++)
            {
                ResourceScanObjectEventCodeEdge? edge = input.ObjectEventCodes[i];
                string path = "objectEventCodes[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (edge == null)
                    return Fail(ResourceGraphAdapterErrorCodes.NullEntry, "objectEventCodes entry must not be null", path);
                if (!AddEdge(
                        ResourceKinds.Object, edge.ObjectName, edge.ObjectSource,
                        ResourceKinds.Code, edge.CodeName, edge.CodeSource,
                        ResourceReferenceRelations.ObjectEventToCode,
                        path,
                        out string? errorCode, out string? errorMessage, out string? errorPath))
                    return Fail(errorCode!, errorMessage!, errorPath!);
            }

            return new ResourceGraphBuildResult
            {
                Ok = true,
                Graph = graph,
                AutoRegisteredNodes = autoRegistered,
                DuplicateEdges = duplicateEdges,
            };
        }

        private static bool TryCreateIdentity(
            string? kind,
            string? name,
            string? source,
            string path,
            out ResourceIdentity identity,
            out string? errorCode,
            out string? errorMessage,
            out string? errorPath)
        {
            identity = default;
            errorCode = null;
            errorMessage = null;
            errorPath = null;
            if (!ResourceKinds.IsKnown(kind))
            {
                errorCode = ResourceGraphAdapterErrorCodes.KindUnknown;
                errorMessage = "unknown resource kind: " + (kind ?? "<null>");
                errorPath = path + ".kind";
                return false;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                errorCode = ResourceGraphAdapterErrorCodes.NameEmpty;
                errorMessage = "resource name must be non-empty and non-whitespace";
                errorPath = path + ".name";
                return false;
            }
            if (!ResourceSources.TryParse(source, out _))
            {
                errorCode = ResourceGraphAdapterErrorCodes.SourceInvalid;
                errorMessage = "invalid resource source: " + (source ?? "<null>");
                errorPath = path + ".source";
                return false;
            }
            identity = new ResourceIdentity(kind!, name!, source!);
            return true;
        }

        private static ResourceGraphBuildResult Fail(string code, string message, string path)
        {
            return new ResourceGraphBuildResult
            {
                Ok = false,
                ErrorCode = code,
                ErrorMessage = message,
                ErrorPath = path,
            };
        }
    }
}
