using System;
using System.Collections.Generic;

namespace Neutraled.Builder
{
    /// <summary>Declaration categories tracked by the bounded semantic pass.</summary>
    public enum NlsSemanticDeclarationKind
    {
        Variable = 0,
        Function = 1,
        Parameter = 2,
    }

    /// <summary>
    /// Per-language semantic boundary. The profile only encodes what the bounded frontends can prove;
    /// it is deliberately not a complete global symbol table for GML or Lua.
    /// </summary>
    public sealed class NlsSemanticProfile
    {
        private static readonly NlsSemanticProfile GmlProfile = new NlsSemanticProfile(
            NlsLanguage.Gml,
            analyzesSymbols: true,
            duplicateDeclarationIsError: true,
            duplicateParameterIsError: true,
            blockScopedLocals: false,
            gmlStyleGlobals: true,
            builtins: new[]
            {
                "self", "other", "all", "noone", "undefined", "global",
                "show_debug_message", "string", "real", "floor", "ceil", "round", "abs",
                "min", "max", "clamp", "lerp", "random", "irandom", "choose",
                "array_length", "array_create", "array_push",
                "instance_create_layer", "instance_destroy", "instance_exists",
                "room_goto", "room_restart", "game_restart",
                "draw_self", "draw_sprite", "draw_text", "draw_set_color",
                "keyboard_check", "keyboard_check_pressed",
                "mouse_check_button", "mouse_check_button_pressed",
                "is_undefined", "is_string", "is_real", "is_array",
                "variable_instance_get", "variable_instance_set", "variable_global_get",
            });

        private static readonly NlsSemanticProfile LuaProfile = new NlsSemanticProfile(
            NlsLanguage.Lua,
            analyzesSymbols: true,
            duplicateDeclarationIsError: false,
            duplicateParameterIsError: false,
            blockScopedLocals: true,
            gmlStyleGlobals: false,
            builtins: new[]
            {
                "_G", "_VERSION", "self",
                "print", "pairs", "ipairs", "next", "select", "type", "tostring", "tonumber",
                "error", "assert", "pcall", "xpcall", "unpack", "rawget", "rawset", "rawequal",
                "setmetatable", "getmetatable", "require", "collectgarbage",
                "table", "string", "math", "io", "os", "coroutine", "debug", "utf8",
            });

        private static readonly NlsSemanticProfile NtlProfile = new NlsSemanticProfile(
            NlsLanguage.Ntl,
            analyzesSymbols: false,
            duplicateDeclarationIsError: false,
            duplicateParameterIsError: false,
            blockScopedLocals: false,
            gmlStyleGlobals: false,
            builtins: Array.Empty<string>());

        private static readonly NlsSemanticProfile DialogueProfile = new NlsSemanticProfile(
            NlsLanguage.Dialogue,
            analyzesSymbols: false,
            duplicateDeclarationIsError: false,
            duplicateParameterIsError: false,
            blockScopedLocals: false,
            gmlStyleGlobals: false,
            builtins: Array.Empty<string>());

        private static readonly NlsSemanticProfile UnknownProfile = new NlsSemanticProfile(
            NlsLanguage.Gml,
            analyzesSymbols: false,
            duplicateDeclarationIsError: false,
            duplicateParameterIsError: false,
            blockScopedLocals: false,
            gmlStyleGlobals: false,
            builtins: Array.Empty<string>());

        private readonly HashSet<string> _builtins;

        private NlsSemanticProfile(
            NlsLanguage language,
            bool analyzesSymbols,
            bool duplicateDeclarationIsError,
            bool duplicateParameterIsError,
            bool blockScopedLocals,
            bool gmlStyleGlobals,
            string[] builtins)
        {
            Language = language;
            AnalyzesSymbols = analyzesSymbols;
            DuplicateDeclarationIsError = duplicateDeclarationIsError;
            DuplicateParameterIsError = duplicateParameterIsError;
            BlockScopedLocals = blockScopedLocals;
            GmlStyleGlobals = gmlStyleGlobals;
            _builtins = new HashSet<string>(builtins, StringComparer.Ordinal);
        }

        public NlsLanguage Language { get; }

        /// <summary>Whether declarations/references are analyzed at all for this language.</summary>
        public bool AnalyzesSymbols { get; }

        /// <summary>True when a same-scope duplicate declaration is an error (GML), false for Lua shadowing.</summary>
        public bool DuplicateDeclarationIsError { get; }

        public bool DuplicateParameterIsError { get; }

        /// <summary>True when every block introduces a local scope (Lua), false for GML function scope.</summary>
        public bool BlockScopedLocals { get; }

        /// <summary>True for GML-style warnings on undeclared reads instead of Lua's dynamic info.</summary>
        public bool GmlStyleGlobals { get; }

        public bool IsBuiltin(string? name)
        {
            return !string.IsNullOrEmpty(name) && _builtins.Contains(name!);
        }

        public static NlsSemanticProfile For(NlsLanguage language)
        {
            switch (language)
            {
                case NlsLanguage.Gml: return GmlProfile;
                case NlsLanguage.Lua: return LuaProfile;
                case NlsLanguage.Ntl: return NtlProfile;
                case NlsLanguage.Dialogue: return DialogueProfile;
                default: return UnknownProfile;
            }
        }
    }

    /// <summary>
    /// Bounded semantic analysis over frontend parse results and unified IR documents.
    ///
    /// The analyzer has no mutable static state: every call creates its own collector, scopes and
    /// source map, so a failed fixture cannot contaminate the next call. It supports the constructs
    /// the four bounded frontends actually produce, and marks everything else (dynamic globals,
    /// engine builtins, cross-language IR) as unknown or non-fatal diagnostics rather than assuming a
    /// complete global symbol table.
    /// </summary>
    public static class NlsSemanticAnalyzer
    {
        // ---------- public entry points ----------

        /// <summary>Parses the source with the registry frontend, then analyzes the result.</summary>
        public static NlsAnalysisResult AnalyzeSource(NlsSourceText? source, NlsAnalysisOptions? options = null)
        {
            if (source == null)
            {
                return SingleError(
                    NlsAnalysisCodes.NullInput,
                    "cannot analyze a null NlsSourceText",
                    NlsSpan.AtStart,
                    string.Empty,
                    NlsLanguage.Gml);
            }

            var registry = new NlsFrontendRegistry();
            var parse = registry.Parse(source);
            return AnalyzeParseResult(parse, source, options);
        }

        /// <summary>Analyzes a frontend parse result (complete or partial).</summary>
        public static NlsAnalysisResult AnalyzeParseResult(
            NlsFrontendResult? parse,
            NlsSourceText? source = null,
            NlsAnalysisOptions? options = null)
        {
            string file = source?.File ?? string.Empty;
            if (parse == null)
            {
                return SingleError(
                    NlsAnalysisCodes.NullInput,
                    "cannot analyze a null NlsFrontendResult",
                    NlsSpan.AtStart,
                    file,
                    source?.Language ?? NlsLanguage.Gml);
            }

            var state = State.Create(source, parse.Language, options);
            foreach (var diagnostic in parse.Diagnostics)
            {
                state.Collector.Add(
                    diagnostic.Code,
                    diagnostic.Severity,
                    NlsAnalysisPhase.Parse,
                    diagnostic.Message,
                    diagnostic.Span,
                    state.File);
            }

            if (source != null && source.Language != parse.Language)
            {
                state.Add(
                    NlsAnalysisCodes.LanguageMismatch,
                    NlsSeverity.Warning,
                    "source language " + NlsLanguages.ToId(source.Language) +
                    " does not match parse language " + NlsLanguages.ToId(parse.Language) +
                    "; language-specific semantics use the parse language",
                    NlsSpan.AtStart);
            }

            if (parse.Tree == null)
            {
                state.Add(
                    parse.Ok ? NlsAnalysisCodes.MissingTree : NlsAnalysisCodes.ParseFailed,
                    NlsSeverity.Error,
                    parse.Ok
                        ? "frontend reported success but produced no syntax tree"
                        : "frontend failed without a tree; structural and semantic checks were skipped",
                    NlsSpan.AtStart);
                return state.Build(parse.Language);
            }

            if (!parse.Ok)
            {
                state.Add(
                    NlsAnalysisCodes.PartialTree,
                    NlsSeverity.Warning,
                    "frontend reported failure but produced a partial tree; analyzing the available nodes",
                    parse.Tree.Span);
            }

            var root = BridgeSyntax(parse.Tree, 0, state);
            Visit(state, root, null, new Scope(null));
            return state.Build(parse.Language);
        }

        /// <summary>Analyzes an IR document, optionally with the originating source text for span checks.</summary>
        public static NlsAnalysisResult AnalyzeDocument(
            NlsIrDocument? document,
            NlsSourceText? source = null,
            NlsAnalysisOptions? options = null)
        {
            string file = source?.File ?? document?.SourceFile ?? string.Empty;
            if (document == null)
            {
                return SingleError(
                    NlsAnalysisCodes.NullInput,
                    "cannot analyze a null NlsIrDocument",
                    NlsSpan.AtStart,
                    file,
                    source?.Language ?? NlsLanguage.Gml);
            }

            if (string.IsNullOrEmpty(file))
            {
                file = document.SourceFile;
            }

            var state = State.Create(source, document.Language, options, document.SourceFile);
            foreach (var diagnostic in document.Diagnostics)
            {
                state.Collector.Add(
                    diagnostic.Code,
                    diagnostic.Severity,
                    NlsAnalysisPhase.Parse,
                    diagnostic.Message,
                    diagnostic.Span,
                    state.File);
            }

            if (source != null && source.Language != document.Language)
            {
                state.Add(
                    NlsAnalysisCodes.LanguageMismatch,
                    NlsSeverity.Warning,
                    "source language " + NlsLanguages.ToId(source.Language) +
                    " does not match IR language " + NlsLanguages.ToId(document.Language) +
                    "; cross-language semantics stay unknown and non-fatal",
                    NlsSpan.AtStart);
            }

            if (document.Units.Count == 0)
            {
                state.Add(
                    NlsAnalysisCodes.EmptyDocument,
                    NlsSeverity.Warning,
                    "IR document contains no units; nothing was analyzed",
                    NlsSpan.AtStart);
                return state.Build(document.Language);
            }

            if (document.Units.Count > 1)
            {
                state.Add(
                    NlsAnalysisCodes.RootCount,
                    NlsSeverity.Error,
                    "IR document contains " + document.Units.Count + " top-level units; exactly one Root unit is expected",
                    document.Units[0]?.Span ?? NlsSpan.AtStart);
            }

            var global = new Scope(null);
            foreach (var unit in document.Units)
            {
                if (unit == null)
                {
                    state.Add(
                        NlsAnalysisCodes.NullInput,
                        NlsSeverity.Error,
                        "IR document contains a null unit",
                        NlsSpan.AtStart);
                    continue;
                }

                var root = BridgeIr(unit, 0, state);
                if (root.Kind != null && root.Kind != NlsSyntaxKind.Root)
                {
                    state.Add(
                        NlsAnalysisCodes.RootKind,
                        NlsSeverity.Error,
                        "top-level IR unit has kind " + root.Kind.Value + "; expected Root",
                        root.Span);
                }

                Visit(state, root, null, global);
            }

            return state.Build(document.Language);
        }

        // ---------- analysis state ----------

        private sealed class State
        {
            private State(
                NlsAnalysisOptions options,
                NlsSemanticProfile profile,
                SourceMap source,
                string file,
                int maxDepth)
            {
                Collector = new NlsAnalysisDiagnosticCollector();
                Options = options;
                Profile = profile;
                Source = source;
                File = file;
                MaxDepth = maxDepth;
                ImplicitGlobals = new HashSet<string>(StringComparer.Ordinal);
            }

            public NlsAnalysisDiagnosticCollector Collector { get; }

            public NlsAnalysisOptions Options { get; }

            public NlsSemanticProfile Profile { get; }

            public SourceMap Source { get; }

            public string File { get; }

            public int MaxDepth { get; }

            public HashSet<string> ImplicitGlobals { get; }

            public static State Create(
                NlsSourceText? source,
                NlsLanguage language,
                NlsAnalysisOptions? options,
                string? fallbackFile = null)
            {
                var effectiveOptions = options ?? new NlsAnalysisOptions();
                int maxDepth = effectiveOptions.MaxDepth > 0 ? effectiveOptions.MaxDepth : NlsLimits.MaxDepth;
                string file = source?.File ?? fallbackFile ?? string.Empty;
                return new State(
                    effectiveOptions,
                    NlsSemanticProfile.For(language),
                    new SourceMap(source?.Text),
                    file,
                    maxDepth);
            }

            public bool Add(
                string code,
                NlsSeverity severity,
                string message,
                NlsSpan span,
                NlsAnalysisPhase phase = NlsAnalysisPhase.Semantic)
            {
                return Collector.Add(code, severity, phase, message, span, File);
            }

            public NlsAnalysisResult Build(NlsLanguage language)
            {
                return new NlsAnalysisResult(File, language, Collector.ToSortedList());
            }
        }

        private static NlsAnalysisResult SingleError(
            string code,
            string message,
            NlsSpan span,
            string file,
            NlsLanguage language)
        {
            var collector = new NlsAnalysisDiagnosticCollector();
            collector.Add(code, NlsSeverity.Error, NlsAnalysisPhase.Semantic, message, span, file);
            return new NlsAnalysisResult(file, language, collector.ToSortedList());
        }

        // ---------- syntax tree / IR bridge ----------

        /// <summary>One normalized node used by both the parse-result and IR paths.</summary>
        private sealed class AnalysisNode
        {
            public NlsSyntaxKind? Kind { get; set; }

            public string? RawKind { get; set; }

            public NlsSpan Span { get; set; }

            public string? Text { get; set; }

            public string? Value { get; set; }

            public List<AnalysisNode> Children { get; } = new List<AnalysisNode>();
        }

        private static AnalysisNode BridgeSyntax(NlsSyntaxNode node, int depth, State state)
        {
            var bridged = new AnalysisNode
            {
                Kind = node.Kind,
                Span = node.Span,
                Text = node.Text,
                Value = node.Value,
            };

            if (depth > state.MaxDepth)
            {
                state.Add(
                    NlsAnalysisCodes.DepthLimit,
                    NlsSeverity.Error,
                    "node tree exceeds the analysis depth limit of " + state.MaxDepth + " (depth " + depth + ")",
                    node.Span);
                return bridged;
            }

            foreach (var child in node.Children)
            {
                bridged.Children.Add(BridgeSyntax(child, depth + 1, state));
            }

            return bridged;
        }

        private static AnalysisNode BridgeIr(NlsIrUnit unit, int depth, State state)
        {
            var bridged = new AnalysisNode
            {
                Kind = null,
                Span = unit.Span,
                Text = unit.Name,
                Value = unit.Value,
            };

            if (depth > state.MaxDepth)
            {
                state.Add(
                    NlsAnalysisCodes.DepthLimit,
                    NlsSeverity.Error,
                    "IR unit tree exceeds the analysis depth limit of " + state.MaxDepth + " (depth " + depth + ")",
                    unit.Span);
                return bridged;
            }

            string? rawSyntaxKind = null;
            if (unit.Attributes.TryGetValue("syntaxKind", out var tagged) && !string.IsNullOrEmpty(tagged))
            {
                if (TryParseSyntaxKind(tagged, out var parsed))
                {
                    bridged.Kind = parsed;
                }
                else
                {
                    rawSyntaxKind = tagged;
                }
            }

            if (bridged.Kind == null && rawSyntaxKind == null && unit.Kind != NlsIrKind.Unknown)
            {
                var mapped = MapIrKind(unit.Kind);
                if (mapped != null)
                {
                    bridged.Kind = mapped;
                }
                else
                {
                    rawSyntaxKind = "ir:" + unit.Kind;
                }
            }

            if (bridged.Kind == null)
            {
                bridged.RawKind = rawSyntaxKind ?? "unknown";
                state.Add(
                    rawSyntaxKind == null ? NlsAnalysisCodes.UnknownKind : NlsAnalysisCodes.UnknownSyntaxKind,
                    NlsSeverity.Error,
                    "unknown IR node kind '" + bridged.RawKind + "'; node structure under it is not interpreted",
                    unit.Span);
            }

            foreach (var child in unit.Children)
            {
                bridged.Children.Add(BridgeIr(child, depth + 1, state));
            }

            return bridged;
        }

        private static bool TryParseSyntaxKind(string text, out NlsSyntaxKind kind)
        {
            if (Enum.TryParse(text, false, out kind) && Enum.IsDefined(typeof(NlsSyntaxKind), kind))
            {
                return true;
            }

            kind = NlsSyntaxKind.Root;
            return false;
        }

        private static NlsSyntaxKind? MapIrKind(NlsIrKind kind)
        {
            switch (kind)
            {
                case NlsIrKind.Root: return NlsSyntaxKind.Root;
                case NlsIrKind.Function: return NlsSyntaxKind.FunctionDeclaration;
                case NlsIrKind.Parameters: return NlsSyntaxKind.Parameters;
                case NlsIrKind.Parameter: return NlsSyntaxKind.Parameter;
                case NlsIrKind.Block: return NlsSyntaxKind.Block;
                case NlsIrKind.Variable: return NlsSyntaxKind.VariableDeclaration;
                case NlsIrKind.Assignment: return NlsSyntaxKind.Assignment;
                case NlsIrKind.If: return NlsSyntaxKind.IfStatement;
                case NlsIrKind.ElseIf: return NlsSyntaxKind.ElseIfClause;
                case NlsIrKind.Else: return NlsSyntaxKind.ElseClause;
                case NlsIrKind.Return: return NlsSyntaxKind.ReturnStatement;
                case NlsIrKind.Call: return NlsSyntaxKind.CallExpression;
                case NlsIrKind.Identifier: return NlsSyntaxKind.Identifier;
                case NlsIrKind.String: return NlsSyntaxKind.StringLiteral;
                case NlsIrKind.Number: return NlsSyntaxKind.NumberLiteral;
                case NlsIrKind.Boolean: return NlsSyntaxKind.BooleanLiteral;
                case NlsIrKind.Nil: return NlsSyntaxKind.NilLiteral;
                case NlsIrKind.Binary: return NlsSyntaxKind.BinaryExpression;
                case NlsIrKind.Unary: return NlsSyntaxKind.UnaryExpression;
                case NlsIrKind.Member: return NlsSyntaxKind.MemberExpression;
                case NlsIrKind.Expression: return NlsSyntaxKind.ExpressionStatement;
                case NlsIrKind.Comment: return NlsSyntaxKind.Comment;
                case NlsIrKind.Command: return NlsSyntaxKind.CommandStatement;
                case NlsIrKind.Text: return NlsSyntaxKind.TextLine;
                case NlsIrKind.Speaker: return NlsSyntaxKind.SpeakerLine;
                case NlsIrKind.Option: return NlsSyntaxKind.OptionLine;
                case NlsIrKind.Control: return NlsSyntaxKind.ControlLine;
                case NlsIrKind.Blank: return NlsSyntaxKind.BlankLine;
                default: return null;
            }
        }

        // ---------- structural + span checks ----------

        private static void Visit(State state, AnalysisNode node, AnalysisNode? parent, Scope scope)
        {
            if (node.Kind == null)
            {
                // Unknown nodes are already reported by the IR bridge. Stay non-fatal: descend so
                // child locations can still be checked, but never apply kind-specific rules.
                foreach (var child in node.Children)
                {
                    Visit(state, child, node, scope);
                }

                return;
            }

            var kind = node.Kind.Value;

            if (state.Options.AnalyzeSpans)
            {
                CheckSpan(state, node, parent);
            }

            if (state.Options.AnalyzeStructure)
            {
                CheckStructure(state, node, parent);
            }

            switch (kind)
            {
                case NlsSyntaxKind.FunctionDeclaration:
                {
                    if (state.Options.AnalyzeSymbols && state.Profile.AnalyzesSymbols)
                    {
                        Declare(state, scope, node.Text, NlsSemanticDeclarationKind.Function, node.Span);
                    }

                    var functionScope = new Scope(scope);
                    foreach (var child in node.Children)
                    {
                        Visit(state, child, node, functionScope);
                    }

                    return;
                }

                case NlsSyntaxKind.Block when state.Profile.BlockScopedLocals:
                {
                    var blockScope = new Scope(scope);
                    foreach (var child in node.Children)
                    {
                        Visit(state, child, node, blockScope);
                    }

                    return;
                }

                case NlsSyntaxKind.VariableDeclaration:
                {
                    if (state.Options.AnalyzeSymbols && state.Profile.AnalyzesSymbols)
                    {
                        Declare(state, scope, node.Text, NlsSemanticDeclarationKind.Variable, node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.Parameter:
                {
                    if (state.Options.AnalyzeSymbols && state.Profile.AnalyzesSymbols)
                    {
                        // Duplicate parameter detection is owned by the Parameters node, which can
                        // report one diagnostic per duplicated name and forbid the generic path.
                        if (!string.IsNullOrEmpty(node.Text) && node.Text != "...")
                        {
                            Store(scope, node.Text!, NlsSemanticDeclarationKind.Parameter, node.Span);
                        }
                    }

                    break;
                }

                case NlsSyntaxKind.Assignment:
                {
                    if (state.Options.AnalyzeSymbols && state.Profile.AnalyzesSymbols)
                    {
                        var target = node.Children.Count > 0 ? node.Children[0] : null;
                        if (target != null && target.Kind == NlsSyntaxKind.Identifier)
                        {
                            ResolveWrite(state, scope, target.Text, target.Span);
                        }
                    }

                    break;
                }

                case NlsSyntaxKind.CallExpression:
                {
                    if (state.Options.AnalyzeSymbols && state.Profile.AnalyzesSymbols &&
                        IsSimpleIdentifier(node.Text))
                    {
                        ResolveRead(state, scope, node.Text!, node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.Identifier:
                {
                    bool isAssignmentTarget =
                        parent != null &&
                        parent.Kind == NlsSyntaxKind.Assignment &&
                        parent.Children.Count > 0 &&
                        ReferenceEquals(parent.Children[0], node);

                    if (!isAssignmentTarget && state.Options.AnalyzeSymbols && state.Profile.AnalyzesSymbols)
                    {
                        ResolveRead(state, scope, node.Text, node.Span);
                    }

                    break;
                }
            }

            foreach (var child in node.Children)
            {
                Visit(state, child, node, scope);
            }
        }

        private static void CheckStructure(State state, AnalysisNode node, AnalysisNode? parent)
        {
            var kind = node.Kind!.Value;
            switch (kind)
            {
                case NlsSyntaxKind.Root:
                    if (parent != null)
                    {
                        state.Add(
                            NlsAnalysisCodes.RootStructure,
                            NlsSeverity.Error,
                            "Root node must be the document root, not a child of " + Describe(parent.Kind),
                            node.Span);
                    }

                    break;

                case NlsSyntaxKind.FunctionDeclaration:
                {
                    RequireName(state, node, "function");
                    int parameterLists = 0;
                    int blocks = 0;
                    foreach (var child in node.Children)
                    {
                        if (child.Kind == NlsSyntaxKind.Parameters)
                        {
                            parameterLists++;
                        }
                        else if (child.Kind == NlsSyntaxKind.Block)
                        {
                            blocks++;
                        }
                    }

                    if (parameterLists != 1 || blocks != 1)
                    {
                        state.Add(
                            NlsAnalysisCodes.FunctionStructure,
                            NlsSeverity.Warning,
                            "function declaration should contain exactly one Parameters and one Block child (found " +
                            parameterLists + " parameter list(s), " + blocks + " block(s))",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.Parameters:
                {
                    if (parent?.Kind != NlsSyntaxKind.FunctionDeclaration)
                    {
                        state.Add(
                            NlsAnalysisCodes.ParameterStructure,
                            NlsSeverity.Warning,
                            "Parameters node must be a child of a function declaration, not " + Describe(parent?.Kind),
                            node.Span);
                    }

                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var child in node.Children)
                    {
                        if (child.Kind != NlsSyntaxKind.Parameter)
                        {
                            state.Add(
                                NlsAnalysisCodes.ParameterStructure,
                                NlsSeverity.Warning,
                                "Parameters node contains a " + Describe(child.Kind) + " child instead of Parameter",
                                child.Span);
                            continue;
                        }

                        var name = child.Text;
                        if (string.IsNullOrEmpty(name))
                        {
                            continue;
                        }

                        if (name == "...")
                        {
                            continue;
                        }

                        if (!seen.Add(name!))
                        {
                            state.Add(
                                NlsAnalysisCodes.DuplicateParameter,
                                state.Profile.DuplicateParameterIsError ? NlsSeverity.Error : NlsSeverity.Warning,
                                "duplicate parameter '" + name + "' in the same parameter list",
                                child.Span);
                        }
                    }

                    break;
                }

                case NlsSyntaxKind.Parameter:
                {
                    if (parent?.Kind != NlsSyntaxKind.Parameters)
                    {
                        state.Add(
                            NlsAnalysisCodes.ParameterStructure,
                            NlsSeverity.Warning,
                            "Parameter node must be a child of Parameters, not " + Describe(parent?.Kind),
                            node.Span);
                    }

                    if (string.IsNullOrEmpty(node.Text))
                    {
                        state.Add(
                            NlsAnalysisCodes.MissingName,
                            NlsSeverity.Error,
                            "parameter has no name",
                            node.Span);
                    }

                    if (node.Children.Count > 0)
                    {
                        state.Add(
                            NlsAnalysisCodes.LeafStructure,
                            NlsSeverity.Warning,
                            "Parameter node must not have child nodes",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.Block:
                {
                    bool allowedParent =
                        parent != null &&
                        (parent.Kind == NlsSyntaxKind.FunctionDeclaration ||
                         parent.Kind == NlsSyntaxKind.IfStatement ||
                         parent.Kind == NlsSyntaxKind.ElseIfClause ||
                         parent.Kind == NlsSyntaxKind.ElseClause);

                    if (!allowedParent)
                    {
                        state.Add(
                            NlsAnalysisCodes.BlockStructure,
                            NlsSeverity.Warning,
                            "Block node must belong to a function or branch, not " + Describe(parent?.Kind),
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.VariableDeclaration:
                {
                    RequireName(state, node, "variable");
                    if (node.Children.Count > 1)
                    {
                        state.Add(
                            NlsAnalysisCodes.VariableStructure,
                            NlsSeverity.Warning,
                            "variable declaration has " + node.Children.Count + " value children; at most one is supported",
                            node.Span);
                    }

                    foreach (var child in node.Children)
                    {
                        if (!IsExpressionKind(child.Kind))
                        {
                            state.Add(
                                NlsAnalysisCodes.VariableStructure,
                                NlsSeverity.Warning,
                                "variable declaration contains a " + Describe(child.Kind) + " child instead of an expression",
                                child.Span);
                        }
                    }

                    break;
                }

                case NlsSyntaxKind.Assignment:
                {
                    if (node.Children.Count != 2)
                    {
                        state.Add(
                            NlsAnalysisCodes.AssignmentStructure,
                            NlsSeverity.Warning,
                            "assignment should have exactly two children (target, value), found " + node.Children.Count,
                            node.Span);
                    }

                    if (node.Children.Count > 0 && !IsAssignableKind(node.Children[0].Kind))
                    {
                        state.Add(
                            NlsAnalysisCodes.AssignmentStructure,
                            NlsSeverity.Warning,
                            "assignment target is " + Describe(node.Children[0].Kind) + ", expected Identifier or Member",
                            node.Children[0].Span);
                    }

                    break;
                }

                case NlsSyntaxKind.IfStatement:
                {
                    if (node.Children.Count < 2)
                    {
                        state.Add(
                            NlsAnalysisCodes.BranchStructure,
                            NlsSeverity.Warning,
                            "if statement should contain a condition and at least one branch, found " + node.Children.Count + " child node(s)",
                            node.Span);
                    }

                    for (int i = 1; i < node.Children.Count; i++)
                    {
                        var childKind = node.Children[i].Kind;
                        if (childKind != NlsSyntaxKind.Block &&
                            childKind != NlsSyntaxKind.ElseIfClause &&
                            childKind != NlsSyntaxKind.ElseClause)
                        {
                            state.Add(
                                NlsAnalysisCodes.BranchStructure,
                                NlsSeverity.Warning,
                                "if statement branch " + i + " is " + Describe(childKind) +
                                "; expected Block, ElseIfClause or ElseClause",
                                node.Children[i].Span);
                        }
                    }

                    break;
                }

                case NlsSyntaxKind.ElseIfClause:
                {
                    if (node.Children.Count != 2 || node.Children[1].Kind != NlsSyntaxKind.Block)
                    {
                        state.Add(
                            NlsAnalysisCodes.BranchStructure,
                            NlsSeverity.Warning,
                            "elseif clause should contain a condition and exactly one Block",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.ElseClause:
                {
                    if (node.Children.Count != 1 || node.Children[0].Kind != NlsSyntaxKind.Block)
                    {
                        state.Add(
                            NlsAnalysisCodes.BranchStructure,
                            NlsSeverity.Warning,
                            "else clause should contain exactly one Block",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.ReturnStatement:
                {
                    if (node.Children.Count > 1)
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "return statement has " + node.Children.Count + " value children; at most one is supported",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.CallExpression:
                {
                    if (string.IsNullOrEmpty(node.Text))
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "call expression has no callee text",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.BinaryExpression:
                {
                    if (node.Children.Count != 2 || string.IsNullOrEmpty(node.Text))
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "binary expression should have an operator and two operands (found " + node.Children.Count + " child node(s))",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.UnaryExpression:
                {
                    if (node.Children.Count != 1 || string.IsNullOrEmpty(node.Text))
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "unary expression should have an operator and one operand (found " + node.Children.Count + " child node(s))",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.MemberExpression:
                {
                    if (node.Children.Count != 1 || string.IsNullOrEmpty(node.Text))
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "member expression should have member text and one object operand (found " + node.Children.Count + " child node(s))",
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.IndexExpression:
                {
                    if (node.Children.Count != 2)
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "index expression should have two children (target, index), found " + node.Children.Count,
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.ExpressionStatement:
                {
                    if (node.Children.Count != 1)
                    {
                        state.Add(
                            NlsAnalysisCodes.ExpressionStructure,
                            NlsSeverity.Warning,
                            "expression statement should have exactly one expression child, found " + node.Children.Count,
                            node.Span);
                    }

                    break;
                }

                case NlsSyntaxKind.Identifier:
                case NlsSyntaxKind.StringLiteral:
                case NlsSyntaxKind.NumberLiteral:
                case NlsSyntaxKind.BooleanLiteral:
                case NlsSyntaxKind.NilLiteral:
                case NlsSyntaxKind.Comment:
                case NlsSyntaxKind.CommandStatement:
                case NlsSyntaxKind.TextLine:
                case NlsSyntaxKind.SpeakerLine:
                case NlsSyntaxKind.OptionLine:
                case NlsSyntaxKind.ControlLine:
                case NlsSyntaxKind.BlankLine:
                {
                    if (node.Children.Count > 0)
                    {
                        state.Add(
                            NlsAnalysisCodes.LeafStructure,
                            NlsSeverity.Warning,
                            "leaf node " + kind + " must not have child nodes",
                            node.Span);
                    }

                    break;
                }
            }
        }

        private static void CheckSpan(State state, AnalysisNode node, AnalysisNode? parent)
        {
            var span = node.Span;
            if (span.IsUnset)
            {
                state.Add(
                    NlsAnalysisCodes.UnsetSpan,
                    NlsSeverity.Warning,
                    "node " + Describe(node.Kind) + " has no source location (line/column must be >= 1)",
                    span);
                return;
            }

            bool malformed = false;
            if (span.IsMalformed)
            {
                malformed = true;
                state.Add(
                    NlsAnalysisCodes.MalformedSpan,
                    NlsSeverity.Error,
                    "node " + Describe(node.Kind) + " has an inverted span; start must be <= end",
                    span);
            }

            if (span.EndColumn < 1)
            {
                malformed = true;
                state.Add(
                    NlsAnalysisCodes.MalformedSpan,
                    NlsSeverity.Error,
                    "node " + Describe(node.Kind) + " has end column " + span.EndColumn + "; columns are 1-based",
                    span);
            }

            if (span.StartOffset < 0 && span.Length >= 0)
            {
                state.Add(
                    NlsAnalysisCodes.SpanOffset,
                    NlsSeverity.Warning,
                    "node " + Describe(node.Kind) + " records a length without a start offset",
                    span);
            }
            else if (span.StartOffset >= 0 && span.Length < 0)
            {
                state.Add(
                    NlsAnalysisCodes.SpanOffset,
                    NlsSeverity.Warning,
                    "node " + Describe(node.Kind) + " records a start offset without a length",
                    span);
            }

            if (state.Source.HasText && span.StartOffset >= 0 && span.Length >= 0)
            {
                long endOffset = (long)span.StartOffset + span.Length;
                if (span.StartOffset > state.Source.Length || endOffset > state.Source.Length)
                {
                    state.Add(
                        NlsAnalysisCodes.SpanOutOfSource,
                        NlsSeverity.Error,
                        "node " + Describe(node.Kind) + " exceeds the source text (" +
                        span.StartOffset + "+" + span.Length + " > " + state.Source.Length + ")",
                        span);
                }
            }

            if (state.Source.HasText && !malformed)
            {
                bool badLine = span.StartLine < 1 || span.EndLine < 1 ||
                               span.StartLine > state.Source.LineCount ||
                               span.EndLine > state.Source.LineCount;
                bool badColumn = false;
                if (!badLine)
                {
                    badColumn =
                        span.StartColumn > state.Source.LineLength(span.StartLine) + 1 ||
                        span.EndColumn > state.Source.LineLength(span.EndLine) + 1;
                }

                if (badLine || badColumn)
                {
                    state.Add(
                        NlsAnalysisCodes.SpanOutOfSource,
                        NlsSeverity.Error,
                        "node " + Describe(node.Kind) + " line/column range " + span + " is outside the source text",
                        span);
                }
            }

            if (parent != null &&
                TryOffsetRange(span, out long childStart, out long childEnd) &&
                TryOffsetRange(parent.Span, out long parentStart, out long parentEnd) &&
                (childStart < parentStart || childEnd > parentEnd))
            {
                state.Add(
                    NlsAnalysisCodes.ChildSpan,
                    NlsSeverity.Warning,
                    "node " + Describe(node.Kind) + " span is not contained in its " +
                    Describe(parent.Kind) + " parent span",
                    span);
            }
        }

        private static bool TryOffsetRange(NlsSpan span, out long start, out long end)
        {
            if (!span.IsUnset && !span.IsMalformed && span.StartOffset >= 0 && span.Length >= 0)
            {
                start = span.StartOffset;
                end = (long)span.StartOffset + span.Length;
                return true;
            }

            start = 0;
            end = 0;
            return false;
        }

        private static void RequireName(State state, AnalysisNode node, string what)
        {
            if (string.IsNullOrEmpty(node.Text))
            {
                state.Add(
                    NlsAnalysisCodes.MissingName,
                    NlsSeverity.Error,
                    what + " declaration has no name",
                    node.Span);
            }
        }

        private static bool IsExpressionKind(NlsSyntaxKind? kind)
        {
            if (kind == null)
            {
                return false;
            }

            switch (kind.Value)
            {
                case NlsSyntaxKind.Identifier:
                case NlsSyntaxKind.StringLiteral:
                case NlsSyntaxKind.NumberLiteral:
                case NlsSyntaxKind.BooleanLiteral:
                case NlsSyntaxKind.NilLiteral:
                case NlsSyntaxKind.BinaryExpression:
                case NlsSyntaxKind.UnaryExpression:
                case NlsSyntaxKind.MemberExpression:
                case NlsSyntaxKind.IndexExpression:
                case NlsSyntaxKind.CallExpression:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsAssignableKind(NlsSyntaxKind? kind)
        {
            return kind == NlsSyntaxKind.Identifier ||
                   kind == NlsSyntaxKind.MemberExpression ||
                   kind == NlsSyntaxKind.IndexExpression;
        }

        private static bool IsSimpleIdentifier(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            char first = text![0];
            if (!(char.IsLetter(first) || first == '_'))
            {
                return false;
            }

            for (int i = 1; i < text.Length; i++)
            {
                char c = text[i];
                if (!(char.IsLetterOrDigit(c) || c == '_'))
                {
                    return false;
                }
            }

            return true;
        }

        private static string Describe(NlsSyntaxKind? kind)
        {
            return kind == null ? "unknown" : kind.Value.ToString();
        }

        // ---------- symbols ----------

        private sealed class Decl
        {
            public Decl(string name, NlsSemanticDeclarationKind kind, NlsSpan span)
            {
                Name = name;
                Kind = kind;
                Span = span;
            }

            public string Name { get; }

            public NlsSemanticDeclarationKind Kind { get; }

            public NlsSpan Span { get; }
        }

        private sealed class Scope
        {
            public Scope(Scope? parent)
            {
                Parent = parent;
            }

            public Scope? Parent { get; }

            public Dictionary<string, Decl> Declarations { get; } = new Dictionary<string, Decl>(StringComparer.Ordinal);
        }

        private static void Declare(
            State state,
            Scope scope,
            string? name,
            NlsSemanticDeclarationKind kind,
            NlsSpan span)
        {
            if (string.IsNullOrEmpty(name))
            {
                return; // missing names are reported by the structural pass
            }

            if (scope.Declarations.TryGetValue(name!, out var existing))
            {
                state.Add(
                    NlsAnalysisCodes.DuplicateDeclaration,
                    state.Profile.DuplicateDeclarationIsError ? NlsSeverity.Error : NlsSeverity.Warning,
                    kind.ToString().ToLowerInvariant() + " '" + name + "' is already declared in this scope at " +
                    existing.Span,
                    span);
                return;
            }

            scope.Declarations.Add(name!, new Decl(name!, kind, span));
        }

        private static void Store(Scope scope, string name, NlsSemanticDeclarationKind kind, NlsSpan span)
        {
            if (!scope.Declarations.ContainsKey(name))
            {
                scope.Declarations.Add(name, new Decl(name, kind, span));
            }
        }

        private static Decl? Resolve(Scope scope, string? name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            for (var current = scope; current != null; current = current.Parent)
            {
                if (current.Declarations.TryGetValue(name!, out var declaration))
                {
                    return declaration;
                }
            }

            return null;
        }

        private static void ResolveRead(State state, Scope scope, string? name, NlsSpan span)
        {
            if (string.IsNullOrEmpty(name) || state.Profile.IsBuiltin(name))
            {
                return;
            }

            if (Resolve(scope, name!) != null || state.ImplicitGlobals.Contains(name!))
            {
                return;
            }

            NlsSeverity severity;
            if (state.Profile.GmlStyleGlobals)
            {
                severity = state.Options.StrictGlobals ? NlsSeverity.Error : NlsSeverity.Warning;
            }
            else
            {
                severity = NlsSeverity.Info;
            }

            state.Add(
                NlsAnalysisCodes.UndeclaredReference,
                severity,
                "reference to '" + name + "' has no declaration in the analyzed scopes; dynamic/global symbols are not resolved as a complete symbol table",
                span);
        }

        private static void ResolveWrite(State state, Scope scope, string? name, NlsSpan span)
        {
            if (string.IsNullOrEmpty(name) || state.Profile.IsBuiltin(name))
            {
                return;
            }

            if (Resolve(scope, name!) != null || state.ImplicitGlobals.Contains(name!))
            {
                return;
            }

            state.ImplicitGlobals.Add(name!);
            state.Add(
                NlsAnalysisCodes.ImplicitGlobal,
                NlsSeverity.Info,
                "assignment creates dynamic global '" + name + "'; no declaration was found and global state is treated as unknown",
                span);
        }

        // ---------- source map ----------

        private sealed class SourceMap
        {
            private readonly int[] _lineLengths;

            public SourceMap(string? text)
            {
                if (text == null)
                {
                    _lineLengths = Array.Empty<int>();
                    return;
                }

                Length = text.Length;
                var lengths = new List<int> { 0 };
                int index = 0;
                while (index < text.Length)
                {
                    char c = text[index];
                    if (c == '\r')
                    {
                        index++;
                        if (index < text.Length && text[index] == '\n')
                        {
                            index++;
                        }

                        lengths.Add(0);
                    }
                    else if (c == '\n')
                    {
                        index++;
                        lengths.Add(0);
                    }
                    else
                    {
                        lengths[lengths.Count - 1]++;
                        index++;
                    }
                }

                _lineLengths = lengths.ToArray();
            }

            public bool HasText => _lineLengths.Length > 0;

            public int Length { get; private set; }

            public int LineCount => _lineLengths.Length;

            public int LineLength(int line)
            {
                if (line < 1 || line > _lineLengths.Length)
                {
                    return 0;
                }

                return _lineLengths[line - 1];
            }
        }
    }
}
