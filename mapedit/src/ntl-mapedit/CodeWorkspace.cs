using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// The "Code" pane: merges the former studio (a small live-script editor) into the map editor.
///
/// Layout follows studio: file tree on the left (live / mods / docs) → editor in the middle (coloring + line numbers + completion) → log at the bottom (tail of dr-api.log).
/// Differences from studio:
///  · no separate "deploy / launch game" buttons — those belong to the builder and the user; MER only edits scripts;
///  · keeps "hot reload" (writes reload.flag), because live-script edits do need to take effect in the game;
///  · the file tree loads lazily (disk scan only on the first switch to the code pane), so opening data.win is not slowed down.
/// </summary>
public sealed class CodeWorkspace : UserControl
{
    private readonly TableLayoutPanel _grid = new();
    private readonly Panel _toolbar = new();
    private readonly TreeView _tree = new();
    private readonly CodeTextEditor _editor = new();
    private readonly RichTextBox _log = new();
    private readonly SplitContainer _split = new();
    private readonly System.Windows.Forms.Timer _logTimer = new();
    private readonly ToolTip _tips = new();
    private readonly Label _fileLabel = new();
    private readonly List<string> _symbols = new();
    private readonly TableLayoutPanel _treeHost = new();
    private readonly TextBox _filter = new();
    private readonly System.Windows.Forms.Timer _filterTimer = new();

    private string? _gameRoot;
    private string? _neutraledRoot;
    private string? _currentFile;
    /// <summary>Path of the vanilla code file when one is open (read-only; <see cref="_currentFile"/> stays null so it is not treated as a saveable script).</summary>
    private string? _readOnlyPath;
    private string _logText = "";
    private bool _loaded;
    private bool _logVisible = true;

    // ---- Vanilla code (decompiled from data.win, read-only) ----
    private string? _dataPath;
    private int _chapter;
    private string? _vanillaDir;
    private TreeNode? _vanillaRoot;
    private bool _exporting;
    private bool _searching;
    private Process? _exportProc;

    /// <summary>Status bar text (pane switches, save results, log path, etc.).</summary>
    public event Action<string>? StatusChanged;

    public CodeWorkspace()
    {
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;

        _grid.Dock = DockStyle.Fill;
        _grid.ColumnCount = 2;
        _grid.RowCount = 2;
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 226));
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        _grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        BuildToolbar();
        BuildTree();
        BuildEditorArea();

        Controls.Add(_grid);

        _editor.StatusChanged += msg => StatusChanged?.Invoke(msg);
        StatusChanged += msg => UpdateFileLabel(msg);

        _logTimer.Interval = 2000;
        _logTimer.Tick += (_, _) => PollLog();

        // 260 ms debounce on the filter box: rescanning 3000 file names on every keystroke would stutter.
        _filterTimer.Interval = 260;
        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); ApplyFilter(); };
    }

    /// <summary>The editor itself (used by self-tests and for external focusing).</summary>
    public CodeTextEditor Editor => _editor;

    /// <summary>Path of the currently open script (null when none).</summary>
    public string? CurrentFile => _currentFile;

    /// <summary>There are unsaved changes. Vanilla code is read-only and never counts as dirty.</summary>
    public bool IsDirty => _editor.Dirty && !_editor.ReadOnly;

    /// <summary>The currently open file is vanilla code (read-only).</summary>
    public bool IsReadOnlyOpen => _editor.ReadOnly;

    /// <summary>Vanilla code cache directory (null when no data.win is open).</summary>
    public string? VanillaDirectory => _vanillaDir;

    /// <summary>Chapter number of the vanilla code (1–5; 0 if unrecognized).</summary>
    public int VanillaChapter => _chapter;

    /// <summary>Path of the opened data.win (used to export vanilla code).</summary>
    public string? DataPath => _dataPath;

    /// <summary>Vanilla code cache directory: %APPDATA%\Neutraled\mapedit\vanilla\ch&lt;N&gt; (per-chapter, the five chapters never overwrite each other).</summary>
    public static string VanillaDirFor(int chapter) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Neutraled", "mapedit", "vanilla", "ch" + Math.Max(1, chapter));

    /// <summary>Whether the export is complete (dump-code writes index.tsv; that file is authoritative).</summary>
    public static bool VanillaDirReady(string? dir) =>
        !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir!, "index.tsv"));

    /// <summary>Symbol table entry count (for self-tests).</summary>
    public int SymbolCount => _symbols.Count;

    /// <summary>Number of scripts listed in the file tree (for self-tests).</summary>
    public int TreeFileCount { get; private set; }

    /// <summary>Whether the log panel is visible (toggled by the "Log" button when the pane is maximized).</summary>
    public bool LogVisible
    {
        get => _logVisible;
        set
        {
            _logVisible = value;
            _split.Panel2Collapsed = !value;
        }
    }

    /// <summary>Loads on first display: detects the game root, reads the symbol table, scans the file tree, starts log polling. Repeated calls have no effect.</summary>
    public void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;

        _gameRoot = DetectGameRoot();
        _neutraledRoot = DetectNeutraledRoot(_gameRoot);
        ReloadTree();

        _symbols.Clear();
        _symbols.AddRange(LoadSymbols(_neutraledRoot));
        _editor.SetSymbols(_symbols);

        _logTimer.Start();
        PollLog();
        StatusChanged?.Invoke(_neutraledRoot == null
            ? "代码工作区：未找到 Neutraled 目录（文件树为空）"
            : $"代码工作区就绪：{_neutraledRoot}  ·  符号 {_symbols.Count} 个");
    }

    /// <summary>
    /// Tells the code workspace "which data.win is current": the vanilla code (read-only) tree uses it to locate the cache directory.
    /// Called by EditorForm after opening data.win; if the code pane is not loaded yet, it is only recorded and the tree is built later in EnsureLoaded.
    /// </summary>
    public void SetVanillaSource(string? dataPath, int chapter)
    {
        _dataPath = dataPath;
        _chapter = chapter > 0 ? chapter : 0;
        _vanillaDir = string.IsNullOrEmpty(dataPath) || _chapter <= 0 ? null : VanillaDirFor(_chapter);
        if (_loaded) RebuildVanillaRoot();
    }

    /// <summary>data.win changed (or an export just finished): rebuilds the whole tree; reapplies the filter if one is set.</summary>
    private void RebuildVanillaRoot()
    {
        ReloadTree();
        if (_filter.Text.Trim().Length > 0) ApplyFilter();
    }

    // ------------------------------------------------------------------ layout

    private void BuildToolbar()
    {
        _toolbar.Dock = DockStyle.Fill;
        _toolbar.BackColor = Theme.Bg1;
        _toolbar.Padding = new Padding(6, 3, 6, 3);

        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, WrapContents = false, Margin = new Padding(0) };

        Button Btn(string text, int width, Action onClick, string tip)
        {
            var b = new Button { Text = text, Width = width, Height = 28, Margin = new Padding(0, 0, 4, 0) };
            Theme.StyleButton(b);
            b.Click += (_, _) => onClick();
            _tips.SetToolTip(b, tip);
            flow.Controls.Add(b);
            return b;
        }

        Btn("新建", 52, NewFile, "新建一个空脚本（Ctrl+N）。保存时选择路径，默认落在 Neutraled\\live。");
        Btn("打开", 52, OpenFileDialog, "打开 .ntl / .gml / .json / .txt（Ctrl+O）。");
        Btn("保存", 52, () => Save(_currentFile), "保存当前文件（Ctrl+S，UTF-8 无 BOM）。");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("刷新", 52, ReloadTree, "重新扫描 live / mods / docs（外部新建或删除文件后用）。");
        Btn("补全", 52, () => _editor.ShowCompletion(), "调出补全列表（Ctrl+Space）：内置函数 + api-registry 里的宿主函数与 mod 符号。");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("热重载", 68, RequestHotReload, "写 <Neutraled>\\reload.flag：游戏里执行下一帧时重载 live 脚本（改完 live 脚本用这个，不用重启游戏）。");
        Btn("打开目录", 78, OpenNeutraledDir, "在资源管理器里打开 Neutraled 根目录（live / mods / docs 都在其下）。");
        Btn("日志", 52, () => { LogVisible = !LogVisible; }, "显示 / 隐藏底部日志（读 %LOCALAPPDATA%\\DELTARUNE\\Neutraled\\dr-api.log 尾部）。");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("导出原版", 68, ExportVanillaCode, "把当前 data.win 的全部代码反编译成一个只读文本树（%APPDATA%\\Neutraled\\mapedit\\vanilla\\ch<N>），后台跑，不影响编辑脚本。");
        Btn("搜原版", 56, SearchVanillaContent, "拿过滤框里的关键字去扫原版代码全文（后台），结果显示在左树里，双击跳到那一行。");

        _fileLabel.Text = "未打开文件";
        _fileLabel.Dock = DockStyle.Right;
        _fileLabel.Width = 210;
        _fileLabel.AutoEllipsis = true;
        _fileLabel.TextAlign = ContentAlignment.MiddleRight;
        Theme.StyleLabel(_fileLabel, Theme.TextDim);

        _toolbar.Controls.Add(flow);
        _toolbar.Controls.Add(_fileLabel);
        _grid.Controls.Add(_toolbar, 0, 0);
        _grid.SetColumnSpan(_toolbar, 2);
    }

    private void BuildTree()
    {
        _tree.Dock = DockStyle.Fill;
        _tree.BackColor = Theme.Bg1;
        _tree.ForeColor = Theme.Text;
        _tree.BorderStyle = BorderStyle.None;
        _tree.Font = Theme.UI(9f);
        _tree.HideSelection = false;
        _tree.FullRowSelect = true;
        _tree.ItemHeight = 20;
        _tree.ShowLines = false;
        _tree.ShowRootLines = false;
        _tree.DrawMode = TreeViewDrawMode.OwnerDrawText;
        _tree.DrawNode += (_, e) =>
        {
            e.DrawDefault = false;
            var back = e.Node.IsSelected ? Theme.Bg3 : Theme.Bg1;
            using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            var color = TreeTextColor(e.Node);
            TextRenderer.DrawText(e.Graphics, e.Node.Text, _tree.Font, e.Bounds, color, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
        };
        _tree.NodeMouseDoubleClick += (_, e) => OpenNode(e.Node);
        _tree.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            if (OpenNode(_tree.SelectedNode)) { e.Handled = true; e.SuppressKeyPress = true; }
        };
        _tree.BeforeExpand += (_, e) => EnsureVanillaDirLoaded(e.Node);
        _tree.AfterSelect += (_, e) => DescribeNode(e.Node);
        var tip = new ToolTip();
        tip.SetToolTip(_tree, "原版代码（只读）= 当前 data.win 反编译出来的原版逻辑\nlive = 运行时脚本（游戏里热重载）\nmods = 编译期 mod\ndocs = 文档\n双击打开；原版代码只读，Ctrl+S 不会写盘");

        // A filter box above the file tree (filters vanilla code file names; together with the "Search vanilla" button it can search full text).
        _treeHost.Dock = DockStyle.Fill;
        _treeHost.ColumnCount = 1;
        _treeHost.RowCount = 2;
        _treeHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _treeHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        _treeHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _treeHost.BackColor = Theme.Bg1;
        _treeHost.Margin = new Padding(0);

        _filter.Dock = DockStyle.Fill;
        _filter.BorderStyle = BorderStyle.FixedSingle;
        _filter.BackColor = Theme.Bg2;
        _filter.ForeColor = Theme.Text;
        _filter.Font = Theme.UI(9f);
        _filter.PlaceholderText = "过滤原版代码（按文件名）";
        _filter.Margin = new Padding(0);
        _filter.TextChanged += (_, _) => { _filterTimer.Stop(); _filterTimer.Start(); };
        _tips.SetToolTip(_filter, "输入文件名片段 → 只列命中的原版代码文件；输入关键字点「搜原版」→ 搜全文。");

        _tree.Margin = new Padding(0);
        _treeHost.Controls.Add(_filter, 0, 0);
        _treeHost.Controls.Add(_tree, 0, 1);
        _grid.Controls.Add(_treeHost, 0, 1);
    }

    private void BuildEditorArea()
    {
        _split.Dock = DockStyle.Fill;
        _split.Orientation = Orientation.Horizontal;
        _split.BackColor = Theme.Line;
        _split.SplitterWidth = 4;

        _editor.Dock = DockStyle.Fill;
        _split.Panel1.Controls.Add(_editor);
        _split.Panel1.BackColor = Theme.Bg1;

        _log.Dock = DockStyle.Fill;
        _log.BackColor = Theme.Bg0;
        _log.ForeColor = Theme.TextDim;
        _log.BorderStyle = BorderStyle.None;
        _log.Font = Theme.Mono(9f);
        _log.ReadOnly = true;
        _log.WordWrap = true;
        _log.ScrollBars = RichTextBoxScrollBars.Vertical;
        _log.DetectUrls = false;
        _split.Panel2.Controls.Add(_log);
        _split.Panel2.BackColor = Theme.Bg0;
        _split.Panel2MinSize = 80;

        _split.Dock = DockStyle.Fill;
        _grid.Controls.Add(_split, 1, 1);
        // Dock order: Fill first, then Top/Left (otherwise Fill covers the toolbar). The actual layout is decided by z-order,
        // and the Controls.Add order is already arranged in BuildToolbar/BuildTree/here: _split is added last so it docks first.
        _split.BringToFront();
    }

    // ------------------------------------------------------------------ game root / symbols

    /// <summary>
    /// Finds the DELTARUNE root: searches up to 12 levels above the exe's directory for "DELTARUNE.exe + chapter1_windows",
    /// and if not found, falls back to the parent directory of a directory named Neutraled (covers running from source / custom layouts).
    /// </summary>
    public static string? DetectGameRoot()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DELTARUNE.exe")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "chapter1_windows")))
                    return dir.FullName;
            }

            dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
            {
                if (string.Equals(dir.Name, "Neutraled", StringComparison.OrdinalIgnoreCase))
                    return dir.Parent?.FullName;
            }
        }
        catch { /* Detection failures are treated as no game root */ }
        return null;
    }

    /// <summary>The Neutraled directory: prefers &lt;game root&gt;\Neutraled, then Neutraled under the current working directory, and finally searches upward.</summary>
    public static string? DetectNeutraledRoot(string? gameRoot)
    {
        try
        {
            if (!string.IsNullOrEmpty(gameRoot))
            {
                var p = Path.Combine(gameRoot, "Neutraled");
                if (Directory.Exists(p)) return p;
            }
            var cwd = Directory.GetCurrentDirectory();
            if (Directory.Exists(Path.Combine(cwd, "Neutraled"))) return Path.Combine(cwd, "Neutraled");
            if (string.Equals(Path.GetFileName(cwd), "Neutraled", StringComparison.OrdinalIgnoreCase)) return cwd;
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Symbol table = host functions / objects in api-registry.json + each mod's "namespace.function" + NTL built-in functions.
    /// If it cannot be read, only built-ins are provided (completion still works, just without the host API).
    /// </summary>
    public static List<string> LoadSymbols(string? neutraledRoot)
    {
        var set = new HashSet<string>(CodeSyntax.Builtins, StringComparer.Ordinal);
        if (string.IsNullOrEmpty(neutraledRoot)) return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();

        var path = Path.Combine(neutraledRoot, "api-registry.json");
        if (!File.Exists(path)) return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            if (root.TryGetProperty("original", out var original))
            {
                AddNames(original, "functions", set);
                AddNames(original, "objects", set);
            }
            if (root.TryGetProperty("mods", out var mods) && mods.ValueKind == JsonValueKind.Array)
            {
                foreach (var mod in mods.EnumerateArray())
                {
                    var ns = mod.TryGetProperty("ns", out var nsEl) ? nsEl.GetString() : null;
                    if (string.IsNullOrEmpty(ns)) continue;
                    if (mod.TryGetProperty("functions", out var fns) && fns.ValueKind == JsonValueKind.Array)
                        foreach (var fn in fns.EnumerateArray())
                        {
                            var name = fn.ValueKind == JsonValueKind.String ? fn.GetString()
                                     : fn.TryGetProperty("name", out var n) ? n.GetString() : null;
                            if (!string.IsNullOrEmpty(name)) set.Add(ns + "." + name);
                        }
                    if (mod.TryGetProperty("constants", out var cs) && cs.ValueKind == JsonValueKind.Array)
                        foreach (var c in cs.EnumerateArray())
                        {
                            var name = c.ValueKind == JsonValueKind.String ? c.GetString()
                                     : c.TryGetProperty("name", out var n2) ? n2.GetString() : null;
                            if (!string.IsNullOrEmpty(name)) set.Add(ns + "." + name);
                        }
                }
            }
        }
        catch { /* registry is broken: use built-ins only */ }
        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddNames(JsonElement parent, string property, HashSet<string> set)
    {
        if (!parent.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var item in arr.EnumerateArray())
        {
            var name = item.ValueKind == JsonValueKind.String ? item.GetString()
                     : item.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (!string.IsNullOrEmpty(name)) set.Add(name!);
        }
    }

    // ------------------------------------------------------------------ file tree

    /// <summary>Rescans the three roots live / mods / docs (only .ntl / .gml / .json / .txt / .md), plus the read-only vanilla code root.</summary>
    public void ReloadTree()
    {
        _tree.BeginUpdate();
        try
        {
            _tree.Nodes.Clear();
            TreeFileCount = 0;
            _vanillaRoot = null;
            AddVanillaRoot();

            if (string.IsNullOrEmpty(_neutraledRoot) || !Directory.Exists(_neutraledRoot))
            {
                _tree.Nodes.Add(new TreeNode("（未找到 Neutraled 目录）") { ForeColor = Theme.TextDim });
            }
            else
            {
                AddRoot("live", Path.Combine(_neutraledRoot, "live"), "运行时脚本：改了写 reload.flag 热重载");
                AddRoot("mods", Path.Combine(_neutraledRoot, "mods"), "编译期 mod");
                AddRoot("docs", Path.Combine(_neutraledRoot, "docs"), "文档");
                if (_tree.Nodes.Count <= 1) _tree.Nodes.Add(new TreeNode("（目录为空）") { ForeColor = Theme.TextDim });
            }

            // The script tree is fully expanded (few files); the vanilla tree expands only the root, and subdirectories are scanned when the user opens them (3000 files cannot be preloaded).
            foreach (TreeNode n in _tree.Nodes)
            {
                if (_vanillaRoot != null && ReferenceEquals(n, _vanillaRoot)) n.Expand();
                else n.ExpandAll();
            }
        }
        finally { _tree.EndUpdate(); }
    }

    private void AddRoot(string label, string dir, string tip)
    {
        var node = new TreeNode(label) { ForeColor = Theme.Text, ToolTipText = tip };
        if (Directory.Exists(dir)) FillNode(node, dir, 0);
        else node.Nodes.Add(new TreeNode("（不存在）") { ForeColor = Theme.TextDim });
        _tree.Nodes.Add(node);
    }

    /// <summary>
    /// Tree node text color. With OwnerDrawText it must be computed here — early versions hard-coded "has children = bright, leaf = gray",
    /// which swallowed the node's ForeColor (the warning colors for stale / unverified / changed-during-export), so the UI could not show the tree was outdated.
    /// Rule: selection first; explicitly set warning colors (red/orange) take precedence over the default rule; the rest keep the original look.
    /// </summary>
    internal static Color TreeTextColor(TreeNode node)
    {
        if (node.IsSelected) return Theme.Text;
        var fg = node.ForeColor;
        if (fg == Theme.Red || fg == Theme.Orange) return fg;
        return node.Nodes.Count > 0 ? Theme.Text : Theme.TextDim;
    }

    private static readonly string[] CodeExts = { ".ntl", ".gml", ".json", ".txt", ".md", ".ini" };

    private void FillNode(TreeNode parent, string dir, int depth)
    {
        if (depth > 6) return;
        IEnumerable<string> dirs, files;
        try
        {
            dirs = Directory.EnumerateDirectories(dir).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
            files = Directory.EnumerateFiles(dir)
                .Where(f => CodeExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        }
        catch { return; }

        foreach (var d in dirs)
        {
            var child = new TreeNode(Path.GetFileName(d)) { ForeColor = Theme.TextDim };
            FillNode(child, d, depth + 1);
            parent.Nodes.Add(child);
        }
        foreach (var f in files)
        {
            TreeFileCount++;
            var size = 0L;
            try { size = new FileInfo(f).Length; } catch { }
            var item = new TreeNode(Path.GetFileName(f)) { Tag = f, ToolTipText = f + "\n" + size + " 字节" };
            parent.Nodes.Add(item);
        }
    }

    // ------------------------------------------------------------------ Vanilla code (read-only)

    private void AddVanillaRoot()
    {
        TreeNode root;
        string stateNote = "";
        if (_vanillaDir == null)
        {
            root = new TreeNode("原版代码（只读）· 未打开 data.win") { ForeColor = Theme.TextDim };
        }
        else if (!VanillaDirReady(_vanillaDir))
        {
            root = new TreeNode("原版代码（只读）· ch" + _chapter + " · 未导出") { ForeColor = Theme.TextDim };
            root.Nodes.Add(new TreeNode("（点工具栏「导出原版」把 data.win 反编译出来）") { ForeColor = Theme.TextDim });
        }
        else
        {
            // Export record vs current data.win. Every deployment rewrites data.win, while the tree still holds the previous export;
            // without a warning the user would compare vanilla behavior against old code or copy old resource indices — silent errors that are harder to spot than failures.
            // The test uses "source path + size + modification time"; opening MER does not need to rehash a 68 MB file.
            var vinfo = VanillaSource.Read(_vanillaDir);
            var vstate = VanillaSource.Compare(vinfo, _dataPath, out var vwhy);

            var title = "原版代码（只读）· ch" + _chapter;
            if (vstate == VanillaFreshness.Suspect) title += " · ⚠ 导出期间变化";
            else if (vstate == VanillaFreshness.Stale) title += " · ⚠ 已过期";
            else if (vstate == VanillaFreshness.Unknown) title += " · 未校验";
            root = new TreeNode(title)
            {
                ForeColor = vstate == VanillaFreshness.Unknown ? Theme.TextDim
                          : vstate == VanillaFreshness.Fresh ? Theme.Orange
                          : Theme.Red,
            };
            if (vstate == VanillaFreshness.Suspect)
            {
                root.Nodes.Add(new TreeNode("⚠ " + vwhy) { ForeColor = Theme.Red });
                root.Nodes.Add(new TreeNode("（不能当当前 data.win 的代码用；点工具栏「导出原版」重导一次）") { ForeColor = Theme.TextDim });
                stateNote = "⚠ 这棵树生成时有变化：" + vwhy + "；建议重新导出";
            }
            else if (vstate == VanillaFreshness.Stale)
            {
                root.Nodes.Add(new TreeNode("⚠ 已过期：" + vwhy) { ForeColor = Theme.Red });
                root.Nodes.Add(new TreeNode("（点工具栏「导出原版」重跑一次即可更新；ch2 实测约 40 秒）") { ForeColor = Theme.TextDim });
                stateNote = "⚠ 树里的代码不是当前 data.win 的：" + vwhy;
            }
            else if (vstate == VanillaFreshness.Unknown)
            {
                root.Nodes.Add(new TreeNode("（" + vwhy + "；点「导出原版」重跑会把来源记录补上）") { ForeColor = Theme.TextDim });
                stateNote = "未校验：" + vwhy;
            }
            foreach (var sub in new[] { "objects", "scripts", "rooms", "child", "orphan" })
            {
                var dir = Path.Combine(_vanillaDir, sub);
                if (!Directory.Exists(dir)) continue;
                root.Nodes.Add(MakeVanillaDirNode(sub, dir));
            }
            if (root.Nodes.Count == 0)
                root.Nodes.Add(new TreeNode("（没有导出内容，点「导出原版」重跑一次）") { ForeColor = Theme.TextDim });
        }
        root.ToolTipText = _vanillaDir == null
            ? "打开一个 data.win 之后就能把它的代码反编译出来读"
            : "来源：" + (_dataPath ?? "?") + "\n缓存：" + _vanillaDir + "\n只读：Ctrl+S 不写盘，也不会改 data.win"
              + (stateNote.Length > 0 ? "\n" + stateNote : "");
        _tree.Nodes.Insert(0, root);
        _vanillaRoot = root;
    }

    private TreeNode MakeVanillaDirNode(string label, string dir)
    {
        var n = new TreeNode(label) { Tag = new VanillaDirRef(dir), ForeColor = Theme.TextDim, ToolTipText = dir };
        n.Nodes.Add(new TreeNode(LazyMark) { ForeColor = Theme.TextDim });
        return n;
    }

    private const string LazyMark = "…";

    /// <summary>Scans a directory only when expanded: one chapter's vanilla code has 3000+ files, so nodes cannot all be created at once.</summary>
    private void EnsureVanillaDirLoaded(TreeNode? node)
    {
        if (node?.Tag is not VanillaDirRef dir) return;
        bool placeholder = node.Nodes.Count == 1 && node.Nodes[0].Tag == null && node.Nodes[0].Text == LazyMark;
        if (!placeholder) return;
        FillVanillaDir(node, dir.Path);
    }

    private void FillVanillaDir(TreeNode parent, string dir)
    {
        _tree.BeginUpdate();
        try
        {
            parent.Nodes.Clear();
            IEnumerable<string> dirs, files;
            try
            {
                dirs = Directory.EnumerateDirectories(dir).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
                files = Directory.EnumerateFiles(dir, "*.gml").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
            }
            catch { parent.Nodes.Add(new TreeNode("（读取失败）") { ForeColor = Theme.TextDim }); return; }

            foreach (var d in dirs)
            {
                var n = new TreeNode(Path.GetFileName(d)) { Tag = new VanillaDirRef(d), ForeColor = Theme.TextDim, ToolTipText = d };
                n.Nodes.Add(new TreeNode(LazyMark) { ForeColor = Theme.TextDim });
                parent.Nodes.Add(n);
            }
            foreach (var f in files)
                parent.Nodes.Add(new TreeNode(Path.GetFileName(f)) { Tag = new VanillaFileRef(f), ToolTipText = f });

            if (parent.Nodes.Count == 0) parent.Nodes.Add(new TreeNode("（空）") { ForeColor = Theme.TextDim });
        }
        finally { _tree.EndUpdate(); }
    }

    /// <summary>Filters vanilla code by file name (including subdirectories); returns relative paths.</summary>
    public static List<string> FilterVanillaFiles(string dir, string keyword)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(keyword) || !Directory.Exists(dir)) return result;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.gml", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    result.Add(Path.GetRelativePath(dir, f));
                if (result.Count >= 3000) break;
            }
        }
        catch { }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>One vanilla code hit: file, relative path, line number, and the line's text.</summary>
    public sealed record VanillaHit(string Path, string Rel, int Line, string Text);

    /// <summary>Full-text search of vanilla code (line by line). Used by the "Search vanilla" button; results capped at <paramref name="max"/>.</summary>
    public static List<VanillaHit> SearchVanilla(string dir, string keyword, int max = 800)
    {
        var hits = new List<VanillaHit>();
        if (string.IsNullOrWhiteSpace(keyword) || !Directory.Exists(dir)) return hits;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.gml", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(dir, f);
                int lineNo = 0;
                try
                {
                    foreach (var line in File.ReadLines(f, Encoding.UTF8))
                    {
                        lineNo++;
                        if (line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        hits.Add(new VanillaHit(f, rel, lineNo, line.Trim()));
                        if (hits.Count >= max) return hits;
                    }
                }
                catch { /* Skip files that fail to read */ }
            }
        }
        catch { }
        return hits;
    }

    private void ApplyFilter()
    {
        var kw = _filter.Text.Trim();
        if (_vanillaRoot == null) return;
        if (_vanillaDir == null || kw.Length == 0) { ReloadTree(); return; }

        var files = FilterVanillaFiles(_vanillaDir, kw);
        _tree.BeginUpdate();
        try
        {
            _vanillaRoot.Text = "原版代码（只读）· ch" + _chapter + " · 过滤「" + kw + "」→ " + files.Count + " 个文件";
            _vanillaRoot.ForeColor = files.Count > 0 ? Theme.Orange : Theme.TextDim;
            _vanillaRoot.Nodes.Clear();
            foreach (var rel in files)
                _vanillaRoot.Nodes.Add(new TreeNode(rel) { Tag = new VanillaFileRef(Path.Combine(_vanillaDir, rel)), ToolTipText = Path.Combine(_vanillaDir, rel) });
            if (files.Count == 0)
                _vanillaRoot.Nodes.Add(new TreeNode("（没有文件名命中；点「搜原版」可搜全文）") { ForeColor = Theme.TextDim });
            _vanillaRoot.Expand();
        }
        finally { _tree.EndUpdate(); }
        StatusChanged?.Invoke("原版代码按文件名过滤「" + kw + "」：" + files.Count + " 个文件");
    }

    private void SearchVanillaContent()
    {
        if (_vanillaDir == null) { StatusChanged?.Invoke("原版代码：先打开一个 data.win"); return; }
        if (!VanillaDirReady(_vanillaDir)) { StatusChanged?.Invoke("原版代码还没导出：点「导出原版」先跑一次"); return; }
        var kw = _filter.Text.Trim();
        if (kw.Length == 0) { StatusChanged?.Invoke("先在过滤框里输入关键字，再点「搜原版」"); return; }
        if (_searching) { StatusChanged?.Invoke("上一次搜索还在跑…"); return; }

        _searching = true;
        StatusChanged?.Invoke("正在原版代码全文里搜「" + kw + "」…");
        var dir = _vanillaDir;
        var kwLocal = kw;
        Task.Run(() => SearchVanilla(dir, kwLocal, 800)).ContinueWith(t =>
        {
            var hits = t.IsCompletedSuccessfully ? t.Result : new List<VanillaHit>();
            try { BeginInvoke(() => ShowSearchResults(kwLocal, hits)); }
            catch { _searching = false; }
        });
    }

    private void ShowSearchResults(string keyword, List<VanillaHit> hits)
    {
        _searching = false;
        if (_vanillaRoot == null) return;
        _tree.BeginUpdate();
        try
        {
            _vanillaRoot.Text = "原版代码搜索「" + keyword + "」→ " + hits.Count + " 处";
            _vanillaRoot.ForeColor = hits.Count > 0 ? Theme.Orange : Theme.TextDim;
            _vanillaRoot.Nodes.Clear();
            foreach (var h in hits)
                _vanillaRoot.Nodes.Add(new TreeNode(h.Rel + ":" + h.Line) { Tag = new VanillaHitRef(h.Path, h.Line), ToolTipText = h.Text });
            if (hits.Count == 0)
                _vanillaRoot.Nodes.Add(new TreeNode("（没搜到；清空过滤框可恢复原版目录树）") { ForeColor = Theme.TextDim });
            _vanillaRoot.Expand();
        }
        finally { _tree.EndUpdate(); }
        StatusChanged?.Invoke(hits.Count == 0
            ? "原版代码里没有「" + keyword + "」"
            : "原版代码命中 " + hits.Count + " 处（双击跳到那一行，只读）");
    }

    // ------------------------------------------------------------------ Vanilla code export

    /// <summary>
    /// Fully decompiles the current data.win into a read-only text tree: calls its own mapedit dump-code subcommand (background process, UI stays responsive).
    /// Output = %APPDATA%\Neutraled\mapedit\vanilla\ch&lt;N&gt;\{objects,scripts,rooms,child,orphan} + index.tsv.
    /// dump-code resolves resource indices to names by default (for readability), reads data.win only, and never writes back.
    /// </summary>
    private void ExportVanillaCode()
    {
        if (string.IsNullOrEmpty(_dataPath)) { StatusChanged?.Invoke("先打开一个 data.win，再导出它的原版代码"); return; }
        if (_vanillaDir == null) { StatusChanged?.Invoke("认不出这是第几章：路径里需要有 chapterN / ChapterN"); return; }
        if (_exporting) { StatusChanged?.Invoke("原版代码正在导出，等它跑完（进度见状态栏）…"); return; }

        _exporting = true;
        try
        {
            Directory.CreateDirectory(_vanillaDir);
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            var exe = Environment.ProcessPath;
            bool isDotnetHost = exe != null && string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase);
            if (exe != null && !isDotnetHost)
            {
                psi.FileName = exe;
            }
            else
            {
                psi.FileName = exe ?? "dotnet";
                psi.ArgumentList.Add(typeof(CodeWorkspace).Assembly.Location);
            }
            psi.ArgumentList.Add("mapedit");
            psi.ArgumentList.Add("dump-code");
            psi.ArgumentList.Add(_dataPath);
            psi.ArgumentList.Add(_vanillaDir);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _exportProc = proc;
            proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) PostStatus("原版导出 " + e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) PostStatus("原版导出 " + e.Data); };
            proc.Exited += (_, _) =>
            {
                int code = -1;
                try { code = proc.ExitCode; } catch { }
                _exporting = false;
                _exportProc = null;
                PostStatus(code == 0
                    ? "原版代码导出完成：" + _vanillaDir + "（左侧「原版代码（只读）」已可浏览）"
                    : "原版代码导出失败（exit " + code + "），看状态栏上一行错误");
                if (code == 0)
                {
                    try { BeginInvoke(() => { if (_filter.Text.Trim().Length > 0) ApplyFilter(); else ReloadTree(); }); } catch { }
                }
            };
            StatusChanged?.Invoke("开始导出原版代码（后台）：" + _dataPath + " → " + _vanillaDir);
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            _exporting = false;
            _exportProc = null;
            StatusChanged?.Invoke("导出启动失败：" + ex.Message);
        }
    }

    /// <summary>Status-bar update from a background thread → UI thread (Label is not thread-safe).</summary>
    private void PostStatus(string msg)
    {
        try { BeginInvoke(() => StatusChanged?.Invoke(msg)); } catch { }
    }

    // ------------------------------------------------------------------ Tree nodes and read-only opening

    /// <summary>Double-click / Enter: dispatches by node type (vanilla code opens read-only, scripts open writable). Returns whether it was handled.</summary>
    private bool OpenNode(TreeNode? node)
    {
        switch (node?.Tag)
        {
            case VanillaFileRef f:
                OpenPath(f.Path, readOnly: true);
                return true;
            case VanillaHitRef h:
                OpenPath(h.Path, readOnly: true, goToLine: h.Line);
                return true;
            case VanillaDirRef:
                EnsureVanillaDirLoaded(node);
                if (node != null) { if (node.IsExpanded) node.Collapse(); else node.Expand(); }
                return true;
            case string path:
                OpenPath(path);
                return true;
        }
        return false;
    }

    private void DescribeNode(TreeNode? node)
    {
        switch (node?.Tag)
        {
            case VanillaFileRef f:
                StatusChanged?.Invoke("原版代码（只读）：" + Path.GetFileName(f.Path) + "（双击打开；Ctrl+S 不写盘）  —  " + f.Path);
                break;
            case VanillaHitRef h:
                StatusChanged?.Invoke("原版代码命中第 " + h.Line + " 行（双击会跳到那一行，只读）  —  " + h.Path);
                break;
            case VanillaDirRef d:
                StatusChanged?.Invoke("原版代码目录（展开时才加载）：" + d.Path);
                break;
            case string path:
                StatusChanged?.Invoke("选中脚本：" + Path.GetFileName(path) + "（双击打开）  —  " + path);
                break;
        }
    }

    private sealed class VanillaDirRef
    {
        public VanillaDirRef(string path) => Path = path;
        public string Path { get; }
    }

    private sealed class VanillaFileRef
    {
        public VanillaFileRef(string path) => Path = path;
        public string Path { get; }
    }

    private sealed class VanillaHitRef
    {
        public VanillaHitRef(string path, int line) { Path = path; Line = line; }
        public string Path { get; }
        public int Line { get; }
    }

    // ------------------------------------------------------------------ actions

    /// <summary>Central entry for Ctrl+S / Ctrl+O / Ctrl+N / Ctrl+Space / F6 (called by the host's ProcessCmdKey).</summary>
    public bool HandleShortcut(Keys keyData)
    {
        bool ctrl = (keyData & Keys.Control) != 0;
        bool shift = (keyData & Keys.Shift) != 0;
        var code = keyData & Keys.KeyCode;
        if (ctrl && !shift && code == Keys.S) { Save(_currentFile); return true; }
        if (ctrl && !shift && code == Keys.O) { OpenFileDialog(); return true; }
        if (ctrl && !shift && code == Keys.N && !_editor.Focused && !_filter.Focused) { NewFile(); return true; }
        if (ctrl && code == Keys.Space) { _editor.ShowCompletion(); return true; }
        if (shift && code == Keys.F6) { RequestHotReload(); return true; }
        return false;
    }

    private void NewFile()
    {
        if (!ConfirmDiscard(ParentForm)) return;
        _currentFile = null;
        _readOnlyPath = null;
        _editor.ReadOnly = false;
        _editor.Text = "";
        StatusChanged?.Invoke("新建脚本（Ctrl+S 时询问保存位置）");
        _editor.FocusEditor();
    }

    private void OpenFileDialog()
    {
        if (!ConfirmDiscard(ParentForm)) return;
        using var dlg = new OpenFileDialog
        {
            Title = "打开脚本",
            Filter = "脚本 (*.ntl;*.gml;*.json;*.txt;*.md)|*.ntl;*.gml;*.json;*.txt;*.md|所有文件 (*.*)|*.*",
            InitialDirectory = Directory.Exists(Path.Combine(_neutraledRoot ?? "", "live"))
                ? Path.Combine(_neutraledRoot!, "live")
                : _neutraledRoot ?? AppContext.BaseDirectory,
        };
        if (dlg.ShowDialog(ParentForm) != DialogResult.OK) return;
        OpenPath(dlg.FileName);
    }

    /// <summary>
    /// Opens a specific file (used by both file-tree double-click and Ctrl+O).
    /// <paramref name="readOnly"/>=true opens vanilla code: the editor is read-only, it does not take part in script dirty state, and Ctrl+S refuses to write.
    /// </summary>
    public void OpenPath(string path, bool readOnly = false, int goToLine = 0)
    {
        if (!ConfirmDiscard(ParentForm)) return;
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            _editor.ReadOnly = readOnly;
            _editor.Text = text;
            _currentFile = readOnly ? null : path;
            _readOnlyPath = readOnly ? path : null;
            if (goToLine > 0) _editor.GoToLine(goToLine);
            StatusChanged?.Invoke(readOnly
                ? "已打开原版代码（只读，来自 data.win）：" + Path.GetFileName(path) + $"（{text.Length} 字符）"
                : "已打开 " + path + $"（{text.Length} 字符）");
            _editor.FocusEditor();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ParentForm, "打开失败：\n" + ex.Message, "代码工作区", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Saves to the given path; with an empty path, shows Save As. Returns whether it actually wrote. Vanilla code (read-only) is always refused.</summary>
    public bool Save(string? path)
    {
        if (_editor.ReadOnly)
        {
            StatusChanged?.Invoke("原版代码是只读的（来自 data.win）：Ctrl+S 没有写盘，也没有改 data.win");
            return false;
        }
        if (string.IsNullOrEmpty(path))
        {
            using var dlg = new SaveFileDialog
            {
                Title = "保存脚本",
                Filter = "NTL 脚本 (*.ntl)|*.ntl|GML 脚本 (*.gml)|*.gml|JSON (*.json)|*.json|所有文件 (*.*)|*.*",
                FileName = "script.ntl",
                InitialDirectory = Directory.Exists(Path.Combine(_neutraledRoot ?? "", "live"))
                    ? Path.Combine(_neutraledRoot!, "live")
                    : _neutraledRoot ?? AppContext.BaseDirectory,
            };
            if (dlg.ShowDialog(ParentForm) != DialogResult.OK) return false;
            path = dlg.FileName;
        }
        try
        {
            File.WriteAllText(path, _editor.Text, new UTF8Encoding(false));
            _currentFile = path;
            _editor.Dirty = false;
            StatusChanged?.Invoke("已保存 " + path);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ParentForm, "保存失败：\n" + ex.Message, "代码工作区", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>Asks once when there are unsaved changes. Returns false = user cancelled (the caller should abort).</summary>
    public bool ConfirmDiscard(IWin32Window? owner)
    {
        if (!_editor.Dirty) return true;
        var r = MessageBox.Show(owner, "当前脚本有未保存的改动，要保存吗？", "代码工作区",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Yes) return Save(_currentFile);
        _editor.Dirty = false;
        return true;
    }

    /// <summary>Hot reload: writes &lt;Neutraled&gt;\reload.flag as studio did; the game reloads live scripts on its next frame.</summary>
    public void RequestHotReload()
    {
        if (string.IsNullOrEmpty(_neutraledRoot))
        {
            StatusChanged?.Invoke("热重载不可用：没找到 Neutraled 目录");
            return;
        }
        try
        {
            var flag = Path.Combine(_neutraledRoot, "reload.flag");
            File.WriteAllText(flag, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), new UTF8Encoding(false));
            StatusChanged?.Invoke("已请求热重载（写了 " + flag + "）");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke("热重载失败：" + ex.Message);
        }
    }

    private void OpenNeutraledDir()
    {
        var dir = _neutraledRoot ?? _gameRoot;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            StatusChanged?.Invoke("目录不存在");
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", '"' + dir + '"') { UseShellExecute = true }); }
        catch { }
    }

    // ------------------------------------------------------------------ log

    /// <summary>Path of dr-api.log (the game-side log, same as studio).</summary>
    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DELTARUNE", "Neutraled", "dr-api.log");

    /// <summary>Reads the log tail (last maxLines lines); returns an empty string if the file does not exist.</summary>
    public static string ReadLogTail(int maxLines = 300)
    {
        try
        {
            var path = LogPath;
            if (!File.Exists(path)) return "";
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var keep = new Queue<string>(maxLines);
            using var reader = new StreamReader(fs, Encoding.UTF8, true);
            while (reader.ReadLine() is { } line)
            {
                keep.Enqueue(line);
                if (keep.Count > maxLines) keep.Dequeue();
            }
            return string.Join(Environment.NewLine, keep);
        }
        catch { return ""; }
    }

    private void PollLog()
    {
        var text = ReadLogTail();
        if (text == _logText) return;
        _logText = text;
        // Do not interrupt the user scrolling up: auto-scroll to the bottom only when the scrollbar is already at the bottom.
        bool atBottom = _log.TextLength == 0 || IsLogAtBottom();
        _log.Text = text;
        if (atBottom && _log.Visible) _log.SelectionStart = _log.TextLength;
    }

    private bool IsLogAtBottom()
    {
        try
        {
            var end = _log.GetPositionFromCharIndex(_log.TextLength);
            return end.Y <= _log.ClientSize.Height + 4;
        }
        catch { return true; }
    }

    private void UpdateFileLabel(string message)
    {
        var shown = _currentFile ?? _readOnlyPath;
        _fileLabel.Text = shown == null
            ? "未打开文件"
            : (_readOnlyPath != null ? "原版 · " : "") + Path.GetFileName(shown);
        _fileLabel.ForeColor = !_editor.ReadOnly && _editor.Dirty ? Theme.Orange : Theme.TextDim;
        _tips.SetToolTip(_fileLabel, _readOnlyPath != null
            ? "原版代码（只读，来自 data.win）：" + _readOnlyPath
            : _currentFile ?? "还没有打开脚本");
    }
}
