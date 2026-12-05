using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>Story card kind. DELTARUNE ch5 story is written as a chain of c_* commands (c_speaker / c_msgsetloc / c_walk…),
/// while ch1-ch4 mostly assign global.msg[i] = stringsetloc(...) directly. Both become cards, and laid out in code order they let you read a story segment straight through.</summary>
public enum StoryCardKind
{
    Dialogue,
    Choice,
    Wait,
    Action,
}

/// <summary>One card in a story: a line of dialogue, a choice, a wait or an action command.</summary>
public sealed class StoryCard
{
    public StoryCardKind Kind;
    /// <summary>Line number of this card in the event code (1-based).</summary>
    public int CodeLine;
    /// <summary>Raw command name (Action/Wait/Choice use it to show which command this is).</summary>
    public string Command = "";
    /// <summary>Raw dialogue text (including &#92;F / &#92;E / &amp; control codes); this is what is written back for edit overrides.</summary>
    public string Text = "";
    /// <summary>Readable text after <see cref="VanillaText.Render"/> (real line breaks).</summary>
    public string Player = "";
    /// <summary>lang key (empty string if none, e.g. for choice text).</summary>
    public string Key = "";
    /// <summary>Speaker name (a key into scr_speaker, possibly empty = reuse the previous one).</summary>
    public string Speaker = "";
    /// <summary>Speaker index global.fc (0 = no speaking, no portrait).</summary>
    public int Fc;
    /// <summary>Expression index global.fe.</summary>
    public int Fe = -1;
    /// <summary>Summary of the remaining arguments (shown on Action cards).</summary>
    public string Args = "";
    /// <summary>Full if/else path this card executes under, e.g. "if (con == 1) → else"; empty outside conditions.</summary>
    public string Condition = "";
    /// <summary>Number of nested conditional branches on <see cref="Condition"/> (0 = unconditional).</summary>
    public int ConditionDepth;

    public bool HasFace => Fc > 0 && Fe >= 0;
}

/// <summary>The full card stream parsed from one event (object + event name).</summary>
public sealed class StoryEvent
{
    public string ObjectName = "";
    public string EventName = "";
    public readonly List<StoryCard> Cards = new();
    public int DialogueCount => Cards.Count(c => c.Kind == StoryCardKind.Dialogue);
}

/// <summary>Parse event code into a story card stream. Purely static, no UI dependency, callable directly from self-tests.</summary>
public static class StoryScript
{
    private static readonly Regex SpeakerRx = new("c_speaker\\s*\\(\\s*\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex FaceNextRx = new("c_facenext\\s*\\(\\s*\"([^\"]*)\"\\s*,\\s*\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex MsgSetRx = new("c_msgsetloc\\s*\\(\\s*[^,]+,\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex MsgNextRx = new("c_msgnextloc\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex LegacyRx = new("global\\.msg\\[[^\\]]*\\]\\s*=\\s*(?:stringsetloc|stringsetsubloc)\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex ChoiceRx = new("c_(?:msgchoice|choice)\\w*\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
    private static readonly Regex WaitRx = new("c_(?:wait|delay)\\w*\\s*\\(([^)]*)\\)", RegexOptions.Compiled);
    private static readonly Regex CommandRx = new("^\\s*(c_[A-Za-z0-9_]+)\\s*\\((.*)\\)\\s*;?\\s*$", RegexOptions.Compiled);
    private static readonly Regex ExprRx = new(@"\\E(.)", RegexOptions.Compiled);

    /// <summary>Command prefixes that produce an "action" card; other c_* are treated as noise and skipped (so the view is not all internal commands).</summary>
    private static readonly string[] ActionPrefixes =
    {
        "c_walk", "c_pan", "c_fade", "c_facing", "c_face", "c_var_", "c_scene", "c_shake",
        "c_music", "c_sound", "c_bgm", "c_sfx", "c_battle", "c_anim", "c_emote", "c_jump",
        "c_spin", "c_spawn", "c_destroy", "c_inst", "c_obj", "c_cutscene", "c_effect", "c_set",
    };

    /// <summary>Parse one event's code into a card stream, annotated with the if/else branch each card lives in.</summary>
    public static List<StoryCard> Parse(string? code, FaceMap? faces)
    {
        var cards = ParseCore(code, faces);
        DialogueIr.Annotate(cards, code);
        return cards;
    }

    /// <summary>Card extraction only (no structure annotation); DialogueIr calls this to avoid recursing through Parse.</summary>
    internal static List<StoryCard> ParseCore(string? code, FaceMap? faces)
    {
        var cards = new List<StoryCard>();
        if (string.IsNullOrEmpty(code)) return cards;

        string curSpeaker = "";
        string pendingSpeaker = "";
        int pendingFe = -1;
        var lines = code.Split('\n');

        for (int li = 0; li < lines.Length; li++)
        {
            string t = lines[li].Trim();
            if (t.Length == 0) continue;
            int lineNo = li + 1;

            var sp = SpeakerRx.Match(t);
            if (sp.Success) { curSpeaker = sp.Groups[1].Value; continue; }

            var fn = FaceNextRx.Match(t);
            if (fn.Success)
            {
                pendingSpeaker = fn.Groups[1].Value;
                pendingFe = fn.Groups[2].Value.Length > 0 ? (FaceCodes.ECharOf(fn.Groups[2].Value[0]) ?? -1) : -1;
                continue;
            }

            Match msg = MsgSetRx.Match(t);
            if (!msg.Success) msg = MsgNextRx.Match(t);
            if (!msg.Success) msg = LegacyRx.Match(t);
            if (msg.Success)
            {
                string text = msg.Groups[1].Value;
                string key = msg.Groups[2].Value.Trim();
                string speaker = pendingSpeaker.Length > 0 ? pendingSpeaker : curSpeaker;
                int fe = pendingFe;
                if (fe < 0)
                {
                    var em = ExprRx.Match(text);
                    if (em.Success) fe = FaceCodes.ECharOf(em.Groups[1].Value[0]) ?? -1;
                }
                cards.Add(new StoryCard
                {
                    Kind = StoryCardKind.Dialogue,
                    CodeLine = lineNo,
                    Text = text,
                    Player = VanillaText.Render(text),
                    Key = key,
                    Speaker = speaker,
                    Fc = faces != null ? faces.FcOf(speaker) : 0,
                    Fe = fe,
                });
                pendingSpeaker = "";
                pendingFe = -1;
                continue;
            }

            var ch = ChoiceRx.Match(t);
            if (ch.Success)
            {
                cards.Add(new StoryCard
                {
                    Kind = StoryCardKind.Choice,
                    CodeLine = lineNo,
                    Command = "choice",
                    Text = ch.Groups[1].Value,
                    Player = VanillaText.Render(ch.Groups[1].Value),
                });
                continue;
            }

            var cmd = CommandRx.Match(t);
            if (!cmd.Success) continue;
            string name = cmd.Groups[1].Value;
            string args = cmd.Groups[2].Value.Trim();

            var wait = WaitRx.Match(t);
            if (wait.Success)
            {
                // Consecutive waits are merged into one: when reading a story "a pause" is more useful than "wait 30 frames, wait 12 frames".
                if (cards.Count > 0 && cards[^1].Kind == StoryCardKind.Wait)
                {
                    cards[^1].Args += " + " + args;
                    continue;
                }
                cards.Add(new StoryCard
                {
                    Kind = StoryCardKind.Wait,
                    CodeLine = lineNo,
                    Command = name,
                    Args = args,
                });
                continue;
            }

            if (!ActionPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
            cards.Add(new StoryCard
            {
                Kind = StoryCardKind.Action,
                CodeLine = lineNo,
                Command = name,
                Args = args,
            });
        }

        return cards;
    }

    /// <summary>Readable summary of the card stream (for self-test/logging).</summary>
    public static string Describe(IReadOnlyList<StoryCard>? cards)
    {
        if (cards == null || cards.Count == 0) return "(empty)";
        return string.Join(" ", cards.Select(c => c.Kind switch
        {
            StoryCardKind.Dialogue => "[" + (c.Speaker.Length > 0 ? c.Speaker : "?") + "] " +
                                      (c.Player.Length > 24 ? c.Player[..24] + "…" : c.Player),
            StoryCardKind.Choice => "[choice] " + c.Player,
            StoryCardKind.Wait => "[wait " + c.Args + "]",
            _ => "[" + c.Command + "]",
        }));
    }
}
