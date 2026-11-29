# MER testability sprint report (TESTABILITY_SPRINT)

> Task: make the MER (mapedit) self-tests **runnable group by group**, as a prerequisite for splitting `EditorForm` later (no new features, no changes to any assertion content).
> Date: 2026-11-20 · Branch: main · Starting HEAD `b10e0bc`
> Conclusion: `mapedit-test` now supports `--list-groups` / `--filter <group>`; running all 20 groups one by one totals **854 PASS = the full suite's 854 PASS**,
> with zero changes to assertion content; the cache-fingerprint regression script also gained a guard that "T5 must not point at the real repository api".

---

## 1. Baseline and workspace state

| Item | Value |
|---|---|
| Repository | `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled` |
| Branch / starting HEAD | `main` / `b10e0bc` (5 ahead locally, not pushed) |
| Workspace before the task | `?? docs/REVIEW_BUNDLE_CACHE_FP.md`, `?? index/entities.json` (pre-existing before the task, not included in this commit) |
| Toolchain | dotnet **9.0.320** (`C:\Users\doge_e\.dotnet`; `$env:DOTNET_ROOT` is required before running) |
| Self-test baseline (before the task) | `mapedit-test` full run **854 PASS / 0 FAIL / 1 SKIP**, not runnable per group |
| Protected data | `api/` 414 files/879,204 B/hash `ca7e3a00…`, `fonts/` 15 files/1,323,715 B/hash `75e867d6…`: **identical before and after the task** |
| User saves / Mods | `%LOCALAPPDATA%\DELTARUNE\filech*`, `mods/`, `mods.off/`: **untouched** |

## 2. Why this step comes first

- The P3 recommendation in `docs/AUDIT_01.md`: `mapedit/src/ntl-mapedit/EditorForm.cs` has grown too large (one file, many responsibilities), and splitting it is the biggest maintainability win available next;
  but it is protected by `MapeditSelfTest.cs` (3186 lines, a single `Run()` method) — **any failed split shows only "854 PASS becomes 850 PASS", with no way to tell which block broke**.
- So grouping comes first, so that failures during the refactoring narrow down to one of 20 semantic groups; this step touches only the **test scaffolding**, not editor behaviour, which keeps the risk manageable.

## 3. Change list

| # | File | Change |
|---|---|---|
| 1 | `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | 3186 → 3314 lines: `Run()` gained a `filter` parameter overload; the 54 section comments were turned into **20 groups**, each code section wrapped in `if (Want("id")) { … }`; added `GroupSpec` / `Groups` / `ListGroups()` |
| 2 | `mapedit/src/ntl-mapedit/Program.cs` | the `mapedit-test` branch now parses `--list-groups` / `--filter <group>` by hand; the usage line and the `--help` text were updated to match |
| 3 | `tools/cache-asset-root-test.ps1` | added the T5g guard: the rename target used by T5 must lie inside the `%TEMP%` temporary layout and **must not point at the real repository api** (including the discriminating-power self-check T5g-2) |
| 4 | `docs/TESTING.md` | added a "MER self-test" row to the entry table; the common run instructions now include a `DOTNET_ROOT` + `mapedit-test` example and `--filter` usage |
| 5 | `docs/TESTABILITY_SPRINT.md` | This report |

Design notes (why the diff is so small):

- Group boundaries **reuse the existing 54 section comments `// ---------------- heading ----------------` directly**, without re-classifying assertions — which keeps the hard constraint "assertion content unchanged" verifiable.
- Each existing code section is **not re-indented**; only an `if` wrapper is added around it. The diff is therefore only "added `if` lines + added `}` lines", reviewable at a glance, with no risk of accidentally changing assertions.
- The three places that must stay as one block (locals spanning sections / both halves of one `try`) were merged into a single group according to bracket depth:
  sections 40–42 → `roomrefs`; sections 44–53 → `catalog-static`; sections 54–55 → `codews`. Every other section has a net bracket depth of 0 and can be wrapped on its own.
- **Deliberate divergence from the P3 text in `docs/AUDIT_01.md`**: P3 says "extract `static void Group_*` methods, list 7 groups".
  The actual approach is `if (Want("id")) { … }` wrapping + **20 groups**, because the 54 sections share the same set of fixture locals (`src`/`workDir`/the already-open `doc`/paths/shared counters);
  extracting methods would mean either passing 20+ parameters or moving the fixture into class-level static fields (both would enlarge the diff and the scope-bug risk);
  while `if` wrapping inside the same method **shares scope naturally** and is fully equivalent in capability (runnable individually, locatable, per-group total = full run).
  The count went from 7 to 20 because the section comments themselves already mark 54 semantic boundaries; merging them coarsely into 7 groups would make failure localisation coarser — the finer the groups, the faster a refactoring failure is narrowed down.

## 4. Group overview (20 groups)

| Group id | Coverage | PASS |
|---|---|---|
| `file-safety` | FileRole classification + baseline read-only + sidecar redirection | 36 |
| `doc-roundtrip` | Document room ordering + text/original-code sidecar round trip | 21 |
| `live-save` | In-place save of the live data.win + sidecar + room diff patches | 12 |
| `mod-startup` | `.ntlmod` install loop + startup default target | 16 |
| `canvas-target` | Canvas right-click target locking + cyclic selection of overlapping objects | 34 |
| `backup-rotate` | Backup rotation `.bak`→`.bak.10` and 5-minute throttling | 17 |
| `clone-instance` | Middle-click instance cloning (new ID / original instance untouched / undoable) | 16 |
| `backup-save` | Save-backup wiring (Save really produces a `.bak`) | 6 |
| `keymap-transform` | Key table + keyboard transform + Shift double-click selecting same-kind items | 85 |
| `tiles-place` | Tile flip/rotate + drag to place continuously + multi-select batch properties | 64 |
| `autotile` | Autotile rule learning + neighbourhood correction on stroke | 44 |
| `layers` | Layer locking / batch show-hide / content bounding box | 53 |
| `pipette` | Middle-click pipette on tiles: cell-pick chain | 14 |
| `editor-files` | Recent files + undo limit + export room image | 45 |
| `selection-learn` | Learn autotile rules from a selection | 25 |
| `ui-feedback` | Menu help + feedback queue + thumbnails + brush history | 29 |
| `roomrefs` | Room-reference scan / batch replace / delete / dead backup / dead references | 133 |
| `shortcuts` | Single source of truth for key bindings (`MenuShortcuts`) | 42 |
| `catalog-static` | Classifier / entity capabilities / dynamic creation / Chinese localization / faces / story script / reverse lookup index | 137 |
| `codews` | Code workspace (studio merge) + original code read-only | 25 |

Total **854**, identical to the full run (the fixture setup sections contain no `Check`, so summing the groups gives exactly the full total — nothing missing, nothing double-counted).

## 5. Verification

| Verification item | Result |
|---|---|
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 errors / 16 warnings |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 errors / 41 warnings |
| `mapedit-test --list-groups` | 20 groups + `all`, exit 0 |
| `--filter nope-group` (unknown group) | exit **2** + prints the group list (it does not silently skip all assertions) |
| 20 per-group runs | 20/20 exit 0, total **854 PASS / 0 FAIL** |
| Full run without `--filter` | **854 PASS / 0 FAIL / 0 SKIP**, exit 0 |
| `tools/cache-asset-root-test.ps1` | T1–T5 + **T5g-1/T5g-2 PASS**, 4.4 s, exit 0 |
| `tools/verify-fast.ps1` | **3/3 PASS** (syntax check of 8 `.ps1` files, including the scripts changed here) |
| `ntl-gui.dll --help --audit` | **224/224**, directory complete ✓, exit 0 (only text changed here, no switches added or removed) |

## 6. Pitfalls hit (for reference when changing test scripts later)

- **Confirm the file's current state before batch-editing C#**: both insertion scripts failed because they inserted "based on old line numbers / old line counts" —
  once a TypeScript string escape was wrong (`\\"` ended the literal early) so the change had no effect, and once the guard landed at a globally shifted position.
  Final approach: `git checkout -- <file>` to roll back → **one single pass, building the complete output at once from the original line numbers** → check the line count and the text of key lines, then write back.
- **Editing `.ps1` files in the repository must preserve the UTF-8 BOM** (without the BOM, Windows PowerShell 5.1 decodes the Chinese comments as ANSI and reports bogus syntax errors); after editing, verify
  0 errors with `[System.Management.Automation.Language.Parser]::ParseFile`.
- When redirecting output, **do not look only at the exit code**: the criterion for `mapedit-test` is the PASS/FAIL count lines; the exit code is non-zero only for "unknown group / bad argument".

## 7. Next steps (suggested path for splitting EditorForm)

1. Move one semantic block at a time (suggested order: `ui-feedback` → `editor-files` → `layers` → `tiles-place` → `catalog-static`, from lowest to highest coupling).
2. After each step run `mapedit-test --filter <corresponding group>` (seconds) to confirm the group still fully PASSes, then run the full suite once to confirm there is no cross-group coupling.
3. If a group needs to read `EditorForm` private state → the boundary was drawn wrong; wrap the state in `EditorDocument` methods first, rather than moving the state into the new class.
4. Once a group id is referenced by docs/scripts, **do not rename it**; attach new assertions to an existing group unless a genuinely new semantic domain appears.

## 8. Appendix: minimal steps to add a group

1. In `MapeditSelfTest.cs`, wrap a block of assertions (or a new section) with `if (Want("new-id")) { … }`.
2. Insert `new GroupSpec("new-id", "one-line description")` into the `Groups` list in source order.
3. Confirm it appears in `--list-groups`; confirm the PASS count for `--filter new-id` matches expectations; finally run the full suite and confirm the total = old total + the additions.
