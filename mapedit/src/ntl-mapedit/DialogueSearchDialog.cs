using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Reverse-looks up entities by dialogue line — answers "where did this line come from in the game".
///
/// The data source is the lang tables next to each chapter's data.win (lang_zh.json / lang_en.json / lang_ja.json; after a translation pack replaces en, that becomes Chinese).
/// The key name itself carries the provenance, formatted <c>&lt;owner&gt;_slash_&lt;event&gt;_gml_&lt;line&gt;_&lt;subline&gt;[_b]</c>,
/// e.g. <c>obj_npc_toriel_slash_Other_10_gml_2_0</c> = line 2 of object obj_npc_toriel's Other_10 event.
/// So "text → key → object + event + line number" needs no decompilation: tens of thousands of entries take milliseconds, and the dialog is searchable as soon as it opens.
///
/// Double-clicking a result makes EditorForm open an instance of that object in that room and pre-fills the dialogue editor's filter with the object,
/// and the user can edit the "override text" right in the dialog (saved through TextOverrides, without modifying data.win).
/// Limitation: "which rooms contain this object" can only be resolved in the currently open chapter; cross-chapter results give the object name and line number, so switch chapters first.
/// </summary>
public sealed class DialogueSearchDialog : Form
{
    /// <summary>One chapter's lang table.</summary>
    public sealed class ChapterLang
    {
        public int Chapter;
        public string Path = "";
        public IReadOnlyDictionary<string, string> Map = new Dictionary<string, string>();
    }

    /// <summary>One hit: dialogue line + provenance.</summary>
    public sealed class Hit
    {
        public int Chapter;
        public string Key = "";
        public string Text = "";
        public string Owner = "";
        public string Event = "";
        public int Line;
        public int Sub;
        /// <summary>Number of rooms in the current chapter that contain the object; -1 = not the current chapter (cannot resolve).</summary>
        public int RoomCount = -1;

        /// <summary>Runtime spawn point: when the object is not in the room's instance table, "who" creates it and under what condition.</summary>
        public IReadOnlyList<SpawnSite> Spawns = Array.Empty<SpawnSite>();

        /// <summary>Whether this chapter has a dynamic-spawn index; when false, "0 instances" only means it is not placed in a room and does not prove it is a global object.</summary>
        public bool SpawnIndexed;

        public string ChapterText => "ch" + Chapter;

        /// <summary>"Where it appears": static instance count first, then runtime spawn points, and only then "not found".</summary>
        public string RoomText
        {
            get
            {
                if (RoomCount < 0) return "—";
                if (RoomCount > 0) return RoomCount + " instances";
                if (Spawns.Count > 0)
                {
                    var all = Spawns.Select(sp => sp.Where).Where(w => w.Length > 0).Distinct().ToList();
                    var parts = all.Take(2).Select(Short).ToList();
                    if (parts.Count > 0)
                        return "Dynamic ← " + string.Join(" / ", parts) + (all.Count > parts.Count ? " and " + all.Count + " more places" : "");
                }
                return SpawnIndexed ? "0 (created by script)" : "0 (not indexed)";
            }
        }
        private static string Short(string s) => s.Length <= 34 ? s : s.Substring(0, 33) + "…";

        public override string ToString() => ChapterText + " " + Owner + " " + Event + " " + Line + " " + Text;
    }

    /// <summary>lang key → object / event / line / subline. Event names may contain underscores, so after _slash_ it matches greedily up to the last _gml_.</summary>
    private static readonly Regex KeyRx = new(
        @"^(?<owner>.+)_slash_(?<event>.+)_gml_(?<line>\d+)_(?<sub>\d+)(?:_b)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private const int MaxHits = 400;

    private readonly List<ChapterLang> _langs;
    private readonly int _current;
    private readonly Func<string, int> _roomCount;
    private readonly Func<string, IReadOnlyList<SpawnSite>>? _spawnLookup;
    private readonly bool _spawnIndexed;
    private readonly List<Hit> _hits = new();

    private readonly TextBox _search = new();
    private readonly CheckBox _onlyCurrent = new();
    private readonly DataGridView _grid = new();
    private readonly Label _status = new();
    private readonly Label _hint = new();

    /// <summary>The hit the user confirmed; null = cancelled.</summary>
    public Hit? Selected { get; private set; }

    /// <param name="roomCount">Number of rooms in the current chapter that contain the object (-1 means not the current chapter).</param>
    /// <param name="spawnLookup">Runtime spawn points of an object in the current chapter (see <see cref="SpawnIndex"/>); null = no index.</param>
    /// <param name="spawnIndexed">Whether the current chapter has a dynamic-spawn index.</param>
    /// <param name="initialKeyword">Optional text to prefill (the resource workbench passes an object name).</param>
    public DialogueSearchDialog(IReadOnlyList<ChapterLang> langs, int currentChapter, Func<string, int> roomCount,
        Func<string, IReadOnlyList<SpawnSite>>? spawnLookup = null, bool spawnIndexed = false, string? initialKeyword = null)
    {
        _langs = langs?.ToList() ?? new List<ChapterLang>();
        _current = currentChapter;
        _roomCount = roomCount;
        _spawnLookup = spawnLookup;
        _spawnIndexed = spawnIndexed;

        Text = "Search entities by dialogue text (vanilla dialogue lookup)";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1280, 720);
        MinimumSize = new Size(900, 520);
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

        // ── Search row
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.Bg1 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        var ql = new Label { Text = "Text", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(ql, Theme.TextDim);
        _search.Dock = DockStyle.Fill;
        _search.PlaceholderText = "Type a line fragment you saw in the game (Chinese or English both work; lang key fragments also work)…";
        Theme.StyleTextBox(_search);
        _search.TextChanged += (_, _) => RunSearch();
        _onlyCurrent.Text = "Current chapter only";
        _onlyCurrent.AutoSize = true;
        _onlyCurrent.ForeColor = Theme.Text;
        _onlyCurrent.Anchor = AnchorStyles.Left;
        _onlyCurrent.Checked = _current > 0;
        _onlyCurrent.CheckedChanged += (_, _) => RunSearch();
        var clear = new Button { Text = "Clear", Dock = DockStyle.Fill };
        Theme.StyleButton(clear);
        clear.Click += (_, _) => { _search.Text = ""; _search.Focus(); };
        searchRow.Controls.Add(ql, 0, 0);
        searchRow.Controls.Add(_search, 1, 0);
        searchRow.Controls.Add(_onlyCurrent, 2, 0);
        searchRow.Controls.Add(clear, 3, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.Controls.Add(searchRow, 0, root.RowCount);
        root.RowCount++;

        // ── Result table
        BuildGrid();
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_grid, 0, root.RowCount);
        root.RowCount++;

        // ── Bottom
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Bg1, Padding = new Padding(0, 8, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        var info = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Bg1 };
        _status.AutoSize = false;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.ForeColor = Theme.TextDim;
        _hint.AutoSize = false;
        _hint.Dock = DockStyle.Fill;
        _hint.TextAlign = ContentAlignment.MiddleLeft;
        _hint.ForeColor = Theme.TextDim;
        _hint.Text = "Double-click a result to open that room, select the entity and prefill the dialogue filter; Dynamic ← means the room instance table does not contain it: the entity is created at runtime for a branch, and double-clicking jumps to the room where it is created.";
        info.Controls.Add(_status, 0, 0);
        info.Controls.Add(_hint, 0, 1);
        var open = new Button { Text = "Open and locate", Dock = DockStyle.Fill };
        Theme.StyleButton(open, true);
        open.Click += (_, _) => AcceptSelected();
        var close = new Button { Text = "Close", Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
        Theme.StyleButton(close);
        bottom.Controls.Add(info, 0, 0);
        bottom.Controls.Add(open, 1, 0);
        bottom.Controls.Add(close, 2, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.Controls.Add(bottom, 0, root.RowCount);
        root.RowCount++;

        Controls.Add(root);
        AcceptButton = open;
        CancelButton = close;

        _status.Text = LangSummary();
        if (!string.IsNullOrWhiteSpace(initialKeyword))
        {
            // Setting Text fires TextChanged -> RunSearch, so the caller's context (e.g. an object name)
            // turns into a result list immediately instead of waiting for the user to retype it.
            _search.Text = initialKeyword;
            _search.SelectionStart = _search.TextLength;
            _search.SelectionLength = 0;
        }
        _search.Focus();
    }

    private string LangSummary()
    {
        if (_langs.Count == 0) return "  No lang table found for any chapter (lang/lang_zh.json / lang_en.json) — cannot look up by text.";
        var parts = _langs.Select(l => "ch" + l.Chapter + " " + l.Map.Count + " entries").ToList();
        return "  Text source: " + string.Join(" / ", parts) + (_current > 0 ? " (current chapter ch" + _current + ")" : "");
    }

    private void BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Theme.Bg1;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EditMode = DataGridViewEditMode.EditProgrammatically;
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
        _grid.Columns.Add(TextCol("chapter", "Chapter", 60));
        _grid.Columns.Add(TextCol("text", "Text", 520));
        _grid.Columns.Add(TextCol("owner", "Object (entity)", 240));
        _grid.Columns.Add(TextCol("ev", "Event", 130));
        _grid.Columns.Add(TextCol("line", "Line", 56));
        _grid.Columns.Add(TextCol("rooms", "Where it appears (incl. trigger conditions)", 340));
        _grid.Columns.Add(TextCol("key", "lang key", 330));
        // Double-click takes the clicked row directly (CurrentRow would open the previous row because selection/current-cell updates arrive in a different order).
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[0];
            AcceptSelected();
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            if (_grid.Rows[e.RowIndex].Tag is not Hit h) return;
            if (h.Chapter == _current) e.CellStyle.ForeColor = Theme.Text;
        };
    }

    private static DataGridViewTextBoxColumn TextCol(string name, string header, int width) => new()
    {
        Name = name,
        HeaderText = header,
        Width = width,
        ReadOnly = true,
        SortMode = DataGridViewColumnSortMode.NotSortable,
    };

    private void RunSearch()
    {
        var q = (_search.Text ?? "").Trim();
        _hits.Clear();
        _grid.Rows.Clear();
        if (q.Length == 0)
        {
            _status.Text = LangSummary();
            return;
        }
        if (_langs.Count == 0) return;

        var scope = _onlyCurrent.Checked ? _langs.Where(l => l.Chapter == _current).ToList() : _langs;
        bool hitLimit = false;
        foreach (var lang in scope)
        {
            foreach (var kv in lang.Map)
            {
                if (kv.Value.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && kv.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var h = Parse(kv.Key, kv.Value, lang.Chapter);
                if (h == null) continue;
                _hits.Add(h);
                if (_hits.Count >= MaxHits) { hitLimit = true; break; }
            }
            if (hitLimit) break;
        }

        // Order: current chapter first → shorter lines first (a short hit is usually the one the user wants) → stable sort by object name.
        _hits.Sort((a, b) =>
        {
            int ca = a.Chapter == _current ? 0 : 1, cb = b.Chapter == _current ? 0 : 1;
            if (ca != cb) return ca - cb;
            if (a.Chapter != b.Chapter) return a.Chapter - b.Chapter;
            int ta = a.Text.Length, tb = b.Text.Length;
            if (ta != tb) return ta - tb;
            return string.CompareOrdinal(a.Owner, b.Owner);
        });

        foreach (var h in _hits)
        {
            if (h.RoomCount < 0 && h.Chapter == _current) h.RoomCount = _roomCount(h.Owner);
            h.SpawnIndexed = _spawnIndexed && h.Chapter == _current;
            if (h.SpawnIndexed && _spawnLookup != null) h.Spawns = _spawnLookup(h.Owner);
            int i = _grid.Rows.Add(h.ChapterText, OneLine(h.Text), h.Owner, h.Event, h.Line.ToString(), h.RoomText, h.Key);
            _grid.Rows[i].Tag = h;
        }
        _status.Text = "  " + _hits.Count + " matches" + (hitLimit ? " (limit reached: " + MaxHits + ", narrow the keywords)" : "") + " · double-click to open";
    }

    /// <summary>Flattens a line containing newlines/control codes to one line for the table (renders by the vanilla typewriter rules first, then collapses whitespace).</summary>
    private static string OneLine(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = VanillaText.Render(s).Replace("\r", " ").Replace("\n", " ");
        t = Regex.Replace(t, @"[ \t]{2,}", " ");
        return t.Trim();
    }

    private static Hit? Parse(string key, string text, int chapter)
    {
        var m = KeyRx.Match(key);
        if (m.Success)
        {
            return new Hit
            {
                Chapter = chapter,
                Key = key,
                Text = text ?? "",
                Owner = m.Groups["owner"].Value,
                Event = m.Groups["event"].Value,
                Line = int.TryParse(m.Groups["line"].Value, out var ln) ? ln : 0,
                Sub = int.TryParse(m.Groups["sub"].Value, out var sb) ? sb : 0,
            };
        }
        // A few keys do not follow the _slash_ rule (e.g. scr_text's numbered keys): they can still be found by text, with the owner shown as the key itself.
        return new Hit { Chapter = chapter, Key = key, Text = text ?? "", Owner = key, Event = "", Line = 0, Sub = 0 };
    }

    private void AcceptSelected()
    {
        if (_grid.CurrentRow?.Tag is not Hit h)
        {
            _status.Text = "  Select a result first";
            return;
        }
        Selected = h;
        DialogResult = DialogResult.OK;
        Close();
    }
}
