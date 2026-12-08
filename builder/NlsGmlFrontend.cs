using System;
using System.Collections.Generic;
using System.Text;

namespace Neutraled.Builder
{
    /// <summary>
    /// Bounded GML frontend: functions, var declarations, assignments, if/else, return,
    /// calls, member access, string/number literals, comments. This is NOT a full GML
    /// parser; unsupported constructs are rejected with explicit diagnostics.
    /// </summary>
    public sealed class NlsGmlFrontend : INlsFrontend
    {
        public NlsLanguage Language => NlsLanguage.Gml;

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
                        "GML frontend cannot parse source declared as '" + NlsLanguages.ToId(source.Language) + "'",
                        NlsSpan.AtStart));
            }

            var lex = NlsGmlLexer.Lex(source);
            if (lex.HasErrors)
            {
                return NlsFrontendResult.Failure(Language, null, lex.Diagnostics);
            }

            return new NlsGmlParser(lex.Tokens, lex.Comments).Parse();
        }
    }

    internal static class NlsGmlLexer
    {
        private static readonly string[] TwoCharacterOperators = { "==", "!=", "<=", ">=", "&&", "||" };

        private const string SingleCharacterPunctuation = "(){}[],;.+-*/%=<>!";

        public static NlsLexResult Lex(NlsSourceText source)
        {
            var result = new NlsLexResult();
            var scanner = new NlsTextScanner(source.Text);
            while (!scanner.Eof)
            {
                var c = scanner.Peek();
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    scanner.Advance();
                    continue;
                }

                var line = scanner.Line;
                var column = scanner.Column;
                var offset = scanner.Offset;

                if (c == '/' && scanner.Peek(1) == '/')
                {
                    scanner.Advance();
                    scanner.Advance();
                    while (!scanner.Eof && scanner.Peek() != '\n')
                    {
                        scanner.Advance();
                    }

                    result.Comments.Add(new NlsComment
                    {
                        Span = scanner.Span(line, column, offset),
                        Text = source.Text.Substring(offset, scanner.Offset - offset),
                    });
                    continue;
                }

                if (c == '/' && scanner.Peek(1) == '*')
                {
                    scanner.Advance();
                    scanner.Advance();
                    var closed = false;
                    while (!scanner.Eof)
                    {
                        if (scanner.Peek() == '*' && scanner.Peek(1) == '/')
                        {
                            scanner.Advance();
                            scanner.Advance();
                            closed = true;
                            break;
                        }

                        scanner.Advance();
                    }

                    if (!closed)
                    {
                        result.Diagnostics.Add(NlsDiagnostics.Error(
                            "nls-gml-unterminated-comment",
                            "block comment '/*' is not closed before end of file",
                            scanner.Span(line, column, offset)));
                        return result;
                    }

                    result.Comments.Add(new NlsComment
                    {
                        Span = scanner.Span(line, column, offset),
                        Text = source.Text.Substring(offset, scanner.Offset - offset),
                    });
                    continue;
                }

                if (c == '"')
                {
                    scanner.Advance();
                    var value = new StringBuilder();
                    var closed = false;
                    while (!scanner.Eof)
                    {
                        var next = scanner.Peek();
                        if (next == '\n' || next == '\r')
                        {
                            break;
                        }

                        if (next == '"')
                        {
                            scanner.Advance();
                            closed = true;
                            break;
                        }

                        if (next == '\\')
                        {
                            scanner.Advance();
                            if (scanner.Eof)
                            {
                                break;
                            }

                            var escape = scanner.Peek();
                            if (escape == '\n' || escape == '\r')
                            {
                                break;
                            }

                            scanner.Advance();
                            switch (escape)
                            {
                                case 'n': value.Append('\n'); break;
                                case 'r': value.Append('\r'); break;
                                case 't': value.Append('\t'); break;
                                case '0': value.Append('\0'); break;
                                case '"': value.Append('"'); break;
                                case '\\': value.Append('\\'); break;
                                default: value.Append(escape); break;
                            }

                            continue;
                        }

                        value.Append(next);
                        scanner.Advance();
                    }

                    if (!closed)
                    {
                        result.Diagnostics.Add(NlsDiagnostics.Error(
                            "nls-gml-unterminated-string",
                            "string literal is not closed before the end of the line/file",
                            scanner.Span(line, column, offset)));
                        return result;
                    }

                    result.Tokens.Add(new NlsToken(
                        NlsTokenKind.String,
                        source.Text.Substring(offset, scanner.Offset - offset),
                        value.ToString(),
                        line,
                        column,
                        offset,
                        scanner.Line,
                        scanner.Column,
                        scanner.Offset));
                    continue;
                }

                if (char.IsDigit(c))
                {
                    while (!scanner.Eof && char.IsDigit(scanner.Peek()))
                    {
                        scanner.Advance();
                    }

                    if (scanner.Peek() == '.' && char.IsDigit(scanner.Peek(1)))
                    {
                        scanner.Advance();
                        while (!scanner.Eof && char.IsDigit(scanner.Peek()))
                        {
                            scanner.Advance();
                        }
                    }

                    if (scanner.Peek() == 'e' || scanner.Peek() == 'E')
                    {
                        var lookahead = 1;
                        var sign = scanner.Peek(1);
                        if (sign == '+' || sign == '-')
                        {
                            lookahead = 2;
                        }

                        if (char.IsDigit(scanner.Peek(lookahead)))
                        {
                            for (var i = 0; i < lookahead; i++)
                            {
                                scanner.Advance();
                            }

                            while (!scanner.Eof && char.IsDigit(scanner.Peek()))
                            {
                                scanner.Advance();
                            }
                        }
                    }

                    var raw = source.Text.Substring(offset, scanner.Offset - offset);
                    result.Tokens.Add(new NlsToken(
                        NlsTokenKind.Number,
                        raw,
                        raw,
                        line,
                        column,
                        offset,
                        scanner.Line,
                        scanner.Column,
                        scanner.Offset));
                    continue;
                }

                if (IsIdentifierStart(c))
                {
                    scanner.Advance();
                    while (!scanner.Eof && IsIdentifierPart(scanner.Peek()))
                    {
                        scanner.Advance();
                    }

                    var text = source.Text.Substring(offset, scanner.Offset - offset);
                    result.Tokens.Add(new NlsToken(
                        NlsTokenKind.Identifier,
                        text,
                        text,
                        line,
                        column,
                        offset,
                        scanner.Line,
                        scanner.Column,
                        scanner.Offset));
                    continue;
                }

                var matched = false;
                foreach (var op in TwoCharacterOperators)
                {
                    if (scanner.Peek() == op[0] && scanner.Peek(1) == op[1])
                    {
                        scanner.Advance();
                        scanner.Advance();
                        result.Tokens.Add(new NlsToken(
                            NlsTokenKind.Punctuation,
                            op,
                            null,
                            line,
                            column,
                            offset,
                            scanner.Line,
                            scanner.Column,
                            scanner.Offset));
                        matched = true;
                        break;
                    }
                }

                if (matched)
                {
                    continue;
                }

                if (SingleCharacterPunctuation.IndexOf(c) >= 0)
                {
                    scanner.Advance();
                    result.Tokens.Add(new NlsToken(
                        NlsTokenKind.Punctuation,
                        c.ToString(),
                        null,
                        line,
                        column,
                        offset,
                        scanner.Line,
                        scanner.Column,
                        scanner.Offset));
                    continue;
                }

                result.Diagnostics.Add(NlsDiagnostics.Error(
                    "nls-gml-illegal-character",
                    "unexpected character '" + NlsDiagnostics.Printable(c) + "'",
                    new NlsSpan(line, column, line, column + 1, offset, 1)));
                return result;
            }

            result.Tokens.Add(new NlsToken(
                NlsTokenKind.EndOfFile,
                string.Empty,
                null,
                scanner.Line,
                scanner.Column,
                scanner.Offset,
                scanner.Line,
                scanner.Column,
                scanner.Offset));
            return result;
        }

        private static bool IsIdentifierStart(char c)
        {
            return c == '_' || char.IsLetter(c);
        }

        private static bool IsIdentifierPart(char c)
        {
            return c == '_' || char.IsLetterOrDigit(c);
        }
    }

    internal sealed class NlsGmlParser
    {
        private static readonly string[][] OperatorLevels =
        {
            new[] { "||" },
            new[] { "&&" },
            new[] { "==", "!=" },
            new[] { "<", ">", "<=", ">=" },
            new[] { "+", "-" },
            new[] { "*", "/", "%" },
        };

        private static readonly HashSet<string> UnsupportedStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "while", "for", "do", "repeat", "switch", "case", "default", "with",
            "break", "continue", "try", "catch", "throw", "enum", "new", "delete",
            "globalvar", "static", "exit", "macro",
        };

        private readonly List<NlsToken> _tokens;
        private readonly List<NlsComment> _comments;
        private readonly List<NlsParseDiagnostic> _diagnostics = new List<NlsParseDiagnostic>();
        private int _index;
        private int _depth;

        public NlsGmlParser(List<NlsToken> tokens, List<NlsComment> comments)
        {
            _tokens = tokens;
            _comments = comments;
        }

        private NlsToken Current => _index < _tokens.Count ? _tokens[_index] : _tokens[_tokens.Count - 1];

        private bool AtEnd => Current.Kind == NlsTokenKind.EndOfFile;

        public NlsFrontendResult Parse()
        {
            var statements = new List<NlsSyntaxNode>();
            try
            {
                while (!AtEnd)
                {
                    statements.Add(ParseStatement());
                }

                var eof = Current;
                var root = new NlsSyntaxNode(
                    NlsSyntaxKind.Root,
                    new NlsSpan(1, 1, eof.EndLine, eof.EndColumn, 0, eof.EndOffset));
                foreach (var child in MergeComments(statements))
                {
                    root.Add(child);
                }

                return NlsFrontendResult.Success(NlsLanguage.Gml, root);
            }
            catch (NlsParseAbortException)
            {
                return NlsFrontendResult.Failure(NlsLanguage.Gml, null, _diagnostics);
            }
        }

        private List<NlsSyntaxNode> MergeComments(List<NlsSyntaxNode> statements)
        {
            var nodes = new List<NlsSyntaxNode>(statements.Count + _comments.Count);
            nodes.AddRange(statements);
            foreach (var comment in _comments)
            {
                nodes.Add(new NlsSyntaxNode(NlsSyntaxKind.Comment, comment.Span, comment.Text));
            }

            nodes.Sort((left, right) => left.Span.StartOffset.CompareTo(right.Span.StartOffset));
            return nodes;
        }

        private NlsSyntaxNode ParseStatement()
        {
            var token = Current;
            if (token.Kind == NlsTokenKind.Identifier)
            {
                switch (token.Text)
                {
                    case "var":
                        return ParseVariableDeclaration();
                    case "function":
                        return ParseFunctionDeclaration();
                    case "if":
                        return ParseIfStatement();
                    case "return":
                        return ParseReturnStatement();
                    case "else":
                        throw Fail("nls-gml-unexpected-token", "'else' has no matching 'if'", token.Span);
                }

                if (UnsupportedStatements.Contains(token.Text))
                {
                    throw Fail(
                        "nls-gml-unsupported-construct",
                        "'" + token.Text + "' is outside the bounded GML subset",
                        token.Span);
                }
            }

            if (token.Kind == NlsTokenKind.Punctuation)
            {
                if (token.Text == "{")
                {
                    return ParseBlock();
                }

                if (token.Text == "}" || token.Text == ")" || token.Text == "]")
                {
                    throw Fail(
                        "nls-gml-unbalanced-bracket",
                        "unexpected '" + token.Text + "' with no matching opener",
                        token.Span);
                }
            }

            return ParseExpressionStatement();
        }

        private NlsSyntaxNode ParseBlock()
        {
            var open = ExpectPunct("{");
            EnterDepth();
            var block = new NlsSyntaxNode(NlsSyntaxKind.Block, open.Span);
            try
            {
                while (!AtEnd && !IsPunct("}"))
                {
                    block.Add(ParseStatement());
                }

                if (AtEnd)
                {
                    throw Fail(
                        "nls-gml-unexpected-end-of-file",
                        "block opened with '{' is not closed before end of file",
                        Current.Span);
                }

                var close = ExpectPunct("}");
                block.Span = Combine(open, close);
            }
            finally
            {
                ExitDepth();
            }

            return block;
        }

        private NlsSyntaxNode ParseVariableDeclaration()
        {
            var keyword = Next();
            var name = ExpectIdentifier("variable name");
            var node = new NlsSyntaxNode(NlsSyntaxKind.VariableDeclaration, Combine(keyword, name), name.Text);
            if (IsPunct("="))
            {
                Next();
                var value = ParseExpression();
                node.Add(value);
                node.Span = Combine(keyword, value.Span);
            }

            var semi = ExpectPunct(";");
            node.Span = Combine(keyword, semi);
            return node;
        }

        private NlsSyntaxNode ParseFunctionDeclaration()
        {
            var keyword = Next();
            var name = ExpectIdentifier("function name");
            var open = ExpectPunct("(");
            EnterDepth();
            var parameters = new NlsSyntaxNode(NlsSyntaxKind.Parameters, open.Span);
            try
            {
                if (!IsPunct(")"))
                {
                    while (true)
                    {
                        var parameter = ExpectIdentifier("parameter name");
                        parameters.Add(new NlsSyntaxNode(NlsSyntaxKind.Parameter, parameter.Span, parameter.Text));
                        if (IsPunct(","))
                        {
                            Next();
                            continue;
                        }

                        break;
                    }
                }

                var close = ExpectPunct(")");
                parameters.Span = Combine(open, close);
            }
            finally
            {
                ExitDepth();
            }

            var body = ParseBlock();
            var node = new NlsSyntaxNode(NlsSyntaxKind.FunctionDeclaration, Combine(keyword, body.Span), name.Text);
            node.Add(parameters);
            node.Add(body);
            return node;
        }

        private NlsSyntaxNode ParseIfStatement()
        {
            var keyword = Next();
            ExpectPunct("(");
            var condition = ParseExpression();
            ExpectPunct(")");
            var thenBlock = ParseBlock();
            var node = new NlsSyntaxNode(NlsSyntaxKind.IfStatement, Combine(keyword, thenBlock.Span));
            node.Add(condition);
            node.Add(thenBlock);

            if (IsKeyword("else"))
            {
                var elseToken = Next();
                NlsSyntaxNode elseClause;
                if (IsKeyword("if"))
                {
                    var nested = ParseIfStatement();
                    elseClause = new NlsSyntaxNode(NlsSyntaxKind.ElseClause, Combine(elseToken, nested.Span)).Add(nested);
                }
                else
                {
                    var elseBlock = ParseBlock();
                    elseClause = new NlsSyntaxNode(NlsSyntaxKind.ElseClause, Combine(elseToken, elseBlock.Span)).Add(elseBlock);
                }

                node.Add(elseClause);
                node.Span = Combine(keyword, elseClause.Span);
            }

            return node;
        }

        private NlsSyntaxNode ParseReturnStatement()
        {
            var keyword = Next();
            var node = new NlsSyntaxNode(NlsSyntaxKind.ReturnStatement, keyword.Span);
            if (!IsPunct(";"))
            {
                var value = ParseExpression();
                node.Add(value);
                node.Span = Combine(keyword, value.Span);
            }

            var semi = ExpectPunct(";");
            node.Span = Combine(keyword, semi);
            return node;
        }

        private NlsSyntaxNode ParseExpressionStatement()
        {
            var expression = ParseExpression();
            if (IsPunct("="))
            {
                Next();
                if (expression.Kind != NlsSyntaxKind.Identifier && expression.Kind != NlsSyntaxKind.MemberExpression)
                {
                    throw Fail(
                        "nls-gml-invalid-assignment-target",
                        "left side of '=' must be an identifier or member access",
                        expression.Span);
                }

                var value = ParseExpression();
                var semi = ExpectPunct(";");
                var assignment = new NlsSyntaxNode(
                    NlsSyntaxKind.Assignment,
                    Combine(expression.Span, semi),
                    expression.Text);
                assignment.Add(expression);
                assignment.Add(value);
                return assignment;
            }

            var terminator = ExpectPunct(";");
            var statement = new NlsSyntaxNode(NlsSyntaxKind.ExpressionStatement, Combine(expression.Span, terminator));
            statement.Add(expression);
            return statement;
        }

        private NlsSyntaxNode ParseExpression()
        {
            return ParseBinary(0);
        }

        private NlsSyntaxNode ParseBinary(int level)
        {
            if (level >= OperatorLevels.Length)
            {
                return ParseUnary();
            }

            var left = ParseBinary(level + 1);
            while (Current.Kind == NlsTokenKind.Punctuation && Array.IndexOf(OperatorLevels[level], Current.Text) >= 0)
            {
                var op = Next();
                var right = ParseBinary(level + 1);
                left = new NlsSyntaxNode(NlsSyntaxKind.BinaryExpression, Combine(left.Span, right.Span), op.Text)
                    .Add(left)
                    .Add(right);
            }

            return left;
        }

        private NlsSyntaxNode ParseUnary()
        {
            var token = Current;
            if (token.Kind == NlsTokenKind.Punctuation && (token.Text == "!" || token.Text == "-" || token.Text == "+"))
            {
                Next();
                var operand = ParseUnary();
                return new NlsSyntaxNode(NlsSyntaxKind.UnaryExpression, Combine(token, operand.Span), token.Text).Add(operand);
            }

            return ParsePostfix();
        }

        private NlsSyntaxNode ParsePostfix()
        {
            var expression = ParsePrimary();
            while (true)
            {
                if (IsPunct("."))
                {
                    Next();
                    var member = ExpectIdentifier("member name");
                    expression = new NlsSyntaxNode(
                        NlsSyntaxKind.MemberExpression,
                        Combine(expression.Span, member),
                        (expression.Text ?? string.Empty) + "." + member.Text).Add(expression);
                    continue;
                }

                if (IsPunct("("))
                {
                    var open = Next();
                    EnterDepth();
                    var call = new NlsSyntaxNode(NlsSyntaxKind.CallExpression, open.Span, expression.Text);
                    try
                    {
                        if (!IsPunct(")"))
                        {
                            while (true)
                            {
                                call.Add(ParseExpression());
                                if (IsPunct(","))
                                {
                                    Next();
                                    continue;
                                }

                                break;
                            }
                        }

                        var close = ExpectPunct(")");
                        call.Span = Combine(expression.Span, close);
                    }
                    finally
                    {
                        ExitDepth();
                    }

                    expression = call;
                    continue;
                }

                break;
            }

            return expression;
        }

        private NlsSyntaxNode ParsePrimary()
        {
            var token = Current;
            switch (token.Kind)
            {
                case NlsTokenKind.Number:
                    Next();
                    return new NlsSyntaxNode(NlsSyntaxKind.NumberLiteral, token.Span, token.Text, token.Value);

                case NlsTokenKind.String:
                    Next();
                    return new NlsSyntaxNode(NlsSyntaxKind.StringLiteral, token.Span, token.Text, token.Value);

                case NlsTokenKind.Identifier:
                    Next();
                    if (token.Text == "true" || token.Text == "false")
                    {
                        return new NlsSyntaxNode(NlsSyntaxKind.BooleanLiteral, token.Span, token.Text, token.Text);
                    }

                    if (token.Text == "undefined" || token.Text == "noone")
                    {
                        return new NlsSyntaxNode(NlsSyntaxKind.NilLiteral, token.Span, token.Text, token.Text);
                    }

                    return new NlsSyntaxNode(NlsSyntaxKind.Identifier, token.Span, token.Text);

                case NlsTokenKind.Punctuation:
                    if (token.Text == "(")
                    {
                        var open = Next();
                        EnterDepth();
                        try
                        {
                            var inner = ParseExpression();
                            var close = ExpectPunct(")");
                            inner.Span = Combine(open, close);
                            return inner;
                        }
                        finally
                        {
                            ExitDepth();
                        }
                    }

                    break;

                case NlsTokenKind.EndOfFile:
                    throw Fail("nls-gml-unexpected-end-of-file", "expected an expression before end of file", token.Span);
            }

            throw Fail("nls-gml-unexpected-token", "expected an expression but found " + NlsDiagnostics.Describe(token), token.Span);
        }

        private bool IsPunct(string text)
        {
            return Current.Kind == NlsTokenKind.Punctuation && Current.Text == text;
        }

        private bool IsKeyword(string text)
        {
            return Current.Kind == NlsTokenKind.Identifier && Current.Text == text;
        }

        private NlsToken Next()
        {
            var token = Current;
            if (_index < _tokens.Count - 1)
            {
                _index++;
            }

            return token;
        }

        private NlsToken ExpectPunct(string text)
        {
            if (IsPunct(text))
            {
                return Next();
            }

            var token = Current;
            if (token.Kind == NlsTokenKind.EndOfFile)
            {
                throw Fail("nls-gml-unexpected-end-of-file", "expected '" + text + "' before end of file", token.Span);
            }

            if (token.Kind == NlsTokenKind.Punctuation && (token.Text == "}" || token.Text == ")" || token.Text == "]"))
            {
                throw Fail("nls-gml-unbalanced-bracket", "expected '" + text + "' but found '" + token.Text + "'", token.Span);
            }

            throw Fail(
                "nls-gml-unexpected-token",
                "expected '" + text + "' but found " + NlsDiagnostics.Describe(token),
                token.Span);
        }

        private NlsToken ExpectIdentifier(string role)
        {
            var token = Current;
            if (token.Kind == NlsTokenKind.Identifier)
            {
                return Next();
            }

            if (token.Kind == NlsTokenKind.EndOfFile)
            {
                throw Fail("nls-gml-unexpected-end-of-file", "expected " + role + " before end of file", token.Span);
            }

            throw Fail(
                "nls-gml-unexpected-token",
                "expected " + role + " but found " + NlsDiagnostics.Describe(token),
                token.Span);
        }

        private void EnterDepth()
        {
            _depth++;
            if (_depth > NlsLimits.MaxDepth)
            {
                throw Fail(
                    "nls-gml-depth-limit",
                    "nesting exceeds the " + NlsLimits.MaxDepth.ToString() + " level limit",
                    Current.Span);
            }
        }

        private void ExitDepth()
        {
            _depth--;
        }

        private Exception Fail(string code, string message, NlsSpan span)
        {
            _diagnostics.Add(NlsDiagnostics.Error(code, message, span));
            return new NlsParseAbortException();
        }

        private static NlsSpan Combine(NlsToken first, NlsToken last)
        {
            return new NlsSpan(
                first.Line,
                first.Column,
                last.EndLine,
                last.EndColumn,
                first.Offset,
                last.EndOffset - first.Offset);
        }

        private static NlsSpan Combine(NlsToken first, NlsSpan last)
        {
            return new NlsSpan(
                first.Line,
                first.Column,
                last.EndLine,
                last.EndColumn,
                first.Offset,
                last.EndOffset < 0 ? -1 : last.EndOffset - first.Offset);
        }

        private static NlsSpan Combine(NlsSpan first, NlsToken last)
        {
            return new NlsSpan(
                first.StartLine,
                first.StartColumn,
                last.EndLine,
                last.EndColumn,
                first.StartOffset,
                first.StartOffset < 0 ? -1 : last.EndOffset - first.StartOffset);
        }

        private static NlsSpan Combine(NlsSpan first, NlsSpan last)
        {
            return new NlsSpan(
                first.StartLine,
                first.StartColumn,
                last.EndLine,
                last.EndColumn,
                first.StartOffset,
                first.StartOffset < 0 || last.EndOffset < 0 ? -1 : last.EndOffset - first.StartOffset);
        }
    }
}
