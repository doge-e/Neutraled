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

        Text = "从选区学习自动拼接规则";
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
            ? $"选区 {r.Width}×{r.Height} 格（列 {r.X}、行 {r.Y}）"
            : $"整层所有非空格（{_layers.Count} 个原生瓦片层）";
        var caption = new Label
        {
            Text = $"tileset：{tilesetKey}　·　来源：{source}\r\n" +
                   "对选区里每个非空格，按中心 tile 统计它 8 邻域的取值；只有某方向出现频率达到阈值才写成约束。\r\n" +
                   "规则会写进：" + savePath,
        };
        caption.SetBounds(16, 12, 628, 52);
        Theme.StyleLabel(caption, Theme.TextDim);

        var thresholdLabel = new Label { Text = "置信度阈值：" };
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

        _relearn.Text = "按此阈值重新学习";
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
        _list.Columns.Add("启用", 48);
        _list.Columns.Add("中心 tile", 96);
        _list.Columns.Add("学到的方向约束（方向=邻接 tile id）", 380);
        _list.Columns.Add("样本数", 72);
        _list.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        _list.Resize += (s, e) => LayoutColumns();

        _stats.SetBounds(16, 352, 628, 22);
        Theme.StyleLabel(_stats, Theme.Text);

        var hint = new Label
        {
            Text = "阈值越高越保守（只学几乎从不例外的方向）；取消勾选的行不会写进规则文件。\r\n" +
                   "勾选「启用」的行按当前规则集同名替换（名字是「tile <中心 id>」）。",
        };
        hint.SetBounds(16, 376, 628, 40);
        Theme.StyleLabel(hint, Theme.TextDim);

        _ok.Text = "保存规则";
        _ok.SetBounds(472, 414, 84, 28);
        Theme.StyleButton(_ok, true);
        _ok.Click += (s, e) => Confirm();

        _cancel.Text = "取消";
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
            skipped = "（样本 < " + AutoTileLearn.MinSamples + " 跳过：" + ids + "）";
        }
        _stats.Text = $"扫描非空格 {_result.ScannedCells} / 生成规则 {_result.GeneratedRules} / 跳过 {_result.SkippedCenters} 个中心 tile{skipped}" +
                      $"　·　阈值 {threshold:0.00}";
        if (_result.ScannedCells == 0)
        {
            _stats.Text = "选区内没有原生图块（空格不算样本）：先在这个图层上画好一小块再学习。";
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
            MessageBox.Show(this, "没有勾选任何规则：至少要勾一行，或者点「取消」。", "学习自动拼接规则",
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
            MessageBox.Show(this, "规则保存失败（目录不可写或磁盘已满）：\n" + _savePath, "学习自动拼接规则",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            DialogResult = DialogResult.None;
            return;
        }
        SavedRuleCount = merged;
        SavedPath = _savePath;
        DialogResult = DialogResult.OK;
    }
}
