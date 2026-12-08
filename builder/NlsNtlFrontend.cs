using System;
using System.Collections.Generic;

namespace Neutraled.Builder
{
    /// <summary>
    /// Bounded NTL frontend for the documented .ntlcmd console command format.
    /// </summary>
    /// <remarks>
    /// No formal NTL language specification exists in the repository. The only evidenced NTL
    /// text format is the console command script (.ntlcmd) described in docs/CONSOLE.md:226-244
    /// and docs/API_REFERENCE.md:1547-1560, and implemented in api/ntl_console_run.gml:5-60 and
    /// api/ntl_console_exec.gml:8-25. This frontend implements a bounded subset of that format:
    /// one command per line, '#'/'//' line comments, blank lines, first-token command name and
    /// the raw remainder as arguments. It is a Proposed candidate parser, not an approved NTL
    /// language definition. Key/value or 'section { }' candidate syntaxes are NOT implemented.
    /// </remarks>
    public sealed class NlsNtlFrontend : INlsFrontend
    {
        public NlsLanguage Language => NlsLanguage.Ntl;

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
                        "NTL frontend cannot parse source declared as '" + NlsLanguages.ToId(source.Language) + "'",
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

            var commands = 0;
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

                ParseLine(raw, lineNumber, offset, root, diagnostics, ref commands);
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
            List<NlsParseDiagnostic> diagnostics,
            ref int commands)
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
                        "nls-ntl-control-character",
                        "control character U+" + ((int)c).ToString("X4") + " is not allowed in .ntlcmd scripts",
                        new NlsSpan(lineNumber, i + 1, lineNumber, i + 2, lineOffset + i, 1)));
                }
            }

            if (raw.Length > NlsLimits.MaxNtlLineLength)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-ntl-line-too-long",
                    "line exceeds " + NlsLimits.MaxNtlLineLength.ToString() + " characters",
                    span));
                return;
            }

            if (trimmed.StartsWith("#", StringComparison.Ordinal) ||
                trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                root.Add(new NlsSyntaxNode(NlsSyntaxKind.Comment, span, trimmed));
                return;
            }

            var separator = -1;
            for (var i = 0; i < trimmed.Length; i++)
            {
                if (char.IsWhiteSpace(trimmed[i]))
                {
                    separator = i;
                    break;
                }
            }

            var name = separator < 0 ? trimmed : trimmed.Substring(0, separator);
            var arguments = separator < 0 ? string.Empty : trimmed.Substring(separator).Trim();
            commands++;
            if (commands == NlsLimits.MaxNtlCommands + 1)
            {
                diagnostics.Add(NlsDiagnostics.Warning(
                    "nls-ntl-command-limit",
                    "runtime executes at most " + NlsLimits.MaxNtlCommands.ToString() + " command lines; later commands are skipped",
                    span));
            }

            if (!IsValidCommandName(name))
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-ntl-invalid-command-name",
                    "'" + name + "' is not a valid .ntlcmd command name",
                    new NlsSpan(
                        lineNumber,
                        leading + 1,
                        lineNumber,
                        leading + 1 + name.Length,
                        lineOffset + leading,
                        name.Length)));
            }

            root.Add(new NlsSyntaxNode(NlsSyntaxKind.CommandStatement, span, name, arguments));
        }

        private static bool IsValidCommandName(string name)
        {
            if (name.Length == 0)
            {
                return false;
            }

            var first = name[0];
            if (!((first >= 'a' && first <= 'z') || (first >= 'A' && first <= 'Z') || first == '_'))
            {
                return false;
            }

            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                var valid =
                    (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '_' || c == ':' || c == '.' || c == '-';
                if (!valid)
                {
                    return false;
                }
            }

            return true;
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
