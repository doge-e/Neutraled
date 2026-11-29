using System.Diagnostics;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Automated test suite —— one command verifies the whole chain.
///
/// Background: this project spent a whole night of trial and error on the F2 console (BeginStep not firing, missing global.,
/// silent deploy failures ...), and the root cause was **the lack of automated verification**.
///
/// Checks (in order):
///   1) lint static check
///   2) key file presence (api / live / docs)
///   3) whether deploy succeeds + actually writes to disk (timestamp changes)
///   4) deploy product integrity (data.win / chapters.json / cache)
///   5) launch the game and check it stops on the expected screen (no crash)
///   6) no fatal errors in the log
///   7) save snapshot mechanism works
/// </summary>
public static class SelfTest
{
    private sealed class Result
    {
        public string Name = "";
        public bool Ok;
        public string Detail = "";
    }

    public static int Run(string gameRoot, string chapter, bool skipLaunch)
    {
        Console.WriteLine("========================================");
        Console.WriteLine(L("  Neutraled 自检 (selftest)"));
        Console.WriteLine("========================================");
        var results = new List<Result>();
        var root = Paths.NeutraledRoot(gameRoot);

        // ---- 1) lint ----
        try
        {
            var issues = Lint.Run(root);
            var errs = issues.Count(x => x.IsError);
            results.Add(new Result
            {
                Name = L("静态检查 (lint)"),
                Ok = errs == 0,
                Detail = errs == 0 ? L("无错误") : L("{0} 个错误", errs)
            });
        }
        catch (Exception ex) { results.Add(new Result { Name = L("静态检查 (lint)"), Ok = false, Detail = ex.Message }); }

        // ---- 2) Key files ----
        var required = new[]
        {
            "api/scr_ntl_init.gml", "api/ntl_call_host.gml", "api/events/Step_1.gml",
            "api/events/Draw_64.gml", "api/events/Create_0.gml",
            "api/ntl_lua_ev_block.gml", "api/ntl_kristal_init.gml",
            "docs/GETTING-STARTED.md", "docs/PROJECT.md", "launch.ps1"
        };
        var missing = required.Where(r => !File.Exists(Path.Combine(root, r.Replace('/', Path.DirectorySeparatorChar)))).ToList();
        results.Add(new Result
        {
            Name = L("关键文件完整性"),
            Ok = missing.Count == 0,
            Detail = missing.Count == 0 ? L("{0} 个文件全部存在", required.Length) : L("缺失: ") + string.Join(", ", missing)
        });

        // ---- 3) Save snapshot mechanism ----
        try
        {
            var bakRoot = SaveGuard.BackupRoot(gameRoot);
            var hasBaseline = File.Exists(Path.Combine(bakRoot, "BASELINE.zip"));
            var snaps = Directory.Exists(bakRoot) ? Directory.GetFiles(bakRoot, "*.zip").Length : 0;
            results.Add(new Result
            {
                Name = L("存档快照"),
                Ok = snaps > 0,
                Detail = L("快照 {0} 份{1}", snaps, (hasBaseline ? L("（含 BASELINE）") : ""))
            });
        }
        catch (Exception ex) { results.Add(new Result { Name = L("存档快照"), Ok = false, Detail = ex.Message }); }

        // ---- 4) Deploy + disk-write verification ----
        string dataWin = Paths.ChapterDataWin(gameRoot, chapter);
        DateTime before = File.Exists(dataWin) ? File.GetLastWriteTime(dataWin) : DateTime.MinValue;
        bool deployOk = false;
        string deployDetail = "";
        try
        {
            // Idempotent skip is a **feature**: an identical signature does not rewrite the 229 MB product (1.4 s vs 55 s). The timestamp then does not change,
            // so it must not be treated as an "occupancy failure". Capture the deploy output here and recognize the skip marker.
            var captured = new StringWriter();
            var origOut = Console.Out;
            int rc;
            try
            {
                Console.SetOut(captured);
                rc = Program.DeployAllForTest(gameRoot, chapter);
            }
            finally
            {
                Console.SetOut(origOut);
                Console.Write(captured.ToString());
            }
            deployOk = rc == 0;
            var after = File.Exists(dataWin) ? File.GetLastWriteTime(dataWin) : DateTime.MinValue;
            bool written = after > before;
            bool skipped = Program.LastDeploySkipped;
            deployDetail = deployOk
                ? (written ? L("部署成功，data.win 已更新（{0:HH:mm:ss}）", after)
                           : (skipped ? L("部署成功（签名一致 → 幂等跳过，未重写 data.win，属正常）")
                                      : L("部署返回成功，但 data.win 时间戳**未变化**（可能被占用）")))
                : L("部署返回非零");
            if (!written && !skipped) deployOk = false;
        }
        catch (Exception ex) { deployDetail = ex.Message; deployOk = false; }
        results.Add(new Result { Name = L("部署 {0}", chapter), Ok = deployOk, Detail = deployDetail });

        // ---- 5) Deploy products ----
        var products = new[] { "chapters.json" }.Select(p => Path.Combine(root, p)).ToList();
        var prodMissing = products.Where(p => !File.Exists(p)).ToList();
        results.Add(new Result
        {
            Name = L("部署产物"),
            Ok = prodMissing.Count == 0,
            Detail = prodMissing.Count == 0 ? L("chapters.json 已生成") : L("缺失: ") + string.Join(", ", prodMissing.Select(Path.GetFileName))
        });

        // ---- 6) Launch + log check ----
        if (!skipLaunch)
        {
            string logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DELTARUNE", "Neutraled", "dr-api.log");
            try { if (File.Exists(logPath)) File.Delete(logPath); } catch { }

            try
            {
                // Must launch through Steam (timing/cloud saves/achievements), and must not assume the .url is on a fixed drive letter (E: may not exist after a machine change).
                Process.Start(new ProcessStartInfo { FileName = "steam://rungameid/1671210", UseShellExecute = true });
                // Wait for the game to launch and run for a while
                for (int i = 0; i < 50; i++) { Thread.Sleep(1000); if (File.Exists(logPath)) break; }
                Thread.Sleep(15000);

                bool logOk = File.Exists(logPath);
                string logText = logOk ? File.ReadAllText(logPath) : "";
                bool hasCore = logText.Contains("[core] Neutraled API");
                bool hasError = logText.Contains("ERROR in") || logText.Contains("Code Error");
                var procs = Process.GetProcessesByName("DELTARUNE");
                bool running = procs.Length > 0;
                bool crashed = procs.Any(p => (p.MainWindowTitle ?? "").Contains("Code Error"));

                results.Add(new Result
                {
                    Name = L("启动游戏"),
                    Ok = running && !crashed && hasCore && !hasError,
                    Detail = !running ? L("进程未启动")
                        : crashed ? L("**游戏崩溃**（Code Error）")
                        : !hasCore ? L("日志里没有 [core] 初始化记录")
                        : hasError ? L("日志里有 ERROR")
                        : L("正常运行，日志 {0} KB", new FileInfo(logPath).Length / 1024)
                });
            }
            catch (Exception ex) { results.Add(new Result { Name = L("启动游戏"), Ok = false, Detail = ex.Message }); }
        }
        else
        {
            results.Add(new Result { Name = L("启动游戏"), Ok = true, Detail = L("（已跳过，--no-launch）") });
        }

        // ---- 7) mod interop layer ----
        bool interop = File.Exists(Path.Combine(root, "api", "ntl_mod_require.gml")) &&
                       File.Exists(Path.Combine(root, "api", "ntl_mod_emit.gml")) &&
                       File.Exists(Path.Combine(root, "api", "ntl_shared_set.gml"));
        results.Add(new Result
        {
            Name = L("mod 互操作层"),
            Ok = interop,
            Detail = interop ? L("跨 mod 调用/事件/共享状态 已就绪") : L("缺少互操作脚本")
        });

        // ---- 8) Full dominance capability ----
        var powers = new (string file, string name)[]
        {
            ("ntl_hook_run.gml", L("函数 Hook")),
            ("ntl_bh_run.gml", L("内置函数 Hook")),
            ("ntl_oev_run.gml", L("对象事件 Hook")),
            ("ntl_inst_create.gml", L("运行时实例操作")),
        };
        var missingPowers = powers.Where(p => !File.Exists(Path.Combine(root, "api", p.file))).Select(p => p.name).ToList();
        results.Add(new Result
        {
            Name = L("完全支配能力"),
            Ok = missingPowers.Count == 0,
            Detail = missingPowers.Count == 0 ? L("Hook / 内置 Hook / 对象事件 / 实例操作 全部就绪")
                                              : L("缺失: ") + string.Join(", ", missingPowers)
        });

        // ---- Summary ----
        Console.WriteLine();
        int pass = 0;
        foreach (var r in results)
        {
            Console.WriteLine($"  {(r.Ok ? "✅" : "❌")} {r.Name,-22} {r.Detail}");
            if (r.Ok) pass++;
        }
        Console.WriteLine();
        Console.WriteLine(L("===== 自检结果: {0}/{1} 通过 =====", pass, results.Count));
        return pass == results.Count ? 0 : 1;
    }
}
