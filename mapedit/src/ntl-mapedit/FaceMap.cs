using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 原版对话头像的静态还原。
///
/// 机制（来自 obj_writer / obj_face 源码）：
///  · 文本里 `\F&lt;X&gt;` 设置 <c>global.fc</c>（说话人），`\E&lt;X&gt;` 设置 <c>global.fe</c>（表情）；
///  · 两个状态**跨句延续**：某句没写控制码就沿用上一条的值；
///  · <c>obj_face</c> 的 Draw 事件按 (fc, fe) 选 sprite 与子图。
/// 所以只要按代码顺序逐句扫控制码、再解析 obj_face 的 Draw，就能给每条对白配上头像。
///
/// 表从**当前 data.win 的 obj_face 代码**解析，不硬编码——五章表不同（ch1 到 fc=20，ch5 到 fc=25），
/// 而且将来原版更新也不用改这里。
/// </summary>
public static class FaceCodes
{
    /// <summary>按 obj_writer 的规则扫描一段文本里的 \F / \E 控制码，更新 fc/fe。</summary>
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

    /// <summary>\F 的字符 → global.fc（照抄 obj_writer.gml 的映射表）。</summary>
    public static int? FCharOf(char c) => c switch
    {
        '0' => 0, 'S' => 1, 'R' => 2, 'N' => 3, 'T' => 4, 'L' => 5, 's' => 6,
        'U' => 9, 'A' => 10, 'a' => 11, 'B' => 12, 'r' => 15, 'u' => 18, 'K' => 20, 'Q' => 21,
        _ => null,
    };

    /// <summary>\E 的字符 → global.fe：数字 0-9，大写 A-Z = 10-35，小写 a-z = 36-61。</summary>
    public static int? ECharOf(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'A' && c <= 'Z') return c - 55;
        if (c >= 'a' && c <= 'z') return c - 61;
        return null;
    }
}

/// <summary>一个说话人（fc）对应的头像绘制方式。</summary>
public sealed class FaceSlot
{
    /// <summary>true = 一张 sprite + 子图号 = 表情（代码里 <c>face_index = global.fe</c>）。</summary>
    public bool BySubImage;
    /// <summary>默认 sprite 索引（不按表情分图时用它）。</summary>
    public int Sprite = -1;
    /// <summary>表情 → sprite 索引（代码里 <c>if (global.fe == N) face = X;</c>）。</summary>
    public readonly Dictionary<int, int> PerExpr = new();
    /// <summary>
    /// 这个说话人的头像**附加图层**（同一 fc 分支里另外画的 sprite，按出现顺序去重）。
    /// 例：Toriel 除了脸还有 <c>spr_face_tbody</c>（身体），代码里写死
    /// <c>draw_sprite_ext(642, 0, x - 7, y + 29, …)</c>。
    /// 只收「第一个参数是纯数字」的调用——主脸那行是 <c>draw_sprite_ext(face, …)</c>，不会被误收。
    /// 换头像时要逐层给图，所以先要把这些层收集出来。
    /// </summary>
    public readonly List<int> Layers = new();
}

/// <summary>从 data.win 的 obj_face 代码里解析出来的 (fc, fe) → 头像 sprite 表。</summary>
public sealed class FaceMap
{
    public readonly Dictionary<int, FaceSlot> Slots = new();
    /// <summary>说话人名字（含别名）→ global.fc，从 data.win 的 scr_speaker 脚本解析。</summary>
    public readonly Dictionary<string, int> Speakers = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>解析失败时的说明（UI 上提示用）。</summary>
    public string Note = "";

    private static readonly Regex FcRx = new(@"^if\s*\(\s*global\.fc\s*==\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex FeRx = new(@"^if\s*\(\s*global\.fe\s*==\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex FaceRx = new(@"^face\s*=\s*(\d+)\s*;", RegexOptions.Compiled);
    private static readonly Regex ChapRx = new(@"global\.chapter\s*(>=|<=|==|!=|>|<)\s*(\d+)", RegexOptions.Compiled);
    /// <summary>
    /// 附加层调用。原版是 <c>draw_sprite_ext(642, 0, …)</c>；Neutraled 部署过的 data.win 里
    /// Injector 的 RedirectFaceDraw 已经把它换成 <c>ntl_face_draw(642, 0, …)</c>，两种都要认。
    /// </summary>
    private static readonly Regex LayerRx = new(@"(?:draw_sprite_ext|ntl_face_draw)\s*\(\s*(\d+)\s*,", RegexOptions.Compiled);

    /// <summary>解析 obj_face 的全部事件，构建头像表。<paramref name="chapter"/> 用来求值 <c>global.chapter</c> 条件。</summary>
    public static FaceMap Load(VanillaCode vc, int chapter)
    {
        var map = new FaceMap();
        var faceObj = FindFaceObject(vc.Data);
        if (faceObj == null) { map.Note = "data.win 里找不到 obj_face（头像表不可用）"; return map; }
        var events = vc.EnumerateEvents(faceObj).ToList();
        if (events.Count == 0) { map.Note = "obj_face 没有可解析的事件"; return map; }
        foreach (var ev in events)
        {
            string? text;
            try { text = vc.Decompile(ev.Code); } catch { continue; }
            if (string.IsNullOrEmpty(text)) continue;
            map.ParseText(text, chapter);
        }
        map.ParseSpeakers(vc);
        if (map.Slots.Count == 0) map.Note = "obj_face 代码里没有解析到 global.fc 分支";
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

    /// <summary>按对象名找 obj_face（导出 dump 里也是一样名字）。</summary>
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
        int skipDepth = -1;      // >=0 表示正在跳过某个 chapter 条件不成立的块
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
                continue;   // 单语句块：只跳这一行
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
            // global.chapter 条件：假就跳过整块（真则照常解析，让块内的赋值生效）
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
    /// 解析 scr_speaker：这是「说话人名字 → global.fc」的唯一真相源（ch5 起对白不再写 \F<n>，
    /// 而是 c_speaker("susie") / c_facenext("sans","2") 走这套映射）。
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

    /// <summary>说话人名字 → global.fc；未知返回 0（= 不画头像）。</summary>
    public int FcOf(string? speaker)
    {
        if (string.IsNullOrWhiteSpace(speaker)) return 0;
        return Speakers.TryGetValue(speaker.Trim(), out int fc) ? fc : 0;
    }

    /// <summary>fc → 人类可读的说话人名（取 scr_speaker 里的头一个别名）；空/未知返回空串。</summary>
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

    /// <summary>所有能画出头像的 fc（升序）；0 表示「不显示头像」，不在这里。</summary>
    public IReadOnlyList<int> FcList()
    {
        var list = Slots.Keys.Where(k => k > 0).ToList();
        list.Sort();
        return list;
    }

    /// <summary>某个 fc 可用的表情号（升序）。按子图索引的实现没有静态表情表，给 0..15 让用户试。</summary>
    /// <summary>该说话人的头像附加图层（sprite 索引，主脸不在里面）。</summary>
    public IReadOnlyList<int> LayersOf(int fc)
    {
        if (!Slots.TryGetValue(fc, out var slot)) return Array.Empty<int>();
        return slot.Layers.ToArray();
    }

    /// <summary>供自测注入一段 obj_face 风格的代码，避免依赖具体章节的 data.win。</summary>
    internal void ParseForTest(string code, int chapter) => ParseText(code, chapter);

    public IReadOnlyList<int> ExpressionsOf(int fc)
    {
        if (fc <= 0 || !Slots.TryGetValue(fc, out var slot)) return Array.Empty<int>();
        if (slot.BySubImage) return Enumerable.Range(0, 16).ToArray();
        var list = slot.PerExpr.Keys.ToList();
        list.Sort();
        return list;
    }

    /// <summary>把 (fc, fe) 写成原版控制码前缀，例如 "\Fs\E0 "（\F 后跟说话人字母）。</summary>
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

    /// <summary>fc → \F 后面的那个字符（与 obj_writer 的映射相反）。未知返回 '0'。</summary>
    public static char FCharForFc(int fc) => fc switch
    {
        0 => '0', 1 => 'S', 2 => 'R', 3 => 'N', 4 => 'T', 5 => 'L', 6 => 's',
        9 => 'U', 10 => 'A', 11 => 'a', 12 => 'B', 15 => 'r', 18 => 'u',
        20 => 'K', 21 => 'Q',
        _ => '0',
    };

    /// <summary>fe → \E 后面的那个字符（0-9 用数字，10-35 用 A-Z，36-61 用 a-z）。</summary>
    public static char ECharForFe(int fe)
    {
        if (fe >= 0 && fe <= 9) return (char)('0' + fe);
        if (fe >= 10 && fe <= 35) return (char)('A' + (fe - 10));
        if (fe >= 36 && fe <= 61) return (char)('a' + (fe - 36));
        return '0';
    }

    /// <summary>(fc, fe) → (sprite 索引, 子图号)；解析不到返回 null。</summary>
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
/// <summary>一条对白在「剧本命令流」里被指定的说话人与表情。</summary>
public sealed class MsgFace
{
    public string Key = "";
    public string Speaker = "";
    public string Expr = "";
}

/// <summary>
/// 从事件源码的 c_* 命令流里抽出「每条 msg 的说话人与表情」。
///
/// ch5 起对白文本本身不再写 \F（说话人靠 c_speaker / c_facenext 指定，
/// 运行期再由 scr_anyface 把 \F... 子串注入 msg）。所以要按命令顺序重放一遍：
///   c_speaker("susie")            → 之后所有 msg 的说话人
///   c_facenext("sans","2")        → **下一条** msg 的说话人与表情（对应 scr_anyface_next）
///   c_msgsetloc(n, "文本", "key") / c_msgnextloc("文本", "key") → 一条 msg
/// 没有 c_* 的章节（ch1/ch2 常见 global.msg[i] = stringsetloc(...)）也一并识别。
/// </summary>
public static class FaceScript
{
    private static readonly Regex SpeakerRx = new("c_speaker\\s*\\(\\s*\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex FaceNextRx = new("c_facenext\\s*\\(\\s*\"([^\"]*)\"\\s*,\\s*\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex MsgSetRx = new("c_msgsetloc\\s*\\(\\s*[^,]+,\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex MsgNextRx = new("c_msgnextloc\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex LegacyRx = new("global\\.msg\\[[^\\]]*\\]\\s*=\\s*(?:stringsetloc|stringsetsubloc)\\s*\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex ExprRx = new(@"\\E(.)", RegexOptions.Compiled);

    /// <summary>扫一遍事件源码，返回「lang key → 说话人/表情」。同一 key 后面出现会覆盖前面。</summary>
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
