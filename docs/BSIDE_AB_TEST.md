# B-Side A/B Instance Comparison (47 rooms in ch2 mansion, automated agent test)

> Generated: 2026-11-18 · Tools: Neutraled agent mode (`tools/agentctl.py`) + `--make-bside`
> Purpose: verify that "starting a save in B-side" **actually switches the room contents** in the game, not just changes a number.
> By-product: found and fixed a real defect in `--make-bside` (see §4).

## 1. Method

Run each room twice (only flags are changed, everything else is identical) and read the object counts from `inst`:

```python
from agentctl import Agent
a = Agent(); a.ensure()

# First clear the 19 A-side encounter markers to 0 (otherwise the B-side is judged a failure, see §3)
for f in [531,532,533,534,535,538,553,554,555,556,559,560,561,562,563,564,565,566,567]:
    a.send("setflag %d 0" % f)

for tag, v915, f531 in (("A", 0, 0), ("B", 20, 6)):
    for room in rooms:
        a.send("setflag 531 %d" % f531)
        a.send("setflag 915 %d" % v915)
        a.send("setflag 916 0")
        a.send("warp %s raw" % room)
        a.wait_room(room)          # keeps the heartbeat alive internally on each round
        # parse the "obj_x x N" lines of inst
```

Three constraints that **must** be respected (all learned the hard way):

1. **`warp ... raw`**: a plain `warp` first runs `snap applyroom` to apply that room's story snapshot, and the snapshot contains the whole `flags` table ⇒ the 915 that was just set gets overwritten back, so the A/B measurement shows no difference at all.
2. **The A-side must have `flag[531] = 0`**: `obj_weirdroute_manipulator.gml:603` contains
   `if (flag[915] == 0 && flag[531] == 6) flag[915] = 1;`; if 531 is still 6, the A-side is switched to the B-side starting point on the spot.
3. **Read state with `eval`, not `state()`**: `state.json` is fully rewritten every second, so reading right after `setflag` returns a stale value
   (916 always reads as 1 from `a.state()['flags']`, while in-game it was already 0).

## 2. Results (47 mansion rooms, 8 of them differ)

| Room | A-side | B-side | Difference |
|---|---|---|---|
| `room_dw_mansion_entrance` | 69 | 73 | **B has extra `obj_forcefield`**, `obj_npc_sign` 2→3, `obj_solidblock` 1→3, `obj_marker` disappears |
| `room_dw_mansion_east_4f_b` | 44 | 46 | B has extra `obj_soliddark`; `obj_marker` 1→2 |
| `room_dw_mansion_dining3` | 90 | 34 | `obj_marker` **58 → 2** (the B-side tears down the whole hall's progression markers) |
| `room_dw_mansion_tasquePaintings` | 48 | 72 | `obj_tasquePawPrint` **5 → 29** |
| `room_dw_mansion_top` | 33 | 37 | `obj_anime_bg_line` 2→3, `obj_marker` 3→6 |
| `room_dw_mansion_east_teacup_2` | 68 | 69 | B has extra `obj_teacup_reverser` |
| `room_dw_mansion_acid_tunnel` | 97 | 95 | A has extra `obj_caterpillarchara` (a follower character, presumably state-dependent) |
| `room_dw_mansion_east_2f_c` | 49 | 45 | A has extra `obj_swatch_potchaser` (same as above) |

The other 39 rooms were completely identical across both runs (`b_central`/`b_east`/`b_west_1f(_b)`/`b_west_2f`/`bridges*`/`darkbulb_*`/
`dining_a`/`dininghall`/`east_1f_*`/`east_2f_*`/`east_3f`/`east_4f_c`/`east_teacup(_3/_4/_4_old)`/
`fire_paintings`/`hands`/`lightner_hallway`/`mouseLottery`/`potBalance`/`prefountain`/`traffic*`).

Conclusion: **the B-side switch really does change the room contents**, and the shape matches the source — for example,
the Create event of the two `obj_forcefield` instances in `room_dw_mansion_entrance.gml:6` contains
`if (global.flag[916] != 0 || global.flag[915] < 6) instance_destroy();`, and the B-side (916=0, 915≥6) keeps exactly those instances.

## 3. The full condition chain for the B-side to take effect (important)

Early versions of `--make-bside` only wrote `flag[915]` / `flag[916]` (plus `flag[531]=6` for ch2), which **does not hold on a real save**:

```gml
// obj_weirdroute_manipulator.gml:706-712 (every frame)
if (global.flag[915] > 0 && global.flag[916] == 0)
{
    if (scr_sideb_checkencounters() >= 1) scr_sideb_fail();   // → global.flag[916] = 1
}
```

`scr_sideb_checkencounters()` walks the 19 "A-side encounter was fought" markers (531-535 / 538 / 553-556 / 559-567);
**a value ≠ 0 and ≠ 6 counts as one failure**. Measured on one save: 531=2, 532=2, 533=2, 534=3, 535=2, 538=2, 559=3
⇒ after setting 915=20 and entering the game, 916 immediately becomes 1, `scr_sideb_get_phase()` becomes 0, and the room contents are exactly the same as the A-side
(the symptom is exactly "changed the save but nothing changed in the game").

After clearing the 19 markers + 531=6: load the save and enter the game → 915=20 / **916 stays 0** / phase=4,
`warp room_dw_mansion_entrance raw` yields 75 instances and `obj_forcefield` ×2 (the A-side has 67 instances and no forcefield).

## 4. Fix to --make-bside (2026-11-18)

`builder/BSide.cs`:

- Added `EncounterFlags` (the 19 markers) with an explanatory comment;
- `MakeBSide` now zeroes the 19 markers at the same time as it writes 915/916, and for ch2 with 915≥1 also writes 531 as 6;
- The read-back validation now also checks `flag[531] == 6`;
- The log prints the number of cleared entries and states at the end that "the 19 A-side encounter markers were also cleared".

Measured (slot 2): `flag[915] 0 → 20 / flag[916] = 0 / flag[531] = 6 / 19 A-side encounter markers cleared / phase 4`,
in the save 531=6, the other 18 are all 0, 915=20, 916=0, and the line count stays 3055.

## 5. Limitations

- Only covers the 47 rooms of ch2 mansion; other areas (city / hospital) were not compared exhaustively A/B.
- What is compared is the **instance set**, not variable values or behavioral differences during Step; B-side dialogue/enemy branches do not show up in instance counts.
- "No difference" ≠ "the B-side is ineffective": in many rooms the B-side difference is in Step / Draw after Create.
- ch1 saves are the old 10318-line format (the `flag[915]` mechanism does not exist in ch1), so this comparison only applies to ch2–ch5.

## 6. Reproducing

```bash
# The game must already be taken over in agent mode (Agent.ensure() writes mode.flag)
python C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\agent-btest5.py
# The result is written to agent-btest5.json in the same directory
```
