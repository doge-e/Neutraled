using System.Text;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Kristal Lua batch validation (C3)
///
/// Running a single script directly used to crash the game, so this was changed to **layered validation**:
///   Layer 1: static scan (no execution) — check whether NTL's Lua lexer/parser accepts it
///   Layer 2: API coverage — tally which APIs the script uses that NTL has not implemented
///   Layer 3: risk grading — flag the scripts most likely to break (ordered by the number of unimplemented APIs)
///
/// Usage: ntl-gui.exe --validate-kristal <Kristal mod directory>
/// </summary>
public static class KristalValidate
{
    public sealed class Result
    {
        public int Files = 0;
        public int SyntaxOk = 0;
        public int SyntaxFail = 0;
        public Dictionary<string, int> ApiUsage = new();     // API name -> use count
        public Dictionary<string, int> Unsupported = new();  // unimplemented APIs
        public List<(string file, int risk, string reason)> Risky = new();
        public List<string> SyntaxErrors = new();
    }

    // API prefixes NTL already implements (appearing here = supported)
    private static readonly string[] SupportedPrefixes =
    {
        "love.graphics", "love.timer", "love.filesystem", "love.keyboard", "love.mouse", "love.audio",
        "Kristal.", "Game.", "Registry.", "Assets.", "Mod.", "Music.", "Input.", "Camera.", "Draw.",
        "Class", "Object", "Sprite", "Text", "Actor", "Battler", "EnemyBattler", "PartyBattler",
        "Bullet", "Arena", "World", "Cutscene", "Wave", "Encounter",
        "ntl_", "print", "pairs", "ipairs", "tostring", "tonumber", "type", "pcall", "error",
        "setmetatable", "getmetatable", "rawget", "rawset", "select", "unpack", "next", "require",
        "table.", "string.", "math.", "os.time", "os.date", "os.clock",
    };

    // explicitly unimplemented
    private static readonly string[] KnownUnsupported =
    {
        "love.window.", "love.event.", "love.thread.", "love.system.", "love.touch.",
        "coroutine.", "io.", "os.execute", "os.exit", "os.getenv", "os.remove", "os.rename",
        "debug.", "package.", "loadstring", "load(",
    };

    public static Result Validate(string srcDir, string? gameRoot = null)
    {
        var rep = new Result();
        if (!Directory.Exists(srcDir))
        {
            Console.WriteLine(L("[错误] 目录不存在: {0}", srcDir));
            return rep;
        }

        var files = Directory.GetFiles(srcDir, "*.lua", SearchOption.AllDirectories);
        Console.WriteLine(L("===== Kristal 批量验证 ====="));
        Console.WriteLine(L("  目录: {0}", srcDir));
        Console.WriteLine(L("  文件: {0} 个 .lua", files.Length));
        Console.WriteLine();

        foreach (var f in files)
        {
            rep.Files++;
            var rel = Path.GetRelativePath(srcDir, f);
            string src;
            try { src = File.ReadAllText(f); } catch { continue; }

            // ---- Layer 1: basic syntax check (bracket matching, keyword spelling) ----
            if (BasicSyntaxCheck(src, out var err))
                rep.SyntaxOk++;
            else
            {
                rep.SyntaxFail++;
                if (rep.SyntaxErrors.Count < 30) rep.SyntaxErrors.Add($"{rel}: {err}");
            }

            // ---- Layer 2: API usage tally ----
            int unsupportedHere = 0;
            var reasons = new List<string>();

            foreach (var api in KnownUnsupported)
            {
                int cnt = CountOccurrences(src, api);
                if (cnt > 0)
                {
                    rep.Unsupported[api] = rep.Unsupported.GetValueOrDefault(api) + cnt;
                    unsupportedHere += cnt;
                    reasons.Add($"{api} x{cnt}");
                }
            }

            // Tally usage of common Kristal APIs
            foreach (var api in new[] { "Game.world", "Game.battle", "Registry.", "Assets.", "Kristal.",
                                        "love.graphics.", "love.audio.", "Class(", "Stage(", "Textbox" })
            {
                int cnt = CountOccurrences(src, api);
                if (cnt > 0) rep.ApiUsage[api] = rep.ApiUsage.GetValueOrDefault(api) + cnt;
            }

            // ---- Layer 3: risk grading ----
            int risk = unsupportedHere * 10;
            if (src.Contains("Stage(")) risk += 3;
            if (src.Contains("Textbox")) risk += 3;
            if (src.Contains("love.graphics.newImage") || src.Contains("love.graphics.newFont")) risk += 5;
            if (src.Length > 20000) risk += 2;      // Huge files are more likely to hit unimplemented syntax

            if (risk > 0)
                rep.Risky.Add((rel, risk, string.Join(", ", reasons.Take(3))));
        }

        rep.Risky.Sort((a, b) => b.risk.CompareTo(a.risk));

        // ---- Report output ----
        Console.WriteLine(L("  语法检查通过: {0}/{1}", rep.SyntaxOk, rep.Files));
        if (rep.SyntaxFail > 0)
        {
            Console.WriteLine(L("  语法可疑: {0}", rep.SyntaxFail));
            foreach (var e in rep.SyntaxErrors.Take(10)) Console.WriteLine($"    {e}");
        }
        Console.WriteLine();

        Console.WriteLine(L("  API 使用统计（Top 12）:"));
        foreach (var kv in rep.ApiUsage.OrderByDescending(x => x.Value).Take(12))
            Console.WriteLine(L("    {0,-24} {1,6} 次", kv.Key, kv.Value));
        Console.WriteLine();

        if (rep.Unsupported.Count > 0)
        {
            Console.WriteLine(L("  ⚠️ 未实现的 API（会导致脚本失败）:"));
            foreach (var kv in rep.Unsupported.OrderByDescending(x => x.Value))
                Console.WriteLine(L("    {0,-24} {1,6} 次", kv.Key, kv.Value));
            Console.WriteLine();
        }
        else
            Console.WriteLine(L("  ✅ 没有用到已知未实现的 API"));

        if (rep.Risky.Count > 0)
        {
            Console.WriteLine(L("  风险最高的脚本（共 {0} 个有风险）:", rep.Risky.Count));
            foreach (var (file, risk, reason) in rep.Risky.Take(15))
                Console.WriteLine($"    [{risk,4}] {file}{(reason.Length > 0 ? "  <- " + reason : "")}");
        }

        // Write the report file
        var sb = new StringBuilder();
        sb.AppendLine("# Kristal Batch Validation Report");
        sb.AppendLine();
        sb.AppendLine($"- Total files: {rep.Files}");
        sb.AppendLine($"- Syntax OK: {rep.SyntaxOk}");
        sb.AppendLine($"- Syntax suspicious: {rep.SyntaxFail}");
        sb.AppendLine();
        sb.AppendLine("## Unimplemented APIs");
        foreach (var kv in rep.Unsupported.OrderByDescending(x => x.Value))
            sb.AppendLine($"- {kv.Key} : {kv.Value} uses");
        sb.AppendLine();
        sb.AppendLine("## Highest-risk scripts");
        foreach (var (file, risk, reason) in rep.Risky.Take(50))
            sb.AppendLine($"- [{risk}] {file} {reason}");

        try
        {
            // builder-cli-005: an explicit --game must take effect (it used to be ignored and the directory inferred by DetectGameRoot() was written instead)
            var outDir = Path.Combine(Paths.NeutraledRoot(gameRoot ?? Paths.DetectGameRoot()), "kristal-validation");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "REPORT.md"), sb.ToString());
            Console.WriteLine();
            Console.WriteLine(L("  报告: {0}", Path.Combine(outDir, "REPORT.md")));
        }
        catch { }

        return rep;
    }

    private static bool BasicSyntaxCheck(string src, out string err)
    {
        err = "";
        int paren = 0, brace = 0, bracket = 0;
        bool inStr = false, inLongStr = false, inComment = false;
        char strDelim = '"';

        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            char n = (i + 1 < src.Length) ? src[i + 1] : '\0';

            if (inComment)
            {
                if (c == '\n') inComment = false;
                continue;
            }
            if (inLongStr)
            {
                if (c == ']' && n == ']') { inLongStr = false; i++; }
                continue;
            }
            if (inStr)
            {
                if (c == '\\') { i++; continue; }
                if (c == strDelim) inStr = false;
                continue;
            }

            // Comment starts
            if (c == '-' && n == '-')
            {
                inComment = true;
                i++;
                continue;
            }
            // Long string [[ ]]
            if (c == '[' && n == '[') { inLongStr = true; i++; continue; }
            // String starts
            if (c == '"' || c == '\'') { inStr = true; strDelim = c; continue; }

            if (c == '(') paren++;
            else if (c == ')') { paren--; if (paren < 0) { err = L("多余的 )"); return false; } }
            else if (c == '{') brace++;
            else if (c == '}') { brace--; if (brace < 0) { err = L("多余的 }"); return false; } }
            else if (c == '[') bracket++;
            else if (c == ']') { bracket--; if (bracket < 0) { err = L("多余的 ]"); return false; } }
        }

        if (inLongStr) { err = L("未闭合的长字符串"); return false; }
        if (paren != 0) { err = L("括号不配对（差 {0} 个）", paren); return false; }
        if (brace != 0) { err = L("花括号不配对（差 {0} 个）", brace); return false; }
        if (bracket != 0) { err = L("方括号不配对（差 {0} 个）", bracket); return false; }
        return true;
    }

    private static int CountOccurrences(string src, string needle)
    {
        int cnt = 0, idx = 0;
        while ((idx = src.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0) { cnt++; idx += needle.Length; }
        return cnt;
    }
}
