using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>剧本卡片类型。DELTARUNE 的 ch5 剧情写成一串 c_* 命令（c_speaker / c_msgsetloc / c_walk…），
/// ch1-ch4 则多是直接 global.msg[i] = stringsetloc(...)。两种都归成卡片，按代码顺序排开就能通读一段剧情。</summary>
public enum StoryCardKind
{
    Dialogue,
    Choice,
    Wait,
    Action,
}

/// <summary>剧本里的一张卡片：一句台词、一个选项、一次等待或一个动作命令。</summary>
public sealed class StoryCard
{
    public StoryCardKind Kind;
    /// <summary>该卡在事件代码里的行号（1 起）。</summary>
    public int CodeLine;
    /// <summary>原始命令名（Action/Wait/Choice 用来显示是什么命令）。</summary>
    public string Command = "";
    /// <summary>台词原文（含 &#92;F / &#92;E / &amp; 等控制码），编辑覆盖时写回去的是它。</summary>
    public string Text = "";
    /// <summary>已经过 <see cref="VanillaText.Render"/> 的可读文本（换行是真换行）。</summary>
    public string Player = "";
    /// <summary>lang key（没有就是空串，比如选项文本）。</summary>
    public string Key = "";
    /// <summary>说话人名字（scr_speaker 里的 key，可能是空串 = 沿用上一个）。</summary>
    public string Speaker = "";
    /// <summary>说话人编号 global.fc（0 = 不说话、不画头像）。</summary>
    public int Fc;
    /// <summary>表情编号 global.fe。</summary>
    public int Fe = -1;
    /// <summary>其余参数摘要（Action 卡显示用）。</summary>
    public string Args = "";

    public bool HasFace => Fc > 0 && Fe >= 0;
}

/// <summary>一个事件（对象 + 事件名）解析出来的整段卡片流。</summary>
public sealed class StoryEvent
{
    public string ObjectName = "";
    public string EventName = "";
    public readonly List<StoryCard> Cards = new();
    public int DialogueCount => Cards.Count(c => c.Kind == StoryCardKind.Dialogue);
}

/// <summary>把事件代码解析成剧本卡片流。纯静态、无 UI 依赖，自测可直接调。</summary>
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

    /// <summary>会产出一张「动作」卡的命令前缀；其余 c_* 视作噪音跳过（避免一屏全是内部命令）。</summary>
    private static readonly string[] ActionPrefixes =
    {
        "c_walk", "c_pan", "c_fade", "c_facing", "c_face", "c_var_", "c_scene", "c_shake",
        "c_music", "c_sound", "c_bgm", "c_sfx", "c_battle", "c_anim", "c_emote", "c_jump",
        "c_spin", "c_spawn", "c_destroy", "c_inst", "c_obj", "c_cutscene", "c_effect", "c_set",
    };

    /// <summary>把一个事件代码解析成卡片流。<paramref name="faces"/> 用来把说话人名字换成 fc（没有就只留名字）。</summary>
    public static List<StoryCard> Parse(string? code, FaceMap? faces)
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
                // 连续的等待合并成一张，读剧本时「停一下」比「停 30 帧、停 12 帧」有用。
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

    /// <summary>卡片流的可读摘要（自测/日志用）。</summary>
    public static string Describe(IReadOnlyList<StoryCard>? cards)
    {
        if (cards == null || cards.Count == 0) return "(空)";
        return string.Join(" ", cards.Select(c => c.Kind switch
        {
            StoryCardKind.Dialogue => "[" + (c.Speaker.Length > 0 ? c.Speaker : "?") + "] " +
                                      (c.Player.Length > 24 ? c.Player[..24] + "…" : c.Player),
            StoryCardKind.Choice => "[选项] " + c.Player,
            StoryCardKind.Wait => "[等 " + c.Args + "]",
            _ => "[" + c.Command + "]",
        }));
    }
}
