using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// P1-10 options dialog for exporting a room image. It suggests a saveable path by default and Browse… can change it;
/// "Include grid and guides" is off by default — grid lines and guide dashed boxes are editing scaffolding, the export should be clean output.
/// Layer visibility is not toggled here: that is content, always decided by RoomRender from the canvas's current state.
/// </summary>
public sealed class ExportImageDialog : Form
{
    private readonly TextBox _path = new();
    private readonly CheckBox _guides = new();
    private readonly Button _browse = new();
    private readonly Button _ok = new();
    private readonly Button _cancel = new();

    /// <summary>Final save path (typed by the user or chosen via Browse).</summary>
    public string FilePath => _path.Text.Trim();

    /// <summary>Whether to draw the grid/guides into the image (default false).</summary>
    public bool IncludeGuides => _guides.Checked;

    public ExportImageDialog(string initialDirectory, string fileName)
    {
        Text = "Export Room Image";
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

        var caption = new Label { Text = "Save to:" };
        caption.SetBounds(16, 19, 60, 20);
        Theme.StyleLabel(caption);

        _path.SetBounds(80, 17, 336, 24);
        _path.Text = full;
        Theme.StyleTextBox(_path);

        _browse.Text = "Browse…";
        _browse.SetBounds(424, 16, 80, 26);
        Theme.StyleButton(_browse);
        _browse.Click += (s, e) => Browse();

        _guides.Text = "Include grid and guide markers (clean image is exported by default)";
        _guides.SetBounds(80, 52, 424, 24);
        _guides.BackColor = Theme.Bg1;
        _guides.ForeColor = Theme.Text;
        _guides.Checked = false;

        var hint = new Label
        {
            Text = "Layer visibility always follows the current canvas state: layers you hid will not appear in the image.\r\n" +
                   "Grid lines and the dashed boxes of guide objects are editing scaffolding; they are drawn into the image only when the option above is checked.",
        };
        hint.SetBounds(80, 82, 424, 44);
        Theme.StyleLabel(hint, Theme.TextDim);

        _ok.Text = "Export";
        _ok.SetBounds(338, 164, 78, 28);
        Theme.StyleButton(_ok, true);
        _ok.DialogResult = DialogResult.OK;
        _ok.Click += (s, e) => ValidateTarget();

        _cancel.Text = "Cancel";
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

    /// <summary>Validates the path when Export is clicked; on failure it resets DialogResult to None and keeps the dialog open.</summary>
    private void ValidateTarget()
    {
        string target = FilePath;
        if (target.Length == 0)
        {
            MessageBox.Show(this, "Please enter a save path.", "Export Room Image", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
            return;
        }
        try
        {
            string full = Path.GetFullPath(target);
            if (Path.GetDirectoryName(full) is not { Length: > 0 })
            {
                MessageBox.Show(this, "The save path has no directory.", "Export Room Image", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            // A typed path may lack an extension; the PNG encoder does not care but users do when finding the file, so adding it is easier.
            if (Path.GetExtension(full).Length == 0)
            {
                full += ".png";
                _path.Text = full;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Invalid save path:\n" + ex.Message, "Export Room Image", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }

    private void Browse()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Export Room Image",
            Filter = "PNG Image|*.png",
            DefaultExt = "png",
            AddExtension = true,
            FileName = Path.GetFileName(FilePath),
        };
        try { dlg.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(FilePath)); } catch { }
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _path.Text = dlg.FileName;
    }
}
