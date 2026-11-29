using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Chapter statistics and data QA (P2-8). **Read-only**: counts and displays only, never modifies any room data.
/// The table can be sorted, rules can be checked, and double-clicking a row jumps to that room (through a callback passed in at construction; the window never drives the editor itself).
/// All statistics logic lives in <see cref="ChapterStats"/>; this class only handles the UI.
/// </summary>
public sealed class ChapterStatsDialog : Form
{
    private readonly GameData _game;
    private readonly Action<UndertaleRoom>? _jump;

    private readonly DataGridView _grid = new();
    private readonly Label _summary = new();
    private readonly FlowLayoutPanel _rules = new();
    private readonly List<CheckBox> _ruleBoxes = new();
    private readonly ToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 300 };

    private List<ChapterStatsRow> _rows = new();
    private int _sortColumn = -1;
    private bool _sortAscending = true;

    /// <summary>Rows currently in the table (in sorted order; self-tests can assert on the contents).</summary>
    public IReadOnlyList<ChapterStatsRow> Rows => _rows;

    /// <summary>QA rules currently checked (none checked = statistics only, no QA).</summary>
    public IReadOnlyList<ChapterIssueKind> ActiveRules
    {
        get
        {
            var list = new List<ChapterIssueKind>();
            for (int i = 0; i < _ruleBoxes.Count && i < ChapterStats.AllIssueKinds.Length; i++)
            {
                if (_ruleBoxes[i].Checked) list.Add(ChapterStats.AllIssueKinds[i]);
            }
            return list;
        }
    }

    public ChapterStatsDialog(GameData game, Action<UndertaleRoom>? jump = null)
    {
        _game = game;
        _jump = jump;

        Text = "Chapter Stats & QA";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1020, 640);
        MinimumSize = new Size(720, 420);
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(10, 8, 10, 8),
            BackColor = Theme.Bg0,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var caption = new Label
        {
            Text = "Read-only stats: lists each room's size and entity categories in data.Rooms resource order; tick QA rules to show only rooms with problems. Double-click a row to jump to that room.",
            AutoSize = true,
            MaximumSize = new Size(990, 0),
            ForeColor = Theme.TextDim,
            Margin = new Padding(0, 0, 0, 6),
        };
        root.Controls.Add(caption, 0, 0);

        BuildRules();
        root.Controls.Add(_rules, 0, 1);

        BuildGrid();
        root.Controls.Add(_grid, 0, 2);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 6, 0, 0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _summary.AutoSize = true;
        _summary.ForeColor = Theme.TextDim;
        _summary.Margin = new Padding(0, 6, 0, 0);
        footer.Controls.Add(_summary, 0, 0);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Width = 88, Height = 28 };
        Theme.StyleButton(close);
        close.Click += (s, e) => Close();
        footer.Controls.Add(close, 1, 0);
        root.Controls.Add(footer, 0, 3);

        Controls.Add(root);
        CancelButton = close;

        Reload();
    }

    private void BuildRules()
    {
        _rules.Dock = DockStyle.Fill;
        _rules.FlowDirection = FlowDirection.LeftToRight;
        _rules.WrapContents = true;
        _rules.AutoSize = true;
        _rules.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _rules.BackColor = Theme.Bg0;
        _rules.Margin = new Padding(0, 0, 0, 6);
        var tag = new Label
        {
            Text = "QA rules:",
            AutoSize = true,
            ForeColor = Theme.Text,
            Margin = new Padding(0, 4, 6, 4),
        };
        _rules.Controls.Add(tag);
        foreach (var kind in ChapterStats.AllIssueKinds)
        {
            var box = new CheckBox
            {
                Text = ChapterStats.IssueName(kind),
                Checked = true,
                AutoSize = true,
                ForeColor = Theme.Text,
                Margin = new Padding(0, 4, 14, 4),
            };
            _tip.SetToolTip(box, ChapterStats.IssueDescription(kind));
            box.CheckedChanged += (s, e) => RefreshRows();
            _ruleBoxes.Add(box);
            _rules.Controls.Add(box);
        }
    }

    private void BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Theme.Bg0;
        _grid.GridColor = Theme.Line;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.AllowUserToOrderColumns = false;
        _grid.RowHeadersVisible = false;
        _grid.AutoGenerateColumns = false;
        _grid.ReadOnly = true;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Bg2;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Bg3;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.UI(9f);
        _grid.DefaultCellStyle.BackColor = Theme.Bg1;
        _grid.DefaultCellStyle.ForeColor = Theme.Text;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.Bg3;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        _grid.DefaultCellStyle.Font = Theme.UI(9f);
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        GridSafety.Attach(_grid);

        AddColumn("No.", 58);
        AddColumn("Room", 260);
        AddColumn("W×H", 96);
        AddColumn("Instances", 72);
        AddColumn("Tiles", 72);
        AddColumn("Layers", 68);
        AddColumn("Category breakdown", 270);
        AddColumn("Tags", 300);

        _grid.ColumnHeaderMouseClick += OnHeaderClick;
        _grid.CellDoubleClick += OnCellDoubleClick;
        _grid.DataBindingComplete += (s, e) => { };
    }

    private void AddColumn(string header, int width)
    {
        var col = new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            Name = header,
            Width = width,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Programmatic,
            DefaultCellStyle = { Alignment = header == "Room" || header == "Category breakdown" || header == "Tags"
                ? DataGridViewContentAlignment.MiddleLeft
                : DataGridViewContentAlignment.MiddleRight },
        };
        _grid.Columns.Add(col);
    }

    private void Reload()
    {
        _rows = ChapterStats.Build(_game.Data, ActiveRules);
        Populate();
    }

    private void RefreshRows()
    {
        _rows = ChapterStats.Build(_game.Data, ActiveRules);
        _sortColumn = -1;   // After the rules change the old sort means little; go back to data.Rooms order
        Populate();
    }

    private void Populate()
    {
        _grid.SuspendLayout();
        try
        {
            _grid.Rows.Clear();
            foreach (var row in _rows)
            {
                int i = _grid.Rows.Add(row.Index, row.Name, row.SizeText, row.InstanceCount, row.TileCount,
                    row.LayerCount, row.CategoryText, row.MarkerText);
                var gridRow = _grid.Rows[i];
                gridRow.Tag = row;
                if (row.Flagged) gridRow.DefaultCellStyle.ForeColor = Theme.Orange;
            }
            _summary.Text = ChapterStats.Summary(_rows.Count, ChapterStats.FlaggedCount(_rows));
        }
        finally
        {
            _grid.ResumeLayout();
        }
    }

    private void OnHeaderClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.ColumnIndex >= _grid.Columns.Count) return;
        if (_sortColumn == e.ColumnIndex) _sortAscending = !_sortAscending;
        else { _sortColumn = e.ColumnIndex; _sortAscending = true; }
        _rows = ChapterStats.SortRows(_rows, _sortColumn, _sortAscending);
        Populate();
        foreach (DataGridViewColumn col in _grid.Columns) col.HeaderCell.SortGlyphDirection = SortOrder.None;
        _grid.Columns[_sortColumn].HeaderCell.SortGlyphDirection = _sortAscending ? SortOrder.Ascending : SortOrder.Descending;
    }

    private void OnCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
        if (_grid.Rows[e.RowIndex].Tag is not ChapterStatsRow row) return;
        ChapterStats.ActivateRow(row, _jump);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
        _grid.ClearSelection();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
