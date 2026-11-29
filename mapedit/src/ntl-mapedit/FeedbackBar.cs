using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// P1-9: ring-buffer hint area for operation feedback.
///
/// The status bar has only one line, so consecutive operations overwrite each other — "autotile stitch fix: 12 tiles" is often replaced by the very next
/// "placed 1 instance" message. This control docks to the bottom of the canvas, keeps the most recent hints (5 by default),
/// fades out old entries over time, and a click opens the full operation log (modeless).
///
/// WinForms child controls have no real translucent background (that needs window-level layering), so visually it is "dark strip + fading text",
/// not true alpha blending; it does not block the mouse (it is a child control of the host control, occupies only the bottom strip, and stays clickable).
/// </summary>
public sealed class FeedbackBar : Control
{
    /// <summary>One hint. At is local time, used for fading and sorting.</summary>
    public sealed class Entry
    {
        public Entry(string text, DateTime at)
        {
            Text = text;
            At = at;
        }

        public string Text { get; }
        public DateTime At { get; }
        public override string ToString() => $"{At:HH:mm:ss}  {Text}";
    }

    /// <summary>How many hints are shown at once (beyond that, the oldest fades out first).</summary>
    public int MaxVisible { get; set; } = 5;

    /// <summary>How many entries the full log keeps (so long editing sessions cannot grow without bound).</summary>
    public int LogCapacity { get; set; } = 120;

    /// <summary>Hold time with no fading at all (seconds).</summary>
    public double HoldSeconds { get; set; } = 6d;

    /// <summary>Fade-out duration (seconds): a linear fade after HoldSeconds, then the entry is removed.</summary>
    public double FadeSeconds { get; set; } = 6d;

    /// <summary>Height of one line (pixels, including line spacing).</summary>
    public int LineHeight { get; set; } = 17;

    /// <summary>Clicking the overlay requests the full log (EditorForm shows a modeless window).</summary>
    public event Action? ExpandRequested;

    private readonly List<Entry> _entries = new();   // Ascending by time, the last one is the newest
    private readonly List<Entry> _log = new();
    private readonly System.Windows.Forms.Timer _timer = new();

    public FeedbackBar()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(8.5f);
        Height = 20;
        Visible = false;
        Cursor = Cursors.Hand;
        _timer.Interval = 200;
        _timer.Tick += (s, e) => { if (PruneExpired(DateTime.UtcNow)) Invalidate(); };
    }

    /// <summary>Entries still alive (ascending: oldest to newest).</summary>
    public IReadOnlyList<Entry> Entries => _entries;

    /// <summary>Full operation log (ascending).</summary>
    public IReadOnlyList<Entry> Log => _log;

    /// <summary>Number of hints currently displayed.</summary>
    public int ActiveCount => _entries.Count;

    public void Push(string? text) => Push(text, DateTime.UtcNow);

    /// <summary>Push with a timestamp (self-tests drive fading with fixed times instead of the real clock).</summary>
    public void Push(string? text, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var entry = new Entry(text.Trim(), now);

        // Repeated identical hints (e.g. one per tile while dragging) do not flood the bar: they merge into the newest entry and refresh its time.
        if (_entries.Count > 0 && _entries[^1].Text == entry.Text)
        {
            _entries[^1] = entry;
        }
        else
        {
            _entries.Add(entry);
        }

        if (_log.Count == 0 || _log[^1].Text != entry.Text || (now - _log[^1].At).TotalSeconds > 2d)
            _log.Add(entry);
        while (_log.Count > LogCapacity) _log.RemoveAt(0);

        PruneExpired(now);
        ApplyLayout();
        if (!Visible) Visible = true;
        if (!_timer.Enabled) _timer.Start();
        Invalidate();
    }

    /// <summary>Removes entries that have fully faded out; returns whether anything changed.</summary>
    public bool PruneExpired(DateTime now)
    {
        double life = HoldSeconds + FadeSeconds;
        int before = _entries.Count;
        _entries.RemoveAll(e => (now - e.At).TotalSeconds > life);
        if (_entries.Count != before)
        {
            ApplyLayout();
            if (_entries.Count == 0)
            {
                _timer.Stop();
                Visible = false;
            }
            return true;
        }
        return false;
    }

    /// <summary>Clears the active hints currently shown (the log is kept for the "operation log" window).</summary>
    public void ClearActive()
    {
        _entries.Clear();
        _timer.Stop();
        Visible = false;
        ApplyLayout();
        Invalidate();
    }

    /// <summary>Clears the full operation log (used by the "Clear" button in the "operation log" window).</summary>
    public void ClearLog() => _log.Clear();

    /// <summary>Full reset: active hints and the log are cleared together.</summary>
    public void Clear()
    {
        _entries.Clear();
        _log.Clear();
        _timer.Stop();
        Visible = false;
        ApplyLayout();
        Invalidate();
    }

    /// <summary>Joins the recent hints into one line (newest first), for tooltips and self-tests.</summary>
    public string ComposeText(string separator = " ｜ ", int maxChars = 0)
    {
        if (_entries.Count == 0) return string.Empty;
        var parts = new List<string>();
        for (int i = _entries.Count - 1; i >= 0; i--) parts.Add(_entries[i].Text);
        string text = string.Join(separator, parts);
        if (maxChars > 0 && text.Length > maxChars)
        {
            int cut = Math.Max(1, maxChars - 1);
            text = text.Substring(0, cut) + "…";
        }
        return text;
    }

    /// <summary>Computes the height from the current count (the parent control docks it to the bottom).</summary>
    private void ApplyLayout()
    {
        int rows = Math.Min(Math.Max(_entries.Count, 1), MaxVisible);
        int h = rows * LineHeight + 6;
        if (Height != h) Height = h;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) ExpandRequested?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        // Dark background (pseudo-translucent: over the canvas it looks like a dimmed strip).
        using (var bg = new SolidBrush(Color.FromArgb(238, Theme.Bg0)))
            g.FillRectangle(bg, ClientRectangle);
        using (var line = new Pen(Theme.Line))
            g.DrawLine(line, 0, 0, Width, 0);
        using (var accent = new SolidBrush(Theme.Accent))
            g.FillRectangle(accent, 0, 0, 3, Height);

        if (_entries.Count == 0) return;

        DateTime now = DateTime.UtcNow;
        double hold = HoldSeconds;
        double fade = Math.Max(0.001, FadeSeconds);
        int rows = Math.Min(_entries.Count, MaxVisible);
        int start = _entries.Count - rows;
        var rect = new Rectangle(10, 3, Math.Max(1, Width - 20), LineHeight);

        using var font = Theme.UI(8.5f);
        using var boldFont = Theme.UI(8.5f, FontStyle.Bold);
        for (int i = start; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            double age = Math.Max(0d, (now - entry.At).TotalSeconds);
            int alpha = 255;
            if (age > hold)
                alpha = (int)Math.Clamp(255d * (1d - (age - hold) / fade), 30d, 255d);
            bool newest = i == _entries.Count - 1;
            Color color = newest
                ? Color.FromArgb(alpha, Theme.Text)
                : Color.FromArgb(alpha, Theme.TextDim);
            TextRenderer.DrawText(g, entry.Text, newest ? boldFont : font, rect, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            rect.Offset(0, LineHeight);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Full operation log window (modeless; closing only hides it, so it can be reopened easily).</summary>
internal sealed class FeedbackLogDialog : Form
{
    private readonly ListBox _list = new();
    private readonly Button _clearBtn = new();
    private readonly Label _hint = new();

    public FeedbackLogDialog()
    {
        Text = "Action log";
        ClientSize = new Size(520, 300);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        StartPosition = FormStartPosition.Manual;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _hint.SetBounds(12, 8, 496, 18);
        _hint.Text = "Recent action hints (newest at the bottom). Closing this window only hides it; the log is preserved.";
        Controls.Add(_hint);

        _list.SetBounds(12, 30, 496, 220);
        _list.DrawMode = DrawMode.OwnerDrawFixed;
        _list.ItemHeight = 18;
        _list.BackColor = Theme.Bg2;
        _list.ForeColor = Theme.Text;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.DrawItem += (s, e) =>
        {
            if (e.Index < 0 || e.Index >= _list.Items.Count) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(selected ? Theme.Bg3 : Theme.Bg2))
                e.Graphics.FillRectangle(bg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, _list.Items[e.Index]?.ToString() ?? string.Empty, Theme.Mono(8.5f),
                e.Bounds, selected ? Theme.Text : Theme.TextDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        Controls.Add(_list);

        _clearBtn.SetBounds(436, 260, 72, 26);
        _clearBtn.Text = "Clear";
        _clearBtn.DialogResult = DialogResult.None;
        Theme.StyleButton(_clearBtn);
        _clearBtn.Click += (s, e) => { _list.Items.Clear(); ClearRequested?.Invoke(); };
        Controls.Add(_clearBtn);
    }

    /// <summary>Refreshes the list from the full log (keeps the scroll position so new entries stay visible).</summary>
    /// <summary>Raised when the user clicks "Clear": lets the outside clear the full log held by FeedbackBar too.</summary>
    public event Action? ClearRequested;

    public void SetEntries(IReadOnlyList<FeedbackBar.Entry> entries)
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var entry in entries) _list.Items.Add(entry);
            if (_list.Items.Count > 0) _list.TopIndex = Math.Max(0, _list.Items.Count - 8);
        }
        finally
        {
            _list.EndUpdate();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Modeless panel: clicking X only hides it, it is not destroyed (so it can be reopened right away).
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
    }

    /// <summary>
    /// PER-MONITOR V2: when the window moves to a monitor with another scale (or the system scale changes), WinForms in base
    /// resizes and repositions it to the suggested rectangle. Measured (with a forged WM_DPICHANGED probe): on entry to this method Bounds is still the old value,
    /// and only becomes the new suggested rectangle after base returns, so the clamping must come after base and must not read a size that "has not settled yet".
    /// Moves only when out of bounds (if it is inside, the user's placement is kept rather than snapped back to the canvas bottom-right).
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed || !IsHandleCreated) return;
        var target = WindowPlacementClamp.ClampInto(Bounds, Screen.FromControl(this).WorkingArea);
        if (target.Location != Location) Location = target.Location;
    }
}
