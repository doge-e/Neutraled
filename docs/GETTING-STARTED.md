# Getting Started: Installation and Your First Mod (GETTING-STARTED)

> **This chapter covers** (in order):
> - [Neutraled Installation and Uninstallation](#neutraled-installation-and-uninstallation) — download, installation, uninstallation, and directory layout
> - [Build Your First Mod in 30 Minutes](#build-your-first-mod-in-30-minutes) — build your first playable mod from scratch in 30 minutes

## Neutraled Installation and Uninstallation

### Design Principles

1. **No existing file is modified** — installation only adds a `Neutraled/` folder to the game directory
2. **Fully reversible** — installation backs up the vanilla `data.win` to `Neutraled/backup/`, and uninstallation restores it
3. **Saves untouched** — official saves live in `%LOCALAPPDATA%\DELTARUNE`, and neither installation nor uninstallation touches them
4. **Steam compatible** — after installation the game is still launched by Steam → **playtime / cloud saves / achievements work normally**

### Installation

```bash
# Auto-detect the game directory (Steam registry + library folders)
ntl-gui.exe --install

# Or specify it manually
ntl-gui.exe --install --game "E:\steam\steamapps\common\DELTARUNE"
```

The installer will:
1. **Find the game directory automatically** (reads `libraryfolders.vdf` + the registry `Steam App 1671210`)
2. **Back up the vanilla** `data.win` (top level + every chapter) → `Neutraled/backup/` (**an existing backup is never overwritten**)
3. **Copy everything needed at runtime**: `api/` `live/` `docs/` `lang/` `fonts/` `tools/` `templates/` `kristal/` `kristal-maps/` `sdk/` `plugins/` `web/` `scripts/` `bside/` (`mods/` too, if present)
4. **Copy the installer itself to** `Neutraled/bin/` (the release layout has no `bin/`, so otherwise there would be no tools in the game directory after installation)
5. **Write the installation marker** `Neutraled/installed.json`

### Release Package Layout (install/ + src/)

The official release package has only two directories; after extraction, **keep them as siblings**:

```
Neutraled-1.1.0/
  README.txt
  install/ntl-gui.exe           ← installer (single self-contained file, bundling the .NET runtime and native libraries, no separate .NET install needed)
  src/                          ← source + runtime payload (api/ docs/ lang/ fonts/ tools/ …)
```

The installer automatically recognizes **a sibling `src/`** (it also accepts `install/src/`, or an explicit `--src <dir>`):

```bash
install\ntl-gui.exe --install                        # auto-detect the game directory
install\ntl-gui.exe --install --game "…\DELTARUNE"    # specify manually
```

After installation this is an ordinary development layout: `<game>\Neutraled\` holds the whole payload, and the tool is at `<game>\Neutraled\bin\ntl-gui.exe`.
To build it yourself from source: run `dotnet build -c Release` under `src/gui/` (the single entry point is `ntl-gui.exe`; builder / the editor / Studio are all its libraries; requires the .NET 9 SDK);
the release package itself is built with `src/tools/package.ps1` — **only `-Flavor full` is supported**: `-Flavor trim` has been **explicitly disabled** since 2026-09-28 (`PublishTrimmed` trims away `System.Text.Json`'s reflection serialization ⇒ `mod.json` cannot be read ⇒ **mods silently go missing**, and the exit code of `--conflicts` shifts from 2 to 0 so the problem is invisible); the packaging script **refuses outright with exit code 2** when it sees `-Flavor trim`.

### Uninstall / Restore

```bash
ntl-gui.exe --uninstall
```

The uninstaller will:
1. Restore every `data.win` from `Neutraled/backup/`
2. Delete deployment artifacts (`chapters.json` / `hook-registry.json` / `api-registry.json`)
3. Delete caches and conversion artifacts (`cache/` / `kristal-maps/`)
4. **Keep** the `Neutraled/` directory itself, your `mods/`, and saves (remove them manually for a complete wipe)

### Usage After Installation

```
Neutraled/
  bin/ntl-gui.exe     ← the single entry point: manager GUI / builder CLI / editor / Studio
                          (in a development layout it lives at gui/bin/Release/net9.0-windows/)
  api/  live/  docs/  lang/  fonts/  tools/  templates/  kristal/  kristal-maps/  sdk/
  mods/                   ← your mods (the release package ships only a few examples)
  backup/                 ← vanilla data.win backups
  cache/                  ← deployment cache (a size cap can be configured)
```

**Launching the game** (from `Neutraled/`):
- **Command line**: `bin\ntl-gui.exe --launch root` → check the cache → deploy when needed → **launched via Steam** (`--launch chapter1` picks a chapter; `--no-start` deploys without launching)
- **Deploy without launching**: `bin\ntl-gui.exe --deploy-all` only deploys all targets in parallel and **does not launch the game**; launching still goes through `--launch` or Steam
- **Web UI**: `bin\ntl-gui.exe --web` (pick chapters / manage mods / deploy in the browser; **there is no launch button**)
- **With a graphical interface available**: click "Deploy and Launch" in the GUI
- You can also just click "Play" in Steam (this uses the `data.win` prepared last time)

> `launch.ps1` exists only in the source tree (`Neutraled\launch.ps1`, a thin forwarder for `--launch`), and the installer does **not** copy it; for an installed copy always use `bin\ntl-gui.exe --launch`.

### ⚠️ Notes

- **Close the game** before installing / uninstalling
- Uninstalling does **not** delete your mods (in `Neutraled/mods/`) or saves
- If you used a directory junction (`--link-saves`), uninstalling does not remove it; delete the junction manually
- The vanilla files in `backup/` are **written only once**; upgrading Neutraled afterwards never overwrites them (protecting your vanilla snapshot)

---

## Build Your First Mod in 30 Minutes

> Aimed at **complete beginners**: no GML and no game-engine knowledge required — just follow along and you will see your own mod in the game.

---

### Step 0: Learn Three Words (1 minute)

| Word | Meaning |
|---|---|
| **Neutraled (ntl)** | The mod manager. It "layers" your mods onto the game and **does not modify the game's original files** |
| **mod** | What you make. A folder containing `mod.json` (the description) + scripts |
| **Lua** | The scripting language. **It is all you need to write**; you never touch game code |

---

### Step 1: Generate a Mod Skeleton (2 minutes)

Open PowerShell and paste:

```powershell
cd E:\steam\steamapps\common\DELTARUNE\Neutraled
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --new-mod MyFirstMod --author YourName
```

If you see this, it worked:

```
===== mod skeleton generated =====
  Directory: ...\Neutraled\mods\MyFirstMod\YourName\chapter4
```

> **Tip**: a Chinese name is fine. The author folder name doubles as your signature.

---

### Step 2: Look at What Was Generated (3 minutes)

Go into `Neutraled\mods\MyFirstMod\YourName\chapter4\` and you will see:

```
mod.json          the description file (already filled in)
main.lua          ★ the entry script — start editing here
on_frame.lua      a script that runs every frame
hooks/            examples of hooking game functions
README.md         documentation
```

Open `main.lua` with **Notepad** or **VS Code**:

```lua
print("[MyFirstMod] Hello, Neutraled!")
print("  Kristal compat layer: " .. type(Kristal))
print("  My mod is running!")
```

**`print` simply "writes one log line"** — this is your main debugging tool.

---

### Step 3: Change One Line and Run It (5 minutes)

Change the last line of `main.lua` to:

```lua
print("  This is my first change!")
```

**Save the file**, then **close the game** (important!), then run:

```powershell
cd E:\steam\steamapps\common\DELTARUNE\Neutraled
.\bin\ntl-gui.exe --launch root
```

Once the game has started, open the log to see the result:

```powershell
Get-Content "$env:LOCALAPPDATA\DELTARUNE\Neutraled\dr-api.log" | Select-String "MyFirstMod"
```

You should see:

```
[lua] [MyFirstMod] Hello, Neutraled!
[lua]   This is my first change!      ← your change took effect
```

🎉 **Congratulations, your first mod is running!**

> **Why is no redeployment needed?** Because Lua scripts are **read at runtime** — change them, restart the game, and the change takes effect.
> That is Neutraled's "zero-deployment hot reload": iterating on a mod is more than 20 times faster.

---

### Step 4: See Your Work in the Game (7 minutes)

Logs alone not exciting enough? Let us draw text **on the game screen**.

#### 4.1 Create an `on_draw.lua`

Create a new file `on_draw.lua` in the mod directory:

```lua
-- runs on every frame's draw pass (draws onto the game screen)
draw_set_color(c_red)          -- set the color (red)
draw_text(20, 20, "My mod is drawing!")   -- write text at position (20,20)
draw_set_color(c_white)        -- restore white
```

#### 4.2 Register This Event in mod.json

Open `mod.json`, find the `"hooks": []` line, and **change it** to:

```json
  "hooks": [],
  "scripts": {
    "on_draw": "on_draw.lua"
  }
```

> **Note**: the comma after `"hooks": []` is required.

#### 4.3 Restart the Game

```powershell
Get-Process DELTARUNE -EA 0 | Stop-Process -Force
.\bin\ntl-gui.exe --launch root
```

In the game, **the red text "My mod is drawing!" appears in the top-left corner** 🎨

---

### Step 5: Change Game Behavior (8 minutes)

Now something more powerful: **print a log line whenever the game plays a sound effect**.

#### 5.1 Create `hooks/snd.lua`

```lua
-- args[1] is the sound resource ID
print("[MyMod] playing sound: " .. tostring(args[1]))
return nil    -- nil = do not intercept, keep running the original function
```

#### 5.2 Declare the Functions to Hook in mod.json

Change `"hooks": []` to:

```json
  "hooks": [
    { "script": "snd_play", "mode": "pre", "handler": "hooks/snd.lua" }
  ],
```

#### 5.3 Restart the Game and Enter Chapter 4

The log will repeatedly show:

```
[lua] [MyMod] playing sound: 419
[lua] [MyMod] playing sound: 420
```

#### The Three Hook Modes

| mode | Effect | Return value |
|---|---|---|
| **`pre`** | Runs **before** the original function | Non-nil return → **skips** the original function |
| **`post`** | Runs **after** the original function | Non-nil return → **replaces** the return value |
| **`override`** | **Takes over completely** | The original function does not run |

> ⚠️ **When multiple mods conflict, `pre`/`post` lets them coexist** — this is Neutraled's core advantage.
> Only one `override` can take effect.

---

### Step 6: Debug with the Console (4 minutes)

Press **F2** in the game to open the console:

```
> help           show all commands
> mods           list the loaded mods
> version        show the Neutraled version
> clear          clear the screen
```

**The console is your only debugging window inside the game** — when something goes wrong, press F2 and look for clues.

---

### FAQ

#### ❓ I changed a script but nothing happened

**99% of the time the game was not restarted.** Lua scripts are read when the game starts.

```powershell
.\bin\ntl-gui.exe --launch root      # root is the default; --launch chapter1 picks a chapter; run --cache-clear first to force redeployment
```

#### ❓ Deployment failed / my change did not take effect

**The game is still running.** When `data.win` is locked, writing to disk **fails silently** (it reports success but the file is unchanged).
`--launch` (`launch.ps1` in the source tree is its thin forwarder) **will not kill the process for you**:
when `--launch` detects a running game it reports a lock error outright (non-zero exit code), so close the game yourself before running it.
This is deliberate — killing the game automatically would lose unsaved progress.

#### ❓ The log reports an error

The log gives a **Chinese explanation + a suggested fix**, for example:

```
[lua] [main.lua] called a function that does not exist
        Lua:  attempt to call a nil value (global 'myfunc')
        Suggestion: check the function name spelling; or wrap the call in pcall
```

#### ❓ The game crashed

Do not worry about your saves — Neutraled **automatically snapshots saves** before every deployment.

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --save-list        # list all snapshots
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --restore-save      # restore the most recent one
```

Moreover, Lua errors in a mod **will not crash the game** (they are isolated) and are only reported in the log.

#### ❓ How do I know whether what I wrote is correct

```powershell
.\gui\bin\Release\net9.0-windows\ntl-gui.exe --lint
```

It checks for common mistakes in file names, variables, syntax, and so on.

---

### What to Learn Next

| Want to... | Look here |
|---|---|
| The full Lua syntax | `Neutraled/docs/SCRIPTING.md` |
| Modifying game maps/chapters | "Map Runtime" in `Neutraled/docs/PROJECT.md` |
| Using assets from Kristal mods | Chapter 8 of `Neutraled/docs/SCRIPTING.md` |
| Seeing how other mods are written | The examples in `Neutraled/mods/` |
| The deployment/cache mechanism | `Neutraled/docs/PIPELINE.md` |

---

### Quick Reference

```lua
-- logging
print("text")

-- drawing (inside the on_draw event)
draw_set_color(c_red)              -- colors: c_red c_blue c_green c_white c_black ...
draw_text(x, y, "text")
draw_rectangle(x1, y1, x2, y2, false)
draw_circle(x, y, r, false)

-- save flags
Kristal.getFlag("name")            -- read
Kristal.setFlag("name", 1)         -- write

-- sound
Kristal.playSound("snd_xxx")

-- loading other files
local mylib = require("lib.mylib")

-- conditionals and loops
if x > 10 then print("big") end
for i = 1, 10 do print(i) end
while x < 100 do x = x + 1 end
```
