using System.Text;

namespace Neutraled.Builder;

/// <summary>
/// New script "unwrapping".
///
/// Background (measured): a GML 2.3 function-library entry's source looks like this ——
///     function dj_path(arg0) { ... }
/// QueueReplace it **verbatim** as the script body into gml_Script_dj_path, and UTMT's CodeImportGroup treats this
/// as a "function definition" and creates an extra empty-shell script to hold the function binding (measured: the output gains
/// gml_Script_dj_path_gml_Script_dj_path with 0 instructions). A runtime call by name dj_path(...) then returns 0
/// —— this is the real culprit of the chapter1 Code Error: ini_open(0) fails silently, and the following ini_read_* reports
/// "Trying to read from undefined INI file".
///
/// Fix: split function definitions before injection, one standalone script per function (script name = function name), source = function body +
/// at the start bind argument0..N to same-named local variables (a GML script body has no named parameters). Scripts with a bare function body (Neutraled's
/// own api/*.gml, 60fps_layer's fps_ntl_*) were already correct; Split returns them unchanged and they are unaffected.
/// </summary>
public static class ScriptUnwrap
{
    private sealed class FuncDef
    {
        public string Name = "";
        public List<(string Name, string? Default)> Params = new();
        public int Start;          // Position of the 'function' keyword (top level)
        public int BodyStart;      // After '{'
        public int BodyEnd;        // Position of the matching '}' (exclusive)
        public int End;            // After the matching '}'
        public int NestedFunctions;
    }

    /// <summary>
    /// Split a gml file into several (script name, source) pairs. Returns one entry unchanged when there are no function definitions.
    /// </summary>
    public static List<(string name, string source)> Split(string baseName, string text, out string note)
    {
        var result = new List<(string name, string source)>();
        var defs = FindTopLevelFunctions(text);
        if (defs.Count == 0)
        {
            note = "";
            result.Add((baseName, text));
            return result;
        }

        // Top-level code outside definitions (usually only blank lines/comments) → still one script under the file name
        var glue = new StringBuilder();
        int pos = 0;
        foreach (var d in defs) { glue.Append(text, pos, d.Start - pos); pos = d.End; }
        glue.Append(text, pos, text.Length - pos);
        var glueText = glue.ToString();
        bool pure = Mask(glueText).Replace(";", " ").Trim().Length == 0;

        if (!pure) result.Add((baseName, glueText.Trim()));
        foreach (var d in defs) result.Add((d.Name, BuildBody(text, d)));

        int nested = defs.Sum(d => d.NestedFunctions);
        note = $"{defs.Count} function(s) -> standalone scripts{(pure ? "" : " + top-level code")}" + (nested > 0 ? $" (★ {nested} nested function definitions not unwrapped)" : "");
        return result;
    }

    private static string BuildBody(string text, FuncDef d)
    {
        var sb = new StringBuilder();
        sb.Append("// [Neutraled] unwrapped from function definition: function ").Append(d.Name).Append('(')
          .Append(string.Join(", ", d.Params.Select(p => p.Default == null ? p.Name : p.Name + " = " + p.Default)))
          .Append(")\r\n");
        sb.Append("// A GML script body has no named parameters, so bind argument<i> to same-named locals here.\r\n");
        for (int i = 0; i < d.Params.Count; i++)
            sb.Append("var ").Append(d.Params[i].Name).Append(" = argument").Append(i).Append(";\r\n");
        for (int i = 0; i < d.Params.Count; i++)
        {
            var p = d.Params[i];
            if (p.Default != null)
                sb.Append("if (is_undefined(").Append(p.Name).Append(")) { ").Append(p.Name).Append(" = ").Append(p.Default).Append("; }\r\n");
        }
        sb.Append(text, d.BodyStart, d.BodyEnd - d.BodyStart);
        return sb.ToString();
    }

    /// <summary>Replace strings/comments with spaces (same length, same newlines) so brackets can be counted and keywords found safely.</summary>
    public static string Mask(string s)
    {
        var a = s.ToCharArray();
        int i = 0, n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (c == '/' && i + 1 < n && s[i + 1] == '/')
            {
                while (i < n && s[i] != '\n') { a[i] = ' '; i++; }
            }
            else if (c == '/' && i + 1 < n && s[i + 1] == '*')
            {
                a[i] = ' '; a[i + 1] = ' '; i += 2;
                while (i < n && !(s[i] == '*' && i + 1 < n && s[i + 1] == '/')) { if (s[i] != '\n') a[i] = ' '; i++; }
                if (i < n) { a[i] = ' '; if (i + 1 < n) a[i + 1] = ' '; i += 2; }
            }
            else if (c == '"' || c == '\'')
            {
                char q = c; a[i] = ' '; i++;
                while (i < n && s[i] != q)
                {
                    if (s[i] == '\\') { a[i] = ' '; i++; if (i < n) { if (s[i] != '\n') a[i] = ' '; i++; } }
                    else { if (s[i] != '\n') a[i] = ' '; i++; }
                }
                if (i < n) { a[i] = ' '; i++; }
            }
            else i++;
        }
        return new string(a);
    }

    private static List<FuncDef> FindTopLevelFunctions(string text)
    {
        var mask = Mask(text);
        var list = new List<FuncDef>();
        int depth = 0, i = 0;
        while (i < mask.Length)
        {
            char c = mask[i];
            if (c == '{') { depth++; i++; continue; }
            if (c == '}') { depth--; i++; continue; }
            if (depth == 0 && c == 'f' && IsWordStart(mask, i) && string.CompareOrdinal(mask, i, "function", 0, 8) == 0 && IsWordEnd(mask, i + 8))
            {
                var d = ParseDef(text, mask, i);
                if (d != null) { list.Add(d); i = d.End; continue; }
            }
            i++;
        }
        return list;
    }

    private static int CountTopLevelFunctions(string text)
    {
        var mask = Mask(text);
        int depth = 0, i = 0, n = 0;
        while (i < mask.Length)
        {
            char c = mask[i];
            if (c == '{') { depth++; i++; continue; }
            if (c == '}') { depth--; i++; continue; }
            if (depth == 0 && c == 'f' && IsWordStart(mask, i) && string.CompareOrdinal(mask, i, "function", 0, 8) == 0 && IsWordEnd(mask, i + 8)) { n++; }
            i++;
        }
        return n;
    }

    private static bool IsWordStart(string mask, int i)
        => i == 0 || !(char.IsLetterOrDigit(mask[i - 1]) || mask[i - 1] == '_');

    private static bool IsWordEnd(string mask, int i)
        => i >= mask.Length || !(char.IsLetterOrDigit(mask[i]) || mask[i] == '_');

    private static FuncDef? ParseDef(string text, string mask, int start)
    {
        int i = start + 8;
        while (i < mask.Length && char.IsWhiteSpace(mask[i])) i++;
        int ns = i;
        while (i < mask.Length && (char.IsLetterOrDigit(mask[i]) || mask[i] == '_')) i++;
        if (i == ns) return null;
        var name = text.Substring(ns, i - ns);
        while (i < mask.Length && char.IsWhiteSpace(mask[i])) i++;
        if (i >= mask.Length || mask[i] != '(') return null;
        int ps = ++i, pdepth = 1;
        while (i < mask.Length)
        {
            if (mask[i] == '(') pdepth++;
            else if (mask[i] == ')') { pdepth--; if (pdepth == 0) break; }
            i++;
        }
        if (i >= mask.Length) return null;
        var paramText = text.Substring(ps, i - ps);
        i++;
        while (i < mask.Length && char.IsWhiteSpace(mask[i])) i++;
        if (i >= mask.Length || mask[i] != '{') return null;
        int bodyStart = i + 1, bdepth = 1, j = bodyStart;
        while (j < mask.Length)
        {
            if (mask[j] == '{') bdepth++;
            else if (mask[j] == '}') { bdepth--; if (bdepth == 0) break; }
            j++;
        }
        if (j >= mask.Length) return null;
        var body = text.Substring(bodyStart, j - bodyStart);
        return new FuncDef
        {
            Name = name,
            Params = ParseParams(paramText),
            Start = start,
            BodyStart = bodyStart,
            BodyEnd = j,
            End = j + 1,
            NestedFunctions = CountTopLevelFunctions(body),
        };
    }

    private static List<(string Name, string? Default)> ParseParams(string s)
    {
        var res = new List<(string, string?)>();
        int depth = 0, start = 0;
        for (int i = 0; i <= s.Length; i++)
        {
            bool split = false;
            if (i == s.Length) split = true;
            else
            {
                char c = s[i];
                if (c == '(' || c == '[') depth++;
                else if (c == ')' || c == ']') depth--;
                else if (c == ',' && depth == 0) split = true;
            }
            if (!split) continue;
            var part = s.Substring(start, i - start).Trim();
            start = i + 1;
            if (part.Length == 0) continue;
            string pname = part; string? pdef = null;
            int eq = IndexOfAssign(part);
            if (eq > 0) { pname = part.Substring(0, eq).Trim(); pdef = part.Substring(eq + 1).Trim(); }
            if (pname.Length > 0 && (char.IsLetter(pname[0]) || pname[0] == '_')) res.Add((pname, pdef));
        }
        return res;
    }

    private static int IndexOfAssign(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '=') continue;
            if (i + 1 < s.Length && s[i + 1] == '=') { i++; continue; }
            if (i > 0 && (s[i - 1] == '!' || s[i - 1] == '<' || s[i - 1] == '>' || s[i - 1] == '=')) continue;
            return i;
        }
        return -1;
    }
}
