using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

public static class Program
{
    static string Nice(Type t)
    {
        if (!t.IsGenericType) return t.Name;
        return t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(Nice)) + ">";
    }

    static UndertaleData Load(string path)
    {
        using var fs = File.OpenRead(path);
        return UndertaleIO.Read(fs, (w, imp) => { }, m => { }, false);
    }

    private static string[] _argv = Array.Empty<string>();
    private static string _command = "";
    private const string UsageHint = "Run ntl-gui.exe mapedit help to see all commands.";

    /// <summary>Argument/usage errors (exit code is always 2, no crash log written).</summary>
    private sealed class CliError : Exception
    {
        public int Code { get; }
        public CliError(int code, string? message = null) : base(message ?? "") { Code = code; }
    }

    /// <summary>Missing-argument guard: prints usage and throws CliError(2).</summary>
    private static void Need(string usage, int minArgs)
    {
        if (_argv.Length < minArgs)
        {
            Console.Error.WriteLine("Usage: ntl-gui.exe mapedit " + usage);
            Console.Error.WriteLine("  " + (_command.Length > 0 ? _command : "command") + " has too few arguments (at least " + (minArgs - 1) + " required)." + UsageHint);
            throw new CliError(2);
        }
    }

    /// <summary>Extra-argument guard (maxArgs includes the command itself): reports the extra arguments and throws CliError(2).</summary>
    private static void NoExtra(string usage, int maxArgs)
    {
        if (_argv.Length > maxArgs)
        {
            Console.Error.WriteLine("Unexpected arguments: " + string.Join(" ", _argv.Skip(maxArgs)));
            Console.Error.WriteLine("Usage: ntl-gui.exe mapedit " + usage);
            Console.Error.WriteLine("  " + UsageHint);
            throw new CliError(2);
        }
    }

    /// <summary>Output file preprocessing: a directory target is a usage error; an empty parent directory (relative file name) is treated as the current directory.</summary>
    private static string PrepareOutFile(string path)
    {
        var full = Path.GetFullPath(path);
        if (Directory.Exists(full)) throw new CliError(2, "[ERROR] Output path is a directory, specify a file name: " + full);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return full;
    }

    /// <summary>Output directory preprocessing: a file target is a usage error; otherwise the directory is created.</summary>
    private static string PrepareOutDir(string path)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full)) throw new CliError(2, "[ERROR] Output path is a file, specify a directory name: " + full);
        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>Room name resolution: exact match first; a single fuzzy match gets a hint; ambiguous or no match throws CliError(2) with candidates.</summary>
    private static UndertaleRoom ResolveRoom(IEnumerable<UndertaleRoom> rooms, string name)
    {
        var list = rooms.ToList();
        var exact = list.FirstOrDefault(r => string.Equals(GameData.Name(r.Name), name, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var matches = list.Where(r => GameData.Name(r.Name).Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
            throw new CliError(2, "[ERROR] Room not found: " + name + " (run ntl-gui.exe mapedit rooms <data.win> to list all room names)");
        if (matches.Count == 1)
        {
            Console.Error.WriteLine("[INFO] No exact match, using fuzzy match: " + name + " -> " + GameData.Name(matches[0].Name));
            return matches[0];
        }
        throw new CliError(2, "[ERROR] Room name is ambiguous: " + name + ", candidates: " +
            string.Join(", ", matches.Take(12).Select(m => GameData.Name(m.Name))) + " (use the full room name)");
    }

    /// <summary>Self-test suite input guard: the source must be an existing data.win file (not a directory).</summary>
    private static void CheckSuiteSource(string src, string label)
    {
        if (Directory.Exists(src)) throw new CliError(2, label + " FAIL: source is a directory, expected a data.win file: " + src);
        if (!File.Exists(src)) throw new CliError(2, label + " FAIL: source data.win does not exist: " + src);
    }

    /// <summary>Self-test suite workDir guard: must not be inside the real game root; must not be an existing file (both suites follow the same rule).</summary>
    private static void CheckSuiteWorkDir(string workDir, string label)
    {
        string full;
        try { full = Path.GetFullPath(workDir); }
        catch (Exception ex) { throw new CliError(2, label + " FAIL: invalid workDir: " + ex.Message); }
        if (File.Exists(full)) throw new CliError(2, label + " FAIL: workDir is a file, not a directory: " + full);
        var root = FileRole.FindGameRoot();
        if (root == null) return;
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var f = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(f, r, StringComparison.OrdinalIgnoreCase) ||
            f.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new CliError(2, label + " FAIL: workDir is inside the real game root; refusing to run (fixtures may only live in tmp): " + full);
    }

    /// <summary>Maps common I/O exceptions to 2 (argument/environment error) and everything else to 1 (internal error).</summary>
    private static int ClassifyError(Exception ex)
    {
        if (ex is FileNotFoundException || ex is DirectoryNotFoundException ||
            ex is UnauthorizedAccessException || ex is IOException ||
            ex is System.Runtime.InteropServices.ExternalException) return 2;
        return 1;
    }

    private static string Describe(Exception ex) => ex switch
    {
        FileNotFoundException => "File not found (check data.win / output path): " + ex.Message,
        DirectoryNotFoundException => "Directory not found (check the parent directory of the output path): " + ex.Message,
        UnauthorizedAccessException => "Access denied (file is read-only, in use, or the target is a directory): " + ex.Message,
        IOException => "Read/write failed (possibly not a valid data.win, or the target is not a writable file): " + ex.Message,
        System.Runtime.InteropServices.ExternalException => "Image save failed (the output path may be a directory or not writable): " + ex.Message,
        _ => "Unhandled exception: " + ex.Message,
    };

    private static string? LogCrash(Exception? ex)
    {
        // The crash log must not hard-code a developer machine path: prefer %LOCALAPPDATA%\DRMapEditor\logs, falling back to the temp directory;
        // if both fail, give up silently (logging must not crash us a second time).
        foreach (var dir in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DRMapEditor", "logs"),
                     Path.Combine(Path.GetTempPath(), "DRMapEditor"),
                 })
        {
            try
            {
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "ntl-mapedit-crash.log");
                var sb = new System.Text.StringBuilder();
                sb.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " cmd=" + _command + " argv=" + string.Join(" ", _argv));
                sb.AppendLine("Note: stack line numbers in Release builds are approximate; locate the issue by command name and exception type (run ntl-gui.exe mapedit help for usage).");
                sb.AppendLine(ex?.ToString() ?? "(null)");
                sb.AppendLine();
                File.AppendAllText(file, sb.ToString());
                return file;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Prints whether each chapter's data.win exists (pure file probing, no loading needed).</summary>
    private static void PrintChapterTable()
    {
        string root = GameRootDir();
        int preferred = StartupSettings.ChapterNumber(StartupSettings.Load().DefaultChapter);
        Console.WriteLine("Game root: " + root);
        for (int n = StartupSettings.MinChapter; n <= StartupSettings.MaxChapter; n++)
        {
            string live = StartupSettings.LivePath(root, n);
            string baseline = StartupSettings.BaselinePath(root, n);
            Console.WriteLine("  Chapter " + n + (preferred == n ? "  ← default" : ""));
            Console.WriteLine("    Game file (writable): " + (File.Exists(live) ? "OK   " + live : "missing " + live));
            Console.WriteLine("    Vanilla baseline (read-only): " + (File.Exists(baseline) ? "OK   " + baseline : "missing"));
        }
    }

    /// <summary>Shows the whole startup settings picture: default chapter, settings file, recent opens, per-chapter availability, resolved launch target.</summary>
    private static void PrintStartupState()
    {
        var st = StartupSettings.Load();
        Console.WriteLine("Default startup chapter: " + StartupSettings.Describe(st.DefaultChapter) + " (" + st.DefaultChapter + ")");
        Console.WriteLine("Settings file: " + StartupSettings.DefaultFile + " (" + (File.Exists(StartupSettings.DefaultFile) ? "exists" : "not created yet, treated as auto") + ")");
        Console.WriteLine("Most recent: " + (RecentStore.LastPath ?? "(none)"));
        Console.WriteLine();
        PrintChapterTable();
        var t = StartupSettings.ResolveTarget(GameRootDir(), RecentStore.LastPath);
        Console.WriteLine();
        Console.WriteLine("Next double-click / argument-less launch will open: " + t.Path);
        Console.WriteLine("  Source: " + t.Source + (t.IsBaseline ? " (read-only)" : ""));
        Console.WriteLine();
        Console.WriteLine("Set: ntl-gui.exe mapedit default-chapter auto|chapter1..chapter5");
    }

    private static DateTime _lastLocalizeUtc = DateTime.MinValue;

    /// <summary>
    /// Throttled run-time localization pass for the editor UI. Cheap and idempotent on purpose: text that is
    /// already translated resolves back to its English source and is left untouched, so re-scanning only
    /// catches the controls that a panel rebuilt since the last tick (inspector, layer list, room list ...).
    /// Never lets a localization failure reach the message loop.
    /// </summary>
    private static void LocalizeOpenForms()
    {
        if (!MerLang.IsChinese) return;
        var now = DateTime.UtcNow;
        if ((now - _lastLocalizeUtc).TotalMilliseconds < 800) return;
        _lastLocalizeUtc = now;
        foreach (Form form in Application.OpenForms)
        {
            try { MerLang.ApplyLanguage(form); }
            catch { /* a localization failure must never take the editor down */ }
        }
    }

    private static int StartGui(string? path)
    {
        Theme.HideConsole();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // The sources stay English; with Chinese active (the default) the localization layer swaps the text back.
        // A persisted choice is applied before any form is built, so the first window already opens translated.
        MerLang.Init(StartupSettings.Load().Language);
        Application.Idle += (s, e) => LocalizeOpenForms();
        Application.ThreadException += (s, e) => { LogCrash(e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (s, e) => { LogCrash(e.ExceptionObject as Exception); };
        try
        {
            Application.Run(new EditorForm(path));
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            throw;
        }
        return 0;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        _argv = args ?? Array.Empty<string>();
        _command = _argv.Length > 0 ? _argv[0] : "";
        try
        {
            return Run(_argv);
        }
        catch (CliError ce)
        {
            if (!string.IsNullOrEmpty(ce.Message)) Console.Error.WriteLine(ce.Message);
            return ce.Code;
        }
        catch (Exception ex)
        {
            int code = ClassifyError(ex);
            Console.Error.WriteLine("[ERROR] " + Describe(ex) + " (command: " + (_command.Length > 0 ? _command : "(no arguments)") + ")");
            var logPath = LogCrash(ex);
            if (logPath != null)
                Console.Error.WriteLine("  Crash log: " + logPath + " (stack line numbers are approximate; locate the issue by command and exception type)");
            return code;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length > 0 && args[0] == "gui")
        {
            if (args.Length > 2)
            {
                NoExtra("gui [data.win|chapterN]", 2);
            }
            if (args.Length > 1)
            {
                int wantChapter = StartupSettings.ChapterNumber(args[1]);
                if (wantChapter > 0)
                {
                    string root = GameRootDir();
                    string live = StartupSettings.LivePath(root, wantChapter);
                    if (File.Exists(live)) return StartGui(live);
                    string baseline = StartupSettings.BaselinePath(root, wantChapter);
                    if (File.Exists(baseline))
                    {
                        Console.WriteLine("[INFO] chapter" + wantChapter + " game file does not exist, opening the vanilla baseline instead (read-only): " + baseline);
                        return StartGui(baseline);
                    }
                    throw new CliError(2, "[ERROR] chapter" + wantChapter + " data file does not exist (tried: " + live + ", " + baseline + "); run ntl-gui.exe mapedit chapters to list available chapters");
                }
                return StartGui(args[1]);
            }
            return StartGui(null);
        }
        if (args.Length == 0)
        {
            // Double-clicking the exe (no arguments) goes straight to the GUI; command-line help uses help/-h/--help.
            return StartGui(null);
        }
        if (args[0] == "help" || args[0] == "-h" || args[0] == "--help" || args[0] == "-?")
        {
            if (args.Length > 1)
            {
                NoExtra("help", 1);
            }
            Console.WriteLine("GUI / inspect:");
            Console.WriteLine("  ntl-gui.exe mapedit                            - open the map editor (GUI, same as gui)");
            Console.WriteLine("  ntl-gui.exe mapedit gui [data.win]              - open the map editor (GUI)");
            Console.WriteLine("  ntl-gui.exe mapedit gui chapterN                - open chapter N's game file directly (N=1..5; falls back to the vanilla baseline when live is missing)");
            Console.WriteLine("  ntl-gui.exe mapedit default-chapter [auto|chapterN] - show/set the default startup chapter (which chapter a double-click or argument-less launch opens)");
            Console.WriteLine("  ntl-gui.exe mapedit chapters                    - list whether each chapter's data.win exists (game file / vanilla baseline)");
            Console.WriteLine("  ntl-gui.exe mapedit rooms <data.win>            - list all rooms (name/width/height)");
            Console.WriteLine("  ntl-gui.exe mapedit inspect <data.win> <room>   - dump the room structure layer by layer (instances/tiles)");
            Console.WriteLine("  ntl-gui.exe mapedit room-stat <data.win> <room> - room summary: size/layers/instances/tiles/background/tile source");
            Console.WriteLine("  ntl-gui.exe mapedit room-inst <data.win> <room> - instance list: id/x/y/spr/scale/color");
            Console.WriteLine("  ntl-gui.exe mapedit render <data.win> <room> [scale] [out.png] - render the room to PNG");
            Console.WriteLine("  ntl-gui.exe mapedit render-stats <data.win> <room> [scale] [out.json] - render coverage stats (draw count per layer/unsupported items/share of black pixels)");
            Console.WriteLine("  ntl-gui.exe mapedit asset-clone-test <data.win> <room> - room copy deep-copy self-test (Assets Sprite/NineSlice/native Tiles)");
            Console.WriteLine("  ntl-gui.exe mapedit sprite <data.win> [filter]   - list sprite frame layouts (empty texture frames are skipped with a warning)");
            Console.WriteLine("  ntl-gui.exe mapedit object <data.win> [filter]   - list game object definitions");
            Console.WriteLine("  ntl-gui.exe mapedit probe-room <data.win> <room> - probe instance creation order/reference consistency");
            Console.WriteLine("  ntl-gui.exe mapedit texture <data.win> <outDir>  - export the first 8 texture pages as PNG");
            Console.WriteLine("Tests (offline, does not touch the game itself):");
            Console.WriteLine("  ntl-gui.exe mapedit document-test <src data.win> <dst data.win>  - full edit-model test (room/layer/instance/tile/clipboard/alignment)");
            Console.WriteLine("  ntl-gui.exe mapedit mapedit-test <src data.win> <workDir> [--filter <group> | --list-groups] [--expect-assembly <dll>] [--allow-stale] [--print-contract]  - MER write-guard self-test (runs all 21 groups by default; first checks that the loaded ntl-mapedit.dll matches the source)");
            Console.WriteLine("  ntl-gui.exe mapedit native-tiles-test <src data.win> <workDir> - native LayerTilesData bulk paint/undo/save/reload round trip");
            Console.WriteLine("  ntl-gui.exe mapedit structure-test <src data.win> <dst data.win> - room structure copy/delete/order round-trip test");
            Console.WriteLine("  ntl-gui.exe mapedit resource-browser-test <data.win>          - resource browser read-only self-test (12 resource kinds enumerable + source file unchanged)");
            Console.WriteLine("  ntl-gui.exe mapedit stress-test <src data.win> <dst data.win>    - large room (room_town_north) paint/save/reload smoke test");
            Console.WriteLine("  ntl-gui.exe mapedit dump-code <data.win> <outDir> [--only all|scripts|objects|rooms|meta]");
        Console.WriteLine("                                                                    - fully decompile into a greppable .gml text tree + index/strings/functions (read-only)");
        Console.WriteLine("  ntl-gui.exe mapedit vanilla-scan-test <data.win> [outJson]       - vanilla interaction/dialogue scan self-test (decompile + three-state conditions + lang parsing)");
            Console.WriteLine("  ntl-gui.exe mapedit vanilla-scan <data.win> <object> [room] [x] [y] [outJson] - scan one object's vanilla interactions/dialogue (read-only; prints a line summary, optionally exports JSON for reconciliation)");
            Console.WriteLine("  ntl-gui.exe mapedit settings-test <workDir>                      - default startup chapter settings self-test (read/write/corrupt-file recovery/resolution priority)");
            Console.WriteLine("  ntl-gui.exe mapedit record-test                                  - in-game recording import self-test (parsing/clamping/escaping/warnings)");
            Console.WriteLine("  ntl-gui.exe mapedit roomflow [data.win]                          - read-only: print room flow categories (main/side/special) and order");
            Console.WriteLine("  ntl-gui.exe mapedit battle-test [data.win] [outDir]              - self-test for battle config validation/sidecar round trip/mod generation");
            Console.WriteLine("  ntl-gui.exe mapedit battle-demo [data.win] [modsDir]             - generate a ready-to-deploy sample battle mod (default Neutraled/mods)");
            Console.WriteLine("  ntl-gui.exe mapedit room-probe <data.win> <roomName> [instId]   - read-only probe: room size/layers/instances/tile count; with instId prints that instance's fields");
            Console.WriteLine("  ntl-gui.exe mapedit manifest-test [modsDir] [outJson]            - mods.json whole-pack manifest scan/validate/save-reload self-test");
            Console.WriteLine("  ntl-gui.exe mapedit install-ntlmod <gameRoot> <pkg.ntlmod> [leaf] - install a .ntlmod into Neutraled/mods/<id>/<author>/<leaf>");
            Console.WriteLine("  ntl-gui.exe mapedit edit-test | tile-test <src> <dst>            - legacy edit/tile test");
            Console.WriteLine("  ntl-gui.exe mapedit save-roundtrip <src> <dst>                   - open via EditorDocument -> no edits -> Save, verify the SHA256 is unchanged");
            Console.WriteLine("  ntl-gui.exe mapedit roundtrip <src data.win> <dst data.win>      - data.win read/write round trip");
            Console.WriteLine("Other:");
            Console.WriteLine("  ntl-gui.exe mapedit types [filter] | io | delegates              - reflect UndertaleModLib types/interfaces");
            Console.WriteLine("Exit codes: 0=success  1=run failed (business criteria not met)  2=usage/argument/path error");
            Console.WriteLine("Note: relative output paths resolve against the current directory; the output file's parent directory is created automatically; stack line numbers in Release builds are approximate.");
            Console.WriteLine("Crash log: %LOCALAPPDATA%\\DRMapEditor\\logs\\ntl-mapedit-crash.log");
            return 0;
        }
        var asm = typeof(UndertaleData).Assembly;
        if (args[0] == "types")
        {
            NoExtra("types [filter]", 2);
            var filter = args.Length > 1 ? args[1] : "";
            foreach (var t in asm.GetTypes().Where(t => t.FullName != null && t.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.FullName))
            {
                Console.WriteLine($"== {t.FullName} (base {t.BaseType?.Name})");
                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                    Console.WriteLine($"   prop {Nice(p.PropertyType)} {p.Name}");
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName))
                    Console.WriteLine($"   meth {Nice(m.ReturnType)} {m.Name}({string.Join(", ", m.GetParameters().Select(p => Nice(p.ParameterType) + " " + p.Name))})");
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                    Console.WriteLine($"   fld {Nice(f.FieldType)} {f.Name}");
            }
            return 0;
        }
        if (args[0] == "io")
        {
            NoExtra("io", 1);
            var t = asm.GetType("UndertaleModLib.UndertaleIO")!;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                Console.WriteLine($"meth {Nice(m.ReturnType)} {m.Name}({string.Join(", ", m.GetParameters().Select(p => Nice(p.ParameterType) + " " + p.Name))})");
            return 0;
        }
        if (args[0] == "delegates")
        {
            NoExtra("delegates", 1);
            foreach (var n in new[] { "UndertaleModLib.UndertaleReader+WarningHandlerDelegate", "UndertaleModLib.UndertaleReader+MessageHandlerDelegate" })
            {
                var t = asm.GetType(n); if (t == null) { Console.WriteLine("MISS " + n); continue; }
                Console.WriteLine("== " + n);
                foreach (var p in t.GetMethod("Invoke")!.GetParameters()) Console.WriteLine($"   param {Nice(p.ParameterType)} {p.Name}");
            }
            return 0;
        }
        if (args[0] == "rooms")
        {
            Need("rooms <data.win>", 2);
            NoExtra("rooms <data.win>", 2);
            var data = Load(args[1]);
            Console.WriteLine($"rooms={data.Rooms.Count} sprites={data.Sprites.Count} objects={data.GameObjects.Count} backgrounds={data.Backgrounds.Count} textures={data.EmbeddedTextures.Count}");
            for (int i = 0; i < data.Rooms.Count; i++)
            {
                var r = data.Rooms[i];
                Console.WriteLine($"[{i}] {r.Name?.Content}  {r.Width}x{r.Height} layers={r.Layers?.Count} objs={r.GameObjects?.Count} tiles={r.Tiles?.Count}");
            }
            return 0;
        }
        if (args[0] == "inspect")
        {
            Need("inspect <data.win> <room>", 3);
            NoExtra("inspect <data.win> <room>", 3);
            var data = Load(args[1]);
            var room = ResolveRoom(data.Rooms, args[2]);
            Console.WriteLine($"ROOM {room.Name?.Content} {room.Width}x{room.Height} speed={room.Speed} persistent={room.Persistent} flags={room.Flags} bgcolor=0x{room.BackgroundColor:X8} drawbg={room.DrawBackgroundColor}");
            Console.WriteLine($"layers={room.Layers?.Count} legacyObjs={room.GameObjects?.Count} legacyTiles={room.Tiles?.Count} bgs={room.Backgrounds?.Count} views={room.Views?.Count}");
            if (room.Layers != null)
            {
                foreach (var L in room.Layers)
                {
                    Console.WriteLine($"LAYER '{L.LayerName?.Content}' id={L.LayerId} type={L.LayerType} depth={L.LayerDepth} vis={L.IsVisible} off=({L.XOffset},{L.YOffset}) speed=({L.HSpeed},{L.VSpeed})");
                    if (L.InstancesData != null)
                    {
                        int n = L.InstancesData.Instances.Count;
                        Console.WriteLine($"   instances={n}");
                        foreach (var go in L.InstancesData.Instances.Take(6))
                            Console.WriteLine($"     obj={go.ObjectDefinition?.Name?.Content} id={go.InstanceID} pos=({go.X},{go.Y}) scale=({go.ScaleX},{go.ScaleY}) rot={go.Rotation} color=0x{go.Color:X8} img={go.ImageIndex} spr={go.ObjectDefinition?.Sprite?.Name?.Content}");
                    }
                    if (L.TilesData != null)
                    {
                        var td = L.TilesData;
                        Console.WriteLine($"   tiles={td.TilesX}x{td.TilesY} bg={td.Background?.Name?.Content}");
                        if (td.Background != null)
                        {
                            var bg = td.Background;
                            Console.WriteLine($"     bg tile={bg.GMS2TileWidth}x{bg.GMS2TileHeight} border=({bg.GMS2OutputBorderX},{bg.GMS2OutputBorderY}) cols={bg.GMS2TileColumns} itemsPerTile={bg.GMS2ItemsPerTileCount} tileCount={bg.GMS2TileCount} frameLen={bg.GMS2FrameLength} tileIds={bg.GMS2TileIds?.Count} texture={(bg.Texture == null ? "null" : bg.Texture.SourceWidth + "x" + bg.Texture.SourceHeight + " target " + bg.Texture.TargetWidth + "x" + bg.Texture.TargetHeight)}");
                        }
                        var ids = new List<uint>();
                        if (td.TileData != null) foreach (var row in td.TileData) if (row != null) ids.AddRange(row.Where(v => v != 0).Take(2000));
                        uint mn = ids.Count == 0 ? 0u : ids.Min(); uint mx = ids.Count == 0 ? 0u : ids.Max();
                        Console.WriteLine($"     nonzeroTiles={ids.Count} min=0x{mn:X8} max=0x{mx:X8} sample={string.Join(",", ids.Take(12).Select(v => "0x" + v.ToString("X8")))}");
                    }
                    if (L.BackgroundData != null)
                        Console.WriteLine($"   bgLayer sprite={L.BackgroundData.Sprite?.Name?.Content} visible={L.BackgroundData.Visible} fg={L.BackgroundData.Foreground} tiled=({L.BackgroundData.TiledHorizontally},{L.BackgroundData.TiledVertically}) stretch={L.BackgroundData.Stretch}");
                    if (L.AssetsData != null)
                    {
                        Console.WriteLine($"   assets legacyTiles={L.AssetsData.LegacyTiles?.Count} sprites={L.AssetsData.Sprites?.Count} seq={L.AssetsData.Sequences?.Count} nineSlices={L.AssetsData.NineSlices?.Count} particles={L.AssetsData.ParticleSystems?.Count} text={L.AssetsData.TextItems?.Count}");
                        var lts = L.AssetsData.LegacyTiles;
                        if (lts != null) foreach (var tile in lts.Take(3))
                        {
                            Console.WriteLine($"     TILE xy=({tile.X},{tile.Y}) size={tile.Width}x{tile.Height} src=({tile.SourceX},{tile.SourceY}) depth={tile.TileDepth} scale=({tile.ScaleX},{tile.ScaleY}) color=0x{tile.Color:X8}");
                            var bgDef = tile.BackgroundDefinition;
                            if (bgDef != null) Console.WriteLine($"       bg={bgDef.Name?.Content} bgGMS2 tile={bgDef.GMS2TileWidth}x{bgDef.GMS2TileHeight} cols={bgDef.GMS2TileColumns} border=({bgDef.GMS2OutputBorderX},{bgDef.GMS2OutputBorderY}) items={bgDef.GMS2ItemsPerTileCount} count={bgDef.GMS2TileCount} tex={(bgDef.Texture == null ? "null" : bgDef.Texture.SourceWidth + "x" + bgDef.Texture.SourceHeight)}");
                            if (tile.SpriteDefinition != null) Console.WriteLine($"       spr={tile.SpriteDefinition.Name?.Content} frames={tile.SpriteDefinition.Textures?.Count}");
                            if (tile.Tpag != null) Console.WriteLine($"       tpag src=({tile.Tpag.SourceX},{tile.Tpag.SourceY},{tile.Tpag.SourceWidth},{tile.Tpag.SourceHeight}) target=({tile.Tpag.TargetX},{tile.Tpag.TargetY},{tile.Tpag.TargetWidth},{tile.Tpag.TargetHeight}) page={tile.Tpag.TexturePage?.Name?.Content}");
                        }
                    }
                }
            }
            if (room.Backgrounds != null)
                foreach (var b in room.Backgrounds)
                    Console.WriteLine($"ROOMBG enabled={b.Enabled} fg={b.Foreground} def={b.BackgroundDefinition?.Name?.Content} x={b.X} y={b.Y} stretch={b.Stretch} tiledH={b.TiledHorizontally} tiledV={b.TiledVertically}");
            // sprite frame layout sample
            var anyInst = room.Layers?.Where(l => l.InstancesData != null).SelectMany(l => l.InstancesData.Instances).FirstOrDefault();
            var spr = anyInst?.ObjectDefinition?.Sprite;
            if (spr != null)
            {
                Console.WriteLine($"SPRITE {spr.Name?.Content} {spr.Width}x{spr.Height} origin=({spr.OriginX},{spr.OriginY}) frames={spr.Textures?.Count} margins=({spr.MarginLeft},{spr.MarginRight},{spr.MarginTop},{spr.MarginBottom})");
                int fi = 0;
                foreach (var f in spr.Textures.Take(3))
                {
                    var tp = f.Texture;
                    if (tp == null)
                    {
                        Console.WriteLine($"  frame{fi++}: (empty texture frame, skipped)");
                        continue;
                    }
                    Console.WriteLine($"  frame{fi++}: src=({tp.SourceX},{tp.SourceY},{tp.SourceWidth},{tp.SourceHeight}) target=({tp.TargetX},{tp.TargetY},{tp.TargetWidth},{tp.TargetHeight}) bound=({tp.BoundingWidth},{tp.BoundingHeight}) page={tp.TexturePage?.Name?.Content} pageSize={tp.TexturePage?.TextureWidth}x{tp.TexturePage?.TextureHeight}");
                }
            }
            // texture page sample
            if (data.EmbeddedTextures.Count > 0)
            {
                var tp0 = data.EmbeddedTextures[0];
                Console.WriteLine($"TEXPAGE[0] {tp0.Name?.Content} {tp0.TextureWidth}x{tp0.TextureHeight} data={(tp0.TextureData == null ? "null" : tp0.TextureData.Width + "x" + tp0.TextureData.Height)}");
            }
            return 0;
        }
        if (args[0] == "sprite")
        {
            Need("sprite <data.win> [filter]", 2);
            NoExtra("sprite <data.win> [filter]", 3);
            var gd = new GameData(args[1]);
            var filter = args.Length > 2 ? args[2] : "";
            int emptyFrames = 0, emptySprites = 0;
            foreach (var s in gd.Data.Sprites.Where(s => GameData.Name(s.Name).Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                Console.WriteLine($"SPR {GameData.Name(s.Name)} {s.Width}x{s.Height} origin=({s.OriginX},{s.OriginY}) frames={s.Textures?.Count} margins=({s.MarginLeft},{s.MarginRight},{s.MarginTop},{s.MarginBottom}) ");
                if (s.Textures == null) continue;
                int valid = 0;
                for (int fi = 0; fi < s.Textures.Count && fi < 32; fi++)
                {
                    var tp = s.Textures[fi]?.Texture;
                    if (tp == null)
                    {
                        Console.WriteLine($"   f{fi} (empty texture frame Texture=null, skipped)");
                        emptyFrames++;
                        continue;
                    }
                    valid++;
                    Console.WriteLine($"   f{fi} src=({tp.SourceX},{tp.SourceY},{tp.SourceWidth},{tp.SourceHeight}) target=({tp.TargetX},{tp.TargetY},{tp.TargetWidth},{tp.TargetHeight}) bound=({tp.BoundingWidth},{tp.BoundingHeight}) page={GameData.Name(tp.TexturePage?.Name)}");
                }
                if (s.Textures.Count > 0 && valid == 0) emptySprites++;
            }
            if (emptyFrames > 0)
            {
                Console.Error.WriteLine($"[WARN] {emptyFrames} empty texture frames skipped; {emptySprites} sprite(s) have no valid texture frame (bad data; repair or re-export data.win)");
                return emptySprites > 0 ? 1 : 0;
            }
            return 0;
        }
        if (args[0] == "object")
        {
            Need("object <data.win> [filter]", 2);
            NoExtra("object <data.win> [filter]", 3);
            var gd = new GameData(args[1]);
            var filter = args.Length > 2 ? args[2] : "";
            foreach (var o in gd.Data.GameObjects.Where(o => GameData.Name(o.Name).Contains(filter, StringComparison.OrdinalIgnoreCase)))
                Console.WriteLine($"OBJ {GameData.Name(o.Name)} sprite={GameData.Name(o.Sprite?.Name)} visible={o.Visible} solid={o.Solid} persistent={o.Persistent} depth={o.Depth} parent={GameData.Name(o.ParentId?.Name)}");
            return 0;
        }
        if (args[0] == "probe-room")
        {
            Need("probe-room <data.win> <room>", 3);
            NoExtra("probe-room <data.win> <room>", 3);
            var gd = new GameData(args[1]);
            var room = ResolveRoom(gd.Data.Rooms, args[2]);
            var layerInsts = room.Layers == null
                ? new List<UndertaleRoom.GameObject>()
                : room.Layers.Where(l => l.InstancesData != null).SelectMany(l => l.InstancesData.Instances).ToList();
            var creationOrder = room.InstanceCreationOrderIDs?.InstanceIDs;
            Console.WriteLine($"layerInstances={layerInsts.Count} legacyGameObjects={room.GameObjects?.Count} creationOrder={(creationOrder == null ? "(no creationOrder)" : creationOrder.Count.ToString())}");
            if (room.GameObjects != null && layerInsts.Count > 0 && room.GameObjects.Count > 0)
            {
                var first = layerInsts[0];
                int idx = -1;
                for (int i = 0; i < room.GameObjects.Count; i++) if (ReferenceEquals(room.GameObjects[i], first)) { idx = i; break; }
                Console.WriteLine($"sameRef={(idx >= 0)} legacyIndex={idx} canCast={room.GameObjects[0].InstanceID}");
                Console.WriteLine("legacyIDs=" + string.Join(",", room.GameObjects.Select(g => g.InstanceID).Take(8)));
                Console.WriteLine("layerIDs=" + string.Join(",", layerInsts.Select(g => g.InstanceID).Take(8)));
                if (creationOrder != null && creationOrder.Count > 0)
                    Console.WriteLine("orderIDs=" + string.Join(",", creationOrder.Take(8)));
                else
                    Console.WriteLine("orderIDs=(no creationOrder; GMS2 rooms may omit this table)");
            }
            return 0;
        }
        if (args[0] == "edit-test")
        {
            Need("edit-test <src data.win> <dst data.win>", 3);
            NoExtra("edit-test <src data.win> <dst data.win>", 3);
            var src = args[1];
            var dst = args[2];
            var gd = new GameData(src);
            var room = gd.FindRoom("room_krisroom")!;
            var layer = RoomEdit.InstancesLayer(room)!;
            var obj = gd.Data.GameObjects.First(o => GameData.Name(o.Name) == "obj_markerB");
            int before = RoomEdit.AllInstances(room).Count();
            var added = RoomEdit.AddInstance(gd.Data, room, layer, obj, 120, 150);
            Console.WriteLine($"added id={added.InstanceID} at (120,150): {before} -> {RoomEdit.AllInstances(room).Count()}");
            dst = PrepareOutFile(dst);
            using (var fs = File.Create(dst)) UndertaleIO.Write(fs, gd.Data, m => { });
            Console.WriteLine($"written {dst} {new FileInfo(dst).Length} B (src {new FileInfo(src).Length} B)");
            var gd2 = new GameData(dst);
            var room2 = gd2.FindRoom("room_krisroom")!;
            var insts = RoomEdit.AllInstances(room2).ToList();
            var found = insts.FirstOrDefault(x => x.Inst.InstanceID == added.InstanceID);
            Console.WriteLine($"reloaded: instances={insts.Count} legacy={room2.GameObjects?.Count} foundId={found.Inst != null} pos=({found.Inst?.X},{found.Inst?.Y}) obj={GameData.Name(found.Inst?.ObjectDefinition?.Name)}");
            if (found.Inst != null)
            {
                RoomEdit.RemoveInstance(room2, found.Inst);
                var dst2 = dst + ".del.win";
                using (var fs = File.Create(dst2)) UndertaleIO.Write(fs, gd2.Data, m => { });
                var gd3 = new GameData(dst2);
                var room3 = gd3.FindRoom("room_krisroom")!;
                Console.WriteLine($"after delete write+reload: instances={RoomEdit.AllInstances(room3).Count()} legacy={room3.GameObjects?.Count} size={new FileInfo(dst2).Length} B");
            }
            return 0;
        }
        if (args[0] == "tile-test")
        {
            Need("tile-test <src data.win> <dst data.win>", 3);
            NoExtra("tile-test <src data.win> <dst data.win>", 3);
            var src = args[1];
            var dst = args[2];
            var gd = new GameData(src);
            var room = gd.FindRoom("room_krisroom")!;
            var layer = RoomEdit.TilesLayer(room)!;
            var srcTile = RoomEdit.AllTiles(room).First().Tile;
            int before = RoomEdit.AllTiles(room).Count();
            var added = RoomEdit.AddTile(gd.Data, room, layer, srcTile, 200, 190);
            Console.WriteLine($"added tile id={added.InstanceID} at (200,190): {before} -> {RoomEdit.AllTiles(room).Count()} tpag={(added.Tpag == null ? "NULL" : "ok")}");
            dst = PrepareOutFile(dst);
            using (var fs = File.Create(dst)) UndertaleIO.Write(fs, gd.Data, m => { });
            Console.WriteLine($"written {dst} {new FileInfo(dst).Length} B (src {new FileInfo(src).Length} B)");
            var gd2 = new GameData(dst);
            var room2 = gd2.FindRoom("room_krisroom")!;
            var tiles = RoomEdit.AllTiles(room2).ToList();
            Console.WriteLine($"reloaded: tiles={tiles.Count}");
            foreach (var (l2, t2) in tiles)
                Console.WriteLine($"  tile id={t2.InstanceID} xy=({t2.X},{t2.Y}) spr={GameData.Name(t2.SpriteDefinition?.Name)} tpag={(t2.Tpag == null ? "NULL" : "ok")}");
            var dst2 = dst + ".del.win";
            foreach (var (l3, t3) in tiles.Where(x => x.Tile.InstanceID == added.InstanceID).ToList())
                RoomEdit.RemoveTile(room2, t3);
            using (var fs = File.Create(dst2)) UndertaleIO.Write(fs, gd2.Data, m => { });
            var gd3 = new GameData(dst2);
            var room3 = gd3.FindRoom("room_krisroom")!;
            Console.WriteLine($"after delete write+reload: tiles={RoomEdit.AllTiles(room3).Count()} size={new FileInfo(dst2).Length} B");
            return 0;
        }


        if (args[0] == "document-test")
        {
            Need("document-test <src data.win> <dst data.win>", 3);
            NoExtra("document-test <src data.win> <dst data.win>", 3);
            var src = args[1];
            var dst = args[2];
            int fails = 0;
            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
                if (!ok) fails++;
            }
            var gd = new GameData(src);
            using var doc = new EditorDocument(gd, src);
            int roomsChanged = 0;
            doc.RoomsChanged += () => roomsChanged++;
            var start = gd.Rooms.First(r => GameData.Name(r.Name) == "room_krisroom");
            doc.OpenRoom(start);
            Check(doc.RoomName() == "room_krisroom", "open room");

            // ---------------- clipboard / paste / duplicate / invert (room_krisroom)
            // room_krisroom's layer/instance counts differ per chapter (ch1 8/26, ch4 6/28, ch5 6/19 ...),
            // so baselines always come from the current data.win's measured values; later assertions use relative values only, avoiding test-data coupling.
            var everyInst = RoomEdit.AllInstances(doc.Room!).Select(t => t.Inst).ToList();
            int baseInstances = everyInst.Count;
            int baseLayers = doc.Room!.Layers?.Count ?? 0;
            Console.WriteLine($"baseline: room_krisroom layers={baseLayers} instances={baseInstances}");
            Check(baseInstances >= 2, $"clipboard: baseline instances {baseInstances} (need >= 2)");
            var srcA = everyInst[0];
            var srcB = everyInst[1];
            doc.PushUndo();   // snapshot before the property mutation below, so undo can restore it
            srcA.ScaleX = 1.5f;
            srcA.ScaleY = 0.5f;
            srcA.Rotation = 12f;
            srcA.Color = 0xFF00FF00;
            srcA.ImageIndex = 3;
            doc.SelectMany(new[] { srcA, srcB }, false);
            Check(doc.Selection.Count == 2, "clipboard: selected 2");
            Check(doc.CopySelection() == 2 && doc.ClipboardCount == 2, "clipboard: copy 2 entries");
            var pasted = doc.PasteClipboard(8, 8);
            Check(pasted.Count == 2, "clipboard: paste 2");
            Check(RoomEdit.AllInstances(doc.Room!).Count() == baseInstances + 2,
                $"clipboard: instances {baseInstances + 2} after paste");
            Check(pasted[0].X == srcA.X + 8 && pasted[0].Y == srcA.Y + 8, "clipboard: paste offset +8/+8");
            Check(pasted[0].InstanceID != srcA.InstanceID, "clipboard: fresh instance id");
            Check(Math.Abs(pasted[0].ScaleX - 1.5f) < 0.001f && Math.Abs(pasted[0].Rotation - 12f) < 0.001f &&
                  pasted[0].Color == 0xFF00FF00 && pasted[0].ImageIndex == 3, "clipboard: paste keeps properties");
            Check(doc.IsSelected(pasted[0]) && doc.IsSelected(pasted[1]), "clipboard: pasted selected");
            doc.InvertSelection();
            Check(doc.Selection.Count == baseInstances, $"invert: {baseInstances} selected");
            doc.SelectMany(new[] { srcA, srcB }, false);
            var dups = doc.DuplicateSelection(8, 8);
            Check(dups.Count == 2 && RoomEdit.AllInstances(doc.Room!).Count() == baseInstances + 4,
                $"duplicate: 2 more ({baseInstances + 4})");
            Check(doc.IsSelected(dups[0]), "duplicate: copies selected");
            doc.SelectMany(pasted, false);
            Check(doc.CutSelection() == 2 && RoomEdit.AllInstances(doc.Room!).Count() == baseInstances + 2,
                "cut: removed pasted 2");
            Check(doc.ClipboardCount == 2, "cut: clipboard kept 2");
            for (int u = 0; u < 4; u++) doc.Undo();
            Check(RoomEdit.AllInstances(doc.Room!).Count() == baseInstances, $"undo: back to {baseInstances} instances");
            var restored = RoomEdit.AllInstances(doc.Room!).Select(t => t.Inst).First(i => i.InstanceID == srcA.InstanceID);
            Check(Math.Abs(restored.ScaleX - 1f) < 0.001f && restored.Rotation == 0f, "undo: property mutation rolled back");
            doc.ClearSelection();

            // ---------------- layer properties: depth / offset / visibility / background (room_krisroom)
            var layers = doc.Room!.Layers!;
            Check(layers.Count == baseLayers, $"layer: baseline {baseLayers} layers");
            var bgLayer = layers.First(l => l.LayerType == UndertaleRoom.LayerType.Background && l.BackgroundData?.Sprite != null);
            int origDepth = bgLayer.LayerDepth;
            Check(doc.SetLayerDepth(bgLayer, origDepth - 50) && bgLayer.LayerDepth == origDepth - 50,
                "layer: depth applied");
            bool depthSorted = true;
            for (int i = 1; i < doc.Room!.Layers!.Count; i++)
                if (doc.Room.Layers[i].LayerDepth < doc.Room.Layers[i - 1].LayerDepth) depthSorted = false;
            Check(depthSorted, "layer: list re-sorted after depth change");
            doc.Undo();
            Check(bgLayer.LayerDepth == origDepth, "layer: depth undo restored");

            Check(doc.SetLayerOffset(bgLayer, 12f, -7f) && Math.Abs(bgLayer.XOffset - 12f) < 0.001f &&
                  Math.Abs(bgLayer.YOffset + 7f) < 0.001f, "layer: offset applied");
            doc.Undo();
            Check(Math.Abs(bgLayer.XOffset) < 0.001f && Math.Abs(bgLayer.YOffset) < 0.001f,
                "layer: offset undo restored");

            Check(doc.SetLayerVisible(bgLayer, false) && !bgLayer.IsVisible, "layer: visibility off");
            doc.Undo();
            Check(bgLayer.IsVisible, "layer: visibility undo restored");

            var bd = bgLayer.BackgroundData!;
            bool oldBgVisible = bd.Visible, oldTiledH = bd.TiledHorizontally, oldTiledV = bd.TiledVertically,
                oldStretch = bd.Stretch;
            uint oldColor = bd.Color;
            Check(doc.SetBackgroundProps(bgLayer, visible: false, tiledH: false, tiledV: false, stretch: true,
                      color: 0xFF804020) == true, "background: props applied");
            Check(bd.Visible == false && bd.TiledHorizontally == false && bd.TiledVertically == false &&
                  bd.Stretch && bd.Color == 0xFF804020, "background: props committed");
            doc.Undo();
            Check(bd.Visible == oldBgVisible && bd.TiledHorizontally == oldTiledH && bd.TiledVertically == oldTiledV &&
                  bd.Stretch == oldStretch && bd.Color == oldColor, "background: props undo restored");

            using (var render = RoomRender.Render(gd, doc.Room!))
            {
                bool anyPixel = false;
                for (int y = 0; y < render.Height && !anyPixel; y += 4)
                    for (int x = 0; x < render.Width && !anyPixel; x += 4)
                    {
                        var px = render.GetPixel(x, y);
                        if (px.R != 0 || px.G != 0 || px.B != 0) anyPixel = true;
                    }
                Check(render.Width == 320 && render.Height == 240 && anyPixel, "layer: render non-empty");
            }

            // ---------------- tile painting: continuous / rect / line / bucket (room_krisroom, 1 baseline tile)
            var baselineTiles = RoomEdit.AllTiles(doc.Room!).ToList();
            Check(baselineTiles.Count == 1, "tile: baseline 1 tile");
            var tileLayer = baselineTiles[0].Layer;
            var brush = RoomEdit.CloneTile(baselineTiles[0].Tile);
            var cell = RoomEdit.TileWorldSize(brush);
            int cw = Math.Max(1, (int)cell.Width), ch = Math.Max(1, (int)cell.Height);
            Check(cw > 1 && ch > 1, $"tile: world size {cw}x{ch}");
            Check(RoomEdit.SameTileSource(brush, baselineTiles[0].Tile), "tile: clone keeps source");

            var baseTile = baselineTiles[0].Tile;
            Check(ReferenceEquals(RoomEdit.TileAtPoint(tileLayer,
                      new PointF(baseTile.X + cell.Width / 2f, baseTile.Y + cell.Height / 2f)), baseTile),
                "tile: TileAtPoint finds baseline tile");
            Check(RoomEdit.TileAtPoint(tileLayer, new PointF(-500, -500)) == null, "tile: TileAtPoint empty returns null");

            // Find a cell region where all 6 columns x 3 rows are empty (room_krisroom 320x240 has at most 6x4 usable cells),
            // so both the rectangle (3x2) and the paint bucket (3x3) fit inside the room — FloodRegion rejects areas outside the room.
            Point origin = new(-1, -1);
            int roomW = (int)doc.Room!.Width, roomH = (int)doc.Room.Height;
            for (int y = 0; y + ch * 3 <= roomH && origin.X < 0; y += ch)
                for (int x = 0; x + cw * 6 <= roomW && origin.X < 0; x += cw)
                {
                    bool clear = true;
                    for (int ry = 0; ry < 3 && clear; ry++)
                        for (int rx = 0; rx < 6 && clear; rx++)
                            if (RoomEdit.TileAtPoint(tileLayer,
                                    new PointF(x + rx * cw + cw / 2f, y + ry * ch + ch / 2f)) != null) clear = false;
                    if (clear) origin = new Point(x, y);
                }
            Check(origin.X >= 0, $"tile: found 6x3 clear cell area in {roomW}x{roomH} (origin={origin})");
            var rectCells = RoomEdit.TileCellRect(origin, new Point(origin.X + cw * 2, origin.Y + ch), cell);
            Check(rectCells.Count == 6, "tile: rect 3x2 => 6 cells");
            Check(RoomEdit.TileCellLine(origin, new Point(origin.X + cw * 4, origin.Y), cell).Count == 5, "tile: line 5 cells");
            Check(RoomEdit.TileCellLine(origin, new Point(origin.X + cw * 2, origin.Y + ch * 2), cell).Count == 3,
                "tile: diagonal line 3 cells");
            Check(RoomEdit.SnapToTileCell(brush, new PointF(origin.X + 1, origin.Y + ch - 1)) == origin,
                "tile: snap to cell");

            doc.PushUndo();
            Check(RoomEdit.PaintTileCells(gd.Data, tileLayer, brush, rectCells) == 6, "tile: paint 6 new cells");
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 7, "tile: room tiles 7 after paint");
            Check(RoomEdit.PaintTileCells(gd.Data, tileLayer, brush, rectCells) == 0, "tile: repaint same source = 0 changes");
            var brush2 = RoomEdit.CloneTile(brush);
            brush2.SourceX += (int)brush.Width;
            brush2.SourceY += (int)brush.Height;
            Check(RoomEdit.PaintTileCells(gd.Data, tileLayer, brush2, new[] { origin }) == 1,
                "tile: repaint different source = 1 change");
            Check(RoomEdit.SameTileSource(RoomEdit.TileAtPoint(tileLayer,
                      new PointF(origin.X + cell.Width / 2f, origin.Y + cell.Height / 2f)), brush2),
                "tile: different source overwrote in place, not stacked");
            Check(RoomEdit.EraseTileCells(tileLayer, new[] { origin }) == 1, "tile: erase one cell");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile: undo restores baseline tile count");

            // Paint bucket: first paint a 3x3 region with the same image source, then replace the whole area from the centre with brush2
            var fillOrigin = new Point(origin.X + cw * 3, origin.Y);
            var blockCells = RoomEdit.TileCellRect(fillOrigin,
                new Point(fillOrigin.X + cw * 2, fillOrigin.Y + ch * 2), cell);
            doc.PushUndo();
            Check(RoomEdit.PaintTileCells(gd.Data, tileLayer, brush, blockCells) == 9, "tile: paint 3x3 block");
            var fillCenter = new PointF(fillOrigin.X + cell.Width * 1.5f, fillOrigin.Y + cell.Height * 1.5f);
            Check(RoomEdit.FloodFillTiles(gd.Data, doc.Room!, tileLayer, brush2, fillCenter) == 9,
                "tile: bucket replaces connected 9 cells");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile: undo after bucket restores 1 tile");

            doc.PushUndo();
            Check(RoomEdit.PaintTileCells(gd.Data, tileLayer, brush, blockCells) == 9, "tile: repaint block for erase test");
            Check(RoomEdit.FloodEraseTiles(doc.Room!, tileLayer, fillCenter) == 9, "tile: bucket erase removes connected 9");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile: undo after bucket erase restores 1 tile");

            // Empty-area paint bucket: the cell count limit comes from room 320x240 / cell size; once filled it should equal exactly that connected empty cell count
            doc.PushUndo();
            PointF emptyOrigin = default;
            for (int y = 0; y < roomH && emptyOrigin == default; y += ch)
                for (int x = 0; x < roomW && emptyOrigin == default; x += cw)
                    if (RoomEdit.TileAtPoint(tileLayer,
                            new PointF(x + cw / 2f, y + ch / 2f)) == null) emptyOrigin = new PointF(x + cw / 2f, y + ch / 2f);
            bool emptyHere = RoomEdit.TileAtPoint(tileLayer, emptyOrigin) == null;
            int filled = emptyHere ? RoomEdit.FloodFillTiles(gd.Data, doc.Room!, tileLayer, brush, emptyOrigin) : -1;
            Check(!emptyHere || filled > 0, "tile: bucket fills empty connected area");
            if (filled > 0) Check(RoomEdit.AllTiles(doc.Room!).Count() > 9, "tile: empty fill added tiles");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile: undo after empty bucket restores 1 tile");
            doc.ClearSelection();

            // ---------------- tile selection / clipboard / move (room_krisroom)
            // Note: undo rebuilds tile objects wholesale (snapshots store a Clone), so references must be re-fetched after every Undo.
            UndertaleRoom.Tile BaseTile() => RoomEdit.AllTiles(doc.Room!).First().Tile;
            doc.ClearTileSelection();
            Check(doc.TileSelectionCount == 0, "tile sel: starts empty");
            Check(RoomEdit.TilesInRect(tileLayer, new RectangleF(BaseTile().X, BaseTile().Y, 1, 1)).Count == 1,
                "tile sel: TilesInRect finds baseline tile");
            Check(RoomEdit.TilesInRect(tileLayer, new RectangleF(0, 0, roomW, roomH)).Count == 1,
                "tile sel: TilesInRect whole room = 1");
            Check(RoomEdit.TilesInRect(tileLayer, new RectangleF(roomW + 10, roomH + 10, 16, 16)).Count == 0,
                "tile sel: TilesInRect outside = 0");

            doc.SetTileSelection(new[] { BaseTile() });
            Check(doc.TileSelectionCount == 1 && doc.Selection.Count == 0, "tile sel: selecting tile clears instance selection");
            doc.ToggleTileSelection(BaseTile());
            Check(doc.TileSelectionCount == 0, "tile sel: toggle removes");
            doc.ToggleTileSelection(BaseTile());
            Check(doc.TileSelectionCount == 1, "tile sel: toggle adds back");
            Check(doc.SelectAllTiles(tileLayer) == 1, "tile sel: select all = 1");
            Check(doc.CopyTileSelection() == 1 && doc.TileClipboardCount == 1, "tile sel: copy 1");
            Check(doc.TileClipboardCellSize.Width > 1 && doc.TileClipboardCellSize.Height > 1, "tile sel: clipboard cell size");
            Check(doc.TileSelection[0].X == BaseTile().X, "tile sel: select all keeps original coords");

            var anchor = new Point(BaseTile().X + cw, BaseTile().Y);
            var pastedTiles = doc.PasteTiles(tileLayer, anchor.X, anchor.Y);
            Check(pastedTiles.Count == 1, "tile sel: paste 1");
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 2, "tile sel: room tiles 2 after paste");
            Check(doc.TileSelectionCount == 1 && ReferenceEquals(doc.TileSelection[0], pastedTiles[0]),
                "tile sel: pasted tile becomes selection");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile sel: undo paste restores 1");

            // Multi-tile copy: baseline + paste one more → select both and copy → paste yields two
            doc.SetTileSelection(new[] { BaseTile() });
            doc.CopyTileSelection();
            var two = doc.PasteTiles(tileLayer, BaseTile().X + cw, BaseTile().Y);
            doc.SetTileSelection(new[] { BaseTile(), two[0] });
            Check(doc.CopyTileSelection() == 2 && doc.TileClipboardCount == 2, "tile sel: copy 2 tiles");
            var pair = doc.PasteTiles(tileLayer, BaseTile().X, BaseTile().Y + ch);
            Check(pair.Count == 2, "tile sel: paste 2 tiles");
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 4, "tile sel: room tiles 4");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 2, "tile sel: undo paste 2 restores 2");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile sel: undo paste 1 restores 1");

            // Delete / cut
            doc.SetTileSelection(new[] { BaseTile() });
            Check(doc.DeleteTileSelection() == 1, "tile sel: delete selection 1");
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 0 && doc.TileSelectionCount == 0, "tile sel: delete leaves 0");
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile sel: undo delete restores 1");
            doc.SetTileSelection(new[] { BaseTile() });
            Check(doc.CutTileSelection() == 1, "tile sel: cut 1");
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 0 && doc.TileClipboardCount == 1, "tile sel: cut removes and fills clipboard");
            Check(doc.PasteTiles(tileLayer, cw * 2, ch * 2).Count == 1, "tile sel: paste after cut");
            doc.Undo();
            doc.Undo();
            Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "tile sel: undo cut/paste restores 1");

            // Move (drag) equivalent: change coordinates + undo restore
            doc.SetTileSelection(new[] { BaseTile() });
            doc.PushUndo();
            int bx = BaseTile().X, by = BaseTile().Y;
            BaseTile().X = bx + cw * 2;
            BaseTile().Y = by + ch;
            doc.Undo();
            var moved = BaseTile();
            Check(moved.X == bx && moved.Y == by, "tile sel: undo restores moved position");
            Check(doc.TileSelectionCount == 0, "tile sel: undo clears stale tile selection");

            // Mutually exclusive with instance selection
            doc.SetTileSelection(new[] { BaseTile() });
            var anyInst = RoomEdit.AllInstances(doc.Room!).First().Inst;
            doc.SelectOnly(anyInst);
            Check(doc.TileSelectionCount == 0 && doc.Selection.Count == 1, "tile sel: instance selection clears tile selection");
            doc.SelectOnly(null);
            Check(doc.TileSelectionCount == 0, "tile sel: cleared");

            // ---------------- Resource picker: any sprite's whole frame as a tile brush / replace the background layer sprite
            doc.ClearTileSelection();
            UndertaleSprite? brushSpr = null;
            foreach (var spr in gd.Sprites)
            {
                if (spr.Textures == null || spr.Textures.Count == 0) continue;
                if (spr.Textures[0]?.Texture == null) continue;
                if (GameData.Name(spr.Name) == "bg_myroom") { brushSpr = spr; break; }
                brushSpr ??= spr;
            }
            Check(brushSpr != null, "asset: found a sprite usable as tile brush");
            if (brushSpr != null)
            {
                var sprBrush = RoomEdit.MakeTileBrush(gd.Data, brushSpr);
                var sprSize = RoomEdit.TileWorldSize(sprBrush);
                Check(ReferenceEquals(sprBrush.SpriteDefinition, brushSpr), "asset: brush uses chosen sprite");
                Check(sprBrush.Tpag != null, "asset: brush has texture page item");
                Check(sprSize.Width >= 1 && sprSize.Height >= 1, "asset: brush cell size >= 1");
                Check(RoomEdit.SameTileSource(sprBrush, RoomEdit.CloneTile(sprBrush)), "asset: cloned brush keeps source");
                doc.PushUndo();
                int painted = RoomEdit.PaintTileCells(gd.Data, tileLayer, sprBrush,
                    new[] { new Point((int)(cw * 5), 0), new Point((int)(cw * 5) + (int)Math.Round(cell.Width), 0) });
                Check(painted == 2, "asset: paint 2 cells with custom sprite brush");
                Check(RoomEdit.AllTiles(doc.Room!).Count() == 3, "asset: room tiles 3 after custom paint");
                doc.Undo();
                Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "asset: undo custom paint restores 1");
            }

            // ---------------- Tile palette: cut a sub-region of a sprite frame as a brush (a large tileset contributes only one cell)
            if (brushSpr != null)
            {
                var tp = brushSpr.Textures![0].Texture!;
                int fw = (int)tp.SourceWidth, fh = (int)tp.SourceHeight;
                int rw = Math.Min(16, fw - 2), rh = Math.Min(12, fh - 3);
                Check(rw >= 1 && rh >= 1, "region: sprite big enough to slice");
                if (rw >= 1 && rh >= 1)
                {
                    var rect = new Rectangle(2, 3, rw, rh);
                    var sub = RoomEdit.MakeTileBrush(gd.Data, brushSpr, rect);
                    Check(sub.SourceX == 2 && sub.SourceY == 3, "region brush: source offset applied");
                    Check((int)sub.Width == rw && (int)sub.Height == rh, "region brush: sub size applied");
                    Check(RoomEdit.SameTileSource(sub, RoomEdit.CloneTile(sub)), "region brush: clone keeps sub source");
                    var clamped = RoomEdit.MakeTileBrush(gd.Data, brushSpr, new Rectangle(fw + 5, fh + 7, 999, 999));
                    Check(clamped.SourceX == fw - 1 && clamped.SourceY == fh - 1, "region brush: origin clamped to frame");
                    Check(clamped.Width == 1 && clamped.Height == 1, "region brush: size clamped to 1");
                    doc.PushUndo();
                    int paintedSub = RoomEdit.PaintTileCells(gd.Data, tileLayer, sub, new[] { new Point((int)(cw * 6), 0) });
                    Check(paintedSub == 1, "region brush: paint 1 cell");
                    Check(RoomEdit.AllTiles(doc.Room!).Count() == 2, "region brush: room tiles 2");
                    doc.Undo();
                    Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "region brush: undo restores 1");
                }
            }

            // ---------------- Tile palette grid: split a whole frame into fixed cells (click a cell to pick a brush)
            {
                var grid = RoomEdit.TilePaletteGrid(200, 520, 16, 16);
                Check(grid.Width == 13 && grid.Height == 33, "palette: grid 13x33 for 200x520 / 16");
                var c00 = RoomEdit.TilePaletteCellRect(200, 520, 16, 16, 0, 0);
                Check(c00 == new Rectangle(0, 0, 16, 16), "palette: first cell rect");
                var lastCell = RoomEdit.TilePaletteCellRect(200, 520, 16, 16, 12, 32);
                Check(lastCell == new Rectangle(192, 512, 8, 8), "palette: last cell clipped to frame edge");
                Check(RoomEdit.TilePaletteCellRect(200, 520, 16, 16, 13, 0) == Rectangle.Empty, "palette: col out of range empty");
                Check(RoomEdit.TilePaletteCellRect(200, 520, 16, 16, 0, 33) == Rectangle.Empty, "palette: row out of range empty");
                Check(RoomEdit.TilePaletteCellRect(200, 520, 16, 16, -1, 0) == Rectangle.Empty, "palette: negative cell empty");
                Check(RoomEdit.TilePaletteCellAt(200, 520, 16, 16, 199, 519) == new Point(12, 32), "palette: hit test last cell");
                Check(RoomEdit.TilePaletteCellAt(200, 520, 16, 16, 16, 16) == new Point(1, 1), "palette: hit test cell boundary");
                Check(RoomEdit.TilePaletteCellAt(200, 520, 16, 16, 200, 0) == new Point(-1, -1), "palette: hit test outside frame");
                Check(RoomEdit.TilePaletteCellRect(200, 520, 0, 0, 3, 4) == new Rectangle(3, 4, 1, 1), "palette: cell size clamped to >=1");
                // Cell larger than the frame: the first cell is clipped to the frame's width/height (200x520 frame + 512 cell → 200x512, not 200x520)
                Check(RoomEdit.TilePaletteCellRect(200, 520, 512, 512, 0, 0) == new Rectangle(0, 0, 200, 512),
                      "palette: cell larger than frame width uses frame width");
                Check(RoomEdit.TilePaletteCellRect(100, 100, 512, 512, 0, 0) == new Rectangle(0, 0, 100, 100),
                      "palette: cell larger than frame uses frame");
                if (brushSpr != null)
                {
                    // Compute the tail cell from the brush sprite's own frame size; do not assume the frame is 200x520 (bg_myroom measures 320x240)
                    var palFrame = brushSpr.Textures![0].Texture!;
                    int pfw = (int)palFrame.SourceWidth, pfh = (int)palFrame.SourceHeight;
                    var palGrid = RoomEdit.TilePaletteGrid(pfw, pfh, 16, 16);
                    var palCell = RoomEdit.TilePaletteCellRect(pfw, pfh, 16, 16, palGrid.Width - 1, palGrid.Height - 1);
                    var palTile = RoomEdit.MakeTileBrush(gd.Data, brushSpr, palCell);
                    Check(palTile.SourceX == palCell.X && palTile.SourceY == palCell.Y, "palette: brush source from cell");
                    Check((int)palTile.Width == palCell.Width && (int)palTile.Height == palCell.Height,
                          "palette: brush size from clipped cell");
                }
            }

            // ---------------- Tile circle/ellipse: pure cell-set functions (Loenn circle/ellipse aligned)
            {
                var cs = new SizeF(16, 16);
                var dot = RoomEdit.TileCellCircle(new Point(0, 0), new Point(0, 0), cs);
                Check(dot.Count == 1 && dot[0] == new Point(0, 0), "circle: zero radius is a single cell");
                var c2 = RoomEdit.TileCellCircle(new Point(0, 0), new Point(32, 0), cs);
                Check(c2.Count == 13, "circle: radius 2 has 13 cells");
                var c2d = RoomEdit.TileCellCircle(new Point(0, 0), new Point(32, 32), cs);
                Check(c2d.Count == 13, "circle: diagonal drag keeps radius");
                var ell = RoomEdit.TileCellEllipse(new Point(0, 0), new Point(64, 32), cs);
                Check(ell.Count == 7, "ellipse: 5x3 bounding box has 7 cells");
                var ellR = RoomEdit.TileCellEllipse(new Point(64, 32), new Point(0, 0), cs);
                Check(ellR.Count == 7 && ellR.All(p => ell.Contains(p)), "ellipse: reversed drag same cells");
                var thinW = RoomEdit.TileCellEllipse(new Point(0, 0), new Point(0, 32), cs);
                Check(thinW.Count == 3 && thinW.All(p => p.X == 0), "ellipse: degenerate width is a line");
                var thinH = RoomEdit.TileCellEllipse(new Point(0, 0), new Point(32, 0), cs);
                Check(thinH.Count == 3 && thinH.All(p => p.Y == 0), "ellipse: degenerate height is a line");

                // Wiring: circle cells handed to the tile API must really land in the room, and be undoable in one step
                var centerCell = new Point(cw * 3, ch * 2);
                var edgeCell = new Point(centerCell.X + cw, centerCell.Y);
                var circleCells = RoomEdit.TileCellCircle(centerCell, edgeCell, cell);
                Check(circleCells.Count == 5, "circle: radius 1 has 5 cells");
                doc.PushUndo();
                int changedCircle = RoomEdit.PaintTileCells(gd.Data, tileLayer, brush, circleCells);
                Check(changedCircle >= 1, "circle: paint cells into room");
                doc.Undo();
                Check(RoomEdit.AllTiles(doc.Room!).Count() == 1, "circle: undo restores 1");
            }

            // ---------------- Room size: goes through SetRoomSize (undo / dirty flag / render cache / clamping)
            {
                var sized = doc.Room!;
                uint oldW = sized.Width, oldH = sized.Height;
                var beforeRender = doc.RenderRoom(sized);
                Check(beforeRender != null && beforeRender.Width == oldW && beforeRender.Height == oldH,
                      "room size: render matches original size");
                Check(doc.SetRoomSize(oldW + 80, oldH + 40), "room size: applied");
                Check(sized.Width == oldW + 80 && sized.Height == oldH + 40, "room size: fields changed");
                var afterRender = doc.RenderRoom(sized);
                Check(afterRender != null && afterRender.Width == oldW + 80 && afterRender.Height == oldH + 40,
                      "room size: render follows new size");
                Check(doc.Dirty, "room size: marks dirty");
                Check(!doc.SetRoomSize(sized.Width, sized.Height), "room size: same size is a no-op");
                Check(doc.SetRoomSize(1, 1), "room size: out-of-range accepted then clamped");
                Check(sized.Width == 16 && sized.Height == 16, "room size: clamped to 16x16");
                var tinyRender = doc.RenderRoom(sized);
                Check(tinyRender != null && tinyRender.Width == 16 && tinyRender.Height == 16, "room size: render 16x16");
                doc.Undo();
                Check(sized.Width == oldW + 80 && sized.Height == oldH + 40, "room size: undo restores 416x280");
                doc.Undo();
                Check(sized.Width == oldW && sized.Height == oldH, "room size: undo restores original");
                var restoredRender = doc.RenderRoom(sized);
                Check(restoredRender != null && restoredRender.Width == oldW && restoredRender.Height == oldH,
                      "room size: render back to original");
            }

// ---------------- Instance align / distribute (Loenn selection align/distribute; bounding box uses image frame × scale)
            {
                List<UndertaleRoom.GameObject> TakeInst(int n) =>
                    RoomEdit.AllInstances(doc.Room!).Select(t => t.Inst).Take(n).ToList();
                List<RectangleF> BoxesOf(List<UndertaleRoom.GameObject> l) =>
                    l.Select(i => doc.InstanceBounds(i)).ToList();

                var s4 = TakeInst(4);
                doc.SelectMany(s4, false);
                var b4 = BoxesOf(s4);
                Check(b4.All(b => b.Width >= 1 && b.Height >= 1), "align: bounds positive");

                // Rotation participates in the bounding box (outer rectangle): a 32-long × 16-wide instance turned 90 degrees swaps width/height with the centre fixed
                {
                    var ri = s4[0];
                    float sx = ri.ScaleX, sy = ri.ScaleY, rr = ri.Rotation;
                    ri.ScaleX = 2f; ri.ScaleY = 1f; ri.Rotation = 0f;
                    var r0 = doc.InstanceBounds(ri);
                    ri.Rotation = 90f;
                    var r90 = doc.InstanceBounds(ri);
                    Check(Math.Abs(r90.Width - r0.Height) <= 1 && Math.Abs(r90.Height - r0.Width) <= 1,
                          "align: rotation-aware bounds (90deg swaps w/h)");
                    Check(Math.Abs((r0.Left + r0.Width / 2f) - (r90.Left + r90.Width / 2f)) <= 1 &&
                          Math.Abs((r0.Top + r0.Height / 2f) - (r90.Top + r90.Height / 2f)) <= 1,
                          "align: rotation keeps bounds center");
                    ri.ScaleX = sx; ri.ScaleY = sy; ri.Rotation = rr;
                }
                float leftTarget = b4.Min(b => b.Left);
                var xBefore = s4.ToDictionary(i => i.InstanceID, i => i.X);
                Check(doc.AlignSelection(EditorDocument.AlignMode.Left) > 0, "align: left moved");
                Check(BoxesOf(TakeInst(4)).All(b => Math.Abs(b.Left - leftTarget) <= 1), "align: left edges equal");
                doc.Undo();
                var xRestored = RoomEdit.AllInstances(doc.Room!).ToDictionary(t => t.Inst.InstanceID, t => t.Inst.X);
                Check(xBefore.All(kv => xRestored.TryGetValue(kv.Key, out int x) && x == kv.Value),
                      "align: undo restores positions");

                doc.SelectMany(TakeInst(3), false);
                var b3 = BoxesOf(TakeInst(3));
                float centerX = (b3.Min(b => b.Left) + b3.Max(b => b.Right)) / 2f;
                Check(doc.AlignSelection(EditorDocument.AlignMode.CenterX) > 0, "align: centerX moved");
                Check(BoxesOf(TakeInst(3)).All(b => Math.Abs(b.Left + b.Width / 2f - centerX) <= 1),
                      "align: centerX centered");
                doc.Undo();

                doc.SelectMany(TakeInst(2), false);
                float rightTarget = BoxesOf(TakeInst(2)).Max(b => b.Right);
                Check(doc.AlignSelection(EditorDocument.AlignMode.Right) > 0, "align: right moved");
                Check(BoxesOf(TakeInst(2)).All(b => Math.Abs(b.Right - rightTarget) <= 1), "align: right edges equal");
                doc.Undo();

                doc.SelectMany(TakeInst(3), false);
                float topTarget = BoxesOf(TakeInst(3)).Min(b => b.Top);
                Check(doc.AlignSelection(EditorDocument.AlignMode.Top) > 0, "align: top moved");
                Check(BoxesOf(TakeInst(3)).All(b => Math.Abs(b.Top - topTarget) <= 1), "align: tops equal");
                doc.Undo();

                doc.SelectMany(TakeInst(2), false);
                float bottomTarget = BoxesOf(TakeInst(2)).Max(b => b.Bottom);
                Check(doc.AlignSelection(EditorDocument.AlignMode.Bottom) > 0, "align: bottom moved");
                Check(BoxesOf(TakeInst(2)).All(b => Math.Abs(b.Bottom - bottomTarget) <= 1), "align: bottoms equal");
                doc.Undo();

                doc.SelectMany(TakeInst(2), false);
                var bcy = BoxesOf(TakeInst(2));
                float centerY = (bcy.Min(b => b.Top) + bcy.Max(b => b.Bottom)) / 2f;
                Check(doc.AlignSelection(EditorDocument.AlignMode.CenterY) > 0, "align: centerY moved");
                Check(BoxesOf(TakeInst(2)).All(b => Math.Abs(b.Top + b.Height / 2f - centerY) <= 1),
                      "align: centerY centered");
                doc.Undo();

                doc.SelectMany(TakeInst(3), false);
                var centersBefore = BoxesOf(TakeInst(3))
                    .Select(b => b.Left + b.Width / 2f).OrderBy(v => v).ToList();
                bool alreadyEven = centersBefore.Count == 3 &&
                                   Math.Abs((centersBefore[1] - centersBefore[0]) -
                                            (centersBefore[2] - centersBefore[1])) <= 2;
                int dxMoved = doc.AlignSelection(EditorDocument.AlignMode.DistributeX);
                Check(dxMoved > 0 || alreadyEven, "align: distributeX moved or already even");
                var cxAfter = BoxesOf(TakeInst(3))
                    .Select(b => b.Left + b.Width / 2f).OrderBy(v => v).ToList();
                Check(Math.Abs((cxAfter[1] - cxAfter[0]) - (cxAfter[2] - cxAfter[1])) <= 2,
                      "align: distributeX equal gaps");
                doc.Undo();

                doc.SelectMany(TakeInst(3), false);
                doc.AlignSelection(EditorDocument.AlignMode.DistributeY);
                doc.Undo();
                Check(RoomEdit.AllInstances(doc.Room!).Count() == baseInstances,
                    $"align: undo leaves {baseInstances} instances");
                doc.ClearSelection();
            }
            var bgSprLayer = doc.Room!.Layers?.FirstOrDefault(l => l.BackgroundData?.Sprite != null);
            Check(bgSprLayer != null, "asset: found background layer with sprite");
            if (bgSprLayer != null)
            {
                var origSpr = bgSprLayer.BackgroundData!.Sprite;
                UndertaleSprite? otherSpr = gd.Sprites.FirstOrDefault(s => !ReferenceEquals(s, origSpr) && s.Textures != null && s.Textures.Count > 0);
                Check(otherSpr != null, "asset: found another sprite for background");
                if (otherSpr != null)
                {
                    Check(doc.SetBackgroundSprite(bgSprLayer, otherSpr), "asset: background sprite updated");
                    Check(ReferenceEquals(bgSprLayer.BackgroundData!.Sprite, otherSpr), "asset: background sprite applied");
                    doc.Undo();
                    Check(ReferenceEquals(bgSprLayer.BackgroundData!.Sprite, origSpr), "asset: undo restores background sprite");
                }
            }

            int baseRooms = gd.Rooms.Count();
            // A new room inherits the current room (withContent=true); the expectation likewise comes from the measured template, not a hard-coded 8/26.
            int inheritedLayers = doc.Room!.Layers?.Count ?? 0;
            int inheritedInstances = RoomEdit.AllInstances(doc.Room!).Count();

            var created = doc.NewRoom("ntl_doc_room", true);
            Check(created != null, "new room returned");
            Check(gd.Rooms.Count() == baseRooms + 1, "new room: count +1");
            Check(ReferenceEquals(doc.Room, created), "new room: became current");
            Check(doc.Room!.Layers?.Count == inheritedLayers, $"new room: layers {inheritedLayers} inherited");
            Check(RoomEdit.AllInstances(doc.Room!).Count() == inheritedInstances,
                $"new room: instances {inheritedInstances} inherited");
            Check(roomsChanged >= 1, "new room: RoomsChanged fired");

            Check(doc.RenameRoom("ntl_doc_renamed"), "rename room");
            Check(doc.RoomName() == "ntl_doc_renamed", "rename room: applied");
            Check(gd.FindRoom("ntl_doc_renamed") != null, "rename room: findable by new name");
            Check(gd.FindRoom("ntl_doc_room") == null, "rename room: old name gone");

            var blank = doc.NewRoom("ntl_doc_blank", false);
            Check(blank != null && RoomEdit.AllInstances(blank!).Count() == 0, "blank room: 0 instances");
            Check(doc.DeleteRoom(), "delete blank room");
            Check(gd.Rooms.Count() == baseRooms + 1, "delete blank: count");

            doc.OpenRoom(created);
            var dup = doc.DuplicateRoom(null);
            Check(dup != null && gd.Rooms.Count() == baseRooms + 2, "duplicate: count +2");
            Check(doc.RoomName(dup).EndsWith("_copy"), "duplicate: default name _copy");

            int layersBefore = doc.Room!.Layers!.Count;
            var nl = doc.AddLayer(false, -30);
            Check(nl != null && doc.Room.Layers.Count == layersBefore + 1, "layer add: count +1");
            Check(nl!.LayerDepth == -30, "layer add: depth -30");
            Check(doc.RenameLayer(nl, "ntl_doc_layer"), "layer rename");
            Check(GameData.Name(nl.LayerName) == "ntl_doc_layer", "layer rename: applied");
            int idx0 = doc.Room.Layers.IndexOf(nl);
            Check(doc.MoveLayer(nl, 1), "layer move down");
            Check(doc.Room.Layers.IndexOf(nl) > idx0, "layer move: index increased");
            Check(doc.MoveLayer(nl, -1), "layer move back up");
            Check(doc.RemoveLayer(nl) && doc.Room.Layers.Count == layersBefore, "layer remove");

            Check(doc.DeleteRoom(), "delete duplicate");
            Check(gd.Rooms.Count() == baseRooms + 1, "delete duplicate: count");
            Check(gd.FindRoom("ntl_doc_renamed") != null, "renamed room survived duplicate delete");
            doc.OpenRoom(created);
            Check(doc.DeleteRoom(), "delete renamed room");
            Check(gd.Rooms.Count() == baseRooms, "back to baseline rooms");

            dst = PrepareOutFile(dst);
            var saveResult = doc.Save(dst);
            Check(saveResult.Ok, "save dst");
            var gd2 = new GameData(dst);
            Check(gd2.Rooms.Count() == baseRooms, "saved reload: rooms");
            Check(gd2.FindRoom("ntl_doc_renamed") == null, "saved reload: no test rooms");
            gd2.Dispose();
            Console.WriteLine(fails == 0 ? "DOCUMENT-TEST PASS" : $"DOCUMENT-TEST FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
        if (args[0] == "mapedit-test")
        {
            // [Testability] --filter <group> runs one group only; --list-groups lists all groups.
            // task 10: --expect-assembly / --allow-stale / --print-contract are for assembly identity checks.
            string? group = null;
            string? expectAssembly = null;
            bool allowStale = false;
            bool printContract = false;
            var pos = new List<string>();
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--list-groups")
                {
                    MapeditSelfTest.ListGroups();
                    return 0;
                }
                if (args[i] == "--filter")
                {
                    if (i + 1 >= args.Length) throw new CliError(2, "--filter is missing the group name");
                    group = args[++i];
                    continue;
                }
                if (args[i] == "--expect-assembly")
                {
                    if (i + 1 >= args.Length) throw new CliError(2, "--expect-assembly is missing the path");
                    expectAssembly = args[++i];
                    continue;
                }
                if (args[i] == "--allow-stale")
                {
                    allowStale = true;
                    continue;
                }
                if (args[i] == "--print-contract")
                {
                    printContract = true;
                    continue;
                }
                pos.Add(args[i]);
            }
            if (pos.Count != 2)
            {
                Console.Error.WriteLine("Usage: ntl-gui.exe mapedit mapedit-test <src data.win> <workDir> [--filter <group> | --list-groups] [--expect-assembly <dll>] [--allow-stale] [--print-contract]");
                throw new CliError(2);
            }
            Console.WriteLine("  src is read-only; fixtures are created only under workDir, which must not be inside the real game root.");
            CheckSuiteSource(pos[0], "MAPEDIT-TEST");
            CheckSuiteWorkDir(pos[1], "MAPEDIT-TEST");
            return MapeditSelfTest.Run(pos[0], pos[1], group, expectAssembly, allowStale, printContract);
        }
        if (args[0] == "default-chapter")
        {
            NoExtra("default-chapter [auto|chapter1..chapter5]", 2);
            string sfile = StartupSettings.DefaultFile;
            if (args.Length > 1)
            {
                string raw = args[1].Trim();
                string lower = raw.ToLowerInvariant();
                bool valid = lower is "auto" or "default" or "last" || StartupSettings.NormalizeChapter(raw) != StartupSettings.AutoChapter;
                if (!valid)
                {
                    throw new CliError(2, "[ERROR] Unrecognized chapter: " + raw + " (available: auto or chapter1..chapter5)");
                }
                var st = StartupSettings.Load(sfile);
                st.DefaultChapter = StartupSettings.NormalizeChapter(raw);
                st.Save(sfile);
                Console.WriteLine("Default startup chapter set to: " + StartupSettings.Describe(st.DefaultChapter) + " (" + st.DefaultChapter + ")");
                Console.WriteLine("Settings file: " + sfile);
                var resolved = StartupSettings.ResolveTarget(GameRootDir(), RecentStore.LastPath);
                Console.WriteLine("Next launch will open: " + resolved.Path + " (source: " + resolved.Source + (resolved.IsBaseline ? ", read-only" : "") + ")");
                return 0;
            }
            PrintStartupState();
            return 0;
        }
        if (args[0] == "chapters")
        {
            NoExtra("chapters", 1);
            PrintChapterTable();
            var resolved = StartupSettings.ResolveTarget(GameRootDir(), RecentStore.LastPath);
            Console.WriteLine();
            Console.WriteLine("Currently resolved target: " + resolved.Path + " (source: " + resolved.Source + (resolved.IsBaseline ? ", read-only" : "") + ")");
            return 0;
        }
        if (args[0] == "dump-code")
        {
            // Argument parsing is left to DumpCode (including --only), so hand over directly.
            return DumpCode.Run(args);
        }
        if (args[0] == "vanilla-scan-test")
        {
            Need("vanilla-scan-test <data.win> [outJson]", 2);
            if (args.Length > 3) NoExtra("vanilla-scan-test <data.win> [outJson]", 3);
            Console.WriteLine("  Read-only: decompile object events, extract global.msg dialogue lines, resolve three-state conditions, parse lang text.");
            CheckSuiteSource(args[1], "VANILLA-SCAN-TEST");
            return VanillaScanSelfTest.Run(args[1], args.Length > 2 ? args[2] : null);
        }
        if (args[0] == "vanilla-scan")
        {
            Need("vanilla-scan <data.win> <object> [room] [x] [y] [outJson]", 3);
            if (args.Length > 7) NoExtra("vanilla-scan <data.win> <object> [room] [x] [y] [outJson]", 7);
            CheckSuiteSource(args[1], "VANILLA-SCAN");
            using var gd = new GameData(args[1]);
            var obj = gd.Data.GameObjects.FirstOrDefault(o => o?.Name?.Content == args[2]);
            if (obj == null)
            {
                Console.WriteLine("Object not found: " + args[2]);
                return 2;
            }
            string roomName = args.Length > 3 ? args[3] : "room_krisroom";
            var room = gd.Data.Rooms.FirstOrDefault(r => r?.Name?.Content == roomName);
            int roomIndex = room != null ? gd.Data.Rooms.IndexOf(room) : -1;
            float sx = float.NaN, sy = float.NaN;   // No coordinates given = unknown (x/y conditions stay ?)
            if (args.Length > 4 && !float.TryParse(args[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sx))
                throw new CliError(2, "x coordinate is not a number: " + args[4]);
            if (args.Length > 5 && !float.TryParse(args[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sy))
                throw new CliError(2, "y coordinate is not a number: " + args[5]);
            var vc = new VanillaCode(gd.Data, Path.GetFullPath(args[1]));
            var info = vc.ScanObject(obj, roomIndex, sx, sy);
            string coordText = (float.IsNaN(sx) || float.IsNaN(sy)) ? "unknown position" : $"{sx},{sy}";
            Console.WriteLine($"VANILLA-SCAN {args[2]} @ {roomName}[{roomIndex}] ({coordText})");
            Console.WriteLine("  " + vc.LangStatus);
            Console.WriteLine($"  events={info.Events.Count} dialogueEvents={info.DialogueEventCount} dialogueLines={info.DialogueLineCount} (readable {info.DisplayableLineCount}; runtime text/control codes {info.RuntimeTextLineCount}) truncated={(info.Events.Any(e => e.Truncated) ? "yes" : "no")} inheritedLines={info.InheritedDialogueLineCount}");
            Console.WriteLine("  Parent object: " + (info.ParentChain.Count > 0 ? string.Join(" → ", info.ParentChain) : "(none)"));
            if (info.InteractionEvent != null)
                Console.WriteLine($"  Interaction event: {info.InteractionEvent.Name}{(info.InteractionEvent.Inherited ? " (inherited from " + info.InteractionEvent.OwnerObject + ")" : "")} dialogueLines={info.InteractionEvent.Lines.Count}");
            int mscLines = info.Events.SelectMany(e => e.Lines).Count(l => l.MscNo > 0);
            int argLines = info.Events.SelectMany(e => e.Lines).Count(l => l.RequiresArgs);
            int unknownTruth = info.Events.SelectMany(e => e.Lines).Count(l => l.Truth == TriTruth.Unknown);
            Console.WriteLine($"  msc lines={mscLines} lines with args={argLines} unknown-condition lines={unknownTruth}");
            foreach (var l in info.Events.SelectMany(e => e.Lines).Where(l => l.Truth != TriTruth.False).Take(30))
            {
                var shown = l.DisplayText;
                var txt = shown.Length > 60 ? shown[..60] + "…" : shown;
                Console.WriteLine($"  [{l.EventName}] msg[{l.MsgIndex}] msc={l.MscNo} truth={l.Truth} cond={(l.Condition.Length > 70 ? l.Condition[..70] + "…" : l.Condition)} :: {txt}");
            }
            if (args.Length > 6)
            {
                var outPath = Path.GetFullPath(args[6]);
                var json = VanillaScanSelfTest.BuildScanJson(vc, info, args[1], roomIndex, sx, sy, roomName);
                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outPath, json + Environment.NewLine, new UTF8Encoding(false));
                Console.WriteLine("  JSON: " + outPath + " (" + json.Length + " chars)");
            }
            return 0;
        }
        if (args[0] == "settings-test")
        {
            Need("settings-test <workDir>", 2);
            NoExtra("settings-test <workDir>", 2);
            CheckSuiteWorkDir(args[1], "SETTINGS-TEST");
            return StartupSettingsSelfTest.Run(args[1]);
        }
        if (args[0] == "record-test")
        {
            NoExtra("record-test", 1);
            return CutsceneRecordingSelfTest.Run();
        }
        if (args[0] == "roomflow")
        {
            // Read-only: prints the flow classification using the left room list's rules (for checking "room classification/order"; writes no files).
            NoExtra("roomflow [data.win]", 2);
            string? data = args.Length > 1 ? args[1] : DefaultBattleDataWin();
            if (string.IsNullOrEmpty(data) || !File.Exists(data))
            {
                Console.Error.WriteLine("[roomflow] data.win does not exist: " + (data ?? "(default backup not found)"));
                return 1;
            }
            using var gd = new GameData(data);
            var rooms = gd.Rooms.ToList();
            var flow = RoomFlow.Build(rooms);
            int mains = flow.Count(e => e.Section == RoomFlowSection.Main);
            int sides = flow.Count(e => e.Section == RoomFlowSection.Side);
            int specials = flow.Count(e => e.Section == RoomFlowSection.Special && !e.IsHeader);
            Console.WriteLine($"[roomflow] {Path.GetFileName(data)}  rooms {rooms.Count}: main {mains} / side {sides} / special {specials}");
            foreach (var e in flow)
            {
                if (e.IsHeader) { Console.WriteLine("[----] " + e.Name); continue; }
                string sec = e.Section == RoomFlowSection.Main ? "main" : e.Section == RoomFlowSection.Side ? "side" : "special";
                Console.WriteLine($"[{sec}] order={e.Order:000} depth={e.Depth} data={e.DataIndex:000}  {e.Name}");
            }
            return 0;
        }
        if (args[0] == "native-tiles-test")
        {
            Need("native-tiles-test <src data.win> <workDir>", 3);
            NoExtra("native-tiles-test <src data.win> <workDir>", 3);
            Console.WriteLine("  src is read-only; fixtures are created only under workDir, which must not be inside the real game root.");
            CheckSuiteSource(args[1], "NATIVE-TILES-TEST");
            CheckSuiteWorkDir(args[2], "NATIVE-TILES-TEST");
            return NativeTilesSelfTest.Run(args[1], args[2]);
        }
        if (args[0] == "resource-browser-test")
        {
            Need("resource-browser-test <data.win>", 2);
            NoExtra("resource-browser-test <data.win>", 2);
            Console.WriteLine("  Read-only: verify the resource browser can list every resource kind (rooms/objects/sprites/backgrounds/fonts/sounds/script code/shaders/sequences/timelines/texture pages/paths).");
            CheckSuiteSource(args[1], "RESOURCE-BROWSER-TEST");
            return ResourceBrowserSelfTest.Run(args[1]);
        }
        if (args[0] == "room-stat")
        {
            Need("room-stat <data.win> <room>", 3);
            NoExtra("room-stat <data.win> <room>", 3);
            var gd = new GameData(args[1]);
            var room = gd.FindRoom(args[2]);
            if (room == null)
            {
                Console.WriteLine($"ROOM-STAT FAIL: room '{args[2]}' not found");
                gd.Dispose();
                throw new CliError(2);
            }
            int legacyTileCount = RoomEdit.AllTiles(room).Count();
            int nativeTileCount = room.Layers?.Sum(l => NativeTiles.CountNonZero(l)) ?? 0;
            Console.WriteLine($"room {GameData.Name(room.Name)} size={room.Width}x{room.Height} layers={room.Layers?.Count ?? 0} " +
                              $"instances={RoomEdit.AllInstances(room).Count()} tiles={legacyTileCount + nativeTileCount} " +
                              $"legacyTiles={legacyTileCount} nativeTiles={nativeTileCount}");
            var instColors = RoomEdit.AllInstances(room)
                .Where(t => t.Inst.Color != 0xFFFFFFFF)
                .GroupBy(t => t.Inst.Color)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key)
                .Select(g => $"#{g.Key & 0xFFFFFF:X6}:{g.Count()}")
                .ToList();
            if (instColors.Count > 0) Console.WriteLine($"  instColor[{string.Join(",", instColors)}]");
            if (room.Layers != null)
            {
                for (int i = 0; i < room.Layers.Count; i++)
                {
                    var l = room.Layers[i];
                    var bg = l.BackgroundData;
                    string extra = bg == null
                        ? ""
                        : $" bg[sprite={GameData.Name(bg.Sprite?.Name)} visible={bg.Visible} tiledH={bg.TiledHorizontally} " +
                          $"tiledV={bg.TiledVertically} stretch={bg.Stretch} color=0x{bg.Color:X8}]";
                    string tileInfo = "";
                    var legacyTiles = l.AssetsData?.LegacyTiles;
                    if (legacyTiles != null && legacyTiles.Count > 0)
                    {
                        var groups = legacyTiles
                            .GroupBy(t => GameData.Name(t.ObjectDefinition?.Name))
                            .OrderByDescending(g => g.Count())
                            .ThenBy(g => g.Key)
                            .Select(g => g.Key + ":" + g.Count());
                        tileInfo = $" tiles={legacyTiles.Count} src[{string.Join(",", groups)}]";
                        var ft = legacyTiles[^1];
                        tileInfo += $" last[w={ft.Width} h={ft.Height} sx={ft.SourceX} sy={ft.SourceY} " +
                                    $"color=0x{ft.Color:X8} scale={ft.ScaleX}x{ft.ScaleY}]";
                    }
                    var native = l.TilesData;
                    if (native != null)
                    {
                        var nbg = native.Background;
                        tileInfo += $" nativeTiles={NativeTiles.CountNonZero(l)} native[bg={GameData.Name(nbg?.Name)} " +
                                    $"grid={native.TilesX}x{native.TilesY} tile={nbg?.GMS2TileWidth}x{nbg?.GMS2TileHeight} " +
                                    $"rows={native.TileData?.Length ?? 0}]";
                    }
                    Console.WriteLine($"  [{i}] {GameData.Name(l.LayerName)} type={l.LayerType} depth={l.LayerDepth} " +
                                      $"offset=({l.XOffset},{l.YOffset}) visible={l.IsVisible}{extra}{tileInfo}");
                }
            }
            gd.Dispose();
            return 0;
        }
        if (args[0] == "room-inst")
        {
            Need("room-inst <data.win> <room>", 3);
            NoExtra("room-inst <data.win> <room>", 3);
            var gd = new GameData(args[1]);
            var room = gd.FindRoom(args[2]);
            if (room == null)
            {
                Console.WriteLine($"ROOM-INST FAIL: room '{args[2]}' not found");
                gd.Dispose();
                throw new CliError(2);
            }
            var list = RoomEdit.AllInstances(room).ToList();
            Console.WriteLine($"room {GameData.Name(room.Name)} instances={list.Count}");
            foreach (var (_, inst) in list)
                Console.WriteLine($"  inst id={inst.InstanceID} x={inst.X} y={inst.Y} " +
                                  $"spr={GameData.Name(inst.ObjectDefinition?.Name)} " +
                                  $"scale={inst.ScaleX}x{inst.ScaleY} color=0x{inst.Color:X8}");
            gd.Dispose();
            return 0;
        }
        if (args[0] == "stress-test")
        {
            Need("stress-test <src data.win> <dst data.win> [room]", 3);
            NoExtra("stress-test <src data.win> <dst data.win> [room]", 4);
            var src = args[1];
            var dst = PrepareOutFile(args[2]);
            string roomName = args.Length > 3 ? args[3] : "room_town_north";
            int fails = 0;
            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
                if (!ok) fails++;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var gd = new GameData(src);
            var room = gd.FindRoom(roomName);
            if (room == null)
            {
                Console.WriteLine("STRESS-TEST FAIL: room '" + roomName + "' not found (use the rooms command to list room names)");
                gd.Dispose();
                return 1;
            }
            int layerCount = room.Layers?.Count ?? 0;
            int inst0 = RoomEdit.AllInstances(room).Count();
            int tiles0 = RoomEdit.AllTiles(room).Count();
            Console.WriteLine($"baseline: {GameData.Name(room.Name)} {room.Width}x{room.Height} layers={layerCount} instances={inst0} tiles={tiles0}");

            sw.Restart();
            using (var bmp = RoomRender.Render(gd, room))
                Check(bmp != null && bmp.Width >= (int)room.Width && bmp.Height >= (int)room.Height,
                      $"render {bmp?.Width}x{bmp?.Height} covers room {room.Width}x{room.Height}");
            Console.WriteLine($"render ms={sw.ElapsedMilliseconds}");

            var layer = RoomEdit.TilesLayer(room);
            var seed = RoomEdit.AllTiles(room).Select(t => t.Tile).FirstOrDefault();
            bool canPaint = layer != null && seed != null;
            if (canPaint) Console.WriteLine("PASS found tile layer and seed tile");
            else Console.WriteLine("SKIP room has no legacy tile layer/seed tiles, skipping tile paint and erase checks (counted as SKIP, not a failure)");
            UndertaleRoom.Tile? brush = canPaint ? RoomEdit.CloneTile(seed!) : null;
            int tiles1 = tiles0, tiles2 = tiles0, painted = 0, erased = 0;
            if (canPaint)
            {
                var cell = RoomEdit.TileWorldSize(brush!);
                int cw = Math.Max(1, (int)Math.Ceiling(cell.Width));
                int ch = Math.Max(1, (int)Math.Ceiling(cell.Height));
                int cols = Math.Min(200, Math.Max(1, (int)room.Width / cw));
                int rows = Math.Min(30, Math.Max(1, (int)room.Height / ch));
                var cells = new List<Point>();
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                        cells.Add(new Point(c, r));
                sw.Restart();
                painted = RoomEdit.PaintTileCells(gd.Data, layer!, brush!, cells);
                sw.Stop();
                tiles1 = RoomEdit.AllTiles(room).Count();
                Console.WriteLine($"paint ms={sw.ElapsedMilliseconds} cells={cells.Count} changed={painted} tiles={tiles1}");
                Check(painted > 0, "paint changed tiles");
                Check(tiles1 > tiles0, $"paint grew tile count ({tiles0} -> {tiles1})");

                sw.Restart();
                erased = RoomEdit.EraseTileCells(layer!, cells.Take(cells.Count / 2).ToList());
                sw.Stop();
                tiles2 = RoomEdit.AllTiles(room).Count();
                Console.WriteLine($"erase ms={sw.ElapsedMilliseconds} changed={erased} tiles={tiles2}");
                Check(erased > 0, "erase changed tiles");
                Check(tiles2 < tiles1, $"erase shrank tile count ({tiles1} -> {tiles2})");
            }

            sw.Restart();
            using (var bmp2 = RoomRender.Render(gd, room)) Check(bmp2.Width >= (int)room.Width, "render after edits");
            Console.WriteLine($"render-after-ms={sw.ElapsedMilliseconds}");

            sw.Restart();
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            using (var fs = File.Create(dst)) UndertaleIO.Write(fs, gd.Data, m => { });
            sw.Stop();
            long size = new FileInfo(dst).Length;
            Console.WriteLine($"save ms={sw.ElapsedMilliseconds} bytes={size}");

            sw.Restart();
            var gd2 = new GameData(dst);
            var room2 = gd2.FindRoom(roomName)!;
            int tiles3 = RoomEdit.AllTiles(room2).Count();
            int inst2 = RoomEdit.AllInstances(room2).Count();
            Console.WriteLine($"reload ms={sw.ElapsedMilliseconds} tiles={tiles3} instances={inst2}");
            Check(tiles3 == tiles2, $"reload tiles {tiles3} == {tiles2}");
            Check(inst2 == inst0, $"reload instances {inst2} == {inst0}");
            Check((room2.Layers?.Count ?? 0) == layerCount, "reload layer count");
            Check(gd2.Data.Rooms.Count == gd.Data.Rooms.Count, "reload room count");
            if (canPaint)
            {
                int sameSize = RoomEdit.AllTiles(room2).Count(t => t.Tile.Width == brush!.Width && t.Tile.Height == brush!.Height);
                Check(sameSize >= painted / 2, $"painted tiles keep source size ({sameSize} >= {painted / 2})");
            }
            gd2.Dispose();
            gd.Dispose();
            Console.WriteLine(fails == 0 ? "STRESS-TEST PASS" : $"STRESS-TEST FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
        if (args[0] == "battle-demo")
        {
            // Generates a deployable sample battle mod (default output is the current directory; never the game root by default).
            NoExtra("battle-demo [data.win] [modsDir] [leaf]", 4);
            string? data = args.Length > 1 ? args[1] : DefaultBattleDataWin();
            if (args.Length > 1 && !File.Exists(args[1]))
            {
                Console.Error.WriteLine("[battle-demo] data.win does not exist: " + args[1] + " (without arguments it looks for the vanilla backup automatically)");
                return 1;
            }
            string modsDir = args.Length > 2 ? args[2] : Path.Combine(Directory.GetCurrentDirectory(), "battle-demo-mods");
            string leaf = args.Length > 3 ? args[3] : "chapter1";
            GameData? gd = null;
            try
            {
                if (data != null && File.Exists(data)) gd = new GameData(data);
                var project = BattleSelfTest.BuildProject(gd, out _);
                project.File.Mod.Leaf = leaf; // Generate into the given chapter's artifacts (default chapter1; real-machine verification can use chapter2 with an existing save)
                var issues = project.Validate(gd);
                foreach (var issue in issues.Take(10)) Console.WriteLine((issue.IsError ? "ERROR " : "WARN  ") + issue.Message);
                if (issues.Any(i => i.IsError)) return 1;
                var result = BattleGenerator.Generate(project, modsDir, gd);
                Console.WriteLine($"generated {result.ModDir}");
                Console.WriteLine($"  gml={result.GmlFiles} objects={result.ObjectFiles} data={result.DataFiles}");
                return 0;
            }
            finally { gd?.Dispose(); }
        }
        if (args[0] == "index-export")
        {
            // Static entity index: exports the whole chapter's "room → instances (object / coordinates / layer / depth / code size)" as JSON.
            // Purpose: obtain room/entity positions instead of "actually playing the game through" — data.win already stores all rooms'
            // instances and coordinates, which MER's RoomEdit.AllInstances reads directly (added 2026-11-18).
            // MER then attaches "dialogue/battle in the object code" to these instances by object name, so it can answer
            // "which entity at which position in which room does this line of dialogue come from".
            NoExtra("index-export <data.win> <out.json> [--with-code]", 4);
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: ntl-gui.exe mapedit index-export <data.win> <out.json> [--with-code]");
                return 2;
            }
            if (!File.Exists(args[1]))
            {
                Console.Error.WriteLine("[index-export] data.win does not exist: " + args[1]);
                return 2;
            }
            using var gdExp = new GameData(args[1]);
            // --with-code: also export each instance's decompiled CreationCode text.
            // Why it is needed: NPCs / readable objects in a room are usually placed with one generic object (e.g. obj_npc_room),
            // and "who this NPC is and what they say" lives entirely in the instance creation code, not in the object table.
            bool withCode = args.Length > 3 && args[3] == "--with-code";
            VanillaCode? vcx = withCode ? new VanillaCode(gdExp.Data, Path.GetFullPath(args[1])) : null;
            var roomsOut = new List<object>();
            int totalInst = 0, totalCode = 0;
            foreach (var room in gdExp.Data.Rooms)
            {
                var insts = new List<object>();
                // Note: legacy rooms hang their instances in the flat room.GameObjects list (not under Layers),
                // and RoomEdit.AllInstances only walks Layers, so it misses them — measured 2026-11-18 on room_town_mid,
                // obj_town_mid_sans_w was missed, which caused "a line of dialogue cannot find its room".
                var all = new List<(UndertaleRoom.Layer? Layer, UndertaleRoom.GameObject Inst)>();
                foreach (var (layer0, inst0) in RoomEdit.AllInstances(room)) all.Add((layer0, inst0));
                if (room.GameObjects != null)
                    foreach (var inst0 in room.GameObjects) all.Add((null, inst0));
                foreach (var (layer, inst) in all)
                {
                    var obj = inst.ObjectDefinition;
                    string objName = obj != null ? GameData.Name(obj.Name) : "";
                    int codeLen = 0;
                    if (inst.CreationCode != null) codeLen += inst.CreationCode.Instructions.Count;
                    if (inst.PreCreateCode != null) codeLen += inst.PreCreateCode.Instructions.Count;
                    totalCode += codeLen;
                    string? codeText = null;
                    if (withCode && inst.CreationCode != null)
                    {
                        try
                        {
                            var t = vcx!.Decompile(inst.CreationCode);
                            if (!string.IsNullOrEmpty(t))
                                codeText = t!.Length > 3000 ? t.Substring(0, 3000) + "\n… (truncated)" : t;
                        }
                        catch (Exception ex)
                        {
                            codeText = "(decompile failed: " + ex.Message + ")";
                        }
                    }
                    insts.Add(new
                    {
                        id = inst.InstanceID,
                        obj = objName,
                        x = inst.X,
                        y = inst.Y,
                        sx = inst.ScaleX,
                        sy = inst.ScaleY,
                        rot = inst.Rotation,
                        color = inst.Color,
                        layer = layer != null ? GameData.Name(layer.LayerName) : "",
                        depth = layer != null ? layer.LayerDepth : 0,
                        codeLen,
                        code = codeText,
                    });
                }
                totalInst += insts.Count;
                roomsOut.Add(new
                {
                    name = GameData.Name(room.Name),
                    index = roomsOut.Count,
                    width = room.Width,
                    height = room.Height,
                    instances = insts,
                });
            }
            var doc = new
            {
                source = args[1],
                roomCount = roomsOut.Count,
                instanceCount = totalInst,
                codeInstructions = totalCode,
                rooms = roomsOut,
            };
            var json = JsonSerializer.Serialize(doc, new JsonSerializerOptions
            {
                WriteIndented = false,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            });
            File.WriteAllText(args[2], json, new UTF8Encoding(false));
            Console.WriteLine("[index-export] rooms=" + roomsOut.Count + " instances=" + totalInst
                + " instanceCodeInstr=" + totalCode + " -> " + args[2]);
            return 0;
        }
        if (args[0] == "room-probe")
        {
            // Read-only probe: prints a room's header fields and instance/tile counts (to verify roomPatches really made it into the output data.win).
            NoExtra("room-probe <data.win> <roomName> [instanceId]", 4);
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: ntl-gui.exe mapedit room-probe <data.win> <roomName>");
                return 2;
            }
            if (!File.Exists(args[1]))
            {
                Console.Error.WriteLine("[room-probe] data.win does not exist: " + args[1]);
                return 2;
            }
            using var probe = new GameData(args[1]);
            var probed = probe.Data.Rooms.FirstOrDefault(r => GameData.Name(r.Name) == args[2]);
            if (probed == null)
            {
                Console.WriteLine("ROOM-PROBE MISSING " + args[2]);
                return 1;
            }
            Console.WriteLine("room=" + args[2]
                + " width=" + probed.Width + " height=" + probed.Height
                + " speed=" + probed.Speed
                + " layers=" + (probed.Layers?.Count ?? 0)
                + " instances=" + RoomEdit.AllInstances(probed).Count()
                + " tiles=" + RoomEdit.AllTiles(probed).Count());
            // Layer detail (to verify roomPatches' layersAdd/LayersRemove / a new room's initial layers landed in the output).
            if (probed.Layers != null)
                foreach (var l in probed.Layers)
                {
                    string kind = l.LayerType.ToString();
                    int inst = l.InstancesData?.Instances?.Count ?? 0;
                    int leg = l.AssetsData?.LegacyTiles?.Count ?? 0;
                    string tiles = "-";
                    if (l.TilesData?.TileData != null)
                    {
                        int nz = 0;
                        foreach (var row in l.TilesData.TileData)
                            if (row != null) foreach (var v in row) if ((v & NativeTiles.IndexMask) != 0) nz++;
                        tiles = nz + "/" + (l.TilesData.TilesX * l.TilesData.TilesY)
                            + (l.TilesData.Background != null ? ":" + GameData.Name(l.TilesData.Background.Name) : "");
                    }
                    Console.WriteLine("  layer=\"" + GameData.Name(l.LayerName) + "\" type=" + kind
                        + " depth=" + l.LayerDepth + " visible=" + l.IsVisible
                        + " instances=" + inst + " legacy=" + leg + " tiles=" + tiles);
                }
            if (args.Length > 3)
            {
                // Optional 3rd argument: print fields by instance ID (to verify roomPatches' instancesModify/Add really landed in the output).
                uint wantId = uint.Parse(args[3]);
                var found = RoomEdit.AllInstances(probed).FirstOrDefault(i => i.Inst.InstanceID == wantId);
                if (found.Inst == null)
                {
                    Console.WriteLine("instance " + wantId + " MISSING");
                    return 1;
                }
                var inst = found.Inst;
                Console.WriteLine("instance " + wantId + " object=" + GameData.Name(inst.ObjectDefinition?.Name)
                    + " x=" + inst.X + " y=" + inst.Y
                    + " sx=" + inst.ScaleX + " sy=" + inst.ScaleY
                    + " rot=" + inst.Rotation + " color=" + inst.Color
                    + " layer=" + GameData.Name(found.Layer?.LayerName));
                return 0;
            }
            return 0;
        }
        if (args[0] == "battle-test")
        {
            // Battle editor offline self-test: config validation -> sidecar round trip -> generate mod -> output structure assertions.
            NoExtra("battle-test [data.win] [outDir]", 3);
            string? data;
            if (args.Length > 1)
            {
                if (!File.Exists(args[1]))
                {
                    Console.Error.WriteLine("[battle-test] data.win does not exist: " + args[1] + " (without arguments it looks for the vanilla backup automatically)");
                    return 1;
                }
                data = args[1];
            }
            else data = DefaultBattleDataWin();
            string? outDir = args.Length > 2 ? args[2] : null;
            return BattleSelfTest.Run(data, outDir);
        }
        if (args[0] == "manifest-test")
        {
            // mods.json whole-package manifest: scan -> validate -> save/reload -> duplicate id detection (default output is the current directory, never the game root).
            NoExtra("manifest-test [modsDir] [outJson]", 3);
            string modsDir = args.Length > 1 ? args[1] : Path.Combine(GameRootDir(), "Neutraled", "mods");
            string outJson = args.Length > 2 ? args[2] : Path.Combine(Directory.GetCurrentDirectory(), "manifest-test.json");
            int fails = 0;
            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
                if (!ok) fails++;
            }
            var scanned = ModsManifestDialog.ScanMods(modsDir);
            Check(scanned.Mods.Count > 0, $"scan: scanned {modsDir} and found {scanned.Mods.Count} mods");
            var ids = scanned.Mods.Select(m => m.Id).ToList();
            Check(ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Count, "scan: scan results have unique ids");
            var errors = ModsManifestDialog.Validate(scanned);
            Check(errors.Count == 0, $"validate: manifest of the real mods directory has no errors ({errors.Count})");
            try
            {
                ModsManifestDialog.SaveTo(scanned, outJson);
                Check(File.Exists(outJson), "save: manifest written to disk");
                var reload = ModsManifestDialog.LoadFromFile(outJson);
                Check(reload.Mods.Count == scanned.Mods.Count, $"reload: entry count matches ({reload.Mods.Count}/{scanned.Mods.Count})");
                Check(reload.Mods.Any(m => !string.IsNullOrWhiteSpace(m.Id) && m.Dependencies != null), "reload: dependency list is not null");
                ModsManifestDialog.SaveTo(scanned, outJson);
                Check(File.Exists(outJson + ".bak"), "save: second save creates a .bak backup");
                var dup = new ModsManifestDialog.ManifestFile
                {
                    Mods =
                    {
                        new ModsManifestDialog.ManifestMod { Id = "dup.mod" },
                        new ModsManifestDialog.ManifestMod { Id = "dup.mod" },
                        new ModsManifestDialog.ManifestMod { Id = "" },
                    },
                };
                var dupErrors = ModsManifestDialog.Validate(dup);
                Check(dupErrors.Count >= 2, $"validate: duplicate id / missing id detected ({dupErrors.Count} entries)");
            }
            finally
            {
                try { if (File.Exists(outJson)) File.Delete(outJson); } catch { }
                try { if (File.Exists(outJson + ".bak")) File.Delete(outJson + ".bak"); } catch { }
            }
            Console.WriteLine(fails == 0 ? "MANIFEST-TEST PASS" : $"MANIFEST-TEST FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
        if (args[0] == "install-ntlmod")
        {
            // .ntlmod install loop: extract to Neutraled/mods/<id>/<author>/<leaf> (same layout as builder --mod-install).
            Need("install-ntlmod <gameRoot> <package.ntlmod> [leaf]", 3);
            NoExtra("install-ntlmod <gameRoot> <package.ntlmod> [leaf]", 4);
            string? leafHint = args.Length > 3 ? args[3] : null;
            var res = NtlmodInstaller.Install(args[1], args[2], leafHint);
            Console.WriteLine("[install-ntlmod] " + res.Message);
            return res.Ok ? 0 : 1;
        }
        if (args[0] == "structure-test")
        {
            Need("structure-test <src data.win> <dst data.win>", 3);
            NoExtra("structure-test <src data.win> <dst data.win>", 3);
            var src = args[1];
            var dst = args[2];
            int fails = 0;
            void Check(bool ok, string label)
            {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
                if (!ok) fails++;
            }
            static void WriteFile(GameData g, string path)
            {
                path = PrepareOutFile(path);
                using var fs = File.Create(path);
                UndertaleIO.Write(fs, g.Data, m => { });
            }
            static string LName(UndertaleRoom.Layer l) => GameData.Name(l.LayerName);

            var gd = new GameData(src);
            var room = gd.FindRoom("room_krisroom")!;
            int baseRooms = gd.Data.Rooms.Count;
            int baseOrder = gd.Data.GeneralInfo?.RoomOrder?.Count ?? -1;
            int baseLayers = room.Layers!.Count;
            int baseInst = RoomEdit.AllInstances(room).Count();
            int baseTiles = RoomEdit.AllTiles(room).Count();
            Console.WriteLine($"baseline: rooms={baseRooms} order={baseOrder} layers={baseLayers} instances={baseInst} tiles={baseTiles}");

            // ---------------- 1) duplicate room
            var dup = RoomEdit.DuplicateRoom(gd.Data, room);
            string dupName = GameData.Name(dup.Name);
            Console.WriteLine($"duplicated -> {dupName}");
            Check(gd.Data.Rooms.Count == baseRooms + 1, $"duplicate: Rooms {gd.Data.Rooms.Count} == {baseRooms + 1}");
            Check(baseOrder < 0 || gd.Data.GeneralInfo!.RoomOrder!.Count == baseOrder + 1, "duplicate: RoomOrder +1");
            Check(dup.Layers!.Count == baseLayers, $"duplicate: layers {dup.Layers!.Count} == {baseLayers}");
            Check(RoomEdit.AllInstances(dup).Count() == baseInst, $"duplicate: instances {RoomEdit.AllInstances(dup).Count()} == {baseInst}");
            Check(RoomEdit.AllTiles(dup).Count() == baseTiles, $"duplicate: tiles {RoomEdit.AllTiles(dup).Count()} == {baseTiles}");
            Check(dup.GameObjects!.Count == baseInst, $"duplicate: flat GameObjects {dup.GameObjects!.Count} == {baseInst}");
            bool layersSame = true;
            for (int i = 0; i < baseLayers; i++)
            {
                var a = room.Layers![i];
                var b = dup.Layers![i];
                if (LName(a) != LName(b) || a.LayerType != b.LayerType || a.LayerDepth != b.LayerDepth) layersSame = false;
            }
            Check(layersSame, "duplicate: layer names/types/depths match");
            var origIds = new HashSet<uint>(RoomEdit.AllInstances(room).Select(x => x.Inst.InstanceID));
            Check(RoomEdit.AllInstances(dup).All(x => !origIds.Contains(x.Inst.InstanceID)), "duplicate: instance ids disjoint from original");
            var origTileIds = new HashSet<uint>(RoomEdit.AllTiles(room).Select(x => x.Tile.InstanceID));
            Check(RoomEdit.AllTiles(dup).All(x => !origTileIds.Contains(x.Tile.InstanceID)), "duplicate: tile ids disjoint from original");
            WriteFile(gd, dst);
            Console.WriteLine($"written {dst} {new FileInfo(dst).Length} B (src {new FileInfo(src).Length} B)");

            // ---------------- 2) reload + delete duplicate
            var gd2 = new GameData(dst);
            var dup2 = gd2.FindRoom(dupName);
            Check(dup2 != null, "reload: duplicated room present");
            if (dup2 != null)
            {
                Check(dup2.Layers!.Count == baseLayers, $"reload: layers {dup2.Layers!.Count} == {baseLayers}");
                Check(RoomEdit.AllInstances(dup2).Count() == baseInst, $"reload: instances {RoomEdit.AllInstances(dup2).Count()} == {baseInst}");
                Check(RoomEdit.AllTiles(dup2).Count() == baseTiles, $"reload: tiles {RoomEdit.AllTiles(dup2).Count()} == {baseTiles}");
                Check(dup2.CheckLayersDepthOrder(), "reload: layers sorted by depth");
                var orig2 = gd2.FindRoom("room_krisroom")!;
                Check(RoomEdit.AllInstances(orig2).Count() == baseInst, "reload: original room instances intact");
                Check(RoomEdit.DeleteRoom(gd2.Data, dup2), "delete: duplicate removed");
                WriteFile(gd2, dst + ".del.win");
                var gd3 = new GameData(dst + ".del.win");
                Check(gd3.Data.Rooms.Count == baseRooms, $"delete reload: rooms {gd3.Data.Rooms.Count} == {baseRooms}");
                Check(gd3.FindRoom(dupName) == null, "delete reload: duplicate gone");
                Check(baseOrder < 0 || gd3.Data.GeneralInfo!.RoomOrder!.Count == baseOrder, "delete reload: RoomOrder back");

                // ---------------- 3) blank room + layer management
                var tmpl = gd3.FindRoom("room_krisroom")!;
                var blank = RoomEdit.CreateBlankRoom(gd3.Data, tmpl);
                string blankName = GameData.Name(blank.Name);
                Console.WriteLine($"blank room -> {blankName}");
                Check(blank.Layers!.Count == baseLayers, $"blank: layers {blank.Layers!.Count} == {baseLayers}");
                Check(RoomEdit.AllInstances(blank).Count() == 0, "blank: 0 instances");
                Check(RoomEdit.AllTiles(blank).Count() == 0, "blank: 0 tiles");
                Check(blank.GameObjects!.Count == 0, "blank: 0 flat GameObjects");
                var instLayer = RoomEdit.AddInstanceLayer(gd3.Data, blank, "Test_Instances", -30);
                var tileLayer = RoomEdit.AddTileLayer(gd3.Data, blank, "Test_Tiles", 14999);
                Check(blank.Layers!.Count == baseLayers + 2, $"layer add: {blank.Layers!.Count} == {baseLayers + 2}");
                Check(blank.Layers.Contains(instLayer) && blank.Layers.Contains(tileLayer), "layer add: both registered");
                Check(blank.CheckLayersDepthOrder(), "layer add: order sorted");
                Check(blank.Layers![0] == instLayer, "layer add: depth -30 is front-most");
                RoomEdit.RenameLayer(gd3.Data, instLayer, "Renamed_Instances");
                string blankName2 = blankName + "_r";
                RoomEdit.RenameRoom(gd3.Data, blank, blankName2);
                Check(blank.Layers![0] == instLayer && LName(instLayer) == "Renamed_Instances", "layer rename: applied");
                var firstLayer = blank.Layers![0];
                Check(RoomEdit.MoveLayer(blank, firstLayer, +1), "layer move: moved down one");
                Check(blank.Layers![1] == firstLayer, "layer move: now at index 1");
                Check(blank.CheckLayersDepthOrder(), "layer move: order still sorted");
                Check(RoomEdit.MoveLayer(blank, firstLayer, -1), "layer move: moved back up");
                Check(blank.Layers![0] == firstLayer, "layer move: back at index 0");
                int beforeRemove = blank.Layers.Count;
                Check(RoomEdit.RemoveLayer(blank, tileLayer), "layer remove: tile layer removed");
                Check(blank.Layers.Count == beforeRemove - 1 && !blank.Layers.Contains(tileLayer), "layer remove: count back");
                WriteFile(gd3, dst + ".struct.win");
                Console.WriteLine($"written {dst}.struct.win {new FileInfo(dst + ".struct.win").Length} B");
                var gd4 = new GameData(dst + ".struct.win");
                var b4 = gd4.FindRoom(blankName2);
                Check(b4 != null, "struct reload: blank room present");
                if (b4 != null)
                {
                    Check(b4.Layers!.Count == baseLayers + 1, $"struct reload: layers {b4.Layers!.Count} == {baseLayers + 1}");
                    Check(b4.Layers.Any(l => LName(l) == "Renamed_Instances"), "struct reload: renamed layer present");
                    Check(b4.Layers.All(l => LName(l) != "Test_Tiles"), "struct reload: removed layer gone");
                    Check(b4.Layers[0] != null && LName(b4.Layers[0]) == "Renamed_Instances", "struct reload: layer order preserved");
                    Check(b4.CheckLayersDepthOrder(), "struct reload: layer order valid");
                    Check(RoomEdit.AllInstances(b4).Count() == 0, "struct reload: still empty");
                    Check(RoomEdit.DeleteRoom(gd4.Data, b4), "delete: blank room removed");
                    WriteFile(gd4, dst + ".struct.del.win");
                    var gd5 = new GameData(dst + ".struct.del.win");
                    Check(gd5.Data.Rooms.Count == baseRooms, $"final: rooms {gd5.Data.Rooms.Count} == {baseRooms}");
                    Check(gd5.FindRoom(blankName2) == null, "final: blank room gone");
                }
            }
            Console.WriteLine(fails == 0 ? "STRUCTURE-TEST PASS" : $"STRUCTURE-TEST FAIL ({fails} failed)");
            return fails == 0 ? 0 : 1;
        }
        if (args[0] == "render")
        {
            Need("render <data.win> <room> [scale] [out.png]", 3);
            NoExtra("render <data.win> <room> [scale] [out.png]", 5);
            var gd = new GameData(args[1]);
            var room = ResolveRoom(gd.Data.Rooms, args[2]);
            int scale = 1;
            if (args.Length > 3)
            {
                if (!int.TryParse(args[3], out scale))
                {
                    Console.Error.WriteLine("[ERROR] scale must be an integer (e.g. 1 / 2 / 4): " + args[3]);
                    return 2;
                }
                int clamped = Math.Clamp(scale, 1, 8);
                if (clamped != scale)
                    Console.Error.WriteLine("[INFO] scale " + scale + " is out of range 1..8, rendering with " + clamped + "");
                scale = clamped;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var bmp = RoomRender.Render(gd, room, scale);
            string outPath;
            if (args.Length > 4)
            {
                outPath = args[4];
                var outFull = Path.GetFullPath(outPath);
                if (Directory.Exists(outFull))
                    outPath = Path.Combine(outFull, "render-" + GameData.Name(room.Name) + ".png");
            }
            else
            {
                outPath = Path.Combine(Directory.GetCurrentDirectory(), "render-" + GameData.Name(room.Name) + ".png");
            }
            outPath = PrepareOutFile(outPath);
            bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine($"rendered {GameData.Name(room.Name)} {room.Width}x{room.Height} scale={scale} -> {outPath} ({new FileInfo(outPath).Length} B) in {sw.ElapsedMilliseconds} ms, layers={room.Layers?.Count}");
            return 0;
        }
        if (args[0] == "asset-clone-test")
        {
            Need("asset-clone-test <data.win> <room>", 3);
            NoExtra("asset-clone-test <data.win> <room>", 3);
            var gd = new GameData(args[1]);
            var room = ResolveRoom(gd.Data.Rooms, args[2]);
            try
            {
                int CountAssets(UndertaleRoom.Layer l, string kind) => kind switch
                {
                    "sprite" => l.AssetsData?.Sprites?.Count ?? 0,
                    "nine" => l.AssetsData?.NineSlices?.Count ?? 0,
                    "legacy" => l.AssetsData?.LegacyTiles?.Count ?? 0,
                    "seq" => l.AssetsData?.Sequences?.Count ?? 0,
                    "particles" => l.AssetsData?.ParticleSystems?.Count ?? 0,
                    "text" => l.AssetsData?.TextItems?.Count ?? 0,
                    _ => 0,
                };
                var srcLayers = room.Layers?.ToList() ?? new List<UndertaleRoom.Layer>();
                var srcCounts = srcLayers.Select(l => (Sprite: CountAssets(l, "sprite"), Nine: CountAssets(l, "nine"),
                    Legacy: CountAssets(l, "legacy"), Seq: CountAssets(l, "seq"), Particles: CountAssets(l, "particles"), Text: CountAssets(l, "text"),
                    Native: NativeTiles.CountNonZero(l))).ToList();
                var copy = RoomEdit.DuplicateRoom(gd.Data, room, "zz_asset_clone_test");
                int fails = 0;
                void Check(bool ok, string label)
                {
                    Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
                    if (!ok) fails++;
                }
                var copyLayers = copy.Layers?.ToList() ?? new List<UndertaleRoom.Layer>();
                Check(copyLayers.Count == srcLayers.Count, $"layers {copyLayers.Count} == {srcLayers.Count}");
                for (int i = 0; i < Math.Min(copyLayers.Count, srcLayers.Count); i++)
                {
                    var a = srcLayers[i];
                    var b = copyLayers[i];
                    var expected = srcCounts[i];
                    var actual = (Sprite: CountAssets(b, "sprite"), Nine: CountAssets(b, "nine"), Legacy: CountAssets(b, "legacy"),
                        Seq: CountAssets(b, "seq"), Particles: CountAssets(b, "particles"), Text: CountAssets(b, "text"),
                        Native: NativeTiles.CountNonZero(b));
                    var name = GameData.Name(a.LayerName);
                    Check(expected == actual, $"{name}: counts {expected} == {actual}");
                    if (a.AssetsData?.Sprites != null && b.AssetsData?.Sprites != null)
                    {
                        for (int j = 0; j < Math.Min(a.AssetsData.Sprites.Count, b.AssetsData.Sprites.Count); j++)
                        {
                            var x = a.AssetsData.Sprites[j];
                            var y = b.AssetsData.Sprites[j];
                            Check(!ReferenceEquals(x, y) && ReferenceEquals(x.Sprite, y.Sprite) &&
                                  x.X == y.X && x.Y == y.Y && x.ScaleX == y.ScaleX && x.ScaleY == y.ScaleY &&
                                  x.Rotation == y.Rotation && x.Color == y.Color && x.FrameIndex == y.FrameIndex,
                                $"{name}: sprite[{j}] deep-copied {GameData.Name(x.Name)}");
                        }
                    }
                    if (a.TilesData?.TileData != null && b.TilesData?.TileData != null)
                    {
                        bool nativeSame = !ReferenceEquals(a.TilesData.TileData, b.TilesData.TileData);
                        bool nativeValues = a.TilesData.TileData.Length == b.TilesData.TileData.Length;
                        if (nativeValues)
                        {
                            for (int y = 0; y < a.TilesData.TileData.Length && nativeValues; y++)
                            {
                                if (!ReferenceEquals(a.TilesData.TileData[y], b.TilesData.TileData[y]) &&
                                    a.TilesData.TileData[y].SequenceEqual(b.TilesData.TileData[y])) continue;
                                nativeValues = false;
                            }
                        }
                        Check(nativeSame && nativeValues, $"{name}: native TileData deep-copied ({expected.Native} non-zero)");
                    }
                }
                Console.WriteLine($"ASSET-CLONE-TEST {(fails == 0 ? "PASS" : "FAIL (" + fails + ")")} room={GameData.Name(room.Name)} layers={copyLayers.Count} sprites={srcCounts.Sum(c => c.Sprite)} nine={srcCounts.Sum(c => c.Nine)} nativeTiles={srcCounts.Sum(c => c.Native)}");
                return fails == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ASSET-CLONE-TEST FAIL: " + ex);
                return 1;
            }
        }
        if (args[0] == "render-stats")
        {
            Need("render-stats <data.win> <room> [scale] [out.json]", 3);
            NoExtra("render-stats <data.win> <room> [scale] [out.json]", 5);
            var gd = new GameData(args[1]);
            var room = ResolveRoom(gd.Data.Rooms, args[2]);
            int scale = 1;
            if (args.Length > 3 && !int.TryParse(args[3], out scale))
            {
                Console.Error.WriteLine("[ERROR] scale must be an integer (e.g. 1 / 2 / 4): " + args[3]);
                return 2;
            }
            scale = Math.Clamp(scale, 1, 8);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var stats = RenderStats.Run(gd, room, scale);
            Console.WriteLine(RenderStats.Format(stats));
            Console.WriteLine($"render-stats done in {sw.ElapsedMilliseconds} ms");
            if (args.Length > 4)
            {
                var outJson = PrepareOutFile(args[4]);
                File.WriteAllText(outJson, System.Text.Json.JsonSerializer.Serialize(stats, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), System.Text.Encoding.UTF8);
                Console.WriteLine("json -> " + outJson);
            }
            return 0;
        }
        if (args[0] == "save-roundtrip")
        {
            Need("save-roundtrip <src data.win> <dst data.win>", 3);
            NoExtra("save-roundtrip <src data.win> <dst data.win>", 3);
            var srcPath = args[1];
            var dstPath = PrepareOutFile(args[2]);
            var gd = new GameData(srcPath);
            using var doc = new EditorDocument(gd, srcPath);
            var saved = doc.Save(dstPath);
            if (!saved.Ok)
            {
                Console.Error.WriteLine("SAVE-ROUNDTRIP FAIL: " + saved.Error);
                return 1;
            }
            static string Hash(string p)
            {
                using var fs = File.OpenRead(p);
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
            }
            string hs = Hash(srcPath), hd = Hash(dstPath);
            bool same = string.Equals(hs, hd, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"SAVE-ROUNDTRIP src={hs} dst={hd} bytes {new FileInfo(srcPath).Length}/{new FileInfo(dstPath).Length} match={same}");
            return same ? 0 : 1;
        }
        if (args[0] == "roundtrip")
        {
            Need("roundtrip <src data.win> <dst data.win>", 3);
            NoExtra("roundtrip <src data.win> <dst data.win>", 3);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var data = Load(args[1]);
            Console.WriteLine($"loaded {sw.ElapsedMilliseconds} ms");
            var outPath = PrepareOutFile(args[2]);
            using (var fs = File.Create(outPath)) UndertaleIO.Write(fs, data, m => { });
            Console.WriteLine($"written {outPath} {new FileInfo(outPath).Length} B in {sw.ElapsedMilliseconds} ms (src {new FileInfo(args[1]).Length} B)");
            var sw2 = System.Diagnostics.Stopwatch.StartNew();
            var data2 = Load(outPath);
            Console.WriteLine($"reloaded in {sw2.ElapsedMilliseconds} ms: rooms={data2.Rooms.Count} sprites={data2.Sprites.Count} objects={data2.GameObjects.Count}");
            for (int i = 0; i < Math.Min(5, data2.Rooms.Count); i++)
            {
                var r1 = data.Rooms[i]; var r2 = data2.Rooms[i];
                Console.WriteLine($"  room[{i}] {r2.Name?.Content} {r2.Width}x{r2.Height} layers={r2.Layers?.Count} (orig layers={r1.Layers?.Count})");
            }
            return 0;
        }
        if (args[0] == "texture")
        {
            Need("texture <data.win> <outDir>", 3);
            NoExtra("texture <data.win> <outDir>", 3);
            var data = Load(args[1]);
            var outDir = PrepareOutDir(args[2]);
            foreach (var (t, i) in data.EmbeddedTextures.Select((t, i) => (t, i)).Take(8))
            {
                var img = t.TextureData?.Image;
                Console.WriteLine($"tex[{i}] {t.Name?.Content} {t.TextureWidth}x{t.TextureHeight} texData={t.TextureData?.Width}x{t.TextureData?.Height} fmt={img?.Format}");
                if (img != null)
                {
                    var fn = Path.Combine(outDir, $"tex{i}.png");
                    using (var fs = File.Create(fn)) img.SavePng(fs);
                    Console.WriteLine("   saved " + fn + " " + new FileInfo(fn).Length + " B");
                }
            }
            return 0;
        }
        Console.Error.WriteLine("[ERROR] Unknown command: " + args[0]);
        Console.Error.WriteLine("  " + UsageHint);
        return 2;
    }

    /// <summary>Game root: environment variable first, then common install locations, finally the current directory (for CLI demo generation).</summary>
    private static string GameRootDir()
    {
        var env = Environment.GetEnvironmentVariable("DELTARUNE_DIR");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env!, "DELTARUNE.exe"))) return env!;
        foreach (var c in new[] { @"E:\steam\steamapps\common\DELTARUNE", @"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE", @"D:\SteamLibrary\steamapps\common\DELTARUNE" })
            if (File.Exists(Path.Combine(c, "DELTARUNE.exe"))) return c;
        return Directory.GetCurrentDirectory();
    }

    /// <summary>battle-test defaults to the vanilla ch1 backup (read-only), and skips resource-name verification when it cannot be found.</summary>
    private static string? DefaultBattleDataWin()
    {
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("DELTARUNE_DIR");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env!);
        candidates.Add(@"E:\steam\steamapps\common\DELTARUNE");
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE");
        candidates.Add(@"D:\SteamLibrary\steamapps\common\DELTARUNE");
        var root = GameRootDir();
        if (!candidates.Contains(root, StringComparer.OrdinalIgnoreCase)) candidates.Add(root);
        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            var p = Path.Combine(c, "backup", "chapter1_windows", "data.win");
            if (File.Exists(p)) return p;
        }
        return null;
    }
}