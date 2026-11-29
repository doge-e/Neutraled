using System.Drawing;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Code box with line numbers, directly editable, with a toggleable soft wrap.
///
/// Why not use an off-the-shelf control: MER used to use a read-only TextBox with a horizontal scrollbar, so long lines had to be dragged left and right to read,
/// and could not be edited either. Here "view" and "edit" are merged into a single control: the left side draws line numbers itself (following the scroll), the right side is an editable
/// TextBox, with the wrap switch on by default.
///
/// The line numbers use the real coordinates from <see cref="TextBoxBase.GetFirstCharIndexFromLine"/> +
/// <see cref="Control.GetPositionFromCharIndex"/>, so they are **accurate even with soft wrap**:
/// when one logical line folds into three, the number is drawn only at its first line, matching what the editor shows.
/// </summary>
public sealed class CodeEditor : UserControl
{
    /// <summary>Inner TextBox: TextBoxBase's scroll event is protected, so we have to intercept window messages ourselves,
    /// otherwise the line-number gutter is not repainted while scrolling and the numbers drift out of sync with the code.</summary>
    private sealed class CodeBox : TextBox
    {
        public event EventHandler? Scrolled;
        /// <summary>Ctrl+wheel: returns true when handled (do not scroll).</summary>
        public Func<int, bool>? ZoomWheel;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A // WM_MOUSEWHEEL
                && (ModifierKeys & Keys.Control) == Keys.Control
                && ZoomWheel != null)
            {
                int delta = (short)((long)m.WParam >> 16);
                if (ZoomWheel(delta)) return;   // Swallow the message so the view does not also scroll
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
    // Wrap by default (readability first): decompiled text is one statement per line, but a statement itself can be long (a stringsetloc key,
    // a long condition); without wrapping you can only read by dragging horizontally, and what the user sees is a fragment starting in the middle of a string.
    // When line-by-line alignment with UTMT is needed, just untick "Word wrap" (only then is a horizontal scrollbar provided).
    private bool _wordWrap = true;
    private bool _loading;

    /// <summary>Code font size (points). Changed by Ctrl+wheel or <see cref="StepFontSize"/>; the line-number size follows 2 points smaller, floor 6.</summary>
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
        // Without wrapping we must provide a horizontal scrollbar, otherwise long lines are hard-clipped (TextBox without wrapping and without a horizontal scrollbar = text you cannot see).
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
        _tip.SetToolTip(_gutter, "Line numbers (with soft wrap only the first visual row of a logical line is numbered)");
        _tip.SetToolTip(_edit, "Ctrl+wheel zooms the font size");

        Controls.Add(_edit);
        Controls.Add(_gutter);
    }

    /// <summary>Content has been changed by the user (used for the "unsaved" hint and the close confirmation).</summary>
    public bool Dirty { get; set; }

    /// <summary>Text changed (not raised when the program loads text).</summary>
    public event EventHandler? Changed;

    /// <summary>Code to display/edit. Setting it does not mark Dirty.</summary>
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

    /// <summary>Soft-wrap switch. When on, long lines wrap (no horizontal scrollbar any more).</summary>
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

    /// <summary>Selects and scrolls to the first needle (used for locating dialogue lines in the code).</summary>
    public bool SelectFirst(string? needle)
    {
        if (string.IsNullOrEmpty(needle)) return false;
        int idx = _edit.Text.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return false;
        _edit.Select(idx, Math.Min(needle.Length, 200));
        _edit.ScrollToCaret();
        return true;
    }

    /// <summary>Zoom the font size (Ctrl+wheel / toolbar button). Range 7-22 points; returns whether it changed.</summary>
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

    /// <summary>Line the caret is currently on (1-based).</summary>
    public int CaretLine => _edit.GetLineFromCharIndex(_edit.SelectionStart) + 1;

    public int LineCount => _edit.Lines.Length;

    private void EditKeyDown(object? sender, KeyEventArgs e)
    {
        // Tab indent: TextBox moves the focus by default, but in a code box Tab must insert a tab character.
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
        int lineH = Math.Max(1, _edit.Font.Height);   // Match the code line height so line numbers do not drift when the font size changes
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
