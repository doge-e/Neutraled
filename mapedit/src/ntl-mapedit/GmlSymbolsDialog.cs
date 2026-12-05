namespace NtlMapEdit;

/// <summary>
/// Task 71: read-only browse window for the GML symbol index.
/// Nothing here edits code: a double-click has exactly one effect, asking the host to open the indexed location.
/// </summary>
internal sealed class GmlSymbolsDialog : Form
{
    private readonly GmlSymbolIndex _index;
    private readonly Action<string, int, bool> _jump;
    private readonly TextBox _filter = new();
    private readonly ListView _defs = new();
    private readonly ListView _refs = new();
    private readonly Label _summary = new();
    private readonly Label _refHeader = new();
    private readonly TextBox _diagnostics = new();
    private readonly Button _go = new();

    public GmlSymbolsDialog(GmlSymbolIndex index, Action<string, int, bool> jump, string? focus = null)
    {
        _index = index;
        _jump = jump;
        Text = "GML symbols — definitions, references, diagnostics";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 680);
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

        _summary.Dock = DockStyle.Fill;
        _summary.TextAlign = ContentAlignment.MiddleLeft;
        _summary.Text = index.DefinitionCount + " definition(s) · " + index.ReferenceCount + " reference(s) · "
            + index.DiagnosticCount + " diagnostic(s)"
            + (index.BufferIncluded ? " · includes the unsaved editor buffer" : "");
        Theme.StyleLabel(_summary, Theme.TextDim);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        root.Controls.Add(_summary, 0, root.RowCount++);

        var filterRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Bg1 };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var fl = new Label { Text = "Filter", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(fl, Theme.TextDim);
        _filter.Dock = DockStyle.Fill;
        Theme.StyleTextBox(_filter);
        _filter.TextChanged += (_, _) => RefreshDefinitions();
        filterRow.Controls.Add(fl, 0, 0);
        filterRow.Controls.Add(_filter, 1, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        root.Controls.Add(filterRow, 0, root.RowCount++);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            BackColor = Theme.Line,
            Panel1MinSize = 120,
            Panel2MinSize = 100,
        };
        split.Panel1.BackColor = Theme.Bg1;
        split.Panel2.BackColor = Theme.Bg1;

        var defHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 22,
            Text = "Definitions — double-click to jump to the declaration",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(defHeader, Theme.Accent);
        StyleList(_defs);
        _defs.Columns.Add("Kind", 74);
        _defs.Columns.Add("Symbol", 230);
        _defs.Columns.Add("File", 360);
        _defs.Columns.Add("Line", 54, HorizontalAlignment.Right);
        _defs.SelectedIndexChanged += (_, _) => ShowReferences();
        _defs.DoubleClick += (_, _) => JumpDefinition();
        split.Panel1.Controls.Add(_defs);
        split.Panel1.Controls.Add(defHeader);

        _refHeader.Dock = DockStyle.Top;
        _refHeader.Height = 22;
        _refHeader.Text = "References — select a definition above";
        _refHeader.TextAlign = ContentAlignment.MiddleLeft;
        Theme.StyleLabel(_refHeader, Theme.Accent);
        StyleList(_refs);
        _refs.Columns.Add("Kind", 74);
        _refs.Columns.Add("File", 300);
        _refs.Columns.Add("Line", 54, HorizontalAlignment.Right);
        _refs.Columns.Add("Snippet", 420);
        _refs.DoubleClick += (_, _) => JumpReference();
        split.Panel2.Controls.Add(_refs);
        split.Panel2.Controls.Add(_refHeader);

        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(split, 0, root.RowCount++);

        var diagHeader = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Diagnostics (computed from the same text; comments and strings are ignored)",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(diagHeader, Theme.Orange);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        root.Controls.Add(diagHeader, 0, root.RowCount++);

        _diagnostics.Dock = DockStyle.Fill;
        _diagnostics.Multiline = true;
        _diagnostics.ReadOnly = true;
        _diagnostics.ScrollBars = ScrollBars.Vertical;
        _diagnostics.BackColor = Theme.Bg2;
        _diagnostics.ForeColor = Theme.Text;
        _diagnostics.BorderStyle = BorderStyle.FixedSingle;
        _diagnostics.Font = Theme.Mono(8.5f);
        _diagnostics.Text = index.Diagnostics.Count == 0
            ? "(no diagnostics)"
            : string.Join(Environment.NewLine, index.Diagnostics.Take(300).Select(d =>
                d.SeverityLabel + ": " + d.Message + (string.IsNullOrEmpty(d.Path) ? "" : "  [" + d.Path + ":" + d.Line + "]")));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.Controls.Add(_diagnostics, 0, root.RowCount++);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Theme.Bg1,
        };
        var close = new Button { Text = "Close", Width = 84, Height = 28 };
        Theme.StyleButton(close);
        close.Click += (_, _) => Close();
        _go.Text = "Go to definition";
        _go.Width = 118;
        _go.Height = 28;
        Theme.StyleButton(_go);
        _go.Click += (_, _) => JumpDefinition();
        buttons.Controls.Add(close);
        buttons.Controls.Add(_go);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.Controls.Add(buttons, 0, root.RowCount++);

        Controls.Add(root);
        RefreshDefinitions();

        if (!string.IsNullOrWhiteSpace(focus))
        {
            string f = focus.Trim();
            var hit = _index.Definitions.FirstOrDefault(d => d.Name.Equals(f, StringComparison.OrdinalIgnoreCase));
            if (hit != null) SelectDefinition(hit);
        }
        Shown += (_, _) =>
        {
            if (_defs.SelectedItems.Count == 0 && _defs.Items.Count > 0) _defs.Items[0].Selected = true;
            _filter.Focus();
        };
    }

    private static void StyleList(ListView list)
    {
        list.Dock = DockStyle.Fill;
        list.View = View.Details;
        list.FullRowSelect = true;
        list.MultiSelect = false;
        list.HideSelection = false;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.BorderStyle = BorderStyle.FixedSingle;
        list.BackColor = Theme.Bg2;
        list.ForeColor = Theme.Text;
        list.Font = Theme.Mono(8.5f);
    }

    private void RefreshDefinitions()
    {
        string q = _filter.Text.Trim();
        var selected = SelectedDefinition();
        _defs.BeginUpdate();
        try
        {
            _defs.Items.Clear();
            foreach (var d in _index.Definitions)
            {
                if (q.Length > 0
                    && !d.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !d.Display.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !d.KindLabel.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                var item = new ListViewItem(new[] { d.KindLabel, d.Name, d.Display, d.Line.ToString() })
                {
                    Tag = d,
                };
                _defs.Items.Add(item);
            }
        }
        finally { _defs.EndUpdate(); }

        _go.Enabled = _defs.Items.Count > 0;
        if (selected != null)
        {
            var again = _defs.Items.Cast<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, selected));
            if (again != null) again.Selected = true;
        }
        if (_defs.SelectedItems.Count == 0 && _defs.Items.Count > 0) _defs.Items[0].Selected = true;
        ShowReferences();
    }

    private GmlSymbol? SelectedDefinition() =>
        _defs.SelectedItems.Count > 0 ? _defs.SelectedItems[0].Tag as GmlSymbol : null;

    private void SelectDefinition(GmlSymbol symbol)
    {
        foreach (ListViewItem item in _defs.Items)
        {
            if (!ReferenceEquals(item.Tag, symbol)) continue;
            item.Selected = true;
            item.EnsureVisible();
            return;
        }
    }

    private void ShowReferences()
    {
        var def = SelectedDefinition();
        _refs.BeginUpdate();
        try
        {
            _refs.Items.Clear();
            if (def == null)
            {
                _refHeader.Text = "References — select a definition above";
                return;
            }
            var list = _index.FindReferences(def.Name, 800);
            foreach (var r in list)
            {
                var item = new ListViewItem(new[]
                {
                    r.IsResource ? "resource" : "code",
                    r.Display,
                    r.Line.ToString(),
                    r.Snippet,
                })
                { Tag = r };
                _refs.Items.Add(item);
            }
            _refHeader.Text = "References for " + def.Name + " — " + list.Count + " shown"
                + (list.Count >= 800 ? " (capped; use text search for more)" : "");
        }
        finally { _refs.EndUpdate(); }
    }

    private void JumpDefinition()
    {
        if (SelectedDefinition() is not { } def) return;
        _jump(def.Path, def.Line, def.ReadOnly);
        Close();
    }

    private void JumpReference()
    {
        if (_refs.SelectedItems.Count == 0 || _refs.SelectedItems[0].Tag is not GmlReference r) return;
        _jump(r.Path, r.Line, r.ReadOnly);
        Close();
    }
}
