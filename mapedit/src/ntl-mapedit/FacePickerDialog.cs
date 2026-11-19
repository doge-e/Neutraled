using System.Drawing.Drawing2D;
using System.Globalization;

namespace NtlMapEdit;

/// <summary>
/// 头像选择器：把某一行对白的「说话人 + 表情」挑出来，生成原版控制码前缀（\F&lt;chr&gt;\E&lt;chr&gt;），
/// 由调用方拼进覆盖文本。数据全部来自 data.win：说话人表来自 scr_speaker，表情表来自 obj_face。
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
    private int _fc;
    private int _fe = -1;
    /// <summary>说话人列表每一行对应的 fc（列表按名字排序，不能拿 FcList 的索引去对）。</summary>
    private readonly List<int> _shownFc = new();

    /// <summary>选中的 global.fc；0 表示不显示头像。</summary>
    public int SelectedFc => _fc;
    /// <summary>选中的 global.fe；-1 表示只给说话人不指定表情。</summary>
    public int SelectedFe => _fe;

    public FacePickerDialog(FaceMap? faces, GameData? gd, int fc, int fe, string? speakerHint)
    {
        _faces = faces;
        _gd = gd;
        _fc = fc;
        _fe = fe;

        Text = "改头像 —— 说话人与表情";
        Size = new Size(620, 460);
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

        Controls.Add(rightPanel);
        Controls.Add(leftPanel);
        Controls.Add(bottom);
        Controls.Add(hint);
        AcceptButton = ok;
        CancelButton = cancel;

        FillSpeakers(speakerHint);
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
        string nm = _faces?.NameOf(_fc) ?? "";
        if (nm.Length == 0) nm = "#" + _fc.ToString(CultureInfo.InvariantCulture);
        _caption.Text = _fc <= 0
            ? "（不显示头像）"
            : nm + (_fe >= 0 ? "   \\E" + FaceMap.ECharForFe(_fe) : "");
    }

    /// <summary>从 data.win 取某个 (fc, fe) 的头像图；取不到返回 null。</summary>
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
}
