namespace NtlMapEdit;

/// <summary>
/// Find &amp; replace over dialogue rows, with a mandatory preview before anything is written.
/// The dialog itself owns no model: it asks the caller for a preview and returns a request only when the user
/// confirms. The caller applies it in memory and offers Undo; Save Overrides remains the only disk write.
/// </summary>
internal sealed class DialogueFindReplaceDialog : Form
{
    private readonly Func<DialogueReplaceRequest, bool, DialogueReplacePreview> _preview;
    private readonly TextBox _find = new();
    private readonly TextBox _replace = new();
    private readonly CheckBox _case = new();
    private readonly ComboBox _scope = new();
    private readonly DataGridView _grid = new();
    private readonly Label _status = new();
    private readonly Button _go = new();
    private DialogueReplacePreview _last = new();

    public DialogueReplaceRequest? Request { get; private set; }
    public bool UseAllRows => _scope.SelectedIndex == 1;

    public DialogueFindReplaceDialog(Func<DialogueReplaceRequest, bool, DialogueReplacePreview> preview,
        string? initialFind = null, string? initialReplacement = null)
    {
        _preview = preview;
        Text = "Find & replace dialogue text — preview first";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1040, 680);
        MinimumSize = new Size(760, 520);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        Theme.HideConsole();
        Theme.EnableDarkTitleBar(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 0,
            Padding = new Padding(12, 10, 12, 10),
            BackColor = Theme.Bg1,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var hint = new Label
        {
            Dock = DockStyle.Fill,
            Height = 42,
            Text = "Plain text only: control codes (\\F0, \\E0, \\C2, &&, ^, |, %) are never part of a match and are copied unchanged.\n"
                 + "Rows containing a % page break are skipped, and no row is written until you press Save Overrides in the editor.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(hint, Theme.TextDim);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.Controls.Add(hint, 0, root.RowCount++);

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Theme.Bg1 };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var fl = new Label { Text = "Find", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(fl, Theme.TextDim);
        _find.Dock = DockStyle.Fill;
        Theme.StyleTextBox(_find);
        _find.Text = initialFind ?? "";
        var rl = new Label { Text = "Replace", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(rl, Theme.TextDim);
        _replace.Dock = DockStyle.Fill;
        Theme.StyleTextBox(_replace);
        _replace.Text = initialReplacement ?? "";

        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, BackColor = Theme.Bg1 };
        _case.Text = "Case sensitive";
        _case.AutoSize = true;
        _case.ForeColor = Theme.Text;
        _case.BackColor = Theme.Bg1;
        _case.CheckedChanged += (_, _) => RefreshPreview();
        _scope.DropDownStyle = ComboBoxStyle.DropDownList;
        _scope.Items.AddRange(new object[] { "Current filter", "All scanned rows" });
        _scope.SelectedIndex = 0;
        _scope.Width = 180;
        _scope.SelectedIndexChanged += (_, _) => RefreshPreview();
        var scopeLabel = new Label { Text = "Scope", AutoSize = true, Margin = new Padding(18, 8, 6, 0) };
        Theme.StyleLabel(scopeLabel, Theme.TextDim);
        options.Controls.Add(_case);
        options.Controls.Add(scopeLabel);
        options.Controls.Add(_scope);
        fields.Controls.Add(fl, 0, 0);
        fields.Controls.Add(_find, 1, 0);
        fields.Controls.Add(rl, 2, 0);
        fields.Controls.Add(_replace, 3, 0);
        fields.Controls.Add(options, 0, 1);
        fields.SetColumnSpan(options, 4);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        root.Controls.Add(fields, 0, root.RowCount++);

        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Theme.Bg1;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.ReadOnly = true;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Bg3;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.UI(8.5f, FontStyle.Bold);
        _grid.DefaultCellStyle.BackColor = Theme.Bg2;
        _grid.DefaultCellStyle.ForeColor = Theme.Text;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.AccentDim;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        _grid.EnableHeadersVisualStyles = false;
        _grid.Font = Theme.UI(8.5f);
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        AddCol("row", "Row", 180, 14);
        AddCol("key", "lang key", 190, 16);
        AddCol("before", "Before (shown with codes)", 300, 37);
        AddCol("after", "After (shown with codes)", 300, 37);
        AddCol("note", "Note", 190, 16);
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_grid, 0, root.RowCount++);

        _status.Dock = DockStyle.Fill;
        _status.Height = 30;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        Theme.StyleLabel(_status, Theme.TextDim);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.Controls.Add(_status, 0, root.RowCount++);

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Theme.Bg1,
            Padding = new Padding(0, 6, 0, 0),
        };
        var cancel = new Button { Text = "Cancel", Width = 92, Height = 30, DialogResult = DialogResult.Cancel };
        var again = new Button { Text = "Preview again", Width = 112, Height = 30 };
        _go.Text = "Replace";
        _go.Width = 180;
        _go.Height = 30;
        _go.Enabled = false;
        Theme.StyleButton(cancel);
        Theme.StyleButton(again);
        Theme.StyleButton(_go, true);
        again.Click += (_, _) => RefreshPreview();
        _go.Click += (_, _) =>
        {
            if (!_last.HasChanges) return;
            Request = new DialogueReplaceRequest
            {
                Find = _find.Text ?? "",
                Replacement = _replace.Text ?? "",
                CaseSensitive = _case.Checked,
            };
            DialogResult = DialogResult.OK;
        };
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(again);
        bottom.Controls.Add(_go);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.Controls.Add(bottom, 0, root.RowCount++);

        Controls.Add(root);
        AcceptButton = _go;
        CancelButton = cancel;
        Shown += (_, _) => { RefreshPreview(); _find.Focus(); };
        _find.TextChanged += (_, _) => RefreshPreview();
        _replace.TextChanged += (_, _) => RefreshPreview();
    }

    private void AddCol(string name, string header, int width, float fill)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            Width = width,
            FillWeight = fill,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
    }

    private void RefreshPreview()
    {
        // TextChanged fires while the constructor is still adding controls; do not call the model before it exists.
        if (!IsHandleCreated) return;
        var request = new DialogueReplaceRequest
        {
            Find = _find.Text ?? "",
            Replacement = _replace.Text ?? "",
            CaseSensitive = _case.Checked,
        };
        try
        {
            _last = _preview(request, UseAllRows);
        }
        catch (Exception ex)
        {
            _last = new DialogueReplacePreview { Problem = "Preview failed: " + ex.Message };
        }
        _grid.Rows.Clear();
        foreach (var m in _last.Matches)
        {
            int i = _grid.Rows.Add(m.ObjectName + " · " + m.EventName, m.Key, m.BeforeVisible, m.AfterVisible,
                m.Note.Length > 0 ? m.Note : (m.Matches + " replacement(s)"));
            _grid.Rows[i].Tag = m;
            if (m.Condition.Length > 0) _grid.Rows[i].Cells["row"].ToolTipText = m.Condition;
        }
        _status.Text = "  " + _last.Describe();
        _status.ForeColor = _last.Problem.Length > 0 ? Theme.Orange : Theme.TextDim;
        _go.Enabled = _last.HasChanges;
        _go.Text = _last.HasChanges ? "Replace " + _last.Matches.Count + " row(s)" : "Replace";
    }
}
