using System.Drawing;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 带行号、可直接编辑、可切换软换行的代码框。
///
/// 为什么不用现成组件：MER 原来用的是只读 TextBox + 横向滚动条，长行读起来要一直左右拖，
/// 也没法改。这里把「看」和「改」合成一个控件：左边自绘行号（跟着滚动走），右边是可编辑的
/// TextBox，换行开关默认打开。
///
/// 行号用的是 <see cref="TextBoxBase.GetFirstCharIndexFromLine"/> +
/// <see cref="Control.GetPositionFromCharIndex"/> 的真实坐标，所以**软换行时也准确**：
/// 一个逻辑行折成三行时，行号只画在它第一行的位置，与编辑器里的表现一致。
/// </summary>
public sealed class CodeEditor : UserControl
{
    /// <summary>内部 TextBox：TextBoxBase 的滚动事件是 protected，只能自己拦窗口消息，
    /// 否则滚动时行号栏不重绘、行号会与代码错位。</summary>
    private sealed class CodeBox : TextBox
    {
        public event EventHandler? Scrolled;
        /// <summary>Ctrl+滚轮：返回 true 表示已处理（不要滚动）。</summary>
        public Func<int, bool>? ZoomWheel;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A // WM_MOUSEWHEEL
                && (ModifierKeys & Keys.Control) == Keys.Control
                && ZoomWheel != null)
            {
                int delta = (short)((long)m.WParam >> 16);
                if (ZoomWheel(delta)) return;   // 吞掉消息，避免同时滚动
            }
            base.WndProc(ref m);
            switch (m.Msg)
            {
                case 0x0115: // WM_VSCROLL
                case 0x020A: // WM_MOUSEWHEEL
                case 0x0100: // WM_KEYDOWN
                case 0x0201: // WM_LBUTTONDOWN
                    Scrolled?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
    }

    private readonly Panel _gutter = new();
    private readonly CodeBox _edit = new();
    private Font _numFont = Theme.Mono(8f);
    private Font _codeFont = Theme.Mono(10f);
    private readonly ToolTip _tip = new();
    // 默认折行（可读优先）：反编译文本一条语句一行，但语句本身可能很长（stringsetloc 的 key、
    // 长条件），不折行就只能横向拖着读，用户看到的是「从字符串中间开始」的残行。
    // 需要与 UTMT 逐行对齐时，取消勾选「自动换行」即可（那时才给横向滚动条）。
    private bool _wordWrap = true;
    private bool _loading;

    /// <summary>代码字号（点）。Ctrl+滚轮或 <see cref="StepFontSize"/> 改，行号字号跟着差 2 点下限 6。</summary>
    public float FontSize => _codeFont.SizeInPoints;

    public CodeEditor()
    {
        BackColor = Theme.Bg1;
        _gutter.Dock = DockStyle.Left;
        _gutter.Width = 44;
        _gutter.BackColor = Theme.Bg2;
        _gutter.Paint += GutterPaint;

        _edit.Dock = DockStyle.Fill;
        _edit.Multiline = true;
        _edit.AcceptsReturn = true;
        _edit.AcceptsTab = true;
        _edit.WordWrap = _wordWrap;
        // 不折行时必须给横向滚动条，否则长行会被硬裁掉（TextBox 不折行且无横向滚动 = 文本看不见）。
        _edit.ScrollBars = _wordWrap ? ScrollBars.Vertical : ScrollBars.Both;
        _edit.Font = _codeFont;
        _edit.BackColor = Theme.Bg1;
        _edit.ForeColor = Theme.Text;
        _edit.BorderStyle = BorderStyle.None;
        _edit.TextChanged += (s, e) =>
        {
            UpdateGutterWidth();
            _gutter.Invalidate();
            if (!_loading) Dirty = true;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _edit.Scrolled += (s, e) => _gutter.Invalidate();
        _edit.Resize += (s, e) => _gutter.Invalidate();
        _edit.KeyDown += EditKeyDown;
        _edit.ZoomWheel = delta => StepFontSize(delta > 0 ? 0.5f : -0.5f);
        _tip.SetToolTip(_gutter, "行号（软换行时只标在逻辑行的第一行）");
        _tip.SetToolTip(_edit, "Ctrl+滚轮可缩放字号");

        Controls.Add(_edit);
        Controls.Add(_gutter);
    }

    /// <summary>内容被用户改动过（用于「未保存」提示与关闭确认）。</summary>
    public bool Dirty { get; set; }

    /// <summary>文本变化（程序 load 时不触发）。</summary>
    public event EventHandler? Changed;

    /// <summary>要显示/编辑的代码。设置时不会把 Dirty 弄脏。</summary>
    public override string Text
    {
        get => _edit.Text;
        set
        {
            _loading = true;
            try { _edit.Text = value ?? ""; }
            finally { _loading = false; }
            Dirty = false;
            UpdateGutterWidth();
            _gutter.Invalidate();
        }
    }

    public bool ReadOnly2
    {
        get => _edit.ReadOnly;
        set { _edit.ReadOnly = value; _edit.BackColor = value ? Theme.Bg2 : Theme.Bg1; }
    }

    /// <summary>软换行开关。打开后长行折行显示（不再有横向滚动条）。</summary>
    public bool WordWrap
    {
        get => _wordWrap;
        set
        {
            _wordWrap = value;
            _edit.WordWrap = value;
            _edit.ScrollBars = value ? ScrollBars.Vertical : ScrollBars.Both;
            _gutter.Invalidate();
        }
    }

    /// <summary>选中并滚动到第一处 needle（对白行 → 代码定位用）。</summary>
    public bool SelectFirst(string? needle)
    {
        if (string.IsNullOrEmpty(needle)) return false;
        int idx = _edit.Text.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return false;
        _edit.Select(idx, Math.Min(needle.Length, 200));
        _edit.ScrollToCaret();
        return true;
    }

    /// <summary>缩放字号（Ctrl+滚轮 / 工具栏按钮）。范围 7–22 点，返回是否变化。</summary>
    public bool StepFontSize(float delta)
    {
        float next = Math.Clamp((float)Math.Round(_codeFont.SizeInPoints + delta, 1), 7f, 22f);
        if (Math.Abs(next - _codeFont.SizeInPoints) < 0.01f) return false;
        var oldCode = _codeFont;
        var oldNum = _numFont;
        _codeFont = Theme.Mono(next);
        _numFont = Theme.Mono(Math.Max(6f, next - 2.5f));
        _edit.Font = _codeFont;
        oldCode.Dispose();
        oldNum.Dispose();
        UpdateGutterWidth();
        _gutter.Invalidate();
        _edit.Invalidate();
        return true;
    }

    /// <summary>当前光标所在行（1 起）。</summary>
    public int CaretLine => _edit.GetLineFromCharIndex(_edit.SelectionStart) + 1;

    public int LineCount => _edit.Lines.Length;

    private void EditKeyDown(object? sender, KeyEventArgs e)
    {
        // Tab 缩进：TextBox 默认会跳焦点，代码框里必须是插入制表符。
        if (e.KeyCode == Keys.Tab && !e.Shift && !e.Control && !e.Alt)
        {
            int start = _edit.SelectionStart;
            _edit.SelectedText = "    ";
            _edit.SelectionStart = start + 4;
            e.SuppressKeyPress = true;
        }
    }

    private void UpdateGutterWidth()
    {
        int digits = Math.Max(2, LineCount.ToString().Length);
        int w = TextRenderer.MeasureText(new string('9', digits), _numFont).Width + 12;
        if (w != _gutter.Width) _gutter.Width = w;
    }

    private void GutterPaint(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg2);
        var lines = _edit.Lines;
        int viewH = _edit.ClientSize.Height;
        int lineH = Math.Max(1, _edit.Font.Height);   // 对齐代码行高，字号变化时行号不错位
        int dy = (lineH - _numFont.Height) / 2;
        var fmt = TextFormatFlags.NoPadding | TextFormatFlags.Right;
        for (int i = 0; i < lines.Length; i++)
        {
            int ci = _edit.GetFirstCharIndexFromLine(i);
            if (ci < 0) break;
            var pt = _edit.GetPositionFromCharIndex(ci);
            if (pt.Y > viewH) break;
            if (pt.Y < -lineH * 2) continue;
            var rect = new Rectangle(2, pt.Y + dy, _gutter.Width - 6, lineH);
            TextRenderer.DrawText(g, (i + 1).ToString(), _numFont, rect, Theme.TextDim, fmt);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tip.Dispose(); _numFont.Dispose(); _codeFont.Dispose(); }
        base.Dispose(disposing);
    }
}
