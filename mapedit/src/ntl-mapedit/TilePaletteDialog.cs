using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Tile palette (a simplified version of Loenn's tileset panel): slices the whole tileset sprite into a grid of fixed cells,
/// and clicking a cell sets "that cell's sub-rectangle inside the frame" as the current tile brush. The window is modeless,
/// so you can keep drawing in the main window with the palette open; click different cells in a row to switch brushes back and forth.
/// </summary>
internal sealed class TilePaletteDialog : Form
{
    private sealed class PalettePanel : Control
    {
        private readonly TilePaletteDialog _owner;
        private Bitmap? _frame;
        private int _cellW = 16, _cellH = 16;
        private float _zoom = 1f;
        private bool _autoZoom = true;
        private float _manualZoom = 2f;
        private PointF _origin;
        private Rectangle _sel = Rectangle.Empty;
        private Point _hover = new(-1, -1);
        // P0-6a autotile: right-drag an N×N area (3×3 or 4×4) to sample a template for the manual rule table.
        // Left-click still means "set as brush"; the two gestures do not interfere.
        private Point _regionStart = new(-1, -1);
        private Point _regionEnd = new(-1, -1);
        private bool _regionDragging;

        /// <summary>Selected area in cells (column,row,width,height); empty when nothing is selected.</summary>
        public Rectangle RegionCellRect
        {
            get
            {
                if (_regionStart.X < 0 || _regionStart.Y < 0) return Rectangle.Empty;
                int c0 = Math.Min(_regionStart.X, _regionEnd.X);
                int c1 = Math.Max(_regionStart.X, _regionEnd.X);
                int r0 = Math.Min(_regionStart.Y, _regionEnd.Y);
                int r1 = Math.Max(_regionStart.Y, _regionEnd.Y);
                return new Rectangle(c0, r0, c1 - c0 + 1, r1 - r0 + 1);
            }
        }

        public PalettePanel(TilePaletteDialog owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg0;
            Cursor = Cursors.Cross;
            TabStop = true;
        }

        public Rectangle SelectedRect => _sel;

        public void SetFrame(Bitmap? frame)
        {
            _frame = frame;
            _sel = Rectangle.Empty;
            _hover = new Point(-1, -1);
            LayoutImage();
            Invalidate();
        }

        public void SetCellSize(int cellW, int cellH)
        {
            _cellW = Math.Max(1, cellW);
            _cellH = Math.Max(1, cellH);
            LayoutImage();
            Invalidate();
        }

        /// <summary>auto=true scales by an integer factor that fits the panel; otherwise the given factor (top-left aligned, so zooming in shows pixel detail).</summary>
        public void SetZoom(bool auto, float manual)
        {
            _autoZoom = auto;
            _manualZoom = Math.Clamp(manual, 0.25f, 16f);
            LayoutImage();
            Invalidate();
        }

        public void SelectCell(int col, int row)
        {
            var r = CellRect(col, row);
            if (r == Rectangle.Empty) return;
            _sel = r;
            Invalidate();
        }

        private void LayoutImage()
        {
            if (_frame == null) return;
            float fit = Math.Min((Width - 24f) / _frame.Width, (Height - 24f) / _frame.Height);
            if (fit < 0.25f) fit = 0.25f;
            if (fit >= 1f) fit = MathF.Floor(fit);   // integer factors when zooming in: crisp pixels and predictable cell boundaries
            _zoom = _autoZoom ? fit : _manualZoom;
            _origin = new PointF((Width - _frame.Width * _zoom) / 2f, (Height - _frame.Height * _zoom) / 2f);
            if (_origin.X < 0) _origin.X = 0;
            if (_origin.Y < 0) _origin.Y = 0;
        }

        private Point ToSource(Point client)
        {
            if (_frame == null || _zoom <= 0) return Point.Empty;
            int x = (int)MathF.Floor((client.X - _origin.X) / _zoom);
            int y = (int)MathF.Floor((client.Y - _origin.Y) / _zoom);
            return new Point(Math.Clamp(x, 0, _frame.Width - 1), Math.Clamp(y, 0, _frame.Height - 1));
        }

        private bool Inside(Point client)
        {
            if (_frame == null) return false;
            float w = _frame.Width * _zoom, h = _frame.Height * _zoom;
            return client.X >= _origin.X && client.Y >= _origin.Y && client.X < _origin.X + w && client.Y < _origin.Y + h;
        }

        private Rectangle CellRect(int col, int row)
        {
            if (_frame == null) return Rectangle.Empty;
            return RoomEdit.TilePaletteCellRect(_frame.Width, _frame.Height, _cellW, _cellH, col, row);
        }

        /// <summary>Client coordinates → cell (column,row); returns (-1,-1) when outside the image.</summary>
        private Point CellAt(Point client)
        {
            if (_frame == null || !Inside(client)) return new Point(-1, -1);
            var src = ToSource(client);
            return RoomEdit.TilePaletteCellAt(_frame.Width, _frame.Height, _cellW, _cellH, src.X, src.Y);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Right && _frame != null && Inside(e.Location))
            {
                var cell = CellAt(e.Location);
                if (cell.X >= 0 && cell.Y >= 0)
                {
                    _regionStart = cell;
                    _regionEnd = cell;
                    _regionDragging = true;
                    Invalidate();
                }
            }
            if (e.Button == MouseButtons.Left && _frame != null && Inside(e.Location))
            {
                var src = ToSource(e.Location);
                var cell = RoomEdit.TilePaletteCellAt(_frame.Width, _frame.Height, _cellW, _cellH, src.X, src.Y);
                var r = CellRect(cell.X, cell.Y);
                if (r != Rectangle.Empty)
                {
                    _sel = r;
                    Invalidate();
                    _owner.NotifyPicked(cell.X, cell.Y, r);
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && _regionDragging)
            {
                _regionDragging = false;
                _owner.NotifyRegionChanged(RegionCellRect);
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_regionDragging)
            {
                var cell = CellAt(e.Location);
                if (cell.X >= 0 && cell.Y >= 0 && cell != _regionEnd)
                {
                    _regionEnd = cell;
                    Invalidate();
                }
            }
            if (_frame != null)
            {
                var cell = Inside(e.Location)
                    ? RoomEdit.TilePaletteCellAt(_frame.Width, _frame.Height, _cellW, _cellH, ToSource(e.Location).X, ToSource(e.Location).Y)
                    : new Point(-1, -1);
                if (cell != _hover)
                {
                    _hover = cell;
                    _owner.NotifyHover(cell.X, cell.Y);
                    Invalidate();
                }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != new Point(-1, -1))
            {
                _hover = new Point(-1, -1);
                _owner.NotifyHover(-1, -1);
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnResize(EventArgs e)
        {
            LayoutImage();
            base.OnResize(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg0);
            const int check = 8;
            for (int y = 0; y < Height; y += check)
                for (int x = 0; x < Width; x += check)
                {
                    bool odd = ((x / check) + (y / check)) % 2 == 1;
                    using var b = new SolidBrush(odd ? Theme.Bg1 : Theme.Bg0);
                    g.FillRectangle(b, x, y, check, check);
                }

            if (_frame == null)
            {
                using var f = Theme.UI(10f);
                TextRenderer.DrawText(g, "Click Select atlas… above to pick a tileset sprite", f,
                    new Rectangle(0, 0, Width, Height), Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.SmoothingMode = SmoothingMode.None;
            var dest = new Rectangle((int)MathF.Round(_origin.X), (int)MathF.Round(_origin.Y),
                Math.Max(1, (int)MathF.Round(_frame.Width * _zoom)), Math.Max(1, (int)MathF.Round(_frame.Height * _zoom)));
            g.DrawImage(_frame, dest);

            // cell grid lines
            using (var gp = new Pen(Color.FromArgb(80, Theme.Line)))
            {
                var grid = RoomEdit.TilePaletteGrid(_frame.Width, _frame.Height, _cellW, _cellH);
                for (int c = 1; c < grid.Width; c++)
                {
                    float x = dest.X + c * _cellW * _zoom;
                    g.DrawLine(gp, x, dest.Y, x, dest.Bottom);
                }
                for (int r = 1; r < grid.Height; r++)
                {
                    float y = dest.Y + r * _cellH * _zoom;
                    g.DrawLine(gp, dest.X, y, dest.Right, y);
                }
            }

            Rectangle ToScreen(Rectangle src) => new(
                dest.X + (int)MathF.Round(src.X * _zoom),
                dest.Y + (int)MathF.Round(src.Y * _zoom),
                Math.Max(1, (int)MathF.Round(src.Width * _zoom)),
                Math.Max(1, (int)MathF.Round(src.Height * _zoom)));

            if (_hover.X >= 0 && _hover.Y >= 0)
            {
                var hr = ToScreen(CellRect(_hover.X, _hover.Y));
                using var hp = new Pen(Color.FromArgb(160, Theme.Text));
                g.DrawRectangle(hp, hr.X, hr.Y, hr.Width - 1, hr.Height - 1);
            }
            if (_sel.Width > 0 && _sel.Height > 0)
            {
                var sr = ToScreen(_sel);
                using var fill = new SolidBrush(Color.FromArgb(70, Theme.Orange));
                g.FillRectangle(fill, sr);
                using var pen = new Pen(Theme.Orange, 2f);
                g.DrawRectangle(pen, sr.X, sr.Y, sr.Width - 1, sr.Height - 1);
            }

            // P0-6a: the right-dragged autotile area (dashed outline + light fill).
            var region = RegionCellRect;
            if (region.Width > 0 && region.Height > 0 && region.Width * region.Height > 1)
            {
                var first = CellRect(region.X, region.Y);
                var last = CellRect(region.Right - 1, region.Bottom - 1);
                if (first != Rectangle.Empty && last != Rectangle.Empty)
                {
                    var src = Rectangle.FromLTRB(first.Left, first.Top, last.Right, last.Bottom);
                    var rr = ToScreen(src);
                    using var regionFill = new SolidBrush(Color.FromArgb(36, Theme.Orange));
                    g.FillRectangle(regionFill, rr);
                    using var regionPen = new Pen(Theme.Orange, 1.5f) { DashStyle = DashStyle.Dash };
                    g.DrawRectangle(regionPen, rr.X, rr.Y, rr.Width - 1, rr.Height - 1);
                }
            }
        }
    }

    private readonly GameData _gd;
    private readonly UndertaleRoom? _room;
    private readonly PalettePanel _panel;
    private readonly Button _assetBtn = new();
    private readonly ComboBox _nativeCombo = new();
    private readonly ComboBox _cellCombo = new();
    private readonly ComboBox _zoomCombo = new();
    private readonly Button _autoTileBtn = new();
    private readonly Label _info = new();
    private UndertaleSprite? _spr;
    private NativeTilesetInfo? _native;
    private Bitmap? _frame;
    /// <summary>Right-dragged area in cells (column,row,width,height); empty = no selection.</summary>
    private Rectangle _region = Rectangle.Empty;

    /// <summary>A cell was clicked: atlas sprite + that cell's source rectangle inside the frame (can be fed straight into RoomEdit.MakeTileBrush).</summary>
    public Action<UndertaleSprite, Rectangle>? Picked;

    /// <summary>A cell of the native tileset was clicked: provides the native brush directly.</summary>
    public Action<NativeTileBrush>? PickedNative;

    /// <summary>Fires after autotile rules were saved (the main window uses it to clear the rule cache).</summary>
    public Action? AutoTileRulesChanged;

    /// <summary>
    /// P1-15: after the canvas eyedropper (Alt+left click / middle click with the tile tool) picks a native tile, align the palette's selection box to the same cell,
    /// avoiding the illusion that "the canvas brush already changed while the palette still frames the old cell".
    /// Only applies to the same tileset — switching tilesets rebuilds the whole frame image (via SetNative) and is not the eyedropper's job.
    /// </summary>
    public void SelectNativeCell(NativeTileBrush brush)
    {
        if (brush == null || _native == null || _frame == null) return;
        if (!ReferenceEquals(brush.Background, _native.Background)) return;
        int columns = Math.Max(1, _native.Columns);
        _panel.SelectCell(brush.TileId % columns, brush.TileId / columns);
    }

    private TilePaletteDialog(GameData gd, UndertaleRoom? room, UndertaleSprite? initial)
    {
        _gd = gd;
        _room = room;
        Text = "Tile palette";
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        ClientSize = new Size(760, 640);
        MinimumSize = new Size(420, 320);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Bg1, Margin = new Padding(0) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 7, 10, 0), BackColor = Theme.Bg1, WrapContents = false, Margin = new Padding(0) };
        _assetBtn.Text = "Select atlas…";
        _assetBtn.Width = 96;
        _assetBtn.Height = 26;
        _assetBtn.Margin = new Padding(0, 0, 10, 0);
        Theme.StyleButton(_assetBtn);
        _assetBtn.Click += (s, e) => PickAsset();
        top.Controls.Add(_assetBtn);
        _nativeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _nativeCombo.FlatStyle = FlatStyle.Flat;
        _nativeCombo.BackColor = Theme.Bg2;
        _nativeCombo.ForeColor = Theme.Text;
        _nativeCombo.Width = 190;
        _nativeCombo.Margin = new Padding(0, 1, 10, 0);
        _nativeCombo.Items.Add("Native tileset…");
        foreach (var info in NativeTileEdit.EnumerateTilesets(gd, room)) _nativeCombo.Items.Add(info);
        _nativeCombo.SelectedIndex = 0;
        _nativeCombo.SelectedIndexChanged += (s, e) => { if (_nativeCombo.SelectedItem is NativeTilesetInfo ni) SetNative(ni); };
        top.Controls.Add(_nativeCombo);
        top.Controls.Add(MakeTopLabel("Cell", 48));
        _cellCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _cellCombo.FlatStyle = FlatStyle.Flat;
        _cellCombo.BackColor = Theme.Bg2;
        _cellCombo.ForeColor = Theme.Text;
        _cellCombo.Width = 62;
        _cellCombo.Margin = new Padding(0, 1, 10, 0);
        foreach (var v in new[] { "8", "16", "24", "32", "48", "64" }) _cellCombo.Items.Add(v);
        _cellCombo.SelectedIndex = 1;
        _cellCombo.SelectedIndexChanged += (s, e) => ApplyCellSize();
        top.Controls.Add(_cellCombo);
        top.Controls.Add(MakeTopLabel("Zoom", 34));
        _zoomCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _zoomCombo.FlatStyle = FlatStyle.Flat;
        _zoomCombo.BackColor = Theme.Bg2;
        _zoomCombo.ForeColor = Theme.Text;
        _zoomCombo.Width = 70;
        _zoomCombo.Margin = new Padding(0, 1, 10, 0);
        foreach (var v in new[] { "Fit", "1x", "2x", "4x" }) _zoomCombo.Items.Add(v);
        _zoomCombo.SelectedIndex = 0;
        _zoomCombo.SelectedIndexChanged += (s, e) => ApplyZoom();
        top.Controls.Add(_zoomCombo);

        // P0-6a: the "Set as autotile…" entry point. Only enabled for native tilesets (legacy tiles have no stable tile id semantics).
        _autoTileBtn.Text = "Set as autotile…";
        _autoTileBtn.Width = 112;
        _autoTileBtn.Height = 26;
        _autoTileBtn.Margin = new Padding(8, 0, 0, 0);
        Theme.StyleButton(_autoTileBtn);
        _autoTileBtn.Enabled = false;
        _autoTileBtn.Click += (s, e) => OpenAutoTileRuleDialog();
        top.Controls.Add(_autoTileBtn);

        _info.Dock = DockStyle.Fill;
        _info.Padding = new Padding(12, 0, 12, 0);
        _info.TextAlign = ContentAlignment.MiddleLeft;
        Theme.StyleLabel(_info, Theme.TextDim);
        _info.Text = "Select an atlas sprite first; clicking a cell makes it the current tile brush";

        _panel = new PalettePanel(this) { Dock = DockStyle.Fill };

        var bottom = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 7, 10, 10), BackColor = Theme.Bg1, Margin = new Padding(0) };
        var close = new Button { Text = "Close", Dock = DockStyle.Right, Width = 84 };
        Theme.StyleButton(close);
        close.Click += (s, e) => Close();
        var hint = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "The palette is modeless: after clicking a cell you can draw in the main window right away (different cells = different brushes); right-drag to frame a 3×3/4×4 autotile block",
        };
        Theme.StyleLabel(hint, Theme.TextDim);
        bottom.Controls.Add(hint);
        bottom.Controls.Add(close);

        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(_info, 0, 1);
        layout.Controls.Add(_panel, 0, 2);
        layout.Controls.Add(bottom, 0, 3);
        Controls.Add(layout);

        Shown += (s, e) =>
        {
            Theme.EnableDarkTitleBar(this);
            _panel.Focus();
        };

        if (initial != null) SetSprite(initial);
    }

    private static Label MakeTopLabel(string text, int width) => new()
    {
        Text = text,
        Width = width,
        Height = 26,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.TextDim,
        Font = Theme.UI(9f),
        Margin = new Padding(0, 0, 4, 0),
    };

    private void PickAsset()
    {
        var spr = AssetPickerDialog.Show(this, _gd, "Select palette atlas (the whole tileset sprite)");
        if (spr != null) SetSprite(spr);
    }

    private void SetSprite(UndertaleSprite spr)
    {
        var frame = _gd.Frame(spr, 0);
        if (frame == null)
        {
            _info.Text = "This sprite has no usable texture frame";
            return;
        }
        _native = null;
        _spr = spr;
        _frame = frame;
        _region = Rectangle.Empty;
        _autoTileBtn.Enabled = false;
        _panel.SetFrame(_frame);
        Text = "Tile palette (" + GameData.Name(spr.Name) + ")";
        ApplyCellSize();
        ApplyZoom();
    }

    private void SetNative(NativeTilesetInfo info)
    {
        var sheet = NativeTileEdit.BuildSheet(_gd, info);
        if (sheet == null)
        {
            _info.Text = "Native tileset has no usable texture: " + info.Name;
            return;
        }
        _spr = null;
        _native = info;
        _frame = sheet;
        _region = Rectangle.Empty;
        _autoTileBtn.Enabled = true;
        _panel.SetFrame(sheet);
        _panel.SetCellSize(info.TileWidth, info.TileHeight);
        Text = "Tile palette (native " + info.Name + ")";
        ApplyCellSize();
        ApplyZoom();
    }

    private void ApplyCellSize()
    {
        if (_native != null)
        {
            _cellCombo.Enabled = false;
            var ni = _native;
            _panel.SetCellSize(ni.TileWidth, ni.TileHeight);
            int rows = (ni.TileCount + Math.Max(1, ni.Columns) - 1) / Math.Max(1, ni.Columns);
            _info.Text = "Native tileset " + ni.Name + "    |    tile " + ni.TileWidth + "×" + ni.TileHeight +
                         " · " + ni.Columns + " cols × " + rows + " rows · " + ni.TileCount + " tiles    |    click a cell to set the brush";
            return;
        }
        _cellCombo.Enabled = true;
        int v = 16;
        if (_cellCombo.SelectedItem is string s && int.TryParse(s, out int parsed)) v = parsed;
        _panel.SetCellSize(v, v);
        if (_frame == null)
        {
            _info.Text = "Select an atlas sprite first; clicking a cell makes it the current tile brush";
            return;
        }
        var grid = RoomEdit.TilePaletteGrid(_frame.Width, _frame.Height, v, v);
        _info.Text = "Atlas " + GameData.Name(_spr?.Name) + "    |    whole frame " + _frame.Width + "×" + _frame.Height +
                     " · cell " + v + "×" + v + " · grid " + grid.Width + "×" + grid.Height + "    |    click a cell to set the brush";
    }

    private void ApplyZoom()
    {
        int idx = _zoomCombo.SelectedIndex;
        _panel.SetZoom(idx <= 0, idx switch { 1 => 1f, 2 => 2f, 3 => 4f, _ => 2f });
    }

    internal void NotifyPicked(int col, int row, Rectangle source)
    {
        if (_native != null)
        {
            int id = row * _native.Columns + col;
            if (id < 0 || id >= _native.TileCount)
            {
                _info.Text = "cell (" + col + "," + row + ") is outside this tileset's " + _native.TileCount + " tiles";
                return;
            }
            var brush = NativeTileBrush.FromValue(_native.Background, (uint)id);
            _info.Text = "Native tile " + id + " · " + _native.TileWidth + "×" + _native.TileHeight +
                         "    |    tileset " + _native.Name + "    |    set as the current native tile brush";
            PickedNative?.Invoke(brush);
            return;
        }
        _info.Text = "cell (" + col + "," + row + ") · source " + source.X + "," + source.Y + " · " + source.Width + "×" + source.Height +
                     "    |    whole frame " + (_frame?.Width ?? 0) + "×" + (_frame?.Height ?? 0) + "    |    set as the current tile brush";
        if (_spr != null) Picked?.Invoke(_spr, source);
    }

    /// <summary>Right-drag selection finished: remembers the area for "Set as autotile…".</summary>
    internal void NotifyRegionChanged(Rectangle cells)
    {
        _region = cells;
        if (cells == Rectangle.Empty)
        {
            _info.Text = "Region selection cleared";
            return;
        }
        bool ok = cells.Width == cells.Height && (cells.Width == 3 || cells.Width == 4);
        _info.Text = "Framed " + cells.Width + "×" + cells.Height + " region (column " + cells.X + ", row " + cells.Y + ")    |    " +
                     (ok ? "Click Set as autotile… to register autotile rules" : "Autotile supports only 3×3 or 4×4");
    }

    /// <summary>
    /// Opens the "Set as autotile…" dialog: converts the selected area into 8-direction rules (optional name, optional ignore of directions),
    /// saved to that tileset's rule table. Note the rules are **inactive by default** — "View → Autotile" in the main window must be turned on separately.
    /// </summary>
    private void OpenAutoTileRuleDialog()
    {
        if (_native == null)
        {
            _info.Text = "Autotile supports native tilesets only: pick a native tileset above first";
            return;
        }
        var region = _region;
        if (region == Rectangle.Empty)
        {
            _info.Text = "Right-drag a 3×3 or 4×4 autotile block on the palette first";
            return;
        }
        if (region.Width != region.Height || (region.Width != 3 && region.Width != 4))
        {
            _info.Text = "The framed region is " + region.Width + "×" + region.Height + ", but autotile supports only 3×3 or 4×4";
            return;
        }
        var set = AutoTile.Load(AutoTile.TilesetKey(_native.Background), FileRole.FindGameRoot());
        using var dlg = new AutoTileRuleDialog(_native, region, set);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.ResultRule == null) return;
        string name = dlg.ResultRule.Name;
        set.Rules.RemoveAll(rule => rule.Name == name);
        set.Rules.Add(dlg.ResultRule);
        if (!AutoTile.Save(set, FileRole.FindGameRoot()))
        {
            _info.Text = "Failed to save autotile rules (game root / local directory not writable?)";
            return;
        }
        AutoTileRulesChanged?.Invoke();
        _info.Text = "Saved autotile rule " + name + ": center tile " + dlg.ResultRule.CenterTileId +
                     ", constraints " + dlg.ResultRule.ConstraintCount + " directions (this tileset has " + set.Rules.Count + " rules)";
    }

    internal void NotifyHover(int col, int row)
    {
        if (_frame == null) return;
        if (col < 0 || row < 0)
        {
            ApplyCellSize();
            return;
        }
        if (_native != null)
        {
            int id = row * _native.Columns + col;
            _info.Text = "Hover cell (" + col + "," + row + ") · tile " + (id >= 0 && id < _native.TileCount ? id.ToString() : "out of range") +
                         "    |    tileset " + _native.Name + " · " + _native.TileWidth + "×" + _native.TileHeight;
            return;
        }
        var r = RoomEdit.TilePaletteCellRect(_frame.Width, _frame.Height, CellSize(), CellSize(), col, row);
        if (r == Rectangle.Empty) return;
        _info.Text = "Hover cell (" + col + "," + row + ") · source " + r.X + "," + r.Y + " · " + r.Width + "×" + r.Height +
                     "    |    whole frame " + _frame.Width + "×" + _frame.Height;
    }

    private int CellSize()
    {
        if (_cellCombo.SelectedItem is string s && int.TryParse(s, out int v)) return v;
        return 16;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // The frame bitmap is cached and owned by GameData (Frame() returns a shared cache), so it must not be disposed here.
        _frame = null;
        base.OnFormClosed(e);
    }
    /// <summary>
    /// PER-MONITOR V2: when crossing screens or changing scale, WinForms resizes and repositions the window from the system-suggested rectangle (done in base),
    /// which may go past the working area (especially when the window is larger than the new screen's working area). Here we only pull it back when out of bounds,
    /// and keep the position the user dragged it to otherwise — the palette is a window users may move to a second monitor and must not be forced back to the editor's right side.
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed || !IsHandleCreated) return;
        var target = WindowPlacementClamp.ClampInto(Bounds, Screen.FromControl(this).WorkingArea);
        if (target.Location != Location) Location = target.Location;
    }

    /// <summary>Creates the palette window (modeless; the caller Show(owner)s it).</summary>
    public static TilePaletteDialog Create(GameData gd, UndertaleSprite? initial)
        => new(gd, null, initial);

    /// <summary>Creates the palette window; also enumerates the room's native tilesets (each with tile size and column count).</summary>
    public static TilePaletteDialog Create(GameData gd, UndertaleRoom? room, UndertaleSprite? initial)
        => new(gd, room, initial);
}
