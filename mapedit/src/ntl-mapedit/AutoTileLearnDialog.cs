using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Confirmation dialog for P0-6b "Learn autotile rules from selection…".
/// Flow: scan with the current threshold → the table lists "center tile / per-direction constraints / sample count" → the user unchecks unwanted rules →
/// on OK the checked rules are merged into the rule set and written to &lt;tileset&gt;.json.
/// The threshold and each rule's sample count are written into the JSON with the rule (AutoTileRule.Confidence / SampleCount).
/// </summary>
internal sealed class AutoTileLearnDialog : Form
{
    private readonly IReadOnlyList<UndertaleRoom.Layer> _layers;
    private readonly Rectangle? _rect;
    private readonly string _tilesetKey;
    private readonly AutoTileRuleSet _set;
    private readonly string _savePath;
    private readonly NumericUpDown _threshold = new();
    private readonly Button _relearn = new();
    private readonly ListView _list = new();
    private readonly Label _stats = new();
    private readonly Button _ok = new();
    private readonly Button _cancel = new();
    private readonly HashSet<string> _unchecked = new(StringComparer.Ordinal);
    private AutoTileLearnResult _result = new();

    /// <summary>Number of rules written into the rule set this time (valid after OK).</summary>
    public int SavedRuleCount { get; private set; }

    /// <summary>Rule file path (valid after OK; null if writing to disk failed).</summary>
    public string? SavedPath { get; private set; }

    public AutoTileLearnDialog(
        IReadOnlyList<UndertaleRoom.Layer> layers,
        Rectangle? cellRect,
        string tilesetKey,
        AutoTileRuleSet existing,
        string savePath)
    {
        _layers = layers ?? Array.Empty<UndertaleRoom.Layer>();
        _rect = cellRect;
        _tilesetKey = tilesetKey;
        _set = existing ?? new AutoTileRuleSet();
        _savePath = savePath;

        Text = "Learn Autotile Rules from Selection";
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(660, 452);
        MinimumSize = new Size(560, 420);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);

        string source = cellRect is { Width: > 0, Height: > 0 } r
            ? $"selection {r.Width}×{r.Height} cells (col {r.X}, row {r.Y})"
            : $"all non-empty cells in the whole layer ({_layers.Count} native tile layers)";
        var caption = new Label
        {
            Text = $"tileset: {tilesetKey} · source: {source}\r\n" +
                   "For every non-empty cell in the selection, count the values of its 8 neighbors around the center tile; a direction is written as a constraint only when its frequency reaches the threshold.\r\n" +
                   "Rules will be written to: " + savePath,
        };
        caption.SetBounds(16, 12, 628, 52);
        Theme.StyleLabel(caption, Theme.TextDim);

        var thresholdLabel = new Label { Text = "Confidence threshold: " };
        thresholdLabel.SetBounds(16, 74, 84, 22);
        Theme.StyleLabel(thresholdLabel);

        _threshold.Minimum = (decimal)AutoTileLearn.MinThreshold;
        _threshold.Maximum = (decimal)AutoTileLearn.MaxThreshold;
        _threshold.Increment = 0.05m;
        _threshold.DecimalPlaces = 2;
        _threshold.Value = (decimal)AutoTileLearn.DefaultThreshold;
        _threshold.SetBounds(102, 72, 64, 24);
        _threshold.BackColor = Theme.Bg2;
        _threshold.ForeColor = Theme.Text;
        _threshold.BorderStyle = BorderStyle.FixedSingle;

        _relearn.Text = "Re-learn with this threshold";
        _relearn.SetBounds(176, 71, 150, 26);
        Theme.StyleButton(_relearn);
        _relearn.Click += (s, e) => LearnNow();

        _list.SetBounds(16, 108, 628, 236);
        _list.View = View.Details;
        _list.CheckBoxes = true;
        _list.FullRowSelect = true;
        _list.GridLines = false;
        _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _list.BackColor = Theme.Bg2;
        _list.ForeColor = Theme.Text;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.Columns.Add("Enabled", 48);
        _list.Columns.Add("Center tile", 96);
        _list.Columns.Add("Learned direction constraints (direction=neighbor tile id)", 380);
        _list.Columns.Add("Samples", 72);
        _list.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        _list.Resize += (s, e) => LayoutColumns();

        _stats.SetBounds(16, 352, 628, 22);
        Theme.StyleLabel(_stats, Theme.Text);

        var hint = new Label
        {
            Text = "A higher threshold is more conservative (only directions that almost never differ are learned); unchecked rows are not written to the rule file.\r\n" +
                   "Checked rows replace same-named rules in the current rule set (named 'tile <center id>').",
        };
        hint.SetBounds(16, 376, 628, 40);
        Theme.StyleLabel(hint, Theme.TextDim);

        _ok.Text = "Save Rules";
        _ok.SetBounds(472, 414, 84, 28);
        Theme.StyleButton(_ok, true);
        _ok.Click += (s, e) => Confirm();

        _cancel.Text = "Cancel";
        _cancel.SetBounds(560, 414, 84, 28);
        Theme.StyleButton(_cancel);
        _cancel.DialogResult = DialogResult.Cancel;

        AcceptButton = _ok;
        CancelButton = _cancel;
        Controls.AddRange(new Control[] { caption, thresholdLabel, _threshold, _relearn, _list, _stats, hint, _ok, _cancel });
        _ok.DialogResult = DialogResult.None;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
        LayoutColumns();
        LearnNow();
    }

    private void LayoutColumns()
    {
        int fixedWidth = _list.Columns[0].Width + _list.Columns[1].Width + _list.Columns[3].Width;
        int rest = _list.ClientSize.Width - fixedWidth - 2;
        _list.Columns[2].Width = Math.Max(160, rest);
    }

    /// <summary>Rescans with the current threshold and rebuilds the table (keeping rows the user unchecked).</summary>
    private void LearnNow()
    {
        float threshold = (float)_threshold.Value;
        _result = AutoTileLearn.Learn(_layers, _rect, threshold);
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var rule in _result.Rules)
            {
                var item = new ListViewItem(rule.Name);
                item.SubItems.Add(rule.CenterTileId.ToString());
                item.SubItems.Add(AutoTileLearn.DescribeConstraints(rule));
                item.SubItems.Add(rule.SampleCount.ToString());
                item.Tag = rule;
                item.Checked = !_unchecked.Contains(rule.Name);
                _list.Items.Add(item);
            }
        }
        finally
        {
            _list.EndUpdate();
        }
        UpdateStats(threshold);
    }

    private void UpdateStats(float threshold)
    {
        string skipped = "";
        if (_result.SkippedTileIds.Count > 0)
        {
            string ids = string.Join(", ", _result.SkippedTileIds.Take(12));
            if (_result.SkippedTileIds.Count > 12) ids += " …";
            skipped = " (samples < " + AutoTileLearn.MinSamples + ", skipped " + ids + ")";
        }
        _stats.Text = $"Non-empty cells scanned: {_result.ScannedCells} / rules generated: {_result.GeneratedRules} / skipped {_result.SkippedCenters} center tiles{skipped}" +
                      $" · threshold {threshold:0.00}";
        if (_result.ScannedCells == 0)
        {
            _stats.Text = "No native tiles in the selection (empty cells are not samples): paint a small patch on this layer first, then learn.";
        }
    }

    private void Confirm()
    {
        var rules = new List<AutoTileRule>();
        foreach (ListViewItem item in _list.Items)
        {
            if (!item.Checked) continue;
            if (item.Tag is AutoTileRule rule) rules.Add(rule);
        }
        if (rules.Count == 0)
        {
            MessageBox.Show(this, "No rules checked: check at least one row, or click Cancel.", "Learn Autotile Rules",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
            return;
        }
        var before = _set.Rules.ToList();
        int merged = AutoTileLearn.Merge(_set, rules);
        if (!AutoTile.Save(_set, gameRoot: null, path: _savePath))
        {
            // permission/disk errors must be visible to the user, not passed off as success; also roll back the in-memory rule set
            // so the caller does not assume "merged already" while canvas behavior diverges from disk.
            _set.Rules.Clear();
            _set.Rules.AddRange(before);
            MessageBox.Show(this, "Failed to save rules (directory not writable or disk full):\n" + _savePath, "Learn Autotile Rules",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            DialogResult = DialogResult.None;
            return;
        }
        SavedRuleCount = merged;
        SavedPath = _savePath;
        DialogResult = DialogResult.OK;
    }
}
