using System;
using System.Collections.Generic;
using System.Text;

namespace Neutraled.Builder
{
    /// <summary>
    /// Bounded Lua frontend: local/assignment, function ... end, if/then/elseif/else/end,
    /// return, calls, nil/true/false, comments and long brackets. This is a separate
    /// implementation from the GML frontend; the two grammars are not unified.
    /// </summary>
    public sealed class NlsLuaFrontend : INlsFrontend
    {
        public NlsLanguage Language => NlsLanguage.Lua;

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
                        "Lua frontend cannot parse source declared as '" + NlsLanguages.ToId(source.Language) + "'",
                        NlsSpan.AtStart));
            }

            var lex = NlsLuaLexer.Lex(source);
            if (lex.HasErrors)
            {
                return NlsFrontendResult.Failure(Language, null, lex.Diagnostics);
            }

            return new NlsLuaParser(lex.Tokens, lex.Comments).Parse();
        }
    }

    internal static class NlsLuaLexer
    {
        private static readonly string[] ThreeCharacterOperators = { "..." };

        private static readonly string[] TwoCharacterOperators = { "==", "~=", "<=", ">=", ".." };

        private const string SingleCharacterPunctuation = "(){}[],;.+-*/%^#<>=:";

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

                if (c == '-' && scanner.Peek(1) == '-')
                {
                    scanner.Advance();
                    scanner.Advance();
                    if (scanner.Peek() == '[' && IsLongBracketOpen(scanner, 0, out var commentLevel))
                    {
                        ConsumeLongBracketOpen(scanner, commentLevel);
                        if (!ScannerLongBracketClose(scanner, commentLevel, out _))
                        {
                            result.Diagnostics.Add(NlsDiagnostics.Error(
                                "nls-lua-unterminated-comment",
                                "long comment is not closed before end of file",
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

                if (c == '[' && IsLongBracketOpen(scanner, 0, out var stringLevel))
                {
                    ConsumeLongBracketOpen(scanner, stringLevel);
                    var contentStart = scanner.Offset;
                    if (!ScannerLongBracketClose(scanner, stringLevel, out var contentEnd))
                    {
                        result.Diagnostics.Add(NlsDiagnostics.Error(
                            "nls-lua-unterminated-long-bracket",
                            "long string is not closed before end of file",
                            scanner.Span(line, column, offset)));
                        return result;
                    }

                    var raw = source.Text.Substring(offset, scanner.Offset - offset);
                    var value = source.Text.Substring(contentStart, contentEnd - contentStart);
                    result.Tokens.Add(new NlsToken(
                        NlsTokenKind.String,
                        raw,
                        value,
                        line,
                        column,
                        offset,
                        scanner.Line,
                        scanner.Column,
                        scanner.Offset));
                    continue;
                }

                if (c == '"' || c == '\'')
                {
                    var quote = c;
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

                        if (next == quote)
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
                                case 'a': value.Append('\a'); break;
                                case 'b': value.Append('\b'); break;
                                case 'f': value.Append('\f'); break;
                                case 'v': value.Append('\v'); break;
                                case '\\': value.Append('\\'); break;
                                case '"': value.Append('"'); break;
                                case '\'': value.Append('\''); break;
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
                            "nls-lua-unterminated-string",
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
                foreach (var op in ThreeCharacterOperators)
                {
                    if (scanner.Peek() == op[0] && scanner.Peek(1) == op[1] && scanner.Peek(2) == op[2])
                    {
                        scanner.Advance();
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
                    "nls-lua-illegal-character",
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

        private static bool IsLongBracketOpen(NlsTextScanner scanner, int offset, out int level)
        {
            level = 0;
            var index = offset;
            if (scanner.Peek(index) != '[')
            {
                return false;
            }

            index++;
            while (scanner.Peek(index) == '=')
            {
                level++;
                index++;
            }

            return scanner.Peek(index) == '[';
        }

        private static void ConsumeLongBracketOpen(NlsTextScanner scanner, int level)
        {
            scanner.Advance();
            for (var i = 0; i < level; i++)
            {
                scanner.Advance();
            }

            scanner.Advance();
        }

        private static bool ScannerLongBracketClose(NlsTextScanner scanner, int level, out int contentEnd)
        {
            contentEnd = -1;
            while (!scanner.Eof)
            {
                if (scanner.Peek() == ']')
                {
                    var matches = true;
                    for (var i = 0; i < level; i++)
                    {
                        if (scanner.Peek(1 + i) != '=')
                        {
                            matches = false;
                            break;
                        }
                    }

                    if (matches && scanner.Peek(1 + level) == ']')
                    {
                        contentEnd = scanner.Offset;
                        for (var i = 0; i < level + 2; i++)
                        {
                            scanner.Advance();
                        }

                        return true;
                    }
                }

                scanner.Advance();
            }

            return false;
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

    internal sealed class NlsLuaParser
    {
        private static readonly string[][] OperatorLevels =
        {
            new[] { "or" },
            new[] { "and" },
            new[] { "==", "~=" },
            new[] { "<", ">", "<=", ">=" },
            new[] { ".." },
            new[] { "+", "-" },
            new[] { "*", "/", "%" },
            new[] { "^" },
        };

        private static readonly HashSet<string> ReservedKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto",
            "if", "in", "local", "nil", "not", "or", "repeat", "return", "then", "true",
            "until", "while",
        };

        private static readonly HashSet<string> UnsupportedStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "while", "for", "repeat", "until", "do", "break", "goto", "in",
        };

        private readonly List<NlsToken> _tokens;
        private readonly List<NlsComment> _comments;
        private readonly List<NlsParseDiagnostic> _diagnostics = new List<NlsParseDiagnostic>();
        private int _index;
        private int _depth;

        public NlsLuaParser(List<NlsToken> tokens, List<NlsComment> comments)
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

                return NlsFrontendResult.Success(NlsLanguage.Lua, root);
            }
            catch (NlsParseAbortException)
            {
                return NlsFrontendResult.Failure(NlsLanguage.Lua, null, _diagnostics);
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
                    case "local":
                        return ParseLocalStatement();
                    case "function":
                        return ParseFunctionDeclaration();
                    case "if":
                        return ParseIfStatement();
                    case "return":
                        return ParseReturnStatement();
                    case "else":
                    case "elseif":
                    case "end":
                        throw Fail(
                            "nls-lua-unexpected-end",
                            "'" + token.Text + "' has no matching block opener",
                            token.Span);
                }

                if (UnsupportedStatements.Contains(token.Text))
                {
                    throw Fail(
                        "nls-lua-unsupported-construct",
                        "'" + token.Text + "' is outside the bounded Lua subset",
                        token.Span);
                }
            }

            if (IsPunct("{"))
            {
                throw Fail(
                    "nls-lua-unsupported-construct",
                    "table constructors '{ }' are outside the bounded Lua subset",
                    token.Span);
            }

            return ParseExpressionStatement();
        }

        private NlsSyntaxNode ParseBlock()
        {
            var start = Current;
            EnterDepth();
            var block = new NlsSyntaxNode(NlsSyntaxKind.Block, start.Span);
            try
            {
                while (!AtEnd && !IsBlockTerminator(Current))
                {
                    if (IsPunct(";"))
                    {
                        Next();
                        continue;
                    }

                    block.Add(ParseStatement());
                }

                if (block.Children.Count == 0)
                {
                    block.Span = new NlsSpan(start.Line, start.Column, start.Line, start.Column, start.Offset, 0);
                }
                else
                {
                    block.Span = Combine(
                        block.Children[0].Span,
                        block.Children[block.Children.Count - 1].Span);
                }
            }
            finally
            {
                ExitDepth();
            }

            return block;
        }

        private NlsSyntaxNode ParseLocalStatement()
        {
            var keyword = Next();
            if (IsKeyword("function"))
            {
                throw Fail(
                    "nls-lua-unsupported-construct",
                    "'local function' is outside the bounded Lua subset",
                    Current.Span);
            }

            var name = ExpectIdentifier("local variable name");
            var node = new NlsSyntaxNode(NlsSyntaxKind.VariableDeclaration, Combine(keyword, name), name.Text);
            if (IsPunct("="))
            {
                Next();
                var value = ParseExpression();
                node.Add(value);
                node.Span = Combine(keyword, value.Span);
            }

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
                        if (IsPunct("..."))
                        {
                            var vararg = Next();
                            parameters.Add(new NlsSyntaxNode(NlsSyntaxKind.Parameter, vararg.Span, vararg.Text));
                            break;
                        }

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
            var end = ExpectKeyword("end");
            var node = new NlsSyntaxNode(NlsSyntaxKind.FunctionDeclaration, Combine(keyword, end), name.Text);
            node.Add(parameters);
            node.Add(body);
            return node;
        }

        private NlsSyntaxNode ParseIfStatement()
        {
            var keyword = Next();
            var condition = ParseExpression();
            ExpectKeyword("then");
            var thenBlock = ParseBlock();
            var node = new NlsSyntaxNode(NlsSyntaxKind.IfStatement, Combine(keyword, thenBlock.Span));
            node.Add(condition);
            node.Add(thenBlock);

            while (IsKeyword("elseif"))
            {
                var elseifToken = Next();
                var elseifCondition = ParseExpression();
                ExpectKeyword("then");
                var elseifBlock = ParseBlock();
                var clause = new NlsSyntaxNode(
                    NlsSyntaxKind.ElseIfClause,
                    Combine(elseifToken, elseifBlock.Span));
                clause.Add(elseifCondition);
                clause.Add(elseifBlock);
                node.Add(clause);
            }

            if (IsKeyword("else"))
            {
                var elseToken = Next();
                var elseBlock = ParseBlock();
                var clause = new NlsSyntaxNode(NlsSyntaxKind.ElseClause, Combine(elseToken, elseBlock.Span));
                clause.Add(elseBlock);
                node.Add(clause);
            }

            var end = ExpectKeyword("end");
            node.Span = Combine(keyword, end);
            return node;
        }

        private NlsSyntaxNode ParseReturnStatement()
        {
            var keyword = Next();
            var node = new NlsSyntaxNode(NlsSyntaxKind.ReturnStatement, keyword.Span);
            if (!AtEnd && !IsBlockTerminator(Current) && !IsPunct(";"))
            {
                var value = ParseExpression();
                node.Add(value);
                node.Span = Combine(keyword, value.Span);
            }

            if (IsPunct(";"))
            {
                var semi = Next();
                node.Span = Combine(keyword, semi);
            }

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
                        "nls-lua-invalid-assignment-target",
                        "left side of '=' must be a variable or member access",
                        expression.Span);
                }

                var value = ParseExpression();
                var assignment = new NlsSyntaxNode(
                    NlsSyntaxKind.Assignment,
                    Combine(expression.Span, value.Span),
                    expression.Text);
                assignment.Add(expression);
                assignment.Add(value);
                return assignment;
            }

            var statement = new NlsSyntaxNode(NlsSyntaxKind.ExpressionStatement, expression.Span);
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
            while (MatchesOperator(OperatorLevels[level]))
            {
                var op = Next();
                var right = ParseBinary(level + 1);
                left = new NlsSyntaxNode(NlsSyntaxKind.BinaryExpression, Combine(left.Span, right.Span), op.Text)
                    .Add(left)
                    .Add(right);
            }

            return left;
        }

        private bool MatchesOperator(string[] level)
        {
            var token = Current;
            if (token.Kind == NlsTokenKind.Punctuation || token.Kind == NlsTokenKind.Identifier)
            {
                return Array.IndexOf(level, token.Text) >= 0;
            }

            return false;
        }

        private NlsSyntaxNode ParseUnary()
        {
            var token = Current;
            if ((token.Kind == NlsTokenKind.Punctuation && (token.Text == "-" || token.Text == "#")) ||
                (token.Kind == NlsTokenKind.Identifier && token.Text == "not"))
            {
                Next();
                var operand = ParseBinary(OperatorLevels.Length - 1);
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
                    if (token.Text == "nil")
                    {
                        Next();
                        return new NlsSyntaxNode(NlsSyntaxKind.NilLiteral, token.Span, token.Text, token.Text);
                    }

                    if (token.Text == "true" || token.Text == "false")
                    {
                        Next();
                        return new NlsSyntaxNode(NlsSyntaxKind.BooleanLiteral, token.Span, token.Text, token.Text);
                    }

                    if (ReservedKeywords.Contains(token.Text))
                    {
                        throw Fail(
                            "nls-lua-unexpected-token",
                            "expected an expression but found keyword '" + token.Text + "'",
                            token.Span);
                    }

                    Next();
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

                    if (token.Text == "{")
                    {
                        throw Fail(
                            "nls-lua-unsupported-construct",
                            "table constructors '{ }' are outside the bounded Lua subset",
                            token.Span);
                    }

                    break;

                case NlsTokenKind.EndOfFile:
                    throw Fail("nls-lua-unexpected-end-of-file", "expected an expression before end of file", token.Span);
            }

            throw Fail("nls-lua-unexpected-token", "expected an expression but found " + NlsDiagnostics.Describe(token), token.Span);
        }

        private bool IsPunct(string text)
        {
            return Current.Kind == NlsTokenKind.Punctuation && Current.Text == text;
        }

        private bool IsKeyword(string text)
        {
            return Current.Kind == NlsTokenKind.Identifier && Current.Text == text;
        }

        private static bool IsBlockTerminator(NlsToken token)
        {
            return token.Kind == NlsTokenKind.Identifier &&
                (token.Text == "end" || token.Text == "else" || token.Text == "elseif");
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
                throw Fail("nls-lua-unexpected-end-of-file", "expected '" + text + "' before end of file", token.Span);
            }

            throw Fail(
                "nls-lua-unexpected-token",
                "expected '" + text + "' but found " + NlsDiagnostics.Describe(token),
                token.Span);
        }

        private NlsToken ExpectKeyword(string keyword)
        {
            if (IsKeyword(keyword))
            {
                return Next();
            }

            var token = Current;
            if (token.Kind == NlsTokenKind.EndOfFile)
            {
                throw Fail("nls-lua-unexpected-end-of-file", "expected '" + keyword + "' before end of file", token.Span);
            }

            if (token.Kind == NlsTokenKind.Identifier &&
                (token.Text == "end" || token.Text == "else" || token.Text == "elseif"))
            {
                throw Fail("nls-lua-unexpected-end", "expected '" + keyword + "' but found '" + token.Text + "'", token.Span);
            }

            throw Fail(
                "nls-lua-unexpected-token",
                "expected '" + keyword + "' but found " + NlsDiagnostics.Describe(token),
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
                throw Fail("nls-lua-unexpected-end-of-file", "expected " + role + " before end of file", token.Span);
            }

            throw Fail(
                "nls-lua-unexpected-token",
                "expected " + role + " but found " + NlsDiagnostics.Describe(token),
                token.Span);
        }

        private void EnterDepth()
        {
            _depth++;
            if (_depth > NlsLimits.MaxDepth)
            {
                throw Fail(
                    "nls-lua-depth-limit",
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
