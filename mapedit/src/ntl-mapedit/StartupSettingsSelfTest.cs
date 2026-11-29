using System.Text;

namespace NtlMapEdit;

/// <summary>
/// Self-test for the "default startup chapter" setting: setting read/write/normalization, corrupt-file recovery, and startup target resolution priority (explicit chapter → most recent → auto → fallback).
/// Everything is built in a temp directory under workDir; the real game directory and the real settings file are never touched.
/// </summary>
public static class StartupSettingsSelfTest
{
    private static int _fails;

    private static void Check(bool ok, string name)
    {
        if (!ok) _fails++;
        Console.WriteLine((ok ? "  [OK] " : "  [FAIL] ") + name);
    }

    public static int Run(string workDir)
    {
        _fails = 0;
        Console.WriteLine("SETTINGS-TEST: " + workDir);
        var root = Path.Combine(Path.GetFullPath(workDir), "settings-test-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(root);
        try
        {
            // 1) Normalization
            Check(StartupSettings.NormalizeChapter(null) == "auto", "null → auto");
            Check(StartupSettings.NormalizeChapter("") == "auto", "empty → auto");
            Check(StartupSettings.NormalizeChapter("default") == "auto", "default → auto");
            Check(StartupSettings.NormalizeChapter("last") == "auto", "last → auto");
            Check(StartupSettings.NormalizeChapter("chapter3") == "chapter3", "chapter3 → chapter3");
            Check(StartupSettings.NormalizeChapter("4") == "chapter4", "4 → chapter4");
            Check(StartupSettings.NormalizeChapter(" Chapter 2 ") == "chapter2", "spaces/uppercase → chapter2");
            Check(StartupSettings.NormalizeChapter("chapter9") == "auto", "chapter9 (out of range) → auto");
            Check(StartupSettings.NormalizeChapter("abc") == "auto", "abc → auto");
            Check(StartupSettings.ChapterNumber("chapter5") == 5, "ChapterNumber(chapter5)=5");
            Check(StartupSettings.ChapterNumber("auto") == 0, "ChapterNumber(auto)=0");

            // 2) Default load + save/read-back
            string sfile = Path.Combine(root, "settings.json");
            var s0 = StartupSettings.Load(sfile);
            Check(s0.DefaultChapter == "auto", "default settings → auto");
            s0.DefaultChapter = "chapter4";
            s0.Save(sfile);
            Check(File.Exists(sfile), "file exists after save");
            var s1 = StartupSettings.Load(sfile);
            Check(s1.DefaultChapter == "chapter4", "read back = chapter4");

            // 3) Corrupt-file recovery: loads back as auto, backs up .bad-* on save
            File.WriteAllText(sfile, "this is not json\n");
            var sBad = StartupSettings.Load(sfile);
            Check(sBad.DefaultChapter == "auto", "corrupt file loads → auto (no throw)");
            sBad.DefaultChapter = "chapter2";
            sBad.Save(sfile);
            Check(Directory.GetFiles(root, "settings.json.bad-*").Length == 1, "saving a corrupt file creates a .bad-* backup");
            Check(StartupSettings.Load(sfile).DefaultChapter == "chapter2", "read back after self-heal = chapter2");

            // 4) Startup target resolution priority
            string gameRoot = Path.Combine(root, "game");
            void Fake(string rel)
            {
                var p = Path.Combine(gameRoot, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                if (!File.Exists(p)) File.WriteAllText(p, "x");
            }
            Fake(Path.Combine("chapter2_windows", "data.win"));
            Fake(Path.Combine("backup", "chapter3_windows", "data.win"));
            string recent = Path.Combine(gameRoot, "chapter2_windows", "data.win");

            string cfgA = Path.Combine(root, "a.json");
            var a = new StartupSettings { DefaultChapter = "chapter4" }; a.Save(cfgA); // ch4 does not exist → most recent
            var ta = StartupSettings.ResolveTarget(gameRoot, recent, cfgA);
            Check(ta.Path == recent && !ta.FromDefault, "ch4 missing → fall back to most recent");
            Check(ta.Source.Contains("Most recent"), "fallback source labeled as most recent");

            string cfgB = Path.Combine(root, "b.json");
            var b = new StartupSettings { DefaultChapter = "chapter2" }; b.Save(cfgB);
            var tb = StartupSettings.ResolveTarget(gameRoot, null, cfgB);
            Check(tb.FromDefault && !tb.IsBaseline && tb.Chapter == 2, "explicit chapter2 → live file");

            string cfgC = Path.Combine(root, "c.json");
            var c = new StartupSettings { DefaultChapter = "chapter3" }; c.Save(cfgC);
            var tc = StartupSettings.ResolveTarget(gameRoot, null, cfgC);
            Check(tc.FromDefault && tc.IsBaseline && tc.Chapter == 3, "explicit chapter3 without live → vanilla baseline, read-only");

            string cfgD = Path.Combine(root, "d.json");
            var d = new StartupSettings { DefaultChapter = "auto" }; d.Save(cfgD);
            var td = StartupSettings.ResolveTarget(gameRoot, null, cfgD);
            Check(td.FromDefault && td.Chapter == 2 && !td.IsBaseline, "auto with no chapter1 → chapter2");

            string emptyRoot = Path.Combine(root, "empty");
            Directory.CreateDirectory(emptyRoot);
            var te = StartupSettings.ResolveTarget(emptyRoot, null, cfgD);
            Check(te.Path.EndsWith(Path.Combine("chapter1_windows", "data.win"), StringComparison.OrdinalIgnoreCase), "all missing → fall back to the chapter1 path");

            Check(StartupSettings.GuessChapter(Path.Combine(gameRoot, "chapter3_windows", "data.win")) == 3, "GuessChapter(chapter3)=3");
            Check(StartupSettings.IsBaselinePath(Path.Combine(gameRoot, "backup", "chapter3_windows", "data.win")), "IsBaselinePath recognizes backup");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine(_fails == 0 ? "SETTINGS-TEST PASS" : $"SETTINGS-TEST FAIL ({_fails})");
        return _fails == 0 ? 0 : 1;
    }
}
