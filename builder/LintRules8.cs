using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extensions (eighth batch, wrapping up C4 P1-11) — the switches a frontend passes to builder must actually exist.
///
/// Background (A3 audit F19/R8): GUI and Studio call builder by assembling arguments through <c>RunBuilderAsync("--xxx")</c>.
/// Previously nothing validated such strings: if builder renamed a switch, or a frontend typo added one letter, argument validation judged it as an
/// "unknown switch" → the frontend feature silently broke while <c>--lint</c> stayed all green. Since C4 P0-4 builder exits 2 on an unknown switch,
/// and this rule surfaces such errors at the lint stage instead.
///
/// <list type="number">
/// <item>Rule 20: in gui/ and studio/, the builder call lines (including RunBuilder / RunBuilderAsync / Arguments =) must have their
/// "--xxx" literals present in CliCatalog.Known, otherwise report an error.</item>
/// </list>
/// Exception: if an argument really is not a builder switch (e.g. the frontend's own --headless) and happens to appear on such lines, add the end-of-line marker
/// <c>// ntl:switch-ok</c> to let it pass.</summary>
public static class LintRules8
{
    public static void Run(string neutraledRoot, List<Lint.Issue> issues)
    {
        foreach (var dir in new[] { "gui", "studio" })
        {
            var root = Path.Combine(neutraledRoot, dir);
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(neutraledRoot, file).Replace('\\', '/');
                // Skip build artifacts (obj/bin hold generated code, not product sources)
                if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
                string[] lines;
                try { lines = File.ReadAllLines(file); } catch { continue; }
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (!line.Contains("RunBuilder", StringComparison.Ordinal) &&
                        !line.Contains("Arguments =", StringComparison.Ordinal)) continue;
                    if (line.Contains("ntl:switch-ok", StringComparison.Ordinal)) continue;
                    foreach (var token in ExtractSwitches(line))
                    {
                        if (CliCatalog.IsKnown(token)) continue;
                        issues.Add(new Lint.Issue
                        {
                            File = rel,
                            Line = i + 1,
                            Rule = L("开关不存在"),
                            Message = L("调用了命令行目录里不存在的开关 {0}（C4 P1-11：前端调 builder 的开关必须真实存在，"
                                + "否则运行时会 exit 2 且功能静默失效）。确认不是 builder 参数就加行尾 // ntl:switch-ok", token),
                            IsError = true,
                        });
                    }
                }
            }
        }
    }

    /// <summary>Extract the "--xxx"-shaped string literals from one source line (keeping order of appearance, deduplicated).</summary>
    private static IEnumerable<string> ExtractSwitches(string line)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        while (i < line.Length)
        {
            var q = line.IndexOf('"', i);
            if (q < 0) yield break;
            var end = line.IndexOf('"', q + 1);
            if (end < 0) yield break;
            var lit = line.Substring(q + 1, end - q - 1);
            i = end + 1;
            if (lit.Length < 3 || lit[0] != '-' || lit[1] != '-') continue;
            var ok = true;
            for (var k = 2; k < lit.Length; k++)
            {
                var ch = lit[k];
                if (!(ch >= 'a' && ch <= 'z') && !(ch >= '0' && ch <= '9') && ch != '-') { ok = false; break; }
            }
            if (ok && seen.Add(lit)) yield return lit;
        }
    }
}
