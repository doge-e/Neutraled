using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extensions (sixth batch, C4 P1-1) — guarding the CLI catalogue against regressions.
///
/// Background (A3 audit): 1.0.7 had 182 switches, of which 63 were missing from --help, 47 from docs, and 26 from both;
/// the root cause was that "valid switches" and "switch descriptions" were maintained separately. C4 consolidated them into
/// <see cref="CliCatalog.KnownNames"/> (valid) and <see cref="CliCatalogDetails.All"/> (descriptions),
/// and this rule keeps the two from drifting:
/// <list type="number">
/// <item>Rule 18a: every switch in Known must have a catalogue entry (otherwise --help all cannot show it);</item>
/// <item>Rule 18b: every catalogue entry must correspond to a Known switch (otherwise typing it is judged an "unknown switch");</item>
/// <item>Rule 18c: there may be only one catalogue entry per name.</item>
/// </list></summary>
public static class LintRules6
{
    public static void Run(List<Lint.Issue> issues)
    {
        var known = new HashSet<string>(CliCatalog.KnownNames, StringComparer.Ordinal);
        var catalog = new HashSet<string>(CliCatalogDetails.All.Select(e => e.Name), StringComparer.Ordinal);

        foreach (var name in known.Where(k => !catalog.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
        {
            issues.Add(new Lint.Issue
            {
                File = "CliCatalogDetails.cs",
                Line = 1,
                Rule = L("命令行目录缺条目"),
                Message = L("开关 {0} 在 CliCatalog.Known 里，但 CliCatalogDetails 没有对应条目（--help all 里看不到它）", name),
                IsError = true,
            });
        }

        foreach (var name in catalog.Where(k => !known.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
        {
            issues.Add(new Lint.Issue
            {
                File = "CliCatalogDetails.cs",
                Line = 1,
                Rule = L("命令行目录多条目"),
                Message = L("开关 {0} 有目录条目，但不在 CliCatalog.Known（用户按它输入会被判未知开关）", name),
                IsError = true,
            });
        }

        foreach (var dup in CliCatalogDetails.All.GroupBy(e => e.Name).Where(g => g.Count() > 1)
                     .Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal))
        {
            issues.Add(new Lint.Issue
            {
                File = "CliCatalogDetails.cs",
                Line = 1,
                Rule = L("命令行目录重复条目"),
                Message = L("开关 {0} 在 CliCatalogDetails 里登记了多次", dup),
                IsError = true,
            });
        }
    }
}
