using System.Text.Json;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// The edit window for one battle. A battle is bound to an entity on the map (room + instance ID),
/// and the map editor opens this when that entity is selected - the trigger conditions (room/coordinates) come from the entity itself, so nothing has to be typed in.
/// </summary>
public sealed class BattleEditDialog : Form
{
    private readonly GameData _gd;
    private readonly BattleDef _b;
    private readonly string _room;
    private readonly uint _instanceId;
    private readonly string _objectName;

    private readonly TextBox _id = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _kind = new();
    private readonly ComboBox _triggerMode = new();
    private readonly CheckBox _enabled = new();
    private readonly TextBox _startMessage = new();
    private readonly TextBox _roundLimit = new();
    private readonly CheckBox _loopLast = new();
    private readonly TextBox _tension = new();
    private readonly TextBox _preDelay = new();

    private readonly DataGridView _enemyGrid = new();
    private readonly DataGridView _barrageGrid = new();
    private readonly ListBox _turnList = new();
    private readonly TextBox _turnMessage = new();
    private readonly TextBox _turnDuration = new();
    private readonly List<TurnDef> _turns = new();
    private TurnDef? _currentTurn;

    private readonly TextBox _owMode = new();
    private readonly TextBox _owDuration = new();
    private readonly TextBox _owDamage = new();
    private readonly TextBox _owRadius = new();
    private readonly TextBox _owSprite = new();
    private readonly DataGridView _patternGrid = new();

    private readonly TextBox _trigFlag = new();
    private readonly TextBox _trigRadius = new();
    private readonly CheckBox _trigOnce = new();
    private readonly CheckBox _persistOnce = new();
    private readonly TextBox _vicFlags = new();
    private readonly TextBox _vicClear = new();
    private readonly TextBox _vicHeal = new();
    private readonly TextBox _vicRoom = new();
    private readonly TextBox _vicBattle = new();
    private readonly TextBox _vicMsg = new();
    private readonly TextBox _defFlags = new();
    private readonly TextBox _defClear = new();
    private readonly TextBox _defHeal = new();
    private readonly TextBox _defRoom = new();
    private readonly TextBox _defBattle = new();
    private readonly TextBox _defMsg = new();

    private readonly Label _error = new();

    // Live preview on the right (pure UI, not part of saving; coalesced refreshes every 200 ms)
    private readonly BattlePreviewControl _preview = new();
    private readonly Label _previewHint = new();
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 200 };
    private bool _previewDirty = true;

    public BattleEditDialog(GameData gd, BattleDef battle, string room, uint instanceId, string objectName)
    {
        _gd = gd;
        _b = battle;
        _room = room;
        _instanceId = instanceId;
        _objectName = objectName;

        // The title explicitly marks the mod layer: vanilla has no such thing as a "battle entry" on this entity, what the dialog edits is the Neutraled sidecar.
        Text = "Neutraled extra battle -- " + (string.IsNullOrEmpty(room) ? "no room bound" : room) + " / " + objectName + " #" + instanceId;
        // The preview panel takes the right column, and the window is clamped to the screen working area so it stays usable on small screens.
        MinimumSize = new Size(1000, 640);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Clamp(wa.Width - 80, 980, 1280), Math.Clamp(wa.Height - 120, 620, 820));
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        MinimizeBox = false;

        BuildUi();
        LoadBattle();

        // Preview: changes in any input control only set the dirty flag, then one 200 ms coalesced rebuild of the snapshot follows.
        HookPreviewEvents(this);
        RefreshPreview();
        _previewTimer.Tick += (s, e) =>
        {
            if (!_previewDirty) return;
            _previewDirty = false;
            RefreshPreview();
        };
        _previewTimer.Start();
        FormClosed += (s, e) =>
        {
            _previewTimer.Stop();
            _previewTimer.Dispose();
        };
    }

    private void BuildUi()
    {
        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
        tabs.TabPages.Add(BuildBasicTab());
        tabs.TabPages.Add(BuildEnemyTab());
        tabs.TabPages.Add(BuildTurnTab());
        tabs.TabPages.Add(BuildOverworldTab());
        tabs.TabPages.Add(BuildTriggerTab());

        _error.Dock = DockStyle.Fill;
        _error.ForeColor = Theme.Red;
        _error.TextAlign = ContentAlignment.MiddleLeft;
        Theme.StyleLabel(_error, Theme.Red);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 52, ColumnCount = 3, Padding = new Padding(10, 8, 10, 8) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        bottom.Controls.Add(_error, 0, 0);
        var cancel = new Button { Text = "Cancel", Dock = DockStyle.Fill, Height = 30 };
        var ok = new Button { Text = "Save", Dock = DockStyle.Fill, Height = 30 };
        Theme.StyleButton(cancel);
        Theme.StyleButton(ok, accent: true);
        cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
        ok.Click += (s, e) => { if (SaveToBattle()) { DialogResult = DialogResult.OK; Close(); } };
        bottom.Controls.Add(cancel, 1, 0);
        bottom.Controls.Add(ok, 2, 0);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            BackColor = Theme.Bg0, Margin = new Padding(0), Padding = new Padding(0),
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 452));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.Controls.Add(tabs, 0, 0);
        content.Controls.Add(BuildPreviewPanel(), 1, 0);

        Controls.Add(content);
        Controls.Add(bottom);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    // ---------------------------------------------------------------- preview

    private Control BuildPreviewPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            BackColor = Theme.Bg1, Margin = new Padding(8, 0, 0, 0), Padding = new Padding(8, 0, 0, 0),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));

        var head = new Label
        {
            Text = "Battle preview (schematic)", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextDim, BackColor = Color.Transparent, Font = Theme.UI(9f, FontStyle.Bold),
            Margin = new Padding(0),
        };

        _preview.Dock = DockStyle.Fill;
        _preview.Margin = new Padding(0, 0, 0, 6);
        _preview.Game = _gd;

        _previewHint.Dock = DockStyle.Fill;
        _previewHint.ForeColor = Theme.TextDim;
        _previewHint.BackColor = Color.Transparent;
        _previewHint.Font = Theme.UI(8.25f);
        _previewHint.Text = "Live preview (schematic): enemy count/positions/HP, barrages and hint text of the selected turn, action buttons, party HP.\r\n" +
                           "Enemies prefer the EnemyDef.Sprite sprite; without a sprite the name + an HP block are drawn.\r\n" +
                           "Party HP: no party config yet, so the hero defaults to 100/100 (in game it reads global.hp).";
        _previewHint.Margin = new Padding(0);

        panel.Controls.Add(head, 0, 0);
        panel.Controls.Add(_preview, 0, 1);
        panel.Controls.Add(_previewHint, 0, 2);
        return panel;
    }

    /// <summary>Recursively subscribe to changes of all input controls and only set the dirty flag (a 200 ms Timer coalesces the refreshes).</summary>
    private void HookPreviewEvents(Control root)
    {
        foreach (Control c in root.Controls)
        {
            switch (c)
            {
                case TextBox tb:
                    tb.TextChanged += (s, e) => _previewDirty = true;
                    break;
                case CheckBox cb:
                    cb.CheckedChanged += (s, e) => _previewDirty = true;
                    break;
                case ComboBox cmb:
                    cmb.SelectedIndexChanged += (s, e) => _previewDirty = true;
                    cmb.TextChanged += (s, e) => _previewDirty = true;
                    break;
                case ListBox lb:
                    lb.SelectedIndexChanged += (s, e) => _previewDirty = true;
                    break;
                case DataGridView grid:
                    grid.CellValueChanged += (s, e) => _previewDirty = true;
                    grid.RowsAdded += (s, e) => _previewDirty = true;
                    grid.RowsRemoved += (s, e) => _previewDirty = true;
                    grid.CurrentCellDirtyStateChanged += (s, e) => _previewDirty = true;
                    break;
            }
            HookPreviewEvents(c);
        }
    }

    private void RefreshPreview()
    {
        if (_preview.IsDisposed) return;
        try
        {
            _preview.SetPreview(BuildPreviewData());
        }
        catch (Exception ex)
        {
            // The preview must never crash the edit window: on failure, draw an error note.
            _preview.SetPreview(new BattlePreviewData
            {
                Id = _id.Text.Trim(),
                Name = _name.Text.Trim(),
                Kind = CurrentKind(),
                ObjectName = _objectName,
                Problem = "Preview generation failed: " + ex.Message,
            });
        }
    }

    private string CurrentKind() =>
        _kind.Text.Trim().ToLowerInvariant() == "overworld" ? "overworld" : "encounter";

    /// <summary>Builds a read-only snapshot from the current control contents (no Flush, no writing to _b, cancelling leaves the original data untouched).</summary>
    private BattlePreviewData BuildPreviewData()
    {
        var data = new BattlePreviewData
        {
            Id = _id.Text.Trim(),
            Name = _name.Text.Trim(),
            Kind = CurrentKind(),
            TriggerMode = _triggerMode.SelectedIndex == 1 ? "interact" : "auto",
            Enabled = _enabled.Checked,
            StartMessage = _startMessage.Text,
            RoundLimit = ParseInt(_roundLimit, 0),
            LoopLastTurn = _loopLast.Checked,
            ObjectName = _objectName,
        };

        data.Enemies.AddRange(PreviewEnemiesFromGrid());

        foreach (var t in _turns)
        {
            var copy = new BattlePreviewTurn { Message = t.Message ?? "", Duration = Math.Max(1, t.Duration) };
            foreach (var b in t.Barrages) copy.Barrages.Add(ToPreviewBarrage(b));
            data.Turns.Add(copy);
        }

        // The turn being edited takes its live values from the controls (those values are not flushed to _turns yet).
        int sel = _turnList.SelectedIndex;
        if (sel >= 0 && sel < data.Turns.Count)
        {
            data.SelectedTurn = sel;
            var turn = data.Turns[sel];
            turn.Message = _turnMessage.Text;
            turn.Duration = Math.Max(1, ParseInt(_turnDuration, 240));
            turn.Barrages.Clear();
            turn.Barrages.AddRange(PreviewBarragesFromGrid());
        }
        else if (data.Turns.Count > 0)
        {
            data.SelectedTurn = 0;
        }

        data.Overworld = new BattlePreviewOverworld
        {
            Mode = _owMode.Text.Trim(),
            Duration = Math.Max(1, ParseInt(_owDuration, 300)),
            Damage = ParseInt(_owDamage, 4),
            Radius = Math.Max(1, ParseInt(_owRadius, 20)),
            Sprite = _owSprite.Text.Trim(),
        };
        data.Overworld.Patterns.AddRange(PreviewPatternsFromGrid());

        var warnings = new List<string>();
        if (CurrentKind() == "encounter")
        {
            if (data.Enemies.Count == 0) data.Problem = "No enemies yet: an encounter battle needs at least 1 enemy.";
            else if (data.Enemies.Count > 3) data.Problem = "Enemies: " + data.Enemies.Count + " - save will be rejected (at most 3).";
            else if (data.Turns.Count == 0) data.Problem = "No turns yet: an encounter battle needs at least 1 turn.";
        }
        else if (data.Overworld.Patterns.Count == 0)
        {
            warnings.Add("The overworld barrage battle has no barrage patterns configured yet.");
        }
        if (string.IsNullOrWhiteSpace(data.Id)) warnings.Add("Battle ID is empty; saving will fail.");
        data.Warning = string.Join("  ", warnings);
        return data;
    }

    private static string GridText(DataGridViewRow r, int col) =>
        (r.Cells[col].Value ?? "").ToString() ?? "";

    /// <summary>
    /// Read-only: builds a preview snapshot from the enemy grid. ReadEnemyGrid() cannot be used - it writes the parsed result back into the
    /// EnemyDef in row.Tag (i.e. the elements of _b.Enemies), so every preview refresh would quietly write the user's values into the data before "Cancel".
    /// </summary>
    private List<BattlePreviewEnemy> PreviewEnemiesFromGrid()
    {
        var list = new List<BattlePreviewEnemy>();
        foreach (DataGridViewRow r in _enemyGrid.Rows)
        {
            if (r.IsNewRow) continue;
            var tag = r.Tag as EnemyDef;
            var obj = GridText(r, 0);
            var name = GridText(r, 1);
            if (string.IsNullOrWhiteSpace(obj) && string.IsNullOrWhiteSpace(name)) continue;
            double hp = Math.Max(1, ParseDbl(GridText(r, 2), tag?.Hp ?? 60));
            double status = ParseDbl(GridText(r, 9), tag?.Status ?? 0);
            string actsText = GridText(r, 11);
            int actCount = string.IsNullOrWhiteSpace(actsText)
                ? tag?.Acts?.Count ?? 2
                : actsText.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Count(x => x.Length > 0);
            list.Add(new BattlePreviewEnemy
            {
                Object = obj,
                Name = string.IsNullOrWhiteSpace(name) ? (string.IsNullOrWhiteSpace(obj) ? "Enemy" : obj) : name,
                // Only reuse EnemyDef.Sprite when the object itself is unchanged: keeping the old sprite after switching objects would be very misleading.
                Sprite = tag != null && string.Equals(tag.Object, obj, StringComparison.OrdinalIgnoreCase)
                    ? (tag.Sprite ?? "") : "",
                Hp = Math.Max(0, (int)Math.Round(hp)),
                MaxHp = Math.Max(1, (int)Math.Round(hp)),
                At = (int)Math.Round(ParseDbl(GridText(r, 3), tag?.At ?? 0)),
                Df = (int)Math.Round(ParseDbl(GridText(r, 4), tag?.Df ?? 0)),
                Exp = (int)Math.Round(ParseDbl(GridText(r, 5), tag?.Exp ?? 0)),
                Gold = (int)Math.Round(ParseDbl(GridText(r, 6), tag?.Gold ?? 0)),
                X = tag?.X ?? -1,
                Y = tag?.Y ?? -1,
                Status = status == 0 ? "" : status.ToString("0.#"),
                Comment = GridText(r, 10),
                ActCount = actCount,
            });
        }
        return list;
    }

    /// <summary>Read-only: the current turn's barrage grid -> preview snapshot (does not write the BarrageDef in row.Tag).</summary>
    private List<BattlePreviewBarrage> PreviewBarragesFromGrid()
    {
        var list = new List<BattlePreviewBarrage>();
        foreach (DataGridViewRow r in _barrageGrid.Rows)
        {
            if (r.IsNewRow) continue;
            var tag = r.Tag as BarrageDef;
            list.Add(new BattlePreviewBarrage
            {
                Type = ParseInt(GridText(r, 0), tag?.Type ?? 0),
                Count = Math.Max(1, ParseInt(GridText(r, 1), tag?.Count ?? 1)),
                Ratio = ParseDbl(GridText(r, 2), tag?.Ratio ?? 1),
                Damage = ParseDbl(GridText(r, 3), tag?.Damage ?? 0),
                TimerMax = Math.Max(1, ParseInt(GridText(r, 4), tag?.TimerMax ?? 12)),
                Delay = ParseInt(GridText(r, 11), tag?.Delay ?? 0),
            });
        }
        return list;
    }

    /// <summary>Read-only: the map barrage grid -> preview snapshot (does not write the PatternDef in row.Tag).</summary>
    private List<BattlePreviewPattern> PreviewPatternsFromGrid()
    {
        var list = new List<BattlePreviewPattern>();
        foreach (DataGridViewRow r in _patternGrid.Rows)
        {
            if (r.IsNewRow) continue;
            var tag = r.Tag as PatternDef;
            var kind = GridText(r, 0).Trim();
            list.Add(new BattlePreviewPattern
            {
                Kind = string.IsNullOrWhiteSpace(kind)
                    ? (string.IsNullOrWhiteSpace(tag?.Kind) ? "rain" : tag!.Kind)
                    : kind,
                Interval = Math.Max(1, ParseInt(GridText(r, 1), tag?.Interval ?? 20)),
                Count = Math.Max(1, ParseInt(GridText(r, 2), tag?.Count ?? 3)),
                Speed = ParseDbl(GridText(r, 3), tag?.Speed ?? 3),
                Spread = ParseDbl(GridText(r, 4), tag?.Spread ?? 24),
                Damage = (int)Math.Round(ParseDbl(GridText(r, 5), tag?.Damage ?? 4)),
                Life = Math.Max(1, ParseInt(GridText(r, 6), tag?.Life ?? 180)),
            });
        }
        return list;
    }

    private static BattlePreviewBarrage ToPreviewBarrage(BarrageDef b) => new()
    {
        Type = b.Type,
        Count = Math.Max(1, b.Count),
        Damage = b.Damage,
        TimerMax = Math.Max(1, b.TimerMax),
        Ratio = b.Ratio,
        Delay = b.Delay,
    };

    private TabPage NewTab(string text)
    {
        var tab = new TabPage(text) { BackColor = Theme.Bg0, ForeColor = Theme.Text, Padding = new Padding(8) };
        return tab;
    }

    private Label Lbl(string text) => new()
    {
        Text = text, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.TextDim, BackColor = Color.Transparent, Font = Theme.UI(9f),
    };

    private TextBox Txt(TextBox t)
    {
        t.Dock = DockStyle.Fill;
        Theme.StyleTextBox(t);
        t.Margin = new Padding(0, 3, 8, 3);
        return t;
    }

    private ComboBox Cmb(ComboBox c)
    {
        c.Dock = DockStyle.Fill;
        c.DropDownStyle = ComboBoxStyle.DropDown;
        c.BackColor = Theme.Bg2;
        c.ForeColor = Theme.Text;
        c.FlatStyle = FlatStyle.Flat;
        c.Margin = new Padding(0, 3, 8, 3);
        return c;
    }

    private CheckBox Chk(CheckBox c, string text)
    {
        c.Text = text;
        c.ForeColor = Theme.Text;
        c.BackColor = Color.Transparent;
        c.FlatStyle = FlatStyle.Flat;
        c.Dock = DockStyle.Fill;
        return c;
    }

    private TableLayoutPanel Form2(int rows)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(4) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < rows; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        return t;
    }

    private void AddRow(TableLayoutPanel t, int row, string label, Control c)
    {
        t.Controls.Add(Lbl(label), 0, row);
        t.Controls.Add(c, 1, row);
    }

    private TabPage BuildBasicTab()
    {
        var tab = NewTab("Basic");
        var form = Form2(10);
        AddRow(form, 0, "Battle ID", Txt(_id));
        AddRow(form, 1, "Name", Txt(_name));
        _kind.Items.AddRange(new object[] { "encounter", "overworld" });
        AddRow(form, 2, "Type (encounter/overworld)", Cmb(_kind));
        _triggerMode.Items.AddRange(new object[] { "auto (start battle on room entry / inside the trigger radius)", "interact (player faces the entity and presses Z/Enter to start)" });
        _triggerMode.SelectedIndex = 0;
        Cmb(_triggerMode);
        _triggerMode.DropDownStyle = ComboBoxStyle.DropDownList;
        AddRow(form, 3, "Trigger mode (auto/interact)", _triggerMode);
        AddRow(form, 4, "Enabled", Chk(_enabled, "included in runtime triggers / console list"));
        AddRow(form, 5, "Start message", Txt(_startMessage));
        AddRow(form, 6, "Round limit (0 = unlimited)", Txt(_roundLimit));
        AddRow(form, 7, "Loop the last turn", Chk(_loopLast, "after the configured turns, repeat the last turn's barrages"));
        AddRow(form, 8, "Initial tension", Txt(_tension));
        AddRow(form, 9, "Pre-battle delay (frames)", Txt(_preDelay));
        tab.Controls.Add(form);
        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 84, ForeColor = Theme.TextDim, Font = Theme.UI(8.5f),
            Text = "Note: encounter = a turn-based battle in the battle screen (configure enemies and per-turn barrages); overworld = dodge barrages directly on the map.\r\n" +
                   "This battle is bound to the map entity you selected: entering that room (or walking into the trigger radius) triggers it as configured.\r\n" +
                   "Trigger mode: auto = the battle starts on room entry / inside the trigger radius; interact = the player must face the entity and press Z/Enter.",
        };
        tab.Controls.Add(hint);
        return tab;
    }

    private TabPage BuildEnemyTab()
    {
        var tab = NewTab("Enemies");
        ConfigureGrid(_enemyGrid);
        _enemyGrid.Columns.Add(ComboCol("Object", 170));
        _enemyGrid.Columns.Add(TextCol("Name", 110));
        _enemyGrid.Columns.Add(TextCol("HP", 60));
        _enemyGrid.Columns.Add(TextCol("AT", 55));
        _enemyGrid.Columns.Add(TextCol("DF", 55));
        _enemyGrid.Columns.Add(TextCol("EXP", 55));
        _enemyGrid.Columns.Add(TextCol("Gold", 55));
        _enemyGrid.Columns.Add(TextCol("Spare value", 65));
        _enemyGrid.Columns.Add(TextCol("Spare limit", 70));
        _enemyGrid.Columns.Add(TextCol("State", 65));
        _enemyGrid.Columns.Add(TextCol("Comment", 130));
        _enemyGrid.Columns.Add(TextCol("ACT (comma-separated)", 130));
        _enemyGrid.Dock = DockStyle.Fill;
        var host = new Panel { Dock = DockStyle.Fill };
        host.Controls.Add(_enemyGrid);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, FlowDirection = FlowDirection.LeftToRight };
        var add = MakeBtn("Add enemy");
        // Found in QA testing: a new battle already comes with 1 empty row, and clicking twice gives 3 identical default enemies (obj_bloxer_enemy / Enemy),
        // which looks like a bug. Changed to: duplicate objects automatically get a numbered name, and the encounter's limit of 3 is enforced.
        add.Click += (s, e) => AddEnemyRowClick();
        var del = MakeBtn("Delete selected");
        del.Click += (s, e) => { foreach (DataGridViewRow r in _enemyGrid.SelectedRows) _enemyGrid.Rows.Remove(r); };
        bar.Controls.Add(add);
        bar.Controls.Add(del);
        tab.Controls.Add(host);
        tab.Controls.Add(bar);
        var top = new Label
        {
            Dock = DockStyle.Top, Height = 30, ForeColor = Theme.TextDim, Font = Theme.UI(8.5f),
            Text = "An encounter battle allows at most 3 enemies; object names come from data.win (e.g. obj_bloxer_enemy).",
        };
        tab.Controls.Add(top);
        return tab;
    }

    private TabPage BuildTurnTab()
    {
        var tab = NewTab("Turns / barrages");
        _turnList.Dock = DockStyle.Fill;
        _turnList.BackColor = Theme.Bg1;
        _turnList.ForeColor = Theme.Text;
        _turnList.Font = Theme.UI(9f);
        _turnList.IntegralHeight = false;
        _turnList.SelectedIndexChanged += (s, e) => { FlushTurn(); SelectTurn(); };

        var left = new Panel { Dock = DockStyle.Left, Width = 190 };
        var leftBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34 };
        var addTurn = MakeBtn("Add");
        addTurn.Click += (s, e) => { FlushTurn(); var t = new TurnDef(); _turns.Add(t); RefreshTurnList(_turns.Count - 1); SelectTurn(); };
        var delTurn = MakeBtn("Delete");
        delTurn.Click += (s, e) => { if (_currentTurn == null) return; _turns.Remove(_currentTurn); RefreshTurnList(Math.Min(_turnList.Items.Count - 1, 0)); SelectTurn(); };
        var up = MakeBtn("Move up");
        up.Click += (s, e) => MoveTurn(-1);
        var down = MakeBtn("Move down");
        down.Click += (s, e) => MoveTurn(1);
        leftBar.Controls.Add(addTurn);
        leftBar.Controls.Add(delTurn);
        leftBar.Controls.Add(up);
        leftBar.Controls.Add(down);
        left.Controls.Add(_turnList);
        left.Controls.Add(leftBar);

        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) };
        var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 64, ColumnCount = 2 };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        head.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        head.Controls.Add(Lbl("Turn text"), 0, 0);
        head.Controls.Add(Txt(_turnMessage), 1, 0);
        head.Controls.Add(Lbl("Duration frames"), 0, 1);
        head.Controls.Add(Txt(_turnDuration), 1, 1);

        ConfigureGrid(_barrageGrid);
        _barrageGrid.Columns.Add(TextCol("type", 60));
        _barrageGrid.Columns.Add(TextCol("Count", 55));
        _barrageGrid.Columns.Add(TextCol("ratio", 60));
        _barrageGrid.Columns.Add(TextCol("Damage (0=AT*5)", 85));
        _barrageGrid.Columns.Add(TextCol("timermax", 70));
        _barrageGrid.Columns.Add(TextCol("joker", 55));
        _barrageGrid.Columns.Add(TextCol("side", 55));
        _barrageGrid.Columns.Add(TextCol("graze", 55));
        _barrageGrid.Columns.Add(TextCol("time", 55));
        _barrageGrid.Columns.Add(TextCol("Random types (comma-separated)", 130));
        _barrageGrid.Columns.Add(TextCol("ratio jitter", 70));
        _barrageGrid.Columns.Add(TextCol("Delay frames", 60));
        _barrageGrid.Dock = DockStyle.Fill;
        var gridBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34 };
        var addB = MakeBtn("Add barrage");
        addB.Click += (s, e) => AddBarrageRow(new BarrageDef());
        var delB = MakeBtn("Delete barrage");
        delB.Click += (s, e) => { foreach (DataGridViewRow r in _barrageGrid.SelectedRows) _barrageGrid.Rows.Remove(r); };
        gridBar.Controls.Add(addB);
        gridBar.Controls.Add(delB);
        // "Vanilla barrage info...": shows the obj_dbulletcontroller code and barrage assets that actually determine the meaning of type in this data.win
        // (read-only), so you do not have to guess type from memory.
        var vanillaB = MakeBtn("Vanilla barrage info…");
        vanillaB.Click += (s, e) =>
        {
            using var dlg = new VanillaBarrageDialog(_gd);
            dlg.ShowDialog(this);
        };
        gridBar.Controls.Add(vanillaB);
        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 64, ForeColor = Theme.TextDim, Font = Theme.UI(8.5f),
            Text = "type is the barrage template number of the vanilla obj_dbulletcontroller, taken from the target chapter (the generated mod's leaf); the same number has a different shape per chapter (e.g. 26/27 in chapter 2 are Rouxls-only attacks and crash in other chapters).\r\n" +
                   "The safest across chapters are 0 (ring around the soul) and 1 (top and bottom edges); when Random types is non-empty one is picked per turn, and ratio jitter adds randomness to the count.\r\n" +
                   "The preview on the right draws a schematic shape per type (ring / top-bottom edges / radial / side walls); click Vanilla barrage info… to see this data.win's controller code and barrage assets.",
        };

        right.Controls.Add(_barrageGrid);
        right.Controls.Add(gridBar);
        right.Controls.Add(head);
        right.Controls.Add(hint);
        tab.Controls.Add(right);
        tab.Controls.Add(left);
        return tab;
    }

    private TabPage BuildOverworldTab()
    {
        var tab = NewTab("Overworld barrages");
        var form = Form2(5);
        AddRow(form, 0, "Mode (danmaku/encounter)", Txt(_owMode));
        AddRow(form, 1, "Duration frames", Txt(_owDuration));
        AddRow(form, 2, "Contact damage", Txt(_owDamage));
        AddRow(form, 3, "Enemy radius", Txt(_owRadius));
        AddRow(form, 4, "Enemy sprite (optional)", Txt(_owSprite));
        ConfigureGrid(_patternGrid);
        // This drop-down previously had no Items (only declared columns), so DataGridView treated any value as invalid and opening
        // the Overworld barrage page popped "DataGridViewComboBoxCell value is not valid". Added the 4 modes the generator supports.
        _patternGrid.Columns.Add(ComboCol("kind", 110, "rain", "ring", "aim", "wall"));
        foreach (var (h, w) in new[] { ("interval", 70), ("count", 60), ("speed", 65), ("spread", 65), ("damage", 65), ("life", 60), ("angle", 60), ("Random angle", 70), ("Random count", 70), ("Random speed", 70) })
            _patternGrid.Columns.Add(TextCol(h, w));
        _patternGrid.Dock = DockStyle.Fill;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34 };
        var add = MakeBtn("Add pattern");
        add.Click += (s, e) => AddPatternRow(new PatternDef());
        var del = MakeBtn("Delete selected");
        del.Click += (s, e) => { foreach (DataGridViewRow r in _patternGrid.SelectedRows) _patternGrid.Rows.Remove(r); };
        bar.Controls.Add(add);
        bar.Controls.Add(del);
        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 44, ForeColor = Theme.TextDim, Font = Theme.UI(8.5f),
            Text = "kind: rain falls from above / ring bursts in a ring / aim aims at the player / wall is a horizontal wall.\nEach pattern spawns count bullets every interval frames.",
        };
        tab.Controls.Add(_patternGrid);
        tab.Controls.Add(bar);
        tab.Controls.Add(form);
        tab.Controls.Add(hint);
        return tab;
    }

    private TabPage BuildTriggerTab()
    {
        var tab = NewTab("Trigger / ending");
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var form = Form2(14);
        AddRow(form, 0, "Bound room", Lbl(_room));
        AddRow(form, 1, "Bound entity", Lbl(_objectName + "  #" + _instanceId));
        AddRow(form, 2, "Required flag (0 = none)", Txt(_trigFlag));
        AddRow(form, 3, "Trigger radius (0 = trigger on room entry)", Txt(_trigRadius));
        AddRow(form, 4, "Trigger once (this session)", Chk(_trigOnce, "after triggering it never repeats this run (once)"));
        AddRow(form, 5, "Trigger once across restarts", Chk(_persistOnce, "written to persistent data (mods-shared.json), so it never triggers again across restarts"));
        AddRow(form, 6, "Set flags on victory", Txt(_vicFlags));
        AddRow(form, 7, "Clear flags on victory", Txt(_vicClear));
        AddRow(form, 8, "Heal party percent on victory", Txt(_vicHeal));
        AddRow(form, 9, "Warp to room after victory", Txt(_vicRoom));
        AddRow(form, 10, "Start battle id after victory", Txt(_vicBattle));
        AddRow(form, 11, "Victory message text", Txt(_vicMsg));
        AddRow(form, 12, "Set flags on defeat", Txt(_defFlags));
        AddRow(form, 13, "Warp to room after defeat", Txt(_defRoom));
        scroll.Controls.Add(form);
        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 76, ForeColor = Theme.TextDim, Font = Theme.UI(8.5f),
            Text = "Flag lists are comma-separated (e.g. 777,778). Victory effects are applied after the battle controller is destroyed;\r\n" +
                   "defeat goes through the vanilla Game Over flow by default, and only flags/warps are applied here.\r\n" +
                   "Trigger once across restarts writes Neutraled's shared persistent data (mods-shared.json); checking only Trigger once resets on restart.",
        };
        tab.Controls.Add(scroll);
        tab.Controls.Add(hint);
        return tab;
    }

    // ---------------------------------------------------------------- load / save

    private void LoadBattle()
    {
        _id.Text = _b.Id;
        _name.Text = _b.Name;
        _kind.Text = _b.Kind;
        _triggerMode.SelectedIndex = _b.TriggerMode == "interact" ? 1 : 0;
        _enabled.Checked = _b.Enabled;
        _startMessage.Text = _b.StartMessage;
        _roundLimit.Text = _b.RoundLimit.ToString();
        _loopLast.Checked = _b.LoopLastTurn;
        _tension.Text = _b.StartingTension.ToString();
        _preDelay.Text = _b.PreTurnDelay.ToString();

        foreach (var e in _b.Enemies) AddEnemyRow(e);
        if (_b.Enemies.Count == 0) AddEnemyRow(new EnemyDef());

        _turns.Clear();
        foreach (var t in _b.Turns) _turns.Add(t);
        RefreshTurnList(0);
        SelectTurn();

        _owMode.Text = _b.Overworld.Mode;
        _owDuration.Text = _b.Overworld.Duration.ToString();
        _owDamage.Text = _b.Overworld.ContactDamage.ToString();
        _owRadius.Text = _b.Overworld.EnemyRadius.ToString();
        _owSprite.Text = _b.Overworld.Sprite;
        foreach (var p in _b.Overworld.Patterns) AddPatternRow(p);

        _trigFlag.Text = _b.Trigger.RequiredFlag.ToString();
        _trigRadius.Text = _b.Trigger.Radius.ToString();
        _trigOnce.Checked = _b.Trigger.Once;
        _persistOnce.Checked = _b.Trigger.PersistOnce;
        FillEffect(_vicFlags, _vicClear, _vicHeal, _vicRoom, _vicBattle, _vicMsg, _b.Victory);
        FillEffect(_defFlags, _defClear, _defHeal, _defRoom, _defBattle, _defMsg, _b.Defeat);
    }

    private static void FillEffect(TextBox flags, TextBox clear, TextBox heal, TextBox room, TextBox battle, TextBox msg, EffectDef e)
    {
        flags.Text = string.Join(",", e.SetFlags);
        clear.Text = string.Join(",", e.ClearFlags);
        heal.Text = e.HealPercent.ToString();
        room.Text = e.GotoRoom;
        battle.Text = e.StartBattle;
        msg.Text = e.Message;
    }

    private bool SaveToBattle()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(_id.Text)) errors.Add("Battle ID cannot be empty");
        var kind = _kind.Text.Trim().ToLowerInvariant();
        if (kind != "encounter" && kind != "overworld") errors.Add("Type must be encounter or overworld");
        FlushTurn();
        var enemies = ReadEnemyGrid();
        if (kind == "encounter" && enemies.Count == 0) errors.Add("An encounter battle needs at least one enemy");
        if (enemies.Count > 3) errors.Add("At most 3 enemies");
        if (kind == "encounter" && _turns.Count == 0) errors.Add("An encounter battle needs at least one turn (to fire barrages)");
        if (errors.Count > 0)
        {
            _error.Text = string.Join("  |  ", errors);
            return false;
        }
        _error.Text = "";

        _b.Id = _id.Text.Trim();
        _b.Name = _name.Text.Trim();
        _b.Kind = kind;
        _b.TriggerMode = _triggerMode.SelectedIndex == 1 ? "interact" : "auto";
        _b.Enabled = _enabled.Checked;
        _b.StartMessage = _startMessage.Text;
        _b.RoundLimit = ParseInt(_roundLimit, 0);
        _b.LoopLastTurn = _loopLast.Checked;
        _b.StartingTension = ParseInt(_tension, 0);
        _b.PreTurnDelay = Math.Max(1, ParseInt(_preDelay, 24));
        _b.Enemies = enemies;
        _b.Turns = _turns.ToList();
        _b.Overworld.Mode = _owMode.Text.Trim();
        _b.Overworld.Duration = Math.Max(1, ParseInt(_owDuration, 300));
        _b.Overworld.ContactDamage = ParseInt(_owDamage, 4);
        _b.Overworld.EnemyRadius = ParseInt(_owRadius, 20);
        _b.Overworld.Sprite = _owSprite.Text.Trim();
        _b.Overworld.Patterns = ReadPatterns();
        _b.Trigger.Room = _room;
        _b.Trigger.RequiredFlag = ParseInt(_trigFlag, 0);
        _b.Trigger.Radius = ParseInt(_trigRadius, 0);
        _b.Trigger.Once = _trigOnce.Checked;
        _b.Trigger.PersistOnce = _persistOnce.Checked;
        _b.Trigger.X = _b.InstanceX;
        _b.Trigger.Y = _b.InstanceY;
        _b.Victory = ReadEffect(_vicFlags, _vicClear, _vicHeal, _vicRoom, _vicBattle, _vicMsg);
        _b.Defeat = ReadEffect(_defFlags, _defClear, _defHeal, _defRoom, _defBattle, _defMsg);
        return true;
    }

    private static EffectDef ReadEffect(TextBox flags, TextBox clear, TextBox heal, TextBox room, TextBox battle, TextBox msg) => new()
    {
        SetFlags = ParseInts(flags.Text),
        ClearFlags = ParseInts(clear.Text),
        HealPercent = ParseInt(heal, 0),
        GotoRoom = room.Text.Trim(),
        StartBattle = battle.Text.Trim(),
        Message = msg.Text.Trim(),
    };

    private static int ParseInt(TextBox t, int def) => int.TryParse(t.Text.Trim(), out var v) ? v : def;

    /// <summary>Text version of a table cell (used by ReadBarrages/ReadPatterns when reading values from the DataGridView).</summary>
    private static int ParseInt(string s, int def) => int.TryParse(s.Trim(), out var v) ? v : def;

    private static double ParseDbl(string s, double def) =>
        double.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : def;

    private static List<int> ParseInts(string text) =>
        text.Split(new[] { ',', ' ', '，' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s.Trim(), out var v) ? v : int.MinValue)
            .Where(v => v != int.MinValue).ToList();

    // ---------------------------------------------------------------- enemy table

    private List<string> ObjectNames()
    {
        var list = _gd.GameObjects.Select(o => GameData.Name(o.Name)).Where(n => n.Length > 0).OrderBy(n => n).ToList();
        return list;
    }

    private void ConfigureGrid(DataGridView g)
    {
        g.BackgroundColor = Theme.Bg1;
        g.GridColor = Theme.Line;
        g.BorderStyle = BorderStyle.None;
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersDefaultCellStyle.BackColor = Theme.Bg2;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        g.ColumnHeadersDefaultCellStyle.Font = Theme.UI(8.5f, FontStyle.Bold);
        g.DefaultCellStyle.BackColor = Theme.Bg1;
        g.DefaultCellStyle.ForeColor = Theme.Text;
        g.DefaultCellStyle.SelectionBackColor = Theme.AccentDim;
        g.DefaultCellStyle.SelectionForeColor = Color.White;
        g.DefaultCellStyle.Font = Theme.UI(8.5f);
        g.RowHeadersVisible = false;
        g.AllowUserToAddRows = false;
        g.AllowUserToResizeRows = false;
        g.RowTemplate.Height = 24;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        g.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        // A legacy sidecar / cross-chapter object name may not be among the drop-down items; without a DataError handler the default error box pops up and interrupts editing.
        GridSafety.Attach(g);
    }

    private static DataGridViewTextBoxColumn TextCol(string header, int width) => new()
    {
        HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable,
    };

    private DataGridViewComboBoxColumn ComboCol(string header, int width)
    {
        var col = new DataGridViewComboBoxColumn
        {
            HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable,
            FlatStyle = FlatStyle.Flat,
        };
        foreach (var n in ObjectNames()) col.Items.Add(n);
        return col;
    }

    /// <summary>A drop-down column with fixed options (e.g. the kind of an Overworld barrage).</summary>
    private static DataGridViewComboBoxColumn ComboCol(string header, int width, params string[] items)
    {
        var col = new DataGridViewComboBoxColumn
        {
            HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable,
            FlatStyle = FlatStyle.Flat,
        };
        col.Items.AddRange(items);
        return col;
    }

    private void AddEnemyRowClick()
    {
        var rows = _enemyGrid.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).ToList();
        if (rows.Count >= 3)
        {
            MessageBox.Show(this, "An encounter battle allows at most 3 enemies. To use another object edit the first column; to tell multiple enemies of the same kind apart use the Name column.",
                "Add enemy", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var def = new EnemyDef();
        int dup = rows.Count(r => string.Equals((r.Cells[0].Value ?? "").ToString(), def.Object, StringComparison.OrdinalIgnoreCase));
        if (dup > 0) def.Name = def.Name + " " + (dup + 1).ToString();
        AddEnemyRow(def);
    }

    private void AddEnemyRow(EnemyDef e)
    {
        int i = _enemyGrid.Rows.Add();
        var r = _enemyGrid.Rows[i];
        r.Tag = e;
        GridSafety.SetComboValue(r, 0, e.Object);
        r.Cells[1].Value = e.Name;
        r.Cells[2].Value = e.Hp.ToString();
        r.Cells[3].Value = e.At.ToString();
        r.Cells[4].Value = e.Df.ToString();
        r.Cells[5].Value = e.Exp.ToString();
        r.Cells[6].Value = e.Gold.ToString();
        r.Cells[7].Value = e.SparePoint.ToString();
        r.Cells[8].Value = e.MercyMax.ToString();
        r.Cells[9].Value = e.Status.ToString();
        r.Cells[10].Value = e.Comment;
        r.Cells[11].Value = string.Join(",", e.Acts);
    }

    private List<EnemyDef> ReadEnemyGrid()
    {
        var list = new List<EnemyDef>();
        foreach (DataGridViewRow r in _enemyGrid.Rows)
        {
            if (r.IsNewRow) continue;
            var e = r.Tag as EnemyDef ?? new EnemyDef();
            var obj = (r.Cells[0].Value ?? "").ToString() ?? "";
            if (string.IsNullOrWhiteSpace(obj) && string.IsNullOrWhiteSpace((r.Cells[1].Value ?? "").ToString())) continue;
            e.Object = obj.Trim();
            e.Name = (r.Cells[1].Value ?? "").ToString() ?? "";
            e.Hp = Math.Max(1, ParseDbl((r.Cells[2].Value ?? "").ToString() ?? "", e.Hp));
            e.At = ParseDbl((r.Cells[3].Value ?? "").ToString() ?? "", e.At);
            e.Df = ParseDbl((r.Cells[4].Value ?? "").ToString() ?? "", e.Df);
            e.Exp = ParseDbl((r.Cells[5].Value ?? "").ToString() ?? "", e.Exp);
            e.Gold = ParseDbl((r.Cells[6].Value ?? "").ToString() ?? "", e.Gold);
            e.SparePoint = ParseDbl((r.Cells[7].Value ?? "").ToString() ?? "", e.SparePoint);
            e.MercyMax = ParseDbl((r.Cells[8].Value ?? "").ToString() ?? "", e.MercyMax);
            e.Status = ParseDbl((r.Cells[9].Value ?? "").ToString() ?? "", e.Status);
            e.Comment = (r.Cells[10].Value ?? "").ToString() ?? "";
            e.Acts = ((r.Cells[11].Value ?? "").ToString() ?? "").Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (e.Acts.Count == 0) e.Acts = new List<string> { "Check", "Talk" };
            list.Add(e);
        }
        return list;
    }

    private List<BarrageDef> ReadBarrages()
    {
        var list = new List<BarrageDef>();
        foreach (DataGridViewRow r in _barrageGrid.Rows)
        {
            if (r.IsNewRow) continue;
            var g = r.Tag as BarrageDef ?? new BarrageDef();
            g.Type = ParseInt((r.Cells[0].Value ?? "").ToString() ?? "", g.Type);
            g.Count = Math.Max(1, ParseInt((r.Cells[1].Value ?? "").ToString() ?? "", g.Count));
            g.Ratio = ParseDbl((r.Cells[2].Value ?? "").ToString() ?? "", g.Ratio);
            g.Damage = ParseDbl((r.Cells[3].Value ?? "").ToString() ?? "", g.Damage);
            g.TimerMax = Math.Max(1, ParseInt((r.Cells[4].Value ?? "").ToString() ?? "", g.TimerMax));
            g.Joker = ParseInt((r.Cells[5].Value ?? "").ToString() ?? "", g.Joker);
            g.Side = ParseInt((r.Cells[6].Value ?? "").ToString() ?? "", g.Side);
            g.GrazePoints = ParseDbl((r.Cells[7].Value ?? "").ToString() ?? "", g.GrazePoints);
            g.TimePoints = ParseDbl((r.Cells[8].Value ?? "").ToString() ?? "", g.TimePoints);
            g.RandomTypes = ParseInts((r.Cells[9].Value ?? "").ToString() ?? "");
            g.RandomRatio = ParseDbl((r.Cells[10].Value ?? "").ToString() ?? "", g.RandomRatio);
            g.Delay = ParseInt((r.Cells[11].Value ?? "").ToString() ?? "", g.Delay);
            list.Add(g);
        }
        return list;
    }

    private void AddBarrageRow(BarrageDef g)
    {
        int i = _barrageGrid.Rows.Add();
        var r = _barrageGrid.Rows[i];
        r.Tag = g;
        r.Cells[0].Value = g.Type.ToString();
        r.Cells[1].Value = g.Count.ToString();
        r.Cells[2].Value = g.Ratio.ToString("0.##");
        r.Cells[3].Value = g.Damage.ToString();
        r.Cells[4].Value = g.TimerMax.ToString();
        r.Cells[5].Value = g.Joker.ToString();
        r.Cells[6].Value = g.Side.ToString();
        r.Cells[7].Value = g.GrazePoints.ToString();
        r.Cells[8].Value = g.TimePoints.ToString();
        r.Cells[9].Value = string.Join(",", g.RandomTypes);
        r.Cells[10].Value = g.RandomRatio.ToString("0.##");
        r.Cells[11].Value = g.Delay.ToString();
    }

    private List<PatternDef> ReadPatterns()
    {
        var list = new List<PatternDef>();
        foreach (DataGridViewRow r in _patternGrid.Rows)
        {
            if (r.IsNewRow) continue;
            var p = r.Tag as PatternDef ?? new PatternDef();
            p.Kind = ((r.Cells[0].Value ?? "rain").ToString() ?? "rain").Trim();
            p.Interval = Math.Max(1, ParseInt((r.Cells[1].Value ?? "").ToString() ?? "", p.Interval));
            p.Count = Math.Max(1, ParseInt((r.Cells[2].Value ?? "").ToString() ?? "", p.Count));
            p.Speed = ParseDbl((r.Cells[3].Value ?? "").ToString() ?? "", p.Speed);
            p.Spread = ParseDbl((r.Cells[4].Value ?? "").ToString() ?? "", p.Spread);
            p.Damage = ParseDbl((r.Cells[5].Value ?? "").ToString() ?? "", p.Damage);
            p.Life = Math.Max(1, ParseInt((r.Cells[6].Value ?? "").ToString() ?? "", p.Life));
            p.Angle = ParseDbl((r.Cells[7].Value ?? "").ToString() ?? "", p.Angle);
            p.RandomAngle = ParseDbl((r.Cells[8].Value ?? "").ToString() ?? "", p.RandomAngle);
            p.RandomCount = ParseInt((r.Cells[9].Value ?? "").ToString() ?? "", p.RandomCount);
            p.RandomSpeed = ParseDbl((r.Cells[10].Value ?? "").ToString() ?? "", p.RandomSpeed);
            list.Add(p);
        }
        return list;
    }

    private void AddPatternRow(PatternDef p)
    {
        int i = _patternGrid.Rows.Add();
        var r = _patternGrid.Rows[i];
        r.Tag = p;
        GridSafety.SetComboValue(r, 0, p.Kind);
        r.Cells[1].Value = p.Interval.ToString();
        r.Cells[2].Value = p.Count.ToString();
        r.Cells[3].Value = p.Speed.ToString("0.##");
        r.Cells[4].Value = p.Spread.ToString("0.##");
        r.Cells[5].Value = p.Damage.ToString("0.##");
        r.Cells[6].Value = p.Life.ToString();
        r.Cells[7].Value = p.Angle.ToString("0.##");
        r.Cells[8].Value = p.RandomAngle.ToString("0.##");
        r.Cells[9].Value = p.RandomCount.ToString();
        r.Cells[10].Value = p.RandomSpeed.ToString("0.##");
    }

    // ---------------------------------------------------------------- turn list

    private void RefreshTurnList(int select)
    {
        _turnList.Items.Clear();
        for (int i = 0; i < _turns.Count; i++)
        {
            var t = _turns[i];
            _turnList.Items.Add("Turn " + (i + 1) + ": " + (t.Barrages.Count == 0 ? "no barrages" : t.Barrages.Count + " barrage sets"));
        }
        if (_turnList.Items.Count > 0)
        {
            _turnList.SelectedIndex = Math.Clamp(select, 0, _turnList.Items.Count - 1);
        }
    }

    private void MoveTurn(int delta)
    {
        if (_currentTurn == null) return;
        int i = _turns.IndexOf(_currentTurn);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _turns.Count) return;
        FlushTurn();
        (_turns[i], _turns[j]) = (_turns[j], _turns[i]);
        RefreshTurnList(j);
        SelectTurn();
    }

    private void FlushTurn()
    {
        if (_currentTurn == null) return;
        _currentTurn.Message = _turnMessage.Text;
        _currentTurn.Duration = Math.Max(1, ParseInt(_turnDuration, 240));
        _currentTurn.Barrages = ReadBarrages();
    }

    private void SelectTurn()
    {
        _barrageGrid.Rows.Clear();
        var turn = (_turnList.SelectedIndex >= 0 && _turnList.SelectedIndex < _turns.Count) ? _turns[_turnList.SelectedIndex] : null;
        _currentTurn = turn;
        if (turn == null)
        {
            _turnMessage.Text = "";
            _turnDuration.Text = "";
            return;
        }
        _turnMessage.Text = turn.Message;
        _turnDuration.Text = turn.Duration.ToString();
        foreach (var g in turn.Barrages) AddBarrageRow(g);
    }

    private Button MakeBtn(string text)
    {
        var b = new Button { Text = text, AutoSize = true, Height = 28, Margin = new Padding(0, 2, 6, 2) };
        Theme.StyleButton(b);
        return b;
    }
}
