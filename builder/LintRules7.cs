using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extensions (seventh batch, C4 P1-9) — GUI/Studio must no longer hardcode a default chapter.
///
/// Background (A3 audit F01): the GUI had 9 `?? "chapter4"` fallbacks and Studio's "Deploy" button always deployed chapter 4;
/// so when the player chose `all` or nothing, it **silently** degraded to chapter 4 (looks like a bug, but nothing was said).
/// C4 P0-2 changed builder's default target to root; this rule keeps GUI/Studio from growing the same kind of hardcoded default again.
///
/// <list type="number">
/// <item>Rule 19: a string literal "chapter4" in the .cs sources of gui/ or studio/ ⇒ report an error.</item>
/// </list>
/// Exception: explicit enumerations such as a chapter dropdown are legitimate; add the end-of-line comment marker `// ntl:chapter4-ok` to let it pass.</summary>
public static class LintRules7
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
                    if (!line.Contains("\"chapter4\"", StringComparison.Ordinal)) continue;
                    if (line.Contains("ntl:chapter4-ok", StringComparison.Ordinal)) continue;
                    issues.Add(new Lint.Issue
                    {
                        File = rel,
                        Line = i + 1,
                        Rule = L("写死章节默认值"),
                        Message = L("写死了 \"chapter4\" 兜底（C4 P1-9：禁止 all/空值静默降级成第 4 章）。"
                            + "要章节就显式传/选；确属合法列表请在行尾加 // ntl:chapter4-ok"),
                        IsError = true,
                    });
                }
            }
        }
    }
}
