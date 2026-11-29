using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Entity categories (P2-2). The decision order is fixed: <see cref="Collision"/> → <see cref="Battle"/> → <see cref="Dialogue"/> →
/// <see cref="Cutscene"/> → <see cref="Trigger"/> → <see cref="Gimmick"/> → <see cref="Decor"/> → <see cref="Other"/>.
/// The strongest feature is checked first: a name that looks both like "collision" and "gizmo" (obj_blocktile) goes to Collision; one that looks both like "battle" and "event"
/// (obj_jokerbattleevent) goes to Battle.
/// </summary>
public enum ObjectCategory
{
    /// <summary>Collision: named solid / block / collision / wall, or the sprite is spr_solid*. Highest priority.</summary>
    Collision = 0,
    /// <summary>Battle: named enemy / monster / boss / battle (including the parent chain), or battle calls appear in events/code.</summary>
    Battle = 1,
    /// <summary>Dialogue: named npc / readable / dialog, or global.msg / msgsetloc / scr_text appears in code.</summary>
    Dialogue = 2,
    /// <summary>Cutscene: named cutscene / scene (including the parent chain), or the code is mostly room_goto / scr_bg.</summary>
    Cutscene = 3,
    /// <summary>Trigger: named trigger / marker / event, or only the Other_10 interaction event is present.</summary>
    Trigger = 4,
    /// <summary>Gizmo: named puzzle / switch / door / lever, or instance_create of the same kind appears in code.</summary>
    Gimmick = 5,
    /// <summary>Decor: has a sprite but no Step / Other events (takes no part in interactions).</summary>
    Decor = 6,
    /// <summary>Fallback: none of the above (controllers, pure-logic objects, placeholder objects without a sprite, etc.).</summary>
    Other = 7,
}

/// <summary>A category's display name / color / distribution text (shared by the GUI and the stats window).</summary>
public static class ObjectCategoryInfo
{
    /// <summary>Fixed order shared by the dropdown, stats table and canvas coloring (matches the decision order).</summary>
    public static readonly ObjectCategory[] All =
    {
        ObjectCategory.Collision, ObjectCategory.Battle, ObjectCategory.Dialogue, ObjectCategory.Cutscene,
        ObjectCategory.Trigger, ObjectCategory.Gimmick, ObjectCategory.Decor, ObjectCategory.Other,
    };

    /// <summary>Chinese display name (shared by dropdown items, the stats table and the status bar).</summary>
    public static string DisplayName(ObjectCategory category) => category switch
    {
        ObjectCategory.Collision => "Collision",
        ObjectCategory.Battle => "Battle",
        ObjectCategory.Dialogue => "Dialogue",
        ObjectCategory.Cutscene => "Cutscene",
        ObjectCategory.Trigger => "Trigger",
        ObjectCategory.Gimmick => "Gimmick",
        ObjectCategory.Decor => "Decor",
        _ => "Other",
    };

    /// <summary>One-line decision rationale (used for menu tooltips / stats-window hints).</summary>
    public static string RuleText(ObjectCategory category) => category switch
    {
        ObjectCategory.Collision => "name contains solid / block / collision / wall, or the sprite is spr_solid*",
        ObjectCategory.Battle => "name or parent chain contains enemy / monster / boss / battle / battletester, or the events call battle code",
        ObjectCategory.Dialogue => "name contains npc / readable / dialog, or the events use global.msg / msgsetloc / scr_text",
        ObjectCategory.Cutscene => "name or parent chain contains cutscene / scene, or the events are mainly room_goto / scr_bg",
        ObjectCategory.Trigger => "name contains trigger / marker / event, or it only has the Other_10 interaction event",
        ObjectCategory.Gimmick => "name contains puzzle / switch / door / lever, or the events instance_create similar objects",
        ObjectCategory.Decor => "has a sprite but no Step / Other events (does not participate in interaction)",
        _ => "none of the above",
    };

    /// <summary>Category color for canvas coloring (all readable on the dark canvas; alpha is fully opaque, the caller decides transparency).</summary>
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
    /// Joins the counts of the 8 categories into one line "battle 3 · dialogue 1 · gizmo 2"; returns "—" when all are 0.
    /// <paramref name="counts"/> are ordered as in <see cref="All"/>.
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
        if (total > 0) text += " (total " + total + ")";
        return text;
    }
}

/// <summary>
/// Category classification (P2-2's single source of truth). The core is the pure function
/// <see cref="ClassifyCore"/>: inputs are the object definition name + parent-chain name list + event list (+ optional sprite name and event-code samples),
/// and outputs <see cref="ObjectCategory"/>; it therefore does not depend on UndertaleModLib's concrete data structures, and self-tests can feed strings directly.
/// <see cref="Classify"/> is the cached convenience entry point: results are cached per object definition, so per-frame canvas coloring does not repeat the lexical checks.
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

    /// <summary>GameMaker event type index → type name (kept in sync with VanillaCode's table).</summary>
    private static readonly string[] EventTypeNames =
    {
        "Create", "Destroy", "Alarm", "Step", "Collision", "Keyboard", "Mouse", "Other",
        "Draw", "KeyPress", "KeyRelease", "Trigger", "CleanUp", "Gesture", "PreCreate",
    };

    private static readonly Dictionary<UndertaleGameObject, ObjectCategory> Cache =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>Number of cached classifications (self-tests use it to confirm caching actually works).</summary>
    public static int CacheCount => Cache.Count;

    /// <summary>Called after a file reload / opening a new file: old object references are replaced and the cache must be cleared.</summary>
    public static void InvalidateCache() => Cache.Clear();

    /// <summary>
    /// Classification core (pure function, no side effects, no data dependencies, directly testable).
    /// </summary>
    /// <param name="objectName">Object definition name, e.g. "obj_npc_toriel".</param>
    /// <param name="parentChain">Parent-object chain names (from the direct parent upward; null when there is no parent).</param>
    /// <param name="eventNames">Event name list, same format as VanillaCode: type name + underscore + subtype, e.g. "Step_0", "Other_10".</param>
    /// <param name="spriteName">Sprite name; empty = no sprite (never classified as Decor).</param>
    /// <param name="codeSamples">Optional event-code text snippets (decompiled GML). Omitted = only name / parent chain / event types are considered.</param>
    public static ObjectCategory ClassifyCore(
        string? objectName,
        IReadOnlyList<string>? parentChain,
        IReadOnlyList<string>? eventNames,
        string? spriteName = null,
        IReadOnlyList<string>? codeSamples = null)
    {
        // 1) Collision: highest priority. Negated names like obj_nonsolid_* are excluded by HasWord's non/not/no prefix.
        if (HasWord(objectName, CollisionWords)
            || HasWordChain(parentChain, CollisionWords)
            || IsSolidSprite(spriteName))
            return ObjectCategory.Collision;

        // 2) Battle: vanilla mechanics first — enemy base-class chains / battle fields in instances (mydmg|myself assigned at line start);
        //    battle infrastructure (controllers / the player base class) is excluded first, since it references battle flow itself. Name tokens are only a fallback.
        //    The list is shared with capability checks to avoid two sources of truth (see docs/ENTITY_ALIGNMENT.md).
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

        // 3) Dialogue: npc / readable / dialog; npc_room and npc_sign are covered by the npc entry.
        if (HasWord(objectName, DialogueWords)
            || HasWordChain(parentChain, DialogueWords)
            || HasText(objectName, "npc_room", "npc_sign", "readable")
            || HasTextChain(parentChain, "npc_room", "npc_sign", "readable")
            || HasCodeMarker(codeSamples, DialogueCodeMarkers))
            return ObjectCategory.Dialogue;

        // 4) Cutscene: cutscene / scene.
        if (HasWord(objectName, CutsceneWords)
            || HasWordChain(parentChain, CutsceneWords)
            || HasCodeMarker(codeSamples, CutsceneCodeMarkers))
            return ObjectCategory.Cutscene;

        // 5) Trigger: trigger / marker / event, or only a single Other_10 interaction event remains.
        if (HasWord(objectName, TriggerWords)
            || HasWordChain(parentChain, TriggerWords)
            || OnlyInteractionEvents(eventNames))
            return ObjectCategory.Trigger;

        // 6) Gizmo: puzzle / switch / door / lever (block was already classified as Collision above).
        if (HasWord(objectName, GimmickWords)
            || HasWordChain(parentChain, GimmickWords)
            || HasCodeMarker(codeSamples, GimmickCodeMarkers))
            return ObjectCategory.Gimmick;

        // 7) Decor: has a sprite but no Step / Other events (takes no part in interactions).
        if (!string.IsNullOrEmpty(spriteName)
            && !HasEventPrefix(eventNames, "step_")
            && !HasEventPrefix(eventNames, "other_"))
            return ObjectCategory.Decor;

        return ObjectCategory.Other;
    }

    /// <summary>
    /// Cached classification entry: name / parent chain / event types + sprite name. **Does not decompile event code** (decompiling a room's
    /// objects takes tens of seconds, and per-frame canvas coloring cannot afford that); when code features are needed, pass them explicitly to <see cref="ClassifyCore"/>
    /// <c>codeSamples</c>.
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

    /// <summary>Parent-object chain names (direct parent first, at most 12 levels, guarding against inheritance cycles).</summary>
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
    /// Event name list for an object (including the parent chain: an event defined on the child overrides the parent's; only undefined ones are inherited;
    /// matching GameMaker and VanillaCode.EnumerateEvents).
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

    /// <summary>Whether the name contains any word in <paramref name="words"/> (split into tokens on non-alphanumerics, case-insensitive).</summary>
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

    /// <summary>Whether the name contains a substring (case-insensitive); used for glued names like battletester.</summary>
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

    /// <summary>The sprite name is spr_solid* (the most common naming for collision masks).</summary>
    private static bool IsSolidSprite(string? spriteName)
        => !string.IsNullOrEmpty(spriteName)
           && spriteName.StartsWith("spr_solid", StringComparison.OrdinalIgnoreCase);

    /// <summary>The event list is non-empty and contains only Other_10 (the interaction event) — a typical "key/interaction trigger".</summary>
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

    /// <summary>Whether a characteristic call appears in the event-code samples (only matches when the caller explicitly supplied code).</summary>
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

    /// <summary>The "non / not / no" negation prefix: obj_nonsolid_* does not count as solid.</summary>
    private static bool IsNegated(string token, int index)
    {
        if (index >= 3 && string.CompareOrdinal(token, index - 3, "non", 0, 3) == 0) return true;
        if (index >= 3 && string.CompareOrdinal(token, index - 3, "not", 0, 3) == 0) return true;
        if (index >= 2 && string.CompareOrdinal(token, index - 2, "no", 0, 2) == 0) return true;
        return false;
    }

    /// <summary>Splits a name into lowercase tokens on non-alphanumerics (obj_npc_Toriel → obj / npc / toriel).</summary>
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
/// Object-list filter (P2-2): name/sprite-name filter **AND** category filter. It is a pure function so self-tests can directly assert
/// semantics such as "name + category combined" and "picking All does not change existing behavior" instead of constructing a whole EditorForm.
/// </summary>
public static class ObjectFilter
{
    /// <summary>
    /// <paramref name="textFilter"/> empty means no text filtering; <paramref name="categoryFilter"/> null means "all categories".
    /// Text matches the object name or sprite name (as before), case-insensitive.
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

    /// <summary>Counts with the filter applied (used by self-tests and the status bar).</summary>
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
