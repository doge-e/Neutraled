using System;
using System.Collections.Generic;

namespace Neutraled.Builder
{
    /// <summary>
    /// Bounded Deltarune dialogue frontend.
    /// </summary>
    /// <remarks>
    /// No formal dialogue script language specification exists in the repository. The bounded
    /// subset follows the evidenced vanilla dialogue conventions: plain text lines, '* ' speaker
    /// lines (docs/AGENT_PROTOCOL.md:120, docs/MER_TRANSLATION.md:61-75), '[ ... ]' option or
    /// command lines (docs/AGENT_PROTOCOL.md:120 choice arrays), '/' control lines,
    /// '\F'/'\E'/'\M'/'\c' inline control codes preserved verbatim in line values
    /// (docs/MER_TRANSLATION.md:61-75, mapedit/README.md:118-122,
    /// mapedit/src/ntl-mapedit/VanillaDialogueEditDialog.cs:24,96-98), '&'/'\'/' line separators
    /// kept inside text, and blank-line separation. It is a Proposed candidate parser, not an
    /// approved dialogue language definition.
    /// </remarks>
    public sealed class NlsDialogueFrontend : INlsFrontend
    {
        public NlsLanguage Language => NlsLanguage.Dialogue;

        public NlsFrontendResult Parse(NlsSourceText source)
        {
            if (source == null)
            {
                return NlsFrontendResult.Failure(
                    Language,
                    NlsDiagnostics.Error("nls-frontend-null-source", "cannot parse a null NlsSourceText", NlsSpan.AtStart));
            }

            if (source.Language != Language)
            {
                return NlsFrontendResult.Failure(
                    Language,
                    NlsDiagnostics.Error(
                        "nls-frontend-language-mismatch",
                        "Dialogue frontend cannot parse source declared as '" + NlsLanguages.ToId(source.Language) + "'",
                        NlsSpan.AtStart));
            }

            var diagnostics = new List<NlsParseDiagnostic>();
            var text = source.Text;
            var end = new NlsTextScanner(text);
            while (!end.Eof)
            {
                end.Advance();
            }

            var root = new NlsSyntaxNode(
                NlsSyntaxKind.Root,
                new NlsSpan(1, 1, end.Line, end.Column, 0, text.Length));
            if (text.Length == 0)
            {
                return NlsFrontendResult.Success(Language, root);
            }

            var lineNumber = 1;
            var offset = 0;
            while (true)
            {
                var newline = text.IndexOf('\n', offset);
                if (newline < 0 && offset == text.Length)
                {
                    break;
                }

                var lineEnd = newline < 0 ? text.Length : newline;
                var raw = text.Substring(offset, lineEnd - offset);
                if (raw.EndsWith("\r", StringComparison.Ordinal))
                {
                    raw = raw.Substring(0, raw.Length - 1);
                }

                ParseLine(raw, lineNumber, offset, root, diagnostics);
                if (newline < 0)
                {
                    break;
                }

                offset = newline + 1;
                lineNumber++;
            }

            if (HasErrors(diagnostics))
            {
                return NlsFrontendResult.Failure(Language, root, diagnostics);
            }

            return NlsFrontendResult.Success(Language, root, diagnostics);
        }

        private static void ParseLine(
            string raw,
            int lineNumber,
            int lineOffset,
            NlsSyntaxNode root,
            List<NlsParseDiagnostic> diagnostics)
        {
            var leading = 0;
            while (leading < raw.Length && (raw[leading] == ' ' || raw[leading] == '\t'))
            {
                leading++;
            }

            var trimmed = raw.Substring(leading);
            if (trimmed.Length == 0)
            {
                root.Add(new NlsSyntaxNode(
                    NlsSyntaxKind.BlankLine,
                    new NlsSpan(lineNumber, 1, lineNumber, raw.Length + 1, lineOffset, raw.Length)));
                return;
            }

            var span = new NlsSpan(
                lineNumber,
                leading + 1,
                lineNumber,
                leading + 1 + trimmed.Length,
                lineOffset + leading,
                trimmed.Length);

            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c < 0x20 && c != '\t')
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-dialogue-control-character",
                        "control character U+" + ((int)c).ToString("X4") + " is not allowed in dialogue text",
                        new NlsSpan(lineNumber, i + 1, lineNumber, i + 2, lineOffset + i, 1)));
                }
            }

            if (raw.Length > NlsLimits.MaxDialogueLineLength)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-dialogue-line-too-long",
                    "line exceeds " + NlsLimits.MaxDialogueLineLength.ToString() + " characters",
                    span));
                return;
            }

            if (trimmed[0] == '*')
            {
                var payload = trimmed.Length > 1 ? trimmed.Substring(1).TrimStart() : string.Empty;
                root.Add(new NlsSyntaxNode(NlsSyntaxKind.SpeakerLine, span, trimmed, payload));
                return;
            }

            if (trimmed[0] == '[')
            {
                if (trimmed.Length < 2 || trimmed[trimmed.Length - 1] != ']')
                {
                    diagnostics.Add(NlsDiagnostics.Error(
                        "nls-dialogue-unterminated-bracket",
                        "bracketed option/command line must end with ']'",
                        span));
                    return;
                }

                var payload = trimmed.Substring(1, trimmed.Length - 2);
                root.Add(new NlsSyntaxNode(NlsSyntaxKind.OptionLine, span, trimmed, payload));
                return;
            }

            if (trimmed[0] == '/')
            {
                var payload = trimmed.Length > 1 ? trimmed.Substring(1).Trim() : string.Empty;
                root.Add(new NlsSyntaxNode(NlsSyntaxKind.ControlLine, span, trimmed, payload));
                return;
            }

            root.Add(new NlsSyntaxNode(NlsSyntaxKind.TextLine, span, trimmed, trimmed));
        }

        private static bool HasErrors(List<NlsParseDiagnostic> diagnostics)
        {
            foreach (var diagnostic in diagnostics)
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
