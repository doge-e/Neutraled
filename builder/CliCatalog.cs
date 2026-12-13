using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Command-line switch catalog (C4 / P0-4): the <b>single source of truth</b>, used for argument validation, conflict detection, --help auditing, and documentation generation.
///
/// Background: before 1.0.7 the main switch had no default branch — a mistyped switch was **silently ignored** (for example,
/// <c>--deploy --chapterr chapter2</c> deployed the default chapter), and because CliFeatures scanned first it would also
/// silently drop the --deploy in <c>--deploy --gb-search x</c> (A3 audit F02/F03). This file maintains every legal switch:
/// only switches matched by <see cref="Known"/> are accepted; <see cref="RequiresValue"/> backs the "missing value" message,
/// and <see cref="FeatureSwitches"/> backs conflict detection for "feature switches must not be mixed with the main command".
///
/// When adding a switch you **must** register it here too (otherwise argument validation treats it as an unknown switch and exits 2) —
/// this is deliberate: better to let the developer notice immediately than to have silent drops again.</summary>
public static class CliCatalog
{
    /// <summary>Every legal switch (main switch + CliFeatures feature switches + named options of feature commands).</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "--accept-base-drift", "--add-external", "--adopt-current", "--all-slots", "--api-doc", "--as", "--as-delta", "--asset-guard",
        "--bside-list",
        "--audit-inputscan", "--author", "--auto-stop", "--base", "--base-mod", "--block-add",
        "--block-list", "--block-remove", "--cache-applied", "--cache-check", "--cache-clear", "--cache-dedup", "--cache-max-set",
        "--cache-list", "--cache-max", "--chapter", "--chars", "--charset", "--check", "--conflicts",
        "--content-check", "--convert-kristal", "--delete-after", "--delete-file", "--deploy", "--deploy-all",
        "--deploy-state", "--desc", "--diff-override", "--diff-verbose", "--doctor", "--dry-run",
        "--dump", "--dumpall", "--ensure-watcher", "--export-packs", "--export-shaders", "--ext-args",
        "--extract", "--extract-diff", "--fast-deploy", "--fetch", "--fetch-mod", "--file",
        "--find", "--focus-test", "--font-name", "--font-native", "--font-probe", "--font-source",
        "--force", "--force-timelines", "--fork", "--from", "--from-font", "--full-deploy",
        "--game", "--gameinfo", "--gb-files", "--gb-install", "--gb-search", "--gb-type",
        "--flag915", "--from-slot", "--gen-docs", "--gml-check", "--help", "--ignore-unknown", "--import-all", "--import-delta", "--import-kristal",
        "--import-kristal-map", "--import-mod", "--info", "--install", "--install-id", "--install-url", "--jobs", "--json",
        "--keep", "--kind", "--kristal-console", "--kristal-console-restore", "--kristal-ensure", "--kristal-merge",
        "--lang", "--lang-coverage", "--lang-list", "--lang-template", "--lang-use", "--launch",
        "--layer-from-base", "--link-saves", "--lint", "--list", "--listobjs", "--listrooms",
        "--listsprites", "--make-bside", "--make-cjk-font", "--make-icon", "--map-id", "--map-out",
        "--merge-selftest", "--mod-force", "--mod-install", "--mod-list", "--mode", "--model",
        "--name", "--new-chapter", "--new-mod", "--no-backup", "--no-blocklist", "--no-cache", "--no-install",
        "--no-launch", "--no-open", "--no-root", "--no-save-rename", "--no-start", "--no-timeline", "--no-timelines", "--no-update-check",
        "--note", "--out", "--pack", "--per-page", "--platform-info", "--plugin-disable", "--plugin-enable",
        "--plugin-hooks", "--plugin-info", "--plugin-install", "--plugin-list", "--plugin-remove", "--probe-code",
        "--probe-object", "--probe-selftest", "--probe-timeline-runtime", "--project-check", "--profile", "--profile-copy", "--profile-delete",
        "--profile-export", "--profile-import", "--profile-list", "--profile-new", "--profile-rename", "--profile-show",
        "--profile-use", "--queue-add", "--queue-list", "--queue-remove", "--queue-run", "--repair-backup",
        "--repair-saves", "--restore-apply", "--restore-chapter", "--restore-create", "--restore-delete", "--restore-export",
        "--restore-session",
        "--phase", "--restore-import", "--restore-list", "--restore-save", "--room", "--route-probe", "--save-list",
        "--search", "--self-check", "--selftest", "--send-f2", "--send-keys", "--send-text",
        "--size", "--slot", "--smoke", "--snapshot-auto", "--snapshot-create", "--snapshot-delete",
        "--snapshot-import", "--snapshot-list", "--snapshot-use", "--source-font", "--sprite", "--src",
        "--baseline", "--backup-status", "--config-get", "--config-keys", "--config-migrate", "--config-set", "--frontend-matrix",
        "--lang-migrate", "--lang-resolve",
        "--template", "--theme-import", "--theme-list", "--theme-show", "--theme-use",
        "--ttf", "--uninstall", "--update-check", "--url", "--validate-kristal", "--verify",
        "--verify-backup", "--verify-refcopy", "--version", "--watch-autostart", "--watch-external", "--web",
        "--with", "--workspace-config", "--workspace-conflicts", "--workspace-dependencies", "--workspace-filter",
        "--workspace-open", "--workspace-resources", "--workspace-validate", "--yes",
        "--mod-id", "--workspace-package", "--workspace-create", "--workspace-install",
        "--workspace-update", "--workspace-uninstall", "--workspace-recover",
        "--workspace-installed", "--workspace-install-check", "--ntlmod-check",
        "--ntlmod-manifest", "--ntlmod-integrity", "--ntlmod-pack",
        "--ntlmod-extract", "--ntlmod-migrate", "--ntlmod-convert",
    };

    /// <summary>Switches that must be followed by a value (missing value → usage error, exit 2). A value starting with - counts as missing.</summary>
    private static readonly HashSet<string> RequiresValue = new(StringComparer.Ordinal)
    {
        "--as", "--asset-guard", "--audit-inputscan", "--author", "--base", "--baseline", "--cache-max", "--cache-max-set", "--chapter",
        "--config-get", "--config-set",
        "--add-external", "--chars", "--charset", "--convert-kristal", "--dump", "--dumpall", "--export-packs",
        "--export-shaders", "--ext-args", "--extract", "--extract-diff", "--fetch", "--fetch-mod", "--find",
        "--focus-test", "--font-name", "--font-source", "--fork", "--from", "--from-font", "--gb-type",
        "--flag915", "--from-slot", "--game", "--import-delta", "--import-kristal", "--import-kristal-map", "--import-mod", "--install-id", "--install-url",
        "--jobs", "--kristal-merge", "--lang", "--layer-from-base", "--link-saves",
        "--list", "--listobjs", "--listsprites", "--map-id", "--map-out",
        "--mod-install", "--mode", "--model", "--name", "--new-chapter", "--new-mod",
        "--out", "--pack", "--per-page", "--probe-code", "--probe-object", "--project-check", "--room", "--route-probe",
        "--phase", "--search", "--send-keys", "--send-text", "--size", "--slot",
        "--source-font", "--sprite", "--src", "--template", "--ttf", "--validate-kristal",
        "--verify-refcopy", "--with", "--workspace-config", "--workspace-conflicts", "--workspace-dependencies",
        "--workspace-filter", "--workspace-open", "--workspace-resources", "--workspace-validate",
        "--mod-id", "--workspace-package", "--workspace-create", "--workspace-install",
        "--workspace-update", "--workspace-uninstall", "--workspace-recover",
        "--workspace-installed", "--workspace-install-check", "--ntlmod-check",
        "--ntlmod-manifest", "--ntlmod-integrity", "--ntlmod-pack",
        "--ntlmod-extract", "--ntlmod-migrate", "--ntlmod-convert",
    };

    /// <summary>Main command switch → internal command name (a command may have several switch aliases).</summary>
    private static readonly Dictionary<string, string> CommandSwitches = new(StringComparer.Ordinal)
    {
        ["--deploy"] = "deploy",
        ["--lint"] = "lint",
        ["--deploy-all"] = "deploy-all",
        ["--audit-inputscan"] = "audit-inputscan",
        ["--doctor"] = "doctor",
        ["--smoke"] = "smoke",
        ["--api-doc"] = "api-doc",
        ["--selftest"] = "selftest",
        ["--probe-timeline-runtime"] = "probe-timeline-runtime",
        ["--new-mod"] = "new-mod",
        ["--info"] = "info",
        ["--verify"] = "verify",
        ["--dump"] = "dump",
        ["--list"] = "list",
        ["--import-delta"] = "import-delta",
        ["--search"] = "search",
        ["--fetch"] = "fetch",
        ["--sprite"] = "sprite",
        ["--listsprites"] = "listsprites",
        ["--restore-chapter"] = "restore",
        ["--restore-session"] = "restore-session",
        ["--gen-docs"] = "gen-docs",
        ["--verify-backup"] = "verify-backup",
        ["--repair-backup"] = "repair-backup",
        ["--baseline"] = "baseline",
        ["--backup-status"] = "backup-status",
        ["--frontend-matrix"] = "frontend-matrix",
        ["--config-keys"] = "config-keys",
        ["--config-get"] = "config-get",
        ["--config-set"] = "config-set",
        ["--config-migrate"] = "config-migrate",
        ["--lang-resolve"] = "lang-resolve",
        ["--lang-migrate"] = "lang-migrate",
        ["--deploy-state"] = "deploy-state",
        ["--version"] = "version",
        ["--find"] = "find",
        ["--listobjs"] = "listobjs",
        ["--listrooms"] = "listrooms",
        ["--gameinfo"] = "gameinfo",
        ["--import-kristal-map"] = "import-kristal-map",
        ["--install"] = "install",
        ["--install-id"] = "install-id",
        ["--install-url"] = "install-url",
        ["--route-probe"] = "route-probe",
        ["--mod-install"] = "mod-install",
        ["--import-mod"] = "import-mod",
        ["--extract-diff"] = "extract-diff",
        ["--layer-from-base"] = "layer-from-base",
        ["--probe-code"] = "probe-code",
        ["--project-check"] = "project-check",
        ["--workspace-create"] = "workspace-create",
        ["--workspace-install"] = "workspace-install",
        ["--workspace-update"] = "workspace-update",
        ["--workspace-uninstall"] = "workspace-uninstall",
        ["--workspace-recover"] = "workspace-recover",
        ["--workspace-installed"] = "workspace-installed",
        ["--workspace-install-check"] = "workspace-install-check",
        ["--ntlmod-check"] = "ntlmod-check",
        ["--ntlmod-manifest"] = "ntlmod-manifest",
        ["--ntlmod-integrity"] = "ntlmod-integrity",
        ["--ntlmod-pack"] = "ntlmod-pack",
        ["--ntlmod-extract"] = "ntlmod-extract",
        ["--ntlmod-migrate"] = "ntlmod-migrate",
        ["--ntlmod-convert"] = "ntlmod-convert",
        ["--workspace-open"] = "workspace-open",
        ["--workspace-validate"] = "workspace-validate",
        ["--workspace-config"] = "workspace-config",
        ["--workspace-conflicts"] = "workspace-conflicts",
        ["--workspace-resources"] = "workspace-resources",
        ["--workspace-dependencies"] = "workspace-dependencies",
        ["--verify-refcopy"] = "verify-refcopy",
        ["--probe-selftest"] = "probe-selftest",
        ["--merge-selftest"] = "merge-selftest",
        ["--probe-object"] = "probe-object",
        ["--asset-guard"] = "asset-guard",
        ["--export-shaders"] = "export-shaders",
        ["--export-packs"] = "export-packs",
        ["--kristal-merge"] = "kristal-merge",
        ["--conflicts"] = "conflicts",
        ["--watch-external"] = "watch-external",
        ["--ensure-watcher"] = "ensure-watcher",
        ["--focus-test"] = "focus-test",
        ["--send-text"] = "focus-test",
        ["--send-keys"] = "focus-test",
        ["--update-check"] = "update-check",
        ["--adopt-current"] = "adopt-current",
        ["--fetch-mod"] = "fetch-mod",
        ["--mod-list"] = "mod-list",
        ["--uninstall"] = "uninstall",
        ["--save-list"] = "save-list",
        ["--restore-save"] = "restore-save",
        ["--cache-list"] = "cache-list",
        ["--make-icon"] = "make-icon",
        ["--cache-clear"] = "cache-clear",
        ["--cache-max-set"] = "cache-max-set",
        ["--cache-dedup"] = "cache-dedup",
        ["--cache-applied"] = "cache-applied",
        ["--launch"] = "launch",
        ["--make-bside"] = "make-bside",
        ["--bside-list"] = "bside-list",
        ["--dumpall"] = "dumpall",
        ["--link-saves"] = "link-saves",
        ["--repair-saves"] = "repair-saves",
        ["--room"] = "room",
        ["--pack"] = "pack",
        ["--import-kristal"] = "import-kristal",
        ["--convert-kristal"] = "convert-kristal",
        ["--validate-kristal"] = "validate-kristal",
        ["--new-chapter"] = "new-chapter",
        ["--fork"] = "new-chapter",
        // C4 P1-4 / builder-cli-006: these main commands had no mapping before ⇒ combination detection and spelling suggestions could not see them
        ["--add-external"] = "add-external",
        ["--import-all"] = "import-all",
        ["--extract"] = "extract",
        ["--font-probe"] = "font-probe",
        ["--make-cjk-font"] = "make-cjk-font",
        ["--font-native"] = "font-native",
        ["--content-check"] = "content-check",
        ["--cache-check"] = "cache-check",
        ["--watch-autostart"] = "watch-autostart",
        ["--kristal-console"] = "kristal-console",
        ["--kristal-ensure"] = "kristal-ensure",
        ["--kristal-console-restore"] = "kristal-console-restore",
    };

    /// <summary>Feature switches owned by CliFeatures: appearing together with a main command is a usage error (they used to be silently dropped).</summary>
    private static readonly HashSet<string> FeatureSwitches = new(StringComparer.Ordinal)
    {
        "--block-add", "--block-list", "--block-remove", "--gb-files", "--gb-install", "--gb-search",
        "--lang-coverage", "--lang-list", "--lang-template", "--lang-use", "--platform-info", "--plugin-disable",
        "--plugin-enable", "--plugin-hooks", "--plugin-info", "--plugin-install", "--plugin-list", "--plugin-remove",
        "--profile-copy", "--profile-delete", "--profile-export", "--profile-import", "--profile-list", "--profile-new",
        "--profile-rename", "--profile-show", "--profile-use", "--queue-add", "--queue-list", "--queue-remove",
        "--queue-run", "--restore-apply", "--restore-create", "--restore-delete", "--restore-export", "--restore-import",
        "--restore-list", "--snapshot-auto", "--snapshot-create", "--snapshot-delete", "--snapshot-import", "--snapshot-list",
        "--snapshot-use", "--theme-import", "--theme-list", "--theme-show", "--theme-use", "--web",
    };

    /// <summary>Every legal switch (for read-only enumeration: --help catalog audit, --gen-docs, lint rule 16).</summary>
    public static IEnumerable<string> KnownNames => Known;

    public static bool IsKnown(string arg) => Known.Contains(arg);
    public static bool RequiresValueOf(string arg) => RequiresValue.Contains(arg);
    public static bool IsFeatureSwitch(string arg) => FeatureSwitches.Contains(arg);

    /// <summary>Returns the command name for the first main-command switch in argv; returns null when there is no main command.
    /// Note: this only **scans**, it does not validate values — validation happens in one place, the default branch of the main switch.</summary>
    public static string? MainCommand(string[] args)
    {
        foreach (var a in args)
            if (CommandSwitches.TryGetValue(a, out var cmd)) return cmd;
        return null;
    }

    /// <summary>Same as <see cref="MainCommand"/>, but returns the matched switch itself (for error messages).
    /// When ignoreVersion=true, skips --version (for a feature command, --version is a named option; see builder-cli-004).</summary>
    public static string? MainCommandSwitch(string[] args, bool ignoreVersion = false)
    {
        foreach (var a in args)
        {
            if (ignoreVersion && a == "--version") continue;
            if (CommandSwitches.ContainsKey(a)) return a;
        }
        return null;
    }

    /// <summary>All main commands appearing in argv (deduplicated by command name, keeping first-appearance order).
    /// UX-24: multiple main commands used to mean "the last one wins" (--deploy --info left only info); this list is used for conflict detection.</summary>
    public static List<string> MainCommandsDistinct(string[] args, bool ignoreVersion = false)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in args)
        {
            if (ignoreVersion && a == "--version") continue;
            if (CommandSwitches.TryGetValue(a, out var cmd) && seen.Add(cmd)) list.Add(cmd);
        }
        return list;
    }

    /// <summary>List of main commands (edit-distance candidates for unknown-command hints).</summary>
    public static IEnumerable<string> CommandNames => CommandSwitches.Keys;

    /// <summary>Spelling suggestions: switches within edit distance ≤2 of the input (at most 5), empty when there are none.</summary>
    public static List<string> Suggest(string arg)
    {
        var res = new List<(string name, int dist)>();
        foreach (var k in Known)
        {
            var d = Distance(arg, k);
            if (d <= 2) res.Add((k, d));
        }
        return res.OrderBy(x => x.dist).ThenBy(x => x.name, StringComparer.Ordinal)
                  .Take(5).Select(x => x.name).ToList();
    }

    private static int Distance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
