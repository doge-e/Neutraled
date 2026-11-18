using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 实体分类（P2-2）。判定顺序固定为 <see cref="Collision"/> → <see cref="Battle"/> → <see cref="Dialogue"/> →
/// <see cref="Cutscene"/> → <see cref="Trigger"/> → <see cref="Gimmick"/> → <see cref="Decor"/> → <see cref="Other"/>，
/// 先判最强的特征：一个名字同时像「碰撞」和「机关」（obj_blocktile）会归 Collision，同时像「战斗」和「事件」
/// （obj_jokerbattleevent）会归 Battle。
/// </summary>
public enum ObjectCategory
{
    /// <summary>碰撞：solid / block / collision / wall 命名，或 sprite 是 spr_solid*。优先级最高。</summary>
    Collision = 0,
    /// <summary>战斗：enemy / monster / boss / battle 命名（含父链），或事件/代码里出现战斗调用。</summary>
    Battle = 1,
    /// <summary>对话：npc / readable / dialog 命名，或代码里出现 global.msg / msgsetloc / scr_text。</summary>
    Dialogue = 2,
    /// <summary>过场：cutscene / scene 命名（含父链），或代码以 room_goto / scr_bg 为主。</summary>
    Cutscene = 3,
    /// <summary>触发器：trigger / marker / event 命名，或只有 Other_10 交互事件。</summary>
    Trigger = 4,
    /// <summary>机关：puzzle / switch / door / lever 命名，或代码里 instance_create 同类。</summary>
    Gimmick = 5,
    /// <summary>装饰：有 sprite、但没有 Step / Other 事件（不参与交互）。</summary>
    Decor = 6,
    /// <summary>兜底：以上都不像（控制器、纯逻辑对象、无 sprite 的占位物等）。</summary>
    Other = 7,
}

/// <summary>分类的显示名 / 颜色 / 分布文案（GUI 与统计窗口共用）。</summary>
public static class ObjectCategoryInfo
{
    /// <summary>下拉、统计表格与画布上色共用的固定顺序（与判定顺序一致）。</summary>
    public static readonly ObjectCategory[] All =
    {
        ObjectCategory.Collision, ObjectCategory.Battle, ObjectCategory.Dialogue, ObjectCategory.Cutscene,
        ObjectCategory.Trigger, ObjectCategory.Gimmick, ObjectCategory.Decor, ObjectCategory.Other,
    };

    /// <summary>中文显示名（下拉项、统计表格、状态栏共用）。</summary>
    public static string DisplayName(ObjectCategory category) => category switch
    {
        ObjectCategory.Collision => "碰撞",
        ObjectCategory.Battle => "战斗",
        ObjectCategory.Dialogue => "对话",
        ObjectCategory.Cutscene => "过场",
        ObjectCategory.Trigger => "触发器",
        ObjectCategory.Gimmick => "机关",
        ObjectCategory.Decor => "装饰",
        _ => "其他",
    };

    /// <summary>一句判定依据（菜单 tooltip / 统计窗口提示用）。</summary>
    public static string RuleText(ObjectCategory category) => category switch
    {
        ObjectCategory.Collision => "名字含 solid / block / collision / wall，或 sprite 是 spr_solid*",
        ObjectCategory.Battle => "名字或父链含 enemy / monster / boss / battle / battletester，或事件里有战斗调用",
        ObjectCategory.Dialogue => "名字含 npc / readable / dialog，或事件里写 global.msg / msgsetloc / scr_text",
        ObjectCategory.Cutscene => "名字或父链含 cutscene / scene，或事件以 room_goto / scr_bg 为主",
        ObjectCategory.Trigger => "名字含 trigger / marker / event，或只有 Other_10 交互事件",
        ObjectCategory.Gimmick => "名字含 puzzle / switch / door / lever，或事件里 instance_create 同类",
        ObjectCategory.Decor => "有 sprite，但没有 Step / Other 事件（不参与交互）",
        _ => "以上都不匹配",
    };

    /// <summary>画布上色用的分类色（深色画布上都能看清；alpha 拉满，由调用方决定透明度）。</summary>
    public static Color Color(ObjectCategory category) => category switch
    {
        ObjectCategory.Collision => System.Drawing.Color.FromArgb(255, 224, 86, 86),
        ObjectCategory.Battle => System.Drawing.Color.FromArgb(255, 240, 120, 80),
        ObjectCategory.Dialogue => System.Drawing.Color.FromArgb(255, 86, 156, 255),
        ObjectCategory.Cutscene => System.Drawing.Color.FromArgb(255, 178, 120, 255),
        ObjectCategory.Trigger => System.Drawing.Color.FromArgb(255, 240, 200, 80),
        ObjectCategory.Gimmick => System.Drawing.Color.FromArgb(255, 94, 214, 154),
        ObjectCategory.Decor => System.Drawing.Color.FromArgb(255, 150, 159, 175),
        _ => System.Drawing.Color.FromArgb(255, 110, 118, 132),
    };

    /// <summary>
    /// 把 8 个分类的计数拼成一行「战斗 3 · 对话 1 · 机关 2」，全部为 0 时返回「—」。
    /// <paramref name="counts"/> 按 <see cref="All"/> 的顺序排列。
    /// </summary>
    public static string DescribeDistribution(IReadOnlyList<int>? counts, int maxParts = 4)
    {
        if (counts == null || counts.Count == 0) return "—";
        var parts = new List<string>();
        int total = 0;
        for (int i = 0; i < All.Length && i < counts.Count; i++)
        {
            if (counts[i] <= 0) continue;
            total += counts[i];
            if (parts.Count < Math.Max(1, maxParts)) parts.Add(DisplayName(All[i]) + " " + counts[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (parts.Count == 0) return "—";
        string text = string.Join(" · ", parts);
        if (total > 0) text += "（共 " + total + "）";
        return text;
    }
}

/// <summary>
/// 分类判定（P2-2 的单一事实来源）。核心是纯函数
/// <see cref="ClassifyCore"/>：输入对象定义名 + 父链名列表 + 事件列表（+ 可选的 sprite 名与事件代码样本），
/// 输出 <see cref="ObjectCategory"/>，因此不依赖 UndertaleModLib 的具体数据结构，自测可以直接喂字符串。
/// <see cref="Classify"/> 是带缓存的便捷入口：按对象定义缓存结果，画布每帧上色不会重复做词法判断。
/// </summary>
public static class ObjectCategoryRules
{
    private static readonly string[] CollisionWords = { "solid", "block", "collision", "wall" };
    private static readonly string[] BattleWords = { "enemy", "monster", "boss", "battle" };
    private static readonly string[] DialogueWords = { "npc", "readable", "dialog" };
    private static readonly string[] CutsceneWords = { "cutscene", "scene" };
    private static readonly string[] TriggerWords = { "trigger", "marker", "event" };
    private static readonly string[] GimmickWords = { "puzzle", "switch", "door", "lever" };

    private static readonly string[] BattleCodeMarkers = { "scr_battle", "battle_start", "battlecontroller", "global.battle", "encounter" };
    private static readonly string[] DialogueCodeMarkers = { "global.msg", "msgsetloc", "scr_text", "scr_dialogue" };
    private static readonly string[] CutsceneCodeMarkers = { "room_goto", "scr_bg" };
    private static readonly string[] GimmickCodeMarkers = { "instance_create" };

    /// <summary>GameMaker 事件类型索引 → 类型名（与 VanillaCode 的表保持一致）。</summary>
    private static readonly string[] EventTypeNames =
    {
        "Create", "Destroy", "Alarm", "Step", "Collision", "Keyboard", "Mouse", "Other",
        "Draw", "KeyPress", "KeyRelease", "Trigger", "CleanUp", "Gesture", "PreCreate",
    };

    private static readonly Dictionary<UndertaleGameObject, ObjectCategory> Cache =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>已缓存的分类条数（自测用来确认缓存真的在生效）。</summary>
    public static int CacheCount => Cache.Count;

    /// <summary>文件重载 / 新文件打开后调用：旧对象引用已经换掉，缓存必须清空。</summary>
    public static void InvalidateCache() => Cache.Clear();

    /// <summary>
    /// 分类判定核心（纯函数，无副作用、无数据依赖，可直接测）。
    /// </summary>
    /// <param name="objectName">对象定义名，例如 "obj_npc_toriel"。</param>
    /// <param name="parentChain">父对象链的名字（从直接父对象往上；没有父对象时传 null）。</param>
    /// <param name="eventNames">事件名列表，格式与 VanillaCode 一致：类型名 + 下划线 + 子类型，例如 "Step_0"、"Other_10"。</param>
    /// <param name="spriteName">sprite 名；为空 = 没有 sprite（不会判成 Decor）。</param>
    /// <param name="codeSamples">可选的事件代码文本片段（已反编译的 GML）。不传 = 只看名字 / 父链 / 事件类型。</param>
    public static ObjectCategory ClassifyCore(
        string? objectName,
        IReadOnlyList<string>? parentChain,
        IReadOnlyList<string>? eventNames,
        string? spriteName = null,
        IReadOnlyList<string>? codeSamples = null)
    {
        // 1) 碰撞：优先级最高。obj_nonsolid_* 这类否定命名由 HasWord 的 non/not/no 前缀排除。
        if (HasWord(objectName, CollisionWords)
            || HasWordChain(parentChain, CollisionWords)
            || IsSolidSprite(spriteName))
            return ObjectCategory.Collision;

        // 2) 战斗：原版机制优先 —— 敌人基类链 / 实例里的战斗字段（mydmg|myself 行首赋值）；
        //    战斗基础设施（控制器 / 主角基类）先排除，它们自己也引用战斗流程。名字 token 只作兜底。
        //    名单与能力判定共用，避免两套真相源（见 docs/ENTITY_ALIGNMENT.md）。
        bool battleInfra = HasText(objectName, EntityCapabilities.BattleInfrastructure)
            || HasTextChain(parentChain, EntityCapabilities.BattleInfrastructure);
        bool heroChain = HasTextChain(parentChain, "obj_heroparent")
            || HasText(objectName, "obj_heroparent");
        bool enemyMechanism = HasTextChain(parentChain, EntityCapabilities.EnemyBaseClasses)
            || (codeSamples != null && codeSamples.Any(EntityCapabilities.LooksLikeBattleFields));
        if (!battleInfra
            && (enemyMechanism
                || (!heroChain && (HasWord(objectName, BattleWords) || HasWordChain(parentChain, BattleWords)))
                || HasText(objectName, "battletester")
                || HasTextChain(parentChain, "battletester")
                || HasCodeMarker(codeSamples, BattleCodeMarkers)))
            return ObjectCategory.Battle;

        // 3) 对话：npc / readable / dialog；npc_room、npc_sign 由 npc 词条覆盖。
        if (HasWord(objectName, DialogueWords)
            || HasWordChain(parentChain, DialogueWords)
            || HasText(objectName, "npc_room", "npc_sign", "readable")
            || HasTextChain(parentChain, "npc_room", "npc_sign", "readable")
            || HasCodeMarker(codeSamples, DialogueCodeMarkers))
            return ObjectCategory.Dialogue;

        // 4) 过场：cutscene / scene。
        if (HasWord(objectName, CutsceneWords)
            || HasWordChain(parentChain, CutsceneWords)
            || HasCodeMarker(codeSamples, CutsceneCodeMarkers))
            return ObjectCategory.Cutscene;

        // 5) 触发器：trigger / marker / event，或只剩一个 Other_10 交互事件。
        if (HasWord(objectName, TriggerWords)
            || HasWordChain(parentChain, TriggerWords)
            || OnlyInteractionEvents(eventNames))
            return ObjectCategory.Trigger;

        // 6) 机关：puzzle / switch / door / lever（block 已经在上面的 Collision 里判掉）。
        if (HasWord(objectName, GimmickWords)
            || HasWordChain(parentChain, GimmickWords)
            || HasCodeMarker(codeSamples, GimmickCodeMarkers))
            return ObjectCategory.Gimmick;

        // 7) 装饰：有 sprite，但没有任何 Step / Other 事件（不参与交互）。
        if (!string.IsNullOrEmpty(spriteName)
            && !HasEventPrefix(eventNames, "step_")
            && !HasEventPrefix(eventNames, "other_"))
            return ObjectCategory.Decor;

        return ObjectCategory.Other;
    }

    /// <summary>
    /// 带缓存的分类入口：名字 / 父链 / 事件类型 + sprite 名。**不反编译事件代码**（反编译一个房间的
    /// 全部对象要几十秒，画布每帧上色不能这么干）；需要代码特征时用 <see cref="ClassifyCore"/> 显式传
    /// <c>codeSamples</c>。
    /// </summary>
    public static ObjectCategory Classify(UndertaleGameObject? obj)
    {
        if (obj == null) return ObjectCategory.Other;
        if (Cache.TryGetValue(obj, out var cached)) return cached;
        var category = ClassifyCore(
            GameData.Name(obj.Name),
            ParentChainNames(obj),
            EventNames(obj),
            GameData.Name(obj.Sprite?.Name),
            null);
        Cache[obj] = category;
        return category;
    }

    /// <summary>父对象链的名字（直接父对象在前，最多 12 层，防循环继承）。</summary>
    public static List<string> ParentChainNames(UndertaleGameObject? obj)
    {
        var names = new List<string>();
        var seen = new HashSet<UndertaleGameObject>(ReferenceEqualityComparer.Instance);
        var cur = obj?.ParentId;
        int guard = 0;
        while (cur != null && guard++ < 12 && seen.Add(cur))
        {
            names.Add(GameData.Name(cur.Name));
            cur = cur.ParentId;
        }
        return names;
    }

    /// <summary>
    /// 对象的事件名列表（含父链：子对象定义了同名事件就覆盖父对象，没定义的才继承父对象；
    /// 规则与 GameMaker 一致，也和 VanillaCode.EnumerateEvents 一致）。
    /// </summary>
    public static List<string> EventNames(UndertaleGameObject? obj, bool includeInherited = true)
    {
        var names = new List<string>();
        if (obj == null) return names;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<UndertaleGameObject>(ReferenceEqualityComparer.Instance);
        var cur = obj;
        int depth = 0;
        while (cur != null && depth++ < 12 && visited.Add(cur))
        {
            AddOwnEventNames(cur, names, seen);
            if (!includeInherited) break;
            cur = cur.ParentId;
        }
        return names;
    }

    private static void AddOwnEventNames(UndertaleGameObject obj, List<string> names, HashSet<string> seen)
    {
        if (obj.Events == null) return;
        for (int i = 0; i < obj.Events.Count; i++)
        {
            var sub = obj.Events[i];
            if (sub == null) continue;
            for (int j = 0; j < sub.Count; j++)
            {
                var ev = sub[j];
                if (ev?.Actions == null) continue;
                bool hasCode = false;
                for (int a = 0; a < ev.Actions.Count; a++)
                {
                    if (ev.Actions[a]?.CodeId != null) { hasCode = true; break; }
                }
                if (!hasCode) continue;
                string type = i >= 0 && i < EventTypeNames.Length ? EventTypeNames[i] : "Event" + i;
                string name = type + "_" + (int)ev.EventSubtype;
                if (seen.Add(name)) names.Add(name);
            }
        }
    }

    /// <summary>名字里是否含 <paramref name="words"/> 中的词（按非字母数字拆 token，忽略大小写）。</summary>
    private static bool HasWord(string? text, string[] words)
    {
        foreach (var token in Tokens(text))
        {
            foreach (var word in words)
            {
                int idx = token.IndexOf(word, StringComparison.Ordinal);
                if (idx < 0) continue;
                if (IsNegated(token, idx)) continue;
                return true;
            }
        }
        return false;
    }

    private static bool HasWordChain(IReadOnlyList<string>? chain, string[] words)
    {
        if (chain == null) return false;
        for (int i = 0; i < chain.Count; i++)
        {
            if (HasWord(chain[i], words)) return true;
        }
        return false;
    }

    /// <summary>名字里是否含子串（忽略大小写）；用于 battletester 这类粘连命名。</summary>
    private static bool HasText(string? text, params string[] fragments)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (int i = 0; i < fragments.Length; i++)
        {
            if (text.Contains(fragments[i], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool HasTextChain(IReadOnlyList<string>? chain, params string[] fragments)
    {
        if (chain == null) return false;
        for (int i = 0; i < chain.Count; i++)
        {
            if (HasText(chain[i], fragments)) return true;
        }
        return false;
    }

    /// <summary>sprite 名是 spr_solid*（碰撞遮罩最常见的命名）。</summary>
    private static bool IsSolidSprite(string? spriteName)
        => !string.IsNullOrEmpty(spriteName)
           && spriteName.StartsWith("spr_solid", StringComparison.OrdinalIgnoreCase);

    /// <summary>事件列表非空且只有 Other_10（交互事件）—— 典型的「按键/交互触发器」。</summary>
    private static bool OnlyInteractionEvents(IReadOnlyList<string>? eventNames)
    {
        if (eventNames == null || eventNames.Count == 0) return false;
        for (int i = 0; i < eventNames.Count; i++)
        {
            if (!string.Equals(eventNames[i], "Other_10", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static bool HasEventPrefix(IReadOnlyList<string>? eventNames, string prefix)
    {
        if (eventNames == null) return false;
        for (int i = 0; i < eventNames.Count; i++)
        {
            if (eventNames[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>事件代码样本里是否出现某个特征调用（只有调用方显式提供代码时才会命中）。</summary>
    private static bool HasCodeMarker(IReadOnlyList<string>? codeSamples, string[] markers)
    {
        if (codeSamples == null) return false;
        for (int i = 0; i < codeSamples.Count; i++)
        {
            string code = codeSamples[i];
            if (string.IsNullOrEmpty(code)) continue;
            for (int m = 0; m < markers.Length; m++)
            {
                if (code.Contains(markers[m], StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    /// <summary>「non / not / no」否定前缀：obj_nonsolid_* 不算 solid。</summary>
    private static bool IsNegated(string token, int index)
    {
        if (index >= 3 && string.CompareOrdinal(token, index - 3, "non", 0, 3) == 0) return true;
        if (index >= 3 && string.CompareOrdinal(token, index - 3, "not", 0, 3) == 0) return true;
        if (index >= 2 && string.CompareOrdinal(token, index - 2, "no", 0, 2) == 0) return true;
        return false;
    }

    /// <summary>把名字按非字母数字拆成小写 token（obj_npc_Toriel → obj / npc / toriel）。</summary>
    private static IEnumerable<string> Tokens(string? text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var sb = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                continue;
            }
            if (sb.Length > 0)
            {
                yield return sb.ToString();
                sb.Clear();
            }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}

/// <summary>
/// 对象列表的过滤条件（P2-2）：名称/精灵名筛选 **AND** 分类筛选。抽成纯函数是为了让自测能直接断言
/// 「名称 + 分类叠加」「选『全部』不改变原行为」等语义，而不是去构造整个 EditorForm。
/// </summary>
public static class ObjectFilter
{
    /// <summary>
    /// <paramref name="textFilter"/> 为空表示不按文字过滤；<paramref name="categoryFilter"/> 为 null 表示「全部分类」。
    /// 文字匹配对象名或 sprite 名（与旧行为一致），忽略大小写。
    /// </summary>
    public static bool Matches(string? objectName, string? spriteName, ObjectCategory category,
        string? textFilter, ObjectCategory? categoryFilter)
    {
        if (categoryFilter is ObjectCategory want && category != want) return false;
        if (string.IsNullOrWhiteSpace(textFilter)) return true;
        string filter = textFilter.Trim();
        return (objectName ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (spriteName ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按过滤条件数一遍（自测与状态栏用）。</summary>
    public static int CountMatches(IEnumerable<(string? Name, string? Sprite, ObjectCategory Category)> items,
        string? textFilter, ObjectCategory? categoryFilter)
    {
        if (items == null) return 0;
        int count = 0;
        foreach (var item in items)
        {
            if (Matches(item.Name, item.Sprite, item.Category, textFilter, categoryFilter)) count++;
        }
        return count;
    }
}
