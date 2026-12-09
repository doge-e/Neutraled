using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Neutraled.Builder
{
    /// <summary>
    /// Stage that produced an NLS analysis diagnostic. Parse diagnostics are carried over from the
    /// frontend, semantic diagnostics come from this module, conversion diagnostics are reserved for
    /// later pipeline stages. This vocabulary is local to the analysis module and is not a product
    /// wide ordering protocol.
    /// </summary>
    public enum NlsAnalysisPhase
    {
        Parse = 0,
        Semantic = 1,
        Conversion = 2,
    }

    /// <summary>Stable textual ids for <see cref="NlsAnalysisPhase"/>.</summary>
    public static class NlsAnalysisPhases
    {
        public static string ToId(NlsAnalysisPhase phase)
        {
            switch (phase)
            {
                case NlsAnalysisPhase.Parse: return "parse";
                case NlsAnalysisPhase.Semantic: return "semantic";
                case NlsAnalysisPhase.Conversion: return "conversion";
                default: return "unknown";
            }
        }

        public static bool TryParse(string? id, out NlsAnalysisPhase phase)
        {
            switch (id)
            {
                case "parse": phase = NlsAnalysisPhase.Parse; return true;
                case "semantic": phase = NlsAnalysisPhase.Semantic; return true;
                case "conversion": phase = NlsAnalysisPhase.Conversion; return true;
                default: phase = NlsAnalysisPhase.Semantic; return false;
            }
        }
    }

    /// <summary>
    /// Stable kebab-case diagnostic codes for the bounded semantic analysis. The family keeps the
    /// <c>nls-semantic-</c> prefix used by the existing <c>nls-parse-*</c> and <c>nls-ir-*</c> codes.
    /// Codes are assertions used by tests; do not rename them casually.
    /// </summary>
    public static class NlsAnalysisCodes
    {
        public const string NullInput = "nls-semantic-null-input";
        public const string UnknownDiagnostic = "nls-semantic-unknown-diagnostic";
        public const string ParseFailed = "nls-semantic-parse-failed";
        public const string PartialTree = "nls-semantic-partial-tree";
        public const string MissingTree = "nls-semantic-missing-tree";
        public const string EmptyDocument = "nls-semantic-empty-document";
        public const string RootCount = "nls-semantic-root-count";
        public const string RootKind = "nls-semantic-root-kind";
        public const string RootStructure = "nls-semantic-root-structure";
        public const string UnknownKind = "nls-semantic-unknown-kind";
        public const string UnknownSyntaxKind = "nls-semantic-unknown-syntax-kind";
        public const string UnsetSpan = "nls-semantic-unset-span";
        public const string MalformedSpan = "nls-semantic-malformed-span";
        public const string SpanOutOfSource = "nls-semantic-span-out-of-source";
        public const string SpanOffset = "nls-semantic-span-offset";
        public const string ChildSpan = "nls-semantic-child-span";
        public const string DepthLimit = "nls-semantic-depth-limit";
        public const string MissingName = "nls-semantic-missing-name";
        public const string FunctionStructure = "nls-semantic-function-structure";
        public const string ParameterStructure = "nls-semantic-parameter-structure";
        public const string DuplicateParameter = "nls-semantic-duplicate-parameter";
        public const string VariableStructure = "nls-semantic-variable-structure";
        public const string AssignmentStructure = "nls-semantic-assignment-structure";
        public const string BlockStructure = "nls-semantic-block-structure";
        public const string BranchStructure = "nls-semantic-branch-structure";
        public const string ExpressionStructure = "nls-semantic-expression-structure";
        public const string LeafStructure = "nls-semantic-leaf-structure";
        public const string DuplicateDeclaration = "nls-semantic-duplicate-declaration";
        public const string UndeclaredReference = "nls-semantic-undeclared-reference";
        public const string ImplicitGlobal = "nls-semantic-implicit-global";
        public const string LanguageMismatch = "nls-semantic-language-mismatch";
    }

    /// <summary>
    /// One diagnostic produced by the parse/semantic analysis pipeline. Source location is optional:
    /// an unset span is represented by <see cref="NlsSpan.AtStart"/>-style defaults and never causes
    /// the diagnostic model to throw.
    /// </summary>
    public sealed class NlsAnalysisDiagnostic
    {
        public NlsAnalysisDiagnostic(
            string? code,
            NlsSeverity severity,
            NlsAnalysisPhase phase,
            string? message,
            NlsSpan span,
            string? sourceFile = null)
        {
            Code = string.IsNullOrEmpty(code) ? NlsAnalysisCodes.UnknownDiagnostic : code!;
            Severity = severity;
            Phase = phase;
            Message = message ?? string.Empty;
            Span = span;
            SourceFile = sourceFile ?? string.Empty;
        }

        public string Code { get; }

        public NlsSeverity Severity { get; }

        public NlsAnalysisPhase Phase { get; }

        public string Message { get; }

        public NlsSpan Span { get; }

        /// <summary>Logical (never absolute host) source file; empty when no source was supplied.</summary>
        public string SourceFile { get; }

        internal string DedupeKey
        {
            get
            {
                // Same location plus the same code emits one diagnostic. Phase and message are not part
                // of the key: a parse and a semantic producer that agree on code and location describe
                // the same defect.
                return Code + "\u001f" + SourceFile + "\u001f" +
                       Span.StartLine + ":" + Span.StartColumn + "-" +
                       Span.EndLine + ":" + Span.EndColumn + "@" +
                       Span.StartOffset + "+" + Span.Length;
            }
        }

        public override string ToString()
        {
            return Severity.ToString().ToLowerInvariant() + " " + Code + " (" +
                   NlsAnalysisPhases.ToId(Phase) + ") at " + Span +
                   (SourceFile.Length == 0 ? string.Empty : " in " + SourceFile) + ": " + Message;
        }
    }

    /// <summary>
    /// Collects diagnostics, de-duplicates by (code, source file, span) and exposes a deterministic
    /// local order. This is intentionally a local ordering rule for this module, not a claim of a
    /// product-wide unified diagnostic order (that decision is still blocked as B-11).
    /// </summary>
    public sealed class NlsAnalysisDiagnosticCollector
    {
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

        private readonly struct Entry
        {
            public Entry(NlsAnalysisDiagnostic diagnostic, int sequence)
            {
                Diagnostic = diagnostic;
                Sequence = sequence;
            }

            public NlsAnalysisDiagnostic Diagnostic { get; }

            public int Sequence { get; }
        }

        /// <summary>Number of diagnostics after de-duplication.</summary>
        public int Count => _entries.Count;

        public bool TryAdd(NlsAnalysisDiagnostic? diagnostic)
        {
            if (diagnostic == null)
            {
                return false;
            }

            if (!_keys.Add(diagnostic.DedupeKey))
            {
                return false;
            }

            _entries.Add(new Entry(diagnostic, _entries.Count));
            return true;
        }

        public bool Add(
            string? code,
            NlsSeverity severity,
            NlsAnalysisPhase phase,
            string? message,
            NlsSpan span,
            string? sourceFile = null)
        {
            return TryAdd(new NlsAnalysisDiagnostic(code, severity, phase, message, span, sourceFile));
        }

        public void AddRange(IEnumerable<NlsAnalysisDiagnostic>? diagnostics)
        {
            if (diagnostics == null)
            {
                return;
            }

            foreach (var diagnostic in diagnostics)
            {
                TryAdd(diagnostic);
            }
        }

        /// <summary>
        /// Stable local order: located diagnostics first ordered by offset, then by line/column, then
        /// code and message; diagnostics with no usable span come last. Ties keep insertion order.
        /// </summary>
        public IReadOnlyList<NlsAnalysisDiagnostic> ToSortedList()
        {
            var ordered = new List<Entry>(_entries);
            ordered.Sort(CompareEntries);
            var result = new List<NlsAnalysisDiagnostic>(ordered.Count);
            foreach (var entry in ordered)
            {
                result.Add(entry.Diagnostic);
            }

            return new ReadOnlyCollection<NlsAnalysisDiagnostic>(result);
        }

        private static int CompareEntries(Entry left, Entry right)
        {
            var a = left.Diagnostic;
            var b = right.Diagnostic;
            int groupA = LocationGroup(a.Span);
            int groupB = LocationGroup(b.Span);
            if (groupA != groupB)
            {
                return groupA.CompareTo(groupB);
            }

            if (groupA == 0)
            {
                int offset = a.Span.StartOffset.CompareTo(b.Span.StartOffset);
                if (offset != 0)
                {
                    return offset;
                }
            }

            int byLine = a.Span.StartLine.CompareTo(b.Span.StartLine);
            if (byLine != 0)
            {
                return byLine;
            }

            int byColumn = a.Span.StartColumn.CompareTo(b.Span.StartColumn);
            if (byColumn != 0)
            {
                return byColumn;
            }

            int byEndLine = a.Span.EndLine.CompareTo(b.Span.EndLine);
            if (byEndLine != 0)
            {
                return byEndLine;
            }

            int byEndColumn = a.Span.EndColumn.CompareTo(b.Span.EndColumn);
            if (byEndColumn != 0)
            {
                return byEndColumn;
            }

            int byCode = string.CompareOrdinal(a.Code, b.Code);
            if (byCode != 0)
            {
                return byCode;
            }

            int bySeverity = a.Severity.CompareTo(b.Severity);
            if (bySeverity != 0)
            {
                return bySeverity;
            }

            int byMessage = string.CompareOrdinal(a.Message, b.Message);
            if (byMessage != 0)
            {
                return byMessage;
            }

            return left.Sequence.CompareTo(right.Sequence);
        }

        /// <summary>0 = has an offset, 1 = located by line/column only, 2 = no usable location.</summary>
        private static int LocationGroup(NlsSpan span)
        {
            if (span.IsUnset)
            {
                return 2;
            }

            return span.StartOffset >= 0 ? 0 : 1;
        }
    }

    /// <summary>Bounded switches for the semantic analysis. The analyzer never mutates the instance.</summary>
    public sealed class NlsAnalysisOptions
    {
        /// <summary>Collect declarations/references and report duplicate/undeclared symbols.</summary>
        public bool AnalyzeSymbols { get; set; } = true;

        /// <summary>Validate spans against the source text and against parent nodes.</summary>
        public bool AnalyzeSpans { get; set; } = true;

        /// <summary>Validate node kinds and parent/child structure.</summary>
        public bool AnalyzeStructure { get; set; } = true;

        /// <summary>Promote GML undeclared references from warning to error.</summary>
        public bool StrictGlobals { get; set; }

        /// <summary>Maximum node depth before the scan stops descending.</summary>
        public int MaxDepth { get; set; } = NlsLimits.MaxDepth;
    }

    /// <summary>
    /// Immutable analysis result. <see cref="CanContinue"/> is true when no error-severity
    /// diagnostic was produced, i.e. later stages may keep working but must still surface warnings.
    /// </summary>
    public sealed class NlsAnalysisResult
    {
        private readonly ReadOnlyCollection<NlsAnalysisDiagnostic> _diagnostics;

        public NlsAnalysisResult(
            string? sourceFile,
            NlsLanguage language,
            IReadOnlyList<NlsAnalysisDiagnostic>? diagnostics)
        {
            SourceFile = sourceFile ?? string.Empty;
            Language = language;
            var list = diagnostics == null
                ? new List<NlsAnalysisDiagnostic>()
                : new List<NlsAnalysisDiagnostic>(diagnostics);
            _diagnostics = new ReadOnlyCollection<NlsAnalysisDiagnostic>(list);

            int errors = 0;
            int warnings = 0;
            int infos = 0;
            foreach (var diagnostic in list)
            {
                switch (diagnostic.Severity)
                {
                    case NlsSeverity.Error: errors++; break;
                    case NlsSeverity.Warning: warnings++; break;
                    default: infos++; break;
                }
            }

            ErrorCount = errors;
            WarningCount = warnings;
            InfoCount = infos;
        }

        public string SourceFile { get; }

        public NlsLanguage Language { get; }

        public IReadOnlyList<NlsAnalysisDiagnostic> Diagnostics => _diagnostics;

        public int ErrorCount { get; }

        public int WarningCount { get; }

        public int InfoCount { get; }

        public int Count => _diagnostics.Count;

        public bool HasErrors => ErrorCount > 0;

        public bool CanContinue => ErrorCount == 0;

        public bool HasCode(string? code)
        {
            return CountByCode(code) > 0;
        }

        public int CountByCode(string? code)
        {
            if (code == null)
            {
                return 0;
            }

            int count = 0;
            foreach (var diagnostic in _diagnostics)
            {
                if (string.Equals(diagnostic.Code, code, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }
    }
}
