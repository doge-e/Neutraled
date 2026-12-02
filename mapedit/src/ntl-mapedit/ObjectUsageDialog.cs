using System.Drawing;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Task 23: read-only list of the rooms that place an object ("where did I use this object?").
/// Double-click, Enter or "Go to room" jumps to the room and selects its first instance there.
/// </summary>
public sealed class ObjectUsageDialog : Form
{
    private readonly ListView _list = new();

    /// <summary>The row the user picked, or null when the dialog was cancelled.</summary>
    public ObjectUse? Chosen { get; private set; }

    public ObjectUsageDialog(string objectName, IReadOnlyList<ObjectUse> uses)
    {
        // The object name is already shown in the head label above; keeping the title a fixed format string lets it
        // go through the translation table like the rest of the dialog.
        Text = string.Format(MerLang.T("Rooms using this object ({0})"), uses.Count);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 420);
        MinimumSize = new Size(420, 260);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;

        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 42,
            Padding = new Padding(10, 8, 10, 0),
            ForeColor = Theme.TextDim,
            Text = "Read-only: rooms that place this object, in data order. Double-click a row (or press Go to room) to open that room and select its first instance.",
        };
        var head = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Padding = new Padding(12, 2, 10, 0),
            ForeColor = Theme.Text,
            Text = objectName,
        };

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.BackColor = Theme.Bg2;
        _list.ForeColor = Theme.Text;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.Columns.Add("Room", 260);
        _list.Columns.Add("Instances", 80, HorizontalAlignment.Right);
        _list.Columns.Add("First instance", 120, HorizontalAlignment.Right);
        foreach (var u in uses)
        {
            var item = new ListViewItem(u.RoomName) { Tag = u };
            item.SubItems.Add(u.Count.ToString());
            item.SubItems.Add(u.X.ToString("0") + ", " + u.Y.ToString("0"));
            _list.Items.Add(item);
        }
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        _list.DoubleClick += (_, _) => Accept();

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 48,
            Padding = new Padding(10, 10, 10, 0),
            BackColor = Theme.Bg1,
        };
        var close = new Button { Text = "Close", Width = 96, Height = 28, DialogResult = DialogResult.Cancel };
        var go = new Button { Text = "Go to room", Width = 120, Height = 28 };
        Theme.StyleButton(close);
        Theme.StyleButton(go, accent: true);
        go.Click += (_, _) => Accept();
        bottom.Controls.Add(close);
        bottom.Controls.Add(go);

        Controls.Add(_list);
        Controls.Add(bottom);
        Controls.Add(hint);
        Controls.Add(head);
        AcceptButton = go;
        CancelButton = close;
        MerLang.ApplyLanguage(this);
    }

    private void Accept()
    {
        if (_list.SelectedItems.Count == 0) return;
        Chosen = _list.SelectedItems[0].Tag as ObjectUse;
        if (Chosen == null) return;
        DialogResult = DialogResult.OK;
        Close();
    }
}
