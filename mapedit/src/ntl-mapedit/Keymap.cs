using System.Text.Json;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 可绑定快捷键的编辑器动作（P0-5）。枚举是「键位表」的唯一真相来源：
/// 设置对话框按它列行，<see cref="Keymap"/> 按它存默认绑定，<see cref="EditorForm"/> 按它派发。
/// </summary>
public enum EditorCommand
{
    // --- 工具（数字键 1..9 / 0 / \ 为主绑定；旧字母键保留为兼容次绑定） ---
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

    // --- 编辑/文件（与现有菜单、ProcessCmdKey 一一对应） ---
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
    /// <summary>按台词反查实体（全局对白搜索）。</summary>
    DialogueSearch,
    /// <summary>按剧本查看对话流（把一段剧情的命令流展开成卡片，跨对象通读）。</summary>
    StoryView,
    /// <summary>代码工作区（live 脚本编辑：文件树 + 着色 + 补全 + 日志）。</summary>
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

    // --- 视图 ---
    ToggleGrid,
    ToggleHelpers,
    ZoomIn,
    ZoomOut,
    ZoomActual,
    ZoomFit,
    ToggleFullscreen,

    // --- 选中实体的键盘变换（P0-1） ---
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

    // --- 选同类（P0-7 的键盘入口） ---
    SelectSimilar,

    // --- 原生 tile 的翻转/旋转（P0-7 的键盘入口；默认 Shift+R/V/H，绝不占用裸 R/V/H） ---
    RotateTile90,
    FlipTileX,
    FlipTileY,
}

/// <summary>
/// 键位表（P0-5）：默认映射 + JSON 持久化 + 情境优先级解析。
///
/// 为什么需要「情境优先级」：Lönn 里 Q/E/A/D/L/R/V/H 是几何变换，MER 以前把这些字母全给了工具。
/// 两套语义抢同样的键时按当前上下文决定：
///   - 数字键任何时候都是「切工具」（<see cref="TryResolve"/> 里不受情境影响）；
///   - 字母工具键只在「工具 != 选择」或「选择集为空」时当工具用；
///   - 工具 == 选择 且选中了东西时，Q/E/A/D/L/R/V/H 一律解释为变换。
/// 这条规则直接决定用户按 V 是「切选择工具」还是「水平翻转」，所以注释必须留在代码里，
/// 且 EditorForm 在变换后要在状态栏说明「已翻转 N 个实体的 X 轴」，否则用户会以为按键失灵。
/// </summary>
public static class Keymap
{
    /// <summary>用户键位表落盘位置：%APPDATA%\Neutraled\mapedit-keys.json。</summary>
    public static string ConfigPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Neutraled", "mapedit-keys.json");

    // OEM 键的枚举名在各 .NET 版本里拼写不一致（Keys.Oemplus / Keys.OemPlus），用数值避免踩坑：
    // 187 = VK_OEM_PLUS, 189 = VK_OEM_MINUS, 220 = VK_OEM_5（反斜杠/竖线键）。
    private const Keys OemPlus = (Keys)187;
    private const Keys OemMinus = (Keys)189;
    private const Keys OemPipe = (Keys)220;

    /// <summary>默认绑定（工厂默认值，也是「恢复默认」的来源）。</summary>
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

        // 原生瓦片翻转/旋转：裸 R/V/H 已经是「选中实体的旋转/翻转」，瓦片版本加 Shift 区分。
        // 带修饰键的组合走 TryResolve 的精确匹配分支，不受「工具 == 选择 && 有选中」的情境规则影响，
        // 所以即使画布上有选中的实体，Shift+R 也永远是转瓦片。
        [EditorCommand.RotateTile90] = Keys.Shift | Keys.R,
        [EditorCommand.FlipTileX] = Keys.Shift | Keys.V,
        [EditorCommand.FlipTileY] = Keys.Shift | Keys.H,
    };

    /// <summary>
    /// 旧字母工具键（兼容映射，不写进 JSON）：只在「工具 != 选择」或「选择集为空」时生效。
    /// 用户已经习惯 V/H/B/X/T/R/L/C/E/K/S，迁移到数字键后这些字母仍要能用。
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
        // 读失败静默回落到默认表（Load 内部已吞异常）。
        Load();
    }

    /// <summary>当前生效的绑定（只读视图，供设置对话框与自测读取）。</summary>
    public static IReadOnlyDictionary<EditorCommand, Keys> Bindings => _bindings;

    /// <summary>全部可绑定动作，顺序 = 枚举声明顺序（对话框按它排）。</summary>
    public static IReadOnlyList<EditorCommand> Commands { get; } = Enum.GetValues<EditorCommand>();

    public static Keys Get(EditorCommand command)
        => _bindings.TryGetValue(command, out var key) ? key : Keys.None;

    /// <summary>兼容字母键（只对工具类命令有值）。</summary>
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
    /// 把按键解析成动作。<paramref name="transformContext"/> = 「工具是选择 且 选中集非空」，
    /// 只有这种上下文下字母才让位给变换（见类注释里的情境优先级）。
    /// 纯函数，不碰 UI，可直接自测。
    /// </summary>
    public static bool TryResolve(Keys keyData, bool transformContext, out EditorCommand command)
    {
        command = default;
        if (keyData == Keys.None) return false;
        int mods = (int)(keyData & Keys.Modifiers);
        if (mods != 0)
        {
            // 带修饰键的组合只匹配主绑定（字母兼容键不带修饰）。先精确匹配成对绑定
            // （Ctrl+Z、Ctrl+Shift+Up 这类），保证「Ctrl+Shift+Up = 上移图层」不会被下面的方向键回退抢走。
            foreach (var pair in _bindings)
            {
                if (pair.Value != Keys.None && (int)pair.Value == (int)keyData)
                {
                    command = pair.Key;
                    return true;
                }
            }
            // 方向键微移：Ctrl/Shift 只决定步长（见 EditorForm.KeyboardNudgeStep），不单独占绑定。
            // 没有精确绑定时，Ctrl+方向 / Shift+方向 仍解析成同一个 Nudge 动作，否则这些组合会静默失效。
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
        // 情境优先级：先看变换（上下文成立时），再看兼容字母工具，最后才回到主绑定
        // （Delete/Left/F/G/F11 这类只有主绑定的仍然照常工作）。
        if (transformContext && transform.HasValue) { command = transform.Value; return true; }
        if (tool.HasValue) { command = tool.Value; return true; }
        if (transform.HasValue) { command = transform.Value; return true; }
        return false;
    }

    // ------------------------------------------------------------ command resolution (P0-5/P1-5)

    /// <summary>
    /// 兼容键：不在主绑定表里、也不写 JSON 的「历史默认键」。只在对应命令仍然是默认绑定时生效 ——
    /// 用户一旦把命令改绑到别的键，旧键立刻失效（否则改绑后新旧两套键并存，键位表永远无法真正废止一个键）。
    /// </summary>
    private static readonly (Keys Key, EditorCommand Command)[] CompatibilityKeys =
    {
        (Keys.Control | Keys.Y, EditorCommand.Redo),      // Ctrl+Y：老菜单里显示过的「重做」
        (Keys.Escape, EditorCommand.ClearSelection),      // Esc：清空选择的老习惯键
    };

    /// <summary>
    /// 「与画布焦点无关」的命令：文件/编辑/房间/图层/视图缩放这类动作，焦点在房间列表、图层列表或工具栏时也要能用。
    /// 不在表里的（工具切换、微移、变换、选同类、瓦片变换、网格/辅助/渲染/适配/资源浏览器）只在画布有焦点时解析 ——
    /// 否则方向键会被画布抢走，房间列表就翻不动了（画布专属动作也需要画布上下文才有意义）。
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

    /// <summary>文本框焦点时仍放行的命令：与旧 ProcessCmdKey 的文本框白名单一致，外加顶部全局的 F11 / 缩放。</summary>
    private static readonly HashSet<EditorCommand> TextInputCommands = new()
    {
        EditorCommand.Save, EditorCommand.SaveAs, EditorCommand.Open,
        EditorCommand.ToggleFullscreen, EditorCommand.ZoomIn, EditorCommand.ZoomOut,
    };

    /// <summary>该命令是否与画布焦点无关（焦点在房间列表等控件时仍应响应）。</summary>
    public static bool IsGlobalCommand(EditorCommand command) => GlobalCommands.Contains(command);

    /// <summary>
    /// 纯函数版按键解析（P0-5/P1-5）：ProcessCmdKey 与自测共用同一条规则。
    /// <paramref name="transformContext"/> = 画布焦点 + 选择工具 + 选中集非空（裸字母让位给变换）。
    /// <paramref name="canvasFocused"/> = 焦点在画布上；false 时只返回 <see cref="GlobalCommands"/> 里的动作。
    /// <paramref name="textInput"/> = 焦点在文本框/筛选框：只放行 <see cref="TextInputCommands"/>，
    /// 否则 Ctrl+A / Ctrl+C / 方向键会抢走输入框自己的编辑行为。
    /// 返回 null = 这个按键当前不该由编辑器处理，调用方继续走 base。
    /// </summary>
    public static EditorCommand? ResolveCommand(Keys keyData, bool transformContext, bool canvasFocused, bool textInput = false)
    {
        if (keyData == Keys.None) return null;
        var command = ResolveCore(keyData, transformContext);
        // P1-5：数字键盘 +/- 与主键盘 =/- 等价。只有原始按键没命中时才回退，
        // 这样用户把缩放改绑到 Ctrl+Add 本身时仍然优先用自己的绑定。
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

    /// <summary>可显示字符串："Q" / "Ctrl+Shift+A" / "←" / "＋"。</summary>
    public static string Describe(Keys keyData)
    {
        if (keyData == Keys.None) return "未绑定";
        var parts = new List<string>();
        if ((keyData & Keys.Control) != 0) parts.Add("Ctrl");
        if ((keyData & Keys.Shift) != 0) parts.Add("Shift");
        if ((keyData & Keys.Alt) != 0) parts.Add("Alt");
        parts.Add(KeyName(keyData & Keys.KeyCode));
        return string.Join("+", parts);
    }

    public static string Describe(EditorCommand command) => Describe(Get(command));

    /// <summary>兼容次绑定显示（只对工具类命令有意义）。</summary>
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
        OemPlus => "＋",
        OemMinus => "－",
        OemPipe => "\\",
        _ => key.ToString(),
    };

    /// <summary>设置对话框与状态栏用的中文动作名。</summary>
    public static string DisplayName(EditorCommand command) => command switch
    {
        EditorCommand.ToolSelect => "工具：选择",
        EditorCommand.ToolPan => "工具：平移",
        EditorCommand.ToolPlace => "工具：放置",
        EditorCommand.ToolErase => "工具：擦除",
        EditorCommand.ToolTile => "工具：瓦片",
        EditorCommand.ToolTileRect => "工具：矩形填瓦片",
        EditorCommand.ToolTileLine => "工具：直线填瓦片",
        EditorCommand.ToolTileCircle => "工具：圆形填瓦片",
        EditorCommand.ToolTileEllipse => "工具：椭圆填瓦片",
        EditorCommand.ToolTileFill => "工具：油漆桶",
        EditorCommand.ToolTileSelect => "工具：瓦片选择",
        EditorCommand.SelectAll => "全选实例",
        EditorCommand.InvertSelection => "反选实例",
        EditorCommand.ClearSelection => "取消选择",
        EditorCommand.Delete => "删除选中",
        EditorCommand.Copy => "复制",
        EditorCommand.Cut => "剪切",
        EditorCommand.Paste => "粘贴",
        EditorCommand.Duplicate => "再制",
        EditorCommand.Undo => "撤销",
        EditorCommand.Redo => "重做",
        EditorCommand.Save => "保存",
        EditorCommand.SaveAs => "另存为",
        EditorCommand.Open => "打开 data.win",
        EditorCommand.Find => "查找房间（聚焦筛选框）",
        EditorCommand.DialogueSearch => "按台词搜索实体",
        EditorCommand.StoryView => "按剧本查看对话流",
        EditorCommand.CodeWorkspace => "代码工作区（live 脚本）",
        EditorCommand.NewRoom => "新建房间（复制当前）",
        EditorCommand.NewRoomBlank => "新建空白房间",
        EditorCommand.DuplicateRoom => "复制当前房间",
        EditorCommand.DeleteRoom => "删除房间",
        EditorCommand.RenameRoom => "重命名房间",
        EditorCommand.RenameLayer => "重命名图层",
        EditorCommand.AddInstanceLayer => "新建实例层",
        EditorCommand.AddTileLayer => "新建瓦片层",
        EditorCommand.MoveLayerUp => "上移图层",
        EditorCommand.MoveLayerDown => "下移图层",
        EditorCommand.RefreshRender => "重新渲染",
        EditorCommand.ResourceBrowser => "资源浏览器",
        EditorCommand.ToggleGrid => "显示网格",
        EditorCommand.ToggleHelpers => "显示辅助对象",
        EditorCommand.ZoomIn => "放大",
        EditorCommand.ZoomOut => "缩小",
        EditorCommand.ZoomActual => "实际大小",
        EditorCommand.ZoomFit => "适应窗口",
        EditorCommand.ToggleFullscreen => "全屏",
        EditorCommand.NudgeLeft => "左移选中",
        EditorCommand.NudgeRight => "右移选中",
        EditorCommand.NudgeUp => "上移选中",
        EditorCommand.NudgeDown => "下移选中",
        EditorCommand.TransformWidthDec => "变换：宽度 -",
        EditorCommand.TransformWidthInc => "变换：宽度 +",
        EditorCommand.TransformHeightDec => "变换：高度 -",
        EditorCommand.TransformHeightInc => "变换：高度 +",
        EditorCommand.RotateCCW => "变换：逆时针旋转",
        EditorCommand.RotateCW => "变换：顺时针旋转",
        EditorCommand.FlipH => "变换：水平翻转（X 轴）",
        EditorCommand.FlipV => "变换：垂直翻转（Y 轴）",
        EditorCommand.SelectSimilar => "选中同类",
        EditorCommand.RotateTile90 => "瓦片：旋转 90°",
        EditorCommand.FlipTileX => "瓦片：水平镜像",
        EditorCommand.FlipTileY => "瓦片：垂直镜像",
        _ => command.ToString(),
    };

    // ------------------------------------------------------------ storage

    /// <summary>读 JSON 键位表；文件缺失/损坏/版本不符时静默使用默认表。path 省略 = 用户配置路径。</summary>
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
            // 以默认表为底：新增命令（版本升级）不会变成「未绑定」。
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

    /// <summary>写 JSON 键位表；失败只打日志（不影响继续用内存里的表）。</summary>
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
