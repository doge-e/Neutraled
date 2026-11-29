using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// "Edit → Undo Limit…" (P1-8): changes a single number; takes effect only when OK is clicked.
/// The limit is stored in %APPDATA%\Neutraled\settings.json (see <see cref="EditorPrefs"/>).
/// </summary>
public sealed class UndoLimitDialog : Form
{
    private readonly NumericUpDown _limit = new();

    public int Value { get; private set; }

    public UndoLimitDialog(int current)
    {
        Value = EditorPrefs.ClampUndoLimit(current);

        Text = "撤销上限";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(380, 158);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);

        var caption = new Label
        {
            Text = "最多保留多少步撤销（" + EditorPrefs.MinUndoLimit + "–" + EditorPrefs.MaxUndoLimit + "）：",
            AutoSize = true,
            Location = new Point(18, 20),
        };
        Theme.StyleLabel(caption);

        _limit.Minimum = EditorPrefs.MinUndoLimit;
        _limit.Maximum = EditorPrefs.MaxUndoLimit;
        _limit.Value = Value;
        _limit.Location = new Point(18, 46);
        _limit.Size = new Size(120, 26);
        _limit.BackColor = Theme.Bg2;
        _limit.ForeColor = Theme.Text;
        _limit.BorderStyle = BorderStyle.FixedSingle;

        var hint = new Label
        {
            Text = "超出上限时丢弃最旧的记录；改小会立刻丢掉当前文件里多余的旧记录，被丢弃的步骤无法再撤销。",
            AutoSize = false,
            Location = new Point(18, 78),
            Size = new Size(344, 34),
        };
        Theme.StyleLabel(hint, Theme.TextDim);

        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK };
        ok.SetBounds(212, 120, 72, 26);
        Theme.StyleButton(ok, true);

        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
        cancel.SetBounds(290, 120, 72, 26);
        Theme.StyleButton(cancel);

        Controls.Add(caption);
        Controls.Add(_limit);
        Controls.Add(hint);
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) => Value = EditorPrefs.ClampUndoLimit((int)_limit.Value);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
        _limit.Select(0, _limit.Text.Length);
        _limit.Focus();
    }
}
