using System.Text.RegularExpressions;

namespace Neutraled.Studio;

/// <summary>Code editor with syntax highlighting / line numbers / auto-completion (derived from RichTextBox).</summary>
public sealed class CodeEditor : RichTextBox
{
    private const int WM_SETREDRAW = 0x000B;
    private const int EM_GETSCROLLPOS = 0x04DD;
    private const int EM_SETSCROLLPOS = 0x04DE;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref NativePoint lParam);

    private readonly List<Syntax.Rule> _rules = Syntax.Build();
    private readonly System.Windows.Forms.Timer _hlTimer = new();
    private readonly RichTextBox _gutter = new();
    private ListBox? _completion;
    private List<string> _symbols = new();

    public event Action<string>? StatusChanged;

    public CodeEditor()
    {
        Font = new Font("Consolas", 11F);
        AcceptsTab = true;
        WordWrap = false;
        ScrollBars = RichTextBoxScrollBars.Both;
        HideSelection = false;
        BorderStyle = BorderStyle.None;

        _gutter.ReadOnly = true;
        _gutter.Width = 56;
        _gutter.Dock = DockStyle.Left;
        _gutter.Font = new Font("Consolas", 11F);
        _gutter.BackColor = Color.FromArgb(245, 245, 245);
        _gutter.ForeColor = Color.Gray;
        _gutter.BorderStyle = BorderStyle.None;
        _gutter.TabStop = false;
        _gutter.ScrollBars = RichTextBoxScrollBars.None;
        _gutter.Cursor = Cursors.Default;

        _hlTimer.Interval = 250;
        _hlTimer.Tick += (_, _) => { _hlTimer.Stop(); Highlight(); };
        TextChanged += (_, _) => { _hlTimer.Stop(); _hlTimer.Start(); UpdateGutter(); };
        VScroll += (_, _) => SyncGutter();
        SelectionChanged += (_, _) => NotifyCaretStatus();
        KeyDown += OnKeyDown;
    }

    public RichTextBox Gutter => _gutter;

    /// <summary>Number of candidates in the current completion list (0 = not shown).</summary>
    public int CompletionCount => _completion?.Items.Count ?? 0;

    /// <summary>Current completion candidates (for the self-test).</summary>
    public List<string> CompletionItems =>
        _completion?.Items.Cast<object>().Select(o => o?.ToString() ?? "").ToList() ?? new List<string>();

    public void SetSymbols(IEnumerable<string> symbols)
    {
        _symbols = symbols.Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void UpdateGutter()
    {
        var lineCount = Math.Max(1, Lines.Length);
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i <= lineCount; i++) sb.Append(i).Append('\n');
        _gutter.Text = sb.ToString();
        SyncGutter();
    }

    private void SyncGutter()
    {
        try
        {
            var first = GetLineFromCharIndex(GetCharIndexFromPosition(new Point(1, 1)));
            var target = Math.Max(0, first);
            _gutter.SelectionStart = 0;
            var idx = 0;
            for (int i = 0; i < target && idx >= 0 && idx < _gutter.TextLength; i++)
                idx = _gutter.Text.IndexOf('\n', idx) + 1;
            _gutter.SelectionStart = Math.Max(0, idx);
            _gutter.ScrollToCaret();
        }
        catch { }
    }

    /// <summary>Re-colours the text (keeps the selection and the scroll position).</summary>
    /// <remarks>
    /// The old implementation did SelectAll + per-span reformatting every 250 ms; every intermediate
    /// selection made the RichTextBox repaint and scroll to the selection, so while editing the whole text
    /// flickered and the viewport jumped up and down (user report: "the studio code editor flashes back and
    /// forth"). Now the whole pass turns redraw off with WM_SETREDRAW and sends a single refresh at the end;
    /// the scroll position is restored verbatim with EM_GET/SETSCROLLPOS, and ScrollToCaret is no longer
    /// called (it yanked the viewport back to the caret — most obvious when the player scrolled elsewhere to
    /// read code).
    /// </remarks>
    public void Highlight()
    {
        if (TextLength == 0) return;
        if (TextLength > 200000) return;   // skip highlighting for very large files to avoid stutter
        if (!IsHandleCreated) return;

        var selStart = SelectionStart;
        var selLen = SelectionLength;
        var scrollPt = new NativePoint();
        bool haveScroll = SendMessage(Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scrollPt) != IntPtr.Zero;

        SuspendLayout();
        SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        bool redrawOff = true;
        try
        {
            SelectAll();
            SelectionColor = Color.FromArgb(30, 30, 30);
            SelectionFont = Font;

            var text = Text;
            foreach (var rule in _rules)
            {
                foreach (Match m in rule.Pattern.Matches(text))
                {
                    if (m.Length <= 0) continue;
                    Select(m.Index, m.Length);
                    SelectionColor = rule.Color;
                    if (rule.Bold) SelectionFont = new Font(Font, FontStyle.Bold);
                }
            }
        }
        catch { }
        finally
        {
            try { Select(selStart, selLen); } catch { }
            if (redrawOff) SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            redrawOff = false;
            if (haveScroll) SendMessage(Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scrollPt);
            ResumeLayout();
            Invalidate();
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+Space / Ctrl+J trigger completion
        if (e.Control && (e.KeyCode == Keys.Space || e.KeyCode == Keys.J))
        {
            ShowCompletion();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (_completion != null)
        {
            if (e.KeyCode == Keys.Escape) { HideCompletion(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Tab)
            {
                AcceptCompletion();
                e.Handled = true; e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                var i = _completion.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1);
                if (i >= 0 && i < _completion.Items.Count) _completion.SelectedIndex = i;
                e.Handled = true; e.SuppressKeyPress = true;
            }
            return;
        }
        // Tab indents
        if (e.KeyCode == Keys.Tab && !e.Shift)
        {
            SelectedText = "    ";
            e.Handled = true; e.SuppressKeyPress = true;
        }
    }

    /// <summary>Shows the completion list (symbols from the API registry).</summary>
    public void ShowCompletion()
    {
        if (_symbols.Count == 0) { StatusChanged?.Invoke(Localizer.T("补全不可用：符号表为空")); return; }
        HideCompletion();

        var caret = GetPositionFromCharIndex(SelectionStart);
        var wordStart = SelectionStart;
        var word = "";
        while (wordStart > 0)
        {
            var ch = Text[wordStart - 1];
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.') { wordStart--; word = ch + word; }
            else break;
        }

        var matches = string.IsNullOrEmpty(word)
            ? _symbols.Take(400).ToList()
            : _symbols.Where(s => s.StartsWith(word, StringComparison.OrdinalIgnoreCase) ||
                                  s.Contains(word, StringComparison.OrdinalIgnoreCase)).Take(400).ToList();
        if (matches.Count == 0) return;

        _completion = new ListBox
        {
            Left = caret.X + 4,
            Top = caret.Y + Font.Height + 4,
            Width = 280,
            Height = Math.Min(220, matches.Count * 16 + 6),
            Font = new Font("Consolas", 10F)
        };
        _completion.Items.AddRange(matches.ToArray());
        _completion.SelectedIndex = 0;
        _completion.DoubleClick += (_, _) => AcceptCompletion();
        _completion.Leave += (_, _) => HideCompletion();   // STU-03: clicking elsewhere closes completion, and the status bar must be reset too
        StatusChanged?.Invoke(Localizer.T("补全候选 {0} 项（前缀 \"{1}\"）", matches.Count, word));
        Parent?.Controls.Add(_completion);
        _completion.BringToFront();
    }

    public void AcceptCompletion()
    {
        if (_completion?.SelectedItem is not string pick) { HideCompletion(); return; }
        var wordStart = SelectionStart;
        while (wordStart > 0)
        {
            var ch = Text[wordStart - 1];
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.') wordStart--;
            else break;
        }
        Select(wordStart, SelectionStart - wordStart);
        SelectedText = pick;
        HideCompletion();
    }

    public void HideCompletion()
    {
        var had = _completion != null;
        if (_completion != null)
        {
            Parent?.Controls.Remove(_completion);
            _completion.Dispose();
            _completion = null;
        }
        // STU-03: after closing completion (Esc / accept / focus lost) the status bar returns to the caret position instead of staying on "completion candidates...".
        if (had) NotifyCaretStatus();
    }

    private void NotifyCaretStatus()
    {
        // While the completion list is open, keep the "completion candidates..." hint: opening the list or
        // moving the selection fires SelectionChanged, and a normal position refresh would overwrite the
        // candidate count right after it appears (STU-03 observation P3).
        if (_completion != null) return;
        var line = GetLineFromCharIndex(SelectionStart) + 1;
        var col = SelectionStart - GetFirstCharIndexFromLine(line - 1) + 1;
        StatusChanged?.Invoke(Localizer.T("行 {0}, 列 {1}  |  字符 {2}", line, col, TextLength));
    }
}
