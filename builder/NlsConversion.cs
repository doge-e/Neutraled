using System;
using System.Collections.Generic;
using System.Text;

namespace Neutraled.Builder
{
    /// <summary>Target language of one bounded NLS conversion (Task131).</summary>
    public enum NlsConversionTarget
    {
        Gml = 0,
        Lua = 1,
        Ntl = 2,
        Dialogue = 3,
    }

    /// <summary>Ids and language mapping for <see cref="NlsConversionTarget"/>; ids match the frontend language ids.</summary>
    public static class NlsConversionTargets
    {
        public static readonly IReadOnlyList<NlsConversionTarget> All = new[]
        {
            NlsConversionTarget.Gml,
            NlsConversionTarget.Lua,
            NlsConversionTarget.Ntl,
            NlsConversionTarget.Dialogue,
        };

        public static string ToId(NlsConversionTarget target)
        {
            switch (target)
            {
                case NlsConversionTarget.Gml: return "gml";
                case NlsConversionTarget.Lua: return "lua";
                case NlsConversionTarget.Ntl: return "ntl";
                case NlsConversionTarget.Dialogue: return "dialogue";
                default: return "unknown";
            }
        }

        public static bool TryParse(string? id, out NlsConversionTarget target)
        {
            target = NlsConversionTarget.Gml;
            if (id == null)
            {
                return false;
            }

            switch (id.Trim().ToLowerInvariant())
            {
                case "gml": target = NlsConversionTarget.Gml; return true;
                case "lua": target = NlsConversionTarget.Lua; return true;
                case "ntl": target = NlsConversionTarget.Ntl; return true;
                case "dialogue": target = NlsConversionTarget.Dialogue; return true;
                default: return false;
            }
        }

        public static NlsLanguage ToLanguage(NlsConversionTarget target)
        {
            switch (target)
            {
                case NlsConversionTarget.Gml: return NlsLanguage.Gml;
                case NlsConversionTarget.Lua: return NlsLanguage.Lua;
                case NlsConversionTarget.Ntl: return NlsLanguage.Ntl;
                case NlsConversionTarget.Dialogue: return NlsLanguage.Dialogue;
                default: throw new ArgumentOutOfRangeException(nameof(target));
            }
        }
    }

    /// <summary>
    /// The deliberately small conversion matrix of this pass. Same-language code conversion
    /// (gml -&gt; gml, lua -&gt; lua) is a formatting pass; only gml &lt;-&gt; lua crosses languages.
    /// </summary>
    public static class NlsConversionMatrix
    {
        public static bool IsSupported(NlsLanguage source, NlsConversionTarget target)
        {
            switch (source)
            {
                case NlsLanguage.Gml:
                    return target == NlsConversionTarget.Gml || target == NlsConversionTarget.Lua;
                case NlsLanguage.Lua:
                    return target == NlsConversionTarget.Lua || target == NlsConversionTarget.Gml;
                case NlsLanguage.Ntl:
                    return target == NlsConversionTarget.Ntl;
                case NlsLanguage.Dialogue:
                    return target == NlsConversionTarget.Dialogue;
                default:
                    return false;
            }
        }

        public static string UnsupportedReason(NlsLanguage source, NlsConversionTarget target)
        {
            var sourceId = NlsLanguages.ToId(source);
            var targetId = NlsConversionTargets.ToId(target);
            if (source == NlsLanguage.Dialogue || target == NlsConversionTarget.Dialogue)
            {
                return "no bounded '" + sourceId + "' -> '" + targetId +
                       "' conversion is implemented: the dialogue frontend only classifies lines and this repository has no formal dialogue script specification (backslash F/E semantics undefined), so Task133 is only partially supported";
            }

            if (source == NlsLanguage.Ntl || target == NlsConversionTarget.Ntl)
            {
                return "no bounded '" + sourceId + "' -> '" + targetId +
                       "' conversion is implemented: ntl is line-oriented and only same-language line-preserving output is supported";
            }

            return "no bounded '" + sourceId + "' -> '" + targetId +
                   "' conversion is implemented; the supported pairs are gml<->lua, gml->gml, lua->lua, ntl->ntl and dialogue->dialogue";
        }
    }

    public enum NlsConversionStatus
    {
        Succeeded = 0,
        Partial = 1,
        None = 2,
    }

    /// <summary>
    /// Outcome of <see cref="NlsConverter.Convert(NlsConversionRequest?)"/>. A conversion only
    /// produces a writable result when <see cref="Deliverable"/> is true; a partial result may
    /// carry preview text for diagnostics but must not be written back as a complete output.
    /// </summary>
    public sealed class NlsConversionResult
    {
        private NlsConversionResult(
            NlsConversionStatus status,
            string? outputText,
            NlsIrDocument? outputIr,
            IReadOnlyList<NlsParseDiagnostic> diagnostics)
        {
            Status = status;
            OutputText = outputText;
            OutputIr = outputIr;
            Diagnostics = diagnostics;
        }

        public NlsConversionStatus Status { get; }

        public bool Succeeded => Status == NlsConversionStatus.Succeeded;

        /// <summary>True only for a complete conversion whose output re-parsed successfully.</summary>
        public bool Deliverable => Succeeded && OutputText != null && OutputIr != null;

        public string? OutputText { get; }

        public NlsIrDocument? OutputIr { get; }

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

        public string? PrimaryFailureCode
        {
            get
            {
                // The conversion layer reports its own nls-convert-* classification first; a
                // carried-over source diagnostic only becomes primary when no conversion
                // diagnostic explains the failure.
                string? sourceCode = null;
                foreach (var diagnostic in Diagnostics)
                {
                    if (diagnostic.Severity != NlsSeverity.Error)
                    {
                        continue;
                    }

                    if (diagnostic.Code.StartsWith("nls-convert-", System.StringComparison.Ordinal))
                    {
                        return diagnostic.Code;
                    }

                    if (sourceCode == null)
                    {
                        sourceCode = diagnostic.Code;
                    }
                }

                return sourceCode;
            }
        }

        internal static NlsConversionResult Success(string outputText, NlsIrDocument outputIr, List<NlsParseDiagnostic> diagnostics)
        {
            return new NlsConversionResult(NlsConversionStatus.Succeeded, outputText, outputIr, diagnostics.ToArray());
        }

        internal static NlsConversionResult Preview(string outputText, List<NlsParseDiagnostic> diagnostics)
        {
            return new NlsConversionResult(NlsConversionStatus.Partial, outputText, null, diagnostics.ToArray());
        }

        internal static NlsConversionResult Failure(List<NlsParseDiagnostic> diagnostics)
        {
            return new NlsConversionResult(NlsConversionStatus.None, null, null, diagnostics.ToArray());
        }
    }

    /// <summary>One conversion request: source text, a frontend parse result, or an IR document.</summary>
    public sealed class NlsConversionRequest
    {
        private NlsConversionRequest()
        {
        }

        public NlsLanguage SourceLanguage { get; private set; } = NlsLanguage.Gml;

        public NlsConversionTarget Target { get; private set; } = NlsConversionTarget.Gml;

        public string SourceFile { get; private set; } = string.Empty;

        public string? SourceText { get; private set; }

        public NlsFrontendResult? ParseResult { get; private set; }

        public NlsIrDocument? Ir { get; private set; }

        public static NlsConversionRequest FromSource(string sourceFile, NlsLanguage sourceLanguage, NlsConversionTarget target, string sourceText)
        {
            if (sourceFile == null)
            {
                throw new ArgumentNullException(nameof(sourceFile));
            }

            if (sourceText == null)
            {
                throw new ArgumentNullException(nameof(sourceText));
            }

            return new NlsConversionRequest
            {
                SourceLanguage = sourceLanguage,
                Target = target,
                SourceFile = sourceFile,
                SourceText = sourceText,
            };
        }

        public static NlsConversionRequest FromParseResult(NlsConversionTarget target, NlsFrontendResult parseResult, NlsSourceText? source = null)
        {
            if (parseResult == null)
            {
                throw new ArgumentNullException(nameof(parseResult));
            }

            if (source != null && source.Language != parseResult.Language)
            {
                throw new ArgumentException("the source text language does not match the parse result language", nameof(source));
            }

            return new NlsConversionRequest
            {
                SourceLanguage = parseResult.Language,
                Target = target,
                ParseResult = parseResult,
                SourceFile = source == null ? string.Empty : source.File,
                SourceText = source == null ? null : source.Text,
            };
        }

        public static NlsConversionRequest FromIr(NlsConversionTarget target, NlsIrDocument document)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            return new NlsConversionRequest
            {
                SourceLanguage = document.Language,
                Target = target,
                Ir = document,
                SourceFile = document.SourceFile,
                SourceText = document.SourceText,
            };
        }
    }

    /// <summary>
    /// Task131/Task132/Task133 conversion boundary. Every output is re-parsed by the target
    /// frontend before it is reported as deliverable; a failed re-parse downgrades the result to
    /// <see cref="NlsConversionStatus.Partial"/>. The converter never drops an unsupported
    /// construct silently: it fails with a specific diagnostic instead.
    /// </summary>
    public static class NlsConverter
    {
        private static readonly NlsFrontendRegistry Registry = new NlsFrontendRegistry();

        public static NlsConversionResult Convert(NlsConversionRequest? request)
        {
            var diagnostics = new List<NlsParseDiagnostic>();
            if (request == null)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-null-request",
                    "a conversion request is required but null was passed",
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            NlsIrDocument document;
            NlsLanguage sourceLanguage;
            string sourceFile;
            string? sourceText;

            if (request.Ir != null)
            {
                document = request.Ir;
                sourceLanguage = document.Language;
                sourceFile = string.IsNullOrEmpty(document.SourceFile) ? request.SourceFile : document.SourceFile;
                sourceText = document.SourceText ?? request.SourceText;
                foreach (var diagnostic in document.Diagnostics)
                {
                    diagnostics.Add(diagnostic);
                }
            }
            else if (request.ParseResult != null)
            {
                var parseResult = request.ParseResult;
                sourceLanguage = parseResult.Language;
                sourceFile = request.SourceFile;
                sourceText = request.SourceText;
                if (request.SourceText != null && request.SourceLanguage != sourceLanguage)
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-convert-source-language-mismatch",
                        "the request source language '" + NlsLanguages.ToId(request.SourceLanguage) +
                        "' does not match the parse result language '" + NlsLanguages.ToId(sourceLanguage) + "'",
                        NlsSpan.AtStart));
                    return NlsConversionResult.Failure(diagnostics);
                }

                if (!parseResult.Ok)
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-convert-source-parse-failed",
                        "the source frontend reported errors, so no conversion output can be delivered",
                        NlsSpan.AtStart));
                    foreach (var diagnostic in parseResult.Diagnostics)
                    {
                        diagnostics.Add(diagnostic);
                    }

                    return NlsConversionResult.Failure(diagnostics);
                }

                var source = sourceText == null ? null : new NlsSourceText(sourceFile, sourceText, sourceLanguage);
                document = NlsIrMapper.Map(source, parseResult);
                sourceText = document.SourceText;
            }
            else if (request.SourceText != null)
            {
                var source = new NlsSourceText(request.SourceFile, request.SourceText, request.SourceLanguage);
                var parseResult = Registry.Parse(source);
                foreach (var diagnostic in parseResult.Diagnostics)
                {
                    diagnostics.Add(diagnostic);
                }

                if (!parseResult.Ok)
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-convert-source-parse-failed",
                        "the source text could not be parsed by the '" + NlsLanguages.ToId(source.Language) +
                        "' frontend, so no conversion output can be delivered",
                        NlsSpan.AtStart));
                    return NlsConversionResult.Failure(diagnostics);
                }

                document = NlsIrMapper.Map(source, parseResult);
                sourceLanguage = source.Language;
                sourceFile = source.File;
                sourceText = source.Text;
            }
            else
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-missing-input",
                    "the conversion request carries neither a parse result, an IR document, nor source text",
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            var sourceHasErrors = false;
            foreach (var diagnostic in document.Diagnostics)
            {
                if (diagnostic.Severity == NlsSeverity.Error)
                {
                    sourceHasErrors = true;
                    break;
                }
            }

            if (sourceHasErrors)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-source-parse-failed",
                    "the input carries error diagnostics from its source frontend, so no conversion output can be delivered",
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            if (!NlsConversionMatrix.IsSupported(sourceLanguage, request.Target))
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-unsupported-pair",
                    NlsConversionMatrix.UnsupportedReason(sourceLanguage, request.Target),
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            var validationErrors = 0;
            foreach (var diagnostic in NlsIrValidator.Validate(document))
            {
                if (diagnostic.Severity == NlsSeverity.Error)
                {
                    validationErrors++;
                }

                diagnostics.Add(diagnostic);
            }

            if (validationErrors > 0)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-ir-invalid",
                    "the IR document failed structural validation, so it cannot be converted",
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            var targetLanguage = NlsConversionTargets.ToLanguage(request.Target);
            string outputText;
            NlsLineTable? lineTable = null;
            if (sourceLanguage == NlsLanguage.Dialogue || sourceLanguage == NlsLanguage.Ntl)
            {
                if (!NlsLinePreservingTranspiler.TryTranspile(document, request.Target, sourceText, diagnostics, out outputText, out lineTable))
                {
                    return NlsConversionResult.Failure(diagnostics);
                }
            }
            else
            {
                if (!NlsCodeTranspiler.TryTranspile(document, request.Target, diagnostics, out outputText))
                {
                    return NlsConversionResult.Failure(diagnostics);
                }
            }

            var outputSource = new NlsSourceText(sourceFile, outputText, targetLanguage);
            var reparsed = Registry.Parse(outputSource);
            foreach (var diagnostic in reparsed.Diagnostics)
            {
                diagnostics.Add(diagnostic);
            }

            if (!reparsed.Ok)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-output-unparseable",
                    "the generated '" + NlsConversionTargets.ToId(request.Target) +
                    "' output could not be re-parsed by its own frontend; the text is a preview only and must not be written back",
                    NlsSpan.AtStart));
                return NlsConversionResult.Preview(outputText, diagnostics);
            }

            var outputIr = NlsIrMapper.Map(outputSource, reparsed);
            if (lineTable != null && outputIr.Units.Count == 1 && outputIr.Units[0].Kind == NlsIrKind.Root)
            {
                var lines = outputIr.Units[0].Children;
                for (var i = 0; i < lines.Count && i < lineTable.Rows.Count; i++)
                {
                    var row = lineTable.Rows[i];
                    lines[i].Attributes["rawLine"] = row.RawLine;
                    lines[i].Attributes["lineEnding"] = row.LineEnding;
                    lines[i].Attributes["lineClass"] = NlsIrKinds.ToId(row.Kind);
                }
            }

            return NlsConversionResult.Success(outputText, outputIr, diagnostics);
        }

        /// <summary>Convenience entry point for Task133: dialogue text to a line-preserving IR document.</summary>
        public static NlsConversionResult DialogueLinesToIr(NlsSourceText? source)
        {
            if (source == null)
            {
                var diagnostics = new List<NlsParseDiagnostic>();
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-null-source",
                    "dialogue line conversion needs a source text but null was passed",
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            if (source.Language != NlsLanguage.Dialogue)
            {
                var diagnostics = new List<NlsParseDiagnostic>();
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-source-language-mismatch",
                    "dialogue line conversion requires the dialogue language but got '" +
                    NlsLanguages.ToId(source.Language) + "'",
                    NlsSpan.AtStart));
                return NlsConversionResult.Failure(diagnostics);
            }

            return Convert(NlsConversionRequest.FromSource(source.File, NlsLanguage.Dialogue, NlsConversionTarget.Dialogue, source.Text));
        }
    }

    internal sealed class NlsLineRow
    {
        public NlsLineRow(string rawLine, string lineEnding, NlsIrKind kind)
        {
            RawLine = rawLine;
            LineEnding = lineEnding;
            Kind = kind;
        }

        public string RawLine { get; }

        public string LineEnding { get; }

        public NlsIrKind Kind { get; }
    }

    internal sealed class NlsLineTable
    {
        public List<NlsLineRow> Rows { get; } = new List<NlsLineRow>();
    }

    internal sealed class NlsLineSegment
    {
        public NlsLineSegment(string raw, string ending)
        {
            Raw = raw;
            Ending = ending;
        }

        public string Raw { get; }

        public string Ending { get; }
    }

    /// <summary>
    /// Task133 line-preserving conversion for the line-oriented frontends. When the IR carries a
    /// verbatim snapshot the raw lines are copied byte-for-byte (including CRLF and a missing final
    /// newline); without a snapshot the lines are rebuilt from the classification and a warning is
    /// emitted. Dialogue control codes are never rewritten: they are copied verbatim and reported
    /// as opaque, because no formal dialogue script specification exists.
    /// </summary>
    internal static class NlsLinePreservingTranspiler
    {
        public static bool TryTranspile(
            NlsIrDocument document,
            NlsConversionTarget target,
            string? sourceText,
            List<NlsParseDiagnostic> diagnostics,
            out string output,
            out NlsLineTable? lineTable)
        {
            output = string.Empty;
            lineTable = null;
            if (document.Units.Count != 1 || document.Units[0].Kind != NlsIrKind.Root)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-line-root-mismatch",
                    "a bounded " + NlsConversionTargets.ToId(target) +
                    " line conversion needs exactly one IR root unit, but the document has " +
                    document.Units.Count.ToString() + " top-level unit(s)",
                    NlsSpan.AtStart));
                return false;
            }

            var lines = document.Units[0].Children;
            foreach (var line in lines)
            {
                if (!IsSupportedLineKind(document.Language, line.Kind))
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-convert-unsupported-line",
                        "line unit kind '" + NlsIrKinds.ToId(line.Kind) + "' is outside the bounded '" +
                        NlsLanguages.ToId(document.Language) + "' line subset; the conversion refuses to drop it silently",
                        line.Span));
                    return false;
                }
            }

            var table = new NlsLineTable();
            var builder = new StringBuilder();
            if (sourceText == null)
            {
                diagnostics.Add(NlsDiagnostics.Warning(
                    "nls-convert-raw-line-rebuilt",
                    "the IR document carries no source-text snapshot; raw lines are rebuilt from the classified line units, so original leading whitespace and line endings are not preserved (the output is bounded and must not be treated as a lossless write-back)",
                    NlsSpan.AtStart));
                foreach (var line in lines)
                {
                    var raw = RebuildRawLine(document.Language, line, diagnostics);
                    if (raw == null)
                    {
                        return false;
                    }

                    builder.Append(raw).Append('\n');
                    table.Rows.Add(new NlsLineRow(raw, "\n", line.Kind));
                }
            }
            else
            {
                var segments = SplitLines(sourceText);
                if (segments.Count != lines.Count)
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-convert-line-count-mismatch",
                        "the source snapshot has " + segments.Count.ToString() + " line(s) but the IR has " +
                        lines.Count.ToString() + " classified line unit(s); refusing to guess the pairing",
                        NlsSpan.AtStart));
                    return false;
                }

                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    var segment = segments[i];
                    builder.Append(segment.Raw).Append(segment.Ending);
                    table.Rows.Add(new NlsLineRow(segment.Raw, segment.Ending, line.Kind));
                    if (document.Language == NlsLanguage.Dialogue)
                    {
                        AnalyzeDialogueLine(line, segment.Raw, diagnostics);
                    }
                }
            }

            output = builder.ToString();
            lineTable = table;
            return true;
        }

        private static bool IsSupportedLineKind(NlsLanguage language, NlsIrKind kind)
        {
            switch (language)
            {
                case NlsLanguage.Dialogue:
                    return kind == NlsIrKind.Text
                        || kind == NlsIrKind.Speaker
                        || kind == NlsIrKind.Option
                        || kind == NlsIrKind.Control
                        || kind == NlsIrKind.Blank;
                case NlsLanguage.Ntl:
                    return kind == NlsIrKind.Command
                        || kind == NlsIrKind.Comment
                        || kind == NlsIrKind.Blank;
                default:
                    return false;
            }
        }

        private static string? RebuildRawLine(NlsLanguage language, NlsIrUnit line, List<NlsParseDiagnostic> diagnostics)
        {
            switch (line.Kind)
            {
                case NlsIrKind.Blank:
                    return string.Empty;
                case NlsIrKind.Text:
                case NlsIrKind.Speaker:
                case NlsIrKind.Option:
                case NlsIrKind.Control:
                case NlsIrKind.Comment:
                    return line.Name ?? string.Empty;
                case NlsIrKind.Command:
                    var command = line.Name;
                    if (string.IsNullOrEmpty(command))
                    {
                        diagnostics.Add(NlsDiagnostics.Error(
                            "nls-convert-unsupported-line",
                            "a command line unit has no command name and there is no source snapshot to recover it from",
                            line.Span));
                        return null;
                    }

                    return string.IsNullOrEmpty(line.Value) ? command : command + " " + line.Value;
                default:
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-convert-unsupported-line",
                        "line unit kind '" + NlsIrKinds.ToId(line.Kind) + "' cannot be rebuilt without a source snapshot",
                        line.Span));
                    return null;
            }
        }

        private static List<NlsLineSegment> SplitLines(string text)
        {
            var segments = new List<NlsLineSegment>();
            var offset = 0;
            while (offset < text.Length)
            {
                var newline = text.IndexOf('\n', offset);
                if (newline < 0)
                {
                    segments.Add(new NlsLineSegment(text.Substring(offset), string.Empty));
                    break;
                }

                var end = newline;
                var ending = "\n";
                if (end > offset && text[end - 1] == '\r')
                {
                    end--;
                    ending = "\r\n";
                }

                segments.Add(new NlsLineSegment(text.Substring(offset, end - offset), ending));
                offset = newline + 1;
            }

            return segments;
        }

        private static void AnalyzeDialogueLine(NlsIrUnit line, string raw, List<NlsParseDiagnostic> diagnostics)
        {
            if (line.Kind == NlsIrKind.Control)
            {
                var text = (line.Name ?? string.Empty).TrimStart();
                var end = 0;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                var command = end == 0 ? text : text.Substring(0, end);
                diagnostics.Add(new NlsParseDiagnostic(
                    "nls-convert-dialogue-command-opaque",
                    NlsSeverity.Info,
                    "control command '" + command +
                    "' is preserved verbatim but its effect is not interpreted: this repository has no formal dialogue control specification",
                    line.Span));
                return;
            }

            var reported = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c == '\\' && i + 1 < raw.Length)
                {
                    var code = raw.Substring(i, 2);
                    if (reported.Add(code))
                    {
                        diagnostics.Add(new NlsParseDiagnostic(
                            "nls-convert-dialogue-control-opaque",
                            NlsSeverity.Info,
                            "inline control '" + code +
                            "' is preserved verbatim but not interpreted (backslash F/E semantics are undefined in this repository)",
                            line.Span));
                    }

                    i++;
                }
                else if (c == '%')
                {
                    if (reported.Add("%"))
                    {
                        diagnostics.Add(new NlsParseDiagnostic(
                            "nls-convert-dialogue-template-opaque",
                            NlsSeverity.Info,
                            "the '%' template marker is preserved verbatim but not interpreted; no formal dialogue specification exists",
                            line.Span));
                    }
                }
                else if (c == '&')
                {
                    if (reported.Add("&"))
                    {
                        diagnostics.Add(new NlsParseDiagnostic(
                            "nls-convert-dialogue-separator-opaque",
                            NlsSeverity.Info,
                            "the '&' separator is preserved verbatim but not interpreted; no formal dialogue specification exists",
                            line.Span));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Structural IR comparison used by the round-trip tests (Task132). Spans, source languages and
    /// the syntaxKind attribute are ignored; operators that mean the same thing in both bounded
    /// languages are normalised, and both else-if encodings (gml's nested else/if and lua's elseif)
    /// are flattened into one canonical shape.
    /// </summary>
    internal static class NlsIrShape
    {
        public static IReadOnlyList<string> Describe(NlsIrDocument? document)
        {
            var lines = new List<string>();
            if (document != null)
            {
                foreach (var unit in document.Units)
                {
                    var builder = new StringBuilder();
                    Append(builder, unit);
                    lines.Add(builder.ToString());
                }
            }

            return lines;
        }

        public static string DescribeText(NlsIrDocument? document)
        {
            return string.Join("\n", Describe(document));
        }

        public static bool Equivalent(NlsIrDocument? left, NlsIrDocument? right)
        {
            var leftLines = Describe(left);
            var rightLines = Describe(right);
            if (leftLines.Count != rightLines.Count)
            {
                return false;
            }

            for (var i = 0; i < leftLines.Count; i++)
            {
                if (!string.Equals(leftLines[i], rightLines[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static void Append(StringBuilder builder, NlsIrUnit unit)
        {
            switch (unit.Kind)
            {
                case NlsIrKind.Root:
                    AppendList(builder, "Root", unit.Children);
                    break;
                case NlsIrKind.Block:
                    AppendList(builder, "Block", unit.Children);
                    break;
                case NlsIrKind.Parameters:
                    AppendList(builder, "Parameters", unit.Children);
                    break;
                case NlsIrKind.Function:
                    builder.Append("Function(").Append(Quote(unit.Name)).Append(',');
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Parameter:
                    builder.Append("Parameter(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.Variable:
                    builder.Append("Variable(").Append(Quote(unit.Name));
                    if (unit.Children.Count > 0)
                    {
                        builder.Append(',');
                        AppendChildren(builder, unit.Children);
                    }

                    builder.Append(')');
                    break;
                case NlsIrKind.Assignment:
                    builder.Append("Assignment(");
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.If:
                    AppendIf(builder, unit);
                    break;
                case NlsIrKind.ElseIf:
                    builder.Append("ElseIf(");
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Else:
                    builder.Append("Else(");
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Return:
                    builder.Append("Return(");
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Expression:
                    builder.Append("Expression(");
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Call:
                    builder.Append("Call(").Append(Quote(unit.Name));
                    if (unit.Children.Count > 0)
                    {
                        builder.Append(',');
                        AppendChildren(builder, unit.Children);
                    }

                    builder.Append(')');
                    break;
                case NlsIrKind.Member:
                    builder.Append("Member(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.Identifier:
                    builder.Append("Identifier(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.String:
                    builder.Append("String(").Append(Quote(unit.Value ?? unit.Name)).Append(')');
                    break;
                case NlsIrKind.Number:
                    builder.Append("Number(").Append(Quote(unit.Name ?? unit.Value)).Append(')');
                    break;
                case NlsIrKind.Boolean:
                    builder.Append("Boolean(").Append(Quote(NormaliseBoolean(unit.Value ?? unit.Name))).Append(')');
                    break;
                case NlsIrKind.Nil:
                    builder.Append("Nil()");
                    break;
                case NlsIrKind.Binary:
                    builder.Append("Binary(").Append(Quote(NormaliseOperator(unit.Name))).Append(',');
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Unary:
                    builder.Append("Unary(").Append(Quote(NormaliseOperator(unit.Name))).Append(',');
                    AppendChildren(builder, unit.Children);
                    builder.Append(')');
                    break;
                case NlsIrKind.Comment:
                    builder.Append("Comment(").Append(Quote(NlsConversionText.CommentPayload(unit.Name))).Append(')');
                    break;
                case NlsIrKind.Command:
                    builder.Append("Command(").Append(Quote(unit.Name)).Append(',').Append(Quote(unit.Value)).Append(')');
                    break;
                case NlsIrKind.Text:
                    builder.Append("Text(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.Speaker:
                    builder.Append("Speaker(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.Option:
                    builder.Append("Option(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.Control:
                    builder.Append("Control(").Append(Quote(unit.Name)).Append(')');
                    break;
                case NlsIrKind.Blank:
                    builder.Append("Blank()");
                    break;
                default:
                    builder.Append("Unknown(").Append(Quote(NlsIrKinds.ToId(unit.Kind))).Append(')');
                    break;
            }
        }

        private static void AppendIf(StringBuilder builder, NlsIrUnit unit)
        {
            builder.Append("If(");
            if (unit.Children.Count < 2)
            {
                builder.Append("Malformed(");
                AppendChildren(builder, unit.Children);
                builder.Append(')');
                builder.Append(')');
                return;
            }

            Append(builder, unit.Children[0]);
            builder.Append(',');
            Append(builder, unit.Children[1]);
            AppendElseChain(builder, unit, 2);
            builder.Append(')');
        }

        private static void AppendElseChain(StringBuilder builder, NlsIrUnit ifUnit, int start)
        {
            for (var i = start; i < ifUnit.Children.Count; i++)
            {
                var clause = ifUnit.Children[i];
                if (clause.Kind == NlsIrKind.ElseIf)
                {
                    builder.Append(",ElseIf(");
                    AppendChildren(builder, clause.Children);
                    builder.Append(')');
                    continue;
                }

                if (clause.Kind == NlsIrKind.Else && clause.Children.Count == 1)
                {
                    var body = clause.Children[0];
                    if (body.Kind == NlsIrKind.If)
                    {
                        builder.Append(",ElseIf(");
                        if (body.Children.Count >= 2)
                        {
                            Append(builder, body.Children[0]);
                            builder.Append(',');
                            Append(builder, body.Children[1]);
                        }
                        else
                        {
                            AppendChildren(builder, body.Children);
                        }

                        builder.Append(')');
                        AppendElseChain(builder, body, 2);
                    }
                    else
                    {
                        builder.Append(",Else(");
                        Append(builder, body);
                        builder.Append(')');
                    }

                    continue;
                }

                builder.Append(",Malformed(");
                Append(builder, clause);
                builder.Append(')');
            }
        }

        private static void AppendList(StringBuilder builder, string name, List<NlsIrUnit> children)
        {
            builder.Append(name).Append('(');
            AppendChildren(builder, children);
            builder.Append(')');
        }

        private static void AppendChildren(StringBuilder builder, List<NlsIrUnit> children)
        {
            for (var i = 0; i < children.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                Append(builder, children[i]);
            }
        }

        private static string Quote(string? value)
        {
            var builder = new StringBuilder();
            builder.Append('"');
            if (value != null)
            {
                foreach (var c in value)
                {
                    switch (c)
                    {
                        case '\\':
                            builder.Append("\\\\");
                            break;
                        case '"':
                            builder.Append("\\\"");
                            break;
                        case '\n':
                            builder.Append("\\n");
                            break;
                        case '\r':
                            builder.Append("\\r");
                            break;
                        case '\t':
                            builder.Append("\\t");
                            break;
                        default:
                            builder.Append(c);
                            break;
                    }
                }
            }

            builder.Append('"');
            return builder.ToString();
        }

        private static string NormaliseBoolean(string? value)
        {
            return value == null ? string.Empty : value.Trim().ToLowerInvariant();
        }

        private static string NormaliseOperator(string? value)
        {
            switch (value)
            {
                case "&&":
                case "and":
                    return "and";
                case "||":
                case "or":
                    return "or";
                case "!":
                case "not":
                    return "not";
                case "!=":
                case "~=":
                    return "!=";
                case null:
                    return string.Empty;
                default:
                    return value;
            }
        }
    }
}
