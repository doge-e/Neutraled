using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Pure-logic self-test for PatchMerge (line-level three-way merge) —— does not touch data.win, runs in milliseconds, can go into test.ps1.
/// Covers: no overlap / both sides change different places / same-line conflict / both sides insert at the same point / insert before the first line (anchor shift) /
///        deletion / identical changes on both sides / tail insert / huge file goes through the unique-line anchor branch / empty input.
/// </summary>
public static class MergeSelfTest
{
    private static int _pass, _fail;

    public static int Run()
    {
        Console.WriteLine(L("===== PatchMerge 自检（行级三方合并）====="));

        // 1) Neither side changed: result = base
        Check("neither side changed", "a\nb\nc", "a\nb\nc", "a\nb\nc", "a\nb\nc", 0);

        // 2) Only patch changed: result = patch (today's whole-override behavior)
        Check("only patch changed", "a\nb\nc", "a\nb\nc", "a\nB2\nc", "a\nB2\nc", 0);

        // 3) Only the base changed: result = base (patch has no changes)
        Check("only base changed", "a\nb\nc", "a\nB2\nc", "a\nb\nc", "a\nB2\nc", 0);

        // 4) ★ Core: both sides change different places → automatic merge
        Check("both sides changed different places",
            "a\nb\nc\nd\ne",
            "a\nOURS1\nc\nd\ne",
            "a\nb\nc\nTHEIRS1\ne",
            "a\nOURS1\nc\nTHEIRS1\ne", 0);

        // 5) Same-line conflict → conservatively take the base (ours), record 1 conflict
        Check("same-line conflict keeps base",
            "a\nb\nc",
            "a\nOURS\nc",
            "a\nTHEIRS\nc",
            "a\nOURS\nc", 1);

        // 6) Both sides insert one line at the same point (different content) → conflict, take the base insertion
        Check("insertion conflict at same point",
            "a\nb",
            "a\nOX\nb",
            "a\nTX\nb",
            "a\nOX\nb", 1);

        // 7) Both sides insert identical content at the same point → no conflict, keep only one copy
        Check("identical insertions at same point",
            "a\nb",
            "a\nSAME\nb",
            "a\nSAME\nb",
            "a\nSAME\nb", 0);

        // 8) ★ Insert before the first line (anchor shift alignment; the old implementation lost a line)
        Check("insert before first line",
            "a\nb",
            "X\nY\na\nb",
            "Z\na\nb",
            "X\nY\na\nb", 1);

        // 9) Tail insert (both sides)
        Check("insert at end",
            "a\nb",
            "a\nb\nOURLINE",
            "a\nb\nTHEIRLINE",
            "a\nb\nOURLINE", 1);

        // 10) The line deleted by patch happens to be the line the base changed → conflict, conservatively keep the base's change
        Check("delete hits a change",
            "a\nb\nc\nd",
            "a\nB2\nc\nd",
            "a\nc\nd",
            "a\nB2\nc\nd", 1);

        // 10b) Conversely: the base deleted a line and patch changed that line → conflict, conservatively keep the base's deletion
        Check("base deletion hits a patch change",
            "a\nb",
            "a",
            "a\nB",
            "a", 1);

        // 11) patch changes a line it already changed (the base changed the same line too) → conflict
        Check("both sides change the same hunk",
            "x\na\ny",
            "x\nOURS_A\ny",
            "x\nTHEIRS_A\ny",
            "x\nOURS_A\ny", 1);

        // 12) Empty input
        Check("empty base", "", "", "a\nb", "a\nb", 0);
        Check("empty patch (same as deleting the whole block)", "a\nb", "a\nB2", "", "a\nB2", 1);
        Check("empty ours (base deletes the whole block, patch untouched)", "a\nb", "", "a\nb", "", 0);

        // 13) Huge file (>4M line pairs) goes through the unique-line anchor branch
        {
            var N = 2200;
            var baseL = new System.Collections.Generic.List<string>();
            var oursL = new System.Collections.Generic.List<string>();
            var theirsL = new System.Collections.Generic.List<string>();
            for (int i = 0; i < N; i++)
            {
                baseL.Add("line_" + i + " = " + (i * 3) + ";");
                oursL.Add("line_" + i + " = " + (i * 3) + ";");
                theirsL.Add("line_" + i + " = " + (i * 3) + ";");
            }
            oursL[10] = "line_10 = 9999;";
            theirsL[2000] = "line_2000 = 7777;";
            var (txt, cf, _) = PatchMerge.Merge3(string.Join("\n", baseL), string.Join("\n", oursL), string.Join("\n", theirsL));
            var ok = cf == 0 && txt.Contains("line_10 = 9999;") && txt.Contains("line_2000 = 7777;") && txt.Contains("line_100 = 300;");
            Report("large file (unique-line anchor branch)", ok, "conflicts=" + cf);
        }

        // 14) Each side changes one line (no insert/delete) → both changes are kept, line count preserved
        {
            var (txt, cf, _) = PatchMerge.Merge3("a\nb\nc", "a\nB\nc", "a\nb\nC");
            var lines = PatchMerge.SplitLines(txt);
            Report("line count preserved", cf == 0 && lines.Length == 3 && lines[1] == "B" && lines[2] == "C",
                "conflicts=" + cf + " lines=" + lines.Length + " [" + string.Join("|", lines) + "]");
        }

        Console.WriteLine(L("===== PatchMerge 自检结果: {0}/{1} 通过 =====", _pass, _pass + _fail));
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(string name, string baseT, string oursT, string theirsT, string expect, int expectConflicts)
    {
        string txt; int cf;
        try { (txt, cf, _) = PatchMerge.Merge3(baseT, oursT, theirsT); }
        catch (System.Exception ex) { Report(name, false, "exception: " + ex.Message); return; }
        var got = txt.TrimEnd('\n');
        var ok = got == expect && cf == expectConflicts;
        Report(name, ok, ok ? "" : "expected [" + expect.Replace("\n", " / ") + "] conflicts=" + expectConflicts
                                  + "  actual [" + got.Replace("\n", " / ") + "] conflicts=" + cf);
    }

    private static void Report(string name, bool ok, string detail)
    {
        if (ok) { _pass++; Console.WriteLine("  [PASS] " + name); }
        else { _fail++; Console.WriteLine("  [FAIL] " + name + (detail.Length > 0 ? "  ← " + detail : "")); }
    }
}
