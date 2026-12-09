using System;
using System.Collections.Generic;
using System.Text;

namespace Neutraled.Builder
{
    internal sealed class NlsConversionAbortException : Exception
    {
        public NlsConversionAbortException(NlsParseDiagnostic diagnostic)
            : base((diagnostic ?? throw new ArgumentNullException(nameof(diagnostic))).Message)
        {
            Diagnostic = diagnostic;
        }

        public NlsParseDiagnostic Diagnostic { get; }
    }

    /// <summary>Lexical helpers shared by the code writer and the structural comparator.</summary>
    internal static class NlsConversionText
    {
        public static bool IsIdentifier(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            if (!(value[0] == '_' || char.IsLetter(value[0])))
            {
                return false;
            }

            for (var i = 1; i < value.Length; i++)
            {
                if (!(value[i] == '_' || char.IsLetterOrDigit(value[i])))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsMemberChain(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            foreach (var part in value.Split('.'))
            {
                if (!IsIdentifier(part))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Matches exactly the numeric literal grammar of the bounded frontends.</summary>
        public static bool IsNumber(string? raw, bool allowExponent)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }

            var i = 0;
            var digits = 0;
            while (i < raw.Length && raw[i] >= '0' && raw[i] <= '9')
            {
                i++;
                digits++;
            }

            if (digits == 0)
            {
                return false;
            }

            if (i < raw.Length && raw[i] == '.')
            {
                i++;
                var fraction = 0;
                while (i < raw.Length && raw[i] >= '0' && raw[i] <= '9')
                {
                    i++;
                    fraction++;
                }

                if (fraction == 0)
                {
                    return false;
                }
            }

            if (i < raw.Length && (raw[i] == 'e' || raw[i] == 'E'))
            {
                if (!allowExponent)
                {
                    return false;
                }

                i++;
                if (i < raw.Length && (raw[i] == '+' || raw[i] == '-'))
                {
                    i++;
                }

                var exponent = 0;
                while (i < raw.Length && raw[i] >= '0' && raw[i] <= '9')
                {
                    i++;
                    exponent++;
                }

                if (exponent == 0)
                {
                    return false;
                }
            }

            return i == raw.Length;
        }

        /// <summary>Escapes the decoded string value for the shared gml/lua double-quoted grammar.</summary>
        public static string EscapeString(string? value)
        {
            var builder = new StringBuilder();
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
                        case '\0':
                            builder.Append("\\0");
                            break;
                        default:
                            builder.Append(c);
                            break;
                    }
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// Extracts the payload of a raw comment token: // and -- prefixes, block comments and
        /// lua long comments with any equals level. Unrecognised text is returned unchanged so the
        /// payload is never silently dropped.
        /// </summary>
        public static string CommentPayload(string? text)
        {
            if (text == null)
            {
                return string.Empty;
            }

            if (text.StartsWith("//", StringComparison.Ordinal))
            {
                return text.Substring(2);
            }

            if (text.Length >= 4 && text.StartsWith("/*", StringComparison.Ordinal) && text.EndsWith("*/", StringComparison.Ordinal))
            {
                return text.Substring(2, text.Length - 4);
            }

            if (text.StartsWith("--", StringComparison.Ordinal))
            {
                var i = 2;
                if (i < text.Length && text[i] == '[')
                {
                    var equals = 0;
                    i++;
                    while (i < text.Length && text[i] == '=')
                    {
                        equals++;
                        i++;
                    }

                    if (i < text.Length && text[i] == '[')
                    {
                        var opener = 4 + equals;
                        var closer = "]" + new string('=', equals) + "]";
                        if (text.Length >= opener + closer.Length && text.EndsWith(closer, StringComparison.Ordinal))
                        {
                            return text.Substring(opener, text.Length - opener - closer.Length);
                        }
                    }
                }

                return text.Substring(2);
            }

            return text;
        }
    }

    /// <summary>
    /// Task132 bounded code transpiler. It writes exactly the shared subset of the gml and lua
    /// frontends; every unsupported unit aborts the conversion with a specific diagnostic instead
    /// of being dropped. The caller re-parses the generated text and only then reports success.
    /// </summary>
    internal static class NlsCodeTranspiler
    {
        public static bool TryTranspile(
            NlsIrDocument document,
            NlsConversionTarget target,
            List<NlsParseDiagnostic> diagnostics,
            out string output)
        {
            output = string.Empty;
            if (target != NlsConversionTarget.Gml && target != NlsConversionTarget.Lua)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-unsupported-pair",
                    "code transpilation only targets gml or lua, but the request targets '" +
                    NlsConversionTargets.ToId(target) + "'",
                    NlsSpan.AtStart));
                return false;
            }

            if (document.Units.Count != 1 || document.Units[0].Kind != NlsIrKind.Root)
            {
                diagnostics.Add(NlsDiagnostics.Error(
                    "nls-convert-unsupported-unit",
                    "code transpilation needs exactly one IR root unit, but the document has " +
                    document.Units.Count.ToString() + " top-level unit(s)",
                    NlsSpan.AtStart));
                return false;
            }

            var writer = new NlsCodeWriter(document.Language, target, diagnostics);
            try
            {
                writer.WriteRoot(document.Units[0]);
            }
            catch (NlsConversionAbortException abort)
            {
                diagnostics.Add(abort.Diagnostic);
                return false;
            }

            output = writer.ToString();
            return true;
        }
    }

    internal sealed class NlsCodeWriter
    {
        private readonly NlsLanguage source;
        private readonly NlsConversionTarget target;
        private readonly List<NlsParseDiagnostic> diagnostics;
        private readonly StringBuilder builder = new StringBuilder();

        public NlsCodeWriter(NlsLanguage source, NlsConversionTarget target, List<NlsParseDiagnostic> diagnostics)
        {
            this.source = source;
            this.target = target;
            this.diagnostics = diagnostics;
        }

        public override string ToString()
        {
            return builder.ToString();
        }

        public void WriteRoot(NlsIrUnit root)
        {
            if (root == null || root.Kind != NlsIrKind.Root)
            {
                Abort("nls-convert-unsupported-unit", "the writer needs an IR root unit", NlsSpan.AtStart);
            }

            foreach (var child in root.Children)
            {
                WriteStatement(child, 0);
            }
        }

        private void WriteStatement(NlsIrUnit unit, int indent)
        {
            switch (unit.Kind)
            {
                case NlsIrKind.Comment:
                    WriteComment(unit, indent);
                    return;
                case NlsIrKind.Variable:
                    WriteVariable(unit, indent);
                    return;
                case NlsIrKind.Assignment:
                    WriteAssignment(unit, indent);
                    return;
                case NlsIrKind.If:
                    WriteIf(unit, indent);
                    return;
                case NlsIrKind.Return:
                    WriteReturn(unit, indent);
                    return;
                case NlsIrKind.Expression:
                    WriteExpressionStatement(unit, indent);
                    return;
                case NlsIrKind.Function:
                    WriteFunction(unit, indent);
                    return;
                case NlsIrKind.Block:
                    if (target != NlsConversionTarget.Gml)
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "a bare block statement has no representation in the bounded lua subset; the conversion refuses to flatten it silently",
                            unit.Span);
                    }

                    AppendLine(indent, "{");
                    WriteBlockBody(unit, indent + 1);
                    AppendLine(indent, "}");
                    return;
                default:
                    Abort(
                        "nls-convert-unsupported-unit",
                        "unit kind '" + NlsIrKinds.ToId(unit.Kind) + "' is outside the bounded " +
                        NlsLanguages.ToId(source) + " -> " + NlsConversionTargets.ToId(target) +
                        " code subset and cannot be written",
                        unit.Span);
                    return;
            }
        }

        private void WriteFunction(NlsIrUnit unit, int indent)
        {
            var name = unit.Name;
            if (!NlsConversionText.IsIdentifier(name))
            {
                Abort("nls-convert-unsupported-unit", "the function unit has no valid identifier name", unit.Span);
            }

            if (unit.Children.Count != 2
                || unit.Children[0].Kind != NlsIrKind.Parameters
                || unit.Children[1].Kind != NlsIrKind.Block)
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "a function unit must carry exactly a parameters unit and a block",
                    unit.Span);
            }

            var arguments = new List<string>();
            foreach (var parameter in unit.Children[0].Children)
            {
                if (parameter.Kind != NlsIrKind.Parameter)
                {
                    Abort(
                        "nls-convert-unsupported-unit",
                        "a parameters unit contains a non-parameter unit '" + NlsIrKinds.ToId(parameter.Kind) + "'",
                        parameter.Span);
                }

                if (parameter.Name == "...")
                {
                    if (target != NlsConversionTarget.Lua)
                    {
                        Abort(
                            "nls-convert-unrepresentable-parameter",
                            "the variadic parameter '...' has no representation in the bounded gml subset",
                            parameter.Span);
                    }

                    arguments.Add("...");
                    continue;
                }

                if (!NlsConversionText.IsIdentifier(parameter.Name))
                {
                    Abort(
                        "nls-convert-unsupported-unit",
                        "parameter '" + (parameter.Name ?? string.Empty) + "' is not a valid identifier in the target subset",
                        parameter.Span);
                }

                arguments.Add(parameter.Name!);
            }

            var opening = "function " + name + "(" + string.Join(", ", arguments) + ")";
            if (target == NlsConversionTarget.Gml)
            {
                AppendLine(indent, opening + " {");
                WriteBlockBody(unit.Children[1], indent + 1);
                AppendLine(indent, "}");
            }
            else
            {
                AppendLine(indent, opening);
                WriteBlockBody(unit.Children[1], indent + 1);
                AppendLine(indent, "end");
            }
        }

        private void WriteVariable(NlsIrUnit unit, int indent)
        {
            if (!NlsConversionText.IsIdentifier(unit.Name))
            {
                Abort("nls-convert-unsupported-unit", "the variable unit has no valid identifier name", unit.Span);
            }

            if (unit.Children.Count > 1)
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "a variable unit carries at most one initialiser, but this one has " + unit.Children.Count.ToString(),
                    unit.Span);
            }

            var keyword = target == NlsConversionTarget.Gml ? "var " : "local ";
            if (unit.Children.Count == 0)
            {
                AppendLine(indent, keyword + unit.Name + (target == NlsConversionTarget.Gml ? ";" : string.Empty));
                return;
            }

            var value = WriteExpression(unit.Children[0]);
            AppendLine(
                indent,
                keyword + unit.Name + " = " + value + (target == NlsConversionTarget.Gml ? ";" : string.Empty));
        }

        private void WriteAssignment(NlsIrUnit unit, int indent)
        {
            if (unit.Children.Count != 2)
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "an assignment unit must carry exactly a target and a value, but this one has " +
                    unit.Children.Count.ToString(),
                    unit.Span);
            }

            var targetText = WriteLvalue(unit.Children[0]);
            var valueText = WriteExpression(unit.Children[1]);
            AppendLine(
                indent,
                targetText + " = " + valueText + (target == NlsConversionTarget.Gml ? ";" : string.Empty));
        }

        private string WriteLvalue(NlsIrUnit unit)
        {
            switch (unit.Kind)
            {
                case NlsIrKind.Identifier:
                    if (!NlsConversionText.IsIdentifier(unit.Name))
                    {
                        Abort("nls-convert-unsupported-unit", "the assignment target is not a valid identifier", unit.Span);
                    }

                    return unit.Name!;
                case NlsIrKind.Member:
                    if (!NlsConversionText.IsMemberChain(unit.Name))
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "the assignment target member chain '" + (unit.Name ?? string.Empty) + "' is not a valid member chain",
                            unit.Span);
                    }

                    return unit.Name!;
                default:
                    Abort(
                        "nls-convert-unsupported-unit",
                        "assignment target kind '" + NlsIrKinds.ToId(unit.Kind) + "' is outside the bounded subset",
                        unit.Span);
                    return string.Empty;
            }
        }

        private void WriteIf(NlsIrUnit unit, int indent)
        {
            var conditions = new List<NlsIrUnit>();
            var blocks = new List<NlsIrUnit>();
            NlsIrUnit? elseBlock = null;
            CollectIf(unit, conditions, blocks, ref elseBlock);

            for (var i = 0; i < conditions.Count; i++)
            {
                var condition = WriteExpression(conditions[i]);
                if (target == NlsConversionTarget.Gml)
                {
                    var head = i == 0 ? "if (" : "} else if (";
                    AppendLine(indent, head + condition + ") {");
                }
                else
                {
                    var head = i == 0 ? "if " : "elseif ";
                    AppendLine(indent, head + condition + " then");
                }

                WriteBlockBody(blocks[i], indent + 1);
            }

            if (elseBlock != null)
            {
                if (target == NlsConversionTarget.Gml)
                {
                    AppendLine(indent, "} else {");
                }
                else
                {
                    AppendLine(indent, "else");
                }

                WriteBlockBody(elseBlock, indent + 1);
            }

            AppendLine(indent, target == NlsConversionTarget.Gml ? "}" : "end");
        }

        private void CollectIf(
            NlsIrUnit unit,
            List<NlsIrUnit> conditions,
            List<NlsIrUnit> blocks,
            ref NlsIrUnit? elseBlock)
        {
            if (unit.Children.Count < 2 || unit.Children[1].Kind != NlsIrKind.Block)
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "an if unit must start with a condition and a then-block",
                    unit.Span);
            }

            conditions.Add(unit.Children[0]);
            blocks.Add(unit.Children[1]);
            for (var i = 2; i < unit.Children.Count; i++)
            {
                var clause = unit.Children[i];
                if (clause.Kind == NlsIrKind.ElseIf)
                {
                    if (clause.Children.Count != 2 || clause.Children[1].Kind != NlsIrKind.Block)
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "an else-if clause must carry a condition and a block",
                            clause.Span);
                    }

                    conditions.Add(clause.Children[0]);
                    blocks.Add(clause.Children[1]);
                    continue;
                }

                if (clause.Kind == NlsIrKind.Else)
                {
                    if (clause.Children.Count != 1)
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "an else clause must carry exactly one body",
                            clause.Span);
                    }

                    var body = clause.Children[0];
                    if (body.Kind == NlsIrKind.If)
                    {
                        CollectIf(body, conditions, blocks, ref elseBlock);
                    }
                    else if (body.Kind == NlsIrKind.Block)
                    {
                        if (elseBlock != null)
                        {
                            Abort(
                                "nls-convert-unsupported-unit",
                                "an if chain carries more than one else block",
                                clause.Span);
                        }

                        elseBlock = body;
                    }
                    else
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "else clause body kind '" + NlsIrKinds.ToId(body.Kind) + "' is not a block or an if",
                            body.Span);
                    }

                    continue;
                }

                Abort(
                    "nls-convert-unsupported-unit",
                    "if clause kind '" + NlsIrKinds.ToId(clause.Kind) + "' is outside the bounded subset",
                    clause.Span);
            }
        }

        private void WriteReturn(NlsIrUnit unit, int indent)
        {
            if (unit.Children.Count > 1)
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "a return unit carries at most one expression, but this one has " + unit.Children.Count.ToString(),
                    unit.Span);
            }

            if (unit.Children.Count == 0)
            {
                AppendLine(indent, target == NlsConversionTarget.Gml ? "return;" : "return");
                return;
            }

            var value = WriteExpression(unit.Children[0]);
            AppendLine(indent, "return " + value + (target == NlsConversionTarget.Gml ? ";" : string.Empty));
        }

        private void WriteExpressionStatement(NlsIrUnit unit, int indent)
        {
            if (unit.Children.Count != 1)
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "an expression statement must carry exactly one expression",
                    unit.Span);
            }

            var value = WriteExpression(unit.Children[0]);
            AppendLine(indent, value + (target == NlsConversionTarget.Gml ? ";" : string.Empty));
        }

        private void WriteComment(NlsIrUnit unit, int indent)
        {
            var payload = NlsConversionText.CommentPayload(unit.Name);
            var multiline = payload.IndexOf('\n') >= 0 || payload.IndexOf('\r') >= 0;
            if (target == NlsConversionTarget.Gml)
            {
                if (multiline)
                {
                    if (payload.Contains("*/"))
                    {
                        Abort(
                            "nls-convert-comment-unrepresentable",
                            "the comment payload contains '*/' and cannot be embedded in a gml block comment",
                            unit.Span);
                    }

                    AppendLine(indent, "/*" + payload + "*/");
                }
                else
                {
                    AppendLine(indent, "//" + payload);
                }

                return;
            }

            if (multiline)
            {
                if (payload.Contains("]]"))
                {
                    Abort(
                        "nls-convert-comment-unrepresentable",
                        "the comment payload contains ']]' and cannot be embedded in a lua long comment",
                        unit.Span);
                }

                AppendLine(indent, "--[[" + payload + "]]");
            }
            else
            {
                AppendLine(indent, "--" + payload);
            }
        }

        private void WriteBlockBody(NlsIrUnit block, int indent)
        {
            if (block == null || block.Kind != NlsIrKind.Block)
            {
                Abort("nls-convert-unsupported-unit", "a block body unit is required", NlsSpan.AtStart);
            }

            foreach (var child in block.Children)
            {
                WriteStatement(child, indent);
            }
        }

        private string WriteExpression(NlsIrUnit unit)
        {
            switch (unit.Kind)
            {
                case NlsIrKind.Expression:
                    if (unit.Children.Count != 1)
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "an expression unit must carry exactly one child",
                            unit.Span);
                    }

                    return WriteExpression(unit.Children[0]);
                case NlsIrKind.Identifier:
                    if (!NlsConversionText.IsIdentifier(unit.Name))
                    {
                        Abort("nls-convert-unsupported-unit", "the identifier is not valid in the target subset", unit.Span);
                    }

                    return unit.Name!;
                case NlsIrKind.String:
                    if (unit.Value == null)
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "the string unit carries no decoded value, so it cannot be re-escaped without guessing",
                            unit.Span);
                    }

                    return "\"" + NlsConversionText.EscapeString(unit.Value) + "\"";
                case NlsIrKind.Number:
                    return WriteNumber(unit);
                case NlsIrKind.Boolean:
                    return WriteBoolean(unit);
                case NlsIrKind.Nil:
                    return target == NlsConversionTarget.Gml ? "undefined" : "nil";
                case NlsIrKind.Member:
                    if (!NlsConversionText.IsMemberChain(unit.Name))
                    {
                        Abort(
                            "nls-convert-unsupported-unit",
                            "the member chain '" + (unit.Name ?? string.Empty) + "' is not valid in the target subset",
                            unit.Span);
                    }

                    return unit.Name!;
                case NlsIrKind.Call:
                    return WriteCall(unit);
                case NlsIrKind.Binary:
                    return WriteBinary(unit);
                case NlsIrKind.Unary:
                    return WriteUnary(unit);
                default:
                    Abort(
                        "nls-convert-unsupported-expression",
                        "expression kind '" + NlsIrKinds.ToId(unit.Kind) + "' is outside the bounded shared expression subset",
                        unit.Span);
                    return string.Empty;
            }
        }

        private string WriteNumber(NlsIrUnit unit)
        {
            var raw = unit.Name ?? unit.Value;
            if (raw == null)
            {
                Abort("nls-convert-unsupported-unit", "the number unit carries no literal text", unit.Span);
            }

            var allowExponent = target == NlsConversionTarget.Gml;
            if (NlsConversionText.IsNumber(raw, allowExponent))
            {
                return raw!;
            }

            if (!allowExponent && (raw!.IndexOf('e') >= 0 || raw.IndexOf('E') >= 0))
            {
                Abort(
                    "nls-convert-unrepresentable-number",
                    "the numeric literal '" + raw + "' uses exponent notation, which the bounded lua frontend cannot lex",
                    unit.Span);
            }

            Abort(
                "nls-convert-unsupported-number",
                "the numeric literal '" + raw + "' is not in the numeric grammar of the target subset",
                unit.Span);
            return string.Empty;
        }

        private string WriteBoolean(NlsIrUnit unit)
        {
            var raw = unit.Value ?? unit.Name;
            if (raw == "true" || raw == "false")
            {
                return raw;
            }

            Abort(
                "nls-convert-unsupported-unit",
                "the boolean unit value '" + (raw ?? string.Empty) + "' is not true or false",
                unit.Span);
            return string.Empty;
        }

        private string WriteCall(NlsIrUnit unit)
        {
            if (!NlsConversionText.IsMemberChain(unit.Name))
            {
                Abort(
                    "nls-convert-unsupported-unit",
                    "the call target '" + (unit.Name ?? string.Empty) + "' is not a valid identifier chain",
                    unit.Span);
            }

            var arguments = new List<string>();
            foreach (var argument in unit.Children)
            {
                arguments.Add(WriteExpression(argument));
            }

            return unit.Name + "(" + string.Join(", ", arguments) + ")";
        }

        private string WriteBinary(NlsIrUnit unit)
        {
            if (unit.Children.Count != 2)
            {
                Abort(
                    "nls-convert-unsupported-expression",
                    "a binary expression must carry exactly two operands, but this one has " + unit.Children.Count.ToString(),
                    unit.Span);
            }

            var op = MapBinaryOperator(unit.Name, unit.Span);
            return "(" + WriteExpression(unit.Children[0]) + " " + op + " " + WriteExpression(unit.Children[1]) + ")";
        }

        private string WriteUnary(NlsIrUnit unit)
        {
            if (unit.Children.Count != 1)
            {
                Abort(
                    "nls-convert-unsupported-expression",
                    "a unary expression must carry exactly one operand, but this one has " + unit.Children.Count.ToString(),
                    unit.Span);
            }

            var op = MapUnaryOperator(unit.Name, unit.Span);
            var operand = WriteExpression(unit.Children[0]);
            if (op == "not")
            {
                return "(not " + operand + ")";
            }

            return "(" + op + operand + ")";
        }

        private string MapBinaryOperator(string? op, NlsSpan span)
        {
            switch (op)
            {
                case "&&":
                case "and":
                    return target == NlsConversionTarget.Lua ? "and" : "&&";
                case "||":
                case "or":
                    return target == NlsConversionTarget.Lua ? "or" : "||";
                case "!=":
                case "~=":
                    return target == NlsConversionTarget.Lua ? "~=" : "!=";
                case "==":
                case "<":
                case ">":
                case "<=":
                case ">=":
                case "+":
                case "-":
                case "*":
                case "/":
                case "%":
                    return op;
                case "..":
                case "^":
                    Abort(
                        "nls-convert-unrepresentable-binary",
                        "binary operator '" + op + "' is outside the bounded shared operator set",
                        span);
                    return string.Empty;
                default:
                    Abort(
                        "nls-convert-unrepresentable-binary",
                        "binary operator '" + (op ?? string.Empty) + "' is outside the bounded shared operator set",
                        span);
                    return string.Empty;
            }
        }

        private string MapUnaryOperator(string? op, NlsSpan span)
        {
            switch (op)
            {
                case "!":
                case "not":
                    return target == NlsConversionTarget.Lua ? "not" : "!";
                case "-":
                    return "-";
                case "+":
                    if (target == NlsConversionTarget.Lua)
                    {
                        Abort(
                            "nls-convert-unrepresentable-unary",
                            "unary '+' has no representation in the bounded lua subset",
                            span);
                    }

                    return "+";
                case "#":
                    if (target == NlsConversionTarget.Gml)
                    {
                        Abort(
                            "nls-convert-unrepresentable-unary",
                            "unary '#' has no representation in the bounded gml subset",
                            span);
                    }

                    return "#";
                default:
                    Abort(
                        "nls-convert-unrepresentable-unary",
                        "unary operator '" + (op ?? string.Empty) + "' is outside the bounded shared operator set",
                        span);
                    return string.Empty;
            }
        }

        private void AppendLine(int indent, string text)
        {
            if (indent > 0)
            {
                builder.Append(' ', indent * 2);
            }

            builder.Append(text);
            builder.Append('\n');
        }

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        private void Abort(string code, string message, NlsSpan span)
        {
            throw new NlsConversionAbortException(NlsDiagnostics.Error(code, message, span));
        }
    }
}
