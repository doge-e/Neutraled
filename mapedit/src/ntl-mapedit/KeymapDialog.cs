using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 快捷键设置（P0-5 的可见部分）：列出 <see cref="Keymap.Commands"/> 的当前绑定，
/// 双击一行进入按键捕获，可「恢复默认」与「完成」（持久化到 Keymap.Save()）。
/// 单独成文件而不是塞进 EditorForm.cs：这是一个纯 UI 对话框，和主窗体的编辑逻辑没有耦合。
///
/// 取消语义：打开时对当前内存绑定拍快照，窗口被关掉（未点「完成」）就回滚，
/// 所以「点了几下试试 → 直接关窗口」不会悄悄改掉用户正在用的一套键位。
/// </summary>
public sealed class KeymapDialog : Form
{
    private readonly ListView _list = new();
    private readonly Button _done = new();
    private readonly Button _reset = new();
    private readonly Button _cancel = new();
    private readonly Label _hint = new();
    private readonly Dictionary<EditorCommand, Keys> _backup = new();
    private bool _saved;

    public KeymapDialog()
    {
        foreach (var pair in Keymap.Bindings) _backup[pair.Key] = pair.Value;

        Text = "快捷键设置";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ClientSize = new Size(620, 640);
        MinimumSize = new Size(480, 360);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;

        _hint.Text = "双击一行即可重新绑定；Esc 取消捕获。格式：Ctrl+Shift+A。";
        _hint.Dock = DockStyle.Top;
        _hint.Height = 30;
        _hint.Padding = new Padding(8, 8, 8, 0);
        _hint.ForeColor = Theme.TextDim;

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Theme.Bg1;
        _list.ForeColor = Theme.Text;
        _list.Font = Theme.Mono(9f);
        _list.Columns.Add("动作", 300);
        _list.Columns.Add("快捷键", 130);
        _list.Columns.Add("兼容键", 90);
        _list.DoubleClick += (s, e) => CaptureSelected();

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 46,
            Padding = new Padding(8, 10, 8, 0),
            BackColor = Theme.Bg1,
        };
        _done.Text = "完成";
        _done.Size = new Size(96, 28);
        Theme.StyleButton(_done, true);
        _done.Click += (s, e) => { Keymap.Save(); _saved = true; Close(); };
        _reset.Text = "恢复默认";
        _reset.Size = new Size(96, 28);
        Theme.StyleButton(_reset);
        _reset.Click += (s, e) =>
        {
            Keymap.ResetToDefaults();
            Fill();
            _hint.Text = "已恢复默认绑定（点「完成」保存，取消则丢弃）。";
        };
        _cancel.Text = "取消";
        _cancel.Size = new Size(96, 28);
        Theme.StyleButton(_cancel);
        _cancel.Click += (s, e) => Close();
        buttons.Controls.Add(_done);
        buttons.Controls.Add(_reset);
        buttons.Controls.Add(_cancel);

        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(_hint);
        AcceptButton = _done;
        CancelButton = _cancel;
        FormClosing += (s, e) =>
        {
            if (_saved) return;
            // 没点「完成」= 放弃这次编辑：把打开时的绑定原样放回内存。
            foreach (var pair in _backup) Keymap.Set(pair.Key, pair.Value);
        };
        Fill();
    }

    private void Fill()
    {
        _list.BeginUpdate();
        try
        {
            var selected = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as EditorCommand? : null;
            _list.Items.Clear();
            foreach (var command in Keymap.Commands)
            {
                var item = new ListViewItem(Keymap.DisplayName(command)) { Tag = command };
                item.SubItems.Add(Keymap.Describe(command));
                item.SubItems.Add(Keymap.DescribeLegacy(command));
                if (Keymap.Get(command) == Keys.None) item.ForeColor = Theme.TextDim;
                _list.Items.Add(item);
                if (selected.HasValue && selected.Value == command) item.Selected = true;
            }
        }
        finally
        {
            _list.EndUpdate();
        }
    }

    private void CaptureSelected()
    {
        if (_list.SelectedItems.Count == 0) return;
        if (_list.SelectedItems[0].Tag is not EditorCommand command) return;
        using var capture = new CaptureKeyDialog(command);
        if (capture.ShowDialog(this) != DialogResult.OK || capture.Captured == Keys.None) return;
        Keymap.Set(command, capture.Captured);
        Fill();
        _hint.Text = "已绑定：" + Keymap.DisplayName(command) + " → " + Keymap.Describe(command) + "（点「完成」保存）";
    }

    /// <summary>按键捕获小窗：按下任意非单独修饰键即确认，Esc 取消。</summary>
    private sealed class CaptureKeyDialog : Form
    {
        public Keys Captured { get; private set; } = Keys.None;

        public CaptureKeyDialog(EditorCommand command)
        {
            Text = "按键捕获";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(400, 130);
            BackColor = Theme.Bg1;
            ForeColor = Theme.Text;
            Font = Theme.UI(9f);
            KeyPreview = true;
            var label = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Text = "按下新快捷键：" + Keymap.DisplayName(command) + "\n（Esc 取消；只按修饰键不算）",
            };
            Controls.Add(label);
        }

        private IntPtr _savedHimc;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 中文输入法激活时字母键会先被 IME 吃掉（弹出拼音候选框），捕获窗根本收不到 KeyDown，
            // 用户会以为「绑定不了字母键」。这里对这个窗体临时关掉 IME，关窗时恢复。
            // ImmInput 内部对「没有 HIMC / 取不到句柄 / 平台不认」都已降级为静默返回。
            _savedHimc = ImmInput.Detach(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ImmInput.Restore(this, _savedHimc);
            _savedHimc = IntPtr.Zero;
            base.OnFormClosed(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            // 单独按 Ctrl/Shift/Alt/Win 时继续等真正的键，避免「想绑 Ctrl+K 却绑成 Ctrl」。
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;
            Captured = e.KeyData;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
