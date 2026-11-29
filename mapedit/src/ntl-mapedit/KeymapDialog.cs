using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Keyboard shortcut settings (the visible part of P0-5): lists the current bindings of <see cref="Keymap.Commands"/>,
/// double-click a row to capture a key; "Restore defaults" and "Done" (persists via Keymap.Save()).
/// Its own file rather than stuffed into EditorForm.cs: this is a pure UI dialog, uncoupled from the main window's editing logic.
///
/// Cancel semantics: snapshot the current in-memory bindings when opening, and roll back if the window is closed (without "Done"),
/// so "click around a bit, then just close the window" never silently changes the key set the user is currently using.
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

        Text = "Keyboard Shortcuts";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ClientSize = new Size(620, 640);
        MinimumSize = new Size(480, 360);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;

        _hint.Text = "Double-click a row to rebind; Esc cancels capture. Format: Ctrl+Shift+A.";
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
        _list.Columns.Add("Action", 300);
        _list.Columns.Add("Shortcut", 130);
        _list.Columns.Add("Compat keys", 90);
        _list.DoubleClick += (s, e) => CaptureSelected();

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 46,
            Padding = new Padding(8, 10, 8, 0),
            BackColor = Theme.Bg1,
        };
        _done.Text = "Done";
        _done.Size = new Size(96, 28);
        Theme.StyleButton(_done, true);
        _done.Click += (s, e) => { Keymap.Save(); _saved = true; Close(); };
        _reset.Text = "Restore Defaults";
        _reset.Size = new Size(96, 28);
        Theme.StyleButton(_reset);
        _reset.Click += (s, e) =>
        {
            Keymap.ResetToDefaults();
            Fill();
            _hint.Text = "Default bindings restored (click Done to save; Cancel discards).";
        };
        _cancel.Text = "Cancel";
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
            // No "Done" = discard this edit: put the bindings from open time back into memory unchanged.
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
        _hint.Text = "Bound: " + Keymap.DisplayName(command) + " → " + Keymap.Describe(command) + "(click Done to save)";
    }

    /// <summary>Small key-capture window: any non-modifier-only key confirms, Esc cancels.</summary>
    private sealed class CaptureKeyDialog : Form
    {
        public Keys Captured { get; private set; } = Keys.None;

        public CaptureKeyDialog(EditorCommand command)
        {
            Text = "Key capture";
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
                Text = "Press the new shortcut: " + Keymap.DisplayName(command) + "\n(Esc cancels; modifier keys alone do not count)",
            };
            Controls.Add(label);
        }

        private IntPtr _savedHimc;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // With a Chinese IME active, letter keys are eaten by the IME first (a pinyin candidate box pops up) and the capture window never receives KeyDown,
            // so users think "letter keys can't be bound". IME is turned off temporarily for this form and restored when it closes.
            // ImmInput already degrades to a silent return for "no HIMC / cannot get the handle / platform unsupported".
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
            // A lone Ctrl/Shift/Alt/Win press keeps waiting for the real key, so "wanting to bind Ctrl+K but binding Ctrl" cannot happen.
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;
            Captured = e.KeyData;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
