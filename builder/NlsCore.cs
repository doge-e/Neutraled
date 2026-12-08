using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Neutraled.Builder
{
    /// <summary>
    /// Languages covered by the P2-R9 NLS frontend boundary.
    /// </summary>
    /// <remarks>
    /// The mapping to editors/inlays is intentionally out of scope for this slice; only the
    /// parse boundary, the bounded frontends and the unified IR exist. Adding a language here
    /// does not mean a complete parser exists for it.
    /// </remarks>
    public enum NlsLanguage
    {
        Gml = 0,
        Lua = 1,
        Ntl = 2,
        Dialogue = 3,
    }

    /// <summary>
    /// Stable textual identifiers and lookup helpers for <see cref="NlsLanguage"/>.
    /// </summary>
    public static class NlsLanguages
    {
        public static IReadOnlyList<NlsLanguage> All { get; } = new[]
        {
            NlsLanguage.Gml,
            NlsLanguage.Lua,
            NlsLanguage.Ntl,
            NlsLanguage.Dialogue,
        };

        public static string ToId(NlsLanguage language)
        {
            switch (language)
            {
                case NlsLanguage.Gml: return "gml";
                case NlsLanguage.Lua: return "lua";
                case NlsLanguage.Ntl: return "ntl";
                case NlsLanguage.Dialogue: return "dialogue";
                default: return "unknown";
            }
        }

        public static bool TryParse(string? id, out NlsLanguage language)
        {
            language = default;
            if (id == null)
            {
                return false;
            }

            switch (id.Trim().ToLowerInvariant())
            {
                case "gml": language = NlsLanguage.Gml; return true;
                case "lua": language = NlsLanguage.Lua; return true;
                case "ntl": language = NlsLanguage.Ntl; return true;
                case "dialogue": language = NlsLanguage.Dialogue; return true;
                default: return false;
            }
        }
    }

    /// <summary>
    /// A single source file handed to an NLS frontend.
    /// </summary>
    public sealed class NlsSourceText
    {
        public NlsSourceText(string file, string text, NlsLanguage language)
        {
            File = file ?? throw new ArgumentNullException(nameof(file));
            Text = text ?? throw new ArgumentNullException(nameof(text));
            Language = language;
        }

        /// <summary>Relative or logical file name; never an absolute host path.</summary>
        public string File { get; }

        public string Text { get; }

        public NlsLanguage Language { get; }

        public override string ToString() => NlsLanguages.ToId(Language) + ":" + File;
    }

    /// <summary>
    /// A 1-based, end-exclusive source range.
    /// </summary>
    /// <remarks>
    /// Start is inclusive, end is exclusive: a node covering exactly one character at line 1,
    /// column 1 has StartLine=1, StartColumn=1, EndLine=1, EndColumn=2. Offsets are optional
    /// 0-based UTF-16 character offsets into <see cref="NlsSourceText.Text"/>; -1 means
    /// "not recorded". Columns count UTF-16 code units.
    /// </remarks>
    public readonly struct NlsSpan
    {
        public NlsSpan(int startLine, int startColumn, int endLine, int endColumn, int startOffset = -1, int length = -1)
        {
            StartLine = startLine;
            StartColumn = startColumn;
            EndLine = endLine;
            EndColumn = endColumn;
            StartOffset = startOffset;
            Length = length;
        }

        public int StartLine { get; }

        public int StartColumn { get; }

        public int EndLine { get; }

        public int EndColumn { get; }

        public int StartOffset { get; }

        public int Length { get; }

        public int EndOffset => StartOffset < 0 || Length < 0 ? -1 : StartOffset + Length;

        public bool IsUnset => StartLine <= 0 || StartColumn <= 0;

        public bool IsMalformed => EndLine < StartLine || (EndLine == StartLine && EndColumn < StartColumn);

        public static NlsSpan AtStart { get; } = new NlsSpan(1, 1, 1, 1, 0, 0);

        public override string ToString()
        {
            return StartLine + ":" + StartColumn + "-" + EndLine + ":" + EndColumn;
        }
    }

    public enum NlsSeverity
    {
        Error = 0,
        Warning = 1,
        Info = 2,
    }

    /// <summary>
    /// One structured parse diagnostic. Codes are kebab-case and stable for tests.
    /// </summary>
    public sealed class NlsParseDiagnostic
    {
        public NlsParseDiagnostic(string code, NlsSeverity severity, string message, NlsSpan span)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Severity = severity;
            Message = message ?? throw new ArgumentNullException(nameof(message));
            Span = span;
        }

        public string Code { get; }

        public NlsSeverity Severity { get; }

        public string Message { get; }

        public NlsSpan Span { get; }

        public override string ToString()
        {
            return Severity.ToString().ToLowerInvariant() + " " + Code + " at " + Span + ": " + Message;
        }
    }

    /// <summary>
    /// Minimal syntax node kind set shared by the four bounded frontends. This is not a
    /// complete grammar node set for any of the languages.
    /// </summary>
    public enum NlsSyntaxKind
    {
        Root = 0,
        Comment = 1,
        FunctionDeclaration = 2,
        Parameters = 3,
        Parameter = 4,
        Block = 5,
        VariableDeclaration = 6,
        Assignment = 7,
        IfStatement = 8,
        ElseIfClause = 9,
        ElseClause = 10,
        ReturnStatement = 11,
        CallExpression = 12,
        ExpressionStatement = 13,
        BinaryExpression = 14,
        UnaryExpression = 15,
        MemberExpression = 16,
        IndexExpression = 17,
        Identifier = 18,
        StringLiteral = 19,
        NumberLiteral = 20,
        BooleanLiteral = 21,
        NilLiteral = 22,
        CommandStatement = 23,
        TextLine = 24,
        SpeakerLine = 25,
        OptionLine = 26,
        ControlLine = 27,
        BlankLine = 28,
    }

    /// <summary>
    /// A syntax tree node. Text holds the original token text where meaningful, Value the
    /// decoded value (string literal contents, numeric literal text, dialogue payload, ...).
    /// </summary>
    public sealed class NlsSyntaxNode
    {
        private readonly List<NlsSyntaxNode> _children = new List<NlsSyntaxNode>();

        public NlsSyntaxNode(NlsSyntaxKind kind, NlsSpan span, string? text = null, string? value = null)
        {
            Kind = kind;
            Span = span;
            Text = text;
            Value = value;
        }

        public NlsSyntaxKind Kind { get; }

        public NlsSpan Span { get; set; }

        public string? Text { get; }

        public string? Value { get; }

        public IReadOnlyList<NlsSyntaxNode> Children => _children;

        public NlsSyntaxNode Add(NlsSyntaxNode child)
        {
            if (child == null)
            {
                throw new ArgumentNullException(nameof(child));
            }

            _children.Add(child);
            return this;
        }

        public IReadOnlyList<NlsSyntaxNode> ChildrenOf(NlsSyntaxKind kind)
        {
            var matches = new List<NlsSyntaxNode>();
            foreach (var child in _children)
            {
                if (child.Kind == kind)
                {
                    matches.Add(child);
                }
            }

            return matches;
        }

        /// <summary>Pre-order descendants, excluding this node.</summary>
        public IEnumerable<NlsSyntaxNode> Descendants()
        {
            foreach (var child in _children)
            {
                yield return child;
                foreach (var descendant in child.Descendants())
                {
                    yield return descendant;
                }
            }
        }

        public override string ToString()
        {
            return Kind + "@" + Span + (Text == null ? string.Empty : " " + Text);
        }
    }

    /// <summary>
    /// Parse outcome for one source file. Ok is true only when no diagnostic has Error severity.
    /// </summary>
    public sealed class NlsFrontendResult
    {
        private NlsFrontendResult(bool ok, NlsLanguage language, NlsSyntaxNode? tree, IReadOnlyList<NlsParseDiagnostic> diagnostics)
        {
            Ok = ok;
            Language = language;
            Tree = tree;
            Diagnostics = diagnostics;
        }

        public bool Ok { get; }

        public NlsLanguage Language { get; }

        public NlsSyntaxNode? Tree { get; }

        public IReadOnlyList<NlsParseDiagnostic> Diagnostics { get; }

        public bool HasErrors
        {
            get
            {
                foreach (var diagnostic in Diagnostics)
                {
                    if (diagnostic.Severity == NlsSeverity.Error)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public static NlsFrontendResult Success(NlsLanguage language, NlsSyntaxNode tree, IEnumerable<NlsParseDiagnostic>? diagnostics = null)
        {
            if (tree == null)
            {
                throw new ArgumentNullException(nameof(tree));
            }

            var list = diagnostics == null ? new List<NlsParseDiagnostic>() : new List<NlsParseDiagnostic>(diagnostics);
            var ok = true;
            foreach (var diagnostic in list)
            {
                if (diagnostic.Severity == NlsSeverity.Error)
                {
                    ok = false;
                    break;
                }
            }

            return new NlsFrontendResult(ok, language, tree, list);
        }

        public static NlsFrontendResult Failure(NlsLanguage language, NlsParseDiagnostic diagnostic)
        {
            if (diagnostic == null)
            {
                throw new ArgumentNullException(nameof(diagnostic));
            }

            return Failure(language, null, new[] { diagnostic });
        }

        public static NlsFrontendResult Failure(NlsLanguage language, NlsSyntaxNode? tree, IEnumerable<NlsParseDiagnostic> diagnostics)
        {
            if (diagnostics == null)
            {
                throw new ArgumentNullException(nameof(diagnostics));
            }

            var list = new List<NlsParseDiagnostic>(diagnostics);
            return new NlsFrontendResult(false, language, tree, list);
        }
    }

    /// <summary>One bounded frontend per NLS language.</summary>
    public interface INlsFrontend
    {
        NlsLanguage Language { get; }

        NlsFrontendResult Parse(NlsSourceText source);
    }

    /// <summary>
    /// Registry and dispatch point for all NLS frontends. Unknown languages and null sources
    /// produce explicit diagnostics instead of exceptions.
    /// </summary>
    public sealed class NlsFrontendRegistry
    {
        private readonly Dictionary<NlsLanguage, INlsFrontend> _frontends = new Dictionary<NlsLanguage, INlsFrontend>();
        private readonly List<INlsFrontend> _ordered = new List<INlsFrontend>();

        public NlsFrontendRegistry()
        {
            Register(new NlsGmlFrontend());
            Register(new NlsLuaFrontend());
            Register(new NlsNtlFrontend());
            Register(new NlsDialogueFrontend());
        }

        public IReadOnlyList<INlsFrontend> Frontends => _ordered;

        public NlsFrontendRegistry Register(INlsFrontend frontend)
        {
            if (frontend == null)
            {
                throw new ArgumentNullException(nameof(frontend));
            }

            if (_frontends.ContainsKey(frontend.Language))
            {
                throw new ArgumentException("a frontend is already registered for " + NlsLanguages.ToId(frontend.Language), nameof(frontend));
            }

            _frontends.Add(frontend.Language, frontend);
            _ordered.Add(frontend);
            return this;
        }

        public bool TryGet(NlsLanguage language, [NotNullWhen(true)] out INlsFrontend? frontend)
        {
            return _frontends.TryGetValue(language, out frontend);
        }

        public bool TryGet(string? languageId, [NotNullWhen(true)] out INlsFrontend? frontend)
        {
            frontend = null;
            return NlsLanguages.TryParse(languageId, out var language) && TryGet(language, out frontend);
        }

        public NlsFrontendResult Parse(NlsSourceText? source)
        {
            if (source == null)
            {
                return NlsFrontendResult.Failure(
                    NlsLanguage.Gml,
                    NlsDiagnostics.Error("nls-frontend-null-source", "cannot parse a null NlsSourceText", NlsSpan.AtStart));
            }

            if (!TryGet(source.Language, out var frontend))
            {
                return NlsFrontendResult.Failure(
                    source.Language,
                    NlsDiagnostics.Error(
                        "nls-frontend-unknown-language",
                        "no NLS frontend is registered for language '" + NlsLanguages.ToId(source.Language) + "'",
                        NlsSpan.AtStart));
            }

            return frontend.Parse(source);
        }

        /// <summary>Parses a batch; one result per source, in enumeration order.</summary>
        public IReadOnlyList<NlsFrontendResult> ParseAll(IEnumerable<NlsSourceText?>? sources)
        {
            if (sources == null)
            {
                throw new ArgumentNullException(nameof(sources));
            }

            var results = new List<NlsFrontendResult>();
            foreach (var source in sources)
            {
                results.Add(Parse(source));
            }

            return results;
        }
    }

    /// <summary>Hard limits shared by the bounded frontends.</summary>
    public static class NlsLimits
    {
        public const int MaxDepth = 200;

        public const int MaxDialogueLineLength = 10000;

        public const int MaxNtlLineLength = 4096;

        public const int MaxNtlCommands = 500;
    }

    internal static class NlsDiagnostics
    {
        public static NlsParseDiagnostic Error(string code, string message, NlsSpan span)
        {
            return new NlsParseDiagnostic(code, NlsSeverity.Error, message, span);
        }

        public static NlsParseDiagnostic Warning(string code, string message, NlsSpan span)
        {
            return new NlsParseDiagnostic(code, NlsSeverity.Warning, message, span);
        }

        public static string Describe(NlsToken token)
        {
            return token.Kind == NlsTokenKind.EndOfFile ? "end of file" : "'" + token.Text + "'";
        }

        public static string Printable(char value)
        {
            if (value == '\0')
            {
                return "\\u0000";
            }

            if (char.IsControl(value))
            {
                return "\\u" + ((int)value).ToString("X4");
            }

            return value.ToString();
        }
    }

    /// <summary>Offsets, lines (1-based) and columns (1-based, UTF-16 code units).</summary>
    internal sealed class NlsTextScanner
    {
        public NlsTextScanner(string text)
        {
            Text = text ?? throw new ArgumentNullException(nameof(text));
        }

        public string Text { get; }

        public int Offset { get; private set; }

        public int Line { get; private set; } = 1;

        public int Column { get; private set; } = 1;

        public bool Eof => Offset >= Text.Length;

        public char Peek(int ahead = 0)
        {
            var index = Offset + ahead;
            return index < Text.Length ? Text[index] : '\0';
        }

        public char Advance()
        {
            if (Eof)
            {
                return '\0';
            }

            var value = Text[Offset];
            Offset++;
            if (value == '\n')
            {
                Line++;
                Column = 1;
            }
            else
            {
                Column++;
            }

            return value;
        }

        public bool Match(char value)
        {
            if (!Eof && Peek() == value)
            {
                Advance();
                return true;
            }

            return false;
        }

        /// <summary>Span from a previously captured start position to the current position.</summary>
        public NlsSpan Span(int startLine, int startColumn, int startOffset)
        {
            return new NlsSpan(startLine, startColumn, Line, Column, startOffset, Offset - startOffset);
        }
    }

    internal enum NlsTokenKind
    {
        EndOfFile = 0,
        Identifier = 1,
        Number = 2,
        String = 3,
        Punctuation = 4,
    }

    internal readonly struct NlsToken
    {
        public NlsToken(
            NlsTokenKind kind,
            string text,
            string? value,
            int line,
            int column,
            int offset,
            int endLine,
            int endColumn,
            int endOffset)
        {
            Kind = kind;
            Text = text;
            Value = value;
            Line = line;
            Column = column;
            Offset = offset;
            EndLine = endLine;
            EndColumn = endColumn;
            EndOffset = endOffset;
        }

        public NlsTokenKind Kind { get; }

        public string Text { get; }

        public string? Value { get; }

        public int Line { get; }

        public int Column { get; }

        public int Offset { get; }

        public int EndLine { get; }

        public int EndColumn { get; }

        public int EndOffset { get; }

        public NlsSpan Span => new NlsSpan(Line, Column, EndLine, EndColumn, Offset, EndOffset - Offset);

        public override string ToString()
        {
            return Kind + " '" + Text + "'";
        }
    }

    internal sealed class NlsComment
    {
        public NlsSpan Span { get; set; }

        public string Text { get; set; } = string.Empty;
    }

    internal sealed class NlsLexResult
    {
        public List<NlsToken> Tokens { get; } = new List<NlsToken>();

        public List<NlsComment> Comments { get; } = new List<NlsComment>();

        public List<NlsParseDiagnostic> Diagnostics { get; } = new List<NlsParseDiagnostic>();

        public bool HasErrors
        {
            get
            {
                foreach (var diagnostic in Diagnostics)
                {
                    if (diagnostic.Severity == NlsSeverity.Error)
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    /// <summary>Aborts the first-error parser implementations after a diagnostic was recorded.</summary>
    internal sealed class NlsParseAbortException : Exception
    {
        public NlsParseAbortException()
            : base("NLS parse aborted")
        {
        }
    }
}
