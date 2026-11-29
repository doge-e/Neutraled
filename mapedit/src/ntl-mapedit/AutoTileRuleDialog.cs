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

        Text = "Set as Autotile (Auto-Tiling Rule)";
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
        _nameBox.Text = "Autotile " + centerId;
        _nameBox.SetBounds(84, 12, 300, 24);
        Theme.StyleTextBox(_nameBox);
        Controls.Add(MakeLabel("Rule name", 12, 16, 64));
        Controls.Add(_nameBox);

        var summary = MakeLabel(
            "tileset " + info.Name + " · region " + region.Width + "×" + region.Height +
            " (col " + region.X + ", row " + region.Y + ") · this tileset already has " + existing.Rules.Count + " rules",
            12, 44, 462);
        Theme.StyleLabel(summary, Theme.TextDim);
        Controls.Add(summary);

        Controls.Add(MakeLabel("Center cell", 12, 74, 64));
        _centerCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _centerCombo.FlatStyle = FlatStyle.Flat;
        _centerCombo.BackColor = Theme.Bg2;
        _centerCombo.ForeColor = Theme.Text;
        _centerCombo.SetBounds(84, 72, 180, 24);
        if (_size == 4)
        {
            _centerCombo.Items.Add("Top-left (region 2,2)");
            _centerCombo.Items.Add("Top-right (region 3,2)");
            _centerCombo.Items.Add("Bottom-left (region 2,3)");
            _centerCombo.Items.Add("Bottom-right (region 3,3)");
            _centerCombo.SelectedIndex = 0;
        }
        else
        {
            _centerCombo.Items.Add("Center (middle of the region)");
            _centerCombo.SelectedIndex = 0;
            _centerCombo.Enabled = false;
        }
        _centerCombo.SelectedIndexChanged += (s, e) => OnCenterChanged();
        Controls.Add(_centerCombo);

        var header = MakeLabel("Direction", 20, 106, 52);
        Theme.StyleLabel(header, Theme.TextDim);
        Controls.Add(header);
        var headerId = MakeLabel("Tile in that direction within the region", 84, 106, 220);
        Theme.StyleLabel(headerId, Theme.TextDim);
        Controls.Add(headerId);
        var headerIgnore = MakeLabel("Ignore", 332, 106, 52);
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

        var ok = new Button { Text = "OK" };
        ok.SetBounds(300, 380, 80, 28);
        Theme.StyleButton(ok, true);
        ok.Click += (s, e) => Confirm();
        Controls.Add(ok);

        var cancel = new Button { Text = "Cancel" };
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
                _idLabels[d].Text = "(this cell in the region is empty → unconstrained)";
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
            ? "The current center has no constraints (this ring may be all empty): the rule saved on OK will not fill any tiles."
            : $"The current center will constrain {constraints} directions (other directions are ignored).";
        if (_size == 4)
        {
            text += "\r\nA 4×4 region only learns the 3×3 ring directly around the center; the outer ring and the four corners of the 4×4 do not participate in the mapping:" +
                    "If corner cells must count as adjacent, add them to the rule manually or select a 3×3 region instead.";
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
        if (name.Length == 0) name = "Autotile " + CenterTileId();
        var rule = AutoTile.FromRegion(name, _size, _centerCol, _centerRow, _regionIds);
        if (rule == null || rule.CenterTileId <= 0)
        {
            MessageBox.Show(this, "The center cell is not a valid tile (tile id is 0); cannot register an autotile.", "Set as Autotile",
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
