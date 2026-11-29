using System.Text;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extension (fourth batch, 2026-09-27) —— local variables must be declared first.
///
/// New rule:
///  16. api/**/*.gml or live/**/*.gml reads a **local variable** of the form _xxx, but the whole file contains neither
///      var _xxx nor a function/anonymous-function parameter with that name ⇒ it will definitely blow up at runtime:
///
///          Variable obj_darkcontroller._k(115339, -2147483648) not set before reading it.
///          at gml_Script_ntl_cfg_row (line -1)
///
///      Real incident: api/ntl_cfg_row.gml wrote var _vis = (_k >= _off && _k < _off + 7) ? 1 : 0;
///      but omitted var _k = argument[0]; ⇒ entering the CONFIG page popped a Code Error (nat-13 bricked on real hardware).
///      Note that _k used to be treated as a "bare-usable name" by Lint.GmBuiltins, so old rules 2/3 missed it —— this rule
///      judges by "is it declared anywhere in the file" and ignores the whitelist.
///
/// Exception: skip the file if the marker ntl:novar-exempt appears anywhere in it (for cases that genuinely need bare instance variables).
/// </summary>
public static class LintRules4
{
    private const string Exempt = "ntl:novar-exempt";

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex LineComment = new(@"//[^\n]*", RegexOptions.Compiled);
    private static readonly Regex StrLit = new("\"(?:[^\"\\\\\n]|\\\\.)*\"", RegexOptions.Compiled);
    private static readonly Regex FnDef = new(@"\bfunction\s+(_?[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);
    private static readonly Regex FnParams = new(@"\bfunction\s*(?:[A-Za-z_][A-Za-z0-9_]*)?\s*\(([^)]*)\)", RegexOptions.Compiled);
    private static readonly Regex CatchParam = new(@"\bcatch\s*\(\s*(_?[A-Za-z_][A-Za-z0-9_]*)\s*\)", RegexOptions.Compiled);
    private static readonly Regex LocalUse = new(@"(?<![.\w$""])(_[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);
    private static readonly Regex Ident = new(@"^_?[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static void Run(string neutraledRoot, List<Lint.Issue> issues)
    {
        var dirs = new[] { Path.Combine(neutraledRoot, "api"), Path.Combine(neutraledRoot, "live") };
        var files = new List<string>();
        foreach (var d in dirs) if (Directory.Exists(d)) files.AddRange(Directory.GetFiles(d, "*.gml", SearchOption.AllDirectories));

        foreach (var f in files)
            foreach (var (nm, line) in ScanFile(f))
                issues.Add(new Lint.Issue
                {
                    File = f, Line = line, Rule = L("局部变量未声明"), IsError = true,
                    Message = L("读取了 '{0}'，但整个文件里没有 var {0} = …，也不是函数参数。\n", nm) +
                              L("        → 运行期会直接弹 Code Error：\"Variable <object>.{0} not set before reading it\"\n", nm) +
                              L("        → 修复：改用 argument[n]，或先声明 var {0} = …;", nm)
                });
    }

    /// <summary>Scan a single .gml file and return all local variables that are "read but not declared" (name + line number).
    /// doctor's rule 4 (variable definition) reuses it as well —— doctor used to watch only the three names _a0/_a1/_a2,
    /// so it missed _k (api/ntl_cfg_row.gml) and _a4 (api/ntl_love_host.gml), which crashed on real hardware.</summary>
    public static List<(string name, int line)> ScanFile(string path)
    {
        var result = new List<(string, int)>();
        var raw = File.ReadAllText(path);
        if (raw.Contains(Exempt)) return result;

        var code = StrLit.Replace(BlockComment.Replace(raw, " "), "\"\"");
        code = LineComment.Replace(code, " ");

        var declared = new HashSet<string>(StringComparer.Ordinal);
        CollectVars(code, declared);
        foreach (Match m in FnDef.Matches(code)) declared.Add(m.Groups[1].Value);
        foreach (Match m in FnParams.Matches(code))
            foreach (var part in m.Groups[1].Value.Split(','))
            {
                var p2 = part.Trim().Split('=')[0].Trim();
                if (Ident.IsMatch(p2)) declared.Add(p2);
            }
        foreach (Match m in CatchParam.Matches(code)) declared.Add(m.Groups[1].Value);

        var lines = code.Split('\n');
        var reported = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < lines.Length; i++)
            foreach (Match m in LocalUse.Matches(lines[i]))
            {
                var nm = m.Groups[1].Value;
                if (nm.Length < 2 || declared.Contains(nm) || reported.Contains(nm)) continue;
                // Assignment targets (_x = / _x += / _x[0] = …) are not "reads"; GameMaker creates an instance variable on the spot
                var after = lines[i].Substring(m.Index + m.Length);
                if (Regex.IsMatch(after, @"^\s*(\[[^\]]*\]\s*)?(=(?!=)|\+=|-=|\*=|/=|\|=|&=|\^=|%=)")) continue;
                reported.Add(nm);
                result.Add((nm, i + 1));
            }
        return result;
    }

    /// <summary>Collect all local variable names declared with var in a GML file.
    /// ★ Do not use a whole "var + up to semicolon" regex: a var inside a lambda body gets swallowed by the outer greedy match,
    ///   so declarations like var _desc = … get missed ⇒ false positives (the first version reported 7 of them).</summary>
    private static void CollectVars(string code, HashSet<string> declared)
    {
        foreach (Match m in Regex.Matches(code, @"\bvar\b"))
        {
            int i = m.Index + m.Length, depth = 0;
            var sb = new StringBuilder();
            for (; i < code.Length; i++)
            {
                char c = code[i];
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']' || c == '}') { if (depth == 0) break; depth--; }
                else if (c == ';' && depth == 0) break;
                sb.Append(c);
            }
            var text = sb.ToString();
            var parts = new List<string>();
            int d2 = 0, start = 0;
            for (int k = 0; k < text.Length; k++)
            {
                char c = text[k];
                if (c == '(' || c == '[' || c == '{') d2++;
                else if (c == ')' || c == ']' || c == '}') d2--;
                else if (c == ',' && d2 == 0) { parts.Add(text.Substring(start, k - start)); start = k + 1; }
            }
            parts.Add(text.Substring(start));
            foreach (var p in parts)
            {
                var nm = Regex.Match(p.Trim(), @"^(_?[A-Za-z_][A-Za-z0-9_]*)");
                if (nm.Success) declared.Add(nm.Groups[1].Value);
            }
        }
    }
}
