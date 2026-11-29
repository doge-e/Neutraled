using System.Drawing.Drawing2D;
using System.Globalization;

namespace NtlMapEdit;

/// <summary>
/// Story view: draws a story segment's command stream as a series of cards in code order (like Celeste's dialogue editor).
/// The entry point is "events" — DELTARUNE ch5 puts the whole story segment in object events (c_speaker / c_msgsetloc / c_walk…),
/// while ch1-ch4 use a series of global.msg[i] = stringsetloc(...). Both are readable end to end; switching objects across groups uses the object groups on the left.
/// </summary>
public sealed class StoryScriptDialog : Form
{
    private readonly List<StoryEvent> _events;
    private readonly FaceMap? _faces;
    private readonly GameData? _gd;
    private readonly Action<StoryCard, StoryEvent>? _openSource;

    private ComboBox _objBox = null!;
    private CheckBox _onlyDialogue = null!;
    private Label _count = null!;
    private StoryFlowPanel _flow = null!;
    private readonly Dictionary<(int Sprite, int Sub), Image?> _faceCache = new();

    public StoryScriptDialog(List<StoryEvent> events, FaceMap? faces, GameData? gd,
        Action<StoryCard, StoryEvent>? openSource = null)
    {
        _events = events ?? new List<StoryEvent>();
        _faces = faces;
        _gd = gd;
        _openSource = openSource;

        Text = "Story Script (cross-object dialogue flow)";
        Size = new Size(1180, 820);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        Theme.HideConsole();
        Theme.EnableDarkTitleBar(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Bg0,
            Padding = new Padding(10),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg0, WrapContents = false };
        bar.Controls.Add(new Label
        {
            Text = "Object: ", AutoSize = true, ForeColor = Theme.TextDim, Margin = new Padding(2, 8, 2, 0),
        });
        _objBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 320,
            BackColor = Theme.Bg2,
            ForeColor = Theme.Text,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 12, 0),
        };
        _objBox.Items.Add("(all objects in this room)");
        foreach (string name in _events.Select(e => e.ObjectName).Distinct(StringComparer.OrdinalIgnoreCase))
            _objBox.Items.Add(name);
        _objBox.SelectedIndex = 0;
        _objBox.SelectedIndexChanged += (_, _) => Rebuild();
        bar.Controls.Add(_objBox);

        _onlyDialogue = new CheckBox
        {
            Text = "Dialogue only", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 0, 0),
        };
        _onlyDialogue.CheckedChanged += (_, _) => Rebuild();
        bar.Controls.Add(_onlyDialogue);
        root.Controls.Add(bar, 0, 0);

        _flow = new StoryFlowPanel(this) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        root.Controls.Add(_flow, 0, 1);

        _count = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextDim,
            Text = "",
        };
        root.Controls.Add(_count, 0, 2);
        Controls.Add(root);

        Rebuild();
    }

    /// <summary>Card portrait (drawn with a data.win sprite frame, matching the game).</summary>
    internal Image? FaceOf(StoryCard card)
    {
        if (_gd == null || _faces == null || !card.HasFace) return null;
        var slot = _faces.Resolve(card.Fc, card.Fe);
        if (slot == null) return null;
        var (spr, sub) = slot.Value;
        if (_faceCache.TryGetValue((spr, sub), out var cached)) return cached;
        Image? img = null;
        try
        {
            if (spr >= 0 && spr < _gd.Data.Sprites.Count)
            {
                var bitmap = _gd.Frame(_gd.Data.Sprites[spr], sub);
                if (bitmap != null) img = Shrink(bitmap, 64);
            }
        }
        catch
        {
            img = null;
        }
        _faceCache[(spr, sub)] = img;
        return img;
    }

    private static Image Shrink(Bitmap src, int size)
    {
        if (src.Width <= 0 || src.Height <= 0) return src;
        double scale = Math.Min((double)size / src.Width, (double)size / src.Height);
        int w = Math.Max(1, (int)Math.Round(src.Width * scale));
        int h = Math.Max(1, (int)Math.Round(src.Height * scale));
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.Clear(Color.Transparent);
        g.DrawImage(src, new Rectangle((size - w) / 2, (size - h) / 2, w, h));
        return bmp;
    }

    internal void OpenSource(StoryCard card, StoryEvent ev) => _openSource?.Invoke(card, ev);

    private void Rebuild()
    {
        string wantObj = _objBox.SelectedIndex <= 0 ? "" : _objBox.SelectedItem as string ?? "";
        bool onlyDialogue = _onlyDialogue.Checked;

        var groups = new List<(StoryEvent Ev, List<StoryCard> Cards)>();
        int dialogue = 0, total = 0;
        foreach (var ev in _events)
        {
            if (wantObj.Length > 0 && !string.Equals(ev.ObjectName, wantObj, StringComparison.OrdinalIgnoreCase))
                continue;
            var cards = onlyDialogue
                ? ev.Cards.Where(c => c.Kind == StoryCardKind.Dialogue || c.Kind == StoryCardKind.Choice).ToList()
                : ev.Cards.ToList();
            if (cards.Count == 0) continue;
            groups.Add((ev, cards));
            total += cards.Count;
            dialogue += cards.Count(c => c.Kind == StoryCardKind.Dialogue);
        }

        _flow.SetGroups(groups);
        int objects = groups.Select(g => g.Ev.ObjectName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _count.Text = string.Format(CultureInfo.InvariantCulture,
            "{0} segments · {1} cards ({2} dialogue lines) · Source: vanilla event code of this room's objects. Double-click a card to open it in the vanilla dialogue editor.",
            groups.Count, total, dialogue);
        if (objects == 0) _count.Text = "This room has no dialogue flow to expand (pick another object or uncheck Dialogue only).";
    }
}

/// <summary>Story card stream: custom-drawn + scrollable. Each segment (object · event) draws a heading first, then the cards in code order.</summary>
internal sealed class StoryFlowPanel : Panel
{
    private readonly StoryScriptDialog _owner;
    private List<(StoryEvent Ev, List<StoryCard> Cards)> _groups = new();
    private readonly List<(Rectangle Rect, StoryCard Card, StoryEvent Ev, bool Header)> _hit = new();

    private const int CardH = 88;
    private const int CardGap = 8;
    private const int HeaderH = 26;

    public StoryFlowPanel(StoryScriptDialog owner)
    {
        _owner = owner;
        DoubleBuffered = true;
        AutoScroll = true;
        BackColor = Theme.Bg0;
        ResizeRedraw = true;
    }

    public void SetGroups(List<(StoryEvent Ev, List<StoryCard> Cards)> groups)
    {
        _groups = groups ?? new List<(StoryEvent, List<StoryCard>)>();
        AutoScrollPosition = new Point(0, 0);
        PerformLayout();
        Invalidate();
    }

    private int ContentHeight()
    {
        int h = 0;
        foreach (var (_, cards) in _groups) h += HeaderH + cards.Count * (CardH + CardGap) + 10;
        return Math.Max(h + 10, ClientSize.Height);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        AutoScrollMinSize = new Size(0, ContentHeight());
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg0);
        _hit.Clear();

        int width = Math.Max(280, ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 12);
        int y = -AutoScrollPosition.Y;
        using var fObj = Theme.UI(9f, FontStyle.Bold);
        using var fText = Theme.UI(10f);
        using var fSmall = Theme.Mono(7.5f);

        foreach (var (ev, cards) in _groups)
        {
            // Segment heading: object · event
            var hdr = new Rectangle(6, y, width, HeaderH);
            using (var b = new SolidBrush(Theme.Bg2)) g.FillRectangle(b, hdr);
            using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, new Rectangle(hdr.X, hdr.Y, 4, hdr.Height));
            TextRenderer.DrawText(g, ev.ObjectName + "  ·  " + HumanText.Event(ev.EventName) + " (" + ev.EventName + ")", fObj,
                new Rectangle(hdr.X + 12, hdr.Y + 4, width - 220, HeaderH - 6), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, cards.Count.ToString(CultureInfo.InvariantCulture) + " cards", fSmall,
                new Rectangle(hdr.X + width - 70, hdr.Y + 6, 60, HeaderH - 8), Theme.TextDim,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            _hit.Add((hdr, cards[0], ev, true));
            y += HeaderH + 6;

            foreach (var card in cards)
            {
                var rect = new Rectangle(6, y, width, CardH);
                DrawCard(g, rect, card, fText, fSmall);
                _hit.Add((rect, card, ev, false));
                y += CardH + CardGap;
            }
            y += 10;
        }

        if (_groups.Count == 0)
        {
            TextRenderer.DrawText(g, "(no cards to display)", Theme.UI(10f), new Rectangle(16, 16, width - 32, 40),
                Theme.TextDim, TextFormatFlags.Left);
        }
    }

    private void DrawCard(Graphics g, Rectangle rect, StoryCard card, Font fText, Font fSmall)
    {
        Color bar = card.Kind switch
        {
            StoryCardKind.Dialogue => Theme.Accent,
            StoryCardKind.Choice => Theme.Orange,
            StoryCardKind.Wait => Theme.TextDim,
            _ => Theme.Bg3,
        };
        using (var b = new SolidBrush(Theme.Bg1)) g.FillRectangle(b, rect);
        using (var b = new SolidBrush(bar)) g.FillRectangle(b, new Rectangle(rect.X, rect.Y, 4, rect.Height));

        int x = rect.X + 14;
        int textW = rect.Width - 28;

        if (card.Kind == StoryCardKind.Dialogue && card.HasFace)
        {
            var face = _owner.FaceOf(card);
            var faceRect = new Rectangle(rect.X + 12, rect.Y + (rect.Height - 56) / 2, 56, 56);
            if (face != null)
            {
                g.DrawImage(face, faceRect);
            }
            else
            {
                using var b = new SolidBrush(Theme.Bg3);
                g.FillRectangle(b, faceRect);
            }
            x = faceRect.Right + 12;
            textW = rect.Right - x - 14;
        }

        string title;
        switch (card.Kind)
        {
            case StoryCardKind.Dialogue:
                title = (card.Speaker.Length > 0 ? card.Speaker : "(unknown speaker)") +
                        (card.Fe >= 0 ? "  \\E" + card.Fe.ToString(CultureInfo.InvariantCulture) : "");
                break;
            case StoryCardKind.Choice:
                title = "Options";
                break;
            case StoryCardKind.Wait:
                title = "Wait " + card.Args;
                break;
            default:
                title = card.Command;
                break;
        }

        TextRenderer.DrawText(g, title, fSmall, new Rectangle(x, rect.Y + 8, textW, 16),
            card.Kind == StoryCardKind.Choice ? Theme.Orange : Theme.TextDim,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        string body = card.Kind switch
        {
            StoryCardKind.Dialogue => card.Player,
            StoryCardKind.Choice => card.Player,
            StoryCardKind.Wait => "…",
            _ => card.Args,
        };
        if (body.Length == 0) body = "(empty)";
        TextRenderer.DrawText(g, body, fText, new Rectangle(x, rect.Y + 26, textW, rect.Height - 48),
            card.Kind == StoryCardKind.Action ? Theme.TextDim : Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix);

        string foot = string.Format(CultureInfo.InvariantCulture, "line {0}", card.CodeLine);
        if (card.Key.Length > 0) foot += "  ·  " + card.Key;
        TextRenderer.DrawText(g, foot, fSmall, new Rectangle(x, rect.Bottom - 20, textW, 16), Theme.TextDim,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var hit = HitAt(e.Location);
        if (hit != null && !hit.Value.Header) _owner.OpenSource(hit.Value.Card, hit.Value.Ev);
    }

    private (Rectangle Rect, StoryCard Card, StoryEvent Ev, bool Header)? HitAt(Point pt)
    {
        foreach (var h in _hit)
        {
            if (h.Rect.Contains(pt)) return h;
        }
        return null;
    }
}
