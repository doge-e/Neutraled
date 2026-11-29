using System.Text.Json.Nodes;

namespace Neutraled.Studio;

public sealed class MainForm : Form
{
    private readonly TreeView _tree = new();
    private readonly CodeEditor _editor = new();
    private readonly RichTextBox _log = new();
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _statusText = new();
    private readonly System.Windows.Forms.Timer _logTimer = new();
    private readonly ToolStripComboBox _langCombo = new();
    private readonly ToolStripComboBox _chapterCombo = new();
    private readonly ToolStripLabel _chapterLabel = new();
    private readonly List<(ToolStripButton Btn, string Key)> _localizedButtons = new();
    private readonly TreeNode _nodeLive = new();
    private readonly TreeNode _nodeMods = new();
    private readonly TreeNode _nodeDocs = new();
    private string? _currentFile;
    private bool _dirty;
    private bool _suppressTreeSelect;   // Suppress AfterSelect while refreshing the file tree / restoring the selection, so opening a file is not triggered by accident
    private TreeNode? _lastTreeFile;      // Last successfully opened tree node (the selection is restored when the unsaved-changes prompt is cancelled)

    public MainForm()
    {
        Localizer.MigrateLegacy(Program.NeutraledRoot);   // C4 P1-5: legacy gui_lang.txt is merged into config.json.lang and then archived
        Localizer.Load(Program.NeutraledRoot);            // shares config.json's lang with ntl-gui (single source of truth)

        Text = Localizer.T("Neutraled Studio — DELTARUNE Mod 编辑器");
        Width = 1280; Height = 800; MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;

        // ---------- Toolbar ----------
        var toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4) };
        void Btn(string text, Action act)
        {
            var b = new ToolStripButton(Localizer.T(text));
            b.Click += (_, _) => act();
            toolbar.Items.Add(b);
            _localizedButtons.Add((b, text));   // remember the original key; ApplyLocalizedTexts re-applies it on a language switch
        }
        Btn("新建", NewFile);
        Btn("打开", OpenFileDialogPick);
        Btn("保存", () => SaveFile(false));
        toolbar.Items.Add(new ToolStripSeparator());
        // STU-02: the deploy target no longer silently falls back to root — the toolbar offers a chapter picker; it defaults to root and passes --chapter explicitly on deploy.
        _chapterLabel.Text = Localizer.T("章节");
        toolbar.Items.Add(_chapterLabel);
        _chapterCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _chapterCombo.AutoSize = false;
        _chapterCombo.Width = 110;
        _chapterCombo.ToolTipText = Localizer.T("部署章节");
        _chapterCombo.Items.AddRange(new object[] { "root", "chapter1", "chapter2", "chapter3", "chapter4", "chapter5", "all" });   // ntl:chapter4-ok explicit chapter list
        _chapterCombo.SelectedIndex = 0;
        toolbar.Items.Add(_chapterCombo);
        Btn("部署当前章节", () => _ = DeployAsync());
        Btn("启动游戏", () => _ = Program.LaunchGameAsync(Log));
        Btn("热重载 live", HotReload);
        toolbar.Items.Add(new ToolStripSeparator());
        Btn("补全 (Ctrl+Space)", () => { _editor.Focus(); _editor.ShowCompletion(); Log(Localizer.T("已触发补全列表")); });
        Btn("刷新文件树", RefreshTree);
        Btn("打开 mod 目录", () => OpenInExplorer(Program.ModsRoot));
        Btn("打开 live 目录", () => OpenInExplorer(Program.LiveRoot));

        // Language switch (right end of the toolbar; the two item labels are fixed and not translated)
        _langCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _langCombo.AutoSize = false;   // otherwise ToolStrip stretches to its content (about 121px)
        _langCombo.Width = 80;
        _langCombo.Alignment = ToolStripItemAlignment.Right;
        _langCombo.Items.AddRange(new object[] { "中文", "English" });
        _langCombo.SelectedIndex = Localizer.Current == "en" ? 1 : 0;
        _langCombo.SelectedIndexChanged += (_, _) =>
        {
            Localizer.Current = _langCombo.SelectedIndex == 1 ? "en" : "zh";
            Localizer.SaveConfigLang(Program.NeutraledRoot);   // config.json.lang = single source of truth
            ApplyLocalizedTexts();
        };
        toolbar.Items.Add(_langCombo);

        // ---------- File tree ----------
        _tree.Dock = DockStyle.Left;
        _tree.Width = 240;
        _tree.HideSelection = false;
        _tree.AfterSelect += (_, _) =>
        {
            if (_suppressTreeSelect) return;
            if (_tree.SelectedNode?.Tag is string p && File.Exists(p))
            {
                if (!ConfirmDiscardChanges()) { RestoreTreeSelection(); return; }
                OpenPath(p, confirmDiscard: false);
                _lastTreeFile = _tree.SelectedNode;
            }
        };

        // ---------- Editor ----------
        var editorHost = new Panel { Dock = DockStyle.Fill };
        editorHost.Controls.Add(_editor);
        editorHost.Controls.Add(_editor.Gutter);
        _editor.Dock = DockStyle.Fill;
        _editor.StatusChanged += s => _statusText.Text = s;

        // ---------- Log ----------
        _log.Dock = DockStyle.Bottom;
        _log.Height = 200;
        _log.ReadOnly = true;
        _log.Font = new Font("Consolas", 9.5F);
        _log.BackColor = Color.FromArgb(30, 30, 30);
        _log.ForeColor = Color.Gainsboro;
        _log.BorderStyle = BorderStyle.FixedSingle;

        _status.Items.Add(_statusText);
        _statusText.Text = Localizer.T("就绪");

        Controls.Add(editorHost);
        Controls.Add(_log);
        Controls.Add(_tree);
        Controls.Add(toolbar);
        Controls.Add(_status);

        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { SaveFile(false); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.O) { OpenFileDialogPick(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5) { _ = DeployAsync(); e.Handled = true; }
            else if (e.KeyCode == Keys.F6) { HotReload(); e.Handled = true; }
        };

        Load += (_, _) =>
        {
            ApplyLocalizedTexts();
            Log(Localizer.T("游戏根: {0}", Program.GameRoot));
            RefreshTree();
            LoadSymbols();
            if (Program.SelfTest) RunSelfTest();
            _logTimer.Interval = 2000;
            _logTimer.Tick += (_, _) => RefreshGameLog();
            _logTimer.Start();
        };
        FormClosing += (_, e) =>
        {
            // STU-08: three explicit choices (save and exit / exit without saving / cancel) instead of a vague yes/no.
            if (!_dirty) return;
            var r = MessageBox.Show(this,
                Localizer.T("当前文件未保存。\n\n是 = 保存并退出\n否 = 不保存退出\n取消 = 返回编辑器"),
                "Neutraled Studio", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (r == DialogResult.Cancel) { e.Cancel = true; return; }
            if (r == DialogResult.Yes && !SaveFile(true)) e.Cancel = true;
        };
    }

    /// <summary>Re-applies the persistent UI text for the current language: window title / toolbar buttons / file tree nodes / status bar.</summary>
    private void ApplyLocalizedTexts()
    {
        RefreshTitle();
        _chapterLabel.Text = Localizer.T("章节");
        foreach (var (b, key) in _localizedButtons) b.Text = Localizer.T(key);
        _nodeLive.Text = Localizer.T("live（运行时脚本）");
        _nodeMods.Text = Localizer.T("mods（编译期 mod）");
        _nodeDocs.Text = Localizer.T("docs（文档）");
        _statusText.Text = Localizer.T("就绪");
    }

    /// <summary>Renders the window title from the current state (same rules as NewFile / OpenPath / SaveFile).</summary>
    private void RefreshTitle()
    {
        // STU-05: the title carries a * while unsaved; it disappears after save / open.
        var name = _currentFile != null ? Path.GetFileName(_currentFile) : Localizer.T("未命名");
        if (_dirty) name += "*";
        Text = (_currentFile != null || _dirty)
            ? Localizer.T("Neutraled Studio — {0}", name)
            : Localizer.T("Neutraled Studio — DELTARUNE Mod 编辑器");
    }

    /// <summary>Self-test: verifies completion / highlighting / the symbol table (no manual interaction needed).</summary>
    private void RunSelfTest()
    {
        try
        {
            Log(Localizer.T("===== 自检开始 ====="));
            _editor.Text = "snd_play(1, 1, 1);\n// comment\nlet x = 42;\nexample.hello();";
            _editor.Highlight();
            Log(Localizer.T("高亮: OK（4 行脚本）"));

            _editor.Select(3, 0);
            _editor.ShowCompletion();
            var n = _editor.CompletionCount;
            var sample = string.Join(", ", _editor.CompletionItems.Take(6));
            Log(Localizer.T("补全: 候选 {0} 项  样例: {1}", n, sample));
            _editor.AcceptCompletion();
            Log(Localizer.T("接受补全后首行: {0}", _editor.Lines.FirstOrDefault() ?? ""));

            Log(Localizer.T("===== 自检结束 ====="));
        }
        catch (Exception ex) { Log(Localizer.T("[自检错误] {0}", ex.Message)); }
    }

    // ---------- Log ----------
    private void Log(string s)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(s)); return; }
        _log.AppendText(s + Environment.NewLine);
    }

    private void RefreshGameLog()
    {
        var tail = Program.ReadGameLog(60);
        if (string.IsNullOrEmpty(tail)) return;
        // Append only when it changed
        var lastLine = tail.Split('\n').LastOrDefault()?.Trim() ?? "";
        if (lastLine.Length > 0 && !_log.Text.EndsWith(lastLine))
        {
            var lines = tail.Split('\n');
            var add = lines.TakeLast(3).Where(l => l.Trim().Length > 0);
            foreach (var l in add) _log.AppendText(Localizer.T("[游戏] {0}", l.Trim()) + Environment.NewLine);
        }
    }

    // ---------- File tree ----------
    private void RefreshTree()
    {
        // STU-04: record expanded paths + the current selection before rebuilding and restore them afterwards; otherwise every refresh loses the expansion state.
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_tree.Nodes.Count > 0) CollectExpanded(_tree.Nodes[0], expanded);
        var selectedPath = _tree.SelectedNode?.Tag as string;

        _suppressTreeSelect = true;
        _tree.BeginUpdate();
        try
        {
            _tree.Nodes.Clear();
            var root = new TreeNode("Neutraled") { Tag = Program.NeutraledRoot };
            AddDir(root, Program.LiveRoot, Localizer.T("live（运行时脚本）"), _nodeLive);
            AddDir(root, Program.ModsRoot, Localizer.T("mods（编译期 mod）"), _nodeMods);
            var docs = Path.Combine(Program.NeutraledRoot, "docs");
            if (Directory.Exists(docs)) AddDir(root, docs, Localizer.T("docs（文档）"), _nodeDocs);
            root.Expand();   // the root node is always expanded (same as the old behaviour)
            _tree.Nodes.Add(root);
            RestoreExpanded(root, expanded);
            if (!string.IsNullOrEmpty(selectedPath))
            {
                var hit = FindNodeByTag(root, selectedPath);
                if (hit != null)
                {
                    _tree.SelectedNode = hit;
                    _lastTreeFile = File.Exists(selectedPath) ? hit : null;
                    hit.EnsureVisible();
                }
                else _lastTreeFile = null;
            }
            else _lastTreeFile = null;
        }
        finally
        {
            _tree.EndUpdate();
            _suppressTreeSelect = false;
        }
        Log(Localizer.T("文件树已刷新（live: {0}）", Program.LiveRoot));
    }

    private static void CollectExpanded(TreeNode node, HashSet<string> expanded)
    {
        if (node.IsExpanded && node.Tag is string p && p.Length > 0) expanded.Add(p);
        foreach (TreeNode child in node.Nodes) CollectExpanded(child, expanded);
    }

    private static void RestoreExpanded(TreeNode node, HashSet<string> expanded)
    {
        if (node.Tag is string p && expanded.Contains(p)) node.Expand();
        foreach (TreeNode child in node.Nodes) RestoreExpanded(child, expanded);
    }

    private static TreeNode? FindNodeByTag(TreeNode node, string tag)
    {
        if (node.Tag is string p && string.Equals(p, tag, StringComparison.OrdinalIgnoreCase)) return node;
        foreach (TreeNode child in node.Nodes)
        {
            var hit = FindNodeByTag(child, tag);
            if (hit != null) return hit;
        }
        return null;
    }

    private void RestoreTreeSelection()
    {
        _suppressTreeSelect = true;
        try
        {
            _tree.SelectedNode = _lastTreeFile != null && _lastTreeFile.TreeView == _tree ? _lastTreeFile : null;
        }
        finally { _suppressTreeSelect = false; }
    }

    private void AddDir(TreeNode parent, string dir, string label, TreeNode? reuse = null)
    {
        if (!Directory.Exists(dir)) return;
        var node = reuse ?? new TreeNode();
        node.Text = label;
        node.Tag = dir;
        node.Nodes.Clear();
        foreach (var sub in Directory.GetDirectories(dir).OrderBy(x => x))
            AddDir(node, sub, Path.GetFileName(sub));
        foreach (var f in Directory.GetFiles(dir, "*.ntl").Concat(Directory.GetFiles(dir, "*.gml"))
                     .Concat(Directory.GetFiles(dir, "*.json")).OrderBy(x => x))
            node.Nodes.Add(new TreeNode(Path.GetFileName(f)) { Tag = f });
        parent.Nodes.Add(node);
    }

    // ---------- File operations ----------

    /// <summary>STU-01: confirm unsaved changes before replacing the editor content: yes = save, no = discard, cancel = abort.</summary>
    private bool ConfirmDiscardChanges()
    {
        if (!_dirty) return true;
        var r = MessageBox.Show(this, Localizer.T("当前文件有未保存修改，是否保存？"),
            "Neutraled Studio", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (r == DialogResult.Yes) return SaveFile(true);
        return r == DialogResult.No;
    }

    private void NewFile()
    {
        if (!ConfirmDiscardChanges()) return;
        _editor.Text = Localizer.T("// 新的 NTL Script\n// 保存到 Neutraled/live/<ModName>/*.ntl 即可被运行时加载\n\nlog(\"hello from NTL Script\");\n");
        _currentFile = null;
        _dirty = true;
        _suppressTreeSelect = true;
        try { _tree.SelectedNode = null; } finally { _suppressTreeSelect = false; }
        _lastTreeFile = null;
        RefreshTitle();
    }

    private void OpenFileDialogPick()
    {
        using var ofd = new OpenFileDialog
        {
            Filter = Localizer.T("NTL/GML 脚本|*.ntl;*.gml|GML|*.gml|JSON|*.json|所有文件|*.*"),
            InitialDirectory = Directory.Exists(Program.LiveRoot) ? Program.LiveRoot : Program.NeutraledRoot
        };
        if (ofd.ShowDialog(this) == DialogResult.OK) OpenPath(ofd.FileName);
    }

    private void OpenPath(string path, bool confirmDiscard = true)
    {
        if (confirmDiscard && !ConfirmDiscardChanges()) return;
        try
        {
            _editor.Text = File.ReadAllText(path);
            _currentFile = path;
            _dirty = false;
            RefreshTitle();
            _editor.Highlight();
            Log(Localizer.T("已打开: {0}", path));
            if (_tree.SelectedNode?.Tag is string p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
                _lastTreeFile = _tree.SelectedNode;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Neutraled Studio"); }
    }

    private bool SaveFile(bool silent)
    {
        if (_currentFile == null)
        {
            using var sfd = new SaveFileDialog
            {
                Filter = Localizer.T("NTL/GML 脚本|*.ntl;*.gml|GML|*.gml|JSON|*.json|所有文件|*.*"),
                InitialDirectory = Directory.Exists(Program.LiveRoot) ? Program.LiveRoot : Program.NeutraledRoot,
                FileName = "script.ntl"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return false;
            _currentFile = sfd.FileName;
        }
        try
        {
            File.WriteAllText(_currentFile, _editor.Text);
            _dirty = false;
            if (!silent) Log(Localizer.T("已保存: {0}", _currentFile));
            RefreshTitle();
            return true;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Neutraled Studio"); return false; }
    }

    // ---------- Actions ----------

    /// <summary>Deploy target currently selected in the toolbar (root / chapter1..5 / all).</summary>
    private string SelectedChapter() => _chapterCombo.SelectedItem as string ?? "root";

    private async Task DeployAsync()
    {
        // STU-06: do not continue deploying when the save dialog is cancelled.
        if (_dirty && !SaveFile(true)) return;
        var chapter = SelectedChapter();
        Log(Localizer.T("===== 部署中（先关闭游戏）====="));
        Log(Localizer.T("部署章节: {0}", chapter));
        // STU-02: pass the toolbar chapter to the builder explicitly instead of a bare --deploy (which defaults to root).
        var rc = await Program.RunBuilderAsync("--deploy --chapter " + chapter, Log);
        Log(rc == 0 ? Localizer.T("部署完成 ✓") : Localizer.T("部署失败（退出码 {0}）", rc));
    }

    private void HotReload()
    {
        if (_dirty && !SaveFile(true)) return;
        Program.RequestHotReload();
        Log(Localizer.T("已请求热重载（游戏内下帧生效；若未运行请先启动游戏）"));
    }

    private void OpenInExplorer(string path)
    {
        // STU-07: a missing directory or a failed open must be reported; do not swallow it silently in try/catch.
        if (!Directory.Exists(path))
        {
            Log(Localizer.T("目录不存在: {0}", path));
            MessageBox.Show(this, Localizer.T("目录不存在: {0}", path), "Neutraled Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try { System.Diagnostics.Process.Start("explorer.exe", path); }
        catch (Exception ex)
        {
            Log(Localizer.T("[错误] 无法打开目录 {0}: {1}", path, ex.Message));
            MessageBox.Show(this, Localizer.T("无法打开目录: {0}", ex.Message), "Neutraled Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ---------- Symbol table (auto-completion) ----------
    private void LoadSymbols()
    {
        var list = new List<string>(Syntax.Builtins);
        try
        {
            if (File.Exists(Program.ApiRegistry))
            {
                var j = JsonNode.Parse(File.ReadAllText(Program.ApiRegistry));
                if (j?["original"]?["functions"] is JsonArray fns)
                    foreach (var f in fns) { var s = f?.ToString(); if (!string.IsNullOrEmpty(s)) list.Add(s); }
                if (j?["original"]?["objects"] is JsonArray objs)
                    foreach (var o in objs) { var s = o?.ToString(); if (!string.IsNullOrEmpty(s)) list.Add(s); }
                if (j?["mods"] is JsonArray mods)
                {
                    foreach (var m in mods)
                    {
                        var ns = m?["ns"]?.ToString();
                        if (string.IsNullOrEmpty(ns)) continue;
                        if (m?["functions"] is JsonArray mf)
                            foreach (var fn in mf) { var n = fn?["Name"]?.ToString(); if (!string.IsNullOrEmpty(n)) list.Add(ns + "." + n); }
                        if (m?["constants"] is JsonArray mc)
                            foreach (var c in mc) { var n = c?["Name"]?.ToString(); if (!string.IsNullOrEmpty(n)) list.Add(ns + "." + n); }
                    }
                }
            }
            _editor.SetSymbols(list);
            Log(Localizer.T("符号表已加载: {0} 项（Ctrl+Space 触发补全）", list.Distinct().Count()));
        }
        catch (Exception ex) { Log(Localizer.T("[警告] 符号表加载失败: {0}", ex.Message)); }
    }
}
