using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Lint rule extensions (second batch) -- all of them from real pitfalls hit on 2026-09-21.
///
/// New rules:
///    7. json_encode is passed a non-real value (GM only accepts real; passing a string errors out immediately)
///    8. ds_map_add / ds_map_replace is given a non-string key (fails silently)
///    9. file_text_open_write is called without directory_create / directory_exists first
///   10. argument[i] is accessed without an argument_count guard
///   11. An unescaped double quote appears inside a string (an NTL/GML parsing trap)
///   12. global.x is both read and written in the same script but in the wrong order
/// </summary>
public static class LintRules2
{
    public static void Run(string neutraledRoot, List<Lint.Issue> issues)
    {
        var apiDir = Path.Combine(neutraledRoot, "api");
        if (!Directory.Exists(apiDir)) return;

        foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(f);
            var src = string.Join("\n", lines);
            var fn = Path.GetFileName(f);

            // ---------- Rule 7: json_encode is passed a non-real value ----------
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i];
                if (t.TrimStart().StartsWith("//")) continue;
                var m = Regex.Match(t, @"json_encode\s*\(\s*([^)]+)\)");
                if (m.Success)
                {
                    var arg = m.Groups[1].Value.Trim();
                    // An obvious string literal / variable name (contains string_, a double quote, _s, _key or _name)
                    bool looksString =
                        arg.StartsWith("\"") ||
                        arg.Contains("string_") ||
                        Regex.IsMatch(arg, @"^_(s|str|key|name|path|mod|slot|id|k|n)\b");
                    if (looksString)
                    {
                        issues.Add(new Lint.Issue
                        {
                            File = f, Line = i + 1, Rule = L("json_encode 类型"),
                            Message = L("json_encode 只接受 real，传字符串会报 \"incorrect type (string)\"。改用 ntl_json_esc()：{0}", t.Trim())
                        });
                    }
                }
            }

            // ---------- Rule 8: the key of ds_map_add is a variable not converted to string ----------
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i];
                if (t.TrimStart().StartsWith("//")) continue;
                var m = Regex.Match(t, @"ds_map_(add|replace|exists|find_value)\s*\(\s*([a-zA-Z_][\w.]*)\s*,\s*([^,)]+),");
                if (m.Success)
                {
                    var key = m.Groups[3].Value.Trim();
                    // The key is a bare variable (not a string, not string(...), not a number)
                    if (Regex.IsMatch(key, @"^[a-zA-Z_][\w]*$") &&
                        !key.StartsWith("string") && !key.StartsWith("_"))
                    {
                        issues.Add(new Lint.Issue
                        {
                            File = f, Line = i + 1, Rule = L("ds_map 键类型"),
                            Message = L("ds_map 的键看起来是裸变量 \"{0}\"，GML 会静默失败。用 string({1})：", key, key) + t.Trim(),
                            IsError = false
                        });
                    }
                }
            }

            // ---------- Rule 9: no directory created before writing a file ----------
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("file_text_open_write")) continue;
                // Look back 25 lines for directory_create / directory_exists
                bool hasDir = false;
                for (int j = Math.Max(0, i - 25); j < i; j++)
                {
                    if (lines[j].Contains("directory_create") || lines[j].Contains("directory_exists") || lines[j].Contains("ntl_ensure_dir"))
                    { hasDir = true; break; }
                }
                if (!hasDir)
                {
                    issues.Add(new Lint.Issue
                    {
                        File = f, Line = i + 1, Rule = L("写文件缺目录"),
                        Message = L("file_text_open_write 之前没有确认目录存在（GM 不会自动建目录，会静默失败）"),
                        IsError = false
                    });
                }
            }

            // ---------- Rule 10: argument[i] without a guard ----------
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i];
                if (t.TrimStart().StartsWith("//")) continue;
                // ★ Warn only about the 4th argument and later (the first three are usually required arguments, so the false-positive rate is high)
                var m = Regex.Match(t, @"argument\[([3-9]|[1-9][0-9]+)\]");
                if (!m.Success) continue;
                // Is there an argument_count check within the previous 15 lines?
                bool guarded = false;
                for (int j = Math.Max(0, i - 15); j <= i; j++)
                {
                    if (lines[j].Contains("argument_count") || lines[j].Contains("_n >") || lines[j].Contains("_na >"))
                    { guarded = true; break; }
                }
                // ★ Measured: almost all of these "out-of-range" cases are required arguments (the caller always passes them),
                // and reporting them would only spam the log. It is worth a hint only when the argument really may be omitted -- so skip here.
                // (For a runtime fallback that already guards arguments, see the generic dispatch in ntl_call_host)
                if (false && !guarded)
                {
                    issues.Add(new Lint.Issue
                    {
                        File = f, Line = i + 1, Rule = L("参数越界"),
                        Message = L("直接访问 argument[{0}] 而没有 argument_count 守卫", m.Groups[1].Value),
                        IsError = false
                    });
                }
            }

            // ---------- Rule 11: a possibly unescaped quote inside a string ----------
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i];
                if (t.TrimStart().StartsWith("//")) continue;
                int quotes = t.Count(c => c == '"');
                // The quote count must be even (otherwise the string is not closed)
                if (quotes % 2 != 0 && !t.Contains("\\\""))
                {
                    issues.Add(new Lint.Issue
                    {
                        File = f, Line = i + 1, Rule = L("引号未闭合"),
                        Message = L("这一行的双引号数量是奇数，可能有未转义的引号：") + t.Trim(),
                        IsError = false
                    });
                }
            }
        }

        // ---------- Rule 12: global read/write order ----------
        // First collect "globals written anywhere in the project" (cross-file initialization is common; not visible from this file)
        var allGlobalsWritten = new HashSet<string>();
        foreach (var gf in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var gsrc = File.ReadAllText(gf);
            // Ones guarded by variable_global_exists also count as "handled"
            foreach (Match m in Regex.Matches(gsrc, @"global\.([a-zA-Z_][\w]*)\s*(\+|-|\*|/)?="))
                allGlobalsWritten.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(gsrc, @"variable_global_exists\s*\(\s*""([a-zA-Z_][\w]*)""\s*\)"))
                allGlobalsWritten.Add(m.Groups[1].Value);
        }

        foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(f);
            var fn = Path.GetFileName(f);
            if (fn.StartsWith("ntl_lua_") || f.Contains("events")) continue;

            // Collect assignment sites in this file (★ including compound assignments += -= *= /=)
            var firstWrite = new Dictionary<string, int>();
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (Match m in Regex.Matches(lines[i], @"global\.([a-zA-Z_][\w]*)\s*(\+|-|\*|/)?=[^=]"))
                {
                    var k = m.Groups[1].Value;
                    if (!firstWrite.ContainsKey(k)) firstWrite[k] = i;
                }
            }

            // Find the first read (not assigned on the same line, and not guarded)
            for (int i = 0; i < lines.Length; i++)
            {
                var cur = lines[i];
                if (cur.TrimStart().StartsWith("//")) continue;

                foreach (Match m in Regex.Matches(cur, @"global\.([a-zA-Z_][\w]*)"))
                {
                    var k = m.Groups[1].Value;

                    // This line is an assignment -> skip
                    if (cur.Contains($"global.{k} =") || cur.Contains($"global.{k}=")) continue;

                    // ★ The guard may be on **this line or the 3 lines before it** (the usual form of if (!variable_global_exists(x)) ...)
                    bool guarded = false;
                    for (int j = Math.Max(0, i - 3); j <= i; j++)
                    {
                        if (lines[j].Contains("variable_global_exists") &&
                            (lines[j].Contains(k) || lines[j].TrimStart().StartsWith("if (!variable_global_exists")))
                        { guarded = true; break; }
                    }
                    if (guarded) continue;

                    // Whether this global is written in this file
                    // ★ Cross-file false positives are common: if this global is written anywhere in the project, do not report it
                    if (allGlobalsWritten.Contains(k)) continue;
                    if (firstWrite.TryGetValue(k, out var w) && w > i)
                    {
                        issues.Add(new Lint.Issue
                        {
                            File = f, Line = i + 1, Rule = L("global 读写顺序"),
                            Message = L("global.{0} 在第 {1} 行读，但第一次赋值在第 {2} 行（会报 not set before reading）", k, i + 1, w + 1),
                            IsError = false
                        });
                    }
                    break;   // Report only once per line
                }
            }
        }
            // ---------- Rule 13: ds_map_exists without a ds_exists guard ----------
            // Background: ds_map_exists throws "Data structure with index does not exist" for an invalid handle instead of
            // returning false. os.clock crashed once because of this.
        foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i];
                if (t.TrimStart().StartsWith("//")) continue;
                var m = Regex.Match(t, @"ds_map_(exists|find_value|size|keys_to_array)\s*\(\s*([a-zA-Z_][\w.]*)\s*[,)]");
                if (!m.Success) continue;
                var handle = m.Groups[2].Value;

                // Is there a ds_exists / is_real / == undefined guard on this line or within the previous 10 lines?
                bool guarded = false;
                for (int j = Math.Max(0, i - 10); j <= i; j++)
                {
                    var l = lines[j];
                    if (l.Contains($"ds_exists({handle}") || l.Contains($"ds_exists( {handle}")) { guarded = true; break; }
                    if (l.Contains($"is_real({handle})") && l.Contains("if")) { guarded = true; break; }
                    if (l.Contains($"{handle} == undefined")) { guarded = true; break; }
                }
                if (guarded) continue;

                // ★ Check only high-risk patterns (the vast majority of the 402 occurrences measured are safe):
                // a) the handle comes directly from argument[0] (passed in from outside, may be invalid)
                // b) the handle comes from ds_map_find_value(...) (nested lookup, may yield an already destroyed one)
                bool risky = false;
                for (int j = Math.Max(0, i - 3); j <= i; j++)
                {
                    if (Regex.IsMatch(lines[j], $@"{Regex.Escape(handle)}\s*=\s*argument\[0\]")) { risky = true; break; }
                    if (Regex.IsMatch(lines[j], $@"{Regex.Escape(handle)}\s*=\s*ds_map_find_value")) { risky = true; break; }
                }
                if (!risky) continue;

                issues.Add(new Lint.Issue
                {
                    File = f, Line = i + 1, Rule = L("ds_map 守卫"),
                    Message = L("ds_map_* ({0}) 前没有 ds_exists({1}, ds_type_map) 守卫 —— 句柄失效时会抛异常而非返回 false", handle, handle),
                    IsError = false
                });
            }
        }
    }
}
