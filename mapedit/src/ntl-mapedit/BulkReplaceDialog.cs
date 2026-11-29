using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Preview result of the bulk replace dialog (computed by the caller and passed back).</summary>
public sealed class BulkReplacePreview
{
    public int RoomHits;
    public int AllHits;
    public int AllRooms;
}

/// <summary>
/// P2-7 "bulk replace tiles / instances" dialog. It only collects the request and shows the preview; actual execution is left to EditorForm
/// (current room = one undo entry; whole chapter = write a death backup first, replace room by room, not undoable).
/// </summary>
internal sealed class BulkReplaceDialog : Form
{
    private readonly ComboBox _type = new();
    private readonly ComboBox _scope = new();
    private readonly Panel _tilesPanel = new();
    private readonly Panel _instPanel = new();
    private readonly Label _tilesetLabel = new();
    private readonly NumericUpDown _sourceId = new();
    private readonly NumericUpDown _targetId = new();
    private readonly CheckBox _matchFlags = new();
    private readonly NumericUpDown _matchFlagsValue = new();
    private readonly CheckBox _clearFlags = new();
    private readonly ComboBox _sourceObj = new();
    private readonly ComboBox _targetObj = new();
    private readonly Label _preview = new();
    private readonly Button _ok = new();
    private readonly Button _cancel = new();
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 350 };
    private readonly Func<BulkReplaceRequest?, BulkReplacePreview>? _previewFn;
    private readonly ToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 300 };
    private bool _syncing;
    /// <summary>Whether a source tile source exists (selected cell / palette brush / typed id). When not, Start Replace is disabled with a reason.</summary>
    private bool _hasTileSource;

    /// <summary>Request after user confirmation; null when cancelled or not confirmed.</summary>
    public BulkReplaceRequest? Result { get; private set; }

    /// <summary>Whether the chosen scope is the whole chapter (needs a death backup first, replace room by room, not undoable).</summary>
    public bool AllRooms => _scope.SelectedIndex == 1;

    public BulkReplaceDialog(
        IReadOnlyList<UndertaleGameObject>? objects,
        BulkReplaceRequest? initial,
        Func<BulkReplaceRequest?, BulkReplacePreview>? previewFn)
    {
        _previewFn = previewFn;

        Text = "Bulk Replace";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(580, 436);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);

        var caption = new Label
        {
            Text = "Replace one kind of tile (by tile id) or one object with another.\r\n" +
                   "Current room: one undo step, Ctrl+Z reverts it. All chapters: writes a .bak backup first, replaces room by room, and cannot be undone.",
        };
        caption.SetBounds(16, 12, 548, 44);
        Theme.StyleLabel(caption, Theme.TextDim);

        var typeLabel = new Label { Text = "Replace:" };
        typeLabel.SetBounds(16, 68, 66, 22);
        Theme.StyleLabel(typeLabel);

        _type.SetBounds(84, 66, 150, 24);
        _type.DropDownStyle = ComboBoxStyle.DropDownList;
        _type.BackColor = Theme.Bg2;
        _type.ForeColor = Theme.Text;
        _type.FlatStyle = FlatStyle.Flat;
        _type.Items.AddRange(new object[] { "Tile (native tile id)", "Instance (object)" });
        _type.SelectedIndexChanged += (s, e) => { UpdatePanels(); SchedulePreview(); };

        var scopeLabel = new Label { Text = "Scope:" };
        scopeLabel.SetBounds(252, 68, 44, 22);
        Theme.StyleLabel(scopeLabel);

        _scope.SetBounds(300, 66, 264, 24);
        _scope.DropDownStyle = ComboBoxStyle.DropDownList;
        _scope.BackColor = Theme.Bg2;
        _scope.ForeColor = Theme.Text;
        _scope.FlatStyle = FlatStyle.Flat;
        _scope.Items.AddRange(new object[] { "Current room", "All chapters (writes a backup first, cannot be undone)" });
        _scope.SelectedIndexChanged += (s, e) => SchedulePreview();

        BuildTilesPanel();
        BuildInstancePanel();

        _preview.SetBounds(16, 306, 548, 44);
        Theme.StyleLabel(_preview, Theme.Text);

        var hint = new Label
        {
            Text = "Tiles only change id within the same tileset (a GMS2 tile cell holds only an id plus flip/rotate bits, so it has no way to switch tileset);" +
                   "By default each cell keeps its original flip/rotate bits; they are wiped only when the clear option is checked.\r\nInstances only swap the object reference, leaving position / scale / color / InstanceID untouched.",
        };
        hint.SetBounds(16, 350, 548, 36);
        Theme.StyleLabel(hint, Theme.TextDim);

        _ok.Text = "Start Replace";
        _ok.SetBounds(400, 392, 92, 30);
        Theme.StyleButton(_ok, true);
        _ok.Click += (s, e) => Confirm();

        _cancel.Text = "Cancel";
        _cancel.SetBounds(500, 392, 64, 30);
        Theme.StyleButton(_cancel);
        _cancel.DialogResult = DialogResult.Cancel;

        _debounce.Tick += (s, e) => { _debounce.Stop(); RefreshPreview(); };

        AcceptButton = _ok;
        CancelButton = _cancel;
        _ok.DialogResult = DialogResult.None;
        Controls.AddRange(new Control[]
        {
            caption, typeLabel, _type, scopeLabel, _scope, _tilesPanel, _instPanel, _preview, hint, _ok, _cancel,
        });

        FillObjects(objects);
        ApplyInitial(initial);
        _syncing = false;
        UpdatePanels();
    }

    private void BuildTilesPanel()
    {
        _tilesPanel.SetBounds(14, 100, 552, 196);
        _tilesPanel.BackColor = Theme.Bg1;

        _tilesetLabel.SetBounds(0, 2, 548, 22);
        Theme.StyleLabel(_tilesetLabel, Theme.TextDim);

        var sourceLabel = new Label { Text = "Source tile id:" };
        sourceLabel.SetBounds(0, 30, 90, 22);
        Theme.StyleLabel(sourceLabel);

        _sourceId.SetBounds(94, 28, 90, 24);
        _sourceId.Minimum = 1;
        _sourceId.Maximum = 0x0FFFFFFF;
        _sourceId.Value = 1;
        StyleNumber(_sourceId);
        _sourceId.ValueChanged += (s, e) =>
        {
            if (!_syncing) _hasTileSource = true;   // the user typed an id, so a source is specified
            SchedulePreview();
        };
        _tip.SetToolTip(_sourceId, "The tile id to replace (0 is empty and cannot be a source). The number matches the one shown in the tile palette.");
        _tip.SetToolTip(_targetId, "Which tile id to replace it with. Tiles only change id within the same tileset, so across tilesets run it twice.");
        _tip.SetToolTip(_matchFlags, "When checked, only cells whose flip/rotate bits also equal the value on the right are replaced; unchecked replaces every cell with that id.");
        _tip.SetToolTip(_clearFlags, "When checked, the target cell's flip/rotate bits are cleared; by default they are kept.");

        var targetLabel = new Label { Text = "Target tile id:" };
        targetLabel.SetBounds(204, 30, 90, 22);
        Theme.StyleLabel(targetLabel);

        _targetId.SetBounds(298, 28, 90, 24);
        _targetId.Minimum = 0;
        _targetId.Maximum = 0x0FFFFFFF;
        StyleNumber(_targetId);
        _targetId.ValueChanged += (s, e) => SchedulePreview();

        _matchFlags.Text = "Only replace cells whose flip/rotate bits also match (bits 0-7)";
        _matchFlags.SetBounds(0, 58, 320, 22);
        _matchFlags.ForeColor = Theme.Text;
        _matchFlags.CheckedChanged += (s, e) => { _matchFlagsValue.Enabled = _matchFlags.Checked; SchedulePreview(); };

        _matchFlagsValue.SetBounds(326, 58, 54, 24);
        _matchFlagsValue.Minimum = 0;
        _matchFlagsValue.Maximum = 7;
        StyleNumber(_matchFlagsValue);
        _matchFlagsValue.Enabled = false;
        _matchFlagsValue.ValueChanged += (s, e) => SchedulePreview();

        _clearFlags.Text = "Also clear the target's flip/rotate bits when replacing (kept by default)";
        _clearFlags.SetBounds(0, 88, 420, 22);
        _clearFlags.ForeColor = Theme.Text;

        var tileHint = new Label
        {
            Text = "Source / target ids follow the numbers shown in the palette (0 = empty and cannot be a source).\r\n" +
                   "The same id is a different tile in another tileset, so across tilesets replace in two passes.",
        };
        tileHint.SetBounds(0, 118, 548, 36);
        Theme.StyleLabel(tileHint, Theme.TextDim);

        _tilesPanel.Controls.AddRange(new Control[]
        {
            _tilesetLabel, sourceLabel, _sourceId, targetLabel, _targetId, _matchFlags, _matchFlagsValue, _clearFlags, tileHint,
        });
    }

    private void BuildInstancePanel()
    {
        _instPanel.SetBounds(14, 100, 552, 196);
        _instPanel.BackColor = Theme.Bg1;

        var sourceLabel = new Label { Text = "Source object:" };
        sourceLabel.SetBounds(0, 26, 90, 22);
        Theme.StyleLabel(sourceLabel);

        _sourceObj.SetBounds(94, 24, 450, 24);
        _sourceObj.DropDownStyle = ComboBoxStyle.DropDownList;
        _sourceObj.BackColor = Theme.Bg2;
        _sourceObj.ForeColor = Theme.Text;
        _sourceObj.FlatStyle = FlatStyle.Flat;
        _sourceObj.SelectedIndexChanged += (s, e) => SchedulePreview();

        var targetLabel = new Label { Text = "Target object:" };
        targetLabel.SetBounds(0, 60, 90, 22);
        Theme.StyleLabel(targetLabel);

        _targetObj.SetBounds(94, 58, 450, 24);
        _targetObj.DropDownStyle = ComboBoxStyle.DropDownList;
        _targetObj.BackColor = Theme.Bg2;
        _targetObj.ForeColor = Theme.Text;
        _targetObj.FlatStyle = FlatStyle.Flat;
        _targetObj.SelectedIndexChanged += (s, e) => SchedulePreview();

        var instHint = new Label
        {
            Text = "Only the ObjectDefinition is swapped: the instance's position, scale, rotation, color, InstanceID and creation code all stay.\r\n" +
                   "Afterwards the sprite and events follow the new object - with very different sizes an instance may look shifted, because the objects have different origins.",
        };
        instHint.SetBounds(0, 100, 548, 40);
        Theme.StyleLabel(instHint, Theme.TextDim);

        _instPanel.Controls.AddRange(new Control[] { sourceLabel, _sourceObj, targetLabel, _targetObj, instHint });
    }

    private static void StyleNumber(NumericUpDown n)
    {
        n.BackColor = Theme.Bg2;
        n.ForeColor = Theme.Text;
        n.BorderStyle = BorderStyle.FixedSingle;
    }

    private void FillObjects(IReadOnlyList<UndertaleGameObject>? objects)
    {
        var list = (objects ?? Array.Empty<UndertaleGameObject>())
            .Where(o => o != null)
            .OrderBy(o => GameData.Name(o.Name), StringComparer.OrdinalIgnoreCase)
            .ToList();
        _sourceObj.BeginUpdate();
        _targetObj.BeginUpdate();
        try
        {
            _sourceObj.Items.Clear();
            _targetObj.Items.Clear();
            foreach (var obj in list)
            {
                string name = GameData.Name(obj.Name);
                _sourceObj.Items.Add(new ObjectItem(name, obj));
                _targetObj.Items.Add(new ObjectItem(name, obj));
            }
        }
        finally
        {
            _sourceObj.EndUpdate();
            _targetObj.EndUpdate();
        }
        if (_sourceObj.Items.Count > 0) _sourceObj.SelectedIndex = 0;
        if (_targetObj.Items.Count > 1) _targetObj.SelectedIndex = 1;
    }

    private sealed class ObjectItem
    {
        public readonly string Name;
        public readonly UndertaleGameObject Obj;
        public ObjectItem(string name, UndertaleGameObject obj) { Name = name; Obj = obj; }
        public override string ToString() => Name;
    }

    private void ApplyInitial(BulkReplaceRequest? initial)
    {
        _syncing = true;
        if (initial == null)
        {
            _type.SelectedIndex = 0;
            _scope.SelectedIndex = 0;
            _targetId.Value = _sourceId.Value;
            _syncing = false;
            return;
        }
        _type.SelectedIndex = initial.Kind == BulkReplaceKind.Instances ? 1 : 0;
        _scope.SelectedIndex = 0;
        if (initial.Kind == BulkReplaceKind.Tiles)
        {
            _hasTileSource = initial.SourceTileId > 0;
            if (initial.SourceTileId > 0) _sourceId.Value = Math.Min(initial.SourceTileId, (int)_sourceId.Maximum);
            _targetId.Value = initial.TargetTileId > 0 ? Math.Min(initial.TargetTileId, (int)_targetId.Maximum) : _sourceId.Value;
            _matchFlags.Checked = initial.MatchSourceFlags;
            _matchFlagsValue.Value = Math.Clamp(initial.SourceTileFlags & 7, 0, 7);
            _clearFlags.Checked = initial.ClearTargetTileFlags;
            _matchFlagsValue.Enabled = _matchFlags.Checked;
            if (initial.SourceBackground != null)
                _tilesetLabel.Text = "tileset: " + GameData.Name(initial.SourceBackground.Name) + " (from the current selection/brush)";
        }
        else
        {
            SelectObject(_sourceObj, initial.SourceObject);
            SelectObject(_targetObj, initial.TargetObject);
        }
        _syncing = false;
    }

    private static void SelectObject(ComboBox combo, UndertaleGameObject? obj)
    {
        if (obj == null) return;
        for (int i = 0; i < combo.Items.Count; i++)
            if (combo.Items[i] is ObjectItem item && ReferenceEquals(item.Obj, obj)) { combo.SelectedIndex = i; return; }
    }

    private void UpdatePanels()
    {
        bool tiles = _type.SelectedIndex != 1;
        _tilesPanel.Visible = tiles;
        _instPanel.Visible = !tiles;
        if (_tilesetLabel.Text.Length == 0) _tilesetLabel.Text = "tileset: (match every native tile layer by source id)";
        RefreshPreview();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
        RefreshPreview();
    }

    private void SchedulePreview()
    {
        if (_syncing) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private BulkReplaceRequest? BuildRequest(out string problem)
    {
        problem = "";
        if (_type.SelectedIndex == 1)
        {
            var src = (_sourceObj.SelectedItem as ObjectItem)?.Obj;
            var dst = (_targetObj.SelectedItem as ObjectItem)?.Obj;
            if (src == null || dst == null) { problem = "Choose a source and a target object first."; return null; }
            if (ReferenceEquals(src, dst)) { problem = "The source and target object must be different."; return null; }
            var req = new BulkReplaceRequest { Kind = BulkReplaceKind.Instances, SourceObject = src, TargetObject = dst };
            if (!req.IsValid) { problem = "Invalid request: check the source/target object."; return null; }
            return req;
        }
        int srcId = (int)_sourceId.Value;
        int dstId = (int)_targetId.Value;
        if (srcId <= 0) { problem = "Source tile id must be greater than 0 (0 is empty)."; return null; }
        if (dstId <= 0) { problem = "Target tile id must be greater than 0."; return null; }
        if (srcId == dstId) { problem = "Source and target tile ids are the same, so replacing has no effect."; return null; }
        var tileReq = new BulkReplaceRequest
        {
            Kind = BulkReplaceKind.Tiles,
            SourceTileId = srcId,
            TargetTileId = dstId,
            MatchSourceFlags = _matchFlags.Checked,
            SourceTileFlags = (int)_matchFlagsValue.Value,
            ClearTargetTileFlags = _clearFlags.Checked,
        };
        if (!tileReq.IsValid) { problem = "Invalid request: check the tile ids."; return null; }
        return tileReq;
    }

    /// <summary>Single place controlling whether Start Replace is clickable: when not, the reason goes on the button tooltip (instead of a dialog after the user clicks).</summary>
    private void SetOkEnabled(bool enabled, string reason)
    {
        _ok.Enabled = enabled;
        _tip.SetToolTip(_ok, enabled ? "Run the replacement with the current settings." : reason);
    }

    private void RefreshPreview()
    {
        bool allRooms = _scope.SelectedIndex == 1;
        string scopeText = allRooms ? "All chapters" : "Current room";

        // Item C: with no source tile selected, Start Replace stays disabled and the preview area plus button tooltip explain how to get a source.
        if (_type.SelectedIndex != 1 && !_hasTileSource)
        {
            const string noSource =
                "No usable source tile: first click a native tile on the canvas with the tile tool (or pick a cell in the palette) to use as the source.\r\n" +
                "If you know the id already, you can also type it into Source tile id above.";
            _preview.Text = noSource;
            SetOkEnabled(false, noSource);
            return;
        }

        var req = BuildRequest(out string problem);
        if (req == null)
        {
            _preview.Text = problem + "\r\nScope: " + scopeText;
            SetOkEnabled(false, problem);
            return;
        }
        SetOkEnabled(true, "");
        if (_previewFn == null)
        {
            _preview.Text = "Scope: " + scopeText + " · " + req.Describe();
            SetOkEnabled(true, "");
            return;
        }
        try
        {
            var p = _previewFn(req);
            string roomPart = "Current room hits: " + p.RoomHits + "";
            string allPart = "All chapters hits: " + p.AllHits + " / " + p.AllRooms + " rooms";
            _preview.Text = (allRooms ? allPart : roomPart) + "\r\n" + req.Describe() +
                            (!allRooms ? " · " + allPart : " · (the all-chapters scope writes a data.win.bak backup first)");
        }
        catch (Exception ex)
        {
            _preview.Text = "Preview failed: " + ex.Message;
            SetOkEnabled(false, "Preview failed; fix the problems above before replacing.");
        }
    }

    private void Confirm()
    {
        var req = BuildRequest(out string problem);
        if (req == null)
        {
            MessageBox.Show(this, problem, "Bulk Replace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
            return;
        }
        Result = req;
        DialogResult = DialogResult.OK;
    }
}
