using System.Text;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Static checks — automates detection of the pitfalls we keep stepping into.
///
/// Pitfalls this project has actually hit (each one wasted a lot of debugging time):
///   1. **Script file name ≠ function name** → cross-script calls compile into variable access → silent failure (hit 3 times!)
///   2. **Missing global. prefix** → written as an instance variable, then read from global on the next line → "not set before reading it"
///   3. **global.X is read but never initialized anywhere** → runtime error
///   4. **Non-real handle passed to a ds_map function** → Code Error
///   5. **Indexing [0] on an empty array** → Execution Error
///   6. **\`===\` inside a string** → NTL tokenizer error
///   7. **for / var / continue used in NTL** → syntax error
/// </summary>
public static class Lint
{
    public sealed class Issue
    {
        public string File = "";
        public int Line;
        public string Rule = "";
        public string Message = "";
        public bool IsError = true;
        public override string ToString() =>
            L("{0} {1}:{2}  {3}\n         {4}", (IsError ? L("[错误]") : L("[警告]")), Path.GetFileName(File), Line, Rule, Message);
    }

    public static List<Issue> Run(string neutraledRoot)
    {
        var issues = new List<Issue>();
        var apiDir = Path.Combine(neutraledRoot, "api");
        var liveDir = Path.Combine(neutraledRoot, "live");
        var modsDir = Path.Combine(neutraledRoot, "mods");

        // ---------- Rule 1: api/*.gml file name must equal the function name ----------
        if (Directory.Exists(apiDir))
        {
            foreach (var f in Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories))
            {
                var baseName = Path.GetFileNameWithoutExtension(f);
                if (baseName.StartsWith("_")) continue;                   // a leading underscore marks an internal file
                if (f.Contains(Path.Combine("api", "events"))) continue;  // events/ holds event code, no function-name rule

                var firstLines = File.ReadAllLines(f).Take(12).ToArray();
                var m = firstLines.Select(l => Regex.Match(l, @"^///?\s*([A-Za-z_][A-Za-z0-9_]*)\s*\("))
                                  .FirstOrDefault(x => x.Success);
                if (m == null) continue;   // no function doc comment, skip
                var fn = m.Groups[1].Value;
                if (fn != baseName)
                {
                    issues.Add(new Issue
                    {
                        File = f, Line = 1, Rule = L("文件名≠函数名"),
                        Message = L("文件 '{0}.gml' 注释里声明的是 '{1}()'。\n", baseName, fn) +
                                  L("        → 跨脚本调用会被编译成变量访问，**静默失败**（不报错但函数不执行）\n") +
                                  L("        → 修复：把文件重命名为 '{0}.gml'", fn)
                    });
                }
            }
        }

        // ---------- Rules 2/3: missing global. prefix + uninitialized global ----------
        var gmlFiles = new List<string>();
        if (Directory.Exists(apiDir)) gmlFiles.AddRange(Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories));
        if (Directory.Exists(liveDir)) gmlFiles.AddRange(Directory.GetFiles(liveDir, "*.gml", SearchOption.AllDirectories));

        var initialized = new HashSet<string>(StringComparer.Ordinal);
        var readOnlyCheck = new List<(string file, int line, string name)>();

        foreach (var f in gmlFiles)
        {
            var lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var code = StripComment(line);

                // Collect initializations: global.X = / variable_global_set("X") / !variable_global_exists("X")
                foreach (Match m in Regex.Matches(code, @"global\.([A-Za-z_][A-Za-z0-9_]*)\s*="))
                    initialized.Add(m.Groups[1].Value);
                foreach (Match m in Regex.Matches(code, @"variable_global_exists\s*\(\s*""([A-Za-z_][A-Za-z0-9_]*)""\s*\)"))
                    initialized.Add(m.Groups[1].Value);
                foreach (Match m in Regex.Matches(code, @"variable_global_set\s*\(\s*""([A-Za-z_][A-Za-z0-9_]*)"""))
                    initialized.Add(m.Groups[1].Value);

                // Collect reads (those wrapped in try{} count as safe and are skipped)
                var inTry = code.Contains("try") && code.Contains("catch");
                foreach (Match m in Regex.Matches(code, @"global\.([A-Za-z_][A-Za-z0-9_]*)"))
                {
                    if (inTry) continue;   // a read protected by try/catch is not a problem
                    readOnlyCheck.Add((f, i + 1, m.Groups[1].Value));
                }

                // Rule 2: bare variable assignment (probably a missing global.)
                // Of the form "    ntl_xxx = 0;" (leading indentation + identifier = value, and not a var declaration)
                var bare = Regex.Match(code, @"^\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*[^=]");
                if (bare.Success && !GmBuiltins.Contains(bare.Groups[1].Value))
                {
                    var nm = bare.Groups[1].Value;
                    // Exclude obvious locals (already declared with var in the same file)
                    var isLocal = Regex.IsMatch(string.Join("\n", lines), $@"\bvar\s+{Regex.Escape(nm)}\b");
                    if (!isLocal && !code.TrimStart().StartsWith("//"))
                    {
                        issues.Add(new Issue
                        {
                            File = f, Line = i + 1, Rule = L("疑似漏 global. 前缀"), IsError = false,
                            Message = L("'{0} = ...' 没有 var 也没有 global. → 会写成**实例变量**\n", nm) +
                                      L("        → 若下一行读 'global.{0}' 会报 'not set before reading it'\n", nm) +
                                      L("        → 修复：改成 'global.{0} = ...' 或 'var {1} = ...'", nm, nm)
                        });
                    }
                }
            }
        }

        // Rule 3: globals that are read but never initialized
        foreach (var (file, line, name) in readOnlyCheck)
        {
            if (name == "ntl_" || name.Length < 3) continue;
            if (!initialized.Contains(name) && !name.StartsWith("flag"))
            {
                issues.Add(new Issue
                {
                    File = file, Line = line, Rule = L("global 变量从未初始化"),
                    Message = L("读取了 'global.{0}'，但整个 api/live 里没有任何地方初始化它\n", name) +
                              L("        → 运行时会报 'global variable name \'{0}\' ... not set before reading it'", name)
                });
            }
        }

        // ---------- Rule 4: non-real values passed to ds_map functions ----------
        foreach (var f in gmlFiles)
        {
            var lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                var code = StripComment(lines[i]);
                if (Regex.IsMatch(code, @"ds_map_(exists|find_value|size|keys_to_array|clear|destroy)\s*\(\s*"""))
                {
                    issues.Add(new Issue
                    {
                        File = f, Line = i + 1, Rule = L("ds_map 传了字符串句柄"),
                        Message = L("ds_map_* 的第一个参数必须是 real 句柄；传字符串会直接 Code Error\n") +
                                  L("        → 修复：先 is_real() 守卫，或改用登记表判定")
                    });
                }
            }
        }

        // ---------- Rule 5: syntax landmines in live/*.ntl ----------
        if (Directory.Exists(liveDir))
        {
            foreach (var f in Directory.GetFiles(liveDir, "*.ntl", SearchOption.AllDirectories))
            {
                var lines = File.ReadAllLines(f);
                for (int i = 0; i < lines.Length; i++)
                {
                    var code = StripComment(lines[i]);
                    if (Regex.IsMatch(code, @"\bfor\s*\("))
                        issues.Add(new Issue { File = f, Line = i + 1, Rule = L("NTL 不支持 for"), Message = L("NTL 只有 while 循环，请改用 while") });
                    if (Regex.IsMatch(code, @"(^|[^.\w])var\s+[A-Za-z_]"))
                        issues.Add(new Issue { File = f, Line = i + 1, Rule = L("NTL 不支持 var"), Message = L("NTL 用 'let x = 1;' 而不是 var") });
                    if (Regex.IsMatch(code, @"\bcontinue\s*;"))
                        issues.Add(new Issue { File = f, Line = i + 1, Rule = L("NTL 不支持 continue"), Message = L("用 if 包裹代替 continue") });
                    if (Regex.IsMatch(code, @"\[[0-9]+\]\s*[=;.)]") )
                        issues.Add(new Issue { File = f, Line = i + 1, Rule = L("NTL 不支持数组下标"), Message = L("用 arr_get(a, i) / arr_set(a, i, v)") });
                    var strMatch = Regex.Match(code, @"""[^""]*===[^""]*""");
                    if (strMatch.Success)
                        issues.Add(new Issue { File = f, Line = i + 1, Rule = L("字符串含 ==="), Message = L("=== 会破坏 NTL tokenizer，请改用 [标记] 之类") });
                }
            }
        }

        // ---------- Rule 6: required mod.json fields ----------
        if (Directory.Exists(modsDir))
        {
            foreach (var mj in Directory.GetFiles(modsDir, "mod.json", SearchOption.AllDirectories))
            {
                try
                {
                    var text = File.ReadAllText(mj);
                    foreach (var req in new[] { "\"id\"", "\"name\"" })
                        if (!text.Contains(req))
                            issues.Add(new Issue
                            {
                                File = mj, Line = 1, Rule = L("mod.json 缺字段"), IsError = false,
                                Message = L("缺少 {0} 字段（建议补上，便于依赖引用与显示）", req)
                            });
                }
                catch { }
            }
        }

                // ---------- Second batch of rules (LintRules2) ----------
        LintRules2.Run(neutraledRoot, issues);

        // ---------- Third batch of rules (LintRules3: anti-regression for user-facing text) ----------
        LintRules3.Run(neutraledRoot, issues);

        // ---------- Fourth batch of rules (LintRules4: local variables must be declared first) ----------
        LintRules4.Run(neutraledRoot, issues);

        // ---------- Fifth batch of rules (LintRules5: resource indexes must not be hardcoded) ----------
        LintRules5.Run(neutraledRoot, issues);

        // ---------- Sixth batch of rules (LintRules6: the CLI directory must not drift from --help, C4 P1-1) ----------
        LintRules6.Run(issues);

        // ---------- Seventh batch of rules (LintRules7: GUI/Studio must not hardcode chapter defaults, C4 P1-9) ----------
        LintRules7.Run(neutraledRoot, issues);

        // ---------- Eighth batch of rules (LintRules8: switches the front end passes to the builder must exist, C4 P1-11) ----------
        LintRules8.Run(neutraledRoot, issues);

return issues;
    }

    /// <summary>GML built-in variables (safe to assign bare; these are not "missing global.")</summary>
    private static readonly HashSet<string> GmBuiltins = new(StringComparer.Ordinal)
    {
        "keyboard_string", "keyboard_lastchar", "keyboard_lastkey", "keyboard_key",
        "room", "room_speed", "room_width", "room_height",
        "x", "y", "xstart", "ystart", "xprevious", "yprevious",
        "hspeed", "vspeed", "speed", "direction", "gravity", "gravity_direction",
        "friction", "image_index", "image_speed", "image_alpha", "image_angle",
        "image_xscale", "image_yscale", "image_blend", "depth", "visible", "solid",
        "persistent", "alarm", "sprite_index", "mask_index", "path_index",
        "health", "lives", "score", "lives", "object_index", "id",
        "width", "height", "bbox_left", "bbox_right", "bbox_top", "bbox_bottom",
        "mouse_x", "mouse_y", "mouse_button", "view_xview", "view_yview",
        "current_time", "delta_time", "fps", "fps_real", "application_surface",
        "argument", "argument0", "argument1", "argument2", "argument3", "argument4",
        "argument5", "argument6", "argument7", "argument8", "argument9",
        "argument10", "argument11", "argument12", "argument13", "argument14", "argument15",
        "argument_count", "result", "self", "other", "all", "noone", "global",
        "working_directory", "program_directory", "game_save_id", "temp_directory",
        "_x", "_y", "_w", "_h", "_i", "_n", "_k", "_v", "_s", "_t", "_e", "_c", "_r", "_l", "_p"
    };

    private static string StripComment(string line)
    {
        var i = line.IndexOf("//", StringComparison.Ordinal);
        return i >= 0 ? line.Substring(0, i) : line;
    }

    /// <summary>CLI entry point: returns the exit code (0 = no errors)</summary>
    public static int RunCli(string neutraledRoot)
    {
        Console.WriteLine(L("===== Neutraled 静态检查 (lint) ====="));
        Console.WriteLine(L("  扫描: {0}", neutraledRoot));
        var issues = Run(neutraledRoot);
        var errors = issues.Where(x => x.IsError).ToList();
        var warns = issues.Where(x => !x.IsError).ToList();

        if (issues.Count == 0)
        {
            Console.WriteLine(L("  ✅ 没有发现问题"));
            return 0;
        }

        if (errors.Count > 0)
        {
            Console.WriteLine(L("\n--- 错误 {0} 个（必须修）---", errors.Count));
            foreach (var e in errors) Console.WriteLine("  " + e);
        }
        if (warns.Count > 0)
        {
            Console.WriteLine(L("\n--- 警告 {0} 个（建议修）---", warns.Count));
            foreach (var w in warns) Console.WriteLine("  " + w);
        }
        Console.WriteLine(L("\n合计: {0} 错误 / {1} 警告", errors.Count, warns.Count));
        return errors.Count > 0 ? 1 : 0;
    }
}
