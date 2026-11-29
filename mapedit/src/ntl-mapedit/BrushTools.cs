using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// P1-13's "last 8 brushes used" — pure in-memory state (not kept on exit, as the task description requires).
///
/// History entries store the brush itself (native = <see cref="NativeTileBrush"/>, legacy sprite tile = a <see cref="UndertaleRoom.Tile"/> copy),
/// so a single click switches straight back without going through the palette again. Thumbnails are cached by the UI layer (this class only handles the logic).
/// </summary>
public sealed class BrushHistory
{
    /// <summary>History limit.</summary>
    public const int Limit = 8;

    /// <summary>One history entry.</summary>
    public sealed class Entry
    {
        public Entry(string key, string label, bool native, NativeTileBrush? nativeBrush, UndertaleRoom.Tile? tile)
        {
            Key = key;
            Label = label;
            Native = native;
            NativeBrush = nativeBrush;
            Tile = tile;
        }

        /// <summary>Dedup key (the same cell / the same sprite region counts as the same brush).</summary>
        public string Key { get; }

        /// <summary>One-line label for humans.</summary>
        public string Label { get; }

        /// <summary>true = native tile brush; false = legacy sprite-tile brush.</summary>
        public bool Native { get; }

        public NativeTileBrush? NativeBrush { get; }
        public UndertaleRoom.Tile? Tile { get; }
    }

    private readonly List<Entry> _items = new();

    /// <summary>History (newest first).</summary>
    public IReadOnlyList<Entry> Items => _items;

    public int Count => _items.Count;

    /// <summary>
    /// Records one use: returns false when it is already first (no change); moves an existing entry to the front; otherwise inserts at the front and truncates to <see cref="Limit"/>.
    /// </summary>
    public bool Record(Entry? entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.Key)) return false;
        if (_items.Count > 0 && _items[0].Key == entry.Key) return false;

        int existing = -1;
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Key == entry.Key) { existing = i; break; }
        }
        if (existing >= 0) _items.RemoveAt(existing);

        _items.Insert(0, entry);
        while (_items.Count > Limit) _items.RemoveAt(_items.Count - 1);
        return true;
    }

    public Entry? Find(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        foreach (var item in _items) if (item.Key == key) return item;
        return null;
    }

    public void Clear() => _items.Clear();

    /// <summary>Dedup key for a native brush (tileset + tile id + the three flip bits).</summary>
    public static string KeyOf(NativeTileBrush? brush)
    {
        if (brush == null) return string.Empty;
        return $"n:{GameData.Name(brush.Background?.Name)}:{brush.TileId}:{brush.Flags}";
    }

    /// <summary>Dedup key for a legacy sprite-tile brush (sprite name + source rectangle).</summary>
    public static string KeyOf(UndertaleRoom.Tile? tile)
    {
        if (tile == null) return string.Empty;
        return $"s:{GameData.Name(tile.ObjectDefinition?.Name)}:{tile.SourceX},{tile.SourceY},{tile.Width},{tile.Height}";
    }
}

/// <summary>
/// P1-13's brush bar: the left side shows the current brush's actual image + text label, the right side has 8 clickable small cells = the recently used brushes.
/// Text alone is not enough (many tiles share a name), so the current brush must draw the real image; clicking a recent cell switches straight back.
/// </summary>
public sealed class BrushBar : Control
{
    /// <summary>Number of recent cells (aligned with <see cref="BrushHistory.Limit"/>).</summary>
    public const int SlotCount = BrushHistory.Limit;

    /// <summary>Side length of one cell (22px including padding).</summary>
    public const int SlotSize = 20;

    /// <summary>The i-th recent cell was clicked (0 = the most recent one).</summary>
    public event Action<int>? RecentClicked;

    private Bitmap? _current;
    private string _currentText = "Current brush: (none selected)";
    private readonly List<(Bitmap? Bmp, string Label)> _recent = new();
    private int _hoverSlot = -1;

    public BrushBar()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg1;
        ForeColor = Theme.TextDim;
        Font = Theme.UI(8f);
        Height = 30;
    }

    /// <summary>Preview image of the current brush (null = no brush).</summary>
    public Bitmap? CurrentImage => _current;

    /// <summary>One-line label for the current brush.</summary>
    public string CurrentText => _currentText;

    public int RecentCount => _recent.Count;

    public void SetCurrent(Bitmap? image, string? text)
    {
        if (!ReferenceEquals(_current, image))
        {
            _current?.Dispose();
            _current = image;
        }
        _currentText = string.IsNullOrEmpty(text) ? "Current brush: (none selected)" : text;
        Invalidate();
    }

    /// <summary>Sets the recent brush list (index 0 = most recent). Bitmaps are only borrowed, not owned (cached by the caller).</summary>
    public void SetRecent(IReadOnlyList<(Bitmap? Bmp, string Label)> items)
    {
        _recent.Clear();
        for (int i = 0; i < items.Count && i < SlotCount; i++) _recent.Add(items[i]);
        Invalidate();
    }

    /// <summary>Preview box for the current brush (shared by self-tests and hit testing).</summary>
    public Rectangle CurrentRect => new(2, 2, Height - 4, Height - 4);

    /// <summary>The i-th recent cell (0 = rightmost = most recent).</summary>
    public Rectangle SlotRect(int index)
    {
        int size = SlotSize;
        int right = Width - 4;
        int left = right - (index + 1) * (size + 2) + 2;
        return new Rectangle(left, (Height - size) / 2, size, size);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hover = -1;
        for (int i = 0; i < Math.Min(_recent.Count, SlotCount); i++)
        {
            if (SlotRect(i).Contains(e.Location)) { hover = i; break; }
        }
        if (hover != _hoverSlot)
        {
            _hoverSlot = hover;
            Cursor = hover >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverSlot >= 0)
        {
            _hoverSlot = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        for (int i = 0; i < Math.Min(_recent.Count, SlotCount); i++)
        {
            if (SlotRect(i).Contains(e.Location))
            {
                RecentClicked?.Invoke(i);
                return;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.Bg1)) g.FillRectangle(bg, ClientRectangle);

        var cur = CurrentRect;
        using (var frame = new Pen(Theme.Line)) g.DrawRectangle(frame, cur);
        if (_current != null)
        {
            var old = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_current, cur);
            g.InterpolationMode = old;
        }
        else
        {
            using var dim = new SolidBrush(Theme.TextDim);
            g.DrawString("?", Theme.UI(9f, FontStyle.Bold), dim, cur.X + 6, cur.Y + 4);
        }

        int slotsLeft = SlotRect(0).Left;
        var textRect = new Rectangle(cur.Right + 6, 0, Math.Max(1, slotsLeft - cur.Right - 10), Height);
        TextRenderer.DrawText(g, _currentText, Font, textRect, Theme.TextDim,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        for (int i = 0; i < SlotCount; i++)
        {
            var slot = SlotRect(i);
            bool has = i < _recent.Count;
            using (var bg = new SolidBrush(i == _hoverSlot ? Theme.Bg3 : Theme.Bg2))
                g.FillRectangle(bg, slot);
            using (var frame = new Pen(i == _hoverSlot ? Theme.Accent : Theme.Line))
                g.DrawRectangle(frame, slot);
            if (!has) continue;
            var bmp = _recent[i].Bmp;
            if (bmp != null)
            {
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(bmp, slot.X + 1, slot.Y + 1, slot.Width - 2, slot.Height - 2);
                g.InterpolationMode = old;
            }
            else
            {
                TextRenderer.DrawText(g, (i + 1).ToString(), Font, slot, Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _current?.Dispose();
        base.Dispose(disposing);
    }
}
