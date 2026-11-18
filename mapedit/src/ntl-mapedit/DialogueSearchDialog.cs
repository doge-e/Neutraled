using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 按台词反查实体 —— 回答「游戏里这句话是从哪来的」。
///
/// 数据源是各章节 data.win 同目录的 lang 表（lang_zh.json / lang_en.json / lang_ja.json，汉化包替换 en 后即中文）。
/// 键名本身就是溯源信息，格式 <c>&lt;owner&gt;_slash_&lt;事件&gt;_gml_&lt;行&gt;_&lt;子行&gt;[_b]</c>，
/// 例如 <c>obj_npc_toriel_slash_Other_10_gml_2_0</c> = 对象 obj_npc_toriel 的 Other_10 事件第 2 行。
/// 因此「文本 → 键 → 对象 + 事件 + 行号」不需要反编译：几万条也是毫秒级，打开对话框即可搜。
///
/// 双击结果由 EditorForm 打开那个房间里放置了该对象的实例，并把对话编辑器预填筛选到该对象，
/// 用户在对话框里直接改「覆盖文本」即可（保存走 TextOverrides，不改 data.win）。
/// 局限：只在当前打开的章节里能反查到「哪些房间有这个对象」；跨章节结果给对象名与行号，需先切章节。
/// </summary>
public sealed class DialogueSearchDialog : Form
{
    /// <summary>一个章节的 lang 表。</summary>
    public sealed class ChapterLang
    {
        public int Chapter;
        public string Path = "";
        public IReadOnlyDictionary<string, string> Map = new Dictionary<string, string>();
    }

    /// <summary>一条命中：台词 + 出处。</summary>
    public sealed class Hit
    {
        public int Chapter;
        public string Key = "";
        public string Text = "";
        public string Owner = "";
        public string Event = "";
        public int Line;
        public int Sub;
        /// <summary>当前章节内放置了该对象的房间数；-1 = 不是当前章节（查不到）。</summary>
        public int RoomCount = -1;

        /// <summary>运行时创建点：房间实例表里没有这个对象时，是「谁」在什么条件下把它创建出来的。</summary>
        public IReadOnlyList<SpawnSite> Spawns = Array.Empty<SpawnSite>();

        /// <summary>本章是否有动态创建索引；false 时「0 个实例」只能说明没摆进房间，不能断言是全局对象。</summary>
        public bool SpawnIndexed;

        public string ChapterText => "ch" + Chapter;

        /// <summary>「出现在哪」：静态实例数优先，其次运行时创建点，最后才是「查不到」。</summary>
        public string RoomText
        {
            get
            {
                if (RoomCount < 0) return "—";
                if (RoomCount > 0) return RoomCount + " 个实例";
                if (Spawns.Count > 0)
                {
                    var all = Spawns.Select(sp => sp.Where).Where(w => w.Length > 0).Distinct().ToList();
                    var parts = all.Take(2).Select(Short).ToList();
                    if (parts.Count > 0)
                        return "动态 ← " + string.Join(" / ", parts) + (all.Count > parts.Count ? " 等 " + all.Count + " 处" : "");
                }
                return SpawnIndexed ? "0（脚本创建）" : "0（未索引）";
            }
        }
        private static string Short(string s) => s.Length <= 34 ? s : s.Substring(0, 33) + "…";

        public override string ToString() => ChapterText + " " + Owner + " " + Event + " " + Line + " " + Text;
    }

    /// <summary>lang 键 → 对象 / 事件 / 行 / 子行。事件名里允许下划线，所以 _slash_ 之后用贪婪匹配到最后一个 _gml_。</summary>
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

    /// <summary>用户确认的那条；null = 取消。</summary>
    public Hit? Selected { get; private set; }

    /// <param name="roomCount">当前章节里放置某对象的房间数（-1 表示不是当前章节）。</param>
    /// <param name="spawnLookup">当前章节里某对象的运行时创建点（见 <see cref="SpawnIndex"/>）；null = 没有索引。</param>
    /// <param name="spawnIndexed">当前章节是否已建动态创建索引。</param>
    public DialogueSearchDialog(IReadOnlyList<ChapterLang> langs, int currentChapter, Func<string, int> roomCount,
        Func<string, IReadOnlyList<SpawnSite>>? spawnLookup = null, bool spawnIndexed = false)
    {
        _langs = langs?.ToList() ?? new List<ChapterLang>();
        _current = currentChapter;
        _roomCount = roomCount;
        _spawnLookup = spawnLookup;
        _spawnIndexed = spawnIndexed;

        Text = "按台词搜索实体（原版对话反查）";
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

        // ── 搜索行
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.Bg1 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        var ql = new Label { Text = "台词", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(ql, Theme.TextDim);
        _search.Dock = DockStyle.Fill;
        _search.PlaceholderText = "输入游戏里看到的台词片段（中文/英文都行，也接受 lang key 片段）…";
        Theme.StyleTextBox(_search);
        _search.TextChanged += (_, _) => RunSearch();
        _onlyCurrent.Text = "只搜当前章节";
        _onlyCurrent.AutoSize = true;
        _onlyCurrent.ForeColor = Theme.Text;
        _onlyCurrent.Anchor = AnchorStyles.Left;
        _onlyCurrent.Checked = _current > 0;
        _onlyCurrent.CheckedChanged += (_, _) => RunSearch();
        var clear = new Button { Text = "清空", Dock = DockStyle.Fill };
        Theme.StyleButton(clear);
        clear.Click += (_, _) => { _search.Text = ""; _search.Focus(); };
        searchRow.Controls.Add(ql, 0, 0);
        searchRow.Controls.Add(_search, 1, 0);
        searchRow.Controls.Add(_onlyCurrent, 2, 0);
        searchRow.Controls.Add(clear, 3, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.Controls.Add(searchRow, 0, root.RowCount);
        root.RowCount++;

        // ── 结果表
        BuildGrid();
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_grid, 0, root.RowCount);
        root.RowCount++;

        // ── 底部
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
        _hint.Text = "双击结果 = 打开那个房间、定位到该实体并预填对话筛选；「动态 ←」表示房间实例表里没有它，是运行时创建的分支专属实体，双击会跳到创建者所在房间。";
        info.Controls.Add(_status, 0, 0);
        info.Controls.Add(_hint, 0, 1);
        var open = new Button { Text = "打开并定位", Dock = DockStyle.Fill };
        Theme.StyleButton(open, true);
        open.Click += (_, _) => AcceptSelected();
        var close = new Button { Text = "关闭", Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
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
        _search.Focus();
    }

    private string LangSummary()
    {
        if (_langs.Count == 0) return "  没有找到任何章节的 lang 表（lang/lang_zh.json / lang_en.json）—— 无法按文本反查。";
        var parts = _langs.Select(l => "ch" + l.Chapter + " " + l.Map.Count + " 条").ToList();
        return "  文本来源: " + string.Join(" / ", parts) + (_current > 0 ? "（当前章节 ch" + _current + "）" : "");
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
        _grid.Columns.Add(TextCol("chapter", "章节", 60));
        _grid.Columns.Add(TextCol("text", "台词", 520));
        _grid.Columns.Add(TextCol("owner", "对象（实体）", 240));
        _grid.Columns.Add(TextCol("ev", "事件", 130));
        _grid.Columns.Add(TextCol("line", "行", 56));
        _grid.Columns.Add(TextCol("rooms", "出现位置（含触发条件）", 340));
        _grid.Columns.Add(TextCol("key", "lang key", 330));
        // 双击直接取被点的那一行（用 CurrentRow 会因选中/当前格的更新时序打开上一行）。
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

        // 排序：当前章节优先 → 台词短的优先（短句命中通常正是用户要找的那句）→ 按对象名稳定排序。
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
        _status.Text = "  " + _hits.Count + " 条命中" + (hitLimit ? "（已达上限 " + MaxHits + "，请缩小关键词）" : "") + " · 双击打开";
    }

    /// <summary>把带换行/控制符的台词压成一行给表格显示（先按原版打字机规则渲染，再压空白）。</summary>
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
        // 少数键不符合 _slash_ 规则（例如 scr_text 的编号键）：仍允许按文本搜到，只标出 owner = 键本身。
        return new Hit { Chapter = chapter, Key = key, Text = text ?? "", Owner = key, Event = "", Line = 0, Sub = 0 };
    }

    private void AcceptSelected()
    {
        if (_grid.CurrentRow?.Tag is not Hit h)
        {
            _status.Text = "  先选中一条结果";
            return;
        }
        Selected = h;
        DialogResult = DialogResult.OK;
        Close();
    }
}
