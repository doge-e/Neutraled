using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// P1-9：操作反馈的环形提示区。
///
/// 状态栏只有一行，连续操作会互相覆盖——「自动拼接修正 12 格」常常被紧跟的下一条
/// 「已放置 1 个实体」冲掉。这个控件贴在画布底部，保留最近几条提示（默认 5 条），
/// 按时间淡出旧条目，点击可以打开完整的操作记录（非模态）。
///
/// WinForms 子控件没有真正的半透明背景（要窗口级分层），所以视觉上是「深色贴条 + 文字淡出」，
/// 不是真 alpha 混合；不遮挡鼠标（它是 Ctrl 的子控件，只占底部一条，可点）。
/// </summary>
public sealed class FeedbackBar : Control
{
    /// <summary>一条提示。At 是本地时间，用于淡出与排序。</summary>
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

    /// <summary>同时最多显示几条（超过时最旧的先淡出）。</summary>
    public int MaxVisible { get; set; } = 5;

    /// <summary>完整记录最多留几条（防止长时间编辑无限增长）。</summary>
    public int LogCapacity { get; set; } = 120;

    /// <summary>完全不淡出的保持时长（秒）。</summary>
    public double HoldSeconds { get; set; } = 6d;

    /// <summary>淡出时长（秒）：HoldSeconds 之后线性变淡，结束后移除。</summary>
    public double FadeSeconds { get; set; } = 6d;

    /// <summary>单行高度（像素，含行距）。</summary>
    public int LineHeight { get; set; } = 17;

    /// <summary>点一下浮层 → 请求打开完整记录（EditorForm 挂非模态窗口）。</summary>
    public event Action? ExpandRequested;

    private readonly List<Entry> _entries = new();   // 按时间升序，最后一条最新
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

    /// <summary>当前还活着的条目（升序：最旧 → 最新）。</summary>
    public IReadOnlyList<Entry> Entries => _entries;

    /// <summary>完整操作记录（升序）。</summary>
    public IReadOnlyList<Entry> Log => _log;

    /// <summary>当前显示条数。</summary>
    public int ActiveCount => _entries.Count;

    public void Push(string? text) => Push(text, DateTime.UtcNow);

    /// <summary>带时间戳的推送（自测用固定时间驱动淡出，不依赖真实时钟）。</summary>
    public void Push(string? text, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var entry = new Entry(text.Trim(), now);

        // 同一条提示连续出现（例如拖动时每格都喊一次）不刷屏：合并到最新一条并刷新时间。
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

    /// <summary>移除已淡出完的条目，返回是否有变化。</summary>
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

    /// <summary>清空当前显示的活动提示（记录保留，供「操作记录」窗口查看）。</summary>
    public void ClearActive()
    {
        _entries.Clear();
        _timer.Stop();
        Visible = false;
        ApplyLayout();
        Invalidate();
    }

    /// <summary>清空完整操作记录（「操作记录」窗口里的「清空」按钮用）。</summary>
    public void ClearLog() => _log.Clear();

    /// <summary>全部重置：活动提示与记录一起清空。</summary>
    public void Clear()
    {
        _entries.Clear();
        _log.Clear();
        _timer.Stop();
        Visible = false;
        ApplyLayout();
        Invalidate();
    }

    /// <summary>把最近的提示合成一行（最新在前），用于 tooltip 与自测。</summary>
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

    /// <summary>按当前条数算高度（父控件负责把它贴到底部）。</summary>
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
        // 深色底（近似半透明：在画布上看是一条压暗的贴条）。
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

/// <summary>完整操作记录窗口（非模态，关闭只是隐藏，方便反复查看）。</summary>
internal sealed class FeedbackLogDialog : Form
{
    private readonly ListBox _list = new();
    private readonly Button _clearBtn = new();
    private readonly Label _hint = new();

    public FeedbackLogDialog()
    {
        Text = "操作记录";
        ClientSize = new Size(520, 300);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        StartPosition = FormStartPosition.Manual;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _hint.SetBounds(12, 8, 496, 18);
        _hint.Text = "最近的操作提示（新的在下面）。关闭这个窗口只是隐藏它，记录仍保留。";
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
        _clearBtn.Text = "清空";
        _clearBtn.DialogResult = DialogResult.None;
        Theme.StyleButton(_clearBtn);
        _clearBtn.Click += (s, e) => { _list.Items.Clear(); ClearRequested?.Invoke(); };
        Controls.Add(_clearBtn);
    }

    /// <summary>用当前完整记录刷新列表（滚动条保持在新条目可见）。</summary>
    /// <summary>用户点「清空」时触发：让外部把 FeedbackBar 的完整记录也一起清掉。</summary>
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
        // 非模态面板：用户点 X 只是隐藏，不销毁（下次还能立刻再打开）。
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
    /// PER-MONITOR V2：窗口跨到另一块不同缩放的屏幕（或系统缩放被改）时，WinForms 在 base 里
    /// 按系统建议矩形重设尺寸与位置。实测（伪造 WM_DPICHANGED 探针）：进入本方法时 Bounds 仍是旧值、
    /// 只有 base 返回后才变成新建议矩形，因此夹取必须放在 base 之后，不能读「还没稳定的尺寸」。
    /// 只在越界时移动（不越界就保持用户当前的摆放，不吸附回画布右下角）。
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed || !IsHandleCreated) return;
        var target = WindowPlacementClamp.ClampInto(Bounds, Screen.FromControl(this).WorkingArea);
        if (target.Location != Location) Location = target.Location;
    }
}
