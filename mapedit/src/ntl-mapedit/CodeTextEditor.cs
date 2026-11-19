using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 深色代码编辑器：语法着色 + 行号 + 自动补全（Ctrl+Space）。
///
/// 为什么不复用 <see cref="CodeEditor"/>：那个是普通 TextBox，不能逐段上色，
/// 只适合显示反编译出来的文本。这里要编辑 NTL Script / GML，需要着色与补全，所以用
/// RichTextBox 重写一份。
///
/// 行号仍然自绘：<see cref="RichTextBox.GetPositionFromCharIndex"/> 返回的是**客户区**坐标，
/// 随滚动变化，所以折行、横滚、缩放字号后行号都对得上；软换行时行号只标在逻辑行的第一行。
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

    /// <summary>滚动事件是 protected，只能自己拦窗口消息，否则滚动时行号栏不重绘。</summary>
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
    /// <summary>正在上色。RichTextBox 应用选择格式会触发 TextChanged，此时不应置脏，也不应重排高亮（否则高亮→TextChanged→高亮无限循环）。</summary>
    private bool _painting;
    private ListBox? _completion;
    private List<string> _symbols = new();

    /// <summary>状态提示（行列、补全候选）。宿主把它贴到自己的状态栏。</summary>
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
        // 折行时不给横向滚动条（否则会出现「折行 + 还能左右拖」的怪异状态）。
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

        _tip.SetToolTip(_gutter, "行号（软换行时只标在逻辑行的第一行）");
        _tip.SetToolTip(_box, "Ctrl+Space 补全 · Ctrl+滚轮缩放字号");

        Controls.Add(_box);
        Controls.Add(_gutter);
    }

    /// <summary>内容被改动过（宿主用它做「未保存」提示）。</summary>
    public bool Dirty { get; set; }

    /// <summary>文本变化但由程序设置时不置脏：见 <see cref="Text"/>。</summary>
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
    /// 只读（原版代码用）：键盘输入被拒，但程序仍可设置文本与上色。
    /// 置只读时顺手清掉 dirty —— 原版代码永远不会是「未保存的改动」。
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

    /// <summary>跳到第 <paramref name="line"/> 行（1 起）并选中整行。原版代码按关键字搜索定位用。</summary>
    public void GoToLine(int line)
    {
        int total = _box.Lines.Length;
        if (total <= 0) return;
        if (line < 1) line = 1;
        if (line > total) line = total;
        int start = _box.GetFirstCharIndexFromLine(line - 1);
        if (start < 0) return;
        _box.SelectionStart = start;
        _box.SelectionLength = _box.Lines[line - 1].Length;
        _box.ScrollToCaret();
        NotifyCaret();
    }

    /// <summary>软换行开关（默认开）。关掉时给横向滚动条，长行横向拖。</summary>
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

    public void ShowCompletion()
    {
        if (_symbols.Count == 0) { StatusChanged?.Invoke("补全不可用：符号表为空（api-registry.json 未找到）"); return; }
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
        if (matches.Count == 0) { StatusChanged?.Invoke("没有匹配的符号：" + word); return; }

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
        StatusChanged?.Invoke($"补全候选 {matches.Count} 项（前缀 \"{word}\"）");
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

    /// <summary>当前补全候选项数量（自检用）。</summary>
    public int CompletionCount => _completion?.Items.Count ?? 0;

    /// <summary>当前补全候选项（自检用）。</summary>
    public List<string> CompletionItems =>
        _completion?.Items.Cast<object>().Select(o => o?.ToString() ?? "").ToList() ?? new List<string>();

    /// <summary>重新着色：整块关重绘，结束后恢复选区与滚动位置（否则编辑时视口会跳）。</summary>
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
        catch { /* 着色失败不影响编辑 */ }
        finally
        {
            try { _box.Select(selStart, selLen); } catch { }
            SendMessage(_box.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            if (haveScroll) SendMessage(_box.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scroll);
            ResumeLayout();
            // 关重绘再开之后 RichTextBox 不一定自己重画（打开文件时表现为「有行号没文字」），显式刷一次。
            _box.Invalidate();
            _gutter.Invalidate();
            _painting = false;
        }
    }

    /// <summary>Ctrl+滚轮缩放字号（与代码框一致的交互）。</summary>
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
        if (_completion != null) return;   // 补全打开时保留候选提示
        int line = _box.GetLineFromCharIndex(_box.SelectionStart) + 1;
        int col = _box.SelectionStart - _box.GetFirstCharIndexFromLine(line - 1) + 1;
        StatusChanged?.Invoke($"行 {line}, 列 {col}  |  字符 {_box.TextLength}");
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
