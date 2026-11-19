using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 打开原版 data 时直接改写原版对话文本：列出当前房间里所有「能定位到 lang key」的原版对话行，
/// 只改右侧「覆盖文本」列；保存进 sidecar 的 TextOverrides，生成 mod 时由 ntl_set_lang_string 覆盖，
/// 不改 data.win、不需要重打包。
/// </summary>
public sealed class VanillaDialogueEditDialog : Form
{
    private sealed class Row
    {
        public string ObjectName = "";
        public string EventName = "";
        /// <summary>事件的人话名（「玩家按交互键时」），只用于显示与筛选；EventName 仍是引擎原名。</summary>
        public string EventHuman = "";
        public string Condition = "";
        public string Key = "";
        public string Original = "";
        /// <summary>原版文本原文（含 \F/\E/&/% 等控制码），改头像时要在它的基础上重拼控制码。</summary>
        public string Raw = "";
        public string Override = "";
        /// <summary>这句话所属实例的坐标（运行时动态创建的实体是 NaN）。</summary>
        public float X = float.NaN;
        public float Y = float.NaN;
        /// <summary>非空 = 这个实体不在房间实例表里，而是运行时由该对象（或脚本）创建。</summary>
        public string Dynamic = "";
        /// <summary>true = 文本看起来还没被翻译（汉化组要改的就是这些）。</summary>
        public bool Untranslated;
        /// <summary>本章 lang 表里与这句原文完全相同的 key 数量（含自己）。&gt;1 说明同一个词/句在别处也出现，
        /// 但它们各自是独立 key，可以各译各的——只有同一个 key 被多处引用时才必须统一。</summary>
        public int SameText;
        /// <summary>条件里的房间里限定（<c>room == N</c> 解析出的名字）；空 = 这句不受房间限制。</summary>
        public string RoomTag = "";
        /// <summary>上面那个 N；-1 = 无房间条件。</summary>
        public int RoomIdx = -1;
        /// <summary>这句在事件代码里的行号（-1 = 未知）：同一段剧情/战斗的对白在代码里连续赋值，
        /// 按它排序 + 看上下文面板就知道这句的前后是什么。</summary>
        public int CodeLine = -1;
        /// <summary>说话人编号（原文 \F 控制码 → global.fc；0 = 不说话，没有头像）。</summary>
        public int Fc;
        /// <summary>表情编号（原文 \E 控制码 → global.fe）。</summary>
        public int Fe;
        /// <summary>按 obj_face 的规则算出来的头像（data.win 里的真 sprite；解析不到为 null）。</summary>
        public Image? Face;
        /// <summary>头像来自哪个 sprite（提示用）。</summary>
        public string FaceInfo = "";

        /// <summary>「在房间哪个位置」——汉化组只知道位置，靠这一列把台词和画面上的 NPC 对上。</summary>
        public string Spot => float.IsNaN(X) || float.IsNaN(Y)
            ? (Dynamic.Length > 0 ? "动态 ← " + Dynamic : "—")
            : "(" + X.ToString("0") + ", " + Y.ToString("0") + ")";

        public string TransState => Untranslated ? "待译" : "已译";

        public string SameTextText => SameText > 1 ? SameText + " 处" : "";
    }

    private readonly BattleProject _battles;
    private readonly string _roomName;
    private readonly List<Row> _rows = new();
    private readonly DataGridView _grid = new();
    private readonly TextBox _filter = new();
    private readonly CheckBox _onlyUntranslated = new();
    private readonly CheckBox _onlyThisRoom = new();
    /// <summary>当前房间的资源索引（条件是 room == N 时用它比对）。</summary>
    private int _roomIdx = -1;
    private readonly TextBox _quickText = new();
    /// <summary>上下文预览：选中某行时显示同一段对话（同对象同事件）里它前后几句。</summary>
    private readonly TextBox _context = new();
    private readonly Label _issues = new();
    private readonly Label _summary = new();
    private readonly Label _count = new();
    private readonly Action<string, float, float>? _locate;
    /// <summary>本章 lang 表：原文 → 出现次数。用来提示「同一句话在别处还有几处」（各自独立 key）。</summary>
    private readonly Dictionary<string, int> _textCount = new(StringComparer.Ordinal);
    /// <summary>用来从 data.win 取头像 sprite 帧（为空则不显示头像）。</summary>
    private readonly GameData? _gd;
    private readonly int _chapter;
    /// <summary>obj_face 解析出来的 fc/fe → sprite 表。</summary>
    private FaceMap? _faces;
    private readonly Dictionary<(int Sprite, int Sub), Image?> _faceIcons = new();
    /// <summary>\F<chr> / \E<chr> 控制码：改头像时要先把旧的剥掉，否则会互相覆盖。</summary>
    private static readonly System.Text.RegularExpressions.Regex FaceCodeRx =
        new(@"\\[FE].", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <param name="vanilla">原版代码/文本解析器。</param>
    /// <param name="room">当前房间：默认只列这个房间里能定位到 lang key 的对白。</param>
    /// <param name="battles">侧车配置（覆盖文本写这里）。</param>
    /// <param name="focus">预填筛选词（对象名/key/原文都行）。</param>
    /// <param name="extraObjects">房间外的对象（例如运行时才创建的分支实体）：也把它们能定位到 key 的对白列进来，
    /// 否则「按台词反查」找到的台词在这个房间里看不到、也改不了。</param>
    /// <param name="locate">双击一行时回调（对象名, x, y）：让主窗口在画布上选中那个实例，
    /// 这样「只在游戏里见过这个 NPC 站在哪」的人能立刻把台词和画面上的实体对上。</param>
    /// <param name="gd">用来从 data.win 取头像 sprite；为空则不显示头像列。</param>
    /// <param name="chapter">当前章节号：obj_face 里有 global.chapter 分支，求值要用。</param>
    public VanillaDialogueEditDialog(VanillaCode vanilla, UndertaleRoom room, BattleProject battles, string? focus = null,
        IReadOnlyList<UndertaleGameObject>? extraObjects = null, Action<string, float, float>? locate = null,
        GameData? gd = null, int chapter = 0)
    {
        _battles = battles;
        _locate = locate;
        _gd = gd;
        _chapter = chapter;
        _roomName = GameData.Name(room.Name);
        // 「同一个词在别处还有几处」：按本章 lang 表的原文统计（每个出现位置是独立 key）。
        if (vanilla.LangMap is { } langMap)
        {
            foreach (var kv in langMap)
            {
                var t = kv.Value;
                if (string.IsNullOrEmpty(t)) continue;
                _textCount[t] = _textCount.TryGetValue(t, out var n) ? n + 1 : 1;
            }
        }
        Text = "编辑原版对话文本 —— " + _roomName;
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
        var fl = new Label { Text = "筛选", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        Theme.StyleLabel(fl, Theme.TextDim);
        _filter.Dock = DockStyle.Fill;
        _filter.PlaceholderText = "按对象 / key / 原文过滤…";
        Theme.StyleTextBox(_filter);
        _filter.TextChanged += (_, _) => RebuildGrid();
        _onlyUntranslated.Text = "只看待翻译";
        _onlyUntranslated.Dock = DockStyle.Fill;
        _onlyUntranslated.ForeColor = Theme.Text;
        _onlyUntranslated.BackColor = Theme.Bg1;
        _onlyUntranslated.TextAlign = ContentAlignment.MiddleLeft;
        _onlyUntranslated.CheckedChanged += (_, _) => RebuildGrid();
        _onlyThisRoom.Text = "只看本房间";
        _onlyThisRoom.Dock = DockStyle.Fill;
        _onlyThisRoom.ForeColor = Theme.Text;
        _onlyThisRoom.BackColor = Theme.Bg1;
        _onlyThisRoom.TextAlign = ContentAlignment.MiddleLeft;
        _onlyThisRoom.CheckedChanged += (_, _) => RebuildGrid();
        var roomTip = new ToolTip();
        roomTip.SetToolTip(_onlyThisRoom, "只显示这句台词在本房间会说的话：条件里写了 room == 本房间，或者它就是这个房间里摆的实例。");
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

        // 上下文：一段剧情/一场战斗的对白在代码里是连续赋值的，单看一行不知道前后说了什么，
        // 翻译最容易翻错语境。这里把「同对象同事件」的前后几句按代码行号排出来，▶ 标当前行。
        var contextPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Bg1 };
        contextPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var contextTitle = new Label
        {
            Text = "上下文（同一段对话 / 战斗里，这句前面和后面接的是什么）",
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
        _context.PlaceholderText = "选中一行，这里显示同一段对话里它前后各几句（▶ = 你选中的那句）。";
        contextPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        contextPanel.Controls.Add(_context, 0, 1);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        root.Controls.Add(contextPanel, 0, root.RowCount);
        root.RowCount++;

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Height = 46,
            BackColor = Theme.Bg1,
            Padding = new Padding(0, 8, 8, 0),
        };
        var quickLabel = new Label { Text = "选中行改写为", AutoSize = true, Margin = new Padding(4, 8, 6, 0) };
        Theme.StyleLabel(quickLabel, Theme.TextDim);
        _quickText.Width = 300;
        _quickText.Height = 26;
        _quickText.PlaceholderText = "输入新文本（留空=不改），再点「应用到选中行」";
        Theme.StyleTextBox(_quickText);
        var applySel = new Button { Text = "应用到选中行", Width = 108, Height = 28 };
        Theme.StyleButton(applySel);
        applySel.Click += (_, _) =>
        {
            var text = _quickText.Text ?? "";
            var rows = _grid.SelectedRows.Cast<DataGridViewRow>().ToList();
            if (rows.Count == 0 && _grid.Rows.Count > 0) rows.Add(_grid.Rows[0]);
            foreach (var r in rows)
            {
                if (r.Tag is Row row) row.Override = text;
                r.Cells["override"].Value = text;
            }
            _issues.Text = rows.Count > 0
                ? string.Format("  已把 {0} 行改写为「{1}」（保存覆盖后才写入配置）", rows.Count, text)
                : "  没有可应用的行";
            _issues.ForeColor = Theme.TextDim;
        };
        var save = new Button { Text = "保存覆盖", Width = 100, Height = 28 };
        var clearSel = new Button { Text = "清除选中", Width = 92, Height = 28 };
        var close = new Button { Text = "取消", Width = 78, Height = 28, DialogResult = DialogResult.Cancel };
        Theme.StyleButton(save, true);
        Theme.StyleButton(clearSel);
        Theme.StyleButton(close);
        var faceBtn = new Button { Text = "改头像…", Width = 96, Height = 28 };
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
        save.Click += (_, _) => { if (Commit()) DialogResult = DialogResult.OK; };
        clearSel.Click += (_, _) =>
        {
            foreach (DataGridViewRow r in _grid.SelectedRows)
            {
                if (r.Tag is Row row) r.Cells["override"].Value = "";
            }
        };

        Scan(vanilla, room, extraObjects);
        RebuildGrid();
        // 「按台词反查」跳进来时预填筛选（对象名/key/原文都行）：直接落到那个实体上，不用自己再翻。
        if (!string.IsNullOrWhiteSpace(focus))
        {
            _filter.Text = focus.Trim();
            if (_grid.Rows.Count == 0)
            {
                _filter.Text = "";
                _issues.Text = "  没有在这个房间里匹配到「" + focus.Trim() + "」，已显示全部对话";
            }
            else
            {
                _grid.ClearSelection();
                _grid.Rows[0].Selected = true;
                _grid.CurrentCell = _grid.Rows[0].Cells[0];
            }
        }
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
        // 用带 legacy 的遍历：旧格式房间的实例平铺在 room.GameObjects 里，只走图层会一条都扫不到。
        foreach (var (_, inst) in RoomEdit.AllInstancesWithLegacy(room))
        {
            var obj = inst.ObjectDefinition;
            if (obj == null) continue;
            AddLines(vanilla, vanilla.ScanObject(obj, idx, inst.X, inst.Y, quick: true), seen, ref _roomLines);
            if (_rows.Count > 5000) break;
        }
        // 房间外的对象（运行时动态创建的分支实体）：坐标未知，用 NaN 让行级条件判为「未知」而不是「不可达」。
        if (extraObjects != null)
        {
            EditorForm.DLog("scan extras=" + extraObjects.Count);
            foreach (var obj in extraObjects)
            {
                if (obj == null) continue;
                int before = _extraLines;
                // extras 是「明确要看」的对象（例如按台词反查命中的动态实体），对白可能在 Step/Draw 里，
                // 所以这里必须全量扫描；quick=true 会跳过 Step_*，实测 obj_town_mid_teacup 的对白在 Step_0，被跳过就一条都拿不到。
                var info = vanilla.ScanObject(obj, idx, float.NaN, float.NaN, quick: false);
                AddLines(vanilla, info, seen, ref _extraLines, "运行时创建");
                EditorForm.DLog("scan extra " + info.ObjectName + " events=" + info.Events.Count
                    + " added=" + (_extraLines - before) + " keyed=" + info.DialogueLineCount);
                if (_rows.Count > 5000) break;
            }
        }
        string extra = _extraLines > 0 ? "（其中 " + _extraLines + " 条来自运行时创建的实体）" : "";
        _summary.Text = _rows.Count > 0
            ? string.Format("  「位置」= 这句话由房间里哪个坐标的实例说出；「条件限定房间」= 代码里 room == N 指定的场景（空=不限场景）。同原文很多行时勾「只看本房间」{0}", extra)
            : "  当前房间没有扫描到可改写的原版对话行（有些文本是运行期拼的，没有 lang key）";
    }

    /// <summary>条件里的 <c>room == N</c>：N 就是房间资源索引（GML 的 room 变量），换成房间名才认得出场景。</summary>
    private static readonly Regex RoomCondRx = new(
        @"\broom\s*==\s*(\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>从行级条件里解析出 <c>room == N</c> 的房间资源索引；没有房间限定时返回 -1。</summary>
    internal static int RoomConstraintOf(string? condition)
    {
        if (string.IsNullOrEmpty(condition)) return -1;
        var m = RoomCondRx.Match(condition);
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : -1;
    }

    /// <summary>按 (fc, fe) 取 data.win 里的头像缩略图；没有头像或解析不到返回 null。</summary>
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

    /// <summary>把头像帧等比缩放到 size×size 的方框里居中（表格里一列只有几十像素）。</summary>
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
            // ch5 起说话人不在文本里，而是 c_speaker / c_facenext 命令流指定的；
            // 这里按命令顺序把「每条 msg 的说话人/表情」抽出来，按 key 配对。
            Dictionary<string, MsgFace>? script = null;
            if (_faces != null && ev.Code != null)
            {
                try { script = FaceScript.Parse(vanilla.Decompile(ev.Code) ?? ""); }
                catch (Exception ex) { script = null; EditorForm.DLog("face script failed " + ev.Friendly + ": " + ex.Message); }
            }
            // fc/fe 在原版是全局状态、跨句延续；静态解析看不到事件入口，
            // 所以每个事件从「无头像」起算——本事件内设置的 \F/\E 仍然正确生效。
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
                _quickText.Text = r.Override;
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
        _grid.Columns.Add(TextCol("objectName", "对象", 170, true));
        _grid.Columns.Add(FaceCol());
        _grid.Columns.Add(TextCol("spot", "位置（房间里在哪）", 130, true));
        _grid.Columns.Add(TextCol("roomTag", "条件限定房间", 150, true));
        _grid.Columns.Add(TextCol("trans", "翻译", 52, true));
        _grid.Columns.Add(TextCol("sameText", "同原文", 64, true));
        _grid.Columns.Add(TextCol("eventName", "事件", 110, true));
        _grid.Columns.Add(TextCol("codeLine", "行", 44, true));
        _grid.Columns.Add(TextCol("condition", "条件", 160, true));
        _grid.Columns.Add(TextCol("key", "lang key", 280, true));
        _grid.Columns.Add(TextCol("original", "原版文本", 300, true));
        _grid.Columns.Add(TextCol("override", "覆盖文本（可编辑；清空=不改）", 300, false));
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            if (_grid.Rows[e.RowIndex].Tag is not Row r) return;
            if (_locate == null) return;
            if (float.IsNaN(r.X) || float.IsNaN(r.Y))
            {
                _issues.Text = "  这条来自运行时创建的实体，房间画布上没有它的静态实例（看「位置」列的创建者）";
                _issues.ForeColor = Theme.TextDim;
                return;
            }
            _locate(r.ObjectName, r.X, r.Y);
            _issues.Text = string.Format("  已在画布上选中 {0} {1}", r.ObjectName, r.Spot);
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
                // 本房间的行高亮：一眼看出「这句就是我现在站的场景里说的」。
                e.CellStyle.ForeColor = r.RoomIdx == _roomIdx ? Theme.Green : Theme.TextDim;
            }
        };
    }

    /// <summary>头像列：从 data.win 的 obj_face 规则还原（\F 说话人 + \E 表情）。</summary>
    private static DataGridViewImageColumn FaceCol() => new()
    {
        Name = "face",
        HeaderText = "头像",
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

    /// <summary>选出「同一段对话」：同对象 + 同事件，按代码行号排；▶ 标出当前行。</summary>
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
        for (int k = Math.Max(0, i - 2); k <= Math.Min(seq.Count - 1, i + 4); k++)
        {
            var x = seq[k];
            sb.Append(k == i ? "▶ " : "   ");
            sb.Append(x.Original.Length > 0 ? x.Original : x.Key);
            sb.Append("\r\n");
        }
        _context.Text = sb.ToString();
    }

    private void RebuildGrid()
    {
        _grid.Rows.Clear();
        var f = Filter;
        bool onlyNew = _onlyUntranslated.Checked;
        bool onlyRoom = _onlyThisRoom.Checked;
        // 按位置排序：汉化组在游戏里看到的是「房间左边/右下角那个 NPC」，按 x/y 从小到大扫，
        // 视觉顺序和画面对得上；运行时动态创建的实体没有坐标，排在最后。
        var ordered = _rows
            .OrderBy(r => float.IsNaN(r.X) ? float.MaxValue : r.X)
            .ThenBy(r => float.IsNaN(r.Y) ? float.MaxValue : r.Y)
            .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
            // 同一个实体、同一个事件里的对白按代码行号排：一段剧情/战斗的句子次序就是代码里的赋值次序。
            .ThenBy(r => r.EventName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.CodeLine < 0 ? int.MaxValue : r.CodeLine);
        int shown = 0, pending = 0;
        foreach (var r in ordered)
        {
            if (onlyNew && !r.Untranslated) continue;
            if (onlyRoom)
            {
                // 只在「条件明确限定本房间」或「就是本房间摆的实例」时保留；
                // 无条件但对象在本房间有实例的（X 不是 NaN）也算——它在本房间确实会说这句。
                bool hit = r.RoomIdx >= 0 ? r.RoomIdx == _roomIdx : !float.IsNaN(r.X);
                if (!hit) continue;
            }
            if (f.Length > 0
                && r.ObjectName.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && (r.EventHuman + " " + r.EventName).IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Key.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Original.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0
                && r.Override.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
            int i = _grid.Rows.Add(r.ObjectName, r.Face, r.Spot, r.RoomTag, r.TransState, r.SameTextText,
                r.EventHuman.Length > 0 ? r.EventHuman : r.EventName,
                r.CodeLine >= 0 ? r.CodeLine.ToString() : "", r.Condition, r.Key, r.Original, r.Override);
            _grid.Rows[i].Tag = r;
            if (r.FaceInfo.Length > 0) _grid.Rows[i].Cells["face"].ToolTipText = r.FaceInfo;
            shown++;
            if (r.Untranslated) pending++;
        }
        _count.Text = _rows.Count == 0
            ? ""
            : string.Format("  显示 {0}/{1} 条（其中待译 {2} 条）", shown, _rows.Count, pending);
    }


    /// <summary>给选中的对白挑说话人/表情：把 \\F<chr>\\E<chr> 写进覆盖文本开头。
    /// 这样改的是「这张卡片用哪个头像」，不动原版事件代码。</summary>
    private void PickFace()
    {
        var rows = _grid.SelectedRows.Cast<DataGridViewRow>().ToList();
        if (rows.Count == 0 && _grid.Rows.Count > 0) rows.Add(_grid.Rows[0]);
        if (rows.Count == 0) { _issues.Text = "  没有可改的行"; _issues.ForeColor = Theme.TextDim; return; }
        if (_faces == null) { _issues.Text = "  没有解析到头像表（obj_face），改不了头像"; _issues.ForeColor = Theme.Orange; return; }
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
        string desc = fc <= 0 ? "不显示头像" : _faces.NameOf(fc) + (fe >= 0 ? " \\E" + FaceMap.ECharForFe(fe) : "");
        _issues.Text = string.Format("  已把 {0} 行的头像改成 {1}；点「保存覆盖」才写入配置", n, desc);
        _issues.ForeColor = Theme.TextDim;
    }

    /// <summary>把 (fc, fe) 落到一行上：重拼覆盖文本（剥掉旧控制码、前置新控制码）并刷新头像格。</summary>
    private bool ApplyFace(Row r, DataGridViewRow gr, int fc, int fe)
    {
        if (_faces == null) return false;
        // 底本优先用用户已经写好的覆盖文本；否则用原版原文（保留 & / ^ 这些排版码，剥掉 \F \E 与 %）。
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

    /// <summary>把表格里的「覆盖文本」写回 battles.File.TextOverrides（按 key 去重/删除）。</summary>
    public bool Commit()
    {
        var byKey = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var r in _rows) if (r.Key.Length > 0) byKey[r.Key] = r;
        // 先把本次可见的编辑结果收集到行对象（过滤时没显示的行保持原值）。
        foreach (DataGridViewRow gr in _grid.Rows)
        {
            if (gr.Tag is not Row row) continue;
            var v = gr.Cells["override"].Value;
            row.Override = v == null ? "" : v.ToString() ?? "";
        }
        var bad = _rows.FirstOrDefault(r => r.Override.Contains('%'));
        if (bad != null)
        {
            _issues.Text = "覆盖文本不能包含 %（原版对话分页符）: " + bad.Key;
            return false;
        }
        int changed = 0;
        _battles.File.TextOverrides ??= new List<TextOverrideDef>();
        // 删掉本房间所有「不再覆盖/覆盖清空」的旧条目，再写入新条目。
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
            var text = (r.Override ?? "").Trim();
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
        _issues.Text = "";
        _summary.Text = changed > 0
            ? string.Format("  已更新 {0} 条覆盖（保存文档时会写 sidecar 并按需生成 mod）", changed)
            : "  没有改动";
        return true;
    }
}
