using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// C4 P0-3: deployment session (Neutraled\deploy-session.json).
///
/// Problem solved (A3 audit F09): after "deploy and launch" succeeds, the GUI **unconditionally** starts a background poll,
/// and automatically runs --restore-chapter &lt;chapter&gt; 2 seconds after the game exits ——
///   ① no switch: players who want to keep the deployed result are forced back;
///   ② only one chapter is restored, so root output deployed by --launch stays in live (the next Steam launch runs the "deployed chapter selector");
///   ③ multiple launches / rapid clicks spawn duplicate polls that race to write after the process exits.
///
/// Current semantics:
///   before actually launching Steam, --launch records "which targets were written this time" into the session file;
///   restore is an **explicit action** (not automatic by default): --restore-session restores the targets together per the session;
///   the GUI calls --restore-session after the game exits only when restore_on_exit=true in config.json.
/// </summary>
public static class DeploySession
{
    public const string FileName = "deploy-session.json";

    public sealed class Session
    {
        public int Version { get; set; } = 1;
        public string Id { get; set; } = "";
        public string StartedAtUtc { get; set; } = "";
        /// <summary>--launch targets (root / chapterN / all).</summary>
        public string Launch { get; set; } = "";
        /// <summary>Targets this deployment actually wrote into live (root + chapterN, or all 6).</summary>
        public List<string> Chapters { get; set; } = new();
    }

    public static string PathFor(string gameRoot) => Path.Combine(Paths.NeutraledRoot(gameRoot), FileName);

    /// <summary>Called after --launch finishes deploying and before launching the game. Failures only warn and do not block startup (the session is just a clue for "convenient restore").</summary>
    public static bool Write(string gameRoot, string launch, IReadOnlyList<string> chapters)
    {
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (var c in chapters)
            {
                var t = (c ?? "").Trim();
                if (t.Length == 0 || !seen.Add(t)) continue;
                list.Add(t);
            }
            var s = new Session
            {
                Id = DateTime.UtcNow.ToString("yyyyMMddHHmmss"),
                StartedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Launch = launch,
                Chapters = list
            };
            Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot));
            Paths.SafeWrite(PathFor(gameRoot), JsonSerializer.Serialize(s, Paths.Json));
            Console.WriteLine(L("[会话] 本次部署目标已记录: {0}（退出游戏后可 --restore-session 还原）", string.Join("/", list)));
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine(L("[警告] 写部署会话失败: {0}", ex.Message));
            return false;
        }
    }

    public static Session? Load(string gameRoot, out string? error)
    {
        error = null;
        try
        {
            var p = PathFor(gameRoot);
            if (!File.Exists(p)) return null;
            var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(p), Paths.Json);
            if (s == null) { error = L("会话文件是空内容"); return null; }
            if (s.Chapters == null) s.Chapters = new List<string>();
            return s;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    /// <summary>Do not write live while the game is running (restoring overwrites data.win; a half-finished write while it is in use is the worst case).</summary>
    public static bool GameRunning() => Process.GetProcessesByName("DELTARUNE").Length > 0;

    private static void DeleteFile(string gameRoot)
    {
        try { var p = PathFor(gameRoot); if (File.Exists(p)) File.Delete(p); }
        catch (Exception ex) { Console.WriteLine(L("[警告] 删除部署会话文件失败: {0}", ex.Message)); }
    }

    /// <summary>--restore-session [--dry-run] [--json]: restore the targets the last --launch wrote into live back to vanilla, per the session file.</summary>
    public static int Cli(string gameRoot, bool dryRun, bool json)
    {
        var session = Load(gameRoot, out var loadError);
        bool running = GameRunning();
        var restored = new List<string>();
        var failed = new List<string>();
        int rc = 0;

        if (session == null)
        {
            // UX-03: previously exited 0 even without a session (scripts/GUI could not distinguish "nothing to restore" from "restored successfully").
            // Now exit 4 = no session; and a next-step suggestion is printed.
            var nextStep = L("先运行一次 --launch（会记录本次部署目标），或用 --deploy-state 查看 live 状态");
            if (json)
            {
                PrintJson(null, running, dryRun, restored, failed, loadError ?? "",
                    ok: false, error: loadError ?? L("没有部署会话"), nextStep: nextStep);
                return 4;
            }
            if (!string.IsNullOrEmpty(loadError))
            {
                // Task 34: the file exists but cannot be parsed. This used to print "deploy-session.json does not exist" right after
                // the warning, which sent users looking for a missing file instead of the broken one.
                Console.WriteLine(L("[错误] 部署会话文件损坏，读不了: {0}", loadError));
                Console.WriteLine(L("       删除 Neutraled/deploy-session.json 后重试（下一次 --launch 会重新记录）"));
                return 4;
            }
            Console.WriteLine(L("没有未完成的部署会话（Neutraled/deploy-session.json 不存在）。"));
            Console.WriteLine("       " + nextStep);
            return 4;
        }

        var chapters = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in session.Chapters)
        {
            var t = (c ?? "").Trim();
            if (t.Length == 0 || !seen.Add(t)) continue;
            if (!Program.IsValidSessionTarget(t)) { Console.WriteLine(L("[警告] 会话里有无法识别的目标，已跳过: {0}", t)); continue; }
            chapters.Add(t);
        }

        if (!json)
        {
            Console.WriteLine(L("===== 部署会话 ====="));
            Console.WriteLine(L("  记录时间(UTC): {0}   启动目标: {1}", session.StartedAtUtc, session.Launch));
            Console.WriteLine(L("  待还原目标: {0}", chapters.Count == 0 ? L("（空）") : string.Join("/", chapters)));
        }

        if (chapters.Count == 0)
        {
            if (json)
            {
                PrintJson(session, running, dryRun, restored, failed, L("会话里没有可还原的目标"), ok: false, error: L("会话里没有可还原的目标"));
                return running && !dryRun ? 3 : 0;
            }
            Console.WriteLine(L("[警告] 会话里没有可还原的目标"));
            // Task 34: the old message said "rerun --restore-session", but a rerun never removed the file, so the same warning came
            // back forever. An empty session has nothing to restore, so clear it — never in a dry run, and never while the game runs
            // (the "no writes while the game is running" rule is older than this branch).
            if (!dryRun && !running)
            {
                DeleteFile(gameRoot);
                Console.WriteLine(L("       会话文件已删除：Neutraled/deploy-session.json"));
                return 0;
            }
            if (dryRun) Console.WriteLine(L("       预演不写盘；去掉 --dry-run 重跑会删除这个空会话"));
            else Console.WriteLine(L("[错误] 游戏正在运行（DELTARUNE）；请先退出游戏再还原"));
            return running && !dryRun ? 3 : 0;
        }

        if (running && !dryRun)
        {
            if (json) { PrintJson(session, running, dryRun, restored, failed, L("游戏正在运行"), ok: false, error: L("游戏正在运行")); return 3; }
            Console.WriteLine(L("[错误] 游戏正在运行（DELTARUNE）；请先退出游戏再还原（否则 data.win 被占用，可能写一半）"));
            return 3;
        }

        if (dryRun)
        {
            if (!json) Console.WriteLine(L("  预演：将还原 {0} 个目标（不写盘）", chapters.Count));
            if (json) PrintJson(session, running, dryRun, restored, failed, "", ok: true);
            return 0;
        }

        foreach (var ch in chapters)
        {
            if (!json) Console.WriteLine(L("--- 还原 {0} ---", ch));
            try
            {
                var one = Program.RestoreTarget(gameRoot, ch);
                if (one == 0) restored.Add(ch);
                else { failed.Add(ch); rc = 3; }
            }
            catch (Exception ex)
            {
                failed.Add(ch);
                rc = 3;
                if (!json) Console.WriteLine(L("[错误] 还原 {0} 失败: {1}", ch, ex.Message));
            }
        }

        if (!json)
        {
            if (restored.Count > 0) Console.WriteLine(L("已还原 {0} 个目标: {1}", restored.Count, string.Join("/", restored)));
            if (failed.Count == 0)
            {
                DeleteFile(gameRoot);
                Console.WriteLine(L("会话已结束（deploy-session.json 已删除）"));
            }
            else
                Console.WriteLine(L("[警告] 有 {0} 个目标还原失败，会话文件保留以便重试: {1}", failed.Count, string.Join("/", failed)));
        }
        else PrintJson(session, running, dryRun, restored, failed, "",
            ok: failed.Count == 0, error: failed.Count == 0 ? "" : L("部分目标还原失败"), nextStep: failed.Count == 0 ? "" : L("修复占用/权限后重跑 --restore-session（会话文件已保留）"));

        if (failed.Count == 0) DeleteFile(gameRoot);
        return rc;
    }

    private static void PrintJson(Session? s, bool running, bool dryRun, List<string> restored, List<string> failed, string message,
        bool ok = true, string error = "", string nextStep = "")
    {
        var payload = new
        {
            ok,
            error,
            nextStep,
            session = s == null ? null : new { s.Id, s.StartedAtUtc, s.Launch, s.Chapters },
            gameRunning = running,
            dryRun,
            restored,
            failed,
            restoredCount = restored.Count,
            failedCount = failed.Count,
            message
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }
}
