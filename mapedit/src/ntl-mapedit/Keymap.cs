using System.Text.Json;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Bindable editor actions (P0-5). The enum is the single source of truth for the "keymap":
/// the settings dialog lists rows from it, <see cref="Keymap"/> stores default bindings from it, and <see cref="EditorForm"/> dispatches from it.
/// </summary>
public enum EditorCommand
{
    // --- Tools (digits 1..9 / 0 / \ are the primary bindings; the old letter keys are kept as compatible secondary bindings) ---
    ToolSelect,
    ToolPan,
    ToolPlace,
    ToolErase,
    ToolTile,
    ToolTileRect,
    ToolTileLine,
    ToolTileCircle,
    ToolTileEllipse,
    ToolTileFill,
    ToolTileSelect,

    // --- Edit/File (one to one with the existing menus and ProcessCmdKey) ---
    SelectAll,
    InvertSelection,
    ClearSelection,
    Delete,
    Copy,
    Cut,
    Paste,
    Duplicate,
    Undo,
    Redo,
    Save,
    SaveAs,
    Open,
    Find,
    /// <summary>Looks up entities by their lines (global dialogue search).</summary>
    DialogueSearch,
    /// <summary>Views the dialogue flow by script (expands one cutscene's command stream into cards for reading across objects).</summary>
    StoryView,
    /// <summary>Code workspace (live script editing: file tree + colouring + completion + log).</summary>
    CodeWorkspace,
    NewRoom,
    NewRoomBlank,
    DuplicateRoom,
    DeleteRoom,
    RenameRoom,
    RenameLayer,
    AddInstanceLayer,
    AddTileLayer,
    MoveLayerUp,
    MoveLayerDown,
    RefreshRender,
    ResourceBrowser,

    // --- View ---
    ToggleGrid,
    ToggleHelpers,
    ZoomIn,
    ZoomOut,
    ZoomActual,
    ZoomFit,
    ToggleFullscreen,

    // --- Keyboard transforms on selected instances (P0-1) ---
    NudgeLeft,
    NudgeRight,
    NudgeUp,
    NudgeDown,
    TransformWidthDec,
    TransformWidthInc,
    TransformHeightDec,
    TransformHeightInc,
    RotateCCW,
    RotateCW,
    FlipH,
    FlipV,

    // --- Select same kind (the keyboard entry point of P0-7) ---
    SelectSimilar,

    // --- Flip/rotate native tiles (the keyboard entry point of P0-7; Shift+R/V/H by default, never taking plain R/V/H) ---
    RotateTile90,
    FlipTileX,
    FlipTileY,
}

/// <summary>
/// Keymap (P0-5): default mapping + JSON persistence + context-priority resolution.
///
/// Why "context priority" is needed: in Lönn, Q/E/A/D/L/R/V/H are geometry transforms, while MER used to give all these letters to tools.
/// When the two meanings compete for the same keys, the current context decides:
///   - digits always switch tools (they are not affected by the context in <see cref="TryResolve"/>);
///   - letter tool keys act as tools only when "tool != select" or "the selection is empty";
///   - when tool == select and something is selected, Q/E/A/D/L/R/V/H are always interpreted as transforms.
/// This rule directly decides whether pressing V switches to the select tool or flips horizontally, so the comment must stay in the code,
/// and after a transform EditorForm must say "flipped the X axis of N instances" in the status bar, otherwise users would think the key stopped working.
/// </summary>
public static class Keymap
{
    /// <summary>Where the user keymap is stored: %APPDATA%\Neutraled\mapedit-keys.json.</summary>
    public static string ConfigPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Neutraled", "mapedit-keys.json");

    // The enum names of OEM keys are spelled inconsistently across .NET versions (Keys.Oemplus / Keys.OemPlus), so use the numeric values to avoid trouble:
    // 187 = VK_OEM_PLUS, 189 = VK_OEM_MINUS, 220 = VK_OEM_5 (the backslash/pipe key).
    private const Keys OemPlus = (Keys)187;
    private const Keys OemMinus = (Keys)189;
    private const Keys OemPipe = (Keys)220;

    /// <summary>Default bindings (factory defaults, and the source of "restore defaults").</summary>
    private static readonly Dictionary<EditorCommand, Keys> DefaultBindings = new()
    {
        [EditorCommand.ToolSelect] = Keys.D1,
        [EditorCommand.ToolPan] = Keys.D2,
        [EditorCommand.ToolPlace] = Keys.D3,
        [EditorCommand.ToolErase] = Keys.D4,
        [EditorCommand.ToolTile] = Keys.D5,
        [EditorCommand.ToolTileRect] = Keys.D6,
        [EditorCommand.ToolTileLine] = Keys.D7,
        [EditorCommand.ToolTileCircle] = Keys.D8,
        [EditorCommand.ToolTileEllipse] = Keys.D9,
        [EditorCommand.ToolTileFill] = Keys.D0,
        [EditorCommand.ToolTileSelect] = OemPipe,

        [EditorCommand.SelectAll] = Keys.Control | Keys.A,
        [EditorCommand.InvertSelection] = Keys.Control | Keys.I,
        [EditorCommand.ClearSelection] = Keys.Control | Keys.Shift | Keys.A,
        [EditorCommand.Delete] = Keys.Delete,
        [EditorCommand.Copy] = Keys.Control | Keys.C,
        [EditorCommand.Cut] = Keys.Control | Keys.X,
        [EditorCommand.Paste] = Keys.Control | Keys.V,
        [EditorCommand.Duplicate] = Keys.Control | Keys.D,
        [EditorCommand.Undo] = Keys.Control | Keys.Z,
        [EditorCommand.Redo] = Keys.Control | Keys.Shift | Keys.Z,
        [EditorCommand.Save] = Keys.Control | Keys.S,
        [EditorCommand.SaveAs] = Keys.Control | Keys.Shift | Keys.S,
        [EditorCommand.Open] = Keys.Control | Keys.O,
        [EditorCommand.Find] = Keys.Control | Keys.F,
        [EditorCommand.DialogueSearch] = Keys.Control | Keys.Shift | Keys.F,
        [EditorCommand.StoryView] = Keys.Control | Keys.Shift | Keys.L,
        [EditorCommand.CodeWorkspace] = Keys.F8,
        [EditorCommand.NewRoom] = Keys.Control | Keys.N,
        [EditorCommand.NewRoomBlank] = Keys.Control | Keys.Shift | Keys.N,
        [EditorCommand.DuplicateRoom] = Keys.Control | Keys.Shift | Keys.D,
        [EditorCommand.DeleteRoom] = Keys.Control | Keys.Delete,
        [EditorCommand.RenameRoom] = Keys.F2,
        [EditorCommand.RenameLayer] = Keys.F3,
        [EditorCommand.AddInstanceLayer] = Keys.Control | Keys.Shift | Keys.L,
        [EditorCommand.AddTileLayer] = Keys.Control | Keys.Shift | Keys.T,
        [EditorCommand.MoveLayerUp] = Keys.Control | Keys.Shift | Keys.Up,
        [EditorCommand.MoveLayerDown] = Keys.Control | Keys.Shift | Keys.Down,
        [EditorCommand.RefreshRender] = Keys.F5,
        [EditorCommand.ResourceBrowser] = Keys.F4,

        [EditorCommand.ToggleGrid] = Keys.G,
        [EditorCommand.ToggleHelpers] = Keys.Control | Keys.Shift | Keys.H,
        [EditorCommand.ZoomIn] = Keys.Control | OemPlus,
        [EditorCommand.ZoomOut] = Keys.Control | OemMinus,
        [EditorCommand.ZoomActual] = Keys.Control | Keys.D0,
        [EditorCommand.ZoomFit] = Keys.F,
        [EditorCommand.ToggleFullscreen] = Keys.F11,

        [EditorCommand.NudgeLeft] = Keys.Left,
        [EditorCommand.NudgeRight] = Keys.Right,
        [EditorCommand.NudgeUp] = Keys.Up,
        [EditorCommand.NudgeDown] = Keys.Down,
        [EditorCommand.TransformWidthDec] = Keys.Q,
        [EditorCommand.TransformWidthInc] = Keys.E,
        [EditorCommand.TransformHeightDec] = Keys.A,
        [EditorCommand.TransformHeightInc] = Keys.D,
        [EditorCommand.RotateCCW] = Keys.L,
        [EditorCommand.RotateCW] = Keys.R,
        [EditorCommand.FlipH] = Keys.V,
        [EditorCommand.FlipV] = Keys.H,
        [EditorCommand.SelectSimilar] = Keys.Control | Keys.Shift | Keys.I,

        // Native tile flip/rotate: plain R/V/H already mean "rotate/flip the selected instances", so the tile versions add Shift to tell them apart.
        // combinations with modifiers go through TryResolve's exact-match branch and are not affected by the "tool == select && something is selected" context rule,
        // so Shift+R always rotates tiles even when instances are selected on the canvas.
        [EditorCommand.RotateTile90] = Keys.Shift | Keys.R,
        [EditorCommand.FlipTileX] = Keys.Shift | Keys.V,
        [EditorCommand.FlipTileY] = Keys.Shift | Keys.H,
    };

    /// <summary>
    /// Old letter tool keys (compat mapping, not written to JSON): they only take effect when "tool != select" or "the selection is empty".
    /// Users are already used to V/H/B/X/T/R/L/C/E/K/S, so these letters must still work after the move to digits.
    /// </summary>
    private static readonly Dictionary<EditorCommand, Keys> LegacyToolLetters = new()
    {
        [EditorCommand.ToolSelect] = Keys.V,
        [EditorCommand.ToolPan] = Keys.H,
        [EditorCommand.ToolPlace] = Keys.B,
        [EditorCommand.ToolErase] = Keys.X,
        [EditorCommand.ToolTile] = Keys.T,
        [EditorCommand.ToolTileRect] = Keys.R,
        [EditorCommand.ToolTileLine] = Keys.L,
        [EditorCommand.ToolTileCircle] = Keys.C,
        [EditorCommand.ToolTileEllipse] = Keys.E,
        [EditorCommand.ToolTileFill] = Keys.K,
        [EditorCommand.ToolTileSelect] = Keys.S,
    };

    private static Dictionary<EditorCommand, Keys> _bindings = new(DefaultBindings);
    private static readonly object Gate = new();

    static Keymap()
    {
        // A failed read silently falls back to the default table (Load already swallows the exception internally).
        Load();
    }

    /// <summary>Bindings currently in effect (read-only view, read by the settings dialog and the self-tests).</summary>
    public static IReadOnlyDictionary<EditorCommand, Keys> Bindings => _bindings;

    /// <summary>All bindable actions, in enum declaration order (the dialog lists them this way).</summary>
    public static IReadOnlyList<EditorCommand> Commands { get; } = Enum.GetValues<EditorCommand>();

    public static Keys Get(EditorCommand command)
        => _bindings.TryGetValue(command, out var key) ? key : Keys.None;

    /// <summary>Compatible letter keys (only set for tool commands).</summary>
    public static Keys LegacyLetter(EditorCommand command)
        => LegacyToolLetters.TryGetValue(command, out var key) ? key : Keys.None;

    public static void Set(EditorCommand command, Keys keyData)
    {
        lock (Gate) _bindings[command] = keyData;
    }

    public static void ResetToDefaults()
    {
        lock (Gate) _bindings = new Dictionary<EditorCommand, Keys>(DefaultBindings);
    }

    // ------------------------------------------------------------ resolve

    /// <summary>
    /// Resolves a key press into an action. <paramref name="transformContext"/> = "the tool is select and the selection is not empty",
    /// and only in this context do letters yield to transforms (see the context priority in the class comment).
    /// A pure function that does not touch the UI, so it can be self-tested directly.
    /// </summary>
    public static bool TryResolve(Keys keyData, bool transformContext, out EditorCommand command)
    {
        command = default;
        if (keyData == Keys.None) return false;
        int mods = (int)(keyData & Keys.Modifiers);
        if (mods != 0)
        {
            // Combinations with modifiers only match primary bindings (letter compat keys carry no modifiers). Exact paired bindings are matched first
            // (such as Ctrl+Z, Ctrl+Shift+Up), so that "Ctrl+Shift+Up = move layer up" cannot be taken by the arrow-key fallback below.
            foreach (var pair in _bindings)
            {
                if (pair.Value != Keys.None && (int)pair.Value == (int)keyData)
                {
                    command = pair.Key;
                    return true;
                }
            }
            // Arrow-key nudge: Ctrl/Shift only decide the step size (see EditorForm.KeyboardNudgeStep) and do not occupy a binding of their own.
            // Without an exact binding, Ctrl+arrow / Shift+arrow still resolve to the same nudge action, otherwise these combinations would silently do nothing.
            if ((mods & ~(int)(Keys.Control | Keys.Shift)) == 0)
            {
                var nudge = FindPrimary((int)(keyData & Keys.KeyCode));
                if (nudge is EditorCommand.NudgeLeft or EditorCommand.NudgeRight
                    or EditorCommand.NudgeUp or EditorCommand.NudgeDown)
                {
                    command = nudge!.Value;
                    return true;
                }
            }
            return false;
        }

        int key = (int)(keyData & Keys.KeyCode);
        EditorCommand? transform = FindPrimary(key);
        EditorCommand? tool = FindLegacyTool(key);
        // Context priority: transforms first (when the context holds), then the compatible letter tools, and only then the primary bindings
        // (commands with only a primary binding, such as Delete/Left/F/G/F11, keep working as usual).
        if (transformContext && transform.HasValue) { command = transform.Value; return true; }
        if (tool.HasValue) { command = tool.Value; return true; }
        if (transform.HasValue) { command = transform.Value; return true; }
        return false;
    }

    // ------------------------------------------------------------ command resolution (P0-5/P1-5)

    /// <summary>
    /// Compat keys: "legacy default keys" that are neither in the primary binding table nor written to JSON. They only take effect while the command still has its default binding —
    /// once the user rebinds a command to another key the old key stops working immediately (otherwise both key sets would coexist after a rebind and the keymap could never really retire a key).
    /// </summary>
    private static readonly (Keys Key, EditorCommand Command)[] CompatibilityKeys =
    {
        (Keys.Control | Keys.Y, EditorCommand.Redo),      // Ctrl+Y: the "redo" that used to appear in the old menu
        (Keys.Escape, EditorCommand.ClearSelection),      // Esc: the old habit key for clearing the selection
    };

    /// <summary>
    /// "Independent of canvas focus" commands: file/edit/room/layer/view-zoom actions must also work when the focus is in the room list, the layer list or the toolbar.
    /// Anything not in this table (tool switching, nudge, transforms, select same kind, tile transforms, grid/guides/render/fit/asset browser) only resolves when the canvas has focus —
    /// otherwise the arrow keys would be taken by the canvas and the room list could not be scrolled (canvas-only actions are only meaningful in a canvas context anyway).
    /// </summary>
    private static readonly HashSet<EditorCommand> GlobalCommands = new()
    {
        EditorCommand.SelectAll, EditorCommand.InvertSelection, EditorCommand.ClearSelection,
        EditorCommand.Delete, EditorCommand.Copy, EditorCommand.Cut, EditorCommand.Paste, EditorCommand.Duplicate,
        EditorCommand.Undo, EditorCommand.Redo,
        EditorCommand.Save, EditorCommand.SaveAs, EditorCommand.Open, EditorCommand.Find, EditorCommand.DialogueSearch,
        EditorCommand.StoryView, EditorCommand.CodeWorkspace,
        EditorCommand.NewRoom, EditorCommand.NewRoomBlank, EditorCommand.DuplicateRoom,
        EditorCommand.DeleteRoom, EditorCommand.RenameRoom, EditorCommand.RenameLayer,
        EditorCommand.AddInstanceLayer, EditorCommand.AddTileLayer,
        EditorCommand.MoveLayerUp, EditorCommand.MoveLayerDown,
        EditorCommand.ZoomIn, EditorCommand.ZoomOut, EditorCommand.ZoomActual,
        EditorCommand.ToggleFullscreen,
    };

    /// <summary>Commands still allowed while a text box has focus: the same whitelist as the old ProcessCmdKey text-box rules, plus the global top-level F11 / zoom.</summary>
    private static readonly HashSet<EditorCommand> TextInputCommands = new()
    {
        EditorCommand.Save, EditorCommand.SaveAs, EditorCommand.Open,
        EditorCommand.ToggleFullscreen, EditorCommand.ZoomIn, EditorCommand.ZoomOut,
    };

    /// <summary>Whether the command is independent of canvas focus (it should still respond when the focus is in the room list or another control).</summary>
    public static bool IsGlobalCommand(EditorCommand command) => GlobalCommands.Contains(command);

    /// <summary>
    /// Pure-function key resolution (P0-5/P1-5): ProcessCmdKey and the self-tests share the same rule.
    /// <paramref name="transformContext"/> = canvas focused + select tool + non-empty selection (bare letters yield to transforms).
    /// <paramref name="canvasFocused"/> = the focus is on the canvas; when false only actions from <see cref="GlobalCommands"/> are returned.
    /// <paramref name="textInput"/> = the focus is in a text box or filter box: only <see cref="TextInputCommands"/> are allowed,
    /// otherwise Ctrl+A / Ctrl+C / arrow keys would steal the text box's own editing behaviour.
    /// Returns null = the editor should not handle this key right now, so the caller goes on to base.
    /// </summary>
    public static EditorCommand? ResolveCommand(Keys keyData, bool transformContext, bool canvasFocused, bool textInput = false)
    {
        if (keyData == Keys.None) return null;
        var command = ResolveCore(keyData, transformContext);
        // P1-5: numpad +/- are equivalent to the main keyboard's =/-. The fallback only applies when the original key did not hit,
        // so a user who rebinds zoom to Ctrl+Add itself still gets their own binding first.
        if (command == null)
        {
            var normalized = NormalizeZoomKey(keyData);
            if ((int)normalized != (int)keyData) command = ResolveCore(normalized, transformContext);
        }
        if (command == null) return null;
        if (textInput) return TextInputCommands.Contains(command.Value) ? command : null;
        if (!canvasFocused && !GlobalCommands.Contains(command.Value)) return null;
        return command;
    }

    private static EditorCommand? ResolveCore(Keys keyData, bool transformContext)
    {
        if (TryResolve(keyData, transformContext, out var command)) return command;
        if (TryResolveCompatibility(keyData, out command)) return command;
        return null;
    }

    private static bool TryResolveCompatibility(Keys keyData, out EditorCommand command)
    {
        foreach (var (key, cmd) in CompatibilityKeys)
        {
            if ((int)key == (int)keyData && Get(cmd) == DefaultBindings[cmd])
            {
                command = cmd;
                return true;
            }
        }
        command = default;
        return false;
    }

    private static Keys NormalizeZoomKey(Keys keyData)
    {
        if ((keyData & Keys.Modifiers) != Keys.Control) return keyData;
        return (keyData & Keys.KeyCode) switch
        {
            Keys.Add => Keys.Control | OemPlus,
            Keys.Subtract => Keys.Control | OemMinus,
            _ => keyData,
        };
    }

    private static EditorCommand? FindPrimary(int keyCode)
    {
        foreach (var pair in _bindings)
            if (pair.Value != Keys.None && (int)(pair.Value & Keys.KeyCode) == keyCode &&
                (pair.Value & Keys.Modifiers) == 0)
                return pair.Key;
        return null;
    }

    private static EditorCommand? FindLegacyTool(int keyCode)
    {
        foreach (var pair in LegacyToolLetters)
            if ((int)pair.Value == keyCode) return pair.Key;
        return null;
    }

    // ------------------------------------------------------------ describe

    /// <summary>Displayable string: "Q" / "Ctrl+Shift+A" / "←" / "＋".</summary>
    public static string Describe(Keys keyData)
    {
        if (keyData == Keys.None) return "Unbound";
        var parts = new List<string>();
        if ((keyData & Keys.Control) != 0) parts.Add("Ctrl");
        if ((keyData & Keys.Shift) != 0) parts.Add("Shift");
        if ((keyData & Keys.Alt) != 0) parts.Add("Alt");
        parts.Add(KeyName(keyData & Keys.KeyCode));
        return string.Join("+", parts);
    }

    public static string Describe(EditorCommand command) => Describe(Get(command));

    /// <summary>Display of the compat secondary binding (only meaningful for tool commands).</summary>
    public static string DescribeLegacy(EditorCommand command)
    {
        var key = LegacyLetter(command);
        return key == Keys.None ? "" : Describe(key);
    }

    private static string KeyName(Keys key) => key switch
    {
        Keys.D0 => "0",
        Keys.D1 => "1",
        Keys.D2 => "2",
        Keys.D3 => "3",
        Keys.D4 => "4",
        Keys.D5 => "5",
        Keys.D6 => "6",
        Keys.D7 => "7",
        Keys.D8 => "8",
        Keys.D9 => "9",
        Keys.Left => "←",
        Keys.Right => "→",
        Keys.Up => "↑",
        Keys.Down => "↓",
        OemPlus => "+",
        OemMinus => "-",
        OemPipe => "\\",
        _ => key.ToString(),
    };

    /// <summary>Chinese action names used by the settings dialog and the status bar.</summary>
    public static string DisplayName(EditorCommand command) => command switch
    {
        EditorCommand.ToolSelect => "Tool: Select",
        EditorCommand.ToolPan => "Tool: Pan",
        EditorCommand.ToolPlace => "Tool: Place",
        EditorCommand.ToolErase => "Tool: Erase",
        EditorCommand.ToolTile => "Tool: Tile",
        EditorCommand.ToolTileRect => "Tool: Tile rectangle",
        EditorCommand.ToolTileLine => "Tool: Tile line",
        EditorCommand.ToolTileCircle => "Tool: Tile circle",
        EditorCommand.ToolTileEllipse => "Tool: Tile ellipse",
        EditorCommand.ToolTileFill => "Tool: Paint bucket",
        EditorCommand.ToolTileSelect => "Tool: Tile select",
        EditorCommand.SelectAll => "Select all instances",
        EditorCommand.InvertSelection => "Invert instance selection",
        EditorCommand.ClearSelection => "Clear selection",
        EditorCommand.Delete => "Delete selection",
        EditorCommand.Copy => "Copy",
        EditorCommand.Cut => "Cut",
        EditorCommand.Paste => "Paste",
        EditorCommand.Duplicate => "Duplicate",
        EditorCommand.Undo => "Undo",
        EditorCommand.Redo => "Redo",
        EditorCommand.Save => "Save",
        EditorCommand.SaveAs => "Save As",
        EditorCommand.Open => "Open data.win",
        EditorCommand.Find => "Find room (focus filter box)",
        EditorCommand.DialogueSearch => "Search entities by dialogue",
        EditorCommand.StoryView => "Story view (dialogue flow)",
        EditorCommand.CodeWorkspace => "Code workspace (live scripts)",
        EditorCommand.NewRoom => "New room (copy current)",
        EditorCommand.NewRoomBlank => "New blank room",
        EditorCommand.DuplicateRoom => "Duplicate current room",
        EditorCommand.DeleteRoom => "Delete room",
        EditorCommand.RenameRoom => "Rename room",
        EditorCommand.RenameLayer => "Rename layer",
        EditorCommand.AddInstanceLayer => "New instance layer",
        EditorCommand.AddTileLayer => "New tile layer",
        EditorCommand.MoveLayerUp => "Move layer up",
        EditorCommand.MoveLayerDown => "Move layer down",
        EditorCommand.RefreshRender => "Re-render",
        EditorCommand.ResourceBrowser => "Resource browser",
        EditorCommand.ToggleGrid => "Show grid",
        EditorCommand.ToggleHelpers => "Show helpers",
        EditorCommand.ZoomIn => "Zoom in",
        EditorCommand.ZoomOut => "Zoom out",
        EditorCommand.ZoomActual => "Actual size",
        EditorCommand.ZoomFit => "Fit to window",
        EditorCommand.ToggleFullscreen => "Fullscreen",
        EditorCommand.NudgeLeft => "Nudge selection left",
        EditorCommand.NudgeRight => "Nudge selection right",
        EditorCommand.NudgeUp => "Nudge selection up",
        EditorCommand.NudgeDown => "Nudge selection down",
        EditorCommand.TransformWidthDec => "Transform: width -",
        EditorCommand.TransformWidthInc => "Transform: width +",
        EditorCommand.TransformHeightDec => "Transform: height -",
        EditorCommand.TransformHeightInc => "Transform: height +",
        EditorCommand.RotateCCW => "Transform: rotate CCW",
        EditorCommand.RotateCW => "Transform: rotate CW",
        EditorCommand.FlipH => "Transform: flip horizontally (X axis)",
        EditorCommand.FlipV => "Transform: flip vertically (Y axis)",
        EditorCommand.SelectSimilar => "Select similar",
        EditorCommand.RotateTile90 => "Tile: rotate 90°",
        EditorCommand.FlipTileX => "Tile: flip horizontally",
        EditorCommand.FlipTileY => "Tile: flip vertically",
        _ => command.ToString(),
    };

    // ------------------------------------------------------------ storage

    /// <summary>Reads the JSON keymap; if the file is missing, corrupt or from another version, the default table is used silently. path omitted = the user config path.</summary>
    public static void Load(string? path = null)
    {
        path ??= ConfigPath;
        var fallback = new Dictionary<EditorCommand, Keys>(DefaultBindings);
        try
        {
            if (!File.Exists(path))
            {
                lock (Gate) _bindings = fallback;
                return;
            }
            var raw = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path));
            if (raw == null || raw.Count == 0)
            {
                lock (Gate) _bindings = fallback;
                return;
            }
            // Starts from the default table, so commands added by a version upgrade do not become "unbound".
            var loaded = new Dictionary<EditorCommand, Keys>(DefaultBindings);
            foreach (var pair in raw)
                if (Enum.TryParse<EditorCommand>(pair.Key, out var command))
                    loaded[command] = (Keys)pair.Value;
            lock (Gate) _bindings = loaded;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[keymap] load failed: {ex.Message}");
            lock (Gate) _bindings = fallback;
        }
    }

    /// <summary>Writes the JSON keymap; a failure is only logged (the in-memory table keeps working).</summary>
    public static void Save(string? path = null)
    {
        path ??= ConfigPath;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var raw = new SortedDictionary<string, int>(StringComparer.Ordinal);
            lock (Gate)
                foreach (var pair in _bindings)
                    raw[pair.Key.ToString()] = (int)pair.Value;
            File.WriteAllText(path, JsonSerializer.Serialize(raw, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[keymap] save failed: {ex.Message}");
        }
    }
}
