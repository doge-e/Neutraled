using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using EditorResourceItem = Neutraled.Builder.EditorResourceItem;
using EditorWorkspaceContext = Neutraled.Builder.EditorWorkspaceContext;

namespace NtlMapEdit;

/// <summary>
/// Task 72 prototype: a unified Creator Studio workspace around the already-open GameData. It deliberately
/// owns no UndertaleData and does not replace EditorForm: the map editor keeps its own window and menus, this
/// window borrows the same model, hosts existing UserControl editors as tabs, and disposes everything before
/// the host releases data.win.
/// </summary>
internal sealed class StudioWorkspaceForm : Form
{
    private sealed record EntryRow(
        string CategoryKey,
        string CategoryLabel,
        ResourceCatalog.Entry? Entry,
        string? ProviderKey = null,
        EditorResourceItem? ExtensionItem = null)
    {
        public string Name => Entry?.Name ?? ExtensionItem?.Key ?? "";
        public string Detail => Entry?.Detail ?? ExtensionItem?.Summary ?? "";
    }

    private sealed record ProviderNode(string ProviderKey, string ProviderTitle);

    private readonly StudioWorkspaceModel _model;
    private readonly TabControl _tabs = new();
    private readonly TreeView _tree = new();
    private readonly ListView _entries = new();
    private readonly ListView _inspector = new();
    private readonly TextBox _resourceFilter = new();
    private readonly RichTextBox _log = new();
    private readonly TextBox _searchBox = new();
    private readonly TextBox _buildText = new();
    private readonly TextBox _issues = new();
    private readonly Label _status = new();
    private readonly System.Windows.Forms.Timer _stateTimer = new();
    private readonly SplitContainer _mainSplit = new();
    private readonly SplitContainer _centerSplit = new();
    private readonly Dictionary<TabPage, IStudioDocument> _pages = new();
    private readonly List<EntryRow> _entryRows = new();
    private bool _syncingTabs;
    private Button _saveButton = null!;
    private Button _undoButton = null!;
    private Button _redoButton = null!;
    private Button _closeButton = null!;
    private Button _extensionsButton = null!;

    internal StudioWorkspaceForm(GameData game, string dataPath, string? projectRoot, int chapter)
    {
        ArgumentNullException.ThrowIfNull(game);
        Text = "Creator Studio — unified workspace (prototype)";
        ClientSize = new Size(1360, 820);
        MinimumSize = new Size(1080, 680);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);

        _model = new StudioWorkspaceModel(new StudioModuleContext(
            game, dataPath, projectRoot, chapter, StudioResources.Names(game), AppendLog));
        if (!_model.Registry.Register(new CodeWorkspaceModule(), out var moduleError))
            AppendLog("module registration failed: " + moduleError);
        _model.Changed += SyncDocuments;

        BuildUi();
        BuildResourceTree();
        OpenOverview();
        RefreshState();

        _stateTimer.Interval = 600;
        _stateTimer.Tick += (_, _) => RefreshState();
        _stateTimer.Start();
        FormClosing += OnStudioClosing;
        Shown += OnStudioShown;
    }

    internal StudioWorkspaceModel ModelForTest => _model;
    internal int DocumentCountForTest => _model.DocumentCount;
    internal bool ConfirmCloseAllForTest() => ConfirmCloseAll();

    /// <summary>Host hook: the map editor calls this before it releases the GameData or closes itself.</summary>
    internal bool ConfirmCloseAll()
    {
        foreach (var dirty in _model.Documents.Where(d => d.IsDirty).ToList())
            if (!ConfirmDocumentClose(dirty)) return false;
        foreach (var document in _model.Documents.ToList()) DetachDocument(document);
        _model.CloseAll(_ => true);
        return true;
    }

    private void OnStudioShown(object? sender, EventArgs e)
    {
        try
        {
            _mainSplit.SplitterDistance = 320;
            _centerSplit.SplitterDistance = Math.Max(480, _centerSplit.Width - 340);
        }
        catch { /* the splitter is only a convenience; a very small window can reject the distance */ }
    }

    private void OnStudioClosing(object? sender, FormClosingEventArgs e)
    {
        _stateTimer.Stop();
        if (!ConfirmCloseAll()) e.Cancel = true;
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Bg0,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        Controls.Add(root);

        root.Controls.Add(BuildToolbar(), 0, 0);
        root.Controls.Add(BuildMain(), 0, 1);
        root.Controls.Add(BuildBottom(), 0, 2);
    }

    private Control BuildToolbar()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            BackColor = Theme.Bg1,
            Padding = new Padding(8, 7, 8, 4),
        };
        bar.Controls.Add(ToolButton("Code Workspace", 118, OpenCodeWorkspace, true));
        bar.Controls.Add(ToolButton("Resource Browser", 132, OpenResourceBrowser));
        _extensionsButton = ToolButton("Extensions", 96, ShowExtensionsMenu);
        bar.Controls.Add(_extensionsButton);
        bar.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 0, 6, 0) });
        _saveButton = ToolButton("Save", 66, SaveActive);
        _undoButton = ToolButton("Undo", 66, UndoActive);
        _redoButton = ToolButton("Redo", 66, RedoActive);
        _closeButton = ToolButton("Close Tab", 82, CloseActive);
        bar.Controls.Add(_saveButton);
        bar.Controls.Add(_undoButton);
        bar.Controls.Add(_redoButton);
        bar.Controls.Add(_closeButton);
        _status.AutoSize = false;
        _status.Width = 610;
        _status.Height = 28;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Margin = new Padding(14, 0, 0, 0);
        Theme.StyleLabel(_status, Theme.TextDim);
        bar.Controls.Add(_status);
        return bar;
    }

    private Button ToolButton(string text, int width, Action click, bool accent = false)
    {
        var b = new Button
        {
            Text = text,
            Width = width,
            Height = 28,
            Margin = new Padding(0, 0, 6, 0),
        };
        Theme.StyleButton(b, accent);
        b.Click += (_, _) =>
        {
            try { click(); }
            catch (Exception ex) { AppendLog(text + " failed: " + ex.Message); }
        };
        return b;
    }

    private Control BuildMain()
    {
        _mainSplit.Dock = DockStyle.Fill;
        _mainSplit.Orientation = Orientation.Vertical;
        _mainSplit.SplitterWidth = 4;
        _mainSplit.BackColor = Theme.Line;
        _mainSplit.Panel1.BackColor = Theme.Bg1;
        _mainSplit.Panel2.BackColor = Theme.Bg0;
        _mainSplit.Panel1.Controls.Add(BuildResourcePane());
        _mainSplit.Panel2.Controls.Add(BuildCenterPane());
        return _mainSplit;
    }

    private Control BuildResourcePane()
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Bg1,
            Padding = new Padding(6, 6, 6, 6),
        };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 66));
        grid.Controls.Add(Theme.Header("RESOURCES (read-only)", 300), 0, 0);

        var filterRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 4),
        };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        _resourceFilter.Dock = DockStyle.Fill;
        _resourceFilter.PlaceholderText = "Filter by name…";
        Theme.StyleTextBox(_resourceFilter);
        _resourceFilter.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            ApplyResourceFilter();
        };
        filterRow.Controls.Add(_resourceFilter, 0, 0);
        var searchButton = new Button { Text = "Find", Dock = DockStyle.Fill, Margin = new Padding(4, 0, 0, 0) };
        Theme.StyleButton(searchButton);
        searchButton.Click += (_, _) => ApplyResourceFilter();
        filterRow.Controls.Add(searchButton, 1, 0);

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
        };
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stack.Controls.Add(filterRow, 0, 0);

        _tree.Dock = DockStyle.Fill;
        _tree.BackColor = Theme.Bg1;
        _tree.ForeColor = Theme.Text;
        _tree.BorderStyle = BorderStyle.None;
        _tree.HideSelection = false;
        _tree.AfterSelect += (_, _) => OnTreeSelected();
        stack.Controls.Add(_tree, 0, 1);
        grid.Controls.Add(stack, 0, 1);

        _entries.Dock = DockStyle.Fill;
        _entries.View = View.Details;
        _entries.FullRowSelect = true;
        _entries.HideSelection = false;
        _entries.MultiSelect = false;
        _entries.GridLines = false;
        _entries.BackColor = Theme.Bg1;
        _entries.ForeColor = Theme.Text;
        _entries.BorderStyle = BorderStyle.None;
        _entries.Columns.Add("Name", 150);
        _entries.Columns.Add("Summary", 260);
        _entries.SelectedIndexChanged += (_, _) => UpdateInspector();
        _entries.DoubleClick += (_, _) =>
        {
            if (_entries.SelectedItems.Count > 0 && _entries.SelectedItems[0].Tag is EntryRow row)
                OpenResourceEntry(row);
        };
        grid.Controls.Add(_entries, 0, 2);
        return grid;
    }

    private Control BuildCenterPane()
    {
        _centerSplit.Dock = DockStyle.Fill;
        _centerSplit.Orientation = Orientation.Vertical;
        _centerSplit.SplitterWidth = 4;
        _centerSplit.BackColor = Theme.Line;
        _centerSplit.Panel1.BackColor = Theme.Bg0;
        _centerSplit.Panel2.BackColor = Theme.Bg1;

        _tabs.Dock = DockStyle.Fill;
        _tabs.BackColor = Theme.Bg1;
        _tabs.ForeColor = Theme.Text;
        _tabs.Font = Theme.UI(9f);
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_syncingTabs) return;
            if (_tabs.SelectedTab != null && _pages.TryGetValue(_tabs.SelectedTab, out var doc))
                _model.Activate(doc);
        };
        var menu = Theme.CreateMenu();
        var closeItem = Theme.Item("Close tab", (_, _) => CloseActive());
        menu.Items.Add(closeItem);
        _tabs.ContextMenuStrip = menu;
        _centerSplit.Panel1.Controls.Add(_tabs);

        var inspectorPane = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Bg1,
        };
        inspectorPane.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        inspectorPane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        inspectorPane.Controls.Add(Theme.Header("INSPECTOR", 320), 0, 0);
        _inspector.Dock = DockStyle.Fill;
        _inspector.View = View.Details;
        _inspector.FullRowSelect = true;
        _inspector.GridLines = false;
        _inspector.HideSelection = false;
        _inspector.BackColor = Theme.Bg1;
        _inspector.ForeColor = Theme.Text;
        _inspector.BorderStyle = BorderStyle.None;
        _inspector.Columns.Add("Property", 105);
        _inspector.Columns.Add("Value", 250);
        inspectorPane.Controls.Add(_inspector, 0, 1);
        _centerSplit.Panel2.Controls.Add(inspectorPane);
        return _centerSplit;
    }

    private Control BuildBottom()
    {
        var bottom = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = Theme.UI(9f),
            Padding = new Point(14, 4),
        };
        bottom.TabPages.Add(TextTab("Log", out var logPage));
        _log.Dock = DockStyle.Fill;
        _log.ReadOnly = true;
        _log.BorderStyle = BorderStyle.None;
        _log.BackColor = Theme.Bg1;
        _log.ForeColor = Theme.Text;
        _log.Font = Theme.Mono(8.5f);
        _log.DetectUrls = false;
        logPage.Controls.Add(_log);

        var searchPage = new TabPage("Search") { BackColor = Theme.Bg1, ForeColor = Theme.Text };
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(8) };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _searchBox.Dock = DockStyle.Fill;
        _searchBox.PlaceholderText = "Resource or symbol name…";
        Theme.StyleTextBox(_searchBox);
        searchRow.Controls.Add(_searchBox, 0, 0);
        var go = new Button { Text = "Find resources", Dock = DockStyle.Fill, Margin = new Padding(6, 0, 6, 0) };
        Theme.StyleButton(go);
        go.Click += (_, _) =>
        {
            _resourceFilter.Text = _searchBox.Text;
            ApplyResourceFilter();
            _tree.Focus();
        };
        searchRow.Controls.Add(go, 1, 0);
        var searchHint = new Label
        {
            Text = "The prototype searches the loaded resource catalogue. Code-symbol search is the existing Symbols dialog inside Code Workspace.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextDim,
        };
        searchRow.Controls.Add(searchHint, 2, 0);
        searchPage.Controls.Add(searchRow);
        bottom.TabPages.Add(searchPage);

        var buildPage = new TabPage("Build") { BackColor = Theme.Bg1, ForeColor = Theme.Text };
        _buildText.Dock = DockStyle.Fill;
        _buildText.Multiline = true;
        _buildText.ReadOnly = true;
        _buildText.BorderStyle = BorderStyle.None;
        _buildText.BackColor = Theme.Bg1;
        _buildText.ForeColor = Theme.TextDim;
        _buildText.Font = Theme.Mono(8.5f);
        _buildText.Text = "Build / deploy stays in the existing MER and builder entry points.\r\n"
            + "This prototype does not own a build pipeline, does not write data.win, and does not replace\r\n"
            + "the map editor's Save / Generate Mod workflow.";
        buildPage.Controls.Add(_buildText);
        bottom.TabPages.Add(buildPage);

        var issuesPage = new TabPage("Problems") { BackColor = Theme.Bg1, ForeColor = Theme.Text };
        _issues.Dock = DockStyle.Fill;
        _issues.Multiline = true;
        _issues.ReadOnly = true;
        _issues.BorderStyle = BorderStyle.None;
        _issues.BackColor = Theme.Bg1;
        _issues.ForeColor = Theme.TextDim;
        _issues.Font = Theme.Mono(8.5f);
        issuesPage.Controls.Add(_issues);
        bottom.TabPages.Add(issuesPage);
        return bottom;
    }

    private static TabPage TextTab(string title, out TabPage page)
    {
        page = new TabPage(title) { BackColor = Theme.Bg1, ForeColor = Theme.Text };
        return page;
    }

    private void BuildResourceTree()
    {
        _tree.BeginUpdate();
        try
        {
            _tree.Nodes.Clear();
            var root = new TreeNode("data.win resources") { ForeColor = Theme.Text };
            var counts = ResourceCatalog.Counts(_model.Context.Game.Data);
            foreach (var (key, label, count) in counts)
            {
                var node = new TreeNode(label + (count < 0 ? " (?)" : " (" + count + ")"))
                {
                    Tag = key,
                    ForeColor = Theme.Text,
                };
                root.Nodes.Add(node);
            }
            _tree.Nodes.Add(root);
            root.Expand();

            var extensions = new TreeNode("Extensions (" + _model.Extensions.PluginCount + ")") { ForeColor = Theme.Text };
            foreach (var provider in _model.Extensions.ResourceProviders)
            {
                extensions.Nodes.Add(new TreeNode(provider.PluginName + " — " + provider.Descriptor.Title)
                {
                    Tag = new ProviderNode(provider.Key, provider.Descriptor.Title),
                    ForeColor = Theme.Text,
                });
            }
            if (extensions.Nodes.Count == 0)
            {
                extensions.Nodes.Add(new TreeNode("(reload editor plugins from the Extensions button)") { ForeColor = Theme.TextDim });
            }
            _tree.Nodes.Add(extensions);
            extensions.Expand();
        }
        finally
        {
            _tree.EndUpdate();
        }
    }

    private void OnTreeSelected()
    {
        if (_tree.SelectedNode?.Tag is ProviderNode provider)
        {
            ShowProvider(provider);
            return;
        }
        if (_tree.SelectedNode?.Tag is not string key) return;
        var category = ResourceCatalog.Categories.FirstOrDefault(c => c.Key == key);
        if (category == null) return;
        _entryRows.Clear();
        try
        {
            _entryRows.AddRange(ResourceCatalog.Enumerate(_model.Context.Game.Data, key)
                .Take(1000)
                .Select(e => new EntryRow(category.Key, category.Label, e)));
        }
        catch (Exception ex)
        {
            AppendLog("reading " + category.Label + " failed: " + ex.Message);
        }
        FillEntries();
        UpdateInspector();
    }

    private void ApplyResourceFilter()
    {
        string query = _resourceFilter.Text.Trim();
        _entryRows.Clear();
        _tree.SelectedNode = null;
        if (query.Length == 0)
        {
            _entries.Items.Clear();
            UpdateInspector();
            return;
        }
        bool truncated = false;
        foreach (var category in ResourceCatalog.Categories)
        {
            if (_entryRows.Count >= 400) { truncated = true; break; }
            try
            {
                foreach (var entry in ResourceCatalog.Enumerate(_model.Context.Game.Data, category.Key))
                {
                    if (!entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        && !entry.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    _entryRows.Add(new EntryRow(category.Key, category.Label, entry));
                    if (_entryRows.Count >= 400) { truncated = true; break; }
                }
            }
            catch (Exception ex)
            {
                AppendLog("filtering " + category.Label + " failed: " + ex.Message);
            }
        }
        FillEntries();
        AppendLog("resource search '" + query + "': " + _entryRows.Count + " hit(s)" + (truncated ? " (capped at 400)" : ""));
        UpdateInspector();
    }

    private void FillEntries()
    {
        _entries.BeginUpdate();
        try
        {
            _entries.Items.Clear();
            foreach (var row in _entryRows)
            {
                var item = new ListViewItem(row.Name) { Tag = row, ForeColor = Theme.Text };
                item.SubItems.Add(row.Detail);
                _entries.Items.Add(item);
            }
        }
        finally { _entries.EndUpdate(); }
    }

    private void ShowProvider(ProviderNode provider)
    {
        _entryRows.Clear();
        try
        {
            _entryRows.AddRange(_model.Extensions.ListResources(provider.ProviderKey, BuildContext())
                .Select(item => new EntryRow("extensions", provider.ProviderTitle, null, provider.ProviderKey, item)));
        }
        catch (Exception ex)
        {
            AppendLog("extension provider '" + provider.ProviderTitle + "' failed: " + ex.Message);
        }
        FillEntries();
        UpdateInspector();
        AppendLog("extension provider '" + provider.ProviderTitle + "': " + _entryRows.Count + " item(s)");
    }

    private void OpenResourceEntry(EntryRow row)
    {
        if (row.ProviderKey != null && row.ExtensionItem != null)
        {
            string providerKey = row.ProviderKey;
            var item = row.ExtensionItem;
            string extensionText =
                "EDITOR EXTENSION RESOURCE (read-only)" + Environment.NewLine + Environment.NewLine
                + "Provider  " + row.CategoryLabel + "  (" + providerKey + ")" + Environment.NewLine
                + "Key       " + item.Key + Environment.NewLine
                + "Title     " + item.Title + Environment.NewLine
                + "Summary   " + item.Summary + Environment.NewLine + Environment.NewLine
                + _model.Extensions.DescribeResource(providerKey, item, BuildContext()) + Environment.NewLine + Environment.NewLine
                + "This content comes from an editor plugin. It is shown read-only and is not part of data.win.";
            string extId = "extension-resource/" + providerKey + "/" + Hash8(item.Key);
            var existingExt = _model.Documents.FirstOrDefault(d => d.Id == extId);
            if (existingExt != null) { _model.Activate(existingExt); return; }
            _model.Open(new StudioTextDocument(extId, item.Title.Length > 0 ? item.Title : item.Key, extensionText, null, StudioDocumentKind.Resource));
            return;
        }
        string id = "resource/" + row.CategoryKey + "/" + Hash8(row.Entry?.Full ?? row.Name);
        var existing = _model.Documents.FirstOrDefault(d => d.Id == id);
        if (existing != null)
        {
            _model.Activate(existing);
            return;
        }
        string text =
            "RESOURCE SNAPSHOT (read-only)" + Environment.NewLine + Environment.NewLine
            + "Category  " + row.CategoryLabel + Environment.NewLine
            + "Name      " + row.Name + Environment.NewLine
            + "Summary   " + (row.Entry?.Detail ?? "") + Environment.NewLine + Environment.NewLine
            + (row.Entry?.Full ?? "") + Environment.NewLine + Environment.NewLine
            + "This tab is a detached summary over the open data.win. It never writes the model and never creates a second data load."
            + Environment.NewLine + "Use the existing Resource Browser (toolbar) for previews and reference walking.";
        _model.Open(new StudioTextDocument(id, row.Name, text, null, StudioDocumentKind.Resource));
    }

    private static string Hash8(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash)[..10];
    }

    private void OpenOverview()
    {
        string path = _model.Context.DataPath;
        string text =
            "CREATOR STUDIO — UNIFIED WORKSPACE PROTOTYPE (Task 72)" + Environment.NewLine + Environment.NewLine
            + "Data          " + path + Environment.NewLine
            + "Project root  " + (_model.Context.ProjectRoot ?? "(not resolved)") + Environment.NewLine
            + "Chapter       " + _model.Context.Chapter + Environment.NewLine
            + "Resources     " + _model.Context.ResourceNames.Count + " names" + Environment.NewLine + Environment.NewLine
            + "Layout" + Environment.NewLine
            + "  Left    resource catalogue (read-only; double-click opens a tab)" + Environment.NewLine
            + "  Center  document tabs; Code Workspace is the first existing editor module" + Environment.NewLine
            + "  Right   inspector for the active document / selected resource" + Environment.NewLine
            + "  Bottom  log, resource search, build note, problems" + Environment.NewLine + Environment.NewLine
            + "Document contract" + Environment.NewLine
            + "  Every tab reports IsDirty / CanSave / CanUndo / CanRedo; Dirty tabs need an explicit answer" + Environment.NewLine
            + "  before closing. Read-only tabs never claim save or undo." + Environment.NewLine + Environment.NewLine
            + "Registered modules" + Environment.NewLine
            + string.Join(Environment.NewLine, _model.Registry.Modules.Select(m => "  " + m.Id + "  —  " + m.Title))
            + Environment.NewLine + Environment.NewLine
            + "The existing Resource Browser and Code Workspace menu entries (including F8) remain unchanged.";
        _model.Open(new StudioTextDocument("workspace-overview", "Workspace Overview", text, path, StudioDocumentKind.Notes));
    }

    private void OpenCodeWorkspace()
    {
        var existing = _model.Documents.FirstOrDefault(d => d.Id == "code-workspace");
        if (existing != null)
        {
            _model.Activate(existing);
            AppendLog("switched to the existing Code Workspace tab");
            return;
        }
        AppendLog("creating the Code Workspace module (loading its file tree)…");
        var doc = _model.OpenModule("code-workspace", out var error);
        if (doc == null)
        {
            AppendLog("Code Workspace module failed: " + error);
            return;
        }
        AppendLog("Code Workspace module created a document: " + doc.Title);
    }

    private void OpenResourceBrowser()
    {
        using var dlg = new ResourceBrowserDialog(_model.Context.Game);
        dlg.ShowDialog(this);
        AppendLog("resource browser closed (read-only)");
    }

    private void SaveActive()
    {
        var doc = _model.Active;
        if (doc == null) return;
        bool saved = _model.SaveActive();
        AppendLog(doc.Title + (saved ? ": saved" : ": save cancelled or read-only"));
        RefreshState();
    }

    private void UndoActive()
    {
        _model.UndoActive();
        RefreshState();
    }

    private void RedoActive()
    {
        _model.RedoActive();
        RefreshState();
    }

    private void CloseActive()
    {
        if (_model.Active != null) CloseDocument(_model.Active);
    }

    private bool CloseDocument(IStudioDocument doc)
    {
        if (doc.IsDirty && !ConfirmDocumentClose(doc)) return false;
        DetachDocument(doc);
        if (!_model.Close(doc, _ => true))
        {
            AppendLog("close failed: " + doc.Title);
            return false;
        }
        RefreshState();
        return true;
    }

    private bool ConfirmDocumentClose(IStudioDocument doc)
    {
        if (!doc.IsDirty) return true;
        var answer = MerDialog.Show(this,
            "Close '" + doc.Title + "' with unsaved changes?" + Environment.NewLine + Environment.NewLine
            + "Yes = save it first (a read-only document cannot be saved)" + Environment.NewLine
            + "No = discard its changes" + Environment.NewLine
            + "Cancel = keep the tab open",
            "Unsaved Workspace Document", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (answer == DialogResult.Cancel) return false;
        if (answer == DialogResult.No) return true;
        if (!doc.CanSave)
        {
            MerDialog.Show(this, "This document is read-only; it has no save path. Close it with No (discard) instead.",
                "Read-only Document", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        return doc.Save();
    }

    private void DetachDocument(IStudioDocument doc)
    {
        var page = FindPage(doc);
        if (page != null && doc.View.Parent == page) page.Controls.Remove(doc.View);
    }

    private TabPage? FindPage(IStudioDocument doc)
    {
        foreach (var pair in _pages)
            if (ReferenceEquals(pair.Value, doc)) return pair.Key;
        return null;
    }

    private void SyncDocuments()
    {
        _syncingTabs = true;
        try
        {
            var live = new HashSet<IStudioDocument>(_model.Documents);
            foreach (var page in _tabs.TabPages.Cast<TabPage>().ToList())
            {
                if (page.Tag is IStudioDocument doc && !live.Contains(doc))
                {
                    _tabs.TabPages.Remove(page);
                    _pages.Remove(page);
                    page.Dispose();
                }
            }
            foreach (var doc in _model.Documents)
            {
                var page = FindPage(doc);
                if (page == null)
                {
                    page = new TabPage(doc.Title) { BackColor = Theme.Bg0, ForeColor = Theme.Text, Tag = doc };
                    doc.View.Dock = DockStyle.Fill;
                    page.Controls.Add(doc.View);
                    _tabs.TabPages.Add(page);
                    _pages[page] = doc;
                }
                page.Text = doc.Title + (doc.IsDirty ? " *" : "");
            }
            if (_model.Active != null)
            {
                var activePage = FindPage(_model.Active);
                if (activePage != null && _tabs.SelectedTab != activePage) _tabs.SelectedTab = activePage;
            }
        }
        finally { _syncingTabs = false; }
        RefreshState();
    }

    private void RefreshState()
    {
        foreach (var pair in _pages)
            pair.Key.Text = pair.Value.Title + (pair.Value.IsDirty ? " *" : "");
        var active = _model.Active;
        if (_saveButton != null)
        {
            _saveButton.Enabled = active?.CanSave == true;
            _undoButton.Enabled = active?.CanUndo == true;
            _redoButton.Enabled = active?.CanRedo == true;
            _closeButton.Enabled = active != null;
        }
        _status.Text = _model.DocumentCount + " tab(s)  ·  " + _model.DirtyCount + " dirty  ·  "
            + (_model.Context.ProjectRoot ?? _model.Context.DataPath);
        UpdateIssues();
        UpdateInspector();
    }

    private void UpdateIssues()
    {
        var lines = new List<string>();
        var dirty = _model.Documents.Where(d => d.IsDirty).ToList();
        if (dirty.Count == 0) lines.Add("No unsaved workspace documents.");
        else foreach (var doc in dirty) lines.Add("dirty    " + doc.Title + (doc.SourcePath != null ? "  (" + doc.SourcePath + ")" : ""));
        lines.Add("");
        lines.Add("Registered modules: " + string.Join(", ", _model.Registry.Modules.Select(m => m.Id)));
        var extensions = _model.Extensions;
        lines.Add("Editor plugins: " + extensions.PluginCount + " · contributions "
            + (extensions.Commands.Count + extensions.Panels.Count + extensions.ResourceProviders.Count)
            + " · diagnostics " + extensions.DiagnosticCount);
        foreach (var diagnostic in extensions.Diagnostics.Take(30))
            lines.Add("plugin " + diagnostic.PluginId + " [" + diagnostic.Stage + "] " + diagnostic.Message);
        _issues.Text = string.Join(Environment.NewLine, lines);
    }

    private void UpdateInspector()
    {
        var rows = new List<(string Key, string Value)>();
        if (_model.Active is { } active)
        {
            rows.Add(("Document", active.Title));
            rows.Add(("Kind", active.Kind.ToString()));
            rows.Add(("Id", active.Id));
            rows.Add(("Dirty", active.IsDirty ? "yes" : "no"));
            rows.Add(("Can save", active.CanSave ? "yes" : "no"));
            rows.Add(("Source", active.SourcePath ?? "(detached / read-only)"));
            rows.Add(("Undo / redo", (active.CanUndo ? "undo" : "-") + " / " + (active.CanRedo ? "redo" : "-")));
        }
        if (_entries.SelectedItems.Count > 0 && _entries.SelectedItems[0].Tag is EntryRow row)
        {
            rows.Add(("Resource", row.Name));
            rows.Add(("Category", row.CategoryLabel));
            rows.Add(("Summary", row.Detail));
            if (row.ProviderKey != null) rows.Add(("Provider", row.ProviderKey));
        }
        else if (_tree.SelectedNode?.Tag is string key)
        {
            var category = ResourceCatalog.Categories.FirstOrDefault(c => c.Key == key);
            if (category != null)
            {
                rows.Add(("Category", category.Label));
                rows.Add(("Key", category.Key));
                rows.Add(("Entries", _entryRows.Count.ToString()));
            }
        }
        foreach (var property in _model.Extensions.InspectorRows(BuildContext()))
            rows.Add(("Plugin: " + property.Name, property.Value));
        if (rows.Count == 0) rows.Add(("Selection", "nothing selected"));

        _inspector.BeginUpdate();
        try
        {
            _inspector.Items.Clear();
            foreach (var (key, value) in rows)
            {
                var item = new ListViewItem(key) { ForeColor = Theme.TextDim };
                item.SubItems.Add(value);
                _inspector.Items.Add(item);
            }
        }
        finally { _inspector.EndUpdate(); }
    }

    private EditorWorkspaceContext BuildContext()
    {
        string? category = null;
        string? name = null;
        if (_entries.SelectedItems.Count > 0 && _entries.SelectedItems[0].Tag is EntryRow row)
        {
            category = row.CategoryKey;
            name = row.Name;
        }
        else if (_tree.SelectedNode?.Tag is string key)
        {
            category = key;
        }
        var active = _model.Active;
        return new EditorWorkspaceContext(
            _model.Context.DataPath,
            _model.Context.ProjectRoot,
            _model.Context.Chapter,
            MerLang.Current,
            active?.Id ?? "",
            active?.Title ?? "",
            active?.Kind.ToString() ?? "",
            active?.IsDirty == true,
            category,
            name,
            _model.Context.ResourceNames);
    }

    private void ShowExtensionsMenu()
    {
        var menu = Theme.CreateMenu();
        menu.Items.Add(Theme.Item("Reload editor plugins", (_, _) => ReloadPlugins()));
        menu.Items.Add(Theme.Item("Editor plugin diagnostics…", (_, _) => ShowExtensionDiagnostics()));
        menu.Items.Add(new ToolStripSeparator());

        var commands = _model.Extensions.Commands;
        menu.Items.Add(new ToolStripMenuItem("Commands (" + commands.Count + ")") { Enabled = false });
        if (commands.Count == 0) menu.Items.Add(new ToolStripMenuItem("(none registered)") { Enabled = false });
        foreach (var command in commands.Take(30))
            menu.Items.Add(Theme.Item(command.PluginName + " — " + command.Descriptor.Title,
                (_, _) => RunExtensionCommand(command.Key)));

        menu.Items.Add(new ToolStripSeparator());
        var panels = _model.Extensions.Panels;
        menu.Items.Add(new ToolStripMenuItem("Panels (" + panels.Count + ")") { Enabled = false });
        if (panels.Count == 0) menu.Items.Add(new ToolStripMenuItem("(none registered)") { Enabled = false });
        foreach (var panel in panels.Take(30))
            menu.Items.Add(Theme.Item(panel.PluginName + " — " + panel.Descriptor.Title,
                (_, _) => OpenExtensionPanel(panel)));

        menu.Show(_extensionsButton, new Point(0, _extensionsButton.Height));
    }

    private void ReloadPlugins()
    {
        var result = EditorPluginBridge.Reload(_model.Context.ProjectRoot, _model.Extensions, AppendLog);
        BuildResourceTree();
        RefreshState();
        AppendLog("editor plugins reloaded: " + result.EditorPluginCount + " editor / "
            + result.PluginCount + " loaded / " + result.Failed + " failed");
        if (result.EditorPluginCount == 0)
        {
            MerDialog.Show(this,
                "No editor plugins are registered." + Environment.NewLine + Environment.NewLine
                + "Put an enabled plugin that implements IEditorPlugin under the game root's Neutraled/plugins folder, "
                + "then reload. Build-time-only plugins stay loaded but contribute no editor extensions.",
                "Editor Extensions", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void RunExtensionCommand(string key)
    {
        string result = _model.Extensions.RunCommand(key, BuildContext());
        AppendLog("editor command " + key + " -> " + (result.Length == 0 ? "(ok)" : result));
        if (result.Length > 0)
            MerDialog.Show(this, result, "Editor Command", MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshState();
    }

    private void OpenExtensionPanel(EditorPanelInfo panel)
    {
        string text = _model.Extensions.BuildPanel(panel.Key, BuildContext());
        string id = "extension-panel/" + panel.Key + "/" + Hash8(text);
        var existing = _model.Documents.FirstOrDefault(d => d.Id == id);
        if (existing != null) { _model.Activate(existing); return; }
        _model.Open(new StudioTextDocument(id, panel.PluginName + " — " + panel.Descriptor.Title,
            text, null, StudioDocumentKind.Notes));
    }

    private void ShowExtensionDiagnostics()
    {
        var diagnostics = _model.Extensions.Diagnostics;
        string text = diagnostics.Count == 0
            ? "No editor extension diagnostics. Registered plugins: " + _model.Extensions.PluginCount
            : string.Join(Environment.NewLine, diagnostics.Select(d =>
                "[" + d.Stage + "] " + d.PluginId + ": " + d.Message));
        string id = "extension-diagnostics/" + Hash8(text);
        var existing = _model.Documents.FirstOrDefault(d => d.Id == id);
        if (existing != null) { _model.Activate(existing); return; }
        _model.Open(new StudioTextDocument(id, "Editor extension diagnostics", text, null, StudioDocumentKind.Notes));
    }

    private void AppendLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => AppendLog(message))); } catch { }
            return;
        }
        if (_log.TextLength > 250_000) _log.Clear();
        _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + message + Environment.NewLine);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stateTimer.Stop();
            _stateTimer.Dispose();
            _model.Dispose();
        }
        base.Dispose(disposing);
    }
}