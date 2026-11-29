using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Read-only: the "vanilla barrage info" contained in this data.win.
/// The semantics of barrage type come from the target chapter's obj_dbulletcontroller (same number, different shape per chapter),
/// so this decompiles the controller object's events directly and lists the vanilla barrage assets (sprites) for reference when editing a type.
/// </summary>
public sealed class VanillaBarrageDialog : Form
{
    private readonly GameData _gd;
    private VanillaCode? _vc;

    private readonly ComboBox _objCombo = new();
    private readonly ListBox _eventList = new();
    private readonly TextBox _codeBox = new();
    private readonly Label _summary = new();

    private readonly ListBox _spriteList = new();
    private readonly PictureBox _preview = new();
    private readonly Label _spriteInfo = new();
    private readonly List<UndertaleSprite> _sprites = new();

    public VanillaBarrageDialog(GameData gd)
    {
        _gd = gd;
        Text = "原版弹幕信息（只读） — " + Path.GetFileName(gd.SourcePath);
        Size = new Size(1080, 720);
        MinimumSize = new Size(860, 560);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        MinimizeBox = false;

        var head = new Label
        {
            Dock = DockStyle.Top,
            Height = 52,
            Padding = new Padding(10, 6, 10, 4),
            ForeColor = Theme.TextDim,
            Text = "弹幕 type = 目标章节原版 obj_dbulletcontroller 的模板编号（同号在不同章节形状不同）。\r\n"
                 + "下面是从当前 data.win 反编译出来的控制器代码与弹幕素材：编 type 前先看它们，别凭记忆猜。",
        };

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
        tabs.TabPages.Add(BuildControllerTab());
        tabs.TabPages.Add(BuildSpriteTab());
        Controls.Add(tabs);
        Controls.Add(head);

        LoadObjects();
        LoadSprites();
    }

    private TabPage BuildControllerTab()
    {
        var tab = new TabPage("控制器代码（obj_dbulletcontroller）") { BackColor = Theme.Bg0, ForeColor = Theme.Text };
        var top = new Panel { Dock = DockStyle.Top, Height = 56, Padding = new Padding(8, 6, 8, 4) };
        var lbl = new Label { Text = "对象", Dock = DockStyle.Left, Width = 44, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextDim };
        _objCombo.Dock = DockStyle.Left;
        _objCombo.Width = 300;
        _objCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _objCombo.BackColor = Theme.Bg1;
        _objCombo.ForeColor = Theme.Text;
        _objCombo.SelectedIndexChanged += (s, e) => LoadEvents();
        top.Controls.Add(_objCombo);
        top.Controls.Add(lbl);
        _summary.Dock = DockStyle.Top;
        _summary.Height = 26;
        _summary.Padding = new Padding(10, 2, 10, 2);
        _summary.ForeColor = Theme.TextDim;

        StyleList(_eventList);
        _eventList.Dock = DockStyle.Top;
        _eventList.Height = 150;
        _eventList.SelectedIndexChanged += (s, e) => ShowCode();

        _codeBox.Dock = DockStyle.Fill;
        _codeBox.Multiline = true;
        _codeBox.ReadOnly = true;
        _codeBox.ScrollBars = ScrollBars.Both;
        _codeBox.WordWrap = false;
        _codeBox.BackColor = Theme.Bg1;
        _codeBox.ForeColor = Theme.Text;
        _codeBox.Font = Theme.Mono(9f);

        var evLabel = new Label { Text = "事件（点一个看反编译代码；Create 里就是 type 模板表）", Dock = DockStyle.Top, Height = 22, ForeColor = Theme.TextDim };
        tab.Controls.Add(_codeBox);
        tab.Controls.Add(_eventList);
        tab.Controls.Add(evLabel);
        tab.Controls.Add(_summary);
        tab.Controls.Add(top);
        return tab;
    }

    private TabPage BuildSpriteTab()
    {
        var tab = new TabPage("原版弹幕素材") { BackColor = Theme.Bg0, ForeColor = Theme.Text };
        StyleList(_spriteList);
        _spriteList.Dock = DockStyle.Left;
        _spriteList.Width = 380;
        _spriteList.SelectedIndexChanged += (s, e) => ShowSprite();

        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        _preview.Dock = DockStyle.Top;
        _preview.Height = 300;
        _preview.BackColor = Theme.Bg1;
        _preview.SizeMode = PictureBoxSizeMode.Zoom;
        _preview.BorderStyle = BorderStyle.FixedSingle;
        _spriteInfo.Dock = DockStyle.Fill;
        _spriteInfo.ForeColor = Theme.Text;
        _spriteInfo.Padding = new Padding(0, 8, 0, 0);
        right.Controls.Add(_spriteInfo);
        right.Controls.Add(_preview);
        tab.Controls.Add(right);
        tab.Controls.Add(_spriteList);
        return tab;
    }

    private void LoadObjects()
    {
        var objs = _gd.GameObjects
            .Select(o => GameData.Name(o.Name))
            .Where(n => n.Length > 0 &&
                        (n.Contains("bullet", StringComparison.OrdinalIgnoreCase) ||
                         n.Contains("danmaku", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // the controller comes first (selected by default)
        objs = objs.OrderBy(n => n.Equals("obj_dbulletcontroller", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        _objCombo.Items.Clear();
        foreach (var n in objs) _objCombo.Items.Add(n);
        if (_objCombo.Items.Count > 0) _objCombo.SelectedIndex = 0;
        else _summary.Text = "这个 data.win 里没有名字带 bullet / danmaku 的对象。";
    }

    private void LoadEvents()
    {
        _eventList.Items.Clear();
        _codeBox.Text = "";
        if (_objCombo.SelectedItem is not string objName) return;
        var obj = _gd.GameObjects.FirstOrDefault(o => GameData.Name(o.Name) == objName);
        if (obj == null) return;
        _summary.Text = $"对象 {objName}：事件按 GameMaker 继承规则合并（父对象的事件也算）。";
        try
        {
            _vc ??= new VanillaCode(_gd.Data, _gd.SourcePath);
            var info = _vc.ScanObject(obj, 0, 0, 0, quick: false);
            foreach (var ev in info.Events)
            {
                string label = $"{ev.Name}  ({ev.Friendly})  {(ev.Inherited ? "继承自 " + ev.OwnerObject : ev.Chars + " 字符")}";
                _eventList.Items.Add(new EventRow(label, ev));
            }
            if (_eventList.Items.Count > 0) _eventList.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            _summary.Text = "反编译失败：" + ex.Message;
        }
    }

    private sealed record EventRow(string Label, VanillaEventInfo Ev)
    {
        public override string ToString() => Label;
    }

    private void ShowCode()
    {
        if (_eventList.SelectedItem is not EventRow row) return;
        if (_vc == null) return;
        try
        {
            _codeBox.Text = _vc.Decompile(row.Ev.Code) ?? "（这个事件没有可反编译的代码）";
        }
        catch (Exception ex)
        {
            _codeBox.Text = "反编译失败：" + ex.Message;
        }
    }

    private void LoadSprites()
    {
        _sprites.Clear();
        _spriteList.Items.Clear();
        foreach (var spr in _gd.Sprites)
        {
            string n = GameData.Name(spr.Name);
            if (n.Length == 0) continue;
            if (!n.Contains("bullet", StringComparison.OrdinalIgnoreCase) &&
                !n.Contains("dbullet", StringComparison.OrdinalIgnoreCase) &&
                !n.Contains("danmaku", StringComparison.OrdinalIgnoreCase)) continue;
            _sprites.Add(spr);
        }
        foreach (var s in _sprites)
        {
            _spriteList.Items.Add($"{GameData.Name(s.Name)}   {s.Width}×{s.Height}   {s.Textures?.Count ?? 0} 帧");
        }
        if (_spriteList.Items.Count > 0) _spriteList.SelectedIndex = 0;
        else _spriteInfo.Text = "这个 data.win 里没有名字带 bullet / danmaku 的精灵。";
    }

    private void ShowSprite()
    {
        int i = _spriteList.SelectedIndex;
        if (i < 0 || i >= _sprites.Count) return;
        var spr = _sprites[i];
        try
        {
            _preview.Image?.Dispose();
            _preview.Image = _gd.Frame(spr, 0);
        }
        catch { }
        _spriteInfo.Text = $"{GameData.Name(spr.Name)}\r\n尺寸 {spr.Width}×{spr.Height}，共 {spr.Textures?.Count ?? 0} 帧。\r\n"
                         + "这只是素材预览：type 编号映射到哪个弹幕形状由控制器的 Create / Step 代码决定（见上一页）。";
    }

    private static void StyleList(ListBox list)
    {
        list.BackColor = Theme.Bg1;
        list.ForeColor = Theme.Text;
        list.Font = Theme.UI(9f);
        list.IntegralHeight = false;
        list.BorderStyle = BorderStyle.None;
    }
}
