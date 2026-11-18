# 实体交互与原版对齐（通病审计）

这条线要解决的不是「对话编辑器不好用」，而是一个系统性偏差：
**MER 把 Neutraled 自造的侧车模型当成「这个实体的实现」呈现，用户看不出哪些是原版、哪些是 mod 新增；
判定与渲染又靠名字和猜测，缺少机制依据。**

用户原话（m05515）：「实体交互都与原版的方式不一致，我只是举例而已，并不代表只有对话编辑，我之前也有只是举一个例子的要求，你要解决的是通病。」

## 通病清单

| # | 现象 | 根因 | 证据 | 状态 |
|---|------|------|------|------|
| 1 | 右键「编辑此实体的战斗/对话/剧情…」打开的是 Neutraled 侧车编辑框，与原版该实体毫无关系，界面上没有任何区分 | 三项直接调 `EditInstanceBattle/Dialogue/Cutscene`，写 `BattlesFile{Battles, Dialogues, Cutscenes, Settings, TextOverrides, RoomPatches, NewRooms}`，与原版 `Other_10` 里的 `scr_text` / `global.msg` 无关 | `EditorForm.cs:4032-4034`；`BattleData.cs:10-28` | **已修**：菜单分层（原版交互 → Neutraled 附加） |
| 2 | 能力判定（能不能加战斗/对话）按对象名猜，`obj_headhathy`、`obj_joker`、`obj_rudinnranger` 被漏判成「不是敌人」 | 只匹配名字 token（enemy/monster/boss），不看原版机制 | ch1 dump 311 个对象里 16 个名字含 enemy，但 26 个带 `mydmg/myself/myfight` 字段 | **已修**：父类链 + 实例战斗字段 |
| 3 | 同一套判定反过来误判：`obj_battlecontroller`（战斗控制器）、`obj_heroparent`（主角基类）因为自己写了 `myself = 0` 被当成敌人 | 同上 | `obj_battlecontroller` 有 `global.myfight = 0;` / `global.monsterinstance[i].myself = i;` / `myself = 0;` | **已修**：基础设施名单排除 |
| 4 | 对白原文把打字机控制码原样显示（`\\E0`、`^`、`/`、`%`、`&`），MER 里看到的和玩家看到的不一样 | 之前直接 `Text.Replace(" / ", " ⏎ ")`，纯猜 | `obj_writer.gml:496-611`（解析）、`:1070-1105`（halt 语义） | **已修**：`VanillaText` 按原版规则渲染 |
| 5 | 对象分类（碰撞/战斗/对话/…）只靠名字 token 与少量代码标记，`obj_headhathy`/`obj_joker` 归不到「战斗」，`obj_battlecontroller` 反而归「战斗」 | 与 #2 同源，但只影响筛选与上色 | `ObjectCategory.cs:111-118` | **已修**：复用同一份机制名单 |
| 6 | 自动测试读 `state.json` 的 `flags` 判断 B 面是否生效，读到的是滞后快照 | `state.json` 每秒整份覆写，不是实时值 | `docs/AGENT_PROTOCOL.md` §8 第 18 条 | **已修**（文档 + 测试脚本一律改 `eval`） |

## 修复原则（后续新增功能照此执行）

1. **原版优先**：任何「编辑这个实体」的入口，第一项必须是「原版里它是怎么实现的」（只读即可），mod 侧的编辑排在后面并显式标注。
2. **机制优先于名字**：能力/分类判定先看父类链与实例/事件里的真实字段，名字 token 只作兜底。
3. **可证伪**：每条判定都要能指出源码位置或运行时数据；不接受「看起来像」。
4. **渲染按原版语义**：文本、条件、可达性一律照原版脚本走，不猜。

## 本轮落地

### 能力判定改按机制（`EntityCapabilities.cs`）

```csharp
// 敌人基类：派生自这些类的对象一定是敌人
private static readonly string[] EnemyBaseClasses = { "obj_enemy", "obj_darkener", "obj_monster" };
// 战斗基础设施：它们自己也写 myself / global.myfight，但不是敌人
private static readonly string[] BattleInfrastructure = { "obj_battlecontroller", "obj_heroparent" };

public static bool LooksLikeBattleFields(string? code)
    => Regex.IsMatch(code ?? "", @"(?m)^[ \t]*(mydmg|myself)[ \t]*=");
```

判定顺序：敌人基类 → 实例里的战斗字段（排除主角链与基础设施）→ 名字 token 兜底。
`Evaluate` 的新签名：

```csharp
Evaluate(string objectName, IReadOnlyList<string>? parentChain,
         bool hasInteractionEvent, bool hasBattleMarker, bool hasBattleFields = false)
```

「事件里有战斗调用就给加战斗」这条兜底也加了基础设施排除，否则 `obj_battlecontroller` 仍会被放行。

自测新增 9 条（`MapeditSelfTest.cs`），基线 734 → **743 PASS / 0 FAIL**。

### 分类判定复用同一份名单（`ObjectCategory.cs`）

`EntityCapabilities.EnemyBaseClasses` / `BattleInfrastructure` 改为 public，作为单一真相源被分类复用：

```csharp
bool battleInfra   = HasText(objectName, EntityCapabilities.BattleInfrastructure) || HasTextChain(parentChain, …);
bool enemyMechanism = HasTextChain(parentChain, EntityCapabilities.EnemyBaseClasses)
                      || (codeSamples != null && codeSamples.Any(EntityCapabilities.LooksLikeBattleFields));
if (!battleInfra && (enemyMechanism || (!heroChain && HasWord(objectName, BattleWords)) || …))
    return ObjectCategory.Battle;
```

又加 4 条断言（`obj_headhathy` 按字段归战斗 / 基类链归战斗 / `obj_battlecontroller` 不归战斗 / 主角系不归战斗），
基线 **747 PASS / 0 FAIL**。

### 文本按原版打字机渲染（`VanillaText.cs`）

| 标记 | 原版行为 | MER 渲染 |
|------|----------|----------|
| `&` | 换行（`wy += vspace`） | `\n` |
| `|` | 水平间距 | 空格 |
| `^` | 跳过下一个字符（转义） | 丢弃两者 |
| `/` | halt=1，等 Z 继续 | 换行 |
| `%` | halt=2 或 `scr_nextmsg()` | 换行 |
| `%` + `%` | `instance_destroy`（结束） | 截断 |
| `\\E0` `\\F0` 等 | 三字符控制码（表情/字体） | 丢弃 |

`VanillaDialogueLine.PlayerText` 是新加给 UI 用的渲染结果；`DisplayText` 保持原样，避免破坏既有断言。

### 右键菜单分层（`EditorForm.cs`）

```
属性…
编辑此实体的原版交互（代码 + 对白）…     ← 新增，只读，打开 VanillaCodeDialog
────────────────────────────
Neutraled 附加战斗…                     ← 原「编辑此实体的战斗…」
Neutraled 附加对话…                     ← 原「编辑此实体的对话…」
Neutraled 附加剧情…                     ← 原「编辑此实体的剧情…」
编辑本房间原版对话（文本覆盖）…
高级（忽略能力限制） ▸
```

三项都加了 tooltip：「Neutraled 侧车内容（原版数据里没有）……改原版实现请用上一项」。
`ShowVanillaInteraction(inst)` 复用 `ShowVanillaViewer` → `new VanillaCodeDialog(..., inst.ObjectDefinition, ..., inst.X, inst.Y, info, inst.CreationCode, inst.PreCreateCode)`，
所以看到的是**这个实例**在当前房间/坐标下的可达对白，不是全对象的静态清单。

## 还没做的

- 侧车对话框的 mod 分层：三个对话框标题都加了 `Neutraled 附加` 前缀；`DialogueEditDialog` 顶部另有一条常驻橙色提示（`EditInstanceDialogue` 用得最多）。`BattleEditDialog` / `CutsceneEditDialog` 内部还没有 banner（布局结构不同，改造成本高一点）。
- `TextOverrides`（本房间原版对话文本覆盖）的生效链路在 UI 上没有说明——用户改完不知道运行时怎么被替换。
