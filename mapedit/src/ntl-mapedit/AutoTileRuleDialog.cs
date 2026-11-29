using System.Drawing;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// "Set as autotile block…" dialog (P0-6a, phase 1).
///
/// Input is a 3×3 / 4×4 region rubber-banded with the right button in the tile palette; tile ids in the region map to 8 directions by relative position:
/// - 3×3: the middle cell is the center, and the four corners and four edges map directly to <see cref="AutoTileDirection"/>;
/// - 4×4: the center can be any of the four middle cells; **only the ring immediately around the center is used**, outer rings are ignored
///   (phase-1 conservative policy: 4×4 corner mapping has no general rule in DELTARUNE tilesets, and guessing wrong would damage vanilla art).
/// Each direction can be checked "Ignore" = unconstrained (directions that are empty in the region are checked by default and locked).
/// This dialog only produces the rule object; the caller (TilePaletteDialog) handles writing to disk and refreshing caches.
/// </summary>
internal sealed class AutoTileRuleDialog : Form
{
    /// <summary>Rule produced after OK; null when cancelled.</summary>
    public AutoTileRule? ResultRule { get; private set; }

    private readonly NativeTilesetInfo _info;
    private readonly Rectangle _region;
    private readonly int _size;
    private readonly int[] _regionIds;
    private readonly TextBox _nameBox = new();
    private readonly ComboBox _centerCombo = new();
    private readonly CheckBox[] _ignored = new CheckBox[AutoTile.DirectionCount];
    private readonly Label[] _idLabels = new Label[AutoTile.DirectionCount];
    private readonly Label _summaryHint = new();
    private int _centerCol = 1;
    private int _centerRow = 1;
    private bool _refreshing;

    public AutoTileRuleDialog(NativeTilesetInfo info, Rectangle region, AutoTileRuleSet existing)
    {
        _info = info;
        _region = region;
        _size = region.Width;
        _regionIds = new int[_size * _size];

        // Every cell in the region → tileset tile id (id = row * columnCount + column, matching the palette's NotifyPicked).
        int columns = Math.Max(1, info.Columns);
        for (int row = 0; row < _size; row++)
        {
            for (int col = 0; col < _size; col++)
            {
                int gx = region.X + col;
                int gy = region.Y + row;
                int id = gy * columns + gx;
                _regionIds[row * _size + col] = id >= 0 && id < info.TileCount ? id : 0;
            }
        }

        Text = "设为拼接块（自动拼接规则）";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        ClientSize = new Size(486, 424);

        int centerId = CenterTileId();
        _nameBox.Text = "拼接块 " + centerId;
        _nameBox.SetBounds(84, 12, 300, 24);
        Theme.StyleTextBox(_nameBox);
        Controls.Add(MakeLabel("规则名", 12, 16, 64));
        Controls.Add(_nameBox);

        var summary = MakeLabel(
            "tileset " + info.Name + " · 区域 " + region.Width + "×" + region.Height +
            "（列 " + region.X + "、行 " + region.Y + "） · 该 tileset 已有 " + existing.Rules.Count + " 条规则",
            12, 44, 462);
        Theme.StyleLabel(summary, Theme.TextDim);
        Controls.Add(summary);

        Controls.Add(MakeLabel("中心格", 12, 74, 64));
        _centerCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _centerCombo.FlatStyle = FlatStyle.Flat;
        _centerCombo.BackColor = Theme.Bg2;
        _centerCombo.ForeColor = Theme.Text;
        _centerCombo.SetBounds(84, 72, 180, 24);
        if (_size == 4)
        {
            _centerCombo.Items.Add("左上（区域 2,2 格）");
            _centerCombo.Items.Add("右上（区域 3,2 格）");
            _centerCombo.Items.Add("左下（区域 2,3 格）");
            _centerCombo.Items.Add("右下（区域 3,3 格）");
            _centerCombo.SelectedIndex = 0;
        }
        else
        {
            _centerCombo.Items.Add("中心（区域正中）");
            _centerCombo.SelectedIndex = 0;
            _centerCombo.Enabled = false;
        }
        _centerCombo.SelectedIndexChanged += (s, e) => OnCenterChanged();
        Controls.Add(_centerCombo);

        var header = MakeLabel("方向", 20, 106, 52);
        Theme.StyleLabel(header, Theme.TextDim);
        Controls.Add(header);
        var headerId = MakeLabel("区域里该方向的 tile", 84, 106, 220);
        Theme.StyleLabel(headerId, Theme.TextDim);
        Controls.Add(headerId);
        var headerIgnore = MakeLabel("忽略", 332, 106, 52);
        Theme.StyleLabel(headerIgnore, Theme.TextDim);
        Controls.Add(headerIgnore);

        for (int d = 0; d < AutoTile.DirectionCount; d++)
        {
            int y = 128 + d * 24;
            var dir = (AutoTileDirection)d;
            Controls.Add(MakeLabel(AutoTile.DirectionName(dir), 20, y + 2, 52));
            var idLabel = MakeLabel("", 84, y + 2, 220);
            _idLabels[d] = idLabel;
            Controls.Add(idLabel);
            var cb = new CheckBox
            {
                Text = "",
                AutoSize = false,
            };
            cb.SetBounds(332, y, 60, 22);
            cb.BackColor = Theme.Bg1;
            cb.ForeColor = Theme.Text;
            cb.FlatStyle = FlatStyle.Flat;
            cb.CheckedChanged += (s, e) => { if (!_refreshing) UpdateSummaryHint(); };
            _ignored[d] = cb;
            Controls.Add(cb);
        }

        // Summary row: shows "how many directions will be constrained" and the 4×4 corner note above the buttons, so users do not assume 4×4 corners also take part in the mapping.
        _summaryHint.SetBounds(12, 324, 462, 52);
        Theme.StyleLabel(_summaryHint, Theme.TextDim);
        Controls.Add(_summaryHint);

        var ok = new Button { Text = "确定" };
        ok.SetBounds(300, 380, 80, 28);
        Theme.StyleButton(ok, true);
        ok.Click += (s, e) => Confirm();
        Controls.Add(ok);

        var cancel = new Button { Text = "取消" };
        cancel.SetBounds(390, 380, 80, 28);
        Theme.StyleButton(cancel);
        cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(cancel);

        AcceptButton = ok;
        CancelButton = cancel;

        RefreshDirections();
        Shown += (s, e) => Theme.EnableDarkTitleBar(this);
    }

    private static Label MakeLabel(string text, int x, int y, int width) => new()
    {
        Text = text,
        Left = x,
        Top = y,
        Width = width,
        Height = 20,
        ForeColor = Theme.Text,
        Font = Theme.UI(9f),
        TextAlign = ContentAlignment.MiddleLeft,
    };

    private void OnCenterChanged()
    {
        if (_size == 4)
        {
            int idx = Math.Max(0, _centerCombo.SelectedIndex);
            _centerCol = idx is 1 or 3 ? 2 : 1;
            _centerRow = idx >= 2 ? 2 : 1;
        }
        else
        {
            _centerCol = 1;
            _centerRow = 1;
        }
        RefreshDirections();
    }

    /// <summary>Recomputes the 8-direction preview for the current center; directions that are empty in the region are forced to "Ignore" and locked.</summary>
    private void RefreshDirections()
    {
        _refreshing = true;
        var preview = BuildRule("preview");
        for (int d = 0; d < AutoTile.DirectionCount; d++)
        {
            int id = preview?.NeighborTileIds[d] ?? 0;
            if (id > 0)
            {
                _idLabels[d].Text = "tile " + id;
                _ignored[d].Enabled = true;
            }
            else
            {
                _idLabels[d].Text = "（区域里这一格是空格 → 不约束）";
                _ignored[d].Enabled = false;
                _ignored[d].Checked = true;
            }
        }
        _refreshing = false;
        UpdateSummaryHint();
    }

    private void UpdateSummaryHint()
    {
        var rule = BuildRule("preview");
        int constraints = rule?.ConstraintCount ?? 0;
        string text = constraints == 0
            ? "当前中心没有任何约束（这一圈可能全是空格）：确定后保存的规则不会补格子。"
            : $"当前中心将约束 {constraints} 个方向（其余方向忽略）。";
        if (_size == 4)
        {
            text += "\r\n4×4 区域只学习紧邻中心的 3×3 一圈，4×4 的外圈与四个角不参与映射：" +
                    "角格需要当成邻接的话，请手工在规则里补，或改用 3×3 区域框选。";
        }
        _summaryHint.Text = text;
    }

    /// <summary>Tile id of the current center (taken from the region data).</summary>
    private int CenterTileId()
    {
        if (_centerCol < 0 || _centerCol >= _size || _centerRow < 0 || _centerRow >= _size) return 0;
        return _regionIds[_centerRow * _size + _centerCol];
    }

    private AutoTileRule? BuildRule(string name) =>
        AutoTile.FromRegion(name, _size, _centerCol, _centerRow, _regionIds);

    private void Confirm()
    {
        string name = _nameBox.Text.Trim();
        if (name.Length == 0) name = "拼接块 " + CenterTileId();
        var rule = AutoTile.FromRegion(name, _size, _centerCol, _centerRow, _regionIds);
        if (rule == null || rule.CenterTileId <= 0)
        {
            MessageBox.Show(this, "中心格不是有效 tile（tile id 为 0），无法登记拼接块。", "设为拼接块",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        for (int d = 0; d < AutoTile.DirectionCount; d++)
        {
            if (_ignored[d].Checked)
            {
                rule.NeighborTileIds[d] = 0;
                rule.IgnoredDirections[d] = true;
            }
        }
        ResultRule = rule;
        DialogResult = DialogResult.OK;
        Close();
    }
}
