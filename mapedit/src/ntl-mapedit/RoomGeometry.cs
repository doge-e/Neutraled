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
    /// 拾取光标下的实例：按层深从近到远、每层从后往前找第一个包含该点的实体。
    /// 画布左键选择与右键菜单共用这一份逻辑（菜单必须和「看到的是谁」一致）。
    /// <paramref name="isLayerLocked"/> 非空时，被它判为锁定的图层整层跳过（P1-1：锁定层不可点选）。
    /// </summary>
    public static UndertaleRoom.GameObject? PickInstance(UndertaleRoom? room, PointF world, bool showHelpers,
        Func<UndertaleRoom.Layer, bool>? isLayerLocked = null)
        => PickAll(room, world, showHelpers, isLayerLocked).FirstOrDefault();

    /// <summary>
    /// 光标下的**全部**命中实例，顺序与 <see cref="PickInstance"/> 的拾取顺序一致：
    /// 层深升序（越小越靠前 = 越靠近观察者），同层内从列表尾往头（后画的盖住先画的）。
    /// 「重叠对象循环选中」用它拿到整摞候选，PickInstance 就是这里的第 0 个。
    /// 纯几何/纯数据，不碰 UI，可直接在自测里断言。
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
    /// 重叠对象循环选中的「下一个」（P0-9）：<paramref name="hits"/> 是 <see cref="PickAll"/> 的顺序。
    /// 当前唯一选中的实例也在 hits 里时返回它后面的那个（末尾回到 0），否则返回最靠前的命中。
    /// 取「唯一选中」而不是「命中第 0 个」是为了让连续点击真的在整摞里转圈：
    /// 选中第 2 个后再点，命中第 0 个 → 下一步给第 3 个，而不是弹回第 1 个。
    /// 纯函数（不碰 UI/文档），循环语义由自测断言。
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
    /// 房间内容包围盒（P1-14）：房间矩形（0,0,Width,Height）∪ 可见图层的实例框 ∪ 图块框 ∪ 原生瓦片格框。
    /// FitToView 用它决定「适应窗口」的范围 —— 只看房间矩形会把画在房间边界外的实例挤到视野外，
    /// 只看实例又会在空房间里缩放到无意义的大小。隐藏图层不算内容（看不见的东西不该撑大视野）。
    /// 纯数据函数，自测可直接断言。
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
                    // ScaleX/ScaleY 为负时 X/Y 仍是锚点，左边界要往回收（与 Bounds 的归一化同理）。
                    float tx = MathF.Min(t.X, t.X + t.Width * t.ScaleX);
                    float ty = MathF.Min(t.Y, t.Y + t.Height * t.ScaleY);
                    bounds = RectangleF.Union(bounds, new RectangleF(tx, ty, size.Width, size.Height));
                }
            }
            var td = layer.TilesData;
            if (td?.TileData != null)
            {
                var (cw, ch) = NativeTiles.CellSize(layer);
                // 原生瓦片的世界坐标要加上图层偏移（与 NativeTiles.CellAt 的换算互逆）。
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
