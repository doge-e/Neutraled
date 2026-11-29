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

        Text = "批量替换";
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
            Text = "把同一种图块（按 tile id）或同一个对象换成另一个。\r\n" +
                   "当前房间：一条撤销，可以 Ctrl+Z 回退。全章节：先写一份 .bak 死亡备份，逐房间替换，不能撤销。",
        };
        caption.SetBounds(16, 12, 548, 44);
        Theme.StyleLabel(caption, Theme.TextDim);

        var typeLabel = new Label { Text = "替换对象：" };
        typeLabel.SetBounds(16, 68, 66, 22);
        Theme.StyleLabel(typeLabel);

        _type.SetBounds(84, 66, 150, 24);
        _type.DropDownStyle = ComboBoxStyle.DropDownList;
        _type.BackColor = Theme.Bg2;
        _type.ForeColor = Theme.Text;
        _type.FlatStyle = FlatStyle.Flat;
        _type.Items.AddRange(new object[] { "图块（原生 tile id）", "实例（对象）" });
        _type.SelectedIndexChanged += (s, e) => { UpdatePanels(); SchedulePreview(); };

        var scopeLabel = new Label { Text = "范围：" };
        scopeLabel.SetBounds(252, 68, 44, 22);
        Theme.StyleLabel(scopeLabel);

        _scope.SetBounds(300, 66, 264, 24);
        _scope.DropDownStyle = ComboBoxStyle.DropDownList;
        _scope.BackColor = Theme.Bg2;
        _scope.ForeColor = Theme.Text;
        _scope.FlatStyle = FlatStyle.Flat;
        _scope.Items.AddRange(new object[] { "当前房间", "全章节（先写备份，不可撤销）" });
        _scope.SelectedIndexChanged += (s, e) => SchedulePreview();

        BuildTilesPanel();
        BuildInstancePanel();

        _preview.SetBounds(16, 306, 548, 44);
        Theme.StyleLabel(_preview, Theme.Text);

        var hint = new Label
        {
            Text = "图块只在同一个 tileset 内换 id（GMS2 的 tile 格子只有 id + 翻转/旋转位，没有说话权换 tileset）；" +
                   "默认保留每格原来的翻转/旋转，勾选「同时清除」才会抹掉。\r\n实例只改对象引用，坐标 / 缩放 / 颜色 / InstanceID 都不动。",
        };
        hint.SetBounds(16, 350, 548, 36);
        Theme.StyleLabel(hint, Theme.TextDim);

        _ok.Text = "开始替换";
        _ok.SetBounds(400, 392, 92, 30);
        Theme.StyleButton(_ok, true);
        _ok.Click += (s, e) => Confirm();

        _cancel.Text = "取消";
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

        var sourceLabel = new Label { Text = "源 tile id：" };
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
        _tip.SetToolTip(_sourceId, "要替换掉的 tile id（0 是空格，不能当源）。数字与瓦片调色板里显示的一致。");
        _tip.SetToolTip(_targetId, "替换成哪个 tile id。只在同一个 tileset 内换 id，跨 tileset 请分两次。");
        _tip.SetToolTip(_matchFlags, "勾选后只替换翻转/旋转位也等于右侧位值的格子；不勾就替换该 id 的所有格子。");
        _tip.SetToolTip(_clearFlags, "勾选后目标格子的翻转/旋转位清零；默认保留原来的翻转/旋转。");

        var targetLabel = new Label { Text = "目标 tile id：" };
        targetLabel.SetBounds(204, 30, 90, 22);
        Theme.StyleLabel(targetLabel);

        _targetId.SetBounds(298, 28, 90, 24);
        _targetId.Minimum = 0;
        _targetId.Maximum = 0x0FFFFFFF;
        StyleNumber(_targetId);
        _targetId.ValueChanged += (s, e) => SchedulePreview();

        _matchFlags.Text = "只替换翻转/旋转位也相同的格子（位值 0–7）";
        _matchFlags.SetBounds(0, 58, 320, 22);
        _matchFlags.ForeColor = Theme.Text;
        _matchFlags.CheckedChanged += (s, e) => { _matchFlagsValue.Enabled = _matchFlags.Checked; SchedulePreview(); };

        _matchFlagsValue.SetBounds(326, 58, 54, 24);
        _matchFlagsValue.Minimum = 0;
        _matchFlagsValue.Maximum = 7;
        StyleNumber(_matchFlagsValue);
        _matchFlagsValue.Enabled = false;
        _matchFlagsValue.ValueChanged += (s, e) => SchedulePreview();

        _clearFlags.Text = "替换时同时清除目标的翻转/旋转位（默认保留）";
        _clearFlags.SetBounds(0, 88, 420, 22);
        _clearFlags.ForeColor = Theme.Text;

        var tileHint = new Label
        {
            Text = "源 id / 目标 id 以调色板里显示的数字为准（0 = 空格，不能当源）。\r\n" +
                   "同一个 id 在不同 tileset 里是不同图：跨 tileset 请分两次替换。",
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

        var sourceLabel = new Label { Text = "源对象：" };
        sourceLabel.SetBounds(0, 26, 90, 22);
        Theme.StyleLabel(sourceLabel);

        _sourceObj.SetBounds(94, 24, 450, 24);
        _sourceObj.DropDownStyle = ComboBoxStyle.DropDownList;
        _sourceObj.BackColor = Theme.Bg2;
        _sourceObj.ForeColor = Theme.Text;
        _sourceObj.FlatStyle = FlatStyle.Flat;
        _sourceObj.SelectedIndexChanged += (s, e) => SchedulePreview();

        var targetLabel = new Label { Text = "目标对象：" };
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
            Text = "只换 ObjectDefinition：实例的坐标、缩放、旋转、颜色、InstanceID、创建代码都保留。\r\n" +
                   "换完之后图形/事件行为按新对象走 —— 尺寸差别大时实例可能看起来移位，那是对象自身 origin 不同。",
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
                _tilesetLabel.Text = "tileset：" + GameData.Name(initial.SourceBackground.Name) + "（来自当前选择/笔刷）";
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
        if (_tilesetLabel.Text.Length == 0) _tilesetLabel.Text = "tileset：（按源 id 匹配所有原生图块层）";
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
            if (src == null || dst == null) { problem = "先选源对象和目标对象。"; return null; }
            if (ReferenceEquals(src, dst)) { problem = "源对象和目标对象不能是同一个。"; return null; }
            var req = new BulkReplaceRequest { Kind = BulkReplaceKind.Instances, SourceObject = src, TargetObject = dst };
            if (!req.IsValid) { problem = "请求无效：请检查源/目标对象。"; return null; }
            return req;
        }
        int srcId = (int)_sourceId.Value;
        int dstId = (int)_targetId.Value;
        if (srcId <= 0) { problem = "源 tile id 必须大于 0（0 是空格）。"; return null; }
        if (dstId <= 0) { problem = "目标 tile id 必须大于 0。"; return null; }
        if (srcId == dstId) { problem = "源 tile id 和目标 tile id 相同，替换没有意义。"; return null; }
        var tileReq = new BulkReplaceRequest
        {
            Kind = BulkReplaceKind.Tiles,
            SourceTileId = srcId,
            TargetTileId = dstId,
            MatchSourceFlags = _matchFlags.Checked,
            SourceTileFlags = (int)_matchFlagsValue.Value,
            ClearTargetTileFlags = _clearFlags.Checked,
        };
        if (!tileReq.IsValid) { problem = "请求无效：请检查 tile id。"; return null; }
        return tileReq;
    }

    /// <summary>Single place controlling whether Start Replace is clickable: when not, the reason goes on the button tooltip (instead of a dialog after the user clicks).</summary>
    private void SetOkEnabled(bool enabled, string reason)
    {
        _ok.Enabled = enabled;
        _tip.SetToolTip(_ok, enabled ? "按当前设置执行替换。" : reason);
    }

    private void RefreshPreview()
    {
        bool allRooms = _scope.SelectedIndex == 1;
        string scopeText = allRooms ? "全章节" : "当前房间";

        // Item C: with no source tile selected, Start Replace stays disabled and the preview area plus button tooltip explain how to get a source.
        if (_type.SelectedIndex != 1 && !_hasTileSource)
        {
            const string noSource =
                "没有可用的源图块：先在画布上用瓦片工具点一格原生图块（或在调色板里选一个格子）作为源。\r\n" +
                "已经知道 id 的话，也可以直接在上面填「源 tile id」。";
            _preview.Text = noSource;
            SetOkEnabled(false, noSource);
            return;
        }

        var req = BuildRequest(out string problem);
        if (req == null)
        {
            _preview.Text = problem + "\r\n范围：" + scopeText;
            SetOkEnabled(false, problem);
            return;
        }
        SetOkEnabled(true, "");
        if (_previewFn == null)
        {
            _preview.Text = "范围：" + scopeText + "　·　" + req.Describe();
            SetOkEnabled(true, "");
            return;
        }
        try
        {
            var p = _previewFn(req);
            string roomPart = "当前房间命中 " + p.RoomHits + " 处";
            string allPart = "全章节命中 " + p.AllHits + " 处 / " + p.AllRooms + " 个房间";
            _preview.Text = (allRooms ? allPart : roomPart) + "\r\n" + req.Describe() +
                            (!allRooms ? "　·　" + allPart : "　·　（全章节会先写 data.win.bak 死亡备份）");
        }
        catch (Exception ex)
        {
            _preview.Text = "预览失败：" + ex.Message;
            SetOkEnabled(false, "预览失败，先把上面的问题修好再替换。");
        }
    }

    private void Confirm()
    {
        var req = BuildRequest(out string problem);
        if (req == null)
        {
            MessageBox.Show(this, problem, "批量替换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
            return;
        }
        Result = req;
        DialogResult = DialogResult.OK;
    }
}
