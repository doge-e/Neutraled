namespace NtlMapEdit;

/// <summary>The three kinds of Mod content that can be bound to a map entity.</summary>
public enum EntityAbility
{
    Battle,
    Dialogue,
    Cutscene,
}

/// <summary>Entity kind (decides which Mod content it can take).</summary>
public enum EntityKind
{
    /// <summary>Enemy: the name/parent chain contains enemy, monster or boss, or the events carry battle markers.</summary>
    Enemy,
    /// <summary>Interactive entity: NPC/sign/door/shop and the like, or it has an Other_10 interact event.</summary>
    Interactive,
    /// <summary>Plain entity such as a wall, decoration or pure trigger.</summary>
    Other,
}

/// <summary>
/// Capability verdict for a single entity. The UI uses it only to set a button/menu item's Enabled and hint text;
/// it never changes saved data — battle/dialogue/cutscene content that is already bound can always keep being edited.
/// </summary>
public sealed class EntityCapability
{
    public string ObjectName = "";
    public EntityKind Kind = EntityKind.Other;
    public bool HasInteractionEvent;
    public bool HasBattleMarker;
    /// <summary>The object's events assign mydmg / myself (an instance-field trait of vanilla enemies).</summary>
    public bool HasBattleFields;

    public bool CanBattle;
    public bool CanDialogue;
    public bool CanCutscene;

    public string? BattleBlockedReason;
    public string? DialogueBlockedReason;
    public string? CutsceneBlockedReason;

    public bool Any => CanBattle || CanDialogue || CanCutscene;

    public string KindLabel => Kind switch
    {
        EntityKind.Enemy => "Enemy",
        EntityKind.Interactive => "Interactive entity",
        _ => "Plain entity",
    };

    public bool Allows(EntityAbility ability) => ability switch
    {
        EntityAbility.Battle => CanBattle,
        EntityAbility.Dialogue => CanDialogue,
        _ => CanCutscene,
    };

    public string? BlockedReason(EntityAbility ability) => ability switch
    {
        EntityAbility.Battle => BattleBlockedReason,
        EntityAbility.Dialogue => DialogueBlockedReason,
        _ => CutsceneBlockedReason,
    };

    /// <summary>One-sentence summary (used by the status bar / properties panel).</summary>
    public string Summary
    {
        get
        {
            var can = new List<string>();
            if (CanBattle) can.Add("Battle");
            if (CanDialogue) can.Add("Dialogue");
            if (CanCutscene) can.Add("Cutscene");
            return KindLabel + ": can add " + (can.Count == 0 ? "(none)" : string.Join(" / ", can));
        }
    }
}

/// <summary>
/// Entity capability rules: not every entity can take battle/dialogue/cutscene content.
/// Rules (conservative: prefer disabling over letting through):
///   * Enemy (name or parent chain contains enemy / monster / boss, or the event code has battle markers) → battle only;
///   * Interactive entity (name/parent chain contains interactable / npc / sign / door / shop / choicer / savepoint etc.,
///     or the object's events have an Other_10 interact event) → dialogue / cutscene only;
///   * Everything else (wall, decoration, pure trigger...) → all three disabled;
/// Forcing content is only possible through the "Advanced (ignore capability limits)" submenu, confirming the warning.
/// </summary>
public static class EntityCapabilities
{
    /// <summary>Name fallback: used only when no vanilla-mechanism evidence is available (it misses cases; see docs/ENTITY_ALIGNMENT.md).</summary>
    private static readonly string[] EnemyTokens =
    {
        "enemy", "monster", "boss",
    };

    /// <summary>Parent classes of vanilla enemies (in the ch1..ch5 dumps all enemy objects hang under these bases). ObjectCategory reuses this list too.</summary>
    public static readonly string[] EnemyBaseClasses =
    {
        "obj_enemy", "obj_darkener", "obj_monster",
    };

    /// <summary>
    /// Battle infrastructure that writes mydmg/myself but is not an enemy (ObjectCategory reuses this list too). obj_battlecontroller itself has a myself field (battle slot number),
    /// and without excluding it, it would be judged an enemy.
    /// </summary>
    public static readonly string[] BattleInfrastructure =
    {
        "obj_battlecontroller", "obj_heroparent",
    };

    private static readonly string[] InteractiveTokens =
    {
        "interactable", "npc", "sign", "door", "shop", "choicer", "savepoint", "readable",
        "bookshelf", "tree", "chest", "lever", "switch", "button", "bed", "fountain",
        "vending", "elevator", "mailbox", "trash", "sink", "fridge", "computer", "phone",
    };

    /// <summary>
    /// Decides what an object instance can take.
    /// </summary>
    /// <param name="objectName">Object name (e.g. obj_bloxer_enemy).</param>
    /// <param name="parentChain">Parent object chain (VanillaObjectInfo.ParentChain; may be null).</param>
    /// <param name="hasInteractionEvent">Whether there is an Other_10 interact event (inheritance included).</param>
    /// <param name="hasBattleMarker">Whether battle-related markers appear in the event code (see <see cref="LooksLikeBattleCode"/>).</param>
    /// <param name="hasBattleFields">Whether the object's own events assign mydmg / myself (see <see cref="LooksLikeBattleFields"/>).</param>
    public static EntityCapability Evaluate(string objectName, IReadOnlyList<string>? parentChain,
        bool hasInteractionEvent, bool hasBattleMarker, bool hasBattleFields = false)
    {
        var cap = new EntityCapability
        {
            ObjectName = objectName ?? "",
            HasInteractionEvent = hasInteractionEvent,
            HasBattleMarker = hasBattleMarker,
            HasBattleFields = hasBattleFields,
        };

        string chain = ((objectName ?? "") + " " + string.Join(" ", parentChain ?? Array.Empty<string>()))
            .ToLowerInvariant();

        // Vanilla mechanisms first: parent classes + instance battle fields; name tokens are only a fallback (measurements on the ch1 dump miss obj_headhathy / obj_joker / obj_rudinnranger).
        bool heroChain = parentChain != null && parentChain.Any(p => string.Equals(p, "obj_heroparent", StringComparison.OrdinalIgnoreCase));
        bool enemy = HasAnyToken(chain, EnemyBaseClasses)
                     || (hasBattleFields && !heroChain && !HasAnyToken(chain, BattleInfrastructure))
                     || HasAnyToken(chain, EnemyTokens);
        bool interactive = hasInteractionEvent || HasAnyToken(chain, InteractiveTokens);

        var nameTag = string.IsNullOrWhiteSpace(objectName) ? "this object" : objectName;

        if (enemy)
        {
            cap.Kind = EntityKind.Enemy;
            cap.CanBattle = true;
            cap.DialogueBlockedReason =
                nameTag + " is an enemy (name/parent chain contains enemy / monster / boss): enemies can only have battles by default." +
                "To force a dialogue, use canvas right-click → Advanced (ignore capability limits) → Force add dialogue.";
            cap.CutsceneBlockedReason =
                nameTag + " is an enemy (name/parent chain contains enemy / monster / boss): enemies can only have battles by default." +
                "To force a cutscene, use canvas right-click → Advanced (ignore capability limits) → Force add cutscene.";
        }
        else if (interactive)
        {
            cap.Kind = EntityKind.Interactive;
            cap.CanDialogue = true;
            cap.CanCutscene = true;
            cap.BattleBlockedReason =
                nameTag + " is an interactive entity (" +
                (hasInteractionEvent ? "has an Other_10 interaction event" : "name/parent chain contains npc / sign / door / shop etc.") +
                "), not an enemy, so a battle cannot be added directly. To force one, use canvas right-click → Advanced (ignore capability limits) → Force add battle.";
        }
        else
        {
            cap.Kind = EntityKind.Other;
            string why = nameTag + " is neither an enemy (name/parent chain does not contain enemy / monster / boss, and its events have no battle markers)," +
                         "nor an interactive entity (no Other_10 interaction event, and name/parent chain does not contain npc / sign / door / shop etc.)." +
                         "Entities such as walls, decorations, and pure triggers do not support adding battles/dialogues/cutscenes.";
            cap.BattleBlockedReason = why;
            cap.DialogueBlockedReason = why;
            cap.CutsceneBlockedReason = why;
        }

        // Battle markers: the event code references battle flow (global.fighting / mnfight / scr_battle...).
        // Battle infrastructure (controllers / hero base classes) is not allowed through by this rule — they reference battle flow themselves.
        bool infrastructure = HasAnyToken(chain, BattleInfrastructure);
        if (hasBattleMarker && !infrastructure && !cap.CanBattle)
        {
            cap.CanBattle = true;
            cap.BattleBlockedReason = null;
            if (cap.Kind == EntityKind.Other) cap.Kind = EntityKind.Enemy;
        }

        return cap;
    }

    /// <summary>
    /// Whether the object's events assign the enemy instance fields (mydmg / myself). This is a real trait of vanilla enemies:
    /// ch1's obj_headhathy / obj_joker / obj_rudinnranger have no enemy/boss/monster in their names,
    /// but all have <c>mydmg = …</c> / <c>myself = …</c>; while global.myfight / global.monsterinstance[i].myself
    /// belong to the battle controller and start with global., so they do not match.
    /// </summary>
    public static bool LooksLikeBattleFields(string? code)
    {
        if (string.IsNullOrEmpty(code)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(code, @"(?m)^[ \t]*(mydmg|myself)[ \t]*=");
    }

    /// <summary>Whether the event code looks like "battle flow" code (used to allow battle content on objects with battle markers).</summary>
    public static bool LooksLikeBattleCode(string? code)
    {
        if (string.IsNullOrEmpty(code)) return false;
        return code.Contains("global.fighting", StringComparison.OrdinalIgnoreCase)
               || code.Contains("global.mnfight", StringComparison.OrdinalIgnoreCase)
               || code.Contains("scr_battle", StringComparison.OrdinalIgnoreCase)
               || code.Contains("obj_battle", StringComparison.OrdinalIgnoreCase)
               || code.Contains("battle_start", StringComparison.OrdinalIgnoreCase)
               || code.Contains("ntlb_start_battle", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasAnyToken(string haystack, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
