using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Gui;

/// <summary>
/// Decision logic shared by the GUI and headless (C4 P1-12): no windows are created here and no WinForms controls are touched,
/// so <c>ntl-gui --headless ...</c> can reuse the same rules for self-checks (alert offsets / conflict ack / chapter parsing / argv).
/// </summary>
public static class UiLogic
{
    public enum ActionKind
    {
        Deploy, Launch, Restore, ImportMod, Packs, Conflicts, LayerFromBase, Fetch, ReadOnly, Other
    }

    /// <summary>Which actions allow target = all (all chapters). Every other action must pick a specific chapter (A3 F01: must not silently fall back to chapter 4).</summary>
    public static bool AllowsAll(ActionKind action) =>
        action is ActionKind.Deploy or ActionKind.Launch or ActionKind.Restore;

    /// <summary>Default target when the dropdown is left empty: write commands default to root (same as builder); read-only commands default to chapter1.</summary>
    public static string DefaultChapter(ActionKind action) =>
        action is ActionKind.Deploy or ActionKind.Launch or ActionKind.Restore ? "root" : "chapter1";

    public static string ChapterAllowed(string? selection, ActionKind action)
    {
        var ch = (selection ?? "").Trim();
        if (ch.Length == 0) return DefaultChapter(action);
        if (!AllowsAll(action) && ch.Equals("all", StringComparison.OrdinalIgnoreCase)) return "";
        return ch;
    }

    public sealed record Plan(bool Ok, string Chapter, string Args, string? Error);

    /// <summary>Resolves the dropdown selection + action into "chapter + full argv". Using all on an action that only supports a single chapter returns an error (no silent substitution).</summary>
    public static Plan PlanChapter(string? selection, ActionKind action,
        string? input = null, string? name = null, string? author = null,
        string? outPath = null, string? winPath = null)
    {
        var ch = ChapterAllowed(selection, action);
        if (ch.Length == 0)
            return new Plan(false, "", "", Localizer.T("{0}需要选择具体章节（不能选 all）。", ActionLabel(action)));
        return new Plan(true, ch, BuildArgs(action, ch, input, name, author, outPath, winPath), null);
    }

    public static string ActionLabel(ActionKind action) => action switch
    {
        ActionKind.Deploy => Localizer.T("部署"),
        ActionKind.Launch => Localizer.T("启动"),
        ActionKind.Restore => Localizer.T("还原"),
        ActionKind.ImportMod => Localizer.T("导入"),
        ActionKind.Packs => Localizer.T("导出资源包"),
        ActionKind.Conflicts => Localizer.T("检查 mod 冲突"),
        ActionKind.LayerFromBase => Localizer.T("提取差异层"),
        ActionKind.Fetch => Localizer.T("在线下载"),
        _ => Localizer.T("该功能"),
    };

    public static string BuildArgs(ActionKind action, string chapter,
        string? input = null, string? name = null, string? author = null,
        string? outPath = null, string? winPath = null) => action switch
    {
        // UX-04: the GUI/headless "deploy" must take the same --launch path as "deploy and launch" (cache + deploy session + save-junction self-heal);
        // the only difference is that Steam is not started at the end. The old --deploy --chapter form did not write deploy-session.json, so "Restore Vanilla" could not detect the session.
        ActionKind.Deploy => $"--launch {chapter} --no-start",
        ActionKind.Launch => $"--launch {chapter}",
        ActionKind.Restore => "--restore-session",
        ActionKind.ImportMod => $"--import-mod \"{input}\" --chapter {chapter} --name \"{name}\" --author \"{author}\"",
        ActionKind.Packs => $"--export-packs \"{outPath}\" --chapter {chapter}",
        ActionKind.Conflicts => $"--conflicts --chapter {chapter}",
        ActionKind.LayerFromBase => $"--layer-from-base \"{winPath}\" --chapter {chapter} --name \"{name}\" --author \"{author}\"",
        ActionKind.Fetch => $"--fetch {input} --chapter {chapter}",
        ActionKind.ReadOnly => $"--deploy-state --chapter {chapter}",
        _ => "",
    };

    /// <summary>Exit code → user-visible message (the message is driven by the exit code, not a blanket "failed"). 0 = success returns null.</summary>
    public static string? MessageForExit(int rc, ActionKind action) => rc switch
    {
        0 => null,
        // Task 52: exit 4 means "no usable deploy session" (never deployed, or the session file was deleted / is broken).
        // The restore button reached it and then only said "restore failed", which reads like data damage.
        4 when action == ActionKind.Restore => Localizer.T("没有找到可用的部署记录（游戏文件可能已经是原版，或记录已损坏）。可以按章节还原：在章节下拉里选一章再点【恢复原版】"),
        4 => Localizer.T("没有找到可用的部署记录：这次没有可还原的目标"),
        2 => Localizer.T("发现冲突：详见日志与 conflicts.json"),
        3 => Localizer.T("原版基线校验未通过：先运行 --verify-backup 查看，或运行 --repair-backup --yes 修复"),
        // Task 47: exit 1 is the catch-all for "the builder refused or crashed", and the log's last line is the real error.
        // Name the three causes users actually hit, otherwise the GUI only shows "deploy failed (exit=1)" and they have nothing to act on.
        _ => Localizer.T("失败（退出码 {0}）。常见原因：游戏正在运行（先退出 DELTARUNE）、输入 data.win 缺失、Neutraled\\api 不完整；日志最后一行是具体错误", rc),
    };

    // ==================== First-run install target (Task 49) ====================

    public enum FirstRunTarget
    {
        /// <summary>Neutraled already sits inside a detected game install: installing in place is the normal package layout.</summary>
        InPlace,
        /// <summary>Neutraled lives somewhere else (a build tree, a portable copy in %TEMP%): the target must be confirmed before installing.</summary>
        Elsewhere,
        /// <summary>No DELTARUNE install found: never guess, tell the user the --game form.</summary>
        NoGame,
    }

    public sealed record FirstRunPlan(FirstRunTarget Kind, string Target);

    /// <summary>
    /// Where the first-run wizard is allowed to install. A portable/development copy launched from outside the game used to run
    /// the installer straight away, and the installer guesses a game root from the Steam registry and copies Neutraled into it —
    /// the user never saw the target and could not refuse (a GUI launch wrote into the real Steam install). Now:
    ///   * the running game root is one of the detected installs → install in place (the normal case),
    ///   * otherwise a foreign install was found → the GUI shows that path and asks first,
    ///   * nothing found → no install, print the explicit --game command instead of guessing.
    /// </summary>
    public static FirstRunPlan PlanFirstRunInstall(string? gameRoot, IReadOnlyList<string> candidates)
    {
        static string Norm(string p)
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
            catch { return p; }
        }

        var root = Norm(gameRoot ?? "");
        foreach (var c in candidates)
            if (root.Length > 0 && string.Equals(Norm(c), root, StringComparison.OrdinalIgnoreCase))
                return new FirstRunPlan(FirstRunTarget.InPlace, Norm(c));
        if (candidates.Count > 0) return new FirstRunPlan(FirstRunTarget.Elsewhere, Norm(candidates[0]));
        return new FirstRunPlan(FirstRunTarget.NoGame, "");
    }

    // ==================== Game-log alerts (incremental truth: remember the offset, never re-report old errors) ====================

    public static string AlertsStatePath(string neutraledRoot) =>
        Path.Combine(neutraledRoot, "gui-alerts.json");

    public static string DefaultGameLogPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DELTARUNE", "Neutraled", "dr-api.log");

    /// <summary>
    /// Returns "error lines added since the last call". On first run there is no state file ⇒ only the baseline is recorded and an empty list is returned (historical errors are not new alerts).
    /// Log cleared/rotated (current length &lt; recorded offset) ⇒ read from 0 again and treat everything as new.
    /// </summary>
    public static List<string> NewAlerts(string logPath, string statePath, int max = 200)
    {
        var list = new List<string>();
        try
        {
            if (!File.Exists(logPath)) return list;
            long len = new FileInfo(logPath).Length;
            long offset = -1;
            try
            {
                if (File.Exists(statePath) &&
                    JsonNode.Parse(File.ReadAllText(statePath)) is JsonObject obj)
                {
                    var savedPath = obj["path"]?.GetValue<string>();
                    var savedLen = obj["length"]?.GetValue<long>() ?? -1;
                    // a different log file ⇒ take a new baseline so another log is not treated as the same stream
                    if (savedPath != null && string.Equals(Path.GetFullPath(savedPath), Path.GetFullPath(logPath), StringComparison.OrdinalIgnoreCase))
                        offset = savedLen;
                }
            }
            catch { offset = -1; }

            if (offset < 0 || offset > len)   // first run / log cleared: silently establish the baseline
            {
                WriteAlertsState(statePath, logPath, len);
                return list;
            }
            if (len == offset) return list;

            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (IsErrorLine(line) && list.Count < max) list.Add(line.Trim());
            }
            WriteAlertsState(statePath, logPath, len);
        }
        catch { }
        return list;
    }

    // Task 47: the API writes its Chinese errors as "[错误] ..." (api/ntl_i18n_out.gml: out.err), and those lines never matched the English-only rule,
    // so a Chinese run produced zero alerts for real errors. Keep the English forms for the builder/API English output.
    public static bool IsErrorLine(string line) =>
        line.Contains("ERROR", StringComparison.Ordinal)
        || line.Contains("[Error]", StringComparison.Ordinal)
        || line.Contains("[错误]", StringComparison.Ordinal)
        || line.Contains("Exception", StringComparison.Ordinal);

    private static void WriteAlertsState(string statePath, string logPath, long len)
    {
        try
        {
            var dir = Path.GetDirectoryName(statePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var obj = new JsonObject { ["path"] = logPath, ["length"] = len };
            File.WriteAllText(statePath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // ==================== Conflict-report ack (content hash: stop nagging while unchanged) ====================

    public static string? ConflictsDigest(string conflictsPath)
    {
        try
        {
            if (!File.Exists(conflictsPath)) return null;
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(conflictsPath))).ToLowerInvariant();
        }
        catch { return null; }
    }

    public static bool ConflictsIsNew(string conflictsPath, string ackPath)
    {
        var digest = ConflictsDigest(conflictsPath);
        if (digest == null) return true;   // no report file: leave it to the caller to decide by exit code
        try
        {
            var ack = File.Exists(ackPath) ? File.ReadAllText(ackPath).Trim() : "";
            return !string.Equals(ack, digest, StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    public static void AckConflicts(string conflictsPath, string ackPath)
    {
        try
        {
            var digest = ConflictsDigest(conflictsPath) ?? "";
            var dir = Path.GetDirectoryName(ackPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(ackPath, digest);
        }
        catch { }
    }
}
