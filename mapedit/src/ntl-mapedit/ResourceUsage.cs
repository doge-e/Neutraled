using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Read-only reference index over a loaded data.win: which objects use which sprite, which room
/// instances use which object, and which of those references dangle (the target is no longer in
/// the resource list). The resource browser answers "who uses this?" from here and labels a
/// dangling reference instead of showing a blank thumbnail with no explanation.
/// Nothing here mutates the model or touches disk.
/// </summary>
public static class ResourceUsage
{
    public sealed record Report(
        Dictionary<UndertaleSprite, int> SpriteUses,
        List<string> ObjectsWithMissingSprite,
        Dictionary<UndertaleGameObject, int> ObjectInstanceUses,
        List<string> InstancesWithMissingObject,
        int ScannedObjects,
        int ScannedInstances);

    private static string N(UndertaleString? s) => s?.Content ?? "(unnamed)";

    public static Report Build(UndertaleData data)
    {
        var spriteUses = new Dictionary<UndertaleSprite, int>(ReferenceEqualityComparer.Instance);
        var missingSprites = new List<string>();
        var objectUses = new Dictionary<UndertaleGameObject, int>(ReferenceEqualityComparer.Instance);
        var missingObjects = new List<string>();
        int objects = 0, instances = 0;

        var sprites = data.Sprites;
        foreach (var obj in data.GameObjects ?? Enumerable.Empty<UndertaleGameObject>())
        {
            if (obj == null) continue;
            objects++;
            var spr = obj.Sprite;
            if (spr == null) continue;
            if (sprites == null || !sprites.Contains(spr)) { missingSprites.Add(N(obj.Name)); continue; }
            spriteUses[spr] = spriteUses.TryGetValue(spr, out var n) ? n + 1 : 1;
        }

        var defs = data.GameObjects;
        foreach (var room in data.Rooms ?? Enumerable.Empty<UndertaleRoom>())
        {
            if (room?.Layers == null) continue;
            foreach (var layer in room.Layers)
            {
                var list = layer?.InstancesData?.Instances;
                if (list == null) continue;
                foreach (var inst in list)
                {
                    if (inst == null) continue;
                    instances++;
                    var def = inst.ObjectDefinition;
                    if (def == null) continue;
                    if (defs == null || !defs.Contains(def)) { missingObjects.Add(N(room.Name) + " (instance " + inst.InstanceID + ")"); continue; }
                    objectUses[def] = objectUses.TryGetValue(def, out var n) ? n + 1 : 1;
                }
            }
        }

        return new Report(spriteUses, missingSprites, objectUses, missingObjects, objects, instances);
    }

    /// <summary>True when the object points at a sprite that is not in data.Sprites (the game draws nothing for it).</summary>
    public static bool ObjectMissingSprite(UndertaleData data, UndertaleGameObject obj)
        => obj.Sprite != null && (data.Sprites == null || !data.Sprites.Contains(obj.Sprite));

    /// <summary>Detail text appended to the resource browser for one row; empty when the category has no references to show.</summary>
    public static string Describe(UndertaleData data, Report report, string category, string name)
    {
        if (string.Equals(category, "objects", StringComparison.Ordinal))
        {
            var obj = data.GameObjects?.FirstOrDefault(o => o != null && string.Equals(N(o.Name), name, StringComparison.Ordinal));
            if (obj == null) return string.Empty;
            int uses = report.ObjectInstanceUses.TryGetValue(obj, out var n) ? n : 0;
            return DescribeObject(uses, ObjectMissingSprite(data, obj), N(obj.Sprite?.Name));
        }
        if (string.Equals(category, "sprites", StringComparison.Ordinal))
        {
            var spr = data.Sprites?.FirstOrDefault(s => s != null && string.Equals(N(s.Name), name, StringComparison.Ordinal));
            if (spr == null) return string.Empty;
            return DescribeSprite(report.SpriteUses.TryGetValue(spr, out var n) ? n : 0);
        }
        return string.Empty;
    }

    internal static string DescribeObject(int instanceUses, bool missingSprite, string spriteName)
    {
        var text = "\n\nReferences: placed by " + (instanceUses == 0 ? "no room instance" : instanceUses + (instanceUses == 1 ? " room instance" : " room instances"));
        if (missingSprite) text += "\n⚠ Missing sprite: " + spriteName + " (not in data.Sprites) - the game draws nothing for this object";
        return text;
    }

    internal static string DescribeSprite(int objectUses)
        => "\n\nReferences: used by " + (objectUses == 0 ? "no object" : objectUses + (objectUses == 1 ? " object" : " objects"));
}
