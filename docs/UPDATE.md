# Game updates (UPDATE): detection / prompting / adopting a new baseline

> **This document contains** (in order):
> - [1. Why it is needed](#1-why-it-is-needed) — after a Steam update reverts the game to the original, an old backup makes deployment **silently downgrade**
> - [2. Data layout](#2-data-layout) — `deploy-state.json` and `backup/history/`
> - [3. Verdicts and exit codes](#3-verdicts-and-exit-codes) — the four-state verdict + the exit code of each command
> - [4. Command quick reference](#4-command-quick-reference)
> - [5. Scenario walkthroughs](#5-scenario-walkthroughs) — after an update / new chapters / full-package base drift / wanting to roll back
> - [6. Discipline (three non-negotiable rules)](#6-discipline-three-non-negotiable-rules)
> - [7. Troubleshooting](#7-troubleshooting)

---

## 1. Why it is needed

Neutraled deployment is "**original backup + incremental injection**": on the first deployment the `data.win` of each chapter is copied into
`Neutraled/backup/`, and every later deployment uses that backup as the base.

When Steam updates the game it **swaps the active `data.win` back to the original** (everything we injected is gone). If you deploy again right away:

- the base is the old original from **before** the update → the artifact is actually the old game build + the mod ⇒ **silent downgrade** (saves may be incompatible);
- chapters added by the new version (`chapter6_windows`…) are injected as ordinary chapters without asking, even though the player never agreed to it.

So since 1.1, every command that **writes to the game directory** runs an update check before doing anything; the check itself is **read-only**,
and when it sees a change it **only warns, stops, and waits for the user to confirm** — it never modifies the game build automatically.

---

## 2. Data layout

| Path | Content |
| --- | --- |
| `Neutraled/deploy-state.json` | Baseline record: Steam version (appid/buildid/depot manifest), exe fingerprint, per-slot original/artifact fingerprints, confirmed chapters, full-package base fingerprint, archived-history list |
| `Neutraled/backup/data.win`, `Neutraled/backup/chapterN_<suffix>/data.win` | Original backup of the **current** baseline (the base used during deployment) |
| `Neutraled/backup/history/<buildid>/game/…` | When a new baseline is adopted, the **old backup** is archived under the Steam buildid (the copy corresponding to `<game root>/backup`) |
| `Neutraled/backup/history/<buildid>/neutraled/…` | Same as above (the copy corresponding to `Neutraled/backup`) |

> Archiving is a **move**, not a delete: no adoption ever loses the original `data.win` of the old version.
> To roll back to an old version: copy the files from `history/<buildid>/neutraled/` back to the corresponding paths under `Neutraled/backup/`.

`suffix` is the platform suffix (`windows` / `linux` / `unix` / `macos`), consistent with `Paths.ChapterSuffix`.

---

## 3. Verdicts and exit codes

Detection verdict (`--update-check` prints it; the other commands use the same logic internally):

| Verdict | Meaning | Action |
| --- | --- | --- |
| `first` (first run) | No baseline yet | Run a deployment once to establish the baseline |
| `update` | The active `data.win` was reverted to the original / buildid or depot manifest changed / the exe changed | `--adopt-current --yes`, then `--deploy-all --force` |
| `chapters` | The chapter set changed (added or removed), the game build did not | Newly added chapters are injected only after confirmation with `--adopt-current --yes` |
| `ok` | No update detected | Nothing to do |

Each slot is additionally labelled: `original (matches backup)` / `★ original changed (suspected game update)` / `original (no backup)` /
`artifact (deployed)` / `artifact missing`.

Command exit codes:

| Command | 0 | 2 | 3 |
| --- | --- | --- | --- |
| `--update-check` | No update detected | Action required (update / new chapters / base drift / artifact missing) | The check itself failed |
| `--deploy` / `--deploy-all` / `--launch` | Success | Blocked by the pre-check (needs `--yes` or `--base-mod none` / `--accept-base-drift`) | — |
| `--adopt-current` (without `--yes`) | Preview (no disk changes) | — | Refused: the active file is still the artifact and the original changed (add `--force` to continue) |
| `--uninstall` | Restored successfully | — | The backup is stale, refusing to restore (add `--force` to continue) |

---

## 4. Command quick reference

```powershell
ntl-gui.exe --update-check                     # read-only check: 0=unchanged 2=action required 3=check failed (writes no files)
ntl-gui.exe --adopt-current                    # preview: which old backups would be archived, which new originals adopted (no disk changes)
ntl-gui.exe --adopt-current --yes              # adopt the current original as the new baseline (old backups move into backup/history/, nothing deleted)
ntl-gui.exe --deploy-all --force               # re-inject all chapters using the new baseline
ntl-gui.exe --deploy-all --yes                 # when an update is detected: adopt first, then continue deploying (without --yes it stops)
ntl-gui.exe --base-mod none                    # do not use the full-package mod's data.win (when the full-package mod has not adapted to the new version yet)
ntl-gui.exe --accept-base-drift                # continue even though the full-package base is known to mismatch the game version
ntl-gui.exe --no-update-check                  # skip the pre-check (used internally by parallel workers)
```

> `--yes` only means "I confirm this operation": it does not skip archiving and does not delete any backup.

---

## 5. Scenario walkthroughs

### 5.1 Steam updated the game

```text
$ ntl-gui.exe --update-check
  ⛔ Conclusion: game update detected (vanilla data / Steam metadata / executable changed)
  exit code 2 = action required

$ ntl-gui.exe --adopt-current --yes        # adopt the new original (old backups go to backup/history/<buildid>/)
$ ntl-gui.exe --deploy-all --force         # re-inject
$ ntl-gui.exe --update-check               # should become exit code 0
```

If you run `--deploy-all` without `--yes`, it stops **before writing any file** and prints these steps.

### 5.2 The game update brought new chapters (e.g. `chapter6_windows`)

- `--update-check` → exit code 2, and the report says `new chapter: chapter6 (registered, injected only after confirmation)`;
- `--deploy-all` **skips** unconfirmed new chapters (printing `skipping unconfirmed new chapter: chapter6`), and processes the rest as usual;
- To confirm the injection: `ntl-gui.exe --adopt-current --yes` (this only records the confirmation + creates the original backup for the new chapter) → then `--deploy-all` again.

### 5.3 A full-package `data.win`-type mod (a localization pack, etc.) has not adapted to the new version

A full-package mod's `ref/data.win` is tied to a game build. Continuing to use it after a game update means rolling the game build back to the old version, so the check blocks it:

```powershell
ntl-gui.exe --deploy-all --base-mod none        # use only the new original (the mod's fonts/text will not enter the artifact)
ntl-gui.exe --deploy-all --accept-base-drift    # or: continue knowingly after reviewing the differences
```

Once the mod author updates it, swap its files in and the check will automatically consider it "adapted to the current version" (a changed `baseModFp` in the record counts as adapted).

### 5.4 Wanting to roll back to an old version

All archives are there, just copy them back:

```powershell
Copy-Item Neutraled\backup\history\<buildid>\neutraled\* Neutraled\backup\ -Recurse -Force
ntl-gui.exe --uninstall --force     # restore from the old backup (this downgrades the game)
```

> `--uninstall` **refuses** to run when it detects a "stale backup" (exit code 3), preventing a careless operation from downgrading the game.

---

## 6. Discipline (three non-negotiable rules)

1. **The check only warns**: `--update-check` writes no files (measured: the state file's mtime/content are unchanged); any automatic "adoption" must be triggered by an explicit `--yes` from the user.
2. **All old backups are kept**: adoption only **moves** the old backups into `backup/history/<buildid>/`, keeping one copy under each of the two backup roots (`<game root>/backup`, `Neutraled/backup`), and never deletes them.
3. **New chapters are only registered**: `chapterN` entries that appear after a game update are never injected before the user confirms.

Two more engineering rules (learned the hard way):

- **Parallel workers must receive `--game` explicitly**: without `--game` a worker auto-detects the game directory itself,
  so every child process of `--deploy-all --game <some other directory>` goes and modifies the **real game** (during sandbox-isolated tests the real `data.win` was rewritten).
- **`--base-mod` must be forwarded too**: otherwise every worker picks a base in the default order, and the full-package mod may never be selected.

---

## 7. Troubleshooting

| Symptom | Cause / action |
| --- | --- |
| `--update-check` exit code 3 | The check itself failed (cannot read the acf / permissions). The command prints `[error] update check failed: …`; `--no-update-check` bypasses it (not recommended) |
| `Steam : (appmanifest_*.acf not found)` in the report | Non-Steam install / acf deleted: updates can then only be detected via the `data.win` fingerprint, but chapters and the game build can still be judged |
| `--deploy-all` keeps returning exit code 2 | An update was detected but `--yes` was not given; just follow the three printed steps |
| The check says there is no update, but the mod is gone in the game | Run `ntl-gui.exe --update-check` and check whether each slot in the report is "artifact missing" → rebuild with `--deploy-all` |
| `backup/history/` keeps growing | Each adoption archives one old backup (by design, **never deleted**); when you are sure you no longer need an old version, manually remove the corresponding `<buildid>` directory |
