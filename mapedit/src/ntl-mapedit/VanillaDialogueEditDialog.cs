using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Edits vanilla dialogue text directly when a vanilla data file is open: lists every vanilla dialogue line in the current room that "can be located to a lang key",
/// changes only the "override text" column on the right; it is saved into the sidecar's TextOverrides and overridden by ntl_set_lang_string when the mod is generated,
/// without touching data.win and without repacking.
/// </summary>
public sealed class VanillaDialogueEditDialog : Form
{
    private sealed class Row
    {
        public string ObjectName = "";
        public string EventName = "";
        /// <summary>Human-readable event name ("when the player presses interact"), used only for display and filtering; EventName stays the engine name.</summary>
        public string EventHuman = "";
        public string Condition = "";
        public string Key = "";
        public string Original = "";
        /// <summary>The vanilla text as is (including control codes such as \F/\E/&/%), the base on which the control codes are rebuilt when changing the face.</summary>
        public string Raw = "";
        public string Override = "";
        /// <summary>Coordinates of the instance this line belongs to (NaN for entities created dynamically at runtime).</summary>
        public float X = float.NaN;
        public float Y = float.NaN;
        /// <summary>Non-empty = this entity is not in the room's instance table but is created at runtime by that object (or a script).</summary>
        public string Dynamic = "";
        /// <summary>true = the text does not look translated yet (these are the ones a localisation effort has to change).</summary>
        public bool Untranslated;
        /// <summary>Number of keys in this chapter's lang table whose source text is exactly this line (including itself). &gt;1 means the same word/sentence also appears elsewhere,
        /// but they are independent keys and can be translated separately — only a single key referenced from several places has to stay consistent.</summary>
        public int SameText;
        /// <summary>Room restriction in the condition (the name resolved from <c>room == N</c>); empty = the line is not restricted to a room.</summary>
        public string RoomTag = "";
        /// <summary>The N above; -1 = no room condition.</summary>
        public int RoomIdx = -1;
        /// <summary>Line number of this line in the event code (-1 = unknown): the lines of one cutscene/battle are assigned consecutively in the code,
        /// so sorting by it and reading the context panel tells you what comes before and after.</summary>
        public int CodeLine = -1;
        /// <summary>Speaker index (the \F control code in the source -> global.fc; 0 = silent, no face).</summary>
        public int Fc;
        /// <summary>Face index (the \E control code in the source -> global.fe).</summary>
        public int Fe;
        /// <summary>The face computed by obj_face's rules (a real sprite from data.win; null when it cannot be resolved).</summary>
        public Image? Face;
        /// <summary>Which sprite the face comes from (for the tooltip).</summary>
        public string FaceInfo = "";

        /// <summary>The text a replace/preview must work on: the override once written, the vanilla source before that.
        /// Raw is used (not Original): Original is a one-line display rendering that has already lost layout codes.</summary>
        public string Effective => string.IsNullOrEmpty(Override) ? Raw : Override;

        /// <summary>Flags referenced by this line's condition (global.flag[12] -> "flag[12]").</summary>
        public string Flags => DialogueFlagScan.Summary(Condition);

        /// <summary>The control codes currently present in the effective text, in visible form.</summary>
        public string Codes => DialogueControlCodes.CodesSummary(Effective);

        /// <summary>True when the override carries \F/\E portrait codes, i.e. the portrait was explicitly overridden here.</summary>
        public bool PortraitOverridden
            => Override.Contains("\\F", StringComparison.Ordinal) || Override.Contains("\\E", StringComparison.Ordinal);

        /// <summary>"Where in the room" — a localisation team only knows the position, so this column ties the line to the NPC on screen.</summary>
        public string Spot => float.IsNaN(X) || float.IsNaN(Y)
            ? (Dynamic.Length > 0 ? "Dynamic ← " + Dynamic : "—")
            : "(" + X.ToString("0") + ", " + Y.ToString("0") + ")";

        public string TransState => Untranslated ? "Untranslated" : "Translated";

        public string SameTextText => SameText > 1 ? SameText + " occurrences" : "";
    }

    private readonly BattleProject _battles;
    private readonly string _roomName;
    private readonly List<Row> _rows = new();
    private readonly DataGridView _grid = new();
    private readonly TextBox _filter = new();
    private readonly CheckBox _onlyUntranslated = new();
    private readonly CheckBox _onlyThisRoom = new();
    /// <summary>Resource index of the current room (compared when the condition is room == N).</summary>
    private int _roomIdx = -1;
    private readonly TextBox _quickText = new();
    /// <summary>Context preview: when a row is selected, shows the surrounding lines of the same dialogue (same object, same event).</summary>
    private readonly TextBox _context = new();
    private readonly Label _issues = new();
    private readonly Label _summary = new();
    private readonly Label _count = new();
    private readonly Action<string, float, float>? _locate;
    /// <summary>This chapter's lang table: source text -> occurrence count. Used to hint "the same sentence appears in N other places" (each an independent key).</summary>
    private readonly Dictionary<string, int> _textCount = new(StringComparer.Ordinal);
    /// <summary>Used to fetch face sprite frames from data.win (when null, no faces are shown).</summary>
    private readonly GameData? _gd;
    private readonly int _chapter;
    /// <summary>Guards the grid-to-model sync so EndEdit cannot re-enter through the selection/cell events.</summary>
    private bool _syncingCells;
    /// <summary>true while the quick-rewrite box holds text the user has not applied yet (it must survive a row change).</summary>
    private bool _quickEdited;
    /// <summary>true while the code fills the quick-rewrite box itself, so that is not mistaken for typing.</summary>
    private bool _settingQuick;
    /// <summary>The fc/fe -> sprite table resolved from obj_face.</summary>
    private FaceMap? _faces;
    private readonly Dictionary<(int Sprite, int Sub), Image?> _faceIcons = new();
    /// <summary>Undo stack for batch replaces: only the overrides that existed before each apply. Nothing is written
    /// to the sidecar here, so the normal close prompt still protects the batch until Save Overrides.</summary>
    private readonly Stack<Dictionary<string, (string Before, string After)>> _replaceUndo = new();
    private readonly Button _findReplaceBtn = new();
    private readonly Button _undoReplaceBtn = new();
    private readonly Button _previewBtn = new();
    private readonly Label _replaceStatus = new();
    /// <summary>Override text of every row as it was when the dialog opened (or after the last successful save):
    /// closing the dialog compares against it so unsaved edits cannot disappear without a word.</summary>
    private readonly Dictionary<string, string> _baseline = new(StringComparer.Ordinal);
    /// <summary>\F<chr> / \E<chr> control codes: the old ones have to be stripped when changing the face, otherwise they override each other.</summary>
    private static readonly System.Text.RegularExpressions.Regex FaceCodeRx =
        new(@"\\[FE].", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <param name="vanilla">The vanilla code/text parser.</param>
    /// <param name="room">Current room: by default only dialogue in this room that can be located to a lang key is listed.</param>
    /// <param name="battles">Sidecar config (override texts are written here).</param>
    /// <param name="focus">Prefilled filter term (object name / key / source text all work).</param>
    /// <param name="extraObjects">Objects outside the room (e.g. branch entities created only at runtime): their key-resolvable dialogue is listed too,
    /// otherwise lines found by "look up by line" are neither visible nor editable in this room.</param>
    /// <param name="locate">Callback when a row is double-clicked (object name, x, y): lets the main window select that instance on the canvas,
    /// so someone who only saw where the NPC stands in-game can tie the line to the entity on screen right away.</param>
    /// <param name="gd">Used to fetch face sprites from data.win; when null the face column is not shown.</param>
    /// <param name="chapter">Current chapter number: obj_face branches on global.chapter, so evaluation needs it.</param>
    public VanillaDialogueEditDialog(VanillaCode vanilla, UndertaleRoom room, BattleProject battles, string? focus = null,
        IReadOnlyList<UndertaleGameObject>? extraObjects = null, Action<string, float, float>? locate = null,
        GameData? gd = null, int chapter = 0)
    {
        _battles = battles;
        _locate = locate;
        _gd = gd;
        _chapter = chapter;
        _roomName = GameData.Name(room.Name);
        // "How many other places the same word appears": counted by source text in this chapter's lang table (each occurrence is an independent key).
        if (vanilla.LangMap is { } langMap)
        {
            foreach (var kv in langMap)
            {
                var t = kv.Value;
                if (string.IsNullOrEmpty(t)) continue;
                _textCount[t] = _textCount.TryGetValue(t, out var n) ? n + 1 : 1;
            }
        }
        Text = "Edit vanilla dialogue text — " + _roomName;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1560, 820);
        MinimumSize = new Size(1200, 640);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 0,
            Padding = new Padding(14, 10, 14, 10),
            BackColor = Theme.Bg1,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 0, BackColor = Theme.Bg1 };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var filterRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.Bg1 };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        var fl = new Label { Text = "Filter", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(fl, Theme.TextDim);
        _filter.Dock = DockStyle.Fill;
        _filter.PlaceholderText = "Filter by object / key / original text…";
        Theme.StyleTextBox(_filter);
        _filter.TextChanged += (_, _) => RebuildGrid();
        _onlyUntranslated.Text = "Only untranslated";
        _onlyUntranslated.Dock = DockStyle.Fill;
        _onlyUntranslated.ForeColor = Theme.Text;
        _onlyUntranslated.BackColor = Theme.Bg1;
        _onlyUntranslated.TextAlign = ContentAlignment.MiddleLeft;
        _onlyUntranslated.CheckedChanged += (_, _) => RebuildGrid();
        _onlyThisRoom.Text = "Only this room";
        _onlyThisRoom.Dock = DockStyle.Fill;
        _onlyThisRoom.ForeColor = Theme.Text;
        _onlyThisRoom.BackColor = Theme.Bg1;
        _onlyThisRoom.TextAlign = ContentAlignment.MiddleLeft;
        _onlyThisRoom.CheckedChanged += (_, _) => RebuildGrid();
        var roomTip = new ToolTip();
        roomTip.SetToolTip(_onlyThisRoom, "Show only the lines this dialogue would say in the current room: either the condition mentions room == this room, or the speaker is an instance placed in this room.");
        filterRow.Controls.Add(fl, 0, 0);
        filterRow.Controls.Add(_filter, 1, 0);
        filterRow.Controls.Add(_onlyUntranslated, 2, 0);
        filterRow.Controls.Add(_onlyThisRoom, 3, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.Controls.Add(filterRow, 0, root.RowCount);
        root.RowCount++;

        BuildGrid();
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_grid, 0, root.RowCount);
        root.RowCount++;

        // Context: the lines of one cutscene/battle are assigned consecutively in the code, so a single row does not show what comes before or after,
        // which is where translations most easily get the context wrong. This lists the surrounding lines of the "same object, same event" by code line number and marks the current one with ▶.
        var contextPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Bg1 };
        contextPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var contextTitle = new Label
        {
            Text = "Context (what comes before and after this line in the same dialogue / battle)",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(contextTitle, Theme.TextDim);
        contextPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        contextPanel.Controls.Add(contextTitle, 0, 0);
        _context.Dock = DockStyle.Fill;
        _context.Multiline = true;
        _context.ReadOnly = true;
        _context.ScrollBars = ScrollBars.Vertical;
        _context.BorderStyle = BorderStyle.None;
        _context.BackColor = Theme.Bg2;
        _context.ForeColor = Theme.Text;
        _context.Font = Theme.UI(9f);
        _context.PlaceholderText = "Select a row to show the lines before and after it in the same dialogue (▶ = the line you selected).";
        contextPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        contextPanel.Controls.Add(_context, 0, 1);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        root.Controls.Add(contextPanel, 0, root.RowCount);
        root.RowCount++;

        // Batch tools get their own row: the bottom flow already carries the quick rewrite, face, save and three
        // status labels, and squeezing a batch replace into it would make every button hard to hit.
        var toolsRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Height = 40,
            BackColor = Theme.Bg1,
            Padding = new Padding(0, 5, 0, 0),
        };
        _findReplaceBtn.Text = "Find & Replace…";
        _findReplaceBtn.Width = 128;
        _findReplaceBtn.Height = 28;
        Theme.StyleButton(_findReplaceBtn);
        _findReplaceBtn.Click += (_, _) => OpenFindReplace();
        _undoReplaceBtn.Text = "Undo Replace";
        _undoReplaceBtn.Width = 108;
        _undoReplaceBtn.Height = 28;
        _undoReplaceBtn.Enabled = false;
        Theme.StyleButton(_undoReplaceBtn);
        _undoReplaceBtn.Click += (_, _) => UndoReplace();
        _previewBtn.Text = "Static Preview…";
        _previewBtn.Width = 118;
        _previewBtn.Height = 28;
        Theme.StyleButton(_previewBtn);
        _previewBtn.Click += (_, _) => PreviewSelected();
        _replaceStatus.AutoSize = false;
        _replaceStatus.Width = 620;
        _replaceStatus.Height = 28;
        _replaceStatus.TextAlign = ContentAlignment.MiddleLeft;
        _replaceStatus.ForeColor = Theme.TextDim;
        toolsRow.Controls.Add(_findReplaceBtn);
        toolsRow.Controls.Add(_undoReplaceBtn);
        toolsRow.Controls.Add(_previewBtn);
        toolsRow.Controls.Add(_replaceStatus);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.Controls.Add(toolsRow, 0, root.RowCount);
        root.RowCount++;

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Height = 46,
            BackColor = Theme.Bg1,
            Padding = new Padding(0, 8, 8, 0),
        };
        var quickLabel = new Label { Text = "Rewrite selected row as", AutoSize = true, Margin = new Padding(4, 8, 6, 0) };
        Theme.StyleLabel(quickLabel, Theme.TextDim);
        _quickText.Width = 300;
        _quickText.Height = 26;
        _quickText.PlaceholderText = "Type new text (empty = no change), then press Enter or click Apply to Selected Row";
        Theme.StyleTextBox(_quickText);
        _quickText.TextChanged += (_, _) => { if (!_settingQuick) _quickEdited = true; };
        _quickText.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            // AcceptButton is Save: without this the Enter would close the dialog and drop the typing.
            e.SuppressKeyPress = true;
            ApplyQuickText();
        };
        var applySel = new Button { Text = "Apply to Selected Row", Width = 108, Height = 28 };
        Theme.StyleButton(applySel);
        applySel.Click += (_, _) => ApplyQuickText();
        var save = new Button { Text = "Save Overrides", Width = 100, Height = 28 };
        var clearSel = new Button { Text = "Clear Selected", Width = 92, Height = 28 };
        var close = new Button { Text = "Cancel", Width = 78, Height = 28, DialogResult = DialogResult.Cancel };
        Theme.StyleButton(save, true);
        Theme.StyleButton(clearSel);
        Theme.StyleButton(close);
        var faceBtn = new Button { Text = "Change Face…", Width = 96, Height = 28 };
        Theme.StyleButton(faceBtn);
        faceBtn.Click += (_, _) => PickFace();
        bottom.Controls.Add(quickLabel);
        bottom.Controls.Add(_quickText);
        bottom.Controls.Add(applySel);
        bottom.Controls.Add(faceBtn);
        bottom.Controls.Add(save);
        bottom.Controls.Add(clearSel);
        _issues.AutoSize = false;
        _issues.Width = 420;
        _issues.Height = 28;
        _issues.TextAlign = ContentAlignment.MiddleLeft;
        _issues.ForeColor = Theme.TextDim;
        bottom.Controls.Add(_issues);
        _summary.AutoSize = false;
        _summary.Width = 430;
        _summary.Height = 28;
        _summary.TextAlign = ContentAlignment.MiddleLeft;
        _summary.ForeColor = Theme.TextDim;
        bottom.Controls.Add(_summary);
        _count.AutoSize = false;
        _count.Width = 300;
        _count.Height = 28;
        _count.TextAlign = ContentAlignment.MiddleLeft;
        _count.ForeColor = Theme.TextDim;
        bottom.Controls.Add(_count);
        bottom.Controls.Add(close);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.Controls.Add(bottom, 0, root.RowCount);
        root.RowCount++;

        Controls.Add(root);
        AcceptButton = save;
        CancelButton = close;
        // A draft in the rewrite box is a real edit the user meant to keep: save must apply it too, otherwise
        // clicking the prominent Save button silently threw away the text that Enter would have written.
        save.Click += (_, _) => { if (!FlushQuickDraft()) return; if (Commit()) DialogResult = DialogResult.OK; };
        clearSel.Click += (_, _) =>
        {
            foreach (DataGridViewRow r in _grid.SelectedRows)
            {
                if (r.Tag is not Row row) continue;
                r.Cells["override"].Value = "";
                // Write the model too: Commit and the close prompt read the model, and a cleared cell that only exists
                // inside the grid would look like "no change" until the next rebuild.
                row.Override = "";
            }
        };

        Scan(vanilla, room, extraObjects);
        RebuildGrid();
        // Prefilled filter when arriving from "look up by line" (object name / key / source text all work): it jumps straight to that entity instead of having to browse.
        if (!string.IsNullOrWhiteSpace(focus))
        {
            _filter.Text = focus.Trim();
            if (_grid.Rows.Count == 0)
            {
                _filter.Text = "";
                _issues.Text = "  No match for '" + focus.Trim() + "' in this room; showing all dialogue";
            }
            else
            {
                _grid.ClearSelection();
                _grid.Rows[0].Selected = true;
                _grid.CurrentCell = _grid.Rows[0].Cells[0];
            }
        }
        ResetBaseline();
        FormClosing += OnFormClosing;
    }

    private int _roomLines;
    private int _extraLines;

    private void Scan(VanillaCode vanilla, UndertaleRoom room, IReadOnlyList<UndertaleGameObject>? extraObjects)
    {
        var idx = vanilla.RoomIndex(room);
        _roomIdx = idx;
        if (_gd != null)
        {
            try { _faces = FaceMap.Load(vanilla, _chapter); }
            catch (Exception ex) { _faces = null; EditorForm.DLog("face map failed: " + ex.Message); }
            if (_faces != null && _faces.Note.Length > 0) EditorForm.DLog("face map note: " + _faces.Note);
            else if (_faces != null) EditorForm.DLog("face map slots=" + _faces.Slots.Count);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Traverse with legacy included: in old-format rooms instances are stored flat in room.GameObjects, so walking layers alone scans nothing.
        foreach (var (_, inst) in RoomEdit.AllInstancesWithLegacy(room))
        {
            var obj = inst.ObjectDefinition;
            if (obj == null) continue;
            AddLines(vanilla, vanilla.ScanObject(obj, idx, inst.X, inst.Y, quick: true), seen, ref _roomLines);
            if (_rows.Count > 5000) break;
        }
        // Objects outside the room (branch entities created dynamically at runtime): their coordinates are unknown, so NaN makes line-level conditions judge "unknown" rather than "unreachable".
        if (extraObjects != null)
        {
            EditorForm.DLog("scan extras=" + extraObjects.Count);
            foreach (var obj in extraObjects)
            {
                if (obj == null) continue;
                int before = _extraLines;
                // extras are objects the user explicitly wants to see (e.g. the dynamic entity hit by look-up-by-line), and their dialogue may live in Step/Draw,
                // so this has to scan everything; quick=true skips Step_*, and in practice obj_town_mid_teacup's dialogue is in Step_0, so skipping it yields nothing.
                var info = vanilla.ScanObject(obj, idx, float.NaN, float.NaN, quick: false);
                AddLines(vanilla, info, seen, ref _extraLines, "Created at runtime");
                EditorForm.DLog("scan extra " + info.ObjectName + " events=" + info.Events.Count
                    + " added=" + (_extraLines - before) + " keyed=" + info.DialogueLineCount);
                if (_rows.Count > 5000) break;
            }
        }
        string extra = _extraLines > 0 ? " (" + _extraLines + " rows from entities created at runtime)" : "";
        _summary.Text = _rows.Count > 0
            ? string.Format("  Position = which instance in the room speaks this line; Room condition = the scene given by room == N in code (empty = any scene). When many rows share the same original text, tick Only this room{0}", extra)
            : "  No rewritable vanilla dialogue rows scanned in the current room (some text is assembled at runtime and has no lang key)";
    }

    /// <summary><c>room == N</c> in conditions: N is the room resource index (GML's room variable); only the converted room name identifies the scene.</summary>
    private static readonly Regex RoomCondRx = new(
        @"\broom\s*==\s*(\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Parses the room resource index of <c>room == N</c> from a line-level condition; returns -1 when there is no room restriction.</summary>
    internal static int RoomConstraintOf(string? condition)
    {
        if (string.IsNullOrEmpty(condition)) return -1;
        var m = RoomCondRx.Match(condition);
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : -1;
    }

    /// <summary>Fetches the face thumbnail for (fc, fe) from data.win; returns null when there is no face or it cannot be resolved.</summary>
    private Image? FaceIcon(int fc, int fe, out string info)
    {
        info = "";
        if (_faces == null || _gd == null) return null;
        var hit = _faces.Resolve(fc, fe);
        if (hit == null) return null;
        var key = hit.Value;
        var sprites = _gd.Data?.Sprites;
        UndertaleSprite? spr = null;
        try
        {
            if (sprites != null && key.Sprite >= 0 && key.Sprite < sprites.Count) spr = sprites[key.Sprite];
        }
        catch { spr = null; }
        info = "fc=" + fc + (fe >= 0 ? " fe=" + fe : "") + " · " + (spr != null ? GameData.Name(spr.Name) : ("spr#" + key.Sprite));
        if (_faceIcons.TryGetValue(key, out var cached)) return cached;
        Image? img = null;
        try
        {
            if (spr != null)
            {
                var src = _gd.Frame(spr, key.Sub);
                if (src != null) img = Shrink(src, 40);
            }
        }
        catch (Exception ex)
        {
            EditorForm.DLog("face icon failed fc=" + fc + " sp=" + key.Sprite + ": " + ex.Message);
        }
        _faceIcons[key] = img;
        return img;
    }

    /// <summary>Scales the face frame proportionally into a size×size box and centres it (a column in the table is only a few dozen pixels wide).</summary>
    private static Image Shrink(Bitmap src, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        float scale = Math.Min((float)size / src.Width, (float)size / src.Height);
        int w = Math.Max(1, (int)(src.Width * scale));
        int h = Math.Max(1, (int)(src.Height * scale));
        g.DrawImage(src, (size - w) / 2, (size - h) / 2, w, h);
        return bmp;
    }

    private void AddLines(VanillaCode vanilla, VanillaObjectInfo info, HashSet<string> seen, ref int counter, string dynamicFrom = "")
    {
        foreach (var ev in info.Events)
        {
            // From ch5 on the speaker is not in the text but is set by the c_speaker / c_facenext command stream;
            // this extracts the "speaker/face of each msg" in command order and pairs them up by key.
            Dictionary<string, MsgFace>? script = null;
            if (_faces != null && ev.Code != null)
            {
                try { script = FaceScript.Parse(vanilla.Decompile(ev.Code) ?? ""); }
                catch (Exception ex) { script = null; EditorForm.DLog("face script failed " + ev.Friendly + ": " + ex.Message); }
            }
            // In vanilla, fc/fe are global state that carries over between lines; static parsing cannot see the event's entry point,
            // so each event is counted from "no face" — \F/\E set within the event still take effect correctly.
            int fc = 0, fe = 0;
            foreach (var line in ev.Lines)
            {
                FaceCodes.Scan(line.Text, ref fc, ref fe);
                var key = (line.Key ?? "").Trim();
                if (script != null && script.TryGetValue(key, out var mf))
                {
                    if (mf.Speaker.Length > 0 && _faces!.Speakers.TryGetValue(mf.Speaker, out int sfc)) fc = sfc;
                    if (mf.Expr.Length > 0 && FaceCodes.ECharOf(mf.Expr[0]) is int ef) fe = ef;
                }
                if (key.Length == 0) continue;
                if (!seen.Add(key)) continue;
                var existing = _battles.TextOverrideFor(key);
                int roomIdx = RoomConstraintOf(line.Condition);
                string roomTag = roomIdx >= 0 ? (vanilla.RoomNameOf(roomIdx) ?? ("room#" + roomIdx)) : "";
                _rows.Add(new Row
                {
                    ObjectName = info.ObjectName.Length > 0 ? info.ObjectName : line.Owner,
                    EventName = ev.Friendly,
                    EventHuman = HumanText.Event(ev.Name),
                    Condition = line.Condition ?? "",
                    Key = key,
                    Original = VanillaText.OneLine(line.Text),
                    Raw = line.Text ?? "",
                    Override = existing?.Text ?? "",
                    X = line.X,
                    Y = line.Y,
                    Dynamic = dynamicFrom,
                    Untranslated = line.Untranslated,
                    SameText = _textCount.TryGetValue(line.Text ?? "", out var same) ? same : 1,
                    RoomTag = roomTag,
                    RoomIdx = roomIdx,
                    CodeLine = line.CodeLine,
                    Fc = fc,
                    Fe = fe,
                    Face = FaceIcon(fc, fe, out string faceInfo),
                    FaceInfo = faceInfo,
                });
                counter++;
            }
        }
    }

    private void BuildGrid()
    {
        _grid.SelectionChanged += (_, _) =>
        {
            if (_grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].Tag is Row r)
            {
                // A draft the user has not applied yet must survive changing rows, otherwise the next click on
                // Apply would silently use the newly selected row's old text and the typing is gone.
                if (!_quickEdited)
                {
                    _settingQuick = true;
                    try { _quickText.Text = r.Override; }
                    finally { _settingQuick = false; }
                }
                else if (_quickText.Text.Trim().Length > 0)
                {
                    // The draft belongs to whatever row was selected when it was typed; it is applied to the row that is
                    // selected now, so say so instead of letting the box look like the current row's text.
                    _issues.Text = "  The rewrite box still holds an unapplied draft; Enter or Apply writes it to the row selected now";
                    _issues.ForeColor = Theme.Orange;
                }
                UpdateContext(r);
            }
        };
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Theme.Bg1;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Bg3;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.UI(8.5f, FontStyle.Bold);
        _grid.DefaultCellStyle.BackColor = Theme.Bg2;
        _grid.DefaultCellStyle.ForeColor = Theme.Text;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.AccentDim;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        _grid.EnableHeadersVisualStyles = false;
        _grid.Font = Theme.UI(9f);
        GridSafety.Attach(_grid);
        _grid.Columns.Add(TextCol("objectName", "Object", 170, true));
        _grid.Columns.Add(FaceCol());
        _grid.Columns.Add(TextCol("spot", "Position (where in the room)", 130, true));
        _grid.Columns.Add(TextCol("roomTag", "Room condition", 150, true));
        _grid.Columns.Add(TextCol("trans", "Trans.", 52, true));
        _grid.Columns.Add(TextCol("sameText", "Same text", 64, true));
        _grid.Columns.Add(TextCol("eventName", "Event", 110, true));
        _grid.Columns.Add(TextCol("codeLine", "Line", 44, true));
        _grid.Columns.Add(TextCol("condition", "Condition", 160, true));
        _grid.Columns.Add(TextCol("flags", "Flags in condition", 140, true));
        _grid.Columns.Add(TextCol("codes", "Control codes", 120, true));
        _grid.Columns.Add(TextCol("key", "lang key", 280, true));
        _grid.Columns.Add(TextCol("original", "Vanilla text", 300, true));
        _grid.Columns.Add(TextCol("override", "Override text (editable; empty = no change)", 300, false));
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            if (_grid.Rows[e.RowIndex].Tag is not Row r) return;
            if (_locate == null) return;
            if (float.IsNaN(r.X) || float.IsNaN(r.Y))
            {
                _issues.Text = "  This row comes from an entity created at runtime; there is no static instance of it on the room canvas (see the creator in the Position column)";
                _issues.ForeColor = Theme.TextDim;
                return;
            }
            _locate(r.ObjectName, r.X, r.Y);
            _issues.Text = string.Format("  Selected {0} {1} on the canvas", r.ObjectName, r.Spot);
            _issues.ForeColor = Theme.TextDim;
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_grid.Rows[e.RowIndex].Tag is not Row r) return;
            string col = _grid.Columns[e.ColumnIndex].Name;
            if (col == "override")
            {
                if (!string.IsNullOrEmpty(r.Override)) e.CellStyle.ForeColor = Theme.Green;
                return;
            }
            if (col == "trans")
            {
                e.CellStyle.ForeColor = r.Untranslated ? Theme.Orange : Theme.TextDim;
                return;
            }
            if (col == "spot" && r.Dynamic.Length > 0)
            {
                e.CellStyle.ForeColor = Theme.Accent;
                return;
            }
            if (col == "sameText" && r.SameText > 1)
            {
                e.CellStyle.ForeColor = Theme.TextDim;
                return;
            }
            if (col == "roomTag" && r.RoomIdx >= 0)
            {
                // Highlight rows of this room: shows at a glance "this line is spoken in the scene I am standing in".
                e.CellStyle.ForeColor = r.RoomIdx == _roomIdx ? Theme.Green : Theme.TextDim;
                return;
            }
            if (col == "flags")
            {
                e.CellStyle.ForeColor = r.Flags.Length > 0 ? Theme.Orange : Theme.TextDim;
                return;
            }
            if (col == "codes")
            {
                e.CellStyle.ForeColor = r.Codes.Length > 0 ? Theme.Accent : Theme.TextDim;
            }
        };
    }

    /// <summary>Face column: reconstructed from obj_face's rules in data.win (\F speaker + \E face).</summary>
    private static DataGridViewImageColumn FaceCol() => new()
    {
        Name = "face",
        HeaderText = "Face",
        Width = 54,
        ReadOnly = true,
        ImageLayout = DataGridViewImageCellLayout.Zoom,
        SortMode = DataGridViewColumnSortMode.NotSortable,
        DefaultCellStyle = new DataGridViewCellStyle { NullValue = null, BackColor = Theme.Bg2 },
    };

    private static DataGridViewTextBoxColumn TextCol(string name, string header, int width, bool readOnly) => new()
    {
        Name = name,
        HeaderText = header,
        Width = width,
        ReadOnly = readOnly,
        SortMode = DataGridViewColumnSortMode.NotSortable,
    };

    private string Filter => (_filter.Text ?? "").Trim();

    /// <summary>Picks "the same dialogue": same object + same event, ordered by code line number; ▶ marks the current line.</summary>
    private void UpdateContext(Row cur)
    {
        var seq = _rows
            .Where(x => string.Equals(x.ObjectName, cur.ObjectName, StringComparison.Ordinal)
                && string.Equals(x.EventName, cur.EventName, StringComparison.Ordinal))
            .OrderBy(x => x.CodeLine < 0 ? int.MaxValue : x.CodeLine)
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .ToList();
        int i = seq.IndexOf(cur);
        if (i < 0) { _context.Text = ""; return; }
        var sb = new System.Text.StringBuilder();
        // The context panel doubles as the "condition / flags / codes" readout: a translator can see why a line
        // exists (the if branch), what state gates it (flags) and what the text will do (control codes) without
        // opening the vanilla code. This is a description of the code, not an evaluation of the condition.
        sb.Append("KEY  ").Append(cur.Key).Append("\r\n");
        sb.Append("CONDITION  ").Append(cur.Condition.Length > 0 ? cur.Condition : "(unconditional)")
          .Append("   ·   branch: ").Append(cur.Condition.Length > 0 ? "conditional" : "unconditional").Append("\r\n");
        sb.Append("FLAGS  ").Append(cur.Flags.Length > 0 ? cur.Flags : "—")
          .Append("   ·   portrait override: ").Append(cur.PortraitOverridden ? "yes" : "no").Append("\r\n");
        sb.Append("CODES  ").Append(cur.Codes.Length > 0 ? cur.Codes : "none")
          .Append("   ·   face ").Append(cur.FaceInfo.Length > 0 ? cur.FaceInfo : "none").Append("\r\n");
        sb.Append("— context (same object / event, by code line) —\r\n");
        for (int k = Math.Max(0, i - 2); k <= Math.Min(seq.Count - 1, i + 4); k++)
        {
            var x = seq[k];
            sb.Append(k == i ? "▶ " : "   ");
            sb.Append(x.Original.Length > 0 ? x.Original : x.Key);
            sb.Append("\r\n");
        }
        _context.Text = sb.ToString();
    }

    /// <summary>Writes the editable column back into the row objects. Everything that rebuilds the grid or rewrites an
    /// override has to call this first: while a cell is being edited the new text only exists inside the DataGridView,
    /// and a rebuild reads the model, so the typed text would be replaced by the old value without a word.</summary>
    private void SyncGridEdits()
    {
        if (_syncingCells) return;
        _syncingCells = true;
        try
        {
            if (_grid.IsCurrentCellInEditMode) _grid.EndEdit();
            foreach (DataGridViewRow gr in _grid.Rows)
            {
                if (gr.Tag is not Row row) continue;
                var v = gr.Cells["override"].Value;
                // The same CR/LF conversion as the rewrite box: a cell paste must not glue two lines together either.
                row.Override = NormalizeNewlines(v == null ? "" : v.ToString());
            }
        }
        finally { _syncingCells = false; }
    }

    /// <summary>Applies the quick-rewrite box to the selected rows. Enter in the box calls this instead of the
    /// dialog's AcceptButton, so a fast typist does not close the dialog and lose the text.</summary>
    private void ApplyQuickText()
    {
        var typed = _quickText.Text ?? "";
        // Vanilla dialogue has no real line breaks: & is the in-line newline, | a horizontal gap and % the page break
        // (rejected on save). A paste from a spreadsheet or a translation file arrives with CR/LF, which the single-line
        // box would otherwise glue together without a trace, so turn them into & and show the converted text in the box.
        var text = NormalizeNewlines(typed);
        bool converted = !string.Equals(text, typed, StringComparison.Ordinal);
        if (converted)
        {
            _settingQuick = true;
            try { _quickText.Text = text; }
            finally { _settingQuick = false; }
        }
        // The placeholder promises "empty = no change": clearing an override is what Clear Selected is for, so an empty
        // box must not silently wipe the selected rows (that is the same class of data loss this dialog was fixed for).
        if (text.Trim().Length == 0)
        {
            _issues.Text = "  Nothing to apply: type the new text first (use Clear Selected to drop an override)";
            _issues.ForeColor = Theme.TextDim;
            return;
        }
        var rows = _grid.SelectedRows.Cast<DataGridViewRow>().ToList();
        if (rows.Count == 0 && _grid.Rows.Count > 0) rows.Add(_grid.Rows[0]);
        if (rows.Count == 0)
        {
            // Nothing selected and the filter hides every row: keep the draft instead of pretending it was applied.
            _issues.Text = "  No applicable rows: select a row first (the draft stays in the box)";
            _issues.ForeColor = Theme.Orange;
            return;
        }
        foreach (var r in rows)
        {
            if (r.Tag is Row row) row.Override = text;
            r.Cells["override"].Value = text;
        }
        _quickEdited = false;
        string note = converted ? " — line breaks became & (the vanilla in-line newline)" : "";
        _issues.Text = rows.Count > 0
            ? string.Format("  Rewrote {0} rows to '{1}' (written to the config only after Save Overrides){2}", rows.Count, text, note)
            : "  No applicable rows";
        _issues.ForeColor = Theme.TextDim;
    }

    /// <summary>Vanilla dialogue has no real line breaks: &amp; is the in-line newline, | a horizontal gap and % the page
    /// break (which Commit refuses). Text pasted from a translation file arrives with CR/LF, so anything that writes an
    /// override has to convert them the same way instead of gluing the lines together or dropping them silently.</summary>
    internal static string NormalizeNewlines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0) return text;
        return text.Replace("\r\n", "&").Replace('\r', '&').Replace('\n', '&');
    }

    /// <summary>True when the model holds overrides that were never written to the project. Compared as trimmed,
    /// newline-normalised text so only real edits count (a stray CR would otherwise pop the close prompt forever).</summary>
    private bool HasUnsavedEdits()
    {
        if (_quickEdited && (_quickText.Text ?? "").Trim().Length > 0) return true;
        foreach (var r in _rows)
        {
            if (r.Key.Length == 0) continue;
            _baseline.TryGetValue(r.Key, out string? was);
            if (!string.Equals(NormalizeNewlines(r.Override).Trim(), NormalizeNewlines(was).Trim(), StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Records the current override text of every row as "saved": called when the dialog opens and after a
    /// successful Commit, so HasUnsavedEdits only reports edits made since then.</summary>
    private void ResetBaseline()
    {
        _baseline.Clear();
        foreach (var r in _rows)
            if (r.Key.Length > 0) _baseline[r.Key] = NormalizeNewlines(r.Override);
    }

    /// <summary>Applies a draft sitting in the rewrite box before anything reads the model (Save Overrides, closing the
    /// dialog), so text that was typed but not applied is not dropped by a button press that looks like "save".</summary>
    private bool FlushQuickDraft()
    {
        // Only an unapplied draft may overwrite a row here: once it was applied (or the box was refilled with the
        // selected row's text) saving must not write the same text onto whatever row happens to be selected now.
        if (!_quickEdited) return true;
        if ((_quickText.Text ?? "").Trim().Length == 0) return true;
        ApplyQuickText();
        return true;
    }

    /// <summary>Closing the dialog with edits that were never saved asks first; "Yes" saves them here, "No" discards
    /// them, "Cancel" keeps the dialog open. Without this, Esc (dialog Cancel) silently threw the whole pass away.</summary>
    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (e.Cancel) return;
        if (!HasUnsavedEdits()) return;
        var ans = MerDialog.Show(this,
            MerLang.T("There are override edits that were not saved to the project.") + "\r\n\r\n" + MerLang.T("Save them now?"),
            MerLang.T("Unsaved override edits"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (ans == DialogResult.Cancel) { e.Cancel = true; return; }
        if (ans != DialogResult.Yes) return;
        if (!FlushQuickDraft() || !Commit())
        {
            e.Cancel = true;   // Commit refused (for example a % page break): keep the dialog open so nothing is lost
            return;
        }
        SavedOnClose = true;
    }

    /// <summary>true when the overrides were written from the close prompt instead of Save Overrides: the caller still
    /// has to refresh, although the dialog result is Cancel (the button that was pressed).</summary>
    public bool SavedOnClose { get; private set; }

    // --- test seams (same assembly only): the dialog cannot be shown from the headless self-test ---
    internal DataGridView GridForTest => _grid;
    internal int RowCountForTest => _rows.Count;
    internal void RebuildGridForTest() => RebuildGrid();
    internal void SetFilterForTest(string text) => _filter.Text = text;
    internal bool HasUnsavedEditsForTest => HasUnsavedEdits();
    internal void ResetBaselineForTest() => ResetBaseline();
    internal void SetQuickTextForTest(string text) => _quickText.Text = text;
    internal string QuickTextForTest => _quickText.Text;
    internal void FlushQuickDraftForTest() => FlushQuickDraft();

    // --- batch find & replace (task 68) ------------------------------------------------

    /// <summary>Shows the preview dialog; the model is not touched until the user confirms the listed rows.</summary>
    private void OpenFindReplace()
    {
        SyncGridEdits();
        if (_quickEdited && (_quickText.Text ?? "").Trim().Length > 0)
        {
            _issues.Text = "  Apply or clear the rewrite box first: a batch replace would otherwise leave the draft in an ambiguous row";
            _issues.ForeColor = Theme.Orange;
            return;
        }
        using var dlg = new DialogueFindReplaceDialog((req, all) => PreviewReplace(req, all), Filter);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Request == null) return;
        int n = ApplyReplace(dlg.Request, dlg.UseAllRows);
        _replaceStatus.Text = n > 0
            ? "  Replaced " + n + " row(s) in memory — Save Overrides writes them; Undo Replace can roll back"
            : "  Nothing replaced";
    }

    /// <summary>Builds the read-only preview data from the rows in the current filter or from every scanned row.</summary>
    private List<DialogueTextLine> ReplacementLines(bool allRows)
    {
        IEnumerable<Row> rows;
        if (allRows) rows = _rows;
        else
        {
            var picked = new List<Row>();
            foreach (DataGridViewRow gr in _grid.Rows)
                if (gr.Tag is Row r) picked.Add(r);
            rows = picked;
        }
        return rows.Where(r => r.Key.Length > 0).Select(ToTextLine).ToList();
    }

    private static DialogueTextLine ToTextLine(Row r) => new()
    {
        Key = r.Key,
        ObjectName = r.ObjectName,
        EventName = r.EventName,
        Condition = r.Condition,
        Flags = r.Flags,
        // Raw, not Original: Original is the one-line display form and has already lost layout codes.
        Original = r.Raw.Length > 0 ? r.Raw : r.Original,
        Override = r.Override,
    };

    /// <summary>Pure calculation for the preview dialog and the self-test: no row or sidecar is modified.</summary>
    private DialogueReplacePreview PreviewReplace(DialogueReplaceRequest request, bool allRows)
    {
        SyncGridEdits();
        return DialogueReplaceEngine.Preview(ReplacementLines(allRows), request);
    }

    /// <summary>
    /// Applies an already previewed request in memory only. One snapshot of the affected keys is pushed for Undo;
    /// Commit (the Save Overrides button) is still the only path that writes the project sidecar.
    /// </summary>
    private int ApplyReplace(DialogueReplaceRequest request, bool allRows)
    {
        var preview = PreviewReplace(request, allRows);
        if (!preview.HasChanges)
        {
            _replaceStatus.Text = "  " + preview.Describe();
            return 0;
        }
        var snapshot = new Dictionary<string, (string Before, string After)>(StringComparer.Ordinal);
        foreach (var m in preview.Matches)
        {
            var row = _rows.FirstOrDefault(r => string.Equals(r.Key, m.Key, StringComparison.Ordinal));
            if (row != null && !snapshot.ContainsKey(m.Key)) snapshot[m.Key] = (row.Override, m.After);
        }
        if (snapshot.Count == 0) return 0;
        _replaceUndo.Push(snapshot);
        int changed = 0;
        foreach (var m in preview.Matches)
        {
            var row = _rows.FirstOrDefault(r => string.Equals(r.Key, m.Key, StringComparison.Ordinal));
            if (row == null) continue;
            row.Override = m.After;
            SetOverrideCell(row);
            changed++;
        }
        _undoReplaceBtn.Enabled = _replaceUndo.Count > 0;
        _replaceStatus.Text = "  " + preview.Describe() + " (in memory only; Undo Replace is available)";
        return changed;
    }

    /// <summary>Rolls back the last batch replace only. Later edits made after the batch are left alone.</summary>
    private void UndoReplace()
    {
        if (_replaceUndo.Count == 0) return;
        // A cell may still be in edit mode: read it first, otherwise Undo would restore a stale model value
        // and the text the user typed after the batch would vanish.
        SyncGridEdits();
        var snapshot = _replaceUndo.Pop();
        int restored = 0, kept = 0;
        foreach (var kv in snapshot)
        {
            var row = _rows.FirstOrDefault(r => string.Equals(r.Key, kv.Key, StringComparison.Ordinal));
            if (row == null) continue;
            // Only undo the text this batch wrote. If the author edited that row afterwards, that newer text wins.
            if (!string.Equals(row.Override, kv.Value.After, StringComparison.Ordinal))
            {
                kept++;
                continue;
            }
            row.Override = kv.Value.Before;
            SetOverrideCell(row);
            restored++;
        }
        _undoReplaceBtn.Enabled = _replaceUndo.Count > 0;
        _replaceStatus.Text = "  Restored " + restored + " row(s) to their text from before the replace (not yet saved)"
                              + (kept > 0 ? "; kept " + kept + " row(s) edited after the replace" : "");
    }

    private void SetOverrideCell(Row row)
    {
        foreach (DataGridViewRow gr in _grid.Rows)
        {
            if (!ReferenceEquals(gr.Tag, row)) continue;
            gr.Cells["override"].Value = row.Override;
            return;
        }
    }

    private bool CanUndoReplace => _replaceUndo.Count > 0;

    /// <summary>Opens the static preview for the selected (or first) row; preview data is a copy, never the row itself.</summary>
    private void PreviewSelected()
    {
        SyncGridEdits();
        // The preview is read-only, so it must not silently apply the draft. Blocking is clearer than showing text
        // that is not what the author just typed into the rewrite box.
        if (_quickEdited && (_quickText.Text ?? "").Trim().Length > 0)
        {
            _replaceStatus.Text = "  Apply or clear the rewrite box first: the preview only shows saved text, not an unapplied draft";
            return;
        }
        var rows = _grid.SelectedRows.Cast<DataGridViewRow>().ToList();
        if (rows.Count == 0 && _grid.Rows.Count > 0) rows.Add(_grid.Rows[0]);
        if (rows.Count == 0 || rows[0].Tag is not Row row)
        {
            _replaceStatus.Text = "  Select a row to preview";
            return;
        }
        string speaker = row.Fc > 0 ? "fc " + row.Fc + (row.Fe >= 0 ? " / fe " + row.Fe : "") : "(unknown)";
        using var dlg = new DialoguePreviewDialog(row.Key, row.ObjectName, row.EventName, speaker,
            row.Condition, row.Flags, row.FaceInfo, row.Face, row.Effective, row.Override.Length > 0);
        dlg.ShowDialog(this);
    }

    // --- test seams for the batch tools ---
    internal DialogueReplacePreview PreviewReplaceForTest(DialogueReplaceRequest request) => PreviewReplace(request, true);
    internal int ApplyReplaceForTest(DialogueReplaceRequest request) => ApplyReplace(request, true);
    internal void UndoReplaceForTest() => UndoReplace();
    internal bool CanUndoReplaceForTest => CanUndoReplace;
    internal string OverrideOfKeyForTest(string key)
        => _rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal))?.Override ?? "";
    internal string FlagsOfRowForTest(int index) => index >= 0 && index < _rows.Count ? _rows[index].Flags : "";
    internal string ConditionOfRowForTest(int index) => index >= 0 && index < _rows.Count ? _rows[index].Condition : "";
    internal DialogueTextLine PreviewDataForTest(int index) => ToTextLine(_rows[index]);

    private void RebuildGrid()
    {
        // The grid is the only place an in-progress edit lives; a rebuild reads the row objects, so the cell
        // values have to go back into the model first or a filter click silently replaces what was just typed.
        SyncGridEdits();
        _grid.Rows.Clear();
        var f = Filter;
        bool onlyNew = _onlyUntranslated.Checked;
        bool onlyRoom = _onlyThisRoom.Checked;
        // Sort by position: in game a localisation team sees "the NPC on the left / in the bottom-right of the room", so scanning x/y from small to large
        // makes the visual order match the screen; entities created dynamically at runtime have no coordinates and come last.
        var ordered = _rows
            .OrderBy(r => float.IsNaN(r.X) ? float.MaxValue : r.X)
            .ThenBy(r => float.IsNaN(r.Y) ? float.MaxValue : r.Y)
            .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
            // Dialogue of the same entity in the same event is ordered by code line number: the sentence order of a cutscene/battle is the assignment order in the code.
            .ThenBy(r => r.EventName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.CodeLine < 0 ? int.MaxValue : r.CodeLine);
        int shown = 0, pending = 0;
        foreach (var r in ordered)
        {
            if (onlyNew && !r.Untranslated) continue;
            if (onlyRoom)
            {
                // Keep only rows whose condition explicitly restricts to this room or that are instances placed in this room;
                // rows without a condition whose object has an instance in this room (X is not NaN) count too — it really does say this line here.
                bool hit = r.RoomIdx >= 0 ? r.RoomIdx == _roomIdx : !float.IsNaN(r.X);
                if (!hit) continue;
            }
            if (f.Length > 0
                && r.ObjectName.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && (r.EventHuman + " " + r.EventName).IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Key.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Original.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Override.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Condition.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Flags.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
            int i = _grid.Rows.Add(r.ObjectName, r.Face, r.Spot, r.RoomTag, r.TransState, r.SameTextText,
                r.EventHuman.Length > 0 ? r.EventHuman : r.EventName,
                r.CodeLine >= 0 ? r.CodeLine.ToString() : "", r.Condition, r.Flags, r.Codes,
                r.Key, r.Original, r.Override);
            _grid.Rows[i].Tag = r;
            if (r.FaceInfo.Length > 0) _grid.Rows[i].Cells["face"].ToolTipText = r.FaceInfo;
            shown++;
            if (r.Untranslated) pending++;
        }
        _count.Text = _rows.Count == 0
            ? ""
            : string.Format("  Showing {0}/{1} rows ({2} untranslated)", shown, _rows.Count, pending);
    }


    /// <summary>Chooses the speaker/face for the selected dialogue: writes \\F<chr>\\E<chr> at the start of the override text.
    /// This changes which face this card uses without touching the vanilla event code.</summary>
    private void PickFace()
    {
        // ApplyFace rebuilds the override text from r.Override, so the cell text has to reach the model first.
        SyncGridEdits();
        var rows = _grid.SelectedRows.Cast<DataGridViewRow>().ToList();
        if (rows.Count == 0 && _grid.Rows.Count > 0) rows.Add(_grid.Rows[0]);
        if (rows.Count == 0) { _issues.Text = "  No editable rows"; _issues.ForeColor = Theme.TextDim; return; }
        if (_faces == null) { _issues.Text = "  Could not parse the face table (obj_face), so faces cannot be changed"; _issues.ForeColor = Theme.Orange; return; }
        var first = rows[0].Tag as Row;
        int curFc = first?.Fc ?? 0;
        int curFe = first?.Fe ?? -1;
        using var dlg = new FacePickerDialog(_faces, _gd, curFc, curFe, curFc > 0 ? _faces.NameOf(curFc) : null);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        int fc = dlg.SelectedFc, fe = dlg.SelectedFe;
        int n = 0;
        foreach (var gr in rows)
        {
            if (gr.Tag is not Row r) continue;
            if (ApplyFace(r, gr, fc, fe)) n++;
        }
        string desc = fc <= 0 ? "No face" : _faces.NameOf(fc) + (fe >= 0 ? " \\E" + FaceMap.ECharForFe(fe) : "");
        _issues.Text = string.Format("  Changed the face of {0} rows to {1}; click Save Overrides to write the config", n, desc);
        _issues.ForeColor = Theme.TextDim;
    }

    /// <summary>Applies (fc, fe) to one row: rebuilds the override text (strips the old control codes, prepends the new ones) and refreshes the face cell.</summary>
    private bool ApplyFace(Row r, DataGridViewRow gr, int fc, int fe)
    {
        if (_faces == null) return false;
        // The base is the override text the user has already written if present, otherwise the vanilla source (keeping layout codes such as & / ^ and stripping \F \E and %).
        string baseText = (r.Override ?? "").Trim().Length > 0 ? r.Override! : r.Raw;
        if (baseText.Length == 0) baseText = r.Original;
        string stripped = FaceCodeRx.Replace(baseText ?? "", "").Replace("%", "");
        string text = (_faces.PrefixOf(fc, fe) + stripped).Trim();
        r.Override = text;
        r.Fc = fc;
        r.Fe = fe;
        r.Face = FaceIcon(fc, fe, out string info);
        r.FaceInfo = info;
        gr.Cells["override"].Value = text;
        if (gr.DataGridView?.Columns.Contains("face") == true)
        {
            gr.Cells["face"].Value = r.Face;
            gr.Cells["face"].ToolTipText = info;
        }
        return true;
    }

    /// <summary>Writes the grid's "override text" back into battles.File.TextOverrides (de-duplicated / removed by key).</summary>
    public bool Commit()
    {
        // A draft sitting in the rewrite box is an edit the user meant to keep: saving has to write it as well.
        FlushQuickDraft();
        var byKey = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var r in _rows) if (r.Key.Length > 0) byKey[r.Key] = r;
        // First collect the edits visible in this pass into the row objects (rows not shown by the filter keep their old values).
        SyncGridEdits();
        var bad = _rows.FirstOrDefault(r => r.Override.Contains('%'));
        if (bad != null)
        {
            _issues.Text = "Override text cannot contain % (vanilla dialogue page break): " + bad.Key;
            return false;
        }
        int changed = 0;
        _battles.File.TextOverrides ??= new List<TextOverrideDef>();
        // Remove all old entries of this room that are "no longer overridden / override cleared", then write the new entries.
        var keep = new List<TextOverrideDef>();
        foreach (var t in _battles.File.TextOverrides)
        {
            if (!string.Equals(t.Room, _roomName, StringComparison.Ordinal)) { keep.Add(t); continue; }
            if (byKey.TryGetValue(t.Key, out var r))
            {
                if (string.IsNullOrWhiteSpace(r.Override)) { changed++; continue; }
            }
            keep.Add(t);
        }
        foreach (var r in _rows)
        {
            // Same normalisation as the rewrite box: an override written straight into the model must not reach the
            // sidecar with real line breaks either.
            var text = NormalizeNewlines(r.Override).Trim();
            r.Override = text;
            if (text.Length == 0) continue;
            if (string.Equals(text, (r.Original ?? "").Trim(), StringComparison.Ordinal)) continue;
            var existing = keep.FirstOrDefault(t => string.Equals(t.Key, r.Key, StringComparison.Ordinal));
            if (existing == null)
            {
                keep.Add(new TextOverrideDef
                {
                    Key = r.Key,
                    Text = text,
                    Room = _roomName,
                    ObjectName = r.ObjectName,
                    EventName = r.EventName,
                    Original = r.Original,
                });
            }
            else
            {
                existing.Text = text;
                existing.Room = _roomName;
                existing.ObjectName = r.ObjectName;
                existing.EventName = r.EventName;
                existing.Original = r.Original;
            }
            changed++;
        }
        _battles.File.TextOverrides = keep;
        // What was just written counts as saved from now on: the close prompt must not ask again.
        ResetBaseline();
        _issues.Text = "";
        _summary.Text = changed > 0
            ? string.Format("  Updated {0} override rows (saving the document writes the sidecar and generates the mod as needed)", changed)
            : "  No changes";
        return true;
    }
}
