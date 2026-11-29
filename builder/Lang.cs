using System.Globalization;
using System.Text.Json.Nodes;

namespace Neutraled.Builder;

/// <summary>builder multilingual output (Chinese/English come from compile-time tables, other languages from runtime external language packs).
/// Language source precedence: command line --lang &lt;code&gt; &gt; environment variable NTL_LANG &gt; lang in &lt;game root&gt;/Neutraled/config.json &gt; default zh.
/// Design matches gui/Localizer.cs: translation tables are looked up **by the original Chinese text as key**; on a miss the Chinese is returned as-is (a missing translation never crashes anything, that one line is just not translated).
/// Coverage: **console output** (Console.Write*/Console.Error.*/Paths.Log) and thrown exception messages;
/// log files, generated docs/reports, and JSON/text written to disk always stay Chinese.
/// External language packs (lang/lang_&lt;code&gt;.json) are injected by LangPacks via AddTable; missing keys fall back to Chinese automatically.</summary>
public static class Lang
{
    public static string Current { get; private set; } = "zh";
    public static bool IsEn => Current == "en";

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal);

    /// <summary>Extra language tables: code → (Chinese key → translation)</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> Extra = new(StringComparer.OrdinalIgnoreCase);

    static Lang()
    {
        LangTable_Program.Fill(En);
        LangTable_Deploy.Fill(En);
        LangTable_Mods.Fill(En);
        LangTable_Tools.Fill(En);
        LangTable_Extra.Fill(En);
        LangTable_Features.Fill(En);   // Batch 12: G3M feature parity (profiles/snapshots/restore points/blacklist/GameBanana/queue/plugins/themes/language packs/web UI)
        LangTable_Baseline.Fill(En);   // C1: vanilla backup hygiene / baseline ledger / --verify-backup / --repair-backup
        LangTable_C2.Fill(En);         // C2: deploy writes only to live / archive of live edits / single backup writer
        LangTable_C4.Fill(En);         // C4 P0-1: --deploy-state decides live vanilla/deployed by content hash
        LangTable_Cli.Fill(En);        // C4 P1-1: --help layers / --help --audit / --gen-docs / lint rule 18
        LangTable_Config.Fill(En);     // C4 P1-8 / P1-5: config.json key catalog / single source of truth for language / --config-* / --lang-resolve
        LangTable_P12P13.Fill(En);     // C4 P1-2 / P1-3: unified search / unified download+import / package probing
    }

    /// <summary>Number of entries in the English table (used by --lang-diag).</summary>
    public static int EnCount => En.Count;

    /// <summary>All Chinese keys in the built-in tables (for coverage / template export).
    /// **Compile-time tables only**: external language packs only supplement "Chinese key → translation"; folding them in would
    /// make the set of pending translations depend on which packs are installed (languages without a pack would show artificially low coverage), and statistics would not be reproducible.</summary>
    public static IEnumerable<string> Keys => En.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    public static void Set(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || string.Equals(code, "auto", StringComparison.OrdinalIgnoreCase))
        {
            Current = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
            return;
        }
        // Any language code is accepted: without a matching table, L() falls back to Chinese per entry (no crash, no silently dropped content)
        Current = code.Trim().ToLowerInvariant();
    }

    /// <summary>Switch the current language (used by LangPacks / --lang-use).</summary>
    public static void SetCode(string code) => Set(code);

    /// <summary>Register/override an extra language table (called by LangPacks.LoadExternal).</summary>
    public static void AddTable(string code, IDictionary<string, string> map)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        lock (Extra) Extra[code.Trim().ToLowerInvariant()] = new Dictionary<string, string>(map, StringComparer.Ordinal);
    }

    public static bool HasTable(string code)
    {
        lock (Extra) return Extra.ContainsKey(code);
    }

    /// <summary>Whether a language has the key (zh is always true, en queries the compile-time table, others query extra tables).</summary>
    public static bool Has(string code, string key)
    {
        if (string.Equals(code, "zh", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase)) return En.ContainsKey(key);
        lock (Extra) return Extra.TryGetValue(code, out var t) && t.ContainsKey(key);
    }

    /// <summary>Get the translation for a language; returns the original Chinese (the key itself) when absent.</summary>
    public static string Get(string code, string key)
    {
        if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase)) return En.TryGetValue(key, out var v) ? v : key;
        if (string.Equals(code, "zh", StringComparison.OrdinalIgnoreCase)) return key;
        lock (Extra) return Extra.TryGetValue(code, out var t) && t.TryGetValue(key, out var v2) ? v2 : key;
    }

    /// <summary>Command-line --lang wins; then NTL_LANG; then lang in config.json; otherwise zh.
    /// Resolution logic is centralized in ConfigSchema.ResolveLang (--lang-resolve and the GUI share the same order).</summary>
    public static void Init(string? cliLang, string? gameRoot)
    {
        try
        {
            Set(ConfigSchema.ResolveLang(gameRoot, cliLang).Code);
        }
        catch { /* if the config cannot be read, stay on zh; this must never affect deployment */ }
    }

    /// <summary>Look up and format. {0}/{1}/{{/}} in templates follow string.Format semantics, same as the previous $"..." implementation.</summary>
    public static string L(string zh, params object?[] args)
    {
        var s = zh;
        if (Current == "en") { if (En.TryGetValue(zh, out var en)) s = en; }
        else if (Current != "zh")
        {
            lock (Extra) if (Extra.TryGetValue(Current, out var tbl) && tbl.TryGetValue(zh, out var tr)) s = tr;
        }
        if (args.Length == 0) return s;
        try { return string.Format(s, args); } catch (FormatException) { return s; }
    }
}
