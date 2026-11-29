using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Geometry helpers shared by the canvas, the inspector and future export code.</summary>
public static class RoomGeometry
{
    /// <summary>Approximate on-screen bounding box of an instance (rotation expanded to a square).</summary>
    public static RectangleF Bounds(UndertaleRoom.GameObject inst)
    {
        var spr = inst.ObjectDefinition?.Sprite;
        float w = spr != null ? spr.Width : 16;
        float h = spr != null ? spr.Height : 16;
        float ox = spr != null ? spr.OriginX : w / 2f;
        float oy = spr != null ? spr.OriginY : h / 2f;
        float sx = inst.ScaleX == 0 ? 0.0001f : inst.ScaleX;
        float sy = inst.ScaleY == 0 ? 0.0001f : inst.ScaleY;

        float left = inst.X - ox * sx;
        float top = inst.Y - oy * sy;
        float ww = w * sx;
        float hh = h * sy;
        if (ww < 0) { left += ww; ww = -ww; }
        if (hh < 0) { top += hh; hh = -hh; }

        var rect = new RectangleF(left, top, ww, hh);
        if (Math.Abs(inst.Rotation) > 0.01f)
        {
            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            float r = MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) / 2f;
            rect = new RectangleF(cx - r, cy - r, r * 2f, r * 2f);
        }
        return rect;
    }

    public static bool HasSprite(UndertaleRoom.GameObject inst) => inst.ObjectDefinition?.Sprite != null;

    /// <summary>An object with no sprite, or a non-visible object, is only shown as a marker.</summary>
    public static bool IsHelper(UndertaleRoom.GameObject inst)
        => inst.ObjectDefinition == null || inst.ObjectDefinition.Sprite == null || !inst.ObjectDefinition.Visible;

    /// <summary>
    /// Picks the instance under the cursor: by layer depth from near to far, and within each layer from back to front, the first entity that contains the point.
    /// Canvas left-click selection and the right-click menu share this logic (the menu must agree with "who you see").
    /// When <paramref name="isLayerLocked"/> is non-null, a layer it reports as locked is skipped entirely (P1-1: locked layers cannot be clicked).
    /// </summary>
    public static UndertaleRoom.GameObject? PickInstance(UndertaleRoom? room, PointF world, bool showHelpers,
        Func<UndertaleRoom.Layer, bool>? isLayerLocked = null)
        => PickAll(room, world, showHelpers, isLayerLocked).FirstOrDefault();

    /// <summary>
    /// **All** hit instances under the cursor, in the same order as <see cref="PickInstance"/> picks them:
    /// layer depth ascending (smaller is more in front = closer to the viewer), and within a layer from list tail to head (drawn later covers drawn earlier).
    /// "Cycle through overlapping objects" uses it to get the whole stack of candidates; PickInstance is simply item 0 here.
    /// Pure geometry/pure data, touches no UI, so the self-test can assert it directly.
    /// </summary>
    public static List<UndertaleRoom.GameObject> PickAll(UndertaleRoom? room, PointF world, bool showHelpers,
        Func<UndertaleRoom.Layer, bool>? isLayerLocked = null)
    {
        var hits = new List<UndertaleRoom.GameObject>();
        if (room?.Layers == null) return hits;
        foreach (var layer in room.Layers.OrderBy(l => l.LayerDepth))
        {
            if (!layer.IsVisible) continue;
            if (isLayerLocked != null && isLayerLocked(layer)) continue;
            var list = layer.InstancesData?.Instances;
            if (list == null) continue;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var inst = list[i];
                if (inst.Nonexistent) continue;
                if (IsHelper(inst) && !showHelpers) continue;
                if (Bounds(inst).Contains(world)) hits.Add(inst);
            }
        }
        return hits;
    }

    /// <summary>
    /// The "next" step of cycle-through-overlapping-objects (P0-9): <paramref name="hits"/> is in <see cref="PickAll"/> order.
    /// If the single selected instance is also in hits, returns the one after it (end wraps to 0); otherwise returns the frontmost hit.
    /// Taking "the single selection" instead of "hit 0" is what makes repeated clicks really go round the whole stack:
    /// after selecting #2 and clicking again, the hit is #0 -> the next step gives #3 instead of bouncing back to #1.
    /// Pure function (touches no UI/document); the cycle semantics are asserted by the self-test.
    /// </summary>
    public static UndertaleRoom.GameObject? NextInCycle(
        IReadOnlyList<UndertaleRoom.GameObject> hits,
        IReadOnlyList<UndertaleRoom.GameObject> selection)
    {
        if (hits.Count == 0) return null;
        if (selection.Count == 1)
        {
            for (int i = 0; i < hits.Count; i++)
                if (ReferenceEquals(hits[i], selection[0]))
                    return hits[(i + 1) % hits.Count];
        }
        return hits[0];
    }

    /// <summary>
    /// Room content bounding box (P1-14): the room rectangle (0,0,Width,Height) plus the instance boxes, tile boxes and native tile cell boxes of visible layers.
    /// FitToView uses it for the "fit to window" range - the room rectangle alone pushes instances drawn outside the room bounds out of view,
    /// while instances alone shrink to a meaningless size in an empty room. Hidden layers do not count as content (invisible things should not inflate the view).
    /// Pure data function, the self-test can assert it directly.
    /// </summary>
    public static RectangleF ContentBounds(UndertaleRoom? room, bool showHelpers)
    {
        if (room == null) return RectangleF.Empty;
        var bounds = new RectangleF(0f, 0f, Math.Max(1f, room.Width), Math.Max(1f, room.Height));
        if (room.Layers == null) return bounds;
        foreach (var layer in room.Layers)
        {
            if (!layer.IsVisible) continue;
            var instances = layer.InstancesData?.Instances;
            if (instances != null)
            {
                foreach (var inst in instances)
                {
                    if (inst.Nonexistent) continue;
                    if (IsHelper(inst) && !showHelpers) continue;
                    bounds = RectangleF.Union(bounds, Bounds(inst));
                }
            }
            var tiles = layer.AssetsData?.LegacyTiles;
            if (tiles != null)
            {
                foreach (var t in tiles)
                {
                    var size = RoomEdit.TileWorldSize(t);
                    // When ScaleX/ScaleY are negative, X/Y is still the anchor, so the left edge has to move back inward (same reasoning as the normalization in Bounds).
                    float tx = MathF.Min(t.X, t.X + t.Width * t.ScaleX);
                    float ty = MathF.Min(t.Y, t.Y + t.Height * t.ScaleY);
                    bounds = RectangleF.Union(bounds, new RectangleF(tx, ty, size.Width, size.Height));
                }
            }
            var td = layer.TilesData;
            if (td?.TileData != null)
            {
                var (cw, ch) = NativeTiles.CellSize(layer);
                // Native tiles' world coordinates need the layer offset added (inverse of the conversion in NativeTiles.CellAt).
                float ox = layer.XOffset;
                float oy = layer.YOffset;
                for (int y = 0; y < td.TileData.Length; y++)
                {
                    var row = td.TileData[y];
                    if (row == null) continue;
                    for (int x = 0; x < row.Length; x++)
                    {
                        if (NativeTiles.TileId(row[x]) == 0) continue;
                        bounds = RectangleF.Union(bounds, new RectangleF(ox + x * cw, oy + y * ch, cw, ch));
                    }
                }
            }
        }
        return bounds;
    }
}
