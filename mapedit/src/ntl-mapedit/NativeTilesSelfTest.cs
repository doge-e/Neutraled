using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// native-tiles-test: runs the native LayerTilesData batch-editing loop on a working copy of the real data.win.
/// The source file is read-only; all writes go under workDir (the caller passes a tmp directory).
/// </summary>
public static class NativeTilesSelfTest
{
    private sealed class Candidate
    {
        public UndertaleRoom Room = null!;
        public UndertaleRoom.Layer Layer = null!;
        public UndertaleBackground Background = null!;
        public uint SampleValue;
        public int CellW, CellH, Rows, Ox, Oy;
        public int RectX, RectY, LineX, LineY, FloodX, FloodY;
        public List<Point> Singles = new();
    }

    public static int Run(string src, string workDir)
    {
        int fails = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
            if (!ok) fails++;
        }
        void Note(string text) => Console.WriteLine("     " + text);

        try
        {
            if (!File.Exists(src))
            {
                Console.WriteLine("FAIL source data.win does not exist: " + src);
                return 1;
            }
            var srcFull = Path.GetFullPath(src);
            var srcInfo = new FileInfo(srcFull);
            if (srcInfo.Length < 1024 * 1024)
            {
                Console.WriteLine("FAIL source data.win is too small; probably not a vanilla file: " + srcFull);
                return 1;
            }

            var workFull = Path.GetFullPath(workDir);
            var gameRoot = FileRole.FindGameRoot();
            if (gameRoot != null && IsUnderPath(workFull, gameRoot))
            {
                Console.WriteLine("FAIL workDir is inside the real game directory; refusing to write: " + workFull);
                return 1;
            }
            if (gameRoot != null &&
                (IsUnderPath(workFull, Path.Combine(gameRoot, "backup")) ||
                 IsUnderPath(workFull, Path.Combine(gameRoot, "Neutraled", "backup"))))
            {
                Console.WriteLine("FAIL workDir is inside the backup directory; refusing to write: " + workFull);
                return 1;
            }

            Directory.CreateDirectory(workFull);
            var fixture = Path.Combine(workFull, "native-tiles-" + Environment.ProcessId);
            if (Directory.Exists(fixture)) Directory.Delete(fixture, true);
            Directory.CreateDirectory(fixture);
            var sourceWin = Path.Combine(fixture, "data.win");
            File.Copy(srcFull, sourceWin, true);
            // File.Copy inherits the read-only attribute of the vanilla backup; the copy must be writable.
            File.SetAttributes(sourceWin, FileAttributes.Normal);

            var outWin = Path.Combine(workFull, "out.win");
            if (File.Exists(outWin)) File.Delete(outWin);
            if (File.Exists(outWin + ".bak")) File.Delete(outWin + ".bak");

            string srcHashBefore = Sha256(srcFull);
            Note("Source: " + srcFull);
            Note("fixture: " + fixture);
            Note("out: " + outWin);

            using var gd = new GameData(sourceWin);
            var candidate = FindCandidate(gd);
            if (candidate == null)
            {
                Console.WriteLine("FAIL no room/layer found with native non-zero tiles + a usable tileset + enough blank cells");
                return 1;
            }
            var room = candidate.Room;
            var layer = candidate.Layer;
            string roomName = GameData.Name(room.Name);
            string layerName = GameData.Name(layer.LayerName);
            var (cw, ch) = NativeTiles.CellSize(layer);
            Note($"Room: {roomName}  layer: {layerName}  grid={layer.TilesData!.TilesX}x{layer.TilesData.TilesY}  cell={cw}x{ch}  offset=({layer.XOffset},{layer.YOffset})");
            Note($"tileset: {GameData.Name(candidate.Background.Name)}  rows={candidate.Rows}  baseNativeTiles={NativeTiles.CountNonZero(layer)}");

            using var doc = new EditorDocument(gd, sourceWin);
            doc.OpenRoom(room);
            int baseCount = NativeTiles.CountNonZero(layer);
            string baseHash = Digest(layer);
            Check(baseCount == NativeTiles.CountNonZero(layer) && baseCount > 0, "Baseline: target native layer has non-zero tiles");

            var brush = NativeTileBrush.FromValue(candidate.Background, candidate.SampleValue);
            Check(brush.TileId > 0, $"Brush comes from the native tileset (id={brush.TileId} flags={brush.Flags})");

            // ---- Palette: enumerate native tilesets + generate thumbnails ----
            var tilesets = NativeTileEdit.EnumerateTilesets(gd, room);
            var info = tilesets.FirstOrDefault(t => ReferenceEquals(t.Background, candidate.Background));
            Check(tilesets.Count > 0 && info != null,
                $"Palette: enumerated {tilesets.Count} native tilesets (including the target tileset)");
            if (info != null)
            {
                Check(info.TileWidth == cw && info.TileHeight == ch,
                    $"Palette: tile size {info.TileWidth}x{info.TileHeight} matches layer grid {cw}x{ch} exactly");
                using var sheet = NativeTileEdit.BuildSheet(gd, info);
                Check(sheet != null && sheet.Width > 0 && sheet.Height > 0,
                    $"Palette: thumbnail generated {sheet?.Width}x{sheet?.Height}");
            }

            // The shape helpers (RoomEdit.TileCellRect/TileCellLine) take "content coordinates": they round
            // by cell size themselves and do not know the layer's XOffset/YOffset. The test therefore must
            // not add layer offsets to the endpoints, or the helpers would divide again and shift the whole
            // shape by one cell (with ch4 offset=(0,-5) straight-line changed=0). Offset conversion is handled by NativeTileEdit.SnapCell alone (see the "offset" assertions below).
            Point ContentPx(int x, int y) => new(x * cw, y * ch);
            Point CellOf(Point p) => new(p.X / cw, p.Y / ch);
            var rectCells = RoomEdit.TileCellRect(ContentPx(candidate.RectX, candidate.RectY),
                    ContentPx(candidate.RectX + 3, candidate.RectY + 2), new SizeF(cw, ch))
                .Select(CellOf).Distinct().ToList();
            var lineCells = RoomEdit.TileCellLine(ContentPx(candidate.LineX, candidate.LineY),
                    ContentPx(candidate.LineX + 5, candidate.LineY), new SizeF(cw, ch))
                .Select(CellOf).Distinct().ToList();
            var rectExpected = new List<Point>();
            for (int yy = candidate.RectY; yy <= candidate.RectY + 2; yy++)
                for (int xx = candidate.RectX; xx <= candidate.RectX + 3; xx++)
                    rectExpected.Add(new Point(xx, yy));
            var lineExpected = Enumerable.Range(0, 6)
                .Select(i => new Point(candidate.LineX + i, candidate.LineY)).ToList();
            Check(rectCells.Count == 12, "R: rectangle cell count 4x3=12");
            Check(lineCells.Count == 6, "L: line cell count 6x1=6");
            Check(rectCells.OrderBy(p => p.Y).ThenBy(p => p.X).SequenceEqual(rectExpected),
                "R: rectangle cell coordinates match content coordinates (layer offset does not affect shape rounding)");
            Check(lineCells.SequenceEqual(lineExpected),
                "L: line cell coordinates match content coordinates (layer offset does not affect shape rounding)");
            var snapWorld = new PointF(candidate.Ox + candidate.RectX * cw + cw / 2f,
                candidate.Oy + candidate.RectY * ch + ch / 2f);
            Check(NativeTileEdit.SnapCell(layer, snapWorld, out var snappedCell) &&
                  snappedCell == new Point(candidate.RectX, candidate.RectY),
                $"Offset: SnapCell maps world coordinates back to layer cell ({candidate.RectX},{candidate.RectY}) (offset=({candidate.Ox},{candidate.Oy}))");

            // ---- T: draw N single cells ----
            doc.PushUndo();
            int c1 = NativeTileEdit.PaintCells(layer, brush, candidate.Singles);
            int n1 = NativeTiles.CountNonZero(layer);
            Check(c1 == candidate.Singles.Count && n1 == baseCount + c1,
                $"T: single-cell paint {candidate.Singles.Count} (changed={c1}, count {baseCount}->{n1})");

            // ---- R: rectangle ----
            doc.PushUndo();
            int c2 = NativeTileEdit.PaintCells(layer, brush, rectCells);
            int n2 = NativeTiles.CountNonZero(layer);
            Check(c2 == rectCells.Count && n2 == n1 + c2,
                $"R: rectangle paint 4x3 (changed={c2}, count {n1}->{n2})");

            // ---- L: line ----
            doc.PushUndo();
            int c3 = NativeTileEdit.PaintCells(layer, brush, lineCells);
            int n3 = NativeTiles.CountNonZero(layer);
            Check(c3 == lineCells.Count && n3 == n2 + c3,
                $"L: line paint 6x1 (changed={c3}, count {n2}->{n3})");

            string hash3 = Digest(layer);

            // ---- Region selection + copy / paste / cut / delete ----
            var occupied = NativeTiles.Cells(layer).Select(c => new NativeTileRef(layer, c.X, c.Y)).ToList();
            var pair = new List<NativeTileRef>();
            foreach (var t in occupied)
            {
                var right = occupied.FirstOrDefault(o => o.X == t.X + 1 && o.Y == t.Y);
                if (right != null) { pair.Add(t); pair.Add(right); break; }
            }
            Check(pair.Count == 2, "Selection: found two adjacent non-zero cells");
            if (pair.Count == 2)
            {
                doc.SetNativeSelection(pair);
                Check(doc.NativeSelectionCount == 2, "Selection: set 2 native cells");
                int copied = doc.CopyNativeSelection();
                Check(copied == 2 && doc.NativeClipboardCount == 2,
                    $"Copy: clipboard {copied} cells, cell size {doc.NativeClipboardCellSize.Width}x{doc.NativeClipboardCellSize.Height}");

                bool zeroPair = FindZeroHorizontalPair(layer, out int px, out int py);
                Check(zeroPair, "Paste: found a 2x1 blank target area");
                if (zeroPair)
                {
                    int beforePaste = NativeTiles.CountNonZero(layer);
                    int pasted = doc.PasteNativeTiles(layer, px, py);
                    int afterPaste = NativeTiles.CountNonZero(layer);
                    Check(pasted == 2 && afterPaste == beforePaste + 2 && doc.NativeSelectionCount == 2,
                        $"Paste: wrote {pasted} cells at ({px},{py}) (count {beforePaste}->{afterPaste})");
                    Check(doc.Undo() && NativeTiles.CountNonZero(layer) == beforePaste && Digest(layer) == hash3,
                        "Paste: undo restores the batch result");
                    Check(doc.Redo() && NativeTiles.CountNonZero(layer) == beforePaste + 2,
                        "Paste: redo restores the paste result");
                    Check(doc.Undo() && NativeTiles.CountNonZero(layer) == beforePaste && Digest(layer) == hash3,
                        "Paste: undo again returns to the batch result");
                }

                doc.SetNativeSelection(pair);
                int cut = doc.CutNativeSelection();
                Check(cut == 2 && NativeTiles.CountNonZero(layer) == n3 - 2 && doc.NativeClipboardCount == 2,
                    $"Cut: {cut} cells (count {n3}->{NativeTiles.CountNonZero(layer)})");
                Check(doc.Undo() && NativeTiles.CountNonZero(layer) == n3 && Digest(layer) == hash3,
                    "Cut: undo restores");

                doc.SetNativeSelection(pair);
                int deleted = doc.DeleteNativeTileSelection();
                Check(deleted == 2 && NativeTiles.CountNonZero(layer) == n3 - 2,
                    $"Delete: {deleted} cells (count {n3}->{NativeTiles.CountNonZero(layer)})");
                Check(doc.Undo() && NativeTiles.CountNonZero(layer) == n3 && Digest(layer) == hash3,
                    "Delete: undo restores");
            }
            // ---- K: paint bucket ----
            doc.PushUndo();
            int c4 = NativeTileEdit.FloodFill(layer, brush, new Point(candidate.FloodX, candidate.FloodY));
            int n4 = NativeTiles.CountNonZero(layer);
            Check(c4 > 0 && n4 == n3 + c4,
                $"K: paint bucket (changed={c4}, count {n3}->{n4})");
            string finalHash = Digest(layer);
            // Right-click erase goes through FloodErase: it clears a whole connected region, and undo must restore the paint-bucket result.
            doc.PushUndo();
            int cErase = NativeTileEdit.FloodErase(layer, new Point(candidate.FloodX, candidate.FloodY));
            int nErase = NativeTiles.CountNonZero(layer);
            Check(cErase > 0 && nErase == n4 - cErase,
                $"X: right-click FloodErase connected region (changed={cErase}, count {n4}->{nErase})");
            Check(doc.Undo() && NativeTiles.CountNonZero(layer) == n4 && Digest(layer) == finalHash,
                "X: FloodErase undo restores the paint-bucket result");

            // ---- undo restores everything ----
            bool undone = true;
            for (int i = 0; i < 4; i++) undone &= doc.Undo();
            int nu = NativeTiles.CountNonZero(layer);
            string hu = Digest(layer);
            Check(undone && nu == baseCount && hu == baseHash,
                $"undo x4: restores baseline (count={nu}, hash {(hu == baseHash ? "match" : "mismatch")})");

            // ---- redo everything ----
            bool redone = true;
            for (int i = 0; i < 4; i++) redone &= doc.Redo();
            int nr = NativeTiles.CountNonZero(layer);
            string hr = Digest(layer);
            Check(redone && nr == n4 && hr == finalHash,
                $"redo x4: restores the batch result (count={nr}, hash {(hr == finalHash ? "match" : "mismatch")})");

            Check(doc.Undo(), "undo/redo traversal: undo #1");
            bool midDifferent = NativeTiles.CountNonZero(layer) != n4 || Digest(layer) != finalHash;
            Check(midDifferent, "undo/redo traversal: intermediate state is indeed different");
            Check(doc.Redo() && NativeTiles.CountNonZero(layer) == n4 && Digest(layer) == finalHash,
                "undo/redo traversal: redo #1 returns to the batch result");


            // ---- save ----
            var save = doc.Save(outWin, false, fixture);
            Check(save.Ok && File.Exists(outWin), "save: wrote out.win" + (save.Ok ? "" : " (" + save.Error + ")"));
            if (save.Ok)
            {
                Note($"out.win: {new FileInfo(outWin).Length} bytes");
            }
            doc.Dispose();

            // ---- Re-read GameData and compare ----
            using var gd2 = new GameData(outWin);
            var room2 = gd2.FindRoom(roomName);
            Check(room2 != null, "reload: found the room again by name");
            if (room2 != null)
            {
                var layer2 = FindLayer(room2, layerName);
                Check(layer2 != null, "reload: found the native Tiles layer again by name");
                if (layer2 != null)
                {
                    int n5 = NativeTiles.CountNonZero(layer2);
                    string h5 = Digest(layer2);
                    Check(n5 == n4 && h5 == finalHash,
                        $"reload: count and content match (count={n5}, hash {(h5 == finalHash ? "match" : "mismatch")})");

                    // ---- undo/redo traversal after reload (erase a single cell) ----
                    using var doc2 = new EditorDocument(gd2, outWin);
                    doc2.OpenRoom(room2);
                    var hit = FirstNonZero(layer2);
                    Check(hit.HasValue, "reload: found a non-zero cell for the traversal test");
                    if (hit.HasValue)
                    {
                        doc2.PushUndo();
                        int ce = NativeTileEdit.EraseCells(layer2, new[] { hit.Value });
                        int n6 = NativeTiles.CountNonZero(layer2);
                        Check(ce == 1 && n6 == n4 - 1, $"reload traversal: erased 1 cell (count {n4}->{n6})");
                        Check(doc2.Undo() && NativeTiles.CountNonZero(layer2) == n4 && Digest(layer2) == finalHash,
                            "reload traversal: undo restores");
                        Check(doc2.Redo() && NativeTiles.CountNonZero(layer2) == n4 - 1,
                            "reload traversal: redo erases");
                        Check(doc2.Undo() && NativeTiles.CountNonZero(layer2) == n4 && Digest(layer2) == finalHash,
                            "reload traversal: undo again returns to the final content");
                    }
                    doc2.Dispose();
                }
            }

            // ---- AddTileLayer: prefers creating a native LayerTilesData ----
            string outLayerWin = Path.Combine(workFull, "out-layer.win");
            if (File.Exists(outLayerWin)) File.Delete(outLayerWin);
            if (File.Exists(outLayerWin + ".bak")) File.Delete(outLayerWin + ".bak");
            using (var layerGd = new GameData(sourceWin))
            {
                var layerRoom = layerGd.FindRoom(roomName);
                Check(layerRoom != null, "AddTileLayer: found the target room by name");
                if (layerRoom != null)
                {
                    var preferred = layerRoom.Layers?.FirstOrDefault(NativeTiles.IsNative)?.TilesData?.Background;
                    int beforeLayers = layerRoom.Layers?.Count(NativeTiles.IsNative) ?? 0;
                    var added = RoomEdit.AddTileLayer(layerGd.Data, layerRoom, "C3c Native Added", -12345, preferred);
                    int afterLayers = layerRoom.Layers?.Count(NativeTiles.IsNative) ?? 0;
                    Check(added != null && NativeTiles.IsNative(added) && afterLayers == beforeLayers + 1,
                        $"AddTileLayer: created a native Tiles layer (native layers {beforeLayers}->{afterLayers})");
                    if (added?.TilesData != null)
                    {
                        Check(added.AssetsData?.LegacyTiles == null, "AddTileLayer: no LegacyTiles compatibility layer was created");
                        var td = added.TilesData;
                        Check(td.Background != null && td.TilesX > 0 && td.TilesY > 0,
                            $"AddTileLayer: tileset={GameData.Name(td.Background?.Name)} grid={td.TilesX}x{td.TilesY}");
                        int rows = NativeTiles.Rows(added);
                        bool shape = rows == (int)td.TilesY;
                        for (int y = 0; shape && y < rows; y++) shape = NativeTiles.Cols(added, y) == (int)td.TilesX;
                        Check(shape, "AddTileLayer: every row length exactly equals TilesX (satisfies UTMT serialization constraint)");
                        var addedBrush = NativeTileBrush.FromValue(td.Background, candidate.SampleValue);
                        int painted = NativeTileEdit.PaintCells(added, addedBrush, new[] { new Point(0, 0) });
                        Check(painted == 1 && NativeTiles.CountNonZero(added) == 1,
                            "AddTileLayer: wrote 1 native tile at (0,0)");
                        string addedName = GameData.Name(added.LayerName);
                        using (var fs = File.Create(outLayerWin)) UndertaleIO.Write(fs, layerGd.Data, m => { });
                        using (var gd3 = new GameData(outLayerWin))
                        {
                            var room3 = gd3.FindRoom(roomName);
                            var added3 = room3?.Layers?.FirstOrDefault(l =>
                                NativeTiles.IsNative(l) &&
                                string.Equals(GameData.Name(l.LayerName), addedName, StringComparison.OrdinalIgnoreCase));
                            Check(added3 != null && NativeTiles.CountNonZero(added3) == 1,
                                $"AddTileLayer: after save and reload, the new layer {addedName} still has 1 native tile");
                            Note($"out-layer.win: {new FileInfo(outLayerWin).Length} bytes");
                        }
                    }
                }
            }

            string srcHashAfter = Sha256(srcFull);
            Check(srcHashAfter == srcHashBefore, "Source file read-only: SHA256 unchanged before and after the test");
            Check(srcHashBefore != Sha256(outWin), "out.win differs from the source file (content was actually written)");
            Check(File.Exists(outLayerWin) && srcHashBefore != Sha256(outLayerWin),
                "out-layer.win was created and differs from the source file");

            Console.WriteLine(fails == 0 ? "RESULT PASS native-tiles-test" : $"RESULT FAIL native-tiles-test ({fails} failures)");
            return fails == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL exception: " + ex);
            return 1;
        }
    }

    private static UndertaleRoom.Layer? FindLayer(UndertaleRoom room, string layerName)
    {
        return room.Layers?.FirstOrDefault(l =>
            NativeTiles.IsNative(l) &&
            string.Equals(GameData.Name(l.LayerName), layerName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsUnderPath(string path, string root)
    {
        string p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase)) return true;
        return p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(r + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static Point? FirstNonZero(UndertaleRoom.Layer layer)
    {
        foreach (var (x, y, _) in NativeTiles.Cells(layer)) return new Point(x, y);
        return null;
    }

    private static Candidate? FindCandidate(GameData gd)
    {
        Candidate? fallback = null;
        foreach (var room in gd.Rooms)
        {
            if (room.Layers == null) continue;
            foreach (var layer in room.Layers)
            {
                if (!NativeTiles.IsNative(layer)) continue;
                var bg = layer.TilesData!.Background;
                if (bg?.Texture == null || bg.GMS2TileWidth <= 0 || bg.GMS2TileHeight <= 0) continue;
                if (NativeTiles.CountNonZero(layer) <= 0) continue;
                uint sample = 0;
                bool sampleOk = false;
                foreach (var (_, _, value) in NativeTiles.Cells(layer))
                {
                    int id = NativeTiles.TileId(value);
                    if (!NativeTiles.IsTileIdValid(bg, id)) continue;
                    if (gd.Tile(bg, id, NativeTiles.Flags(value)) == null) continue;
                    sample = value;
                    sampleOk = true;
                    break;
                }
                if (!sampleOk) continue;
                var c = Analyze(room, layer, bg, sample);
                if (c == null) continue;
                bool offset = (int)MathF.Round(layer.XOffset) != 0 || (int)MathF.Round(layer.YOffset) != 0;
                if (offset) return c;
                fallback ??= c;
            }
        }
        return fallback;
    }

    private static Candidate? Analyze(UndertaleRoom room, UndertaleRoom.Layer layer,
        UndertaleBackground bg, uint sample)
    {
        var (w, h) = NativeTiles.CellSize(layer);
        int rows = NativeTiles.Rows(layer);
        if (rows < 3) return null;
        int Ox = (int)MathF.Round(layer.XOffset), Oy = (int)MathF.Round(layer.YOffset);
        var used = new HashSet<(int X, int Y)>();

        if (!FindZeroRect(layer, 4, 3, used, out int rx, out int ry)) return null;
        for (int y = ry; y < ry + 3; y++)
            for (int x = rx; x < rx + 4; x++) used.Add((x, y));

        if (!FindZeroLine(layer, 6, used, out int lx, out int ly)) return null;
        for (int i = 0; i < 6; i++) used.Add((lx + i, ly));

        var singles = new List<Point>();
        for (int y = 0; y < rows && singles.Count < 12; y++)
        {
            int cols = NativeTiles.Cols(layer, y);
            for (int x = 0; x < cols && singles.Count < 12; x++)
            {
                if (used.Contains((x, y))) continue;
                if (!IsZero(layer, x, y)) continue;
                singles.Add(new Point(x, y));
                used.Add((x, y));
            }
        }
        if (singles.Count < 12) return null;

        if (!FindFirstZero(layer, used, out int fx, out int fy)) return null;

        return new Candidate
        {
            Room = room,
            Layer = layer,
            Background = bg,
            SampleValue = sample,
            CellW = w,
            CellH = h,
            Rows = rows,
            Ox = Ox,
            Oy = Oy,
            RectX = rx,
            RectY = ry,
            LineX = lx,
            LineY = ly,
            FloodX = fx,
            FloodY = fy,
            Singles = singles,
        };
    }

    private static bool IsZero(UndertaleRoom.Layer layer, int x, int y) =>
        NativeTiles.TileId(NativeTiles.Get(layer, x, y)) == 0;

    private static bool FindZeroHorizontalPair(UndertaleRoom.Layer layer, out int ox, out int oy)
    {
        ox = oy = 0;
        int rows = NativeTiles.Rows(layer);
        for (int y = 0; y < rows; y++)
        {
            int cols = NativeTiles.Cols(layer, y);
            for (int x = 0; x + 1 < cols; x++)
            {
                if (!IsZero(layer, x, y) || !IsZero(layer, x + 1, y)) continue;
                ox = x; oy = y;
                return true;
            }
        }
        return false;
    }

    private static bool FindZeroRect(UndertaleRoom.Layer layer, int rw, int rh,
        HashSet<(int X, int Y)> used, out int ox, out int oy)
    {
        ox = oy = 0;
        int rows = NativeTiles.Rows(layer);
        for (int y = 0; y + rh <= rows; y++)
        {
            int cols = int.MaxValue;
            for (int yy = y; yy < y + rh; yy++) cols = Math.Min(cols, NativeTiles.Cols(layer, yy));
            for (int x = 0; x + rw <= cols; x++)
            {
                bool ok = true;
                for (int yy = y; yy < y + rh && ok; yy++)
                    for (int xx = x; xx < x + rw; xx++)
                    {
                        if (used.Contains((xx, yy)) || !IsZero(layer, xx, yy)) { ok = false; break; }
                    }
                if (!ok) continue;
                ox = x; oy = y;
                return true;
            }
        }
        return false;
    }

    private static bool FindZeroLine(UndertaleRoom.Layer layer, int len,
        HashSet<(int X, int Y)> used, out int ox, out int oy)
    {
        ox = oy = 0;
        int rows = NativeTiles.Rows(layer);
        for (int y = 0; y < rows; y++)
        {
            int cols = NativeTiles.Cols(layer, y);
            for (int x = 0; x + len <= cols; x++)
            {
                bool ok = true;
                for (int i = 0; i < len; i++)
                    if (used.Contains((x + i, y)) || !IsZero(layer, x + i, y)) { ok = false; break; }
                if (!ok) continue;
                ox = x; oy = y;
                return true;
            }
        }
        return false;
    }

    private static bool FindFirstZero(UndertaleRoom.Layer layer, HashSet<(int X, int Y)> used,
        out int ox, out int oy)
    {
        ox = oy = 0;
        int rows = NativeTiles.Rows(layer);
        for (int y = 0; y < rows; y++)
        {
            int cols = NativeTiles.Cols(layer, y);
            for (int x = 0; x < cols; x++)
            {
                if (used.Contains((x, y)) || !IsZero(layer, x, y)) continue;
                ox = x; oy = y;
                return true;
            }
        }
        return false;
    }

    /// <summary>Stable content digest: layer names/sizes/background + every uint (including 0), not tied to object identity.</summary>
    private static string Digest(UndertaleRoom.Layer layer)
    {
        ulong h = 1469598103934665603UL;
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        void MixString(string s)
        {
            foreach (char ch in s) Mix(ch);
            Mix(0xFFFFFFFFUL);
        }
        MixString(GameData.Name(layer.LayerName));
        Mix((ulong)(int)layer.LayerType);
        MixString(GameData.Name(layer.TilesData?.Background?.Name));
        Mix((ulong)(uint)(int)MathF.Round(layer.XOffset));
        Mix((ulong)(uint)(int)MathF.Round(layer.YOffset));
        Mix(layer.TilesData?.TilesX ?? 0);
        Mix(layer.TilesData?.TilesY ?? 0);
        var rows = layer.TilesData?.TileData;
        Mix((ulong)(rows?.Length ?? 0));
        if (rows != null)
        {
            foreach (var row in rows)
            {
                Mix((ulong)(row?.Length ?? 0));
                if (row == null) continue;
                foreach (uint v in row) Mix(v);
            }
        }
        return h.ToString("X16");
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(fs));
    }
}
