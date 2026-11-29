using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Main window: room list, layer list, canvas, inspector and object palette.</summary>
public sealed class EditorForm : Form
{
    private EditorDocument? _doc;
    private FileKind _fileRole = FileKind.Other;
    private bool _warnedDeployed;
    private bool _syncingLists;

    private readonly CanvasPanel _canvas = new();
    private readonly ListBox _roomList = new();
    private readonly ListBox _layerList = new();
    private readonly ListBox _objList = new();
    private readonly ListBox _tileList = new();
    /// <summary>P1-9: operation feedback queue at the bottom of the canvas (the status bar has only one line, so batch results would be overwritten by the next message).</summary>
    private readonly FeedbackBar _feedbackBar = new();
    private FeedbackLogDialog? _feedbackLog;
    /// <summary>P1-13: preview of the current tile brush plus the 8 most recently used ones (in memory).</summary>
    private readonly BrushBar _brushBar = new();
    private readonly BrushHistory _brushHistory = new();
    /// <summary>Brush history thumbnail cache (keyed by <see cref="BrushHistory"/> keys); the control only borrows it and never takes ownership.</summary>
    private readonly BrushThumbCache _brushThumbs;
    /// <summary>P1-7: room list thumbnail cache (lazy rendering + equality by content hash + capacity eviction, see <see cref="RoomThumbCache"/>).</summary>
    private readonly RoomThumbCache _roomThumbs = new(RoomThumbSize);
    /// <summary>Maximum edge length of a room list thumbnail (row height is 36, leaving a margin).</summary>
    private const int RoomThumbSize = 32;
    private readonly TextBox _roomFilter = new();
    private readonly TextBox _objFilter = new();
    /// <summary>"This room only" toggle next to the object list: list only the objects actually used in the current room (on by default; 353 total objects are too hard to find).</summary>
    private readonly CheckBox _onlyRoomObjects = new();
    /// <summary>"Selected only" toggle in the property header row: when checked, room-wide properties are not shown while no entity/tile is selected.</summary>
    private readonly CheckBox _onlySelectedInfo = new();
    private readonly Panel _inspector = new();
    private readonly TableLayoutPanel _inspectorGrid = new();
    private readonly Label _statusLeft = new();
    /// <summary>Persistent status bar segment (P1-11): number of selected instances/tiles. Refreshed when the selection changes and never overwritten by action hints.</summary>
    private readonly Label _statusSel = new();
    private readonly Label _statusCoords = new();
    private readonly Label _statusZoom = new();
    private readonly Label _statusTool = new();
    /// <summary>Persistent status area: current room / size / instance count. Action hints are written to _statusLeft and never overwrite this line.</summary>
    private readonly Label _statusRoom = new();
    /// <summary>Full text of the status bar's left section (including the absolute paths of sidecar / mod / data.win): truncated in narrow windows, visible on hover.</summary>
    private readonly ToolTip _statusTip = new() { AutoPopDelay = 30000, InitialDelay = 350, ReshowDelay = 100 };
    private readonly Button _pickTileSourceBtn = new();
    private readonly Button _paletteBtn = new();
    private TilePaletteDialog? _palette;
    private ContextMenuStrip? _canvasMenu;
    /// <summary>Canvas right-click target snapshot: locked at the moment of the right click; selection changes while the menu is open do not affect it.</summary>
    private CanvasMenuTarget? _canvasMenuTarget;
    /// <summary>Target instance resolved when the menu opens (used for item enablement and titles); never falls back to _doc.Selection.</summary>
    private UndertaleRoom.GameObject? _menuTargetInstance;
    /// <summary>Battle config in the same directory as the current data.win (&lt;win&gt;.ntlbattle.json).</summary>
    private BattleProject? _battles;
    /// <summary>Baseline data.win for map/room diffs: for the vanilla baseline the original file itself is used; other targets use a snapshot taken when the file was opened (repeated saves accumulate diffs against the vanilla baseline).</summary>
    private string? _diffBaseWin;
    /// <summary>Most recently computed room diff (reused on save/generate to avoid re-reading data.win).</summary>
    private RoomDiffResult? _lastRoomDiff;
    /// <summary>Game data loaded from the diff baseline (the vanilla data.win at open time): the pre-generation "new room" validation compares against it—</summary>
    /// <remarks>the data being edited must not be used for the comparison: a newly added room already exists in memory, so the result is always "a room with that name already exists" = generation always fails.</remarks>
    private GameData? _baselineGame;
    /// <summary>Reason the most recent automatic mod generation failed (validation error details, etc.); used on export/generate to show the user the real cause.</summary>
    private string? _lastGenerateError;
    /// <summary>Vanilla code scanner for the current data.win (lazy decompilation, read-only).</summary>
    private VanillaCode? _vanilla;
    private readonly Dictionary<string, VanillaObjectInfo> _vanillaCache = new();
    /// <summary>Capability verdicts cached by object name (parent chain / interaction events / battle markers are all static object-level info, independent of coordinates).</summary>
    private readonly Dictionary<string, EntityCapability> _capabilityCache = new(StringComparer.Ordinal);
    /// <summary>Source description for a launch without arguments / by double-click (shown in the status bar).</summary>
    private string _startupNote = "";

    private readonly List<UndertaleGameObject> _objects = new();
    private readonly Dictionary<UndertaleGameObject, Bitmap?> _thumbs = new();
    private readonly List<RoomRow> _roomRows = new();
    /// <summary>_roomRows index of the last room actually opened (used to skip flow group header rows).</summary>
    private int _lastRoomIndex = -1;
    private readonly List<LayerRow> _layerRows = new();
    private int _pasteSerial;
    private readonly List<ObjectRow> _objRows = new();
    private readonly List<TileRow> _tileRows = new();

    private readonly List<Button> _toolButtons = new();
    private ToolStripMenuItem? _gridItem;
    private ToolStripMenuItem? _snapItem;
    private ToolStripMenuItem? _helperItem;
    private ToolStripMenuItem? _flowItem;
    private ToolStripMenuItem? _autoTileItem;
    /// <summary>P0-6b "Learn auto-stitch rules from selection…"; disabled when there is no non-empty native tile layer (synced in DropDownOpening).</summary>
    private ToolStripMenuItem? _learnAutoTileItem;
    /// <summary>Bulk show/hide by type in the View menu (P1-2): the checked state is derived from whether all layers of that type in the current room are visible.</summary>
    private ToolStripMenuItem? _miShowTileLayers;
    private ToolStripMenuItem? _miShowInstanceLayers;
    /// <summary>P2-2: entry points of the P2 batch for entity category filtering/coloring (two View menu items plus the category dropdown of the object list on the right).</summary>
    private ToolStripMenuItem? _miCategoryColors;
    private ToolStripMenuItem? _miCategoryOnly;
    private readonly ComboBox _objCategoryCombo = new();
    private ToolStripMenuItem? _autoGenItem;
    // Entity capability restrictions: shared references to the battle/dialogue/cutscene entries in the top bar menu and the property shortcut buttons.
    private ToolStripMenuItem? _miBattleEdit;
    private ToolStripMenuItem? _miDialogueEdit;
    private ToolStripMenuItem? _miCutsceneEdit;
    private Button? _quickBattleBtn;
    private Button? _quickDialogueBtn;
    private Button? _quickCutsceneBtn;
    private readonly ToolTip _entityTip = new() { AutoPopDelay = 20000, InitialDelay = 300, ReshowDelay = 100 };
    /// <summary>Startup/behavior settings (room flow sorting, auto-generate mod on save…).</summary>
    private readonly StartupSettings _settings = StartupSettings.Load();
    private Button? _undoBtn;
    private Button? _redoBtn;
    private Label? _zoomLabel;

    // ------------------------------------------------------- P1-3 / P1-4 / P1-8
    /// <summary>Persistent list for "File → Recent" (at most 8 entries; paths, see <see cref="RecentFiles.FilePath"/>).</summary>
    private RecentFiles _recent = new();
    private ToolStripMenuItem? _miRecent;
    /// <summary>Undo/redo items of the Edit menu: labels name the concrete action ("Undo Move 3 instances"); refreshed when the menu opens.</summary>
    private ToolStripMenuItem? _miUndo;
    private ToolStripMenuItem? _miRedo;
    /// <summary>Main menu: refreshes all shortcut labels on the menu once after the keymap dialog is saved (P0-5/P1-5).</summary>
    private MenuStrip? _mainMenu;
    /// <summary>Window border/state/rect saved before F11 enters fullscreen and restored as-is on exit (fullscreen must not lose the window position and size).</summary>
    private FormBorderStyle _preFullscreenBorder = FormBorderStyle.Sizable;
    private FormWindowState _preFullscreenState = FormWindowState.Normal;
    private Rectangle _preFullscreenBounds;
    private bool _isFullscreen;

    // ------------------------------------------------------- Code workspace (F8)
    /// <summary>"Code" section (the live script editor from the original studio, merged in). Lazy loading: the disk is scanned only when first switched to.</summary>
    private readonly CodeWorkspace _codeWorkspace = new() { Visible = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
    /// <summary>Center area: canvas host (map view). Shown mutually exclusively with <see cref="_codeWorkspace"/>.</summary>
    private Panel? _canvasHost;
    /// <summary>"Map | Code" switcher buttons at the top of the center area.</summary>
    private Button? _viewMapBtn;
    private Button? _viewCodeBtn;
    /// <summary>"Code workspace" check item in the View menu.</summary>
    private ToolStripMenuItem? _miCodeWorkspace;

    // ------------------------------------------------------- P1-6 / P2-7
    /// <summary>Room list drag reordering: row index and screen point at left-button-down (the drag really starts only after the system drag threshold).</summary>
    private int _roomDragIndex = -1;
    private Point _roomDragStart;
    /// <summary>Cache of the room reference scan results (by-name references + relative jumps; used for delete/reorder hints). Cleared when switching files or reloading.</summary>
    private RoomReferenceScan? _roomRefScan;

    private static readonly Font RowFont = Theme.UI(8.5f);
    private static readonly Font RowFontSmall = Theme.UI(8f);
    private static readonly Font RowMono = Theme.Mono(8f);
    private static readonly Font SectionFont = Theme.UI(8f, FontStyle.Bold);

    private sealed class RoomRow
    {
        public UndertaleRoom Room = null!;
        public string Name = "";
        public string SizeText = "";
        /// <summary>Group header row in flow sorting (not a room; selecting it does not switch rooms).</summary>
        public bool IsHeader;
        /// <summary>Side-branch indent level (0 = main line, 1 = side branch).</summary>
        public int Depth;
        /// <summary>Flow number (main line 1..N; a side branch follows the main-line room before it).</summary>
        public int Order;
        /// <summary>Corner badges such as "side branch" / "group" / "removed".</summary>
        public string Tag = "";
        /// <summary>Removed from RoomOrder (the player flow order); in baseline editing this expresses "delete room" and is saved into the mod's removeFromOrder.</summary>
        public bool RemovedFromOrder;
        public override string ToString() => Name;
    }

    private sealed class LayerRow
    {
        public UndertaleRoom.Layer Layer = null!;
        public string Name = "";
        public string Detail = "";
        public override string ToString() => Name;
    }

    private sealed class ObjectRow
    {
        public UndertaleGameObject Obj = null!;
        public string Name = "";
        public string Sprite = "";
        /// <summary>Non-empty = this object is not placed statically in this room but created at runtime by a script (content = creator · condition).</summary>
        public string Dynamic = "";
        public override string ToString() => Name;
    }

    private sealed class TileRow
    {
        public UndertaleRoom.Tile Tile = null!;
        public string Name = "";
        public string Detail = "";
        public Bitmap? Thumb;
        public override string ToString() => Name;
    }

    public EditorForm(string? initialPath)
    {
        _brushThumbs = new BrushThumbCache(MakeBrushThumb);
        Text = "Neutraled 地图编辑器";
        Size = new Size(1520, 940);
        MinimumSize = new Size(1080, 660);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg0;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;
        DoubleBuffered = true;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Bg0 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        Controls.Add(root);

        root.Controls.Add(BuildMenu(), 0, 0);
        root.Controls.Add(BuildToolbar(), 0, 1);

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Bg0, Margin = new Padding(0) };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 344));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.Controls.Add(BuildLeftPanel(), 0, 0);
        content.Controls.Add(BuildCenterArea(), 1, 0);
        content.Controls.Add(BuildRightPanel(), 2, 0);
        root.Controls.Add(content, 0, 2);
        root.Controls.Add(BuildStatusBar(), 0, 3);

        _canvas.CursorMoved += w => _statusCoords.Text = $"x {(int)MathF.Round(w.X)}   y {(int)MathF.Round(w.Y)}";
        _canvas.ZoomChanged += () =>
        {
            if (_zoomLabel != null) _zoomLabel.Text = $"{_canvas.Zoom * 100:0}%";
            _statusZoom.Text = $"{_canvas.Zoom * 100:0}%";
        };
        _canvas.Edited += () => { RebuildLayers(); RebuildInspector(); UpdateTitle(); UpdateUndoState(); };
        // P1-13: whichever entry point changes the brush (tile list / palette / Alt- or middle-click eyedropper) records it in the history and refreshes the preview.
        _canvas.BrushChanged += () => RememberCurrentBrush();
        // Canvas hints go to both the status bar and the bottom feedback queue: batch results (e.g. auto-stitch fixed N cells) are not overwritten by the next message.
        _canvas.Hint += msg =>
        {
            _statusLeft.Text = msg;
            _statusTip.SetToolTip(_statusLeft, msg);
            PushFeedback(msg);
        };
        _canvas.ContextRequested += (inst, screen) =>
        {
            // Lock the target before showing the menu: the menu is the same reused object, so selection/room changes while it is open must not rewrite "who was right-clicked".
            _canvasMenuTarget = CanvasMenuTarget.Capture(_doc, inst);
            _canvasMenu ??= BuildCanvasContextMenu();
            // The trigger already fires after the right button is released (CanvasPanel._menuPending), so Show can be called synchronously here.
            _canvasMenu.Show(_canvas, _canvas.PointToClient(screen));
        };

        WireFileDrop(this);
        FormClosing += OnEditorFormClosing;

        UpdateToolStatus();
        // P1-3: if the recent list fails to load from disk, treat it as empty (RecentFiles.Load swallows the exception); never block startup.
        _recent = RecentFiles.Load(RecentFiles.FilePath(FindGameRoot()));
        RebuildRecentMenu();
        if (!string.IsNullOrEmpty(initialPath)) OpenPath(initialPath!, false);
    }

    // ------------------------------------------------------------------ menu

    private MenuStrip BuildMenu()
    {
        var ms = new MenuStrip
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Bg1,
            ForeColor = Theme.Text,
            Renderer = Theme.CreateRenderer(),
            GripStyle = ToolStripGripStyle.Hidden,
            Padding = new Padding(6, 2, 0, 2),
            Font = Theme.UI(9f),
            Margin = new Padding(0),
        };
        // P1-12: one-line descriptions of menu items are shown via ToolTipText (MenuHelp.Apply adds them uniformly at the end).
        ms.ShowItemToolTips = true;
        var file = TopMenu("文件(&F)");
        var openItem = Theme.Item("打开 data.win…", (s, e) => OpenDialog());
        MenuShortcuts.Apply(openItem, EditorCommand.Open);
        file.DropDownItems.Add(openItem);
        file.DropDownItems.Add(BuildChapterMenu());
        file.DropDownItems.Add(BuildDefaultChapterMenu());
        // P1-3: recent files. Entries are rebuilt from the on-disk list in DropDownOpening, so external file changes show up immediately.
        _miRecent = Theme.Item("最近打开");
        _miRecent.ToolTipText = "最近成功打开的 data.win（最多 8 条）。列表存在 <游戏根>\\Neutraled\\editor\\recent.json；" +
                                "条目打不开时会自动从列表移除并在状态栏说明，不弹窗。";
        _miRecent.DropDownOpening += (s, e) => RebuildRecentMenu();
        file.DropDownItems.Add(_miRecent);
        file.DropDownItems.Add(new ToolStripSeparator());
        var saveItem = Theme.Item("保存", (s, e) => Save(false));
        MenuShortcuts.Apply(saveItem, EditorCommand.Save);
        file.DropDownItems.Add(saveItem);
        var saveAsItem = Theme.Item("另存为…", (s, e) => Save(true));
        MenuShortcuts.Apply(saveAsItem, EditorCommand.SaveAs);
        file.DropDownItems.Add(saveAsItem);
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Theme.Item("重新载入", (s, e) => { if (_doc != null) OpenPath(_doc.FilePath, true); }));
        file.DropDownItems.Add(Theme.Item("退出", (s, e) => Close()));

        var edit = TopMenu("编辑(&E)");
        _miUndo = Theme.Item("撤销", (s, e) => DoUndo());
        MenuShortcuts.Apply(_miUndo, EditorCommand.Undo);
        // The label changes with the most recent step ("Undo Place 12 tiles"), so the description is hard-coded here instead of in the MenuHelp table.
        _miUndo.ToolTipText = "撤销最近一步编辑（会恢复图层显隐、坐标、图块与选择）。文字里带的是这一步做了什么、影响多少个。";
        edit.DropDownItems.Add(_miUndo);
        _miRedo = Theme.Item("重做", (s, e) => DoRedo());
        MenuShortcuts.Apply(_miRedo, EditorCommand.Redo);
        _miRedo.ToolTipText = "重做刚撤销的一步；做新的编辑后重做记录会被清空。";
        edit.DropDownItems.Add(_miRedo);
        // Refreshes the label when the menu opens ("Undo Place 12 tiles"); otherwise enabled is managed by UpdateUndoState.
        edit.DropDownOpening += (s, e) => UpdateUndoState();
        edit.DropDownItems.Add(new ToolStripSeparator());
        var delItem = Theme.Item("删除选中", (s, e) => DeleteSelection());
        MenuShortcuts.Apply(delItem, EditorCommand.Delete);
        edit.DropDownItems.Add(delItem);
        var selectAllItem = Theme.Item("全选实例", (s, e) => SelectAllInstances());
        MenuShortcuts.Apply(selectAllItem, EditorCommand.SelectAll);
        edit.DropDownItems.Add(selectAllItem);
        var invertItem = Theme.Item("反选实例", (s, e) => InvertSelection());
        MenuShortcuts.Apply(invertItem, EditorCommand.InvertSelection);
        edit.DropDownItems.Add(invertItem);
        var deselectItem = Theme.Item("取消选择", (s, e) => { _doc?.ClearSelection(); UpdateSelectionStatus(); UpdateStatus(); });
        MenuShortcuts.Apply(deselectItem, EditorCommand.ClearSelection);
        deselectItem.ToolTipText = "清空当前选择（实例与瓦片）。默认快捷键 Ctrl+Shift+A；Esc 也能用。";
        edit.DropDownItems.Add(deselectItem);
        edit.DropDownItems.Add(new ToolStripSeparator());
        var cutItem = Theme.Item("剪切", (s, e) => CutSelection());
        MenuShortcuts.Apply(cutItem, EditorCommand.Cut);
        edit.DropDownItems.Add(cutItem);
        var copyItem = Theme.Item("复制", (s, e) => CopySelection());
        MenuShortcuts.Apply(copyItem, EditorCommand.Copy);
        edit.DropDownItems.Add(copyItem);
        var pasteItem = Theme.Item("粘贴", (s, e) => PasteClipboard());
        MenuShortcuts.Apply(pasteItem, EditorCommand.Paste);
        edit.DropDownItems.Add(pasteItem);
        var duplicateItem = Theme.Item("再制", (s, e) => DuplicateSelection());
        MenuShortcuts.Apply(duplicateItem, EditorCommand.Duplicate);
        edit.DropDownItems.Add(duplicateItem);
        edit.DropDownItems.Add(new ToolStripSeparator());
        edit.DropDownItems.Add(Theme.Item("编辑本房间原版对话（文本覆盖）…", (s, e) => EditVanillaDialogue(), Keys.Control | Keys.Shift | Keys.E));
        // Reverse entry point: get from "this line of dialogue in the game" back to the entity (the dialogue editor goes room→entity, this goes line→entity).
        var dialogueSearchItem = Theme.Item("按台词搜索实体（原版对话反查）…", (s, e) => SearchVanillaDialogue());
        dialogueSearchItem.ToolTipText = "输入游戏里看到的台词，反查出它出自哪个对象/事件/行，再跳到那个房间的实体上编辑。";
        MenuShortcuts.Apply(dialogueSearchItem, EditorCommand.DialogueSearch);
        edit.DropDownItems.Add(dialogueSearchItem);
        // Forward entry point: read through "a stretch of story", viewing consecutive lines as a card flow (switch across objects with the dropdown at the top left).
        var storyScriptItem = Theme.Item("按剧本查看对话流（跨对象）…", (s, e) => ShowStoryScript());
        storyScriptItem.ToolTipText = "把本房间各对象事件里的命令流（c_speaker / c_msgsetloc / c_walk…）按代码顺序展开成卡片：带头像、可直接通读一段剧情，双击卡片回到对话编辑器。";
        MenuShortcuts.Apply(storyScriptItem, EditorCommand.StoryView);
        edit.DropDownItems.Add(storyScriptItem);
        edit.DropDownItems.Add(new ToolStripSeparator());
        // P0-5: visible entry for configurable key bindings. No default shortcut (otherwise "Settings" itself would take a letter).
        edit.DropDownItems.Add(Theme.Item("快捷键设置…", (s, e) => ShowKeymapDialog()));
        edit.DropDownItems.Add(Theme.Item("撤销上限…", (s, e) => ShowUndoLimitDialog()));

        var room = TopMenu("房间(&R)");
        // P0-5: Ctrl+F has always worked but had no menu entry; added here (clicking moves focus to the room filter box on the left).
        var findRoomItem = Theme.Item("查找房间（聚焦筛选框）…", (s, e) => FocusRoomFilter());
        findRoomItem.ToolTipText = "把焦点移到左侧房间列表上方的筛选框：输入关键字即时过滤房间，Esc 取消选择。";
        MenuShortcuts.Apply(findRoomItem, EditorCommand.Find);
        room.DropDownItems.Add(findRoomItem);
        room.DropDownItems.Add(new ToolStripSeparator());
        var newRoomItem = Theme.Item("新建房间（复制当前）…", (s, e) => NewRoomDialog(true));
        MenuShortcuts.Apply(newRoomItem, EditorCommand.NewRoom);
        room.DropDownItems.Add(newRoomItem);
        var newBlankRoomItem = Theme.Item("新建空白房间…", (s, e) => NewRoomDialog(false));
        MenuShortcuts.Apply(newBlankRoomItem, EditorCommand.NewRoomBlank);
        room.DropDownItems.Add(newBlankRoomItem);
        var duplicateRoomItem = Theme.Item("复制当前房间", (s, e) => DuplicateRoomQuick());
        MenuShortcuts.Apply(duplicateRoomItem, EditorCommand.DuplicateRoom);
        room.DropDownItems.Add(duplicateRoomItem);
        room.DropDownItems.Add(new ToolStripSeparator());
        var renameRoomItem = Theme.Item("重命名房间…", (s, e) => RenameRoomDialog());
        MenuShortcuts.Apply(renameRoomItem, EditorCommand.RenameRoom);
        room.DropDownItems.Add(renameRoomItem);
        var deleteRoomItem = Theme.Item("删除房间", (s, e) => DeleteRoomAction());
        MenuShortcuts.Apply(deleteRoomItem, EditorCommand.DeleteRoom);
        room.DropDownItems.Add(deleteRoomItem);
        room.DropDownItems.Add(Theme.Item("恢复房间到流程顺序", (s, e) => RestoreRoomOrderAction()));
        var sortRooms = Theme.Item("按名称排序房间", (s, e) => SortRoomsByNameAction());
        sortRooms.ToolTipText = "按 data.win 里的房间资源名重排 ROOM 表（可 Ctrl+Z 撤销）。安全网：" +
                                "room_goto(索引) 之类按序号引用的代码会受影响。";
        room.DropDownItems.Add(sortRooms);
        var exportSelected = Theme.Item("导出选中房间图片…", (s, e) => ExportSelectedRooms());
        exportSelected.ToolTipText = "把房间列表里选中的房间各导出一张 1× 干净 PNG（不含网格/辅助）；重名自动加 -2/-3。";
        room.DropDownItems.Add(exportSelected);
        var exportOne = Theme.Item("导出房间图片…", (s, e) => ExportRoomImage());
        exportOne.ToolTipText = "把当前房间导出为 1× 干净 PNG；可在对话框里勾选包含网格/辅助标记。";
        room.DropDownItems.Add(exportOne);
        var bulkReplace = Theme.Item("批量替换图块 / 实例…", (s, e) => ShowBulkReplaceDialog());
        bulkReplace.ToolTipText = "把同一种 tile id 或同一个对象批量换成另一个：当前房间一条撤销；全章节会先写 data.win.bak，不可撤销。";
        room.DropDownItems.Add(bulkReplace);
        var chapterStats = Theme.Item("章节统计与质检…", (s, e) => ShowChapterStats());
        chapterStats.ToolTipText = "列出整章每个房间的规模、实例分类分布与可疑数据（空房间、空图层、实例跑出房间、重名…）。" +
                                   "只读，不修改任何数据；双击某行跳到那个房间。";
        room.DropDownItems.Add(chapterStats);
        room.DropDownItems.Add(new ToolStripSeparator());
        var layerMenu = Theme.Item("图层");
        var addInstanceLayerItem = Theme.Item("新建实例层", (s, e) => AddLayerAction(false));
        MenuShortcuts.Apply(addInstanceLayerItem, EditorCommand.AddInstanceLayer);
        layerMenu.DropDownItems.Add(addInstanceLayerItem);
        var addTileLayerItem = Theme.Item("新建瓦片层", (s, e) => AddLayerAction(true));
        MenuShortcuts.Apply(addTileLayerItem, EditorCommand.AddTileLayer);
        layerMenu.DropDownItems.Add(addTileLayerItem);
        layerMenu.DropDownItems.Add(new ToolStripSeparator());
        var renameLayerItem = Theme.Item("重命名图层…", (s, e) => RenameLayerDialog());
        MenuShortcuts.Apply(renameLayerItem, EditorCommand.RenameLayer);
        layerMenu.DropDownItems.Add(renameLayerItem);
        var moveLayerUpItem = Theme.Item("上移图层", (s, e) => MoveLayerAction(-1));
        MenuShortcuts.Apply(moveLayerUpItem, EditorCommand.MoveLayerUp);
        layerMenu.DropDownItems.Add(moveLayerUpItem);
        var moveLayerDownItem = Theme.Item("下移图层", (s, e) => MoveLayerAction(1));
        MenuShortcuts.Apply(moveLayerDownItem, EditorCommand.MoveLayerDown);
        layerMenu.DropDownItems.Add(moveLayerDownItem);
        layerMenu.DropDownItems.Add(new ToolStripSeparator());
        layerMenu.DropDownItems.Add(Theme.Item("删除图层", (s, e) => DeleteLayerAction()));
        room.DropDownItems.Add(layerMenu);

        var view = TopMenu("视图(&V)");
        var fitItem = Theme.Item("适应窗口", (s, e) => _canvas.FitToView());
        MenuShortcuts.Apply(fitItem, EditorCommand.ZoomFit);
        view.DropDownItems.Add(fitItem);
        var zoomActualItem = Theme.Item("实际大小", (s, e) => _canvas.SetZoom(1f));
        MenuShortcuts.Apply(zoomActualItem, EditorCommand.ZoomActual);
        view.DropDownItems.Add(zoomActualItem);
        var zoomInItem = Theme.Item("放大", (s, e) => _canvas.ZoomBy(1.25f));
        MenuShortcuts.Apply(zoomInItem, EditorCommand.ZoomIn);
        view.DropDownItems.Add(zoomInItem);
        var zoomOutItem = Theme.Item("缩小", (s, e) => _canvas.ZoomBy(0.8f));
        MenuShortcuts.Apply(zoomOutItem, EditorCommand.ZoomOut);
        view.DropDownItems.Add(zoomOutItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        _gridItem = Theme.Item("显示网格", (s, e) => { if (_gridItem != null) _canvas.ShowGrid = _gridItem.Checked; UpdateToolStatus(); });
        _gridItem.Checked = true;
        MenuShortcuts.Apply(_gridItem, EditorCommand.ToggleGrid);
        view.DropDownItems.Add(_gridItem);
        _snapItem = Theme.Item("吸附网格", (s, e) => { if (_snapItem != null) _canvas.SnapGrid = _snapItem.Checked; UpdateToolStatus(); });
        view.DropDownItems.Add(_snapItem);
        _helperItem = Theme.Item("显示辅助对象", (s, e) => { if (_helperItem != null) _canvas.ShowHelpers = _helperItem.Checked; UpdateToolStatus(); });
        _helperItem.Checked = true;
        MenuShortcuts.Apply(_helperItem, EditorCommand.ToggleHelpers);
        view.DropDownItems.Add(_helperItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P0-6a tile auto-stitch: **off by default**. An empty rule table would do nothing anyway, but the player may have saved rules earlier,
        // so the map must not change without an explicit enable (docs/MER_Loenn_GAP.md §4.4).
        _autoTileItem = Theme.Item("自动拼接（落笔后按规则补邻域空格）", (s, e) =>
        {
            if (_autoTileItem == null) return;
            _canvas.AutoTileEnabled = _autoTileItem.Checked;
            UpdateToolStatus();
        });
        _autoTileItem.CheckOnClick = true;
        _autoTileItem.Checked = false;
        _autoTileItem.ToolTipText = "打开后：瓦片工具落笔（含拖动连续绘制）会把 8 邻域里仍是空格的格子补成规则要求的图块。" +
                                    "规则在「瓦片调色板 → 设为拼接块…」里配；默认关闭，也不会覆盖任何已有图块。";
        view.DropDownItems.Add(_autoTileItem);
        // P0-6b: infer adjacency rules from the layout of the current room. This is the opposite direction of the toggle above: the toggle "uses" rules, this "learns" rules.
        _learnAutoTileItem = Theme.Item("从选区学习自动拼接规则…", (s, e) => LearnAutoTileFromSelection());
        _learnAutoTileItem.ToolTipText = "用当前房间的原生瓦片布局反推邻接规则：选中一块区域（不选 = 整层），只把出现频率达到阈值的邻接关系写成约束。";
        view.DropDownItems.Add(_learnAutoTileItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P1-2 bulk show/hide by type: the two items do not affect each other (each touches only layers of its own type) and do not change the lock state of P1-1.
        // Checked is derived from "are all layers of that type visible" and recomputed in DropDownOpening; one click toggles between "show all / hide all".
        _miShowTileLayers = Theme.Item("显示全部图块层", (s, e) => ToggleLayerGroupVisibility(true));
        _miShowTileLayers.ToolTipText = "勾选 = 当前房间所有图块层都可见。点击在「全部显示 / 全部隐藏」之间切换（只影响图块层，不锁层）。";
        view.DropDownItems.Add(_miShowTileLayers);
        _miShowInstanceLayers = Theme.Item("显示全部实例层", (s, e) => ToggleLayerGroupVisibility(false));
        _miShowInstanceLayers.ToolTipText = "勾选 = 当前房间所有实例层都可见。点击在「全部显示 / 全部隐藏」之间切换（只影响实例层，不锁层）。";
        view.DropDownItems.Add(_miShowInstanceLayers);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P2-2 entity categories: coloring is a pure canvas overlay (only outlines and badges are drawn); only "show selected category only" affects rendering and picking.
        // Exported PNGs / room thumbnails never carry category colors, so neither item goes into data.win or affects saving.
        _miCategoryColors = Theme.Item("按分类给实体上色（画布）", (s, e) => ToggleCategoryColors());
        _miCategoryColors.CheckOnClick = true;
        _miCategoryColors.ToolTipText = "按 Collision / Battle / Dialogue / Cutscene / Trigger / Gimmick / Decor / Other 八类给画布上的实体描边并加左上角色块。" +
                                        "只画在包围盒外侧，不填充、不盖住精灵；导出图片与房间缩略图不带这个上色。";
        view.DropDownItems.Add(_miCategoryColors);
        _miCategoryOnly = Theme.Item("只显示所选分类（其它分类不绘制）", (s, e) => ToggleCategoryOnly());
        _miCategoryOnly.CheckOnClick = true;
        _miCategoryOnly.ToolTipText = "让画布只渲染右侧对象列表「分类」下拉里选中的那一类实体：其它分类的实例直接不绘制，拾取与框选也只看这一类。" +
                                      "下拉是「全部分类」时点它只会提示、不生效；导出图片不受影响（始终导出完整房间）。";
        view.DropDownItems.Add(_miCategoryOnly);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P1-1 lock all layers: lock/unlock every layer of the current room at once. Locking is only editor session state (not part of undo, not written to data.win),
        // but a missed lock is far more dangerous than a missed unlock, so both items are always enabled and "Unlock all layers" is always clickable.
        var lockAllItem = Theme.Item("锁定全部图层", (s, e) => SetAllLayersLocked(true));
        lockAllItem.ToolTipText = "把当前房间所有图层都设为锁定：画布上不再响应选择 / 拖动 / 擦除 / 放置。不写 data.win，也不进撤销。";
        view.DropDownItems.Add(lockAllItem);
        var unlockAllItem = Theme.Item("解锁全部图层", (s, e) => SetAllLayersLocked(false));
        unlockAllItem.ToolTipText = "解除当前房间所有图层的锁定（锁定时被摘掉的选中不会自动恢复）。";
        view.DropDownItems.Add(unlockAllItem);
        view.DropDownOpening += (s, e) =>
        {
            SyncLayerVisibilityMenu();
            SyncLearnAutoTileItem();
        };
        view.DropDownItems.Add(new ToolStripSeparator());
        var rerenderItem = Theme.Item("重新渲染", (s, e) => _canvas.RefreshRoom());
        MenuShortcuts.Apply(rerenderItem, EditorCommand.RefreshRender);
        view.DropDownItems.Add(rerenderItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        _flowItem = Theme.Item("房间按剧情流程排序", (s, e) => ToggleFlowSort());
        _flowItem.Checked = _settings.SortRoomsByFlow;
        view.DropDownItems.Add(_flowItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        var resourceItem = Theme.Item("资源浏览器（只读）…", (s, e) => ShowResourceBrowser());
        MenuShortcuts.Apply(resourceItem, EditorCommand.ResourceBrowser);
        view.DropDownItems.Add(resourceItem);
        // Code workspace: merges live script editing (the original studio) into the editor, toggled mutually exclusively with the map view.
        _miCodeWorkspace = Theme.Item("代码工作区（live 脚本）", (s, e) => ToggleCodeWorkspace());
        _miCodeWorkspace.ToolTipText = "左侧文件树（live / mods / docs）+ 语法着色编辑器 + dr-api.log 尾部日志；" +
                                       "Ctrl+S 保存脚本（不写 data.win）、Ctrl+Space 补全、改完 live 脚本按「热重载」交给游戏。";
        MenuShortcuts.Apply(_miCodeWorkspace, EditorCommand.CodeWorkspace);
        view.DropDownItems.Add(_miCodeWorkspace);
        view.DropDownItems.Add(new ToolStripSeparator());
        var fullscreenItem = Theme.Item("全屏", (s, e) => ToggleFullscreenMode());
        fullscreenItem.ToolTipText = "隐藏边框并最大化；再按一次（或再点一次）恢复原来的窗口位置与大小。Esc 不参与进退全屏。";
        MenuShortcuts.Apply(fullscreenItem, EditorCommand.ToggleFullscreen);
        view.DropDownItems.Add(fullscreenItem);

        var battleMenu = TopMenu("战斗(&B)");
        _miBattleEdit = Theme.Item("编辑选中实体的战斗…", (s, e) => EditSelectedBattle(), Keys.Control | Keys.B);
        battleMenu.DropDownItems.Add(_miBattleEdit);
        _miDialogueEdit = Theme.Item("编辑选中实体的对话…", (s, e) => EditSelectedDialogue(), Keys.Control | Keys.Shift | Keys.B);
        battleMenu.DropDownItems.Add(_miDialogueEdit);
        _miCutsceneEdit = Theme.Item("编辑选中实体的剧情…", (s, e) => EditSelectedCutscene(), Keys.Control | Keys.Shift | Keys.K);
        battleMenu.DropDownItems.Add(_miCutsceneEdit);
        battleMenu.DropDownItems.Add(Theme.Item("编辑本房间原版对话…", (s, e) => EditVanillaDialogue(), Keys.Control | Keys.Shift | Keys.E));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        battleMenu.DropDownItems.Add(Theme.Item("全部战斗…", (s, e) => ShowBattleList()));
        battleMenu.DropDownItems.Add(Theme.Item("全部对话…", (s, e) => ShowDialogueList()));
        battleMenu.DropDownItems.Add(Theme.Item("全部剧情…", (s, e) => ShowCutsceneList()));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        battleMenu.DropDownItems.Add(Theme.Item("Mod 设置项…", (s, e) => EditSettings()));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        _autoGenItem = Theme.Item("保存时自动生成 Mod", (s, e) => ToggleAutoGenerate());
        _autoGenItem.Checked = _settings.AutoGenerateMod;
        battleMenu.DropDownItems.Add(_autoGenItem);
        battleMenu.DropDownItems.Add(Theme.Item("立即重新生成 Mod…", (s, e) => GenerateBattleMod()));
        battleMenu.DropDownItems.Add(Theme.Item("mods 清单（mods.json）…", (s, e) => ShowModsManifest()));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        battleMenu.DropDownItems.Add(Theme.Item("保存战斗配置（仅写 sidecar）", (s, e) => SaveBattles(true)));
        battleMenu.DropDownItems.Add(Theme.Item("导出 .ntlmod…", (s, e) => ExportNtlmod()));
        battleMenu.DropDownItems.Add(Theme.Item("安装 .ntlmod 到 mods/…", (s, e) => InstallNtlmodFromFile()));
        battleMenu.DropDownOpening += (s, e) => UpdateEntityEntryStates();

        var help = TopMenu("帮助(&H)");
        help.DropDownItems.Add(Theme.Item("快捷键…", (s, e) => ShowHelp()));
        help.DropDownItems.Add(Theme.Item("关于", (s, e) => MessageBox.Show(this,
            "Neutraled 地图编辑器\n\n仿 Loenn 的 DELTARUNE 房间编辑器：读取 data.win，编辑房间实例、图块与图层，整包写回。\n\n基于 UndertaleModTool 的 UndertaleModLib。",
            "关于", MessageBoxButtons.OK, MessageBoxIcon.Information)));

        ms.Items.Add(file);
        ms.Items.Add(edit);
        ms.Items.Add(room);
        ms.Items.Add(battleMenu);
        ms.Items.Add(view);
        ms.Items.Add(help);
        // P1-12: add a one-line "what it does / when to use it" to menu items that have no description yet; existing ToolTipText is not overwritten.
        MenuHelp.Apply(ms.Items);
        // P0-5/P1-5: shortcut labels on the menu must come from the keymap table. Recomputed on every dropdown open —
        // after the user rebinds keys in "Key Bindings…", the menu already shows the new keys instead of stale text.
        _mainMenu = ms;
        AttachShortcutRefresh(ms.Items);
        MenuShortcuts.RefreshAll(ms.Items);
        return ms;
    }

    /// <summary>Hooks "refresh shortcut labels on open" onto every dropdown menu.</summary>
    private static void AttachShortcutRefresh(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            if (item is not ToolStripMenuItem menu) continue;
            menu.DropDownOpening += (s, e) => MenuShortcuts.RefreshAll(menu.DropDownItems);
            AttachShortcutRefresh(menu.DropDownItems);
        }
    }

    private ToolStripMenuItem TopMenu(string text)
    {
        var item = Theme.Item(text);
        item.ForeColor = Theme.Text;
        return item;
    }

    private ToolStripMenuItem BuildChapterMenu()
    {
        var root = Theme.Item("打开游戏章节");
        var gameRoot = FindGameRoot();
        var live = Theme.Item("游戏文件（可保存）");
        var baseline = Theme.Item("原版基线（只读）");
        for (int ch = 1; ch <= 5; ch++)
        {
            if (gameRoot != null)
            {
                string d = Path.Combine(gameRoot, $"chapter{ch}_windows", "data.win");
                if (File.Exists(d))
                {
                    var liveItem = Theme.Item($"Chapter {ch}", (s, e) => OpenPath(d, false));
                    liveItem.ToolTipText = $"打开 Chapter {ch} 的 data.win（可保存）。";
                    live.DropDownItems.Add(liveItem);
                }
                string b = Path.Combine(gameRoot, "backup", $"chapter{ch}_windows", "data.win");
                if (File.Exists(b))
                {
                    var baseItem = Theme.Item($"Chapter {ch}", (s, e) => OpenPath(b, false));
                    baseItem.ToolTipText = $"打开 Chapter {ch} 的原版基线 data.win（只读）。";
                    baseline.DropDownItems.Add(baseItem);
                }
            }
        }
        live.ToolTipText = @"打开 chapterN_windows\data.win：可直接保存（保存前会轮转 .bak 备份）。";
        baseline.ToolTipText = @"打开 backup\chapterN_windows\data.win：只读基线，改动不会写回它。";
        // Editable live files come first: the default entry no longer leads to backup (C3a / A2).
        root.DropDownItems.Add(live);
        root.DropDownItems.Add(baseline);
        if (gameRoot == null) root.DropDownItems.Add(Theme.Item("（未找到游戏目录：设置 DELTARUNE_DIR）"));
        return root;
    }

    private ToolStripMenuItem BuildDefaultChapterMenu()
    {
        var root = Theme.Item("默认启动章节（双击 exe 时打开）");
        var auto = Theme.Item("自动（最近打开，其次 chapter1）");
        auto.ToolTipText = "双击 exe 启动时先开最近打开的 data.win，没有记录就打开 Chapter 1。";
        auto.Click += (s, e) => SetDefaultChapter("auto");
        root.DropDownItems.Add(auto);
        for (int ch = 1; ch <= 5; ch++)
        {
            int n = ch;
            var item = Theme.Item("Chapter " + n);
            item.ToolTipText = $"双击 exe 启动时固定打开 Chapter {n}（不看最近打开记录）。";
            item.Click += (s, e) => SetDefaultChapter("chapter" + n);
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        var note = Theme.Item("说明: 双击 exe / 无参数启动时打开该章节；也可用 ntl-gui.exe mapedit default-chapter 设置");
        note.Enabled = true;
        root.DropDownItems.Add(note);
        root.DropDownOpening += (s, e) =>
        {
            var st = StartupSettings.Load();
            for (int i = 0; i < root.DropDownItems.Count; i++)
            {
                if (root.DropDownItems[i] is ToolStripMenuItem mi && mi != note)
                {
                    string want = i == 0 ? "auto" : "chapter" + i;
                    mi.Checked = st.DefaultChapter == want;
                }
            }
        };
        return root;
    }

    private void SetDefaultChapter(string chapter)
    {
        try
        {
            var st = StartupSettings.Load();
            st.DefaultChapter = StartupSettings.NormalizeChapter(chapter);
            st.Save();
            _statusLeft.Text = "默认启动章节已设为 " + StartupSettings.Describe(st.DefaultChapter) + "（下次双击 / 无参数启动生效；设置文件 " + StartupSettings.DefaultFile + "）";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存默认启动章节失败：\n" + ex.Message, "设置失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string? FindGameRoot() => FileRole.FindGameRoot();

    // --------------------------------------------------------------- toolbar

    private Panel BuildToolbar()
    {
        var bar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, Padding = new Padding(6, 6, 6, 4), Margin = new Padding(0) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, WrapContents = false, Margin = new Padding(0) };
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 400, BackColor = Theme.Bg1, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };

        string[] tools = { "选择 (V)", "平移 (H)", "放置 (B)", "擦除 (X)", "瓦片 (T)", "矩形 (R)", "直线 (L)", "圆形 (C)", "椭圆 (E)", "油漆桶 (K)", "瓦片选择 (S)" };
        EditorTool[] toolIds = { EditorTool.Select, EditorTool.Pan, EditorTool.Place, EditorTool.Erase, EditorTool.Tile,
                                 EditorTool.TileRect, EditorTool.TileLine, EditorTool.TileCircle, EditorTool.TileEllipse,
                                 EditorTool.TileFill, EditorTool.TileSelect };
        var toolTips = new ToolTip { AutoPopDelay = 15000, InitialDelay = 400 };
        for (int i = 0; i < tools.Length; i++)
        {
            // With more tools the buttons must be a bit narrower, otherwise the right half gets clipped by the FlowLayoutPanel at 1520 width
            int w = i == tools.Length - 1 ? 96 : 78;
            var btn = new Button { Text = tools[i], Width = w, Height = 30, Margin = new Padding(0, 0, 4, 0) };
            Theme.StyleButton(btn);
            var tool = toolIds[i];
            // Right-click erase / Alt pick brush is only in the docs and newcomers may miss it (QA experience #9) → give every tool a hover description.
            toolTips.SetToolTip(btn, ToolHint(tool));
            btn.Click += (s, e) => SetTool(tool);
            _toolButtons.Add(btn);
            left.Controls.Add(btn);
        }

        var sep = new Panel { Width = 1, Height = 30, BackColor = Theme.Line, Margin = new Padding(8, 0, 8, 0) };
        left.Controls.Add(sep);

        _undoBtn = new Button { Text = "撤销", Width = 58, Height = 30, Margin = new Padding(0, 0, 4, 0), Enabled = false };
        Theme.StyleButton(_undoBtn);
        _undoBtn.Click += (s, e) => DoUndo();
        left.Controls.Add(_undoBtn);
        _redoBtn = new Button { Text = "重做", Width = 58, Height = 30, Margin = new Padding(0, 0, 4, 0), Enabled = false };
        Theme.StyleButton(_redoBtn);
        _redoBtn.Click += (s, e) => DoRedo();
        left.Controls.Add(_redoBtn);

        var saveBtn = new Button { Text = "保存", Width = 74, Height = 30, Margin = new Padding(0, 0, 4, 0) };
        Theme.StyleButton(saveBtn, true);
        saveBtn.Click += (s, e) => Save(false);
        right.Controls.Add(saveBtn);

        var fitBtn = new Button { Text = "适应", Width = 56, Height = 30, Margin = new Padding(4, 0, 0, 0) };
        Theme.StyleButton(fitBtn);
        fitBtn.Click += (s, e) => _canvas.FitToView();
        right.Controls.Add(fitBtn);
        _zoomLabel = new Label { Text = "100%", Width = 56, Height = 30, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.TextDim, Margin = new Padding(4, 0, 0, 0) };
        right.Controls.Add(_zoomLabel);
        var zoomIn = new Button { Text = "＋", Width = 34, Height = 30, Margin = new Padding(4, 0, 0, 0) };
        Theme.StyleButton(zoomIn);
        zoomIn.Click += (s, e) => _canvas.ZoomBy(1.25f);
        right.Controls.Add(zoomIn);
        var zoomOut = new Button { Text = "－", Width = 34, Height = 30, Margin = new Padding(4, 0, 0, 0) };
        Theme.StyleButton(zoomOut);
        zoomOut.Click += (s, e) => _canvas.ZoomBy(0.8f);
        right.Controls.Add(zoomOut);

        bar.Controls.Add(left);
        bar.Controls.Add(right);
        SetTool(EditorTool.Select);
        return bar;
    }

    private void SetTool(EditorTool tool)
    {
        _canvas.SetTool(tool);
        EditorTool[] ids = { EditorTool.Select, EditorTool.Pan, EditorTool.Place, EditorTool.Erase, EditorTool.Tile,
                             EditorTool.TileRect, EditorTool.TileLine, EditorTool.TileCircle, EditorTool.TileEllipse,
                             EditorTool.TileFill, EditorTool.TileSelect };
        for (int i = 0; i < _toolButtons.Count; i++)
        {
            bool active = ids[i] == tool;
            var b = _toolButtons[i];
            b.BackColor = active ? Theme.Accent : Theme.Bg2;
            b.FlatAppearance.BorderColor = active ? Theme.Accent : Theme.Line;
        }
        UpdateToolStatus();
    }

    private static string ToolDisplayName(EditorTool tool) => tool switch
    {
        EditorTool.Select => "选择 (V)",
        EditorTool.Pan => "平移 (H)",
        EditorTool.Place => "放置 (B)",
        EditorTool.Erase => "擦除 (X)",
        EditorTool.Tile => "瓦片 (T)",
        EditorTool.TileRect => "矩形 (R)",
        EditorTool.TileLine => "直线 (L)",
        EditorTool.TileCircle => "圆形 (C)",
        EditorTool.TileEllipse => "椭圆 (E)",
        EditorTool.TileFill => "油漆桶 (K)",
        EditorTool.TileSelect => "瓦片选择 (S)",
        _ => tool.ToString(),
    };

    /// <summary>Hover descriptions of the tool buttons (shortcut + mouse conventions).</summary>
    private static string ToolHint(EditorTool tool) => tool switch
    {
        EditorTool.Select => "选择 (V)：左键选中/拖动实例，框选多选，右键弹出快捷菜单（战斗/对话/剧情/文本覆盖）",
        EditorTool.Pan => "平移 (H)：左键拖动视图（滚轮缩放，也可用空格临时平移）",
        EditorTool.Place => "放置 (B)：左键在画布上放置选中的对象",
        EditorTool.Erase => "擦除 (X)：左键删除点中的实例",
        EditorTool.Tile => "瓦片 (T)：左键绘制 / 右键擦除 / Alt+左键拾取笔刷（先在本工具下选择图块来源）",
        EditorTool.TileRect => "矩形填瓦片 (R)：按住左键拖出矩形，右键擦除同一矩形范围",
        EditorTool.TileLine => "直线填瓦片 (L)：按住左键拖出直线，右键擦除",
        EditorTool.TileCircle => "圆形填瓦片 (C)：按住左键拖出圆形，右键擦除",
        EditorTool.TileEllipse => "椭圆填瓦片 (E)：按住左键拖出椭圆，右键擦除",
        EditorTool.TileFill => "油漆桶 (K)：左键把连通区域填成当前图块，右键擦除",
        EditorTool.TileSelect => "瓦片选择 (S)：左键框选一块瓦片区域当笔刷，右键擦除",
        _ => ToolDisplayName(tool),
    };

    /// <summary>The right side of the status bar shows the current tool and display toggles (readable state source for matrix MG-020/024/053..055).</summary>
    private void UpdateToolStatus()
    {
        _statusTool.Text = $"工具：{ToolDisplayName(_canvas.Tool)} ｜ 网格 {(_canvas.ShowGrid ? "开" : "关")} ｜ 吸附 {(_canvas.SnapGrid ? "开" : "关")} ｜ 辅助 {(_canvas.ShowHelpers ? "开" : "关")}";
    }

    // ------------------------------------------------------------ left panel

    private Control BuildLeftPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Bg1, Margin = new Padding(0) };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 240));

        panel.Controls.Add(BuildFilterHeader("房间", _roomFilter, "筛选房间…"), 0, 0);

        _roomList.Dock = DockStyle.Fill;
        _roomList.DrawMode = DrawMode.OwnerDrawFixed;
        _roomList.ItemHeight = 36; // P1-7: height leaves room for 32×32 thumbnails
        _roomList.BorderStyle = BorderStyle.None;
        _roomList.BackColor = Theme.Bg1;
        _roomList.ForeColor = Theme.Text;
        _roomList.IntegralHeight = false;
        _roomList.Margin = new Padding(0);
        _roomList.DrawItem += DrawRoomRow;
        // P1-6: multi-select (Ctrl/Shift click) is used for batch delete / batch export; drag and drop (DragDrop) reorders data.Rooms.
        _roomList.SelectionMode = SelectionMode.MultiExtended;
        _roomList.AllowDrop = true;
        _roomList.SelectedIndexChanged += (s, e) =>
        {
            if (_syncingLists || _doc == null) return;
            // Multi-select only "selects a batch of rooms" and does not switch the room being edited: otherwise Ctrl-clicking a second room would move the canvas away,
            // breaking the mental model of batch operations. Only when the selection drops back to a single room is it really opened.
            if (_roomList.SelectedIndices.Count > 1)
            {
                UpdateSelectionStatus();
                return;
            }
            int i = _roomList.SelectedIndex;
            if (i < 0 || i >= _roomRows.Count) return;
            if (_roomRows[i].IsHeader)
            {
                // Group headers are purely visual separators: selecting one does not switch rooms and falls back to the previous real room.
                _syncingLists = true;
                _roomList.SelectedIndex = (_lastRoomIndex >= 0 && _lastRoomIndex < _roomRows.Count) ? _lastRoomIndex : -1;
                _syncingLists = false;
                return;
            }
            _lastRoomIndex = i;
            _doc.OpenRoom(_roomRows[i].Room);
            _canvas.FitToView();
            // With "this room only" on, the object list must be recomputed on room switch, otherwise it still lists the previous room's objects.
            RebuildObjectList();
            UpdateSelectionStatus();
        };
        _roomFilter.TextChanged += (s, e) => { if (!_syncingLists) RebuildRoomList(); };
        _roomList.ContextMenuStrip = BuildRoomContextMenu();
        _roomList.MouseDown += (s, e) =>
        {
            int idx = _roomList.IndexFromPoint(e.Location);
            if (e.Button == MouseButtons.Right)
            {
                // A right click on a member of a multi-selection must not collapse the selection: batch operations (delete / export) are entered from here.
                if (idx >= 0 && idx < _roomRows.Count && !_roomList.GetSelected(idx)) _roomList.SelectedIndex = idx;
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                _roomDragIndex = idx;
                _roomDragStart = e.Location;
            }
        };
        _roomList.MouseMove += (s, e) => OnRoomListMouseMove(e);
        _roomList.DragOver += (s, e) => { e.Effect = RoomReorderBlockedReason() == null ? DragDropEffects.Move : DragDropEffects.None; };
        _roomList.DragDrop += OnRoomListDragDrop;
        panel.Controls.Add(_roomList, 0, 1);

        var layerHeader = Theme.Header("图层", 260);
        layerHeader.Dock = DockStyle.Fill;
        layerHeader.Margin = new Padding(0);
        panel.Controls.Add(layerHeader, 0, 2);

        _layerList.Dock = DockStyle.Fill;
        _layerList.DrawMode = DrawMode.OwnerDrawFixed;
        _layerList.ItemHeight = 22;
        _layerList.BorderStyle = BorderStyle.None;
        _layerList.BackColor = Theme.Bg1;
        _layerList.ForeColor = Theme.Text;
        _layerList.IntegralHeight = false;
        _layerList.Margin = new Padding(0);
        _layerList.DrawItem += DrawLayerRow;
        _layerList.SelectedIndexChanged += (s, e) =>
        {
            if (_syncingLists) return;
            int i = _layerList.SelectedIndex;
            if (i < 0 || i >= _layerRows.Count) return;
            _canvas.TargetLayer = _layerRows[i].Layer;
            _statusLeft.Text = $"放置目标图层：{_layerRows[i].Name}";
            RebuildInspector();
        };
        _layerList.ContextMenuStrip = BuildLayerContextMenu();
        _layerList.MouseDown += (s, e) =>
        {
            int idx = _layerList.IndexFromPoint(e.Location);
            if (idx < 0 || idx >= _layerRows.Count) return;
            if (e.Button == MouseButtons.Right)
            {
                _layerList.SelectedIndex = idx;
                return;
            }
            if (e.X <= 26) { ToggleLayerVisible(_layerRows[idx].Layer); return; }
            // P1-1: the second icon zone (x 27..40) toggles the lock. Rows of the list itself can still be clicked to switch target layers.
            if (e.X <= 42) ToggleLayerLocked(_layerRows[idx].Layer);
        };
        panel.Controls.Add(_layerList, 0, 3);
        return panel;
    }

    private Panel BuildFilterHeader(string title, TextBox filter, string placeholder, Control? trailing = null)
    {
        var panel = new Panel { Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.Bg1, Margin = new Padding(0) };
        var headerHost = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Theme.Bg1 };
        var header = Theme.Header(title, 260);
        header.Dock = DockStyle.Fill;
        header.Margin = new Padding(0);
        headerHost.Controls.Add(header);
        if (trailing != null)
        {
            // Trailing toggles (e.g. "This room only") sit on the right of the header row: they add no height and do not squeeze the filter box.
            trailing.Dock = DockStyle.Right;
            trailing.Margin = new Padding(0);
            headerHost.Controls.Add(trailing);
        }
        Theme.StyleTextBox(filter);
        filter.Dock = DockStyle.Top;
        filter.Margin = new Padding(0);
        filter.PlaceholderText = placeholder;
        var host = new Panel { Dock = DockStyle.Top, Height = 30, Padding = new Padding(8, 0, 8, 4), BackColor = Theme.Bg1 };
        host.Controls.Add(filter);
        var footer = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Line };
        panel.Controls.Add(host);
        panel.Controls.Add(footer);
        panel.Controls.Add(headerHost);
        return panel;
    }

    private void DrawRoomRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _roomRows.Count) return;
        var row = _roomRows[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        if (row.IsHeader)
        {
            // Group header: slightly darker background + bold small font, not selectable.
            using var hbg = new SolidBrush(Theme.Bg2);
            e.Graphics.FillRectangle(hbg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, row.Name, SectionFont,
                new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 20, e.Bounds.Height),
                Theme.TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }
        using var bg = new SolidBrush(sel ? Theme.Bg3 : Theme.Bg1);
        e.Graphics.FillRectangle(bg, e.Bounds);
        if (sel)
        {
            using var accent = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(accent, e.Bounds.X, e.Bounds.Y + 2, 3, e.Bounds.Height - 4);
        }
        int textX = e.Bounds.X + 10 + row.Depth * 14;
        // P1-7: inline thumbnail (lazy rendering: an image is fetched only for the row being painted). Skipped when the list is too narrow, otherwise the text is crushed into an ellipsis.
        if (_roomList.Width >= 150)
        {
            var thumb = RoomThumbFor(row.Room);
            var box = new Rectangle(e.Bounds.X + 4, e.Bounds.Y + (e.Bounds.Height - RoomThumbSize) / 2,
                RoomThumbSize, RoomThumbSize);
            using (var bb = new SolidBrush(Theme.Bg0)) e.Graphics.FillRectangle(bb, box);
            if (thumb != null)
            {
                e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                int dw = Math.Min(thumb.Width, RoomThumbSize);
                int dh = Math.Min(thumb.Height, RoomThumbSize);
                e.Graphics.DrawImage(thumb, new Rectangle(box.X + (RoomThumbSize - dw) / 2, box.Y + (RoomThumbSize - dh) / 2, dw, dh));
            }
            else
            {
                using var pen = new Pen(Theme.Line);
                e.Graphics.DrawRectangle(pen, box);
            }
            textX = e.Bounds.X + 40 + row.Depth * 14;
        }
        string prefix = row.Order > 0 ? row.Order.ToString("00") + "  " : "";
        // Leave space on the right for the "side branch" badge + size, otherwise long room names overlap the badge (observed with room_flowershop).
        int rightReserve = row.Tag.Length > 0 ? 116 : 72;
        int nameWidth = Math.Max(20, e.Bounds.Right - rightReserve - textX);
        // A removed room no longer exists in the flow (door chains skip it); grey text makes it visibly "step back" in the list.
        Color nameColor = row.RemovedFromOrder ? Theme.TextDim : Theme.Text;
        TextRenderer.DrawText(e.Graphics, prefix + row.Name, RowFont,
            new Rectangle(textX, e.Bounds.Y, nameWidth, e.Bounds.Height),
            nameColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (row.Tag.Length > 0)
            TextRenderer.DrawText(e.Graphics, row.Tag, RowFontSmall,
                new Rectangle(e.Bounds.Right - 112, e.Bounds.Y, 42, e.Bounds.Height),
                row.RemovedFromOrder ? Theme.Red : Theme.Orange,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        TextRenderer.DrawText(e.Graphics, row.SizeText, RowMono,
            new Rectangle(e.Bounds.Right - 68, e.Bounds.Y, 62, e.Bounds.Height),
            Theme.TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    private void DrawLayerRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _layerRows.Count) return;
        var row = _layerRows[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(sel ? Theme.Bg3 : Theme.Bg1);
        e.Graphics.FillRectangle(bg, e.Bounds);
        var dot = new Rectangle(e.Bounds.X + 10, e.Bounds.Y + e.Bounds.Height / 2 - 4, 8, 8);
        if (row.Layer.IsVisible)
        {
            using var b = new SolidBrush(Theme.Green);
            e.Graphics.FillEllipse(b, dot);
        }
        else
        {
            using var p = new Pen(Theme.TextDim);
            e.Graphics.DrawEllipse(p, dot);
        }
        // P1-1 lock icon (second clickable zone, x 22..40): solid orange when locked, dark outline when unlocked.
        DrawLayerLockIcon(e.Graphics, e.Bounds.X + 22, e.Bounds.Y + e.Bounds.Height / 2, _doc?.IsLayerLocked(row.Layer) == true);
        TextRenderer.DrawText(e.Graphics, row.Name, RowFont,
            new Rectangle(e.Bounds.X + 44, e.Bounds.Y, e.Bounds.Width - 128, e.Bounds.Height),
            sel ? Theme.Text : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, row.Detail, RowFontSmall,
            new Rectangle(e.Bounds.Right - 84, e.Bounds.Y, 78, e.Bounds.Height),
            Theme.TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    // ----------------------------------------------------------- right panel

    private Button MakeQuickButton(string label, string tip, Action action)
    {
        var btn = new Button { Text = label, Width = 62, Height = 22, Margin = new Padding(2, 0, 2, 0), Tag = tip };
        Theme.StyleButton(btn);
        btn.Click += (s, e) => action();
        _entityTip.SetToolTip(btn, tip);
        return btn;
    }

    /// <summary>
    /// P1-9: canvas host. The feedback overlay sticks to the bottom of the canvas (Dock=Bottom; it does not squeeze the canvas content and does not go into the status bar).
    /// The extra wrapping Panel exists so the overlay covers only the canvas width and does not cover the lists on either side.
    /// </summary>
    private Control BuildCanvasHost()
    {
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Bg0 };
        _canvas.Dock = DockStyle.Fill;
        _canvas.Margin = new Padding(0);
        host.Controls.Add(_canvas);
        _feedbackBar.Dock = DockStyle.Bottom;
        _feedbackBar.Visible = false;
        _feedbackBar.ExpandRequested += OpenFeedbackLog;
        host.Controls.Add(_feedbackBar);
        _canvasHost = host;
        return host;
    }

    /// <summary>
    /// Center area: a "Map | Code" switcher bar on top and two mutually exclusive Fill panels below (canvas / code workspace).
    ///
    /// Why not a TabControl: under the dark theme the selected state, border and background of TabPage all have to be repainted by hand, while here only
    /// one of two views is needed; a button bar fits the existing Theme better and does not interfere with the canvas's own mouse and keyboard handling.
    /// </summary>
    private Control BuildCenterArea()
    {
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Bg0 };

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 30,
            BackColor = Theme.Bg1,
            Padding = new Padding(6, 3, 6, 3),
            ColumnCount = 2,
            RowCount = 1,
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 152));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, WrapContents = false, Margin = new Padding(0) };
        _viewMapBtn = new Button { Text = "地图", Width = 64, Height = 24, Margin = new Padding(0, 0, 4, 0) };
        Theme.StyleButton(_viewMapBtn);
        _viewMapBtn.Click += (_, _) => ToggleCodeWorkspace(false);
        flow.Controls.Add(_viewMapBtn);
        _viewCodeBtn = new Button { Text = "代码", Width = 64, Height = 24, Margin = new Padding(0, 0, 4, 0) };
        Theme.StyleButton(_viewCodeBtn);
        _viewCodeBtn.Click += (_, _) => ToggleCodeWorkspace(true);
        flow.Controls.Add(_viewCodeBtn);

        var hint = new Label
        {
            Text = "F8 切换  ·  代码区里 Ctrl+S 存脚本（不是 data.win）",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Theme.TextDim,
            BackColor = Theme.Bg1,
            Font = Theme.UI(8.5f),
        };
        bar.Controls.Add(flow, 0, 0);
        bar.Controls.Add(hint, 1, 0);

        host.Controls.Add(_codeWorkspace);
        host.Controls.Add(BuildCanvasHost());
        host.Controls.Add(bar);
        UpdateViewButtons();
        return host;
    }

    /// <summary>Switches the "map / code" view (toggles when <paramref name="code"/>=null). The file tree is loaded only on the first switch to the code area.</summary>
    private void ToggleCodeWorkspace(bool? code = null)
    {
        bool showCode = code ?? !_codeWorkspace.Visible;
        if (showCode) _codeWorkspace.EnsureLoaded();
        _codeWorkspace.Visible = showCode;
        if (_canvasHost != null) _canvasHost.Visible = !showCode;
        UpdateViewButtons();
        if (showCode) _codeWorkspace.Editor.FocusEditor();
        else _canvas.Focus();
        _statusLeft.Text = showCode ? "已切到代码工作区（F8 切回地图）" : "已切回地图视图（F8 切到代码）";
    }

    private void UpdateViewButtons()
    {
        bool code = _codeWorkspace.Visible;
        foreach (var (btn, active) in new[] { (_viewMapBtn, !code), (_viewCodeBtn, code) })
        {
            if (btn == null) continue;
            btn.BackColor = active ? Theme.Accent : Theme.Bg2;
            btn.FlatAppearance.BorderColor = active ? Theme.Accent : Theme.Line;
        }
        if (_miCodeWorkspace != null) _miCodeWorkspace.Checked = code;
    }

    /// <summary>P1-9: also leaves a hint in the bottom feedback queue (the status bar line is overwritten by the next one).</summary>
    private void PushFeedback(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _feedbackBar.Push(message);
    }

    /// <summary>P1-9: clicking the feedback overlay → modeless "Action Log" window (shows the full history; closing just hides it).</summary>
    private void OpenFeedbackLog()
    {
        _feedbackLog ??= new FeedbackLogDialog();
        // Window reuse: hook the "clear" callback only once so reopening does not trigger it repeatedly.
        if (_feedbackLog.Tag == null)
        {
            _feedbackLog.Tag = "wired";
            _feedbackLog.ClearRequested += () => _feedbackBar.ClearLog();
        }
        _feedbackLog.SetEntries(_feedbackBar.Log);
        try
        {
            var origin = _canvas.PointToScreen(new Point(0, 0));
            var area = Screen.FromControl(this).WorkingArea;
            _feedbackLog.Location = FeedbackLogPlacement.Clamp(origin, _canvas.Size, _feedbackLog.Size, area);
        }
        catch
        {
            // PointToScreen may throw while the window has no handle yet; just let WinForms pick the position.
        }
        if (!_feedbackLog.Visible) _feedbackLog.Show(this);
        _feedbackLog.BringToFront();
        _feedbackLog.Activate();
    }

    /// <summary>
    /// P1-7: get a room thumbnail (lazy rendering + content-hash cache). Only called for "the row being painted",
    /// so with 300+ rooms not all rooms are rendered at once; repainting happens only when the hash changes.
    /// The bitmap lifecycle (repaint / dispose / over-cap eviction) is handled by <see cref="RoomThumbCache"/>; here only a short-circuit for "is there a current file" is done.
    /// </summary>
    private Bitmap? RoomThumbFor(UndertaleRoom? room)
    {
        if (room == null || _doc?.Game == null) return null;
        return _roomThumbs.Get(_doc.Game, room, RoomThumbAliveRooms);
    }

    /// <summary>Used on eviction to tell which rooms are "still referenced": all rows of the current room list.</summary>
    private IEnumerable<UndertaleRoom?> RoomThumbAliveRooms()
    {
        foreach (var row in _roomRows) yield return row.Room;
    }

    private Control BuildRightPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, BackColor = Theme.Bg1, Margin = new Padding(0) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); // P2-2: entity category filter dropdown
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 28));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 92)); // P1-13: brush strip 30 + two buttons 30×2
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 22));

        var insHeader = Theme.Header("属性", 344);
        insHeader.Dock = DockStyle.Fill;
        insHeader.Margin = new Padding(0);
        // The three "New … for this entity" buttons used to sit at the end of the property grid; with many properties they were pushed out of the AutoScroll viewport (invisible without scrolling,
        // and UIA also clicked elsewhere using out-of-viewport coordinates). Now they are always-visible shortcut buttons on the right of the header row, clickable whenever an entity is selected.
        var insTop = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = Theme.Bg1,
        };
        insTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        insTop.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 302));
        insTop.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var insQuick = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, AutoSize = false, BackColor = Theme.Bg1, Margin = new Padding(0),
            Padding = new Padding(0, 2, 4, 2),
        };
        // "Selected only": users reported that the right property panel always starts with a full screen of room properties, so the entity info has to be searched for below.
        // When checked, nothing selected shows only action hints, and once something is selected only that entity's info remains (the branches below are already single-selection branches).
        _onlySelectedInfo.Text = "只看选中";
        _onlySelectedInfo.AutoSize = false;
        _onlySelectedInfo.Width = 96;
        _onlySelectedInfo.Height = 22;
        _onlySelectedInfo.ForeColor = Theme.Text;
        _onlySelectedInfo.BackColor = Theme.Bg1;
        _onlySelectedInfo.Margin = new Padding(0, 2, 4, 2);
        _onlySelectedInfo.AccessibleName = "只看选中实体";
        _onlySelectedInfo.CheckedChanged += (s, e) => RebuildInspector();
        _entityTip.SetToolTip(_onlySelectedInfo, "勾选后：属性面板只在画布上选中实例/图块时显示信息，不再显示整个房间的属性。");
        insQuick.Controls.Add(_onlySelectedInfo);
        _quickBattleBtn = MakeQuickButton("战斗", "为选中实体新建战斗（也可在画布右键 → 编辑此实体的战斗…）", () => EditSelectedBattle());
        _quickDialogueBtn = MakeQuickButton("对话", "为选中实体新建纯对话（也可在画布右键 → 编辑此实体的对话…）", () => EditSelectedDialogue());
        _quickCutsceneBtn = MakeQuickButton("剧情", "为选中实体新建剧情（也可在画布右键 → 编辑此实体的剧情…）", () => EditSelectedCutscene());
        insQuick.Controls.Add(_quickBattleBtn);
        insQuick.Controls.Add(_quickDialogueBtn);
        insQuick.Controls.Add(_quickCutsceneBtn);
        insTop.Controls.Add(insHeader, 0, 0);
        insTop.Controls.Add(insQuick, 1, 0);
        panel.Controls.Add(insTop, 0, 0);

        _inspector.Dock = DockStyle.Fill;
        _inspector.AutoScroll = true;
        _inspector.BackColor = Theme.Bg1;
        _inspector.Margin = new Padding(0);
        // AutoSize=false + explicit height: Dock=Top + AutoSize stretches the height with the parent row inside an AutoScroll panel,
        // and when the content overflows it neither grows nor shows a scrollbar (the layer property panel got clipped). Now the height is set to the
        // content's preferred height after every RebuildInspector, so AutoScroll can show the remaining rows.
        _inspectorGrid.Dock = DockStyle.Top;
        _inspectorGrid.AutoSize = false;
        _inspectorGrid.ColumnCount = 2;
        _inspectorGrid.RowCount = 0;
        _inspectorGrid.BackColor = Theme.Bg1;
        _inspectorGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        _inspectorGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _inspector.Controls.Add(_inspectorGrid);
        panel.Controls.Add(_inspector, 0, 1);

        var objHeader = Theme.Header("对象", 344);
        objHeader.Dock = DockStyle.Fill;
        objHeader.Margin = new Padding(0);
        panel.Controls.Add(objHeader, 0, 2);
        // "This room only": most of the 353 objects are unrelated to the current room, so by default only objects used in this room are listed.
        _onlyRoomObjects.Text = "仅本房间";
        _onlyRoomObjects.AutoSize = false;
        _onlyRoomObjects.Width = 96;
        _onlyRoomObjects.ForeColor = Theme.Text;
        _onlyRoomObjects.BackColor = Theme.Bg1;
        _onlyRoomObjects.CheckAlign = ContentAlignment.MiddleLeft;
        _onlyRoomObjects.Checked = true;
        _onlyRoomObjects.AccessibleName = "对象只列本房间";
        _onlyRoomObjects.CheckedChanged += (s, e) =>
        {
            RebuildObjectList();
            SetStatusLine(_onlyRoomObjects.Checked ? "对象列表：只显示本房间用到的对象" : "对象列表：显示全部对象");
        };
        _entityTip.SetToolTip(_onlyRoomObjects, "只列出当前房间里实际用到的对象；取消勾选显示全部对象。");
        panel.Controls.Add(BuildFilterHeader("", _objFilter, "筛选对象…", _onlyRoomObjects), 0, 3);

        // P2-2: filter the object list by entity category (ANDed with the text filter above).
        var categoryRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Bg1, Margin = new Padding(0),
        };
        categoryRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        categoryRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var categoryLabel = new Label
        {
            Text = "分类：", AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextDim, Margin = new Padding(8, 0, 0, 0),
        };
        categoryRow.Controls.Add(categoryLabel, 0, 0);
        _objCategoryCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _objCategoryCombo.Dock = DockStyle.Fill;
        _objCategoryCombo.FlatStyle = FlatStyle.Flat;
        _objCategoryCombo.BackColor = Theme.Bg2;
        _objCategoryCombo.ForeColor = Theme.Text;
        _objCategoryCombo.Margin = new Padding(0, 3, 8, 3);
        _objCategoryCombo.AccessibleName = "实体分类筛选";
        _objCategoryCombo.Items.Add("全部分类");
        foreach (var category in ObjectCategoryInfo.All) _objCategoryCombo.Items.Add(ObjectCategoryInfo.DisplayName(category));
        _objCategoryCombo.SelectedIndex = 0;
        _objCategoryCombo.SelectedIndexChanged += (s, e) => OnCategoryFilterChanged();
        _entityTip.SetToolTip(_objCategoryCombo,
            "按实体分类筛选对象列表（与文字筛选同时生效）。分类看对象名、父对象、事件类型与精灵，判定顺序 Collision → Battle → … → Other。");
        categoryRow.Controls.Add(_objCategoryCombo, 1, 0);
        panel.Controls.Add(categoryRow, 0, 4);

        _objList.Dock = DockStyle.Fill;
        _objList.DrawMode = DrawMode.OwnerDrawFixed;
        _objList.ItemHeight = 36;
        _objList.BorderStyle = BorderStyle.None;
        _objList.BackColor = Theme.Bg1;
        _objList.ForeColor = Theme.Text;
        _objList.IntegralHeight = false;
        _objList.Margin = new Padding(0);
        _objList.DrawItem += DrawObjectRow;
        _objList.SelectedIndexChanged += (s, e) =>
        {
            if (_syncingLists) return;
            int i = _objList.SelectedIndex;
            if (i < 0 || i >= _objRows.Count) return;
            _canvas.PlaceObject = _objRows[i].Obj;
            SetTool(EditorTool.Place);
            var row = _objRows[i];
            _statusLeft.Text = $"放置对象：{row.Name}（B 键回到放置工具）"
                + (row.Dynamic.Length > 0 ? "  ★ 该对象在本房间是运行时动态创建的（" + row.Dynamic + "），画布上没有它的静态实例" : "")
                + DescribeObjectVanilla(row.Obj);
            _canvas.Invalidate();
        };
        var objMenu = new ContextMenuStrip { BackColor = Theme.Bg1, ForeColor = Theme.Text };
        var objVanillaItem = new ToolStripMenuItem("查看原版交互 / 事件…");
        objVanillaItem.Click += (s, e) => ShowObjectVanillaViewer(SelectedObjectRow()?.Obj);
        objMenu.Items.Add(objVanillaItem);
        // Dynamically created objects (with no instance on the canvas) must also go straight to dialogue editing — this is the entry for "align entity interactions with vanilla".
        var objDialogueItem = new ToolStripMenuItem("编辑该对象的原版对话…");
        objDialogueItem.Click += (s, e) =>
        {
            var rowObj = SelectedObjectRow()?.Obj;
            if (rowObj == null) return;
            EditVanillaDialogue(GameData.Name(rowObj.Name), new[] { rowObj });
        };
        objMenu.Items.Add(objDialogueItem);
        _objList.ContextMenuStrip = objMenu;
        _objFilter.TextChanged += (s, e) => RebuildObjectList();
        panel.Controls.Add(_objList, 0, 5);

        var tileHeader = Theme.Header("瓦片笔刷", 344);
        tileHeader.Dock = DockStyle.Fill;
        tileHeader.Margin = new Padding(0);
        panel.Controls.Add(tileHeader, 0, 6);

        var brushBtns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Bg1, Margin = new Padding(0) };
        brushBtns.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        brushBtns.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        brushBtns.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        // P1-13: the current brush draws a real image (text names do not distinguish tiles with the same name) + 8 clickable cells for the most recent ones.
        _brushBar.Dock = DockStyle.Fill;
        _brushBar.Margin = new Padding(6, 2, 6, 0);
        _brushBar.RecentClicked += i => ApplyBrushFromHistory(i);
        brushBtns.Controls.Add(_brushBar, 0, 0);
        _pickTileSourceBtn.Text = "选择图块来源…（精灵帧内选区域）";
        _pickTileSourceBtn.Dock = DockStyle.Fill;
        _pickTileSourceBtn.Margin = new Padding(8, 2, 8, 1);
        Theme.StyleButton(_pickTileSourceBtn);
        _pickTileSourceBtn.Click += (s, e) => PickTileSource();
        _paletteBtn.Text = "瓦片调色板…（点格子选笔刷）";
        _paletteBtn.Dock = DockStyle.Fill;
        _paletteBtn.Margin = new Padding(8, 1, 8, 2);
        Theme.StyleButton(_paletteBtn);
        _paletteBtn.Click += (s, e) => OpenTilePalette();
        brushBtns.Controls.Add(_pickTileSourceBtn, 0, 1);
        brushBtns.Controls.Add(_paletteBtn, 0, 2);
        panel.Controls.Add(brushBtns, 0, 7);

        _tileList.Dock = DockStyle.Fill;
        _tileList.DrawMode = DrawMode.OwnerDrawFixed;
        _tileList.ItemHeight = 30;
        _tileList.BorderStyle = BorderStyle.None;
        _tileList.BackColor = Theme.Bg1;
        _tileList.ForeColor = Theme.Text;
        _tileList.IntegralHeight = false;
        _tileList.Margin = new Padding(0);
        // Give an explicit accessible name: UIA guessed the name from the previous STATIC, which fails once two buttons are inserted above (GUI automation would not find this list)
        _tileList.AccessibleName = "瓦片笔刷";
        _tileList.DrawItem += DrawTileRow;
        _tileList.SelectedIndexChanged += (s, e) =>
        {
            if (_syncingLists) return;
            int i = _tileList.SelectedIndex;
            if (i < 0 || i >= _tileRows.Count) return;
            ApplyLegacyBrush(_tileRows[i].Tile, _tileRows[i].Name);
        };
        panel.Controls.Add(_tileList, 0, 8);

        return panel;
    }

    private void DrawObjectRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _objRows.Count) return;
        var row = _objRows[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(sel ? Theme.Bg3 : Theme.Bg1);
        e.Graphics.FillRectangle(bg, e.Bounds);
        var thumb = ThumbFor(row.Obj);
        var box = new Rectangle(e.Bounds.X + 8, e.Bounds.Y + 4, 28, 28);
        if (thumb != null)
        {
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.DrawImage(thumb, box);
        }
        else
        {
            using var p = new Pen(Theme.Line);
            e.Graphics.DrawRectangle(p, box);
        }
        TextRenderer.DrawText(e.Graphics, row.Name, RowFont,
            new Rectangle(e.Bounds.X + 44, e.Bounds.Y + 2, e.Bounds.Width - 52, 18),
            Theme.Text, TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, row.Sprite, RowFontSmall,
            new Rectangle(e.Bounds.X + 44, e.Bounds.Y + 18, e.Bounds.Width - 52, 16),
            Theme.TextDim, TextFormatFlags.EndEllipsis);
    }

    private Bitmap? ThumbFor(UndertaleGameObject obj)
    {
        if (_doc == null) return null;
        if (_thumbs.TryGetValue(obj, out var cached)) return cached;
        Bitmap? bmp = null;
        try { bmp = RoomRender.Thumbnail(_doc.Game, obj.Sprite, 28); }
        catch { bmp = null; }
        _thumbs[obj] = bmp;
        return bmp;
    }

    /// <summary>
    /// Dispose and clear the object thumbnails. The single entry point shared by switching data.win (<see cref="LoadDocument"/>) and closing the window;
    /// the order must be "Dispose first, then Clear" — the reverse would clear the dictionary first, leaving the dispose loop without any bitmaps.
    /// </summary>
    private void DropObjectThumbs()
    {
        foreach (var b in _thumbs.Values) b?.Dispose();
        _thumbs.Clear();
    }

    private void DrawTileRow(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _tileRows.Count) return;
        var row = _tileRows[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(sel ? Theme.Bg3 : Theme.Bg1);
        e.Graphics.FillRectangle(bg, e.Bounds);
        var box = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + 2, 26, 26);
        if (row.Thumb != null)
        {
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.DrawImage(row.Thumb, box);
        }
        else
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawRectangle(pen, box);
        }
        TextRenderer.DrawText(e.Graphics, row.Name, RowFont,
            new Rectangle(e.Bounds.X + 40, e.Bounds.Y + 2, e.Bounds.Width - 48, 17),
            Theme.Text, TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, row.Detail, RowFontSmall,
            new Rectangle(e.Bounds.X + 40, e.Bounds.Y + 17, e.Bounds.Width - 48, 14),
            Theme.TextDim, TextFormatFlags.EndEllipsis);
    }

    private Bitmap? MakeTileThumb(UndertaleRoom.Tile tile)
    {
        if (_doc == null) return null;
        try
        {
            var page = _doc.Game.Page(tile.Tpag);
            if (page == null) return null;
            int px = (tile.Tpag?.SourceX ?? 0) + tile.SourceX;
            int py = (tile.Tpag?.SourceY ?? 0) + tile.SourceY;
            int w = (int)tile.Width;
            int h = (int)tile.Height;
            if (px + w > page.Width) w = page.Width - px;
            if (py + h > page.Height) h = page.Height - py;
            if (w <= 0 || h <= 0) return null;
            var bmp = new Bitmap(26, 26);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Theme.Bg0);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                float scale = Math.Min(26f / w, 26f / h);
                int dw = Math.Max(1, (int)MathF.Round(w * scale));
                int dh = Math.Max(1, (int)MathF.Round(h * scale));
                g.DrawImage(page, new Rectangle((26 - dw) / 2, (26 - dh) / 2, dw, dh),
                    new Rectangle(px, py, w, h), GraphicsUnit.Pixel);
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void RebuildTileList()
    {
        foreach (var row in _tileRows) row.Thumb?.Dispose();
        _tileRows.Clear();
        _syncingLists = true;
        try
        {
            if (_doc?.Room != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (_, tile) in RoomEdit.AllTiles(_doc.Room))
                {
                    string spr = GameData.Name(tile.SpriteDefinition?.Name);
                    string key = spr + "|" + tile.SourceX + "|" + tile.SourceY + "|" + tile.Width + "|" + tile.Height +
                                 "|" + (tile.Tpag?.SourceX ?? 0) + "," + (tile.Tpag?.SourceY ?? 0);
                    if (!seen.Add(key)) continue;
                    _tileRows.Add(new TileRow
                    {
                        Tile = tile,
                        Name = string.IsNullOrEmpty(spr) ? "图块" : spr,
                        Detail = "src " + tile.SourceX + "," + tile.SourceY + " · " + tile.Width + "×" + tile.Height,
                        Thumb = MakeTileThumb(tile),
                    });
                    if (_tileRows.Count >= 300) break;
                }
            }
            _tileList.BeginUpdate();
            _tileList.Items.Clear();
            foreach (var row in _tileRows) _tileList.Items.Add(row);
            _tileList.EndUpdate();
            if (_canvas.Brush != null)
            {
                int idx = _tileRows.FindIndex(r => ReferenceEquals(r.Tile, _canvas.Brush));
                if (idx >= 0) _tileList.SelectedIndex = idx;
            }
            _tileList.Refresh();
        }
        finally { _syncingLists = false; }
    }

    /// <summary>
    /// Pick an arbitrary sprite resource for the tile brush and cut a sub-rectangle inside the frame in the dialog:
    /// a large tileset contributes only one cell, so a new room / new tile layer with no ready-made tiles can still be painted from scratch.
    /// </summary>
    private void PickTileSource()
    {
        if (_doc?.Game == null) return;
        // The "source" of a native Tiles layer is an equal-sized tile inside a whole tileset, not an arbitrary rectangle inside a sprite frame:
        // so switch straight to the tile palette (it already enumerates native tilesets, shows tile sizes and builds brushes from tile ids).
        var target = TileEditLayer();
        if (target != null && NativeTiles.IsNative(target))
        {
            _statusLeft.Text = "当前目标是原生 Tiles 图层：在瓦片调色板里选择原生 tileset 的 tile（尺寸随 tileset）";
            OpenTilePalette();
            return;
        }
        var spr = AssetPickerDialog.Show(this, _doc.Game, "选择图块来源（再框选帧内区域）");
        if (spr == null) return;
        if (_doc.Game.Frame(spr, 0) == null)
        {
            _statusLeft.Text = "该精灵没有可用的贴图帧";
            return;
        }
        var rect = TileSourceDialog.Show(this, _doc.Game, spr);
        if (rect == null) return;
        ApplyTileBrush(spr, rect.Value);
    }

    /// <summary>P1-13: sets a legacy sprite tile brush (shared entry for the tile list / palette / brush history cells).</summary>
    private void ApplyLegacyBrush(UndertaleRoom.Tile tile, string label)
    {
        _tileList.ClearSelected();
        _canvas.SetLegacyBrush(tile); // fires BrushChanged → RememberCurrentBrush
        SetTool(EditorTool.Tile);
        _statusLeft.Text = $"瓦片笔刷：{label}（左键拖动绘制 / 右键拖动擦除 / Alt 或中键点击拾取）";
        _canvas.Invalidate();
        RebuildInspector();
    }

    /// <summary>Sets "atlas sprite + source rectangle inside the frame" as the current tile brush (shared by choosing a source / the palette).</summary>
    private void ApplyTileBrush(UndertaleSprite spr, Rectangle source, bool fromPalette = false)
    {
        if (_doc?.Game == null) return;
        var brush = RoomEdit.MakeTileBrush(_doc.Game.Data, spr, source);
        ApplyLegacyBrush(brush, $"{GameData.Name(spr.Name)}（源 {brush.SourceX},{brush.SourceY} · {brush.Width}×{brush.Height}" +
                                (fromPalette ? " · 调色板" : "") + "）");
    }

    /// <summary>Sets one cell of a native tileset as the current native brush (shared by the palette / native source).</summary>
    private void ApplyNativeBrush(NativeTileBrush brush, bool fromPalette = false)
    {
        _canvas.SetNativeBrush(brush); // fires BrushChanged → RememberCurrentBrush
        SetTool(EditorTool.Tile);
        _tileList.ClearSelected();
        _statusLeft.Text = $"原生图块笔刷：id {brush.TileId} · flags {brush.Flags} · {brush.CellSize.W}×{brush.CellSize.H}" +
                           (fromPalette ? " · 调色板" : "") + "（左键拖动绘制 / 右键拖动擦除 / Alt 或中键点击拾取）";
        _canvas.Invalidate();
        RebuildInspector();
    }

    /// <summary>P1-13: records the canvas's current tile brush in the "8 most recent" and refreshes the brush strip (shared by all switching paths).</summary>
    private void RememberCurrentBrush()
    {
        if (_canvas.NativeBrush is { } native)
        {
            string label = $"原生 id {native.TileId} · flags {native.Flags} · {native.CellSize.W}×{native.CellSize.H}";
            _brushHistory.Record(new BrushHistory.Entry(BrushHistory.KeyOf(native), label, true, native, null));
        }
        else if (_canvas.Brush is { } tile)
        {
            string label = $"{GameData.Name(tile.ObjectDefinition?.Name)} src {tile.SourceX},{tile.SourceY} · {tile.Width}×{tile.Height}";
            _brushHistory.Record(new BrushHistory.Entry(BrushHistory.KeyOf(tile), label, false, null, tile));
        }
        RefreshBrushBar();
    }

    /// <summary>P1-13: refreshes the "current brush" preview (a real image, not a text name) and the thumbnails of the 8 most recent cells.</summary>
    private void RefreshBrushBar()
    {
        string currentLabel = "当前笔刷：（未选择）";
        Bitmap? current = null;
        try
        {
            if (_canvas.NativeBrush is { } native && _doc?.Game != null)
            {
                currentLabel = $"原生 id {native.TileId} · flags {native.Flags} · {native.CellSize.W}×{native.CellSize.H}";
                // GameData.Tile returns an internally cached bitmap (used elsewhere), so it must be copied before going into a control: the control disposes its preview image.
                var shared = _doc.Game.Tile(native.Background, native.TileId, native.Flags);
                if (shared != null) current = new Bitmap(shared);
            }
            else if (_canvas.Brush is { } tile)
            {
                currentLabel = $"{GameData.Name(tile.ObjectDefinition?.Name)} src {tile.SourceX},{tile.SourceY} · {tile.Width}×{tile.Height}";
                current = MakeTileThumb(tile);
            }
        }
        catch
        {
            current?.Dispose();
            current = null;
            currentLabel = "当前笔刷：（预览不可用）";
        }
        _brushBar.SetCurrent(current, currentLabel);
        var recent = new List<(Bitmap?, string)>();
        foreach (var entry in _brushHistory.Items) recent.Add((BrushThumb(entry), entry.Label));
        _brushBar.SetRecent(recent);
    }

    /// <summary>P1-13: thumbnail of one brush history entry (cached by key; the control only borrows it and does not dispose it).</summary>
    private Bitmap? BrushThumb(BrushHistory.Entry entry) => _brushThumbs.Get(entry, key => _brushHistory.Find(key) != null);

    /// <summary>P1-13: renders a history entry as a 26×26 thumbnail (copying a native tile bitmap / cropping a legacy sprite tile).</summary>
    private Bitmap? MakeBrushThumb(BrushHistory.Entry entry)
    {
        try
        {
            if (entry.Native && entry.NativeBrush != null && _doc?.Game != null)
            {
                // GameData.Tile returns an internally cached bitmap (used elsewhere), so it must be copied before caching: the cache disposes its own copy.
                var shared = _doc.Game.Tile(entry.NativeBrush.Background, entry.NativeBrush.TileId, entry.NativeBrush.Flags);
                if (shared != null) return new Bitmap(shared);
            }
            else if (entry.Tile != null)
            {
                return MakeTileThumb(entry.Tile);
            }
        }
        catch { return null; }
        return null;
    }

    /// <summary>P1-13: clicking a "recently used" cell → switches back to that brush (native / legacy is detected automatically).</summary>
    private void ApplyBrushFromHistory(int index)
    {
        if (index < 0 || index >= _brushHistory.Items.Count) return;
        var entry = _brushHistory.Items[index];
        if (entry.Native && entry.NativeBrush != null) ApplyNativeBrush(entry.NativeBrush);
        else if (entry.Tile != null) ApplyLegacyBrush(entry.Tile, entry.Label);
    }

    /// <summary>P1-13: clears the brush history when switching files (references from another data.win are invalid in the new file).</summary>
    private void DisposeBrushThumbs()
    {
        _brushThumbs.Clear();
        _brushHistory.Clear();
        _brushBar.SetCurrent(null, null);
        _brushBar.SetRecent(Array.Empty<(Bitmap?, string)>());
    }

    /// <summary>
    /// Open the modeless "Tile Palette": it slices a tileset sprite into a grid by cell; clicking a cell sets it as the brush.
    /// Drawing in the main window still works while the palette is open, and clicking different cells in a row switches the brush back and forth.
    /// </summary>
    private void OpenTilePalette()
    {
        if (_doc?.Game == null) return;
        if (_palette != null && !_palette.IsDisposed)
        {
            _palette.Show();
            _palette.BringToFront();
            _palette.Activate();
            return;
        }
        var initial = _canvas.Brush?.ObjectDefinition as UndertaleSprite;
        var pal = TilePaletteDialog.Create(_doc.Game, _doc.Room, initial);
        pal.Picked = (spr, rect) => ApplyTileBrush(spr, rect, true);
        pal.PickedNative = brush => ApplyNativeBrush(brush, true);
        // Rules registered/changed in the palette invalidate the canvas's cached rule table; otherwise they would only take effect after a restart.
        pal.AutoTileRulesChanged = () => _canvas.InvalidateAutoTileCache();
        // P1-15: when Alt/middle click picks a cell on the canvas, the palette also moves its selection box to that cell.
        _canvas.NativeBrushPicked = pal.SelectNativeCell;
        pal.FormClosed += (s, e) =>
        {
            if (ReferenceEquals(_palette, pal)) _palette = null;
            // Once the palette is closed, the canvas's eyedropper callback must not hit the disposed window anymore.
            _canvas.NativeBrushPicked = null;
        };
        _palette = pal;
        pal.Show(this);
        // Placement: flush with the editor's right edge plus 24px, clamped as a whole into the working area of the monitor holding the main window (algorithm and bounds, see TilePalettePlacement).
        pal.Location = TilePalettePlacement.Compute(Bounds, pal.Size, Screen.FromControl(this).WorkingArea);
    }

    /// <summary>Changes the sprite of the background layer.</summary>
    private void PickBackgroundSprite(UndertaleRoom.Layer layer)
    {
        if (_doc?.Game == null || layer.BackgroundData == null) return;
        var spr = AssetPickerDialog.Show(this, _doc.Game, "选择背景层精灵");
        if (spr == null) return;
        if (!_doc.SetBackgroundSprite(layer, spr)) return;
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        UpdateTitle();
        _statusLeft.Text = $"背景精灵：{GameData.Name(spr.Name)}";
    }

    // ------------------------------------------------------------- status bar

    private Panel BuildStatusBar()
    {
        var bar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, Margin = new Padding(0) };
        _statusLeft.Text = "就绪 — 文件 → 打开 data.win";
        _statusLeft.Dock = DockStyle.Fill;
        _statusLeft.TextAlign = ContentAlignment.MiddleLeft;
        _statusLeft.Padding = new Padding(10, 0, 0, 0);
        _statusLeft.ForeColor = Theme.TextDim;
        _statusLeft.Font = Theme.UI(8.5f);
        _statusCoords.Dock = DockStyle.Right;
        _statusCoords.Width = 190;
        _statusCoords.TextAlign = ContentAlignment.MiddleRight;
        _statusCoords.ForeColor = Theme.TextDim;
        _statusCoords.Font = Theme.Mono(8.5f);
        _statusZoom.Dock = DockStyle.Right;
        _statusZoom.Width = 70;
        _statusZoom.Text = "100%";
        _statusZoom.TextAlign = ContentAlignment.MiddleRight;
        _statusZoom.ForeColor = Theme.TextDim;
        _statusZoom.Font = Theme.Mono(8.5f);
        _statusZoom.Padding = new Padding(0, 0, 10, 0);
        _statusTool.Dock = DockStyle.Right;
        _statusTool.Width = 330;
        _statusTool.TextAlign = ContentAlignment.MiddleRight;
        _statusTool.ForeColor = Theme.TextDim;
        _statusTool.Font = Theme.UI(8.5f);
        // Persistent "current room" bar: room info used to be written to _statusLeft, where any action hint (drag / place / save) overwrote it,
        // so neither automation nor the user could tell which room was being edited → split into a standalone panel that is always shown.
        _statusRoom.Dock = DockStyle.Left;
        _statusRoom.Width = 330;
        _statusRoom.Text = "未打开文件";
        _statusRoom.TextAlign = ContentAlignment.MiddleLeft;
        _statusRoom.Padding = new Padding(10, 0, 0, 0);
        _statusRoom.ForeColor = Theme.Text;
        _statusRoom.Font = Theme.Mono(8.5f);
        // P1-11 persistent selection count: placed to the right of the room info (Dock=Left order makes it hug _statusRoom).
        _statusSel.Dock = DockStyle.Left;
        _statusSel.Width = 210;
        _statusSel.Text = "已选 0 个实例 / 0 块瓦片";
        _statusSel.TextAlign = ContentAlignment.MiddleLeft;
        _statusSel.Padding = new Padding(10, 0, 0, 0);
        _statusSel.ForeColor = Theme.TextDim;
        _statusSel.Font = Theme.Mono(8.5f);
        bar.Controls.Add(_statusLeft);
        bar.Controls.Add(_statusRoom);
        bar.Controls.Add(_statusSel);
        bar.Controls.Add(_statusTool);
        bar.Controls.Add(_statusCoords);
        bar.Controls.Add(_statusZoom);
        return bar;
    }

    // ------------------------------------------------------------- documents

    private void WireDocument()
    {
        if (_doc == null) return;
        _doc.StateChanged += () => { UpdateTitle(); UpdateUndoState(); };
        _doc.RoomChanged += () =>
        {
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateStatus();
        };
        _doc.SelectionChanged += () =>
        {
            RebuildInspector();
            SyncObjectListToSelection();
            UpdateSelectionStatus();
            _canvas.Invalidate();
        };
        _doc.RoomsChanged += () =>
        {
            RebuildRoomList();
            RebuildLayers();
            RebuildInspector();
            UpdateTitle();
            UpdateStatus();
        };
    }

    /// <summary>The whole window accepts dropping data.win / *.win to open it directly (matrix MG-006).</summary>
    private void WireFileDrop(Control root)
    {
        root.AllowDrop = true;
        root.DragEnter += OnFileDragEnter;
        root.DragDrop += OnFileDragDrop;
        foreach (Control child in root.Controls) WireFileDrop(child);
    }

    private static bool IsDroppedWin(DragEventArgs e)
    {
        var data = e.Data;
        if (data is null || !data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return false;
        string first = files[0];
        return first.EndsWith(".win", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(first), "data.win", StringComparison.OrdinalIgnoreCase);
    }

    private void OnFileDragEnter(object? sender, DragEventArgs e)
    {
        e.Effect = IsDroppedWin(e) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnFileDragDrop(object? sender, DragEventArgs e)
    {
        if (!IsDroppedWin(e)) return;
        var data = e.Data;
        if (data is null) return;
        if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        OpenPath(files[0], false);
        Activate();
    }

    private void OpenDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "打开 data.win",
            Filter = "GameMaker data.win|data.win;*.win|所有文件|*.*",
            CheckFileExists = true,
        };
        if (_doc != null)
        {
            try { dlg.InitialDirectory = Path.GetDirectoryName(_doc.FilePath); } catch { }
        }
        if (dlg.ShowDialog(this) == DialogResult.OK) OpenPath(dlg.FileName, false);
    }

    /// <summary>
    /// Opens data.win. The return value is only used by the "recent files" entry:
    /// when that entry cannot be opened it must be removed from the list, and silentFailure = true makes failures only write to the status bar instead of showing a modal box
    /// (clicking an old entry should not be blocked by a dialog).
    /// </summary>
    /// <summary>Result of opening data.win. Only the "recent files" entry cares about the detailed cause: a missing / unreadable file is dropped from the list, while an explicit user cancel keeps it.</summary>
    private enum OpenOutcome { Opened, Missing, ReadFailed, Cancelled }

    private OpenOutcome OpenPath(string path, bool force, bool silentFailure = false)
    {
        if (!File.Exists(path))
        {
            if (silentFailure) { SetStatusLine("文件不存在：" + path); return OpenOutcome.Missing; }
            MessageBox.Show(this, "文件不存在：\n" + path, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return OpenOutcome.Missing;
        }
        if (!force && _doc?.Dirty == true)
        {
            var r = MessageBox.Show(this, "当前文件有未保存的修改，仍要打开新文件吗？", "未保存的修改",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return OpenOutcome.Cancelled;
        }
        Cursor = Cursors.WaitCursor;
        _statusLeft.Text = "正在读取 " + path + " …";
        Application.DoEvents();
        try
        {
            if (_palette != null && !_palette.IsDisposed) _palette.Close();
            _palette = null;
            var game = new GameData(path);
            _doc?.Dispose();
            _doc = new EditorDocument(game, path);
            // Vanilla baseline: sidecars are written to Neutraled/editor/ (backup is not touched), so "opening the vanilla data allows editing dialogue / battle / cutscene directly".
            var gameRootForSidecar = FindGameRoot();
            string sidecarPath = BattleProject.SidecarForEdit(path, gameRootForSidecar);
            bool sidecarFresh = !File.Exists(sidecarPath);
            _battles = BattleProject.LoadOrNew(sidecarPath);
            if (sidecarFresh) _battles.File.Mod.Leaf = BattleProject.ChapterLeaf(path);
            _vanilla = new VanillaCode(game.Data, path);
            // The "vanilla code (read-only)" tree in the code workspace follows the current data.win (cached per chapter; one export is reused for repeated reads).
            _codeWorkspace.SetVanillaSource(path, VanillaCode.GuessChapter(path));
            _vanillaCache.Clear();
            _capabilityCache.Clear();
            _startupNote = "";
            _objects.Clear();
            _objects.AddRange(game.Data.GameObjects);
            DropObjectThumbs();   // Dispose the object thumbnails of the previous document (Dispose first, then Clear)
            WireDocument();
            _canvas.Attach(_doc);
            _fileRole = FileRole.Classify(path, FindGameRoot());
            _warnedDeployed = false;
            // Direct editing of vanilla data: the map/room diff from the sidecar is fed back into memory (subsequent edits see it);
            // diff baseline: the vanilla baseline uses the original file itself, other targets use a snapshot taken at open time.
            _lastRoomDiff = null;
            _baselineGame = null;
            _diffBaseWin = CaptureDiffBase(path, gameRootForSidecar);
            RestoreRoomPatchState(path, gameRootForSidecar);
            RebuildRoomList();
            RebuildObjectList();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            int firstRoom = _roomRows.FindIndex(r => !r.IsHeader);
            if (firstRoom >= 0)
            {
                _lastRoomIndex = firstRoom;
                _syncingLists = true;
                _roomList.SelectedIndex = firstRoom;
                _syncingLists = false;
                _doc.OpenRoom(_roomRows[firstRoom].Room);
                _canvas.FitToView();
            }
            UpdateTitle();
            UpdateUndoState();
            UpdateStatus();
            string loaded = $"已加载 {Path.GetFileName(path)} — {_roomRows.Count} 个房间 / {_objects.Count} 个对象";
            if (_startupNote.Length > 0) loaded += "  ·  " + _startupNote;
            if (_fileRole == FileKind.Baseline)
                loaded += "  ·  " + FileRole.BaselineBadge + "（data.win 不改；改动存 Neutraled/editor 并生成 mod）";
            else if (FileRole.IsLive(_fileRole))
                loaded += "  ·  " + FileRole.LiveBadge;
            // Details that do not fit on one line (the data.win absolute path) go into a ToolTip (QA experience #7).
            SetStatusLine(loaded, "data.win: " + path + "\n" + loaded);
            RecentStore.Record(path);
            // P1-3: "recent files" is written only after a successful open; a write failure (read-only directory etc.) does not affect this open.
            if (_recent.Record(path)) _recent.Save(RecentFiles.FilePath(FindGameRoot()));
            RebuildRecentMenu();
            // After switching to another data.win, tile/brush references and room thumbnails from the old file are no longer valid.
            DisposeBrushThumbs();
            _roomThumbs.Clear();
            // room_xxx references from decompilation belong to the old file; they are rescanned on the next delete/reorder.
            _roomRefScan = null;
            // The object definitions changed file, so the category verdicts cached by object definition must be invalidated (P2-2).
            ObjectCategoryRules.InvalidateCache();
            return OpenOutcome.Opened;
        }
        catch (Exception ex)
        {
            if (silentFailure)
            {
                Console.Error.WriteLine("[open] failed: " + ex.Message);
                SetStatusLine("打开失败：" + ex.Message);
                return OpenOutcome.ReadFailed;
            }
            MessageBox.Show(this, "读取 data.win 失败：\n" + ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "打开失败";
            return OpenOutcome.ReadFailed;
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void RebuildRoomList()
    {
        if (_doc == null) return;
        string filter = _roomFilter.Text.Trim();
        _syncingLists = true;
        try
        {
            _roomRows.Clear();
            bool searching = filter.Length > 0;
            var rooms = _doc.Game.Rooms.ToList();
            var entries = _settings.SortRoomsByFlow
                ? RoomFlow.Build(rooms)
                : RoomFlow.BuildDataOrder(rooms);
            foreach (var ent in entries)
            {
                if (ent.IsHeader)
                {
                    if (searching) continue; // Flat while searching, group headers are not shown
                    _roomRows.Add(new RoomRow { IsHeader = true, Name = ent.Name, SizeText = "", Tag = ent.Tag });
                    continue;
                }
                if (searching && !ent.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var room = ent.Room!;
                bool removed = _doc.IsRemovedFromOrder(room);
                _roomRows.Add(new RoomRow
                {
                    Room = room,
                    Name = ent.Name,
                    SizeText = $"{room.Width}×{room.Height}",
                    Depth = searching ? 0 : ent.Depth,
                    Order = searching ? 0 : ent.Order,
                    // "Removed" takes precedence over the flow badge: the user sees at a glance that this room will not appear in a door chain.
                    Tag = searching ? "" : (removed ? "已摘除" : ent.Tag),
                    RemovedFromOrder = removed,
                });
            }
            _roomList.BeginUpdate();
            _roomList.Items.Clear();
            foreach (var r in _roomRows) _roomList.Items.Add(r);
            _roomList.EndUpdate();
            int idx = -1;
            if (_doc.Room != null) idx = _roomRows.FindIndex(r => ReferenceEquals(r.Room, _doc.Room));
            if (idx < 0) idx = _roomRows.FindIndex(r => !r.IsHeader);
            _lastRoomIndex = idx;
            _roomList.SelectedIndex = idx;
            _roomList.Refresh();
        }
        finally { _syncingLists = false; }
    }

    // ------------------------------------------- P1-6 room list multi-select / drag reordering

    /// <summary>Rooms selected by the user in the room list (group headers skipped; multi-selection in list order). Falls back to the current room when there is no real selection.</summary>
    private List<UndertaleRoom> SelectedRooms()
    {
        var picked = new List<UndertaleRoom>();
        foreach (var item in _roomList.SelectedItems)
            if (item is RoomRow row && !row.IsHeader && row.Room != null) picked.Add(row.Room);
        var distinct = RoomOrder.DistinctRooms(picked);
        if (distinct.Count == 0 && _doc?.Room != null) distinct.Add(_doc.Room);
        return distinct;
    }

    /// <summary>Whether drag reordering is allowed. Returns null = allowed; otherwise the rejection reason shown to the user.</summary>
    private string? RoomReorderBlockedReason()
    {
        if (_doc?.Room == null) return "没有打开房间";
        if (_roomFilter.Text.Trim().Length > 0)
            return "先清空左侧房间筛选框：过滤后的列表被裁过，拖拽位置对应不到真实房序";
        if (_settings.SortRoomsByFlow)
            return "当前是「按剧情流程排序」视图：流程顺序和 data.Rooms 顺序不是一回事，先在视图菜单里取消它";
        if (IsBaselineEdit())
            return "基线编辑会话不能改房间资源顺序（会直接改动原版 data.win 的 ROOM 表，room_goto(索引) 会静默跳错房间）";
        return null;
    }

    private void OnRoomListMouseMove(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _roomDragIndex < 0 || _roomDragIndex >= _roomRows.Count) return;
        if (_roomRows[_roomDragIndex].IsHeader) return;
        var drag = SystemInformation.DragSize;
        if (Math.Abs(e.X - _roomDragStart.X) < drag.Width && Math.Abs(e.Y - _roomDragStart.Y) < drag.Height) return;
        string? blocked = RoomReorderBlockedReason();
        if (blocked != null)
        {
            _roomDragIndex = -1;
            SetStatusLine("不能拖拽重排：" + blocked);
            return;
        }
        var row = _roomRows[_roomDragIndex];
        _roomDragIndex = -1;
        _roomList.DoDragDrop(row, DragDropEffects.Move);
    }

    private void OnRoomListDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(typeof(RoomRow)) is not RoomRow dragged || dragged.IsHeader) return;
        if (_doc?.Room == null || RoomReorderBlockedReason() != null) return;
        var pt = _roomList.PointToClient(new Point(e.X, e.Y));
        int idx = _roomList.IndexFromPoint(pt);
        UndertaleRoom? before = null;
        if (idx >= 0 && idx < _roomRows.Count)
        {
            // Upper half of the target row → insert before it; lower half → insert after it (= before the next row).
            var rect = _roomList.GetItemRectangle(idx);
            int insert = pt.Y < rect.Top + rect.Height / 2 ? idx : idx + 1;
            if (insert < _roomRows.Count) before = _roomRows[insert].Room;
        }
        var room = dragged.Room;
        // The list must not be rebuilt during DoDragDrop: the real reorder happens after the drop (RoomsChanged rebuilds the room list).
        BeginInvoke(new Action(() => ApplyRoomDrop(room, before)));
    }

    private void ApplyRoomDrop(UndertaleRoom? room, UndertaleRoom? before)
    {
        if (_doc == null || room == null) return;
        var data = _doc.Game.Data;
        int from = RoomOrder.IndexOf(data, room);
        if (from < 0) return;
        int beforeIndex = before == null ? data.Rooms.Count : RoomOrder.IndexOf(data, before);
        if (before == null && from == data.Rooms.Count - 1) return; // already at the end
        if (before != null && (beforeIndex == from || beforeIndex == from + 1)) return; // no move
        if (!_doc.ReorderRoomBefore(room, before)) return;
        // Reordering rebuilds the list: reselect the dragged room so the user can see where it landed.
        _syncingLists = true;
        int idx = _roomRows.FindIndex(r => !r.IsHeader && ReferenceEquals(r.Room, room));
        if (idx >= 0) _roomList.SelectedIndex = idx;
        _syncingLists = false;
        var scan = EnsureRoomScan();
        string jumpHint = scan.RelativeJumpTotal > 0
            ? $"另有 {scan.RelativeJumpTotal} 处相对跳转（{scan.RelativeJumpSummary(3)}）会跟着错位。"
            : "";
        string indexHint = scan.DoorIndexReferences > 0
            ? $"另有 {scan.DoorIndexReferences} 处数字房间索引（doorRoom = 数字 / room_goto(数字)）会指向别的房间。"
            : "";
        string deadHint = scan.DeadNamedReferences.Count > 0
            ? $"\n\nℹ 引用里还有 {scan.DeadNamedReferences.Count} 个 data.Rooms 里不存在的房间名（原版数据本来如此，不是这次操作造成的）：{scan.DeadNamedSummary(3)}。"
            : "";
        string msg = $"已重排房间：{GameData.Name(room.Name)} → 第 {RoomOrder.IndexOf(data, room) + 1} 位（Ctrl+Z 撤销）；" +
                     "room_goto(索引) / room_next 之类按序号或顺位跳转的代码会受影响。" + jumpHint + indexHint;
        SetStatusLine(msg,
            "房间资源下标 = room_goto(n) 的 n；room_next 取流程顺序里的下一个房间。重排只改 ROOM 表里的先后，不改房间内容。\n" +
            RelativeJumpNote(scan).Trim() + deadHint);
        PushFeedback(msg);
        UpdateSelectionStatus();
    }

    private void RebuildLayers()
    {
        _layerRows.Clear();
        if (_doc?.Room?.Layers != null)
        {
            foreach (var layer in _doc.Room.Layers)
            {
                string kind = layer.LayerType switch
                {
                    UndertaleRoom.LayerType.Instances => "实例",
                    UndertaleRoom.LayerType.Background => "背景",
                    UndertaleRoom.LayerType.Assets => "图块",
                    UndertaleRoom.LayerType.Tiles => "瓦片",
                    UndertaleRoom.LayerType.Effect => "效果",
                    _ => layer.LayerType.ToString(),
                };
                _layerRows.Add(new LayerRow
                {
                    Layer = layer,
                    Name = GameData.Name(layer.LayerName),
                    Detail = $"{kind} {layer.LayerDepth}",
                });
            }
        }
        _syncingLists = true;
        try
        {
            _layerList.BeginUpdate();
            _layerList.Items.Clear();
            foreach (var r in _layerRows) _layerList.Items.Add(r);
            _layerList.EndUpdate();
            if (_canvas.TargetLayer == null || !_layerRows.Any(r => ReferenceEquals(r.Layer, _canvas.TargetLayer)))
            {
                var firstInst = _layerRows.FirstOrDefault(r => r.Layer.InstancesData?.Instances != null);
                _canvas.TargetLayer = firstInst?.Layer ?? _layerRows.FirstOrDefault()?.Layer;
            }
            int idx = _layerRows.FindIndex(r => ReferenceEquals(r.Layer, _canvas.TargetLayer));
            if (idx >= 0) _layerList.SelectedIndex = idx;
            _layerList.Refresh();
        }
        finally { _syncingLists = false; }
    }

    /// <summary>Whether anything is currently selected on the canvas (instance / tile / native tile / sprite instance).</summary>
    private bool HasAnySelection()
    {
        if (_doc == null) return false;
        return _doc.Selection.Count > 0
            || _doc.SelectedTile != null
            || _doc.SelectedNativeTile != null
            || _doc.SelectedSprite != null
            || _doc.TileSelectionCount > 0
            || _doc.NativeSelectionCount > 0;
    }

    /// <summary>When an instance is selected on the canvas, scroll the object list on the right to the matching object and highlight it (without switching the placement tool).</summary>
    private void SyncObjectListToSelection()
    {
        if (_doc == null || _doc.Selection.Count == 0) return;
        var def = _doc.Selection[0].ObjectDefinition;
        if (def == null) return;
        for (int i = 0; i < _objRows.Count; i++)
        {
            if (!ReferenceEquals(_objRows[i].Obj, def)) continue;
            if (_objList.SelectedIndex == i) return;
            _syncingLists = true;
            try
            {
                _objList.SelectedIndex = i;
                // ListBox has no EnsureVisible: adjust TopIndex so the selected item is visible (3 rows of margin above and below).
                int visible = Math.Max(1, _objList.ClientSize.Height / Math.Max(1, _objList.ItemHeight));
                if (i < _objList.TopIndex || i >= _objList.TopIndex + visible)
                    _objList.TopIndex = Math.Max(0, i - 3);
            }
            finally { _syncingLists = false; }
            return;
        }
    }

    private void RebuildObjectList()
    {
        if (_doc == null) return;
        string filter = _objFilter.Text.Trim();
        // P2-2: the category filter and the text filter are ANDed (category null = all categories).
        ObjectCategory? category = SelectedObjectCategory();
        // "This room only": list only the object definitions used by instances of the current room (keeping the object order in data.win); the selected instance's object is always included.
        HashSet<UndertaleGameObject>? roomObjs = null;
        Dictionary<UndertaleGameObject, string>? dynamicNote = null;
        if (_onlyRoomObjects.Checked && _doc.Room != null)
        {
            roomObjs = new HashSet<UndertaleGameObject>(ReferenceEqualityComparer.Instance);
            dynamicNote = new Dictionary<UndertaleGameObject, string>(ReferenceEqualityComparer.Instance);
            // Seeds: the objects used by instances of this room + the room's own name (room creation code can also instance_create).
            var seeds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _doc.RoomName() };
            foreach (var hit in RoomEdit.AllInstances(_doc.Room))
            {
                if (hit.Inst.ObjectDefinition == null) continue;
                roomObjs.Add(hit.Inst.ObjectDefinition);
                seeds.Add(GameData.Name(hit.Inst.ObjectDefinition.Name));
            }
            foreach (var sel in _doc.Selection)
            {
                if (sel.ObjectDefinition == null) continue;
                roomObjs.Add(sel.ObjectDefinition);
                seeds.Add(GameData.Name(sel.ObjectDefinition.Name));
            }
            // Two-hop expansion: entities created by the story through room controller objects (they have no static instance and can never be found on the canvas).
            int chapter = VanillaCode.GuessChapter(_doc.FilePath);
            if (chapter > 0 && SpawnIndex.HasData(chapter))
            {
                var seen = new HashSet<string>(seeds, StringComparer.OrdinalIgnoreCase);
                var frontier = new HashSet<string>(seeds, StringComparer.OrdinalIgnoreCase);
                for (int depth = 0; depth < 2 && frontier.Count > 0; depth++)
                {
                    var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var creator in frontier)
                    {
                        foreach (var site in SpawnIndex.SpawnsBy(chapter, creator))
                        {
                            if (site.Spawned.Length == 0 || !seen.Add(site.Spawned)) continue;
                            next.Add(site.Spawned);
                            var spawned = _objects.FirstOrDefault(o =>
                                string.Equals(GameData.Name(o.Name), site.Spawned, StringComparison.OrdinalIgnoreCase));
                            if (spawned == null) continue;
                            roomObjs.Add(spawned);
                            if (!dynamicNote.ContainsKey(spawned)) dynamicNote[spawned] = site.Where;
                        }
                    }
                    frontier = next;
                }
            }
            if (roomObjs.Count == 0) { roomObjs = null; dynamicNote = null; }
        }
        _syncingLists = true;
        try
        {
            _objRows.Clear();
            foreach (var obj in _objects)
            {
                if (roomObjs != null && !roomObjs.Contains(obj)) continue;
                string name = GameData.Name(obj.Name);
                string sprite = GameData.Name(obj.Sprite?.Name);
                if (!ObjectFilter.Matches(name, sprite, ObjectCategoryRules.Classify(obj), filter, category)) continue;
                string dynamicInfo = "";
                if (dynamicNote != null && dynamicNote.TryGetValue(obj, out var dn)) dynamicInfo = dn;
                string meta = (string.IsNullOrEmpty(sprite) ? "（无 sprite）" : sprite)
                    + " · " + ObjectCategoryInfo.DisplayName(ObjectCategoryRules.Classify(obj))
                    + " · 深度 " + obj.Depth
                    + (obj.Visible ? "" : " · 不可见")
                    + (obj.Solid ? " · solid" : "")
                    + (obj.Persistent ? " · persistent" : "")
                    + (dynamicInfo.Length > 0 ? "  ★ 动态创建 ← " + dynamicInfo : "");
                _objRows.Add(new ObjectRow { Obj = obj, Name = name, Sprite = meta, Dynamic = dynamicInfo });
                if (_objRows.Count >= 4000) break;   // defensive cap only; the total object count of ch1..ch5 is far below this
            }
            _objList.BeginUpdate();
            _objList.Items.Clear();
            foreach (var r in _objRows) _objList.Items.Add(r);
            _objList.EndUpdate();
            _objList.Refresh();
        }
        finally { _syncingLists = false; }
    }

    // ------------------------------------------------------------- P2-2 entity categories

    /// <summary>Category currently selected in the object list's "Category" dropdown (null = all categories).</summary>
    private ObjectCategory? SelectedObjectCategory()
    {
        int index = _objCategoryCombo.SelectedIndex;
        if (index <= 0) return null;
        int categoryIndex = index - 1;
        if (categoryIndex < 0 || categoryIndex >= ObjectCategoryInfo.All.Length) return null;
        return ObjectCategoryInfo.All[categoryIndex];
    }

    private void OnCategoryFilterChanged()
    {
        var category = SelectedObjectCategory();
        // With "show selected category only" checked, changing the dropdown immediately changes the canvas too; unchecked, it only affects the object list.
        if (_miCategoryOnly?.Checked == true) _canvas.CategoryFilter = category;
        RebuildObjectList();
        UpdateCategoryStatus();
    }

    private void ToggleCategoryColors()
    {
        _canvas.ShowCategoryColors = _miCategoryColors?.Checked == true;
        _canvas.Invalidate();
        UpdateCategoryStatus();
    }

    private void ToggleCategoryOnly()
    {
        if (_miCategoryOnly?.Checked != true)
        {
            _canvas.CategoryFilter = null;
            UpdateCategoryStatus();
            return;
        }
        var category = SelectedObjectCategory();
        if (category == null)
        {
            // The dropdown is still "all categories": checking has no meaning, so switch it back and tell the user how to use it.
            _miCategoryOnly.Checked = false;
            _canvas.CategoryFilter = null;
            SetStatusLine("分类筛选：先在右侧对象列表上方的「分类」下拉里选一个分类，再勾「只显示所选分类」。");
            return;
        }
        _canvas.CategoryFilter = category;
        UpdateCategoryStatus();
    }

    private void UpdateCategoryStatus()
    {
        var category = SelectedObjectCategory();
        string list = category == null ? "对象列表：全部分类" : "对象列表：仅 " + ObjectCategoryInfo.DisplayName(category.Value);
        string canvas = _canvas.FilterByCategory && _canvas.CategoryFilter != null
            ? "画布只显示 " + ObjectCategoryInfo.DisplayName(_canvas.CategoryFilter.Value)
            : (_canvas.ShowCategoryColors ? "画布按分类上色" : "画布正常");
        SetStatusLine(list + " ｜ " + canvas);
    }

    // ------------------------------------------------------------- P2-8 chapter stats and QA check

    private ChapterStatsDialog? _statsDialog;

    /// <summary>Room → Chapter Stats and QA Check… (modeless: after double-clicking a row to jump to a room, the canvas can be inspected right away).</summary>
    private void ShowChapterStats()
    {
        if (_doc == null)
        {
            SetStatusLine("先打开一个 data.win 才能做章节统计");
            return;
        }
        if (_statsDialog != null && !_statsDialog.IsDisposed)
        {
            _statsDialog.Activate();
            return;
        }
        var dlg = new ChapterStatsDialog(_doc.Game, JumpToRoomFromStats);
        dlg.FormClosed += (s, e) => _statsDialog = null;
        _statsDialog = dlg;
        dlg.Show(this);
    }

    private void JumpToRoomFromStats(UndertaleRoom room)
    {
        if (_doc == null || room == null) return;
        _doc.OpenRoom(room);
        _canvas.FitToView();
        RebuildRoomList();
        RebuildLayers();
        RebuildInspector();
        RebuildObjectList();
        RebuildTileList();
        UpdateTitle();
        UpdateStatus();
        SetStatusLine("跳到房间：" + GameData.Name(room.Name) + "（来自章节统计）");
    }

    private void UpdateStatus()
    {
        if (_doc?.Room == null)
        {
            _statusRoom.Text = "未打开文件";
            _statusLeft.Text = "就绪 — 文件 → 打开 data.win";
            SyncLearnAutoTileItem();
            return;
        }
        int instances = RoomEdit.AllInstances(_doc.Room).Count();
        int tiles = _doc.Room.Layers?.Sum(l => (l.AssetsData?.LegacyTiles?.Count ?? 0) + NativeTiles.CountNonZero(l)) ?? 0;
        _statusRoom.Text = $"{_doc.RoomName()} · {_doc.Room.Width}×{_doc.Room.Height} · {instances} 实例 · {tiles} 图块" + (_doc.Dirty ? "  * 未保存" : "");
        UpdateSelectionStatus();
        // When the room content/layers change, the enabled state of "learn from selection" must change too (no need to wait for the user to open the menu).
        SyncLearnAutoTileItem();
        // The startup note / fed-back hint is written only once during the open flow (OpenPath's "loaded … · startup: …", OnShown's baseline note).
        // Writing it again here would let the startup note overwrite the post-save "saved editor config …" (QA experience: the result of the action is invisible).
    }

    /// <summary>Writes the left status section. In a narrow window a single line is necessarily truncated, so the full text (including absolute paths of sidecar / mod / data.win) goes into a ToolTip.</summary>
    private void SetStatusLine(string text, string? full = null)
    {
        _statusLeft.Text = text;
        _statusTip.SetToolTip(_statusLeft, string.IsNullOrEmpty(full) ? text : full);
    }

    /// <summary>Status bar suffix for mod generation: only the mod directory name is written; the full path goes into a ToolTip (it never fits on one line).</summary>
    private string ModStatusSuffix(GenerateResult gen)
    {
        _statusTip.SetToolTip(_statusLeft, "mod: " + gen.ModDir);
        return "；已生成 mod: " + Path.GetFileName(gen.ModDir.TrimEnd(Path.DirectorySeparatorChar));
    }

    private void UpdateTitle()
    {
        if (_doc == null)
        {
            Text = "Neutraled 地图编辑器";
            return;
        }
        string name = Path.GetFileName(_doc.FilePath);
        string dir = Path.GetDirectoryName(_doc.FilePath) ?? "";
        string badge = _fileRole == FileKind.Other ? "" : $"  [{FileRole.Badge(_fileRole)}]";
        Text = $"{name}{(_doc.Dirty ? " *" : "")} — {dir}{badge}";
        UpdateUndoState();
    }

    private void UpdateUndoState()
    {
        bool canUndo = _doc?.CanUndo == true;
        bool canRedo = _doc?.CanRedo == true;
        if (_undoBtn != null) _undoBtn.Enabled = canUndo;
        if (_redoBtn != null) _redoBtn.Enabled = canRedo;
        // P1-8: menu items spell out exactly which operation this step is ("Undo Move 3 instances").
        // A history entry without a description (should not come up) shows only the verb instead of a run of blanks.
        if (_miUndo != null)
        {
            _miUndo.Enabled = canUndo;
            string label = MenuSafe(_doc?.UndoLabel);
            _miUndo.Text = label.Length > 0 ? "撤销 " + label : "撤销";
        }
        if (_miRedo != null)
        {
            _miRedo.Enabled = canRedo;
            string label = MenuSafe(_doc?.RedoLabel);
            _miRedo.Text = label.Length > 0 ? "重做 " + label : "重做";
        }
    }

    /// <summary>In menu text &amp; is the mnemonic prefix; when it appears in a command description (room name, layer name) it must be escaped as &amp;&amp;.</summary>
    private static string MenuSafe(string? text) => (text ?? string.Empty).Trim().Replace("&", "&&");

    /// <summary>Shortcut in hint text: tool shortcuts prefer the legacy-compatible letter (V/H/B…), everything else uses the primary binding; unbound returns an empty string.</summary>
    private static string KeyHint(EditorCommand command)
    {
        string legacy = Keymap.DescribeLegacy(command);
        return legacy.Length > 0 ? legacy : MenuShortcuts.Describe(command);
    }

    // -------------------------------------------------------------- inspector

    private void RebuildInspector()
    {
        // The availability of the three Mod content entries depends only on the selected instance; refreshed uniformly here (every call site goes through it).
        UpdateEntityEntryStates();
        ClearInspector();
        if (_doc?.Room == null)
        {
            // This section used to hard-code letters/chords into the labels, which became untrue after rebinding; now they are computed from the keymap.
            AddHint("打开 data.win 后，这里显示房间与实例属性。\n\n快捷键：" +
                KeyHint(EditorCommand.ToolSelect) + " 选择 · " + KeyHint(EditorCommand.ToolPan) + " 平移 · " +
                KeyHint(EditorCommand.ToolPlace) + " 放置 · " + KeyHint(EditorCommand.ToolErase) + " 擦除 · " +
                KeyHint(EditorCommand.ToolTile) + " 瓦片 · " + KeyHint(EditorCommand.ToolTileRect) + " 矩形 · " +
                KeyHint(EditorCommand.ToolTileLine) + " 直线 · " + KeyHint(EditorCommand.ToolTileCircle) + " 圆形 · " +
                KeyHint(EditorCommand.ToolTileEllipse) + " 椭圆 · " + KeyHint(EditorCommand.ToolTileFill) + " 油漆桶 · " +
                KeyHint(EditorCommand.ToolTileSelect) + " 瓦片选择\n" +
                KeyHint(EditorCommand.ZoomFit) + " 适应 · " + KeyHint(EditorCommand.ToggleGrid) + " 网格 · " +
                KeyHint(EditorCommand.Delete) + " 删除 · " + KeyHint(EditorCommand.Undo) + " 撤销\n" +
                "（完整列表见「编辑 → 快捷键设置…」；菜单上显示的也是当前键位。）");
            FitInspectorHeight();
            return;
        }
        if (_onlySelectedInfo.Checked && !HasAnySelection())
        {
            AddSection("只看选中实体");
            AddHint("已开启「只看选中实体」：在画布上点一个实例，这里只显示它的属性 / 原版交互 / Mod 内容。\n\n关掉属性标题行右侧的「只看选中」可以恢复成「没选中时显示房间属性」。");
            FitInspectorHeight();
            return;
        }
        if (_doc.SelectedTile != null)
        {
            var tile = _doc.SelectedTile;
            AddSection("图块");
            AddReadonly("精灵", GameData.Name(tile.SpriteDefinition?.Name));
            var tileLayer = RoomEdit.LayerOfTile(_doc.Room, tile);
            AddReadonly("图层", tileLayer == null ? "" : GameData.Name(tileLayer.LayerName));
            AddNumberField("X", tile.X, v => ApplyTile(t => t.X = v));
            AddNumberField("Y", tile.Y, v => ApplyTile(t => t.Y = v));
            AddNumberField("宽度", (int)tile.Width, v => ApplyTile(t => t.Width = (uint)Math.Clamp(v, 1, 4096)));
            AddNumberField("高度", (int)tile.Height, v => ApplyTile(t => t.Height = (uint)Math.Clamp(v, 1, 4096)));
            AddNumberField("源 X", tile.SourceX, v => ApplyTile(t => t.SourceX = v));
            AddNumberField("源 Y", tile.SourceY, v => ApplyTile(t => t.SourceY = v));
            AddFloatField("缩放 X", tile.ScaleX, v => ApplyTile(t => t.ScaleX = v));
            AddFloatField("缩放 Y", tile.ScaleY, v => ApplyTile(t => t.ScaleY = v));
            AddColorField("颜色", tile.Color, v => ApplyTile(t => t.Color = v));
            AddReadonly("Tile ID", tile.InstanceID.ToString());
            AddSection("操作");
            var delTile = new Button { Text = "删除此图块 (Delete)", Height = 28 };
            Theme.StyleButton(delTile);
            delTile.Click += (s, e) => DeleteSelection();
            AddSpan(delTile);
            AddHint("Alt+点击画布可拾取图块；选中瓦片笔刷后左键拖动连续绘制、右键拖动连续擦除。\n矩形 (R)/直线 (L)/圆形 (C)/椭圆 (E) 拖出区域整片填充，右键为整片擦除；油漆桶 (K) 替换连通区域。\n「瓦片调色板…」可按单元格从整张 tileset 里点选笔刷（非模态，开着也能画）。");
            FitInspectorHeight();
            return;
        }
        if (_doc.SelectedNativeTile != null)
        {
            var cell = _doc.SelectedNativeTile;
            AddSection("原生图块 (GMS2 Tiles)");
            AddReadonly("图层", GameData.Name(cell.Layer.LayerName));
            AddReadonly("格子", $"[{cell.X}, {cell.Y}]  {cell.Rect.Width}×{cell.Rect.Height}");
            AddReadonly("Tile ID", cell.TileId.ToString());
            AddReadonly("Flags", $"{cell.Flags}（{TileFlags.Describe(cell.Flags)}）");
            AddReadonly("Tileset", GameData.Name(cell.Layer.TilesData?.Background?.Name));
            AddReadonly("源矩形", NativeTiles.DescribeSource(cell.Layer, cell.Value));
            if (_doc.NativeSelectionCount > 1)
                AddReadonly("已选瓦片", $"{_doc.NativeSelectionCount} 格（下面的翻转/旋转与删除作用于全部选中格）");
            AddSection("翻转 / 旋转");
            AddButtonRow3("水平镜像 (Shift+V)", () => ApplyNativeTileFlags(TileFlags.Op.FlipHorizontal, "已水平镜像 {0} 个原生图块"),
                          "垂直镜像 (Shift+H)", () => ApplyNativeTileFlags(TileFlags.Op.FlipVertical, "已垂直镜像 {0} 个原生图块"),
                          "旋转 90° (Shift+R)", () => ApplyNativeTileFlags(TileFlags.Op.Rotate90, "已旋转 {0} 个原生图块 90°"));
            AddSection("操作");
            var delNative = new Button { Text = "删除此图块 (Delete)", Height = 28 };
            Theme.StyleButton(delNative);
            delNative.Click += (s, e) => DeleteSelection();
            AddSpan(delNative);
            AddHint("原生 Tiles 层没有独立 Tile 对象，选中的是网格里的一个格子；删除即把该格 id 置 0（可撤销）。\n翻转/旋转只改高 4 位里的 3 个 flag 位（水平/垂直/顺时针 90°），用「瓦片选择 (S)」框选后可批量处理（Shift+V/H/R）。\n用「瓦片选择 (S)」右键点击也可直接擦除单格。");
            FitInspectorHeight();
            return;
        }
        if (_doc.SelectedSprite != null && _doc.SelectedSpriteLayer != null)
        {
            var si = _doc.SelectedSprite;
            var siLayer = _doc.SelectedSpriteLayer;
            var spr = RoomRender.ResolveSprite(_doc.Game, si);
            bool nine = siLayer.AssetsData?.NineSlices?.Contains(si) == true;
            AddSection(nine ? "九宫格精灵实例" : "精灵实例 (Assets)");
            AddReadonly("精灵", GameData.Name(spr?.Name));
            AddReadonly("图层", GameData.Name(siLayer.LayerName));
            AddReadonly("帧", $"{si.WrappedFrameIndex} / {Math.Max(1, spr?.Textures?.Count ?? 1)}");
            AddNumberField("X", si.X, v => ApplySprite(s => s.X = v));
            AddNumberField("Y", si.Y, v => ApplySprite(s => s.Y = v));
            AddFloatField("缩放 X", si.ScaleX, v => ApplySprite(s => s.ScaleX = v));
            AddFloatField("缩放 Y", si.ScaleY, v => ApplySprite(s => s.ScaleY = v));
            AddFloatField("旋转", si.Rotation, v => ApplySprite(s => s.Rotation = v));
            AddFloatField("帧索引", si.FrameIndex, v => ApplySprite(s => s.FrameIndex = v));
            AddColorField("颜色", si.Color, v => ApplySprite(s => s.Color = v));
            AddSection("操作");
            var delSprite = new Button { Text = "删除此精灵实例 (Delete)", Height = 28 };
            Theme.StyleButton(delSprite);
            delSprite.Click += (s, e) => DeleteSelection();
            AddSpan(delSprite);
            AddHint("Assets 层精灵按 x/y/scale/rotation/colour 渲染；编辑立即重绘，可 Ctrl+Z 撤销。");
            FitInspectorHeight();
            return;
        }
        if (_doc.Selection.Count > 1)
        {
            AddSection($"已选 {_doc.Selection.Count} 个实例");
            var del = new Button { Text = "删除选中 (Delete)", Height = 28 };
            Theme.StyleButton(del);
            del.Click += (s, e) => DeleteSelection();
            AddSpan(del);
            AddSection("批量调整");
            var alignGrid = new TableLayoutPanel
            {
                ColumnCount = 4, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill,
                Margin = new Padding(10, 4, 10, 4),
            };
            for (int c = 0; c < 4; c++) alignGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            void AlignBtn(string text, EditorDocument.AlignMode mode, string label)
            {
                var b = new Button { Text = text, Height = 26, Dock = DockStyle.Fill, Margin = new Padding(2) };
                Theme.StyleButton(b);
                b.Click += (s, e) => ApplyAlign(mode, label);
                alignGrid.Controls.Add(b);
            }
            AlignBtn("左对齐", EditorDocument.AlignMode.Left, "左对齐");
            AlignBtn("居中 X", EditorDocument.AlignMode.CenterX, "水平居中");
            AlignBtn("右对齐", EditorDocument.AlignMode.Right, "右对齐");
            AlignBtn("顶对齐", EditorDocument.AlignMode.Top, "顶对齐");
            AlignBtn("居中 Y", EditorDocument.AlignMode.CenterY, "垂直居中");
            AlignBtn("底对齐", EditorDocument.AlignMode.Bottom, "底对齐");
            AlignBtn("分布 X", EditorDocument.AlignMode.DistributeX, "水平分布");
            AlignBtn("分布 Y", EditorDocument.AlignMode.DistributeY, "垂直分布");
            AddSpan(alignGrid);
            AddSection("批量属性");
            AddBatchNumberField("X", i => i.X, (i, v) => i.X = v, "已设置 {0} 个实体的 X");
            AddBatchNumberField("Y", i => i.Y, (i, v) => i.Y = v, "已设置 {0} 个实体的 Y");
            AddBatchFloatField("缩放 X", i => i.ScaleX, (i, v) => i.ScaleX = v, "已设置 {0} 个实体的缩放 X");
            AddBatchFloatField("缩放 Y", i => i.ScaleY, (i, v) => i.ScaleY = v, "已设置 {0} 个实体的缩放 Y");
            AddBatchFloatField("旋转", i => i.Rotation, (i, v) => i.Rotation = v, "已设置 {0} 个实体的旋转");
            AddBatchColorField("颜色", i => i.Color, (i, v) => i.Color = v, "已设置 {0} 个实体的颜色");
            AddBatchLayerField("已移动 {0} 个实体到目标图层");
            AddHint("批量属性只写你填过的那几个字段：全员相同就显示该值，不同则留空并显示「(多个值)」；\n空框（没动它）不会提交，所以改旋转不会顺手覆盖别人的坐标。每改一个字段 = 一条撤销。");
            AddHint("拖动可整体移动；方向键微移（按住 Shift 每次 8px）。\n对齐/分布按「当前图像帧 × 缩放」估算的包围盒计算（有旋转时按绕中心的旋转外接矩形近似）。");
            FitInspectorHeight();
            return;
        }
        if (_doc.Selection.Count == 1)
        {
            var inst = _doc.Selection[0];
            AddSection("实例");
            AddReadonly("对象", GameData.Name(inst.ObjectDefinition?.Name));
            AddReadonly("实例 ID", inst.InstanceID.ToString());
            AddVanillaSection(inst);
            var instCap = CapabilityOf(inst);
            AddReadonly("能力判定", instCap.Summary);
            AddSection("Mod 战斗（可编辑）");
            var instRoom = _doc.RoomName();
            var instBattle = _battles?.ForInstance(instRoom, inst.InstanceID);
            if (instBattle == null)
            {
                AddReadonly("状态", "（未绑定）");
                AddButtonRow("", "为此实体新建战斗…", () => EditSelectedBattle(),
                    instCap.CanBattle ? null : instCap.BattleBlockedReason);
            }
            else
            {
                AddReadonly("状态", instBattle.Id + "（" + instBattle.Kind + (instBattle.Enabled ? "" : "，已禁用") + "）");
                AddReadonly("规模", instBattle.Turns.Count + " 回合 / " + instBattle.Enemies.Count + " 敌人");
                AddButtonRow("", "编辑战斗…", () => EditSelectedBattle());
                AddButtonRow("", "解除绑定", () =>
                {
                    if (_battles == null) return;
                    _battles.RemoveBattle(instRoom, inst.InstanceID);
                    SaveBattles(false);
                    RebuildInspector();
                });
            }
            AddSection("Mod 剧情（可编辑）");
            var instCutscene = _battles?.CutsceneForInstance(instRoom, inst.InstanceID);
            if (instCutscene == null)
            {
                AddReadonly("状态", "（未绑定）");
                AddButtonRow("", "为此实体新建剧情…", () => EditSelectedCutscene(),
                    instCap.CanCutscene ? null : instCap.CutsceneBlockedReason);
            }
            else
            {
                AddReadonly("状态", instCutscene.Id + "（" + instCutscene.Mode + (instCutscene.Enabled ? "" : "，已禁用") + "）");
                AddReadonly("规模", instCutscene.Steps.Count + " 个步骤");
                AddButtonRow("", "编辑剧情…", () => EditSelectedCutscene());
                AddButtonRow("", "解除绑定", () =>
                {
                    if (_battles == null) return;
                    _battles.RemoveCutscene(instRoom, inst.InstanceID);
                    SaveBattles(false);
                    RebuildInspector();
                });
            }
            AddSection("Mod 对话（可编辑）");
            var instDialogue = _battles?.DialogueForInstance(instRoom, inst.InstanceID);
            if (instDialogue == null)
            {
                AddReadonly("状态", "（未绑定）");
                AddButtonRow("", "为此实体新建纯对话…", () => EditSelectedDialogue(),
                    instCap.CanDialogue ? null : instCap.DialogueBlockedReason);
            }
            else
            {
                AddReadonly("状态", instDialogue.Id + (instDialogue.Enabled ? "" : "（已禁用）"));
                AddReadonly("规模", instDialogue.Lines.Count + " 行文本");
                AddButtonRow("", "编辑对话…", () => EditSelectedDialogue());
                AddButtonRow("", "解除绑定", () =>
                {
                    if (_battles == null) return;
                    _battles.RemoveDialogue(instRoom, inst.InstanceID);
                    SaveBattles(false);
                    RebuildInspector();
                });
            }
            var layer = RoomEdit.LayerOf(_doc.Room, inst);
            AddReadonly("图层", layer == null ? "" : GameData.Name(layer.LayerName));
            AddNumberField("X", inst.X, v => ApplyInstance(inst, () => inst.X = v));
            AddNumberField("Y", inst.Y, v => ApplyInstance(inst, () => inst.Y = v));
            AddFloatField("缩放 X", inst.ScaleX, v => ApplyInstance(inst, () => inst.ScaleX = v));
            AddFloatField("缩放 Y", inst.ScaleY, v => ApplyInstance(inst, () => inst.ScaleY = v));
            AddFloatField("旋转", inst.Rotation, v => ApplyInstance(inst, () => inst.Rotation = v));
            AddNumberField("图像帧", inst.ImageIndex, v => ApplyInstance(inst, () => inst.ImageIndex = v));
            AddColorField("颜色", inst.Color, v => ApplyInstance(inst, () => inst.Color = v));
            AddSection("操作");
            var del = new Button { Text = "删除此实例 (Delete)", Height = 28 };
            Theme.StyleButton(del);
            del.Click += (s, e) => DeleteSelection();
            AddSpan(del);
            FitInspectorHeight();
            return;
        }

        var room = _doc.Room;
        AddSection("房间");
        AddReadonly("名称", GameData.Name(room.Name));
        AddNumberField("宽度", (int)room.Width, v => ApplyRoomSize(v, null));
        AddNumberField("高度", (int)room.Height, v => ApplyRoomSize(null, v));
        AddColorField("背景色", room.BackgroundColor, v => ApplyRoom(r => r.BackgroundColor = v));
        var cb = new CheckBox { Text = "绘制背景色", Checked = room.DrawBackgroundColor, ForeColor = Theme.Text, BackColor = Theme.Bg1, FlatStyle = FlatStyle.Flat };
        cb.CheckedChanged += (s, e) => ApplyRoom(r => r.DrawBackgroundColor = cb.Checked);
        AddSpan(cb);

        var targetLayer = _canvas.TargetLayer ?? room.Layers?.FirstOrDefault();
        if (targetLayer != null)
        {
            AddSection("目标图层");
            AddReadonly("名称", GameData.Name(targetLayer.LayerName));
            AddReadonly("类型", LayerKindText(targetLayer));
            AddNumberField("深度", targetLayer.LayerDepth, v => ApplyLayerDepth(targetLayer, v));
            AddFloatField("偏移 X", targetLayer.XOffset, v => ApplyLayerOffset(targetLayer, v, targetLayer.YOffset));
            AddFloatField("偏移 Y", targetLayer.YOffset, v => ApplyLayerOffset(targetLayer, targetLayer.XOffset, v));
            var layerVisible = new CheckBox
            {
                Text = "图层可见", Checked = targetLayer.IsVisible, ForeColor = Theme.Text,
                BackColor = Theme.Bg1, FlatStyle = FlatStyle.Flat,
            };
            layerVisible.CheckedChanged += (s, e) => ApplyLayerVisible(targetLayer, layerVisible.Checked);
            AddSpan(layerVisible);
            var bg = targetLayer.BackgroundData;
            if (bg != null)
            {
                AddSection("背景层");
                AddReadonly("精灵", bg.Sprite == null ? "（无）" : GameData.Name(bg.Sprite.Name));
                AddButtonRow("", "选择背景精灵…", () => PickBackgroundSprite(targetLayer));
                AddBackgroundToggle(targetLayer, "背景可见", bg.Visible, (b, v) => ApplyBackgroundProps(b, visible: v));
                AddBackgroundToggle(targetLayer, "水平平铺", bg.TiledHorizontally, (b, v) => ApplyBackgroundProps(b, tiledH: v));
                AddBackgroundToggle(targetLayer, "垂直平铺", bg.TiledVertically, (b, v) => ApplyBackgroundProps(b, tiledV: v));
                AddBackgroundToggle(targetLayer, "拉伸铺满", bg.Stretch, (b, v) => ApplyBackgroundProps(b, stretch: v));
                AddColorField("背景色", bg.Color, v => ApplyBackgroundProps(targetLayer, color: v));
            }
        }

        AddSection("原版房间");
        if (_vanilla == null)
        {
            AddReadonly("状态", "（未加载）");
        }
        else
        {
            int pathLayers = room.Layers?.Count(l => l.LayerType is UndertaleRoom.LayerType.Path or UndertaleRoom.LayerType.Path2) ?? 0;
            int effectLayers = room.Layers?.Count(l => l.LayerType == UndertaleRoom.LayerType.Effect) ?? 0;
            AddReadonly("原版属性", "speed=" + room.Speed + " · persistent=" + (room.Persistent ? "是" : "否") + " · flags=" + room.Flags
                + " · views=" + (room.Views?.Count ?? 0) + " · 旧版背景=" + (room.Backgrounds?.Count ?? 0)
                + " · 创建顺序=" + (room.InstanceCreationOrderIDs?.InstanceIDs?.Count ?? 0)
                + " · 路径层=" + pathLayers + " · 效果层=" + effectLayers);
            var roomCode = room.CreationCodeId;
            AddReadonly("房间创建代码", roomCode == null ? "（无）" : "有（点下方按钮反编译查看）");
            if (roomCode != null)
            {
                var codeRef = roomCode;
                AddButtonRow("", "查看 / 改写房间创建代码…", () => VanillaCodeDialog.ShowCode(this, "房间创建代码 — " + _doc.RoomName(),
                    _vanilla.Decompile(codeRef) ?? "（反编译不可用）", _battles, codeRef.Name?.Content, null, "Create", _doc.RoomName()));
            }
        }

        AddSection("统计");
        int instances = RoomEdit.AllInstances(room).Count();
        int tiles = room.Layers?.Sum(l => (l.AssetsData?.LegacyTiles?.Count ?? 0) + NativeTiles.CountNonZero(l)) ?? 0;
        AddReadonly("实例数", instances.ToString());
        AddReadonly("图块数", tiles.ToString());
        AddReadonly("图层数", (room.Layers?.Count ?? 0).ToString());
        AddHint("提示：在左侧图层列表点圆点可切换图层显示；点对象列表选择要放置的对象。\n瓦片选择 (S)：拖框选图块，拖动移动，Ctrl+C/V 复制粘贴，Delete 删除。");
        FitInspectorHeight();
    }

    /// <summary>The content height is written into grid.Height so that the outer _inspector's AutoScroll shows a scrollbar.</summary>
    private void FitInspectorHeight()
    {
        _inspectorGrid.PerformLayout();
        int h = _inspectorGrid.PreferredSize.Height;
        if (h > 0) _inspectorGrid.Height = h;
    }

    private void ClearInspector()
    {
        _inspectorGrid.SuspendLayout();
        foreach (Control c in _inspectorGrid.Controls.Cast<Control>().ToList()) c.Dispose();
        _inspectorGrid.Controls.Clear();
        _inspectorGrid.RowStyles.Clear();
        _inspectorGrid.RowCount = 0;
        _inspectorGrid.ResumeLayout();
    }

    private int AddRow(Control c, int colspan = 1)
    {
        int row = _inspectorGrid.RowCount;
        _inspectorGrid.RowCount = row + 1;
        _inspectorGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _inspectorGrid.Controls.Add(c, 0, row);
        if (colspan > 1) _inspectorGrid.SetColumnSpan(c, colspan);
        return row;
    }

    /// <summary>
    /// P1-12: attach a one-line description to fields in the property panel whose meaning is not obvious (color / rotation / scale / layer / depth / visible).
    /// The match is on the display label text, so single selection, multi-select bulk edits and button rows all get it automatically.
    /// </summary>
    private static string? FieldTip(string? label)
    {
        if (string.IsNullOrEmpty(label)) return null;
        if (label.Contains("颜色", StringComparison.Ordinal))
            return "颜色按 #RRGGBB 输入（也接受 0xAARRGGBB 的十六进制）。多选时留空表示「不修改这个字段」。";
        if (label.Contains("旋转", StringComparison.Ordinal))
            return "GameMaker 的 rotation：正数 = 顺时针（度），写 0–360 之外会自动归一。配合负缩放可以做「镜像后再转」。";
        if (label.Contains("缩放", StringComparison.Ordinal))
            return "ScaleX / ScaleY：负数表示水平 / 垂直翻转（-1 就是镜像），绝对值是倍数，0 按 1 处理。";
        if (label.Contains("图层", StringComparison.Ordinal))
            return "搬到另一个实例图层会保留 InstanceID；图层的 depth 决定遮挡顺序，depth 大的画在上面。";
        if (label.Contains("深度", StringComparison.Ordinal))
            return "LayerDepth：越大越靠前（后画、盖住别人）。背景层与图块层也用同一个数值排序。";
        if (label.Contains("可见", StringComparison.Ordinal))
            return "取消勾选后该图层不绘制、也不参与点选与框选；改动会随 data.win 一起保存，撤销可恢复。";
        return null;
    }

    private void AddField(string label, Control field)
    {
        int row = AddRow(new Label
        {
            Text = label,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextDim,
            BackColor = Color.Transparent,
            Font = Theme.UI(8.5f),
            Margin = new Padding(10, 4, 4, 2),
        });
        _inspectorGrid.Controls.Add(field, 1, row);
        _inspectorGrid.SetColumnSpan(_inspectorGrid.GetControlFromPosition(0, row)!, 1);
        field.Dock = DockStyle.Fill;
        field.Margin = new Padding(0, 2, 10, 2);
        // re-place the label into column 0, field into column 1
        var lbl = _inspectorGrid.GetControlFromPosition(0, row);
        if (lbl != null && !ReferenceEquals(lbl, field))
        {
            _inspectorGrid.Controls.Remove(field);
            _inspectorGrid.Controls.Add(field, 1, row);
        }
        // P1-12: the field and its label carry the same description, so hovering either shows it.
        string? tip = FieldTip(label);
        if (tip != null)
        {
            _entityTip.SetToolTip(field, tip);
            if (lbl != null) _entityTip.SetToolTip(lbl, tip);
        }
    }

    private string DescribeObjectVanilla(UndertaleGameObject obj)
    {
        if (_vanilla == null || _doc?.Room == null) return "";
        var hit = RoomEdit.AllInstances(_doc.Room).FirstOrDefault(x => ReferenceEquals(x.Inst.ObjectDefinition, obj));
        var inst = hit.Inst;
        float instX = inst?.X ?? float.NaN, instY = inst?.Y ?? float.NaN;
        string key = "obj:" + GameData.Name(obj.Name) + "@" + _doc.RoomName() + "@" + instX + "," + instY;
        if (!_vanillaCache.TryGetValue(key, out var info))
        {
            try
            {
                int ri = _vanilla.RoomIndex(_doc.Room);
                info = _vanilla.ScanObject(obj, ri, instX, instY);
            }
            catch
            {
                return "  ·  原版：扫描失败";
            }
            _vanillaCache[key] = info;
        }
        int reach = info.Events.SelectMany(e => e.Lines).Count(l => l.Truth != TriTruth.False);
        var all = info.Events.SelectMany(e => e.Lines).ToList();
        int mscCount = all.Count(l => l.MscNo > 0);
        int argCount = all.Count(l => l.RequiresArgs);
        bool truncated = info.Events.Any(e => e.Truncated);
        string inter;
        if (info.InteractionEvent == null) inter = "无 Other_10";
        else if (info.InteractionEvent.Inherited) inter = "交互 " + info.InteractionEvent.Name + "（继承自 " + info.InteractionEvent.OwnerObject + "）";
        else inter = "交互 " + info.InteractionEvent.Name;
        string inh = info.InheritedDialogueLineCount > 0 ? "，其中继承 " + info.InheritedDialogueLineCount + " 行" : "";
        string extra = (mscCount > 0 ? "，msc " + mscCount + " 行" : "") + (argCount > 0 ? "，带参数 " + argCount + " 行" : "")
                     + (truncated ? "，已截断" : "");
        string props = " · 对象: 深度 " + obj.Depth + " · visible " + (obj.Visible ? "是" : "否") + " · solid " + (obj.Solid ? "是" : "否")
                     + " · persistent " + (obj.Persistent ? "是" : "否") + (obj.ParentId != null ? " · 父 " + GameData.Name(obj.ParentId.Name) : "");
        return $"  ·  原版：{inter}，对白 {info.DialogueLineCount} 行（可阅读 {info.DisplayableLineCount} 行；当前房间/坐标可达 {reach}{inh}{extra}）{props}";
    }

    private ObjectRow? SelectedObjectRow()
    {
        int i = _objList.SelectedIndex;
        return i >= 0 && i < _objRows.Count ? _objRows[i] : null;
    }

    private void ShowObjectVanillaViewer(UndertaleGameObject? obj)
    {
        if (obj == null || _vanilla == null || _doc?.Room == null) return;
        string objName = GameData.Name(obj.Name);
        string key = "objview:" + objName + "@" + _doc.RoomName();
        if (!_vanillaCache.TryGetValue(key, out var info))
        {
            try { info = _vanilla.ScanObject(obj, _vanilla.RoomIndex(_doc.Room), float.NaN, float.NaN); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "扫描该对象的原版事件失败：\n" + ex.Message, "扫描失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            _vanillaCache[key] = info;
        }
        try
        {
            using var dlg = new VanillaCodeDialog(this, _vanilla, obj, _vanilla.RoomIndex(_doc.Room), float.NaN, float.NaN, info, null, null, _battles, _doc.RoomName());
            dlg.ShowDialog(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "打开原版事件查看器失败：\n" + ex.Message, "查看失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private VanillaObjectInfo? GetVanillaInfo(UndertaleRoom.GameObject inst)
    {
        if (_vanilla == null || _doc?.Room == null || inst.ObjectDefinition == null) return null;
        // Coordinates are part of the key: reachable dialogue lines are computed from conditions evaluated at the current coordinates, so the cache must be invalidated as soon as the instance moves.
        string key = _doc.RoomName() + "#" + inst.InstanceID + "@" + inst.X + "," + inst.Y;
        if (_vanillaCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var info = _vanilla.ScanObject(inst.ObjectDefinition, _vanilla.RoomIndex(_doc.Room), inst.X, inst.Y);
            _vanillaCache[key] = info;
            return info;
        }
        catch
        {
            _vanillaCache[key] = new VanillaObjectInfo { ObjectName = GameData.Name(inst.ObjectDefinition.Name), Note = "扫描失败" };
            return _vanillaCache[key];
        }
    }

    /// <summary>
    /// Whether the property panel expands "technical details": parent object chain, original event engine names, lang source, msc stats, etc.
    /// Beginners do not see these by default (they only need "who is this, how it triggers, what it says"),
    /// but experts comparing against UTMT must be able to see them with one click, so they are collapsible instead of being removed.
    /// </summary>
    private bool _showTech;

    private void AddVanillaSection(UndertaleRoom.GameObject inst)
    {
        AddSection("原版交互");
        if (_vanilla == null)
        {
            AddReadonly("状态", "（未加载）");
            return;
        }
        var info = GetVanillaInfo(inst);
        if (info == null)
        {
            AddReadonly("状态", "（该实例没有对象定义）");
            return;
        }
        var inter = info.InteractionEvent;
        var allLines = info.Events.SelectMany(e => e.Lines).ToList();
        int reachable = allLines.Count(l => l.Truth != TriTruth.False);
        int mscTotal = allLines.Count(l => l.MscNo > 0);
        int argTotal = allLines.Count(l => l.RequiresArgs);
        int unknownTotal = allLines.Count(l => l.Truth == TriTruth.Unknown);
        bool truncated = info.Events.Any(e => e.Truncated);
        string inhNote = info.InheritedDialogueLineCount > 0 ? "；其中继承 " + info.InheritedDialogueLineCount + " 行" : "";

        // ---- One-line card: answers "what is this, will it talk to me, does it fight, can I change it" first ----
        var cap = CapabilityOf(inst);
        var bits = new List<string>();
        // Category names first describe "how it deals with the player" rather than the engine classification (obj_npc_room's parent chain puts it under "collision",
        // even though it clearly says 824 lines — a beginner seeing "collision" is only confused).
        string kind;
        if (cap.CanBattle) kind = "战斗单位";
        else if (info.DialogueLineCount > 0) kind = "可交互实体（会说话）";
        else
        {
            try { kind = ObjectCategoryInfo.DisplayName(ObjectCategoryRules.Classify(inst.ObjectDefinition)); }
            catch { kind = "实体"; }
        }
        bits.Add(kind);
        bits.Add(inter == null ? "不响应交互键" : HumanText.Event(inter.Name));
        if (info.DialogueLineCount > 0)
            bits.Add("有对白 " + info.DialogueLineCount + " 行（可阅读 " + info.DisplayableLineCount + " 行）");
        else
            bits.Add("没有对白");
        if (cap.CanBattle) bits.Add("可加战斗");
        if (cap.CanDialogue) bits.Add("可加 Neutraled 对话");
        if (cap.CanCutscene) bits.Add("可加 Neutraled 剧情");
        AddHint("这是什么：" + string.Join(" · ", bits) + "。");

        string interText = inter == null
            ? "（这个对象没有 Other_10，玩家按交互键不会有反应）"
            : HumanText.Event(inter.Name)
              + (inter.Inherited ? "（继承自 " + inter.OwnerObject + "）" : "")
              + "  ·  " + inter.Name;
        AddReadonly("玩家怎么触发", interText);

        AddButtonRow("引擎概念", _showTech ? "技术细节 ▾" : "技术细节 ▸", () =>
        {
            _showTech = !_showTech;
            RebuildInspector();
        });

        if (_showTech)
        {
            try { AddReadonly("引擎分类", ObjectCategoryInfo.DisplayName(ObjectCategoryRules.Classify(inst.ObjectDefinition))); }
            catch { }
            if (info.ParentChain.Count > 0) AddReadonly("父对象链", string.Join(" → ", info.ParentChain));
            AddReadonly("事件引擎原名", inter?.Name ?? "（无 Other_10）");
            AddReadonly("文本来源", _vanilla.LangPath == null
                ? "未找到 lang 文件（只显示 key）：" + _vanilla.LangStatus
                : "lang: " + _vanilla.LangPath + "（" + _vanilla.LangEntryCount + " 条）");
        }

        AddReadonly("对白行", info.DialogueLineCount + " 行（可阅读 " + info.DisplayableLineCount + " 行；运行期文本/控制码 " + info.RuntimeTextLineCount + " 行；当前房间/坐标可达 " + reachable + " 行" + inhNote + "）"
            + (truncated ? "  ⚠ 超过 " + VanillaCode.MaxLines + " 行已截断" : ""));
        if (_showTech)
            AddReadonly("文本统计", "msc 旧式文本 " + mscTotal + " 行 · 含参数替换 " + argTotal + " 行 · 未知条件 " + unknownTotal + " 行");
        if (!string.IsNullOrEmpty(info.Note)) AddHint(info.Note);
        var previews = allLines
            .Where(l => l.Truth != TriTruth.False && !l.RuntimeText && !string.IsNullOrWhiteSpace(l.DisplayText))
            .Take(3).Select(l => "· " + (l.MscNo > 0 ? "[msc " + l.MscNo + "] " : "") + (l.RequiresArgs ? "[参数] " : "") + ShortOneLine(l.DisplayText, 46)).ToList();
        if (previews.Count > 0) AddHint("当前条件下的对白预览（点下方按钮看全部）：\n" + string.Join("\n", previews));
        else if (info.DialogueLineCount == 0) AddHint("没有解析到对白：交互事件可能只有非文本逻辑，或文本走未识别的函数（见下方「原版事件…」里的完整反编译代码）。");
        AddButtonRow3("查看原版对话…", () => ShowVanillaViewer(inst, info),
                     "原版事件…", () => ShowVanillaViewer(inst, info),
                     "创建代码…", () => ShowInstanceCode(inst));
    }

    /// <summary>
    /// Context menu "Edit this entity's vanilla interactions": opens the vanilla event viewer directly (decompiled code + dialogue).
    /// This is the entry for "align entity interactions with vanilla" — let the user see how vanilla does it before deciding whether to add Neutraled sidecar content.
    /// </summary>
    private void ShowVanillaInteraction(UndertaleRoom.GameObject inst)
    {
        if (_vanilla == null || _doc?.Room == null) return;
        if (inst?.ObjectDefinition == null)
        {
            MessageBox.Show(this, "这个实例没有对象定义。", "无法查看", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        VanillaObjectInfo info;
        try
        {
            info = _vanilla.ScanObject(inst.ObjectDefinition, _vanilla.RoomIndex(_doc.Room), inst.X, inst.Y);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "解析原版交互失败：\n" + ex.Message, "查看失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        ShowVanillaViewer(inst, info);
    }

    private void ShowVanillaViewer(UndertaleRoom.GameObject inst, VanillaObjectInfo info)
    {
        if (_vanilla == null || _doc?.Room == null || inst.ObjectDefinition == null) return;
        try
        {
            using var dlg = new VanillaCodeDialog(this, _vanilla, inst.ObjectDefinition, _vanilla.RoomIndex(_doc.Room), inst.X, inst.Y, info, inst.CreationCode, inst.PreCreateCode, _battles, _doc.RoomName());
            dlg.ShowDialog(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "打开原版事件查看器失败：\n" + ex.Message, "查看失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowInstanceCode(UndertaleRoom.GameObject inst)
    {
        if (_vanilla == null) return;
        string objName = GameData.Name(inst.ObjectDefinition?.Name);
        if (inst.CreationCode != null)
        {
            VanillaCodeDialog.ShowCode(this, "实例创建代码 — " + objName, _vanilla.Decompile(inst.CreationCode) ?? "（反编译不可用）",
                _battles, inst.CreationCode.Name?.Content, objName, "Create", _doc?.RoomName());
            return;
        }
        if (inst.PreCreateCode != null)
        {
            VanillaCodeDialog.ShowCode(this, "实例预创建代码 — " + objName, _vanilla.Decompile(inst.PreCreateCode) ?? "（反编译不可用）",
                _battles, inst.PreCreateCode.Name?.Content, objName, "PreCreate", _doc?.RoomName());
            return;
        }
        if (_doc?.Room?.CreationCodeId != null)
        {
            var rc = _doc.Room.CreationCodeId;
            if (rc != null)
            {
                VanillaCodeDialog.ShowCode(this, "房间创建代码 — " + _doc.RoomName(), _vanilla.Decompile(rc) ?? "（反编译不可用）",
                    _battles, rc.Name?.Content, null, "Create", _doc.RoomName());
                return;
            }
        }
        MessageBox.Show(this, "此实例没有创建代码或预创建代码，房间也没有创建代码。", "创建代码", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static string ShortOneLine(string s, int max)
    {
        s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length <= max ? s : s.Substring(0, max) + "…";
    }

    private void AddSection(string text)
    {
        var lbl = new Label
        {
            Text = text.ToUpperInvariant(),
            AutoSize = false,
            Height = 24,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            ForeColor = Theme.Accent,
            BackColor = Color.Transparent,
            Font = SectionFont,
            Margin = new Padding(10, 10, 10, 2),
        };
        AddRow(lbl, 2);
    }

    private void AddHint(string text)
    {
        var lbl = new Label
        {
            Text = text,
            AutoSize = false,
            Height = 54,
            Dock = DockStyle.Fill,
            ForeColor = Theme.TextDim,
            BackColor = Color.Transparent,
            Font = Theme.UI(8.5f),
            Margin = new Padding(10, 6, 10, 6),
        };
        AddRow(lbl, 2);
    }

    private void AddSpan(Control c)
    {
        c.Dock = DockStyle.Fill;
        c.Margin = new Padding(10, 4, 10, 4);
        AddRow(c, 2);
    }

    private void AddReadonly(string label, string value)
    {
        var tb = new TextBox
        {
            Text = value,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Bg1,
            ForeColor = Theme.TextDim,
            Font = Theme.Mono(8.5f),
            TabStop = false,
        };
        AddField(label, tb);
    }

    private void AddNumberField(string label, int value, Action<int> commit)
    {
        var tb = new TextBox { Text = value.ToString(), AccessibleName = label };
        Theme.StyleTextBox(tb);
        tb.Leave += (s, e) => { if (int.TryParse(tb.Text.Trim(), out int v) && v != value) commit(v); else tb.Text = value.ToString(); };
        tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; tb.Parent?.Focus(); } };
        AddField(label, tb);
    }

    private void AddFloatField(string label, float value, Action<float> commit)
    {
        var tb = new TextBox { Text = value.ToString("0.###"), AccessibleName = label };
        Theme.StyleTextBox(tb);
        tb.Leave += (s, e) =>
        {
            if (float.TryParse(tb.Text.Trim(), out float v) && Math.Abs(v - value) > 0.0001f) commit(v);
            else tb.Text = value.ToString("0.###");
        };
        tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; tb.Parent?.Focus(); } };
        AddField(label, tb);
    }

    private void AddButtonRow(string label, string text, Action onClick, string? disabledReason = null)
    {
        var b = new Button { Text = text, Height = 26, Dock = DockStyle.Fill };
        Theme.StyleButton(b);
        b.Click += (s, e) => onClick();
        if (!string.IsNullOrWhiteSpace(disabledReason))
        {
            // Capability limits: a disabled button explains the reason in a ToolTip (the button stays visible so the user understands why it cannot be clicked).
            b.Enabled = false;
            b.AccessibleDescription = disabledReason;
            _entityTip.SetToolTip(b, "不可用：" + disabledReason);
        }
        AddField(label, b);
    }

    /// <summary>Put the three buttons on one row (the property panel is narrow; three stacked rows would push the last two below the AutoScroll area).</summary>
    private void AddButtonRow3(string t1, Action a1, string t2, Action a2, string t3, Action a3)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Theme.Bg1,
            Margin = new Padding(0),
            Height = 30,
        };
        for (int i = 0; i < 3; i++) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        var buttons = new[]
        {
            new Button { Text = t1, Dock = DockStyle.Fill, Height = 26, Margin = new Padding(0, 0, 3, 0) },
            new Button { Text = t2, Dock = DockStyle.Fill, Height = 26, Margin = new Padding(3, 0, 3, 0) },
            new Button { Text = t3, Dock = DockStyle.Fill, Height = 26, Margin = new Padding(3, 0, 0, 0) },
        };
        var actions = new Action[] { a1, a2, a3 };
        for (int i = 0; i < 3; i++)
        {
            Theme.StyleButton(buttons[i]);
            int idx = i;
            buttons[i].Click += (s, e) => actions[idx]();
            row.Controls.Add(buttons[i], i, 0);
        }
        AddSpan(row);
    }

    private void AddColorField(string label, uint value, Action<uint> commit)
    {
        var tb = new TextBox { Text = $"#{value & 0xFFFFFF:X6}", AccessibleName = label };
        Theme.StyleTextBox(tb);
        tb.Leave += (s, e) =>
        {
            var txt = tb.Text.Trim().TrimStart('#');
            if (uint.TryParse(txt, System.Globalization.NumberStyles.HexNumber, null, out uint v))
            {
                uint full = 0xFF000000u | (v & 0xFFFFFFu);
                if (full != value) commit(full);
            }
            else tb.Text = $"#{value & 0xFFFFFF:X6}";
        };
        AddField(label, tb);
    }

    // ------------------------------------------------ multi-select bulk properties (P0-5)
    // In a multi-selection the property panel used to be read-only. Here X/Y/scale/rotation/color/layer each get an input box:
    //  · all values equal → prefill that value; different → leave empty + placeholder "(multiple values)"; an empty box on blur is not committed (the user did not touch this field).
    //  · every commit goes through EditorDocument.SetAll: writes only this field and pushes only one undo, without incidentally overwriting other fields.
    //  · RebuildInspector must be deferred with BeginInvoke — destroying the losing-focus input box synchronously inside the Leave event throws.

    private TextBox AddBatchTextBox(string label, string text, bool mixed)
    {
        var tb = new TextBox { Text = text, AccessibleName = label };
        Theme.StyleTextBox(tb);
        if (mixed) tb.PlaceholderText = "(多个值)";
        AddField(label, tb);
        return tb;
    }

    /// <summary>Restores a bulk input box to "untouched" (mixed values → cleared and the placeholder restored).</summary>
    private static void RevertBatchText(TextBox tb, bool uniform, string uniformText)
    {
        if (uniform) { tb.Text = uniformText; return; }
        tb.Text = "";
        tb.PlaceholderText = "(多个值)";
    }

    private void AddBatchNumberField(string label, Func<UndertaleRoom.GameObject, int> get,
        Action<UndertaleRoom.GameObject, int> set, string messageFormat)
    {
        // Snapshot: the panel may lose focus after the selection changed (rebuild / selection switch); at that point the value must not be written to the new selection.
        var selection = _doc!.Selection.ToList();
        bool uniform = EditorDocument.TryGetUniform(selection, get, out int value);
        string display = value.ToString();
        var tb = AddBatchTextBox(label, uniform ? display : "", !uniform);
        tb.Leave += (s, e) =>
        {
            string text = tb.Text.Trim();
            if (text.Length == 0) { if (uniform) tb.Text = display; return; }   // mixed values + empty box = no commit
            if (!int.TryParse(text, out int v)) { RevertBatchText(tb, uniform, display); return; }
            if (uniform && v == value) return;                                  // no change, no undo entry
            CommitBatchEdit(() => _doc.SetAll(selection, get, set, v), messageFormat);
        };
        tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; tb.Parent?.Focus(); } };
    }

    private void AddBatchFloatField(string label, Func<UndertaleRoom.GameObject, float> get,
        Action<UndertaleRoom.GameObject, float> set, string messageFormat)
    {
        var selection = _doc!.Selection.ToList();   // snapshot, same rationale as AddBatchNumberField
        bool uniform = EditorDocument.TryGetUniform(selection, get, out float value);
        string display = value.ToString("0.###");
        var tb = AddBatchTextBox(label, uniform ? display : "", !uniform);
        tb.Leave += (s, e) =>
        {
            string text = tb.Text.Trim();
            if (text.Length == 0) { if (uniform) tb.Text = display; return; }
            if (!float.TryParse(text, out float v)) { RevertBatchText(tb, uniform, display); return; }
            if (uniform && Math.Abs(v - value) <= 0.0001f) return;
            CommitBatchEdit(() => _doc.SetAll(selection, get, set, v), messageFormat);
        };
        tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; tb.Parent?.Focus(); } };
    }

    /// <summary>Colors are entered as #RRGGBB (without # is also accepted); the alpha channel is always filled with FF — consistent with the color picker for single selection.</summary>
    private void AddBatchColorField(string label, Func<UndertaleRoom.GameObject, uint> get,
        Action<UndertaleRoom.GameObject, uint> set, string messageFormat)
    {
        var selection = _doc!.Selection.ToList();   // snapshot, same rationale as AddBatchNumberField
        bool uniform = EditorDocument.TryGetUniform(selection, get, out uint value);
        string display = $"#{value & 0xFFFFFF:X6}";
        var tb = AddBatchTextBox(label, uniform ? display : "", !uniform);
        tb.Leave += (s, e) =>
        {
            string text = tb.Text.Trim().TrimStart('#');
            if (text.Length == 0) { if (uniform) tb.Text = display; return; }
            if (!uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out uint v))
            {
                RevertBatchText(tb, uniform, display);
                return;
            }
            uint full = 0xFF000000u | (v & 0xFFFFFFu);
            if (uniform && full == value) return;
            CommitBatchEdit(() => _doc.SetAll(selection, get, set, full), messageFormat);
        };
        tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; tb.Parent?.Focus(); } };
    }

    /// <summary>
    /// Bulk layer move: move all selected instances to one instance layer (keeping InstanceID, matching the layer-move semantics of RoomPatchApply).
    /// The first dropdown item "(unchanged)" ensures a panel rebuild does not accidentally trigger a layer move.
    /// </summary>
    private void AddBatchLayerField(string messageFormat)
    {
        var layers = _doc?.Room?.Layers.Where(l => l.InstancesData?.Instances != null).ToList()
                     ?? new List<UndertaleRoom.Layer>();
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Theme.Bg2,
            ForeColor = Theme.Text,
            AccessibleName = "目标图层",
        };
        combo.Items.Add("(保持不变)");
        foreach (var l in layers) combo.Items.Add(GameData.Name(l.LayerName));
        combo.SelectedIndex = 0;
        combo.SelectedIndexChanged += (s, e) =>
        {
            int idx = combo.SelectedIndex - 1;
            if (idx < 0 || idx >= layers.Count || _doc?.Room == null) return;
            int n = _doc.MoveSelectionToLayer(layers[idx]);
            if (n == 0)
            {
                _statusLeft.Text = "所选实例已经在这个图层里";
                BeginInvoke(new Action(RebuildInspector));
                return;
            }
            _canvas.RefreshRoom();
            UpdateTitle();
            _statusLeft.Text = string.Format(messageFormat, n);
            BeginInvoke(new Action(RebuildInspector));
        };
        AddField("目标图层", combo);
    }

    /// <summary>Unified commit point for bulk fields: n==0 means all already have that value (no undo, no refresh).</summary>
    private void CommitBatchEdit(Func<int> apply, string messageFormat)
    {
        if (_doc?.Room == null) return;
        int n = apply();
        if (n == 0) return;
        _canvas.RefreshRoom();
        UpdateTitle();
        _statusLeft.Text = string.Format(messageFormat, n);
        BeginInvoke(new Action(RebuildInspector));
    }

    private void ApplyInstance(UndertaleRoom.GameObject inst, Action act)
    {
        if (_doc?.Room == null) return;
        _doc.PushUndo();
        act();
        _doc.MarkDirty(_doc.RoomName());
        _doc.InvalidateRender(_doc.RoomName());
        _canvas.RefreshRoom();
        UpdateTitle();
    }

    private void ApplyRoom(Action<UndertaleRoom> act)
    {
        if (_doc?.Room == null) return;
        _doc.PushUndo();
        act(_doc.Room);
        _doc.MarkDirty(_doc.RoomName());
        _doc.InvalidateRender(_doc.RoomName());
        _canvas.RefreshRoom();
        UpdateTitle();
    }

    /// <summary>Align/distribute of selected instances (the bounding box is computed in EditorDocument; here only the refresh and the status bar are handled).</summary>
    private void ApplyAlign(EditorDocument.AlignMode mode, string label)
    {
        if (_doc?.Room == null) return;
        int moved = _doc.AlignSelection(mode);
        if (moved == 0)
        {
            _statusLeft.Text = "对齐/分布：实例已在目标位置，没有移动";
            RebuildInspector();
            return;
        }
        _canvas.RefreshRoom();
        RebuildInspector();
        UpdateTitle();
        _statusLeft.Text = $"已{label} {moved} 个实例";
    }

    /// <summary>
    /// Room size. It used to go through ApplyRoom and change room.Width/Height directly: undo/dirty flags were updated, but the "320×240" of the room list on the left,
    /// the status bar and the property panel did not follow, so users thought the change had failed. Now everything goes through
    /// EditorDocument.SetRoomSize and those three places are refreshed.
    /// </summary>
    private void ApplyRoomSize(int? width, int? height)
    {
        var room = _doc?.Room;
        if (_doc == null || room == null) return;
        uint w = width.HasValue ? (uint)Math.Clamp(width.Value, 16, 10000) : room.Width;
        uint h = height.HasValue ? (uint)Math.Clamp(height.Value, 16, 10000) : room.Height;
        if (!_doc.SetRoomSize(w, h))
        {
            // No change (or invalid input): restore the box to the real value.
            // The losing-focus text box cannot be destroyed immediately inside the Leave event, so the property panel rebuild is deferred.
            if (IsHandleCreated) BeginInvoke((Action)RebuildInspector);
            return;
        }
        _canvas.RefreshRoom();
        RebuildRoomList();
        UpdateTitle();
        UpdateStatus();
        if (IsHandleCreated) BeginInvoke((Action)RebuildInspector);
    }

    private void ApplySprite(Action<UndertaleRoom.SpriteInstance> act)
    {
        if (_doc?.Room == null || _doc.SelectedSprite == null) return;
        _doc.UpdateSelectedSprite(act);
        _canvas.RefreshRoom();
        UpdateTitle();
        UpdateStatus();
    }

    private void ApplyTile(Action<UndertaleRoom.Tile> act)
    {
        if (_doc?.Room == null || _doc.SelectedTile == null) return;
        _doc.PushUndo();
        act(_doc.SelectedTile);
        _doc.MarkDirty(_doc.RoomName());
        _canvas.RefreshRoom();
        RebuildTileList();
        UpdateTitle();
        UpdateStatus();
    }

    private static string LayerKindText(UndertaleRoom.Layer layer) => layer.LayerType switch
    {
        UndertaleRoom.LayerType.Instances => "实例",
        UndertaleRoom.LayerType.Background => "背景",
        UndertaleRoom.LayerType.Assets => "资源/图块",
        UndertaleRoom.LayerType.Tiles => "瓦片(GMS2)",
        UndertaleRoom.LayerType.Path => "路径",
        UndertaleRoom.LayerType.Path2 => "路径2",
        UndertaleRoom.LayerType.Effect => "效果",
        _ => layer.LayerType.ToString(),
    };

    private void ApplyLayerDepth(UndertaleRoom.Layer layer, int depth)
    {
        if (_doc?.SetLayerDepth(layer, depth) != true) return;
        AfterLayerPropChanged($"图层深度：{GameData.Name(layer.LayerName)} -> {depth}");
    }

    private void ApplyLayerOffset(UndertaleRoom.Layer layer, float x, float y)
    {
        if (_doc?.SetLayerOffset(layer, x, y) != true) return;
        AfterLayerPropChanged($"图层偏移：{GameData.Name(layer.LayerName)} ({x}, {y})");
    }

    private void ApplyLayerVisible(UndertaleRoom.Layer layer, bool visible)
    {
        if (_doc?.SetLayerVisible(layer, visible) != true) return;
        AfterLayerPropChanged($"{GameData.Name(layer.LayerName)}：{(visible ? "显示" : "隐藏")}");
    }

    private void ApplyBackgroundProps(UndertaleRoom.Layer layer, bool? visible = null, bool? tiledH = null,
        bool? tiledV = null, bool? stretch = null, uint? color = null)
    {
        if (_doc?.SetBackgroundProps(layer, visible, tiledH, tiledV, stretch, color) != true) return;
        AfterLayerPropChanged($"背景层属性：{GameData.Name(layer.LayerName)}");
    }

    private void AddBackgroundToggle(UndertaleRoom.Layer layer, string text, bool value,
        Action<UndertaleRoom.Layer, bool> apply)
    {
        var cb = new CheckBox
        {
            Text = text, Checked = value, ForeColor = Theme.Text,
            BackColor = Theme.Bg1, FlatStyle = FlatStyle.Flat,
        };
        cb.CheckedChanged += (s, e) => apply(layer, cb.Checked);
        AddSpan(cb);
    }

    private void AfterLayerPropChanged(string status)
    {
        _canvas.RefreshRoom();
        RebuildLayers();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = status;
    }

    // ---------------------------------------------------------------- actions

    private void DoUndo()
    {
        if (_doc?.Undo() == true)
        {
            _canvas.RefreshRoom();
            RebuildRoomList();   // Undo may restore the room size/name, so the "320×240" in the left list must come back with it
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            _statusLeft.Text = "已撤销";
        }
    }

    private void DoRedo()
    {
        if (_doc?.Redo() == true)
        {
            _canvas.RefreshRoom();
            RebuildRoomList();   // Redo may likewise change the room size/name
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            _statusLeft.Text = "已重做";
        }
    }

    private void DeleteSelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.TileSelectionCount > 0)
        {
            int removed = _doc.DeleteTileSelection();
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = removed > 0 ? $"已删除 {removed} 个图块" : "没有可删除的图块";
            return;
        }
        if (_doc.NativeSelectionCount > 0)
        {
            int removed = _doc.DeleteNativeTileSelection();
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = removed > 0 ? $"已删除 {removed} 个原生图块" : "没有可删除的原生图块";
            return;
        }
        if (_doc.SelectedNativeTile != null)
        {
            int removed = _doc.DeleteSelectedNativeTile();
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = removed > 0 ? "已删除原生图块" : "没有可删除的图块";
            return;
        }
        if (_doc.SelectedSprite != null)
        {
            bool removed = _doc.DeleteSelectedSprite();
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = removed ? "已删除精灵实例" : "没有可删除的精灵实例";
            return;
        }
        if (_doc.SelectedTile != null)
        {
            var tile = _doc.SelectedTile;
            _doc.PushUndo();
            RoomEdit.RemoveTile(_doc.Room, tile);
            _doc.SelectTile(null);
            _doc.MarkDirty(_doc.RoomName());
            _canvas.RefreshRoom();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = "已删除图块";
            return;
        }
        if (_doc.Selection.Count == 0) return;
        int n = _doc.DeleteSelectedInstances();
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        RebuildTileList();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = n > 0 ? $"已删除 {n} 个实例" : "没有可删除的实例";
    }

    private void SelectAllInstances()
    {
        if (_doc?.Room == null) return;
        if (_canvas.Tool == EditorTool.TileSelect)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "当前房间没有图块图层"; return; }
            if (NativeTiles.IsNative(layer))
            {
                int nn = _doc.SelectAllNativeTiles(layer);
                _canvas.Invalidate();
                _statusLeft.Text = $"已全选 {nn} 个原生图块";
                return;
            }
            int n = _doc.SelectAllTiles(layer);
            _canvas.Invalidate();
            _statusLeft.Text = $"已全选 {n} 个图块";
            return;
        }
        _doc.SelectMany(RoomEdit.AllInstances(_doc.Room).Select(t => t.Inst), false);
        _statusLeft.Text = $"已全选 {_doc.Selection.Count} 个实例";
    }

    /// <summary>Layer used for tile selection/editing: the target layer itself if it is a tile layer, otherwise the room's first tile layer.</summary>
    private UndertaleRoom.Layer? TileEditLayer()
    {
        var target = _canvas.TargetLayer;
        if (target != null && (target.AssetsData?.LegacyTiles != null || NativeTiles.IsNative(target))) return target;
        return _doc?.Room != null
            ? RoomEdit.TilesLayer(_doc.Room) ?? _doc.Room.Layers.OrderBy(l => l.LayerDepth).FirstOrDefault(NativeTiles.IsNative)
            : null;
    }

    private void InvertSelection()
    {
        if (_doc?.Room == null) return;
        if (_canvas.Tool == EditorTool.TileSelect)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "当前房间没有图块图层"; return; }
            if (NativeTiles.IsNative(layer))
            {
                var refs = new List<NativeTileRef>();
                foreach (var c in NativeTiles.Cells(layer))
                {
                    if (NativeTiles.TileId(NativeTiles.Get(layer, c.X, c.Y)) == 0) continue;
                    var r = new NativeTileRef(layer, c.X, c.Y);
                    if (!_doc.IsNativeSelected(r)) refs.Add(r);
                }
                _doc.SetNativeSelection(refs, false);
                _canvas.Invalidate();
                _statusLeft.Text = $"已反选，当前选中 {_doc.NativeSelectionCount} 个原生图块";
                return;
            }
            var keep = _doc.TileSelection.Where(t => !RoomEdit.AllTilesInLayer(layer).Contains(t)).ToList();
            _doc.SetTileSelection(keep, false);
            _canvas.Invalidate();
            _statusLeft.Text = $"已反选，当前选中 {_doc.TileSelectionCount} 个图块";
            return;
        }
        _doc.InvertSelection();
        _statusLeft.Text = $"已反选，当前选中 {_doc.Selection.Count} 个实例";
    }

    private void CopySelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeSelectionCount > 0)
        {
            int nn = _doc.CopyNativeSelection();
            _statusLeft.Text = nn > 0 ? $"已复制 {nn} 个原生图块" : "没有选中原生图块可复制";
            return;
        }
        if (_doc.TileSelectionCount > 0)
        {
            int tn = _doc.CopyTileSelection();
            _statusLeft.Text = tn > 0 ? $"已复制 {tn} 个图块" : "没有选中图块可复制";
            return;
        }
        int n = _doc.CopySelection();
        _pasteSerial = 0;
        _statusLeft.Text = n > 0 ? $"已复制 {n} 个实例" : "没有选中实例可复制";
    }

    private void CutSelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeSelectionCount > 0)
        {
            int nn = _doc.CutNativeSelection();
            if (nn == 0) { _statusLeft.Text = "没有选中原生图块可剪切"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"已剪切 {nn} 个原生图块";
            return;
        }
        if (_doc.TileSelectionCount > 0)
        {
            int tn = _doc.CutTileSelection();
            if (tn == 0) { _statusLeft.Text = "没有选中图块可剪切"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"已剪切 {tn} 个图块";
            return;
        }
        int n = _doc.CutSelection();
        _pasteSerial = 0;
        if (n == 0) { _statusLeft.Text = "没有选中实例可剪切"; return; }
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        RebuildTileList();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = $"已剪切 {n} 个实例";
    }

    private void PasteClipboard()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeClipboardCount > 0)
        {
            var nlayer = TileEditLayer();
            if (nlayer == null || !NativeTiles.IsNative(nlayer))
            {
                _statusLeft.Text = "原生图块只能粘贴到原生 Tiles 图层（先选中一个原生图层）";
                return;
            }
            if (!NativeTileEdit.SnapCell(nlayer, _canvas.LastWorld, out var ncell))
            {
                _statusLeft.Text = "粘贴失败：光标不在该原生图层范围内";
                return;
            }
            int ncx = ncell.X, ncy = ncell.Y;
            int pn = _doc.PasteNativeTiles(nlayer, ncx, ncy);
            if (pn == 0) { _statusLeft.Text = "粘贴失败：原生图块剪贴板为空"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"已粘贴 {pn} 个原生图块（{ncx}, {ncy}）";
            return;
        }
        if (_doc.TileClipboardCount > 0)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "粘贴失败：当前房间没有图块图层"; return; }
            var cell = _doc.TileClipboardCellSize;
            var anchor = RoomEdit.SnapToTileCell(cell, _canvas.LastWorld);
            var pasted = _doc.PasteTiles(layer, anchor.X, anchor.Y);
            if (pasted.Count == 0) { _statusLeft.Text = "粘贴失败：图块剪贴板为空"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"已粘贴 {pasted.Count} 个图块（{anchor.X}, {anchor.Y}）";
            return;
        }
        if (_doc.ClipboardCount == 0) { _statusLeft.Text = "剪贴板为空（先 Ctrl+C 复制实例或图块）"; return; }
        int step = Math.Max(1, _canvas.GridSize);
        _pasteSerial++;
        var created = _doc.PasteClipboard(step * _pasteSerial, step * _pasteSerial);
        if (created.Count == 0) { _statusLeft.Text = "粘贴失败：当前房间没有实例图层"; return; }
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = $"已粘贴 {created.Count} 个实例（偏移 {step * _pasteSerial}px）";
    }

    private void DuplicateSelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeSelectionCount > 0)
        {
            var nlayer = _doc.NativeSelection[0].Layer;
            var first = _doc.NativeSelection[0];
            int cn = _doc.CopyNativeSelection();
            if (cn == 0) { _statusLeft.Text = "没有选中原生图块可再制"; return; }
            int dn = _doc.PasteNativeTiles(nlayer, first.X + 1, first.Y + 1);
            if (dn == 0) { _statusLeft.Text = "再制失败"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"已再制 {dn} 个原生图块";
            return;
        }
        if (_doc.TileSelectionCount > 0)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "当前房间没有图块图层"; return; }
            var cell = _doc.TileClipboardCellSize;
            int n = _doc.CopyTileSelection();
            if (n == 0) { _statusLeft.Text = "没有选中图块可再制"; return; }
            // Duplicate offset by one tile size (the first tile's size) so the copy does not exactly overlap the original tile.
            var first = _doc.TileSelection[0];
            var dup = _doc.PasteTiles(layer, first.X + (int)MathF.Round(cell.Width), first.Y + (int)MathF.Round(cell.Height));
            if (dup.Count == 0) { _statusLeft.Text = "再制失败"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"已再制 {dup.Count} 个图块";
            return;
        }
        int step = Math.Max(1, _canvas.GridSize);
        var createdInst = _doc.DuplicateSelection(step, step);
        var created = createdInst;
        if (created.Count == 0) { _statusLeft.Text = "没有选中实例可再制"; return; }
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = $"已再制 {created.Count} 个实例（偏移 {step}px）";
    }

    private void Nudge(int dx, int dy)
    {
        if (_doc?.Room == null) return;
        if (_doc.TileSelectionCount > 0)
        {
            _doc.PushUndo();
            foreach (var t in _doc.TileSelection)
            {
                t.X += dx;
                t.Y += dy;
            }
            _doc.MarkDirty(_doc.RoomName());
            _doc.InvalidateRender(_doc.RoomName());
            _canvas.RefreshRoom();
            UpdateTitle();
            return;
        }
        if (_doc.Selection.Count == 0) return;
        _doc.PushUndo();
        foreach (var inst in _doc.Selection)
        {
            inst.X += dx;
            inst.Y += dy;
        }
        _doc.MarkDirty(_doc.RoomName());
        _doc.InvalidateRender(_doc.RoomName());
        _canvas.RefreshRoom();
        UpdateTitle();
    }

    private void ToggleLayerVisible(UndertaleRoom.Layer layer)
    {
        if (_doc?.Room == null) return;
        if (!_doc.SetLayerVisible(layer, !layer.IsVisible)) return;
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        _statusLeft.Text = $"{GameData.Name(layer.LayerName)}：{(layer.IsVisible ? "显示" : "隐藏")}";
    }

    // ------------------------------------------------ layer lock / batch visibility (P1-1/P1-2)

    private void ToggleLayerLocked(UndertaleRoom.Layer layer)
    {
        if (_doc?.Room == null) return;
        bool locked = _doc.ToggleLayerLocked(layer);
        // Locking prunes the existing selection on that layer (see EditorDocument.PruneSelectionInLayer),
        // so the list / property panel / status bar must all be refreshed, not just the icon repainted.
        _layerList.Invalidate();
        RebuildInspector();
        UpdateSelectionStatus();
        SetStatusLine(locked
            ? $"{GameData.Name(layer.LayerName)}：已锁定（该层不再响应选择 / 拖动 / 擦除 / 放置）"
            : $"{GameData.Name(layer.LayerName)}：已解锁");
    }

    /// <summary>
    /// P0-6b: enabled state of "Learn auto-stitch rules from selection…". Disabled, with the reason explained, when there is no native tile layer or the layer is still empty;
    /// otherwise a click that does nothing makes users think the feature is broken.
    /// </summary>
    private void SyncLearnAutoTileItem()
    {
        if (_learnAutoTileItem == null) return;
        var room = _doc?.Room;
        if (room == null)
        {
            _learnAutoTileItem.Enabled = false;
            _learnAutoTileItem.ToolTipText = "先打开一个 data.win 里的房间。";
            return;
        }
        int nativeLayers = 0, filledLayers = 0;
        foreach (var layer in room.Layers)
        {
            if (!NativeTiles.IsNative(layer)) continue;
            nativeLayers++;
            // Only the "has content" boolean is needed, so scan with early exit: CountNonZero in a large room would count every cell of every layer,
            // and this method hangs off UpdateStatus (it runs on every selection change).
            if (LayerHasAnyTile(layer)) filledLayers++;
        }
        _learnAutoTileItem.Enabled = filledLayers > 0;
        _learnAutoTileItem.ToolTipText = filledLayers > 0
            ? "用当前房间的原生瓦片布局反推邻接规则：选中一块区域（不选 = 整层），只把出现频率达到阈值的邻接关系写成约束。" +
              "学到的规则写进 tileset 的规则 JSON，之后打开「自动拼接」才生效。"
            : nativeLayers == 0
                ? "当前房间没有原生瓦片层（LayerType.Tiles）：自动拼接规则只能从 GMS2 tileset 图层学习。" +
                  "先在「房间 → 图层 → 新建瓦片层」里加一层，并画上图块。"
                : "当前房间的原生瓦片层还是空的：先画一小块图块（或粘贴一块布局），再回来学习。";
    }

    /// <summary>Whether a layer has at least one non-empty native tile (returns on the first hit instead of counting everything).</summary>
    private static bool LayerHasAnyTile(UndertaleRoom.Layer layer)
    {
        var rows = layer.TilesData?.TileData;
        if (rows == null) return false;
        foreach (var row in rows)
        {
            if (row == null) continue;
            foreach (uint value in row)
            {
                if ((value & 0x0FFFFFFFu) != 0) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// P0-6b: treat the current room (layers of the same tileset) as samples and infer "center tile → 8-neighborhood constraints" rules.
    /// The selection comes from the native tile selection (bounding box of multiple cells); with nothing selected the whole layer is scanned. Learning thresholds are adjustable in the dialog,
    /// and each rule's confidence and sample count are written into the JSON.
    /// </summary>
    private void LearnAutoTileFromSelection()
    {
        var room = _doc?.Room;
        if (room == null)
        {
            SetStatusLine("没有打开房间");
            return;
        }
        // Primary tileset: if a native cell is selected, use the layer of that cell; otherwise take the first native tile layer with content.
        UndertaleRoom.Layer? main = null;
        if (_doc!.NativeSelectionCount > 0) main = _doc.NativeSelection[0].Layer;
        if (main == null || !NativeTiles.IsNative(main))
        {
            main = room.Layers.FirstOrDefault(l => NativeTiles.IsNative(l) && NativeTiles.CountNonZero(l) > 0)
                   ?? room.Layers.FirstOrDefault(l => NativeTiles.IsNative(l));
        }
        if (main == null)
        {
            SetStatusLine("当前房间没有原生瓦片层，无法学习自动拼接规则");
            return;
        }
        var background = main.TilesData?.Background;
        // A room may contain several tilesets: rules are stored per tileset, so learning uses only layers of the same tileset.
        var layers = room.Layers
            .Where(l => NativeTiles.IsNative(l) && ReferenceEquals(l.TilesData!.Background, background))
            .ToList();
        if (layers.Count == 0)
        {
            SetStatusLine("没有可学习的原生瓦片层");
            return;
        }
        Rectangle? rect = null;
        if (_doc.NativeSelectionCount > 0)
        {
            var cells = _doc.NativeSelection
                .Where(r => r.Layer != null && ReferenceEquals(r.Layer.TilesData?.Background, background))
                .ToList();
            if (cells.Count > 0)
            {
                int minX = cells.Min(c => c.X), minY = cells.Min(c => c.Y);
                int maxX = cells.Max(c => c.X), maxY = cells.Max(c => c.Y);
                rect = new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
            }
        }
        string key = AutoTile.TilesetKey(background);
        string savePath = AutoTile.RulePath(key, FileRole.FindGameRoot());
        var set = AutoTile.Load(key, FileRole.FindGameRoot());
        using var dlg = new AutoTileLearnDialog(layers, rect, key, set, savePath);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        // The rule file changed: the canvas's cached old rule table must be invalidated, otherwise the new rules are only picked up after a restart.
        _canvas.InvalidateAutoTileCache();
        string where = dlg.SavedPath ?? savePath;
        SetStatusLine($"已保存 {dlg.SavedRuleCount} 条自动拼接规则：{where}",
            $"规则文件：{where}\r\n勾选「视图 → 自动拼接（落笔后按规则补邻域空格）」后落笔生效。");
        UpdateToolStatus();
    }

    /// <summary>View menu "Lock all layers / Unlock all layers": batch locking for the whole room; only affects editor interaction, never changes data.win.</summary>
    private void SetAllLayersLocked(bool locked)
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("没有打开房间");
            return;
        }
        int changed = _doc.SetAllLayersLocked(locked);
        // Locking prunes the selection on those layers (EditorDocument.SetAllLayersLocked → PruneSelectionInLayer),
        // so the list icons, property panel and status bar must all be refreshed.
        _layerList.Invalidate();
        RebuildInspector();
        UpdateSelectionStatus();
        SetStatusLine(locked
            ? $"已锁定 {changed} 个图层（画布上不再响应选择 / 拖动 / 擦除 / 放置）"
            : changed > 0 ? $"已解锁 {changed} 个图层" : "没有锁定的图层");
        UpdateStatus();
    }

    /// <summary>Clicking "Show all tile layers / Show all instance layers" in the View menu: all visible → hide all, otherwise show all.</summary>
    private void ToggleLayerGroupVisibility(bool tileLayers)
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("没有打开房间");
            return;
        }
        Func<UndertaleRoom.Layer, bool> predicate = tileLayers ? EditorDocument.IsTileLayer : EditorDocument.IsInstanceLayer;
        var (total, hidden) = EditorDocument.CountLayerVisibility(_doc.Room, predicate);
        if (total == 0)
        {
            SetStatusLine(tileLayers ? "当前房间没有图块层" : "当前房间没有实例层");
            return;
        }
        bool makeVisible = hidden > 0;
        int changed = _doc.SetLayersVisible(predicate, makeVisible);
        if (changed > 0)
        {
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
        }
        SyncLayerVisibilityMenu();
        SetStatusLine(string.Format("{0}：{1} {2} 个（共 {3} 个）",
            tileLayers ? "图块层" : "实例层", makeVisible ? "已显示" : "已隐藏", changed, total));
        UpdateStatus();
    }

    /// <summary>Layer list context menu "Show all layers / Hide all layers": leaves lock state alone, only bulk-changes IsVisible.</summary>
    private void SetAllLayersVisible(bool visible)
    {
        if (_doc?.Room == null) return;
        int changed = _doc.SetLayersVisible(null, visible);
        if (changed > 0)
        {
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
        }
        SyncLayerVisibilityMenu();
        SetStatusLine(visible ? $"已显示 {changed} 个图层" : $"已隐藏 {changed} 个图层");
        UpdateStatus();
    }

    /// <summary>Syncs the check state and availability of the two checkbox menu items from "are all layers of that type visible" (recomputed whenever the View menu opens).</summary>
    private void SyncLayerVisibilityMenu()
    {
        if (_miShowTileLayers == null || _miShowInstanceLayers == null) return;
        var room = _doc?.Room;
        var tile = EditorDocument.CountLayerVisibility(room, EditorDocument.IsTileLayer);
        var inst = EditorDocument.CountLayerVisibility(room, EditorDocument.IsInstanceLayer);
        _miShowTileLayers.Checked = tile.Total > 0 && tile.Hidden == 0;
        _miShowTileLayers.Enabled = room != null && tile.Total > 0;
        _miShowInstanceLayers.Checked = inst.Total > 0 && inst.Hidden == 0;
        _miShowInstanceLayers.Enabled = room != null && inst.Total > 0;
    }

    /// <summary>P1-11 persistent status segment: number of selected instances / tiles (single selections count too).</summary>
    private void UpdateSelectionStatus()
    {
        // P1-6: in a room list multi-selection, prefer showing "N rooms selected", otherwise the instance/tile count is misread as a room count.
        var multiRooms = SelectedRooms();
        if (multiRooms.Count > 1)
        {
            _statusSel.Text = $"已选 {multiRooms.Count} 个房间（可批量删除 / 导出）";
            _statusSel.ForeColor = Theme.Text;
            return;
        }
        int inst = _doc?.Selection.Count ?? 0;
        int tiles = (_doc?.TileSelectionCount ?? 0) + (_doc?.NativeSelectionCount ?? 0);
        // SelectedTile / SelectedNativeTile are "single-selection pointers" that are not necessarily in the collection at the same time, so add them separately
        // to avoid a cell being visibly highlighted on the canvas while the status bar shows 0.
        if (_doc?.SelectedTile != null && _doc.TileSelectionCount == 0) tiles++;
        if (_doc?.SelectedNativeTile != null && _doc.NativeSelectionCount == 0) tiles++;
        _statusSel.Text = $"已选 {inst} 个实例 / {tiles} 块瓦片";
        _statusSel.ForeColor = inst + tiles > 0 ? Theme.Text : Theme.TextDim;
    }

    /// <summary>Small lock icon on layer rows: solid (orange) when locked, hollow (dark grey) when unlocked. centerY is the row's center line.</summary>
    private static void DrawLayerLockIcon(Graphics g, int x, int centerY, bool locked)
    {
        var color = locked ? Theme.Orange : Theme.TextDim;
        using var pen = new Pen(color, 1.3f);
        int bodyW = 10;
        int bodyH = 8;
        var body = new Rectangle(x, centerY - 1, bodyW, bodyH);
        if (locked)
        {
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, body);
        }
        g.DrawRectangle(pen, body);
        // Shackle: a downward-opening semicircle (drawn from 180° to 360°).
        g.DrawArc(pen, x + 2, centerY - 7, 6, 8, 180, 180);
    }

    // ------------------------------------------------------ room / layer edit UI

    /// <summary>Layer that placement tools draw into: canvas target, else first layer in the list.</summary>
    private UndertaleRoom.Layer? TargetLayer => _canvas.TargetLayer ?? (_layerRows.Count > 0 ? _layerRows[0].Layer : null);

    /// <summary>
    /// Canvas right click: the menu acts only on "the entity that was right-clicked" (the _canvasMenuTarget snapshot), not on _doc.Selection at that moment.
    /// Right click on empty space → room-level menu (entity items disabled; room-level actions such as vanilla dialogue overrides remain available).
    /// Right-clicking one member of a multi-selection: entity actions lock onto that member; copy/delete still act on the whole selection per Loenn semantics.
    /// </summary>
    private ContextMenuStrip BuildCanvasContextMenu()
    {
        var menu = Theme.CreateMenu();
        menu.ShowItemToolTips = true;
        var targetLabel = Theme.Item("");
        targetLabel.Enabled = false;
        // P0-12: the property entry sits directly in the first-level menu — after right-clicking an entity there is no need to find it in the right panel first;
        // clicking here selects it, scrolls the property panel to the top and gives it focus.
        var properties = Theme.Item("属性…", (s, e) => WithMenuTarget(inst => ShowInstanceProperties(inst)));
        // Vanilla vs Neutraled layering: the first item is always "how this entity is implemented in the vanilla game" (read-only),
        // and only the three below are Neutraled-authored sidecar content (absent from vanilla data), avoiding mistaking mod content for vanilla.
        var vanillaInteraction = Theme.Item("编辑此实体的原版交互（代码 + 对白）…", (s, e) => WithMenuTarget(inst => ShowVanillaInteraction(inst)));
        vanillaInteraction.ToolTipText = "打开原版事件查看器：这个实体在原版游戏里的事件反编译代码与全部对白，代码可直接改写（保存进 mod，部署后生效）。";
        var battle = Theme.Item("Neutraled 附加战斗…", (s, e) => WithMenuTarget(inst => EditInstanceBattle(inst)));
        battle.ToolTipText = "Neutraled 侧车内容（原版数据里没有）：给这个实体加一组自定义战斗。改原版实现请用上一项。";
        var dialogue = Theme.Item("Neutraled 附加对话…", (s, e) => WithMenuTarget(inst => EditInstanceDialogue(inst)));
        dialogue.ToolTipText = "Neutraled 侧车内容（原版数据里没有）：给这个实体加一段自定义对话。改原版对白请用上一项或「编辑本房间原版对话」。";
        var cutscene = Theme.Item("Neutraled 附加剧情…", (s, e) => WithMenuTarget(inst => EditInstanceCutscene(inst)));
        cutscene.ToolTipText = "Neutraled 侧车内容（原版数据里没有）：给这个实体加一段自定义剧情。改原版过场请用上一项。";
        var vanillaTextThis = Theme.Item("编辑此实体的原版对话（文本覆盖）…", (s, e) => WithMenuTarget(inst =>
        {
            var objName = inst.ObjectDefinition != null ? GameData.Name(inst.ObjectDefinition.Name) : "";
            EditVanillaDialogue(objName.Length > 0 ? objName : null);
        }));
        vanillaTextThis.ToolTipText = "只列这个实体说的原版对白（按对象名筛选，带房间坐标与「只看本房间」）。"
            + "汉化时在画面上找到 NPC、右键它、用这项就能直接改它说的话。";
        var vanillaText = Theme.Item("编辑本房间原版对话（文本覆盖）…", (s, e) => EditVanillaDialogue());
        vanillaText.ToolTipText = "改本房间原版对话的文本（写到 Neutraled 的文本覆盖表，不改 data.win 本身）。";
        // Forced entries live only in the submenu and require confirming a warning after clicking — default paths are always disabled per capability.
        var advanced = Theme.Item("高级（忽略能力限制）");
        advanced.ToolTipText = "强制入口：跳过能力检查直接写。正常编辑用不到，强行写入可能让游戏读不到内容。";
        var forceBattle = Theme.Item("强制添加战斗…", (s, e) => WithMenuTarget(inst => ForceEntityEntry(EntityAbility.Battle, inst)));
        forceBattle.ToolTipText = "忽略能力限制，强行给这个实体加战斗条目（点击后还会再弹一次确认警告）。";
        var forceDialogue = Theme.Item("强制添加对话…", (s, e) => WithMenuTarget(inst => ForceEntityEntry(EntityAbility.Dialogue, inst)));
        forceDialogue.ToolTipText = "忽略能力限制，强行给这个实体加对话条目（点击后还会再弹一次确认警告）。";
        var forceCutscene = Theme.Item("强制添加剧情…", (s, e) => WithMenuTarget(inst => ForceEntityEntry(EntityAbility.Cutscene, inst)));
        forceCutscene.ToolTipText = "忽略能力限制，强行给这个实体加剧情条目（点击后还会再弹一次确认警告）。";
        advanced.DropDownItems.Add(forceBattle);
        advanced.DropDownItems.Add(forceDialogue);
        advanced.DropDownItems.Add(forceCutscene);
        var copy = Theme.Item("复制", (s, e) => CopySelection());
        var paste = Theme.Item("粘贴", (s, e) => PasteClipboard());
        paste.ToolTipText = "把剪贴板里的实体粘进当前房间（可反复粘贴，每次粘贴一条撤销）。";
        var del = Theme.Item("删除", (s, e) => DeleteSelection());
        menu.Items.AddRange(new ToolStripItem[]
        {
            targetLabel,
            new ToolStripSeparator(),
            properties,
            vanillaInteraction,
            new ToolStripSeparator(),
            battle, dialogue, cutscene,
            new ToolStripSeparator(),
            vanillaTextThis,
            vanillaText,
            new ToolStripSeparator(),
            advanced,
            new ToolStripSeparator(),
            copy, paste, del,
        });
        menu.Opening += (s, e) =>
        {
            // The target is re-resolved from the right-click snapshot every time: the menu object is constructed only once, but the target differs each time.
            _menuTargetInstance = _canvasMenuTarget?.Resolve(_doc);
            var target = _menuTargetInstance;
            var targetName = target != null ? EntityTargetLabel(target) : "";
            targetLabel.Text = target != null ? "目标：" + targetName : "（空白处：本房间级菜单）";
            bool hasSelection = _doc != null && _doc.Selection.Count > 0;
            vanillaText.Enabled = _doc?.Room != null;
            copy.Enabled = hasSelection;
            paste.Enabled = _doc?.Room != null;
            del.Enabled = hasSelection;
            // Copy/delete are always batch actions "on the current selection": the tooltip states the scope,
            // so a right click on empty space is not mistaken for a menu that only affects the right-clicked object.
            var selectionTip = hasSelection
                ? "作用于当前选中的 " + _doc!.Selection.Count + " 个实体"
                : "当前没有选中的实体。";
            copy.ToolTipText = selectionTip;
            del.ToolTipText = selectionTip;
            advanced.Enabled = target != null;
            forceBattle.Enabled = forceDialogue.Enabled = forceCutscene.Enabled = target != null;
            properties.Enabled = target != null;
            properties.ToolTipText = target != null
                ? "选中 " + targetName + "，并在右侧属性面板显示它的属性"
                : "不可用：这里没有实体——右键要点在实体上。";

            EntityCapability? cap = target != null ? CapabilityOf(target) : null;
            var roomName = _doc?.RoomName() ?? "";
            uint instId = target?.InstanceID ?? 0;
            ApplyCanvasEntry(battle, EntityAbility.Battle, cap, target != null,
                target != null && _battles?.ForInstance(roomName, instId) != null, targetName);
            ApplyCanvasEntry(dialogue, EntityAbility.Dialogue, cap, target != null,
                target != null && _battles?.DialogueForInstance(roomName, instId) != null, targetName);
            ApplyCanvasEntry(cutscene, EntityAbility.Cutscene, cap, target != null,
                target != null && _battles?.CutsceneForInstance(roomName, instId) != null, targetName);
        };
        return menu;
    }

    /// <summary>
    /// Unified entry for canvas context menu actions: the target is the entity locked by the right click (_canvasMenuTarget),
    /// not _doc.Selection at click time — selection changes while the menu is open cannot affect the wrong entity.
    /// </summary>
    private void WithMenuTarget(Action<UndertaleRoom.GameObject> action)
    {
        var inst = _canvasMenuTarget?.Resolve(_doc);
        _menuTargetInstance = inst;
        if (inst == null)
        {
            _statusLeft.Text = "右键目标已不存在（房间已切换或实体已删除）：请重新右键要编辑的实体。";
            return;
        }
        action(inst);
    }

    /// <summary>
    /// Canvas right click "Properties…" (P0-12): makes the right-clicked entity the current selection, rebuilds the property panel, scrolls to the top and gives it focus,
    /// so the user neither has to find it in the right list first nor scroll the panel back by hand.
    /// </summary>
    private void ShowInstanceProperties(UndertaleRoom.GameObject inst)
    {
        if (_doc == null) return;
        _menuTargetInstance = inst;
        _doc.SelectOnly(inst);
        RebuildInspector();
        _inspector.AutoScrollPosition = new Point(0, 0);
        _inspector.Focus();
        _statusLeft.Text = "属性：" + EntityTargetLabel(inst);
    }

    /// <summary>Entity display name in menu titles/tooltips: object name + instance ID.</summary>
    private static string EntityTargetLabel(UndertaleRoom.GameObject inst)
    {
        var objectName = GameData.Name(inst.ObjectDefinition?.Name);
        return (objectName.Length > 0 ? objectName : "(无对象)") + " #" + inst.InstanceID;
    }

    /// <summary>Battle/dialogue/cutscene items in the canvas context menu: disabled when there is no right-click target (clicked on empty space) or the capability does not allow it, with a hover reason.</summary>
    private static void ApplyCanvasEntry(ToolStripMenuItem item, EntityAbility ability, EntityCapability? cap,
        bool hasTarget, bool bound, string targetName)
    {
        if (!hasTarget)
        {
            item.Enabled = false;
            item.ToolTipText = "不可用：这里没有实体——右键要点在实体上。";
            return;
        }
        if (cap == null || cap.Allows(ability) || bound)
        {
            item.Enabled = true;
            item.ToolTipText = "目标：" + targetName;
            return;
        }
        item.Enabled = false;
        item.ToolTipText = "不可用：" + (cap.BlockedReason(ability) ?? cap.Summary);
    }

    private ContextMenuStrip BuildRoomContextMenu()
    {
        var m = Theme.CreateMenu();
        var newFromCur = Theme.Item("新建房间（复制当前）…", (s, e) => NewRoomDialog(true));
        newFromCur.ToolTipText = "以当前房间为模板新建一个房间（内容照抄，再改名字）。";
        m.Items.Add(newFromCur);
        var newBlank = Theme.Item("新建空白房间…", (s, e) => NewRoomDialog(false));
        newBlank.ToolTipText = "新建一个空房间（只继承尺寸等基本设置）。";
        m.Items.Add(newBlank);
        var dupRoom = Theme.Item("复制当前房间", (s, e) => DuplicateRoomQuick());
        dupRoom.ToolTipText = "把当前房间整份复制成一个新房间（画布、图层、实例都带上）。";
        m.Items.Add(dupRoom);
        m.Items.Add(new ToolStripSeparator());
        var renameRoom = Theme.Item("重命名房间…", (s, e) => RenameRoomDialog());
        renameRoom.ToolTipText = "改房间在 data.win 里的资源名；改名后门、门链和代码里仍指向旧名的地方会找不到这个房间。";
        m.Items.Add(renameRoom);
        var delRoom = Theme.Item("删除房间", (s, e) => DeleteRoomAction());
        delRoom.ToolTipText = "删掉这个房间；其他房间的 doorRoom 可能还指向它，删除前先确认门链。可用撤销恢复。";
        m.Items.Add(delRoom);
        var restoreOrder = Theme.Item("恢复房间到流程顺序", (s, e) => RestoreRoomOrderAction());
        restoreOrder.ToolTipText = "按原版 RoomOrder 把流程顺序恢复回来（只动排序，不动房间内容）。";
        m.Items.Add(restoreOrder);
        m.Items.Add(new ToolStripSeparator());
        var delBatch = Theme.Item("删除选中的房间…", (s, e) => DeleteRoomAction());
        delBatch.ToolTipText = "多选时一次确认删掉全部选中房间（至少留一个）；会先列出代码里引用这些房间的位置。";
        m.Items.Add(delBatch);
        var exportSel = Theme.Item("导出选中房间图片…", (s, e) => ExportSelectedRooms());
        exportSel.ToolTipText = "把选中的房间各导出一张 1× 干净 PNG（不含网格/辅助），重名自动加 -2/-3。";
        m.Items.Add(exportSel);
        var bulk = Theme.Item("批量替换图块 / 实例…", (s, e) => ShowBulkReplaceDialog());
        bulk.ToolTipText = "当前房间一条撤销；全章节先写 data.win.bak 死亡备份，逐房间替换且不可撤销。";
        m.Items.Add(bulk);
        return m;
    }

    private ContextMenuStrip BuildLayerContextMenu()
    {
        var m = Theme.CreateMenu();
        // P1-12: the context menu also carries one-line descriptions (Theme.CreateMenu already enables ShowItemToolTips).
        var addInst = Theme.Item("新建实例层", (s, e) => AddLayerAction(false));
        addInst.ToolTipText = "加一个实例层（放对象实例）。新放置的实体默认进「放置目标图层」。";
        m.Items.Add(addInst);
        var addTile = Theme.Item("新建瓦片层", (s, e) => AddLayerAction(true));
        addTile.ToolTipText = "加一个 GMS2 原生瓦片层：可以直接画图块，也能参与自动拼接。";
        m.Items.Add(addTile);
        m.Items.Add(new ToolStripSeparator());
        var renameLayer = Theme.Item("重命名图层…", (s, e) => RenameLayerDialog());
        renameLayer.ToolTipText = "改图层在 data.win 里的名字；引用旧层名的流程会找不到这一层。";
        m.Items.Add(renameLayer);
        var upLayer = Theme.Item("上移图层", (s, e) => MoveLayerAction(-1));
        upLayer.ToolTipText = "在图层列表里往上挪一格，同时调整 LayerDepth（绘制顺序随之改变）。";
        m.Items.Add(upLayer);
        var downLayer = Theme.Item("下移图层", (s, e) => MoveLayerAction(1));
        downLayer.ToolTipText = "在图层列表里往下挪一格，同时调整 LayerDepth（绘制顺序随之改变）。";
        m.Items.Add(downLayer);
        m.Items.Add(new ToolStripSeparator());
        // P1-1 lock (mutually exclusive wording: the same item switches between "Lock current layer / Unlock current layer").
        var lockItem = Theme.Item("锁定当前图层", (s, e) =>
        {
            int i = _layerList.SelectedIndex;
            if (i < 0 || i >= _layerRows.Count) return;
            ToggleLayerLocked(_layerRows[i].Layer);
        });
        lockItem.ToolTipText = "锁定后画布上不再响应这一层的选择 / 拖动 / 擦除 / 放置；锁定只是会话状态，不写 data.win。";
        m.Items.Add(lockItem);
        // P1-2 layer-level bulk show/hide (equivalent to the two by-type switches in the View menu, but applied to all layers).
        var showAll = Theme.Item("显示全部图层", (s, e) => SetAllLayersVisible(true));
        showAll.ToolTipText = "把当前房间所有图层设为可见。";
        m.Items.Add(showAll);
        var hideAll = Theme.Item("隐藏全部图层", (s, e) => SetAllLayersVisible(false));
        hideAll.ToolTipText = "把当前房间所有图层设为隐藏（只影响显示与选择，不动层里的内容）。";
        m.Items.Add(hideAll);
        m.Items.Add(new ToolStripSeparator());
        var delLayer = Theme.Item("删除图层", (s, e) => DeleteLayerAction());
        delLayer.ToolTipText = "删除这一层连同层里的实例 / 图块；可以用一次撤销恢复。";
        m.Items.Add(delLayer);
        m.Opening += (s, e) =>
        {
            int i = _layerList.SelectedIndex;
            bool has = i >= 0 && i < _layerRows.Count;
            lockItem.Enabled = has;
            lockItem.Text = has && _doc?.IsLayerLocked(_layerRows[i].Layer) == true ? "解锁当前图层" : "锁定当前图层";
        };
        return m;
    }

    /// <summary>A room name must be a valid GML resource name (letters/digits/underscore, not starting with a digit) and must not duplicate an existing room.</summary>
    private static bool IsValidRoomIdentifier(string name)
    {
        if (name.Length == 0) return false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
            if (!ok) return false;
            if (i == 0 && c >= '0' && c <= '9') return false;
        }
        return true;
    }

    private bool RoomNameExists(string name, UndertaleRoom? except = null)
    {
        var rooms = _doc?.Game?.Rooms;
        if (rooms == null) return false;
        foreach (var r in rooms)
        {
            if (except != null && ReferenceEquals(r, except)) continue;
            if (string.Equals(GameData.Name(r.Name), name, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Matrix MG-105: illegal/duplicate/empty room names show a message and are not written.</summary>
    private bool ValidateRoomName(string name, UndertaleRoom? except, out string error)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            error = "房间名不能为空。";
            return false;
        }
        if (!IsValidRoomIdentifier(name))
        {
            error = "房间名不合法：只能用字母、数字和下划线，且不能以数字开头（GML 资源名规则）。";
            return false;
        }
        if (RoomNameExists(name, except))
        {
            error = "已有同名房间：" + name + "。请换一个名字。";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>
    /// Engine special rooms (ROOM_INITIALIZE / ROOM_TEST…): vanilla finds them by fixed names, so renaming/deleting them breaks game startup or the flow.
    /// This is only a warning, not a hard block — changing it back right away can also be intentional.
    /// </summary>
    internal static bool IsEngineRoom(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        name = name.Trim();
        // ★ Case must be distinguished: vanilla normal rooms are all room_xxx (lowercase); only engine rooms are uppercase ROOM_.
        // OrdinalIgnoreCase would misclassify everything like room_krisroom as an engine room (caught by the QA full test).
        return name.StartsWith("ROOM_", StringComparison.Ordinal);
    }

    private void NewRoomDialog(bool withContent)
    {
        if (_doc?.Room == null) return;
        string baseName = _doc.RoomName() + (withContent ? "_copy" : "_new");
        if (RoomNameExists(baseName))
        {
            // The default name may already be taken (repeated new rooms): find a free default name first.
            int n = 2;
            while (RoomNameExists(baseName + "_" + n)) n++;
            baseName = baseName + "_" + n;
        }
        string? name = PromptDialog.Show(this, withContent ? "新建房间" : "新建空白房间",
            withContent ? "新房间名称（会复制当前房间的图层与内容）：" : "新房间名称（只复制图层结构，内容为空）：", baseName);
        if (name == null) return;
        if (!ValidateRoomName(name, null, out string error))
        {
            MessageBox.Show(this, error, "房间名不合法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        name = name.Trim();
        var room = _doc.NewRoom(name, withContent);
        if (room == null) return;
        _canvas.FitToView();
        _statusLeft.Text = $"已新建{(withContent ? "" : "空白")}房间：{_doc.RoomName(room)}";
    }

    private void DuplicateRoomQuick()
    {
        if (_doc?.Room == null) return;
        var room = _doc.DuplicateRoom(null);
        if (room == null) return;
        _canvas.FitToView();
        _statusLeft.Text = $"已复制房间 → {_doc.RoomName(room)}";
    }

    private void RenameRoomDialog()
    {
        if (_doc?.Room == null) return;
        string old = _doc.RoomName();
        string? name = PromptDialog.Show(this, "重命名房间", "房间名称：", old);
        if (name == null) return;
        name = name.Trim();
        if (string.Equals(name, old, StringComparison.Ordinal)) return;
        if (!ValidateRoomName(name, _doc.Room, out string error))
        {
            MessageBox.Show(this, error, "房间名不合法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (IsEngineRoom(old) || IsEngineRoom(name))
        {
            var warn = MessageBox.Show(this,
                $"「{old}」是引擎特殊房间（章节初始化/测试用），原版靠固定名字找它。\n改名后原版流程可能找不到它，游戏可能无法启动。\n\n仍然要改名吗？",
                "重命名房间", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (warn != DialogResult.Yes) return;
        }
        if (!_doc.RenameRoom(name)) return;
        // Room names in battle/dialogue/cutscene/text overrides must be renamed too: otherwise Validate reports "no room <old name> in data.win" and
        // saving looks successful while the mod can never be generated (observed in QA full10 S15).
        int refs = _battles?.File.RenameRoomReferences(old, name) ?? 0;
        string refNote = refs > 0 ? $"；同步 {refs} 处触发/绑定房间名" : "";
        UpdateStatus();
        _statusLeft.Text = IsBaselineEdit()
            ? $"已重命名房间：{old} → {name}（保存后写入 mod 的 roomPatches.rename；原版 data.win 不动；不可撤销）{refNote}"
            : $"已重命名房间：{old} → {name}（不可撤销，Ctrl+Z 撤不回来）{refNote}";
    }

    private void DeleteRoomAction()
    {
        if (_doc?.Room == null) return;
        // P1-6: a room list multi-selection goes through batch delete (one confirmation + affected places listed by room_xxx references).
        var batch = SelectedRooms();
        if (batch.Count > 1)
        {
            DeleteRoomsBatch(batch);
            return;
        }
        string name = _doc.RoomName();
        if (_doc.Game.Rooms.Count() <= 1)
        {
            MessageBox.Show(this, "至少要保留一个房间。", "删除房间", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string engineWarn = IsEngineRoom(name)
            ? (IsBaselineEdit()
                ? "\n\n⚠ 这是引擎特殊房间（章节初始化/测试用），从流程顺序摘除后游戏可能无法启动。"
                : "\n\n⚠ 这是引擎特殊房间（章节初始化/测试用），删除后原版流程可能找不到它，游戏可能无法启动。")
            : "";

        // P1-6 addition: who references this room + whether there are relative transitions (doorRoom / room_next door chain).
        var scan = EnsureRoomScan();
        var refs = RoomReferences.ReferrersOf(scan.Sites, _doc.Room, 8);
        string refNote = refs.Count > 0
            ? "\n\n代码里的房间引用（删除后这些位置会指向不存在的房间）：\n" +
              string.Join("\n", refs.Select(s => s.CodeName).Distinct().Take(6).Select(c => "· " + c))
            : "";
        string jumpNote = RelativeJumpNote(scan);
        string indexNote = RoomIndexNote(scan);

        // ★ Baseline editing never physically deletes vanilla rooms: the room index = the ROOM table index, so deleting a middle room shifts every later index by -1,
        //   while room constants in the vanilla bytecode are bare ints that are never rewritten (silently jumping to the wrong room).
        //   So "delete" means removing from RoomOrder and writing removeFromOrder into the mod on save (reversible, data.win untouched).
        if (IsBaselineEdit())
        {
            if (_doc.IsRemovedFromOrder(_doc.Room))
            {
                MessageBox.Show(this, $"房间「{name}」已经不在流程顺序里了。\n\n用「恢复房间到流程顺序」把它放回去。",
                    "删除房间", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var rb = MessageBox.Show(this,
                $"从流程顺序摘除房间「{name}」？\n\n" +
                "原版房间编号 = ROOM 表下标，物理删除会让其后所有房间编号 -1（字节码里的房间常量不会被重写，会静默跳错房间）。\n" +
                "所以这里只把它从 RoomOrder 里摘除：房间资源与编号保留，门链 room_goto_next 会跳过它。\n\n" +
                "改动保存时写进 mod 的 removeFromOrder（原版 data.win 不动），可用「恢复房间到流程顺序」撤销。" + engineWarn + refNote + jumpNote + indexNote,
                "删除房间（从流程顺序摘除）", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (rb != DialogResult.Yes) return;
            if (!_doc.SetRemovedFromOrder(_doc.Room, true)) return;
            UpdateStatus();
            _statusLeft.Text = $"已从流程顺序摘除房间：{name}（保存后写入 mod 的 removeFromOrder；原版 data.win 不动）";
            return;
        }

        var r = MessageBox.Show(this,
            $"删除房间「{name}」？\n\n删除会同时从 RoomOrder 里移除它；这个操作不进撤销栈。\n保存后才会写回 data.win。" + engineWarn + refNote + jumpNote + indexNote,
            "删除房间", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) return;
        if (!_doc.DeleteRoom()) return;
        _statusLeft.Text = $"已删除房间：{name}";
    }

    /// <summary>P1-6 batch delete: one confirmation; before deleting, list referrers (doors / room transitions) by the room_xxx constants in code.
    /// In a baseline editing session this degrades to "remove from flow order" (the same safety policy as single-room delete).</summary>
    private void DeleteRoomsBatch(List<UndertaleRoom> targets)
    {
        if (_doc == null) return;
        int total = _doc.Game.Rooms.Count();
        int keep = Math.Max(1, total - targets.Count);
        if (targets.Count >= total)
        {
            MessageBox.Show(this, "至少要保留一个房间：请少选几个。", "批量删除房间", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var names = targets.Select(r => GameData.Name(r.Name)).ToList();
        string nameList = string.Join("\n", names.Take(12).Select(n => "· " + n));
        if (names.Count > 12) nameList += $"\n· …另有 {names.Count - 12} 个";

        var scan = EnsureRoomScan();
        var refLines = new List<string>();
        foreach (var room in targets)
        {
            var refs = RoomReferences.ReferrersOf(scan.Sites, room, 32);
            if (refs.Count == 0) continue;
            // The same code segment may assign several times (doorRoom = room_x appears twice); dedupe by code name when displaying, then add the occurrence count.
            var codes = refs.Select(s => s.CodeName).Distinct().ToList();
            string more = refs.Count > codes.Count ? $"（共 {refs.Count} 处）" : "";
            refLines.Add($"· {GameData.Name(room.Name)}：{string.Join("、", codes.Take(4))}" +
                         (codes.Count > 4 ? " 等" : "") + more);
        }
        string refNote = refLines.Count > 0
            ? "\n\n代码里的房间引用（删除后这些位置会指向不存在的房间）：\n" + string.Join("\n", refLines.Take(10))
            : "\n\n没有在这些房间的创建代码、对象事件或脚本里找到 room_xxx 引用。";
        string jumpNote = RelativeJumpNote(scan);
        string indexNote = RoomIndexNote(scan);

        if (IsBaselineEdit())
        {
            var rb = MessageBox.Show(this,
                $"从流程顺序摘除 {targets.Count} 个房间？\n\n{nameList}{refNote}\n\n" +
                "基线编辑不物理删除原版房间（房间编号 = ROOM 表下标，删中间房间会让其后编号全体 -1）。" +
                "这里只把它们从 RoomOrder 摘除，保存时写进 mod 的 removeFromOrder，原版 data.win 不动。" + jumpNote + indexNote,
                "批量删除房间（从流程顺序摘除）", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (rb != DialogResult.Yes) return;
            int removed = 0;
            foreach (var room in targets)
                if (_doc.SetRemovedFromOrder(room, true)) removed++;
            RebuildRoomList();
            UpdateStatus();
            _statusLeft.Text = $"已从流程顺序摘除 {removed} 个房间（保存后写入 removeFromOrder；原版 data.win 不动）";
            return;
        }

        var r = MessageBox.Show(this,
            $"删除 {targets.Count} 个房间？\n\n{nameList}{refNote}\n\n" +
            $"删除会同时从 RoomOrder 里移除；至少保留一个房间（删完剩 {keep} 个）。\n" +
            "批量删除不进撤销栈，保存后才会写回 data.win。" + jumpNote + indexNote,
            "批量删除房间", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) return;
        int deleted = _doc.DeleteRooms(targets);
        if (deleted <= 0)
        {
            SetStatusLine("没有删除任何房间（可能都已经不在了）");
            return;
        }
        RebuildRoomList();
        UpdateStatus();
        _statusLeft.Text = $"已删除 {deleted} 个房间（不进撤销栈；保存后写回 data.win）";
    }

    /// <summary>
    /// Room reference scan result (by-name references + relative transitions; decompiles room creation code, object events and scripts, results are cached).
    /// The first call has to decompile thousands of code segments, so there is a scan cap to keep a 137MB file like ch4's from freezing the UI for too long.
    /// </summary>
    private RoomReferenceScan EnsureRoomScan(int maxCodes = 6000)
    {
        if (_roomRefScan != null) return _roomRefScan;
        if (_doc == null) return _roomRefScan = new RoomReferenceScan();
        var previous = Cursor;
        Cursor = Cursors.WaitCursor;
        try
        {
            _roomRefScan = RoomReferences.ScanDetailed(_doc.Game.Data, _vanilla, maxCodes);
            SetStatusLine("房间引用：" + _roomRefScan.Summary, _roomRefScan.Summary);
            PushFeedback("房间引用：" + _roomRefScan.Summary);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[roomref] scan failed: " + ex.Message);
            _roomRefScan = new RoomReferenceScan();
        }
        finally { Cursor = previous; }
        return _roomRefScan;
    }

    /// <summary>
    /// Existence warning for relative transitions (room_next / room_previous / room_goto_next / room_goto_previous).
    /// They jump to "the next / previous room in flow order", whose span cannot be computed statically, so this only warns and does not infer.
    /// </summary>
    private string RelativeJumpNote(RoomReferenceScan scan)
    {
        if (scan.RelativeJumpTotal <= 0) return "";
        string sources = scan.RelativeJumpSummary(4);
        string truncated = scan.BudgetExhausted ? "（扫描已达上限，可能还有更多）" : "";
        return $"\n\n⚠ 代码里有 {scan.RelativeJumpTotal} 处相对跳转（room_next / room_previous 系列）{truncated}：{sources}。" +
               "\n它们按「流程顺序里的下一个 / 上一个房间」跳转，删除或重排房间会让这类门链整体错位 ——" +
               "静态算不出具体跨度，操作后请进游戏确认这些门。";
    }

    /// <summary>
    /// Existence warning for numeric room indices (doorRoom = 219 / room_goto(219)): 96% of ch4 doors are written this way,
    /// and deleting or reordering rooms makes them silently point at other rooms (room index = data.Rooms index). Dead references get their own entry,
    /// stating that the vanilla data was already like this and the current edit did not cause it.
    /// </summary>
    private string RoomIndexNote(RoomReferenceScan scan)
    {
        string text = "";
        if (scan.DoorIndexReferences > 0 || scan.DoorIndexInvalid > 0)
        {
            string truncated = scan.BudgetExhausted ? "（扫描已达上限，可能还有更多）" : "";
            text += $"\n\n⚠ 代码里有 {scan.DoorIndexReferences} 处数字房间索引（doorRoom = 219 / room_goto(219) 这类写法）{truncated}";
            if (scan.DoorIndexInvalid > 0) text += $"，其中 {scan.DoorIndexInvalid} 处越界（指向不存在的房间编号）";
            text += "。";
            string top = scan.DoorIndexSummary(3);
            if (top.Length > 0) text += "\n引用最集中：" + top + "。";
            text += "\n数字索引按 data.Rooms 下标指向房间 —— 删除或重排中间的房间，这些门会静默跳到别的房间。";
        }
        if (scan.DeadNamedReferences.Count > 0)
        {
            text += $"\n\nℹ 另有 {scan.DeadNamedReferences.Count} 个名字被代码按名引用、但 data.Rooms 里没有（{scan.DeadNamedSummary(3)}）。";
            text += "\n这是原版数据本来就这样（游戏里读成未定义变量），不是这次编辑造成的。";
        }
        return text;
    }

    /// <summary>P1-6 batch export: one clean 1× PNG per selected room (no grid/guides, same as single export), with -2/-3 appended automatically on name clashes.</summary>
    private void ExportSelectedRooms()
    {
        if (_doc == null) { SetStatusLine("没有打开文件，无法导出"); return; }
        var targets = SelectedRooms();
        if (targets.Count == 0) { SetStatusLine("先在房间列表里选中要导出的房间"); return; }
        using var dlg = new FolderBrowserDialog
        {
            Description = $"选择导出目录（{targets.Count} 个房间，1× 尺寸 PNG）",
            UseDescriptionForTitle = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string dir = dlg.SelectedPath;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        int ok = 0;
        var previous = Cursor;
        Cursor = Cursors.WaitCursor;
        try
        {
            foreach (var room in targets)
            {
                string baseName = SanitizeFileName(GameData.Name(room.Name));
                string fileName = baseName;
                int suffix = 2;
                while (!used.Add(fileName)) fileName = baseName + "-" + suffix++;
                try
                {
                    using var bmp = RoomRender.Render(_doc.Game, room, 1, false);
                    bmp.Save(Path.Combine(dir, fileName + ".png"), ImageFormat.Png);
                    ok++;
                }
                catch (Exception ex)
                {
                    failures.Add(fileName + "：" + ex.Message);
                }
            }
        }
        finally { Cursor = previous; }
        string msg = $"已导出 {ok} 个房间图片 → {dir}";
        if (failures.Count > 0) msg += $"；{failures.Count} 个失败";
        SetStatusLine(msg, failures.Count > 0 ? "失败项：\n" + string.Join("\n", failures.Take(12)) : "目录: " + dir);
        PushFeedback(msg);
        if (failures.Count > 0)
            MessageBox.Show(this, msg + "\n\n" + string.Join("\n", failures.Take(12)),
                "批量导出", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Reorders data.Rooms by resource name (undoable). Safety net: the status bar / feedback note that room_goto(index) calls are affected.</summary>
    private void SortRoomsByNameAction()
    {
        if (_doc == null) return;
        int changed = _doc.SortRoomsByName();
        if (changed == 0)
        {
            SetStatusLine("房间已经按名称排好序了");
            return;
        }
        RebuildRoomList();
        UpdateStatus();
        var scan = EnsureRoomScan();
        string jumpHint = scan.RelativeJumpTotal > 0
            ? $"另有 {scan.RelativeJumpTotal} 处相对跳转（{scan.RelativeJumpSummary(3)}）会跟着错位。"
            : "";
        string indexHint = scan.DoorIndexReferences > 0
            ? $"另有 {scan.DoorIndexReferences} 处数字房间索引（doorRoom = 数字 / room_goto(数字)）会指向别的房间。"
            : "";
        string deadHint = scan.DeadNamedReferences.Count > 0
            ? $"\n\nℹ 引用里还有 {scan.DeadNamedReferences.Count} 个 data.Rooms 里不存在的房间名（原版数据本来如此，不是这次操作造成的）：{scan.DeadNamedSummary(3)}。"
            : "";
        string msg = $"已按名称排序：{changed} 个房间位置变化（Ctrl+Z 撤销）；room_goto(索引) / room_next 之类按序号或顺位跳转的代码会受影响。" + jumpHint + indexHint;
        SetStatusLine(msg, "只改 ROOM 表里的先后，不改房间内容与名字。\n" + RelativeJumpNote(scan).Trim() + deadHint);
        PushFeedback(msg);
    }

    /// <summary>Puts the current room back into flow order (undoes "delete room" in baseline editing).</summary>
    private void RestoreRoomOrderAction()
    {
        if (_doc?.Room == null) return;
        string name = _doc.RoomName();
        if (!_doc.IsRemovedFromOrder(_doc.Room))
        {
            _statusLeft.Text = $"房间「{name}」本来就在流程顺序里。";
            return;
        }
        if (!_doc.SetRemovedFromOrder(_doc.Room, false)) return;
        UpdateStatus();
        _statusLeft.Text = $"已恢复房间到流程顺序：{name}（保存后不再写入 removeFromOrder）";
    }

    /// <summary>Whether this is an "edit the vanilla baseline directly" session (never writes data.win; changes are distilled into the mod's roomPatches).
    /// Consistent with AutoGenerateModNow/ApplyRoomDiff: having a diff baseline = baseline editing.</summary>
    private bool IsBaselineEdit() => !string.IsNullOrEmpty(_diffBaseWin);

    private void AddLayerAction(bool tiles)
    {
        if (_doc?.Room == null) return;
        var target = TargetLayer;
        int depth = target != null ? target.LayerDepth - 1 : 0;
        var layer = _doc.AddLayer(tiles, depth);
        if (layer == null) return;
        _canvas.TargetLayer = layer;
        RebuildLayers();
        _canvas.RefreshRoom();
        _statusLeft.Text = $"已添加{(tiles ? "瓦片" : "实例")}层：{GameData.Name(layer.LayerName)}";
    }

    private void RenameLayerDialog()
    {
        var layer = TargetLayer;
        if (_doc?.Room == null || layer == null) return;
        string old = GameData.Name(layer.LayerName);
        string? name = PromptDialog.Show(this, "重命名图层", "图层名称：", old);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!_doc.RenameLayer(layer, name!)) return;
        RebuildLayers();
        _statusLeft.Text = $"已重命名图层：{old} → {name}";
    }

    private void MoveLayerAction(int delta)
    {
        var layer = TargetLayer;
        if (_doc?.Room == null || layer == null) return;
        if (!_doc.MoveLayer(layer, delta))
        {
            _statusLeft.Text = delta < 0 ? "已经是最前面的图层" : "已经是最后面的图层";
            return;
        }
        RebuildLayers();
        _canvas.RefreshRoom();
        _statusLeft.Text = $"图层「{GameData.Name(layer.LayerName)}」已{(delta < 0 ? "上" : "下")}移";
    }

    private void DeleteLayerAction()
    {
        var layer = TargetLayer;
        if (_doc?.Room == null || layer == null) return;
        string name = GameData.Name(layer.LayerName);
        int content = NativeTiles.CountContent(layer);
        if (content > 0)
        {
            var r = MessageBox.Show(this,
                $"图层「{name}」里还有 {content} 个对象/图块，删除会连同内容一起删掉。仍要删除吗？",
                "删除图层", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
        }
        if (!_doc.RemoveLayer(layer))
        {
            _statusLeft.Text = "至少要保留一个图层";
            return;
        }
        RebuildLayers();
        _canvas.RefreshRoom();
        _statusLeft.Text = $"已删除图层：{name}";
    }

    /// <summary>Intercepts closing when there are unsaved changes: save / don't save / cancel (matrix MG-143 / MG-144).</summary>
    private void OnEditorFormClosing(object? sender, FormClosingEventArgs e)
    {
        // The code area may hold unsaved scripts (a separate dirty state from data.win's, so both must be asked about separately).
        if (!_codeWorkspace.ConfirmDiscard(this))
        {
            e.Cancel = true;
            return;
        }
        if (_doc?.Dirty != true) return;
        if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing) return;
        var r = MessageBox.Show(this,
            "当前文件有未保存的修改。\n\n退出前要保存吗？",
            "未保存的修改", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (r == DialogResult.Cancel)
        {
            e.Cancel = true;
            return;
        }
        if (r == DialogResult.No) return;
        Save(false);
        if (_doc?.Dirty == true) e.Cancel = true;
    }

    private void Save(bool saveAs)
    {
        if (_doc == null) return;
        string path = _doc.FilePath;
        if (saveAs)
        {
            using var dlg = new SaveFileDialog
            {
                Title = "另存为 data.win",
                Filter = "data.win|*.win|所有文件|*.*",
                FileName = Path.GetFileName(path),
            };
            try { dlg.InitialDirectory = Path.GetDirectoryName(path); } catch { }
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }

        var root = FindGameRoot();
        var targetKind = FileRole.Classify(path, root);
        if (targetKind == FileKind.Baseline && saveAs)
        {
            MessageBox.Show(this,
                "目标仍在原版基线目录（backup/）里，已拒绝写入。请选择 backup 之外的位置。",
                FileRole.BaselineBadge, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Every save produces a Neutraled mod: the vanilla baseline data.win is read-only, so map/room changes are diffed into the sidecar's
        // roomPatches / rooms sections and then the mod is generated; other targets are writable intermediates where map changes go straight back into data.win (no diffing, to avoid stacking).
        bool writeData = true;
        if (targetKind == FileKind.Baseline) writeData = false;

        if (writeData && FileRole.IsLive(targetKind) && !_warnedDeployed)
        {
            var r = MessageBox.Show(this,
                "你正在覆盖 Neutraled 的部署产物。\n\nNeutraled 重新部署时会用原版备份 + mods 重建这个文件，这次修改会被覆盖。\n\n仍要保存吗？",
                "保存到部署产物", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
            _warnedDeployed = true;
        }
        Cursor = Cursors.WaitCursor;
        _statusLeft.Text = writeData ? "正在写回 data.win …" : "正在写回编辑配置 …";
        Application.DoEvents();
        try
        {
            if (writeData)
            {
                var saved = _doc.Save(path, false, root);
                if (!saved.Ok)
                {
                    MessageBox.Show(this, saved.Error ?? "保存被拒绝。", "保存已拦截",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _statusLeft.Text = "保存已拦截：" + (saved.Error ?? "");
                    return;
                }
            }
            // Map/room changes always become roomPatches / rooms diffs written into the sidecar (data.win is only an intermediate).
            var diff = (_doc.Dirty || _lastRoomDiff == null) ? ApplyRoomDiff(false) : _lastRoomDiff;
            // sidecar: the vanilla baseline writes Neutraled/editor/baseline_<leaf>.ntlbattle.json (backup untouched); everything else goes next to data.win.
            string sidecarPath = BattleProject.SidecarForEdit(path, root);
            var side = _battles?.Save(sidecarPath, true, root);
            if (side.HasValue && !side.Value.Ok)
                throw new InvalidOperationException(side.Value.Error ?? "编辑配置保存被拒绝");
            // The vanilla baseline does not write data.win (writeData=false), so EditorDocument.Save never clears Dirty;
            // the room diffs and editor config are already in the sidecar at that point, so clear "* unsaved" explicitly, otherwise users think nothing was saved.
            if (!writeData) _doc.MarkSaved();
            _fileRole = FileRole.Classify(path, root);
            string stats = $"战斗 {_battles?.File.Battles.Count ?? 0} 场 / 对话 {_battles?.File.Dialogues.Count ?? 0} 段 / 剧情 {_battles?.File.Cutscenes.Count ?? 0} 段 / 设置 {_battles?.File.Settings.Count ?? 0} 项 / 文本改写 {_battles?.File.TextOverrides.Count ?? 0} 条";
            if (diff != null && diff.ChangeCount > 0) stats += $" / 地图改动 {diff.ChangeCount} 处（{diff.Patches.Count} 个房间）";
            // Absolute paths make the single line overflow and get truncated (QA experience #7) → put only the file name in the main text and the full path in a ToolTip.
            string status = writeData
                ? $"已保存 {Path.GetFileName(path)}（{stats}）"
                : $"已保存编辑配置（原版 data.win 未改动；{stats}）· {Path.GetFileName(sidecarPath)}";
            // P0-11: tell the user where the previous version was backed up (after rotation it is .bak.1 and so on, not always a fixed .bak).
            string backupName = _doc.LastBackupPath != null ? Path.GetFileName(_doc.LastBackupPath) : "";
            if (backupName.Length > 0) status += "；上一版备份 " + backupName;
            string statusFull = (writeData ? "data.win: " + path + "\n" : "") + "sidecar: " + sidecarPath;
            if (_doc.LastBackupPath != null) statusFull += "\nbackup: " + _doc.LastBackupPath;
            if (diff != null && diff.ChangeCount > 0 && _battles != null && _settings.AutoGenerateMod)
                status += "；地图改动已写入 mod 的 roomPatches";
            // P1-9: saving and backup rotation go into the feedback queue — the next message (auto mod generation etc.) easily overwrites the status bar.
            PushFeedback(writeData
                ? "已保存 " + Path.GetFileName(path) + "（" + stats + "）"
                : "已保存编辑配置（原版 data.win 未改动）");
            if (backupName.Length > 0)
                PushFeedback("已轮转备份：" + backupName + "（更旧的依次是 .bak.1 … .bak.10）");
            SetStatusLine(status, statusFull);
            UpdateTitle();
            // The persistent room panel ("current room · size · instances · tiles · * unsaved") is recomputed by UpdateStatus();
            // if it is not refreshed after a successful save, the panel keeps showing a stale "* unsaved" (observed in QA S10.20).
            UpdateStatus();
            if (_settings.AutoGenerateMod)
            {
                var gen = AutoGenerateModNow(false);
                if (gen != null)
                {
                    _statusTip.SetToolTip(_statusLeft, statusFull + "\nmod: " + gen.ModDir);
                    SetStatusLine(status + $"；已生成 mod: {Path.GetFileName(gen.ModDir.TrimEnd(Path.DirectorySeparatorChar))}",
                        statusFull + "\nmod: " + gen.ModDir);
                }
                // gen == null: AutoGenerateModNow already wrote "config has N errors, mod not generated (see …)" plus an error detail ToolTip, so do not overwrite it
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：\n" + ex.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "保存失败：" + ex.Message;
        }
        finally { Cursor = Cursors.Default; }
    }

    private void ShowResourceBrowser()
    {
        if (_doc == null)
        {
            MessageBox.Show(this, "请先打开一个 data.win（文件 → 打开 data.win，或文件 → 打开游戏章节）。", "资源浏览器", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new ResourceBrowserDialog(_doc.Game);
        dlg.ShowDialog(this);
    }

    private void ShowHelp()
    {
        MessageBox.Show(this,
            "工具\n  V 选择 / 拖动实例\n  H 平移（也可中键拖动或按住空格）\n  B 放置：先在右侧对象列表选对象，再点画布\n  X 擦除：点谁删谁\n" +
            "  T 瓦片：右「瓦片笔刷」选图块后，左键拖动连续绘制、右键拖动连续擦除、Alt+点击拾取\n" +
          "  新房间/新瓦片层没有现成图块时，用「选择图块来源…」挑精灵并框选帧内区域当笔刷\n" +
          "  「瓦片调色板…」把整张 tileset 按单元格切网格：点格子即设为笔刷（窗口非模态，可边看边画）\n" +
          "  背景层属性里可用「选择背景精灵…」更换背景图\n" +
            "  R 矩形：拖出矩形区域整片填充；右键拖出为整片擦除\n  L 直线：拖出直线填充；右键拖出为整片擦除\n" +
            "  C 圆形：从圆心拖出半径（取两轴较大者）整片填充；右键为整片擦除\n" +
            "  E 椭圆：拖出包围盒两角整片填充；右键为整片擦除\n" +
            "  K 油漆桶：左键替换连通同图块区域，右键整片擦除（点空白处填满连通空白）\n\n" +
            "视图\n  滚轮 以光标为中心缩放\n  F 适应窗口 · Ctrl+0 实际大小 · G 网格 · F5 重新渲染\n  F4 资源浏览器（只读：房间/对象/精灵/背景/字体/音效/脚本代码/着色器/序列/时间线/纹理页/路径）\n\n" +
            "编辑\n  选择工具下右键画布：编辑此实体的原版交互（代码+对白，可改写）、Neutraled 附加战斗/对话/剧情、编辑本房间原版对话、复制/粘贴/删除\n  拖动 移动选中实例 · 方向键 微移 1px（Shift 8px）\n  框选 空白处拖出矩形 · Shift 加选 · Ctrl+A 全选 · Ctrl+I 反选\n  Delete 删除 · Ctrl+C/X/V 复制/剪切/粘贴 · Ctrl+D 再制\n  Ctrl+Z 撤销 · Ctrl+Y 重做\n" +
            "  S 瓦片选择：拖框选图块（Shift 加选/反选）· 拖动已选图块移动 · 右键删单块\n     Ctrl+A/C/X/V/D 对图块同样有效（粘贴落在光标处）\n\n" +
            "文件\n  Ctrl+O 打开 · Ctrl+S 保存（保存即自动生成 mod）· Ctrl+Shift+S 另存为\n" +
            "  原版基线（backup/）也能直接编辑：data.win 不改，对话/战斗/剧情/文本改写存到 Neutraled/editor/ 并生成 mod\n\n" +
            "原版内容直接编辑\n  打开原版 data.win（文件 → 打开游戏章节 → 原版基线）即可编辑，不需要先复制\n" +
            "  对话：编辑菜单/战斗菜单 → 编辑本房间原版对话…（Ctrl+Shift+E，或右键画布）按 lang key 覆盖原版文本，保存后由生成的 mod 调 ntl_set_lang_string 生效\n" +
            "  战斗：选中原版实体 → Ctrl+B 新建/编辑战斗（敌人/回合弹幕/胜负效果）\n" +
            "  剧情：选中实体 → Ctrl+Shift+K；步骤=wait/move/face/action/dialogue/flag/message/sound/shake/waitinput\n" +
            "  非简单剧情用代码引用：步骤类型 event / script —— event 在最近的该对象实例上执行原版事件，script 全局执行原版脚本\n" +
            "    （剧情对话框工具条「插入原版代码…」可直接从当前房间的原版事件里挑）\n\n" +
            "战斗\n  encounter = 进战斗界面；overworld = 地图上直接躲弹幕\n" +
            "  弹幕 type 用目标章节原版 obj_dbulletcontroller 模板编号；跨章节最稳是 0（环形）与 1（上下边缘）\n" +
            "  「保存时自动生成 Mod」默认开：Ctrl+S 存盘后立即刷新 mods/<id>/<author>/<leaf>\n" +
            "  菜单 战斗 → 立即重新生成 Mod… / 保存战斗配置（仅写 sidecar）/ mods 清单（mods.json）…\n\n" +
            "对话与 Mod 设置项\n  选中实例 → 属性面板「对话」→「为此实体新建纯对话…」（或 Ctrl+Shift+B）：多行文本 + 触发半径/flag + 结束 effects\n" +
            "  菜单 战斗 → Mod 设置项…：注册进游戏内 Neutraled「Mod 设置」面板的项（bool/choice/int）\n" +
            "  功能绑定 feature：battlesEnabled / overworldEnabled / dialoguesEnabled / cutscenesEnabled / barrageDamagePercent，切换后实时生效（存档持久化）\n\n" +
            "房间列表\n  默认按剧情线性流程排序：主线 01..N，支线缩进跟在最近的前置主线后，测试/调试/占位/旧版集中置底\n" +
            "  视图 → 房间按剧情流程排序 可切回 data.win 原始顺序（记在启动设置里）；筛选框搜索时平铺、不缩进\n\n" +
            "左侧列表点图层圆点可显示/隐藏该图层。",
            "快捷键与用法", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // -------------------------------------------------------------- keyboard

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.EnableDarkTitleBar(this);
        if (_doc == null)
        {
            var target = StartupSettings.ResolveTarget(FindGameRoot(), RecentStore.LastPath);
            if (target.Path != null && File.Exists(target.Path))
            {
                OpenPath(target.Path, false);
                if (_doc != null)
                {
                    _startupNote = target.FromDefault ? "默认启动: " + target.Source : "启动: " + target.Source;
                    if (_fileRole == FileKind.Baseline)
                        // When started with no arguments / by double-click, still show the user that something really loaded (QA experience #6): include room/object counts and the file name.
                        SetStatusLine($"原版基线 — data.win 只读；已加载 {_roomRows.Count} 个房间 / {_objects.Count} 个对象；改动存 Neutraled/editor 并生成 mod",
                            "data.win: " + target.Path + "（只读，保存只写 Neutraled/editor 并生成 mod）");
                    else UpdateStatus();
                }
            }
            else
            {
                _statusLeft.Text = "就绪 — 文件 → 打开 data.win（也可从菜单打开游戏章节；默认启动章节见 文件 菜单）";
            }
        }
    }

    /// <summary>Walks down <see cref="ContainerControl.ActiveControl"/> layer by layer and returns the control that really holds the focus; returns itself when there is none.</summary>
    private Control FocusedLeaf()
    {
        Control cur = this;
        // Depth cap of 16: container nesting never goes deeper, and this also avoids an endless loop in abnormal states.
        for (int i = 0; i < 16; i++)
        {
            if (cur is ContainerControl cc && cc.ActiveControl is { } next && next != cur) cur = next;
            else break;
        }
        return cur;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // The code workspace is handled first: the editor inside is a RichTextBox (TextBoxBase), and if control reached the edit branch below,
        // Ctrl+S would be treated as "save data.win". Here the code area consumes its own shortcuts first, then F8 switches views.
        if (_codeWorkspace.Visible)
        {
            if (keyData == Keymap.Get(EditorCommand.CodeWorkspace)) { ToggleCodeWorkspace(false); return true; }
            if (_codeWorkspace.HandleShortcut(keyData)) return true;
            // When the focus is inside the code workspace (filter box / tree / editor), every other key is left to the control itself.
            // Otherwise keys fall into the global key table below: Ctrl+A becomes "select all instances", Delete becomes "delete selected entity",
            // and typing in the "filter vanilla code" box would delete room instances and dirty data.win (a pitfall actually hit before).
            if (_codeWorkspace.ContainsFocus) return base.ProcessCmdKey(ref msg, keyData);
        }
        else if (keyData == Keymap.Get(EditorCommand.CodeWorkspace))
        {
            ToggleCodeWorkspace(true);
            return true;
        }

        // Cannot just look at ActiveControl: the text boxes in the property panel / code area are nested inside containers, and the direct child is the container,
        // Otherwise Ctrl+A / Delete are stolen by the global key table below (deleting a character in an edit box becomes deleting an entity). Find the real focus control recursively.
        bool editingText = FocusedLeaf() is TextBoxBase;
        if (editingText)
        {
            // Text box focus: these key combinations are unrelated to input and absent from the key table (Ctrl+B etc. open the battle editor), so keep them hardcoded.
            switch (keyData)
            {
                case Keys.Control | Keys.B: EditSelectedBattle(); return true;
                case Keys.Control | Keys.Shift | Keys.B: EditSelectedDialogue(); return true;
                case Keys.Control | Keys.Shift | Keys.K: EditSelectedCutscene(); return true;
                case Keys.Control | Keys.Shift | Keys.E: EditVanillaDialogue(); return true;
            }
            // Save/save as/open plus F11 / Ctrl+= / Ctrl+- still pass through in text boxes (the old implementation also handled them before the text box check).
            if (Keymap.ResolveCommand(keyData, false, canvasFocused: false, textInput: true) is { } textCommand
                && ExecuteEditorCommand(textCommand))
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (_doc != null)
        {
            // Entity editing key combinations absent from the key table: left unchanged (the shortcut settings dialog does not offer these actions).
            switch (keyData)
            {
                case Keys.Control | Keys.B: EditSelectedBattle(); return true;
                case Keys.Control | Keys.Shift | Keys.B: EditSelectedDialogue(); return true;
                case Keys.Control | Keys.Shift | Keys.K: EditSelectedCutscene(); return true;
                case Keys.Control | Keys.Shift | Keys.E: EditVanillaDialogue(); return true;
            }
            bool canvasFocused = ActiveControl == _canvas;
            // Contextual priority (see the Keymap class comment): when the tool is select and the selection is non-empty, Q/E/A/D/L/R/V/H are interpreted as transforms.
            bool transformContext = canvasFocused && _canvas.Tool == EditorTool.Select && _doc.Selection.Count > 0;
            // P0-5/P1-5: no second set of hardcoded shortcuts is kept any more. Every action in the key table is resolved + dispatched by Keymap,
            // so old keys no longer keep working "secretly" after a rebind. The resolution result is independent of canvas focus (pressing
            // Ctrl+Z / Ctrl+S / Delete in the room list/layer panel still works), and only canvas-only actions such as tool switching, nudging and transforms require canvas focus.
            if (Keymap.ResolveCommand(keyData, transformContext, canvasFocused) is { } command
                && ExecuteEditorCommand(command))
                return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
        // With no file open, F11 / Ctrl+= / Ctrl+- still work (the old implementation put these three before the text box check).
        if (Keymap.ResolveCommand(keyData, false, canvasFocused: false, textInput: true) is { } idleCommand
            && idleCommand is EditorCommand.ToggleFullscreen or EditorCommand.ZoomIn or EditorCommand.ZoomOut
            && ExecuteEditorCommand(idleCommand))
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------- keymap (P0-5)

    /// <summary>
    /// Actions hit in the key table are dispatched here. Returning false = the action does not apply in the current state (for example pressing a transform key with nothing selected),
    /// letting the key fall through to base and avoiding "the key was swallowed but the UI did nothing".
    /// Every action that modifies the selected entities goes through <see cref="TransformSelection"/> or <see cref="NudgeKeyboard"/>:
    /// they are responsible for one undo entry per keypress, refreshing the canvas/property panel and stating in the status bar what just happened.
    /// Contextual priority makes the same letter mean different things in different states (V = flip horizontally when selected, V = select tool when not),
    /// and this status bar message tells the user "which action the last keypress was interpreted as".
    /// </summary>
    private bool ExecuteEditorCommand(EditorCommand command)
    {
        switch (command)
        {
            // Tools: digit keys switch at any time; whether the letter compatibility keys reach here is decided by Keymap's context rules.
            case EditorCommand.ToolSelect: SetTool(EditorTool.Select); return true;
            case EditorCommand.ToolPan: SetTool(EditorTool.Pan); return true;
            case EditorCommand.ToolPlace: SetTool(EditorTool.Place); return true;
            case EditorCommand.ToolErase: SetTool(EditorTool.Erase); return true;
            case EditorCommand.ToolTile: SetTool(EditorTool.Tile); return true;
            case EditorCommand.ToolTileRect: SetTool(EditorTool.TileRect); return true;
            case EditorCommand.ToolTileLine: SetTool(EditorTool.TileLine); return true;
            case EditorCommand.ToolTileCircle: SetTool(EditorTool.TileCircle); return true;
            case EditorCommand.ToolTileEllipse: SetTool(EditorTool.TileEllipse); return true;
            case EditorCommand.ToolTileFill: SetTool(EditorTool.TileFill); return true;
            case EditorCommand.ToolTileSelect: SetTool(EditorTool.TileSelect); return true;

            case EditorCommand.SelectAll: SelectAllInstances(); return true;
            case EditorCommand.InvertSelection: InvertSelection(); return true;
            case EditorCommand.ClearSelection:
                // Swallow the key even with an empty selection: otherwise pressing Esc with nothing selected is treated by the system as "cancel" and beeps.
                if (_doc == null) return false;
                _doc.ClearSelection();
                UpdateSelectionStatus();
                UpdateStatus();
                return true;
            case EditorCommand.Delete: DeleteSelection(); return true;
            case EditorCommand.Copy: CopySelection(); return true;
            case EditorCommand.Cut: CutSelection(); return true;
            case EditorCommand.Paste: PasteClipboard(); return true;
            case EditorCommand.Duplicate: DuplicateSelection(); return true;
            case EditorCommand.Undo: DoUndo(); return true;
            case EditorCommand.Redo: DoRedo(); return true;
            case EditorCommand.Save: Save(false); return true;
            case EditorCommand.SaveAs: Save(true); return true;
            case EditorCommand.Open: OpenDialog(); return true;
            case EditorCommand.Find: return FocusRoomFilter();
            case EditorCommand.DialogueSearch: SearchVanillaDialogue(); return true;
            case EditorCommand.StoryView: ShowStoryScript(); return true;
            case EditorCommand.CodeWorkspace: ToggleCodeWorkspace(); return true;
            case EditorCommand.NewRoom: NewRoomDialog(true); return true;
            case EditorCommand.NewRoomBlank: NewRoomDialog(false); return true;
            case EditorCommand.DuplicateRoom: DuplicateRoomQuick(); return true;
            case EditorCommand.DeleteRoom: DeleteRoomAction(); return true;
            case EditorCommand.RenameRoom: RenameRoomDialog(); return true;
            case EditorCommand.RenameLayer: RenameLayerDialog(); return true;
            case EditorCommand.AddInstanceLayer: AddLayerAction(false); return true;
            case EditorCommand.AddTileLayer: AddLayerAction(true); return true;
            case EditorCommand.MoveLayerUp: MoveLayerAction(-1); return true;
            case EditorCommand.MoveLayerDown: MoveLayerAction(1); return true;
            case EditorCommand.RefreshRender: _canvas.RefreshRoom(); return true;
            case EditorCommand.ResourceBrowser: ShowResourceBrowser(); return true;

            case EditorCommand.ToggleGrid:
                if (_gridItem == null) return false;
                _gridItem.Checked = !_gridItem.Checked;
                _canvas.ShowGrid = _gridItem.Checked;
                _canvas.Invalidate();
                UpdateToolStatus();
                _statusLeft.Text = _gridItem.Checked ? "网格：显示" : "网格：隐藏";
                return true;
            case EditorCommand.ToggleHelpers:
                if (_helperItem == null) return false;
                _helperItem.Checked = !_helperItem.Checked;
                _canvas.ShowHelpers = _helperItem.Checked;
                _canvas.Invalidate();
                UpdateToolStatus();
                _statusLeft.Text = _helperItem.Checked ? "辅助对象：显示" : "辅助对象：隐藏";
                return true;
            // Return keyboard focus to the canvas after zooming: otherwise the focus stays on the menu/panel after Ctrl+= and arrow-key nudging does nothing.
            case EditorCommand.ZoomIn: _canvas.ZoomBy(1.25f); _canvas.Focus(); return true;
            case EditorCommand.ZoomOut: _canvas.ZoomBy(0.8f); _canvas.Focus(); return true;
            case EditorCommand.ZoomActual: _canvas.SetZoom(1f); _canvas.Focus(); return true;
            case EditorCommand.ZoomFit: _canvas.FitToView(); _canvas.Focus(); return true;
            case EditorCommand.ToggleFullscreen: return ToggleFullscreenMode();

            // Arrow-key nudging: step Ctrl 10 / Shift 8 / otherwise 1, semantics unchanged from before (Ctrl is the new coarse adjust).
            case EditorCommand.NudgeLeft: return NudgeKeyboard(-KeyboardNudgeStep(), 0, "左");
            case EditorCommand.NudgeRight: return NudgeKeyboard(KeyboardNudgeStep(), 0, "右");
            case EditorCommand.NudgeUp: return NudgeKeyboard(0, -KeyboardNudgeStep(), "上");
            case EditorCommand.NudgeDown: return NudgeKeyboard(0, KeyboardNudgeStep(), "下");

            case EditorCommand.TransformWidthDec: return TransformSelection(EditorDocument.SelectionTransform.WidthDec, "已收窄 {0} 个实体的宽度");
            case EditorCommand.TransformWidthInc: return TransformSelection(EditorDocument.SelectionTransform.WidthInc, "已加宽 {0} 个实体的宽度");
            case EditorCommand.TransformHeightDec: return TransformSelection(EditorDocument.SelectionTransform.HeightDec, "已压低 {0} 个实体的高度");
            case EditorCommand.TransformHeightInc: return TransformSelection(EditorDocument.SelectionTransform.HeightInc, "已增高 {0} 个实体的高度");
            case EditorCommand.RotateCCW: return TransformSelection(EditorDocument.SelectionTransform.RotateCCW, "已逆时针旋转 {0} 个实体 90°");
            case EditorCommand.RotateCW: return TransformSelection(EditorDocument.SelectionTransform.RotateCW, "已顺时针旋转 {0} 个实体 90°");
            case EditorCommand.FlipH: return TransformSelection(EditorDocument.SelectionTransform.FlipX, "已翻转 {0} 个实体的 X 轴（左右）");
            case EditorCommand.FlipV: return TransformSelection(EditorDocument.SelectionTransform.FlipY, "已翻转 {0} 个实体的 Y 轴（上下）");
            case EditorCommand.SelectSimilar: return SelectSimilarFromSelection();

            // Native tile flip/rotate (Shift+R/V/H): applies to the selected tile cells and does not interfere with entity transforms (bare R/V/H).
            case EditorCommand.RotateTile90: return TransformTileFlags(TileFlags.Op.Rotate90, "已旋转 {0} 个原生图块 90°");
            case EditorCommand.FlipTileX: return TransformTileFlags(TileFlags.Op.FlipHorizontal, "已水平镜像 {0} 个原生图块");
            case EditorCommand.FlipTileY: return TransformTileFlags(TileFlags.Op.FlipVertical, "已垂直镜像 {0} 个原生图块");
            default: return false;
        }
    }

    /// <summary>
    /// Applies one keyboard transform and shows a status message. Shift = proportional (Lönn's lock ratio), otherwise only one axis changes.
    /// Returns false when nothing is selected (key not swallowed), so users can tell "this key does nothing right now" instead of the UI simply not reacting.
    /// </summary>
    private bool TransformSelection(EditorDocument.SelectionTransform op, string messageFormat)
    {
        if (_doc == null || _doc.Selection.Count == 0) return false;
        bool proportional = (ModifierKeys & Keys.Shift) != 0;
        int n = _doc.ApplySelectionTransform(op, KeyboardNudgeStep(), proportional);
        if (n == 0) return false;
        _canvas.RefreshRoom();
        if (_doc.Selection.Count == 1) RebuildInspector();
        UpdateTitle();
        _statusLeft.Text = string.Format(messageFormat, n) + (proportional ? "（Shift 等比）" : "");
        return true;
    }

    /// <summary>
    /// Native tile flip/rotate (P0-7's keyboard entry, Shift+R/V/H by default).
    /// The target is decided by EditorDocument.ApplyTileFlags: the tile multi-selection first, otherwise the single cell selected in the property panel.
    /// Returns false when there is no cell to change (key not swallowed), so users do not think the key did nothing.
    /// </summary>
    private bool TransformTileFlags(TileFlags.Op op, string messageFormat)
    {
        if (_doc?.Room == null) return false;
        int n = _doc.ApplyTileFlags(op);
        if (n == 0) return false;
        _canvas.RefreshRoom();
        UpdateTitle();
        RebuildInspector();   // The Flags row in the panel must follow (when triggered from the keyboard the focus is not on the panel, so a direct rebuild is safe)
        _statusLeft.Text = string.Format(messageFormat, n);
        return true;
    }

    /// <summary>
    /// Native tile flip/rotate triggered by the property panel button. The difference from the keyboard entry (TransformTileFlags does not swallow the key):
    /// here the user explicitly clicked a button, so a status message is given even when no cell changed.
    /// </summary>
    private void ApplyNativeTileFlags(TileFlags.Op op, string messageFormat)
    {
        if (_doc?.Room == null) return;
        int n = _doc.ApplyTileFlags(op);
        if (n == 0)
        {
            _statusLeft.Text = "没有可翻转的原生图块（空格子不处理）";
            return;
        }
        _canvas.RefreshRoom();
        UpdateTitle();
        _statusLeft.Text = string.Format(messageFormat, n);
        BeginInvoke(new Action(RebuildInspector));   // The Flags row in the panel must be updated as well
    }

    /// <summary>Arrow-key nudging with a status message (the old Nudge only changed data silently, so users could not tell whether anything moved).</summary>
    private bool NudgeKeyboard(int dx, int dy, string direction)
    {
        if (_doc?.Room == null) return false;
        bool tiles = _doc.TileSelectionCount > 0;
        int n = tiles ? _doc.TileSelectionCount : _doc.Selection.Count;
        if (n == 0) return false;
        Nudge(dx, dy);
        int distance = Math.Abs(dx) + Math.Abs(dy);
        _statusLeft.Text = $"已向{direction}移动 {n} 个{(tiles ? "瓦片" : "实体")} {distance}px";
        return true;
    }

    /// <summary>Arrow-key step: Ctrl 10px (coarse) / Shift 8px (old behaviour, one full grid cell) / otherwise 1px.</summary>
    private int KeyboardNudgeStep()
    {
        if ((ModifierKeys & Keys.Control) != 0) return 10;
        if ((ModifierKeys & Keys.Shift) != 0) return 8;
        return 1;
    }

    /// <summary>
    /// Keyboard "select same kind" (P0-7): uses the first entity in the selection as the template and adds every instance with the same ObjectDefinition to the selection.
    /// Shift+double-click is the graphical entry, Ctrl+Shift+I the keyboard entry (see the Keymap default table).
    /// </summary>
    private bool SelectSimilarFromSelection()
    {
        if (_doc?.Room == null || _doc.Selection.Count == 0) return false;
        var template = _doc.Selection[0];
        var same = RoomEdit.SameObjectInstances(_doc.Room, template);
        if (same.Count == 0) return false;
        _doc.SelectMany(same, true); // Keep the current selection and add the same-kind ones
        _canvas.RefreshRoom();
        RebuildInspector();
        var name = template.ObjectDefinition?.Name?.Content is { Length: > 0 } n ? n : "(无对象)";
        _statusLeft.Text = $"已选中 {_doc.Selection.Count} 个实体（同类 {name}）";
        return true;
    }

    /// <summary>Focuses the room filter box (corresponds to Keymap.Find); Ctrl+F previously had no behaviour at all.</summary>
    private bool FocusRoomFilter()
    {
        _roomFilter.Focus();
        _roomFilter.SelectAll();
        _statusLeft.Text = "已聚焦房间筛选框：输入关键字过滤，Esc 取消选择";
        return true;
    }

    /// <summary>
    /// F11 fullscreen: hide the border + maximize. P1-4: record the border style / window state / rectangle before entering and restore them exactly on exit —
    /// the old implementation always restored to "normal + sizable", so entering fullscreen from the maximized state and exiting left a small window (the window position was lost too).
    /// Esc does not enter/leave fullscreen (to avoid competing with "clear selection"); only F11 exits.
    /// </summary>
    private bool ToggleFullscreenMode()
    {
        if (!_isFullscreen)
        {
            _preFullscreenBorder = FormBorderStyle;
            _preFullscreenState = WindowState;
            _preFullscreenBounds = Bounds;
            _isFullscreen = true;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            // Keys can be rebound, so the hint does not hardcode F11: it takes the current binding and points at the menu when unbound.
            string exitKey = Keymap.Describe(EditorCommand.ToggleFullscreen);
            SetStatusLine(exitKey.Length > 0 && exitKey != "未绑定"
                ? $"已进入全屏（{exitKey} 退出；窗口位置与大小已记录）"
                : "已进入全屏（用「视图 → 全屏」退出；窗口位置与大小已记录）");
        }
        else
        {
            FormBorderStyle = _preFullscreenBorder;
            WindowState = _preFullscreenState;
            // Write the rectangle back when restoring the normal state: switching Maximized→Normal makes Windows pick a size on its own.
            if (_preFullscreenState == FormWindowState.Normal && _preFullscreenBounds.Width > 0 && _preFullscreenBounds.Height > 0)
                Bounds = _preFullscreenBounds;
            _isFullscreen = false;
            SetStatusLine("已退出全屏（窗口位置与大小已恢复）");
        }
        return true;
    }

    /// <summary>Opens the shortcut settings dialog (P0-5): the dialog handles capturing and Keymap.Save() itself.</summary>
    private void ShowKeymapDialog()
    {
        using var dialog = new KeymapDialog();
        dialog.ShowDialog(this);
        // Clicking "Done" in the dialog writes Keymap directly and persists it; cancel has already been rolled back by the dialog. In both cases recomputing the menu once is the safest.
        if (_mainMenu != null) MenuShortcuts.RefreshAll(_mainMenu.Items);
        UpdateStatus();
    }

    // ------------------------------------------------- P1-3 / P1-8 / P1-10

    /// <summary>P1-8 undo limit: the value is stored in %APPDATA%\Neutraled\settings.json (same directory as mapedit-keys.json) and applies to the current document immediately after the change.</summary>
    private void ShowUndoLimitDialog()
    {
        int current = _doc?.UndoLimit ?? EditorPrefs.LoadUndoLimit();
        using var dialog = new UndoLimitDialog(current);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        int value = EditorPrefs.ClampUndoLimit(dialog.Value);
        bool saved = EditorPrefs.SaveUndoLimit(value);
        if (_doc != null) _doc.UndoLimit = value;
        UpdateUndoState();
        SetStatusLine(
            $"撤销上限已设为 {value} 步" + (saved ? "" : "（写设置文件失败，本次运行内有效）"),
            "设置文件: " + EditorPrefs.FilePath);
    }

    /// <summary>
    /// P1-10 export the current room as PNG (1× native size; layer visibility/grid/guides follow the canvas' current state).
    /// Export failures (disk full / no write permission / illegal path) must be visible to the user: both the status bar and a dialog, never silent.
    /// </summary>
    private void ExportRoomImage()
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("没有打开房间，无法导出图片");
            return;
        }
        string roomName = _doc.RoomName();
        string initialDir = string.Empty;
        if (_doc.FilePath.Length > 0)
        {
            try { initialDir = Path.GetDirectoryName(_doc.FilePath) ?? string.Empty; } catch { }
        }
        using var dlg = new ExportImageDialog(initialDir, SanitizeFileName(roomName) + ".png");
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string target = dlg.FilePath;
        var bmp = _canvas.RenderExport(dlg.IncludeGuides);
        if (bmp == null)
        {
            SetStatusLine("导出失败：当前房间渲染不出图片");
            MessageBox.Show(this, "导出失败：当前房间渲染不出图片。", "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        using (bmp)
        {
            try
            {
                bmp.Save(target, ImageFormat.Png);
                SetStatusLine($"已导出房间图片：{Path.GetFileName(target)}（{bmp.Width}×{bmp.Height}）" + (dlg.IncludeGuides ? " · 含网格/辅助" : ""),
                    "图片: " + target + "\n尺寸: " + bmp.Width + "×" + bmp.Height);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[export] failed: " + ex.Message);
                SetStatusLine("导出房间图片失败：" + ex.Message);
                MessageBox.Show(this, "导出房间图片失败：\n" + ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    // ------------------------------------------------------- P2-7 batch replace

    /// <summary>P2-7: batch replace tiles / instances. Current room = one undo entry; whole chapter = death backup first, then room-by-room replace, not undoable.</summary>
    private void ShowBulkReplaceDialog()
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("先打开一个房间，再用批量替换");
            return;
        }
        if (IsBaselineEdit())
        {
            MessageBox.Show(this,
                "基线编辑会话不能批量替换：跨房间改动会直接落到原版 data.win。\n" +
                "请先「文件 → 另存为」到一个工作文件，或改用游戏文件的章节打开。",
                "批量替换", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var objects = _doc.Game.Data.GameObjects?.Where(o => o != null).ToList();
        using var dlg = new BulkReplaceDialog(objects, BuildBulkReplaceInitial(), BuildBulkReplacePreview);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Result == null) return;
        var req = dlg.Result;
        if (dlg.AllRooms) RunBulkReplaceAllRooms(req);
        else RunBulkReplaceCurrentRoom(req);
    }

    /// <summary>Prefill: if all selected instances point to the same object → use it as the source object; otherwise use the current native brush as the source tile id.</summary>
    private BulkReplaceRequest? BuildBulkReplaceInitial()
    {
        if (_doc == null) return null;
        var defs = _doc.Selection
            .Select(i => i.ObjectDefinition)
            .Where(o => o != null)
            .Distinct()
            .ToList();
        if (defs.Count == 1 && defs[0] != null)
            return new BulkReplaceRequest { Kind = BulkReplaceKind.Instances, SourceObject = defs[0] };
        var brush = _canvas.NativeBrush;
        if (brush != null && brush.TileId > 0)
            return new BulkReplaceRequest
            {
                Kind = BulkReplaceKind.Tiles,
                SourceTileId = brush.TileId,
                SourceBackground = brush.Background,
            };
        return null;
    }

    private BulkReplacePreview BuildBulkReplacePreview(BulkReplaceRequest? request)
    {
        var preview = new BulkReplacePreview();
        if (request == null || _doc == null) return preview;
        if (_doc.Room != null) preview.RoomHits = BulkReplace.Count(_doc.Room, request);
        var rooms = _doc.Game.Rooms.ToList();
        preview.AllHits = BulkReplace.CountAll(rooms, request, out int roomsWithHits);
        preview.AllRooms = roomsWithHits;
        return preview;
    }

    private void RunBulkReplaceCurrentRoom(BulkReplaceRequest request)
    {
        if (_doc == null) return;
        int changed = _doc.ReplaceInRoom(request);
        if (changed <= 0)
        {
            SetStatusLine("批量替换：当前房间没有命中任何格子 / 实例");
            return;
        }
        _canvas.RefreshRoom();
        RebuildRoomList();
        UpdateTitle();
        string msg = $"已替换 {changed} 处（{request.Describe()}）；可 Ctrl+Z 撤销。";
        SetStatusLine(msg);
        PushFeedback(msg);
    }

    private void RunBulkReplaceAllRooms(BulkReplaceRequest request)
    {
        if (_doc == null) return;
        var rooms = _doc.Game.Rooms.ToList();
        int count = BulkReplace.CountAll(rooms, request, out int roomsWithHits);
        if (count <= 0)
        {
            SetStatusLine("批量替换：全章节没有命中任何格子 / 实例");
            return;
        }
        var confirm = MessageBox.Show(this,
            $"全章节替换：命中 {count} 处 / {roomsWithHits} 个房间。\n\n" +
            "会先把当前 data.win 复制成一份「死亡备份」（<文件名>.bak，并轮转旧备份），然后逐房间直接改内存里的房间数据。\n" +
            "这个操作不能撤销：撤不回来只能用刚才的备份手动恢复。\n\n确定继续？",
            "全章节批量替换", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;
        string? backup = EditorDocument.ForceBackup(_doc.FilePath);
        if (backup == null)
        {
            MessageBox.Show(this, "死亡备份失败（磁盘满 / 无权限 / 路径不可写），已中止替换。",
                "全章节批量替换", MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetStatusLine("全章节替换已中止：死亡备份失败");
            return;
        }
        int done = 0;
        int totalChanged = 0;
        string? failure = null;
        var previous = Cursor;
        Cursor = Cursors.WaitCursor;
        try
        {
            for (int i = 0; i < rooms.Count; i++)
            {
                try
                {
                    totalChanged += BulkReplace.Apply(rooms[i], request);
                    done++;
                }
                catch (Exception ex)
                {
                    failure = $"已完成 {done} 个房间，第 {done + 1} 个失败：{ex.Message}";
                    Console.Error.WriteLine("[bulkreplace] " + failure);
                    break;
                }
            }
        }
        finally { Cursor = previous; }
        _doc.MarkAllRoomsDirty(rooms);
        _canvas.RefreshRoom();
        RebuildRoomList();
        UpdateTitle();
        UpdateStatus();
        if (failure != null)
        {
            SetStatusLine("全章节替换中途停止：" + failure, "备份: " + backup);
            PushFeedback("全章节替换中途停止：" + failure);
            MessageBox.Show(this, "全章节替换中途停止。\n\n" + failure + "\n\n备份: " + backup,
                "批量替换失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        string msg = $"全章节替换完成：{totalChanged} 处 / {roomsWithHits} 个房间（扫了 {done} 个房间）；备份 {Path.GetFileName(backup)}";
        SetStatusLine(msg, "备份: " + backup + "\n全章节替换不可撤销");
        PushFeedback(msg);
    }

    /// <summary>Turns a room name into a legal file name (room names may contain / : * etc., which throw when used directly as a file name on Windows).</summary>
    private static string SanitizeFileName(string? name)
    {
        string text = (name ?? string.Empty).Trim();
        if (text.Length == 0) return "room";
        foreach (char c in Path.GetInvalidFileNameChars()) text = text.Replace(c, '_');
        return text;
    }

    /// <summary>Rebuilds the "Recent" submenu: entries = chapter + middle-elided directory, hover shows the full path, and a final entry clears the list.</summary>
    private void RebuildRecentMenu()
    {
        if (_miRecent == null) return;
        _miRecent.DropDownItems.Clear();
        if (_recent.Count == 0)
        {
            var empty = Theme.Item("（还没有成功打开过文件）");
            empty.Enabled = false;
            _miRecent.DropDownItems.Add(empty);
            return;
        }
        for (int i = 0; i < _recent.Paths.Count; i++)
        {
            string path = _recent.Paths[i];
            var item = Theme.Item(MenuSafe((i + 1) + ". " + RecentFiles.Describe(path)));
            // P1-12: entry text is compacted (directory middle elided); the full path and "what clicking does" go into the description.
            item.ToolTipText = path + "（文件被删或不是 data.win 时会自动从列表移除，不弹窗）";
            string captured = path;
            item.Click += (s, e) => OpenRecent(captured);
            _miRecent.DropDownItems.Add(item);
        }
        _miRecent.DropDownItems.Add(new ToolStripSeparator());
        var clearRecent = Theme.Item("清除最近打开列表", (s, e) => ClearRecentFiles());
        clearRecent.ToolTipText = "清空最近打开记录（只删列表文件，不影响任何 data.win）。";
        _miRecent.DropDownItems.Add(clearRecent);
    }

    /// <summary>
    /// P1-3 open one entry from "Recent". If it cannot be opened (file deleted / not a data.win) → remove it from the list + explain in the status bar,
    /// without a modal dialog; if the user cancelled in the "unsaved changes" prompt the entry is kept.
    /// </summary>
    private void OpenRecent(string path)
    {
        switch (OpenPath(path, false, silentFailure: true))
        {
            case OpenOutcome.Opened:
                return;
            case OpenOutcome.Cancelled:
                SetStatusLine("已取消打开：" + path);
                return;
        }
        if (_recent.Remove(path)) _recent.Save(RecentFiles.FilePath(FindGameRoot()));
        RebuildRecentMenu();
        SetStatusLine("最近打开失败，已从列表移除：" + path, "失效条目: " + path);
    }

    private void ClearRecentFiles()
    {
        if (_recent.Count == 0)
        {
            SetStatusLine("最近打开列表已经是空的");
            return;
        }
        _recent.Clear();
        _recent.Save(RecentFiles.FilePath(FindGameRoot()));
        RebuildRecentMenu();
        SetStatusLine("已清空最近打开列表");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space)
        {
            _canvas.SpaceHeld = true;
            if (ActiveControl == _canvas) Cursor = Cursors.Hand;
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space) _canvas.SpaceHeld = false;
        base.OnKeyUp(e);
    }

    // -------------------------------------------------------- entity capabilities

    /// <summary>
    /// Decides what Mod content can be attached to an instance: enemies (name/parent chain enemy|monster|boss, or a battle marker in the events) → battle only;
    /// interactable entities (Other_10 or npc|sign|door|shop…) → dialogue/cutscene only; all other ordinary entities → all disabled.
    /// This is a UI-level restriction only; no saved data is changed.
    /// </summary>
    private EntityCapability CapabilityOf(UndertaleRoom.GameObject inst)
    {
        var objectName = GameData.Name(inst.ObjectDefinition?.Name);
        if (objectName.Length > 0 && _capabilityCache.TryGetValue(objectName, out var cached)) return cached;

        var info = GetVanillaInfo(inst);
        bool interaction = info?.InteractionEvent != null;
        // The battle marker must read the event code text: VanillaCode.Decompile caches by UndertaleCode internally, so repeated calls are cheap.
        bool battleMarker = false;
        bool battleFields = false;
        if (info?.Events != null && _vanilla != null)
        {
            foreach (var ev in info.Events)
            {
                if (ev.Code == null) continue;
                // The same decompiled text is used for both kinds of evidence: ordinary battle flow markers + enemy instance fields (mydmg/myself).
                var text = _vanilla.Decompile(ev.Code);
                if (!battleMarker && EntityCapabilities.LooksLikeBattleCode(text)) battleMarker = true;
                if (!battleFields && EntityCapabilities.LooksLikeBattleFields(text)) battleFields = true;
                if (battleMarker && battleFields) break;
            }
        }
        var cap = EntityCapabilities.Evaluate(objectName, info?.ParentChain, interaction, battleMarker, battleFields);
        if (objectName.Length > 0) _capabilityCache[objectName] = cap;
        return cap;
    }

    /// <summary>Refreshes the availability and hover reasons of the top bar menu + the property panel shortcut buttons.</summary>
    private void UpdateEntityEntryStates()
    {
        EntityCapability? cap = null;
        string commonReason;
        if (_doc == null) commonReason = "先打开一个 data.win。";
        else if (_doc.Selection.Count == 0) commonReason = "先在地图上选中一个实体。";
        else if (_doc.Selection.Count > 1) commonReason = "已选中多个实体：编辑战斗/对话/剧情需要只选中一个实体。";
        else { cap = CapabilityOf(_doc.Selection[0]); commonReason = ""; }

        var roomName = _doc?.RoomName() ?? "";
        uint instId = _doc != null && _doc.Selection.Count == 1 ? _doc.Selection[0].InstanceID : 0;
        bool boundBattle = cap != null && _battles?.ForInstance(roomName, instId) != null;
        bool boundDialogue = cap != null && _battles?.DialogueForInstance(roomName, instId) != null;
        bool boundCutscene = cap != null && _battles?.CutsceneForInstance(roomName, instId) != null;

        ApplyEntityEntry(_miBattleEdit, _quickBattleBtn, EntityAbility.Battle, cap, commonReason, boundBattle);
        ApplyEntityEntry(_miDialogueEdit, _quickDialogueBtn, EntityAbility.Dialogue, cap, commonReason, boundDialogue);
        ApplyEntityEntry(_miCutsceneEdit, _quickCutsceneBtn, EntityAbility.Cutscene, cap, commonReason, boundCutscene);
    }

    private void ApplyEntityEntry(ToolStripMenuItem? menuItem, Button? button, EntityAbility ability,
        EntityCapability? cap, string commonReason, bool bound)
    {
        bool enabled;
        string reason;
        if (cap == null)
        {
            enabled = false;
            reason = commonReason;
        }
        else if (cap.Allows(ability) || bound)
        {
            // Content that is already bound can always be edited/unbound further: the capability check only blocks "new" creation.
            enabled = true;
            reason = "";
        }
        else
        {
            enabled = false;
            reason = cap.BlockedReason(ability) ?? cap.Summary;
        }

        if (menuItem != null)
        {
            menuItem.Enabled = enabled;
            menuItem.ToolTipText = enabled ? "" : "不可用：" + reason;
            menuItem.AccessibleDescription = enabled ? "" : reason;
        }
        if (button != null)
        {
            button.Enabled = enabled;
            var normal = button.Tag as string ?? "";
            _entityTip.SetToolTip(button, enabled ? normal : "不可用：" + reason);
            button.AccessibleDescription = enabled ? "" : reason;
        }
    }

    /// <summary>
    /// "Advanced (ignore capability limits)" entry: warn first, and only open the editor with force after confirmation.
    /// When target is null, the single-selection semantics of the top bar/shortcut apply; the canvas context menu explicitly passes the instance locked by the right click.
    /// </summary>
    private void ForceEntityEntry(EntityAbility ability, UndertaleRoom.GameObject? target = null)
    {
        if (_doc?.Room == null) return;
        var inst = target;
        if (inst == null)
        {
            if (_doc.Selection.Count != 1)
            {
                MessageBox.Show(this, "请先在地图上只选中一个实体。", "高级", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            inst = _doc.Selection[0];
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "这个实体已不在当前房间，无法编辑它的" + EntityLabel(ability) + "。";
            return;
        }
        var cap = CapabilityOf(inst);
        var label = EntityLabel(ability);
        if (!cap.Allows(ability))
        {
            var reason = cap.BlockedReason(ability) ?? cap.Summary;
            var answer = MessageBox.Show(this,
                "这个实体默认不允许添加" + label + "：\n\n" + reason +
                "\n\n仍然强制添加吗？生成的 mod 里可能出现「实体不响应 / 没有交互」的情况。",
                "高级：强制添加" + label, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes) return;
        }
        OpenEntityEntry(ability, force: true, inst);
    }

    private void OpenEntityEntry(EntityAbility ability, bool force, UndertaleRoom.GameObject inst)
    {
        switch (ability)
        {
            case EntityAbility.Battle: EditInstanceBattle(inst, force); break;
            case EntityAbility.Dialogue: EditInstanceDialogue(inst, force); break;
            default: EditInstanceCutscene(inst, force); break;
        }
    }

    /// <summary>Whether the instance currently belongs to the current room (in a layer instance list or the room's GameObjects) — the menu target may be a stale snapshot.</summary>
    private bool IsInCurrentRoom(UndertaleRoom.GameObject inst)
        => _doc?.Room != null &&
           (RoomEdit.LayerOf(_doc.Room, inst) != null || (_doc.Room.GameObjects?.Contains(inst) ?? false));

    private static string EntityLabel(EntityAbility ability) => ability switch
    {
        EntityAbility.Battle => "战斗",
        EntityAbility.Dialogue => "对话",
        _ => "剧情",
    };

    private void ShowCapabilityBlocked(EntityCapability cap, EntityAbility ability)
    {
        var label = EntityLabel(ability);
        var reason = cap.BlockedReason(ability) ?? cap.Summary;
        _statusLeft.Text = "不能添加" + label + "：" + reason;
        MessageBox.Show(this,
            "这个实体不适合添加" + label + "：\n\n" + reason +
            "\n\n提示：画布右键 → 高级（忽略能力限制）可以强制添加（不推荐）。",
            "无法添加" + label, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---------------------------------------------------------------- battle binding

    /// <summary>Edits (or creates) the battle bound to the current single selected instance (top bar menu/shortcut entry).</summary>
    private void EditSelectedBattle(bool force = false)
    {
        if (_doc == null) return;
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗配置尚未加载。", "战斗", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Selection.Count != 1)
        {
            MessageBox.Show(this, "请先在地图上选中一个实体（实例），再编辑它的战斗。", "战斗",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        EditInstanceBattle(_doc.Selection[0], force);
    }

    /// <summary>Edits (or creates) the battle bound to the given instance. The canvas context menu passes the right-click target directly and no longer reads Selection.</summary>
    private void EditInstanceBattle(UndertaleRoom.GameObject inst, bool force = false)
    {
        if (_doc?.Room == null) return;
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗配置尚未加载。", "战斗", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "这个实体已不在当前房间，无法编辑它的战斗。";
            return;
        }
        var objectName = GameData.Name(inst.ObjectDefinition?.Name);
        var roomName = _doc.RoomName();
        var existed = _battles.ForInstance(roomName, inst.InstanceID) != null;
        if (!force && !existed)
        {
            var cap = CapabilityOf(inst);
            if (!cap.CanBattle)
            {
                ShowCapabilityBlocked(cap, EntityAbility.Battle);
                return;
            }
        }
        var battle = _battles.GetOrCreateForInstance(roomName, inst.InstanceID, objectName);
        battle.InstanceX = inst.X;
        battle.InstanceY = inst.Y;
        using (var dlg = new BattleEditDialog(_doc.Game, battle, roomName, inst.InstanceID, objectName))
        {
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _battles.Normalize();
                SaveBattles(false);
                _statusLeft.Text = "已保存战斗 " + battle.Id;
                if (_settings.AutoGenerateMod)
                {
                    var gen = AutoGenerateModNow(false);
                    if (gen != null) _statusLeft.Text += ModStatusSuffix(gen);
                }
                RebuildInspector();
            }
            else if (!existed)
            {
                _battles.RemoveBattle(roomName, inst.InstanceID);
            }
        }
    }

    private void SaveBattles(bool notify)
    {
        if (_battles == null || _doc == null) return;
        var root = FindGameRoot();
        // Vanilla baseline editing data is written to Neutraled/editor/ (backup untouched), so the sidecar is always writable;
        // only data.win itself is really protected (the baseline gate in EditorDocument.Save).
        var sidecar = BattleProject.SidecarForEdit(_doc.FilePath, root);
        var result = _battles.Save(sidecar, true, root);
        if (!result.Ok)
        {
            _statusLeft.Text = "编辑配置未保存：" + (result.Error ?? "写入被拒绝");
            if (notify)
                MessageBox.Show(this, result.Error ?? "编辑配置未保存。", "保存编辑配置",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (notify) SetStatusLine("已保存编辑配置 · " + Path.GetFileName(sidecar), "sidecar: " + sidecar);
    }

    /// <summary>Lists all battles; double-click jumps to the bound room and opens the editor.</summary>
    private void ShowBattleList()
    {
        if (_battles == null) return;
        using var dlg = new Form
        {
            Text = "全部战斗",
            Size = new Size(560, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Bg0, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
        foreach (var b in _battles.File.Battles)
        {
            var where = string.IsNullOrWhiteSpace(b.Room) ? "未绑定" : b.Room + " #" + b.InstanceId;
            list.Items.Add(b.Id + "  [" + b.Kind + "]  " + where + "  ·  " + b.Turns.Count + " 回合 / " + b.Enemies.Count + " 敌人");
        }
        dlg.Controls.Add(list);
        var ok = new Button { Text = "编辑", Dock = DockStyle.Bottom, Height = 32 };
        Theme.StyleButton(ok);
        ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var chosen = _battles.File.Battles[list.SelectedIndex];
        if (!string.IsNullOrWhiteSpace(chosen.Room)) OpenRoomByName(chosen.Room);
        var inst = _doc?.Room == null ? null : RoomEdit.AllInstances(_doc.Room)
            .Select(t => t.Inst)
            .FirstOrDefault(i => chosen.InstanceId != 0 && i.InstanceID == chosen.InstanceId);
        if (inst != null)
        {
            _doc!.ClearSelection();
            _doc.SelectOnly(inst);
            RebuildInspector();
        }
        EditSelectedBattle();
    }

    /// <summary>Edits (or creates) the pure dialogue bound to the current single selected instance (top bar menu/shortcut entry).</summary>
    private void EditSelectedDialogue(bool force = false)
    {
        if (_doc == null) return;
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗/对话配置尚未加载。", "对话", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Selection.Count != 1)
        {
            MessageBox.Show(this, "请先在地图上选中一个实体（实例），再编辑它的对话。", "对话",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        EditInstanceDialogue(_doc.Selection[0], force);
    }

    /// <summary>Edits (or creates) the pure dialogue bound to the given instance. The canvas context menu passes the right-click target directly and no longer reads Selection.</summary>
    private void EditInstanceDialogue(UndertaleRoom.GameObject inst, bool force = false)
    {
        if (_doc?.Room == null) return;
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗/对话配置尚未加载。", "对话", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "这个实体已不在当前房间，无法编辑它的对话。";
            return;
        }
        var objectName = GameData.Name(inst.ObjectDefinition?.Name);
        var roomName = _doc.RoomName();
        var existed = _battles.DialogueForInstance(roomName, inst.InstanceID) != null;
        if (!force && !existed)
        {
            var cap = CapabilityOf(inst);
            if (!cap.CanDialogue)
            {
                ShowCapabilityBlocked(cap, EntityAbility.Dialogue);
                return;
            }
        }
        var dialogue = _battles.GetOrCreateDialogueForInstance(roomName, inst.InstanceID, objectName);
        dialogue.InstanceX = inst.X;
        dialogue.InstanceY = inst.Y;
        using (var dlg = new DialogueEditDialog(dialogue, roomName, inst.InstanceID, objectName))
        {
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                dlg.SaveToDialogue();
                _battles.Normalize();
                SaveBattles(false);
                _statusLeft.Text = "已保存对话 " + dialogue.Id;
                if (_settings.AutoGenerateMod)
                {
                    var gen = AutoGenerateModNow(false);
                    if (gen != null) _statusLeft.Text += ModStatusSuffix(gen);
                }
                RebuildInspector();
            }
            else if (!existed)
            {
                _battles.RemoveDialogue(roomName, inst.InstanceID);
            }
        }
    }

    /// <summary>Lists all pure dialogues; double-click jumps to the bound room and opens the editor.</summary>
    private void ShowDialogueList()
    {
        if (_battles == null) return;
        using var dlg = new Form
        {
            Text = "全部对话",
            Size = new Size(560, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Bg0, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
        foreach (var d in _battles.File.Dialogues)
        {
            var where = string.IsNullOrWhiteSpace(d.Room) ? "未绑定" : d.Room + " #" + d.InstanceId;
            list.Items.Add(d.Id + "  " + (d.Enabled ? "" : "[禁用] ") + where + "  ·  " + d.Lines.Count + " 行");
        }
        dlg.Controls.Add(list);
        var ok = new Button { Text = "编辑", Dock = DockStyle.Bottom, Height = 32 };
        Theme.StyleButton(ok);
        ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var chosen = _battles.File.Dialogues[list.SelectedIndex];
        if (!string.IsNullOrWhiteSpace(chosen.Room)) OpenRoomByName(chosen.Room);
        var inst = _doc?.Room == null ? null : RoomEdit.AllInstances(_doc.Room)
            .Select(t => t.Inst)
            .FirstOrDefault(i => chosen.InstanceId != 0 && i.InstanceID == chosen.InstanceId);
        if (inst != null)
        {
            _doc!.ClearSelection();
            _doc.SelectOnly(inst);
            RebuildInspector();
        }
        EditSelectedDialogue();
    }

    /// <summary>Edits (or creates) the simple cutscene bound to the current single selected instance (top bar menu/shortcut entry).</summary>
    private void EditSelectedCutscene(bool force = false)
    {
        if (_doc == null) return;
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗/对话/剧情配置尚未加载。", "剧情", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Selection.Count != 1)
        {
            MessageBox.Show(this, "请先在地图上选中一个实体（实例），再编辑它的剧情。", "剧情",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        EditInstanceCutscene(_doc.Selection[0], force);
    }

    /// <summary>Edits (or creates) the simple cutscene bound to the given instance. The canvas context menu passes the right-click target directly and no longer reads Selection.</summary>
    private void EditInstanceCutscene(UndertaleRoom.GameObject inst, bool force = false)
    {
        if (_doc?.Room == null) return;
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗/对话/剧情配置尚未加载。", "剧情", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "这个实体已不在当前房间，无法编辑它的剧情。";
            return;
        }
        var objectName = GameData.Name(inst.ObjectDefinition?.Name);
        var roomName = _doc.RoomName();
        var existed = _battles.CutsceneForInstance(roomName, inst.InstanceID) != null;
        if (!force && !existed)
        {
            var cap = CapabilityOf(inst);
            if (!cap.CanCutscene)
            {
                ShowCapabilityBlocked(cap, EntityAbility.Cutscene);
                return;
            }
        }
        var cutscene = _battles.GetOrCreateCutsceneForInstance(roomName, inst.InstanceID, objectName);
        cutscene.InstanceX = inst.X;
        cutscene.InstanceY = inst.Y;
        using (var dlg = new CutsceneEditDialog(cutscene, roomName, inst.InstanceID, objectName, CurrentRoomVanillaEvents()))
        {
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                dlg.SaveToCutscene();
                _battles.Normalize();
                SaveBattles(false);
                _statusLeft.Text = "已保存剧情 " + cutscene.Id + "（" + cutscene.Steps.Count + " 步）";
                if (_settings.AutoGenerateMod)
                {
                    var gen = AutoGenerateModNow(false);
                    if (gen != null) _statusLeft.Text += ModStatusSuffix(gen);
                }
                RebuildInspector();
            }
            else if (!existed)
            {
                _battles.RemoveCutscene(roomName, inst.InstanceID);
            }
        }
    }

    /// <summary>Lists all cutscenes; double-click jumps to the bound room and opens the editor.</summary>
    private void ShowCutsceneList()
    {
        if (_battles == null) return;
        using var dlg = new Form
        {
            Text = "全部剧情",
            Size = new Size(620, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Bg0, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
        foreach (var c in _battles.File.Cutscenes)
        {
            var where = string.IsNullOrWhiteSpace(c.Room) ? "未绑定" : c.Room + " #" + c.InstanceId;
            list.Items.Add(c.Id + "  " + (c.Enabled ? "" : "[禁用] ") + "[" + c.Mode + "] " + where + "  ·  " + c.Steps.Count + " 步");
        }
        dlg.Controls.Add(list);
        var ok = new Button { Text = "编辑", Dock = DockStyle.Bottom, Height = 32 };
        Theme.StyleButton(ok);
        ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var chosen = _battles.File.Cutscenes[list.SelectedIndex];
        if (!string.IsNullOrWhiteSpace(chosen.Room)) OpenRoomByName(chosen.Room);
        var inst = _doc?.Room == null ? null : RoomEdit.AllInstances(_doc.Room)
            .Select(t => t.Inst)
            .FirstOrDefault(i => chosen.InstanceId != 0 && i.InstanceID == chosen.InstanceId);
        if (inst != null)
        {
            _doc!.ClearSelection();
            _doc.SelectOnly(inst);
            RebuildInspector();
        }
        EditSelectedCutscene();
    }

    /// <summary>Edits Mod settings entries (the entries of the in-game Neutraled "Mod settings" panel).</summary>
    private void EditSettings()
    {
        if (_battles == null)
        {
            MessageBox.Show(this, "战斗/对话配置尚未加载。", "Mod 设置项", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new SettingsEditDialog(_battles.File.Settings);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _battles.File.Settings = dlg.Result;
        _battles.Normalize();
        SaveBattles(false);
        _statusLeft.Text = "已保存 " + _battles.File.Settings.Count + " 个 Mod 设置项" +
            (_battles.File.Settings.Any(s => s.Feature != "none")
                ? "，切换后实时影响战斗/对话/弹幕伤害"
                : "");
        RebuildInspector();
    }

    /// <summary>Packs the current content into a .ntlmod (Neutraled's mod installer = a zip of the deploy leaf directory, dropped into mods/ or installed via --mod-install).</summary>
    private void ExportNtlmod()
    {
        if (_doc == null || _battles == null)
        {
            MessageBox.Show(this, "请先打开一个 data.win。", "导出 .ntlmod", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var gen = AutoGenerateModNow(false);
        if (gen == null)
        {
            // The most common cause of generation failure is a config validation error (for example a renamed room whose triggers still point at the old name) —
            // so do not just say "no content", otherwise users cannot see the real reason (observed in QA full10 S15.24).
            if (!string.IsNullOrEmpty(_lastGenerateError))
                MessageBox.Show(this, "导出失败：\n\n" + _lastGenerateError, "导出 .ntlmod",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
                MessageBox.Show(this, "还没有可导出的内容（战斗 / 对话 / 剧情 / 文本改写 / 地图改动都为空）。", "导出 .ntlmod",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string leaf = string.IsNullOrWhiteSpace(_battles.File.Mod.Leaf) ? BattleProject.ChapterLeaf(_doc.FilePath) : _battles.File.Mod.Leaf;
        string modId = string.IsNullOrWhiteSpace(_battles.File.Mod.Id) ? "battle.demo" : _battles.File.Mod.Id;
        string dir = Path.Combine(GameRoot(), "Neutraled", "editor", "export");
        string dst = Path.Combine(dir, modId + "-" + leaf + ".ntlmod");
        try
        {
            Directory.CreateDirectory(dir);
            if (File.Exists(dst)) File.Delete(dst);
            System.IO.Compression.ZipFile.CreateFromDirectory(gen.ModDir, dst,
                System.IO.Compression.CompressionLevel.Optimal, false);
            long kb = new FileInfo(dst).Length / 1024;
            string text = "已导出 mod 包：\n" + dst + "\n\n安装：把 .ntlmod 放进 Neutraled/mods/，或用 ntl-gui.exe --mod-install。";
            // Post "exported" to the status bar first: an install prompt follows, and scripts/users may read the status bar first (stuck here in QA full10 S14.3).
            SetStatusLine($"已导出 .ntlmod：{Path.GetFileName(dst)}（{kb} KB）",
            "mod 包: " + dst + "\n安装：把 .ntlmod 放进 Neutraled/mods/，或用 ntl-gui.exe --mod-install");
            var install = MessageBox.Show(this, text + "\n\n现在同时安装到 Neutraled/mods/ 吗？（会替换同名 id 的旧安装）",
                "导出 .ntlmod", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (install == DialogResult.Yes)
            {
                var res = NtlmodInstaller.Install(GameRoot(), dst, leaf);
                SetStatusLine(res.Ok ? "已导出并安装 .ntlmod：" + Path.GetFileName(dst) : "已导出 .ntlmod（安装失败：" + res.Message + "）",
                    res.Ok ? "安装位置: " + res.Target : "安装失败: " + res.Message);
                MessageBox.Show(this, res.Message, "安装 .ntlmod",
                    MessageBoxButtons.OK, res.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                return;
            }
            MessageBox.Show(this, text, "导出 .ntlmod", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导出失败：\n" + ex.Message, "导出 .ntlmod", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "导出 .ntlmod 失败：" + ex.Message;
        }
    }

    /// <summary>Picks a .ntlmod and installs it into Neutraled/mods/ (the editor performs the install itself, without relying on the command line).</summary>
    private void InstallNtlmodFromFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "安装 .ntlmod",
            Filter = "Neutraled mod 包 (*.ntlmod)|*.ntlmod|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var res = NtlmodInstaller.Install(GameRoot(), dlg.FileName);
        MessageBox.Show(this, res.Message, "安装 .ntlmod",
            MessageBoxButtons.OK, res.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        SetStatusLine(res.Ok ? "已安装 .ntlmod：" + Path.GetFileName(dlg.FileName) : "安装失败：" + res.Message,
            res.Ok ? "安装位置: " + res.Target : "安装失败: " + res.Message);
    }

    /// <summary>Generates the config into a deployable Neutraled mod (under the mods/ directory); also called automatically when the document is saved.</summary>
    private void GenerateBattleMod()
    {
        if (_battles == null)
        {
            MessageBox.Show(this, "编辑配置尚未加载。", "生成 Mod", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!HasAnyContent(_battles))
        {
            MessageBox.Show(this, "还没有任何战斗、对话、剧情或文本改写。先在地图上选实体并新建，或用「编辑本房间原版对话…」。", "生成 Mod",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var leaf = PromptLeaf(_battles.File.Mod.Leaf);
        if (leaf == null) return; // Generation cancelled
        _battles.File.Mod.Leaf = leaf;
        try
        {
            SaveBattles(false);
            var r = AutoGenerateModNow(true);
            if (r != null) _statusLeft.Text = "已生成 Mod " + r.ModDir;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "生成失败：" + ex.Message, "生成 Mod", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "生成失败：" + ex.Message;
        }
    }

    private static bool HasAnyContent(BattleProject battles) =>
        battles.File.Battles.Count > 0 || battles.File.Dialogues.Count > 0
        || battles.File.Cutscenes.Count > 0 || battles.File.TextOverrides.Count > 0
        || battles.File.RoomPatches.Count > 0 || battles.File.NewRooms.Count > 0;

    /// <summary>
    /// Baseline data.win for map/room diffing: only the vanilla baseline is diffed (the original file is the baseline and changes go into the mod as roomPatches).
    /// Other targets (game files / deploy artifacts) write changes straight back into data.win on save, without diffing — otherwise the same change would
    /// "written into data.win + also into the mod's roomPatches", so it stacks twice after deployment (instances created twice).
    /// </summary>
    private string? CaptureDiffBase(string path, string? root)
    {
        try
        {
            if (FileRole.Classify(path, root) == FileKind.Baseline) return path;
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Reapplies the map/room diffs from the sidecar when a file is opened. Vanilla baseline: apply into memory and recompute on save from "vanilla vs memory";
    /// other targets: use the file as it was opened as the baseline and leave an existing old sidecar diff alone (data.win is written back as usual, avoiding stacked diffs).
    /// </summary>
    private void RestoreRoomPatchState(string path, string? root)
    {
        if (_doc == null || _battles == null || _diffBaseWin == null) return;
        bool isBaseline = FileRole.Classify(path, root) == FileKind.Baseline;
        if (!isBaseline)
        {
            if (_battles.File.RoomPatches.Count > 0 || _battles.File.NewRooms.Count > 0)
                _startupNote = "sidecar 里有地图差分，但本目标保存时直接把改动写回 data.win（地图改动只在编辑原版 data 时进 mod）";
            return;
        }
        if (_battles.File.RoomPatches.Count == 0 && _battles.File.NewRooms.Count == 0) return;
        try
        {
            var applied = RoomPatchApply.Apply(_doc.Game.Data, _battles.File.RoomPatches, _battles.File.NewRooms);
            if (applied.RoomsPatched > 0 || applied.RoomsAdded > 0)
                _startupNote = $"已回灌 {applied.Describe()}";
            if (applied.Warnings.Count > 0)
                _startupNote = $"回灌地图改动有 {applied.Warnings.Count} 条警告（{applied.Warnings[0]}）";
        }
        catch (Exception ex)
        {
            _startupNote = "回灌地图改动失败：" + ex.Message;
        }
    }

    /// <summary>
    /// Compares the "baseline data.win as opened" with the current in-memory rooms to produce the roomPatches / rooms diff and writes it into the editor config.
    /// Called before saving and before mod generation (so data.win is only an intermediate and map changes also reach the mod).
    /// </summary>
    private RoomDiffResult? ApplyRoomDiff(bool notify)
    {
        if (_doc == null || _battles == null) return null;
        if (string.IsNullOrEmpty(_diffBaseWin) || !File.Exists(_diffBaseWin))
        {
            if (notify) _statusLeft.Text += "；没有房间差分基线，地图改动不会进 mod";
            return null;
        }
        try
        {
            var baseGame = new GameData(_diffBaseWin);
            _baselineGame = baseGame;
            var diff = RoomDiff.Build(baseGame.Data, _doc.Game.Data);
            _battles.File.RoomPatches = diff.Patches;
            _battles.File.NewRooms = diff.NewRooms;
            _lastRoomDiff = diff;
            if (notify)
            {
                _statusLeft.Text = diff.ChangeCount > 0
                    ? $"房间差分：{diff.Patches.Count} 个房间 / {diff.ChangeCount} 处改动 / 新增房间 {diff.NewRooms.Count} 个"
                    : "房间差分：没有地图改动";
                if (diff.Warnings.Count > 0) _statusLeft.Text += $"；警告 {diff.Warnings.Count} 条";
            }
            return diff;
        }
        catch (Exception ex)
        {
            _statusLeft.Text += "；计算房间差分失败：" + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Regenerates the Neutraled mod from the current sidecar (no deploy leaf prompt; uses Mod.Leaf, inferred from the opened chapter when unset).
    /// With notify=false it only writes the status bar and does not interrupt the save flow.
    /// </summary>
    private GenerateResult? AutoGenerateModNow(bool notify)
    {
        if (_battles == null || _doc == null) return null;
        _lastGenerateError = null;
        if (!HasAnyContent(_battles))
        {
            _lastGenerateError = "还没有任何战斗 / 对话 / 剧情 / 文本改写 / 地图改动。";
            if (notify)
                MessageBox.Show(this, "还没有任何战斗、对话、剧情或文本改写配置。", "生成 Mod",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else _statusLeft.Text += "；没有可生成的配置，已跳过";
            return null;
        }
        if (string.IsNullOrWhiteSpace(_battles.File.Mod.Leaf))
            _battles.File.Mod.Leaf = BattleProject.ChapterLeaf(_doc.FilePath);
        // Writes the latest map/room diff into the config before generating (so both saving the document and clicking "regenerate now" carry it).
        if (_doc.Dirty || _lastRoomDiff == null) ApplyRoomDiff(false);
        // Non-vanilla baseline: map changes go straight back into data.win and must not reach the mod again (otherwise instances duplicate after deployment); clear any leftover diff.
        if (string.IsNullOrEmpty(_diffBaseWin))
        {
            _battles.File.RoomPatches.Clear();
            _battles.File.NewRooms.Clear();
        }
        // The baseline (vanilla data.win) is used for judgements such as "does the added room really not exist"; falls back to the current data when there is no baseline.
        var issues = _battles.Validate(_doc.Game, _baselineGame);
        var errors = issues.Where(i => i.IsError).ToList();
        if (errors.Count > 0)
        {
            string detail = string.Join("\n", errors.Select(i => "· " + i.Message));
            _lastGenerateError = "配置有 " + errors.Count + " 个错误，未生成 mod：\n\n" + detail;
            if (notify)
                MessageBox.Show(this, "配置有错误，先修好：\n\n" + detail, "生成 Mod",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
            {
                // Error details do not fit into the one-line status bar (they get truncated) → the main text points the way and the details go into a ToolTip (QA experience #3).
                _statusLeft.Text += "；配置有 " + errors.Count + " 个错误，未生成 mod（详见 战斗 → 立即重新生成 Mod…；悬停看明细）";
                _statusTip.SetToolTip(_statusLeft, "配置错误：\n" + detail);
            }
            return null;
        }
        var r = BattleGenerator.Generate(_battles, Path.Combine(GameRoot(), "Neutraled", "mods"), _doc.Game);
        if (notify)
        {
            var warns = issues.Where(i => !i.IsError).ToList();
            var msg = "已生成 mod：\n" + r.ModDir + "\n\nGML " + r.GmlFiles + " 个 / 对象事件 " + r.ObjectFiles + " 个 / 数据 " + r.DataFiles + " 个"
                + "\n战斗 " + _battles.File.Battles.Count + " 场 / 对话 " + _battles.File.Dialogues.Count + " 段 / 剧情 "
                + _battles.File.Cutscenes.Count + " 段 / 设置项 " + _battles.File.Settings.Count + " 项 / 文本改写 "
                + _battles.File.TextOverrides.Count + " 条 / 地图改动 " + (_lastRoomDiff?.ChangeCount ?? 0) + " 处（"
                + _battles.File.RoomPatches.Count + " 个房间 / 新增 " + _battles.File.NewRooms.Count + " 个）";
            if (warns.Count > 0) msg += "\n\n警告：\n" + string.Join("\n", warns.Select(i => "· " + i.Message));
            MessageBox.Show(this, msg, "生成 Mod", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        return r;
    }

    /// <summary>Vanilla events of every instance object in the current room (used by the cutscene step "insert vanilla code…" / dialogue text editing).</summary>
    private List<VanillaEventInfo> CurrentRoomVanillaEvents()
    {
        var list = new List<VanillaEventInfo>();
        if (_vanilla == null || _doc?.Room == null) return list;
        int roomIndex = _vanilla.RoomIndex(_doc.Room);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in RoomEdit.AllInstances(_doc.Room))
        {
            var obj = t.Inst.ObjectDefinition;
            if (obj == null) continue;
            foreach (var ev in _vanilla.EnumerateEvents(obj))
            {
                if (ev.Code == null) continue;
                if (!seen.Add(ev.OwnerObject + "|" + ev.Name)) continue;
                list.Add(ev);
            }
        }
        return list;
    }

    /// <summary>Edits the current room's vanilla dialogue text (overridden by lang key, data.win untouched; on save it goes into the sidecar and the mod is generated).</summary>
    /// <param name="focus">Prefilled filter word that lands on that entity.</param>
    /// <param name="extraObjects">Objects outside the room (dynamically created branch entities), also listed for editing.</param>
    private void EditVanillaDialogue(string? focus = null, IReadOnlyList<UndertaleGameObject>? extraObjects = null)
    {
        if (_doc == null) return;
        if (_battles == null || _vanilla == null)
        {
            MessageBox.Show(this, "编辑配置或原版扫描器尚未加载。", "原版对话", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Room == null)
        {
            MessageBox.Show(this, "请先在左侧打开一个房间。", "原版对话", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new VanillaDialogueEditDialog(_vanilla, _doc.Room, _battles, focus, extraObjects, LocateInstanceOnCanvas,
            _doc.Game, VanillaCode.GuessChapter(_doc.FilePath));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _battles.Normalize();
        SaveBattles(false);
        string room = _doc.RoomName();
        int mine = _battles.File.TextOverrides.Count(t => t.Room == room);
        _statusLeft.Text = $"已保存原版对话文本改写（本房间 {mine} 条 / 全部 {_battles.File.TextOverrides.Count} 条）";
        if (_settings.AutoGenerateMod)
        {
            var gen = AutoGenerateModNow(false);
            if (gen != null) _statusLeft.Text += ModStatusSuffix(gen);
        }
        RebuildInspector();
    }

    /// <summary>
    /// Selects "the instance of that object at (x, y) in the room" on the canvas and zooms so it is visible.
    /// The localization team only knows "who, in which room at which position", so the coordinates bring the dialogue line back onto the screen.
    /// </summary>
    private void LocateInstanceOnCanvas(string objName, float x, float y)
    {
        if (_doc?.Room == null) return;
        UndertaleRoom.GameObject? best = null;
        double bestD = double.MaxValue;
        foreach (var (_, inst) in RoomEdit.AllInstancesWithLegacy(_doc.Room))
        {
            if (inst.ObjectDefinition == null) continue;
            if (!string.Equals(GameData.Name(inst.ObjectDefinition.Name), objName, StringComparison.OrdinalIgnoreCase)) continue;
            double d = Math.Abs(inst.X - x) + Math.Abs(inst.Y - y);
            if (d < bestD) { bestD = d; best = inst; }
        }
        if (best == null) return;
        _doc.SelectOnly(best);
        _canvas.FitToView();
        RebuildInspector();
        _statusLeft.Text = string.Format("已定位：{0} ({1}, {2})", objName, best.X.ToString("0"), best.Y.ToString("0"));
    }

    private FaceMap? _faceMapCache;
    private int _faceMapChapter = -99;

    /// <summary>Caches the portrait table per chapter (obj_face's fc branches + scr_speaker's name table), rebuilt when the chapter or data.win changes.</summary>
    private FaceMap GetFaceMap(int chapter)
    {
        if (_faceMapCache != null && _faceMapChapter == chapter) return _faceMapCache;
        try
        {
            _faceMapCache = FaceMap.Load(_vanilla!, chapter);
        }
        catch
        {
            _faceMapCache = new FaceMap();
        }
        _faceMapChapter = chapter;
        return _faceMapCache;
    }

    /// <summary>
    /// Story view: expands the command stream of every object event in this room into cards in code order (similar to Celeste's dialogue editor).
    /// Besides static instances, the roots also include "objects created at runtime by the room controller" — many ch5 story entities (e.g. obj_town_mid_sans_w)
    /// have no static instance at all, so without expanding two hops the user would never see that cutscene.
    /// </summary>
    private void ShowStoryScript()
    {
        if (_doc == null || _vanilla == null)
        {
            MessageBox.Show(this, "先打开一个 data.win（原版基线或编辑目标都行）再看剧本。", "按剧本查看对话流",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        int chapter = VanillaCode.GuessChapter(_doc.FilePath);
        var faces = GetFaceMap(chapter);

        // 1) Objects that take part: instances of this room + selected instances + the room itself + two hops of dynamic creation.
        var picked = new List<UndertaleGameObject>();
        var seenObj = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seeds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _doc.RoomName() };
        void AddObj(UndertaleGameObject? o)
        {
            if (o == null) return;
            string n = GameData.Name(o.Name);
            if (n.Length == 0 || !seenObj.Add(n)) return;
            picked.Add(o);
        }
        foreach (var hit in RoomEdit.AllInstancesWithLegacy(_doc.Room))
        {
            AddObj(hit.Inst.ObjectDefinition);
            if (hit.Inst.ObjectDefinition != null) seeds.Add(GameData.Name(hit.Inst.ObjectDefinition.Name));
        }
        foreach (var sel in _doc.Selection) AddObj(sel.ObjectDefinition);
        if (chapter > 0 && SpawnIndex.HasData(chapter))
        {
            var seenName = new HashSet<string>(seeds, StringComparer.OrdinalIgnoreCase);
            var frontier = new HashSet<string>(seeds, StringComparer.OrdinalIgnoreCase);
            for (int depth = 0; depth < 2 && frontier.Count > 0; depth++)
            {
                var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string creator in frontier)
                {
                    foreach (var site in SpawnIndex.SpawnsBy(chapter, creator))
                    {
                        if (site.Spawned.Length == 0 || !seenName.Add(site.Spawned)) continue;
                        next.Add(site.Spawned);
                        AddObj(_objects.FirstOrDefault(o =>
                            string.Equals(GameData.Name(o.Name), site.Spawned, StringComparison.OrdinalIgnoreCase)));
                    }
                }
                frontier = next;
            }
        }

        // 2) Parse the command stream event by event.
        var events = new List<StoryEvent>();
        foreach (var obj in picked)
        {
            string objName = GameData.Name(obj.Name);
            foreach (var ev in _vanilla.EnumerateEvents(obj))
            {
                string code = _vanilla.Decompile(ev.Code) ?? "";
                if (code.Length == 0) continue;
                var cards = StoryScript.Parse(code, faces);
                if (cards.Count == 0) continue;
                var se = new StoryEvent { ObjectName = objName, EventName = ev.Name };
                se.Cards.AddRange(cards);
                events.Add(se);
            }
        }
        DLog("story: objects=" + picked.Count + " events=" + events.Count + " chapter=" + chapter);
        if (events.Count == 0)
        {
            MessageBox.Show(this,
                "本房间的对象事件里没有解析出可读的对话流。\n（没有 c_speaker / c_msgsetloc / global.msg[i] = stringsetloc 这类命令）",
                "按剧本查看对话流", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new StoryScriptDialog(events, faces, _doc.Game,
            (card, se) => EditVanillaDialogue(se.ObjectName));
        dlg.ShowDialog(this);
    }

    /// <summary>Reverse-lookup by dialogue line: maps "a sentence in the game" back to object/event/line → room instance → dialogue editor.</summary>
    private void SearchVanillaDialogue()
    {
        if (_doc == null || _vanilla == null)
        {
            MessageBox.Show(this, "先打开一个 data.win（原版基线或编辑目标都行）再搜台词。", "按台词搜索实体",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int current = VanillaCode.GuessChapter(_doc.FilePath);
        var langs = LoadChapterLangMaps(current);
        if (langs.Count == 0)
        {
            MessageBox.Show(this, "没有找到任何章节的 lang 表（<游戏根>/chapterN_windows/lang/lang_zh.json 或 lang_en.json）。\n\n"
                + "原版对话的文本都存在那里，缺了它就只能看到 lang key。", "按台词搜索实体",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        bool spawnIndexed = current > 0 && SpawnIndex.HasData(current);
        DLog("search: chapter=" + current + " spawnIndexed=" + spawnIndexed + " langs=" + langs.Count);
        using var dlg = new DialogueSearchDialog(langs, current, CountRoomsWithObject,
            spawnIndexed ? o => SpawnIndex.CreatorsOf(current, o) : null, spawnIndexed);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Selected == null) return;
        var hit = dlg.Selected;
        if (hit.Chapter != current)
        {
            MessageBox.Show(this, "这条台词属于 chapter" + hit.Chapter + "：\n\n"
                + hit.Owner + " · " + hit.Event + " 第 " + hit.Line + " 行\n" + hit.Text.Replace("\n", " ") + "\n\n"
                + "当前打开的是 chapter" + current + "，先在「文件 → 打开游戏章节」切到那一章再搜。",
                "按台词搜索实体", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // Locate: first find the room of the static instance; if there is none, walk up the runtime creation chain (object → creator → creator's room).
        var spot = LocateOwnerChain(hit.Owner);
        var ownerObj = FindObjectByName(hit.Owner);
        if (spot == null)
        {
            MessageBox.Show(this, "找到了出处，但当前章节没有任何房间放置 " + hit.Owner
                + " 的实例，也没有索引到它的运行时创建点：\n\n"
                + hit.Event + " 第 " + hit.Line + " 行\n" + VanillaText.OneLine(hit.Text) + "\n\n"
                + (ownerObj == null ? "这个对象在当前 data.win 里也找不到。" :
                    "仍可以直接打开这个对象的原版代码与对白（不依附某个房间实例）。"),
                "按台词搜索实体", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (ownerObj != null) ShowVanillaObject(ownerObj);
            return;
        }
        var (roomName, _, via, condition) = spot.Value;
        DLog("hit=" + hit.Owner + " room=" + roomName + " via=" + (via ?? "-") + " cond=" + (condition ?? "-"));
        OpenRoomByName(roomName);
        // Dynamic entities outside the room: also put "it" into the dialogue list, otherwise this line is not visible from the current room.
        var extras = via == null || ownerObj == null ? null : new[] { ownerObj };
        if (via != null)
        {
            _statusLeft.Text = "「" + VanillaText.OneLine(hit.Text) + "」来自 " + hit.Owner + "（" + hit.Event + " 第 "
                + hit.Line + " 行），由 " + via + (string.IsNullOrEmpty(condition) ? "" : " 在「" + condition + "」时") 
                + " 运行时创建 → 已跳到 " + roomName + " 并把该实体的对白并入列表";
        }
        // The filter word uses the original object (the line the user is looking for belongs to it), and extras keep it in the list even when it is outside the room.
        EditVanillaDialogue(hit.Owner, extras);
    }

    /// <summary>
    /// Finds "in which room this object can be edited": static instances first; otherwise walk up the runtime creation chain (at most 3 hops, to avoid cycles).
    /// Returns (room name, object name for the prefill filter, dynamic creator or null, creation condition).
    /// </summary>
    private (string Room, string Focus, string? Via, string? Condition)? LocateOwnerChain(string objName)
        => LocateOwnerChain(objName, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private (string Room, string Focus, string? Via, string? Condition)? LocateOwnerChain(string objName, int depth, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(objName) || depth > 3) return null;
        if (!seen.Add(objName)) return null;
        var room = FindFirstRoomWithObject(objName);
        DLog("locate[" + depth + "] " + objName + " -> room=" + (room ?? "null"));
        if (room != null) return (room, objName, null, null);
        int chapter = _doc == null ? 0 : VanillaCode.GuessChapter(_doc.FilePath);
        if (chapter <= 0 || !SpawnIndex.HasData(chapter))
        {
            DLog("locate[" + depth + "] 无索引: chapter=" + chapter);
            return null;
        }
        var creators = SpawnIndex.CreatorsOf(chapter, objName);
        DLog("locate[" + depth + "] " + objName + " creators=" + creators.Count
            + (creators.Count > 0 ? " [" + string.Join(" | ", creators.Take(4).Select(c => c.Creator + ":" + c.Condition)) + "]" : ""));
        foreach (var site in creators)
        {
            var up = LocateOwnerChain(site.Creator, depth + 1, seen);
            if (up != null) return (up.Value.Room, up.Value.Focus, site.Creator, site.Condition);
        }
        return null;
    }

    /// <summary>Finds an object definition by name in the current data.win (case-insensitive).</summary>
    private UndertaleGameObject? FindObjectByName(string objName)
    {
        if (string.IsNullOrWhiteSpace(objName)) return null;
        var gd = _doc?.Game?.Data;
        if (gd?.GameObjects == null) return null;
        var found = gd.GameObjects.FirstOrDefault(o => o != null
            && string.Equals(GameData.Name(o.Name), objName, StringComparison.OrdinalIgnoreCase));
        DLog("FindObjectByName(" + objName + ") = " + (found == null ? "null" : GameData.Name(found.Name)));
        return found;
    }

    /// <summary>Opens an object's vanilla code/dialogue viewer directly (no instance in the current room required).</summary>
    private void ShowVanillaObject(UndertaleGameObject obj)
    {
        if (_vanilla == null || _doc?.Room == null || obj == null) return;
        VanillaObjectInfo info;
        try
        {
            info = _vanilla.ScanObject(obj, _vanilla.RoomIndex(_doc.Room), float.NaN, float.NaN);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "解析原版交互失败：\n" + ex.Message, "查看失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        try
        {
            using var dlg = new VanillaCodeDialog(this, _vanilla, obj, _vanilla.RoomIndex(_doc.Room), float.NaN, float.NaN, info, null, null, _battles, _doc.RoomName());
            dlg.ShowDialog(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "打开原版事件查看器失败：\n" + ex.Message, "查看失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Reads the lang tables of all chapters (the current chapter prefers the already loaded copy, avoiding a mismatch with the parse results in VanillaCode).</summary>
    private List<DialogueSearchDialog.ChapterLang> LoadChapterLangMaps(int current)
    {
        var list = new List<DialogueSearchDialog.ChapterLang>();
        if (current > 0 && _vanilla?.LangMap is { Count: > 0 } curMap)
        {
            list.Add(new DialogueSearchDialog.ChapterLang
            {
                Chapter = current,
                Path = _vanilla.LangPath ?? "",
                Map = curMap,
            });
        }
        var root = GameRoot();
        for (int ch = 1; ch <= 5; ch++)
        {
            if (ch == current && list.Count > 0) continue;
            var dir = Path.Combine(root, "chapter" + ch + "_windows", "lang");
            if (!Directory.Exists(dir)) continue;
            foreach (var name in new[] { "lang_zh.json", "lang_en.json", "lang_ja.json" })
            {
                var p = Path.Combine(dir, name);
                if (!File.Exists(p)) continue;
                try
                {
                    var map = LoadLangFile(p);
                    if (map.Count == 0) continue;
                    list.Add(new DialogueSearchDialog.ChapterLang { Chapter = ch, Path = p, Map = map });
                    break;
                }
                catch { }
            }
        }
        return list;
    }

    private static Dictionary<string, string> LoadLangFile(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path), new System.Text.Json.JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
        });
        if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return map;
        foreach (var prop in doc.RootElement.EnumerateObject())
            if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                map[prop.Name] = prop.Value.GetString() ?? "";
        return map;
    }

    /// <summary>Number of rooms in the current chapter that place an instance of this object (0 = created only in scripts).</summary>
    private int CountRoomsWithObject(string objectName)
    {
        if (string.IsNullOrEmpty(objectName) || _doc?.Game?.Data == null) return 0;
        int n = 0;
        try
        {
            foreach (var room in _doc.Game.Data.Rooms)
            {
                if (room == null) continue;
                foreach (var (_, inst) in RoomEdit.AllInstances(room))
                {
                    if (inst?.ObjectDefinition?.Name?.Content == objectName) { n++; break; }
                }
            }
        }
        catch { }
        return n;
    }

    /// <summary>Name of the first room that places an instance of this object (preferring the currently open room); null = none.</summary>
    private string? FindFirstRoomWithObject(string objectName)
    {
        if (string.IsNullOrEmpty(objectName) || _doc?.Game?.Data == null) return null;
        string? first = null;
        try
        {
            var currentRoom = _doc.RoomName();
            foreach (var room in _doc.Game.Data.Rooms)
            {
                if (room == null) continue;
                bool has = false;
                foreach (var (_, inst) in RoomEdit.AllInstances(room))
                {
                    if (inst?.ObjectDefinition?.Name?.Content == objectName) { has = true; break; }
                }
                if (!has) continue;
                var nm = GameData.Name(room.Name);
                if (!string.IsNullOrEmpty(nm) && nm == currentRoom) return nm;
                first ??= nm;
            }
        }
        catch { }
        return first;
    }

    private void ToggleFlowSort()
    {
        _settings.SortRoomsByFlow = !_settings.SortRoomsByFlow;
        if (_flowItem != null) _flowItem.Checked = _settings.SortRoomsByFlow;
        try { _settings.Save(); } catch { }
        RebuildRoomList();
        _statusLeft.Text = _settings.SortRoomsByFlow
            ? "房间列表：按剧情流程排序（支线缩进跟在主线后，特殊/测试/旧版置底）"
            : "房间列表：按 data.win 原始顺序";
    }

    private void ToggleAutoGenerate()
    {
        _settings.AutoGenerateMod = !_settings.AutoGenerateMod;
        if (_autoGenItem != null) _autoGenItem.Checked = _settings.AutoGenerateMod;
        try { _settings.Save(); } catch { }
        _statusLeft.Text = _settings.AutoGenerateMod
            ? "保存时自动生成 Mod：开（保存文档即刷新 Neutraled mod）"
            : "保存时自动生成 Mod：关（用 战斗 → 立即重新生成 Mod…）";
    }

    /// <summary>Picks the deploy leaf before generation (root / chapter1..5); returns null on cancel.</summary>
    private string? PromptLeaf(string current)
    {
        using var dlg = new Form
        {
            Text = "生成战斗 mod — 选择部署叶子",
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(360, 132),
            BackColor = Theme.Bg1,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
        };
        var label = new Label
        {
            Text = "叶子名决定这个 mod 进哪个产物（mods/<id>/<author>/<leaf>/）。\n弹幕 type 必须按该章节填。",
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 50,
            Padding = new Padding(12, 8, 12, 0),
        };
        Theme.StyleLabel(label, Theme.TextDim);
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Left = 12,
            Top = 58,
            Width = 200,
            BackColor = Theme.Bg2,
            ForeColor = Theme.Text,
        };
        combo.Items.AddRange(new object[] { "root", "chapter1", "chapter2", "chapter3", "chapter4", "chapter5" });
        combo.SelectedItem = combo.Items.Contains(current) ? current : "chapter1";
        var ok = new Button { Text = "生成", DialogResult = DialogResult.OK, Left = 152, Top = 92, Width = 90, Height = 28 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = 248, Top = 92, Width = 90, Height = 28 };
        Theme.StyleButton(ok, true);
        Theme.StyleButton(cancel);
        dlg.Controls.Add(label);
        dlg.Controls.Add(combo);
        dlg.Controls.Add(ok);
        dlg.Controls.Add(cancel);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        return dlg.ShowDialog(this) == DialogResult.OK ? combo.SelectedItem?.ToString() ?? "chapter1" : null;
    }

    private string GameRoot()
    {
        var found = FindGameRoot();
        if (found != null) return found;
        if (_doc != null)
        {
            var dir = Path.GetDirectoryName(_doc.FilePath);
            if (!string.IsNullOrWhiteSpace(dir)) return dir!;
        }
        return AppContext.BaseDirectory;
    }

    private void ShowModsManifest()
    {
        using var dlg = new ModsManifestDialog(Path.Combine(GameRoot(), "Neutraled", "mods.json"));
        if (_doc != null) dlg.ScanModsDir(Path.Combine(GameRoot(), "Neutraled", "mods"));
        dlg.ShowDialog(this);
    }

    /// <summary>
    /// Opens the room with the given name (case-insensitive). Does not rely on <c>SelectedIndexChanged</c>:
    /// that event is skipped when a multi-selection is left over or while syncing, making programmatic jumps fail silently.
    /// </summary>
    private void OpenRoomByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || _doc == null) return;
        var row = _roomRows.FirstOrDefault(r => !r.IsHeader
            && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (row?.Room == null)
        {
            DLog("OpenRoomByName 找不到房间: " + name);
            return;
        }
        int idx = _roomRows.IndexOf(row);
        _syncingLists = true;
        try
        {
            if (idx >= 0 && idx < _roomList.Items.Count)
            {
                _roomList.ClearSelected();
                _roomList.SelectedIndex = idx;
            }
            _lastRoomIndex = idx;
        }
        finally { _syncingLists = false; }
        _doc.OpenRoom(row.Room);
        _canvas.FitToView();
        RebuildObjectList();
        UpdateSelectionStatus();
        DLog("OpenRoomByName ok: " + name + " -> " + _doc.RoomName());
    }

    /// <summary>Temporary diagnostic log (the locate chain of the dialogue reverse lookup), written to %TEMP%\ntl-dsearch.log.</summary>
    internal static void DLog(string msg)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "ntl-dsearch.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine, System.Text.Encoding.UTF8);
        }
        catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _doc?.Dispose();
            DropObjectThumbs();
        }
        base.Dispose(disposing);
    }
}
