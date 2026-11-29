using System.Drawing;
using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>
/// Syntax colouring rules for NTL Script / GML (dark theme only).
///
/// Order is priority: comments and strings must come first, otherwise `if`, numbers and `a.b` inside a string get recoloured,
/// producing the "three colours in one sentence" mess. `ns.func` comes after keywords and before numbers — it reads more like a "qualified name",
/// which keeps `global.flag` distinguishable from a plain word.
/// </summary>
public static class CodeSyntax
{
    /// <summary>Keywords of GML + NTL Script (union of both: the MER code pane edits both .gml and .ntl).</summary>
    public const string Keywords =
        "if|else|elif|while|do|until|repeat|for|switch|case|default|break|continue|return|exit|with|try|catch|throw|" +
        "var|globalvar|function|new|delete|static|enum|constructor|begin|end|then|and|or|not|xor|div|mod|" +
        "true|false|undefined|noone|other|all|self|global|local|argument|arguments|let|const";

    /// <summary>NTL Script built-in functions (kept in sync with studio's Syntax.Builtins).</summary>
    public static readonly string[] Builtins =
    {
        "log", "debug_on", "debug_off", "version",
        "get_global", "set_global", "var_get", "var_set",
        "inst_all", "inst_nth", "inst_count", "inst_first", "inst_exists",
        "file_read", "file_write", "json_parse_safe",
        "arr_new", "arr_push", "arr_get", "arr_set", "arr_len", "arr_pop", "arr_join",
        "map_new", "map_set", "map_get", "map_has", "map_del", "map_keys",
        "str_len", "str_sub", "str_find", "str_upper", "str_lower", "str_char", "str_split", "str_contains",
        "len", "floor", "ceil", "round", "abs", "min", "max", "sqrt", "power", "sign", "clamp", "lerp",
        "random", "irandom", "string", "real"
    };

    public sealed class Rule
    {
        public string Name = "";
        public Regex Pattern = new("$^");
        public Color Color = Color.White;
        public bool Bold;
    }

    /// <summary>Highlight rules in priority order (first match wins). Colours approximate VS Code Dark+.</summary>
    public static List<Rule> Build()
    {
        var kw = "\\b(?:" + Keywords + ")\\b";
        var bi = "\\b(?:" + string.Join("|", Builtins) + ")\\b";
        return new List<Rule>
        {
            new() { Name = "comment", Pattern = new Regex(@"//[^\n]*|/\*[\s\S]*?\*/", RegexOptions.Compiled), Color = Color.FromArgb(106, 153, 85) },
            new() { Name = "string",  Pattern = new Regex("\"(?:[^\"\\\\]|\\\\.)*\"|'(?:[^'\\\\]|\\\\.)*'", RegexOptions.Compiled), Color = Color.FromArgb(206, 145, 120) },
            new() { Name = "keyword", Pattern = new Regex(kw, RegexOptions.Compiled), Color = Color.FromArgb(86, 156, 214), Bold = true },
            new() { Name = "builtin", Pattern = new Regex(bi, RegexOptions.Compiled), Color = Color.FromArgb(220, 220, 170) },
            new() { Name = "nsfunc",  Pattern = new Regex(@"[A-Za-z_]\w*\.[A-Za-z_]\w*", RegexOptions.Compiled), Color = Color.FromArgb(197, 134, 192) },
            new() { Name = "number",  Pattern = new Regex(@"\b\d+(?:\.\d+)?\b", RegexOptions.Compiled), Color = Color.FromArgb(181, 206, 168) }
        };
    }
}
