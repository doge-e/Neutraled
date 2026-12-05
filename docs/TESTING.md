# Neutraled Automated Testing (TESTING)

> This document covers only "how to test": the three entry points, reliable key injection practices, known pitfalls, and how all of this relates to the fulltest suite.
> For the feature list and the most recent full run results, see `PROJECT.md`; for per-item CLI switches, see `CLI_REFERENCE.md`; for console commands, see `CONSOLE.md`.
> Tested environment: Windows + Windows PowerShell 5.1, 2026-11-11, DELTARUNE Chapter 1.

## 1. The Three Test Entry Points

| Entry point | Representative command | Coverage | When to use |
|---|---|---|---|
| CLI selftest | `ntl-gui.exe --selftest` / `--lint` / `--verify --chapter chapter1` / `--content-check all` | Deployment injection result, static rules, text × font coverage | After every change to builder / api / fonts, run this layer first |
| PowerShell suite | `_test/fulltest-static.ps1` / `fulltest-game.ps1` / `fulltest-external.ps1` | Full static run, per-chapter real-machine launch, external chapters | Before a release, after major changes |
| Real gameplay / key injection | `_test/autotest.ps1` | Single-step keys, console input, screenshots | Reproducing a specific interaction bug, manual or AI playtesting |
| MER selftest | `mapedit mapedit-test <vanilla data.win> <temp dir> [--filter <group> | --list-groups]` | 56 assertion groups covering the MER editor's write guards / tiles / batch processing / reference scanning / classifiers, plus the resource/reference model, the Creator Studio documents and the light-world battle runtime (section 1.1; the latest recorded local full run, task 77, passed 1,723 assertions but was not re-run for this revision) | Mandatory after changing `mapedit/src/ntl-mapedit/`; to isolate a failure, run a single group with `--filter` |

These entry points are not mutually exclusive: the CLI selftest answers "is the deployment correct", fulltest answers "is the whole pipeline still green", the MER selftest answers "did the editor change regress any behavior", and autotest answers "why did this key press do nothing".

Common invocations:

```powershell
& .\gui\bin\Release\net9.0-windows\ntl-gui.exe --lint          # --doctor / --smoke also belong to this layer
powershell -ExecutionPolicy Bypass -File _test\fulltest-static.ps1
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action focus

# MER selftest (56 groups; --list-groups prints the authoritative list. Count PASS lines
# after redirecting output; the exit code alone is not enough.)
# DOTNET_ROOT only has to be set when dotnet is not already on PATH.
$env:DOTNET_ROOT='<path to the .NET 9 SDK/runtime>'
dotnet .\gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test `
  "<path to a vanilla chapter data.win>" `
  "<temporary working directory>"
# Group list / run a single group:
#   ... mapedit mapedit-test --list-groups
#   ... mapedit mapedit-test <src> <wd> --filter tiles-place
```

> `--selftest` is an end-to-end selftest and may launch the game; add `--no-launch` when you only want an offline check.

### 1.1 MER self-test groups added in tasks 56–78

`--list-groups` prints the authoritative list and titles. The groups below were added while building the
resource model, the Creator Studio documents and the light-world battle runtime. Every one of them parses a
vanilla `data.win`; there are no pure-offline variants of these groups.

| Group | Min. assertions | Covers |
|---|---|---|
| `studio-workspace` | 18 | document contract, registry, dirty/save reporting, confirm-close |
| `resource-workbench` | 18 | catalogue rows, sprite frame strip, frame naming, coverage note (task 56) |
| `resource-identity` | 13 | family + source + name identity, rejected false merges (task 61) |
| `reference-graph` | 14 | model edges from objects / rooms / sequences / backgrounds (task 62) |
| `asset-layer-refs` | 15 | room asset-layer sprite / nine-slice placements (task 63) |
| `room-tile-refs` | 16 | legacy tile → sprite and tileset → background (task 64) |
| `background-sequence-refs` | 18 | background entries / layers and sequence keyframes (task 65) |
| `dependency-analysis` | 18 | two-hop dependency walk and its report format (task 66) |
| `gml-sprite-refs` | 26 | static GML sprite recognition, comments / strings excluded (task 58) |
| `sprite-document` | 20 | sprite frames, masks, save / restore of an edited sprite document (task 69) |
| `sprite-animation` | 18 | Loop / Once / PingPong playback model (task 70) |
| `dialogue-ir` | 26 | lossless dialogue IR over the vanilla text (task 67) |
| `dialogue-tools` | 20 | control-code-aware find / replace (`\F0` `\E1` `\C2`, `^`, `&`, `\|`, `%`) (task 68) |
| `gml-symbols` | 20 | symbol index: scripts, functions, defines, globals (task 71) |
| `editor-extensions` | 20 | registration, id validation, rollback, caps, containment (task 73) |
| `light-battle` | 18 | light-world battle generator, trigger checks, turn flow, world-safety guards (tasks 75–78) |

The number is the group's **minimum assertion count** (`MinChecks`, the gate the runner enforces), not the
number of assertions actually executed. See `docs/CREATOR_STUDIO.md` for the resource and document groups and
`docs/LIGHT_BATTLE.md` for the battle runtime.

Dependency classification: all MER groups belong to the **needs a vanilla `data.win`** layer. They do not
launch the game and do not write to the installed game directory; they read `data.win` and work in the
temporary directory passed as the second argument. The CLI selftest and `fulltest-static.ps1` are the layers
that can run without the game (`fulltest-game.ps1` / `fulltest-external.ps1` need real gameplay).

> **Measured in this revision (2026-12-05).** With .NET SDK 9.0.320 installed under `%USERPROFILE%\.dotnet`
> (it is not on `PATH`) and Windows PowerShell 5.1, all 56 groups were run against the current tree:
> `mapedit-test <data.win copy> <temp work dir> --print-contract` reported **1,714 PASS, 0 FAIL, 1 SKIP** and
> exited 0. The skipped case is `roomref13 ch4` (no chapter 4 `data.win` was supplied; point
> `MAPEDIT_TEST_CH4` at it to include it). The three newest groups also passed on their own:
> `studio-workspace` (23 assertions), `editor-extensions` (25), `light-battle` (57); `--list-groups` listed 56
> groups. The run used a read-only copy of chapter 1 `data.win` plus a temporary work directory, did not launch
> the game and did not write to the installed game directory. The 1,723-assertion figure quoted above comes
> from a historical local run (task 77); this revision measured 1,714 PASS plus one skipped group.

## 2. Synthetic Key Injection: Measured Conclusions and Mechanism

### 2.1 The Old Conclusion Is Void

The old conclusion "synthetic key presses cannot drive DELTARUNE's text input" is **wrong**; do not give up on automation because of it. Measured on 2026-11-11: a `keybd_event` with a scan code and a held key can drive all of Chapter 1 character creation — head / body / leg selection, the Q&A, and both naming grids.

The real problem is not "injection is impossible" but "most send methods are too short and carry no scan code": dsh-pilot's instantaneous key actions hit only **20%–50%** of the time, arrow-key navigation often reports a press but does not move, and the only recourse is repeated presses plus screenshot correction.

### 2.2 GameMaker Polls Per Frame, It Is Not Event Driven

- DELTARUNE reads keyboard state in its step, so a tap lasting a few milliseconds easily falls between two samples and is lost outright.
- Two hard requirements, both indispensable:
  1. **A real scan code**: `keybd_event(vk, (byte)MapVirtualKeyW(vk, 0), 0, …)`. Synthetic keys with `bScan=0` are **ignored outright** by SDL / LÖVE windows; the symptom is "focus is captured, `focused=True`, yet the key does nothing".
  2. **Held for about 90 ms**: enough to span several steps (about 2–3 at 30 fps, about 5 at 60 fps); after releasing the key, wait another 30 ms or so for the key state to fall back.
- With both combined, a key press works "every time" instead of piling on retries. `Tap()` in `_test/autotest.ps1` implements exactly these two, with `-HoldMs` defaulting to 90.

### 2.3 You Must Capture Focus Yourself: AttachThreadInput + ALT

A background process calling `SetForegroundWindow` directly is **silently refused** by Windows — the return value is unreliable and the window stays behind, so every key press goes to some other window. The reliable order (already implemented by `Focus()` in `autotest.ps1`):

1. Take the thread id that owns the target window and bind the input queues with `AttachThreadInput(current thread, target thread, true)`;
2. **Tap ALT once** (keydown + keyup) so the system believes this thread has just received user input, which is what releases the foreground lock;
3. `BringWindowToTop` → `SetForegroundWindow` → `SetFocus`;
4. Unbind with `AttachThreadInput(…, false)`;
5. Accept only `GetForegroundWindow() == target hwnd`, with at most 6 rounds of 250 ms retries; if the window is minimized, call `ShowWindow(SW_RESTORE)` first.

Do not judge success by the return value of `SetForegroundWindow`; trust only `GetForegroundWindow()`.

### 2.4 How to Confirm the Keys Really Arrived

- Run focus on its own first: `-Action focus` prints `focus: True pid=<pid> hwnd=<hwnd> title=DELTARUNE`. The title may differ by chapter / language, but it only passes when `focus: True` and the pid is the process you intend to drive.
- `focus: False` or a wrong pid → **do not keep sending keys**; fix focus first (click the window manually, close extra instances).
- After sending keys, verify the screen with `-Shot`: did the console open, is there text on the input line, which option is the cursor sitting on.

### 2.5 Boundaries: Which Inputs Are Still Unreachable

- Text input goes through `keyboard_string` / the window message queue, and synthetic events cannot reach it in some cases; what works reliably is key-state checks such as `keyboard_check_direct`.
- For console input prefer `-Action text` (`VkKeyScanW` per character, handling shift automatically). It covers **ASCII** only: Chinese and full-width characters are skipped.
- If `-Action text` still fails: fall back to "per-key `-Keys` + screenshots", or use the console's `run` / `autorun` to execute a command script and bypass per-character input.

## 3. Using `_test/autotest.ps1`

The script is a PS 5.1-compatible **pure ASCII** file; keep that constraint when changing it (the reason is in section 4).

### 3.1 Parameters

| Parameter | Default | Description |
|---|---|---|
| `-Action` | `keys` | `keys` / `text` / `shot` / `focus` / `combo` |
| `-Keys` | empty | Space-separated key names: `f1`–`f5`, `a`–`z`, `0`–`9`, `enter` `esc` `space` `tab` `backspace`, `up` `down` `left` `right`, `shift` `ctrl` `alt`; for `combo`, the first two words are used (modifier + key) |
| `-Actions` | empty | Comma-separated `key:delay-ms`, e.g. `"f2:1000,z:200"`; used by `keys` only, and `-Keys` takes precedence |
| `-Text` | empty | ASCII text to type character by character in `text` mode |
| `-Shot` | empty | Screenshot path (PNG, full primary screen); in any mode, supplying a value captures a screenshot after the action |
| `-WaitBefore` | 600 | Milliseconds to wait after focus succeeds and before sending keys |
| `-HoldMs` | 90 | Milliseconds each key is held (scan code + 90 ms is the key to reliability) |
| `-KeyDelay` | 150 | Milliseconds between keys |
| `-NoImeSwitch` | off | Skip the Ctrl+Space switch to English before sending keys |
| `-ProcessName` | `DELTARUNE` | Target process name |

The order is fixed: find window → focus → `-WaitBefore` → switch input method (unless `-NoImeSwitch`) → action → screenshot. When the game process is not found (except for `shot`), the script exits immediately with code 1.

> `-Text` is a **string parameter**, not a switch: write `-Action text -Text "warp room_krisroom"`; a bare `-Text` is treated as a missing value.

### 3.2 Common Examples

```powershell
# Only confirm whether focus can be captured
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action focus

# F2 opens the Neutraled console, then take a screenshot
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action keys -Keys "f2" -WaitBefore 1500 -Shot _test\f2.png

# Type a command into the console (character by character), then press Enter
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action text -Text "warp room_krisroom" -Shot _test\warp1.png
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action keys -Keys "enter" -Shot _test\warp2.png

# Key combo: Ctrl+↑ (also used by fulltest-game's console interaction)
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action combo -Keys "ctrl up"

# Arrow-key navigation: repeated presses + a screenshot check at every step
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action keys -Keys "down down down" -KeyDelay 220 -Shot _test\nav1.png

# Sequence with a pause per key: open the console, type cmds, press Enter
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Actions "f2:1500,c:150,m:150,d:150,s:150,enter:3000" -Shot _test\cmds.png
```

### 3.3 Typical Scenarios

- **Opening the console with F2**: `-Keys "f2"`, with `-WaitBefore` around 1500 to let the chapter finish loading; use `-Shot` to confirm the console really appeared before typing further.
- **Console input**: `-Action text -Text "warp room_krisroom"`, then send `enter` separately. Recording / playback uses `macro start|stop|play` (there is no `record` command); to observe in slow motion, use `speed 0.5`.
- **Arrow-key navigation**: menus and character creation are insensitive to a single tap, so send repeated `down down`, raise `-KeyDelay` to 200 ms or more, and confirm the cursor position with a screenshot at every step before deciding the next press. This is also the basic loop of "AI playtesting": **press key → screenshot → read the screen → next step**.

## 4. Known Pitfalls

| Pitfall | Symptom | Handling |
|---|---|---|
| PS 5.1 reading UTF-8 without BOM | Chinese comments cause parse misalignment and `param` block errors | Keep `.ps1` **pure ASCII**; put Chinese only in `.md`; when CJK matching is genuinely needed, use a .NET regex with `\uXXXX` |
| Multiple DELTARUNE processes | Keys go to another window | The script prefers the process that is currently foreground, then the first one with a window; click the target window manually first, or close the extra instances |
| Input method | A Chinese IME swallows the first letter and `space` becomes a candidate word | It sends Ctrl+Space to switch to English by default; if that hotkey is taken by other software, add `-NoImeSwitch` and confirm the input method state manually |
| Window minimized / covered | Focus cannot be captured, screenshots show something else | The script calls `ShowWindow` to restore it; if that still fails, click the window manually and run again |
| Multiple monitors | The game is not in the screenshot | `-Shot` captures the primary screen only; put the game on the primary screen |
| Mismatched privilege levels | A game launched as administrator does not receive keys from a normally privileged script | Run the script from a terminal with the same privileges as the game (UIPI blocks low privilege → high privilege windows) |
| `-Keys` cannot input spaces | `-Keys "warp room"` is split into two key names and prints `skip unknown key` | Always send text through `-Action text`; put only key names in `-Keys` |
| Foreground stolen by another window | **The game seems completely unresponsive to keys**, but the keys actually went to a browser / editor; the screenshot shows another window reacting (e.g. text appearing in the address bar) | Since v1.1.1 the script checks before every key press whether `GetForegroundWindow()` belongs to the game process and, if not, refocuses and prints `[warn]`. Seeing `[warn] STILL not foreground` means the party stealing focus cannot be suppressed; close or minimize it manually and run again |
| Naming / text-input screens | Arrow keys and Enter work only intermittently, and after the name is cleared it cannot be confirmed | In one sentence: **run `-Action focus` first, then press step by step and screenshot every step**. The name must be non-empty (first press Enter on a letter cell to write one letter, then move to "Confirm"); the confirm key is strongly focus-dependent, and losing focus is indistinguishable from a product bug — so rule out focus first |

## 5. Relationship to the fulltest Suite

| Script | Launches the game | What it does | Cost |
|---|---|---|---|
| `fulltest-static.ps1` | No | Build / lint / doctor / smoke / conflicts / deploy all targets / per-chapter verify / content level / cache / import idempotence / packaging / sandbox install round trip / selftest / read-only evidence / fonts / CLI guard | A few minutes, no exclusive access needed |
| `fulltest-game.ps1` | Yes | Per-chapter launch (`-BootWait` defaults to 62 s) + screenshots + log assertions (chapter inference, no Code Error) + console interaction (F2 / input / Enter / Ctrl+↑ / Esc) | Needs exclusive use of the game; the heaviest |
| `fulltest-external.ps1` | Yes | Kristal / Frostveil: waiting for the process, console injection, selecting an external chapter, focus, F2, input isolation, return trip | Needs exclusive use, and the external chapter must be installed |

- `fulltest-game.ps1` depends on heavier launch / screenshot logic (fixed waits, per-chapter batching) and is costly to change; `autotest.ps1` is a lightweight single-step tool, good for locating "why this one step did nothing", and also for manual / AI playtesting.
- Recommended order: finish the change → `--lint` / `fulltest-static` → single-point reproduction and verification with `autotest` → `fulltest-game` before release (add `fulltest-external` when external chapters are involved).
- Artifacts: fulltest writes `*-results.json` (e.g. `game-results.json`) + `evidence/` screenshots + `logs/`; autotest writes only the PNG you pass to `-Shot`, so clean those up when no longer needed.

## 6. Troubleshooting Order on Failure

0. **First prove the keys really reach the game**: run `-Action keys -Keys "f2"` to open the console (or any key whose effect is immediately visible); if it opens = the input path is OK and the problem is game behavior; if not = check focus first (see the next item) and the `[warn]` output.
1. Run `-Action focus` and read the `focus:` line: if `False` or the pid is wrong, fix focus first and do not keep trying.
2. Look at the `-Shot` screenshot: did the console open? Is there text on the input line? Which item is the cursor on?
3. Check `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`: injection failures and console command errors are all here.
4. If you are still stuck, fall back to `--verify` / `fulltest-static`; rule out problems with the deployment itself before suspecting key injection.
