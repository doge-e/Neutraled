using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Read-only browser over every resource family the loader parsed (rooms, objects, sprites,
/// backgrounds, fonts, sounds, scripts/code, shaders, sequences, timelines, texture pages, paths).
/// It never edits or saves anything: it exists so custom/rare resources are inspectable instead
/// of silently invisible, and so authors can copy exact values out. Data comes from
/// <see cref="ResourceCatalog"/> (same implementation the CLI self-check uses).
/// </summary>
internal sealed class ResourceBrowserDialog : Form
{
    private readonly GameData _gd;
    private readonly TreeView _tree = new();
    private readonly ListView _list = new();
    private readonly TextBox _detail = new();
    private readonly Label _summary = new();
    private readonly Dictionary<string, List<ResourceCatalog.Entry>> _cache = new();
    private List<ResourceCatalog.Entry> _rows = new();
    private string _currentKey = "";
    // Built once per dialog, off the UI thread when possible (see the Shown handler): on chapter 4/5 the
    // one-shot reference index costs ~1-2 s, which used to freeze the dialog on the first objects/sprites click.
    private readonly Lazy<ResourceUsage.Report> _usage;

    public ResourceBrowserDialog(GameData gd)
    {
        _gd = gd;
        _usage = new Lazy<ResourceUsage.Report>(() => ResourceUsage.Build(gd.Data));
        Text = "Resource Browser (read-only) — " + Path.GetFileName(gd.SourcePath);
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(980, 620);
        MinimumSize = new Size(700, 420);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;

        _tree.Dock = DockStyle.Fill;
        _tree.BackColor = Theme.Bg0;
        _tree.ForeColor = Theme.Text;
        _tree.BorderStyle = BorderStyle.None;
        _tree.HideSelection = false;
        _tree.ItemHeight = 22;
        _tree.AfterSelect += (s, e) => LoadCategory();
        PopulateTree();

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.VirtualMode = true;
        _list.FullRowSelect = true;
        _list.GridLines = false;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Theme.Bg0;
        _list.ForeColor = Theme.Text;
        _list.Columns.Add("Name", 320);
        _list.Columns.Add("Summary", 560);
        _list.RetrieveVirtualItem += RetrieveItem;
        _list.SelectedIndexChanged += (s, e) => ShowDetail();
        _list.MultiSelect = false;

        _detail.Dock = DockStyle.Bottom;
        _detail.Height = 150;
        _detail.Multiline = true;
        _detail.ReadOnly = true;
        _detail.ScrollBars = ScrollBars.Vertical;
        _detail.BackColor = Theme.Bg0;
        _detail.ForeColor = Theme.TextDim;
        _detail.BorderStyle = BorderStyle.None;
        _detail.Font = Theme.UI(9f);
        _detail.Text = "Select a category on the left to browse its resources; this window is read-only and never writes data.win.";

        _summary.Dock = DockStyle.Bottom;
        _summary.Height = 28;
        _summary.TextAlign = ContentAlignment.MiddleLeft;
        _summary.Padding = new Padding(10, 0, 0, 0);
        Theme.StyleLabel(_summary, Theme.TextDim);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            FixedPanel = FixedPanel.Panel1,
            SplitterDistance = 230,
            BackColor = Theme.Line,
        };
        split.Panel1.BackColor = Theme.Bg1;
        split.Panel2.BackColor = Theme.Bg1;
        split.Panel1.Controls.Add(_tree);
        split.Panel2.Controls.Add(_list);
        split.Panel2.Controls.Add(_detail);

        var buttons = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(10, 8, 10, 8), BackColor = Theme.Bg1 };
        var close = new Button { Text = "Close", Dock = DockStyle.Right, Width = 96, DialogResult = DialogResult.Cancel };
        Theme.StyleButton(close, true);
        buttons.Controls.Add(close);

        Controls.Add(split);
        Controls.Add(buttons);
        Controls.Add(_summary);
        CancelButton = close;

        Shown += (s, e) =>
        {
            Theme.EnableDarkTitleBar(this);
            // Warm the reference index in the background while the user browses categories; the read is
            // read-only and loads no textures. If the build throws, Lazy caches the exception and the UI
            // thread sees it on first use, exactly as it would have without the warm-up.
            _ = Task.Run(() => { try { _ = _usage.Value; } catch { } });
        };
    }

    private void PopulateTree()
    {
        foreach (var cat in ResourceCatalog.Categories)
        {
            var node = new TreeNode(cat.Label) { Tag = cat.Key };
            _tree.Nodes.Add(node);
        }
        if (_tree.Nodes.Count > 0) _tree.SelectedNode = _tree.Nodes[0];
    }

    private void LoadCategory()
    {
        if (_tree.SelectedNode?.Tag is not string key) return;
        UseWaitCursor = true;
        try
        {
            if (!_cache.TryGetValue(key, out var rows))
            {
                rows = ResourceCatalog.Enumerate(_gd.Data, key).ToList();
                _cache[key] = rows;
            }
            _rows = rows;
            _currentKey = key;
            _list.VirtualListSize = rows.Count;
            _list.Invalidate();
            _detail.Text = "(select a row to see all fields)";
            var cat = ResourceCatalog.Categories.FirstOrDefault(c => c.Key == key);
            var extra = key switch
            {
                "objects" when Usage().InstancesWithMissingObject.Count > 0 => $" · ⚠ {Usage().InstancesWithMissingObject.Count} room instances reference a missing object",
                "sprites" when Usage().ObjectsWithMissingSprite.Count > 0 => $" · ⚠ {Usage().ObjectsWithMissingSprite.Count} objects reference a missing sprite",
                _ => "",
            };
            _summary.Text = $"{cat?.Label ?? key}: {rows.Count} items (read-only, from {Path.GetFileName(_gd.SourcePath)})" + extra;
        }
        catch (Exception ex)
        {
            _rows = new List<ResourceCatalog.Entry>();
            _list.VirtualListSize = 0;
            _detail.Text = "[error] failed to read resources for this category: " + ex.Message;
            _summary.Text = "Read failed";
        }
        finally { UseWaitCursor = false; }
    }

    private void RetrieveItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= _rows.Count)
        {
            e.Item = new ListViewItem(string.Empty);
            return;
        }
        var row = _rows[e.ItemIndex];
        e.Item = new ListViewItem(new[] { row.Name, row.Detail });
    }

    private void ShowDetail()
    {
        if (_list.SelectedIndices.Count == 0) return;
        int i = _list.SelectedIndices[0];
        if (i >= 0 && i < _rows.Count) _detail.Text = _rows[i].Full + ResourceUsage.Describe(_gd.Data, Usage(), _currentKey, _rows[i].Name);
    }

    /// <summary>
    /// The reference index is built once per dialog on first use (never in the row-paint path):
    /// building it walks the model but loads no textures, so switching categories stays cheap.
    /// </summary>
    private ResourceUsage.Report Usage() => _usage.Value;
}
