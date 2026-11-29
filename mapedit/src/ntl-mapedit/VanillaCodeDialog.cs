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

        Text = "Vanilla events / code — " + GameData.Name(obj.Name);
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

        var evLabel = new Label { Text = "Events (click to view decompiled code and dialogue lines)", Dock = DockStyle.Top, Height = 22, ForeColor = Theme.TextDim };
        StyleList(_eventList);
        _eventList.Dock = DockStyle.Top;
        _eventList.Height = 190;
        _eventList.SelectedIndexChanged += (s, e) => ShowSelectedEvent();

        _eventHint.Dock = DockStyle.Top;
        _eventHint.Height = 60;
        _eventHint.Padding = new Padding(2, 4, 2, 2);
        _eventHint.ForeColor = Theme.TextDim;
        _eventHint.Text = "Hint: by default only events that may hold dialogue are scanned (create / user event / alarm / key press / collision / pre-create);\nclick Scan all events below to force-parse step/draw events as well (slower).";

        var scanAll = new Button { Text = "Scan all events (slower)", Dock = DockStyle.Top, Height = 30 };
        Theme.StyleButton(scanAll);
        scanAll.Click += (s, e) => ScanAll();

        left.Controls.Add(_eventHint);
        left.Controls.Add(scanAll);
        left.Controls.Add(_eventList);
        left.Controls.Add(evLabel);

        var lineLabel = new Label { Text = "Dialogue lines (conditions evaluated against the current room / instance coordinates)", Dock = DockStyle.Top, Height = 22, ForeColor = Theme.TextDim };
        StyleList(_lineList);
        _lineList.Dock = DockStyle.Fill;
        _lineList.SelectedIndexChanged += (s, e) => ShowSelectedLineCode();
        left.Controls.Add(_lineList);

        // ---- right side: editable code ----
        bool canSave = _battles != null;
        _codeLabel.Dock = DockStyle.Top;
        _codeLabel.Height = 40;
        _codeLabel.ForeColor = Theme.TextDim;
        _codeLabel.Text = "Decompiled code (editable)";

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
            Text = "Word wrap",
            Checked = true,
            AutoSize = true,
            ForeColor = Theme.Text,
            BackColor = Theme.Bg0,
            Margin = new Padding(2, 5, 12, 0),
        };
        wrap.CheckedChanged += (s, e) => { _code.WordWrap = wrap.Checked; };
        _saveBtn.Text = "Save code override";
        _saveBtn.Width = 124;
        _saveBtn.Height = 27;
        Theme.StyleButton(_saveBtn, true);
        _saveBtn.Enabled = canSave;
        _saveBtn.Click += (s, e) => SaveCurrentCode();
        _revertBtn.Text = "Revert this entry";
        _revertBtn.Width = 110;
        _revertBtn.Height = 27;
        Theme.StyleButton(_revertBtn);
        _revertBtn.Enabled = canSave;
        _revertBtn.Click += (s, e) => RevertCurrentCode();
        _zoomBtn.Text = "Enlarge code (F11)";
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
        var close = new Button { Text = "Close (Esc)", Width = 110, Height = 28 };
        Theme.StyleButton(close);
        close.Click += (s, e) => Close();
        var copyCode = new Button { Text = "Copy code", Width = 100, Height = 28 };
        Theme.StyleButton(copyCode);
        copyCode.Click += (s, e) => CopyText(_code.Text, "Code");
        var copyLines = new Button { Text = "Copy dialogue digest", Width = 120, Height = 28 };
        Theme.StyleButton(copyLines);
        copyLines.Click += (s, e) => CopyText(BuildLineDigest(), "Dialogue digest");
        var copySummary = new Button { Text = "Copy event digest", Width = 120, Height = 28 };
        Theme.StyleButton(copySummary);
        copySummary.Click += (s, e) => CopyText(Summarize() + Environment.NewLine + Environment.NewLine + BuildLineDigest(), "Event digest");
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
        _zoomBtn.Text = _split.Panel1Collapsed ? "Show left pane (F11)" : "Enlarge code (F11)";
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
        if (_info.InteractionEvent == null) inter = "Other_10 not found";
        else if (_info.InteractionEvent.Inherited) inter = "Interaction event " + _info.InteractionEvent.Name + " (inherited from " + _info.InteractionEvent.OwnerObject + ")";
        else inter = "Interaction event " + _info.InteractionEvent.Name;
        string inherited = _info.InheritedDialogueLineCount > 0 ? "; inherited " + _info.InheritedDialogueLineCount + " lines" : "";
        string parents = _info.ParentChain.Count > 0 ? "    Parent objects: " + string.Join(" → ", _info.ParentChain) : "";
        string trunc = truncated ? "  ⚠ more than " + VanillaCode.MaxLines + " lines truncated" : "";
        bool hasCoords = !float.IsNaN(_x) && !float.IsNaN(_y);
        string reachText = hasCoords
            ? $"reachable in this room at these coordinates: {reachable}"
            : $"coordinates unknown: definitely reachable {all.Count(l => l.Truth == TriTruth.True)}, undetermined ? {unknownTotal}";
        string coordNote = hasCoords ? "" : "(this object has no instance coordinates; conditions that use x/y show as ?)";
        return $"Object: {_info.ObjectName}    {inter}{parents}" + Environment.NewLine +
               $"Dialogue events {_info.DialogueEventCount} / dialogue lines {_info.DialogueLineCount} (readable {_info.DisplayableLineCount}; runtime text / control codes {_info.RuntimeTextLineCount}; {reachText}{inherited}){trunc}" + coordNote + Environment.NewLine +
               $"msc legacy text {mscTotal} · with argument substitution {argTotal} · unknown conditions {unknownTotal}" + Environment.NewLine +
               lang;
    }

    private void RefreshEvents()
    {
        _eventList.BeginUpdate();
        _eventList.Items.Clear();
        foreach (var ev in _info.Events)
        {
            int reach = ev.Lines.Count(l => l.Truth != TriTruth.False);
            string inh = ev.Inherited ? " (inherited from " + ev.OwnerObject + ")" : "";
            bool over = _battles?.CodeOverrideFor(ev.CodeName) != null;
            string mark = over ? "  ✎ overridden" : "";
            // plain language first, engine name after (so the original name is still recognizable when checking against UTMT)
            _eventList.Items.Add(new EventRow(ev, $"{HumanText.Event(ev.Name)}  ({ev.Name}){inh}  ·  {ev.Lines.Count} lines (reachable {reach}){mark}"));
        }
        if (_instanceCode != null)
            _eventList.Items.Add(new EventRow(null, "Instance creation code" + (Overridden(_instanceCode) ? "  ✎ overridden" : ""), false));
        if (_preCreateCode != null)
            _eventList.Items.Add(new EventRow(null, "Instance pre-create code" + (Overridden(_preCreateCode) ? "  ✎ overridden" : ""), true));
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
            _lineList.Items.Add(new LineRow("(this is instance creation code and contains no dialogue parsing; pick an object event for dialogue)"));
            _lineList.EndUpdate();
            return;
        }
        foreach (var l in row.Ev.Lines)
        {
            _lineList.Items.Add(new LineRow(FormatLine(l), l));
        }
        if (row.Ev.Lines.Count == 0 && row.Ev.OtherKeys.Count > 0)
            foreach (var k in row.Ev.OtherKeys) _lineList.Items.Add(new LineRow("Other keys: " + k));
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
        else _code.Text = _vc.Decompile(code) ?? "(no decompile result)";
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
        sb.Append("  ·  instructions ").Append(code.Instructions?.Count ?? 0);
        sb.Append("  ·  locals ").Append(code.LocalsCount);
        sb.Append("  ·  arguments ").Append(code.ArgumentsCount);
        sb.Append("  ·  bytes ").Append(code.Length);
        sb.Append("    |    belongs to ").Append(_info.ObjectName);
        sb.Append(" · ").Append(HumanText.Event(ent.Value.EventName));
        _metaLabel.Text = sb.ToString();
    }

    private void UpdateCodeLabel()
    {
        var ent = CurrentEntry();
        if (ent == null) { _codeLabel.Text = "Decompiled code (editable)"; return; }
        bool over = _code.Dirty ? true : _battles?.CodeOverrideFor(ent.Value.Name) != null;
        string state = over ? "✎ overridden (not deployed: the game still runs the old behavior)" : "not overridden (showing the current data.win content)";
        _codeLabel.Text = "Decompiled code (editable)  ·  " + ent.Value.Name + "  ·  " + state;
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
                ? "The current content matches the code in data.win, so the override for this entry was removed."
                : "No changes; nothing was written.", "Code override", MessageBoxButtons.OK, MessageBoxIcon.Information);
            RefreshEvents();
            UpdateCodeLabel();
            return;
        }
        bool changed = _battles.SetCodeOverride(name, text, _info.ObjectName, evName, _roomName);
        _code.Dirty = false;
        MessageBox.Show(this, changed
            ? "Code override recorded: " + name + "\n\n" +
              "It is now stored in the Mod's codeOverrides section (objects/code/…).\n" +
              "For it to take effect in game: save the project → generate the Mod → deploy that chapter with ntl-gui --deploy.\n" +
              "GML is only really compiled at deploy time; syntax errors show up in the deploy log and never fail silently."
            : "No changes.", "Code override", MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshEvents();
        UpdateCodeLabel();
    }

    private void RevertCurrentCode()
    {
        var ent = CurrentEntry();
        if (ent == null || _battles == null) return;
        bool removed = _battles.SetCodeOverride(ent.Value.Name, null);
        _code.Text = ent.Value.Original ?? "(no decompile result)";
        _code.Dirty = false;
        MessageBox.Show(this, removed ? "The override for this entry was removed; the vanilla code from data.win is back." : "This entry had no override.",
            "Revert", MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshEvents();
        UpdateCodeLabel();
    }

    private static string TruthMark(TriTruth t) => t switch
    {
        TriTruth.True => "✓ shows",
        TriTruth.False => "✗ hidden",
        _ => "? condition unknown",
    };

    private static string FormatLine(VanillaDialogueLine l)
    {
        var sb = new StringBuilder();
        sb.Append(TruthMark(l.Truth)).Append("  ");
        if (l.MscNo > 0) sb.Append("[msc ").Append(l.MscNo).Append("]  ");
        else if (l.MsgIndex >= 0) sb.Append("msg[").Append(l.MsgIndex).Append("]  ");
        if (l.RequiresArgs) sb.Append("[args]  ");
        if (l.RuntimeText) sb.Append("[runtime text / control codes]  ");
        sb.Append(l.RuntimeText ? l.DisplayText : l.PlayerText.Replace("\n", " ⏎ "));
        if (l.RequiresArgs) sb.Append("  (text has argument substitution, so the actual display carries variables)");
        if (!string.IsNullOrEmpty(l.Condition)) sb.Append("   condition: ").Append(l.Condition);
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
            sb.AppendLine("== " + ev.Name + " (" + ev.Friendly + ")==");
            foreach (var l in ev.Lines) sb.AppendLine("  " + FormatLine(l));
        }
        if (sb.Length == 0) sb.AppendLine("(no dialogue lines parsed)");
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
            var r = MessageBox.Show(this, "The code box has unsaved changes; closing discards them. Continue?", "Unsaved code override",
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
            Text = canSave ? title.Replace("(read-only)", "") : title,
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
        editor.Text = existing != null ? existing.Text : (string.IsNullOrEmpty(code) ? "(this code is empty)" : code!);
        string baseline = code ?? "";

        var hint = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = Theme.TextDim, Padding = new Padding(4, 4, 4, 0) };
        hint.Text = canSave
            ? (existing != null ? "✎ showing your recorded override (takes effect after deploy)" : "Editable; click Save code override to record it into the Mod, where it takes effect after deploy.")
            : "(this entry has nowhere to store an override; view only)";

        var wrap = new CheckBox { Text = "Word wrap", Checked = true, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg0, Margin = new Padding(2, 6, 12, 0) };
        wrap.CheckedChanged += (s, e) => editor.WordWrap = wrap.Checked;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 6, 8, 6),
            BackColor = Theme.Bg1,
        };
        var close = new Button { Text = "Close (Esc)", Width = 110, Height = 28 };
        Theme.StyleButton(close);
        close.Click += (s, e) => dlg.Close();
        var copy = new Button { Text = "Copy code", Width = 100, Height = 28 };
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
            var save = new Button { Text = "Save code override", Width = 124, Height = 28 };
            Theme.StyleButton(save, true);
            save.Click += (s, e) =>
            {
                string text = editor.Text.Replace("\r\n", "\n");
                if (string.Equals(text.Trim(), baseline.Replace("\r\n", "\n").Trim(), StringComparison.Ordinal))
                {
                    bool rm = battles!.SetCodeOverride(codeName!, null);
                    editor.Dirty = false;
                    MessageBox.Show(dlg, rm ? "The override for this entry was reverted." : "No changes.", "Code override", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    battles!.SetCodeOverride(codeName!, text, objectName, eventName, roomName);
                    editor.Dirty = false;
                    MessageBox.Show(dlg, "Code override recorded: " + codeName + "\n\nIt only reaches the game after the Mod is generated and that chapter is deployed.", "Code override",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                hint.Text = "✎ override recorded (takes effect after deploy)";
            };
            var revert = new Button { Text = "Revert this entry", Width = 110, Height = 28 };
            Theme.StyleButton(revert);
            revert.Click += (s, e) =>
            {
                battles!.SetCodeOverride(codeName!, null);
                editor.Text = baseline;
                editor.Dirty = false;
                hint.Text = "Reverted to the vanilla code from data.win.";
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
            var r = MessageBox.Show(dlg, "The code box has unsaved changes; closing discards them. Continue?", "Unsaved code override",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) e.Cancel = true;
        };
        dlg.ShowDialog(owner);
    }
}
