namespace NtlMapEdit;

/// <summary>可以绑定到地图实体上的三类 Mod 内容。</summary>
public enum EntityAbility
{
    Battle,
    Dialogue,
    Cutscene,
}

/// <summary>实体的类型（决定它能加什么 Mod 内容）。</summary>
public enum EntityKind
{
    /// <summary>敌人：名字/父链含 enemy、monster、boss，或事件里有战斗标记。</summary>
    Enemy,
    /// <summary>可交互实体：NPC/标牌/门/商店等，或有 Other_10 交互事件。</summary>
    Interactive,
    /// <summary>墙、装饰、纯触发器之类的普通实体。</summary>
    Other,
}

/// <summary>
/// 单个实体的能力判定结果。UI 只拿它决定按钮/菜单项的 Enabled 与提示文字，
/// 不改任何保存数据——已经绑定的战斗/对话/剧情始终允许继续编辑。
/// </summary>
public sealed class EntityCapability
{
    public string ObjectName = "";
    public EntityKind Kind = EntityKind.Other;
    public bool HasInteractionEvent;
    public bool HasBattleMarker;
    /// <summary>对象事件里有 mydmg / myself 赋值（原版敌人的实例字段特征）。</summary>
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
        EntityKind.Enemy => "敌人",
        EntityKind.Interactive => "可交互实体",
        _ => "普通实体",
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

    /// <summary>一句话概括（状态栏 / 属性面板用）。</summary>
    public string Summary
    {
        get
        {
            var can = new List<string>();
            if (CanBattle) can.Add("战斗");
            if (CanDialogue) can.Add("对话");
            if (CanCutscene) can.Add("剧情");
            return KindLabel + "：可以添加 " + (can.Count == 0 ? "（无）" : string.Join(" / ", can));
        }
    }
}

/// <summary>
/// 实体能力判定：不是所有实体都能加战斗/对话/剧情。
/// 规则（保守，宁可禁用也不放行）：
///   * 敌人（名字或父链含 enemy / monster / boss，或事件代码里有战斗标记）→ 只能加战斗；
///   * 可交互实体（名字/父链含 interactable / npc / sign / door / shop / choicer / savepoint 等，
///     或对象事件里有 Other_10 交互事件）→ 只能加对话 / 剧情；
///   * 其余（墙、装饰、纯触发器……）→ 三者都禁用；
/// 需要强加时只能走「高级（忽略能力限制）」二级菜单并确认警告。
/// </summary>
public static class EntityCapabilities
{
    /// <summary>名字兜底：只有在拿不到任何原版机制证据时才用它（会漏判，见 docs/ENTITY_ALIGNMENT.md）。</summary>
    private static readonly string[] EnemyTokens =
    {
        "enemy", "monster", "boss",
    };

    /// <summary>原版敌人的父类（dump ch1..ch5 里敌人对象都挂在这些基类下）。ObjectCategory 也复用这份名单。</summary>
    public static readonly string[] EnemyBaseClasses =
    {
        "obj_enemy", "obj_darkener", "obj_monster",
    };

    /// <summary>
    /// 会写 mydmg/myself 但不是敌人的战斗基础设施（ObjectCategory 也复用这份名单）。obj_battlecontroller 自己也有 myself 字段（战斗槽位号），
    /// 不排除的话会被判成"敌人"。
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
    /// 判定一个对象实例能加什么。
    /// </summary>
    /// <param name="objectName">对象名（如 obj_bloxer_enemy）。</param>
    /// <param name="parentChain">父对象链（VanillaObjectInfo.ParentChain；可为空）。</param>
    /// <param name="hasInteractionEvent">是否有 Other_10 交互事件（含继承）。</param>
    /// <param name="hasBattleMarker">事件代码里是否出现战斗相关标记（见 <see cref="LooksLikeBattleCode"/>）。</param>
    /// <param name="hasBattleFields">对象自己的事件里是否给 mydmg / myself 赋值（见 <see cref="LooksLikeBattleFields"/>）。</param>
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

        // 原版机制优先：父类 + 实例战斗字段；名字 token 只作兜底（dump ch1 实测会漏 obj_headhathy / obj_joker / obj_rudinnranger）。
        bool heroChain = parentChain != null && parentChain.Any(p => string.Equals(p, "obj_heroparent", StringComparison.OrdinalIgnoreCase));
        bool enemy = HasAnyToken(chain, EnemyBaseClasses)
                     || (hasBattleFields && !heroChain && !HasAnyToken(chain, BattleInfrastructure))
                     || HasAnyToken(chain, EnemyTokens);
        bool interactive = hasInteractionEvent || HasAnyToken(chain, InteractiveTokens);

        var nameTag = string.IsNullOrWhiteSpace(objectName) ? "该对象" : objectName;

        if (enemy)
        {
            cap.Kind = EntityKind.Enemy;
            cap.CanBattle = true;
            cap.DialogueBlockedReason =
                nameTag + " 是敌人（名字/父链含 enemy / monster / boss）：敌人默认只能配战斗。" +
                "如需强加对话，请用画布右键 → 高级（忽略能力限制）→ 强制添加对话。";
            cap.CutsceneBlockedReason =
                nameTag + " 是敌人（名字/父链含 enemy / monster / boss）：敌人默认只能配战斗。" +
                "如需强加剧情，请用画布右键 → 高级（忽略能力限制）→ 强制添加剧情。";
        }
        else if (interactive)
        {
            cap.Kind = EntityKind.Interactive;
            cap.CanDialogue = true;
            cap.CanCutscene = true;
            cap.BattleBlockedReason =
                nameTag + " 是可交互实体（" +
                (hasInteractionEvent ? "有 Other_10 交互事件" : "名字/父链含 npc / sign / door / shop 等") +
                "），不是敌人，不能直接加战斗。如需强加，请用画布右键 → 高级（忽略能力限制）→ 强制添加战斗。";
        }
        else
        {
            cap.Kind = EntityKind.Other;
            string why = nameTag + " 既不是敌人（名字/父链不含 enemy / monster / boss，事件里也没有战斗标记），" +
                         "也不是可交互实体（没有 Other_10 交互事件，名字/父链不含 npc / sign / door / shop 等）。" +
                         "墙、装饰、纯触发器这类实体不支持添加战斗/对话/剧情。";
            cap.BattleBlockedReason = why;
            cap.DialogueBlockedReason = why;
            cap.CutsceneBlockedReason = why;
        }

        // 战斗标记：事件代码里出现战斗流程（global.fighting / mnfight / scr_battle…）。
        // 战斗基础设施（控制器 / 主角基类）不因这条放行 —— 它们自己也引用战斗流程。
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
    /// 对象事件里是否给敌人实例字段赋值（mydmg / myself）。这是原版敌人的真实特征：
    /// ch1 的 obj_headhathy / obj_joker / obj_rudinnranger 名字里没有 enemy/boss/monster，
    /// 但都有 <c>mydmg = …</c> / <c>myself = …</c>；而 global.myfight / global.monsterinstance[i].myself
    /// 属于战斗控制器，行首带 global.，不会命中。
    /// </summary>
    public static bool LooksLikeBattleFields(string? code)
    {
        if (string.IsNullOrEmpty(code)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(code, @"(?m)^[ \t]*(mydmg|myself)[ \t]*=");
    }

    /// <summary>事件代码是否像「战斗流程」代码（用于允许给带战斗标记的对象加战斗）。</summary>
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
