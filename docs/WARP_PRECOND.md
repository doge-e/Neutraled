# WARP_PRECOND — Investigation of the "entry precondition" for warping into each room

> Purpose: warp skips the normal flow (the previous room's Create / Room Start / cutscene / event chain),
> so some rooms throw a GameMaker `Code Error` as soon as you enter. This file records **which precondition each failing room is missing**,
> and how to fill that condition in automatically. Probed by `agentmode/traverse/_precond_probe.py`; conclusions are backfilled into `docs/SURVEY_FULL.md` §3.

## 0. One-line conclusion

The crashes are not random; they fall into **four classes** (summarized from 149+279+247+329 rooms measured across ch1–ch4).
**The first three classes are inherent limitations of warp (not project bugs); the fourth is our own bug (already fixed)**:
1. **The room's branch initialization never ran**: object `Create_0` assigns by `room` / `global.entrance` / `global.flag` branches, the branch conditions do not hold when warping ⇒ the variable is never assigned ⇒ `Step_0`/`Draw_0` reads it on the first frame ⇒ `Variable obj_x.var(...) not set before reading it.`
   Typical: `obj_flowershop_event.con` (entrance≠1), `obj_savepoint.room_cc_throneroom` (a cross-chapter resource name), `obj_mainchara.tower_shake_xoffset` (ch4, the Draw event runs every frame).
2. **The stage-actor reference was never established**: `Create_0` assigns `.su` / `.ra` / `.su_actor` as a reference to a cutscene actor instance, but when warping that instance does not exist at all ⇒ the first Step frame reads it ⇒ also `not set`, but the root cause is a **missing instance**, not a missing variable.
   Typical: ch3's `obj_ch3_GSA02.ra` / `obj_ch3_GSB02.su_actor` / `obj_ch3_PTB04_shelter.su`, plus `obj_ch3_gameshow`'s `Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'`.
3. **An instance reference is written as an invalid object index**: some variable is assigned `-163040246` (a constant magic number, not a random value) ⇒ `Unable to find instance for object index -163040246`.
4. **Cross-chapter snapshot contamination (Neutraled's own bug, already fixed)**: story snapshots are stored flat by room resource index in a **cross-chapter shared** directory, and applying them **unconditionally rewrites** `global.chapter` ⇒ a ch4 warp applied a ch1/ch2 snapshot, `global.chapter` became 1/2, and the new room's `obj_mainchara.Create_0` failed the `if (global.chapter == 4)` branch ⇒ `tower_shake_xoffset` was never assigned ⇒ `Draw_0` was guaranteed to crash on the first frame.
   Symptom: in ch4 "almost every real room crashes" (61.9% real-room crash rate before the fix). Fix: the snapshot directory is isolated per chapter as `snap/ch<N>/`, and the chapter number is validated before applying (`api/ntl_snap.gml`, changed by lead and force-redeployed); verification script `_verify_ch4_snap.py`: `room_krishallway` / `room_torroom` / `room_krisroom` all ok, `eval gml.get_global("chapter")` = 4.
   **Corollary (partially verified)**: ch2's 11 `obj_savepoint.room_cc_throneroom` rooms share the same root cause — `_verify_savepoint.py --chapter 2` measured **10/11 rooms ok directly under fresh-snap (no old snapshot)**, `eval chapter` = 2, `ntl_snap_reject` = 0.

The correspondence between classes and "can it be filled in automatically" (report `docs/SURVEY_FULL.md` §2 reason codes): ① mostly fixable (just find that global), ②③ basically not fixable (an instance/resource must be supplied) ⇒ classified as `needs_story_state` / `needs_instance`, not counted as bugs.

**Key lesson**: before classifying a crash as a "vanilla dead branch / inherent warp limitation", first confirm **whether the snapshot state is clean**. ch4's `tower_shake_xoffset` was once classified as an "unreachable branch in normal flow" when it was in fact our own snapshot contamination — the test is "does the same room still crash when rerun with `--fresh-snap` (which moves all old snapshots of that chapter away)", see §2.1.

## 1. Source-level root causes located so far

### room_flowershop_2f (#25, chapter1)

Original error text:

```
ERROR in action number 1 of Step Event0 for object obj_flowershop_event:
Variable obj_flowershop_event.con(100186, -2147483648) not set before reading it.
at gml_Object_obj_flowershop_event_Step_0
```

`obj_flowershop_event`'s `Create_0` assigns `con` in only two cases:

| Branch | Condition | Assignment |
|---|---|---|
| Flower shop 1F | `room == 24` | `con = 1` (unconditional) |
| Flower shop 2F | `room == 25` **and** `global.entrance == 1` | `con = -1`; otherwise `visible = 0` and **no assignment** |

And the first line of `Step_0` is `if (con > 0 && con < 50)` ⇒
**when warping into room 25 with `global.entrance != 1`, `con` is never defined and the first frame is guaranteed to crash**.

This is not "the instance was destroyed", and no snapshot fix is needed — just set `global.entrance` to 1 **before** warping:

```
exec gml.set_global("entrance", 1)
warp room_flowershop_2f
```

(`gml.set_global` is in `api/ntl_call_host.gml:213-216`; the console `exec` goes through Lua, see `api/ntl_console_exec.gml:80`.)

### room_castle_town (#55, chapter2) and 10 other rooms: ch1 room names in obj_savepoint / obj_castle_torch

Original error text:

```
ERROR in action number 1 of Create Event for object obj_savepoint:
Variable obj_savepoint.room_cc_throneroom(103705, -2147483648) not set before reading it.
at gml_Object_obj_savepoint_Create_0 (line -1)
```

**The variable name itself is the clue**: `room_cc_throneroom` and `room_cc_1f` (on which `obj_castle_torch` crashes) are **both chapter1 rooms**. Cross-check: `index/ch1.json` contains `room_cc_throneroom`, `index/ch2.json` does **not**. So ch2's `data.win` has no such room resource at all, and in the GML code a reference to it (or a dynamic reference to it) **degrades into an instance variable read** after compilation, so `Create_0` throws not set as soon as it reaches that branch.
Cross-check result: `index/ch1.json` contains `room_cc_throneroom`; `index/ch2.json` does **not**.
So ch2's `data.win` has no such room resource at all, and in the GML code a reference to it (or a dynamic reference to it) **degrades into an instance variable read** after compilation,
so `Create_0` throws not set as soon as it reaches that branch.

⇒ This class is **not "missing a global"**; no `setflag` / `set_global` can save it.

**But it is not a Neutraled trimming bug** — already disproved by a byte-by-byte comparison (lead's `cmp_vanilla.py`):

| Chapter | Current artifact (B) | Vanilla backup (B) | `room_cc_throneroom` | `room_cc_1f` |
|---|---:|---:|---:|---:|
| 1 | 17,107,020 | 13,072,876 | 1 / 1 | 1 / 1 |
| 2 | 71,374,854 | 66,949,110 | 1 / 1 | 1 / 1 |
| 3 | 140,372,946 | 126,284,402 | 1 / 1 | 1 / 1 |
| 4 | 137,083,726 | 132,041,918 | 1 / 1 | 1 / 1 |
| 5 | 170,854,924 | 165,423,612 | 0 / 0 | 1 / 1 |

Both numbers are identical ⇒ these names **already existed in the vanilla data.win**.

Exact mechanism: Neutraled patches the vanilla data.win and **does not recompile the GML**. So in ch2's `obj_savepoint_Create_0`,
`room_cc_throneroom` **was already not a room resource** when vanilla ch2 was compiled (otherwise it would compile to a constant); the compiler treated it as an instance variable.
That code is **a branch of vanilla ch2 that normal flow never reaches** — it is only reached by progressing the story to a specific point, and warp bypasses that point.

⇒ Conclusion: this is **"vanilla dead branch + warp bypassing the precondition"**, an inherent limitation of how warp works, not a game/mod bug. It is listed separately in reports as `needs_story_state` and not counted in the crash/bug tally.
It is listed separately in reports as `needs_story_state` and not counted in the crash/bug tally.

Verification method (queued, see §2): use `_precond_probe.py` to run a global grid (entrance / darkzone / plot / chapter_flag) over these rooms;
if **every combination crashes**, the "missing global" theory is disproved and "missing resource" is confirmed.

The 11 hit rooms: `room_castle_town`(#55), `room_dw_castle_area_2`(#61), `room_dw_castle_area_2_transformed`(#62),
`room_dw_cyber_intro_connector`(#75), `room_dw_cyber_savepoint`(#78), `room_dw_cyber_musical_shop`(#89),
`room_dw_city_entrance`(#112), `room_dw_city_savepoint`(#121), `room_dw_city_postbaseball_1`(#133),
`room_dw_mansion_lightner_hallway`(#152), `room_dw_mansion_traffic_original`(#213).
(`room_dw_ralsei_castle_front`(#63) is the same class, via `obj_castle_torch.room_cc_1f`.)

### chapter3: Step Event reads an uninitialized "stage reference" variable (27/28 rooms located)

28 ch3 real rooms crashed, and 27 of them produced the full Code Error text (1 room, `room_CHEFS`, only had a process-level failure). The error shape is highly consistent: `Create_0` assigns `<object>.<variable>` by the preceding-scene branch, the branch is never reached when warping in ⇒ the variable is never assigned ⇒ the first `Step_0` frame reads it ⇒ **`Variable obj_x.var(...) not set before reading it.`**

| Room | idx | Object | Undefined variable | Event |
|---|---:|---|---|---|
| `room_town_church` | 28 | `obj_ch3_PTB04_church` | `.su` | Step Event0 |
| `room_town_shelter` | 30 | `obj_ch3_PTB04_shelter` | `.su` | Step Event0 |
| `room_dw_castle_west_cliff` | 54 | `obj_ch3_PTB04_shelter` | `.su` | Step Event0 |
| `room_dw_castle_town` | 56 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_dw_ralsei_castle_front` | 57 | `obj_castle_torch` | `.room_cc_1f` | Create Event |
| `room_legend_neo` | 68 | `obj_legend_neo` | `.spr_cutscene_27_1` | Create Event |
| `room_gameover` | 71 | `obj_gameover_init` | — (instance assembly failed) | Create Event |
| `room_dw_rhythm` | 96 | `obj_ch3_GSB02` | `.su_actor` | Step Event0 |
| `room_dw_couch_overworld_intro` | 98 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_dw_backstage` | 108 | `obj_ch3_GSD02` | `.ra` | Step Event0 |
| `room_dw_snow_zone` | 109 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_board_1` / `_intro` / `_2` / `_3` / `_3b` / `room_board_gsa02_b0` | 112,125,141,144,175,193 | `obj_ch3_gameshow` | — (`Unable to find any instance for object index '0' name 'obj_b1mailroom_intro'`) | Step Event0 |
| `room_ch3_gameshowroom` | 131 | `obj_ch3_GSA02` | `.ra` | Step Event0 |
| `room_dw_green_room` | 135 | `obj_savepoint` | `.room_cc_throneroom` | Create Event |
| `room_dw_susiezilla` | 166 | `obj_ch3_GSC05` | `.su_actor` | Step Event0 |
| `room_dw_chef` | 169 | `obj_ch3_GSA04` | `.su` | Step Event0 |
| `room_dw_rhythm_empty` | 174 | `obj_room_rhythm_empty` | `.su` | Step Event0 |
| `room_dw_snow_zone_battle` | 190 | `obj_ch3_couch_video` | — | Other Event |
| `room_dw_tv_curtain` | 194 | `obj_mainchara` | `.scr_draw_battle_outline` (function name treated as a variable) | Draw Event |
| `room_dw_teevie_susiezilla` | 201 | `obj_dw_teevie_susiezilla` | — | Step Event0 |

Notable: `.su` / `.ra` / `.su_actor` are all **references to a stage actor instance** (GSA02/GSA04/GSB02/GSC05/GSD02, these "cyber world performance objects"); `.room_cc_throneroom` / `.room_cc_1f` / `.spr_cutscene_27_1` on the other hand are **cross-chapter resource names treated as variables by the compiler** (see §1.2). `room_dw_tv_curtain` is even more telling: `Variable <unknown_object>.scr_draw_battle_outline(...) not set` — even a **function name** is read as a variable, which shows that this code should never execute on the warp path at all.

⇒ These rooms **cannot be saved by "adding a global"**: saving them would require supplying a stage actor instance or a resource, so they can only be entered via the normal flow (the `needs_story_state` / `needs_instance` buckets), or an api-layer hook can fill in defaults at Room Start.

### chapter4: `obj_mainchara.tower_shake_xoffset` (Draw Event, 12 real rooms)

Almost all ch4 real-room crashes so far are **one and the same**:

```
ERROR in
action number 1
of  Draw Event
for object obj_mainchara:

Variable obj_mainchara.tower_shake_xoffset(108046, -2147483648) not set before reading it.
at gml_Object_obj_mainchara_Draw_0
```

- Hit rooms (real rooms): `room_krishallway`(#16), `room_torroom`(#17), `room_torhouse`(#18), `room_torbathroom`(#19), `room_town_krisyard`(#20), `room_town_northwest`(#21) …; test/debug rooms crash the same way (`room_battletest`, `room_cutscene_tester(_b)`, `room_GMS2_test`, `room_debug_battle`, `room_debug_loc`).
- Mechanism: `obj_mainchara`'s `Draw_0` reads `tower_shake_xoffset`, a variable that is supposed to be assigned in some "tower/cutscene" flow; when warping straight into a normal room it was never assigned, and the **Draw event runs every frame** ⇒ it crashes on the first frame.
- **Pre-seeding before the warp is not viable (measured and disproved)**: in `room_title_placeholder`, `eval gml.inst_first("obj_mainchara")` returns **-4 (noone)** — that room has no mainchara instance; `spawn` can only create instances in the **current** room, and GameMaker destroys all non-persistent instances on a room change ⇒ "spawn first, then warp" does not survive the room change. Measured sequence: after warping to `room_cutscene_tester`, `state.stamp` **did not move for 138 seconds**, the frame froze at 430, and the process sat on the Code Error dialog ⇒ a real crash.
- Fix path: only an **api-layer Room Start / Begin Step hook** can fill in defaults after instance creation and before Draw (touching only instances where the variable does not exist; the normal player path already assigned it in Create, so it will not be overwritten).

## 2. Automatic derivation method

`_precond_probe.py` tries each failing room in turn:

| Trial | Action |
|---|---|
| Baseline | Set no globals, warp directly (reproduce) |
| entrance=0/1/2/3 | `exec gml.set_global("entrance", N)` then warp |
| darkzone=0/1/2/3 | `exec gml.set_global("darkzone", N)` then warp |
| plot=0/1/2/3 | `exec gml.set_global("plot", N)` then warp |
| chapter_flag=0/1 | `exec gml.set_global("chapter_flag", N)` then warp |

Only one global is changed at a time (no combinatorial explosion); `--from-data` can take the failing rooms directly from the traversal data.

"Still on the same room index 2.2 seconds after the warp, process alive, no Code Error dialog" means that precondition is viable.
Conclusions are written to `agentmode/traverse/data/ch<N>-precond.json`.

### 2.1 Criterion: rule out snapshot contamination first, then talk about "vanilla dead branches"

See §0 class 4. Procedure:

1. Rerun with `traverse.py --chapter N --mode normal --fresh-snap` (or `_verify_savepoint.py --chapter N --fresh-snap`).
   `--fresh-snap` renames the whole `agent/snap/ch<N>/` directory away (to `ch<N>.pre-<timestamp>`, **not deleted**),
   so each room's **first** warp in that run is a "bare jump" — there is no old snapshot to apply, and a clean snapshot is regenerated after ticking.
2. If it no longer crashes after the rerun ⇒ the earlier crash was **snapshot contamination** (our own bug), not a vanilla problem.
3. If it still crashes and the text is `not set before reading it` / `Unable to find instance` ⇒ only then is it an inherent limitation of warp.

The strategy choice is recorded in `agentmode/traverse/logs/snap-policy.log`; every collected record also carries a `snap_policy` field (`fresh-snap` / `keep`).

**Side effect (measured)**: during a bare jump the precondition flags are missing, so more rooms' Creation Code sends the player elsewhere (`creation_code_redirect` becomes more frequent),
and coverage looks lower — this is a **stricter** criterion, not a regression. Report §2 lists these separately and does not count them as bugs.

## 3. TODO / known unresolved items

- For "invalid object index" values such as `-163040246`, only the trigger conditions (after warp / after snapshot replay) have been confirmed so far;
  **which variable** it is has not been located yet. Next step: use `eval` on the crashing room to iterate over `obj_*` instance variables and find the field whose value equals `-163040246`.
- ~~`snap` snapshots currently only store plot / flags / party / position~~ **Snapshots are now isolated per chapter (`snap/ch<N>/`); cross-chapter contamination is fixed**.
  Snapshots still **do not store pre-entry values** such as `global.entrance` / `global.facing` / `global.interact`, and do not store instance variables either —
  this is why crashes such as `obj_flowershop_event.con` (entrance≠1) still exist, and it is the root cause of "it still crashes even with a snapshot".
  Suggestion (not implemented; lead is considering extending the snapshot fields): append those globals plus the necessary instance variables to the snapshot.
- ch2 `room_battletest`'s crash is `obj_battletester.obj_lancerboss` not set (Draw Event / `scr_encountersetup`) —
  the same class of "battle test rooms depend on initialized variables"; it is not a normal room.
