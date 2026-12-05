using System.Text;

namespace NtlMapEdit;

/// <summary>What a dialogue IR node represents in the source structure.</summary>
public enum DialogueIrNodeKind
{
    Root,
    If,
    ElseIf,
    Else,
    Loop,
    With,
    Try,
    Block,
}

/// <summary>One command/raw line inside a branch (the card is null for an unparsed dialogue-looking line).</summary>
public sealed class DialogueIrStatement
{
    /// <summary>1-based line number in the decompiled code.</summary>
    public int Line;
    /// <summary>Original line text (before trimming), kept so the IR remains inspectable.</summary>
    public string Raw = "";
    public StoryCard? Card;
}
/// <summary>One structural branch in the IR. Root is the whole event; If/ElseIf/Else are the conditional branches dialogue lives in.</summary>
public sealed class DialogueIrBranch
{
    public DialogueIrNodeKind Kind;
    /// <summary>Display label, e.g. "if (con == 1)", "else if (x)", "else".</summary>
    public string Label = "";
    /// <summary>Raw condition for If/ElseIf; empty for Else.</summary>
    public string Condition = "";
    public int StartLine;
    public int EndLine;
    public int Depth;
    public DialogueIrBranch? Parent;
    public readonly List<DialogueIrBranch> Branches = new();
    public readonly List<DialogueIrStatement> Statements = new();

    public IEnumerable<StoryCard> Cards
    {
        get
        {
            foreach (var s in Statements)
                if (s.Card != null) yield return s.Card;
        }
    }
}

/// <summary>
/// Lossless dialogue IR: keeps the original code, the ordered card stream, the if/else structure and raw fragments.
/// It is deliberately additive: StoryScript.Parse still owns card extraction, so existing editing and the card layout do
/// not change; this layer only explains which branch a card belongs to.
/// </summary>
public sealed class DialogueIrDocument
{
    public string Source { get; }
    public DialogueIrBranch Root { get; }
    public IReadOnlyList<StoryCard> Cards { get; }
    /// <summary>Dialogue-looking lines that produced no card (unknown command / unparsable argument); kept verbatim.</summary>
    public IReadOnlyList<string> Unparsed { get; }
    public int BranchCount { get; }
    public int ConditionalCardCount { get; }

    private readonly Dictionary<StoryCard, DialogueIrBranch> _branchOf;

    internal DialogueIrDocument(string source, DialogueIrBranch root, IReadOnlyList<StoryCard> cards,
        IReadOnlyList<string> unparsed, Dictionary<StoryCard, DialogueIrBranch> branchOf)
    {
        Source = source;
        Root = root;
        Cards = cards;
        Unparsed = unparsed;
        _branchOf = branchOf;
        int branches = 0;
        int conditional = 0;
        foreach (var b in FlattenBranches())
        {
            branches++;
            foreach (var s in b.Statements)
                if (s.Card != null && b.Kind != DialogueIrNodeKind.Root) conditional++;
        }
        BranchCount = branches;
        ConditionalCardCount = conditional;
    }

    /// <summary>The original decompiled text, byte-for-byte (the IR never rewrites vanilla code).</summary>
    public string Reconstruct() => Source;

    public DialogueIrBranch? BranchOf(StoryCard card) => _branchOf.TryGetValue(card, out var b) ? b : null;

    public IEnumerable<DialogueIrBranch> FlattenBranches()
    {
        var stack = new Stack<DialogueIrBranch>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var b = stack.Pop();
            if (b.Kind != DialogueIrNodeKind.Root) yield return b;
            for (int i = b.Branches.Count - 1; i >= 0; i--) stack.Push(b.Branches[i]);
        }
    }

    /// <summary>Small readable outline used by tests and logs (not shown in the editor).</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append("dialogue IR: ").Append(Cards.Count).Append(" cards, ")
          .Append(BranchCount).Append(" branches, ")
          .Append(ConditionalCardCount).Append(" conditional cards");
        foreach (var card in Cards)
        {
            var b = BranchOf(card);
            sb.Append('\n').Append("  line ").Append(card.CodeLine).Append("  ");
            if (b != null && b.Kind != DialogueIrNodeKind.Root)
                sb.Append('[').Append(b.Label).Append("] ");
            sb.Append(card.Kind).Append("  ").Append(card.Key);
        }
        return sb.ToString();
    }
}

/// <summary>
/// Builds a DialogueIrDocument from decompiled event code. The structure scanner mirrors VanillaCode's condition stack
/// (if / else-if / else + brace depth + pending single-statement bodies), but never evaluates conditions: it keeps their
/// text, so mutually exclusive branches stay distinct instead of being flattened into one linear reading.
/// </summary>
public static class DialogueIr
{
    private sealed class Frame
    {
        public DialogueIrNodeKind Kind;
        public DialogueIrBranch? Branch;
        public int CondDepth;
        public int BodyDepth = -1;
        public bool Pending;
        public bool HasBody => BodyDepth >= 0;
    }

    public static DialogueIrDocument Parse(string? code, FaceMap? faces = null)
    {
        var cards = StoryScript.ParseCore(code, faces);
        return Build(code, cards);
    }

    /// <summary>Annotates an existing card stream (called by StoryScript.Parse so every consumer gets branch labels).</summary>
    public static void Annotate(IReadOnlyList<StoryCard> cards, string? code) => Build(code, cards);

    private static DialogueIrDocument Build(string? code, IReadOnlyList<StoryCard> cards)
    {
        string source = code ?? "";
        var root = new DialogueIrBranch { Kind = DialogueIrNodeKind.Root, Label = "", StartLine = 0 };
        var branchOf = new Dictionary<StoryCard, DialogueIrBranch>();
        var unparsed = new List<string>();
        if (source.Length == 0)
        {
            AnnotateCards(cards, branchOf);
            return new DialogueIrDocument(source, root, cards, unparsed, branchOf);
        }

        var cardsByLine = new Dictionary<int, List<StoryCard>>();
        foreach (var c in cards)
        {
            if (!cardsByLine.TryGetValue(c.CodeLine, out var list))
                cardsByLine[c.CodeLine] = list = new List<StoryCard>();
            list.Add(c);
        }

        var lines = source.Split('\n');
        var stack = new List<Frame>();
        Frame? lastClosed = null;
        int depth = 0;
        int lineNo = 0;

        DialogueIrBranch Current()
        {
            for (int i = stack.Count - 1; i >= 0; i--)
                if (stack[i].Branch != null) return stack[i].Branch!;
            return root;
        }

        // An if header without a brace may be followed by another condition line. The outer frame then has to adopt the
        // next block's body depth, exactly like VanillaCode.ParseText, so a closing brace pops both frames.
        void AdoptPending()
        {
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                var f = stack[i];
                if (f.Pending && !f.HasBody) { f.Pending = false; f.BodyDepth = depth + 1; }
                else break;
            }
        }

        DialogueIrBranch AddBranch(DialogueIrNodeKind kind, string label, string condition, int lineNo, DialogueIrBranch parent)
        {
            var b = new DialogueIrBranch
            {
                Kind = kind,
                Label = label,
                Condition = condition,
                StartLine = lineNo,
                EndLine = lineNo,
                Depth = parent.Depth + 1,
                Parent = parent,
            };
            parent.Branches.Add(b);
            return b;
        }

        void CloseToDepth()
        {
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                var f = stack[i];
                if (f.BodyDepth > depth)
                {
                    if (f.Branch != null)
                    {
                        f.Branch.EndLine = Math.Max(f.Branch.StartLine, lineNo);
                        lastClosed = f;
                    }
                    stack.RemoveAt(i);
                }
            }
        }

        void AddStatement(string raw, int lineNo, StoryCard? card)
        {
            var target = Current();
            target.Statements.Add(new DialogueIrStatement { Line = lineNo, Raw = raw, Card = card });
            if (card != null) branchOf[card] = target;
        }

        for (int idx = 0; idx < lines.Length; idx++)
        {
            lineNo = idx + 1;
            string raw = lines[idx].TrimEnd('\r');
            string t = StripComment(StripStrings(raw)).Trim();
            if (t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal)) continue;

            // Leading closing braces close frames; the rest of the line may be an else.
            while (t.Length > 0 && t[0] == '}')
            {
                depth = Math.Max(0, depth - 1);
                CloseToDepth();
                int cut = raw.IndexOf('}');
                raw = cut >= 0 ? raw[(cut + 1)..].TrimStart() : "";
                t = StripComment(StripStrings(raw)).Trim();
            }
            if (t.Length == 0) continue;

            if (t == "{")
            {
                depth++;
                bool adopted = false;
                for (int i = stack.Count - 1; i >= 0; i--)
                {
                    var f = stack[i];
                    if (f.Pending && !f.HasBody) { f.Pending = false; f.BodyDepth = depth; adopted = true; break; }
                }
                if (!adopted)
                    stack.Add(new Frame { Kind = DialogueIrNodeKind.Block, Branch = null, CondDepth = depth - 1, BodyDepth = depth });
                continue;
            }

            if (t.StartsWith("if (", StringComparison.Ordinal) || t.StartsWith("if(", StringComparison.Ordinal))
            {
                string header = raw.Trim();
                string cond = ExtractParen(header, header.IndexOf('('));
                AdoptPending();
                var b = AddBranch(DialogueIrNodeKind.If, "if (" + cond + ")", cond, lineNo, Current());
                var f = new Frame { Kind = DialogueIrNodeKind.If, Branch = b, CondDepth = depth, Pending = !t.Contains('{') };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; f.Pending = false; }
                lastClosed = null;
                continue;
            }

            if (t.StartsWith("else if (", StringComparison.Ordinal) || t.StartsWith("else if(", StringComparison.Ordinal))
            {
                string header = raw.Trim();
                string cond = ExtractParen(header, header.IndexOf('('));
                AdoptPending();
                var prev = LastIfFrame(stack, lastClosed, depth);
                var parent = prev?.Branch?.Parent ?? Current();
                var b = AddBranch(DialogueIrNodeKind.ElseIf, "else if (" + cond + ")", cond, lineNo, parent);
                var f = new Frame { Kind = DialogueIrNodeKind.ElseIf, Branch = b, CondDepth = depth, Pending = !t.Contains('{') };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; f.Pending = false; }
                lastClosed = null;
                continue;
            }

            if (t == "else" || t.StartsWith("else {", StringComparison.Ordinal) || t.StartsWith("else{", StringComparison.Ordinal))
            {
                AdoptPending();
                var prev = LastIfFrame(stack, lastClosed, depth);
                var parent = prev?.Branch?.Parent ?? Current();
                var b = AddBranch(DialogueIrNodeKind.Else, "else", "", lineNo, parent);
                var f = new Frame { Kind = DialogueIrNodeKind.Else, Branch = b, CondDepth = depth, Pending = !t.Contains('{') };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; f.Pending = false; }
                lastClosed = null;
                continue;
            }

            // Loops / with / try / switch are structural only: their braces stay balanced, but they do not become
            // dialogue branches (the task is conditional dialogue branches, not loop unrolling).
            if (t.StartsWith("with (", StringComparison.Ordinal) || t.StartsWith("with(", StringComparison.Ordinal)
                || t.StartsWith("for (", StringComparison.Ordinal) || t.StartsWith("while (", StringComparison.Ordinal)
                || t.StartsWith("repeat (", StringComparison.Ordinal) || t.StartsWith("switch (", StringComparison.Ordinal)
                || t == "try" || t.StartsWith("try {", StringComparison.Ordinal))
            {
                AdoptPending();
                var kind = t.StartsWith("with", StringComparison.Ordinal) ? DialogueIrNodeKind.With
                    : t.StartsWith("try", StringComparison.Ordinal) ? DialogueIrNodeKind.Try
                    : DialogueIrNodeKind.Loop;
                var f = new Frame { Kind = kind, Branch = null, CondDepth = depth, Pending = !t.Contains('{') };
                stack.Add(f);
                if (t.Contains('{')) { depth++; f.BodyDepth = depth; f.Pending = false; }
                lastClosed = null;
                continue;
            }

            // Ordinary statement: attach every card parsed from this line, and keep dialogue-looking raw lines that
            // produced no card (unknown c_* command / unsupported argument shape).
            if (cardsByLine.TryGetValue(lineNo, out var lineCards))
            {
                foreach (var card in lineCards) AddStatement(raw, lineNo, card);
            }
            else if (LooksDialogueLike(t))
            {
                AddStatement(raw, lineNo, null);
                unparsed.Add(raw.Trim());
            }

            // A pending "if (...) statement;" body ends with this line.
            while (stack.Count > 0)
            {
                var top = stack[^1];
                if (!top.Pending || top.HasBody) break;
                if (top.Branch != null) { top.Branch.EndLine = Math.Max(top.Branch.StartLine, lineNo); lastClosed = top; }
                stack.RemoveAt(stack.Count - 1);
            }
        }

        foreach (var f in stack)
            if (f.Branch != null) f.Branch.EndLine = Math.Max(f.Branch.StartLine, lines.Length);

        AnnotateCards(cards, branchOf);
        return new DialogueIrDocument(source, root, cards, unparsed, branchOf);
    }

    private static void AnnotateCards(IReadOnlyList<StoryCard> cards, Dictionary<StoryCard, DialogueIrBranch> branchOf)
    {
        foreach (var card in cards)
        {
            if (!branchOf.TryGetValue(card, out var b) || b.Kind == DialogueIrNodeKind.Root)
            {
                card.Condition = "";
                card.ConditionDepth = 0;
                continue;
            }
            var labels = new List<string>();
            var cur = b;
            while (cur != null && cur.Kind != DialogueIrNodeKind.Root)
            {
                labels.Add(cur.Label);
                cur = cur.Parent;
            }
            labels.Reverse();
            card.Condition = string.Join(" → ", labels);
            card.ConditionDepth = labels.Count;
        }
    }

    private static Frame? LastIfFrame(List<Frame> stack, Frame? lastClosed, int depth)
    {
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            var f = stack[i];
            if (f.CondDepth == depth && (f.Kind == DialogueIrNodeKind.If || f.Kind == DialogueIrNodeKind.ElseIf))
                return f;
        }
        if (lastClosed != null && lastClosed.CondDepth == depth)
            return lastClosed;
        return null;
    }

    private static bool LooksDialogueLike(string t)
    {
        return t.Contains("msg", StringComparison.OrdinalIgnoreCase)
            || t.Contains("stringset", StringComparison.OrdinalIgnoreCase)
            || t.Contains("c_choice", StringComparison.OrdinalIgnoreCase)
            || t.Contains("dialogue", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractParen(string s, int openIdx)
    {
        if (openIdx < 0) return "";
        int depth = 0;
        char quote = '\0';
        var sb = new StringBuilder();
        for (int i = openIdx; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < s.Length) { sb.Append(c).Append(s[++i]); continue; }
                if (c == quote) quote = '\0';
                sb.Append(c);
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                sb.Append(c);
                continue;
            }
            if (c == '(') { depth++; if (depth == 1) continue; }
            else if (c == ')') { depth--; if (depth == 0) break; }
            if (depth >= 1) sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string StripComment(string s)
    {
        int idx = s.IndexOf("//", StringComparison.Ordinal);
        return idx >= 0 ? s[..idx] : s;
    }

    private static string StripStrings(string s)
    {
        if (!s.Contains('"') && !s.Contains('\'')) return s;
        var sb = new StringBuilder(s.Length);
        char quote = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < s.Length) i++;
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'') { quote = c; continue; }
            sb.Append(c);
        }
        return sb.ToString();
    }
}

