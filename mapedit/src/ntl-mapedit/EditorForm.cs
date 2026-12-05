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
    // Task 48: data.win identity as it was when opened (see FileStamp), so a save can notice an intervening redeploy or edit.
    private (string Path, FileStamp Stamp)? _openedWin;
    // Task 53: live data.win that still carries a deploy signature — the badge has to say so, or users believe they edit vanilla.
    private bool _deployedArtifact;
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
    /// <summary>task 21: "12 / 147" on the right of the "Room" header — how many rooms the filter matched out of all rooms, so a
    /// narrow-looking list stops being ambiguous ("did the filter drop everything or is the list just scrolled?").</summary>
    private readonly Label _roomCount = new();
    /// <summary>task 21: shown in place of the room list when the filter matches nothing (an empty list otherwise looks like a broken list).</summary>
    private readonly Label _roomEmptyHint = new();
    private readonly TextBox _objFilter = new();
    /// <summary>"This room only" toggle next to the object list: list only the objects actually used in the current room (on by default; 353 total objects are too hard to find).</summary>
    private readonly CheckBox _onlyRoomObjects = new();
    /// <summary>"Selected only" toggle in the property header row: when checked, room-wide properties are not shown while no entity/tile is selected.</summary>
    private readonly CheckBox _onlySelectedInfo = new();
    private readonly Panel _inspector = new();
    private readonly TableLayoutPanel _inspectorGrid = new();
    /// <summary>
    /// task 20: while a bulk property commit is being applied, the document raises RoomChanged and SelectionChanged
    /// synchronously, and both handlers rebuild the inspector — which would dispose the very text box the user is
    /// editing (that was the lost-focus / lost-caret bug). A single-property commit only needs the edited box
    /// refreshed, so the rebuild is suppressed for exactly that window (see CommitBatchEdit).
    /// </summary>
    private int _inspectorRebuildSuppress;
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
    /// <summary>Task 25: the sidecar config dirty state (battles / dialogue / cutscenes / settings / text overrides). It is
    /// separate from EditorDocument.Dirty: a failed sidecar write must still show as unsaved when the map itself was written.</summary>
    private readonly UnsavedWork _unsaved = new();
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
    /// <summary>Task 23: the object row the object context menu acts on. Right-clicking a row does not change the
    /// list selection (that would also switch the canvas to the place tool), so the hit row is remembered here.</summary>
    private ObjectRow? _objMenuRow;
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
    /// <summary>Task 72 prototype: a unified Studio workspace window that borrows this document's GameData. It is owned by the editor and must be closed before data.win is replaced.</summary>
    private StudioWorkspaceForm? _studio;
    /// <summary>Language picker entries (View / Language), checked to show the active UI language.</summary>
    private ToolStripMenuItem? _miLangZh;
    private ToolStripMenuItem? _miLangEn;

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
        Text = "Neutraled Map Editor";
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
        // Task 33: the code workspace raises StatusChanged for every search / export / save message, but nothing in the form
        // listened to it, so those messages were dropped (a truncated vanilla search then looked like a complete result).
        _codeWorkspace.StatusChanged += msg =>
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
        // Translate before the window is shown; the idle pass in Program only catches panels rebuilt later.
        MerLang.ApplyLanguage(this);
        SyncLanguageMenu();
    }

    // ------------------------------------------------------------------ menu

    /// <summary>Menu-side language switch: re-walks every open form, then refreshes the check marks and the title.</summary>
    private void SwitchLanguage(string code)
    {
        MerLang.SetLanguage(code);
        SyncLanguageMenu();
        UpdateTitle();
    }

    private void SyncLanguageMenu()
    {
        if (_miLangZh != null) _miLangZh.Checked = MerLang.IsChinese;
        if (_miLangEn != null) _miLangEn.Checked = !MerLang.IsChinese;
    }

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
        var file = TopMenu("File(&F)");
        var openItem = Theme.Item("Open data.win...", (s, e) => OpenDialog());
        MenuShortcuts.Apply(openItem, EditorCommand.Open);
        file.DropDownItems.Add(openItem);
        file.DropDownItems.Add(BuildChapterMenu());
        file.DropDownItems.Add(BuildDefaultChapterMenu());
        // P1-3: recent files. Entries are rebuilt from the on-disk list in DropDownOpening, so external file changes show up immediately.
        _miRecent = Theme.Item("Open Recent");
        _miRecent.ToolTipText = "Recently opened data.win files (up to 8). The list lives in <game root>\\Neutraled\\editor\\recent.json;" +
                                "Entries that fail to open are dropped from the list automatically with a status-bar note, no dialog is shown.";
        _miRecent.DropDownOpening += (s, e) => RebuildRecentMenu();
        file.DropDownItems.Add(_miRecent);
        file.DropDownItems.Add(new ToolStripSeparator());
        var saveItem = Theme.Item("Save", (s, e) => Save(false));
        MenuShortcuts.Apply(saveItem, EditorCommand.Save);
        file.DropDownItems.Add(saveItem);
        var saveAsItem = Theme.Item("Save As...", (s, e) => Save(true));
        MenuShortcuts.Apply(saveAsItem, EditorCommand.SaveAs);
        file.DropDownItems.Add(saveAsItem);
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Theme.Item("Reload", (s, e) => { if (_doc != null) OpenPath(_doc.FilePath, true); }));
        file.DropDownItems.Add(Theme.Item("Exit", (s, e) => Close()));

        var edit = TopMenu("Edit(&E)");
        _miUndo = Theme.Item("Undo", (s, e) => DoUndo());
        MenuShortcuts.Apply(_miUndo, EditorCommand.Undo);
        // The label changes with the most recent step ("Undo Place 12 tiles"), so the description is hard-coded here instead of in the MenuHelp table.
        _miUndo.ToolTipText = "Undo the most recent edit (restores layer visibility, positions, tiles and the selection). The label says what this step did and how many items it touched.";
        edit.DropDownItems.Add(_miUndo);
        _miRedo = Theme.Item("Redo", (s, e) => DoRedo());
        MenuShortcuts.Apply(_miRedo, EditorCommand.Redo);
        _miRedo.ToolTipText = "Redo the step just undone; making a new edit clears the redo history.";
        edit.DropDownItems.Add(_miRedo);
        // Refreshes the label when the menu opens ("Undo Place 12 tiles"); otherwise enabled is managed by UpdateUndoState.
        edit.DropDownOpening += (s, e) => UpdateUndoState();
        edit.DropDownItems.Add(new ToolStripSeparator());
        var delItem = Theme.Item("Delete Selection", (s, e) => DeleteSelection());
        MenuShortcuts.Apply(delItem, EditorCommand.Delete);
        edit.DropDownItems.Add(delItem);
        var selectAllItem = Theme.Item("Select All Instances", (s, e) => SelectAllInstances());
        MenuShortcuts.Apply(selectAllItem, EditorCommand.SelectAll);
        edit.DropDownItems.Add(selectAllItem);
        var invertItem = Theme.Item("Invert Instance Selection", (s, e) => InvertSelection());
        MenuShortcuts.Apply(invertItem, EditorCommand.InvertSelection);
        edit.DropDownItems.Add(invertItem);
        var deselectItem = Theme.Item("Deselect", (s, e) => { _doc?.ClearSelection(); UpdateSelectionStatus(); UpdateStatus(); });
        MenuShortcuts.Apply(deselectItem, EditorCommand.ClearSelection);
        deselectItem.ToolTipText = "Clear the current selection (instances and tiles). Default shortcut Ctrl+Shift+A; Esc also works.";
        edit.DropDownItems.Add(deselectItem);
        edit.DropDownItems.Add(new ToolStripSeparator());
        var cutItem = Theme.Item("Cut", (s, e) => CutSelection());
        MenuShortcuts.Apply(cutItem, EditorCommand.Cut);
        edit.DropDownItems.Add(cutItem);
        var copyItem = Theme.Item("Copy", (s, e) => CopySelection());
        MenuShortcuts.Apply(copyItem, EditorCommand.Copy);
        edit.DropDownItems.Add(copyItem);
        var pasteItem = Theme.Item("Paste", (s, e) => PasteClipboard());
        MenuShortcuts.Apply(pasteItem, EditorCommand.Paste);
        edit.DropDownItems.Add(pasteItem);
        var duplicateItem = Theme.Item("Duplicate", (s, e) => DuplicateSelection());
        MenuShortcuts.Apply(duplicateItem, EditorCommand.Duplicate);
        edit.DropDownItems.Add(duplicateItem);
        edit.DropDownItems.Add(new ToolStripSeparator());
        edit.DropDownItems.Add(Theme.Item("Edit This Room's Vanilla Dialogue (text overrides)...", (s, e) => EditVanillaDialogue(), Keys.Control | Keys.Shift | Keys.E));
        // Reverse entry point: get from "this line of dialogue in the game" back to the entity (the dialogue editor goes room→entity, this goes line→entity).
        var dialogueSearchItem = Theme.Item("Search Entities by Dialogue Line (vanilla reverse lookup)...", (s, e) => SearchVanillaDialogue());
        dialogueSearchItem.ToolTipText = "Type a line you saw in game to find out which object / event / line it comes from, then jump to that entity in its room and edit it.";
        MenuShortcuts.Apply(dialogueSearchItem, EditorCommand.DialogueSearch);
        edit.DropDownItems.Add(dialogueSearchItem);
        // Forward entry point: read through "a stretch of story", viewing consecutive lines as a card flow (switch across objects with the dropdown at the top left).
        var storyScriptItem = Theme.Item("View Dialogue Flow by Script (cross-object)...", (s, e) => ShowStoryScript());
        storyScriptItem.ToolTipText = "Unfold the command flow (c_speaker / c_msgsetloc / c_walk...) in every object event of this room into cards in code order: with faces, so a story segment can be read straight through; double-click a card to return to the dialogue editor.";
        MenuShortcuts.Apply(storyScriptItem, EditorCommand.StoryView);
        edit.DropDownItems.Add(storyScriptItem);
        edit.DropDownItems.Add(new ToolStripSeparator());
        // P0-5: visible entry for configurable key bindings. No default shortcut (otherwise "Settings" itself would take a letter).
        edit.DropDownItems.Add(Theme.Item("Keyboard Shortcuts...", (s, e) => ShowKeymapDialog()));
        edit.DropDownItems.Add(Theme.Item("Undo Limit...", (s, e) => ShowUndoLimitDialog()));

        var room = TopMenu("Room(&R)");
        // P0-5: Ctrl+F has always worked but had no menu entry; added here (clicking moves focus to the room filter box on the left).
        var findRoomItem = Theme.Item("Find Room (focus the filter box)...", (s, e) => FocusRoomFilter());
        findRoomItem.ToolTipText = "Move focus to the filter box above the room list on the left: typing filters rooms instantly, Esc clears the selection.";
        MenuShortcuts.Apply(findRoomItem, EditorCommand.Find);
        room.DropDownItems.Add(findRoomItem);
        room.DropDownItems.Add(new ToolStripSeparator());
        var newRoomItem = Theme.Item("New Room (copy current)...", (s, e) => NewRoomDialog(true));
        MenuShortcuts.Apply(newRoomItem, EditorCommand.NewRoom);
        room.DropDownItems.Add(newRoomItem);
        var newBlankRoomItem = Theme.Item("New Empty Room...", (s, e) => NewRoomDialog(false));
        MenuShortcuts.Apply(newBlankRoomItem, EditorCommand.NewRoomBlank);
        room.DropDownItems.Add(newBlankRoomItem);
        var duplicateRoomItem = Theme.Item("Copy Current Room", (s, e) => DuplicateRoomQuick());
        MenuShortcuts.Apply(duplicateRoomItem, EditorCommand.DuplicateRoom);
        room.DropDownItems.Add(duplicateRoomItem);
        room.DropDownItems.Add(new ToolStripSeparator());
        var renameRoomItem = Theme.Item("Rename Room...", (s, e) => RenameRoomDialog());
        MenuShortcuts.Apply(renameRoomItem, EditorCommand.RenameRoom);
        room.DropDownItems.Add(renameRoomItem);
        var deleteRoomItem = Theme.Item("Delete Room", (s, e) => DeleteRoomAction());
        MenuShortcuts.Apply(deleteRoomItem, EditorCommand.DeleteRoom);
        room.DropDownItems.Add(deleteRoomItem);
        room.DropDownItems.Add(Theme.Item("Restore Room to Flow Order", (s, e) => RestoreRoomOrderAction()));
        var sortRooms = Theme.Item("Sort Rooms by Name", (s, e) => SortRoomsByNameAction());
        sortRooms.ToolTipText = "Reorder the ROOM table by room resource name from data.win (Ctrl+Z to undo). Safety net:" +
                                "code that references rooms by index, like room_goto(index), will be affected.";
        room.DropDownItems.Add(sortRooms);
        var exportSelected = Theme.Item("Export Selected Room Images...", (s, e) => ExportSelectedRooms());
        exportSelected.ToolTipText = "Export each room selected in the room list as a clean 1× PNG (no grid / helpers); duplicate names get -2 / -3 appended.";
        room.DropDownItems.Add(exportSelected);
        var exportOne = Theme.Item("Export Room Image...", (s, e) => ExportRoomImage());
        exportOne.ToolTipText = "Export the current room as a clean 1× PNG; the dialog lets you include the grid / helper markers.";
        room.DropDownItems.Add(exportOne);
        var bulkReplace = Theme.Item("Bulk Replace Tiles / Instances...", (s, e) => ShowBulkReplaceDialog());
        bulkReplace.ToolTipText = "Replace one tile id or one object with another in bulk: a single undo in the current room; across the whole chapter a data.win.bak is written first and the change cannot be undone.";
        room.DropDownItems.Add(bulkReplace);
        var chapterStats = Theme.Item("Chapter Stats & Inspection...", (s, e) => ShowChapterStats());
        chapterStats.ToolTipText = "List each room's size, instance category mix and suspicious data for the whole chapter (empty rooms, empty layers, instances outside the room, duplicate names...)." +
                                   "Read-only, no data is modified; double-click a row to jump to that room.";
        room.DropDownItems.Add(chapterStats);
        room.DropDownItems.Add(new ToolStripSeparator());
        var layerMenu = Theme.Item("Layer");
        var addInstanceLayerItem = Theme.Item("New Instance Layer", (s, e) => AddLayerAction(false));
        MenuShortcuts.Apply(addInstanceLayerItem, EditorCommand.AddInstanceLayer);
        layerMenu.DropDownItems.Add(addInstanceLayerItem);
        var addTileLayerItem = Theme.Item("New Tile Layer", (s, e) => AddLayerAction(true));
        MenuShortcuts.Apply(addTileLayerItem, EditorCommand.AddTileLayer);
        layerMenu.DropDownItems.Add(addTileLayerItem);
        layerMenu.DropDownItems.Add(new ToolStripSeparator());
        var renameLayerItem = Theme.Item("Rename Layer...", (s, e) => RenameLayerDialog());
        MenuShortcuts.Apply(renameLayerItem, EditorCommand.RenameLayer);
        layerMenu.DropDownItems.Add(renameLayerItem);
        var moveLayerUpItem = Theme.Item("Move Layer Up", (s, e) => MoveLayerAction(-1));
        MenuShortcuts.Apply(moveLayerUpItem, EditorCommand.MoveLayerUp);
        layerMenu.DropDownItems.Add(moveLayerUpItem);
        var moveLayerDownItem = Theme.Item("Move Layer Down", (s, e) => MoveLayerAction(1));
        MenuShortcuts.Apply(moveLayerDownItem, EditorCommand.MoveLayerDown);
        layerMenu.DropDownItems.Add(moveLayerDownItem);
        layerMenu.DropDownItems.Add(new ToolStripSeparator());
        layerMenu.DropDownItems.Add(Theme.Item("Delete Layer", (s, e) => DeleteLayerAction()));
        room.DropDownItems.Add(layerMenu);

        var view = TopMenu("View(&V)");
        var fitItem = Theme.Item("Fit to Window", (s, e) => _canvas.FitToView());
        MenuShortcuts.Apply(fitItem, EditorCommand.ZoomFit);
        view.DropDownItems.Add(fitItem);
        var zoomActualItem = Theme.Item("Actual Size", (s, e) => _canvas.SetZoom(1f));
        MenuShortcuts.Apply(zoomActualItem, EditorCommand.ZoomActual);
        view.DropDownItems.Add(zoomActualItem);
        var zoomInItem = Theme.Item("Zoom In", (s, e) => _canvas.ZoomBy(1.25f));
        MenuShortcuts.Apply(zoomInItem, EditorCommand.ZoomIn);
        view.DropDownItems.Add(zoomInItem);
        var zoomOutItem = Theme.Item("Zoom Out", (s, e) => _canvas.ZoomBy(0.8f));
        MenuShortcuts.Apply(zoomOutItem, EditorCommand.ZoomOut);
        view.DropDownItems.Add(zoomOutItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        _gridItem = Theme.Item("Show Grid", (s, e) => { if (_gridItem != null) _canvas.ShowGrid = _gridItem.Checked; UpdateToolStatus(); });
        _gridItem.Checked = true;
        MenuShortcuts.Apply(_gridItem, EditorCommand.ToggleGrid);
        view.DropDownItems.Add(_gridItem);
        _snapItem = Theme.Item("Snap to Grid", (s, e) => { if (_snapItem != null) _canvas.SnapGrid = _snapItem.Checked; UpdateToolStatus(); });
        view.DropDownItems.Add(_snapItem);
        _helperItem = Theme.Item("Show Helpers", (s, e) => { if (_helperItem != null) _canvas.ShowHelpers = _helperItem.Checked; UpdateToolStatus(); });
        _helperItem.Checked = true;
        MenuShortcuts.Apply(_helperItem, EditorCommand.ToggleHelpers);
        view.DropDownItems.Add(_helperItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P0-6a tile auto-stitch: **off by default**. An empty rule table would do nothing anyway, but the player may have saved rules earlier,
        // so the map must not change without an explicit enable (docs/MER_Loenn_GAP.md §4.4).
        _autoTileItem = Theme.Item("Autotile (fill neighboring empty cells by rule after a stroke)", (s, e) =>
        {
            if (_autoTileItem == null) return;
            _canvas.AutoTileEnabled = _autoTileItem.Checked;
            UpdateToolStatus();
        });
        _autoTileItem.CheckOnClick = true;
        _autoTileItem.Checked = false;
        _autoTileItem.ToolTipText = "When enabled, strokes with the tile tool (including drag painting) fill cells that are still empty in the 8-neighborhood with the tiles the rules require." +
                                    "Rules are set in \"Tile Palette → Set as Autotile...\"; off by default, and existing tiles are never overwritten.";
        view.DropDownItems.Add(_autoTileItem);
        // P0-6b: infer adjacency rules from the layout of the current room. This is the opposite direction of the toggle above: the toggle "uses" rules, this "learns" rules.
        _learnAutoTileItem = Theme.Item("Learn Autotile Rules from Selection...", (s, e) => LearnAutoTileFromSelection());
        _learnAutoTileItem.ToolTipText = "Infer adjacency rules from the current room's native tile layout: select an area (nothing selected = the whole layer), and only adjacencies whose frequency reaches the threshold are written as constraints.";
        view.DropDownItems.Add(_learnAutoTileItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P1-2 bulk show/hide by type: the two items do not affect each other (each touches only layers of its own type) and do not change the lock state of P1-1.
        // Checked is derived from "are all layers of that type visible" and recomputed in DropDownOpening; one click toggles between "show all / hide all".
        _miShowTileLayers = Theme.Item("Show All Tile Layers", (s, e) => ToggleLayerGroupVisibility(true));
        _miShowTileLayers.ToolTipText = "Checked = every tile layer in the current room is visible. Clicking toggles between \"show all / hide all\" (tile layers only; layers are not locked).";
        view.DropDownItems.Add(_miShowTileLayers);
        _miShowInstanceLayers = Theme.Item("Show All Instance Layers", (s, e) => ToggleLayerGroupVisibility(false));
        _miShowInstanceLayers.ToolTipText = "Checked = every instance layer in the current room is visible. Clicking toggles between \"show all / hide all\" (instance layers only; layers are not locked).";
        view.DropDownItems.Add(_miShowInstanceLayers);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P2-2 entity categories: coloring is a pure canvas overlay (only outlines and badges are drawn); only "show selected category only" affects rendering and picking.
        // Exported PNGs / room thumbnails never carry category colors, so neither item goes into data.win or affects saving.
        _miCategoryColors = Theme.Item("Color Entities by Category (canvas)", (s, e) => ToggleCategoryColors());
        _miCategoryColors.CheckOnClick = true;
        _miCategoryColors.ToolTipText = "Outline canvas entities and add a corner swatch by the eight categories Collision / Battle / Dialogue / Cutscene / Trigger / Gimmick / Decor / Other." +
                                        "Drawn only outside the bounding box: no fill, sprites stay uncovered; exported images and room thumbnails do not include this coloring.";
        view.DropDownItems.Add(_miCategoryColors);
        _miCategoryOnly = Theme.Item("Show Only the Selected Category (others are not drawn)", (s, e) => ToggleCategoryOnly());
        _miCategoryOnly.CheckOnClick = true;
        _miCategoryOnly.ToolTipText = "Render only the entity category selected in the \"Category\" dropdown of the object list on the right: instances of other categories are not drawn, and picking / box-select only see this category." +
                                      "While the dropdown is \"All categories\" clicking it only shows a hint and has no effect; image export is unaffected (the full room is always exported).";
        view.DropDownItems.Add(_miCategoryOnly);
        view.DropDownItems.Add(new ToolStripSeparator());
        // P1-1 lock all layers: lock/unlock every layer of the current room at once. Locking is only editor session state (not part of undo, not written to data.win),
        // but a missed lock is far more dangerous than a missed unlock, so both items are always enabled and "Unlock all layers" is always clickable.
        var lockAllItem = Theme.Item("Lock All Layers", (s, e) => SetAllLayersLocked(true));
        lockAllItem.ToolTipText = "Lock every layer in the current room: the canvas stops responding to select / drag / erase / place. Nothing is written to data.win and nothing enters undo.";
        view.DropDownItems.Add(lockAllItem);
        var unlockAllItem = Theme.Item("Unlock All Layers", (s, e) => SetAllLayersLocked(false));
        unlockAllItem.ToolTipText = "Unlock all layers in the current room (selections dropped while they were locked are not restored automatically).";
        view.DropDownItems.Add(unlockAllItem);
        view.DropDownOpening += (s, e) =>
        {
            SyncLayerVisibilityMenu();
            SyncLearnAutoTileItem();
            SyncLanguageMenu();
        };
        view.DropDownItems.Add(new ToolStripSeparator());
        var rerenderItem = Theme.Item("Re-render", (s, e) => _canvas.RefreshRoom());
        MenuShortcuts.Apply(rerenderItem, EditorCommand.RefreshRender);
        view.DropDownItems.Add(rerenderItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        _flowItem = Theme.Item("Sort Rooms by Story Flow", (s, e) => ToggleFlowSort());
        _flowItem.Checked = _settings.SortRoomsByFlow;
        view.DropDownItems.Add(_flowItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        var resourceItem = Theme.Item("Resource Browser (read-only)...", (s, e) => ShowResourceBrowser());
        MenuShortcuts.Apply(resourceItem, EditorCommand.ResourceBrowser);
        view.DropDownItems.Add(resourceItem);
        // Code workspace: merges live script editing (the original studio) into the editor, toggled mutually exclusively with the map view.
        _miCodeWorkspace = Theme.Item("Code Workspace (live scripts)", (s, e) => ToggleCodeWorkspace());
        _miCodeWorkspace.ToolTipText = "File tree on the left (live / mods / docs) + syntax-highlighted editor + dr-api.log tail;" +
                                       "Ctrl+S saves the script (no write to data.win), Ctrl+Space completes, and after editing a live script press \"Hot Reload\" to hand it to the game.";
        MenuShortcuts.Apply(_miCodeWorkspace, EditorCommand.CodeWorkspace);
        view.DropDownItems.Add(_miCodeWorkspace);
        var studioItem = Theme.Item("Unified Studio Workspace (prototype)...", (s, e) => ShowStudioWorkspace());
        studioItem.ToolTipText = "A multi-tab workspace over the open data.win: resource catalogue on the left, document tabs in the centre, inspector on the right, log / search / problems at the bottom. It borrows the current model (never a second data.win) and the existing Resource Browser and F8 entries stay available.";
        view.DropDownItems.Add(studioItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        var fullscreenItem = Theme.Item("Fullscreen", (s, e) => ToggleFullscreenMode());
        fullscreenItem.ToolTipText = "Hide the border and maximize; press again (or click again) to restore the previous window position and size. Esc does not toggle fullscreen.";
        MenuShortcuts.Apply(fullscreenItem, EditorCommand.ToggleFullscreen);
        view.DropDownItems.Add(fullscreenItem);
        view.DropDownItems.Add(new ToolStripSeparator());
        // The editor source stays English; this switches the presentation layer only (see MerLang).
        // SkipTag keeps both entries verbatim in either language, and their tooltip still gets translated.
        var languageItem = new ToolStripMenuItem("Language") { Tag = MerLang.SkipTag };
        languageItem.ToolTipText = "UI language of the editor. Strings are swapped at run time; data.win and the mods are never touched.";
        _miLangZh = new ToolStripMenuItem("中文 (Chinese)") { Tag = MerLang.SkipTag };
        _miLangEn = new ToolStripMenuItem("English (source)") { Tag = MerLang.SkipTag };
        _miLangZh.Click += (s, e) => SwitchLanguage(MerLang.Chinese);
        _miLangEn.Click += (s, e) => SwitchLanguage(MerLang.English);
        languageItem.DropDownItems.Add(_miLangZh);
        languageItem.DropDownItems.Add(_miLangEn);
        view.DropDownItems.Add(languageItem);

        var battleMenu = TopMenu("Battle(&B)");
        _miBattleEdit = Theme.Item("Edit Selected Entity's Battle...", (s, e) => EditSelectedBattle(), Keys.Control | Keys.B);
        battleMenu.DropDownItems.Add(_miBattleEdit);
        _miDialogueEdit = Theme.Item("Edit Selected Entity's Dialogue...", (s, e) => EditSelectedDialogue(), Keys.Control | Keys.Shift | Keys.B);
        battleMenu.DropDownItems.Add(_miDialogueEdit);
        _miCutsceneEdit = Theme.Item("Edit Selected Entity's Cutscene...", (s, e) => EditSelectedCutscene(), Keys.Control | Keys.Shift | Keys.K);
        battleMenu.DropDownItems.Add(_miCutsceneEdit);
        battleMenu.DropDownItems.Add(Theme.Item("Edit This Room's Vanilla Dialogue...", (s, e) => EditVanillaDialogue(), Keys.Control | Keys.Shift | Keys.E));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        battleMenu.DropDownItems.Add(Theme.Item("All Battles...", (s, e) => ShowBattleList()));
        battleMenu.DropDownItems.Add(Theme.Item("All Dialogues...", (s, e) => ShowDialogueList()));
        battleMenu.DropDownItems.Add(Theme.Item("All Cutscenes...", (s, e) => ShowCutsceneList()));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        battleMenu.DropDownItems.Add(Theme.Item("Mod Settings...", (s, e) => EditSettings()));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        _autoGenItem = Theme.Item("Auto-generate Mod on Save", (s, e) => ToggleAutoGenerate());
        _autoGenItem.Checked = _settings.AutoGenerateMod;
        battleMenu.DropDownItems.Add(_autoGenItem);
        battleMenu.DropDownItems.Add(Theme.Item("Regenerate Mod Now...", (s, e) => GenerateBattleMod()));
        battleMenu.DropDownItems.Add(Theme.Item("Mods Manifest (mods.json)...", (s, e) => ShowModsManifest()));
        battleMenu.DropDownItems.Add(new ToolStripSeparator());
        battleMenu.DropDownItems.Add(Theme.Item("Save Battle Config (sidecar only)", (s, e) => SaveBattles(true)));
        battleMenu.DropDownItems.Add(Theme.Item("Export .ntlmod...", (s, e) => ExportNtlmod()));
        battleMenu.DropDownItems.Add(Theme.Item("Install .ntlmod into mods/...", (s, e) => InstallNtlmodFromFile()));
        battleMenu.DropDownOpening += (s, e) => UpdateEntityEntryStates();

        var help = TopMenu("Help(&H)");
        help.DropDownItems.Add(Theme.Item("Keyboard Shortcuts...", (s, e) => ShowHelp()));
        help.DropDownItems.Add(Theme.Item("About", (s, e) => MerDialog.Show(this,
            "Neutraled Map Editor\n\nA Loenn-inspired DELTARUNE room editor: reads data.win, edits room instances, tiles and layers, then writes the whole file back.\n\nBuilt on UndertaleModTool's UndertaleModLib.",
            "About", MessageBoxButtons.OK, MessageBoxIcon.Information)));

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
        var root = Theme.Item("Open Game Chapter");
        var gameRoot = FindGameRoot();
        var live = Theme.Item("Game file (savable)");
        var baseline = Theme.Item("Vanilla baseline (read-only)");
        for (int ch = 1; ch <= 5; ch++)
        {
            if (gameRoot != null)
            {
                string d = Path.Combine(gameRoot, $"chapter{ch}_windows", "data.win");
                if (File.Exists(d))
                {
                    var liveItem = Theme.Item($"Chapter {ch}", (s, e) => OpenPath(d, false));
                    liveItem.ToolTipText = $"Open the Chapter {ch} data.win (savable).";
                    live.DropDownItems.Add(liveItem);
                }
                string b = Path.Combine(gameRoot, "backup", $"chapter{ch}_windows", "data.win");
                if (File.Exists(b))
                {
                    var baseItem = Theme.Item($"Chapter {ch}", (s, e) => OpenPath(b, false));
                    baseItem.ToolTipText = $"Open the Chapter {ch} vanilla baseline data.win (read-only).";
                    baseline.DropDownItems.Add(baseItem);
                }
            }
        }
        live.ToolTipText = @"Open chapterN_windows\data.win: saving is allowed (a rotated .bak backup is written first).";
        baseline.ToolTipText = @"Open backup\chapterN_windows\data.win: read-only baseline, changes are never written back to it.";
        // Editable live files come first: the default entry no longer leads to backup (C3a / A2).
        root.DropDownItems.Add(live);
        root.DropDownItems.Add(baseline);
        if (gameRoot == null) root.DropDownItems.Add(Theme.Item("(Game directory not found: set DELTARUNE_DIR)"));
        return root;
    }

    private ToolStripMenuItem BuildDefaultChapterMenu()
    {
        var root = Theme.Item("Default Startup Chapter (opened when the exe is double-clicked)");
        var auto = Theme.Item("Auto (most recent, then chapter1)");
        auto.ToolTipText = "On a double-click launch, open the most recently opened data.win first; with no record, open Chapter 1.";
        auto.Click += (s, e) => SetDefaultChapter("auto");
        root.DropDownItems.Add(auto);
        for (int ch = 1; ch <= 5; ch++)
        {
            int n = ch;
            var item = Theme.Item("Chapter " + n);
            item.ToolTipText = $"On a double-click launch, always open Chapter {n} (ignoring the recent-files list).";
            item.Click += (s, e) => SetDefaultChapter("chapter" + n);
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        var note = Theme.Item("Note: the chapter opened by a double-click exe / no-arg launch; you can also set it with ntl-gui.exe mapedit default-chapter");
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
            _statusLeft.Text = "Default startup chapter set to " + StartupSettings.Describe(st.DefaultChapter) + "(applies on the next double-click / no-arg launch; settings file " + StartupSettings.DefaultFile + ")";
        }
        catch (Exception ex)
        {
            MerDialog.Show(this, "Failed to save the default startup chapter: \n" + ex.Message, "Setting Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string? FindGameRoot(string? forPath = null) => FileRole.FindGameRoot(forPath);

    // --------------------------------------------------------------- toolbar

    private Panel BuildToolbar()
    {
        var bar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, Padding = new Padding(6, 6, 6, 4), Margin = new Padding(0) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, WrapContents = false, Margin = new Padding(0) };
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 400, BackColor = Theme.Bg1, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };

        string[] tools = { "Select (V)", "Pan (H)", "Place (B)", "Erase (X)", "Tile (T)", "Rect (R)", "Line (L)", "Circle (C)", "Ellipse (E)", "Fill (K)", "Tile Select (S)" };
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

        _undoBtn = new Button { Text = "Undo", Width = 58, Height = 30, Margin = new Padding(0, 0, 4, 0), Enabled = false };
        Theme.StyleButton(_undoBtn);
        _undoBtn.Click += (s, e) => DoUndo();
        left.Controls.Add(_undoBtn);
        _redoBtn = new Button { Text = "Redo", Width = 58, Height = 30, Margin = new Padding(0, 0, 4, 0), Enabled = false };
        Theme.StyleButton(_redoBtn);
        _redoBtn.Click += (s, e) => DoRedo();
        left.Controls.Add(_redoBtn);

        var saveBtn = new Button { Text = "Save", Width = 74, Height = 30, Margin = new Padding(0, 0, 4, 0) };
        Theme.StyleButton(saveBtn, true);
        saveBtn.Click += (s, e) => Save(false);
        right.Controls.Add(saveBtn);

        var fitBtn = new Button { Text = "Fit", Width = 56, Height = 30, Margin = new Padding(4, 0, 0, 0) };
        Theme.StyleButton(fitBtn);
        fitBtn.Click += (s, e) => _canvas.FitToView();
        right.Controls.Add(fitBtn);
        _zoomLabel = new Label { Text = "100%", Width = 56, Height = 30, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.TextDim, Margin = new Padding(4, 0, 0, 0) };
        right.Controls.Add(_zoomLabel);
        var zoomIn = new Button { Text = "+", Width = 34, Height = 30, Margin = new Padding(4, 0, 0, 0) };
        Theme.StyleButton(zoomIn);
        zoomIn.Click += (s, e) => _canvas.ZoomBy(1.25f);
        right.Controls.Add(zoomIn);
        var zoomOut = new Button { Text = "-", Width = 34, Height = 30, Margin = new Padding(4, 0, 0, 0) };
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
        EditorTool.Select => "Select (V)",
        EditorTool.Pan => "Pan (H)",
        EditorTool.Place => "Place (B)",
        EditorTool.Erase => "Erase (X)",
        EditorTool.Tile => "Tile (T)",
        EditorTool.TileRect => "Rect (R)",
        EditorTool.TileLine => "Line (L)",
        EditorTool.TileCircle => "Circle (C)",
        EditorTool.TileEllipse => "Ellipse (E)",
        EditorTool.TileFill => "Fill (K)",
        EditorTool.TileSelect => "Tile Select (S)",
        _ => tool.ToString(),
    };

    /// <summary>Hover descriptions of the tool buttons (shortcut + mouse conventions).</summary>
    private static string ToolHint(EditorTool tool) => tool switch
    {
        EditorTool.Select => "Select (V): left-click to select / drag instances, drag to box-select, right-click for the context menu (Battle / Dialogue / Cutscene / Text override)",
        EditorTool.Pan => "Pan (H): drag with the left button to move the view (wheel zooms; Space pans temporarily)",
        EditorTool.Place => "Place (B): left-click the canvas to place the selected object",
        EditorTool.Erase => "Erase (X): left-click an instance to delete it",
        EditorTool.Tile => "Tile (T): left-click paints / right-click erases / Alt+left-click picks a brush (choose a tile source under this tool first)",
        EditorTool.TileRect => "Rect fill (R): hold the left button and drag out a rectangle; right-click erases the same rectangle",
        EditorTool.TileLine => "Line fill (L): hold the left button and drag out a line; right-click erases",
        EditorTool.TileCircle => "Circle fill (C): hold the left button and drag out a circle; right-click erases",
        EditorTool.TileEllipse => "Ellipse fill (E): hold the left button and drag out an ellipse; right-click erases",
        EditorTool.TileFill => "Fill (K): left-click floods the connected area with the current tile, right-click erases",
        EditorTool.TileSelect => "Tile select (S): drag a box over a tile region to use it as the brush, right-click erases",
        _ => ToolDisplayName(tool),
    };

    /// <summary>The right side of the status bar shows the current tool and display toggles (readable state source for matrix MG-020/024/053..055).</summary>
    private void UpdateToolStatus()
    {
        _statusTool.Text = $"Tool: {ToolDisplayName(_canvas.Tool)} | Grid {(_canvas.ShowGrid ? "On" : "Off")} | Snap {(_canvas.SnapGrid ? "On" : "Off")} | Helpers {(_canvas.ShowHelpers ? "On" : "Off")}";
    }

    // ------------------------------------------------------------ left panel

    private Control BuildLeftPanel()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Bg1, Margin = new Padding(0) };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 240));

        // task 21: the "12 / 147" counter rides on the header row (right-aligned) so it costs no vertical space.
        _roomCount.AutoSize = false;
        _roomCount.Width = 62;
        _roomCount.Height = 20;
        _roomCount.TextAlign = ContentAlignment.MiddleRight;
        _roomCount.ForeColor = Theme.TextDim;
        _roomCount.Font = RowFontSmall;
        _roomCount.Margin = new Padding(0, 0, 8, 0);
        _roomCount.Text = "";
        panel.Controls.Add(BuildFilterHeader("Room", _roomFilter, "Filter rooms...", _roomCount), 0, 0);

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
            OpenRoomAt(i);
        };
        // Double click / explicit activation opens the row under the pointer even when the first click already switched the room
        // or a stale multi-selection made SelectedIndex point somewhere else.
        _roomList.MouseDoubleClick += (s, e) => ActivateRoomRowAtPoint(e.Location);
        _roomFilter.TextChanged += (s, e) => { if (!_syncingLists) RebuildRoomList(); };
        // task 21: Esc inside the filter box clears the filter. The key table maps Esc to "clear selection", but a focused text
        // box is exempt from it (Keymap.TextInputCommands), so this does not steal the canvas shortcut.
        _roomFilter.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            e.SuppressKeyPress = true;
            if (_roomFilter.Text.Length > 0) _roomFilter.Text = string.Empty;
        };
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
        // task 21: the "no rooms match" hint sits in the same cell as the list and is swapped in when nothing matched.
        _roomEmptyHint.Dock = DockStyle.Fill;
        _roomEmptyHint.TextAlign = ContentAlignment.MiddleCenter;
        _roomEmptyHint.ForeColor = Theme.TextDim;
        _roomEmptyHint.Font = RowFont;
        _roomEmptyHint.Padding = new Padding(12, 0, 12, 0);
        _roomEmptyHint.Visible = false;
        var roomListHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Bg1 };
        roomListHost.Controls.Add(_roomList);
        roomListHost.Controls.Add(_roomEmptyHint);
        panel.Controls.Add(roomListHost, 0, 1);

        var layerHeader = Theme.Header("Layer", 260);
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
            _statusLeft.Text = $"Place target layer: {_layerRows[i].Name}";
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

    /// <summary>
    /// Switches to the room in the given room-list row: keeps the highlighted row equal to the open room, then syncs the canvas,
    /// the object list and the inspector. Returns false for group headers and out-of-range indexes (nothing is opened).
    /// </summary>
    private bool OpenRoomAt(int index)
    {
        if (_doc == null || index < 0 || index >= _roomRows.Count) return false;
        if (_roomRows[index].IsHeader) return false;
        _lastRoomIndex = index;
        if (_roomList.SelectedIndex != index)
        {
            // Escape hatch for programmatic calls: suppress SelectedIndexChanged while the selection is moved, then open once below.
            _syncingLists = true;
            try
            {
                _roomList.ClearSelected();
                _roomList.SelectedIndex = index;
            }
            finally { _syncingLists = false; }
        }
        _doc.OpenRoom(_roomRows[index].Room);
        _canvas.FitToView();
        // With "this room only" on, the object list must be recomputed on room switch, otherwise it still lists the previous room's objects.
        RebuildObjectList();
        RebuildInspector();
        UpdateSelectionStatus();
        return true;
    }

    /// <summary>Double-click handler: resolves the row under the pointer instead of trusting SelectedIndex / the click's first pass.</summary>
    private void ActivateRoomRowAtPoint(Point client)
    {
        int index = _roomList.IndexFromPoint(client);
        if (index < 0 || index >= _roomRows.Count || _roomRows[index].IsHeader) return;
        OpenRoomAt(index);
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
        DrawRoomName(e, row, prefix, textX, nameWidth, nameColor);
        if (row.Tag.Length > 0)
            TextRenderer.DrawText(e.Graphics, row.Tag, RowFontSmall,
                new Rectangle(e.Bounds.Right - 112, e.Bounds.Y, 42, e.Bounds.Height),
                row.RemovedFromOrder ? Theme.Red : Theme.Orange,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        TextRenderer.DrawText(e.Graphics, row.SizeText, RowMono,
            new Rectangle(e.Bounds.Right - 68, e.Bounds.Y, 62, e.Bounds.Height),
            Theme.TextDim, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    /// <summary>
    /// task 21: paints "flow number + room name" and highlights the characters the filter actually matched, so the user can
    /// see WHY a row is in the list. Falls back to one ellipsised run when the text does not fit, which keeps the row
    /// identical to the old rendering in that case (a highlight must never change the layout).
    /// </summary>
    private void DrawRoomName(DrawItemEventArgs e, RoomRow row, string prefix, int textX, int nameWidth, Color color)
    {
        string full = prefix + row.Name;
        var span = RoomListNav.MatchSpan(row.Name, _roomFilter.Text);
        if (span.Start < 0)
        {
            TextRenderer.DrawText(e.Graphics, full, RowFont, new Rectangle(textX, e.Bounds.Y, nameWidth, e.Bounds.Height),
                color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }
        const TextFormatFlags seg = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        var unbounded = new Size(int.MaxValue, int.MaxValue);
        int prefixW = prefix.Length == 0 ? 0 : TextRenderer.MeasureText(e.Graphics, prefix, RowFont, unbounded, TextFormatFlags.NoPadding).Width;
        int fullW = TextRenderer.MeasureText(e.Graphics, full, RowFont, unbounded, TextFormatFlags.NoPadding).Width;
        if (fullW > nameWidth)
        {
            TextRenderer.DrawText(e.Graphics, full, RowFont, new Rectangle(textX, e.Bounds.Y, nameWidth, e.Bounds.Height),
                color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }
        int x = textX;
        if (prefix.Length > 0)
        {
            TextRenderer.DrawText(e.Graphics, prefix, RowFont, new Rectangle(x, e.Bounds.Y, prefixW + 2, e.Bounds.Height), color, seg);
            x += prefixW;
        }
        string before = row.Name.Substring(0, span.Start);
        string hit = row.Name.Substring(span.Start, span.Length);
        string after = row.Name.Substring(span.Start + span.Length);
        if (before.Length > 0)
        {
            int w = TextRenderer.MeasureText(e.Graphics, before, RowFont, unbounded, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(e.Graphics, before, RowFont, new Rectangle(x, e.Bounds.Y, w + 2, e.Bounds.Height), color, seg);
            x += w;
        }
        int hitW = TextRenderer.MeasureText(e.Graphics, hit, RowFont, unbounded, TextFormatFlags.NoPadding).Width;
        using (var back = new SolidBrush(Theme.Accent))
            e.Graphics.FillRectangle(back, new Rectangle(x, e.Bounds.Y + 7, hitW, e.Bounds.Height - 14));
        TextRenderer.DrawText(e.Graphics, hit, RowFont, new Rectangle(x, e.Bounds.Y, hitW + 2, e.Bounds.Height), Theme.Bg0, seg);
        x += hitW;
        if (after.Length > 0)
        {
            int w = TextRenderer.MeasureText(e.Graphics, after, RowFont, unbounded, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(e.Graphics, after, RowFont, new Rectangle(x, e.Bounds.Y, w + 2, e.Bounds.Height), color, seg);
        }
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
        _viewMapBtn = new Button { Text = "Map", Width = 64, Height = 24, Margin = new Padding(0, 0, 4, 0) };
        Theme.StyleButton(_viewMapBtn);
        _viewMapBtn.Click += (_, _) => ToggleCodeWorkspace(false);
        flow.Controls.Add(_viewMapBtn);
        _viewCodeBtn = new Button { Text = "Code", Width = 64, Height = 24, Margin = new Padding(0, 0, 4, 0) };
        Theme.StyleButton(_viewCodeBtn);
        _viewCodeBtn.Click += (_, _) => ToggleCodeWorkspace(true);
        flow.Controls.Add(_viewCodeBtn);

        var hint = new Label
        {
            Text = "F8 toggles  ·  Ctrl+S in the code pane saves scripts (not data.win)",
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
        _statusLeft.Text = showCode ? "Switched to the code workspace (F8 returns to the map)" : "Switched back to the map view (F8 opens the code workspace)";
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

        var insHeader = Theme.Header("Properties", 344);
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
        _onlySelectedInfo.Text = "Selected only";
        _onlySelectedInfo.AutoSize = false;
        _onlySelectedInfo.Width = 96;
        _onlySelectedInfo.Height = 22;
        _onlySelectedInfo.ForeColor = Theme.Text;
        _onlySelectedInfo.BackColor = Theme.Bg1;
        _onlySelectedInfo.Margin = new Padding(0, 2, 4, 2);
        _onlySelectedInfo.AccessibleName = "Selected Instance Only";
        _onlySelectedInfo.CheckedChanged += (s, e) => RebuildInspector();
        _entityTip.SetToolTip(_onlySelectedInfo, "When checked, the property panel only shows info while an instance / tile is selected on the canvas, and no longer shows room-wide properties.");
        insQuick.Controls.Add(_onlySelectedInfo);
        _quickBattleBtn = MakeQuickButton("Battle", "Create a battle for the selected entity (or right-click the canvas → Edit this entity's battle...)", () => EditSelectedBattle());
        _quickDialogueBtn = MakeQuickButton("Dialogue", "Create dialogue-only content for the selected entity (or right-click the canvas → Edit this entity's dialogue...)", () => EditSelectedDialogue());
        _quickCutsceneBtn = MakeQuickButton("Cutscene", "Create a cutscene for the selected entity (or right-click the canvas → Edit this entity's cutscene...)", () => EditSelectedCutscene());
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

        var objHeader = Theme.Header("Object", 344);
        objHeader.Dock = DockStyle.Fill;
        objHeader.Margin = new Padding(0);
        panel.Controls.Add(objHeader, 0, 2);
        // "This room only": most of the 353 objects are unrelated to the current room, so by default only objects used in this room are listed.
        _onlyRoomObjects.Text = "This Room Only";
        _onlyRoomObjects.AutoSize = false;
        _onlyRoomObjects.Width = 96;
        _onlyRoomObjects.ForeColor = Theme.Text;
        _onlyRoomObjects.BackColor = Theme.Bg1;
        _onlyRoomObjects.CheckAlign = ContentAlignment.MiddleLeft;
        _onlyRoomObjects.Checked = true;
        _onlyRoomObjects.AccessibleName = "List only this room's objects";
        _onlyRoomObjects.CheckedChanged += (s, e) =>
        {
            RebuildObjectList();
            SetStatusLine(_onlyRoomObjects.Checked ? "Object list: only objects used by this room" : "Object list: all objects");
        };
        _entityTip.SetToolTip(_onlyRoomObjects, "Only list objects actually used in the current room; uncheck to show all objects.");
        panel.Controls.Add(BuildFilterHeader("", _objFilter, "Filter objects...", _onlyRoomObjects), 0, 3);

        // P2-2: filter the object list by entity category (ANDed with the text filter above).
        var categoryRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Bg1, Margin = new Padding(0),
        };
        categoryRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        categoryRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var categoryLabel = new Label
        {
            Text = "Category:", AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextDim, Margin = new Padding(8, 0, 0, 0),
        };
        categoryRow.Controls.Add(categoryLabel, 0, 0);
        _objCategoryCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _objCategoryCombo.Dock = DockStyle.Fill;
        _objCategoryCombo.FlatStyle = FlatStyle.Flat;
        _objCategoryCombo.BackColor = Theme.Bg2;
        _objCategoryCombo.ForeColor = Theme.Text;
        _objCategoryCombo.Margin = new Padding(0, 3, 8, 3);
        _objCategoryCombo.AccessibleName = "Entity category filter";
        _objCategoryCombo.Items.Add("All categories");
        foreach (var category in ObjectCategoryInfo.All) _objCategoryCombo.Items.Add(ObjectCategoryInfo.DisplayName(category));
        _objCategoryCombo.SelectedIndex = 0;
        _objCategoryCombo.SelectedIndexChanged += (s, e) => OnCategoryFilterChanged();
        _entityTip.SetToolTip(_objCategoryCombo,
            "Filter the object list by entity category (works together with the text filter). The category looks at the object name, parent object, event types and sprite, checked in the order Collision → Battle → ... → Other.");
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
            _statusLeft.Text = $"Place object: {row.Name} (press B to return to the place tool)"
                + (row.Dynamic.Length > 0 ? "  ★ This object is created dynamically at runtime in this room (" + row.Dynamic + "), and the canvas has no static instance of it" : "")
                + DescribeObjectVanilla(row.Obj);
            _canvas.Invalidate();
        };
        var objMenu = new ContextMenuStrip { BackColor = Theme.Bg1, ForeColor = Theme.Text };
        var objVanillaItem = new ToolStripMenuItem("View Vanilla Interaction / Events...");
        objVanillaItem.Click += (s, e) => ShowObjectVanillaViewer(MenuObjectRow()?.Obj);
        objMenu.Items.Add(objVanillaItem);
        // Dynamically created objects (with no instance on the canvas) must also go straight to dialogue editing — this is the entry for "align entity interactions with vanilla".
        var objDialogueItem = new ToolStripMenuItem("Edit This Object's Vanilla Dialogue...");
        objDialogueItem.Click += (s, e) =>
        {
            var rowObj = MenuObjectRow()?.Obj;
            if (rowObj == null) return;
            EditVanillaDialogue(GameData.Name(rowObj.Name), new[] { rowObj });
        };
        objMenu.Items.Add(objDialogueItem);
        // Task 23: the object list answers "is this object here?" and "what is it?"; this answers "where did I place it?"
        // (read-only scan over the loaded rooms - no instance, object or serialization changes).
        var objUsageItem = new ToolStripMenuItem("Find Rooms Using This Object...");
        objUsageItem.Click += (s, e) =>
        {
            var usageRow = MenuObjectRow();
            if (usageRow != null) ShowObjectUsage(usageRow);
        };
        objMenu.Items.Add(objUsageItem);
        // Right-clicking a row must act on that row: the list selection is left alone (selecting also arms the place
        // tool, which would fire just because the user wanted to look something up), so the hit row is captured here.
        _objList.MouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            int hit = _objList.IndexFromPoint(e.Location);
            _objMenuRow = hit >= 0 && hit < _objRows.Count ? _objRows[hit] : null;
        };
        var objTargetItem = new ToolStripMenuItem("Target: (no object)") { Enabled = false, ForeColor = Theme.TextDim };
        objMenu.Items.Insert(0, objTargetItem);
        objMenu.Items.Insert(1, new ToolStripSeparator());
        objMenu.Opening += (s, e) =>
        {
            var menuTarget = MenuObjectRow();
            if (menuTarget == null)
            {
                e.Cancel = true;
                return;
            }
            objTargetItem.Text = MerLang.T("Target:") + " " + menuTarget.Name;
            objTargetItem.ForeColor = Theme.TextDim;
        };
        _objList.ContextMenuStrip = objMenu;
        _objFilter.TextChanged += (s, e) => RebuildObjectList();
        panel.Controls.Add(_objList, 0, 5);

        var tileHeader = Theme.Header("Tile Brush", 344);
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
        _pickTileSourceBtn.Text = "Choose Tile Source... (pick a region inside a sprite frame)";
        _pickTileSourceBtn.Dock = DockStyle.Fill;
        _pickTileSourceBtn.Margin = new Padding(8, 2, 8, 1);
        Theme.StyleButton(_pickTileSourceBtn);
        _pickTileSourceBtn.Click += (s, e) => PickTileSource();
        _paletteBtn.Text = "Tile Palette... (click a cell to pick a brush)";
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
        _tileList.AccessibleName = "Tile Brush";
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
                        Name = string.IsNullOrEmpty(spr) ? "Tiles" : spr,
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
            _statusLeft.Text = "The current target is a native Tiles layer: pick a tile of the native tileset in the tile palette (the size follows the tileset)";
            OpenTilePalette();
            return;
        }
        var spr = AssetPickerDialog.Show(this, _doc.Game, "Choose a tile source (then box-select a region inside the frame)");
        if (spr == null) return;
        if (_doc.Game.Frame(spr, 0) == null)
        {
            _statusLeft.Text = "This sprite has no usable texture frames";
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
        _statusLeft.Text = $"Tile brush: {label} (drag left to paint / drag right to erase / Alt or middle-click to pick)";
        _canvas.Invalidate();
        RebuildInspector();
    }

    /// <summary>Sets "atlas sprite + source rectangle inside the frame" as the current tile brush (shared by choosing a source / the palette).</summary>
    private void ApplyTileBrush(UndertaleSprite spr, Rectangle source, bool fromPalette = false)
    {
        if (_doc?.Game == null) return;
        var brush = RoomEdit.MakeTileBrush(_doc.Game.Data, spr, source);
        ApplyLegacyBrush(brush, $"{GameData.Name(spr.Name)} (source {brush.SourceX},{brush.SourceY} · {brush.Width}×{brush.Height}" +
                                (fromPalette ? " · palette" : "") + ")");
    }

    /// <summary>Sets one cell of a native tileset as the current native brush (shared by the palette / native source).</summary>
    private void ApplyNativeBrush(NativeTileBrush brush, bool fromPalette = false)
    {
        _canvas.SetNativeBrush(brush); // fires BrushChanged → RememberCurrentBrush
        SetTool(EditorTool.Tile);
        _tileList.ClearSelected();
        _statusLeft.Text = $"Native tile brush: id {brush.TileId} · flags {brush.Flags} · {brush.CellSize.W}×{brush.CellSize.H}" +
                           (fromPalette ? " · palette" : "") + "(drag left to paint / drag right to erase / Alt or middle-click to pick)";
        _canvas.Invalidate();
        RebuildInspector();
    }

    /// <summary>P1-13: records the canvas's current tile brush in the "8 most recent" and refreshes the brush strip (shared by all switching paths).</summary>
    private void RememberCurrentBrush()
    {
        if (_canvas.NativeBrush is { } native)
        {
            string label = $"Native id {native.TileId} · flags {native.Flags} · {native.CellSize.W}×{native.CellSize.H}";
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
        string currentLabel = "Current brush: (none selected)";
        Bitmap? current = null;
        try
        {
            if (_canvas.NativeBrush is { } native && _doc?.Game != null)
            {
                currentLabel = $"Native id {native.TileId} · flags {native.Flags} · {native.CellSize.W}×{native.CellSize.H}";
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
            currentLabel = "Current brush: (preview unavailable)";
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
        var spr = AssetPickerDialog.Show(this, _doc.Game, "Choose background layer sprite");
        if (spr == null) return;
        if (!_doc.SetBackgroundSprite(layer, spr)) return;
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        UpdateTitle();
        _statusLeft.Text = $"Background sprite: {GameData.Name(spr.Name)}";
    }

    // ------------------------------------------------------------- status bar

    private Panel BuildStatusBar()
    {
        var bar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg1, Margin = new Padding(0) };
        _statusLeft.Text = "Ready — File → Open data.win";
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
        _statusRoom.Text = "No file open";
        _statusRoom.TextAlign = ContentAlignment.MiddleLeft;
        _statusRoom.Padding = new Padding(10, 0, 0, 0);
        _statusRoom.ForeColor = Theme.Text;
        _statusRoom.Font = Theme.Mono(8.5f);
        // P1-11 persistent selection count: placed to the right of the room info (Dock=Left order makes it hug _statusRoom).
        _statusSel.Dock = DockStyle.Left;
        _statusSel.Width = 210;
        _statusSel.Text = "0 instances / 0 tiles selected";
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
        _doc.StateChanged += () =>
        {
            UpdateTitle();
            UpdateUndoState();
            // Task 33: the status bar's "  * unsaved" rides on the same Dirty flag as the title asterisk. While only the title
            // was refreshed the two disagreed after a landed drag (title "data.win *", status bar still clean) and again after
            // an undo back to the saved point (title clean, status bar still "  * unsaved"), which reads as "the undo did not take".
            UpdateStatus();
        };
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
            Title = "Open data.win",
            Filter = "GameMaker data.win|data.win;*.win|All files|*.*",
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
            if (silentFailure) { SetStatusLine("File not found:" + path); return OpenOutcome.Missing; }
            MerDialog.Show(this, "File not found: \n" + path, "Open Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return OpenOutcome.Missing;
        }
        // Task 25: opening another data.win also throws away a sidecar that never reached disk (SaveBattles marks it dirty
        // on failure), so the prompt has to cover both states instead of only the map document.
        bool openMapDirty = _doc?.Dirty == true;
        if (!force && UnsavedWork.Any(openMapDirty, _unsaved.ConfigDirty))
        {
            var r = MerDialog.Show(this, UnsavedWork.OpenPrompt(openMapDirty, _unsaved.ConfigDirty), "Unsaved Changes",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return OpenOutcome.Cancelled;
        }
        // Task 72: the Studio window borrows this GameData, so it must release every tab before the model is replaced.
        if (_studio is { IsDisposed: false })
        {
            if (!_studio.ConfirmCloseAll()) return OpenOutcome.Cancelled;
            _studio.Close();
            _studio.Dispose();
            _studio = null;
        }
        Cursor = Cursors.WaitCursor;
        _statusLeft.Text = "Reading " + path + " …";
        Application.DoEvents();
        try
        {
            if (_palette != null && !_palette.IsDisposed) _palette.Close();
            _palette = null;
            var game = new GameData(path);
            _doc?.Dispose();
            _doc = new EditorDocument(game, path);
            // Vanilla baseline: sidecars are written to Neutraled/editor/ (backup is not touched), so "opening the vanilla data allows editing dialogue / battle / cutscene directly".
            // Task 60: the document already derived the install root from this file; reuse it instead of probing again.
            var gameRootForSidecar = _doc.Project.GameRoot;
            string sidecarPath = BattleProject.SidecarForEdit(path, gameRootForSidecar);
            bool sidecarFresh = !File.Exists(sidecarPath);
            _battles = BattleProject.LoadOrNew(sidecarPath);
            // A different data.win also means a different sidecar: both dirty states start from disk again.
            _unsaved.Reset();
            if (sidecarFresh) _battles.File.Mod.Leaf = BattleProject.ChapterLeaf(path);
            _vanilla = new VanillaCode(game.Data, path);
            // Task 51: the live/ + mods/ tree, the open dialogs and the script search belong to the file being edited,
            // not to the install the exe happens to sit in (a portable copy used to search the real install).
            _codeWorkspace.SetProjectRoot(gameRootForSidecar);
            // The "vanilla code (read-only)" tree in the code workspace follows the current data.win (cached per chapter; one export is reused for repeated reads).
            _codeWorkspace.SetVanillaSource(path, VanillaCode.GuessChapter(path));
            // Task 71: the symbol index only treats identifiers the open game actually owns as resource references.
            _codeWorkspace.SetResourceNames(
                game.Data.Rooms.Select(r => GameData.Name(r.Name))
                    .Concat(game.Data.GameObjects.Select(o => GameData.Name(o.Name)))
                    .Concat(game.Data.Sprites.Select(s => GameData.Name(s.Name)))
                    .Concat(game.Data.Backgrounds.Select(b => GameData.Name(b.Name)))
                    .Concat(game.Data.Fonts.Select(f => GameData.Name(f.Name)))
                    .Concat(game.Data.Sounds.Select(s => GameData.Name(s.Name)))
                    .Concat(game.Data.Scripts.Select(s => GameData.Name(s.Name)))
                    .Concat(game.Data.Shaders.Select(s => GameData.Name(s.Name)))
                    .Concat(game.Data.Sequences.Select(s => GameData.Name(s.Name)))
                    .Concat(game.Data.Paths.Select(p => GameData.Name(p.Name))));
            _vanillaCache.Clear();
            _capabilityCache.Clear();
            _startupNote = "";
            _objects.Clear();
            _objects.AddRange(game.Data.GameObjects);
            DropObjectThumbs();   // Dispose the object thumbnails of the previous document (Dispose first, then Clear)
            WireDocument();
            _canvas.Attach(_doc);
            _fileRole = _doc.Project.Role;
            _deployedArtifact = FileRole.IsLive(_fileRole) && FileRole.HasDeploySignature(path);
            _warnedDeployed = false;
            _openedWin = FileStamp.Capture(path) is { } openedStamp ? (path, openedStamp) : null;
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
            string loaded = $"Loaded {Path.GetFileName(path)} — {_roomRows.Count} rooms / {_objects.Count} objects";
            if (_startupNote.Length > 0) loaded += "  ·  " + _startupNote;
            if (_fileRole == FileKind.Baseline)
                loaded += "  ·  " + FileRole.BaselineBadge + "(data.win is left alone; changes are stored in Neutraled/editor and a mod is generated)";
            else if (FileRole.IsLive(_fileRole))
                loaded += "  ·  " + FileRole.Badge(_fileRole, _deployedArtifact);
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
                SetStatusLine("Open failed:" + ex.Message);
                return OpenOutcome.ReadFailed;
            }
            MerDialog.Show(this, "Failed to read data.win: \n" + ex.Message, "Open Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "Open Failed";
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
            var rooms = _doc.Game.Rooms.ToList();
            var entries = _settings.SortRoomsByFlow
                ? RoomFlow.Build(rooms)
                : RoomFlow.BuildDataOrder(rooms);
            // Task 19: filtering and "which row to select" moved to RoomListNav.BuildRows so the self-test can assert them
            // without opening a window (the old inline code fell back to the first row when nothing matched).
            var built = RoomListNav.BuildRows(entries, filter, _doc.IsRemovedFromOrder, _doc.Room);
            // task 21: tell the user how much the filter actually kept, and say so explicitly when it kept nothing.
            // "12 / 147" counts real rooms only (group headers are separators, never rooms).
            int totalRooms = RoomListNav.CountRooms(entries);
            int matchedRooms = RoomListNav.CountRoomRows(built.Rows);
            _roomCount.Text = RoomListNav.CountLabel(matchedRooms, totalRooms);
            bool noMatches = RoomListNav.IsEmptyResult(filter, matchedRooms);
            _roomList.Visible = !noMatches;
            _roomEmptyHint.Visible = noMatches;
            if (noMatches)
                _roomEmptyHint.Text = MerLang.T("No rooms match \"{0}\"", filter) + Environment.NewLine +
                                      MerLang.T("Clear the filter box (Esc) to see all {0} rooms", totalRooms);
            _roomRows.Clear();
            foreach (var row in built.Rows)
            {
                _roomRows.Add(new RoomRow
                {
                    Room = row.Room!, // null only for group headers, which never read this
                    Name = row.Name,
                    IsHeader = row.IsHeader,
                    SizeText = row.Room == null ? "" : $"{row.Room.Width}×{row.Room.Height}",
                    Depth = row.Depth,
                    Order = row.Order,
                    Tag = row.Tag,
                    RemovedFromOrder = row.RemovedFromOrder,
                });
            }
            _roomList.BeginUpdate();
            _roomList.Items.Clear();
            foreach (var r in _roomRows) _roomList.Items.Add(r);
            _roomList.EndUpdate();
            _lastRoomIndex = built.SelectedIndex;
            _roomList.SelectedIndex = built.SelectedIndex;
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
        if (_doc?.Room == null) return "No room open";
        if (_roomFilter.Text.Trim().Length > 0)
            return "Clear the room filter box on the left first: a filtered list is trimmed, so the drop position cannot map to a real room order";
        if (_settings.SortRoomsByFlow)
            return "The current view is \"Sort Rooms by Story Flow\": flow order is not the data.Rooms order, so turn it off in the View menu first";
        if (IsBaselineEdit())
            return "The baseline editing session cannot change the room resource order (that writes straight into the vanilla data.win ROOM table, and room_goto(index) would silently jump to the wrong room)";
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
            SetStatusLine("Cannot drag to reorder:" + blocked);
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
            ? $"{scan.RelativeJumpTotal} other relative jumps ({scan.RelativeJumpSummary(3)}) would be shifted along with it."
            : "";
        string indexHint = scan.DoorIndexReferences > 0
            ? $"{scan.DoorIndexReferences} other numeric room indices (doorRoom = number / room_goto(number)) would point at another room."
            : "";
        string deadHint = scan.DeadNamedReferences.Count > 0
            ? $"\n\nℹ The references also contain {scan.DeadNamedReferences.Count} room names that are not in data.Rooms (the vanilla data already was like this, it is not caused by this change): {scan.DeadNamedSummary(3)}."
            : "";
        string msg = $"Room reordered: {GameData.Name(room.Name)} → position {RoomOrder.IndexOf(data, room) + 1} (Ctrl+Z to undo);" +
                     "code that jumps by index or by order, like room_goto(index) / room_next, will be affected." + jumpHint + indexHint;
        SetStatusLine(msg,
            "The room resource index is the n in room_goto(n); room_next takes the next room in flow order. Reordering only changes the order in the ROOM table, not room contents.\n" +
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
                    UndertaleRoom.LayerType.Instances => "Instances",
                    UndertaleRoom.LayerType.Background => "Background",
                    UndertaleRoom.LayerType.Assets => "Tiles",
                    UndertaleRoom.LayerType.Tiles => "Tiles",
                    UndertaleRoom.LayerType.Effect => "Effects",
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
                string meta = (string.IsNullOrEmpty(sprite) ? "(no sprite)" : sprite)
                    + " · " + ObjectCategoryInfo.DisplayName(ObjectCategoryRules.Classify(obj))
                    + " · Depth " + obj.Depth
                    + (obj.Visible ? "" : " · Invisible")
                    + (obj.Solid ? " · solid" : "")
                    + (obj.Persistent ? " · persistent" : "")
                    + (dynamicInfo.Length > 0 ? "  ★ created dynamically ← " + dynamicInfo : "");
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
            SetStatusLine("Category filter: first pick a category in the \"Category\" dropdown above the object list on the right, then check \"Show only the selected category\".");
            return;
        }
        _canvas.CategoryFilter = category;
        UpdateCategoryStatus();
    }

    private void UpdateCategoryStatus()
    {
        var category = SelectedObjectCategory();
        string list = category == null ? "Object list: all categories" : "Object list: only " + ObjectCategoryInfo.DisplayName(category.Value);
        string canvas = _canvas.FilterByCategory && _canvas.CategoryFilter != null
            ? "Canvas shows only " + ObjectCategoryInfo.DisplayName(_canvas.CategoryFilter.Value)
            : (_canvas.ShowCategoryColors ? "Canvas colored by category" : "Canvas normal");
        SetStatusLine(list + " | " + canvas);
    }

    // ------------------------------------------------------------- P2-8 chapter stats and QA check

    private ChapterStatsDialog? _statsDialog;

    /// <summary>Room → Chapter Stats and QA Check… (modeless: after double-clicking a row to jump to a room, the canvas can be inspected right away).</summary>
    private void ShowChapterStats()
    {
        if (_doc == null)
        {
            SetStatusLine("Open a data.win first to run chapter stats");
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
        SetStatusLine("Jump to room:" + GameData.Name(room.Name) + "(from chapter stats)");
    }

    private void UpdateStatus()
    {
        if (_doc?.Room == null)
        {
            _statusRoom.Text = "No file open";
            _statusLeft.Text = "Ready — File → Open data.win";
            SyncLearnAutoTileItem();
            return;
        }
        int instances = RoomEdit.AllInstances(_doc.Room).Count();
        int tiles = _doc.Room.Layers?.Sum(l => (l.AssetsData?.LegacyTiles?.Count ?? 0) + NativeTiles.CountNonZero(l)) ?? 0;
        _statusRoom.Text = $"{_doc.RoomName()} · {_doc.Room.Width}×{_doc.Room.Height} · {instances} instances · {tiles} tiles" + UnsavedWork.StatusMarker(_doc.Dirty, _unsaved.ConfigDirty);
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
        return "; mod generated: " + Path.GetFileName(gen.ModDir.TrimEnd(Path.DirectorySeparatorChar));
    }

    private void UpdateTitle()
    {
        if (_doc == null)
        {
            Text = MerLang.T("Neutraled Map Editor");
            return;
        }
        string name = Path.GetFileName(_doc.FilePath);
        string dir = Path.GetDirectoryName(_doc.FilePath) ?? "";
        string badge = _fileRole == FileKind.Other ? "" : $"  [{MerLang.T(FileRole.Badge(_fileRole, _deployedArtifact))}]";
        Text = $"{name}{UnsavedWork.TitleMarker(_doc.Dirty, _unsaved.ConfigDirty)} — {dir}{badge}";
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
            _miUndo.Text = label.Length > 0 ? "Undo " + label : "Undo";
        }
        if (_miRedo != null)
        {
            _miRedo.Enabled = canRedo;
            string label = MenuSafe(_doc?.RedoLabel);
            _miRedo.Text = label.Length > 0 ? "Redo " + label : "Redo";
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

    /// <summary>
    /// task 20: a rebuild disposes every control in the panel, which also drops the AutoScroll offset. The offset is
    /// remembered together with the context it belongs to (room + selection, not the field values — those change on
    /// every commit) and restored when the context survived the rebuild. A different selection starts at the top,
    /// as before.
    /// </summary>
    private void RebuildInspector()
    {
        if (_inspectorRebuildSuppress > 0) return;   // task 20: a bulk commit refreshes its own box in place
        string keepKey = InspectorScrollKey();
        Point keepScroll = _inspector.AutoScrollPosition;
        RebuildInspectorCore();
        RestoreInspectorScroll(keepKey, keepScroll);
    }

    /// <summary>Room + selection + selected tile: what the panel is about, ignoring the values currently shown.</summary>
    private string InspectorScrollKey()
    {
        if (_doc?.Room == null) return "none";
        var ids = string.Join(",", _doc.Selection.Take(4).Select(i => i.InstanceID));
        var tile = _doc.SelectedTile;
        return _doc.RoomName() + "|" + _doc.Selection.Count + "|" + ids + "|" + (tile == null ? "-" : tile.X + "," + tile.Y);
    }

    private void RestoreInspectorScroll(string key, Point scroll)
    {
        if (scroll.Y >= 0 && scroll.X >= 0) return;                    // AutoScrollPosition reports 0 while at the top
        if (!string.Equals(key, InspectorScrollKey(), StringComparison.Ordinal)) return;
        _inspector.PerformLayout();
        _inspector.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);  // the getter returns a negative offset, the setter wants a positive one
    }

    private void RebuildInspectorCore()
    {
        // The availability of the three Mod content entries depends only on the selected instance; refreshed uniformly here (every call site goes through it).
        UpdateEntityEntryStates();
        ClearInspector();
        if (_doc?.Room == null)
        {
            // This section used to hard-code letters/chords into the labels, which became untrue after rebinding; now they are computed from the keymap.
            AddHint("Open a data.win to see room and instance properties here.\n\nShortcuts:" +
                KeyHint(EditorCommand.ToolSelect) + " Select · " + KeyHint(EditorCommand.ToolPan) + " Pan · " +
                KeyHint(EditorCommand.ToolPlace) + " Place · " + KeyHint(EditorCommand.ToolErase) + " Erase · " +
                KeyHint(EditorCommand.ToolTile) + " Tile · " + KeyHint(EditorCommand.ToolTileRect) + " Rect · " +
                KeyHint(EditorCommand.ToolTileLine) + " Line · " + KeyHint(EditorCommand.ToolTileCircle) + " Circle · " +
                KeyHint(EditorCommand.ToolTileEllipse) + " Ellipse · " + KeyHint(EditorCommand.ToolTileFill) + " Fill · " +
                KeyHint(EditorCommand.ToolTileSelect) + " Tile select\n" +
                KeyHint(EditorCommand.ZoomFit) + " Fit · " + KeyHint(EditorCommand.ToggleGrid) + " Grid · " +
                KeyHint(EditorCommand.Delete) + " Delete · " + KeyHint(EditorCommand.Undo) + " Undo\n" +
                "(See \"Edit → Keyboard Shortcuts...\" for the full list; the menus also show the current key bindings.)");
            FitInspectorHeight();
            return;
        }
        if (_onlySelectedInfo.Checked && !HasAnySelection())
        {
            AddSection("Selected Instance Only");
            AddHint("\"Selected instance only\" is on: click an instance on the canvas and only its properties / vanilla interaction / Mod content are shown here.\n\nTurn off \"Selected only\" at the right of the property title row to go back to showing room properties when nothing is selected.");
            FitInspectorHeight();
            return;
        }
        if (_doc.SelectedTile != null)
        {
            var tile = _doc.SelectedTile;
            AddSection("Tiles");
            AddReadonly("Sprite", GameData.Name(tile.SpriteDefinition?.Name));
            var tileLayer = RoomEdit.LayerOfTile(_doc.Room, tile);
            AddReadonly("Layer", tileLayer == null ? "" : GameData.Name(tileLayer.LayerName));
            AddNumberField("X", tile.X, v => ApplyTile(t => t.X = v));
            AddNumberField("Y", tile.Y, v => ApplyTile(t => t.Y = v));
            AddNumberField("Width", (int)tile.Width, v => ApplyTile(t => t.Width = (uint)Math.Clamp(v, 1, 4096)));
            AddNumberField("Height", (int)tile.Height, v => ApplyTile(t => t.Height = (uint)Math.Clamp(v, 1, 4096)));
            AddNumberField("Source X", tile.SourceX, v => ApplyTile(t => t.SourceX = v));
            AddNumberField("Source Y", tile.SourceY, v => ApplyTile(t => t.SourceY = v));
            AddFloatField("Scale X", tile.ScaleX, v => ApplyTile(t => t.ScaleX = v));
            AddFloatField("Scale Y", tile.ScaleY, v => ApplyTile(t => t.ScaleY = v));
            AddColorField("Color", tile.Color, v => ApplyTile(t => t.Color = v));
            AddReadonly("Tile ID", tile.InstanceID.ToString());
            AddSection("Actions");
            var delTile = new Button { Text = "Delete this tile (Delete)", Height = 28 };
            Theme.StyleButton(delTile);
            delTile.Click += (s, e) => DeleteSelection();
            AddSpan(delTile);
            AddHint("Alt+click the canvas to pick a tile; with a tile brush selected, drag left to paint continuously and drag right to erase continuously.\nRect (R) / Line (L) / Circle (C) / Ellipse (E) fill the whole dragged region and right-click erases the same region; Fill (K) replaces a connected area.\n\"Tile Palette...\" lets you click a cell of the whole tileset to pick a brush (modeless, you can keep painting while it is open).");
            FitInspectorHeight();
            return;
        }
        if (_doc.SelectedNativeTile != null)
        {
            var cell = _doc.SelectedNativeTile;
            AddSection("Native tiles (GMS2 Tiles)");
            AddReadonly("Layer", GameData.Name(cell.Layer.LayerName));
            AddReadonly("Cell", $"[{cell.X}, {cell.Y}]  {cell.Rect.Width}×{cell.Rect.Height}");
            AddReadonly("Tile ID", cell.TileId.ToString());
            AddReadonly("Flags", $"{cell.Flags} ({TileFlags.Describe(cell.Flags)})");
            AddReadonly("Tileset", GameData.Name(cell.Layer.TilesData?.Background?.Name));
            AddReadonly("Source rect", NativeTiles.DescribeSource(cell.Layer, cell.Value));
            if (_doc.NativeSelectionCount > 1)
                AddReadonly("Selected Tiles", $"{_doc.NativeSelectionCount} cells (the flip / rotate and delete below apply to every selected cell)");
            AddSection("Flip / Rotate");
            AddButtonRow3("Flip Horizontal (Shift+V)", () => ApplyNativeTileFlags(TileFlags.Op.FlipHorizontal, "Flipped {0} native tiles horizontally"),
                          "Flip Vertical (Shift+H)", () => ApplyNativeTileFlags(TileFlags.Op.FlipVertical, "Flipped {0} native tiles vertically"),
                          "Rotate 90° (Shift+R)", () => ApplyNativeTileFlags(TileFlags.Op.Rotate90, "Rotated {0} native tiles by 90°"));
            AddSection("Actions");
            var delNative = new Button { Text = "Delete this tile (Delete)", Height = 28 };
            Theme.StyleButton(delNative);
            delNative.Click += (s, e) => DeleteSelection();
            AddSpan(delNative);
            AddHint("A native Tiles layer has no separate Tile objects; the selection is one cell in the grid, and deleting sets that cell's id to 0 (undoable).\nFlip / rotate only touches 3 flag bits in the high 4 bits (horizontal / vertical / clockwise 90°); box-select with \"Tile select (S)\" to batch them (Shift+V/H/R).\nRight-clicking a single cell with \"Tile select (S)\" also erases it directly.");
            FitInspectorHeight();
            return;
        }
        if (_doc.SelectedSprite != null && _doc.SelectedSpriteLayer != null)
        {
            var si = _doc.SelectedSprite;
            var siLayer = _doc.SelectedSpriteLayer;
            var spr = RoomRender.ResolveSprite(_doc.Game, si);
            bool nine = siLayer.AssetsData?.NineSlices?.Contains(si) == true;
            AddSection(nine ? "Nine-slice sprite instance" : "Sprite instance (Assets)");
            AddReadonly("Sprite", GameData.Name(spr?.Name));
            AddReadonly("Layer", GameData.Name(siLayer.LayerName));
            AddReadonly("Frame", $"{si.WrappedFrameIndex} / {Math.Max(1, spr?.Textures?.Count ?? 1)}");
            AddNumberField("X", si.X, v => ApplySprite(s => s.X = v));
            AddNumberField("Y", si.Y, v => ApplySprite(s => s.Y = v));
            AddFloatField("Scale X", si.ScaleX, v => ApplySprite(s => s.ScaleX = v));
            AddFloatField("Scale Y", si.ScaleY, v => ApplySprite(s => s.ScaleY = v));
            AddFloatField("Rotation", si.Rotation, v => ApplySprite(s => s.Rotation = v));
            AddFloatField("Frame index", si.FrameIndex, v => ApplySprite(s => s.FrameIndex = v));
            AddColorField("Color", si.Color, v => ApplySprite(s => s.Color = v));
            AddSection("Actions");
            var delSprite = new Button { Text = "Delete this sprite instance (Delete)", Height = 28 };
            Theme.StyleButton(delSprite);
            delSprite.Click += (s, e) => DeleteSelection();
            AddSpan(delSprite);
            AddHint("Assets-layer sprites render by x/y/scale/rotation/colour; edits repaint immediately and can be undone with Ctrl+Z.");
            FitInspectorHeight();
            return;
        }
        if (_doc.Selection.Count > 1)
        {
            AddSection($"{_doc.Selection.Count} instances selected");
            var del = new Button { Text = "Delete selection (Delete)", Height = 28 };
            Theme.StyleButton(del);
            del.Click += (s, e) => DeleteSelection();
            AddSpan(del);
            AddSection("Bulk align");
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
            AlignBtn("Align left", EditorDocument.AlignMode.Left, "Align left");
            AlignBtn("Center X", EditorDocument.AlignMode.CenterX, "Center horizontally");
            AlignBtn("Align right", EditorDocument.AlignMode.Right, "Align right");
            AlignBtn("Align top", EditorDocument.AlignMode.Top, "Align top");
            AlignBtn("Center Y", EditorDocument.AlignMode.CenterY, "Center vertically");
            AlignBtn("Align bottom", EditorDocument.AlignMode.Bottom, "Align bottom");
            AlignBtn("Distribute X", EditorDocument.AlignMode.DistributeX, "Distribute horizontally");
            AlignBtn("Distribute Y", EditorDocument.AlignMode.DistributeY, "Distribute vertically");
            AddSpan(alignGrid);
            AddSection("Bulk properties");
            AddBatchNumberField("X", i => i.X, (i, v) => i.X = v, "Set X on {0} instances");
            AddBatchNumberField("Y", i => i.Y, (i, v) => i.Y = v, "Set Y on {0} instances");
            AddBatchFloatField("Scale X", i => i.ScaleX, (i, v) => i.ScaleX = v, "Set scale X on {0} instances");
            AddBatchFloatField("Scale Y", i => i.ScaleY, (i, v) => i.ScaleY = v, "Set scale Y on {0} instances");
            AddBatchFloatField("Rotation", i => i.Rotation, (i, v) => i.Rotation = v, "Set rotation on {0} instances");
            AddBatchColorField("Color", i => i.Color, (i, v) => i.Color = v, "Set color on {0} instances");
            AddBatchLayerField("Moved {0} instances to the target layer");
            AddHint("Bulk properties only writes the fields you filled in: a value shared by all is shown, differing values leave the box empty and show \"(multiple values)\";\nan empty box (left untouched) is never committed, so changing rotation does not overwrite anyone's position. Each field change = one undo.");
            AddHint("Dragging moves the whole selection; arrow keys nudge it (hold Shift for 8px steps).\nAlign / distribute use the bounding box estimated from the current image frame × scale (with rotation, approximated by the rotated AABB around the center).");
            FitInspectorHeight();
            return;
        }
        if (_doc.Selection.Count == 1)
        {
            var inst = _doc.Selection[0];
            AddSection("Instances");
            AddReadonly("Object", GameData.Name(inst.ObjectDefinition?.Name));
            AddReadonly("Instance ID", inst.InstanceID.ToString());
            AddVanillaSection(inst);
            var instCap = CapabilityOf(inst);
            AddReadonly("Ability", instCap.Summary);
            AddSection("Mod battle (editable)");
            var instRoom = _doc.RoomName();
            var instBattle = _battles?.ForInstance(instRoom, inst.InstanceID);
            if (instBattle == null)
            {
                AddReadonly("Status", "(Unbound)");
                AddButtonRow("", "Create a battle for this entity...", () => EditSelectedBattle(),
                    instCap.CanBattle ? null : instCap.BattleBlockedReason);
            }
            else
            {
                AddReadonly("Status", instBattle.Id + "(" + instBattle.Kind + (instBattle.Enabled ? "" : ", disabled") + ")");
                AddReadonly("Size", instBattle.Turns.Count + " rounds / " + instBattle.Enemies.Count + " enemies");
                AddButtonRow("", "Edit battle...", () => EditSelectedBattle());
                AddButtonRow("", "Unbind", () =>
                {
                    if (_battles == null) return;
                    _battles.RemoveBattle(instRoom, inst.InstanceID);
                    if (!SaveBattles(false))
                        _statusLeft.Text = "Battle unbound in memory, but the editor config was not written (still * unsaved)";
                    RebuildInspector();
                });
            }
            AddSection("Mod cutscene (editable)");
            var instCutscene = _battles?.CutsceneForInstance(instRoom, inst.InstanceID);
            if (instCutscene == null)
            {
                AddReadonly("Status", "(Unbound)");
                AddButtonRow("", "Create a cutscene for this entity...", () => EditSelectedCutscene(),
                    instCap.CanCutscene ? null : instCap.CutsceneBlockedReason);
            }
            else
            {
                AddReadonly("Status", instCutscene.Id + "(" + instCutscene.Mode + (instCutscene.Enabled ? "" : ", disabled") + ")");
                AddReadonly("Size", instCutscene.Steps.Count + " steps");
                AddButtonRow("", "Edit cutscene...", () => EditSelectedCutscene());
                AddButtonRow("", "Unbind", () =>
                {
                    if (_battles == null) return;
                    _battles.RemoveCutscene(instRoom, inst.InstanceID);
                    if (!SaveBattles(false))
                        _statusLeft.Text = "Cutscene unbound in memory, but the editor config was not written (still * unsaved)";
                    RebuildInspector();
                });
            }
            AddSection("Mod dialogue (editable)");
            var instDialogue = _battles?.DialogueForInstance(instRoom, inst.InstanceID);
            if (instDialogue == null)
            {
                AddReadonly("Status", "(Unbound)");
                AddButtonRow("", "Create dialogue-only content for this entity...", () => EditSelectedDialogue(),
                    instCap.CanDialogue ? null : instCap.DialogueBlockedReason);
            }
            else
            {
                AddReadonly("Status", instDialogue.Id + (instDialogue.Enabled ? "" : "(disabled)"));
                AddReadonly("Size", instDialogue.Lines.Count + " lines");
                AddButtonRow("", "Edit dialogue...", () => EditSelectedDialogue());
                AddButtonRow("", "Unbind", () =>
                {
                    if (_battles == null) return;
                    _battles.RemoveDialogue(instRoom, inst.InstanceID);
                    if (!SaveBattles(false))
                        _statusLeft.Text = "Dialogue unbound in memory, but the editor config was not written (still * unsaved)";
                    RebuildInspector();
                });
            }
            var layer = RoomEdit.LayerOf(_doc.Room, inst);
            AddReadonly("Layer", layer == null ? "" : GameData.Name(layer.LayerName));
            AddNumberField("X", inst.X, v => ApplyInstance(inst, () => inst.X = v));
            AddNumberField("Y", inst.Y, v => ApplyInstance(inst, () => inst.Y = v));
            AddFloatField("Scale X", inst.ScaleX, v => ApplyInstance(inst, () => inst.ScaleX = v));
            AddFloatField("Scale Y", inst.ScaleY, v => ApplyInstance(inst, () => inst.ScaleY = v));
            AddFloatField("Rotation", inst.Rotation, v => ApplyInstance(inst, () => inst.Rotation = v));
            AddNumberField("Image frame", inst.ImageIndex, v => ApplyInstance(inst, () => inst.ImageIndex = v));
            AddColorField("Color", inst.Color, v => ApplyInstance(inst, () => inst.Color = v));
            AddSection("Actions");
            var del = new Button { Text = "Delete this instance (Delete)", Height = 28 };
            Theme.StyleButton(del);
            del.Click += (s, e) => DeleteSelection();
            AddSpan(del);
            FitInspectorHeight();
            return;
        }

        var room = _doc.Room;
        AddSection("Room");
        AddReadonly("Name", GameData.Name(room.Name));
        AddNumberField("Width", (int)room.Width, v => ApplyRoomSize(v, null));
        AddNumberField("Height", (int)room.Height, v => ApplyRoomSize(null, v));
        AddColorField("Background color", room.BackgroundColor, v => ApplyRoom(r => r.BackgroundColor = v));
        var cb = new CheckBox { Text = "Draw background color", Checked = room.DrawBackgroundColor, ForeColor = Theme.Text, BackColor = Theme.Bg1, FlatStyle = FlatStyle.Flat };
        cb.CheckedChanged += (s, e) => ApplyRoom(r => r.DrawBackgroundColor = cb.Checked);
        AddSpan(cb);

        var targetLayer = _canvas.TargetLayer ?? room.Layers?.FirstOrDefault();
        if (targetLayer != null)
        {
            AddSection("Target layer");
            AddReadonly("Name", GameData.Name(targetLayer.LayerName));
            AddReadonly("Type", LayerKindText(targetLayer));
            AddNumberField("Depth", targetLayer.LayerDepth, v => ApplyLayerDepth(targetLayer, v));
            AddFloatField("Offset X", targetLayer.XOffset, v => ApplyLayerOffset(targetLayer, v, targetLayer.YOffset));
            AddFloatField("Offset Y", targetLayer.YOffset, v => ApplyLayerOffset(targetLayer, targetLayer.XOffset, v));
            var layerVisible = new CheckBox
            {
                Text = "Layer visible", Checked = targetLayer.IsVisible, ForeColor = Theme.Text,
                BackColor = Theme.Bg1, FlatStyle = FlatStyle.Flat,
            };
            layerVisible.CheckedChanged += (s, e) => ApplyLayerVisible(targetLayer, layerVisible.Checked);
            AddSpan(layerVisible);
            var bg = targetLayer.BackgroundData;
            if (bg != null)
            {
                AddSection("Background layer");
                AddReadonly("Sprite", bg.Sprite == null ? "(none)" : GameData.Name(bg.Sprite.Name));
                AddButtonRow("", "Choose background sprite...", () => PickBackgroundSprite(targetLayer));
                AddBackgroundToggle(targetLayer, "Background visible", bg.Visible, (b, v) => ApplyBackgroundProps(b, visible: v));
                AddBackgroundToggle(targetLayer, "Tile horizontally", bg.TiledHorizontally, (b, v) => ApplyBackgroundProps(b, tiledH: v));
                AddBackgroundToggle(targetLayer, "Tile vertically", bg.TiledVertically, (b, v) => ApplyBackgroundProps(b, tiledV: v));
                AddBackgroundToggle(targetLayer, "Stretch to fill", bg.Stretch, (b, v) => ApplyBackgroundProps(b, stretch: v));
                AddColorField("Background color", bg.Color, v => ApplyBackgroundProps(targetLayer, color: v));
            }
        }

        AddSection("Vanilla room");
        if (_vanilla == null)
        {
            AddReadonly("Status", "(not loaded)");
        }
        else
        {
            int pathLayers = room.Layers?.Count(l => l.LayerType is UndertaleRoom.LayerType.Path or UndertaleRoom.LayerType.Path2) ?? 0;
            int effectLayers = room.Layers?.Count(l => l.LayerType == UndertaleRoom.LayerType.Effect) ?? 0;
            AddReadonly("Vanilla properties", "speed=" + room.Speed + " · persistent=" + (room.Persistent ? "Yes" : "No") + " · flags=" + room.Flags
                + " · views=" + (room.Views?.Count ?? 0) + " · legacy background=" + (room.Backgrounds?.Count ?? 0)
                + " · creation order=" + (room.InstanceCreationOrderIDs?.InstanceIDs?.Count ?? 0)
                + " · path layer=" + pathLayers + " · effect layer=" + effectLayers);
            var roomCode = room.CreationCodeId;
            AddReadonly("Room creation code", roomCode == null ? "(none)" : "Yes (use the button below to decompile and view it)");
            if (roomCode != null)
            {
                var codeRef = roomCode;
                AddButtonRow("", "View / Rewrite Room Creation Code...", () => VanillaCodeDialog.ShowCode(this, "Room creation code — " + _doc.RoomName(),
                    _vanilla.Decompile(codeRef) ?? "(decompiler unavailable)", _battles, codeRef.Name?.Content, null, "Create", _doc.RoomName()));
            }
        }

        AddSection("Stats");
        int instances = RoomEdit.AllInstances(room).Count();
        int tiles = room.Layers?.Sum(l => (l.AssetsData?.LegacyTiles?.Count ?? 0) + NativeTiles.CountNonZero(l)) ?? 0;
        AddReadonly("Instances", instances.ToString());
        AddReadonly("Tiles", tiles.ToString());
        AddReadonly("Layers", (room.Layers?.Count ?? 0).ToString());
        AddHint("Tip: click a dot in the layer list on the left to toggle layer visibility; pick an object in the object list to place it.\nTile select (S): drag a box over tiles, drag to move them, Ctrl+C/V to copy and paste, Delete to remove.");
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
        if (label.Contains("Color", StringComparison.Ordinal))
            return "Colors are entered as #RRGGBB (0xAARRGGBB hex is accepted too). With multiple instances selected, an empty box means \"do not change this field\".";
        if (label.Contains("Rotation", StringComparison.Ordinal))
            return "GameMaker rotation: positive = clockwise (degrees); values outside 0–360 are normalized automatically. Combine with a negative scale for \"mirror, then rotate\".";
        if (label.Contains("Scale", StringComparison.Ordinal))
            return "ScaleX / ScaleY: negative values flip horizontally / vertically (-1 is a mirror), the absolute value is the factor, and 0 is treated as 1.";
        if (label.Contains("Layer", StringComparison.Ordinal))
            return "Moving an instance to another instance layer keeps its InstanceID; the layer depth decides overlap order, and a larger depth draws on top.";
        if (label.Contains("Depth", StringComparison.Ordinal))
            return "LayerDepth: larger values come forward (drawn later, covering others). Background and tile layers are sorted by the same value.";
        if (label.Contains("Visible", StringComparison.Ordinal))
            return "When unchecked the layer is not drawn and takes no part in picking or box-select; the change is saved with data.win and undo restores it.";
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
                return "  ·  vanilla: scan failed";
            }
            _vanillaCache[key] = info;
        }
        int reach = info.Events.SelectMany(e => e.Lines).Count(l => l.Truth != TriTruth.False);
        var all = info.Events.SelectMany(e => e.Lines).ToList();
        int mscCount = all.Count(l => l.MscNo > 0);
        int argCount = all.Count(l => l.RequiresArgs);
        bool truncated = info.Events.Any(e => e.Truncated);
        string inter;
        if (info.InteractionEvent == null) inter = "No Other_10";
        else if (info.InteractionEvent.Inherited) inter = "Interaction " + info.InteractionEvent.Name + "(inherited from " + info.InteractionEvent.OwnerObject + ")";
        else inter = "Interaction " + info.InteractionEvent.Name;
        string inh = info.InheritedDialogueLineCount > 0 ? ", of which inherited " + info.InheritedDialogueLineCount + " lines" : "";
        string extra = (mscCount > 0 ? ", msc " + mscCount + " lines" : "") + (argCount > 0 ? ", with args " + argCount + " lines" : "")
                     + (truncated ? ", truncated" : "");
        string props = " · object: depth " + obj.Depth + " · visible " + (obj.Visible ? "Yes" : "No") + " · solid " + (obj.Solid ? "Yes" : "No")
                     + " · persistent " + (obj.Persistent ? "Yes" : "No") + (obj.ParentId != null ? " · parent " + GameData.Name(obj.ParentId.Name) : "");
        return $"  ·  vanilla: {inter}, {info.DialogueLineCount} dialogue lines ({info.DisplayableLineCount} readable; reachable in the current room / at these coordinates {reach}{inh}{extra}){props}";
    }

    private ObjectRow? SelectedObjectRow()
    {
        int i = _objList.SelectedIndex;
        return i >= 0 && i < _objRows.Count ? _objRows[i] : null;
    }

    /// <summary>Task 23: the object the context menu acts on — the row under the right-click, else the list selection.</summary>
    private ObjectRow? MenuObjectRow() => _objMenuRow ?? SelectedObjectRow();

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
                MerDialog.Show(this, "Failed to scan this object's vanilla events: \n" + ex.Message, "Scan Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            MerDialog.Show(this, "Failed to open the vanilla event viewer: \n" + ex.Message, "View Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            _vanillaCache[key] = new VanillaObjectInfo { ObjectName = GameData.Name(inst.ObjectDefinition.Name), Note = "Scan Failed" };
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
        AddSection("Vanilla interaction");
        if (_vanilla == null)
        {
            AddReadonly("Status", "(not loaded)");
            return;
        }
        var info = GetVanillaInfo(inst);
        if (info == null)
        {
            AddReadonly("Status", "(this instance has no object definition)");
            return;
        }
        var inter = info.InteractionEvent;
        var allLines = info.Events.SelectMany(e => e.Lines).ToList();
        int reachable = allLines.Count(l => l.Truth != TriTruth.False);
        int mscTotal = allLines.Count(l => l.MscNo > 0);
        int argTotal = allLines.Count(l => l.RequiresArgs);
        int unknownTotal = allLines.Count(l => l.Truth == TriTruth.Unknown);
        bool truncated = info.Events.Any(e => e.Truncated);
        string inhNote = info.InheritedDialogueLineCount > 0 ? "; of which inherited " + info.InheritedDialogueLineCount + " lines" : "";

        // ---- One-line card: answers "what is this, will it talk to me, does it fight, can I change it" first ----
        var cap = CapabilityOf(inst);
        var bits = new List<string>();
        // Category names first describe "how it deals with the player" rather than the engine classification (obj_npc_room's parent chain puts it under "collision",
        // even though it clearly says 824 lines — a beginner seeing "collision" is only confused).
        string kind;
        if (cap.CanBattle) kind = "Battle unit";
        else if (info.DialogueLineCount > 0) kind = "Interactive entity (talkable)";
        else
        {
            try { kind = ObjectCategoryInfo.DisplayName(ObjectCategoryRules.Classify(inst.ObjectDefinition)); }
            catch { kind = "Entity"; }
        }
        bits.Add(kind);
        bits.Add(inter == null ? "Does not respond to the interaction key" : HumanText.Event(inter.Name));
        if (info.DialogueLineCount > 0)
            bits.Add("Has dialogue " + info.DialogueLineCount + " lines (readable: " + info.DisplayableLineCount + " lines)");
        else
            bits.Add("No dialogue");
        if (cap.CanBattle) bits.Add("Battle can be added");
        if (cap.CanDialogue) bits.Add("Neutraled dialogue can be added");
        if (cap.CanCutscene) bits.Add("Neutraled cutscene can be added");
        AddHint("What this is:" + string.Join(" · ", bits) + ".");

        string interText = inter == null
            ? "(this object has no Other_10, so pressing the interaction key does nothing)"
            : HumanText.Event(inter.Name)
              + (inter.Inherited ? "(inherited from " + inter.OwnerObject + ")" : "")
              + "  ·  " + inter.Name;
        AddReadonly("How the player triggers it", interText);

        AddButtonRow("Engine concept", _showTech ? "Technical details ▾" : "Technical details ▸", () =>
        {
            _showTech = !_showTech;
            RebuildInspector();
        });

        if (_showTech)
        {
            try { AddReadonly("Engine category", ObjectCategoryInfo.DisplayName(ObjectCategoryRules.Classify(inst.ObjectDefinition))); }
            catch { }
            if (info.ParentChain.Count > 0) AddReadonly("Parent chain", string.Join(" → ", info.ParentChain));
            AddReadonly("Raw engine event name", inter?.Name ?? "(no Other_10)");
            AddReadonly("Text source", _vanilla.LangPath == null
                ? "No lang file found (showing keys only):" + _vanilla.LangStatus
                : "lang: " + _vanilla.LangPath + "(" + _vanilla.LangEntryCount + " entries)");
        }

        AddReadonly("Dialogue lines", info.DialogueLineCount + " lines (readable: " + info.DisplayableLineCount + " lines; runtime text / control codes " + info.RuntimeTextLineCount + " lines; reachable in the current room / at these coordinates " + reachable + " lines" + inhNote + ")"
            + (truncated ? "  ⚠ more than " + VanillaCode.MaxLines + " lines, truncated" : ""));
        if (_showTech)
            AddReadonly("Text stats", "msc legacy text " + mscTotal + " lines · with parameter substitution " + argTotal + " lines · unknown conditions " + unknownTotal + " lines");
        if (!string.IsNullOrEmpty(info.Note)) AddHint(info.Note);
        var previews = allLines
            .Where(l => l.Truth != TriTruth.False && !l.RuntimeText && !string.IsNullOrWhiteSpace(l.DisplayText))
            .Take(3).Select(l => "· " + (l.MscNo > 0 ? "[msc " + l.MscNo + "] " : "") + (l.RequiresArgs ? "[args] " : "") + ShortOneLine(l.DisplayText, 46)).ToList();
        if (previews.Count > 0) AddHint("Dialogue preview under the current conditions (use the button below for all):\n" + string.Join("\n", previews));
        else if (info.DialogueLineCount == 0) AddHint("No dialogue could be parsed: the interaction event may hold only non-text logic, or the text goes through an unrecognized function (see the full decompiled code under \"Vanilla Events...\" below).");
        AddButtonRow3("View Vanilla Dialogue...", () => ShowVanillaViewer(inst, info),
                     "Vanilla Events...", () => ShowVanillaViewer(inst, info),
                     "Creation Code...", () => ShowInstanceCode(inst));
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
            MerDialog.Show(this, "This instance has no object definition.", "Cannot View", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        VanillaObjectInfo info;
        try
        {
            info = _vanilla.ScanObject(inst.ObjectDefinition, _vanilla.RoomIndex(_doc.Room), inst.X, inst.Y);
        }
        catch (Exception ex)
        {
            MerDialog.Show(this, "Failed to parse the vanilla interaction: \n" + ex.Message, "View Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            MerDialog.Show(this, "Failed to open the vanilla event viewer: \n" + ex.Message, "View Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowInstanceCode(UndertaleRoom.GameObject inst)
    {
        if (_vanilla == null) return;
        string objName = GameData.Name(inst.ObjectDefinition?.Name);
        if (inst.CreationCode != null)
        {
            VanillaCodeDialog.ShowCode(this, "Instance creation code — " + objName, _vanilla.Decompile(inst.CreationCode) ?? "(decompiler unavailable)",
                _battles, inst.CreationCode.Name?.Content, objName, "Create", _doc?.RoomName());
            return;
        }
        if (inst.PreCreateCode != null)
        {
            VanillaCodeDialog.ShowCode(this, "Instance pre-creation code — " + objName, _vanilla.Decompile(inst.PreCreateCode) ?? "(decompiler unavailable)",
                _battles, inst.PreCreateCode.Name?.Content, objName, "PreCreate", _doc?.RoomName());
            return;
        }
        if (_doc?.Room?.CreationCodeId != null)
        {
            var rc = _doc.Room.CreationCodeId;
            if (rc != null)
            {
                VanillaCodeDialog.ShowCode(this, "Room creation code — " + _doc.RoomName(), _vanilla.Decompile(rc) ?? "(decompiler unavailable)",
                    _battles, rc.Name?.Content, null, "Create", _doc.RoomName());
                return;
            }
        }
        MerDialog.Show(this, "This instance has no creation code or pre-creation code, and the room has no creation code either.", "Creation code", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            _entityTip.SetToolTip(b, "Unavailable:" + disabledReason);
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
        if (mixed) tb.PlaceholderText = "(multiple values)";
        AddField(label, tb);
        return tb;
    }

    /// <summary>Restores a bulk input box to "untouched" (mixed values → cleared and the placeholder restored).</summary>
    private static void RevertBatchText(TextBox tb, bool uniform, string uniformText)
    {
        if (uniform) { tb.Text = uniformText; return; }
        tb.Text = "";
        tb.PlaceholderText = "(multiple values)";
    }

    private void AddBatchNumberField(string label, Func<UndertaleRoom.GameObject, int> get,
        Action<UndertaleRoom.GameObject, int> set, string messageFormat)
    {
        // Snapshot: the panel may lose focus after the selection changed (rebuild / selection switch); at that point the value must not be written to the new selection.
        var selection = _doc!.Selection.ToList();
        bool uniform = EditorDocument.TryGetUniform(selection, get, out int value);
        string display = value.ToString();
        var tb = AddBatchTextBox(label, uniform ? display : "", !uniform);
        void Commit()
        {
            string text = tb.Text.Trim();
            if (text.Length == 0) { if (uniform) tb.Text = display; return; }   // mixed values + empty box = no commit
            if (!int.TryParse(text, out int v)) { RevertBatchText(tb, uniform, display); return; }
            if (uniform && v == value) return;                                  // no change, no undo entry
            CommitBatchEdit(() => _doc.SetAll(selection, get, set, v), messageFormat,
                () => BulkFieldRefresh.Apply(tb, BulkFieldRefresh.ForInt(v)));
        }
        tb.Leave += (s, e) => Commit();
        // task 20: Enter = commit and stay in this field. The panel is not rebuilt on a bulk commit, so the box is still
        // alive; re-focusing it (and selecting the value) keeps "type, Enter, type again" working without re-clicking.
        tb.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Commit();
            tb.Focus();
            tb.SelectAll();
        };
    }

    private void AddBatchFloatField(string label, Func<UndertaleRoom.GameObject, float> get,
        Action<UndertaleRoom.GameObject, float> set, string messageFormat)
    {
        var selection = _doc!.Selection.ToList();   // snapshot, same rationale as AddBatchNumberField
        bool uniform = EditorDocument.TryGetUniform(selection, get, out float value);
        string display = value.ToString("0.###");
        var tb = AddBatchTextBox(label, uniform ? display : "", !uniform);
        void Commit()
        {
            string text = tb.Text.Trim();
            if (text.Length == 0) { if (uniform) tb.Text = display; return; }
            if (!float.TryParse(text, out float v)) { RevertBatchText(tb, uniform, display); return; }
            if (uniform && Math.Abs(v - value) <= 0.0001f) return;
            CommitBatchEdit(() => _doc.SetAll(selection, get, set, v), messageFormat,
                () => BulkFieldRefresh.Apply(tb, BulkFieldRefresh.ForFloat(v)));
        }
        tb.Leave += (s, e) => Commit();
        tb.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Commit();
            tb.Focus();
            tb.SelectAll();
        };
    }

    /// <summary>Colors are entered as #RRGGBB (without # is also accepted); the alpha channel is always filled with FF — consistent with the color picker for single selection.</summary>
    private void AddBatchColorField(string label, Func<UndertaleRoom.GameObject, uint> get,
        Action<UndertaleRoom.GameObject, uint> set, string messageFormat)
    {
        var selection = _doc!.Selection.ToList();   // snapshot, same rationale as AddBatchNumberField
        bool uniform = EditorDocument.TryGetUniform(selection, get, out uint value);
        string display = $"#{value & 0xFFFFFF:X6}";
        var tb = AddBatchTextBox(label, uniform ? display : "", !uniform);
        void Commit()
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
            CommitBatchEdit(() => _doc.SetAll(selection, get, set, full), messageFormat,
                () => BulkFieldRefresh.Apply(tb, BulkFieldRefresh.ForColor(full)));
        }
        tb.Leave += (s, e) => Commit();
        tb.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Commit();
            tb.Focus();
            tb.SelectAll();
        };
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
            AccessibleName = "Target layer",
        };
        combo.Items.Add("(unchanged)");
        foreach (var l in layers) combo.Items.Add(GameData.Name(l.LayerName));
        combo.SelectedIndex = 0;
        combo.SelectedIndexChanged += (s, e) =>
        {
            int idx = combo.SelectedIndex - 1;
            if (idx < 0 || idx >= layers.Count || _doc?.Room == null) return;
            int n = _doc.MoveSelectionToLayer(layers[idx]);
            if (n == 0)
            {
                _statusLeft.Text = "The selected instances are already on this layer";
                BeginInvoke(new Action(RebuildInspector));
                return;
            }
            _canvas.RefreshRoom();
            UpdateTitle();
            _statusLeft.Text = string.Format(messageFormat, n);
            BeginInvoke(new Action(RebuildInspector));
        };
        AddField("Target layer", combo);
    }

    /// <summary>
    /// Unified commit point for bulk fields: n==0 means all already have that value (no undo, no refresh).
    ///
    /// task 20: a bulk commit writes a single property, so the panel itself does not need rebuilding. Passing
    /// refreshFieldInPlace writes the committed value into the box that was just edited and leaves every other
    /// control alive, so focus, caret, selection and scroll position all survive — that is what makes
    /// "set X, then Y, then a scale" repeatable without re-clicking the fields. Only a commit that changes the
    /// structure of the panel (moving to another layer, where the dropdown has to return to "(unchanged)")
    /// still rebuilds.
    /// </summary>
    private void CommitBatchEdit(Func<int> apply, string messageFormat, Action? refreshFieldInPlace = null)
    {
        if (_doc?.Room == null) return;
        int n;
        if (refreshFieldInPlace == null)
        {
            n = apply();
        }
        else
        {
            // The document fires RoomChanged -> RebuildInspector (and SelectionChanged -> RebuildInspector) inside apply();
            // rebuilding there would dispose the box being edited. Suppress it for this one-property commit and refresh
            // the edited box in place instead (focus / caret / selection / scroll all survive).
            _inspectorRebuildSuppress++;
            try { n = apply(); }
            finally { _inspectorRebuildSuppress--; }
        }
        if (n == 0) return;
        _canvas.RefreshRoom();
        UpdateTitle();
        _statusLeft.Text = string.Format(messageFormat, n);
        if (refreshFieldInPlace != null) { refreshFieldInPlace(); return; }
        BeginInvoke(new Action(RebuildInspector));
    }

    private void ApplyInstance(UndertaleRoom.GameObject inst, Action act)
    {
        if (_doc?.Room == null) return;
        // Task 22: a named entry, so consecutive property edits are distinguishable in "Edit -> Undo ..." (they used to be empty).
        _doc.PushUndo("Edit instance #" + inst.InstanceID);
        act();
        _doc.MarkDirty(_doc.RoomName());
        _doc.InvalidateRender(_doc.RoomName());
        _canvas.RefreshRoom();
        UpdateTitle();
    }

    private void ApplyRoom(Action<UndertaleRoom> act)
    {
        if (_doc?.Room == null) return;
        _doc.PushUndo("Edit room properties");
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
            _statusLeft.Text = "Align / distribute: the instances are already at the target position, nothing moved";
            RebuildInspector();
            return;
        }
        _canvas.RefreshRoom();
        RebuildInspector();
        UpdateTitle();
        _statusLeft.Text = $"{label} {moved} instances";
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
        _doc.PushUndo("Edit tile properties");
        act(_doc.SelectedTile);
        _doc.MarkDirty(_doc.RoomName());
        _canvas.RefreshRoom();
        RebuildTileList();
        UpdateTitle();
        UpdateStatus();
    }

    private static string LayerKindText(UndertaleRoom.Layer layer) => layer.LayerType switch
    {
        UndertaleRoom.LayerType.Instances => "Instances",
        UndertaleRoom.LayerType.Background => "Background",
        UndertaleRoom.LayerType.Assets => "Assets / Tiles",
        UndertaleRoom.LayerType.Tiles => "Tiles (GMS2)",
        UndertaleRoom.LayerType.Path => "Path",
        UndertaleRoom.LayerType.Path2 => "Path2",
        UndertaleRoom.LayerType.Effect => "Effects",
        _ => layer.LayerType.ToString(),
    };

    private void ApplyLayerDepth(UndertaleRoom.Layer layer, int depth)
    {
        if (_doc?.SetLayerDepth(layer, depth) != true) return;
        AfterLayerPropChanged($"Layer depth: {GameData.Name(layer.LayerName)} -> {depth}");
    }

    private void ApplyLayerOffset(UndertaleRoom.Layer layer, float x, float y)
    {
        if (_doc?.SetLayerOffset(layer, x, y) != true) return;
        AfterLayerPropChanged($"Layer offset: {GameData.Name(layer.LayerName)} ({x}, {y})");
    }

    private void ApplyLayerVisible(UndertaleRoom.Layer layer, bool visible)
    {
        if (_doc?.SetLayerVisible(layer, visible) != true) return;
        AfterLayerPropChanged($"{GameData.Name(layer.LayerName)}: {(visible ? "Visible" : "Hidden")}");
    }

    private void ApplyBackgroundProps(UndertaleRoom.Layer layer, bool? visible = null, bool? tiledH = null,
        bool? tiledV = null, bool? stretch = null, uint? color = null)
    {
        if (_doc?.SetBackgroundProps(layer, visible, tiledH, tiledV, stretch, color) != true) return;
        AfterLayerPropChanged($"Background layer properties: {GameData.Name(layer.LayerName)}");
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

    /// <summary>Refresh everything an undo/redo can change: the canvas, the room sizes in the list, layers, inspector, tiles, title.</summary>
    private void RefreshAfterUndoRedo()
    {
        _canvas.RefreshRoom();
        RebuildRoomList();   // Undo may restore the room size/name, so the "320×240" in the left list must come back with it
        RebuildLayers();
        RebuildInspector();
        RebuildTileList();
        UpdateTitle();
    }

    private void DoUndo()
    {
        // Task 22: Ctrl+Z in the middle of a drag must take back that drag and stop it, not the step before it - otherwise the
        // stroke keeps writing pixels that no undo entry covers and the next Ctrl+Z removes an unrelated older command.
        if (_canvas.CancelActiveDrag())
        {
            RefreshAfterUndoRedo();
            UpdateStatus();
            _statusLeft.Text = "Undone";
            return;
        }
        if (_doc?.Undo() == true)
        {
            RefreshAfterUndoRedo();
            _statusLeft.Text = "Undone";
        }
    }

    private void DoRedo()
    {
        // Starting a drag clears the redo stack, so a redo pressed mid-drag could only replay something that no longer applies;
        // cancel the gesture first and stop there.
        if (_canvas.CancelActiveDrag())
        {
            RefreshAfterUndoRedo();
            UpdateStatus();
            _statusLeft.Text = "Redo cancelled: the running drag was rolled back";
            return;
        }
        if (_doc?.Redo() == true)
        {
            RefreshAfterUndoRedo();
            _statusLeft.Text = "Redone";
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
            _statusLeft.Text = removed > 0 ? $"Deleted {removed} tiles" : "No tiles to delete";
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
            _statusLeft.Text = removed > 0 ? $"Deleted {removed} native tiles" : "No native tiles to delete";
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
            _statusLeft.Text = removed > 0 ? "Deleted native tile" : "No tiles to delete";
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
            _statusLeft.Text = removed ? "Deleted sprite instance" : "No sprite instance to delete";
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
            _statusLeft.Text = "Deleted tile";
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
        _statusLeft.Text = n > 0 ? $"Deleted {n} instances" : "No instances to delete";
    }

    private void SelectAllInstances()
    {
        if (_doc?.Room == null) return;
        if (_canvas.Tool == EditorTool.TileSelect)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "The current room has no tile layers"; return; }
            if (NativeTiles.IsNative(layer))
            {
                int nn = _doc.SelectAllNativeTiles(layer);
                _canvas.Invalidate();
                _statusLeft.Text = $"Selected all {nn} native tiles";
                return;
            }
            int n = _doc.SelectAllTiles(layer);
            _canvas.Invalidate();
            _statusLeft.Text = $"Selected all {n} tiles";
            return;
        }
        _doc.SelectMany(RoomEdit.AllInstances(_doc.Room).Select(t => t.Inst), false);
        _statusLeft.Text = $"Selected all {_doc.Selection.Count} instances";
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
            if (layer == null) { _statusLeft.Text = "The current room has no tile layers"; return; }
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
                _statusLeft.Text = $"Inverted, {_doc.NativeSelectionCount} native tiles selected";
                return;
            }
            var keep = _doc.TileSelection.Where(t => !RoomEdit.AllTilesInLayer(layer).Contains(t)).ToList();
            _doc.SetTileSelection(keep, false);
            _canvas.Invalidate();
            _statusLeft.Text = $"Inverted, {_doc.TileSelectionCount} tiles selected";
            return;
        }
        _doc.InvertSelection();
        _statusLeft.Text = $"Inverted, {_doc.Selection.Count} instances selected";
    }

    private void CopySelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeSelectionCount > 0)
        {
            int nn = _doc.CopyNativeSelection();
            _statusLeft.Text = nn > 0 ? $"Copied {nn} native tiles" : "No native tiles selected to copy";
            return;
        }
        if (_doc.TileSelectionCount > 0)
        {
            int tn = _doc.CopyTileSelection();
            _statusLeft.Text = tn > 0 ? $"Copied {tn} tiles" : "No tiles selected to copy";
            return;
        }
        int n = _doc.CopySelection();
        _pasteSerial = 0;
        _statusLeft.Text = n > 0 ? $"Copied {n} instances" : "No instances selected to copy";
    }

    private void CutSelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeSelectionCount > 0)
        {
            int nn = _doc.CutNativeSelection();
            if (nn == 0) { _statusLeft.Text = "No native tiles selected to cut"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"Cut {nn} native tiles";
            return;
        }
        if (_doc.TileSelectionCount > 0)
        {
            int tn = _doc.CutTileSelection();
            if (tn == 0) { _statusLeft.Text = "No tiles selected to cut"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"Cut {tn} tiles";
            return;
        }
        int n = _doc.CutSelection();
        _pasteSerial = 0;
        if (n == 0) { _statusLeft.Text = "No instances selected to cut"; return; }
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        RebuildTileList();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = $"Cut {n} instances";
    }

    private void PasteClipboard()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeClipboardCount > 0)
        {
            var nlayer = TileEditLayer();
            if (nlayer == null || !NativeTiles.IsNative(nlayer))
            {
                _statusLeft.Text = "Native tiles can only be pasted into a native Tiles layer (select a native layer first)";
                return;
            }
            if (!NativeTileEdit.SnapCell(nlayer, _canvas.LastWorld, out var ncell))
            {
                _statusLeft.Text = "Paste failed: the cursor is outside that native layer";
                return;
            }
            int ncx = ncell.X, ncy = ncell.Y;
            int pn = _doc.PasteNativeTiles(nlayer, ncx, ncy);
            if (pn == 0) { _statusLeft.Text = "Paste failed: the native tile clipboard is empty"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"Pasted {pn} native tiles ({ncx}, {ncy})";
            return;
        }
        if (_doc.TileClipboardCount > 0)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "Paste failed: the current room has no tile layers"; return; }
            var cell = _doc.TileClipboardCellSize;
            var anchor = RoomEdit.SnapToTileCell(cell, _canvas.LastWorld);
            var pasted = _doc.PasteTiles(layer, anchor.X, anchor.Y);
            if (pasted.Count == 0) { _statusLeft.Text = "Paste failed: the tile clipboard is empty"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"Pasted {pasted.Count} tiles ({anchor.X}, {anchor.Y})";
            return;
        }
        if (_doc.ClipboardCount == 0) { _statusLeft.Text = "The clipboard is empty (Ctrl+C to copy instances or tiles first)"; return; }
        int step = Math.Max(1, _canvas.GridSize);
        _pasteSerial++;
        var created = _doc.PasteClipboard(step * _pasteSerial, step * _pasteSerial);
        if (created.Count == 0) { _statusLeft.Text = "Paste failed: the current room has no instance layers"; return; }
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = $"Pasted {created.Count} instances (offset {step * _pasteSerial}px)";
    }

    private void DuplicateSelection()
    {
        if (_doc?.Room == null) return;
        if (_doc.NativeSelectionCount > 0)
        {
            var nlayer = _doc.NativeSelection[0].Layer;
            var first = _doc.NativeSelection[0];
            int cn = _doc.CopyNativeSelection();
            if (cn == 0) { _statusLeft.Text = "No native tiles selected to duplicate"; return; }
            int dn = _doc.PasteNativeTiles(nlayer, first.X + 1, first.Y + 1);
            if (dn == 0) { _statusLeft.Text = "Duplicate Failed"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"Duplicated {dn} native tiles";
            return;
        }
        if (_doc.TileSelectionCount > 0)
        {
            var layer = TileEditLayer();
            if (layer == null) { _statusLeft.Text = "The current room has no tile layers"; return; }
            var cell = _doc.TileClipboardCellSize;
            int n = _doc.CopyTileSelection();
            if (n == 0) { _statusLeft.Text = "No tiles selected to duplicate"; return; }
            // Duplicate offset by one tile size (the first tile's size) so the copy does not exactly overlap the original tile.
            var first = _doc.TileSelection[0];
            var dup = _doc.PasteTiles(layer, first.X + (int)MathF.Round(cell.Width), first.Y + (int)MathF.Round(cell.Height));
            if (dup.Count == 0) { _statusLeft.Text = "Duplicate Failed"; return; }
            _canvas.RefreshRoom();
            RebuildLayers();
            RebuildInspector();
            RebuildTileList();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = $"Duplicated {dup.Count} tiles";
            return;
        }
        int step = Math.Max(1, _canvas.GridSize);
        var createdInst = _doc.DuplicateSelection(step, step);
        var created = createdInst;
        if (created.Count == 0) { _statusLeft.Text = "No instances selected to duplicate"; return; }
        _canvas.RefreshRoom();
        RebuildLayers();
        RebuildInspector();
        UpdateTitle();
        UpdateStatus();
        _statusLeft.Text = $"Duplicated {created.Count} instances (offset {step}px)";
    }

    private void Nudge(int dx, int dy)
    {
        if (_doc?.Room == null) return;
        if (_doc.TileSelectionCount > 0)
        {
            _doc.PushUndo("Nudge " + _doc.TileSelectionCount + " tiles");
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
        _doc.PushUndo("Nudge " + _doc.Selection.Count + " instances");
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
        _statusLeft.Text = $"{GameData.Name(layer.LayerName)}: {(layer.IsVisible ? "Visible" : "Hidden")}";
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
            ? $"{GameData.Name(layer.LayerName)}: locked (the layer no longer responds to select / drag / erase / place)"
            : $"{GameData.Name(layer.LayerName)}: unlocked");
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
            _learnAutoTileItem.ToolTipText = "Open a room from a data.win first.";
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
            ? "Infer adjacency rules from the current room's native tile layout: select an area (nothing selected = the whole layer), and only adjacencies whose frequency reaches the threshold are written as constraints." +
              "The learned rules are written into the tileset's rule JSON and only take effect once \"Autotile\" is enabled."
            : nativeLayers == 0
                ? "The current room has no native tile layer (LayerType.Tiles): autotile rules can only be learned from a GMS2 tileset layer." +
                  "Add a layer under \"Room → Layer → New Tile Layer\" and paint some tiles on it first."
                : "The current room's native tile layer is still empty: paint a small patch of tiles (or paste a layout) and come back to learn.";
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
            SetStatusLine("No room open");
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
            SetStatusLine("The current room has no native tile layer, cannot learn autotile rules");
            return;
        }
        var background = main.TilesData?.Background;
        // A room may contain several tilesets: rules are stored per tileset, so learning uses only layers of the same tileset.
        var layers = room.Layers
            .Where(l => NativeTiles.IsNative(l) && ReferenceEquals(l.TilesData!.Background, background))
            .ToList();
        if (layers.Count == 0)
        {
            SetStatusLine("No native tile layer to learn from");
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
        SetStatusLine($"Saved {dlg.SavedRuleCount} autotile rules: {where}",
            $"Rule file: {where}\r\nCheck \"View → Autotile (fill neighboring empty cells by rule after a stroke)\" for it to apply to strokes.");
        UpdateToolStatus();
    }

    /// <summary>View menu "Lock all layers / Unlock all layers": batch locking for the whole room; only affects editor interaction, never changes data.win.</summary>
    private void SetAllLayersLocked(bool locked)
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("No room open");
            return;
        }
        int changed = _doc.SetAllLayersLocked(locked);
        // Locking prunes the selection on those layers (EditorDocument.SetAllLayersLocked → PruneSelectionInLayer),
        // so the list icons, property panel and status bar must all be refreshed.
        _layerList.Invalidate();
        RebuildInspector();
        UpdateSelectionStatus();
        SetStatusLine(locked
            ? $"Locked {changed} layers (the canvas no longer responds to select / drag / erase / place)"
            : changed > 0 ? $"Unlocked {changed} layers" : "No locked layers");
        UpdateStatus();
    }

    /// <summary>Clicking "Show all tile layers / Show all instance layers" in the View menu: all visible → hide all, otherwise show all.</summary>
    private void ToggleLayerGroupVisibility(bool tileLayers)
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("No room open");
            return;
        }
        Func<UndertaleRoom.Layer, bool> predicate = tileLayers ? EditorDocument.IsTileLayer : EditorDocument.IsInstanceLayer;
        var (total, hidden) = EditorDocument.CountLayerVisibility(_doc.Room, predicate);
        if (total == 0)
        {
            SetStatusLine(tileLayers ? "The current room has no tile layers" : "The current room has no instance layers");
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
        SetStatusLine(string.Format("{0}: {1} {2} (of {3})",
            tileLayers ? "Tile layer" : "Instance layer", makeVisible ? "Shown" : "Hidden", changed, total));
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
        SetStatusLine(visible ? $"Shown {changed} layers" : $"Hidden {changed} layers");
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
            _statusSel.Text = $"{multiRooms.Count} rooms selected (bulk delete / export available)";
            _statusSel.ForeColor = Theme.Text;
            return;
        }
        int inst = _doc?.Selection.Count ?? 0;
        int tiles = (_doc?.TileSelectionCount ?? 0) + (_doc?.NativeSelectionCount ?? 0);
        // SelectedTile / SelectedNativeTile are "single-selection pointers" that are not necessarily in the collection at the same time, so add them separately
        // to avoid a cell being visibly highlighted on the canvas while the status bar shows 0.
        if (_doc?.SelectedTile != null && _doc.TileSelectionCount == 0) tiles++;
        if (_doc?.SelectedNativeTile != null && _doc.NativeSelectionCount == 0) tiles++;
        _statusSel.Text = $"{inst} instances / {tiles} tiles selected";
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
        var properties = Theme.Item("Properties...", (s, e) => WithMenuTarget(inst => ShowInstanceProperties(inst)));
        // Vanilla vs Neutraled layering: the first item is always "how this entity is implemented in the vanilla game" (read-only),
        // and only the three below are Neutraled-authored sidecar content (absent from vanilla data), avoiding mistaking mod content for vanilla.
        var vanillaInteraction = Theme.Item("Edit This Entity's Vanilla Interaction (code + dialogue)...", (s, e) => WithMenuTarget(inst => ShowVanillaInteraction(inst)));
        vanillaInteraction.ToolTipText = "Open the vanilla event viewer: the decompiled code of this entity's events in the vanilla game plus all of its dialogue; the code can be edited in place (saved into the mod and applied after deploy).";
        var battle = Theme.Item("Neutraled Extra Battle...", (s, e) => WithMenuTarget(inst => EditInstanceBattle(inst)));
        battle.ToolTipText = "Neutraled sidecar content (not present in the vanilla data): add a custom battle set to this entity. To change the vanilla implementation, use the item above.";
        var dialogue = Theme.Item("Neutraled Extra Dialogue...", (s, e) => WithMenuTarget(inst => EditInstanceDialogue(inst)));
        dialogue.ToolTipText = "Neutraled sidecar content (not present in the vanilla data): add custom dialogue to this entity. To change the vanilla lines, use the item above or \"Edit This Room's Vanilla Dialogue\".";
        var cutscene = Theme.Item("Neutraled Extra Cutscene...", (s, e) => WithMenuTarget(inst => EditInstanceCutscene(inst)));
        cutscene.ToolTipText = "Neutraled sidecar content (not present in the vanilla data): add a custom cutscene to this entity. To change the vanilla cutscene, use the item above.";
        var vanillaTextThis = Theme.Item("Edit This Entity's Vanilla Dialogue (text overrides)...", (s, e) => WithMenuTarget(inst =>
        {
            var objName = inst.ObjectDefinition != null ? GameData.Name(inst.ObjectDefinition.Name) : "";
            EditVanillaDialogue(objName.Length > 0 ? objName : null);
        }));
        vanillaTextThis.ToolTipText = "List only the vanilla dialogue this entity says (filtered by object name, with room coordinates and a \"this room only\" option)."
            + "When localizing, find the NPC on screen, right-click it, and use this item to edit what it says directly.";
        var vanillaText = Theme.Item("Edit This Room's Vanilla Dialogue (text overrides)...", (s, e) => EditVanillaDialogue());
        vanillaText.ToolTipText = "Edit this room's vanilla dialogue text (written to Neutraled's text override table, data.win itself is not changed).";
        // Forced entries live only in the submenu and require confirming a warning after clicking — default paths are always disabled per capability.
        var advanced = Theme.Item("Advanced (ignore ability checks)");
        advanced.ToolTipText = "Force entry: skips the ability checks and writes directly. Normal editing never needs this; a forced write may leave the game unable to read the content.";
        var forceBattle = Theme.Item("Force Add Battle...", (s, e) => WithMenuTarget(inst => ForceEntityEntry(EntityAbility.Battle, inst)));
        forceBattle.ToolTipText = "Ignore the ability checks and force a battle entry onto this entity (a confirmation warning appears after clicking).";
        var forceDialogue = Theme.Item("Force Add Dialogue...", (s, e) => WithMenuTarget(inst => ForceEntityEntry(EntityAbility.Dialogue, inst)));
        forceDialogue.ToolTipText = "Ignore the ability checks and force a dialogue entry onto this entity (a confirmation warning appears after clicking).";
        var forceCutscene = Theme.Item("Force Add Cutscene...", (s, e) => WithMenuTarget(inst => ForceEntityEntry(EntityAbility.Cutscene, inst)));
        forceCutscene.ToolTipText = "Ignore the ability checks and force a cutscene entry onto this entity (a confirmation warning appears after clicking).";
        advanced.DropDownItems.Add(forceBattle);
        advanced.DropDownItems.Add(forceDialogue);
        advanced.DropDownItems.Add(forceCutscene);
        var copy = Theme.Item("Copy", (s, e) => CopySelection());
        var paste = Theme.Item("Paste", (s, e) => PasteClipboard());
        paste.ToolTipText = "Paste the entities from the clipboard into the current room (repeatable, each paste is one undo).";
        var del = Theme.Item("Delete", (s, e) => DeleteSelection());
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
            targetLabel.Text = target != null ? "Target:" + targetName : "(empty area: this room's menu)";
            bool hasSelection = _doc != null && _doc.Selection.Count > 0;
            vanillaText.Enabled = _doc?.Room != null;
            copy.Enabled = hasSelection;
            paste.Enabled = _doc?.Room != null;
            del.Enabled = hasSelection;
            // Copy/delete are always batch actions "on the current selection": the tooltip states the scope,
            // so a right click on empty space is not mistaken for a menu that only affects the right-clicked object.
            var selectionTip = hasSelection
                ? "Applies to the currently selected " + _doc!.Selection.Count + " entities"
                : "No entity is selected.";
            copy.ToolTipText = selectionTip;
            del.ToolTipText = selectionTip;
            advanced.Enabled = target != null;
            forceBattle.Enabled = forceDialogue.Enabled = forceCutscene.Enabled = target != null;
            properties.Enabled = target != null;
            properties.ToolTipText = target != null
                ? "Select " + targetName + ", and show its properties in the property panel on the right"
                : "Unavailable: there is no entity here — right-click directly on an entity.";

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
            _statusLeft.Text = "The right-click target no longer exists (the room changed or the entity was deleted): right-click the entity you want to edit again.";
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
        _statusLeft.Text = "Properties:" + EntityTargetLabel(inst);
    }

    /// <summary>Entity display name in menu titles/tooltips: object name + instance ID.</summary>
    private static string EntityTargetLabel(UndertaleRoom.GameObject inst)
    {
        var objectName = GameData.Name(inst.ObjectDefinition?.Name);
        return (objectName.Length > 0 ? objectName : "(no object)") + " #" + inst.InstanceID;
    }

    /// <summary>Battle/dialogue/cutscene items in the canvas context menu: disabled when there is no right-click target (clicked on empty space) or the capability does not allow it, with a hover reason.</summary>
    private static void ApplyCanvasEntry(ToolStripMenuItem item, EntityAbility ability, EntityCapability? cap,
        bool hasTarget, bool bound, string targetName)
    {
        if (!hasTarget)
        {
            item.Enabled = false;
            item.ToolTipText = "Unavailable: there is no entity here — right-click directly on an entity.";
            return;
        }
        if (cap == null || cap.Allows(ability) || bound)
        {
            item.Enabled = true;
            item.ToolTipText = "Target:" + targetName;
            return;
        }
        item.Enabled = false;
        item.ToolTipText = "Unavailable:" + (cap.BlockedReason(ability) ?? cap.Summary);
    }

    private ContextMenuStrip BuildRoomContextMenu()
    {
        var m = Theme.CreateMenu();
        var newFromCur = Theme.Item("New Room (copy current)...", (s, e) => NewRoomDialog(true));
        newFromCur.ToolTipText = "Create a new room from the current room as a template (contents copied, then rename it).";
        m.Items.Add(newFromCur);
        var newBlank = Theme.Item("New Empty Room...", (s, e) => NewRoomDialog(false));
        newBlank.ToolTipText = "Create an empty room (only basic settings such as size are inherited).";
        m.Items.Add(newBlank);
        var dupRoom = Theme.Item("Copy Current Room", (s, e) => DuplicateRoomQuick());
        dupRoom.ToolTipText = "Copy the whole current room into a new room (canvas, layers and instances included).";
        m.Items.Add(dupRoom);
        m.Items.Add(new ToolStripSeparator());
        var renameRoom = Theme.Item("Rename Room...", (s, e) => RenameRoomDialog());
        renameRoom.ToolTipText = "Change the room's resource name in data.win; after a rename, doors, door chains and code that still point at the old name cannot find this room.";
        m.Items.Add(renameRoom);
        var delRoom = Theme.Item("Delete Room", (s, e) => DeleteRoomAction());
        delRoom.ToolTipText = "Delete this room; other rooms' doorRoom may still point at it, so check the door chain first. Undo can restore it.";
        m.Items.Add(delRoom);
        var restoreOrder = Theme.Item("Restore Room to Flow Order", (s, e) => RestoreRoomOrderAction());
        restoreOrder.ToolTipText = "Restore the flow order from the vanilla RoomOrder (only the ordering moves, room contents are untouched).";
        m.Items.Add(restoreOrder);
        m.Items.Add(new ToolStripSeparator());
        var delBatch = Theme.Item("Delete Selected Rooms...", (s, e) => DeleteRoomAction());
        delBatch.ToolTipText = "With a multi-selection, confirm deleting every selected room at once (at least one is kept); the places in code that reference these rooms are listed first.";
        m.Items.Add(delBatch);
        var exportSel = Theme.Item("Export Selected Room Images...", (s, e) => ExportSelectedRooms());
        exportSel.ToolTipText = "Export each selected room as a clean 1× PNG (no grid / helpers); duplicate names get -2 / -3 appended.";
        m.Items.Add(exportSel);
        var bulk = Theme.Item("Bulk Replace Tiles / Instances...", (s, e) => ShowBulkReplaceDialog());
        bulk.ToolTipText = "One undo in the current room; across the whole chapter a data.win.bak safety backup is written first, rooms are replaced one by one and it cannot be undone.";
        m.Items.Add(bulk);
        return m;
    }

    private ContextMenuStrip BuildLayerContextMenu()
    {
        var m = Theme.CreateMenu();
        // P1-12: the context menu also carries one-line descriptions (Theme.CreateMenu already enables ShowItemToolTips).
        var addInst = Theme.Item("New Instance Layer", (s, e) => AddLayerAction(false));
        addInst.ToolTipText = "Add an instance layer (holds object instances). Newly placed entities go into the \"place target layer\" by default.";
        m.Items.Add(addInst);
        var addTile = Theme.Item("New Tile Layer", (s, e) => AddLayerAction(true));
        addTile.ToolTipText = "Add a native GMS2 tile layer: tiles can be painted directly and it takes part in autotiling.";
        m.Items.Add(addTile);
        m.Items.Add(new ToolStripSeparator());
        var renameLayer = Theme.Item("Rename Layer...", (s, e) => RenameLayerDialog());
        renameLayer.ToolTipText = "Change the layer's name in data.win; flows that reference the old layer name cannot find this layer.";
        m.Items.Add(renameLayer);
        var upLayer = Theme.Item("Move Layer Up", (s, e) => MoveLayerAction(-1));
        upLayer.ToolTipText = "Move the layer up one slot in the layer list and adjust its LayerDepth (the drawing order follows).";
        m.Items.Add(upLayer);
        var downLayer = Theme.Item("Move Layer Down", (s, e) => MoveLayerAction(1));
        downLayer.ToolTipText = "Move the layer down one slot in the layer list and adjust its LayerDepth (the drawing order follows).";
        m.Items.Add(downLayer);
        m.Items.Add(new ToolStripSeparator());
        // P1-1 lock (mutually exclusive wording: the same item switches between "Lock current layer / Unlock current layer").
        var lockItem = Theme.Item("Lock Current Layer", (s, e) =>
        {
            int i = _layerList.SelectedIndex;
            if (i < 0 || i >= _layerRows.Count) return;
            ToggleLayerLocked(_layerRows[i].Layer);
        });
        lockItem.ToolTipText = "Once locked, the canvas no longer responds to select / drag / erase / place on this layer; locking is session state only and is not written to data.win.";
        m.Items.Add(lockItem);
        // P1-2 layer-level bulk show/hide (equivalent to the two by-type switches in the View menu, but applied to all layers).
        var showAll = Theme.Item("Show All Layers", (s, e) => SetAllLayersVisible(true));
        showAll.ToolTipText = "Make every layer in the current room visible.";
        m.Items.Add(showAll);
        var hideAll = Theme.Item("Hide All Layers", (s, e) => SetAllLayersVisible(false));
        hideAll.ToolTipText = "Hide every layer in the current room (affects display and picking only, layer contents are untouched).";
        m.Items.Add(hideAll);
        m.Items.Add(new ToolStripSeparator());
        var delLayer = Theme.Item("Delete Layer", (s, e) => DeleteLayerAction());
        delLayer.ToolTipText = "Delete this layer along with its instances / tiles; a single undo restores it.";
        m.Items.Add(delLayer);
        m.Opening += (s, e) =>
        {
            int i = _layerList.SelectedIndex;
            bool has = i >= 0 && i < _layerRows.Count;
            lockItem.Enabled = has;
            lockItem.Text = has && _doc?.IsLayerLocked(_layerRows[i].Layer) == true ? "Unlock Current Layer" : "Lock Current Layer";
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
            error = "The room name cannot be empty.";
            return false;
        }
        if (!IsValidRoomIdentifier(name))
        {
            error = "Invalid room name: only letters, digits and underscores are allowed, and it cannot start with a digit (GML resource name rules).";
            return false;
        }
        if (RoomNameExists(name, except))
        {
            error = "A room with that name already exists:" + name + ". Please choose another name.";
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
        string? name = PromptDialog.Show(this, withContent ? "New Room" : "New Empty Room",
            withContent ? "New room name (the current room's layers and contents are copied):" : "New room name (only the layer structure is copied, contents are empty):", baseName);
        if (name == null) return;
        if (!ValidateRoomName(name, null, out string error))
        {
            MerDialog.Show(this, error, "Invalid Room Name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        name = name.Trim();
        var room = _doc.NewRoom(name, withContent);
        if (room == null) return;
        _canvas.FitToView();
        _statusLeft.Text = $"Created new{(withContent ? "" : " empty")} room: {_doc.RoomName(room)}";
    }

    private void DuplicateRoomQuick()
    {
        if (_doc?.Room == null) return;
        var room = _doc.DuplicateRoom(null);
        if (room == null) return;
        _canvas.FitToView();
        _statusLeft.Text = $"Room copied → {_doc.RoomName(room)}";
    }

    private void RenameRoomDialog()
    {
        if (_doc?.Room == null) return;
        string old = _doc.RoomName();
        string? name = PromptDialog.Show(this, "Rename Room", "Room name:", old);
        if (name == null) return;
        name = name.Trim();
        if (string.Equals(name, old, StringComparison.Ordinal)) return;
        if (!ValidateRoomName(name, _doc.Room, out string error))
        {
            MerDialog.Show(this, error, "Invalid Room Name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (IsEngineRoom(old) || IsEngineRoom(name))
        {
            var warn = MerDialog.Show(this,
                $"\"{old}\" is an engine-special room (used for chapter init / tests) and vanilla finds it by its fixed name.\nRenaming it may make the vanilla flow miss it and the game may fail to start.\n\nRename it anyway?",
                "Rename Room", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (warn != DialogResult.Yes) return;
        }
        if (!_doc.RenameRoom(name)) return;
        // Room names in battle/dialogue/cutscene/text overrides must be renamed too: otherwise Validate reports "no room <old name> in data.win" and
        // saving looks successful while the mod can never be generated (observed in QA full10 S15).
        int refs = _battles?.File.RenameRoomReferences(old, name) ?? 0;
        string refNote = refs > 0 ? $"; also updated {refs} room-name references in triggers / bindings" : "";
        UpdateStatus();
        _statusLeft.Text = IsBaselineEdit()
            ? $"Room renamed: {old} → {name} (written to the mod's roomPatches.rename on save; the vanilla data.win is untouched; cannot be undone){refNote}"
            : $"Room renamed: {old} → {name} (cannot be undone, Ctrl+Z will not bring it back){refNote}";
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
            MerDialog.Show(this, "At least one room must be kept.", "Delete Room", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string engineWarn = IsEngineRoom(name)
            ? (IsBaselineEdit()
                ? "\n\n⚠ This is an engine-special room (used for chapter init / tests); removing it from the flow order may stop the game from starting."
                : "\n\n⚠ This is an engine-special room (used for chapter init / tests); after deleting it the vanilla flow may not find it and the game may fail to start.")
            : "";

        // P1-6 addition: who references this room + whether there are relative transitions (doorRoom / room_next door chain).
        var scan = EnsureRoomScan();
        var refs = RoomReferences.ReferrersOf(scan.Sites, _doc.Room, 8);
        string refNote = refs.Count > 0
            ? "\n\nRoom references in code (after deleting, these places will point at a room that does not exist): \n" +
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
                MerDialog.Show(this, $"Room \"{name}\" is no longer in the flow order.\n\nUse \"Restore Room to Flow Order\" to put it back.",
                    "Delete Room", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var rb = MerDialog.Show(this,
                $"Remove room \"{name}\" from the flow order?\n\n" +
                "Vanilla room indices are ROOM table slots; physically deleting one shifts every later room index by -1 (room constants in bytecode are not rewritten, so doors silently jump to the wrong room).\n" +
                "So it is only removed from RoomOrder here: the room resource and its index are kept, and room_goto_next door chains skip it.\n\n" +
                "The change is written into the mod's removeFromOrder on save (the vanilla data.win is untouched) and can be reverted with \"Restore Room to Flow Order\"." + engineWarn + refNote + jumpNote + indexNote,
                "Delete Room (remove from flow order)", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (rb != DialogResult.Yes) return;
            if (!_doc.SetRemovedFromOrder(_doc.Room, true)) return;
            UpdateStatus();
            _statusLeft.Text = $"Removed room from the flow order: {name} (written to the mod's removeFromOrder on save; the vanilla data.win is untouched)";
            return;
        }

        var r = MerDialog.Show(this,
            $"Delete room \"{name}\"?\n\nDeleting also removes it from RoomOrder; this operation does not go on the undo stack.\nIt is written back to data.win only after saving." + engineWarn + refNote + jumpNote + indexNote,
            "Delete Room", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) return;
        if (!_doc.DeleteRoom()) return;
        _statusLeft.Text = $"Room deleted: {name}";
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
            MerDialog.Show(this, "At least one room must be kept: select fewer rooms.", "Bulk Delete Rooms", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var names = targets.Select(r => GameData.Name(r.Name)).ToList();
        string nameList = string.Join("\n", names.Take(12).Select(n => "· " + n));
        if (names.Count > 12) nameList += $"\n· ...and {names.Count - 12} more";

        var scan = EnsureRoomScan();
        var refLines = new List<string>();
        foreach (var room in targets)
        {
            var refs = RoomReferences.ReferrersOf(scan.Sites, room, 32);
            if (refs.Count == 0) continue;
            // The same code segment may assign several times (doorRoom = room_x appears twice); dedupe by code name when displaying, then add the occurrence count.
            var codes = refs.Select(s => s.CodeName).Distinct().ToList();
            string more = refs.Count > codes.Count ? $"({refs.Count} in total)" : "";
            refLines.Add($"· {GameData.Name(room.Name)}: {string.Join(", ", codes.Take(4))}" +
                         (codes.Count > 4 ? " etc." : "") + more);
        }
        string refNote = refLines.Count > 0
            ? "\n\nRoom references in code (after deleting, these places will point at a room that does not exist): \n" + string.Join("\n", refLines.Take(10))
            : "\n\nNo room_xxx references were found in these rooms' creation code, object events or scripts.";
        string jumpNote = RelativeJumpNote(scan);
        string indexNote = RoomIndexNote(scan);

        if (IsBaselineEdit())
        {
            var rb = MerDialog.Show(this,
                $"Remove {targets.Count} rooms from the flow order?\n\n{nameList}{refNote}\n\n" +
                "Baseline editing does not physically delete vanilla rooms (room index = ROOM table slot; deleting a middle room shifts every later index by -1)." +
                "They are only removed from RoomOrder here and written into the mod's removeFromOrder on save; the vanilla data.win is untouched." + jumpNote + indexNote,
                "Bulk Delete Rooms (remove from flow order)", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (rb != DialogResult.Yes) return;
            int removed = 0;
            foreach (var room in targets)
                if (_doc.SetRemovedFromOrder(room, true)) removed++;
            RebuildRoomList();
            UpdateStatus();
            _statusLeft.Text = $"Removed {removed} rooms from the flow order (written to removeFromOrder on save; the vanilla data.win is untouched)";
            return;
        }

        var r = MerDialog.Show(this,
            $"Delete {targets.Count} rooms?\n\n{nameList}{refNote}\n\n" +
            $"Deleting also removes them from RoomOrder; at least one room is kept ({keep} would remain).\n" +
            "Bulk deletes do not go on the undo stack and are written back to data.win only after saving." + jumpNote + indexNote,
            "Bulk Delete Rooms", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) return;
        int deleted = _doc.DeleteRooms(targets);
        if (deleted <= 0)
        {
            SetStatusLine("No rooms were deleted (they may all be gone already)");
            return;
        }
        RebuildRoomList();
        UpdateStatus();
        _statusLeft.Text = $"Deleted {deleted} rooms (not on the undo stack; written back to data.win after saving)";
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
            SetStatusLine("Room references:" + _roomRefScan.Summary, _roomRefScan.Summary);
            PushFeedback("Room references:" + _roomRefScan.Summary);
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
        string truncated = scan.BudgetExhausted ? "(the scan hit its limit, there may be more)" : "";
        return $"\n\n⚠ Code has {scan.RelativeJumpTotal} relative jumps (the room_next / room_previous family){truncated}: {sources}." +
               "\nThey jump to the next / previous room in the flow order, so deleting or reordering rooms shifts these door chains as a whole —" +
               "The exact offset cannot be computed statically, so check these doors in game after the change.";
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
            string truncated = scan.BudgetExhausted ? "(the scan hit its limit, there may be more)" : "";
            text += $"\n\n⚠ Code has {scan.DoorIndexReferences} numeric room indices (written like doorRoom = 219 / room_goto(219)){truncated}";
            if (scan.DoorIndexInvalid > 0) text += $", of which {scan.DoorIndexInvalid} are out of range (pointing at a room index that does not exist)";
            text += ".";
            string top = scan.DoorIndexSummary(3);
            if (top.Length > 0) text += "\nMost referenced:" + top + ".";
            text += "\nNumeric indices point at rooms by data.Rooms slot — deleting or reordering middle rooms makes these doors silently jump to another room.";
        }
        if (scan.DeadNamedReferences.Count > 0)
        {
            text += $"\n\nℹ {scan.DeadNamedReferences.Count} more names are referenced by name in code but are missing from data.Rooms ({scan.DeadNamedSummary(3)}).";
            text += "\nThis is how the vanilla data already was (the game reads it as an undefined variable), it was not caused by this edit.";
        }
        return text;
    }

    /// <summary>P1-6 batch export: one clean 1× PNG per selected room (no grid/guides, same as single export), with -2/-3 appended automatically on name clashes.</summary>
    private void ExportSelectedRooms()
    {
        if (_doc == null) { SetStatusLine("No file is open, cannot export"); return; }
        var targets = SelectedRooms();
        if (targets.Count == 0) { SetStatusLine("Select the rooms to export in the room list first"); return; }
        using var dlg = new FolderBrowserDialog
        {
            Description = $"Choose an export folder ({targets.Count} rooms, 1× size PNGs)",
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
                    failures.Add(fileName + ":" + ex.Message);
                }
            }
        }
        finally { Cursor = previous; }
        string msg = $"Exported {ok} room images → {dir}";
        if (failures.Count > 0) msg += $"; {failures.Count} failed";
        SetStatusLine(msg, failures.Count > 0 ? "Failed items: \n" + string.Join("\n", failures.Take(12)) : "Folder: " + dir);
        PushFeedback(msg);
        if (failures.Count > 0)
            MerDialog.Show(this, msg + "\n\n" + string.Join("\n", failures.Take(12)),
                "Bulk Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Reorders data.Rooms by resource name (undoable). Safety net: the status bar / feedback note that room_goto(index) calls are affected.</summary>
    private void SortRoomsByNameAction()
    {
        if (_doc == null) return;
        int changed = _doc.SortRoomsByName();
        if (changed == 0)
        {
            SetStatusLine("The rooms are already sorted by name");
            return;
        }
        RebuildRoomList();
        UpdateStatus();
        var scan = EnsureRoomScan();
        string jumpHint = scan.RelativeJumpTotal > 0
            ? $"{scan.RelativeJumpTotal} other relative jumps ({scan.RelativeJumpSummary(3)}) would be shifted along with it."
            : "";
        string indexHint = scan.DoorIndexReferences > 0
            ? $"{scan.DoorIndexReferences} other numeric room indices (doorRoom = number / room_goto(number)) would point at another room."
            : "";
        string deadHint = scan.DeadNamedReferences.Count > 0
            ? $"\n\nℹ The references also contain {scan.DeadNamedReferences.Count} room names that are not in data.Rooms (the vanilla data already was like this, it is not caused by this change): {scan.DeadNamedSummary(3)}."
            : "";
        string msg = $"Sorted by name: {changed} room positions changed (Ctrl+Z to undo); code that jumps by index or order, like room_goto(index) / room_next, will be affected." + jumpHint + indexHint;
        SetStatusLine(msg, "Only the order in the ROOM table changes, not room contents or names.\n" + RelativeJumpNote(scan).Trim() + deadHint);
        PushFeedback(msg);
    }

    /// <summary>Puts the current room back into flow order (undoes "delete room" in baseline editing).</summary>
    private void RestoreRoomOrderAction()
    {
        if (_doc?.Room == null) return;
        string name = _doc.RoomName();
        if (!_doc.IsRemovedFromOrder(_doc.Room))
        {
            _statusLeft.Text = $"Room \"{name}\" is already in the flow order.";
            return;
        }
        if (!_doc.SetRemovedFromOrder(_doc.Room, false)) return;
        UpdateStatus();
        _statusLeft.Text = $"Room restored to the flow order: {name} (no longer written to removeFromOrder on save)";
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
        _statusLeft.Text = $"Added {(tiles ? "Tiles" : "Instances")} layer: {GameData.Name(layer.LayerName)}";
    }

    private void RenameLayerDialog()
    {
        var layer = TargetLayer;
        if (_doc?.Room == null || layer == null) return;
        string old = GameData.Name(layer.LayerName);
        string? name = PromptDialog.Show(this, "Rename Layer", "Layer name:", old);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!_doc.RenameLayer(layer, name!)) return;
        RebuildLayers();
        _statusLeft.Text = $"Layer renamed: {old} → {name}";
    }

    private void MoveLayerAction(int delta)
    {
        var layer = TargetLayer;
        if (_doc?.Room == null || layer == null) return;
        if (!_doc.MoveLayer(layer, delta))
        {
            _statusLeft.Text = delta < 0 ? "This is already the front-most layer" : "This is already the back-most layer";
            return;
        }
        RebuildLayers();
        _canvas.RefreshRoom();
        _statusLeft.Text = $"Layer \"{GameData.Name(layer.LayerName)}\" moved {(delta < 0 ? "Up" : "Down")}";
    }

    private void DeleteLayerAction()
    {
        var layer = TargetLayer;
        if (_doc?.Room == null || layer == null) return;
        string name = GameData.Name(layer.LayerName);
        int content = NativeTiles.CountContent(layer);
        if (content > 0)
        {
            var r = MerDialog.Show(this,
                $"Layer \"{name}\" still holds {content} objects / tiles; deleting removes its contents too. Delete anyway?",
                "Delete Layer", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
        }
        if (!_doc.RemoveLayer(layer))
        {
            _statusLeft.Text = "At least one layer must be kept";
            return;
        }
        RebuildLayers();
        _canvas.RefreshRoom();
        _statusLeft.Text = $"Layer deleted: {name}";
    }

    /// <summary>Intercepts closing when there are unsaved changes: save / don't save / cancel (matrix MG-143 / MG-144).</summary>
    private void OnEditorFormClosing(object? sender, FormClosingEventArgs e)
    {
        // Task 72: the Studio workspace owns its own tab dirty states and borrows the GameData.
        if (_studio is { IsDisposed: false } && !_studio.ConfirmCloseAll())
        {
            e.Cancel = true;
            return;
        }
        // The code area may hold unsaved scripts (a separate dirty state from data.win's, so both must be asked about separately).
        if (!_codeWorkspace.ConfirmDiscard(this))
        {
            e.Cancel = true;
            return;
        }
        // Task 25: the sidecar config keeps its own dirty state. Save() writes data.win first, so a failed sidecar write
        // used to leave a clean title bar even though the config had not reached disk (closing then dropped it silently).
        bool mapDirty = _doc?.Dirty == true;
        if (!UnsavedWork.Any(mapDirty, _unsaved.ConfigDirty)) return;
        if (e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing) return;
        var r = MerDialog.Show(this,
            UnsavedWork.ClosingPrompt(mapDirty, _unsaved.ConfigDirty),
            "Unsaved Changes", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (r == DialogResult.Cancel)
        {
            e.Cancel = true;
            return;
        }
        if (r == DialogResult.No) return;
        Save(false);
        if (_doc?.Dirty == true || _unsaved.ConfigDirty) e.Cancel = true;
    }

    private void Save(bool saveAs)
    {
        if (_doc == null) return;
        string path = _doc.FilePath;
        if (saveAs)
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Save data.win As",
                Filter = "data.win|*.win|All files|*.*",
                FileName = Path.GetFileName(path),
            };
            try { dlg.InitialDirectory = Path.GetDirectoryName(path); } catch { }
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }

        var root = FindGameRoot(path);
        var targetKind = FileRole.Classify(path, root);
        if (targetKind == FileKind.Baseline && saveAs)
        {
            MerDialog.Show(this,
                "The target is still inside the vanilla baseline folder (backup/) and the write was refused. Choose a location outside backup.",
                FileRole.BaselineBadge, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Every save produces a Neutraled mod: the vanilla baseline data.win is read-only, so map/room changes are diffed into the sidecar's
        // roomPatches / rooms sections and then the mod is generated; other targets are writable intermediates where map changes go straight back into data.win (no diffing, to avoid stacking).
        bool writeData = true;
        if (targetKind == FileKind.Baseline) writeData = false;

        // Task 48: a deploy (or any other writer) can rewrite data.win while this window holds it open; saving then puts the older
        // in-memory copy over the newer file. The role prompt below never fires for that case because the path did not change.
        if (writeData && _openedWin is { } openedWin && VanillaSource.SamePath(openedWin.Path, path)
            && FileStamp.ChangedOnDisk(path, openedWin.Stamp, out var changedOnDisk))
        {
            var overwrite = MerDialog.Show(this,
                "data.win changed on disk after the editor opened it:\n" + path + "\n(" + changedOnDisk + ")\n\n"
                + "Another program (a Neutraled deploy, another editor, a sync client) rewrote the file. Saving now replaces that newer copy with what this window holds in memory.\n\nSave anyway?",
                "File Changed On Disk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (overwrite != DialogResult.Yes) return;
        }
        if (writeData && FileRole.IsLive(targetKind) && !_warnedDeployed)
        {
            var r = MerDialog.Show(this,
                "You are overwriting a Neutraled deploy artifact.\n\nThe next Neutraled deploy rebuilds this file from the vanilla backup + mods, so this change will be overwritten.\n\nSave anyway?",
                "Save into Deploy Artifact", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
            _warnedDeployed = true;
        }
        Cursor = Cursors.WaitCursor;
        _statusLeft.Text = writeData ? "Writing data.win back..." : "Writing editor config back...";
        Application.DoEvents();
        bool dataWritten = false;
        bool configAttempted = false;
        try
        {
            if (writeData)
            {
                var saved = _doc.Save(path, false, root);
                if (!saved.Ok)
                {
                    MerDialog.Show(this, saved.Error ?? "Save refused.", "Save Blocked",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _statusLeft.Text = "Save blocked:" + (saved.Error ?? "");
                    return;
                }
                dataWritten = true;
            }
            // Map/room changes always become roomPatches / rooms diffs written into the sidecar (data.win is only an intermediate).
            var diff = (_doc.Dirty || _lastRoomDiff == null) ? ApplyRoomDiff(false) : _lastRoomDiff;
            // sidecar: the vanilla baseline writes Neutraled/editor/baseline_<leaf>.ntlbattle.json (backup untouched); everything else goes next to data.win.
            string sidecarPath = BattleProject.SidecarForEdit(path, root);
            if (_battles != null)
            {
                configAttempted = true;
                // Task 25: data.win is already written at this point, so a sidecar failure must not look like a clean save.
                // Keep the config dirty (and, for the vanilla baseline, the map dirty as well) and say exactly what happened.
                var side = SafeSaveSidecar(_battles, sidecarPath, root);
                if (!side.Ok)
                {
                    _unsaved.MarkConfigFailed();
                    if (!writeData) _doc.MarkDirty(_doc.RoomName());
                    UpdateTitle();
                    UpdateStatus();
                    MerDialog.Show(this,
                        "data.win was written, but the editor config (battles / dialogue / cutscenes / settings / text overrides) was not:\n"
                        + (side.Error ?? "Write refused")
                        + "\n\nThe window keeps * unsaved; fix the problem and save again.",
                        "Editor Config Not Saved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    SetStatusLine("Editor config not saved: " + (side.Error ?? "Write refused"));
                    return;
                }
            }
            _unsaved.MarkConfigSaved();
            // The vanilla baseline does not write data.win (writeData=false), so EditorDocument.Save never clears Dirty;
            // the room diffs and editor config are already in the sidecar at that point, so clear "* unsaved" explicitly, otherwise users think nothing was saved.
            if (!writeData) _doc.MarkSaved();
            _fileRole = FileRole.Classify(path, root);
            _deployedArtifact = FileRole.IsLive(_fileRole) && FileRole.HasDeploySignature(path);
            _openedWin = FileStamp.Capture(path) is { } savedStamp ? (path, savedStamp) : null;
            string stats = $"{_battles?.File.Battles.Count ?? 0} battles / {_battles?.File.Dialogues.Count ?? 0} dialogue sets / {_battles?.File.Cutscenes.Count ?? 0} cutscenes / {_battles?.File.Settings.Count ?? 0} settings / {_battles?.File.TextOverrides.Count ?? 0} text overrides";
            if (diff != null && diff.ChangeCount > 0) stats += $" / {diff.ChangeCount} map changes ({diff.Patches.Count} rooms)";
            // Absolute paths make the single line overflow and get truncated (QA experience #7) → put only the file name in the main text and the full path in a ToolTip.
            string status = writeData
                ? $"Saved {Path.GetFileName(path)} ({stats})"
                : $"Editor config saved (vanilla data.win untouched; {stats}) · {Path.GetFileName(sidecarPath)}";
            // P0-11: tell the user where the previous version was backed up (after rotation it is .bak.1 and so on, not always a fixed .bak).
            string backupName = _doc.LastBackupPath != null ? Path.GetFileName(_doc.LastBackupPath) : "";
            if (backupName.Length > 0) status += "; previous backup " + backupName;
            string statusFull = (writeData ? "data.win: " + path + "\n" : "") + "sidecar: " + sidecarPath;
            if (_doc.LastBackupPath != null) statusFull += "\nbackup: " + _doc.LastBackupPath;
            if (diff != null && diff.ChangeCount > 0 && _battles != null && _settings.AutoGenerateMod)
                status += "; map changes written to the mod's roomPatches";
            // P1-9: saving and backup rotation go into the feedback queue — the next message (auto mod generation etc.) easily overwrites the status bar.
            PushFeedback(writeData
                ? "Saved " + Path.GetFileName(path) + "(" + stats + ")"
                : "Editor config saved (vanilla data.win untouched)");
            if (backupName.Length > 0)
                PushFeedback("Backup rotated:" + backupName + "(older ones are .bak.1 ... .bak.10)");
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
                    SetStatusLine(status + $"; mod generated: {Path.GetFileName(gen.ModDir.TrimEnd(Path.DirectorySeparatorChar))}",
                        statusFull + "\nmod: " + gen.ModDir);
                }
                // gen == null: AutoGenerateModNow already wrote "config has N errors, mod not generated (see …)" plus an error detail ToolTip, so do not overwrite it
            }
        }
        catch (Exception ex)
        {
            // Task 25: when data.win already landed but the sidecar step threw, the window must keep saying "unsaved"
            // instead of looking clean (that state used to be lost silently on close).
            if (configAttempted) _unsaved.MarkConfigFailed();
            if (configAttempted) { UpdateTitle(); UpdateStatus(); }
            MerDialog.Show(this,
                dataWritten
                    ? "data.win was written, but the editor config failed:\n" + ex.Message + "\n\nThe window keeps * unsaved; save again to retry the config."
                    : "Save failed: \n" + ex.Message,
                dataWritten ? "Editor Config Not Saved" : "Save Failed",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = (dataWritten ? "Editor config not saved: " : "Save failed: ") + ex.Message;
        }
        finally { Cursor = Cursors.Default; }
    }

    private void ShowResourceBrowser()
    {
        if (_doc == null)
        {
            MerDialog.Show(this, "Open a data.win first (File → Open data.win, or File → Open Game Chapter).", "Resource Browser", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // The workbench reports a jump request instead of navigating from inside the modal dialog: the
        // room switch (and the dialogue search it can open) then runs after the browser has closed.
        string? requestedRoom = null;
        string? requestedDialogue = null;
        using var dlg = new ResourceBrowserDialog(_doc.Game,
            room => requestedRoom = room,
            obj => requestedDialogue = obj);
        dlg.ShowDialog(this);
        if (requestedRoom != null) OpenRoomByName(requestedRoom);
        if (requestedDialogue != null) SearchVanillaDialogue(requestedDialogue);
    }

    /// <summary>Task 72 prototype: one workspace window over the current document, not a replacement for the map editor.</summary>
    private void ShowStudioWorkspace()
    {
        if (_doc == null)
        {
            MerDialog.Show(this, "Open a data.win first (File → Open data.win, or File → Open Game Chapter).", "Studio Workspace", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_studio is { IsDisposed: false })
        {
            _studio.Activate();
            return;
        }
        _studio = new StudioWorkspaceForm(_doc.Game, _doc.FilePath, _doc.Project.GameRoot, VanillaCode.GuessChapter(_doc.FilePath));
        _studio.FormClosed += (_, _) => _studio = null;
        _studio.Show(this);
        _statusLeft.Text = "Studio workspace (prototype): borrows the open data.win; the map editor and F8 remain available.";
    }

    private void ShowHelp()
    {
        MerDialog.Show(this,
            "Tools\n  V select / drag instances\n  H pan (also middle-drag or hold Space)\n  B place: pick an object in the object list on the right, then click the canvas\n  X erase: click to delete\n" +
            "  T tile: after picking a tile in \"Tile Brush\" on the right, drag left to paint continuously, drag right to erase continuously, Alt+click to pick\n" +
          "  When a new room / new tile layer has no tiles yet, use \"Choose Tile Source...\" to pick a sprite and box-select a region inside the frame as the brush\n" +
          "  \"Tile Palette...\" slices the whole tileset into a grid of cells: click a cell to set it as the brush (the window is modeless, you can keep painting)\n" +
          "  In the background layer properties, \"Choose Background Sprite...\" replaces the background image\n" +
            "  R rect: drag out a rectangle to fill it; drag with the right button to erase it\n  L line: drag out a line to fill it; drag with the right button to erase it\n" +
            "  C circle: drag the radius out from the center (the larger of the two axes wins) to fill it; right-click erases the same region\n" +
            "  E ellipse: drag out both corners of the bounding box to fill it; right-click erases the same region\n" +
            "  K fill: left-click replaces the connected area of the same tile, right-click erases the whole region (clicking empty space fills the connected empty area)\n\n" +
            "View\n  Wheel zooms around the cursor\n  F fit to window · Ctrl+0 actual size · G grid · F5 re-render\n  F4 resource browser (read-only: rooms / objects / sprites / backgrounds / fonts / sounds / script code / shaders / sequences / timelines / texture pages / paths)\n\n" +
            "Edit\n  Right-click the canvas with the select tool: edit this entity's vanilla interaction (code + dialogue, editable), Neutraled extra battle / dialogue / cutscene, edit this room's vanilla dialogue, copy / paste / delete\n  Drag moves the selected instances · arrow keys nudge 1px (Shift 8px)\n  Box-select: drag out a rectangle on empty space · Shift adds · Ctrl+A select all · Ctrl+I invert\n  Delete removes · Ctrl+C/X/V copy / cut / paste · Ctrl+D duplicate\n  Ctrl+Z undo · Ctrl+Y redo\n" +
            "  S tile select: drag a box over tiles (Shift adds / inverts) · drag the selected tiles to move them · right-click erases a single tile\n     Ctrl+A/C/X/V/D work on tiles too (paste lands at the cursor)\n\n" +
            "File\n  Ctrl+O open · Ctrl+S save (saving auto-generates the mod) · Ctrl+Shift+S save as\n" +
            "  The vanilla baseline (backup/) can be edited directly too: data.win is not changed, dialogue / battles / cutscenes / text overrides are stored in Neutraled/editor/ and a mod is generated\n\n" +
            "Editing vanilla content directly\n  Just open the vanilla data.win (File → Open Game Chapter → Vanilla baseline) to edit it, no copying required first\n" +
            "  Dialogue: Edit menu / Battle menu → Edit This Room's Vanilla Dialogue... (Ctrl+Shift+E, or right-click the canvas) overrides the vanilla text by lang key; the generated mod calls ntl_set_lang_string to apply it after saving\n" +
            "  Battle: select a vanilla entity → Ctrl+B creates / edits a battle (enemies / per-turn barrages / win and loss effects)\n" +
            "  Cutscene: select an entity → Ctrl+Shift+K; steps = wait / move / face / action / dialogue / flag / message / sound / shake / waitinput\n" +
            "  For non-trivial cutscenes, reference code: step types event / script — event runs a vanilla event on the nearest instance of that object, script runs a vanilla script globally\n" +
            "    (the \"Insert vanilla code...\" button in the cutscene dialog toolbar picks straight from the current room's vanilla events)\n\n" +
            "Battle\n  encounter = enter the battle screen; overworld = dodge barrages right on the map\n" +
            "  The barrage type uses the target chapter's vanilla obj_dbulletcontroller template index; across chapters 0 (ring) and 1 (top / bottom edge) are safest\n" +
            "  \"Auto-generate Mod on Save\" is on by default: Ctrl+S refreshes mods/<id>/<author>/<leaf> right away\n" +
            "  Menu Battle → Regenerate Mod Now... / Save Battle Config (sidecar only) / Mods Manifest (mods.json)...\n\n" +
            "Dialogue and Mod settings\n  Select an instance → \"Dialogue\" in the property panel → \"Create dialogue-only content for this entity...\" (or Ctrl+Shift+B): multi-line text + trigger radius / flag + end effects\n" +
            "  Menu Battle → Mod Settings...: items registered into the in-game Neutraled \"Mod Settings\" panel (bool / choice / int)\n" +
            "  Feature bindings: battlesEnabled / overworldEnabled / dialoguesEnabled / cutscenesEnabled / barrageDamagePercent; toggling takes effect immediately (persisted in the save)\n\n" +
            "Room list\n  Sorted by the linear story flow by default: mainline 01..N, side rooms indented after their nearest mainline predecessor, and test / debug / placeholder / legacy rooms grouped at the bottom\n" +
            "  View → Sort Rooms by Story Flow switches back to the original data.win order (remembered in the startup settings); while filtering, the list is flat with no indentation\n\n" +
            "In the list on the left, click a layer dot to show / hide that layer.",
            "Shortcuts and Usage", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
                    _startupNote = target.FromDefault ? "Default startup: " + target.Source : "Startup: " + target.Source;
                    if (_fileRole == FileKind.Baseline)
                        // When started with no arguments / by double-click, still show the user that something really loaded (QA experience #6): include room/object counts and the file name.
                        SetStatusLine($"Vanilla baseline — data.win is read-only; loaded {_roomRows.Count} rooms / {_objects.Count} objects; changes are stored in Neutraled/editor and a mod is generated",
                            "data.win: " + target.Path + "(read-only: saving only writes Neutraled/editor and generates a mod)");
                    else UpdateStatus();
                }
            }
            else
            {
                _statusLeft.Text = "Ready — File → Open data.win (Game Chapter can also be opened from the menu; the default startup chapter is in the File menu)";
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
            // Task 36: while the code view is showing, Ctrl+Z / Ctrl+Y belong to the script. Without this the keys fell through
            // to the map key table whenever the focus sat outside the code workspace (toolbar, room list), and the map was
            // edited silently behind a view the user could not see.
            if (keyData == Keymap.Get(EditorCommand.Undo)) { _codeWorkspace.UndoInEditor(); return true; }
            if (keyData == Keymap.Get(EditorCommand.Redo)) { _codeWorkspace.RedoInEditor(); return true; }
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
                // Task 22: Esc first cancels a running drag (rolling back what it already changed); only an idle Esc clears the selection.
                if (_canvas.CancelActiveDrag())
                {
                    RefreshAfterUndoRedo();
                    UpdateStatus();
                    return true;
                }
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
                _statusLeft.Text = _gridItem.Checked ? "Grid: shown" : "Grid: hidden";
                return true;
            case EditorCommand.ToggleHelpers:
                if (_helperItem == null) return false;
                _helperItem.Checked = !_helperItem.Checked;
                _canvas.ShowHelpers = _helperItem.Checked;
                _canvas.Invalidate();
                UpdateToolStatus();
                _statusLeft.Text = _helperItem.Checked ? "Helpers: shown" : "Helpers: hidden";
                return true;
            // Return keyboard focus to the canvas after zooming: otherwise the focus stays on the menu/panel after Ctrl+= and arrow-key nudging does nothing.
            case EditorCommand.ZoomIn: _canvas.ZoomBy(1.25f); _canvas.Focus(); return true;
            case EditorCommand.ZoomOut: _canvas.ZoomBy(0.8f); _canvas.Focus(); return true;
            case EditorCommand.ZoomActual: _canvas.SetZoom(1f); _canvas.Focus(); return true;
            case EditorCommand.ZoomFit: _canvas.FitToView(); _canvas.Focus(); return true;
            case EditorCommand.ToggleFullscreen: return ToggleFullscreenMode();

            // Arrow-key nudging: step Ctrl 10 / Shift 8 / otherwise 1, semantics unchanged from before (Ctrl is the new coarse adjust).
            case EditorCommand.NudgeLeft: return NudgeKeyboard(-KeyboardNudgeStep(), 0, "Left");
            case EditorCommand.NudgeRight: return NudgeKeyboard(KeyboardNudgeStep(), 0, "Right");
            case EditorCommand.NudgeUp: return NudgeKeyboard(0, -KeyboardNudgeStep(), "Up");
            case EditorCommand.NudgeDown: return NudgeKeyboard(0, KeyboardNudgeStep(), "Down");

            case EditorCommand.TransformWidthDec: return TransformSelection(EditorDocument.SelectionTransform.WidthDec, "Narrowed {0} instances");
            case EditorCommand.TransformWidthInc: return TransformSelection(EditorDocument.SelectionTransform.WidthInc, "Widened {0} instances");
            case EditorCommand.TransformHeightDec: return TransformSelection(EditorDocument.SelectionTransform.HeightDec, "Reduced the height of {0} instances");
            case EditorCommand.TransformHeightInc: return TransformSelection(EditorDocument.SelectionTransform.HeightInc, "Increased the height of {0} instances");
            case EditorCommand.RotateCCW: return TransformSelection(EditorDocument.SelectionTransform.RotateCCW, "Rotated {0} instances 90° counter-clockwise");
            case EditorCommand.RotateCW: return TransformSelection(EditorDocument.SelectionTransform.RotateCW, "Rotated {0} instances 90° clockwise");
            case EditorCommand.FlipH: return TransformSelection(EditorDocument.SelectionTransform.FlipX, "Flipped {0} instances on the X axis (left / right)");
            case EditorCommand.FlipV: return TransformSelection(EditorDocument.SelectionTransform.FlipY, "Flipped {0} instances on the Y axis (up / down)");
            case EditorCommand.SelectSimilar: return SelectSimilarFromSelection();

            // Native tile flip/rotate (Shift+R/V/H): applies to the selected tile cells and does not interfere with entity transforms (bare R/V/H).
            case EditorCommand.RotateTile90: return TransformTileFlags(TileFlags.Op.Rotate90, "Rotated {0} native tiles by 90°");
            case EditorCommand.FlipTileX: return TransformTileFlags(TileFlags.Op.FlipHorizontal, "Flipped {0} native tiles horizontally");
            case EditorCommand.FlipTileY: return TransformTileFlags(TileFlags.Op.FlipVertical, "Flipped {0} native tiles vertically");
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
        _statusLeft.Text = string.Format(messageFormat, n) + (proportional ? "(Shift keeps the aspect ratio)" : "");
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
            _statusLeft.Text = "No native tiles to flip (empty cells are skipped)";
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
        _statusLeft.Text = $"Moved {direction} {n} {(tiles ? "Tiles" : "Entities")} by {distance}px";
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
        var name = template.ObjectDefinition?.Name?.Content is { Length: > 0 } n ? n : "(no object)";
        _statusLeft.Text = $"{_doc.Selection.Count} instances selected ({name} of the same kind)";
        return true;
    }

    /// <summary>Focuses the room filter box (corresponds to Keymap.Find); Ctrl+F previously had no behaviour at all.</summary>
    private bool FocusRoomFilter()
    {
        _roomFilter.Focus();
        _roomFilter.SelectAll();
        _statusLeft.Text = "Room filter box focused: type to filter, Esc clears the selection";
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
            SetStatusLine(exitKey.Length > 0 && exitKey != "Unbound"
                ? $"Entered fullscreen ({exitKey} to exit; window position and size have been recorded)"
                : "Entered fullscreen (exit with \"View → Fullscreen\"; window position and size have been recorded)");
        }
        else
        {
            FormBorderStyle = _preFullscreenBorder;
            WindowState = _preFullscreenState;
            // Write the rectangle back when restoring the normal state: switching Maximized→Normal makes Windows pick a size on its own.
            if (_preFullscreenState == FormWindowState.Normal && _preFullscreenBounds.Width > 0 && _preFullscreenBounds.Height > 0)
                Bounds = _preFullscreenBounds;
            _isFullscreen = false;
            SetStatusLine("Left fullscreen (window position and size restored)");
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
            $"Undo limit set to {value} steps" + (saved ? "" : "(writing the settings file failed; this applies to the current run only)"),
            "Settings file: " + EditorPrefs.FilePath);
    }

    /// <summary>
    /// P1-10 export the current room as PNG (1× native size; layer visibility/grid/guides follow the canvas' current state).
    /// Export failures (disk full / no write permission / illegal path) must be visible to the user: both the status bar and a dialog, never silent.
    /// </summary>
    private void ExportRoomImage()
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("No room is open, cannot export an image");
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
            SetStatusLine("Export failed: the current room does not render to an image");
            MerDialog.Show(this, "Export failed: the current room does not render to an image.", "Export Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        using (bmp)
        {
            try
            {
                bmp.Save(target, ImageFormat.Png);
                SetStatusLine($"Room image exported: {Path.GetFileName(target)} ({bmp.Width}×{bmp.Height})" + (dlg.IncludeGuides ? " · with grid / helpers" : ""),
                    "Image: " + target + "\n size: " + bmp.Width + "×" + bmp.Height);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[export] failed: " + ex.Message);
                SetStatusLine("Room image export failed:" + ex.Message);
                MerDialog.Show(this, "Room image export failed: \n" + ex.Message, "Export Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    // ------------------------------------------------------- P2-7 batch replace

    /// <summary>P2-7: batch replace tiles / instances. Current room = one undo entry; whole chapter = death backup first, then room-by-room replace, not undoable.</summary>
    private void ShowBulkReplaceDialog()
    {
        if (_doc?.Room == null)
        {
            SetStatusLine("Open a room first, then use bulk replace");
            return;
        }
        if (IsBaselineEdit())
        {
            MerDialog.Show(this,
                "The baseline editing session cannot bulk replace: cross-room changes land directly in the vanilla data.win.\n" +
                "Use \"File → Save As\" to a working file first, or open the chapter from the game file instead.",
                "Bulk Replace", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            SetStatusLine("Bulk replace: nothing matched in the current room (cells / instances)");
            return;
        }
        _canvas.RefreshRoom();
        RebuildRoomList();
        UpdateTitle();
        string msg = $"Replaced {changed} spots ({request.Describe()}); Ctrl+Z undoes it.";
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
            SetStatusLine("Bulk replace: nothing matched in the whole chapter (cells / instances)");
            return;
        }
        var confirm = MerDialog.Show(this,
            $"Chapter-wide replace: {count} matches / {roomsWithHits} rooms.\n\n" +
            "The current data.win is first copied into a safety backup (<filename>.bak, older backups rotate), then the in-memory room data is changed room by room.\n" +
            "This operation cannot be undone: the only way back is a manual restore from the backup just made.\n\nContinue?",
            "Chapter-wide Bulk Replace", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;
        string? backup = EditorDocument.ForceBackup(_doc.FilePath);
        if (backup == null)
        {
            MerDialog.Show(this, "The safety backup failed (disk full / no permission / path not writable); the replace was aborted.",
                "Chapter-wide Bulk Replace", MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetStatusLine("Chapter-wide replace aborted: the safety backup failed");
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
                    failure = $"Done with {done} rooms, room {done + 1} failed: {ex.Message}";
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
            SetStatusLine("Chapter-wide replace stopped:" + failure, "Backup: " + backup);
            PushFeedback("Chapter-wide replace stopped:" + failure);
            MerDialog.Show(this, "Chapter-wide replace stopped.\n\n" + failure + "\n\nBackup: " + backup,
                "Bulk Replace Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        string msg = $"Chapter-wide replace done: {totalChanged} matches / {roomsWithHits} rooms (scanned {done} rooms); backup {Path.GetFileName(backup)}";
        SetStatusLine(msg, "Backup: " + backup + "\nChapter-wide replace cannot be undone");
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
            var empty = Theme.Item("(no file has been opened successfully yet)");
            empty.Enabled = false;
            _miRecent.DropDownItems.Add(empty);
            return;
        }
        for (int i = 0; i < _recent.Paths.Count; i++)
        {
            string path = _recent.Paths[i];
            var item = Theme.Item(MenuSafe((i + 1) + ". " + RecentFiles.Describe(path)));
            // P1-12: entry text is compacted (directory middle elided); the full path and "what clicking does" go into the description.
            item.ToolTipText = path + "(deleted files, or files that are not data.win, are dropped from the list automatically, no dialog is shown)";
            string captured = path;
            item.Click += (s, e) => OpenRecent(captured);
            _miRecent.DropDownItems.Add(item);
        }
        _miRecent.DropDownItems.Add(new ToolStripSeparator());
        var clearRecent = Theme.Item("Clear Recent Files", (s, e) => ClearRecentFiles());
        clearRecent.ToolTipText = "Clear the recent-files list (only the list file is deleted, no data.win is affected).";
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
                SetStatusLine("Open cancelled:" + path);
                return;
        }
        if (_recent.Remove(path)) _recent.Save(RecentFiles.FilePath(FindGameRoot()));
        RebuildRecentMenu();
        SetStatusLine("Failed to open a recent file, removed from the list:" + path, "Stale entries: " + path);
    }

    private void ClearRecentFiles()
    {
        if (_recent.Count == 0)
        {
            SetStatusLine("The recent-files list is already empty");
            return;
        }
        _recent.Clear();
        _recent.Save(RecentFiles.FilePath(FindGameRoot()));
        RebuildRecentMenu();
        SetStatusLine("Recent-files list cleared");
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
        if (_doc == null) commonReason = "Open a data.win first.";
        else if (_doc.Selection.Count == 0) commonReason = "Select an entity on the map first.";
        else if (_doc.Selection.Count > 1) commonReason = "Multiple entities are selected: editing battles / dialogue / cutscenes needs exactly one entity.";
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
            menuItem.ToolTipText = enabled ? "" : "Unavailable:" + reason;
            menuItem.AccessibleDescription = enabled ? "" : reason;
        }
        if (button != null)
        {
            button.Enabled = enabled;
            var normal = button.Tag as string ?? "";
            _entityTip.SetToolTip(button, enabled ? normal : "Unavailable:" + reason);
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
                MerDialog.Show(this, "Select exactly one entity on the map first.", "Advanced", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            inst = _doc.Selection[0];
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "This entity is no longer in the current room, cannot edit its " + EntityLabel(ability) + ".";
            return;
        }
        var cap = CapabilityOf(inst);
        var label = EntityLabel(ability);
        if (!cap.Allows(ability))
        {
            var reason = cap.BlockedReason(ability) ?? cap.Summary;
            var answer = MerDialog.Show(this,
                "This entity does not allow adding by default" + label + ": \n\n" + reason +
                "\n\nForce it in anyway? The generated mod may end up with an entity that does not respond / has no interaction.",
                "Advanced: Force Add" + label, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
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
        EntityAbility.Battle => "Battle",
        EntityAbility.Dialogue => "Dialogue",
        _ => "Cutscene",
    };

    private void ShowCapabilityBlocked(EntityCapability cap, EntityAbility ability)
    {
        var label = EntityLabel(ability);
        var reason = cap.BlockedReason(ability) ?? cap.Summary;
        _statusLeft.Text = "Cannot Add" + label + ":" + reason;
        MerDialog.Show(this,
            "This entity is not suitable for adding" + label + ": \n\n" + reason +
            "\n\nTip: right-click the canvas → Advanced (ignore ability checks) can force it in (not recommended).",
            "Cannot Add" + label, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---------------------------------------------------------------- battle binding

    /// <summary>Edits (or creates) the battle bound to the current single selected instance (top bar menu/shortcut entry).</summary>
    private void EditSelectedBattle(bool force = false)
    {
        if (_doc == null) return;
        if (_battles == null)
        {
            MerDialog.Show(this, "The battle config is not loaded yet.", "Battle", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Selection.Count != 1)
        {
            MerDialog.Show(this, "Select an entity (instance) on the map first, then edit its battle.", "Battle",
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
            MerDialog.Show(this, "The battle config is not loaded yet.", "Battle", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "This entity is no longer in the current room, cannot edit its battle.";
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
                if (!SaveBattles(false))
                {
                    _statusLeft.Text = "Battle edited, but the editor config was not written (still * unsaved)";
                    RebuildInspector();
                    return;
                }
                _statusLeft.Text = "Battle saved " + battle.Id;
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

    /// <summary>Task 25: the tolerant sidecar write used by every config entry point. BattleProject.Save throws on I/O failures
    /// (bad directory, locked target, disk full); callers must see that as "not saved" instead of an unhandled exception.</summary>
    internal static SaveResult SafeSaveSidecar(BattleProject battles, string sidecar, string? root)
    {
        try { return battles.Save(sidecar, true, root); }
        catch (Exception ex) { return SaveResult.Refused(sidecar, ex.Message); }
    }

    /// <summary>
    /// Writes the sidecar config. Returns false when it did not reach disk, and leaves the config dirty so the title bar,
    /// the status bar and the closing prompt keep saying "unsaved" (a failed write must never look like a successful one).
    /// </summary>
    private bool SaveBattles(bool notify)
    {
        if (_battles == null || _doc == null) return false;
        var root = FindGameRoot();
        // Vanilla baseline editing data is written to Neutraled/editor/ (backup untouched), so the sidecar is always writable;
        // only data.win itself is really protected (the baseline gate in EditorDocument.Save).
        var sidecar = BattleProject.SidecarForEdit(_doc.FilePath, root);
        var result = SafeSaveSidecar(_battles, sidecar, root);
        if (!result.Ok)
        {
            _unsaved.MarkConfigFailed();
            UpdateTitle();
            UpdateStatus();
            _statusLeft.Text = "Editor config not saved: " + (result.Error ?? "Write refused");
            if (notify)
                MerDialog.Show(this, result.Error ?? "Editor config not saved.", "Save Editor Config",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _unsaved.MarkConfigSaved();
        UpdateTitle();
        UpdateStatus();
        if (notify) SetStatusLine("Editor config saved · " + Path.GetFileName(sidecar), "sidecar: " + sidecar);
        return true;
    }

    /// <summary>Lists all battles; double-click jumps to the bound room and opens the editor.</summary>
    private void ShowBattleList()
    {
        if (_battles == null) return;
        using var dlg = new Form
        {
            Text = "All Battles",
            Size = new Size(560, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Bg0, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
        foreach (var b in _battles.File.Battles)
        {
            var where = string.IsNullOrWhiteSpace(b.Room) ? "Unbound" : b.Room + " #" + b.InstanceId;
            list.Items.Add(b.Id + "  [" + b.Kind + "]  " + where + "  ·  " + b.Turns.Count + " rounds / " + b.Enemies.Count + " enemies");
        }
        dlg.Controls.Add(list);
        var ok = new Button { Text = "Edit", Dock = DockStyle.Bottom, Height = 32 };
        Theme.StyleButton(ok);
        ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var chosen = _battles.File.Battles[list.SelectedIndex];
        if (!string.IsNullOrWhiteSpace(chosen.Room) && !OpenRoomByName(chosen.Room))
            SetStatusLine("This battle is bound to room \"" + chosen.Room + "\", which does not exist in this chapter: stayed in the current room.");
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
            MerDialog.Show(this, "The battle / dialogue config is not loaded yet.", "Dialogue", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Selection.Count != 1)
        {
            MerDialog.Show(this, "Select an entity (instance) on the map first, then edit its dialogue.", "Dialogue",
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
            MerDialog.Show(this, "The battle / dialogue config is not loaded yet.", "Dialogue", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "This entity is no longer in the current room, cannot edit its dialogue.";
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
                if (!SaveBattles(false))
                {
                    _statusLeft.Text = "Dialogue edited, but the editor config was not written (still * unsaved)";
                    RebuildInspector();
                    return;
                }
                _statusLeft.Text = "Dialogue saved " + dialogue.Id;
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
            Text = "All Dialogues",
            Size = new Size(560, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Bg0, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
        foreach (var d in _battles.File.Dialogues)
        {
            var where = string.IsNullOrWhiteSpace(d.Room) ? "Unbound" : d.Room + " #" + d.InstanceId;
            list.Items.Add(d.Id + "  " + (d.Enabled ? "" : "[disabled] ") + where + "  ·  " + d.Lines.Count + " lines");
        }
        dlg.Controls.Add(list);
        var ok = new Button { Text = "Edit", Dock = DockStyle.Bottom, Height = 32 };
        Theme.StyleButton(ok);
        ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var chosen = _battles.File.Dialogues[list.SelectedIndex];
        if (!string.IsNullOrWhiteSpace(chosen.Room) && !OpenRoomByName(chosen.Room))
            SetStatusLine("This dialogue is bound to room \"" + chosen.Room + "\", which does not exist in this chapter: stayed in the current room.");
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
            MerDialog.Show(this, "The battle / dialogue / cutscene config is not loaded yet.", "Cutscene", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Selection.Count != 1)
        {
            MerDialog.Show(this, "Select an entity (instance) on the map first, then edit its cutscene.", "Cutscene",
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
            MerDialog.Show(this, "The battle / dialogue / cutscene config is not loaded yet.", "Cutscene", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!IsInCurrentRoom(inst))
        {
            _statusLeft.Text = "This entity is no longer in the current room, cannot edit its cutscene.";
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
                if (!SaveBattles(false))
                {
                    _statusLeft.Text = "Cutscene edited, but the editor config was not written (still * unsaved)";
                    RebuildInspector();
                    return;
                }
                _statusLeft.Text = "Cutscene saved " + cutscene.Id + "(" + cutscene.Steps.Count + " steps)";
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
            Text = "All Cutscenes",
            Size = new Size(620, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.Bg0,
            ForeColor = Theme.Text,
            Font = Theme.UI(9f),
        };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Bg0, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
        foreach (var c in _battles.File.Cutscenes)
        {
            var where = string.IsNullOrWhiteSpace(c.Room) ? "Unbound" : c.Room + " #" + c.InstanceId;
            list.Items.Add(c.Id + "  " + (c.Enabled ? "" : "[disabled] ") + "[" + c.Mode + "] " + where + "  ·  " + c.Steps.Count + " steps");
        }
        dlg.Controls.Add(list);
        var ok = new Button { Text = "Edit", Dock = DockStyle.Bottom, Height = 32 };
        Theme.StyleButton(ok);
        ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; };
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var chosen = _battles.File.Cutscenes[list.SelectedIndex];
        if (!string.IsNullOrWhiteSpace(chosen.Room) && !OpenRoomByName(chosen.Room))
            SetStatusLine("This cutscene is bound to room \"" + chosen.Room + "\", which does not exist in this chapter: stayed in the current room.");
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
            MerDialog.Show(this, "The battle / dialogue config is not loaded yet.", "Mod Settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new SettingsEditDialog(_battles.File.Settings);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _battles.File.Settings = dlg.Result;
        _battles.Normalize();
        if (!SaveBattles(false))
        {
            _statusLeft.Text = "Mod settings edited, but the editor config was not written (still * unsaved)";
            RebuildInspector();
            return;
        }
        _statusLeft.Text = "Saved " + _battles.File.Settings.Count + " mod settings items" +
            (_battles.File.Settings.Any(s => s.Feature != "none")
                ? ", toggling affects battles / dialogue / barrage damage immediately"
                : "");
        RebuildInspector();
    }

    /// <summary>Packs the current content into a .ntlmod (Neutraled's mod installer = a zip of the deploy leaf directory, dropped into mods/ or installed via --mod-install).</summary>
    private void ExportNtlmod()
    {
        if (_doc == null || _battles == null)
        {
            MerDialog.Show(this, "Open a data.win first.", "Export .ntlmod", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var gen = AutoGenerateModNow(false);
        if (gen == null)
        {
            // The most common cause of generation failure is a config validation error (for example a renamed room whose triggers still point at the old name) —
            // so do not just say "no content", otherwise users cannot see the real reason (observed in QA full10 S15.24).
            if (!string.IsNullOrEmpty(_lastGenerateError))
                MerDialog.Show(this, "Export failed: \n\n" + _lastGenerateError, "Export .ntlmod",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
                MerDialog.Show(this, "Nothing to export yet (battles / dialogue / cutscenes / text overrides / map changes are all empty).", "Export .ntlmod",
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
            string text = "Mod package exported: \n" + dst + "\n\nInstall: drop the .ntlmod into Neutraled/mods/, or use ntl-gui.exe --mod-install.";
            // Post "exported" to the status bar first: an install prompt follows, and scripts/users may read the status bar first (stuck here in QA full10 S14.3).
            SetStatusLine($"Exported .ntlmod: {Path.GetFileName(dst)} ({kb} KB)",
            "Mod package: " + dst + "\nInstall: drop the .ntlmod into Neutraled/mods/, or use ntl-gui.exe --mod-install");
            var install = MerDialog.Show(this, text + "\n\nInstall into Neutraled/mods/ as well? (this replaces an older install with the same id)",
                "Export .ntlmod", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (install == DialogResult.Yes)
            {
                var res = NtlmodInstaller.Install(GameRoot(), dst, leaf);
                SetStatusLine(res.Ok ? "Exported and installed .ntlmod:" + Path.GetFileName(dst) : "Exported .ntlmod (install failed:" + res.Message + ")",
                    res.Ok ? "Install location: " + res.Target : "Install failed: " + res.Message);
                MerDialog.Show(this, res.Message, "Install .ntlmod",
                    MessageBoxButtons.OK, res.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                return;
            }
            MerDialog.Show(this, text, "Export .ntlmod", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MerDialog.Show(this, "Export failed: \n" + ex.Message, "Export .ntlmod", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "Exporting .ntlmod failed:" + ex.Message;
        }
    }

    /// <summary>Picks a .ntlmod and installs it into Neutraled/mods/ (the editor performs the install itself, without relying on the command line).</summary>
    private void InstallNtlmodFromFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Install .ntlmod",
            Filter = "Neutraled mod package (*.ntlmod)|*.ntlmod|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var res = NtlmodInstaller.Install(GameRoot(), dlg.FileName);
        MerDialog.Show(this, res.Message, "Install .ntlmod",
            MessageBoxButtons.OK, res.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        SetStatusLine(res.Ok ? "Installed .ntlmod:" + Path.GetFileName(dlg.FileName) : "Install failed:" + res.Message,
            res.Ok ? "Install location: " + res.Target : "Install failed: " + res.Message);
    }

    /// <summary>Generates the config into a deployable Neutraled mod (under the mods/ directory); also called automatically when the document is saved.</summary>
    private void GenerateBattleMod()
    {
        if (_battles == null)
        {
            MerDialog.Show(this, "The editor config is not loaded yet.", "Generate Mod", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!HasAnyContent(_battles))
        {
            MerDialog.Show(this, "There are no battles, dialogue, cutscenes or text overrides yet. Select an entity on the map and create one, or use \"Edit This Room's Vanilla Dialogue...\".", "Generate Mod",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var leaf = PromptLeaf(_battles.File.Mod.Leaf);
        if (leaf == null) return; // Generation cancelled
        _battles.File.Mod.Leaf = leaf;
        try
        {
            if (!SaveBattles(false))
            {
                MerDialog.Show(this, "The editor config could not be written, so the mod was not generated.", "Generate Mod",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var r = AutoGenerateModNow(true);
            if (r != null) _statusLeft.Text = "Mod generated " + r.ModDir;
        }
        catch (Exception ex)
        {
            MerDialog.Show(this, "Generation failed:" + ex.Message, "Generate Mod", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLeft.Text = "Generation failed:" + ex.Message;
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
                _startupNote = "The sidecar holds map diffs, but this target writes changes straight back into data.win on save (map changes only go into the mod when editing vanilla data)";
            return;
        }
        if (_battles.File.RoomPatches.Count == 0 && _battles.File.NewRooms.Count == 0) return;
        try
        {
            var applied = RoomPatchApply.Apply(_doc.Game.Data, _battles.File.RoomPatches, _battles.File.NewRooms);
            if (applied.RoomsPatched > 0 || applied.RoomsAdded > 0)
                _startupNote = $"Applied {applied.Describe()}";
            if (applied.Warnings.Count > 0)
                _startupNote = $"Applying the map changes produced {applied.Warnings.Count} warnings ({applied.Warnings[0]})";
        }
        catch (Exception ex)
        {
            _startupNote = "Applying the map changes failed:" + ex.Message;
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
            if (notify) _statusLeft.Text += "; there is no room diff baseline, so map changes will not go into the mod";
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
                    ? $"Room diff: {diff.Patches.Count} rooms / {diff.ChangeCount} changes / {diff.NewRooms.Count} new rooms"
                    : "Room diff: no map changes";
                if (diff.Warnings.Count > 0) _statusLeft.Text += $"; {diff.Warnings.Count} warnings";
            }
            return diff;
        }
        catch (Exception ex)
        {
            _statusLeft.Text += "; computing the room diff failed:" + ex.Message;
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
            _lastGenerateError = "There are no battles / dialogue / cutscenes / text overrides / map changes yet.";
            if (notify)
                MerDialog.Show(this, "There is no battle, dialogue, cutscene or text override config yet.", "Generate Mod",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            else _statusLeft.Text += "; nothing to generate, skipped";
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
            _lastGenerateError = "The config has " + errors.Count + " errors, mod not generated: \n\n" + detail;
            if (notify)
                MerDialog.Show(this, "The config has errors, fix them first: \n\n" + detail, "Generate Mod",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
            {
                // Error details do not fit into the one-line status bar (they get truncated) → the main text points the way and the details go into a ToolTip (QA experience #3).
                _statusLeft.Text += "; the config has " + errors.Count + " errors, mod not generated (see Battle → Regenerate Mod Now...; hover for details)";
                _statusTip.SetToolTip(_statusLeft, "Config error: \n" + detail);
            }
            return null;
        }
        var r = BattleGenerator.Generate(_battles, Path.Combine(GameRoot(), "Neutraled", "mods"), _doc.Game);
        if (notify)
        {
            var warns = issues.Where(i => !i.IsError).ToList();
            var msg = "Mod generated: \n" + r.ModDir + "\n\nGML " + r.GmlFiles + " / object events " + r.ObjectFiles + " / data " + r.DataFiles + ""
                + "\nBattles: " + _battles.File.Battles.Count + " / Dialogue: " + _battles.File.Dialogues.Count + " / Cutscenes: "
                + _battles.File.Cutscenes.Count + " / Settings: " + _battles.File.Settings.Count + " / Text overrides: "
                + _battles.File.TextOverrides.Count + " / Map changes: " + (_lastRoomDiff?.ChangeCount ?? 0) + " ("
                + _battles.File.RoomPatches.Count + " rooms / " + _battles.File.NewRooms.Count + " new)";
            if (warns.Count > 0) msg += "\n\nWarning: \n" + string.Join("\n", warns.Select(i => "· " + i.Message));
            MerDialog.Show(this, msg, "Generate Mod", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            MerDialog.Show(this, "The editor config or the vanilla scanner is not loaded yet.", "Vanilla Dialogue", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_doc.Room == null)
        {
            MerDialog.Show(this, "Open a room on the left first.", "Vanilla Dialogue", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new VanillaDialogueEditDialog(_vanilla, _doc.Room, _battles, focus, extraObjects, LocateInstanceOnCanvas,
            _doc.Game, VanillaCode.GuessChapter(_doc.FilePath));
        var dlgResult = dlg.ShowDialog(this);
        // The close prompt can save the overrides even though the button that was pressed was Cancel, so that path has
        // to refresh the main window too (otherwise a saved pass looked like "nothing happened").
        if (dlgResult != DialogResult.OK && !dlg.SavedOnClose) return;
        _battles.Normalize();
        if (!SaveBattles(false))
        {
            _statusLeft.Text = "Dialogue overrides edited, but the editor config was not written (still * unsaved)";
            RebuildInspector();
            return;
        }
        string room = _doc.RoomName();
        int mine = _battles.File.TextOverrides.Count(t => t.Room == room);
        _statusLeft.Text = $"Vanilla dialogue text overrides saved ({mine} in this room / {_battles.File.TextOverrides.Count} in total)";
        if (_settings.AutoGenerateMod)
        {
            var gen = AutoGenerateModNow(false);
            if (gen != null) _statusLeft.Text += ModStatusSuffix(gen);
        }
        RebuildInspector();
    }

    /// <summary>
    /// Task 23: lists the rooms that place this object (read-only) and jumps to the row the user picks.
    /// A chapter can have hundreds of rooms, so "which room uses obj_x?" used to mean opening rooms one by one.
    /// </summary>
    private void ShowObjectUsage(ObjectRow row)
    {
        if (_doc?.Game == null) return;
        var uses = ObjectUsage.Scan(_doc.Game.Rooms, row.Name);
        if (uses.Count == 0)
        {
            SetStatusLine(string.Format("{0} is not placed in any room of this chapter", row.Name));
            return;
        }
        using var dlg = new ObjectUsageDialog(row.Name, uses);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Chosen == null) return;
        JumpToObjectUse(row.Name, dlg.Chosen);
    }

    /// <summary>Opens the room a <see cref="ObjectUse"/> points at and selects the instance closest to the recorded coordinates.</summary>
    private void JumpToObjectUse(string objName, ObjectUse use)
    {
        if (_doc == null) return;
        var room = _doc.Game.Rooms.FirstOrDefault(r =>
            string.Equals(GameData.Name(r.Name), use.RoomName, StringComparison.OrdinalIgnoreCase));
        if (room == null)
        {
            SetStatusLine("Room not found: " + use.RoomName);
            return;
        }
        if (!ReferenceEquals(room, _doc.Room))
        {
            _doc.OpenRoom(room);
            _canvas.FitToView();
            RebuildRoomList();
            RebuildLayers();
            RebuildObjectList();
            RebuildTileList();
            UpdateTitle();
        }
        // LocateInstanceOnCanvas picks the instance nearest to (X, Y) in the *current* room and scrolls it into view.
        LocateInstanceOnCanvas(objName, use.X, use.Y);
        UpdateStatus();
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
        _statusLeft.Text = string.Format("Located: {0} ({1}, {2})", objName, best.X.ToString("0"), best.Y.ToString("0"));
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
            MerDialog.Show(this, "Open a data.win first (vanilla baseline or an edit target both work) to view the script.", "View Dialogue Flow by Script",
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
            MerDialog.Show(this,
                "No readable dialogue flow could be parsed from this room's object events.\n(no c_speaker / c_msgsetloc / global.msg[i] = stringsetloc commands)",
                "View Dialogue Flow by Script", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new StoryScriptDialog(events, faces, _doc.Game,
            (card, se) => EditVanillaDialogue(se.ObjectName));
        dlg.ShowDialog(this);
    }

    /// <summary>Reverse-lookup by dialogue line: maps "a sentence in the game" back to object/event/line → room instance → dialogue editor.</summary>
    private void SearchVanillaDialogue(string? initialKeyword = null)
    {
        if (_doc == null || _vanilla == null)
        {
            MerDialog.Show(this, "Open a data.win first (vanilla baseline or an edit target both work) to search dialogue.", "Search Entities by Dialogue Line",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int current = VanillaCode.GuessChapter(_doc.FilePath);
        var langs = LoadChapterLangMaps(current);
        if (langs.Count == 0)
        {
            MerDialog.Show(this, "No chapter's lang table was found (<game root>/chapterN_windows/lang/lang_zh.json or lang_en.json).\n\n"
                + "The vanilla dialogue text lives there; without it you only see the lang key.", "Search Entities by Dialogue Line",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        bool spawnIndexed = current > 0 && SpawnIndex.HasData(current);
        DLog("search: chapter=" + current + " spawnIndexed=" + spawnIndexed + " langs=" + langs.Count);
        using var dlg = new DialogueSearchDialog(langs, current, CountRoomsWithObject,
            spawnIndexed ? o => SpawnIndex.CreatorsOf(current, o) : null, spawnIndexed, initialKeyword);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Selected == null) return;
        var hit = dlg.Selected;
        if (hit.Chapter != current)
        {
            MerDialog.Show(this, "This line belongs to chapter" + hit.Chapter + ": \n\n"
                + hit.Owner + " · " + hit.Event + " line " + hit.Line + "\n" + hit.Text.Replace("\n", " ") + "\n\n"
                + "The open file is chapter" + current + ", switch to that chapter with \"File → Open Game Chapter\" and search again.",
                "Search Entities by Dialogue Line", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // Locate: first find the room of the static instance; if there is none, walk up the runtime creation chain (object → creator → creator's room).
        var spot = LocateOwnerChain(hit.Owner);
        var ownerObj = FindObjectByName(hit.Owner);
        if (spot == null)
        {
            MerDialog.Show(this, "The source was found, but no room in the current chapter places an instance of " + hit.Owner
                + ", and its runtime creation site was not indexed either: \n\n"
                + hit.Event + " line " + hit.Line + "\n" + VanillaText.OneLine(hit.Text) + "\n\n"
                + (ownerObj == null ? "This object cannot be found in the current data.win either." :
                    "You can still open this object's vanilla code and dialogue directly (independent of any room instance)."),
                "Search Entities by Dialogue Line", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (ownerObj != null) ShowVanillaObject(ownerObj);
            return;
        }
        var (roomName, _, via, condition) = spot.Value;
        DLog("hit=" + hit.Owner + " room=" + roomName + " via=" + (via ?? "-") + " cond=" + (condition ?? "-"));
        bool jumped = OpenRoomByName(roomName);
        // Dynamic entities outside the room: also put "it" into the dialogue list, otherwise this line is not visible from the current room.
        var extras = via == null || ownerObj == null ? null : new[] { ownerObj };
        if (via != null)
        {
            _statusLeft.Text = "\"" + VanillaText.OneLine(hit.Text) + "\" comes from " + hit.Owner + "(" + hit.Event + " line "
                + hit.Line + ", by " + via + (string.IsNullOrEmpty(condition) ? "" : " in \"" + condition + "\"")
                + (jumped
                    ? " created at runtime → jumped to " + roomName + " and merged this entity's dialogue into the list"
                    : " created at runtime, but the room \"" + roomName + "\" is not in this chapter's room table → stayed in the current room; this entity's dialogue is still merged into the list");
        }
        else if (!jumped)
        {
            SetStatusLine("The room \"" + roomName + "\" could not be opened (it is not in this chapter's room table): stayed in the current room.");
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
            DLog("locate[" + depth + "] no index: chapter=" + chapter);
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
            MerDialog.Show(this, "Failed to parse the vanilla interaction: \n" + ex.Message, "View Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        try
        {
            using var dlg = new VanillaCodeDialog(this, _vanilla, obj, _vanilla.RoomIndex(_doc.Room), float.NaN, float.NaN, info, null, null, _battles, _doc.RoomName());
            dlg.ShowDialog(this);
        }
        catch (Exception ex)
        {
            MerDialog.Show(this, "Failed to open the vanilla event viewer: \n" + ex.Message, "View Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            ? "Room list: sorted by story flow (side rooms indented after the mainline, special / test / legacy rooms at the bottom)"
            : "Room list: original data.win order";
    }

    private void ToggleAutoGenerate()
    {
        _settings.AutoGenerateMod = !_settings.AutoGenerateMod;
        if (_autoGenItem != null) _autoGenItem.Checked = _settings.AutoGenerateMod;
        try { _settings.Save(); } catch { }
        _statusLeft.Text = _settings.AutoGenerateMod
            ? "Auto-generate Mod on Save: on (saving the document refreshes the Neutraled mod)"
            : "Auto-generate Mod on Save: off (use Battle → Regenerate Mod Now...)";
    }

    /// <summary>Picks the deploy leaf before generation (root / chapter1..5); returns null on cancel.</summary>
    private string? PromptLeaf(string current)
    {
        using var dlg = new Form
        {
            Text = "Generate battle mod — choose a deploy leaf",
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
            Text = "The leaf name decides which artifact this mod goes into (mods/<id>/<author>/<leaf>/).\nThe barrage type must match that chapter.",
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
        var ok = new Button { Text = "Generate", DialogResult = DialogResult.OK, Left = 152, Top = 92, Width = 90, Height = 28 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 248, Top = 92, Width = 90, Height = 28 };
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
    /// Jumps to the room with the given name (case-insensitive) and returns whether that room really opened.
    /// The search runs over the full room table, not just the filtered rows: when the filter hides the target, the filter is cleared
    /// first instead of the jump failing. A missing room returns false and opens nothing (never falls back to another room).
    /// </summary>
    private bool OpenRoomByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || _doc == null) return false;
        var jump = RoomListNav.ResolveJump(_doc.Game.Rooms, name, room => RoomRowIndexOf(room) >= 0);
        if (jump.Kind == RoomJumpKind.NotFound)
        {
            DLog("OpenRoomByName: room not found: " + name);
            return false;
        }
        if (jump.Kind == RoomJumpKind.HiddenByFilter)
        {
            // The filter hides the target row: clear it (the rebuild re-selects the open room), then look the target row up again.
            _roomFilter.Text = string.Empty;
            DLog("OpenRoomByName: cleared the room filter to reach hidden room " + name);
        }
        int idx = RoomRowIndexOf(jump.Room);
        if (idx < 0)
        {
            DLog("OpenRoomByName: row missing after rebuild: " + name);
            return false;
        }
        // OpenRoomAt moves the selection without triggering SelectedIndexChanged, so multi-selection leftovers cannot swallow the jump.
        bool opened = OpenRoomAt(idx);
        DLog("OpenRoomByName " + (opened ? "ok: " : "failed: ") + name + " -> " + _doc.RoomName());
        return opened;
    }

    /// <summary>Row index of the given room in the current (possibly filtered) list; -1 when the filter hides it.</summary>
    private int RoomRowIndexOf(UndertaleRoom? room)
        => room == null ? -1 : _roomRows.FindIndex(r => !r.IsHeader && ReferenceEquals(r.Room, room));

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
            _studio?.Dispose();
            _studio = null;
            _doc?.Dispose();
            DropObjectThumbs();
        }
        base.Dispose(disposing);
    }
}
