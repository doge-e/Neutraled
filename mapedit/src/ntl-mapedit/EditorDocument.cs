using System.Drawing;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// One editing session: a loaded data.win, the current room, the selection, an undo
/// stack of room snapshots and a small cache of rendered room bitmaps.
/// </summary>
public sealed class EditorDocument : IDisposable
{
    public GameData Game { get; }
    public string FilePath { get; private set; }
    /// <summary>Task 60: install root / chapter / data source of this file, derived once when the document is created.</summary>
    public ProjectContext Project { get; }
    public UndertaleRoom? Room { get; private set; }
    public List<UndertaleRoom.GameObject> Selection { get; } = new();
    public UndertaleRoom.Tile? SelectedTile { get; private set; }
    /// <summary>Cell in a native GMS2 tile layer (TilesData), selected when the legacy tile list has no hit.</summary>
    public NativeTileRef? SelectedNativeTile { get; private set; }
    /// <summary>Asset-layer sprite instance selection (LayerAssetsData.Sprites / NineSlices).</summary>
    public UndertaleRoom.SpriteInstance? SelectedSprite { get; private set; }
    public UndertaleRoom.Layer? SelectedSpriteLayer { get; private set; }
    public bool Dirty { get; private set; }
    public HashSet<string> EditedRooms { get; } = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Bitmap> _renders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _renderOrder = new();
    // P1-8: the undo stack changed from Stack to List<UndoEntry> (end = stack top), so each command's description can be recorded,
    // and the oldest entry can be dropped when over the limit (Stack cannot remove from the bottom).
    private readonly List<UndoEntry> _undo = new();
    private readonly List<UndoEntry> _redo = new();
    private int _undoLimit = DefaultUndoLimit;
    private bool _disposed;

    // ---------------------------------------------------------------- backups
    // P0-11: back up and rotate before saving. Previously only the "first save" left a .bak, never updated afterwards —
    // ten edits later there was still only the initial version, unrecoverable when something went wrong. Now it backs up every ≥5 minutes and rotates:
    // path.bak → path.bak.1 → … → path.bak.10, oldest discarded (10 numbered copies + the current .bak).
    private const int BackupKeep = 10;
    private static readonly TimeSpan BackupMinInterval = TimeSpan.FromSeconds(300);
    /// <summary>
    /// Full path of the backup file the last Save actually wrote; null = no backup this time (first save has no old file /
    /// less than 5 minutes since the last backup / IO failure). The status bar uses it to tell the user "where the previous version was stored".
    /// </summary>
    public string? LastBackupPath { get; private set; }

    public event Action? StateChanged;      // title / dirty / undo availability
    public event Action? RoomChanged;       // current room object or its content changed
    public event Action? SelectionChanged;
    public event Action? RoomsChanged;      // room set / room names changed (list needs rebuild)

    public EditorDocument(GameData game, string path) : this(game, path, null) { }

    /// <summary>
    /// Task 60: the project context is derived once, here, so opening a file no longer probes the install root in the
    /// editor, the save-safety check and the status badge separately. A caller that already probed passes it in.
    /// </summary>
    public EditorDocument(GameData game, string path, ProjectContext? project)
    {
        Game = game;
        FilePath = path;
        Project = project ?? ProjectContext.ForFile(path);
        // P1-8: the undo stack limit is an editor-level preference (%APPDATA%\Neutraled\settings.json, same directory as the key bindings);
        // a missing/corrupt file always falls back to the default 100, so configuration problems never affect opening files.
        _undoLimit = EditorPrefs.ClampUndoLimit(EditorPrefs.LoadUndoLimit());
        // P0-11: when opening a file, delete leftover numbered backups from rotation (.bak.11, .bak.12 …).
        // All IO exceptions are swallowed internally; cleanup failures do not affect opening the file.
        CleanupStaleBackups(path);
    }

    // ---------------------------------------------------------------- rooms

    public void OpenRoom(UndertaleRoom? room)
    {
        if (ReferenceEquals(room, Room)) return;
        Room = room;
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        RoomChanged?.Invoke();
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public string RoomName(UndertaleRoom? room = null) => GameData.Name((room ?? Room)?.Name);

    // ------------------------------------------------------------ selection

    public bool IsSelected(UndertaleRoom.GameObject inst) => Selection.Contains(inst);

    public void SelectOnly(UndertaleRoom.GameObject? inst)
    {
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        Selection.Clear();
        if (inst != null) Selection.Add(inst);
        SelectionChanged?.Invoke();
    }

    public void SelectMany(IEnumerable<UndertaleRoom.GameObject> insts, bool additive)
    {
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        if (!additive) Selection.Clear();
        foreach (var i in insts)
            if (!Selection.Contains(i)) Selection.Add(i);
        SelectionChanged?.Invoke();
    }

    public void ToggleSelection(UndertaleRoom.GameObject inst)
    {
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        if (!Selection.Remove(inst)) Selection.Add(inst);
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        if (Selection.Count == 0 && SelectedTile == null && SelectedNativeTile == null &&
            SelectedSprite == null && _tileSelection.Count == 0 && _nativeSelection.Count == 0) return;
        Selection.Clear();
        SelectedTile = null;
        SelectedNativeTile = null;
        ClearAssetSelection();
        _tileSelection.Clear();
        SelectionChanged?.Invoke();
    }

    public void SelectTile(UndertaleRoom.Tile? tile)
    {
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = tile;
        SelectedNativeTile = null;
        ClearAssetSelection();
        SelectionChanged?.Invoke();
    }

    /// <summary>Select a cell of a native GMS2 tile layer (TilesData); clears every other selection.</summary>
    public void SelectNativeTile(NativeTileRef? tile)
    {
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        SelectedNativeTile = tile;
        SelectionChanged?.Invoke();
    }

    /// <summary>Select an asset-layer sprite instance; clears every other selection.</summary>
    public void SelectSprite(UndertaleRoom.Layer layer, UndertaleRoom.SpriteInstance? sprite)
    {
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        SelectedSprite = sprite;
        SelectedSpriteLayer = sprite == null ? null : layer;
        SelectionChanged?.Invoke();
    }

    private void ClearAssetSelection()
    {
        _nativeSelection.Clear();
        SelectedNativeTile = null;
        SelectedSprite = null;
        SelectedSpriteLayer = null;
    }

    public void InvertSelection()
    {
        if (Room == null) return;
        var next = new List<UndertaleRoom.GameObject>();
        foreach (var (_, inst) in RoomEdit.AllInstances(Room))
            if (!Selection.Contains(inst)) next.Add(inst);
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        Selection.AddRange(next);
        SelectionChanged?.Invoke();
    }

    // -------------------------------------------------------- tile selection
    // Tile selection and instance selection are mutually exclusive (entering tile selection clears instance selection, and vice versa). The tile clipboard is independent of
    // the instance clipboard: it stores "clones detached from the room + offsets relative to the minimal corner", so deleting the original tiles after copying does not
    // empty the clipboard, and pasting can land on any tile layer.

    private readonly List<UndertaleRoom.Tile> _tileSelection = new();
    private readonly List<UndertaleRoom.Tile> _tileClipboard = new();

    // Native tile selection mirrors the legacy one, but stores (layer, cell) refs. The clipboard
    // stores raw uint cell values relative to the selection's min corner, so it survives deletion
    // of the source cells and can be pasted onto any native layer (its layer's tileset applies).
    private readonly List<NativeTileRef> _nativeSelection = new();
    private readonly List<(int Dx, int Dy, uint Value)> _nativeClipboard = new();
    private SizeF _nativeClipboardCell = new(16f, 16f);

    public IReadOnlyList<UndertaleRoom.Tile> TileSelection => _tileSelection;
    public int TileSelectionCount => _tileSelection.Count;
    public int TileClipboardCount => _tileClipboard.Count;

    public SizeF TileClipboardCellSize => _tileClipboard.Count > 0 ? RoomEdit.TileWorldSize(_tileClipboard[0]) : new SizeF(8f, 8f);

    public bool IsTileSelected(UndertaleRoom.Tile tile) => _tileSelection.Contains(tile);

    public void SetTileSelection(IEnumerable<UndertaleRoom.Tile> tiles, bool additive = false)
    {
        if (!additive) _tileSelection.Clear();
        foreach (var t in tiles)
            if (!_tileSelection.Contains(t)) _tileSelection.Add(t);
        Selection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        SelectionChanged?.Invoke();
    }

    public void ClearTileSelection()
    {
        if (_tileSelection.Count == 0) return;
        _tileSelection.Clear();
        SelectionChanged?.Invoke();
    }

    public void ToggleTileSelection(UndertaleRoom.Tile tile)
    {
        if (_tileSelection.Remove(tile)) { SelectionChanged?.Invoke(); return; }
        _tileSelection.Add(tile);
        Selection.Clear();
        SelectedTile = null;
        ClearAssetSelection();
        SelectionChanged?.Invoke();
    }

    public int SelectAllTiles(UndertaleRoom.Layer layer)
    {
        var all = RoomEdit.AllTilesInLayer(layer);
        SetTileSelection(all, false);
        return _tileSelection.Count;
    }

    /// <summary>Copies the selected tiles (offsets relative to the minimal corner), returns the copy count.</summary>
    public int CopyTileSelection()
    {
        _tileClipboard.Clear();
        _nativeClipboard.Clear();
        if (_tileSelection.Count == 0) return 0;
        int minX = _tileSelection.Min(t => t.X);
        int minY = _tileSelection.Min(t => t.Y);
        foreach (var t in _tileSelection)
        {
            var c = RoomEdit.CloneTile(t);
            c.X = t.X - minX;
            c.Y = t.Y - minY;
            _tileClipboard.Add(c);
        }
        return _tileClipboard.Count;
    }

    /// <summary>Deletes the selected tiles, returns the deleted count.</summary>
    public int DeleteTileSelection()
    {
        var room = Room;
        if (room == null || _tileSelection.Count == 0) return 0;
        PushUndo($"Delete {_tileSelection.Count} tiles");
        int n = 0;
        foreach (var t in _tileSelection.ToList())
            if (RoomEdit.RemoveTile(room, t)) n++;
        _tileSelection.Clear();
        if (n == 0)
        {
            // Task 28 (D6): the selection held only stale references, so nothing was removed. Dropping the entry keeps
            // the undo stack free of "restore an unchanged room" steps (and keeps the dirty flag truthful).
            DiscardLastUndo();
            SelectionChanged?.Invoke();
            return 0;
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
        return n;
    }

    /// <summary>Clear the selected native tile cell (id=0) with undo. Returns 1 when something was removed.</summary>
    public int DeleteSelectedNativeTile()
    {
        var tile = SelectedNativeTile;
        if (tile == null || Room == null || tile.Value == 0) return 0;
        PushUndo("Delete 1 native tile");
        // Task 28 (D6): Set reports out-of-range cells (the cell can go stale when the layer's tileset size changed);
        // the old code counted that as a deletion and left an empty undo entry behind.
        if (!NativeTiles.Set(tile.Layer, tile.X, tile.Y, 0)) { DiscardLastUndo(); return 0; }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectedNativeTile = null;
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
        return 1;
    }

    /// <summary>Remove the selected asset sprite instance (Sprites or NineSlices) with undo.</summary>
    public bool DeleteSelectedSprite()
    {
        var sprite = SelectedSprite;
        var layer = SelectedSpriteLayer;
        if (sprite == null || layer?.AssetsData == null || Room == null) return false;
        PushUndo("Delete sprite instance");
        bool removed = layer.AssetsData.Sprites?.Remove(sprite) == true;
        if (!removed) removed = layer.AssetsData.NineSlices?.Remove(sprite) == true;
        if (!removed) { DiscardLastUndo(); return false; }
        SelectedSprite = null;
        SelectedSpriteLayer = null;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Edit properties of the selected asset sprite as one undoable operation.</summary>
    public void UpdateSelectedSprite(Action<UndertaleRoom.SpriteInstance> mutate)
    {
        var sprite = SelectedSprite;
        if (sprite == null || Room == null) return;
        PushUndo("Edit sprite properties");
        mutate(sprite);
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public int CutTileSelection()
    {
        int n = CopyTileSelection();
        if (n == 0) return 0;
        DeleteTileSelection();
        return n;
    }

    /// <summary>Pastes the tile clipboard at anchorX/anchorY (pixel coordinates of the clipboard's minimal corner), returns the new tiles (already selected).</summary>
    public List<UndertaleRoom.Tile> PasteTiles(UndertaleRoom.Layer layer, int anchorX, int anchorY)
    {
        var created = new List<UndertaleRoom.Tile>();
        var room = Room;
        if (room == null || layer.AssetsData?.LegacyTiles == null || _tileClipboard.Count == 0) return created;
        PushUndo($"Paste {_tileClipboard.Count} tiles");
        uint nextId = RoomEdit.NextTileId(Game.Data);
        foreach (var src in _tileClipboard)
        {
            var t = RoomEdit.CloneTile(src);
            t.X = anchorX + src.X;
            t.Y = anchorY + src.Y;
            t.TileDepth = layer.LayerDepth;
            t.InstanceID = nextId++;
            layer.AssetsData.LegacyTiles.Add(t);
            created.Add(t);
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SetTileSelection(created, false);
        StateChanged?.Invoke();
        return created;
    }

    // ------------------------------------------------- native tile selection
    // Native GMS2 tiles have no standalone object; a selection is just a list of (layer, cell); the clipboard stores uint values + relative offsets.

    public IReadOnlyList<NativeTileRef> NativeSelection => _nativeSelection;
    public int NativeSelectionCount => _nativeSelection.Count;
    public int NativeClipboardCount => _nativeClipboard.Count;
    public SizeF NativeClipboardCellSize => _nativeClipboardCell;
    public bool IsNativeSelected(NativeTileRef tile) => _nativeSelection.Contains(tile);

    public void SetNativeSelection(IEnumerable<NativeTileRef> tiles, bool additive = false)
    {
        if (!additive) _nativeSelection.Clear();
        foreach (var t in tiles)
            if (!_nativeSelection.Contains(t)) _nativeSelection.Add(t);
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = null;
        SelectedSprite = null;
        SelectedSpriteLayer = null;
        SelectedNativeTile = _nativeSelection.Count > 0 ? _nativeSelection[^1] : null;
        SelectionChanged?.Invoke();
    }

    public int SelectAllNativeTiles(UndertaleRoom.Layer layer)
    {
        var refs = NativeTiles.Cells(layer).Select(c => new NativeTileRef(layer, c.X, c.Y)).ToList();
        SetNativeSelection(refs, false);
        return refs.Count;
    }

    public void ToggleNativeSelection(NativeTileRef tile)
    {
        if (_nativeSelection.Remove(tile))
        {
            SelectedNativeTile = _nativeSelection.Count > 0 ? _nativeSelection[^1] : null;
            SelectionChanged?.Invoke();
            return;
        }
        _nativeSelection.Add(tile);
        Selection.Clear();
        _tileSelection.Clear();
        SelectedTile = null;
        SelectedSprite = null;
        SelectedSpriteLayer = null;
        SelectedNativeTile = tile;
        SelectionChanged?.Invoke();
    }

    public void ClearNativeSelection()
    {
        if (_nativeSelection.Count == 0 && SelectedNativeTile == null) return;
        _nativeSelection.Clear();
        SelectedNativeTile = null;
        SelectionChanged?.Invoke();
    }

    /// <summary>Copies the native selection (offsets relative to the minimal cell + raw uint values), returns the copy count.</summary>
    public int CopyNativeSelection()
    {
        _nativeClipboard.Clear();
        _tileClipboard.Clear();
        if (_nativeSelection.Count == 0) return 0;
        int minX = _nativeSelection.Min(t => t.X);
        int minY = _nativeSelection.Min(t => t.Y);
        _nativeClipboardCell = NativeTileEdit.CellSize(_nativeSelection[0].Layer);
        foreach (var t in _nativeSelection)
            _nativeClipboard.Add((t.X - minX, t.Y - minY, t.Value));
        return _nativeClipboard.Count;
    }

    /// <summary>Deletes the entire native selection (one TileDataUpdated per layer), returns the number of cleared non-empty cells.</summary>
    public int DeleteNativeTileSelection()
    {
        if (Room == null || _nativeSelection.Count == 0) return 0;
        PushUndo($"Delete {_nativeSelection.Count} native tiles");
        int changed = 0;
        foreach (var group in _nativeSelection.GroupBy(t => t.Layer))
            changed += NativeTileEdit.EraseCells(group.Key, group.Select(t => new Point(t.X, t.Y)));
        if (changed == 0) { DiscardLastUndo(); return 0; }
        _nativeSelection.Clear();
        SelectedNativeTile = null;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
        return changed;
    }

    public int CutNativeSelection()
    {
        int n = CopyNativeSelection();
        if (n == 0) return 0;
        DeleteNativeTileSelection();
        return n;
    }

    /// <summary>Pastes the native tile clipboard at (cellX, cellY) (cell coordinates of the clipboard's minimal cell), returns the number of non-empty cells written.</summary>
    public int PasteNativeTiles(UndertaleRoom.Layer layer, int cellX, int cellY)
    {
        if (Room == null || !NativeTiles.IsNative(layer) || _nativeClipboard.Count == 0) return 0;
        PushUndo($"Paste {_nativeClipboard.Count} native tiles");
        var pasted = new List<NativeTileRef>();
        int changed = 0;
        foreach (var (dx, dy, value) in _nativeClipboard)
        {
            if (value == 0) continue;
            int x = cellX + dx, y = cellY + dy;
            // Task 28 (D6): Set returns true for any in-range write, even when the cell already holds that value, so
            // pasting over identical cells used to count as a change and push an undo entry that restores nothing.
            if (NativeTiles.Get(layer, x, y) == value) continue;
            if (!NativeTiles.Set(layer, x, y, value)) continue;
            changed++;
            pasted.Add(new NativeTileRef(layer, x, y));
        }
        if (changed == 0) { DiscardLastUndo(); return 0; }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SetNativeSelection(pasted, false);
        StateChanged?.Invoke();
        return changed;
    }

    // ------------------------------------------------------ instance align
    // Loenn's selection tool has align/distribute. DR instances have no standalone "width/height" field;
    // visual size = the instance's current image frame size × scale; with rotation it is estimated as "the bounding box after rotating around the center"
    // (vanilla rotation is around the sprite origin, which is not necessarily the center, so this is an approximation — good enough for rough alignment).
    // The bounding box is computed on the editor side uniformly; align/distribute only change X/Y and go through one undo snapshot.

    public enum AlignMode { Left, CenterX, Right, Top, CenterY, Bottom, DistributeX, DistributeY }

    /// <summary>Estimated bounding box of an instance in the room (position + image frame size×scale; rotation uses the bounding box; 16×16 when no frame is available).</summary>
    public RectangleF InstanceBounds(UndertaleRoom.GameObject inst)
    {
        var bmp = Game.Frame(inst.ObjectDefinition?.Sprite, inst.ImageIndex);
        float w = (bmp?.Width ?? 16) * Math.Abs(inst.ScaleX);
        float h = (bmp?.Height ?? 16) * Math.Abs(inst.ScaleY);
        if (w <= 0.01f) w = 16;
        if (h <= 0.01f) h = 16;
        if (Math.Abs(inst.Rotation % 360f) > 0.01f)
        {
            double rad = inst.Rotation * Math.PI / 180.0;
            double c = Math.Abs(Math.Cos(rad));
            double s = Math.Abs(Math.Sin(rad));
            float rw = (float)(w * c + h * s);
            float rh = (float)(w * s + h * c);
            float cx = inst.X + w / 2f;
            float cy = inst.Y + h / 2f;
            return new RectangleF(cx - rw / 2f, cy - rh / 2f, rw, rh);
        }
        return new RectangleF(inst.X, inst.Y, w, h);
    }

    /// <summary>
    /// Aligns/distributes the selected instances (at least 2). Returns the number of instances actually moved; if nothing moved, the empty undo snapshot is dropped.
    /// DistributeX/DistributeY keep both ends fixed and space out the "centers" of the middle instances evenly (consistent with Loenn).
    /// </summary>
    public int AlignSelection(AlignMode mode)
    {
        var room = Room;
        if (room == null || Selection.Count < 2) return 0;
        var items = Selection.Select(inst => (Inst: inst, Box: InstanceBounds(inst))).ToList();
        float left = items.Min(t => t.Box.Left);
        float right = items.Max(t => t.Box.Right);
        float top = items.Min(t => t.Box.Top);
        float bottom = items.Max(t => t.Box.Bottom);
        float cx = (left + right) / 2f;
        float cy = (top + bottom) / 2f;
        PushUndo("Align selected instances");
        int moved = 0;

        void MoveX(UndertaleRoom.GameObject inst, float x)
        {
            int nx = (int)Math.Round(x);
            if (inst.X == nx) return;
            inst.X = nx;
            moved++;
        }
        void MoveY(UndertaleRoom.GameObject inst, float y)
        {
            int ny = (int)Math.Round(y);
            if (inst.Y == ny) return;
            inst.Y = ny;
            moved++;
        }

        switch (mode)
        {
            case AlignMode.Left:
                foreach (var t in items) MoveX(t.Inst, left);
                break;
            case AlignMode.CenterX:
                foreach (var t in items) MoveX(t.Inst, cx - t.Box.Width / 2f);
                break;
            case AlignMode.Right:
                foreach (var t in items) MoveX(t.Inst, right - t.Box.Width);
                break;
            case AlignMode.Top:
                foreach (var t in items) MoveY(t.Inst, top);
                break;
            case AlignMode.CenterY:
                foreach (var t in items) MoveY(t.Inst, cy - t.Box.Height / 2f);
                break;
            case AlignMode.Bottom:
                foreach (var t in items) MoveY(t.Inst, bottom - t.Box.Height);
                break;
            case AlignMode.DistributeX:
            {
                var order = items.OrderBy(t => t.Box.Left + t.Box.Width / 2f).ToList();
                if (order.Count < 3) break;
                float first = order[0].Box.Left + order[0].Box.Width / 2f;
                float last = order[^1].Box.Left + order[^1].Box.Width / 2f;
                float step = (last - first) / (order.Count - 1);
                for (int i = 1; i < order.Count - 1; i++)
                    MoveX(order[i].Inst, first + step * i - order[i].Box.Width / 2f);
                break;
            }
            case AlignMode.DistributeY:
            {
                var order = items.OrderBy(t => t.Box.Top + t.Box.Height / 2f).ToList();
                if (order.Count < 3) break;
                float first = order[0].Box.Top + order[0].Box.Height / 2f;
                float last = order[^1].Box.Top + order[^1].Box.Height / 2f;
                float step = (last - first) / (order.Count - 1);
                for (int i = 1; i < order.Count - 1; i++)
                    MoveY(order[i].Inst, first + step * i - order[i].Box.Height / 2f);
                break;
            }
        }

        if (moved == 0)
        {
            DiscardLastUndo();
            return 0;
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        StateChanged?.Invoke();
        return moved;
    }

    // ------------------------------------------------------------- clipboard
    // What is copied is a "clone detached from the room", so deleting the original instance after copying does not empty the clipboard. Each record also stores
    // its source layer's name: pasting looks up the layer by name (falling back to the first instance layer), rather than holding
    // a layer reference — with a reference, renaming the layer after copying would paste into a nonexistent layer.

    private readonly List<(UndertaleRoom.GameObject Instance, string LayerName)> _clipboard = new();
    public int ClipboardCount => _clipboard.Count;

    public int CopySelection()
    {
        if (Room == null) return 0;
        _clipboard.Clear();
        foreach (var inst in Selection)
        {
            var layer = RoomEdit.LayerOf(Room, inst);
            _clipboard.Add((RoomEdit.Clone(inst), layer != null ? GameData.Name(layer.LayerName) : string.Empty));
        }
        return _clipboard.Count;
    }

    public int CutSelection()
    {
        int n = CopySelection();
        if (n == 0) return 0;
        DeleteSelectedInstances();
        return n;
    }

    /// <summary>Paste the clipboard with an offset; returns the new instances (already selected).</summary>
    public List<UndertaleRoom.GameObject> PasteClipboard(int dx, int dy)
    {
        var created = new List<UndertaleRoom.GameObject>();
        var room = Room;
        if (room == null || _clipboard.Count == 0) return created;
        PushUndo($"Paste {_clipboard.Count} instances");
        foreach (var (src, layerName) in _clipboard)
        {
            var layer = FindInstanceLayer(layerName) ?? RoomEdit.InstancesLayer(room);
            // Task 22: pasting into a locked layer would hand back instances the canvas cannot pick or delete (the picker
            // and Delete both skip locked layers), so treat a locked target like a missing one.
            if (layer == null || IsLayerLocked(layer)) continue;
            created.Add(RoomEdit.AddInstanceCopy(Game.Data, room, layer, src, dx, dy));
        }
        if (created.Count == 0)
        {
            // Task 22: nothing was pasted, so the entry pushed above goes away - it had already cleared the redo history.
            DiscardLastUndo();
            return created;
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectMany(created, false);
        StateChanged?.Invoke();
        return created;
    }

    /// <summary>Duplicate the selection in place with an offset; returns the copies (already selected).</summary>
    public List<UndertaleRoom.GameObject> DuplicateSelection(int dx, int dy)
    {
        var created = new List<UndertaleRoom.GameObject>();
        var room = Room;
        if (room == null || Selection.Count == 0) return created;
        PushUndo($"Duplicate {Selection.Count} instances");
        foreach (var src in Selection.ToList())
        {
            var layer = RoomEdit.LayerOf(room, src) ?? RoomEdit.InstancesLayer(room);
            if (layer == null || IsLayerLocked(layer)) continue;
            created.Add(RoomEdit.AddInstanceCopy(Game.Data, room, layer, src, dx, dy));
        }
        if (created.Count == 0)
        {
            DiscardLastUndo();
            return created;
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectMany(created, false);
        StateChanged?.Invoke();
        return created;
    }

    /// <summary>
    /// Middle-click clone (P0-10): copies src verbatim into its instance layer (same coordinates, distinguished by a new InstanceID),
    /// selects the clone and returns it; returns null when src is no longer in any instance layer of the current room (the right-click / expired clone target case).
    /// Goes through AddInstanceCopy, the same path as "duplicate/paste", so no reference property is missed by hand-copying fields.
    /// </summary>
    public UndertaleRoom.GameObject? CloneInstance(UndertaleRoom.GameObject src)
    {
        var room = Room;
        if (room == null) return null;
        var layer = RoomEdit.LayerOf(room, src);
        if (layer == null) return null;
        PushUndo("Clone instance");
        var clone = RoomEdit.AddInstanceCopy(Game.Data, room, layer, src, 0, 0);
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectOnly(clone);
        StateChanged?.Invoke();
        return clone;
    }

    // ------------------------------------------------ selection transform (P0-1)

    /// <summary>Keyboard transform actions for the selected entities (Q/E/A/D change width/height, L/R rotate, V/H flip, arrow keys move).</summary>
    public enum SelectionTransform
    {
        WidthDec,
        WidthInc,
        HeightDec,
        HeightInc,
        RotateCCW,
        RotateCW,
        FlipX,
        FlipY,
        MoveLeft,
        MoveRight,
        MoveUp,
        MoveDown,
    }

    /// <summary>Scale step per Q/E/A/D.</summary>
    public const float TransformScaleStep = 0.05f;

    /// <summary>Lower bound of absolute scale: in GameMaker a scale of 0 means invisible, and flipping must not zero it out.</summary>
    public const float TransformMinScaleMagnitude = 0.05f;

    /// <summary>
    /// Applies one keyboard transform to the current selection (P0-1). One key press = one undo (not pushed per frame),
    /// returns the number of instances actually changed; returns 0 with Selection empty and pushes nothing onto the undo stack.
    /// proportional (Shift) "uniform" semantics: scaling one axis scales the other by the same ratio (Lönn's lock-aspect behaviour);
    /// an axis of 0 stays 0 (an axis the user explicitly cleared is not guessed).
    /// </summary>
    public int ApplySelectionTransform(SelectionTransform op, int movePixels = 1, bool proportional = false)
    {
        var room = Room;
        if (room == null || Selection.Count == 0) return 0;
        int count = Selection.Count;
        PushUndo(DescribeTransform(op, count, proportional));
        int changed = 0;
        foreach (var inst in Selection)
        {
            // Task 22: several commands are already at their bound (a scale pressed against 0.05, a 0px move) and write
            // the same values back. Those must not leave an undo entry behind: it eats the 100-step budget and puts a
            // no-op line into the Edit menu.
            var before = (inst.X, inst.Y, inst.ScaleX, inst.ScaleY, inst.Rotation);
            switch (op)
            {
                case SelectionTransform.WidthDec: StepScale(inst, true, -1f, proportional); break;
                case SelectionTransform.WidthInc: StepScale(inst, true, +1f, proportional); break;
                case SelectionTransform.HeightDec: StepScale(inst, false, -1f, proportional); break;
                case SelectionTransform.HeightInc: StepScale(inst, false, +1f, proportional); break;
                case SelectionTransform.RotateCCW: inst.Rotation = NormalizeRotation(inst.Rotation - 90f); break;
                case SelectionTransform.RotateCW: inst.Rotation = NormalizeRotation(inst.Rotation + 90f); break;
                case SelectionTransform.FlipX: inst.ScaleX = -inst.ScaleX; break;
                case SelectionTransform.FlipY: inst.ScaleY = -inst.ScaleY; break;
                case SelectionTransform.MoveLeft: inst.X -= movePixels; break;
                case SelectionTransform.MoveRight: inst.X += movePixels; break;
                case SelectionTransform.MoveUp: inst.Y -= movePixels; break;
                case SelectionTransform.MoveDown: inst.Y += movePixels; break;
            }
            if (before != (inst.X, inst.Y, inst.ScaleX, inst.ScaleY, inst.Rotation)) changed++;
        }
        if (changed == 0)
        {
            DiscardLastUndo();
            return 0;
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return changed;
    }

    /// <summary>Scales along one axis by ±step, preserving the flip sign; when proportional, the other axis follows by the same ratio.</summary>
    private static void StepScale(UndertaleRoom.GameObject inst, bool horizontal, float direction, bool proportional)
    {
        float before = horizontal ? inst.ScaleX : inst.ScaleY;
        // a scale of 0 counts as 1 (otherwise 0 + 0.05 only shows 0.05-sized steps); negated values keep their sign.
        float magnitude = Math.Abs(before) < 0.0001f ? 1f : Math.Abs(before);
        float stepped = Math.Max(TransformMinScaleMagnitude, magnitude + TransformScaleStep * direction);
        float sign = before < 0f ? -1f : 1f;
        float factor = stepped / magnitude;
        if (horizontal)
        {
            inst.ScaleX = sign * stepped;
            if (proportional) inst.ScaleY = ScaleOtherAxis(inst.ScaleY, factor);
        }
        else
        {
            inst.ScaleY = sign * stepped;
            if (proportional) inst.ScaleX = ScaleOtherAxis(inst.ScaleX, factor);
        }
    }

    private static float ScaleOtherAxis(float value, float factor)
    {
        if (Math.Abs(value) < 0.0001f) return value; // a 0 explicitly set by the user is not guessed
        float magnitude = Math.Max(TransformMinScaleMagnitude, Math.Abs(value) * factor);
        return value < 0f ? -magnitude : magnitude;
    }

    /// <summary>Normalizes the angle to [0, 360), so repeat rotations do not leave odd values like -90 / 450 in the property panel.</summary>
    private static float NormalizeRotation(float value)
    {
        float r = value % 360f;
        if (r < 0f) r += 360f;
        return r;
    }

    // ------------------------------------------------ native tile flip/rotate (P0-7)

    /// <summary>
    /// Applies one flip/rotation to the currently selected native tiles (P0-7).
    ///
    /// Target selection: the multi-selection (an area framed with the tile selection tool) takes priority, otherwise the single cell selected in the property panel
    /// (<see cref="SelectedNativeTile"/>). Returns 0 when there is no target / all targets are empty cells, and leaves no empty undo.
    ///
    /// Only changes the low 3 flag bits within the high 4 bits and keeps the low 28-bit tile id — see <see cref="TileFlags"/> for bit semantics;
    /// it must stay consistent with <see cref="GameData.FlagsToRotateFlip"/>, otherwise the editor preview and in-game rendering diverge.
    /// </summary>
    public int ApplyTileFlags(TileFlags.Op op)
    {
        var room = Room;
        if (room == null) return 0;
        List<NativeTileRef>? targets = _nativeSelection.Count > 0
            ? _nativeSelection.ToList()
            : SelectedNativeTile is { } single ? new List<NativeTileRef> { single } : null;
        if (targets == null || targets.Count == 0) return 0;
        PushUndo(DescribeTileFlagOp(op, targets.Count));
        int changed = 0;
        foreach (var tile in targets)
        {
            uint value = NativeTiles.Get(tile.Layer, tile.X, tile.Y);
            int id = NativeTiles.TileId(value);
            if (id == 0) continue;                     // an empty cell has nothing to flip
            int flags = NativeTiles.Flags(value);
            int next = TileFlags.Toggle(flags, op);
            if (next == flags) continue;               // out-of-range cells (layer was reset) are not pretended to be changed
            if (NativeTiles.Set(tile.Layer, tile.X, tile.Y, NativeTiles.Value(id, next))) changed++;
        }
        if (changed == 0)
        {
            DiscardLastUndo();
            return 0;
        }
        // NativeTileRef's Value/Flags read the grid live, so no cached object needs refreshing.
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return changed;
    }

    // ------------------------------------------------ multi-selection batch edit (P0-5)

    /// <summary>
    /// Multi-selection batch edit: takes the common value of a field across the selection.
    /// Returns true when all are equal (value = that value); returns false when any differ (value = default);
    /// the property panel uses this to leave the field blank and show a "(multiple values)" placeholder instead of presenting the first instance's value as everyone's.
    /// Returns false for an empty set.
    /// </summary>
    public static bool TryGetUniform<T>(IEnumerable<UndertaleRoom.GameObject> selection,
        Func<UndertaleRoom.GameObject, T> getter, out T value)
    {
        value = default!;
        bool any = false;
        var comparer = EqualityComparer<T>.Default;
        foreach (var inst in selection)
        {
            T v = getter(inst);
            if (!any)
            {
                value = v;
                any = true;
                continue;
            }
            if (!comparer.Equals(value, v)) return false;
        }
        return any;
    }

    /// <summary>
    /// Multi-selection batch edit: writes one field value to everyone in the selection; one call = one undo.
    /// Returns the number of instances written (0 for an empty set).
    ///
    /// Only writes fields the caller explicitly passes: each input box in the Inspector calls it separately,
    /// so fields the user never touched never reach here, and "only rotation was changed" does not overwrite others' coordinates/color.
    /// </summary>
    public int SetAll<T>(IEnumerable<UndertaleRoom.GameObject> selection,
        Action<UndertaleRoom.GameObject, T> setter, T value, string? description = null)
    {
        var room = Room;
        if (room == null) return 0;
        var targets = selection.ToList();
        if (targets.Count == 0) return 0;
        PushUndo(description ?? $"Batch edit {targets.Count} instances");
        foreach (var inst in targets) setter(inst, value);
        AfterBatchEdit();
        return targets.Count;
    }

    /// <summary>
    /// Equality-checked batch write: writes nothing, pushes no undo and returns 0 when everyone already has the value (avoids an undo for "nothing changed").
    /// The Inspector uses this overload (passing the same getter as the displayed value).
    /// </summary>
    public int SetAll<T>(IEnumerable<UndertaleRoom.GameObject> selection,
        Func<UndertaleRoom.GameObject, T> getter, Action<UndertaleRoom.GameObject, T> setter, T value,
        string? description = null)
    {
        var room = Room;
        if (room == null) return 0;
        var comparer = EqualityComparer<T>.Default;
        var changed = selection.Where(inst => !comparer.Equals(getter(inst), value)).ToList();
        if (changed.Count == 0) return 0;
        PushUndo(description ?? $"Batch modify {changed.Count} instances");
        foreach (var inst in changed) setter(inst, value);
        AfterBatchEdit();
        return changed.Count;
    }

    /// <summary>
    /// Multi-selection batch edit: moves the selected instances as a whole to another instance layer (the "layer" field of P0-5).
    ///
    /// Moves references directly instead of AddInstanceCopy: InstanceID / CreationCode / coordinates must be preserved as is,
    /// since a new ID would break room creation order and every battle/dialogue binding established by ID.
    /// Returns 0 (no undo pushed) when the target is not an instance layer, the target layer is locked, or everyone is already there.
    /// </summary>
    public int MoveSelectionToLayer(UndertaleRoom.Layer? target)
    {
        var room = Room;
        if (room == null || target?.InstancesData?.Instances == null || Selection.Count == 0) return 0;
        if (IsLayerLocked(target)) return 0;   // P1-1: locked layers do not accept moved-in instances (otherwise locking could be bypassed by the batch panel)
        var moving = Selection.Where(inst => !ReferenceEquals(RoomEdit.LayerOf(room, inst), target)).ToList();
        if (moving.Count == 0) return 0;
        PushUndo($"Move {moving.Count} instances to layer {GameData.Name(target.LayerName)}");
        foreach (var inst in moving)
        {
            RoomEdit.LayerOf(room, inst)?.InstancesData?.Instances?.Remove(inst);
            target.InstancesData.Instances.Add(inst);
        }
        AfterBatchEdit();
        return moving.Count;
    }

    /// <summary>
    /// Tile autotile (P0-6a): after a stroke, fixes the painted cell and the **empty** cells in its 8-neighbourhood, returns the number of fixed cells.
    ///
    /// Returns 0 and makes no change when the rule table is empty, the layer is not a native tile layer, or there are no gaps to fill.
    /// This method **does not push an undo**: the caller (CanvasPanel's tile stroke) already pushed one undo for the whole stroke,
    /// and the autotiled cells must roll back together with the stroke, so they share it.
    /// </summary>
    public int FixAutoTileNeighbors(UndertaleRoom.Layer? layer, IEnumerable<Point>? paintedCells, AutoTileRuleSet? rules)
    {
        var room = Room;
        if (room == null || layer == null || paintedCells == null || rules == null) return 0;
        int changed = AutoTile.FixNeighbors(room, layer, paintedCells, rules);
        if (changed <= 0) return 0;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return changed;
    }

    /// <summary>
    /// Batch replace (P2-7): replace the same tile id / same object with the target in the current room and return the number of changes.
    /// One undo (description carries the hit count); cross-room batch replacement has no single-room undo, see
    /// <see cref="MarkAllRoomsDirty"/> — that path relies on the caller writing a "death backup" first.
    /// </summary>
    public int ReplaceInRoom(BulkReplaceRequest? request)
    {
        var room = Room;
        if (room == null || request == null || !request.IsValid) return 0;
        int hits = BulkReplace.Count(room, request);
        if (hits <= 0) return 0;
        PushUndo($"Batch replace {hits} occurrences ({request.Describe()})");
        int changed = BulkReplace.Apply(room, request);
        if (changed <= 0) { DiscardLastUndo(); return 0; }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        SelectionChanged?.Invoke();      // the instance's ObjectDefinition changed, so the property panel needs repainting
        StateChanged?.Invoke();
        return changed;
    }

    /// <summary>
    /// Wrap-up after a whole-chapter batch replace: mark these rooms as edited and drop their render caches, returns the number marked.
    /// Cross-room replacement has no single-room undo — on save the difference in <see cref="EditedRooms"/> writes these rooms back to data.win.
    /// </summary>
    public int MarkAllRoomsDirty(IEnumerable<UndertaleRoom>? rooms = null)
    {
        var list = rooms == null ? Game.Rooms.ToList() : RoomOrder.DistinctRooms(rooms);
        int n = 0;
        foreach (var room in list)
        {
            if (room == null) continue;
            string name = RoomName(room);
            InvalidateRender(name);
            EditedRooms.Add(name);
            n++;
        }
        if (n > 0)
        {
            Dirty = true;
            StateChanged?.Invoke();
        }
        return n;
    }

    /// <summary>Unified wrap-up after batch editing: mark dirty, re-render, notify the UI. All batch methods go through here, so the semantics live in one place.</summary>
    private void AfterBatchEdit()
    {
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public int DeleteSelectedInstances()
    {
        var room = Room;
        if (room == null || Selection.Count == 0) return 0;
        // P1-1: entities in locked layers cannot be deleted. The selection is normally pruned by PruneSelectionInLayer,
        // but entries such as the object list / navigator can still inject locked-layer instances, so this adds another layer of protection.
        var targets = Selection.Where(inst => !IsLayerLocked(RoomEdit.LayerOf(room, inst))).ToList();
        if (targets.Count == 0) return 0;
        PushUndo($"Delete {targets.Count} instances");
        int n = targets.Count;
        foreach (var inst in targets)
        {
            RoomEdit.RemoveInstance(room, inst);
            Selection.Remove(inst);
        }
        SelectedTile = null;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectionChanged?.Invoke();
        StateChanged?.Invoke();
        return n;
    }

    private UndertaleRoom.Layer? FindInstanceLayer(string name)
    {
        if (Room?.Layers == null || string.IsNullOrEmpty(name)) return null;
        foreach (var l in Room.Layers)
            if (l.InstancesData?.Instances != null &&
                string.Equals(GameData.Name(l.LayerName), name, StringComparison.OrdinalIgnoreCase))
                return l;
        return null;
    }

    // ----------------------------------------------------------------- undo

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Description of the undo command at the stack top ("moved 3 instances"); empty string = no description written.</summary>
    public string UndoLabel => _undo.Count > 0 ? _undo[^1].Description : string.Empty;
    public string RedoLabel => _redo.Count > 0 ? _redo[^1].Description : string.Empty;

    /// <summary>P1-8 undo stack limit (default 100; values below 1 are treated as 100). Over the limit, the oldest entry is dropped.</summary>
    public const int DefaultUndoLimit = 100;
    public int UndoLimit
    {
        get => _undoLimit;
        set
        {
            _undoLimit = value < 1 ? DefaultUndoLimit : value;
            TrimUndo();
        }
    }

    private void TrimUndo()
    {
        int limit = _undoLimit < 1 ? DefaultUndoLimit : _undoLimit;
        while (_undo.Count > limit) _undo.RemoveAt(0);
    }

    /// <summary>Snapshot the current room. Call right before mutating anything.</summary>
    public void PushUndo(string? description = null)
    {
        if (Room == null) return;
        _redo.Clear();
        _undo.Add(new UndoEntry(Snapshot(Room), description ?? string.Empty, Dirty));
        TrimUndo();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Rewrites the description of the command at the stack top. Stroke-like operations (dragging tiles, autotile) do not know the final count when pushing,
    /// so the real count refreshes them at the end of the stroke, e.g. "placed 12 tiles (autotile filled 7 cells)".
    /// </summary>
    public bool UpdateLastUndoDescription(string? description)
    {
        if (_undo.Count == 0 || string.IsNullOrWhiteSpace(description)) return false;
        if (string.Equals(_undo[^1].Description, description, StringComparison.Ordinal)) return false;
        _undo[^1].Description = description;
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Discards the most recent PushUndo: drawing/rectangle/paint bucket call it when "this stroke actually changed nothing",
    /// so the undo stack does not hold an empty snapshot where Ctrl+Z does nothing.
    /// </summary>
    public void DiscardLastUndo()
    {
        if (_undo.Count == 0) return;
        _undo.RemoveAt(_undo.Count - 1);
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Drops the newest snapshot and puts the room back to it: the escape hatch for a drag that is cancelled halfway
    /// (Esc, or a mouse button released outside the canvas). Unlike <see cref="Undo"/> it pushes nothing onto the redo
    /// stack - a cancelled operation is not a redoable one - and it restores the dirty flag the document had when the
    /// snapshot was taken, so a cancelled drag does not leave "* unsaved" behind.
    /// </summary>
    public bool RollbackLastUndo()
    {
        if (Room == null || _undo.Count == 0) return false;
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (!Restore(entry.Snapshot))
        {
            _undo.Add(entry);   // the room is gone: nothing was rolled back, so the stack stays as it was
            return false;
        }
        // Restore always marks the document dirty (a plain undo is an edit); a cancelled drag is not, so put it back.
        Dirty = entry.DirtyBefore;
        StateChanged?.Invoke();
        return true;
    }

    public bool Undo()
    {
        if (Room == null || _undo.Count == 0) return false;
        var entry = _undo[^1];
        // Snapshot before Restore (that snapshot is what redo returns to), and only move the entry once Restore worked:
        // a room that was deleted or renamed since the entry was pushed must not make "Undone" a lie.
        var redoEntry = new UndoEntry(Snapshot(Room), entry.Description, Dirty);
        _undo.RemoveAt(_undo.Count - 1);
        if (!Restore(entry.Snapshot))
        {
            _undo.Add(entry);
            return false;
        }
        _redo.Add(redoEntry);
        if (_redo.Count > (_undoLimit < 1 ? DefaultUndoLimit : _undoLimit))
            _redo.RemoveAt(0);
        // Task 22: undo back to the saved state clears the dirty flag again (every entry records the flag it was pushed at).
        Dirty = entry.DirtyBefore;
        StateChanged?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (Room == null || _redo.Count == 0) return false;
        var entry = _redo[^1];
        var undoEntry = new UndoEntry(Snapshot(Room), entry.Description, Dirty);
        _redo.RemoveAt(_redo.Count - 1);
        if (!Restore(entry.Snapshot))
        {
            _redo.Add(entry);
            return false;
        }
        _undo.Add(undoEntry);
        TrimUndo();
        Dirty = entry.DirtyBefore;
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>One step in the undo stack: room snapshot + user-readable command description (shown in "Edit → Undo …").</summary>
    private sealed class UndoEntry
    {
        public UndoEntry(RoomSnapshot snapshot, string description, bool dirtyBefore = false)
        {
            Snapshot = snapshot;
            Description = description;
            DirtyBefore = dirtyBefore;
        }

        public RoomSnapshot Snapshot { get; }
        public string Description { get; set; }

        /// <summary>
        /// Whether the document was already marked dirty when this snapshot was taken. Only <see cref="RollbackLastUndo"/> uses it:
        /// a cancelled drag must put the title bar back the way it was, while a plain undo keeps the document dirty.
        /// </summary>
        public bool DirtyBefore { get; }
    }

    /// <summary>Turns a selection transform into one readable line (shown in "Edit → Undo …").</summary>
    private static string DescribeTransform(SelectionTransform op, int count, bool proportional)
    {
        string suffix = proportional ? " (proportional)" : string.Empty;
        return op switch
        {
            SelectionTransform.FlipX => $"Flip the X axis of {count} instances",
            SelectionTransform.FlipY => $"Flip the Y axis of {count} instances",
            SelectionTransform.RotateCW => $"Rotate {count} instances 90° (clockwise)",
            SelectionTransform.RotateCCW => $"Rotate {count} instances 90° (counter-clockwise)",
            SelectionTransform.WidthDec => $"Narrow the width of {count} instances{suffix}",
            SelectionTransform.WidthInc => $"Widen the width of {count} instances{suffix}",
            SelectionTransform.HeightDec => $"Narrow the height of {count} instances{suffix}",
            SelectionTransform.HeightInc => $"Widen the height of {count} instances{suffix}",
            SelectionTransform.MoveLeft => $"Move {count} instances (left)",
            SelectionTransform.MoveRight => $"Move {count} instances (right)",
            SelectionTransform.MoveUp => $"Move {count} instances (up)",
            SelectionTransform.MoveDown => $"Move {count} instances (down)",
            _ => $"Transform {count} instances",
        };
    }

    /// <summary>Turns one native tile flip/rotation into one readable line.</summary>
    private static string DescribeTileFlagOp(TileFlags.Op op, int count) => op switch
    {
        TileFlags.Op.FlipHorizontal => $"Flip {count} native tiles horizontally",
        TileFlags.Op.FlipVertical => $"Flip {count} native tiles vertically",
        TileFlags.Op.Rotate90 => $"Rotate {count} native tiles 90°",
        _ => $"Modify {count} native tiles",
    };

    private RoomSnapshot Snapshot(UndertaleRoom room)
    {
        var snap = new RoomSnapshot
        {
            RoomName = GameData.Name(room.Name),
            Width = room.Width,
            Height = room.Height,
            Speed = room.Speed,
            Persistent = room.Persistent,
            BackgroundColor = room.BackgroundColor,
            DrawBackgroundColor = room.DrawBackgroundColor,
        };
        if (room.InstanceCreationOrderIDs?.InstanceIDs != null)
            snap.CreationOrder.AddRange(room.InstanceCreationOrderIDs.InstanceIDs);
        if (room.Layers != null)
        {
            foreach (var layer in room.Layers)
            {
                var ls = new LayerSnapshot
                {
                    Layer = layer,
                    Visible = layer.IsVisible,
                    Depth = layer.LayerDepth,
                    XOffset = layer.XOffset,
                    YOffset = layer.YOffset,
                };
                var list = layer.InstancesData?.Instances;
                if (list != null) ls.Instances = list.Select(RoomEdit.Clone).ToList();
                var tiles = layer.AssetsData?.LegacyTiles;
                if (tiles != null) ls.Tiles = tiles.Select(RoomEdit.CloneTile).ToList();
                var ad = layer.AssetsData;
                if (ad?.Sprites != null) ls.Sprites = ad.Sprites.Select(RoomEdit.CloneSpriteInstance).ToList();
                if (ad?.NineSlices != null) ls.NineSlices = ad.NineSlices.Select(RoomEdit.CloneSpriteInstance).ToList();
                var td = layer.TilesData;
                if (td?.TileData != null)
                {
                    ls.NativeTilesX = td.TilesX;
                    ls.NativeTilesY = td.TilesY;
                    ls.NativeTiles = new uint[td.TileData.Length][];
                    for (int y = 0; y < td.TileData.Length; y++)
                        ls.NativeTiles[y] = td.TileData[y] == null ? Array.Empty<uint>() : (uint[])td.TileData[y].Clone();
                }
                var bg = layer.BackgroundData;
                if (bg != null)
                {
                    ls.HasBackground = true;
                    ls.BgVisible = bg.Visible;
                    ls.BgTiledH = bg.TiledHorizontally;
                    ls.BgTiledV = bg.TiledVertically;
                    ls.BgStretch = bg.Stretch;
                    ls.BgColor = bg.Color;
                    ls.BgSprite = bg.Sprite;
                }
                snap.Layers.Add(ls);
            }
        }
        snap.Selection.AddRange(Selection.Select(s => s.InstanceID));
        // Task 28 (D7): the tile selection rides along with the snapshot. It is stored as indices (layer position, index
        // inside that layer's legacy tile list) because LayerSnapshot keeps clones: object references cannot survive a
        // restore. Without this an undo silently emptied the tile selection the user had made before the edit.
        if (room.Layers != null)
            for (int li = 0; li < room.Layers.Count; li++)
            {
                var list = room.Layers[li]?.AssetsData?.LegacyTiles;
                if (list == null || list.Count == 0) continue;
                foreach (var tile in _tileSelection)
                {
                    int ti = list.IndexOf(tile);
                    if (ti >= 0) snap.TileSelection.Add((li, ti));
                }
            }
        // Task 22: instances of an old-format room hang directly off room.GameObjects, not off any layer, so the layer walk
        // above does not see them. Restore rebuilds GameObjects from that walk, which used to drop them for good (and left
        // CreationOrder pointing at ids that no longer exist). Snapshot them separately and put the copies back.
        foreach (var (legacyLayer, inst) in RoomEdit.AllInstancesWithLegacy(room))
            if (legacyLayer == null) snap.LegacyInstances.Add(RoomEdit.Clone(inst));
        snap.DataOrderNames = RoomOrder.SnapshotNames(Game.Data).ToArray();
        return snap;
    }

    /// <summary>Exact room lookup by name. <see cref="GameData.FindRoom"/> falls back to a substring match, which let a
    /// snapshot of room_town be written into room_town_mid after the original room had been renamed or deleted.</summary>
    private UndertaleRoom? FindRoomExact(string name)
    {
        if (string.IsNullOrEmpty(name) || Game.Data?.Rooms == null) return null;
        foreach (var r in Game.Data.Rooms)
            if (r != null && string.Equals(GameData.Name(r.Name), name, StringComparison.Ordinal)) return r;
        return null;
    }

    /// <summary>Puts the room back to the snapshot. Returns false when the room is gone (deleted or renamed while snapshots
    /// naming it are still on the stack), so the caller can put the entry back instead of reporting an undo that did nothing.</summary>
    private bool Restore(RoomSnapshot snap)
    {
        var room = FindRoomExact(snap.RoomName);
        if (room == null) return false;
        if (!ReferenceEquals(room, Room))
        {
            Room = room;
            RoomChanged?.Invoke();
        }
        room.Width = snap.Width;
        room.Height = snap.Height;
        room.Speed = snap.Speed;
        room.Persistent = snap.Persistent;
        room.BackgroundColor = snap.BackgroundColor;
        room.DrawBackgroundColor = snap.DrawBackgroundColor;

        foreach (var ls in snap.Layers)
        {
            var layer = ls.Layer;
            if (layer == null) continue;
            layer.IsVisible = ls.Visible;
            layer.LayerDepth = ls.Depth;
            layer.XOffset = ls.XOffset;
            layer.YOffset = ls.YOffset;
            if (ls.HasBackground && layer.BackgroundData != null)
            {
                var bg = layer.BackgroundData;
                bg.Visible = ls.BgVisible;
                bg.TiledHorizontally = ls.BgTiledH;
                bg.TiledVertically = ls.BgTiledV;
                bg.Stretch = ls.BgStretch;
                bg.Color = ls.BgColor;
                bg.Sprite = ls.BgSprite;
                bg.UpdateScale();
            }
            if (ls.Instances != null && layer.InstancesData != null)
            {
                layer.InstancesData.Instances.Clear();
                foreach (var inst in ls.Instances) layer.InstancesData.Instances.Add(RoomEdit.Clone(inst));
            }
            if (ls.Tiles != null && layer.AssetsData?.LegacyTiles != null)
            {
                var list = layer.AssetsData.LegacyTiles;
                list.Clear();
                foreach (var t in ls.Tiles) list.Add(RoomEdit.CloneTile(t));
            }
            if (layer.AssetsData != null)
            {
                if (ls.Sprites != null)
                {
                    layer.AssetsData.Sprites ??= new UndertaleModLib.UndertalePointerList<UndertaleRoom.SpriteInstance>();
                    layer.AssetsData.Sprites.Clear();
                    foreach (var si in ls.Sprites) layer.AssetsData.Sprites.Add(RoomEdit.CloneSpriteInstance(si));
                }
                if (ls.NineSlices != null)
                {
                    layer.AssetsData.NineSlices ??= new UndertaleModLib.UndertalePointerList<UndertaleRoom.SpriteInstance>();
                    layer.AssetsData.NineSlices.Clear();
                    foreach (var si in ls.NineSlices) layer.AssetsData.NineSlices.Add(RoomEdit.CloneSpriteInstance(si));
                }
            }
            if (ls.NativeTiles != null && layer.TilesData != null)
            {
                var copy = new uint[ls.NativeTiles.Length][];
                for (int y = 0; y < copy.Length; y++) copy[y] = (uint[])ls.NativeTiles[y].Clone();
                layer.TilesData.TileData = copy;
                layer.TilesData.TilesX = ls.NativeTilesX;
                layer.TilesData.TilesY = ls.NativeTilesY;
                layer.TilesData.TileDataUpdated();
            }
        }
        if (room.GameObjects != null)
        {
            room.GameObjects.Clear();
            var seen = new HashSet<uint>();
            foreach (var (_, inst) in RoomEdit.AllInstances(room))
                if (seen.Add(inst.InstanceID)) room.GameObjects.Add(inst);
            // Task 22: instances that only live in GameObjects are not reachable from the layer walk above. They are the
            // snapshot's copies, so an undo brings them back instead of deleting them (and stranding CreationOrder ids).
            foreach (var inst in snap.LegacyInstances)
            {
                var copy = RoomEdit.Clone(inst);
                if (seen.Add(copy.InstanceID)) room.GameObjects.Add(copy);
            }
        }
        if (room.InstanceCreationOrderIDs?.InstanceIDs != null)
        {
            var ids = room.InstanceCreationOrderIDs.InstanceIDs;
            ids.Clear();
            foreach (int id in snap.CreationOrder) ids.Add(id);
        }
        RoomEdit.SortLayers(room);
        // P1-6: the room asset order rolls back too. Ordinary edit snapshots also carry the order; undo does nothing when the order is unchanged,
        // and notifies the room list to rebuild only when it changed (drag-reorder / sort-by-name undo relies on this).
        bool orderChanged = RoomOrder.RestoreNames(Game.Data, snap.DataOrderNames);

        SelectedTile = null;
        ClearAssetSelection();
        Selection.Clear();
        _tileSelection.Clear();
        // Task 28 (D7): put the tile selection back from the snapshot's (layer, tile) indices.
        foreach (var (li, ti) in snap.TileSelection)
        {
            if (li < 0 || li >= snap.Layers.Count) continue;
            var list = snap.Layers[li].Layer?.AssetsData?.LegacyTiles;
            if (list != null && ti >= 0 && ti < list.Count && !_tileSelection.Contains(list[ti]))
                _tileSelection.Add(list[ti]);
        }
        var seenSelection = new HashSet<uint>();
        foreach (var (_, inst) in RoomEdit.AllInstancesWithLegacy(room))
            if (seenSelection.Add(inst.InstanceID) && snap.Selection.Contains(inst.InstanceID)) Selection.Add(inst);
        // P1-1: locked layers do not enter the selection. Undo rebuilds "the selection made before locking" by InstanceID,
        // so it is pruned again here; otherwise "lock → undo" would restore the selection on locked layers and allow further dragging.
        foreach (var lockedLayer in _lockedLayers) PruneSelectionInLayer(lockedLayer);

        InvalidateRender(snap.RoomName);
        EditedRooms.Add(snap.RoomName);
        Dirty = true;
        RoomChanged?.Invoke();
        SelectionChanged?.Invoke();
        if (orderChanged) RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    private sealed class RoomSnapshot
    {
        public string RoomName = "";
        public uint Width, Height, Speed;
        public bool Persistent, DrawBackgroundColor;
        public uint BackgroundColor;
        public readonly List<LayerSnapshot> Layers = new();
        public readonly List<int> CreationOrder = new();
        public readonly List<uint> Selection = new();
        /// <summary>Task 28 (D7): selected legacy tiles as (layer index, index inside that layer's LegacyTiles list).</summary>
        public readonly List<(int Layer, int Tile)> TileSelection = new();
        /// <summary>Task 22: instances that live only in <c>room.GameObjects</c> (old-format flat rooms).</summary>
        public readonly List<UndertaleRoom.GameObject> LegacyInstances = new();
        /// <summary>P1-6: data.Rooms asset order (drag-reorder / sort-by-name must be undoable). null = old snapshot, order not restored.</summary>
        public string[]? DataOrderNames;
    }

    /// <summary>Per-layer undo state. Layer edits (depth reorder, offset, visibility, background
    /// properties) are restored by object reference, so reordering room.Layers cannot make undo
    /// write into the wrong layer.</summary>
    private sealed class LayerSnapshot
    {
        public UndertaleRoom.Layer Layer = null!;
        public bool Visible;
        public int Depth;
        public float XOffset, YOffset;
        public List<UndertaleRoom.GameObject>? Instances;
        public List<UndertaleRoom.Tile>? Tiles;
        public List<UndertaleRoom.SpriteInstance>? Sprites;
        public List<UndertaleRoom.SpriteInstance>? NineSlices;
        public uint[][]? NativeTiles;
        public uint NativeTilesX, NativeTilesY;
        public bool HasBackground;
        public bool BgVisible, BgTiledH, BgTiledV, BgStretch;
        public uint BgColor;
        public UndertaleSprite? BgSprite;
    }

    // ------------------------------------------------------ structural edits
    // Adding/removing rooms or layers clears the undo stack: RoomSnapshot restores layer
    // contents by list index, which is meaningless once the layer list itself changes.

    public UndertaleRoom? NewRoom(string name, bool withContent)
    {
        if (Room == null) return null;
        var room = RoomEdit.CreateRoom(Game.Data, Room, name, withContent);
        AfterRoomsChanged();
        OpenRoom(room);
        return room;
    }

    public UndertaleRoom? DuplicateRoom(string? name)
    {
        if (Room == null) return null;
        var room = RoomEdit.DuplicateRoom(Game.Data, Room, name);
        AfterRoomsChanged();
        OpenRoom(room);
        return room;
    }

    public bool RenameRoom(string newName)
    {
        var room = Room;
        if (room == null || string.IsNullOrWhiteSpace(newName)) return false;
        newName = newName.Trim();
        string old = RoomName(room);
        if (string.Equals(old, newName, StringComparison.Ordinal)) return false;
        // Task 22: snapshots store the room name, so after a rename every entry on the stack names a room that no longer
        // exists (undo would fail, or - with the old substring lookup - land on another room). Renaming is a structural
        // edit like adding/removing a layer, so the history goes the same way.
        _undo.Clear();
        _redo.Clear();
        RoomEdit.RenameRoom(Game.Data, room, newName);
        EditedRooms.Remove(old);
        EditedRooms.Add(newName);
        InvalidateRender(old);
        Dirty = true;
        RoomsChanged?.Invoke();
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Changes the room size. The property panel's width/height go through here (do not set room.Width/Height directly),
    /// so the undo snapshot, dirty marking and render-cache invalidation all take the same path — otherwise the canvas still uses the old size after resizing.
    /// The size is clamped to 16..10000 (matching the property panel's previous clamp range). Returns whether it actually changed.
    /// </summary>
    public bool SetRoomSize(uint width, uint height)
    {
        var room = Room;
        if (room == null) return false;
        width = (uint)Math.Clamp((int)width, 16, 10000);
        height = (uint)Math.Clamp((int)height, 16, 10000);
        if (room.Width == width && room.Height == height) return false;
        PushUndo($"Resize room to {width}×{height}");
        room.Width = width;
        room.Height = height;
        MarkDirty(RoomName(room));
        InvalidateRender(RoomName(room));
        StateChanged?.Invoke();
        return true;
    }

    public bool DeleteRoom()
    {
        var room = Room;
        if (room == null) return false;
        string name = RoomName(room);
        // Task 22: a deleted room cannot be restored by undo (the entry only holds a snapshot of its contents), so the
        // history would silently point at a room that is gone. Deleting is structural: drop it.
        _undo.Clear();
        _redo.Clear();
        if (!RoomEdit.DeleteRoom(Game.Data, room)) return false;
        EditedRooms.Remove(name);
        InvalidateRender(name);
        Dirty = true;
        Room = null;   // force OpenRoom() to fire even if the next room is the same object
        var next = Game.Rooms.FirstOrDefault();
        if (next == null)
        {
            RoomChanged?.Invoke();
            StateChanged?.Invoke();
        }
        else OpenRoom(next);
        RoomsChanged?.Invoke();
        return true;
    }

    /// <summary>P1-6: batch-deletes rooms (a structural edit, consistent with single delete, not pushed to undo).
    /// Switches to the first remaining room when the current room is in the delete set; always keeps at least one room.</summary>
    public int DeleteRooms(IEnumerable<UndertaleRoom>? rooms)
    {
        if (rooms == null) return 0;
        var targets = RoomOrder.DistinctRooms(rooms);
        if (targets.Count == 0) return 0;
        int remaining = Game.Data?.Rooms?.Count ?? 0;
        int deleted = 0;
        foreach (var room in targets)
        {
            if (room == null) continue;
            if (remaining <= 1) break;                    // keep at least one room (same rule as single delete)
            string name = RoomName(room);
            if (!RoomEdit.DeleteRoom(Game.Data!, room)) continue;
            remaining--;
            deleted++;
            EditedRooms.Remove(name);
            InvalidateRender(name);
        }
        if (deleted == 0) return 0;
        // Task 22: same rule as the single delete - undo snapshots cannot bring a room back, so the history is dropped.
        _undo.Clear();
        _redo.Clear();
        Dirty = true;
        bool removedCurrent = Room == null;
        foreach (var room in targets)
            if (ReferenceEquals(room, Room)) removedCurrent = true;
        if (removedCurrent)
        {
            var next = Game.Rooms.FirstOrDefault();
            if (next == null) { Room = null; RoomChanged?.Invoke(); }
            else { Room = null; OpenRoom(next); }        // Room=null: force a reopen even when next is the same reference as the old one
        }
        RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return deleted;
    }

    // ------------------------------------------------------ room order (the reversible expression of "delete room")

    /// <summary>Whether the room has been removed from GeneralInfo.RoomOrder (the player's progression order).
    /// ★ "Deleting a vanilla room" cannot be physical: room numbers are indices into the ROOM asset table, and deleting a middle room shifts all later numbers by -1,
    ///   while room constants in the vanilla (GM 2023.6) bytecode are bare ints that are not rewritten (which would silently jump to the wrong room).
    ///   So in baseline mode "delete room" is expressed only as removal from RoomOrder: the room asset and its number are kept,
    ///   the door chain room_goto_next/previous skips it, and saving writes removeFromOrder into the mod.</summary>
    public bool IsRemovedFromOrder(UndertaleRoom? room)
    {
        if (room == null) return false;
        var order = Game.Data.GeneralInfo?.RoomOrder;
        if (order == null) return false;
        foreach (var e in order)
            if (e != null && ReferenceEquals(e.Resource, room)) return false;
        return true;
    }

    /// <summary>Removes the room from / restores it to the progression order, returns whether it actually changed. Restoring inserts near the original position based on neighbouring rooms in data.Rooms.
    /// Consistent with delete/rename: a structural edit, not pushed to undo.</summary>
    public bool SetRemovedFromOrder(UndertaleRoom room, bool removed)
    {
        var order = Game.Data.GeneralInfo?.RoomOrder;
        if (order == null || room == null) return false;
        int idx = -1;
        for (int i = 0; i < order.Count; i++)
            if (order[i] != null && ReferenceEquals(order[i].Resource, room)) { idx = i; break; }

        if (removed)
        {
            if (idx < 0) return false;                    // it was not in the order anyway
            order.RemoveAt(idx);
        }
        else
        {
            if (idx >= 0) return false;                   // it was already in the order
            var entry = new UndertaleResourceById<UndertaleRoom, UndertaleChunkROOM>();
            entry.Resource = room;
            order.Insert(Math.Clamp(RestoreOrderIndex(room), 0, order.Count), entry);
        }

        Dirty = true;
        RoomsChanged?.Invoke();      // the list must refresh the "removed" mark
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Insertion position when restoring the order: find the first room in data.Rooms that is still in RoomOrder and insert after it;
    /// if none, insert at the front (the original position is not persisted, so stay as close to the original progression as possible).</summary>
    private int RestoreOrderIndex(UndertaleRoom room)
    {
        var rooms = Game.Data.Rooms;
        var order = Game.Data.GeneralInfo!.RoomOrder!;
        int roomIdx = -1;
        for (int i = 0; i < rooms.Count; i++)
            if (ReferenceEquals(rooms[i], room)) { roomIdx = i; break; }
        for (int i = roomIdx - 1; i >= 0; i--)
        {
            var prev = rooms[i];
            if (prev == null) continue;
            for (int j = 0; j < order.Count; j++)
                if (order[j] != null && ReferenceEquals(order[j].Resource, prev)) return j + 1;
        }
        return 0;
    }

    /// <summary>P1-6: moves the room to the given index in data.Rooms (drag reordering). One undo;
    /// undo restores the asset order as well (see <see cref="RoomSnapshot.DataOrderNames"/>).</summary>
    public bool ReorderRoom(UndertaleRoom? room, int insertIndex)
    {
        var data = Game.Data;
        if (room == null || data?.Rooms == null) return false;
        int from = RoomOrder.IndexOf(data, room);
        if (from < 0) return false;
        int to = Math.Clamp(insertIndex, 0, data.Rooms.Count - 1);
        if (to == from) return false;
        string name = RoomName(room);
        PushUndo($"Reorder rooms: {name}");
        if (RoomOrder.MoveTo(data, room, to) < 0) { DiscardLastUndo(); return false; }
        MarkDirty(RoomName());
        RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>P1-6: drags the room before beforeRoom (beforeRoom = null → end). Returns whether it actually moved.
    /// The difference from <see cref="ReorderRoom"/> is semantic: this counts as "insert before a room", avoiding the target index
    /// being treated as the final index when dragging and shifting the list by one row. No empty undo when it does not move.</summary>
    public bool ReorderRoomBefore(UndertaleRoom? room, UndertaleRoom? beforeRoom)
    {
        var data = Game.Data;
        if (room == null || data?.Rooms == null) return false;
        int from = RoomOrder.IndexOf(data, room);
        if (from < 0) return false;
        if (beforeRoom != null && RoomOrder.IndexOf(data, beforeRoom) < 0) return false;
        string name = RoomName(room);
        PushUndo($"Reorder rooms: {name}");
        int moved = RoomOrder.MoveBefore(data, room, beforeRoom);
        if (moved < 0 || moved == from)
        {
            DiscardLastUndo();
            return false;
        }
        MarkDirty(RoomName());
        RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>P1-6: reorders data.Rooms by room asset name (undoable). Returns the number of rooms actually moved.</summary>
    public int SortRoomsByName()
    {
        var data = Game.Data;
        if (data?.Rooms == null) return 0;
        bool pushed = Room != null;
        if (pushed) PushUndo("Sort rooms by name");
        int changed = RoomOrder.SortByName(data);
        if (changed <= 0)
        {
            if (pushed) DiscardLastUndo();
            return 0;
        }
        MarkDirty(RoomName());
        RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return changed;
    }

    // ------------------------------------------------------ structural: layers

    public UndertaleRoom.Layer? AddLayer(bool tiles, int depth)
    {
        var room = Room;
        if (room == null) return null;
        var layer = tiles
            ? RoomEdit.AddTileLayer(Game.Data, room, null, depth)
            : RoomEdit.AddInstanceLayer(Game.Data, room, null, depth);
        AfterLayerChanged();
        return layer;
    }

    public bool RenameLayer(UndertaleRoom.Layer layer, string newName)
    {
        if (Room == null || layer == null || string.IsNullOrWhiteSpace(newName)) return false;
        newName = newName.Trim();
        if (string.Equals(GameData.Name(layer.LayerName), newName, StringComparison.Ordinal)) return false;
        RoomEdit.RenameLayer(Game.Data, layer, newName);
        AfterLayerChanged();
        return true;
    }

    public bool MoveLayer(UndertaleRoom.Layer layer, int delta)
    {
        var room = Room;
        if (room == null || layer == null || !RoomEdit.MoveLayer(room, layer, delta)) return false;
        AfterLayerChanged();
        return true;
    }

    public bool RemoveLayer(UndertaleRoom.Layer layer)
    {
        var room = Room;
        if (room == null || layer == null || !RoomEdit.RemoveLayer(room, layer)) return false;
        AfterLayerChanged();
        return true;
    }

    // ------------------------------------------------------ layer properties
    // Depth edits re-sort room.Layers (that is how GMS2 stores layers in the file); the undo
    // snapshot keeps layer object references, so a reorder cannot shift an undo onto the
    // wrong layer. Offset / visibility / background props are plain per-layer fields.

    public bool SetLayerDepth(UndertaleRoom.Layer layer, int depth)
    {
        var room = Room;
        if (room == null || layer == null || layer.LayerDepth == depth) return false;
        PushUndo("Change layer depth");
        layer.LayerDepth = depth;
        RoomEdit.SortLayers(room);
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        return true;
    }

    public bool SetLayerVisible(UndertaleRoom.Layer layer, bool visible)
    {
        var room = Room;
        if (room == null || layer == null || layer.IsVisible == visible) return false;
        PushUndo((visible ? "Show layer '" : "Hide layer '") + GameData.Name(layer.LayerName) + "'");
        layer.IsVisible = visible;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        return true;
    }

    // ---------------------------------------------------------------- layer lock (P1-1)
    // Locking is pure editor state: UndertaleRoom.Layer is a UTMT library type and cannot gain fields; IsVisible is a
    // real field in data.win (written to disk). Locking must not pollute the save, so it lives only in memory, keyed by layer object reference
    // (undo/redo writes properties back to the same layer object, so the lock state is not "shaken off" by undo).
    private readonly HashSet<UndertaleRoom.Layer> _lockedLayers = new(ReferenceEqualityComparer.Instance);

    public bool IsLayerLocked(UndertaleRoom.Layer? layer) => layer != null && _lockedLayers.Contains(layer);

    public int LockedLayerCount => _lockedLayers.Count;

    /// <summary>Locks/unlocks a layer; returns whether it actually changed. Locking prunes existing selection on that layer, so "locked but still draggable/deletable" cannot happen.</summary>
    public bool SetLayerLocked(UndertaleRoom.Layer? layer, bool locked)
    {
        if (layer == null) return false;
        bool changed = locked ? _lockedLayers.Add(layer) : _lockedLayers.Remove(layer);
        if (!changed) return false;
        if (locked) PruneSelectionInLayer(layer);
        return true;
    }

    public bool ToggleLayerLocked(UndertaleRoom.Layer? layer) => layer != null && SetLayerLocked(layer, !IsLayerLocked(layer));

    /// <summary>
    /// Locks/unlocks all layers of the current room at once (View menu "Lock All Layers / Unlock All Layers").
    /// Like single-layer locking, this is editor session state: no undo snapshot, no MarkDirty; returns the number of layers actually changed.
    /// Locking prunes existing selections on these layers, so "locked but select-all still drags/deletes" cannot happen.
    /// </summary>
    public int SetAllLayersLocked(bool locked)
    {
        var room = Room;
        if (room?.Layers == null) return 0;
        var changed = new List<UndertaleRoom.Layer>();
        foreach (var layer in room.Layers)
        {
            if (layer == null) continue;
            bool did = locked ? _lockedLayers.Add(layer) : _lockedLayers.Remove(layer);
            if (did) changed.Add(layer);
        }
        if (locked)
            foreach (var layer in changed)
                PruneSelectionInLayer(layer);
        return changed.Count;
    }

    private void PruneSelectionInLayer(UndertaleRoom.Layer layer)
    {
        var room = Room;
        if (room == null) return;
        bool changed = false;
        for (int i = Selection.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(RoomEdit.LayerOf(room, Selection[i]), layer)) continue;
            Selection.RemoveAt(i);
            changed = true;
        }
        var legacy = layer.AssetsData?.LegacyTiles;
        for (int i = _tileSelection.Count - 1; i >= 0; i--)
        {
            if (legacy?.Contains(_tileSelection[i]) != true) continue;
            _tileSelection.RemoveAt(i);
            changed = true;
        }
        for (int i = _nativeSelection.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_nativeSelection[i].Layer, layer)) continue;
            _nativeSelection.RemoveAt(i);
            changed = true;
        }
        if (SelectedTile != null && legacy?.Contains(SelectedTile) == true) { SelectedTile = null; changed = true; }
        if (SelectedNativeTile != null && ReferenceEquals(SelectedNativeTile.Layer, layer)) { SelectedNativeTile = null; changed = true; }
        if (SelectedSpriteLayer != null && ReferenceEquals(SelectedSpriteLayer, layer))
        {
            SelectedSprite = null;
            SelectedSpriteLayer = null;
            changed = true;
        }
        if (changed)
        {
            if (SelectedNativeTile == null && _nativeSelection.Count > 0) SelectedNativeTile = _nativeSelection[^1];
            SelectionChanged?.Invoke();
        }
    }

    // ----------------------------------------------------- layer visibility batch (P1-2)

    /// <summary>Tile layer: a native GMS2 tile layer, or an asset layer carrying a legacy tile list.</summary>
    public static bool IsTileLayer(UndertaleRoom.Layer? layer)
        => layer != null &&
           (layer.LayerType == UndertaleRoom.LayerType.Tiles || layer.AssetsData?.LegacyTiles != null);

    /// <summary>Instance layer: a layer with InstancesData (in GMS2 an instance layer always has this structure).</summary>
    public static bool IsInstanceLayer(UndertaleRoom.Layer? layer) => layer?.InstancesData?.Instances != null;

    /// <summary>Counts how many layers match the predicate and how many of those are hidden (the batch visibility menu derives its check state from it).</summary>
    public static (int Total, int Hidden) CountLayerVisibility(UndertaleRoom? room, Func<UndertaleRoom.Layer, bool>? predicate = null)
    {
        int total = 0;
        int hidden = 0;
        if (room?.Layers == null) return (0, 0);
        foreach (var layer in room.Layers)
        {
            if (predicate != null && !predicate(layer)) continue;
            total++;
            if (!layer.IsVisible) hidden++;
        }
        return (total, hidden);
    }

    /// <summary>
    /// Batch sets layer visibility (P1-2): one undo for the whole batch, one MarkDirty, returns the number of layers actually changed.
    /// Completely independent of P1-1 locking — _lockedLayers is not touched here, so the lock state survives hiding/showing.
    /// </summary>
    public int SetLayersVisible(Func<UndertaleRoom.Layer, bool>? predicate, bool visible)
    {
        var room = Room;
        if (room?.Layers == null) return 0;
        var targets = new List<UndertaleRoom.Layer>();
        foreach (var layer in room.Layers)
            if ((predicate == null || predicate(layer)) && layer.IsVisible != visible) targets.Add(layer);
        if (targets.Count == 0) return 0;
        PushUndo($"{(visible ? "Show" : "Hide")} {targets.Count} layers");
        foreach (var layer in targets) layer.IsVisible = visible;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return targets.Count;
    }

    public bool SetLayerOffset(UndertaleRoom.Layer layer, float x, float y)
    {
        if (Room == null || layer == null) return false;
        if (Math.Abs(layer.XOffset - x) < 0.0001f && Math.Abs(layer.YOffset - y) < 0.0001f) return false;
        PushUndo("Change layer offset");
        layer.XOffset = x;
        layer.YOffset = y;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        return true;
    }

    /// <summary>Edits background-layer properties (only for layers that carry BackgroundData).</summary>
    public bool SetBackgroundProps(UndertaleRoom.Layer layer, bool? visible = null, bool? tiledH = null,
        bool? tiledV = null, bool? stretch = null, uint? color = null)
    {
        if (Room == null || layer == null || layer.BackgroundData == null) return false;
        var bg = layer.BackgroundData;
        bool changed = (visible.HasValue && bg.Visible != visible.Value)
                    || (tiledH.HasValue && bg.TiledHorizontally != tiledH.Value)
                    || (tiledV.HasValue && bg.TiledVertically != tiledV.Value)
                    || (stretch.HasValue && bg.Stretch != stretch.Value)
                    || (color.HasValue && bg.Color != color.Value);
        if (!changed) return false;
        PushUndo("Edit background properties");
        if (visible.HasValue) bg.Visible = visible.Value;
        if (tiledH.HasValue) bg.TiledHorizontally = tiledH.Value;
        if (tiledV.HasValue) bg.TiledVertically = tiledV.Value;
        if (stretch.HasValue) bg.Stretch = stretch.Value;
        if (color.HasValue) bg.Color = color.Value;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        return true;
    }

    /// <summary>Changes the background layer's sprite (null = clear).</summary>
    public bool SetBackgroundSprite(UndertaleRoom.Layer layer, UndertaleSprite? sprite)
    {
        if (Room == null || layer == null || layer.BackgroundData == null) return false;
        var bg = layer.BackgroundData;
        if (ReferenceEquals(bg.Sprite, sprite)) return false;
        PushUndo("Change background sprite");
        bg.Sprite = sprite;
        bg.UpdateScale();
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        return true;
    }

    private void AfterLayerChanged()
    {
        if (Room == null) return;
        string name = RoomName();
        _undo.Clear();
        _redo.Clear();
        InvalidateRender(name);
        MarkDirty(name);
        RoomChanged?.Invoke();
    }

    private void AfterRoomsChanged()
    {
        _undo.Clear();
        _redo.Clear();
        if (Room != null) MarkDirty(RoomName());
        else MarkDirty();
        RoomsChanged?.Invoke();
    }

    // --------------------------------------------------------------- renders

    /// <summary>Rendered room bitmap (cached). Never dispose the returned bitmap.</summary>
    public Bitmap? RenderRoom(UndertaleRoom room)
    {
        string name = GameData.Name(room.Name);
        if (_renders.TryGetValue(name, out var cached)) return cached;
        Bitmap? bmp;
        try
        {
            bmp = RoomRender.Render(Game, room);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[render] {name}: {ex.Message}");
            return null;
        }
        _renders[name] = bmp;
        _renderOrder.Add(name);
        while (_renderOrder.Count > 8)
        {
            var old = _renderOrder[0];
            _renderOrder.RemoveAt(0);
            if (_renders.Remove(old, out var ob)) ob.Dispose();
        }
        return bmp;
    }

    public void InvalidateRender(string? roomName = null)
    {
        if (string.IsNullOrEmpty(roomName))
        {
            foreach (var b in _renders.Values) b.Dispose();
            _renders.Clear();
            _renderOrder.Clear();
            return;
        }
        if (_renders.Remove(roomName, out var bmp)) bmp.Dispose();
        _renderOrder.Remove(roomName);
    }

    public void MarkDirty(string? roomName = null)
    {
        Dirty = true;
        if (!string.IsNullOrEmpty(roomName)) EditedRooms.Add(roomName);
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Marks "changes have landed on disk". The path that writes data.win clears Dirty itself in Save(); when editing the vanilla baseline data.win is read-only and
    /// changes go into the sidecar and the generated mod, so Dirty must be cleared explicitly, otherwise the title and status bar keep showing "* unsaved".
    /// </summary>
    public void MarkSaved()
    {
        if (!Dirty) return;
        Dirty = false;
        StateChanged?.Invoke();
    }

    // ----------------------------------------------------------------- save

    /// <summary>
    /// Backs up path's current content and rotates it before saving (P0-11). Returns the backup path written this time;
    /// null = skipped (less than <see cref="BackupMinInterval"/> since the last backup) or failed (exceptions are not rethrown; backup must not take saving down).
    /// Kept static with an explicit nowUtc so self-tests can assert the rotated file-name sequence without creating a document or writing data.win.
    /// </summary>
    public static string? BackupWithRotation(string path, DateTime nowUtc)
    {
        if (!File.Exists(path)) return null;          // first save: no old content to back up
        var bak = path + ".bak";
        if (File.Exists(bak))
        {
            DateTime last = DateTime.MinValue;
            try { last = File.GetLastWriteTimeUtc(bak); } catch { /* treat an unreadable one as needing rotation; better to keep one extra copy */ }
            if (last != DateTime.MinValue && nowUtc - last < BackupMinInterval) return null;
            if (!RotateBackups(path)) return null;    // if rotation fails, do not Copy again (the .bak is still there and would collide)
        }
        File.Copy(path, bak);
        // make the .bak's mtime the "backup time": the 5-minute throttle keeps working across processes/editor restarts
        // (File.Copy copies the source file's mtime, not the copy time, so it must be set explicitly).
        try { File.SetLastWriteTimeUtc(bak, nowUtc); } catch { /* failing to set the timestamp does not affect the content */ }
        CleanupStaleBackups(path);
        return bak;
    }

    /// <summary>Shifts the existing .bak into .bak.1/.bak.2/… in order, keeping at most <see cref="BackupKeep"/> numbered copies (oldest discarded).</summary>
    private static bool RotateBackups(string path)
    {
        try
        {
            try { File.Delete(path + ".bak." + BackupKeep); }
            catch (FileNotFoundException) { /* not at 10 copies yet */ }
            for (int i = BackupKeep - 1; i >= 1; i--)
            {
                var from = path + ".bak." + i;
                if (File.Exists(from)) File.Move(from, path + ".bak." + (i + 1), true);
            }
            File.Move(path + ".bak", path + ".bak.1", true);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[save] backup rotate failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Deletes leftover numbered backups beyond <see cref="BackupKeep"/> (path.bak.11, .bak.12 …, left by older versions / manual renames).
    /// Called on file open and after every backup; returns the number deleted, all IO exceptions already swallowed.
    /// </summary>
    public static int CleanupStaleBackups(string path)
    {
        int removed = 0;
        try
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            var leaf = Path.GetFileName(full);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(leaf) || !Directory.Exists(dir)) return 0;
            var prefix = Path.Combine(dir, leaf) + ".bak.";
            foreach (var file in Directory.GetFiles(dir, leaf + ".bak.*"))
            {
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!int.TryParse(file.AsSpan(prefix.Length), out int n)) continue;
                if (n <= BackupKeep) continue;
                try { File.Delete(file); removed++; }
                catch (Exception ex) { Console.Error.WriteLine($"[save] backup cleanup {file} failed: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[save] backup cleanup failed: {ex.Message}");
        }
        return removed;
    }

    /// <summary>
    /// P2-7: force-writes one backup (<b>no throttling</b>, unlike the 5-minute throttle before saving).
    /// Whole-chapter batch replace is irreversible and destructive, so before writing, this puts the "death backup" at data.win.bak
    /// (rotating the existing .bak into .bak.1 … .bak.10 first). Returns the full backup path; null on failure.
    /// </summary>
    public static string? ForceBackup(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            string bak = path + ".bak";
            if (File.Exists(bak) && !RotateBackups(path))
                Console.Error.WriteLine("[backup] force backup: rotate failed, overwriting .bak anyway");
            File.Copy(path, bak, true);
            try { File.SetLastWriteTimeUtc(bak, DateTime.UtcNow); } catch { /* the timestamp is only used for throttling; failure is harmless */ }
            CleanupStaleBackups(path);
            return bak;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[backup] force backup failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Writes the whole data.win back. Keeps a .bak of the previous file.
    /// The vanilla baseline (gameRoot\backup\... / Neutraled\backup\...) is read-only by default:
    /// it refuses before creating .bak / .ntlsave.tmp, so neither the original file nor sidecars in the directory are touched.
    /// allowBaselineWrite is only for explicit repair tools; the GUI always passes false.
    /// </summary>
    public SaveResult Save(string? path = null, bool allowBaselineWrite = false, string? gameRoot = null)
    {
        path ??= FilePath;
        if (string.IsNullOrWhiteSpace(path)) return SaveResult.Refused(path ?? "", "No save path");
        // Task 60: the open file's context already carries its install root; only Save As to another location probes again.
        var root = gameRoot ?? (SamePath(path, FilePath) ? Project.GameRoot : FileRole.FindGameRoot(path));
        var kind = FileRole.Classify(path, root);
        if (!allowBaselineWrite && kind == FileKind.Baseline)
            return SaveResult.Refused(path, FileRole.BaselineError(path));
        // P0-11: backup + rotation (every ≥5 minutes, keeping at most 10 numbered copies). Backup failure is only logged and never affects saving.
        LastBackupPath = null;
        if (File.Exists(path))
        {
            try { LastBackupPath = BackupWithRotation(path, DateTime.UtcNow); }
            catch (Exception ex) { Console.Error.WriteLine($"[save] backup failed: {ex.Message}"); }
        }
        var tmp = path + ".ntlsave.tmp";
        try
        {
            using (var fs = File.Create(tmp))
                UndertaleIO.Write(fs, Game.Data, m => { });
            long len = new FileInfo(tmp).Length;
            if (len < 1024 * 1024)
                throw new InvalidOperationException($"The written data.win is only {len} bytes, which looks like a failed write; refusing to overwrite the original file");
            File.Copy(tmp, path, true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
        FilePath = path;
        Dirty = false;
        StateChanged?.Invoke();
        return SaveResult.Success(path);
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var b in _renders.Values) b.Dispose();
        _renders.Clear();
        Game.Dispose();
    }
}
