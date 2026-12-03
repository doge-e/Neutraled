using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Dark code editor: syntax coloring + line numbers + autocompletion (Ctrl+Space).
///
/// Why not reuse <see cref="CodeEditor"/>: that one is a plain TextBox and cannot color per span,
/// so it is only good for displaying decompiled text. Here NTL Script / GML must be edited, which needs coloring and completion, so
/// a RichTextBox-based version was written.
///
/// Line numbers are still custom-drawn: <see cref="RichTextBox.GetPositionFromCharIndex"/> returns **client-area** coordinates,
/// which change with scrolling, so line numbers still line up after wrapping, horizontal scrolling or font zoom; with soft wrap the number is drawn only on the first visual line of a logical line.
/// </summary>
public sealed class CodeTextEditor : UserControl
{
    private const int WM_SETREDRAW = 0x000B;
    private const int EM_GETSCROLLPOS = 0x04DD;
    private const int EM_SETSCROLLPOS = 0x04DE;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref NativePoint lParam);

    /// <summary>The scroll event is protected, so window messages must be intercepted here; otherwise the line-number gutter does not repaint while scrolling.</summary>
    private sealed class HiBox : RichTextBox
    {
        public event EventHandler? Scrolled;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            switch (m.Msg)
            {
                case 0x0115:   // WM_VSCROLL
                case 0x0114:   // WM_HSCROLL
                case 0x020A:   // WM_MOUSEWHEEL
                case 0x0100:   // WM_KEYDOWN
                case 0x0201:   // WM_LBUTTONDOWN
                    Scrolled?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
    }

    private readonly Panel _gutter = new();
    private readonly HiBox _box = new();
    private readonly List<CodeSyntax.Rule> _rules = CodeSyntax.Build();
    private readonly System.Windows.Forms.Timer _hl = new();
    private readonly ToolTip _tip = new();
    private Font _codeFont = Theme.Mono(10f);
    private readonly Font _numFont = Theme.Mono(8.5f);
    private Font _boldFont;
    private bool _wordWrap = true;
    private bool _loading;
    /// <summary>Currently coloring. Applying selection formatting on a RichTextBox fires TextChanged; that must not mark dirty or re-run highlighting (otherwise highlighting → TextChanged → highlighting loops forever).</summary>
    private bool _painting;
    private ListBox? _completion;
    private List<string> _symbols = new();

    /// <summary>Status hint (line/column, completion candidates). The host pastes it into its own status bar.</summary>
    public event Action<string>? StatusChanged;

    public CodeTextEditor()
    {
        BackColor = Theme.Bg1;

        _gutter.Dock = DockStyle.Left;
        _gutter.Width = 46;
        _gutter.BackColor = Theme.Bg2;
        _gutter.Paint += GutterPaint;

        _boldFont = new Font(_codeFont, FontStyle.Bold);
        _box.Dock = DockStyle.Fill;
        _box.BorderStyle = BorderStyle.None;
        _box.BackColor = Theme.Bg1;
        _box.ForeColor = Theme.Text;
        _box.Font = _codeFont;
        _box.AcceptsTab = true;
        _box.DetectUrls = false;
        _box.WordWrap = _wordWrap;
        // No horizontal scrollbar when wrapping (otherwise you get the odd state of "wrapped text that still scrolls sideways").
        _box.ScrollBars = _wordWrap ? RichTextBoxScrollBars.Vertical : RichTextBoxScrollBars.Both;
        _box.HideSelection = false;
        _box.TextChanged += (_, _) =>
        {
            if (_painting) return;
            UpdateGutterWidth();
            _gutter.Invalidate();
            _hl.Stop();
            _hl.Start();
            if (!_loading) Dirty = true;
        };
        _box.Scrolled += (_, _) => _gutter.Invalidate();
        _box.Resize += (_, _) => _gutter.Invalidate();
        _box.SelectionChanged += (_, _) => NotifyCaret();
        _box.KeyDown += OnEditKeyDown;

        _hl.Interval = 220;
        _hl.Tick += (_, _) => { _hl.Stop(); Highlight(); };

        _tip.SetToolTip(_gutter, "Line numbers (with soft wrap, only the first visual line of a logical line is numbered)");
        _tip.SetToolTip(_box, "Ctrl+Space completion · Ctrl+wheel to zoom the font");

        Controls.Add(_box);
        Controls.Add(_gutter);
    }

    /// <summary>The content has been modified (the host uses it for the "unsaved" hint).</summary>
    public bool Dirty { get; set; }

    /// <summary>Text changes made programmatically do not mark dirty: see <see cref="Text"/>.</summary>
    public override string Text
    {
        get => _box.Text;
        set
        {
            _loading = true;
            try { _box.Text = value ?? ""; }
            finally { _loading = false; }
            Dirty = false;
            UpdateGutterWidth();
            Highlight();
            _gutter.Invalidate();
        }
    }

    /// <summary>
    /// Read-only (used for vanilla code): keyboard input is rejected, but code can still set the text and color it.
    /// Setting read-only also clears dirty — vanilla code is never an "unsaved change".
    /// </summary>
    public bool ReadOnly
    {
        get => _box.ReadOnly;
        set
        {
            _box.ReadOnly = value;
            if (value) Dirty = false;
        }
    }

    /// <summary>
    /// Jumps to line <paramref name="line"/> (1-based) and selects the whole line. Used for keyword-search navigation in vanilla code.
    /// Returns false when the requested line is past the end (a stored search hit can outlive an edited file), so the caller
    /// can say why the caret landed on the last line instead of letting it look like the hit.
    /// </summary>
    public bool GoToLine(int line)
    {
        int total = _box.Lines.Length;
        if (total <= 0) return false;
        bool exact = line >= 1 && line <= total;
        if (line < 1) line = 1;
        if (line > total) line = total;
        int start = _box.GetFirstCharIndexFromLine(line - 1);
        if (start < 0) return false;
        _box.SelectionStart = start;
        _box.SelectionLength = _box.Lines[line - 1].Length;
        _box.ScrollToCaret();
        NotifyCaret();
        return exact;
    }

    /// <summary>Soft-wrap toggle (on by default). When off, a horizontal scrollbar appears and long lines scroll sideways.</summary>
    public bool WordWrap
    {
        get => _wordWrap;
        set
        {
            if (_wordWrap == value) return;
            _wordWrap = value;
            _box.WordWrap = value;
            _box.ScrollBars = value ? RichTextBoxScrollBars.Vertical : RichTextBoxScrollBars.Both;
            _gutter.Invalidate();
        }
    }

    public void SetSymbols(IEnumerable<string> symbols)
    {
        _symbols = symbols.Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void FocusEditor() => _box.Focus();

    // Task 36: the script editor has no undo stack of its own - it is the RichEdit control's native history. These members
    // expose it so the host can route Ctrl+Z to the script while the code view is showing, and so loading a file can drop
    // the history explicitly instead of relying on RichEdit to clear it when Text is assigned.
    public bool CanUndoText => _box.CanUndo;
    public bool CanRedoText => _box.CanRedo;
    public void UndoText() { if (_box.CanUndo) _box.Undo(); }
    public void RedoText() { if (_box.CanRedo) _box.Redo(); }

    /// <summary>Forgets the native undo history (called whenever a whole file is loaded, so a reopened file cannot undo into the previous content).</summary>
    public void ClearUndoHistory() => _box.ClearUndo();

    /// <summary>Self-test only: insert text the way typing does, so the native undo stack gets an entry (assigning Text does not).</summary>
    internal void TypeForTest(string text) { _box.SelectionLength = 0; _box.SelectedText = text; }

    public void ShowCompletion()
    {
        if (_symbols.Count == 0) { StatusChanged?.Invoke("Completion unavailable: symbol table is empty (api-registry.json not found)"); return; }
        HideCompletion();

        var caret = _box.GetPositionFromCharIndex(_box.SelectionStart);
        int wordStart = _box.SelectionStart;
        var word = "";
        while (wordStart > 0)
        {
            var ch = _box.Text[wordStart - 1];
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.') { wordStart--; word = ch + word; }
            else break;
        }

        var matches = string.IsNullOrEmpty(word)
            ? _symbols.Take(400).ToList()
            : _symbols.Where(s => s.StartsWith(word, StringComparison.OrdinalIgnoreCase)
                               || s.Contains(word, StringComparison.OrdinalIgnoreCase)).Take(400).ToList();
        if (matches.Count == 0) { StatusChanged?.Invoke("No matching symbols: " + word); return; }

        _completion = new ListBox
        {
            Left = caret.X + 4 + _gutter.Width,
            Top = caret.Y + _codeFont.Height + 4,
            Width = 300,
            Height = Math.Min(240, matches.Count * 16 + 6),
            Font = Theme.Mono(9.5f),
            BackColor = Theme.Bg2,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        _completion.Items.AddRange(matches.Cast<object>().ToArray());
        _completion.SelectedIndex = 0;
        _completion.DoubleClick += (_, _) => AcceptCompletion();
        _completion.Leave += (_, _) => HideCompletion();
        StatusChanged?.Invoke($"Completion candidates: {matches.Count} (prefix \"{word}\")");
        var host = Parent ?? this;
        host.Controls.Add(_completion);
        _completion.BringToFront();
    }

    public void AcceptCompletion()
    {
        if (_completion?.SelectedItem is not string pick) { HideCompletion(); return; }
        int wordStart = _box.SelectionStart;
        while (wordStart > 0)
        {
            var ch = _box.Text[wordStart - 1];
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.') wordStart--;
            else break;
        }
        _box.Select(wordStart, _box.SelectionStart - wordStart);
        _box.SelectedText = pick;
        _box.SelectionStart = wordStart + pick.Length;
        HideCompletion();
    }

    public void HideCompletion()
    {
        if (_completion == null) return;
        var host = _completion.Parent;
        host?.Controls.Remove(_completion);
        _completion.Dispose();
        _completion = null;
        NotifyCaret();
    }

    /// <summary>Number of current completion candidates (for self-tests).</summary>
    public int CompletionCount => _completion?.Items.Count ?? 0;

    /// <summary>Current completion candidates (for self-tests).</summary>
    public List<string> CompletionItems =>
        _completion?.Items.Cast<object>().Select(o => o?.ToString() ?? "").ToList() ?? new List<string>();

    /// <summary>Recolors: disables redraw for the whole block, then restores selection and scroll position (otherwise the viewport jumps while editing).</summary>
    public void Highlight()
    {
        if (!IsHandleCreated || !_box.IsHandleCreated) return;
        if (_box.TextLength == 0 || _box.TextLength > 200000) return;

        int selStart = _box.SelectionStart, selLen = _box.SelectionLength;
        var scroll = new NativePoint();
        bool haveScroll = SendMessage(_box.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scroll) != IntPtr.Zero;

        SuspendLayout();
        SendMessage(_box.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        _painting = true;
        try
        {
            _box.SelectAll();
            _box.SelectionColor = Theme.Text;
            _box.SelectionFont = _codeFont;

            var text = _box.Text;
            foreach (var rule in _rules)
            {
                foreach (Match m in rule.Pattern.Matches(text))
                {
                    if (m.Length <= 0) continue;
                    _box.Select(m.Index, m.Length);
                    _box.SelectionColor = rule.Color;
                    if (rule.Bold) _box.SelectionFont = _boldFont;
                }
            }
        }
        catch { /* Coloring failures do not affect editing */ }
        finally
        {
            try { _box.Select(selStart, selLen); } catch { }
            SendMessage(_box.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            if (haveScroll) SendMessage(_box.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scroll);
            ResumeLayout();
            // After redraw is turned off and back on, RichTextBox does not always repaint itself (when opening a file this shows as "line numbers but no text"), so refresh explicitly once.
            _box.Invalidate();
            _gutter.Invalidate();
            _painting = false;
        }
    }

    /// <summary>Ctrl+wheel zooms the font (same interaction as the code box).</summary>
    public bool StepFontSize(float delta)
    {
        float next = Math.Clamp((float)Math.Round(_codeFont.SizeInPoints + delta, 1), 7f, 22f);
        if (Math.Abs(next - _codeFont.SizeInPoints) < 0.01f) return false;
        _codeFont = Theme.Mono(next);
        _boldFont.Dispose();
        _boldFont = new Font(_codeFont, FontStyle.Bold);
        _box.Font = _codeFont;
        _gutter.Invalidate();
        Highlight();
        return true;
    }

    private void OnEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && (e.KeyCode == Keys.Space || e.KeyCode == Keys.J))
        {
            ShowCompletion();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (_completion != null)
        {
            if (e.KeyCode == Keys.Escape) { HideCompletion(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Tab)
            {
                AcceptCompletion();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                int i = _completion.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1);
                if (i >= 0 && i < _completion.Items.Count) _completion.SelectedIndex = i;
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            return;
        }
        if (e.KeyCode == Keys.Tab && !e.Shift && !e.Control && !e.Alt)
        {
            _box.SelectedText = "    ";
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private void NotifyCaret()
    {
        if (_completion != null) return;   // Keep the candidate hint while completion is open
        int line = _box.GetLineFromCharIndex(_box.SelectionStart) + 1;
        int col = _box.SelectionStart - _box.GetFirstCharIndexFromLine(line - 1) + 1;
        StatusChanged?.Invoke($"Line {line}, Col {col}  |  Chars {_box.TextLength}");
    }

    private void UpdateGutterWidth()
    {
        int digits = Math.Max(2, Math.Max(1, _box.Lines.Length).ToString().Length);
        int w = TextRenderer.MeasureText(new string('9', digits), _numFont).Width + 12;
        if (w != _gutter.Width) _gutter.Width = w;
    }

    private void GutterPaint(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg2);
        int viewH = _box.ClientSize.Height;
        int lineH = Math.Max(1, _box.Font.Height);
        int dy = (lineH - _numFont.Height) / 2;
        int count = _box.Lines.Length;
        var fmt = TextFormatFlags.NoPadding | TextFormatFlags.Right;
        for (int i = 0; i < count; i++)
        {
            int ci = _box.GetFirstCharIndexFromLine(i);
            if (ci < 0) break;
            var pt = _box.GetPositionFromCharIndex(ci);
            if (pt.Y > viewH) break;
            if (pt.Y < -lineH * 2) continue;
            var rect = new Rectangle(2, pt.Y + dy, _gutter.Width - 6, lineH);
            TextRenderer.DrawText(g, (i + 1).ToString(), _numFont, rect, Theme.TextDim, fmt);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _numFont.Dispose();
            _codeFont.Dispose();
            _boldFont.Dispose();
            _hl.Dispose();
        }
        base.Dispose(disposing);
    }
}
