using System.Drawing.Drawing2D;
using System.Globalization;

namespace NtlMapEdit;

/// <summary>
/// Face picker: selects the "speaker + expression" for a dialogue line and generates the vanilla control-code prefix (\F&lt;chr&gt;\E&lt;chr&gt;),
/// which the caller prepends to the override text. All data comes from data.win: the speaker table from scr_speaker, the expression table from obj_face.
/// </summary>
public sealed class FacePickerDialog : Form
{
    private readonly FaceMap? _faces;
    private readonly GameData? _gd;
    private readonly Dictionary<(int Sprite, int Sub), Image?> _cache = new();

    private ListBox _speakers = null!;
    private ListBox _exprs = null!;
    private PictureBox _preview = null!;
    private Label _caption = null!;
    private Button _noneBtn = null!;
    private ListView _layers = null!;
    private Button _changeLayerBtn = null!;
    private Button _revertLayerBtn = null!;
    private Label _layerHint = null!;
    private FaceOverrides? _ov;
    /// <summary>The (sprite index, sub) behind each layer-list row; sub=-1 means the whole sprite.</summary>
    private readonly List<(int Sprite, int Sub)> _layerRows = new();
    private int _fc;
    private int _fe = -1;
    /// <summary>The fc behind each speaker-list row (the list is sorted by name, so FcList indices cannot be used directly).</summary>
    private readonly List<int> _shownFc = new();

    /// <summary>Selected global.fc; 0 means no portrait.</summary>
    public int SelectedFc => _fc;
    /// <summary>Selected global.fe; -1 means speaker only, without an expression.</summary>
    public int SelectedFe => _fe;

    public FacePickerDialog(FaceMap? faces, GameData? gd, int fc, int fe, string? speakerHint)
    {
        _faces = faces;
        _gd = gd;
        _fc = fc;
        _fe = fe;

        Text = "改头像 —— 说话人与表情";
        Size = new Size(740, 660);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        Theme.HideConsole();
        Theme.EnableDarkTitleBar(this);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 52,
            Padding = new Padding(12, 10, 12, 0),
            Text = "选说话人和表情，确定后会在这一行的覆盖文本开头插入 \\F<说话人>\\E<表情> 控制码。\n"
                 + "（ch1–ch4 是文本里自带的控制码；ch5 由 c_speaker / c_facenext 注入，覆盖文本里的控制码会盖住它。）",
        };
        Theme.StyleLabel(hint, Theme.TextDim);

        var leftHead = new Label { Text = "说话人", Dock = DockStyle.Top, Height = 22, Padding = new Padding(12, 4, 0, 0) };
        Theme.StyleLabel(leftHead, Theme.Text);
        _speakers = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        _speakers.BackColor = Theme.Bg1;
        _speakers.ForeColor = Theme.Text;
        _speakers.SelectedIndexChanged += (_, _) => OnSpeakerChanged();

        var leftPanel = new Panel { Dock = DockStyle.Left, Width = 250, Padding = new Padding(12, 0, 6, 0) };
        leftPanel.Controls.Add(_speakers);
        leftPanel.Controls.Add(leftHead);

        var rightHead = new Label { Text = "表情", Dock = DockStyle.Top, Height = 22, Padding = new Padding(6, 4, 0, 0) };
        Theme.StyleLabel(rightHead, Theme.Text);
        _exprs = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        _exprs.BackColor = Theme.Bg1;
        _exprs.ForeColor = Theme.Text;
        _exprs.SelectedIndexChanged += (_, _) => OnExprChanged();

        _preview = new PictureBox
        {
            Dock = DockStyle.Bottom,
            Height = 112,
            SizeMode = PictureBoxSizeMode.CenterImage,
            BackColor = Theme.Bg1,
        };
        _caption = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        Theme.StyleLabel(_caption, Theme.TextDim);

        var rightPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 0, 12, 0) };
        rightPanel.Controls.Add(_preview);
        rightPanel.Controls.Add(_caption);
        rightPanel.Controls.Add(_exprs);
        rightPanel.Controls.Add(rightHead);

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 52,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 10, 12, 0),
            BackColor = Theme.Bg1,
        };
        var ok = new Button { Text = "确定", Width = 92, Height = 30, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Width = 92, Height = 30, DialogResult = DialogResult.Cancel };
        _noneBtn = new Button { Text = "不显示头像", Width = 108, Height = 30 };
        Theme.StyleButton(ok, true);
        Theme.StyleButton(cancel);
        Theme.StyleButton(_noneBtn);
        _noneBtn.Click += (_, _) =>
        {
            _fc = 0;
            _fe = -1;
            DialogResult = DialogResult.OK;
        };
        bottom.Controls.Add(ok);
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(_noneBtn);

        var layersPanel = new Panel { Dock = DockStyle.Bottom, Height = 186, Padding = new Padding(12, 4, 12, 8) };

        var layersHead = new Label { Text = "这一说话人的头像图层（可逐层换成自己的图）", Dock = DockStyle.Top, Height = 22 };
        Theme.StyleLabel(layersHead, Theme.Text);

        _layerHint = new Label { Dock = DockStyle.Bottom, Height = 34, Text = "" };
        Theme.StyleLabel(_layerHint, Theme.TextDim);

        _layers = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Bg1,
            ForeColor = Theme.Text,
        };
        _layers.Columns.Add("层", 70);
        _layers.Columns.Add("sprite", 250);
        _layers.Columns.Add("现在用的是", 320);
        _layers.SelectedIndexChanged += (_, _) => UpdateLayerButtons();
        _layers.DoubleClick += (_, _) => ChangeLayerImage();

        var layerBtns = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 38,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 6, 0, 0),
        };
        _changeLayerBtn = new Button { Text = "换图…", Width = 96, Height = 28 };
        _revertLayerBtn = new Button { Text = "还原这层", Width = 100, Height = 28 };
        Theme.StyleButton(_changeLayerBtn, true);
        Theme.StyleButton(_revertLayerBtn);
        _changeLayerBtn.Click += (_, _) => ChangeLayerImage();
        _revertLayerBtn.Click += (_, _) => RevertLayer();
        layerBtns.Controls.Add(_changeLayerBtn);
        layerBtns.Controls.Add(_revertLayerBtn);

        layersPanel.Controls.Add(_layers);
        layersPanel.Controls.Add(layerBtns);
        layersPanel.Controls.Add(_layerHint);
        layersPanel.Controls.Add(layersHead);

        Controls.Add(rightPanel);
        Controls.Add(leftPanel);
        Controls.Add(bottom);
        Controls.Add(layersPanel);
        Controls.Add(hint);
        AcceptButton = ok;
        CancelButton = cancel;

        FillSpeakers(speakerHint);
        _ov = FaceOverrides.ForGame(_gd?.SourcePath);
        FillLayers();
    }

    private void FillSpeakers(string? speakerHint)
    {
        _speakers.Items.Clear();
        _shownFc.Clear();
        var shown = new List<(string Name, int Fc)>();
        foreach (int fc in _faces?.FcList() ?? (IReadOnlyList<int>)Array.Empty<int>())
        {
            string nm = _faces?.NameOf(fc) ?? "";
            if (nm.Length == 0) nm = "#" + fc.ToString(CultureInfo.InvariantCulture);
            shown.Add((nm, fc));
        }
        shown.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        int want = -1;
        foreach (var (nm, fc) in shown)
        {
            char fch = FaceMap.FCharForFc(fc);
            string fdesc = fch == '0' ? "fc " + fc.ToString(CultureInfo.InvariantCulture)
                                       : "\\F" + fch + "  (fc " + fc.ToString(CultureInfo.InvariantCulture) + ")";
            _speakers.Items.Add(nm.PadRight(12) + fdesc);
            _shownFc.Add(fc);
            if (fc == _fc) want = _speakers.Items.Count - 1;
        }
        if (want < 0 && !string.IsNullOrWhiteSpace(speakerHint))
        {
            int idx = shown.FindIndex(s => string.Equals(s.Name, speakerHint.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) want = idx;
        }
        if (_speakers.Items.Count == 0)
        {
            _caption.Text = _faces == null ? "没有解析到头像表（obj_face）" : "这个章节没有可用的头像";
            return;
        }
        _speakers.SelectedIndex = want >= 0 ? want : 0;
    }

    private int FcAt(int index)
    {
        return index >= 0 && index < _shownFc.Count ? _shownFc[index] : 0;
    }

    private void OnSpeakerChanged()
    {
        _fc = FcAt(_speakers.SelectedIndex);
        FillExprs();
    }

    private void FillExprs()
    {
        _exprs.Items.Clear();
        var exprs = _faces?.ExpressionsOf(_fc) ?? (IReadOnlyList<int>)Array.Empty<int>();
        int want = -1;
        foreach (int fe in exprs)
        {
            _exprs.Items.Add("\\E" + FaceMap.ECharForFe(fe) + "    (fe " + fe.ToString(CultureInfo.InvariantCulture) + ")");
            if (fe == _fe) want = _exprs.Items.Count - 1;
        }
        if (_exprs.Items.Count > 0)
        {
            _exprs.SelectedIndex = want >= 0 ? want : 0;
        }
        else
        {
            _fe = -1;
            UpdatePreview();
        }
    }

    private void OnExprChanged()
    {
        var exprs = _faces?.ExpressionsOf(_fc) ?? (IReadOnlyList<int>)Array.Empty<int>();
        _fe = _exprs.SelectedIndex >= 0 && _exprs.SelectedIndex < exprs.Count ? exprs[_exprs.SelectedIndex] : -1;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        _preview.Image = FaceImage(_fc, _fe);
        if (_layers != null) FillLayers();
        string nm = _faces?.NameOf(_fc) ?? "";
        if (nm.Length == 0) nm = "#" + _fc.ToString(CultureInfo.InvariantCulture);
        _caption.Text = _fc <= 0
            ? "（不显示头像）"
            : nm + (_fe >= 0 ? "   \\E" + FaceMap.ECharForFe(_fe) : "");
    }

    /// <summary>Gets the portrait image for an (fc, fe) from data.win; returns null if unavailable.</summary>
    public Image? FaceImage(int fc, int fe)
    {
        if (_gd == null || _faces == null || fc <= 0) return null;
        var slot = _faces.Resolve(fc, fe);
        if (slot == null) return null;
        var (spr, sub) = slot.Value;
        if (_cache.TryGetValue((spr, sub), out var cached)) return cached;
        Image? img = null;
        try
        {
            if (spr >= 0 && spr < _gd.Data.Sprites.Count)
            {
                var bmp = _gd.Frame(_gd.Data.Sprites[spr], sub);
                if (bmp != null) img = Shrink(bmp, 96);
            }
        }
        catch
        {
            img = null;
        }
        _cache[(spr, sub)] = img;
        return img;
    }

    private static Image Shrink(Bitmap src, int size)
    {
        if (src.Width <= 0 || src.Height <= 0) return src;
        double scale = Math.Min((double)size / src.Width, (double)size / src.Height);
        int w = Math.Max(1, (int)Math.Round(src.Width * scale));
        int h = Math.Max(1, (int)Math.Round(src.Height * scale));
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.Clear(Color.Transparent);
        g.DrawImage(src, new Rectangle((size - w) / 2, (size - h) / 2, w, h));
        return bmp;
    }
    // ---------------- Layers (per-layer replacement) ----------------

    /// <summary>
    /// Lists every sprite used when drawing this speaker's portrait: the main face (the current expression's frame) + the
    /// additional layers obj_face draws (e.g. Toriel's body spr_face_tbody). Replacement granularity is sprite + frame.
    /// </summary>
    private void FillLayers()
    {
        _layers.Items.Clear();
        _layerRows.Clear();
        if (_faces == null || _fc <= 0)
        {
            _layerHint.Text = "先在上面选一个说话人。";
            UpdateLayerButtons();
            return;
        }

        var slot = _faces.Resolve(_fc, _fe >= 0 ? _fe : 0);
        if (slot != null)
        {
            var (spr, sub) = slot.Value;
            AddLayerRow("主脸", spr, sub);
        }
        var extraLayers = _faces.LayersOf(_fc);
        EditorForm.DLog("filllayers fc=" + _fc.ToString(CultureInfo.InvariantCulture)
            + " fe=" + _fe.ToString(CultureInfo.InvariantCulture)
            + " slot=" + (slot == null ? "null" : slot.Value.Sprite.ToString(CultureInfo.InvariantCulture) + "#" + slot.Value.Sub.ToString(CultureInfo.InvariantCulture))
            + " layers=[" + string.Join(",", extraLayers) + "]");
        foreach (int spr in extraLayers)
        {
            if (slot != null && spr == slot.Value.Sprite) continue;
            AddLayerRow("附加", spr, -1);
        }

        if (_layers.Items.Count > 0) _layers.Items[0].Selected = true;
        _layerHint.Text = _ov == null
            ? "找不到章节 data.win，无法定位 Neutraled\\faces\\index.json。"
            : "换图后重新启动游戏生效（不用重新部署）。文件放在 " + _ov.Dir;
        UpdateLayerButtons();
    }

    private void AddLayerRow(string kind, int sprite, int sub)
    {
        string nm = SpriteName(sprite);
        string custom = _ov?.FileOf(nm, sub) ?? "";
        string state = custom.Length > 0 ? "已换 → " + custom : "原版";
        var it = new ListViewItem(kind);
        it.SubItems.Add(nm);
        it.SubItems.Add(sub >= 0 ? state + "（第 " + sub + " 帧）" : state);
        it.ForeColor = custom.Length > 0 ? Theme.Green : Theme.Text;
        _layers.Items.Add(it);
        _layerRows.Add((sprite, sub));
    }

    private string SpriteName(int idx)
    {
        try
        {
            if (_gd == null || idx < 0 || idx >= _gd.Data.Sprites.Count) return "#" + idx.ToString(CultureInfo.InvariantCulture);
            var nm = _gd.Data.Sprites[idx]?.Name;
            if (nm == null) return "#" + idx.ToString(CultureInfo.InvariantCulture);
            var s = GameData.Name(nm);
            return s.Length > 0 ? s : "#" + idx.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return "#" + idx.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void UpdateLayerButtons()
    {
        bool has = _layers.SelectedIndices.Count > 0 && _layers.SelectedIndices[0] < _layerRows.Count;
        _changeLayerBtn.Enabled = has && _ov != null;
        bool custom = false;
        if (has)
        {
            var (spr, sub) = _layerRows[_layers.SelectedIndices[0]];
            custom = _ov?.IsCustom(SpriteName(spr), sub) == true;
        }
        _revertLayerBtn.Enabled = custom;
    }

    private void ChangeLayerImage()
    {
        if (_ov == null || _layers.SelectedIndices.Count == 0) return;
        int i = _layers.SelectedIndices[0];
        if (i >= _layerRows.Count) return;
        var (spr, sub) = _layerRows[i];
        string nm = SpriteName(spr);

        using var dlg = new OpenFileDialog
        {
            Title = "选一张 PNG 当 " + nm + " 的头像图",
            Filter = "图片 (*.png)|*.png|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string saved = _ov.Import(nm, sub, dlg.FileName);
            _layerHint.Text = "已换：" + nm + " → " + saved + "。重新启动游戏生效（不用重新部署）。";
            FillLayers();
            SelectRow(i);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "换图失败：" + ex.Message, "改头像", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RevertLayer()
    {
        if (_ov == null || _layers.SelectedIndices.Count == 0) return;
        int i = _layers.SelectedIndices[0];
        if (i >= _layerRows.Count) return;
        var (spr, sub) = _layerRows[i];
        string nm = SpriteName(spr);
        try
        {
            _ov.Remove(nm, sub);
            _ov.Save();
            _layerHint.Text = "已还原 " + nm + "（PNG 文件仍留在 faces 目录，只是不再登记）。";
            FillLayers();
            SelectRow(i);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "还原失败：" + ex.Message, "改头像", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SelectRow(int index)
    {
        if (index >= 0 && index < _layers.Items.Count)
        {
            _layers.Items[index].Selected = true;
            _layers.Items[index].Focused = true;
        }
    }
}

