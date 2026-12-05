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
    private readonly HashSet<string> _resourceNames = new(StringComparer.OrdinalIgnoreCase);
    private const string UnsavedBufferPath = "(unsaved editor buffer)";
    private Button? _symbolsButton;
    private bool _buildingSymbols;
    private readonly TableLayoutPanel _treeHost = new();
    private readonly TextBox _filter = new();
    private readonly System.Windows.Forms.Timer _filterTimer = new();

    private string? _gameRoot;
    private string? _neutraledRoot;
    private bool _rootPinned;   // Task 51: the opened data.win decided the root, do not re-detect from the exe
    private string? _currentFile;
    /// <summary>Path of the vanilla code file when one is open (read-only; <see cref="_currentFile"/> stays null so it is not treated as a saveable script).</summary>
    private string? _readOnlyPath;
    /// <summary>Task 29: encoding / BOM / line ending / disk identity of the opened script (null for a new file or read-only vanilla code).</summary>
    private CodeFileText? _fileText;
    /// <summary>Task 29: how the "the file changed on disk" question is answered (null = ask the user via <see cref="MerDialog"/>). Yes = overwrite, No = reload, Cancel = stop. Tests set this so Save can run without a UI.</summary>
    internal Func<string, string, DialogResult>? DiskChangeDecisionForTest;
    /// <summary>Task 36: self-test hook for the unsaved-changes prompt; null = ask with MerDialog. Returning true means discard and go on.</summary>
    internal Func<bool>? DiscardDecisionForTest;
    private string _logText = "";
    private bool _loaded;
    private bool _logVisible = true;

    // ---- Vanilla code (decompiled from data.win, read-only) ----
    private string? _dataPath;
    private int _chapter;
    private string? _vanillaDir;
    private TreeNode? _vanillaRoot;
    /// <summary>Task 44: root of the last "search my scripts" result (live + mods). Rebuilt per search; dropped by <see cref="ReloadTree"/>.</summary>
    private TreeNode? _scriptRoot;
    private bool _exporting;
    private bool _searching;
    // Task 37: which search owns the tree. Switching chapters (or starting another search) bumps it, so a result
    // that arrives late cannot repaint the tree with hits from the previous chapter.
    private int _searchGen;
    private Process? _exportProc;

    // ---- Vanilla code content verification (task 15) ----
    // Size + timestamp cannot prove "same content": a rewrite can keep the size and restore the timestamp.
    // The recorded SHA-1 is the only reliable identity, so it is checked in the background and cached per exact file state.
    private bool _verifying;
    private int _verifySeq;
    private VanillaContentVerdict? _contentVerdict;
    private string? _autoVerifiedFor;

    /// <summary>Marker object for the informational child rows under the vanilla root (so a refresh can drop exactly those rows).</summary>
    private static readonly object VanillaNoteTag = new();

    /// <summary>
    /// A finished SHA-1 check tied to one exact data.win state (path + size + modification time).
    /// Internal so the self-test can pin down that a verdict never applies to a re-exported / replaced file.
    /// </summary>
    internal sealed record VanillaContentVerdict(string DataPath, long Length, long MtimeUtcTicks, VanillaVerifyResult Result)
    {
        public bool AppliesTo(string? dataPath, long length, long ticks) =>
            dataPath != null && Length == length && MtimeUtcTicks == ticks
            && VanillaSource.SamePath(DataPath, dataPath);
    }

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

    /// <summary>
    /// Task 36: Ctrl+Z while the code view is showing must undo the script, never the map behind it. The map shortcut table
    /// used to win whenever the focus sat outside the code workspace (toolbar, room list), silently editing a document the
    /// user could not even see. Undo always lands in the editor; with no script history there is an explicit message instead
    /// of a no-op.
    /// </summary>
    public void UndoInEditor()
    {
        _editor.FocusEditor();
        if (_editor.ReadOnly) { StatusChanged?.Invoke("Vanilla code is read-only (from data.win): nothing to undo"); return; }
        if (!_editor.CanUndoText) { StatusChanged?.Invoke("Nothing to undo in the script"); return; }
        _editor.UndoText();
    }

    /// <summary>Task 36: counterpart of <see cref="UndoInEditor"/> for Ctrl+Y.</summary>
    public void RedoInEditor()
    {
        _editor.FocusEditor();
        if (_editor.ReadOnly) { StatusChanged?.Invoke("Vanilla code is read-only (from data.win): nothing to redo"); return; }
        if (!_editor.CanRedoText) { StatusChanged?.Invoke("Nothing to redo in the script"); return; }
        _editor.RedoText();
    }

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

        // Task 51: when the editor already told us which data.win is open, its root wins; detecting from the exe
        // here used to overwrite it, so a portable copy showed (and searched) the wrong live/ and mods/.
        if (!_rootPinned)
        {
            _gameRoot = DetectGameRoot();
            _neutraledRoot = DetectNeutraledRoot(_gameRoot);
        }
        ReloadTree();

        _symbols.Clear();
        _symbols.AddRange(LoadSymbols(_neutraledRoot));
        _editor.SetSymbols(_symbols);

        _logTimer.Start();
        PollLog();
        StatusChanged?.Invoke(_neutraledRoot == null
            ? "Code workspace: Neutraled directory not found (file tree is empty)"
            : $"Code workspace ready: {_neutraledRoot}  ·  {_symbols.Count} symbols");
    }

    /// <summary>
    /// Task 51: points the tree, the symbol table, the open dialogs and the script search at the Neutraled directory that
    /// belongs to the opened document (the same game root FileRole.FindGameRoot derives from the file), instead of the
    /// exe's own location. Callers pass null to fall back to detection.
    /// </summary>
    public void SetProjectRoot(string? gameRoot)
    {
        var neutraled = DetectNeutraledRoot(gameRoot);
        _rootPinned = true;
        if (string.Equals(neutraled, _neutraledRoot, StringComparison.OrdinalIgnoreCase)) return;
        _gameRoot = gameRoot;
        _neutraledRoot = neutraled;
        _symbols.Clear();
        _symbols.AddRange(LoadSymbols(_neutraledRoot));
        _editor.SetSymbols(_symbols);
        if (_loaded) ReloadTree();
        StatusChanged?.Invoke(_neutraledRoot == null
            ? "Code workspace: no Neutraled directory next to this data.win (file tree is empty)"
            : $"Code workspace root: {_neutraledRoot}");
    }

    /// <summary>Test hook: which Neutraled directory the tree / search currently point at (Task 51).</summary>
    internal string? NeutraledRootForTest => _neutraledRoot;

    /// <summary>
    /// Tells the code workspace "which data.win is current": the vanilla code (read-only) tree uses it to locate the cache directory.
    /// Called by EditorForm after opening data.win; if the code pane is not loaded yet, it is only recorded and the tree is built later in EnsureLoaded.
    /// </summary>
    public void SetVanillaSource(string? dataPath, int chapter)
    {
        _dataPath = dataPath;
        _chapter = chapter > 0 ? chapter : 0;
        _vanillaDir = string.IsNullOrEmpty(dataPath) || _chapter <= 0 ? null : VanillaDirFor(_chapter);
        // Task 37: a search still running belongs to the previous data.win. Bumping the generation makes its late result
        // get dropped, and clearing the flag lets the user search the new chapter at once instead of being told to wait.
        _searchGen++;
        _searching = false;
        if (_loaded) RebuildVanillaRoot();
    }


    /// <summary>
    /// Task 71: names the host knows about (rooms, objects, sprites, ...). They are the only non-symbol identifiers
    /// a GML index can call a resource reference; everything else stays a plain identifier.
    /// </summary>
    public void SetResourceNames(IEnumerable<string>? names)
    {
        _resourceNames.Clear();
        if (names == null) return;
        foreach (string? name in names)
            if (!string.IsNullOrWhiteSpace(name)) _resourceNames.Add(name.Trim());
    }

    /// <summary>Task 71 test hook: build the index without opening the dialog.</summary>
    internal GmlSymbolIndex BuildSymbolIndexForTest() => BuildSymbolIndex(SnapshotSymbolIndexInputs());

    /// <summary>Task 71 test hook: point the index at temporary live / vanilla roots without touching the UI tree.</summary>
    internal void SetIndexRootsForTest(string? neutraled, string? vanilla)
    {
        _neutraledRoot = neutraled;
        _vanillaDir = vanilla;
    }

    /// <summary>Task 71 test hook: pretend the editor holds this text (and path), including unsaved content.</summary>
    internal void SetBufferForTest(string? path, string text, bool readOnly = false)
    {
        _currentFile = readOnly ? null : path;
        _readOnlyPath = readOnly ? path : null;
        _fileText = null;
        _editor.ReadOnly = readOnly;
        _editor.Text = text;
    }

    /// <summary>Task 71: everything the index needs, copied on the UI thread so the scan can run in the background.</summary>
    private sealed record SymbolIndexInputs(
        string? NeutraledRoot,
        string? VanillaDir,
        string? CurrentPath,
        string CurrentText,
        bool ReadOnly,
        bool Dirty,
        string[] Resources);

    private SymbolIndexInputs SnapshotSymbolIndexInputs() => new(
        _neutraledRoot,
        _vanillaDir,
        _currentFile ?? _readOnlyPath,
        _editor.Text ?? string.Empty,
        _editor.ReadOnly,
        _editor.Dirty,
        _resourceNames.ToArray());

    /// <summary>
    /// Task 71: one deterministic snapshot of every GML/ntl unit the workspace owns (live, mods, vanilla export),
    /// with the current editor buffer winning over the copy on disk. It never writes and never runs on each keystroke.
    /// </summary>
    private GmlSymbolIndex BuildSymbolIndex(SymbolIndexInputs inputs)
    {
        var units = new Dictionary<string, GmlCodeUnit>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Path, bool ReadOnly)>();

        void Collect(string? root, bool readOnly)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            try
            {
                foreach (string path in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                }))
                {
                    string ext = Path.GetExtension(path);
                    if (!ext.Equals(".gml", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".ntl", StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add((path, readOnly));
                }
            }
            catch
            {
                // An unreadable subtree must not stop the whole index; the remaining roots are still useful.
            }
        }

        if (!string.IsNullOrEmpty(inputs.NeutraledRoot))
        {
            Collect(Path.Combine(inputs.NeutraledRoot, "live"), readOnly: false);
            Collect(Path.Combine(inputs.NeutraledRoot, "mods"), readOnly: false);
        }
        Collect(inputs.VanillaDir, readOnly: true);

        files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        foreach (var file in files)
        {
            if (units.Count >= 6000) break;
            if (units.ContainsKey(file.Path)) continue;
            try
            {
                CodeFileText text = CodeFileText.Read(file.Path);
                units[file.Path] = new GmlCodeUnit(file.Path, DisplayIndexPath(file.Path, inputs.NeutraledRoot, inputs.VanillaDir), text.Text, file.ReadOnly);
            }
            catch
            {
                // Binary / unreadable files are not symbols; text search is still available for them.
            }
        }

        string? current = inputs.CurrentPath;
        if (!string.IsNullOrEmpty(current))
        {
            units[current] = new GmlCodeUnit(current, DisplayIndexPath(current, inputs.NeutraledRoot, inputs.VanillaDir), inputs.CurrentText,
                inputs.ReadOnly, inputs.Dirty);
        }
        else if (!string.IsNullOrEmpty(inputs.CurrentText))
        {
            units[UnsavedBufferPath] = new GmlCodeUnit(UnsavedBufferPath, UnsavedBufferPath,
                inputs.CurrentText, inputs.ReadOnly, IsBuffer: true);
        }

        return GmlSymbolIndex.Build(units.Values, inputs.Resources);
    }

    private static string DisplayIndexPath(string path, string? neutraledRoot, string? vanillaDir)
    {
        if (!string.IsNullOrEmpty(neutraledRoot))
        {
            string root = Path.GetFullPath(neutraledRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return "(Neutraled)\\" + path.Substring(root.Length);
        }
        if (!string.IsNullOrEmpty(vanillaDir))
        {
            string root = Path.GetFullPath(vanillaDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return "(vanilla)\\" + path.Substring(root.Length);
        }
        return path;
    }

    /// <summary>
    /// Task 71: the scan reads thousands of files, so it runs on a background thread over a UI-thread snapshot.
    /// The editor stays responsive and the button is disabled until the dialog is ready.
    /// </summary>
    private async void OpenSymbolIndex()
    {
        if (_buildingSymbols) return;
        SymbolIndexInputs inputs = SnapshotSymbolIndexInputs();
        _buildingSymbols = true;
        if (_symbolsButton != null) _symbolsButton.Enabled = false;
        Cursor previous = Cursor;
        Cursor = Cursors.WaitCursor;
        try
        {
            StatusChanged?.Invoke("Symbol index: scanning live, mods and the vanilla export in the background...");
            GmlSymbolIndex index = await Task.Run(() => BuildSymbolIndex(inputs));
            if (IsDisposed) return;
            if (index.DefinitionCount == 0 && index.ReferenceCount == 0)
            {
                StatusChanged?.Invoke("Symbol index: no .gml / .ntl files were found under live, mods or the vanilla export");
                return;
            }
            StatusChanged?.Invoke($"Symbol index: {index.DefinitionCount} definition(s), {index.ReferenceCount} reference(s), {index.DiagnosticCount} diagnostic(s)");
            using var dialog = new GmlSymbolsDialog(index, JumpToIndexedLocation);
            dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            if (!IsDisposed) StatusChanged?.Invoke("Symbol index failed: " + ex.Message);
        }
        finally
        {
            _buildingSymbols = false;
            if (!IsDisposed)
            {
                Cursor = previous;
                if (_symbolsButton != null) _symbolsButton.Enabled = true;
            }
        }
    }

    private void JumpToIndexedLocation(string path, int line, bool readOnly)
    {
        bool inEditor = path == UnsavedBufferPath
            || string.Equals(path, _currentFile, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, _readOnlyPath, StringComparison.OrdinalIgnoreCase);
        if (inEditor)
        {
            bool exact = _editor.GoToLine(line);
            StatusChanged?.Invoke(exact
                ? "Jumped to line " + line + " in the current editor buffer"
                : "Line " + line + " is past the end of the current buffer; jumped to its last line");
            return;
        }
        OpenPath(path, readOnly, line);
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

        Btn("New", 52, NewFile, "Create an empty script (Ctrl+N). Choose the path on save; it defaults to Neutraled\\live.");
        Btn("Open", 52, OpenFileDialog, "Open .ntl / .gml / .json / .txt (Ctrl+O).");
        Btn("Save", 52, () => Save(_currentFile), "Save the current file (Ctrl+S, UTF-8 without BOM).");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("Refresh", 52, ReloadTree, "Rescan live / mods / docs (use after creating or deleting files outside the editor).");
        Btn("Complete", 52, () => _editor.ShowCompletion(), "Show the completion list (Ctrl+Space): built-in functions + host functions and mod symbols from api-registry.");
        _symbolsButton = Btn("Symbols", 70, OpenSymbolIndex, "Index GML functions / macros / scripts and resource references in live, mods and the vanilla export, then browse definitions, usages and diagnostics. The current editor text (even unsaved) is used; nothing is written.");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("Hot reload", 68, RequestHotReload, "Writes <Neutraled>\\reload.flag: the game reloads live scripts on the next frame (use this after editing live scripts; no game restart needed).");
        Btn("Open folder", 78, OpenNeutraledDir, "Open the Neutraled root folder in Explorer (live / mods / docs are all under it).");
        Btn("Log", 52, () => { LogVisible = !LogVisible; }, "Show / hide the bottom log (reads the tail of %LOCALAPPDATA%\\DELTARUNE\\Neutraled\\dr-api.log).");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("Export vanilla", 68, ExportVanillaCode, "Decompile all code of the current data.win into a read-only text tree (%APPDATA%\\Neutraled\\mapedit\\vanilla\\ch<N>); it runs in the background and does not block the script editor.");
        Btn("Search vanilla", 56, SearchVanillaContent, "Scan all vanilla code for the keyword in the filter box (in the background); results appear in the left tree, double-click to jump to that line.");
        flow.Controls.Add(new Panel { Width = 1, Height = 26, BackColor = Theme.Line, Margin = new Padding(6, 1, 6, 0) });
        Btn("Verify", 52, () => StartContentVerify(auto: false), "Hash the current data.win (SHA-1) in the background and compare it with the export record: only a hash match proves the vanilla code tree comes from this data.win (size + timestamp alone miss an in-place rewrite). Runs off the GUI thread; one check at a time.");

        _fileLabel.Text = "No file open";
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
        tip.SetToolTip(_tree, "Vanilla code (read-only) = vanilla logic decompiled from the current data.win\nlive = runtime scripts (hot-reloaded in game)\nmods = compile-time mods\ndocs = documentation\nDouble-click to open; vanilla code is read-only, Ctrl+S does not write to disk");

        // A filter box above the file tree (filters vanilla code file names; together with the "Search vanilla" button it can search full text).
        _treeHost.Dock = DockStyle.Fill;
        _treeHost.ColumnCount = 3;
        _treeHost.RowCount = 2;
        _treeHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        // 72 px so the "Scripts" label is not clipped (58 showed "Script"); the second column holds "Verify".
        _treeHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        _treeHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        _treeHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        _treeHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _treeHost.BackColor = Theme.Bg1;
        _treeHost.Margin = new Padding(0);

        _filter.Dock = DockStyle.Fill;
        _filter.BorderStyle = BorderStyle.FixedSingle;
        _filter.BackColor = Theme.Bg2;
        _filter.ForeColor = Theme.Text;
        _filter.Font = Theme.UI(9f);
        _filter.PlaceholderText = "Filter vanilla code / search scripts";
        _filter.Margin = new Padding(0);
        _filter.TextChanged += (_, _) => { _filterTimer.Stop(); _filterTimer.Start(); };
        _tips.SetToolTip(_filter, "Type a file name fragment → list only matching vanilla code files; type a keyword and click \"Search vanilla\" (decompiled data.win code) or \"Search scripts\" (your own Neutraled\\live + mods scripts) → search the full text.");

        // The toolbar runs out of horizontal room on a 1500 px window (the "Verify" button at its end gets clipped),
        // and the verdict it produces is shown in this tree, so keep a second entry point right next to the filter box.
        // Task 44: same reason for "Search scripts" — the toolbar is already full, and the hits land in this tree.
        var scriptsBtn = new Button { Text = "Scripts", Dock = DockStyle.Fill, Height = 26, Margin = new Padding(2, 0, 0, 0) };
        Theme.StyleButton(scriptsBtn);
        scriptsBtn.Click += (_, _) => SearchProjectContent();
        _tips.SetToolTip(scriptsBtn, "Full-text search of your own scripts (Neutraled\\live + mods) for the keyword in the filter box; results appear at the top of the tree and double-click opens a hit at that line (writable, Ctrl+S saves it).");

        var verifyBtn = new Button { Text = "Verify", Dock = DockStyle.Fill, Height = 26, Margin = new Padding(2, 0, 0, 0) };
        Theme.StyleButton(verifyBtn);
        verifyBtn.Click += (_, _) => StartContentVerify(auto: false);
        _tips.SetToolTip(verifyBtn, "Re-check whether the vanilla code tree matches the current data.win (SHA-1, in the background). Same as the toolbar button of the same name.");

        _tree.Margin = new Padding(0);
        _treeHost.Controls.Add(_filter, 0, 0);
        _treeHost.Controls.Add(scriptsBtn, 1, 0);
        _treeHost.Controls.Add(verifyBtn, 2, 0);
        _treeHost.Controls.Add(_tree, 0, 1);
        _treeHost.SetColumnSpan(_tree, 3);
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
            // Task 44: search hits point at files on disk; rescanning the tree means the files may be gone, so drop the old result.
            _scriptRoot = null;
            AddVanillaRoot();

            if (string.IsNullOrEmpty(_neutraledRoot) || !Directory.Exists(_neutraledRoot))
            {
                _tree.Nodes.Add(new TreeNode("(Neutraled directory not found)") { ForeColor = Theme.TextDim });
            }
            else
            {
                AddRoot("live", Path.Combine(_neutraledRoot, "live"), "Runtime scripts: after editing, write reload.flag to hot-reload");
                AddRoot("mods", Path.Combine(_neutraledRoot, "mods"), "Compile-time mods");
                AddRoot("docs", Path.Combine(_neutraledRoot, "docs"), "Documentation");
                if (_tree.Nodes.Count <= 1) _tree.Nodes.Add(new TreeNode("(directory is empty)") { ForeColor = Theme.TextDim });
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
        else node.Nodes.Add(new TreeNode("(does not exist)") { ForeColor = Theme.TextDim });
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
            var item = new TreeNode(Path.GetFileName(f)) { Tag = f, ToolTipText = f + "\n" + size + " bytes" };
            parent.Nodes.Add(item);
        }
    }

    // ------------------------------------------------------------------ Vanilla code (read-only)

    private void AddVanillaRoot()
    {
        TreeNode root;
        if (_vanillaDir == null)
        {
            root = new TreeNode("Vanilla code (read-only) · no data.win open")
            {
                ForeColor = Theme.TextDim,
                ToolTipText = "Open a data.win to decompile its code and read it",
            };
        }
        else if (!VanillaDirReady(_vanillaDir))
        {
            root = new TreeNode("Vanilla code (read-only) · ch" + _chapter + " · not exported")
            {
                ForeColor = Theme.TextDim,
                ToolTipText = "cache: " + _vanillaDir + "\nnot exported yet: click \"Export vanilla\" in the toolbar",
            };
            root.Nodes.Add(new TreeNode("(click \"Export vanilla\" in the toolbar to decompile data.win)") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
        }
        else
        {
            root = new TreeNode("Vanilla code (read-only) · ch" + _chapter);
            foreach (var sub in new[] { "objects", "scripts", "rooms", "child", "orphan" })
            {
                var dir = Path.Combine(_vanillaDir, sub);
                if (!Directory.Exists(dir)) continue;
                root.Nodes.Add(MakeVanillaDirNode(sub, dir));
            }
            if (root.Nodes.Count == 0)
                root.Nodes.Add(new TreeNode("(nothing exported yet; click \"Export vanilla\" to run it again)") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
            var (vstate, vinfo) = ApplyVanillaRootState(root);
            MaybeAutoVerify(vstate, vinfo);
        }
        _tree.Nodes.Insert(0, root);
        _vanillaRoot = root;
    }

    /// <summary>
    /// Writes the freshness of the vanilla tree onto its root: title suffix, colour and explanation rows.
    /// Shared by the initial build and by every refresh after a content check, so the same rules apply everywhere.
    /// Returns the verdict plus the parsed record, so the caller can decide whether an automatic check is worth starting.
    /// </summary>
    private (VanillaFreshness State, VanillaSourceInfo? Info) ApplyVanillaRootState(TreeNode root)
    {
        // Drop earlier explanation rows; the directory rows and their expansion state stay untouched.
        while (root.Nodes.Count > 0 && ReferenceEquals(root.Nodes[0].Tag, VanillaNoteTag)) root.Nodes.RemoveAt(0);

        // Export record vs current data.win. Every deployment rewrites data.win, while the tree still holds the previous export;
        // without a warning the user would compare vanilla behavior against old code or copy old resource indices — silent errors that are harder to spot than failures.
        // Step 1 is cheap metadata (path + size + modification time); step 2 is the recorded SHA-1, which only a background check may compute.
        var vinfo = VanillaSource.Read(_vanillaDir);
        var vstate = VanillaSource.Compare(vinfo, _dataPath, out var vwhy);
        // A finished check for exactly this file state promotes "size/time match" to Fresh, or demotes it to Stale.
        // Suspect / Stale / Unknown keep winning inside ApplyContent, so a hash match can never whitewash them.
        if (vstate == VanillaFreshness.Unverified && _contentVerdict != null
            && TryStat(_dataPath, out var lenNow, out var ticksNow)
            && _contentVerdict.AppliesTo(_dataPath, lenNow, ticksNow))
            vstate = VanillaSource.ApplyContent(vstate, vwhy, _contentVerdict.Result, out vwhy);

        var title = "Vanilla code (read-only) · ch" + _chapter;
        if (vstate == VanillaFreshness.Suspect) title += " · ⚠ changed during export";
        else if (vstate == VanillaFreshness.Stale) title += " · ⚠ stale";
        else if (vstate == VanillaFreshness.Unverified) title += _verifying ? " · verifying…" : " · content unverified";
        else if (vstate == VanillaFreshness.Unknown) title += " · unverified";
        root.Text = title;
        root.ForeColor = vstate == VanillaFreshness.Unknown || vstate == VanillaFreshness.Unverified ? Theme.TextDim
                       : vstate == VanillaFreshness.Fresh ? Theme.Orange
                       : Theme.Red;

        var notes = new List<TreeNode>();
        string stateNote;
        switch (vstate)
        {
            case VanillaFreshness.Suspect:
                notes.Add(new TreeNode("⚠ " + vwhy) { ForeColor = Theme.Red, Tag = VanillaNoteTag });
                notes.Add(new TreeNode("(cannot be used as code for the current data.win; click \"Export vanilla\" in the toolbar to export again)") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
                stateNote = "⚠ This tree changed while being generated: " + vwhy + "; re-export recommended";
                break;
            case VanillaFreshness.Stale:
                notes.Add(new TreeNode("⚠ Stale: " + vwhy) { ForeColor = Theme.Red, Tag = VanillaNoteTag });
                notes.Add(new TreeNode("(click \"Export vanilla\" in the toolbar to update; ch2 takes about 40 seconds in practice)") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
                stateNote = "⚠ The code in this tree is not from the current data.win: " + vwhy;
                break;
            case VanillaFreshness.Fresh:
                notes.Add(new TreeNode("✔ SHA-1 matches the current data.win (" + ShortSha(_contentVerdict?.Result.CurrentSha1) + ")") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
                stateNote = "Verified: the content hash matches the current data.win";
                break;
            case VanillaFreshness.Unverified:
                notes.Add(new TreeNode("(" + vwhy + ")") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
                if (!_verifying && vinfo != null && vinfo.HasSha1 && TryStat(_dataPath, out _, out _))
                    notes.Add(new TreeNode("(click \"Verify\" in the toolbar to hash the current data.win and confirm)") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
                stateNote = "Not verified: " + vwhy;
                break;
            default:
                notes.Add(new TreeNode("(" + vwhy + ")") { ForeColor = Theme.TextDim, Tag = VanillaNoteTag });
                stateNote = "Unverified: " + vwhy;
                break;
        }

        for (int i = notes.Count - 1; i >= 0; i--) root.Nodes.Insert(0, notes[i]);
        root.ToolTipText = "Source: " + (_dataPath ?? "?") + "\ncache: " + _vanillaDir
                           + "\nread-only: Ctrl+S does not write to disk and does not modify data.win"
                           + (stateNote.Length > 0 ? "\n" + stateNote : "");
        return (vstate, vinfo);
    }

    /// <summary>
    /// Starts one background SHA-1 check per data.win state (path + size + mtime). The tree must not stay "content unverified" forever,
    /// but the GUI thread must never read a 68-170 MB file, and rebuilding the tree must not rehash the same state again.
    /// </summary>
    private void MaybeAutoVerify(VanillaFreshness state, VanillaSourceInfo? info)
    {
        if (_verifying || state != VanillaFreshness.Unverified || info == null || !info.HasSha1) return;
        if (!TryStat(_dataPath, out var len, out var ticks)) return;
        var key = (_dataPath ?? "") + "|" + len + "|" + ticks;
        if (string.Equals(_autoVerifiedFor, key, StringComparison.Ordinal)) return;
        _autoVerifiedFor = key;
        // Do not start it inside the tree build: the check must not run while ReloadTree holds BeginUpdate.
        try { BeginInvoke(new Action(() => StartContentVerify(auto: true))); } catch { }
    }

    /// <summary>
    /// Hashes the current data.win on a worker thread and updates the vanilla root. One run at a time; a request while a run is
    /// in progress is ignored instead of queueing more hashes of the same file.
    /// </summary>
    private void StartContentVerify(bool auto)
    {
        if (_verifying)
        {
            if (!auto) StatusChanged?.Invoke("A vanilla code content check is already running…");
            return;
        }
        if (_vanillaDir == null || string.IsNullOrEmpty(_dataPath))
        {
            if (!auto) StatusChanged?.Invoke("Open a data.win first, then verify the vanilla code against it");
            return;
        }
        var vinfo = VanillaSource.Read(_vanillaDir);
        if (vinfo == null)
        {
            if (!auto) StatusChanged?.Invoke("No export record to verify against; export the vanilla code first");
            return;
        }
        if (!vinfo.HasSha1)
        {
            if (!auto) StatusChanged?.Invoke("The export record has no usable SHA-1 (old export); export the vanilla code again to record it");
            return;
        }

        _verifying = true;
        int seq = ++_verifySeq;
        var dataPath = _dataPath!;
        var dir = _vanillaDir;
        StatusChanged?.Invoke((auto ? "Checking" : "Verifying") + " the vanilla code against " + Path.GetFileName(dataPath) + " (SHA-1, background)…");
        RefreshVanillaRootState();

        Task.Run(() =>
        {
            VanillaVerifyResult res;
            try { res = VanillaSource.VerifyContent(vinfo, dataPath); }
            catch (Exception ex) { res = new VanillaVerifyResult(VanillaContentCheck.Failed, "", "Verification failed: " + ex.GetType().Name + ": " + ex.Message, false); }
            try { BeginInvoke(new Action(() => FinishContentVerify(seq, dataPath, dir, res))); } catch { }
        });
    }

    /// <summary>UI-thread completion of a content check; a result that no longer matches the open data.win is dropped.</summary>
    private void FinishContentVerify(int seq, string dataPath, string dir, VanillaVerifyResult res)
    {
        if (seq != _verifySeq) return;
        _verifying = false;
        if (!string.Equals(dir, _vanillaDir, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(dataPath, _dataPath, StringComparison.OrdinalIgnoreCase))
            return;
        if (TryStat(_dataPath, out var len, out var ticks))
            _contentVerdict = new VanillaContentVerdict(dataPath, len, ticks, res);

        if (res.Check == VanillaContentCheck.Match)
            StatusChanged?.Invoke("Vanilla code verified: SHA-1 matches " + Path.GetFileName(dataPath) + " (" + ShortSha(res.CurrentSha1) + ")");
        else if (res.Check == VanillaContentCheck.Mismatch)
            StatusChanged?.Invoke("Vanilla code does NOT match the current data.win: " + res.Reason);
        else
            StatusChanged?.Invoke("Vanilla code could not be verified: " + res.Reason);
        RefreshVanillaRootState();
    }

    /// <summary>Re-evaluates the vanilla root after a check finished: only the state rows change, so expansion state survives.</summary>
    private void RefreshVanillaRootState()
    {
        if (_vanillaRoot == null || _vanillaDir == null) return;
        try { ApplyVanillaRootState(_vanillaRoot); } catch { }
    }

    /// <summary>Current size / modification time of a file (false when it cannot be read), used to tie a content verdict to one file state.</summary>
    private static bool TryStat(string? path, out long length, out long ticks)
    {
        length = -1;
        ticks = -1;
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            var f = new FileInfo(path!);
            if (!f.Exists) return false;
            length = f.Length;
            ticks = f.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch { return false; }
    }

    /// <summary>First 12 hex characters, enough to compare two hashes by eye.</summary>
    private static string ShortSha(string? sha)
    {
        var v = (sha ?? "").Trim();
        return v.Length <= 12 ? v : v.Substring(0, 12) + "…";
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
            catch { parent.Nodes.Add(new TreeNode("(read failed)") { ForeColor = Theme.TextDim }); return; }

            foreach (var d in dirs)
            {
                var n = new TreeNode(Path.GetFileName(d)) { Tag = new VanillaDirRef(d), ForeColor = Theme.TextDim, ToolTipText = d };
                n.Nodes.Add(new TreeNode(LazyMark) { ForeColor = Theme.TextDim });
                parent.Nodes.Add(n);
            }
            foreach (var f in files)
                parent.Nodes.Add(new TreeNode(Path.GetFileName(f)) { Tag = new VanillaFileRef(f), ToolTipText = f });

            if (parent.Nodes.Count == 0) parent.Nodes.Add(new TreeNode("(empty)") { ForeColor = Theme.TextDim });
        }
        finally { _tree.EndUpdate(); }
    }

    /// <summary>Filters vanilla code by file name (including subdirectories); returns relative paths.</summary>
    public static List<string> FilterVanillaFiles(string dir, string keyword) => FilterVanillaFiles(dir, keyword, out _);

    /// <summary>
    /// Same filter, but reports whether the cap cut the list short. Task 37: the UI printed "3000 files" for a list that
    /// may have many more, so the count read as complete (the full-text search had the same problem, fixed in task 33).
    /// </summary>
    public static List<string> FilterVanillaFiles(string dir, string keyword, out bool truncated, int max = 3000)
    {
        var result = new List<string>();
        truncated = false;
        if (string.IsNullOrWhiteSpace(keyword) || !Directory.Exists(dir)) return result;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.gml", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(Path.GetRelativePath(dir, f));
                    // One past the cap is what proves the list is incomplete; exactly at the cap is a complete result.
                    if (result.Count > max) { result.RemoveAt(result.Count - 1); truncated = true; break; }
                }
            }
        }
        catch { }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>One vanilla code hit: file, relative path, line number, and the line's text.</summary>
    public sealed record VanillaHit(string Path, string Rel, int Line, string Text);

    /// <summary>
    /// Search result plus whether the hit cap cut the list short. Without the flag the UI reports "800 hits" for a search
    /// that may have thousands, which reads as "this is all of them" and sends the user looking for a hit that is not listed.
    /// </summary>
    public sealed record VanillaSearchResult(List<VanillaHit> Hits, bool Truncated, int UnreadableFiles = 0, string? Error = null);

    /// <summary>Full-text search of vanilla code (line by line). Used by the "Search vanilla" button; results capped at <paramref name="max"/>.</summary>
    public static VanillaSearchResult SearchVanilla(string dir, string keyword, int max = 800)
    {
        var hits = new List<VanillaHit>();
        if (string.IsNullOrWhiteSpace(keyword) || !Directory.Exists(dir)) return new VanillaSearchResult(hits, false);
        int unreadable = 0;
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
                        // Task 37: exactly max hits is a complete list; only a hit past the cap proves it was cut short.
                        if (hits.Count > max) { hits.RemoveAt(hits.Count - 1); return new VanillaSearchResult(hits, true, unreadable); }
                    }
                }
                // Task 37: a file that cannot be read is a hole in the result. Count it so the UI can say so instead of
                // presenting a partial list as if nothing were missing.
                catch { unreadable++; }
            }
        }
        // Task 37: an enumeration failure used to return the hits collected so far, indistinguishable from "no matches".
        catch (Exception ex) { return new VanillaSearchResult(hits, false, unreadable, ex.Message); }
        return new VanillaSearchResult(hits, false, unreadable);
    }

    /// <summary>
    /// Task 44: extensions a "search my scripts" run looks at. Only code the editor can open and save —
    /// <see cref="CodeExts"/> also carries .json / .md / .txt / .ini, which are data or documentation, not scripts.
    /// </summary>
    private static readonly string[] ScriptExts = { ".ntl", ".gml" };

    /// <summary>
    /// Full-text search of the project's own scripts: Neutraled\live (runtime, hot-reloaded) and Neutraled\mods
    /// (compile-time). Task 44: until now the workspace could only search vanilla code decompiled from data.win, so
    /// finding a keyword in the scripts being edited meant opening files one by one.
    /// <para>Rel keeps the "live\..." / "mods\..." prefix so a hit always says which tree it came from.</para>
    /// <para>Files are decoded with <see cref="CodeFileText"/> (the same detection as opening them), so a GBK or UTF-16
    /// script is searched as the text the editor shows; a plain UTF-8 read would make non-ASCII keywords miss.</para>
    /// </summary>
    public static VanillaSearchResult SearchProjectScripts(string? neutraledRoot, string keyword, int max = 800)
    {
        var hits = new List<VanillaHit>();
        if (string.IsNullOrWhiteSpace(keyword) || string.IsNullOrEmpty(neutraledRoot) || !Directory.Exists(neutraledRoot))
            return new VanillaSearchResult(hits, false);
        int unreadable = 0;
        var files = new List<string>();
        foreach (var sub in new[] { "live", "mods" })
        {
            var dir = Path.Combine(neutraledRoot!, sub);
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    if (ScriptExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) files.Add(f);
            }
            catch (Exception ex) { return new VanillaSearchResult(hits, false, unreadable, ex.Message); }
        }
        // A stable order keeps two runs over the same tree equal (and the hit cap predictable) instead of following
        // whatever order the file system returned.
        files.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var rel = Path.GetRelativePath(neutraledRoot!, f);
            string text;
            try { text = CodeFileText.Read(f).Text; }
            catch { unreadable++; continue; }
            int lineNo = 0;
            foreach (var line in text.Split(CodeFileText.Lf))
            {
                lineNo++;
                if (line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                hits.Add(new VanillaHit(f, rel, lineNo, line.Trim()));
                // Exactly max hits is a complete list; one past it is what proves the cap cut the result short (task 37).
                if (hits.Count > max) { hits.RemoveAt(hits.Count - 1); return new VanillaSearchResult(hits, true, unreadable); }
            }
        }
        return new VanillaSearchResult(hits, false, unreadable);
    }

    private void ApplyFilter()
    {
        var kw = _filter.Text.Trim();
        if (_vanillaRoot == null) return;
        // Task 37: with no data.win open there is nothing to filter. Rebuilding the tree here wiped its expansion state on
        // every keystroke and silently ignored the keyword.
        if (_vanillaDir == null)
        {
            StatusChanged?.Invoke("Vanilla code filter: open a data.win first (the tree was left as it is)");
            return;
        }
        if (kw.Length == 0) { ReloadTree(); return; }

        var files = FilterVanillaFiles(_vanillaDir, kw, out bool truncated);
        _tree.BeginUpdate();
        try
        {
            _vanillaRoot.Text = "Vanilla code (read-only) · ch" + _chapter + " · filter \"" + kw + "\" → " + files.Count + (truncated ? "+" : "") + " files";
            _vanillaRoot.ForeColor = files.Count > 0 ? Theme.Orange : Theme.TextDim;
            _vanillaRoot.Nodes.Clear();
            foreach (var rel in files)
                _vanillaRoot.Nodes.Add(new TreeNode(rel) { Tag = new VanillaFileRef(Path.Combine(_vanillaDir, rel)), ToolTipText = Path.Combine(_vanillaDir, rel) });
            if (files.Count == 0)
                _vanillaRoot.Nodes.Add(new TreeNode("(no file names match; click \"Search vanilla\" to search the full text)") { ForeColor = Theme.TextDim });
            // Task 37: the cap used to be invisible here (the full-text search was fixed in task 33, this path was missed).
            if (truncated)
                _vanillaRoot.Nodes.Add(new TreeNode("(file cap reached: more than " + files.Count + " file names match — type more of the name)") { ForeColor = Theme.TextDim });
            _vanillaRoot.Expand();
        }
        finally { _tree.EndUpdate(); }
        StatusChanged?.Invoke("Vanilla code filtered by file name \"" + kw + "\": " + files.Count + (truncated ? "+ (the file cap was reached; type more of the name)" : "") + " files");
    }

    private void SearchVanillaContent()
    {
        if (_vanillaDir == null) { StatusChanged?.Invoke("Vanilla code: open a data.win first"); return; }
        if (!VanillaDirReady(_vanillaDir)) { StatusChanged?.Invoke("Vanilla code has not been exported yet: click \"Export vanilla\" to run it once"); return; }
        var kw = _filter.Text.Trim();
        if (kw.Length == 0) { StatusChanged?.Invoke("Type a keyword in the filter box first, then click \"Search vanilla\""); return; }
        if (_searching) { StatusChanged?.Invoke("The previous search is still running…"); return; }

        _searching = true;
        StatusChanged?.Invoke("Searching all vanilla code for \"" + kw + "\"…");
        var dir = _vanillaDir;
        var kwLocal = kw;
        var chapter = _chapter;
        int gen = ++_searchGen;
        Task.Run(() => SearchVanilla(dir, kwLocal, 800)).ContinueWith(t =>
        {
            // Task 37: a dead task is a failure, not an empty result set.
            var result = t.IsCompletedSuccessfully ? t.Result : new VanillaSearchResult(new List<VanillaHit>(), false, 0, t.Exception?.GetBaseException().Message ?? "the search task ended without a result");
            try { BeginInvoke(() => ShowSearchResults(kwLocal, chapter, gen, result)); }
            catch { _searching = false; }
        });
    }

    /// <summary>Paints one search result onto the vanilla root. <paramref name="gen"/> ties it to the search that is still current.</summary>
    private void ShowSearchResults(string keyword, int chapter, int gen, VanillaSearchResult result)
    {
        // Task 37: the tree was rebuilt while this search was running (chapter switched, another search started).
        // Painting now would mix the previous chapter's hits into the new tree, under a title that does not say where they came from.
        if (gen != _searchGen) return;
        _searching = false;
        if (_vanillaRoot == null) return;
        var hits = result.Hits;
        _tree.BeginUpdate();
        try
        {
            _vanillaRoot.Nodes.Clear();
            if (result.Error != null)
            {
                // Task 37: a scan that broke (permissions, a vanished export directory, a dead task) used to return an empty
                // list, which the UI reported as "no matches" — the user then concludes the keyword does not occur.
                _vanillaRoot.Text = "Vanilla code search \"" + keyword + "\" · ch" + chapter + " → search failed";
                _vanillaRoot.ForeColor = Theme.Red;
                _vanillaRoot.Nodes.Add(new TreeNode("(search failed: " + result.Error + ")") { ForeColor = Theme.Red });
                _vanillaRoot.Expand();
                StatusChanged?.Invoke("Vanilla code search failed (ch" + chapter + "): " + result.Error);
                return;
            }
            // Task 37: name the source. Without the chapter a late result looks like it came from whatever is open now.
            _vanillaRoot.Text = "Vanilla code search \"" + keyword + "\" · ch" + chapter + " → " + hits.Count + (result.Truncated ? "+" : "") + " hits";
            _vanillaRoot.ForeColor = hits.Count > 0 ? Theme.Orange : Theme.TextDim;
            foreach (var h in hits)
                _vanillaRoot.Nodes.Add(new TreeNode(h.Rel + ":" + h.Line) { Tag = new VanillaHitRef(h.Path, h.Line, h.Text), ToolTipText = h.Text });
            if (hits.Count == 0)
                _vanillaRoot.Nodes.Add(new TreeNode("(no matches; clear the filter box to restore the vanilla directory tree)") { ForeColor = Theme.TextDim });
            // Task 33: say it in the tree too. The status-bar message is easy to miss, and a list that simply stops at 800
            // reads as "these are all the matches" — the user then looks for a hit that was never listed.
            if (result.Truncated)
                _vanillaRoot.Nodes.Add(new TreeNode("(hit cap reached: more than " + hits.Count + " matches — refine the keyword to see the rest)") { ForeColor = Theme.TextDim });
            // Task 37: files that could not be read are a hole in the result, not a formatting detail.
            if (result.UnreadableFiles > 0)
                _vanillaRoot.Nodes.Add(new TreeNode("(" + result.UnreadableFiles + " vanilla file(s) could not be read; hits inside them are missing)") { ForeColor = Theme.TextDim });
            _vanillaRoot.Expand();
        }
        finally { _tree.EndUpdate(); }
        string unreadable = result.UnreadableFiles > 0 ? " (" + result.UnreadableFiles + " files unreadable)" : "";
        StatusChanged?.Invoke(hits.Count == 0
            ? "Vanilla code (ch" + chapter + ") has no \"" + keyword + "\"" + unreadable
            : "Vanilla code hits (ch" + chapter + "): " + hits.Count + (result.Truncated ? "+ (the hit cap was reached; refine the keyword to see the rest)" : "")
              + " hits (double-click to jump to that line; read-only)" + unreadable);
    }

    /// <summary>
    /// Task 44: background full-text search of the user's own scripts. Shares <see cref="_searchGen"/> and
    /// <see cref="_searching"/> with the vanilla search, so the two can never paint over each other.
    /// </summary>
    private void SearchProjectContent()
    {
        var kw = _filter.Text.Trim();
        if (kw.Length == 0) { StatusChanged?.Invoke("Type a keyword in the filter box first, then click \"Search scripts\""); return; }
        if (string.IsNullOrEmpty(_neutraledRoot) || !Directory.Exists(_neutraledRoot))
        {
            StatusChanged?.Invoke("Script search: the Neutraled directory was not found");
            return;
        }
        if (_searching) { StatusChanged?.Invoke("The previous search is still running…"); return; }

        _searching = true;
        StatusChanged?.Invoke("Searching live / mods scripts for \"" + kw + "\"…");
        var root = _neutraledRoot!;
        var kwLocal = kw;
        int gen = ++_searchGen;
        Task.Run(() => SearchProjectScripts(root, kwLocal, 800)).ContinueWith(t =>
        {
            var result = t.IsCompletedSuccessfully ? t.Result : new VanillaSearchResult(new List<VanillaHit>(), false, 0, t.Exception?.GetBaseException().Message ?? "the search task ended without a result");
            try { BeginInvoke(() => ShowProjectScriptResults(root, kwLocal, gen, result)); }
            catch { _searching = false; }
        });
    }

    /// <summary>Paints one script-search result at the top of the tree. The generation check drops a result whose tree was rebuilt meanwhile.</summary>
    private void ShowProjectScriptResults(string root, string keyword, int gen, VanillaSearchResult result)
    {
        if (gen != _searchGen) return;
        _searching = false;
        var hits = result.Hits;
        _tree.BeginUpdate();
        try
        {
            if (_scriptRoot != null) { _tree.Nodes.Remove(_scriptRoot); _scriptRoot = null; }
            var node = new TreeNode("") { ForeColor = Theme.Text };
            if (result.Error != null)
            {
                node.Text = "Script search \"" + keyword + "\" → search failed";
                node.ForeColor = Theme.Red;
                node.Nodes.Add(new TreeNode("(search failed: " + result.Error + ")") { ForeColor = Theme.Red });
                _tree.Nodes.Insert(0, node);
                _scriptRoot = node;
                node.Expand();
                StatusChanged?.Invoke("Script search failed (live + mods): " + result.Error);
                return;
            }
            // Name the scope: a hit list without "live + mods" reads as if it covered the vanilla tree too.
            node.Text = "Script search \"" + keyword + "\" (live + mods) → " + hits.Count + (result.Truncated ? "+" : "") + " hits";
            node.ForeColor = hits.Count > 0 ? Theme.Orange : Theme.TextDim;
            foreach (var h in hits)
                node.Nodes.Add(new TreeNode(h.Rel + ":" + h.Line) { Tag = new ScriptHitRef(h.Path, h.Line, h.Text), ToolTipText = h.Text });
            if (hits.Count == 0)
                node.Nodes.Add(new TreeNode("(no matches in Neutraled\\live or Neutraled\\mods)") { ForeColor = Theme.TextDim });
            if (result.Truncated)
                node.Nodes.Add(new TreeNode("(hit cap reached: more than " + hits.Count + " matches — refine the keyword to see the rest)") { ForeColor = Theme.TextDim });
            if (result.UnreadableFiles > 0)
                node.Nodes.Add(new TreeNode("(" + result.UnreadableFiles + " script(s) could not be read; hits inside them are missing)") { ForeColor = Theme.TextDim });
            _tree.Nodes.Insert(0, node);
            _scriptRoot = node;
            node.Expand();
        }
        finally { _tree.EndUpdate(); }
        string unreadable = result.UnreadableFiles > 0 ? " (" + result.UnreadableFiles + " files unreadable)" : "";
        StatusChanged?.Invoke(hits.Count == 0
            ? "No \"" + keyword + "\" in your scripts (live + mods)" + unreadable
            : "Script hits (live + mods): " + hits.Count + (result.Truncated ? "+ (the hit cap was reached; refine the keyword to see the rest)" : "")
              + " hits (double-click to open the script at that line; Ctrl+S saves it)" + unreadable);
    }

    // ------------------------------------------------------------------ Vanilla code export

    /// <summary>
    /// Fully decompiles the current data.win into a read-only text tree: calls its own mapedit dump-code subcommand (background process, UI stays responsive).
    /// Output = %APPDATA%\Neutraled\mapedit\vanilla\ch&lt;N&gt;\{objects,scripts,rooms,child,orphan} + index.tsv.
    /// dump-code resolves resource indices to names by default (for readability), reads data.win only, and never writes back.
    /// </summary>
    private void ExportVanillaCode()
    {
        if (string.IsNullOrEmpty(_dataPath)) { StatusChanged?.Invoke("Open a data.win first, then export its vanilla code"); return; }
        if (_vanillaDir == null) { StatusChanged?.Invoke("Cannot tell which chapter this is: the path must contain chapterN / ChapterN"); return; }
        if (_exporting) { StatusChanged?.Invoke("Vanilla code is being exported; wait for it to finish (see the status bar for progress)…"); return; }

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
            proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) PostStatus("Vanilla export " + e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) PostStatus("Vanilla export " + e.Data); };
            proc.Exited += (_, _) =>
            {
                int code = -1;
                try { code = proc.ExitCode; } catch { }
                _exporting = false;
                _exportProc = null;
                PostStatus(code == 0
                    ? "Vanilla code export finished: " + _vanillaDir + " (the \"Vanilla code (read-only)\" tree on the left is now browsable)"
                    : "Vanilla code export failed (exit " + code + "); see the previous error line in the status bar");
                if (code == 0)
                {
                    // The tree and its summary.txt were rewritten: the previous content verdict and the "already auto-checked" key no longer apply.
                    _contentVerdict = null;
                    _autoVerifiedFor = null;
                    try { BeginInvoke(() => { if (_filter.Text.Trim().Length > 0) ApplyFilter(); else ReloadTree(); }); } catch { }
                }
            };
            StatusChanged?.Invoke("Starting vanilla code export (background): " + _dataPath + " → " + _vanillaDir);
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            _exporting = false;
            _exportProc = null;
            StatusChanged?.Invoke("Export failed to start: " + ex.Message);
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
            case ScriptHitRef s:
                // Task 44: a hit in the user's own scripts must open writable; the vanilla branch above is read-only.
                OpenPath(s.Path, goToLine: s.Line);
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
                StatusChanged?.Invoke("Vanilla code (read-only): " + Path.GetFileName(f.Path) + " (double-click to open; Ctrl+S does not write to disk)  —  " + f.Path);
                break;
            case VanillaHitRef h:
                // Task 37: show the text captured by the search. If the file was edited after the search, this is what the
                // user is looking for, and a mismatch with the editor makes a stale hit obvious instead of misleading.
                // Task 37: the text goes right after the line number, because the status bar truncates its tail — the
                // search-time text is what tells a stale hit apart from the line the caret landed on.
                var hitText = string.IsNullOrEmpty(h.HitText) ? "" : "  [" + (h.HitText!.Length > 70 ? h.HitText.Substring(0, 70) + "…" : h.HitText) + "]";
                StatusChanged?.Invoke("Vanilla hit line " + h.Line + hitText + " (double-click to jump; read-only)  —  " + h.Path);
                break;
            case ScriptHitRef s:
                // Task 44: same shape as the vanilla hit line, but the file is writable (it is one of the user's scripts).
                var scriptHitText = string.IsNullOrEmpty(s.HitText) ? "" : "  [" + (s.HitText!.Length > 70 ? s.HitText.Substring(0, 70) + "…" : s.HitText) + "]";
                StatusChanged?.Invoke("Script hit line " + s.Line + scriptHitText + " (double-click to open; Ctrl+S saves to disk)  —  " + s.Path);
                break;
            case VanillaDirRef d:
                StatusChanged?.Invoke("Vanilla code directory (loaded when expanded): " + d.Path);
                break;
            case string path:
                StatusChanged?.Invoke("Selected script: " + Path.GetFileName(path) + " (double-click to open)  —  " + path);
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
        public VanillaHitRef(string path, int line, string? hitText = null) { Path = path; Line = line; HitText = hitText; }
        public string Path { get; }
        public int Line { get; }
        /// <summary>The line's text at search time. Task 37: the file may have changed since, so the jump target needs this to be recognizable.</summary>
        public string? HitText { get; }
    }

    /// <summary>One hit in the user's own scripts (live / mods). Unlike <see cref="VanillaHitRef"/> it opens writable.</summary>
    private sealed class ScriptHitRef
    {
        public ScriptHitRef(string path, int line, string? hitText = null) { Path = path; Line = line; HitText = hitText; }
        public string Path { get; }
        public int Line { get; }
        public string? HitText { get; }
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
        _fileText = null;
        _editor.ReadOnly = false;
        _editor.Text = "";
        // Task 36: drop the previous document's undo history explicitly. RichEdit usually clears it when Text is assigned,
        // but that is control behaviour, not a contract - a lone Ctrl+Z could otherwise restore the old file into this one.
        _editor.ClearUndoHistory();
        StatusChanged?.Invoke("New script (you will be asked where to save on Ctrl+S)");
        _editor.FocusEditor();
    }

    /// <summary>Self-test entry for the toolbar's New button (NewFile is private).</summary>
    internal void NewFileForTest() => NewFile();

    /// <summary>Self-test hooks for the search generation guard (task 37): switching the data.win must invalidate a running search.</summary>
    internal int SearchGenerationForTest => _searchGen;
    internal bool SearchingForTest => _searching;

    private void OpenFileDialog()
    {
        if (!ConfirmDiscard(ParentForm)) return;
        using var dlg = new OpenFileDialog
        {
            Title = "Open script",
            Filter = "Scripts (*.ntl;*.gml;*.json;*.txt;*.md)|*.ntl;*.gml;*.json;*.txt;*.md|All files (*.*)|*.*",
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
            // Task 29: remember the file's encoding/BOM/line ending (the editor only ever holds "\n" text),
            // so a later save can put the original shape back instead of silently rewriting it as UTF-8 + LF.
            var file = CodeFileText.Read(path);
            _editor.ReadOnly = readOnly;
            _editor.Text = file.Text;
            _editor.ClearUndoHistory();   // Task 36: a reopened file must not undo into the previous document's text
            _currentFile = readOnly ? null : path;
            _readOnlyPath = readOnly ? path : null;
            _fileText = readOnly ? null : file;
            // Task 37: a stored hit can point past the end of the file if the file changed after the search. Say so;
            // silently clamping to the last line makes an unrelated line look like the match.
            bool staleLine = goToLine > 0 && !_editor.GoToLine(goToLine);
            var opened = readOnly
                ? "Opened vanilla code (read-only, from data.win): " + Path.GetFileName(path) + $" ({file.Text.Length} chars)"
                : "Opened " + path + $" ({file.Text.Length} chars, {file.EncodingLabel}, {DescribeNewLine(file.NewLine)})";
            StatusChanged?.Invoke(staleLine
                ? opened + " — line " + goToLine + " no longer exists (the file is shorter now); jumped to the last line"
                : opened);
            _editor.FocusEditor();
        }
        catch (Exception ex)
        {
            MerDialog.Show(ParentForm, "Open failed:\n" + ex.Message, "Code workspace", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Saves to the given path; with an empty path, shows Save As. Returns whether it actually wrote. Vanilla code (read-only) is always refused.</summary>
    public bool Save(string? path)
    {
        if (_editor.ReadOnly)
        {
            StatusChanged?.Invoke("Vanilla code is read-only (from data.win): Ctrl+S did not write to disk and did not modify data.win");
            return false;
        }
        if (string.IsNullOrEmpty(path))
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Save script",
                Filter = "NTL scripts (*.ntl)|*.ntl|GML scripts (*.gml)|*.gml|JSON (*.json)|*.json|All files (*.*)|*.*",
                FileName = "script.ntl",
                InitialDirectory = Directory.Exists(Path.Combine(_neutraledRoot ?? "", "live"))
                    ? Path.Combine(_neutraledRoot!, "live")
                    : _neutraledRoot ?? AppContext.BaseDirectory,
            };
            if (dlg.ShowDialog(ParentForm) != DialogResult.OK) return false;
            path = dlg.FileName;
        }
        // Task 29: overwriting a file that someone else changed while it sat in the editor throws their work away.
        // Only same-path saves can compare against an opened identity (a new file has nothing to compare against).
        bool sameFile = _fileText != null && _currentFile != null && VanillaSource.SamePath(_currentFile, path);
        if (sameFile && _fileText!.IsModifiedOnDisk(out var changed))
        {
            var decision = DiskChangeDecisionForTest?.Invoke(path, changed) ?? MerDialog.Show(ParentForm,
                "The file changed on disk after it was opened:\n" + path + "\n(" + changed + ")\n\n"
                + "Yes = overwrite it with the editor content\n"
                + "No = reload it from disk (the editor's changes are discarded)\n"
                + "Cancel = keep editing and write nothing",
                "Code workspace", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (decision == DialogResult.No)
            {
                try
                {
                    var reloaded = CodeFileText.Read(path);
                    _editor.Text = reloaded.Text;
                    _editor.ClearUndoHistory();   // Task 36: the discarded edits must not be reachable with Ctrl+Z
                    _fileText = reloaded;
                    _currentFile = path;
                    StatusChanged?.Invoke("Reloaded " + path + " from disk (unsaved editor changes were discarded)");
                }
                catch (Exception ex)
                {
                    MerDialog.Show(ParentForm, "Reload failed:\n" + ex.Message, "Code workspace", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return false;
            }
            if (decision != DialogResult.Yes)
            {
                StatusChanged?.Invoke("Save cancelled: the file changed on disk (" + changed + ")");
                return false;
            }
        }

        try
        {
            // Task 29: keep the opened file's encoding/BOM/line ending; a brand-new script uses the repository style (UTF-8 without BOM, LF).
            if (sameFile) _fileText!.Write(path, _editor.Text);
            else File.WriteAllText(path, CodeFileText.NormalizeEditorText(_editor.Text), new UTF8Encoding(false));
            _currentFile = path;
            if (!sameFile) _fileText = TryReadText(path);
            _editor.Dirty = false;
            StatusChanged?.Invoke("Saved " + path
                + (_fileText != null ? " (" + _fileText.EncodingLabel + ", " + DescribeNewLine(_fileText.NewLine) + ")" : ""));
            return true;
        }
        catch (EncoderFallbackException ex)
        {
            // Task 38: the file's code page cannot store some character the user typed. Writing it anyway used to turn
            // the character into '?'; refusing keeps the disk copy intact and says why.
            var label = _fileText?.EncodingLabel ?? "UTF-8";
            var where = ex.CharUnknown != '\0' ? " (first offending character: U+" + ((int)ex.CharUnknown).ToString("X4") + ")"
                : ex.CharUnknownHigh != '\0' ? " (first offending character: U+" + ((int)ex.CharUnknownHigh).ToString("X4") + " U+" + ((int)ex.CharUnknownLow).ToString("X4") + ")"
                : "";
            StatusChanged?.Invoke("Save refused: " + label + " cannot store every character in the editor" + where);
            ShowSaveError("Save failed: this file's encoding (" + label + ") cannot store every character in the editor" + where + ".\n"
                + "The file on disk was left unchanged.\n\n"
                + "Use Save As to write the text as a UTF-8 .ntl file instead.");
            return false;
        }
        catch (Exception ex)
        {
            ShowSaveError("Save failed:\n" + ex.Message);
            return false;
        }
    }

    /// <summary>Task 38: the save-error box, injectable so the self-test never opens a modal dialog.</summary>
    internal Action<string>? SaveErrorForTest;

    private void ShowSaveError(string message)
    {
        if (SaveErrorForTest != null) { SaveErrorForTest(message); return; }
        MerDialog.Show(ParentForm, message, "Code workspace", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    /// <summary>Task 29: line-ending name for the status bar.</summary>
    private static string DescribeNewLine(string newLine) =>
        newLine == CodeFileText.CrLf ? "CRLF" : newLine == CodeFileText.Cr ? "CR" : "LF";

    /// <summary>Re-read after a write to pick up the on-disk identity; a read failure only costs the external-change check, never the save itself.</summary>
    private static CodeFileText? TryReadText(string path)
    {
        try { return CodeFileText.Read(path); } catch { return null; }
    }

    /// <summary>Asks once when there are unsaved changes. Returns false = user cancelled (the caller should abort).</summary>
    public bool ConfirmDiscard(IWin32Window? owner)
    {
        if (!_editor.Dirty) return true;
        // Task 36: the self-test cannot answer a modal dialog. The hook replaces the question only; the decision flow
        // (discard = clear the dirty flag, keep = do nothing) stays the same.
        if (DiscardDecisionForTest != null)
        {
            if (!DiscardDecisionForTest()) return false;
            _editor.Dirty = false;
            return true;
        }
        var r = MerDialog.Show(owner, "The current script has unsaved changes. Save them?", "Code workspace",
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
            StatusChanged?.Invoke("Hot reload unavailable: Neutraled directory not found");
            return;
        }
        try
        {
            var flag = Path.Combine(_neutraledRoot, "reload.flag");
            File.WriteAllText(flag, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), new UTF8Encoding(false));
            StatusChanged?.Invoke("Hot reload requested (wrote " + flag + ")");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke("Hot reload failed: " + ex.Message);
        }
    }

    private void OpenNeutraledDir()
    {
        var dir = _neutraledRoot ?? _gameRoot;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            StatusChanged?.Invoke("Directory does not exist");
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
            ? "No file open"
            : (_readOnlyPath != null ? "Vanilla · " : "") + Path.GetFileName(shown);
        _fileLabel.ForeColor = !_editor.ReadOnly && _editor.Dirty ? Theme.Orange : Theme.TextDim;
        _tips.SetToolTip(_fileLabel, _readOnlyPath != null
            ? "Vanilla code (read-only, from data.win): " + _readOnlyPath
            : _currentFile ?? "No script open yet");
    }
}
