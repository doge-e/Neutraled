using System.Diagnostics;
using System.Text.Json;

namespace Neutraled.Gui;

public sealed class MainForm : Form
{
    private readonly ComboBox _chapterCombo = new();
    private readonly ComboBox _langCombo = new();
    private readonly ListView _modList = new();
    private readonly TextBox _logBox = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _status = new();
    private readonly Label _lblChapter = new();
    private readonly Button _btnRefresh = new();
    private readonly Button _btnDeploy = new();
    private readonly Button _btnDeployLaunch = new();
    private readonly Button _btnRestore = new();
    private readonly Button _btnImport = new();
    private readonly Button _btnOnline = new();
    private readonly Button _btnUpdates = new();
    private readonly Button _btnAll = new();
    private readonly Button _btnExportLog = new();
    private readonly Label _deployState = new();
    private readonly Label _modDetail = new();
    private readonly Button _btnEnhance = new();
    private readonly Button _btnCache = new();
    private readonly Button _btnTools = new();
    private readonly Button _btnDiag = new();
    private readonly Button _btnInterop = new();
    private readonly Button _btnPerm = new();
    private readonly Button _btnKristal = new();
    private bool _busy;
    private bool _refreshingMods;
    /// <summary>JSON options for writing mod.json: escaping **must** be relaxed (CLAUDE.md hard pitfall 15: GML's json_parse
    /// cannot swallow \uXXXX escapes, so one Chinese character in description escaped as \u6E90 makes the whole file fail to parse and the mod is silently skipped).
    /// The default Encoder escapes all non-ASCII — reproduced on a real machine on 2026-10-31: [live] mod.json parse failed.</summary>
    private static readonly JsonSerializerOptions ModJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    /// <summary>Cancellation source for the "restore after exit" wait task (C4 P0-3). Re-deploying or restoring manually must be able to cancel the previous wait.</summary>
    private CancellationTokenSource? _autoRestoreCts;
    /// <summary>UX-31: second-confirmation state for fast deploy (prompted once on the first check; not shown again in this session once confirmed).</summary>
    private static bool _fastDeployConfirmed;
    private bool _suppressFastToggle;

    private sealed class ModRow
    {
        public string Path = "";
        public string Id = "";
        public string Name = "";
        public string Author = "";
        public string Chapter = "";
        public string Version = "1.0.0";
        public bool Enabled = true;
    }

    public MainForm()
    {
        Localizer.MigrateLegacy(Program.NeutraledRoot);   // C4 P1-5: legacy gui_lang.txt is merged into config.json.lang and then archived
        Localizer.Load(Program.NeutraledRoot);
        DeployOptions.Load(Program.NeutraledRoot);   // Fast deploy (Neutraled/gui_deploy.txt)

        Text = Localizer.T("Neutraled — DELTARUNE Mod 管理器");
        // GUI-M01: at 900x620 the bottom "Cache / Toolbox" and top "Permissions / Kristal" buttons are always clipped (the rightmost control reaches x≈1128).
        // Minimum size is tightened to the actual content width, 1190x700 (AutoScroll is kept, so larger DPI/fonts can still be reached by scrolling).
        Width = 1190; Height = 740; MinimumSize = new Size(1190, 700);
        StartPosition = FormStartPosition.CenterScreen;

        // GUI-M01: when the window shrinks to MinimumSize(900x620), the top/bottom buttons are clipped on the right.
        // Both panels are now horizontally scrollable (content min width = the actual rightmost control) and slightly taller so the scrollbar does not cover the buttons;
        // this way every button is reachable by scrolling in a small window, with no need to rework the whole layout.
        var topPanel = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(8), AutoScroll = true, AutoScrollMinSize = new Size(1030, 0) };
        _lblChapter.Text = Localizer.T("章节:"); _lblChapter.Left = 8; _lblChapter.Top = 14; _lblChapter.Width = 50; _lblChapter.AutoSize = false;
        _chapterCombo.Left = 60; _chapterCombo.Top = 10; _chapterCombo.Width = 150;
        _chapterCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        // C4 P0-2: the default target is now root (it used to be chapter4, so a bare click on [Deploy] deployed chapter 4 for no reason; see A3 F01).
        _chapterCombo.Items.AddRange(new object[] { "root", "chapter1", "chapter2", "chapter3", "chapter4", "chapter5", "all" });   // ntl:chapter4-ok explicit chapter list
        _chapterCombo.SelectedIndex = 0;
        _btnRefresh.Text = Localizer.T("刷新"); _btnRefresh.Left = 222; _btnRefresh.Top = 9; _btnRefresh.Width = 70;
        _btnRefresh.Click += async (_, _) => await RefreshModsAsync();

        _langCombo.Left = 306; _langCombo.Top = 10; _langCombo.Width = 100;
        _langCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _langCombo.Items.AddRange(new object[] { "Chinese", "English" });
        _langCombo.SelectedIndex = Localizer.Current == "en" ? 1 : 0;
        _langCombo.SelectedIndexChanged += (_, _) =>
        {
            Localizer.Current = _langCombo.SelectedIndex == 1 ? "en" : "zh";
            SaveConfigLang(Localizer.Current);   // config.json.lang = the single source of truth for language (in-game language and the GUI share one switch)
            ApplyLocalizedTexts();
        };
        _chapterCombo.SelectedIndexChanged += (_, _) => UpdateDeployState();

        _deployState.Left = 416; _deployState.Top = 14; _deployState.Width = 200; _deployState.AutoSize = false;
        _deployState.ForeColor = Color.DimGray;

        _btnEnhance.Text = Localizer.T("增强选项"); _btnEnhance.Left = 624; _btnEnhance.Top = 9; _btnEnhance.Width = 110;
        _btnDiag.Text = Localizer.T("诊断"); _btnDiag.Left = 742; _btnDiag.Top = 9; _btnDiag.Width = 70;
        _btnInterop.Text = Localizer.T("联动"); _btnInterop.Left = 818; _btnInterop.Top = 9; _btnInterop.Width = 60;
        _btnInterop.Click += async (_, _) => await ShowInteropDialogAsync();
        topPanel.Controls.Add(_btnInterop);
        _btnPerm.Text = Localizer.T("权限"); _btnPerm.Left = 884; _btnPerm.Top = 9; _btnPerm.Width = 60;
        _btnPerm.Click += (_, _) => ShowPermissionsDialog();
        topPanel.Controls.Add(_btnPerm);
        // Kristal is a proper noun, the same in both languages (kept hard-coded)
        _btnKristal.Text = "Kristal"; _btnKristal.Left = 950; _btnKristal.Top = 9; _btnKristal.Width = 70;
        _btnKristal.Click += (_, _) => ShowKristalDialog();   // UX-12: the method is async internally and reports a verdict based on the exit code
        topPanel.Controls.Add(_btnKristal);
        _btnDiag.Click += (_, _) => ShowDiagnosticsDialog();
        topPanel.Controls.Add(_btnDiag);
        _btnEnhance.Click += (_, _) => ShowEnhanceDialog();

        topPanel.Controls.AddRange(new Control[] { _lblChapter, _chapterCombo, _btnRefresh, _langCombo, _deployState, _btnEnhance });

        _modList.Dock = DockStyle.Fill;
        _modList.View = View.Details;
        _modList.CheckBoxes = true;
        _modList.FullRowSelect = true;
        _modList.GridLines = true;
        _modList.Columns.Add("Mod", 300);
        _modList.Columns.Add("ID", 220);
        _modList.Columns.Add(Localizer.T("作者"), 130);
        _modList.Columns.Add(Localizer.T("章节"), 90);
        _modList.Columns.Add(Localizer.T("状态"), 80);
        // GUI-I05: context menu / double-click to toggle enabled / column-header sorting (the old implementation only had checkboxes and a column-header click did nothing).
        var modMenu = new ContextMenuStrip();
        modMenu.Items.Add(Localizer.T("启用 / 禁用"), null, async (_, _) => await ToggleSelectedModsAsync());
        modMenu.Items.Add(Localizer.T("打开所在文件夹"), null, (_, _) => OpenSelectedModFolder());
        modMenu.Items.Add(Localizer.T("查看 mod.json"), null, (_, _) => ShowSelectedModJson());
        _modList.ContextMenuStrip = modMenu;
        _modList.DoubleClick += async (_, _) => await ToggleSelectedModsAsync();
        _modList.ColumnClick += (_, e) => SortModsByColumn(e.Column);
        _modList.ItemChecked += (_, e) =>
        {
            // Checking/unchecking writes the mod.json "enabled" flag immediately (the old code only wrote it when "Deploy / Deploy & Launch" was clicked,
            // via ApplyCheckedState, so a user who checked a box and then launched straight from Steam, a launch bat, or the in-game "redeploy and restart"
            // never had the checkbox written to the file, and the builder scan (which only accepts enabled != false) skipped the mod,
            // which looked like "it says enabled but has no effect").
            if (_busy || _refreshingMods || e.Item.Tag is not ModRow row) return;
            if (row.Enabled == e.Item.Checked) return;
            if (SaveModEnabled(row, e.Item.Checked))
            {
                e.Item.SubItems[4].Text = row.Enabled ? Localizer.T("启用") : Localizer.T("禁用");
                _status.Text = Localizer.T("启用状态已保存；点【部署】或【部署并启动】后生效");
            }
            NotifyConfigChanged();   // Notify "takes effect after a game restart" when the config changes
        };

        var btnPanel = new Panel { Dock = DockStyle.Bottom, Height = 66, Padding = new Padding(8), AutoScroll = true, AutoScrollMinSize = new Size(1150, 0) };
        void Style(Button b, string text, int left, int width) { b.Text = text; b.Left = left; b.Top = 8; b.Width = width; b.Height = 30; }
        Style(_btnDeploy, Localizer.T("部署"), 8, 90);
        Style(_btnDeployLaunch, Localizer.T("部署并启动"), 106, 120);
        Style(_btnRestore, Localizer.T("恢复原版"), 234, 110);
        Style(_btnImport, Localizer.T("导入旧 mod"), 352, 120);
        Style(_btnOnline, Localizer.T("在线获取"), 480, 100);
        Style(_btnUpdates, Localizer.T("检查更新"), 588, 100);
        Style(_btnAll, Localizer.T("部署全部"), 696, 100);
        Style(_btnExportLog, Localizer.T("导出日志"), 804, 100);
        Style(_btnCache, Localizer.T("缓存管理"), 912, 100);
        Style(_btnTools, Localizer.T("工具箱"), 1018, 110);
        _btnTools.Click += (_, _) => ShowToolboxDialog();
        btnPanel.Controls.Add(_btnTools);
        _btnCache.Click += async (_, _) => await ShowCacheDialogAsync();
        _btnAll.Click += async (_, _) => await DeployAllAsync();
        _btnExportLog.Click += (_, _) => ExportLog();
        _btnDeploy.Click += async (_, _) => await DeployAsync(false);
        _btnDeployLaunch.Click += async (_, _) => await DeployAsync(true);
        _btnRestore.Click += async (_, _) => await RestoreAsync();
        _btnImport.Click += async (_, _) => await ImportAsync();
        _btnOnline.Click += async (_, _) => await OnlineAsync();
        _btnUpdates.Click += async (_, _) => await CheckUpdatesAsync();
        btnPanel.Controls.AddRange(new Control[] { _btnDeploy, _btnDeployLaunch, _btnRestore, _btnImport, _btnOnline, _btnUpdates, _btnAll, _btnExportLog, _btnCache });

        var bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 220 };
        _progress.Dock = DockStyle.Top; _progress.Height = 16; _progress.Style = ProgressBarStyle.Continuous;
        _status.Dock = DockStyle.Top; _status.Height = 20;
        _logBox.Multiline = true; _logBox.ScrollBars = ScrollBars.Vertical; _logBox.ReadOnly = true;
        _logBox.Dock = DockStyle.Fill; _logBox.Font = new Font("Consolas", 9);
        bottomPanel.Controls.Add(_logBox); bottomPanel.Controls.Add(_status); bottomPanel.Controls.Add(_progress);

        var detailPanel = new Panel { Dock = DockStyle.Bottom, Height = 96, Padding = new Padding(10, 6, 10, 6) };
        _modDetail.Dock = DockStyle.Fill;
        _modDetail.Font = new Font("Consolas", 9);
        _modDetail.ForeColor = Color.FromArgb(40, 40, 40);
        detailPanel.Controls.Add(_modDetail);
        _modList.SelectedIndexChanged += (_, _) => ShowModDetail();

        Controls.Add(_modList);
        Controls.Add(detailPanel);
        Controls.Add(bottomPanel);
        Controls.Add(btnPanel);
        Controls.Add(topPanel);

        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            await ImportPathsAsync(files);
        };

        Load += async (_, _) =>
        {
            ApplyLocalizedTexts();
            Log(Localizer.T("游戏根: {0}", Program.GameRoot));
            Log(Localizer.T("部署加速档: {0}（工具箱里可改）", DeployOptions.FastDeploy ? "on" : "off"));
            if (!File.Exists(Path.Combine(Program.GameRoot, "DELTARUNE.exe")))
                Log(Localizer.T("[警告] 未检测到 DELTARUNE.exe —— 请把整个 Neutraled 文件夹放到游戏根目录下运行"));

            // ★ Repair a dangling save link once when the manager opens: after the player deletes Neutraled/saves/<name>/, the link points at nothing,
            //   and starting the game **while the link dangles** breaks GM's whole file subsystem (even absolute-path writes fail, and silently),
            //   in-game self-healing is impossible by then — it has to be fixed before the game process starts (see the RepairSaveLinks comment in the builder).
            _ = Task.Run(async () =>
            {
                try { await Program.RunBuilderAsync("--repair-saves", s => Log("  " + s.TrimEnd())); }
                catch { }
            });

            // ★ Also confirm the "watcher" is running: launch requests for external chapters such as Kristal (launch-request.json)
            //   are consumed only by the watcher — the game has no built-in "spawn a process" function, so with no watcher running
            //   the player only sees a hint when picking an external chapter. Idempotent: --ensure-watcher does nothing when one is already running,
            //   and it does not start at all when no external chapter is configured (see WatchAutostart.EnsureWatcherIfNeeded in the builder).
            _ = Task.Run(async () =>
            {
                try { await Program.RunBuilderAsync("--ensure-watcher", s => Log("  " + s.TrimEnd())); }
                catch { }
            });

            await RefreshModsAsync();
            CheckDeploySessionBanner();
            RefreshAlerts();   // C4 P1-12: the first run only builds a baseline; old errors are not reported as new alerts
        };
    }

    /// <summary>Refresh the texts of all persistent controls for the current language (called at startup and after a language switch; applies immediately).
    /// Dialogs such as Toolbox and Enhancements are created fresh each time they open (BuildToolboxDialog / ShowEnhanceDialog call T() while constructing),
    /// so they follow the current language by themselves and their controls need not be held here.</summary>
    private void ApplyLocalizedTexts()
    {
        Text = Localizer.T("Neutraled — DELTARUNE Mod 管理器");
        _lblChapter.Text = Localizer.T("章节:");
        _btnRefresh.Text = Localizer.T("刷新");
        _btnDeploy.Text = Localizer.T("部署");
        _btnDeployLaunch.Text = Localizer.T("部署并启动");
        _btnRestore.Text = Localizer.T("恢复原版");
        _btnImport.Text = Localizer.T("导入旧 mod");
        _btnOnline.Text = Localizer.T("在线获取");
        _btnUpdates.Text = Localizer.T("检查更新");
        _btnAll.Text = Localizer.T("部署全部");
        _btnExportLog.Text = Localizer.T("导出日志");
        _btnCache.Text = Localizer.T("缓存管理");
        _btnTools.Text = Localizer.T("工具箱");
        _btnEnhance.Text = Localizer.T("增强选项");
        _btnDiag.Text = Localizer.T("诊断");
        _btnInterop.Text = Localizer.T("联动");
        _btnPerm.Text = Localizer.T("权限");
        _btnKristal.Text = "Kristal";   // proper noun, the same in both languages
        _status.Text = Localizer.T("就绪");
        // Column headers 0/1 (Mod / ID) are jargon identical in both languages and stay hard-coded; only columns with translations are refreshed.
        if (_modList.Columns.Count >= 5)
        {
            _modList.Columns[2].Text = Localizer.T("作者");
            _modList.Columns[3].Text = Localizer.T("章节");
            _modList.Columns[4].Text = Localizer.T("状态");
        }
        foreach (ListViewItem item in _modList.Items)
        {
            if (item.Tag is ModRow row && item.SubItems.Count >= 5)
                item.SubItems[4].Text = row.Enabled ? Localizer.T("启用") : Localizer.T("禁用");
        }
    }

    /// <summary>Write the UI language into Neutraled/config.json's lang (the game side reads the same key).
    /// Merged in place through MergeConfig: only lang changes; the file's other keys, key order and Chinese comments are kept as they are; a failure is only logged and does not affect the UI.</summary>
    private void SaveConfigLang(string lang)
    {
        try { MergeConfig(Path.Combine(Program.NeutraledRoot, "config.json"), o => o["lang"] = lang); }
        catch (Exception ex) { Log(Localizer.T("[警告] 写入 config.json 失败: {0}", ex.Message)); }
    }

    /// <summary>In-place merged write of config.json — language switching and enhancements share this single path instead of each writing its own copy.
    /// When the file exists and parses to an object, mutate runs on the existing object: only keys assigned by mutate are overwritten; other keys, key order and Chinese comments
    /// stay verbatim in the rewritten file; when the file does not exist, a fresh empty object is used (containing only the keys written this time).
    /// Serialization follows the existing style in this repo (WriteIndented with 2 spaces + UnsafeRelaxedJsonEscaping: Chinese stays plain UTF-8,
    /// not turned into \uXXXX — GML's json_parse on the game side cannot swallow escape sequences).</summary>
    /// <param name="overwriteOnBroken">When the file exists but its content is not valid JSON: true = same as the old ShowEnhanceDialog,
    /// drop the broken content and write only this call's keys; false = same as the old SaveConfigLang, throw the exception to the caller
    /// (the caller logs it and does not write, leaving the broken file as it is).</param>
    private static void MergeConfig(string path, Action<System.Text.Json.Nodes.JsonObject> mutate, bool overwriteOnBroken = false)
    {
        var obj = new System.Text.Json.Nodes.JsonObject();
        if (File.Exists(path))
        {
            try
            {
                obj = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path), null,
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                    as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            }
            catch (Exception) when (overwriteOnBroken) { obj = new System.Text.Json.Nodes.JsonObject(); }
        }
        mutate(obj);
        // GUI-M03 / ruling u: all writes go through the builder's ConfigFile (same serializer + no BOM + mirrored save area),
        // no more direct File.WriteAllText — otherwise the save-area mirror read during the game's root phase (chapter selector) would keep the old config forever.
        // Parsing stays in this method (it must support both existing semantics, "drop on a broken file" or "throw to the caller"; ConfigFile.Load makes no such distinction).
        Neutraled.Builder.ConfigFile.Save(Program.GameRoot, obj);
        // Consistency check: ConfigFile.Save's mirroring is best-effort, so verify once more here; when they differ, write one extra copy (the same text).
        try
        {
            var mirror = Neutraled.Builder.Paths.SaveMirrorConfigPath();
            if (mirror != null)
            {
                var text = File.ReadAllText(path);
                if (!File.Exists(mirror) || !string.Equals(File.ReadAllText(mirror), text, StringComparison.Ordinal))
                {
                    var mdir = Path.GetDirectoryName(mirror);
                    if (!string.IsNullOrEmpty(mdir) && !Directory.Exists(mdir)) Directory.CreateDirectory(mdir);
                    File.WriteAllText(mirror, text);
                    System.Diagnostics.Debug.WriteLine(Localizer.T("[配置] 检测到存档区镜像不一致，已按 {0} 重新镜像", path));
                }
            }
        }
        catch { /* a failed check does not affect the main flow */ }
    }

    private void Log(string s)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(s)); return; }
        _logBox.AppendText(s + Environment.NewLine);
    }

    /// <summary>Incremental alerts (C4 P1-12): read the ERROR lines added to the game log since last time; the offset is stored in Neutraled/gui-alerts.json.
    /// The first run has no state file ⇒ it only builds a baseline (silently), so old errors do not pop up on every start.</summary>
    private void RefreshAlerts()
    {
        try
        {
            var alerts = UiLogic.NewAlerts(UiLogic.DefaultGameLogPath(), UiLogic.AlertsStatePath(Program.NeutraledRoot));
            if (alerts.Count == 0) return;
            Log(Localizer.T("[告警] 检测到 {0} 条新的游戏日志错误（详见日志）", alerts.Count));
            foreach (var line in alerts.Take(5)) Log("  " + line);
            _status.Text = Localizer.T("有 {0} 条新的游戏日志错误", alerts.Count);
        }
        catch { }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        foreach (var b in new[] { _btnDeploy, _btnDeployLaunch, _btnRestore, _btnImport, _btnOnline, _btnUpdates, _btnRefresh })
            b.Enabled = !busy;
        _progress.Style = busy ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        if (status != null) _status.Text = status;
        Application.DoEvents();
    }

    /// <summary>Refresh the mod list (C4 P1-13: the data source is ntl-gui.exe --mod-list --json, sharing the same leaf
    /// scan rules ModScanner as deployment; the GUI no longer writes a third scanner, avoiding "visible in the GUI but not scanned by deploy").</summary>
    private async Task RefreshModsAsync()
    {
        // Refreshing sets each row's Checked to the on-disk value, which also fires ItemChecked;
        // _refreshingMods blocks the fake "refresh → write-back" change (otherwise every refresh could rewrite mod.json).
        _refreshingMods = true;
        try { await RefreshModsCoreAsync(); }
        finally { _refreshingMods = false; }
    }

    private async Task RefreshModsCoreAsync()
    {
        _modList.Items.Clear();
        var (installed, error) = await ModInstallBridge.LoadAsync(Program.NeutraledRoot);
        if (error.Length > 0)
        {
            Log(Localizer.T("[错误] 读取 mod 列表失败（--mod-list --json）: {0}", error));
            _status.Text = Localizer.T("mod 列表读取失败");
            return;
        }

        int count = 0;
        foreach (var m in installed)
        {
            var row = new ModRow
            {
                Path = m.Path,
                Id = m.Id,
                Name = m.Name,
                Author = m.Author,
                Chapter = m.Chapter,
                Version = m.Version,
                Enabled = m.Enabled
            };
            var item = new ListViewItem(new[] { row.Name, row.Id, row.Author, row.Chapter, row.Enabled ? Localizer.T("启用") : Localizer.T("禁用") })
            { Tag = row, Checked = row.Enabled };
            _modList.Items.Add(item);
            count++;
        }
        Log(Localizer.T("已加载 {0} 个 mod（与部署同源，目录: {1}）", count, Program.ModsRoot));
        _status.Text = Localizer.T("共 {0} 个 mod", count);
        UpdateDeployState();
    }

    private int ApplyCheckedState()
    {
        int changed = 0;
        foreach (ListViewItem item in _modList.Items)
        {
            if (item.Tag is not ModRow row || row.Enabled == item.Checked) continue;
            try
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(row.Path), null,
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!.AsObject();
                node["enabled"] = item.Checked;
                File.WriteAllText(row.Path, node.ToJsonString(ModJsonOptions));
                row.Enabled = item.Checked;
                changed++;
                Log(Localizer.T("  启用状态: {0} -> {1}", row.Name, item.Checked ? "on" : "off"));
            }
            catch (Exception ex) { Log(Localizer.T("[警告] 写入失败 {0}: {1}", row.Path, ex.Message)); }
        }
        return changed;
    }

    /// <summary>Write a single mod's enabled state to disk immediately (called when the GUI checks/unchecks it).
    /// The builder's Mods.ScanMods uses ModEntry.Enabled (defaults to true; only JSON enabled=false turns it off),
    /// so a check must be written back to mod.json right away, not deferred to "Deploy" — the user may well check a box and then launch directly from Steam /
    /// a launch bat / the in-game "redeploy and restart", none of which go through ApplyCheckedState.</summary>
    private bool SaveModEnabled(ModRow row, bool enabled)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(row.Path), null,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!.AsObject();
            node["enabled"] = enabled;
            File.WriteAllText(row.Path, node.ToJsonString(ModJsonOptions));
            row.Enabled = enabled;
            Log(Localizer.T("  启用状态: {0} -> {1}", row.Name, enabled ? "on" : "off"));
            return true;
        }
        catch (Exception ex)
        {
            Log(Localizer.T("[警告] 写入失败 {0}: {1}", row.Path, ex.Message));
            return false;
        }
    }

    /// <summary>Writing enhancements: only **canonical keys** are written (C4 P1-8: auto_skip / auto_chapter / skip_intro / debug_live /
    /// restore_on_exit plus two advanced keys auto_skip_delay / intro_delay, and schema_version=2).
    /// Legacy keys (auto_skip_selector / skip_legend / skip_logo / auto_skip_intro) are no longer written — the game side
    /// ntl_config_load expands the canonical keys into the legacy ones for backward-compatible reads; other keys (lang / base_mod / cache_max_mb…) are
    /// preserved verbatim by MergeConfig; a broken JSON file is fully overwritten (no error dialog, no crash).</summary>
    private static void SaveEnhanceConfig(string path, bool skipSelector, int autoChapter, bool skipIntro,
        int introDelay, bool debugLive, bool restoreOnExit)
    {
        MergeConfig(path, obj =>
        {
            obj["_comment"] = "Neutraled enhancement switches (all optional, off by default; restart the game after changing them)";
            obj["schema_version"] = 2;
            obj["auto_skip"] = skipSelector;
            obj["auto_chapter"] = autoChapter;
            // UX-05: no longer write keys the GUI has no UI for (auto_chapter_id is read by the game's ntl_autoskip for external/timeline chapters;
            // auto_skip_delay is an advanced key). The old implementation overwrote player-written values with ""/90 on every "save enhancements".
            obj["skip_intro"] = skipIntro;
            obj["intro_delay"] = introDelay;
            obj["debug_live"] = debugLive;
            // C4 P0-3: defaults to false — the GUI used to restore unconditionally after the game exits (A3 F09), forcing a restore on players who wanted to keep the deployment.
            obj["restore_on_exit"] = restoreOnExit;
        }, overwriteOnBroken: true);
    }

    /// <summary>Read restore_on_exit from config.json (a missing/broken file is always treated as false = no auto-restore).</summary>
    private static bool ReadRestoreOnExit()
    {
        try
        {
            var p = Path.Combine(Program.NeutraledRoot, "config.json");
            if (!File.Exists(p)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(p),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.TryGetProperty("restore_on_exit", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    /// <summary>Enhancements dialog (reads and writes Neutraled/config.json; everything is optional and off by default).</summary>
    private void ShowEnhanceDialog()
    {
        var cfgPath = Path.Combine(Program.NeutraledRoot, "config.json");
        bool skipSelector = false, skipIntro = false, debugLive = false, restoreOnExit = false;
        int autoChapter = 0, introDelay = 45;

        try
        {
            if (File.Exists(cfgPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var r = doc.RootElement;
                bool B(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
                int I(string n) => r.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : 0;
                // C4 P1-8: canonical keys are read first; legacy keys (auto_skip_selector / skip_legend / skip_logo / auto_skip_intro) are read-only fallbacks,
                // so switches a player wrote before upgrading do not look silently reset.
                skipSelector = B("auto_skip") || B("auto_skip_selector");
                skipIntro = B("skip_intro") || B("auto_skip_intro") || B("skip_legend") || B("skip_logo");
                debugLive = B("debug_live");
                restoreOnExit = B("restore_on_exit");
                autoChapter = I("auto_chapter");
                introDelay = I("intro_delay");
                if (introDelay <= 0) introDelay = 45;
            }
        }
        catch (Exception ex) { Log(Localizer.T("[警告] 读取 config.json 失败: {0}", ex.Message)); }

        using var dlg = new Form
        {
            Text = Localizer.T("Neutraled 增强选项（全部可选）"),
            Width = 460, Height = 424, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false
        };
        var cbSelector = new CheckBox { Text = Localizer.T("跳过章节选择器（直接进入指定章节）"), Left = 16, Top = 16, Width = 410, Checked = skipSelector };
        var lblCh = new Label { Text = Localizer.T("自动进入章节:"), Left = 36, Top = 46, Width = 100 };
        var numCh = new NumericUpDown { Left = 140, Top = 43, Width = 70, Minimum = 0, Maximum = 20, Value = autoChapter };
        // C4 P1-8: the former "skip Legend" and "skip logo intro" checkboxes are one switch on the game side (skip_intro), so one clearer checkbox replaces them;
        // both legacy keys are still read (OR'ed), so merging never loses the player's previous choice.
        var cbIntro = new CheckBox { Text = Localizer.T("跳过章节内开场演出（“传说”+“DELTARUNE”报幕）"), Left = 16, Top = 82, Width = 410, Checked = skipIntro };
        var lblDelay = new Label { Text = Localizer.T("跳过前等待帧数:"), Left = 36, Top = 112, Width = 120 };
        var numDelay = new NumericUpDown { Left = 160, Top = 109, Width = 70, Minimum = 0, Maximum = 600, Value = introDelay };
        var cbDebug = new CheckBox { Text = Localizer.T("live 脚本调试日志（debug_on）"), Left = 16, Top = 142, Width = 410, Checked = debugLive };
        var cbRestore = new CheckBox
        {
            Text = Localizer.T("退出游戏后自动还原原版（只还原上次部署会话；默认关）"),
            Left = 16, Top = 172, Width = 420, Checked = restoreOnExit
        };
        var lblNote = new Label
        {
            Text = Localizer.T("提示：修改后需重启游戏生效；全部默认关闭，不影响原版体验。"),
            Left = 16, Top = 210, Width = 410, Height = 40, ForeColor = Color.DimGray
        };
        var btnSave = new Button { Text = Localizer.T("保存"), Left = 230, Top = 280, Width = 95, DialogResult = DialogResult.OK };
        var btnCancel = new Button { Text = Localizer.T("关闭"), Left = 335, Top = 280, Width = 95, DialogResult = DialogResult.Cancel };
        dlg.Controls.AddRange(new Control[] { cbSelector, lblCh, numCh, cbIntro, lblDelay, numDelay, cbDebug, cbRestore, lblNote, btnSave, btnCancel });
        dlg.AcceptButton = btnSave; dlg.CancelButton = btnCancel;
        // Fewer rows: the form shrinks accordingly so no big empty area is left at the bottom
        dlg.Height = 384;

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            SaveEnhanceConfig(cfgPath, cbSelector.Checked, (int)numCh.Value, cbIntro.Checked,
                (int)numDelay.Value, cbDebug.Checked, cbRestore.Checked);
            Log(Localizer.T("增强选项已保存: ") + cfgPath);
            _status.Text = Localizer.T("增强选项已保存（重启游戏生效）");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Neutraled"); }
    }

    /// <summary>Show details for the selected mod (path / version / included asset types).</summary>
    private void ShowModDetail()
    {
        if (_modList.SelectedItems.Count == 0) { _modDetail.Text = ""; return; }
        if (_modList.SelectedItems[0].Tag is not ModRow row) return;

        var dir = Path.GetDirectoryName(row.Path) ?? "";
        var sb = new System.Text.StringBuilder();
        var byLabel = Localizer.T("作者 {0}", row.Author);
        sb.AppendLine($"{row.Name}  v{row.Version}   {byLabel}   [{row.Chapter}]");
        sb.AppendLine($"ID:   {row.Id}");   // ID is an abbreviation, the same in both languages
        sb.AppendLine(Localizer.T("路径: {0}", dir));

        var parts = new List<string>();
        foreach (var (sub, label) in new[]
        {
            ("gml", Localizer.T("脚本")), ("patches", Localizer.T("补丁")),
            ("sprites", Localizer.T("精灵")), ("sounds", Localizer.T("声音")),
            ("fonts", Localizer.T("字体")), ("files", Localizer.T("外部文件"))
        })
            if (Directory.Exists(Path.Combine(dir, sub))) parts.Add(label);
        if (File.Exists(Path.Combine(dir, "ref", "data.win"))) parts.Add(Localizer.T("资源基底(data.win)"));
        sb.Append(Localizer.T("包含: ") + (parts.Count > 0 ? string.Join(" / ", parts) : Localizer.T("(仅 mod.json)")));
        _modDetail.Text = sb.ToString();
    }

    /// <summary>Show the deploy state of the selected chapter. The verdict comes from builder --deploy-state (**by content hash**,
    /// no longer by file length: a full rewrite differing by a few hundred bytes was misjudged as "identical to vanilla"; see A3 audit F08).
    /// Rapid chapter switching uses a sequence number to drop stale results, so a slow query cannot overwrite the new chapter's label.</summary>
    private int _deployStateSeq;

    /// <summary>The deploy target currently selected in the combo box (it is a DropDownList and should always have a value; falls back to root).</summary>
    private string SelectedChapter() => _chapterCombo.SelectedItem?.ToString() ?? "root";

    /// <summary>For features that need "one specific chapter": with all selected they **must not** silently act as chapter 4 (A3 F01); they show a hint instead.
    /// Only features that genuinely depend on single-chapter context use it (import / export / conflict check / diff layer / online download).</summary>
    private bool RequireSingleChapter(string chapter, string feature)
    {
        // C4 P1-12: the decision lives in UiLogic (headless plan uses the same rules); all is never silently treated as chapter 4.
        if (UiLogic.ChapterAllowed(chapter, UiLogic.ActionKind.Other).Length > 0) return true;
        MessageBox.Show(Localizer.T("{0}需要选择具体章节（不能选 all）。", feature), "Neutraled");
        return false;
    }

    /// <summary>GUI-L02: aggregated deploy state when all is selected (root + chapter1..5, 6 slots in total).
    /// The data comes from builder's --deploy-state --chapter all --json (same verdict as a single chapter: by content hash).</summary>
    private async Task UpdateDeployStateAllAsync()
    {
        var seq = ++_deployStateSeq;
        try
        {
            _deployState.ForeColor = Color.DimGray;
            _deployState.Text = Localizer.T("全部章节: 查询中…");
            var sb = new System.Text.StringBuilder();
            var rc = await Program.RunBuilderAsync("--deploy-state --chapter all --json", l => sb.AppendLine(l));
            if (seq != _deployStateSeq) return;
            if (rc != 0) { _deployState.Text = Localizer.T("全部章节: 状态未知"); _deployState.ForeColor = Color.DarkOrange; return; }
            string? json = null;
            foreach (var line in sb.ToString().Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("{") && t.EndsWith("}")) json = t;
            }
            if (json == null) { _deployState.Text = Localizer.T("全部章节: 状态未知"); _deployState.ForeColor = Color.DarkOrange; return; }
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("slots", out var slots)) { _deployState.Text = Localizer.T("全部章节: 状态未知"); return; }
            int total = 0, deployed = 0, baseline = 0, missing = 0;
            foreach (var slot in slots.EnumerateArray())
            {
                total++;
                switch (slot.TryGetProperty("state", out var st) ? st.GetString() : null)
                {
                    case "deployed": deployed++; break;
                    case "baseline": baseline++; break;
                    case "missing": missing++; break;
                }
            }
            _deployState.Text = missing > 0
                ? Localizer.T("全部 {0} 个目标: 已部署 {1}，原版 {2}，缺失 {3}", total, deployed, baseline, missing)
                : Localizer.T("全部 {0} 个目标: 已部署 {1}，原版 {2}", total, deployed, baseline);
            _deployState.ForeColor = missing > 0 ? Color.Firebrick : (deployed == total ? Color.SeaGreen : Color.DarkOrange);
            _deployState.Tag = "";
        }
        catch
        {
            if (seq == _deployStateSeq) { _deployState.Text = Localizer.T("全部章节: 状态未知"); _deployState.ForeColor = Color.DarkOrange; }
        }
    }

    private async void UpdateDeployState()
    {
        var chapter = SelectedChapter();
        if (chapter == "all") { await UpdateDeployStateAllAsync(); return; }
        var seq = ++_deployStateSeq;
        try
        {
            _deployState.ForeColor = Color.DimGray;
            _deployState.Text = Localizer.T("查询部署状态…");

            var sb = new System.Text.StringBuilder();
            var rc = await Program.RunBuilderAsync(
                "--deploy-state --chapter " + chapter + " --json",
                l => sb.AppendLine(l));
            if (seq != _deployStateSeq) return;   // Already switched to another chapter, so drop the stale result

            if (rc != 0) { _deployState.Text = chapter + ": " + Localizer.T("状态未知"); _deployState.ForeColor = Color.DarkOrange; return; }

            // builder also prints "game root: ..." before the JSON; take only the last line that starts with {.
            string? json = null;
            foreach (var line in sb.ToString().Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("{") && t.EndsWith("}")) json = t;
            }
            if (json == null) { _deployState.Text = chapter + ": " + Localizer.T("状态未知"); _deployState.ForeColor = Color.DarkOrange; return; }

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var slot = doc.RootElement.GetProperty("slots")[0];
            var state = slot.GetProperty("state").GetString() ?? "unknown";
            var reason = slot.TryGetProperty("reason", out var rEl) ? rEl.GetString() ?? "" : "";
            var color = state switch
            {
                "baseline" => Color.DimGray,
                "deployed" => Color.SeaGreen,
                "missing" => Color.Firebrick,
                _ => Color.DarkOrange,
            };
            var label = state switch
            {
                "baseline" => Localizer.T("未部署（原版）"),
                "deployed" => Localizer.T("已部署"),
                "missing" => Localizer.T("（缺失）"),
                _ => Localizer.T("状态未知"),
            };
            _deployState.Text = chapter + ": " + label;
            _deployState.ForeColor = color;
            // Hover to see the reason: most useful for unknown/error states (e.g. "baseline not registered")
            _deployState.Tag = reason;
            var tip = new ToolTip();
            tip.SetToolTip(_deployState, reason);
        }
        catch
        {
            if (seq == _deployStateSeq) { _deployState.Text = chapter + ": " + Localizer.T("状态未知"); _deployState.ForeColor = Color.DarkOrange; }
        }
    }

    /// <summary>Run builder and log the fully assembled command line (so you can check the arguments really were passed).</summary>
    private async Task<int> RunBuilderCmdAsync(string args)
    {
        Log("> ntl-gui.exe " + args);
        return await Program.RunBuilderAsync(args, Log);
    }

    /// <summary>
    /// Update check before deploy/launch (a read-only --update-check run).
    /// Exit code 2 = a game update / new chapter / whole-game base drift was detected => only warn; the user decides in the dialog;
    /// **never touch the game itself automatically**: --adopt-current --yes runs explicitly only when the user clicks "adopt the new baseline and continue".
    /// See docs/UPDATE.md for details.
    /// </summary>
    private async Task<bool> ConfirmUpdatesAsync(string action)
    {
        var report = new System.Text.StringBuilder();
        var rc = await Program.RunBuilderAsync("--update-check", l => { report.AppendLine(l); Log(l); });

        if (rc == 0) return true;   // No update detected: go straight through

        if (rc != 2)
        {
            // rc == 3 (the check itself failed) / rc == -1 (builder not found): let the user decide whether to continue
            return MessageBox.Show(this,
                Localizer.T("更新检测失败（退出码 {0}），详见日志。\n\n仍要继续{1}吗？", rc, action),
                "Neutraled", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;
        }

        bool adopt;
        using (var dlg = new Form
        {
            Text = Localizer.T("检测到游戏更新"),
            Width = 760, Height = 500, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable, MinimizeBox = false, MaximizeBox = false
        })
        {
            var box = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill, Font = new Font("Consolas", 9), WordWrap = false,
                Text = report.ToString()
            };
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8) };
            var btnAdopt = new Button { Text = Localizer.T("采纳新基线并继续"), Left = 8, Top = 9, Width = 160, Height = 28, DialogResult = DialogResult.Yes };
            var btnGo = new Button { Text = Localizer.T("直接继续"), Left = 176, Top = 9, Width = 100, Height = 28, DialogResult = DialogResult.No };
            var btnCancel = new Button { Text = Localizer.T("取消"), Left = 284, Top = 9, Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
            bar.Controls.AddRange(new Control[] { btnAdopt, btnGo, btnCancel });

            var info = new Label
            {
                Dock = DockStyle.Top, Height = 118, Padding = new Padding(10),
                Text = Localizer.T("检测到游戏更新 / 新章节 / 整包基底漂移（详见下方报告）。\n\n"
                    + "① 采纳新基线并继续：把当前原版采纳为新基线，旧备份移进 backup/history/<buildid>/（不删）；"
                    + "新章节同时登记为已确认，然后继续本次{0}。\n"
                    + "② 直接继续：不做采纳，本次{0}可能被检测拦下（拦下时不会改动游戏目录，日志里有处置步骤）。", action)
            };

            dlg.Controls.Add(box);
            dlg.Controls.Add(bar);
            dlg.Controls.Add(info);
            dlg.AcceptButton = btnAdopt;
            dlg.CancelButton = btnCancel;

            var dr = dlg.ShowDialog(this);
            if (dr == DialogResult.Cancel) return false;
            adopt = dr == DialogResult.Yes;
        }

        if (adopt)
        {
            Log("> ntl-gui.exe --adopt-current --yes");
            var arc = await Program.RunBuilderAsync("--adopt-current --yes", Log);
            if (arc != 0)
            {
                MessageBox.Show(this,
                    Localizer.T("采纳新基线失败（退出码 {0}），本次已取消，游戏目录没有改动。详见日志。", arc),
                    "Neutraled", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        return true;
    }

    private async Task DeployAllAsync()
    {
        if (!await ConfirmUpdatesAsync(Localizer.T("部署全部章节"))) return;
        SetBusy(true, Localizer.T("部署全部章节中..."));
        ApplyCheckedState();
        var rc = await RunBuilderCmdAsync(DeployOptions.AppendFastDeploy(UiLogic.BuildArgs(UiLogic.ActionKind.Deploy, "all")));
        SetBusy(false, rc == 0 ? Localizer.T("部署完成") : Localizer.T("部署失败 (exit={0})", rc));
        if (rc != 0) Log("  " + UiLogic.MessageForExit(rc, UiLogic.ActionKind.Deploy));
        UpdateDeployState();
        if (rc == 0) RefreshAlerts();
    }

    private void ExportLog()
    {
        using var sfd = new SaveFileDialog { Filter = Localizer.T("日志 (*.txt)|*.txt"), FileName = "neutraled-log.txt" };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(sfd.FileName, _logBox.Text);
            Log(Localizer.T("日志已导出: {0}", sfd.FileName));
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Neutraled"); }
    }

    /// <summary>Drop files/directories -> import as a mod.</summary>
    private async Task ImportPathsAsync(string[] paths)
    {
        var input = paths[0];
        if (paths.Length > 1) Log(Localizer.T("（拖入了 {0} 项，仅处理第一个）", paths.Length));
        var defName = Directory.Exists(input)
            ? Path.GetFileName(input.TrimEnd('\\', '/'))
            : Path.GetFileNameWithoutExtension(input);

        using var nameDlg = new Form { Text = Localizer.T("导入旧 mod"), Width = 460, Height = 200, StartPosition = FormStartPosition.CenterParent };
        var lblN = new Label { Text = Localizer.T("mod 名称"), Left = 12, Top = 14, Width = 120 };
        var tbName = new TextBox { Left = 12, Top = 34, Width = 410, Text = defName };
        var lblA = new Label { Text = Localizer.T("作者"), Left = 12, Top = 68, Width = 120 };
        var tbAuthor = new TextBox { Left = 12, Top = 88, Width = 410, Text = "unknown" };
        var ok = new Button { Text = Localizer.T("确定"), Left = 330, Top = 122, Width = 90, DialogResult = DialogResult.OK };
        nameDlg.Controls.AddRange(new Control[] { lblN, tbName, lblA, tbAuthor, ok });
        nameDlg.AcceptButton = ok;
        if (nameDlg.ShowDialog(this) != DialogResult.OK) return;

        await RunImportAsync(input, tbName.Text, tbAuthor.Text);
    }

    private async Task RunImportAsync(string input, string modName, string author)
    {
        var chapter = SelectedChapter();
        if (!RequireSingleChapter(chapter, Localizer.T("该功能"))) return;
        SetBusy(true, Localizer.T("转换中..."));
        Log($"===== {input} -> {modName} =====");
        // Uses --import-mod (auto-detects 6 package shapes: Modding.xml / Deltamod / mod_config.json /
        // raw xdelta / raw data.win / Kristal / native mod) — it used to hard-code --import-delta, so only a single xdelta item worked.
        var rc = await Program.RunBuilderAsync(
            UiLogic.BuildArgs(UiLogic.ActionKind.ImportMod, chapter, input, modName, author), Log);
        SetBusy(false, rc == 0 ? Localizer.T("转换完成") : Localizer.T("转换失败（详见日志）"));
        if (rc == 0) await RefreshModsAsync();
    }

    private async Task DeployAsync(bool launch)
    {
        CancelAutoRestore();   // Cancel the previous "restore after exit" wait on re-deploy/launch, so it cannot restore the product that was just deployed
        var chapter = SelectedChapter();
        if (!await ConfirmUpdatesAsync(launch ? Localizer.T("启动") : Localizer.T("部署"))) return;
        SetBusy(true, launch ? Localizer.T("准备启动（查缓存）...") : Localizer.T("部署中..."));
        Log($"===== {chapter} =====");
        ApplyCheckedState();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        int rc;
        if (launch)
        {
            // Takes the cache path: a hit is reused through hard links (opens instantly), a miss deploys + stores the cache, then Steam launches it
            rc = await RunBuilderCmdAsync(DeployOptions.AppendFastDeploy(UiLogic.BuildArgs(UiLogic.ActionKind.Launch, chapter)));
            // Start the background watcher: enter the Kristal chapter in-game -> the game writes a request and exits -> the watcher launches Kristal
            if (rc == 0) Program.StartExternalWatcher();
            sw.Stop();
            var el = $"{sw.Elapsed.TotalSeconds:F1}s";
            SetBusy(false, rc == 0 ? $"{Localizer.T("已启动游戏（通过 Steam）")} ({el})" : Localizer.T("启动失败 (exit={0})", rc));
            if (rc != 0) Log("  " + UiLogic.MessageForExit(rc, UiLogic.ActionKind.Launch));
            // Task 46: this path deploys (or reuses a cached deploy) too, so the header badge must follow it. Without this the
            // badge kept saying "未部署（原版）" right next to "已启动游戏" until the chapter was switched or the GUI reopened.
            UpdateDeployState();
            if (rc == 0) WatchAndRestore(chapter);
            if (rc == 0) RefreshAlerts();
            // Record the config signature currently in effect, for the "config changed" hint
            _launchedSignature = await QuerySignatureAsync(chapter);
        }
        else
        {
            rc = await RunBuilderCmdAsync(DeployOptions.AppendFastDeploy(UiLogic.BuildArgs(UiLogic.ActionKind.Deploy, chapter)));
            sw.Stop();
            var elapsed = $"{sw.Elapsed.TotalSeconds:F1}s";
            SetBusy(false, rc == 0 ? $"{Localizer.T("部署完成")} ({elapsed})" : Localizer.T("部署失败 (exit={0})", rc));
            if (rc != 0) Log("  " + UiLogic.MessageForExit(rc, UiLogic.ActionKind.Deploy));
            UpdateDeployState();
            if (rc == 0) RefreshAlerts();
        }
    }

    /// <summary>Cache manager dialog: view/clear the deploy cache, set the limit.</summary>
    private async Task ShowCacheDialogAsync()
    {
        var dlg = new Form
        {
            Text = Localizer.T("部署缓存管理"),
            Width = 760,
            Height = 480,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable
        };
        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 9),
            WordWrap = false
        };
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
        var btnClear = new Button { Text = Localizer.T("清空缓存"), Left = 8, Top = 8, Width = 100, Height = 28 };
        var btnRefresh = new Button { Text = Localizer.T("刷新"), Left = 116, Top = 8, Width = 80, Height = 28 };
        var lblMax = new Label { Text = Localizer.T("上限(MB)"), Left = 210, Top = 14, Width = 70, AutoSize = true };
        var txtMax = new TextBox { Left = 286, Top = 10, Width = 80, Text = "4096" };
        var btnSetMax = new Button { Text = Localizer.T("设置"), Left = 374, Top = 8, Width = 70, Height = 28 };
        panel.Controls.AddRange(new Control[] { btnClear, btnRefresh, lblMax, txtMax, btnSetMax });

        async Task ReloadAsync()
        {
            var sb = new System.Text.StringBuilder();
            await Program.RunBuilderAsync("--cache-list", s => sb.AppendLine(s));
            box.Text = sb.ToString();
        }
        btnRefresh.Click += async (_, _) => await ReloadAsync();
        btnClear.Click += async (_, _) =>
        {
            if (MessageBox.Show(Localizer.T("确定清空所有部署缓存？"), Localizer.T("确认"),
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            await Program.RunBuilderAsync("--cache-clear", Log);
            await ReloadAsync();
        };
        btnSetMax.Click += async (_, _) =>
        {
            // GUI-M07 / ruling s: only writes config.cache_max_mb, never deploys and never starts the game.
            // The old implementation went through --launch <chapter> --cache-max (after setting the limit it kept deploying and let Steam start the game).
            if (!int.TryParse((txtMax.Text ?? "").Trim(), out var mb) || mb <= 0 || mb > 1024 * 1024)
            {
                MessageBox.Show(this, Localizer.T("上限必须是正整数（MB），例如 4096。"), "Neutraled",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var rc = await Program.RunBuilderAsync($"--cache-max-set {mb}", Log);
            if (rc != 0) Log(Localizer.T("[缓存] 设置上限失败（退出码 {0}）", rc));
            await ReloadAsync();
        };

        dlg.Controls.Add(box);
        dlg.Controls.Add(panel);
        await ReloadAsync();
        dlg.ShowDialog(this);
    }

    /// <summary>The cache signature of the current config (used to detect "config changed").</summary>
    private string _launchedSignature = "";

    private async Task<string> QuerySignatureAsync(string chapter)
    {
        try
        {
            var outp = new System.Text.StringBuilder();
            await Program.RunBuilderAsync($"--cache-applied --chapter {chapter}", s => outp.AppendLine(s));
            var txt = outp.ToString();
            var i = txt.IndexOf("\"signature\":\"", StringComparison.Ordinal);
            if (i < 0) return "";
            var j = txt.IndexOf('"', i + 13);
            return j > i ? txt.Substring(i + 13, j - i - 13) : "";
        }
        catch { return ""; }
    }

    /// <summary>Hint when the config changes (called when a checkbox changes).</summary>
    private async void NotifyConfigChanged()
    {
        if (string.IsNullOrEmpty(_launchedSignature)) return;
        var chapter = SelectedChapter();
        var now = await QuerySignatureAsync(chapter);
        if (!string.IsNullOrEmpty(now) && now != _launchedSignature)
            _status.Text = Localizer.T("配置已变更，重启游戏后生效");
    }

    /// <summary>Cancel the previous "restore after exit" wait (called on re-deploy/manual restore).</summary>
    private void CancelAutoRestore()
    {
        try { _autoRestoreCts?.Cancel(); } catch { }
        _autoRestoreCts = null;
    }

    /// <summary>Write a log line on the UI thread (used from background tasks).</summary>
    private void LogLine(string msg)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(() => Log(msg)); } catch { }
        }
        else Log(msg);
    }

    /// <summary>Restore by **deploy session** after the game exits (C4 P0-3).
    /// Old implementation (A3 F09): no switch, waited unconditionally, restored only the chapter in the combo box, and did not restore at all for all.
    /// Now: it waits only when config.json has restore_on_exit=true; after the game exits it runs --restore-session,
    /// the session having been written by --launch before starting (root + this chapter, or every chapter for all); cancellable.</summary>
    private void WatchAndRestore(string chapter)
    {
        if (!ReadRestoreOnExit())
        {
            _status.Text = Localizer.T("已启动游戏（退出后不自动还原；可在增强选项开启）");
            return;
        }
        CancelAutoRestore();
        var cts = new CancellationTokenSource();
        _autoRestoreCts = cts;
        var token = cts.Token;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(20000, token);
                for (int i = 0; i < 3600 && !token.IsCancellationRequested; i++)   // Wait at most 3 hours
                {
                    if (Process.GetProcessesByName("DELTARUNE").Length == 0) break;
                    await Task.Delay(3000, token);
                }
                await Task.Delay(2000, token);
                LogLine(Localizer.T("游戏退出，正在按部署会话还原原版..."));
                var rc = await Program.RunBuilderAsync("--restore-session", Log);
                var msg = rc == 0 ? Localizer.T("已自动恢复原版") : Localizer.T("自动还原失败（详见日志）");
                LogLine(msg);
                if (InvokeRequired) BeginInvoke(() => _status.Text = msg);
                else _status.Text = msg;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { LogLine("[auto-restore] " + ex.Message); }
            finally { if (ReferenceEquals(_autoRestoreCts, cts)) _autoRestoreCts = null; }
        });
    }

    /// <summary>At startup, detect a deploy session left behind by the last --launch (meaning the game files are still the product and were not restored).</summary>
    private void CheckDeploySessionBanner()
    {
        try
        {
            var p = Path.Combine(Program.NeutraledRoot, "deploy-session.json");
            if (!File.Exists(p)) return;
            var summary = ReadSessionSummary(p);
            Log(Localizer.T("[提示] 检测到上次部署会话：{0}（游戏文件仍是 mod 产物；点【恢复原版】或运行 --restore-session 还原）", summary));
            _status.Text = Localizer.T("上次部署未还原：{0}", summary);
        }
        catch (Exception ex) { Log("[session] " + ex.Message); }
    }

    /// <summary>Read the deploy session's Chapters (builder serializes with PascalCase) and build the summary text.</summary>
    private static string ReadSessionSummary(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.TryGetProperty("Chapters", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var list = new System.Collections.Generic.List<string>();
                foreach (var it in arr.EnumerateArray())
                    if (it.ValueKind == JsonValueKind.String) list.Add(it.GetString() ?? "");
                list.RemoveAll(s => s.Length == 0);
                if (list.Count > 0) return string.Join("/", list);
            }
        }
        catch { }
        return Localizer.T("未知");
    }

    private async Task RestoreAsync()
    {
        CancelAutoRestore();
        var sessionPath = Path.Combine(Program.NeutraledRoot, "deploy-session.json");
        if (File.Exists(sessionPath))
        {
            // With a deploy session, restore by session first (it may hold root + this chapter; the old implementation could barely restore one chapter and even missed root)
            var summary = ReadSessionSummary(sessionPath);
            if (MessageBox.Show(Localizer.T("检测到上次部署会话（{0}），要按会话还原这些目标吗？", summary),
                    "Neutraled", MessageBoxButtons.OKCancel) != DialogResult.OK)
            {
                // Task 52: cancelling here used to look like nothing happened at all.
                Log("  " + Localizer.T("[已取消] 没有还原任何文件；要按章节还原，请再点一次【恢复原版】或运行 --restore-chapter <章节>"));
                SetBusy(false, Localizer.T("已取消恢复，未改动任何文件"));
                return;
            }
            SetBusy(true, Localizer.T("恢复中..."));
            var rcSession = await Program.RunBuilderAsync("--restore-session", Log);
            SetBusy(false, rcSession == 0 ? Localizer.T("已恢复原版") : Localizer.T("恢复失败"));
            UpdateDeployState();
            if (rcSession == 0) return;
            Log("  " + UiLogic.MessageForExit(rcSession, UiLogic.ActionKind.Restore));
            // Task 52: an unusable session (deleted / broken / game running) used to dead-end here: the session file is still
            // there, so pressing Restore again asked the same question and failed the same way. Offer the chapter path instead;
            // when the game is running nothing can proceed, so just stop with the reason above.
            if (rcSession == 3) return;
            if (MessageBox.Show(Localizer.T("会话还原没有成功。要继续按章节还原吗？"), "Neutraled", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        }
        await RestoreByChapterAsync();
    }

    /// <summary>Task 52: chapter-by-chapter restore, shared by the plain path and the "session failed, continue" path.</summary>
    private async Task RestoreByChapterAsync()
    {
        var chapter = SelectedChapter();
        if (chapter == "all")
        {
            // UX-27: builder's --restore-chapter always supported all (restoring root + chapter1..5 slot by slot),
            // the old GUI simply refused it and made the player click chapter by chapter: pure missing wiring.
            if (MessageBox.Show(Localizer.T("把全部目标（root + chapter1..5）恢复到原版？"), "Neutraled",
                    MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            SetBusy(true, Localizer.T("恢复中..."));
            var rcAll = await Program.RunBuilderAsync("--restore-chapter all", Log);
            SetBusy(false, rcAll == 0 ? Localizer.T("已恢复原版") : Localizer.T("恢复失败"));
            UpdateDeployState();
            return;
        }
        if (MessageBox.Show(Localizer.T("把 {0} 恢复到原版？", chapter), "Neutraled", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        SetBusy(true, Localizer.T("恢复中..."));
        var rc = await Program.RunBuilderAsync($"--restore-chapter {chapter}", Log);
        SetBusy(false, rc == 0 ? Localizer.T("已恢复原版") : Localizer.T("恢复失败"));
        UpdateDeployState();
    }

    private async Task ImportAsync()
    {
        string input;
        using (var pick = new Form { Text = Localizer.T("导入旧 mod"), Width = 460, Height = 170, StartPosition = FormStartPosition.CenterParent })
        {
            var lbl = new Label { Text = Localizer.T("选择要转换的旧 mod（文件或整个补丁目录）"), Left = 12, Top = 14, Width = 420 };
            var bFile = new Button { Text = Localizer.T("选择文件"), Left = 12, Top = 46, Width = 130, Height = 32, DialogResult = DialogResult.Yes };
            var bDir = new Button { Text = Localizer.T("选择目录"), Left = 152, Top = 46, Width = 130, Height = 32, DialogResult = DialogResult.No };
            var bCancel = new Button { Text = Localizer.T("关闭"), Left = 340, Top = 46, Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
            pick.Controls.AddRange(new Control[] { lbl, bFile, bDir, bCancel });
            pick.AcceptButton = bFile; pick.CancelButton = bCancel;
            var res = pick.ShowDialog(this);
            if (res == DialogResult.Yes)
            {
                using var ofd = new OpenFileDialog
                {
                    Filter = Localizer.T("旧 mod (*.zip;*.xdelta;*.win)|*.zip;*.xdelta;*.win|所有文件|*.*"),
                    Title = Localizer.T("选择要转换的旧 mod")
                };
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                input = ofd.FileName;
            }
            else if (res == DialogResult.No)
            {
                using var fbd = new FolderBrowserDialog { Description = Localizer.T("选择补丁目录（含 chapterN.xdelta）") };
                if (fbd.ShowDialog(this) != DialogResult.OK) return;
                input = fbd.SelectedPath;
            }
            else return;
        }

        var defName = Directory.Exists(input) ? Path.GetFileName(input.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(input);
        using var nameDlg = new Form { Text = Localizer.T("mod 名称"), Width = 460, Height = 200, StartPosition = FormStartPosition.CenterParent };
        var lblN = new Label { Text = Localizer.T("mod 名称"), Left = 12, Top = 14, Width = 120 };
        var tbName = new TextBox { Left = 12, Top = 34, Width = 410, Text = defName };
        var lblA = new Label { Text = Localizer.T("作者"), Left = 12, Top = 68, Width = 120 };
        var tbAuthor = new TextBox { Left = 12, Top = 88, Width = 410, Text = "unknown" };
        var ok2 = new Button { Text = Localizer.T("确定"), Left = 330, Top = 122, Width = 90, DialogResult = DialogResult.OK };
        nameDlg.Controls.AddRange(new Control[] { lblN, tbName, lblA, tbAuthor, ok2 });
        nameDlg.AcceptButton = ok2;
        if (nameDlg.ShowDialog(this) != DialogResult.OK) return;

        await RunImportAsync(input, tbName.Text, tbAuthor.Text);
    }

    // ==================== Toolbox ====================
    private void ShowToolboxDialog()
    {
        using var dlg = BuildToolboxDialog();
        dlg.ShowDialog(this);
    }

    /// <summary>Build the toolbox dialog (without showing it) — split out so its structure can be self-checked (--check-toolbox-layout).</summary>
    internal Form BuildToolboxDialog()
    {
        var dlg = new Form { Text = Localizer.T("工具箱"), Width = 640, Height = 520, StartPosition = FormStartPosition.CenterParent };
        // The toolbox keeps gaining entries (v1.1.1 has 13 plus the speed-tier note); sizing to content would exceed 1080p screen height and the bottom button would be unreachable.
        // Changed to: AutoScroll content area (window height capped to the work area), with a permanent "Close" at the bottom.
        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = SystemColors.Control };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = SystemColors.Control };
        var close = new Button { Text = Localizer.T("关闭"), Width = 92, Height = 30, Top = 9, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        footer.Controls.Add(close);
        dlg.Controls.Add(body);
        dlg.Controls.Add(footer);
        int y = 12;
        Button Add(string text, string hint)
        {
            var b = new Button { Text = text, Left = 12, Top = y, Width = 600, Height = 40, TextAlign = ContentAlignment.MiddleLeft };
            var h = new Label { Text = hint, Left = 24, Top = y + 42, Width = 580, Height = 16, ForeColor = Color.DimGray };
            body.Controls.Add(b); body.Controls.Add(h);
            // GUI-M08: the note's line count varies with language/font (English often wraps to two lines, and 16px clipped the lower one).
            // Size it with the same measurement as --check-toolbox-layout and advance y by the actual height, so text never overlaps the next button.
            h.Height = Math.Max(16, TextRenderer.MeasureText(h.Text, h.Font,
                new Size(h.Width, int.MaxValue), TextFormatFlags.WordBreak).Height + 4);
            y += 42 + h.Height + 8;
            return b;
        }
        // v1.1.0: the map editor and Studio are both merged into this exe — this is the easiest entry point to find (the user only has to open this one exe).
        Add(Localizer.T("地图 / 战斗 / 剧情编辑器"), Localizer.T("直接编辑原版 data：房间、对话、战斗、剧情；保存即生成 ntl mod（不写原版 data）"))
            .Click += (_, _) => LaunchTool("mapedit");
        Add(Localizer.T("Studio 脚本编辑器"), Localizer.T("编辑 Lua / NTL live 脚本，带热重载、日志与部署"))
            .Click += (_, _) => LaunchTool("studio");
        Add(Localizer.T("Kristal 宿主合并"), Localizer.T("项目 + 插件 → 一个 mod（插件型 mod 缺宿主时用）"))
            .Click += async (_, _) => await KristalMergeAsync(dlg);
        Add(Localizer.T("制作 B 面存档"), Localizer.T("任意章节直接开 B 面，不用从第二章重打"))
            .Click += async (_, _) => await MakeBSideAsync(dlg);
        Add(Localizer.T("导出资源包"), Localizer.T("data.win → 精灵/声音/字体，可叠加到任意基底"))
            .Click += async (_, _) => await ExportPacksAsync(dlg);
        Add(Localizer.T("检查 mod 冲突"), Localizer.T("只查不部署（退出码 2 = 有冲突），写 conflicts.json"))
            .Click += async (_, _) => await ConflictsCheckAsync(dlg);
        Add(Localizer.T("源码级差异层"), Localizer.T("整包 mod → 可叠加 patch 层（反编译真实改动，绕过索引问题）"))
            .Click += async (_, _) => await LayerFromBaseAsync(dlg);
        // C4 P1-13: profiles used to have an entry point only in the CLI / Web and none in the GUI at all (the A3 audit's "the docs say there is a GUI entry" did not hold).
        // This adds a **read-only** entry point: the data comes from the same source as the CLI (--profile-list --json), so the GUI does not grow its own scanner.
        Add(Localizer.T("配置档（只读）"), Localizer.T("看有哪些配置档、各开了几个 mod。只读：套用请用 CLI --profile-use 或 Web 界面"))
            .Click += async (_, _) =>
            {
                var (rows, err) = await ProfilesDialog.LoadAsync();
                ProfilesDialog.Show(dlg, rows, err);
            };
        // ---- watcher process (the handler for "external chapters" such as Kristal) ----
        //   The game has no built-in function to start a process: picking an external chapter only lets the game write a launch-request.json,
        //   and an external process has to pick it up (see builder/WatchAutostart.cs). With no watcher running, the only thing left is a hint.
        Add(Localizer.T("守候进程：状态 / 立即启动"), Localizer.T("看守候是否在跑、自启装了没有；没在跑就立刻起一个（选中 Kristal 章节需要它）"))
            .Click += async (_, _) =>
            {
                await Program.RunBuilderAsync("--watch-autostart status", Log);
                await Program.RunBuilderAsync("--ensure-watcher", Log);
            };
        Add(Localizer.T("守候进程自启：开启"), Localizer.T("登录 / 解锁 / 每 1 分钟兜底自动拉起守候（计划任务 + 开机启动项，都不需要管理员权限）"))
            .Click += async (_, _) => await Program.RunBuilderAsync("--watch-autostart on", Log);
        Add(Localizer.T("守候进程自启：关闭"), Localizer.T("移除计划任务与开机启动项（不会杀掉当前正在跑的守候）"))
            .Click += async (_, _) => await Program.RunBuilderAsync("--watch-autostart off", Log);

        // ---- deploy speed tier (optional; the cost is written right under the switch, not hidden) ----
        var cbFast = new CheckBox
        {
            Text = Localizer.T("部署加速档（跳过输入重定向）"),
            Left = 12, Top = y + 6, Width = 600, Height = 22,
            Checked = DeployOptions.FastDeploy
        };
        var lblFastCost = new Label
        {
            Text = Localizer.T("开启后部署会附加 --fast-deploy：跳过「输入函数重定向」，部署更快。") + Environment.NewLine +
                   Localizer.T("代价：章节内「控制台输入屏蔽」失效 —— 控制台仍能打开，但游戏自身的 keyboard_check_direct 仍会读到按键。") + Environment.NewLine +
                   Localizer.T("chapter5 实测约省 20 秒（命中输入扫描缓存后约省 1 秒）。默认关闭，随时可改回。") + Environment.NewLine +
                   Localizer.T("缓存签名已包含这个开关（Cache.cs 的 fast 位）：切换后下一次部署会自动重做，不需要清缓存。"),
            Left = 30, Top = y + 30, Width = 586, AutoSize = false, ForeColor = Color.DimGray
        };
        cbFast.CheckedChanged += async (_, _) =>
        {
            if (_suppressFastToggle) return;
            if (cbFast.Checked && !_fastDeployConfirmed)
            {
                // UX-31: state the cost plainly; the first check requires an explicit confirmation; cancelling leaves the setting unchanged.
                var ok = MessageBox.Show(dlg,
                    Localizer.T("部署加速档会跳过「输入函数重定向」：部署更快，但章节内『控制台输入屏蔽』失效 —— 控制台仍能打开，游戏自身的 keyboard_check_direct 仍会读到按键。\n\n确定开启吗？"),
                    Localizer.T("Neutraled — 确认开启部署加速档"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;
                if (!ok)
                {
                    _suppressFastToggle = true;
                    cbFast.Checked = false;
                    _suppressFastToggle = false;
                    return;
                }
                _fastDeployConfirmed = true;
            }
            DeployOptions.FastDeploy = cbFast.Checked;
            DeployOptions.Save(Program.NeutraledRoot);
            Log(cbFast.Checked
                ? Localizer.T("部署加速档：已开启（之后部署会附加 --fast-deploy，控制台输入屏蔽失效）")
                : Localizer.T("部署加速档：已关闭（之后部署会做完整的输入函数重定向）"));
            // C4 P1-10: the cache signature already includes the fast bit (SignatureRaw in builder/Cache.cs), so after switching tiers the next deploy
            // naturally misses and rebuilds — the old "clear the cache automatically / pop up a dialog so you clear it by hand" patch branch is gone (it damaged other chapters' caches).
            Log(Localizer.T("部署加速档：已保存；下一次部署会按新挡位重建（缓存签名包含该开关，无需手动清缓存）"));
        };
        body.Controls.AddRange(new Control[] { cbFast, lblFastCost });

        // The cost note is sized by the actual font metrics (the line count differs between languages) so the text is never clipped; the Close button and the dialog grow with it.
        lblFastCost.Height = TextRenderer.MeasureText(lblFastCost.Text, lblFastCost.Font,
            new Size(lblFastCost.Width, int.MaxValue), TextFormatFlags.WordBreak).Height + 4;

        dlg.CancelButton = close;
        // Natural content height vs available screen height: take the smaller one; when it does not fit, let the body scroll (no more pushing the window off-screen).
        int contentBottom = lblFastCost.Bottom + 16;
        int maxClient = Math.Max(360, SystemInformation.WorkingArea.Height - 120);
        int clientH = Math.Min(contentBottom, maxClient) + footer.Height;
        dlg.ClientSize = new Size(624, clientH);
        close.Left = Math.Max(12, footer.ClientSize.Width - close.Width - 12);
        return dlg;
    }

    private async Task KristalMergeAsync(Form owner)
    {
        using var fbd = new FolderBrowserDialog { Description = Localizer.T("选择 Kristal 宿主项目目录（含 mod.json）") };
        if (fbd.ShowDialog(owner) != DialogResult.OK) return;
        var host = fbd.SelectedPath;

        using var dlg = new Form { Text = Localizer.T("Kristal 宿主合并"), Width = 680, Height = 440, StartPosition = FormStartPosition.CenterParent };
        dlg.Controls.Add(new Label { Text = Localizer.T("宿主: ") + host, Left = 12, Top = 12, Width = 640 });
        var list = new ListBox { Left = 12, Top = 40, Width = 640, Height = 250 };
        dlg.Controls.Add(list);
        var add = new Button { Text = Localizer.T("添加插件目录..."), Left = 12, Top = 300, Width = 150 };
        var del = new Button { Text = Localizer.T("移除选中"), Left = 170, Top = 300, Width = 100 };
        var ok = new Button { Text = Localizer.T("开始合并转换"), Left = 490, Top = 300, Width = 162, DialogResult = DialogResult.OK };
        dlg.Controls.AddRange(new Control[] { add, del, ok });
        add.Click += (_, _) =>
        {
            using var fb = new FolderBrowserDialog { Description = Localizer.T("选择插件 mod 目录（含 scripts/ 或 assets/）") };
            if (fb.ShowDialog(dlg) == DialogResult.OK && !list.Items.Contains(fb.SelectedPath)) list.Items.Add(fb.SelectedPath);
        };
        del.Click += (_, _) => { if (list.SelectedIndex >= 0) list.Items.RemoveAt(list.SelectedIndex); };
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (list.Items.Count == 0) { MessageBox.Show(this, Localizer.T("至少添加一个插件目录"), "Neutraled"); return; }

        var args = new System.Text.StringBuilder();
        args.Append("--kristal-merge \"").Append(host).Append('"');
        foreach (var it in list.Items) args.Append(" --with \"").Append(it).Append('"');
        SetBusy(true, Localizer.T("合并转换中..."));
        var rc = await Program.RunBuilderAsync(args.ToString(), Log);
        SetBusy(false, rc == 0 ? Localizer.T("完成") : Localizer.T("失败（详见日志）"));
        if (rc == 0) await RefreshModsAsync();
    }

    /// <summary>Make a B-side save: rewrite a slot's real save into the B-side state.
    ///
    /// The game only looks at two flags (see the comment in builder/BSide.cs): flag[915] &gt; 0 and flag[916] == 0.
    /// So only three things matter here — which chapter, which slot, and from which stage; no template is imported,
    /// and the position in the save (currentroom / plot) is left alone, so the player carries on from where they were and the story follows the B-side branch.
    /// </summary>
    private async Task MakeBSideAsync(Form owner)
    {
        using var dlg = new Form { Text = Localizer.T("制作 B 面存档"), Width = 560, Height = 360, StartPosition = FormStartPosition.CenterParent };
        var lbl = new Label { Text = Localizer.T("章节（1-5）:"), Left = 12, Top = 18, Width = 120 };
        var num = new NumericUpDown { Left = 140, Top = 14, Width = 60, Minimum = 1, Maximum = 5, Value = 2 };
        var lbl2 = new Label { Text = Localizer.T("槽位（0-2）:"), Left = 12, Top = 58, Width = 120 };
        var slot = new NumericUpDown { Left = 140, Top = 54, Width = 60, Minimum = 0, Maximum = 2, Value = 0 };
        var all = new CheckBox { Text = Localizer.T("全部 3 个槽位"), Left = 220, Top = 56, Width = 180 };
        var lblFrom = new Label { Text = Localizer.T("从哪个槽位复制:"), Left = 12, Top = 98, Width = 120 };
        var from = new ComboBox { Left = 140, Top = 94, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
        from.Items.Add(Localizer.T("就地改写（直接改这个槽位）"));
        for (var i = 0; i < 3; i++) from.Items.Add(Localizer.T("槽位 {0}", i));
        from.SelectedIndex = 0;
        var lblStage = new Label { Text = Localizer.T("起始阶段:"), Left = 12, Top = 138, Width = 120 };
        var stage = new ComboBox { Left = 140, Top = 134, Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var p in Neutraled.Builder.BSide.Phases)
            stage.Items.Add(p.FlagValue.ToString(System.Globalization.CultureInfo.InvariantCulture) + "  " + Localizer.T(p.Title));
        stage.SelectedIndex = 0;
        var hint = new Label
        {
            Text = Localizer.T("B 面开关是存档里的 flag[915] / flag[916]：位置（房间、plot）保持不动，继续玩即按 B 面分支。改写前会自动备份原存档。"),
            Left = 12, Top = 176, Width = 520, Height = 48, ForeColor = Color.DimGray
        };
        var ok = new Button { Text = Localizer.T("确定"), Left = 330, Top = 262, Width = 90, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = Localizer.T("取消"), Left = 430, Top = 262, Width = 90, DialogResult = DialogResult.Cancel };
        dlg.Controls.AddRange(new Control[] { lbl, num, lbl2, slot, all, lblFrom, from, lblStage, stage, hint, ok, cancel });
        dlg.AcceptButton = ok; dlg.CancelButton = cancel;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var phase = Neutraled.Builder.BSide.Phases[Math.Max(0, stage.SelectedIndex)].FlagValue;
        var args = "--make-bside --chapter chapter" + (int)num.Value + " --slot " + (int)slot.Value +
                   " --phase " + phase.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (from.SelectedIndex > 0) args += " --from-slot " + (from.SelectedIndex - 1);
        if (all.Checked) args += " --all-slots";
        SetBusy(true, Localizer.T("改写存档中..."));
        var rc = await Program.RunBuilderAsync(args, Log);
        SetBusy(false, rc == 0 ? Localizer.T("完成") : Localizer.T("失败（详见日志）"));
        MessageBox.Show(this, rc == 0
            ? Localizer.T("B 面存档已创建：进游戏选该章节即可直接开 B 面")
            : Localizer.T("失败，详见日志"), "Neutraled");
    }

    private async Task ExportPacksAsync(Form owner)
    {
        using var ofd = new OpenFileDialog { Filter = Localizer.T("data.win|*.win|所有文件|*.*"), Title = Localizer.T("选择要导出资源的 data.win") };
        if (ofd.ShowDialog(owner) != DialogResult.OK) return;
        var chapter = SelectedChapter();
        if (!RequireSingleChapter(chapter, Localizer.T("该功能"))) return;
        SetBusy(true, Localizer.T("导出资源包中（大文件可能几分钟）..."));
        var rc = await Program.RunBuilderAsync(UiLogic.BuildArgs(UiLogic.ActionKind.Packs, chapter, outPath: ofd.FileName), Log);
        SetBusy(false, rc == 0 ? Localizer.T("导出完成") : Localizer.T("失败（详见日志）"));
    }

    private async Task ConflictsCheckAsync(Form owner)
    {
        var chapter = SelectedChapter();
        if (!RequireSingleChapter(chapter, Localizer.T("该功能"))) return;
        var rc = await Program.RunBuilderAsync(UiLogic.BuildArgs(UiLogic.ActionKind.Conflicts, chapter), Log);
        var conflictsPath = Path.Combine(Program.NeutraledRoot, "conflicts.json");
        var ackPath = Path.Combine(Program.NeutraledRoot, "gui-conflicts-ack.txt");
        if (rc == 0)
        {
            UiLogic.AckConflicts(conflictsPath, ackPath);
            MessageBox.Show(this, Localizer.T("未发现冲突"), "Neutraled");
        }
        else if (UiLogic.ConflictsIsNew(conflictsPath, ackPath))
        {
            // Only a changed content hash counts as a new conflict; after ack the same report never pops up again
            UiLogic.AckConflicts(conflictsPath, ackPath);
            MessageBox.Show(this, Localizer.T("发现冲突：详见日志与 conflicts.json"), "Neutraled");
        }
        else
        {
            Log(Localizer.T("冲突未变（上次已确认，本次不重复提示）"));
        }
    }

    private async Task LayerFromBaseAsync(Form owner)
    {
        using var ofd = new OpenFileDialog { Filter = Localizer.T("data.win|*.win|所有文件|*.*"), Title = Localizer.T("选择整包 mod 的 ref/data.win") };
        if (ofd.ShowDialog(owner) != DialogResult.OK) return;
        var chapter = SelectedChapter();
        if (!RequireSingleChapter(chapter, Localizer.T("该功能"))) return;
        var name = Path.GetFileName(Path.GetDirectoryName(ofd.FileName) ?? "layer");
        SetBusy(true, Localizer.T("反编译提取差异层中..."));
        var rc = await Program.RunBuilderAsync(UiLogic.BuildArgs(UiLogic.ActionKind.LayerFromBase, chapter, name: name, author: "unknown", winPath: ofd.FileName), Log);
        SetBusy(false, rc == 0 ? Localizer.T("完成") : Localizer.T("失败（详见日志）"));
        if (rc == 0) await RefreshModsAsync();
    }

    private async Task OnlineAsync()
    {
        using var q = new Form { Text = Localizer.T("在线获取（GameBanana）"), Width = 640, Height = 480, StartPosition = FormStartPosition.CenterParent };
        var tb = new TextBox { Left = 12, Top = 14, Width = 430 };
        var btnSearch = new Button { Text = Localizer.T("搜索"), Left = 452, Top = 12, Width = 90 };
        var list = new ListBox { Left = 12, Top = 52, Width = 600, Height = 270, Font = new Font("Consolas", 9) };
        var btnFetch = new Button { Text = Localizer.T("下载并转换"), Left = 12, Top = 334, Width = 140, Enabled = false };
        var btnClose = new Button { Text = Localizer.T("关闭"), Left = 520, Top = 334, Width = 92 };
        q.Controls.AddRange(new Control[] { tb, btnSearch, list, btnFetch, btnClose });
        btnClose.Click += (_, _) => q.Close();

        var results = new List<int>();
        var status = new Label { Left = 12, Top = 360, Width = 490, Height = 20, ForeColor = Color.Gainsboro, Text = "" };
        q.Controls.Add(status);
        btnSearch.Click += async (_, _) =>
        {
            var query = tb.Text.Trim();
            if (query == "") { status.Text = Localizer.T("请输入搜索关键词"); return; }
            list.Items.Clear(); results.Clear(); btnFetch.Enabled = false;
            btnSearch.Enabled = false; status.Text = Localizer.T("搜索中…");
            var lines = new List<string>();
            try
            {
                var rc = await Program.RunBuilderAsync($"--search \"{query}\"", l => lines.Add(l));
                // The --search line format is "[GB] index | id | name | author | downloads | updated"
                // (the old GUI looked for "id=", a format that disappeared long ago, so every line was skipped — exactly why it was pure decoration).
                foreach (var l in lines)
                {
                    var t = l.Trim();
                    if (!t.StartsWith("[GB] ", StringComparison.Ordinal)) continue;
                    var parts = t.Substring(5).Split('|');
                    if (parts.Length < 4) continue;
                    if (!int.TryParse(parts[1].Trim(), out var id)) continue;
                    results.Add(id);
                    list.Items.Add($"{parts[2].Trim()}  —  {parts[3].Trim()}  (#{id})");
                }
                status.Text = results.Count > 0
                    ? Localizer.T("找到 {0} 条结果", results.Count)
                    : (rc == 0 ? Localizer.T("没有搜索结果（详见日志）") : Localizer.T("搜索失败，详见日志"));
            }
            catch (Exception ex)
            {
                status.Text = Localizer.T("搜索失败：{0}", ex.Message);
                Log("[Online] " + ex.Message);
            }
            finally { btnSearch.Enabled = true; btnFetch.Enabled = results.Count > 0; }
        };
        btnFetch.Click += async (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= results.Count) return;
            var chapter = SelectedChapter();
            if (!RequireSingleChapter(chapter, Localizer.T("该功能"))) return;
            btnFetch.Enabled = false;
            var rc = await Program.RunBuilderAsync(UiLogic.BuildArgs(UiLogic.ActionKind.Fetch, chapter, results[list.SelectedIndex].ToString()), Log);
            btnFetch.Text = rc == 0 ? Localizer.T("完成 ✓") : Localizer.T("失败");
            if (rc == 0) await RefreshModsAsync();
        };
        q.ShowDialog(this);
    }

    /// <summary>Check installed mods for updates (reads gb_id from mod.json and queries GameBanana Updates).</summary>
    private async Task CheckUpdatesAsync()
    {
        SetBusy(true, Localizer.T("检查更新"));
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Neutraled/0.1");
            int checkedCount = 0, updateCount = 0;
            var updates = new List<(string gb, string name, string cur, string ver)>();

            foreach (ListViewItem item in _modList.Items)
            {
                if (item.Tag is not ModRow row) continue;
                string gbId = "", curVer = "";
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(row.Path),
                        new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (p.Name == "gb_id" || p.Name == "gamebanana_id") gbId = p.Value.ToString();
                        if (p.Name == "version") curVer = p.Value.ToString();
                    }
                }
                catch { }
                if (string.IsNullOrEmpty(gbId)) continue;

                checkedCount++;
                try
                {
                    var json = await http.GetStringAsync($"https://gamebanana.com/apiv11/Mod/{gbId}/Updates?_nPerpage=1");
                    using var udoc = JsonDocument.Parse(json);
                    if (!udoc.RootElement.TryGetProperty("_aRecords", out var recs) || recs.GetArrayLength() == 0) continue;
                    var latest = recs[0];
                    var ver = latest.TryGetProperty("_sVersion", out var v) ? v.ToString() : "";
                    var title = latest.TryGetProperty("_sTitle", out var ti) ? ti.ToString() : "";
                    if (ver != "" && ver.TrimStart('v') != curVer.TrimStart('v'))
                    {
                        updateCount++;
                        updates.Add((gbId, row.Name, curVer, ver));
                        Log($"★ {row.Name}: {curVer} -> {ver}  ({title})");
                    }
                    else Log(Localizer.T("   {0}: 已是最新 ({1})", row.Name, curVer));
                }
                catch (Exception ex) { Log(Localizer.T("   {0}: 检查失败 ({1})", row.Name, ex.Message)); }
            }
            SetBusy(false, updateCount > 0 ? Localizer.T("发现 {0} 个更新", updateCount) : Localizer.T("全部为最新"));
            if (checkedCount == 0) Log(Localizer.T("（没有可用于检查更新的 mod：需要 mod.json 里带 gb_id）"));
            // UX-17: after a read-only check it no longer dead-ends; it offers a clear next step (open the download page, never download/overwrite automatically).
            if (updates.Count > 0)
            {
                var preview = string.Join(Environment.NewLine,
                    updates.Take(5).Select(u => "  " + u.name + ": " + u.cur + " -> " + u.ver));
                if (updates.Count > 5) preview += Environment.NewLine + Localizer.T("  …（还有 {0} 个）", updates.Count - 5);
                var ask = MessageBox.Show(this,
                    Localizer.T("发现 {0} 个更新：\n\n{1}\n\n要打开 GameBanana 下载页吗？（只打开网页，不会自动下载或覆盖）", updates.Count, preview),
                    Localizer.T("Neutraled — 发现更新"), MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (ask == DialogResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo { FileName = "https://gamebanana.com/mods/" + updates[0].gb, UseShellExecute = true }); }
                    catch (Exception ex) { Log(Localizer.T("[检查更新] 打开下载页失败: {0}", ex.Message)); }
                }
            }
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            SetBusy(false, Localizer.T("检查失败"));
            Log(Localizer.T("[检查更新] {0}", ex.Message));
        }
    }

    // ==================== the GUI trio (D3) ====================

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            var marker = Path.Combine(Program.NeutraledRoot, "installed.json");
            if (!File.Exists(marker)) { ShowFirstRunWizard(); return; }
            if (CheckCrashLastSession(out var ci)) { ShowCrashRecovery(ci); return; }
            var conflicts = Path.Combine(Program.NeutraledRoot, "conflicts.json");
            if (File.Exists(conflicts))
            {
                var doc = JsonDocument.Parse(File.ReadAllText(conflicts));
                var errs = doc.RootElement.GetProperty("summary").GetProperty("errors").GetInt32();
                var warns = doc.RootElement.GetProperty("summary").GetProperty("warnings").GetInt32();
                if (errs > 0 || warns > 0)
                {
                    var r = MessageBox.Show(this,
                        Localizer.T("检测到 mod 冲突：\n\n  严重冲突 {0} 个\n  覆盖警告 {1} 个\n\n是否查看详情？", errs, warns),
                        Localizer.T("Neutraled — mod 冲突提醒"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r == DialogResult.Yes) ShowDiagnosticsDialog();
                }
            }
        }
        catch { }
    }

    private void ShowFirstRunWizard()
    {
        MessageBox.Show(this,
            Localizer.T("欢迎使用 Neutraled！\n\n" +
                        "1. 确认游戏目录（自动检测）\n" +
                        "2. 备份原版存档（BASELINE 快照，永不删除）\n" +
                        "3. 选择要启用的 mod\n" +
                        "4. 部署并启动游戏\n\n" +
                        "之后每次启动只需点「部署并启动」。\n" +
                        "游戏内按 F2 可以打开控制台。"),
            Localizer.T("Neutraled — 首次运行向导"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        try
        {
            var exe = FindBuilderExe();
            if (exe != null)
            {
                // Task 49: never let the installer pick a game root on its own here. A portable copy (unzipped into TEMP, or a build
                // tree) used to run --install with no --game, so the installer asked Steam where DELTARUNE lives and copied Neutraled
                // into the real install, rewriting watch scripts and shortcuts — the user saw no target and could not refuse.
                var candidates = Neutraled.Builder.Installer.FindGameDirs();
                var plan = UiLogic.PlanFirstRunInstall(Program.GameRoot, candidates);
                if (plan.Kind == UiLogic.FirstRunTarget.InPlace)
                {
                    RunBuilder(exe, "--install --game \"" + plan.Target + "\"");
                    Log(Localizer.T("已建立原版存档备份（BASELINE）"));
                }
                else if (plan.Kind == UiLogic.FirstRunTarget.Elsewhere)
                {
                    var where = MessageBox.Show(this,
                        Localizer.T("Neutraled 现在不在游戏安装目录里。\n\n要安装到检测到的这个目录吗？\n\n  {0}\n\n会在该目录下创建 Neutraled\\ 并复制内核（不改动 data.win，也不改动存档）。\n选「否」则什么都不写。", plan.Target),
                        Localizer.T("Neutraled — 安装到游戏目录"), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (where == DialogResult.Yes)
                    {
                        RunBuilder(exe, "--install --game \"" + plan.Target + "\"");
                        Log(Localizer.T("已建立原版存档备份（BASELINE）"));
                    }
                    else Log(Localizer.T("已取消自动安装：没有写入任何游戏目录。需要时可运行 ntl-gui.exe --install --game <目录>"));
                }
                else Log(Localizer.T("没有找到 DELTARUNE 安装目录：请运行 ntl-gui.exe --install --game <目录> 手动安装"));
            }
        }
        catch (Exception ex) { Log(Localizer.T("首启初始化失败: {0}", ex.Message)); }
        _ = RefreshModsAsync();   // The first-run wizard is a synchronous method: the list refresh runs in the background so closing the dialog is not blocked
    }

    private bool CheckCrashLastSession(out string info)
    {
        info = "";
        try
        {
            var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE", "Neutraled", "dr-api.log");
            if (!File.Exists(logPath)) return false;
            var text = File.ReadAllText(logPath);
            if (!text.Contains("ERROR in") && !text.Contains("Code Error") && !text.Contains("异常已被隔离")) return false;
            foreach (var line in text.Split((char)10))
                if (line.Contains("ERROR in") || line.Contains("Code Error")) { info = line.Trim(); break; }
            if (info == "") info = Localizer.T("日志里发现 mod 异常记录");
            return true;
        }
        catch { return false; }
    }

    private void ShowCrashRecovery(string info)
    {
        var r = MessageBox.Show(this,
            Localizer.T("检测到上次游戏出现异常。\n\n{0}\n\n可以尝试：\n  • 恢复存档到上一次快照（推荐）\n  • 禁用所有 mod 后重新部署\n  • 先看诊断详情\n\n要恢复存档吗？", info),
            Localizer.T("Neutraled — 异常恢复"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (r == DialogResult.Yes)
        {
            try { var exe = FindBuilderExe(); if (exe != null) { RunBuilder(exe, "--restore-save"); Log(Localizer.T("已恢复存档")); } }
            catch (Exception ex) { Log(Localizer.T("恢复失败: {0}", ex.Message)); }
        }
        else if (r == DialogResult.Cancel) ShowDiagnosticsDialog();
    }

    private void ShowDiagnosticsDialog()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Localizer.T("========== mod 冲突分析 =========="));
        try
        {
            var p = Path.Combine(Program.NeutraledRoot, "conflicts.json");
            if (File.Exists(p))
            {
                var doc = JsonDocument.Parse(File.ReadAllText(p));
                var s = doc.RootElement.GetProperty("summary");
                sb.AppendLine(Localizer.T("  严重冲突: {0}", s.GetProperty("errors").GetInt32()));
                sb.AppendLine(Localizer.T("  覆盖警告: {0}", s.GetProperty("warnings").GetInt32()));
                sb.AppendLine(Localizer.T("  可共存  : {0}", s.GetProperty("ok").GetInt32()));
                sb.AppendLine();
                foreach (var f in doc.RootElement.GetProperty("findings").EnumerateArray())
                {
                    var lvl = f.GetProperty("level").GetString();
                    var tag = lvl == "error" ? Localizer.T("[冲突]") : lvl == "warn" ? Localizer.T("[覆盖]") : Localizer.T("[共存]");
                    sb.AppendLine("  " + tag + "  " + f.GetProperty("target").GetString());
                    sb.AppendLine("      " + (f.GetProperty("detail").GetString() ?? ""));
                    sb.AppendLine();
                }
            }
            else sb.AppendLine(Localizer.T("  （还没有冲突报告，先部署一次）"));
        }
        catch (Exception ex) { sb.AppendLine(Localizer.T("  读取失败: {0}", ex.Message)); }

        sb.AppendLine();
        sb.AppendLine(Localizer.T("========== 存档快照 =========="));
        try
        {
            var bak = Path.Combine(Program.NeutraledRoot, "save-backups");
            if (Directory.Exists(bak))
            {
                foreach (var f in Directory.GetFiles(bak, "*.zip").OrderByDescending(f => f).Take(8))
                {
                    var fi = new FileInfo(f);
                    sb.AppendLine("  " + fi.Name.PadRight(28) + (fi.Length / 1024).ToString().PadLeft(7) + " KB  " + fi.LastWriteTime.ToString("MM-dd HH:mm"));
                }
            }
            else sb.AppendLine(Localizer.T("  （还没有快照）"));
        }
        catch { }

        sb.AppendLine();
        sb.AppendLine(Localizer.T("========== 最近日志 =========="));
        try
        {
            var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE", "Neutraled", "dr-api.log");
            if (File.Exists(logPath))
            {
                var lines = File.ReadAllLines(logPath);
                foreach (var l in lines.Skip(Math.Max(0, lines.Length - 20))) sb.AppendLine("  " + l);
            }
            else sb.AppendLine(Localizer.T("  （无日志）"));
        }
        catch { }

        // GUI-L04: diagnostics also use the generic read-only dialog (with Copy all / Save as).
        ShowTextDialog(Localizer.T("Neutraled — 诊断"), sb.ToString());
    }

    // ==================== GUI-I05: mod list interactions (right-click / double-click / sorting) ====================
    private int _modSortColumn = -1;
    private bool _modSortAsc = true;

    private async Task ToggleSelectedModsAsync()
    {
        if (_busy || _modList.SelectedItems.Count == 0) return;
        foreach (ListViewItem item in _modList.SelectedItems)
        {
            if (item.Tag is not ModRow row) continue;
            var want = !row.Enabled;
            if (!SaveModEnabled(row, want)) continue;
            item.Checked = want;
            if (item.SubItems.Count >= 5) item.SubItems[4].Text = row.Enabled ? Localizer.T("启用") : Localizer.T("禁用");
        }
        NotifyConfigChanged();
        await Task.CompletedTask;
    }

    private void OpenSelectedModFolder()
    {
        var first = _modList.SelectedItems.Cast<ListViewItem>().FirstOrDefault();
        if (first?.Tag is not ModRow row || !File.Exists(row.Path)) return;
        try { Process.Start("explorer.exe", "/select,\"" + row.Path + "\""); }
        catch (Exception ex) { Log(Localizer.T("[警告] 打开文件夹失败: {0}", ex.Message)); }
    }

    private void ShowSelectedModJson()
    {
        var first = _modList.SelectedItems.Cast<ListViewItem>().FirstOrDefault();
        if (first?.Tag is not ModRow row) return;
        try { ShowTextDialog(Localizer.T("mod.json — {0}", row.Name), File.ReadAllText(row.Path)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Neutraled"); }
    }

    private sealed class ModListComparer : System.Collections.IComparer
    {
        private readonly int _col;
        private readonly bool _asc;
        public ModListComparer(int col, bool asc) { _col = col; _asc = asc; }
        public int Compare(object? x, object? y)
        {
            var a = ((ListViewItem)x!).SubItems[_col].Text;
            var b = ((ListViewItem)y!).SubItems[_col].Text;
            return (_asc ? 1 : -1) * string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SortModsByColumn(int column)
    {
        if (column < 0 || column >= _modList.Columns.Count) return;
        if (_modSortColumn == column) _modSortAsc = !_modSortAsc;
        else { _modSortColumn = column; _modSortAsc = true; }
        _modList.ListViewItemSorter = new ModListComparer(column, _modSortAsc);
        _modList.Sort();
    }

    private string? FindBuilderExe()
    {
        // v1.1.0: builder is merged into ntl-gui.exe, so "the builder executable" is this very exe (behaviour is chosen by command-line arguments).
        var p = Program.SelfExe;
        return File.Exists(p) ? p : null;
    }

    /// <summary>Open a sub-tool merged into this exe (mapedit = map/battle/story editor, studio = script editor).
    /// It starts its own child process (keeping each one's own window/lifetime) instead of calling Main in-process (otherwise the main window would be taken over by the sub-tool's
    /// Application.Run, and closing the editor would exit the manager too).</summary>
    private void LaunchTool(string sub)
    {
        try
        {
            Log("> ntl-gui.exe " + sub);
            Process.Start(new ProcessStartInfo
            {
                FileName = Program.SelfExe,
                Arguments = sub,
                UseShellExecute = false,
                WorkingDirectory = Program.NeutraledRoot
            });
        }
        catch (Exception ex) { Log(Localizer.T("启动 builder 失败") + ": " + ex.Message); }
    }

    /// <summary>Run a builder command (for diagnostics/restore/install)</summary>
    private void RunBuilder(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p == null) { Log(Localizer.T("启动 builder 失败")); return; }
            var outp = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            foreach (var line in outp.Split((char)10))
                if (line.Trim().Length > 0) Log("  " + line.TrimEnd());
        }
        catch (Exception ex) { Log(Localizer.T("执行失败: {0}", ex.Message)); }
    }

    // ==================== new feature integration ====================

    /// <summary>Mod relationship dialog (who exported what, who depends on whom)</summary>
    private async Task ShowInteropDialogAsync()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Localizer.T("========== mod 联动关系 =========="));
        sb.AppendLine();

        try
        {
            var modsRoot = Path.Combine(Program.NeutraledRoot, "mods");
            var (installed, loadError) = await ModInstallBridge.LoadAsync(Program.NeutraledRoot);
            if (loadError.Length > 0) sb.AppendLine(Localizer.T("读取失败: {0}", loadError));
            sb.AppendLine(Localizer.T("已安装 mod: {0} 个", installed.Count));
            sb.AppendLine();

            foreach (var m in installed.OrderBy(x => x.Name))
            {
                sb.AppendLine($"  {m.Name}  v{m.Version}  ({m.Author})");
                sb.AppendLine($"      {m.Dir}");
            }
            sb.AppendLine();
            sb.AppendLine(Localizer.T("提示: 游戏内按 F2 输入 mods 可以看到运行时的导出/依赖情况"));
        }
        catch (Exception ex) { sb.AppendLine(Localizer.T("读取失败: {0}", ex.Message)); }

        ShowTextDialog(Localizer.T("Neutraled — mod 联动"), sb.ToString());
    }

    /// <summary>Permission report dialog</summary>
    private void ShowPermissionsDialog()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Localizer.T("========== mod 权限报告 =========="));
        sb.AppendLine();
        try
        {
            var p = Path.Combine(Program.NeutraledRoot, "permissions.json");
            if (File.Exists(p))
            {
                var doc = JsonDocument.Parse(File.ReadAllText(p));
                int n = 0;
                foreach (var m in doc.RootElement.EnumerateArray())
                {
                    n++;
                    var name = m.GetProperty("name").GetString();
                    var und = m.GetProperty("undeclared");
                    var decl = m.GetProperty("declared");
                    sb.AppendLine($"  {name}");
                    if (decl.GetArrayLength() > 0)
                    {
                        sb.Append(Localizer.T("      已声明: "));
                        foreach (var d in decl.EnumerateArray()) sb.Append(d.GetString() + " ");
                        sb.AppendLine();
                    }
                    if (und.GetArrayLength() > 0)
                    {
                        sb.Append(Localizer.T("      ⚠️ 未声明: "));
                        foreach (var d in und.EnumerateArray()) sb.Append(d.GetString() + " ");
                        sb.AppendLine();
                    }
                }
                if (n == 0) sb.AppendLine(Localizer.T("  （所有 mod 都没有敏感操作）"));
            }
            else sb.AppendLine(Localizer.T("  （还没有报告，先部署一次）"));
        }
        catch (Exception ex) { sb.AppendLine(Localizer.T("读取失败: {0}", ex.Message)); }
        sb.AppendLine();
        sb.AppendLine(Localizer.T("权限级别: safe（安全） / risky（注意） / danger（危险）"));

        ShowTextDialog(Localizer.T("Neutraled — mod 权限"), sb.ToString());
    }

    /// <summary>Kristal verification dialog</summary>
    private async void ShowKristalDialog()
    {
        var dlg = new FolderBrowserDialog { Description = Localizer.T("选择 Kristal mod 目录（含 *.lua）") };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        Log(Localizer.T("========== Kristal 批量验证 =========="));
        SetBusy(true, Localizer.T("验证 Kristal 工程…"));
        // UX-12: it used to log "verification complete" without looking at the exit code, so a broken project/bad path also showed success.
        var rc = await Program.RunBuilderAsync("--validate-kristal \"" + dlg.SelectedPath + "\"", Log);
        SetBusy(false, rc == 0 ? Localizer.T("Kristal 验证完成") : Localizer.T("Kristal 验证失败（退出码 {0}）", rc));
        if (rc == 0) Log(Localizer.T("验证完成，报告在 Neutraled/kristal-validation/REPORT.md"));
        else Log(Localizer.T("[错误] Kristal 验证失败（退出码 {0}），详见日志", rc));
    }

    /// <summary>Generic read-only text dialog (shared by diagnostics/relationships/permissions/mod.json).
    /// GUI-L04: adds "Copy all / Save as" and an optional "Refresh" (that button only appears when reload is passed).</summary>
    private void ShowTextDialog(string title, string content, Func<string>? reload = null)
    {
        var form = new Form { Text = title, Width = 860, Height = 640, StartPosition = FormStartPosition.CenterParent };
        var box = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            Dock = DockStyle.Fill, Font = new Font("Consolas", 9),
            WordWrap = false, Text = content
        };
        var bar = new Panel { Dock = DockStyle.Top, Height = 42 };
        var btnCopy = new Button { Text = Localizer.T("复制全部"), Left = 8, Top = 7, Width = 100, Height = 28 };
        btnCopy.Click += (_, _) => { try { Clipboard.SetText(box.Text); } catch { } };
        var btnSave = new Button { Text = Localizer.T("另存为…"), Left = 116, Top = 7, Width = 100, Height = 28 };
        btnSave.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog { Filter = Localizer.T("文本 (*.txt)|*.txt|所有文件|*.*"), FileName = "neutraled.txt" };
            if (sfd.ShowDialog(form) != DialogResult.OK) return;
            try { File.WriteAllText(sfd.FileName, box.Text); }
            catch (Exception ex) { MessageBox.Show(form, ex.Message, "Neutraled"); }
        };
        bar.Controls.AddRange(new Control[] { btnCopy, btnSave });
        if (reload != null)
        {
            var btnReload = new Button { Text = Localizer.T("刷新"), Left = 224, Top = 7, Width = 90, Height = 28 };
            btnReload.Click += (_, _) =>
            {
                try { box.Text = reload(); }
                catch (Exception ex) { box.Text += Environment.NewLine + ex.Message; }
            };
            bar.Controls.Add(btnReload);
        }
        var close = new Button
        {
            Text = Localizer.T("关闭"), Left = form.ClientSize.Width - 108, Top = 7,
            Width = 90, Height = 28, DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        bar.Controls.Add(close);
        form.CancelButton = close;
        form.Controls.Add(box);
        form.Controls.Add(bar);
        form.ShowDialog(this);
    }
}
