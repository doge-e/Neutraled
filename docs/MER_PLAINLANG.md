# MER's "Plain Language" Rework (2026-11-19)

Goal (the product positioning given by the user, m09525, originally in Chinese): **MER should lean more toward zero-knowledge editing than UTMT, while keeping code-editing capability**.
UTMT is made for people who understand the engine: screens full of `obj_npc_room`, `Other_10`, `depth 0`, `gml_Object_...`.
MER translates them into plain language, tucks the technical terms into an expandable "Technical details", and shows them in one click when you need to compare with UTMT.

## 1. Properties panel: one-line card + how the player triggers it

After selecting an entity, the top of the "Vanilla Interaction" area is a one-line card answering four questions:

```
What this is: interactable entity (talks) · when the player presses the interact key · has 824 dialogue lines (785 readable) · can add Neutraled dialogue · can add Neutraled cutscene.
```

- **Subject type** (the first word) is described by "how it deals with the player", not by engine classification:
  `battle-capable` → "battle unit"; has dialogue → "interactable entity (talks)"; otherwise fall back to the category name.
  (Example: the parent chain of `obj_npc_room` is `obj_interactablesolid → obj_solidblock` and the classification rules call it "collision",
  yet it says 824 lines — calling it "collision" only confuses zero-knowledge users, so the subject type prefers the capability decision.)
- **Trigger**: `when the player presses the interact key` (= vanilla `Other_10`).
- **Dialogue size**: total lines / readable lines.
- **What can be added in MER**: the dialogue / cutscene / battle that the Neutraled sidecar allows (from `EntityCapabilities.CanXxx`).

The line below, "how the player triggers it", puts the plain language and the raw engine name side by side: `when the player presses the interact key · Other_10`.

## 2. Technical details (`Technical details ▸` / `▾`)

Collapsed by default. Expanded it shows (for advanced users / when comparing with UTMT):

| Row | Content |
|---|---|
| Engine category | `collision` / `dialogue` / `cutscene` / `trigger` … (`ObjectCategoryRules.Classify`) |
| Parent object chain | `obj_interactablesolid → obj_solidblock` |
| Raw engine event name | `Other_10` |
| Text source | `lang: <chapter>/lang/lang_en.json (12660 entries)` |
| Text statistics | line counts for legacy msc text / lines with parameter substitution / unknown conditions |

The toggle is `EditorForm._showTech`; clicking the button calls `RebuildInspector()` and writes no files.

## 3. Plain-language mapping of event names (`HumanText.Event`)

| Engine name | Plain language |
|---|---|
| `Create_0` | when the instance is created |
| `PreCreate_0` | before the instance is created |
| `Destroy_0` | when the instance is destroyed |
| `Step_0/1/2` | every frame (Step) / (after obj_time) / (after physics) |
| `Draw_0` | draw every frame |
| `Draw_64` | when drawing the GUI |
| `Alarm_N` | when timer N fires |
| `KeyPress_N` | when <key name> is pressed (90 → Z) |
| `Collision_x` | when colliding with x |
| `Other_10` | **when the player presses the interact key** (DELTARUNE convention) |
| other `Other_N` | user event N (object-defined); 0/1/2/3/4/5/6/7/8/9/11 each have a dedicated name |
| `RoomStart/RoomEnd/GameStart/GameEnd` | on room entry / on room leave / on game start / on game end |

Unrecognized event names are **returned as is** (never empty), so no new event can vanish from the UI.

Where it is wired in:
- the properties panel's "how the player triggers it" and the one-line card;
- the `VanillaCodeDialog` event list (`when the player presses the interact key  (Other_10)  ·  824 lines (4 reachable)`, plain language first, raw name after);
- the "Event" column of `VanillaDialogueEditDialog` (`Row.EventHuman`; when filtering, both the plain language and the raw name match);
- `StoryScriptDialog` section headers (`obj_town_mid_sans_w · every frame (Step)`).

## 4. Code box: word wrap by default (readability first) + metadata bar

The decompiled text itself is "one statement per line, 4-space indent", but **a single statement can be very long**
(`global.msg[0] = stringsetloc("* …", "obj_npc_room_slash_Other_10_gml_13_0");` alone is 100+ characters).
With wrapping off and only a horizontal scrollbar, the window shows **a fragment that starts in the middle of a string**, which still reads as "one blob" —
so wrapping is now the default:

- `CodeEditor._wordWrap = true` (wrap by default), `ScrollBars = Vertical`; line numbers still mark only logical line starts.
- The "Word wrap" checkbox is checked by default. Only unchecking it switches to UTMT's non-wrapped view (in that case `ScrollBars.Both` is used,
  otherwise long lines are hard-clipped).
- The decompiled text itself is **character-for-character identical** to UTMT: the same `Underanalyzer` (`VanillaCode.Decompile`),
  one statement per line, trailing `;`, Allman braces, 4-space indent per level, original blank lines preserved. MER does no re-layout.

The metadata bar at the top of the code box (corresponding to UTMT's Name / Locals count / Arguments count / Offset):

```
gml_Object_obj_npc_room_Other_10 · instructions 8239 · locals 6 · arguments 0 · bytes 46152 | belongs to obj_npc_room · when the player presses the interact key
```

- "bytes" uses `UndertaleCode.Length` rather than UTMT's `Offset` (an offset is an internal file position, meaningless for editing;
  the byte count reflects the compiled size of this code).
- The right half always answers "which object's which event this code belongs to", so you never have to glance back and guess what is selected in the left list.

## 5. Self-test

`MapeditSelfTest` adds 11 `human:` assertions (Other_10 / Create_0 / Step_0 / Alarm_3 / KeyPress_90 /
unnumbered Other / empty string / unrecognized name / EventShort / ObjectShort / Depth), baseline 807 → **818 PASS / 0 FAIL**.

## 6. Not done yet

- **Disassembly tab** (UTMT's `Disassembly`): we would need to confirm whether UndertaleModLib/Underanalyzer exposes a disassembler;
  not verified, so not promised yet.
- **Syntax highlighting** in the code box (UTMT has it): MER uses a native TextBox with only a monospace font and a line-number gutter.
