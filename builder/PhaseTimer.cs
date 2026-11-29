using System.Diagnostics;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Per-phase deploy timing (added 2026-09-27). Goal: a full chapter rebuild takes 100–170 s, so first measure how much time "load artifact / baseline change set / inject each section / write to disk"
/// each take, then decide where to optimize. The overhead is negligible (it only reads a Stopwatch); it is on for the whole --deploy run and the summary goes through Paths.Log.
/// </summary>
public static class PhaseTimer
{
    private static readonly Stopwatch Sw = new();
    private static readonly List<(string Label, double Ms)> Marks = new();
    private static long _last;

    /// <summary>Switch: on by default.</summary>
    public static bool Enabled = true;

    /// <summary>Called when a chapter's deploy starts (clears the previous mark).</summary>
    public static void Reset()
    {
        if (!Enabled) return;
        Marks.Clear();
        Sw.Restart();
        _last = 0;
    }

    /// <summary>Record a segment: elapsed time since the previous mark (or Reset), with the label naming **the segment that just ended**.</summary>
    public static void Mark(string label)
    {
        if (!Enabled) return;
        var now = Sw.ElapsedMilliseconds;
        Marks.Add((label, now - _last));
        _last = now;
    }

    /// <summary>Print the summary for this run: seconds per segment + share + total.</summary>
    public static void Summary(string scope)
    {
        if (!Enabled || Marks.Count == 0) return;
        var total = Sw.ElapsedMilliseconds;
        Paths.Log(L("  [计时] {0} 合计 {1} s", scope, (total / 1000.0).ToString("F1")));
        foreach (var m in Marks)
        {
            var sec = (m.Ms / 1000.0).ToString("F1");
            var pct = (total > 0 ? m.Ms * 100.0 / total : 0).ToString("F0");
            Paths.Log(L("    {0} — {1} s（{2}%）", m.Label, sec, pct));
        }
    }
}
