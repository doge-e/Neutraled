using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>The result of building the room diff: the roomPatches / rooms sections of mod.json + warnings for items that cannot be expressed.</summary>
public sealed class RoomDiffResult
{
    public List<RoomPatch> Patches { get; } = new();
    public List<NewRoomDef> NewRooms { get; } = new();
    public List<string> Warnings { get; } = new();

    /// <summary>
    /// Total number of diff entries: a room header counts as 1 + a rename counts as 1 + each instance/tile cell/layer add or remove counts as 1 +
    /// each group of legacy tile replacements counts per tile + each added room counts as 1.
    /// </summary>
    public int ChangeCount
    {
        get
        {
            int n = 0;
            foreach (var p in Patches)
            {
                if (p.Width != null || p.Height != null || p.Speed != null || p.Persistent != null
                    || p.Flags != null || p.BackgroundColor != null || p.DrawBackgroundColor != null) n++;
                if (!string.IsNullOrWhiteSpace(p.Rename)) n++;
                if (p.RemoveFromOrder == true) n++;
                n += p.InstancesAdd.Count + p.InstancesModify.Count + p.InstancesRemove.Count;
                n += p.LayersAdd.Count + p.LayersRemove.Count;
                foreach (var ts in p.TilesSet) n += ts.Cells.Count;
                foreach (var lt in p.LegacyTilesSet) n += Math.Max(1, lt.Tiles.Count);
            }
            n += NewRooms.Count;
            return n;
        }
    }

    public void AddWarning(string message)
    {
        if (!Warnings.Contains(message)) Warnings.Add(message);
    }
}

/// <summary>
/// Compares "the edited data" against "the vanilla baseline data" and produces Neutraled's roomPatches / rooms sections.
/// * Why not reuse EditorDocument's undo snapshot: that is the state "after opening", not the vanilla baseline;
///   and the undo snapshot does not contain Flags (see EditorDocument.RoomSnapshot). Here we compare directly against the baseline, field by field.
/// * What can be expressed: room header, instance add/remove/change, native tiles cell by cell, layer add/remove (with initial content), room rename,
///   whole-layer replacement of legacy (LegacyTiles) tiles, added rooms (with initial layers). Room deletion is not supported (reported loudly).
/// </summary>
public static class RoomDiff
{
    public static RoomDiffResult Build(UndertaleData baseline, UndertaleData edited)
    {
        var result = new RoomDiffResult();
        if (baseline?.Rooms == null || edited?.Rooms == null) return result;

        var baseByName = new Dictionary<string, UndertaleRoom>(StringComparer.Ordinal);
        foreach (var r in baseline.Rooms)
        {
            if (r == null) continue;
            var name = GameData.Name(r.Name);
            if (!baseByName.ContainsKey(name)) baseByName[name] = r;
        }

        var editedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var er in edited.Rooms)
        {
            if (er == null) continue;
            var name = GameData.Name(er.Name);
            if (!editedNames.Add(name))
                result.AddWarning("duplicate room name: " + name + " (the later one is ignored by roomPatches on deploy)");
        }

        // Rename pairing: at the same index position an "old name disappears + new name appears", and the old name is not kept elsewhere -> treat it as a rename.
        // The builder side has no room position information, so this index pairing is the only way to express it (see the RoomPatch.Rename docs).
        var renames = new Dictionary<string, string>(StringComparer.Ordinal); // new name -> old name
        var renamedOld = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < edited.Rooms.Count; i++)
        {
            var er = edited.Rooms[i];
            if (er == null) continue;
            var name = GameData.Name(er.Name);
            if (baseByName.ContainsKey(name)) continue;           // This name already existed = not a rename
            if (i >= baseline.Rooms.Count) continue;
            var br = baseline.Rooms[i];
            if (br == null) continue;
            var oldName = GameData.Name(br.Name);
            if (editedNames.Contains(oldName)) continue;          // The old name is still taken by another room = not a rename
            if (renamedOld.Contains(oldName)) continue;
            if (!baseByName.TryGetValue(oldName, out var owner) || !ReferenceEquals(owner, br)) continue;
            renames[name] = oldName;
            renamedOld.Add(oldName);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var er in edited.Rooms)
        {
            if (er == null) continue;
            var name = GameData.Name(er.Name);
            if (!seen.Add(name)) continue;                        // Duplicate name: only handle the first
            if (baseByName.TryGetValue(name, out var br))
            {
                var patch = DiffRoom(br, er, name, result);
                ApplyOrderRemoval(baseline, edited, br, er, patch);
                if (!patch.IsEmpty) result.Patches.Add(patch);
                continue;
            }
            if (renames.TryGetValue(name, out var oldName2))
            {
                var br2 = baseByName[oldName2];
                var patch = DiffRoom(br2, er, oldName2, result);
                patch.Name = oldName2;
                patch.Rename = name;
                ApplyOrderRemoval(baseline, edited, br2, er, patch);
                result.Patches.Add(patch);                        // The rename itself counts as one change
                continue;
            }
            result.NewRooms.Add(NewRoomFrom(er, name, result));
        }

        // A vanilla room was deleted: it cannot be physically deleted (the number = ROOM table index), so express it as "removed from the room order".
        foreach (var kv in baseByName)
        {
            if (editedNames.Contains(kv.Key) || renamedOld.Contains(kv.Key)) continue;
            if (InRoomOrder(baseline, kv.Value)) result.Patches.Add(new RoomPatch { Name = kv.Key, RemoveFromOrder = true });
            else result.AddWarning("vanilla room " + kv.Key + " removed: it was not in the room order anyway, so this cannot be expressed (the change will not go into the mod)");
        }

        return result;
    }

    /// <summary>Whether the room is still in GeneralInfo.RoomOrder (deletion is expressed as removal; already-removed rooms are not emitted again).</summary>
    private static bool InRoomOrder(UndertaleData data, UndertaleRoom room)
    {
        var order = data.GeneralInfo?.RoomOrder;
        if (order == null) return true;                       // No order table (old format?) -> conservatively assume it is still there
        foreach (var e in order)
            if (e != null && ReferenceEquals(e.Resource, room)) return true;
        return false;
    }

    /// <summary>
    /// "The room still exists but was removed from RoomOrder" (the reversible expression of deleting a vanilla room in the editor):
    /// present in the baseline order but absent from the edited order => emit removeFromOrder, coexisting with the other diff fields.
    /// That way "save -> reopen (RoomPatchApply takes the room out of the order) -> save again" emits the patch again,
    /// and never quietly puts the room back into the order.
    /// </summary>
    private static void ApplyOrderRemoval(UndertaleData baseline, UndertaleData edited, UndertaleRoom br,
        UndertaleRoom er, RoomPatch patch)
    {
        if (patch.RemoveFromOrder == true) return;
        if (!InRoomOrder(edited, er) && InRoomOrder(baseline, br)) patch.RemoveFromOrder = true;
    }

    private static NewRoomDef NewRoomFrom(UndertaleRoom r, string name, RoomDiffResult result)
    {
        var def = new NewRoomDef
        {
            Name = name,
            Width = r.Width,
            Height = r.Height,
            Speed = r.Speed,
            Persistent = r.Persistent,
            Flags = (int)r.Flags,
            BackgroundColor = r.BackgroundColor,
            DrawBackgroundColor = r.DrawBackgroundColor,
        };
        if (r.Layers != null)
        {
            var allIds = new HashSet<uint>();
            foreach (var (_, inst) in RoomEdit.AllInstances(r)) allIds.Add(inst.InstanceID);
            foreach (var layer in r.Layers)
            {
                if (layer == null) continue;
                var spec = LayerSpec(layer, name, allIds, result);
                if (spec != null) def.Layers.Add(spec);
            }
        }
        return def;
    }

    private static RoomPatch DiffRoom(UndertaleRoom br, UndertaleRoom er, string name, RoomDiffResult result)
    {
        var patch = new RoomPatch { Name = name };
        if (br.Width != er.Width) patch.Width = er.Width;
        if (br.Height != er.Height) patch.Height = er.Height;
        if (br.Speed != er.Speed) patch.Speed = er.Speed;
        if (br.Persistent != er.Persistent) patch.Persistent = er.Persistent;
        if ((int)br.Flags != (int)er.Flags) patch.Flags = (int)er.Flags;
        if (br.BackgroundColor != er.BackgroundColor) patch.BackgroundColor = er.BackgroundColor;
        if (br.DrawBackgroundColor != er.DrawBackgroundColor) patch.DrawBackgroundColor = er.DrawBackgroundColor;

        var baseInst = Instances(br, name, result);
        var editInst = Instances(er, name, result);

        var (addedLayers, removedLayers) = DiffLayers(br, er, name, result, patch);

        // Instance diff: a new layer's initial instances are carried by LayersAdd; instances in a removed layer are deleted together with the layer.
        var carriedByAdd = new HashSet<uint>();
        foreach (var kv in baseInst)
        {
            if (editInst.ContainsKey(kv.Key)) continue;
            if (removedLayers.Contains(kv.Value.Layer)) continue;     // Deleted together with the layer
            patch.InstancesRemove.Add(new RoomInstanceRef { InstanceId = kv.Key });
        }

        foreach (var kv in editInst)
        {
            var e = kv.Value;
            if (!baseInst.TryGetValue(kv.Key, out var b))
            {
                if (addedLayers.Contains(e.Layer))
                {
                    carriedByAdd.Add(kv.Key);                          // Brand-new instance in a new layer
                    continue;
                }
                patch.InstancesAdd.Add(NewInstancePatch(e));
                continue;
            }
            if (!string.Equals(b.Layer, e.Layer, StringComparison.Ordinal)
                && addedLayers.Contains(e.Layer) && removedLayers.Contains(b.Layer))
            {
                carriedByAdd.Add(kv.Key);                              // Layer rebuilt as a whole: the new layer carries the instances
                continue;
            }
            var mod = DiffInstance(b, e);
            if (mod != null) patch.InstancesModify.Add(mod);
        }

        // Initial content of added layers (done after the instance diff, so we know which instances are carried by a layer)
        if (er.Layers != null)
            foreach (var layer in er.Layers)
            {
                if (layer == null) continue;
                var layerName = GameData.Name(layer.LayerName);
                if (!addedLayers.Contains(layerName)) continue;
                var spec = LayerSpec(layer, name, carriedByAdd, result);
                if (spec != null) patch.LayersAdd.Add(spec);
            }

        DiffTiles(br, er, name, patch, result, addedLayers);
        DiffLegacyTiles(br, er, name, patch, result, addedLayers);
        return patch;
    }

    private sealed record InstEntry(UndertaleRoom.GameObject Inst, string Layer);

    private static Dictionary<uint, InstEntry> Instances(UndertaleRoom room, string roomName, RoomDiffResult result)
    {
        var map = new Dictionary<uint, InstEntry>();
        foreach (var (layer, inst) in RoomEdit.AllInstances(room))
        {
            if (inst == null) continue;
            if (map.ContainsKey(inst.InstanceID))
            {
                result.AddWarning("duplicate instance ID in room " + roomName + ": " + inst.InstanceID + " (the later one is not diffed)");
                continue;
            }
            map[inst.InstanceID] = new InstEntry(inst, GameData.Name(layer.LayerName));
        }
        return map;
    }

    private static RoomInstancePatch NewInstancePatch(InstEntry e)
    {
        var inst = e.Inst;
        return new RoomInstancePatch
        {
            InstanceId = inst.InstanceID,
            Object = GameData.Name(inst.ObjectDefinition?.Name),
            X = inst.X,
            Y = inst.Y,
            Layer = e.Layer,
            ScaleX = inst.ScaleX,
            ScaleY = inst.ScaleY,
            Rotation = inst.Rotation,
            Color = inst.Color,
            ImageIndex = inst.ImageIndex,
            ImageSpeed = inst.ImageSpeed,
            Nonexistent = inst.Nonexistent,
        };
    }

    private static RoomInstancePatch? DiffInstance(InstEntry b, InstEntry e)
    {
        var bi = b.Inst;
        var ei = e.Inst;
        var mod = new RoomInstancePatch { InstanceId = ei.InstanceID };
        bool any = false;
        string bObj = GameData.Name(bi.ObjectDefinition?.Name), eObj = GameData.Name(ei.ObjectDefinition?.Name);
        if (!string.Equals(bObj, eObj, StringComparison.Ordinal)) { mod.Object = eObj; any = true; }
        if (bi.X != ei.X) { mod.X = ei.X; any = true; }
        if (bi.Y != ei.Y) { mod.Y = ei.Y; any = true; }
        if (!string.Equals(b.Layer, e.Layer, StringComparison.Ordinal)) { mod.Layer = e.Layer; any = true; }
        if (bi.ScaleX != ei.ScaleX) { mod.ScaleX = ei.ScaleX; any = true; }
        if (bi.ScaleY != ei.ScaleY) { mod.ScaleY = ei.ScaleY; any = true; }
        if (bi.Rotation != ei.Rotation) { mod.Rotation = ei.Rotation; any = true; }
        if (bi.Color != ei.Color) { mod.Color = ei.Color; any = true; }
        if (bi.ImageIndex != ei.ImageIndex) { mod.ImageIndex = ei.ImageIndex; any = true; }
        if (bi.ImageSpeed != ei.ImageSpeed) { mod.ImageSpeed = ei.ImageSpeed; any = true; }
        if (bi.Nonexistent != ei.Nonexistent) { mod.Nonexistent = ei.Nonexistent; any = true; }
        return any ? mod : null;
    }

    /// <summary>Compares the two sides' layer-name sets and emits LayersRemove; returns the set of added layer names (content is filled in later).</summary>
    private static (HashSet<string> Added, HashSet<string> Removed) DiffLayers(
        UndertaleRoom br, UndertaleRoom er, string name, RoomDiffResult result, RoomPatch patch)
    {
        var baseOrder = new List<string>();
        var baseSet = new HashSet<string>(StringComparer.Ordinal);
        if (br.Layers != null)
            foreach (var l in br.Layers)
            {
                if (l == null) continue;
                var n = GameData.Name(l.LayerName);
                if (baseSet.Add(n)) baseOrder.Add(n);
            }
        var editOrder = new List<string>();
        var editSet = new HashSet<string>(StringComparer.Ordinal);
        if (er.Layers != null)
            foreach (var l in er.Layers)
            {
                if (l == null) continue;
                var n = GameData.Name(l.LayerName);
                if (!editSet.Add(n))
                {
                    result.AddWarning("duplicate layer name in room " + name + ": " + n + " (the later one is not diffed)");
                    continue;
                }
                editOrder.Add(n);
            }

        var added = new HashSet<string>(editOrder.Where(n => !baseSet.Contains(n)), StringComparer.Ordinal);
        var removed = baseOrder.Where(n => !editSet.Contains(n)).ToList();

        // Keep at least one layer: deleting the last one cannot be expressed
        if (removed.Count >= baseOrder.Count && baseOrder.Count > 0)
        {
            var keep = removed[removed.Count - 1];
            removed.RemoveAt(removed.Count - 1);
            result.AddWarning("all layers of room " + name + " were deleted: keep at least one layer, so the deletion of layer " + keep + " will not go into the mod");
        }

        foreach (var n in removed) patch.LayersRemove.Add(n);
        return (added, new HashSet<string>(removed, StringComparer.Ordinal));
    }

    /// <summary>Turns a layer into a roomPatches layer spec (shared by added layers / a new room's initial layers).</summary>
    private static RoomLayer? LayerSpec(UndertaleRoom.Layer layer, string roomName, HashSet<uint> includeInstanceIds,
        RoomDiffResult result)
    {
        var name = GameData.Name(layer.LayerName);
        switch (layer.LayerType)
        {
            case UndertaleRoom.LayerType.Instances:
            {
                var spec = new RoomLayer
                {
                    Name = name,
                    Type = "instances",
                    Depth = layer.LayerDepth,
                    Visible = layer.IsVisible,
                };
                if (layer.InstancesData?.Instances != null)
                    foreach (var inst in layer.InstancesData.Instances)
                    {
                        if (inst == null || !includeInstanceIds.Contains(inst.InstanceID)) continue;
                        spec.Instances.Add(NewInstancePatch(new InstEntry(inst, name)));
                    }
                return spec;
            }
            case UndertaleRoom.LayerType.Tiles:
            {
                var spec = new RoomLayer
                {
                    Name = name,
                    Type = "tiles",
                    Depth = layer.LayerDepth,
                    Visible = layer.IsVisible,
                };
                var bg = layer.TilesData?.Background;
                if (bg != null) spec.Tileset = GameData.Name(bg.Name);
                var rows = layer.TilesData?.TileData;
                if (rows != null)
                    for (int y = 0; y < rows.Length; y++)
                    {
                        var row = rows[y];
                        if (row == null) continue;
                        for (int x = 0; x < row.Length; x++)
                            if ((row[x] & NativeTiles.IndexMask) != 0)
                                spec.Tiles.Add(new RoomTileCell { X = x, Y = y, Value = row[x] });
                    }
                return spec;
            }
            case UndertaleRoom.LayerType.Assets:
            {
                var spec = new RoomLayer
                {
                    Name = name,
                    Type = "assets",
                    Depth = layer.LayerDepth,
                    Visible = layer.IsVisible,
                };
                var ad = layer.AssetsData;
                if (ad?.LegacyTiles != null)
                    foreach (var t in ad.LegacyTiles)
                        if (t != null) spec.LegacyTiles.Add(NewTileDef(t));
                WarnUnexpressibleAssets(ad, roomName, name, result);
                return spec;
            }
            default:
                result.AddWarning("room " + roomName + " has a new layer " + name + " with type " + layer.LayerType +
                    ": roomPatches can only add instances/tiles/assets layers, so this layer's content will not go into the mod");
                return null;
        }
    }

    private static void WarnUnexpressibleAssets(UndertaleRoom.Layer.LayerAssetsData? ad, string roomName,
        string layerName, RoomDiffResult result)
    {
        if (ad == null) return;
        int n = (ad.Sprites?.Count ?? 0) + (ad.Sequences?.Count ?? 0) + (ad.NineSlices?.Count ?? 0)
                + (ad.ParticleSystems?.Count ?? 0) + (ad.TextItems?.Count ?? 0);
        if (n > 0)
            result.AddWarning("room " + roomName + " layer " + layerName + " contains " + n +
                " sprite/sequence/nine-slice resource instances: roomPatches can only express legacy tiles, so this content will not go into the mod");
    }

    private static RoomTileDef NewTileDef(UndertaleRoom.Tile t) => new()
    {
        InstanceId = t.InstanceID <= int.MaxValue ? (int)t.InstanceID : null,
        X = t.X,
        Y = t.Y,
        Sprite = t.SpriteDefinition == null ? null : GameData.Name(t.SpriteDefinition.Name),
        Background = t.BackgroundDefinition == null ? null : GameData.Name(t.BackgroundDefinition.Name),
        SourceX = t.SourceX,
        SourceY = t.SourceY,
        Width = t.Width,
        Height = t.Height,
        ScaleX = t.ScaleX,
        ScaleY = t.ScaleY,
        Color = t.Color,
    };

    private static void DiffTiles(UndertaleRoom br, UndertaleRoom er, string name, RoomPatch patch,
        RoomDiffResult result, HashSet<string> addedLayers)
    {
        if (er.Layers == null) return;
        foreach (var el in er.Layers)
        {
            var rows = el.TilesData?.TileData;
            if (rows == null || rows.Length == 0) continue;
            string layerName = GameData.Name(el.LayerName);
            if (addedLayers.Contains(layerName)) continue;            // Content is carried by LayersAdd
            var bl = FindLayer(br, layerName);
            var bRows = bl?.TilesData?.TileData;
            if (bRows == null || bRows.Length == 0) continue;         // The baseline has no tile layer of the same name: treat it as an added layer
            if (bl?.TilesData?.Background != null && el.TilesData?.Background != null
                && !ReferenceEquals(bl.TilesData.Background, el.TilesData.Background))
                result.AddWarning("room " + name + " tile layer " + layerName + " tileset " +
                    GameData.Name(el.TilesData.Background.Name) + " (roomPatches cannot change the tileset, the baseline one is kept)");
            var cells = new List<RoomTileCell>();
            int oob = 0;
            for (int y = 0; y < rows.Length; y++)
            {
                var row = rows[y];
                if (row == null) continue;
                if (y >= bRows.Length || bRows[y] == null)
                {
                    int nz = row.Count(v => (v & NativeTiles.IndexMask) != 0);
                    if (nz > 0) oob += nz;
                    continue;
                }
                var brow = bRows[y];
                for (int x = 0; x < row.Length; x++)
                {
                    if (x >= brow.Length)
                    {
                        if ((row[x] & NativeTiles.IndexMask) != 0) oob++;
                        continue;
                    }
                    if (row[x] != brow[x]) cells.Add(new RoomTileCell { X = x, Y = y, Value = row[x] });
                }
            }
            if (oob > 0)
                result.AddWarning("room " + name + " tile layer " + layerName + " has " + oob +
                    " cells outside the baseline size: restore the room size or reopen the project first (the extra cells will not go into the mod)");
            if (cells.Count > 0) patch.TilesSet.Add(new RoomTileSet { Layer = layerName, Cells = cells });
        }
    }

    /// <summary>Compares legacy tiles layer by layer (by TileKey set); replaces the whole layer when anything changed.</summary>
    private static void DiffLegacyTiles(UndertaleRoom br, UndertaleRoom er, string name, RoomPatch patch,
        RoomDiffResult result, HashSet<string> addedLayers)
    {
        if (er.Layers == null) return;
        foreach (var el in er.Layers)
        {
            if (el.LayerType != UndertaleRoom.LayerType.Assets) continue;
            string layerName = GameData.Name(el.LayerName);
            if (addedLayers.Contains(layerName)) continue;            // Content is carried by LayersAdd
            var bl = FindLayer(br, layerName);
            if (bl?.AssetsData?.LegacyTiles == null) continue;        // The baseline has no legacy tile layer of the same name
            var a = bl.AssetsData.LegacyTiles.Where(t => t != null).Select(TileKey).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var b = el.AssetsData!.LegacyTiles!.Where(t => t != null).Select(TileKey).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (a.SequenceEqual(b)) continue;
            var set = new RoomLegacyTiles { Layer = layerName };
            foreach (var t in el.AssetsData!.LegacyTiles!)
                if (t != null) set.Tiles.Add(NewTileDef(t));
            patch.LegacyTilesSet.Add(set);
        }
    }

    private static string TileKey(UndertaleRoom.Tile t) =>
        t.InstanceID + "|" + t.X + "|" + t.Y + "|" + GameData.Name(t.SpriteDefinition?.Name) + "|" +
        GameData.Name(t.BackgroundDefinition?.Name) + "|" +
        t.SourceX + "|" + t.SourceY + "|" + t.Width + "|" + t.Height + "|" + t.ScaleX + "|" + t.ScaleY + "|" + t.Color;

    private static UndertaleRoom.Layer? FindLayer(UndertaleRoom room, string name)
    {
        if (room.Layers == null) return null;
        foreach (var l in room.Layers)
            if (string.Equals(GameData.Name(l.LayerName), name, StringComparison.Ordinal)) return l;
        foreach (var l in room.Layers)
            if (string.Equals(GameData.Name(l.LayerName), name, StringComparison.OrdinalIgnoreCase)) return l;
        return null;
    }
}
