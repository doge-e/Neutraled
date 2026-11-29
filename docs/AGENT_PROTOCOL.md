# Neutraled Agent Protocol

> Let external programs (scripts, another AI, a test framework) drive DELTARUNE **without taking screenshots and without hooking a keyboard or a mouse**.
> Implementation: `Neutraled/api/ntl_agent_*.gml` (game side) + `Neutraled/tools/agentctl.py` (client reference implementation).

## 1. Design goals

| Goal | Approach |
|---|---|
| **No screenshots** | structured state in `state.json` (full player/party/room/dialogue/flag tables), no OCR dependency |
| **Deterministic input** | virtual key table + build-time guard injection, bypassing OS-level key injection (GameMaker's per-frame edge detection misses those) |
| **Exclusive control** | once enabled it swallows every real key press, so a human cannot type into the game; F12 hands control back, and a heartbeat timeout releases it automatically |
| **Recoverable** | all communication is done through files, so a process crash only loses the current batch |
| **Zero mod changes** | pure runtime (the agent tick is hooked at the very front of `Step_1`) |

## 2. File protocol

All files live under **`<game_root>/Neutraled/agent/`** (`program_directory`, not the save area).

| File | Direction | Description |
|---|---|---|
| `mode.flag` | client → game | present = agent mode on (exclusive by default) |
| `heartbeat.txt` | client → game | content must change within every 30 seconds; **unchanged for 30 s = exclusive control released automatically** |
| `inbox.txt` | client → game | `#<seq>` header + one command per line; seq must be **strictly increasing** |
| `outbox.ndjson` | game → client | one `{"seq","i","cmd","out"}` per line, where out is the command output (may span multiple lines) |
| `state.json` | game → client | single-line JSON, overwritten every 60 frames |
| `state.stamp` | game → client | mtime updated every time state is written (**tells you whether the game is still alive**) |
| `event.log` | game → client | on/off/f12/heartbeat-timeout/consume records (append-only) |
| `instances.json` | game → client | output of the `instances` command |
| `rooms.json` | game → client | output of the `rooms` command |

**Encoding**: inbox uses **ASCII** (would a Chinese command get escaped? No — commands themselves are expected to be ASCII; Chinese inside arguments is handled internally by GML); every non-ASCII character in state.json is **`\uXXXX`** (GML's `file_text_write_string` writes in GBK, so writing Chinese directly produces mojibake).

## 3. Commands

Sent through `inbox.txt`, one per line. **Anything not among the first 5 entries is a forwarded console command.**

### 3.1 Agent-specific

| Command | Effect | Output |
|---|---|---|
| `state` | write `state.json` once immediately | `[agent] state written` |
| `snapshot` | same as `state` | same as above |
| `agent off` | turn agent mode off (delete mode.flag) | `[agent] off` |
| `input down <key>` | hold (until up or until the tap expires) | `[input] down z (vk 90)` |
| `input up <key>` | release | same as above |
| `input tap <key> [frames]` | tap once (8 frames ≈ 133 ms by default) | same as above |
| `input repeat <key> [frames]` | auto-repeat (one edge every 4–8 frames, stops automatically outside the window) | `[input] repeat z (...) ` |
| `input advance <key> [count] [period frames]` | batch repeat (injects one down+press edge every period frames in the main loop; measured not to speed anything up because the typewriter animation caps it) | `[input] advance z x40 (period 15 frames)` |
| `probe <key>` | diagnostics: virtual/real key state + guard call counters | see below |
| `skip [frames]` / `skip off` | "skip story": auto-repeat Z to run through a whole cutscene (1800-frame cap by default, stops automatically after 3 seconds without change). **Note that the vanilla game already ships "hold C / Ctrl to fast-forward"**; the two complement each other, see §10 | `[skip] start skipping the story…` |
| `shot <name>` | screenshot (`ntl_screenshot`) | `[shot] <name>` |
| `instances` | list every instance in the current room → `instances.json` | `[instances] N` |
| `rooms` | enumerate every room → `rooms.json` | `[rooms] N` |
| `tp <x> <y>` | teleport the player | `[tp] -> x,y` |

**Key names** (`ntl_agent_vk`): `up/down/left/right/enter/esc/space/tab/shift/ctrl/alt/backspace/delete/home/end/pageup/pagedown/f1..f12/z/x/c/...` (single letters/single digits) + decimal vk codes.

### 3.2 Console commands (forwarded)

`warp <room> [raw]` / `snap [save name|load name|list|auto on|off|status]` / `setflag <id> <value>` / `pause` / `resume` / `step <n>` / `speed <multiplier>` / `eval <expr>` / `exec <Lua statement>` / `skipstory [frames]` / `give ...` / `help` and 66 built-in commands in total (the in-game `help` lists them all).

**`warp` is not a bare jump by default**: it first looks up the story snapshot for the target room number and applies it (`plot` / the whole `flag` table / party / items), printing "the story snapshot for this room has been applied" or "there is no story snapshot for this room". Only `warp <room> raw` is the old pure `room_goto`. Snapshots are maintained by the `snap` command and by automatic collection, see §11.

**`gml.arr_set` cannot modify a global array** (measured 2026-11-17): the Lua bridge passes arguments as **a copy of the array**, so `gml.arr_set(gml.get_global("flag"), 900, 5)` returns 1 while `global.flag[900]` is still 0. To write an element of a global array use `gml.set_global_elem("flag", 900, 5)` (which takes a real reference from the global) or simply `setflag 900 5`.

**`eval` / `exec` are the official patch for "static data has no runtime decisions"**: the Lua bridge exposes `gml.*` (`get_global`/`set_global`/`var_get`/`var_set`/`inst_first`/`inst_count`/`call` …); `eval` evaluates an expression and `exec` runs an arbitrary statement block, and **output is returned normally** (I once wrongly assumed exec returned only one line; measurement says otherwise).

## 4. Client

### 4.1 Python (recommended)

```python
import sys; sys.path.insert(0, r"<game>/Neutraled/tools")
from agentctl import Agent

a = Agent(timeout=8.0)     # locates the game root automatically (the DELTARUNE_DIR environment variable overrides it)
a.ensure()                 # create mode.flag (enter agent mode, exclusive by default)
print(a.state()["room"])   # read the structured state
a.send("warp room_krisroom")
a.send("input", "tap", "z")
print(a.send("setflag", "200", "1"))
a.heartbeat()              # long tasks must call this at least every <30 s
a.release()                # leave agent mode
```

Command line:
```
python agentctl.py state
python agentctl.py send "warp room_krisroom"
python agentctl.py watch 10
```

### 4.2 Protocol essentials (when implementing your own client)

1. **seq must be monotonic across processes**: the game only executes batches with `seq > global.ntl_agent_in_seq`. The reference implementation uses **a millisecond timestamp** as the base.
2. **Read only newly added outbox records**: remember the file size as a cursor so that historical records are not consumed twice.
3. **Heartbeat**: `send()` heartbeats internally; long tasks must call it yourself.
4. **Wait for the mtime of state.stamp to grow** to judge whether the game responds (do not just look at the content of state.json).
5. **A failed file write does not throw** (a GML runtime trait) — read the file back and verify after writing.

## 5. Exclusive mode

- **On** (`mode.flag` exists + `heartbeat` fresh): the four guards (`ntl_kb_guard_pressed/check/direct/released`) **swallow every real key press** and only accept the virtual key table
- **F12**: the player can hand control back at any time (edge-detected, the log records `f12 -> exclusive=0`)
- **Heartbeat timeout**: no heartbeat for 30 seconds → `exclusive=0` automatically (so a dead AI never locks the player out)
- **`global.ntl_console_open`**: while the console is open the guards always return false (existing behaviour, taking precedence over the agent)

## 6. State snapshot fields

```json
{
  "frame": 12345, "boot": 314159265, "scope": "chapter1",
  "room": "room_krisroom", "roomIdx": 2, "roomW": 320, "roomH": 240,
  "instances": 41, "paused": 0, "exclusive": 1, "fps": 60,
  "player": {"x": 200, "y": 180, "obj": "obj_mainchara"},
  "party": [{"id": 0, "hp": 90, "maxhp": 90}],
  "charSlots": [0, 1, 2], "items": [{"slot": 0, "id": 1}],
  "weapons": [1, 2], "armors": [5],
  "msg": ["* KRIS!/", "..."], "choice": ["Yes", "No"],
  "flagLen": 9999, "flags": [0, 0, 1, ...],
  "chapter": 1, "darkzone": 0, "plot": 0, "name": "KRIS",
  "monsters": [1, 1, 0]
}
```

**Notes**:
- `flags` is the **full table** (9999 entries in ch1, possibly large) — when you only need a few flags use `state flags <id>` of `ntl_console_exec`
- `party[].id` is a **char id** (0..4), not a slot
- `msg`/`choice` are the **currently displayed slots** (`global.msg[]`/`global.choicemsg[]`), not dialogue history

## 7. Performance

| Operation | Cost |
|---|---|
| `state` (writes 20 KB of JSON) | ~5-10 ms |
| `input tap` | 8 frames (≈133 ms @60 fps) |
| `warp` | 0.2-0.6 s (including scene loading) |
| `instances` (200 instances) | ~10 ms |
| `rooms` (8000 room_exists calls) | <1 ms |
| per-frame tick cost (no commands pending) | <0.1 ms |

## 8. Known limitations

1. ~~**`step` does not advance**~~ — **misjudgement, withdrawn (settled by measurement on 2026-11-17)**: `pause` → `step 120` → `resume`, measured with the vanilla object's frame counter `obj_writer.siner`: **+135 frames**; the control without step only **+15 frames** (about 3 of which are command round-trip latency), and the difference ≈120 matches `step 120` exactly ⇒ **`step n` really advances n frames** (the implementation is two-phase: on odd frames it calls `instance_activate_all()`, on even frames it consumes the budget, and when the budget reaches zero it calls `instance_deactivate_all(true)` again, so it needs n+1 real frames). The old measurement looked at `ntl_frames`, which is accumulated by `obj_ntl_core` itself and, because `instance_deactivate_all(true)` keeps the caller, **keeps growing while frozen**, so it cannot serve as a metric; screenshot md5 is equally unreliable (`Draw` freezes together with the instances).
    **Another pitfall**: after `pause` the vanilla instances are deactivated, so `eval gml.inst_first("obj_writer")` returns noone and `var_get` errors ⇒ **while frozen you cannot read vanilla objects** (only globals and `obj_ntl_core` itself). To measure, read after `resume`, or compare the difference between before pause and after resume. The console itself remains usable while paused (this is by design).
2. **`speed` can only lower the rate; raising it is clamped by vsync** (corrected by measurement 2026-11-17): `speed 0.5` → `game_get_speed` really becomes 30 and stays there; after `speed 2` (which reports 120) it is still 60 — that is a 60 Hz display plus the vsync cap, not a code problem. `speed` now records the target in `global.ntl_speed_target` and `ntl_console_power_tick` **presses it back every frame** (otherwise something else would change it back), and `speed 1` clears it.
3. **`warp` is not a silver bullet**: 8 ch1 rooms give a Code Error (they depend on variables initialized by the normal flow). `warp` itself only does `room_goto` and **replays no story initialization**, so the rooms you jump into are often "visible but not playable". **Now mitigated (2026-11-17, see §11)**: a room you have entered automatically gets a "story snapshot" (`plot`/`darkzone`/the full `flag` table/party/item slots), and `warp` replays it before jumping ⇒ rooms you have visited restore correctly; **rooms you have never visited still have no snapshot** and can only be entered with a bare jump (`warp <room> raw`). Static reverse engineering is not viable (tried in §11.2).
4. **`file_text_write_string` writes in GBK** ⇒ non-ASCII in state.json must be escaped
5. **`file_size` is unusable in obj_ntl_core's Step context** (a script of the same name shadows the built-in) ⇒ use read-back verification
6. **Converting `instance_id` to a string gives `"ref 100030"`** ⇒ use a loop index when outputting instance lists
7. **autorun.console in the root process does not execute** (historical limitation)
8. **Old commands are not replayed after a restart** (fixed 2026-11-15): when the agent is enabled, `ntl_agent_tick.gml` initializes `inbox_last` to **the current content of inbox**, and only later additions are executed. Before the fix, a crash and restart would immediately replay the leftover `warp` from the previous run, which made the game **permanently unable to start** (the process exists, `state.stamp` does not move, and the window is a Code Error). The client's `ensure()` also clears the inbox as a second safety net.
9. **Resuming after a crash works** (relies on item 8): ch3/ch4/ch5 measured 11/12/8 warp crashes respectively, and every one continued after a restart; across the five-chapter main-story sequence, 801 of 882 rooms were strictly reachable (90.8%).
10. **Do not use `btn tap`** (measured 2026-11-17): it writes `global.input_pressed[]` directly, while `Step_1` of `obj_time` (depth -9999) **rebuilds all three tables with keyboard_check every frame**, so a write at the wrong moment gets cleared. **Always use `input down/up/tap` (the virtual key layer)** — it is injected through `ntl_kb_guard_*` and rebuilt by obj_time itself, and measured to work 100% of the time.
11. ~~the root chapter selector can only be driven by a real keyboard~~ — **fixed (2026-11-17)**: key reads in the selector go through `api/ntl_key_fire.gml`, which calls `keyboard_check_direct` **from inside a script**, while the Injector's function redirection only applies to object event code, so injections from `ntl_kb_guard_direct` never arrived (at the time `ntl_key_fire` was always 0 while `ntl_has_focus()` was 1). The fix lets `ntl_key_fire` **look up the virtual key table itself** (`ntl_agent_vk_down`, and it does not let keys through while the console is open), so the root selector can now be operated fully automatically by the agent.
    **Measured (2026-11-17, no real key presses at all)**: `input tap down 10` moved the heart from Chapter 1 to Chapter 2 (confirmed by screenshot); `input tap enter 12` entered the selected chapter; `input tap z 12` entered the game from the save slot (PLACE_MENU → PLACE_CONTACT). ⇒ everything from launching via Steam to being in the game can now be fully automated.
    **Note**: right after the game starts the agent has not taken over yet, so commands written to the inbox at that moment are treated as history and skipped (§8 item 8's `inbox_last` initialization) ⇒ the client must **wait until the frame in state.json starts ticking before sending commands** (`Agent.ensure()` + polling for frame changes).
12. **The agent directory is not the same under the root and chapter scopes**: root (the chapter selector) runs under the GM file sandbox, so writes land in `%LOCALAPPDATA%\DELTARUNE\Neutraled\agent\`; chapter1..5 write back into the game root. `tools/agentctl.py` has been changed to **use both directories** (mode.flag / inbox / heartbeat are written to both, while state / outbox / event.log take whichever has the newest mtime), so using it never loses the game; if you implement your own client you must do the same, otherwise you will read a snapshot that is 15 minutes old.
13. ~~the typewriter stops on the last character (story deadlock)~~ — **misjudgement, withdrawn** (re-checked 2026-11-17): the end of `obj_writer`'s `Alarm_0` does `pos += 1` unconditionally, so during normal typing `pos` is pushed to `length + 1`, and `Draw_0`'s `for (n = 1; n < pos; ...)` correctly handles the trailing `%` and calls `instance_destroy()` / `scr_nextmsg()`, so it **does not stop at length**. What I saw at the time — pos always equal to length — was an artifact of my own manual `var_set` without scheduling the alarm. What really stops dialogue is: waiting for the player to press Z (halt=1/2), waiting for an embedded choice (`\C1`/`\C2`, halt=5), and the msg queue running out.
14. **`gml.arr_set` modifies a copy, not the global**: the Lua bridge converts an array argument into a copy passed to the host, so `arr_set` modifies that copy. To write a global array element use `gml.set_global_elem("flag", 900, 5)` or `setflag`.
15. **Do not use `instance_count()` in api scripts** (measured 2026-11-17): it throws in this runtime, and `try { ... } catch (e) { }` in `ntl_console_power_tick` **swallows it silently**, so the symptom is "the command started and the state variables did change, but nothing actually happens" — because everything after the exception point in the tick is skipped entirely. Use `instance_number(obj_x)` instead. Same class of risk: never put any function that can throw in the middle of the tick; localize it inside a script with try/catch first.

16. **Long waits must renew the heartbeat** (measured 2026-11-18): agent exclusivity relies on `heartbeat.txt`, and if the game sees no heartbeat for **30 s** it sets `exclusive=0`, after which `input tap` **silently stops working** (no error, commands are still accepted, but keys are not injected). `Agent.send()` renews it internally, but **a polling loop you write yourself must call `a.heartbeat()` on every round**
    (`wait_room()` / `relaunch()` already do). On-site `event.log`: `heartbeat timeout 30s -> exclusive=0 @1807`, after which `input tap enter` did nothing and the room stayed at `PLACE_MENU`.
17. **Crash detection must look at the mtime of `state.json`, not its content**: when the game hits a Code Error its whole game loop stops, `state.json` is no longer refreshed but **the old content is still there**, and `a.state()` still returns the previous room/frame number ⇒ judging by content alone marks a dead process as alive (this traversal misjudged one round exactly like that). Use `a.is_frozen(2.5)` (compares mtime), and recover with `a.relaunch(chapter, slot)`.

18. **`flags` in `state.json` is not live** (measured 2026-11-18): the `setflag 916 0` command itself echoes `flag[916] = 0`, and immediately afterwards `a.state()` still reads 1 — `state.json` is fully overwritten only once per second, so what you read is the previous snapshot.
    To confirm "what the value actually is in the game right now", use `eval gml.arr_get(gml.get_global("flag"), 916)` (which returns `= 0`).
    This pitfall once turned the verification conclusion for the B-side switch completely upside down: I thought "the B-side change had no effect", when in fact `state` was reading a stale value and another flag was making the B-side check fail.

## 9. Extension points (mod authors)

A mod can hook in through means other than `ntl_agent_input`:
- register console commands: `ntl_console_register("mycmd", ...)` — they show up in `help` automatically and can also be forwarded from the agent's inbox
- intercept before `ntl_agent_cmd`: hook `ntl_console_exec`
- your own state: write `<agent>/<your>.json` (the agent directory is guaranteed to exist)

---

## 10. Two ways to get through text (both player-facing)

| Way | Who made it | Behaviour | Operation |
|---|---|---|---|
| **Fast-forward** | **shipped with the vanilla game** | speeds up the typewriter + auto "press Z + hold X" every 2 frames, and still needs to advance each line | the player **holds C or Ctrl**; the agent uses `input hold c` / `input down c` |
| **Skip story** | new in Neutraled | presses Z repeatedly on the player's behalf until the whole cutscene goes 5 seconds without change; stops automatically at embedded choices (`\C1`/`\C2`) and hands them over to you | console `skipstory [frames]` / `skipstory off`; the agent uses `skip` / `skip off` |

The vanilla fast-forward condition is `global.flag[10] == 1 || scr_debug()` (`obj_writer.gml:194-212`; button3 means C/Ctrl, see `input_k[6]=67` / `input_k[9]=17` in `scr_controls_default.gml`). `flag[10]` is set to 1 at `con == 28` in krisroom ⇒ it is unlocked automatically once the story reaches chapter 1's bedroom; before that, holding C does nothing.

skipstory implementation:
- `api/ntl_skip_story.gml`: state machine (start/stop/status/tick), fingerprint = `room + plot + obj_writer instance count + msg[0] length + msgno`;
  "is it moving" is decided jointly by `obj_writer.halt` (0/1/2 means typing or waiting for the player to press Z → keep pressing; 5 means an embedded choice → stop immediately) and by fingerprint changes, and it stops after 300 consecutive frames (5 seconds) without change
- `api/ntl_console_power_tick.gml:149`: calls `ntl_skip_story("tick")` every frame
- `api/ntl_kb_guard_{check,pressed,direct,released}.gml`: a new `ntl_skip_on == 1` branch, so virtual keys also work when **the agent is not enabled** (otherwise a player typing skipstory in the console would see nothing happen)
- injection goes through two paths at once: the virtual key layer + writing `global.input_pressed[4]` directly (reason in §8 item 10)

Measured (2026-11-17, all on real hardware):
- CONTACT opening: `skipstory 500` pressed **Z 42 times** within 8 seconds, `global.msg[0]` advanced continuously, and it stopped automatically at the frame cap.
- Save-slot selection screen: `skipstory 600` went from 6 to 46 presses within 6 seconds.
- **chapter1 bedroom opening dialogue**: `skipstory 900` pushed `obj_krisroom.con` from 1 to 30 (55 confirmations in total), `global.plot` 0→1, and then it stopped automatically after 5 seconds without change — `con == 30` is exactly the vanilla "waiting for you to leave the room" stage, a normal end state (that stretch has no dialogue left to skip).

Known limitation (skipstory): it cannot skip **non-dialogue wait conditions** such as `CON == 30` (waiting for the player to walk somewhere, waiting for an object to be destroyed); it only skips dialogue and cutscene text.

## 11. warp and story initialization: story snapshots (snap)

### 11.1 The problem

`warp` only does `room_goto()` and **replays no story initialization**. Room objects read `global.plot` / `global.flag[]` in `Create` / `Step`; reading stale values or 0 gives an empty scene — at best NPCs do not appear, at worst a Code Error (8 rooms in ch1 measured).

### 11.2 Why not static extraction

I tried deriving "what each room should set" from a dump: parsing every `global.X = constant` in 305 scripts + 311 objects, then mapping the result against the 137-room object list in `Neutraled/index/ch1.json`. Result: 113 objects assign a global constant, 35 write `plot`, but **only 3 write a plot constant in `Create_0`, and only 13 of the 137 rooms were covered**, and the values were almost all unrelated branches (e.g. `obj_npc_facing`'s `plot = 95` sits in some conditional branch of `Step`). ⇒ static data simply has no "room → story state" table.

### 11.3 Approach: collect on real hardware + replay before warp

While playing the story normally, **every time a new room is entered a snapshot of the story state at that moment is saved automatically**; later, when warping to that room, that state is applied first and `room_goto` runs afterwards — so the new room's objects read the right values in `Create`.

| Component | Location | Purpose |
|---|---|---|
| `ntl_snap` | `api/ntl_snap.gml` | `save` / `load` / `applyroom` / `list` / `auto` / `status` / `tick` |
| automatic collection | `api/ntl_console_power_tick.gml` (calls `ntl_snap("tick")` every frame) | saves automatically when the room number changes and no snapshot exists yet |
| warp application | the `warp` branch of `api/ntl_console_power.gml` | `applyroom` first by default, skipped with `raw` |
| console | the `snap` command | manual save / load / list / toggle / status |

Snapshot contents = the story quantities of `ntl_agent_state()`: `plot` / `darkzone` / `chapter` / the **full** `flag` table / party HP / character slots / weapons / armor / item slots. It does **not** include instance positions or cutscene objects (those are rebuilt by the room's own `Create`).

File: `<agent>/snap/room_<room number>.json` (pure ASCII, Chinese already escaped). The directory is subject to the file sandbox just like the agent directory (root scope writes to `%LOCALAPPDATA%`, see §8 item 12).

### 11.4 Limitations (honestly)

1. **A room you have never visited has no snapshot** ⇒ `warp` prints "there is no story snapshot for this room" and still jumps there (equivalent to the old bare jump, possibly an empty scene/Code Error). `warp <room> raw` is an explicit bare jump.
2. A snapshot is the state **at the moment of entering that room**; when the same room has different states at different story stages, the later capture overwrites the earlier one (`snap <custom name>` can keep several).
3. It does not carry across chapters: the snapshot has a `chapter` field, but `warp` only jumps between rooms within the current chapter.
4. Collection depends on "automatic collection" being on (on by default); after `snap auto off` you can only `snap` manually.
5. **`warp` applies the snapshot first by default, and that overwrites the whole flag table with the snapshot's values** (`applyroom` in `api/ntl_snap.gml` calls `setflag` for every `flag[i]`). So "use `setflag` to set up state, then `warp`" is wrong: the state gets restored by the snapshot. After setting up state, use `warp <room> raw` to skip the snapshot, or send the `setflag` again after the warp completes.

### 11.5 Measured (2026-11-17)

- Automatic collection: after entering chapter1, `snap/` automatically contained `room_0.json` (20.5 KB) / `room_139.json` (PLACE_MENU) / `room_1.json` (PLACE_CONTACT).
- Replay: set `plot=7`, `flag[900]=5`, `flag[42]=1` → `snap room_1` → zero everything out → `warp PLACE_CONTACT` → it printed "the story snapshot for this room has been applied (room 1)" and all three values were restored.

### 11.6 The three root causes of Code Errors after warp (measured across all chapters, 2026-11-17)

In the full-chapter traversal (warping room by room through ch1–ch5) three completely different crashes appeared, and each needs a different treatment:

| # | Root cause | Typical error | Fixable? |
|---|---|---|---|
| 1 | **vanilla dead branch**: the code references a room/asset that only exists in another chapter, so normal play never reaches it | `Variable obj_savepoint.room_cc_throneroom(...) not set before reading it.` (11 rooms in ch2, including every save point) | not our bug, and not fixable: that reference already exists in vanilla GML. It is only hit when warp bypasses the prerequisite story |
| 2 | **Create assigns conditionally**: the object assigns initial values in `Create` in a branch on `room` / `global.entrance`, and `Step`'s first line reads them | `Variable obj_flowershop_event.con(...) not set before reading it.` | use a story snapshot (§11.3) to fill in prerequisites such as `global.entrance`; if the room was never visited there is no snapshot |
| 3 | **instance reference is invalid** | `Unable to find instance for object index -163040246` (`obj_boxpuzzle_event` / `obj_lancerscare2` in ch1) | same as above: the missing instance comes from a prerequisite story state, so a snapshot or normal play is required |

**Evidence for the "vanilla dead branch" category** (reproducible): comparing the number of occurrences of `room_cc_throneroom` / `room_cc_1f` / `obj_savepoint` byte by byte between the vanilla backup and the current artifacts, **both are exactly the same** (ch1 1/1/36, ch2 1/1/50, ch3 1/1/43, ch4 1/1/32, ch5 0/1/35) ⇒ these cross-chapter room names were already present in the vanilla `data.win`; Neutraled's per-chapter trimming did not strip them.

⇒ In a full traversal, list category 1 separately as "needs_story_state (unreachable by warp, needs prerequisite story)" and do not mix it into the real crash/failure rate.

### 11.7 Story snapshots polluting across chapters (fixed 2026-11-18)

During the full-chapter traversal ch4's regular rooms had an abnormal crash rate (61.9%, 12 of 21 rooms reporting `Variable obj_mainchara.tower_shake_xoffset(...) not set before reading it.`), which was once written off as "not repairable by warp". **It was actually snap's own bug.**

The root-cause chain:

1. Snapshot files were named flat by **room resource index** (`snap/room_<idx>.json`), and ch1–ch5 shared one `snap/` directory. The same idx is a different room in each chapter ⇒ whichever chapter ran first took the file name, and later chapters could neither save their own snapshots (`if (!file_exists) save` in `tick`) nor avoid reading another chapter's snapshot on warp.
2. The load branch of `ntl_snap.gml` **unconditionally** did `global.chapter = real(_j.chapter)` ⇒ warping to some idx room in ch4 applied a ch1/ch2 snapshot, and `global.chapter` was changed to 1 or 2; the new room's `obj_mainchara` then failed `if (global.chapter == 4)` in `Create`, `tower_shake_xoffset` was never assigned, and `Draw_0` (6 read sites) crashed on the spot.

On-site evidence: the chapter field distribution of the 279 snapshots in `Neutraled/agent/snap/` = **153 for chapter1 + 126 for chapter2, not a single one for ch4**; and `tower_shake_xoffset = 0` is at `obj_mainchara.gml:90`, indented by 4 spaces, inside the `obj_mainchara.gml:81 if (global.chapter == 4)` block.

Fix (`api/ntl_snap.gml`):

- snapshot directories are **isolated per chapter**: `<agent>/snap/ch<N>/room_<idx>.json` (`_snapChTag` / `_snapRoot`, used by `save` / `load` / `applyroom` / `list` / `tick` / `dir` throughout).
- **chapter check before applying**: when `_snapCh != _curCh` it `return 0` without applying, and increments `global.ntl_snap_reject` / `ntl_snap_reject_room` for diagnostics.
- old snapshots were migrated to `snap/ch1/` (153) and `snap/ch2/` (126) according to their own `chapter` field.

Lesson: any persistence that "names files by resource index and shares a directory across chapters" must carry the chapter number; any "state replay" must first verify that the state belongs to the current context.

---

## 12. Fully automated flow (measured 2026-11-17)

From launching via Steam to being in the game, **no human key press is needed** (`Agent` = `Neutraled/tools/agentctl.py`):

```python
a = Agent(); a.ensure()              # writes mode.flag in both directories (and clears leftover commands from the previous round)
st = a.relaunch(chapter=2, slot=0)   # kill the process -> launch via Steam -> pick chapter -> pick slot -> enter the game
print(st["room"], st["plot"])        # e.g. room_dw_castle_area_2_transformed 205
a.send("skipstory 900")              # skip story: auto-repeats Z, stops after 5 s without change / stops at an embedded choice
```

Measured records (2026-11-18):

| Scenario | Call | Result |
|---|---|---|
| game already crashed (Code Error dialog) | `a.is_frozen(2.5)` | `True` (state.json had not been updated for 78 s) |
| re-enter after a crash | `a.relaunch(chapter=2, slot=0)` | 111 s: kill the process + Steam launch + chapter selection + save slot + enter the game |
| already at the save screen | `a.relaunch(chapter=2, slot=0, restart=False)` | **15.5 s** to enter the game (`PLACE_MENU` → `room_dw_castle_area_2_transformed`) |
| move the cursor in the chapter selector | `input tap down 10` | heart Chapter 1 → Chapter 2 (confirmed by screenshot) |
| skip the opening dialogue | `skipstory 900` | `obj_krisroom.con` 1→30, 55 confirmations, plot 0→1 |

**Heartbeat trap (important)**: agent exclusivity is kept alive by `heartbeat.txt`, and if the game sees no heartbeat for 30 s it sets `exclusive=0` automatically, after which `input tap` **silently stops working**. `send()` renews it internally, but **a wait loop you write yourself must call `a.heartbeat()` on every round**
(`wait_room()` / `relaunch()` renew it internally). On-site evidence: `event.log` contains
`heartbeat timeout 30s -> exclusive=0 @1807`, immediately followed by `input tap enter` doing nothing at all while `room` stayed at `PLACE_MENU`.

**Crash detection must look at mtime, not content**: when the game hits a Code Error its whole game loop stops,
`state.json` is no longer refreshed but **the old content is still there**, and `a.state()` still returns the previous room/frame number —
looking only at `state()` treats a dead process as alive (this machine's 133-room traversal script misjudged one round exactly like that).

---

Generated: 2026-11-18 16:20 (§12 and §8 items 16/17 were rewritten after agentctl's automatic restart/heartbeat/mtime detection landed; before that: §11.7 story snapshot cross-chapter pollution fix; §3.1/§3.2/§8 items 10-15/§10/§11 were added after on-device agent verification; §8 item 11 fixed, item 13 withdrawn, items 1/2 revised after re-checking; §11.4 item 5 and §11.6 were added after the full-chapter traversal)
