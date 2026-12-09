using System;
using System.Collections.Generic;

namespace Neutraled.Builder
{
    /// <summary>Minimal language-neutral IR node kinds shared by all NLS frontends.</summary>
    public enum NlsIrKind
    {
        Unknown = 0,
        Root,
        Function,
        Parameters,
        Parameter,
        Block,
        Variable,
        Assignment,
        If,
        ElseIf,
        Else,
        Return,
        Call,
        Identifier,
        String,
        Number,
        Boolean,
        Nil,
        Binary,
        Unary,
        Member,
        Expression,
        Comment,
        Command,
        Text,
        Speaker,
        Option,
        Control,
        Blank,
    }

    public static class NlsIrKinds
    {
        public static string ToId(NlsIrKind kind)
        {
            switch (kind)
            {
                case NlsIrKind.Root: return "root";
                case NlsIrKind.Function: return "function";
                case NlsIrKind.Parameters: return "parameters";
                case NlsIrKind.Parameter: return "parameter";
                case NlsIrKind.Block: return "block";
                case NlsIrKind.Variable: return "variable";
                case NlsIrKind.Assignment: return "assignment";
                case NlsIrKind.If: return "if";
                case NlsIrKind.ElseIf: return "else-if";
                case NlsIrKind.Else: return "else";
                case NlsIrKind.Return: return "return";
                case NlsIrKind.Call: return "call";
                case NlsIrKind.Identifier: return "identifier";
                case NlsIrKind.String: return "string";
                case NlsIrKind.Number: return "number";
                case NlsIrKind.Boolean: return "boolean";
                case NlsIrKind.Nil: return "nil";
                case NlsIrKind.Binary: return "binary";
                case NlsIrKind.Unary: return "unary";
                case NlsIrKind.Member: return "member";
                case NlsIrKind.Expression: return "expression";
                case NlsIrKind.Comment: return "comment";
                case NlsIrKind.Command: return "command";
                case NlsIrKind.Text: return "text";
                case NlsIrKind.Speaker: return "speaker";
                case NlsIrKind.Option: return "option";
                case NlsIrKind.Control: return "control";
                case NlsIrKind.Blank: return "blank";
                default: return "unknown";
            }
        }

        public static bool TryParse(string? id, out NlsIrKind kind)
        {
            switch (id)
            {
                case "root": kind = NlsIrKind.Root; return true;
                case "function": kind = NlsIrKind.Function; return true;
                case "parameters": kind = NlsIrKind.Parameters; return true;
                case "parameter": kind = NlsIrKind.Parameter; return true;
                case "block": kind = NlsIrKind.Block; return true;
                case "variable": kind = NlsIrKind.Variable; return true;
                case "assignment": kind = NlsIrKind.Assignment; return true;
                case "if": kind = NlsIrKind.If; return true;
                case "else-if": kind = NlsIrKind.ElseIf; return true;
                case "else": kind = NlsIrKind.Else; return true;
                case "return": kind = NlsIrKind.Return; return true;
                case "call": kind = NlsIrKind.Call; return true;
                case "identifier": kind = NlsIrKind.Identifier; return true;
                case "string": kind = NlsIrKind.String; return true;
                case "number": kind = NlsIrKind.Number; return true;
                case "boolean": kind = NlsIrKind.Boolean; return true;
                case "nil": kind = NlsIrKind.Nil; return true;
                case "binary": kind = NlsIrKind.Binary; return true;
                case "unary": kind = NlsIrKind.Unary; return true;
                case "member": kind = NlsIrKind.Member; return true;
                case "expression": kind = NlsIrKind.Expression; return true;
                case "comment": kind = NlsIrKind.Comment; return true;
                case "command": kind = NlsIrKind.Command; return true;
                case "text": kind = NlsIrKind.Text; return true;
                case "speaker": kind = NlsIrKind.Speaker; return true;
                case "option": kind = NlsIrKind.Option; return true;
                case "control": kind = NlsIrKind.Control; return true;
                case "blank": kind = NlsIrKind.Blank; return true;
                default: kind = NlsIrKind.Unknown; return false;
            }
        }

        public static bool IsNamedKind(NlsIrKind kind)
        {
            switch (kind)
            {
                case NlsIrKind.Function:
                case NlsIrKind.Parameter:
                case NlsIrKind.Variable:
                case NlsIrKind.Identifier:
                case NlsIrKind.Member:
                case NlsIrKind.Call:
                case NlsIrKind.Command:
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>A language-neutral IR unit produced by mapping a frontend syntax tree.</summary>
    public sealed class NlsIrUnit
    {
        public NlsIrUnit()
        {
        }

        public NlsIrUnit(NlsIrKind kind, NlsSpan span, NlsLanguage sourceLanguage)
        {
            Kind = kind;
            Span = span;
            SourceLanguage = sourceLanguage;
        }

        public NlsIrKind Kind { get; set; }

        public NlsSpan Span { get; set; }

        public NlsLanguage SourceLanguage { get; set; }

        public string? Name { get; set; }

        public string? Value { get; set; }

        public List<NlsIrUnit> Children { get; } = new List<NlsIrUnit>();

        public Dictionary<string, string> Attributes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public NlsIrUnit Add(NlsIrUnit child)
        {
            if (child == null)
            {
                throw new ArgumentNullException(nameof(child));
            }

            Children.Add(child);
            return this;
        }
    }

    /// <summary>
    /// A parsed source file represented as a list of IR roots plus frontend diagnostics.
    /// <para>
    /// <see cref="SourceText"/> is a verbatim snapshot of the input the document was mapped from. It is
    /// optional on purpose: documents built by hand or read from a legacy JSON file simply have none.
    /// The snapshot is a fidelity/audit aid (for example Task133's line-preserving dialogue conversion
    /// needs the raw lines to keep control codes untouched); it is <b>not</b> a claim that a conversion
    /// round-trip reproduces the original file byte-for-byte.
    /// </para>
    /// </summary>
    public sealed class NlsIrDocument
    {
        /// <summary>Content-model version stamped on documents that carry a source snapshot.</summary>
        public const int CurrentIrVersion = 2;

        /// <summary>Content-model version of pre-snapshot documents (no <see cref="SourceText"/>).</summary>
        public const int LegacyIrVersion = 1;

        public string SourceFile { get; set; } = string.Empty;

        public NlsLanguage Language { get; set; } = NlsLanguage.Gml;

        /// <summary>Verbatim source snapshot, or null for hand-built / legacy documents.</summary>
        public string? SourceText { get; set; }

        /// <summary>IR content-model version (1 = no snapshot, 2 = optional source snapshot).</summary>
        public int IrVersion { get; set; } = CurrentIrVersion;

        public List<NlsParseDiagnostic> Diagnostics { get; } = new List<NlsParseDiagnostic>();

        public List<NlsIrUnit> Units { get; } = new List<NlsIrUnit>();
    }

    /// <summary>Maps frontend syntax trees onto the shared IR.</summary>
    public static class NlsIrMapper
    {
        public static NlsIrDocument Map(NlsSourceText? source, NlsFrontendResult? result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            var document = new NlsIrDocument
            {
                Language = result.Language,
                SourceFile = source == null ? string.Empty : source.File,
                SourceText = source?.Text,
            };

            foreach (var diagnostic in result.Diagnostics)
            {
                document.Diagnostics.Add(diagnostic);
            }

            if (result.Tree != null)
            {
                document.Units.Add(MapUnit(result.Tree, result.Language));
            }

            return document;
        }

        public static NlsIrUnit MapUnit(NlsSyntaxNode? node, NlsLanguage language)
        {
            if (node == null)
            {
                throw new ArgumentNullException(nameof(node));
            }

            var unit = new NlsIrUnit(MapKind(node.Kind), node.Span, language)
            {
                Name = node.Text,
                Value = node.Value,
            };
            unit.Attributes["syntaxKind"] = node.Kind.ToString();

            foreach (var child in node.Children)
            {
                unit.Children.Add(MapUnit(child, language));
            }

            return unit;
        }

        private static NlsIrKind MapKind(NlsSyntaxKind kind)
        {
            switch (kind)
            {
                case NlsSyntaxKind.Root: return NlsIrKind.Root;
                case NlsSyntaxKind.Comment: return NlsIrKind.Comment;
                case NlsSyntaxKind.FunctionDeclaration: return NlsIrKind.Function;
                case NlsSyntaxKind.Parameters: return NlsIrKind.Parameters;
                case NlsSyntaxKind.Parameter: return NlsIrKind.Parameter;
                case NlsSyntaxKind.Block: return NlsIrKind.Block;
                case NlsSyntaxKind.VariableDeclaration: return NlsIrKind.Variable;
                case NlsSyntaxKind.Assignment: return NlsIrKind.Assignment;
                case NlsSyntaxKind.IfStatement: return NlsIrKind.If;
                case NlsSyntaxKind.ElseIfClause: return NlsIrKind.ElseIf;
                case NlsSyntaxKind.ElseClause: return NlsIrKind.Else;
                case NlsSyntaxKind.ReturnStatement: return NlsIrKind.Return;
                case NlsSyntaxKind.CallExpression: return NlsIrKind.Call;
                case NlsSyntaxKind.ExpressionStatement: return NlsIrKind.Expression;
                case NlsSyntaxKind.BinaryExpression: return NlsIrKind.Binary;
                case NlsSyntaxKind.UnaryExpression: return NlsIrKind.Unary;
                case NlsSyntaxKind.MemberExpression: return NlsIrKind.Member;
                case NlsSyntaxKind.IndexExpression: return NlsIrKind.Member;
                case NlsSyntaxKind.Identifier: return NlsIrKind.Identifier;
                case NlsSyntaxKind.StringLiteral: return NlsIrKind.String;
                case NlsSyntaxKind.NumberLiteral: return NlsIrKind.Number;
                case NlsSyntaxKind.BooleanLiteral: return NlsIrKind.Boolean;
                case NlsSyntaxKind.NilLiteral: return NlsIrKind.Nil;
                case NlsSyntaxKind.CommandStatement: return NlsIrKind.Command;
                case NlsSyntaxKind.TextLine: return NlsIrKind.Text;
                case NlsSyntaxKind.SpeakerLine: return NlsIrKind.Speaker;
                case NlsSyntaxKind.OptionLine: return NlsIrKind.Option;
                case NlsSyntaxKind.ControlLine: return NlsIrKind.Control;
                case NlsSyntaxKind.BlankLine: return NlsIrKind.Blank;
                default: return NlsIrKind.Unknown;
            }
        }
    }

    public interface INlsIrVisitor
    {
        void Visit(NlsIrUnit unit);
    }

    /// <summary>Collects every visited unit in traversal order; usable by tests and later passes.</summary>
    public sealed class NlsIrCollectingVisitor : INlsIrVisitor
    {
        public List<NlsIrUnit> Units { get; } = new List<NlsIrUnit>();

        public List<NlsIrKind> Kinds { get; } = new List<NlsIrKind>();

        public void Visit(NlsIrUnit unit)
        {
            Units.Add(unit);
            Kinds.Add(unit.Kind);
        }
    }

    /// <summary>Deterministic pre-order traversal entry point reserved for Task129-134 passes.</summary>
    public static class NlsIrWalker
    {
        public static void Walk(NlsIrUnit? unit, INlsIrVisitor? visitor)
        {
            if (visitor == null)
            {
                throw new ArgumentNullException(nameof(visitor));
            }

            if (unit == null)
            {
                return;
            }

            var stack = new Stack<NlsIrUnit>();
            stack.Push(unit);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                visitor.Visit(current);
                for (var i = current.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(current.Children[i]);
                }
            }
        }

        public static void Walk(NlsIrDocument? document, INlsIrVisitor? visitor)
        {
            if (visitor == null)
            {
                throw new ArgumentNullException(nameof(visitor));
            }

            if (document == null)
            {
                return;
            }

            foreach (var unit in document.Units)
            {
                Walk(unit, visitor);
            }
        }

        public static int CountUnits(NlsIrUnit? unit)
        {
            var count = 0;
            var stack = new Stack<NlsIrUnit>();
            if (unit != null)
            {
                stack.Push(unit);
            }

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                count++;
                foreach (var child in current.Children)
                {
                    stack.Push(child);
                }
            }

            return count;
        }

        public static IEnumerable<NlsIrUnit> Enumerate(NlsIrUnit? unit, NlsIrKind? kind = null)
        {
            if (unit == null)
            {
                yield break;
            }

            var stack = new Stack<NlsIrUnit>();
            stack.Push(unit);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (kind == null || current.Kind == kind.Value)
                {
                    yield return current;
                }

                for (var i = current.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(current.Children[i]);
                }
            }
        }

        public static NlsIrUnit? FindFirst(NlsIrUnit? unit, NlsIrKind kind)
        {
            foreach (var candidate in Enumerate(unit, kind))
            {
                return candidate;
            }

            return null;
        }

        public static int MaxDepth(NlsIrUnit? unit)
        {
            if (unit == null)
            {
                return 0;
            }

            var max = 0;
            var stack = new Stack<KeyValuePair<NlsIrUnit, int>>();
            stack.Push(new KeyValuePair<NlsIrUnit, int>(unit, 1));
            while (stack.Count > 0)
            {
                var pair = stack.Pop();
                if (pair.Value > max)
                {
                    max = pair.Value;
                }

                foreach (var child in pair.Key.Children)
                {
                    stack.Push(new KeyValuePair<NlsIrUnit, int>(child, pair.Value + 1));
                }
            }

            return max;
        }
    }

    /// <summary>Structural validator: unknown kinds, spans, naming and depth limits.</summary>
    public static class NlsIrValidator
    {
        public static IReadOnlyList<NlsParseDiagnostic> Validate(NlsIrDocument? document)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            var diagnostics = new List<NlsParseDiagnostic>();
            foreach (var unit in document.Units)
            {
                ValidateUnit(unit, 1, diagnostics);
            }

            return diagnostics;
        }

        public static IReadOnlyList<NlsParseDiagnostic> ValidateUnit(NlsIrUnit? unit)
        {
            var diagnostics = new List<NlsParseDiagnostic>();
            if (unit != null)
            {
                ValidateUnit(unit, 1, diagnostics);
            }

            return diagnostics;
        }

        private static void ValidateUnit(NlsIrUnit unit, int depth, List<NlsParseDiagnostic> diagnostics)
        {
            if (!Enum.IsDefined(typeof(NlsIrKind), unit.Kind) || unit.Kind == NlsIrKind.Unknown)
            {
                diagnostics.Add(new NlsParseDiagnostic(
                    "nls-ir-unknown-kind",
                    NlsSeverity.Error,
                    "IR unit kind '" + unit.Kind.ToString() + "' is not a known NLS IR kind",
                    unit.Span));
            }

            if (unit.Span.IsUnset)
            {
                diagnostics.Add(new NlsParseDiagnostic(
                    "nls-ir-empty-span",
                    NlsSeverity.Error,
                    "IR unit '" + NlsIrKinds.ToId(unit.Kind) + "' has no source span",
                    unit.Span));
            }
            else if (unit.Span.IsMalformed)
            {
                diagnostics.Add(new NlsParseDiagnostic(
                    "nls-ir-invalid-span",
                    NlsSeverity.Error,
                    "IR unit '" + NlsIrKinds.ToId(unit.Kind) + "' has an inverted span",
                    unit.Span));
            }

            if (depth > NlsLimits.MaxDepth)
            {
                diagnostics.Add(new NlsParseDiagnostic(
                    "nls-ir-depth-limit",
                    NlsSeverity.Error,
                    "IR nesting depth " + depth.ToString() + " exceeds the limit of " + NlsLimits.MaxDepth.ToString(),
                    unit.Span));
            }

            if (NlsIrKinds.IsNamedKind(unit.Kind) && string.IsNullOrWhiteSpace(unit.Name))
            {
                diagnostics.Add(new NlsParseDiagnostic(
                    "nls-ir-missing-name",
                    NlsSeverity.Error,
                    "IR unit '" + NlsIrKinds.ToId(unit.Kind) + "' requires a name",
                    unit.Span));
            }

            foreach (var child in unit.Children)
            {
                ValidateUnit(child, depth + 1, diagnostics);
            }
        }
    }
}
