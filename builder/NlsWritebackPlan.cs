using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder
{
    /// <summary>
    /// Outcome of a memory-only writeback plan. <see cref="Ready"/> means the conversion result is
    /// complete, consistent with the source identity and free of blocking diagnostics, so a future
    /// (still unapproved) file writer could consume the deterministic diff. It never means that
    /// writing files is allowed: the project lock protocol (B-03) and the writeback semantics (C-04)
    /// are not approved.
    /// </summary>
    public enum NlsWritebackStatus
    {
        Ready = 0,
        Rejected = 1,
    }

    /// <summary>One rendered line of the structured line diff.</summary>
    public enum NlsWritebackChangeKind
    {
        Context = 0,
        Added = 1,
        Removed = 2,
    }

    /// <summary>Dominant line ending of a text, or <see cref="Mixed"/> when several kinds occur.</summary>
    public enum NlsWritebackLineEnding
    {
        None = 0,
        Lf = 1,
        CrLf = 2,
        Cr = 3,
        Mixed = 4,
    }

    /// <summary>Hard limits for the in-memory plan. They bound memory and time, not correctness.</summary>
    public static class NlsWritebackLimits
    {
        /// <summary>Maximum number of lines per side before the diff falls back to a whole-file replace.</summary>
        public const int MaxDiffLines = 4000;

        /// <summary>Maximum number of LCS cells (old lines * new lines) before the fallback is used.</summary>
        public const int MaxDiffCells = 4000000;

        /// <summary>Context lines kept around each change in the rendered unified diff.</summary>
        public const int ContextLines = 3;
    }

    /// <summary>
    /// Stable diagnostic codes emitted by <see cref="NlsWritebackPlanner"/>. Every code starts with
    /// <see cref="Prefix"/>. This set is local to the writeback planner; it is not a claim of a
    /// product-wide diagnostic ordering or severity protocol (B-11 is still blocked).
    /// </summary>
    public static class NlsWritebackCodes
    {
        public const string Prefix = "nls-writeback-";

        /// <summary>The plan is ready; the diff is deterministic and memory-only.</summary>
        public const string PlanReady = Prefix + "plan-ready";

        /// <summary>The output is identical to the source, so the diff is empty (explicit no-op).</summary>
        public const string NoChanges = Prefix + "no-changes";

        /// <summary>Only line endings or the final newline changed; the line diff is empty.</summary>
        public const string LineEndingChanged = Prefix + "line-ending-changed";

        /// <summary>The conversion or the analysis carries an error diagnostic.</summary>
        public const string RejectedDiagnostics = Prefix + "rejected-diagnostics";

        /// <summary>The conversion is absent, partial, failed, or lacks output text or IR.</summary>
        public const string RejectedNotDeliverable = Prefix + "rejected-not-deliverable";

        /// <summary>The output IR contains an unknown node kind or an unmapped syntax kind.</summary>
        public const string RejectedUnknownNode = Prefix + "rejected-unknown-node";

        /// <summary>The output text is empty while the source is not (an implicit whole-file deletion).</summary>
        public const string RejectedEmptyOutput = Prefix + "rejected-empty-output";

        /// <summary>The source identity, output IR snapshot, or analysis result disagree with each other.</summary>
        public const string RejectedSourceMismatch = Prefix + "rejected-source-mismatch";

        /// <summary>The output IR fails structural validation (spans, depth, names).</summary>
        public const string RejectedInvalidIr = Prefix + "rejected-invalid-ir";

        /// <summary>The line diff exceeded the bounded limits and fell back to one whole-file replace hunk.</summary>
        public const string DiffFallback = Prefix + "diff-fallback";

        /// <summary>True when <paramref name="code"/> belongs to the nls-writeback-* family.</summary>
        public static bool IsWritebackCode(string? code)
        {
            return !string.IsNullOrEmpty(code) && code.StartsWith(Prefix, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Verifiable identity of the source file a writeback plan was computed against: logical path,
    /// decoded text, original bytes, SHA-256 of those bytes, line count and an encoding marker.
    /// Instances are immutable; the planner never reads or writes the file system.
    /// </summary>
    public sealed class NlsWritebackSource
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly byte[] _bytes;

        private NlsWritebackSource(string file, string text, byte[] bytes, bool hasUtf8Bom, NlsLanguage language)
        {
            File = file;
            Text = text;
            _bytes = bytes;
            HasUtf8Bom = hasUtf8Bom;
            Language = language;
            Sha256Hex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            LineCount = NlsWritebackText.CountLines(text);
        }

        /// <summary>Logical (never absolute host) source file name.</summary>
        public string File { get; }

        /// <summary>Decoded source text, with a leading UTF-8 BOM removed when one was present.</summary>
        public string Text { get; }

        public NlsLanguage Language { get; }

        /// <summary>Lower-case hexadecimal SHA-256 of <see cref="Bytes"/> (exactly the bytes supplied).</summary>
        public string Sha256Hex { get; }

        /// <summary>True when the supplied bytes started with an UTF-8 BOM.</summary>
        public bool HasUtf8Bom { get; }

        /// <summary>"utf-8" or "utf-8-bom".</summary>
        public string EncodingId => HasUtf8Bom ? "utf-8-bom" : "utf-8";

        /// <summary>Number of logical lines: empty text has 0, "a\n" has 1, "a\n\n" has 2.</summary>
        public int LineCount { get; }

        public int ByteCount => _bytes.Length;

        /// <summary>Immutable view of the original bytes the hash covers.</summary>
        public ReadOnlyMemory<byte> Bytes => _bytes;

        /// <summary>Identity for in-memory text; the hash covers its UTF-8 encoding without a BOM.</summary>
        public static NlsWritebackSource FromText(string file, string text, NlsLanguage language)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            return Create(file, text, StrictUtf8.GetBytes(text), false, language);
        }

        /// <summary>
        /// Identity for raw source bytes. Invalid UTF-8 is rejected with <see cref="ArgumentException"/>
        /// because a source identity is only useful when it can be compared line by line.
        /// </summary>
        public static NlsWritebackSource FromBytes(string file, byte[] bytes, NlsLanguage language)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            var copy = (byte[])bytes.Clone();
            var hasBom = copy.Length >= 3 && copy[0] == 0xEF && copy[1] == 0xBB && copy[2] == 0xBF;
            string text;
            try
            {
                text = StrictUtf8.GetString(copy);
            }
            catch (DecoderFallbackException exception)
            {
                throw new ArgumentException("source bytes are not valid UTF-8", nameof(bytes), exception);
            }

            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1);
            }

            return Create(file, text, copy, hasBom, language);
        }

        private static NlsWritebackSource Create(string file, string text, byte[] bytes, bool hasUtf8Bom, NlsLanguage language)
        {
            if (file == null)
            {
                throw new ArgumentNullException(nameof(file));
            }

            if (file.Trim().Length == 0)
            {
                throw new ArgumentException("a source identity needs a logical file name", nameof(file));
            }

            if (!Enum.IsDefined(typeof(NlsLanguage), language))
            {
                throw new ArgumentOutOfRangeException(nameof(language), "unknown NLS language value");
            }

            return new NlsWritebackSource(file, text, bytes, hasUtf8Bom, language);
        }
    }

    /// <summary>One plan diagnostic: stable nls-writeback-* code, severity, message and span.</summary>
    public sealed class NlsWritebackDiagnostic
    {
        public NlsWritebackDiagnostic(string code, NlsSeverity severity, string message, NlsSpan span)
        {
            if (code == null)
            {
                throw new ArgumentNullException(nameof(code));
            }

            if (code.Length == 0)
            {
                throw new ArgumentException("a diagnostic code must not be empty", nameof(code));
            }

            Code = code;
            Severity = severity;
            Message = message ?? throw new ArgumentNullException(nameof(message));
            Span = span;
        }

        public string Code { get; }

        public NlsSeverity Severity { get; }

        public string Message { get; }

        public NlsSpan Span { get; }

        public bool IsError => Severity == NlsSeverity.Error;

        public override string ToString()
        {
            return Severity.ToString().ToLowerInvariant() + " " + Code + " at " + Span + ": " + Message;
        }
    }

    /// <summary>One rendered line of the structured line diff.</summary>
    public sealed class NlsWritebackLineChange
    {
        public NlsWritebackLineChange(NlsWritebackChangeKind kind, int sourceLine, int targetLine, string text)
        {
            Kind = kind;
            SourceLine = sourceLine;
            TargetLine = targetLine;
            Text = text ?? throw new ArgumentNullException(nameof(text));
        }

        public NlsWritebackChangeKind Kind { get; }

        /// <summary>1-based source line, or 0 for an added line.</summary>
        public int SourceLine { get; }

        /// <summary>1-based output line, or 0 for a removed line.</summary>
        public int TargetLine { get; }

        public string Text { get; }

        public override string ToString()
        {
            switch (Kind)
            {
                case NlsWritebackChangeKind.Added: return "+" + Text;
                case NlsWritebackChangeKind.Removed: return "-" + Text;
                default: return " " + Text;
            }
        }
    }

    /// <summary>
    /// Immutable, memory-only writeback plan. The planner never calls File.Write*, File.Replace or
    /// any other persistent API; it only computes text. A rejected plan deliberately exposes no
    /// output text and no diff, so a caller cannot mistake a failed conversion for writable output.
    /// </summary>
    public sealed class NlsWritebackPlan
    {
        private readonly ReadOnlyCollection<NlsWritebackLineChange> _changes;
        private readonly ReadOnlyCollection<NlsWritebackDiagnostic> _diagnostics;
        private readonly ReadOnlyCollection<string> _blockingCodes;
        private readonly ReadOnlyCollection<string> _advisoryCodes;

        internal NlsWritebackPlan(
            NlsWritebackStatus status,
            NlsWritebackSource? source,
            string? outputText,
            List<NlsWritebackLineChange> changes,
            int hunkCount,
            List<NlsWritebackDiagnostic> diagnostics,
            IReadOnlyList<string> blockingCodes,
            IReadOnlyList<string> advisoryCodes,
            string unifiedDiff,
            bool hasChanges,
            NlsWritebackLineEnding sourceLineEnding,
            NlsWritebackLineEnding outputLineEnding,
            bool sourceFinalNewLine,
            bool outputFinalNewLine)
        {
            Status = status;
            Source = source;
            OutputText = outputText;
            _changes = new ReadOnlyCollection<NlsWritebackLineChange>(changes);
            HunkCount = hunkCount;
            _diagnostics = new ReadOnlyCollection<NlsWritebackDiagnostic>(diagnostics);
            _blockingCodes = new ReadOnlyCollection<string>(new List<string>(blockingCodes));
            _advisoryCodes = new ReadOnlyCollection<string>(new List<string>(advisoryCodes));
            UnifiedDiff = unifiedDiff ?? string.Empty;
            HasChanges = hasChanges;
            SourceLineEnding = sourceLineEnding;
            OutputLineEnding = outputLineEnding;
            SourceFinalNewLine = sourceFinalNewLine;
            OutputFinalNewLine = outputFinalNewLine;
            OutputSha256Hex = outputText == null
                ? null
                : Convert.ToHexString(SHA256.HashData(NlsWritebackText.Utf8Bytes(outputText))).ToLowerInvariant();
        }

        public NlsWritebackStatus Status { get; }

        public bool Ready => Status == NlsWritebackStatus.Ready;

        public bool Rejected => Status == NlsWritebackStatus.Rejected;

        /// <summary>Source identity the plan was verified against; null when none was supplied.</summary>
        public NlsWritebackSource? Source { get; }

        /// <summary>Deliverable output text; always null on a rejected plan.</summary>
        public string? OutputText { get; }

        /// <summary>Lower-case SHA-256 of the UTF-8 output text; null on a rejected plan.</summary>
        public string? OutputSha256Hex { get; }

        /// <summary>Structured diff lines (context + changes) grouped into hunks; empty when rejected or unchanged.</summary>
        public IReadOnlyList<NlsWritebackLineChange> Changes => _changes;

        /// <summary>Number of unified-diff hunks; 0 when there is nothing to write.</summary>
        public int HunkCount { get; }

        /// <summary>Plan diagnostics only (nls-writeback-*), in a deterministic local order.</summary>
        public IReadOnlyList<NlsWritebackDiagnostic> Diagnostics => _diagnostics;

        /// <summary>
        /// Codes of the error diagnostics carried by the conversion/analysis that blocked the plan,
        /// in encounter order. This is a local evidence list, not a product-wide ordering protocol.
        /// </summary>
        public IReadOnlyList<string> BlockingDiagnosticCodes => _blockingCodes;

        /// <summary>Warning/info codes carried by the conversion/analysis, in encounter order.</summary>
        public IReadOnlyList<string> AdvisoryDiagnosticCodes => _advisoryCodes;

        /// <summary>Deterministic canonical unified diff text; empty when there is nothing to write.</summary>
        public string UnifiedDiff { get; }

        /// <summary>True when text, line endings or the final newline differ from the source.</summary>
        public bool HasChanges { get; }

        /// <summary>True when the output is content-identical to the source (a ready no-op plan).</summary>
        public bool IsNoOp => Ready && !HasChanges;

        public NlsWritebackLineEnding SourceLineEnding { get; }

        public NlsWritebackLineEnding OutputLineEnding { get; }

        public bool SourceFinalNewLine { get; }

        public bool OutputFinalNewLine { get; }

        /// <summary>First error diagnostic code, or null for a ready plan.</summary>
        public string? PrimaryFailureCode
        {
            get
            {
                foreach (var diagnostic in _diagnostics)
                {
                    if (diagnostic.Severity == NlsSeverity.Error)
                    {
                        return diagnostic.Code;
                    }
                }

                return null;
            }
        }

        public bool HasCode(string? code)
        {
            if (code == null)
            {
                return false;
            }

            foreach (var diagnostic in _diagnostics)
            {
                if (string.Equals(diagnostic.Code, code, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        internal static NlsWritebackPlan Reject(
            NlsWritebackSource? source,
            string code,
            string message,
            NlsSpan span,
            IReadOnlyList<string> blockingCodes,
            IReadOnlyList<string> advisoryCodes)
        {
            var diagnostics = new List<NlsWritebackDiagnostic>
            {
                new NlsWritebackDiagnostic(code, NlsSeverity.Error, message, span),
            };
            return new NlsWritebackPlan(
                NlsWritebackStatus.Rejected,
                source,
                null,
                new List<NlsWritebackLineChange>(),
                0,
                diagnostics,
                blockingCodes,
                advisoryCodes,
                string.Empty,
                false,
                NlsWritebackLineEnding.None,
                NlsWritebackLineEnding.None,
                false,
                false);
        }
    }

    /// <summary>
    /// Task134 D1: builds a verifiable, deterministic, memory-only writeback plan from a source
    /// identity and a conversion result (or an explicit output text + output IR). The planner never
    /// touches the file system and never returns a writable payload for a failed or partial
    /// conversion. Actual file write-back remains BLOCKED on B-03 (project lock protocol) and
    /// C-04 (writeback semantics); see docs/contracts/NLS_WRITEBACK_PLAN.md.
    /// </summary>
    public static class NlsWritebackPlanner
    {
        private static readonly List<string> NoCodes = new List<string>();
        private static readonly List<NlsWritebackLineChange> NoChanges = new List<NlsWritebackLineChange>();

        /// <summary>Plans a writeback from the Task131-133 conversion result.</summary>
        public static NlsWritebackPlan Plan(
            NlsWritebackSource? source,
            NlsConversionResult? conversion,
            NlsAnalysisResult? analysis = null)
        {
            if (conversion == null)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedNotDeliverable,
                    "a conversion result is required; null means no deliverable output exists",
                    NlsSpan.AtStart,
                    NoCodes,
                    NoCodes);
            }

            var blocking = new List<string>();
            var advisory = new List<string>();
            var blockingSeen = new HashSet<string>(StringComparer.Ordinal);
            var advisorySeen = new HashSet<string>(StringComparer.Ordinal);
            CollectCodes(conversion.Diagnostics, blocking, blockingSeen, advisory, advisorySeen);
            if (analysis != null)
            {
                CollectCodes(analysis.Diagnostics, blocking, blockingSeen, advisory, advisorySeen);
            }

            if (source == null)
            {
                return NlsWritebackPlan.Reject(
                    null,
                    NlsWritebackCodes.RejectedSourceMismatch,
                    "a source identity (file, bytes/text and SHA-256) is required to verify a writeback plan",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            if (!conversion.Deliverable || conversion.OutputText == null || conversion.OutputIr == null)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedNotDeliverable,
                    "conversion status '" + conversion.Status +
                    "' has no complete deliverable (output text and re-parsed IR); a partial or failed conversion must not be planned for writeback",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            var mismatch = FindMismatch(source, conversion.OutputText, conversion.OutputIr, analysis);
            if (mismatch != null)
            {
                return NlsWritebackPlan.Reject(source, NlsWritebackCodes.RejectedSourceMismatch, mismatch, NlsSpan.AtStart, blocking, advisory);
            }

            if (blocking.Count > 0)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedDiagnostics,
                    "the deliverable carries " + blocking.Count.ToString() + " error diagnostic(s) (first: '" +
                    blocking[0] + "'); a writeback plan must not ignore reported errors",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            var irProblem = FindIrProblem(conversion.OutputIr);
            if (irProblem != null)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    irProblem.Value.Code,
                    irProblem.Value.Message,
                    irProblem.Value.Span,
                    blocking,
                    advisory);
            }

            if (conversion.OutputText.Length == 0 && source.Text.Length > 0)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedEmptyOutput,
                    "the deliverable output is empty while the source is not; an empty writeback would delete the whole file, which this plan refuses",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            return BuildReady(source, conversion.OutputText, advisory);
        }

        /// <summary>
        /// Plans a writeback from an explicit output text and output IR (for callers that already hold
        /// a deliverable). Both are required; the same verification gates as the conversion overload
        /// apply.
        /// </summary>
        public static NlsWritebackPlan PlanFromOutput(
            NlsWritebackSource? source,
            string? outputText,
            NlsIrDocument? outputIr,
            NlsAnalysisResult? analysis = null,
            IReadOnlyList<NlsParseDiagnostic>? diagnostics = null)
        {
            var blocking = new List<string>();
            var advisory = new List<string>();
            var blockingSeen = new HashSet<string>(StringComparer.Ordinal);
            var advisorySeen = new HashSet<string>(StringComparer.Ordinal);
            CollectCodes(diagnostics, blocking, blockingSeen, advisory, advisorySeen);
            if (analysis != null)
            {
                CollectCodes(analysis.Diagnostics, blocking, blockingSeen, advisory, advisorySeen);
            }

            if (outputText == null || outputIr == null)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedNotDeliverable,
                    "both the output text and the output IR are required; a missing part means no deliverable exists",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            if (source == null)
            {
                return NlsWritebackPlan.Reject(
                    null,
                    NlsWritebackCodes.RejectedSourceMismatch,
                    "a source identity (file, bytes/text and SHA-256) is required to verify a writeback plan",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            var mismatch = FindMismatch(source, outputText, outputIr, analysis);
            if (mismatch != null)
            {
                return NlsWritebackPlan.Reject(source, NlsWritebackCodes.RejectedSourceMismatch, mismatch, NlsSpan.AtStart, blocking, advisory);
            }

            if (blocking.Count > 0)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedDiagnostics,
                    "the deliverable carries " + blocking.Count.ToString() + " error diagnostic(s) (first: '" +
                    blocking[0] + "'); a writeback plan must not ignore reported errors",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            var irProblem = FindIrProblem(outputIr);
            if (irProblem != null)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    irProblem.Value.Code,
                    irProblem.Value.Message,
                    irProblem.Value.Span,
                    blocking,
                    advisory);
            }

            if (outputText.Length == 0 && source.Text.Length > 0)
            {
                return NlsWritebackPlan.Reject(
                    source,
                    NlsWritebackCodes.RejectedEmptyOutput,
                    "the deliverable output is empty while the source is not; an empty writeback would delete the whole file, which this plan refuses",
                    NlsSpan.AtStart,
                    blocking,
                    advisory);
            }

            return BuildReady(source, outputText, advisory);
        }

        private static NlsWritebackPlan BuildReady(NlsWritebackSource source, string outputText, IReadOnlyList<string> advisory)
        {
            var sourceLines = NlsWritebackText.SplitLines(source.Text, out var sourceEnding, out var sourceFinalNewLine);
            var outputLines = NlsWritebackText.SplitLines(outputText, out var outputEnding, out var outputFinalNewLine);
            var diff = NlsWritebackDiff.Build(source.File, sourceLines, outputLines);
            var lineEndingChanged = sourceEnding != outputEnding || sourceFinalNewLine != outputFinalNewLine;
            var hasChanges = diff.Changes.Count > 0 || lineEndingChanged;

            var diagnostics = new List<NlsWritebackDiagnostic>
            {
                new NlsWritebackDiagnostic(
                    NlsWritebackCodes.PlanReady,
                    NlsSeverity.Info,
                    "memory-only writeback plan is ready; NLS file write-back remains blocked on B-03 (project lock protocol) and C-04 (writeback semantics)",
                    NlsSpan.AtStart),
            };

            if (!hasChanges)
            {
                diagnostics.Add(new NlsWritebackDiagnostic(
                    NlsWritebackCodes.NoChanges,
                    NlsSeverity.Info,
                    "the output is content-identical to the source, so the plan has an empty diff and nothing to write",
                    NlsSpan.AtStart));
            }

            if (lineEndingChanged)
            {
                diagnostics.Add(new NlsWritebackDiagnostic(
                    NlsWritebackCodes.LineEndingChanged,
                    NlsSeverity.Info,
                    "line endings or the final newline differ (source " + DescribeLineEnding(sourceEnding, sourceFinalNewLine) +
                    ", output " + DescribeLineEnding(outputEnding, outputFinalNewLine) +
                    "); the line diff compares logical lines only",
                    NlsSpan.AtStart));
            }

            if (diff.Fallback)
            {
                diagnostics.Add(new NlsWritebackDiagnostic(
                    NlsWritebackCodes.DiffFallback,
                    NlsSeverity.Warning,
                    "the line diff exceeded the bounded limits and fell back to a single whole-file replace hunk",
                    NlsSpan.AtStart));
            }

            return new NlsWritebackPlan(
                NlsWritebackStatus.Ready,
                source,
                outputText,
                diff.Changes,
                diff.HunkCount,
                diagnostics,
                NoCodes,
                advisory,
                diff.UnifiedDiff,
                hasChanges,
                sourceEnding,
                outputEnding,
                sourceFinalNewLine,
                outputFinalNewLine);
        }

        private static string DescribeLineEnding(NlsWritebackLineEnding ending, bool finalNewLine)
        {
            string id;
            switch (ending)
            {
                case NlsWritebackLineEnding.Lf: id = "lf"; break;
                case NlsWritebackLineEnding.CrLf: id = "crlf"; break;
                case NlsWritebackLineEnding.Cr: id = "cr"; break;
                case NlsWritebackLineEnding.Mixed: id = "mixed"; break;
                default: id = "none"; break;
            }

            return id + "/" + (finalNewLine ? "final-newline" : "no-final-newline");
        }

        private static string? FindMismatch(
            NlsWritebackSource source,
            string outputText,
            NlsIrDocument outputIr,
            NlsAnalysisResult? analysis)
        {
            if (!string.IsNullOrEmpty(outputIr.SourceFile) &&
                !string.Equals(outputIr.SourceFile, source.File, StringComparison.Ordinal))
            {
                return "the output IR names source file '" + outputIr.SourceFile + "' but the source identity is '" +
                       source.File + "'";
            }

            if (outputIr.SourceText != null &&
                !string.Equals(outputIr.SourceText, outputText, StringComparison.Ordinal))
            {
                return "the output IR snapshot does not match the deliverable output text; the deliverable is stale or was assembled inconsistently";
            }

            if (analysis != null && !string.IsNullOrEmpty(analysis.SourceFile) &&
                !string.Equals(analysis.SourceFile, source.File, StringComparison.Ordinal))
            {
                return "the analysis result describes '" + analysis.SourceFile + "' but the source identity is '" +
                       source.File + "'";
            }

            return null;
        }

        private static IrProblem? FindIrProblem(NlsIrDocument outputIr)
        {
            var collector = new NlsIrCollectingVisitor();
            NlsIrWalker.Walk(outputIr, collector);
            foreach (var unit in collector.Units)
            {
                if (!Enum.IsDefined(typeof(NlsIrKind), unit.Kind) || unit.Kind == NlsIrKind.Unknown)
                {
                    return new IrProblem(
                        NlsWritebackCodes.RejectedUnknownNode,
                        "the output IR contains the unknown node kind '" + unit.Kind.ToString() +
                        "'; a writeback plan must not guess how to render an unhandled node",
                        unit.Span);
                }

                if (unit.Attributes.TryGetValue("syntaxKind", out var syntaxKind) &&
                    !IsKnownSyntaxKindName(syntaxKind))
                {
                    return new IrProblem(
                        NlsWritebackCodes.RejectedUnknownNode,
                        "the output IR unit '" + NlsIrKinds.ToId(unit.Kind) + "' carries the unmapped syntaxKind '" +
                        (syntaxKind ?? "<null>") + "'; unreported syntax provenance is treated as an unknown node",
                        unit.Span);
                }
            }

            foreach (var diagnostic in NlsIrValidator.Validate(outputIr))
            {
                if (diagnostic.Severity == NlsSeverity.Error)
                {
                    return new IrProblem(
                        NlsWritebackCodes.RejectedInvalidIr,
                        "the output IR failed structural validation (" + diagnostic.Code + "): " + diagnostic.Message,
                        diagnostic.Span);
                }
            }

            return null;
        }

        private static bool IsKnownSyntaxKindName(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            NlsSyntaxKind parsed;
            return Enum.TryParse(value, false, out parsed) &&
                   Enum.IsDefined(typeof(NlsSyntaxKind), parsed) &&
                   string.Equals(parsed.ToString(), value, StringComparison.Ordinal);
        }

        private static void CollectCodes(
            IReadOnlyList<NlsParseDiagnostic>? diagnostics,
            List<string> blocking,
            HashSet<string> blockingSeen,
            List<string> advisory,
            HashSet<string> advisorySeen)
        {
            if (diagnostics == null)
            {
                return;
            }

            foreach (var diagnostic in diagnostics)
            {
                if (diagnostic.Severity == NlsSeverity.Error)
                {
                    AddCode(blocking, blockingSeen, diagnostic.Code);
                }
                else
                {
                    AddCode(advisory, advisorySeen, diagnostic.Code);
                }
            }
        }

        private static void CollectCodes(
            IReadOnlyList<NlsAnalysisDiagnostic>? diagnostics,
            List<string> blocking,
            HashSet<string> blockingSeen,
            List<string> advisory,
            HashSet<string> advisorySeen)
        {
            if (diagnostics == null)
            {
                return;
            }

            foreach (var diagnostic in diagnostics)
            {
                if (diagnostic.Severity == NlsSeverity.Error)
                {
                    AddCode(blocking, blockingSeen, diagnostic.Code);
                }
                else
                {
                    AddCode(advisory, advisorySeen, diagnostic.Code);
                }
            }
        }

        private static void AddCode(List<string> codes, HashSet<string> seen, string? code)
        {
            if (string.IsNullOrEmpty(code))
            {
                return;
            }

            if (seen.Add(code))
            {
                codes.Add(code);
            }
        }

        private readonly struct IrProblem
        {
            public IrProblem(string code, string message, NlsSpan span)
            {
                Code = code;
                Message = message;
                Span = span;
            }

            public string Code { get; }

            public string Message { get; }

            public NlsSpan Span { get; }
        }
    }

    /// <summary>Bounded text helpers shared by the identity and the planner; no IO is involved.</summary>
    internal static class NlsWritebackText
    {
        public static byte[] Utf8Bytes(string text)
        {
            return new UTF8Encoding(false, true).GetBytes(text);
        }

        /// <summary>
        /// Splits on LF, CRLF and lone CR while recording the dominant ending and whether the text ends
        /// with a terminator. A terminator never produces an extra trailing empty line.
        /// </summary>
        public static List<string> SplitLines(string text, out NlsWritebackLineEnding ending, out bool finalNewLine)
        {
            var lines = new List<string>();
            var kinds = 0;
            finalNewLine = false;
            var start = 0;
            var index = 0;
            while (index < text.Length)
            {
                var current = text[index];
                if (current == '\r')
                {
                    lines.Add(text.Substring(start, index - start));
                    if (index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        kinds |= 2;
                        index += 2;
                    }
                    else
                    {
                        kinds |= 4;
                        index += 1;
                    }

                    start = index;
                    finalNewLine = index == text.Length;
                    continue;
                }

                if (current == '\n')
                {
                    lines.Add(text.Substring(start, index - start));
                    kinds |= 1;
                    index += 1;
                    start = index;
                    finalNewLine = index == text.Length;
                    continue;
                }

                index += 1;
            }

            if (start < text.Length)
            {
                lines.Add(text.Substring(start));
                finalNewLine = false;
            }

            ending = kinds switch
            {
                0 => NlsWritebackLineEnding.None,
                1 => NlsWritebackLineEnding.Lf,
                2 => NlsWritebackLineEnding.CrLf,
                4 => NlsWritebackLineEnding.Cr,
                _ => NlsWritebackLineEnding.Mixed,
            };
            return lines;
        }

        public static int CountLines(string text)
        {
            var count = 0;
            var index = 0;
            while (index < text.Length)
            {
                if (text[index] == '\r')
                {
                    count++;
                    index += index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
                }
                else if (text[index] == '\n')
                {
                    count++;
                    index++;
                }
                else
                {
                    index++;
                }
            }

            if (text.Length > 0 && text[text.Length - 1] != '\n' && text[text.Length - 1] != '\r')
            {
                count++;
            }

            return count;
        }
    }

    /// <summary>Deterministic bounded line diff and canonical unified-diff rendering.</summary>
    internal static class NlsWritebackDiff
    {
        private enum OpKind
        {
            Equal = 0,
            Added = 1,
            Removed = 2,
        }

        private readonly struct Op
        {
            public Op(OpKind kind, string text)
            {
                Kind = kind;
                Text = text;
            }

            public OpKind Kind { get; }

            public string Text { get; }
        }

        internal readonly struct DiffResult
        {
            public DiffResult(List<NlsWritebackLineChange> changes, int hunkCount, string unifiedDiff, bool fallback)
            {
                Changes = changes;
                HunkCount = hunkCount;
                UnifiedDiff = unifiedDiff;
                Fallback = fallback;
            }

            public List<NlsWritebackLineChange> Changes { get; }

            public int HunkCount { get; }

            public string UnifiedDiff { get; }

            public bool Fallback { get; }
        }

        public static DiffResult Build(string file, List<string> sourceLines, List<string> outputLines)
        {
            if (LinesEqual(sourceLines, outputLines))
            {
                return new DiffResult(new List<NlsWritebackLineChange>(), 0, string.Empty, false);
            }

            var fallback = false;
            List<Op> operations;
            var sourceCount = sourceLines.Count;
            var outputCount = outputLines.Count;
            var cells = (long)(sourceCount + 1) * (outputCount + 1);
            if (sourceCount > NlsWritebackLimits.MaxDiffLines ||
                outputCount > NlsWritebackLimits.MaxDiffLines ||
                cells > NlsWritebackLimits.MaxDiffCells)
            {
                fallback = true;
                operations = new List<Op>(sourceCount + outputCount);
                foreach (var line in sourceLines)
                {
                    operations.Add(new Op(OpKind.Removed, line));
                }

                foreach (var line in outputLines)
                {
                    operations.Add(new Op(OpKind.Added, line));
                }
            }
            else
            {
                operations = BuildLcs(sourceLines, outputLines);
            }

            return Render(file, operations, fallback);
        }

        private static List<Op> BuildLcs(List<string> sourceLines, List<string> outputLines)
        {
            var sourceCount = sourceLines.Count;
            var outputCount = outputLines.Count;
            var table = new int[sourceCount + 1, outputCount + 1];
            for (var i = sourceCount - 1; i >= 0; i--)
            {
                for (var j = outputCount - 1; j >= 0; j--)
                {
                    if (string.Equals(sourceLines[i], outputLines[j], StringComparison.Ordinal))
                    {
                        table[i, j] = table[i + 1, j + 1] + 1;
                    }
                    else
                    {
                        table[i, j] = Math.Max(table[i + 1, j], table[i, j + 1]);
                    }
                }
            }

            var operations = new List<Op>(sourceCount + outputCount);
            var sourceIndex = 0;
            var outputIndex = 0;
            while (sourceIndex < sourceCount && outputIndex < outputCount)
            {
                if (string.Equals(sourceLines[sourceIndex], outputLines[outputIndex], StringComparison.Ordinal))
                {
                    operations.Add(new Op(OpKind.Equal, sourceLines[sourceIndex]));
                    sourceIndex++;
                    outputIndex++;
                }
                else if (table[sourceIndex + 1, outputIndex] >= table[sourceIndex, outputIndex + 1])
                {
                    operations.Add(new Op(OpKind.Removed, sourceLines[sourceIndex]));
                    sourceIndex++;
                }
                else
                {
                    operations.Add(new Op(OpKind.Added, outputLines[outputIndex]));
                    outputIndex++;
                }
            }

            while (sourceIndex < sourceCount)
            {
                operations.Add(new Op(OpKind.Removed, sourceLines[sourceIndex]));
                sourceIndex++;
            }

            while (outputIndex < outputCount)
            {
                operations.Add(new Op(OpKind.Added, outputLines[outputIndex]));
                outputIndex++;
            }

            return operations;
        }

        private static DiffResult Render(string file, List<Op> operations, bool fallback)
        {
            var changes = new List<NlsWritebackLineChange>();
            var sourceBefore = new int[operations.Count + 1];
            var targetBefore = new int[operations.Count + 1];
            for (var i = 0; i < operations.Count; i++)
            {
                sourceBefore[i + 1] = sourceBefore[i] + (operations[i].Kind != OpKind.Added ? 1 : 0);
                targetBefore[i + 1] = targetBefore[i] + (operations[i].Kind != OpKind.Removed ? 1 : 0);
            }

            var text = new StringBuilder();
            text.Append("--- a/").Append(file).Append('\n');
            text.Append("+++ b/").Append(file).Append('\n');
            var hunks = 0;
            var index = 0;
            while (index < operations.Count)
            {
                if (operations[index].Kind == OpKind.Equal)
                {
                    index++;
                    continue;
                }

                var firstChange = index;
                var lastChange = index;
                var scan = index;
                while (scan < operations.Count)
                {
                    if (operations[scan].Kind != OpKind.Equal)
                    {
                        lastChange = scan;
                        scan++;
                        continue;
                    }

                    var runStart = scan;
                    while (scan < operations.Count && operations[scan].Kind == OpKind.Equal)
                    {
                        scan++;
                    }

                    if (scan < operations.Count && scan - runStart <= 2 * NlsWritebackLimits.ContextLines)
                    {
                        continue;
                    }

                    break;
                }

                var start = Math.Max(0, firstChange - NlsWritebackLimits.ContextLines);
                var end = Math.Min(operations.Count, lastChange + 1 + NlsWritebackLimits.ContextLines);
                var oldCount = 0;
                var newCount = 0;
                for (var i = start; i < end; i++)
                {
                    if (operations[i].Kind != OpKind.Added)
                    {
                        oldCount++;
                    }

                    if (operations[i].Kind != OpKind.Removed)
                    {
                        newCount++;
                    }
                }

                text.Append("@@ -").Append(FormatRange(sourceBefore[start], oldCount))
                    .Append(" +").Append(FormatRange(targetBefore[start], newCount)).Append(" @@\n");
                for (var i = start; i < end; i++)
                {
                    var operation = operations[i];
                    switch (operation.Kind)
                    {
                        case OpKind.Equal:
                            changes.Add(new NlsWritebackLineChange(
                                NlsWritebackChangeKind.Context,
                                sourceBefore[i] + 1,
                                targetBefore[i] + 1,
                                operation.Text));
                            text.Append(' ').Append(operation.Text).Append('\n');
                            break;
                        case OpKind.Removed:
                            changes.Add(new NlsWritebackLineChange(
                                NlsWritebackChangeKind.Removed,
                                sourceBefore[i] + 1,
                                0,
                                operation.Text));
                            text.Append('-').Append(operation.Text).Append('\n');
                            break;
                        default:
                            changes.Add(new NlsWritebackLineChange(
                                NlsWritebackChangeKind.Added,
                                0,
                                targetBefore[i] + 1,
                                operation.Text));
                            text.Append('+').Append(operation.Text).Append('\n');
                            break;
                    }
                }

                hunks++;
                index = end;
            }

            return new DiffResult(changes, hunks, text.ToString(), fallback);
        }

        private static string FormatRange(int start, int count)
        {
            return count == 0
                ? start.ToString() + ",0"
                : (start + 1).ToString() + "," + count.ToString();
        }

        private static bool LinesEqual(List<string> left, List<string> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (var i = 0; i < left.Count; i++)
            {
                if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
