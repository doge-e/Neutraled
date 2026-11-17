using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// P1-13 的「最近用过的 8 个笔刷」——纯内存状态（退出不保留，任务描述要求如此）。
///
/// 历史项存的是笔刷本身（原生 = <see cref="NativeTileBrush"/>，旧式精灵图块 = <see cref="UndertaleRoom.Tile"/> 副本），
/// 所以点一下就能直接切回去，不需要再走一遍调色板。缩略图由界面层缓存（这里只管逻辑）。
/// </summary>
public sealed class BrushHistory
{
    /// <summary>历史上限。</summary>
    public const int Limit = 8;

    /// <summary>一个历史项。</summary>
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

        /// <summary>去重键（同一格 / 同一精灵区域视为同一笔刷）。</summary>
        public string Key { get; }

        /// <summary>给人看的一行说明。</summary>
        public string Label { get; }

        /// <summary>true = 原生瓦片笔刷；false = 旧式精灵图块笔刷。</summary>
        public bool Native { get; }

        public NativeTileBrush? NativeBrush { get; }
        public UndertaleRoom.Tile? Tile { get; }
    }

    private readonly List<Entry> _items = new();

    /// <summary>历史（最新在前）。</summary>
    public IReadOnlyList<Entry> Items => _items;

    public int Count => _items.Count;

    /// <summary>
    /// 记录一次使用：已在首位返回 false（无变化）；已存在则移到首位；否则插入首位并截断到 <see cref="Limit"/>。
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

    /// <summary>原生笔刷的去重键（tileset + tile id + 三个翻转位）。</summary>
    public static string KeyOf(NativeTileBrush? brush)
    {
        if (brush == null) return string.Empty;
        return $"n:{GameData.Name(brush.Background?.Name)}:{brush.TileId}:{brush.Flags}";
    }

    /// <summary>旧式精灵图块笔刷的去重键（精灵名 + 源矩形）。</summary>
    public static string KeyOf(UndertaleRoom.Tile? tile)
    {
        if (tile == null) return string.Empty;
        return $"s:{GameData.Name(tile.ObjectDefinition?.Name)}:{tile.SourceX},{tile.SourceY},{tile.Width},{tile.Height}";
    }
}

/// <summary>
/// P1-13 的笔刷条：左侧显示当前笔刷的实际图像 + 文字说明，右侧 8 个可点的小格子 = 最近用过的笔刷。
/// 文字名不够用（同名图块很多），所以当前笔刷必须画真图；最近格子点一下就切回去。
/// </summary>
public sealed class BrushBar : Control
{
    /// <summary>最近格子数量（与 <see cref="BrushHistory.Limit"/> 对齐）。</summary>
    public const int SlotCount = BrushHistory.Limit;

    /// <summary>单个格子边长（含内边距共 22px）。</summary>
    public const int SlotSize = 20;

    /// <summary>点了第 i 个最近格子（0 = 最近一个）。</summary>
    public event Action<int>? RecentClicked;

    private Bitmap? _current;
    private string _currentText = "当前笔刷：（未选择）";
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

    /// <summary>当前笔刷的预览图（null = 没有笔刷）。</summary>
    public Bitmap? CurrentImage => _current;

    /// <summary>当前笔刷的一行说明。</summary>
    public string CurrentText => _currentText;

    public int RecentCount => _recent.Count;

    public void SetCurrent(Bitmap? image, string? text)
    {
        if (!ReferenceEquals(_current, image))
        {
            _current?.Dispose();
            _current = image;
        }
        _currentText = string.IsNullOrEmpty(text) ? "当前笔刷：（未选择）" : text;
        Invalidate();
    }

    /// <summary>设置最近笔刷列表（index 0 = 最近）。只借用位图，不接管所有权（由调用方缓存）。</summary>
    public void SetRecent(IReadOnlyList<(Bitmap? Bmp, string Label)> items)
    {
        _recent.Clear();
        for (int i = 0; i < items.Count && i < SlotCount; i++) _recent.Add(items[i]);
        Invalidate();
    }

    /// <summary>当前笔刷预览框（自测与命中测试共用）。</summary>
    public Rectangle CurrentRect => new(2, 2, Height - 4, Height - 4);

    /// <summary>第 i 个最近格子（0 = 最右 = 最近）。</summary>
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
