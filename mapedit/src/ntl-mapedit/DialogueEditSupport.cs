using System.Text;
using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>
/// One decoded piece of a vanilla dialogue string. Vanilla text is not plain text: a backslash introduces a
/// three-character control code (\F0, \E1, \C2 ...), ^ delays, & breaks the line, | is a gap and % is a page break.
/// Everything that edits dialogue has to know where those codes are so a search/replace can never cut one in half.
/// </summary>
internal enum DialogueTextTokenKind
{
    Text,
    /// <summary>\ plus two characters (the whole control code is kept verbatim).</summary>
    Control,
    /// <summary>&amp; = in-line newline.</summary>
    Newline,
    /// <summary>| = horizontal gap.</summary>
    Gap,
    /// <summary>^x / / = wait.</summary>
    Wait,
    /// <summary>% = page break (Commit refuses it in an override).</summary>
    PageBreak,
    /// <summary>%% , %/ , /% = end of the message.</summary>
    End,
}

internal sealed class DialogueTextToken
{
    public DialogueTextTokenKind Kind { get; init; }
    public string Raw { get; init; } = "";
    public int Start { get; init; }
    public int Length => Raw.Length;
    public bool IsText => Kind == DialogueTextTokenKind.Text;
}

/// <summary>
/// Control-code aware tokenizer / renderer / safe literal replacement for vanilla dialogue.
/// It never evaluates conditions and never writes anything: it only answers "where is plain text" and
/// "how does this string look if the control codes are shown".
/// </summary>
internal static class DialogueControlCodes
{
    /// <summary>Splits a raw dialogue string into plain text runs and layout/control tokens.</summary>
    public static List<DialogueTextToken> Tokenize(string? raw)
    {
        var tokens = new List<DialogueTextToken>();
        if (string.IsNullOrEmpty(raw)) return tokens;
        var text = new StringBuilder();
        int textStart = 0;

        void Flush(int end)
        {
            if (text.Length == 0) return;
            tokens.Add(new DialogueTextToken { Kind = DialogueTextTokenKind.Text, Raw = text.ToString(), Start = textStart });
            text.Clear();
        }

        int i = 0;
        while (i < raw.Length)
        {
            char c = raw[i];
            if (c == '\\')
            {
                Flush(i);
                int len = Math.Min(3, raw.Length - i);
                tokens.Add(new DialogueTextToken { Kind = DialogueTextTokenKind.Control, Raw = raw.Substring(i, len), Start = i });
                i += len;
                textStart = i;
                continue;
            }
            if (c == '^')
            {
                Flush(i);
                int len = Math.Min(2, raw.Length - i);
                tokens.Add(new DialogueTextToken { Kind = DialogueTextTokenKind.Wait, Raw = raw.Substring(i, len), Start = i });
                i += len;
                textStart = i;
                continue;
            }
            if (c == '&')
            {
                Flush(i);
                tokens.Add(new DialogueTextToken { Kind = DialogueTextTokenKind.Newline, Raw = "&", Start = i });
                i++;
                textStart = i;
                continue;
            }
            if (c == '|')
            {
                Flush(i);
                tokens.Add(new DialogueTextToken { Kind = DialogueTextTokenKind.Gap, Raw = "|", Start = i });
                i++;
                textStart = i;
                continue;
            }
            if (c == '/')
            {
                Flush(i);
                int len = i + 1 < raw.Length && (raw[i + 1] == '%') ? 2 : 1;
                var kind = len == 2 ? DialogueTextTokenKind.End : DialogueTextTokenKind.Wait;
                tokens.Add(new DialogueTextToken { Kind = kind, Raw = raw.Substring(i, len), Start = i });
                i += len;
                textStart = i;
                continue;
            }
            if (c == '%')
            {
                Flush(i);
                int len = i + 1 < raw.Length && (raw[i + 1] == '%' || raw[i + 1] == '/') ? 2 : 1;
                var kind = len == 2 ? DialogueTextTokenKind.End : DialogueTextTokenKind.PageBreak;
                tokens.Add(new DialogueTextToken { Kind = kind, Raw = raw.Substring(i, len), Start = i });
                i += len;
                textStart = i;
                continue;
            }
            if (text.Length == 0) textStart = i;
            text.Append(c);
            i++;
        }
        Flush(raw.Length);
        return tokens;
    }

    /// <summary>Shows the control codes instead of executing them, so the preview never hides a code the author should see.</summary>
    public static string Visible(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder();
        foreach (var token in Tokenize(raw))
        {
            // ASCII markers, not unicode symbols: the UI font does not contain ⏎ / ⌦ on every Windows install,
            // and a missing glyph would show a box where an author needs to see a page break.
            sb.Append(token.Kind switch
            {
                DialogueTextTokenKind.Text => token.Raw,
                DialogueTextTokenKind.Control => "[" + token.Raw + "]",
                DialogueTextTokenKind.Newline => "[&]",
                DialogueTextTokenKind.Gap => "[|]",
                DialogueTextTokenKind.Wait => "[wait]",
                DialogueTextTokenKind.PageBreak => "[page]",
                DialogueTextTokenKind.End => "[end]",
                _ => token.Raw,
            });
        }
        return sb.ToString();
    }

    /// <summary>A compact count of the non-text tokens, e.g. "\F0×1, \E0×1, ⏎×2".</summary>
    public static string CodesSummary(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var counts = new List<(string Raw, int Count)>();
        foreach (var token in Tokenize(raw))
        {
            if (token.IsText) continue;
            // Layout tokens share friendly symbols with Visible(), so the summary is readable without decoding & | %.
            string label = token.Kind switch
            {
                DialogueTextTokenKind.Newline => "&",
                DialogueTextTokenKind.Gap => "|",
                DialogueTextTokenKind.Wait => "wait",
                DialogueTextTokenKind.PageBreak => "%",
                DialogueTextTokenKind.End => "end",
                _ => token.Raw,
            };
            int at = counts.FindIndex(x => string.Equals(x.Raw, label, StringComparison.Ordinal));
            if (at >= 0) counts[at] = (counts[at].Raw, counts[at].Count + 1);
            else counts.Add((label, 1));
        }
        return string.Join(", ", counts.Select(x => x.Raw + "×" + x.Count));
    }

    public static bool HasPageBreak(string? raw)
    {
        foreach (var token in Tokenize(raw))
            if (token.Kind == DialogueTextTokenKind.PageBreak) return true;
        return false;
    }

    public static bool IsControlOnly(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return false;
        foreach (var token in Tokenize(raw))
            if (token.IsText && token.Raw.Trim().Length > 0) return false;
        return true;
    }

    /// <summary>
    /// A literal search must not contain a control code: replacing "\F0" would change the speaker, and a match
    /// spanning a control boundary is not a plain-text match. Returns null when the find text is safe.
    /// </summary>
    public static string? FindProblem(string? find)
    {
        if (string.IsNullOrEmpty(find)) return "Type the text to find.";
        if (find.Contains('%')) return "% is the page break and cannot be part of a find/replace.";
        if (find.Contains('\\')) return "The find text cannot contain a control code. Search for the visible letters instead.";
        if (find.IndexOfAny(new[] { '^', '&', '|', '/' }) >= 0)
            return "The find text cannot contain layout codes (^ & | /). Search for the visible letters instead.";
        return null;
    }

    /// <summary>
    /// The replacement is written into an override text, which Commit refuses to save with a % page break.
    /// A backslash must be followed by its two characters; otherwise it would create a broken control code.
    /// </summary>
    public static string? ReplacementProblem(string? replacement)
    {
        var s = replacement ?? "";
        if (s.Contains('%')) return "The replacement cannot contain % (the page break is not allowed in an override).";
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\') continue;
            if (i + 2 >= s.Length) return "The replacement ends with an incomplete control code: a backslash must be followed by two characters.";
            i += 2;
        }
        return null;
    }

    /// <summary>
    /// Replaces only plain-text runs. Control codes are copied verbatim, so a match never consumes one and a
    /// control code is never deleted even when the literal text around it disappears.
    /// </summary>
    public static string Replace(string? raw, string find, string replacement, bool caseSensitive, out int matches, out int skipped)
    {
        matches = 0;
        skipped = 0;
        if (string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(find)) return raw ?? "";
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var sb = new StringBuilder();
        foreach (var token in Tokenize(raw))
        {
            if (!token.IsText)
            {
                sb.Append(token.Raw);
                continue;
            }
            int pos = 0;
            while (pos <= token.Raw.Length - find.Length)
            {
                int hit = token.Raw.IndexOf(find, pos, comparison);
                if (hit < 0) break;
                sb.Append(token.Raw, pos, hit - pos);
                sb.Append(replacement);
                matches++;
                pos = hit + find.Length;
            }
            sb.Append(token.Raw, pos, token.Raw.Length - pos);
        }
        // Occurrences that exist in the flat string but not inside a text run crossed a control code (or were
        // themselves a control code); report them instead of silently pretending every match was replaced.
        skipped = Math.Max(0, Count(raw, find, comparison) - matches);
        return sb.ToString();
    }

    private static int Count(string raw, string find, StringComparison comparison)
    {
        if (find.Length == 0) return 0;
        int count = 0, pos = 0;
        while (pos <= raw.Length - find.Length)
        {
            int hit = raw.IndexOf(find, pos, comparison);
            if (hit < 0) break;
            count++;
            pos = hit + find.Length;
        }
        return count;
    }
}

/// <summary>Flags referenced by a dialogue condition, e.g. global.flag[12] -> "flag[12]".</summary>
internal static class DialogueFlagScan
{
    private static readonly Regex FlagRx = new(
        @"(?<![\w.])(?:global\.)?flag\s*\[\s*([A-Za-z0-9_.]+)\s*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static List<string> Extract(string? condition)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(condition)) return result;
        foreach (Match m in FlagRx.Matches(condition))
        {
            var name = "flag[" + m.Groups[1].Value + "]";
            if (!result.Contains(name)) result.Add(name);
        }
        return result;
    }

    public static string Summary(string? condition) => string.Join(" ", Extract(condition));
}

/// <summary>One dialogue row as the replace engine sees it: original text plus the optional override.</summary>
internal sealed class DialogueTextLine
{
    public string Key { get; init; } = "";
    public string ObjectName { get; init; } = "";
    public string EventName { get; init; } = "";
    public string Condition { get; init; } = "";
    public string Flags { get; init; } = "";
    /// <summary>The vanilla source text (with control codes).</summary>
    public string Original { get; init; } = "";
    /// <summary>The text the author would actually ship; empty means "use the original".</summary>
    public string Override { get; init; } = "";

    public string Effective => string.IsNullOrEmpty(Override) ? Original : Override;
}

internal sealed class DialogueReplaceRequest
{
    public string Find { get; init; } = "";
    public string Replacement { get; init; } = "";
    public bool CaseSensitive { get; init; }
}

internal sealed class DialogueReplaceMatch
{
    public string Key { get; init; } = "";
    public string ObjectName { get; init; } = "";
    public string EventName { get; init; } = "";
    public string Condition { get; init; } = "";
    public string Flags { get; init; } = "";
    public string Before { get; init; } = "";
    public string After { get; init; } = "";
    public int Matches { get; init; }
    public int Skipped { get; init; }
    public string Note { get; init; } = "";
    public string BeforeVisible => DialogueControlCodes.Visible(Before);
    public string AfterVisible => DialogueControlCodes.Visible(After);
}

internal sealed class DialogueReplacePreview
{
    public List<DialogueReplaceMatch> Matches { get; init; } = new();
    public int Scanned { get; init; }
    public int SkippedRows { get; init; }
    public int SkippedOccurrences { get; init; }
    public string Problem { get; init; } = "";
    public bool HasChanges => Problem.Length == 0 && Matches.Count > 0;

    public string Describe()
    {
        if (Problem.Length > 0) return Problem;
        if (Matches.Count == 0) return SkippedRows > 0
            ? "No replaceable row: " + SkippedRows + " row(s) contain a % page break and were skipped."
            : "No match.";
        var sb = new StringBuilder();
        int n = Matches.Sum(m => m.Matches);
        sb.Append(Matches.Count).Append(" row(s), ").Append(n).Append(" replacement(s)");
        if (SkippedRows > 0 || SkippedOccurrences > 0)
        {
            sb.Append("; skipped ");
            if (SkippedRows > 0) sb.Append(SkippedRows).Append(" row(s) with a page break");
            if (SkippedRows > 0 && SkippedOccurrences > 0) sb.Append(" and ");
            if (SkippedOccurrences > 0) sb.Append(SkippedOccurrences).Append(" occurrence(s) crossing a control code");
        }
        return sb.ToString();
    }
}

/// <summary>
/// Computes what a literal replace would do before anything is written. Rows whose effective text contains a
/// page break are skipped (the override validation refuses them), and rows keep their key/condition untouched.
/// </summary>
internal static class DialogueReplaceEngine
{
    public static DialogueReplacePreview Preview(IEnumerable<DialogueTextLine> lines, DialogueReplaceRequest request)
    {
        var preview = new List<DialogueReplaceMatch>();
        int scanned = 0, skippedRows = 0, skippedOccurrences = 0;
        // A blank override means "no override" in this project, so replacing text with nothing could preview as a
        // change and then silently write no change at all. Refuse it instead of pretending.
        if (string.IsNullOrEmpty(request.Replacement))
            return new DialogueReplacePreview
            {
                Problem = "The replacement cannot be empty: a blank override means no override, so nothing would be saved. Type the replacement text, or clear the row instead.",
            };
        string problem = DialogueControlCodes.FindProblem(request.Find)
                         ?? DialogueControlCodes.ReplacementProblem(request.Replacement)
                         ?? "";
        if (problem.Length > 0)
            return new DialogueReplacePreview { Problem = problem, Scanned = 0 };

        foreach (var line in lines)
        {
            scanned++;
            var before = line.Effective;
            if (DialogueControlCodes.HasPageBreak(before))
            {
                skippedRows++;
                skippedOccurrences += CountRaw(before, request);
                continue;
            }
            var after = DialogueControlCodes.Replace(before, request.Find, request.Replacement, request.CaseSensitive, out int matches, out int skipped);
            skippedOccurrences += skipped;
            if (matches == 0) continue;
            if (string.Equals(before, after, StringComparison.Ordinal)) continue;
            preview.Add(new DialogueReplaceMatch
            {
                Key = line.Key,
                ObjectName = line.ObjectName,
                EventName = line.EventName,
                Condition = line.Condition,
                Flags = line.Flags.Length > 0 ? line.Flags : DialogueFlagScan.Summary(line.Condition),
                Before = before,
                After = after,
                Matches = matches,
                Skipped = skipped,
                Note = skipped > 0 ? skipped + " match(es) crossed a control code and were left alone" : "",
            });
        }
        return new DialogueReplacePreview
        {
            Matches = preview,
            Scanned = scanned,
            SkippedRows = skippedRows,
            SkippedOccurrences = skippedOccurrences,
        };
    }

    private static int CountRaw(string? raw, DialogueReplaceRequest request)
    {
        if (string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(request.Find)) return 0;
        var comparison = request.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int count = 0, pos = 0;
        while (pos <= raw.Length - request.Find.Length)
        {
            int hit = raw.IndexOf(request.Find, pos, comparison);
            if (hit < 0) break;
            count++;
            pos = hit + request.Find.Length;
        }
        return count;
    }
}
