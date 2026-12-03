using static Neutraled.Builder.Lang;
namespace Neutraled.Builder;

/// <summary>Automatic dependency enabling — when B depends on A, A is enabled along with it.
///
/// Background: a player enabled Frostveil, which depends on FrostveilCore, but forgot to enable the core mod
///       → after deploying, a pile of "mod not found" errors.
///
/// Solution: analyze the dependency graph before deploying and automatically add the depended-on mods to the enabled list (notifying the player).
/// </summary>
public static class AutoEnable
{
    public sealed class Result
    {
        public List<string> Added = new();          // ones that were auto-enabled
        public List<string> Missing = new();        // depended on but not installed at all
        public List<string> Cycles = new();         // circular dependencies
    }

    public static Result Resolve(List<ModEntry> allMods, List<ModEntry> enabled)
    {
        var res = new Result();
        var byId = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in allMods)
            if (!byId.ContainsKey(m.Id)) byId[m.Id] = m;

        var enabledIds = new HashSet<string>(enabled.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);

        // Iterate until nothing new is added (handles multi-level dependencies)
        bool changed = true;
        int guard = 0;
        while (changed && guard < 20)
        {
            changed = false;
            guard++;

            foreach (var m in enabled.ToList())
            {
                foreach (var dep in m.Dependencies)
                {
                    // Parse the "id >= 1.0.0" form
                    var depId = dep.Split(' ')[0].Trim();
                    if (depId.Length == 0) continue;
                    if (enabledIds.Contains(depId)) continue;

                    if (byId.TryGetValue(depId, out var target))
                    {
                        // Auto-enable. Task 35: mark it enabled as well — the dependency check, the signature and the
                        // mods.json manifest all read ModEntry.Enabled, so adding it to the list alone left the mod
                        // loaded but still reported as "未启用" and silently kept out of the deploy signature.
                        target.Enabled = true;
                        enabled.Add(target);
                        enabledIds.Add(depId);
                        res.Added.Add(L("{0}（被 {1} 依赖）", target.Name, m.Name));
                        changed = true;
                    }
                    else
                    {
                        res.Missing.Add(L("{0} 依赖 {1}（未安装）", m.Name, depId));
                    }
                }
            }
        }

        return res;
    }

    public static void PrintReport(Result r)
    {
        if (r.Added.Count > 0)
        {
            Paths.Log(L("  依赖自动启用: {0} 个", r.Added.Count));
            foreach (var a in r.Added) Paths.Log($"    + {a}");
        }
        if (r.Missing.Count > 0)
        {
            Paths.Log(L("  缺失依赖: {0} 个（这些 mod 可能无法正常工作）", r.Missing.Count));
            foreach (var m in r.Missing.Distinct().Take(10)) Paths.Log($"    ! {m}");
        }
        if (r.Cycles.Count > 0)
        {
            Paths.Log(L("  循环依赖: {0}", r.Cycles.Count));
            foreach (var c in r.Cycles) Paths.Log($"    ~ {c}");
        }
    }
}
