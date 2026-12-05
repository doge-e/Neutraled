using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>One source unit fed to the GML symbol index. The buffer unit may not exist on disk.</summary>
internal sealed record GmlCodeUnit(string Path, string Display, string Text, bool ReadOnly = false, bool IsBuffer = false);

internal enum GmlSymbolKind { Script, Function, Define, GlobalVar }

internal sealed record GmlSymbol(
    string Name,
    GmlSymbolKind Kind,
    string Path,
    string Display,
    int Line,
    int Column,
    bool ReadOnly,
    string Signature)
{
    public string KindLabel => Kind switch
    {
        GmlSymbolKind.Script => "script",
        GmlSymbolKind.Function => "function",
        GmlSymbolKind.Define => "macro",
        _ => "globalvar",
    };
}

internal sealed record GmlReference(
    string Name,
    string Path,
    string Display,
    int Line,
    int Column,
    bool ReadOnly,
    string Snippet,
    bool IsResource);

internal enum GmlDiagnosticSeverity { Info, Warning, Error }

internal sealed record GmlDiagnostic(GmlDiagnosticSeverity Severity, string Message, string Path, int Line)
{
    public string SeverityLabel => Severity switch
    {
        GmlDiagnosticSeverity.Error => "error",
        GmlDiagnosticSeverity.Warning => "warning",
        _ => "info",
    };
}

/// <summary>
/// Task 71: a first, deliberately small GML symbol index.
///
/// It indexes named function declarations, #define/#macro names, globalvar declarations and script file names.
/// It never guesses: anonymous function expressions, commented-out code and string literals produce no symbols.
/// References are only collected for names that are either defined here or present in the known resource set, so
/// arbitrary local variables do not flood the index.
/// </summary>
internal sealed class GmlSymbolIndex
{
    private static readonly Regex FunctionDef = new(
        @"(?m)^[ \t]*function[ \t]+([A-Za-z_][A-Za-z0-9_]*)[ \t]*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DefineDef = new(
        @"(?m)^[ \t]*#[ \t]*(?:define|macro)[ \t]+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex GlobalVarDef = new(
        @"(?m)^[ \t]*globalvar[ \t]+([^;\r\n]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Identifier = new(
        @"\b[A-Za-z_][A-Za-z0-9_]*\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AnonymousFunction = new(
        @"\bfunction[ \t]*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] ResourcePrefixes = { "scr_", "obj_", "spr_", "rm_", "snd_", "bg_", "fnt_" };

    private readonly List<GmlSymbol> _definitions = new();
    private readonly List<GmlReference> _references = new();
    private readonly List<GmlDiagnostic> _diagnostics = new();

    private GmlSymbolIndex() { }

    public IReadOnlyList<GmlSymbol> Definitions => _definitions;
    public IReadOnlyList<GmlReference> References => _references;
    public IReadOnlyList<GmlDiagnostic> Diagnostics => _diagnostics;
    public int DefinitionCount => _definitions.Count;
    public int ReferenceCount => _references.Count;
    public int DiagnosticCount => _diagnostics.Count;
    public bool BufferIncluded { get; private set; }

    public IEnumerable<GmlSymbol> FindDefinitions(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Array.Empty<GmlSymbol>();
        return _definitions.Where(d => d.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<GmlReference> FindReferences(string? name, int limit = 500)
    {
        if (string.IsNullOrWhiteSpace(name) || limit <= 0) return Array.Empty<GmlReference>();
        string n = name.Trim();
        var list = new List<GmlReference>();
        foreach (var r in _references)
        {
            if (!r.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(r);
            if (list.Count >= limit) break;
        }
        return list;
    }

    public static GmlSymbolIndex Build(IEnumerable<GmlCodeUnit> units, IEnumerable<string>? knownResources = null, int maxReferences = 60000)
    {
        var index = new GmlSymbolIndex();
        var resources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (knownResources != null)
            foreach (var r in knownResources)
                if (!string.IsNullOrWhiteSpace(r)) resources.Add(r.Trim());

        var prepared = new List<(GmlCodeUnit Unit, string Clean, int[] Starts)>();
        foreach (var unit in units)
        {
            if (unit == null || string.IsNullOrEmpty(unit.Text)) continue;
            string clean = GmlSpriteScanner.StripCommentsAndStrings(unit.Text);
            prepared.Add((unit, clean, LineStarts(clean)));
            if (unit.IsBuffer) index.BufferIncluded = true;
        }

        // ---- definitions ----
        foreach (var (unit, clean, starts) in prepared)
        {
            foreach (Match m in FunctionDef.Matches(clean))
            {
                var name = m.Groups[1];
                index.AddDefinition(unit, name.Value, GmlSymbolKind.Function, name.Index, starts);
            }

            foreach (Match m in DefineDef.Matches(clean))
            {
                var name = m.Groups[1];
                index.AddDefinition(unit, name.Value, GmlSymbolKind.Define, name.Index, starts);
            }

            foreach (Match m in GlobalVarDef.Matches(clean))
            {
                var names = m.Groups[1];
                foreach (Match token in Identifier.Matches(names.Value))
                    index.AddDefinition(unit, token.Value, GmlSymbolKind.GlobalVar, names.Index + token.Index, starts);
            }

            string stem = Path.GetFileNameWithoutExtension(unit.Path);
            string ext = Path.GetExtension(unit.Path);
            bool scriptName = ext.Equals(".ntl", StringComparison.OrdinalIgnoreCase)
                || (ext.Equals(".gml", StringComparison.OrdinalIgnoreCase) && stem.StartsWith("scr_", StringComparison.OrdinalIgnoreCase));
            if (scriptName && IsIdentifier(stem))
            {
                index._definitions.Add(new GmlSymbol(stem, GmlSymbolKind.Script, unit.Path, unit.Display,
                    1, 1, unit.ReadOnly, stem));
            }
        }

        index.AddDuplicateDiagnostics();
        index.AddStructureDiagnostics(prepared);
        index.AddBufferDiagnostic(prepared);

        // ---- references ----
        var definedNames = new HashSet<string>(index._definitions.Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
        var definitionLocations = new HashSet<string>(
            index._definitions.Select(d => LocationKey(d.Name, d.Path, d.Line, d.Column)),
            StringComparer.OrdinalIgnoreCase);
        var unknownReported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int truncated = 0;

        foreach (var (unit, clean, starts) in prepared)
        {
            int anonymous = AnonymousFunction.Matches(clean).Count;
            if (anonymous > 0)
            {
                var first = AnonymousFunction.Match(clean);
                index._diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Info,
                    anonymous + " anonymous function expression(s) are not indexed (only named declarations become symbols)",
                    unit.Path, LineAt(starts, first.Index)));
            }

            foreach (Match m in Identifier.Matches(clean))
            {
                string name = m.Value;
                if (name.Length < 2) continue;
                bool defined = definedNames.Contains(name);
                bool resource = resources.Contains(name);
                if (!defined && !resource)
                {
                    if (LooksLikeResource(name) && unknownReported.Count < 200 && unknownReported.Add(name))
                    {
                        index._diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Warning,
                            "resource-like identifier '" + name + "' is neither defined in the indexed code nor present in this data.win",
                            unit.Path, LineAt(starts, m.Index)));
                    }
                    continue;
                }
                if (definitionLocations.Contains(LocationKey(name, unit.Path, LineAt(starts, m.Index), ColumnAt(starts, m.Index)))) continue;
                if (m.Index > 0 && clean[m.Index - 1] == '.') continue;   // struct member, not a free reference
                if (index._references.Count >= maxReferences) { truncated++; continue; }

                string lineText = LineTextAt(unit.Text, starts, LineAt(starts, m.Index)).Trim();
                index._references.Add(new GmlReference(name, unit.Path, unit.Display,
                    LineAt(starts, m.Index), ColumnAt(starts, m.Index), unit.ReadOnly,
                    lineText.Length > 160 ? lineText.Substring(0, 160) : lineText,
                    resource && !defined));
            }
        }

        if (truncated > 0)
            index._diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Warning,
                "reference list was capped at " + maxReferences + " entries; " + truncated + " further occurrence(s) are not listed",
                "", 0));

        index._definitions.Sort((a, b) =>
        {
            int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            c = string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.Line.CompareTo(b.Line);
        });
        index._diagnostics.Sort((a, b) =>
        {
            int c = a.Severity.CompareTo(b.Severity);
            if (c != 0) return c;
            c = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.Line.CompareTo(b.Line);
        });
        return index;
    }

    private void AddDefinition(GmlCodeUnit unit, string name, GmlSymbolKind kind, int position, int[] starts)
    {
        if (!IsIdentifier(name)) return;
        int line = LineAt(starts, position);
        string sourceLine = LineTextAt(unit.Text, starts, line).Trim();
        if (sourceLine.Length > 160) sourceLine = sourceLine.Substring(0, 160);
        _definitions.Add(new GmlSymbol(name, kind, unit.Path, unit.Display, line,
            ColumnAt(starts, position), unit.ReadOnly, sourceLine));
    }

    private void AddDuplicateDiagnostics()
    {
        foreach (var group in _definitions.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            var list = group.OrderBy(d => d.Display, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Line).ToList();
            if (list.Count < 2) continue;
            var first = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                var d = list[i];
                _diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Warning,
                    "duplicate definition of '" + d.Name + "' (" + d.KindLabel + "); first at " + first.Display + ":" + first.Line,
                    d.Path, d.Line));
            }
        }
    }

    private void AddStructureDiagnostics(List<(GmlCodeUnit Unit, string Clean, int[] Starts)> prepared)
    {
        foreach (var (unit, clean, starts) in prepared)
        {
            CheckPair(clean, starts, unit, '{', '}', "brace");
            CheckPair(clean, starts, unit, '(', ')', "parenthesis");
            CheckPair(clean, starts, unit, '[', ']', "bracket");
        }
    }

    private void CheckPair(string clean, int[] starts, GmlCodeUnit unit, char open, char close, string label)
    {
        int depth = 0;
        int lastOpen = 1;
        for (int i = 0; i < clean.Length; i++)
        {
            if (clean[i] == open) { depth++; lastOpen = LineAt(starts, i); }
            else if (clean[i] == close)
            {
                depth--;
                if (depth < 0)
                {
                    _diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Warning,
                        "unmatched closing " + label + " '" + close + "'", unit.Path, LineAt(starts, i)));
                    return;
                }
            }
        }
        if (depth > 0)
            _diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Warning,
                "unclosed " + label + " '" + open + "' (depth " + depth + " at end of file)", unit.Path, lastOpen));
    }

    private void AddBufferDiagnostic(List<(GmlCodeUnit Unit, string Clean, int[] Starts)> prepared)
    {
        var buffer = prepared.FirstOrDefault(p => p.Unit.IsBuffer);
        if (buffer.Unit == null) return;
        _diagnostics.Add(new GmlDiagnostic(GmlDiagnosticSeverity.Info,
            "the unsaved editor buffer is included; these results reflect its current text, not the file on disk",
            buffer.Unit.Path, 1));
    }

    private static bool LooksLikeResource(string name) =>
        ResourcePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (!(char.IsLetter(name[0]) || name[0] == '_')) return false;
        for (int i = 1; i < name.Length; i++)
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_')) return false;
        return true;
    }

    private static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int LineAt(int[] starts, int index)
    {
        int at = Array.BinarySearch(starts, index);
        return at >= 0 ? at + 1 : (~at);
    }

    private static int ColumnAt(int[] starts, int index) => index - starts[LineAt(starts, index) - 1] + 1;

    private static string LineTextAt(string text, int[] starts, int line)
    {
        if (line < 1 || line > starts.Length) return "";
        int start = starts[line - 1];
        int end = line < starts.Length ? starts[line] - 1 : text.Length;
        if (end > start && end <= text.Length && text[end - 1] == '\r') end--;
        return text.Substring(start, Math.Max(0, end - start));
    }

    private static string LocationKey(string name, string path, int line, int column) =>
        name + "|" + path + "|" + line + "|" + column;
}
