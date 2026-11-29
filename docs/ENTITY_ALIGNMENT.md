# Aligning Entity Interaction with Vanilla (Systemic-Problem Audit)

What this line of work fixes is not "the dialogue editor is hard to use" but a systemic bias:
**MER presents Neutraled's own sidecar model as "this entity's implementation", so the user cannot tell which parts are vanilla and which are mod additions;
moreover capability decisions and rendering rely on names and guesswork instead of mechanism evidence.**

The user's own words (m05515, originally in Chinese): "Entity interaction is inconsistent with the vanilla way everywhere; I was only giving an example, and that does not mean it is only about dialogue editing. I asked before that it was just an example; what you need to solve is the systemic problem."

## List of systemic problems

| # | Symptom | Root cause | Evidence | Status |
|---|------|------|------|------|
| 1 | Right-clicking "Edit this entity's battle/dialogue/cutscene…" opens a Neutraled sidecar edit box that has nothing to do with the vanilla implementation of that entity, and the UI draws no distinction | The three items call `EditInstanceBattle/Dialogue/Cutscene` directly and write `BattlesFile{Battles, Dialogues, Cutscenes, Settings, TextOverrides, RoomPatches, NewRooms}`, unrelated to `scr_text` / `global.msg` in the vanilla `Other_10` | `EditorForm.cs:4032-4034`; `BattleData.cs:10-28` | **Fixed**: menu layering (vanilla interaction → Neutraled additions) |
| 2 | Capability decisions (whether battles/dialogue can be added) guess from the object name, so `obj_headhathy`, `obj_joker`, `obj_rudinnranger` were missed and judged "not an enemy" | Only name tokens (enemy/monster/boss) were matched, ignoring the vanilla mechanism | Of the 311 objects in the ch1 dump, 16 have "enemy" in the name, but 26 carry `mydmg/myself/myfight` fields | **Fixed**: parent class chain + instance battle fields |
| 3 | The same decision logic then over-corrects: `obj_battlecontroller` (battle controller) and `obj_heroparent` (hero base class) were treated as enemies because they themselves write `myself = 0` | Same as above | `obj_battlecontroller` has `global.myfight = 0;` / `global.monsterinstance[i].myself = i;` / `myself = 0;` | **Fixed**: excluded via an infrastructure list |
| 4 | Dialogue source showed the typewriter control codes verbatim (`\\E0`, `^`, `/`, `%`, `&`), so what MER displayed differed from what the player sees | It previously did `Text.Replace(" / ", " ⏎ ")` directly — pure guesswork | `obj_writer.gml:496-611` (parsing), `:1070-1105` (halt semantics) | **Fixed**: `VanillaText` renders by the vanilla rules |
| 5 | Object classification (collision/battle/dialogue/…) relied only on name tokens and a few code markers: `obj_headhathy`/`obj_joker` were not classified as "battle", while `obj_battlecontroller` was | Same source as #2, but only affected filtering and coloring | `ObjectCategory.cs:111-118` | **Fixed**: reuse the same mechanism list |
| 6 | Automated tests read `flags` from `state.json` to decide whether the B-side took effect and got a lagging snapshot | `state.json` is fully rewritten every second, not a live value | `docs/AGENT_PROTOCOL.md` §8 item 18 | **Fixed** (docs + test scripts all switched to `eval`) |

## Fix principles (apply these to all new features from now on)

1. **Vanilla first**: for any "edit this entity" entry point, the first item must be "how it is implemented in vanilla" (read-only is enough); mod-side editing comes after and is explicitly labeled.
2. **Mechanism over names**: capability/classification decisions look first at the parent class chain and the real fields in instances/events; name tokens are only a fallback.
3. **Falsifiable**: every decision must point to a source location or runtime data; "it looks like" is not acceptable.
4. **Render by vanilla semantics**: text, conditions and reachability always follow the vanilla scripts, never guesswork.

## What landed this round

### Capability decisions now use mechanism (`EntityCapabilities.cs`)

```csharp
// Enemy base classes: objects deriving from these are definitely enemies
private static readonly string[] EnemyBaseClasses = { "obj_enemy", "obj_darkener", "obj_monster" };
// Battle infrastructure: they also write myself / global.myfight, but they are not enemies
private static readonly string[] BattleInfrastructure = { "obj_battlecontroller", "obj_heroparent" };

public static bool LooksLikeBattleFields(string? code)
    => Regex.IsMatch(code ?? "", @"(?m)^[ \t]*(mydmg|myself)[ \t]*=");
```

Decision order: enemy base class → battle fields in the instance (excluding the hero chain and infrastructure) → name token fallback.
The new signature of `Evaluate`:

```csharp
Evaluate(string objectName, IReadOnlyList<string>? parentChain,
         bool hasInteractionEvent, bool hasBattleMarker, bool hasBattleFields = false)
```

The "if the event contains a battle call, allow adding battles" fallback also got the infrastructure exclusion; otherwise `obj_battlecontroller` would still pass.

9 new self-test assertions (`MapeditSelfTest.cs`), baseline 734 → **743 PASS / 0 FAIL**.

### Classification reuses the same list (`ObjectCategory.cs`)

`EntityCapabilities.EnemyBaseClasses` / `BattleInfrastructure` were made public and are reused by classification as the single source of truth:

```csharp
bool battleInfra   = HasText(objectName, EntityCapabilities.BattleInfrastructure) || HasTextChain(parentChain, …);
bool enemyMechanism = HasTextChain(parentChain, EntityCapabilities.EnemyBaseClasses)
                      || (codeSamples != null && codeSamples.Any(EntityCapabilities.LooksLikeBattleFields));
if (!battleInfra && (enemyMechanism || (!heroChain && HasWord(objectName, BattleWords)) || …))
    return ObjectCategory.Battle;
```

4 more assertions were then added (`obj_headhathy` classifies as battle by fields / classifies as battle via the base chain / `obj_battlecontroller` does not classify as battle / the hero family does not classify as battle),
baseline **747 PASS / 0 FAIL**.

### Text rendered by the vanilla typewriter (`VanillaText.cs`)

| Marker | Vanilla behavior | MER rendering |
|------|----------|----------|
| `&` | line break (`wy += vspace`) | `\n` |
| `|` | horizontal spacing | a space |
| `^` | skip the next character (escape) | discard both |
| `/` | halt=1, wait for Z to continue | line break |
| `%` | halt=2 or `scr_nextmsg()` | line break |
| `%` + `%` | `instance_destroy` (end) | truncate |
| `\\E0` `\\F0` etc. | three-character control codes (face/font) | discard |

`VanillaDialogueLine.PlayerText` is the newly added rendering used by the UI; `DisplayText` is left as is to avoid breaking existing assertions.

### Right-click menu layering (`EditorForm.cs`)

```
Properties…
Edit this entity's vanilla interaction (code + dialogue)…     ← new, read-only, opens VanillaCodeDialog
────────────────────────────
Neutraled extra battle…                                       ← formerly "Edit this entity's battle…"
Neutraled extra dialogue…                                     ← formerly "Edit this entity's dialogue…"
Neutraled extra cutscene…                                     ← formerly "Edit this entity's cutscene…"
Edit this room's vanilla dialogue (text override)…
Advanced (ignore capability limits) ▸
```

All three got a tooltip: "Neutraled sidecar content (not present in the vanilla data) … to change the vanilla implementation use the item above".
`ShowVanillaInteraction(inst)` reuses `ShowVanillaViewer` → `new VanillaCodeDialog(..., inst.ObjectDefinition, ..., inst.X, inst.Y, info, inst.CreationCode, inst.PreCreateCode)`,
so what you see is the dialogue reachable by **this instance** in the current room/coordinates, not a static list for the whole object.

## Not done yet

- Mod layering in the sidecar dialogs: all three dialog titles got the `Neutraled extra` prefix; `DialogueEditDialog` additionally has a permanent orange hint at the top (it is what `EditInstanceDialogue` uses most). `BattleEditDialog` / `CutsceneEditDialog` still have no banner inside (their layout differs, so refitting costs a bit more).
- The chain by which `TextOverrides` (vanilla dialogue text override for this room) takes effect is not explained in the UI — after editing, the user does not know how it is substituted at runtime.
