using System;
using System.Collections.Generic;
using Neutraled.Builder;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Task119 production bridge: turns a loaded data.win model into the builder's ResourceScanInput DTO
/// (builder/ResourceScanInput.cs, compiled into this project as a linked source file).
///
/// The scan mirrors the existing read-only reference code instead of inventing a new interpretation:
///   - object -> sprite: ResourceUsage.Build's object pass (ResourceUsage.cs:34-41)
///   - room instance -> object: ResourceUsage.Build's layer pass (ResourceUsage.cs:45-59); room.GameObjects
///     (legacy instances) are deliberately not scanned, matching ResourceUsage and avoiding MER double counting
///   - object event -> code: the "own events" pass of VanillaCode.EnumerateOwnEvents (VanillaCode.cs:338-374,
///     private in that class), i.e. first non-null CodeId per event; parent inheritance is NOT expanded here
/// Every node and edge carries the caller's source identity ("vanilla" or "mod:<id>"), so resources with the
/// same name from different sources stay distinct. Names that cannot form a ResourceIdentity (null/empty) are
/// skipped and reported in Skipped; nothing is silently dropped and nothing is written to disk.
/// </summary>
public static class ResourceGraphBridge
{
    /// <param name="Input">DTO ready for Neutraled.Builder.ResourceGraphAdapter.Build.</param>
    /// <param name="Usage">Counts and dangling-reference diagnostics reused from ResourceUsage.Build.</param>
    /// <param name="Skipped">Human-readable reasons for references/nodes omitted because their name was null or empty.</param>
    public sealed record Result(
        ResourceScanInput Input,
        ResourceUsage.Report Usage,
        int ObjectSpriteEdges,
        int RoomInstanceEdges,
        int ObjectEventEdges,
        List<string> Skipped);

    public static Result FromData(UndertaleData data, string source, ResourceUsage.Report? usage = null)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (!ResourceSources.TryParse(source, out string normalizedSource))
            throw new ArgumentException("source must be \u0022vanilla\u0022 or \u0022mod:<id>\u0022, got: " + (source ?? "null"), nameof(source));

        var nodes = new List<ResourceScanNode>();
        var objects = new List<ResourceScanObject>();
        var objectSprites = new List<ResourceScanObjectSpriteEdge>();
        var roomInstances = new List<ResourceScanRoomInstanceEdge>();
        var objectEventCodes = new List<ResourceScanObjectEventCodeEdge>();
        var skipped = new List<string>();
        var nodeKeys = new HashSet<string>(StringComparer.Ordinal);

        void AddNode(string kind, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (!nodeKeys.Add(kind + "|" + name)) return;
            nodes.Add(new ResourceScanNode { Kind = kind, Name = name, Source = normalizedSource });
        }

        string NameOf(UndertaleNamedResource? resource) => resource?.Name?.Content ?? string.Empty;

        var sprites = data.Sprites;
        foreach (var obj in data.GameObjects ?? Enumerable.Empty<UndertaleGameObject>())
        {
            if (obj == null) continue;
            string objectName = NameOf(obj);
            if (objectName.Length == 0)
            {
                skipped.Add("object: unnamed object entry");
                continue;
            }
            AddNode(ResourceKinds.Object, objectName);
            objects.Add(new ResourceScanObject { Name = objectName, Source = normalizedSource });

            // object -> sprite
            var sprite = obj.Sprite;
            if (sprite != null)
            {
                string spriteName = NameOf(sprite);
                if (spriteName.Length == 0)
                {
                    skipped.Add("object: " + objectName + " -> unnamed sprite");
                }
                else
                {
                    AddNode(ResourceKinds.Sprite, spriteName);
                    objectSprites.Add(new ResourceScanObjectSpriteEdge
                    {
                        ObjectName = objectName,
                        ObjectSource = normalizedSource,
                        SpriteName = spriteName,
                        SpriteSource = normalizedSource,
                    });
                }
            }

            // object event -> code (own events only, first CodeId per event, mirroring VanillaCode.cs:350-356)
            if (obj.Events == null) continue;
            for (int i = 0; i < obj.Events.Count; i++)
            {
                var sub = obj.Events[i];
                if (sub == null) continue;
                for (int j = 0; j < sub.Count; j++)
                {
                    var ev = sub[j];
                    if (ev?.Actions == null) continue;
                    UndertaleCode? actionCode = null;
                    for (int a = 0; a < ev.Actions.Count; a++)
                    {
                        var action = ev.Actions[a];
                        if (action?.CodeId != null) { actionCode = action.CodeId; break; }
                    }
                    if (actionCode == null) continue;
                    string codeName = NameOf(actionCode);
                    if (codeName.Length == 0)
                    {
                        skipped.Add("object: " + objectName + " event " + i + "/" + (int)ev.EventSubtype + " -> unnamed code");
                        continue;
                    }
                    AddNode(ResourceKinds.Code, codeName);
                    objectEventCodes.Add(new ResourceScanObjectEventCodeEdge
                    {
                        ObjectName = objectName,
                        ObjectSource = normalizedSource,
                        CodeName = codeName,
                        CodeSource = normalizedSource,
                        EventType = i,
                        EventSubtype = (int)ev.EventSubtype,
                    });
                }
            }
        }

        // room instance -> object (layers only; rooms without layers are skipped exactly like ResourceUsage.cs:47)
        foreach (var room in data.Rooms ?? Enumerable.Empty<UndertaleRoom>())
        {
            if (room?.Layers == null) continue;
            string roomName = NameOf(room);
            foreach (var layer in room.Layers)
            {
                var instances = layer?.InstancesData?.Instances;
                if (instances == null) continue;
                foreach (var inst in instances)
                {
                    if (inst == null) continue;
                    var definition = inst.ObjectDefinition;
                    if (definition == null) continue;
                    string objectName = NameOf(definition);
                    if (roomName.Length == 0 || objectName.Length == 0)
                    {
                        skipped.Add("room instance: " + (roomName.Length == 0 ? "unnamed room" : roomName) + " instance " + inst.InstanceID + " -> " + (objectName.Length == 0 ? "unnamed object" : objectName));
                        continue;
                    }
                    AddNode(ResourceKinds.Room, roomName);
                    AddNode(ResourceKinds.Object, objectName);
                    roomInstances.Add(new ResourceScanRoomInstanceEdge
                    {
                        RoomName = roomName,
                        RoomSource = normalizedSource,
                        ObjectName = objectName,
                        ObjectSource = normalizedSource,
                    });
                }
            }
        }

        var input = new ResourceScanInput
        {
            Nodes = nodes,
            Objects = objects,
            ObjectSprites = objectSprites,
            RoomInstances = roomInstances,
            ObjectEventCodes = objectEventCodes,
        };
        return new Result(input, usage ?? ResourceUsage.Build(data), objectSprites.Count, roomInstances.Count, objectEventCodes.Count, skipped);
    }
}
