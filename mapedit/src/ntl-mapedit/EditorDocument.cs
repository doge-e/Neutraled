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
    // P1-8：撤销栈从 Stack 换成 List<UndoEntry>（末尾 = 栈顶），这样既能记每条命令的描述，
    // 又能在超过上限时丢掉最旧的一条（Stack 做不到从底部移除）。
    private readonly List<UndoEntry> _undo = new();
    private readonly List<UndoEntry> _redo = new();
    private int _undoLimit = DefaultUndoLimit;
    private bool _disposed;

    // ---------------------------------------------------------------- backups
    // P0-11：保存前备份并轮转。原先只在「第一次保存」留一个 .bak，之后永远不再更新 ——
    // 连改十次也只有一个最初版本，出问题救不回来。现在每 ≥5 分钟备份一次并轮转：
    // path.bak → path.bak.1 → … → path.bak.10，最旧的丢弃（编号副本 10 份 + 当前 .bak）。
    private const int BackupKeep = 10;
    private static readonly TimeSpan BackupMinInterval = TimeSpan.FromSeconds(300);
    /// <summary>
    /// 最近一次 Save 实际写出的备份文件全路径；null = 本次没备份（首次保存没有旧文件 /
    /// 距上次备份不足 5 分钟 / IO 失败）。状态栏用它告诉用户「上一版存哪了」。
    /// </summary>
    public string? LastBackupPath { get; private set; }

    public event Action? StateChanged;      // title / dirty / undo availability
    public event Action? RoomChanged;       // current room object or its content changed
    public event Action? SelectionChanged;
    public event Action? RoomsChanged;      // room set / room names changed (list needs rebuild)

    public EditorDocument(GameData game, string path)
    {
        Game = game;
        FilePath = path;
        // P1-8：撤销栈上限是编辑器级偏好（%APPDATA%\Neutraled\settings.json，与键位表同目录）；
        // 文件缺失/损坏一律回落默认 100，不让配置问题影响打开文件。
        _undoLimit = EditorPrefs.ClampUndoLimit(EditorPrefs.LoadUndoLimit());
        // P0-11：打开文件时清掉轮转遗留的多余编号备份（.bak.11、.bak.12 …）。
        // 内部已吞掉全部 IO 异常，清理失败不影响打开文件。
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
    // 瓦片选择与实例选择互斥（进入瓦片选择会清掉实例选择，反之亦然）。瓦片剪贴板独立于
    // 实例剪贴板：存的是「脱离房间的克隆 + 相对最小角的偏移」，所以复制后删掉原图块不会
    // 掏空剪贴板，粘贴也能落到任意图块图层。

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

    /// <summary>复制选中图块（相对最小角的偏移），返回复制数。</summary>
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

    /// <summary>删除选中图块，返回删除数。</summary>
    public int DeleteTileSelection()
    {
        var room = Room;
        if (room == null || _tileSelection.Count == 0) return 0;
        PushUndo($"删除 {_tileSelection.Count} 块瓦片");
        int n = 0;
        foreach (var t in _tileSelection.ToList())
            if (RoomEdit.RemoveTile(room, t)) n++;
        _tileSelection.Clear();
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
        PushUndo("删除 1 格原生图块");
        NativeTiles.Set(tile.Layer, tile.X, tile.Y, 0);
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
        PushUndo("删除精灵实例");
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
        PushUndo("编辑精灵属性");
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

    /// <summary>把瓦片剪贴板粘到 anchorX/anchorY（剪贴板里最小角对应的像素坐标），返回新图块（已选中）。</summary>
    public List<UndertaleRoom.Tile> PasteTiles(UndertaleRoom.Layer layer, int anchorX, int anchorY)
    {
        var created = new List<UndertaleRoom.Tile>();
        var room = Room;
        if (room == null || layer.AssetsData?.LegacyTiles == null || _tileClipboard.Count == 0) return created;
        PushUndo($"粘贴 {_tileClipboard.Count} 块瓦片");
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
    // 原生 GMS2 瓦片没有独立对象，选择就是 (layer, cell) 列表；剪贴板存 uint 值 + 相对偏移。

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

    /// <summary>复制原生选区（相对最小格的偏移 + 原始 uint 值），返回复制数。</summary>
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

    /// <summary>删除全部原生选区（每个图层一次 TileDataUpdated），返回清除的非空格数。</summary>
    public int DeleteNativeTileSelection()
    {
        if (Room == null || _nativeSelection.Count == 0) return 0;
        PushUndo($"删除 {_nativeSelection.Count} 格原生图块");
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

    /// <summary>把原生瓦片剪贴板粘到 (cellX, cellY)（剪贴板最小格对应的格子坐标），返回写入的非空格数。</summary>
    public int PasteNativeTiles(UndertaleRoom.Layer layer, int cellX, int cellY)
    {
        if (Room == null || !NativeTiles.IsNative(layer) || _nativeClipboard.Count == 0) return 0;
        PushUndo($"粘贴 {_nativeClipboard.Count} 格原生图块");
        var pasted = new List<NativeTileRef>();
        int changed = 0;
        foreach (var (dx, dy, value) in _nativeClipboard)
        {
            if (value == 0) continue;
            int x = cellX + dx, y = cellY + dy;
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
    // Loenn 的选择工具里有 align/distribute。DR 的实例没有独立的「宽高」字段，
    // 视觉尺寸 = 该实例当前图像帧的尺寸 × 缩放；有旋转时按「绕中心旋转后的外接矩形」估算
    // （原版旋转是绕 sprite origin 转的，origin 不一定是中心，所以这是近似值，粗对齐够用）。
    // 这里统一在编辑器侧算包围盒，对齐/分布都只改 X/Y，走一次撤销快照。

    public enum AlignMode { Left, CenterX, Right, Top, CenterY, Bottom, DistributeX, DistributeY }

    /// <summary>实例在房间里的估算包围盒（位置 + 图像帧尺寸×缩放；旋转按外接矩形；取不到帧时按 16×16）。</summary>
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
    /// 对齐/分布选中的实例（至少 2 个）。返回实际移动的实例数；没动就丢掉空的撤销快照。
    /// DistributeX/DistributeY 保持两端不动、把中间那些实例的「中心」等距排开（与 Loenn 一致）。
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
        PushUndo("对齐选中实例");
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
    // 复制的是「脱离房间的克隆」，所以复制后删掉原实例不会掏空剪贴板。每条记录连它的
    // 源图层名字一起存：粘贴时按名字查图层（找不到就退回第一个实例层），而不是持有
    // 一个图层引用——那样图层一改名粘贴就会写进不存在的层。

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
        PushUndo($"粘贴 {_clipboard.Count} 个实体");
        foreach (var (src, layerName) in _clipboard)
        {
            var layer = FindInstanceLayer(layerName) ?? RoomEdit.InstancesLayer(room);
            if (layer == null) break;
            created.Add(RoomEdit.AddInstanceCopy(Game.Data, room, layer, src, dx, dy));
        }
        if (created.Count == 0) return created;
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
        PushUndo($"再制 {Selection.Count} 个实体");
        foreach (var src in Selection.ToList())
        {
            var layer = RoomEdit.LayerOf(room, src) ?? RoomEdit.InstancesLayer(room);
            if (layer == null) continue;
            created.Add(RoomEdit.AddInstanceCopy(Game.Data, room, layer, src, dx, dy));
        }
        if (created.Count == 0) return created;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectMany(created, false);
        StateChanged?.Invoke();
        return created;
    }

    /// <summary>
    /// 中键克隆（P0-10）：把 src 原样复制进它所在的实例层（坐标不变，靠新 InstanceID 区分），
    /// 选中克隆体并返回；src 已不在当前房间的任何实例层里时返回 null（右键/克隆目标过期那种情况）。
    /// 走 AddInstanceCopy 这条与「再制/粘贴」相同的路径，避免手抄字段漏掉引用属性。
    /// </summary>
    public UndertaleRoom.GameObject? CloneInstance(UndertaleRoom.GameObject src)
    {
        var room = Room;
        if (room == null) return null;
        var layer = RoomEdit.LayerOf(room, src);
        if (layer == null) return null;
        PushUndo("克隆实体");
        var clone = RoomEdit.AddInstanceCopy(Game.Data, room, layer, src, 0, 0);
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        SelectOnly(clone);
        StateChanged?.Invoke();
        return clone;
    }

    // ------------------------------------------------ selection transform (P0-1)

    /// <summary>选中实体的键盘变换动作（Q/E/A/D 改宽高，L/R 旋转，V/H 翻转，方向键位移）。</summary>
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

    /// <summary>每次 Q/E/A/D 的缩放步长。</summary>
    public const float TransformScaleStep = 0.05f;

    /// <summary>缩放绝对值下限：GameMaker 里 0 缩放等于不可见，翻转后也不该归零。</summary>
    public const float TransformMinScaleMagnitude = 0.05f;

    /// <summary>
    /// 对当前选中集应用一次键盘变换（P0-1）。一次按键 = 一条 undo（不按帧推），
    /// 返回实际被改的实例数；Selection 为空时返回 0 且不进撤销栈。
    /// proportional（Shift）的「等比」语义：改一个轴会按同一比例缩放另一个轴（Lönn 的锁比例行为），
    /// 另一轴为 0 时保持 0（用户显式清掉的轴不去猜）。
    /// </summary>
    public int ApplySelectionTransform(SelectionTransform op, int movePixels = 1, bool proportional = false)
    {
        var room = Room;
        if (room == null || Selection.Count == 0) return 0;
        int count = Selection.Count;
        PushUndo(DescribeTransform(op, count, proportional));
        foreach (var inst in Selection)
        {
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
        }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return count;
    }

    /// <summary>沿一个轴按 ±步长缩放，保留翻转符号；proportional 时另一轴按同一比例跟随。</summary>
    private static void StepScale(UndertaleRoom.GameObject inst, bool horizontal, float direction, bool proportional)
    {
        float before = horizontal ? inst.ScaleX : inst.ScaleY;
        // 0 缩放按 1 计（否则 0 + 0.05 只能看到 0.05 的碎步）；翻转过的负值保留符号。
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
        if (Math.Abs(value) < 0.0001f) return value; // 用户显式设的 0 不猜
        float magnitude = Math.Max(TransformMinScaleMagnitude, Math.Abs(value) * factor);
        return value < 0f ? -magnitude : magnitude;
    }

    /// <summary>角度归一到 [0, 360)，避免旋转多次后属性面板出现 -90 / 450 这类怪值。</summary>
    private static float NormalizeRotation(float value)
    {
        float r = value % 360f;
        if (r < 0f) r += 360f;
        return r;
    }

    // ------------------------------------------------ native tile flip/rotate (P0-7)

    /// <summary>
    /// 把一次翻转/旋转应用到当前选中的原生 tile 上（P0-7）。
    ///
    /// 目标选择：多选（瓦片选择工具框出的一片）优先，否则是属性面板里选中的单格
    /// （<see cref="SelectedNativeTile"/>）。空目标 / 目标全是空格子时返回 0，并且不留下空 undo。
    ///
    /// 只改高 4 位里的低 3 个 flag 位、保留低 28 位的 tile id —— 位语义见 <see cref="TileFlags"/>，
    /// 必须和 <see cref="GameData.FlagsToRotateFlip"/> 一致，否则编辑器预览与游戏内渲染会分叉。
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
            if (id == 0) continue;                     // 空格子没有可翻的内容
            int flags = NativeTiles.Flags(value);
            int next = TileFlags.Toggle(flags, op);
            if (next == flags) continue;               // 越界格（层被重置过）也不会假装改动
            if (NativeTiles.Set(tile.Layer, tile.X, tile.Y, NativeTiles.Value(id, next))) changed++;
        }
        if (changed == 0)
        {
            DiscardLastUndo();
            return 0;
        }
        // NativeTileRef 的 Value/Flags 是实时读网格的，不需要刷新缓存对象。
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        StateChanged?.Invoke();
        return changed;
    }

    // ------------------------------------------------ multi-selection batch edit (P0-5)

    /// <summary>
    /// 多选批量编辑：取选中集里某个字段的统一值。
    /// 全员相同返回 true（value = 该值）；有任何不同返回 false（value = default），
    /// 属性面板据此把输入框留空并显示「(多个值)」占位文字，而不是拿第一个实例的值冒充全体。
    /// 空集合返回 false。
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
    /// 多选批量编辑：把同一个字段值写进选中集全员，一次调用 = 一条 undo。
    /// 返回被写入的实例数（集合为空返回 0）。
    ///
    /// 只写调用方明确传进来的字段：Inspector 里的每个输入框各自调用一次，
    /// 用户没碰过的字段根本不会走到这里，所以「只改了旋转」不会顺手覆盖别人的坐标/颜色。
    /// </summary>
    public int SetAll<T>(IEnumerable<UndertaleRoom.GameObject> selection,
        Action<UndertaleRoom.GameObject, T> setter, T value, string? description = null)
    {
        var room = Room;
        if (room == null) return 0;
        var targets = selection.ToList();
        if (targets.Count == 0) return 0;
        PushUndo(description ?? $"批量编辑 {targets.Count} 个实体");
        foreach (var inst in targets) setter(inst, value);
        AfterBatchEdit();
        return targets.Count;
    }

    /// <summary>
    /// 带判等的批量写入：全员已经是该值时不写、不压 undo、返回 0（避免「什么都没改也占一条撤销」）。
    /// Inspector 用这个重载（传入与显示值相同的 getter）。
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
        PushUndo(description ?? $"批量修改 {changed.Count} 个实体");
        foreach (var inst in changed) setter(inst, value);
        AfterBatchEdit();
        return changed.Count;
    }

    /// <summary>
    /// 多选批量编辑：把选中实例整体搬到另一个实例图层（P0-5 的「图层」字段）。
    ///
    /// 直接搬引用而不是 AddInstanceCopy：InstanceID / CreationCode / 坐标都必须原样保留，
    /// 换新 ID 会让房间创建顺序、战斗/对白按 ID 建立的绑定全部失效。
    /// 目标不是实例图层、目标层已锁定、或全员已在目标层时返回 0（不进撤销栈）。
    /// </summary>
    public int MoveSelectionToLayer(UndertaleRoom.Layer? target)
    {
        var room = Room;
        if (room == null || target?.InstancesData?.Instances == null || Selection.Count == 0) return 0;
        if (IsLayerLocked(target)) return 0;   // P1-1：锁定层不接受搬入的实例（否则锁定可被批量面板绕过）
        var moving = Selection.Where(inst => !ReferenceEquals(RoomEdit.LayerOf(room, inst), target)).ToList();
        if (moving.Count == 0) return 0;
        PushUndo($"移动 {moving.Count} 个实体到图层「{GameData.Name(target.LayerName)}」");
        foreach (var inst in moving)
        {
            RoomEdit.LayerOf(room, inst)?.InstancesData?.Instances?.Remove(inst);
            target.InstancesData.Instances.Add(inst);
        }
        AfterBatchEdit();
        return moving.Count;
    }

    /// <summary>
    /// 瓦片自动拼接（P0-6a）：落笔后修正落笔格与 8 邻域的**空格**，返回被修正的格数。
    ///
    /// 规则表为空、图层不是原生图块层、或没有可补的空格时返回 0，不做任何改动。
    /// 本方法**不压撤销栈**：调用方（CanvasPanel 的瓦片落笔）已经为整次落笔压了一条 undo，
    /// 自动补的格子要和落笔本身一起回退，所以共用同一条。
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
    /// 批量替换（P2-7）：在当前房间把同一 tile id / 同一对象替换成目标，返回实际改动数。
    /// 一条 undo（描述里带命中数）；跨房间批量替换不做单房间撤销，见
    /// <see cref="MarkAllRoomsDirty"/> —— 那条路径由调用方先写「死亡备份」。
    /// </summary>
    public int ReplaceInRoom(BulkReplaceRequest? request)
    {
        var room = Room;
        if (room == null || request == null || !request.IsValid) return 0;
        int hits = BulkReplace.Count(room, request);
        if (hits <= 0) return 0;
        PushUndo($"批量替换 {hits} 处（{request.Describe()}）");
        int changed = BulkReplace.Apply(room, request);
        if (changed <= 0) { DiscardLastUndo(); return 0; }
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        SelectionChanged?.Invoke();      // 实例换了 ObjectDefinition，属性面板要重画
        StateChanged?.Invoke();
        return changed;
    }

    /// <summary>
    /// 全章节批量替换后的收尾：把这些房间都记为「编辑过」并丢掉它们的渲染缓存，返回标记数。
    /// 跨房间替换没有单房间 undo —— 保存时靠 <see cref="EditedRooms"/> 的差分把这些房间写回 data.win。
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

    /// <summary>批量编辑后的统一收尾：标记脏、重渲染、通知界面。批量方法都走这里，语义只有一处。</summary>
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
        // P1-1：锁定层里的实体不能删。选择集正常情况下已经被 PruneSelectionInLayer 摘干净，
        // 但对象列表 / 巡览等入口仍可能把锁定层实例塞回来，这里再兜一层。
        var targets = Selection.Where(inst => !IsLayerLocked(RoomEdit.LayerOf(room, inst))).ToList();
        if (targets.Count == 0) return 0;
        PushUndo($"删除 {targets.Count} 个实体");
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

    /// <summary>栈顶那条撤销命令的描述（「移动 3 个实例」）；空串 = 这条没写描述。</summary>
    public string UndoLabel => _undo.Count > 0 ? _undo[^1].Description : string.Empty;
    public string RedoLabel => _redo.Count > 0 ? _redo[^1].Description : string.Empty;

    /// <summary>P1-8 撤销栈上限（默认 100；小于 1 按 100 处理）。超过上限丢最旧的一条。</summary>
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
        _undo.Add(new UndoEntry(Snapshot(Room), description ?? string.Empty));
        TrimUndo();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// 补写栈顶那条命令的描述。落笔类操作（拖动画瓦片、自动拼接）在压栈时还不知道最终数量，
    /// 等这一笔结束再用真实数量刷新，例如「放置 12 块瓦片（自动拼接补 7 格）」。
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
    /// 丢弃最近一次 PushUndo：连续绘制/矩形/油漆桶在「这一笔其实什么都没改」时调用，
    /// 避免撤销栈里出现按一次 Ctrl+Z 却什么也没发生的空快照。
    /// </summary>
    public void DiscardLastUndo()
    {
        if (_undo.Count == 0) return;
        _undo.RemoveAt(_undo.Count - 1);
        StateChanged?.Invoke();
    }

    public bool Undo()
    {
        if (Room == null || _undo.Count == 0) return false;
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(new UndoEntry(Snapshot(Room), entry.Description));
        if (_redo.Count > (_undoLimit < 1 ? DefaultUndoLimit : _undoLimit))
            _redo.RemoveAt(0);
        Restore(entry.Snapshot);
        return true;
    }

    public bool Redo()
    {
        if (Room == null || _redo.Count == 0) return false;
        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(new UndoEntry(Snapshot(Room), entry.Description));
        TrimUndo();
        Restore(entry.Snapshot);
        return true;
    }

    /// <summary>撤销栈里的一步：房间快照 + 用户看得懂的命令描述（显示在「编辑 → 撤销 …」）。</summary>
    private sealed class UndoEntry
    {
        public UndoEntry(RoomSnapshot snapshot, string description)
        {
            Snapshot = snapshot;
            Description = description;
        }

        public RoomSnapshot Snapshot { get; }
        public string Description { get; set; }
    }

    /// <summary>把一次选择变换翻译成用户能读懂的一行（显示在「编辑 → 撤销 …」）。</summary>
    private static string DescribeTransform(SelectionTransform op, int count, bool proportional)
    {
        string suffix = proportional ? "（等比）" : string.Empty;
        return op switch
        {
            SelectionTransform.FlipX => $"翻转 {count} 个实体的 X 轴",
            SelectionTransform.FlipY => $"翻转 {count} 个实体的 Y 轴",
            SelectionTransform.RotateCW => $"旋转 {count} 个实体 90°（顺时针）",
            SelectionTransform.RotateCCW => $"旋转 {count} 个实体 90°（逆时针）",
            SelectionTransform.WidthDec => $"收窄 {count} 个实体的宽度{suffix}",
            SelectionTransform.WidthInc => $"加宽 {count} 个实体的宽度{suffix}",
            SelectionTransform.HeightDec => $"收窄 {count} 个实体的高度{suffix}",
            SelectionTransform.HeightInc => $"加宽 {count} 个实体的高度{suffix}",
            SelectionTransform.MoveLeft => $"移动 {count} 个实体（左）",
            SelectionTransform.MoveRight => $"移动 {count} 个实体（右）",
            SelectionTransform.MoveUp => $"移动 {count} 个实体（上）",
            SelectionTransform.MoveDown => $"移动 {count} 个实体（下）",
            _ => $"变换 {count} 个实体",
        };
    }

    /// <summary>把一次原生图块翻转/旋转翻译成用户能读懂的一行。</summary>
    private static string DescribeTileFlagOp(TileFlags.Op op, int count) => op switch
    {
        TileFlags.Op.FlipHorizontal => $"水平镜像 {count} 格原生图块",
        TileFlags.Op.FlipVertical => $"垂直镜像 {count} 格原生图块",
        TileFlags.Op.Rotate90 => $"旋转 {count} 格原生图块 90°",
        _ => $"修改 {count} 格原生图块",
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
        snap.DataOrderNames = RoomOrder.SnapshotNames(Game.Data).ToArray();
        return snap;
    }

    private void Restore(RoomSnapshot snap)
    {
        var room = Game.FindRoom(snap.RoomName);
        if (room == null) return;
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
            foreach (var (_, inst) in RoomEdit.AllInstances(room)) room.GameObjects.Add(inst);
        }
        if (room.InstanceCreationOrderIDs?.InstanceIDs != null)
        {
            var ids = room.InstanceCreationOrderIDs.InstanceIDs;
            ids.Clear();
            foreach (int id in snap.CreationOrder) ids.Add(id);
        }
        RoomEdit.SortLayers(room);
        // P1-6：房间资源顺序也回滚。普通编辑的快照也带顺序，撤销时若顺序没变就什么也不做；
        // 顺序变了才通知房间列表重建（拖拽重排 / 按名称排序的撤销靠这一条）。
        bool orderChanged = RoomOrder.RestoreNames(Game.Data, snap.DataOrderNames);

        SelectedTile = null;
        ClearAssetSelection();
        Selection.Clear();
        _tileSelection.Clear();
        foreach (var (_, inst) in RoomEdit.AllInstances(room))
            if (snap.Selection.Contains(inst.InstanceID)) Selection.Add(inst);
        // P1-1：锁定层不进选择集。撤销会把「锁定之前建立的选择」按 InstanceID 重建回来，
        // 这里再摘一次，否则「锁定 → 撤销」就能恢复对锁定层的选中并继续拖动。
        foreach (var lockedLayer in _lockedLayers) PruneSelectionInLayer(lockedLayer);

        InvalidateRender(snap.RoomName);
        EditedRooms.Add(snap.RoomName);
        Dirty = true;
        RoomChanged?.Invoke();
        SelectionChanged?.Invoke();
        if (orderChanged) RoomsChanged?.Invoke();
        StateChanged?.Invoke();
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
        /// <summary>P1-6：data.Rooms 资源顺序（拖拽重排 / 按名称排序要能撤销）。null = 老快照，不恢复顺序。</summary>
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
    /// 改房间尺寸。属性面板的宽度/高度走这里（不要直接改 room.Width/Height），
    /// 这样撤销快照、脏标记与渲染缓存失效都走同一条路——否则改了大小画布还是旧尺寸。
    /// 尺寸会被夹到 16..10000（与属性面板原来的夹取范围一致）。返回是否真的变了。
    /// </summary>
    public bool SetRoomSize(uint width, uint height)
    {
        var room = Room;
        if (room == null) return false;
        width = (uint)Math.Clamp((int)width, 16, 10000);
        height = (uint)Math.Clamp((int)height, 16, 10000);
        if (room.Width == width && room.Height == height) return false;
        PushUndo($"改房间尺寸 {width}×{height}");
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

    /// <summary>P1-6：批量删除房间（结构性编辑，与单个删除一致，不进撤销栈）。
    /// 当前房间在删除集合里时切到剩下的第一个房间；始终至少保留一个房间。</summary>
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
            if (remaining <= 1) break;                    // 至少保留一个房间（与单个删除同规则）
            string name = RoomName(room);
            if (!RoomEdit.DeleteRoom(Game.Data!, room)) continue;
            remaining--;
            deleted++;
            EditedRooms.Remove(name);
            InvalidateRender(name);
        }
        if (deleted == 0) return 0;
        Dirty = true;
        bool removedCurrent = Room == null;
        foreach (var room in targets)
            if (ReferenceEquals(room, Room)) removedCurrent = true;
        if (removedCurrent)
        {
            var next = Game.Rooms.FirstOrDefault();
            if (next == null) { Room = null; RoomChanged?.Invoke(); }
            else { Room = null; OpenRoom(next); }        // Room=null：即使 next 与旧引用相同也强制重开
        }
        RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return deleted;
    }

    // ------------------------------------------------------ 房间顺序（「删除房间」的可逆表达）

    /// <summary>房间是否已从 GeneralInfo.RoomOrder（玩家流程顺序）里摘除。
    /// ★ 「删除原版房间」不能物理删：房间编号 = ROOM 资源表下标，删中间房间会让其后编号全体 -1，
    ///   而原版（GM 2023.6）字节码里的房间常量是裸 int，不会被重写（会静默跳错房间）。
    ///   所以基线模式下「删除房间」只表达为从 RoomOrder 摘除：房间资源与编号保留，
    ///   门链 room_goto_next/previous 会跳过它，保存时写进 mod 的 removeFromOrder。</summary>
    public bool IsRemovedFromOrder(UndertaleRoom? room)
    {
        if (room == null) return false;
        var order = Game.Data.GeneralInfo?.RoomOrder;
        if (order == null) return false;
        foreach (var e in order)
            if (e != null && ReferenceEquals(e.Resource, room)) return false;
        return true;
    }

    /// <summary>把房间从流程顺序摘除 / 恢复，返回是否真的变了。恢复时按 data.Rooms 里的相邻房间插回原位置附近。
    /// 与删除/改名一致：结构性编辑不进撤销栈。</summary>
    public bool SetRemovedFromOrder(UndertaleRoom room, bool removed)
    {
        var order = Game.Data.GeneralInfo?.RoomOrder;
        if (order == null || room == null) return false;
        int idx = -1;
        for (int i = 0; i < order.Count; i++)
            if (order[i] != null && ReferenceEquals(order[i].Resource, room)) { idx = i; break; }

        if (removed)
        {
            if (idx < 0) return false;                    // 本来就不在顺序里
            order.RemoveAt(idx);
        }
        else
        {
            if (idx >= 0) return false;                   // 本来就在顺序里
            var entry = new UndertaleResourceById<UndertaleRoom, UndertaleChunkROOM>();
            entry.Resource = room;
            order.Insert(Math.Clamp(RestoreOrderIndex(room), 0, order.Count), entry);
        }

        Dirty = true;
        RoomsChanged?.Invoke();      // 列表要刷新「已摘除」标记
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>恢复顺序时的插入位置：data.Rooms 里往前找第一个仍在 RoomOrder 里的房间，插在它后面；
    /// 找不到就插到最前（原位置信息没有持久化，只能尽量贴近原流程）。</summary>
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

    /// <summary>P1-6：把房间移到 data.Rooms 的指定下标（拖拽排序）。一条 undo；
    /// 撤销会同时恢复资源顺序（见 <see cref="RoomSnapshot.DataOrderNames"/>）。</summary>
    public bool ReorderRoom(UndertaleRoom? room, int insertIndex)
    {
        var data = Game.Data;
        if (room == null || data?.Rooms == null) return false;
        int from = RoomOrder.IndexOf(data, room);
        if (from < 0) return false;
        int to = Math.Clamp(insertIndex, 0, data.Rooms.Count - 1);
        if (to == from) return false;
        string name = RoomName(room);
        PushUndo($"调整房间顺序：{name}");
        if (RoomOrder.MoveTo(data, room, to) < 0) { DiscardLastUndo(); return false; }
        MarkDirty(RoomName());
        RoomsChanged?.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>P1-6：把房间拖到 beforeRoom 之前（beforeRoom = null → 末尾）。返回是否真的动了。
    /// 与 <see cref="ReorderRoom"/> 的区别是语义：这里按「插到某房间之前」算，避免拖拽时把目标下标
    /// 当成最终下标导致稳定错开一行。原地不动时不留空撤销。</summary>
    public bool ReorderRoomBefore(UndertaleRoom? room, UndertaleRoom? beforeRoom)
    {
        var data = Game.Data;
        if (room == null || data?.Rooms == null) return false;
        int from = RoomOrder.IndexOf(data, room);
        if (from < 0) return false;
        if (beforeRoom != null && RoomOrder.IndexOf(data, beforeRoom) < 0) return false;
        string name = RoomName(room);
        PushUndo($"调整房间顺序：{name}");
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

    /// <summary>P1-6：按房间资源名重排 data.Rooms（可撤销）。返回实际移动的房间数。</summary>
    public int SortRoomsByName()
    {
        var data = Game.Data;
        if (data?.Rooms == null) return 0;
        bool pushed = Room != null;
        if (pushed) PushUndo("按名称排序房间");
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
        PushUndo("调整图层深度");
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
        PushUndo((visible ? "显示图层「" : "隐藏图层「") + GameData.Name(layer.LayerName) + "」");
        layer.IsVisible = visible;
        MarkDirty(RoomName());
        InvalidateRender(RoomName());
        RoomChanged?.Invoke();
        return true;
    }

    // ---------------------------------------------------------------- layer lock (P1-1)
    // 锁定是纯编辑器状态：UndertaleRoom.Layer 是 UTMT 的库类型，不能加字段；而 IsVisible 是
    // data.win 里的真实字段（会写盘）。锁定不该污染存档，所以只存在内存里，并按层对象引用记
    // （撤销/重做把属性写回同一个 layer 对象，锁定状态因此不会被撤销「抖掉」）。
    private readonly HashSet<UndertaleRoom.Layer> _lockedLayers = new(ReferenceEqualityComparer.Instance);

    public bool IsLayerLocked(UndertaleRoom.Layer? layer) => layer != null && _lockedLayers.Contains(layer);

    public int LockedLayerCount => _lockedLayers.Count;

    /// <summary>锁定/解锁图层；返回是否真的变了。锁定时把该层已有的选中项摘掉，避免「锁了还能拖/删」。</summary>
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
    /// 一次性锁定/解锁当前房间所有图层（视图菜单「锁定全部图层 / 解锁全部图层」）。
    /// 与单层锁定一样是编辑器会话状态：不进撤销快照、不 MarkDirty；返回真正改变的层数。
    /// 锁定时会把这些层上的已有选中项摘掉，避免「锁完全选还能拖/删」。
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

    /// <summary>图块层：原生 GMS2 瓦片层，或带 legacy 图块列表的 asset 层。</summary>
    public static bool IsTileLayer(UndertaleRoom.Layer? layer)
        => layer != null &&
           (layer.LayerType == UndertaleRoom.LayerType.Tiles || layer.AssetsData?.LegacyTiles != null);

    /// <summary>实例层：带 InstancesData 的图层（GMS2 里实例层必有这个结构）。</summary>
    public static bool IsInstanceLayer(UndertaleRoom.Layer? layer) => layer?.InstancesData?.Instances != null;

    /// <summary>统计符合 predicate 的图层里有多少层、其中多少层隐藏（批量显隐菜单的勾选状态由它推导）。</summary>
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
    /// 批量设置图层可见性（P1-2）：整批一条撤销、一次 MarkDirty，返回真正改变的层数。
    /// 与 P1-1 的锁定完全独立 —— 这里不碰 _lockedLayers，锁定状态在隐藏/显示之间保持不变。
    /// </summary>
    public int SetLayersVisible(Func<UndertaleRoom.Layer, bool>? predicate, bool visible)
    {
        var room = Room;
        if (room?.Layers == null) return 0;
        var targets = new List<UndertaleRoom.Layer>();
        foreach (var layer in room.Layers)
            if ((predicate == null || predicate(layer)) && layer.IsVisible != visible) targets.Add(layer);
        if (targets.Count == 0) return 0;
        PushUndo($"{(visible ? "显示" : "隐藏")} {targets.Count} 个图层");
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
        PushUndo("调整图层偏移");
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
        PushUndo("编辑背景属性");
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

    /// <summary>更换背景层的精灵（null = 清空）。</summary>
    public bool SetBackgroundSprite(UndertaleRoom.Layer layer, UndertaleSprite? sprite)
    {
        if (Room == null || layer == null || layer.BackgroundData == null) return false;
        var bg = layer.BackgroundData;
        if (ReferenceEquals(bg.Sprite, sprite)) return false;
        PushUndo("更换背景精灵");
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
    /// 标记「改动已落盘」。写 data.win 的路径由 Save() 自己清 Dirty；编辑原版基线时 data.win 只读、
    /// 改动写进 sidecar 与生成的 mod，所以需要显式清掉，否则标题与状态栏会一直挂着「* 未保存」。
    /// </summary>
    public void MarkSaved()
    {
        if (!Dirty) return;
        Dirty = false;
        StateChanged?.Invoke();
    }

    // ----------------------------------------------------------------- save

    /// <summary>
    /// 保存前备份 path 的当前内容并轮转（P0-11）。返回本次写出的备份路径；
    /// null = 跳过（距上次备份不足 <see cref="BackupMinInterval"/>）或失败（异常不外抛，备份不能连累保存）。
    /// 抽成 static + 显式 nowUtc 是为了能在自测里不建文档、不写 data.win 地断言轮转文件名序列。
    /// </summary>
    public static string? BackupWithRotation(string path, DateTime nowUtc)
    {
        if (!File.Exists(path)) return null;          // 首次保存：没有旧内容可备份
        var bak = path + ".bak";
        if (File.Exists(bak))
        {
            DateTime last = DateTime.MinValue;
            try { last = File.GetLastWriteTimeUtc(bak); } catch { /* 读不到就当作需要轮转，宁多留一份 */ }
            if (last != DateTime.MinValue && nowUtc - last < BackupMinInterval) return null;
            if (!RotateBackups(path)) return null;    // 轮转失败就别再 Copy（.bak 还在，会撞名）
        }
        File.Copy(path, bak);
        // 让 .bak 的 mtime 就是「备份时刻」：跨进程/重开编辑器也能继续按 5 分钟节流
        // （File.Copy 复制的是源文件的 mtime，不是拷贝时间，所以必须显式设置）。
        try { File.SetLastWriteTimeUtc(bak, nowUtc); } catch { /* 时间戳设不上不影响内容 */ }
        CleanupStaleBackups(path);
        return bak;
    }

    /// <summary>把现有 .bak 依次挪成 .bak.1/.bak.2/…，最多保留 <see cref="BackupKeep"/> 份编号副本（最旧丢弃）。</summary>
    private static bool RotateBackups(string path)
    {
        try
        {
            try { File.Delete(path + ".bak." + BackupKeep); }
            catch (FileNotFoundException) { /* 还没到 10 份 */ }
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
    /// 删掉 <see cref="BackupKeep"/> 之外的遗留编号备份（path.bak.11、.bak.12 …，老版本/手动改名留下的）。
    /// 打开文件与每次备份后各调一次；返回删掉的个数，全部 IO 异常都已吞掉。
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
    /// P2-7：强制写一份备份（<b>不节流</b>，与保存前的 5 分钟节流不同）。
    /// 全章节批量替换不可撤销又是破坏性操作，落盘前先用它把「死亡备份」写到 data.win.bak
    /// （已有的 .bak 先轮转成 .bak.1 … .bak.10）。返回备份全路径；失败返回 null。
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
            try { File.SetLastWriteTimeUtc(bak, DateTime.UtcNow); } catch { /* 时间戳只是节流用的，失败无妨 */ }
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
    /// 原版基线（gameRoot\backup\... / Neutraled\backup\...）默认只读：
    /// 在创建 .bak / .ntlsave.tmp 之前就返回拒绝，原文件与目录里的 sidecar 都不会被触碰。
    /// allowBaselineWrite 仅供显式修复工具使用；GUI 永远传 false。
    /// </summary>
    public SaveResult Save(string? path = null, bool allowBaselineWrite = false, string? gameRoot = null)
    {
        path ??= FilePath;
        if (string.IsNullOrWhiteSpace(path)) return SaveResult.Refused(path ?? "", "没有保存路径");
        var kind = FileRole.Classify(path, gameRoot ?? FileRole.FindGameRoot());
        if (!allowBaselineWrite && kind == FileKind.Baseline)
            return SaveResult.Refused(path, FileRole.BaselineError(path));
        // P0-11：备份 + 轮转（≥5 分钟一次，最多留 10 份编号副本）。备份失败只打日志，绝不影响保存。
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
                throw new InvalidOperationException($"写出的 data.win 只有 {len} 字节，疑似写失败，已放弃覆盖原文件");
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var b in _renders.Values) b.Dispose();
        _renders.Clear();
        Game.Dispose();
    }
}
