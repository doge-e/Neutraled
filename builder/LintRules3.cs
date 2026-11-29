using System.Text;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extensions (third batch, i18n batch 11 on 2026-09-26) — guarding against string regressions.
///
/// New rules:
///  13. Hardcoded CJK literals in user-visible console output (use ntl_t("key") / ntl_ts("key", [...]) instead)
///  14. A key referenced by ntl_t/ntl_ts/ntl_tf("key") is missing from the string table (at runtime only the key name itself is shown)
///  15. The zh / en key sets of the string table are asymmetric, a value is empty, or the {n} placeholders do not match
///
/// Exception: skip when the line holding the statement contains the marker ntl:i18n-exempt (for statements that intentionally place Chinese and English side by side).
/// Parts intentionally kept in Chinese (ntl_log dev logs, injected artifacts, generated docs) are not covered by this rule.
/// </summary>
public static class LintRules3
{
    private const string Exempt = "ntl:i18n-exempt";
    private static readonly string[] ConsoleFns =
        { "ntl_console_log", "ntl_console_write", "ntl_console_warn", "ntl_console_err" };
    private static readonly string[] TableFns = { "ntl_t", "ntl_ts", "ntl_tf" };
    private static readonly string[] TableFiles = { "ntl_i18n_init.gml", "ntl_i18n_out.gml" };

    private static readonly Regex Cjk = new(@"[\u3000-\u303F\u4E00-\u9FFF\uFF00-\uFFEF]", RegexOptions.Compiled);
    private static readonly Regex StrLit = new("\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
    private static readonly Regex AddEntry = new(@"ds_map_add\(\s*_(zh|en)\s*,\s*""((?:[^""\\]|\\.)*)""\s*,\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"\{\d\}", RegexOptions.Compiled);

    public static void Run(string neutraledRoot, List<Lint.Issue> issues)
    {
        var dirs = new[] { Path.Combine(neutraledRoot, "api"), Path.Combine(neutraledRoot, "live") };
        var files = new List<string>();
        foreach (var d in dirs) if (Directory.Exists(d)) files.AddRange(Directory.GetFiles(d, "*.gml", SearchOption.AllDirectories));
        var apiDir = Path.Combine(neutraledRoot, "api");
        if (files.Count == 0) return;

        // ---------- Rules 14/15: parse the string table first so rules 13/14 can use it ----------
        var zh = new Dictionary<string, string>(StringComparer.Ordinal);
        var en = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tf in TableFiles)
        {
            var p = Path.Combine(apiDir, tf);
            if (!File.Exists(p)) continue;
            var t = File.ReadAllText(p);
            foreach (Match m in AddEntry.Matches(t))
            {
                var lang = m.Groups[1].Value;
                var k = Unescape(m.Groups[2].Value);
                var v = Unescape(m.Groups[3].Value);
                if (lang == "zh") zh[k] = v; else en[k] = v;   // A later write under the same key wins, matching the runtime ds_map_add semantics
            }
        }

        foreach (var tf in TableFiles)
        {
            var p = Path.Combine(apiDir, tf);
            if (!File.Exists(p)) continue;
            var t = File.ReadAllText(p);
            foreach (Match m in AddEntry.Matches(t))
            {
                var lang = m.Groups[1].Value;
                var k = Unescape(m.Groups[2].Value);
                var v = Unescape(m.Groups[3].Value);
                var line = LineNumberOf(t, m.Index);
                if (v.Length == 0)
                {
                    issues.Add(new Lint.Issue { File = p, Line = line, Rule = L("文案空值"), Message = L("键 '{0}' 的 {1} 译文为空", k, lang) });
                    continue;
                }
                var other = lang == "zh" ? en.GetValueOrDefault(k) : zh.GetValueOrDefault(k);
                if (other == null)
                {
                    issues.Add(new Lint.Issue { File = p, Line = line, Rule = L("文案缺一侧"), Message = L("键 '{0}' 只有 {1} 一侧，另一种语言会显示键名本身", k, lang) });
                    continue;
                }
                var a = string.Join(",", Placeholder.Matches(v).Select(x => x.Value).Distinct().OrderBy(x => x, StringComparer.Ordinal));
                var b = string.Join(",", Placeholder.Matches(other).Select(x => x.Value).Distinct().OrderBy(x => x, StringComparer.Ordinal));
                if (a != b)
                    issues.Add(new Lint.Issue { File = p, Line = line, Rule = L("占位符不一致"), Message = L("键 '{0}'：{1} 用 [{2}] 而另一种语言用 [{3}]", k, lang, a, b) });
            }
        }

        // ---------- Rule 13: hardcoded Chinese in console output ----------
        // ---------- Rule 14: references to missing keys ----------
        foreach (var f in files)
        {
            var raw = File.ReadAllText(f);
            var code = MaskNonCode(raw);
            bool isTable = TableFiles.Contains(Path.GetFileName(f));

            if (!isTable)
            {
                foreach (var fn in ConsoleFns)
                {
                    int at = 0;
                    while ((at = code.IndexOf(fn, at, StringComparison.Ordinal)) >= 0)
                    {
                        int after = at + fn.Length;
                        if (after < code.Length && (char.IsLetterOrDigit(code[after]) || code[after] == '_')) { at = after; continue; }
                        int open = code.IndexOf('(', after);
                        if (open < 0) break;
                        int close = MatchParen(code, open);
                        if (close < 0) { at = after; continue; }

                        var seg = raw.Substring(open, close - open + 1);
                        var segCode = code.Substring(open, close - open + 1);
                        bool exempt = LineText(raw, at).Contains(Exempt, StringComparison.Ordinal);

                        var wrapped = new List<(int s, int e)>();
                        foreach (var tf in TableFns)
                        {
                            int p = 0;
                            while ((p = segCode.IndexOf(tf, p, StringComparison.Ordinal)) >= 0)
                            {
                                int q = segCode.IndexOf('(', p);
                                if (q < 0) break;
                                int r = MatchParen(segCode, q);
                                if (r < 0) break;
                                wrapped.Add((q, r));
                                p = r;
                            }
                        }

                        if (!exempt)
                        {
                            foreach (Match m in StrLit.Matches(seg))
                            {
                                if (!Cjk.IsMatch(m.Groups[1].Value)) continue;
                                int abs = open + m.Index;
                                if (wrapped.Any(w => abs > open + w.s && abs < open + w.e)) continue;
                                issues.Add(new Lint.Issue
                                {
                                    File = f,
                                    Line = LineNumberOf(raw, abs),
                                    Rule = L("文案硬编码"),
                                    Message = L("控制台输出里有硬编码中文 \"{0}\"。\n", m.Groups[1].Value) +
                                              L("        → 用户可见文本必须走文案表：ntl_console_log(ntl_ts(\"键名\", [参数]));\n") +
                                              L("        → 词条加在 api/ntl_i18n_out.gml（zh 原文 + en 译文）；故意中英并排则加标记 {0}", Exempt)
                                });
                            }
                        }
                        at = close;
                    }
                }
            }

            if (isTable) continue;
            var lines = raw.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var lineCode = code.Substring(LineStart(raw, i), line.Length);
                foreach (var tf in TableFns)
                {
                    int p = 0;
                    while ((p = lineCode.IndexOf(tf + "(", p, StringComparison.Ordinal)) >= 0)
                    {
                        if (p > 0 && (char.IsLetterOrDigit(lineCode[p - 1]) || lineCode[p - 1] == '_')) { p += tf.Length; continue; }
                        int q = p + tf.Length + 1;
                        while (q < line.Length && (line[q] == ' ' || line[q] == '\t')) q++;
                        if (q >= line.Length || line[q] != '"') { p += tf.Length; continue; }
                        int e = line.IndexOf('"', q + 1);
                        if (e < 0) { p += tf.Length; continue; }
                        var key = line.Substring(q + 1, e - q - 1);
                        if (key.Length > 0 && !zh.ContainsKey(key))
                            issues.Add(new Lint.Issue
                            {
                                File = f, Line = i + 1, Rule = L("词条缺失"),
                                Message = L("引用了不存在的键 '{0}' —— ntl_t 会原样返回键名，界面会显示 \"{0}\"", key)
                            });
                        p = e + 1;
                    }
                }
            }
        }
    }

    /// <summary>Replace comments (// to end of line, /* */ spans) and string literals with equal-length blanks, keeping indices/line numbers in one-to-one correspondence.</summary>
    private static string MaskNonCode(string src)
    {
        var a = src.ToCharArray();
        bool inStr = false, inLine = false, inBlock = false;
        for (int i = 0; i < a.Length; i++)
        {
            char c = a[i], n = i + 1 < a.Length ? a[i + 1] : '\0';
            if (inLine) { if (c == '\n') inLine = false; else a[i] = ' '; continue; }
            if (inBlock) { if (c == '*' && n == '/') { a[i] = ' '; a[i + 1] = ' '; i++; inBlock = false; } else if (c != '\n') a[i] = ' '; continue; }
            if (inStr)
            {
                if (c == '\\') { a[i] = ' '; if (i + 1 < a.Length && a[i + 1] != '\n') { a[i + 1] = ' '; i++; } continue; }
                if (c == '"') { inStr = false; a[i] = ' '; continue; }
                if (c != '\n') a[i] = ' ';
                continue;
            }
            if (c == '"') { inStr = true; a[i] = ' '; continue; }
            if (c == '/' && n == '/') { inLine = true; a[i] = ' '; continue; }
            if (c == '/' && n == '*') { inBlock = true; a[i] = ' '; a[i + 1] = ' '; i++; continue; }
        }
        return new string(a);
    }

    private static int MatchParen(string s, int open)
    {
        int depth = 0;
        for (int i = open; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') { depth--; if (depth == 0) return i; }
        }
        return -1;
    }

    private static int LineNumberOf(string src, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < src.Length; i++) if (src[i] == '\n') line++;
        return line;
    }

    /// <summary>Start index of line (0-based) `line`; out of range returns 0.</summary>
    private static int LineStart(string src, int line)
    {
        int at = 0;
        for (int i = 0; i < line; i++)
        {
            int nx = src.IndexOf('\n', at);
            if (nx < 0) return 0;
            at = nx + 1;
        }
        return at;
    }

    /// <summary>The full original line containing `index` (without the newline).</summary>
    private static string LineText(string src, int index)
    {
        int s = index, e = index;
        while (s > 0 && src[s - 1] != '\n') s--;
        while (e < src.Length && src[e] != '\n') e++;
        return src.Substring(s, e - s);
    }

    private static string Unescape(string s) => s.Replace("\\\"", "\"").Replace("\\\\", "\\");
}
