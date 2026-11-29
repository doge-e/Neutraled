using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Static reconstruction of vanilla dialogue face portraits.
///
/// Mechanics (from the obj_writer / obj_face source):
///  · In the text, `\F&lt;X&gt;` sets <c>global.fc</c> (speaker) and `\E&lt;X&gt;` sets <c>global.fe</c> (expression);
///  · Both states **carry over between lines**: a line with no control code keeps the previous values;
///  · <c>obj_face</c>'s Draw event picks the sprite and subimage from (fc, fe).
/// So scanning the control codes line by line in code order, then parsing obj_face's Draw, is enough to give every dialogue line a face.
///
/// The table is parsed from **the obj_face code of the current data.win**, not hard-coded — the five chapters differ (ch1 goes to fc=20, ch5 to fc=25),
/// and a future vanilla update will not require changes here either.
/// </summary>
public static class FaceCodes
{
    /// <summary>Scans a piece of text for \F / \E control codes by obj_writer's rules and updates fc/fe.</summary>
    public static void Scan(string? text, ref int fc, ref int fe)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0; i + 2 < text.Length + 1 && i < text.Length; i++)
        {
            if (text[i] != '\\') continue;
            if (i + 2 >= text.Length) break;
            char kind = text[i + 1];
            char arg = text[i + 2];
            if (kind == 'F')
            {
                int? v = FCharOf(arg);
                if (v != null) fc = v.Value;
            }
            else if (kind == 'E')
            {
                int? v = ECharOf(arg);
                if (v != null) fe = v.Value;
            }
            i += 2;
        }
    }

    /// <summary>\F character → global.fc (copied verbatim from obj_writer.gml's mapping table).</summary>
    public static int? FCharOf(char c) => c switch
    {
        '0' => 0, 'S' => 1, 'R' => 2, 'N' => 3, 'T' => 4, 'L' => 5, 's' => 6,
        'U' => 9, 'A' => 10, 'a' => 11, 'B' => 12, 'r' => 15, 'u' => 18, 'K' => 20, 'Q' => 21,
        _ => null,
    };

    /// <summary>\E character → global.fe: digits 0-9, uppercase A-Z = 10-35, lowercase a-z = 36-61.</summary>
    public static int? ECharOf(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'A' && c <= 'Z') return c - 55;
        if (c >= 'a' && c <= 'z') return c - 61;
        return null;
    }
}

/// <summary>How the face is drawn for one speaker (fc).</summary>
public sealed class FaceSlot
{
    /// <summary>true = one sprite + subimage number = expression (in the code, <c>face_index = global.fe</c>).</summary>
    public bool BySubImage;
    /// <summary>Default sprite index (used when there is no per-expression sprite).</summary>
    public int Sprite = -1;
    /// <summary>Expression → sprite index (in the code, <c>if (global.fe == N) face = X;</c>).</summary>
    public readonly Dictionary<int, int> PerExpr = new();
    /// <summary>
    /// **Additional layers** of this speaker's face (other sprites drawn in the same fc branch, deduplicated in order of appearance).
    /// Example: besides the face, Toriel also has <c>spr_face_tbody</c> (body), hard-coded in the code as
    /// <c>draw_sprite_ext(642, 0, x - 7, y + 29, …)</c>。
    /// Only calls whose first argument is a plain number are collected — the main face line is <c>draw_sprite_ext(face, …)</c> and is not picked up by mistake.
    /// Changing the face requires supplying an image per layer, so these layers are collected first.
    /// </summary>
    public readonly List<int> Layers = new();
}

/// <summary>(fc, fe) → face sprite table parsed from the obj_face code in data.win.</summary>
public sealed class FaceMap
{
    public readonly Dictionary<int, FaceSlot> Slots = new();
    /// <summary>Speaker name (including aliases) → global.fc, parsed from the scr_speaker script in data.win.</summary>
    public readonly Dictionary<string, int> Speakers = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Explanation when parsing fails (shown as a hint in the UI).</summary>
    public string Note = "";

    private static readonly Regex FcRx = new(@"^if\s*\(\s*global\.fc\s*==\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex FeRx = new(@"^if\s*\(\s*global\.fe\s*==\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex FaceRx = new(@"^face\s*=\s*(\d+)\s*;", RegexOptions.Compiled);
    private static readonly Regex ChapRx = new(@"global\.chapter\s*(>=|<=|==|!=|>|<)\s*(\d+)", RegexOptions.Compiled);
    /// <summary>
    /// Additional-layer call. In vanilla it is <c>draw_sprite_ext(642, 0, …)</c>; in a data.win deployed by Neutraled
    /// the Injector's RedirectFaceDraw has already replaced it with <c>ntl_face_draw(642, 0, …)</c>, so both forms must be recognized.
    /// </summary>
    private static readonly Regex LayerRx = new(@"(?:draw_sprite_ext|ntl_face_draw)\s*\(\s*(\d+)\s*,", RegexOptions.Compiled);

    /// <summary>Parses all obj_face events and builds the face table. <paramref name="chapter"/> is used to evaluate <c>global.chapter</c> conditions.</summary>
    public static FaceMap Load(VanillaCode vc, int chapter)
    {
        var map = new FaceMap();
        var faceObj = FindFaceObject(vc.Data);
        if (faceObj == null) { map.Note = "obj_face not found in data.win (face table unavailable)"; return map; }
        var events = vc.EnumerateEvents(faceObj).ToList();
        if (events.Count == 0) { map.Note = "obj_face has no parseable events"; return map; }
        foreach (var ev in events)
        {
            string? text;
            try { text = vc.Decompile(ev.Code); } catch { continue; }
            if (string.IsNullOrEmpty(text)) continue;
            map.ParseText(text, chapter);
        }
        map.ParseSpeakers(vc);
        if (map.Slots.Count == 0) map.Note = "no global.fc branch found in obj_face code";
        try
        {
            var lay = map.Slots.Where(kv => kv.Value.Layers.Count > 0)
                               .Select(kv => kv.Key.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(",", kv.Value.Layers));
            EditorForm.DLog("facemap ch=" + chapter.ToString(CultureInfo.InvariantCulture)
                + " events=" + events.Count.ToString(CultureInfo.InvariantCulture)
                + " slots=" + map.Slots.Count.ToString(CultureInfo.InvariantCulture)
                + " layers=[" + string.Join(";", lay) + "]");
        }
        catch { }
        return map;
    }

    /// <summary>Finds obj_face by object name (the exported dump uses the same name).</summary>
    public static UndertaleGameObject? FindFaceObject(UndertaleData? data)
    {
        if (data?.GameObjects == null) return null;
        UndertaleGameObject? best = null;
        foreach (var o in data.GameObjects)
        {
            var n = GameData.Name(o?.Name);
            if (string.Equals(n, "obj_face", StringComparison.OrdinalIgnoreCase)) return o;
            if (best == null && n.EndsWith("face", StringComparison.OrdinalIgnoreCase) && n.StartsWith("obj_", StringComparison.OrdinalIgnoreCase))
                best = o;
        }
        return best;
    }

    private void ParseText(string text, int chapter)
    {
        int curFc = -1;
        int curFe = -1;
        int depth = 0;
        int skipDepth = -1;      // >=0 means a block is being skipped because a chapter condition is false
        bool skipNextBlock = false;

        foreach (var rawLine in text.Split('\n'))
        {
            string t = rawLine.Trim();
            if (t.Length == 0) continue;

            if (skipDepth >= 0)
            {
                depth += Count(t, '{') - Count(t, '}');
                if (depth <= skipDepth) skipDepth = -1;
                continue;
            }
            if (skipNextBlock)
            {
                skipNextBlock = false;
                if (t.StartsWith("{"))
                {
                    skipDepth = depth;
                    depth++;
                    continue;
                }
                continue;   // Single-statement block: skip just this line
            }

            if (curFc >= 0)
            {
                var lm = LayerRx.Match(t);
                if (lm.Success)
                {
                    int layer = int.Parse(lm.Groups[1].Value);
                    var ls = Slots[curFc].Layers;
                    if (!ls.Contains(layer)) ls.Add(layer);
                }
            }

            var fm = FcRx.Match(t);
            if (fm.Success)
            {
                curFc = int.Parse(fm.Groups[1].Value);
                curFe = -1;
                if (!Slots.ContainsKey(curFc)) Slots[curFc] = new FaceSlot();
                depth += Count(t, '{') - Count(t, '}');
                continue;
            }
            var em = FeRx.Match(t);
            if (em.Success)
            {
                curFe = int.Parse(em.Groups[1].Value);
                depth += Count(t, '{') - Count(t, '}');
                continue;
            }
            if (curFc >= 0 && FaceRx.IsMatch(t))
            {
                int sprite = int.Parse(FaceRx.Match(t).Groups[1].Value);
                var slot = Slots[curFc];
                if (curFe >= 0) slot.PerExpr[curFe] = sprite;
                else { slot.Sprite = sprite; slot.BySubImage = false; slot.PerExpr.Clear(); }
                depth += Count(t, '{') - Count(t, '}');
                continue;
            }
            if (curFc >= 0 && t.Contains("face_index") && t.Contains("global.fe"))
            {
                Slots[curFc].BySubImage = true;
                Slots[curFc].PerExpr.Clear();
                depth += Count(t, '{') - Count(t, '}');
                continue;
            }
            // global.chapter condition: if false, skip the whole block (if true, parse normally so assignments inside take effect)
            if (t.StartsWith("if") && t.Contains("global.chapter"))
            {
                bool? val = EvalChapter(t, chapter);
                if (val == false)
                {
                    if (t.Contains("{")) { skipDepth = depth; depth++; skipNextBlock = false; }
                    else skipNextBlock = true;
                    continue;
                }
            }
            depth += Count(t, '{') - Count(t, '}');
        }
    }

    private static int Count(string s, char c)
    {
        int n = 0;
        foreach (var ch in s) if (ch == c) n++;
        return n;
    }

    private static bool? EvalChapter(string cond, int chapter)
    {
        bool any = false, ok = true;
        foreach (Match m in ChapRx.Matches(cond))
        {
            any = true;
            int v = int.Parse(m.Groups[2].Value);
            bool pass = m.Groups[1].Value switch
            {
                ">=" => chapter >= v, "<=" => chapter <= v,
                "==" => chapter == v, "!=" => chapter != v,
                ">" => chapter > v, "<" => chapter < v,
                _ => true,
            };
            ok &= pass;
        }
        return any ? ok : null;
    }

    /// <summary>
    /// Parses scr_speaker: the single source of truth for "speaker name → global.fc" (from ch5 on, dialogue no longer writes \F<n>,
    /// but uses c_speaker("susie") / c_facenext("sans","2") through this mapping).
    /// </summary>
    private void ParseSpeakers(VanillaCode vc)
    {
        var scripts = vc.Data?.Scripts;
        if (scripts == null) return;
        UndertaleScript? target = null;
        foreach (var s in scripts)
        {
            if (string.Equals(GameData.Name(s?.Name), "scr_speaker", StringComparison.OrdinalIgnoreCase))
            {
                target = s;
                break;
            }
        }
        if (target?.Code == null) return;
        string? text;
        try { text = vc.Decompile(target.Code); } catch { return; }
        if (string.IsNullOrEmpty(text)) return;

        var names = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            string t = raw.Trim();
            if (t.Contains("_speaker ==") || t.Contains("_speaker=="))
            {
                names.Clear();
                foreach (Match m in NameRx.Matches(t)) names.Add(m.Groups[1].Value);
                continue;
            }
            var fm = FcAssignRx.Match(t);
            if (fm.Success && names.Count > 0)
            {
                int fc = int.Parse(fm.Groups[1].Value);
                foreach (var n in names) Speakers[n] = fc;
            }
        }
    }

    private static readonly Regex NameRx = new("_speaker\\s*==\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex FcAssignRx = new(@"global\.fc\s*=\s*(\d+)\s*;", RegexOptions.Compiled);

    /// <summary>Speaker name → global.fc; returns 0 for unknown (= draw no face).</summary>
    public int FcOf(string? speaker)
    {
        if (string.IsNullOrWhiteSpace(speaker)) return 0;
        return Speakers.TryGetValue(speaker.Trim(), out int fc) ? fc : 0;
    }

    /// <summary>fc → human-readable speaker name (the first alias in scr_speaker); empty string for empty/unknown.</summary>
    public string NameOf(int fc)
    {
        if (fc <= 0) return "";
        string best = "";
        foreach (var kv in Speakers)
        {
            if (kv.Value != fc) continue;
            if (best.Length == 0 || kv.Key.Length < best.Length) best = kv.Key;
        }
        return best;
    }

    /// <summary>All fc values that can draw a face (ascending); 0 means "show no face" and is not included.</summary>
    public IReadOnlyList<int> FcList()
    {
        var list = Slots.Keys.Where(k => k > 0).ToList();
        list.Sort();
        return list;
    }

    /// <summary>Expression numbers available for an fc (ascending). Subimage-indexed implementations have no static expression table, so 0..15 are offered for the user to try.</summary>
    /// <summary>Extra face layers of this speaker (sprite indices; the main face is not included).</summary>
    public IReadOnlyList<int> LayersOf(int fc)
    {
        if (!Slots.TryGetValue(fc, out var slot)) return Array.Empty<int>();
        return slot.Layers.ToArray();
    }

    /// <summary>Lets self-tests inject obj_face-style code so they need not depend on a given chapter's data.win.</summary>
    internal void ParseForTest(string code, int chapter) => ParseText(code, chapter);

    public IReadOnlyList<int> ExpressionsOf(int fc)
    {
        if (fc <= 0 || !Slots.TryGetValue(fc, out var slot)) return Array.Empty<int>();
        if (slot.BySubImage) return Enumerable.Range(0, 16).ToArray();
        var list = slot.PerExpr.Keys.ToList();
        list.Sort();
        return list;
    }

    /// <summary>Writes (fc, fe) as the vanilla control-code prefix, e.g. "\Fs\E0 " (\F followed by the speaker letter).</summary>
    public string PrefixOf(int fc, int fe)
    {
        if (fc <= 0) return "";
        char f = FCharForFc(fc);
        var sb = new System.Text.StringBuilder("\\F");
        sb.Append(f);
        if (fe >= 0)
        {
            sb.Append("\\E");
            sb.Append(ECharForFe(fe));
        }
        sb.Append(' ');
        return sb.ToString();
    }

    /// <summary>fc → the character after \F (the inverse of obj_writer's mapping). Returns '0' for unknown.</summary>
    public static char FCharForFc(int fc) => fc switch
    {
        0 => '0', 1 => 'S', 2 => 'R', 3 => 'N', 4 => 'T', 5 => 'L', 6 => 's',
        9 => 'U', 10 => 'A', 11 => 'a', 12 => 'B', 15 => 'r', 18 => 'u',
        20 => 'K', 21 => 'Q',
        _ => '0',
    };

    /// <summary>fe → the character after \E (0-9 use digits, 10-35 use A-Z, 36-61 use a-z).</summary>
    public static char ECharForFe(int fe)
    {
        if (fe >= 0 && fe <= 9) return (char)('0' + fe);
        if (fe >= 10 && fe <= 35) return (char)('A' + (fe - 10));
        if (fe >= 36 && fe <= 61) return (char)('a' + (fe - 36));
        return '0';
    }

    /// <summary>(fc, fe) → (sprite index, subimage number); null when it cannot be resolved.</summary>
    public (int Sprite, int Sub)? Resolve(int fc, int fe)
    {
        if (fc <= 0) return null;
        if (!Slots.TryGetValue(fc, out var slot)) return null;
        if (slot.BySubImage)
            return slot.Sprite >= 0 ? (slot.Sprite, Math.Max(0, fe)) : null;
        if (fe >= 0 && slot.PerExpr.TryGetValue(fe, out int sp)) return (sp, 0);
        return slot.Sprite >= 0 ? (slot.Sprite, 0) : null;
    }
}
/// <summary>The speaker and expression assigned to one dialogue line in the "script command stream".</summary>
public sealed class MsgFace
{
    public string Key = "";
    public string Speaker = "";
    public string Expr = "";
}

/// <summary>
/// Extracts "the speaker and expression of each msg" from the c_* command stream in event source code.
///
/// From ch5 on, the dialogue text itself no longer writes \F (the speaker is given by c_speaker / c_facenext,
/// and at runtime scr_anyface injects the \F... substring into the msg). So the commands must be replayed in order:
///   c_speaker("susie")            → speaker of all following msgs
///   c_facenext("sans","2")        → speaker and expression of the **next** msg (corresponds to scr_anyface_next)
///   c_msgsetloc(n, "text", "key") / c_msgnextloc("text", "key") → one msg
/// Chapters without c_* (ch1/ch2 often use global.msg[i] = stringsetloc(...)) are recognized as well.
/// </summary>
public static class FaceScript
{
    private static readonly Regex SpeakerRx = new("c_speaker\\s*\\(\\s*\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex FaceNextRx = new("c_facenext\\s*\\(\\s*\"([^\"]*)\"\\s*,\\s*\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex MsgSetRx = new("c_msgsetloc\\s*\\(\\s*[^,]+,\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex MsgNextRx = new("c_msgnextloc\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex LegacyRx = new("global\\.msg\\[[^\\]]*\\]\\s*=\\s*(?:stringsetloc|stringsetsubloc)\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex ExprRx = new(@"\\E(.)", RegexOptions.Compiled);

    /// <summary>Scans the event source once and returns "lang key → speaker/expression". A later occurrence of the same key overrides an earlier one.</summary>
    public static Dictionary<string, MsgFace> Parse(string code)
    {
        var map = new Dictionary<string, MsgFace>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(code)) return map;
        string curSpeaker = "";
        string? pendingSpeaker = null;
        string? pendingExpr = null;

        foreach (var raw in code.Split('\n'))
        {
            string t = raw.Trim();
            if (t.Length == 0) continue;

            var sp = SpeakerRx.Match(t);
            if (sp.Success) { curSpeaker = sp.Groups[1].Value; continue; }

            var fn = FaceNextRx.Match(t);
            if (fn.Success)
            {
                pendingSpeaker = fn.Groups[1].Value;
                pendingExpr = fn.Groups[2].Value;
                continue;
            }

            Match msg = MsgSetRx.Match(t);
            if (!msg.Success) msg = MsgNextRx.Match(t);
            if (!msg.Success) msg = LegacyRx.Match(t);
            if (!msg.Success) continue;

            string text = msg.Groups[1].Value;
            string key = msg.Groups[2].Value.Trim();
            if (key.Length == 0) continue;
            var mf = new MsgFace { Key = key, Speaker = pendingSpeaker ?? curSpeaker };
            if (pendingExpr != null) mf.Expr = pendingExpr;
            else
            {
                var em = ExprRx.Match(text);
                if (em.Success) mf.Expr = em.Groups[1].Value;
            }
            map[key] = mf;
            pendingSpeaker = null;
            pendingExpr = null;
        }
        return map;
    }
}
