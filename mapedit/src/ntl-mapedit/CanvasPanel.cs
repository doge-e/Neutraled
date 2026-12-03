using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

public enum EditorTool
{
    Select,
    Pan,
    Place,
    Erase,
    Tile,
    TileRect,
    TileLine,
    TileCircle,
    TileEllipse,
    TileFill,
    TileSelect,
}

/// <summary>
/// The map canvas: pan / zoom, room bitmap, selection overlays and the four editing tools.
/// </summary>
public sealed class CanvasPanel : Control
{
    private EditorDocument? _doc;
    private float _zoom = 1f;
    private PointF _offset;

    public EditorTool Tool { get; private set; } = EditorTool.Select;
    public bool ShowGrid { get; set; } = true;
    public bool SnapGrid { get; set; }
    public bool ShowHelpers { get; set; } = true;
    public int GridSize { get; set; } = 8;
    public UndertaleGameObject? PlaceObject { get; set; }
    public UndertaleRoom.Tile? Brush { get; set; }
    /// <summary>Native GMS2 tile brush. Mutually exclusive with <see cref="Brush"/> (legacy tiles).</summary>
    public NativeTileBrush? NativeBrush { get; set; }
    /// <summary>
    /// Fired after the eyedropper picked a native tile brush (P1-15). The main window uses it to align the tile palette's selected cell to the freshly picked tile,
    /// so the palette does not keep framing the old cell after the canvas already switched brushes.
    /// </summary>
    public Action<NativeTileBrush>? NativeBrushPicked;
    /// <summary>
    /// The current tile brush changed (P1-13): the palette, the tile list, the canvas Alt/middle-button eyedropper and the brush history cells all come through here,
    /// and the main window refreshes the "current brush" preview and the last 8 history entries from it.
    /// </summary>
    public event Action? BrushChanged;

    /// <summary>Whether a layer is locked (P1-1): locked layers are excluded from picking, rubber-band selection, erasing, placing and tile painting.</summary>
    private bool LayerLocked(UndertaleRoom.Layer layer) => _doc?.IsLayerLocked(layer) == true;

    /// <summary>
    /// Colour entities by category (P2-2). **Canvas overlay only**: draws just the outline and a small corner badge, no fill, never covering the sprite;
    /// PNG export / room thumbnails do not carry category colours.
    /// </summary>
    public bool ShowCategoryColors { get; set; }

    private ObjectCategory? _categoryFilter;
    private Bitmap? _categoryBitmap;
    private Bitmap? _categoryBitmapSource;
    private string? _categoryBitmapRoom;
    private ObjectCategory? _categoryBitmapFilter;

    /// <summary>
    /// Show only the entities of one category (null = all). It applies to rendering, picking and rubber-band selection alike, so "visible or not" and
    /// "clickable or not" never disagree; PNG export and room thumbnails are unaffected.
    /// </summary>
    public ObjectCategory? CategoryFilter
    {
        get => _categoryFilter;
        set
        {
            if (_categoryFilter == value) return;
            _categoryFilter = value;
            ClearCategoryBitmap();
            Invalidate();
        }
    }

    /// <summary>Whether the category filter is currently in effect (for the View menu's checked state).</summary>
    public bool FilterByCategory => _categoryFilter != null;

    private bool CategoryVisible(UndertaleRoom.GameObject? inst)
        => _categoryFilter == null || ObjectCategoryRules.Classify(inst?.ObjectDefinition) == _categoryFilter.Value;
    public UndertaleRoom.Layer? TargetLayer { get; set; }
    public bool SpaceHeld { get; set; }

    /// <summary>
    /// Tile autotiling switch (P0-6a, **off by default**). When off, painting behaviour is exactly as before.
    /// When on, it only applies to tiles confirmed in the rule table, and only fills empty cells (see <see cref="AutoTile"/>).
    /// </summary>
    public bool AutoTileEnabled { get; set; }

    public event Action<PointF>? CursorMoved;
    public event Action? Edited;
    public event Action? ZoomChanged;
    public event Action<string>? Hint;
    /// <summary>
    /// Right-click menu request under the entity tools (select/place/erase etc., excluding the tile tools).
    /// Arguments: the instance hit under the cursor (null on empty space), and the screen coordinates. Whichever one is hit is the only one the menu acts on.
    /// </summary>
    public event Action<UndertaleRoom.GameObject?, Point>? ContextRequested;

    private enum DragMode { None, Pan, MoveInstances, Rubber, TilePaint, TileShape, TileRubber, MoveTiles }

    private DragMode _drag = DragMode.None;
    // Defer the right-click menu to button-up: showing it synchronously in MouseDown gets closed immediately by the following WM_RBUTTONUP
    // as a "click outside" (in practice the first right-click only changed the selection, the menu never appeared).
    private bool _menuPending;
    private UndertaleRoom.GameObject? _menuPendingHit;
    private Point _menuPendingScreen;
    private Point _dragStartScreen;
    private PointF _dragStartWorld;
    // Task 22: a press-and-release that barely moves is a click, not a drag. Below the dead zone (3 screen px, the same
    // threshold ClickNotMoved / middle-click cloning use) nothing is written and no undo entry is pushed, otherwise a
    // 1px jitter would silently shift the selection by a pixel and wipe the redo stack.
    private bool _dragStarted;
    private PointF _panStartOffset;
    private List<(UndertaleRoom.GameObject Inst, int X, int Y)> _dragOrig = new();
    private bool _dragMoved;
    private bool _dragUndoPushed;
    // P0-9 overlapping-object cycling: on button-down we freeze "the whole hit stack (pick order) + the selection before pressing", and on button-up,
    // only a pure click (no drag) advances to the next one. The cycling happens on button-up rather than button-down because changing the selection on press
    // would steal the drag: after selecting the top layer, press-and-drag would drag the layer below instead.
    private List<UndertaleRoom.GameObject>? _clickHits;
    private List<UndertaleRoom.GameObject> _clickPrevSelection = new();
    // P0-10 middle-click clone: the middle button still enters Pan (drag/pan behaviour unchanged); only a movement < 3px on button-up counts as a clone click.
    private UndertaleRoom.GameObject? _middlePick;
    // P0-9 continuous placing with the place tool while dragging: hold the left button and drag over an area, placing one instance per new cell (once per cell).
    private readonly PlaceDragTracker _placeTracker = new();
    // Saved input context after unbinding the IME (see ImmInput); IntPtr.Zero = this control had no IME association originally.
    private IntPtr _savedHimc;
    private bool _imeDetached;
    // Autotile rule cache: key = tileset file name (AutoTile.TilesetKey), value null/empty table = that tileset has no rules.
    private readonly Dictionary<string, AutoTileRuleSet?> _autoTileRuleCache = new(StringComparer.OrdinalIgnoreCase);
    private PointF _rubberEndWorld;
    private UndertaleRoom.GameObject? _hover;
    private PointF _lastWorld;
    private Point? _tileLastCell;
    private Point _tileShapeStartCell;
    private Point _tileShapeEndCell;
    // Task 22: the shape tools commit with the tool the stroke started with, not whatever tool is current when the
    // button comes up - otherwise pressing "1" mid-drag commits a rectangle as a line (or edits the room from Select).
    private EditorTool _tileShapeTool = EditorTool.TileRect;
    private bool _tileErase;
    private int _tileStrokeChanged;
    private PointF _tileRubberStartWorld;
    private PointF _tileRubberEndWorld;
    private List<(UndertaleRoom.Tile Tile, int X, int Y)> _tileMoveOrig = new();
    private bool _tileMoveMoved;
    private bool _tileMoveUndoPushed;

    public CanvasPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Bg0;
        Font = Theme.UI(9f);
        TabStop = true;
    }

    public float Zoom => _zoom;
    public EditorDocument? Document => _doc;
    /// <summary>World coordinates of the last mouse move (used as the anchor by operations such as pasting tiles).</summary>
    public PointF LastWorld => _lastWorld;
    public bool IsTileTool => Tool is EditorTool.Tile or EditorTool.TileRect or EditorTool.TileLine
        or EditorTool.TileCircle or EditorTool.TileEllipse or EditorTool.TileFill;

    // ------------------------------------------------------------- lifecycle

    public void Attach(EditorDocument? doc)
    {
        _doc = doc;
        _hover = null;
        _drag = DragMode.None;
        FitToView();
        Invalidate();
    }

    public void SetTool(EditorTool tool)
    {
        if (Tool == tool) return;
        Tool = tool;
        Cursor = tool == EditorTool.Pan ? Cursors.Hand : Cursors.Cross;
        Invalidate();
    }

    /// <summary>Select a native tile brush (clears the legacy brush and retargets to a native layer).</summary>
    public void SetNativeBrush(NativeTileBrush? brush)
    {
        NativeBrush = brush;
        if (brush != null)
        {
            Brush = null;
            if (TargetLayer == null || !NativeTiles.IsNative(TargetLayer))
                TargetLayer = _doc?.Room?.Layers.OrderBy(l => l.LayerDepth).FirstOrDefault(NativeTiles.IsNative);
        }
        Invalidate();
        BrushChanged?.Invoke();
    }

    /// <summary>Select a legacy tile brush (clears the native brush).</summary>
    public void SetLegacyBrush(UndertaleRoom.Tile? tile)
    {
        Brush = tile;
        if (tile != null)
        {
            NativeBrush = null;
            if (TargetLayer == null || TargetLayer.AssetsData?.LegacyTiles == null)
                TargetLayer = _doc?.Room?.Layers.OrderBy(l => l.LayerDepth)
                                 .FirstOrDefault(l => l.AssetsData?.LegacyTiles != null)
                             ?? (_doc?.Room != null ? RoomEdit.TilesLayer(_doc.Room) : null);
        }
        Invalidate();
        BrushChanged?.Invoke();
    }

    // -------------------------------------------------------- auto tiling (P0-6a)

    /// <summary>Called after the rule table was edited: the next stroke re-reads the rules from disk (the cache is keyed by tileset name).</summary>
    public void InvalidateAutoTileCache() => _autoTileRuleCache.Clear();

    /// <summary>
    /// Autotile rules for the current layer: returns null when the switch is off, the layer is not a native tile layer, or the tileset has no rule file.
    /// Rules are cached by tileset name (layers sharing a tileset share one copy); after editing rules,
    /// <see cref="InvalidateAutoTileCache"/> invalidates it.
    /// </summary>
    private AutoTileRuleSet? ResolveAutoTileRules(UndertaleRoom.Layer layer)
    {
        if (!AutoTileEnabled || !NativeTiles.IsNative(layer)) return null;
        if (AutoTileRulesForTest != null) return AutoTileRulesForTest(layer);
        string key = AutoTile.TilesetKey(layer.TilesData?.Background);
        if (!_autoTileRuleCache.TryGetValue(key, out var rules))
        {
            rules = AutoTile.Load(key, FileRole.FindGameRoot());
            _autoTileRuleCache[key] = rules;
        }
        return rules != null && rules.Rules.Count > 0 ? rules : null;
    }

    /// <summary>
    /// Applies autotile fixes after a stroke, returns the number of cells filled (0 = nothing to do / switch off / empty rule table).
    /// Erasing does not fill; the filled cells share the undo entry the caller already pushed for this stroke.
    /// <para><b>Units (task 18):</b> <paramref name="layerCells"/> must be in the unit the autotile rules index.
    /// For a native Tiles layer that is the <b>grid cell index</b> (<see cref="NativeCells"/> output) — never the pixel
    /// top-left the tools work in. Legacy (non-native) layers keep pixel cells, but their rules are rejected by
    /// <see cref="ResolveAutoTileRules"/> anyway, so they never reach the rule engine.</para>
    /// </summary>
    private int ApplyAutoTile(UndertaleRoom.Layer layer, IReadOnlyList<Point> layerCells)
    {
        if (_tileErase) return 0;
        var rules = ResolveAutoTileRules(layer);
        if (rules == null) return 0;
        return _doc?.FixAutoTileNeighbors(layer, layerCells, rules) ?? 0;
    }

    /// <summary>Test seam: injected rules take precedence over the on-disk rule file (native layers only).</summary>
    internal Func<UndertaleRoom.Layer, AutoTileRuleSet?>? AutoTileRulesForTest;

    /// <summary>Snapshot of all cells of a layer (used to diff before/after the bucket fill; indexes match NativeTiles' x/y).</summary>
    private static uint[][] CloneTileRows(UndertaleRoom.Layer layer)
    {
        var data = layer.TilesData?.TileData;
        if (data == null) return Array.Empty<uint[]>();
        var copy = new uint[data.Length][];
        for (int y = 0; y < data.Length; y++)
        {
            var row = data[y];
            copy[y] = row == null ? Array.Empty<uint>() : (uint[])row.Clone();
        }
        return copy;
    }

    /// <summary>Compares against the snapshot and returns the cells changed by this operation (in layer space).</summary>
    private static List<Point> ChangedCells(UndertaleRoom.Layer layer, uint[][] before)
    {
        var cells = new List<Point>();
        var data = layer.TilesData?.TileData;
        if (data == null) return cells;
        int rows = Math.Min(data.Length, before.Length);
        for (int y = 0; y < rows; y++)
        {
            var row = data[y];
            var old = before[y];
            if (row == null || old == null) continue;
            int cols = Math.Min(row.Length, old.Length);
            for (int x = 0; x < cols; x++)
            {
                if (row[x] != old[x]) cells.Add(new Point(x, y));
            }
        }
        return cells;
    }

    // ------------------------------------------------------------ view maths

    public PointF WorldToScreen(PointF w) => new(w.X * _zoom + _offset.X, w.Y * _zoom + _offset.Y);
    public PointF ScreenToWorld(Point p) => new((p.X - _offset.X) / _zoom, (p.Y - _offset.Y) / _zoom);

    public void FitToView()
    {
        if (_doc?.Room == null || Width <= 0 || Height <= 0)
        {
            _zoom = 1f;
            _offset = PointF.Empty;
            ZoomChanged?.Invoke();
            Invalidate();
            return;
        }
        // P1-14: frame by the content bounds (instances of visible layers ∪ tiles ∪ the room rect), with an 8px margin on each side.
        // For an empty room / when everything is inside the room, ContentBounds equals the room rect, matching the old "fall back to the whole room" behaviour.
        var content = RoomGeometry.ContentBounds(_doc.Room, ShowHelpers);
        if (content.Width <= 0f || content.Height <= 0f)
            content = new RectangleF(0f, 0f, Math.Max(1f, _doc.Room.Width), Math.Max(1f, _doc.Room.Height));
        const float pad = 28f;
        const float margin = 8f;
        float cw = content.Width + margin * 2f;
        float ch = content.Height + margin * 2f;
        float z = Math.Min((Width - pad * 2f) / cw, (Height - pad * 2f) / ch);
        z = Math.Clamp(z, 0.05f, 8f);
        _zoom = z;
        _offset = new PointF(
            (Width - content.Width * z) / 2f - content.X * z,
            (Height - content.Height * z) / 2f - content.Y * z);
        ZoomChanged?.Invoke();
        Invalidate();
    }

    /// <summary>
    /// P1-10 export room image: renders at the room's original size 1× (without the UI zoom). Layer visibility is decided by RoomRender.
    /// Exports a "clean image" by default: grid lines / guide-object dashed frames are editing scaffolding, not part of the output; only
    /// includeGuides = true overlays them (the export dialog's "include grid and guide marks" is unchecked by default).
    /// Returns null on failure (no room / cannot render a bitmap), and the caller shows an explicit message.
    /// </summary>
    public Bitmap? RenderExport(bool includeGuides = false)
    {
        if (_doc?.Room == null) return null;
        var room = _doc.Room;
        Bitmap? bmp = RoomRender.Render(_doc.Game, room, 1, false);
        if (bmp == null) return null;
        if (!includeGuides) return bmp;
        using var g = Graphics.FromImage(bmp);
        if (ShowGrid) DrawGridLines(g, new RectangleF(0f, 0f, bmp.Width, bmp.Height), GridSize);
        if (ShowHelpers) DrawHelperMarkers(g, 1f, PointF.Empty);
        return bmp;
    }

    public void SetZoom(float z, Point? anchor = null)
    {
        z = Math.Clamp(z, 0.05f, 12f);
        if (Math.Abs(z - _zoom) < 0.0001f) return;
        var a = anchor ?? new Point(Width / 2, Height / 2);
        var world = ScreenToWorld(a);
        _zoom = z;
        _offset = new PointF(a.X - world.X * z, a.Y - world.Y * z);
        ZoomChanged?.Invoke();
        Invalidate();
    }

    public void ZoomBy(float factor, Point? anchor = null) => SetZoom(_zoom * factor, anchor);

    /// <summary>Drops the cached room bitmap so the next paint re-renders it.</summary>
    public void RefreshRoom()
    {
        if (_doc?.Room != null) _doc.InvalidateRender(_doc.RoomName());
        // Task 22: undo/redo rebuilds the instances from clones, so a hover captured before the restore points at an object
        // that is no longer in the room (the tooltip kept drawing at its old coordinates). It is re-picked on the next move.
        _hover = null;
        Invalidate();
    }

    // ---------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg0);
        if (_doc?.Room == null)
        {
            DrawEmpty(g);
            return;
        }
        var room = _doc.Room;
        var dest = new RectangleF(_offset.X, _offset.Y, room.Width * _zoom, room.Height * _zoom);

        using (var shadow = new SolidBrush(Color.FromArgb(80, 0, 0, 0)))
            g.FillRectangle(shadow, dest.X + 4, dest.Y + 4, dest.Width, dest.Height);

        var roomBitmap = RoomBitmapFor(room);
        if (roomBitmap != null)
        {
            g.InterpolationMode = _zoom >= 1f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = _zoom >= 1f ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
            g.DrawImage(roomBitmap, dest);
        }
        else
        {
            using var ph = new SolidBrush(Theme.Bg2);
            g.FillRectangle(ph, dest);
        }
        g.InterpolationMode = InterpolationMode.Default;
        g.PixelOffsetMode = PixelOffsetMode.Default;

        using (var pen = new Pen(Theme.Line))
            g.DrawRectangle(pen, dest.X, dest.Y, dest.Width, dest.Height);

        if (ShowGrid) DrawGrid(g, dest);
        if (ShowHelpers) DrawHelperMarkers(g);
        if (ShowCategoryColors) DrawCategoryOverlays(g);
        DrawSelection(g);
        DrawDragGhosts(g);

        if (_drag == DragMode.Rubber) DrawRubber(g);
        if (_drag == DragMode.TileRubber) DrawTileRubber(g);
        if (Tool == EditorTool.Place && PlaceObject != null) DrawPlacePreview(g);
        DrawTileMarkers(g);
        DrawNativeTileMarker(g);
        DrawSpriteMarker(g);
        DrawTileSelection(g);
        DrawNativeSelection(g);
        DrawTileHover(g);
        if (IsTileTool) DrawBrushPreview(g);
        if (_drag == DragMode.TileShape) DrawTileShapePreview(g);

        DrawRoomBadge(g, room);
    }

    /// <summary>
    /// Canvas backdrop: uses the render bitmap cached by the document by default; when "show only the selected category" is on, a separate bitmap containing only that category is made.
    /// Cache key = document render bitmap reference + room name + category, so any document change (InvalidateRender swapping in a new bitmap) recomputes automatically.
    /// </summary>
    private Bitmap? RoomBitmapFor(UndertaleRoom room)
    {
        var source = _doc!.RenderRoom(room);
        if (_categoryFilter == null) return source;
        string name = _doc.RoomName(room);
        if (_categoryBitmap != null && ReferenceEquals(_categoryBitmapSource, source)
            && _categoryBitmapFilter == _categoryFilter && string.Equals(_categoryBitmapRoom, name, StringComparison.Ordinal))
            return _categoryBitmap;
        ClearCategoryBitmap();
        var filter = _categoryFilter.Value;
        _categoryBitmap = RoomRender.RenderScaled(_doc.Game, room, 1f, false,
            inst => ObjectCategoryRules.Classify(inst?.ObjectDefinition) == filter);
        _categoryBitmapSource = source;
        _categoryBitmapRoom = name;
        _categoryBitmapFilter = _categoryFilter;
        return _categoryBitmap;
    }

    private void ClearCategoryBitmap()
    {
        _categoryBitmap?.Dispose();
        _categoryBitmap = null;
        _categoryBitmapSource = null;
        _categoryBitmapRoom = null;
        _categoryBitmapFilter = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearCategoryBitmap();
        base.Dispose(disposing);
    }

    /// <summary>
    /// Category colouring (P2-2): draws only a thin 1px frame just outside the entity's bounding box + a 4×4 badge in the top-left corner.
    /// Deliberately not filling the whole bounding box - the entity sprite itself must stay readable, and PNG export does not carry this overlay.
    /// </summary>
    private void DrawCategoryOverlays(Graphics g)
    {
        if (_doc?.Room == null) return;
        var pens = new Pen?[ObjectCategoryInfo.All.Length];
        try
        {
            foreach (var (layer, inst) in RoomEdit.AllInstances(_doc.Room))
            {
                if (inst == null || inst.Nonexistent) continue;
                if (!layer.IsVisible || LayerLocked(layer)) continue;
                var category = ObjectCategoryRules.Classify(inst.ObjectDefinition);
                if (_categoryFilter != null && category != _categoryFilter.Value) continue;
                var bounds = RoomGeometry.Bounds(inst);
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                var r = ToScreenRect(bounds);
                var color = ObjectCategoryInfo.Color(category);
                int index = (int)category;
                var pen = pens[index] ??= new Pen(Color.FromArgb(210, color), 1.6f);
                var outer = new RectangleF(r.X - 1f, r.Y - 1f, r.Width + 2f, r.Height + 2f);
                g.DrawRectangle(pen, outer.X, outer.Y, outer.Width, outer.Height);
                using var mark = new SolidBrush(Color.FromArgb(220, color));
                g.FillRectangle(mark, outer.X, outer.Y, 4, 4);
            }
        }
        finally
        {
            foreach (var pen in pens) pen?.Dispose();
        }
    }

    private void DrawEmpty(Graphics g)
    {
        string title = "No data.win open";
        string hint = "File → Open data.win (Ctrl+O)";
        using var f1 = Theme.UI(14f, FontStyle.Bold);
        using var f2 = Theme.UI(9.5f);
        var c = new Rectangle(0, 0, Width, Height);
        TextRenderer.DrawText(g, title, f1, c, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, hint, f2, new Rectangle(0, Height / 2 + 22, Width, 24), Theme.Line, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Environment.GetCommandLineArgs()[0], f2, new Rectangle(0, Height / 2 + 46, Width, 24), Theme.Line, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawRoomBadge(Graphics g, UndertaleRoom room)
    {
        string text = $"{GameData.Name(room.Name)}  {room.Width}×{room.Height}";
        using var f = Theme.Mono(8.5f);
        var size = TextRenderer.MeasureText(text, f);
        var rect = new Rectangle(8, 8, size.Width + 14, size.Height + 6);
        Theme.FillRounded(g, rect, 4, Color.FromArgb(160, Theme.Bg1), Theme.Line);
        TextRenderer.DrawText(g, text, f, new Rectangle(rect.X + 7, rect.Y + 3, size.Width, size.Height), Theme.TextDim);
    }

    private void DrawGrid(Graphics g, RectangleF dest) => DrawGridLines(g, dest, GridSize * _zoom);

    /// <summary>Draws grid lines at the given spacing (in screen pixels). PNG export is 1× zoom, so the spacing must be passed in from outside.</summary>
    private static void DrawGridLines(Graphics g, RectangleF dest, float step)
    {
        if (step < 5f) return;
        float major = step * 8f;
        using var minorPen = new Pen(Color.FromArgb(26, 255, 255, 255));
        using var majorPen = new Pen(Color.FromArgb(54, 255, 255, 255));
        int guard = 0;
        for (float x = dest.X; x <= dest.Right + 0.5f && guard < 4000; x += step, guard++)
            g.DrawLine(((int)((x - dest.X) / step) % 8 == 0) ? majorPen : minorPen, x, dest.Y, x, dest.Bottom);
        guard = 0;
        for (float y = dest.Y; y <= dest.Bottom + 0.5f && guard < 4000; y += step, guard++)
            g.DrawLine(((int)((y - dest.Y) / step) % 8 == 0) ? majorPen : minorPen, dest.X, y, dest.Right, y);
    }

    private void DrawHelperMarkers(Graphics g) => DrawHelperMarkers(g, _zoom, new PointF(_offset.X, _offset.Y));

    /// <summary>Guide-object marks. zoom / origin are passed in explicitly so PNG export (1×, origin 0) reuses the same drawing code.</summary>
    private void DrawHelperMarkers(Graphics g, float zoom, PointF origin)
    {
        if (_doc?.Room == null) return;
        using var fill = new SolidBrush(Color.FromArgb(28, Theme.Red));
        using var pen = new Pen(Color.FromArgb(110, Theme.Red)) { DashStyle = DashStyle.Dash };
        foreach (var (_, inst) in RoomEdit.AllInstances(_doc.Room))
        {
            if (inst.Nonexistent || !RoomGeometry.IsHelper(inst)) continue;
            var b = RoomGeometry.Bounds(inst);
            var r = new RectangleF(origin.X + b.X * zoom, origin.Y + b.Y * zoom, b.Width * zoom, b.Height * zoom);
            if (r.Width < 6) { r.Inflate((6 - r.Width) / 2, 0); }
            if (r.Height < 6) { r.Inflate(0, (6 - r.Height) / 2); }
            g.FillRectangle(fill, r);
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    private void DrawSelection(Graphics g)
    {
        if (_doc == null) return;
        using var pen = new Pen(Theme.Accent, 1.6f);
        using var handle = new SolidBrush(Theme.Accent);
        using var hoverPen = new Pen(Color.FromArgb(170, Theme.Text));
        if (_hover != null && !_doc.IsSelected(_hover))
        {
            var b = RoomGeometry.Bounds(_hover);
            var r = ToScreenRect(b);
            g.DrawRectangle(hoverPen, r.X, r.Y, r.Width, r.Height);
        }
        foreach (var inst in _doc.Selection)
        {
            var b = RoomGeometry.Bounds(inst);
            var r = ToScreenRect(b);
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            if (_doc.Selection.Count == 1)
            {
                foreach (var p in new[] { new PointF(r.Left, r.Top), new PointF(r.Right, r.Top), new PointF(r.Left, r.Bottom), new PointF(r.Right, r.Bottom) })
                    g.FillRectangle(handle, p.X - 3, p.Y - 3, 6, 6);
            }
            g.DrawLine(pen, WorldToScreen(new PointF(inst.X - 4, inst.Y)), WorldToScreen(new PointF(inst.X + 4, inst.Y)));
            g.DrawLine(pen, WorldToScreen(new PointF(inst.X, inst.Y - 4)), WorldToScreen(new PointF(inst.X, inst.Y + 4)));
        }
    }

    private void DrawDragGhosts(Graphics g)
    {
        if (_drag != DragMode.MoveInstances) return;
        foreach (var (inst, _, _) in _dragOrig) DrawInstanceGhost(g, inst, 150);
    }

    private void DrawInstanceGhost(Graphics g, UndertaleRoom.GameObject inst, int alpha)
    {
        var spr = inst.ObjectDefinition?.Sprite;
        if (spr == null || _doc == null) return;
        var frame = _doc.Game.Frame(spr, inst.ImageIndex);
        if (frame == null) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.None;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        var p = WorldToScreen(new PointF(inst.X, inst.Y));
        g.TranslateTransform(p.X, p.Y);
        if (Math.Abs(inst.Rotation) > 0.01f) g.RotateTransform(-inst.Rotation);
        g.ScaleTransform(inst.ScaleX * _zoom, inst.ScaleY * _zoom);
        var cm = new ColorMatrix { Matrix33 = alpha / 255f };
        using var ia = new ImageAttributes();
        ia.SetColorMatrix(cm);
        var dest = Rectangle.Round(new RectangleF(-spr.OriginX, -spr.OriginY, frame.Width, frame.Height));
        g.DrawImage(frame, dest, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel, ia);
        g.Restore(state);
    }

    private void DrawRubber(Graphics g)
    {
        var a = WorldToScreen(_dragStartWorld);
        var b = WorldToScreen(_rubberEndWorld);
        var r = new RectangleF(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        using var fill = new SolidBrush(Theme.SelFill);
        using var pen = new Pen(Theme.Accent) { DashStyle = DashStyle.Dash };
        g.FillRectangle(fill, r);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }

    private void DrawPlacePreview(Graphics g)
    {
        if (_doc?.Room == null || PlaceObject == null) return;
        var world = SnapPoint(_lastWorld);
        var p = WorldToScreen(world);
        var spr = PlaceObject.Sprite;
        if (spr != null && _doc != null)
        {
            var frame = _doc.Game.Frame(spr, 0);
            if (frame != null)
            {
                var state = g.Save();
                g.TranslateTransform(p.X, p.Y);
                g.ScaleTransform(_zoom, _zoom);
                var cm = new ColorMatrix { Matrix33 = 0.62f };
                using var ia = new ImageAttributes();
                ia.SetColorMatrix(cm);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                var dest = Rectangle.Round(new RectangleF(-spr.OriginX, -spr.OriginY, frame.Width, frame.Height));
                g.DrawImage(frame, dest, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel, ia);
                g.Restore(state);
            }
        }
        using var pen = new Pen(Theme.Accent);
        g.DrawLine(pen, p.X - 8, p.Y, p.X + 8, p.Y);
        g.DrawLine(pen, p.X, p.Y - 8, p.X, p.Y + 8);
        using var f = Theme.Mono(8f);
        string name = GameData.Name(PlaceObject.Name);
        var size = TextRenderer.MeasureText(name, f);
        TextRenderer.DrawText(g, name, f, new Point((int)p.X + 10, (int)p.Y + 8), Theme.Accent);
    }

    // ------------------------------------------------------------------ tiles

    private static RectangleF TileWorldRect(UndertaleRoom.Tile t)
    {
        float sx = Math.Abs(t.ScaleX) < 0.0001f ? 1f : Math.Abs(t.ScaleX);
        float sy = Math.Abs(t.ScaleY) < 0.0001f ? 1f : Math.Abs(t.ScaleY);
        return new RectangleF(t.X, t.Y, t.Width * sx, t.Height * sy);
    }

    private void DrawTileMarkers(Graphics g)
    {
        var tile = _doc?.SelectedTile;
        if (tile == null) return;
        var r = ToScreenRect(TileWorldRect(tile));
        using var fill = new SolidBrush(Color.FromArgb(46, Theme.Orange));
        using var pen = new Pen(Theme.Orange, 1.8f);
        g.FillRectangle(fill, r);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        if (r.Width > 40 && r.Height > 40)
        {
            using var f = Theme.Mono(8f);
            TextRenderer.DrawText(g, "tile", f, new Point((int)r.X + 4, (int)r.Y + 3), Theme.Orange);
        }
    }

    /// <summary>Topmost non-empty cell in a native GMS2 tile layer.</summary>
    public NativeTileRef? PickNativeTile(PointF world)
    {
        if (_doc?.Room?.Layers == null) return null;
        foreach (var layer in _doc.Room.Layers.OrderBy(l => l.LayerDepth))
        {
            if (!layer.IsVisible || LayerLocked(layer) || !NativeTiles.IsNative(layer)) continue;
            if (!NativeTiles.CellAt(layer, world, out int x, out int y)) continue;
            if (NativeTiles.TileId(NativeTiles.Get(layer, x, y)) == 0) continue;
            return new NativeTileRef(layer, x, y);
        }
        return null;
    }

    /// <summary>Topmost asset-layer sprite (Sprites or NineSlices) under the cursor.</summary>
    public (UndertaleRoom.Layer Layer, UndertaleRoom.SpriteInstance Sprite)? PickSprite(PointF world)
    {
        if (_doc?.Room?.Layers == null) return null;
        foreach (var layer in _doc.Room.Layers.OrderBy(l => l.LayerDepth))
        {
            if (!layer.IsVisible || LayerLocked(layer)) continue;
            var ad = layer.AssetsData;
            if (ad == null) continue;
            if (HitSpriteList(layer, ad.NineSlices, world, out var nine)) return (layer, nine!);
            if (HitSpriteList(layer, ad.Sprites, world, out var spr)) return (layer, spr!);
        }
        return null;
    }

    private bool HitSpriteList(UndertaleRoom.Layer layer, IReadOnlyList<UndertaleRoom.SpriteInstance>? list,
        PointF world, out UndertaleRoom.SpriteInstance? hit)
    {
        hit = null;
        if (list == null || _doc == null) return false;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (SpriteContains(layer, list[i], world)) { hit = list[i]; return true; }
        }
        return false;
    }

    /// <summary>
    /// Clickable extent of a sprite instance in local coordinates. The final nine-slice frame is still frame * scale: the four corners
    /// keep their source size in device pixels while the middle absorbs the remaining space (DrawNineSlice's lw + cw + rw always equals frame.Width). So after the inverse
    /// transform back to local space, the hit box is the whole frame and does not need recomputing from the borders.
    /// </summary>
    private static SizeF SpriteLocalSize(UndertaleSprite spr, Bitmap frame, float scaleX, float scaleY)
    {
        _ = spr;
        _ = scaleX;
        _ = scaleY;
        return new SizeF(frame.Width, frame.Height);
    }

    private bool SpriteContains(UndertaleRoom.Layer layer, UndertaleRoom.SpriteInstance si, PointF world)
    {
        if (_doc == null) return false;
        var place = RoomRender.SpriteInstancePlacement(_doc.Game, layer, si);
        if (place == null) return false;
        var (frame, spr, _, x, y) = place.Value;
        float sx = Math.Abs(si.ScaleX) < 0.0001f ? 1f : si.ScaleX;
        float sy = Math.Abs(si.ScaleY) < 0.0001f ? 1f : si.ScaleY;
        using var m = new Matrix();
        m.Translate(x, y);
        if (Math.Abs(si.Rotation) > 0.001f) m.Rotate(-si.Rotation);
        m.Scale(sx, sy);
        try { m.Invert(); } catch (InvalidOperationException) { return false; }
        var pts = new[] { world };
        m.TransformPoints(pts);
        var p = pts[0];
        var local = SpriteLocalSize(spr!, frame!, sx, sy);
        return p.X >= -spr!.OriginX && p.X <= -spr.OriginX + local.Width
            && p.Y >= -spr.OriginY && p.Y <= -spr.OriginY + local.Height;
    }

    private void DrawNativeTileMarker(Graphics g)
    {
        var tile = _doc?.SelectedNativeTile;
        if (tile == null || _doc == null || _doc.NativeSelectionCount > 1) return;
        var world = NativeTiles.CellRect(tile.Layer, tile.X, tile.Y);
        var r = ToScreenRect(new RectangleF(world.X, world.Y, world.Width, world.Height));
        using var fill = new SolidBrush(Color.FromArgb(46, Theme.Orange));
        using var pen = new Pen(Theme.Orange, 1.8f);
        g.FillRectangle(fill, r);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        using var f = Theme.Mono(8f);
        TextRenderer.DrawText(g, $"tile {tile.TileId}", f, new Point((int)r.X + 3, (int)r.Y + 2), Theme.Orange);
    }

    private void DrawSpriteMarker(Graphics g)
    {
        var si = _doc?.SelectedSprite;
        var layer = _doc?.SelectedSpriteLayer;
        if (si == null || layer == null || _doc == null) return;
        var place = RoomRender.SpriteInstancePlacement(_doc.Game, layer, si);
        if (place == null) return;
        var (frame, spr, _, x, y) = place.Value;
        float sx = Math.Abs(si.ScaleX) < 0.0001f ? 1f : Math.Abs(si.ScaleX);
        float sy = Math.Abs(si.ScaleY) < 0.0001f ? 1f : Math.Abs(si.ScaleY);
        var local = SpriteLocalSize(spr!, frame!, sx, sy);
        var world = new RectangleF(x - spr!.OriginX, y - spr.OriginY, local.Width * sx, local.Height * sy);
        var r = ToScreenRect(world);
        using var fill = new SolidBrush(Color.FromArgb(40, Theme.Accent));
        using var pen = new Pen(Theme.Accent, 1.8f);
        g.FillRectangle(fill, r);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }

    private void DrawBrushPreview(Graphics g)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null) return;
        bool native = NativeTiles.IsNative(layer);
        if (native ? NativeBrush == null : Brush == null) return;
        var world = IsTileTool ? SnapBrushCell(layer, _lastWorld) : SnapPoint(_lastWorld);
        var size = native ? NativeTileEdit.CellSize(layer) : RoomEdit.TileWorldSize(Brush!);
        var dest = ToScreenRect(new RectangleF(world.X, world.Y, size.Width, size.Height));
        if (native)
        {
            var page = _doc.Game.Page(NativeBrush!.Background?.Texture);
            var src = NativeTiles.SourceRect(NativeBrush.Background, NativeBrush.TileId);
            if (page != null && src.Width > 0 && src.Height > 0)
            {
                int px = src.X, py = src.Y;
                int w = Math.Min(src.Width, page.Width - px), h = Math.Min(src.Height, page.Height - py);
                if (w > 0 && h > 0)
                {
                    var state = g.Save();
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    using var ia = new ImageAttributes();
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = 0.62f });
                    g.DrawImage(page, Rectangle.Round(dest), px, py, w, h, GraphicsUnit.Pixel, ia);
                    g.Restore(state);
                }
            }
        }
        else
        {
            var page = _doc.Game.Page(Brush!.Tpag);
            if (page != null)
            {
                int px = (Brush.Tpag?.SourceX ?? 0) + Brush.SourceX;
                int py = (Brush.Tpag?.SourceY ?? 0) + Brush.SourceY;
                int w = Math.Min((int)Brush.Width, page.Width - px);
                int h = Math.Min((int)Brush.Height, page.Height - py);
                if (w > 0 && h > 0)
                {
                    var state = g.Save();
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    var cm = new ColorMatrix { Matrix33 = 0.62f };
                    using var ia = new ImageAttributes();
                    ia.SetColorMatrix(cm);
                    g.DrawImage(page, Rectangle.Round(dest), px, py, w, h, GraphicsUnit.Pixel, ia);
                    g.Restore(state);
                }
            }
        }
        using var pen = new Pen(Theme.Orange);
        g.DrawRectangle(pen, dest.X, dest.Y, dest.Width, dest.Height);
    }

    private void DrawTileShapePreview(Graphics g)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null) return;
        if (NativeTiles.IsNative(layer) ? NativeBrush == null : Brush == null) return;
        var cellSize = BrushCellSize(layer);
        var cells = ShapeCells(_tileShapeTool, _tileShapeStartCell, _tileShapeEndCell, cellSize);
        if (cells.Count > 6000) return;
        using var fill = new SolidBrush(Color.FromArgb(38, Theme.Orange));
        using var outline = new Pen(Theme.Orange) { DashStyle = DashStyle.Dash };
        foreach (var c in cells)
        {
            var r = ToScreenRect(new RectangleF(c.X, c.Y, cellSize.Width, cellSize.Height));
            g.FillRectangle(fill, r);
            g.DrawRectangle(outline, r.X, r.Y, r.Width, r.Height);
        }
    }

    public UndertaleRoom.Tile? PickTile(PointF world)
    {
        if (_doc?.Room?.Layers == null) return null;
        foreach (var layer in _doc.Room.Layers.OrderBy(l => l.LayerDepth))
        {
            if (!layer.IsVisible || LayerLocked(layer)) continue;
            var list = layer.AssetsData?.LegacyTiles;
            if (list == null) continue;
            for (int i = list.Count - 1; i >= 0; i--)
                if (TileWorldRect(list[i]).Contains(world)) return list[i];
        }
        return null;
    }

    private UndertaleRoom.Layer? TileTargetLayer()
    {
        if (_doc?.Room == null) return null;
        if (NativeBrush != null)
        {
            if (TargetLayer != null && NativeTiles.IsNative(TargetLayer)) return TargetLayer;
            return _doc.Room.Layers.OrderBy(l => l.LayerDepth).FirstOrDefault(NativeTiles.IsNative);
        }
        if (TargetLayer != null &&
            (TargetLayer.AssetsData?.LegacyTiles != null || NativeTiles.IsNative(TargetLayer)))
            return TargetLayer;
        return RoomEdit.TilesLayer(_doc.Room)
            ?? _doc.Room.Layers.OrderBy(l => l.LayerDepth).FirstOrDefault(NativeTiles.IsNative);
    }

    private bool EnsureTileBrush(PointF world)
    {
        if (NativeBrush != null || Brush != null) return true;
        PickTileAsBrush(world);
        if (NativeBrush != null || Brush != null) return true;
        Hint?.Invoke("Select a tile in the \"Tile brush\" panel on the right, or hold Alt / middle-click the canvas to pick one");
        return false;
    }

    /// <summary>Top-left world pixel of the cell under the cursor. Native cells are converted from
    /// grid index back to the same pixel-cell convention the legacy tools use.</summary>
    private Point SnapBrushCell(UndertaleRoom.Layer layer, PointF world)
    {
        if (!NativeTiles.IsNative(layer))
            return Brush != null ? RoomEdit.SnapToTileCell(Brush, world) : new Point((int)MathF.Round(world.X), (int)MathF.Round(world.Y));
        var (w, h) = NativeTiles.CellSize(layer);
        int cx = (int)Math.Floor((world.X - layer.XOffset) / w);
        int cy = (int)Math.Floor((world.Y - layer.YOffset) / h);
        return new Point((int)MathF.Round(layer.XOffset) + cx * w, (int)MathF.Round(layer.YOffset) + cy * h);
    }

    /// <summary>Pixel top-left cells (legacy convention) -> native grid cells.</summary>
    private static List<Point> NativeCells(UndertaleRoom.Layer layer, IEnumerable<Point> pixels)
    {
        var (w, h) = NativeTiles.CellSize(layer);
        int ox = (int)MathF.Round(layer.XOffset);
        int oy = (int)MathF.Round(layer.YOffset);
        var cells = new List<Point>();
        foreach (var p in pixels)
            cells.Add(new Point((int)Math.Floor((p.X - ox) / (double)w), (int)Math.Floor((p.Y - oy) / (double)h)));
        return cells;
    }

    private SizeF BrushCellSize(UndertaleRoom.Layer layer)
    {
        if (NativeTiles.IsNative(layer)) return NativeTileEdit.CellSize(layer);
        if (Brush != null) return RoomEdit.TileWorldSize(Brush);
        return new SizeF(8f, 8f);
    }

    /// <summary>Commits a batch of cells to the room (paint or erase); on any change, refreshes the render and adds to this stroke's count.</summary>
    private void CommitTileCells(UndertaleRoom.Layer layer, IReadOnlyList<Point> cells)
    {
        if (_doc?.Room == null) return;
        // P1-1: locked layers refuse the stroke. The undo entry the caller already pushed is dropped at the end of the stroke because "this stroke changed nothing".
        if (LayerLocked(layer))
        {
            Hint?.Invoke($"Layer \"{GameData.Name(layer.LayerName)}\" is locked; cannot paint tiles here");
            return;
        }
        int changed;
        // Task 18: the callers of this method hand in the pixel top-left cells the tools work in (brush drag, shape
        // tools). The native tile grid and the autotile rules index cells, so the stroke's cells are converted once,
        // here, and the converted list is what both the cell edit and the autotile pass receive.
        IReadOnlyList<Point> layerCells;
        if (NativeTiles.IsNative(layer))
        {
            if (NativeBrush == null) return;
            var nativeCells = NativeCells(layer, cells);
            layerCells = nativeCells;
            changed = _tileErase
                ? NativeTileEdit.EraseCells(layer, nativeCells)
                : NativeTileEdit.PaintCells(layer, NativeBrush, nativeCells);
        }
        else
        {
            if (Brush == null) return;
            // Legacy tile layers have no grid: their cell unit is the pixel cell, and the rule engine ignores them.
            layerCells = cells;
            changed = _tileErase
                ? RoomEdit.EraseTileCells(layer, cells)
                : RoomEdit.PaintTileCells(_doc.Game.Data, layer, Brush, cells);
        }
        if (changed <= 0) return;
        _tileStrokeChanged += changed;

        // P0-6a autotiling: only "painting" on native tiles fills cells (erasing does not),
        // sharing the stroke's undo entry (PushUndo happens in BeginTilePaint / CommitTileShape).
        int autoFixed = ApplyAutoTile(layer, layerCells);
        if (autoFixed > 0) _tileStrokeChanged += autoFixed;

        _doc.MarkDirty(_doc.RoomName());
        RefreshRoom();
        Edited?.Invoke();
        string message = _tileErase ? $"Erased {changed} tiles" : $"Painted {changed} tiles";
        if (autoFixed > 0) message += $"; autotile: fixed {autoFixed} cells by rule";
        // P1-8: the final count of a stroke is only known when it ends, so the description of the top undo entry is rewritten.
        _doc.UpdateLastUndoDescription(
            (_tileErase ? "Erase " : "Place ") + _tileStrokeChanged + " tiles" +
            (autoFixed > 0 ? $" (autotile filled {autoFixed} cells)" : string.Empty));
        Hint?.Invoke(message);
    }

    /// <summary>Test seam: drives the real paint/erase + autotile path with the same pixel-cell input the tools produce.</summary>
    internal void CommitTileCellsForTest(UndertaleRoom.Layer layer, IReadOnlyList<Point> cells) => CommitTileCells(layer, cells);

    /// <summary>Test seam: the pixel top-left of the cell under a world point (same conversion the brush uses).</summary>
    internal Point SnapBrushCellForTest(UndertaleRoom.Layer layer, PointF world) => SnapBrushCell(layer, world);

    /// <summary>Test seam: the real bucket path (flood fill + the ChangedCells diff fed to autotile).</summary>
    internal void BeginTileFillForTest(PointF world, bool erase) => BeginTileFill(world, erase);

    /// <summary>Test seam: the erase flag a right-button stroke sets, so tests can drive the erase branch.</summary>
    internal bool TileEraseForTest { get => _tileErase; set => _tileErase = value; }

    internal void BeginTileShapeForTest(PointF world, bool erase) => BeginTileShape(world, erase);

    internal void CommitTileShapeForTest() => CommitTileShape();

    /// <summary>Test seam: the tool captured when the shape gesture started (a tool switch mid-drag must not change the commit).</summary>
    internal EditorTool TileShapeToolForTest => _tileShapeTool;

    // Task 28 test seams: the real button plumbing, so "a second button during a gesture" can be replayed headlessly.
    // OnMouseMove is deliberately not exposed: its capture-lost guard ends any gesture on the first button-less move,
    // which is exactly what a synthetic move looks like. Tile drags are driven through MoveTilesDrag instead.
    internal void MouseDownForTest(Point screen, MouseButtons button) =>
        OnMouseDown(new MouseEventArgs(button, 1, screen.X, screen.Y, 0));

    internal void MouseUpForTest(Point screen, MouseButtons button) =>
        OnMouseUp(new MouseEventArgs(button, 1, screen.X, screen.Y, 0));

    internal void DragTilesForTest(PointF world, Point screen) => MoveTilesDrag(world, screen);

    internal bool DraggingForTest => _drag != DragMode.None;
    internal void LostFocusForTest() => OnLostFocus(EventArgs.Empty);

    /// <summary>Tile tools: button-down starts one continuous paint stroke (right button = continuous erase).</summary>
    private void BeginTilePaint(PointF world, bool erase)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null)
        {
            Hint?.Invoke("The current room has no tile layer; cannot paint tiles");
            return;
        }
        // P1-1: all three tile stroke paths (brush / shape / bucket) refuse locked layers.
        if (LayerLocked(layer))
        {
            Hint?.Invoke($"Layer \"{GameData.Name(layer.LayerName)}\" is locked; cannot paint tiles");
            return;
        }
        bool native = NativeTiles.IsNative(layer);
        if (native ? NativeBrush == null : Brush == null)
        {
            PickTileAsBrush(world);
            if (native ? NativeBrush == null : Brush == null)
            {
                Hint?.Invoke(native
                    ? "A native tile layer needs a tile from the native tileset in the \"Tile palette\" (or Alt-click an existing native tile)"
                    : "Select a tile in the \"Tile brush\" panel on the right, or hold Alt and click the canvas to pick one");
                return;
            }
        }
        _tileErase = erase;
        _tileLastCell = SnapBrushCell(layer, world);
        _tileStrokeChanged = 0;
        _doc.PushUndo(_tileErase ? "Erase tiles" : "Place tiles");
        CommitTileCells(layer, new[] { _tileLastCell.Value });
        _drag = DragMode.TilePaint;
        Invalidate();
    }

    /// <summary>Continuous dragging: fills cells from the previous cell to the current one with Bresenham, so even fast drags do not skip.</summary>
    private void TilePaintDrag(PointF world)
    {
        if (_doc?.Room == null || _tileLastCell == null) return;
        var layer = TileTargetLayer();
        if (layer == null) return;
        var cell = SnapBrushCell(layer, world);
        if (cell == _tileLastCell.Value) return;
        var cells = TileLineCells(layer, _tileLastCell.Value, cell);
        _tileLastCell = cell;
        CommitTileCells(layer, cells);
        Invalidate();
    }

    /// <summary>Rectangle/line tools: button-down records the start, dragging previews live, button-up commits once (one undo).</summary>
    private void BeginTileShape(PointF world, bool erase)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null)
        {
            Hint?.Invoke("The current room has no tile layer; cannot paint tiles");
            return;
        }
        // P1-1: all three tile stroke paths (brush / shape / bucket) refuse locked layers.
        if (LayerLocked(layer))
        {
            Hint?.Invoke($"Layer \"{GameData.Name(layer.LayerName)}\" is locked; cannot paint tiles");
            return;
        }
        bool native = NativeTiles.IsNative(layer);
        if (native ? NativeBrush == null : Brush == null)
        {
            PickTileAsBrush(world);
            if (native ? NativeBrush == null : Brush == null)
            {
                Hint?.Invoke(native
                    ? "A native tile layer needs a tile from the native tileset in the \"Tile palette\" (or Alt-click an existing native tile)"
                    : "Select a tile in the \"Tile brush\" panel on the right, or hold Alt and click the canvas to pick one");
                return;
            }
        }
        _tileErase = erase;
        _tileShapeTool = Tool;
        _tileShapeStartCell = SnapBrushCell(layer, world);
        _tileShapeEndCell = _tileShapeStartCell;
        _tileStrokeChanged = 0;
        _drag = DragMode.TileShape;
        Invalidate();
    }

    /// <summary>
    /// Cell set of a rectangle/line/circle/ellipse (the four tools share one commit and preview path). Cell coordinates of native layers
    /// are relative to the layer offset, while RoomEdit's pure functions take the modulo of the world origin; here both points are zeroed and then restored,
    /// otherwise lines come out shifted on native layers with a non-zero XOffset/YOffset.
    /// </summary>
    private List<Point> ShapeCells(EditorTool tool, Point start, Point end, SizeF cell)
    {
        var layer = TileTargetLayer();
        if (layer != null && NativeTiles.IsNative(layer))
        {
            int ox = (int)MathF.Round(layer.XOffset), oy = (int)MathF.Round(layer.YOffset);
            var a = new Point(start.X - ox, start.Y - oy);
            var b = new Point(end.X - ox, end.Y - oy);
            var cells = tool switch
            {
                EditorTool.TileRect => RoomEdit.TileCellRect(a, b, cell),
                EditorTool.TileCircle => RoomEdit.TileCellCircle(a, b, cell),
                EditorTool.TileEllipse => RoomEdit.TileCellEllipse(a, b, cell),
                _ => RoomEdit.TileCellLine(a, b, cell),
            };
            return cells.Select(p => new Point(p.X + ox, p.Y + oy)).ToList();
        }
        return tool switch
        {
            EditorTool.TileRect => RoomEdit.TileCellRect(start, end, cell),
            EditorTool.TileCircle => RoomEdit.TileCellCircle(start, end, cell),
            EditorTool.TileEllipse => RoomEdit.TileCellEllipse(start, end, cell),
            _ => RoomEdit.TileCellLine(start, end, cell),
        };
    }

    /// <summary>Drag fill: same for native layers, zero the pixel points relative to the layer origin first.</summary>
    private List<Point> TileLineCells(UndertaleRoom.Layer layer, Point a, Point b)
    {
        var size = BrushCellSize(layer);
        if (!NativeTiles.IsNative(layer)) return RoomEdit.TileCellLine(a, b, size);
        int ox = (int)MathF.Round(layer.XOffset), oy = (int)MathF.Round(layer.YOffset);
        return RoomEdit.TileCellLine(new Point(a.X - ox, a.Y - oy), new Point(b.X - ox, b.Y - oy), size)
            .Select(p => new Point(p.X + ox, p.Y + oy)).ToList();
    }

    private void CommitTileShape()
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null) return;
        if (NativeTiles.IsNative(layer) ? NativeBrush == null : Brush == null) return;
        var cellSize = BrushCellSize(layer);
        var cells = ShapeCells(_tileShapeTool, _tileShapeStartCell, _tileShapeEndCell, cellSize);
        _doc.PushUndo(_tileErase ? "Erase tiles" : "Place tiles");
        _tileStrokeChanged = 0;
        CommitTileCells(layer, cells);
        if (_tileStrokeChanged == 0) _doc.DiscardLastUndo();
    }

    /// <summary>Bucket: left button replaces the connected region, right button erases the whole region.</summary>
    private void BeginTileFill(PointF world, bool erase)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null)
        {
            Hint?.Invoke("The current room has no tile layer; cannot paint tiles");
            return;
        }
        // P1-1: all three tile stroke paths (brush / shape / bucket) refuse locked layers.
        if (LayerLocked(layer))
        {
            Hint?.Invoke($"Layer \"{GameData.Name(layer.LayerName)}\" is locked; cannot paint tiles");
            return;
        }
        // Task 22: do not inherit the erase flag of a previous right-button stroke. ApplyAutoTile bails out whenever
        // _tileErase is set, so "erase a cell, then bucket-fill" silently skipped neighbour autotiling. The flag is scoped to
        // this fill: every exit restores the previous value, so a right-button fill never turns a later left-button stroke into an erase.
        bool prevErase = _tileErase;
        _tileErase = erase;
        bool native = NativeTiles.IsNative(layer);
        int changed;
        uint[][]? beforeRows = null;
        if (native)
        {
            if (!NativeTileEdit.SnapCell(layer, world, out var origin))
            {
                Hint?.Invoke("The cursor is outside the native tile layer");
                _tileErase = prevErase;
                return;
            }
            if (!erase && NativeBrush == null)
            {
                PickTileAsBrush(world);
                if (NativeBrush == null)
                {
                    Hint?.Invoke("A native tile layer needs a tile from the native tileset in the \"Tile palette\" (or Alt-click an existing native tile)");
                    _tileErase = prevErase;
                    return;
                }
            }
            _doc.PushUndo(erase ? "Erase all tiles" : "Replace all tiles");
            // A bucket fill can change a large area at once: autotiling needs "every cell filled by this operation" as BFS seeds,
            // so a cell snapshot is taken before filling and diffed afterwards (cheaper than re-running the flood, and no drift from the actual changes).
            if (!erase) beforeRows = CloneTileRows(layer);
            changed = erase
                ? NativeTileEdit.FloodErase(layer, origin)
                : NativeTileEdit.FloodFill(layer, NativeBrush!, origin);
        }
        else
        {
            if (!EnsureTileBrush(world)) return;
            _doc.PushUndo(erase ? "Erase all tiles" : "Replace all tiles");
            changed = erase
                ? RoomEdit.FloodEraseTiles(_doc.Room, layer, world)
                : RoomEdit.FloodFillTiles(_doc.Game.Data, _doc.Room, layer, Brush!, world);
        }
        if (changed <= 0)
        {
            _doc.DiscardLastUndo();
            Hint?.Invoke("No connected region to fill here");
            _tileErase = prevErase;
            return;
        }
        int autoFixed = 0;
        if (!erase && beforeRows != null && changed > 0)
        {
            // ChangedCells walks layer.TilesData.TileData by x/y index, so the diff is already in the grid-cell unit the
            // rules expect (the stroke paths convert through NativeCells for the same reason).
            autoFixed = ApplyAutoTile(layer, ChangedCells(layer, beforeRows));
        }
        _doc.MarkDirty(_doc.RoomName());
        RefreshRoom();
        Edited?.Invoke();
        _doc.UpdateLastUndoDescription((erase ? "Erase all " : "Replace all ") + changed + " tiles" +
                                        (autoFixed > 0 ? $" (autotile filled {autoFixed} cells)" : string.Empty));
        Hint?.Invoke(erase
            ? $"Erased all {changed} tiles"
            : autoFixed > 0
                ? $"Replaced all {changed} tiles; autotile: fixed {autoFixed} cells by rule"
                : $"Replaced all {changed} tiles");
        _tileErase = prevErase;
        Invalidate();
    }

    private void PickTileAsBrush(PointF world)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer != null && !LayerLocked(layer) && NativeTiles.IsNative(layer) &&
            NativeTiles.CellAt(layer, world, out int nx, out int ny) &&
            NativeTiles.TileId(NativeTiles.Get(layer, nx, ny)) != 0)
        {
            var cell = new NativeTileRef(layer, nx, ny);
            var picked = NativeTileBrush.FromTile(cell);
            NativeBrush = picked;
            Brush = null;
            _doc.SelectNativeTile(cell);
            Hint?.Invoke($"Picked native tile id={cell.TileId} flags={cell.Flags} ({picked.CellSize.W}×{picked.CellSize.H})");
            // Make the palette frame the same cell (P1-15); nobody subscribes while the palette is closed, so it is a pure no-op.
            NativeBrushPicked?.Invoke(picked);
            Invalidate();
            return;
        }
        var tile = PickTile(world);
        if (tile == null)
        {
            Hint?.Invoke("No tile to pick here");
            return;
        }
        Brush = tile;
        NativeBrush = null;
        _doc.SelectTile(tile);
        Hint?.Invoke($"Picked tile {GameData.Name(tile.SpriteDefinition?.Name)} ({tile.Width}×{tile.Height})");
        Invalidate();
    }

    // -------------------------------------------------------- tile selection

    private void BeginTileSelect(bool erase)
    {
        if (_doc?.Room == null) return;
        var layer = TileTargetLayer();
        if (layer == null)
        {
            Hint?.Invoke("The current room has no tile layer; cannot select tiles");
            return;
        }
        // P1-1: tiles on locked layers cannot be selected/deleted/dragged either (selection is the entry point of move/delete).
        if (LayerLocked(layer))
        {
            Hint?.Invoke($"Layer \"{GameData.Name(layer.LayerName)}\" is locked; cannot select tiles");
            return;
        }
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        if (NativeTiles.IsNative(layer))
        {
            bool inGrid = NativeTiles.CellAt(layer, _dragStartWorld, out int nx, out int ny);
            var native = inGrid ? new NativeTileRef(layer, nx, ny) : null;
            if (erase)
            {
                if (native == null || native.Value == 0) return;
                _doc.PushUndo("Delete native tile");
                if (!NativeTiles.Set(layer, nx, ny, 0)) { _doc.DiscardLastUndo(); return; }
                _doc.SelectNativeTile(null);
                _doc.MarkDirty(_doc.RoomName());
                RefreshRoom();
                Edited?.Invoke();
                Hint?.Invoke("Deleted 1 native tile");
                Invalidate();
                return;
            }
            if (shift && native != null && native.Value != 0)
            {
                _doc.ToggleNativeSelection(native);
                Hint?.Invoke($"Toggled native tile {native.TileId}@ {nx},{ny} ({_doc.NativeSelectionCount} selected)");
                Invalidate();
                return;
            }
            _tileRubberStartWorld = _dragStartWorld;
            _tileRubberEndWorld = _dragStartWorld;
            _drag = DragMode.TileRubber;
            Hint?.Invoke("Drag to select a native tile region (Shift to add)");
            Invalidate();
            return;
        }
        var hit = RoomEdit.TileAtPoint(layer, _dragStartWorld);
        if (erase)
        {
            if (hit == null) return;
            _doc.PushUndo("Delete tile");
            int n = RoomEdit.RemoveTiles(layer, new[] { hit });
            if (n == 0) { _doc.DiscardLastUndo(); return; }
            _doc.MarkDirty(_doc.RoomName());
            RefreshRoom();
            Edited?.Invoke();
            Hint?.Invoke("Deleted 1 tile");
            Invalidate();
            return;
        }
        if (hit != null && shift)
        {
            _doc.ToggleTileSelection(hit);
            Invalidate();
            return;
        }
        if (hit != null)
        {
            if (!_doc.IsTileSelected(hit)) _doc.SetTileSelection(new[] { hit }, false);
            _tileMoveOrig = _doc.TileSelection.Select(t => (t, t.X, t.Y)).ToList();
            _tileMoveMoved = false;
            _tileMoveUndoPushed = false;
            _drag = DragMode.MoveTiles;
            Invalidate();
            return;
        }
        _doc.ClearTileSelection();
        _tileRubberStartWorld = _dragStartWorld;
        _tileRubberEndWorld = _dragStartWorld;
        _drag = DragMode.TileRubber;
        Invalidate();
    }

    private void CommitTileRubber()
    {
        var layer = TileTargetLayer();
        if (_doc?.Room == null || layer == null) return;
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        if (NativeTiles.IsNative(layer))
        {
            var refs = NativeTileEdit.CellsInRect(layer, Normalize(_tileRubberStartWorld, _tileRubberEndWorld))
                .Where(c => NativeTiles.TileId(NativeTiles.Get(layer, c.X, c.Y)) != 0)
                .Select(c => new NativeTileRef(layer, c.X, c.Y));
            _doc.SetNativeSelection(refs, shift);
            Hint?.Invoke($"Selected {_doc.NativeSelectionCount} native tiles");
            Invalidate();
            return;
        }
        var hits = RoomEdit.TilesInRect(layer, Normalize(_tileRubberStartWorld, _tileRubberEndWorld));
        _doc.SetTileSelection(hits, shift);
        Hint?.Invoke($"Selected {_doc.TileSelectionCount} tiles");
        Invalidate();
    }

    private void MoveTilesDrag(PointF world, Point screen)
    {
        if (_doc == null || _tileMoveOrig.Count == 0) return;
        // Same dead zone as MoveDrag: a 1px flick must not shift tiles and must not push an undo entry.
        if (!_dragStarted)
        {
            if (!MovedPastDeadZone(screen)) return;
            _dragStarted = true;
        }
        int dx = (int)MathF.Round(world.X - _dragStartWorld.X);
        int dy = (int)MathF.Round(world.Y - _dragStartWorld.Y);
        if (SnapGrid)
        {
            var cell = RoomEdit.TileWorldSize(_tileMoveOrig[0].Tile);
            int cw = Math.Max(1, (int)MathF.Round(cell.Width));
            int ch = Math.Max(1, (int)MathF.Round(cell.Height));
            int nx = (int)MathF.Round((_tileMoveOrig[0].X + dx) / (float)cw) * cw;
            int ny = (int)MathF.Round((_tileMoveOrig[0].Y + dy) / (float)ch) * ch;
            dx = nx - _tileMoveOrig[0].X;
            dy = ny - _tileMoveOrig[0].Y;
        }
        if (dx == 0 && dy == 0) return;
        if (!_tileMoveUndoPushed) { _doc.PushUndo($"Move {_tileMoveOrig.Count} tiles"); _tileMoveUndoPushed = true; }
        _tileMoveMoved = true;
        foreach (var (tile, ox, oy) in _tileMoveOrig)
        {
            tile.X = ox + dx;
            tile.Y = oy + dy;
        }
        Hint?.Invoke($"Move tiles {dx:+#;-#;0} {dy:+#;-#;0}");
        Invalidate();
    }

    private void DrawTileSelection(Graphics g)
    {
        if (_doc == null) return;
        var tiles = _doc.TileSelection;
        if (tiles.Count == 0) return;
        using var fill = new SolidBrush(Color.FromArgb(46, Theme.Accent));
        using var pen = new Pen(Theme.Accent, 1.4f);
        foreach (var t in tiles)
        {
            var r = ToScreenRect(TileWorldRect(t));
            g.FillRectangle(fill, r);
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    private void DrawTileHover(Graphics g)
    {
        if (_doc?.Room == null || Tool != EditorTool.TileSelect || _drag != DragMode.None) return;
        var layer = TileTargetLayer();
        if (layer == null) return;
        if (NativeTiles.IsNative(layer))
        {
            if (!NativeTiles.CellAt(layer, _lastWorld, out int cx, out int cy)) return;
            if (_doc.NativeSelectionCount > 0 && _doc.NativeSelection.Any(t => t.Layer == layer && t.X == cx && t.Y == cy)) return;
            var cellRect = ToScreenRect(NativeTiles.CellRect(layer, cx, cy));
            using var cellPen = new Pen(Color.FromArgb(170, Theme.Text)) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(cellPen, cellRect.X, cellRect.Y, cellRect.Width, cellRect.Height);
            return;
        }
        var hit = RoomEdit.TileAtPoint(layer, _lastWorld);
        if (hit == null || _doc.IsTileSelected(hit)) return;
        var r = ToScreenRect(TileWorldRect(hit));
        using var pen = new Pen(Color.FromArgb(170, Theme.Text)) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }

    private void DrawNativeSelection(Graphics g)
    {
        if (_doc == null || _doc.NativeSelectionCount == 0) return;
        using var fill = new SolidBrush(Color.FromArgb(56, Theme.Accent));
        using var pen = new Pen(Theme.Accent, 1.4f);
        foreach (var t in _doc.NativeSelection)
        {
            var world = NativeTiles.CellRect(t.Layer, t.X, t.Y);
            var r = ToScreenRect(new RectangleF(world.X, world.Y, world.Width, world.Height));
            g.FillRectangle(fill, r);
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        }
    }

    private void DrawTileRubber(Graphics g)
    {
        var a = WorldToScreen(_tileRubberStartWorld);
        var b = WorldToScreen(_tileRubberEndWorld);
        var r = new RectangleF(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        using var fill = new SolidBrush(Theme.SelFill);
        using var pen = new Pen(Theme.Accent) { DashStyle = DashStyle.Dash };
        g.FillRectangle(fill, r);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }

    // ---------------------------------------------------------------- helpers

    private RectangleF ToScreenRect(RectangleF world)
    {
        var tl = WorldToScreen(new PointF(world.X, world.Y));
        return new RectangleF(tl.X, tl.Y, world.Width * _zoom, world.Height * _zoom);
    }

    private PointF SnapPoint(PointF world)
    {
        if (!SnapGrid) return world;
        return new PointF(MathF.Round(world.X / GridSize) * GridSize, MathF.Round(world.Y / GridSize) * GridSize);
    }

    private static RectangleF Normalize(PointF a, PointF b)
        => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));

    // ------------------------------------------------------------------ input

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        base.OnMouseDown(e);
        // Task 28 (D5): a gesture owns the mouse until its own button is released. A second button pressed in the middle
        // of a gesture used to fall through to the TileSelect branch, delete a tile and push a second undo entry; the
        // tile gesture's button-up then discarded the wrong entry (leaving the deletion un-undoable) or stacked two
        // entries for one gesture. Ignore every press while a gesture is already running.
        if (_drag != DragMode.None || _placeTracker.Active) return;
        if (_doc?.Room == null) return;
        if (e.Button != MouseButtons.Right) _menuPending = false;
        _dragStartScreen = e.Location;
        _dragStartWorld = ScreenToWorld(e.Location);
        _lastWorld = _dragStartWorld;
        _dragStarted = false;   // every press starts inside the dead zone (see MovedPastDeadZone)
        _clickHits = null;   // The hit stack from the previous click is voided (the select tool refills it in StartSelect)
        // On middle-button down, remember the instance under the cursor: if it barely moved on button-up, clone it (a drag still pans as before).
        _middlePick = e.Button == MouseButtons.Middle ? Pick(_dragStartWorld) : null;
        // Shift+double-click (P0-7): select all instances of the same kind under the cursor. It must be handled before the single-click/drag and pan branches below,
        // otherwise the second click would count as a new "select and prepare to drag"; a double-click without Shift behaves exactly as before.
        if (e.Button == MouseButtons.Left && e.Clicks >= 2 && Tool == EditorTool.Select &&
            (ModifierKeys & Keys.Shift) != 0)
        {
            SelectSimilarUnderCursor();
            return;
        }

        // P1-15: with a tile tool, the middle button = eyedropper (take that cell's tile as the brush). It must come before the pan branch below,
        // otherwise the middle button is eaten by Pan; with other tools the middle button is still "pan, and clone if it did not move" (P0-4/P0-9).
        if (e.Button == MouseButtons.Middle && IsTileTool)
        {
            _middlePick = null;   // With a tile tool the middle button does not clone entities; clear it so the button-up does not take the clone branch
            PickTileAsBrush(_dragStartWorld);
            return;
        }
        bool panStart = e.Button == MouseButtons.Middle ||
                        (e.Button == MouseButtons.Left && (SpaceHeld || Tool == EditorTool.Pan));
        if (panStart)
        {
            _drag = DragMode.Pan;
            _panStartOffset = _offset;
            Cursor = Cursors.SizeAll;
            return;
        }
        if (Tool == EditorTool.TileSelect)
        {
            BeginTileSelect(e.Button == MouseButtons.Right);
            return;
        }
        if (IsTileTool)
        {
            if (e.Button == MouseButtons.Right)
            {
                switch (Tool)
                {
                    case EditorTool.Tile: BeginTilePaint(_dragStartWorld, true); break;
                    case EditorTool.TileFill: BeginTileFill(_dragStartWorld, true); break;
                    default: BeginTileShape(_dragStartWorld, true); break;
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if ((ModifierKeys & Keys.Alt) != 0) PickTileAsBrush(_dragStartWorld);
            else
            {
                switch (Tool)
                {
                    case EditorTool.Tile: BeginTilePaint(_dragStartWorld, false); break;
                    case EditorTool.TileFill: BeginTileFill(_dragStartWorld, false); break;
                    default: BeginTileShape(_dragStartWorld, false); break;
                }
            }
            return;
        }
        // The tile tools' right button (erase / reverse paint) is handled above; this covers all remaining entity tools:
        // right button = open the property menu for the entity under the cursor, not for the entity that "happened to be selected".
        if (e.Button == MouseButtons.Right)
        {
            var hitRight = Pick(_dragStartWorld);
            // Only change the selection when an unselected entity is hit; an already selected one (including a member of a multi-selection) stays put, and the menu target is locked to the right-click separately.
            if (hitRight != null && _doc != null && !_doc.IsSelected(hitRight)) _doc.SelectOnly(hitRight);
            else if (hitRight == null) HintLockedInstanceAt(_dragStartWorld);
            // Empty space no longer clears the selection: clearing it would let later menu actions land elsewhere, and it would contradict "right-clicking empty space is not deselecting".
            Invalidate();
            _menuPending = true;
            _menuPendingHit = hitRight;
            _menuPendingScreen = PointToScreen(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        switch (Tool)
        {
            case EditorTool.Select:
                StartSelect();
                break;
            case EditorTool.Place:
                // P0-9: on button-down place this one under the cursor and start recording the cells this drag has already placed;
                // then place one more each time the mouse enters a new cell (dragging back and forth over the same cell does not place again).
                // Only record on success: a failure notice (no object selected / no layer) must not mark cells as "already placed".
                _placeTracker.Begin();
                if (PlaceAt(_dragStartWorld)) RecordPlacedCell(_dragStartWorld);
                break;
            case EditorTool.Erase:
                EraseAt(_dragStartWorld);
                break;
        }
    }

    private void StartSelect()
    {
        // P0-9: the whole hit stack + the selection before pressing, for the overlap cycling on button-up. The selection snapshot must be taken before the selection changes below.
        _clickHits = RoomGeometry.PickAll(_doc?.Room, _dragStartWorld, ShowHelpers, LayerLocked);
        // P2-2: with the category filter on, entities that are not visible must not be clickable/draggable either.
        if (_categoryFilter != null) _clickHits = _clickHits.Where(CategoryVisible).ToList();
        _clickPrevSelection = _doc != null ? new List<UndertaleRoom.GameObject>(_doc.Selection) : new();
        var hit = _clickHits.Count > 0 ? _clickHits[0] : null;
        var native = PickNativeTile(_dragStartWorld);
        var sprite = PickSprite(_dragStartWorld);
        int instDepth = hit != null && _doc?.Room != null
            ? RoomEdit.LayerOf(_doc.Room, hit)?.LayerDepth ?? int.MaxValue : int.MaxValue;
        int nativeDepth = native?.Layer.LayerDepth ?? int.MaxValue;
        int spriteDepth = sprite?.Layer.LayerDepth ?? int.MaxValue;
        int top = Math.Min(instDepth, Math.Min(nativeDepth, spriteDepth));
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        if (native != null && nativeDepth == top)
        {
            _doc!.SelectNativeTile(native);
            Hint?.Invoke($"Native tile {native.TileId} (flags {native.Flags}) at {GameData.Name(native.Layer.LayerName)} [{native.X},{native.Y}]");
            Invalidate();
            return;
        }
        if (sprite != null && spriteDepth == top)
        {
            _doc!.SelectSprite(sprite.Value.Layer, sprite.Value.Sprite);
            Hint?.Invoke($"Sprite instance {GameData.Name(RoomRender.ResolveSprite(_doc.Game, sprite.Value.Sprite)?.Name)} at {GameData.Name(sprite.Value.Layer.LayerName)}");
            Invalidate();
            return;
        }
        if (hit != null)
        {
            if (_clickHits.Count > 1 && !shift)
                Hint?.Invoke($"{_clickHits.Count} overlapping entities: {EntityLabel(hit)} (click again to cycle to the next one)");
            if (shift) _doc!.ToggleSelection(hit);
            else if (!_doc!.IsSelected(hit)) _doc.SelectOnly(hit);
            if (_doc.IsSelected(hit))
            {
                _drag = DragMode.MoveInstances;
                // P1-1: the drag snapshot excludes instances on locked layers - locked layers must not be dragged, nor draw a move ghost.
                _dragOrig = _doc.Selection
                    .Where(i =>
                    {
                        var owner = RoomEdit.LayerOf(_doc.Room!, i);
                        return owner == null || !LayerLocked(owner);
                    })
                    .Select(i => (i, i.X, i.Y))
                    .ToList();
                _dragMoved = false;
                _dragUndoPushed = false;
            }
        }
        else
        {
            // Blank space (or only entities on locked layers): give a hint line, then enter rubber-band selection.
            HintLockedInstanceAt(_dragStartWorld);
            if (!shift) _doc!.ClearSelection();
            _drag = DragMode.Rubber;
            _rubberEndWorld = _dragStartWorld;
        }
        Invalidate();
    }

    /// <summary>Instance under the cursor (shares RoomGeometry.PickInstance with the right-click menu, so "menu target == the entity you see").</summary>
    public UndertaleRoom.GameObject? Pick(PointF world)
    {
        if (_doc?.Room == null) return null;
        if (_categoryFilter == null)
            return RoomGeometry.PickInstance(_doc.Room, world, ShowHelpers, LayerLocked);
        return RoomGeometry.PickAll(_doc.Room, world, ShowHelpers, LayerLocked).FirstOrDefault(CategoryVisible);
    }

    /// <summary>
    /// P1-1: when only entities on locked layers are under the cursor, give the status bar a hint line (returns true = really blocked by a locked layer).
    /// The reverse lookup uses the unfiltered PickAll - otherwise "clicking a locked layer does nothing" looks like a failed hit and the user keeps clicking.
    /// </summary>
    private bool HintLockedInstanceAt(PointF world)
    {
        var room = _doc?.Room;
        if (room == null) return false;
        var hits = RoomGeometry.PickAll(room, world, ShowHelpers, null);
        if (hits.Count == 0) return false;
        foreach (var inst in hits)
        {
            var layer = RoomEdit.LayerOf(room, inst);
            if (layer == null || !LayerLocked(layer)) return false;   // There is an unlocked hit -> not blocked
        }
        var lockedLayer = RoomEdit.LayerOf(room, hits[0]);
        Hint?.Invoke(lockedLayer == null
            ? "This layer is locked: cannot select / drag entities here"
            : $"Layer \"{GameData.Name(lockedLayer.LayerName)}\" is locked: cannot select / drag entities here (click the lock icon in the layer list on the left to unlock)");
        return true;
    }

    /// <summary>
    /// Shift+double-click to select the same kind (P0-7): selects all instances (across layers) under the cursor with the same ObjectDefinition in one go.
    /// On empty space, or when the instance has no object definition, the selection is left alone (returns false) and the caller decides whether to run the original logic.
    /// </summary>
    public bool SelectSimilarUnderCursor()
    {
        var hit = Pick(_dragStartWorld);
        if (hit == null || _doc?.Room == null) return false;
        var same = RoomEdit.SameObjectInstances(_doc.Room, hit);
        if (same.Count == 0) return false;
        _doc.SelectMany(same, false);
        var name = hit.ObjectDefinition?.Name?.Content is { Length: > 0 } n ? n : "(no object)";
        Hint?.Invoke($"Selected {same.Count} × {name} (similar)");
        Invalidate();
        return true;
    }

    /// <summary>Displacement from button-down to button-up < 3px (shared by middle-click cloning and the "pure click" test).</summary>
    private bool ClickNotMoved(Point up) => !MovedPastDeadZone(up);

    /// <summary>
    /// True once the pointer left the 3px dead zone around the button-down point. A move that never gets here is treated as a
    /// click by every gesture (moving instances / moving tiles / middle-click cloning), so jitter cannot push an undo entry.
    /// </summary>
    private bool MovedPastDeadZone(Point screen) => MovedPastDeadZone(_dragStartScreen, screen);

    /// <summary>Test seam: the same 3px dead zone a real press-and-release uses (pure, no instance state).</summary>
    internal static bool MovedPastDeadZone(Point from, Point to)
    {
        int dx = to.X - from.X;
        int dy = to.Y - from.Y;
        return dx * dx + dy * dy >= 9;
    }

    /// <summary>Instance identifier for the status bar: "object name #InstanceID" (same reading as the right-click menu's "Target:").</summary>
    private static string EntityLabel(UndertaleRoom.GameObject inst)
    {
        var name = GameData.Name(inst.ObjectDefinition?.Name);
        return (string.IsNullOrEmpty(name) ? "(no object)" : name) + " #" + inst.InstanceID;
    }

    /// <summary>
    /// Overlap cycling selection (P0-9): when several instances are stacked in one place, repeated clicks cycle through the stack
    /// (top -> second -> ... -> top), so you do not have to move/delete the one above to select the one underneath.
    /// Triggered only on a pure click (button-down to button-up without dragging); dragging still drags what is currently selected.
    /// </summary>
    private void CycleOverlappingPick()
    {
        var hits = _clickHits;
        _clickHits = null;
        if (hits == null || hits.Count < 2 || _doc?.Room == null) return;
        if ((ModifierKeys & Keys.Shift) != 0) return;   // Shift adds/removes the selection, it does not cycle
        var next = RoomGeometry.NextInCycle(hits, _clickPrevSelection);
        if (next == null) return;
        if (_doc.Selection.Count == 1 && ReferenceEquals(_doc.Selection[0], next)) return;
        _doc.SelectOnly(next);
        _hover = next;
        Hint?.Invoke($"Overlapping {hits.Count} → switched to {hits.IndexOf(next) + 1}/{hits.Count}: {EntityLabel(next)}");
        Invalidate();
    }

    /// <summary>
    /// Middle-click clone (P0-10): one middle click duplicates in place (same coordinates, new InstanceID),
    /// with no "copy -> paste" two-step. Middle-button dragging still pans: a displacement >= 3px does not clone.
    /// </summary>
    private void CloneMiddlePick()
    {
        var src = _middlePick;
        _middlePick = null;
        if (src == null || _doc?.Room == null) return;
        var clone = _doc.CloneInstance(src);
        if (clone == null)
        {
            Hint?.Invoke("Middle-click clone failed: the instance is no longer in any instance layer of the current room");
            return;
        }
        _hover = clone;
        RefreshRoom();
        Hint?.Invoke($"Cloned {EntityLabel(clone)} (middle-click; same coordinates, distinguished by the new InstanceID)");
        Edited?.Invoke();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // Task 22: a button-up that lands outside the canvas (focus switched mid-drag by Ctrl+F / Alt+Tab, capture lost) never
        // reaches OnMouseUp. Without this guard the stroke would keep painting on every later move with no button held, and a
        // shape stroke would never commit. End the gesture on the first button-less move instead.
        if ((_drag != DragMode.None || _placeTracker.Active) && Control.MouseButtons == MouseButtons.None)
        {
            EndDragWithoutMouseUp();
            return;
        }
        var world = ScreenToWorld(e.Location);
        _lastWorld = world;
        if (_doc?.Room != null) CursorMoved?.Invoke(world);

        switch (_drag)
        {
            case DragMode.None:
                UpdateHover(world);
                // P0-9: with the place tool, holding the left button and dragging = place continuously along the path (one per new cell, once per cell).
                // The whole drag shares one undo entry (pushed on the first placement, then pushUndo:false),
                // otherwise dragging over 20 cells would need 20 Ctrl+Z presses to undo.
                if (Tool == EditorTool.Place && _placeTracker.Active)
                {
                    var cell = PlaceDragTracker.CellOf(world, GridSize);
                    if (!_placeTracker.Contains(cell.X, cell.Y) &&
                        PlaceAt(world, pushUndo: _placeTracker.Count == 0))
                        _placeTracker.ShouldPlace(cell.X, cell.Y);
                }
                if (Tool == EditorTool.Place || IsTileTool || Tool == EditorTool.TileSelect) Invalidate();
                return;
            case DragMode.TileRubber:
                _tileRubberEndWorld = world;
                Invalidate();
                return;
            case DragMode.MoveTiles:
                MoveTilesDrag(world, e.Location);
                return;
            case DragMode.TilePaint:
                TilePaintDrag(world);
                return;
            case DragMode.TileShape:
                var shapeLayer = TileTargetLayer();
                if (shapeLayer != null)
                {
                    _tileShapeEndCell = SnapBrushCell(shapeLayer, world);
                    Invalidate();
                }
                return;
            case DragMode.Pan:
                _offset = new PointF(_panStartOffset.X + (e.X - _dragStartScreen.X), _panStartOffset.Y + (e.Y - _dragStartScreen.Y));
                Invalidate();
                return;
            case DragMode.MoveInstances:
                MoveDrag(world, e.Location);
                return;
            case DragMode.Rubber:
                _rubberEndWorld = world;
                Invalidate();
                return;
        }
    }

    private void UpdateHover(PointF world)
    {
        var hit = Pick(world);
        if (ReferenceEquals(hit, _hover)) return;
        _hover = hit;
        Invalidate();
    }

    private void MoveDrag(PointF world, Point screen)
    {
        if (_doc == null || _dragOrig.Count == 0) return;
        // Task 22: stay put until the pointer really left the dead zone; only then does the drag begin (push undo, write coordinates).
        if (!_dragStarted)
        {
            if (!MovedPastDeadZone(screen)) return;
            _dragStarted = true;
        }
        int dx = (int)MathF.Round(world.X - _dragStartWorld.X);
        int dy = (int)MathF.Round(world.Y - _dragStartWorld.Y);
        if (SnapGrid)
        {
            int nx = (int)(MathF.Round((_dragOrig[0].X + dx) / (float)GridSize) * GridSize);
            int ny = (int)(MathF.Round((_dragOrig[0].Y + dy) / (float)GridSize) * GridSize);
            dx = nx - _dragOrig[0].X;
            dy = ny - _dragOrig[0].Y;
        }
        if (dx == 0 && dy == 0)
        {
            // Task 22: dragging back onto the start must put the instances back on the start. This branch used to return
            // without writing anything, so they stayed at the last non-zero offset while the cursor was back home, and the
            // pushed undo entry (see below) looked like a move that "did nothing".
            if (_dragMoved)
                foreach (var (inst, ox, oy) in _dragOrig) { inst.X = ox; inst.Y = oy; }
            Invalidate();
            return;
        }
        if (!_dragUndoPushed)
        {
            _doc.PushUndo($"Move {_dragOrig.Count} entities");
            _dragUndoPushed = true;
        }
        _dragMoved = true;
        foreach (var (inst, ox, oy) in _dragOrig)
        {
            inst.X = ox + dx;
            inst.Y = oy + dy;
        }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_doc?.Room != null)
        {
            if (_drag == DragMode.Rubber)
            {
                var rect = Normalize(_dragStartWorld, _rubberEndWorld);
                bool shift = (ModifierKeys & Keys.Shift) != 0;
                var hits = new List<UndertaleRoom.GameObject>();
                int lockedSkipped = 0;
                foreach (var (layer, inst) in RoomEdit.AllInstances(_doc.Room))
                {
                    // Rubber-band selection is bound by "hidden layer / locked layer" too (P1-1). Hidden layers used to be selected as well;
                    // this fixes them to match every other picking path.
                    if (!layer.IsVisible) continue;
                    if (LayerLocked(layer)) { lockedSkipped++; continue; }
                    if (inst.Nonexistent) continue;
                    if (RoomGeometry.IsHelper(inst) && !ShowHelpers) continue;
                    if (!CategoryVisible(inst)) continue;   // P2-2: with the category filter on, invisible entities cannot be rubber-band selected
                    if (RoomGeometry.Bounds(inst).IntersectsWith(rect)) hits.Add(inst);
                }
                _doc.SelectMany(hits, shift);
                // P1-9: entities blocked by a locked layer during rubber-band selection need an explicit hint, otherwise the user thinks the selection did nothing.
                if (lockedSkipped > 0)
                    Hint?.Invoke($"Marquee selected {hits.Count} instances; {lockedSkipped} entities are on locked layers and were skipped");
            }
            else if (_drag == DragMode.MoveInstances && _dragMoved)
            {
                // Dragged back onto the start position: nothing really moved, so drop the entry instead of leaving a
                // no-op step on the undo stack (Ctrl+Z would then look like it did nothing).
                if (InstancesMovedFromOrigin()) MarkDragLanded();
                else _doc.DiscardLastUndo();
            }
            // Pure click (no drag): when several instances are stacked in one place, cycle the selection (P0-9).
            else if (_drag == DragMode.MoveInstances && !_dragMoved) CycleOverlappingPick();
            // Middle-button up with barely any movement = clone the instance under the cursor (P0-10); dragging more than 3px is a normal pan.
            else if (_drag == DragMode.Pan && e.Button == MouseButtons.Middle &&
                     _middlePick != null && ClickNotMoved(e.Location))
                CloneMiddlePick();
            else if (_drag == DragMode.TileShape) CommitTileShape();
            else if (_drag == DragMode.TileRubber) CommitTileRubber();
            else if (_drag == DragMode.MoveTiles && _tileMoveMoved)
            {
                if (TilesMovedFromOrigin()) MarkDragLanded();
                else _doc.DiscardLastUndo();
            }
            else if (_drag == DragMode.TilePaint && _tileStrokeChanged == 0) _doc.DiscardLastUndo();
        }
        Cursor = Tool == EditorTool.Pan ? Cursors.Hand : Cursors.Cross;
        ResetDragState();
        Invalidate();
        // The menu only pops after the right button is released (see the _menuPending comment). Putting it after the state cleanup keeps the menu's nested message loop
        // from interfering with the drag state.
        if (_menuPending && e.Button == MouseButtons.Right)
        {
            _menuPending = false;
            var hit = _menuPendingHit;
            var screen = _menuPendingScreen;
            _menuPendingHit = null;
            // When the canvas did not have focus, the WM_SETFOCUS triggered by Focus() is still in the message queue; showing the menu synchronously then lets
            // the focus change that follows treat the menu as "deactivated" and close it immediately (in practice the first right-click only changed the selection and
            // the menu flashed and vanished). Post it to the end of the queue, so it pops after the focus change is handled.
            BeginInvoke(new Action(() =>
            {
                if (!IsDisposed && IsHandleCreated) ContextRequested?.Invoke(hit, screen);
            }));
        }
    }

    /// <summary>Clears every piece of per-gesture state. Shared by button-up, "capture lost" and Esc, so all three end a drag identically.</summary>
    private void ResetDragState()
    {
        _drag = DragMode.None;
        _tileLastCell = null;
        _dragOrig.Clear();
        _dragUndoPushed = false;
        _dragMoved = false;
        _dragStarted = false;
        _middlePick = null;
        _placeTracker.End();
        _clickHits = null;
        _tileMoveOrig.Clear();
        _tileMoveUndoPushed = false;
        _tileMoveMoved = false;
    }

    /// <summary>Whether the dragged instances are somewhere other than where the drag started (dragging back = no change).</summary>
    private bool InstancesMovedFromOrigin()
    {
        foreach (var (inst, ox, oy) in _dragOrig)
            if (inst.X != ox || inst.Y != oy) return true;
        return false;
    }

    private bool TilesMovedFromOrigin()
    {
        foreach (var (tile, ox, oy) in _tileMoveOrig)
            if (tile.X != ox || tile.Y != oy) return true;
        return false;
    }

    /// <summary>Reports "a gesture really changed the document": mark dirty, refresh the cached render, tell the host.</summary>
    private void MarkDragLanded()
    {
        if (_doc?.Room == null) return;
        _doc.MarkDirty(_doc.RoomName());
        RefreshRoom();
        Edited?.Invoke();
    }

    /// <summary>
    /// Finishes the running gesture when its button-up never arrived (focus switched mid-drag, capture lost).
    /// What already landed on the room stays - it is a real edit - and is marked dirty; a preview that was never
    /// committed (rectangle / marquee) is simply dropped. The drag state is reset so a button-less move cannot keep painting.
    /// </summary>
    private void EndDragWithoutMouseUp()
    {
        bool landed = _dragUndoPushed || _tileMoveUndoPushed || _placeTracker.Count > 0 ||
                      (_drag == DragMode.TilePaint && _tileStrokeChanged > 0);
        if (landed) MarkDragLanded();
        else if (_drag == DragMode.TilePaint) _doc?.DiscardLastUndo();   // the stroke pushed an entry but painted nothing
        if (_drag == DragMode.Pan) _offset = _panStartOffset;            // a pan preview that never finished goes back
        ResetDragState();
        Hint?.Invoke("Mouse button was released outside the canvas: the drag was ended");
        Invalidate();
    }

    /// <summary>
    /// Esc / "cancel" entry point: rolls back the edits the running gesture already made and resets it. Returns false when
    /// no gesture is running, so the caller falls through to its ordinary clear-selection behaviour. Gestures that only
    /// previewed something (rectangle, marquee, pan) just drop the preview.
    /// </summary>
    public bool CancelActiveDrag()
    {
        // Task 22: continuous placement keeps _drag at None (it has its own tracker), so it needs to be cancelled too -
        // otherwise Esc and Ctrl+Z during a place-drag kept placing and undid the previous edit instead.
        if (_drag == DragMode.None && !_placeTracker.Active) return false;
        string what = _drag switch
        {
            DragMode.None => "placing entities",
            DragMode.MoveInstances => "moving entities",
            DragMode.MoveTiles => "moving tiles",
            DragMode.TilePaint => "painting tiles",
            DragMode.TileShape => "drawing tiles",
            DragMode.TileRubber => "selecting tiles",
            DragMode.Rubber => "selecting entities",
            _ => "panning",
        };
        bool rolled = false;
        if (_doc != null)
        {
            // Only gestures that already wrote to the room have an entry to roll back. The paint stroke pushes its entry on
            // button-down, so a stroke that painted nothing must discard it instead of rolling it back.
            if (_dragUndoPushed || _tileMoveUndoPushed || _placeTracker.Count > 0 ||
                (_drag == DragMode.TilePaint && _tileStrokeChanged > 0))
                rolled = _doc.RollbackLastUndo();
            else if (_drag == DragMode.TilePaint)
                _doc.DiscardLastUndo();
            if (_drag == DragMode.Pan) _offset = _panStartOffset;
        }
        ResetDragState();
        if (rolled) RefreshRoom();
        Hint?.Invoke(rolled
            ? "Cancelled (" + what + "); the changes this drag already made were rolled back"
            : "Cancelled (" + what + ")");
        Invalidate();
        return true;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        float factor = e.Delta > 0 ? 1.15f : 1f / 1.15f;
        ZoomBy(factor, e.Location);
    }

    // As soon as the canvas gets focus, unbind the IME: otherwise a Chinese IME swallows letters such as R/V/H before the shortcuts see them (see ImmInput).
    // It only affects this one control; on losing focus the original input context is reinstalled.
    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        // Save only on the first entry: ImmAssociateContext returns Zero once the control has been unbound,
        // so overwriting _savedHimc every time would lose the real HIMC obtained the first time and it could never be reinstalled.
        if (!_imeDetached)
        {
            _savedHimc = ImmInput.Detach(this);
            _imeDetached = true;
        }
    }

    protected override void OnLostFocus(EventArgs e)
    {
        // Task 28: a drag that loses focus (Alt+Tab, clicking another panel) used to stay "running" until the next
        // mouse move ended it. Until then the edit was neither marked dirty nor reported as an undoable change, and the
        // first click back on the canvas was swallowed by the gesture guard. Land it now: what was already written to
        // the room stays, exactly as when the button-up arrives outside the canvas.
        if (_drag != DragMode.None || _placeTracker.Active) EndDragWithoutMouseUp();
        if (_imeDetached)
        {
            ImmInput.Restore(this, _savedHimc);
            _savedHimc = IntPtr.Zero;
            _imeDetached = false;
        }
        base.OnLostFocus(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null)
        {
            _hover = null;
            Invalidate();
        }
    }

    // ----------------------------------------------------------- tool actions

    /// <summary>
    /// Places an instance at world. Returns whether it was really placed (no object selected / no layer -> false),
    /// which dragging continuous placement uses to decide whether to record, so failed cells are not treated as "already placed".
    /// pushUndo=false is used for the 2nd..Nth placement of a drag: the whole drag pushes only one undo entry before the first instance.
    /// </summary>
    private bool PlaceAt(PointF world, bool pushUndo = true)
    {
        if (_doc?.Room == null) return false;
        if (PlaceObject == null)
        {
            Hint?.Invoke("Select an object in the object list on the right, then click the canvas to place it");
            return false;
        }
        var layer = TargetLayer != null && TargetLayer.InstancesData?.Instances != null
            ? TargetLayer
            : RoomEdit.InstancesLayer(_doc.Room);
        if (layer == null)
        {
            Hint?.Invoke("The current room has no instance layer; cannot place");
            return false;
        }
        if (LayerLocked(layer))
        {
            Hint?.Invoke($"Layer \"{GameData.Name(layer.LayerName)}\" is locked; cannot place entities");
            return false;
        }
        var pt = SnapPoint(world);
        if (pushUndo) _doc.PushUndo("Place entity");
        var inst = RoomEdit.AddInstance(_doc.Game.Data, _doc.Room, layer, PlaceObject, (int)MathF.Round(pt.X), (int)MathF.Round(pt.Y));
        _doc.SelectOnly(inst);
        _doc.MarkDirty(_doc.RoomName());
        RefreshRoom();
        Hint?.Invoke($"Placed {GameData.Name(PlaceObject.Name)} @ ({(int)pt.X}, {(int)pt.Y})");
        Edited?.Invoke();
        Invalidate();
        return true;
    }

    /// <summary>Marks the cell containing world as "already placed by this drag"; the first placement on button-down goes through here too.</summary>
    private void RecordPlacedCell(PointF world)
    {
        var cell = PlaceDragTracker.CellOf(world, GridSize);
        _placeTracker.ShouldPlace(cell.X, cell.Y);
    }

    private void EraseAt(PointF world)
    {
        if (_doc?.Room == null) return;
        var hit = Pick(world);
        var native = PickNativeTile(world);
        int instDepth = hit != null ? RoomEdit.LayerOf(_doc.Room, hit)?.LayerDepth ?? int.MaxValue : int.MaxValue;
        int nativeDepth = native?.Layer.LayerDepth ?? int.MaxValue;
        // X erase picks the target by the top-most content: erase whichever of the native tile and the instance is on top; with no native tile the old instance behaviour is kept.
        if (native != null && nativeDepth <= instDepth)
        {
            _doc.PushUndo("Erase native tile");
            int changed = NativeTileEdit.EraseCells(native.Layer, new[] { new Point(native.X, native.Y) });
            if (changed > 0)
            {
                _doc.SelectNativeTile(null);
                _doc.MarkDirty(_doc.RoomName());
                RefreshRoom();
                Hint?.Invoke($"Erased native tile {native.TileId} (flags {native.Flags}) at {GameData.Name(native.Layer.LayerName)} [{native.X},{native.Y}]");
                Edited?.Invoke();
                Invalidate();
                return;
            }
            _doc.DiscardLastUndo();
        }
        if (hit == null)
        {
            HintLockedInstanceAt(world);
            return;
        }
        _doc.PushUndo("Delete entity");
        RoomEdit.RemoveInstance(_doc.Room, hit);
        _doc.Selection.Remove(hit);
        _doc.MarkDirty(_doc.RoomName());
        RefreshRoom();
        Hint?.Invoke($"Deleted {GameData.Name(hit.ObjectDefinition?.Name)} (ID {hit.InstanceID})");
        Edited?.Invoke();
        Invalidate();
    }
}
