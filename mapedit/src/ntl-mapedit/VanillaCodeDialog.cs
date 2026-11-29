using System.Text;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Vanilla event / code window: the left side lists events and parsed dialogue lines (conditions/three-state), the right side is **editable** decompiled code.
///
/// Where "editable" lands (the same three-step chain as other MER edits):
///   edit → recorded into the sidecar's codeOverrides → generates the mod's objects/code/&lt;entry&gt;.gml
///   → on `ntl-gui --deploy` the builder recompiles it into data.win with CodeImportGroup.
/// Clicking "Save code override" here **does not touch data.win**, it only records; the UI honestly marks "recorded, pending deploy".
/// The real compilation happens at deploy time; syntax errors show up in the deploy log (no fake validation here).
/// </summary>
public sealed class VanillaCodeDialog : Form
{
    private readonly VanillaCode _vc;
    private readonly UndertaleGameObject _obj;
    private readonly int _roomIndex;
    private readonly float _x;
    private readonly float _y;
    private readonly UndertaleCode? _instanceCode;
    private readonly UndertaleCode? _preCreateCode;
    private readonly BattleProject? _battles;
    private readonly string _roomName;

    private VanillaObjectInfo _info;
    private readonly ListBox _eventList = new();
    private readonly ListBox _lineList = new();
    private readonly CodeEditor _code = new();
    private readonly Label _summary = new();
    private readonly Label _eventHint = new();
    private readonly Label _codeLabel = new();
    private readonly Label _metaLabel = new();
    private readonly Button _saveBtn = new();
    private readonly Button _revertBtn = new();
    private readonly Button _zoomBtn = new();
    private SplitContainer _split = null!;
    private bool _busy;

    public VanillaCodeDialog(Form owner, VanillaCode vc, UndertaleGameObject obj, int roomIndex, float x, float y,
        VanillaObjectInfo info, UndertaleCode? instanceCode, UndertaleCode? preCreateCode,
        BattleProject? battles = null, string? roomName = null)
    {
        _vc = vc;
        _obj = obj;
        _roomIndex = roomIndex;
        _x = x;
        _y = y;
        _info = info;
        _instanceCode = instanceCode;
        _preCreateCode = preCreateCode;
        _battles = battles;
        _roomName = roomName ?? "";

        Text = "原版事件 / 代码 — " + GameData.Name(obj.Name);
        // Code is the main content of this window: give it plenty of space by default (nearly fills the usable area on a 1718×918 screen),
        // keep the left pane as a narrow strip for the event/dialogue list; F11 can collapse the left pane entirely.
        Size = new Size(1500, 872);
        MinimumSize = new Size(1080, 640);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        Theme.EnableDarkTitleBar(this);

        _summary.Dock = DockStyle.Top;
        _summary.Height = 62;
        _summary.Padding = new Padding(10, 6, 10, 4);
        _summary.ForeColor = Theme.Text;
        _summary.Text = Summarize();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6,
            BackColor = Theme.Bg0,
            // Order matters: WinForms' PanelNMinSize setter validates SplitterDistance immediately,
            // setting 300/420 on the default 150 width throws "SplitterDistance must be between Panel1MinSize and Width - Panel2MinSize".
            Size = new Size(1060, 540),
            SplitterDistance = 420,
            Panel1MinSize = 240,
            Panel2MinSize = 420,
        };
        _split = split;
        var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg0, Padding = new Padding(8, 0, 4, 0) };
        var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg0, Padding = new Padding(4, 0, 8, 0) };

        var evLabel = new Label { Text = "事件（点击查看反编译代码与对白行）", Dock = DockStyle.Top, Height = 22, ForeColor = Theme.TextDim };
        StyleList(_eventList);
        _eventList.Dock = DockStyle.Top;
        _eventList.Height = 190;
        _eventList.SelectedIndexChanged += (s, e) => ShowSelectedEvent();

        _eventHint.Dock = DockStyle.Top;
        _eventHint.Height = 60;
        _eventHint.Padding = new Padding(2, 4, 2, 2);
        _eventHint.ForeColor = Theme.TextDim;
        _eventHint.Text = "提示：默认只扫描可能藏对白的事件（创建/用户事件/闹钟/按键/碰撞/预创建）；\n点下方「扫描全部事件」可强制解析每帧/绘制事件（较慢）。";

        var scanAll = new Button { Text = "扫描全部事件（较慢）", Dock = DockStyle.Top, Height = 30 };
        Theme.StyleButton(scanAll);
        scanAll.Click += (s, e) => ScanAll();

        left.Controls.Add(_eventHint);
        left.Controls.Add(scanAll);
        left.Controls.Add(_eventList);
        left.Controls.Add(evLabel);

        var lineLabel = new Label { Text = "对白行（按当前房间/实例坐标做条件判定）", Dock = DockStyle.Top, Height = 22, ForeColor = Theme.TextDim };
        StyleList(_lineList);
        _lineList.Dock = DockStyle.Fill;
        _lineList.SelectedIndexChanged += (s, e) => ShowSelectedLineCode();
        left.Controls.Add(_lineList);

        // ---- right side: editable code ----
        bool canSave = _battles != null;
        _codeLabel.Dock = DockStyle.Top;
        _codeLabel.Height = 40;
        _codeLabel.ForeColor = Theme.TextDim;
        _codeLabel.Text = "反编译代码（可编辑）";

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 2),
            BackColor = Theme.Bg0,
        };
        var wrap = new CheckBox
        {
            Text = "自动换行",
            Checked = true,
            AutoSize = true,
            ForeColor = Theme.Text,
            BackColor = Theme.Bg0,
            Margin = new Padding(2, 5, 12, 0),
        };
        wrap.CheckedChanged += (s, e) => { _code.WordWrap = wrap.Checked; };
        _saveBtn.Text = "保存代码改写";
        _saveBtn.Width = 124;
        _saveBtn.Height = 27;
        Theme.StyleButton(_saveBtn, true);
        _saveBtn.Enabled = canSave;
        _saveBtn.Click += (s, e) => SaveCurrentCode();
        _revertBtn.Text = "还原此条目";
        _revertBtn.Width = 110;
        _revertBtn.Height = 27;
        Theme.StyleButton(_revertBtn);
        _revertBtn.Enabled = canSave;
        _revertBtn.Click += (s, e) => RevertCurrentCode();
        _zoomBtn.Text = "放大代码 (F11)";
        _zoomBtn.Width = 120;
        _zoomBtn.Height = 27;
        Theme.StyleButton(_zoomBtn);
        _zoomBtn.Click += (s, e) => ToggleZoom();

        var fontDown = new Button { Text = "A-", Width = 40, Height = 27 };
        Theme.StyleButton(fontDown);
        fontDown.Click += (s, e) => _code.StepFontSize(-1f);
        var fontUp = new Button { Text = "A+", Width = 40, Height = 27 };
        Theme.StyleButton(fontUp);
        fontUp.Click += (s, e) => _code.StepFontSize(1f);

        toolbar.Controls.Add(wrap);
        toolbar.Controls.Add(fontDown);
        toolbar.Controls.Add(fontUp);
        toolbar.Controls.Add(_zoomBtn);
        toolbar.Controls.Add(_saveBtn);
        toolbar.Controls.Add(_revertBtn);

        _code.ReadOnly2 = false;
        // word wrap by default: long statements (stringsetloc keys, long conditions) would otherwise only be readable by dragging horizontally,
        // looking like "one line crammed into a blob". Uncheck "Word wrap" to match UTMT's per-line view.
        _code.WordWrap = true;
        // Dock=Fill must be set explicitly: CodeEditor is a UserControl with a default size of 150×100,
        // without this line it becomes "a narrow vertical strip stuck in the top-left of the right pane" (bug reported by real use on 2026-11-19).
        _code.Dock = DockStyle.Fill;

        // metadata strip (matching UTMT's code properties: Name / Locals / Arguments / Offset).
        // Dock=Top lays out "last added goes topmost", so add it first and then _codeLabel to show it below the title row.
        _metaLabel.Dock = DockStyle.Top;
        _metaLabel.Height = 22;
        _metaLabel.Padding = new Padding(0, 2, 0, 0);
        _metaLabel.ForeColor = Theme.TextDim;
        _metaLabel.Font = Theme.Mono(8.5f);
        _metaLabel.Text = "";

        right.Controls.Add(_code);
        right.Controls.Add(toolbar);
        right.Controls.Add(_metaLabel);
        right.Controls.Add(_codeLabel);

        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(right);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 6, 8, 6),
            BackColor = Theme.Bg1,
        };
        var close = new Button { Text = "关闭 (Esc)", Width = 110, Height = 28 };
        Theme.StyleButton(close);
        close.Click += (s, e) => Close();
        var copyCode = new Button { Text = "复制代码", Width = 100, Height = 28 };
        Theme.StyleButton(copyCode);
        copyCode.Click += (s, e) => CopyText(_code.Text, "代码");
        var copyLines = new Button { Text = "复制对白摘要", Width = 120, Height = 28 };
        Theme.StyleButton(copyLines);
        copyLines.Click += (s, e) => CopyText(BuildLineDigest(), "对白摘要");
        var copySummary = new Button { Text = "复制事件摘要", Width = 120, Height = 28 };
        Theme.StyleButton(copySummary);
        copySummary.Click += (s, e) => CopyText(Summarize() + Environment.NewLine + Environment.NewLine + BuildLineDigest(), "事件摘要");
        buttons.Controls.Add(close);
        buttons.Controls.Add(copyCode);
        buttons.Controls.Add(copyLines);
        buttons.Controls.Add(copySummary);

        Controls.Add(split);
        Controls.Add(_summary);
        Controls.Add(buttons);
        KeyPreview = true;
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape) { Close(); return; }
            if (e.KeyCode == Keys.F11) { ToggleZoom(); e.SuppressKeyPress = true; return; }
            if (e.Control && e.KeyCode == Keys.Oemplus) { _code.StepFontSize(1f); e.SuppressKeyPress = true; }
            if (e.Control && e.KeyCode == Keys.OemMinus) { _code.StepFontSize(-1f); e.SuppressKeyPress = true; }
        };
        Shown += (s, e) =>
        {
            if (_eventList.Items.Count > 0) _eventList.SelectedIndex = 0;
        };
        RefreshEvents();
    }

    /// <summary>Collapses/expands the left pane (events + dialogue list) so the code area fills the whole window.</summary>
    private void ToggleZoom()
    {
        _split.Panel1Collapsed = !_split.Panel1Collapsed;
        _zoomBtn.Text = _split.Panel1Collapsed ? "显示左栏 (F11)" : "放大代码 (F11)";
    }

    private static void StyleList(ListBox lb)
    {
        lb.BackColor = Theme.Bg1;
        lb.ForeColor = Theme.Text;
        lb.BorderStyle = BorderStyle.FixedSingle;
        lb.Font = Theme.Mono(8.5f);
        lb.IntegralHeight = false;
        lb.HorizontalScrollbar = true;
    }

    private string Summarize()
    {
        var all = _info.Events.SelectMany(e => e.Lines).ToList();
        int reachable = all.Count(l => l.Truth != TriTruth.False);
        int mscTotal = all.Count(l => l.MscNo > 0);
        int argTotal = all.Count(l => l.RequiresArgs);
        int unknownTotal = all.Count(l => l.Truth == TriTruth.Unknown);
        bool truncated = _info.Events.Any(e => e.Truncated);
        string lang = _vc.LangStatus;
        string inter;
        if (_info.InteractionEvent == null) inter = "未发现 Other_10";
        else if (_info.InteractionEvent.Inherited) inter = "交互事件 " + _info.InteractionEvent.Name + "（继承自 " + _info.InteractionEvent.OwnerObject + "）";
        else inter = "交互事件 " + _info.InteractionEvent.Name;
        string inherited = _info.InheritedDialogueLineCount > 0 ? "；其中继承 " + _info.InheritedDialogueLineCount + " 条" : "";
        string parents = _info.ParentChain.Count > 0 ? "    父对象: " + string.Join(" → ", _info.ParentChain) : "";
        string trunc = truncated ? "  ⚠ 超过 " + VanillaCode.MaxLines + " 条已截断" : "";
        bool hasCoords = !float.IsNaN(_x) && !float.IsNaN(_y);
        string reachText = hasCoords
            ? $"当前房间与坐标下可达 {reachable} 条"
            : $"坐标未知：确定可达 {all.Count(l => l.Truth == TriTruth.True)} 条、待定 ? {unknownTotal} 条";
        string coordNote = hasCoords ? "" : "（该对象没有实例坐标；带 x/y 的条件显示为 ?）";
        return $"对象: {_info.ObjectName}    {inter}{parents}" + Environment.NewLine +
               $"对白事件 {_info.DialogueEventCount} 个 / 对白行 {_info.DialogueLineCount} 条（可阅读 {_info.DisplayableLineCount} 条；运行期文本/控制码 {_info.RuntimeTextLineCount} 条；{reachText}{inherited}）{trunc}" + coordNote + Environment.NewLine +
               $"msc 旧式文本 {mscTotal} 条 · 含参数替换 {argTotal} 条 · 未知条件 {unknownTotal} 条" + Environment.NewLine +
               lang;
    }

    private void RefreshEvents()
    {
        _eventList.BeginUpdate();
        _eventList.Items.Clear();
        foreach (var ev in _info.Events)
        {
            int reach = ev.Lines.Count(l => l.Truth != TriTruth.False);
            string inh = ev.Inherited ? "（继承自 " + ev.OwnerObject + "）" : "";
            bool over = _battles?.CodeOverrideFor(ev.CodeName) != null;
            string mark = over ? "  ✎已改写" : "";
            // plain language first, engine name after (so the original name is still recognizable when checking against UTMT)
            _eventList.Items.Add(new EventRow(ev, $"{HumanText.Event(ev.Name)}  ({ev.Name}){inh}  ·  {ev.Lines.Count} 行（可达 {reach}）{mark}"));
        }
        if (_instanceCode != null)
            _eventList.Items.Add(new EventRow(null, "实例创建代码" + (Overridden(_instanceCode) ? "  ✎已改写" : ""), false));
        if (_preCreateCode != null)
            _eventList.Items.Add(new EventRow(null, "实例预创建代码" + (Overridden(_preCreateCode) ? "  ✎已改写" : ""), true));
        _eventList.EndUpdate();
        _summary.Text = Summarize();
    }

    private bool Overridden(UndertaleCode? code)
    {
        var nm = code?.Name?.Content;
        return !string.IsNullOrEmpty(nm) && _battles?.CodeOverrideFor(nm) != null;
    }

    private sealed class EventRow
    {
        public readonly VanillaEventInfo? Ev;
        public readonly string Label;
        public readonly bool IsPreCreate;
        public EventRow(VanillaEventInfo? ev, string label, bool isPreCreate = false) { Ev = ev; Label = label; IsPreCreate = isPreCreate; }
        public override string ToString() => Label;
    }

    private VanillaEventInfo? SelectedEvent => (_eventList.SelectedItem as EventRow)?.Ev;

    /// <summary>The code entry the current code box corresponds to: name, event name, decompiled original text in data.win (= baseline when not overridden).</summary>
    private (string Name, string EventName, string? Original)? CurrentEntry()
    {
        if (_eventList.SelectedItem is not EventRow row) return null;
        if (row.Ev != null)
            return (row.Ev.CodeName, row.Ev.Name, _vc.Decompile(row.Ev.Code));
        var code = row.IsPreCreate ? _preCreateCode : _instanceCode;
        var nm = code?.Name?.Content;
        if (string.IsNullOrEmpty(nm)) return null;
        return (nm!, row.IsPreCreate ? "PreCreate" : "Create", _vc.Decompile(code));
    }

    private void ShowSelectedEvent()
    {
        var row = _eventList.SelectedItem as EventRow;
        _lineList.BeginUpdate();
        _lineList.Items.Clear();
        if (row == null) { _lineList.EndUpdate(); _code.Text = ""; UpdateCodeLabel(); return; }
        if (row.Ev == null)
        {
            var code = row.IsPreCreate ? _preCreateCode : _instanceCode;
            LoadCode(code);
            _lineList.Items.Add(new LineRow("（这是实例创建代码，不含对话解析；对话请选择对象事件）"));
            _lineList.EndUpdate();
            return;
        }
        foreach (var l in row.Ev.Lines)
        {
            _lineList.Items.Add(new LineRow(FormatLine(l), l));
        }
        if (row.Ev.Lines.Count == 0 && row.Ev.OtherKeys.Count > 0)
            foreach (var k in row.Ev.OtherKeys) _lineList.Items.Add(new LineRow("其它 key: " + k));
        _lineList.EndUpdate();
        LoadCode(row.Ev.Code);
        if (_lineList.Items.Count > 0) _lineList.SelectedIndex = 0;
    }

    /// <summary>Loads a code entry into the editor: shows the recorded override if any, otherwise the decompiled result from data.win.</summary>
    private void LoadCode(UndertaleCode? code)
    {
        var nm = code?.Name?.Content;
        var ov = string.IsNullOrEmpty(nm) ? null : _battles?.CodeOverrideFor(nm!);
        if (ov != null) _code.Text = ov.Text;
        else _code.Text = _vc.Decompile(code) ?? "（没有反编译结果）";
        _code.Dirty = false;
        UpdateCodeLabel();
        UpdateMeta(code);
    }

    /// <summary>
    /// Code metadata strip: entry name + instruction count/locals/arguments/byte size + "which object, which event (in plain language)".
    /// Corresponds to the Name / Locals count / Arguments count / Offset shown at the top right of UTMT's code view.
    /// </summary>
    private void UpdateMeta(UndertaleCode? code)
    {
        var ent = CurrentEntry();
        if (code == null || ent == null)
        {
            var nm = code?.Name?.Content;
            _metaLabel.Text = string.IsNullOrEmpty(nm) ? "" : nm;
            return;
        }
        var sb = new StringBuilder();
        sb.Append(ent.Value.Name);
        sb.Append("　·　指令 ").Append(code.Instructions?.Count ?? 0);
        sb.Append("　·　局部变量 ").Append(code.LocalsCount);
        sb.Append("　·　参数 ").Append(code.ArgumentsCount);
        sb.Append("　·　字节 ").Append(code.Length);
        sb.Append("　　｜　　属于 ").Append(_info.ObjectName);
        sb.Append(" · ").Append(HumanText.Event(ent.Value.EventName));
        _metaLabel.Text = sb.ToString();
    }

    private void UpdateCodeLabel()
    {
        var ent = CurrentEntry();
        if (ent == null) { _codeLabel.Text = "反编译代码（可编辑）"; return; }
        bool over = _code.Dirty ? true : _battles?.CodeOverrideFor(ent.Value.Name) != null;
        string state = over ? "✎ 已改写（未部署：游戏里仍是旧行为）" : "未改写（显示 data.win 当前内容）";
        _codeLabel.Text = "反编译代码（可编辑）  ·  " + ent.Value.Name + "  ·  " + state;
        _codeLabel.ForeColor = over ? Theme.Accent : Theme.TextDim;
    }

    private void SaveCurrentCode()
    {
        var ent = CurrentEntry();
        if (ent == null || _battles == null) return;
        var (name, evName, orig) = ent.Value;
        string text = _code.Text.Replace("\r\n", "\n");
        string baseline = (orig ?? "").Replace("\r\n", "\n");
        if (string.Equals(text.Trim(), baseline.Trim(), StringComparison.Ordinal))
        {
            bool removed = _battles.SetCodeOverride(name, null);
            _code.Dirty = false;
            MessageBox.Show(this, removed
                ? "当前内容与 data.win 里的代码一致，已删除该条目的改写记录。"
                : "没有改动，未写入。", "代码改写", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshEvents();
            UpdateCodeLabel();
            return;
        }
        bool changed = _battles.SetCodeOverride(name, text, _info.ObjectName, evName, _roomName);
        _code.Dirty = false;
        MessageBox.Show(this, changed
            ? "已记录代码改写：" + name + "\n\n" +
              "它现在记在 mod 的 codeOverrides 段里（objects/code/…）。\n" +
              "要让游戏里生效还需要：保存项目 → 生成 mod → ntl-gui --deploy 部署该章。\n" +
              "部署时才会真正编译 GML；语法错误会在部署日志里报出来，不会静默失败。"
            : "没有变化。", "代码改写", MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshEvents();
        UpdateCodeLabel();
    }

    private void RevertCurrentCode()
    {
        var ent = CurrentEntry();
        if (ent == null || _battles == null) return;
        bool removed = _battles.SetCodeOverride(ent.Value.Name, null);
        _code.Text = ent.Value.Original ?? "（没有反编译结果）";
        _code.Dirty = false;
        MessageBox.Show(this, removed ? "已删除该条目的改写，恢复 data.win 里的原版代码。" : "该条目本来就没有改写。",
            "还原", MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshEvents();
        UpdateCodeLabel();
    }

    private static string TruthMark(TriTruth t) => t switch
    {
        TriTruth.True => "✓ 会显示",
        TriTruth.False => "✗ 不显示",
        _ => "? 条件未知",
    };

    private static string FormatLine(VanillaDialogueLine l)
    {
        var sb = new StringBuilder();
        sb.Append(TruthMark(l.Truth)).Append("  ");
        if (l.MscNo > 0) sb.Append("[msc ").Append(l.MscNo).Append("]  ");
        else if (l.MsgIndex >= 0) sb.Append("msg[").Append(l.MsgIndex).Append("]  ");
        if (l.RequiresArgs) sb.Append("[参数]  ");
        if (l.RuntimeText) sb.Append("[运行期文本/控制码]  ");
        sb.Append(l.RuntimeText ? l.DisplayText : l.PlayerText.Replace("\n", " ⏎ "));
        if (l.RequiresArgs) sb.Append("  （文本含参数替换，实际显示会带变量）");
        if (!string.IsNullOrEmpty(l.Condition)) sb.Append("   条件: ").Append(l.Condition);
        if (!string.IsNullOrEmpty(l.Key)) sb.Append("   key: ").Append(l.Key);
        return sb.ToString();
    }

    private sealed class LineRow
    {
        public readonly string Label;
        public readonly VanillaDialogueLine? Line;
        public LineRow(string label, VanillaDialogueLine? line = null) { Label = label; Line = line; }
        public override string ToString() => Label;
    }

    private void ShowSelectedLineCode()
    {
        if (_lineList.SelectedItem is LineRow { Line: not null } row)
        {
            string needle = row.Line!.Key;
            if (string.IsNullOrEmpty(needle)) return;
            if (_code.SelectFirst(needle)) ActiveControl = _lineList;
        }
    }

    private void ScanAll()
    {
        if (_busy) return;
        _busy = true;
        Cursor = Cursors.WaitCursor;
        try
        {
            _info = _vc.ScanObject(_obj, _roomIndex, _x, _y, quick: false);
            RefreshEvents();
            if (_eventList.Items.Count > 0) _eventList.SelectedIndex = 0;
        }
        finally
        {
            Cursor = Cursors.Default;
            _busy = false;
        }
    }

    private string BuildLineDigest()
    {
        var sb = new StringBuilder();
        foreach (var ev in _info.Events)
        {
            sb.AppendLine("== " + ev.Name + "（" + ev.Friendly + "）==");
            foreach (var l in ev.Lines) sb.AppendLine("  " + FormatLine(l));
        }
        if (sb.Length == 0) sb.AppendLine("（没有解析到对白行）");
        return sb.ToString();
    }

    private void CopyText(string text, string what)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); } catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_code.Dirty)
        {
            var r = MessageBox.Show(this, "代码框里有未保存的修改，关闭会丢弃。要继续吗？", "未保存的代码改写",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
        }
        base.OnFormClosing(e);
    }

    /// <summary>
    /// Code viewer (instance creation code / pre-create code / room creation code).
    /// When <paramref name="battles"/> and <paramref name="codeName"/> are passed, the code can likewise be overridden and saved into the mod.
    /// </summary>
    public static void ShowCode(Form owner, string title, string? code, BattleProject? battles = null,
        string? codeName = null, string? objectName = null, string? eventName = null, string? roomName = null)
    {
        bool canSave = battles != null && !string.IsNullOrEmpty(codeName);
        using var dlg = new Form
        {
            Text = canSave ? title.Replace("（只读）", "") : title,
            Size = new Size(1360, 880),
            MinimumSize = new Size(820, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        Theme.EnableDarkTitleBar(dlg);
        var editor = new CodeEditor { Dock = DockStyle.Fill, WordWrap = true };
        var existing = canSave ? battles!.CodeOverrideFor(codeName!) : null;
        editor.Text = existing != null ? existing.Text : (string.IsNullOrEmpty(code) ? "（这段代码是空的）" : code!);
        string baseline = code ?? "";

        var hint = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = Theme.TextDim, Padding = new Padding(4, 4, 4, 0) };
        hint.Text = canSave
            ? (existing != null ? "✎ 当前显示的是你已记录的改写（部署后生效）" : "可编辑；点「保存代码改写」记录进 mod，部署后生效。")
            : "（这个条目没有可写载体，只能查看）";

        var wrap = new CheckBox { Text = "自动换行", Checked = true, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg0, Margin = new Padding(2, 6, 12, 0) };
        wrap.CheckedChanged += (s, e) => editor.WordWrap = wrap.Checked;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 6, 8, 6),
            BackColor = Theme.Bg1,
        };
        var close = new Button { Text = "关闭 (Esc)", Width = 110, Height = 28 };
        Theme.StyleButton(close);
        close.Click += (s, e) => dlg.Close();
        var copy = new Button { Text = "复制代码", Width = 100, Height = 28 };
        Theme.StyleButton(copy);
        copy.Click += (s, e) => { try { Clipboard.SetText(editor.Text); } catch { } };
        var fUp = new Button { Text = "A+", Width = 40, Height = 28 };
        Theme.StyleButton(fUp);
        fUp.Click += (s, e) => editor.StepFontSize(1f);
        var fDown = new Button { Text = "A-", Width = 40, Height = 28 };
        Theme.StyleButton(fDown);
        fDown.Click += (s, e) => editor.StepFontSize(-1f);
        buttons.Controls.Add(close);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(fUp);
        buttons.Controls.Add(fDown);

        if (canSave)
        {
            var save = new Button { Text = "保存代码改写", Width = 124, Height = 28 };
            Theme.StyleButton(save, true);
            save.Click += (s, e) =>
            {
                string text = editor.Text.Replace("\r\n", "\n");
                if (string.Equals(text.Trim(), baseline.Replace("\r\n", "\n").Trim(), StringComparison.Ordinal))
                {
                    bool rm = battles!.SetCodeOverride(codeName!, null);
                    editor.Dirty = false;
                    MessageBox.Show(dlg, rm ? "已撤销该条目的改写。" : "没有改动。", "代码改写", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    battles!.SetCodeOverride(codeName!, text, objectName, eventName, roomName);
                    editor.Dirty = false;
                    MessageBox.Show(dlg, "已记录代码改写：" + codeName + "\n\n还需要生成 mod 并部署该章才会进游戏。", "代码改写",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                hint.Text = "✎ 已记录改写（部署后生效）";
            };
            var revert = new Button { Text = "还原此条目", Width = 110, Height = 28 };
            Theme.StyleButton(revert);
            revert.Click += (s, e) =>
            {
                battles!.SetCodeOverride(codeName!, null);
                editor.Text = baseline;
                editor.Dirty = false;
                hint.Text = "已还原为 data.win 里的原版代码。";
            };
            buttons.Controls.Add(save);
            buttons.Controls.Add(revert);
        }

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Bg0,
        };
        top.Controls.Add(wrap);

        dlg.Controls.Add(editor);
        dlg.Controls.Add(buttons);
        dlg.Controls.Add(hint);
        dlg.Controls.Add(top);
        dlg.KeyPreview = true;
        dlg.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) dlg.Close(); };
        dlg.FormClosing += (s, e) =>
        {
            if (!editor.Dirty) return;
            var r = MessageBox.Show(dlg, "代码框里有未保存的修改，关闭会丢弃。要继续吗？", "未保存的代码改写",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) e.Cancel = true;
        };
        dlg.ShowDialog(owner);
    }
}
