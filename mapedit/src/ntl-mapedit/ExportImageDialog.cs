using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// P1-10 导出房间图片的选项对话框。默认给出一个可保存的路径，也能「浏览…」换地方；
/// 「包含网格与辅助标记」默认不勾 —— 网格线/辅助虚线框是编辑时看的脚手架，导出图应是干净产出物。
/// 图层显隐不在这里开关：那属于内容，始终按画布当前状态由 RoomRender 决定。
/// </summary>
public sealed class ExportImageDialog : Form
{
    private readonly TextBox _path = new();
    private readonly CheckBox _guides = new();
    private readonly Button _browse = new();
    private readonly Button _ok = new();
    private readonly Button _cancel = new();

    /// <summary>最终保存路径（用户可能手输或浏览选择）。</summary>
    public string FilePath => _path.Text.Trim();

    /// <summary>是否把网格/辅助标记画进图片（默认 false）。</summary>
    public bool IncludeGuides => _guides.Checked;

    public ExportImageDialog(string initialDirectory, string fileName)
    {
        Text = "导出房间图片";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(524, 212);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);

        string dir = string.IsNullOrWhiteSpace(initialDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : initialDirectory;
        string name = string.IsNullOrWhiteSpace(fileName) ? "room.png" : fileName;
        string full;
        try { full = Path.Combine(dir, name); } catch { full = name; }

        var caption = new Label { Text = "保存到：" };
        caption.SetBounds(16, 19, 60, 20);
        Theme.StyleLabel(caption);

        _path.SetBounds(80, 17, 336, 24);
        _path.Text = full;
        Theme.StyleTextBox(_path);

        _browse.Text = "浏览…";
        _browse.SetBounds(424, 16, 80, 26);
        Theme.StyleButton(_browse);
        _browse.Click += (s, e) => Browse();

        _guides.Text = "包含网格与辅助标记（默认只导出干净图片）";
        _guides.SetBounds(80, 52, 424, 24);
        _guides.BackColor = Theme.Bg1;
        _guides.ForeColor = Theme.Text;
        _guides.Checked = false;

        var hint = new Label
        {
            Text = "图层显隐始终按当前画布状态：被你隐藏的图层不会出现在图片里。\r\n" +
                   "网格线与辅助对象的虚线框是编辑时的脚手架，只有勾上上面那项才会画进图片。",
        };
        hint.SetBounds(80, 82, 424, 44);
        Theme.StyleLabel(hint, Theme.TextDim);

        _ok.Text = "导出";
        _ok.SetBounds(338, 164, 78, 28);
        Theme.StyleButton(_ok, true);
        _ok.DialogResult = DialogResult.OK;
        _ok.Click += (s, e) => ValidateTarget();

        _cancel.Text = "取消";
        _cancel.SetBounds(426, 164, 78, 28);
        Theme.StyleButton(_cancel);
        _cancel.DialogResult = DialogResult.Cancel;

        AcceptButton = _ok;
        CancelButton = _cancel;
        Controls.AddRange(new Control[] { caption, _path, _browse, _guides, hint, _ok, _cancel });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
        _path.Select(0, _path.Text.Length);
        _path.Focus();
    }

    /// <summary>点「导出」时校验路径；不合格就把 DialogResult 设回 None，对话框不关闭。</summary>
    private void ValidateTarget()
    {
        string target = FilePath;
        if (target.Length == 0)
        {
            MessageBox.Show(this, "请填写保存路径。", "导出房间图片", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
            return;
        }
        try
        {
            string full = Path.GetFullPath(target);
            if (Path.GetDirectoryName(full) is not { Length: > 0 })
            {
                MessageBox.Show(this, "保存路径缺少目录。", "导出房间图片", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            // 手输路径可能没带扩展名；PNG 编码器不认扩展名，但用户找文件时认，补上更省事。
            if (Path.GetExtension(full).Length == 0)
            {
                full += ".png";
                _path.Text = full;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存路径不合法：\n" + ex.Message, "导出房间图片", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }

    private void Browse()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "导出房间图片",
            Filter = "PNG 图片|*.png",
            DefaultExt = "png",
            AddExtension = true,
            FileName = Path.GetFileName(FilePath),
        };
        try { dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(FilePath)); } catch { }
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _path.Text = dlg.FileName;
    }
}
