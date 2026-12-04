using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Neutraled.Gui;

/// <summary>
/// Windowless self-check/automation entry (C4 P1-12): <c>ntl-gui.exe --headless alerts|selftest|plan|deploy-state|lang-report</c>.
/// Convention: this **never** creates a window / never calls Initialize WinForms; it only reads files or forwards to builder. Exit codes: 0=pass, 1=self-check failed, 2=argument error.
/// </summary>
public static class Headless
{
    public static bool IsHeadless(string[] args) =>
        args.Any(a => a.Equals("--headless", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        var rest = new List<string>(args);
        int hi = rest.FindIndex(a => a.Equals("--headless", StringComparison.OrdinalIgnoreCase));
        if (hi >= 0) rest = rest.Skip(hi + 1).ToList();
        bool json = rest.RemoveAll(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase)) > 0;
        var sub = rest.FirstOrDefault(a => !a.StartsWith("-")) ?? "";
        // Besides the positional argument (plan's action value), the --action deploy form is also accepted
        string Opt(string name, string dflt = "")
        {
            var k = rest.FindIndex(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return k >= 0 && k + 1 < rest.Count ? rest[k + 1] : dflt;
        }

        try { Localizer.Load(Program.NeutraledRoot); } catch { }
        switch (sub)
        {
            case "alerts":
                return Alerts(json, Opt("--log", UiLogic.DefaultGameLogPath()),
                    Opt("--state", UiLogic.AlertsStatePath(Program.NeutraledRoot)));
            case "selftest":
                return SelfTest(json);
            case "plan":
                return Plan(json, Opt("--action", "deploy"), Opt("--chapter"),
                    Opt("--input"), Opt("--name", "demo"), Opt("--author", "tester"),
                    Opt("--out"), Opt("--win"));
            case "deploy-state":
                return DeployState(json, Opt("--chapter", "root"));
            case "lang-report":
                return LangReport(json);
            default:
                Console.WriteLine("[headless] usage: ntl-gui.exe --headless alerts|selftest|plan|deploy-state|lang-report [options] [--json]");
                Console.WriteLine("  alerts       --log <dr-api.log> [--state <gui-alerts.json>]   incremental error lines (first run establishes a baseline; no repeats)");
                Console.WriteLine("  selftest                                                      asserts chapter parsing/argv/exit-code messages/alert offsets/conflict ack");
                Console.WriteLine("  plan         --action deploy|launch|restore|import|packs|conflicts|layer|fetch|readonly --chapter <root|chapterN|all>");
                Console.WriteLine("  deploy-state --chapter <root|chapterN|all>                    forwards to builder --deploy-state (identical fields with --json)");
                Console.WriteLine("  lang-report                                                   reads the single language source of truth in config.json");
                // GUI-L10: no subcommand is a usage error (it used to return rc0, so scripts could not tell "finished" from "did nothing").
                return 2;
        }
    }

    // ==================== alerts ====================

    private static int Alerts(bool json, string logPath, string statePath)
    {
        // GUI-L11: a missing log != no new alerts. The old implementation returned an empty list with rc0, so callers assumed "everything is fine".
        if (!File.Exists(logPath))
        {
            if (json)
            {
                var err = new JsonObject
                {
                    ["error"] = "log-not-found",
                    ["log"] = logPath,
                    ["state"] = statePath,
                };
                Console.WriteLine(err.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                Console.Error.WriteLine("[headless] ERROR: log file does not exist: " + logPath);
                Console.Error.WriteLine("[headless] hint: dr-api.log only exists after the game has been launched at least once, or point --log <path> at it.");
            }
            return 2;
        }
        var list = UiLogic.NewAlerts(logPath, statePath);
        if (json)
        {
            var obj = new JsonObject
            {
                ["log"] = logPath,
                ["state"] = statePath,
                ["count"] = list.Count,
                ["alerts"] = new JsonArray(list.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            };
            Console.WriteLine(obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        else
        {
            Console.WriteLine($"[headless] log   = {logPath}");
            Console.WriteLine($"[headless] state = {statePath}");
            Console.WriteLine(list.Count == 0 ? "[headless] no new alerts" : $"[headless] {list.Count} new alert(s):");
            foreach (var line in list) Console.WriteLine("  " + line);
        }
        return 0;
    }

    // ==================== plan ====================

    private static int Plan(bool json, string actionRaw, string chapter, string input, string name, string author, string output, string win)
    {
        if (!TryParseAction(actionRaw, out var action))
        {
            Console.WriteLine(Localizer.T("[错误] 未知动作: {0}（可用 deploy|launch|restore|import|packs|conflicts|layer|fetch|readonly）", actionRaw));
            return 2;
        }
        var plan = UiLogic.PlanChapter(chapter, action, input, name, author, output, win);
        if (json)
        {
            var obj = new JsonObject
            {
                ["action"] = action.ToString(),
                ["ok"] = plan.Ok,
                ["chapter"] = plan.Chapter,
                ["args"] = plan.Args,
                ["error"] = plan.Error,
            };
            Console.WriteLine(obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        else if (!plan.Ok)
        {
            Console.WriteLine("[headless] " + plan.Error);
        }
        else
        {
            Console.WriteLine($"[headless] action  = {action}");
            Console.WriteLine($"[headless] chapter = {plan.Chapter}");
            Console.WriteLine($"[headless] argv    = {plan.Args}");
        }
        return plan.Ok ? 0 : 2;
    }

    private static bool TryParseAction(string raw, out UiLogic.ActionKind action)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "deploy": action = UiLogic.ActionKind.Deploy; return true;
            case "launch": action = UiLogic.ActionKind.Launch; return true;
            case "restore": case "restore-session": action = UiLogic.ActionKind.Restore; return true;
            case "import": case "import-mod": action = UiLogic.ActionKind.ImportMod; return true;
            case "packs": case "export-packs": action = UiLogic.ActionKind.Packs; return true;
            case "conflicts": action = UiLogic.ActionKind.Conflicts; return true;
            case "layer": case "layer-from-base": action = UiLogic.ActionKind.LayerFromBase; return true;
            case "fetch": action = UiLogic.ActionKind.Fetch; return true;
            case "readonly": case "read-only": action = UiLogic.ActionKind.ReadOnly; return true;
            default: action = UiLogic.ActionKind.Other; return false;
        }
    }

    // ==================== deploy-state (forwards to builder; identical fields with --json) ====================

    private static int DeployState(bool json, string chapter)
    {
        var ch = (chapter ?? "").Trim();
        if (ch.Length == 0) ch = "root";
        var args = "--deploy-state --chapter " + ch + (json ? " --json" : "");
        var lines = new List<string>();
        int rc = Program.RunBuilderAsync(args, l => lines.Add(l)).GetAwaiter().GetResult();
        if (!json)
        {
            foreach (var l in lines) Console.WriteLine(l);
            return rc;
        }

        // builder also prints human-readable lines ("game root: ...") around the JSON: take everything from the first '{' to the last '}' and reformat the output,
        // so the fields match CLI --json exactly and can be compared field by field.
        var raw = string.Join("\n", lines);
        int a = raw.IndexOf('{'), b = raw.LastIndexOf('}');
        if (a < 0 || b <= a)
        {
            foreach (var l in lines) Console.WriteLine(l);
            if (rc == 0) Console.WriteLine(Localizer.T("[错误] builder --deploy-state --json 没有输出 JSON"));
            return rc == 0 ? 1 : rc;
        }
        try
        {
            var node = JsonNode.Parse(raw.Substring(a, b - a + 1));
            Console.WriteLine(node!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return rc;
        }
        catch
        {
            Console.WriteLine(raw.Substring(a, b - a + 1));
            return rc;
        }
    }

    // ==================== lang-report ====================

    private static int LangReport(bool json)
    {
        var configPath = Path.Combine(Program.NeutraledRoot, "config.json");
        string lang = "zh", source = "default";
        try
        {
            if (File.Exists(configPath) &&
                JsonNode.Parse(File.ReadAllText(configPath), null,
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                is JsonObject obj)
            {
                var v = obj["lang"]?.GetValue<string>()?.Trim();
                if (!string.IsNullOrEmpty(v)) { lang = v!; source = "config"; }
            }
        }
        catch { }
        var effective = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";
        if (json)
        {
            var node = new JsonObject
            {
                ["lang"] = lang,
                ["source"] = source,
                ["effective"] = effective,
                ["configPath"] = configPath,
            };
            Console.WriteLine(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        else
        {
            Console.WriteLine($"[headless] lang      = {lang}");
            Console.WriteLine($"[headless] effective = {effective} (source: {(source == "config" ? "config.json" : "default")})");
            Console.WriteLine($"[headless] config    = {configPath}");
        }
        return 0;
    }

    // ==================== selftest ====================

    private static int SelfTest(bool json)
    {
        int pass = 0, fail = 0;
        var checks = new List<(string Name, bool Ok, string Detail)>();
        void Check(string name, bool ok, string detail = "")
        {
            checks.Add((name, ok, detail));
            if (ok) pass++; else fail++;
            Console.WriteLine($"[headless-selftest] {(ok ? "PASS" : "FAIL")} {name}{(detail.Length > 0 ? "  (" + detail + ")" : "")}");
        }

        Check("chapter: all not allowed for import", !UiLogic.PlanChapter("all", UiLogic.ActionKind.ImportMod).Ok);
        Check("chapter: all allowed for deploy", UiLogic.PlanChapter("all", UiLogic.ActionKind.Deploy).Ok);
        Check("chapter: empty selection, read-only defaults to chapter1", UiLogic.ChapterAllowed("", UiLogic.ActionKind.ReadOnly) == "chapter1");
        Check("chapter: empty selection, write command defaults to root", UiLogic.ChapterAllowed("", UiLogic.ActionKind.Deploy) == "root");
        Check("argv: deploy chapter1", UiLogic.BuildArgs(UiLogic.ActionKind.Deploy, "chapter1") == "--launch chapter1 --no-start");   // UX-04
        Check("argv: launch root", UiLogic.BuildArgs(UiLogic.ActionKind.Launch, "root") == "--launch root");
        Check("argv: conflicts chapter2", UiLogic.BuildArgs(UiLogic.ActionKind.Conflicts, "chapter2") == "--conflicts --chapter chapter2");
        Check("exit: 0 -> no message", UiLogic.MessageForExit(0, UiLogic.ActionKind.Deploy) == null);
        Check("exit: 2 -> conflict message", (UiLogic.MessageForExit(2, UiLogic.ActionKind.Conflicts) ?? "").Contains("冲突"));
        Check("exit: 3 -> baseline message", (UiLogic.MessageForExit(3, UiLogic.ActionKind.Deploy) ?? "").Contains("基线"));
        Check("exit: 1 -> names the common causes (running game / missing data.win)",
            (UiLogic.MessageForExit(1, UiLogic.ActionKind.Deploy) ?? "").Contains("游戏正在运行") &&
            (UiLogic.MessageForExit(1, UiLogic.ActionKind.Deploy) ?? "").Contains("data.win"));
        // Task 52: exit 4 is "no usable deploy session". Restore used to inherit the running-game catch-all.
        Check("exit: 4 + restore -> names the missing deploy session, not a running game",
            (UiLogic.MessageForExit(4, UiLogic.ActionKind.Restore) ?? "").Contains("部署记录") &&
            !(UiLogic.MessageForExit(4, UiLogic.ActionKind.Restore) ?? "").Contains("游戏正在运行"));
        Check("exit: 4 + deploy -> also names the missing deploy session",
            (UiLogic.MessageForExit(4, UiLogic.ActionKind.Deploy) ?? "").Contains("部署记录"));

        // Task 49: first-run install target. A portable copy must never let the installer pick the Steam install by itself.
        Check("first run: Neutraled inside a detected install installs in place",
            UiLogic.PlanFirstRunInstall(@"C:\Games\DELTARUNE", new[] { @"C:\Games\DELTARUNE" }) is { Kind: UiLogic.FirstRunTarget.InPlace });
        Check("first run: a portable copy reports the detected install instead of installing silently",
            UiLogic.PlanFirstRunInstall(@"C:\Temp\portable", new[] { @"C:\Games\DELTARUNE" }) is { Kind: UiLogic.FirstRunTarget.Elsewhere, Target: @"C:\Games\DELTARUNE" });
        Check("first run: no detected install -> NoGame (never guess)",
            UiLogic.PlanFirstRunInstall(@"C:\Temp\portable", Array.Empty<string>()) is { Kind: UiLogic.FirstRunTarget.NoGame });
        Check("first run: the in-place check ignores case and a trailing separator",
            UiLogic.PlanFirstRunInstall("c:\\games\\deltarune\\", new[] { @"C:\Games\DELTARUNE" }) is { Kind: UiLogic.FirstRunTarget.InPlace });

        // Alert offsets: first run silently establishes a baseline; after appending ERROR only the new lines are reported; a second run returns nothing
        var tmp = Path.Combine(Program.NeutraledRoot, ".tmp", "gui-headless-selftest");
        try
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            var log = Path.Combine(tmp, "dr-api.log");
            var state = Path.Combine(tmp, "alerts-state.json");
            File.WriteAllText(log, "[info] first line\n[info] second line\n");
            var first = UiLogic.NewAlerts(log, state);
            File.AppendAllText(log, "[错误] boom\nERROR boom2\n[info] ok\n");
            var second = UiLogic.NewAlerts(log, state);
            var third = UiLogic.NewAlerts(log, state);
            Check("alerts: first run is silent (historical errors are not new)", first.Count == 0, $"count={first.Count}");
            Check("alerts: after appending ERROR, 2 lines are reported", second.Count == 2, $"count={second.Count}");
            Check("alerts: old lines are not re-reported", third.Count == 0, $"count={third.Count}");

            var conflicts = Path.Combine(tmp, "conflicts.json");
            var ack = Path.Combine(tmp, "conflicts-ack.txt");
            File.WriteAllText(conflicts, "{\"error\":0}");
            var newBefore = UiLogic.ConflictsIsNew(conflicts, ack);
            UiLogic.AckConflicts(conflicts, ack);
            var newAfter = UiLogic.ConflictsIsNew(conflicts, ack);
            File.WriteAllText(conflicts, "{\"error\":1}");
            var newChanged = UiLogic.ConflictsIsNew(conflicts, ack);
            Check("conflicts: new at first / not new after ack / new again when the content changes", newBefore && !newAfter && newChanged);
        }
        catch (Exception ex)
        {
            Check("fixture", false, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }

        Console.WriteLine($"[headless-selftest] RESULT: {pass} pass / {fail} fail");
        if (json)
        {
            var arr = new JsonArray(checks.Select(c => (JsonNode?)new JsonObject
            {
                ["name"] = c.Name,
                ["ok"] = c.Ok,
                ["detail"] = c.Detail,
            }).ToArray());
            Console.WriteLine(new JsonObject { ["pass"] = pass, ["fail"] = fail, ["checks"] = arr }
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        return fail == 0 ? 0 : 1;
    }
}
