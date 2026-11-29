using System.Reflection;
using System.Text.Json;

namespace Neutraled.Builder;

/// <summary>Path probing and general utilities (no hard-coded paths, release-friendly).</summary>
public static class Paths
{
        /// <summary>Walks up from the current exe to find the game root (containing DELTARUNE.exe and chapter directories chapter1_&lt;platform suffix&gt;).
        /// Cross-platform: the suffix may be windows / linux / unix / macos; all four are recognized.</summary>
    public static string DetectGameRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DELTARUNE.exe")) && HasChapterDir(dir.FullName))
                return dir.FullName;
            dir = dir.Parent;
        }
                // fallback: walk up from the exe to find the parent directory of Neutraled
        dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir != null; i++)
        {
            if (string.Equals(dir.Name, "Neutraled", StringComparison.OrdinalIgnoreCase))
                return dir.Parent?.FullName ?? dir.FullName;
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

        /// <summary>Path of the current executable. ★ Since v1.1.0 this project has only one user exe (ntl-gui.exe),
        /// so "launching another builder" (watcher process / parallel deploy workers / GUI forwarding to CLI) always points at **itself**.
        /// Dev layout compatibility: with `dotnet run` / `dotnet ntl-gui.dll`, ProcessPath is dotnet.exe,
        /// in which case it falls back to the apphost in the same directory (ntl-gui.exe).</summary>
    public static string SelfExe
    {
        get
        {
            var p = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(p) &&
                !Path.GetFileNameWithoutExtension(p).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                return p;
            var apphost = Path.Combine(AppContext.BaseDirectory, "ntl-gui.exe");
            return File.Exists(apphost) ? apphost : (p ?? apphost);
        }
    }

        /// <summary>Neutraled root directory (Neutraled/ under the game root).</summary>
    public static string ModsRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "mods");

    public static string DistRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "dist");

    public static string NeutraledRoot(string gameRoot) => Path.Combine(gameRoot, "Neutraled");

        /// <summary>Profile directory (Neutraled/profiles).</summary>
    public static string ProfilesRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "profiles");

        /// <summary>Per-mod version snapshot directory (Neutraled/snapshots/&lt;modId&gt;/&lt;version&gt;).</summary>
    public static string SnapshotsRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "snapshots");

        /// <summary>Whole-game restore point directory (Neutraled/restore).</summary>
    public static string RestoreRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "restore");

        /// <summary>Plugin directory (Neutraled/plugins).</summary>
    public static string PluginsRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "plugins");

        /// <summary>Theme directory (Neutraled/themes).</summary>
    public static string ThemesRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "themes");

        /// <summary>External language pack directory (Neutraled/lang).</summary>
    public static string LangRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "lang");

        /// <summary>Download queue temporary directory (Neutraled/dl).</summary>
    public static string DownloadsRoot(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "dl");

        /// <summary>Path of Neutraled/config.json (all settings are read and written in ConfigFile).</summary>
    public static string ConfigPath(string gameRoot) => Path.Combine(NeutraledRoot(gameRoot), "config.json");

        /// <summary>Save-area mirror path: %LOCALAPPDATA%\DELTARUNE\Neutraled\config.json (returns null when the game has never created a save area).
        /// ★ Why it is needed (evidence from a real-machine probe on 2026-09-27): root-stage output (the game's own launcher data.win) has the GameMaker file sandbox —
        ///   **writing** a bundle path lands in the save area <game_save_id>; when **reading** a bundle path, it is shadowed by a file of the same name if one exists in the save area
        ///   (shadowing is per file: within the same run, reading Neutraled/mods/ still gets the real bundle, because the save area has no mods directory).
        ///   Chapter output (chapterN_windows/data.win) has no sandbox and uses the copy under the game root directly ⇒ the same config would be read as two different sets in the two stages
        ///   (language / skip switches differ between the chapter selector and inside a chapter).
        ///   The game side already "reads both, writes both" (api/ntl_config_paths.gml / ntl_config_load.gml); this mirror makes
        ///   CLI/GUI changes **immediately** visible to the root stage (chapter selector), without waiting for the next mirror from the chapter process.
        ///   The path is only returned when the DELTARUNE save area already exists, to avoid creating directories for other GameMaker games.</summary>
    public static string? SaveMirrorConfigPath()
    {
        try
        {
            var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrEmpty(local)) return null;
            var save = Path.Combine(local, "DELTARUNE");
            if (!Directory.Exists(save)) return null;
            return Path.Combine(save, "Neutraled", "config.json");
        }
        catch { return null; }
    }

        /// <summary>Chapter directory suffix for the currently active platform (auto-detected windows/linux/unix/macos, see Platform.cs).</summary>
    public static string ChapterSuffix(string gameRoot) => Platform.ChapterSuffix(gameRoot);

        /// <summary>Whether a directory looks like the game root (contains chapter1_&lt;any platform suffix&gt;) — used by DetectGameRoot.</summary>
    public static bool HasChapterDir(string dir) =>
        new[] { "windows", "linux", "unix", "macos" }.Any(s => Directory.Exists(Path.Combine(dir, "chapter1_" + s)));
        /// <summary>Top-level data.win (chapter selector).</summary>
    public static string RootDataWin(string gameRoot) => Path.Combine(gameRoot, "data.win");

        /// <summary>Neutraled API version (used for cache signatures / installed.json / plugin minimum version checks).
        /// v1.1.0: single-exe merge (builder+studio+mapedit → ntl-gui.exe).
        /// Note: this is the version of the "API compatibility layer injected into data.win", independent of the product version (ProductVersion) —
        /// changing it marks every deployed chapter as needing redeployment; do not touch it when only the API implementation changes without a compatibility change.</summary>
    public static string ApiVersion() => "1.1.1";

        /// <summary>Neutraled product version (taken from the assembly version, changing with csproj &lt;Version&gt;).
        /// Used for user-facing displays such as --version; internal compatibility checks still use ApiVersion.</summary>
    public static string ProductVersion()
    {
                // Prefer InformationalVersion (csproj &lt;Version&gt;, possibly with a "+commit" suffix); it is not affected by AssemblyVersion;
                // fall back to AssemblyVersion only when that is unavailable.
        var asm = typeof(Paths).Assembly;
        var info = asm.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            var cut = info.IndexOf('+');
            return cut > 0 ? info.Substring(0, cut) : info;
        }
        var v = asm.GetName().Version;
        if (v is null) return ApiVersion();
        return v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
    }

    public static string ChapterDir(string gameRoot, string chapter) =>
        chapter.Equals("root", StringComparison.OrdinalIgnoreCase)
            ? gameRoot
            : Path.Combine(gameRoot, chapter + "_" + ChapterSuffix(gameRoot));

    public static string ChapterDataWin(string gameRoot, string chapter) =>
        Path.Combine(ChapterDir(gameRoot, chapter), "data.win");

        /// <summary>Official stock baseline path. **Looks in two places**:
        ///   ① &lt;game root&gt;\backup\... (the canonical location used by the toolchain)
        ///   ② &lt;Neutraled&gt;\backup\... (the location written by --install)
        /// Lesson from real testing (2026-09-25): reinstalling Steam wipes ①, while moving the project away and back only restores ②,
        /// so the "baseline disappears" and all import/diff tools fail. This fallback is done here: either location existing is enough.</summary>
    public static string BackupDataWin(string gameRoot, string chapter)
    {
        var rel = chapter.Equals("root", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine("backup", "data.win")
            : Path.Combine("backup", chapter + "_" + ChapterSuffix(gameRoot), "data.win");
        var primary = Path.Combine(gameRoot, rel);
        if (File.Exists(primary)) return primary;
        var fallback = Path.Combine(NeutraledRoot(gameRoot), rel);
        return File.Exists(fallback) ? fallback : primary;
    }

        /// <summary>When writing JSON, **never** use Unicode escaping.
        /// Tested: GameMaker's json_parse cannot handle \uXXXX escapes — as long as chapters.json contains one
        /// Chinese character (the C# default encoder writes it as \u7531...), the whole registry fails to parse and the chapter selector stops working entirely.
        /// So UnsafeRelaxedJsonEscaping is used uniformly, letting non-ASCII be written as raw UTF-8 (GML can read it).</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void Log(string msg) => Console.WriteLine(msg);

        /// <summary>Concurrency-safe file writing.
        /// Background: when 6 chapter workers deploy in parallel they write shared files under Neutraled/ in the game root at the same time
        /// (api-registry.json / ns-registry.json / hook-registry.json / chapters.json / scan cache / cache index),
        /// and File.WriteAllText opens the target with FileShare.Read by default ⇒ when two processes write the same file at once,
        /// the latter throws IOException (sharing violation).
        /// Tested (PowerShell, 6 processes x 400 writes to the same file, 2026-09-26):
        ///   bare WriteAllText → 1403/2400 failures; temp file + File.Replace/Move → 2399/2400 failures
        ///   (ReplaceFile requires the target to be unopened, so the race window is smaller ⇒ worse); WriteAllText + short backoff retry → 0/2400 failures.
        /// Only IO / permission exceptions are retried here (up to 6 times, backoff 40→200ms); other exceptions and the final failure are still thrown.</summary>
    public static void SafeWrite(string path, string contents)
    {
        const int attempts = 6;
        for (int i = 0; ; i++)
        {
            try
            {
                File.WriteAllText(path, contents);
                return;
            }
            catch (Exception ex) when (i < attempts - 1 && (ex is IOException || ex is UnauthorizedAccessException))
            {
                System.Threading.Thread.Sleep(40 * (i + 1));
            }
        }
    }
}
